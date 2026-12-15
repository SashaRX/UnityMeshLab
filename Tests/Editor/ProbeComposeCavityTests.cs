using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    // The last step tries a support alone by measuring again only the places whose tetrahedron's circumsphere holds it, and
    // takes it back by restoring them. That rests on Unity's tetrahedralization being Delaunay: a probe put in changes only the
    // tetrahedra whose circumsphere holds it, and taking it out gives the tetrahedra back.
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
                var probes = Enumerable.Range(0, 60).Select(_ => Next(20f)).ToArray();
                var site = new Vector3(2f, .8f, 2f) + Next(16f) * .9f;
                var before = Tetrahedra(probes);
                var after = Tetrahedra(probes.Concat(new[] { site }).ToArray());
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
                // Taken back out, the tetrahedralization is the one before.
                Assert.IsTrue(before.SetEquals(Tetrahedra(probes)), "the same probes give the same tetrahedra");
            }
            Assert.Greater(kept, 0);
            Assert.Greater(changed, 0);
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
            public bool Equals(Tetrahedron other) => _a == other._a && _b == other._b && _c == other._c && _d == other._d;
            public override bool Equals(object obj) => obj is Tetrahedron other && Equals(other);
            public override int GetHashCode() => _a.GetHashCode() ^ (_b.GetHashCode() * 3) ^ (_c.GetHashCode() * 7) ^ (_d.GetHashCode() * 13);
        }
    }
}
