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

        // Room places over a rectangle whose sides named in `open` stand open to places of no room, under the object `cover`.
        static IEnumerable<ProbeRoomCell> Rect(int x0, int z0, int x1, int z1, byte open, int cover = -1)
        {
            for (int x = x0; x < x1; x++)
                for (int z = z0; z < z1; z++)
                {
                    byte sides = 0;
                    if (x == x1 - 1) sides |= (byte)(open & ProbeRoomCell.WallPlusX);
                    if (x == x0) sides |= (byte)(open & ProbeRoomCell.WallMinusX);
                    if (z == z1 - 1) sides |= (byte)(open & ProbeRoomCell.WallPlusZ);
                    if (z == z0) sides |= (byte)(open & ProbeRoomCell.WallMinusZ);
                    yield return new ProbeRoomCell(x, z, 0f, 3f, open: sides, cover: cover);
                }
        }

        // The user's report of 2026-12-16: rooms were found in bushes and along facades. The strip under a facade's balconies
        // has the wall on one long side and the street on the other.
        [Test]
        public void AStripOpenToTheStreetAlongItsLengthIsNoRoom()
        {
            Assert.AreEqual(0, Find(Rect(0, 0, 20, 2, ProbeRoomCell.WallPlusZ)).Count);
            Assert.AreEqual(0, Find(Rect(0, 0, 8, 8, ProbeRoomCell.WallPlusX | ProbeRoomCell.WallMinusX | ProbeRoomCell.WallPlusZ | ProbeRoomCell.WallMinusZ)).Count,
                "The shade of a bush: open all round");
        }

        [Test]
        public void ARoomWithOneSideOpenIsStillARoom()
        {
            // A garage 4 × 6 m with its 4 m front open: 8 of its 40 sides.
            Assert.AreEqual(1, Find(Rect(0, 0, 8, 12, ProbeRoomCell.WallMinusZ)).Count);
        }

        // The user's report of 2026-12-16: an empty bus was a room. Its places stand in one object no wider than a vehicle.
        [Test]
        public void TheInsideOfOneObjectIsNoRoom()
        {
            Assert.AreEqual(0, Find(Rect(0, 0, 5, 20, 0, cover: 3)).Count);
            // A corridor of modules: each stretch under its own object.
            var corridor = Rect(0, 0, 5, 10, 0, cover: 1).Concat(Rect(0, 10, 5, 20, 0, cover: 2));
            Assert.AreEqual(1, Find(corridor).Count);
        }

        [Test]
        public void TheOutlineLiesAtTheFloorOnly()
        {
            // A tent's roof rises over the room: no line is drawn up there, where it would hang in the air in pieces.
            var rooms = Find(Rect(0, 0, 8, 8));
            Assert.IsTrue(rooms[0].Outline.All(point => Mathf.Abs(point.y - ProbeRoomFinder.OutlineLift) < 1e-4f));
        }

        [Test]
        public void FoundRoomsAreNamedByTheZoneTheyLieIn()
        {
            var cells = new List<ProbeRoomCell>();
            cells.AddRange(Rect(0, 0, 12, 12));   // a room 6 × 6 m: zone Area_Hall
            cells.AddRange(Rect(12, 5, 14, 7));   // a doorway
            cells.AddRange(Rect(14, 0, 26, 12));  // a room no zone holds
            var rooms = Find(cells).OrderBy(room => room.Box.center.x).ToList();
            var zones = new Dictionary<string, Bounds>
            {
                ["Area_Hall"] = new Bounds(new Vector3(2.75f, 1.5f, 2.75f), new Vector3(6f, 4f, 6f)),
                // A level filed as one zone holds the others' middles: a group, never a room's name.
                ["Area_Level"] = new Bounds(Vector3.zero, Vector3.one * 200f),
                ["Area_Far"] = new Bounds(new Vector3(50f, 1.5f, 50f), new Vector3(4f, 4f, 4f)),
                ["Area_Far2"] = new Bounds(new Vector3(60f, 1.5f, 60f), new Vector3(4f, 4f, 4f)),
            };
            var groups = new List<string>();
            var matches = ProbeRoomFinder.MatchZones(rooms, cells, Column, Vector3.zero, zones, groups);

            Assert.AreEqual("Area_Hall", matches[0].zone);
            Assert.Greater(matches[0].share, .9f);
            Assert.IsNull(matches[1].zone, "The room past the doorway lies in no room's zone: a new room.");
            CollectionAssert.AreEqual(new[] { "Area_Level" }, groups);
        }

        [Test]
        public void AFoundRoomIsNeverCalculatedUnderASceneRoomsName()
        {
            // A scene room named as a found room would be: the run would take its box and geometry for the found room's shape.
            Assert.AreEqual("Found room 3", LightProbesTool.FoundRoomName(2, new HashSet<string> { "Kitchen" }));
            Assert.AreEqual("Found room 3 (2)", LightProbesTool.FoundRoomName(2, new HashSet<string> { "Found room 3" }));
            Assert.AreEqual("Found room 3 (3)", LightProbesTool.FoundRoomName(2, new HashSet<string> { "Found room 3", "Found room 3 (2)" }));
            Assert.AreEqual("Found room 1", LightProbesTool.FoundRoomName(0, null));
        }

        // The found rooms are named by their order by area: when a change of the geometry turns two round, a probe goes with
        // the room it stands in, not with the name it was stored under.
        [Test]
        public void AFoundRoomsProbeGoesWithTheRoomItStandsIn()
        {
            var rooms = new List<(string room, ProbeTurnedBox box)>
            {
                ("Found room 1", new Bounds(new Vector3(10f, 1.5f, 0f), new Vector3(6f, 3f, 6f))),
                ("Found room 2", new Bounds(Vector3.up * 1.5f, new Vector3(4f, 3f, 4f))),
                ("Found room 2", new Bounds(new Vector3(0f, 1.5f, 3f), new Vector3(2f, 3f, 2f))),
            };
            Assert.AreEqual("Found room 2", LightProbesTool.BoxRoomAt(rooms, "Found room 1", new Vector3(0f, 1f, 0f)), "stored under the other room's name");
            Assert.AreEqual("Found room 2", LightProbesTool.BoxRoomAt(rooms, "Found room 2", new Vector3(0f, 1f, 3.5f)), "in the second box of its shape");
            Assert.AreEqual("Found room 1", LightProbesTool.BoxRoomAt(rooms, null, new Vector3(10f, 1f, 1f)));
            Assert.IsNull(LightProbesTool.BoxRoomAt(rooms, "Found room 1", new Vector3(30f, 1f, 0f)), "in no room: the caller keeps the stored name");
            // By cells, as the draft's resolver asks: the same answers.
            var set = new ProbeBoxSet(rooms.Select(room => room.box).ToList());
            var holding = new List<int>();
            foreach (string stored in new[] { "Found room 1", "Found room 2", null, "Found room 9" })
                foreach (var point in new[] { new Vector3(0f, 1f, 0f), new Vector3(0f, 1f, 3.5f), new Vector3(10f, 1f, 1f), new Vector3(30f, 1f, 0f) })
                    Assert.AreEqual(LightProbesTool.BoxRoomAt(rooms, stored, point), LightProbesTool.BoxRoomAt(rooms, set, holding, stored, point), $"{stored} at {point}");
            Assert.IsTrue(LightProbesTool.IsFoundRoomName("Found room 3 (2)"));
            Assert.IsFalse(LightProbesTool.IsFoundRoomName("Area_Kitchen"));
        }

        [Test]
        public void ARoomNoNameHoldsIsCalculatedUnlessExcludedOrOutsideTheVolume()
        {
            ProbeFoundRoom At(float x) => new ProbeFoundRoom { Box = new Bounds(new Vector3(x, 1.5f, 0f), new Vector3(4f, 3f, 4f)) };
            var rooms = new List<ProbeFoundRoom> { At(0f), At(10f), At(20f), At(30f) };
            var matches = new[]
            {
                new ProbeRoomZoneMatch { zone = "Area_Hall", share = 1f, zones = 1, keys = new[] { "Area_Hall" } },
                default, default, default,
            };
            var excluded = new[] { new Bounds(new Vector3(20f, 1.5f, 0f), new Vector3(6f, 6f, 6f)) };

            CollectionAssert.AreEqual(new[] { 1, 2, 3 }, ProbeRoomFinder.Unnamed(rooms, matches),
                "Every room in no zone is calculated: the names only label what the geometry holds.");
            CollectionAssert.AreEqual(new[] { 1 }, ProbeRoomFinder.Unnamed(rooms, matches, excluded, point => point.x < 25f),
                "A room in an excluded box or past the calculation's volume is left out.");

            // An L of two boxes whose bounds' middle stands in an excluded box while most of the room is out of it.
            var ell = new ProbeFoundRoom
            {
                Boxes = { new Bounds(new Vector3(0f, 1.5f, 0f), new Vector3(10f, 3f, 4f)), new Bounds(new Vector3(4f, 1.5f, 6f), new Vector3(2f, 3f, 8f)) },
            };
            ell.Box = ell.Boxes[0].Bounds;
            ell.Box.Encapsulate(ell.Boxes[1].Bounds);
            var corner = new[] { new Bounds(new Vector3(0f, 1.5f, 5f), new Vector3(12f, 6f, 4f)) };
            Assert.IsTrue(corner[0].Contains(ell.Box.center));
            CollectionAssert.AreEqual(new[] { 0 }, ProbeRoomFinder.Unnamed(new List<ProbeFoundRoom> { ell }, new ProbeRoomZoneMatch[1], corner),
                "Most of the room is out of the box: it is calculated.");
        }

        [Test]
        public void ARoomOverTwoZonesKeepsBothZonesKeys()
        {
            var cells = Rect(0, 0, 12, 12).ToList();   // one room 6 × 6 m, half in each zone
            var rooms = Find(cells);
            Assert.AreEqual(1, rooms.Count);
            var zones = new Dictionary<string, Bounds>
            {
                ["Area_A"] = new Bounds(new Vector3(1.25f, 1.5f, 2.75f), new Vector3(3f, 4f, 6f)),
                ["Area_B"] = new Bounds(new Vector3(4.25f, 1.5f, 2.75f), new Vector3(3f, 4f, 6f)),
            };
            var matches = ProbeRoomFinder.MatchZones(rooms, cells, Column, Vector3.zero, zones);

            Assert.AreEqual(2, matches[0].zones);
            CollectionAssert.AreEqual(new[] { "Area_A", "Area_B" }, matches[0].keys,
                "Both zones hold a room found: neither may be listed as a zone with no room.");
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

        // A room upstairs whose edge is ragged (a column short at a corner), over a room downstairs on the same columns: its
        // pieces join into one box, the room downstairs is not at the height its places reach.
        [Test]
        public void ARoomOverAnotherIsOneBox()
        {
            var cells = new List<ProbeRoomCell>();
            cells.AddRange(Rect(0, 0, 10, 10, 0f));
            cells.AddRange(Rect(0, 0, 10, 10, 3.2f).Where(cell => !(cell.x == 9 && cell.z == 9)));
            var rooms = Find(cells);
            Assert.AreEqual(2, rooms.Count);
            var upstairs = rooms.Single(room => room.Box.min.y > 2.5f);
            Assert.AreEqual(1, upstairs.Boxes.Count, "the room downstairs does not keep the pieces upstairs apart");
            AssertHoldsItsPlaces(upstairs, cells);
            Assert.Greater(upstairs.Boxes[0].Bounds.min.y, 2.5f, "and the box does not reach down into it");
        }

        // A straight flight of stairs 1.5 m wide (narrower than a doorway: no core of its own) along a hall's wall, rising
        // 3.2 m to the storey upstairs, which stands over the hall and beside the flight. The flight is the hall's, the room
        // at its foot, all of it in the hall's boxes (never half of it the storey's); the storeys stay two rooms, and the
        // hall's box under the storey does not reach up into it (the flight's own box does, beside it, up to the storey's height).
        [Test]
        public void AFlightBetweenStoreysIsTheRoomAtItsFoot()
        {
            var cells = new List<ProbeRoomCell>();
            cells.AddRange(Rect(0, 0, 24, 20, 0f)); // the hall
            int flightFrom = cells.Count;
            for (int z = 20; z < 35; z++) // the flight, x 4..6, .2 m a column (.4 m a tread of two columns)
                for (int x = 4; x < 7; x++)
                    cells.Add(new ProbeRoomCell(x, z, (z - 19) * .2f, (z - 19) * .2f + 3f));
            int flightTo = cells.Count;
            cells.AddRange(Rect(0, 0, 24, 20, 3.2f)); // the storey over the hall,
            cells.AddRange(Rect(8, 20, 24, 35, 3.2f)); // beside the flight past its railing,
            cells.AddRange(Rect(0, 35, 24, 45, 3.2f)); // and the landing at its head
            var rooms = Find(cells);
            Assert.AreEqual(2, rooms.Count, "the flight joins the storeys but does not make them one room");
            var hall = rooms.Single(room => room.Cells.Contains(0));
            var upstairs = rooms.Single(room => room != hall);
            for (int i = flightFrom; i < flightTo; i++)
            {
                Assert.IsTrue(hall.Cells.Contains(i), $"The flight's place ({cells[i].x}, {cells[i].z}) is the hall's.");
                Assert.IsTrue(hall.Contains(Middle(cells[i])), $"The hall's boxes hold the flight's place ({cells[i].x}, {cells[i].z}).");
            }
            AssertHoldsItsPlaces(hall, cells);
            AssertHoldsItsPlaces(upstairs, cells);
            // Past the flight's box and its wall margin (which, as every room's, reaches a little over what is beside it).
            for (int i = flightTo; i < cells.Count; i++)
                if (cells[i].z < 18)
                    Assert.IsFalse(hall.Contains(Middle(cells[i])), $"The hall's box reaches the storey over it at ({cells[i].x}, {cells[i].z}).");
        }

        // The same flight 2.5 m wide, wider than a doorway: its places are on steps and in no core, so it is not cut where a
        // core on its upper treads met the hall's, and all of it is the hall's.
        [Test]
        public void AFlightWiderThanADoorwayIsTheRoomAtItsFootToo()
        {
            var cells = new List<ProbeRoomCell>();
            cells.AddRange(Rect(0, 0, 24, 20, 0f));
            int flightFrom = cells.Count;
            for (int z = 20; z < 35; z++)
                for (int x = 4; x < 9; x++)
                    cells.Add(new ProbeRoomCell(x, z, (z - 19) * .2f, (z - 19) * .2f + 3f));
            int flightTo = cells.Count;
            cells.AddRange(Rect(0, 35, 24, 45, 3.2f));
            var rooms = Find(cells);
            Assert.AreEqual(2, rooms.Count);
            var hall = rooms.Single(room => room.Cells.Contains(0));
            for (int i = flightFrom; i < flightTo; i++)
                Assert.IsTrue(hall.Cells.Contains(i), $"The flight's place ({cells[i].x}, {cells[i].z}) is the hall's.");
            AssertHoldsItsPlaces(hall, cells);
        }

        // A flight wider than a doorway with no room at its head (its landing is none): one room, never two with the flight
        // cut between a core on its lower treads and one on its upper.
        [Test]
        public void AWideFlightWithNoRoomAtItsHeadIsOneRoom()
        {
            var cells = new List<ProbeRoomCell>();
            for (int z = 0; z < 20; z++)
                for (int x = 0; x < 5; x++)
                    cells.Add(new ProbeRoomCell(x, z, z * .26f, z * .26f + 4f));
            var rooms = Find(cells);
            Assert.AreEqual(1, rooms.Count);
            Assert.AreEqual(cells.Count, rooms[0].Cells.Count);
        }

        // A counter's top in the middle of a room, its places a step over the floor and too few to be a room (MinArea): no
        // room of its own, and the room round it is one box over it.
        [Test]
        public void ACountersTopInARoomLeavesItOneBox()
        {
            var cells = Rect(0, 0, 12, 12).Select(cell => cell.x >= 5 && cell.x <= 6 && cell.z >= 5 && cell.z <= 6
                ? new ProbeRoomCell(cell.x, cell.z, .9f, 3f) : cell).ToList();
            var rooms = Find(cells);
            Assert.AreEqual(1, rooms.Count, "the counter's top is no room");
            Assert.AreEqual(140, rooms[0].Cells.Count);
            Assert.AreEqual(1, rooms[0].Boxes.Count, "the counter does not split the room's box");
            AssertHoldsItsPlaces(rooms[0], cells);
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

        // Rooms of any shape: an L, U or T shaped room, or one turned off the grid, is given by boxes over its own places.

        // The places of rooms told apart by a function, with a thin wall wherever two neighbouring places are of two rooms.
        static List<ProbeRoomCell> Walled(IEnumerable<ProbeRoomCell> cells, System.Func<int, int, int> roomOf)
        {
            var list = cells.ToList();
            var at = new HashSet<(int, int)>(list.Select(cell => (cell.x, cell.z)));
            byte Wall(int x, int z, int dx, int dz, byte side) =>
                at.Contains((x + dx, z + dz)) && roomOf(x + dx, z + dz) != roomOf(x, z) ? side : (byte)0;
            return list.Select(cell => new ProbeRoomCell(cell.x, cell.z, cell.floor, cell.ceiling, (byte)(
                Wall(cell.x, cell.z, 1, 0, ProbeRoomCell.WallPlusX) | Wall(cell.x, cell.z, -1, 0, ProbeRoomCell.WallMinusX)
                | Wall(cell.x, cell.z, 0, 1, ProbeRoomCell.WallPlusZ) | Wall(cell.x, cell.z, 0, -1, ProbeRoomCell.WallMinusZ)))).ToList();
        }

        static Vector3 Middle(ProbeRoomCell cell) => new Vector3(cell.x * Column, cell.floor + 1.5f, cell.z * Column);

        static void AssertHoldsItsPlaces(ProbeFoundRoom room, IReadOnlyList<ProbeRoomCell> cells)
        {
            foreach (int i in room.Cells)
                Assert.IsTrue(room.Contains(Middle(cells[i])), $"The room's shape holds its place ({cells[i].x}, {cells[i].z}).");
            Assert.Greater(room.Outline.Length, 0);
            Assert.AreEqual(0, room.Outline.Length % 2, "The outline is in pairs.");
        }

        [Test]
        public void AnLShapedRoomDoesNotReachOverTheRoomInItsCorner()
        {
            // An L: 12 × 6 m along x, and 6 × 6 m up z from its left half. The corner it leaves is another room, a thin wall between.
            var cells = Walled(Rect(0, 0, 24, 24), (x, z) => x >= 12 && z >= 12 ? 1 : 0);
            var rooms = Find(cells);
            Assert.AreEqual(2, rooms.Count);
            var corner = rooms.Single(room => room.Cells.All(i => cells[i].x >= 12 && cells[i].z >= 12));
            var l = rooms.Single(room => room != corner);
            Assert.AreEqual(3 * 144, l.Cells.Count);
            Assert.GreaterOrEqual(l.Boxes.Count, 2, "An L takes more than one box.");
            AssertHoldsItsPlaces(l, cells);
            AssertHoldsItsPlaces(corner, cells);
            var middle = new Vector3(9f, 1.5f, 9f);
            Assert.IsTrue(l.Box.Contains(middle), "The box around the L reaches over the corner room...");
            Assert.IsFalse(l.Contains(middle), "...its shape does not.");
            // Past the walls' margin, none of the corner room's places is in the L.
            foreach (int i in corner.Cells.Where(i => cells[i].x >= 14 && cells[i].z >= 14))
                Assert.IsFalse(l.Contains(Middle(cells[i])));
        }

        [Test]
        public void AUShapedRoomIsOneRoomInThreeBoxes()
        {
            var cells = new List<ProbeRoomCell>();
            cells.AddRange(Rect(0, 0, 6, 20));    // the left arm, 3 m wide
            cells.AddRange(Rect(18, 0, 24, 20));  // the right arm
            cells.AddRange(Rect(0, 20, 24, 26));  // the base joining them
            var rooms = Find(cells);
            Assert.AreEqual(1, rooms.Count);
            Assert.AreEqual(3, rooms[0].Boxes.Count);
            AssertHoldsItsPlaces(rooms[0], cells);
            Assert.IsFalse(rooms[0].Contains(new Vector3(6f, 1.5f, 4f)), "The space between the arms is not the room's.");
        }

        [Test]
        public void ATShapedRoomIsOneRoomInTwoBoxes()
        {
            var cells = new List<ProbeRoomCell>();
            cells.AddRange(Rect(8, 0, 16, 16));   // the stem, 4 m wide
            cells.AddRange(Rect(0, 16, 24, 24));  // the bar
            var rooms = Find(cells);
            Assert.AreEqual(1, rooms.Count);
            Assert.AreEqual(2, rooms[0].Boxes.Count);
            AssertHoldsItsPlaces(rooms[0], cells);
            Assert.IsFalse(rooms[0].Contains(new Vector3(1f, 1.5f, 2f)), "Beside the stem is not the room's.");
            Assert.IsFalse(rooms[0].Contains(new Vector3(11f, 1.5f, 2f)));
        }

        // SashaRX's Level_Plan (2026-12-22): a stall by (-33, 72) was kept as five boxes side by side, one of them a post 1.1 m wide.
        [Test]
        public void ARaggedRoomHasNoBoxSmallerThanARoom()
        {
            var cells = new List<ProbeRoomCell>();
            cells.AddRange(Rect(3, 0, 9, 1));     // a run along the edge
            cells.AddRange(Rect(0, 1, 13, 3));    // the length of it
            cells.AddRange(Rect(0, 3, 5, 5));     // two bays
            cells.AddRange(Rect(8, 3, 12, 5));
            cells.AddRange(Rect(11, 5, 12, 6));   // the post
            var rooms = Find(cells, new ProbeRoomFinderSettings { DoorWidth = .4f });
            Assert.AreEqual(1, rooms.Count);
            AssertHoldsItsPlaces(rooms[0], cells);
            float walls = 2f * new ProbeRoomFinderSettings().WallMargin;
            Assert.IsTrue(rooms[0].Boxes.All(box => (box.size.x - walls) * (box.size.z - walls) >= new ProbeRoomFinderSettings().MinArea - 1e-3f),
                string.Join("; ", rooms[0].Boxes.Select(box => box.size)));
            Assert.LessOrEqual(rooms[0].Boxes.Count, 3);
        }

        [Test]
        public void TheScrapsOfAZonesRoomPastItsZoneAreNoRoom()
        {
            var settings = new ProbeRoomFinderSettings();
            var hall = new ProbeTurnedBox(Vector3.zero, new Vector3(6f, 3f, 6f), 0f);
            var post = new ProbeTurnedBox(new Vector3(4f, 0f, 0f), new Vector3(1.1f, 5.7f, 1.1f), 0f);
            var wing = new ProbeTurnedBox(new Vector3(0f, 0f, 5f), new Vector3(3.6f, 3f, 4.6f), 0f);
            var shape = new[] { hall, post, wing };

            CollectionAssert.AreEqual(new[] { wing.center }, ProbeRoomFinder.Free(shape, box => box.center == hall.center, settings).Select(box => box.center));
            Assert.AreEqual(3, ProbeRoomFinder.Free(shape, box => false, settings).Count, "A room in no zone keeps its whole shape");
            // 2 × 4 columns are MinArea to the digit, 1.9999996 by the box: kept; a column less is not.
            foreach (var (depth, kept) in new[] { (4 * Column, true), (3 * Column, false) })
            {
                var edge = new ProbeTurnedBox(new Vector3(0f, 0f, 9f), new Vector3(1.5999999f, 3f, depth + .5999999f), 0f);
                Assert.AreEqual(kept, ProbeRoomFinder.Free(new[] { hall, edge }, box => box.center == hall.center, settings).Count == 1);
            }
            Assert.IsEmpty(ProbeRoomFinder.Free(new[] { hall, post }, box => box.center == hall.center, settings));
        }

        [Test]
        public void SavingTheFoundRoomsCountsThemAsTheListDoes()
        {
            var rooms = Enumerable.Repeat((true, false), 76).Concat(new[] { (true, true) }).Concat(Enumerable.Repeat((false, true), 6))
                .Concat(Enumerable.Repeat((false, false), 3)).ToList();
            string text = LightProbesTool.SavedRoomsWords(rooms, 12);
            StringAssert.StartsWith("7 rooms kept as the area \"Found rooms\" in 12 boxes, 1 of them the part of a zone's room outside its zone", text);
            StringAssert.Contains("left out: 76 in your zones, 3 new rooms in the box of a group", text);
        }

        [Test]
        public void ARoomALittleOffTheGridIsOneBox()
        {
            // A 12 × 8 m room turned 10°: 13 runs of columns along its slanted walls, which fill one box round it well.
            var cells = new List<ProbeRoomCell>();
            float cos = Mathf.Cos(10f * Mathf.Deg2Rad), sin = Mathf.Sin(10f * Mathf.Deg2Rad);
            for (int x = -30; x <= 30; x++)
                for (int z = -30; z <= 30; z++)
                {
                    float wx = x * Column, wz = z * Column;
                    if (Mathf.Abs(wx * cos + wz * sin) <= 6f && Mathf.Abs(-wx * sin + wz * cos) <= 4f)
                        cells.Add(new ProbeRoomCell(x, z, 0f, 3f));
                }
            var rooms = Find(cells);
            Assert.AreEqual(1, rooms.Count);
            Assert.AreEqual(1, rooms[0].Boxes.Count, "No pile of boxes where one box fits.");
            AssertHoldsItsPlaces(rooms[0], cells);
        }

        [Test]
        public void ARoomTurnedOffTheGridKeepsToItsShape()
        {
            // An 8 × 5 m room turned 30°: the columns whose middle is in it.
            var cells = new List<ProbeRoomCell>();
            float cos = Mathf.Cos(30f * Mathf.Deg2Rad), sin = Mathf.Sin(30f * Mathf.Deg2Rad);
            for (int x = -24; x <= 24; x++)
                for (int z = -24; z <= 24; z++)
                {
                    float wx = x * Column, wz = z * Column;
                    float along = wx * cos + wz * sin, across = -wx * sin + wz * cos;
                    if (Mathf.Abs(along) <= 4f && Mathf.Abs(across) <= 2.5f)
                        cells.Add(new ProbeRoomCell(x, z, 0f, 3f));
                }
            var rooms = Find(cells);
            Assert.AreEqual(1, rooms.Count);
            var room = rooms[0];
            AssertHoldsItsPlaces(room, cells);
            // One box turned along its walls, not a staircase of boxes along the world's axes.
            Assert.AreEqual(1, room.Boxes.Count, "One box along its walls.");
            Assert.AreEqual(30f, Mathf.Abs(room.Boxes[0].yaw), 1.5f, "Turned as its walls are.");
            Assert.AreEqual(8f + 2f * (Column * .5f + new ProbeRoomFinderSettings().WallMargin), room.Boxes[0].size.x, Column, "As long as the room.");
            // The corners of the box around it are outside the room.
            var box = room.Box;
            Assert.IsFalse(room.Contains(new Vector3(box.min.x + .5f, 1.5f, box.max.z - .5f)));
            Assert.IsFalse(room.Contains(new Vector3(box.max.x - .5f, 1.5f, box.min.z + .5f)));
            int inBox = 0, inShape = 0;
            for (float x = box.min.x; x < box.max.x; x += .1f)
                for (float z = box.min.z; z < box.max.z; z += .1f)
                {
                    inBox++;
                    if (room.Contains(new Vector3(x, 1.5f, z))) inShape++;
                }
            Assert.Less(inShape, inBox * .8f, "Its shape is well inside the box around it.");
        }

        [Test]
        public void AnLShapedRoomTurnedOffTheGridIsTwoTurnedBoxes()
        {
            // An L turned 30°: 10 × 4 m along its own x, and 4 × 10 m up its own z.
            var cells = new List<ProbeRoomCell>();
            float cos = Mathf.Cos(30f * Mathf.Deg2Rad), sin = Mathf.Sin(30f * Mathf.Deg2Rad);
            for (int x = -40; x <= 40; x++)
                for (int z = -40; z <= 40; z++)
                {
                    float wx = x * Column, wz = z * Column;
                    float u = wx * cos + wz * sin, v = -wx * sin + wz * cos;
                    if (u >= 0f && u <= 10f && v >= 0f && v <= 4f || u >= 0f && u <= 4f && v >= 0f && v <= 10f)
                        cells.Add(new ProbeRoomCell(x, z, 0f, 3f));
                }
            var rooms = Find(cells);
            Assert.AreEqual(1, rooms.Count);
            AssertHoldsItsPlaces(rooms[0], cells);
            Assert.AreEqual(2, rooms[0].Boxes.Count, "Its two arms, each one box.");
            Assert.IsTrue(rooms[0].Boxes.All(box => box.Turned));
            // The corner its arms leave is not the room's.
            Assert.IsFalse(rooms[0].Contains(new Vector3(8f * cos - 8f * sin, 1.5f, 8f * sin + 8f * cos)));
        }

        [Test]
        public void ATurnedRoomsBoxesReachEveryCeiling()
        {
            // The 8 × 5 m room at 30°, one column of it 6 m high: whichever turned column it falls under, a box reaches it.
            var cells = new List<ProbeRoomCell>();
            float cos = Mathf.Cos(30f * Mathf.Deg2Rad), sin = Mathf.Sin(30f * Mathf.Deg2Rad);
            for (int x = -24; x <= 24; x++)
                for (int z = -24; z <= 24; z++)
                {
                    float wx = x * Column, wz = z * Column;
                    if (Mathf.Abs(wx * cos + wz * sin) <= 4f && Mathf.Abs(-wx * sin + wz * cos) <= 2.5f)
                        cells.Add(new ProbeRoomCell(x, z, 0f, x == 0 && z == 3 ? 6f : 3f));
                }
            var room = Find(cells).Single();
            Assert.Greater(room.Boxes.Max(box => box.center.y + box.size.y * .5f), 6f, "The tall column's ceiling is in a box.");
        }

        [Test]
        public void ATurnedRoomsBoxesNeverReachTheRoomUpstairs()
        {
            // The 8 × 5 m room at 30°, one edge column of it 6 m high, a room upstairs (floor 3.2 m) over the rest: no box of the
            // room downstairs reaches up into it over the whole footprint.
            var cells = new List<ProbeRoomCell>();
            float cos = Mathf.Cos(30f * Mathf.Deg2Rad), sin = Mathf.Sin(30f * Mathf.Deg2Rad);
            var inside = new List<(int x, int z)>();
            for (int x = -24; x <= 24; x++)
                for (int z = -24; z <= 24; z++)
                {
                    float wx = x * Column, wz = z * Column;
                    if (Mathf.Abs(wx * cos + wz * sin) <= 4f && Mathf.Abs(-wx * sin + wz * cos) <= 2.5f)
                        inside.Add((x, z));
                }
            var tall = inside.OrderByDescending(c => c.x * cos + c.z * sin).First();
            foreach (var (x, z) in inside)
            {
                bool high = (x, z) == tall;
                cells.Add(new ProbeRoomCell(x, z, 0f, high ? 6f : 3f));
                if (!high)
                    cells.Add(new ProbeRoomCell(x, z, 3.2f, 6.2f));
            }
            var rooms = Find(cells);
            var down = rooms.Single(room => room.Cells.All(i => cells[i].floor < 1f));
            var middle = new Vector3(0f, 4.5f, 0f);
            Assert.IsFalse(down.Contains(middle), "The room upstairs is not the downstairs room's.");
        }

        [Test]
        public void TwoTurnedRoomsSideBySideAreOneTurnedBoxEach()
        {
            // Two 8 × 5 m rooms at 30° along one wall, the second a metre up (another room): the ragged row along the wall
            // they share does not keep either from one box along its walls.
            var cells = new List<ProbeRoomCell>();
            float cos = Mathf.Cos(30f * Mathf.Deg2Rad), sin = Mathf.Sin(30f * Mathf.Deg2Rad);
            for (int x = -40; x <= 40; x++)
                for (int z = -40; z <= 40; z++)
                {
                    float wx = x * Column, wz = z * Column;
                    float u = wx * cos + wz * sin, v = -wx * sin + wz * cos;
                    if (Mathf.Abs(u) <= 4f && v >= -2.5f && v <= 2.5f)
                        cells.Add(new ProbeRoomCell(x, z, 0f, 3f));
                    else if (Mathf.Abs(u) <= 4f && v > 2.5f && v <= 7.5f)
                        cells.Add(new ProbeRoomCell(x, z, 1f, 4f));
                }
            var rooms = Find(cells);
            Assert.AreEqual(2, rooms.Count);
            foreach (var room in rooms)
            {
                AssertHoldsItsPlaces(room, cells);
                Assert.AreEqual(1, room.Boxes.Count, "One box along its walls.");
                Assert.IsTrue(room.Boxes[0].Turned);
            }
        }

        [Test]
        public void ATurnedRoomWithAnotherRoomsColumnInsideKeepsStraightBoxes()
        {
            // The 8 × 5 m room at 30° with a column inside it another room's alone, at a height the room reaches (the end of a
            // ledge 1.5 m up that comes in from outside, a room of its own: a step too high, and over MinArea): the turned
            // columns could hold that column in a box, so the room keeps its straight boxes, which never do.
            var cells = new List<ProbeRoomCell>();
            float cos = Mathf.Cos(30f * Mathf.Deg2Rad), sin = Mathf.Sin(30f * Mathf.Deg2Rad);
            for (int x = -24; x <= 24; x++)
                for (int z = -24; z <= 24; z++)
                {
                    float wx = x * Column, wz = z * Column;
                    if (Mathf.Abs(wx * cos + wz * sin) <= 4f && Mathf.Abs(-wx * sin + wz * cos) <= 2.5f)
                        cells.Add(x == 0 && z >= 3 ? new ProbeRoomCell(x, z, 1.5f, 3f) : new ProbeRoomCell(x, z, 0f, 3f));
                }
            for (int z = 6; z <= 14; z++)
                if (!cells.Any(cell => cell.x == 0 && cell.z == z))
                    cells.Add(new ProbeRoomCell(0, z, 1.5f, 3f));
            var down = Find(cells).Single(room => room.Cells.All(i => cells[i].floor < 1f));
            Assert.IsTrue(down.Boxes.All(box => !box.Turned));
        }

        [Test]
        public void AStraightRoomTakesStraightBoxes()
        {
            var rooms = Find(Rect(0, 0, 24, 12).Concat(Rect(8, 12, 16, 20)));
            Assert.AreEqual(1, rooms.Count);
            Assert.IsTrue(rooms[0].Boxes.All(box => !box.Turned), "Walls along the world's axes: no turn.");
        }

        [Test]
        public void ATurnedBoxIsOwnedByWhatCoversItNotByItsWorldBoxsCorners()
        {
            // A 40 × 4 m room at 45°: two 12 × 12 m zones in the empty corners of its world box touch none of it.
            var room = new ProbeTurnedBox(new Vector3(0f, 1.5f, 0f), new Vector3(40f, 3f, 4f), 45f);
            var corners = new List<Bounds>
            {
                new Bounds(new Vector3(-9.5f, 1.5f, -9.5f), new Vector3(12f, 3f, 12f)),
                new Bounds(new Vector3(9.5f, 1.5f, 9.5f), new Vector3(12f, 3f, 12f)),
            };
            Assert.IsTrue(corners.All(zone => !room.Contains(zone.center)));
            Assert.IsFalse(ProbeRoomFinder.Owned(room, corners, .3f));
            var along = new List<Bounds> { new Bounds(Vector3.up * 1.5f, new Vector3(12f, 3f, 12f)) };
            Assert.IsTrue(ProbeRoomFinder.Owned(room, along, .3f), "A zone round its middle holds it.");
        }

        [Test]
        public void ATallRoomIsAskedOfItsZoneOverItsFloor()
        {
            // Floor 0, ceiling 8: a zone 0-3 m holds its floor, though not the box's middle at 4 m.
            var box = new Bounds(new Vector3(0f, 4f, 0f), new Vector3(6f, 8.6f, 6f));
            var zone = new Bounds(new Vector3(0f, 1.5f, 0f), new Vector3(8f, 3f, 8f));
            var at = ProbeRoomFinder.OwnerPoint(box, .3f);
            Assert.IsTrue(zone.Contains(at), $"Asked at {at}");
            Assert.IsFalse(zone.Contains(box.center));
            var low = new Bounds(new Vector3(0f, .4f, 0f), new Vector3(2f, 1.4f, 2f));
            Assert.LessOrEqual(ProbeRoomFinder.OwnerPoint(low, .3f).y, low.max.y, "A low room is asked inside its box.");
        }

        [Test]
        public void ABoxAcrossAZonesEdgeIsTheZones()
        {
            // A room x 0-10, a zone over x 0-4: the box's floor point stands outside the zone, but the zone covers 40 % of it.
            var box = new Bounds(new Vector3(5f, 1.5f, 2f), new Vector3(10f, 3f, 4f));
            var zones = new List<Bounds> { new Bounds(new Vector3(2f, 1.5f, 2f), new Vector3(4f, 3f, 4f)) };
            Assert.IsTrue(ProbeRoomFinder.Owned(box, zones, .3f));
            var corner = new List<Bounds> { new Bounds(new Vector3(.5f, 1.5f, 2f), new Vector3(1f, 3f, 4f)) };
            Assert.IsFalse(ProbeRoomFinder.Owned(box, corner, .3f), "A zone over a tenth of it leaves it unnamed.");
            var stacked = new List<Bounds> { corner[0], corner[0], corner[0] };
            Assert.IsFalse(ProbeRoomFinder.Owned(box, stacked, .3f), "Zones over one another count that tenth once.");
        }
    }
}
