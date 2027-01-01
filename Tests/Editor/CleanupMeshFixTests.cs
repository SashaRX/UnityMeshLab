using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace SashaRX.MeshLab.Tests
{
    // A fix of Cleanup works on copies, a mesh a step, and puts them on the model in its last step: one Ctrl+Z takes all of it
    // back, and stopped before that step it has changed nothing. Run here step by step over two meshes, one of an asset, which
    // is replaced by a copy, and one of the scene, which is changed as it is.
    public sealed class CleanupMeshFixTests
    {
        const BindingFlags Private = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        // The buttons under Recalculate / Optimize and Mesh Attributes; the first three by their name in RecalcKind.
        const string NormalsButton = "Normals", TangentsButton = "Tangents", BoundsButton = "Bounds", OptimizeButton = "Optimize", ApplyButton = "Attributes";

        readonly List<Object> owned = new List<Object>();
        string folder;
        GameObject root;
        MeshFilter ofAsset, ofScene;
        Mesh asset, scene;
        UvToolContext context;
        CleanupTool tool;

        static object Get(object target, string field) => target.GetType().GetField(field, Private).GetValue(target);
        static void Set(object target, string field, object value) => target.GetType().GetField(field, Private).SetValue(target, value);
        object Call(string method, params object[] args) => typeof(CleanupTool).GetMethod(method, Private).Invoke(tool, args);
        static object Nested(string type, string value) => Enum.Parse(typeof(CleanupTool).GetNestedType(type, BindingFlags.NonPublic), value);

        [SetUp]
        public void Open()
        {
            string name = "__MeshLabCleanupMeshFix_" + Guid.NewGuid().ToString("N");
            folder = AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder("Assets", name));
            asset = Quad("Asset");
            AssetDatabase.CreateAsset(asset, folder + "/Asset.asset");
            scene = Quad("Scene");
            owned.Add(scene);
            root = new GameObject("CleanupMeshFix");
            owned.Add(root);
            ofAsset = Show(asset);
            ofScene = Show(scene);
            context = new UvToolContext();
            context.RefreshStandaloneHierarchy(root);
            Assert.AreEqual(2, context.MeshEntries.Count);
            tool = new CleanupTool();
            tool.OnActivate(context, null);
            Undo.ClearAll();
            Call("ScanMesh");
        }

        // A quad of two triangles with corners of their own, and normals, tangents and bounds that are not the shape's.
        static Mesh Quad(string name)
        {
            var mesh = new Mesh { name = name };
            var corner = new Vector3(1f, 1f, 0f);
            mesh.vertices = new[] { Vector3.zero, Vector3.right, corner, Vector3.zero, corner, Vector3.up };
            mesh.uv = mesh.vertices.Select(v => new Vector2(v.x, v.y)).ToArray();
            mesh.triangles = new[] { 0, 1, 2, 3, 4, 5 };
            mesh.normals = Enumerable.Repeat(new Vector3(0f, 2f, 2f), 6).ToArray();
            mesh.tangents = Enumerable.Repeat(new Vector4(0f, 0f, 1f, 1f), 6).ToArray();
            mesh.bounds = new Bounds(Vector3.one * 9f, Vector3.one);
            return mesh;
        }

        MeshFilter Show(Mesh mesh)
        {
            var go = new GameObject(mesh.name);
            go.transform.SetParent(root.transform, false);
            go.AddComponent<MeshRenderer>();
            var filter = go.AddComponent<MeshFilter>();
            filter.sharedMesh = mesh;
            return filter;
        }

        [TearDown]
        public void Close()
        {
            tool?.OnDeactivate();
            if (ofAsset && ofAsset.sharedMesh != asset) owned.Add(ofAsset.sharedMesh);
            foreach (var item in owned)
                if (item) Object.DestroyImmediate(item);
            owned.Clear();
            Undo.ClearAll();
            AssetDatabase.DeleteAsset(folder);
        }

        IEnumerator<float> Steps(string button)
        {
            switch (button)
            {
                case OptimizeButton:
                    return (IEnumerator<float>)Call("FixMeshOptimize");
                case ApplyButton:
                    ((bool[])Get(tool, "ensureUv"))[3] = true;
                    Set(tool, "ensureTangents", false);
                    Set(tool, "ensureColors", true);
                    Set(tool, "wantedChosen", true);
                    return (IEnumerator<float>)Call("FixApplyAttributes");
                default:
                    return (IEnumerator<float>)Call("FixMeshRecalculate", Nested("RecalcKind", button));
            }
        }

        static void AssertFixed(string button, Mesh mesh)
        {
            switch (button)
            {
                case NormalsButton:
                    Assert.AreEqual(mesh.vertexCount, mesh.normals.Length, mesh.name);
                    Assert.IsTrue(mesh.normals.All(n => (n - Vector3.forward).magnitude < 1e-4f), mesh.name);
                    break;
                case TangentsButton:
                    Assert.AreEqual(mesh.vertexCount, mesh.tangents.Length, mesh.name);
                    Assert.IsTrue(mesh.tangents.All(t => (t - new Vector4(1f, 0f, 0f, 1f)).magnitude < 1e-4f), mesh.name);
                    break;
                case BoundsButton:
                    Assert.Less((mesh.bounds.center - new Vector3(.5f, .5f, 0f)).magnitude, 1e-4f, mesh.name);
                    Assert.Less((mesh.bounds.size - new Vector3(1f, 1f, 0f)).magnitude, 1e-4f, mesh.name);
                    break;
                case OptimizeButton: Assert.AreEqual(4, mesh.vertexCount, mesh.name); break;
                default:
                    Assert.AreEqual(new Vector2[6], mesh.uv4, mesh.name);
                    Assert.IsEmpty(mesh.tangents, mesh.name);
                    CollectionAssert.AreEqual(Enumerable.Repeat(Color.white, 6), mesh.colors, mesh.name);
                    break;
            }
        }

        static (byte[] content, Bounds bounds) Content(Mesh mesh) => (TransferMeshSnapshot.Capture(mesh), mesh.bounds);

        void AssertAsItWas((byte[] content, Bounds bounds) assetWas, (byte[] content, Bounds bounds) sceneWas)
        {
            Assert.AreSame(asset, ofAsset.sharedMesh);
            Assert.AreSame(scene, ofScene.sharedMesh);
            CollectionAssert.AreEqual(assetWas.content, TransferMeshSnapshot.Capture(asset));
            CollectionAssert.AreEqual(sceneWas.content, TransferMeshSnapshot.Capture(scene));
            Assert.AreEqual(assetWas.bounds, asset.bounds);
            Assert.AreEqual(sceneWas.bounds, scene.bounds);
        }

        static HashSet<int> LoadedMeshes() => new HashSet<int>(Resources.FindObjectsOfTypeAll<Mesh>().Select(m => m.SessionId()));

        static void RunToEnd(IEnumerator steps)
        {
            int guard = 0;
            while (steps.MoveNext()) Assert.Less(guard++, 1000);
        }

        [Test]
        public void AFixOfTwoMeshesIsOneUndoStep([Values(NormalsButton, TangentsButton, BoundsButton, OptimizeButton, ApplyButton)] string button)
        {
            var assetWas = Content(asset);
            var sceneWas = Content(scene);
            Undo.IncrementCurrentGroup();
            RunToEnd(Steps(button));

            var copy = ofAsset.sharedMesh;
            owned.Add(copy);
            Assert.AreNotSame(asset, copy, "the asset's mesh is changed on a copy");
            Assert.AreEqual(HideFlags.None, copy.hideFlags);
            Assert.AreSame(scene, ofScene.sharedMesh, "a mesh of the scene is changed as it is");
            AssertFixed(button, copy);
            AssertFixed(button, scene);
            CollectionAssert.AreEqual(assetWas.content, TransferMeshSnapshot.Capture(asset), "the asset itself is untouched");

            Undo.PerformUndo();
            AssertAsItWas(assetWas, sceneWas);

            Undo.PerformRedo();
            owned.Add(ofAsset.sharedMesh);
            AssertFixed(button, ofAsset.sharedMesh);
            AssertFixed(button, scene);
        }

        [Test]
        public void ASkinnedMeshOfTheSceneKeepsItsBonesAndShapes()
        {
            scene.boneWeights = Enumerable.Range(0, 6).Select(i => new BoneWeight { boneIndex0 = i % 2, weight0 = 1f }).ToArray();
            scene.bindposes = new[] { Matrix4x4.identity, Matrix4x4.Translate(Vector3.up) };
            var moved = Enumerable.Range(0, 6).Select(i => Vector3.forward * i).ToArray();
            scene.AddBlendShapeFrame("Bulge", 100f, moved, new Vector3[6], new Vector3[6]);
            var (positions, triangles, uv) = (scene.vertices, scene.triangles, scene.uv);
            Undo.IncrementCurrentGroup();
            RunToEnd(Steps(BoundsButton));
            owned.Add(ofAsset.sharedMesh);

            Assert.AreSame(scene, ofScene.sharedMesh);
            CollectionAssert.AreEqual(positions, scene.vertices);
            CollectionAssert.AreEqual(triangles, scene.triangles);
            CollectionAssert.AreEqual(uv, scene.uv);
            CollectionAssert.AreEqual(new[] { 0, 1, 0, 1, 0, 1 }, scene.boneWeights.Select(w => w.boneIndex0));
            CollectionAssert.AreEqual(new[] { Matrix4x4.identity, Matrix4x4.Translate(Vector3.up) }, scene.bindposes);
            Assert.AreEqual(1, scene.blendShapeCount);
            var read = new Vector3[6];
            scene.GetBlendShapeFrameVertices(0, 0, read, new Vector3[6], new Vector3[6]);
            CollectionAssert.AreEqual(moved, read);
        }

        [Test]
        public void AFixStoppedBeforeItsLastStepChangesNothing([Values(NormalsButton, TangentsButton, BoundsButton, OptimizeButton, ApplyButton)] string button)
        {
            var assetWas = Content(asset);
            var sceneWas = Content(scene);
            var loaded = LoadedMeshes();
            int undo = Undo.GetCurrentGroup();
            using (var steps = Steps(button))
            {
                // Before each of the two meshes, and before both are put in place.
                for (int i = 0; i < 3; i++) Assert.IsTrue(steps.MoveNext());
                AssertAsItWas(assetWas, sceneWas);
                Assert.AreEqual(loaded.Count + 2, LoadedMeshes().Count, "two copies wait");
            }
            AssertAsItWas(assetWas, sceneWas);
            CollectionAssert.AreEquivalent(loaded, LoadedMeshes(), "the copies go with the run");
            Assert.AreEqual(undo, Undo.GetCurrentGroup());
        }

        [Test]
        public void AFixDoesNotReachAModelReadAgainMeanwhile()
        {
            var assetWas = Content(asset);
            var sceneWas = Content(scene);
            var steps = Steps(NormalsButton);
            for (int i = 0; i < 3; i++) Assert.IsTrue(steps.MoveNext());
            context.RefreshShown();
            LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("the model was read again"));
            Assert.IsFalse(steps.MoveNext());
            AssertAsItWas(assetWas, sceneWas);
        }

        [Test]
        public void AMeshChangedMeanwhileKeepsThatChange()
        {
            var steps = Steps(NormalsButton);
            for (int i = 0; i < 3; i++) Assert.IsTrue(steps.MoveNext());
            scene.colors = Enumerable.Repeat(Color.red, 6).ToArray();
            EditorUtility.SetDirty(scene);
            var painted = Content(scene);
            LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("'Scene' was changed while the fix ran"));
            Assert.IsFalse(steps.MoveNext());
            CollectionAssert.AreEqual(painted.content, TransferMeshSnapshot.Capture(scene));
            AssertFixed(NormalsButton, ofAsset.sharedMesh);
        }

        [Test]
        public void AnotherMeshGivenToTheObjectMeanwhileStays()
        {
            var steps = Steps(NormalsButton);
            for (int i = 0; i < 3; i++) Assert.IsTrue(steps.MoveNext());
            var given = Quad("Given");
            owned.Add(given);
            ofAsset.sharedMesh = given;
            LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("'Asset' was changed while the fix ran"));
            Assert.IsFalse(steps.MoveNext());
            Assert.AreSame(given, ofAsset.sharedMesh);
            AssertFixed(NormalsButton, scene);
        }

        [Test]
        public void AFilterTakenAwayMeanwhileShowsNothingOfWhatItDid()
        {
            var entry = new MeshEntry { meshFilter = ofAsset };
            var shown = ofAsset.sharedMesh;
            Assert.IsTrue(PreviewMeshSwaps.StillShows(entry, shown));
            var gone = new Mesh();
            Object.DestroyImmediate(gone);
            ofAsset.sharedMesh = null;
            Assert.IsFalse(PreviewMeshSwaps.StillShows(entry, shown));
            Assert.IsFalse(PreviewMeshSwaps.StillShows(entry, gone), "A shown mesh that is destroyed was shown all the same.");
            Assert.IsTrue(PreviewMeshSwaps.StillShows(entry, null), "It showed none and shows none.");
            Object.DestroyImmediate(ofAsset);
            Assert.IsFalse(PreviewMeshSwaps.StillShows(entry, shown));
            Assert.IsFalse(PreviewMeshSwaps.StillShows(entry, gone));
            Assert.IsTrue(PreviewMeshSwaps.StillShows(new MeshEntry(), null), "An entry with no filter, a skinned mesh, never showed one.");
        }

        [Test]
        public void AChannelChosenWhileApplyRunsStaysChosen()
        {
            var steps = Steps(ApplyButton);
            Assert.IsTrue(steps.MoveNext());
            var uv = (bool[])Get(tool, "ensureUv");
            uv[5] = true;
            RunToEnd(steps);
            owned.Add(ofAsset.sharedMesh);
            AssertFixed(ApplyButton, scene);
            Assert.IsTrue(((bool[])Get(tool, "ensureUv"))[5], "for the next Apply");
            Assert.IsEmpty(scene.uv6);
        }

        // The 3D view keeps what it drew of a mesh until it is told of a change; a fix that keeps the vertex count was not seen.
        [Test]
        public void EveryChangedMeshIsToldOnce()
        {
            RunToEnd(Steps(TangentsButton));
            var copy = ofAsset.sharedMesh;
            StretchNormals(copy, scene);
            CollectionAssert.AreEquivalent(new[] { copy, scene }, Told(() => RunToEnd(Steps(NormalsButton)), copy, scene));
            StretchNormals(copy, scene);
            CollectionAssert.AreEquivalent(new[] { copy, scene }, Told(() => Call("RunMeshRow", Nested("MeshCheck", NormalsButton), true), copy, scene));
            Assert.AreSame(copy, ofAsset.sharedMesh, "the copy of the first fix is changed as it is by the next ones");
            Assert.AreEqual(1f, copy.normals[0].magnitude, 1e-4f);
        }

        static void StretchNormals(params Mesh[] meshes)
        {
            foreach (var mesh in meshes)
            {
                mesh.normals = Enumerable.Repeat(Vector3.forward * 3f, mesh.vertexCount).ToArray();
                EditorUtility.SetDirty(mesh);
            }
        }

        static List<Mesh> Told(Action action, params Mesh[] of)
        {
            var told = new List<Mesh>();
            void Changed(Mesh mesh) { if (of.Contains(mesh)) told.Add(mesh); }
            VertexChannels.Changed += Changed;
            try { action(); }
            finally { VertexChannels.Changed -= Changed; }
            return told;
        }

        // A duplicated object shows the same changed mesh: a fix of both leaves each with a mesh of its own, both fixed.
        [Test]
        public void TwoObjectsWithOneChangedMeshBothGetTheFix()
        {
            RunToEnd(Steps(TangentsButton));
            var shared = ofAsset.sharedMesh;
            var twin = Show(shared);
            context.RefreshStandaloneHierarchy(root);
            tool.OnRefresh();
            Call("ScanMesh");
            RunToEnd(Steps(NormalsButton));
            owned.Add(shared);
            owned.Add(twin.sharedMesh);
            Assert.AreNotSame(ofAsset.sharedMesh, twin.sharedMesh);
            AssertFixed(NormalsButton, ofAsset.sharedMesh);
            AssertFixed(NormalsButton, twin.sharedMesh);
        }

        Material NewMaterial(string name)
        {
            var material = new Material(Shader.Find("Hidden/Internal-Colored")) { name = name };
            owned.Add(material);
            return material;
        }

        static void InTwoParts(Mesh mesh)
        {
            mesh.subMeshCount = 2;
            mesh.SetTriangles(new[] { 0, 1, 2 }, 0);
            mesh.SetTriangles(new[] { 3, 4, 5 }, 1);
        }

        static void AssertJoined(MeshFilter filter, Material material)
        {
            CollectionAssert.AreEqual(new[] { material }, filter.GetComponent<Renderer>().sharedMaterials, filter.name);
            Assert.AreEqual(1, filter.sharedMesh.subMeshCount, filter.name);
            Assert.AreEqual(6, filter.sharedMesh.GetIndexCount(0), filter.name);
        }

        // Joining two slots changes the mesh: what the tab does with that mesh next has to start from the joined one.
        [Test]
        public void AMeshFixAfterJoinedSlotsKeepsThemJoined()
        {
            var twice = NewMaterial("Twice");
            foreach (var filter in new[] { ofAsset, ofScene })
            {
                InTwoParts(filter.sharedMesh);
                filter.GetComponent<Renderer>().sharedMaterials = new[] { twice, twice };
            }
            Call("ScanMesh");
            Call("ScanMaterials");
            Call("FixMaterials");

            Assert.AreNotSame(asset, ofAsset.sharedMesh, "the asset's mesh is changed on a copy");
            Assert.AreEqual(2, asset.subMeshCount);
            AssertJoined(ofAsset, twice);
            AssertJoined(ofScene, twice);
            Assert.AreEqual("Stale", Call("StateOf", Nested("MeshCheck", "Duplicates")).ToString(), "the rows read the meshes before the join");

            RunToEnd(Steps(NormalsButton));
            AssertFixed(NormalsButton, ofAsset.sharedMesh);
            AssertFixed(NormalsButton, ofScene.sharedMesh);
            AssertJoined(ofAsset, twice);
            AssertJoined(ofScene, twice);
        }

        // UV2 Transfer works on a copy the renderer does not show: the slots are joined in it, as the mesh rows' fixes edit it.
        [Test]
        public void SlotsAreJoinedInAWorkingCopyOfUv2Transfer()
        {
            var twice = NewMaterial("Twice");
            InTwoParts(asset);
            ofAsset.GetComponent<Renderer>().sharedMaterials = new[] { twice, twice };
            var entry = context.MeshEntries.Single(e => e.meshFilter == ofAsset);
            var working = Object.Instantiate(asset);
            owned.Add(working);
            entry.originalMesh = working;
            Call("ScanMaterials");
            Call("FixMaterials");

            AssertJoined(ofAsset, twice);
            Assert.AreSame(ofAsset.sharedMesh, entry.originalMesh);
            Assert.AreEqual(2, asset.subMeshCount);
        }

        [Test]
        public void JoinedSlotsAreOneUndoStep()
        {
            var twice = NewMaterial("Twice");
            InTwoParts(scene);
            var renderer = ofScene.GetComponent<Renderer>();
            renderer.sharedMaterials = new[] { twice, twice };
            Call("ScanMaterials");
            Undo.ClearAll();
            Undo.IncrementCurrentGroup();
            Call("FixMaterials");
            AssertJoined(ofScene, twice);

            Undo.PerformUndo();

            Assert.AreSame(scene, ofScene.sharedMesh);
            Assert.AreEqual(2, scene.subMeshCount);
            CollectionAssert.AreEqual(new[] { twice, twice }, renderer.sharedMaterials);
        }

        // The other object's slots are not joined with it: it has to keep the parts they are for.
        [Test]
        public void SlotsJoinedOnOneObjectLeaveTheMeshOfAnother()
        {
            Material twice = NewMaterial("Twice"), other = NewMaterial("Other");
            InTwoParts(scene);
            ofScene.GetComponent<Renderer>().sharedMaterials = new[] { twice, twice };
            var twin = Show(scene);
            twin.GetComponent<Renderer>().sharedMaterials = new[] { twice, other };
            context.RefreshStandaloneHierarchy(root);
            tool.OnRefresh();
            Call("ScanMaterials");
            Call("FixMaterials");
            owned.Add(ofScene.sharedMesh);

            AssertJoined(ofScene, twice);
            Assert.AreSame(scene, twin.sharedMesh);
            Assert.AreEqual(2, scene.subMeshCount);
            context.RefreshShown();
            var entry = context.MeshEntries.Single(e => e.meshFilter == ofScene);
            Assert.AreSame(ofScene.sharedMesh, entry.originalMesh);
            Assert.AreSame(ofScene.sharedMesh, entry.Baseline, "the model read again shows the joined mesh");
        }

        // The tab's own notices are no change from elsewhere: coming back to the tab must not stop the fix that made them.
        [Test]
        public void LeavingTheTabAndComingBackKeepsTheRun()
        {
            void Moves(Mesh mesh) => ++context.PreviewCacheVersion;
            VertexChannels.Changed += Moves;
            try
            {
                var report = Get(tool, "meshReport");
                tool.OnDeactivate();
                var steps = Steps(OptimizeButton);
                for (int i = 0; i < 3; i++) Assert.IsTrue(steps.MoveNext());
                tool.OnActivate(context, null);
                Assert.AreSame(report, Get(tool, "meshReport"));
                tool.OnDeactivate();
                RunToEnd(steps);
                tool.OnActivate(context, null);
                Assert.AreSame(report, Get(tool, "meshReport"), "what the fix found out of date is marked, not dropped");
                tool.OnDeactivate();
                ++context.PreviewCacheVersion;
                tool.OnActivate(context, null);
                Assert.IsNull(Get(tool, "meshReport"), "a change from elsewhere drops it");
            }
            finally { VertexChannels.Changed -= Moves; }
            AssertFixed(OptimizeButton, scene);
        }
    }
}
