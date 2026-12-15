using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    // Delaunay insertion locality on non-degenerate sets, and taking an inserted probe back out. Co-spherical ties need a
    // separate check against the actual new topology: ProbeRoomMeasurementTests compares the reused measures with full ones.
    public class ProbeComposeCavityTests
    {
        [Test]
        public void AProbePutInChangesOnlyTheTetrahedraWhoseCircumsphereHoldsIt()
        {
            var random = new System.Random(7);
            Vector3 Next(float size) => new Vector3((float)random.NextDouble() * size, (float)random.NextDouble() * size * .4f, (float)random.NextDouble() * size);
            int kept = 0, changed = 0;
            for (int trial = 0; trial < 20; trial++)
            {
                var probes = Enumerable.Range(0, 60).Select(_ => Next(20f)).ToList();
                var site = new Vector3(2f, .8f, 2f) + Next(16f) * .9f;
                var original = probes.ToArray();
                var before = Tetrahedra(original);
                probes.Add(site);
                var after = Tetrahedra(probes.ToArray());
                foreach (var tetrahedron in before)
                {
                    var corners = tetrahedron.ToArray();
                    if (ProbeOutdoorOptimizer.InCircumsphere(corners, site))
                    {
                        // Well inside the sphere (not on it, where either way is Delaunay), the tetrahedron is gone.
                        if (StrictlyInside(corners, site))
                        {
                            changed++;
                            Assert.IsFalse(after.Contains(tetrahedron), $"trial {trial}: a tetrahedron whose circumsphere holds {site} is gone");
                        }
                        continue;
                    }
                    kept++;
                    Assert.IsTrue(after.Contains(tetrahedron), $"trial {trial}: a tetrahedron whose circumsphere does not hold {site} survives");
                }
                // Mutate the set that was just measured: the added probe really goes before the rollback is checked.
                Assert.IsTrue(probes.Remove(site), "the inserted probe is present to take back");
                CollectionAssert.AreEqual(original, probes, "taking it back restores the exact input and its order");
                Assert.IsTrue(before.SetEquals(Tetrahedra(probes.ToArray())), "taking the probe back restores the tetrahedra");
            }
            Assert.Greater(kept, 0);
            Assert.Greater(changed, 0);
        }

        [Test]
        public void TetrahedronEqualityAndHashUseTheSameExactCoordinates()
        {
            var a = Vector3.zero;
            var near = new Vector3(1e-6f, 0f, 0f);
            Assert.IsTrue(a == near, "this deliberately exercises Unity's approximate operator");
            var tetrahedron = new Tetrahedron(a, Vector3.right, Vector3.up, Vector3.forward);
            var permutation = new Tetrahedron(Vector3.forward, Vector3.up, Vector3.right, new Vector3(-0f, 0f, 0f));
            var different = new Tetrahedron(near, Vector3.right, Vector3.up, Vector3.forward);

            Assert.IsTrue(tetrahedron.Equals(permutation));
            Assert.AreEqual(tetrahedron.GetHashCode(), permutation.GetHashCode());
            Assert.IsFalse(tetrahedron.Equals(different), "close coordinates are distinct hash keys");
            var set = new HashSet<Tetrahedron> { tetrahedron };
            Assert.IsTrue(set.Contains(permutation));
            Assert.IsFalse(set.Contains(different));
            Assert.IsTrue(set.Add(different));
            Assert.AreEqual(2, set.Count);
            Assert.IsTrue(set.Remove(permutation));
            Assert.IsTrue(set.Contains(different));
        }

        private static bool StrictlyInside(Vector3[] t, Vector3 p)
        {
            Vector3 a = t[1] - t[0], b = t[2] - t[0], c = t[3] - t[0];
            float det = 2f * Vector3.Dot(a, Vector3.Cross(b, c));
            if (Mathf.Abs(det) < 1e-6f)
                return false;
            var center = (a.sqrMagnitude * Vector3.Cross(b, c) + b.sqrMagnitude * Vector3.Cross(c, a) + c.sqrMagnitude * Vector3.Cross(a, b)) / det;
            return (p - t[0] - center).sqrMagnitude < center.sqrMagnitude * .99f;
        }

        private static HashSet<Tetrahedron> Tetrahedra(Vector3[] probes)
        {
            UnityEditor.Lightmapping.Tetrahedralize(probes, out int[] indices, out Vector3[] positions);
            var set = new HashSet<Tetrahedron>();
            for (int t = 0; t + 3 < indices.Length; t += 4)
                set.Add(new Tetrahedron(positions[indices[t]], positions[indices[t + 1]], positions[indices[t + 2]], positions[indices[t + 3]]));
            return set;
        }

        private readonly struct Tetrahedron : System.IEquatable<Tetrahedron>
        {
            private readonly Vector3 _a, _b, _c, _d;

            public Tetrahedron(Vector3 a, Vector3 b, Vector3 c, Vector3 d)
            {
                var sorted = new[] { a, b, c, d }.OrderBy(p => p.x).ThenBy(p => p.y).ThenBy(p => p.z).ToArray();
                _a = sorted[0]; _b = sorted[1]; _c = sorted[2]; _d = sorted[3];
            }

            public Vector3[] ToArray() => new[] { _a, _b, _c, _d };
            public bool Equals(Tetrahedron other) => _a.Equals(other._a) && _b.Equals(other._b) && _c.Equals(other._c) && _d.Equals(other._d);
            public override bool Equals(object obj) => obj is Tetrahedron other && Equals(other);
            public override int GetHashCode() => _a.GetHashCode() ^ (_b.GetHashCode() * 3) ^ (_c.GetHashCode() * 7) ^ (_d.GetHashCode() * 13);
        }
    }
}
