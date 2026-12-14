using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    // VisibilityScene.Climbed: the floors parkour gets the player to, on synthetic NavMesh triangles (no physics: the wall
    // test is a delegate here).
    public sealed class VisibilityParkourTests
    {
        static ProbeTriangle T(Vector3 a, Vector3 b, Vector3 c) => new ProbeTriangle(a, b, c, Vector3.up, 0, false);

        // A floor quad of two triangles from (x0, y, z0) to (x1, y, z1).
        static IEnumerable<ProbeTriangle> Quad(float x0, float z0, float x1, float z1, float y = 0f)
        {
            Vector3 a = new Vector3(x0, y, z0), b = new Vector3(x0, y, z1), c = new Vector3(x1, y, z1), d = new Vector3(x1, y, z0);
            yield return T(a, b, c);
            yield return T(a, c, d);
        }

        static VisibilityScene.Parkour Reach(float climb = 2f, float gap = 2.4f, float drop = 4f) =>
            new VisibilityScene.Parkour { climb = climb, gap = gap, drop = drop, step = .4f };

        // The street from x 0 to 10; a NavMesh built from the colliders also walks it.
        static List<ProbeTriangle> Street() => new List<ProbeTriangle>(Quad(0, 0, 10, 10));

        static List<ProbeTriangle> Built(params IEnumerable<ProbeTriangle>[] parts)
        {
            var built = new List<ProbeTriangle>(Quad(0, 0, 10, 10));
            foreach (var part in parts) built.AddRange(part);
            return built;
        }

        [Test]
        public void BoxTopWithinClimbIsReachedAndTheStreetIsNotAddedTwice()
        {
            // A 1.5 m box standing at x 10.4..12, its top eroded by the agent's radius.
            var climbed = VisibilityScene.Climbed(Built(Quad(10.6f, 4, 11.8f, 6, 1.5f)), Street(), Reach());
            Assert.AreEqual(2, climbed.Count, "The box top is reached, the street's own floor is not added again.");
            Assert.IsTrue(climbed.TrueForAll(t => Mathf.Approximately(t.Center.y, 1.5f)));
        }

        [Test]
        public void LedgeHigherThanTheClimbIsNotReached()
        {
            var built = Built(Quad(10.6f, 4, 11.8f, 6, 3f));
            Assert.IsEmpty(VisibilityScene.Climbed(built, Street(), Reach(climb: 2f)), "A 3 m ledge is out of a 2 m climb.");
            Assert.IsNotEmpty(VisibilityScene.Climbed(built, Street(), Reach(climb: 3.5f)), "A 3.5 m climb gets onto it.");
        }

        [Test]
        public void RoofIsReachedFromABoxInTheSecondRound()
        {
            // A 1.5 m box, then a roof 3 m high one metre further: out of reach of the street, within reach of the box top.
            var box = Quad(10.6f, 4, 11.8f, 6, 1.5f);
            var roof = Quad(12.8f, 0, 20, 10, 3f);
            var climbed = VisibilityScene.Climbed(Built(box, roof), Street(), Reach());
            Assert.IsTrue(climbed.Exists(t => t.Center.y > 2.5f), "The roof is climbed onto from the box.");
            Assert.IsEmpty(VisibilityScene.Climbed(Built(roof), Street(), Reach()), "Without the box the roof is out of reach.");
        }

        [Test]
        public void GapJumpWithinReachOnlyAtTheSameHeight()
        {
            // A roof one can stand on, reached by a climb, and the next roof over a gap.
            var low = Quad(10.6f, 0, 14, 10, 1.8f);
            var near = Quad(16, 0, 20, 10, 1.8f);   // 2 m across
            var far = Quad(19, 0, 24, 10, 1.8f);    // 5 m across from the first roof
            Assert.IsTrue(VisibilityScene.Climbed(Built(low, near), Street(), Reach()).Exists(t => t.Center.x > 16f),
                "A 2 m gap is jumped.");
            Assert.IsFalse(VisibilityScene.Climbed(Built(low, far), Street(), Reach()).Exists(t => t.Center.x > 19f),
                "A 5 m gap is not.");
        }

        [Test]
        public void WithJumpOffNoGapIsCrossedButABoxIsStillClimbed()
        {
            // A floor at the street's height 0.35 m past a kerb the walk does not cross, and a 1.5 m box top 0.35 m past the edge.
            var across = Built(Quad(10.35f, 0, 20, 10, .05f));
            var box = Built(Quad(10.35f, 4, 11.8f, 6, 1.5f));
            var noJump = Reach(gap: 0f);
            Assert.IsEmpty(VisibilityScene.Climbed(across, Street(), noJump), "With Jump 0 a floor of the same height is not jumped to.");
            Assert.IsNotEmpty(VisibilityScene.Climbed(across, Street(), Reach()), "With a jump it is.");
            Assert.IsNotEmpty(VisibilityScene.Climbed(box, Street(), noJump), "A climb still takes the player onto the box.");
            var settings = new VisibilitySettings { jumpGap = 0f };
            Assert.AreEqual(0f, VisibilityScene.Parkour.For(settings, .2f).gap, "Jump 0 is no gap at all, not two agent radii.");
        }

        [Test]
        public void ADropOntoALowerFloorIsReachedWithinTheDrop()
        {
            // A sunken yard 3 m below the street, past a wall the walk does not cross.
            var yard = Quad(11, 0, 20, 10, -3f);
            Assert.IsNotEmpty(VisibilityScene.Climbed(Built(yard), Street(), Reach(drop: 4f)), "A 3 m drop is taken.");
            Assert.IsEmpty(VisibilityScene.Climbed(Built(yard), Street(), Reach(drop: 2f)), "Not with a 2 m drop.");
        }

        [Test]
        public void AWallInTheWayKeepsTheFloorOut()
        {
            var box = Built(Quad(10.6f, 4, 11.8f, 6, 1.5f));
            bool Wall(Vector3 from, Vector3 to) => (from.x - 10.3f) * (to.x - 10.3f) < 0f;
            Assert.IsEmpty(VisibilityScene.Climbed(box, Street(), Reach(), Wall), "A wall between the floors keeps the box top out.");
        }

        [Test]
        public void AJumpRoundTheEndOfALowWallIsFound()
        {
            // A platform past a short wall at x 10.3 (z 3.8 to 6.2): the nearest way is walled, a diagonal jump round its end is not.
            var platform = Built(Quad(11, 4, 12, 6, 1.5f));
            bool Wall(Vector3 from, Vector3 to)
            {
                if ((from.x - 10.3f) * (to.x - 10.3f) >= 0f) return false;
                float t = (10.3f - from.x) / (to.x - from.x);
                float z = from.z + t * (to.z - from.z);
                return z >= 3.8f && z <= 6.2f;
            }
            Assert.IsNotEmpty(VisibilityScene.Climbed(platform, Street(), Reach(), Wall), "The jump round the wall's end reaches the platform.");
            Assert.IsEmpty(VisibilityScene.Climbed(platform, Street(), Reach(), (a, b) => (a.x - 10.3f) * (b.x - 10.3f) < 0f),
                "A wall along the whole street keeps it out.");
        }

        [Test]
        public void ARaisedFloorOnTheUnwalkableSectorIsClimbedOnto()
        {
            // A container's floor on a truck's bed: a bot's graph marks it unwalkable, a player vaults onto it.
            var top = Quad(10.6f, 4, 11.8f, 6, 1.5f);
            var unwalkable = new List<ProbeTriangle>(Quad(10.6f, 4, 11.8f, 6, 1.5f));
            var climbed = VisibilityScene.Climbed(Built(top), Street(), Reach(), null, unwalkable);
            Assert.IsNotEmpty(climbed, "A floor 1.5 m up is climbed onto, unwalkable for bots or not.");
            Assert.IsTrue(climbed.TrueForAll(t => t.Center.y > 1f), "The street is not added again.");
        }

        [Test]
        public void AnUnwalkableFloorWithinAStepIsLeftOut()
        {
            // Ground the author fenced off, 0.3 m over the street (under UnwalkableClimb): no climb, so it stays out.
            var yard = Quad(10.6f, 4, 14, 8, .3f);
            var unwalkable = new List<ProbeTriangle>(Quad(10.6f, 4, 14, 8, .3f));
            Assert.IsEmpty(VisibilityScene.Climbed(Built(yard), Street(), Reach(), null, unwalkable));
        }

        [Test]
        public void AnUnwalkableFloorIsNeitherJumpedNorDroppedOnto()
        {
            // A roof climbed onto, then a lower unwalkable floor beyond: only a climb up reaches the unwalkable part.
            var roof = Quad(10.6f, 4, 12, 6, 1.8f);
            var lower = Quad(13, 4, 15, 6, .9f);
            var unwalkable = new List<ProbeTriangle>(Quad(13, 4, 15, 6, .9f));
            var climbed = VisibilityScene.Climbed(Built(roof, lower), Street(), Reach(climb: 2f), null, unwalkable);
            Assert.IsTrue(climbed.Exists(t => t.Center.y > 1.5f), "The roof is climbed onto.");
            Assert.IsFalse(climbed.Exists(t => Mathf.Abs(t.Center.y - .9f) < .05f), "The unwalkable floor below it is not dropped onto.");
        }

        [Test]
        public void TheUnwalkableFloorNextToAWalkedOneStaysOut()
        {
            // Ground at the street's own height 0.35 m past a kerb the walk does not cross: a jump reaches it while a bot's
            // graph walks it, and nothing does once the graph marks it unwalkable (the author's "no one goes here").
            var beside = Quad(10.35f, 0, 20, 10, .05f);
            Assert.IsNotEmpty(VisibilityScene.Climbed(Built(beside), Street(), Reach()),
                "Walkable for bots, the ground past the kerb is jumped to.");
            var unwalkable = new List<ProbeTriangle>(Quad(10.35f, 0, 20, 10, .05f));
            Assert.IsEmpty(VisibilityScene.Climbed(Built(beside), Street(), Reach(), null, unwalkable),
                "Unwalkable, the same ground is not jumped to.");
            var partly = new List<ProbeTriangle>(Quad(15, 0, 20, 10, .05f));
            Assert.IsFalse(VisibilityScene.Climbed(Built(Quad(10.35f, 0, 14, 10, .05f), Quad(15, 0, 20, 10, .05f)), Street(), Reach(),
                null, partly).Exists(t => t.Center.x > 15f), "Nor is an unwalkable strip walked onto from ground the jump reached.");
        }

        [Test]
        public void ARoomOnTheLevelsFloorIsLeftToTheWalk()
        {
            // A room on the street's own floor, past a door: Walk into rooms decides it, not parkour.
            var room = Quad(10, 0, 20, 10);
            Assert.IsEmpty(VisibilityScene.Climbed(Built(room), Street(), Reach()));
        }

        [Test]
        public void SettingsReachSpansTheAgentsRadiusTwice()
        {
            var settings = new VisibilitySettings { climbHeight = 2f, jumpGap = 2f, dropHeight = 4f };
            var reach = VisibilityScene.Parkour.For(settings, .2f);
            Assert.AreEqual(2.4f, reach.gap, 1e-5f);
            Assert.AreEqual(.4f, reach.step, 1e-5f);
            Assert.AreEqual(2f, reach.climb, 1e-5f);
            Assert.AreEqual(4f, reach.drop, 1e-5f);
            settings.parkour = false;
            Assert.AreNotEqual(VisibilityWalking.Key(new VisibilitySettings()), VisibilityWalking.Key(settings),
                "Turning parkour off reads the walking again.");
        }

        [Test]
        public void DefaultsFollowTheGamesControllerAndTheRadiusReadsTheWalkingAgain()
        {
            var settings = new VisibilitySettings();
            Assert.AreEqual(.45f, settings.playerRadius, 1e-5f, "The controller's capsule radius.");
            Assert.AreEqual(.8f, settings.jumpHeight, 1e-5f, "4 m/s up against gravity 10 tops at 0.8 m.");
            Assert.AreEqual(.9f, VisibilityScene.Parkour.For(settings, settings.playerRadius).step, 1e-5f);
            var thin = settings.Clone();
            thin.playerRadius = .2f;
            Assert.AreNotEqual(VisibilityWalking.Key(settings), VisibilityWalking.Key(thin), "A new radius reads the walking again.");
        }
    }
}
