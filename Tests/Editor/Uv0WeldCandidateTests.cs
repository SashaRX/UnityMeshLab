using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    // The Cleanup scan offers Batch Weld for a mesh the weld changes, and for no other; by
    // position it welds across UVs but keeps a hard edge.
    public sealed class Uv0WeldCandidateTests
    {
        static Mesh Build(Vector3[] positions, Vector2[] uv, int[] triangles)
        {
            var mesh = new Mesh { vertices = positions, uv = uv, triangles = triangles };
            var normals = new Vector3[positions.Length];
            for (int i = 0; i < normals.Length; i++) normals[i] = Vector3.up;
            mesh.normals = normals;
            return mesh;
        }

        static bool WeldCandidate(Mesh mesh, WeldMode mode) => Uv0Analyzer.ReadWeldMap(mesh, mode)().Count > 0;

        [Test]
        public void ATriangleWithNoUvAreaIsNoWeldCandidate()
        {
            // The second triangle's UVs lie on one line; no two vertices share pos, UV and normal.
            var mesh = Build(
                new[] { new Vector3(0, 0, 0), new Vector3(1, 0, 0), new Vector3(1, 0, 1), new Vector3(0, 0, 1) },
                new[] { new Vector2(0, 0), new Vector2(1, 0), new Vector2(1, 1), new Vector2(2, 2) },
                new[] { 0, 2, 1, 0, 3, 2 });
            try
            {
                var report = Uv0Analyzer.Analyze(mesh);
                Assert.Greater(report.degenerateTriangles, 0, "The case needs a triangle with no UV0 area.");
                Assert.IsFalse(report.HasFalseSeams);
                Assert.IsFalse(WeldCandidate(mesh, WeldMode.Strict), "The Cleanup scan offers no weld for it.");
                Assert.IsFalse(Uv0Analyzer.WeldInPlace(mesh, WeldMode.Strict), "A weld leaves such a mesh as it is.");
                Assert.AreEqual(4, mesh.vertexCount);
            }
            finally { Object.DestroyImmediate(mesh); }
        }

        [Test]
        public void AFalseSeamIsAWeldCandidateTheWeldRemoves()
        {
            // Vertices 3 and 4 repeat 0 and 2: the same position, UV and normal on other indices.
            var mesh = Build(
                new[] { new Vector3(0, 0, 0), new Vector3(1, 0, 0), new Vector3(1, 0, 1),
                        new Vector3(0, 0, 0), new Vector3(1, 0, 1), new Vector3(0, 0, 1) },
                new[] { new Vector2(0, 0), new Vector2(1, 0), new Vector2(1, 1),
                        new Vector2(0, 0), new Vector2(1, 1), new Vector2(0, 1) },
                new[] { 0, 2, 1, 3, 5, 4 });
            try
            {
                Assert.IsTrue(Uv0Analyzer.Analyze(mesh).HasFalseSeams);
                Assert.IsTrue(WeldCandidate(mesh, WeldMode.Strict), "The Cleanup scan offers the weld.");
                Assert.IsTrue(Uv0Analyzer.WeldInPlace(mesh, WeldMode.Strict));
                Assert.AreEqual(4, mesh.vertexCount);
                Assert.IsFalse(WeldCandidate(mesh, WeldMode.Strict), "After the weld the scan offers no weld again.");
            }
            finally { Object.DestroyImmediate(mesh); }
        }

        // Two triangles of one square, each with vertices of its own: false seams along the diagonal.
        static Mesh SplitSquare() => Build(
            new[] { new Vector3(0, 0, 0), new Vector3(1, 0, 0), new Vector3(1, 0, 1),
                    new Vector3(0, 0, 0), new Vector3(1, 0, 1), new Vector3(0, 0, 1) },
            new[] { new Vector2(0, 0), new Vector2(1, 0), new Vector2(1, 1),
                    new Vector2(0, 0), new Vector2(1, 1), new Vector2(0, 1) },
            new[] { 0, 2, 1, 3, 5, 4 });

        [TestCase(false)]
        [TestCase(true)]
        public void TheBorderOfTwoSubmeshesIsNoFalseSeam(bool byPosition)
        {
            var mode = byPosition ? WeldMode.ByPosition : WeldMode.Strict;
            var mesh = SplitSquare();
            try
            {
                Assert.IsTrue(WeldCandidate(mesh, mode), "In one submesh it is one.");
                mesh.subMeshCount = 2;
                mesh.SetTriangles(new[] { 0, 2, 1 }, 0);
                mesh.SetTriangles(new[] { 3, 5, 4 }, 1);
                Assert.IsFalse(WeldCandidate(mesh, mode), "Each submesh has its own vertices, so a weld there would not last.");
                Assert.IsFalse(Uv0Analyzer.Analyze(mesh).HasFalseSeams);
                Assert.IsFalse(Uv0Analyzer.WeldInPlace(mesh, mode));
                Assert.AreEqual(6, mesh.vertexCount);
            }
            finally { Object.DestroyImmediate(mesh); }
        }

        [Test]
        public void AFalseSeamInsideASubmeshIsJoinedBesideItsBorder()
        {
            // The square's two triangles in the first submesh, the first of them once more in the second with its own vertices.
            var mesh = SplitSquare();
            var positions = mesh.vertices;
            var uv = mesh.uv;
            var twice = Build(new[] { positions[0], positions[1], positions[2], positions[3], positions[4], positions[5], positions[0], positions[1], positions[2] },
                new[] { uv[0], uv[1], uv[2], uv[3], uv[4], uv[5], uv[0], uv[1], uv[2] }, new[] { 0, 2, 1, 3, 5, 4 });
            try
            {
                twice.subMeshCount = 2;
                twice.SetTriangles(new[] { 6, 7, 8 }, 1);
                Assert.AreEqual(2, Uv0Analyzer.Analyze(twice).falseSeamPairs);
                Assert.IsTrue(Uv0Analyzer.WeldInPlace(twice, WeldMode.Strict));
                Assert.AreEqual(7, twice.vertexCount, "Four of the square and three of the second submesh.");
                Assert.IsFalse(WeldCandidate(twice, WeldMode.Strict));
            }
            finally
            {
                Object.DestroyImmediate(mesh);
                Object.DestroyImmediate(twice);
            }
        }

        [Test]
        public void AWeldByPositionJoinsDifferingUvsButKeepsHardEdges()
        {
            // Vertices 3 and 4 repeat 0 and 2 with other UVs; vertex 6 repeats 1 with another normal.
            var mesh = Build(
                new[] { new Vector3(0, 0, 0), new Vector3(1, 0, 0), new Vector3(1, 0, 1),
                        new Vector3(0, 0, 0), new Vector3(1, 0, 1), new Vector3(0, 0, 1), new Vector3(1, 0, 0) },
                new[] { new Vector2(0, 0), new Vector2(1, 0), new Vector2(1, 1),
                        new Vector2(.5f, 0), new Vector2(1, .5f), new Vector2(0, 1), new Vector2(1, 0) },
                new[] { 0, 2, 1, 3, 5, 4, 0, 6, 2 });
            var normals = mesh.normals;
            normals[6] = Vector3.right;
            mesh.normals = normals;
            try
            {
                Assert.IsFalse(WeldCandidate(mesh, WeldMode.Strict), "Strict, differing UVs are a real seam.");
                Assert.IsTrue(WeldCandidate(mesh, WeldMode.ByPosition));
                Assert.IsTrue(Uv0Analyzer.WeldInPlace(mesh, WeldMode.ByPosition));
                Assert.AreEqual(5, mesh.vertexCount, "3 and 4 join 0 and 2; 6 keeps its own normal.");
                Assert.IsFalse(WeldCandidate(mesh, WeldMode.ByPosition));
            }
            finally { Object.DestroyImmediate(mesh); }
        }
    }
}