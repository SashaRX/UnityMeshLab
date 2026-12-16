using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    // A probe's weight by its purpose and its place, and where the probe left of two merged ones stands.
    public sealed class ProbeWeightsTests
    {
        // A floor at y = 0 and the walls x = 0 and z = 0 of a room in the corner x > 0, z > 0: the distance along a ray to
        // the first of them within a length, or -1.
        internal static float CornerRoom(Vector3 from, Vector3 direction, float length)
        {
            float best = float.MaxValue;
            for (int axis = 0; axis < 3; axis++)
                if (direction[axis] < -1e-6f)
                    best = Mathf.Min(best, -from[axis] / direction[axis]);
            return best <= length ? best : -1f;
        }

        static float[] Around(float x, float z) => ProbeWeights.Surroundings(CornerRoom, new Vector3(x, 1f, z));

        [Test]
        public void AProbeInACornerWeighsMoreThanOneByAWallAndThatMoreThanOneInTheOpen()
        {
            const ProbeCandidatePurpose fill = ProbeCandidatePurpose.Coverage;
            float corner = ProbeWeights.Weight(fill, Around(.4f, .4f));
            float wall = ProbeWeights.Weight(fill, Around(.4f, 6f));
            float open = ProbeWeights.Weight(fill, Around(6f, 6f));
            Assert.Greater(corner, wall);
            Assert.Greater(wall, open);
            Assert.Greater(ProbeWeights.Weight(ProbeCandidatePurpose.CornerLow, Around(6f, 6f)), open, "a support of the room's shape over a filler at the same place");
            Assert.IsTrue(float.IsInfinity(ProbeWeights.Weight(ProbeCandidatePurpose.WindowLow, Around(6f, 6f))), "a probe at an opening is never the one to go");
        }

        [Test]
        public void TwoPlacesAlongAStraightWallAreAlikeAndACornerIsNot()
        {
            Assert.Less(ProbeWeights.Change(Around(.4f, 6f), Around(.4f, 6.5f)), ProbeWeights.StraightChange);
            Assert.Greater(ProbeWeights.Change(Around(.4f, .4f), Around(.4f, 6f)), ProbeWeights.StraightChange);
            Assert.Greater(ProbeWeights.Change(Around(.4f, 6f), Around(.8f, 6f)), ProbeWeights.StraightChange, "away from a wall is no run along it");
        }

        [Test]
        public void TheHeavierStaysWhereItIsAndOnlyTwoAlikeOnAStraightRunMeetBetweenThem()
        {
            var a = new Vector3(0f, 1f, 0f);
            var b = new Vector3(.4f, 1f, 0f);
            Assert.AreEqual(a, ProbeWeights.Place(a, 3f, b, 1f, 0f), "the heavier by Dominates does not move");
            Assert.AreEqual(a, ProbeWeights.Place(a, 1f, b, 1f, ProbeWeights.StraightChange * 2f), "two places that differ: no place between them");
            Assert.AreEqual(a, ProbeWeights.Place(a, ProbeWeights.Fixed, b, 1f, 0f));
            Assert.That(ProbeWeights.Place(a, 1f, b, 1f, 0f).x, Is.EqualTo(.2f).Within(1e-5f), "two alike on a straight run: between them");
            Assert.That(ProbeWeights.Place(a, 1.2f, b, 1f, 0f).x, Is.EqualTo(.4f / 2.2f).Within(1e-5f), "nearer the heavier");
        }

        [Test]
        public void AfterABakeAProbeAtAShadowsEdgeWeighsMore()
        {
            var place = Around(6f, 6f);
            float flat = ProbeWeights.Weight(ProbeCandidatePurpose.Coverage, place, ProbeWeights.Baked(.02f, 1f, 0f, .5f));
            float edge = ProbeWeights.Weight(ProbeCandidatePurpose.Coverage, place, ProbeWeights.Baked(.02f, 1f, .5f, .5f));
            Assert.Greater(edge, flat * ProbeWeights.Dominates, "the probe that holds the shadow's edge stays where it is");
            Assert.AreEqual(0f, ProbeWeights.Baked(float.PositiveInfinity, 1f, 0f, .5f), "a probe on the hull has no prediction: nothing added");
            float tinted = ProbeWeights.Weight(ProbeCandidatePurpose.Coverage, place, ProbeWeights.Baked(.02f, 1f, 0f, .5f, .15f, .15f));
            Assert.Greater(tinted, flat * ProbeWeights.Dominates, "so does the probe that holds another light's colour");
        }

        // A floor at y = 0 and a wall 2 m high along x = 0, the sun low over it from -x: its shadow ends 1 m from the wall
        // at a probe's height of 1 m.
        static float LowWall(Vector3 from, Vector3 direction, float length)
        {
            float best = float.MaxValue;
            if (direction.y < -1e-6f)
                best = -from.y / direction.y;
            if (Mathf.Abs(direction.x) > 1e-6f)
            {
                float t = -from.x / direction.x;
                float y = from.y + direction.y * t;
                if (t > 1e-6f && y >= 0f && y <= 2f)
                    best = Mathf.Min(best, t);
            }
            return best <= length ? best : -1f;
        }

        static readonly Vector3 Sunward = new Vector3(-1f, 1f, 0f);

        static float[] InTheOpen(float x) => ProbeWeights.Surroundings(LowWall, new Vector3(x, 1f, 0f), Sunward, 100f);

        [Test]
        public void APlaceInTheOpenAtTheEdgeOfTheSunsShadowWeighsMoreAndIsUnlikeTheOnesBesideIt()
        {
            const ProbeCandidatePurpose fill = ProbeCandidatePurpose.Coverage;
            var lit = InTheOpen(3f);
            var litToo = InTheOpen(3.4f);
            var edge = InTheOpen(1.2f);
            Assert.IsFalse(ProbeWeights.AtShadowEdge(lit));
            Assert.IsTrue(ProbeWeights.AtShadowEdge(edge), "lit, and half a metre towards the wall is shade");
            Assert.IsTrue(ProbeWeights.AtShadowEdge(InTheOpen(.8f)), "in the shade, and half a metre out is lit");
            Assert.IsFalse(ProbeWeights.AtShadowEdge(InTheOpen(.3f)), "deep in the shade: the point behind the wall is not its light");
            Assert.Greater(ProbeWeights.Weight(fill, edge), ProbeWeights.Weight(fill, lit) * ProbeWeights.Dominates);
            Assert.Greater(ProbeWeights.Change(edge, lit), ProbeWeights.StraightChange, "no straight run across a shadow's edge");
            Assert.Less(ProbeWeights.Change(lit, litToo), ProbeWeights.StraightChange);
            Assert.AreEqual(1f, ProbeWeights.Change(InTheOpen(1.2f), InTheOpen(.8f)), "a lit place and a shaded one are never alike");
            Assert.IsFalse(ProbeWeights.AtShadowEdge(ProbeWeights.Surroundings(LowWall, new Vector3(1.2f, 1f, 0f))), "no sun known: no edge");
        }

        [Test]
        public void TheFinalPassKeepsTheProbeInTheCornerAndMovesNeitherOfTwoThatDiffer()
        {
            var corner = Filler(.4f, .4f);
            var beside = Filler(.4f, .8f);
            var plan = ProbeFinalPass.Plan(new[] { beside, corner }, null, (probe, place) => true, null, null, default,
                place => ProbeWeights.Surroundings(CornerRoom, place));
            Assert.AreEqual(1, plan.Count);
            Assert.AreSame(beside.candidate, plan[0].candidate, "the lighter goes, also when it is the first of the two");
            Assert.IsNull(plan[0].kept, "the corner's probe stays where it is");
            Assert.Greater(ProbeWeights.Change(Around(.4f, .4f), Around(.4f, .8f)), ProbeWeights.StraightChange, "a corner and the wall beside it differ");
        }

        [Test]
        public void TheFinalPassPutsTwoAlikeOnAStraightRunBetweenThemAndTakesItBack()
        {
            var one = Filler(.4f, 6f);
            var other = Filler(.4f, 6.4f);
            var plan = ProbeFinalPass.Plan(new[] { one, other }, null, (probe, place) => true, null, null, default,
                place => ProbeWeights.Surroundings(CornerRoom, place));
            Assert.AreEqual(1, plan.Count);
            var change = plan[0];
            Assert.IsNotNull(change.kept);
            change.Apply();
            Assert.AreEqual(ProbeCandidateStatus.Rejected, change.candidate.status);
            Assert.That(change.kept.position.z, Is.EqualTo(6.2f).Within(1e-3f));
            Assert.That(change.kept.reason, Does.Contain("towards it"));
            change.Undo();
            Assert.AreEqual(ProbeCandidateStatus.Accepted, change.candidate.status);
            Assert.That(change.kept.position.z, Is.EqualTo(change.keptFrom.z).Within(1e-6f));
            Assert.AreEqual("placed", change.kept.reason);
        }

        [Test]
        public void AProbeThatMovedTowardsOneItTookTakesNoOtherSoEachChangeIsTakenBackOnItsOwn()
        {
            var middle = Filler(.4f, 6f);
            var near = Filler(.4f, 6.4f);
            var far = Filler(.4f, 5.5f);
            var plan = ProbeFinalPass.Plan(new[] { middle, near, far }, null, (probe, place) => true, null, null, default,
                place => ProbeWeights.Surroundings(CornerRoom, place));
            Assert.AreEqual(1, plan.Count(change => change.kept != null));
            Assert.IsFalse(plan.GroupBy(change => change.kept).Any(group => group.Key != null && group.Count() > 1));
            foreach (var change in plan) change.Apply();
            foreach (var change in plan) change.Undo();
            Assert.That(middle.candidate.position.z, Is.EqualTo(6f).Within(1e-6f));
            Assert.That(near.candidate.position.z, Is.EqualTo(6.4f).Within(1e-6f));
            Assert.That(far.candidate.position.z, Is.EqualTo(5.5f).Within(1e-6f));
        }

        [Test]
        public void WithNoPlacesReadTheFinalPassMergesByRankAndMovesNone()
        {
            var one = Filler(.4f, 6f);
            var other = Filler(.4f, 6.4f);
            var plan = ProbeFinalPass.Plan(new[] { one, other }, null, (probe, place) => true, null);
            Assert.AreEqual(1, plan.Count);
            Assert.IsNull(plan[0].kept);
        }

        static ProbeFinalPass.Probe Filler(float x, float z)
        {
            var position = new Vector3(x, 1f, z);
            var candidate = new ProbeCandidate { position = position, purpose = ProbeCandidatePurpose.Coverage, status = ProbeCandidateStatus.Accepted, reason = "placed" };
            return new ProbeFinalPass.Probe { position = position, candidate = candidate };
        }
    }
}
