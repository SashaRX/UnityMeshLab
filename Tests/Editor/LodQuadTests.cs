// LodQuadTests.cs — the LOD generator on a source with quads (Keep Quads): the quads and the triangles of one
// material are one surface, a quad's diagonal is no edge of the model, whole edge loops go where the error allows it,
// and the triangles of a level pair back into quads.

using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public sealed class LodQuadTests
    {
        static readonly LodFeatures.Settings Defaults = LodFeatures.Settings.Default;

        /// <summary>
        /// A turned shape (a leg, a column): rings of quads around y whose radius <paramref name="radius"/> gives by
        /// height, the ends open. <paramref name="seam"/>: a texture seam down its first column.
        /// </summary>
        static LodSurface Turned(int sides, int rings, Func<float, float> radius, bool seam = false, bool quads = true)
        {
            var points = new List<Vector3>();
            var normals = new List<Vector3>();
            var uv = new List<Vector2>();
            int columns = seam ? sides + 1 : sides;
            for (int r = 0; r <= rings; r++)
                for (int s = 0; s < columns; s++)
                {
                    float angle = 2 * Mathf.PI * (s % sides) / sides, y = (float)r / rings, wide = radius(y);
                    float slope = (radius(Mathf.Min(1, y + .01f)) - radius(Mathf.Max(0, y - .01f))) / .02f;
                    points.Add(new Vector3(Mathf.Cos(angle) * wide, y, Mathf.Sin(angle) * wide));
                    normals.Add(new Vector3(Mathf.Cos(angle), -slope, Mathf.Sin(angle)).normalized);
                    uv.Add(new Vector2((float)s / sides, y));
                }
            var triangles = new List<int>();
            for (int r = 0; r < rings; r++)
                for (int s = 0; s < sides; s++)
                {
                    int next = seam ? s + 1 : (s + 1) % sides;
                    AddQuad(triangles, r * columns + s, (r + 1) * columns + s, (r + 1) * columns + next, r * columns + next);
                }
            return new LodSurface(points.ToArray(), new[] { triangles.ToArray() }, normals.ToArray(), seam ? uv.ToArray() : null,
                quads: new[] { quads });
        }

        static void AddQuad(List<int> triangles, int a, int b, int c, int d) => triangles.AddRange(new[] { a, b, c, a, c, d });

        /// <summary>A flat n×n sheet: the cells left of the middle quads in submesh 0, those right of it triangles in submesh 1.</summary>
        static LodSurface HalfQuads(int n, int[] materialOf)
        {
            var points = new List<Vector3>();
            for (int z = 0; z <= n; z++) for (int x = 0; x <= n; x++) points.Add(new Vector3(x, 0, z));
            var quads = new List<int>();
            var triangles = new List<int>();
            for (int z = 0; z < n; z++)
                for (int x = 0; x < n; x++)
                    AddQuad(x < n / 2 ? quads : triangles, z * (n + 1) + x, (z + 1) * (n + 1) + x, (z + 1) * (n + 1) + x + 1, z * (n + 1) + x + 1);
            return new LodSurface(points.ToArray(), new[] { quads.ToArray(), triangles.ToArray() },
                Enumerable.Repeat(Vector3.up, points.Count).ToArray(), materialOf: materialOf, quads: new[] { true, false });
        }

        static LodChainSettings Chain(int levels, bool loops)
        {
            var settings = LodChainSettings.Default(levels);
            settings.quadLoops = loops;
            return settings;
        }

        [SetUp]
        public void SetUp()
        {
            if (!LodReducer.NativeReady(out string reason)) Assert.Ignore(reason);
        }

        [Test]
        public void TheQuadsAndTheTrianglesOfOneMaterialAreOneSurface()
        {
            var apart = new LodFeatures(HalfQuads(8, null), Defaults);
            var together = new LodFeatures(HalfQuads(8, new[] { 0, 0 }), Defaults);
            Assert.AreEqual(8, apart.materialEdges, "two materials meet down the middle");
            Assert.AreEqual(0, together.materialEdges);
            Assert.AreEqual(81, together.workSource.Length, "no vertex of the border stands twice");

            var settings = Chain(1, true);
            settings.ratios[0] = .01f;
            var level = LodChain.Run(HalfQuads(8, new[] { 0, 0 }), settings)[0];
            Assert.AreEqual(2, level.triangles, "a flat sheet");
            CollectionAssert.AreEqual(new[] { 6, 0 }, level.mesh.submeshes.Select(s => s.Length), "the faces stand in the material's first submesh");
            Assert.Greater(LodChain.Run(HalfQuads(8, null), settings)[0].triangles, 2, "two materials keep their border");
        }

        [Test]
        public void TheDiagonalOfABentQuadIsNoHardEdge()
        {
            // One quad with a corner lifted: its halves meet at far more than the hard edge angle.
            var points = new[] { new Vector3(0, 0, 0), new Vector3(0, 1.5f, 1), new Vector3(1, 0, 1), new Vector3(1, 1.5f, 0) };
            LodSurface Bent(bool quads) => new LodSurface(points, new[] { new[] { 0, 1, 2, 0, 2, 3 } }, quads: new[] { quads });
            Assert.AreEqual(5, new LodFeatures(Bent(false), Defaults).shapeEdges.Count, "four borders and the fold");
            Assert.AreEqual(4, new LodFeatures(Bent(true), Defaults).shapeEdges.Count, "the borders alone");
        }

        [Test]
        public void RingsOfAStraightColumnGoWholeAndItsSidesStay()
        {
            var features = new LodFeatures(Turned(16, 10, _ => .2f), Defaults);
            var left = new LodQuadLoops(features).Take(.0005f, 1, default);
            Assert.AreEqual(9, left.loops, "every ring but the two borders");
            Assert.AreEqual(32, left.surface.TriangleCount, "sixteen quads from end to end");
            foreach (int v in left.surface.AllTriangles())
                Assert.That(left.surface.positions[v].y, Is.EqualTo(0).Or.EqualTo(1));
            AssertFacesOutward(left.surface);
        }

        [Test]
        public void EverySecondLoopGoesFirst()
        {
            var features = new LodFeatures(Turned(24, 16, y => .2f + .05f * Mathf.Sin(Mathf.PI * y)), Defaults);
            int all = features.surface.TriangleCount;
            var left = new LodQuadLoops(features).Take(.003f, all / 2, default);
            Assert.That(left.surface.TriangleCount, Is.InRange(all / 2 - 48, all / 2), "stops at the limit");
            var heights = left.surface.AllTriangles().Select(v => Mathf.RoundToInt(left.surface.positions[v].y * 16)).Distinct().OrderBy(y => y).ToList();
            for (int i = 1; i < heights.Count; i++) Assert.LessOrEqual(heights[i] - heights[i - 1], 4, "no part loses all of its rings");
            Assert.LessOrEqual(Measured(features.surface, left.surface), .0045f);
            AssertFacesOutward(left.surface);
        }

        [Test]
        public void ALoopAlongASeamOrAHardEdgeStays_OneAcrossItGoes()
        {
            // The seam runs down a column of the side: the rings cross it, the columns run beside it.
            var seamed = new LodFeatures(Turned(16, 8, _ => .2f, seam: true), Defaults);
            Assert.AreEqual(8, seamed.uv0SeamEdges);
            var left = new LodQuadLoops(seamed).Take(1, 1, default);
            var kept = new LodFeatures(left.surface, Defaults);
            Assert.AreEqual(1, kept.uv0SeamEdges, "the seam, one edge long now");
            Assert.AreEqual(1, left.surface.AllTriangles().Select(v => left.surface.positions[v]).Distinct().Count(p => p.y < .5f && p.x > .19f && Mathf.Abs(p.z) < .01f));

            // Two cones base to base: a hard ring between them.
            var hard = new LodFeatures(Turned(16, 8, y => .1f + .5f * (y < .5f ? y : 1 - y)), Defaults);
            left = new LodQuadLoops(hard).Take(.0005f, 1, default);
            CollectionAssert.AreEquivalent(new[] { 0f, .5f, 1f }, left.surface.AllTriangles().Select(v => left.surface.positions[v].y).Distinct());
        }

        [Test]
        public void ALoopThatEndsInsideTheSurfaceStays()
        {
            // A sheet of 4×4 quads, one of them cut into triangles: the loops through it end there.
            var points = new List<Vector3>();
            for (int z = 0; z <= 4; z++) for (int x = 0; x <= 4; x++) points.Add(new Vector3(x, 0, z));
            var quads = new List<int>();
            var cut = new List<int>();
            for (int z = 0; z < 4; z++)
                for (int x = 0; x < 4; x++)
                    AddQuad(x == 1 && z == 1 ? cut : quads, z * 5 + x, (z + 1) * 5 + x, (z + 1) * 5 + x + 1, z * 5 + x + 1);
            var surface = new LodSurface(points.ToArray(), new[] { quads.ToArray(), cut.ToArray() }, materialOf: new[] { 0, 0 }, quads: new[] { true, false });
            var left = new LodQuadLoops(new LodFeatures(surface, Defaults)).Take(.01f, 1, default);
            Assert.AreEqual(2, left.loops, "the loops at x = 3 and z = 3");
            var stay = left.surface.AllTriangles().Select(v => left.surface.positions[v]).Distinct().ToList();
            Assert.IsTrue(new[] { 0f, 1f, 2f, 4f }.All(at => stay.Exists(p => p.x == at) && stay.Exists(p => p.z == at)));
            Assert.IsFalse(stay.Exists(p => p.x == 3 || p.z == 3));
        }

        [Test]
        public void ATurnedShapeIsLighterForItsQuadsWithinTheSameError()
        {
            float Radius(float y) => .12f + .05f * Mathf.Sin(9 * y) + .02f * Mathf.Cos(23 * y);
            var surface = Turned(24, 60, Radius);
            var without = LodChain.Run(surface, Chain(3, false));
            var with = LodChain.Run(surface, Chain(3, true));
            Assert.IsTrue(with.Any(level => level.quadLoops > 0));
            for (int i = 0; i < with.Length; i++)
            {
                Assert.LessOrEqual(with[i].triangles, without[i].triangles, $"LOD{with[i].lod}");
                if (with[i].quadLoops > 0) Assert.LessOrEqual(with[i].error, Mathf.Max(with[i].tolerance * 1.021f, without[i].error), $"LOD{with[i].lod}");
                Assert.AreEqual(with[i].triangles * 3, with[i].mesh.AllTriangles().Length);
                CollectionAssert.IsSubsetOf(with[i].mesh.vertexSource, Enumerable.Range(0, surface.positions.Length).ToList());
            }
            Assert.Less(with.Sum(level => level.triangles), without.Sum(level => level.triangles) * .95f);
            StringAssert.Contains("of its quads taken out whole", LodReport.Note(with.First(level => level.quadLoops > 0)));
        }

        [Test]
        public void ASourceOfTrianglesIsReducedAsBefore()
        {
            var triangles = Turned(24, 30, y => .2f + .05f * Mathf.Sin(6 * y), quads: false);
            var levels = LodChain.Run(triangles, Chain(2, true));
            var plain = LodChain.Run(triangles, Chain(2, false));
            for (int i = 0; i < levels.Length; i++) CollectionAssert.AreEqual(plain[i].mesh.AllTriangles(), levels[i].mesh.AllTriangles());
        }

        // ── Triangles back into quads ──

        [Test]
        public void AGridsTrianglesPairIntoItsQuads()
        {
            var surface = Turned(16, 6, _ => .2f);
            var triangles = surface.AllTriangles();
            QuadPairing.Pair(surface.positions, triangles, out var quads, out var left);
            Assert.AreEqual(0, left.Length);
            Assert.AreEqual(triangles.Length / 6 * 4, quads.Length);
            // Cut as Unity cuts a quad, they are the triangles there were.
            CollectionAssert.AreEquivalent(Faces(triangles), Faces(MeshFaces.Triangles(quads, MeshTopology.Quads)));
        }

        [Test]
        public void NoQuadAcrossASeamAFoldOrANeedle()
        {
            var flat = new[] { new Vector3(0, 0, 0), new Vector3(0, 0, 1), new Vector3(1, 0, 1), new Vector3(1, 0, 0) };
            Assert.AreEqual(1, Quads(flat, 0, 1, 2, 0, 2, 3));
            Assert.AreEqual(0, Quads(flat.Concat(new[] { flat[0], flat[2] }).ToArray(), 0, 1, 2, 4, 5, 3), "two vertices at each end of the edge: a seam");
            Assert.AreEqual(0, Quads(new[] { flat[0], flat[1], flat[2], new Vector3(1, .5f, 0) }, 0, 1, 2, 0, 2, 3), "folded");
            Assert.AreEqual(0, Quads(new[] { flat[0], flat[1], flat[2], new Vector3(.52f, 0, .5f) }, 0, 1, 2, 0, 2, 3), "a corner nearly straight");
            Assert.AreEqual(0, Quads(flat, 0, 1, 2, 0, 3, 2), "one of them faces the other way");

            static int Quads(Vector3[] points, params int[] triangles)
            {
                QuadPairing.Pair(points, triangles, out var quads, out var left);
                Assert.AreEqual(triangles.Length, quads.Length / 4 * 6 + left.Length, "no face lost");
                return quads.Length / 4;
            }
        }

        static float Measured(LodSurface source, LodSurface level) =>
            LodChain.Distance(source).Measure(level.positions, level.AllTriangles(), false);

        static void AssertFacesOutward(LodSurface surface)
        {
            var triangles = surface.AllTriangles();
            for (int t = 0; t < triangles.Length; t += 3)
            {
                Vector3 a = surface.positions[triangles[t]], b = surface.positions[triangles[t + 1]], c = surface.positions[triangles[t + 2]];
                var middle = (a + b + c) / 3;
                Assert.Greater(Vector3.Dot(Vector3.Cross(b - a, c - a), new Vector3(middle.x, 0, middle.z)), 0, "turned over");
            }
        }

        // Each triangle from its smallest index on.
        static List<(int, int, int)> Faces(int[] triangles)
        {
            var faces = new List<(int, int, int)>();
            for (int t = 0; t < triangles.Length; t += 3)
            {
                int a = triangles[t], b = triangles[t + 1], c = triangles[t + 2];
                faces.Add(a < b && a < c ? (a, b, c) : b < c ? (b, c, a) : (c, a, b));
            }
            return faces;
        }
    }
}
