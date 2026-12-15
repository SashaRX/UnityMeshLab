using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    // Procedural fixtures, not a capture of Level_Plan or of its seven WestStairs points. All layouts use Unity's actual
    // tetrahedralization. The capsule points are fixed before Compose, not regenerated around the supports it chooses.
    public sealed class ProbeComposeGeometryTests
    {
        private sealed class Fixture
        {
            public ProbeTestGeometry Scene;
            public ProbeGeometryIndex Geometry;
            public ProbeBox Region, Room;
            public readonly List<Vector3> Rooms = new List<Vector3>();
            public readonly List<Vector3> Open = new List<Vector3>();
            public readonly List<ProbeUsePoint> Capsules = new List<ProbeUsePoint>();
        }

        private sealed class Result
        {
            public ProbeOutdoorOptimizer Optimizer;
            public List<ProbeCandidate> Candidates;
            public Vector3[] Probes;
            public ProbeInfluence[] Capsules;
        }

        [TestCase("slab landing")]
        [TestCase("corridor")]
        [TestCase("staircase")]
        public void ComposePreservesFixedCapsuleChecksIndividuallyAndInGroups(string shape)
        {
            var fixture = MakeFixture(shape);
            var settings = new ProbeOutdoorSettings { SunDirection = ProbeCornerTests.Sun };
            Assert.AreEqual(.1f, settings.LeakTolerance, "the leakage acceptance threshold is unchanged");
            Assert.AreEqual(64, settings.ComposeRounds, "the deliberate round guard is unchanged");
            Assert.Greater(fixture.Capsules.Count, 20, "the independent capsule route must not be empty");
            Assert.IsTrue(fixture.Capsules.All(point => fixture.Geometry.IsFree(point.position, settings.MinClearance)),
                "all capsule samples stand in free space");

            var baseline = Run(fixture, settings, false, 48);
            var grouped = Run(fixture, settings, true, 48);
            var individual = Run(fixture, settings, true, 1);
            var trace = new List<ProbeComposeDiagnostic>();
            var repeated = Run(fixture, settings, true, 48, trace);
            float tolerance = settings.LeakTolerance;
            int beforeLeaking = baseline.Capsules.Count(point => point.BlockedWeight > tolerance);
            Assert.Greater(beforeLeaking, 0, "a positive control: the seeded probes leak through this fixture's geometry");
            Assert.AreEqual(0, baseline.Optimizer.Supports, "Compose disabled");
            Assert.AreEqual(-1, baseline.Optimizer.RoomPointsBadFirst, "Compose disabled does not sample support sites");
            CollectionAssert.AreEqual(fixture.Open, baseline.Probes, "the baseline is the same seeded layout");

            foreach (var (mode, result) in new[] { ("grouped", grouped), ("individual", individual) })
            {
                Assert.Greater(result.Optimizer.RoomPointsBadFirst, 0, $"{shape}, {mode}: Compose must see a defect");
                Assert.IsTrue(result.Candidates.Any(candidate => candidate.reason.StartsWith(ProbeOutdoorOptimizer.ComposePrefix)),
                    $"{shape}, {mode}: at least one support must actually be tested");
                Assert.AreEqual(fixture.Capsules.Count, result.Optimizer.ComposeChecks.Count,
                    "the independent capsule checks reach the production Compose guard");
                Assert.AreEqual(result.Optimizer.Supports,
                    result.Candidates.Count(candidate => candidate.status == ProbeCandidateStatus.Accepted
                        && candidate.reason.StartsWith(ProbeOutdoorOptimizer.ComposePrefix)), "kept support accounting");
                CollectionAssert.AreEqual(fixture.Open, result.Probes.Take(fixture.Open.Count), "existing probes are not moved or removed");
                AssertCapsulesSafe(shape + ", " + mode, baseline.Capsules, result.Capsules, tolerance);
                TestContext.WriteLine($"{shape}, {mode}: fixed capsule points {fixture.Capsules.Count}, leaking {beforeLeaking} -> "
                    + $"{result.Capsules.Count(point => point.BlockedWeight > tolerance)}; supports kept {result.Optimizer.Supports}, "
                    + $"taken back {result.Optimizer.SupportsTakenBack}; room points failing {result.Optimizer.RoomPointsBadFirst} -> "
                    + $"{result.Optimizer.Curve.Last().RoomPointsBad}");
            }

            CollectionAssert.AreEqual(grouped.Probes, repeated.Probes,
                "enabling trace must keep the same accepted positions in the same order");
            CollectionAssert.AreEqual(grouped.Capsules.Select(point => point.BlockedWeight), repeated.Capsules.Select(point => point.BlockedWeight),
                "enabling trace must keep the independently measured leakage");
            Assert.AreEqual(grouped.Optimizer.ComposeMeasurements, repeated.Optimizer.ComposeMeasurements, "trace adds no measurement");
            AssertTrace(repeated.Optimizer, trace);
            AssertZones(fixture, baseline.Capsules, repeated.Capsules, trace, tolerance);
            CollectionAssert.AreEqual(fixture.Capsules.Select(point => point.position), grouped.Optimizer.ComposeChecks.Select(point => point.position),
                "the guard keeps the original sample coordinates");
        }

        [Test]
        public void OneRoundCapReturnsOnlyValidatedSupports()
        {
            var fixture = MakeFixture("slab landing");
            var settings = new ProbeOutdoorSettings { SunDirection = ProbeCornerTests.Sun, ComposeRounds = 1 };
            var baseline = Run(fixture, settings, false, 48);
            var trace = new List<ProbeComposeDiagnostic>();
            var capped = Run(fixture, settings, true, 48, trace);
            Assert.AreEqual(1, capped.Optimizer.ComposeRoundsRun, "the fixture must actually reach the only permitted round");
            Assert.IsTrue(trace.Any(record => record.mode == "site" && record.outcome == "selected"), "the capped run must propose supports");
            Assert.IsTrue(trace.All(record => record.round <= 1), "neither a retry nor a new wall may start a second round");
            var final = capped.Optimizer.Curve.Last();
            Assert.AreEqual(final.RoomPointsBad == 0 ? "all-room-points-pass" : "round-limit", capped.Optimizer.ComposeStopReason);
            Assert.AreEqual(capped.Optimizer.ComposeStopReason, trace.Last().reason, "the trace names why the run stopped");
            foreach (var support in capped.Candidates.Skip(fixture.Open.Count).Where(candidate => candidate.status == ProbeCandidateStatus.Accepted))
                Assert.IsTrue(trace.Any(record => (record.mode == "batch" || record.mode == "individual")
                    && record.outcome == "kept" && record.support == support.position && record.regressionCount == 0 && record.badAfter < record.badBefore),
                    $"{support.position}: reaching the cap cannot leave an unvalidated support accepted");
            AssertCapsulesSafe("one-round cap", baseline.Capsules, capped.Capsules, settings.LeakTolerance);
            Assert.AreEqual(capped.Capsules.Count(point => point.BlockedWeight > settings.LeakTolerance), final.RoomCapsulesLeaking,
                "the guard and independent report count the same capsule leaks at the exact tolerance");
            AssertTrace(capped.Optimizer, trace);
            AssertZones(fixture, baseline.Capsules, capped.Capsules, trace, settings.LeakTolerance);
        }

        [TestCase("cancel")]
        [TestCase("dispose")]
        [TestCase("throw")]
        public void AnInterruptedTrialRejectsPendingSupportsAndPreservesAcceptedInput(string interruption)
        {
            var fixture = MakeFixture("slab landing");
            // A support retained by an earlier calculation is already part of the input. Cleanup must target only this
            // trial's additions, not everything whose reason starts with ComposePrefix.
            fixture.Open.Add(fixture.Rooms[0] + Vector3.forward * .45f);
            int originalPointCount = fixture.Open.Concat(fixture.Rooms).Distinct().Count();
            using var cancellation = new CancellationTokenSource();
            bool interrupted = false;
            void Tetrahedralize(Vector3[] positions, out int[] indices, out Vector3[] output)
            {
                if (positions.Length > originalPointCount)
                {
                    interrupted = true;
                    if (interruption == "throw")
                        throw new InvalidOperationException("Injected trial tetrahedralization failure");
                    if (interruption == "cancel")
                        cancellation.Cancel();
                }
                UnityEditor.Lightmapping.Tetrahedralize(positions, out indices, out output);
            }

            var settings = new ProbeOutdoorSettings { SunDirection = ProbeCornerTests.Sun };
            var trace = new List<ProbeComposeDiagnostic>();
            var result = Prepare(fixture, settings, true, 48, trace, cancellation.Token, Tetrahedralize);
            var original = result.Candidates.ToArray();
            var originalPositions = original.Select(candidate => candidate.position).ToArray();
            original.Last().reason = ProbeOutdoorOptimizer.ComposePrefix + "previously accepted input";
            using (var steps = result.Optimizer.Compose(result.Candidates).GetEnumerator())
            {
                if (interruption == "dispose")
                {
                    bool pending = false;
                    while (steps.MoveNext())
                        if (result.Candidates.Count > original.Length)
                        {
                            pending = true;
                            break;
                        }
                    Assert.IsTrue(pending, "dispose must happen at the pending-trial checkpoint, not before placement or after completion");
                    Assert.IsTrue(result.Candidates.Skip(original.Length).Any(candidate => candidate.status == ProbeCandidateStatus.Accepted));
                    Assert.IsFalse(trace.Any(record => record.outcome == "kept"), "the new batch has not been validated");
                }
                else if (interruption == "cancel")
                    Assert.Catch<OperationCanceledException>(() => { while (steps.MoveNext()) { } });
                else
                {
                    var error = Assert.Throws<InvalidOperationException>(() => { while (steps.MoveNext()) { } });
                    Assert.AreEqual("Injected trial tetrahedralization failure", error.Message);
                }
            }

            Assert.AreEqual(interruption != "dispose", interrupted, "cancellation/failure reaches the trial's real tetrahedralization wrapper");
            Assert.Greater(result.Candidates.Count, original.Length, "the interruption must leave rejected trial candidates to inspect");
            Assert.IsTrue(result.Candidates.Skip(original.Length).All(candidate => candidate.status == ProbeCandidateStatus.Rejected
                && candidate.check.Contains("validation did not finish")), "no unvalidated addition remains accepted");
            Assert.IsTrue(original.All(candidate => candidate.status == ProbeCandidateStatus.Accepted), "all earlier seeds and the accepted input support survive");
            CollectionAssert.AreEqual(originalPositions, result.Candidates.Where(candidate => candidate.status == ProbeCandidateStatus.Accepted)
                .Select(candidate => candidate.position), "cleanup preserves the complete accepted input, position for position");
        }

        [TestCase(false)]
        [TestCase(true)]
        public void CapsuleChecksUseTheSameFixedDoorLeafAsTheRoomReport(bool opens)
        {
            var fixture = MakeFixture("corridor");
            const string leafGroup = "CorridorDoorLeaf";
            int leaf = fixture.Scene.Source("corridor", false, leafGroup, 2.3f, .06f);
            fixture.Scene.Sources[leaf].opens = opens;
            fixture.Scene.Sources[leaf].moves = opens;
            fixture.Scene.Box(new Vector3(.4f, 0f, 4.97f), new Vector3(1.6f, 2.3f, 5.03f), leaf);
            fixture.Geometry = fixture.Scene.Build();
            // Exactly one tetrahedron across the doorway. Every probe is inside the corridor, so a roof or side-wall leak
            // cannot hide a wrong decision about the furniture leaf. The two samples are known interior barycentric points.
            var a = new Vector3(.6f, .6f, 3.5f);
            var b = new Vector3(1.4f, .7f, 3.6f);
            var c = new Vector3(.7f, 2f, 3.6f);
            var d = new Vector3(1f, 1.3f, 6.5f);
            fixture.Open.Clear();
            fixture.Open.AddRange(new[] { a, b, c });
            fixture.Rooms.Clear();
            fixture.Rooms.Add(d);
            fixture.Capsules.Clear();
            fixture.Capsules.Add(new ProbeUsePoint { position = (a + b + c + d) * .25f, zone = "corridor before leaf" });
            fixture.Capsules.Add(new ProbeUsePoint { position = (a + b + c) * .1f + d * .7f, zone = "corridor after leaf" });
            var settings = new ProbeOutdoorSettings { SunDirection = ProbeCornerTests.Sun, MaxProbes = fixture.Open.Count };
            var trace = new List<ProbeComposeDiagnostic>();
            var leaves = new[] { leafGroup };
            var result = Prepare(fixture, settings, true, 48, trace, roomDoorLeaves: leaves);
            foreach (string _ in result.Optimizer.Compose(result.Candidates)) { }
            Assert.Greater(result.Optimizer.RoomPoints.Count, 0, "Compose actually reaches its measurement stage");
            Assert.AreEqual(0, result.Optimizer.ComposeRoundsRun, "the exhausted probe budget prevents all support placement");
            CollectionAssert.AreEqual(fixture.Open, result.Candidates.Select(candidate => candidate.position));

            var all = fixture.Open.Concat(fixture.Rooms).ToArray();
            var independent = Measure(fixture.Scene, fixture.Geometry, all, fixture.Capsules.Select(point => point.position),
                source => fixture.Scene.Sources[source].architecture || (source == leaf && !opens));
            var report = ProbeLayout.MeasureAt(fixture.Capsules, fixture.Geometry, fixture.Scene.Sources, leaves,
                all.Select(point => new ProbeCandidate { position = point, status = ProbeCandidateStatus.Accepted }).ToList(),
                new ProbeLayoutSettings { LeakThreshold = settings.LeakTolerance, GlassIsolates = settings.GlassIsolates }, UnityEditor.Lightmapping.Tetrahedralize);
            Assert.AreEqual(opens ? 0 : fixture.Capsules.Count, report.Leaking, "only a fixed leaf blocks the doorway's light");
            for (int i = 0; i < fixture.Capsules.Count; i++)
            {
                var actual = result.Optimizer.ComposeChecks[i];
                Assert.IsTrue(actual.inside && report.Points[i].inside && independent[i].Inside, "all three readers cover the same sample");
                Assert.AreEqual(independent[i].BlockedWeight, report.Points[i].leak, 1e-5f, "the independent reader agrees with the final room report");
                Assert.AreEqual(report.Points[i].leak, actual.leak, 1e-5f, "the Compose guard cannot omit the report's fixed furniture barrier");
                Assert.AreEqual(opens ? 0f : i == 0 ? .25f : .3f, actual.leak, 1e-4f, "the known weights of the probes across the leaf");
            }
            AssertZones(fixture, independent, independent, trace, settings.LeakTolerance);
        }

        // The geometry the one-by-one replay rests on, measured by the influences alone (not through ValidateCompose): both
        // supports occur in the victim's changed tetrahedron, but only A harms it, so taking both back from their common
        // tetrahedron would discard safe B. These coordinates are a synthetic geometric counterexample, not scene data.
        [Test]
        public void InASharedTetrahedronOnlyOneOfTwoSupportsHarmsTheNeighbour()
        {
            var scene = new ProbeTestGeometry(Matrix4x4.identity);
            int slab = scene.Source("SyntheticSlab", true, "Slab", 40f, .3f);
            scene.Box(new Vector3(-20f, 0f, -20f), new Vector3(20f, .3f, 20f), slab);
            var geometry = scene.Build();
            var probes = new[]
            {
                new Vector3(3.6f, 1.7f, -1.1f), new Vector3(-.8f, -2.6f, -1.6f), new Vector3(-1.8f, -.4f, -1.3f),
                new Vector3(1.7f, .7f, 2.4f), new Vector3(2.9f, -1.8f, -1.4f), new Vector3(2.2f, .7f, -4.7f),
                new Vector3(-6f, 3f, 6f),
            };
            var a = new Vector3(-.7f, -1.3f, -1.9f);
            var b = new Vector3(-1.3f, -.5f, .8f);
            var victim = new Vector3(.3f, -.8f, -1.4f);
            var points = new[] { a, b, victim };
            var before = Measure(scene, geometry, probes, points);
            var onlyA = Measure(scene, geometry, probes.Concat(new[] { a }), points);
            var onlyB = Measure(scene, geometry, probes.Concat(new[] { b }), points);
            var both = Measure(scene, geometry, probes.Concat(new[] { a, b }), points);
            float tolerance = new ProbeOutdoorSettings().LeakTolerance;

            Assert.IsTrue(before.Concat(onlyA).Concat(onlyB).Concat(both).All(point => point.Inside), "all samples stay in the hull");
            Assert.Greater(before[0].BlockedWeight, tolerance, "support A is offered for a real leak");
            Assert.Greater(before[1].BlockedWeight, tolerance, "support B is offered for a real leak");
            Assert.LessOrEqual(before[2].BlockedWeight, tolerance, "the neighbouring point initially passes");
            Assert.LessOrEqual(onlyA[0].BlockedWeight, tolerance, "A fixes its own sample");
            Assert.LessOrEqual(onlyB[1].BlockedWeight, tolerance, "B fixes its own sample");
            Assert.Greater(onlyA[2].BlockedWeight, tolerance, "A makes the neighbour fail");
            Assert.LessOrEqual(onlyB[2].BlockedWeight, tolerance, "B alone leaves the neighbour passing");
            Assert.LessOrEqual(onlyB[0].BlockedWeight, before[0].BlockedWeight + 1e-4f, "B does not worsen A's existing leak");
            Assert.Greater(both[2].BlockedWeight, tolerance, "the pair makes the neighbour fail");
            Assert.Less(both.Count(point => point.BlockedWeight > tolerance), before.Count(point => point.BlockedWeight > tolerance),
                "a smaller total failing count does not excuse the newly failing neighbour");
            Assert.IsTrue(both[2].Corners.Any(corner => corner.position == a && corner.weight > 1e-4f));
            Assert.IsTrue(both[2].Corners.Any(corner => corner.position == b && corner.weight > 1e-4f),
                "safe B shares the harmed tetrahedron, so membership alone does not prove that B must be rejected");
            TestContext.WriteLine($"Synthetic slab neighbour: baseline {before[2].BlockedWeight:0.000000}, A {onlyA[2].BlockedWeight:0.000000}, "
                + $"B {onlyB[2].BlockedWeight:0.000000}, A+B {both[2].BlockedWeight:0.000000}");
        }

        private static Result Run(Fixture fixture, ProbeOutdoorSettings common, bool compose, int batchSize, List<ProbeComposeDiagnostic> trace = null)
        {
            var result = Prepare(fixture, common, compose, batchSize, trace);
            foreach (string _ in result.Optimizer.Compose(result.Candidates)) { }
            result.Probes = result.Candidates.Where(candidate => candidate.status == ProbeCandidateStatus.Accepted).Select(candidate => candidate.position).ToArray();
            result.Capsules = Measure(fixture.Scene, fixture.Geometry, result.Probes.Concat(fixture.Rooms), fixture.Capsules.Select(point => point.position));
            return result;
        }

        private static Result Prepare(Fixture fixture, ProbeOutdoorSettings common, bool compose, int batchSize,
            List<ProbeComposeDiagnostic> trace = null, CancellationToken cancel = default, ProbeLayout.Tetrahedralizer tetrahedralize = null,
            IEnumerable<string> roomDoorLeaves = null)
        {
            var settings = common.Copy();
            settings.Compose = compose;
            var surface = ProbeOutdoorSurface.Build(fixture.Geometry, fixture.Region, null, new[] { (ProbeTurnedBox)fixture.Room }, settings,
                cancel);
            var optimizer = new ProbeOutdoorOptimizer(surface, fixture.Geometry, fixture.Scene.Sources, settings,
                tetrahedralize ?? new ProbeLayout.Tetrahedralizer(UnityEditor.Lightmapping.Tetrahedralize), fixture.Rooms, cancel,
                roomUsePoints: fixture.Capsules, roomDoorLeaves: roomDoorLeaves)
            { ComposeBatchSize = batchSize, ComposeTrace = trace == null ? null : new Action<ProbeComposeDiagnostic>(trace.Add) };
            var candidates = fixture.Open.Select(point => new ProbeCandidate
            {
                position = point, found = point, status = ProbeCandidateStatus.Accepted, purpose = ProbeCandidatePurpose.OutdoorLow, reason = "Seed",
            }).ToList();
            return new Result { Optimizer = optimizer, Candidates = candidates };
        }

        private static void AssertTrace(ProbeOutdoorOptimizer optimizer, List<ProbeComposeDiagnostic> trace)
        {
            Assert.IsNotEmpty(trace, "trace is exercised");
            Assert.IsTrue(trace.Any(record => record.mode == "site" && record.outcome == "selected"), "trace records actual support positions");
            Assert.IsTrue(trace.Any(record => record.mode == "batch"), "trace records actual measured trials");
            Assert.AreEqual("compose", trace.Last().mode);
            Assert.AreEqual("finished", trace.Last().outcome);
            Assert.AreEqual(optimizer.SupportsBatchRejected, trace.Count(record => record.mode == "batch" && record.outcome == "rejected"));
            Assert.AreEqual(optimizer.SupportsIsolatedRetried, trace.Count(record => record.mode == "individual"));
            Assert.AreEqual(optimizer.SupportsIsolatedKept, trace.Count(record => record.mode == "individual" && record.outcome == "kept"));
            if (trace.Any(record => record.mode == "batch" && record.outcome == "rejected" && record.batchSize > 1))
                Assert.Greater(optimizer.SupportsIsolatedRetried, 0, "a rejected group is actually compared against individual placement");
            foreach (var record in trace)
            {
                Assert.IsFalse(string.IsNullOrEmpty(record.reason), "every outcome has an explicit reason");
                Assert.AreEqual(record.regressionCount, record.points.Length, "the harm count matches the captured details");
                if (record.outcome == "kept")
                {
                    Assert.AreEqual(0, record.regressionCount, "kept trials have no harmful point");
                    Assert.Less(record.badAfter, record.badBefore, "kept trials provide measured improvement");
                }
                if (record.mode == "individual")
                {
                    Assert.AreEqual(1, record.batchSize);
                    Assert.IsTrue(trace.Any(batch => batch.mode == "batch" && batch.outcome == "rejected" && batch.round == record.round
                        && batch.support == record.support), "each isolated trial corresponds to a recorded batch rejection");
                }
                foreach (var point in record.points)
                {
                    Assert.IsFalse(string.IsNullOrEmpty(point.cause));
                    Assert.AreEqual(point.insideBefore ? 4 : 0, point.cornersBefore.Length, "baseline tetrahedron copied before the next trial");
                    Assert.AreEqual(point.insideAfter ? 4 : 0, point.cornersAfter.Length, "trial tetrahedron copied before rollback");
                    if (point.insideBefore) Assert.IsNotNull(point.leakBefore);
                    if (point.insideAfter) Assert.IsNotNull(point.leakAfter);
                }
            }
        }

        private static ProbeInfluence[] Measure(ProbeTestGeometry scene, ProbeGeometryIndex geometry, IEnumerable<Vector3> probes,
            IEnumerable<Vector3> points, Func<int, bool> barrier = null)
        {
            var all = probes.Select(point => new ProbeCandidate { position = point, status = ProbeCandidateStatus.Accepted }).ToList();
            var hull = ProbeLayout.Hull.Build(all, UnityEditor.Lightmapping.Tetrahedralize);
            barrier ??= source => scene.Sources[source].architecture;
            return points.Select(point => ProbeInfluence.Of(point, hull, geometry, barrier)).ToArray();
        }

        private static void AssertZones(Fixture fixture, ProbeInfluence[] before, ProbeInfluence[] after,
            List<ProbeComposeDiagnostic> trace, float tolerance)
        {
            var finished = trace.Last(record => record.mode == "compose" && record.outcome == "finished");
            var groups = fixture.Capsules.Select((point, index) => (point, index)).GroupBy(entry => entry.point.zone).ToList();
            CollectionAssert.AreEquivalent(groups.Select(group => group.Key), finished.zones.Select(zone => zone.zone), "all sampled zones are reported");
            foreach (var group in groups)
            {
                var zone = finished.zones.Single(item => item.zone == group.Key);
                var indices = group.Select(entry => entry.index).ToArray();
                var was = indices.Where(i => before[i].Inside && before[i].BlockedWeight > tolerance).Select(i => before[i].Point).ToArray();
                var now = indices.Where(i => after[i].Inside && after[i].BlockedWeight > tolerance).Select(i => after[i].Point).ToArray();
                Assert.AreEqual(indices.Length, zone.samples, group.Key + ": exact sample count");
                Assert.AreEqual(indices.Count(i => !before[i].Inside), zone.outsideBefore);
                Assert.AreEqual(indices.Count(i => !after[i].Inside), zone.outsideAfter);
                Assert.AreEqual(was.Length, zone.leakingBefore);
                Assert.AreEqual(now.Length, zone.leakingAfter);
                CollectionAssert.AreEqual(was, zone.leakingPointsBefore, group.Key + ": initial leaking coordinates");
                CollectionAssert.AreEqual(now, zone.leakingPointsAfter, group.Key + ": final leaking coordinates");
            }
        }

        private static void AssertCapsulesSafe(string context, ProbeInfluence[] before, ProbeInfluence[] after, float tolerance)
        {
            Assert.AreEqual(before.Length, after.Length, "identical independent sample set");
            var problems = new List<string>();
            for (int i = 0; i < before.Length; i++)
            {
                Assert.AreEqual(before[i].Point, after[i].Point, "the baseline and trial use the same coordinates");
                Assert.IsTrue(before[i].Inside, $"{context}: baseline capsule {before[i].Point} must be covered");
                if (!after[i].Inside || (before[i].BlockedWeight <= tolerance && after[i].BlockedWeight > tolerance))
                    problems.Add($"{before[i].Point}: inside {before[i].Inside} -> {after[i].Inside}, leak "
                        + $"{before[i].BlockedWeight:0.000000} -> {after[i].BlockedWeight:0.000000}");
            }
            Assert.IsEmpty(problems, context + ":\n" + string.Join("\n", problems.Take(12)));
            Assert.LessOrEqual(after.Count(point => point.BlockedWeight > tolerance), before.Count(point => point.BlockedWeight > tolerance),
                context + ": no increase in leaking capsule centres");
        }

        private static Fixture MakeFixture(string shape)
        {
            float width = shape == "corridor" ? 2f : shape == "staircase" ? 4f : 6f;
            float length = shape == "slab landing" ? 8f : 10f;
            float height = shape == "corridor" ? 2.7f : shape == "staircase" ? 6.2f : 3f;
            var fixture = new Fixture
            {
                Scene = new ProbeTestGeometry(Matrix4x4.identity),
                Region = new ProbeBox(new Vector3(-3f, -.5f, -3f), new Vector3(width + 3f, height + 3f, length + 3f)),
                Room = new ProbeBox(new Vector3(0f, 0f, 0f), new Vector3(width, height, length)),
            };
            var scene = fixture.Scene;
            int shell = scene.Source("Synthetic " + shape, true, "Shell", length, .25f);
            scene.Quad(new Vector3(-4f, 0f, -4f), new Vector3(-4f, 0f, length + 4f), new Vector3(width + 4f, 0f, length + 4f),
                new Vector3(width + 4f, 0f, -4f), shell);
            scene.Box(new Vector3(-.2f, height, -.2f), new Vector3(width + .2f, height + .25f, length + .2f), shell);
            scene.Box(new Vector3(-.2f, 0f, -.2f), new Vector3(0f, height, length + .2f), shell);
            scene.Box(new Vector3(width, 0f, -.2f), new Vector3(width + .2f, height, length + .2f), shell);
            scene.Box(new Vector3(0f, 0f, -.2f), new Vector3(width, height, 0f), shell);
            scene.Box(new Vector3(0f, 0f, length), new Vector3(width, height, length + .2f), shell);

            if (shape == "staircase")
                Staircase(fixture, shell);
            else
            {
                if (shape == "corridor")
                {
                    scene.Box(new Vector3(0f, 0f, 4.9f), new Vector3(.4f, height, 5.1f), shell);
                    scene.Box(new Vector3(1.6f, 0f, 4.9f), new Vector3(2f, height, 5.1f), shell);
                    scene.Box(new Vector3(.4f, 2.3f, 4.9f), new Vector3(1.6f, height, 5.1f), shell);
                }
                foreach (float x in shape == "corridor" ? new[] { .65f, 1.35f } : new[] { 1.8f, 4.2f })
                    foreach (float z in new[] { 2f, length - 2f })
                        foreach (float y in new[] { .65f, height - .65f })
                            fixture.Rooms.Add(new Vector3(x, y, z));
                foreach (float x in shape == "corridor" ? new[] { .55f, 1f, 1.45f } : new[] { .55f, 1.65f, 2.75f, 3.85f, 4.95f, 5.45f })
                    for (float z = .65f; z < length - .5f; z += .65f)
                        foreach (float y in new[] { .75f, 1.35f, 2f })
                            fixture.Capsules.Add(new ProbeUsePoint { position = new Vector3(x, y, z), zone = shape });
            }

            foreach (float x in new[] { -2f, width + 2f })
                foreach (float z in new[] { -2f, length + 2f })
                    foreach (float y in new[] { .35f, height + 1.5f })
                        fixture.Open.Add(new Vector3(x, y, z));
            fixture.Open.Add(new Vector3(width * .55f, height + .8f, length * .53f));
            fixture.Open.Add(new Vector3(width + 1f, height * .55f, length * .44f));
            fixture.Geometry = scene.Build();
            // Clearance is fixed from geometry, before any layout. In the corridor this removes samples grazing a doorway jamb.
            fixture.Capsules.RemoveAll(point => !fixture.Geometry.IsFree(point.position, .25f));
            return fixture;
        }

        private static void Staircase(Fixture fixture, int shell)
        {
            var scene = fixture.Scene;
            scene.Box(new Vector3(0f, 3f, 0f), new Vector3(2.05f, 3.25f, 7.8f), shell);
            for (int step = 0; step < 10; step++)
                scene.Box(new Vector3(2.3f, 0f, 2f + step * .4f), new Vector3(3.8f, (step + 1) * .3f, 2.4f + step * .4f), shell);
            scene.Box(new Vector3(2.3f, 0f, 6f), new Vector3(3.8f, 3f, 9.8f), shell);
            foreach (float x in new[] { .8f, 1.6f })
                foreach (float z in new[] { 1.8f, 6.4f })
                    foreach (float y in new[] { .65f, 2.2f, 3.85f, 5.5f })
                        fixture.Rooms.Add(new Vector3(x, y, z));
            fixture.Rooms.AddRange(new[] { new Vector3(3f, 2.15f, 3.8f), new Vector3(3f, 3.6f, 3.8f),
                new Vector3(3f, 3.6f, 7.2f), new Vector3(3f, 5.2f, 7.2f) });
            foreach (float x in new[] { .65f, 1.35f })
                for (float z = .7f; z < 7.4f; z += .6f)
                    foreach (float y in new[] { .8f, 1.4f, 2.05f, 4.05f, 4.65f, 5.3f })
                        fixture.Capsules.Add(new ProbeUsePoint { position = new Vector3(x, y, z), zone = "staircase landing" });
            for (int step = 0; step < 10; step++)
                foreach (float height in new[] { .8f, 1.4f, 1.9f })
                    fixture.Capsules.Add(new ProbeUsePoint
                    {
                        position = new Vector3(3f, (step + 1) * .3f + height, 2.2f + step * .4f), zone = "staircase flight",
                    });
        }
    }
}
