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

namespace SashaRX.UnityMeshLab.Tests
{
    // The row report may retain stale counts, but Show must use current geometry and
    // the same mesh/group/channel as the preview. These tests need no GL context.
    public sealed class CleanupMeshCheckHighlightTests
    {
        const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        static readonly Type CheckType = typeof(CleanupTool).GetNestedType("MeshCheck", BindingFlags.NonPublic);
        readonly List<Object> owned = new List<Object>();
        CleanupTool tool;
        UvToolContext context;
        UvCanvasView canvas;
        WeldMode previousWeldMode;

        [SetUp]
        public void SetUp()
        {
            previousWeldMode = WeldSettings.Mode;
            WeldSettings.Mode = WeldMode.Strict;
            context = new UvToolContext { StandaloneMesh = true, PreviewLod = 0, PreviewUvChannel = 1 };
            canvas = new UvCanvasView();
            tool = new CleanupTool();
            tool.OnActivate(context, canvas);
        }

        [TearDown]
        public void TearDown()
        {
            tool?.OnDeactivate();
            canvas?.Cleanup();
            WeldSettings.Mode = previousWeldMode;
            foreach (var item in owned)
            {
                if (!item) continue;
                Undo.ClearUndo(item);
                Object.DestroyImmediate(item);
            }
            owned.Clear();
        }

        static object Check(string name) => Enum.Parse(CheckType, name);

        static object Field(object target, string name)
        {
            var field = target.GetType().GetField(name, Private);
            Assert.IsNotNull(field, name);
            return field.GetValue(target);
        }

        object Call(string name, params object[] arguments)
        {
            var method = typeof(CleanupTool).GetMethod(name, Private);
            Assert.IsNotNull(method, name);
            return method.Invoke(tool, arguments);
        }

        void Run(string row, bool fix) => Call("RunMeshRow", Check(row), fix);
        void Show(string row) => Call("SetShownCheck", Check(row));
        string State(string row) => Call("StateOf", Check(row)).ToString();
        IList Shapes => (IList)Field(tool, "shownShapes");
        string ShownRow => Field(tool, "shownCheck")?.ToString();
        FindingShape Shape(int index = 0) => (FindingShape)Field(Shapes[index], "shape");
        int UnusedCount => ((IList)Field(Field(tool, "meshReport"), "unusedVertEntries"))
            .Cast<object>().Sum(entry => (int)Field(entry, "count"));

        Mesh MakeMesh(string name, Vector3[] positions, int[] triangles)
        {
            var mesh = new Mesh { name = name, hideFlags = HideFlags.HideAndDontSave };
            owned.Add(mesh);
            mesh.vertices = positions;
            mesh.triangles = triangles;
            mesh.normals = Enumerable.Repeat(Vector3.forward, positions.Length).ToArray();
            mesh.uv = positions.Select(p => new Vector2(p.x * .1f, p.y * .1f)).ToArray();
            mesh.uv2 = positions.Select(p => new Vector2(.2f + p.x * .1f, .3f + p.y * .1f)).ToArray();
            return mesh;
        }

        MeshEntry AddEntry(Mesh mesh, string name = "RendererFallback", string group = "GroupA")
        {
            var go = new GameObject(name) { hideFlags = HideFlags.HideAndDontSave };
            owned.Add(go);
            var filter = go.AddComponent<MeshFilter>();
            filter.sharedMesh = mesh;
            var entry = new MeshEntry
            {
                renderer = go.AddComponent<MeshRenderer>(), meshFilter = filter,
                originalMesh = mesh, fbxMesh = mesh, meshGroupKey = group,
            };
            context.MeshEntries.Add(entry);
            return entry;
        }

        Mesh UnusedMesh() => MakeMesh("Unused", new[]
        {
            Vector3.zero, Vector3.right, Vector3.up, new Vector3(2, 2, 0),
        }, new[] { 0, 1, 2 });

        Mesh WeldMesh() => MakeMesh("FalseSeam", new[]
        {
            Vector3.zero, Vector3.right, new Vector3(1, 1, 0),
            Vector3.zero, new Vector3(1, 1, 0), Vector3.up, new Vector3(3, 3, 0),
        }, new[] { 0, 1, 2, 3, 4, 5 });

        bool TryUvs(object shown, out Vector2[] uv)
        {
            var arguments = new object[] { canvas, shown, null };
            bool valid = (bool)Call("TryGetShownUvs", arguments);
            uv = (Vector2[])arguments[2];
            return valid;
        }

        [Test]
        public void OtherRowFixRefreshesShownGeometryWhileItsCountStaysStale()
        {
            var mesh = MakeMesh("DegenerateAndUnused", new[]
            {
                Vector3.zero, Vector3.right, Vector3.up,
                new Vector3(2, 0, 0), new Vector3(3, 0, 0), new Vector3(4, 0, 0),
                new Vector3(5, 2, 0),
            }, new[] { 0, 1, 2, 3, 4, 5 });
            AddEntry(mesh);
            Call("ScanMesh");
            Show("Unused");
            Assert.AreEqual(1, UnusedCount);
            CollectionAssert.AreEqual(new[] { 6 }, Shape().points);

            Run("Degenerate", true);

            Assert.AreEqual("Stale", State("Unused"));
            Assert.AreEqual(1, UnusedCount, "Only the fixed row is rechecked; the old count stays labelled stale.");
            Assert.AreEqual("Unused", ShownRow);
            Assert.AreEqual(1, Shapes.Count);
            CollectionAssert.AreEqual(new[] { 3, 4, 5, 6 }, Shape().points,
                "The highlighted points must be reread after another row changes the mesh.");

            var vertices = mesh.vertices;
            var triangles = mesh.triangles;
            Run("Unused", false);

            Assert.AreEqual("Checked", State("Unused"));
            Assert.AreEqual(4, UnusedCount);
            CollectionAssert.AreEqual(vertices, mesh.vertices, "Check only updates the report and highlight.");
            CollectionAssert.AreEqual(triangles, mesh.triangles);
            CollectionAssert.AreEqual(new[] { 3, 4, 5, 6 }, Shape().points);

            Run("Unused", true);

            Assert.AreEqual(3, mesh.vertexCount);
            Assert.AreEqual("Checked", State("Unused"));
            Assert.AreEqual(0, UnusedCount);
            Assert.IsNull(ShownRow);
            Assert.IsEmpty(Shapes);
        }

        // A row on the root of a level may have a thousand meshes: only what the previews show is worked out.
        [Test]
        public void ShowReadsTheMeshesThePreviewsShowAndKeepsThem()
        {
            AddEntry(UnusedMesh(), group: "First");
            var second = AddEntry(UnusedMesh(), group: "Second");
            context.RepackPerMesh = true;
            context.IsolatedMeshGroup = 1;
            Run("Unused", false);

            Show("Unused");

            Assert.AreEqual(1, Shapes.Count, "The other mesh is hidden.");
            Assert.AreSame(second, Field(Shapes[0], "entry"));
            var shape = Shape();
            context.IsolatedMeshGroup = -1;
            Call("BuildShownShapes");
            Assert.AreEqual(2, Shapes.Count, "The previews turned to it since.");
            Assert.AreSame(shape, Shape(), "What was worked out stays.");
        }

        [Test]
        public void WhatIsDrawnOfARowGoesWithIt()
        {
            AddEntry(UnusedMesh());
            Run("Unused", false);
            Show("Unused");
            var meshes = (CleanupShapeMeshes)Field(tool, "shapeMeshes");
            var points = meshes.Meshes(Shape()).points;
            Assert.IsTrue(points);

            tool.OnDeactivate();

            Assert.IsFalse(points, "Another tab is shown.");
        }

        [Test]
        public void ShowTurnsThePreviewsToAMeshWithTheProblems()
        {
            var first = AddEntry(UnusedMesh(), group: "First");
            AddEntry(MakeMesh("Sound", new[] { Vector3.zero, Vector3.right, Vector3.up }, new[] { 0, 1, 2 }), group: "Second");
            context.RepackPerMesh = true;
            context.IsolatedMeshGroup = 1;
            Run("Unused", false);

            Call("ShowCheck", Check("Unused"));

            Assert.AreEqual(-1, context.IsolatedMeshGroup);
            Assert.AreEqual(1, Shapes.Count);
            Assert.AreSame(first, Field(Shapes[0], "entry"));
        }

        [UnityTest]
        public IEnumerator ADenseMeshIsWorkedOutOnAWorkerAndDrawnWhenItIsThere()
        {
            var mesh = UnusedMesh();
            mesh.triangles = Enumerable.Range(0, 24000).Select(i => i % 3).ToArray();
            AddEntry(mesh);
            Run("Unused", false);

            Show("Unused");

            var nothing = typeof(CleanupTool).GetProperty("NothingToDraw", Private);
            Assert.IsEmpty(Shapes, "The click does not wait for it.");
            Assert.IsFalse((bool)nothing.GetValue(tool), "It is not known yet.");
            double deadline = EditorApplication.timeSinceStartup + 10;
            while (Shapes.Count == 0 && EditorApplication.timeSinceStartup < deadline) yield return null;
            Assert.AreEqual(1, Shapes.Count);
            CollectionAssert.AreEqual(new[] { 3 }, Shape().points);

            Show("Unused");
            Assert.IsNotEmpty((IDictionary)Field(tool, "shapesAtWork"));
            while (PreviewWorkTicks.ActiveWorkers == 0 && EditorApplication.timeSinceStartup < deadline) yield return null;
            Call("ClearShownCheck");
            while (PreviewWorkTicks.ActiveWorkers > 0 && EditorApplication.timeSinceStartup < deadline) yield return null;
            Assert.AreEqual(0, PreviewWorkTicks.ActiveWorkers, "The worker is over, and its answer was taken or dropped.");
            yield return null;
            Assert.IsEmpty(Shapes, "What was at work is dropped with the row.");
        }

        [Test]
        public void ChangingWeldModeClearsOnlyTheWeldRowAndItsHighlight()
        {
            var mesh = WeldMesh();
            AddEntry(mesh);
            Call("ScanMesh");
            Show("Weld");
            CollectionAssert.AreEquivalent(new[] { 0, 2, 3, 4 }, Shape().points);
            var report = Field(tool, "meshReport");
            var vertices = mesh.vertices;
            var triangles = mesh.triangles;

            Call("SetWeldMode", WeldMode.ByPosition);

            Assert.AreEqual(WeldMode.ByPosition, WeldSettings.Mode);
            Assert.AreSame(report, Field(tool, "meshReport"));
            Assert.AreEqual("NotChecked", State("Weld"));
            Assert.IsEmpty((IList)Field(report, "weldCandidates"));
            foreach (string row in new[] { "EmptyChannels", "Degenerate", "Duplicates", "Unused" })
                Assert.AreEqual("Checked", State(row), row);
            Assert.AreEqual(1, UnusedCount);
            Assert.IsNull(ShownRow);
            Assert.IsEmpty(Shapes);
            CollectionAssert.AreEqual(vertices, mesh.vertices);
            CollectionAssert.AreEqual(triangles, mesh.triangles);

            Show("Unused");
            Call("SetWeldMode", WeldMode.Strict);

            Assert.AreEqual("Unused", ShownRow, "Changing Weld must preserve another row's highlight.");
            CollectionAssert.AreEqual(new[] { 6 }, Shape().points);
        }

        [Test]
        public void SettingTheCurrentWeldModeKeepsItsCheckedHighlight()
        {
            AddEntry(WeldMesh());
            Run("Weld", false);
            Show("Weld");
            var shape = Shape();

            Call("SetWeldMode", WeldMode.Strict);

            Assert.AreEqual("Checked", State("Weld"));
            Assert.AreEqual("Weld", ShownRow);
            Assert.AreSame(shape, Shape(), "An unchanged mode must not invalidate the checked result.");
        }

        // A job walks the meshes the mode found: a change under it would take them away.
        [Test]
        public void TheWeldModeStandsWhileAMeshJobRuns()
        {
            AddEntry(WeldMesh());
            Run("Weld", false);
            var found = (IList)Field(Field(tool, "meshReport"), "weldCandidates");
            Assert.IsNotEmpty(found);
            var job = new UiJob("Cleanup test").InSlices("Waiting", () => Enumerable.Repeat(0f, 10).GetEnumerator());
            Call("RunMeshJob", job, "Test");
            try
            {
                Assert.IsTrue(tool.Busy);
                Call("SetWeldMode", WeldMode.ByPosition);
                Assert.AreEqual(WeldMode.Strict, WeldSettings.Mode);
                Assert.IsNotEmpty(found);
                Assert.AreEqual("Checked", State("Weld"));
            }
            finally
            {
                job.Cancel();
                job.Advance();
            }
            Assert.IsFalse(tool.Busy);
            Call("SetWeldMode", WeldMode.ByPosition);
            Assert.AreEqual(WeldMode.ByPosition, WeldSettings.Mode);
        }

        [TestCase(true, 0, "GroupA", "GroupA", true)]
        [TestCase(true, 0, "GroupA", "GroupB", false)]
        [TestCase(false, 0, "GroupA", "GroupA", false)]
        [TestCase(true, 1, "GroupA", "GroupA", false)]
        [TestCase(true, 0, "GroupA", null, true)]
        [TestCase(true, 0, null, "RendererFallback", true)]
        [TestCase(true, 0, null, "GroupA", false)]
        public void HighlightVisibilityRespectsInclusionLodAndGroup(bool include, int lod,
            string group, string isolated, bool expected)
        {
            var entry = AddEntry(UnusedMesh(), group: group);
            entry.include = include;
            entry.lodIndex = lod;
            Assert.AreEqual(expected, Call("Previewed", entry, isolated));
        }

        [Test]
        public void IsolationUsesTheSameGroupKeysAsThePreview()
        {
            var first = AddEntry(UnusedMesh(), group: "First");
            var second = AddEntry(UnusedMesh(), group: "Second");
            context.RepackPerMesh = true;
            context.IsolatedMeshGroup = 1;
            string isolated = (string)Call("IsolatedGroupKey");

            Assert.AreEqual("Second", isolated);
            Assert.IsFalse((bool)Call("Previewed", first, isolated));
            Assert.IsTrue((bool)Call("Previewed", second, isolated));

            context.IsolatedMeshGroup = 2;
            Assert.IsNull(Call("IsolatedGroupKey"), "An absent group does not filter the preview.");
            // The previews filter by the picked group whatever Atlas per mesh says; the hub drops the pick
            // when it hides the list it was made in, and then nothing is filtered.
            context.IsolatedMeshGroup = -1;
            Assert.IsNull(Call("IsolatedGroupKey"));
        }

        [TestCase("repacked")]
        [TestCase("transferred")]
        public void UvHighlightRejectsAnotherDisplayedMeshWithTheSameVertexCount(string display)
        {
            var mesh = UnusedMesh();
            var entry = AddEntry(mesh);
            Run("Unused", false);
            Show("Unused");
            var shown = Shapes[0];
            Assert.IsTrue(TryUvs(shown, out var originalUvs));
            CollectionAssert.AreEqual(mesh.uv2, originalUvs);

            var other = Object.Instantiate(mesh);
            owned.Add(other);
            other.vertices = mesh.vertices.Reverse().ToArray();
            other.uv2 = mesh.uv2.Reverse().ToArray();
            if (display == "repacked") entry.repackedMesh = other;
            else
            {
                context.SourceLodIndex = 1;
                entry.transferredMesh = other;
            }

            Assert.AreEqual(mesh.vertexCount, other.vertexCount);
            Assert.AreSame(other, canvas.DisplayMesh(context, entry), "Exercise the canvas's actual display selection.");
            Assert.IsFalse(TryUvs(shown, out var wrongUvs));
            Assert.IsNull(wrongUvs, "The original indices have no correspondence in this displayed mesh.");

            canvas.DisplayMeshes.Clear();
            context.PreviewUvChannel = 0;
            Assert.AreSame(mesh, canvas.DisplayMesh(context, entry));
            Assert.IsTrue(TryUvs(shown, out var uv0));
            CollectionAssert.AreEqual(mesh.uv, uv0);
        }

        [Test]
        public void UvHighlightStandsOnTheReadableCopyTheCanvasDraws()
        {
            var mesh = UnusedMesh();
            var entry = AddEntry(mesh);
            Run("Unused", false);
            Show("Unused");
            var shown = Shapes[0];

            // What the hub draws of a model whose FBX has Read/Write off, as most have: a copy with the same vertices.
            var readable = Object.Instantiate(mesh);
            owned.Add(readable);
            canvas.DisplayMeshes[entry] = readable;
            Assert.AreSame(readable, canvas.DisplayMesh(context, entry), "Exercise the canvas's actual display selection.");
            Assert.IsTrue(TryUvs(shown, out var uvs));
            CollectionAssert.AreEqual(mesh.uv2, uvs);

            var repacked = Object.Instantiate(mesh);
            owned.Add(repacked);
            entry.repackedMesh = repacked;
            Assert.IsFalse(TryUvs(shown, out _), "The copy is of another mesh by now.");
        }

        [Test]
        public void UvHighlightUsesTheDisplayedChannelAndLightmapTransform()
        {
            var mesh = UnusedMesh();
            var entry = AddEntry(mesh);
            Run("Unused", false);
            Show("Unused");
            var shown = Shapes[0];
            context.PreviewUvChannel = 0;
            Assert.IsTrue(TryUvs(shown, out var uv0));
            CollectionAssert.AreEqual(mesh.uv, uv0);

            context.PreviewUvChannel = 1;
            canvas.CurrentPreviewMode = UvCanvasView.PreviewMode.Lightmap;
            entry.renderer.lightmapIndex = 0;
            entry.renderer.lightmapScaleOffset = new Vector4(.25f, .5f, .1f, .2f);
            Assert.IsTrue(TryUvs(shown, out var displayed));
            var expected = mesh.uv2.Select(p => new Vector2(p.x * .25f + .1f, p.y * .5f + .2f)).ToArray();
            CollectionAssert.AreEqual(expected, displayed);
        }

        [Test]
        public void UvHighlightRejectsMissingChannelAndChangedVertexCount()
        {
            var mesh = UnusedMesh();
            AddEntry(mesh);
            Run("Unused", false);
            Show("Unused");
            var shown = Shapes[0];
            context.PreviewUvChannel = 3;
            Assert.IsFalse(TryUvs(shown, out var absent));
            Assert.IsNull(absent);

            var positions = mesh.vertices.Concat(new[] { new Vector3(3, 3, 0) }).ToArray();
            mesh.Clear();
            mesh.vertices = positions;
            mesh.triangles = new[] { 0, 1, 2 };
            mesh.uv2 = positions.Select(p => new Vector2(p.x, p.y)).ToArray();
            canvas.ClearFrameCaches();
            context.PreviewUvChannel = 1;
            Assert.IsFalse(TryUvs(shown, out var outdated));
            Assert.IsNull(outdated);
        }
    }
}
