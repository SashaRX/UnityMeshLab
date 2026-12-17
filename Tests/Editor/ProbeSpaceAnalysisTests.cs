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
            var (scene, analysis) = Analyze(world, closedDoor: true, partition: true);
            bool west = State(analysis, scene, new Vector3(.5f, 1.5f, 1.5f), ProbeCellStates.Free);
            bool east = State(analysis, scene, new Vector3(3.5f, 1.5f, 1.5f), ProbeCellStates.Free);
            Assert.AreNotEqual(west, east, "Free space must stay on one side of the partition.");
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

        // Colliders default to the visible geometry; a test passes a different scene to model invisible walls or pass-through props.
        private static (ProbeTestGeometry scene, ProbeSpaceAnalysis analysis) Analyze(Matrix4x4 world, bool ceilingHole = false, bool closedDoor = false,
            bool partition = false, ProbeSpaceSettings settings = null, bool thresholdGap = false, ProbeTestGeometry colliders = null)
        {
            var scene = ProbeTestGeometry.Rooms(world, ceilingHole, closedDoor, partition, thresholdGap);
            var analysis = ProbeSpaceAnalysis.Run(scene.Triangles, scene.Sources, (colliders ?? scene).Triangles, new[] { "Area_A" }, scene.WorldBounds(.3f),
                settings ?? ProbeSpaceSettings.Prone(), CancellationToken.None);
            return (scene, analysis);
        }

        private static bool State(ProbeSpaceAnalysis analysis, ProbeTestGeometry scene, Vector3 local, ProbeCellStates state)
        {
            Assert.IsTrue(analysis.Grid.TryCell(scene.At(local), out int index), $"{local} is outside the grid");
            return analysis.Has(index, state);
        }
    }
}
