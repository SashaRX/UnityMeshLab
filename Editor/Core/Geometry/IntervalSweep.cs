using System;

namespace SashaRX.UnityMeshLab
{
    /// <summary>
    /// The pairs of boxes that can overlap, found by sorting them along one axis and sweeping:
    /// a box is paired only with the boxes that start before it ends, instead of with every other
    /// box. Comparing every pair of a mesh's UV shells grew with the square of their number (a
    /// leafy model of 20,000 shells: 200 million tests, and a weld that kept a 20,000 × 20,000
    /// table of flags, 400 MB); the sweep looks at the pairs that meet along the axis and no more.
    /// The caller still tests each pair it is given in full, so what it finds is what the
    /// all-pairs loop found; only the order the pairs come in differs.
    /// </summary>
    internal static class IntervalSweep
    {
        /// <summary>
        /// Calls <paramref name="pair"/> once with <c>(a, b)</c>, <c>a &lt; b</c>, for every two of
        /// <paramref name="count"/> intervals where the later-starting one starts no further than
        /// <paramref name="pad"/> past the end of the other (<c>min[b] ≤ max[a] + pad</c>): every pair
        /// whose intervals, widened by <paramref name="pad"/> on one side, touch or overlap. A pair
        /// left out cannot overlap along this axis. An interval with a NaN end is paired with every
        /// one after it in the order.
        /// </summary>
        internal static void Pairs(int count, Func<int, float> min, Func<int, float> max, float pad, Action<int, int> pair)
        {
            if (count < 2) return;
            var starts = new float[count];
            var order = new int[count];
            for (int i = 0; i < count; i++) { starts[i] = min(i); order[i] = i; }
            Array.Sort(starts, order);
            for (int i = 0; i < count; i++)
            {
                int a = order[i];
                float reach = max(a) + pad;
                for (int j = i + 1; j < count; j++)
                {
                    if (starts[j] > reach) break;
                    int b = order[j];
                    if (a < b) pair(a, b); else pair(b, a);
                }
            }
        }
    }
}
