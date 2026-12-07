using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.UnityMeshLab.Tests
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

            var error = Assert.Throws<System.InvalidOperationException>(() =>
                ProbeOutdoorScope.Read(ground.scene, rules, null, new ProbeOutdoorSettings()));
            StringAssert.Contains("Exclude wins", error.Message);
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
            var groups = ProbeGroupsOverview.Read(a.gameObject.scene, new List<(string, Bounds)>()).Where(info => info.path.EndsWith("_AreaTest")).ToList();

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
