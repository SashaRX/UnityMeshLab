using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.MeshLab.Tests
{
    // The open ground's capsule centres by a room's wall (StreetChecks): read over the ground the player reaches within
    // StreetGuardReach of a wall, and held by every step of the open space as the rooms' player places are.
    public sealed class ProbeStreetGuardTests
    {
        private static readonly ProbeBox Region = new ProbeBox(new Vector3(0f, -1f, 0f), new Vector3(40f, 10f, 40f));

        // The ground, walked over everywhere, and a building's wall across it at x 20..20.3, 4 m high.
        private static ProbeTestGeometry Street()
        {
            var scene = new ProbeTestGeometry(Matrix4x4.identity);
            int ground = scene.Source("", true, "Ground", 48f, .1f);
            scene.Quad(new Vector3(-4f, 0f, -4f), new Vector3(-4f, 0f, 44f), new Vector3(44f, 0f, 44f), new Vector3(44f, 0f, -4f), ground);
            scene.Box(new Vector3(20f, 0f, -4f), new Vector3(20.3f, 4f, 44f), scene.Source("", true, "Facade", 8f, .3f));
            return scene;
        }

        private static List<ProbeTriangle> NavMesh()
        {
            Vector3 a = new Vector3(0f, 0f, 0f), b = new Vector3(0f, 0f, 40f), c = new Vector3(40f, 0f, 40f), d = new Vector3(40f, 0f, 0f);
            return new List<ProbeTriangle> { new ProbeTriangle(a, b, c, Vector3.up, 0, false), new ProbeTriangle(a, c, d, Vector3.up, 0, false) };
        }

        private static ProbeOutdoorOptimizer Read(float reach, bool rooms = true, IReadOnlyList<ProbeTurnedBox> excluded = null)
        {
            var scene = Street();
            var geometry = scene.Build();
            var settings = new ProbeOutdoorSettings { StreetGuardReach = reach };
            var surface = ProbeOutdoorSurface.Build(geometry, Region, NavMesh(), null, settings, CancellationToken.None, excluded);
            var optimizer = new ProbeOutdoorOptimizer(surface, geometry, scene.Sources, settings, null, rooms ? new[] { new Vector3(30f, 1f, 20f) } : null,
                CancellationToken.None);
            optimizer.ReadPlaces();
            return optimizer;
        }

        // The structure's placement has its set judged by the whole's measure: it reads the same places in the same order, and
        // neither their light nor the points by the rooms.
        [Test]
        public void ThePlacesReadAloneAreTheOnesReadWithTheirLight()
        {
            var optimizer = Read(3f);
            var places = optimizer.Places.Select(place => (place.position, place.span, place.corner, place.user)).ToList();
            Assert.That(places, Is.Not.Empty);
            Assert.That(optimizer.Places.Any(place => place.sky > 0f), Is.True, "their light is read with them");
            Assert.That(optimizer.StreetChecks, Is.Not.Empty);

            optimizer.ReadPlaces(placesOnly: true);
            Assert.That(optimizer.Places.Select(place => (place.position, place.span, place.corner, place.user)), Is.EqualTo(places));
            Assert.That(optimizer.Places.Any(place => place.sky > 0f || place.sun > 0f), Is.False);
            Assert.That(optimizer.StreetChecks, Is.Empty);
            Assert.That(optimizer.RoomChecks, Is.Empty);
        }

        // Within the reach of the wall across the ground, at each of the player's heights over the floor, judged on light from
        // behind a wall alone; the floor under a point is no wall, so the open ground further off has none; reach 0, or no
        // room's probes, none.
        [Test]
        public void TheGroundByARoomsWallIsReadAtThePlayersHeights()
        {
            var optimizer = Read(3f);
            var checks = optimizer.StreetChecks;
            Assert.That(checks, Is.Not.Empty);
            Assert.That(checks.All(check => check.position.x > 17f - 1e-3f && check.position.x < 23.3f + 1e-3f), Is.True,
                "only the ground within 3 m of the wall");
            Assert.That(checks.Any(check => check.position.x < 20f) && checks.Any(check => check.position.x > 20.3f), Is.True, "both of its sides");
            Assert.That(checks.All(check => check.leakOnly && check.roomLightOnly && check.zone == ProbeOutdoorOptimizer.StreetZone), Is.True);
            var heights = new ProbeLayoutSettings().UseHeights;
            Assert.That(checks.Select(check => check.position.y).Distinct().OrderBy(y => y),
                Is.EqualTo(heights.OrderBy(y => y)).Within(1e-3f), "the floor's capsule centres");
            Assert.That(Read(0f).StreetChecks, Is.Empty, "reach 0: none");
            Assert.That(Read(3f, rooms: false).StreetChecks, Is.Empty, "no room, no room's light to keep in");
        }

        // An excluded volume over the ground by the wall up to 0.8 m: the lowest capsule centres in it are left out, the ones
        // over it kept, though the middle a metre up, where the wall is looked for, is out of it.
        [Test]
        public void AnExcludedVolumeLeavesOutTheHeightsInIt()
        {
            var excluded = new[] { new ProbeTurnedBox(new Vector3(18.5f, .4f, 20f), new Vector3(3f, .8f, 40f)) };
            var checks = Read(3f, excluded: excluded).StreetChecks;
            bool In(Vector3 point) => point.x > 17f && point.x < 20f && point.y < .8f;
            Assert.That(checks.Where(check => In(check.position)), Is.Empty, "none in the volume");
            Assert.That(checks.Any(check => check.position.x > 17f && check.position.x < 20f && check.position.y > .8f), Is.True,
                "the heights over it by the same wall");
        }

        // Three room probes far off, one more apex, and a room's probe behind a wall at x 5 from the point: a step that puts a
        // probe at Harmful makes the point's tetrahedron end in the room's probe behind the wall.
        private static readonly Vector3[] Rooms =
        {
            new Vector3(-10f, -10f, -10f), new Vector3(-10f, 10f, -10f), new Vector3(-10f, 0f, 20f), new Vector3(12f, .5f, 8f), new Vector3(12f, .5f, 1f),
        };
        private static readonly Vector3 Pavement = new Vector3(0f, .5f, 2f);
        // Where the merge of the pair by the wall puts its probe.
        private static readonly Vector3 Harmful = new Vector3(10f, .5f, 0f);

        private static void Tetrahedra(Vector3[] input, out int[] indices, out Vector3[] positions)
        {
            var apex = input.Contains(Harmful) ? Rooms[4] : Rooms[3];
            positions = input;
            indices = new[] { Array.IndexOf(input, Rooms[0]), Array.IndexOf(input, Rooms[1]), Array.IndexOf(input, Rooms[2]), Array.IndexOf(input, apex) };
        }

        private static ProbeGeometryIndex Wall()
        {
            var scene = new ProbeTestGeometry(Matrix4x4.identity);
            int source = scene.Source("", true, "Wall", 4f, .01f);
            scene.Quad(new Vector3(5f, -1f, 0f), new Vector3(5f, 2f, 0f), new Vector3(5f, 2f, 2f), new Vector3(5f, -1f, 2f), source);
            return scene.Build();
        }

        private static ProbeCandidate Probe(Vector3 position) => new ProbeCandidate
        {
            position = position, purpose = ProbeCandidatePurpose.OutdoorLow, reason = "street guard test", status = ProbeCandidateStatus.Accepted,
        };

        // A merge that brings a room's probe behind a wall into the tetrahedron of a point of the ground by that wall is undone,
        // as for a room's player place, and the point is measured with every set (StreetCapsules); the merge far off is kept.
        // The open space's probes behind a wall do not fail it: that is the places' to judge.
        [Test]
        public void AMergeThatLightsTheGroundByARoomsWallThroughItIsUndone()
        {
            var optimizer = new ProbeOutdoorOptimizer(null, Wall(), null, new ProbeOutdoorSettings { MergeRounds = 1, PrunePutBacks = 1 }, Tetrahedra, Rooms,
                CancellationToken.None);
            var pavement = new ProbeOutdoorOptimizer.Place { position = Pavement, zone = ProbeOutdoorOptimizer.StreetZone, span = -1, leakOnly = true, roomLightOnly = true };
            optimizer.StreetChecks.Add(pavement);
            var probes = new List<ProbeCandidate> { Probe(new Vector3(9.5f, .5f, 0f)), Probe(new Vector3(10.5f, .5f, 0f)), Probe(new Vector3(14.5f, .5f, 0f)), Probe(new Vector3(15.5f, .5f, 0f)) };
            var quality = optimizer.Measure(probes.Select(probe => probe.position).ToList());
            Assert.That(quality.StreetCapsules, Is.EqualTo(1));
            Assert.That(pavement.Fails, Is.False);

            foreach (string _ in optimizer.Merge(probes)) { }

            CollectionAssert.AreEquivalent(new[] { new Vector3(9.5f, .5f, 0f), new Vector3(10.5f, .5f, 0f), new Vector3(15f, .5f, 0f) },
                probes.Where(probe => probe.status == ProbeCandidateStatus.Accepted).Select(probe => probe.position), "the merge by the wall is undone, the other kept");
            Assert.That(pavement.Fails, Is.False, "the pavement passes again");
        }

        // A wall turned 22.5° off the axes, between two of the eight directions the walls are looked for in: the ground is
        // taken by its distance square to the wall's face, up to the reach and no further.
        [Test]
        public void TheGroundByATurnedWallIsTakenSquareToItsFace()
        {
            var scene = new ProbeTestGeometry(Matrix4x4.identity);
            int ground = scene.Source("", true, "Ground", 48f, .1f);
            scene.Quad(new Vector3(-4f, 0f, -4f), new Vector3(-4f, 0f, 44f), new Vector3(44f, 0f, 44f), new Vector3(44f, 0f, -4f), ground);
            float angle = 22.5f * Mathf.Deg2Rad;
            var along = new Vector3(Mathf.Sin(angle), 0f, Mathf.Cos(angle));
            var normal = new Vector3(Mathf.Cos(angle), 0f, -Mathf.Sin(angle));
            var middle = new Vector3(20f, 0f, 20f);
            Vector3 a = middle - along * 30f, b = middle + along * 30f;
            scene.Quad(a + Vector3.down, a + Vector3.up * 4f, b + Vector3.up * 4f, b + Vector3.down, scene.Source("", true, "Facade", 8f, .01f));
            var geometry = scene.Build();
            var settings = new ProbeOutdoorSettings { StreetGuardReach = 3f };
            var surface = ProbeOutdoorSurface.Build(geometry, Region, NavMesh(), null, settings, CancellationToken.None);
            var optimizer = new ProbeOutdoorOptimizer(surface, geometry, scene.Sources, settings, null, new[] { middle + normal * 5f + Vector3.up },
                CancellationToken.None);
            optimizer.ReadPlaces();
            float Distance(Vector3 point) => Mathf.Abs(Vector3.Dot(point - middle, normal));
            var taken = optimizer.StreetChecks.Select(check => new Vector2(check.position.x, check.position.z)).ToList();
            Assert.That(optimizer.StreetChecks.All(check => Distance(check.position) <= 3f + 1e-3f), Is.True, "none further than the reach");
            // The ground's columns 2.6 to 2.9 m off the face, away from the region's edge: every one taken.
            int near = 0;
            for (float x = 4f; x <= 36f; x += .5f)
                for (float z = 4f; z <= 36f; z += .5f)
                {
                    var point = new Vector3(x, 1f, z);
                    float distance = Distance(point);
                    if (distance < 2.6f || distance > 2.9f)
                        continue;
                    near++;
                    Assert.That(taken.Any(at => (at - new Vector2(x, z)).sqrMagnitude < 1e-4f), Is.True, $"({x}, {z}), {distance:0.00} m off the wall");
                }
            Assert.That(near, Is.GreaterThan(0));
        }

        // A point of the ground by a room's wall that fails after a step with none of the step's probes in its tetrahedron is
        // counted as the ground's, not as a room's player place.
        [Test]
        public void AStreetFailureWithNothingOfTheStepsToBlameIsCountedAsTheStreets()
        {
            var optimizer = new ProbeOutdoorOptimizer(null, Wall(), null, new ProbeOutdoorSettings { MergeRounds = 1, PrunePutBacks = 1 }, Tetrahedra, Rooms,
                CancellationToken.None);
            var pavement = new ProbeOutdoorOptimizer.Place { position = Pavement, zone = ProbeOutdoorOptimizer.StreetZone, span = -1, leakOnly = true, roomLightOnly = true };
            optimizer.StreetChecks.Add(pavement);
            optimizer.Measure(new List<Vector3>());
            Assert.That(pavement.Fails, Is.False);
            var before = Probe(Harmful);
            var fresh = Probe(new Vector3(20f, .5f, 0f));
            var candidates = new List<ProbeCandidate> { before, fresh };
            int taken = -1;

            foreach (string _ in optimizer.GuardRooms(candidates, new[] { fresh }, null, new List<ProbeOutdoorOptimizer.Place> { pavement }, "adding probes, round 3", n => taken = n)) { }

            Assert.That(pavement.Fails, Is.True);
            Assert.That(taken, Is.Zero);
            Assert.That(optimizer.StreetCapsulesFailedUnblamed["adding probes"], Is.EqualTo(1));
            Assert.That(optimizer.RoomCapsulesFailedUnblamed, Is.Empty);
        }

        // Only the probes given as the rooms' hold a room's light: a fixed probe of the open space (a moving leaf's centre)
        // behind the same wall does not fail the ground by it.
        [Test]
        public void OnlyTheRoomsProbesAreARoomsLight()
        {
            var settings = new ProbeOutdoorSettings();
            var pavement = new ProbeOutdoorOptimizer.Place { position = Pavement, zone = ProbeOutdoorOptimizer.StreetZone, span = -1, leakOnly = true, roomLightOnly = true };
            var rooms = new ProbeOutdoorOptimizer(null, Wall(), null, settings, Tetrahedra, Rooms, CancellationToken.None);
            rooms.StreetChecks.Add(pavement);
            rooms.Measure(new List<Vector3> { Harmful });
            Assert.That(pavement.Fails, Is.True, "the room's probe behind the wall");

            var open = new ProbeOutdoorOptimizer(null, Wall(), null, settings, Tetrahedra, Rooms, CancellationToken.None, roomLight: Rooms.Take(4));
            pavement = new ProbeOutdoorOptimizer.Place { position = Pavement, zone = ProbeOutdoorOptimizer.StreetZone, span = -1, leakOnly = true, roomLightOnly = true };
            open.StreetChecks.Add(pavement);
            open.Measure(new List<Vector3> { Harmful });
            Assert.That(pavement.leak, Is.Zero, "the same probe given as the open space's");
            Assert.That(pavement.Fails, Is.False);
        }

        // The last step's supports are held to the pavement by a room's wall, each (a support that lights a point of it that
        // passed goes back), and a round to the pavement's count of points lit by a room through a wall.
        [Test]
        public void TheLastStepHoldsAndWeighsThePavementByARoomsWall()
        {
            var optimizer = new ProbeOutdoorOptimizer(null, Wall(), null, new ProbeOutdoorSettings(), Tetrahedra, Rooms, CancellationToken.None);
            var pavement = new ProbeOutdoorOptimizer.Place { position = Pavement, zone = ProbeOutdoorOptimizer.StreetZone, span = -1, leakOnly = true, roomLightOnly = true };
            optimizer.StreetChecks.Add(pavement);
            Assert.That(optimizer.ComposeHeld, Does.Contain(pavement));
            var quality = optimizer.Measure(new List<Vector3> { Harmful });
            Assert.That(quality.StreetCapsulesLeaking, Is.EqualTo(1));
            Assert.That(ProbeOutdoorOptimizer.ComposeBad(quality), Is.EqualTo(quality.RoomPointsBad + quality.RoomCapsulesLeaking + 1));
        }

        // The rooms' player capsule centres and the ground by a room's wall are counted as leaking with the slack their own
        // Fails has: a leak at the tolerance within its last bits is counted as passing, as the point is.
        [Test]
        public void TheCapsulesAreCountedLeakingAsTheyFail()
        {
            float leak = Measured(new ProbeOutdoorSettings()).street.leak;
            Assert.That(leak, Is.GreaterThan(0f));
            foreach (var (slack, fails) in new[] { (5e-4f, false), (3e-3f, true) })
            {
                var (street, room, quality) = Measured(new ProbeOutdoorSettings { LeakTolerance = leak / (1f + slack) });
                Assert.That(street.Fails, Is.EqualTo(fails), $"the pavement, slack {slack}");
                Assert.That(quality.StreetCapsulesLeaking, Is.EqualTo(fails ? 1 : 0), $"the pavement counted, slack {slack}");
                Assert.That(quality.RoomCapsulesLeaking, Is.EqualTo(room.inside && room.Fails ? 1 : 0), $"the room's capsule counted as it fails, slack {slack}");
            }
        }

        private static (ProbeOutdoorOptimizer.Place street, ProbeOutdoorOptimizer.Place room, ProbeOutdoorOptimizer.Quality quality) Measured(ProbeOutdoorSettings settings)
        {
            var optimizer = new ProbeOutdoorOptimizer(null, Wall(), null, settings, Tetrahedra, Rooms, CancellationToken.None);
            var street = new ProbeOutdoorOptimizer.Place { position = Pavement, zone = ProbeOutdoorOptimizer.StreetZone, span = -1, leakOnly = true, roomLightOnly = true };
            var room = new ProbeOutdoorOptimizer.Place { position = Pavement, zone = "room", span = -1, leakOnly = true };
            optimizer.StreetChecks.Add(street);
            optimizer.ComposeChecks.Add(room);
            var quality = optimizer.Measure(new List<Vector3> { Harmful });
            return (street, room, quality);
        }
    }
}
