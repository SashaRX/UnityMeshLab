using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    // The meshes Cleanup's Show draws its marks with are made once per shape and let go together.
    public sealed class CleanupShapeMeshesTests
    {
        static FindingShape Shape(int[] triangles, int[] edges, int[] points)
        {
            var shape = new FindingShape { positions = new[] { Vector3.zero, Vector3.right, Vector3.up, new Vector3(2, 2, 0) } };
            shape.triangles.AddRange(triangles);
            shape.edges.AddRange(edges);
            shape.points.AddRange(points);
            return shape;
        }

        [Test]
        public void AShapeIsMadeOnceAndGoesWithTheOthers()
        {
            var meshes = new CleanupShapeMeshes();
            var shape = Shape(new[] { 0, 1, 2 }, new[] { 2, 3 }, new[] { 3 });

            var (lines, points) = meshes.Meshes(shape);

            Assert.AreEqual(MeshTopology.Lines, lines.GetTopology(0));
            CollectionAssert.AreEqual(new[] { 0, 1, 1, 2, 2, 0, 2, 3 }, lines.GetIndices(0), "a face by its three edges, then the edges");
            CollectionAssert.AreEqual(new[] { new Vector3(2, 2, 0) }, points.vertices, "the marked vertices alone");
            Assert.AreSame(lines, meshes.Meshes(shape).lines, "A repaint draws the same mesh again.");
            Assert.AreSame(points, meshes.Meshes(shape).points);

            meshes.Dispose();

            Assert.IsFalse(lines);
            Assert.IsFalse(points);
        }

        [Test]
        public void AShapeWithoutEdgesOrPointsHasNoMeshForThem()
        {
            using (var meshes = new CleanupShapeMeshes())
            {
                Assert.IsNull(meshes.Meshes(Shape(new int[0], new int[0], new[] { 1 })).lines);
                Assert.IsNull(meshes.Meshes(Shape(new int[0], new[] { 0, 1 }, new int[0])).points);
            }
        }
    }
}
