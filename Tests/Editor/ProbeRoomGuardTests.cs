using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    // The rooms' player capsule centres (ComposeChecks) by the open space: measured with every set of the open space's probes,
    // judged on light from behind a wall alone, and kept from failing by every step that adds, merges or takes out probes.
    public sealed class ProbeRoomGuardTests
    {
        // Three room probes far off and one more apex; a wall at x 5 between the capsule centre and the place a step puts a
        // probe at, not the room probe it stood by before.
        private static readonly Vector3[] Rooms =
        {
            new Vector3(-10f, -10f, -10f), new Vector3(-10f, 10f, -10f), new Vector3(-10f, 0f, 20f), new Vector3(12f, .5f, 8f),
        };
        private static readonly Vector3 Capsule = new Vector3(0f, .5f, 2f);
        private static readonly Vector3 Harmful = new Vector3(10f, .5f, 0f);

        private static ProbeOutdoorSettings Settings() => new ProbeOutdoorSettings { MergeRounds = 1, PrunePutBacks = 1 };

        private static ProbeGeometryIndex Wall()
        {
            var scene = new ProbeTestGeometry(Matrix4x4.identity);
            int source = scene.Source("", true, "Wall", 4f, .01f);
            scene.Quad(new Vector3(5f, -1f, 0f), new Vector3(5f, 2f, 0f), new Vector3(5f, 2f, 2f), new Vector3(5f, -1f, 2f), source);
            return scene.Build();
        }

        // The harmful place, when it holds a probe, is the apex of the one tetrahedron; else the fourth room probe is.
        private static void Tetrahedra(Vector3[] input, out int[] indices, out Vector3[] positions)
        {
            var apex = input.Contains(Harmful) ? Harmful : Rooms[3];
            positions = input;
            indices = new[] { Array.IndexOf(input, Rooms[0]), Array.IndexOf(input, Rooms[1]), Array.IndexOf(input, Rooms[2]), Array.IndexOf(input, apex) };
        }

        private static ProbeOutdoorOptimizer Optimizer(ProbeOutdoorSettings settings, ProbeGeometryIndex geometry, IEnumerable<Vector3> capsules,
            ProbeLayout.Tetrahedralizer tetrahedralize, IEnumerable<Vector3> rooms) =>
            new ProbeOutdoorOptimizer(null, geometry, null, settings, tetrahedralize, rooms, CancellationToken.None,
                roomUsePoints: capsules.Select(point => new ProbeUsePoint { position = point, zone = "Room" }));

        private static ProbeCandidate Probe(Vector3 position) => new ProbeCandidate
        {
            position = position, purpose = ProbeCandidatePurpose.OutdoorLow, reason = "guard test", status = ProbeCandidateStatus.Accepted,
        };

        private static Vector3[] Accepted(IEnumerable<ProbeCandidate> probes) => probes
            .Where(probe => probe.status == ProbeCandidateStatus.Accepted).Select(probe => probe.position).ToArray();

        // An object's point of the rooms' layout is not a capsule centre: only the player's are kept.
        [Test]
        public void OnlyThePlayersPointsOfTheRoomsAreGuarded()
        {
            var points = new[]
            {
                new ProbeUsePoint { position = Capsule, zone = "Room" },
                new ProbeUsePoint { position = Capsule + Vector3.up, zone = "Room", name = "Lamp" },
            };
            var optimizer = new ProbeOutdoorOptimizer(null, null, null, Settings(), Tetrahedra, Rooms, CancellationToken.None, roomUsePoints: points);
            Assert.That(optimizer.ComposeChecks.Select(check => check.position), Is.EqualTo(new[] { Capsule }));
            Assert.That(optimizer.ComposeChecks[0].leakOnly, Is.True);
            Assert.That(optimizer.ComposeChecks[0].zone, Is.EqualTo("Room"));
        }

        // Judged on the light from behind a wall alone: the sky and the sun inside a room are the room's calculation's, so
        // the open space's do not fail it; a place of the open space at the same point does fail on them.
        [Test]
        public void ARoomPlayerPlaceFailsOnLightFromBehindAWallAlone()
        {
            var optimizer = Optimizer(Settings(), Wall(), new[] { Capsule }, Tetrahedra, Rooms);
            var capsule = optimizer.ComposeChecks[0];
            var place = optimizer.PlaceAt(Capsule, -1);
            optimizer.RoomChecks.Add(place);

            var quality = optimizer.Measure(new List<Vector3>());
            Assert.That(capsule.inside && place.inside, Is.True);
            Assert.That(capsule.leak, Is.Zero);
            Assert.That(capsule.Fails, Is.False, "a room's player place is not judged on the open space's sun and sky");
            Assert.That(quality.RoomCapsules, Is.EqualTo(1));
            Assert.That(quality.RoomCapsulesLeaking, Is.Zero);

            quality = optimizer.Measure(new List<Vector3> { Harmful });
            Assert.That(capsule.leak, Is.EqualTo(.5f).Within(1e-3f), "half its light from behind the wall");
            Assert.That(capsule.Fails, Is.True);
            Assert.That(quality.RoomCapsulesLeaking, Is.EqualTo(1));
        }

        // A merge that puts a probe where a room's player place takes its light through a wall is undone; the other is kept.
        [Test]
        public void AMergeThatLightsARoomPlayerPlaceThroughAWallIsUndone()
        {
            var probes = new List<ProbeCandidate> { Probe(new Vector3(9.5f, .5f, 0f)), Probe(new Vector3(10.5f, .5f, 0f)), Probe(new Vector3(14.5f, .5f, 0f)), Probe(new Vector3(15.5f, .5f, 0f)) };
            var optimizer = Optimizer(Settings(), Wall(), new[] { Capsule }, Tetrahedra, Rooms);
            var capsule = optimizer.ComposeChecks[0];
            optimizer.Measure(Accepted(probes));
            Assert.That(capsule.Fails, Is.False);

            foreach (string _ in optimizer.Merge(probes)) { }

            CollectionAssert.AreEquivalent(new[] { new Vector3(9.5f, .5f, 0f), new Vector3(10.5f, .5f, 0f), new Vector3(15f, .5f, 0f) }, Accepted(probes),
                "the merge by the wall is undone, the other kept");
            Assert.That(optimizer.Merged, Is.EqualTo(1));
            Assert.That(capsule.Fails, Is.False, "the room's player place passes again");
        }

        // A step's probe that makes a room's player place fail is taken back with its partner (a pair across the sun's
        // shadow), and the place passes again; a probe that harms none stays.
        [Test]
        public void AStepsProbeThatMakesARoomPlayerPlaceFailGoesWithItsPartner()
        {
            var optimizer = Optimizer(Settings(), Wall(), new[] { Capsule }, Tetrahedra, Rooms);
            var capsule = optimizer.ComposeChecks[0];
            var candidates = new List<ProbeCandidate>();
            optimizer.Measure(new List<Vector3>());
            var passed = new List<ProbeOutdoorOptimizer.Place> { capsule };
            var harmful = Probe(Harmful);
            var partner = Probe(Harmful + new Vector3(.5f, 0f, 0f));
            var harmless = Probe(new Vector3(20f, .5f, 0f));
            candidates.AddRange(new[] { harmful, partner, harmless });
            var partners = new Dictionary<ProbeCandidate, ProbeCandidate> { [harmful] = partner, [partner] = harmful };
            int taken = -1;

            foreach (string _ in optimizer.GuardRooms(candidates, candidates.ToList(), partners, passed, "guard test", n => taken = n)) { }

            Assert.That(taken, Is.EqualTo(2));
            Assert.That(harmful.status, Is.EqualTo(ProbeCandidateStatus.Rejected));
            Assert.That(partner.status, Is.EqualTo(ProbeCandidateStatus.Rejected), "the pair goes whole");
            Assert.That(harmless.status, Is.EqualTo(ProbeCandidateStatus.Accepted));
            Assert.That(capsule.Fails, Is.False);
            Assert.That(optimizer.RoomCapsulesFailedUnblamed, Is.Empty);
        }

        // A room's player place that fails after a step with none of the step's probes in its tetrahedron is not the step's
        // to take back: nothing goes, and it is counted by step.
        [Test]
        public void AFailureWithNothingOfTheStepsToBlameIsCountedNotTakenBack()
        {
            var optimizer = Optimizer(Settings(), Wall(), new[] { Capsule }, Tetrahedra, Rooms);
            var capsule = optimizer.ComposeChecks[0];
            optimizer.Measure(new List<Vector3>());
            var passed = new List<ProbeOutdoorOptimizer.Place> { capsule };
            // The harmful probe was there before the step (not fresh); the step put only the harmless one.
            var before = Probe(Harmful);
            var fresh = Probe(new Vector3(20f, .5f, 0f));
            var candidates = new List<ProbeCandidate> { before, fresh };
            int taken = -1;

            foreach (string _ in optimizer.GuardRooms(candidates, new[] { fresh }, null, passed, "adding probes, round 3", n => taken = n)) { }

            Assert.That(taken, Is.Zero);
            Assert.That(fresh.status, Is.EqualTo(ProbeCandidateStatus.Accepted));
            Assert.That(optimizer.RoomCapsulesFailedUnblamed["adding probes"], Is.EqualTo(1));
        }

        // The room capsule centres are measured again only where a set changes their tetrahedra (Delaunay: the circumspheres
        // that hold a probe put in, the tetrahedra of a probe taken out); the tetrahedron each keeps is one of the new set's
        // that holds it, as a whole measure finds (a centre on a face shared by two may take either).
        [Test]
        public void TheCapsulesMeasuredWhereTheSetChangesKeepATetrahedronOfTheNewSet()
        {
            var random = new System.Random(11);
            Vector3 Next() => new Vector3((float)random.NextDouble() * 20f, (float)random.NextDouble() * 8f, (float)random.NextDouble() * 20f);
            // A hull round them, its corners off a box's (eight corners of a box stand on one sphere: a tie Delaunay breaks
            // either way).
            var corners = new[]
            {
                new Vector3(-1.3f, -1.1f, -1.7f), new Vector3(21.4f, -1.2f, -1.1f), new Vector3(-1.2f, 9.3f, -1.4f), new Vector3(-1.6f, -1.3f, 21.2f),
                new Vector3(21.1f, 9.6f, 21.5f), new Vector3(21.7f, -1.4f, 21.3f), new Vector3(-1.1f, 9.2f, 21.6f), new Vector3(21.3f, 9.4f, -1.2f),
            };
            var capsules = Enumerable.Range(0, 300).Select(_ => Next()).ToArray();
            var probes = Enumerable.Range(0, 80).Select(_ => Next()).ToList();
            var settings = Settings();
            var optimizer = Optimizer(settings, null, capsules, UnityEditor.Lightmapping.Tetrahedralize, corners);
            optimizer.Measure(probes);
            int changed = 0;
            for (int trial = 0; trial < 12; trial++)
            {
                var before = optimizer.ComposeChecks.Select(check => Key(check.corners)).ToArray();
                for (int k = 0; k < 3; k++)
                    probes.RemoveAt(random.Next(probes.Count));
                for (int k = 0; k < 3; k++)
                    probes.Add(Next());
                optimizer.Measure(probes);
                UnityEditor.Lightmapping.Tetrahedralize(probes.Concat(corners).Distinct().ToArray(), out int[] indices, out Vector3[] positions);
                var tetrahedra = new HashSet<string>();
                for (int t = 0; t + 3 < indices.Length; t += 4)
                    tetrahedra.Add(Key(new[] { positions[indices[t]], positions[indices[t + 1]], positions[indices[t + 2]], positions[indices[t + 3]] }));
                for (int i = 0; i < capsules.Length; i++)
                {
                    var check = optimizer.ComposeChecks[i];
                    Assert.That(check.inside, Is.True, $"trial {trial}: capsule {i} is inside the hull");
                    Assert.That(tetrahedra.Contains(Key(check.corners)), Is.True, $"trial {trial}: capsule {i} keeps a tetrahedron of the new set");
                    if (Key(check.corners) != before[i])
                        changed++;
                }
            }
            Assert.That(changed, Is.GreaterThan(0), "the sets changed some capsules' tetrahedra");
        }

        private static string Key(Vector3[] corners) => string.Join(";", corners.Select(p => $"{p.x:R},{p.y:R},{p.z:R}").OrderBy(text => text, StringComparer.Ordinal));
    }
}
