using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.MeshLab.Tests
{
    /// <summary>
    /// The mirrored halves of a flat surface (a table top mirrored down its middle: two shells on
    /// top of each other in UV0) become one island for the repack.
    /// </summary>
    public class UvMirrorUnfoldTests
    {
        // A top of two quads side by side along X, the right one a mirror of the left in UV0:
        // both lie over [0,1]² with the shared edge at u = 1. Vertices 1,2 (left) and 4,7 (right) are that edge.
        static void Top(out Vector3[] positions, out Vector2[] uv, out int[] triangles, float bend = 0f)
        {
            positions = new[]
            {
                new Vector3(0, 0, 0), new Vector3(1, 0, 0), new Vector3(1, 0, 1), new Vector3(0, 0, 1),
                new Vector3(1, 0, 0), new Vector3(2, bend, 0), new Vector3(2, bend, 1), new Vector3(1, 0, 1),
            };
            uv = new[]
            {
                new Vector2(0, 0), new Vector2(1, 0), new Vector2(1, 1), new Vector2(0, 1),
                new Vector2(1, 0), new Vector2(0, 0), new Vector2(0, 1), new Vector2(1, 1),
            };
            triangles = new[] { 0, 2, 1, 0, 3, 2, 4, 6, 5, 4, 7, 6 };
        }

        static double Area(Vector2[] uv, int[] t, int f) =>
            ((double)uv[t[f * 3 + 1]].x - uv[t[f * 3]].x) * ((double)uv[t[f * 3 + 2]].y - uv[t[f * 3]].y)
            - ((double)uv[t[f * 3 + 2]].x - uv[t[f * 3]].x) * ((double)uv[t[f * 3 + 1]].y - uv[t[f * 3]].y);

        static void AssertNear(Vector2 expected, Vector2 actual) =>
            Assert.Less((expected - actual).magnitude, 1e-5f, $"expected {expected}, got {actual}");

        [Test]
        public void AMirroredHalfIsTurnedOverAcrossTheSharedEdge()
        {
            Top(out var positions, out var uv, out var triangles);
            var plan = UvMirrorUnfold.Find(positions, uv, triangles, (a, b) => true);
            Assert.AreEqual(2, plan.shells);
            Assert.AreEqual(1, plan.joined);
            // The right half (the later one of two alike) moves: its far edge goes from u = 0 to u = 2.
            AssertNear(new Vector2(2, 0), plan.uv[5]);
            AssertNear(new Vector2(2, 1), plan.uv[6]);
            AssertNear(new Vector2(0, 0), plan.uv[0]);
            // The shared edge's vertices are one now.
            Assert.AreEqual(1, plan.vertex[4]);
            Assert.AreEqual(2, plan.vertex[7]);
            Assert.AreEqual(plan.uv[1], plan.uv[4]);
            // Every face has the same hand, and the UV area is the sum of the halves.
            var signs = Enumerable.Range(0, 4).Select(f => System.Math.Sign(Area(plan.uv, triangles, f))).Distinct().ToArray();
            Assert.AreEqual(1, signs.Length);
            Assert.AreEqual(4.0, Enumerable.Range(0, 4).Sum(f => System.Math.Abs(Area(plan.uv, triangles, f))), 1e-6);
        }

        [Test]
        public void AModelImportedWithItsQuadsIsUnfoldedAndKeepsThem()
        {
            Top(out var positions, out var uv, out _);
            var mesh = new Mesh { vertices = positions, uv = uv };
            mesh.SetIndices(new[] { 0, 3, 2, 1, 4, 7, 6, 5 }, MeshTopology.Quads, 0);
            var unfolded = UvMirrorUnfold.CopyForRepack(mesh, Vector2.one, UvMirrorUnfold.Joins.Mirrored, false, false).GetAwaiter().GetResult();
            try
            {
                Assert.NotNull(unfolded);
                Assert.AreEqual(MeshTopology.Quads, unfolded.mesh.GetTopology(0));
                Assert.AreEqual(6, unfolded.mesh.vertexCount, "the mirror line's vertices are one");
                Assert.IsFalse(unfolded.standsIn);
                var size = new Vector2(unfolded.uv.Max(p => p.x) - unfolded.uv.Min(p => p.x), unfolded.uv.Max(p => p.y) - unfolded.uv.Min(p => p.y));
                AssertNear(new Vector2(2, 1), size);
                CollectionAssert.AreEqual(mesh.triangles.Select(v => positions[v]), unfolded.mesh.triangles.Select(v => unfolded.mesh.vertices[v]));
            }
            finally
            {
                Object.DestroyImmediate(unfolded?.mesh);
                Object.DestroyImmediate(mesh);
            }
        }

        [Test]
        public void HalvesOfTheSameHandAreLeftAsTheyAre()
        {
            // A cut, not a mirror: the right quad continues the left one in UV0.
            Top(out var positions, out var uv, out var triangles);
            uv[5] = new Vector2(2, 0);
            uv[6] = new Vector2(2, 1);
            var plan = UvMirrorUnfold.Find(positions, uv, triangles, (a, b) => true);
            Assert.AreEqual(0, plan.joined);
            Assert.AreEqual(4, plan.vertex[4]);
        }

        [Test]
        public void HalvesThatMeetAtAnAngleAreLeftApart()
        {
            Top(out var positions, out var uv, out var triangles, bend: .5f);
            var plan = UvMirrorUnfold.Find(positions, uv, triangles, (a, b) => true);
            Assert.AreEqual(0, plan.joined);
        }

        [Test]
        public void VerticesThatDifferAcrossTheEdgeAreJoinedForThePackAndStayTwoInTheMesh()
        {
            // An imported mesh: the tangent turns over with the UV hand, so the mirror line's vertices differ.
            Top(out var positions, out var uv, out var triangles);
            var plan = UvMirrorUnfold.Find(positions, uv, triangles, (a, b) => false);
            Assert.AreEqual(1, plan.joined);
            AssertNear(new Vector2(2, 0), plan.uv[5]);
            Assert.AreEqual(1, plan.vertex[4]);
            Assert.AreEqual(2, plan.vertex[7]);
            Assert.AreEqual(Enumerable.Range(0, 8).ToArray(), plan.kept);
        }

        [Test]
        public void AHalfThatWouldLieOverTheOtherIsLeftApart()
        {
            // The left half also has a flap beyond the mirror line in UV0 (u in [1,2]), joined to it at one
            // corner: the right half turned over would land on it.
            Top(out var positions, out var uv, out var triangles);
            positions = positions.Concat(new[] { new Vector3(1.5f, 0, 2), new Vector3(.5f, 0, 2) }).ToArray();
            uv = uv.Concat(new[] { new Vector2(2, .2f), new Vector2(2, 1) }).ToArray();
            triangles = triangles.Concat(new[] { 2, 9, 8 }).ToArray();
            var plan = UvMirrorUnfold.Find(positions, uv, triangles, (a, b) => true);
            Assert.AreEqual(0, plan.joined);
            Assert.AreEqual(1, plan.overlapping);
        }

        [Test]
        public void FourMirroredQuadrantsBecomeOneIsland()
        {
            // A top of four quads round (1,0,1), each a mirror of its neighbours: all four lie over [0,1]² in UV0.
            var positions = new Vector3[16];
            var uv = new Vector2[16];
            var triangles = new int[24];
            for (int q = 0; q < 4; ++q)
            {
                int qx = q % 2, qz = q / 2;
                for (int k = 0; k < 4; ++k)
                {
                    int cx = k == 1 || k == 2 ? 1 : 0, cz = k >= 2 ? 1 : 0;
                    positions[q * 4 + k] = new Vector3(qx + cx, 0, qz + cz);
                    // u runs towards the centre in both columns, v towards the centre in both rows.
                    uv[q * 4 + k] = new Vector2(qx == 0 ? cx : 1 - cx, qz == 0 ? cz : 1 - cz);
                }
                int[] quad = { 0, 2, 1, 0, 3, 2 };
                for (int i = 0; i < 6; ++i)
                    triangles[q * 6 + i] = q * 4 + quad[i];
            }
            var plan = UvMirrorUnfold.Find(positions, uv, triangles, (a, b) => true);
            Assert.AreEqual(4, plan.shells);
            Assert.AreEqual(3, plan.joined);
            var signs = Enumerable.Range(0, 8).Select(f => System.Math.Sign(Area(plan.uv, triangles, f))).Distinct().ToArray();
            Assert.AreEqual(1, signs.Length);
            Assert.AreEqual(8.0, Enumerable.Range(0, 8).Sum(f => System.Math.Abs(Area(plan.uv, triangles, f))), 1e-5);
            // The four copies of the centre are one vertex, and the island is a 2 × 2 square.
            var centre = Enumerable.Range(0, 16).Where(v => positions[v] == new Vector3(1, 0, 1)).Select(v => plan.vertex[v]).Distinct().ToArray();
            Assert.AreEqual(1, centre.Length);
            var size = new Vector2(plan.uv.Max(p => p.x) - plan.uv.Min(p => p.x), plan.uv.Max(p => p.y) - plan.uv.Min(p => p.y));
            AssertNear(new Vector2(2, 2), size);
        }

        // The same top as one shell folded over itself: the halves share the two vertices of the mirror line.
        static void FoldedTop(out Vector3[] positions, out Vector2[] uv, out int[] triangles)
        {
            positions = new[]
            {
                new Vector3(0, 0, 0), new Vector3(1, 0, 0), new Vector3(1, 0, 1), new Vector3(0, 0, 1),
                new Vector3(2, 0, 0), new Vector3(2, 0, 1),
            };
            uv = new[]
            {
                new Vector2(0, 0), new Vector2(1, 0), new Vector2(1, 1), new Vector2(0, 1),
                new Vector2(0, 0), new Vector2(0, 1),
            };
            triangles = new[] { 0, 2, 1, 0, 3, 2, 1, 5, 4, 1, 2, 5 };
        }

        [Test]
        public void AShellFoldedOverItselfIsTwoParts()
        {
            FoldedTop(out _, out var uv, out var triangles);
            var parts = UvMirrorUnfold.FoldParts(uv, triangles, out int folded);
            Assert.AreEqual(1, folded);
            Assert.AreEqual(new[] { 0, 0, 2, 2 }, parts);
        }

        [Test]
        public void AShellOfOneHandIsNotFolded()
        {
            Top(out _, out var uv, out var triangles);
            Assert.IsNull(UvMirrorUnfold.FoldParts(uv, triangles, out int folded));
            Assert.AreEqual(0, folded);
        }

        [Test]
        public void AFoldedShellTakenApartAlongTheFoldUnfoldsIntoOneIsland()
        {
            FoldedTop(out var positions, out var uv, out var triangles);
            var parts = UvMirrorUnfold.FoldParts(uv, triangles, out _);
            // What the repack copy does: a vertex used by two parts becomes one vertex in each.
            var index = new System.Collections.Generic.Dictionary<(int, int), int>();
            var origin = new System.Collections.Generic.List<int>();
            var split = new int[triangles.Length];
            for (int i = 0; i < triangles.Length; ++i)
            {
                var key = (triangles[i], parts[i / 3]);
                if (!index.TryGetValue(key, out split[i]))
                {
                    index.Add(key, split[i] = origin.Count);
                    origin.Add(triangles[i]);
                }
            }
            Assert.AreEqual(8, origin.Count);
            var plan = UvMirrorUnfold.Find(origin.Select(v => positions[v]).ToArray(), origin.Select(v => uv[v]).ToArray(), split,
                (a, b) => origin[a] == origin[b]);
            Assert.AreEqual(2, plan.shells);
            Assert.AreEqual(1, plan.joined);
            // The two copies of each vertex on the fold are one again, in the pack and in the mesh.
            Assert.AreEqual(6, plan.vertex.Distinct().Count());
            Assert.AreEqual(6, plan.kept.Distinct().Count());
            var signs = Enumerable.Range(0, 4).Select(f => System.Math.Sign(Area(plan.uv, split, f))).Distinct().ToArray();
            Assert.AreEqual(1, signs.Length);
            Assert.AreEqual(4.0, Enumerable.Range(0, 4).Sum(f => System.Math.Abs(Area(plan.uv, split, f))), 1e-6);
        }
    }
}
