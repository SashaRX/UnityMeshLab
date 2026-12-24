using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace SashaRX.UnityMeshLab.Tests
{
    /// <summary>
    /// Cleanup on a model without a LODGroup: every mesh under a selected object, all as LOD0
    /// (CleanupTool.WithoutLodGroup.cs). Split / Merge and the hierarchy checks work on it;
    /// the LOD checks need a LODGroup and are left out.
    /// </summary>
    public sealed class CleanupWithoutLodGroupTests
    {
        const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        readonly List<Object> owned = new List<Object>();
        Material shared;

        [SetUp]
        public void SetUp()
        {
            shared = new Material(Shader.Find("Hidden/InternalErrorShader")) { name = "Shared" };
            owned.Add(shared);
        }

        [TearDown]
        public void TearDown()
        {
            foreach (var item in owned)
            {
                if (!item) continue;
                Undo.ClearUndo(item);
                Object.DestroyImmediate(item);
            }
            owned.Clear();
        }

        GameObject Node(string name, Transform parent = null, bool mesh = true, float x = 0f)
        {
            var go = new GameObject(name);
            if (parent) go.transform.SetParent(parent, false);
            else owned.Add(go);
            go.transform.localPosition = new Vector3(x, 0, 0);
            if (!mesh) return go;
            var quad = new Mesh
            {
                name = name,
                vertices = new[] { Vector3.zero, Vector3.right, Vector3.up, new Vector3(1, 1, 0) },
                uv = new[] { Vector2.zero, Vector2.right, Vector2.up, Vector2.one },
                triangles = new[] { 0, 2, 1, 1, 2, 3 },
            };
            quad.RecalculateNormals();
            owned.Add(quad);
            go.AddComponent<MeshFilter>().sharedMesh = quad;
            go.AddComponent<MeshRenderer>().sharedMaterial = shared;
            return go;
        }

        [Test]
        public void MergeOfAModelWithoutLodGroupKeepsTheNameAndReadsTheModelAgain()
        {
            var root = Node("Shelf", mesh: false);
            Node("Board", root.transform);
            Node("Leg", root.transform, x: 2f);
            var ctx = new UvToolContext();
            ctx.RefreshStandaloneHierarchy(root);
            Assert.AreEqual(2, ctx.MeshEntries.Count);

            var report = MeshSplitMerge.Scan(ctx);
            Assert.AreEqual(1, report.merge.Count, "Two meshes of one material are one merge.");
            report.merge[0].entries.Sort((a, b) => a.renderer.name == "Board" ? -1 : b.renderer.name == "Board" ? 1 : 0);
            Assert.AreEqual(1, MeshSplitMerge.MergeSameMaterial(ctx, report.merge, "merge"));

            Assert.IsTrue(ctx.StandaloneMesh, "The model is still shown without a LODGroup.");
            Assert.AreSame(root, ctx.StandaloneRoot);
            Assert.AreEqual(1, ctx.MeshEntries.Count, "The model is read again: the merged-away mesh is gone.");
            Assert.AreEqual("Board", ctx.MeshEntries[0].renderer.name, "Without a LODGroup the kept object keeps its name.");
            Assert.AreEqual(8, ctx.MeshEntries[0].meshFilter.sharedMesh.vertexCount);
        }

        [Test]
        public void MergeKeepsWhatHangsUnderAMergedAwayObject()
        {
            var root = Node("Shelf", mesh: false);
            var board = Node("Board", root.transform);
            var leg = Node("Leg", root.transform, x: 2f);
            var knob = Node("Knob", leg.transform, x: 1f);
            var other = new Material(shared) { name = "Brass" };
            owned.Add(other);
            knob.GetComponent<MeshRenderer>().sharedMaterial = other;
            var ctx = new UvToolContext();
            ctx.RefreshStandaloneHierarchy(root);
            Assert.AreEqual(3, ctx.MeshEntries.Count);

            var report = MeshSplitMerge.Scan(ctx);
            Assert.AreEqual(1, report.merge.Count, "The board and the leg share a material; the knob does not.");
            report.merge[0].entries.Sort((a, b) => a.renderer.name == "Board" ? -1 : b.renderer.name == "Board" ? 1 : 0);
            Assert.AreEqual(1, MeshSplitMerge.MergeSameMaterial(ctx, report.merge, "merge"));

            Assert.IsTrue(knob, "The knob under the merged-away leg stays.");
            Assert.IsTrue(leg, "The leg stays as the knob's container.");
            Assert.IsNull(leg.GetComponent<MeshRenderer>(), "The leg no longer draws its mesh: the board has it.");
            Assert.AreEqual(new Vector3(3, 0, 0), knob.transform.position, "The knob stays where it was.");
            CollectionAssert.AreEquivalent(new[] { "Board", "Knob" }, ctx.MeshEntries.Select(e => e.renderer.name).ToArray());
            Assert.IsTrue(board);
        }

        // Checked, then given another material: the merged object takes the group's one, so that object stays out of it.
        [Test]
        public void MergeLeavesOutAnObjectGivenAnotherMaterialSinceTheCheck()
        {
            var root = Node("Shelf", mesh: false);
            Node("Board", root.transform);
            Node("Back", root.transform, x: 4f);
            var leg = Node("Leg", root.transform, x: 2f).GetComponent<MeshRenderer>();
            var oak = new Material(shared) { name = "Oak" };
            owned.Add(oak);
            var ctx = new UvToolContext();
            ctx.RefreshStandaloneHierarchy(root);
            var report = MeshSplitMerge.Scan(ctx);
            Assert.AreEqual(3, report.merge.Single().entries.Count);
            leg.sharedMaterial = oak;

            LogAssert.Expect(LogType.Warning, new Regex("'Leg' is left out"));
            Assert.AreEqual(1, MeshSplitMerge.MergeSameMaterial(ctx, report.merge, "merge"));

            Assert.IsTrue(leg);
            Assert.AreSame(oak, leg.sharedMaterial);
            Assert.AreEqual(2, ctx.MeshEntries.Count, "The board with the back, and the leg.");
        }

        [Test]
        public void MergeOfAGroupWhoseMaterialsDifferNowChangesNothing()
        {
            var root = Node("Shelf", mesh: false);
            var board = Node("Board", root.transform).GetComponent<MeshRenderer>();
            var leg = Node("Leg", root.transform, x: 2f).GetComponent<MeshRenderer>();
            var oak = new Material(shared) { name = "Oak" };
            owned.Add(oak);
            var ctx = new UvToolContext();
            ctx.RefreshStandaloneHierarchy(root);
            var report = MeshSplitMerge.Scan(ctx);
            board.sharedMaterial = oak;

            LogAssert.Expect(LogType.Warning, new Regex("'Board' is left out"));
            Assert.AreEqual(0, MeshSplitMerge.MergeSameMaterial(ctx, report.merge, "merge"));

            Assert.AreSame(oak, board.sharedMaterial);
            Assert.AreSame(shared, leg.sharedMaterial);
            Assert.AreEqual(4, leg.GetComponent<MeshFilter>().sharedMesh.vertexCount);
        }

        // Replace Material, then Merge Selected: the merge offered before put the old material back.
        [Test]
        public void AReplacedMaterialIsTheOneTheMergeIsOfferedFor()
        {
            var root = Node("Shelf", mesh: false);
            Node("Board", root.transform);
            Node("Leg", root.transform, x: 2f);
            var oak = new Material(shared) { name = "Oak" };
            owned.Add(oak);
            var ctx = new UvToolContext();
            ctx.RefreshStandaloneHierarchy(root);
            var tool = new CleanupTool();
            tool.OnActivate(ctx, null);
            void Call(string method) => typeof(CleanupTool).GetMethod(method, Private).Invoke(tool, null);
            Material Offered() => ((List<MeshSplitMerge.MergeGroup>)typeof(CleanupTool).GetField("mergeCandidates", Private).GetValue(tool)).Single().material;
            Call("ScanSplitMerge");
            Assert.AreSame(shared, Offered());

            Assert.AreEqual(2, CleanupTool.ReplaceMaterial(ctx.MeshEntries, shared, oak, "replace"));
            Call("AfterMaterialsChanged");

            Assert.AreSame(oak, Offered());
            tool.OnDeactivate();
        }

        // A preview holds one material of its own in every slot: read from there, objects of any material are one merge, and the
        // merged object keeps the preview's material.
        [Test]
        public void AMaterialPreviewThatIsOnIsNotTakenForTheMaterials()
        {
            var root = Node("Shelf", mesh: false);
            var board = Node("Board", root.transform).GetComponent<MeshRenderer>();
            var leg = Node("Leg", root.transform, x: 2f).GetComponent<MeshRenderer>();
            TwoMaterials("Body", root.transform);
            var oak = new Material(shared) { name = "Oak" };
            owned.Add(oak);
            board.sharedMaterial = oak;
            var ctx = new UvToolContext();
            ctx.RefreshStandaloneHierarchy(root);
            var tool = new CleanupTool();
            tool.OnActivate(ctx, null);
            CheckerTexturePreview.Apply(ctx.MeshEntries.Select(e => (e.renderer, e.originalMesh)).ToList());
            try
            {
                Assert.AreSame(board.sharedMaterial, leg.sharedMaterial, "Both show the checker.");
                Assert.IsEmpty(MeshSplitMerge.Scan(ctx).merge);
                typeof(CleanupTool).GetMethod("ScanSplitMerge", Private).Invoke(tool, null);
                var words = (List<(string title, string note)>)typeof(CleanupTool).GetField("splitWords", Private).GetValue(tool);
                StringAssert.EndsWith("creates Body_Shared, Body_Second.", words.Single().note);
            }
            finally
            {
                CheckerTexturePreview.Restore();
                tool.OnDeactivate();
            }
        }

        // A quad of two submeshes, one triangle each, with two materials.
        GameObject TwoMaterials(string name, Transform parent = null)
        {
            var go = Node(name, parent);
            var mesh = go.GetComponent<MeshFilter>().sharedMesh;
            mesh.subMeshCount = 2;
            mesh.SetTriangles(new[] { 0, 2, 1 }, 0);
            mesh.SetTriangles(new[] { 1, 2, 3 }, 1);
            var second = new Material(shared) { name = "Second" };
            owned.Add(second);
            go.GetComponent<MeshRenderer>().sharedMaterials = new[] { shared, second };
            return go;
        }

        static void SplitAll(UvToolContext ctx)
        {
            var report = MeshSplitMerge.Scan(ctx);
            Assert.AreEqual(1, report.split.Count, "One mesh of two materials is one split.");
            Assert.AreEqual(1, MeshSplitMerge.SplitByMaterial(ctx, report.split, "split"));
        }

        [Test]
        public void SplitOfAMeshShownAloneKeepsItsPartsShown()
        {
            var go = TwoMaterials("Barrel");
            go.transform.localPosition = new Vector3(3, 0, 0);
            var ctx = new UvToolContext();
            ctx.RefreshStandalone(go.GetComponent<MeshRenderer>());
            SplitAll(ctx);

            Assert.IsTrue(go, "The mesh's object stays as the container of its parts.");
            Assert.IsNull(go.GetComponent<MeshRenderer>(), "The container no longer draws the whole mesh.");
            Assert.IsTrue(ctx.StandaloneMesh, "The parts are still shown.");
            Assert.AreSame(go, ctx.StandaloneRoot, "The container is the model now.");
            Assert.AreEqual(2, ctx.MeshEntries.Count);
            foreach (var e in ctx.MeshEntries)
            {
                Assert.AreSame(go.transform, e.renderer.transform.parent, e.renderer.name);
                Assert.AreEqual(new Vector3(3, 0, 0), e.renderer.transform.position, "A part stays where the mesh was.");
            }
        }

        [Test]
        public void SplitOfTheShownModelsOwnMeshKeepsItsPartsInsideTheModel()
        {
            var root = TwoMaterials("Crate");
            Node("Lid", root.transform, x: 2f);
            var ctx = new UvToolContext();
            ctx.RefreshStandaloneHierarchy(root);
            Assert.AreEqual(2, ctx.MeshEntries.Count);
            SplitAll(ctx);

            Assert.AreSame(root, ctx.StandaloneRoot);
            Assert.AreEqual(3, ctx.MeshEntries.Count, "The lid and the two parts of the crate's own mesh.");
            Assert.IsTrue(ctx.MeshEntries.TrueForAll(e => e.renderer.transform.IsChildOf(root.transform)));
        }

        [Test]
        public void SplitOfAMeshUnderTheShownRootGoesBesideIt()
        {
            var root = Node("Shelf", mesh: false);
            TwoMaterials("Board", root.transform);
            var ctx = new UvToolContext();
            ctx.RefreshStandaloneHierarchy(root);
            SplitAll(ctx);

            Assert.AreSame(root, ctx.StandaloneRoot);
            Assert.AreEqual(2, ctx.MeshEntries.Count, "The two parts of the board, beside where it was.");
            Assert.IsTrue(ctx.MeshEntries.TrueForAll(e => e.renderer.transform.parent == root.transform));
            Assert.IsNull(root.transform.Find("Board"), "The board without other children or components is gone.");
        }

        // A crate of two materials with a lid and a hook of one, ready to be split and merged: the ticked ones of both.
        UvToolContext Crate(out GameObject root, out MeshSplitMerge.Report report)
        {
            root = Node("Crate", mesh: false);
            TwoMaterials("Body", root.transform);
            Node("Lid", root.transform, x: 2f);
            Node("Hook", root.transform, x: 4f);
            var ctx = new UvToolContext();
            ctx.RefreshStandaloneHierarchy(root);
            report = MeshSplitMerge.Scan(ctx);
            Assert.AreEqual(1, report.split.Count);
            Assert.AreEqual(1, report.merge.Count);
            return ctx;
        }

        static IEnumerator<float> Steps(bool split, UvToolContext ctx, MeshSplitMerge.Report report, System.Func<bool> stands, System.Action<int> done)
            => split ? MeshSplitMerge.SplitSteps(ctx, report.split, "split", stands, done) : MeshSplitMerge.MergeSteps(ctx, report.merge, "merge", stands, done);

        static string[] Shown(GameObject root) => root.GetComponentsInChildren<MeshFilter>()
            .Select(f => $"{f.name} {f.sharedMesh.GetInstanceID()} {f.sharedMesh.subMeshCount}").ToArray();

        static int[] LoadedMeshes() => Resources.FindObjectsOfTypeAll<Mesh>().Select(m => m.GetInstanceID()).ToArray();

        // Cancel can come after any step but the last one, which changes the scene.
        [Test]
        public void ASplitOrMergeStoppedBeforeItsLastStepChangesNothing([Values] bool split)
        {
            var ctx = Crate(out var root, out var report);
            var shown = Shown(root);
            var loaded = LoadedMeshes();
            int undo = Undo.GetCurrentGroup();
            int count = 0;
            using (var whole = Steps(split, ctx, report, () => false, _ => Assert.Fail("Nothing was done.")))
            {
                LogAssert.Expect(LogType.Warning, new Regex("the model was read again"));
                while (whole.MoveNext()) count++;
            }
            Assert.Greater(count, 1, "The meshes are made in steps before the scene is changed.");
            CollectionAssert.AreEquivalent(loaded, LoadedMeshes(), "A model read again meanwhile gets nothing.");

            using (var stopped = Steps(split, ctx, report, null, _ => Assert.Fail("Nothing was done.")))
            {
                for (int i = 0; i < count; i++) Assert.IsTrue(stopped.MoveNext());
                Assert.Greater(LoadedMeshes().Length, loaded.Length, "The new meshes wait for the last step.");
                CollectionAssert.AreEqual(shown, Shown(root));
            }
            CollectionAssert.AreEqual(shown, Shown(root));
            CollectionAssert.AreEquivalent(loaded, LoadedMeshes(), "The new meshes go with the run.");
            Assert.AreEqual(undo, Undo.GetCurrentGroup());
        }

        [Test]
        public void ASplitOrMergeIsOneUndoStepOfItsOwn([Values] bool split)
        {
            var ctx = Crate(out var root, out var report);
            Undo.IncrementCurrentGroup();
            Undo.RecordObject(root.transform, "move");
            root.transform.position = Vector3.one;
            var shown = Shown(root);
            var before = root.GetComponentsInChildren<MeshFilter>().Select(f => f.sharedMesh).ToList();
            int done = 0;
            using (var steps = Steps(split, ctx, report, () => true, count => done = count))
                while (steps.MoveNext()) CollectionAssert.AreEqual(shown, Shown(root));
            Assert.AreEqual(1, done);
            CollectionAssert.AreNotEqual(shown, Shown(root));
            Assert.IsTrue(root.GetComponentsInChildren<MeshFilter>().All(f => f.sharedMesh.hideFlags == HideFlags.None));
            var made = root.GetComponentsInChildren<MeshFilter>().Select(f => f.sharedMesh).Except(before).ToList();
            Assert.AreEqual(split ? 2 : 1, made.Count);

            Undo.PerformUndo();

            CollectionAssert.AreEquivalent(shown, Shown(root));
            Assert.IsTrue(made.TrueForAll(mesh => mesh == null), "The meshes it made go with their objects.");
            Assert.AreEqual(Vector3.one, root.transform.position, "The move before it is a step of its own.");
        }

        // The line under a tick promises the objects by name: the ones that are made then.
        [Test]
        public void TheLineOfASplitOrMergeNamesWhatItMakes()
        {
            var ctx = Crate(out _, out var report);
            var tool = new CleanupTool();
            tool.OnActivate(ctx, null);
            (string title, string note) Words(string list) => ((List<(string title, string note)>)typeof(CleanupTool).GetField(list, Private).GetValue(tool)).Single();
            typeof(CleanupTool).GetMethod("ScanSplitMerge", Private).Invoke(tool, null);

            Assert.AreEqual(("LOD0 Body: 2 materials", "Removes Body; creates Body_Shared, Body_Second."), Words("splitWords"));
            Assert.AreEqual("LOD0 \"Shared\": 2 objects", Words("mergeWords").title);
            string kept = report.merge[0].entries[0].renderer.name;
            StringAssert.EndsWith($"; creates {kept} (8 v).", Words("mergeWords").note);
            Assert.AreEqual(1, MeshSplitMerge.MergeSameMaterial(ctx, report.merge, "merge"));
            Assert.AreEqual(1, MeshSplitMerge.SplitByMaterial(ctx, MeshSplitMerge.Scan(ctx).split, "split"));
            CollectionAssert.AreEquivalent(new[] { "Body_Shared", "Body_Second", kept }, ctx.MeshEntries.Select(e => e.renderer.name).ToArray());
            tool.OnDeactivate();
        }

        // The preview's own material is in the slots until the last step turns it off: no object was given another one.
        [Test]
        public void APreviewTurnedOnWhileTheMergeRunsLeavesNoObjectOut()
        {
            var ctx = Crate(out var root, out var report);
            var renderers = ctx.MeshEntries.Select(e => (e.renderer, e.originalMesh)).ToList();
            int done = 0;
            using var steps = MeshSplitMerge.MergeSteps(ctx, report.merge, "merge", null, count => done = count);
            Assert.IsTrue(steps.MoveNext());
            CheckerTexturePreview.Apply(renderers);
            try
            {
                Assert.AreNotSame(shared, root.transform.Find("Hook").GetComponent<Renderer>().sharedMaterial, "The checker is on.");
                Assert.IsTrue(steps.MoveNext());
                Assert.IsFalse(steps.MoveNext());
            }
            finally { CheckerTexturePreview.Restore(); }

            Assert.AreEqual(1, done);
            Assert.AreSame(shared, ctx.MeshEntries.Single(e => e.renderer.name != "Body").renderer.sharedMaterial);
        }

        [Test]
        public void AnObjectMovedWhileTheMergeRanKeepsItsPlace()
        {
            var ctx = Crate(out var root, out var report);
            var shown = Shown(root);
            int done = -1;
            using var steps = MeshSplitMerge.MergeSteps(ctx, report.merge, "merge", null, count => done = count);
            for (int i = 0; i < 2; i++) Assert.IsTrue(steps.MoveNext());
            root.transform.Find("Hook").localPosition = Vector3.up;

            LogAssert.Expect(LogType.Warning, new Regex("was changed while the merge ran"));
            Assert.IsFalse(steps.MoveNext());

            Assert.AreEqual(0, done);
            CollectionAssert.AreEqual(shown, Shown(root));
        }

        // The parts are taken from the mesh over several frames: what is left of one that changed between them is no part.
        [Test]
        public void AMeshChangedWhileItsPartsAreMadeStaysWhole([Values] bool gone)
        {
            var ctx = Crate(out var root, out var report);
            var filter = root.transform.Find("Body").GetComponent<MeshFilter>();
            var loaded = LoadedMeshes();
            int done = -1;
            using (var steps = MeshSplitMerge.SplitSteps(ctx, report.split, "split", null, count => done = count))
            {
                for (int i = 0; i < 3; i++) Assert.IsTrue(steps.MoveNext());
                Assert.AreEqual(loaded.Length + 1, LoadedMeshes().Length, "The first of its two parts is made.");
                if (gone) Object.DestroyImmediate(filter.sharedMesh);
                else
                {
                    filter.sharedMesh.subMeshCount = 1;
                    EditorUtility.SetDirty(filter.sharedMesh);
                }

                LogAssert.Expect(LogType.Warning, new Regex("'Body' was changed while the split ran"));
                while (steps.MoveNext()) Assert.AreEqual(1, root.GetComponentsInChildren<MeshFilter>().Count(f => f.name == "Body"));
            }

            Assert.AreEqual(0, done);
            Assert.AreEqual(3, root.GetComponentsInChildren<MeshFilter>().Length, "The body, the lid and the hook.");
            Assert.AreEqual(loaded.Length - (gone ? 1 : 0), LoadedMeshes().Length, "The part made before goes with the run.");
        }

        [Test]
        public void HierarchyScanOfAModelWithoutLodGroupLeavesTheLodChecksOut()
        {
            var root = Node("Crate_LOD0", mesh: false);
            Node("Crate_LOD1", root.transform);
            Node("Lid.001", root.transform, x: 2f);
            var ctx = new UvToolContext();
            ctx.RefreshStandaloneHierarchy(root);
            var tool = new CleanupTool();
            tool.OnActivate(ctx, null);

            typeof(CleanupTool).GetMethod("ScanScene", Private).Invoke(tool, null);
            var issues = (System.Collections.IList)typeof(CleanupTool).GetField("sceneIssues", Private).GetValue(tool);
            var kinds = issues.Cast<object>().Select(i => i.GetType().GetField("kind").GetValue(i).ToString()).ToList();
            CollectionAssert.AreEqual(new[] { "InvalidChars" }, kinds,
                "Only the name with a dot: no orphaned LOD, LODGroup or root-name finding without a LODGroup.");
        }

        [Test]
        public void ASingleMeshShownAloneIsTheModel()
        {
            var go = Node("Barrel");
            var ctx = new UvToolContext();
            ctx.RefreshStandalone(go.GetComponent<MeshRenderer>());
            var tool = new CleanupTool();
            tool.OnActivate(ctx, null);
            var root = (Transform)typeof(CleanupTool).GetProperty("ModelRoot", Private).GetValue(tool);
            Assert.AreSame(go.transform, root);
        }
    }
}
