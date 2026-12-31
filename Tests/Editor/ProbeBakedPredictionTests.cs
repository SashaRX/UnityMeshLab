using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace SashaRX.MeshLab.Tests
{
    public sealed class ProbeBakedPredictionTests
    {
        private readonly List<GameObject> lights = new List<GameObject>();

        [TearDown]
        public void DestroyLights()
        {
            foreach (var light in lights)
                Object.DestroyImmediate(light);
            lights.Clear();
        }

        // Controlled bake metadata, not a bake or an edit to a saved scene. The index is deliberately not the RGBA channel.
        private Light BakedLight(LightType type, int channel)
        {
            var owner = new GameObject("Probe prediction test light") { hideFlags = HideFlags.HideAndDontSave };
            lights.Add(owner);
            var light = owner.AddComponent<Light>();
            light.type = type;
            light.lightmapBakeType = LightmapBakeType.Mixed;
            light.bakingOutput = new LightBakingOutput
            {
                isBaked = true, lightmapBakeType = LightmapBakeType.Mixed, mixedLightingMode = MixedLightingMode.Shadowmask,
                occlusionMaskChannel = channel, probeOcclusionLightIndex = 17,
            };
            return light;
        }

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

        private static ProbeBakedPrediction.Measurement Measure(Vector3[] positions, SphericalHarmonicsL2[] baked, Vector4[] occlusion = null,
            ISet<int> dark = null, int sunOcclusionChannel = -1)
        {
            var measurement = ProbeBakedPrediction.Measure(positions, baked, occlusion, dark, Lightmapping.Tetrahedralize,
                sunOcclusionChannel: sunOcclusionChannel);
            ProbeBakedPrediction.Judge(measurement, dark);
            return measurement;
        }

        private static ProbeBakedPrediction.Measurement ShadowMeasurement(Vector4 change, int sunOcclusionChannel = -1)
        {
            var positions = Lattice();
            var occlusion = positions.Select(position => position.y < 2f ? Vector4.zero : change).ToArray();
            var measurement = ProbeBakedPrediction.Measure(positions, positions.Select(_ => Lit(1f)).ToArray(), occlusion, null,
                Lightmapping.Tetrahedralize, sunOcclusionChannel: sunOcclusionChannel);
            ProbeBakedPrediction.Judge(measurement, null, undersampledOcclusion: .3f);
            return measurement;
        }

        private static List<ProbeBakedPrediction.Gap> ShadowGaps(ProbeBakedPrediction.Measurement measurement)
        {
            Assert.That(measurement.hasOcclusion);
            Assert.That(measurement.probes.Any(probe => probe.verdict == ProbeBakedPrediction.Verdict.Undersampled));
            var gaps = ProbeBakedPrediction.Gaps(measurement, .7f, null, undersampledOcclusion: .3f);
            Assert.That(gaps, Is.Not.Empty);
            return gaps;
        }

        private static void AssertSource(IEnumerable<ProbeBakedPrediction.Gap> gaps, bool shadowmask, bool sun, string source)
        {
            foreach (var gap in gaps)
            {
                Assert.That(gap.shadowmask, Is.EqualTo(shadowmask));
                Assert.That(gap.sun, Is.EqualTo(sun));
                Assert.That(gap.Source, Is.EqualTo(source));
                Assert.That(gap.AdditionReason, Does.StartWith($"Added at a gap after a bake: {source} smeared over "));
            }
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

        private static SphericalHarmonicsL2 Tinted(float red, float green, float blue)
        {
            var sh = new SphericalHarmonicsL2();
            sh[0, 0] = red;
            sh[1, 0] = green;
            sh[2, 0] = blue;
            return sh;
        }

        // Two lights of one brightness (.2126 r + .7152 g + .0722 b) and unlike colours: white, and a warm lamp's.
        private static SphericalHarmonicsL2 Warm() => Tinted(1.9f, .76f, .72f);

        [Test]
        public void AProbeThatHoldsAnotherLightsColourIsNotRedundantThoughItsBrightnessIsPredicted()
        {
            var positions = Lattice();
            int lamp = Enumerable.Range(0, positions.Length).First(index => (positions[index] - new Vector3(2f, 2f, 2f)).magnitude < .2f);
            var measurement = Measure(positions, positions.Select((position, index) => index == lamp ? Warm() : Lit(1f)).ToArray());

            var probe = measurement.probes[lamp];
            Assert.That(probe.error, Is.LessThan(ProbeBakedPrediction.RedundantError), "the same brightness as the probes around it");
            Assert.That(probe.colourError, Is.GreaterThan(ProbeBakedPrediction.RedundantColour));
            Assert.That(probe.verdict, Is.Not.EqualTo(ProbeBakedPrediction.Verdict.Redundant));
            Assert.That(ProbeBakedPrediction.TakeOut(measurement), Has.No.Member(lamp));
            Assert.That(probe.Value, Is.GreaterThan(measurement.probes.Where(other => Interior(other.position) && other.index != lamp
                && !measurement.neighbours[lamp].Contains(other.index)).Max(other => other.Value)), "it holds more than a probe in even white light");
        }

        [Test]
        public void TheProbesByValueLeaveOutTheHullAndTheDarkAndPutTheOneThatHoldsMostLastOrFirst()
        {
            var positions = Lattice();
            int lamp = Enumerable.Range(0, positions.Length).First(index => (positions[index] - new Vector3(2f, 2f, 2f)).magnitude < .2f);
            var measurement = Measure(positions, positions.Select((position, index) => index == lamp ? Warm() : Lit(1f)).ToArray());

            var least = ProbeBakedPrediction.ByValue(measurement);
            var most = ProbeBakedPrediction.ByValue(measurement, mostFirst: true);

            Assert.That(least, Is.Not.Empty);
            Assert.That(least.Select(probe => probe.error), Has.None.EqualTo(float.PositiveInfinity), "a probe on the hull has no value to order by");
            Assert.That(least.Select(probe => probe.Value), Is.Ordered);
            Assert.That(most.Select(probe => probe.Value), Is.Ordered.Descending);
            Assert.That(most[0].Value, Is.EqualTo(least[least.Count - 1].Value));
            Assert.That(most.Take(1 + measurement.neighbours[lamp].Count).Select(probe => probe.index), Has.Member(lamp), "the lamp's probe is among the ones that hold most");
            Assert.That(ProbeBakedPrediction.ByValue(measurement, of: probe => probe.index == lamp).Select(probe => probe.index), Is.EqualTo(new[] { lamp }));
            Assert.That(ProbeBakedPrediction.ValuePercentile(measurement, 1f), Is.EqualTo(most[0].Value));
            Assert.That(ProbeBakedPrediction.ValuePercentile(measurement, 0f), Is.EqualTo(least[0].Value));

            var unlit = Measure(positions, positions.Select((position, index) => Lit(index == lamp ? 0f : 1f)).ToArray(), dark: new HashSet<int> { lamp });
            Assert.That(unlit.probes[lamp].verdict, Is.EqualTo(ProbeBakedPrediction.Verdict.Dark));
            Assert.That(ProbeBakedPrediction.ByValue(unlit), Is.Not.Empty);
            Assert.That(ProbeBakedPrediction.ByValue(unlit).Select(probe => probe.index), Has.No.Member(lamp), "a dark probe holds nothing to order by");
        }

        [Test]
        public void ADarkPlaceHasNoColourToTell()
        {
            Assert.AreEqual(0f, ProbeBakedPrediction.ColourDifference(new Vector3(.004f, 0f, 0f), new Vector3(0f, 0f, .004f)));
            Assert.AreEqual(0f, ProbeBakedPrediction.ColourDifference(new Vector3(.03f, 0f, 0f), new Vector3(0f, .03f, 0f)),
                "dark by its luminance, though the channels sum to more than the floor");
            Assert.That(ProbeBakedPrediction.ColourDifference(new Vector3(1f, 1f, 1f), new Vector3(3f, 3f, 3f)), Is.EqualTo(0f).Within(1e-6f), "brighter, the same colour");
            Assert.That(ProbeBakedPrediction.ColourDifference(new Vector3(1f, 1f, 1f), new Vector3(1.9f, .76f, .72f)), Is.GreaterThan(ProbeBakedPrediction.ColourLimit));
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
            AssertSource(gaps, false, false, "light");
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

        // A dragged threshold judges every edge again: the walls and the floor are asked only about a gap that would be kept, and
        // what is kept is what asking them of every edge first, then comparing each gap with all kept before it, gives.
        [Test]
        public void TheWallsAreAskedOnlyAboutTheGapsThatWouldBeKept()
        {
            var positions = Lattice();
            var measurement = Measure(positions, positions.Select(position => Lit(position.x < 2f ? .05f : 1f)).ToArray());
            bool Blocked(Vector3 from, Vector3 to) => (from.z + to.z) * .5f > 3f;
            bool Reached(Vector3 at) => at.y < 3f;
            // Half a gap's least length is the distance gaps are merged at: 1 cm merges none of these.
            var edges = ProbeBakedPrediction.Gaps(measurement, .02f, null).Where(gap => gap.length >= 1.2f).ToList();
            var expected = new List<ProbeBakedPrediction.Gap>();
            foreach (var gap in edges.Where(gap => Reached(gap.at) && !Blocked(positions[gap.from], positions[gap.to])))
                if (expected.All(other => (other.at - gap.at).sqrMagnitude >= .6f * .6f))
                    expected.Add(gap);
            int asked = 0;

            var gaps = ProbeBakedPrediction.Gaps(measurement, 1.2f, (from, to) =>
            {
                asked++;
                return Blocked(from, to);
            }, reached: Reached);

            Assert.That(expected, Is.Not.Empty);
            CollectionAssert.AreEqual(expected.Select(gap => (gap.from, gap.to)), gaps.Select(gap => (gap.from, gap.to)));
            Assert.That(asked, Is.LessThan(edges.Count(gap => Reached(gap.at))), "an edge beside a kept gap needs no ray");
        }

        [Test]
        public void AnUnidentifiedShadowmaskChangeIsNotAttributedToTheSun()
        {
            var measurement = ShadowMeasurement(new Vector4(1f, 0f, 0f, 0f));

            AssertSource(ShadowGaps(measurement), true, false, "Shadowmask");
        }

        [TestCase(0)]
        [TestCase(1)]
        [TestCase(2)]
        [TestCase(3)]
        public void AMixedPointLightCannotBeMistakenForTheSun(int channel)
        {
            var point = BakedLight(LightType.Point, channel);
            int identified = BakedProbeCheck.SunOcclusionChannel(point, new[] { point });
            Assert.That(identified, Is.EqualTo(-1));
            var change = Vector4.zero;
            change[channel] = 1f;

            AssertSource(ShadowGaps(ShadowMeasurement(change, identified)), true, false, "Shadowmask");
        }

        [TestCase(0)]
        [TestCase(1)]
        [TestCase(2)]
        [TestCase(3)]
        public void ADirectionalSunUsesItsBakedShadowmaskChannel(int channel)
        {
            var sun = BakedLight(LightType.Directional, channel);
            int identified = BakedProbeCheck.SunOcclusionChannel(sun, new[] { sun });
            Assert.That(identified, Is.EqualTo(channel), "the probe-occlusion light index is not the RGBA channel");
            var change = Vector4.zero;
            change[channel] = 1f;

            AssertSource(ShadowGaps(ShadowMeasurement(change, identified)), true, true, "sun's shadow");
        }

        [TestCase(LightmapBakeType.Mixed, MixedLightingMode.Shadowmask, false, 1)]
        [TestCase(LightmapBakeType.Realtime, MixedLightingMode.Shadowmask, true, 1)]
        [TestCase(LightmapBakeType.Baked, MixedLightingMode.Shadowmask, true, 1)]
        [TestCase(LightmapBakeType.Mixed, MixedLightingMode.IndirectOnly, true, 1)]
        [TestCase(LightmapBakeType.Mixed, MixedLightingMode.Subtractive, true, 1)]
        [TestCase(LightmapBakeType.Mixed, MixedLightingMode.Shadowmask, true, -1)]
        public void SunAttributionRequiresUsableBakedShadowmaskMetadata(LightmapBakeType bakeType, MixedLightingMode mode, bool isBaked, int channel)
        {
            var sun = BakedLight(LightType.Directional, channel);
            var output = sun.bakingOutput;
            output.lightmapBakeType = bakeType;
            output.mixedLightingMode = mode;
            output.isBaked = isBaked;
            sun.bakingOutput = output;

            Assert.That(BakedProbeCheck.SunOcclusionChannel(sun, new[] { sun }), Is.EqualTo(-1));
        }

        [Test]
        public void SunAttributionReadsTheBakeInsteadOfTheCurrentAuthoringMode()
        {
            var sun = BakedLight(LightType.Directional, 2);
            var output = sun.bakingOutput;
            sun.lightmapBakeType = LightmapBakeType.Realtime;
            sun.bakingOutput = output;

            Assert.That(BakedProbeCheck.SunOcclusionChannel(sun, new[] { sun }), Is.EqualTo(2));
        }

        [Test]
        public void SunAttributionRequiresAnExplicitSunAndItsLightInventory()
        {
            var sun = BakedLight(LightType.Directional, 1);
            var point = BakedLight(LightType.Point, 2);

            Assert.That(BakedProbeCheck.SunOcclusionChannel(null, new[] { sun, point }), Is.EqualTo(-1));
            Assert.That(BakedProbeCheck.SunOcclusionChannel(sun, null), Is.EqualTo(-1));
            Assert.That(BakedProbeCheck.SunOcclusionChannel(sun, new Light[0]), Is.EqualTo(-1));
            Assert.That(BakedProbeCheck.SunOcclusionChannel(sun, new[] { point }), Is.EqualTo(-1));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void AnInactiveSunIsNotAttributed(bool deactivateObject)
        {
            var sun = BakedLight(LightType.Directional, 1);
            if (deactivateObject)
                sun.gameObject.SetActive(false);
            else
                sun.enabled = false;

            Assert.That(BakedProbeCheck.SunOcclusionChannel(sun, new[] { sun }), Is.EqualTo(-1));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ASharedSunChannelRemainsGenericShadowmaskEvenWhenTheOtherLightIsNowInactive(bool deactivatePoint)
        {
            var sun = BakedLight(LightType.Directional, 1);
            var point = BakedLight(LightType.Point, 1);
            point.gameObject.SetActive(!deactivatePoint);
            int identified = BakedProbeCheck.SunOcclusionChannel(sun, new[] { sun, point });

            Assert.That(identified, Is.EqualTo(-1));
            AssertSource(ShadowGaps(ShadowMeasurement(new Vector4(0f, 1f, 0f, 0f), identified)), true, false, "Shadowmask");
        }

        [TestCase(0f, false)]
        [TestCase(.2f, false)]
        [TestCase(.3f, true)]
        [TestCase(.6f, true)]
        public void MultipleChannelsAttributeOnlyTheSunsOwnChangeAndKeepTheLargestError(float sunChange, bool expectedSun)
        {
            var sun = BakedLight(LightType.Directional, 1);
            var point = BakedLight(LightType.Point, 0);
            int identified = BakedProbeCheck.SunOcclusionChannel(sun, new[] { point, sun });
            Assert.That(identified, Is.EqualTo(1));
            var measurement = ShadowMeasurement(new Vector4(.9f, sunChange, .8f, .4f), identified);

            var gaps = ShadowGaps(measurement);
            AssertSource(gaps, true, expectedSun, expectedSun ? "sun's shadow" : "Shadowmask");
            Assert.That(gaps.Select(gap => gap.difference), Has.All.EqualTo(.9f / .3f).Within(1e-5f),
                "the largest channel still determines the numerical difference even when it is not the sun");
        }

        [TestCase(-2)]
        [TestCase(-1)]
        [TestCase(4)]
        public void AnUnknownOrInvalidSunChannelPreservesGenericShadowmask(int channel)
        {
            var measurement = ShadowMeasurement(Vector4.one, channel);

            Assert.That(measurement.sunOcclusionChannel, Is.EqualTo(-1));
            AssertSource(ShadowGaps(measurement), true, false, "Shadowmask");
        }

        [TestCase(false)]
        [TestCase(true)]
        public void MissingOrConstantOcclusionCannotInventAShadowGap(bool constantOcclusion)
        {
            var positions = Lattice();
            var measurement = Measure(positions, positions.Select(position => Lit(position.x < 2f ? .05f : 1f)).ToArray(),
                constantOcclusion ? positions.Select(_ => Vector4.one).ToArray() : null, sunOcclusionChannel: 2);

            Assert.That(measurement.hasOcclusion, Is.False);
            var gaps = ProbeBakedPrediction.Gaps(measurement, .7f, null);
            Assert.That(gaps, Is.Not.Empty);
            AssertSource(gaps, false, false, "light");
        }

        [Test]
        public void SunAttributionDoesNotChangeErrorsVerdictsGapPositionsRankingOrRemovals()
        {
            var change = new Vector4(.9f, .6f, .8f, .4f);
            var unknown = ShadowMeasurement(change);
            var identified = ShadowMeasurement(change, 1);

            Assert.That(identified.probes.Select(probe => (probe.light, probe.error, probe.occlusionError, probe.besideDark, probe.verdict)),
                Is.EqualTo(unknown.probes.Select(probe => (probe.light, probe.error, probe.occlusionError, probe.besideDark, probe.verdict))));
            var unknownGaps = ShadowGaps(unknown);
            var identifiedGaps = ShadowGaps(identified);
            Assert.That(identifiedGaps.Select(gap => (gap.from, gap.to, gap.at, gap.length, gap.difference, gap.smear)),
                Is.EqualTo(unknownGaps.Select(gap => (gap.from, gap.to, gap.at, gap.length, gap.difference, gap.smear))));
            Assert.That(ProbeBakedPrediction.TakeOut(identified), Is.EqualTo(ProbeBakedPrediction.TakeOut(unknown)));
            AssertSource(unknownGaps, true, false, "Shadowmask");
            AssertSource(identifiedGaps, true, true, "sun's shadow");
        }

        // A single known edge isolates the scalar formula and exact threshold from tetrahedralization and SH evaluation.
        private static ProbeBakedPrediction.Measurement Edge(float from, float to)
        {
            var measurement = new ProbeBakedPrediction.Measurement
            {
                radiance = new[] { Enumerable.Repeat(from, ProbeBakedPrediction.DirectionCount).ToArray(), Enumerable.Repeat(to, ProbeBakedPrediction.DirectionCount).ToArray() },
                neighbours = new[] { new List<int> { 1 }, new List<int> { 0 } },
            };
            measurement.probes.Add(new ProbeBakedPrediction.Probe { index = 0, position = Vector3.zero, light = from, verdict = ProbeBakedPrediction.Verdict.Undersampled });
            measurement.probes.Add(new ProbeBakedPrediction.Probe { index = 1, position = Vector3.right * 4f, light = to, verdict = ProbeBakedPrediction.Verdict.Kept });
            return measurement;
        }

        [TestCase(1f, 3f, 1f)]
        [TestCase(0f, 1f, 2f)]
        [TestCase(0f, .01f, .5f)]
        public void LightDifferenceStillUsesTheMeanBrightnessAndTheDarkFloor(float from, float to, float expected)
        {
            Assert.That(ProbeBakedPrediction.Difference(Edge(from, to), 0, 1), Is.EqualTo(expected).Within(1e-6f));
        }

        [Test]
        public void GapThresholdEqualityAndOcclusionScalingAreUnchanged()
        {
            var light = ProbeBakedPrediction.Gaps(Edge(1f, 3f), 3f, null).Single();
            Assert.That(light.difference, Is.EqualTo(1f));
            Assert.That(light.smear, Is.EqualTo(4f));
            Assert.That(ProbeBakedPrediction.Gaps(Edge(1f, 2.99f), 3f, null), Is.Empty);

            var shadow = Edge(1f, 1f);
            shadow.hasOcclusion = true;
            shadow.occlusion = new[] { Vector4.zero, new Vector4(.5f, 0f, 0f, 0f) };
            shadow.sunOcclusionChannel = 0;
            var gap = ProbeBakedPrediction.Gaps(shadow, 3f, null).Single();
            AssertSource(new[] { gap }, true, true, "sun's shadow");
            Assert.That(gap.difference, Is.EqualTo(1f));
            Assert.That(gap.smear, Is.EqualTo(4f));
            var scaled = ProbeBakedPrediction.Gaps(shadow, 3f, null, undersampled: 2f, undersampledOcclusion: .25f).Single();
            Assert.That(scaled.difference, Is.EqualTo(4f));
            Assert.That(scaled.smear, Is.EqualTo(16f));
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
        public void TheMeasurementInStepsIsTheOneMadeAtOnce()
        {
            var positions = Lattice();
            var baked = positions.Select(position => Lit(.5f + .2f * position.x)).ToArray();
            var whole = ProbeBakedPrediction.Measure(positions, baked, null, null, Lightmapping.Tetrahedralize);

            var measuring = new ProbeBakedPrediction.Measuring(positions, baked, null, null, Lightmapping.Tetrahedralize);
            var steps = measuring.Steps();
            int count = 0;
            float last = 0f;
            while (steps.MoveNext())
            {
                Assert.IsNull(measuring.Result, "the result is there only once the steps are over");
                Assert.That(steps.Current, Is.InRange(last, 1f), "the share done never goes back");
                last = steps.Current;
                count++;
            }

            Assert.That(last, Is.EqualTo(1f));
            // The light, the neighbours, then a step per colour of probes and those its worker is waited for in: a job gives the
            // frame back between them.
            Assert.That(count, Is.GreaterThanOrEqualTo(ProbeBakedPrediction.Colours(whole.neighbours).Count + 2));
            CollectionAssert.AreEqual(whole.probes.Select(probe => probe.error).ToList(), measuring.Result.probes.Select(probe => probe.error).ToList());
        }

        // The tab has the whole set joined for the dark probes: who neighbours whom is not asked of Unity again.
        [Test]
        public void NeighboursKnownBeforeSpareTheSecondTetrahedralizationOfTheWholeSet()
        {
            var positions = Lattice();
            var baked = positions.Select(position => Lit(.5f + .2f * position.x)).ToArray();
            var whole = ProbeBakedPrediction.Measure(positions, baked, null, null, Lightmapping.Tetrahedralize);
            var joined = new List<int>();
            void Counted(Vector3[] points, out int[] indices, out Vector3[] output)
            {
                joined.Add(points.Length);
                Lightmapping.Tetrahedralize(points, out indices, out output);
            }

            var measuring = new ProbeBakedPrediction.Measuring(positions, baked, null, null, Counted, neighbours: whole.neighbours);
            using (var steps = measuring.Steps())
                while (steps.MoveNext())
                {
                    // Every step of the job, one after the other.
                }

            Assert.That(joined.Count, Is.EqualTo(ProbeBakedPrediction.Colours(whole.neighbours).Count));
            Assert.That(joined, Has.No.Member(positions.Length));
            CollectionAssert.AreEqual(whole.probes.Select(probe => probe.error).ToList(), measuring.Result.probes.Select(probe => probe.error).ToList());
            var dark = positions.Select((position, i) => Lit(i == 62 ? 0f : 1f)).ToArray();
            CollectionAssert.AreEqual(BakedProbeCheck.Run(positions, dark, Lightmapping.Tetrahedralize).Select(finding => (finding.index, finding.neighbours)),
                BakedProbeCheck.Judge(BakedProbeCheck.Measure(positions, dark, whole.neighbours)).Select(finding => (finding.index, finding.neighbours)));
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
