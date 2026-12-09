using System.Collections.Generic;
using NUnit.Framework;

namespace SashaRX.UnityMeshLab.Tests
{
    public class IntervalSweepTests
    {
        // Every pair the all-pairs loop would find with the full test is among the pairs the sweep gives, each once, a < b.
        [Test]
        public void GivesEveryPairThatCanOverlapOnce([Values(0f, .002f)] float pad)
        {
            var random = new System.Random(7);
            int n = 400;
            var min = new float[n];
            var max = new float[n];
            for (int i = 0; i < n; i++)
            {
                min[i] = (float)random.NextDouble();
                max[i] = min[i] + (float)random.NextDouble() * .05f;
                if (i % 37 == 0) { min[i] = float.PositiveInfinity; max[i] = float.NegativeInfinity; }
                if (i % 53 == 0) min[i] = max[i] = .5f;
                if (i % 97 == 0) max[i] = float.NaN;
            }
            var given = new HashSet<(int, int)>();
            IntervalSweep.Pairs(n, i => min[i], i => max[i], pad, (a, b) =>
            {
                Assert.Less(a, b);
                Assert.IsTrue(given.Add((a, b)), $"pair {a}, {b} given twice");
            });
            for (int a = 0; a < n; a++)
                for (int b = a + 1; b < n; b++)
                    if (min[a] < max[b] + pad && max[a] > min[b] - pad)
                        Assert.IsTrue(given.Contains((a, b)), $"pair {a}, {b} left out");
        }

        [Test]
        public void FarApartIntervalsAreNotPaired()
        {
            var min = new[] { 0f, 10f, 20f };
            var max = new[] { 1f, 11f, 21f };
            int pairs = 0;
            IntervalSweep.Pairs(3, i => min[i], i => max[i], 0f, (a, b) => pairs++);
            Assert.AreEqual(0, pairs);
        }
    }
}
