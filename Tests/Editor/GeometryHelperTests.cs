using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.MeshLab.Tests
{
    public class GeometryHelperTests
    {
        [Test]
        public void RankRootsRetainLegacyUnionOrderAndDenseLabels()
        {
            var set = new DisjointSet(5, preserveRankRoots: true);
            set.Union(0, 4); set.Union(2, 3); set.Union(2, 4);
            Assert.AreEqual(2, set.Find(0));
            CollectionAssert.AreEqual(new[] { 0, 1, 0, 0, 0 }, set.Labels(out int count));
            Assert.AreEqual(2, count);
        }

        [Test]
        public void SignedVolumeIsTheEnclosedVolumeFromAnyOriginAndNegativeInsideOut()
        {
            var far = new Vector3(500, -300, 200);
            var positions = new[] { far, far + Vector3.right * 2, far + Vector3.up * 3, far + Vector3.forward * 4 };
            var outwards = new[] { 0, 2, 1, 0, 1, 3, 0, 3, 2, 1, 2, 3 };
            var inwards = new[] { 0, 1, 2, 0, 3, 1, 0, 2, 3, 1, 3, 2 };
            Assert.That(MeshGeometry.SignedVolume(positions, outwards, positions[0]), Is.EqualTo(4).Within(1e-9));
            Assert.That(MeshGeometry.SignedVolume(positions, outwards, Vector3.zero), Is.EqualTo(4).Within(1e-6));
            Assert.That(MeshGeometry.SignedVolume(positions, inwards, positions[0]), Is.EqualTo(-4).Within(1e-9));
            Assert.That(MeshGeometry.FaceVolume(positions, outwards, 9, positions[0]), Is.EqualTo(4).Within(1e-9), "the one face away from the origin");
        }

        [Test]
        public void VertexNeighboursAreSortedOnceEachAndOnlyBetweenTheVerticesThatTakePart()
        {
            // Two triangles over the edge 1-3, one repeated, a face without area on 0 and a vertex no face uses.
            var indices = new[] { 3, 1, 0, 1, 3, 2, 1, 3, 2, 0, 0, 0 };
            var all = MeshGeometry.VertexNeighbours(5, indices, null, System.Threading.CancellationToken.None);
            CollectionAssert.AreEqual(new[] { new[] { 1, 3 }, new[] { 0, 2, 3 }, new[] { 1, 3 }, new[] { 0, 1, 2 }, new int[0] }, all);
            var some = MeshGeometry.VertexNeighbours(5, indices, new[] { true, true, false, true, true }, System.Threading.CancellationToken.None);
            CollectionAssert.AreEqual(new[] { new[] { 1, 3 }, new[] { 0, 3 }, new int[0], new[] { 0, 1 }, new int[0] }, some);
            Assert.Throws<System.OperationCanceledException>(() => MeshGeometry.VertexNeighbours(5, indices, null, new System.Threading.CancellationToken(true)));
        }

        [Test]
        public void ASubmeshHasTheVerticesItsTrianglesUse_InTheOrderOfFirstUse()
        {
            var positions = new[] { Vector3.zero, Vector3.right, Vector3.up, Vector3.forward, Vector3.one };
            MeshGeometry.Submesh(positions, new List<int> { 4, 1, 3, 3, 1, 0 }, out var own, out var indices);
            CollectionAssert.AreEqual(new[] { Vector3.one, Vector3.right, Vector3.forward, Vector3.zero }, own);
            CollectionAssert.AreEqual(new[] { 0, 1, 2, 2, 1, 3 }, indices);
        }

        [Test]
        public void DisjointSetRepresentativeIsTheSmallestMember()
        {
            var set = new DisjointSet(6);
            Assert.That(set.Union(4, 2), Is.True);
            Assert.That(set.Union(5, 4), Is.True);
            Assert.That(set.Union(2, 5), Is.False, "already one set");
            Assert.That(set.Find(5), Is.EqualTo(2));
            Assert.That(set.Connected(4, 5), Is.True);
            Assert.That(set.Connected(0, 5), Is.False);
            Assert.That(set.Find(0), Is.EqualTo(0));
            Assert.That(set.Count, Is.EqualTo(6));
        }

        [Test]
        public void DisjointSetLabelsAreDenseAndOrderedByFirstMember()
        {
            var set = new DisjointSet(7);
            set.Union(6, 1); set.Union(3, 5); set.Union(0, 6);
            var labels = set.Labels(out int count);
            Assert.That(count, Is.EqualTo(4));
            CollectionAssert.AreEqual(new[] { 0, 0, 1, 2, 3, 2, 0 }, labels);
        }

        [Test]
        public void DisjointSetLabelsDoNotDependOnUnionOrder()
        {
            var forward = new DisjointSet(8); var backward = new DisjointSet(8);
            var pairs = new[] { (0, 7), (7, 3), (2, 5), (5, 6) };
            foreach (var (a, b) in pairs) forward.Union(a, b);
            for (int i = pairs.Length - 1; i >= 0; --i) backward.Union(pairs[i].Item2, pairs[i].Item1);
            CollectionAssert.AreEqual(forward.Labels(out _), backward.Labels(out _));
            Assert.That(forward.Find(6), Is.EqualTo(2));
        }

        [Test]
        public void DisjointSetDetachMakesASingletonAgain()
        {
            var set = new DisjointSet(3);
            set.Union(0, 1); set.Union(1, 2);
            set.Detach(2);
            Assert.That(set.Find(2), Is.EqualTo(2));
            Assert.That(set.Connected(0, 1), Is.True);
            Assert.That(set.Connected(0, 2), Is.False);
        }

        [Test]
        public void FaceVerticesLeaveOutAVertexNoFaceUses()
        {
            var positions = new[] { Vector3.zero, Vector3.right, Vector3.up, new Vector3(1000, -50, 7) };
            int[] indices = { 0, 1, 2 };
            Assert.AreEqual(3, MeshGeometry.FaceVertexCount(indices, positions.Length));
            // A source on the vertex no face uses is not a transferred vertex.
            Assert.AreEqual((3, 2), MeshGeometry.FaceVertexCoverage(indices, positions.Length, new[] { 0, -1, 4, 7 }));
            var (min, max) = MeshGeometry.FaceBounds(positions, indices);
            Assert.AreEqual(Vector3.zero, min);
            Assert.AreEqual(new Vector3(1, 1, 0), max);
            // No faces: every vertex.
            Assert.AreEqual(new Vector3(1000, 1, 7), MeshGeometry.FaceBounds(positions, new int[0]).max);
        }

        [Test]
        public void HasAreaUsesDoubleSoATinyTriangleStillCounts()
        {
            // Edges of 1e-25: the float cross product underflows to zero, the double one does not.
            Assert.That(MeshGeometry.HasArea(Vector3.zero, new Vector3(1e-25f, 0, 0), new Vector3(0, 1e-25f, 0)), Is.True);
            Assert.That(MeshGeometry.HasArea(Vector3.zero, Vector3.right, Vector3.right * 2), Is.False, "collinear");
            Assert.That(MeshGeometry.HasArea(Vector3.zero, Vector3.right, Vector3.right), Is.False, "repeated corner");
            Assert.That(MeshGeometry.HasArea(Vector3.zero, Vector3.right, new Vector3(float.NaN, 1, 0)), Is.False);
            Assert.That(MeshGeometry.HasArea(Vector3.zero, Vector3.right, new Vector3(0, float.PositiveInfinity, 0)), Is.False, "an infinite corner has no area");
        }

        [Test]
        public void BarycentricInDoubleKeepsASliverTheFloatCutoffLost()
        {
            // Determinant 1e-16 in UV units: below the former float cutoff of 1e-15, yet a real triangle.
            Assert.That(MeshGeometry.Barycentric(new Vector2(2.5e-9f, 2.5e-9f), Vector2.zero, new Vector2(1e-8f, 0), new Vector2(0, 1e-8f), out var w), Is.True);
            Assert.That(w.x, Is.EqualTo(0.5f).Within(1e-4f));
            Assert.That(w.y, Is.EqualTo(0.25f).Within(1e-4f));
            Assert.That(w.z, Is.EqualTo(0.25f).Within(1e-4f));
            Assert.That(MeshGeometry.Barycentric(Vector2.zero, Vector2.zero, Vector2.right, Vector2.right * 2, out _), Is.False, "collinear");
            Assert.That(MeshGeometry.Barycentric(new Vector2(float.NaN, 0), Vector2.zero, Vector2.right, Vector2.up, out _), Is.False);
        }

        [Test]
        public void PointGridFindsWhatAScanOfEveryPointFinds()
        {
            var random = new System.Random(7);
            var points = new Vector3[600];
            for (int i = 0; i < points.Length; i++)
                points[i] = new Vector3((float)random.NextDouble() * 4f - 2f, (float)random.NextDouble() * 4f - 2f, (float)random.NextDouble() * 4f - 2f);
            points[10] = points[20] = new Vector3(0.5f, 0.5f, 0.5f); // equal distances: the lower index wins
            points[30] = new Vector3(float.NaN, 0f, 0f);
            points[31] = new Vector3(float.PositiveInfinity, 0f, 0f);
            const float radiusSquared = 1e-1f;
            var grid = new PointGrid(points, radiusSquared);
            var queries = new System.Collections.Generic.List<Vector3> { new Vector3(0.5f, 0.5f, 0.5f), new Vector3(9f, 9f, 9f), new Vector3(float.NaN, 0f, 0f) };
            for (int i = 0; i < 400; i++)
                queries.Add(new Vector3((float)random.NextDouble() * 5f - 2.5f, (float)random.NextDouble() * 5f - 2.5f, (float)random.NextDouble() * 5f - 2.5f));
            foreach (var q in queries)
            {
                float best = float.MaxValue;
                int expected = -1;
                for (int r = 0; r < points.Length; r++)
                {
                    float d = Vector3.SqrMagnitude(points[r] - q);
                    if (d < best) { best = d; expected = r; }
                }
                if (!(best < radiusSquared)) expected = -1;
                Assert.That(grid.Nearest(q), Is.EqualTo(expected), $"query {q}");
            }
            Assert.That(grid.Nearest(new Vector3(0.5f, 0.5f, 0.5f)), Is.EqualTo(10));
        }
    }
}
