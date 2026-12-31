using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.MeshLab.Tests
{
    /// <summary>
    /// What reads a mesh's surface reads the quads of a model imported with Keep Quads as
    /// their two triangles, and leaves lines out.
    /// </summary>
    public class MeshFacesTests
    {
        /// <summary>Two quads side by side, vertex for vertex apart, and a triangle in a submesh of its own.</summary>
        internal static Mesh QuadsAndTriangle()
        {
            var mesh = new Mesh { name = "Keep Quads import" };
            mesh.vertices = new[] { Vector3.zero, Vector3.right, new Vector3(1, 1, 0), Vector3.up,
                Vector3.right, new Vector3(2, 0, 0), new Vector3(2, 1, 0), new Vector3(1, 1, 0),
                new Vector3(5, 0, 0), new Vector3(6, 0, 0), new Vector3(5, 1, 0) };
            mesh.uv = System.Array.ConvertAll(mesh.vertices, p => new Vector2(p.x, p.y));
            mesh.subMeshCount = 2;
            mesh.SetIndices(new[] { 0, 1, 2, 3, 4, 5, 6, 7 }, MeshTopology.Quads, 0);
            mesh.SetIndices(new[] { 8, 9, 10 }, MeshTopology.Triangles, 1);
            mesh.RecalculateNormals();
            return mesh;
        }

        static readonly int[] QuadTriangles = { 0, 1, 2, 0, 2, 3, 4, 5, 6, 4, 6, 7 };

        [Test]
        public void AQuadCountsAndReadsAsTwoTriangles()
        {
            var mesh = QuadsAndTriangle();
            try
            {
                Assert.AreEqual(5, MeshFaces.TriangleCount(mesh));
                Assert.AreEqual(4, MeshFaces.TriangleCount(mesh, 0));
                Assert.AreEqual(5, MeshHygieneUtility.GetTriangleCount(mesh));
                CollectionAssert.AreEqual(QuadTriangles, MeshFaces.Triangles(mesh, 0));
                CollectionAssert.AreEqual(QuadTriangles, MeshFaces.Triangles(mesh.GetIndices(0), MeshTopology.Quads),
                    "the split from the native indices is the one Unity hands out");
                mesh.SetIndices(new[] { 0, 1, 1, 2 }, MeshTopology.Lines, 1);
                Assert.AreEqual(4, MeshFaces.TriangleCount(mesh), "lines are no faces");
                Assert.AreEqual(0, MeshFaces.Triangles(mesh, 1).Length);
            }
            finally { Object.DestroyImmediate(mesh); }
        }

        [TestCase(true)]
        [TestCase(false)]
        public void LightProbesReadQuads(bool readable)
        {
            var mesh = QuadsAndTriangle();
            try
            {
                if (!readable) mesh.UploadMeshData(true);
                var (vertices, submeshes) = ProbeMeshReader.Read(mesh);
                Assert.AreEqual(11, vertices.Length);
                Assert.AreEqual(2, submeshes.Length);
                CollectionAssert.AreEqual(QuadTriangles, submeshes[0]);
                CollectionAssert.AreEqual(new[] { 8, 9, 10 }, submeshes[1]);
            }
            finally { Object.DestroyImmediate(mesh); }
        }

        [Test]
        public void ACollisionSourceMayHoldQuadsButNoLines()
        {
            var mesh = QuadsAndTriangle();
            try
            {
                Assert.IsNull(CollisionMeshBuilder.ReadSource(mesh, out _, out var indices));
                CollectionAssert.AreEqual(QuadTriangles, indices.Take(12));
                mesh.SetIndices(new[] { 0, 1, 1, 2 }, MeshTopology.Lines, 1);
                StringAssert.Contains("triangles or quads", CollisionMeshBuilder.ReadSource(mesh, out _, out _));
            }
            finally { Object.DestroyImmediate(mesh); }
        }

        [Test]
        public void AMirroredCollisionMeshKeepsItsQuadsAndTheirDiagonals()
        {
            var mesh = QuadsAndTriangle();
            try
            {
                MeshGeometry.TransformCollisionMesh(mesh, Matrix4x4.Scale(new Vector3(-1, 1, 1)));
                Assert.AreEqual(MeshTopology.Quads, mesh.GetTopology(0));
                CollectionAssert.AreEqual(new[] { 0, 3, 2, 1, 4, 7, 6, 5 }, mesh.GetIndices(0));
                CollectionAssert.AreEqual(new[] { 8, 10, 9 }, mesh.GetIndices(1));
                Assert.AreEqual(-2f, mesh.vertices[5].x);
            }
            finally { Object.DestroyImmediate(mesh); }
        }

        [Test]
        public void FoliageNormalsTakeQuadsAndGiveThemBack()
        {
            using var fixture = new FoliageNormalTransferTests.Fixture();
            var mesh = QuadsAndTriangle();
            Mesh result = null;
            try
            {
                fixture.root.GetComponent<MeshFilter>().sharedMesh = mesh;
                Assert.IsTrue(FoliageLodSelection.HasEligibleRenderer(fixture.root));
                Assert.IsTrue(FoliageTargetSnapshot.HasValidUv0(mesh.uv, mesh.vertexCount, QuadTriangles));
                var settings = FoliageSurfaceSamplerTests.Settings();
                settings.selection = FoliageFaceSelection.SelectedSubmeshIndices; settings.submeshes = new[] { 0 };
                using var target = new FoliageTargetSnapshot(fixture.renderer, Matrix4x4.identity, settings, CancellationToken.None);
                CollectionAssert.AreEqual(QuadTriangles, target.selectedIndices);
                result = target.BuildResult(System.Array.ConvertAll(target.localNormals, _ => Vector3.up), false, CancellationToken.None, out _);
                Assert.AreEqual(MeshTopology.Quads, result.GetTopology(0));
                Assert.AreEqual(8, result.GetIndexCount(0));
                Assert.AreEqual(Vector3.up, result.normals[result.GetIndices(0)[7]]);
            }
            finally { if (result) Object.DestroyImmediate(result); Object.DestroyImmediate(mesh); }
        }

        [Test]
        public void TheDiagonalOfAQuadIsNoEdgeOfTheModel()
        {
            var mesh = QuadsAndTriangle();
            try
            {
                var report = EdgeAnalyzer.Analyze(mesh, out _);
                Assert.AreEqual(10, report.totalEdges, "seven of the two quads, three of the triangle");
                Assert.AreEqual(9, report.borderEdges);

                var triangles = mesh.triangles;
                var data = ViewportTopology.Build(mesh.vertices, triangles, CancellationToken.None, new[] { true, false, true, false, false });
                Assert.AreEqual(12, data.edges.Length);
                Assert.AreEqual(2, System.Array.FindAll(data.edges, e => e.diagonal).Length);
                Assert.AreEqual(2, data.rims.Length, "a diagonal opens no hole");
                Assert.AreEqual(2, data.FaceOf(3)); Assert.AreEqual(2, data.FaceOf(2)); Assert.AreEqual(4, data.FaceOf(4));
                CollectionAssert.AreEqual(new[] { new Vector3(1, 0, 0), new Vector3(2, 0, 0), new Vector3(2, 1, 0), new Vector3(1, 1, 0) }, data.FaceCorners(2));
                Assert.AreEqual(3, data.FaceCorners(4).Length);
            }
            finally { Object.DestroyImmediate(mesh); }
        }

        [Test]
        public void TheViewportPicksAModelOfQuads()
        {
            var mesh = QuadsAndTriangle();
            using var inspection = new MeshInspection();
            try
            {
                Assert.IsTrue(inspection.OnlyFaces(mesh));
                var items = new[] { new MeshViewport3D.Item(mesh, Matrix4x4.identity) };
                Assert.IsTrue(inspection.Pick(items, new Vector3(.2f, .8f, -5), Vector3.forward, out int item), "the second half of the first quad");
                Assert.AreEqual(0, item);
                Assert.IsFalse(inspection.Pick(items, new Vector3(3, .5f, -5), Vector3.forward, out _));
            }
            finally { Object.DestroyImmediate(mesh); }
        }
    }
}
