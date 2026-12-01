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

        // Three rooms meet at one opening (A and B side by side, C along both): each pair of them gets its own portal, not only
        // the two with the most cells in it.
        [TestCaseSource(nameof(Worlds))]
        public void ThreeRoomsMeetingAtOneOpeningGiveAPortalPerPair(Matrix4x4 world)
        {
            var scene = new ProbeTestGeometry(world);
            int a = scene.Source("Area_A", true, "ShellA", 4.4f, 3f);
            int b = scene.Source("Area_B", true, "ShellB", 4.4f, 3f);
            int c = scene.Source("Area_C", true, "ShellC", 6.6f, 3f);
            scene.Box(new Vector3(-.2f, -.2f, -.2f), new Vector3(3.1f, 0f, 3.1f), a);
            scene.Box(new Vector3(3.1f, -.2f, -.2f), new Vector3(6.4f, 0f, 3.1f), b);
            scene.Box(new Vector3(-.2f, -.2f, 3.1f), new Vector3(6.4f, 0f, 6.4f), c);
            scene.Box(new Vector3(-.2f, 2.7f, -.2f), new Vector3(3.1f, 2.9f, 3.1f), a);
            scene.Box(new Vector3(3.1f, 2.7f, -.2f), new Vector3(6.4f, 2.9f, 3.1f), b);
            scene.Box(new Vector3(-.2f, 2.7f, 3.1f), new Vector3(6.4f, 2.9f, 6.4f), c);
            // The outer walls.
            scene.Box(new Vector3(-.2f, 0f, -.2f), new Vector3(0f, 2.7f, 3.1f), a);
            scene.Box(new Vector3(0f, 0f, -.2f), new Vector3(3.1f, 2.7f, 0f), a);
            scene.Box(new Vector3(3.1f, 0f, -.2f), new Vector3(6.2f, 2.7f, 0f), b);
            scene.Box(new Vector3(6.2f, 0f, -.2f), new Vector3(6.4f, 2.7f, 3.1f), b);
            scene.Box(new Vector3(-.2f, 0f, 3.1f), new Vector3(0f, 2.7f, 6.4f), c);
            scene.Box(new Vector3(6.2f, 0f, 3.1f), new Vector3(6.4f, 2.7f, 6.4f), c);
            scene.Box(new Vector3(0f, 0f, 6.2f), new Vector3(6.2f, 2.7f, 6.4f), c);
            // Between A and B up to 1 m short of C; between A, B and C with a 2.2 m gap around the corner they share.
            scene.Box(new Vector3(3f, 0f, 0f), new Vector3(3.2f, 2.7f, 2f), a);
            scene.Box(new Vector3(0f, 0f, 3f), new Vector3(2f, 2.7f, 3.2f), c);
            scene.Box(new Vector3(4.2f, 0f, 3f), new Vector3(6.2f, 2.7f, 3.2f), c);

            var analysis = ProbeSpaceAnalysis.Run(scene.Triangles, scene.Sources, scene.Triangles, new[] { "Area_A", "Area_B", "Area_C" },
                scene.WorldBounds(.3f), ProbeSpaceSettings.Prone(), CancellationToken.None);

            var pairs = analysis.Portals.Select(portal => string.Join("-", new[] { analysis.Zones[portal.zoneA].name, analysis.Zones[portal.zoneB].name }.OrderBy(name => name)))
                .Distinct().OrderBy(pair => pair).ToList();
            CollectionAssert.AreEqual(new[] { "Area_A-Area_B", "Area_A-Area_C", "Area_B-Area_C" }, pairs, string.Join(", ", pairs));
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
