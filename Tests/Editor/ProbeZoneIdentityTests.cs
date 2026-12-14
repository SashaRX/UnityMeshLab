using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    // Two buildings that each hold rooms of the same names (Area_A, Area_B), as a level's buildings repeat a module's rooms;
    // beside them a room whose name is its own, a yard under the open ground and an empty room marker.
    public sealed class ProbeZoneIdentityTests
    {
        private static readonly Matrix4x4 West = Matrix4x4.Translate(new Vector3(8000f, 7000f, 7000f));
        private static readonly Matrix4x4 East = Matrix4x4.Translate(new Vector3(8020f, 7000f, 7000f));

        private readonly List<Object> _created = new List<Object>();
        private Material _material;

        [SetUp]
        public void SetUp()
        {
            _material = Track(new Material(Shader.Find("Hidden/Internal-Colored")) { name = "M_Plaster", renderQueue = 2000 });
        }

        [TearDown]
        public void TearDown()
        {
            foreach (var created in _created.Where(created => created != null))
                Object.DestroyImmediate(created);
            _created.Clear();
        }

        [Test]
        public void EachRoomOfASharedNameIsListedWithItsOwnBox()
        {
            var scene = SpawnLevel();

            var zones = ProbeSceneCapture.Zones(scene, new ProbeSceneRules());

            foreach (string building in new[] { "Building_West", "Building_East" })
            {
                Assert.IsTrue(zones.ContainsKey(building + "/Area_A"), building + "/Area_A");
                Assert.IsTrue(zones.ContainsKey(building + "/Area_B"), building + "/Area_B");
            }
            // A name two rooms share is not a room of its own.
            Assert.IsFalse(zones.ContainsKey("Area_A"));
            Assert.IsFalse(zones.ContainsKey("Area_B"));
            // A room whose name is its own keeps it.
            Assert.IsTrue(zones.ContainsKey("Area_Solo"));
            // The yard is open ground and the marker has nothing to measure: neither is a room.
            Assert.IsFalse(zones.Keys.Any(key => key.EndsWith("Area_Yard")));
            Assert.IsFalse(zones.Keys.Any(key => key.EndsWith("Area_Empty")));
            Assert.AreEqual(20f, zones["Building_East/Area_A"].center.x - zones["Building_West/Area_A"].center.x, .01f);
        }

        [TestCase("Building_West", "Area_A")]
        [TestCase("Building_East", "Area_A")]
        [TestCase("Building_East", "Area_A #2")]
        public void EachRoomOfASharedNameIsCalculatedAlone(string building, string name)
        {
            var scene = SpawnLevel();
            string other = building == "Building_West" ? "Building_East" : "Building_West";
            GameObject.Find(building).transform.Find("Area_A").name = name;
            GameObject.Find(other).transform.Find("Area_A").name = name;
            var zones = ProbeSceneCapture.Zones(scene, new ProbeSceneRules());
            string key = building + "/" + name;

            using (var run = new ProbeRun(scene, new ProbeSceneRules(), Settings(), new[] { key }, Lightmapping.Tetrahedralize))
            {
                Pump(run);

                Assert.IsNull(run.Error, run.Error);
                var result = run.Result;
                Assert.IsNotNull(result);
                var accepted = result.Accepted.ToList();
                Assert.IsNotEmpty(accepted);
                var own = zones[key];
                own.Expand(ProbeDraft.NeighbourReach * 2f);
                var theirs = zones[other + "/" + name];
                theirs.Expand(ProbeDraft.NeighbourReach * 2f);
                Assert.IsTrue(accepted.All(candidate => own.Contains(candidate.position)), "a probe away from the room asked for");
                Assert.IsFalse(accepted.Any(candidate => theirs.Contains(candidate.position)), "a probe in the other building");
                // Every probe is filed under a room of this building, by its key.
                Assert.IsTrue(accepted.All(candidate => candidate.zone != null && candidate.zone.StartsWith(building + "/")),
                    string.Join(", ", accepted.Select(candidate => candidate.zone).Distinct()));
                Assert.IsTrue(result.Analysis.Zones.Any(zone => zone.name == key && zone.selected));
            }
        }

        [Test]
        public void ARoomKeepsItsKeyWhileItsNamesakeIsSwitchedOffOrHasNoMeshes()
        {
            var scene = SpawnLevel();
            var west = GameObject.Find("Building_West").transform.Find("Area_A").gameObject;

            west.SetActive(false);
            var zones = ProbeSceneCapture.Zones(scene, new ProbeSceneRules());
            west.SetActive(true);

            Assert.IsTrue(zones.ContainsKey("Building_East/Area_A"), "the switched-off room still counts as a namesake");
            Assert.IsFalse(zones.ContainsKey("Building_West/Area_A"), "a switched-off room is not measured");
            // An empty marker named like a room makes that name shared too.
            var solo = GameObject.Find("Area_Solo").transform;
            Track(new GameObject("Area_Solo"));
            var soloKey = new ProbeSceneRules().ForScene(scene).KeyOf(solo);
            Assert.AreNotEqual("Area_Solo", soloKey, "the bare root name also refers to the empty marker in old drafts");
            Assert.IsTrue(ProbeSceneCapture.Zones(scene, new ProbeSceneRules()).ContainsKey(soloKey));
        }

        [Test]
        public void KeysAreNamesUnlessShared()
        {
            var a = Track(new GameObject("Area_Kitchen")).transform;
            var b = Track(new GameObject("Hall")).transform;
            var c = new GameObject("Area_Kitchen").transform;
            c.SetParent(b, false);
            var d = new GameObject("Area_Kitchen").transform;
            d.SetParent(b, false);
            var e = Track(new GameObject("Area_Bath")).transform;

            var keys = ProbeZoneKeys.Of(new[] { a, c, d, e });

            Assert.AreNotEqual("Area_Kitchen", keys[a], "the shared bare name must remain available for migration");
            Assert.AreEqual("Hall/Area_Kitchen", keys[c]);
            Assert.AreEqual("Hall/Area_Kitchen #2", keys[d]);
            Assert.AreEqual("Area_Bath", keys[e]);
            Assert.AreEqual("Area_Kitchen", keys.NameOf("Hall/Area_Kitchen #2"));
            Assert.AreEqual("Area_Bath", keys.NameOf("Area_Bath"));
            Assert.AreEqual("Area_Kitchen", keys.NameOf(keys[a]));
            var boxes = new Dictionary<string, Bounds> { [keys[a]] = RoomBox(0), [keys[c]] = RoomBox(10), [keys[d]] = RoomBox(20) };
            Assert.AreEqual(keys[a], keys.Resolve(a.name, Vector3.zero, boxes));
            Assert.AreEqual(keys[c], keys.Resolve(a.name, Vector3.right * 10, boxes));
            Assert.AreEqual(keys[d], keys.Resolve(keys[d], Vector3.zero, boxes));
            Assert.IsNull(keys.Resolve("Area_Bathroom", Vector3.zero, boxes));
        }

        [Test]
        public void LiteralNumericNameMigratesOnlyToRoomsWithThatExactName()
        {
            var west = Track(new GameObject("West")).transform;
            var east = Track(new GameObject("East")).transform;
            var plain = Under(west, "Area_A");
            var w = Under(west, "Area_A #2");
            var e = Under(east, "Area_A #2");
            var solo = Under(east, "Area_Solo #02");
            var keys = ProbeZoneKeys.Of(new[] { plain, w, e, solo });
            var boxes = new Dictionary<string, Bounds>
            {
                [keys[plain]] = RoomBox(0), [keys[w]] = RoomBox(0), [keys[e]] = RoomBox(20), [keys[solo]] = RoomBox(40),
            };
            Assert.AreEqual("Area_A", keys[plain]);
            Assert.AreEqual("West/Area_A #2", keys[w]);
            Assert.AreEqual("East/Area_A #2", keys[e]);
            Assert.AreEqual("Area_Solo #02", keys[solo]);
            Assert.AreEqual(w.name, keys.NameOf(keys[w]));
            Assert.AreEqual(solo.name, keys.NameOf(keys[solo]));

            var draft = Track(ProbeDraft.Create(""));
            draft.probes.Add(Entry(w.name, boxes[keys[w]].center));
            draft.probes.Add(Entry(e.name, boxes[keys[e]].center));
            draft.probes.Add(Entry(solo.name, boxes[keys[solo]].center));
            Assert.AreEqual(2, draft.RebindZones(keys, boxes, out int undecided));
            Assert.Zero(undecided);
            CollectionAssert.AreEqual(new[] { keys[w], keys[e], keys[solo] }, draft.probes.Select(probe => probe.zone));
            Assert.IsFalse(ProbeDraft.NeedsRebind(draft.probes, keys));

            var ticks = new List<string> { w.name, keys[e], solo.name };
            keys.RebindTicks(ticks);
            keys.RebindTicks(ticks);
            CollectionAssert.AreEquivalent(new[] { keys[w], keys[e], keys[solo] }, ticks);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void DuplicatePathsAndLiteralSuffixesHaveDistinctKeys(bool literalFirst)
        {
            var hall = Track(new GameObject("Hall")).transform;
            var plain = new[] { Under(hall, "Area_A"), Under(hall, "Area_A") };
            var literal = new[] { Under(hall, "Area_A #2"), Under(hall, "Area_A #2") };
            var objects = (literalFirst ? literal.Concat(plain) : plain.Concat(literal)).ToList();
            var keys = ProbeZoneKeys.Of(objects);
            Assert.AreEqual(4, objects.Select(room => keys[room]).Distinct().Count());
            Assert.AreEqual("Hall/Area_A", keys[plain[0]]);
            Assert.AreEqual("Hall/Area_A #2 #2", keys[literal[1]]);
            Assert.IsFalse(keys.IsKey("Hall/Area_A #2"), "a shared old key must never identify one of its owners by itself");
            foreach (var room in objects)
                Assert.AreEqual(room.name, keys.NameOf(keys[room]));

            // A real object may already use a proposed replacement string.
            var reserved = Track(new GameObject(keys[plain[1]])).transform;
            objects.Add(reserved);
            var rebuilt = ProbeZoneKeys.Of(objects);
            Assert.AreEqual(5, objects.Select(room => rebuilt[room]).Distinct().Count());
            Assert.AreEqual(reserved.name, rebuilt[reserved]);
        }

        // The real scene's run: 78 named rooms ticked, 14 of the 15 rooms found in the geometry never ticked, so never calculated.
        // A room the list shows for the first time comes ticked; a room the user unticked stays unticked, the next read too.
        [Test]
        public void ARoomTheListShowsForTheFirstTimeIsTickedAndAnUntickStays()
        {
            var ticks = new List<string> { "Area_A" };
            var seen = new List<string>();
            Assert.IsTrue(ProbeZoneKeys.TickNew(ticks, seen, new[] { "Area_A", "Area_B", "Cafe" }));
            CollectionAssert.AreEquivalent(new[] { "Area_A", "Area_B", "Cafe" }, ticks);
            CollectionAssert.AreEquivalent(new[] { "Area_A", "Area_B", "Cafe" }, seen);

            ticks.Remove("Cafe");
            Assert.IsFalse(ProbeZoneKeys.TickNew(ticks, seen, new[] { "Area_A", "Area_B", "Cafe" }), "an untick is the user's");
            CollectionAssert.DoesNotContain(ticks, "Cafe");

            Assert.IsTrue(ProbeZoneKeys.TickNew(ticks, seen, new[] { "Area_A", "Area_B", "Cafe", "Garage" }), "a room found later");
            CollectionAssert.AreEquivalent(new[] { "Area_A", "Area_B", "Garage" }, ticks);

            ticks.Clear();
            Assert.IsFalse(ProbeZoneKeys.TickNew(ticks, seen, new[] { "Area_A", "Area_B", "Cafe", "Garage" }), "None unticks every room for good");
            CollectionAssert.IsEmpty(ticks);
        }

        [Test]
        public void CollidingOldPathRebindsByPlaceAndSurvivesAnAmbiguousPartialTake()
        {
            var hall = Track(new GameObject("Hall")).transform;
            var rooms = new[] { Under(hall, "Area_A"), Under(hall, "Area_A"), Under(hall, "Area_A #2"), Under(hall, "Area_A #2") };
            var keys = ProbeZoneKeys.Of(rooms);
            var boxes = rooms.Select((room, i) => (key: keys[room], box: RoomBox(i * 10))).ToDictionary(pair => pair.key, pair => pair.box);
            const string old = "Hall/Area_A #2";
            string plain = keys[rooms[1]], literal = keys[rooms[2]];
            var draft = Track(ProbeDraft.Create(""));
            draft.probes.Add(Entry(old, boxes[plain].center));
            draft.probes.Add(Entry(old, boxes[literal].center));
            draft.probes.Add(Entry(old, Vector3.right * 15));
            Assert.IsTrue(ProbeDraft.NeedsRebind(draft.probes, keys));
            Assert.AreEqual(2, draft.RebindZones(keys, boxes, out int undecided));
            Assert.AreEqual(1, undecided);
            CollectionAssert.AreEqual(new[] { plain, literal, old }, draft.probes.Select(probe => probe.zone));
            Assert.Zero(draft.RebindZones(keys, boxes, out undecided));
            Assert.AreEqual(1, undecided);
            var ticks = new List<string> { old, literal };
            keys.RebindTicks(ticks);
            CollectionAssert.AreEqual(new[] { old, literal }, ticks);
            Assert.IsFalse(keys.IsKey(ticks[0]));

            boxes.Remove(literal);
            Assert.IsNull(keys.Resolve(old, boxes[plain].center, boxes), "one owner has no measurable box");
            boxes[literal] = boxes[plain] = RoomBox(15);
            var neighbour = draft.probes[1];
            neighbour.position = boxes[plain].center;
            var unresolved = draft.probes[2];
            draft.probes[0].position = boxes[plain].center;
            string Resolve(string stored, Vector3 at) => keys.Resolve(stored, at, boxes);
            var rows = ProbeRoomEntry.Index(rooms.Select(room => (keys[room], room, boxes[keys[room]], keys[room])), Resolve);
            Assert.IsFalse(rows[plain].Holds(old, unresolved.position));
            Assert.IsFalse(rows[literal].Holds(old, unresolved.position));
            var next = new ProbeCandidate { zone = plain, position = boxes[plain].center + Vector3.right, status = ProbeCandidateStatus.Accepted };
            Assert.AreEqual(1, draft.TakeResult(new[] { next }, rooms: new[] { (room: plain, box: (ProbeTurnedBox)boxes[plain]) }, resolveZone: Resolve));
            Assert.AreEqual(1, draft.TakeResult(new[] { next }, rooms: new[] { (room: plain, box: (ProbeTurnedBox)boxes[plain]) }, resolveZone: Resolve));
            Assert.AreEqual(3, draft.probes.Count);
            CollectionAssert.Contains(draft.probes, neighbour);
            CollectionAssert.Contains(draft.probes, unresolved);
            Assert.AreEqual(plain, draft.probes.Single(probe => probe.position == next.position).zone);
        }

        [Test]
        public void MissingQualifiedPathKeepsBothNumericInterpretations()
        {
            var hall = Track(new GameObject("NewHall")).transform;
            var plain = Under(hall, "Area_A");
            var literal = Under(hall, "Area_A #2");
            var keys = ProbeZoneKeys.Of(new[] { plain, literal });
            var boxes = new Dictionary<string, Bounds> { [keys[plain]] = RoomBox(0), [keys[literal]] = RoomBox(10) };
            const string old = "OldHall/Area_A #2";
            Assert.AreEqual(keys[literal], keys.Resolve(old, Vector3.right * 10, boxes));
            Assert.IsNull(keys.Resolve(old, Vector3.right * 5, boxes));
            var ticks = new List<string> { old };
            keys.RebindTicks(ticks);
            CollectionAssert.AreEqual(new[] { old }, ticks);
        }

        [Test]
        public void SavedLiteralNameMigratesOnceAndKeepsTheOriginalFile()
        {
            var west = Track(new GameObject("West")).transform;
            var east = Track(new GameObject("East")).transform;
            var w = Under(west, "Area_A #2");
            var e = Under(east, "Area_A #2");
            var keys = ProbeZoneKeys.Of(new[] { w, e });
            var boxes = new Dictionary<string, Bounds> { [keys[w]] = RoomBox(0), [keys[e]] = RoomBox(10) };
            const string scenePath = "Assets/Test.unity";
            string folder = Path.Combine(Path.GetTempPath(), "MeshLabRoomKeys_" + System.Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                // Whole vectors: JsonUtility leaves a missing field of a list's element as whatever was in memory.
                const string json = @"{""probes"":[{""position"":{""x"":10,""y"":0,""z"":0},""zone"":""Area_A #2"",""pinned"":true}],""deleted"":[{""x"":3,""y"":0,""z"":0}],""takenResultId"":""prior""}";
                File.WriteAllText(ProbeDraft.PathFor(folder, scenePath), json);
                var draft = Track(ProbeDraft.Load(folder, scenePath));
                string backup = draft.KeepCopy(folder, ".before-room-keys");
                Assert.AreEqual(1, draft.RebindZones(keys, boxes, out int undecided));
                Assert.Zero(undecided);
                draft.Save(folder);

                var loaded = Track(ProbeDraft.Load(folder, scenePath));
                Assert.AreEqual(keys[e], loaded.probes.Single().zone);
                Assert.IsTrue(loaded.probes[0].pinned);
                Assert.AreEqual(Vector3.right * 10, loaded.probes[0].position);
                CollectionAssert.AreEqual(new[] { Vector3.right * 3 }, loaded.deleted);
                Assert.AreEqual("prior", loaded.takenResultId);
                Assert.IsFalse(ProbeDraft.NeedsRebind(loaded.probes, keys));
                loaded.KeepCopy(folder, ".before-room-keys");
                Assert.AreEqual(json, File.ReadAllText(backup));
            }
            finally
            {
                Directory.Delete(folder, true);
            }
        }

        private static Bounds RoomBox(float x) => new Bounds(Vector3.right * x, Vector3.one * 2);

        // A draft written before rooms had keys: its probes name their rooms. Each goes to the room of that name whose box
        // holds it; one between the two buildings stays as it was and is counted.
        [Test]
        public void AnEarlierDraftIsFiledUnderTheRoomsByPlace()
        {
            var rooms = Rooms(out var keys);
            var draft = Track(ProbeDraft.Create("Assets/Scenes/Level.unity"));
            var westAt = rooms["Building_West/Area_A"].center;
            var eastAt = rooms["Building_East/Area_A"].center;
            // Past the door, a little outside the box.
            var doorAt = rooms["Building_East/Area_A"].max + new Vector3(0f, -1f, .3f);
            var between = (westAt + eastAt) * .5f;
            draft.probes.Add(Entry("Area_A", westAt));
            draft.probes.Add(Entry("Area_A", eastAt));
            draft.probes.Add(Entry("Area_A", doorAt));
            draft.probes.Add(Entry("Area_A", between));
            draft.probes.Add(Entry("Area_Solo", rooms["Area_Solo"].center));
            draft.probes.Add(Entry(null, between));

            Assert.IsTrue(ProbeDraft.NeedsRebind(draft.probes, keys));
            int changed = draft.RebindZones(keys, rooms, out int undecided);

            Assert.AreEqual(3, changed);
            Assert.AreEqual(1, undecided);
            CollectionAssert.AreEqual(new[] { "Building_West/Area_A", "Building_East/Area_A", "Building_East/Area_A", "Area_A", "Area_Solo", null },
                draft.probes.Select(probe => probe.zone).ToList());
            // Run again: nothing more to do, the undecided probe stays undecided.
            Assert.AreEqual(0, draft.RebindZones(keys, rooms, out undecided));
            Assert.AreEqual(1, undecided);
        }

        // An outside probe of an earlier draft's window names the room it was made for by name: it is filed under that room's key
        // by the point it was made for, as its neighbour's probes are by their places.
        [Test]
        public void AnOutsideProbeOfAnEarlierDraftIsFiledUnderTheRoomItWasMadeFor()
        {
            var rooms = Rooms(out var keys);
            var east = rooms["Building_East/Area_A"];
            var draft = Track(ProbeDraft.Create("Assets/Scenes/Level.unity"));
            var outside = Entry(null, east.max + new Vector3(0f, -1f, 1.5f));
            outside.purpose = ProbeCandidatePurpose.WindowOutsideLow;
            outside.sourceRoom = "Area_A";
            outside.sourceRoomPoint = east.center;
            draft.probes.Add(outside);

            Assert.IsTrue(ProbeDraft.NeedsRebind(draft.probes, keys));
            Assert.AreEqual(1, draft.RebindZones(keys, rooms, out int undecided));
            Assert.AreEqual(0, undecided);
            Assert.AreEqual("Building_East/Area_A", outside.sourceRoom);
            Assert.IsFalse(ProbeDraft.NeedsRebind(draft.probes, keys));
        }

        // East's Area_A calculated alone into a draft whose probes still name their rooms: West keeps its probes, East's old ones
        // give way to the new ones, and no place gets two.
        [Test]
        public void ARoomCalculatedAloneReplacesOnlyItsOwnProbesInAnEarlierDraft()
        {
            var rooms = Rooms(out var keys);
            var west = rooms["Building_West/Area_A"];
            var east = rooms["Building_East/Area_A"];
            var draft = Track(ProbeDraft.Create("Assets/Scenes/Level.unity"));
            draft.probes.Add(Entry("Area_A", west.center));
            draft.probes.Add(Entry("Area_A", west.center + Vector3.right));
            draft.probes.Add(Entry("Area_A", east.center));
            draft.probes.Add(Entry("Area_A", east.center + Vector3.right));

            var result = new[]
            {
                new ProbeCandidate { position = east.center + Vector3.forward * .5f, zone = "Building_East/Area_A", status = ProbeCandidateStatus.Accepted },
                new ProbeCandidate { position = east.center + Vector3.back * .5f, zone = "Building_East/Area_A", status = ProbeCandidateStatus.Accepted },
            };
            int added = draft.TakeResult(result, rooms: new[] { (room: "Building_East/Area_A", box: (ProbeTurnedBox)east) },
                resolveZone: (stored, at) => keys.Resolve(stored, at, rooms));

            Assert.AreEqual(2, added);
            Assert.AreEqual(4, draft.probes.Count);
            Assert.AreEqual(2, draft.probes.Count(probe => west.Contains(probe.position)), "West's probes are kept");
            Assert.AreEqual(2, draft.probes.Count(probe => east.Contains(probe.position)));
            Assert.IsTrue(draft.probes.Where(probe => east.Contains(probe.position)).All(probe => probe.zone == "Building_East/Area_A"),
                "East's old probes gave way");
        }

        // Ticks saved by an earlier version name the rooms: a shared name ticked each room of the name, and so it ticks each key.
        [Test]
        public void TicksOfAnEarlierVersionTickEachRoomOfTheName()
        {
            var ticks = new List<string> { "Area_A", "Area_Solo", "Area_Gone", "Building_West/Area_B" };
            Rooms(out var keys);
            keys.RebindTicks(ticks);

            CollectionAssert.AreEquivalent(new[] { "Building_East/Area_A", "Building_West/Area_A", "Area_Solo", "Area_Gone", "Building_West/Area_B" }, ticks);
        }

        // Street and Exclude areas are kept on disk and found again in a scene read afresh, as after a restart: by the object's
        // identity, or by its path when the scene was never saved.
        [Test]
        public void StreetAndExcludeAreasAreFoundAgainFromDisk()
        {
            var scene = SpawnLevel();
            var yard = GameObject.Find("OutdoorArea");
            var east = GameObject.Find("Building_East");
            string folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "MeshLabZoneIdentity_" + System.Guid.NewGuid().ToString("N"));
            try
            {
                // An untitled test scene has no path of its own: the areas are kept under a made-up one.
                const string scenePath = "Assets/Scenes/ZoneIdentity.unity";
                var set = new ProbeAreaSet { scenePath = scenePath };
                set.areas.Add(new ProbeArea { name = "Yard", kind = ProbeAreaKind.Street, objects = new List<ProbeAreaObject> { ProbeAreaSet.Reference(yard.transform) } });
                set.areas.Add(new ProbeArea { name = "East", kind = ProbeAreaKind.Exclude, objects = new List<ProbeAreaObject> { ProbeAreaSet.Reference(east.transform) } });
                set.Save(folder);

                var scope = ProbeAreaSet.Load(folder, scenePath).Resolve(scene);

                Assert.IsTrue(scope.Streets.Contains(yard.transform));
                Assert.IsTrue(scope.IsExcluded(east.transform));
                Assert.IsEmpty(scope.Missing);
                // With the areas, East's rooms are not read; West's keep their keys.
                var zones = ProbeSceneCapture.Zones(scene, new ProbeSceneRules().WithAreas(scope));
                Assert.IsTrue(zones.ContainsKey("Building_West/Area_A"));
            }
            finally
            {
                if (System.IO.Directory.Exists(folder))
                    System.IO.Directory.Delete(folder, true);
            }
        }

        private Dictionary<string, Bounds> Rooms(out ProbeZoneKeys keys)
        {
            var scene = SpawnLevel();
            var rules = new ProbeSceneRules().ForScene(scene);
            keys = rules.ZoneKeys;
            return ProbeSceneCapture.Zones(scene, rules);
        }

        private static ProbeDraftEntry Entry(string zone, Vector3 position) => new ProbeDraftEntry
        {
            position = position, generatedAt = position, zone = zone, origin = ProbeDraftOrigin.Generated, purpose = ProbeCandidatePurpose.Coverage,
        };

        private static ProbeRunSettings Settings() => new ProbeRunSettings { Margin = .3f, ProxyMaxSize = 0f };

        private static void Pump(ProbeRun run)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            while (run.Advance())
            {
                Assert.Less(watch.Elapsed.TotalSeconds, 300.0, "the run did not finish: " + run.Stage);
                Thread.Sleep(1);
            }
        }

        private UnityEngine.SceneManagement.Scene SpawnLevel()
        {
            Spawn(ProbeTestGeometry.Rooms(West), "Building_West");
            Spawn(ProbeTestGeometry.Rooms(East), "Building_East");

            var solo = Track(new GameObject("Area_Solo")).transform;
            BoxObject("Shell", Under(solo, "StaticModules"), new Vector3(8040f, 7000f, 7000f), new Vector3(3f, .2f, 3f));
            var outdoor = Track(new GameObject("OutdoorArea")).transform;
            var yard = new GameObject("Area_Yard").transform;
            yard.SetParent(outdoor, false);
            BoxObject("Ground", Under(yard, "StaticModules"), new Vector3(8010f, 6999.8f, 6990f), new Vector3(10f, .2f, 4f));
            Track(new GameObject("Area_Empty"));
            return solo.gameObject.scene;
        }

        private static Transform Under(Transform parent, string name)
        {
            var child = new GameObject(name).transform;
            child.SetParent(parent, false);
            return child;
        }

        private void BoxObject(string name, Transform parent, Vector3 center, Vector3 size)
        {
            var source = GameObject.CreatePrimitive(PrimitiveType.Cube);
            var mesh = Track(Object.Instantiate(source.GetComponent<MeshFilter>().sharedMesh));
            Object.DestroyImmediate(source);
            var node = new GameObject(name);
            node.transform.SetParent(parent, false);
            node.transform.position = center;
            node.transform.localScale = size;
            node.AddComponent<MeshFilter>().sharedMesh = mesh;
            node.AddComponent<MeshRenderer>().sharedMaterial = _material;
            node.AddComponent<MeshCollider>().sharedMesh = mesh;
        }

        // The test rooms under one building: building / zone / container / object, a mesh of its triangles in world space and
        // a collider of the same.
        private void Spawn(ProbeTestGeometry geometry, string building)
        {
            var root = Track(new GameObject(building)).transform;
            var triangles = geometry.Triangles;
            var zones = new Dictionary<string, Transform>();
            var containers = new Dictionary<(Transform, bool), Transform>();
            for (int source = 0; source < geometry.Sources.Count; source++)
            {
                var described = geometry.Sources[source];
                string zoneName = described.area ?? "Outside_Test";
                if (!zones.TryGetValue(zoneName, out var zone))
                {
                    zone = new GameObject(zoneName).transform;
                    zone.SetParent(root, false);
                    zones.Add(zoneName, zone);
                }
                if (!containers.TryGetValue((zone, described.architecture), out var container))
                {
                    container = Under(zone, described.architecture ? "StaticModules" : "StaticProps");
                    containers.Add((zone, described.architecture), container);
                }

                var vertices = new List<Vector3>();
                foreach (var triangle in triangles.Where(triangle => triangle.source == source))
                {
                    bool flipped = Vector3.Dot(Vector3.Cross(triangle.b - triangle.a, triangle.c - triangle.a), triangle.normal) < 0f;
                    vertices.Add(triangle.a);
                    vertices.Add(flipped ? triangle.c : triangle.b);
                    vertices.Add(flipped ? triangle.b : triangle.c);
                }
                if (vertices.Count == 0)
                    continue;
                var mesh = Track(new Mesh { name = described.group });
                mesh.SetVertices(vertices);
                mesh.SetTriangles(Enumerable.Range(0, vertices.Count).ToArray(), 0);
                mesh.RecalculateBounds();

                var node = new GameObject(described.group);
                node.transform.SetParent(container, false);
                node.AddComponent<MeshFilter>().sharedMesh = mesh;
                node.AddComponent<MeshRenderer>().sharedMaterial = _material;
                node.AddComponent<MeshCollider>().sharedMesh = mesh;
            }
        }

        private T Track<T>(T created) where T : Object
        {
            _created.Add(created);
            return created;
        }
    }
}
