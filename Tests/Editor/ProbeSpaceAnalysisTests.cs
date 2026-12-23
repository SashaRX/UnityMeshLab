using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public sealed class ProbeSpaceAnalysisTests
    {
        private static readonly Matrix4x4[] Worlds =
        {
            Matrix4x4.identity,
            Matrix4x4.TRS(new Vector3(10f, 1f, -5f), Quaternion.Euler(0f, 37f, 0f), Vector3.one),
        };

        [TestCaseSource(nameof(Worlds))]
        public void ClosedRoomsHaveNoLeak(Matrix4x4 world)
        {
            var (scene, analysis) = Analyze(world);
            Assert.AreEqual(0, analysis.LeakCells);
            Assert.IsTrue(State(analysis, scene, new Vector3(2f, 1f, 1.5f), ProbeCellStates.Free));
        }

        [TestCaseSource(nameof(Worlds))]
        public void HoleInCeilingIsReportedAsLeak(Matrix4x4 world)
        {
            var (_, analysis) = Analyze(world, ceilingHole: true);
            Assert.Greater(analysis.LeakCells, 0);
            Assert.IsNotEmpty(analysis.LeakSamples);
        }

        [TestCaseSource(nameof(Worlds))]
        public void ZeroThicknessPartitionIsNotCrossed(Matrix4x4 world)
        {
            // The west half stands on a platform half a metre up: the room's air starts in the east half alone (a compartment at
            // another height is no start of its own), so air in the west half would have come through the partition.
            var scene = ProbeTestGeometry.Rooms(world, closedDoor: true, partition: true);
            scene.Box(new Vector3(0f, 0f, 0f), new Vector3(2f, .5f, 3f), 0);
            var analysis = ProbeSpaceAnalysis.Run(scene.Triangles, scene.Sources, scene.Triangles, new[] { "Area_A" }, scene.WorldBounds(.3f),
                ProbeSpaceSettings.Prone(), CancellationToken.None);
            Assert.IsTrue(State(analysis, scene, new Vector3(3.5f, 1.5f, 1.5f), ProbeCellStates.Free), "The east half is the room's air");
            Assert.IsFalse(State(analysis, scene, new Vector3(.5f, 1.5f, 1.5f), ProbeCellStates.Free), "Free space must stay on one side of the partition.");
        }

        [TestCaseSource(nameof(Worlds))]
        public void GapBehindWardrobeIsFreeButNotReachable(Matrix4x4 world)
        {
            var (scene, analysis) = Analyze(world);
            var gap = new Vector3(3.55f, 1f, .12f);
            Assert.IsTrue(State(analysis, scene, gap, ProbeCellStates.Free));
            Assert.IsFalse(State(analysis, scene, gap, ProbeCellStates.Reachable));
            Assert.IsTrue(State(analysis, scene, new Vector3(2.8f, 1f, 1.5f), ProbeCellStates.Reachable));
        }

        [TestCaseSource(nameof(Worlds))]
        public void UnderTableIsReachableOnlyForLowPose(Matrix4x4 world)
        {
            var under = new Vector3(1.5f, .3f, 1.4f);
            var (proneScene, prone) = Analyze(world);
            Assert.IsTrue(State(prone, proneScene, under, ProbeCellStates.Reachable));
            var (standScene, stand) = Analyze(world, settings: ProbeSpaceSettings.Stand());
            Assert.IsFalse(State(stand, standScene, under, ProbeCellStates.Reachable));
        }

        [TestCaseSource(nameof(Worlds))]
        public void PodiumAboveStepIsNotStoodOnButItsAirIsReachable(Matrix4x4 world)
        {
            var (scene, analysis) = Analyze(world);
            Assert.IsFalse(State(analysis, scene, new Vector3(.5f, .52f, 2.6f), ProbeCellStates.ReachableStanding));
            Assert.IsTrue(State(analysis, scene, new Vector3(.5f, 1.2f, 2.6f), ProbeCellStates.Reachable), "Open air over the podium");
        }

        [TestCaseSource(nameof(Worlds))]
        public void AirOverFurnitureIsReachableButNarrowGapsAreNot(Matrix4x4 world)
        {
            var (scene, analysis) = Analyze(world);
            Assert.IsTrue(State(analysis, scene, new Vector3(1.5f, 1.4f, 1.4f), ProbeCellStates.Reachable), "Over the table");
            Assert.IsTrue(State(analysis, scene, new Vector3(3.55f, 2.4f, .55f), ProbeCellStates.Reachable), "0.7 m between the wardrobe and the ceiling");
            Assert.IsFalse(State(analysis, scene, new Vector3(3.55f, 1f, .12f), ProbeCellStates.Reachable), "0.25 m behind the wardrobe");
        }

        [TestCaseSource(nameof(Worlds))]
        public void OpenDoorwayGivesPortalAndReachesNextRoom(Matrix4x4 world)
        {
            var (scene, analysis) = Analyze(world);
            Assert.IsTrue(State(analysis, scene, new Vector3(2f, 1f, 4.7f), ProbeCellStates.Reachable), "Room B over a 0.15 m step");
            var portal = analysis.Portals.Single();
            CollectionAssert.AreEquivalent(new[] { "Area_A", "Area_B" }, new[] { analysis.Zones[portal.zoneA].name, analysis.Zones[portal.zoneB].name });
        }

        [TestCaseSource(nameof(Worlds))]
        public void NarrowGapUnderThresholdIsSealedNotLeak(Matrix4x4 world)
        {
            var (scene, analysis) = Analyze(world, thresholdGap: true);
            Assert.AreEqual(0, analysis.LeakCells);
            Assert.IsTrue(State(analysis, scene, new Vector3(2f, 1f, 4.7f), ProbeCellStates.Reachable), "Room B across the sealed threshold");
            Assert.AreEqual(1, analysis.Portals.Count);
        }

        [TestCaseSource(nameof(Worlds))]
        public void InnerCornersStayFreeAfterSealing(Matrix4x4 world)
        {
            var (scene, analysis) = Analyze(world);
            Assert.IsTrue(State(analysis, scene, new Vector3(3.94f, 1f, 2.94f), ProbeCellStates.Free));
        }

        [TestCaseSource(nameof(Worlds))]
        public void ClosedDoorStopsReachAndPortal(Matrix4x4 world)
        {
            var (scene, analysis) = Analyze(world, closedDoor: true);
            Assert.IsFalse(State(analysis, scene, new Vector3(2f, 1f, 4.7f), ProbeCellStates.Reachable));
            Assert.IsEmpty(analysis.Portals);
            Assert.AreEqual(0, analysis.LeakCells);
        }

        [TestCaseSource(nameof(Worlds))]
        public void InvisibleWallStopsWalkingButNotFreeSpace(Matrix4x4 world)
        {
            var (scene, analysis) = Analyze(world, colliders: ProbeTestGeometry.Rooms(world, closedDoor: true));
            var roomB = new Vector3(2f, 1f, 4.7f);
            Assert.IsTrue(State(analysis, scene, roomB, ProbeCellStates.Free), "The doorway is visibly open");
            Assert.IsFalse(State(analysis, scene, roomB, ProbeCellStates.Reachable), "A collider closes it for the player");
            Assert.IsEmpty(analysis.Portals);
        }

        [TestCaseSource(nameof(Worlds))]
        public void PropWithoutColliderIsWalkedThrough(Matrix4x4 world)
        {
            var (scene, analysis) = Analyze(world, settings: ProbeSpaceSettings.Stand(), colliders: ProbeTestGeometry.Rooms(world, table: false));
            Assert.IsTrue(State(analysis, scene, new Vector3(1.5f, .3f, 1.4f), ProbeCellStates.Reachable), "Under a table the player walks through");
            Assert.IsFalse(State(analysis, scene, new Vector3(1.5f, .72f, 1.4f), ProbeCellStates.Reachable), "The visible table top still is no free space");
        }

        [Test]
        public void SelectedZoneWithoutArchitectureFailsLoudly()
        {
            var scene = ProbeTestGeometry.Rooms(Matrix4x4.identity);
            Assert.Throws<System.InvalidOperationException>(() =>
                ProbeSpaceAnalysis.Run(scene.Triangles, scene.Sources, scene.Triangles, new[] { "Area_Missing" }, scene.WorldBounds(.3f), new ProbeSpaceSettings(), CancellationToken.None));
        }

        // A room under a wider slab with an attic over it, the roof filed under the room: the air on the slab has the room's own
        // ceiling below it, lies inside the room's box and is larger than the floor, but the room starts from its floor.
        [TestCaseSource(nameof(Worlds))]
        public void RoomUnderALargerSpaceStartsFromItsOwnFloor(Matrix4x4 world)
        {
            var scene = new ProbeTestGeometry(world);
            int low = scene.Source("Area_Low", true, "ShellLow", 8.4f, 3f);
            int attic = scene.Source("Area_Attic", true, "ShellAttic", 8.4f, 3f);
            scene.Box(new Vector3(-.2f, -.2f, -.2f), new Vector3(4.2f, 0f, 3.2f), low);
            scene.Box(new Vector3(-.2f, 0f, -.2f), new Vector3(0f, 2.7f, 3.2f), low);
            scene.Box(new Vector3(4f, 0f, -.2f), new Vector3(4.2f, 2.7f, 3.2f), low);
            scene.Box(new Vector3(0f, 0f, -.2f), new Vector3(4f, 2.7f, 0f), low);
            scene.Box(new Vector3(0f, 0f, 3f), new Vector3(4f, 2.7f, 3.2f), low);
            // The slab over the room reaches 2 m past its walls on every side.
            scene.Box(new Vector3(-2.2f, 2.7f, -2.2f), new Vector3(6.2f, 2.9f, 5.2f), low);
            scene.Box(new Vector3(-2.2f, 2.9f, -2.2f), new Vector3(-2f, 5.5f, 5.2f), attic);
            scene.Box(new Vector3(6f, 2.9f, -2.2f), new Vector3(6.2f, 5.5f, 5.2f), attic);
            scene.Box(new Vector3(-2f, 2.9f, -2.2f), new Vector3(6f, 5.5f, -2f), attic);
            scene.Box(new Vector3(-2f, 2.9f, 5f), new Vector3(6f, 5.5f, 5.2f), attic);
            // The roof is filed under the room too, so the room's box takes in the attic.
            scene.Box(new Vector3(-2.2f, 5.5f, -2.2f), new Vector3(6.2f, 5.7f, 5.2f), low);

            var analysis = ProbeSpaceAnalysis.Run(scene.Triangles, scene.Sources, scene.Triangles, new[] { "Area_Low" }, scene.WorldBounds(.3f),
                ProbeSpaceSettings.Prone(), CancellationToken.None);

            Assert.IsTrue(State(analysis, scene, new Vector3(2f, 1f, 1.5f), ProbeCellStates.Free), "The room's own air");
            Assert.IsTrue(State(analysis, scene, new Vector3(2f, .3f, 1.5f), ProbeCellStates.Reachable), "The room's own floor");
            Assert.IsFalse(State(analysis, scene, new Vector3(2f, 3.9f, 1.5f), ProbeCellStates.Free), "Not the attic over it");
        }

        // The same room under a slab wide enough that the standing cells on it outnumber the room's floor many times over: the
        // walk still starts on the floor under the room's free air, not on the slab.
        [TestCaseSource(nameof(Worlds))]
        public void RoomUnderAWideSlabIsWalkedFromItsOwnFloor(Matrix4x4 world)
        {
            var scene = new ProbeTestGeometry(world);
            int low = scene.Source("Area_Low", true, "ShellLow", 12.4f, 3f);
            int attic = scene.Source("Area_Attic", true, "ShellAttic", 8.4f, 3f);
            scene.Box(new Vector3(-.2f, -.2f, -.2f), new Vector3(4.2f, 0f, 3.2f), low);
            scene.Box(new Vector3(-.2f, 0f, -.2f), new Vector3(0f, 2.7f, 3.2f), low);
            scene.Box(new Vector3(4f, 0f, -.2f), new Vector3(4.2f, 2.7f, 3.2f), low);
            scene.Box(new Vector3(0f, 0f, -.2f), new Vector3(4f, 2.7f, 0f), low);
            scene.Box(new Vector3(0f, 0f, 3f), new Vector3(4f, 2.7f, 3.2f), low);
            // The slab reaches 4 m past the walls; the attic on it and its roof only 2 m.
            scene.Box(new Vector3(-4.2f, 2.7f, -4.2f), new Vector3(8.2f, 2.9f, 7.2f), low);
            scene.Box(new Vector3(-2.2f, 2.9f, -2.2f), new Vector3(-2f, 5.5f, 5.2f), attic);
            scene.Box(new Vector3(6f, 2.9f, -2.2f), new Vector3(6.2f, 5.5f, 5.2f), attic);
            scene.Box(new Vector3(-2f, 2.9f, -2.2f), new Vector3(6f, 5.5f, -2f), attic);
            scene.Box(new Vector3(-2f, 2.9f, 5f), new Vector3(6f, 5.5f, 5.2f), attic);
            scene.Box(new Vector3(-2.2f, 5.5f, -2.2f), new Vector3(6.2f, 5.7f, 5.2f), low);

            var analysis = ProbeSpaceAnalysis.Run(scene.Triangles, scene.Sources, scene.Triangles, new[] { "Area_Low" }, scene.WorldBounds(.3f),
                ProbeSpaceSettings.Prone(), CancellationToken.None);

            Assert.IsTrue(State(analysis, scene, new Vector3(2f, 1f, 1.5f), ProbeCellStates.Free), "The room's own air");
            Assert.IsTrue(State(analysis, scene, new Vector3(2f, .3f, 1.5f), ProbeCellStates.Reachable), "The room's own floor");
            Assert.Greater(analysis.Zones.First(zone => zone.name == "Area_Low").reachableCells, 0, "The room is walked");
        }

        // Level_Plan's Military_Tent_A_3: a tent on the street's asphalt. Its walls and roof are its shell, the ground under it is
        // no architecture, and the player walks in through its door. Its air is its volume and it is walked from inside.
        [TestCaseSource(nameof(Worlds))]
        public void ARoomStandingOnTheGroundIsWalkedOverThatGround(Matrix4x4 world)
        {
            var scene = new ProbeTestGeometry(world);
            int ground = scene.Source(null, false, "Asphalt", 20f, .2f);
            int tent = scene.Source("Area_Tent", true, "ShellTent", 8f, .1f);
            scene.Box(new Vector3(-6f, -.2f, -6f), new Vector3(10f, 0f, 9f), ground);
            scene.Box(new Vector3(-.2f, 0f, -.2f), new Vector3(0f, 2.7f, 3.2f), tent);
            scene.Box(new Vector3(4f, 0f, -.2f), new Vector3(4.2f, 2.7f, 3.2f), tent);
            scene.Box(new Vector3(0f, 0f, 3f), new Vector3(4f, 2.7f, 3.2f), tent);
            // The front has a door 1 m wide.
            scene.Box(new Vector3(0f, 0f, -.2f), new Vector3(1.5f, 2.7f, 0f), tent);
            scene.Box(new Vector3(2.5f, 0f, -.2f), new Vector3(4f, 2.7f, 0f), tent);
            scene.Box(new Vector3(1.5f, 2f, -.2f), new Vector3(2.5f, 2.7f, 0f), tent);
            scene.Box(new Vector3(-.2f, 2.7f, -.2f), new Vector3(4.2f, 2.9f, 3.2f), tent);

            var analysis = ProbeSpaceAnalysis.Run(scene.Triangles, scene.Sources, scene.Triangles, new[] { "Area_Tent" }, scene.WorldBounds(.3f),
                ProbeSpaceSettings.Prone(), CancellationToken.None);
            var zone = analysis.Zones.First(room => room.name == "Area_Tent");
            string seen = $"on ground {zone.onGround}, free seed {zone.hasFreeSeed}, reach seed {zone.hasReachSeed}, free {zone.freeCells}, "
                + $"reachable {zone.reachableCells}, standing {zone.standingCells}";

            Assert.IsTrue(zone.onGround, "The tent stands on the ground: " + seen);
            Assert.IsTrue(State(analysis, scene, new Vector3(2f, 1f, 1.5f), ProbeCellStates.Free), "The tent's air: " + seen);
            Assert.IsTrue(State(analysis, scene, new Vector3(2f, .3f, 1.5f), ProbeCellStates.Reachable), "Walked over the asphalt: " + seen);
            Assert.Greater(zone.reachableCells, 0, "The tent is walked: " + seen);
            Assert.IsFalse(State(analysis, scene, new Vector3(2f, 1f, -3f), ProbeCellStates.Free), "Not the street in front of it: " + seen);
        }

        // A building on the same ground keeps its own floor: the ground under its eaves is no part of it.
        [TestCaseSource(nameof(Worlds))]
        public void TheGroundUnderABuildingsEavesStaysOutside(Matrix4x4 world)
        {
            var scene = new ProbeTestGeometry(world);
            int ground = scene.Source(null, false, "Asphalt", 20f, .2f);
            int house = scene.Source("Area_House", true, "ShellHouse", 8f, .2f);
            scene.Box(new Vector3(-6f, -.4f, -6f), new Vector3(10f, -.2f, 9f), ground);
            scene.Box(new Vector3(-.2f, -.2f, -.2f), new Vector3(4.2f, 0f, 3.2f), house);
            scene.Box(new Vector3(-.2f, 0f, -.2f), new Vector3(0f, 2.7f, 3.2f), house);
            scene.Box(new Vector3(4f, 0f, -.2f), new Vector3(4.2f, 2.7f, 3.2f), house);
            scene.Box(new Vector3(0f, 0f, -.2f), new Vector3(4f, 2.7f, 0f), house);
            scene.Box(new Vector3(0f, 0f, 3f), new Vector3(4f, 2.7f, 3.2f), house);
            // The roof reaches 1 m past the walls on every side.
            scene.Box(new Vector3(-1.2f, 2.7f, -1.2f), new Vector3(5.2f, 2.9f, 4.2f), house);

            var analysis = ProbeSpaceAnalysis.Run(scene.Triangles, scene.Sources, scene.Triangles, new[] { "Area_House" }, scene.WorldBounds(.3f),
                ProbeSpaceSettings.Prone(), CancellationToken.None);
            var zone = analysis.Zones.First(room => room.name == "Area_House");

            Assert.IsFalse(zone.onGround, "The house has a floor of its own");
            Assert.IsTrue(State(analysis, scene, new Vector3(2f, 1f, 1.5f), ProbeCellStates.Free), "The house's air");
            Assert.AreEqual(ProbeSpaceAnalysis.NoFloor, analysis.ZoneBelow[Cell(analysis, scene, new Vector3(-.7f, 1f, 1.5f))], "Under the eaves is no floor of the house");
        }

        // Level_Plan's FairStall: stalls in a row behind one front, read as one room, their floors at one height. Each stall
        // has the room's air, and with no read of where the player gets to the room is walked from one of them.
        [TestCaseSource(nameof(Worlds))]
        public void ARoomOfTwoCompartmentsIsWalkedWhereItsAirIs(Matrix4x4 world)
        {
            var scene = new ProbeTestGeometry(world);
            int stalls = scene.Source("Area_Stalls", true, "ShellStalls", 8.4f, .2f);
            scene.Box(new Vector3(-.2f, -.2f, -.2f), new Vector3(8.2f, 0f, 3.2f), stalls);
            scene.Box(new Vector3(-.2f, 0f, -.2f), new Vector3(0f, 2.7f, 3.2f), stalls);
            scene.Box(new Vector3(8f, 0f, -.2f), new Vector3(8.2f, 2.7f, 3.2f), stalls);
            scene.Box(new Vector3(0f, 0f, -.2f), new Vector3(8f, 2.7f, 0f), stalls);
            scene.Box(new Vector3(0f, 0f, 3f), new Vector3(8f, 2.7f, 3.2f), stalls);
            scene.Box(new Vector3(5f, 0f, 0f), new Vector3(5.2f, 2.7f, 3f), stalls);
            scene.Box(new Vector3(-.2f, 2.7f, -.2f), new Vector3(8.2f, 2.9f, 3.2f), stalls);
            // The larger stall's shelves, 30 cm apart from the floor to 30 cm under the roof, stop the player on all but a strip
            // 1 m wide by the partition. Colliders are surfaces: one solid block would be hollow, and stood in.
            var props = new ProbeTestGeometry(world);
            int shelves = props.Source(null, false, "Shelves", 4f, .02f);
            for (int k = 1; k <= 8; k++)
                props.Box(new Vector3(0f, k * .3f, 0f), new Vector3(4f, k * .3f + .02f, 3f), shelves);

            var analysis = ProbeSpaceAnalysis.Run(scene.Triangles, scene.Sources, scene.Triangles.Concat(props.Triangles).ToArray(), new[] { "Area_Stalls" },
                scene.WorldBounds(.3f), ProbeSpaceSettings.Prone(), CancellationToken.None);
            var zone = analysis.Zones.First(room => room.name == "Area_Stalls");
            string seen = $"free seed {zone.hasFreeSeed}, reach seed {zone.hasReachSeed}, free {zone.freeCells}, reachable {zone.reachableCells}, "
                + $"standing {zone.standingCells}, closed {zone.closedToPlayer}";

            Assert.IsTrue(State(analysis, scene, new Vector3(2f, 1f, 1.5f), ProbeCellStates.Free), "The room's air is in the larger stall: " + seen);
            Assert.IsTrue(State(analysis, scene, new Vector3(6.6f, 1f, 1.5f), ProbeCellStates.Free), "And in the next one: each compartment has it: " + seen);
            Assert.Greater(zone.reachableCells, 0, "The room is walked: " + seen);
        }

        // Level_Plan's FairStall with the player's space read first: stalls in a row read as one room, each closed off from the
        // next, the player let into some. Each stall has the room's air; the walk starts in the stalls the player gets to and
        // in no other, and one reached place by a shut door is no way in.
        [TestCaseSource(nameof(Worlds))]
        public void ARoomOfCompartmentsIsWalkedInThoseThePlayerGetsTo(Matrix4x4 world)
        {
            var scene = new ProbeTestGeometry(world);
            int stalls = scene.Source("Area_Stalls", true, "ShellStalls", 12.4f, .2f);
            scene.Box(new Vector3(-.2f, -.2f, -.2f), new Vector3(12.2f, 0f, 3.2f), stalls);
            scene.Box(new Vector3(-.2f, 0f, -.2f), new Vector3(0f, 2.7f, 3.2f), stalls);
            scene.Box(new Vector3(12f, 0f, -.2f), new Vector3(12.2f, 2.7f, 3.2f), stalls);
            scene.Box(new Vector3(0f, 0f, -.2f), new Vector3(12f, 2.7f, 0f), stalls);
            scene.Box(new Vector3(0f, 0f, 3f), new Vector3(12f, 2.7f, 3.2f), stalls);
            scene.Box(new Vector3(3.9f, 0f, 0f), new Vector3(4.1f, 2.7f, 3f), stalls);
            scene.Box(new Vector3(7.9f, 0f, 0f), new Vector3(8.1f, 2.7f, 3f), stalls);
            scene.Box(new Vector3(-.2f, 2.7f, -.2f), new Vector3(12.2f, 2.9f, 3.2f), stalls);

            // The player gets all over the first stall, to one place of the second, nowhere in the third.
            var floors = new List<Vector3>();
            for (float x = .5f; x < 3.9f; x += .5f)
                for (float z = .5f; z < 3f; z += .5f)
                    floors.Add(scene.At(new Vector3(x, 0f, z)));
            floors.Add(scene.At(new Vector3(6f, 0f, 1.5f)));
            var entered = new ProbeEnteredFloors { Floors = floors.ToArray(), Spacing = .5f };

            var analysis = ProbeSpaceAnalysis.Run(scene.Triangles, scene.Sources, scene.Triangles, new[] { "Area_Stalls" }, scene.WorldBounds(.3f),
                ProbeSpaceSettings.Prone(), CancellationToken.None, entered: entered);
            var zone = analysis.Zones.First(room => room.name == "Area_Stalls");
            string seen = $"free seed {zone.hasFreeSeed}, reach seed {zone.hasReachSeed}, free {zone.freeCells}, reachable {zone.reachableCells}, "
                + $"standing {zone.standingCells}, closed {zone.closedToPlayer}";

            foreach (float x in new[] { 2f, 6f, 10f })
                Assert.IsTrue(State(analysis, scene, new Vector3(x, 1f, 1.5f), ProbeCellStates.Free), $"Each stall has the room's air, x {x}: " + seen);
            Assert.IsTrue(State(analysis, scene, new Vector3(2f, .3f, 1.5f), ProbeCellStates.Reachable), "The stall the player gets to is walked: " + seen);
            Assert.IsFalse(State(analysis, scene, new Vector3(6f, .3f, 1.5f), ProbeCellStates.Reachable), "One reached place is no way in: " + seen);
            Assert.IsFalse(State(analysis, scene, new Vector3(10f, .3f, 1.5f), ProbeCellStates.Reachable), "The locked stall is not walked: " + seen);

            // The player gets nowhere in a room read from the structure alone: no walk starts, and the room is taken by its
            // enclosed air as a closed one.
            var none = new ProbeEnteredFloors { Floors = new Vector3[0], Spacing = .5f };
            none.Guessed.Add("Area_Stalls");
            var nowhere = ProbeSpaceAnalysis.Run(scene.Triangles, scene.Sources, scene.Triangles, new[] { "Area_Stalls" }, scene.WorldBounds(.3f),
                ProbeSpaceSettings.Prone(), CancellationToken.None, entered: none);
            var shut = nowhere.Zones.First(room => room.name == "Area_Stalls");
            Assert.IsFalse(shut.hasReachSeed, "Nobody gets in: no start");
            Assert.IsTrue(shut.closedToPlayer, "A closed room");

            // The same room named by the level (a basement behind a door the read does not open): it is walked as without the read.
            var named = ProbeSpaceAnalysis.Run(scene.Triangles, scene.Sources, scene.Triangles, new[] { "Area_Stalls" }, scene.WorldBounds(.3f),
                ProbeSpaceSettings.Prone(), CancellationToken.None, entered: new ProbeEnteredFloors { Floors = new Vector3[0], Spacing = .5f });
            var basement = named.Zones.First(room => room.name == "Area_Stalls");
            Assert.IsTrue(basement.hasReachSeed, "A named room keeps its start");
            Assert.IsFalse(basement.closedToPlayer, "And is walked");
        }

        // Level_Plan's FairStall and the garage's Area_Service: closed rooms with nothing for the player to stand on inside. Their
        // enclosed air is their volume, so their corners and their fill get probes.
        [TestCaseSource(nameof(Worlds))]
        public void ARoomThePlayerNeverStandsInIsTakenByItsEnclosedAir(Matrix4x4 world)
        {
            var scene = new ProbeTestGeometry(world);
            int stall = scene.Source("Area_Stall", true, "ShellStall", 12.4f, 3f);
            scene.Box(new Vector3(-.2f, -.2f, -.2f), new Vector3(4.2f, 0f, 3.2f), stall);
            scene.Box(new Vector3(-.2f, 0f, -.2f), new Vector3(0f, 2.7f, 3.2f), stall);
            scene.Box(new Vector3(4f, 0f, -.2f), new Vector3(4.2f, 2.7f, 3.2f), stall);
            scene.Box(new Vector3(0f, 0f, -.2f), new Vector3(4f, 2.7f, 0f), stall);
            scene.Box(new Vector3(0f, 0f, 3f), new Vector3(4f, 2.7f, 3.2f), stall);
            scene.Box(new Vector3(-.2f, 2.7f, -.2f), new Vector3(4.2f, 2.9f, 3.2f), stall);

            // Its props' colliders are shelves 30 cm apart from wall to wall, up to 30 cm under the roof: the shell stops the
            // player too, and the prone pose (50 cm) fits between none of them.
            var props = new ProbeTestGeometry(world);
            int shelves = props.Source(null, false, "Shelves", 4f, .02f);
            for (int k = 1; k <= 8; k++)
                props.Box(new Vector3(0f, k * .3f, 0f), new Vector3(4f, k * .3f + .02f, 3f), shelves);
            var closed = ProbeSpaceAnalysis.Run(scene.Triangles, scene.Sources, scene.Triangles.Concat(props.Triangles).ToArray(), new[] { "Area_Stall" },
                scene.WorldBounds(.3f), ProbeSpaceSettings.Prone(), CancellationToken.None);
            var zone = closed.Zones.First(room => room.name == "Area_Stall");
            string Seen(ProbeSpaceZone room) => $"free seed {room.hasFreeSeed}, reach seed {room.hasReachSeed}, free {room.freeCells}, leak {room.leakCells}, "
                + $"reachable {room.reachableCells}, standing {room.standingCells}, closed {room.closedToPlayer}";

            Assert.IsFalse(zone.hasReachSeed, "The player stands nowhere: " + Seen(zone));
            Assert.IsTrue(zone.closedToPlayer, "The room is taken by its air: " + Seen(zone));
            Assert.IsTrue(State(closed, scene, new Vector3(2f, 2.6f, 1.5f), ProbeCellStates.Reachable), "Its air free of colliders is its volume: " + Seen(zone));
            Assert.IsFalse(State(closed, scene, new Vector3(2f, 1.21f, 1.5f), ProbeCellStates.Reachable), "Never inside a collider");

            // With no collider at all the room still has a volume, walked or taken by its air.
            var bare = ProbeSpaceAnalysis.Run(scene.Triangles, scene.Sources, new ProbeTriangle[0], new[] { "Area_Stall" }, scene.WorldBounds(.3f),
                ProbeSpaceSettings.Prone(), CancellationToken.None);
            var bareZone = bare.Zones.First(room => room.name == "Area_Stall");
            Assert.IsTrue(State(bare, scene, new Vector3(2f, 1f, 1.5f), ProbeCellStates.Reachable), "No collider: " + Seen(bareZone));

            // With its own shell as the colliders the room is walked as before and is no closed room.
            var walked = ProbeSpaceAnalysis.Run(scene.Triangles, scene.Sources, scene.Triangles, new[] { "Area_Stall" }, scene.WorldBounds(.3f),
                ProbeSpaceSettings.Prone(), CancellationToken.None);
            Assert.IsFalse(walked.Zones.First(room => room.name == "Area_Stall").closedToPlayer);
        }

        // A room with a wall missing is open ground under a roof, whatever air it holds behind the opening: the open cells
        // are one layer, measured as an area of the shell.
        [TestCaseSource(nameof(Worlds))]
        public void ARoomWithAWallMissingIsNotTakenByItsAir(Matrix4x4 world)
        {
            var scene = new ProbeTestGeometry(world);
            int shed = scene.Source("Area_Shed", true, "ShellShed", 12.4f, 3f);
            scene.Box(new Vector3(-.2f, -.2f, -.2f), new Vector3(4.2f, 0f, 3.2f), shed);
            scene.Box(new Vector3(-.2f, 0f, -.2f), new Vector3(0f, 2.7f, 3.2f), shed);
            scene.Box(new Vector3(4f, 0f, -.2f), new Vector3(4.2f, 2.7f, 3.2f), shed);
            scene.Box(new Vector3(0f, 0f, 3f), new Vector3(4f, 2.7f, 3.2f), shed);
            scene.Box(new Vector3(-.2f, 2.7f, -.2f), new Vector3(4.2f, 2.9f, 3.2f), shed);

            var open = ProbeSpaceAnalysis.Run(scene.Triangles, scene.Sources, new ProbeTriangle[0], new[] { "Area_Shed" }, scene.WorldBounds(.3f),
                ProbeSpaceSettings.Prone(), CancellationToken.None);

            Assert.IsFalse(open.Zones.First(room => room.name == "Area_Shed").closedToPlayer, "Its fourth wall is missing");
        }

        // The real scene's clumps: a doorway split by a post into two clusters (Area_2_2_CentralOffice), a vent over a door
        // (Area_0_19_Modern_Entrance), shelves in a jamb leaving 0.1 m gaps (Area_-1_0 ↔ Area_-1_1), each a portal of its own
        // and so each 8 probes. One opening per hole in one wall: the post and the lintel are inside it, the gaps are cracks.
        // A hole in a floor (a stairwell) is an opening too; another wall's door and another pair of rooms stay apart.
        [Test]
        public void TheCellsOfOneHoleInAWallAreOneOpeningAndACrackIsNone()
        {
            const float cell = .05f;
            ProbeSpacePortal Cluster(int a, int b, Vector3 min, Vector3 max)
            {
                var box = new Bounds((min + max) * .5f, max - min);
                return new ProbeSpacePortal { zoneA = a, zoneB = b, bounds = box, localBounds = box, cells = 10 };
            }
            var found = new System.Collections.Generic.List<ProbeSpacePortal>
            {
                // A 2 m doorway in the wall at x = 0, a post between z 0.9 and 1.1, a vent over the door from 2.3 m.
                Cluster(0, 1, new Vector3(-.05f, 0f, 0f), new Vector3(.05f, 2f, .9f)),
                Cluster(0, 1, new Vector3(-.05f, 0f, 1.1f), new Vector3(.05f, 2f, 2f)),
                Cluster(0, 1, new Vector3(-.05f, 2.3f, .7f), new Vector3(.05f, 2.85f, 1.3f)),
                // Gaps between shelves standing in another doorway's jamb: 0.38 m wide, 0.1 m high.
                Cluster(0, 1, new Vector3(-.05f, .4f, 6f), new Vector3(.05f, .5f, 6.38f)),
                Cluster(0, 1, new Vector3(-.05f, .9f, 6f), new Vector3(.05f, 1f, 6.38f)),
                // A door 4 m further along the same wall, and a door between another pair of rooms at the same place.
                Cluster(0, 1, new Vector3(-.05f, 0f, 10f), new Vector3(.05f, 2f, 11f)),
                Cluster(1, 2, new Vector3(-.05f, 0f, 0f), new Vector3(.05f, 2f, .9f)),
                // A stairwell in the floor between two storeys.
                Cluster(2, 3, new Vector3(5f, 2.95f, 0f), new Vector3(7f, 3.05f, 1f)),
            };

            var openings = ProbeSpaceAnalysis.JoinOpenings(found, cell, new ProbeSpaceSettings().OpeningJoinGap, new ProbeSpaceSettings().SealGap);

            Assert.AreEqual(4, openings.Count, string.Join("; ", openings.Select(portal => $"{portal.zoneA}-{portal.zoneB} {portal.localBounds}")));
            var door = openings.Single(portal => portal.zoneA == 0 && portal.localBounds.min.z < 1f);
            Assert.AreEqual(0f, door.localBounds.min.z, 1e-4f);
            Assert.AreEqual(2f, door.localBounds.max.z, 1e-4f, "past the post");
            Assert.AreEqual(2.85f, door.localBounds.max.y, 1e-4f, "with the vent over it");
            Assert.AreEqual(30, door.cells);
            Assert.IsTrue(openings.Any(portal => portal.zoneA == 0 && portal.localBounds.min.z >= 10f), "a door 8 m on is a door of its own");
            Assert.IsFalse(openings.Any(portal => portal.localBounds.min.z >= 6f && portal.localBounds.max.z <= 6.4f), "the gaps between shelves");
            Assert.IsTrue(openings.Any(portal => portal.zoneA == 1 && portal.zoneB == 2), "another pair of rooms");
            Assert.IsTrue(openings.Any(portal => portal.zoneA == 2 && portal.zoneB == 3), "a hole in a floor");
            Assert.AreEqual(10, found[0].cells, "the clusters given are left as they are");
        }

        // Two rooms (A: z 0..3, B: z 3.4..6.4) with a doorway cut through the wall between them up to the sky: no lintel, and each
        // room's ceiling ends at its own face of the wall. The doorway is a door between two rooms, not an opening to the outside.
        [Test]
        public void ADoorwayWithNoLintelBetweenTwoRoomsIsADoor()
        {
            var (scene, analysis) = DoorwayWithNoLintel("Area_B");
            Assert.IsFalse(analysis.Leaks.Any(leak => leak.opening), "no opening to the outside");
            Assert.AreEqual(1, analysis.Portals.Count, "one door between the rooms");
            Assert.IsTrue(State(analysis, scene, new Vector3(2f, 1f, 3.2f), ProbeCellStates.Covered), "the doorway is under the wall");
            Assert.IsTrue(State(analysis, scene, new Vector3(2f, 1f, 3.2f), ProbeCellStates.Reachable));
        }

        // The same doorway with one room on both sides (the door to a room's own gallery) is no portal, which stands between two
        // rooms: it stays the opening it was, and keeps its probes.
        [Test]
        public void ADoorwayWithNoLintelInsideOneRoomStaysAnOpening()
        {
            var (scene, analysis) = DoorwayWithNoLintel("Area_A");
            Assert.IsTrue(analysis.Leaks.Any(leak => leak.opening), "the doorway is still an opening");
            Assert.AreEqual(0, analysis.Portals.Count);
            Assert.IsFalse(State(analysis, scene, new Vector3(2f, 1f, 3.2f), ProbeCellStates.Covered));
        }

        // Rooms A (z 0..3) and B (z 3.4..6.4), the wall between them thicker than SealGap: a thinner strip is closed as a crack
        // before the doorway is looked at.
        private static (ProbeTestGeometry scene, ProbeSpaceAnalysis analysis) DoorwayWithNoLintel(string second)
        {
            var scene = new ProbeTestGeometry(Matrix4x4.identity);
            int a = scene.Source("Area_A", true, "ShellA", 4.4f, 3f);
            int b = scene.Source(second, true, "ShellB", 4.4f, 3f);
            scene.Box(new Vector3(-.2f, -.2f, -.2f), new Vector3(4.2f, 0f, 3.2f), a);
            scene.Box(new Vector3(-.2f, -.2f, 3.2f), new Vector3(4.2f, 0f, 6.6f), b);
            scene.Box(new Vector3(-.2f, 2.7f, -.2f), new Vector3(4.2f, 2.9f, 3f), a);
            scene.Box(new Vector3(-.2f, 2.7f, 3.4f), new Vector3(4.2f, 2.9f, 6.6f), b);
            scene.Box(new Vector3(-.2f, 0f, -.2f), new Vector3(0f, 2.7f, 3.2f), a);
            scene.Box(new Vector3(-.2f, 0f, 3.2f), new Vector3(0f, 2.7f, 6.6f), b);
            scene.Box(new Vector3(4f, 0f, -.2f), new Vector3(4.2f, 2.7f, 3.2f), a);
            scene.Box(new Vector3(4f, 0f, 3.2f), new Vector3(4.2f, 2.7f, 6.6f), b);
            scene.Box(new Vector3(0f, 0f, -.2f), new Vector3(4f, 2.7f, 0f), a);
            scene.Box(new Vector3(0f, 0f, 6.4f), new Vector3(4f, 2.7f, 6.6f), b);
            scene.Box(new Vector3(0f, 0f, 3f), new Vector3(1.5f, 2.9f, 3.4f), a);
            scene.Box(new Vector3(2.4f, 0f, 3f), new Vector3(4f, 2.9f, 3.4f), a);
            var analysis = ProbeSpaceAnalysis.Run(scene.Triangles, scene.Sources, scene.Triangles, new[] { "Area_A", second }.Distinct().ToArray(),
                scene.WorldBounds(.3f), ProbeSpaceSettings.Prone(), CancellationToken.None);
            return (scene, analysis);
        }

        // A window with no lintel has the open air at its outer end: its reveal stays open, and it is an opening to the outside.
        [Test]
        public void AWindowWithNoLintelStaysAnOpeningToTheOutside()
        {
            var scene = new ProbeTestGeometry(Matrix4x4.identity);
            int a = scene.Source("Area_A", true, "ShellA", 4.4f, 3f);
            scene.Box(new Vector3(-.2f, -.2f, -.2f), new Vector3(4.2f, 0f, 3.4f), a);
            scene.Box(new Vector3(-.2f, 2.7f, -.2f), new Vector3(4.2f, 2.9f, 3f), a);
            scene.Box(new Vector3(-.2f, 0f, -.2f), new Vector3(0f, 2.7f, 3.4f), a);
            scene.Box(new Vector3(4f, 0f, -.2f), new Vector3(4.2f, 2.7f, 3.4f), a);
            scene.Box(new Vector3(0f, 0f, -.2f), new Vector3(4f, 2.7f, 0f), a);
            scene.Box(new Vector3(0f, 0f, 3f), new Vector3(1.5f, 2.9f, 3.4f), a);
            scene.Box(new Vector3(2.4f, 0f, 3f), new Vector3(4f, 2.9f, 3.4f), a);
            scene.Box(new Vector3(1.5f, 0f, 3f), new Vector3(2.4f, .9f, 3.4f), a);
            var analysis = ProbeSpaceAnalysis.Run(scene.Triangles, scene.Sources, scene.Triangles, new[] { "Area_A" }, scene.WorldBounds(.3f),
                ProbeSpaceSettings.Prone(), CancellationToken.None);
            Assert.AreEqual(1, analysis.Leaks.Count(leak => leak.opening), "the window");
            Assert.IsFalse(State(analysis, scene, new Vector3(2f, 1.5f, 3.2f), ProbeCellStates.Covered));
        }

        // Colliders default to the visible geometry; a test passes a different scene to model invisible walls or pass-through props.
        private static (ProbeTestGeometry scene, ProbeSpaceAnalysis analysis) Analyze(Matrix4x4 world, bool ceilingHole = false, bool closedDoor = false,
            bool partition = false, ProbeSpaceSettings settings = null, bool thresholdGap = false, ProbeTestGeometry colliders = null)
        {
            var scene = ProbeTestGeometry.Rooms(world, ceilingHole, closedDoor, partition, thresholdGap);
            var analysis = ProbeSpaceAnalysis.Run(scene.Triangles, scene.Sources, (colliders ?? scene).Triangles, new[] { "Area_A" }, scene.WorldBounds(.3f),
                settings ?? ProbeSpaceSettings.Prone(), CancellationToken.None);
            return (scene, analysis);
        }

        private static int Cell(ProbeSpaceAnalysis analysis, ProbeTestGeometry scene, Vector3 local)
        {
            Assert.IsTrue(analysis.Grid.TryCell(scene.At(local), out int index), $"{local} is outside the grid");
            return index;
        }

        private static bool State(ProbeSpaceAnalysis analysis, ProbeTestGeometry scene, Vector3 local, ProbeCellStates state)
        {
            Assert.IsTrue(analysis.Grid.TryCell(scene.At(local), out int index), $"{local} is outside the grid");
            return analysis.Has(index, state);
        }
    }
}
