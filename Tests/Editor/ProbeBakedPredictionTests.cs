using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace SashaRX.UnityMeshLab.Tests
{
    public sealed class ProbeBakedPredictionTests
    {
        // A 5 × 5 × 5 lattice a metre apart, each probe moved a little so no five are on one sphere.
        private static Vector3[] Lattice()
        {
            var random = new System.Random(7);
            var positions = new List<Vector3>();
            for (int x = 0; x < 5; x++)
                for (int y = 0; y < 5; y++)
                    for (int z = 0; z < 5; z++)
                        positions.Add(new Vector3(x, y, z) + new Vector3((float)random.NextDouble(), (float)random.NextDouble(), (float)random.NextDouble()) * .1f);
            return positions.ToArray();
        }

        private static SphericalHarmonicsL2 Lit(float value)
        {
            var sh = new SphericalHarmonicsL2();
            for (int channel = 0; channel < 3; channel++)
                sh[channel, 0] = value;
            return sh;
        }

        private static bool Interior(Vector3 position) => position.x > .5f && position.x < 3.5f && position.y > .5f && position.y < 3.5f && position.z > .5f && position.z < 3.5f;

        private static ProbeBakedPrediction.Measurement Measure(Vector3[] positions, SphericalHarmonicsL2[] baked, Vector4[] occlusion = null, ISet<int> dark = null)
        {
            var measurement = ProbeBakedPrediction.Measure(positions, baked, occlusion, dark, Lightmapping.Tetrahedralize);
            ProbeBakedPrediction.Judge(measurement, dark);
            return measurement;
        }

        [Test]
        public void LightThatChangesEvenlyIsPredictedAndTheProbesAreRedundant()
        {
            var positions = Lattice();
            var measurement = Measure(positions, positions.Select(position => Lit(.5f + .2f * position.x + .1f * position.y)).ToArray());

            var interior = measurement.probes.Where(probe => Interior(probe.position)).ToList();
            Assert.That(interior, Is.Not.Empty);
            Assert.That(interior.Select(probe => probe.error), Has.All.LessThan(1e-3f));
            Assert.That(interior.Select(probe => probe.verdict), Has.All.EqualTo(ProbeBakedPrediction.Verdict.Redundant));
        }

        [Test]
        public void AProbeOnTheHullIsNeverRedundant()
        {
            var positions = Lattice();
            var measurement = Measure(positions, positions.Select(_ => Lit(1f)).ToArray());

            var corner = measurement.probes.OrderBy(probe => probe.position.sqrMagnitude).First();
            Assert.That(corner.verdict, Is.EqualTo(ProbeBakedPrediction.Verdict.Edge));
            Assert.That(float.IsPositiveInfinity(corner.error));
        }

        [Test]
        public void ASharpChangeOfLightIsAGapWhereAProbeIsMissing()
        {
            var positions = Lattice();
            var measurement = Measure(positions, positions.Select(position => Lit(position.x < 2f ? .05f : 1f)).ToArray());

            Assert.That(measurement.probes.Where(probe => Interior(probe.position)).Any(probe => probe.verdict == ProbeBakedPrediction.Verdict.Undersampled));
            var gaps = ProbeBakedPrediction.Gaps(measurement, .7f, null);
            Assert.That(gaps, Is.Not.Empty);
            Assert.That(gaps.Select(gap => gap.sun), Has.All.False);
            foreach (var gap in gaps)
            {
                float a = measurement.probes[gap.from].position.x, b = measurement.probes[gap.to].position.x;
                Assert.That(Mathf.Min(a, b) < 2f && Mathf.Max(a, b) >= 2f, $"the gap {gap.from}-{gap.to} does not cross the change");
            }
        }

        [Test]
        public void NoGapThroughAWall()
        {
            var positions = Lattice();
            var measurement = Measure(positions, positions.Select(position => Lit(position.x < 2f ? .05f : 1f)).ToArray());

            Assert.That(ProbeBakedPrediction.Gaps(measurement, .7f, (from, to) => true), Is.Empty);
        }

        [Test]
        public void NoGapWhereNobodyCanBe()
        {
            var positions = Lattice();
            var measurement = Measure(positions, positions.Select(position => Lit(position.x < 2f ? .05f : 1f)).ToArray());

            var everywhere = ProbeBakedPrediction.Gaps(measurement, .7f, null, reached: _ => true);
            var low = ProbeBakedPrediction.Gaps(measurement, .7f, null, reached: at => at.y < 2f);

            Assert.That(everywhere.Count, Is.EqualTo(ProbeBakedPrediction.Gaps(measurement, .7f, null).Count));
            Assert.That(ProbeBakedPrediction.Gaps(measurement, .7f, null, reached: _ => false), Is.Empty);
            Assert.That(low, Is.Not.Empty);
            Assert.That(low.Count, Is.LessThan(everywhere.Count));
            Assert.That(low.Select(gap => gap.at.y), Has.All.LessThan(2f));
        }

        [Test]
        public void GapsAtOnePlaceAreOneAndTheMostSmearedComesFirst()
        {
            var positions = Lattice();
            var measurement = Measure(positions, positions.Select(position => Lit(position.x < 2f ? .05f : 1f)).ToArray());

            var all = ProbeBakedPrediction.Gaps(measurement, .7f, null);
            var merged = ProbeBakedPrediction.Gaps(measurement, 1.2f, null);

            Assert.That(all.Select(gap => gap.smear), Is.Ordered.Descending);
            Assert.That(merged, Is.Not.Empty);
            Assert.That(merged.Count, Is.LessThan(all.Count));
            for (int a = 0; a < merged.Count; a++)
                for (int b = a + 1; b < merged.Count; b++)
                    Assert.That((merged[a].at - merged[b].at).magnitude, Is.GreaterThanOrEqualTo(.6f));
        }

        [Test]
        public void TheSunsShadowInTheProbeOcclusionIsMeasured()
        {
            var positions = Lattice();
            var occlusion = positions.Select(position => position.y < 2f ? Vector4.zero : new Vector4(1f, 0f, 0f, 0f)).ToArray();
            var measurement = ProbeBakedPrediction.Measure(positions, positions.Select(_ => Lit(1f)).ToArray(), occlusion, null, Lightmapping.Tetrahedralize);
            ProbeBakedPrediction.Judge(measurement, null, undersampledOcclusion: .3f);

            Assert.That(measurement.hasOcclusion);
            Assert.That(measurement.probes.Any(probe => probe.verdict == ProbeBakedPrediction.Verdict.Undersampled));
            var gaps = ProbeBakedPrediction.Gaps(measurement, .7f, null, undersampledOcclusion: .3f);
            Assert.That(gaps, Is.Not.Empty);
            Assert.That(gaps.Select(gap => gap.sun), Has.All.True);
        }

        [Test]
        public void ADarkProbeIsNotALightChangeAndItsNeighboursAreNotMissingAProbe()
        {
            var positions = Lattice();
            var baked = positions.Select(_ => Lit(1f)).ToArray();
            int inside = System.Array.FindIndex(positions, position => Vector3.Distance(position, new Vector3(2f, 2f, 2f)) < .3f);
            baked[inside] = Lit(0f);
            var dark = new HashSet<int> { inside };

            var measurement = Measure(positions, baked, dark: dark);

            Assert.That(measurement.probes[inside].verdict, Is.EqualTo(ProbeBakedPrediction.Verdict.Dark));
            Assert.That(measurement.probes.Where(probe => probe.index != inside).Select(probe => probe.verdict), Has.None.EqualTo(ProbeBakedPrediction.Verdict.Undersampled));
        }

        // A colour of probes is taken out at once: each probe's prediction must be the one over the whole set without it alone.
        [Test]
        public void TakingOutAColourAtOncePredictsEachProbeAsTakingItOutAlone()
        {
            var positions = Lattice();
            float Field(Vector3 p) => Mathf.Sin(p.x * 1.3f) + p.y * p.z * .3f;
            var neighbours = BakedProbeCheck.Neighbours(positions, Lightmapping.Tetrahedralize);
            var colours = ProbeBakedPrediction.Colours(neighbours);
            foreach (var colour in colours)
                foreach (int a in colour)
                    Assert.That(neighbours[a].Intersect(colour), Is.Empty, "two neighbours in one colour");
            Assert.That(colours.Sum(colour => colour.Count), Is.EqualTo(positions.Length));

            int checkedProbes = 0;
            foreach (var colour in colours)
            {
                foreach (var (i, vertices, weights) in ProbeBakedPrediction.Locate(positions, colour, neighbours, Lightmapping.Tetrahedralize))
                {
                    if (!Interior(positions[i]))
                        continue;
                    float batch = Enumerable.Range(0, 4).Sum(k => weights[k] * Field(positions[vertices[k]]));
                    var others = Enumerable.Range(0, positions.Length).Where(j => j != i).ToList();
                    Assert.That(ProbeBakedPrediction.Predict(positions, others, positions[i], Lightmapping.Tetrahedralize, out var allVertices, out var allWeights));
                    float alone = Enumerable.Range(0, 4).Sum(k => allWeights[k] * Field(positions[allVertices[k]]));
                    Assert.That(batch, Is.EqualTo(alone).Within(1e-3f), $"probe {i}");
                    checkedProbes++;
                }
            }
            Assert.That(checkedProbes, Is.EqualTo(27));
        }

        [Test]
        public void TheWholeSetIsTetrahedralizedOncePerColourNotOncePerProbe()
        {
            var positions = Lattice();
            int calls = 0;
            void Counted(Vector3[] points, out int[] indices, out Vector3[] output)
            {
                calls++;
                Assert.That(points.Length, Is.GreaterThan(positions.Length / 2), "a small set tetrahedralized");
                Lightmapping.Tetrahedralize(points, out indices, out output);
            }

            ProbeBakedPrediction.Measure(positions, positions.Select(_ => Lit(1f)).ToArray(), null, null, Counted);

            var colours = ProbeBakedPrediction.Colours(BakedProbeCheck.Neighbours(positions, Lightmapping.Tetrahedralize));
            Assert.That(calls, Is.EqualTo(colours.Count + 1));
            Assert.That(colours.Count, Is.LessThan(positions.Length / 3));
        }

        [Test]
        public void TheRedundantProbesTakenOutAtOnceShareNoTetrahedronAndSpareTheKept()
        {
            var positions = Lattice();
            var measurement = Measure(positions, positions.Select(position => Lit(.5f + .2f * position.x)).ToArray());
            var redundant = measurement.probes.Where(probe => probe.verdict == ProbeBakedPrediction.Verdict.Redundant).Select(probe => probe.index).ToList();
            Assert.That(redundant.Count, Is.GreaterThan(3));
            int kept = redundant[0];

            var takeOut = ProbeBakedPrediction.TakeOut(measurement, index => index == kept);

            Assert.That(takeOut, Is.Not.Empty);
            Assert.That(takeOut, Has.No.Member(kept));
            Assert.That(takeOut, Is.SubsetOf(redundant));
            foreach (int probe in takeOut)
                Assert.That(measurement.neighbours[probe].Intersect(takeOut), Is.Empty, $"probe {probe} shares a tetrahedron with another taken out");
            // Every redundant probe left out is next to one taken out, or kept: as many go at once as can.
            foreach (int probe in redundant.Except(takeOut).Where(probe => probe != kept))
                Assert.That(measurement.neighbours[probe].Intersect(takeOut), Is.Not.Empty);
        }

        // One room, then another: the second leaves the first's probes and their neighbours, so the two together still share no
        // tetrahedron, and a room with nothing left gives nothing.
        [Test]
        public void TakingOutRoomByRoomKeepsTheProbesTakenOutApart()
        {
            var positions = Lattice();
            var measurement = Measure(positions, positions.Select(position => Lit(.5f + .2f * position.x)).ToArray());

            var west = ProbeBakedPrediction.TakeOut(measurement, index => positions[index].x >= 2f);
            var east = ProbeBakedPrediction.TakeOut(measurement, index => positions[index].x < 2f, west);
            var again = ProbeBakedPrediction.TakeOut(measurement, index => positions[index].x >= 2f, west.Concat(east));

            Assert.That(west, Is.Not.Empty);
            Assert.That(east, Is.Not.Empty);
            Assert.That(again, Is.Empty);
            var all = west.Concat(east).ToList();
            Assert.That(all, Is.Unique);
            foreach (int probe in all)
                Assert.That(measurement.neighbours[probe].Intersect(all), Is.Empty, $"probe {probe} shares a tetrahedron with another taken out");
        }
    }
}
