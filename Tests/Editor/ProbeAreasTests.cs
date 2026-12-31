using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace SashaRX.MeshLab.Tests
{
    public sealed class ProbeAreasTests
    {
        private readonly List<Object> _created = new List<Object>();
        private string _folder;

        [SetUp]
        public void SetUp() => _folder = Path.Combine(Path.GetTempPath(), "MeshLabProbeAreas_" + System.Guid.NewGuid().ToString("N"));

        [TearDown]
        public void TearDown()
        {
            foreach (var created in _created.Where(created => created != null))
                Object.DestroyImmediate(created);
            _created.Clear();
            if (Directory.Exists(_folder))
                Directory.Delete(_folder, true);
        }

        [Test]
        public void AnAreaSaysWhatItHoldsInAFewWords()
        {
            var area = new ProbeArea();
            Assert.AreEqual("empty", LightProbesTool.AreaHolds(area));

            area.objects.Add(new ProbeAreaObject { path = "Street/Road" });
            area.namePrefix = "SM_";
            area.boxes.Add(new ProbeAreaBox());
            area.boxes.Add(new ProbeAreaBox());
            Assert.AreEqual("1 object, rule, 2 boxes", LightProbesTool.AreaHolds(area));
        }

        [Test]
        public void TheAreasStepCountsTheAreasThatAreOn()
        {
            var areas = new List<ProbeArea>();
            Assert.AreEqual("none: the whole scene", LightProbesTool.AreasSummary(areas));

            areas.Add(new ProbeArea());
            Assert.AreEqual("1 area", LightProbesTool.AreasSummary(areas));

            areas.Add(new ProbeArea { enabled = false });
            Assert.AreEqual("1 of 2 areas", LightProbesTool.AreasSummary(areas));

            areas[0].enabled = false;
            Assert.AreEqual("none of 2 on: the whole scene", LightProbesTool.AreasSummary(areas));
        }

        [Test]
        public void AreasAreKeptPerSceneAndReadBack()
        {
            var set = new ProbeAreaSet { scenePath = "Assets/Scenes/Level.unity" };
            set.areas.Add(new ProbeArea
            {
                name = "Market", kind = ProbeAreaKind.Street, namePrefix = "SM_Road", layer = 4,
                objects = new List<ProbeAreaObject> { new ProbeAreaObject { id = "", path = "Streets/Market" } },
                boxes = new List<ProbeAreaBox> { new ProbeAreaBox { center = new Vector3(1f, 2f, 3f), size = new Vector3(4f, 5f, 6f) } },
            });
            set.Save(_folder);

            var read = ProbeAreaSet.Load(_folder, "Assets/Scenes/Level.unity");
            Assert.AreEqual(1, read.areas.Count);
            var area = read.areas[0];
            Assert.AreEqual("Market", area.name);
            Assert.AreEqual(ProbeAreaKind.Street, area.kind);
            Assert.AreEqual("SM_Road", area.namePrefix);
            Assert.AreEqual(4, area.layer);
            Assert.AreEqual("Streets/Market", area.objects.Single().path);
            Assert.AreEqual(new Bounds(new Vector3(1f, 2f, 3f), new Vector3(4f, 5f, 6f)), area.boxes.Single().Bounds);
            Assert.IsEmpty(ProbeAreaSet.Load(_folder, "Assets/Scenes/Other.unity").areas, "Another scene has its own areas");
        }

        const string Level = "Assets/Scenes/Level.unity";
        string Project => Path.Combine(_folder, "Project");
        string Local => Path.Combine(_folder, "Library");

        static ProbeAreaSet WithArea(string name) => new ProbeAreaSet { scenePath = Level, areas = { new ProbeArea { name = name } } };

        // The areas as a version of Mesh Lab before the project kept them left them under Library/.
        void WriteOld(string name, bool tickPending)
        {
            Directory.CreateDirectory(Local);
            string json = JsonUtility.ToJson(WithArea(name));
            File.WriteAllText(ProbeDraft.PathFor(Local, Level), json.Insert(1, $"\"structureTickPending\":{(tickPending ? "true" : "false")},"));
        }

        [Test]
        public void TheAreasOfThisComputerGoIntoTheProjectOnce()
        {
            WriteOld("Market", tickPending: true);
            var read = ProbeAreaSet.Load(Project, Local, Level);
            Assert.AreEqual("Market", read.areas.Single().name);
            Assert.IsTrue(read.structureTickPending);
            Assert.IsTrue(File.Exists(ProbeDraft.PathFor(Project, Level)), "In the project without an edit");
            Assert.IsFalse(File.Exists(ProbeDraft.PathFor(Local, Level)));
            Assert.IsTrue(File.Exists(ProbeDraft.PathFor(Local, Level) + ".moved"), "The old file is kept under another name");

            Directory.Delete(Local, true);
            read = ProbeAreaSet.Load(Project, Local, Level);
            Assert.AreEqual("Market", read.areas.Single().name, "Deleting Library deletes no area");
            Assert.IsFalse(read.structureTickPending, "Whether rooms are still to be ticked is this computer's own");
        }

        [Test]
        public void TheProjectsAreasWinOverThoseOfThisComputerWhichAreKept()
        {
            WithArea("Theirs").Save(Project, Local);
            WriteOld("Mine", tickPending: false);
            LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("are used\\. Those drawn on this computer before are kept"));
            Assert.AreEqual("Theirs", ProbeAreaSet.Load(Project, Local, Level).areas.Single().name);
            StringAssert.Contains("Mine", File.ReadAllText(ProbeDraft.PathFor(Local, Level) + ".unused"));
        }

        [Test]
        public void ADamagedFileOfTheProjectLeavesTheAreasOfThisComputer()
        {
            Directory.CreateDirectory(Project);
            string path = ProbeDraft.PathFor(Project, Level);
            File.WriteAllText(path, "{");
            WriteOld("Mine", tickPending: false);
            LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("damaged JSON moved"));
            Assert.AreEqual("Mine", ProbeAreaSet.Load(Project, Local, Level).areas.Single().name);
            Assert.AreEqual("{", File.ReadAllText(path + ".corrupt"), "The damaged file is kept");
            Assert.AreEqual("Mine", ProbeAreaSet.Load(Project, Local, Level).areas.Single().name, "And they are the project's now");
        }

        [Test]
        public void ASceneWithNoAreasGetsNoFile()
        {
            var set = ProbeAreaSet.Load(Project, Local, Level);
            set.SaveFlags(Project);
            Assert.IsFalse(File.Exists(ProbeDraft.PathFor(Project, Level)));
            Assert.IsFalse(set.ChangedOnDisk(Project));

            set.areas.Add(new ProbeArea());
            set.Save(Project, Local);
            set.areas.Clear();
            set.Save(Project, Local);
            Assert.IsEmpty(ProbeAreaSet.Load(Project, Local, Level).areas, "The last area deleted is deleted for the team too");
        }

        [Test]
        public void AreasThatCameFromVersionControlAreSeenAndNeverWrittenOverForGood()
        {
            var mine = WithArea("Mine");
            mine.Save(Project, Local);
            Assert.IsFalse(mine.ChangedOnDisk(Project));
            string path = ProbeDraft.PathFor(Project, Level);

            File.WriteAllText(path, File.ReadAllText(path).Replace("\n", "\r\n"));
            File.SetLastWriteTimeUtc(path, System.DateTime.UtcNow.AddSeconds(5));
            Assert.IsFalse(mine.ChangedOnDisk(Project), "Other line ends are the same areas");

            File.WriteAllText(path, JsonUtility.ToJson(WithArea("Theirs"), true));
            File.SetLastWriteTimeUtc(path, System.DateTime.UtcNow.AddSeconds(10));
            Assert.IsTrue(mine.ChangedOnDisk(Project));

            mine.areas[0].name = "Mine again";
            LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("changed outside this window"));
            mine.Save(Project, Local);
            Assert.AreEqual("Mine again", ProbeAreaSet.Load(Project, Local, Level).areas.Single().name);
            StringAssert.Contains("Theirs", File.ReadAllText(Directory.GetFiles(Local, "*.replaced.*").Single()));
        }

        [Test]
        public void SavingWhatIsThereAlreadyLeavesTheFileAlone()
        {
            var set = WithArea("Market");
            set.Save(Project, Local);
            string path = ProbeDraft.PathFor(Project, Level);
            var before = new System.DateTime(2026, 1, 2, 3, 4, 5, System.DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(path, before);
            set.Save(Project, Local);
            Assert.AreEqual(before, File.GetLastWriteTimeUtc(path));
        }

        // Save as Rooms Area replaces the area it made before without a word only while that area is as it was made.
        [Test]
        public void AnAreaOfFoundRoomsChangedByHandIsKnown()
        {
            const string scene = "Assets/Scenes/Level.unity";
            var set = new ProbeAreaSet { scenePath = scene };
            var made = new ProbeArea
            {
                name = "Found rooms", kind = ProbeAreaKind.Rooms,
                boxes = new List<ProbeAreaBox> { new ProbeAreaBox { center = new Vector3(1.1f, .2f, -3.3f), size = new Vector3(4.7f, 2.9f, 6.1f), yaw = 12.5f } },
            };
            Assert.IsFalse(made.IsAsMade, "One saved before this was kept, or made by hand: not known");
            made.RememberAsMade();
            Assert.IsTrue(made.IsAsMade);
            set.areas.Add(made);
            set.Save(_folder);

            var read = ProbeAreaSet.Load(_folder, scene).areas.Single();
            Assert.IsTrue(read.IsAsMade, "Also after the areas were read from their file");
            read.boxes[0].size += Vector3.right;
            Assert.IsFalse(read.IsAsMade, "A box changed by hand");
            read.boxes[0].size -= Vector3.right;
            read.objects.Add(new ProbeAreaObject { id = "object", path = "Stall" });
            Assert.IsFalse(read.IsAsMade, "An object added by hand");
        }

        // Rooms the structure reads and no rule names (a stall, a garage) are calculated as rooms by default: the structure's
        // area is put in once, saved with the flag, and never put back after the user deleted it or left alone when switched off.
        [Test]
        public void TheStructuresRoomsAreTakenByDefaultOnce()
        {
            var set = new ProbeAreaSet { scenePath = "Assets/Scenes/Level.unity" };
            set.areas.Add(new ProbeArea { kind = ProbeAreaKind.Street, namePrefix = "SM_Road" });
            Assert.IsTrue(set.StructureByDefaultPending);
            Assert.IsTrue(set.TakeStructureByDefault());
            var added = set.areas.Single(area => area.structure);
            Assert.AreEqual(ProbeAreaKind.Rooms, added.kind);
            Assert.IsTrue(added.enabled);
            Assert.AreEqual(ProbeAreaSet.StructureAreaName, added.name);
            Assert.IsFalse(set.StructureByDefaultPending);
            Assert.IsTrue(set.structureTickPending, "Its rooms are ticked at the scene's first calculation that starts");
            Assert.IsFalse(set.TakeStructureByDefault(), "Once only");

            set.Save(_folder);
            int version = set.version;
            var pending = ProbeAreaSet.Load(_folder, "Assets/Scenes/Level.unity");
            Assert.IsTrue(pending.structureTickPending, "Kept with the scene's areas: another scene's start does not take it");
            set.structureTickPending = false;
            set.SaveFlags(_folder);
            Assert.IsFalse(ProbeAreaSet.Load(_folder, "Assets/Scenes/Level.unity").structureTickPending);
            Assert.AreEqual(version, set.version, "A flag is no edit of the areas: what they picked stays read");

            set.areas.Remove(added);
            set.Save(_folder);
            var read = ProbeAreaSet.Load(_folder, "Assets/Scenes/Level.unity");
            Assert.IsFalse(read.StructureByDefaultPending, "Deleted by the user: not offered again");
            Assert.IsFalse(read.TakeStructureByDefault());
            Assert.IsFalse(read.areas.Any(area => area.structure));

            var off = new ProbeAreaSet();
            off.areas.Add(new ProbeArea { kind = ProbeAreaKind.Rooms, structure = true, enabled = false });
            Assert.IsFalse(off.StructureByDefaultPending, "Switched off by the user: left off");
            Assert.IsTrue(off.TakeStructureByDefault(), "The flag is set: the set is saved");
            Assert.IsFalse(off.structureTickPending, "No area added: nothing to tick");
            Assert.AreEqual(1, off.areas.Count);
            Assert.IsFalse(off.areas[0].enabled);
        }

        [Test]
        public void AreaPicksItsObjectsTheHighestRuleMatchAndSaysWhatIsMissing()
        {
            var streets = Track(new GameObject("Streets_AreaTest"));
            var road = new GameObject("SM_Road_A");
            road.transform.SetParent(streets.transform, false);
            var inner = new GameObject("SM_Road_Kerb");
            inner.transform.SetParent(road.transform, false);
            var yard = Track(new GameObject("Yard_AreaTest"));
            var scene = SceneManager.GetActiveScene();

            var set = new ProbeAreaSet { scenePath = scene.path };
            set.areas.Add(new ProbeArea { name = "Roads", kind = ProbeAreaKind.Street, namePrefix = "SM_Road" });
            set.areas.Add(new ProbeArea
            {
                name = "Yard", kind = ProbeAreaKind.Street,
                objects = new List<ProbeAreaObject> { ProbeAreaSet.Reference(yard.transform), new ProbeAreaObject { path = "Gone_AreaTest/Thing" } },
            });
            set.areas.Add(new ProbeArea { name = "Off", kind = ProbeAreaKind.Exclude, enabled = false, namePrefix = "Yard" });
            var scope = set.Resolve(scene);

            Assert.IsTrue(scope.Streets.Contains(road.transform));
            Assert.IsFalse(scope.Streets.Contains(inner.transform), "Under a match, picked with it");
            Assert.IsTrue(scope.InStreet(inner.transform));
            Assert.IsTrue(scope.Streets.Contains(yard.transform));
            Assert.IsFalse(scope.IsExcluded(yard.transform), "A switched-off area picks nothing");
            CollectionAssert.AreEqual(new[] { "Yard: Gone_AreaTest/Thing" }, scope.Missing);
            // Found by its path when the id does not find it.
            Assert.AreEqual(yard.transform, ProbeAreaSet.Find(scene, new ProbeAreaObject { id = "nonsense", path = "Yard_AreaTest" }));
        }

        [Test]
        public void AnAreaObjectFoundOnceIsNotLookedUpAgainUntilItIsDestroyed()
        {
            var kiosk = Track(new GameObject("Kiosk_AreaTest"));
            var scene = SceneManager.GetActiveScene();
            var item = new ProbeAreaObject { id = "", path = "Kiosk_AreaTest" };

            Assert.AreEqual(kiosk.transform, ProbeAreaSet.Find(scene, item));
            // Renamed: its path no longer leads to it, the object found before is still it.
            kiosk.name = "Kiosk_AreaTest_Renamed";
            Assert.AreEqual(kiosk.transform, ProbeAreaSet.Find(scene, item));
            Object.DestroyImmediate(kiosk);
            Assert.IsNull(ProbeAreaSet.Find(scene, item), "A destroyed object is looked up again, and its path finds nothing");
        }

        [Test]
        public void TheRoomListIsReadAgainAfterHierarchyChangesAtMostOncePerInterval()
        {
            Assert.IsTrue(LightProbesTool.ZonesNeedReading(cached: false, stale: false, now: 10, readAt: 9.9), "Nothing read yet");
            Assert.IsFalse(LightProbesTool.ZonesNeedReading(cached: true, stale: false, now: 100, readAt: 0), "Nothing changed");
            Assert.IsFalse(LightProbesTool.ZonesNeedReading(cached: true, stale: true, now: 10.5, readAt: 10), "Changed just after a read");
            Assert.IsTrue(LightProbesTool.ZonesNeedReading(cached: true, stale: true, now: 12, readAt: 10), "Changed, and the interval is over");
        }

        [Test]
        public void RulesWithoutAreasAreTheProjectRules()
        {
            var rules = new ProbeSceneRules();
            Assert.IsNull(rules.WithAreas(null).Areas);
            Assert.IsNull(rules.WithAreas(new ProbeAreaScope()).Areas, "Empty areas change nothing");
            var areas = new ProbeAreaScope();
            areas.ExcludedBoxes.Add(new Bounds(Vector3.zero, Vector3.one));
            Assert.AreSame(areas, rules.WithAreas(areas).Areas);
            Assert.IsNull(rules.Areas, "The project's rules are not changed");
        }

        // Everything outside the rooms: the region takes the ground off the streets too, and a zone on a street stays open ground.
        [Test]
        public void OutsideTheRoomsKeepsAStreetsZoneOpenGround()
        {
            var yard = Track(GameObject.CreatePrimitive(PrimitiveType.Cube));
            yard.name = "Area_YardAreaTest";
            yard.transform.position = new Vector3(5200f, 0f, 5000f);
            yard.transform.localScale = new Vector3(20f, 1f, 20f);
            var road = Track(GameObject.CreatePrimitive(PrimitiveType.Cube));
            road.name = "Road_AreaTest";
            road.transform.position = new Vector3(5260f, 0f, 5000f);
            road.transform.localScale = new Vector3(20f, 1f, 20f);
            Physics.SyncTransforms();
            var areas = new ProbeAreaScope();
            areas.Streets.Add(yard.transform);

            var streets = ProbeOutdoorScope.Read(yard.scene, new ProbeSceneRules().WithAreas(areas), null, new ProbeOutdoorSettings());
            Assert.Less(streets.Region.max.x, 5250f, "The streets alone");

            areas.StreetsMakeRegion = false;
            var outside = ProbeOutdoorScope.Read(yard.scene, new ProbeSceneRules().WithAreas(areas), null, new ProbeOutdoorSettings());
            Assert.Greater(outside.Region.max.x, 5265f, "The road off the streets is taken in");
            Assert.LessOrEqual(outside.Region.min.x, 5191f, "So is the yard");
            CollectionAssert.DoesNotContain(outside.InteriorNames, yard.name, "The street's zone is no room");
        }

        // A street box over ground that an Exclude area also takes: the error says that the exclusion took it.
        [Test]
        public void StreetGroundAnExcludeAreaTakesNamesTheExclusion()
        {
            var ground = Track(GameObject.CreatePrimitive(PrimitiveType.Cube));
            ground.name = "Ground_AreaTest";
            ground.transform.position = new Vector3(5000f, 0f, 5000f);
            ground.transform.localScale = new Vector3(20f, 1f, 20f);
            Physics.SyncTransforms();
            var areas = new ProbeAreaScope();
            areas.StreetBoxes.Add(new Bounds(ground.transform.position, new Vector3(30f, 10f, 30f)));
            areas.Excluded.Add(ground.transform);
            var rules = new ProbeSceneRules().WithAreas(areas);

            var error = Assert.Throws<ProbeSceneException>(() =>
                ProbeOutdoorScope.Read(ground.scene, rules, null, new ProbeOutdoorSettings()));
            StringAssert.Contains("Exclude wins", error.Message);
        }

        // A run asks its rooms by their keys, read once: every object is under the room the rules find without them, whether the
        // room is named, is an area's object, or is an object of an area that only groups named rooms.
        [Test]
        public void RulesWithTheScenesKeysFindTheSameRooms()
        {
            var root = Track(new GameObject("Building_AreaTest")).transform;
            Transform Child(string name, Transform parent)
            {
                var child = new GameObject(name).transform;
                child.SetParent(parent, false);
                return child;
            }
            var hall = Child("Hall_AreaTest", root);
            var chair = Child("Chair", Child("Props", hall));
            var floor = Child("Floor_AreaTest", root);
            var named = Child("Area_AreaTest", floor);
            var shelf = Child("Shelf", named);
            var yard = Child("Area_Yard_AreaTest", Child("OutdoorArea", root));
            var areas = new ProbeAreaScope();
            areas.Rooms.Add(hall);
            areas.Rooms.Add(floor);
            var rules = new ProbeSceneRules().WithAreas(areas);
            var keyed = rules.ForScene(root.gameObject.scene);

            foreach (var transform in root.GetComponentsInChildren<Transform>(true))
            {
                Assert.AreEqual(rules.IsZone(transform), keyed.IsZone(transform), transform.name);
                Assert.AreSame(rules.ZoneRootOf(transform), keyed.ZoneRootOf(transform), transform.name);
            }
            Assert.AreSame(hall, keyed.ZoneRootOf(chair));
            Assert.AreSame(named, keyed.ZoneRootOf(shelf));
            Assert.IsFalse(keyed.IsZone(floor), "it holds a named room");
            Assert.IsFalse(keyed.IsZone(yard), "open ground");
            // Known once, not looked for again: what an object is asked costs nothing of what stands under the room.
            var later = Child("Area_Later_AreaTest", hall);
            Assert.AreSame(hall, keyed.ZoneRootOf(chair));
            // The scene read again, by rules that have the keys of a read before: the rooms it has now.
            var again = keyed.ForScene(root.gameObject.scene);
            Assert.IsTrue(again.IsZone(later));
            Assert.IsFalse(again.IsZone(hall), "it holds a named room now");
        }

        // Probes of the active groups on an earlier one are copies; Remove takes them out, Undo puts them back.
        [Test]
        public void DuplicateProbesOfTheGroupsAreFoundAndTakenOut()
        {
            var a = Track(new GameObject("GroupA_AreaTest")).AddComponent<LightProbeGroup>();
            a.transform.position = new Vector3(6000f, 0f, 6000f);
            a.probePositions = new[] { Vector3.zero, Vector3.zero, new Vector3(5f, 0f, 0f) };
            var b = Track(new GameObject("GroupB_AreaTest")).AddComponent<LightProbeGroup>();
            b.transform.position = new Vector3(6005f, 0f, 6000f);
            b.probePositions = new[] { new Vector3(.05f, 0f, 0f), new Vector3(0f, 0f, 5f) };
            var off = Track(new GameObject("GroupOff_AreaTest")).AddComponent<LightProbeGroup>();
            off.transform.position = a.transform.position;
            off.probePositions = new[] { Vector3.zero };
            off.enabled = false;
            var groups = ProbeGroupsOverview.Read(a.gameObject.scene, new List<(string room, ProbeTurnedBox box)>()).Where(info => info.path.EndsWith("_AreaTest")).ToList();

            var copies = ProbeGroupsOverview.Duplicates(groups);
            Assert.AreEqual(2, copies.Values.Sum(list => list.Count), "the twin in A and B's probe on A's");
            Assert.IsFalse(copies.Keys.Any(info => info.group == off), "a group that is off is not baked: not compared");
            // The runner makes no Undo step between tests: without one of its own, the Undo below also takes back what the fixtures
            // before this one recorded, objects destroyed since among them, and the editor crashes restoring their hierarchy.
            UnityEditor.Undo.IncrementCurrentGroup();
            Assert.AreEqual(2, ProbeGroupsOverview.RemoveDuplicates(groups));
            Assert.AreEqual(2, a.probePositions.Length);
            Assert.AreEqual(1, b.probePositions.Length);
            UnityEditor.Undo.PerformUndo();
            Assert.AreEqual(3, a.probePositions.Length, "Undo puts them back");
            Assert.AreEqual(2, b.probePositions.Length);
        }

        // A NavMesh built from every collider covers roofs and ledges too: the pieces much smaller than the ground go.
        [Test]
        public void NavMeshPiecesMuchSmallerThanTheGroundAreDropped()
        {
            var triangles = Square(Vector3.zero, 20f).Concat(Square(new Vector3(30f, 4f, 0f), 3f)).Concat(Square(new Vector3(0f, 0f, 30f), 8f)).ToList();
            var kept = ProbeNavMeshCapture.KeepGround(triangles, .1f, out int dropped);
            Assert.AreEqual(1, dropped, "The 3 m roof is under a tenth of the 20 m ground; the 8 m one is not");
            Assert.AreEqual(4, kept.Count);
            Assert.AreEqual(6, ProbeNavMeshCapture.KeepGround(triangles, 0f, out _).Count);
        }

        [Test]
        public void NavMeshPiecesHighOverTheGroundAroundThemAreDropped()
        {
            // The ground, a large flat top 40 m up (a level's invisible bound) and a terrace 2 m up beside the ground.
            var triangles = Square(Vector3.zero, 40f).Concat(Square(new Vector3(-5f, 40f, 0f), 30f)).Concat(Square(new Vector3(42f, 2f, 0f), 15f)).ToList();
            var kept = ProbeNavMeshCapture.KeepGround(triangles, .1f, out int dropped, 6f);
            Assert.AreEqual(1, dropped, "The top 40 m up is dropped although it is large");
            Assert.AreEqual(4, kept.Count, "The ground and the terrace stay");
            Assert.IsTrue(kept.All(triangle => triangle.Bounds.max.y < 10f));
            Assert.AreEqual(6, ProbeNavMeshCapture.KeepGround(triangles, .1f, out _, 0f).Count, "No height limit: the top stays");
        }

        // A piece its area drops is not asked for its height: dropped once by either rule, and with no share of the ground asked
        // for (0) the height alone drops it.
        [Test]
        public void ASmallNavMeshPieceIsDroppedOnceWhateverItsHeight()
        {
            var triangles = Square(Vector3.zero, 40f).Concat(Square(new Vector3(0f, 20f, 0f), 2f)).Concat(Square(new Vector3(42f, 1f, 0f), 2f)).ToList();
            Assert.AreEqual(2, ProbeNavMeshCapture.KeepGround(triangles, .1f, out int dropped, 6f).Count, "The ground alone");
            Assert.AreEqual(2, dropped, "The box's top 20 m up and the step beside the ground");
            Assert.AreEqual(4, ProbeNavMeshCapture.KeepGround(triangles, 0f, out dropped, 6f).Count, "The step stays, however small");
            Assert.AreEqual(1, dropped, "The top is dropped by its height");
        }

        // An area that reads the rooms from the scene's structure says so, and the flag and the Volume kind are kept.
        [Test]
        public void AnAreaThatReadsTheStructureSaysSoAndIsReadBack()
        {
            var area = new ProbeArea { name = "By structure", kind = ProbeAreaKind.Rooms, structure = true };
            Assert.AreEqual("rooms from the hierarchy", LightProbesTool.AreaHolds(area));
            area.boxes.Add(new ProbeAreaBox());
            Assert.AreEqual("rooms from the hierarchy, 1 box", LightProbesTool.AreaHolds(area));
            Assert.AreEqual("empty", LightProbesTool.AreaHolds(new ProbeArea { kind = ProbeAreaKind.Street, structure = true }), "A Rooms area's flag only");

            var set = new ProbeAreaSet { scenePath = "Assets/Scenes/Level.unity" };
            set.areas.Add(area);
            set.areas.Add(new ProbeArea { name = "Level", kind = ProbeAreaKind.Volume, boxes = new List<ProbeAreaBox> { new ProbeAreaBox() } });
            set.Save(_folder);

            var read = ProbeAreaSet.Load(_folder, "Assets/Scenes/Level.unity");
            Assert.IsTrue(read.areas[0].structure);
            Assert.IsFalse(read.areas[1].structure);
            Assert.AreEqual(ProbeAreaKind.Volume, read.areas[1].kind);
        }

        // The calculation's volume: nothing outside its boxes is calculated. No volume: the whole scene.
        [Test]
        public void TheVolumeEndsTheCalculationAtItsSides()
        {
            var areas = new ProbeAreaScope();
            Assert.IsFalse(areas.HasVolume);
            Assert.IsTrue(areas.InVolume(new Vector3(500f, 0f, 0f)), "No volume: everywhere");
            Assert.IsFalse(areas.InExcludedBox(new Vector3(500f, 0f, 0f)));

            areas.VolumeBoxes.Add(new Bounds(Vector3.zero, new Vector3(10f, 10f, 10f)));
            Assert.IsTrue(areas.HasVolume);
            Assert.IsFalse(areas.IsEmpty);
            Assert.IsTrue(areas.InVolume(new Vector3(4f, 0f, 0f)));
            Assert.IsFalse(areas.InVolume(new Vector3(6f, 0f, 0f)));
            Assert.IsTrue(areas.InExcludedBox(new Vector3(6f, 0f, 0f)), "No probe outside the volume");
            Assert.IsFalse(areas.InExcludedBox(new Vector3(4f, 0f, 0f)));

            var region = new Bounds(new Vector3(3f, 0f, 0f), new Vector3(10f, 4f, 4f));
            Assert.IsTrue(areas.Clip(ref region));
            Assert.AreEqual(-2f, region.min.x, .001f, "The region's own side is kept");
            Assert.AreEqual(5f, region.max.x, .001f, "Cut at the volume's side");
            Assert.AreEqual(4f, region.size.y, .001f);
            var far = new Bounds(new Vector3(100f, 0f, 0f), Vector3.one);
            Assert.IsFalse(areas.Clip(ref far), "The volume holds none of it");
        }

        // What of a region lies outside the volume's boxes, as boxes that do not overlap: closed to the open space.
        [Test]
        public void ARegionLessTheVolumesBoxesIsCutIntoBoxesThatDoNotOverlap()
        {
            var region = new Bounds(Vector3.zero, new Vector3(10f, 10f, 10f));
            var hole = new Bounds(Vector3.zero, new Vector3(4f, 4f, 4f));

            var pieces = ProbeAreaScope.Outside(region, new[] { hole });

            Assert.AreEqual(6, pieces.Count);
            Assert.AreEqual(936f, pieces.Sum(piece => piece.size.x * piece.size.y * piece.size.z), .01f, "The region less the box");
            for (int a = 0; a < pieces.Count; a++)
            {
                Assert.AreEqual(0f, ProbeSceneStructure.ShareIn(pieces[a], hole), "Nothing of the box is left");
                for (int b = a + 1; b < pieces.Count; b++)
                    Assert.AreEqual(0f, ProbeSceneStructure.ShareIn(pieces[a], pieces[b]), "The pieces do not overlap");
            }
            Assert.AreEqual(1, ProbeAreaScope.Outside(region, new[] { new Bounds(new Vector3(50f, 0f, 0f), Vector3.one) }).Count, "A box apart cuts nothing");
            Assert.IsEmpty(ProbeAreaScope.Outside(hole, new[] { region }), "A region inside a box: nothing left");
        }

        [Test]
        public void EnabledVolumeWithoutBoundsIsNotTheWholeScene()
        {
            var set = new ProbeAreaSet();
            var area = new ProbeArea { kind = ProbeAreaKind.Volume };
            set.areas.Add(area);
            var scope = set.Resolve(SceneManager.GetActiveScene());
            Assert.IsTrue(scope.HasVolume);
            Assert.IsFalse(scope.IsEmpty);
            Assert.IsFalse(scope.InVolume(Vector3.zero));
            area.enabled = false;
            Assert.IsTrue(set.Resolve(SceneManager.GetActiveScene()).InVolume(Vector3.zero));
        }

        [Test]
        public void VolumeObjectWithoutGeometryDoesNotExpandToWholeScene()
        {
            var marker = Track(new GameObject("Unbounded_VolumeAreaTest"));
            var set = new ProbeAreaSet();
            var area = new ProbeArea { kind = ProbeAreaKind.Volume };
            area.objects.Add(ProbeAreaSet.Reference(marker.transform));
            set.areas.Add(area);

            var scope = set.Resolve(marker.scene);
            Assert.IsTrue(scope.Volumes.Contains(marker.transform));
            Assert.IsEmpty(scope.VolumeBoxes);
            Assert.IsTrue(scope.HasVolume);
            Assert.IsFalse(scope.InVolume(Vector3.zero));
        }

        // The words the calculation is refused with name the area, and are there only while the volume holds nothing.
        [Test]
        public void AVolumeWithoutBoundsSaysWhichAreaItIs()
        {
            var marker = Track(new GameObject("Marker_VolumeProblemTest"));
            var set = new ProbeAreaSet();
            var area = new ProbeArea { name = "MLP Group 0", kind = ProbeAreaKind.Volume };
            area.objects.Add(ProbeAreaSet.Reference(marker.transform));
            set.areas.Add(area);

            var scope = set.Resolve(marker.scene);
            Assert.That(scope.VolumeProblem, Does.Contain("\"MLP Group 0\" has no bounds").And.Contain("Add Box"));
            Assert.AreEqual(scope.VolumeProblem, scope.Copy().VolumeProblem, "A copy of the scope says the same");
            var error = Assert.Throws<ProbeSceneException>(() =>
                ProbeOutdoorScope.Read(Ground(new Vector3(5600f, 0f, 5600f)).scene, new ProbeSceneRules().WithAreas(scope), null, new ProbeOutdoorSettings()));
            Assert.AreEqual(scope.VolumeProblem, error.Message);

            set.areas.Add(new ProbeArea { name = "Second", kind = ProbeAreaKind.Volume });
            Assert.That(set.Resolve(marker.scene).VolumeProblem, Does.Contain("\"MLP Group 0\", \"Second\" have no bounds"));

            area.boxes.Add(new ProbeAreaBox { center = Vector3.zero, size = Vector3.one });
            Assert.IsNull(set.Resolve(marker.scene).VolumeProblem, "One box is enough");
            Assert.IsNull(new ProbeAreaScope().VolumeProblem, "No volume at all");
        }

        // Magic Light Probes' group as it stands in a scene: an empty object, a cube with its renderer off and no collider scaled
        // to the volume, and under that parts with sizes in metres and nothing to draw, which are no part of the box.
        [TestCase(true)]
        [TestCase(false)]
        public void AVolumeTakesTheCubeWithItsRendererOff(bool objectOn)
        {
            var group = Track(new GameObject("MLP Group 0"));
            group.transform.position = new Vector3(-40.5f, 19.5f, -111f);
            Assert.IsFalse(ProbeAreaSet.VolumeBox(group.transform, out _), "An empty object");

            var volume = Track(GameObject.CreatePrimitive(PrimitiveType.Cube));
            volume.name = "MLP Group 0 Volume (Outdoor)";
            Object.DestroyImmediate(volume.GetComponent<BoxCollider>());
            volume.GetComponent<MeshRenderer>().enabled = false;
            volume.transform.SetParent(group.transform, false);
            volume.transform.localScale = new Vector3(209f, 55f, 360f);
            var part = new GameObject("Volume Part 1");
            part.transform.SetParent(volume.transform, false);
            part.transform.localScale = new Vector3(20f, 20f, 20f);
            volume.SetActive(objectOn);

            Assert.IsTrue(ProbeAreaSet.VolumeBox(group.transform, out var box));
            AreClose(new Vector3(-145f, -8f, -291f), box.min);
            AreClose(new Vector3(64f, 47f, 69f), box.max);
        }

        // A collider switched off and a reflection probe's box mark a place too.
        [Test]
        public void AVolumeTakesTheBoxAnObjectMarksWithoutGeometry()
        {
            var trigger = Track(new GameObject("Off_VolumeMarksTest"));
            trigger.transform.position = new Vector3(0f, 1f, 0f);
            trigger.transform.localScale = new Vector3(2f, 1f, 1f);
            var collider = trigger.AddComponent<BoxCollider>();
            collider.size = new Vector3(3f, 2f, 5f);
            collider.enabled = false;
            Assert.IsTrue(ProbeAreaSet.VolumeBox(trigger.transform, out var box));
            AreClose(new Vector3(-3f, 0f, -2.5f), box.min);
            AreClose(new Vector3(3f, 2f, 2.5f), box.max);

            var reflection = Track(new GameObject("Reflection_VolumeMarksTest"));
            reflection.AddComponent<ReflectionProbe>().size = new Vector3(6f, 3f, 8f);
            Assert.IsTrue(ProbeAreaSet.VolumeBox(reflection.transform, out box));
            AreClose(new Vector3(6f, 3f, 8f), box.size);
        }

        // A box with no height holds nothing: a flat mesh, on or off, is no volume. Nor is a probe group, whose probes hang over
        // the floor: a box around them would leave the ground out.
        [Test]
        public void AFlatObjectOrAProbeGroupGivesNoVolume()
        {
            var floor = Track(GameObject.CreatePrimitive(PrimitiveType.Quad));
            floor.transform.rotation = Quaternion.Euler(90f, 30f, 0f);
            Object.DestroyImmediate(floor.GetComponent<Collider>());
            Assert.IsFalse(ProbeAreaSet.VolumeBox(floor.transform, out _), "A flat mesh");
            floor.GetComponent<MeshRenderer>().enabled = false;
            Assert.IsFalse(ProbeAreaSet.VolumeBox(floor.transform, out _), "A flat mesh switched off");

            var probes = Track(new GameObject("Probes_VolumeMarksTest"));
            probes.AddComponent<LightProbeGroup>().probePositions = new[] { new Vector3(-2f, .5f, -3f), new Vector3(2f, 2.5f, 3f) };
            Assert.IsFalse(ProbeAreaSet.VolumeBox(probes.transform, out _), "A probe group");
        }

        // Geometry that is on is the object's box alone: a marker beside it adds nothing.
        [Test]
        public void AVolumeObjectsGeometryComesBeforeItsMarks()
        {
            var cube = Track(GameObject.CreatePrimitive(PrimitiveType.Cube));
            cube.AddComponent<ReflectionProbe>().size = Vector3.one * 40f;
            Physics.SyncTransforms();
            Assert.IsTrue(ProbeAreaSet.VolumeBox(cube.transform, out var box));
            AreClose(Vector3.one, box.size);
        }

        private static void AreClose(Vector3 expected, Vector3 actual) =>
            Assert.Less(Vector3.Distance(expected, actual), .01f, $"expected {expected}, was {actual}");

        private GameObject Ground(Vector3 at)
        {
            var ground = Track(GameObject.CreatePrimitive(PrimitiveType.Cube));
            ground.transform.position = at;
            ground.transform.localScale = new Vector3(40f, 1f, 40f);
            Physics.SyncTransforms();
            return ground;
        }

        // A room of more renderers than one step boxes is read in several steps, and its box is the one around them all; a part
        // that is its shell gives the box alone.
        [Test]
        public void ARoomOfManyRenderersIsBoxedInSeveralSteps()
        {
            var room = Track(new GameObject("Area_ManyRenderersTest"));
            room.transform.position = new Vector3(6700f, 0f, 6700f);
            var cube = Track(GameObject.CreatePrimitive(PrimitiveType.Cube)).GetComponent<MeshFilter>().sharedMesh;
            const int count = 600;
            for (int i = 0; i < count; i++)
            {
                var part = new GameObject("Part");
                part.transform.SetParent(room.transform, false);
                part.transform.localPosition = new Vector3(i * .1f, 0f, 0f);
                part.AddComponent<MeshFilter>().sharedMesh = cube;
                part.AddComponent<MeshRenderer>();
            }
            var rules = new ProbeSceneRules();
            List<(Transform zone, Bounds bounds)> read = null;
            int steps = 0;
            using (var reading = ProbeSceneCapture.ZoneBoxesSteps(room.scene, rules, boxes => read = boxes))
                while (reading.MoveNext())
                    // The first half is the walk over the scene for its rooms.
                    if (reading.Current > .5f)
                        steps++;
            Assert.GreaterOrEqual(steps, count / 256, "One step for all of them held the editor");
            var box = read.Single(entry => entry.zone == room.transform).bounds;
            AreClose(new Vector3(6699.5f, -.5f, 6699.5f), box.min);
            AreClose(new Vector3(6760.4f, .5f, 6700.5f), box.max);
            Assert.AreEqual(box, ProbeSceneCapture.ZoneBoxes(room.scene, rules).Single(entry => entry.zone == room.transform).bounds);
        }

        // A Volume area gives its boxes and the boxes around its objects.
        [Test]
        public void AVolumeAreaTakesItsBoxesAndTheBoxesAroundItsObjects()
        {
            var building = Track(GameObject.CreatePrimitive(PrimitiveType.Cube));
            building.name = "Building_VolumeAreaTest";
            building.transform.position = new Vector3(6000f, 0f, 6000f);
            building.transform.localScale = new Vector3(8f, 2f, 8f);
            Physics.SyncTransforms();
            var scene = building.scene;
            var set = new ProbeAreaSet { scenePath = scene.path };
            set.areas.Add(new ProbeArea
            {
                name = "Level", kind = ProbeAreaKind.Volume,
                objects = new List<ProbeAreaObject> { ProbeAreaSet.Reference(building.transform) },
                boxes = new List<ProbeAreaBox> { new ProbeAreaBox { center = new Vector3(6100f, 0f, 6000f), size = new Vector3(10f, 6f, 10f) } },
            });

            var scope = set.Resolve(scene);

            Assert.IsTrue(scope.Volumes.Contains(building.transform));
            Assert.AreEqual(2, scope.VolumeBoxes.Count);
            Assert.IsTrue(scope.InVolume(new Vector3(6100f, 0f, 6000f)), "The box drawn by hand");
            Assert.IsTrue(scope.InVolume(new Vector3(6003f, .5f, 6003f)), "The box around the object");
            Assert.IsFalse(scope.InVolume(new Vector3(6050f, 0f, 6000f)), "Between the two");
            Assert.IsFalse(scope.IsExcluded(building.transform), "The volume's object is still read");
        }

        // A room whose middle stands outside the volume is not one of the scene's rooms.
        [Test]
        public void ARoomOutsideTheVolumeIsNotListed()
        {
            var inside = Track(GameObject.CreatePrimitive(PrimitiveType.Cube));
            inside.name = "Area_InVolumeAreaTest";
            inside.transform.position = new Vector3(6200f, 0f, 6000f);
            var outside = Track(GameObject.CreatePrimitive(PrimitiveType.Cube));
            outside.name = "Area_OutVolumeAreaTest";
            outside.transform.position = new Vector3(6300f, 0f, 6000f);
            var scene = inside.scene;
            var mine = new[] { inside.transform, outside.transform };

            var all = ProbeSceneCapture.ZoneBoxes(scene, new ProbeSceneRules()).Select(zone => zone.zone).Where(zone => mine.Contains(zone));
            CollectionAssert.AreEquivalent(mine, all, "No volume: both");

            var areas = new ProbeAreaScope();
            areas.VolumeBoxes.Add(new Bounds(inside.transform.position, new Vector3(20f, 20f, 20f)));
            var within = ProbeSceneCapture.ZoneBoxes(scene, new ProbeSceneRules().WithAreas(areas)).Select(zone => zone.zone).Where(zone => mine.Contains(zone));
            CollectionAssert.AreEqual(new[] { inside.transform }, within);
        }

        [Test]
        public void OutsideCentredRoomStillClosesItsIntersectionWithTheVolume()
        {
            var room = Track(GameObject.CreatePrimitive(PrimitiveType.Cube));
            room.name = "Area_OverlappingVolumeTest";
            room.transform.position = new Vector3(6500f, 0f, 6500f);
            room.transform.localScale = new Vector3(10f, 4f, 10f);
            var ground = Track(GameObject.CreatePrimitive(PrimitiveType.Cube));
            ground.name = "Ground_OverlappingVolumeTest";
            ground.transform.position = new Vector3(6504f, -3f, 6500f);
            ground.transform.localScale = new Vector3(20f, 1f, 20f);
            Physics.SyncTransforms();
            var areas = new ProbeAreaScope();
            areas.VolumeBoxes.Add(new Bounds(new Vector3(6505f, 0f, 6500f), new Vector3(4f, 10f, 6f)));
            var rules = new ProbeSceneRules().WithAreas(areas);
            Assert.IsFalse(ProbeSceneCapture.ZoneBoxes(room.scene, rules).Any(zone => zone.zone == room.transform));
            var outside = ProbeOutdoorScope.Read(room.scene, rules, null, new ProbeOutdoorSettings());
            CollectionAssert.Contains(outside.InteriorNames, room.name);
            Assert.IsTrue(outside.Excluded.Any(box => box.ContainsXZ(new Vector3(6504f, 0f, 6500f))));
        }

        [Test]
        public void AClippedRoomStillBlocksOpenSpaceWhenItsCentreIsOutsideTheVolume()
        {
            var room = Track(new GameObject("Area_ClippedRoomTest"));
            var shell = Track(new GameObject("StaticModules"));
            shell.transform.SetParent(room.transform, false);
            var floor = Track(GameObject.CreatePrimitive(PrimitiveType.Cube));
            floor.transform.SetParent(shell.transform, false);
            floor.transform.position = new Vector3(7005f, -.1f, 7005f);
            floor.transform.localScale = new Vector3(10f, .2f, 10f);
            var roof = Track(GameObject.CreatePrimitive(PrimitiveType.Cube));
            roof.transform.SetParent(shell.transform, false);
            roof.transform.position = new Vector3(7005f, 3.1f, 7005f);
            roof.transform.localScale = new Vector3(10f, .2f, 10f);
            var street = Track(GameObject.CreatePrimitive(PrimitiveType.Cube));
            street.transform.position = new Vector3(7011f, -.1f, 7005f);
            street.transform.localScale = new Vector3(2f, .2f, 10f);
            Physics.SyncTransforms();
            var areas = new ProbeAreaScope();
            areas.VolumeBoxes.Add(new Bounds(new Vector3(7010f, 1.5f, 7005f), new Vector3(4f, 4f, 10f)));
            var rules = new ProbeSceneRules().WithAreas(areas);
            var scene = room.scene;
            var navMesh = Square(new Vector3(7008f, 0f, 7001f), 4f).ToList();

            Assert.IsFalse(ProbeSceneCapture.ZoneBoxes(scene, rules).Any(zone => zone.zone == room.transform), "The room is not selected for interior calculation");
            var scope = ProbeOutdoorScope.Read(scene, rules, null, new ProbeOutdoorSettings(), navMesh, "test ground");
            var inside = new Vector3(7009f, .5f, 7003f);
            Assert.IsTrue(scope.Interiors.Any(box => box.Contains(inside)),
                "The intersecting part of the room remains an interior");
            Assert.AreEqual(1, scope.Volume.Count);

            var colliders = ProbeColliderCapture.Capture(scene, scope.Region, rules);
            var geometry = new ProbeGeometryIndex(colliders.Triangles, System.Threading.CancellationToken.None);
            var surface = ProbeOutdoorSurface.Build(geometry, new ProbeBox(scope.Region.min, scope.Region.max), navMesh, scope.Interiors,
                new ProbeOutdoorSettings(), System.Threading.CancellationToken.None, scope.Excluded, scope.Volume);
            surface.MarkCover(geometry, new ProbeOutdoorSettings(), System.Threading.CancellationToken.None);
            int span = surface.SpanAt(inside, 1f);
            Assert.GreaterOrEqual(span, 0, "The roofed room has ground to classify");
            Assert.IsTrue(surface.Spans[span].interior);
            Assert.IsFalse(ProbeOutdoorSurface.Open(surface.Spans[span]), "Open Space must not place street probes inside this room");
        }

        // The open space ends at the volume's sides, and what its region still holds outside the volume's boxes is closed.
        [Test]
        public void TheOpenSpaceIsCutToTheVolume()
        {
            var ground = Track(GameObject.CreatePrimitive(PrimitiveType.Cube));
            ground.name = "Ground_VolumeAreaTest";
            ground.transform.position = new Vector3(5400f, 0f, 5000f);
            ground.transform.localScale = new Vector3(40f, 1f, 40f);
            Physics.SyncTransforms();
            var areas = new ProbeAreaScope();
            areas.VolumeBoxes.Add(new Bounds(new Vector3(5400f, 0f, 5000f), new Vector3(20f, 20f, 20f)));

            var one = ProbeOutdoorScope.Read(ground.scene, new ProbeSceneRules().WithAreas(areas), null, new ProbeOutdoorSettings());
            Assert.AreEqual(5390f, one.Region.min.x, .01f);
            Assert.AreEqual(5410f, one.Region.max.x, .01f);
            StringAssert.EndsWith("within the calculation's volume", one.From);
            CollectionAssert.DoesNotContain(one.InteriorNames, "outside the calculation's volume", "One box: the region is the box's part of the ground");

            // Two boxes corner to corner: the region is the box around both, and the two corners neither takes are closed.
            areas.VolumeBoxes.Clear();
            areas.VolumeBoxes.Add(new Bounds(new Vector3(5395f, 0f, 4995f), new Vector3(10f, 20f, 10f)));
            areas.VolumeBoxes.Add(new Bounds(new Vector3(5405f, 0f, 5005f), new Vector3(10f, 20f, 10f)));
            var two = ProbeOutdoorScope.Read(ground.scene, new ProbeSceneRules().WithAreas(areas), null, new ProbeOutdoorSettings());
            Assert.AreEqual(5390f, two.Region.min.x, .01f);
            Assert.AreEqual(5010f, two.Region.max.z, .01f);
            CollectionAssert.Contains(two.InteriorNames, "outside the calculation's volume");
            Assert.AreEqual(two.InteriorNames.Count(name => name == "outside the calculation's volume"), two.Excluded.Count, "Closed: no probe there");

            areas.VolumeBoxes.Clear();
            areas.VolumeBoxes.Add(new Bounds(new Vector3(9000f, 0f, 9000f), Vector3.one));
            var error = Assert.Throws<ProbeSceneException>(() =>
                ProbeOutdoorScope.Read(ground.scene, new ProbeSceneRules().WithAreas(areas), null, new ProbeOutdoorSettings()));
            StringAssert.Contains("volume", error.Message);
        }

        private static IEnumerable<ProbeTriangle> Square(Vector3 corner, float size)
        {
            Vector3 a = corner, b = corner + new Vector3(0f, 0f, size), c = corner + new Vector3(size, 0f, size), d = corner + new Vector3(size, 0f, 0f);
            yield return new ProbeTriangle(a, b, c, Vector3.up, 0, false);
            yield return new ProbeTriangle(a, c, d, Vector3.up, 0, false);
        }

        private T Track<T>(T created) where T : Object
        {
            _created.Add(created);
            return created;
        }
    }
}
