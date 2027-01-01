using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace SashaRX.MeshLab.Tests
{
    public class UvCanvasViewTests
    {
        readonly List<Object> owned = new List<Object>();
        UvCanvasView canvas;

        [SetUp]
        public void SetUp() => canvas = new UvCanvasView { LastCanvasRect = new Rect(0, 0, 400, 400) };

        [TearDown]
        public void TearDown()
        {
            canvas.Cleanup();
            foreach (var item in owned) if (item) Object.DestroyImmediate(item);
            owned.Clear();
        }

        // A square whose UV2 fills the whole of the 0-1 tile.
        MeshEntry Square(out UvToolContext ctx, bool rendered = false)
        {
            var uv = new[] { Vector2.zero, Vector2.right, Vector2.one, Vector2.up };
            var mesh = new Mesh { name = "Square", vertices = new[] { Vector3.zero, Vector3.right, new Vector3(1, 1), Vector3.up }, uv = uv, uv2 = uv,
                triangles = new[] { 0, 1, 2, 0, 2, 3 } };
            owned.Add(mesh);
            var entry = new MeshEntry { originalMesh = mesh, include = true };
            if (rendered) {
                var go = new GameObject("Square"); owned.Add(go);
                entry.renderer = go.AddComponent<MeshRenderer>();
            }
            ctx = new UvToolContext { PreviewUvChannel = 1 };
            canvas.EntriesOverride = new List<MeshEntry> { entry };
            return entry;
        }

        [Test]
        public void DoubleMiddleClickFitsTheLayout()
        {
            if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null)
                Assert.Ignore("IMGUI mouse input requires a graphics device; run without -nographics.");
            Square(out var ctx);
            canvas.FitToUvBounds(ctx);
            float zoom = canvas.Zoom; var pan = canvas.Pan;
            canvas.Zoom = 7; canvas.Pan = new Vector2(90, -40);
            var window = ScriptableObject.CreateInstance<ViewportSpotInputWindow>();
            window.Show();
            try {
                window.Input = input => {
                    if (input.isMouse) canvas.HandleCanvasInput(ctx, canvas.LastCanvasRect, 400, 2800, 0, 0);
                };
                var at = new Vector2(120, 80);
                window.SendEvent(new Event { type = EventType.MouseDown, mousePosition = at, button = 2, clickCount = 1 });
                Assert.IsTrue(canvas.Panning, "one press starts a pan");
                Assert.AreEqual(7, canvas.Zoom);
                window.SendEvent(new Event { type = EventType.MouseUp, mousePosition = at, button = 2, clickCount = 1 });
                window.SendEvent(new Event { type = EventType.MouseDown, mousePosition = at, button = 2, clickCount = 2 });
                Assert.AreEqual(zoom, canvas.Zoom, 1e-5f);
                Assert.AreEqual(pan, canvas.Pan);
                Assert.IsFalse(canvas.Panning);
            }
            finally { window.Close(); }
        }

        [Test]
        public void FitFramesAnObjectWhereTheLightmapPreviewDrawsIt()
        {
            var entry = Square(out var ctx, rendered: true);
            entry.renderer.lightmapIndex = 0; entry.renderer.lightmapScaleOffset = new Vector4(.25f, .25f, .5f, .5f);
            canvas.CurrentPreviewMode = UvCanvasView.PreviewMode.Lightmap;
            canvas.FitToUvBounds(ctx);
            float zoom = canvas.Zoom; var pan = canvas.Pan;
            canvas.FocusUvBounds(.5f, .5f, .75f, .75f);
            Assert.AreEqual(canvas.Zoom, zoom, 1e-5f);
            Assert.AreEqual(canvas.Pan, pan);

            canvas.CurrentPreviewMode = UvCanvasView.PreviewMode.Off;
            canvas.FitToUvBounds(ctx);
            zoom = canvas.Zoom; pan = canvas.Pan;
            canvas.FocusUvBounds(0, 0, 1, 1);
            Assert.AreEqual(canvas.Zoom, zoom, 1e-5f);
            Assert.AreEqual(canvas.Pan, pan);
        }

        [Test]
        public void SpotMarkerStandsWhereTheLightmapPreviewDrawsTheHit()
        {
            var entry = Square(out var ctx, rendered: true);
            entry.renderer.lightmapIndex = 0; entry.renderer.lightmapScaleOffset = new Vector4(.25f, .25f, .5f, .5f);
            canvas.CurrentPreviewMode = UvCanvasView.PreviewMode.Lightmap;
            canvas.SpotMode = true;
            var hit = new ShellUvHit { meshEntry = entry, shellId = 0, uvHit = new Vector2(.4f, .8f) };
            var drawn = new Vector2(.6f, .7f);

            canvas.ApplySpotHit(true, hit, null);
            AssertMarker(ctx, drawn, "a hit in the UV canvas");
            canvas.ApplySpotHit(true, hit, null, Vector3.one);
            AssertMarker(ctx, drawn, "a hit on the model");
            Assert.AreEqual(hit.uvHit, canvas.UvSpot, "the status bar and the Scene view take the mesh's own UV");

            canvas.SetSelectionLock(true);
            Assert.IsTrue(canvas.SelectSpotHover());
            canvas.ClearSpotHover();
            AssertMarker(ctx, drawn, "a locked selection with no hover");

            canvas.ClearSpotSelection();
            Assert.IsFalse(canvas.SpotMarker(ctx, out _), "nothing under the pointer has no marker");
            canvas.CanvasSpotUv = new Vector2(.1f, .2f); canvas.CanvasSpotValid = true;
            AssertMarker(ctx, new Vector2(.1f, .2f), "the pointer over no island is in the canvas's own space");
        }

        void AssertMarker(UvToolContext ctx, Vector2 expected, string what)
        {
            Assert.IsTrue(canvas.SpotMarker(ctx, out var uv), what);
            Assert.That((uv - expected).magnitude, Is.LessThan(1e-5f), what);
        }

        [TestCase(1f, 900, 700)]
        [TestCase(1.5f, 1350, 1050)]
        [TestCase(2f, 1800, 1400)]
        public void TargetHasThePixelsOfAScaledDisplay(float scale, int width, int height)
            => Assert.AreEqual(new Vector2Int(width, height), UvCanvasView.TargetPixels(new Rect(10, 20, 900, 700), scale));

        [Test]
        public void TargetOfAnEmptyRectIsStillATexture()
            => Assert.AreEqual(Vector2Int.one, UvCanvasView.TargetPixels(Rect.zero, 2));

        [UnityTest]
        public IEnumerator MeshesARepaintHasNoTimeForAreReadInTheUpdatesAfterIt()
        {
            canvas.Init();
            var first = Square(out var ctx); var second = Square(out _);
            int repaints = 0;
            canvas.RequestRepaint = () => ++repaints;

            canvas.BeginPaint(1000);
            Assert.IsTrue(canvas.ReadyToPaint(ctx, first.originalMesh, first), "a repaint with time left reads a mesh itself");
            canvas.RdUvCached(first.originalMesh, 1); canvas.GetTrianglesCached(first.originalMesh);
            canvas.EndPaint();

            canvas.BeginPaint(0);
            Assert.IsTrue(canvas.ReadyToPaint(ctx, first.originalMesh, first), "what is read already is always painted");
            Assert.IsFalse(canvas.ReadyToPaint(ctx, second.originalMesh, second));
            canvas.EndPaint();
            Assert.AreEqual(0, repaints);

            double deadline = EditorApplication.timeSinceStartup + 10;
            while (repaints == 0 && EditorApplication.timeSinceStartup < deadline) yield return null;
            canvas.BeginPaint(0);
            Assert.IsTrue(canvas.ReadyToPaint(ctx, second.originalMesh, second), "read by the updates, which ask for a repaint");
            canvas.EndPaint();
        }

        [TestCase(0, true)]
        [TestCase(1, false)]
        public void FillAndBordersAreLeftOutPastTheMostMeshes(int over, bool drawn)
        {
            var entry = Square(out var ctx);
            var draws = new List<System.ValueTuple<Mesh, MeshEntry, int>>();
            for (int i = 0; i < UvCanvasView.MaxLayeredMeshes + over; ++i) draws.Add((entry.originalMesh, entry, i));
            int filled = 0;
            canvas.ShowWireframe = canvas.ShowBorder = false;
            canvas.SetFillModes(new List<UvCanvasView.FillModeEntry> {
                new UvCanvasView.FillModeEntry { name = "Counted", drawCallback = (view, x, y, size, mesh, of) => ++filled } });
            canvas.PaintMeshes(ctx, draws, 0, 0, 400);
            Assert.AreEqual(drawn ? draws.Count : 0, filled);
            Assert.AreEqual(!drawn, canvas.LayersSkipped, "the canvas says what it leaves out");

            canvas.FillHidden = true;
            Assert.IsFalse(canvas.SkipsLayers(draws.Count), "nothing is missing where both are switched off");
            canvas.ShowBorder = true;
            Assert.AreEqual(!drawn, canvas.SkipsLayers(draws.Count));
        }

        [UnityTest]
        public IEnumerator PreparingManyMeshesAsksForAFewRepaints()
        {
            const int count = 60;
            var meshes = new List<Mesh>();
            UvToolContext ctx = null;
            for (int i = 0; i < count; ++i) meshes.Add(Square(out ctx).originalMesh);
            int repaints = 0, readyAtTheLast = 0;
            canvas.RequestRepaint = () => ++repaints;
            canvas.PreviewReady = () => readyAtTheLast = ctx.PreviewShellDataCache.Count;
            foreach (var mesh in meshes) canvas.GetPreviewShellCache(ctx, mesh, 1);
            double started = EditorApplication.timeSinceStartup;
            while (readyAtTheLast < count && EditorApplication.timeSinceStartup < started + 20) { canvas.PollPreviewJobs(); yield return null; }
            Assert.AreEqual(count, readyAtTheLast, "the last finished mesh is told of as well");
            double seconds = EditorApplication.timeSinceStartup - started;
            Assert.That(repaints, Is.LessThanOrEqualTo(2 + seconds / UvCanvasView.AnnounceSeconds).And.LessThan(count));
        }

        [UnityTest]
        public IEnumerator PreparationTakesTheArraysTheRepaintReadAndKeepsWhatWasBuiltFromThem()
        {
            var mesh = Square(out var ctx).originalMesh;
            canvas.SyncSnapshotVersion(ctx);   // as a repaint begins
            var uv = canvas.RdUvCached(mesh, 1);
            PreviewShellData data = null;
            double deadline = EditorApplication.timeSinceStartup + 10;
            while ((data = canvas.GetPreviewShellCache(ctx, mesh, 1)) == null && EditorApplication.timeSinceStartup < deadline) {
                canvas.PollPreviewJobs(); yield return null;
            }
            Assert.IsNotNull(data);
            Assert.AreSame(uv, data.uvs);
            Assert.AreSame(uv, canvas.RdUvCached(mesh, 1), "a second array would have the wire built again");
        }

        [Test]
        public void IslandColoursOfManySmallMeshesAreNotPreparedInOneCall()
        {
            const int count = 8, vertices = 1500;   // each small enough to be prepared at once by itself
            var ctx = new UvToolContext { PreviewUvChannel = 0 };
            var entries = new List<MeshEntry>();
            for (int i = 0; i < count; ++i) {
                var points = new Vector3[vertices]; var uv = new Vector2[vertices]; var triangles = new int[vertices];
                for (int v = 0; v < vertices; ++v) {
                    int triangle = v / 3, corner = v % 3;
                    uv[v] = new Vector2(triangle % 25 + (corner == 1 ? .8f : 0), triangle / 25 + (corner == 2 ? .8f : 0)) / 25f;
                    points[v] = uv[v]; triangles[v] = v;
                }
                var mesh = new Mesh { name = "Part " + i, vertices = points, uv = uv, triangles = triangles };
                owned.Add(mesh); entries.Add(new MeshEntry { originalMesh = mesh, include = true });
            }
            int atOnce = ShellPreviewColors.VerticesAtOnce, ready = 0;
            foreach (var entry in entries) if (canvas.ShellColorsReady(ctx, entry.originalMesh, entry, ref atOnce)) ++ready;
            Assert.AreEqual(ShellPreviewColors.VerticesAtOnce / vertices, ready, "the rest goes to a worker");

            var first = entries[0].originalMesh;
            Assert.AreEqual(vertices / 3, canvas.FaceColorKeys(ctx, first, entries[0]).Length);
            Assert.IsNotNull(canvas.GetPreviewBoundary(ctx, first, 0), "what the borders and the picking need is kept with the islands");
            Assert.IsNotNull(canvas.GetPreviewBvh(ctx, first, 0));
            int none = 0;
            Assert.IsTrue(canvas.ShellColorsReady(ctx, first, entries[0], ref none), "what is there takes nothing off the pass");
            Assert.IsFalse(canvas.ShellColorsReady(ctx, entries[count - 1].originalMesh, entries[count - 1], ref none));
        }
    }
}
