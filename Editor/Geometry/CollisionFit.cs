// CollisionFit.cs — how far a collision mesh stands from its model, measured both ways:
// the model's points to the collider's surface and the collider's points to the model's.
// Pure data: arrays in, numbers out, safe on a worker.

using System.Threading;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static class CollisionFit
    {
        internal struct Fit
        {
            /// <summary>Largest distance found, model units; negative when nothing could be measured.</summary>
            internal float max;
            /// <summary>Mean of the distances, model units.</summary>
            internal float mean;
            /// <summary>The model's bounds diagonal, model units.</summary>
            internal float diagonal;

            internal bool Measured => max >= 0;
            /// <summary>The largest distance as a fraction of the model's bounds diagonal.</summary>
            internal float MaxOfDiagonal => diagonal > 0 && max > 0 ? max / diagonal : 0;
        }

        internal static readonly Fit None = new Fit { max = -1 };

        /// <summary>
        /// The distances, both ways, from every vertex a triangle uses and every triangle's centre
        /// to the nearest point of the other mesh's triangles.
        /// </summary>
        internal static Fit Measure(Vector3[] source, int[] sourceIndices, Vector3[] result, int[] resultIndices,
            CancellationToken cancel = default)
        {
            if (sourceIndices.Length < 3 || resultIndices.Length < 3) return None;
            var fit = new Fit { diagonal = CollisionSimplifier.Diagonal(source) };
            var toResult = new TriangleBvh(result, resultIndices, cancel);
            var toSource = new TriangleBvh(source, sourceIndices, cancel);
            double sum = 0;
            int count = 0;
            Accumulate(source, sourceIndices, toResult, ref fit.max, ref sum, ref count, cancel);
            Accumulate(result, resultIndices, toSource, ref fit.max, ref sum, ref count, cancel);
            fit.mean = count > 0 ? (float)(sum / count) : 0;
            return fit;
        }

        static void Accumulate(Vector3[] points, int[] indices, TriangleBvh other, ref float max, ref double sum, ref int count,
            CancellationToken cancel)
        {
            var seen = new bool[points.Length];
            int triangles = indices.Length / 3;
            for (int t = 0; t < triangles; t++)
            {
                if ((t & 1023) == 0) cancel.ThrowIfCancellationRequested();
                Vector3 a = points[indices[t * 3]], b = points[indices[t * 3 + 1]], c = points[indices[t * 3 + 2]];
                Add(Distance(other, (a + b + c) / 3f), ref max, ref sum, ref count);
                for (int k = 0; k < 3; k++)
                {
                    int v = indices[t * 3 + k];
                    if (seen[v]) continue;
                    seen[v] = true;
                    Add(Distance(other, points[v]), ref max, ref sum, ref count);
                }
            }
        }

        static float Distance(TriangleBvh other, Vector3 point) => Mathf.Sqrt(other.FindNearest(point).distSq);

        static void Add(float distance, ref float max, ref double sum, ref int count)
        {
            if (distance > max) max = distance;
            sum += distance;
            count++;
        }
    }
}
