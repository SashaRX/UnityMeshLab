using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.UnityMeshLab.Tests
{
    public sealed class ProbeRoomStatsTests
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
        public void TwoRoomsOfOneNameInTwoBuildingsAreToldApartByTheirBoxes()
        {
            var west = Room("Area_Hall", "BuildingA/Area_Hall", new Vector3(0f, 1f, 0f));
            var east = Room("Area_Hall", "BuildingB/Area_Hall", new Vector3(50f, 1f, 0f));
            var office = Room("Area_Office", "BuildingA/Area_Office", new Vector3(10f, 1f, 0f));
            var rooms = ProbeRoomEntry.Index(new[] { west, east, office });
            Assert.IsFalse(rooms["BuildingA/Area_Hall"].Unique);
            Assert.IsTrue(rooms["BuildingA/Area_Office"].Unique);

            var probes = new List<(string zone, Vector3 position)>
            {
                ("Area_Hall", new Vector3(0f, 1f, 0f)), ("Area_Hall", new Vector3(1f, 1f, 1f)),
                ("Area_Hall", new Vector3(50f, 1f, 0f)),
                // A door probe a little past the west hall's box is still the west hall's.
                ("Area_Hall", new Vector3(2.3f, 1f, 0f)),
                ("Area_Office", new Vector3(30f, 1f, 0f)),
            };
            var problems = new List<ProbeRoomProblems>
            {
                new ProbeRoomProblems { Room = "Area_Hall", Places = new List<Vector3> { new Vector3(50f, 1f, 1f) } },
            };
            var stats = ProbeRoomStats.Of(rooms.Values, probes, problems, new[] { "Area_Hall" });

            Assert.AreEqual(3, stats["BuildingA/Area_Hall"].Probes);
            Assert.AreEqual(1, stats["BuildingB/Area_Hall"].Probes);
            Assert.AreEqual(0, stats["BuildingA/Area_Hall"].Problems);
            Assert.AreEqual(1, stats["BuildingB/Area_Hall"].Problems);
            Assert.AreEqual(ProbeRoomHealth.Fine, ProbeRoomStats.HealthOf(stats["BuildingA/Area_Hall"]));
            Assert.AreEqual(ProbeRoomHealth.Problems, ProbeRoomStats.HealthOf(stats["BuildingB/Area_Hall"]));
            // A unique name holds its probes wherever they are, and the office was not in this calculation but has a probe.
            Assert.AreEqual(1, stats["BuildingA/Area_Office"].Probes);
            Assert.AreEqual(ProbeRoomHealth.Fine, ProbeRoomStats.HealthOf(stats["BuildingA/Area_Office"]));
            Assert.AreEqual(ProbeRoomHealth.NotCalculated, ProbeRoomStats.HealthOf(null));
            Assert.AreEqual(ProbeRoomHealth.Empty, ProbeRoomStats.HealthOf(new ProbeRoomStat { Calculated = true }));
        }

        [Test]
        public void EachRoomCountsWhatItsHoldsSaysOfEveryProbe()
        {
            // Rooms of one name in two buildings, keyed by path, and a unique one; the resolver of the room list tells the halls apart
            // by box, and an old draft's probe stores a name, a key or nothing known.
            var list = new[]
            {
                Room("Area_Hall", "A/Area_Hall", new Vector3(0f, 1f, 0f)), Room("Area_Hall", "B/Area_Hall", new Vector3(50f, 1f, 0f)),
                Room("Area_Office", "A/Area_Office", new Vector3(10f, 1f, 0f)),
            };
            var boxes = list.ToDictionary(room => room.path, room => room.box);
            string Resolve(string stored, Vector3 point) => stored == "Area_Hall"
                ? boxes.Where(pair => pair.Key.EndsWith("Area_Hall") && pair.Value.Contains(point)).Select(pair => pair.Key).FirstOrDefault()
                : boxes.ContainsKey(stored ?? "") ? stored : null;
            foreach (var resolver in new System.Func<string, Vector3, string>[] { null, Resolve })
            {
                var keyed = list.Select(room => (room.path, room.room, room.box, room.room.name == "Area_Hall" ? room.path : (string)null));
                var rooms = ProbeRoomEntry.Index(keyed, resolver);
                var random = new System.Random(7);
                string[] stored = { "Area_Hall", "A/Area_Hall", "B/Area_Hall", "Area_Office", "Area_Gone", null, "" };
                var probes = Enumerable.Range(0, 400).Select(_ => (stored[random.Next(stored.Length)],
                    new Vector3(random.Next(-5, 60), 1f, random.Next(-3, 3)))).ToList();
                var problems = new List<ProbeRoomProblems>
                {
                    new ProbeRoomProblems { Room = "Area_Hall", Places = probes.Take(40).Select(probe => probe.Item2).ToList() },
                };
                var stats = ProbeRoomStats.Of(rooms.Values, probes, problems, new string[0]);
                foreach (var room in rooms.Values)
                {
                    Assert.AreEqual(probes.Count(probe => room.Holds(probe.Item1, probe.Item2)), stats[room.Path].Probes, room.Path);
                    Assert.AreEqual(problems[0].Places.Count(place => room.Holds("Area_Hall", place)), stats[room.Path].Problems, room.Path);
                }
            }
        }

        [Test]
        public void ProbesRemovedFromTheDraftKeepNoPlaceEmpty()
        {
            var draft = Draft();
            draft.TakeResult(new[] { At(0f, "Area_A"), At(1f, "Area_B"), At(2f, "Area_A") });
            Assert.AreEqual(2, draft.Remove(new[] { 0, 2, 9 }));
            Assert.AreEqual(1, draft.probes.Count);
            Assert.AreEqual("Area_B", draft.probes[0].zone);
            Assert.IsEmpty(draft.deleted, "A recalculation may put the room's probes back");
            Assert.AreEqual(2, draft.TakeResult(new[] { At(0f, "Area_A"), At(2f, "Area_A") }, rooms: new[] { (room: "Area_A", box: (ProbeTurnedBox)Box(1f)) }));
        }

        [Test]
        public void TakingARoomCalculatedAloneReplacesOnlyThatRoomsProbes()
        {
            var draft = Draft();
            draft.TakeResult(new[] { At(0f, "Area_A"), At(1f, "Area_A"), At(10f, "Area_B"), At(11f, "Area_B") });

            // Area_A calculated alone: two new places, and the far side of its door in Area_B (which has probes) and in Area_C (none).
            int taken = draft.TakeResult(new[] { At(0.5f, "Area_A"), At(1.5f, "Area_A"), At(9.6f, "Area_B"), At(20f, "Area_C") }, rooms: new[] { (room: "Area_A", box: (ProbeTurnedBox)Box(1f)) });

            CollectionAssert.AreEquivalent(new[] { 0.5f, 1.5f }, draft.probes.Where(probe => probe.zone == "Area_A").Select(probe => probe.position.x));
            CollectionAssert.AreEquivalent(new[] { 10f, 11f }, draft.probes.Where(probe => probe.zone == "Area_B").Select(probe => probe.position.x),
                "The other room keeps its probes and gets no crowd at its door");
            Assert.AreEqual(1, draft.probes.Count(probe => probe.zone == "Area_C"), "A room with no probes yet takes the far side");
            Assert.AreEqual(3, taken);

            // Without rooms named, as before: every room's generated probes are replaced.
            draft.TakeResult(new[] { At(5f, "Area_A") });
            Assert.AreEqual(1, draft.probes.Count);
        }

        [Test]
        public void TakingOneRoomLeavesAnotherRoomOfTheSameNameElsewhere()
        {
            var draft = Draft();
            // Two halls of one name 300 m apart, both calculated before.
            draft.TakeResult(new[] { At(0f, "Area_Hall"), At(1f, "Area_Hall"), At(300f, "Area_Hall"), At(301f, "Area_Hall") });

            // A run by the name took the first hall only (in its box): the second keeps its probes.
            draft.TakeResult(new[] { At(0.5f, "Area_Hall") }, rooms: new[] { (room: "Area_Hall", box: (ProbeTurnedBox)Box(0.5f)) });

            CollectionAssert.AreEquivalent(new[] { 0.5f, 300f, 301f }, draft.probes.Select(probe => probe.position.x));
        }

        [Test]
        public void ANeighboursTwinElsewhereDoesNotKeepTheFarSideOfADoorOut()
        {
            var draft = Draft();
            // The neighbour Area_C has probes only in another building, 300 m away.
            draft.TakeResult(new[] { At(0f, "Area_A"), At(300f, "Area_C") });
            draft.TakeResult(new[] { At(0.5f, "Area_A"), At(3f, "Area_C") }, rooms: new[] { (room: "Area_A", box: (ProbeTurnedBox)Box(0.5f)) });
            CollectionAssert.AreEquivalent(new[] { 0.5f, 3f, 300f }, draft.probes.Select(probe => probe.position.x));
        }

        [Test]
        public void OnlyTheRoomTheCalculationReadIsCalculated()
        {
            var west = Room("Area_Hall", "BuildingA/Area_Hall", new Vector3(0f, 1f, 0f));
            var east = Room("Area_Hall", "BuildingB/Area_Hall", new Vector3(50f, 1f, 0f));
            var rooms = ProbeRoomEntry.Index(new[] { west, east });
            var stats = ProbeRoomStats.Of(rooms.Values, new List<(string zone, Vector3 position)>(), null, new[] { "Area_Hall" },
                new List<(string room, ProbeTurnedBox box)> { ("Area_Hall", west.box) });
            Assert.AreEqual(ProbeRoomHealth.Empty, ProbeRoomStats.HealthOf(stats["BuildingA/Area_Hall"]));
            Assert.AreEqual(ProbeRoomHealth.NotCalculated, ProbeRoomStats.HealthOf(stats["BuildingB/Area_Hall"]), "Its twin was calculated, not it");
        }

        private static Bounds Box(float x) => new Bounds(new Vector3(x, 0f, 0f), new Vector3(4f, 3f, 4f));

        private (string path, Transform room, Bounds box) Room(string name, string path, Vector3 center)
        {
            var gameObject = new GameObject(name);
            _created.Add(gameObject);
            return (path, gameObject.transform, new Bounds(center, new Vector3(4f, 3f, 4f)));
        }

        private ProbeDraft Draft()
        {
            var draft = ProbeDraft.Create(SceneManager.GetActiveScene().path);
            _created.Add(draft);
            return draft;
        }

        private static ProbeCandidate At(float x, string zone) =>
            new ProbeCandidate { position = new Vector3(x, 0f, 0f), zone = zone, purpose = ProbeCandidatePurpose.Corner };
    }
}
