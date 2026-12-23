using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    // The draft refined from a bake (ProbeBakedRefine): a measurement written by hand (places, who neighbours whom, verdicts),
    // geometry as two functions. No bake, no scene.
    public sealed class ProbeBakedRefineTests
    {
        private readonly List<ProbeDraft> drafts = new List<ProbeDraft>();

        [TearDown]
        public void DestroyDrafts()
        {
            foreach (var draft in drafts)
                UnityEngine.Object.DestroyImmediate(draft);
            drafts.Clear();
        }

        private static readonly Func<Vector3, bool> Nothing = _ => false;
        private static readonly Func<Vector3, Vector3, bool> Open = (from, to) => false;

        // Every probe kept, told with an error of a half; the pairs are neighbours both ways.
        private static ProbeBakedPrediction.Measurement Measurement(Vector3[] positions, params (int a, int b)[] pairs)
        {
            var measurement = new ProbeBakedPrediction.Measurement { neighbours = positions.Select(_ => new List<int>()).ToArray() };
            for (int i = 0; i < positions.Length; i++)
                measurement.probes.Add(new ProbeBakedPrediction.Probe
                {
                    index = i, position = positions[i], light = 1f, error = .5f, verdict = ProbeBakedPrediction.Verdict.Kept,
                });
            foreach (var (a, b) in pairs)
            {
                measurement.neighbours[a].Add(b);
                measurement.neighbours[b].Add(a);
            }
            return measurement;
        }

        private static Dictionary<int, BakedProbeCheck.Darkness> Dark(int index, BakedProbeCheck.Darkness kind = BakedProbeCheck.Darkness.Black) =>
            new Dictionary<int, BakedProbeCheck.Darkness> { [index] = kind };

        // A dark probe at the origin's side, a lit one two metres along x and a lit one three metres along z.
        private static ProbeBakedPrediction.Measurement Corner(params Vector3[] more) =>
            Measurement(new[] { new Vector3(0f, 1f, 0f), new Vector3(2f, 1f, 0f), new Vector3(0f, 1f, 3f) }.Concat(more).ToArray(), (0, 1), (0, 2), (1, 2));

        private ProbeDraft Draft(ProbeBakedPrediction.Measurement measurement)
        {
            var draft = ProbeDraft.Create("Assets/ProbeBakedRefineTests.unity");
            drafts.Add(draft);
            foreach (var probe in measurement.probes)
                draft.probes.Add(new ProbeDraftEntry
                {
                    position = probe.position, generatedAt = probe.position, origin = ProbeDraftOrigin.Generated, zone = "Room " + probe.index,
                });
            return draft;
        }

        private static int[] At(ProbeDraft draft, ProbeBakedPrediction.Measurement measurement) =>
            draft.IndicesAt(measurement.probes.Select(probe => probe.position).ToList());

        [Test]
        public void ADarkProbeInsideGeometryMovesToTheFirstFreePlaceTowardTheNearestLitProbe()
        {
            var measurement = Corner();
            // A model of 0.3 m around the probe.
            var steps = ProbeBakedRefine.PlanDark(measurement, Dark(0), null, place => (place - new Vector3(0f, 1f, 0f)).magnitude < .3f, Open);

            var step = steps.Single();
            Assert.AreEqual(0, step.index);
            Assert.AreEqual(ProbeBakedRefine.DarkAct.Moved, step.act);
            Assert.AreEqual(1, step.toward, "the nearer of the two lit probes");
            Assert.That((step.to - new Vector3(.5f, 1f, 0f)).magnitude, Is.LessThan(1e-4f), "a quarter of a metre on it is still inside the model");
            Assert.AreEqual(BakedProbeCheck.Darkness.Black, step.kind);
        }

        [Test]
        public void TheFirstFreePlaceIsNotTakenWhenTheLitProbeIsNotSeenFromItAndTheNextLitProbeIsTried()
        {
            var measurement = Corner();
            // A wall across x = 1: every place on the way to the first lit probe has it between.
            Func<Vector3, Vector3, bool> wall = (from, to) => (from.x - 1f) * (to.x - 1f) < 0f;

            var step = ProbeBakedRefine.PlanDark(measurement, Dark(0), null, Nothing, wall).Single();

            Assert.AreEqual(ProbeBakedRefine.DarkAct.Moved, step.act);
            Assert.AreEqual(2, step.toward);
            Assert.That((step.to - new Vector3(0f, 1f, .25f)).magnitude, Is.LessThan(1e-4f));
        }

        [Test]
        public void ADarkProbeWithNoPlaceIsTakenOutInsideGeometryAndLeftOutsideIt()
        {
            var measurement = Corner();
            Func<Vector3, Vector3, bool> closed = (from, to) => true;

            var inside = ProbeBakedRefine.PlanDark(measurement, Dark(0), null, place => place.x < .1f && place.z < .1f, closed).Single();
            Assert.AreEqual(ProbeBakedRefine.DarkAct.TakenOut, inside.act);

            var outside = ProbeBakedRefine.PlanDark(measurement, Dark(0), null, Nothing, closed).Single();
            Assert.AreEqual(ProbeBakedRefine.DarkAct.Left, outside.act);
        }

        [Test]
        public void AProbeOnlyDarkerThanItsNeighboursIsAShadowUnlessItStandsInsideGeometry()
        {
            var measurement = Corner();

            Assert.IsEmpty(ProbeBakedRefine.PlanDark(measurement, Dark(0, BakedProbeCheck.Darkness.Darker), null, Nothing, Open));

            var inside = ProbeBakedRefine.PlanDark(measurement, Dark(0, BakedProbeCheck.Darkness.Darker), null,
                place => (place - new Vector3(0f, 1f, 0f)).magnitude < .1f, Open).Single();
            Assert.AreEqual(ProbeBakedRefine.DarkAct.Moved, inside.act);
        }

        [Test]
        public void ADarkProbeGoesTowardAProbeInAShadowOutsideGeometry()
        {
            // The nearer neighbour is only darker than its own neighbours: lit, in a shadow, and a probe to go toward.
            var measurement = Corner();
            var dark = new Dictionary<int, BakedProbeCheck.Darkness> { [0] = BakedProbeCheck.Darkness.Black, [1] = BakedProbeCheck.Darkness.Darker };

            var step = ProbeBakedRefine.PlanDark(measurement, dark, null, Model, Open).Single();
            Assert.AreEqual(0, step.index, "the probe in a shadow gets no step of its own");
            Assert.AreEqual(ProbeBakedRefine.DarkAct.Moved, step.act);
            Assert.AreEqual(1, step.toward);

            // Inside geometry the same neighbour is dark itself: the way goes toward the next lit probe.
            var steps = ProbeBakedRefine.PlanDark(measurement, dark, null, place => Model(place) || (place - new Vector3(2f, 1f, 0f)).magnitude < .1f, Open);
            Assert.AreEqual(2, steps.First(found => found.index == 0).toward);
        }

        [Test]
        public void AMovedProbeKeepsItsDistanceFromTheOthersAndStaysInItsRoom()
        {
            // Another probe 0.3 m from the first free place toward the first lit probe, and far enough from the one toward the second.
            var crowded = Corner(new Vector3(.25f, 1f, -.3f));
            var step = ProbeBakedRefine.PlanDark(crowded, Dark(0), null, Nothing, Open).Single();
            Assert.AreEqual(ProbeBakedRefine.DarkAct.Moved, step.act);
            Assert.AreEqual(2, step.toward, "the place toward the first lit probe is too near another probe");

            // The room ends a tenth of a metre from the probe on every side: every place on the way is another room's.
            var roomed = ProbeBakedRefine.PlanDark(Corner(), Dark(0), null, Nothing, Open, place => place.x < .1f && place.z < .1f ? 1 : 2).Single();
            Assert.AreEqual(ProbeBakedRefine.DarkAct.Left, roomed.act);
        }

        [Test]
        public void ADarkProbeOutsideGeometryDoesNotGoThroughIt()
        {
            // A wall across x = 0.1, thinner than a step: no place of the way is inside it, and the first one is behind it, in
            // sight of the lit probe there.
            Func<Vector3, Vector3, bool> thin = (one, other) => (one.x - .1f) * (other.x - .1f) < 0f;
            var behind = ProbeBakedRefine.PlanDark(Corner(), Dark(0), null, Nothing, thin).Single();
            Assert.AreEqual(ProbeBakedRefine.DarkAct.Moved, behind.act);
            Assert.AreEqual(2, behind.toward, "the wall stands between the probe and the place toward the first lit probe");
            Assert.That((behind.to - new Vector3(0f, 1f, .25f)).magnitude, Is.LessThan(1e-4f));

            // A wall of 0.4 m on the way: the probe stands outside it, and the first free place is on its far side.
            var through = ProbeBakedRefine.PlanDark(Corner(), Dark(0), null, place => place.x > .2f && place.x < .6f, Open).Single();
            Assert.AreEqual(ProbeBakedRefine.DarkAct.Moved, through.act);
            Assert.AreEqual(2, through.toward, "geometry on the way of a probe outside geometry ends the way");

            // With that wall on every way the probe stays: it is not inside geometry.
            var closed = ProbeBakedRefine.PlanDark(Corner(), Dark(0), null, place => (place - new Vector3(0f, 1f, 0f)).magnitude > .2f
                && (place - new Vector3(0f, 1f, 0f)).magnitude < .6f, Open).Single();
            Assert.AreEqual(ProbeBakedRefine.DarkAct.Left, closed.act);
        }

        [Test]
        public void AProbeInsideGeometryDoesNotCrossAnotherWallBeforeItsFirstFreeSample()
        {
            var measurement = Measurement(new[] { new Vector3(0f, 1f, 0f), new Vector3(2f, 1f, 0f) }, (0, 1));
            // The starting solid ends at x = .02 and a separate thin wall lies at x = .12. Both fit before the first sample.
            bool Solid(Vector3 place) => Mathf.Abs(place.x) < .02f || place.x > .11f && place.x < .13f;
            bool Wall(Vector3 from, Vector3 to) => (from.x - .12f) * (to.x - .12f) < 0f;
            int exitsChecked = 0;
            bool ExitBlocked(Vector3 from, Vector3 to)
            {
                exitsChecked++;
                return Wall(from, to);
            }

            var step = ProbeBakedRefine.PlanDark(measurement, Dark(0), null, Solid, Wall, exitBlocked: ExitBlocked).Single();

            Assert.AreEqual(ProbeBakedRefine.DarkAct.TakenOut, step.act, "being inside the first solid cannot excuse crossing the second");
            Assert.AreEqual(1, exitsChecked, "check the whole escape segment, even when no sample touched the other wall");
        }

        [TestCase(.02f, .25f)]
        [TestCase(.3f, .5f)]
        [TestCase(1.1f, 1.25f)]
        public void TheEscapeCheckStillAllowsLeavingTheStartingSolid(float radius, float expectedMove)
        {
            var from = new Vector3(0f, 1f, 0f);
            var measurement = Measurement(new[] { from, new Vector3(3f, 1f, 0f) }, (0, 1));
            int exitsChecked = 0;
            bool ExitBlocked(Vector3 start, Vector3 destination)
            {
                Assert.AreEqual(from, start);
                Assert.GreaterOrEqual(destination.x, radius);
                exitsChecked++;
                return false;
            }

            var step = ProbeBakedRefine.PlanDark(measurement, Dark(0), null, place => (place - from).magnitude < radius, Open,
                exitBlocked: ExitBlocked).Single();

            Assert.AreEqual(ProbeBakedRefine.DarkAct.Moved, step.act);
            Assert.AreEqual(expectedMove, step.to.x, 1e-4f);
            Assert.AreEqual(1, exitsChecked);
        }

        [Test]
        public void AMovedProbeKeepsItsDistanceFromProbesTheBakeDoesNotHold()
        {
            // A probe the bake does not hold 0.3 m from the first free place toward the first lit probe.
            var step = ProbeBakedRefine.PlanDark(Corner(), Dark(0), null, Nothing, Open, null, null, new[] { new Vector3(.25f, 1f, -.3f) }).Single();
            Assert.AreEqual(ProbeBakedRefine.DarkAct.Moved, step.act);
            Assert.AreEqual(2, step.toward, "the place toward the first lit probe is too near a probe added since the bake");

            // The same of a draft: a probe added to it since the bake stands 0.3 m from where the dark probe would go, half a
            // metre toward the first lit probe. The next nearest lit probe is the one two metres the other way.
            var measurement = Level(out _);
            var added = Draft(measurement);
            added.probes.Add(new ProbeDraftEntry { position = new Vector3(.5f, 1f, .3f), generatedAt = new Vector3(.5f, 1f, .3f), origin = ProbeDraftOrigin.Added });
            var beside = ProbeBakedRefine.Make(measurement, Dark(0), added, At(added, measurement), null, null, Model, Open).dark.Single();
            Assert.AreEqual(ProbeBakedRefine.DarkAct.Moved, beside.act);
            Assert.AreEqual(5, beside.toward);
            Assert.That((beside.to - new Vector3(-.5f, 1f, 0f)).magnitude, Is.LessThan(1e-4f));

            // And a probe of the bake moved in the draft since: it is where the draft has it, not where the bake had it.
            var moved = Draft(measurement);
            moved.probes[5].position = new Vector3(.5f, 1f, -.3f);
            var past = ProbeBakedRefine.Make(measurement, Dark(0), moved, At(moved, measurement), null, null, Model, Open).dark.Single();
            Assert.AreEqual(ProbeBakedRefine.DarkAct.Moved, past.act);
            Assert.AreEqual(5, past.toward, "the place toward the first lit probe is too near where that probe stands now");
        }

        [TestCase(false)]
        [TestCase(true)]
        public void AProbeStillMatchedToTheBakeReservesItsCurrentDraftPosition(bool pinned)
        {
            var measurement = Measurement(new[] { new Vector3(0f, 1f, 0f), new Vector3(2f, 1f, 0f), new Vector3(.25f, 1f, .51f) }, (0, 1));
            var draft = Draft(measurement);
            draft.Move(new[] { 2 }, Vector3.back * .08f);
            draft.probes[2].pinned = pinned;
            var at = At(draft, measurement);
            Assert.AreEqual(2, at[2], "a move smaller than SameSpot remains matched to its baked probe");
            int version = draft.version;
            var positions = draft.probes.Select(probe => probe.position).ToArray();

            var plan = ProbeBakedRefine.Make(measurement, Dark(0), draft, at, null, null, Nothing, Open);

            Assert.AreEqual(ProbeBakedRefine.DarkAct.Left, plan.dark.Single().act,
                "the first candidate is .43 m from the current probe, although it was .51 m from its baked position");
            Assert.IsTrue(plan.Empty);
            CollectionAssert.AreEqual(positions, draft.probes.Select(probe => probe.position), "planning does not change the draft");
            Assert.AreEqual(version, draft.version);
            Assert.AreEqual(pinned, draft.probes[2].pinned);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ADeletedOrMovedAwayBakePositionNoLongerReservesSpace(bool deleted)
        {
            var measurement = Measurement(new[] { new Vector3(0f, 1f, 0f), new Vector3(2f, 1f, 0f), new Vector3(.25f, 1f, .1f) }, (0, 1));
            var draft = Draft(measurement);
            if (deleted)
                draft.Delete(new[] { 2 });
            else
                draft.Move(new[] { 2 }, new Vector3(5f, 0f, 5f));
            var at = At(draft, measurement);
            Assert.AreEqual(-1, at[2]);

            var plan = ProbeBakedRefine.Make(measurement, Dark(0), draft, at, null, null, Nothing, Open);

            var step = plan.dark.Single();
            Assert.AreEqual(ProbeBakedRefine.DarkAct.Moved, step.act, "no live probe occupies the old baked location");
            Assert.That((step.to - new Vector3(.25f, 1f, 0f)).magnitude, Is.LessThan(1e-4f));
            var outcome = ProbeBakedRefine.Apply(draft, measurement, at, plan);
            Assert.AreEqual(1, outcome.moved);
            AssertSpacing(draft, .5f);
        }

        [Test]
        public void APlannedDeletionFreesItsPlaceForTheNextDarkProbe()
        {
            var inside = new Vector3(0f, 1f, .2f);
            var measurement = Measurement(new[] { inside, new Vector3(-.25f, 1f, 0f), new Vector3(2f, 1f, 0f) }, (1, 2));
            var draft = Draft(measurement);
            var at = At(draft, measurement);
            var dark = new Dictionary<int, BakedProbeCheck.Darkness> { [0] = BakedProbeCheck.Darkness.Black, [1] = BakedProbeCheck.Darkness.Black };

            var plan = ProbeBakedRefine.Make(measurement, dark, draft, at, null, null, place => (place - inside).sqrMagnitude < .0025f, Open);

            Assert.AreEqual(ProbeBakedRefine.DarkAct.TakenOut, plan.dark[0].act, "the first dark probe is inside geometry with no lit neighbour");
            Assert.AreEqual(ProbeBakedRefine.DarkAct.Moved, plan.dark[1].act, "the removed probe's position must be freed before planning the second");
            Assert.That((plan.dark[1].to - new Vector3(0f, 1f, 0f)).magnitude, Is.LessThan(1e-4f));
            var outcome = ProbeBakedRefine.Apply(draft, measurement, at, plan);
            Assert.AreEqual(1, outcome.darkTakenOut);
            Assert.AreEqual(1, outcome.moved);
            CollectionAssert.Contains(draft.deleted, inside);
            AssertSpacing(draft, .5f);
        }

        [Test]
        public void AMappedDarkProbeMovesAtMostMaxMoveFromItsCurrentDraftPosition()
        {
            var measurement = Measurement(new[] { new Vector3(0f, 1f, 0f), new Vector3(4f, 1f, 0f) }, (0, 1));
            var draft = Draft(measurement);
            draft.Move(new[] { 0 }, Vector3.left * .09f);
            var start = draft.probes[0].position;
            var at = At(draft, measurement);
            Assert.AreEqual(0, at[0]);
            var settings = new ProbeBakedRefine.Settings { Step = 1.5f, MaxMove = 1.5f };

            var plan = ProbeBakedRefine.Make(measurement, Dark(0), draft, at, null, null, Nothing, Open, settings: settings);

            var step = plan.dark.Single();
            Assert.AreEqual(ProbeBakedRefine.DarkAct.Moved, step.act);
            Assert.AreEqual(settings.MaxMove, (step.to - start).magnitude, 1e-4f, "reach is measured from the current draft, not the old bake");
            ProbeBakedRefine.Apply(draft, measurement, at, plan);
            Assert.That((draft.probes[0].position - start).magnitude, Is.LessThanOrEqualTo(settings.MaxMove + 1e-4f));
            AssertSpacing(draft, settings.Spacing);
        }

        private static void AssertSpacing(ProbeDraft draft, float spacing)
        {
            for (int i = 0; i < draft.probes.Count; i++)
                for (int j = i + 1; j < draft.probes.Count; j++)
                    Assert.That(Vector3.Distance(draft.probes[i].position, draft.probes[j].position), Is.GreaterThanOrEqualTo(spacing - 1e-4f),
                        $"draft probes {i} and {j}");
        }

        [Test]
        public void AProbeToKeepAndADarkNeighbourAreLeftAlone()
        {
            var measurement = Corner();
            Assert.IsEmpty(ProbeBakedRefine.PlanDark(measurement, Dark(0), index => index == 0, Nothing, Open), "pinned, or not in the draft");

            // Both neighbours dark too: there is no lit probe to go toward.
            var dark = new Dictionary<int, BakedProbeCheck.Darkness>
            {
                [0] = BakedProbeCheck.Darkness.Black, [1] = BakedProbeCheck.Darkness.Zero, [2] = BakedProbeCheck.Darkness.Black,
            };
            var steps = ProbeBakedRefine.PlanDark(measurement, dark, null, Nothing, Open);
            Assert.AreEqual(3, steps.Count);
            Assert.IsTrue(steps.All(step => step.act == ProbeBakedRefine.DarkAct.Left));
        }

        [Test]
        public void TwoDarkProbesAreNotMovedIntoOnePlace()
        {
            // Two dark probes 0.6 m apart and one lit probe four metres from both: a metre toward it their places are 0.45 m apart.
            var measurement = Measurement(new[] { new Vector3(-.3f, 1f, 0f), new Vector3(.3f, 1f, 0f), new Vector3(0f, 1f, 4f) }, (0, 2), (1, 2));
            var dark = new Dictionary<int, BakedProbeCheck.Darkness> { [0] = BakedProbeCheck.Darkness.Black, [1] = BakedProbeCheck.Darkness.Black };

            var steps = ProbeBakedRefine.PlanDark(measurement, dark, null, Nothing, Open, null, new ProbeBakedRefine.Settings { Step = 1f });

            Assert.AreEqual(2, steps.Count);
            Assert.AreEqual(ProbeBakedRefine.DarkAct.Moved, steps[0].act);
            Assert.AreEqual(ProbeBakedRefine.DarkAct.Left, steps[1].act, "the place it would take is nearer than the spacing to where the first went");
        }

        [Test]
        public void TwoMovesReserveTheirDestinationsWhenDraftAndBakeIndicesDiffer()
        {
            var measurement = Measurement(new[]
            {
                new Vector3(50f, 1f, 0f), new Vector3(-.3f, 1f, 0f), new Vector3(.3f, 1f, 0f), new Vector3(0f, 1f, 4f),
            }, (1, 3), (2, 3));
            var draft = Draft(measurement);
            draft.Delete(new[] { 0 });
            var at = At(draft, measurement);
            CollectionAssert.AreEqual(new[] { -1, 0, 1, 2 }, at);
            var dark = new Dictionary<int, BakedProbeCheck.Darkness> { [1] = BakedProbeCheck.Darkness.Black, [2] = BakedProbeCheck.Darkness.Black };

            var plan = ProbeBakedRefine.Make(measurement, dark, draft, at, null, null, Nothing, Open,
                settings: new ProbeBakedRefine.Settings { Step = 1f });

            Assert.AreEqual(ProbeBakedRefine.DarkAct.Moved, plan.dark[0].act);
            Assert.AreEqual(ProbeBakedRefine.DarkAct.Left, plan.dark[1].act, "the second move is too close to the first destination");
            ProbeBakedRefine.Apply(draft, measurement, at, plan);
            AssertSpacing(draft, .5f);
        }

        // A dark probe inside a model, two redundant probes that neighbour each other, a redundant one beside the dark probe, a gap.
        private static ProbeBakedPrediction.Measurement Level(out ProbeBakedPrediction.Gap gap)
        {
            var measurement = Measurement(new[]
            {
                new Vector3(0f, 1f, 0f), new Vector3(2f, 1f, 0f), new Vector3(0f, 1f, 3f), new Vector3(6f, 1f, 0f), new Vector3(8f, 1f, 0f),
                new Vector3(-2f, 1f, 0f),
            }, (0, 1), (0, 2), (1, 2), (1, 3), (3, 4), (0, 5));
            measurement.probes[0].verdict = ProbeBakedPrediction.Verdict.Dark;
            foreach (int redundant in new[] { 3, 4, 5 })
                measurement.probes[redundant].verdict = ProbeBakedPrediction.Verdict.Redundant;
            measurement.probes[3].error = .01f;
            measurement.probes[4].error = .02f;
            measurement.probes[5].error = .005f;
            gap = new ProbeBakedPrediction.Gap { from = 1, to = 2, at = new Vector3(1f, 1f, 1.5f), length = 3.6f, difference = 1.2f };
            return measurement;
        }

        private static readonly Func<Vector3, bool> Model = place => (place - new Vector3(0f, 1f, 0f)).magnitude < .3f;

        [Test]
        public void ThePlanMovesTheDarkTakesTheRedundantThatCanGoAndFillsTheGaps()
        {
            var measurement = Level(out var gap);
            var draft = Draft(measurement);

            var plan = ProbeBakedRefine.Make(measurement, Dark(0), draft, At(draft, measurement), new[] { gap }, null, Model, Open);

            Assert.AreEqual(ProbeBakedRefine.DarkAct.Moved, plan.dark.Single().act);
            // 5 is beside the dark probe that moves: it was measured with that probe in place. 4 is beside 3, which goes first.
            CollectionAssert.AreEqual(new[] { 3 }, plan.redundant);
            CollectionAssert.AreEqual(new[] { gap }, plan.gaps);
            Assert.IsFalse(plan.Empty);
        }

        [Test]
        public void ThePlanIsAppliedToTheDraftAndNothingIsTakenTwiceFromOneBake()
        {
            var measurement = Level(out var gap);
            var draft = Draft(measurement);
            var at = At(draft, measurement);
            var plan = ProbeBakedRefine.Make(measurement, Dark(0), draft, at, new[] { gap }, null, Model, Open);

            var outcome = ProbeBakedRefine.Apply(draft, measurement, at, plan);

            Assert.AreEqual(1, outcome.moved);
            Assert.AreEqual(0, outcome.darkTakenOut);
            Assert.AreEqual(1, outcome.redundant);
            Assert.AreEqual(1, outcome.added);
            Assert.IsTrue(outcome.Changed);
            StringAssert.Contains("1 dark probe moved toward the light", outcome.Summary());
            StringAssert.Contains("1 unneeded probe taken out", outcome.Summary());
            StringAssert.Contains("1 probe added where one was missing", outcome.Summary());

            Assert.AreEqual(6, draft.probes.Count, "one taken out, one added");
            var moved = draft.probes.Single(probe => probe.origin == ProbeDraftOrigin.Moved);
            Assert.That((moved.position - new Vector3(.5f, 1f, 0f)).magnitude, Is.LessThan(1e-4f));
            Assert.AreEqual(ProbeBakedRefine.MovedReason, moved.reason);
            Assert.IsFalse(draft.probes.Any(probe => probe.position == new Vector3(6f, 1f, 0f)), "the redundant probe is gone");
            CollectionAssert.Contains(draft.deleted, new Vector3(6f, 1f, 0f), "and a recalculation leaves its place empty");
            var added = draft.probes.Single(probe => probe.origin == ProbeDraftOrigin.Added);
            Assert.AreEqual(gap.at, added.position);
            Assert.IsTrue(added.pinned);
            Assert.AreEqual("Room 1", added.zone, "the room of the probe the gap starts at");
            Assert.AreEqual(gap.AdditionReason, added.reason);

            Assert.AreEqual(measurement.id, draft.predictionId);
            CollectionAssert.AreEquivalent(new[] { 0, 3 }, draft.predictionTakenOut);
            CollectionAssert.AreEqual(new[] { ProbeBakedRefine.GapKey(measurement, gap) }, draft.predictionAddedGaps);

            // Asked again of the same bake: the dark probe is not where the bake had it, the neighbours of what went stay, the gap has its probe.
            var again = ProbeBakedRefine.Make(measurement, Dark(0), draft, At(draft, measurement), new[] { gap }, null, Model, Open);
            Assert.IsTrue(again.Empty);
            Assert.IsEmpty(again.dark);

            // Put back by hand where the bake had it: its step from this bake is behind it.
            moved.position = new Vector3(0f, 1f, 0f);
            var back = ProbeBakedRefine.Make(measurement, Dark(0), draft, At(draft, measurement), new[] { gap }, null, Model, Open);
            Assert.IsEmpty(back.dark);
            Assert.IsTrue(back.Empty);

            // The same bake measured anew is another measurement with no record in the draft: the dark probe is its to move,
            // and the gap has the probe added before at its place.
            var anew = Level(out var same);
            var renewed = ProbeBakedRefine.Make(anew, Dark(0), draft, At(draft, anew), new[] { same }, null, Model, Open);
            Assert.AreEqual(ProbeBakedRefine.DarkAct.Moved, renewed.dark.Single().act);
            Assert.IsEmpty(renewed.gaps, "no second probe at one place");
        }

        [Test]
        public void AGapWithAProbeOfTheDraftAtItsPlaceGetsNoSecondOne()
        {
            var measurement = Level(out var gap);
            var draft = Draft(measurement);
            draft.Add(gap.at + new Vector3(.02f, 0f, 0f), "Room 1");

            var plan = ProbeBakedRefine.Make(measurement, Dark(0), draft, At(draft, measurement), new[] { gap }, null, Model, Open);

            Assert.IsEmpty(plan.gaps);
            Assert.AreEqual(ProbeBakedRefine.DarkAct.Moved, plan.dark.Single().act, "the rest of the plan is as it was");
        }

        [Test]
        public void AGapWithAProbeAddedSinceTheBakeBesideItsPlaceGetsNoSecondOne()
        {
            // 0.3 m from the gap's place: not at it, and nearer than the probes are spaced.
            var measurement = Level(out var gap);
            var draft = Draft(measurement);
            draft.Add(gap.at + new Vector3(.3f, 0f, 0f), "Room 1");

            var plan = ProbeBakedRefine.Make(measurement, Dark(0), draft, At(draft, measurement), new[] { gap }, null, Model, Open);

            Assert.IsEmpty(plan.gaps, "a second probe 0.3 m from the first would be a close pair");
            Assert.AreEqual(ProbeBakedRefine.DarkAct.Moved, plan.dark.Single().act, "the rest of the plan is as it was");
        }

        [Test]
        public void AShortGapKeepsItsProbeThoughTheBakesOwnProbesAreWithinTheSpacing()
        {
            // The gap's ends are 0.4 m from its middle: they are the probes it was measured between, not probes that fill it.
            var measurement = Measurement(new[] { new Vector3(0f, 1f, 0f), new Vector3(.8f, 1f, 0f), new Vector3(4f, 1f, 0f) }, (0, 1), (1, 2));
            var gap = new ProbeBakedPrediction.Gap { from = 0, to = 1, at = new Vector3(.4f, 1f, 0f), length = .8f, difference = 1.2f };
            var draft = Draft(measurement);

            var plan = ProbeBakedRefine.Make(measurement, new Dictionary<int, BakedProbeCheck.Darkness>(), draft, At(draft, measurement), new[] { gap }, null,
                Nothing, Open);

            CollectionAssert.AreEqual(new[] { gap }, plan.gaps);
        }

        [Test]
        public void AGapADarkProbeOfThePlanIsMovedBesideGetsNoProbe()
        {
            // The dark probe goes half a metre toward the first lit probe: a gap 0.3 m from that place is filled by it.
            var measurement = Level(out var far);
            var near = new ProbeBakedPrediction.Gap { from = 0, to = 1, at = new Vector3(.8f, 1f, 0f), length = 2f, difference = 1.2f };
            var draft = Draft(measurement);

            var plan = ProbeBakedRefine.Make(measurement, Dark(0), draft, At(draft, measurement), new[] { near, far }, null, Model, Open);

            Assert.That((plan.dark.Single().to - new Vector3(.5f, 1f, 0f)).magnitude, Is.LessThan(1e-4f));
            CollectionAssert.AreEqual(new[] { far }, plan.gaps, "the gap beside the moved probe gets none; the one far from it does");
        }

        [Test]
        public void ADarkProbeInsideGeometryWithNoPlaceIsDeletedFromTheDraft()
        {
            var measurement = Level(out _);
            var draft = Draft(measurement);
            var at = At(draft, measurement);
            var plan = ProbeBakedRefine.Make(measurement, Dark(0), draft, at, null, null, Model, (from, to) => true);

            var outcome = ProbeBakedRefine.Apply(draft, measurement, at, plan);

            Assert.AreEqual(1, outcome.darkTakenOut);
            Assert.AreEqual(1, outcome.redundant);
            Assert.AreEqual(4, draft.probes.Count);
            Assert.IsFalse(draft.probes.Any(probe => probe.position == new Vector3(0f, 1f, 0f)));
            StringAssert.Contains("1 dark probe inside geometry taken out", outcome.Summary());
        }

        [Test]
        public void PinnedProbesAndProbesOfAnotherRoomStay()
        {
            var measurement = Level(out var gap);
            var draft = Draft(measurement);
            draft.probes[0].pinned = true;
            draft.probes[3].pinned = true;

            var pinned = ProbeBakedRefine.Make(measurement, Dark(0), draft, At(draft, measurement), null, null, Model, Open);
            Assert.IsEmpty(pinned.dark);
            // With the dark probe and 3 staying, the least error first: 5, then 4 (no neighbour of 5).
            CollectionAssert.AreEqual(new[] { 5, 4 }, pinned.redundant);

            draft.probes[0].pinned = false;
            draft.probes[3].pinned = false;
            // The room chosen holds probe 4 alone.
            var roomed = ProbeBakedRefine.Make(measurement, Dark(0), draft, At(draft, measurement), new[] { gap }, index => index == 4, Model, Open);
            Assert.IsEmpty(roomed.dark);
            CollectionAssert.AreEqual(new[] { 4 }, roomed.redundant);
        }

        // A moving object's centre probe stands in its model on purpose: the bake reads it dark there, and it stays as a pinned
        // probe does, neither moved nor taken out.
        [Test]
        public void AMovingObjectsCentreProbeStaysThoughTheBakeReadsItDark()
        {
            var measurement = Level(out _);
            var draft = Draft(measurement);
            foreach (int index in new[] { 0, 3 })
            {
                draft.probes[index].origin = ProbeDraftOrigin.Generated;
                draft.probes[index].purpose = ProbeCandidatePurpose.MovingCentre;
                draft.probes[index].reason = "The centre of Door, a moving object lit by the probes";
            }

            var plan = ProbeBakedRefine.Make(measurement, Dark(0), draft, At(draft, measurement), null, null, Model, Open);
            Assert.IsEmpty(plan.dark);
            CollectionAssert.AreEqual(new[] { 5, 4 }, plan.redundant);
        }

        [TestCase("pinned")]
        [TestCase("missing")]
        [TestCase("moving centre")]
        [TestCase("another room")]
        public void ASingleProtectedRedundantFindingLeavesThePlanEmpty(string protection)
        {
            var measurement = Corner();
            measurement.probes[0].verdict = ProbeBakedPrediction.Verdict.Redundant;
            var draft = Draft(measurement);
            Func<int, bool> inRoom = null;
            switch (protection)
            {
                case "pinned":
                    draft.probes[0].pinned = true;
                    break;
                case "missing":
                    draft.Delete(new[] { 0 });
                    break;
                case "moving centre":
                    draft.probes[0].purpose = ProbeCandidatePurpose.MovingCentre;
                    draft.probes[0].reason = "The centre of Door, a moving object lit by the probes";
                    break;
                case "another room":
                    inRoom = index => index != 0;
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(protection), protection, null);
            }
            var positions = draft.probes.Select(probe => probe.position).ToArray();
            int version = draft.version;

            var plan = ProbeBakedRefine.Make(measurement, null, draft, At(draft, measurement), null, inRoom, Nothing, Open);

            Assert.AreEqual(1, measurement.probes.Count(probe => probe.verdict == ProbeBakedPrediction.Verdict.Redundant),
                "the bake still reports the finding that Next used to count");
            Assert.IsTrue(plan.Empty, "the finding cannot change this draft");
            Assert.IsEmpty(plan.redundant);
            Assert.AreEqual(version, draft.version, "planning a no-op must not change the draft");
            CollectionAssert.AreEqual(positions, draft.probes.Select(probe => probe.position));
        }

        [Test]
        public void ProtectedRedundantFindingsDoNotHideAnApplicableOne()
        {
            var measurement = Measurement(Enumerable.Range(0, 5).Select(index => new Vector3(index * 2f, 1f, 0f)).ToArray());
            foreach (var probe in measurement.probes)
                probe.verdict = ProbeBakedPrediction.Verdict.Redundant;
            var draft = Draft(measurement);
            draft.probes[0].pinned = true;
            draft.probes[2].purpose = ProbeCandidatePurpose.MovingCentre;
            draft.probes[2].reason = "The centre of Door, a moving object lit by the probes";
            draft.Delete(new[] { 1 });
            var at = At(draft, measurement);
            CollectionAssert.AreEqual(new[] { 0, -1, 1, 2, 3 }, at);

            var plan = ProbeBakedRefine.Make(measurement, null, draft, at, null, index => index != 3, Nothing, Open);

            Assert.IsFalse(plan.Empty, "a protected, missing or out-of-room finding must not hide the removable one");
            CollectionAssert.AreEqual(new[] { 4 }, plan.redundant);
            var outcome = ProbeBakedRefine.Apply(draft, measurement, at, plan);
            Assert.IsTrue(outcome.Changed);
            Assert.AreEqual(1, outcome.redundant);
            CollectionAssert.AreEqual(new[] { 0, 2, 3 }.Select(index => measurement.probes[index].position),
                draft.probes.Select(probe => probe.position), "only the applicable probe is removed");
            Assert.IsTrue(draft.probes[0].pinned);
            Assert.IsTrue(ProbeMovingCentres.IsCentre(draft.probes[1]));
        }

        [Test]
        public void APlanWithOnlyDarkProbesLeftAndFilledGapsIsEmpty()
        {
            var measurement = Corner();
            var gap = new ProbeBakedPrediction.Gap { from = 0, to = 1, at = new Vector3(1f, 1f, 0f), length = 2f, difference = 1.2f };
            var draft = Draft(measurement);
            draft.Add(gap.at, "Room 0");
            var positions = draft.probes.Select(probe => probe.position).ToArray();
            int version = draft.version;

            var plan = ProbeBakedRefine.Make(measurement, Dark(0), draft, At(draft, measurement), new[] { gap }, null, Nothing, (from, to) => true);

            Assert.AreEqual(ProbeBakedRefine.DarkAct.Left, plan.dark.Single().act);
            Assert.IsEmpty(plan.gaps, "the draft already fills the measured gap");
            Assert.IsTrue(plan.Empty, "a dark probe left in place is a finding, but is not a draft change");
            Assert.AreEqual(version, draft.version);
            CollectionAssert.AreEqual(positions, draft.probes.Select(probe => probe.position));
        }

        [Test]
        public void NothingToDoSaysSoAndCountsTheDarkProbesLeft()
        {
            var none = new ProbeBakedRefine.Outcome(0, 0, 0, 0, 0);
            Assert.IsFalse(none.Changed);
            Assert.AreEqual("The bake asks for no change of the draft.", none.Summary());

            var left = new ProbeBakedRefine.Outcome(0, 0, 2, 0, 0);
            Assert.IsFalse(left.Changed);
            StringAssert.Contains("2 dark probes have no better place near and stayed", left.Summary());
        }

        [Test]
        public void ThePlanInStepsIsThePlanAtOnce()
        {
            var measurement = Level(out var gap);
            var draft = Draft(measurement);
            var at = At(draft, measurement);
            ProbeBakedRefine.Plan stepped = null;
            var planning = ProbeBakedRefine.MakeSteps(measurement, Dark(0), draft, at, new[] { gap }, null, Model, Open, null, null, made => stepped = made);
            float last = 0f;
            while (planning.MoveNext())
            {
                Assert.That(planning.Current, Is.GreaterThanOrEqualTo(last));
                last = planning.Current;
            }

            Assert.AreEqual(1f, last);
            var atOnce = ProbeBakedRefine.Make(measurement, Dark(0), draft, at, new[] { gap }, null, Model, Open);
            Assert.AreEqual(atOnce.dark.Single().to, stepped.dark.Single().to);
            CollectionAssert.AreEqual(atOnce.redundant, stepped.redundant);
            CollectionAssert.AreEqual(atOnce.gaps, stepped.gaps);
        }
    }
}
