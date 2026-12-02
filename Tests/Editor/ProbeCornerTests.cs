using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    // A street between two buildings and the probes the open space gets round it: the light a player takes walking round a
    // corner, through a door and under a deck, against the light that is there.
    public sealed class ProbeCornerTests
    {
        // The sun from the north-east, high: the north building's east face is in the sun, its south face in its own shade.
        internal static readonly Vector3 Sun = new Vector3(1f, .8f, .6f).normalized;
        private static readonly ProbeBox Region = new ProbeBox(new Vector3(0f, -1f, 0f), new Vector3(40f, 12f, 40f));

        // North: an L 9 m tall, a block over x 4..20, z 22..34 and a wing over x 4..12, z 18..22: its outer corner at (20, 22),
        // the wing's at (12, 18), the inner corner at (12, 22). South: a hall 4 m tall over x 4..20, z 0..10, walls .3 thick,
        // a door 1.5 m wide and 2.2 m tall in its north wall at x 14..15.5. A deck over the street 4 m up, x 6..10, z 10..18,
        // from the hall's roof to the wing.
        internal static ProbeTestGeometry Street(out int ground, out int north, out int hall)
        {
            var scene = new ProbeTestGeometry(Matrix4x4.identity);
            ground = scene.Source("", true, "Ground", 48f, .1f);
            scene.Quad(new Vector3(-4f, 0f, -4f), new Vector3(-4f, 0f, 44f), new Vector3(44f, 0f, 44f), new Vector3(44f, 0f, -4f), ground);
            north = scene.Source("", true, "North", 16f, 9f);
            scene.Box(new Vector3(4f, 0f, 22f), new Vector3(20f, 9f, 34f), north);
            scene.Box(new Vector3(4f, 0f, 18f), new Vector3(12f, 9f, 22f), north);
            hall = scene.Source("", true, "Hall", 16f, .3f);
            scene.Box(new Vector3(4f, 0f, 0f), new Vector3(20f, 4f, .3f), hall);
            scene.Box(new Vector3(4f, 0f, 9.7f), new Vector3(14f, 4f, 10f), hall);
            scene.Box(new Vector3(15.5f, 0f, 9.7f), new Vector3(20f, 4f, 10f), hall);
            scene.Box(new Vector3(14f, 2.2f, 9.7f), new Vector3(15.5f, 4f, 10f), hall);
            scene.Box(new Vector3(4f, 0f, 0f), new Vector3(4.3f, 4f, 10f), hall);
            scene.Box(new Vector3(19.7f, 0f, 0f), new Vector3(20f, 4f, 10f), hall);
            scene.Box(new Vector3(4f, 4f, 0f), new Vector3(20f, 4.3f, 10f), hall);
            scene.Box(new Vector3(6f, 4f, 10f), new Vector3(10f, 4.3f, 18f), hall);
            return scene;
        }

        // Points every quarter metre from a to b and on through the rest, at the height the places are measured at.
        internal static List<Vector3> Walk(float height, params Vector2[] turns)
        {
            var points = new List<Vector3>();
            for (int i = 1; i < turns.Length; i++)
            {
                var from = turns[i - 1];
                var to = turns[i];
                int steps = Mathf.CeilToInt(Vector2.Distance(from, to) / .25f);
                for (int s = i == 1 ? 0 : 1; s <= steps; s++)
                {
                    var at = Vector2.Lerp(from, to, s / (float)steps);
                    points.Add(new Vector3(at.x, height, at.y));
                }
            }
            return points;
        }

        // The walks of the street: a metre off the faces, at the places' height.
        internal static Dictionary<string, List<Vector3>> Walks(ProbeOutdoorSettings settings)
        {
            float h = settings.MeasureHeight;
            return new Dictionary<string, List<Vector3>>
            {
                ["outer corner"] = Walk(h, new Vector2(13f, 21f), new Vector2(21f, 21f), new Vector2(21f, 30f)),
                ["wing corner"] = Walk(h, new Vector2(3f, 16f), new Vector2(13f, 17f), new Vector2(13f, 21f)),
                ["door"] = Walk(h, new Vector2(14.75f, 15f), new Vector2(14.75f, 5f), new Vector2(8f, 5f)),
                ["under the deck"] = Walk(h, new Vector2(8f, 11f), new Vector2(8f, 17f)),
            };
        }

        // The open space's probes as the tool makes them now: the start, then the choice by the error.
        internal static List<Vector3> Probes(ProbeTestGeometry scene, ProbeOutdoorSettings settings, out ProbeOutdoorOptimizer optimizer)
        {
            var geometry = scene.Build();
            var surface = ProbeOutdoorSurface.Build(geometry, Region, null, null, settings, CancellationToken.None);
            surface.MarkCover(geometry, settings, CancellationToken.None);
            surface.MarkSun(geometry, scene.Sources, settings, CancellationToken.None);
            var candidates = ProbeOutdoorPlacement.Place(surface, geometry, settings, CancellationToken.None, out _);
            optimizer = new ProbeOutdoorOptimizer(surface, geometry, scene.Sources, settings, UnityEditor.Lightmapping.Tetrahedralize, null, CancellationToken.None);
            foreach (string _ in optimizer.Run(candidates)) { }
            return candidates.Where(candidate => candidate.status == ProbeCandidateStatus.Accepted).Select(candidate => candidate.position).ToList();
        }

        [Test]
        public void TheStreetsWalksAreMeasuredBothWays()
        {
            var settings = new ProbeOutdoorSettings { SunDirection = Sun };
            var scene = Street(out _, out _, out _);
            var probes = Probes(scene, settings, out var optimizer);
            var lines = new List<string> { $"{probes.Count} probes" };
            foreach (var walk in Walks(settings))
            {
                var there = optimizer.MeasureRoute(walk.Value, probes);
                var back = optimizer.MeasureRoute(Enumerable.Reverse(walk.Value).ToList(), probes);
                lines.Add($"{walk.Key}: {ProbeRoute.Of(there, settings.LeakTolerance)}");
                lines.Add($"{walk.Key}, back: {ProbeRoute.Of(back, settings.LeakTolerance)}");
                Assert.AreEqual(walk.Value.Count, there.Count);
            }
            TestContext.WriteLine(string.Join("\n", lines));
            System.IO.File.WriteAllText(System.IO.Path.Combine(Application.temporaryCachePath, "ProbeCornerWalks.txt"), string.Join("\n", lines));
        }

        // Walking a metre off the north building round its outer corner and round its wing, the player takes no light from
        // behind the building, and the sun's change at the outer corner is as sharp as the truth's within 2 m and where it
        // is within a metre, whichever way the player walks.
        [Test]
        public void WalkingRoundTheCornersTakesNoLightFromBehindTheBuilding()
        {
            var settings = new ProbeOutdoorSettings { SunDirection = Sun };
            var scene = Street(out _, out _, out _);
            var probes = Probes(scene, settings, out var optimizer);
            var walks = Walks(settings);
            var failures = new List<string>();
            foreach (string name in new[] { "outer corner", "wing corner" })
                foreach (bool back in new[] { false, true })
                {
                    var points = back ? Enumerable.Reverse(walks[name]).ToList() : walks[name];
                    var route = ProbeRoute.Of(optimizer.MeasureRoute(points, probes), settings.LeakTolerance);
                    bool sharp = name != "outer corner" || route.BlendSmear <= route.TruthSmear + 2f && Mathf.Abs(route.Offset) <= 1f;
                    if (route.Outside > 0 || route.Leaking > 0 || !sharp)
                        failures.Add($"{name}{(back ? ", back" : "")}: {route}");
                }
            Assert.IsEmpty(failures, string.Join("\n", failures));
        }

        // Under the deck over the street the player takes no light from over it.
        [Test]
        public void UnderTheDeckTheLightComesFromUnderIt()
        {
            var settings = new ProbeOutdoorSettings { SunDirection = Sun };
            var scene = Street(out _, out _, out _);
            var probes = Probes(scene, settings, out var optimizer);
            var route = ProbeRoute.Of(optimizer.MeasureRoute(Walks(settings)["under the deck"], probes), settings.LeakTolerance);
            Assert.AreEqual(0, route.Outside, route.ToString());
            Assert.AreEqual(0, route.Leaking, route.ToString());
        }

        // The tetrahedron Unity takes a point's light from, and what of it comes through a wall: a probe behind a wall 2 m
        // east of the point, three in the open west of it.
        [Test]
        public void TheInfluenceNamesTheWallAProbeIsBehindAndItsWeight()
        {
            var scene = new ProbeTestGeometry(Matrix4x4.identity);
            int wall = scene.Source("", true, "Wall", 4f, .2f);
            scene.Box(new Vector3(2f, -2f, -2f), new Vector3(2.2f, 4f, 4f), wall);
            var geometry = scene.Build();
            var probes = new List<ProbeCandidate>
            {
                new ProbeCandidate { position = new Vector3(4f, 0f, 0f) },
                new ProbeCandidate { position = new Vector3(-2f, 0f, -1f) },
                new ProbeCandidate { position = new Vector3(-2f, 0f, 3f) },
                new ProbeCandidate { position = new Vector3(-1f, 3f, 1f) },
            };
            var hull = ProbeLayout.Hull.Build(probes, UnityEditor.Lightmapping.Tetrahedralize);
            var point = new Vector3(1f, .5f, .5f);
            var influence = ProbeInfluence.Of(point, hull, geometry, source => source == wall);

            Assert.IsTrue(influence.Inside);
            Assert.AreEqual(1f, influence.Corners.Sum(corner => corner.weight), 1e-4f);
            var behind = influence.Corners.Single(corner => corner.blocked);
            Assert.AreEqual(new Vector3(4f, 0f, 0f), behind.position);
            Assert.AreEqual(wall, behind.barrier);
            Assert.AreEqual(2f, behind.hit.x, 1e-3f, "the hit is on the wall's near face");
            Assert.AreEqual(behind.weight, influence.BlockedWeight, 1e-5f);
            // The east probe's edges go through the wall; the three in the open see each other.
            Assert.AreEqual(3, influence.Edges.Count(edge => edge.crosses));
            Assert.IsTrue(influence.Edges.Where(edge => edge.crosses).All(edge => edge.source == wall));
            Assert.AreEqual(influence.Edges.Max(edge => edge.length), influence.LongestEdge);
            var lines = influence.Describe(source => source == wall ? "Wall" : null);
            Assert.AreEqual(1 + 4 + 6, lines.Count);
            StringAssert.Contains("behind Wall", string.Join("\n", lines));

            // The barycentric weights are Unity's own: the blend at the point from them gives back the point.
            var blended = influence.Corners.Aggregate(Vector3.zero, (sum, corner) => sum + corner.weight * corner.position);
            Assert.Less((blended - point).magnitude, 1e-3f);

            // Outside every tetrahedron: nothing to name.
            var outside = ProbeInfluence.Of(new Vector3(30f, 0f, 0f), hull, geometry, source => source == wall);
            Assert.IsFalse(outside.Inside);
            Assert.AreEqual(0f, outside.BlockedWeight);
        }
    }
}
