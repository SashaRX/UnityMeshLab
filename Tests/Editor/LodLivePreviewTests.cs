// LodLivePreviewTests.cs — the LOD Gen tab's live preview: a level's own pixel error, the sources
// read once for runs made again, the preview's levels shown and written by Generate as they are.
using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace SashaRX.MeshLab.Tests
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

        // Several sources in LOD0: the barrier at two sizes, one mesh, and two more of their own.
        UvToolContext CreateSet()
        {
            root = new GameObject("Set");
            Mesh Owned(LodSurface surface, string name)
            {
                var mesh = LodCoreGenerateTests.ToMesh(surface);
                mesh.name = name;
                owned.Add(mesh);
                return mesh;
            }
            var barrier = Owned(LodTestShapes.Barrier(), "Barrier");
            var parts = new[] { Owned(LodTestShapes.Box(6), "Box"), barrier, Owned(LodTestShapes.Cylinder(), "Cylinder"), barrier };
            var renderers = new Renderer[parts.Length];
            for (int i = 0; i < parts.Length; i++)
            {
                var child = new GameObject($"Part{i}_LOD0");
                child.transform.SetParent(root.transform, false);
                if (i == 3) child.transform.localScale = Vector3.one * .5f;
                child.AddComponent<MeshFilter>().sharedMesh = parts[i];
                renderers[i] = child.AddComponent<MeshRenderer>();
            }
            var group = root.AddComponent<LODGroup>();
            group.SetLODs(new[] { new LOD(.5f, renderers) });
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

        [TestCase(false)]
        [TestCase(true)]
        public void CheapStampsIncludeSubmeshTopologyAndBaseVertex(bool changeBaseVertex)
        {
            var mesh = new Mesh();
            owned.Add(mesh);
            mesh.vertices = new[] { Vector3.zero, Vector3.right, Vector3.up, Vector3.forward,
                Vector3.one, Vector3.right * 2, Vector3.up * 2, Vector3.forward * 2 };
            var indices = new[] { 0, 1, 2, 0, 2, 3, 0, 3, 1, 1, 3, 2 };
            mesh.SetIndices(indices, MeshTopology.Triangles, 0, false);
            UnityEditor.EditorUtility.ClearDirty(mesh);
            var cache = new LodSourceCache();
            var first = cache.Source(mesh);
            string stamp = LodSourceCache.Stamp(mesh);
            ulong hash = LodSourceCache.StampHash(mesh, 17);
            int dirty = UnityEditor.EditorUtility.GetDirtyCount(mesh);
            mesh.SetIndices(indices, changeBaseVertex ? MeshTopology.Triangles : MeshTopology.Quads, 0, false,
                baseVertex: changeBaseVertex ? 4 : 0);
            UnityEditor.EditorUtility.ClearDirty(mesh);
            Assert.AreEqual(dirty, UnityEditor.EditorUtility.GetDirtyCount(mesh));
            Assert.AreNotEqual(stamp, LodSourceCache.Stamp(mesh));
            Assert.AreNotEqual(hash, LodSourceCache.StampHash(mesh, 17));
            Assert.AreNotSame(first, cache.Source(mesh));
            Assert.AreEqual(2, cache.Reads);
            Assert.IsNull(CollisionMeshBuilder.ReadSource(mesh, out _, out var faces));
            Assert.AreEqual(changeBaseVertex ? 12 : 18, faces.Length);
        }

        [Test]
        public void CheapStampsIncludeTheActiveIndexRange()
        {
            var mesh = new Mesh();
            owned.Add(mesh);
            mesh.vertices = new[] { Vector3.zero, Vector3.right, Vector3.up, Vector3.forward };
            mesh.triangles = new[] { 0, 1, 2, 0, 2, 3 };
            var bounds = mesh.bounds;
            var flags = UnityEngine.Rendering.MeshUpdateFlags.DontRecalculateBounds;
            mesh.SetSubMesh(0, new UnityEngine.Rendering.SubMeshDescriptor(0, 3), flags);
            mesh.bounds = bounds;
            UnityEditor.EditorUtility.ClearDirty(mesh);
            string stamp = LodSourceCache.Stamp(mesh);
            ulong hash = LodSourceCache.StampHash(mesh, 17);
            int dirty = UnityEditor.EditorUtility.GetDirtyCount(mesh);
            mesh.SetSubMesh(0, new UnityEngine.Rendering.SubMeshDescriptor(3, 3), flags);
            mesh.bounds = bounds;
            UnityEditor.EditorUtility.ClearDirty(mesh);
            Assert.AreEqual(dirty, UnityEditor.EditorUtility.GetDirtyCount(mesh));
            Assert.AreNotEqual(stamp, LodSourceCache.Stamp(mesh));
            Assert.AreNotEqual(hash, LodSourceCache.StampHash(mesh, 17));
        }

        [Test]
        public void AStampIsNotAContentFingerprint_ExplicitClearReadsUnmarkedEdits()
        {
            var mesh = new Mesh();
            owned.Add(mesh);
            mesh.vertices = new[] { Vector3.zero, Vector3.right, Vector3.up, Vector3.forward };
            mesh.triangles = new[] { 0, 1, 2, 0, 2, 3 };
            var bounds = mesh.bounds;
            UnityEditor.EditorUtility.ClearDirty(mesh);
            string stamp = LodSourceCache.Stamp(mesh);
            ulong hash = LodSourceCache.StampHash(mesh, 17);
            var cache = new LodSourceCache();
            var before = cache.Source(mesh);
            var moved = mesh.vertices;
            moved[0] = Vector3.one * .1f;
            mesh.vertices = moved;
            mesh.bounds = bounds;
            UnityEditor.EditorUtility.ClearDirty(mesh);
            Assert.AreEqual(stamp, LodSourceCache.Stamp(mesh));
            Assert.AreEqual(hash, LodSourceCache.StampHash(mesh, 17));
            cache.Clear();
            Assert.AreNotSame(before, cache.Source(mesh));
            Assert.AreEqual(2, cache.Reads);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void SourcesReducedSideBySideGetTheLevelsEachGetsAlone(bool kept)
        {
            RequireNative();
            var context = CreateSet();
            var opts = new LodPipelineOps.Options { count = 2, ratios = new[] { 1f / 3, 1f / 9 }, core = LodPipelineOps.CoreOptions.Default };
            LodPipelineOps.Run Reduced(System.Action<float, string> report)
            {
                var planned = LodPipelineOps.Run.Plan(context, 1, opts, true, out string error);
                Assert.That(planned, Is.Not.Null, error);
                if (kept) planned.Cache = new LodSourceCache();
                planned.Quiet = true;
                using (var read = planned.Read()) while (read.MoveNext()) _ = read.Current;
                planned.Reduce(default, report);
                return planned;
            }
            var told = new List<float>();
            var run = Reduced((fraction, _) => told.Add(fraction));
            Assert.That(told, Has.Count.EqualTo(6), "the start, each source done, the end");
            Assert.That(told, Is.Ordered);
            Assert.That(told[5], Is.EqualTo(1));
            for (int i = 0; i < 4; i++)
            {
                for (int e = 0; e < 4; e++) context.MeshEntries[e].include = e == i;
                var alone = Reduced(null).ChainOf(0).levels;
                var together = run.ChainOf(i).levels;
                for (int level = 0; level < 2; level++)
                {
                    Assert.That(together[level].mesh.vertexSource, Is.EqualTo(alone[level].mesh.vertexSource), $"part {i}, LOD{level + 1}");
                    Assert.That(together[level].mesh.submeshes, Is.EqualTo(alone[level].mesh.submeshes), $"part {i}, LOD{level + 1}");
                    Assert.That(together[level].error, Is.EqualTo(alone[level].error), $"part {i}, LOD{level + 1}");
                }
            }
            Assert.That(run.ChainOf(3), Is.Not.SameAs(run.ChainOf(1)), "one mesh at two sizes is two sources");
        }

        [Test]
        public void WhatStopsWorkSideBySideComesOutAsItWasThrown()
        {
            var order = new[] { 3, 2, 1, 0 };
            Assert.Throws<System.InvalidOperationException>(() => LodChain.SideBySide(order, 4, default, i =>
            {
                if (i == 2) throw new System.InvalidOperationException("refused");
            }));
            using (var stop = new System.Threading.CancellationTokenSource())
                Assert.Throws<System.OperationCanceledException>(() => LodChain.SideBySide(order, 4, stop.Token, i =>
                {
                    stop.Cancel();
                    stop.Token.ThrowIfCancellationRequested();
                }));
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
            mesh.subMeshCount = 2;
            mesh.SetIndices(new[] { 0, 1, 2, 3 }, MeshTopology.Quads, 1);
            var one = new Material(Shader.Find("Hidden/Internal-Colored"));
            var other = new Material(one);
            owned.Add(one);
            owned.Add(other);
            context.MeshEntries[0].renderer.sharedMaterials = new[] { one, one };
            string joined = tool.CurrentPreviewKey();
            context.MeshEntries[0].renderer.sharedMaterials = new[] { one, other };
            Assert.That(tool.CurrentPreviewKey(), Is.Not.EqualTo(joined), "two materials have a border the levels keep, one has none");
            tool.OnDeactivate();
        }

        // The editor runs on until the preview of what was asked for last stands.
        static IEnumerator Previewed(LodGenerationTool tool)
        {
            for (int frame = 0; frame < 2000 && (tool.PreviewPending || tool.CurrentPreview == null); frame++) yield return null;
            Assert.That(tool.CurrentPreview, Is.Not.Null, "the preview made the levels");
        }

        [Test]
        public void ThePreviewReadsItsSourcesOneAStep()
        {
            RequireNative();
            var context = CreateSet();
            var tool = new LodGenerationTool { PreviewQuiet = 0 };
            tool.OnActivate(context, null);
            tool.ReadGroup();
            var opts = new LodPipelineOps.Options { count = 1, ratios = new[] { .5f }, core = LodPipelineOps.CoreOptions.Default };
            var run = LodPipelineOps.Run.Plan(context, 1, opts, true, out string error);
            Assert.That(run, Is.Not.Null, error);
            run.Cache = tool.PreviewCache;
            var read = run.Read();
            // Its time is over at once: a step takes one source, then the editor goes on.
            for (int step = 1; step <= 3; step++)
            {
                Assert.That(tool.ReadPreview(run, read, "key", 0), Is.EqualTo(UiPreviewScheduler.Result.Continue));
                Assert.That(tool.PreviewCache.Reads, Is.EqualTo(step));
                Assert.That(run.Reduced, Is.False);
            }
            Assert.That(tool.ReadPreview(run, read, "key", 0), Is.EqualTo(UiPreviewScheduler.Result.Continue), "the barrier at its other size");
            Assert.That(tool.PreviewPending, Is.False);
            Assert.That(tool.ReadPreview(run, read, "key", 0), Is.EqualTo(UiPreviewScheduler.Result.Done));
            Assert.That(tool.PreviewCache.Reads, Is.EqualTo(3), "one mesh is read once");
            Assert.That(tool.PreviewPending, Is.True, "all read, the levels are being made");
            tool.OnDeactivate();
            Assert.That(tool.PreviewPending, Is.False);
        }

        [UnityTest]
        public IEnumerator ANewerRequestDropsTheOneBeingRead()
        {
            RequireNative();
            var context = CreateSet();
            var tool = new LodGenerationTool { PreviewQuiet = 0 };
            tool.OnActivate(context, null);
            tool.ReadGroup();
            tool.RequestPreview();
            Assert.That(tool.PreviewPending, Is.True, "reading is part of the preview's work");
            Assert.That(tool.PreviewCache.Reads, Is.Zero, "nothing is read in the call that asks");
            var lods = context.LodGroup.GetLODs();
            lods[0].screenRelativeTransitionHeight = .3f;
            context.LodGroup.SetLODs(lods);
            string key = tool.CurrentPreviewKey();
            tool.RequestPreview();
            yield return Previewed(tool);
            Assert.That(tool.CurrentPreviewKey(), Is.EqualTo(key), "what stands is the run asked for last");
            Assert.That(tool.PreviewCache.Reads, Is.EqualTo(3));

            tool.RequestPreview();
            Assert.That(tool.PreviewPending, Is.False, "asked for already");
            lods[0].screenRelativeTransitionHeight = .4f;
            context.LodGroup.SetLODs(lods);
            tool.RequestPreview();
            Assert.That(tool.PreviewPending, Is.True);
            tool.OnDeactivate();
            Assert.That(tool.PreviewPending, Is.False, "the tab left, nothing is read any more");
        }

        [UnityTest]
        public IEnumerator AnObjectMadeElsewhereLeavesThePreviewAlone()
        {
            RequireNative();
            var context = CreateSet();
            var tool = new LodGenerationTool { PreviewQuiet = 0 };
            tool.OnActivate(context, null);
            tool.ReadGroup();
            tool.RequestPreview();
            yield return Previewed(tool);
            var run = tool.CurrentPreview;

            // The tab reads the group again after a change of any hierarchy.
            owned.Add(new GameObject("Elsewhere"));
            tool.ReadGroup();
            Assert.That(tool.CurrentPreview, Is.SameAs(run), "the same group, sources and meshes: the same levels");
            tool.RequestPreview();
            Assert.That(tool.PreviewPending, Is.False);
            Assert.That(tool.PreviewCache.Reads, Is.EqualTo(3), "nothing is read again");

            // Another mesh with the same counts and bounds: only which mesh it is tells them apart.
            var entry = context.MeshEntries[0];
            entry.originalMesh = Object.Instantiate(entry.originalMesh);
            owned.Add(entry.originalMesh);
            tool.ReadGroup();
            Assert.That(tool.CurrentPreview, Is.Null, "a source shows another mesh");
            tool.RequestPreview();
            yield return Previewed(tool);
            context.MeshEntries[1].include = false;
            tool.ReadGroup();
            Assert.That(tool.CurrentPreview, Is.Null, "a source left out");
            tool.RequestPreview();
            yield return Previewed(tool);
            context.Refresh(context.LodGroup);
            tool.ReadGroup();
            Assert.That(tool.CurrentPreview, Is.Null, "a run writes into the entries it was planned with, and these are new ones");
            tool.OnDeactivate();
        }

        [UnityTest]
        public IEnumerator AShownLevelComesAFewMeshesARepaintAndOnceForASource()
        {
            RequireNative();
            var context = CreateSet();
            // Two more parts of the first one's mesh at its size: one source of three renderers.
            var lods = context.LodGroup.GetLODs();
            var renderers = new List<Renderer>(lods[0].renderers);
            for (int i = 4; i < 6; i++)
            {
                var copy = Object.Instantiate(renderers[0].gameObject, root.transform);
                copy.name = $"Part{i}_LOD0";
                renderers.Add(copy.GetComponent<Renderer>());
            }
            lods[0].renderers = renderers.ToArray();
            context.LodGroup.SetLODs(lods);
            context.Refresh(context.LodGroup);
            var tool = new LodGenerationTool { PreviewQuiet = 0, PreviewBuildSeconds = 0 };
            tool.OnActivate(context, null);
            tool.ReadGroup();
            tool.RequestPreview();
            yield return Previewed(tool);
            var run = tool.CurrentPreview;
            typeof(LodGenerationTool).GetField("previewShown", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).SetValue(tool, 0);

            var items = new List<MeshViewport3D.Item>();
            int Built()
            {
                items.Clear();
                Assert.That(tool.Get3DContent(items), Is.True);
                Assert.That(items, Has.Count.EqualTo(6), "the model stands whole while its level is built");
                var made = new HashSet<Mesh>();
                for (int s = 0; s < 6; s++)
                    if (items[s].mesh != run.ChainOf(s).mesh) made.Add(items[s].mesh);
                return made.Count;
            }
            for (int repaint = 1; repaint <= 4; repaint++) Assert.That(Built(), Is.EqualTo(repaint), "one mesh a repaint, one for each source");
            Assert.That(items[4].mesh, Is.SameAs(items[0].mesh), "renderers of one source share its level");
            Assert.That(items[5].mesh, Is.SameAs(items[0].mesh));
            var last = items[5].mesh;
            Assert.That(Built(), Is.EqualTo(4));
            Assert.That(items[5].mesh, Is.SameAs(last), "a mesh built is kept while its run is");
            tool.OnDeactivate();
            Assert.That(last == null, Is.True, "the preview's meshes go with it");
            Assert.That(tool.PreviewCache, Is.Not.SameAs(run.Cache), "and what was read of the sources, also what a worker still ending adds");
            Assert.That(tool.PreviewCache.Reads, Is.Zero);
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
            yield return Previewed(tool);
            var run = tool.CurrentPreview;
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
