// LodLivePreviewTests.cs — the LOD Gen tab's live preview: a level's own pixel error, the sources
// read once for runs made again, the preview's levels shown and written by Generate as they are.
using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace SashaRX.UnityMeshLab.Tests
{
    public sealed class LodLivePreviewTests
    {
        GameObject root;
        readonly List<Object> owned = new List<Object>();

        [TearDown]
        public void TearDown()
        {
            if (root) Object.DestroyImmediate(root);
            foreach (var o in owned) if (o) Object.DestroyImmediate(o);
            owned.Clear();
        }

        UvToolContext CreateBarrier()
        {
            root = new GameObject("Barrier");
            var child = new GameObject("Barrier_LOD0");
            child.transform.SetParent(root.transform, false);
            var mesh = LodCoreGenerateTests.ToMesh(LodTestShapes.Barrier());
            mesh.name = "Barrier";
            owned.Add(mesh);
            child.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = child.AddComponent<MeshRenderer>();
            var group = root.AddComponent<LODGroup>();
            group.SetLODs(new[] { new LOD(.5f, new Renderer[] { renderer }) });
            group.RecalculateBounds();
            var context = new UvToolContext();
            context.Refresh(group);
            return context;
        }

        static void RequireNative()
        {
            if (!LodReducer.NativeReady(out string reason)) Assert.Ignore(reason);
        }

        [Test]
        public void ALevelTakesItsOwnPixelErrorAndNeverLessThanTheOneBefore()
        {
            var settings = LodChainSettings.Default(3);
            settings.objectSize = 1;
            settings.entryHeights = new[] { .5f, .5f, .5f };
            settings.pixelError = 1;
            settings.pixelErrors = new[] { 2f, 0f, 1f };
            var tolerances = LodChain.Tolerances(LodTestShapes.Barrier(), settings);
            float pixel = 1f / (.5f * settings.screenHeight);
            Assert.That(tolerances[0], Is.EqualTo(2 * pixel).Within(1e-7f), "its own error");
            Assert.That(tolerances[1], Is.EqualTo(2 * pixel).Within(1e-7f), "zero takes the chain's, and no less than the level before");
            Assert.That(tolerances[2], Is.EqualTo(2 * pixel).Within(1e-7f), "no less than the level before");
            Assert.That(LodChain.PixelError(settings, 1), Is.EqualTo(1));
        }

        [Test]
        public void StoredPixelErrorsAreKeptInRangeAndMissingOnesTakeTheOldSetting()
        {
            var restored = LodGenerationTool.RestoredPixelErrors(new[] { 2f, 100f }, 3, 4);
            Assert.That(restored, Is.EqualTo(new[] { 2f, 8f, 3f, 3f }));
            Assert.That(LodGenerationTool.RestoredPixelErrors(null, 1.5f, 2), Is.EqualTo(new[] { 1.5f, 1.5f }));
        }

        [Test]
        public void ARunMadeAgainReadsItsSourceOnceAndKeepsItsFeatures()
        {
            RequireNative();
            var context = CreateBarrier();
            var cache = new LodSourceCache();
            var opts = new LodPipelineOps.Options { count = 2, ratios = new[] { 1f / 3, 1f / 9 }, core = LodPipelineOps.CoreOptions.Default };
            LodPipelineOps.Run first = null;
            for (int pass = 0; pass < 2; pass++)
            {
                var run = LodPipelineOps.Run.Plan(context, 1, opts, true, out string error);
                Assert.That(run, Is.Not.Null, error);
                run.Cache = cache;
                run.Quiet = true;
                using (var read = run.Read()) while (read.MoveNext()) _ = read.Current;
                run.Reduce(default, null);
                Assert.That(run.Reduced, Is.True);
                if (first == null) { first = run; continue; }
                Assert.That(run.ChainOf(0).source, Is.SameAs(first.ChainOf(0).source), "the source read once");
                for (int i = 0; i < 2; i++)
                    Assert.That(run.ChainOf(0).levels[i].triangles, Is.EqualTo(first.ChainOf(0).levels[i].triangles), "the same settings make the same levels");
            }
            Assert.That(cache.Reads, Is.EqualTo(1));
            var surface = first.ChainOf(0).source.Surface;
            var features = cache.Features(first.ChainOf(0).meshId, surface, LodFeatures.Settings.Default, default);
            Assert.That(cache.Features(first.ChainOf(0).meshId, surface, LodFeatures.Settings.Default, default), Is.SameAs(features));
            var sharper = LodFeatures.Settings.Default;
            sharper.shapeAngle = 60;
            Assert.That(cache.Features(first.ChainOf(0).meshId, surface, sharper, default), Is.Not.SameAs(features), "other settings, other features");

            var mesh = first.ChainOf(0).mesh;
            var moved = mesh.vertices;
            for (int i = 0; i < moved.Length; i++) moved[i] *= 2;
            mesh.vertices = moved;
            mesh.RecalculateBounds();
            Assert.That(cache.Source(mesh), Is.Not.SameAs(first.ChainOf(0).source), "a mesh edited in place is read again");
            Assert.That(cache.Reads, Is.EqualTo(2));
        }

        [Test]
        public void ARunWithAHigherPixelErrorIsNoHeavier()
        {
            RequireNative();
            var context = CreateBarrier();
            var opts = new LodPipelineOps.Options { count = 1, ratios = new[] { .9f }, core = LodPipelineOps.CoreOptions.Default, pixelErrors = new[] { .25f } };
            var fine = LodPipelineOps.Run.Plan(context, 1, opts, true, out _);
            using (var read = fine.Read()) while (read.MoveNext()) _ = read.Current;
            fine.Reduce(default, null);
            opts.pixelErrors = new[] { 8f };
            var coarse = LodPipelineOps.Run.Plan(context, 1, opts, true, out _);
            using (var read = coarse.Read()) while (read.MoveNext()) _ = read.Current;
            coarse.Reduce(default, null);
            Assert.That(coarse.ChainOf(0).levels[0].triangles, Is.LessThanOrEqualTo(fine.ChainOf(0).levels[0].triangles));
        }

        [Test]
        public void AHeightASizeOrAnEditedSourceMakesAnotherPreviewKey()
        {
            var context = CreateBarrier();
            var tool = new LodGenerationTool { PreviewQuiet = 0 };
            tool.OnActivate(context, null);
            tool.ReadGroup();
            string before = tool.CurrentPreviewKey();
            Assert.That(tool.CurrentPreviewKey(), Is.EqualTo(before), "the same settings give the same key");
            var lods = context.LodGroup.GetLODs();
            lods[0].screenRelativeTransitionHeight = .3f;
            context.LodGroup.SetLODs(lods);
            Assert.That(tool.CurrentPreviewKey(), Is.Not.EqualTo(before),
                "a run planned for the old heights is not taken by Generate, whose write refuses it");
            string heights = tool.CurrentPreviewKey();
            context.MeshEntries[0].renderer.transform.localScale = Vector3.one * .5f;
            Assert.That(tool.CurrentPreviewKey(), Is.Not.EqualTo(heights), "a source scaled sees the group larger: its levels' error changes");
            string sized = tool.CurrentPreviewKey();
            var mesh = context.MeshEntries[0].originalMesh;
            var moved = mesh.vertices;
            for (int i = 0; i < moved.Length; i++) moved[i] *= 1.5f;
            mesh.vertices = moved;
            mesh.RecalculateBounds();
            Assert.That(tool.CurrentPreviewKey(), Is.Not.EqualTo(sized), "a source edited in place by another tool makes another run");
            tool.OnDeactivate();
        }

        [UnityTest]
        public IEnumerator ThePreviewShowsTheLevelsAndGenerateWritesThemWithoutMakingThemAgain()
        {
            RequireNative();
            var context = CreateBarrier();
            var tool = new LodGenerationTool { PreviewQuiet = 0 };
            tool.OnActivate(context, null);
            tool.ReadGroup();
            tool.RequestPreview();
            for (int frame = 0; frame < 2000 && (tool.PreviewPending || tool.CurrentPreview == null); frame++) yield return null;
            var run = tool.CurrentPreview;
            Assert.That(run, Is.Not.Null, "the preview made the levels");
            Assert.That(context.LodGroup.GetLODs(), Has.Length.EqualTo(1), "a preview writes nothing into the group");
            int lod1 = run.ChainOf(0).levels[0].triangles;

            var items = new List<MeshViewport3D.Item>();
            Assert.That(tool.Get3DContent(items), Is.True, "Source shows the source LOD");
            Assert.That(items[0].mesh, Is.SameAs(context.MeshEntries[0].originalMesh));
            items.Clear();
            typeof(LodGenerationTool).GetField("previewShown", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).SetValue(tool, 0);
            Assert.That(tool.Get3DContent(items), Is.True);
            Assert.That(LodMeshData.TriangleCount(items[0].mesh), Is.EqualTo(lod1), "the 3D view shows the level the preview made");

            var job = tool.JobFromPreview();
            Assert.That(job, Is.Not.Null, "Generate takes the preview's levels");
            Assert.That(LodCoreGenerateTests.RunToEnd(job), Is.EqualTo(UiJobOutcome.Done));
            foreach (var go in context.GeneratedLodObjects) owned.Add(go.GetComponent<MeshFilter>().sharedMesh);
            var lods = context.LodGroup.GetLODs();
            Assert.That(lods, Has.Length.EqualTo(3));
            Assert.That(LodMeshData.TriangleCount(lods[1].renderers[0].GetComponent<MeshFilter>().sharedMesh), Is.EqualTo(lod1));
            Assert.That(tool.PreviewCache.Reads, Is.EqualTo(1), "the source was read once, by the preview");
            Assert.That(tool.CurrentPreview, Is.Null, "a written run is not written again");
            tool.OnDeactivate();
        }
    }
}
