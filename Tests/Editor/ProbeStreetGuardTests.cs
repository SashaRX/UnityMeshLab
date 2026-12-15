using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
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

        private static ProbeOutdoorOptimizer Read(float reach, bool rooms = true)
        {
            var scene = Street();
            var geometry = scene.Build();
            var settings = new ProbeOutdoorSettings { StreetGuardReach = reach };
            var surface = ProbeOutdoorSurface.Build(geometry, Region, NavMesh(), null, settings, CancellationToken.None);
            var optimizer = new ProbeOutdoorOptimizer(surface, geometry, scene.Sources, settings, null, rooms ? new[] { new Vector3(30f, 1f, 20f) } : null,
                CancellationToken.None);
            optimizer.ReadPlaces();
            return optimizer;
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
    }
}
