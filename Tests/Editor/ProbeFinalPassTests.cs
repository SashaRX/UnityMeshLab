using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.MeshLab.Tests
{
    // The last step of a calculation, over the whole set: close probes of different parts of it merged, probes in colliders
    // moved out, and both taken back wherever a place that passed the common measure fails after them.
    public sealed class ProbeFinalPassTests
    {
        static ProbeFinalPass.Probe Fixed(float x, float y, float z) => new ProbeFinalPass.Probe { position = new Vector3(x, y, z) };

        static ProbeFinalPass.Probe Movable(float x, float y, float z, int rank = ProbeFinalPass.Filler, bool street = false)
        {
            var position = new Vector3(x, y, z);
            var candidate = new ProbeCandidate { position = position, status = ProbeCandidateStatus.Accepted, reason = "placed" };
            return new ProbeFinalPass.Probe { position = position, candidate = candidate, rank = rank, street = street };
        }

        [Test]
        public void AMovingObjectsProbeStaysInTheFinalPass()
        {
            ProbeCandidate Candidate(float x, ProbeCandidatePurpose purpose) =>
                new ProbeCandidate { position = new Vector3(x, 1f, 0f), purpose = purpose, status = ProbeCandidateStatus.Accepted, reason = "" };
            var roomCentre = Candidate(0f, ProbeCandidatePurpose.MovingCentre);
            var streetCentre = Candidate(5f, ProbeCandidatePurpose.MovingCentre);
            var set = ProbeRun.FinalProbes(new[] { roomCentre }, new HashSet<Vector3>(), new[] { streetCentre }, new Vector3[0]);
            Assert.AreEqual(2, set.Count);
            Assert.IsTrue(set.All(probe => probe.candidate == null), "neither is merged or moved out of its object");
        }

        [Test]
        public void AProbeThatMayGoIsMergedIntoACloseOneInSight()
        {
            var stays = Fixed(0f, 1f, 0f);
            var close = Movable(.4f, 1f, 0f);
            var far = Movable(3f, 1f, 0f);
            var plan = ProbeFinalPass.Plan(new[] { stays, close, far }, null, null, null);

            Assert.AreEqual(1, plan.Count);
            Assert.AreSame(close.candidate, plan[0].candidate);
            Assert.IsTrue(plan[0].merged);
            Assert.AreEqual(stays.position, plan[0].to);
            Assert.AreEqual(.4f, plan[0].Distance, 1e-4f);
            Assert.IsFalse(plan[0].applied, "a plan changes nothing by itself");
            Assert.AreEqual(ProbeCandidateStatus.Accepted, close.candidate.status);
        }

        [Test]
        public void ProbesWithSomethingBetweenThemAreNotMerged()
        {
            var probes = new[] { Fixed(0f, 1f, 0f), Movable(.4f, 1f, 0f) };
            Assert.IsEmpty(ProbeFinalPass.Plan(probes, null, null, (from, to) => true));
            Assert.AreEqual(1, ProbeFinalPass.Plan(probes, null, null, (from, to) => false).Count);
        }

        [Test]
        public void TwoProbesThatStayOrTwoOfTheOpenSpaceAreLeftAlone()
        {
            Assert.IsEmpty(ProbeFinalPass.Plan(new[] { Fixed(0f, 1f, 0f), Fixed(.3f, 1f, 0f) }, null, null, null));
            Assert.IsEmpty(ProbeFinalPass.Plan(new[] { Movable(0f, 1f, 0f, street: true), Movable(.3f, 1f, 0f, street: true) }, null, null, null),
                "the open space's optimizer merged its own or kept both");

            // The open space's probe beside a room's: the pair no optimizer looked at.
            var room = Movable(0f, 1f, 0f, ProbeFinalPass.Support);
            var street = Movable(.3f, 1f, 0f, street: true);
            var plan = ProbeFinalPass.Plan(new[] { room, street }, null, null, null);
            Assert.AreEqual(1, plan.Count);
            Assert.AreSame(street.candidate, plan[0].candidate, "the filler goes, the support stays");
        }

        [Test]
        public void OfAClosePairTheFillerGoesAndOfTwoEqualTheLater()
        {
            var support = Movable(0f, 1f, 0f, ProbeFinalPass.Support);
            var filler = Movable(.3f, 1f, 0f);
            Assert.AreSame(filler.candidate, ProbeFinalPass.Plan(new[] { support, filler }, null, null, null).Single().candidate);
            Assert.AreSame(filler.candidate, ProbeFinalPass.Plan(new[] { filler, support }, null, null, null).Single().candidate);

            var first = Movable(0f, 1f, 0f);
            var second = Movable(.3f, 1f, 0f);
            Assert.AreSame(second.candidate, ProbeFinalPass.Plan(new[] { first, second }, null, null, null).Single().candidate);
        }

        [Test]
        public void TheClosestPairIsMergedFirstAndNoChainOfMergesFollows()
        {
            // Three in a row: the middle one is in two pairs. The closest pair is taken first, and the probe another was merged
            // into stays, or the one at the far end would end up standing for a place 0.7 m away.
            var left = Fixed(0f, 1f, 0f);
            var middle = Movable(.4f, 1f, 0f);
            var right = Movable(.7f, 1f, 0f);
            var plan = ProbeFinalPass.Plan(new[] { left, middle, right }, null, null, null);

            Assert.AreEqual(1, plan.Count);
            Assert.AreSame(right.candidate, plan[0].candidate, "0.3 m: the later of two that may go");
            Assert.AreEqual(middle.position, plan[0].to);
        }

        [Test]
        public void AProbeCloseToOneAnotherWasMergedIntoGoesIntoItToo()
        {
            // The two closest first: the last goes into the middle one, which stays from then on. The first is 0.3 m from it
            // and of the same rank: it is the one to go, though the earlier of the two.
            var first = Movable(-.3f, 1f, 0f);
            var middle = Movable(0f, 1f, 0f);
            var last = Movable(.2f, 1f, 0f);
            var plan = ProbeFinalPass.Plan(new[] { first, middle, last }, null, null, null);

            Assert.AreEqual(2, plan.Count);
            Assert.AreSame(last.candidate, plan[0].candidate);
            Assert.AreSame(first.candidate, plan[1].candidate, "the middle one took a probe: of the pair it is the one that stays");
            Assert.AreEqual(middle.position, plan[1].to);
            Assert.IsTrue(plan.All(change => change.Distance < ProbeQualityReport.PairDistance), "no probe stands for a place further than a merge goes");

            // A probe of a lower rank is not given up for a filler, even one that took a probe: the pair is left.
            var support = Movable(-.3f, 1f, 0f, ProbeFinalPass.Support);
            var kept = ProbeFinalPass.Plan(new[] { support, middle, last }, null, null, null);
            Assert.AreEqual(1, kept.Count);
            Assert.AreSame(last.candidate, kept[0].candidate);
        }

        [Test]
        public void ThePlanInStepsIsThePlanAtOnceAndStopsBetweenSteps()
        {
            System.Func<Vector3, bool> solid = place => place.y < 0f;
            System.Func<ProbeFinalPass.Probe, Vector3, bool> free = (probe, place) => place.y > .2f;
            var set = new[] { Movable(0f, -.05f, 0f), Fixed(5f, 1f, 0f), Movable(5.4f, 1f, 0f), Movable(10f, 1f, 0f), Movable(10.2f, 1f, 0f) };
            var whole = ProbeFinalPass.Plan(set, solid, free, null);
            Assert.AreEqual(3, whole.Count, "one moved out of the floor, two merged");

            var stepped = new List<ProbeFinalPass.Change>();
            int steps = 0;
            using (var planning = ProbeFinalPass.PlanSteps(set, solid, free, null, null, default, stepped))
            {
                while (planning.MoveNext())
                {
                    steps++;
                    Assert.AreEqual(stepped.Count, planning.Current, "a step tells how many changes there are so far");
                }
            }
            Assert.AreEqual(set.Length + 2, steps, "a probe looked at for a move is a step, and so is a close pair");
            Assert.AreEqual(whole.Count, stepped.Count);
            for (int i = 0; i < whole.Count; i++)
            {
                Assert.AreSame(whole[i].candidate, stepped[i].candidate);
                Assert.AreEqual(whole[i].to, stepped[i].to);
                Assert.AreEqual(whole[i].merged, stepped[i].merged);
            }

            // Cancelled between two steps: the next one throws, with what was found so far left in the list.
            var found = new List<ProbeFinalPass.Change>();
            using (var cancel = new CancellationTokenSource())
            using (var planning = ProbeFinalPass.PlanSteps(set, solid, free, null, null, cancel.Token, found))
            {
                Assert.IsTrue(planning.MoveNext());
                cancel.Cancel();
                Assert.Throws<System.OperationCanceledException>(() => planning.MoveNext());
            }
            Assert.AreEqual(1, found.Count);
        }

        [Test]
        public void AProbeInAColliderIsMovedToTheNearestFreePlace()
        {
            System.Func<Vector3, bool> solid = place => place.y < 0f;
            System.Func<ProbeFinalPass.Probe, Vector3, bool> free = (probe, place) => place.y > .2f;
            var sunk = Movable(0f, -.05f, 0f);
            var stays = Fixed(5f, -.05f, 0f);
            var clear = Movable(10f, 1f, 0f);
            var plan = ProbeFinalPass.Plan(new[] { sunk, stays, clear }, solid, free, null);

            Assert.AreEqual(1, plan.Count, "a probe that stays is not moved, a probe in the clear neither");
            Assert.AreSame(sunk.candidate, plan[0].candidate);
            Assert.IsFalse(plan[0].merged);
            Assert.AreEqual(0f, (plan[0].to - new Vector3(0f, .3f, 0f)).magnitude, 1e-4f, "up first, the nearest distance that is free");

            Assert.IsEmpty(ProbeFinalPass.Plan(new[] { sunk }, solid, (probe, place) => false, null), "no free place: left where it is");
            Assert.IsEmpty(ProbeFinalPass.Plan(new[] { sunk }, solid, null, null), "nothing to ask for a free place: nothing moved");
        }

        [Test]
        public void AMovedProbeCrowdsNoOtherAndIsInNoMerge()
        {
            // A post 0.1 m wide under the floor's level, the probe in it.
            System.Func<Vector3, bool> solid = place => place.y < 0f && Mathf.Abs(place.x) < .05f && Mathf.Abs(place.z) < .05f;
            System.Func<ProbeFinalPass.Probe, Vector3, bool> free = (probe, place) => !solid(place);
            var sunk = Movable(0f, -.05f, 0f);
            // Over it: every nearer place is within 0.6 m of this one, so the probe comes out half a metre to the side.
            var over = Fixed(0f, .3f, 0f);
            var plan = ProbeFinalPass.Plan(new[] { sunk, over }, solid, free, null);

            Assert.AreEqual(1, plan.Count);
            Assert.IsFalse(plan[0].merged);
            Assert.GreaterOrEqual((plan[0].to - over.position).magnitude, ProbeQualityReport.PairDistance - 1e-4f);

            // With nowhere to go it is the close one of a pair and merged.
            var merged = ProbeFinalPass.Plan(new[] { sunk, over }, solid, (probe, place) => false, null);
            Assert.AreEqual(1, merged.Count);
            Assert.IsTrue(merged[0].merged);
        }

        [Test]
        public void AChangeIsWrittenOnTheCandidateAndTakenBackWhole()
        {
            var probe = Movable(.4f, 1f, 0f);
            var merge = new ProbeFinalPass.Change { candidate = probe.candidate, from = probe.position, to = new Vector3(0f, 1f, 0f), merged = true };
            merge.Apply();
            Assert.AreEqual(ProbeCandidateStatus.Rejected, probe.candidate.status);
            StringAssert.StartsWith("placed; final pass: merged into a probe 0.4 m away", probe.candidate.reason);
            Assert.IsEmpty(ProbeFinalPass.Positions(new[] { probe }));
            merge.Undo();
            Assert.AreEqual(ProbeCandidateStatus.Accepted, probe.candidate.status);
            Assert.AreEqual("placed", probe.candidate.reason);

            var move = new ProbeFinalPass.Change { candidate = probe.candidate, from = probe.position, to = new Vector3(.4f, 1.2f, 0f) };
            move.Apply();
            move.Apply();
            Assert.AreEqual(move.to, probe.candidate.position);
            Assert.AreEqual("placed; final pass: moved 0.2 m out of a collider", probe.candidate.reason);
            CollectionAssert.AreEqual(new[] { move.to }, ProbeFinalPass.Positions(new[] { probe }), "the set as it stands: the candidate where it is now");
            move.Undo();
            Assert.AreEqual(probe.position, probe.candidate.position);
            Assert.AreEqual("placed", probe.candidate.reason);
        }

        [Test]
        public void AFailingPlaceBlamesTheChangesAtItsCornersElseTheNearest()
        {
            var a = Movable(0f, 0f, 0f);
            var b = Movable(10f, 0f, 0f);
            var c = Movable(20f, 0f, 0f);
            var merge = new ProbeFinalPass.Change { candidate = a.candidate, from = a.position, to = new Vector3(.3f, 0f, 0f), merged = true };
            var move = new ProbeFinalPass.Change { candidate = b.candidate, from = b.position, to = new Vector3(10f, .2f, 0f) };
            var other = new ProbeFinalPass.Change { candidate = c.candidate, from = c.position, to = new Vector3(20.3f, 0f, 0f), merged = true };
            var applied = new[] { merge, move, other };
            var none = new Vector3[0];

            var corner = ProbeFinalPass.Blamed(applied, new[] { (new Vector3(1f, 1f, 1f), (IReadOnlyList<Vector3>)new[] { a.position, Vector3.up }, (IReadOnlyList<Vector3>)none) });
            CollectionAssert.AreEqual(new[] { merge }, corner, "its probe was a corner of the place's tetrahedron");

            var after = ProbeFinalPass.Blamed(applied, new[] { (new Vector3(9f, 1f, 1f), (IReadOnlyList<Vector3>)none, (IReadOnlyList<Vector3>)new[] { move.to }) });
            CollectionAssert.AreEqual(new[] { move }, after, "a moved probe is a corner of it now");

            var nearest = ProbeFinalPass.Blamed(applied, new[] { (new Vector3(19f, 1f, 1f), (IReadOnlyList<Vector3>)none, (IReadOnlyList<Vector3>)none) });
            CollectionAssert.AreEqual(new[] { other }, nearest, "no corner of it changed: the nearest change");

            // A move is where its probe stood and where it stands now: the nearer of the two counts.
            var far = new ProbeFinalPass.Change { candidate = b.candidate, from = new Vector3(10f, 0f, 0f), to = new Vector3(10.5f, 0f, 0f) };
            var beside = new ProbeFinalPass.Change { candidate = c.candidate, from = new Vector3(11.3f, 0f, 0f), to = new Vector3(11.6f, 0f, 0f), merged = true };
            var moved = ProbeFinalPass.Blamed(new[] { far, beside }, new[] { (new Vector3(10.8f, 0f, 0f), (IReadOnlyList<Vector3>)none, (IReadOnlyList<Vector3>)none) });
            CollectionAssert.AreEqual(new[] { far }, moved, "0.3 m from where the moved probe stands now, 0.5 m from the merged one");

            Assert.IsEmpty(ProbeFinalPass.Blamed(applied, new (Vector3, IReadOnlyList<Vector3>, IReadOnlyList<Vector3>)[0]));
        }

        // The pass against the common measure itself, on Unity's tetrahedra: four probes that stay span a tetrahedron; one
        // more close to a corner inside it is needed by no place, another close to a corner outside it holds a place.
        static readonly Vector3[] Corners = { new Vector3(0f, 0f, 0f), new Vector3(4f, 0f, 0f), new Vector3(0f, 0f, 4f), new Vector3(0f, 4f, 0f) };

        static ProbeQualityReport Measure(IReadOnlyList<Vector3> probes, ProbeReceiver[] receivers, out ProbeQuality.Prepared prepared)
        {
            var rendered = new ProbeTestGeometry(Matrix4x4.identity);
            int wall = rendered.Source("", true, "Wall", 6f, .2f);
            rendered.Box(new Vector3(49.9f, -1f, -3f), new Vector3(50.1f, 3f, 3f), wall);
            var geometry = rendered.Build();
            var settings = new ProbeLayoutSettings();
            var sources = rendered.Sources;
            var barrier = new ProbeSourceFilter(source => ProbeLayout.Separates(sources[source], settings));
            prepared = ProbeQuality.Prepare(probes, settings, UnityEditor.Lightmapping.Tetrahedralize, null);
            return ProbeQuality.Evaluate(prepared, receivers, geometry, barrier, settings);
        }

        [Test]
        public void TheMergeAPlaceLeansOnIsTakenBackAndTheOtherStays()
        {
            var set = Corners.Select(corner => Fixed(corner.x, corner.y, corner.z)).ToList();
            var needless = Movable(3.55f, .15f, .15f);
            var needed = Movable(-.4f, -.1f, -.1f);
            set.Add(needless);
            set.Add(needed);
            var receivers = new[]
            {
                new ProbeReceiver { position = new Vector3(1f, 1f, 1f), zone = "inside" },
                // Inside the probes only with the one outside the four corners.
                new ProbeReceiver { position = new Vector3(-.2f, .55f, .55f), zone = "edge" },
            };
            var before = Measure(ProbeFinalPass.Positions(set), receivers, out var prepared);
            Assert.AreEqual(6, before.Probes);
            Assert.AreEqual(0, before.Problematic, "both places are in the probes to begin with");
            Assert.AreEqual(2, before.ClosePairs);

            var plan = ProbeFinalPass.Plan(set, null, null, null);
            Assert.AreEqual(2, plan.Count);
            var session = new ProbeFinalPass.Session(plan, prepared, before, receivers);
            Assert.IsFalse(session.Done);
            Assert.AreEqual(4, ProbeFinalPass.Positions(set).Length, "the plan is applied at once");

            int measures = 0;
            while (!session.Done)
            {
                Assert.Less(measures++, 4, "the pass ends");
                var after = Measure(ProbeFinalPass.Positions(set), receivers, out var changed);
                session.Take(changed, after);
            }

            Assert.AreEqual(2, measures, "after the changes, and after the one taken back");
            Assert.AreEqual(1, session.TakenBack);
            Assert.AreEqual(1, session.Merged);
            Assert.AreEqual(0, session.Moved);
            Assert.AreEqual(ProbeCandidateStatus.Accepted, needed.candidate.status, "the place at the edge leans on it");
            Assert.AreEqual("placed", needed.candidate.reason);
            Assert.AreEqual(ProbeCandidateStatus.Rejected, needless.candidate.status);
            Assert.IsNotNull(session.After);
            Assert.AreEqual(5, session.After.Probes);
            Assert.AreEqual(1, session.After.ClosePairs);
            Assert.AreEqual(0, session.After.Problematic, "no place that passed fails");
            Assert.AreSame(before, session.Before);
            StringAssert.StartsWith("Final pass over the whole set: 1 probe merged", session.Note());
            StringAssert.Contains("Probes 6 → 5", session.Note());
            StringAssert.Contains("1 more change taken back", session.Note());
        }

        // A place that had a problem before the pass is held to it too: one lit much more from behind a wall, or left outside
        // the probes, takes the merge back; one lit a little more, or brought inside, does not.
        [TestCase(true, .23f, true, .61f, true)]
        [TestCase(true, .23f, true, .3f, false)]
        [TestCase(true, .23f, false, 0f, true)]
        [TestCase(false, 0f, true, .9f, false)]
        public void AProblemThePassMakesWorseTakesItsChangesBack(bool insideBefore, float before, bool insideAfter, float after, bool takenBack)
        {
            var goes = Movable(.3f, 0f, 0f);
            var set = new List<ProbeFinalPass.Probe> { Fixed(0f, 0f, 0f), goes };
            var lamp = new ProbeReceiver { position = new Vector3(1f, 0f, 0f), name = "Lamp" };
            ProbeQualityReport Report(bool inside, float leak)
            {
                var report = new ProbeQualityReport();
                report.Problems.Add((lamp, inside, leak, 3));
                return report;
            }
            var session = new ProbeFinalPass.Session(ProbeFinalPass.Plan(set, null, null, null), new ProbeQuality.Prepared(), Report(insideBefore, before), new[] { lamp });

            session.Take(new ProbeQuality.Prepared(), Report(insideAfter, after));

            Assert.IsTrue(session.Done);
            Assert.AreEqual(takenBack ? 1 : 0, session.TakenBack);
            Assert.AreEqual(takenBack ? ProbeCandidateStatus.Accepted : ProbeCandidateStatus.Rejected, goes.candidate.status);
        }

        [Test]
        public void APassWithEveryChangeTakenBackLeavesTheSetAsItWas()
        {
            var set = Corners.Select(corner => Fixed(corner.x, corner.y, corner.z)).ToList();
            var needed = Movable(-.4f, -.1f, -.1f);
            set.Add(needed);
            var receivers = new[] { new ProbeReceiver { position = new Vector3(-.2f, .55f, .55f), zone = "edge" } };
            var before = Measure(ProbeFinalPass.Positions(set), receivers, out var prepared);
            Assert.AreEqual(0, before.Problematic);

            var session = new ProbeFinalPass.Session(ProbeFinalPass.Plan(set, null, null, null), prepared, before, receivers);
            var after = Measure(ProbeFinalPass.Positions(set), receivers, out var changed);
            Assert.AreEqual(1, after.Problematic, "without its probe the place is outside the probes");
            session.Take(changed, after);

            Assert.IsTrue(session.Done, "nothing is left changed: nothing more to measure");
            Assert.IsNull(session.After);
            Assert.AreEqual(1, session.TakenBack);
            Assert.AreEqual(0, session.Merged);
            Assert.AreEqual(ProbeCandidateStatus.Accepted, needed.candidate.status);
            Assert.AreEqual(5, ProbeFinalPass.Positions(set).Length);
            StringAssert.Contains("1 change tried", session.Note());
            StringAssert.Contains("taken back", session.Note());

            // Nothing to try: over before it starts.
            Assert.IsTrue(new ProbeFinalPass.Session(new List<ProbeFinalPass.Change>(), prepared, before, receivers).Done);
        }

        [Test]
        public void APlaceThatFailedBeforeHoldsNoChangeBack()
        {
            var set = Corners.Select(corner => Fixed(corner.x, corner.y, corner.z)).ToList();
            set.Add(Movable(3.55f, .15f, .15f));
            // Outside the probes before the pass and after it.
            var receivers = new[] { new ProbeReceiver { position = new Vector3(20f, 1f, 0f), zone = "far" } };
            var before = Measure(ProbeFinalPass.Positions(set), receivers, out var prepared);
            Assert.AreEqual(1, before.Problematic);

            var session = new ProbeFinalPass.Session(ProbeFinalPass.Plan(set, null, null, null), prepared, before, receivers);
            var after = Measure(ProbeFinalPass.Positions(set), receivers, out var changed);
            session.Take(changed, after);

            Assert.IsTrue(session.Done);
            Assert.AreEqual(0, session.TakenBack);
            Assert.AreEqual(1, session.Merged);
            Assert.AreSame(after, session.After);
            Assert.AreSame(changed, session.Prepared);
        }

        // What of a calculation's set the pass may touch: the rooms' new probes away from openings and from the draft's own, the
        // open space's, and nothing else.
        [Test]
        public void TheSetIsTheRoomsNewProbesTheOpenSpacesAndTheRestThatStays()
        {
            ProbeCandidate Candidate(float x, ProbeCandidatePurpose purpose, ProbeCandidateStatus status = ProbeCandidateStatus.Accepted) =>
                new ProbeCandidate { position = new Vector3(x, 1f, 0f), purpose = purpose, status = status, reason = "" };
            var corner = Candidate(0f, ProbeCandidatePurpose.CornerLow);
            var fill = Candidate(1f, ProbeCandidatePurpose.Coverage);
            var door = Candidate(2f, ProbeCandidatePurpose.PortalLow);
            var onKept = Candidate(3f, ProbeCandidatePurpose.Coverage);
            var twiceA = Candidate(4f, ProbeCandidatePurpose.Coverage);
            var twiceB = Candidate(4f, ProbeCandidatePurpose.Isolation);
            var refused = Candidate(5f, ProbeCandidatePurpose.Coverage, ProbeCandidateStatus.Rejected);
            var rooms = new[] { corner, fill, door, onKept, twiceA, twiceB, refused };
            var stays = new HashSet<Vector3> { onKept.position };
            var ground = Candidate(10f, ProbeCandidatePurpose.OutdoorLow);
            var groundOut = Candidate(11f, ProbeCandidatePurpose.OutdoorLow, ProbeCandidateStatus.Rejected);
            var leaf = new Vector3(20f, 1f, 0f);
            var fixedProbes = new[] { corner.position, fill.position, door.position, onKept.position, twiceA.position, leaf, leaf };

            var set = ProbeRun.FinalProbes(rooms, stays, new[] { ground, groundOut }, fixedProbes);

            var movable = set.Where(probe => probe.candidate != null).ToList();
            CollectionAssert.AreEquivalent(new[] { corner, fill, ground }, movable.Select(probe => probe.candidate));
            Assert.AreEqual(ProbeFinalPass.Support, movable.Single(probe => probe.candidate == corner).rank);
            Assert.AreEqual(ProbeFinalPass.Filler, movable.Single(probe => probe.candidate == fill).rank);
            Assert.IsTrue(movable.Single(probe => probe.candidate == ground).street);
            Assert.IsFalse(movable.Any(probe => probe.candidate != ground && probe.street));
            CollectionAssert.AreEquivalent(new[] { door.position, onKept.position, twiceA.position, leaf },
                set.Where(probe => probe.candidate == null).Select(probe => probe.position),
                "at an opening, where the draft keeps a probe, two at one place, a moving leaf's side: each stays, once");
            Assert.AreEqual(7, ProbeFinalPass.Positions(set).Length);
        }
    }
}
