using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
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
