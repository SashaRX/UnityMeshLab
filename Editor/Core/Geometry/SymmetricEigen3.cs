using System;

namespace SashaRX.UnityMeshLab
{
    /// <summary>
    /// The principal axes of a symmetric 3×3 matrix (a covariance) by Jacobi rotations: the one
    /// rotation. Each caller sweeps the three pairs (0,1), (0,2), (1,2) until its own test says the
    /// matrix is diagonal, since that test depends on how the matrix is scaled and a changed last
    /// bit of an axis turns a chart or a collision box. Never a local copy of the rotation.
    /// </summary>
    internal static class SymmetricEigen3
    {
        /// <summary>Turns <paramref name="a"/> so that its element [p,q] becomes zero, the turn added to the eigenvectors in the columns of <paramref name="v"/>.</summary>
        internal static void Rotate(double[,] a, double[,] v, int p, int q)
        {
            if (a[p, q] == 0) return;
            double theta = (a[q, q] - a[p, p]) / (2 * a[p, q]);
            double t = Math.Sign(theta == 0 ? 1 : theta) / (Math.Abs(theta) + Math.Sqrt(theta * theta + 1));
            double c = 1 / Math.Sqrt(t * t + 1), sn = t * c;
            for (int k = 0; k < 3; k++)
            {
                double akp = a[k, p], akq = a[k, q];
                a[k, p] = c * akp - sn * akq;
                a[k, q] = sn * akp + c * akq;
            }
            for (int k = 0; k < 3; k++)
            {
                double apk = a[p, k], aqk = a[q, k];
                a[p, k] = c * apk - sn * aqk;
                a[q, k] = sn * apk + c * aqk;
            }
            for (int k = 0; k < 3; k++)
            {
                double vkp = v[k, p], vkq = v[k, q];
                v[k, p] = c * vkp - sn * vkq;
                v[k, q] = sn * vkp + c * vkq;
            }
        }
    }
}
