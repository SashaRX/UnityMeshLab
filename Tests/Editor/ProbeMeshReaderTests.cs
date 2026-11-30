using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public sealed class ProbeMeshReaderTests
    {
        [Test]
        public void ReadsAMeshThatIsNotReadable()
        {
            var mesh = new Mesh
            {
                vertices = new[] { Vector3.zero, Vector3.up, Vector3.right, Vector3.forward },
                triangles = new[] { 0, 1, 2, 0, 2, 3 },
            };
            try
            {
                mesh.UploadMeshData(true);
                Assert.IsFalse(mesh.isReadable);

                var (vertices, submeshes) = ProbeMeshReader.Read(mesh);

                Assert.AreEqual(4, vertices.Length);
                Assert.AreEqual(Vector3.forward, vertices[3]);
                Assert.AreEqual(1, submeshes.Length);
                CollectionAssert.AreEqual(new[] { 0, 1, 2, 0, 2, 3 }, submeshes[0]);
            }
            finally
            {
                Object.DestroyImmediate(mesh);
            }
        }
    }
}
