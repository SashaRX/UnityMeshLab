using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace SashaRX.MeshLab.Tests
{
    public class ViewportPerformanceTests
    {
        [Test]
        public void UvBatchesSurviveMotionAndReleaseReplacedOrInvalidatedGeometry()
        {
            using var cache = new UvPreviewGeometry();
            var uv = new[] { Vector2.zero, Vector2.right, Vector2.up };
            var triangles = new[] { 0, 1, 2 };
            int builds = 0;
            void Build(UvPreviewGeometry.Builder batch)
            {
                ++builds; batch.SetColor(Color.red);
                foreach (var value in uv) batch.Vertex(value);
            }
            var first = cache.Get(uv, triangles, "fill", 0, MeshTopology.Triangles, Build);
            for (int i = 0; i < 120; ++i) {
                Assert.AreSame(first, cache.Get(uv, triangles, "fill", 0, MeshTopology.Triangles, Build));
                var point = UvPreviewGeometry.Matrix(i, i * 2, i + 1).MultiplyPoint3x4(new Vector3(.25f, .75f, 0));
                Assert.That(point.x, Is.EqualTo(i + .25f * (i + 1)).Within(.0001f));
                Assert.That(point.y, Is.EqualTo(i * 2 + .75f * (i + 1)).Within(.0001f));
            }
            Assert.AreEqual(1, builds, "motion must not iterate over triangles or upload another mesh");
            var replacement = cache.Get(uv, triangles, "fill", 1, MeshTopology.Triangles, Build);
            UiDestroyLater.DestroyAll();
            Assert.IsFalse(first, "colour/selection changes release the old batch");
            Assert.AreEqual(2, builds);
            cache.Dispose(); UiDestroyLater.DestroyAll();
            Assert.IsFalse(replacement, "topology changes and closing the canvas release GPU buffers");
        }

        [Test]
        public void UvsOnAGridAreToldApartByTheirHashAndTheTwoZerosAreOneVertex()
        {
            const int side = 64;
            var comparer = UvPreviewGeometry.VertexComparer.Instance;
            var hashes = new HashSet<int>();
            for (int y = 0; y < side; ++y)
                for (int x = 0; x < side; ++x) hashes.Add(comparer.GetHashCode((new Vector2(x, y) / (side - 1), Color.red)));
            Assert.Greater(hashes.Count, side * side * .99f);
            var batch = new UvPreviewGeometry.Builder();
            batch.SetColor(Color.red);
            batch.Vertex(new Vector2(0f, 1f)); batch.Vertex(new Vector2(-0f, 1f)); batch.Vertex(new Vector2(1f, 0f));
            batch.SetColor(Color.green); batch.Vertex(new Vector2(0f, 1f));
            var mesh = batch.Upload(MeshTopology.Points);
            try { Assert.AreEqual(3, mesh.vertexCount, "a UV is one vertex for each of its colours"); }
            finally { Object.DestroyImmediate(mesh); }
        }

        [Test]
        public void MaterialFillLaysTheMeshOutWithItsOwnTextureCoordinatesAndColours()
        {
            var layout = new[] { new Vector2(0, 0), new Vector2(1, 0), new Vector2(1, .25f), new Vector2(0, .25f) };
            var texture = new[] { Vector2.zero, new Vector2(3, 4) };
            var colors = new[] { Color.red, Color.green, Color.blue, Color.black };
            var fill = UvPreviewGeometry.MaterialFill.Build(layout, texture, colors, new[] {
                (MeshTopology.Triangles, new[] { 0, 1, 2, 0, 2, 9, -1, 2, 3 }),
                (MeshTopology.Quads, new[] { 3, 2, 1, 0 }),
                (MeshTopology.Lines, new[] { 0, 1 }),
            });
            Assert.AreEqual(new Vector3(1, .75f, 0), fill.positions[2], "a batch stands with v upwards, as every layer does");
            CollectionAssert.AreEqual(new[] { Vector2.zero, new Vector2(3, 4), Vector2.zero, Vector2.zero }, fill.uv);
            CollectionAssert.AreEqual(colors, fill.colors);
            CollectionAssert.AreEqual(new[] { 0, 1, 2 }, fill.triangles[0], "a triangle with a corner that is no vertex is left out whole");
            CollectionAssert.AreEqual(new[] { 3, 2, 1, 3, 1, 0 }, fill.triangles[1]);
            Assert.IsEmpty(fill.triangles[2], "lines and points keep their slot and draw nothing");

            var bare = UvPreviewGeometry.MaterialFill.Build(layout, null, null, Array.Empty<(MeshTopology, int[])>());
            CollectionAssert.AreEqual(new Vector2[4], bare.uv);
            Assert.That(bare.colors, Is.All.EqualTo(Color.white));
        }

        [Test]
        public void MaterialFillIsKeptUntilTheTextureCoordinatesOrTheLayoutChange()
        {
            using var cache = new UvPreviewGeometry();
            var layout = new[] { Vector2.zero, Vector2.right, Vector2.up };
            var texture = new[] { Vector2.zero, Vector2.up, Vector2.right };
            var mesh = new Mesh { vertices = new[] { Vector3.zero, Vector3.right, Vector3.up }, triangles = new[] { 0, 1, 2 } };
            try {
                var first = cache.GetMaterialFill(layout, mesh, texture, UvPreviewGeometry.Turn.Now);
                Assert.AreSame(first, cache.GetMaterialFill(layout, mesh, texture, UvPreviewGeometry.Turn.Now));
                Assert.AreEqual(1, first.subMeshCount);
                var second = cache.GetMaterialFill(layout, mesh, (Vector2[])texture.Clone(), UvPreviewGeometry.Turn.Now);
                UiDestroyLater.DestroyAll();
                Assert.IsFalse(first, "new texture coordinates release the batch made of the old ones");
                cache.InvalidateUv(layout); UiDestroyLater.DestroyAll();
                Assert.IsFalse(second);
            }
            finally { Object.DestroyImmediate(mesh); }
        }

        [UnityTest]
        public IEnumerator ALayerWaitingForItsTurnIsBuiltInTheUpdatesAndNotOnceItsUvsAreGone()
        {
            using var cache = new UvPreviewGeometry();
            Vector2[] kept = { Vector2.zero, Vector2.right, Vector2.up }, dropped = { Vector2.zero, Vector2.up, Vector2.right };
            int ready = 0, keptBuilds = 0, droppedBuilds = 0;
            cache.Ready = () => ++ready;
            Mesh Get(Vector2[] uv, Action onBuild) => cache.Get(uv, uv, "wire", 0, MeshTopology.Triangles, batch => {
                onBuild();
                foreach (var point in uv) batch.Vertex(point);
            }, UvPreviewGeometry.Turn.Update);
            Assert.IsNull(Get(kept, () => ++keptBuilds));
            Assert.IsNull(Get(dropped, () => ++droppedBuilds));
            Assert.IsTrue(cache.Building);
            Assert.AreEqual(0, keptBuilds, "nothing is built within the call");
            cache.InvalidateUv(dropped);
            double deadline = EditorApplication.timeSinceStartup + 10;
            while (cache.Building && EditorApplication.timeSinceStartup < deadline) yield return null;
            Assert.IsTrue(Get(kept, () => ++keptBuilds));
            Assert.AreEqual(1, keptBuilds); Assert.AreEqual(0, droppedBuilds);
            Assert.AreEqual(1, ready, "layers built in one turn are told of once");
            Assert.Greater(cache.Generation, 0);
        }

        [Test]
        public void GridAndAxesFollowTranslationWithoutRebuildingAndReleaseOnInvalidation()
        {
            using var view = new MeshViewport3D();
            var bounds = new Bounds(Vector3.zero, new Vector3(2, 3, 4));
            var grid = view.GridMesh(bounds); var axes = view.AxesMesh();
            bounds.center = new Vector3(100, -20, 15);
            Assert.AreSame(grid, view.GridMesh(bounds)); Assert.AreSame(axes, view.AxesMesh());
            view.Up = MeshViewport3D.UpAxis.Z;
            var next = view.GridMesh(bounds);
            Assert.IsFalse(grid); Assert.IsTrue(next);
            view.InvalidateCaches();
            Assert.IsFalse(next); Assert.IsFalse(axes);
        }

        [Test]
        public void LightmapUvsAreReusedUntilTheAtlasTransformChanges()
        {
            var go = new GameObject("UV transform test");
            var canvas = new UvCanvasView { CurrentPreviewMode = UvCanvasView.PreviewMode.Lightmap };
            try {
                var renderer = go.AddComponent<MeshRenderer>();
                renderer.lightmapIndex = 0; renderer.lightmapScaleOffset = new Vector4(.5f, .25f, .1f, .2f);
                var entry = new MeshEntry { renderer = renderer };
                var ctx = new UvToolContext { PreviewUvChannel = 1 };
                var uv = new[] { new Vector2(.4f, .8f) };
                var display = canvas.DisplayUvs(ctx, entry, uv);
                Assert.That(display[0].x, Is.EqualTo(.3f).Within(.0001f));
                Assert.That(display[0].y, Is.EqualTo(.4f).Within(.0001f));
                go.transform.position = Vector3.one;
                Assert.AreSame(display, canvas.DisplayUvs(ctx, entry, uv));
                renderer.lightmapScaleOffset = new Vector4(1, 1, 0, 0);
                Assert.AreNotSame(display, canvas.DisplayUvs(ctx, entry, uv));
                canvas.CurrentPreviewMode = UvCanvasView.PreviewMode.Off;
                Assert.AreSame(uv, canvas.DisplayUvs(ctx, entry, uv));
            }
            finally { canvas.Cleanup(); Object.DestroyImmediate(go); }
        }

        [Test]
        public void CachedInspectionAvailabilityFollowsChannelChanges()
        {
            using var inspection = new MeshInspection();
            var mesh = new Mesh { vertices = new[] { Vector3.zero, Vector3.right, Vector3.up } };
            try {
                Assert.IsFalse(inspection.SupportsMode(mesh, MeshViewport3D.Shading.VertexColors));
                VertexChannels.SetColors(mesh, new[] { Color.red, Color.green, Color.blue });
                Assert.IsTrue(inspection.SupportsMode(mesh, MeshViewport3D.Shading.VertexColors));
            }
            finally { Object.DestroyImmediate(mesh); }
        }

        [Test]
        public void UvSelectionValidationAndChannelWritesRefreshCachedPixels()
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                Assert.Ignore("This pixel regression requires a graphics device.");
            var uv = new[] { Vector2.zero, Vector2.right, Vector2.up };
            var triangles = new[] { 0, 1, 2 };
            var mesh = new Mesh { vertices = new[] { Vector3.zero, Vector3.right, Vector3.up }, uv = uv, triangles = triangles };
            var canvas = new UvCanvasView(); canvas.Init();
            var ctx = new UvToolContext { PreviewUvChannel = 0 };
            var entry = new MeshEntry { originalMesh = mesh };
            var shell = new UvShell { shellId = 0, faceIndices = new List<int> { 0 } };
            ctx.PreviewShellDataCache[(long)mesh.SessionId() << 8] = new PreviewShellData {
                shells = new List<UvShell> { shell }, uvs = uv, triangles = triangles,
                colorKeys = new Dictionary<int, int> { [0] = 0 }
            };
            var target = new RenderTexture(32, 32, 0);
            var pixels = new Texture2D(32, 32, TextureFormat.RGBA32, false);
            var previous = RenderTexture.active;
            try {
                target.Create();
                var normal = Render(() => canvas.GlFillSh(ctx, 0, 0, 32, mesh, 1, 3, entry, -1, -1));
                var selected = Render(() => canvas.GlFillSh(ctx, 0, 0, 32, mesh, 1, 3, entry, -1, 0));
                Assert.Greater(selected.g, normal.g + .1f, "selection replaces the cached colours");
                var unselected = Render(() => canvas.GlFillSh(ctx, 0, 0, 32, mesh, 1, 3, entry, -1, -1));
                Assert.That(unselected.g, Is.EqualTo(normal.g).Within(.01f));

                var issues = new[] { TransferValidator.TriIssue.Overlap };
                Assert.Greater(Render(() => canvas.GlFillValidation(0, 0, 32, uv, triangles, 1, 3, issues)).r, .05f);
                canvas.ValidationFilterMask = TransferValidator.TriIssue.Inverted;
                Assert.Less(Render(() => canvas.GlFillValidation(0, 0, 32, uv, triangles, 1, 3, issues)).r, .01f);
                issues = new[] { TransferValidator.TriIssue.Inverted };
                Assert.Greater(Render(() => canvas.GlFillValidation(0, 0, 32, uv, triangles, 1, 3, issues)).r, .05f);
                canvas.ValidationFilterMask = TransferValidator.TriIssue.None;
                foreach (var issue in new[] { TransferValidator.TriIssue.ZeroArea, TransferValidator.TriIssue.Stretched,
                    TransferValidator.TriIssue.Overlap, TransferValidator.TriIssue.OutOfBounds,
                    TransferValidator.TriIssue.TexelDensity }) {
                    var overlay = Render(() => canvas.GlFillValidationOverlay(0, 0, 32, uv, triangles, 1, 3, new[] { issue }));
                    Assert.Greater(Mathf.Max(overlay.r, Mathf.Max(overlay.g, overlay.b)), .05f, "each validation issue must paint the surface");
                }
                Assert.Less(Render(() => canvas.GlFillValidationOverlay(0, 0, 32, uv, triangles, 1, 3,
                    new[] { TransferValidator.TriIssue.None })).r, .01f, "clean faces have no validation overlay");
                var mirrored = new[] { TransferValidator.TriIssue.Inverted };
                Assert.Less(Render(() => canvas.GlFillValidationOverlay(0, 0, 32, uv, triangles, 1, 3, mirrored)).r, .01f,
                    "a mirrored face does no harm: it keeps its island's colour");
                canvas.ValidationFilterMask = TransferValidator.TriIssue.Inverted;
                Assert.Greater(Render(() => canvas.GlFillValidationOverlay(0, 0, 32, uv, triangles, 1, 3, mirrored)).r, .05f,
                    "ticked, a mirrored face is painted");
                canvas.ValidationFilterMask = TransferValidator.TriIssue.None;
                ctx.UvBoundaryEdgeCache[(long)mesh.SessionId() << 8] = UvTopology.UvBoundaryEdgePairs(mesh.vertices, mesh.uv, mesh.triangles);
                Render(() => canvas.GlUvBoundary(ctx, 0, 0, 32, mesh, uv, triangles, 3));
                int boundaryPixels = 0;
                foreach (var pixel in pixels.GetPixels()) if (pixel.r > .1f) ++boundaryPixels;
                Assert.Greater(boundaryPixels, 20, "the cached UV boundary must remain visible");

                var matched = Render(() => canvas.GlFillShellMatch(0, 0, 32, uv, triangles, 1, 3, new[] { 0, 0, 0 }));
                var unmatched = Render(() => canvas.GlFillShellMatch(0, 0, 32, uv, triangles, 1, 3, new[] { -1, -1, -1 }));
                Assert.Greater(Mathf.Abs(matched.r - matched.g), .05f, "matched shells use their palette colour");
                Assert.That(unmatched.r, Is.EqualTo(unmatched.g).Within(.01f), "unmatched shells stay neutral");

                var original = canvas.RdUvCached(mesh, 0);
                var statuses = new[] { TriangleStatus.Accepted };
                Assert.Greater(Render(() => canvas.GlFillSt(0, 0, 32, original, triangles, 1, 3, statuses)).g, .1f);
                VertexChannels.SetUvs(mesh, 0, new[] { Vector2.one, Vector2.one + Vector2.right, Vector2.one + Vector2.up });
                var updated = canvas.RdUvCached(mesh, 0);
                Assert.AreNotSame(original, updated);
                Assert.Less(Render(() => canvas.GlFillSt(0, 0, 32, updated, triangles, 1, 3, statuses)).g, .01f);
            }
            finally {
                RenderTexture.active = previous; canvas.Cleanup(); Object.DestroyImmediate(mesh);
                target.Release(); Object.DestroyImmediate(target); Object.DestroyImmediate(pixels);
            }

            Color Render(Action draw)
            {
                RenderTexture.active = target; GL.Clear(false, true, Color.black); GL.PushMatrix();
                try { GL.LoadPixelMatrix(0, 32, 32, 0); canvas.GlMat.SetPass(0); draw(); }
                finally { GL.PopMatrix(); }
                pixels.ReadPixels(new Rect(0, 0, 32, 32), 0, 0); pixels.Apply();
                return pixels.GetPixel(8, 8);
            }
        }

        [Test]
        public void IslandMatchIsPaintedWhereTheLightmapPreviewPutsTheIslands()
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                Assert.Ignore("This pixel regression requires a graphics device.");
            var uv = new[] { Vector2.zero, Vector2.right, Vector2.up };
            var mesh = new Mesh { vertices = new[] { Vector3.zero, Vector3.right, Vector3.up }, uv = uv, uv2 = uv, triangles = new[] { 0, 1, 2 } };
            var go = new GameObject("Island match test");
            var canvas = new UvCanvasView { CurrentPreviewMode = UvCanvasView.PreviewMode.Lightmap }; canvas.Init();
            var target = new RenderTexture(32, 32, 0);
            var pixels = new Texture2D(32, 32, TextureFormat.RGBA32, false);
            var previous = RenderTexture.active;
            try {
                target.Create();
                var renderer = go.AddComponent<MeshRenderer>();
                // The right half of the lightmap.
                renderer.lightmapIndex = 0; renderer.lightmapScaleOffset = new Vector4(.5f, 1, .5f, 0);
                var entry = new MeshEntry { renderer = renderer, originalMesh = mesh,
                    shellTransferResult = new GroupedShellTransfer.TransferResult { vertexToSourceShell = new[] { 0, 0, 0 } } };
                var workflow = new UvTransferWorkflow();
                typeof(UvTransferWorkflow).GetField("ctx", BindingFlags.Instance | BindingFlags.NonPublic)
                    .SetValue(workflow, new UvToolContext { PreviewUvChannel = 1 });
                var fill = workflow.GetFillModes().Single(mode => mode.name == "Island Match");

                RenderTexture.active = target; GL.Clear(false, true, Color.black); GL.PushMatrix();
                try { GL.LoadPixelMatrix(0, 32, 32, 0); canvas.GlMat.SetPass(0); fill.drawCallback(canvas, 0, 0, 32, mesh, entry); }
                finally { GL.PopMatrix(); }
                pixels.ReadPixels(new Rect(0, 0, 32, 32), 0, 0); pixels.Apply();
                int left = 0, right = 0;
                for (int y = 0; y < 32; ++y)
                    for (int x = 0; x < 32; ++x) {
                        var pixel = pixels.GetPixel(x, y);
                        if (Mathf.Max(pixel.r, Mathf.Max(pixel.g, pixel.b)) <= .05f) continue;
                        if (x < 15) ++left; else ++right;
                    }
                Assert.AreEqual(0, left, "nothing is painted at the UVs as they are in the mesh");
                Assert.Greater(right, 100, "the island is painted in its part of the lightmap");
            }
            finally {
                RenderTexture.active = previous; canvas.Cleanup(); Object.DestroyImmediate(go); Object.DestroyImmediate(mesh);
                target.Release(); Object.DestroyImmediate(target); Object.DestroyImmediate(pixels);
            }
        }

        /// <summary>The spot of the Scene view stands at its UV in the channel shown, not at the same UV of another.</summary>
        [Test]
        public void TheSceneSpotStandsAtItsUvInTheChannelShown([Values(0, 1, 2, 3, 4, 5, 6, 7)] int channel)
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                Assert.Ignore("This pixel regression requires a graphics device.");
            // Seen from either side: a render texture may turn the picture over.
            var mesh = new Mesh { vertices = new[] { Vector3.zero, Vector3.right, new Vector3(1, 1), Vector3.up },
                triangles = new[] { 0, 1, 2, 0, 2, 3, 2, 1, 0, 3, 2, 0 } };
            var unit = new List<Vector2> { Vector2.zero, Vector2.right, Vector2.one, Vector2.up };
            // The spot is by the middle of the quad in this channel, and at its corner in every other.
            for (int ch = 0; ch < 8; ++ch) mesh.SetUVs(ch, ch == channel ? unit : unit.ConvertAll(p => p + Vector2.one * .5f));
            var go = new GameObject("Scene spot test");
            var target = new RenderTexture(32, 32, 0);
            var pixels = new Texture2D(32, 32, TextureFormat.RGBA32, false);
            var previous = RenderTexture.active;
            const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
            var workflow = new UvTransferWorkflow();
            try {
                target.Create();
                var context = new UvToolContext { PreviewUvChannel = channel };
                context.MeshEntries.Add(new MeshEntry { renderer = go.AddComponent<MeshRenderer>(), originalMesh = mesh, include = true });
                typeof(UvTransferWorkflow).GetField("ctx", Private).SetValue(workflow, context);

                RenderTexture.active = target; GL.Clear(false, true, Color.black); GL.PushMatrix();
                try {
                    GL.LoadOrtho();
                    typeof(UvTransferWorkflow).GetMethod("DrawSpotProjectionInScene", Private).Invoke(workflow, new object[] { Vector2.one * (16.5f / 32), null });
                }
                finally { GL.PopMatrix(); }
                pixels.ReadPixels(new Rect(0, 0, 32, 32), 0, 0); pixels.Apply();
                float middle = 0;
                for (int y = 15; y < 17; ++y)
                    for (int x = 15; x < 17; ++x) middle = Mathf.Max(middle, pixels.GetPixel(x, y).maxColorComponent);
                Assert.Greater(middle, .1f);
            }
            finally {
                RenderTexture.active = previous; Object.DestroyImmediate(go); Object.DestroyImmediate(mesh);
                typeof(UvTransferWorkflow).GetMethod("DestroySpotMaterials", Private).Invoke(workflow, null);
                target.Release(); Object.DestroyImmediate(target); Object.DestroyImmediate(pixels);
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void CachedUvDrawMatchesImmediateDrawingDuringPanAndZoom(bool wire)
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                Assert.Ignore("This pixel regression requires a graphics device.");
            var canvas = new UvCanvasView(); canvas.Init();
            var uv = new[] { new Vector2(.13f, .17f), new Vector2(.83f, .26f), new Vector2(.34f, .87f) };
            var triangles = new[] { 0, 1, 2 };
            var statuses = new[] { TriangleStatus.Accepted };
            var target = new RenderTexture(128, 128, 0, RenderTextureFormat.ARGB32);
            var pixels = new Texture2D(128, 128, TextureFormat.RGBA32, false);
            var previous = RenderTexture.active;
            try {
                target.Create();
                foreach (float size in new[] { 70f, 110f, 155f }) {
                    const float x = -7, y = 11;
                    var expected = Render(() => {
                        GL.Begin(wire ? GL.LINES : GL.TRIANGLES);
                        GL.Color(wire ? new Color(.3f, .8f, 1, .35f) : UvCanvasView.cAccept);
                        if (wire) {
                            UvCanvasView.Vx(x, y, size, uv[0]); UvCanvasView.Vx(x, y, size, uv[1]);
                            UvCanvasView.Vx(x, y, size, uv[1]); UvCanvasView.Vx(x, y, size, uv[2]);
                            UvCanvasView.Vx(x, y, size, uv[2]); UvCanvasView.Vx(x, y, size, uv[0]);
                        }
                        else foreach (var point in uv) UvCanvasView.Vx(x, y, size, point);
                        GL.End();
                    });
                    var actual = Render(() => {
                        if (wire) canvas.GlWr(x, y, size, uv, triangles, 1, 3);
                        else canvas.GlFillSt(x, y, size, uv, triangles, 1, 3, statuses);
                    });
                    int lit = 0;
                    for (int i = 0; i < actual.Length; ++i) {
                        if (Mathf.Max(expected[i].r, Mathf.Max(expected[i].g, expected[i].b)) > .05f) ++lit;
                        Assert.That(actual[i].r, Is.EqualTo(expected[i].r).Within(.01f));
                        Assert.That(actual[i].g, Is.EqualTo(expected[i].g).Within(.01f));
                        Assert.That(actual[i].b, Is.EqualTo(expected[i].b).Within(.01f));
                    }
                    Assert.Greater(lit, wire ? 30 : 200, "a blank reference cannot pass the comparison");
                }
            }
            finally {
                RenderTexture.active = previous; canvas.Cleanup();
                target.Release(); Object.DestroyImmediate(target); Object.DestroyImmediate(pixels);
            }

            Color[] Render(Action draw)
            {
                RenderTexture.active = target; GL.Clear(false, true, Color.black);
                GL.PushMatrix();
                try { GL.LoadPixelMatrix(0, 128, 128, 0); canvas.GlMat.SetPass(0); draw(); }
                finally { GL.PopMatrix(); }
                pixels.ReadPixels(new Rect(0, 0, 128, 128), 0, 0); pixels.Apply();
                return pixels.GetPixels();
            }
        }
    }
}
