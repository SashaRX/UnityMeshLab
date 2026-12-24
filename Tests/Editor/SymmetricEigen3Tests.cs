using System;
using NUnit.Framework;

namespace SashaRX.UnityMeshLab.Tests
{
    public class SymmetricEigen3Tests
    {
        static double[,] Identity() => new double[,] { { 1, 0, 0 }, { 0, 1, 0 }, { 0, 0, 1 } };

        [TestCase(0, 1)]
        [TestCase(0, 2)]
        [TestCase(1, 2)]
        public void ARotationZeroesItsPairAndKeepsTheTrace(int p, int q)
        {
            var a = new double[,] { { 4, 1, -2 }, { 1, 3, 0.5 }, { -2, 0.5, 6 } };
            var v = Identity();
            SymmetricEigen3.Rotate(a, v, p, q);
            Assert.AreEqual(0, a[p, q], 1e-12);
            Assert.AreEqual(0, a[q, p], 1e-12);
            Assert.AreEqual(13, a[0, 0] + a[1, 1] + a[2, 2], 1e-12);
        }

        [Test]
        public void SweepsGiveTheMatrixBackFromItsAxesAndValues()
        {
            // Equal diagonal elements too: the pair is then turned by 45 degrees.
            var source = new double[,] { { 2, 1, 0.25 }, { 1, 2, -0.5 }, { 0.25, -0.5, 5 } };
            var a = (double[,])source.Clone();
            var v = Identity();
            for (int sweep = 0; sweep < 32; sweep++)
            {
                SymmetricEigen3.Rotate(a, v, 0, 1);
                SymmetricEigen3.Rotate(a, v, 0, 2);
                SymmetricEigen3.Rotate(a, v, 1, 2);
            }
            for (int r = 0; r < 3; r++)
                for (int c = 0; c < 3; c++)
                {
                    double back = 0, square = 0;
                    for (int k = 0; k < 3; k++)
                    {
                        back += v[r, k] * a[k, k] * v[c, k];
                        square += v[k, r] * v[k, c];
                    }
                    Assert.AreEqual(source[r, c], back, 1e-12, $"[{r},{c}]");
                    Assert.AreEqual(r == c ? 1 : 0, square, 1e-12, $"axes {r} and {c}");
                }
        }
    }
}
