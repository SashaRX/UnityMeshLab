using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SashaRX.UnityMeshLab.Tests
{
    // Run the same row action that the delayed GUI button invokes, on real meshes.
    // In particular, a cached OK result must not authorize a fix discovered by Check.
    [NonParallelizable]
    public sealed class CleanupMeshCheckTests
    {
        const BindingFlags Private = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        static readonly Type CheckType = typeof(CleanupTool).GetNestedType("MeshCheck", BindingFlags.NonPublic);
        static readonly string[] Rows = Enum.GetNames(CheckType);
        readonly List<Object> owned = new List<Object>();
        CleanupTool tool;
        UvToolContext context;
        MeshEntry entry;
        Mesh mesh;

        static object Get(object target, string field) => target.GetType().GetField(field, Private).GetValue(target);
        static object Call(object target, string method, params object[] args)
            => target.GetType().GetMethod(method, Private).Invoke(target, args);
        static object Check(string row) => Enum.Parse(CheckType, row);
        object Report => Get(tool, "meshReport");
        string State(string row) => Call(tool, "StateOf", Check(row)).ToString();
        bool HasIssues(string row) => (bool)Call(tool, "HasIssues", Check(row));
        bool OffersFix(string row) => (bool)Call(tool, "OffersFix", Check(row));
        void Run(string row, bool fix) => Call(tool, "RunMeshRow", Check(row), fix);
        int UnusedCount => ((IList)Get(Report, "unusedVertEntries")).Cast<object>().Sum(item => (int)Get(item, "count"));

        void MarkEdited(params string[] rows)
        {
            var checks = Array.CreateInstance(CheckType, rows.Length);
            for (int i = 0; i < rows.Length; i++) checks.SetValue(Check(rows[i]), i);
            Call(tool, "AfterMeshEdit", (object)checks);
        }

        [TearDown]
        public void Cleanup()
        {
            tool?.OnDeactivate();
            foreach (var item in owned)
            {
                if (!item) continue;
                Undo.ClearUndo(item);
                Object.DestroyImmediate(item);
            }
            owned.Clear();
        }

        void OpenMesh(Vector3[] vertices, int[] triangles)
        {
            mesh = new Mesh { name = "CleanupCheckFixture", vertices = vertices, triangles = triangles };
            owned.Add(mesh);
            mesh.normals = Enumerable.Repeat(Vector3.forward, vertices.Length).ToArray();
            mesh.tangents = Enumerable.Repeat(new Vector4(1, 0, 0, 1), vertices.Length).ToArray();
            mesh.colors = Enumerable.Repeat(new Color(.3f, .5f, .7f, 1f), vertices.Length).ToArray();
            // All channels are nonzero; duplicate positions deliberately carry identical data.
            for (int channel = 0; channel < 8; channel++)
                mesh.SetUVs(channel, vertices.Select(v => new Vector2(v.x, v.y) * .125f + Vector2.one * (channel + 1) * .01f).ToList());
            var go = new GameObject("CleanupCheckFixture_LOD0");
            owned.Add(go);
            var filter = go.AddComponent<MeshFilter>();
            filter.sharedMesh = mesh;
            entry = new MeshEntry { renderer = go.AddComponent<MeshRenderer>(), meshFilter = filter,
                originalMesh = mesh, fbxMesh = mesh, lodIndex = 0 };
            context = new UvToolContext { StandaloneMesh = true };
            context.MeshEntries.Add(entry);
            tool = new CleanupTool();
            tool.OnActivate(context, null);
        }

        void OpenDegenerateMesh()
            => OpenMesh(new[] { Vector3.zero, Vector3.right, Vector3.up,
                new Vector3(2, 0, 0), new Vector3(3, 0, 0), new Vector3(4, 0, 0) },
                new[] { 0, 1, 2, 3, 4, 5 });

        void OpenMeshWithEveryIssue()
        {
            OpenMesh(new[] { Vector3.zero, Vector3.right, Vector3.up,
                new Vector3(2, 0, 0), new Vector3(3, 0, 0), new Vector3(4, 0, 0),
                Vector3.zero, Vector3.right, Vector3.up, new Vector3(5, 5, 0) },
                new[] { 0, 1, 2, 3, 4, 5, 6, 7, 8 });
            mesh.SetUVs(7, Enumerable.Repeat(Vector2.zero, mesh.vertexCount).ToList());
        }

        // Check must preserve data, assignments, dirty state, mesh lifetime, notifications
        // and the current Undo group. The Undo fixture also tests the actual Undo/Redo stack.
        void AssertReadOnly(Action action)
        {
            var before = TransferMeshSnapshot.Capture(mesh);
            var bounds = mesh.bounds;
            var indexFormat = mesh.indexFormat;
            int blendShapes = mesh.blendShapeCount;
            var original = entry.originalMesh;
            var source = entry.fbxMesh;
            var sceneEdit = entry.sceneEditMesh;
            var displayed = entry.meshFilter.sharedMesh;
            int meshDirty = EditorUtility.GetDirtyCount(mesh);
            int filterDirty = EditorUtility.GetDirtyCount(entry.meshFilter);
            int group = Undo.GetCurrentGroup();
            string groupName = Undo.GetCurrentGroupName();
            var meshes = Resources.FindObjectsOfTypeAll<Mesh>().Select(m => m.GetInstanceID()).ToArray();
            int changes = 0;
            void Changed(Mesh changed) { if (changed == mesh) changes++; }
            VertexChannels.Changed += Changed;
            try { action(); }
            finally { VertexChannels.Changed -= Changed; }

            CollectionAssert.AreEqual(before, TransferMeshSnapshot.Capture(mesh));
            Assert.AreEqual(bounds, mesh.bounds);
            Assert.AreEqual(indexFormat, mesh.indexFormat);
            Assert.AreEqual(blendShapes, mesh.blendShapeCount);
            Assert.AreSame(original, entry.originalMesh);
            Assert.AreSame(source, entry.fbxMesh);
            Assert.AreSame(sceneEdit, entry.sceneEditMesh);
            Assert.AreSame(displayed, entry.meshFilter.sharedMesh);
            Assert.AreEqual(meshDirty, EditorUtility.GetDirtyCount(mesh));
            Assert.AreEqual(filterDirty, EditorUtility.GetDirtyCount(entry.meshFilter));
            Assert.AreEqual(group, Undo.GetCurrentGroup());
            Assert.AreEqual(groupName, Undo.GetCurrentGroupName());
            Assert.Zero(changes, "a check emits no mesh rewrite notification");
            CollectionAssert.AreEquivalent(meshes,
                Resources.FindObjectsOfTypeAll<Mesh>().Select(m => m.GetInstanceID()).ToArray(),
                "a check retains no new mesh and destroys no existing mesh");
        }

        [Test]
        public void DegenerateFixMakesCleanUnusedRowStale_CheckFindsVerticesWithoutRemovingThem()
        {
            OpenDegenerateMesh();
            Call(tool, "ScanMesh");
            var report = Report;
            Assert.Zero(UnusedCount, "every vertex is referenced before the face fix");
            Assert.IsFalse(OffersFix("Unused"), "the unused row is labelled Check");
            Assert.IsTrue(OffersFix("Degenerate"));

            Undo.IncrementCurrentGroup();
            Run("Degenerate", true);
            Assert.AreSame(report, Report, "a per-row fix keeps the report");
            Assert.AreEqual(6, mesh.vertexCount);
            CollectionAssert.AreEqual(new[] { 0, 1, 2 }, mesh.triangles);
            Assert.AreEqual("Checked", State("Degenerate"));
            Assert.IsFalse(HasIssues("Degenerate"));
            Assert.AreEqual("Stale", State("Weld"));
            Assert.AreEqual("Stale", State("Duplicates"));
            Assert.AreEqual("Checked", State("EmptyChannels"));
            Assert.AreEqual("Stale", State("Unused"));
            Assert.Zero(UnusedCount, "a stale row keeps its previous OK result");

            bool clickedFix = OffersFix("Unused");
            Assert.IsFalse(clickedFix, "capture the action shown on the button before checking");
            AssertReadOnly(() => Run("Unused", clickedFix));
            Assert.AreEqual("Checked", State("Unused"));
            Assert.AreEqual(3, UnusedCount);
            Assert.IsTrue(OffersFix("Unused"), "only the next click is labelled Fix");
            Assert.AreSame(report, Report);
            Assert.AreEqual("Stale", State("Weld"), "Check does not rescan other rows");
            Assert.AreEqual("Stale", State("Duplicates"));
            AssertReadOnly(() => Run("Unused", false));

            Undo.IncrementCurrentGroup();
            Run("Unused", OffersFix("Unused"));
            Assert.AreEqual(3, mesh.vertexCount, "an explicit Fix removes the unused vertices");
            CollectionAssert.AreEqual(new[] { 0, 1, 2 }, mesh.triangles);
            Assert.Zero(UnusedCount);
            Assert.IsFalse(OffersFix("Unused"));
            Assert.AreEqual("Checked", State("Unused"));
            Assert.AreEqual("Checked", State("Degenerate"));
            Assert.AreEqual("Stale", State("EmptyChannels"));
            Assert.AreSame(report, Report);
        }

        [TestCase("Weld")]
        [TestCase("EmptyChannels")]
        [TestCase("Degenerate")]
        [TestCase("Duplicates")]
        [TestCase("Unused")]
        public void FirstCheckOnlyReadsItsRowAndLeavesOtherRowsNotChecked(string row)
        {
            OpenMeshWithEveryIssue();
            Assert.AreEqual("NotChecked", State(row));
            Assert.IsFalse(OffersFix(row));
            AssertReadOnly(() => Run(row, OffersFix(row)));
            Assert.AreEqual("Checked", State(row));
            Assert.IsTrue(HasIssues(row), "the fixture exercises a fixable finding in every row");
            Assert.IsTrue(OffersFix(row));
            foreach (string other in Rows.Where(other => other != row))
            {
                Assert.AreEqual("NotChecked", State(other), other);
                Assert.IsFalse(HasIssues(other), other + " was not read");
                Assert.IsFalse(OffersFix(other), other);
            }
        }

        [Test]
        public void CheckIsReadOnlyEvenWhenFixIsOffered(
            [Values("Weld", "EmptyChannels", "Degenerate", "Duplicates", "Unused")] string row,
            [Values(false, true)] bool stale)
        {
            OpenMeshWithEveryIssue();
            Call(tool, "ScanMesh");
            var report = Report;
            if (stale) MarkEdited(row);
            Assert.AreEqual(stale ? "Stale" : "Checked", State(row));
            Assert.IsTrue(OffersFix(row));

            AssertReadOnly(() => Run(row, false));

            Assert.AreSame(report, Report);
            Assert.AreEqual("Checked", State(row));
            Assert.IsTrue(HasIssues(row));
            Assert.IsTrue(OffersFix(row));
            foreach (string other in Rows.Where(other => other != row))
                Assert.AreEqual("Checked", State(other), other);
        }

        [Test]
        public void CheckRefreshesEvenACheckedRowWithoutAffectingOtherRows()
        {
            OpenDegenerateMesh();
            Call(tool, "ScanMesh");
            Assert.Zero(UnusedCount);
            mesh.triangles = new[] { 0, 1, 2 };
            // An external edit did not notify Cleanup. Check must still read the mesh.
            Assert.AreEqual("Checked", State("Unused"));
            AssertReadOnly(() => Run("Unused", false));
            Assert.AreEqual(3, UnusedCount);
            Assert.IsTrue(HasIssues("Degenerate"), "only Unused was checked again");
        }

        [Test]
        public void StaleFixRechecksAndSkipsMutationWhenTheIssueHasDisappeared()
        {
            OpenDegenerateMesh();
            mesh.triangles = new[] { 0, 1, 2 };
            Call(tool, "ScanMesh");
            Assert.AreEqual(3, UnusedCount);
            mesh.triangles = new[] { 0, 1, 2, 3, 4, 5 };
            MarkEdited("Unused", "Degenerate");
            Assert.AreEqual("Stale", State("Unused"));
            Assert.IsTrue(OffersFix("Unused"), "the stale button still reflects the earlier finding");

            AssertReadOnly(() => Run("Unused", true));

            Assert.Zero(UnusedCount);
            Assert.AreEqual("Checked", State("Unused"));
            Assert.AreEqual("Stale", State("Degenerate"));
            Assert.IsFalse(OffersFix("Unused"));
        }

        [Test]
        public void StaleFixIncludesVerticesMadeUnusedSinceItsPreviousCheck()
        {
            OpenMeshWithEveryIssue();
            Call(tool, "ScanMesh");
            Assert.AreEqual(1, UnusedCount);
            Undo.IncrementCurrentGroup();
            Run("Degenerate", true);
            Assert.AreEqual("Stale", State("Unused"));
            Assert.AreEqual(1, UnusedCount, "the cached count is intentionally stale");
            Assert.IsTrue(OffersFix("Unused"));

            Undo.IncrementCurrentGroup();
            Run("Unused", true);

            Assert.AreEqual(6, mesh.vertexCount, "Fix removes all four now-unused vertices");
            Assert.Zero(UnusedCount);
            Assert.AreEqual("Checked", State("Unused"));
        }

        [Test]
        public void AFaceFixDoesNotMarkNeverCheckedRowsStale()
        {
            OpenDegenerateMesh();
            Run("Degenerate", false);
            Undo.IncrementCurrentGroup();
            Run("Degenerate", true);
            foreach (string row in Rows.Where(row => row != "Degenerate"))
            {
                Assert.AreEqual("NotChecked", State(row), row);
                Assert.IsFalse(OffersFix(row));
            }
            AssertReadOnly(() => Run("Unused", false));
            Assert.AreEqual(3, UnusedCount);
        }

        [Test]
        public void ZeroColorsStayAnIssueButDoNotOfferFixAfterEmptyUvsAreStripped()
        {
            OpenDegenerateMesh();
            mesh.colors = new Color[mesh.vertexCount];
            mesh.SetUVs(7, Enumerable.Repeat(Vector2.zero, mesh.vertexCount).ToList());
            Run("EmptyChannels", false);
            Assert.IsTrue(OffersFix("EmptyChannels"));
            Undo.IncrementCurrentGroup();
            Run("EmptyChannels", true);
            Assert.IsTrue(HasIssues("EmptyChannels"), "zero colours may encode full occlusion and stay");
            Assert.IsFalse(OffersFix("EmptyChannels"), "the remaining finding offers Check");
            CollectionAssert.AreEqual(new Color[mesh.vertexCount], mesh.colors);
            AssertReadOnly(() => Run("EmptyChannels", OffersFix("EmptyChannels")));
        }

        [TestCase("Degenerate")]
        [TestCase("Duplicates")]
        [TestCase("Unused")]
        public void BlendShapeFindingsOfferCheckAndKeepTheirGeometry(string row)
        {
            OpenMeshWithEveryIssue();
            var deltas = Enumerable.Repeat(new Vector3(.1f, .2f, .3f), mesh.vertexCount).ToArray();
            mesh.AddBlendShapeFrame("KeepMe", 100, deltas, new Vector3[mesh.vertexCount], new Vector3[mesh.vertexCount]);
            Run(row, false);
            Assert.IsTrue(HasIssues(row));
            Assert.IsFalse(OffersFix(row));
            AssertReadOnly(() => Run(row, OffersFix(row)));
            var actualDeltas = new Vector3[mesh.vertexCount];
            mesh.GetBlendShapeFrameVertices(0, 0, actualDeltas, null, null);
            CollectionAssert.AreEqual(deltas, actualDeltas);
        }
    }
}
