using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.MeshLab.Tests
{
    public sealed class ProbeDraftTests
    {
        private readonly List<Object> _created = new List<Object>();
        private string _folder;

        [SetUp]
        public void SetUp()
        {
            _folder = Path.Combine(Path.GetTempPath(), "MeshLabProbeDraft_" + System.Guid.NewGuid().ToString("N"));
        }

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
        public void TheDraftRemembersTheCalculationItTookUntilItIsClearedOrLoadedFromAGroup()
        {
            var draft = Draft();
            Assert.IsTrue(string.IsNullOrEmpty(draft.takenResultId));
            draft.TakeResult(new[] { At(0f), At(1f) }, resultId: "result A");
            Assert.AreEqual("result A", draft.takenResultId);

            var group = new GameObject("Group_TakenTest").AddComponent<LightProbeGroup>();
            _created.Add(group.gameObject);
            group.probePositions = new[] { Vector3.zero, Vector3.one };
            draft.Import(group);
            Assert.IsTrue(string.IsNullOrEmpty(draft.takenResultId), "Loaded from a group: no calculation's probes");

            draft.TakeResult(new[] { At(0f) }, resultId: "result B");
            draft.Clear();
            Assert.IsTrue(string.IsNullOrEmpty(draft.takenResultId));
        }

        [Test]
        public void ARecalculationReplacesOnlyUntouchedGeneratedProbes()
        {
            var draft = Draft();
            Assert.AreEqual(4, draft.TakeResult(new[] { At(0f), At(1f), At(2f), At(3f) }));

            draft.Move(new[] { 1 }, new Vector3(0f, 0f, 5f));
            draft.TogglePin(new[] { 2 });
            int added = draft.Add(new Vector3(9f, 0f, 0f), "Area_A");
            draft.Delete(new[] { 3 });

            // The same places again and one new: 0 is replaced, 1 stays moved, 2 stays pinned, 3 stays empty, 4 comes in.
            Assert.AreEqual(2, draft.TakeResult(new[] { At(0f), At(1f), At(2f), At(3f), At(4f) }));

            Assert.AreEqual(5, draft.probes.Count);
            Assert.AreEqual(1, draft.Count(ProbeDraftOrigin.Moved));
            Assert.AreEqual(1, draft.Count(ProbeDraftOrigin.Added));
            Assert.AreEqual(3, draft.Count(ProbeDraftOrigin.Generated));
            Assert.AreEqual(new Vector3(1f, 0f, 5f), draft.probes.Single(probe => probe.origin == ProbeDraftOrigin.Moved).position);
            Assert.IsTrue(draft.probes.Single(probe => probe.position == new Vector3(2f, 0f, 0f)).pinned);
            Assert.IsFalse(draft.probes.Any(probe => probe.position == new Vector3(3f, 0f, 0f)));
            Assert.IsTrue(draft.probes.Any(probe => probe.position == new Vector3(4f, 0f, 0f)));
            Assert.IsTrue(draft.probes.Any(probe => probe.position == new Vector3(9f, 0f, 0f) && probe.pinned));
            Assert.AreEqual(4, added);
        }

        [Test]
        public void TheRoomsAndTheOpenSpaceReplaceOnlyTheirOwnProbes()
        {
            var draft = Draft();
            ProbeCandidate Open(float x) => new ProbeCandidate { position = new Vector3(x, 0f, 50f), purpose = ProbeCandidatePurpose.OutdoorLow };
            draft.TakeResult(new[] { At(0f), At(1f) });
            Assert.AreEqual(2, draft.TakeResult(new[] { Open(0f), Open(8f) }, true));
            Assert.AreEqual(4, draft.probes.Count);

            // A new lattice leaves the rooms' probes, a new calculation of the rooms leaves the lattice.
            Assert.AreEqual(1, draft.TakeResult(new[] { Open(16f) }, true));
            Assert.AreEqual(3, draft.probes.Count);
            Assert.AreEqual(1, draft.TakeResult(new[] { At(5f) }));
            Assert.AreEqual(2, draft.probes.Count);
            Assert.IsTrue(draft.probes.Any(probe => probe.position == new Vector3(16f, 0f, 50f)));
            Assert.IsTrue(draft.probes.Any(probe => probe.position == new Vector3(5f, 0f, 0f)));
        }

        // Both halves of one calculation go out before either comes in (Codex, PR 880): a new room probe where an old open-space
        // one stood is taken, not kept out by the old one and then lost with it.
        [Test]
        public void ARoomProbeWhereAnOldOpenSpaceProbeStoodSurvivesTakingBothHalves()
        {
            var draft = Draft();
            var spot = new ProbeCandidate { position = Vector3.zero, purpose = ProbeCandidatePurpose.OutdoorLow };
            draft.TakeResult(new[] { spot }, true);

            int taken = draft.TakeResults(new[] { At(0f) }, null, new[] { new ProbeCandidate { position = new Vector3(16f, 0f, 50f), purpose = ProbeCandidatePurpose.OutdoorLow } });

            Assert.AreEqual(2, taken);
            Assert.AreEqual(2, draft.probes.Count);
            Assert.IsTrue(draft.probes.Any(probe => probe.position == Vector3.zero && probe.purpose == ProbeCandidatePurpose.Corner));
        }

        // What the open space after a calculation of room A stands beside (Codex, PR 880): B's probes and the user's edits in A,
        // not A's generated ones; and the places where a new probe of A will not be taken.
        [Test]
        public void TheOpenSpaceStandsBesideTheRoomProbesTheDraftWillKeep()
        {
            var draft = Draft();
            draft.probes.Add(new ProbeDraftEntry { position = new Vector3(1f, 1f, 1f), generatedAt = new Vector3(1f, 1f, 1f), zone = "A",
                purpose = ProbeCandidatePurpose.Corner, origin = ProbeDraftOrigin.Generated });
            draft.probes.Add(new ProbeDraftEntry { position = new Vector3(2f, 1f, 1f), generatedAt = new Vector3(2f, 1f, 2f), zone = "A",
                purpose = ProbeCandidatePurpose.Corner, origin = ProbeDraftOrigin.Moved });
            draft.probes.Add(new ProbeDraftEntry { position = new Vector3(3.5f, 1f, 2f), generatedAt = new Vector3(3.5f, 1f, 2f), zone = "A",
                purpose = ProbeCandidatePurpose.PortalLow, origin = ProbeDraftOrigin.Generated });
            draft.probes.Add(new ProbeDraftEntry { position = new Vector3(21f, 1f, 1f), generatedAt = new Vector3(21f, 1f, 1f), zone = "B",
                purpose = ProbeCandidatePurpose.Corner, origin = ProbeDraftOrigin.Generated });
            draft.probes.Add(new ProbeDraftEntry { position = new Vector3(1f, 1f, 30f), generatedAt = new Vector3(1f, 1f, 30f),
                purpose = ProbeCandidatePurpose.OutdoorLow, origin = ProbeDraftOrigin.Generated });
            draft.deleted.Add(new Vector3(3f, 1f, 1f));

            var (kept, refused, replaced, neighbours) = draft.BesideRooms(new[] { (room: "A", box: (ProbeTurnedBox)new Bounds(new Vector3(2f, 1.5f, 2f), new Vector3(5f, 3f, 5f))) });

            CollectionAssert.AreEquivalent(new[] { new Vector3(2f, 1f, 1f), new Vector3(21f, 1f, 1f) }, kept.Select(probe => probe.position));
            CollectionAssert.IsSubsetOf(new[] { new Vector3(2f, 1f, 2f), new Vector3(3f, 1f, 1f), new Vector3(2f, 1f, 1f) }, refused);
            CollectionAssert.DoesNotContain(refused, new Vector3(1f, 1f, 1f));
            CollectionAssert.DoesNotContain(refused, new Vector3(1f, 1f, 30f));
            // Should A's calculation fail (Codex, PR 880), its generated probe stays and joins the open space's context.
            // The one at A's doorway is marked, so the open space's checks around that doorway keep it (Codex, PR 880).
            CollectionAssert.AreEqual(new[] { (new Vector3(1f, 1f, 1f), false), (new Vector3(3.5f, 1f, 2f), true) }, replaced["A"]);
            // B's own probe, which keeps a new probe of B at A's opening out of the draft (CodeRabbit, PR 880).
            CollectionAssert.AreEqual(new[] { new Vector3(21f, 1f, 1f) }, neighbours["B"]);
        }

        // Many rooms taken at once: each probe is asked once for all of them (the rooms times the probes times the boxes held
        // the editor 6.5 s at a Calculate on Level_Plan). What goes with a room is what a calculation of that room alone says.
        [Test]
        public void TheProbesThatGoWithEachOfManyRoomsAreThoseEachRoomAloneTakes()
        {
            var random = new System.Random(7);
            float Next(float from, float to) => from + (float)random.NextDouble() * (to - from);
            // A row of rooms wall to wall, every third turned, and two rooms left out of the calculation.
            var all = new List<(string room, ProbeTurnedBox box)>();
            for (int i = 0; i < 14; i++)
                all.Add((room: "R" + i, box: new ProbeTurnedBox(new Vector3(i * 6f, 1.5f, i % 2 * 5f), new Vector3(6f, 3f, 5f), i % 3 == 0 ? 20f : 0f)));
            // One room in two boxes.
            all.Add((room: "R3", box: new ProbeTurnedBox(new Vector3(18f, 1.5f, 11f), new Vector3(4f, 3f, 4f))));
            var taken = all.Where(room => room.room != "R5" && room.room != "R9").ToList();
            var every = all.Select(room => room.box).ToList();
            var draft = Draft();
            var imported = Enumerable.Range(0, 300).Select(_ => new Vector3(Next(-6f, 90f), Next(.2f, 2.8f), Next(-6f, 16f))).ToArray();
            draft.Import(Group("Group_ManyRoomsTest", Vector3.zero, imported));
            draft.TogglePin(new[] { 3, 17 });
            for (int i = 0; i < 200; i++)
            {
                var at = new Vector3(Next(-6f, 90f), Next(.2f, 2.8f), Next(-6f, 16f));
                string zone = i % 5 == 0 ? null : "R" + random.Next(0, 14);
                draft.probes.Add(new ProbeDraftEntry
                {
                    position = at, generatedAt = at, zone = zone,
                    purpose = zone == null ? ProbeCandidatePurpose.OutdoorLow : i % 7 == 0 ? ProbeCandidatePurpose.PortalLow : ProbeCandidatePurpose.Corner,
                    origin = i % 11 == 0 ? ProbeDraftOrigin.Added : ProbeDraftOrigin.Generated,
                });
            }
            System.Func<Vector3, bool> volume = point => point.x < 70f;

            var together = draft.BesideRooms(taken, everyRoom: every, volume: volume);

            CollectionAssert.AreEquivalent(taken.Select(room => room.room).Distinct(), together.replaced.Keys);
            int gone = 0;
            foreach (string room in together.replaced.Keys)
            {
                var alone = draft.BesideRooms(taken.Where(other => other.room == room), everyRoom: every, volume: volume);
                CollectionAssert.AreEqual(alone.replaced[room], together.replaced[room], room);
                gone += together.replaced[room].Count;
            }
            Assert.Greater(gone, 50, "the rooms take probes out");
            // What stays is what every room's own calculation leaves.
            var leaves = new HashSet<Vector3>(together.replaced.Values.SelectMany(list => list).Select(probe => probe.position));
            Assert.IsFalse(together.kept.Any(probe => leaves.Contains(probe.position)));
            Assert.Greater(together.kept.Count, 20);
        }

        // The boxes filed by cells answer as a walk over all of them: straight, turned, one as large as a level.
        [Test]
        public void TheBoxSetAnswersAsAWalkOverEveryBox()
        {
            var random = new System.Random(11);
            float Next(float from, float to) => from + (float)random.NextDouble() * (to - from);
            var boxes = new List<ProbeTurnedBox>();
            for (int i = 0; i < 120; i++)
                boxes.Add(new ProbeTurnedBox(new Vector3(Next(-200f, 200f), Next(-5f, 5f), Next(-200f, 200f)),
                    new Vector3(Next(1f, 40f), Next(2f, 8f), Next(1f, 40f)), i % 2 == 0 ? Next(-180f, 180f) : 0f));
            boxes.Insert(40, new ProbeTurnedBox(Vector3.zero, new Vector3(50000f, 6f, 50000f), 30f));
            boxes.Add(new ProbeTurnedBox(new Vector3(-37f, 0f, 55f), Vector3.zero));
            var set = new ProbeBoxSet(boxes);
            var holding = new List<int>();
            int inSome = 0;
            for (int i = 0; i < 4000; i++)
            {
                var point = new Vector3(Next(-260f, 260f), Next(-7f, 7f), Next(-260f, 260f));
                var expected = Enumerable.Range(0, boxes.Count).Where(index => boxes[index].Contains(point)).ToList();
                holding.Clear();
                set.All(point, holding);
                CollectionAssert.AreEquivalent(expected, holding);
                Assert.AreEqual(expected.Count > 0 ? expected[0] : -1, set.First(point));
                Assert.AreEqual(expected.Count > 0, set.Any(point));
                if (expected.Count > 1)
                    inSome++;
            }
            Assert.Greater(inSome, 100);
            Assert.IsFalse(new ProbeBoxSet(new List<ProbeTurnedBox>()).Any(Vector3.zero));
        }

        // An open space calculated alone is checked with the probes the draft will hold beside its result: not with a group's
        // probe out in the open, which Take Result takes out (a result measured with it is not the set left after).
        [Test]
        public void AnOpenSpaceAloneIsNotCheckedWithTheGroupsProbesItsResultReplaces()
        {
            ProbeTurnedBox boxA = new Bounds(new Vector3(2f, 1.5f, 2f), new Vector3(4f, 3f, 4f));
            var every = new[] { boxA };
            var inA = new Vector3(1f, 1f, 1f);
            var street = new Vector3(1f, 1f, 30f);
            var pinnedStreet = new Vector3(5f, 1f, 30f);
            var draft = Draft();
            draft.Import(Group("Group_BesideOpenSpaceTest", Vector3.zero, new[] { inA, street, pinnedStreet }));
            draft.TogglePin(new[] { 2 });

            CollectionAssert.AreEquivalent(new[] { inA, pinnedStreet }, draft.BesideOpenSpace(every));
            // The rooms' boxes not known: where a group's probe stands is not known either, and Take Result leaves them all.
            CollectionAssert.AreEquivalent(new[] { inA, street, pinnedStreet }, draft.BesideOpenSpace());
            var result = new[] { new ProbeCandidate { position = new Vector3(1f, 1f, 30.02f), purpose = ProbeCandidatePurpose.OutdoorLow } };
            draft.TakeResult(result, true, everyRoom: every);
            CollectionAssert.AreEquivalent(new[] { inA, pinnedStreet, result[0].position }, draft.probes.Select(probe => probe.position));
        }

        // Two rooms wall to wall and only the first calculated: the margin around its box (for the probes at its openings)
        // reaches half a metre into the second, where nothing was calculated. A group's probe there is the second room's and
        // stays; one in the wall between them, in no room's own box, gives way.
        [Test]
        public void AProbeOpenedFromAGroupInTheRoomNextDoorStaysWhenOnlyTheOtherRoomIsCalculated()
        {
            var boxA = (room: "A", box: (ProbeTurnedBox)new Bounds(new Vector3(2f, 1.5f, 2f), new Vector3(4f, 3f, 4f)));
            ProbeTurnedBox boxB = new Bounds(new Vector3(6.1f, 1.5f, 2f), new Vector3(4f, 3f, 4f));
            var every = new[] { boxA.box, boxB };
            var inA = new Vector3(1f, 1f, 1f);
            var inWall = new Vector3(4.05f, 1f, 1f);
            var justInB = new Vector3(4.35f, 1f, 1f);
            var draft = Draft();
            draft.Import(Group("Group_NextDoorTest", Vector3.zero, new[] { inA, inWall, justInB }));
            var result = new[] { new ProbeCandidate { position = new Vector3(1f, 1f, 1.02f), zone = "A", purpose = ProbeCandidatePurpose.Corner } };

            CollectionAssert.AreEquivalent(new[] { justInB }, draft.BesideRooms(new[] { boxA }, everyRoom: every).kept.Select(probe => probe.position));
            Assert.AreEqual(1, draft.TakeResult(result, rooms: new[] { boxA }, everyRoom: every));
            CollectionAssert.AreEquivalent(new[] { justInB, result[0].position }, draft.probes.Select(probe => probe.position));
        }

        // A group opened in the draft carries no room and no purpose. A calculation replaces its probes where it works (in the
        // rooms it took, and for the open space outside every room's box), not laid over them: on Level_Plan a written group of
        // 7 542 probes under a calculation gave 11 197 probes with 2 648 pairs closer than 0.6 m. Those in a room left out stay,
        // and so does a pinned one.
        [Test]
        public void ACalculationReplacesTheProbesOpenedFromAGroupWhereItWorks()
        {
            var boxA = (room: "A", box: (ProbeTurnedBox)new Bounds(new Vector3(2f, 1.5f, 2f), new Vector3(5f, 3f, 5f)));
            ProbeTurnedBox boxB = new Bounds(new Vector3(22f, 1.5f, 2f), new Vector3(5f, 3f, 5f));
            var every = new[] { boxA.box, boxB };
            var inA = new Vector3(1f, 1f, 1f);
            var pinnedInA = new Vector3(3f, 1f, 3f);
            var inB = new Vector3(21f, 1f, 1f);
            var street = new Vector3(1f, 1f, 30f);
            ProbeDraft Opened()
            {
                var draft = Draft();
                var group = Group("Group_OpenedTest", Vector3.zero, new[] { inA, pinnedInA, inB, street });
                draft.Import(group);
                draft.TogglePin(new[] { 1 });
                return draft;
            }
            var roomResult = new[] { new ProbeCandidate { position = new Vector3(1f, 1f, 1.02f), zone = "A", purpose = ProbeCandidatePurpose.Corner } };
            var streetResult = new[] { new ProbeCandidate { position = new Vector3(1f, 1f, 30.02f), purpose = ProbeCandidatePurpose.OutdoorLow } };

            // The open space is told what Take Result will leave: B's and the pinned one, not the ones that give way.
            var beside = Opened().BesideRooms(new[] { boxA }, everyRoom: every);
            CollectionAssert.AreEquivalent(new[] { pinnedInA, inB }, beside.kept.Select(probe => probe.position));
            CollectionAssert.DoesNotContain(beside.refused, inA);
            CollectionAssert.DoesNotContain(beside.refused, street);

            var both = Opened();
            Assert.AreEqual(2, both.TakeResults(roomResult, new[] { boxA }, streetResult, everyRoom: every));
            CollectionAssert.AreEquivalent(new[] { pinnedInA, inB, roomResult[0].position, streetResult[0].position }, both.probes.Select(probe => probe.position));

            // Rooms alone: the street's stays. The open space alone: the rooms' stay.
            var rooms = Opened();
            Assert.AreEqual(1, rooms.TakeResult(roomResult, rooms: new[] { boxA }, everyRoom: every));
            CollectionAssert.AreEquivalent(new[] { pinnedInA, inB, street, roomResult[0].position }, rooms.probes.Select(probe => probe.position));
            var open = Opened();
            Assert.AreEqual(1, open.TakeResult(streetResult, true, everyRoom: every));
            CollectionAssert.AreEquivalent(new[] { inA, pinnedInA, inB, streetResult[0].position }, open.probes.Select(probe => probe.position));

            // An open space calculated over a part of the level only: outside that part the group's probes stay.
            var far = new[] { new ProbeCandidate { position = new Vector3(1f, 1f, 80f), purpose = ProbeCandidatePurpose.OutdoorLow } };
            var part = Opened();
            Assert.AreEqual(1, part.TakeResult(far, true, everyRoom: every, openSpaceScope: point => point.z > 50f));
            CollectionAssert.AreEquivalent(new[] { inA, pinnedInA, inB, street, far[0].position }, part.probes.Select(probe => probe.position));

            // The rooms calculated inside a volume that leaves a part of room A out: the group's probe there stays.
            var cut = Opened();
            cut.TakeResult(roomResult, rooms: new[] { boxA }, everyRoom: every, roomsScope: point => point.x > 2f);
            CollectionAssert.Contains(cut.probes.Select(probe => probe.position), inA);

            // One moved by hand is the user's own: no calculation replaces it.
            var moved = Opened();
            moved.Move(new[] { 0 }, Vector3.up * .5f);
            Assert.AreEqual(ProbeDraftOrigin.Added, moved.probes[0].origin);
            moved.TakeResults(roomResult, new[] { boxA }, streetResult, everyRoom: every);
            CollectionAssert.Contains(moved.probes.Select(probe => probe.position), inA + Vector3.up * .5f);

            // The rooms' boxes not given: where such a probe stands is not known, every one stays and keeps a new one off its spot.
            var unknown = Opened();
            Assert.AreEqual(0, unknown.TakeResults(roomResult, new[] { boxA }, streetResult));
            Assert.AreEqual(4, unknown.probes.Count);
        }

        [Test]
        public void MovingThenClosingOneWindowRefreshesItsOuterFaceAndKeepsTheNeighbour()
        {
            var draft = Draft();
            var both = new[] { "Area_A", "Area_B" };
            var justA = new[] { "Area_A" };
            var boxA = (room: "Area_A", box: (ProbeTurnedBox)new Bounds(new Vector3(2f, 1.35f, 1.5f), new Vector3(4.4f, 3.1f, 3.4f)));
            var boxB = (room: "Area_B", box: (ProbeTurnedBox)new Bounds(new Vector3(2f, 1.35f, 4.8f), new Vector3(4.4f, 3.1f, 3.2f)));
            draft.TakeResult(Calculate(true, 1f, both), rooms: new[] { boxA, boxB });
            var oldA = OuterFace().Where(probe => probe.position.z < 0f).Select(probe => probe.position).ToList();
            var neighbour = NeighbourSnapshot();
            Assert.IsNotEmpty(oldA);
            Assert.IsTrue(OuterFace().Any(InB));

            var moved = Calculate(true, 2.25f, justA);
            var newA = moved.Where(probe => ProbeCandidateGenerator.IsOutside(probe.purpose) && probe.position.z < 0f)
                .Select(probe => probe.position).ToList();
            Assert.IsNotEmpty(newA);
            Assert.IsFalse(newA.Any(point => oldA.Any(old => Vector3.Distance(old, point) < ProbeDraft.SameSpot)));
            draft.TakeResult(moved, rooms: new[] { boxA });
            var takenA = OuterFace().Where(probe => probe.position.z < 0f).Select(probe => probe.position).ToList();
            TestContext.WriteLine($"A outer face: {oldA.Count} original, {newA.Count} requested, {takenA.Count} in draft, {oldA.Intersect(takenA).Count()} stale. B: {neighbour.Length} probes.");
            CollectionAssert.AreEquivalent(newA, takenA);
            CollectionAssert.AreEquivalent(neighbour, NeighbourSnapshot());

            draft.TakeResult(Calculate(false, 0f, justA), rooms: new[] { boxA });
            Assert.IsFalse(OuterFace().Any(probe => probe.position.z < 0f));
            CollectionAssert.AreEquivalent(neighbour, NeighbourSnapshot());
            Assert.IsTrue(OuterFace().All(probe => string.IsNullOrEmpty(probe.zone)));
            TestContext.WriteLine($"After closing A: 0 outer-face probes in A, {draft.probes.Count(InB)} probes in B.");

            IEnumerable<ProbeDraftEntry> OuterFace() => draft.probes.Where(probe => ProbeCandidateGenerator.IsOutside(probe.purpose));
            string[] NeighbourSnapshot() => draft.probes.Where(InB).Select(probe => JsonUtility.ToJson(probe)).ToArray();
            bool InB(ProbeDraftEntry probe) => probe.zone == "Area_B" || probe.position.z > 6.4f;

            List<ProbeCandidate> Calculate(bool window, float jamb, string[] rooms)
            {
                var scene = ProbeTestGeometry.Rooms(Matrix4x4.identity, window: window, windowX: jamb, neighbourWindow: true);
                var token = System.Threading.CancellationToken.None;
                var space = ProbeSpaceAnalysis.Run(scene.Triangles, scene.Sources, scene.Triangles, rooms, scene.WorldBounds(.3f), ProbeSpaceSettings.Prone(), token);
                var settings = new ProbeCandidateSettings();
                var candidates = ProbeCandidateGenerator.Run(space, scene.Triangles, scene.Sources, settings, token, out var geometry);
                ProbeLayout.Run(space, geometry, scene.Sources, candidates, settings, new ProbeLayoutSettings(), Lightmapping.Tetrahedralize);
                return candidates.Where(probe => probe.status == ProbeCandidateStatus.Accepted).ToList();
            }
        }

        [Test]
        public void TakingOuterFacesPreservesEditsDeletedSpotsAndOpenSpace()
        {
            var draft = Draft();
            draft.probes.Add(new ProbeDraftEntry { position = Vector3.left, purpose = ProbeCandidatePurpose.Manual, origin = ProbeDraftOrigin.Imported });
            draft.TakeResult(new[] { Outside(1f), Outside(2f), Outside(3f), Outside(4f), Outside(10f, "B") });
            draft.TogglePin(new[] { 1 });
            draft.Move(new[] { 2 }, Vector3.up);
            draft.Delete(new[] { 3 });
            draft.Add(Vector3.zero, null);
            draft.TakeResult(new[] { new ProbeCandidate { position = Vector3.forward, purpose = ProbeCandidatePurpose.OutdoorLow } }, openSpace: true);
            var kept = draft.probes.Where(probe => probe.position.x != 4f).ToArray();

            int taken = draft.TakeResult(new[] { Outside(1f), Outside(2f), Outside(3f), Outside(5f), Outside(11f, "B") }, rooms: new[] { Room("A", 2f) });
            Assert.AreEqual(1, taken);
            CollectionAssert.IsSubsetOf(kept, draft.probes);
            Assert.AreEqual(kept.Length + 1, draft.probes.Count);
            Assert.IsTrue(draft.probes.Any(probe => probe.position.x == 5f));
            Assert.AreEqual(ProbeDraftOrigin.Moved, draft.probes.Single(probe => probe.position.y == 1f).origin);
            Assert.IsTrue(draft.probes.Single(probe => probe.position.x == 1f).pinned);
            draft.TakeResult(System.Array.Empty<ProbeCandidate>(), rooms: new[] { Room("A", 2f) });
            CollectionAssert.AreEquivalent(kept, draft.probes);
        }

        [Test]
        public void AssembledOuterFaceOwnershipSurvivesSavingUndoAndRedo()
        {
            var draft = Track(ProbeDraft.Create("Assets/TwoRooms.unity"));
            var assembled = ProbeAssembly.Merge(new (string, IReadOnlyList<ProbeCandidate>)[]
            {
                ("A", new[] { Outside(1f) }), ("B", new[] { Outside(9f, "B") }),
            }, out _);
            draft.TakeResult(assembled, resultId: "first", rooms: new[] { Room("A", 2f), Room("B", 9f) });
            draft.Save(_folder);
            var loaded = Track(ProbeDraft.Load(_folder, draft.scenePath));
            AssertState(1f, "first");

            Undo.IncrementCurrentGroup();
            Undo.RecordObject(loaded, "Take room A");
            loaded.TakeResult(new[] { Outside(2f) }, resultId: "second", rooms: new[] { Room("A", 2f) });
            Undo.FlushUndoRecordObjects();
            AssertState(2f, "second");
            Undo.PerformUndo();
            AssertState(1f, "first");
            Undo.PerformRedo();
            AssertState(2f, "second");

            void AssertState(float a, string id)
            {
                Assert.AreEqual(id, loaded.takenResultId);
                CollectionAssert.AreEquivalent(new[] { ("A", a), ("B", 9f) }, loaded.probes.Select(probe => (probe.sourceRoom, probe.position.x)));
                Assert.IsTrue(loaded.probes.All(probe => string.IsNullOrEmpty(probe.zone)));
            }
        }

        [TestCase("Glazed window", "sill")]
        [TestCase("Glazed door", "bottom")]
        [TestCase("Window to the outside or into a part of the scene that is switched off", "lintel")]
        [TestCase("Opening to the outside or into a part of the scene that is switched off", "bottom")]
        public void LegacyOuterFacesWithKnownOwnersMigrateAndUnknownOwnersStay(string prefix, string jamb)
        {
            const string scene = "Assets/LegacyWindows.unity";
            const string room = "Area_A (West)";
            string path = ProbeDraft.PathFor(_folder, scene);
            Directory.CreateDirectory(_folder);
            string Entry(int x, string reason) =>
                $"{{\"position\":{{\"x\":{x}}},\"purpose\":{(int)ProbeCandidatePurpose.WindowOutsideHigh},\"reason\":\"{reason}\"}}";
            var entries = new[] { Entry(1, $"{prefix} ({room}), 1,00×2,00 m: jamb, {jamb}, the outer face"),
                Entry(7, $"{prefix} (B), 1.00×2.00 m: jamb, {jamb}, the outer face"), Entry(9, "unknown") };
            File.WriteAllText(path, "{\"probes\":[" + string.Join(",", entries) + "],\"deleted\":[]}");
            var loaded = Track(ProbeDraft.Load(_folder, scene));
            Assert.AreEqual(1, loaded.TakeResult(new[] { Outside(3f, room) }, rooms: new[] { Room(room, 2f) }));
            CollectionAssert.AreEquivalent(new[] { 3f, 7f, 9f }, loaded.probes.Select(probe => probe.position.x));
            Assert.AreEqual("B", loaded.probes.Single(probe => probe.position.x == 7f).sourceRoom);
            Assert.IsTrue(string.IsNullOrEmpty(loaded.probes.Single(probe => probe.position.x == 9f).sourceRoom));
        }

        [Test]
        public void LegacyDeepRevealUsesTheOriginalJambOfAMovedProbe()
        {
            var draft = Track(ProbeDraft.Create("Assets/TwoHalls.unity"));
            const string jamb = "Glazed door (Hall), 1.00×2.00 m: jamb, bottom";
            draft.TakeResult(new[]
            {
                new ProbeCandidate { position = Vector3.right * 3.9f, zone = "Hall", purpose = ProbeCandidatePurpose.WindowLow, reason = jamb },
                new ProbeCandidate { position = Vector3.right * 5f, purpose = ProbeCandidatePurpose.WindowOutsideLow, reason = jamb + ", the outer face" },
            });
            draft.Move(new[] { 0 }, Vector3.right * 30f);
            draft.Save(_folder);
            var loaded = Track(ProbeDraft.Load(_folder, draft.scenePath));
            loaded.TakeResult(System.Array.Empty<ProbeCandidate>(), rooms: new[] { Room("Hall", 0f) });
            Assert.AreEqual(ProbeDraftOrigin.Moved, loaded.probes.Single().origin);
        }

        [Test]
        public void AResultReplacesOnlyRoomsThatFinishedCalculation()
        {
            var draft = Draft();
            var boxes = new List<(string room, ProbeTurnedBox box)> { Room("A", 1f), Room("B", 5f), Room("C", 9f) };
            var result = new ProbeRunResult { RoomBoxes = boxes };
            draft.TakeResult(new[] { Outside(1f), Outside(5f, "B"), Outside(9f, "C") }, rooms: result.CompletedRoomBoxes(boxes));
            result.Rooms = new List<ProbeRoomRun> { new ProbeRoomRun { Zone = "A" }, new ProbeRoomRun { Zone = "B", Error = "Failed" } };
            result.Interrupted = true;
            draft.TakeResult(new[] { Outside(2f) }, rooms: result.CompletedRoomBoxes(boxes));
            CollectionAssert.AreEquivalent(new[] { 2f, 5f, 9f }, draft.probes.Select(probe => probe.position.x));
        }

        [Test]
        public void DeepRevealsOfSameNamedRoomsUseTheJambInsideEachRoom()
        {
            var draft = Draft();
            draft.TakeResult(new[] { Outside(5f, "Hall", 3.9f), Outside(5.5f, "Hall", 6.1f) });
            var west = Room("Hall", 0f);
            Assert.AreEqual(1, draft.TakeResult(new[] { Outside(5.1f, "Hall", 3.8f), Outside(5.8f, "Hall", 6.2f) }, rooms: new[] { west }));
            CollectionAssert.AreEquivalent(new[] { 5.1f, 5.5f }, draft.probes.Select(probe => probe.position.x));
        }

        private static (string room, ProbeTurnedBox box) Room(string name, float x) =>
            (name, new Bounds(Vector3.right * x, Vector3.one * 8f));

        private static ProbeCandidate Outside(float x, string room = "A", float? jambX = null) => new ProbeCandidate
        {
            position = new Vector3(x, 0f, 0f), purpose = ProbeCandidatePurpose.WindowOutsideLow, sourceRoom = room, sourceRoomPoint = Vector3.right * (jambX ?? x),
        };

        [Test]
        public void ADeletedProbeLeavesEveryPlaceItStoodEmpty()
        {
            var draft = Draft();
            draft.TakeResult(new[] { At(0f) });
            draft.Move(new[] { 0 }, new Vector3(0f, 2f, 0f));
            draft.Delete(new[] { 0 });

            Assert.AreEqual(0, draft.TakeResult(new[] { At(0f), new ProbeCandidate { position = new Vector3(0f, 2.05f, 0f) } }));
            Assert.IsEmpty(draft.probes);

            draft.Clear();
            Assert.AreEqual(1, draft.TakeResult(new[] { At(0f) }));
        }

        [Test]
        public void PinTogglesTheChosenProbesTogether()
        {
            var draft = Draft();
            draft.TakeResult(new[] { At(0f), At(1f) });
            int version = draft.version;

            draft.TogglePin(new[] { 0 });
            draft.TogglePin(new[] { 0, 1 });
            Assert.IsTrue(draft.probes.All(probe => probe.pinned));
            draft.TogglePin(new[] { 0, 1 });
            Assert.IsTrue(draft.probes.All(probe => !probe.pinned));
            Assert.AreEqual(version + 3, draft.version);
        }

        [Test]
        public void TheDraftIsWrittenToANewGroupInOneUndoStep()
        {
            var draft = Draft();
            draft.TakeResult(new[] { At(0f), At(1f), At(2f) });

            string line = draft.Write("Probes_Test", out var written);
            _created.Add(written.gameObject);

            Assert.AreEqual("Probes_Test", written.name);
            StringAssert.Contains("3 probes", line);
            CollectionAssert.AreEqual(draft.probes.Select(probe => probe.position).ToArray(), World(written));

            Undo.PerformUndo();
            Assert.IsTrue(written == null);
            Assert.IsTrue(draft.writeTarget == null);
            Undo.PerformRedo();
            Assert.IsTrue(draft.writeTarget != null);
            _created.Add(draft.writeTarget.gameObject);
            CollectionAssert.AreEqual(draft.probes.Select(probe => probe.position), World(draft.writeTarget));
        }

        // The window leaves the model it shows alone after a step that was the draft's (IUvToolUndo).
        [Test]
        public void TheDraftKnowsItsOwnUndoSteps()
        {
            var draft = Draft();
            var other = new GameObject("Lamp");
            _created.Add(other);
            Undo.IncrementCurrentGroup();
            Undo.RecordObject(draft, "Add a probe");
            draft.Add(Vector3.up, null);
            draft.Edited();
            Undo.FlushUndoRecordObjects();
            Undo.IncrementCurrentGroup();
            draft.Write("Probes_Test", out var written);
            _created.Add(written.gameObject);
            Undo.IncrementCurrentGroup();
            Undo.RecordObject(other.transform, "Move a lamp");
            other.transform.position = Vector3.right;
            Undo.FlushUndoRecordObjects();
            Assert.IsFalse(draft.TookUndo(), "nothing undone yet");

            Undo.PerformUndo();
            Assert.IsFalse(draft.TookUndo(), "the lamp's step");
            Undo.PerformUndo();
            Assert.IsTrue(draft.TookUndo(), "the write");
            Assert.IsFalse(draft.TookUndo(), "answered once a step");
            Undo.PerformUndo();
            Assert.IsTrue(draft.TookUndo(), "the probe added");
            Undo.PerformRedo();
            Assert.IsTrue(draft.TookUndo(), "and put back");
        }

        [Test]
        public void AnExistingGroupTakesTheDraftInItsOwnSpace()
        {
            var group = Group("Probes_Old", new Vector3(100f, 0f, 0f), new[] { Vector3.zero, Vector3.up });
            var draft = Draft();
            draft.Import(group);
            Assert.AreEqual(2, draft.Count(ProbeDraftOrigin.Imported));
            Assert.AreEqual(new Vector3(100f, 1f, 0f), draft.probes[1].position);

            draft.Add(new Vector3(100f, 2f, 0f), null);
            draft.Write(null, out var written);

            Assert.AreSame(group, written);
            Assert.AreEqual(3, group.probePositions.Length);
            Assert.AreEqual(new Vector3(0f, 2f, 0f), group.probePositions[2]);

            Undo.PerformUndo();
            Assert.AreEqual(2, group.probePositions.Length);
        }

        // A group opened and not changed asks for no write: the bake made of it stands.
        [Test]
        public void AGroupThatHoldsTheDraftsProbesIsKnownFromOneThatDoesNot()
        {
            var group = Group("Probes_Old", new Vector3(100f, 0f, 0f), new[] { Vector3.zero, Vector3.up });
            var draft = Draft();
            Assert.IsFalse(draft.IsHeldBy(null));
            Assert.IsFalse(draft.IsHeldBy(group));
            draft.Import(group);
            Assert.IsTrue(draft.IsHeldBy(group));
            draft.Move(new[] { 1 }, Vector3.right * .01f);
            Assert.IsFalse(draft.IsHeldBy(group), "a probe a centimetre away is an edit to write");
            draft.Write(null, out _);
            Assert.IsTrue(draft.IsHeldBy(group));
            draft.Add(new Vector3(100f, 2f, 0f), null);
            Assert.IsFalse(draft.IsHeldBy(group));
        }

        [Test]
        public void AWriteSaysThatTheSceneIsToBeSavedAndBaked()
        {
            string words = ProbeDraft.WrittenWords(12, "Hall", 0f);
            Assert.AreEqual("12 probes written to Hall. Save the scene (Ctrl+S), then bake the lighting: the probes hold no light until then.", words);
            StringAssert.StartsWith("1 probe written to Hall.", ProbeDraft.WrittenWords(1, "Hall", .0005f));
            StringAssert.Contains("20 mm from its place", ProbeDraft.WrittenWords(12, "Hall", .02f), "probes that moved in the group are told");
        }

        [Test]
        public void AnEmptyDraftOrAnotherScenesDraftIsNotWritten()
        {
            var group = Group("Probes_Old", Vector3.zero, new[] { Vector3.zero });
            var empty = Draft();
            empty.writeTarget = group;
            Assert.Throws<System.InvalidOperationException>(() => empty.Write(null, out _));

            var other = Track(ProbeDraft.Create("Assets/Somewhere/Else.unity"));
            other.Add(Vector3.zero, null);
            Assert.IsNotNull(other.WriteTargetError(group));
            Assert.IsNotNull(other.WriteTargetError(null));
            other.writeTarget = group;
            Assert.Throws<System.InvalidOperationException>(() => other.Write(null, out _));
            Assert.AreEqual(1, group.probePositions.Length);
        }

        [Test]
        public void GroupsWithProbesInsideTheAreaAreFound()
        {
            var inside = Group("Probes_Inside", new Vector3(7001f, 0f, 0f), new[] { Vector3.zero });
            var target = Group("Probes_Target", new Vector3(7001f, 0f, 0f), new[] { Vector3.zero });
            var far = Group("Probes_Far", new Vector3(7100f, 0f, 0f), new[] { Vector3.zero });
            var switchedOff = Group("Probes_Off", new Vector3(7001f, 0f, 0f), new[] { Vector3.zero });
            switchedOff.gameObject.SetActive(false);

            var draft = Draft();
            draft.TakeResult(new[] { new ProbeCandidate { position = new Vector3(7000f, 0f, 0f) }, new ProbeCandidate { position = new Vector3(7002f, 0f, 0f) } });

            var found = ProbeDraft.Overlapping(new[] { inside, target, far, switchedOff, null }, draft.Area(), target);
            CollectionAssert.AreEqual(new[] { inside }, found);
        }

        [Test]
        public void AFileReadAheadOnAWorkerLoadsAsTheFileItselfAndOnlyWhileItStands()
        {
            var draft = Track(ProbeDraft.Create("Assets/Scenes/ReadAhead.unity"));
            draft.TakeResult(new[] { At(1f), At(2f) }, resultId: "ahead");
            draft.Save(_folder);
            ReadAheadAndWait(draft.scenePath);
            var loaded = Track(ProbeDraft.Load(_folder, draft.scenePath));
            CollectionAssert.AreEqual(draft.probes.Select(probe => probe.position), loaded.probes.Select(probe => probe.position));
            Assert.AreEqual("ahead", loaded.takenResultId);
            var again = Track(ProbeDraft.Load(_folder, draft.scenePath));
            Assert.AreNotSame(loaded.probes, again.probes, "A read ahead is taken once: the second draft has entries of its own");
            CollectionAssert.AreEqual(loaded.probes.Select(probe => probe.position), again.probes.Select(probe => probe.position));

            ReadAheadAndWait(draft.scenePath);
            draft.Add(Vector3.up * 3f, "Area_A");
            draft.Save(_folder);
            Assert.AreEqual(3, Track(ProbeDraft.Load(_folder, draft.scenePath)).probes.Count, "The file written since the read ahead is read");

            string path = ProbeDraft.PathFor(_folder, draft.scenePath);
            var stamp = File.GetLastWriteTimeUtc(path);
            ReadAheadAndWait(draft.scenePath);
            draft.takenResultId = "aheaD";
            draft.Save(_folder);
            File.SetLastWriteTimeUtc(path, stamp);
            Assert.AreEqual("aheaD", Track(ProbeDraft.Load(_folder, draft.scenePath)).takenResultId,
                "A write of this editor drops the read ahead even with the same time and length");

            File.WriteAllText(ProbeDraft.PathFor(_folder, "Assets/Scenes/Damaged.unity"), "{");
            ReadAheadAndWait("Assets/Scenes/Damaged.unity");
            Assert.AreEqual(0, Track(ProbeDraft.Load(_folder, "Assets/Scenes/Damaged.unity")).probes.Count);
            Assert.IsTrue(File.Exists(ProbeDraft.PathFor(_folder, "Assets/Scenes/Damaged.unity") + ".corrupt"),
                "A damaged file is still set aside by the load");
        }

        private void ReadAheadAndWait(string scenePath)
        {
            ProbeDraft.ReadAheadOf(_folder, scenePath);
            Assert.IsTrue(System.Threading.SpinWait.SpinUntil(() => !ProbeDraft.ReadingAhead(_folder, scenePath), 10000));
        }

        [Test]
        public void ADraftUnchangedSinceItsLastSaveIsNotWrittenAgain()
        {
            var draft = Track(ProbeDraft.Create("Assets/Scenes/Unchanged.unity"));
            draft.TakeResult(new[] { At(1f) });
            draft.Save(_folder);
            string path = ProbeDraft.PathFor(_folder, draft.scenePath);
            File.WriteAllText(path, "marker");

            draft.Save(_folder);
            Assert.AreEqual("marker", File.ReadAllText(path), "Nothing changed: the file is not written again");
            draft.takenResultId = "another";
            draft.Save(_folder);
            Assert.AreNotEqual("marker", File.ReadAllText(path), "A field set without a version bump still counts");

            File.WriteAllText(path, "marker");
            draft.Add(Vector3.up, "Area_A");
            draft.Save(_folder);
            Assert.AreEqual(2, Track(ProbeDraft.Load(_folder, draft.scenePath)).probes.Count);

            var loaded = Track(ProbeDraft.Load(_folder, draft.scenePath));
            File.Delete(path);
            loaded.Save(_folder);
            Assert.IsTrue(File.Exists(path), "A file gone since the load is written again");
            var copy = Track(Object.Instantiate(loaded));
            File.WriteAllText(path, "marker");
            copy.Save(_folder);
            Assert.AreNotEqual("marker", File.ReadAllText(path), "A copy has no file of its own yet");
        }

        // The draft goes on being edited while a worker writes it: the file holds the draft as it was when the write began, and
        // the draft knows that its later edits are in no file yet.
        [Test]
        public void ADraftWrittenOnAWorkerHoldsWhatItWasWhenTheWriteBegan()
        {
            var draft = Track(ProbeDraft.Create("Assets/Scenes/Behind.unity"));
            draft.TakeResult(new[] { At(1f), At(2f) }, resultId: "behind");
            var write = draft.BeginSave(_folder);
            Assert.IsNotNull(write);
            Assert.IsTrue(draft.BeingWritten);
            Assert.IsNull(draft.BeginSave(_folder), "One write at a time");
            var edited = draft.probes[0].position + Vector3.up;
            draft.Move(new[] { 0 }, Vector3.up);
            draft.Delete(new[] { 1 });

            WaitFor(write);
            Assert.IsNull(write.Error);
            Assert.IsTrue(draft.EndSave(write));
            Assert.IsFalse(draft.BeingWritten);
            var loaded = Track(ProbeDraft.Load(_folder, draft.scenePath));
            CollectionAssert.AreEqual(new[] { At(1f).position, At(2f).position }, loaded.probes.Select(probe => probe.position));
            Assert.IsEmpty(loaded.deleted);
            Assert.AreEqual("behind", loaded.takenResultId);

            var next = draft.BeginSave(_folder);
            Assert.IsNotNull(next, "The edits made meanwhile are not in the file");
            WaitFor(next);
            Assert.IsTrue(draft.EndSave(next));
            loaded = Track(ProbeDraft.Load(_folder, draft.scenePath));
            Assert.AreEqual(edited, loaded.probes.Single().position);
            Assert.AreEqual(1, loaded.deleted.Count);
            Assert.IsNull(draft.BeginSave(_folder), "Nothing changed: the file is not written again");
        }

        // A draft about to go (its scene left, the window closed) is written before it goes, whatever a worker was doing with it.
        [Test]
        public void ASaveStandsOverAWriteAWorkerWasMaking()
        {
            var draft = Track(ProbeDraft.Create("Assets/Scenes/Overtaken.unity"));
            for (int round = 0; round < 20; round++)
            {
                draft.Add(new Vector3(round, 0f, 0f), "Room");
                var write = draft.BeginSave(_folder);
                draft.Add(new Vector3(round, 1f, 0f), "Room");
                draft.Save(_folder);
                Assert.IsFalse(draft.BeingWritten);
                WaitFor(write);
                Assert.IsFalse(draft.EndSave(write), "The save answered for it");
                Assert.AreEqual(draft.probes.Count, Track(ProbeDraft.Load(_folder, draft.scenePath)).probes.Count, "The older write does not come last");
            }
        }

        // Nothing edited since the worker's write began: that write is the one asked for, and its end is the save's.
        [Test]
        public void ASaveTakesTheEndOfAWriteThatHoldsTheDraftAsItIs()
        {
            var draft = Track(ProbeDraft.Create("Assets/Scenes/Joined.unity"));
            draft.Add(Vector3.one, "Room");
            string path = ProbeDraft.PathFor(_folder, draft.scenePath);
            var write = draft.BeginSave(_folder);
            draft.Save(_folder);
            Assert.IsTrue(write.Ended);
            Assert.IsFalse(draft.BeingWritten);
            Assert.AreEqual(1, Track(ProbeDraft.Load(_folder, draft.scenePath)).probes.Count);
            File.WriteAllText(path, "marker");
            draft.Save(_folder);
            Assert.AreEqual("marker", File.ReadAllText(path), "The file holds the draft: it is not written again");

            // One the file refuses is thrown to who saves, and the draft is still to be saved.
            File.Delete(path);
            Directory.CreateDirectory(path);
            draft.Add(Vector3.up, "Room");
            Assert.IsNotNull(draft.BeginSave(_folder));
            Assert.Catch<IOException>(() => draft.Save(_folder));
            Assert.IsFalse(draft.BeingWritten);
            Directory.Delete(path);
            draft.Save(_folder);
            Assert.AreEqual(2, Track(ProbeDraft.Load(_folder, draft.scenePath)).probes.Count);
        }

        [Test]
        public void AWriteTheFileRefusesSaysSoAndTheDraftIsStillToBeSaved()
        {
            var draft = Track(ProbeDraft.Create("Assets/Scenes/Refused.unity"));
            draft.Add(Vector3.one, "Room");
            string path = ProbeDraft.PathFor(_folder, draft.scenePath);
            // A directory in the file's place makes the swap fail on every OS.
            Directory.CreateDirectory(path);
            var write = draft.BeginSave(_folder);
            WaitFor(write);
            Assert.IsInstanceOf<IOException>(write.Error);
            Assert.IsTrue(draft.EndSave(write));
            Directory.Delete(path);

            var again = draft.BeginSave(_folder);
            Assert.IsNotNull(again);
            WaitFor(again);
            Assert.IsTrue(draft.EndSave(again));
            Assert.AreEqual(1, Track(ProbeDraft.Load(_folder, draft.scenePath)).probes.Count);
        }

        private static void WaitFor(ProbeDraftWrite write) =>
            Assert.IsTrue(System.Threading.SpinWait.SpinUntil(() => write.Ended, 10000), "The write did not end");

        [Test]
        public void TheDraftSurvivesASaveAndALoad()
        {
            var draft = Track(ProbeDraft.Create("Assets/Scenes/Level: one.unity"));
            draft.TakeResult(new[] { new ProbeCandidate { position = new Vector3(1f, 2f, 3f), purpose = ProbeCandidatePurpose.PortalLow, zone = "Area_A", reason = "door" }, At(5f) });
            draft.Move(new[] { 0 }, Vector3.up);
            draft.Delete(new[] { 1 });
            draft.Save(_folder);
            draft.Save(_folder);

            var loaded = Track(ProbeDraft.Load(_folder, draft.scenePath));

            Assert.AreEqual(draft.scenePath, loaded.scenePath);
            Assert.AreEqual(1, loaded.probes.Count);
            Assert.AreEqual(new Vector3(1f, 3f, 3f), loaded.probes[0].position);
            Assert.AreEqual(new Vector3(1f, 2f, 3f), loaded.probes[0].generatedAt);
            Assert.AreEqual(ProbeCandidatePurpose.PortalLow, loaded.probes[0].purpose);
            Assert.AreEqual(ProbeDraftOrigin.Moved, loaded.probes[0].origin);
            Assert.AreEqual("Area_A", loaded.probes[0].zone);
            Assert.AreEqual("door", loaded.probes[0].reason);
            CollectionAssert.AreEqual(draft.deleted, loaded.deleted);
            Assert.AreEqual(1, Directory.GetFiles(_folder).Length);
        }

        [TestCase("")]
        [TestCase("\"takenResult\":638900000000000000,")]
        public void OlderDraftsKeepTheirProbesWithoutClaimingTheNextRun(string oldMarker)
        {
            const string scene = "Assets/Scenes/Legacy.unity";
            Directory.CreateDirectory(_folder);
            File.WriteAllText(ProbeDraft.PathFor(_folder, scene), "{" + oldMarker
                + "\"probes\":[{\"position\":{\"x\":3,\"y\":0,\"z\":0},\"origin\":2,\"pinned\":true}],\"deleted\":[{\"x\":0,\"y\":1,\"z\":0}]}");
            var draft = Track(ProbeDraft.Load(_folder, scene));
            Assert.IsTrue(string.IsNullOrEmpty(draft.takenResultId));
            var probe = draft.probes.Single();
            Assert.AreEqual(ProbeDraftOrigin.Moved, probe.origin);
            Assert.AreEqual(Vector3.right * 3, probe.position);
            Assert.IsTrue(probe.pinned);
            CollectionAssert.AreEqual(new[] { Vector3.up }, draft.deleted);
        }

        [Test]
        public void ASceneWithoutASavedDraftStartsEmpty()
        {
            var loaded = Track(ProbeDraft.Load(_folder, "Assets/Scenes/New.unity"));

            Assert.IsEmpty(loaded.probes);
            Assert.IsEmpty(loaded.deleted);
            Assert.AreEqual("Assets/Scenes/New.unity", loaded.scenePath);
        }

        [Test]
        public void ADamagedFileIsSetAsideAndTheDraftStartsEmpty()
        {
            const string scene = "Assets/Scenes/Broken.unity";
            string path = ProbeDraft.PathFor(_folder, scene);
            Directory.CreateDirectory(_folder);
            File.WriteAllText(path, "{ \"probes\": 5 }");

            var loaded = Track(ProbeDraft.Load(_folder, scene));

            Assert.IsEmpty(loaded.probes);
            Assert.IsFalse(File.Exists(path));
            Assert.IsTrue(File.Exists(path + ".corrupt"));
        }

        [Test]
        public void ScenesWhosePathsDifferOnlyBySeparatorsKeepSeparateDrafts()
        {
            Assert.AreNotEqual(ProbeDraft.PathFor(_folder, "Assets/A/B.unity"), ProbeDraft.PathFor(_folder, "Assets/A_B.unity"));
            Assert.AreEqual(ProbeDraft.PathFor(_folder, "Assets/A/B.unity"), ProbeDraft.PathFor(_folder, "Assets/A/B.unity"));
            Assert.AreEqual(_folder, Path.GetDirectoryName(ProbeDraft.PathFor(_folder, "Assets/A/B: c?.unity")));
        }

        [Test]
        public void AFileThatCouldNotBeReadIsKeptAsideByTheFirstSave()
        {
            if (Application.platform != RuntimePlatform.WindowsEditor)
                Assert.Ignore("An open file stops a read only on Windows.");
            const string scene = "Assets/Scenes/Held.unity";
            var saved = Track(ProbeDraft.Create(scene));
            saved.Add(new Vector3(1f, 2f, 3f), null);
            saved.Save(_folder);
            string path = ProbeDraft.PathFor(_folder, scene);

            ProbeDraft loaded;
            UnityEngine.TestTools.LogAssert.Expect(LogType.Error, new System.Text.RegularExpressions.Regex("could not read"));
            using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                loaded = Track(ProbeDraft.Load(_folder, scene));
            Assert.IsEmpty(loaded.probes);

            loaded.Add(Vector3.zero, null);
            loaded.Save(_folder);
            loaded.Save(_folder);

            Assert.AreEqual(1, Track(ProbeDraft.Load(_folder, scene)).probes.Count);
            var kept = Directory.GetFiles(_folder, "*.unread");
            Assert.AreEqual(1, kept.Length);
            StringAssert.Contains("\"x\": 1.0", File.ReadAllText(kept[0]));
        }

        [Test]
        public void AnArrayFieldIsRequiredWhereverItStands()
        {
            Assert.DoesNotThrow(() => ProbeJsonFile.RequireArray("{ \"name\": \"probes\", \"probes\" :\n [ ] }", "probes"));
            Assert.Throws<InvalidDataException>(() => ProbeJsonFile.RequireArray("{ \"probes\": 5 }", "probes"));
            Assert.Throws<InvalidDataException>(() => ProbeJsonFile.RequireArray("{ \"deleted\": [] }", "probes"));
        }

        [Test]
        public void AnUnsavedScenesDraftIsNotKeptOnDisk()
        {
            var draft = Track(ProbeDraft.Create(""));
            draft.Add(Vector3.one, null);
            draft.Save(_folder);

            Assert.IsFalse(Directory.Exists(_folder));
            Assert.IsEmpty(Track(ProbeDraft.Load(_folder, "")).probes);
        }

        [Test]
        public void ABakedProbeFindsTheDraftsProbeAtItsPlaceAndNoneFurtherThanTheSameSpot()
        {
            var draft = Draft();
            draft.TakeResult(new[] { At(0f), At(1f), At(2f) });

            var found = draft.IndicesAt(new[] { new Vector3(1.03f, 0f, 0f), new Vector3(0f, .02f, 0f), new Vector3(5f, 0f, 0f), new Vector3(2f, ProbeDraft.SameSpot * 1.5f, 0f) });

            Assert.AreEqual(new[] { 1, 0, -1, -1 }, found);
        }

        // What the draft took from a measurement after a bake is part of the Undo snapshot of its probes: Undo gives both back
        // (the buttons offer the same again), Redo takes both again.
        [Test]
        public void UndoAndRedoKeepTheMeasurementsRecordWithTheProbes()
        {
            var draft = Draft();
            draft.TakeResult(new[] { At(0f), At(1f), At(2f) });
            Undo.ClearUndo(draft);
            Undo.IncrementCurrentGroup();

            Undo.RecordObject(draft, "Take redundant probes out of the draft");
            draft.predictionId = "measurement A";
            draft.predictionTakenOut.Add(1);
            draft.predictionAddedGaps.Add(7L);
            draft.Delete(new[] { 1 });
            Undo.IncrementCurrentGroup();

            Undo.PerformUndo();
            Assert.AreEqual(3, draft.probes.Count);
            Assert.IsTrue(string.IsNullOrEmpty(draft.predictionId));
            Assert.IsEmpty(draft.predictionTakenOut);
            Assert.IsEmpty(draft.predictionAddedGaps);

            Undo.PerformRedo();
            Assert.AreEqual(2, draft.probes.Count);
            Assert.AreEqual("measurement A", draft.predictionId);
            Assert.AreEqual(new[] { 1 }, draft.predictionTakenOut);
            Assert.AreEqual(new[] { 7L }, draft.predictionAddedGaps);
        }

        // Two probes of one result on one spot (Level_Plan's group held 209 such pairs) come into the draft once.
        [Test]
        public void AResultsOwnProbesOnOneSpotComeInOnce()
        {
            var draft = Draft();
            var twin = At(1f);
            twin.position += new Vector3(0f, ProbeDraft.SameSpot * .5f, 0f);
            Assert.AreEqual(3, draft.TakeResult(new[] { At(0f), At(1f), At(1f), twin, At(2f) }));
            Assert.AreEqual(3, draft.probes.Count);
            CollectionAssert.AreEqual(new[] { 0f, 1f, 2f }, draft.probes.Select(probe => probe.position.x));
            Assert.AreEqual(2, draft.TakeResult(new[] { At(3f), At(3f + ProbeDraft.SameSpot * 2f) }), "probes further apart than SameSpot both come in");
        }

        // A write replaces the group's probes: the ones the draft does not hold are counted, in the group's own space.
        [Test]
        public void TheProbesAWriteWouldTakeFromItsGroupAreCounted()
        {
            var group = Group("Group_Loss", new Vector3(10f, 0f, 0f), new[] { Vector3.zero, Vector3.right, Vector3.right * 2f });
            var draft = Draft();
            Assert.AreEqual(0, draft.NotHeldOf(null));
            Assert.AreEqual(3, draft.NotHeldOf(group), "an empty draft holds none of them");
            draft.Add(new Vector3(11f, 0f, 0f), "Area_A");
            Assert.AreEqual(2, draft.NotHeldOf(group), "the draft holds the probe at the group's (1, 0, 0)");
            draft.Import(group);
            Assert.AreEqual(0, draft.NotHeldOf(group), "a loaded group is held whole");
            draft.Add(new Vector3(30f, 0f, 0f), "Area_A");
            Assert.AreEqual(0, draft.NotHeldOf(group), "a probe added after the load takes nothing away");

            // One draft probe within reach of two of the group's holds only one of them.
            var pair = Group("Group_Pair", new Vector3(20f, 0f, 0f), new[] { Vector3.zero, new Vector3(.18f, 0f, 0f) });
            var one = Draft();
            one.Add(new Vector3(20.09f, 0f, 0f), "Area_A");
            Assert.AreEqual(1, one.NotHeldOf(pair), "a draft probe holds one group probe, not two");
        }

        private ProbeDraft Draft() => Track(ProbeDraft.Create(SceneManager.GetActiveScene().path));

        private static ProbeCandidate At(float x) => new ProbeCandidate { position = new Vector3(x, 0f, 0f), purpose = ProbeCandidatePurpose.Corner };

        private static Vector3[] World(LightProbeGroup group) => group.probePositions.Select(local => group.transform.TransformPoint(local)).ToArray();

        private LightProbeGroup Group(string name, Vector3 position, Vector3[] probes)
        {
            var gameObject = Track(new GameObject(name));
            gameObject.transform.position = position;
            var group = gameObject.AddComponent<LightProbeGroup>();
            group.probePositions = probes;
            return group;
        }

        private T Track<T>(T created) where T : Object
        {
            _created.Add(created);
            return created;
        }
    }
}
