using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    /// <summary>The fit of a collider to its model, measured both ways.</summary>
    public class CollisionFitTests
    {
        [Test]
        public void TheSameMeshFitsExactly()
        {
            CollisionTestShapes.GridBox(new Vector3(2, 1, 1), 4, out var positions, out var indices);
            var fit = CollisionFit.Measure(positions, indices, positions, indices);
            Assert.IsTrue(fit.Measured);
            Assert.AreEqual(0, fit.max, 1e-5f);
            Assert.AreEqual(0, fit.mean, 1e-5f);
            Assert.AreEqual(Mathf.Sqrt(6), fit.diagonal, 1e-4f);
        }

        [Test]
        public void ALargerBoxStandsOffByTheDifference()
        {
            CollisionTestShapes.GridBox(new Vector3(2, 1, 1), 4, out var positions, out var indices);
            CollisionTestShapes.GridBox(new Vector3(2.2f, 1.2f, 1.2f), 1, out var larger, out var largerIndices);
            var fit = CollisionFit.Measure(positions, indices, larger, largerIndices);
            // Faces .1 apart; a corner of the larger box is .1√3 from the model.
            Assert.AreEqual(.1f * Mathf.Sqrt(3), fit.max, 1e-4f);
            Assert.GreaterOrEqual(fit.mean, .1f - 1e-4f);
            Assert.Less(fit.mean, fit.max);
        }

        [Test]
        public void ItGoesBothWays()
        {
            // A collider that covers only half of the model: the model's far half is far from it.
            CollisionTestShapes.GridBox(new Vector3(2, 1, 1), 4, out var positions, out var indices);
            CollisionTestShapes.GridBox(new Vector3(1, 1, 1), 1, out var half, out var halfIndices);
            for (int i = 0; i < half.Length; i++) half[i] += new Vector3(-.5f, 0, 0);
            var fit = CollisionFit.Measure(positions, indices, half, halfIndices);
            Assert.AreEqual(1, fit.max, 1e-4f);
        }

        [Test]
        public void NothingToMeasureIsNotMeasured()
        {
            CollisionTestShapes.GridBox(Vector3.one, 1, out var positions, out var indices);
            Assert.IsFalse(CollisionFit.Measure(positions, indices, positions, new int[0]).Measured);
            Assert.IsFalse(CollisionFit.Measure(positions, new int[0], positions, indices).Measured);
        }
    }
}
