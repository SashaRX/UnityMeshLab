using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public class FiniteValuesTests
    {
        [Test]
        public void NaNAndInfinityAreNotFiniteInAnyComponent()
        {
            Assert.IsTrue(FiniteValues.Finite(1f));
            Assert.IsTrue(FiniteValues.Finite(-2.5));
            Assert.IsFalse(FiniteValues.Finite(float.NaN));
            Assert.IsFalse(FiniteValues.Finite(double.PositiveInfinity));
            Assert.IsTrue(FiniteValues.Finite(new Vector2(1, 2)));
            Assert.IsFalse(FiniteValues.Finite(new Vector2(1, float.NegativeInfinity)));
            Assert.IsTrue(FiniteValues.Finite(new Vector3(1, 2, 3)));
            Assert.IsFalse(FiniteValues.Finite(new Vector3(1, 2, float.NaN)));
            Assert.IsTrue(FiniteValues.Finite(new Vector4(1, 2, 3, 4)));
            Assert.IsFalse(FiniteValues.Finite(new Vector4(1, 2, 3, float.PositiveInfinity)));
        }
    }
}
