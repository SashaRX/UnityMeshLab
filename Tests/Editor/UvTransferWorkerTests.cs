// UvTransferWorkerTests.cs — the parts of UV2 Transfer's first stages that a run hands to a worker: the analysis of UV0,
// the triangle order and the edge weld. Each reads its mesh first and touches no Unity object after, so it gives on a
// worker what its call in one piece gives.
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public class UvTransferWorkerTests
    {
        const int Columns = 6;

        // A strip of quads, each with its four corners to itself: every edge between two quads of one submesh is a false seam. With
        // everyChannel the other channels differ from corner to corner, so that a weld has values to average and to choose
        // between.
        static Mesh Strip(bool everyChannel)
        {
            var corners = new[] { Vector3.zero, Vector3.right, new Vector3(1, 1), Vector3.up };
            var positions = Enumerable.Range(0, Columns).SelectMany(c => corners.Select(p => p + Vector3.right * c)).ToArray();
            var mesh = new Mesh { name = "Strip" };
            mesh.vertices = positions;
            mesh.normals = positions.Select(_ => Vector3.back).ToArray();
            mesh.tangents = positions.Select(_ => new Vector4(1, 0, 0, 1)).ToArray();
            mesh.uv = positions.Select(p => new Vector2(p.x / Columns, p.y)).ToArray();
            if (everyChannel)
            {
                mesh.colors = positions.Select((_, i) => new Color(i / 24f, 1 - i / 24f, .5f, 1)).ToArray();
                mesh.uv2 = positions.Select((p, i) => new Vector2(i / 24f, p.y)).ToArray();
                mesh.SetUVs(3, positions.Select((p, i) => new Vector4(p.x, p.y, i, 1)).ToList());
            }
            mesh.subMeshCount = 2;
            mesh.SetTriangles(Quads(0, 2), 0);
            mesh.SetTriangles(Quads(2, Columns), 1);
            return mesh;
        }

        static int[] Quads(int first, int end) =>
            Enumerable.Range(first, end - first).SelectMany(c => new[] { 0, 1, 2, 0, 2, 3 }.Select(i => c * 4 + i)).ToArray();

        static T OnWorker<T>(System.Func<T> work) => Task.Run(work).GetAwaiter().GetResult();

        [Test]
        public void TheAnalysisIsTheSameOnAWorker()
        {
            var mesh = Strip(everyChannel: false);
            try
            {
                var expected = Uv0Analyzer.Analyze(mesh);
                var actual = OnWorker(Uv0Analyzer.Analyzing(mesh));
                Assert.AreEqual((Columns - 2) * 2, expected.falseSeamPairs, "Every edge between two quads is a false seam but the border of the two submeshes.");
                Assert.AreEqual(expected, actual);
            }
            finally { Object.DestroyImmediate(mesh); }
        }

        [Test]
        public void TheWeldIsTheSameOnAWorker()
        {
            var mesh = Strip(everyChannel: true);
            var before = TransferMeshSnapshot.Capture(mesh);
            Mesh expected = null, actual = null;
            try
            {
                expected = Uv0Analyzer.UvEdgeWeld(mesh);
                Assert.AreEqual(Columns * 2 + 2, expected.vertexCount, "Every edge between two quads is a false seam.");
                var source = Uv0Analyzer.ReadEdgeWeld(mesh);
                actual = OnWorker(() => Uv0Analyzer.WeldEdges(source)).ToMesh();
                CollectionAssert.AreEqual(TransferMeshSnapshot.Capture(expected), TransferMeshSnapshot.Capture(actual));
                Assert.AreEqual(expected.bounds, actual.bounds);
                CollectionAssert.AreEqual(before, TransferMeshSnapshot.Capture(mesh), "The mesh that was read stays as it is.");

                var again = Uv0Analyzer.ReadEdgeWeld(actual);
                Assert.IsNull(OnWorker(() => Uv0Analyzer.WeldEdges(again)), "A mesh with no false seam stays as it is.");
            }
            finally
            {
                if (expected != mesh) Object.DestroyImmediate(expected);
                Object.DestroyImmediate(actual);
                Object.DestroyImmediate(mesh);
            }
        }

        [Test]
        public void TheTriangleOrderIsTheSameOnAWorker()
        {
            var expected = Strip(everyChannel: true);
            var actual = Strip(everyChannel: true);
            try
            {
                Assert.IsTrue(MeshOptimizer.OptimizeUvTriangleOrder(expected).ok);
                var order = MeshOptimizer.ReadUvTriangles(actual);
                Assert.IsTrue(OnWorker(() => MeshOptimizer.OrderUvTriangles(order)).ok);
                MeshOptimizer.WriteUvTriangles(actual, order);
                CollectionAssert.AreEqual(TransferMeshSnapshot.Capture(expected), TransferMeshSnapshot.Capture(actual));
            }
            finally { Object.DestroyImmediate(expected); Object.DestroyImmediate(actual); }
        }

        [Test]
        public void OrderedTrianglesAreTheOnesReadWithoutTheirBaseVertex()
        {
            const int baseVertex = 4;
            var order = new MeshOptimizer.UvTriangleOrder
            {
                positions = Enumerable.Range(0, 12).Select(i => new Vector3(i / 2, i % 2)).ToArray(),
                baseVertices = new[] { 0, baseVertex },
            };
            var triangles = Enumerable.Range(0, 6).SelectMany(i => new[] { i, i + 1, i + 2 }).ToArray();
            order.triangles.Add(triangles.ToArray());
            order.triangles.Add(triangles.Select(i => i + baseVertex).ToArray());

            Assert.IsTrue(MeshOptimizer.OrderUvTriangles(order).ok);

            foreach (var ordered in order.triangles)
                CollectionAssert.AreEquivalent(Faces(triangles), Faces(ordered));
        }

        // Each triangle by its corners in their turn from the smallest: the order may start a triangle at another corner.
        static string[] Faces(int[] triangles) =>
            Enumerable.Range(0, triangles.Length / 3).Select(t =>
            {
                var corners = new[] { triangles[t * 3], triangles[t * 3 + 1], triangles[t * 3 + 2] };
                int first = System.Array.IndexOf(corners, corners.Min());
                return string.Join(" ", Enumerable.Range(0, 3).Select(i => corners[(first + i) % 3]));
            }).ToArray();
    }
}
