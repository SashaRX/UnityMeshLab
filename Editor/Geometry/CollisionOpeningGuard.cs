using System.Collections.Generic;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>
    /// Keeps a collision shape from closing an opening of the model. A fit tolerance
    /// relative to a part's size closes every opening narrower than twice that tolerance:
    /// on a long wall that is a doorway. With a largest gap a shape may close
    /// (<see cref="CollisionMeshBuilder.ConvexDecompSettings.maxClosedGap"/>, model units),
    /// the tolerance stops at half of it, and a hull is measured by how far its own surface
    /// lies from the model's: a face spanning a doorway is as far from the model as half
    /// the doorway's width.
    /// </summary>
    internal static class CollisionOpeningGuard
    {
        /// <summary>Samples along each edge of a hull triangle; (n + 1)(n + 2) / 2 points per triangle.</summary>
        const int Steps = 8;

        /// <summary>Volume errors (%) tried, in order, when hulls close an opening: each splits further than the last.</summary>
        static readonly float[] VolumeErrors = { 40f, 10f, 1f };

        internal static bool Valid(float maxClosedGap) =>
            !float.IsNaN(maxClosedGap) && !float.IsInfinity(maxClosedGap) && maxClosedGap >= 0;

        /// <summary>
        /// A fit tolerance in model units: <paramref name="relative"/> of the part's
        /// <paramref name="diagonal"/>, and at most half the largest gap a shape may close.
        /// Zero <paramref name="maxClosedGap"/> sets no limit.
        /// </summary>
        internal static float Tolerance(float relative, float diagonal, float maxClosedGap)
        {
            float tolerance = diagonal * relative;
            return maxClosedGap > 0 ? Mathf.Min(tolerance, maxClosedGap * .5f) : tolerance;
        }

        /// <summary>
        /// Why an opening wider than the largest closed gap is still closed: the hulls had
        /// reached Max Hulls, or the finer splits tried did not open it.
        /// </summary>
        internal static string ClosedCause(bool atHullLimit) =>
            atHullLimit ? "Max Hulls allows no finer split" : "finer splits did not open it";

        /// <summary>CoACD concavities tried alongside, step for step: each cuts finer than the last.</summary>
        static readonly float[] Concavities = { .03f, .02f, .01f };

        /// <summary>
        /// The settings to retry a decomposition with, each finer than the last for whichever
        /// engine runs it: a lower V-HACD volume error, a lower CoACD concavity.
        /// </summary>
        internal static IEnumerable<CollisionMeshBuilder.ConvexDecompSettings> Finer(CollisionMeshBuilder.ConvexDecompSettings settings)
        {
            for (int i = 0; i < VolumeErrors.Length; i++)
            {
                bool volume = VolumeErrors[i] < settings.minVolumePerHull;
                bool concave = Concavities[i] < CollisionCoacd.Concavity(settings.concavity);
                if (!volume && !concave) continue;
                if (volume) settings.minVolumePerHull = VolumeErrors[i];
                if (concave) settings.concavity = Concavities[i];
                yield return settings;
            }
        }

        /// <summary>The volume errors below <paramref name="current"/> to retry a decomposition with.</summary>
        internal static IEnumerable<float> FinerVolumeErrors(float current)
        {
            foreach (float error in VolumeErrors)
                if (error < current) yield return error;
        }

        /// <summary>
        /// The largest distance from a point on the hull's surface to the model's surface:
        /// how far the hull stands in space the model leaves empty. A hull lying on the
        /// model measures near zero whatever it encloses.
        /// </summary>
        internal static float OpenSpan(Vector3[] hullPositions, int[] hullIndices, TriangleBvh model)
        {
            float worst = 0;
            for (int t = 0; t + 2 < hullIndices.Length; t += 3)
            {
                var a = hullPositions[hullIndices[t]];
                var b = hullPositions[hullIndices[t + 1]];
                var c = hullPositions[hullIndices[t + 2]];
                for (int i = 0; i <= Steps; i++)
                    for (int j = 0; i + j <= Steps; j++)
                    {
                        float u = (float)i / Steps, v = (float)j / Steps;
                        var point = a + (b - a) * u + (c - a) * v;
                        worst = Mathf.Max(worst, model.FindNearest(point).distSq);
                    }
            }
            return Mathf.Sqrt(worst);
        }
    }
}
