using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public sealed class ProbeRoomFinderTests
    {
        const float Column = .5f;

        // Room places over columns [x0, x1) × [z0, z1), a floor at y and a ceiling 3 m over it.
        static IEnumerable<ProbeRoomCell> Rect(int x0, int z0, int x1, int z1, float y = 0f)
        {
            for (int x = x0; x < x1; x++)
                for (int z = z0; z < z1; z++)
                    yield return new ProbeRoomCell(x, z, y, y + 3f);
        }

        static List<ProbeFoundRoom> Find(IEnumerable<ProbeRoomCell> cells, ProbeRoomFinderSettings settings = null) =>
            ProbeRoomFinder.Find(cells.ToList(), Column, Vector3.zero, settings ?? new ProbeRoomFinderSettings());

        [Test]
        public void OneRoomIsOneRoomWithItsBox()
        {
            var rooms = Find(Rect(0, 0, 12, 8)); // 6 × 4 m
            Assert.AreEqual(1, rooms.Count);
            Assert.AreEqual(24f, rooms[0].Area, 1e-3f);
            var box = rooms[0].Box;
            Assert.AreEqual(6f + 2 * .3f, box.size.x, 1e-3f, "The box reaches past the places to the walls.");
            Assert.AreEqual(3f + 2 * .3f, box.size.y, 1e-3f, "From the floor up to the ceiling.");
        }

        [Test]
        public void TwoRoomsJoinedByADoorwayAreTwoRooms()
        {
            var cells = new List<ProbeRoomCell>();
            cells.AddRange(Rect(0, 0, 12, 12));   // a room 6 × 6 m
            cells.AddRange(Rect(12, 5, 14, 7));   // a doorway 1 m wide, 1 m long
            cells.AddRange(Rect(14, 0, 26, 12));  // the next room
            var rooms = Find(cells);
            Assert.AreEqual(2, rooms.Count);
            Assert.AreEqual(cells.Count, rooms.Sum(room => room.Cells.Count), "The doorway's places are shared out between the two rooms.");
            Assert.IsTrue(rooms.Any(room => room.Box.center.x < 3.5f) && rooms.Any(room => room.Box.center.x > 9f));
        }

        [Test]
        public void AWideOpeningKeepsOneRoom()
        {
            var cells = new List<ProbeRoomCell>();
            cells.AddRange(Rect(0, 0, 12, 12));
            cells.AddRange(Rect(12, 0, 24, 12)); // the same width all through: no doorway
            Assert.AreEqual(1, Find(cells).Count);
        }

        [Test]
        public void APassageJustWiderThanADoorwayKeepsOneRoom()
        {
            var cells = new List<ProbeRoomCell>();
            cells.AddRange(Rect(0, 0, 12, 12));
            cells.AddRange(Rect(12, 4, 14, 8));   // 2 m wide: wider than the 1.8 m doorway
            cells.AddRange(Rect(14, 0, 26, 12));
            Assert.AreEqual(1, Find(cells).Count);
        }

        [Test]
        public void AThinWallBetweenNeighbouringColumnsSplitsTheRooms()
        {
            // Two rooms side by side, one floor, a wall thinner than a column between x = 11 and x = 12.
            var cells = Rect(0, 0, 24, 12).Select(cell => new ProbeRoomCell(cell.x, cell.z, cell.floor, cell.ceiling,
                cell.x == 11 ? ProbeRoomCell.WallPlusX : cell.x == 12 ? ProbeRoomCell.WallMinusX : (byte)0)).ToList();
            Assert.AreEqual(2, Find(cells).Count);
            Assert.AreEqual(1, Find(Rect(0, 0, 24, 12)).Count, "Without the wall it is one room.");
        }

        [Test]
        public void AWallMarkedOnOneSideStillSplits()
        {
            var cells = Rect(0, 0, 24, 12).Select(cell => new ProbeRoomCell(cell.x, cell.z, cell.floor, cell.ceiling,
                cell.x == 11 ? ProbeRoomCell.WallPlusX : (byte)0)).ToList();
            Assert.AreEqual(2, Find(cells).Count);
        }

        [Test]
        public void AThinWallWithANarrowDoorwaySplitsTheRooms()
        {
            // The wall between x = 11 and x = 12 is open at z = 5, 6: a 1 m doorway.
            Assert.AreEqual(2, Find(WallWithOpening(5, 6)).Count);
            // 1.5 m: the places either side of it are deep enough in, the doorway between them is not.
            Assert.AreEqual(2, Find(WallWithOpening(5, 7)).Count);
        }

        [Test]
        public void AThinWallWithAWideOpeningKeepsOneRoom()
        {
            // Open at z = 4 .. 7: 2 m, wider than a doorway.
            Assert.AreEqual(1, Find(WallWithOpening(4, 7)).Count);
        }

        static List<ProbeRoomCell> WallWithOpening(int fromZ, int toZ)
        {
            return Rect(0, 0, 24, 12).Select(cell =>
            {
                bool open = cell.z >= fromZ && cell.z <= toZ;
                byte walled = open ? (byte)0 : cell.x == 11 ? ProbeRoomCell.WallPlusX : cell.x == 12 ? ProbeRoomCell.WallMinusX : (byte)0;
                return new ProbeRoomCell(cell.x, cell.z, cell.floor, cell.ceiling, walled);
            }).ToList();
        }

        [Test]
        public void ARampSteeperThanAStepPerColumnIsOneRoom()
        {
            // A covered ramp rising .45 m a column along x: more than StepHeight between columns, but along the floor's slope.
            var ramp = Rect(0, 0, 20, 8).Select(cell => new ProbeRoomCell(cell.x, cell.z, cell.x * .45f, cell.x * .45f + 3f, 0, .45f, 0f)).ToList();
            var rooms = Find(ramp);
            Assert.AreEqual(1, rooms.Count);
            Assert.AreEqual(ramp.Count, rooms[0].Cells.Count);
        }

        [Test]
        public void StoreysAreSeparateRooms()
        {
            var cells = new List<ProbeRoomCell>();
            cells.AddRange(Rect(0, 0, 10, 10, 0f));
            cells.AddRange(Rect(0, 0, 10, 10, 3.2f)); // the floor above, over the same columns
            var rooms = Find(cells);
            Assert.AreEqual(2, rooms.Count);
            Assert.IsTrue(rooms.Any(room => room.Box.min.y < 0f) && rooms.Any(room => room.Box.min.y > 2.5f));
        }

        [Test]
        public void NarrowCorridorWithNoCoreIsARoomOfItsOwn()
        {
            var corridor = Rect(0, 0, 40, 2).ToList(); // 20 m long, 1 m wide: narrower than a doorway
            var rooms = Find(corridor);
            Assert.AreEqual(1, rooms.Count);
            Assert.AreEqual(corridor.Count, rooms[0].Cells.Count);
        }

        [Test]
        public void SmallPiecesAreLeftOut()
        {
            var cells = new List<ProbeRoomCell>();
            cells.AddRange(Rect(0, 0, 12, 12));
            cells.AddRange(Rect(30, 30, 32, 32)); // 1 m², apart
            var rooms = Find(cells);
            Assert.AreEqual(1, rooms.Count);
            Assert.AreEqual(144, rooms[0].Cells.Count);
        }

        [Test]
        public void NoCellsNoRooms()
        {
            Assert.IsEmpty(Find(new ProbeRoomCell[0]));
        }
    }
}
