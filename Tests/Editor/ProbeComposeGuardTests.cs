using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    // Managed acceptance-policy tests; no scene, native tetrahedralizer or physics simulation is substituted here.
    public sealed class ProbeComposeGuardTests
    {
        private static ProbeOutdoorOptimizer.Place Point(float leak, float sun = 0f, float sky = 0f, bool capsule = false) =>
            new ProbeOutdoorOptimizer.Place
            {
                position = new Vector3(-32f, 9f, -87f), inside = true, leak = leak, sunError = sun, skyError = sky,
                score = Math.Max(leak / .1f, Math.Max(sun / .25f, sky / .15f)), leakOnly = capsule,
            };

        // A trial harms a point by both measures (since the trial before it and since the round's start): the trial goes back
        // either way; with the trace on both comparisons are recorded, each with its own Before; with it off, the fresh one.
        [Test]
        public void TheTraceRecordsTheRoundStartComparisonBesideTheFreshOne()
        {
            var point = Point(.3f);
            var fresh = new Dictionary<ProbeOutdoorOptimizer.Place, ProbeComposeState> { [point] = new ProbeComposeState(Point(.05f)) };
            var roundStart = new Dictionary<ProbeOutdoorOptimizer.Place, ProbeComposeState> { [point] = new ProbeComposeState(Point(.02f)) };
            var settings = new ProbeOutdoorSettings();

            var traced = ProbeComposeGuard.Changes(fresh, settings, true, roundStart);
            Assert.AreEqual(2, traced.Count);
            Assert.AreEqual(ProbeComposeChange.FreshBaseline, traced[0].Baseline);
            Assert.AreEqual(.05f, traced[0].Before.Leak, 1e-6f);
            Assert.AreEqual(ProbeComposeChange.RoundStartBaseline, traced[1].Baseline);
            Assert.AreEqual(.02f, traced[1].Before.Leak, 1e-6f);

            var plain = ProbeComposeGuard.Changes(fresh, settings, false, roundStart);
            Assert.AreEqual(1, plain.Count, "the acceptance rule is the same: one harm is enough");
            Assert.AreEqual(ProbeComposeChange.FreshBaseline, plain[0].Baseline);

            // Harmless since the trial before, harmful since the round's start: recorded with the round's Before either way.
            var undone = new Dictionary<ProbeOutdoorOptimizer.Place, ProbeComposeState> { [point] = new ProbeComposeState(Point(.3f)) };
            var late = ProbeComposeGuard.Changes(undone, settings, false, roundStart);
            Assert.AreEqual(1, late.Count);
            Assert.AreEqual(ProbeComposeChange.RoundStartBaseline, late[0].Baseline);
        }

        [Test]
        public void NewLeakCannotHideBehindAnImprovingSkyError()
        {
            var before = new ProbeComposeState(Point(.09f, sky: .3f));
            var after = new ProbeComposeState(Point(.12f, sky: .27f));
            Assert.Less(after.Score, before.Score, "negative control: the old maximum-score guard accepts this change");
            Assert.AreEqual(ProbeComposeHarms.Leak, ProbeComposeGuard.Harm(before, after, new ProbeOutdoorSettings()));
        }

        [Test]
        public void NewSunFailureCannotHideBehindAnImprovingLeak()
        {
            var before = new ProbeComposeState(Point(.3f, sun: .2f));
            var after = new ProbeComposeState(Point(.27f, sun: .3f));
            Assert.Less(after.Score, before.Score);
            Assert.AreEqual(ProbeComposeHarms.Sun, ProbeComposeGuard.Harm(before, after, new ProbeOutdoorSettings()));
        }

        [Test]
        public void NewSkyFailureCannotHideBehindAnImprovingSunError()
        {
            var before = new ProbeComposeState(Point(.02f, sun: .75f, sky: .1f));
            var after = new ProbeComposeState(Point(.02f, sun: .65f, sky: .2f));
            Assert.Less(after.Score, before.Score);
            Assert.AreEqual(ProbeComposeHarms.Sky, ProbeComposeGuard.Harm(before, after, new ProbeOutdoorSettings()));
        }

        [TestCase(.125f, (int)ProbeComposeHarms.None)]
        [TestCase(.14f, (int)ProbeComposeHarms.Leak)]
        public void ExistingLeakKeepsTheNormalizedPruneWorsenAllowance(float afterLeak, int expected)
        {
            var settings = new ProbeOutdoorSettings();
            Assert.AreEqual(.1f, settings.PruneWorsen);
            Assert.AreEqual((ProbeComposeHarms)expected, ProbeComposeGuard.Harm(new ProbeComposeState(Point(.12f)), new ProbeComposeState(Point(afterLeak)), settings));
        }

        [TestCase(false, .10009f, (int)ProbeComposeHarms.None)]
        [TestCase(false, .10011f, (int)ProbeComposeHarms.Leak)]
        [TestCase(true, .10009f, (int)ProbeComposeHarms.Leak)]
        [TestCase(true, .1f, (int)ProbeComposeHarms.None)]
        public void CapsuleClassificationMatchesTheRoomReportWithoutRelaxingOrdinaryChecks(bool capsule, float leak, int expected)
        {
            Assert.AreEqual((ProbeComposeHarms)expected, ProbeComposeGuard.Harm(new ProbeComposeState(Point(.09f, capsule: capsule)),
                new ProbeComposeState(Point(leak, capsule: capsule)), new ProbeOutdoorSettings()));
        }

        [Test]
        public void CapsuleCheckDoesNotInventSunOrSkyRequirements()
        {
            Assert.AreEqual(ProbeComposeHarms.None, ProbeComposeGuard.Harm(new ProbeComposeState(Point(.05f, capsule: true)),
                new ProbeComposeState(Point(.05f, sun: 1f, sky: 1f, capsule: true)), new ProbeOutdoorSettings()));
        }

        [Test]
        public void ReceiverCheckProtectsLeakageWithoutCheckingItsLighting()
        {
            var point = Point(.05f);
            point.user = "vehicle";
            var before = new ProbeComposeState(point);
            point.sunError = point.skyError = 1f;
            Assert.AreEqual(ProbeComposeHarms.None, ProbeComposeGuard.Harm(before, new ProbeComposeState(point), new ProbeOutdoorSettings()));
            point.leak = .2f;
            Assert.AreEqual(ProbeComposeHarms.Leak, ProbeComposeGuard.Harm(before, new ProbeComposeState(point), new ProbeOutdoorSettings()));
        }

        [Test]
        public void LeavingTheHullIsHarmEvenWithAnOldPassingScore()
        {
            var point = Point(.05f);
            var before = new ProbeComposeState(point);
            point.inside = false;
            Assert.AreEqual(ProbeComposeHarms.Coverage, ProbeComposeGuard.Harm(before, new ProbeComposeState(point), new ProbeOutdoorSettings()));
            var outside = new ProbeComposeState(point);
            point.inside = true;
            point.leak = .5f;
            Assert.AreEqual(ProbeComposeHarms.None, ProbeComposeGuard.Harm(outside, new ProbeComposeState(point), new ProbeOutdoorSettings()),
                "new coverage is not rejected for a nonexistent old measurement");
        }

        [TestCase(float.NaN)]
        [TestCase(float.PositiveInfinity)]
        public void InvalidNewMeasurementIsNeverAccepted(float invalid)
        {
            Assert.AreEqual(ProbeComposeHarms.Leak, ProbeComposeGuard.Harm(new ProbeComposeState(Point(.05f)),
                new ProbeComposeState(Point(invalid)), new ProbeOutdoorSettings()));
        }

        [Test]
        public void UnattributedHarmTakesBackTheRemainingBatch()
        {
            var point = Point(.05f);
            var before = new ProbeComposeState(point);
            point.leak = .2f;
            var changes = new[] { new ProbeComposeChange(point, before, new ProbeComposeState(point), ProbeComposeHarms.Leak) };
            var a = new ProbeCandidate { position = Vector3.right };
            var b = new ProbeCandidate { position = Vector3.up };
            var kept = new HashSet<ProbeCandidate> { a, b };
            CollectionAssert.AreEquivalent(kept, ProbeComposeGuard.TakeBack(changes, kept, false),
                "missing a new corner is not proof that the changed triangulation is safe");
        }

        [Test]
        public void AttributedHarmRemovesItsCornersUntilThePassLimitRequiresTheWholeBatch()
        {
            var point = Point(.05f);
            var before = new ProbeComposeState(point);
            point.leak = .2f;
            var a = new ProbeCandidate { position = Vector3.right };
            var b = new ProbeCandidate { position = Vector3.up };
            point.corners[0] = a.position;
            var kept = new HashSet<ProbeCandidate> { a, b };
            var changes = new[] { new ProbeComposeChange(point, before, new ProbeComposeState(point), ProbeComposeHarms.Leak) };
            CollectionAssert.AreEquivalent(new[] { a }, ProbeComposeGuard.TakeBack(changes, kept, false));
            CollectionAssert.AreEquivalent(kept, ProbeComposeGuard.TakeBack(changes, kept, true));
            Assert.IsEmpty(ProbeComposeGuard.TakeBack(Array.Empty<ProbeComposeChange>(), kept, true));
        }

        [Test]
        public void DiagnosticOwnsItsBeforeCornersAndNamesTheActualChannelAndPoint()
        {
            var point = Point(.09f, sky: .3f, capsule: true);
            point.zone = "Corridor";
            point.corners[0] = Vector3.one;
            var before = new ProbeComposeState(point, true);
            point.corners[0] = Vector3.up;
            point.leak = .12f;
            var changes = ProbeComposeGuard.Changes(new Dictionary<ProbeOutdoorOptimizer.Place, ProbeComposeState> { [point] = before },
                new ProbeOutdoorSettings(), true);
            Assert.AreEqual(1, changes.Count);
            var diagnostic = ProbeComposePointDiagnostic.Of(changes[0]);
            Assert.AreEqual("Leak", diagnostic.cause);
            Assert.AreEqual("room-capsule", diagnostic.kind);
            Assert.AreEqual("Corridor", diagnostic.zone);
            Assert.AreEqual(point.position, diagnostic.position);
            Assert.AreEqual(Vector3.one, diagnostic.cornersBefore[0]);
            Assert.AreEqual(Vector3.up, diagnostic.cornersAfter[0]);
            Assert.AreEqual("0.09", diagnostic.leakBefore);
            Assert.AreEqual("0.12", diagnostic.leakAfter);
            StringAssert.Contains("Corridor", changes[0].Describe());
        }

        [Test]
        public void IndividualRetriesCannotAccumulatePastTheRejectedRoundsAllowance()
        {
            var point = Point(.2f);
            var settings = new ProbeOutdoorSettings();
            var round = new Dictionary<ProbeOutdoorOptimizer.Place, ProbeComposeState> { [point] = new ProbeComposeState(point) };
            point.leak = .209f;
            Assert.IsEmpty(ProbeComposeGuard.Changes(round, settings, false));
            var retained = new Dictionary<ProbeOutdoorOptimizer.Place, ProbeComposeState> { [point] = new ProbeComposeState(point) };
            point.leak = .218f;
            Assert.IsEmpty(ProbeComposeGuard.Changes(retained, settings, false), "negative control: each isolated step is within PruneWorsen");
            var changes = ProbeComposeGuard.Changes(retained, settings, false, round);
            Assert.AreEqual(1, changes.Count, "the cumulative trial still violates the original round's guard");
            Assert.AreEqual(.2f, changes[0].Before.Leak);
            Assert.AreEqual(ProbeComposeHarms.Leak, changes[0].Harm);
        }

        [Test]
        public void APointFixedDuringReplayIsProtectedByTheFreshBaselineToo()
        {
            var point = Point(.2f);
            var round = new Dictionary<ProbeOutdoorOptimizer.Place, ProbeComposeState> { [point] = new ProbeComposeState(point) };
            point.leak = .09f;
            var retained = new Dictionary<ProbeOutdoorOptimizer.Place, ProbeComposeState> { [point] = new ProbeComposeState(point) };
            point.leak = .12f;
            var changes = ProbeComposeGuard.Changes(retained, new ProbeOutdoorSettings(), false, round);
            Assert.AreEqual(1, changes.Count);
            Assert.AreEqual(.09f, changes[0].Before.Leak, "a newly clean point cannot fail again even below the original error");
        }

        // The room capsule centres are fixed points (they never move); the zone diagnostic counts them before and after by the
        // leak threshold exactly (a leak at .10009 over a .1 tolerance leaks).
        [Test]
        public void ZoneDiagnosticCountsTheFixedCapsuleCentresByTheExactLeakThreshold()
        {
            var west = Point(.10009f, capsule: true);
            west.zone = "WestStairs";
            var corridor = Point(.05f, capsule: true);
            corridor.position += Vector3.right;
            corridor.zone = "Corridor";
            var staircase = Point(0f, capsule: true);
            staircase.zone = "Staircase";
            staircase.inside = false;
            var points = new[] { west, corridor, staircase };
            var before = new Dictionary<ProbeOutdoorOptimizer.Place, ProbeComposeState>();
            foreach (var point in points)
                before.Add(point, new ProbeComposeState(point));
            west.leak = .09f;
            var zones = ProbeComposeZoneDiagnostic.Compare(points, before, .1f);
            CollectionAssert.AreEqual(new[] { "Corridor", "Staircase", "WestStairs" }, Array.ConvertAll(zones, zone => zone.zone));
            Assert.AreEqual(1, zones[2].leakingBefore);
            Assert.AreEqual(0, zones[2].leakingAfter);
            CollectionAssert.AreEqual(new[] { west.position }, zones[2].leakingPointsBefore);
            Assert.IsEmpty(zones[2].leakingPointsAfter);
            Assert.AreEqual(1, zones[1].outsideBefore);
            Assert.AreEqual(1, zones[1].outsideAfter);
            Assert.AreEqual(0, zones[0].leakingBefore);
        }
    }
}
