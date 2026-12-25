using NUnit.Framework;
using UnityEngine;

namespace SashaRX.MeshLab.Tests
{
    /// <summary>What the vertex rewrite of <see cref="MeshOptimizer.Optimize"/> cannot carry over leaves the mesh as it was.</summary>
    public class MeshOptimizerTests
    {
        static Mesh Triangle() => new Mesh
        {
            name = "Triangle", vertices = new[] { Vector3.zero, Vector3.right, Vector3.up }, triangles = new[] { 0, 1, 2 },
        };

        static void AssertRefused(Mesh mesh, string why)
        {
            var result = MeshOptimizer.Optimize(mesh);
            Assert.IsFalse(result.ok);
            StringAssert.Contains(why, result.error);
            Assert.AreEqual(3, mesh.vertexCount, "the mesh keeps its vertices");
        }

        [TestCase(MeshTopology.Lines)]
        [TestCase(MeshTopology.Points)]
        public void ASubmeshWithoutFacesIsRefused(MeshTopology topology)
        {
            var mesh = Triangle();
            try
            {
                mesh.subMeshCount = 2;
                mesh.SetIndices(new[] { 0, 1 }, topology, 1);
                AssertRefused(mesh, "lines or points");
                CollectionAssert.AreEqual(new[] { 0, 1 }, mesh.GetIndices(1));
            }
            finally { Object.DestroyImmediate(mesh); }
        }

        [Test]
        public void ASkinnedMeshIsRefused()
        {
            var mesh = Triangle();
            try
            {
                var weight = new BoneWeight { weight0 = 1f };
                mesh.boneWeights = new[] { weight, weight, weight };
                mesh.bindposes = new[] { Matrix4x4.identity };
                AssertRefused(mesh, "skin");
                Assert.AreEqual(3, mesh.boneWeights.Length);
            }
            finally { Object.DestroyImmediate(mesh); }
        }

        [Test]
        public void AMeshWithBlendShapesIsRefused()
        {
            var mesh = Triangle();
            try
            {
                mesh.AddBlendShapeFrame("Open", 100f, new[] { Vector3.up, Vector3.up, Vector3.up }, null, null);
                AssertRefused(mesh, "blend shapes");
                Assert.AreEqual(1, mesh.blendShapeCount);
            }
            finally { Object.DestroyImmediate(mesh); }
        }

        [Test]
        public void UvSavedForOptimizedVerticesGoesToAMeshLeftAsItIsOnlyByPosition()
        {
            var mesh = Triangle();
            try
            {
                mesh.AddBlendShapeFrame("Open", 100f, new[] { Vector3.up, Vector3.up, Vector3.up }, null, null);
                var entry = new MeshUv2Entry { uv2 = new[] { Vector2.up, Vector2.zero, Vector2.right } };
                Assert.IsFalse(Uv2AssetPostprocessor.OptimizeAsSaved(mesh, entry), "as many numbers, but in another order");
                entry.vertPositions = new[] { Vector3.up, Vector3.zero };
                Assert.IsFalse(Uv2AssetPostprocessor.OptimizeAsSaved(mesh, entry), "positions of other vertices");
                entry.vertPositions = new[] { Vector3.up, Vector3.zero, Vector3.right };
                Assert.IsTrue(Uv2AssetPostprocessor.OptimizeAsSaved(mesh, entry));
            }
            finally { Object.DestroyImmediate(mesh); }
        }
    }
}
