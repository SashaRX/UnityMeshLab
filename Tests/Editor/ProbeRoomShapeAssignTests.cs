using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    // Rooms given by boxes that overlap (ProbeGeometrySnapshot.AssignAreas): an L-shaped room and the room in its corner, the
    // wall between them, a floor slab under both, the order the rooms come in, and the rooms as ProbeRoomFinder finds them.
    public sealed class ProbeRoomShapeAssignTests
    {
        // The L over [0, 12] × [0, 6] and [0, 6] × [6, 12]; the corner [6, 12] × [6, 12] another room; walls at x = 6 and z = 6
        // above z = 6 and right of x = 6. Each box .3 m past its places, as ProbeRoomFinder makes them.
        static Bounds Box(float x0, float z0, float x1, float z1)
        {
            var box = new Bounds();
            box.SetMinMax(new Vector3(x0 - .3f, -.3f, z0 - .3f), new Vector3(x1 + .3f, 3.3f, z1 + .3f));
            return box;
        }

        static readonly (string room, ProbeTurnedBox box)[] LInTwoBoxes = { ("L", Box(0f, 0f, 12f, 6f)), ("L", Box(0f, 6f, 6f, 12f)) };
        static readonly (string room, ProbeTurnedBox box) Corner = ("Corner", Box(6f, 6f, 12f, 12f));

        static ProbeGeometrySnapshot Mesh(Vector3[] vertices, int[] triangles)
        {
            var snapshot = new ProbeGeometrySnapshot();
            int mesh = snapshot.AddMesh(vertices, new[] { triangles });
            snapshot.AddInstance(mesh, Matrix4x4.identity, new[] { new ProbeGeometrySource
            {
                path = "Level", architecture = true, kind = ProbeGeometryClass.Architecture,
            } });
            return snapshot;
        }

        // Small floor pieces, one around each point.
        static ProbeGeometrySnapshot Pieces(IEnumerable<Vector3> middles)
        {
            var vertices = new List<Vector3>();
            foreach (var at in middles)
            {
                vertices.Add(at + new Vector3(-.1f, 0f, -.1f));
                vertices.Add(at + new Vector3(0f, 0f, .2f));
                vertices.Add(at + new Vector3(.1f, 0f, -.1f));
            }
            return Mesh(vertices.ToArray(), Enumerable.Range(0, vertices.Count).ToArray());
        }

        static ProbeTriangle[] Build(ProbeGeometrySnapshot snapshot) => snapshot.BuildTriangles(CancellationToken.None);

        static string AreaOf(ProbeGeometrySnapshot snapshot, ProbeTriangle triangle) => snapshot.Sources[triangle.source].area;

        static string[] Areas(ProbeGeometrySnapshot snapshot) => Build(snapshot).Select(triangle => AreaOf(snapshot, triangle)).ToArray();

        [Test]
        public void TheLsBoxAroundItGivesItTheCornerRoomsFloorItsShapeDoesNot()
        {
            // The defect: one box around the L holds the corner room too, and the room given first took every piece in both.
            var inCorner = new Vector3(9f, 0f, 9f);
            var around = Pieces(new[] { inCorner });
            around.AssignAreas(new List<(string room, ProbeTurnedBox box)> { ("L", Box(0f, 0f, 12f, 12f)), Corner });
            TestContext.WriteLine($"One box around the L: the corner's floor goes to {Areas(around)[0]}.");

            var shaped = Pieces(new[] { inCorner });
            shaped.AssignAreas(LInTwoBoxes.Append(Corner).ToList());
            CollectionAssert.AreEqual(new[] { "Corner" }, Areas(shaped));
        }

        [Test]
        public void ARoomDrawnInsideAnothersBoxTakesItsPartThoughItLiesDeeperInTheOuter()
        {
            // A closet drawn inside a hall's box: by depth alone the hall took the closet's floor by its walls.
            var hall = ("Hall", Box(0f, 0f, 12f, 12f));
            var closet = ("Closet", Box(9f, 9f, 11f, 11f));
            var points = new[] { new Vector3(9.2f, 0f, 10f), new Vector3(10f, 0f, 10f), new Vector3(5f, 0f, 5f), new Vector3(11.5f, 0f, 10f) };
            var snapshot = Pieces(points);
            snapshot.AssignAreas(new List<(string room, ProbeTurnedBox box)> { hall, closet });
            CollectionAssert.AreEqual(new[] { "Closet", "Closet", "Hall", "Hall" }, Areas(snapshot));

            var reversed = Pieces(points);
            reversed.AssignAreas(new List<(string room, ProbeTurnedBox box)> { closet, hall });
            CollectionAssert.AreEqual(Areas(snapshot), Areas(reversed));
        }

        [Test]
        public void BoxesThatOnlyOverlapStillGoByDepth()
        {
            var left = ("Left", Box(0f, 0f, 6f, 6f));
            var right = ("Right", Box(5f, 0f, 11f, 6f));
            Assert.IsFalse(ProbeGeometrySnapshot.HoldsInside(left.Item2, right.Item2));
            var snapshot = Pieces(new[] { new Vector3(5.2f, 0f, 3f), new Vector3(5.8f, 0f, 3f) });
            snapshot.AssignAreas(new List<(string room, ProbeTurnedBox box)> { left, right });
            CollectionAssert.AreEqual(new[] { "Left", "Right" }, Areas(snapshot));
        }

        [Test]
        public void ATurnedBoxHoldsAnotherByItsCorners()
        {
            var hall = new ProbeTurnedBox(Vector3.zero, new Vector3(10f, 3f, 4f), 30f);
            Assert.IsTrue(ProbeGeometrySnapshot.HoldsInside(hall, new ProbeTurnedBox(Vector3.zero, new Vector3(2f, 2f, 2f), 30f)));
            // The same closet turned square to the world no longer fits the hall's 4 m width at its corners when moved to its side.
            Assert.IsFalse(ProbeGeometrySnapshot.HoldsInside(hall, new ProbeTurnedBox(new Vector3(0f, 0f, 1.6f), new Vector3(2f, 2f, 2f))));
        }

        [Test]
        public void EqualBoxesHoldNeitherInside()
        {
            var box = Box(0f, 0f, 6f, 6f);
            Assert.IsFalse(ProbeGeometrySnapshot.HoldsInside(box, box));
            Assert.IsTrue(ProbeGeometrySnapshot.HoldsInside(box, Box(1f, 1f, 3f, 3f)));
        }

        [Test]
        public void TheOrderOfTheRoomsChangesNothing()
        {
            var points = new List<Vector3>();
            for (float x = .5f; x < 12f; x += 1f)
                for (float z = .5f; z < 12f; z += 1f)
                    points.Add(new Vector3(x, 0f, z));
            points.Add(new Vector3(6f, 0f, 9f)); // on the wall: as deep in either room
            var rooms = LInTwoBoxes.Append(Corner).ToList();
            var forward = Pieces(points);
            forward.AssignAreas(rooms);
            var backward = Pieces(points);
            backward.AssignAreas(Enumerable.Reverse(rooms).ToList());
            CollectionAssert.AreEqual(Areas(forward), Areas(backward));
            Assert.AreEqual("Corner", Areas(forward).Last(), "A tie goes to the room whose name comes first.");
        }

        [Test]
        public void EachPlaceGoesToTheRoomWhosePlaceItIs()
        {
            var points = new List<Vector3>();
            for (float x = .25f; x < 12f; x += .5f)
                for (float z = .25f; z < 12f; z += .5f)
                    points.Add(new Vector3(x, 0f, z));
            var snapshot = Pieces(points);
            snapshot.AssignAreas(LInTwoBoxes.Append(Corner).ToList());
            var areas = Areas(snapshot);
            int wrong = 0;
            for (int i = 0; i < points.Count; i++)
            {
                string expected = points[i].x > 6f && points[i].z > 6f ? "Corner" : "L";
                if (areas[i] != expected) wrong++;
            }
            TestContext.WriteLine($"{points.Count} places, {wrong} filed under the wrong room.");
            Assert.AreEqual(0, wrong);
        }

        [Test]
        public void AWallBetweenTheRoomsGoesToOneRoomOnce()
        {
            // A wall from z = 6 to 12 at x = 6, from the floor to 3 m.
            var snapshot = Mesh(new[] { new Vector3(6f, 0f, 6f), new Vector3(6f, 3f, 6f), new Vector3(6f, 0f, 12f), new Vector3(6f, 3f, 12f) },
                new[] { 0, 1, 2, 2, 1, 3 });
            snapshot.AssignAreas(LInTwoBoxes.Append(Corner).ToList());
            var triangles = Build(snapshot);
            Assert.AreEqual(2, triangles.Length, "The wall is not shared out.");
            Assert.IsTrue(triangles.All(triangle => AreaOf(snapshot, triangle) != null));
        }

        [Test]
        public void AFloorSlabUnderBothRoomsGivesEachItsOwnPart()
        {
            // One slab [0, 12] × [0, 12] in two triangles: both middles in the L's arms.
            var snapshot = Mesh(new[] { new Vector3(0f, 0f, 0f), new Vector3(0f, 0f, 12f), new Vector3(12f, 0f, 0f), new Vector3(12f, 0f, 12f) },
                new[] { 0, 1, 2, 2, 1, 3 });
            snapshot.AssignAreas(LInTwoBoxes.Append(Corner).ToList());
            var triangles = Build(snapshot);
            float Area(string room) => triangles.Where(triangle => AreaOf(snapshot, triangle) == room).Sum(triangle => triangle.Area);
            TestContext.WriteLine($"Slab 144 m²: whole under no room {Area(null):0.0}, L {Area("L"):0.0}, corner {Area("Corner"):0.0} m².");
            // The half whose middle is in the corner reaches into the L's arms: whole under no room, a part to each room. The
            // other half lies in the L alone and is the L's.
            Assert.AreEqual(72f, Area(null), .01f, "The half shared out stays whole: it still blocks.");
            // The corner's part: the half over its box, [5.65, 12] each way less the sliver below the diagonal.
            Assert.AreEqual(6.35f * 6.35f - .7f * .7f * .5f, Area("Corner"), .05f);
            Assert.AreEqual(72f + 6.35f * 6.35f, Area("L"), .05f, "The L gets its floor: its half and the parts in its arms.");
            foreach (var triangle in triangles.Where(triangle => AreaOf(snapshot, triangle) == "Corner"))
                Assert.IsTrue(triangle.Center.x > 5.6f && triangle.Center.z > 5.6f, "The corner's part is in the corner's box.");
            foreach (var triangle in triangles.Where(triangle => AreaOf(snapshot, triangle) == "L"))
                Assert.IsFalse(triangle.Center.x > 6.2f && triangle.Center.z > 6.2f, "The L's part is not over the corner.");
        }

        [Test]
        public void ASlabWhoseMiddlesAreInNoRoomStillGivesTheRoomItsFloor()
        {
            // A U: arms [0, 3] and [9, 12] along z [0, 10], a base [0, 12] × [10, 13]; one 12 × 13 slab in two triangles whose
            // middles fall between the arms, in no room.
            var u = new List<(string room, ProbeTurnedBox box)> { ("U", Box(0f, 0f, 3f, 10f)), ("U", Box(9f, 0f, 12f, 10f)), ("U", Box(0f, 10f, 12f, 13f)) };
            var snapshot = Mesh(new[] { new Vector3(0f, 0f, 0f), new Vector3(0f, 0f, 13f), new Vector3(12f, 0f, 0f), new Vector3(12f, 0f, 13f) },
                new[] { 0, 1, 2, 2, 1, 3 });
            snapshot.AssignAreas(u);
            var triangles = Build(snapshot);
            float inU = triangles.Where(triangle => AreaOf(snapshot, triangle) == "U").Sum(triangle => triangle.Area);
            TestContext.WriteLine($"Slab 156 m² under a U of 3 boxes: {inU:0.0} m² filed under the U.");
            Assert.Greater(inU, 3f * 10f * 2f + 12f * 3f, "Every place of the U has its floor.");
            Assert.AreEqual(156f, triangles.Where(triangle => AreaOf(snapshot, triangle) == null).Sum(triangle => triangle.Area), .01f);
        }

        [Test]
        public void ATurnedRoomIsFiledTheSlabUnderItsOwnBoxOnly()
        {
            // A room 8 × 4 m turned 30° over a slab of 30 × 30 m: the slab reaches past it (ShareInset), so the room is filed the
            // part of the slab in its turned box, never the corners of the box around it.
            var room = new ProbeTurnedBox(new Vector3(0f, 1.5f, 0f), new Vector3(8.6f, 3.6f, 4.6f), 30f);
            var snapshot = Mesh(new[] { new Vector3(-15f, 0f, -15f), new Vector3(-15f, 0f, 15f), new Vector3(15f, 0f, -15f), new Vector3(15f, 0f, 15f) },
                new[] { 0, 1, 2, 2, 1, 3 });
            snapshot.AssignAreas(new[] { (room: "Turned", box: room) });
            var filed = Build(snapshot).Where(triangle => AreaOf(snapshot, triangle) == "Turned").ToList();
            Assert.IsNotEmpty(filed);
            var grown = room.Grown(ProbeGeometrySnapshot.AreaBoxMargin + 1e-3f);
            foreach (var triangle in filed)
                foreach (var corner in new[] { triangle.a, triangle.b, triangle.c })
                    Assert.IsTrue(grown.Contains(corner), $"The room's part stays in its turned box: {corner}.");
            Assert.AreEqual((8.6f + .1f) * (4.6f + .1f), filed.Sum(triangle => triangle.Area), .05f, "The whole footprint of its box, no more.");
        }

        [Test]
        public void APieceThroughTwoStoreysGivesEachRoomOnlyItsStorey()
        {
            // Two rooms side by side downstairs, one over them upstairs; a wall at z = 3 from x = 0 to 12, from the floor to 6 m.
            Bounds Storey(float x0, float x1, float y0)
            {
                var box = new Bounds();
                box.SetMinMax(new Vector3(x0 - .3f, y0 - .3f, -.3f), new Vector3(x1 + .3f, y0 + 3.3f, 6.3f));
                return box;
            }
            var rooms = new List<(string room, ProbeTurnedBox box)> { ("A", Storey(0f, 6f, 0f)), ("B", Storey(6f, 12f, 0f)), ("Up", Storey(0f, 12f, 3.2f)) };
            var snapshot = Mesh(new[] { new Vector3(0f, 0f, 3f), new Vector3(0f, 6f, 3f), new Vector3(12f, 0f, 3f), new Vector3(12f, 6f, 3f) },
                new[] { 0, 1, 2, 2, 1, 3 });
            snapshot.AssignAreas(rooms);
            var triangles = Build(snapshot);
            foreach (var (room, box) in rooms)
            {
                var parts = triangles.Where(triangle => AreaOf(snapshot, triangle) == room).ToList();
                Assert.IsNotEmpty(parts, room);
                foreach (var triangle in parts)
                    foreach (var corner in new[] { triangle.a, triangle.b, triangle.c })
                        Assert.IsTrue(corner.y >= box.Bounds.min.y - .06f && corner.y <= box.Bounds.max.y + .06f, $"{room}'s part stays in its storey: {corner}.");
            }
        }

        [Test]
        public void ASmallPieceIsNotSharedOut()
        {
            var snapshot = Pieces(new[] { new Vector3(3f, 0f, 3f), new Vector3(9f, 0f, 9f) });
            snapshot.AssignAreas(LInTwoBoxes.Append(Corner).ToList());
            Assert.AreEqual(2, Build(snapshot).Length);
        }

        [Test]
        public void TheFoundRoomsFileTheirPlaces()
        {
            // The same rooms from the geometry: the L and its corner with thin walls between, found by ProbeRoomFinder.
            const float column = .5f;
            var cells = new List<ProbeRoomCell>();
            bool InCorner(int x, int z) => x >= 12 && z >= 12;
            for (int x = 0; x < 24; x++)
                for (int z = 0; z < 24; z++)
                {
                    byte walled = 0;
                    if (x + 1 < 24 && InCorner(x + 1, z) != InCorner(x, z)) walled |= ProbeRoomCell.WallPlusX;
                    if (x > 0 && InCorner(x - 1, z) != InCorner(x, z)) walled |= ProbeRoomCell.WallMinusX;
                    if (z + 1 < 24 && InCorner(x, z + 1) != InCorner(x, z)) walled |= ProbeRoomCell.WallPlusZ;
                    if (z > 0 && InCorner(x, z - 1) != InCorner(x, z)) walled |= ProbeRoomCell.WallMinusZ;
                    cells.Add(new ProbeRoomCell(x, z, 0f, 3f, walled));
                }
            var rooms = ProbeRoomFinder.Find(cells, column, Vector3.zero, new ProbeRoomFinderSettings());
            Assert.AreEqual(2, rooms.Count);
            var named = rooms.Select((room, i) => (name: $"Found room {i + 1}", room)).ToList();
            var boxes = named.SelectMany(pair => pair.room.Boxes.Select(box => (pair.name, box))).ToList();
            var points = cells.Select(cell => new Vector3(cell.x * column, 0f, cell.z * column)).ToList();
            var snapshot = Pieces(points);
            snapshot.AssignAreas(boxes);
            var areas = Areas(snapshot);
            int wrong = 0;
            for (int i = 0; i < cells.Count; i++)
            {
                string expected = named.Single(pair => pair.room.Cells.Contains(i)).name;
                if (areas[i] != expected) wrong++;
            }
            TestContext.WriteLine($"{cells.Count} places of {rooms.Count} found rooms in {boxes.Count} boxes, {wrong} filed under another room.");
            Assert.AreEqual(0, wrong);
        }
    
        [Test]
        public void RecalculatingTheLReplacesItsProbesAndKeepsTheCorners()
        {
            // Needs the editor (the draft is a ScriptableObject).
            var draft = ProbeDraft.Create("Assets/RoomShapes.unity");
            try
            {
                ProbeCandidate In(string room, float x, float z) =>
                    new ProbeCandidate { position = new Vector3(x, 1f, z), zone = room, purpose = ProbeCandidatePurpose.Corner };
                var rooms = LInTwoBoxes.Append(Corner).ToList();
                draft.TakeResult(new[] { In("L", 2f, 2f), In("L", 10f, 2f), In("L", 2f, 10f), In("Corner", 9f, 9f), In("Corner", 7f, 11f) },
                    resultId: "first", rooms: rooms);
                Assert.AreEqual(5, draft.probes.Count);

                // The L again, by its two boxes: its probes are replaced, the corner's (inside the box around the L) stay.
                int taken = draft.TakeResult(new[] { In("L", 3f, 3f), In("L", 11f, 3f), In("L", 3f, 11f) }, resultId: "second", rooms: LInTwoBoxes);
                Assert.AreEqual(3, taken);
                CollectionAssert.AreEquivalent(new[] { new Vector3(3f, 1f, 3f), new Vector3(11f, 1f, 3f), new Vector3(3f, 1f, 11f) },
                    draft.probes.Where(probe => probe.zone == "L").Select(probe => probe.position).ToArray());
                CollectionAssert.AreEquivalent(new[] { new Vector3(9f, 1f, 9f), new Vector3(7f, 1f, 11f) },
                    draft.probes.Where(probe => probe.zone == "Corner").Select(probe => probe.position).ToArray());
            }
            finally
            {
                Object.DestroyImmediate(draft);
            }
        }
        // Level_Plan's Area_Service: the rules name the room, its props are under it, the garage's walls are one model beside it
        // under the same parent ("No architecture found"). The model standing round the room is handed over as its shell; a
        // mountain round everything and a room with walls of its own are left as they are.
        [Test]
        public void ANamedRoomWhoseWallsStandBesideItTakesThem()
        {
            var snapshot = new ProbeGeometrySnapshot();
            var props = new Bounds(new Vector3(0f, 1.5f, 0f), new Vector3(5f, 3f, 5f));
            Block(snapshot, "Garage/Area_Service/Crate", new Bounds(new Vector3(1f, .5f, 1f), Vector3.one), "Area_Service", ProbeGeometryClass.Furniture);
            Block(snapshot, "Garage/garage_service", new Bounds(new Vector3(0f, 1.75f, 0f), new Vector3(6f, 3.5f, 6f)), null, ProbeGeometryClass.Furniture);
            Block(snapshot, "Mountain", new Bounds(new Vector3(0f, 0f, 0f), new Vector3(200f, 50f, 200f)), null, ProbeGeometryClass.Furniture);
            var other = new Bounds(new Vector3(0f, 1.5f, 0f), new Vector3(5.5f, 3f, 5.5f));
            Block(snapshot, "Area_Walled/Shell", other, "Area_Walled", ProbeGeometryClass.Architecture);

            var bare = snapshot.BareRooms(new[] { (room: "Area_Service", box: (ProbeTurnedBox)props), (room: "Area_Walled", box: (ProbeTurnedBox)other) });

            Assert.AreEqual(1, bare.Count, "Only the room with no shell of its own");
            Assert.AreEqual("Area_Service", bare[0].room);
            Assert.AreEqual(6f, bare[0].box.size.x, .001f, "Grown round the garage, not the mountain");
            snapshot.AssignAreas(bare);
            var triangles = Build(snapshot);
            var garage = triangles.Where(triangle => snapshot.Sources[triangle.source].path == "Garage/garage_service").ToList();
            Assert.IsNotEmpty(garage);
            Assert.IsTrue(garage.All(triangle => AreaOf(snapshot, triangle) == "Area_Service"
                && snapshot.Sources[triangle.source].kind == ProbeGeometryClass.Architecture), "The garage is the room's shell");
            Assert.IsTrue(triangles.Where(triangle => snapshot.Sources[triangle.source].path == "Mountain").All(triangle => AreaOf(snapshot, triangle) == null),
                "The mountain's faces lie outside the room's box");
        }

        // Level_Plan's Univer Area_0_1: the room's walls and floors are under the room but in a props container, so the rules
        // call every piece furniture and the room has no architecture ("No architecture found"). Its large static pieces are
        // its shell; a crate, a moving door and a room the rules give walls are left as they are.
        [Test]
        public void ANamedRoomWhoseWallsTheRulesCallPropsTakesItsLargePiecesAsItsShell()
        {
            var snapshot = new ProbeGeometrySnapshot();
            Block(snapshot, "Univer/Area_0_1/StaticProps/Floor", new Bounds(new Vector3(0f, -.1f, 0f), new Vector3(8f, .2f, 6f)), "Area_0_1", ProbeGeometryClass.Furniture);
            Block(snapshot, "Univer/Area_0_1/StaticProps/Wall", new Bounds(new Vector3(4f, 1.5f, 0f), new Vector3(.2f, 3f, 6f)), "Area_0_1", ProbeGeometryClass.Furniture);
            Block(snapshot, "Univer/Area_0_1/StaticProps/Crate", new Bounds(new Vector3(1f, .5f, 1f), Vector3.one), "Area_0_1", ProbeGeometryClass.Furniture);
            Block(snapshot, "Univer/Area_0_1/StaticProps/Desk", new Bounds(new Vector3(-2f, .4f, 1f), new Vector3(1.6f, .8f, .8f)), "Area_0_1", ProbeGeometryClass.Furniture);
            Block(snapshot, "Area_Walled/Shell", new Bounds(new Vector3(20f, 1.5f, 0f), new Vector3(5f, 3f, 5f)), "Area_Walled", ProbeGeometryClass.Architecture);
            Block(snapshot, "Area_Walled/Rug", new Bounds(new Vector3(20f, .01f, 0f), new Vector3(3f, .02f, 3f)), "Area_Walled", ProbeGeometryClass.Furniture);

            var given = snapshot.OwnShells(new[] { "Area_0_1", "Area_Walled" });

            CollectionAssert.AreEqual(new[] { "Area_0_1" }, given);
            ProbeGeometryClass KindOf(string path) => snapshot.Sources.First(source => source.path == path).kind;
            Assert.AreEqual(ProbeGeometryClass.Architecture, KindOf("Univer/Area_0_1/StaticProps/Floor"));
            Assert.AreEqual(ProbeGeometryClass.Architecture, KindOf("Univer/Area_0_1/StaticProps/Wall"));
            Assert.AreEqual(ProbeGeometryClass.Furniture, KindOf("Univer/Area_0_1/StaticProps/Crate"), "small: furniture");
            Assert.AreEqual(ProbeGeometryClass.Furniture, KindOf("Univer/Area_0_1/StaticProps/Desk"), "small: furniture");
            Assert.AreEqual(ProbeGeometryClass.Furniture, KindOf("Area_Walled/Rug"), "a room with walls of its own keeps its rules");
            Assert.IsEmpty(snapshot.BareRooms(new[] { (room: "Area_0_1", box: (ProbeTurnedBox)new Bounds(Vector3.up * 1.5f, new Vector3(8f, 3f, 6f))) }), "shelled now");
        }

        // Level_Plan's Area_1_0_Roof and Area_6_0: the building's shell is cut into many pieces under no room, none of them
        // round the room (each 0.01-0.08 of its box). The pieces that stand in the room's box make its shell together; a
        // neighbour's wall far off and the ground under the whole level are not the room's.
        [Test]
        public void ANamedRoomTakesItsShellCutIntoPieces()
        {
            var snapshot = new ProbeGeometrySnapshot();
            var room = new Bounds(new Vector3(0f, 1.5f, 0f), new Vector3(6f, 3f, 6f));
            Block(snapshot, "Building/Area_6_0/Bench", new Bounds(new Vector3(1f, .3f, 1f), new Vector3(1.5f, .6f, .5f)), "Area_6_0", ProbeGeometryClass.Furniture);
            Block(snapshot, "Building/SM_Facade_N", new Bounds(new Vector3(0f, 1.5f, 3f), new Vector3(6f, 3f, .2f)), null, ProbeGeometryClass.Furniture);
            Block(snapshot, "Building/SM_Facade_S", new Bounds(new Vector3(0f, 1.5f, -3f), new Vector3(6f, 3f, .2f)), null, ProbeGeometryClass.Furniture);
            Block(snapshot, "Building/SM_Facade_E", new Bounds(new Vector3(3f, 1.5f, 0f), new Vector3(.2f, 3f, 6f)), null, ProbeGeometryClass.Furniture);
            Block(snapshot, "Building/SM_Slab", new Bounds(new Vector3(0f, -.1f, 0f), new Vector3(6f, .2f, 6f)), null, ProbeGeometryClass.Furniture);
            Block(snapshot, "Neighbour/Wall", new Bounds(new Vector3(30f, 1.5f, 0f), new Vector3(.2f, 3f, 6f)), null, ProbeGeometryClass.Furniture);
            Block(snapshot, "Ground", new Bounds(new Vector3(0f, -1f, 0f), new Vector3(300f, 1f, 300f)), null, ProbeGeometryClass.Furniture);

            var bare = snapshot.BareRooms(new[] { (room: "Area_6_0", box: (ProbeTurnedBox)room) });

            Assert.AreEqual(1, bare.Count);
            Assert.AreEqual(6.1f, bare[0].box.size.x, .01f, "grown round the facade, not the neighbour or the ground");
            snapshot.AssignAreas(bare);
            var triangles = Build(snapshot);
            Assert.IsTrue(triangles.Where(triangle => snapshot.Sources[triangle.source].path.StartsWith("Building/SM_"))
                .All(triangle => AreaOf(snapshot, triangle) == "Area_6_0" && snapshot.Sources[triangle.source].kind == ProbeGeometryClass.Architecture),
                "the facade and the slab are the room's shell");
            Assert.IsTrue(triangles.Where(triangle => snapshot.Sources[triangle.source].path == "Neighbour/Wall").All(triangle => AreaOf(snapshot, triangle) == null));

            // A single wall by the room is not a room's shell.
            var lone = new ProbeGeometrySnapshot();
            Block(lone, "Fence", new Bounds(new Vector3(3f, 1f, 0f), new Vector3(.2f, 2f, 6f)), null, ProbeGeometryClass.Furniture);
            Assert.IsEmpty(lone.BareRooms(new[] { (room: "Area_6_0", box: (ProbeTurnedBox)room) }));
        }

        // A box as a mesh of 12 triangles under one source.
        static void Block(ProbeGeometrySnapshot snapshot, string path, Bounds box, string area, ProbeGeometryClass kind)
        {
            var min = box.min;
            var max = box.max;
            var vertices = new Vector3[8];
            for (int i = 0; i < 8; i++)
                vertices[i] = new Vector3((i & 1) == 0 ? min.x : max.x, (i & 2) == 0 ? min.y : max.y, (i & 4) == 0 ? min.z : max.z);
            var triangles = new[] { 0, 2, 1, 1, 2, 3, 4, 5, 6, 5, 7, 6, 0, 1, 4, 1, 5, 4, 2, 6, 3, 3, 6, 7, 0, 4, 2, 2, 4, 6, 1, 3, 5, 3, 7, 5 };
            int mesh = snapshot.AddMesh(vertices, new[] { triangles });
            snapshot.AddInstance(mesh, Matrix4x4.identity, new[] { new ProbeGeometrySource
            {
                path = path, area = area, kind = kind, architecture = kind == ProbeGeometryClass.Architecture,
            } });
        }
    }
}
