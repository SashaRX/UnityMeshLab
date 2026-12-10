// TriangleBvhAcceleration.cs — the hook through which Editor/Burst measures many points against a TriangleBvh outside
// managed code. The Burst assembly (com.unity.burst in the project) sets it; without it the caller walks the tree in C#.
// Both give the same number, bit for bit: the kernel asks the same questions of the same nodes (TriangleBvh.AnyWithin,
// then TriangleBvh.FindNearest) and measures a point's distance to a triangle as the editor's Mono rounds it.

using System;
using System.Threading;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static class TriangleBvhAcceleration
    {
        /// <summary>
        /// The largest of <paramref name="largest"/> and the points' squared distances to the tree over [start, end), each
        /// capped by its piece's radius squared when <paramref name="radius"/> is given (<paramref name="pieceOf"/>: a point's
        /// piece). A point whose cap is no more than the largest so far, or with the surface nearer than it, is skipped:
        /// <see cref="WorstManaged"/> step for step.
        /// </summary>
        internal delegate float WorstFunc(TriangleBvh tree, Vector3[] points, int start, int end, float largest, float[] radius, int[] pieceOf);

        internal static WorstFunc worst { get; set; }
        internal static Func<bool> enabled { get; set; }
        // Tests and benchmarks: the managed walk, to compare with the kernel.
        internal static bool off { get; set; }

        // Calls of the kernel that ran compiled, and that ran as Burst's plain C# stand-in (compilation not done or failed):
        // the bench and the tests tell from them what they timed.
        static long compiledCalls, standInCalls;
        internal static long CompiledCalls => Interlocked.Read(ref compiledCalls);
        internal static long StandInCalls => Interlocked.Read(ref standInCalls);
        internal static void Ran(bool compiled)
        {
            if (compiled) Interlocked.Increment(ref compiledCalls);
            else Interlocked.Increment(ref standInCalls);
        }

        /// <summary>The kernel to use now, or the managed walk.</summary>
        internal static WorstFunc Worst => !off && worst != null && enabled != null && enabled() ? worst : WorstManaged;

        internal static float WorstManaged(TriangleBvh tree, Vector3[] points, int start, int end, float largest, float[] radius, int[] pieceOf)
        {
            // The triangle that last answered is tried first: points come in surface order, so the next one is mostly
            // within reach of it. The answers are the tree's own.
            int hint = -1;
            for (int i = start; i < end; i++)
            {
                float cap = float.PositiveInfinity;
                if (radius != null) { float r = radius[pieceOf[i]]; cap = r * r; }
                if (cap <= largest || largest > 0 && tree.AnyWithin(points[i], largest, ref hint)) continue;
                var nearest = tree.FindNearest(points[i]);
                if (nearest.triangleIndex >= 0) hint = nearest.triangleIndex;
                float distSq = nearest.distSq;
                largest = Mathf.Max(largest, radius != null ? Mathf.Min(distSq, cap) : distSq);
            }
            return largest;
        }
    }
}
