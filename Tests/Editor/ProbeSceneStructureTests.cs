using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.UnityMeshLab.Tests
{
    // The scene's structure read for rooms: by what the objects hold, how they are nested and what they are named, with no
    // list written by hand. The hierarchies are plain nodes; the last tests read real objects.
    public sealed class ProbeSceneStructureTests
    {
        private readonly List<Object> _created = new List<Object>();

        [TearDown]
        public void TearDown()
        {
            foreach (var created in _created.Where(created => created != null))
                Object.DestroyImmediate(created);
            _created.Clear();
        }

        [Test]
        public void ARenderersBoxSaysWhatPieceItIs()
        {
            var settings = new ProbeStructureSettings();
            Assert.AreEqual(ProbeStructureShape.Wall, ProbeSceneStructure.ShapeOf(new Vector3(4f, 3f, .2f), settings));
            Assert.AreEqual(ProbeStructureShape.Wall, ProbeSceneStructure.ShapeOf(new Vector3(.2f, 3f, 1f), settings), "A metre-wide module of a kit");
            Assert.AreEqual(ProbeStructureShape.Slab, ProbeSceneStructure.ShapeOf(new Vector3(4f, .2f, 4f), settings));
            Assert.AreEqual(ProbeStructureShape.Shell, ProbeSceneStructure.ShapeOf(new Vector3(5f, 3f, 6f), settings));
            Assert.AreEqual(ProbeStructureShape.Small, ProbeSceneStructure.ShapeOf(new Vector3(.5f, 1f, .5f), settings), "A chair");
            Assert.AreEqual(ProbeStructureShape.Small, ProbeSceneStructure.ShapeOf(new Vector3(1.2f, .8f, .7f), settings), "A table");
        }

        [Test]
        public void ANameGivesItsFamilyAndItsPlainForm()
        {
            Assert.AreEqual("Area_", ProbeSceneStructure.HeadOf("Area_0_1"));
            Assert.AreEqual("Room", ProbeSceneStructure.HeadOf("Room12"));
            Assert.AreEqual("", ProbeSceneStructure.HeadOf("Kitchen"));
            Assert.AreEqual("", ProbeSceneStructure.HeadOf(""));
            Assert.AreEqual("Props", ProbeSceneStructure.Plain("Props (2)"));
            Assert.AreEqual("Props", ProbeSceneStructure.Plain("Props_01"));
            Assert.AreEqual("Props", ProbeSceneStructure.Plain("Props"));
            Assert.AreEqual("12", ProbeSceneStructure.Plain("12"), "A name that is only a number is kept");
        }

        [Test]
        public void ANodeListedBeforeItsParentIsRefused()
        {
            var nodes = new List<ProbeStructureNode> { new ProbeStructureNode { name = "Child", parent = 1 }, new ProbeStructureNode { name = "Parent" } };
            Assert.Throws<System.ArgumentException>(() => ProbeSceneStructure.Analyse(nodes));
        }

        // No name says "room" here: three folders that each hold walls and a floor and stand apart are the rooms, and the
        // folder over them is a group.
        [Test]
        public void FoldersWithAShellStandingSideBySideAreRooms()
        {
            var nodes = new List<ProbeStructureNode>();
            int level = Folder(nodes, "Level");
            int kitchen = Room(nodes, "Kitchen", level, new Vector3(0f, 0f, 0f));
            int hall = Room(nodes, "Hall", level, new Vector3(10f, 0f, 0f));
            int store = Room(nodes, "Store", level, new Vector3(20f, 0f, 0f));

            var report = ProbeSceneStructure.Analyse(nodes, Settings());

            CollectionAssert.AreEqual(new[] { kitchen, hall, store }, report.Rooms.Select(room => room.node));
            Assert.IsTrue(report.Rooms.All(room => room.reason == ProbeStructureReason.Contents));
            Assert.AreEqual(3, report.Found);
            Assert.AreEqual(0, report.Named);
            CollectionAssert.AreEqual(new[] { level }, report.Groups);
            Assert.AreEqual("", report.Prefix);
            Assert.AreEqual(4.2f, report.Rooms[0].bounds.size.x, .001f, "The room's box is the box round its meshes");
            Assert.IsEmpty(report.Problems);
        }

        // The layers of one room lie over each other: the folder that holds the walls and the folder that holds the furniture
        // are no rooms, the object over both is.
        [Test]
        public void TheLayersOfOneRoomAreNoRoomsOfTheirOwn()
        {
            var nodes = new List<ProbeStructureNode>();
            int house = Folder(nodes, "House");
            Shell(nodes, house, Vector3.zero);
            int props = Folder(nodes, "Props", house);
            Model(nodes, "Chair", props, new Vector3(.5f, .5f, .5f), new Vector3(.5f, 1f, .5f));
            Model(nodes, "Table", props, new Vector3(-.5f, .4f, 0f), new Vector3(1.2f, .8f, .7f));

            var report = ProbeSceneStructure.Analyse(nodes, Settings());

            CollectionAssert.AreEqual(new[] { house }, report.Rooms.Select(room => room.node));
            Assert.IsEmpty(report.Groups);
            Assert.IsEmpty(report.Strays);
        }

        // A level filed as one folder with its one building and its ground: the building is the room, not the level.
        [Test]
        public void AFolderRoundOneRoomAndWhatStandsOutsideItIsNoRoom()
        {
            var nodes = new List<ProbeStructureNode>();
            int level = Folder(nodes, "Level");
            int building = Room(nodes, "Building", level, Vector3.zero);
            int terrain = Folder(nodes, "Terrain", level);
            Model(nodes, "Ground", terrain, new Vector3(30f, 0f, 30f), new Vector3(100f, .2f, 100f));

            var report = ProbeSceneStructure.Analyse(nodes, Settings());

            CollectionAssert.AreEqual(new[] { building }, report.Rooms.Select(room => room.node));
            CollectionAssert.AreEqual(new[] { terrain }, report.Strays);
            Assert.IsEmpty(report.Groups);
        }

        [Test]
        public void ASmallDistantObjectDoesNotHideTheRoomWithinALevel()
        {
            var nodes = new List<ProbeStructureNode>();
            int level = Folder(nodes, "Level");
            int building = Room(nodes, "Building", level, Vector3.zero);
            int stray = Model(nodes, "Crate", level, new Vector3(100f, .5f, 100f), Vector3.one);
            var report = ProbeSceneStructure.Analyse(nodes, Settings());
            CollectionAssert.AreEqual(new[] { building }, report.Rooms.Select(room => room.node));
            CollectionAssert.Contains(report.Strays, stray);
        }

        // The rooms the project's rules name stay as they are; a room beside them that no rule names is found and reported.
        [Test]
        public void RoomsTheRulesNameAreKeptAndTheOthersBesideThemReported()
        {
            var nodes = new List<ProbeStructureNode>();
            int level = Folder(nodes, "Level");
            int first = Room(nodes, "Area_0", level, new Vector3(0f, 0f, 0f), named: true);
            int second = Room(nodes, "Area_1", level, new Vector3(10f, 0f, 0f), named: true);
            int annex = Room(nodes, "Annex", level, new Vector3(20f, 0f, 0f));

            var report = ProbeSceneStructure.Analyse(nodes, Settings());

            CollectionAssert.AreEqual(new[] { first, second, annex }, report.Rooms.Select(room => room.node));
            Assert.AreEqual(2, report.Named);
            Assert.AreEqual(ProbeStructureReason.Contents, report.Rooms[2].reason);
            Assert.AreEqual("Area_", report.Prefix);
            var problem = report.Problems.Single();
            Assert.AreEqual(ProbeStructureProblemKind.Unnamed, problem.kind);
            Assert.AreEqual(ProbeStructureSeverity.Warning, problem.severity);
            CollectionAssert.AreEqual(new[] { annex }, problem.nodes);
            StringAssert.Contains("Annex", problem.text);
        }

        // A folder whose walls are filed elsewhere reads as no room by its contents; named like the rooms beside it, it is one.
        // One of that name holding nothing is reported and not calculated.
        [Test]
        public void AFolderNamedLikeTheRoomsBesideItIsARoom()
        {
            var nodes = new List<ProbeStructureNode>();
            int level = Folder(nodes, "Level");
            int first = Room(nodes, "Area_0", level, new Vector3(0f, 0f, 0f));
            int second = Room(nodes, "Area_1", level, new Vector3(10f, 0f, 0f));
            int third = Folder(nodes, "Area_2", level);
            int props = Folder(nodes, "Props", third);
            Model(nodes, "Chair", props, new Vector3(18.5f, .5f, -1.5f), new Vector3(.5f, 1f, .5f));
            Model(nodes, "Shelf", props, new Vector3(21.5f, 1.2f, 1.5f), new Vector3(.5f, 2.4f, .5f));
            int hollow = Folder(nodes, "Area_3", level);
            int other = Folder(nodes, "Lamps", level);
            Model(nodes, "Lamp", other, new Vector3(40f, 2f, 0f), new Vector3(.3f, .3f, .3f));

            var report = ProbeSceneStructure.Analyse(nodes, Settings());

            CollectionAssert.AreEqual(new[] { first, second, third }, report.Rooms.Select(room => room.node));
            Assert.AreEqual(ProbeStructureReason.FamilyName, report.Rooms[2].reason);
            Assert.AreEqual("Area_", report.Prefix);
            CollectionAssert.AreEqual(new[] { other }, report.Strays, "A folder of another name stays what it was");
            var problem = report.Problems.Single();
            Assert.AreEqual(ProbeStructureProblemKind.EmptyRoom, problem.kind);
            CollectionAssert.AreEqual(new[] { hollow }, problem.nodes);
        }

        // A car or a fence filed among the rooms and named like them is lower or narrower than a room: no room, and said so.
        // With the size check off, the name alone makes them rooms as before.
        [Test]
        public void ACarOrAFenceNamedLikeTheRoomsIsNoRoom()
        {
            var nodes = new List<ProbeStructureNode>();
            int level = Folder(nodes, "Level");
            int first = Room(nodes, "Garage_0", level, new Vector3(0f, 0f, 0f));
            int second = Room(nodes, "Garage_1", level, new Vector3(10f, 0f, 0f));
            int car = Folder(nodes, "Garage_Car", level);
            Model(nodes, "Body", car, new Vector3(20f, .75f, 0f), new Vector3(4.5f, 1.5f, 2f));
            Model(nodes, "Wheels", car, new Vector3(20f, .3f, 0f), new Vector3(4f, .6f, 2f));
            int fence = Folder(nodes, "Garage_Fence", level);
            Model(nodes, "Panel", fence, new Vector3(30f, 1f, 0f), new Vector3(12f, 2f, .1f));
            Model(nodes, "Panel", fence, new Vector3(42f, 1f, 0f), new Vector3(12f, 2f, .1f));

            var report = ProbeSceneStructure.Analyse(nodes, Settings());

            CollectionAssert.AreEqual(new[] { first, second }, report.Rooms.Select(room => room.node));
            CollectionAssert.IsSubsetOf(new[] { car, fence }, report.Strays);
            var problem = report.Problems.Single(issue => issue.kind == ProbeStructureProblemKind.NotRoom);
            CollectionAssert.AreEquivalent(new[] { car, fence }, problem.nodes);
            StringAssert.Contains("Garage_Car", problem.text);

            var loose = Settings();
            loose.FamilySize = false;
            var byName = ProbeSceneStructure.Analyse(nodes, loose);
            CollectionAssert.AreEqual(new[] { first, second, car, fence }, byName.Rooms.Select(room => room.node));
            Assert.IsTrue(byName.Rooms.Skip(2).All(room => room.reason == ProbeStructureReason.FamilyName));
        }

        // A garage whose collision is filed in a folder beside its meshes is a room: the collider stands in its box. A collider
        // elsewhere does not make it one, nor one beside it with the neighbours' colliders switched off.
        [TestCase(true, 1, true)]
        [TestCase(false, 1, false)]
        [TestCase(true, 0, false)]
        public void ARoomWithItsCollidersInAFolderBesideItIsKept(bool colliderInside, int levels, bool kept)
        {
            var nodes = new List<ProbeStructureNode>();
            int garages = Folder(nodes, "Garages");
            int bare = nodes.Count;
            int garage = Room(nodes, "garage_service_A_1", garages, new Vector3(0f, 0f, 0f), 6f, 8f);
            for (int i = bare; i < nodes.Count; i++)
                nodes[i].colliders = 0;
            int other = Room(nodes, "Workshop", garages, new Vector3(20f, 0f, 0f));
            int collision = Folder(nodes, "Collision", garages);
            nodes[collision].colliders = 0;
            var solid = new ProbeStructureNode
            {
                name = "garage_service_A_1_COL", parent = collision, colliders = 2, hasColliderBounds = true,
                colliderBounds = new Bounds(colliderInside ? new Vector3(0f, 1.5f, 0f) : new Vector3(60f, 1.5f, 0f), new Vector3(6f, 3f, 8f)),
            };
            nodes.Add(solid);

            var settings = Settings();
            settings.NeighbourColliderLevels = levels;
            var report = ProbeSceneStructure.Analyse(nodes, settings);

            var expected = kept ? new[] { garage, other } : new[] { other };
            CollectionAssert.AreEqual(expected, report.Rooms.Select(room => room.node));
            if (!kept)
                CollectionAssert.Contains(report.Strays, garage);
        }

        // A room at the scene's root has no folder to look beside: a collider elsewhere in the scene, standing in its box, does not
        // make it a room (graphify, PR 879). Put under a folder, the same collider beside it does.
        [TestCase(false, false)]
        [TestCase(true, true)]
        public void ARoomAtTheRootTakesNoColliderFromAnywhere(bool inFolder, bool kept)
        {
            var nodes = new List<ProbeStructureNode>();
            int holder = inFolder ? Folder(nodes, "Garages") : -1;
            int bare = nodes.Count;
            int garage = Room(nodes, "Garage", holder, Vector3.zero, 6f, 8f);
            for (int i = bare; i < nodes.Count; i++)
                nodes[i].colliders = 0;
            int other = Room(nodes, "Workshop", holder, new Vector3(20f, 0f, 0f));
            int elsewhere = Folder(nodes, inFolder ? "Collision" : "Level", holder);
            nodes[elsewhere].colliders = 0;
            nodes.Add(new ProbeStructureNode
            {
                name = "Garage_COL", parent = elsewhere, colliders = 1, hasColliderBounds = true,
                colliderBounds = new Bounds(new Vector3(0f, 1.5f, 0f), new Vector3(6f, 3f, 8f)),
            });

            var report = ProbeSceneStructure.Analyse(nodes, Settings());

            CollectionAssert.AreEqual(kept ? new[] { garage, other } : new[] { other }, report.Rooms.Select(room => room.node));
        }

        // One object holding the floors of two rooms 20 m apart (Codex, PR 879): each room finds its own floor among them.
        [Test]
        public void ACollisionObjectOfSeveralRoomsGivesEachItsCollider()
        {
            var nodes = new List<ProbeStructureNode>();
            int garages = Folder(nodes, "Garages");
            int bare = nodes.Count;
            int a = Room(nodes, "Garage_A", garages, Vector3.zero, 6f, 8f);
            int b = Room(nodes, "Garage_B", garages, new Vector3(20f, 0f, 0f), 6f, 8f);
            for (int i = bare; i < nodes.Count; i++)
                nodes[i].colliders = 0;
            var floors = new ProbeStructureNode { name = "Collision", parent = garages, colliders = 2, hasColliderBounds = true };
            floors.colliderBoxes.Add(new Bounds(Vector3.zero, new Vector3(6f, 0f, 8f)));
            floors.colliderBoxes.Add(new Bounds(new Vector3(20f, 0f, 0f), new Vector3(6f, 0f, 8f)));
            floors.colliderBounds = new Bounds(new Vector3(10f, 0f, 0f), new Vector3(26f, 0f, 8f));
            nodes.Add(floors);

            var report = ProbeSceneStructure.Analyse(nodes, Settings());

            CollectionAssert.AreEqual(new[] { a, b }, report.Rooms.Select(room => room.node));
        }

        // A collider as flat as a floor, a mesh with no thickness, still stands in the room's box: a floor as wide as the box, on
        // the room's floor or on its bottom face (Codex, PR 879: there it lost half its thickness to the face); not one under it.
        [TestCase(0f, true)]
        [TestCase(-.1f, true)]
        [TestCase(-.4f, false)]
        public void AFlatColliderBesideARoomCounts(float floorY, bool kept)
        {
            var nodes = new List<ProbeStructureNode>();
            int garages = Folder(nodes, "Garages");
            int bare = nodes.Count;
            int garage = Room(nodes, "Garage", garages, Vector3.zero, 6f, 8f);
            for (int i = bare; i < nodes.Count; i++)
                nodes[i].colliders = 0;
            int other = Room(nodes, "Workshop", garages, new Vector3(20f, 0f, 0f));
            nodes.Add(new ProbeStructureNode
            {
                name = "Floor_COL", parent = garages, colliders = 1, hasColliderBounds = true,
                colliderBounds = new Bounds(new Vector3(0f, floorY, 0f), new Vector3(6.2f, 0f, 8.2f)),
            });

            var report = ProbeSceneStructure.Analyse(nodes, Settings());

            CollectionAssert.AreEqual(kept ? new[] { garage, other } : new[] { other }, report.Rooms.Select(room => room.node));
        }

        // Two named rooms over the same part of a found room count that part once (Codex, PR 879): under half of it in
        // them, it stays a room, though the two shares add up to more.
        [Test]
        public void NamedRoomsOverTheSamePartCountItOnce()
        {
            var nodes = new List<ProbeStructureNode>();
            int level = Folder(nodes, "Level");
            int a = Room(nodes, "Area_Hall_0", level, new Vector3(36f, 0f, 0f), 6f, 6f, named: true);
            int b = Room(nodes, "Area_Hall_1", level, new Vector3(36f, 0f, .5f), 6f, 6f, named: true);
            int annex = Room(nodes, "Annex", level, new Vector3(40f, 0f, 0f));

            var report = ProbeSceneStructure.Analyse(nodes, Settings());

            CollectionAssert.AreEqual(new[] { a, b, annex }, report.Rooms.Select(room => room.node));
            var room = new Bounds(new Vector3(40f, 1.45f, 0f), new Vector3(4.2f, 3.1f, 4.2f));
            var hall = new Bounds(new Vector3(36f, 1.45f, 0f), new Vector3(6.2f, 3.1f, 6.2f));
            Assert.AreEqual(1.2f / 4.2f, ProbeSceneStructure.ShareInAny(room, new[] { hall, hall }), 1e-4f);
            Assert.AreEqual(2f * 1.2f / 4.2f, ProbeSceneStructure.ShareIn(room, hall) * 2f, 1e-4f);
        }

        // A facade filed beside the rooms the rules name, lying in their boxes, reads as a room by its walls: it is a part of
        // the named rooms. A room beside them, outside their boxes, is still found.
        [Test]
        public void AFoundRoomLyingInTheNamedRoomsIsTheirPart()
        {
            var nodes = new List<ProbeStructureNode>();
            int level = Folder(nodes, "Level");
            int a = Room(nodes, "Area_Univer_0", level, new Vector3(0f, 0f, 0f), 10f, 10f, named: true);
            int b = Room(nodes, "Area_Univer_1", level, new Vector3(20f, 0f, 0f), 10f, 10f, named: true);
            int facade = Room(nodes, "Univer_Facade_North", level, new Vector3(0f, 0f, 3f), 8f, 3f);
            int annex = Room(nodes, "Annex", level, new Vector3(40f, 0f, 0f));

            var report = ProbeSceneStructure.Analyse(nodes, Settings());

            CollectionAssert.AreEqual(new[] { a, b, annex }, report.Rooms.Select(room => room.node));
            CollectionAssert.Contains(report.Strays, facade);
            var problem = report.Problems.Single(issue => issue.kind == ProbeStructureProblemKind.NotRoom);
            CollectionAssert.AreEqual(new[] { facade }, problem.nodes);
            Assert.IsFalse(report.Problems.Any(issue => issue.kind == ProbeStructureProblemKind.Overlap), "What is no room overlaps no room");

            var settings = Settings();
            settings.InsideNamed = 0f;
            CollectionAssert.AreEqual(new[] { a, b, facade, annex }, ProbeSceneStructure.Analyse(nodes, settings).Rooms.Select(room => room.node));
        }

        // Both rooms by their shells (Codex, 2026-12-22): a found room beside a named one, a thing of its own standing in the named
        // room, is no building round it. The player's space is asked in the same box.
        [TestCase("StaticModules")]
        [TestCase("Walls")]
        public void AFoundRoomWithAThingInTheNamedRoomBesideItStaysARoom(string container)
        {
            var nodes = new List<ProbeStructureNode>();
            int level = Folder(nodes, "Level");
            int named = Room(nodes, "Area_Univer_0", level, new Vector3(2f, 0f, 0f), named: true);
            int annex = Room(nodes, "Annex", level, new Vector3(8f, 0f, 0f), 6f, 4f, container: container);
            int props = Folder(nodes, "Props", annex);
            Model(nodes, "Table", props, new Vector3(10f, .5f, 1f), Vector3.one);
            Model(nodes, "Chair", props, new Vector3(1f, .5f, -1f), Vector3.one * .5f);
            var asked = new List<Bounds>();

            var report = ProbeSceneStructure.Analyse(nodes, Settings(), box =>
            {
                asked.Add(box);
                return .5f;
            });

            CollectionAssert.AreEqual(new[] { named, annex }, report.Rooms.Select(room => room.node));
            Assert.Greater(asked.Single().min.x, 4.5f, "The player is looked for in the shell's box, not up to the chair");
        }

        // A found room round a room the rules name (a Shell holding the Lobby) would calculate the named room twice: it is the
        // named room's building, no room. A found room beside the named one stays a room.
        [Test]
        public void AFoundRoomHoldingANamedRoomIsNoRoom()
        {
            var nodes = new List<ProbeStructureNode>();
            int level = Folder(nodes, "Level");
            int lobby = Room(nodes, "Area_1_1_Lobby", level, new Vector3(0f, 0f, 0f), 6f, 6f, named: true);
            int shell = Room(nodes, "Shell", level, new Vector3(1f, 0f, 0f), 10f, 9f);
            int annex = Room(nodes, "Annex", level, new Vector3(40f, 0f, 0f));

            var report = ProbeSceneStructure.Analyse(nodes, Settings());

            CollectionAssert.AreEqual(new[] { lobby, annex }, report.Rooms.Select(room => room.node));
            CollectionAssert.Contains(report.Strays, shell);
            var problem = report.Problems.Single(issue => issue.kind == ProbeStructureProblemKind.NotRoom);
            CollectionAssert.AreEqual(new[] { shell }, problem.nodes);
            Assert.IsFalse(report.Problems.Any(issue => issue.kind == ProbeStructureProblemKind.Overlap), "No room is doubled");
        }

        // In a small scene, a named background around two found rooms is still their surroundings, not a room they are parts of
        // (Codex, PR 879): both are kept, though three rooms are too few to drop a background.
        [Test]
        public void ANamedBackgroundAroundTwoRoomsLeavesThemRooms()
        {
            var nodes = new List<ProbeStructureNode>();
            int level = Folder(nodes, "Level");
            var rooms = Enumerable.Range(0, 2).Select(i => Room(nodes, "Room_" + i, level, new Vector3(i * 10f, 0f, 0f))).ToList();
            int background = Folder(nodes, "Background", room: true);
            Model(nodes, "Ground", background, new Vector3(5f, -1f, 0f), new Vector3(400f, .2f, 400f));
            Model(nodes, "Hills", background, new Vector3(5f, 20f, 200f), new Vector3(400f, 40f, .5f));
            Model(nodes, "Hills", background, new Vector3(5f, 20f, -200f), new Vector3(400f, 40f, .5f));
            Model(nodes, "Hills", background, new Vector3(205f, 20f, 0f), new Vector3(.5f, 40f, 400f));

            var report = ProbeSceneStructure.Analyse(nodes, Settings());

            CollectionAssert.AreEqual(rooms.Concat(new[] { background }), report.Rooms.Select(room => room.node));
        }

        // A background block filed away from the rooms, read as a room by its slabs and walls, holds every room in its box: it is
        // the scenery around them, dropped and said so as a warning. One the rules name stays a room; with the check off it is
        // only noted as huge.
        [TestCase(false, .5f, false)]
        [TestCase(true, .5f, true)]
        [TestCase(false, 0f, true)]
        public void ABackgroundHoldingTheRoomsIsNoRoom(bool named, float holds, bool kept)
        {
            var nodes = new List<ProbeStructureNode>();
            int level = Folder(nodes, "Level");
            var rooms = Enumerable.Range(0, 4).Select(i => Room(nodes, "Room_" + i, level, new Vector3(i * 10f, 0f, 0f))).ToList();
            int background = Folder(nodes, "Background", room: named);
            Model(nodes, "Ground", background, new Vector3(15f, -1f, 0f), new Vector3(400f, .2f, 400f));
            Model(nodes, "Hills", background, new Vector3(15f, 20f, 200f), new Vector3(400f, 40f, .5f));
            Model(nodes, "Hills", background, new Vector3(15f, 20f, -200f), new Vector3(400f, 40f, .5f));
            Model(nodes, "Hills", background, new Vector3(215f, 20f, 0f), new Vector3(.5f, 40f, 400f));

            var settings = Settings();
            settings.HugeHolds = holds;
            var report = ProbeSceneStructure.Analyse(nodes, settings);

            var huge = report.Problems.Single(issue => issue.kind == ProbeStructureProblemKind.Huge);
            CollectionAssert.AreEqual(new[] { background }, huge.nodes);
            if (kept)
            {
                CollectionAssert.AreEqual(rooms.Concat(new[] { background }), report.Rooms.Select(room => room.node));
                Assert.AreEqual(ProbeStructureSeverity.Note, huge.severity);
            }
            else
            {
                CollectionAssert.AreEqual(rooms, report.Rooms.Select(room => room.node));
                CollectionAssert.Contains(report.Strays, background);
                Assert.AreEqual(ProbeStructureSeverity.Warning, huge.severity);
                StringAssert.Contains("holds 4 of 4", huge.text);
            }
        }

        // Named rooms with no collider of their own beside a wide folder that has one: the rooms stay as named, and the folder
        // stays open ground, no extra room (CodeRabbit on PR 877).
        [Test]
        public void NamedRoomsWithNoColliderLeaveTheWideFolderOpenGround()
        {
            var nodes = new List<ProbeStructureNode>();
            int level = Folder(nodes, "Level");
            int bare = nodes.Count;
            int a = Room(nodes, "North", level, new Vector3(0f, 0f, 0f), named: true);
            int b = Room(nodes, "Middle", level, new Vector3(10f, 0f, 0f), named: true);
            int c = Room(nodes, "South", level, new Vector3(20f, 0f, 0f), named: true);
            for (int i = bare; i < nodes.Count; i++)
                nodes[i].colliders = 0;
            int outside = Folder(nodes, "Outside", level);
            nodes[outside].colliders = 0;
            int ground = Model(nodes, "Ground", outside, new Vector3(10f, 0f, 0f), new Vector3(60f, .2f, 60f));
            nodes[ground].colliders = 1;
            nodes[ground].hasColliderBounds = true;
            nodes[ground].colliderBounds = nodes[ground].bounds;
            Model(nodes, "Fence", outside, new Vector3(10f, 1.5f, 30f), new Vector3(60f, 3f, .2f));
            Model(nodes, "Fence", outside, new Vector3(10f, 1.5f, -30f), new Vector3(60f, 3f, .2f));
            Model(nodes, "Fence", outside, new Vector3(40f, 1.5f, 0f), new Vector3(.2f, 3f, 60f));

            var report = ProbeSceneStructure.Analyse(nodes, Settings());

            CollectionAssert.AreEqual(new[] { a, b, c }, report.Rooms.Select(room => room.node));
            Assert.AreEqual(3, report.Named);
            CollectionAssert.AreEqual(new[] { outside }, report.OpenGround);
        }

        // The ground round the rooms, filed beside them and fenced: far wider than a room and holding them, it is open ground.
        [TestCase(false)]
        [TestCase(true)]
        public void AFolderFarWiderThanTheRoomsItHoldsIsOpenGround(bool named)
        {
            var nodes = new List<ProbeStructureNode>();
            int level = Folder(nodes, "Level");
            int a = Room(nodes, "North", level, new Vector3(0f, 0f, 0f), named: named);
            int b = Room(nodes, "Middle", level, new Vector3(10f, 0f, 0f), named: named);
            int c = Room(nodes, "South", level, new Vector3(20f, 0f, 0f), named: named);
            int outside = Folder(nodes, "Outside", level);
            Model(nodes, "Ground", outside, new Vector3(10f, 0f, 0f), new Vector3(60f, .2f, 60f));
            Model(nodes, "Fence", outside, new Vector3(10f, 1.5f, 30f), new Vector3(60f, 3f, .2f));
            Model(nodes, "Fence", outside, new Vector3(10f, 1.5f, -30f), new Vector3(60f, 3f, .2f));
            Model(nodes, "Fence", outside, new Vector3(40f, 1.5f, 0f), new Vector3(.2f, 3f, 60f));

            var report = ProbeSceneStructure.Analyse(nodes, Settings());

            CollectionAssert.AreEqual(new[] { a, b, c }, report.Rooms.Select(room => room.node));
            CollectionAssert.AreEqual(new[] { outside }, report.OpenGround);
            CollectionAssert.AreEqual(new[] { level }, report.Groups);
        }

        [Test]
        public void AGroupWithNamedDescendantsCannotBecomeOpenGround()
        {
            var nodes = new List<ProbeStructureNode>();
            int level = Folder(nodes, "Level");
            int building = Folder(nodes, "Building", level);
            int hall = Room(nodes, "Hall", building, new Vector3(10f, 0f, 0f), 60f, 60f);
            int inner = Room(nodes, "Area_Inside", building, new Vector3(10f, 4f, 0f), named: true);
            int a = Room(nodes, "Area_UpA", level, new Vector3(0f, 8f, 0f), named: true);
            int b = Room(nodes, "Area_UpB", level, new Vector3(20f, 8f, 0f), named: true);
            var report = ProbeSceneStructure.Analyse(nodes, Settings());
            CollectionAssert.AreEquivalent(new[] { hall, inner, a, b }, report.Rooms.Select(room => room.node));
            CollectionAssert.DoesNotContain(report.OpenGround, building);
            CollectionAssert.Contains(report.Groups, building);
        }

        [Test]
        public void AnExplicitlyNamedLargeRoomKeepsPriorityOverTheOpenGroundHeuristic()
        {
            var nodes = new List<ProbeStructureNode>();
            int level = Folder(nodes, "Level");
            int a = Room(nodes, "Area_North", level, Vector3.zero, named: true);
            int b = Room(nodes, "Area_South", level, new Vector3(10f, 0f, 0f), named: true);
            int large = Room(nodes, "Area_Hangar", level, Vector3.zero, 60f, 60f, named: true);

            var report = ProbeSceneStructure.Analyse(nodes, Settings());

            CollectionAssert.AreEqual(new[] { a, b, large }, report.Rooms.Select(room => room.node));
            Assert.AreEqual(3, report.Named);
            Assert.IsEmpty(report.OpenGround, "An explicit room remains a room even when its footprint surrounds its neighbours");
        }

        // What the rules call open ground is never read for rooms, whatever it holds.
        [Test]
        public void OpenGroundByTheRulesIsNotReadForRooms()
        {
            var nodes = new List<ProbeStructureNode>();
            int level = Folder(nodes, "Level");
            int room = Room(nodes, "Area_0", level, Vector3.zero, named: true);
            int yard = Folder(nodes, "OutdoorArea", level, openGround: true);
            Shell(nodes, yard, new Vector3(30f, 0f, 0f));

            var report = ProbeSceneStructure.Analyse(nodes, Settings());

            CollectionAssert.AreEqual(new[] { room }, report.Rooms.Select(found => found.node));
            CollectionAssert.AreEqual(new[] { yard }, report.OpenGround);
        }

        // What the rooms keep their contents under is read from the names their folders repeat and from what those hold: walls
        // and floors, props baked into the lightmaps, things that are not baked. A copy's number does not make a new name.
        [Test]
        public void TheContainersUnderTheRoomsAreNamedByWhatTheyHold()
        {
            var nodes = new List<ProbeStructureNode>();
            int level = Folder(nodes, "Level");
            for (int i = 0; i < 2; i++)
            {
                var at = new Vector3(i * 10f, 0f, 0f);
                int room = Room(nodes, "Area_" + i, level, at, named: true);
                int props = Folder(nodes, i == 0 ? "Props" : "Props (1)", room);
                Model(nodes, "Chair", props, at + new Vector3(.5f, .5f, .5f), new Vector3(.5f, 1f, .5f));
                Model(nodes, "Table", props, at + new Vector3(-.5f, .4f, 0f), new Vector3(1.2f, .8f, .7f));
                int doors = Folder(nodes, "Doors", room);
                Model(nodes, "Door", doors, at + new Vector3(1f, 1f, 1.9f), new Vector3(.9f, 1.5f, .1f), baked: false);
            }

            var report = ProbeSceneStructure.Analyse(nodes, Settings());

            CollectionAssert.AreEqual(new[] { "Doors", "Props", "StaticModules" }, report.Containers.Select(container => container.name));
            Assert.AreEqual(ProbeStructureContent.Moving, report.Containers[0].content);
            Assert.AreEqual(ProbeStructureContent.Props, report.Containers[1].content);
            Assert.AreEqual(ProbeStructureContent.Shell, report.Containers[2].content);
            Assert.IsTrue(report.Containers.All(container => container.rooms == 2));
        }

        // The project's rules read a room's shell from under containers they name. A room whose walls lie under another name is
        // calculated by its own large baked pieces (ProbeGeometrySnapshot.OwnShells): noted, with the name its walls are under.
        [Test]
        public void WallsUnderAContainerTheRulesDoNotNameAreReported()
        {
            var nodes = new List<ProbeStructureNode>();
            int room = Room(nodes, "Area_0", -1, Vector3.zero, named: true, container: "Walls");

            var problem = ProbeSceneStructure.Analyse(nodes, Settings()).Problems.Single();
            Assert.AreEqual(ProbeStructureProblemKind.ShellContainer, problem.kind);
            Assert.AreEqual(ProbeStructureSeverity.Note, problem.severity);
            CollectionAssert.AreEqual(new[] { room }, problem.nodes);
            StringAssert.Contains("Area_0. Pieces as large as a wall or a floor are under: Walls.", problem.text);

            var named = Settings();
            named.ShellContainers.Add("Walls");
            Assert.IsEmpty(ProbeSceneStructure.Analyse(nodes, named).Problems, "Named, or read from the structure: no problem");
        }

        // SashaRX's Level_Plan (2026-12-22): "under no container the rules name (StaticModules, ...). Their walls and floors are
        // under: StaticModules": the names were the other rooms' containers, not those of the rooms the line is about.
        [Test]
        public void TheShellLineNamesWhereItsOwnRoomsKeepTheirWallsNotTheOthers()
        {
            var nodes = new List<ProbeStructureNode>();
            for (int i = 0; i < 3; i++)
                Room(nodes, "Area_" + i, -1, Vector3.right * (10f * i), named: true);
            int odd = Room(nodes, "Area_3", -1, Vector3.right * 30f, named: true, container: "StaticProps");

            var problem = ProbeSceneStructure.Analyse(nodes, Settings()).Problems.Single();

            Assert.AreEqual(ProbeStructureProblemKind.ShellContainer, problem.kind);
            CollectionAssert.AreEqual(new[] { odd }, problem.nodes);
            StringAssert.Contains("StaticProps", problem.text);
            StringAssert.DoesNotContain("StaticModules", problem.text);
        }

        // Nothing baked, or nothing as long as a wall: the calculation finds the room no shell, so it is warned of.
        [TestCase(false, 4f)]
        [TestCase(true, 2f)]
        public void ARoomWhosePiecesTheCalculationCannotReadAsAShellIsWarnedOf(bool baked, float width)
        {
            var nodes = new List<ProbeStructureNode>();
            int room = Folder(nodes, "Area_0", room: true);
            int props = Folder(nodes, "Props", room);
            Model(nodes, "Panel", props, Vector3.zero, new Vector3(width, 2f, .2f), baked);
            Assert.IsEmpty(ProbeSceneStructure.Analyse(nodes, Settings()).Problems, "One shelf as tall as a wall is no shell");
            Model(nodes, "Panel", props, Vector3.right, new Vector3(width, 2f, .2f), baked);
            Model(nodes, "Panel", props, Vector3.left, new Vector3(width, 2f, .2f), baked);

            var problem = ProbeSceneStructure.Analyse(nodes, Settings()).Problems.Single();

            Assert.AreEqual(ProbeStructureProblemKind.ShellContainer, problem.kind);
            Assert.AreEqual(ProbeStructureSeverity.Warning, problem.severity);
        }

        // Glass is no shell of its own (ProbeGeometrySnapshot.OwnShells): a room of glass panels finds none, however large they are.
        [Test]
        public void ARoomOfGlassPanelsUnderNoShellContainerIsWarnedOf()
        {
            var nodes = new List<ProbeStructureNode>();
            int props = Folder(nodes, "Props", Folder(nodes, "Area_0", room: true));
            int panel = 0;
            for (int i = 0; i < 3; i++)
            {
                panel = Folder(nodes, "Panel", props);
                nodes[panel].model = true;
                ProbeSceneStructure.AddRenderer(nodes[panel], new Bounds(Vector3.right * i, new Vector3(4f, 2f, .2f)), true, Settings(), opaque: false);
            }
            Assert.AreEqual(0, nodes[panel].ownShells);
            Assert.AreEqual(1, nodes[panel].walls, "Still a wall by its shape");

            var problem = ProbeSceneStructure.Analyse(nodes, Settings()).Problems.Single();

            Assert.AreEqual(ProbeStructureProblemKind.ShellContainer, problem.kind);
            Assert.AreEqual(ProbeStructureSeverity.Warning, problem.severity);
        }

        [Test]
        public void TheReaderCountsAGlassPieceAsNoShellOfItsOwn()
        {
            var level = Track(new GameObject("Level_GlassTest"));
            var glass = Track(new Material(Shader.Find("Hidden/InternalErrorShader")) { name = "Window_Glass", renderQueue = 2000 });
            var plaster = Track(new Material(Shader.Find("Hidden/InternalErrorShader")) { name = "Plaster", renderQueue = 2000 });
            var pane = Piece(level.transform, new Vector3(7900f, 0f, 7000f), new Vector3(4f, 3f, .2f));
            var wall = Piece(level.transform, new Vector3(7910f, 0f, 7000f), new Vector3(4f, 3f, .2f));
            pane.GetComponent<MeshRenderer>().sharedMaterial = glass;
            wall.GetComponent<MeshRenderer>().sharedMaterial = plaster;
            foreach (var piece in new[] { pane, wall })
                UnityEditor.GameObjectUtility.SetStaticEditorFlags(piece, UnityEditor.StaticEditorFlags.ContributeGI);

            var read = ProbeSceneStructureReader.Read(level.scene, new ProbeSceneRules { glassWords = new List<string> { "glass" } });

            Assert.AreEqual(0, read.Nodes[read.Objects.IndexOf(pane.transform)].ownShells);
            Assert.AreEqual(1, read.Nodes[read.Objects.IndexOf(wall.transform)].ownShells);
        }

        // Level_Plan's FairStall (2026-12-22): 27.8 m long, calculated in a box 3.8 m long, round the one layer of it that
        // held more walls than props.
        [Test]
        public void ASmallLayerIsNotTheShellOfARoomWhoseWallsAreFiledWithItsProps()
        {
            var nodes = new List<ProbeStructureNode>();
            int stall = Folder(nodes, "FairStall", room: true);
            int props = Shell(nodes, stall, Vector3.zero, 28f, 8f, "Props");
            for (int i = 0; i < 6; i++)
                Model(nodes, "Crate", props, new Vector3(i, .3f, 0f), Vector3.one * .5f);
            int counter = Folder(nodes, "Counter", stall);
            Model(nodes, "Counter", counter, new Vector3(5f, 1f, 0f), new Vector3(3f, 2f, .4f));

            var report = ProbeSceneStructure.Analyse(nodes, Settings());

            Assert.IsEmpty(report.ShellNodes);
            Assert.AreEqual(28.2f, report.Rooms.Single().bounds.size.x, 1e-3f);
        }

        // Level_Plan's FairStall found by its contents (2026-12-22): four stalls' walls, floors and roofs among their crates in one
        // StaticProps, 43 pieces of 89, so no layer is the shell. Its pieces are, the crates not: before, the calculation read
        // every wall as furniture and found no room to stand in.
        [Test]
        public void AFoundRoomWhoseWallsAreFiledWithItsPropsHasThosePiecesAsItsShell()
        {
            var nodes = new List<ProbeStructureNode>();
            int stall = Folder(nodes, "FairStall");
            int props = Shell(nodes, stall, Vector3.zero, 28f, 8f, "StaticProps");
            var crates = new List<int>();
            // Seven crates: with the leaf below, the pieces shaped as walls and floors stay under half of the container.
            for (int i = 0; i < 7; i++)
                crates.Add(Model(nodes, "Crate", props, new Vector3(i, .3f, 0f), Vector3.one * .5f));
            // A door's leaf, as large as a wall and not baked into the lighting: it moves, so it is no piece of the shell.
            int leaf = Model(nodes, "Door", props, new Vector3(0f, 1.5f, 3.9f), new Vector3(3f, 3f, .1f), baked: false);

            var report = ProbeSceneStructure.Analyse(nodes, Settings());

            Assert.AreEqual(ProbeStructureReason.Contents, report.Rooms.Single().reason);
            CollectionAssert.AreEqual(Enumerable.Range(props + 1, 5), report.ShellPieces, "The floor and the four walls");
            CollectionAssert.DoesNotContain(report.ShellPieces, leaf, "A leaf that is not baked is no wall");
            CollectionAssert.IsEmpty(report.ShellPieces.Intersect(crates));
            CollectionAssert.IsEmpty(report.ShellNodes, "No container bounds it: its box is the one round all it holds");
            Assert.AreEqual(28.2f, report.Rooms.Single().bounds.size.x, 1e-3f);
            Assert.IsFalse(report.Problems.Any(problem => problem.kind == ProbeStructureProblemKind.ShellContainer
                && problem.severity == ProbeStructureSeverity.Warning), "Its walls are read: noted, not warned of");
        }

        // The same pieces before and after the structure is taken. A take marks the containers read as a shell (ProbeAreas:
        // ShellObjects) and no piece: here the Walls of a workshop beside the stall, whose mark does not reach the stall.
        [Test]
        public void AFoundRoomKeepsItsShellPiecesWhenTheStructureIsTaken()
        {
            var nodes = new List<ProbeStructureNode>();
            int level = Folder(nodes, "Level");
            int stall = Folder(nodes, "FairStall", level);
            int props = Shell(nodes, stall, Vector3.zero, 28f, 8f, "StaticProps");
            for (int i = 0; i < 7; i++)
                Model(nodes, "Crate", props, new Vector3(i, .3f, 0f), Vector3.one * .5f);
            int workshop = Room(nodes, "Workshop", level, Vector3.right * 40f, container: "Walls");

            var report = ProbeSceneStructure.Analyse(nodes, Settings());
            CollectionAssert.AreEqual(new[] { stall, workshop }, report.Rooms.Select(room => room.node));
            CollectionAssert.AreEqual(Enumerable.Range(props + 1, 5), report.ShellPieces, "The stall's floor and four walls");
            CollectionAssert.AreEqual(new[] { workshop + 1 }, report.ShellNodes, "The workshop's Walls: what a take marks");

            foreach (int node in report.ShellNodes)
                nodes[node].shellContainer = true;
            var taken = ProbeSceneStructure.Analyse(nodes, Settings());
            CollectionAssert.AreEqual(new[] { stall, workshop }, taken.Rooms.Select(room => room.node));
            CollectionAssert.AreEqual(report.ShellPieces, taken.ShellPieces);
        }

        // A piece read as the shell among a room's props is its architecture, never what bounds it: a counter as large as a
        // wall beside a shell cast with its decor in one model leaves the room its whole box.
        [Test]
        public void AShellPieceIsArchitectureButBoundsNoRoom()
        {
            var stall = Track(new GameObject("Stall_ShellPieceTest"));
            stall.transform.position = new Vector3(7200f, 0f, 7000f);
            var props = new GameObject("StaticProps");
            props.transform.SetParent(stall.transform, false);
            var body = GameObject.CreatePrimitive(PrimitiveType.Cube);
            body.transform.SetParent(props.transform, false);
            body.transform.localScale = new Vector3(4f, 3f, 4f);
            var counter = GameObject.CreatePrimitive(PrimitiveType.Cube);
            counter.transform.SetParent(props.transform, false);
            counter.transform.localPosition = new Vector3(1f, 1f, 1f);
            counter.transform.localScale = new Vector3(1.5f, 1f, .4f);
            var scope = new ProbeAreaScope();
            scope.Rooms.Add(stall.transform);
            scope.ShellPieces.Add(counter.transform);
            var rules = new ProbeSceneRules().WithAreas(scope);

            Assert.IsTrue(rules.IsArchitecture(counter.transform));
            Assert.IsFalse(rules.BoundsRoom(counter.transform));
            Assert.IsFalse(rules.IsArchitecture(body.transform));
            CollectionAssert.Contains(scope.Copy().ShellPieces, counter.transform);
            var box = ProbeSceneCapture.ZoneBoxes(stall.scene, rules, withinVolume: false).Single(zone => zone.zone == stall.transform).bounds;
            Assert.AreEqual(4f, box.size.x, 1e-3f, "The room's box is round all it holds, not round the counter");
        }

        // Level_Plan's SM_Univer_Facade_G: one mesh is the building, a dozen parts of its windows are as large as walls.
        [Test]
        public void AShellCastAsOneMeshIsTheShellBesideManyWindowParts()
        {
            var nodes = new List<ProbeStructureNode>();
            int room = Folder(nodes, "Facade", room: true);
            int walls = Folder(nodes, "Facade_LOD0", room);
            Model(nodes, "Facade", walls, Vector3.zero, new Vector3(20f, 8f, 15f));
            int windows = Folder(nodes, "Windows", room);
            for (int i = 0; i < 3; i++)
            {
                Model(nodes, "Window", windows, new Vector3(3f * i, 2f, 7f), new Vector3(1.2f, 2f, .2f));
                Model(nodes, "Handle", windows, new Vector3(3f * i, 2f, 7f), Vector3.one * .1f);
                Model(nodes, "Sill", windows, new Vector3(3f * i, 1f, 7f), Vector3.one * .2f);
            }

            CollectionAssert.AreEqual(new[] { walls }, ProbeSceneStructure.Analyse(nodes, Settings()).ShellNodes);
        }

        // The walls of a room inside another are the inner room's: they make the outer one neither read nor filed.
        [TestCase("Walls")]
        [TestCase("StaticModules")]
        public void ANestedRoomsWallsAreNotTheOuterRooms(string container)
        {
            var nodes = new List<ProbeStructureNode>();
            int outer = Folder(nodes, "Area_0", room: true);
            int props = Folder(nodes, "Props", outer);
            for (int i = 0; i < 3; i++)
                Model(nodes, "Panel", props, Vector3.right * i, new Vector3(4f, 2f, .2f), baked: false);
            Room(nodes, "Area_0_Closet", outer, Vector3.zero, named: true, container: container);

            var problem = ProbeSceneStructure.Analyse(nodes, Settings()).Problems.Single(issue => issue.kind == ProbeStructureProblemKind.ShellContainer
                && issue.severity == ProbeStructureSeverity.Warning);

            CollectionAssert.AreEqual(new[] { outer }, problem.nodes);
            StringAssert.Contains("are under: Props.", problem.text);
        }

        // A named room is calculated by the box of its shell (ProbeSceneCapture.ZoneBoxes): a prop filed under it and standing
        // far away stretches neither its box nor what is said of it.
        [Test]
        public void APropFarFromItsRoomStretchesNoBoxAndMakesNoOverlap()
        {
            var nodes = new List<ProbeStructureNode>();
            int level = Folder(nodes, "Level");
            int hall = 0;
            for (int i = 0; i < 5; i++)
            {
                int room = Room(nodes, "Area_" + i, level, Vector3.right * (10f * i), named: true);
                if (i == 0)
                    hall = room;
            }
            int props = Folder(nodes, "StaticProps", hall);
            Model(nodes, "Lamp", props, new Vector3(45f, 4f, 30f), Vector3.one * .3f);

            var report = ProbeSceneStructure.Analyse(nodes, Settings());

            Assert.AreEqual(4.2f, report.Rooms.Single(room => room.node == hall).bounds.size.x, 1e-3f);
            Assert.IsEmpty(report.Problems, "Before, the hall's box held the others: an overlap and a huge room");

            // With no shell container the calculation takes the box round everything, and so does the report.
            report = ProbeSceneStructure.Analyse(nodes, new ProbeStructureSettings());
            Assert.Greater(report.Rooms.Single(room => room.node == hall).bounds.size.x, 40f);
        }

        // The same found rooms before and after the structure is taken: a named room's shell, filed under a name the rules do not
        // know, bounds it in both, so a found room beside it that only its far prop reaches over is kept.
        [Test]
        public void AFoundRoomUnderANamedRoomsFarPropIsKept()
        {
            var nodes = new List<ProbeStructureNode>();
            int level = Folder(nodes, "Level");
            int named = Room(nodes, "Area_0", level, Vector3.zero, named: true, container: "Walls");
            int props = Folder(nodes, "StaticProps", named);
            for (int i = 0; i < 3; i++)
                Model(nodes, "Lamp", props, new Vector3(20f, 4f * i, 4f * (i - 1)), Vector3.one * .3f);
            int found = Room(nodes, "Workshop", level, Vector3.right * 14f);

            var report = ProbeSceneStructure.Analyse(nodes, Settings());
            CollectionAssert.AreEqual(new[] { named, found }, report.Rooms.Select(room => room.node));
            foreach (int node in report.ShellNodes)
                nodes[node].shellContainer = true;
            CollectionAssert.AreEqual(new[] { named, found }, ProbeSceneStructure.Analyse(nodes, Settings()).Rooms.Select(room => room.node));
        }

        [Test]
        public void NamedShellRulesMatchExactNamesAndStructureCanRepairThem()
        {
            var nodes = new List<ProbeStructureNode>();
            int room = Room(nodes, "Area_0", -1, Vector3.zero, named: true, container: "StaticModules (1)");
            var report = ProbeSceneStructure.Analyse(nodes, Settings());
            Assert.IsTrue(report.Problems.Any(problem => problem.kind == ProbeStructureProblemKind.ShellContainer));
            Assert.AreEqual(0, report.Found);
            Assert.IsTrue(LightProbesTool.CanTakeStructureRooms(report, taken: false));
            Assert.IsFalse(LightProbesTool.CanTakeStructureRooms(report, taken: true));
            nodes[room + 1].name = "StaticModules";
            report = ProbeSceneStructure.Analyse(nodes, Settings());
            Assert.IsFalse(report.Problems.Any(problem => problem.kind == ProbeStructureProblemKind.ShellContainer));
            Assert.IsFalse(LightProbesTool.CanTakeStructureRooms(report, taken: false));
        }

        [Test]
        public void DirectShellMeshCanBeArchitectureWithoutTakingFurniture()
        {
            var nodes = new List<ProbeStructureNode>();
            int room = Folder(nodes, "Area_0", room: true);
            int mesh = Model(nodes, "CombinedShell", room, Vector3.zero, new Vector3(4f, 3f, 4f));
            int chair = Model(nodes, "Chair", room, Vector3.zero, Vector3.one * .5f);
            var report = ProbeSceneStructure.Analyse(nodes, Settings());
            CollectionAssert.Contains(report.ShellNodes, mesh);
            CollectionAssert.DoesNotContain(report.ShellNodes, chair);
            Assert.IsTrue(LightProbesTool.CanTakeStructureRooms(report, false));
        }

        [Test]
        public void EnabledEmptyVolumeReportsAllBoundedRoomsOutside()
        {
            var nodes = new List<ProbeStructureNode>();
            int room = Room(nodes, "Area_0", -1, Vector3.zero, named: true);
            var scope = new ProbeAreaScope { VolumeEnabled = true };
            var settings = ProbeSceneStructureReader.SettingsFor(new ProbeSceneRules().WithAreas(scope));
            Assert.IsTrue(settings.VolumeEnabled);
            var report = ProbeSceneStructure.Analyse(nodes, settings);
            var problem = report.Problems.Single(issue => issue.kind == ProbeStructureProblemKind.Volume);
            CollectionAssert.AreEqual(new[] { room }, problem.nodes);
            Assert.IsFalse(ProbeSceneStructure.Analyse(nodes, Settings()).Problems.Any(issue => issue.kind == ProbeStructureProblemKind.Volume));
        }

        [Test]
        public void InferredShellsUseActualLayersRatherThanRepeatedNames()
        {
            var nodes = new List<ProbeStructureNode>();
            int first = Room(nodes, "Area_1", -1, Vector3.zero, named: true, container: "Shared");
            int second = Folder(nodes, "Area_2", room: true);
            int props = Folder(nodes, "Shared", second);
            Model(nodes, "Chair", props, Vector3.right * 10f, Vector3.one * .5f);
            // The floor is mixed with furniture in a different container; neither layer is inferred as a shell.
            int mixed = Folder(nodes, "Mixed", second);
            for (int i = 0; i < 3; i++)
                Model(nodes, "Floor", mixed, new Vector3(10f, 3f * i, 0f), new Vector3(4f, .2f, 4f));
            for (int i = 0; i < 4; i++)
                Model(nodes, "Chair" + i, mixed, Vector3.right * 10f, Vector3.one * .5f);
            var report = ProbeSceneStructure.Analyse(nodes, Settings());
            CollectionAssert.Contains(report.ShellNodes, first + 1);
            CollectionAssert.DoesNotContain(report.ShellNodes, props);

            foreach (int index in report.ShellNodes)
                nodes[index].shellContainer = true;
            var updated = ProbeSceneStructure.Analyse(nodes, Settings());
            var warning = updated.Problems.Single(problem => problem.kind == ProbeStructureProblemKind.ShellContainer);
            CollectionAssert.AreEqual(new[] { second }, warning.nodes);
        }

        [Test]
        public void OverlapReportStopsAfterTwoHundredPairsEvenInOneRow()
        {
            var nodes = new List<ProbeStructureNode>();
            for (int i = 0; i < 205; i++)
                Room(nodes, "Area_" + i, -1, Vector3.zero, named: true);
            var report = ProbeSceneStructure.Analyse(nodes, Settings());
            var overlap = report.Problems.Single(problem => problem.kind == ProbeStructureProblemKind.Overlap);
            Assert.AreEqual(201, overlap.nodes.Count);
            StringAssert.Contains("at least 194 more", overlap.text);
        }

        [Test]
        public void RoomsThatOverlapOrLieInOneAnotherAreReported()
        {
            var nodes = new List<ProbeStructureNode>();
            int level = Folder(nodes, "Level");
            int first = Room(nodes, "Area_0", level, new Vector3(0f, 0f, 0f), named: true);
            int second = Room(nodes, "Area_1", level, new Vector3(1f, 0f, 0f), named: true);
            int outer = Room(nodes, "Area_2", level, new Vector3(30f, 0f, 0f), named: true);
            int inner = Room(nodes, "Area_2_Closet", outer, new Vector3(30f, 0f, 0f), 2f, 2f, named: true);

            var problems = ProbeSceneStructure.Analyse(nodes, Settings()).Problems;

            var nested = problems.Single(problem => problem.kind == ProbeStructureProblemKind.NestedRoom);
            CollectionAssert.AreEqual(new[] { inner }, nested.nodes);
            var overlap = problems.Single(problem => problem.kind == ProbeStructureProblemKind.Overlap);
            CollectionAssert.AreEquivalent(new[] { first, second }, overlap.nodes);
            Assert.AreEqual(2, problems.Count);
        }

        [Test]
        public void ARoomWhoseBoxLiesInAnothersIsNotedNotWarnedOf()
        {
            var nodes = new List<ProbeStructureNode>();
            int level = Folder(nodes, "Level");
            int hall = Room(nodes, "Area_4_3", level, new Vector3(0f, 0f, 0f), 8f, 8f, named: true);
            int closet = Room(nodes, "Area_4_8", level, new Vector3(1f, 0f, 1f), 2f, 2f, named: true);

            var problems = ProbeSceneStructure.Analyse(nodes, Settings()).Problems;

            Assert.IsFalse(problems.Any(problem => problem.kind == ProbeStructureProblemKind.Overlap), "A room inside another's box overlaps nothing it should not");
            var inside = problems.Single(problem => problem.kind == ProbeStructureProblemKind.InsideBox);
            Assert.AreEqual(ProbeStructureSeverity.Note, inside.severity);
            CollectionAssert.AreEquivalent(new[] { hall, closet }, inside.nodes);
            StringAssert.Contains("Area_4_8 in Area_4_3", inside.text);
            StringAssert.Contains("box lies inside another room's box", inside.text);
        }

        [Test]
        public void EmptyHugeAndStrayThingsAreNoted()
        {
            var nodes = new List<ProbeStructureNode>();
            int level = Folder(nodes, "Level");
            Room(nodes, "Area_0", level, new Vector3(0f, 0f, 0f), named: true);
            Room(nodes, "Area_1", level, new Vector3(10f, 0f, 0f), named: true);
            Room(nodes, "Area_2", level, new Vector3(20f, 0f, 0f), named: true);
            int big = Room(nodes, "Area_3", level, new Vector3(0f, 0f, 60f), 40f, 40f, named: true);
            int hollow = Folder(nodes, "Area_4", level, room: true);
            int crate = Model(nodes, "Crate", level, new Vector3(0f, .5f, 0f), new Vector3(.5f, .5f, .5f));

            var problems = ProbeSceneStructure.Analyse(nodes, Settings()).Problems;

            CollectionAssert.AreEquivalent(new[] { ProbeStructureProblemKind.EmptyRoom, ProbeStructureProblemKind.Huge, ProbeStructureProblemKind.Strays },
                problems.Select(problem => problem.kind));
            Assert.IsTrue(problems.All(problem => problem.severity == ProbeStructureSeverity.Note));
            CollectionAssert.AreEqual(new[] { hollow }, problems.Single(problem => problem.kind == ProbeStructureProblemKind.EmptyRoom).nodes);
            CollectionAssert.AreEqual(new[] { big }, problems.Single(problem => problem.kind == ProbeStructureProblemKind.Huge).nodes);
            CollectionAssert.AreEqual(new[] { crate }, problems.Single(problem => problem.kind == ProbeStructureProblemKind.Strays).nodes);
        }

        [Test]
        public void RoomsOutsideTheCalculationsVolumeAreNoted()
        {
            var nodes = new List<ProbeStructureNode>();
            int level = Folder(nodes, "Level");
            Room(nodes, "Area_0", level, new Vector3(0f, 0f, 0f), named: true);
            int far = Room(nodes, "Area_1", level, new Vector3(30f, 0f, 0f), named: true);
            var settings = Settings();
            settings.Volume.Add(new Bounds(new Vector3(0f, 1.5f, 0f), new Vector3(10f, 10f, 10f)));

            var problem = ProbeSceneStructure.Analyse(nodes, settings).Problems.Single();
            Assert.AreEqual(ProbeStructureProblemKind.Volume, problem.kind);
            CollectionAssert.AreEqual(new[] { far }, problem.nodes);
        }

        // The tab's line on the reading, and its notes: who names the rooms, what holds them, what they keep their contents under.
        [Test]
        public void TheTabSaysWhatTheStructureHoldsInAFewLines()
        {
            var nodes = new List<ProbeStructureNode>();
            int level = Folder(nodes, "Level");
            Room(nodes, "Area_0", level, new Vector3(0f, 0f, 0f), named: true);
            Room(nodes, "Area_1", level, new Vector3(10f, 0f, 0f), named: true);
            Room(nodes, "Annex", level, new Vector3(20f, 0f, 0f));
            var report = ProbeSceneStructure.Analyse(nodes, Settings());

            Assert.AreEqual("3 rooms: 2 named by Scene Rules and the areas, 1 read from the hierarchy (not calculated: Rooms from the hierarchy is off in step 2). "
                + "1 object holds rooms (a level, a building, a floor).", LightProbesTool.StructureSummary(report, taken: false));
            Assert.AreEqual("3 rooms: 2 named by Scene Rules and the areas, 1 read from the hierarchy (calculated as rooms from the next calculation). "
                + "1 object holds rooms (a level, a building, a floor).", LightProbesTool.StructureSummary(report, taken: false, takenAtCalculation: true));
            Assert.IsTrue(report.Problems.Any(problem => problem.kind == ProbeStructureProblemKind.Unnamed), "Annex is read as a room the rules do not name");
            Assert.IsTrue(LightProbesTool.StructureProblemsShown(report, calculated: false).Any(problem => problem.kind == ProbeStructureProblemKind.Unnamed));
            Assert.IsFalse(LightProbesTool.StructureProblemsShown(report, calculated: true).Any(problem => problem.kind == ProbeStructureProblemKind.Unnamed),
                "Calculated as a room, Annex does not get the open space's probes only: the warning would say it does");
            Assert.AreEqual("3 rooms: 2 named by Scene Rules and the areas, 1 read from the hierarchy. "
                + "1 object holds rooms (a level, a building, a floor).", LightProbesTool.StructureSummary(report, taken: true));

            CollectionAssert.AreEqual(new[] { "Under the rooms: StaticModules (walls and floors, in 3 rooms)." }, LightProbesTool.StructureNotes(report, "Area_"));
            var notes = LightProbesTool.StructureNotes(report, "Zone_");
            Assert.AreEqual(2, notes.Count);
            StringAssert.Contains("\"Area_\"", notes[0]);
            StringAssert.Contains("\"Zone_\"", notes[0]);
        }

        // The scene itself: objects down to the first that holds a mesh, each with its meshes' boxes by shape, and the rooms
        // the rules name marked.
        [Test]
        public void TheSceneIsReadDownToItsModels()
        {
            var level = Track(new GameObject("Level_StructureTest"));
            var kitchen = SceneRoom("Kitchen_StructureTest", level.transform, new Vector3(7000f, 0f, 7000f));
            var named = SceneRoom("Area_StructureTest", level.transform, new Vector3(7010f, 0f, 7000f));
            var off = SceneRoom("Off_StructureTest", level.transform, new Vector3(7020f, 0f, 7000f));
            off.SetActive(false);

            var read = ProbeSceneStructureReader.Read(level.scene, new ProbeSceneRules());

            int kitchenNode = read.Objects.IndexOf(kitchen.transform);
            Assert.GreaterOrEqual(kitchenNode, 0);
            Assert.AreEqual(read.Objects.IndexOf(level.transform), read.Nodes[kitchenNode].parent);
            Assert.IsFalse(read.Nodes[kitchenNode].room);
            Assert.IsTrue(read.Nodes[read.Objects.IndexOf(named.transform)].room, "The zone prefix names it");
            Assert.AreEqual(-1, read.Objects.IndexOf(off.transform), "An object switched off is not read");
            var shell = kitchen.transform.Find("Shell");
            var pieces = read.Nodes.Where((node, index) => read.Objects[index].parent == shell).ToList();
            Assert.AreEqual(5, pieces.Count);
            Assert.IsTrue(pieces.All(piece => piece.model && piece.renderers == 1));
            Assert.AreEqual(4, pieces.Sum(piece => piece.walls));
            Assert.AreEqual(1, pieces.Sum(piece => piece.slabs));

            var report = ProbeSceneStructure.Analyse(read.Nodes);
            var rooms = report.Rooms.Select(room => read.Objects[room.node]).Where(room => room.IsChildOf(level.transform)).ToList();
            CollectionAssert.AreEquivalent(new[] { kitchen.transform, named.transform }, rooms);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void TheReaderKeepsTheBoundsOfOpenGroundBesideASingleBuilding(bool surroundsBuilding)
        {
            var level = Track(new GameObject("Level_OpenGroundTest"));
            var at = new Vector3(7200f, 0f, 7000f);
            var building = SceneRoom("Building", level.transform, at, roof: true);
            var ground = new GameObject("OutdoorArea");
            ground.transform.SetParent(level.transform, false);
            var floor = Piece(ground.transform, surroundsBuilding ? at : new Vector3(7250f, 0f, 7000f),
                surroundsBuilding ? new Vector3(100f, .2f, 100f) : new Vector3(20f, .2f, 20f));
            var rules = new ProbeSceneRules();
            rules.openGroundContainers.Add("OutdoorArea");
            var read = ProbeSceneStructureReader.Read(level.scene, rules);
            int groundIndex = read.Objects.IndexOf(ground.transform);
            Assert.GreaterOrEqual(groundIndex, 0);
            Assert.IsTrue(read.Nodes[groundIndex].hasBounds);
            Assert.AreEqual(floor.GetComponent<MeshRenderer>().bounds, read.Nodes[groundIndex].bounds);
            Assert.AreEqual(0, read.Nodes[groundIndex].renderers, "Ground bounds are not room shell counts");
            Assert.AreEqual(0f, read.Nodes[groundIndex].floor);
            Assert.AreEqual(-1, read.Objects.IndexOf(floor.transform), "Open ground remains a leaf of the analysis");
            Assert.AreEqual(1, read.Nodes[groundIndex].colliders, "Open ground's colliders are read with those under it (graphify, PR 879)");
            Assert.IsTrue(read.Nodes[groundIndex].hasColliderBounds);
            var report = ProbeSceneStructure.Analyse(read.Nodes);
            Assert.IsTrue(report.Rooms.Any(room => read.Objects[room.node] == building.transform));
            Assert.IsFalse(report.Rooms.Any(room => read.Objects[room.node] == level.transform));
            CollectionAssert.Contains(report.OpenGround, groundIndex);

            var set = new ProbeAreaSet();
            set.areas.Add(new ProbeArea { kind = ProbeAreaKind.Rooms, structure = true });
            var scope = set.Resolve(level.scene);
            Assert.IsTrue(scope.Rooms.Contains(building.transform));
            Assert.IsFalse(scope.Rooms.Contains(level.transform), "By structure must not take the entire level as the room");
            Assert.IsFalse(scope.Rooms.Contains(ground.transform));
        }

        [TestCase(false, false)]
        [TestCase(false, true)]
        [TestCase(true, false)]
        [TestCase(true, true)]
        public void TheReaderOmitsExcludedDescendantsInsideAModel(bool lodRoot, bool excludeParent)
        {
            var model = Track(lodRoot ? new GameObject() : GameObject.CreatePrimitive(PrimitiveType.Cube));
            model.name = "Model_ExclusionTest";
            model.transform.position = new Vector3(7300f, 0f, 7000f);
            if (lodRoot)
                model.AddComponent<LODGroup>();
            var kept = lodRoot ? Piece(model.transform, model.transform.position, Vector3.one) : model;
            var branch = new GameObject("Excluded");
            branch.transform.SetParent(model.transform, false);
            var excluded = Piece(branch.transform, new Vector3(7400f, 0f, 7000f), new Vector3(20f, .2f, 20f));
            var rules = new ProbeSceneRules();
            var unfiltered = ProbeSceneStructureReader.Read(model.scene, rules);
            var all = unfiltered.Nodes[unfiltered.Objects.IndexOf(model.transform)];
            Assert.AreEqual(2, all.renderers, "The descendant participates when it has not been excluded");
            Assert.AreEqual(1, all.slabs);
            Assert.AreEqual(400f, all.floor, .001f);

            var scope = new ProbeAreaScope();
            scope.Excluded.Add(excludeParent ? branch.transform : excluded.transform);
            var read = ProbeSceneStructureReader.Read(model.scene, rules.WithAreas(scope));
            var node = read.Nodes[read.Objects.IndexOf(model.transform)];
            Assert.AreEqual(1, node.renderers);
            Assert.AreEqual(0, node.slabs);
            Assert.AreEqual(0f, node.floor, "The excluded descendant must not enlarge its model's floor area");
            Assert.Less(node.bounds.size.x, 2f);
            Assert.AreEqual(kept.GetComponent<MeshRenderer>().bounds, node.bounds);
            Assert.AreEqual(-1, read.Objects.IndexOf(excluded.transform), "Descendants stay folded into their model");
        }

        // A model of more parts than a step reads (a street's container holds thousands) is read over several steps, and comes
        // out as the parts it has: each collider and renderer counted once.
        [Test]
        public void AModelOfManyPartsIsReadOverSeveralSteps()
        {
            var level = Track(new GameObject("Level_ManyPartsTest"));
            var model = new GameObject("Model_ManyPartsTest", typeof(MeshRenderer));
            model.transform.SetParent(level.transform, false);
            const int parts = 600;
            for (int i = 0; i < parts; i++)
            {
                var part = new GameObject("Part " + i, typeof(MeshRenderer), typeof(BoxCollider));
                part.transform.SetParent(model.transform, false);
                part.transform.localPosition = Vector3.right * i;
            }
            var after = new GameObject("After_ManyPartsTest");
            after.transform.SetParent(level.transform, false);

            var reading = new ProbeSceneStructureReading(level.scene, new ProbeSceneRules());
            int modelSteps = 0;
            using (var steps = reading.Steps())
            {
                while (steps.MoveNext())
                {
                    // The steps from the model's own to the next object's.
                    if (reading.Result.Objects.Contains(model.transform) && !reading.Result.Objects.Contains(after.transform))
                        modelSteps++;
                }
            }

            Assert.GreaterOrEqual(modelSteps, 1 + 2 * parts / 256, "256 colliders and renderers a step");
            var node = reading.Result.Nodes[reading.Result.Objects.IndexOf(model.transform)];
            Assert.IsTrue(node.model);
            Assert.AreEqual(parts, node.colliders);
            Assert.AreEqual(parts, node.colliderBoxes.Count);
            Assert.AreEqual(parts + 1, node.renderers);
            Assert.AreEqual(-1, reading.Result.Objects.IndexOf(model.transform.GetChild(0)), "A model's parts are counted into it");
            Assert.GreaterOrEqual(reading.Result.Objects.IndexOf(after.transform), 0, "The read goes on after the model");
            // In one call: the same node.
            var whole = ProbeSceneStructureReader.Read(level.scene, new ProbeSceneRules());
            var same = whole.Nodes[whole.Objects.IndexOf(model.transform)];
            Assert.AreEqual(node.colliders, same.colliders);
            Assert.AreEqual(node.renderers, same.renderers);
            Assert.AreEqual(node.colliderBounds, same.colliderBounds);

            // A step's time over, the part in hand is its last: with no time at all a step reads one part, and the node
            // is the same (parts slow to read for the first time, their meshes brought in from the disk, are not read by the
            // hundred in one step).
            var slow = new ProbeSceneStructureReading(level.scene, new ProbeSceneRules()) { LeafSeconds = 0 };
            int slowSteps = 0;
            using (var steps = slow.Steps())
            {
                while (steps.MoveNext())
                {
                    if (slow.Result.Objects.Contains(model.transform) && !slow.Result.Objects.Contains(after.transform))
                        slowSteps++;
                }
            }
            Assert.GreaterOrEqual(slowSteps, 2 * parts, "A part a step when the step's time is over at once");
            var slowly = slow.Result.Nodes[slow.Result.Objects.IndexOf(model.transform)];
            Assert.AreEqual(node.colliders, slowly.colliders);
            Assert.AreEqual(node.renderers, slowly.renderers);
            Assert.AreEqual(node.colliderBounds, slowly.colliderBounds);
            Assert.AreEqual(node.bounds, slowly.bounds);
        }

        // An object moved during a stepped read from a folder already read into one not read yet is read once.
        [Test]
        public void AnObjectMovedDuringTheReadIsReadOnce()
        {
            var level = Track(new GameObject("Level_MovedTest"));
            var first = new GameObject("First_MovedTest");
            first.transform.SetParent(level.transform, false);
            var second = new GameObject("Second_MovedTest");
            second.transform.SetParent(level.transform, false);
            var moved = new GameObject("Moved_MovedTest");
            moved.transform.SetParent(first.transform, false);

            var reading = new ProbeSceneStructureReading(level.scene, new ProbeSceneRules());
            using (var steps = reading.Steps())
            {
                bool shifted = false;
                while (steps.MoveNext())
                {
                    if (shifted || !reading.Result.Objects.Contains(moved.transform))
                        continue;
                    Assert.AreEqual(-1, reading.Result.Objects.IndexOf(second.transform), "Read in the order of the hierarchy");
                    moved.transform.SetParent(second.transform, false);
                    shifted = true;
                }
                Assert.IsTrue(shifted);
            }

            Assert.AreEqual(1, reading.Result.Objects.Count(read => read == moved.transform));
            Assert.GreaterOrEqual(reading.Result.Objects.IndexOf(second.transform), 0);
        }

        // A read is still as it was until an object read is renamed, moved under another parent or deleted, or an object is
        // added to the scene's roots or under an object whose children were read.
        [Test]
        public void AReadSaysWhenItsObjectsChanged()
        {
            var level = Track(new GameObject("Level_StillTest"));
            var first = new GameObject("First_StillTest");
            first.transform.SetParent(level.transform, false);
            var second = new GameObject("Second_StillTest");
            second.transform.SetParent(level.transform, false);

            var kid = new GameObject("Kid_StillTest");
            kid.transform.SetParent(first.transform, false);

            var read = ProbeSceneStructureReader.Read(level.scene, new ProbeSceneRules());
            Assert.IsTrue(read.StillAsRead());
            Object.DestroyImmediate(kid);
            var replacement = new GameObject("Kid_StillTest");
            replacement.transform.SetParent(first.transform, false);
            Assert.IsFalse(read.StillAsRead(), "A child replaced by another, the count and name the same");
            Object.DestroyImmediate(replacement);
            Assert.IsFalse(read.StillAsRead(), "A child taken away");
            read = ProbeSceneStructureReader.Read(level.scene, new ProbeSceneRules());
            Assert.IsTrue(read.StillAsRead());
            first.name = "Renamed_StillTest";
            Assert.IsFalse(read.StillAsRead(), "Renamed");
            first.name = "First_StillTest";
            Assert.IsTrue(read.StillAsRead());
            first.transform.SetParent(second.transform, false);
            Assert.IsFalse(read.StillAsRead(), "Moved");
            first.transform.SetParent(level.transform, false);
            Assert.IsFalse(read.StillAsRead(), "Back under its parent, but after its sibling: the children's order changed");
            first.transform.SetSiblingIndex(0);
            Assert.IsTrue(read.StillAsRead());
            first.transform.position += Vector3.right;
            Assert.IsFalse(read.StillAsRead(), "Moved in place");
            first.transform.position -= Vector3.right;
            Assert.IsTrue(read.StillAsRead());
            var added = new GameObject("Added_StillTest");
            added.transform.SetParent(first.transform, false);
            Assert.IsFalse(read.StillAsRead(), "Added under an object whose children were read");
            Object.DestroyImmediate(added);
            Assert.IsTrue(read.StillAsRead());
            var root = new GameObject("Root_StillTest");
            Assert.IsFalse(read.StillAsRead(), "A root added");
            Object.DestroyImmediate(root);
            Assert.IsTrue(read.StillAsRead());
            first.SetActive(false);
            Assert.IsFalse(read.StillAsRead(), "Switched off");
            first.SetActive(true);
            Assert.IsTrue(read.StillAsRead());
            var other = new GameObject("Other_StillTest");
            other.transform.SetParent(second.transform, false);
            Assert.IsFalse(read.StillAsRead(), "Under the second folder, read with no child");
            Object.DestroyImmediate(other);
            Assert.IsTrue(read.StillAsRead());
            Object.DestroyImmediate(second);
            Assert.IsFalse(read.StillAsRead(), "Deleted");
        }

        // A mesh switched off on a folder (a placeholder left on a room's root) does not make the folder a model: what lies under
        // it is read, and the room is found by what it holds.
        [Test]
        public void AMeshSwitchedOffDoesNotCloseItsObjectAsAModel()
        {
            var level = Track(new GameObject("Level_DisabledMeshTest"));
            var kitchen = SceneRoom("Kitchen_DisabledMeshTest", level.transform, new Vector3(7500f, 0f, 7000f));
            SceneRoom("Hall_DisabledMeshTest", level.transform, new Vector3(7510f, 0f, 7000f));
            kitchen.AddComponent<MeshFilter>();
            var placeholder = kitchen.AddComponent<MeshRenderer>();
            placeholder.enabled = false;

            var read = ProbeSceneStructureReader.Read(level.scene, new ProbeSceneRules());

            int node = read.Objects.IndexOf(kitchen.transform);
            Assert.GreaterOrEqual(node, 0);
            Assert.IsFalse(read.Nodes[node].model, "A mesh that is not drawn is no model");
            Assert.AreEqual(0, read.Nodes[node].renderers);
            Assert.GreaterOrEqual(read.Objects.IndexOf(kitchen.transform.Find("Shell")), 0, "What lies under it is read");
            var report = ProbeSceneStructure.Analyse(read.Nodes);
            Assert.IsTrue(report.Rooms.Any(room => read.Objects[room.node] == kitchen.transform));

            // Switched on, the object is a model again and closes what lies under it.
            placeholder.enabled = true;
            var closed = ProbeSceneStructureReader.Read(level.scene, new ProbeSceneRules());
            Assert.IsTrue(closed.Nodes[closed.Objects.IndexOf(kitchen.transform)].model);
            Assert.AreEqual(-1, closed.Objects.IndexOf(kitchen.transform.Find("Shell")));
        }

        // A shell of meshes with nothing to stand on or bump into is scenery (a background block), however much it looks like a
        // room; its colliders may stand beside the meshes, in a folder of their own under it. A room the rules name is kept
        // either way, and with the check switched off the scenery is a room again.
        [Test]
        public void AShellWithNoColliderIsNoRoom()
        {
            var level = Track(new GameObject("Level_ColliderTest"));
            var backdrop = SceneRoom("Backdrop_ColliderTest", level.transform, new Vector3(7600f, 0f, 7000f));
            var hall = SceneRoom("Hall_ColliderTest", level.transform, new Vector3(7610f, 0f, 7000f));
            var named = SceneRoom("Area_ColliderTest", level.transform, new Vector3(7620f, 0f, 7000f));
            foreach (var room in new[] { backdrop, hall, named })
                foreach (var collider in room.GetComponentsInChildren<Collider>())
                    Object.DestroyImmediate(collider);
            var solid = new GameObject("Colliders");
            solid.transform.SetParent(hall.transform, false);
            var box = solid.AddComponent<BoxCollider>();
            box.center = new Vector3(7610f, 0f, 7000f);
            box.size = new Vector3(4f, .2f, 4f);

            var read = ProbeSceneStructureReader.Read(level.scene, new ProbeSceneRules());

            Assert.AreEqual(0, read.Nodes[read.Objects.IndexOf(backdrop.transform.Find("Shell/Piece"))].colliders);
            var solidNode = read.Nodes[read.Objects.IndexOf(solid.transform)];
            Assert.AreEqual(1, solidNode.colliders);
            Assert.IsTrue(solidNode.hasColliderBounds);
            Assert.AreEqual(new Vector3(7610f, 0f, 7000f).x, solidNode.colliderBounds.center.x, .01f, "The collider's box is read where it stands");
            CollectionAssert.AreEquivalent(new[] { hall.transform, named.transform }, RoomsUnder(level, read, null));
            CollectionAssert.AreEquivalent(new[] { backdrop.transform, hall.transform, named.transform },
                RoomsUnder(level, read, new ProbeStructureSettings { NeedsCollider = false }));
        }

        // A found room is a place a player stands in under a roof (Level_Plan: 13 cars, 6 fences, a roof, closed blocks had none):
        // below the share it is no room; one mesh (a truck) takes the higher share; a box not read (NaN) and a named room stay.
        [Test]
        public void AFoundRoomNoPlayerStandsInUnderARoofIsNone()
        {
            var nodes = new List<ProbeStructureNode>();
            int level = Folder(nodes, "Level");
            int kitchen = Room(nodes, "Kitchen", level, new Vector3(0f, 0f, 0f));
            int hall = Room(nodes, "Hall", level, new Vector3(10f, 0f, 0f));
            int store = Room(nodes, "Store", level, new Vector3(20f, 0f, 0f));
            int named = Room(nodes, "Area_Office", level, new Vector3(30f, 0f, 0f), named: true);
            int truck = Folder(nodes, "Truck", level);
            int body = Model(nodes, "Truck_Body", truck, new Vector3(40f, 1.5f, 0f), new Vector3(8f, 3f, 2.5f));
            // Its LOD1 under the same model: still one model (Codex, PR 881).
            ProbeSceneStructure.AddRenderer(nodes[body], new Bounds(new Vector3(40f, 1.5f, 0f), new Vector3(8f, 3f, 2.5f)), true, new ProbeStructureSettings());
            int shed = Folder(nodes, "Shed", level);
            Model(nodes, "Shed_Body", shed, new Vector3(50f, 1.5f, 0f), new Vector3(5f, 3f, 5f));
            var shares = new Dictionary<float, float> { [0f] = .5f, [10f] = .03f, [20f] = float.NaN, [30f] = 0f, [40f] = .5f, [50f] = .7f };
            var asked = new List<float>();
            float Share(Bounds box)
            {
                float x = Mathf.Round(box.center.x / 10f) * 10f;
                asked.Add(x);
                return shares[x];
            }

            var report = ProbeSceneStructure.Analyse(nodes, Settings(), Share);

            CollectionAssert.AreEquivalent(new[] { kitchen, store, named, shed }, report.Rooms.Select(room => room.node));
            CollectionAssert.DoesNotContain(asked, 30f, "A room the rules name is not asked");
            var closed = report.Problems.Single(problem => problem.kind == ProbeStructureProblemKind.NotRoom);
            CollectionAssert.AreEqual(new[] { hall, truck }, closed.nodes, "A truck of one mesh at 50 % is none; a shed of one mesh at 70 % is a room");
            StringAssert.Contains("Hall (3%)", closed.text);
            CollectionAssert.AreEquivalent(new[] { kitchen, hall, store, named, truck, shed }, ProbeSceneStructure.Analyse(nodes, Settings()).Rooms.Select(room => room.node),
                "Not read: every room stays");
        }

        // The analysis in steps (the tab's job: a pass on a worker, the player's space read between passes on the main thread)
        // gives the report Analyse gives with the share asked directly, asking each box once.
        [Test]
        public void TheAnalysisInStepsAsksEachBoxOnceAndGivesTheSameReport()
        {
            var nodes = new List<ProbeStructureNode>();
            int level = Folder(nodes, "Level");
            int kitchen = Room(nodes, "Kitchen", level, new Vector3(0f, 0f, 0f));
            int hall = Room(nodes, "Hall", level, new Vector3(10f, 0f, 0f));
            Room(nodes, "Area_Office", level, new Vector3(30f, 0f, 0f), named: true);
            var shares = new Dictionary<float, float> { [0f] = .5f, [10f] = .03f, [30f] = 0f };
            var asked = new List<float>();
            float Share(Bounds box)
            {
                float x = Mathf.Round(box.center.x / 10f) * 10f;
                asked.Add(x);
                return shares[x];
            }

            var direct = ProbeSceneStructure.Analyse(nodes, Settings(), Share);
            asked.Clear();
            ProbeStructureReport stepped = null;
            var steps = ProbeSceneStructureReader.AnalyseSteps(nodes, Settings(), Share, false, report => stepped = report);
            while (steps.MoveNext()) { }

            Assert.IsNotNull(stepped);
            CollectionAssert.AreEqual(direct.Rooms.Select(room => room.node), stepped.Rooms.Select(room => room.node));
            CollectionAssert.AreEquivalent(new[] { kitchen }, stepped.Rooms.Where(room => room.reason != ProbeStructureReason.Named).Select(room => room.node));
            CollectionAssert.AreEqual(new[] { hall }, stepped.Problems.Single(problem => problem.kind == ProbeStructureProblemKind.NotRoom).nodes);
            CollectionAssert.AreEquivalent(new[] { 0f, 10f }, asked, "Each found room's box once; a named room's never");
        }

        // Real objects through the physics: a room with a ceiling has a player standing in it; a box filled by its collider (a
        // car) and walls with no roof (a pen, a fence) have none.
        [Test]
        public void ThePlayerStandsUnderARoofOnlyInARoomWithOne()
        {
            var level = Track(new GameObject("Level_PlayerSpaceTest"));
            var room = SceneRoom("Room_PlayerSpaceTest", level.transform, new Vector3(7800f, 0f, 7000f), roof: true);
            var pen = SceneRoom("Pen_PlayerSpaceTest", level.transform, new Vector3(7810f, 0f, 7000f));
            var car = new GameObject("Car_PlayerSpaceTest");
            car.transform.SetParent(level.transform, false);
            Piece(car.transform, new Vector3(7820f, 1.1f, 7000f), new Vector3(4.5f, 2.2f, 2.2f));
            var rules = new ProbeSceneRules();
            var read = ProbeSceneStructureReader.Read(level.scene, rules);
            var player = ProbeSceneStructureReader.PlayerSpace(level.scene, rules);
            // The box round every mesh under the object: a node's own box holds only its own renderers, none here.
            float ShareOf(GameObject of)
            {
                var renderers = of.GetComponentsInChildren<Renderer>();
                var box = renderers[0].bounds;
                foreach (var renderer in renderers)
                    box.Encapsulate(renderer.bounds);
                return player(box);
            }

            Assert.Greater(ShareOf(room), .5f);
            Assert.AreEqual(0f, ShareOf(pen), "Walls with no roof");
            Assert.AreEqual(0f, ShareOf(car), "Filled by its collider");
            var rooms = ProbeSceneStructure.Analyse(read.Nodes, null, player).Rooms.Select(found => read.Objects[found.node])
                .Where(found => found.IsChildOf(level.transform)).ToList();
            CollectionAssert.Contains(rooms, room.transform);
            CollectionAssert.DoesNotContain(rooms, pen.transform);
            CollectionAssert.DoesNotContain(rooms, car.transform);
        }

        // A shell thinner than the player (a facade 0.43 m deep on Level_Plan) has no column to read: nobody stands in it, even under a
        // roof with a floor below. Read as "no answer", it would stay a room.
        [Test]
        public void NoPlayerStandsInABoxNarrowerThanThePlayer()
        {
            var level = Track(new GameObject("Level_ThinShellTest"));
            var at = new Vector3(7900f, 0f, 7000f);
            SceneRoom("Room_ThinShellTest", level.transform, at, roof: true);
            var player = ProbeSceneStructureReader.PlayerSpace(level.scene, new ProbeSceneRules());
            var middle = at + new Vector3(0f, 1.5f, 0f);

            Assert.Greater(player(new Bounds(middle, new Vector3(4f, 3.2f, 4f))), .5f, "The whole room");
            Assert.AreEqual(0f, player(new Bounds(middle, new Vector3(4f, 3.2f, .43f))), "Thin along z");
            Assert.AreEqual(0f, player(new Bounds(middle, new Vector3(.43f, 3.2f, 4f))), "Thin along x");
        }

        private static List<Transform> RoomsUnder(GameObject level, ProbeSceneStructureRead read, ProbeStructureSettings settings) =>
            ProbeSceneStructure.Analyse(read.Nodes, settings).Rooms.Select(room => read.Objects[room.node])
                .Where(room => room.IsChildOf(level.transform)).ToList();

        // Several meshes of a model under one excluded folder, some of them deeper: none is counted, and those beside the folder
        // are, whatever order they are met in.
        [Test]
        public void TheReaderOmitsEveryMeshUnderAnExcludedFolderOfAModel()
        {
            var model = Track(new GameObject("Model_SharedExclusionTest"));
            model.transform.position = new Vector3(7600f, 0f, 7000f);
            model.AddComponent<LODGroup>();
            var kept = new GameObject("Kept");
            kept.transform.SetParent(model.transform, false);
            Piece(kept.transform, model.transform.position, Vector3.one);
            Piece(kept.transform, model.transform.position + Vector3.right, Vector3.one);
            var branch = new GameObject("Excluded");
            branch.transform.SetParent(model.transform, false);
            Piece(branch.transform, new Vector3(7700f, 0f, 7000f), Vector3.one);
            var deeper = new GameObject("Deeper");
            deeper.transform.SetParent(branch.transform, false);
            Piece(deeper.transform, new Vector3(7710f, 0f, 7000f), Vector3.one);
            Piece(deeper.transform, new Vector3(7720f, 0f, 7000f), Vector3.one);

            var rules = new ProbeSceneRules();
            var all = ProbeSceneStructureReader.Read(model.scene, rules);
            Assert.AreEqual(5, all.Nodes[all.Objects.IndexOf(model.transform)].renderers);

            var scope = new ProbeAreaScope();
            scope.Excluded.Add(branch.transform);
            var read = ProbeSceneStructureReader.Read(model.scene, rules.WithAreas(scope));
            var node = read.Nodes[read.Objects.IndexOf(model.transform)];
            Assert.AreEqual(2, node.renderers);
            Assert.Less(node.bounds.size.x, 3f, "The excluded meshes do not stretch the model's box");
        }

        // A Rooms area that reads the structure: the rooms no rule names are the area's, read at every resolve, and what holds
        // their walls is architecture whatever it is named.
        [Test]
        public void ARoomsAreaTakesTheRoomsTheStructureReads()
        {
            var level = Track(new GameObject("Level_StructureAreaTest"));
            var kitchen = SceneRoom("Kitchen_StructureAreaTest", level.transform, new Vector3(7100f, 0f, 7000f), roof: true);
            var hall = SceneRoom("Hall_StructureAreaTest", level.transform, new Vector3(7110f, 0f, 7000f), roof: true);
            var scene = level.scene;
            var set = new ProbeAreaSet { scenePath = scene.path };
            set.areas.Add(new ProbeArea { name = "By structure", kind = ProbeAreaKind.Rooms, structure = true });
            Assert.AreEqual("rooms from the hierarchy", LightProbesTool.AreaHolds(set.areas[0]));

            var scope = set.Resolve(scene);

            Assert.IsTrue(scope.Rooms.Contains(kitchen.transform));
            Assert.IsTrue(scope.Rooms.Contains(hall.transform));
            Assert.IsFalse(scope.Rooms.Contains(level.transform), "The folder over the rooms is no room");
            CollectionAssert.AreEquivalent(new[] { kitchen.transform, hall.transform }, scope.StructureRooms,
                "The rooms only the structure reads, for the calculation that ticks them when the area was put in by default");
            CollectionAssert.AreEquivalent(scope.StructureRooms, scope.Copy().StructureRooms);
            CollectionAssert.Contains(scope.ShellObjects, kitchen.transform.Find("Shell"));
            var rules = new ProbeSceneRules().WithAreas(scope);
            Assert.IsTrue(rules.IsZone(kitchen.transform));
            var wall = kitchen.transform.Find("Shell").GetChild(1);
            Assert.IsTrue(rules.IsArchitecture(wall), "What holds the rooms' walls is read as the shell");
            Assert.IsFalse(new ProbeSceneRules().IsArchitecture(wall), "Not by the rules alone");
            var boxes = ProbeSceneCapture.ZoneBoxes(scene, rules).Where(zone => zone.zone.IsChildOf(level.transform)).ToList();
            CollectionAssert.AreEquivalent(new[] { kitchen.transform, hall.transform }, boxes.Select(zone => zone.zone));

            Assert.IsFalse(set.Resolve(scene, structure: false).Rooms.Contains(kitchen.transform), "Left out when asked for the areas as listed");
            set.areas[0].enabled = false;
            Assert.IsTrue(set.Resolve(scene).IsEmpty, "The area off: the rules alone");
        }

        private static ProbeStructureSettings Settings()
        {
            var settings = new ProbeStructureSettings();
            settings.ShellContainers.Add("StaticModules");
            return settings;
        }

        private static int Folder(List<ProbeStructureNode> nodes, string name, int parent = -1, bool room = false, bool openGround = false)
        {
            nodes.Add(new ProbeStructureNode { name = name, parent = parent, room = room, openGround = openGround });
            return nodes.Count - 1;
        }

        private static int Model(List<ProbeStructureNode> nodes, string name, int parent, Vector3 centre, Vector3 size, bool baked = true)
        {
            var node = new ProbeStructureNode { name = name, parent = parent, model = true };
            ProbeSceneStructure.AddRenderer(node, new Bounds(centre, size), baked, new ProbeStructureSettings());
            nodes.Add(node);
            return nodes.Count - 1;
        }

        // A room's shell under a container: a floor and four walls 3 m tall round a footprint.
        private static int Shell(List<ProbeStructureNode> nodes, int parent, Vector3 at, float width = 4f, float depth = 4f, string container = "StaticModules")
        {
            int folder = Folder(nodes, container, parent);
            Model(nodes, "Floor", folder, at, new Vector3(width, .2f, depth));
            Model(nodes, "Wall", folder, at + new Vector3(0f, 1.5f, depth * .5f), new Vector3(width, 3f, .2f));
            Model(nodes, "Wall", folder, at + new Vector3(0f, 1.5f, -depth * .5f), new Vector3(width, 3f, .2f));
            Model(nodes, "Wall", folder, at + new Vector3(width * .5f, 1.5f, 0f), new Vector3(.2f, 3f, depth));
            Model(nodes, "Wall", folder, at + new Vector3(-width * .5f, 1.5f, 0f), new Vector3(.2f, 3f, depth));
            return folder;
        }

        private static int Room(List<ProbeStructureNode> nodes, string name, int parent, Vector3 at, float width = 4f, float depth = 4f, bool named = false,
            string container = "StaticModules")
        {
            int room = Folder(nodes, name, parent, named);
            Shell(nodes, room, at, width, depth, container);
            return room;
        }

        // The same room of real objects: cubes for a floor and four walls under a folder named Shell.
        // roof: a ceiling over it, so a player stands in it under a roof (ProbeSceneStructureReader.PlayerSpace).
        private GameObject SceneRoom(string name, Transform parent, Vector3 at, bool roof = false)
        {
            var room = new GameObject(name);
            room.transform.SetParent(parent, false);
            var shell = new GameObject("Shell");
            shell.transform.SetParent(room.transform, false);
            Piece(shell.transform, at, new Vector3(4f, .2f, 4f));
            Piece(shell.transform, at + new Vector3(0f, 1.5f, 2f), new Vector3(4f, 3f, .2f));
            Piece(shell.transform, at + new Vector3(0f, 1.5f, -2f), new Vector3(4f, 3f, .2f));
            Piece(shell.transform, at + new Vector3(2f, 1.5f, 0f), new Vector3(.2f, 3f, 4f));
            Piece(shell.transform, at + new Vector3(-2f, 1.5f, 0f), new Vector3(.2f, 3f, 4f));
            if (roof)
                Piece(shell.transform, at + new Vector3(0f, 3f, 0f), new Vector3(4f, .2f, 4f));
            return room;
        }

        private static GameObject Piece(Transform parent, Vector3 at, Vector3 size)
        {
            var piece = GameObject.CreatePrimitive(PrimitiveType.Cube);
            piece.name = "Piece";
            piece.transform.SetParent(parent, false);
            piece.transform.position = at;
            piece.transform.localScale = size;
            return piece;
        }

        private T Track<T>(T created) where T : Object
        {
            _created.Add(created);
            return created;
        }
    }
}
