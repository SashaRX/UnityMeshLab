using NUnit.Framework;

namespace SashaRX.UnityMeshLab.Tests
{
    public class RowMajor3x3Tests
    {
        [Test]
        public void DeterminantIsRowByRow()
        {
            var m = new double[] { 2, 0, 1, 1, 3, 0, 0, 1, 4 };
            Assert.AreEqual(2 * 12 - 0 + 1 * 1, RowMajor3x3.Determinant(m), 1e-12);
            Assert.AreEqual(0, RowMajor3x3.Determinant(new double[] { 1, 2, 3, 2, 4, 6, 0, 1, 1 }), 1e-12);
        }

        [Test]
        public void InverseTimesMatrixIsIdentity()
        {
            var m = new double[] { 2, -1, 0.5, 1, 3, 0, 0, 1, 4 };
            var inv = new double[9];
            RowMajor3x3.Invert(m, RowMajor3x3.Determinant(m), inv);
            for (int r = 0; r < 3; r++)
                for (int c = 0; c < 3; c++)
                {
                    double v = m[r * 3] * inv[c] + m[r * 3 + 1] * inv[3 + c] + m[r * 3 + 2] * inv[6 + c];
                    Assert.AreEqual(r == c ? 1 : 0, v, 1e-12, $"[{r},{c}]");
                }
        }
    }
}
