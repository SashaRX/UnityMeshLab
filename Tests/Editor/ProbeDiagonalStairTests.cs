using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.MeshLab.Tests
{
    // PR #974: physically stepped flights at an angle to the room/grid, not a Rooms fixture or a lattice-only outline.
    // All scene objects are temporary. These tests do not load, save or modify any game scene or bake lightmaps.
    // EditMode runs sequentially; Unity's NUnit subset has no NonParallelizable attribute.
    public sealed class ProbeDiagonalStairTests
    {
        [Test]
        public void FailedFixtureScopeClosesTheTemporarySceneWithoutDirtyingTheCaller()
        {
            var active = SceneManager.GetActiveScene();
            var scenes = Enumerable.Range(0, SceneManager.sceneCount).Select(SceneManager.GetSceneAt).ToArray();
            var dirty = scenes.Select(scene => scene.isDirty).ToArray();
            // A scene left unloaded in the hierarchy has no roots to read (GetRootGameObjects throws for it).
            int[] Roots(Scene scene) => scene.isLoaded ? scene.GetRootGameObjects().Select(root => root.SessionId()).ToArray() : new int[0];
            var roots = scenes.Select(Roots).ToArray();
            string folder = null;
            // The very exception thrown inside the fixture's scope: a failure of the fixture's own setup or cleanup is no pass.
            var failure = new InvalidOperationException("exercise cleanup after a failed stair check");
            var thrown = Assert.Throws<InvalidOperationException>(() =>
            {
                using var fixture = new ProbeDiagonalStairFixture(45f, .2f);
                Assert.IsTrue(fixture.Scene.isLoaded);
                folder = Path.GetDirectoryName(fixture.Scene.path).Replace('\\', '/');
                throw failure;
            });
            Assert.AreSame(failure, thrown, "the fixture's setup or cleanup threw in place of the check's own failure");
            Assert.IsNotNull(folder);
            Assert.IsFalse(AssetDatabase.IsValidFolder(folder), "the fixture's generated folder is left in the project");
            Assert.AreEqual(scenes.Length, SceneManager.sceneCount);
            Assert.AreEqual(active, SceneManager.GetActiveScene());
            for (int i = 0; i < scenes.Length; i++)
            {
                Assert.AreEqual(dirty[i], scenes[i].isDirty, scenes[i].name + " dirty state changed");
                CollectionAssert.AreEquivalent(roots[i], Roots(scenes[i]), scenes[i].name + " roots changed");
            }
        }

        [TestCase(30f, .15f)]
        [TestCase(45f, .15f)]
        [TestCase(60f, .15f)]
        [TestCase(30f, .2f)]
        [TestCase(45f, .2f)]
        [TestCase(60f, .2f)]
        [TestCase(30f, .25f)]
        [TestCase(45f, .25f)]
        [TestCase(60f, .25f)]
        [TestCase(33.690067f, .2f)]
        [TestCase(36.869896f, .2f)]
        public void DiagonalFlightsCoverEveryTreadKeepCornersAndSeparateFloors(float yaw, float rise)
        {
            using var fixture = new ProbeDiagonalStairFixture(yaw, rise);
            CheckFlight(fixture, false);
        }

        // PR #980's extra angles were only diagnostic. Make the three published step heights acceptance cases as well.
        // The earlier report does not identify its fourth variant per angle, so these 12 cases do not claim to be its 16.
        [TestCase(25f, .15f)]
        [TestCase(38f, .15f)]
        [TestCase(52f, .15f)]
        [TestCase(65f, .15f)]
        [TestCase(25f, .2f)]
        [TestCase(38f, .2f)]
        [TestCase(52f, .2f)]
        [TestCase(65f, .2f)]
        [TestCase(25f, .25f)]
        [TestCase(38f, .25f)]
        [TestCase(52f, .25f)]
        [TestCase(65f, .25f)]
        public void RemainingDiagonalAnglesCoverTheFlightAndSlabMouth(float yaw, float rise)
        {
            using var fixture = new ProbeDiagonalStairFixture(yaw, rise);
            CheckFlight(fixture, true);
        }

        private static IEnumerable<TestCaseData> PhaseAndSlabCases()
        {
            foreach (float yaw in new[] { 25f, 38f, 52f, 65f })
            {
                // Half a .25 m structure column (and 2.5 .05 m voxels): neither lattice repeats. Each factor changes alone.
                yield return Variant(yaw, .125f, 0f, .3f, "PhaseX");
                yield return Variant(yaw, 0f, .125f, .3f, "PhaseZ");
                yield return Variant(yaw, 0f, 0f, .15f, "ThinSlab");
                yield return Variant(yaw, 0f, 0f, .45f, "ThickSlab");
            }
        }

        private static TestCaseData Variant(float yaw, float phaseX, float phaseZ, float slab, string name) =>
            new TestCaseData(yaw, phaseX, phaseZ, slab).SetName(nameof(GridPhaseAndSlabThicknessKeepTheLandingIsolated)
                + "_" + yaw.ToString("0", CultureInfo.InvariantCulture) + "_" + name);

        [TestCaseSource(nameof(PhaseAndSlabCases))]
        public void GridPhaseAndSlabThicknessKeepTheLandingIsolated(float yaw, float phaseX, float phaseZ, float slab)
        {
            using var fixture = new ProbeDiagonalStairFixture(yaw, .2f, phaseX, phaseZ, slab);
            CheckFlight(fixture, true);
        }

        // The most light from behind a wall a place on a flight may take, the stairs' own bound over the repair's FixFrom.
        private const float FlightLeakBound = .5f;

        private static void CheckFlight(ProbeDiagonalStairFixture fixture, bool includeMouth)
        {
            var samples = fixture.Samples(includeMouth);
            AssertPhysicalSamples(fixture, samples, includeMouth);
            var result = fixture.Calculate();
            var settings = ProbeDiagonalStairFixture.Settings().Layout();
            Assert.AreEqual(.1f, settings.LeakThreshold, "keep the room/slab acceptance threshold");
            Assert.AreEqual(.25f, settings.FixFrom, "keep the production heavy-leak repair threshold");
            var heldOut = Measure(result, result.Candidates, samples.Select(sample => sample.Point), settings);
            var slabSamples = samples.Where(sample => IsSlabSample(sample.Kind)).Select(sample => sample.Point).ToArray();
            var slab = Measure(result, result.Candidates, slabSamples, settings);
            var accepted = result.Accepted.ToList();
            var cornerDistances = CornerDistances(fixture, accepted);
            var metrics = Metrics.For(fixture, result, heldOut, slab, cornerDistances, samples);
            Save(metrics);
            foreach (string line in Summary(fixture, result, heldOut, cornerDistances))
                TestContext.WriteLine(line);

            Assert.AreEqual(ProbeDiagonalStairFixture.Steps, fixture.Treads.Count);
            Assert.AreEqual(samples.Count, heldOut.Points.Count, "every independently selected point must be measured");
            Assert.Greater(result.Layout.Points.Count, 0, "the production use-point sampling must also run");
            Assert.Greater(accepted.Count, 4);
            Assert.AreEqual(0, metrics.probesInSolid, metrics.Describe());
            Assert.AreEqual(0, heldOut.Outside, metrics.Describe());
            Assert.AreEqual(0, result.Layout.Outside, metrics.Describe());
            // The light under a flight is left to the blend up to half of a place's light, though the repair starts at FixFrom
            // (.25) elsewhere: on a 45° flight the walk between the use points keeps .35-.47 (SashaRX, 2026-12-22).
            Assert.LessOrEqual(heldOut.MaxLeak, FlightLeakBound + 1e-4f, "a heavy leak remains on the independent stair walk\n" + metrics.Describe());
            // The flat landing is a real inter-storey slab, not the flight's light-leak exception. Retain the room isolation
            // quality threshold here; do not weaken it to HeavyLeak to make a test green.
            Assert.LessOrEqual(slab.MaxLeak, settings.LeakThreshold + 1e-4f, "light crosses the flat inter-storey slab\n" + metrics.Describe());
            Assert.IsTrue(cornerDistances.All(distance => distance <= .9f), "a low structure probe is missing at a flight/landing end\n" + metrics.Describe());

            // Independent coverage control: without the entire upper layer, those same upper landing queries MUST fail.
            // This proves the coverage assertion does not silently pass on an empty receiver set or ignore the upper floor.
            var onlyLower = accepted.Where(candidate => candidate.position.y <= fixture.Origin.y + fixture.Height + .2f).ToList();
            var upper = samples.Where(sample => sample.Kind == "upper landing").Select(sample => sample.Point).ToArray();
            Assert.Greater(upper.Length, 0);
            var withoutUpper = Measure(result, onlyLower, upper, settings);
            Assert.AreEqual(upper.Length, withoutUpper.Outside, "the upper-layer negative control must expose all missing coverage");
        }

        // A measured .2 / .24 / .49 / .6 weight from a probe above a real stair landing (the repair starts past .25). The receiver is below its slab, and three
        // lower probes are in sight. Only the player sampling is disabled to isolate this one supported object receiver;
        // FixLeak, LeakThreshold, repair budgets, rollback and pruning are the production StructurePlacement settings.
        [TestCase(.2f, false)]
        [TestCase(.24f, false)]
        [TestCase(.49f, true)]
        [TestCase(.6f, true)]
        public void MeasuredStairSlabLeakUsesTheProductionIsolationThreshold(float upperWeight, bool mustFix)
        {
            using var fixture = new ProbeDiagonalStairFixture(45f, .2f);
            var result = fixture.Calculate();
            var settings = ProbeDiagonalStairFixture.Settings().Layout();
            settings.UseHeights = Array.Empty<float>();
            var candidates = ThresholdTetrahedron(fixture);
            Vector3 lowerCentre = (candidates[0].position + candidates[1].position + candidates[2].position) / 3f;
            Vector3 receiver = Vector3.Lerp(lowerCentre, candidates[3].position, upperWeight);
            Assert.IsFalse(fixture.InSolid(receiver));
            Assert.Greater(fixture.Cast(receiver, candidates[3].position).Length, 0, "the upper influence must cross the real slab");
            fixture.UpperLanding.enabled = false;
            try
            {
                Physics.SyncTransforms();
                Assert.IsEmpty(fixture.Cast(receiver, candidates[3].position), "removing the slab must open the very same ray");
            }
            finally
            {
                fixture.UpperLanding.enabled = true;
                Physics.SyncTransforms();
            }
            foreach (var candidate in candidates.Take(3))
                Assert.IsEmpty(fixture.Cast(receiver, candidate.position), "every lower tetrahedron vertex must be visible");
            var before = Measure(result, candidates, new[] { receiver }, settings);
            Assert.AreEqual(1, before.Points.Count);
            Assert.IsTrue(before.Points[0].inside, "the real Unity tetrahedron must enclose the receiver");
            Assert.AreEqual(upperWeight, before.Points[0].leak, .001f, "the setup must actually exercise its declared leak, not just have no Isolation probes");
            Assert.Greater(before.Points[0].leak, settings.LeakThreshold);
            Assert.AreEqual(.25f, settings.FixFrom, "this is the actual StructurePlacement threshold");

            var repaired = RunSingleReceiver(result, candidates, receiver, settings);
            int retained = candidates.Count(candidate => candidate.status == ProbeCandidateStatus.Accepted && candidate.purpose == ProbeCandidatePurpose.Isolation);
            var after = Measure(result, candidates, new[] { receiver }, settings);
            Save(new ThresholdMetrics
            {
                test = nameof(MeasuredStairSlabLeakUsesTheProductionIsolationThreshold), weight = upperWeight, mustFix = mustFix,
                beforeLeak = before.MaxLeak, afterLeak = after.MaxLeak, addedIsolation = repaired.AddedIsolation, retainedIsolation = retained,
                outside = after.Outside, physicsRays = fixture.PhysicsRays,
            }, "threshold-" + upperWeight.ToString("0.00", CultureInfo.InvariantCulture));
            Assert.AreEqual(1, repaired.Points.Count, "only the declared object receiver participates in this policy test");
            Assert.AreEqual(0, after.Outside);
            if (mustFix)
            {
                Assert.Greater(repaired.AddedIsolation, 0, string.Join("\n", repaired.Notes));
                Assert.Greater(retained, 0, "a successful heavy-leak repair must survive rollback/pruning");
                Assert.LessOrEqual(after.MaxLeak, settings.FixFrom + 1e-4f, string.Join("\n", repaired.Notes));
            }
            else
            {
                Assert.AreEqual(0, repaired.AddedIsolation, string.Join("\n", repaired.Notes));
                Assert.AreEqual(0, retained);
                Assert.AreEqual(before.MaxLeak, after.MaxLeak, .001f, "a tolerated leak remains measured, not hidden from the result");
            }

            // Mutation/legacy control at exactly the same geometry and coordinates: the previous .1 repair threshold must
            // add Isolation for the .2 leak. Removing the StructurePlacement -> FixLeak wiring makes the main assertion fail.
            if (Mathf.Approximately(upperWeight, .2f))
            {
                var legacy = new ProbeRunSettings { StructurePlacement = false }.Layout();
                legacy.UseHeights = Array.Empty<float>();
                var controlCandidates = ThresholdTetrahedron(fixture);
                var control = RunSingleReceiver(result, controlCandidates, receiver, legacy);
                Assert.Greater(control.AddedIsolation, 0, "legacy threshold did not repair the positive leak control\n" + string.Join("\n", control.Notes));
                var controlAfter = Measure(result, controlCandidates, new[] { receiver }, legacy);
                Assert.Less(controlAfter.MaxLeak, before.MaxLeak, "the control must physically lower the leak");
            }
        }

        private static List<ProbeCandidate> ThresholdTetrahedron(ProbeDiagonalStairFixture fixture)
        {
            float middle = fixture.Length + .6f;
            return new[]
            {
                fixture.At(-.5f, .25f, middle - .2f), fixture.At(.5f, .25f, middle - .2f),
                fixture.At(0f, .25f, middle + .4f), fixture.At(0f, fixture.Height + .25f, middle),
            }.Select(point => new ProbeCandidate
            {
                position = point, found = point, zone = ProbeDiagonalStairFixture.Zone, purpose = ProbeCandidatePurpose.Manual,
                status = ProbeCandidateStatus.Accepted, reason = "PR974 measured slab tetrahedron",
            }).ToList();
        }

        private static ProbeLayoutReport RunSingleReceiver(ProbeRunResult result, List<ProbeCandidate> candidates, Vector3 receiver, ProbeLayoutSettings settings)
        {
            var report = new ProbeLayoutReport();
            var room = ProbeLayout.ReadRoom(result.Analysis, result.Geometry, result.Sources, settings);
            room.Objects = new[] { new ProbeReceiver { position = receiver, zone = ProbeDiagonalStairFixture.Zone, name = "Under the stair landing" } };
            foreach (string _ in ProbeLayout.Steps(room, candidates, ProbeDiagonalStairFixture.Settings().Candidates(), Lightmapping.Tetrahedralize, report))
            {
                // The steps do the work as they are enumerated.
            }
            return report;
        }

        private static ProbeLayoutReport Measure(ProbeRunResult result, List<ProbeCandidate> candidates, IEnumerable<Vector3> positions, ProbeLayoutSettings settings) =>
            ProbeLayout.MeasureAt(positions.Select(point => new ProbeUsePoint { position = point, zone = ProbeDiagonalStairFixture.Zone }),
                result.Geometry, result.Sources, result.Layout.DoorLeaves, ProbeLayout.Prepare(candidates, settings, Lightmapping.Tetrahedralize), settings);

        private static bool IsSlabSample(string kind) => kind == "under upper slab" || kind == "upper landing"
            || kind == "under slab mouth" || kind == "upper slab mouth";

        private static void AssertPhysicalSamples(ProbeDiagonalStairFixture fixture, List<ProbeDiagonalStairFixture.Sample> samples, bool includeMouth)
        {
            Assert.AreEqual(includeMouth ? 117 : 99, samples.Count,
                "retain the original 99 tread/landing/under-flight points, plus 18 independent mouth points in new cases");
            foreach (var sample in samples)
            {
                Assert.IsFalse(fixture.InSolid(sample.Point), sample.Kind + " starts inside geometry");
                var hits = fixture.Cast(sample.Point, new Vector3(sample.Point.x, fixture.Origin.y + sample.Floor - .02f, sample.Point.z));
                Assert.IsNotEmpty(hits, sample.Kind + " has no physical supporting surface");
                Assert.AreEqual(fixture.Origin.y + sample.Floor, hits[0].point.y, .005f, sample.Kind + " hits a different floor");
            }
            foreach (var sample in samples.Where(sample => sample.Kind == "under flight" || sample.Kind == "under upper slab" || sample.Kind == "under slab mouth"))
            {
                Vector3 local = fixture.Local(sample.Point);
                float above = sample.Kind == "under flight" ? (Mathf.FloorToInt(local.z / ProbeDiagonalStairFixture.Tread) + 1) * fixture.Rise + .7f : fixture.Height + .7f;
                var hits = fixture.Cast(sample.Point, fixture.At(local.x, above, local.z));
                Assert.IsNotEmpty(hits, sample.Kind + " must be physically separated from the upper layer");
                if (sample.Kind != "under flight")
                    Assert.AreEqual(fixture.Origin.y + fixture.Height - fixture.LandingThickness, hits[0].point.y, .005f,
                        "the physical underside must exercise the declared slab thickness");
            }
            foreach (var sample in samples.Where(sample => sample.Kind == "outside slab mouth"))
            {
                Vector3 local = fixture.Local(sample.Point);
                Assert.IsEmpty(fixture.Cast(sample.Point, fixture.At(local.x, fixture.Height + .7f, local.z)),
                    "the outside-mouth control must be open at the same heights that the slab blocks inside");
            }
        }

        private static float[] CornerDistances(ProbeDiagonalStairFixture fixture, List<ProbeCandidate> accepted)
        {
            var distances = new List<float>();
            foreach (float end in new[] { -ProbeDiagonalStairFixture.Landing, fixture.Length + ProbeDiagonalStairFixture.Landing })
            foreach (float side in new[] { -ProbeDiagonalStairFixture.Width * .5f, ProbeDiagonalStairFixture.Width * .5f })
            {
                float floor = end < 0f ? 0f : fixture.Height;
                var local = accepted.Where(candidate => candidate.purpose == ProbeCandidatePurpose.CornerLow && candidate.reason != null
                        && candidate.reason.StartsWith(ProbeRoomStructure.Prefix, StringComparison.Ordinal))
                    .Select(candidate => fixture.Local(candidate.position)).Where(point => point.y >= floor + .15f && point.y <= floor + 1.3f).ToArray();
                distances.Add(local.Length == 0 ? float.MaxValue : local.Min(point => Vector2.Distance(new Vector2(point.x, point.z), new Vector2(side, end))));
            }
            return distances.ToArray();
        }

        // The run in a few short lines after the metrics, for a log that keeps only the end of a test's output: the probes in
        // the flight's own frame (across, up, along from the foot of the flight) by purpose, the held-out points that fail by
        // their number in Samples(), and the layout's notes on its limits.
        private static IEnumerable<string> Summary(ProbeDiagonalStairFixture fixture, ProbeRunResult result, ProbeLayoutReport heldOut, float[] corners)
        {
            var invariant = CultureInfo.InvariantCulture;
            string At(Vector3 point)
            {
                var local = fixture.Local(point);
                return string.Format(invariant, "{0:0.0},{1:0.0},{2:0.0}", local.x, local.y, local.z);
            }
            var accepted = result.Accepted.ToList();
            yield return "corners " + string.Join(" ", corners.Select(distance => distance > 99f ? "none" : distance.ToString("0.00", invariant)))
                + " | " + string.Join(" ", accepted.GroupBy(candidate => candidate.purpose).OrderBy(group => group.Key.ToString(), StringComparer.Ordinal)
                    .Select(group => group.Key + ":" + group.Count()));
            bool Structure(ProbeCandidate candidate) => candidate.reason != null && candidate.reason.StartsWith(ProbeRoomStructure.Prefix, StringComparison.Ordinal);
            foreach (string line in Lines("structure", accepted.Where(Structure).Select(candidate => Mark(candidate.purpose) + At(candidate.position)), 3))
                yield return line;
            // What the room's own checks turned down of the structure's probes, each with the first words of why.
            foreach (string line in Lines("refused", result.Candidates.Where(candidate => candidate.status != ProbeCandidateStatus.Accepted && Structure(candidate))
                         .Select(candidate => Mark(candidate.purpose) + At(candidate.position) + "=" + Start(candidate.check, 36)), 1))
                yield return line;
            foreach (string line in Lines("added", accepted.Where(candidate => candidate.purpose == ProbeCandidatePurpose.Isolation
                         || candidate.purpose == ProbeCandidatePurpose.Coverage).Select(candidate => Mark(candidate.purpose) + At(candidate.position)), 2))
                yield return line;
            foreach (string line in Lines("layout-outside of " + result.Layout.Points.Count, result.Layout.Points.Where(point => !point.inside)
                         .Select(point => At(point.position)), 1))
                yield return line;
            float threshold = ProbeDiagonalStairFixture.Settings().Layout().LeakThreshold;
            var failing = new List<string>();
            for (int i = 0; i < heldOut.Points.Count; i++)
            {
                var point = heldOut.Points[i];
                if (!point.inside)
                    failing.Add(i + ":out");
                else if (point.leak > threshold)
                    failing.Add(i + ":" + point.leak.ToString("0.00", invariant));
            }
            foreach (string line in Lines("held-out", failing, 2))
                yield return line;
            foreach (string line in Lines("upper-end sites", UpperEndSites(fixture, result).Select(site => site.words + At(site.position)), 1))
                yield return line;
            yield return string.Format(invariant, "layout leak max {0:0.00}, {1} of {2} leaking | ", result.Layout.MaxLeak, result.Layout.Leaking, result.Layout.Points.Count)
                + string.Join(" | ", result.Layout.Notes.Where(note => note.Contains("limit") || note.Contains("cannot") || note.Contains("Isolation is not")
                    || note.Contains("left to the blend") || note.Contains("Optimisation") || note.Contains("undone")).Select(note => Start(note, 90)));
        }

        // The structure's reading run again apart, for the sites it finds before it selects among them: those on the upper
        // landing, each with its role, its layer and its weight.
        private static IEnumerable<(string words, Vector3 position)> UpperEndSites(ProbeDiagonalStairFixture fixture, ProbeRunResult result)
        {
            if (!result.Analysis.Grid.Aligned)
                yield break;
            var light = ProbeRoomStructure.LightSettings();
            var surface = ProbeOutdoorSurface.FromSpace(result.Analysis, ProbeRoomStructure.ColumnSize, CancellationToken.None);
            var air = ProbeAirField.Build(surface, result.Geometry, null, light, ProbeRoomStructure.Air(), CancellationToken.None);
            var outcome = ProbeStructurePlacement.Place(air, result.Geometry, light,
                ProbeRoomStructure.Structure(ProbeDiagonalStairFixture.Settings().Candidates().FillSpacing), CancellationToken.None);
            foreach (var site in outcome.Sites)
            {
                var local = fixture.Local(site.position);
                if (local.z < fixture.Length - .3f || local.y < fixture.Height + .2f || Mathf.Abs(local.x) > 1.5f)
                    continue;
                bool kept = outcome.Candidates.Any(candidate => (candidate.position - site.position).sqrMagnitude < .36f && Mathf.Abs(candidate.position.y - site.position.y) < .1f);
                yield return ($"{site.role}{site.layer}{(kept ? "+" : "-")}{site.weight.ToString("0.0", CultureInfo.InvariantCulture)}@", site.position);
            }
        }

        private static string Start(string text, int length) =>
            string.IsNullOrEmpty(text) ? "?" : (text.Length <= length ? text : text.Substring(0, length)).Replace(' ', '_');

        private static string Mark(ProbeCandidatePurpose purpose)
        {
            switch (purpose)
            {
                case ProbeCandidatePurpose.CornerLow: return "c";
                case ProbeCandidatePurpose.CornerHigh: return "C";
                case ProbeCandidatePurpose.Fill: return "f";
                case ProbeCandidatePurpose.Isolation: return "i";
                case ProbeCandidatePurpose.Coverage: return "v";
                default: return "o";
            }
        }

        // The items on up to `most` lines of 280 characters under a name; what does not fit is counted on the last one.
        private static IEnumerable<string> Lines(string name, IEnumerable<string> items, int most)
        {
            var all = items.ToList();
            int next = 0;
            for (int line = 0; line < most && next < all.Count; line++)
            {
                string text = name + " " + all.Count + ":";
                while (next < all.Count && text.Length + all[next].Length + 1 <= 280)
                    text += " " + all[next++];
                if (line == most - 1 && next < all.Count)
                    text += " +" + (all.Count - next);
                yield return text;
            }
            if (all.Count == 0)
                yield return name + " 0";
        }

        [Serializable]
        private sealed class Metrics
        {
            public string test, unity, metricKind = "geometric coverage and barycentric weight behind geometry; not baked irradiance";
            public float yaw, rise, pitch, cell, flightYawInGrid, landingThickness, landingHeight, leakMean, leakP95, leakMax, slabLeakMax;
            public float originalLeakMax, originalSlabLeakMax, leakThreshold, heavyLeakThreshold, cornerRadius = .9f;
            public int probes, candidates, structureProbes, coverage, isolation, addedCoverage, addedIsolation, probesInSolid, heldOutPoints;
            public int outside, originalOutside, layoutOutside, layoutPoints, aboveRoomTolerance, heavyLeaks, physicsRays, layoutBudgetMaxAdded;
            public int merged, thinned, optimized;
            public double seconds;
            public Vector2 gridShift, voxelPhase, structurePhase;
            public Vector3 gridAnchor, gridOrigin;
            public float[] endCornerDistances;
            public Vector3[] sampledPositions, acceptedProbePositions;
            public float[] sampledLeaks;
            public bool[] sampledInside;
            public string[] sampledKinds, acceptedProbePurposes;
            public KindMetrics[] sampleKinds;
            public static Metrics For(ProbeDiagonalStairFixture fixture, ProbeRunResult result, ProbeLayoutReport heldOut, ProbeLayoutReport slab,
                float[] corners, IReadOnlyList<ProbeDiagonalStairFixture.Sample> samples)
            {
                var settings = ProbeDiagonalStairFixture.Settings().Layout();
                var leaks = heldOut.Points.Where(point => point.inside).Select(point => point.leak).OrderBy(value => value).ToArray();
                var grid = result.Analysis.Grid;
                var flightInGrid = grid.Inverse * fixture.Forward;
                var foot = grid.ToLocal(fixture.At(0f, 0f, 0f));
                var voxel = foot - grid.Anchor;
                var accepted = result.Accepted.ToArray();
                var original = heldOut.Points.Take(99).ToArray();
                var originalSlab = original.Where((point, index) => IsSlabSample(samples[index].Kind)).ToArray();
                return new Metrics
                {
                    test = TestContext.CurrentContext.Test.Name, unity = Application.unityVersion,
                    yaw = fixture.Yaw, rise = fixture.Rise, pitch = Mathf.Atan2(fixture.Rise, ProbeDiagonalStairFixture.Tread) * Mathf.Rad2Deg,
                    landingThickness = fixture.LandingThickness, landingHeight = fixture.Height, gridShift = fixture.GridShift,
                    gridAnchor = grid.Anchor, gridOrigin = grid.Origin,
                    voxelPhase = new Vector2(Mathf.Repeat(voxel.x, grid.CellSize), Mathf.Repeat(voxel.z, grid.CellSize)),
                    structurePhase = new Vector2(Mathf.Repeat(foot.x, ProbeRoomStructure.ColumnSize), Mathf.Repeat(foot.z, ProbeRoomStructure.ColumnSize)),
                    flightYawInGrid = Mathf.Atan2(flightInGrid.x, flightInGrid.z) * Mathf.Rad2Deg,
                    cell = grid.CellSize, probes = accepted.Length, candidates = result.Candidates.Count,
                    structureProbes = accepted.Count(candidate => candidate.reason != null && candidate.reason.StartsWith(ProbeRoomStructure.Prefix, StringComparison.Ordinal)),
                    isolation = accepted.Count(candidate => candidate.purpose == ProbeCandidatePurpose.Isolation), addedIsolation = result.Layout.AddedIsolation,
                    coverage = accepted.Count(candidate => candidate.purpose == ProbeCandidatePurpose.Coverage), addedCoverage = result.Layout.AddedCoverage,
                    layoutBudgetMaxAdded = ProbeLayout.Budget(result.Layout.Points.Count, settings).maxAdded,
                    merged = result.Layout.Merged, thinned = result.Layout.Thinned, optimized = result.Layout.Optimized, seconds = result.Seconds,
                    probesInSolid = accepted.Count(candidate => fixture.InSolid(candidate.position)), heldOutPoints = heldOut.Points.Count,
                    layoutOutside = result.Layout.Outside, layoutPoints = result.Layout.Points.Count,
                    outside = heldOut.Outside, aboveRoomTolerance = heldOut.Points.Count(point => point.inside && point.leak > settings.LeakThreshold),
                    heavyLeaks = heldOut.Points.Count(point => point.inside && point.leak > settings.FixFrom), leakMean = leaks.Length == 0 ? 0f : leaks.Average(),
                    leakP95 = leaks.Length == 0 ? 0f : leaks[Mathf.CeilToInt(.95f * leaks.Length) - 1], leakMax = heldOut.MaxLeak,
                    slabLeakMax = slab.MaxLeak, endCornerDistances = corners, physicsRays = fixture.PhysicsRays,
                    originalLeakMax = original.Max(point => point.leak), originalSlabLeakMax = originalSlab.Max(point => point.leak),
                    originalOutside = original.Count(point => !point.inside), leakThreshold = settings.LeakThreshold, heavyLeakThreshold = settings.FixFrom,
                    sampledPositions = heldOut.Points.Select(point => point.position).ToArray(), sampledLeaks = heldOut.Points.Select(point => point.leak).ToArray(),
                    sampledInside = heldOut.Points.Select(point => point.inside).ToArray(), sampledKinds = samples.Select(sample => sample.Kind).ToArray(),
                    acceptedProbePositions = accepted.Select(candidate => candidate.position).ToArray(), acceptedProbePurposes = accepted.Select(candidate => candidate.purpose.ToString()).ToArray(),
                    sampleKinds = samples.Select((sample, index) => (sample, index)).GroupBy(item => item.sample.Kind.StartsWith("tread ", StringComparison.Ordinal) ? "tread" : item.sample.Kind)
                        .Select(group => KindMetrics.For(group.Key, group.Select(item => heldOut.Points[item.index]).ToArray())).ToArray(),
                };
            }
            internal string Describe() => JsonUtility.ToJson(this, true);
        }

        [Serializable]
        private sealed class KindMetrics
        {
            public string kind;
            public int points, outside;
            public float leakMax;
            public static KindMetrics For(string kind, IReadOnlyCollection<ProbeUsePoint> points) => new KindMetrics
            {
                kind = kind, points = points.Count, outside = points.Count(point => !point.inside), leakMax = points.Max(point => point.leak),
            };
        }

        [Serializable]
        private sealed class ThresholdMetrics
        {
            public string test;
            public float weight, beforeLeak, afterLeak;
            public bool mustFix;
            public int addedIsolation, retainedIsolation, outside, physicsRays;
        }

        private static void Save(Metrics metrics) => Save(metrics, "flight-" + metrics.yaw.ToString("0.000", CultureInfo.InvariantCulture)
            + "-rise-" + metrics.rise.ToString("0.00", CultureInfo.InvariantCulture)
            + "-phase-" + metrics.gridShift.x.ToString("0.000", CultureInfo.InvariantCulture) + "-" + metrics.gridShift.y.ToString("0.000", CultureInfo.InvariantCulture)
            + "-slab-" + metrics.landingThickness.ToString("0.00", CultureInfo.InvariantCulture));

        private static void Save(object metrics, string name)
        {
            string json = JsonUtility.ToJson(metrics, true);
            TestContext.WriteLine(json);
            string destination = Environment.GetEnvironmentVariable("MESHLAB_STAIR_METRICS_DIR");
            if (string.IsNullOrWhiteSpace(destination))
                return;
            Directory.CreateDirectory(destination);
            File.WriteAllText(Path.Combine(destination, name + ".json"), json);
        }
    }
}
