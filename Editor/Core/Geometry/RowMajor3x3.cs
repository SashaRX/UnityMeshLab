namespace SashaRX.UnityMeshLab
{
    /// <summary>
    /// A 3×3 matrix of doubles stored row by row (m[row * 3 + column]), as the FBX writers keep a
    /// node's linear map: its determinant and its inverse by cofactors. Each caller keeps its own
    /// test of when a determinant is too small to invert; never a local copy of the formulas.
    /// </summary>
    internal static class RowMajor3x3
    {
        internal static double Determinant(double[] m)
            => m[0] * (m[4] * m[8] - m[5] * m[7]) - m[1] * (m[3] * m[8] - m[5] * m[6]) + m[2] * (m[3] * m[7] - m[4] * m[6]);

        /// <summary>The inverse of <paramref name="m"/> into <paramref name="result"/>, given its nonzero determinant.</summary>
        internal static void Invert(double[] m, double determinant, double[] result)
        {
            double det = determinant;
            result[0] = (m[4] * m[8] - m[5] * m[7]) / det;
            result[1] = (m[2] * m[7] - m[1] * m[8]) / det;
            result[2] = (m[1] * m[5] - m[2] * m[4]) / det;
            result[3] = (m[5] * m[6] - m[3] * m[8]) / det;
            result[4] = (m[0] * m[8] - m[2] * m[6]) / det;
            result[5] = (m[2] * m[3] - m[0] * m[5]) / det;
            result[6] = (m[3] * m[7] - m[4] * m[6]) / det;
            result[7] = (m[1] * m[6] - m[0] * m[7]) / det;
            result[8] = (m[0] * m[4] - m[1] * m[3]) / det;
        }
    }
}
