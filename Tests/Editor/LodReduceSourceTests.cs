// LodReduceSourceTests.cs — LOD Gen's "Reduce LOD0": the source level reduced as the chain's
// first level, shown by its renderer as a scene edit, the levels made from the full mesh, and
// the full mesh put back when a later run keeps the source level.
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SashaRX.UnityMeshLab.Tests
{
    public sealed class LodReduceSourceTests
    {
        GameObject root;
        readonly List<Object> owned = new List<Object>();

        [SetUp]
        public void SetUp()
        {
            if (!LodReducer.NativeReady(out string reason)) Assert.Ignore(reason);
            root = new GameObject("Barrier");
        }

        [TearDown]
        public void TearDown()
        {
            if (root) Object.DestroyImmediate(root);
            foreach (var o in owned) if (o) Object.DestroyImmediate(o);
            owned.Clear();
        }

        UvToolContext CreateBarrier(out Mesh full, out MeshFilter filter)
        {
            var child = new GameObject("Barrier_LOD0");
            child.transform.SetParent(root.transform, false);
            full = LodCoreGenerateTests.ToMesh(LodTestShapes.Barrier());
            full.name = "Barrier";
            owned.Add(full);
            filter = child.AddComponent<MeshFilter>();
            filter.sharedMesh = full;
            var renderer = child.AddComponent<MeshRenderer>();
            var group = root.AddComponent<LODGroup>();
            group.SetLODs(new[] { new LOD(.5f, new Renderer[] { renderer }) });
            group.RecalculateBounds();
            var context = new UvToolContext();
            context.Refresh(group);
            return context;
        }

        static LodPipelineOps.Options Options(bool reduceSource, float sourceRatio = .5f)
        {
            var options = new LodPipelineOps.Options
            {
                count = 2, ratios = new[] { 1f / 3, 1f / 9 }, core = LodPipelineOps.CoreOptions.Default,
                reduceSource = reduceSource, sourceRatio = sourceRatio, sourcePixelError = 8
            };
            return options;
        }

        LodPipelineOps.Result Generate(UvToolContext context, LodPipelineOps.Options options)
        {
            var result = LodPipelineOps.Generate(context, 1, options, replaceGenerated: true);
            foreach (var go in result.generatedObjects) owned.Add(go.GetComponent<MeshFilter>().sharedMesh);
            return result;
        }

        [Test]
        public void TheSourceLevelShowsItsReductionAndTheLevelsStayLighter()
        {
            var context = CreateBarrier(out var full, out var filter);
            int fullTris = LodMeshData.TriangleCount(full);

            var result = Generate(context, Options(reduceSource: true));
            Assert.That(result.ok, Is.True, result.error);
            var reduced = filter.sharedMesh;
            owned.Add(reduced);
            Assert.That(reduced, Is.Not.SameAs(full), "the renderer shows the reduced level");
            Assert.That(reduced.name, Is.EqualTo("Barrier"), "named as its mesh: the save finds its faces by the name");
            int reducedTris = LodMeshData.TriangleCount(reduced);
            Assert.That(reducedTris, Is.LessThan(fullTris));
            Assert.That(reducedTris, Is.LessThanOrEqualTo(Mathf.CeilToInt(fullTris * .5f)), "within its ceiling");
            Assert.That(full, Is.Not.Null.And.Property("vertexCount").GreaterThan(0), "the full mesh is left as it was");
            Assert.That(LodMeshData.TriangleCount(full), Is.EqualTo(fullTris));

            var source = result.perLod.Find(info => info.lodLevel == 0);
            Assert.That(source.core, Is.Not.Null, "the result words the source level too");
            Assert.That(source.simplifiedTris, Is.EqualTo(reducedTris));
            var lods = context.LodGroup.GetLODs();
            Assert.That(lods, Has.Length.EqualTo(3));
            int lod1 = LodMeshData.TriangleCount(lods[1].renderers[0].GetComponent<MeshFilter>().sharedMesh);
            // The barrier reaches its simplest shape (52 triangles) within the source level's pixel error already: a level
            // can then be no lighter, only never heavier.
            Assert.That(lod1, Is.LessThanOrEqualTo(reducedTris), "a level is never heavier than the reduced source level");
            Assert.That(result.perLod.Find(info => info.lodLevel == 1).core.sourceTriangles, Is.EqualTo(fullTris), "the levels come from the full mesh");

            Assert.That(LodSourceReductions.FullOf(reduced), Is.SameAs(full));
            Assert.That(SceneEditRegistry.TryGetImported(filter, reduced, out var imported), Is.True, "the reduced level is a scene edit");
            Assert.That(imported, Is.SameAs(full));
            Assert.That(context.MeshEntries.Find(e => e.meshFilter == filter).originalMesh, Is.SameAs(reduced), "the context shows it");
        }

        [Test]
        public void ARunMadeAgainReducesTheFullMeshAndARunWithoutPutsItBack()
        {
            var context = CreateBarrier(out var full, out var filter);
            int fullTris = LodMeshData.TriangleCount(full);
            Assert.That(Generate(context, Options(reduceSource: true)).ok, Is.True);
            var first = filter.sharedMesh;
            owned.Add(first);

            var again = Generate(context, Options(reduceSource: true, sourceRatio: .6f));
            Assert.That(again.ok, Is.True, again.error);
            owned.Add(filter.sharedMesh);
            Assert.That(again.perLod.Find(info => info.lodLevel == 0).core.sourceTriangles, Is.EqualTo(fullTris),
                "reduced again from the full mesh, not from the reduction");
            Assert.That(LodSourceReductions.FullOf(filter.sharedMesh), Is.SameAs(full));
            Assert.That(first == null, Is.True, "the reduction it replaced, shown by no renderer, is released (through Undo)");

            var kept = Generate(context, Options(reduceSource: false));
            Assert.That(kept.ok, Is.True, kept.error);
            Assert.That(filter.sharedMesh, Is.SameAs(full), "the source level shows its full mesh again");
            Assert.That(kept.perLod.Exists(info => info.lodLevel == 0), Is.False);
            Assert.That(kept.perLod.Find(info => info.lodLevel == 1).core.sourceTriangles, Is.EqualTo(fullTris));
        }

        [Test]
        public void AReductionEditedSinceIsTheSourceAsItStands()
        {
            var context = CreateBarrier(out var full, out var filter);
            Assert.That(Generate(context, Options(reduceSource: true)).ok, Is.True);
            var reduced = filter.sharedMesh;
            owned.Add(reduced);
            int reducedTris = LodMeshData.TriangleCount(reduced);
            Assert.That(LodSourceReductions.FullOf(reduced), Is.SameAs(full));

            // Another tool's edit in place (Cleanup): the reduction is now the source as it stands.
            var moved = reduced.vertices;
            for (int i = 0; i < moved.Length; i++) moved[i] *= 1.1f;
            reduced.vertices = moved;
            reduced.RecalculateBounds();
            Assert.That(LodSourceReductions.FullOf(reduced), Is.Null);

            var kept = Generate(context, Options(reduceSource: false));
            Assert.That(kept.ok, Is.True, kept.error);
            Assert.That(filter.sharedMesh, Is.SameAs(reduced), "the edited mesh stays: no older full mesh put back over it");
            Assert.That(kept.perLod.Find(info => info.lodLevel == 1).core.sourceTriangles, Is.EqualTo(reducedTris));
        }

        [Test]
        public void AReductionWithKeptLevelsBetweenIsRefused()
        {
            var context = CreateBarrier(out _, out var filter);
            var mesh = filter.sharedMesh;
            var result = LodPipelineOps.Generate(context, 2, Options(reduceSource: true), replaceGenerated: true);
            Assert.That(result.ok, Is.False);
            Assert.That(result.error, Does.Contain("follow"));
            Assert.That(filter.sharedMesh, Is.SameAs(mesh));
        }

        [Test]
        public void ASourceRatioOutOfRangeIsRefused()
        {
            var context = CreateBarrier(out _, out var filter);
            var mesh = filter.sharedMesh;
            var result = Generate(context, Options(reduceSource: true, sourceRatio: 0));
            Assert.That(result.ok, Is.False);
            Assert.That(result.error, Does.Contain("ratio"));
            Assert.That(filter.sharedMesh, Is.SameAs(mesh));
            Assert.That(context.LodGroup.GetLODs(), Has.Length.EqualTo(1));
        }
    }
}
