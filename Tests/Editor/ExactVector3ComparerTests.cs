using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public class ExactVector3ComparerTests
    {
        static readonly ExactVector3Comparer Comparer = ExactVector3Comparer.Instance;

        [Test]
        public void EqualityIsVector3Equals()
        {
            var cases = new[]
            {
                (new Vector3(1, 2, 3), new Vector3(1, 2, 3)),
                (new Vector3(1, 2, 3), new Vector3(1, 2, 3.0001f)),
                (new Vector3(-0f, 0f, -0f), Vector3.zero),
                (new Vector3(float.NaN, 0, 0), new Vector3(float.NaN, 0, 0)),
                (new Vector3(float.PositiveInfinity, 1, 1), new Vector3(float.PositiveInfinity, 1, 1)),
            };
            foreach (var (a, b) in cases)
            {
                Assert.AreEqual(a.Equals(b), Comparer.Equals(a, b), $"{a} vs {b}");
                if (a.Equals(b)) Assert.AreEqual(Comparer.GetHashCode(a), Comparer.GetHashCode(b), $"hash of {a} vs {b}");
            }
        }

        [Test]
        public void LatticeKeysSpreadAndKeepInsertionOrder()
        {
            var points = new List<Vector3>();
            for (int x = 0; x < 40; x++)
                for (int y = 0; y < 5; y++)
                    for (int z = 0; z < 40; z++)
                        points.Add(new Vector3(x * .5f + 3f, y * .5f, z * .5f - 20f));

            int distinct = points.Select(Comparer.GetHashCode).Distinct().Count();
            Assert.Greater(distinct, points.Count * 9 / 10, "lattice positions should rarely share a hash");

            var plain = new Dictionary<Vector3, int>();
            var keyed = new Dictionary<Vector3, int>(Comparer);
            for (int i = 0; i < points.Count; i++) { plain[points[i]] = i; keyed[points[i]] = i; }
            for (int i = 0; i < points.Count; i += 7) { plain.Remove(points[i]); keyed.Remove(points[i]); }
            for (int i = 0; i < points.Count; i += 11) { plain[points[i] + Vector3.up * 100] = -i; keyed[points[i] + Vector3.up * 100] = -i; }
            CollectionAssert.AreEqual(plain.ToList(), keyed.ToList(), "the order of entries does not depend on the hash");
        }
    }
}
