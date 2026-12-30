// VertexAOBakerBlurTests.cs — regression coverage for the AO blur passes:
// optional mesh attributes and bounded work on dense/degenerate meshes.

using NUnit.Framework;
using UnityEngine;

namespace SashaRX.MeshLab.Tests
{
    public class VertexAOBakerBlurTests
    {
        [Test]
        public void BlurAO_EmptyNormalsWithDuplicatePositions_DoesNotThrow()
        {
            var ao = new[] { 0f, 1f, 0.5f };
            var positions = new[]
            {
                Vector3.zero,
                Vector3.zero,
                Vector3.right,
            };

            float[] result = null;
            Assert.DoesNotThrow(() => result = VertexAOBaker.BlurAO(
                ao, new int[0], ao.Length, 1, 1f,
                positions, new Vector3[0], null,
                false, true));

            // The two coincident vertices are seam-connected (missing normals are
            // treated as "unavailable", not as a zero vector), so their AO swaps.
            // The isolated vertex has no neighbors and keeps its value.
            Assert.That(result[0], Is.EqualTo(1f).Within(0.0001f));
            Assert.That(result[1], Is.EqualTo(0f).Within(0.0001f));
            Assert.That(result[2], Is.EqualTo(0.5f).Within(0.0001f));
        }

        [Test, Timeout(15000)]
        public void BlurAO_DenseCoincidentVertices_CompletesWithBoundedWork()
        {
            const int vertexCount = 2000;
            var ao = new float[vertexCount];
            var positions = new Vector3[vertexCount];
            for (int i = 0; i < vertexCount; i++)
                ao[i] = i % 2;

            var result = VertexAOBaker.BlurAO(
                ao, new int[0], vertexCount, 1, 1f, positions);

            Assert.AreEqual(vertexCount, result.Length);
            Assert.AreNotEqual(ao[0], result[0],
                "Seam blur should remain functional while bounding dense-mesh work.");
        }

        [Test]
        public void BlurAO3D_SmallNeighborhood_AveragesAllVertices()
        {
            float[] ao = { 0f, 0.5f, 1f };
            var positions = new[] { Vector3.zero, Vector3.zero, Vector3.zero };

            float[] result = VertexAOBaker.BlurAO3D(ao, positions, 1, 1f, 1f);

            Assert.That(result[0], Is.EqualTo(0.5f).Within(0.0001f));
            Assert.That(result[1], Is.EqualTo(0.5f).Within(0.0001f));
            Assert.That(result[2], Is.EqualTo(0.5f).Within(0.0001f));
        }

        // The neighbour's cell is one further along two axes: at the model's origin as anywhere else it weighs once.
        [TestCase(0f)]
        [TestCase(10f)]
        public void BlurAO3D_NeighbourInADiagonalCell_CountsOnce(float shift)
        {
            var positions = new[] { new Vector3(.5f, .5f, .5f), new Vector3(1.05f, 1.05f, .5f) };
            for (int i = 0; i < positions.Length; i++) positions[i] += Vector3.right * shift;
            float weight = 1f - Vector3.Distance(positions[0], positions[1]);
            float[] blurred = VertexAOBaker.BlurAO3D(new[] { 0f, 1f }, positions, 1, 1f, 1f);
            Assert.AreEqual(weight / (1f + weight), blurred[0], 1e-5f);
        }

        [Test, Timeout(30000)]
        public void BlurAO3D_DenseMesh_CompletesWithinWorkBudget()
        {
            const int vertexCount = 50000;
            var ao = new float[vertexCount];
            var positions = new Vector3[vertexCount];
            for (int i = 0; i < vertexCount; i++)
                ao[i] = i % 2;

            // The work budget is enforced by [Timeout] alone: a wall-clock
            // assertion inside the test measures the CI runner, not the budget.
            float[] result = VertexAOBaker.BlurAO3D(ao, positions, 10, 1f, 0.01f);

            Assert.That(result, Has.Length.EqualTo(vertexCount));
        }

        // Vertices a centimetre apart within ten: more around each one than are looked at.
        [Test]
        public void BlurAO3D_DenseSheet_SoftensAStepAlikeOnBothSides()
        {
            const int side = 120;
            var ao = new float[side * side];
            var positions = new Vector3[side * side];
            for (int z = 0; z < side; z++)
                for (int x = 0; x < side; x++)
                {
                    ao[z * side + x] = x < side / 2 ? 0f : 1f;
                    positions[z * side + x] = new Vector3(x - side / 2, 0f, z) * 0.01f;
                }

            float[] result = VertexAOBaker.BlurAO3D(ao, positions, 1, 1f, 0.1f);

            // The mean of a column of vertices clear of the sheet's ends.
            float Column(int x)
            {
                float sum = 0f;
                for (int z = 20; z < side - 20; z++) sum += result[z * side + x];
                return sum / (side - 40);
            }
            for (int away = 0; away < 9; away++)
                Assert.AreEqual(Column(side / 2 - 1 - away), 1f - Column(side / 2 + away), 0.02f, away + " cm from the step");
            Assert.AreEqual(0.45f, Column(side / 2 - 1), 0.02f, "Beside the step: near the middle of both sides.");
        }
    }
}
