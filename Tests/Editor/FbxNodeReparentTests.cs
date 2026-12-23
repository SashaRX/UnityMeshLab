// FbxNodeReparentTests.cs — a move of FbxNodeRename.ApplyHierarchy on real imported FBX files whose nodes inherit
// their parent's scale otherwise than as a product of matrices (FBX inherit types Rrs, RrSs, RSrs),
// under mirrored and non-uniformly scaled parents. A move the file cannot hold is refused with every
// file (FBX, its .meta, variant, scene) left byte for byte as it was; a move it can hold keeps every
// node's world matrix (in the FBX and in Unity), the world vertices, the colliders, the model's GUID,
// and the prefab variant and scene that use the model with their overrides, rebound to the moved
// objects' new IDs. The negative control moves the parent of an Rrs child under a node scaled 2,
// its local scale 1 -> 0.5; the positive control is the same move with an RrSs child.
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.Fbx;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.UnityMeshLab.Tests
{
    public class FbxNodeReparentTests
    {
        const FbxTransform.EInheritType Rrs = FbxTransform.EInheritType.eInheritRrs;
        const FbxTransform.EInheritType RrSs = FbxTransform.EInheritType.eInheritRrSs;
        const FbxTransform.EInheritType RSrs = FbxTransform.EInheritType.eInheritRSrs;
        static readonly PivotHierarchyDraft.Step[] PartUnderMount =
            { new PivotHierarchyDraft.Step { kind = PivotHierarchyDraft.StepKind.Move, path = "Part[0]", parentPath = "Mount[0]" } };
        static readonly string[] NodeNames = { "Part", "Tip", "Mount", "Other" };

        // Part (moved, Tip below it) goes under Mount; Other holds a collider of Part's mesh.
        sealed class Shape
        {
            internal FbxTransform.EInheritType part = RrSs, tip = RrSs;
            internal Vector3 partRotation, partScale = Vector3.one, mountRotation, mountScale = Vector3.one;
        }

        static readonly Vector3 Turned = new Vector3(10, 20, 30);

        // A move the file cannot hold, and the words of its refusal.
        static (Shape shape, string why) Refused(string name)
        {
            switch (name)
            {
                case "Rrs":
                    return (new Shape { part = Rrs, partRotation = Turned, mountScale = 2 * Vector3.one },
                        "does not inherit its parent's scale");
                case "RrsChildRescaledUnderScale2":
                    // The negative control: Part's local scale 1 -> 0.5 under Mount scaled 2; Tip (Rrs) would grow twice.
                    return (new Shape { tip = Rrs, partRotation = Turned, mountRotation = new Vector3(0, 45, 0), mountScale = 2 * Vector3.one },
                        "which does not inherit its parent's scale, would change size");
                case "RrSsUnderNonUniform":
                    return (new Shape { partRotation = Turned, mountScale = new Vector3(2, 1, 1) },
                        "is scaled differently along its axes or mirrored");
                case "RrSsUnderMirror":
                    return (new Shape { partRotation = Turned, mountScale = new Vector3(-2, 2, 2) },
                        "is scaled differently along its axes or mirrored");
                case "RSrsShearUnderNonUniform":
                    return (new Shape { part = RSrs, partRotation = new Vector3(0, 0, 30), mountScale = new Vector3(2, 1, 1) },
                        "would need a shear");
            }
            throw new ArgumentException(name);
        }

        // A move the file can hold, and Part's local scaling in the file after it.
        static (Shape shape, Vector3 scaling) Kept(string name)
        {
            switch (name)
            {
                case "RrSsChildRescaledUnderScale2":
                    // The positive control: the negative control's move, Tip inheriting as RrSs.
                    return (new Shape { tip = RrSs, partRotation = Turned, mountRotation = new Vector3(0, 45, 0), mountScale = 2 * Vector3.one },
                        .5f * Vector3.one);
                case "RrsChildNotRescaled":
                    return (new Shape { tip = Rrs, partRotation = Turned, mountRotation = new Vector3(0, 45, 0) }, Vector3.one);
                case "RSrsUnderNonUniform":
                    return (new Shape { part = RSrs, partScale = new Vector3(1, 3, 1), mountScale = new Vector3(2, 1, .5f) },
                        new Vector3(.5f, 3, 2));
                case "RSrsUnderMirror":
                    return (new Shape { part = RSrs, partRotation = new Vector3(0, 0, 30), mountScale = new Vector3(-2, 2, 2) },
                        new Vector3(-.5f, .5f, .5f));
                case "MirroredRrSsUnderScale2":
                    return (new Shape { partRotation = new Vector3(0, 0, 30), partScale = new Vector3(-1, 1, 1),
                        mountRotation = new Vector3(0, 45, 0), mountScale = 2 * Vector3.one }, new Vector3(-.5f, .5f, .5f));
            }
            throw new ArgumentException(name);
        }

        string folder, model, variantPath, scenePath;

        [SetUp]
        public void SetUp()
        {
            folder = "Assets/MeshLabReparent_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", folder.Substring("Assets/".Length));
            model = folder + "/model.fbx";
            variantPath = folder + "/Variant.prefab";
            scenePath = folder + "/Scene.unity";
        }

        [TearDown]
        public void TearDown()
        {
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            AssetDatabase.DeleteAsset(folder);
        }

        // ── The model and what uses it ──

        static void WriteModel(string path, Shape shape)
        {
            using var manager = FbxManager.Create();
            var io = FbxIOSettings.Create(manager, Globals.IOSROOT);
            manager.SetIOSettings(io);
            var scene = FbxScene.Create(manager, "Reparent");
            // A tetrahedron stretched along every axis: a wrong scale or turn moves some vertex.
            FbxMesh Tetra(string name, double size) => FbxStructureEdit.CreateMesh(scene, name, new FbxMeshData
            {
                controlPoints = new[] { 0, 0, 0, size, 0, 0, 0, 2 * size, 0, 0, 0, 3 * size },
                polygonSizes = new[] { 3, 3, 3, 3 },
                polygonVertices = new[] { 0, 2, 1, 0, 1, 3, 0, 3, 2, 1, 2, 3 },
            });
            FbxDouble3 D(Vector3 v) => new FbxDouble3(v.x, v.y, v.z);
            FbxNode Node(FbxNode parent, string name, double size, Vector3 t, Vector3 r, Vector3 s, FbxTransform.EInheritType inherit)
            {
                var node = FbxNode.Create(scene, name);
                node.LclTranslation.Set(D(t));
                node.LclRotation.Set(D(r));
                node.LclScaling.Set(D(s));
                node.InheritType.Set(inherit);
                node.SetNodeAttribute(Tetra(name, size));
                parent.AddChild(node);
                return node;
            }
            var root = scene.GetRootNode();
            var part = Node(root, "Part", 20, new Vector3(100, 50, 0), shape.partRotation, shape.partScale, shape.part);
            Node(part, "Tip", 10, new Vector3(40, 0, 0), new Vector3(0, 0, 15), Vector3.one, shape.tip);
            Node(root, "Mount", 30, new Vector3(-200, 0, 100), shape.mountRotation, shape.mountScale, RrSs);
            Node(root, "Other", 25, new Vector3(0, 0, -300), Vector3.zero, Vector3.one, RrSs);
            using var exporter = FbxExporter.Create(manager, "Write");
            int format = manager.GetIOPluginRegistry().FindWriterIDByDescription("FBX binary (*.fbx)");
            Assert.IsTrue(exporter.Initialize(path, format, io) && exporter.Export(scene));
        }

        GameObject Model => AssetDatabase.LoadAssetAtPath<GameObject>(model);
        Transform Variant => AssetDatabase.LoadAssetAtPath<GameObject>(variantPath).transform;

        // The model, readable so its vertices can be compared; a prefab variant of it with an added
        // BoxCollider and MeshCollider on Part, a MeshCollider of Part's mesh on Other, Part turned off,
        // Tip's and Other's places overridden; a saved, open scene holding the variant with a SphereCollider added to Tip.
        void Build(Shape shape)
        {
            WriteModel(Path.GetFullPath(model), shape);
            AssetDatabase.ImportAsset(model, ImportAssetOptions.ForceSynchronousImport);
            var importer = (ModelImporter)AssetImporter.GetAtPath(model);
            importer.isReadable = true;
            importer.SaveAndReimport();

            var instance = (GameObject)PrefabUtility.InstantiatePrefab(Model);
            var part = Deep(instance.transform, "Part");
            var partMesh = part.GetComponent<MeshFilter>().sharedMesh;
            var box = part.gameObject.AddComponent<BoxCollider>();
            box.center = new Vector3(.1f, .2f, .3f);
            box.size = new Vector3(.4f, .5f, .6f);
            part.gameObject.AddComponent<MeshCollider>().sharedMesh = partMesh;
            Deep(instance.transform, "Other").gameObject.AddComponent<MeshCollider>().sharedMesh = partMesh;
            part.gameObject.SetActive(false);
            Deep(instance.transform, "Tip").localPosition += new Vector3(.05f, -.1f, .2f);
            Deep(instance.transform, "Other").localPosition += new Vector3(1, 0, 0);
            PrefabUtility.SaveAsPrefabAsset(instance, variantPath);
            UnityEngine.Object.DestroyImmediate(instance);

            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var held = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(variantPath), scene);
            Deep(held.transform, "Tip").gameObject.AddComponent<SphereCollider>().radius = .25f;
            Assert.IsTrue(EditorSceneManager.SaveScene(scene, scenePath));
        }

        // ── What is compared ──

        sealed class Snapshot
        {
            internal string guid;
            internal readonly Dictionary<string, Matrix4x4> model = new Dictionary<string, Matrix4x4>();
            internal readonly Dictionary<string, Vector3[]> vertices = new Dictionary<string, Vector3[]>();
            internal readonly Dictionary<string, Matrix4x4> variant = new Dictionary<string, Matrix4x4>();
            internal readonly Dictionary<string, Matrix4x4> scene = new Dictionary<string, Matrix4x4>();
            internal readonly Dictionary<string, FbxPolygonCopy.Affine> fbx = new Dictionary<string, FbxPolygonCopy.Affine>();
            internal readonly Dictionary<string, long> ids = new Dictionary<string, long>();
            internal readonly Dictionary<string, long> transformIds = new Dictionary<string, long>();
            internal Vector3[] boxCorners;
            internal Vector3[] partMeshVertices;
        }

        Snapshot Take()
        {
            var s = new Snapshot { guid = AssetDatabase.AssetPathToGUID(model) };
            var root = Model.transform;
            foreach (string name in NodeNames)
            {
                var t = Deep(root, name);
                s.model[name] = t.localToWorldMatrix;
                s.vertices[name] = t.GetComponent<MeshFilter>().sharedMesh.vertices.Select(v => t.localToWorldMatrix.MultiplyPoint3x4(v)).ToArray();
                Assert.IsTrue(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(t.gameObject, out _, out long id));
                s.ids[name] = id;
                Assert.IsTrue(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(t, out _, out long transformId));
                s.transformIds[name] = transformId;
                s.variant[name] = Deep(Variant, name).localToWorldMatrix;
                s.scene[name] = Deep(SceneRoot().transform, name).localToWorldMatrix;
            }
            s.partMeshVertices = Deep(root, "Part").GetComponent<MeshFilter>().sharedMesh.vertices;
            s.boxCorners = BoxCorners(Deep(Variant, "Part").GetComponent<BoxCollider>());
            using var document = FbxSourceDocument.Load(Path.GetFullPath(model));
            foreach (string name in NodeNames)
                s.fbx[name] = FbxPolygonCopy.Affine.Of(FindFbx(document.Scene.GetRootNode(), name).EvaluateGlobalTransform());
            return s;
        }

        GameObject SceneRoot() => SceneManager.GetSceneByPath(scenePath).GetRootGameObjects().Single();

        static Vector3[] BoxCorners(BoxCollider box)
        {
            var corners = new List<Vector3>();
            for (int i = 0; i < 8; i++)
            {
                var sign = new Vector3((i & 1) == 0 ? -.5f : .5f, (i & 2) == 0 ? -.5f : .5f, (i & 4) == 0 ? -.5f : .5f);
                corners.Add(box.transform.TransformPoint(box.center + Vector3.Scale(sign, box.size)));
            }
            return corners.ToArray();
        }

        static Transform Deep(Transform t, string name)
        {
            if (t.name == name) return t;
            foreach (Transform child in t)
            {
                var found = Deep(child, name);
                if (found != null) return found;
            }
            return null;
        }

        static FbxNode FindFbx(FbxNode node, string name)
        {
            if (node.GetName() == name) return node;
            for (int i = 0; i < node.GetChildCount(); i++)
            {
                var found = FindFbx(node.GetChild(i), name);
                if (found != null) return found;
            }
            return null;
        }

        static void AssertSame(Matrix4x4 expected, Matrix4x4 actual, string what)
        {
            for (int i = 0; i < 16; i++) Assert.AreEqual(expected[i], actual[i], 1e-4f, $"{what}: world matrix [{i % 4},{i / 4}]");
        }

        static void AssertSame(IReadOnlyList<Vector3> expected, IReadOnlyList<Vector3> actual, string what)
        {
            Assert.AreEqual(expected.Count, actual.Count, what);
            for (int i = 0; i < expected.Count; i++)
                Assert.That(Vector3.Distance(expected[i], actual[i]), Is.LessThan(1e-4f), $"{what} [{i}]: {expected[i]} -> {actual[i]}");
        }

        static void AssertSame(FbxPolygonCopy.Affine expected, FbxPolygonCopy.Affine actual, string what)
        {
            double scale = 1;
            foreach (double v in expected.linear.Concat(expected.translation)) scale = Math.Max(scale, Math.Abs(v));
            for (int i = 0; i < 9; i++) Assert.AreEqual(expected.linear[i], actual.linear[i], 1e-6 * scale, $"{what}: FBX global [{i / 3},{i % 3}]");
            for (int i = 0; i < 3; i++) Assert.AreEqual(expected.translation[i], actual.translation[i], 1e-6 * scale, $"{what}: FBX global translation [{i}]");
        }

        string[] Files => new[] { model, model + ".meta", variantPath, scenePath };

        // ── The tests ──

        [TestCase("Rrs")]
        [TestCase("RrsChildRescaledUnderScale2")]
        [TestCase("RrSsUnderNonUniform")]
        [TestCase("RrSsUnderMirror")]
        [TestCase("RSrsShearUnderNonUniform")]
        public void AMoveTheFileCannotHoldIsRefusedAndEveryFileLeftAsItWas(string name)
        {
            var (shape, why) = Refused(name);
            Build(shape);
            var before = Take();
            var bytes = Files.ToDictionary(f => f, File.ReadAllBytes);

            var outcome = FbxNodeRename.ApplyHierarchy(model, PartUnderMount);

            Assert.IsFalse(outcome.Done, "the move must be refused");
            StringAssert.Contains(why, outcome.refusal);
            Assert.AreEqual(0, outcome.renamed);
            CollectionAssert.IsEmpty(outcome.rebound);
            foreach (string file in Files) CollectionAssert.AreEqual(bytes[file], File.ReadAllBytes(file), $"{file} must be left as it was");
            Assert.AreSame(Model.transform, Deep(Model.transform, "Part").parent, "Part stays under the root");
            var after = Take();
            Assert.AreEqual(before.guid, after.guid);
            foreach (string node in NodeNames)
            {
                Assert.AreEqual(before.ids[node], after.ids[node], $"{node}: GameObject ID");
                Assert.AreEqual(before.transformIds[node], after.transformIds[node], $"{node}: Transform ID");
                AssertSame(before.model[node], after.model[node], node);
                AssertSame(before.fbx[node], after.fbx[node], node);
            }
        }

        [TestCase("RrSsChildRescaledUnderScale2")]
        [TestCase("RrsChildNotRescaled")]
        [TestCase("RSrsUnderNonUniform")]
        [TestCase("RSrsUnderMirror")]
        [TestCase("MirroredRrSsUnderScale2")]
        public void AMoveTheFileCanHoldKeepsEveryPlaceVertexColliderAndUseOfTheModel(string name)
        {
            var (shape, scaling) = Kept(name);
            Build(shape);
            var before = Take();
            string variantBefore = File.ReadAllText(variantPath);

            var outcome = FbxNodeRename.ApplyHierarchy(model, PartUnderMount);

            Assert.IsTrue(outcome.Done, outcome.refusal);
            Assert.AreEqual(1, outcome.renamed);
            CollectionAssert.IsEmpty(outcome.warnings);
            CollectionAssert.Contains(outcome.rebound, variantPath);
            CollectionAssert.Contains(outcome.rebound, scenePath);

            // The file: Part under Mount with the scaling that keeps it in place.
            using (var document = FbxSourceDocument.Load(Path.GetFullPath(model)))
            {
                var part = FindFbx(document.Scene.GetRootNode(), "Part");
                Assert.AreEqual("Mount", part.GetParent().GetName());
                Assert.AreEqual("Part", FindFbx(document.Scene.GetRootNode(), "Tip").GetParent().GetName());
                Assert.AreEqual(shape.part, part.InheritType.Get(), "the moved node keeps its inherit type");
                var s = part.LclScaling.Get();
                Assert.AreEqual(scaling.x, s.X, 1e-6, "Part's scaling X");
                Assert.AreEqual(scaling.y, s.Y, 1e-6, "Part's scaling Y");
                Assert.AreEqual(scaling.z, s.Z, 1e-6, "Part's scaling Z");
            }

            var after = Take();
            Assert.AreEqual(before.guid, after.guid, "the model's GUID");
            var root = Model.transform;
            Assert.AreEqual("Mount", Deep(root, "Part").parent.name);
            var unityPart = Deep(root, "Part");
            Assert.AreEqual(Mathf.Abs(scaling.x * scaling.y * scaling.z),
                Mathf.Abs(Matrix4x4.TRS(Vector3.zero, unityPart.localRotation, unityPart.localScale).determinant), 1e-4f,
                "Unity imports Part's new local scaling");
            foreach (string node in NodeNames)
            {
                AssertSame(before.fbx[node], after.fbx[node], node);
                AssertSame(before.model[node], after.model[node], $"{node} in the model");
                AssertSame(before.vertices[node], after.vertices[node], $"{node}'s world vertices");
                AssertSame(before.variant[node], after.variant[node], $"{node} in the variant (Tip's and Other's places overridden)");
                AssertSame(before.scene[node], after.scene[node], $"{node} in the scene");
            }
            // The mesh is the same: its vertices are not moved by the move, only its node.
            AssertSame(before.partMeshVertices, root.Find("Mount/Part").GetComponent<MeshFilter>().sharedMesh.vertices, "Part's mesh vertices");

            // FileID rebind: the moved objects took new IDs, and the variant names the new ones only
            // (Part's GameObject: its m_IsActive override and added components; Tip's Transform: its place override).
            string variantAfter = File.ReadAllText(variantPath);
            foreach (var (node, oldId, newId) in new[] { ("Part", before.ids["Part"], after.ids["Part"]),
                ("Tip", before.transformIds["Tip"], after.transformIds["Tip"]) })
            {
                Assert.AreNotEqual(oldId, newId, $"{node} moved in the hierarchy and takes a new ID");
                StringAssert.Contains($"fileID: {oldId}, guid: {before.guid}", variantBefore, $"the variant named {node} before");
                StringAssert.DoesNotContain($"fileID: {oldId}, guid: {before.guid}", variantAfter, $"the variant still names {node}'s old ID");
                StringAssert.Contains($"fileID: {newId}, guid: {before.guid}", variantAfter, $"the variant names {node}'s new ID");
            }
            Assert.AreNotEqual(before.transformIds["Part"], after.transformIds["Part"], "Part's Transform takes a new ID");
            Assert.AreNotEqual(before.ids["Tip"], after.ids["Tip"], "Tip's GameObject takes a new ID");
            foreach (string node in new[] { "Mount", "Other" })
            {
                Assert.AreEqual(before.ids[node], after.ids[node], $"{node}: GameObject ID");
                Assert.AreEqual(before.transformIds[node], after.transformIds[node], $"{node}: Transform ID");
            }

            // The variant: its objects follow the model's, with every override and added component.
            var variant = Variant;
            var variantPart = Deep(variant, "Part");
            Assert.AreEqual("Mount", variantPart.parent.name);
            Assert.AreSame(Deep(root, "Part").gameObject, PrefabUtility.GetCorrespondingObjectFromSource(variantPart.gameObject));
            Assert.AreSame(Deep(root, "Tip").gameObject, PrefabUtility.GetCorrespondingObjectFromSource(Deep(variant, "Tip").gameObject));
            Assert.IsFalse(variantPart.gameObject.activeSelf, "Part's m_IsActive override");
            var partMesh = Deep(root, "Part").GetComponent<MeshFilter>().sharedMesh;
            AssertSame(before.boxCorners, BoxCorners(variantPart.GetComponent<BoxCollider>()), "the BoxCollider added to Part");
            Assert.AreSame(partMesh, variantPart.GetComponent<MeshCollider>().sharedMesh, "the MeshCollider added to Part");
            Assert.AreSame(partMesh, Deep(variant, "Other").GetComponent<MeshCollider>().sharedMesh, "the MeshCollider of Part's mesh on Other");
            var overrides = PrefabUtility.GetPropertyModifications(variant.gameObject);
            Assert.IsTrue(overrides.Any(m => m.target == Deep(root, "Tip") && m.propertyPath.StartsWith("m_LocalPosition")), "Tip's place override");
            Assert.IsTrue(overrides.Any(m => m.target == Deep(root, "Part").gameObject && m.propertyPath == "m_IsActive"), "Part's m_IsActive override");

            // The scene, opened again: the variant's instance with the SphereCollider added to Tip.
            var scene = SceneManager.GetSceneByPath(scenePath);
            Assert.IsTrue(scene.isLoaded);
            Assert.IsFalse(scene.isDirty);
            var held = SceneRoot().transform;
            Assert.AreEqual("Mount", Deep(held, "Part").parent.name);
            var sphere = Deep(held, "Tip").GetComponent<SphereCollider>();
            Assert.IsNotNull(sphere, "the SphereCollider added to Tip in the scene");
            Assert.AreEqual(.25f, sphere.radius);
            Assert.IsNotNull(Deep(held, "Part").GetComponent<BoxCollider>(), "the variant's BoxCollider in the scene");
        }
    }
}
#endif
