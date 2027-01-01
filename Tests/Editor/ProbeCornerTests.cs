using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace SashaRX.MeshLab.Tests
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

        // Walks no place of the check stands on: half a metre further off the faces and at the height of a standing player's
        // chest, with the hall behind the door.
        internal static Dictionary<string, List<Vector3>> HeldOut() => new Dictionary<string, List<Vector3>>
        {
            ["outer corner, held out"] = Walk(1.6f, new Vector2(13f, 20.5f), new Vector2(21.5f, 20.5f), new Vector2(21.5f, 30f)),
            ["wing corner, held out"] = Walk(1.6f, new Vector2(3f, 15.5f), new Vector2(13.5f, 16.5f), new Vector2(13.5f, 21f)),
            ["hall"] = Walk(1.6f, new Vector2(5.5f, 2f), new Vector2(18.5f, 2f), new Vector2(18.5f, 8f), new Vector2(5.5f, 8f)),
        };

        // The open space's probes as the tool makes them now: the start, then the choice by the error.
        internal static List<Vector3> Probes(ProbeTestGeometry scene, ProbeOutdoorSettings settings, out ProbeOutdoorOptimizer optimizer) =>
            Probes(scene, settings, out optimizer, out _);

        internal static List<Vector3> Probes(ProbeTestGeometry scene, ProbeOutdoorSettings settings, out ProbeOutdoorOptimizer optimizer,
            out List<ProbeCandidate> candidates, System.Func<Vector3, bool> solid = null, List<Vector3> rooms = null, List<Vector3> openings = null, IReadOnlyList<ProbeBox> interiors = null,
            IEnumerable<ProbeUsePoint> roomUsePoints = null)
        {
            // As ProbeRun does it: the sparse start of the choice by the error, the corners' faces walls only.
            var geometry = scene.Build();
            var surface = ProbeOutdoorSurface.Build(geometry, Region, null, interiors?.Select(box => (ProbeTurnedBox)box).ToList(), settings, CancellationToken.None);
            surface.MarkCover(geometry, settings, CancellationToken.None);
            surface.MarkSun(geometry, scene.Sources, settings, CancellationToken.None);
            surface.Classify(geometry, scene.Sources, settings, CancellationToken.None);
            var start = settings.Copy();
            start.EdgeSpacing = 0f;
            var layout = new ProbeLayoutSettings { GlassIsolates = settings.GlassIsolates };
            candidates = ProbeOutdoorPlacement.Place(surface, geometry, start, CancellationToken.None, out _,
                source => ProbeLayout.Separates(scene.Sources[source], layout));
            optimizer = new ProbeOutdoorOptimizer(surface, geometry, scene.Sources, settings, UnityEditor.Lightmapping.Tetrahedralize, rooms, CancellationToken.None, null, openings, roomUsePoints)
            {
                Solid = solid,
            };
            foreach (string _ in optimizer.Run(candidates)) { }
            return candidates.Where(candidate => candidate.status == ProbeCandidateStatus.Accepted).Select(candidate => candidate.position).ToList();
        }

        // The walks measured both ways with the corners' probes and without them, and with them at the budget the probes
        // came to without them: the report the comparison is read from (in the log and the project's temporary folder).
        [Test]
        public void TheStreetsWalksAreMeasuredBothWays()
        {
            var lines = new List<string>();
            var scene = Street(out _, out _, out _);
            var without = new ProbeOutdoorSettings { SunDirection = Sun, Corners = false };
            int budget = Probes(scene, without, out _).Count;
            // One set of points for every layout: the places of the check with the corners (the open ground's and the corners'
            // walks) and the held-out walks.
            Probes(scene, new ProbeOutdoorSettings { SunDirection = Sun }, out var withCorners);
            var common = withCorners.Places.Where(place => place.user == null).Select(place => place.position)
                .Concat(HeldOut().Values.SelectMany(walk => walk)).ToList();
            var configs = new[]
            {
                ("without the corners", without),
                ("with the corners", new ProbeOutdoorSettings { SunDirection = Sun }),
                ($"with the corners, at most {budget}", new ProbeOutdoorSettings { SunDirection = Sun, MaxProbes = budget }),
                ($"with the corners, at most {budget}, no headroom", new ProbeOutdoorSettings { SunDirection = Sun, MaxProbes = budget, BudgetHeadroom = 0f, BudgetCycles = 6 }),
                ($"without the corners, at most {budget}", new ProbeOutdoorSettings { SunDirection = Sun, MaxProbes = budget, Corners = false }),
            };
            foreach (var (name, settings) in configs)
            {
                var probes = Probes(scene, settings, out var optimizer, out var candidates);
                lines.Add($"{name}: {probes.Count} probes, {candidates.Count(candidate => candidate.status == ProbeCandidateStatus.Accepted && candidate.reason.Contains("corner"))} at the corners");
                lines.Add("  rounds: " + string.Join(" | ", optimizer.Curve.Select(q => $"{q.Probes}p {q.Bad}/{q.Places} bad, corners {q.CornerBad}/{q.CornerPlaces}, leaking {q.Leaking}")));
                lines.Add($"  over the budget {optimizer.OverBudget}, envelope {optimizer.EnvelopeProbes}, removed {candidates.Count(c => c.reason.Contains("taken out"))}");
                var all = optimizer.MeasureRoute(common, probes);
                var leaks = all.Where(place => place.inside).Select(place => place.leak).OrderBy(leak => leak).ToList();
                lines.Add($"  on the {all.Count} common points: {all.Count(place => place.Fails)} fail, {all.Count(place => !place.inside)} outside, "
                    + $"{all.Count(place => place.leak > settings.LeakTolerance * (1f + 1e-3f))} with weight from behind a wall over the tolerance "
                    + $"(p95 {leaks[Mathf.Clamp(Mathf.CeilToInt(.95f * leaks.Count) - 1, 0, leaks.Count - 1)]:0.000}, max {leaks.LastOrDefault():0.000}), "
                    + $"{all.Count(place => place.sunError > settings.SunTolerance * (1f + 1e-3f))} with the sun off, {all.Count(place => place.skyError > settings.SkyTolerance * (1f + 1e-3f))} the sky");
                foreach (var walk in Walks(settings).Concat(HeldOut()))
                {
                    var there = optimizer.MeasureRoute(walk.Value, probes);
                    var back = optimizer.MeasureRoute(Enumerable.Reverse(walk.Value).ToList(), probes);
                    Assert.AreEqual(walk.Value.Count, there.Count);
                    lines.Add($"  {walk.Key}: {ProbeRoute.Of(there, settings.LeakTolerance)}");
                    lines.Add($"  {walk.Key}, back: {ProbeRoute.Of(back, settings.LeakTolerance)}");
                    // What the inspector says of the walk's worst point.
                    var worst = there.OrderByDescending(place => place.leak).First();
                    if (worst.leak <= 0f)
                        continue;
                    var hull = ProbeLayout.Hull.Build(probes.Select(probe => new ProbeCandidate { position = probe }).ToList(), UnityEditor.Lightmapping.Tetrahedralize);
                    var influence = ProbeInfluence.Of(worst.position, hull, scene.Build(), source => scene.Sources[source].architecture);
                    lines.AddRange(influence.Describe(source => scene.Sources[source].path).Select(line => "      " + line));
                }
            }
            TestContext.WriteLine(string.Join("\n", lines));
            System.IO.File.WriteAllText(System.IO.Path.Combine(Application.temporaryCachePath, "ProbeCornerWalks.txt"), string.Join("\n", lines));
        }

        // With no more probes than the street gets without the corners, the corners' probes leave fewer of the points failing
        // and no more taking light from behind a wall, on the places and on walks no place stands on; through the door and
        // round the hall no more points take light from behind a wall than without them.
        [Test]
        public void AtTheBudgetTheCornersFailFewerPointsAndLeakNoMore()
        {
            var scene = Street(out _, out _, out _);
            var without = new ProbeOutdoorSettings { SunDirection = Sun, Corners = false };
            var withoutProbes = Probes(scene, without, out var withoutOptimizer);
            var settings = new ProbeOutdoorSettings { SunDirection = Sun, MaxProbes = withoutProbes.Count };
            var probes = Probes(scene, settings, out var optimizer);
            Assert.LessOrEqual(probes.Count, withoutProbes.Count);
            var common = optimizer.Places.Where(place => place.user == null).Select(place => place.position)
                .Concat(HeldOut().Values.SelectMany(walk => walk)).ToList();
            float tolerance = settings.LeakTolerance * (1f + 1e-3f);
            var before = withoutOptimizer.MeasureRoute(common, withoutProbes);
            var after = optimizer.MeasureRoute(common, probes);
            var failures = new List<string>();
            int failedBefore = before.Count(place => place.Fails), failedAfter = after.Count(place => place.Fails);
            int leakedBefore = before.Count(place => place.leak > tolerance), leakedAfter = after.Count(place => place.leak > tolerance);
            if (failedAfter >= failedBefore)
                failures.Add($"{failedAfter} of {common.Count} points fail with the corners, {failedBefore} without");
            if (leakedAfter > leakedBefore)
                failures.Add($"{leakedAfter} points take light from behind a wall with the corners, {leakedBefore} without");
            if (after.Count(place => !place.inside) > 0)
                failures.Add($"{after.Count(place => !place.inside)} points outside the probes");
            var walks = Walks(settings).Concat(HeldOut()).Where(walk => walk.Key == "door" || walk.Key == "hall");
            foreach (var walk in walks)
            {
                var was = ProbeRoute.Of(withoutOptimizer.MeasureRoute(walk.Value, withoutProbes), settings.LeakTolerance);
                var now = ProbeRoute.Of(optimizer.MeasureRoute(walk.Value, probes), settings.LeakTolerance);
                if (now.Leaking > was.Leaking || now.Outside > 0)
                    failures.Add($"{walk.Key}: {now}; without the corners: {was}");
            }
            Assert.IsEmpty(failures, string.Join("\n", failures));
        }

        // No corner where a wall only looks broken: the seam where two meshes of a flat face meet, the 5 cm gap between two
        // modules, a pilaster .3 m deep, and a crate 2 m wide against a wall. North: two meshes over x 4..12 and 12..20,
        // z 20..30, a pilaster over x 14..14.4 on its south face; south: two modules over x 4..12 and 12.05..20, z 0..10, a crate
        // over x 8..10, z 10..12 against its north face. Only the buildings' ends (x 4 and 20) have corners: no place of a
        // corner and no point walked round one stands over x 7..17. The region is wide enough that the boxes' insides are
        // under GroundShare of the ground and not taken for it.
        [Test]
        public void ASeamAModuleGapAPilasterOrACrateMakeNoCorner()
        {
            var scene = new ProbeTestGeometry(Matrix4x4.identity);
            int ground = scene.Source("", true, "Ground", 40f, .1f);
            scene.Quad(new Vector3(-14f, 0f, -14f), new Vector3(-14f, 0f, 46f), new Vector3(38f, 0f, 46f), new Vector3(38f, 0f, -14f), ground);
            int west = scene.Source("", true, "North West", 8f, 9f);
            int east = scene.Source("", true, "North East", 8f, 9f);
            scene.Box(new Vector3(4f, 0f, 20f), new Vector3(12f, 9f, 30f), west);
            scene.Box(new Vector3(12f, 0f, 20f), new Vector3(20f, 9f, 30f), east);
            scene.Box(new Vector3(14f, 0f, 19.7f), new Vector3(14.4f, 9f, 20f), east);
            int module = scene.Source("", true, "South Module", 8f, 9f);
            scene.Box(new Vector3(4f, 0f, 0f), new Vector3(12f, 9f, 10f), module);
            scene.Box(new Vector3(12.05f, 0f, 0f), new Vector3(20f, 9f, 10f), module);
            int crate = scene.Source("", false, "Crate", 2f, 1.2f);
            scene.Box(new Vector3(8f, 0f, 10f), new Vector3(10f, 1.2f, 12f), crate);

            var settings = new ProbeOutdoorSettings { SunDirection = Sun };
            var geometry = scene.Build();
            var surface = ProbeOutdoorSurface.Build(geometry, new ProbeBox(new Vector3(-10f, -1f, -10f), new Vector3(34f, 12f, 42f)), null, null, settings, CancellationToken.None);
            surface.MarkCover(geometry, settings, CancellationToken.None);
            surface.MarkSun(geometry, scene.Sources, settings, CancellationToken.None);
            surface.Classify(geometry, scene.Sources, settings, CancellationToken.None);
            var start = settings.Copy();
            start.EdgeSpacing = 0f;
            var layout = new ProbeLayoutSettings { GlassIsolates = settings.GlassIsolates };
            var candidates = ProbeOutdoorPlacement.Place(surface, geometry, start, CancellationToken.None, out _,
                source => ProbeLayout.Separates(scene.Sources[source], layout));
            var corners = candidates.Where(candidate => candidate.reason != null
                && (candidate.reason.Contains(ProbeOutdoorPlacement.OuterCornerPrefix) || candidate.reason.Contains(ProbeOutdoorPlacement.InnerCornerPrefix))).ToList();
            var failures = corners.Where(candidate => candidate.position.x > 7f && candidate.position.x < 17f)
                .Select(candidate => $"{candidate.position}: {candidate.reason}")
                .Concat(surface.CornerPoints.Where(point => point.point.x > 7.5f && point.point.x < 16.5f).Select(point => $"walked {point.point}")).ToList();
            Assert.IsNotEmpty(corners, $"the buildings' ends have corners; {candidates.Count} candidates, {surface.CornerPoints.Count} walked, {surface.Spans.Length} spans, "
                + $"{surface.Spans.Count(ProbeOutdoorSurface.Open)} open: " + string.Join("; ", candidates.Select(c => c.reason).Distinct().Take(10)));
            Assert.IsEmpty(failures, string.Join("\n", failures.Take(20)));
        }

        // A probe the run would leave in a collider (here a box round the street under the deck, a trigger or a crate the
        // geometry does not hold) moves out of it, or goes when nothing within 2 m is free: none is left in one, and the
        // set is measured again after.
        [Test]
        public void NoProbeIsLeftInACollider()
        {
            var scene = Street(out _, out _, out _);
            var box = new Bounds(new Vector3(8f, 1.5f, 14f), new Vector3(3f, 3f, 3f));
            var settings = new ProbeOutdoorSettings { SunDirection = Sun };
            var probes = Probes(scene, settings, out var optimizer, out var candidates, point => box.Contains(point));
            var inBox = probes.Where(probe => box.Contains(probe)).ToList();
            Assert.IsEmpty(inBox, string.Join(", ", inBox));
            Assert.Greater(optimizer.Cleared + optimizer.ClearedOut, 0, "the box held probes to clear");
            Assert.AreEqual(probes.Count, optimizer.Curve[optimizer.Curve.Count - 1].Probes, "measured after clearing");
            Assert.IsTrue(candidates.Where(candidate => candidate.status == ProbeCandidateStatus.Accepted && candidate.reason.Contains("out of a collider"))
                .All(candidate => !box.Contains(candidate.position)));
        }

        private static ProbeOutdoorSurface ClearanceSurface(Vector3 origin, params ProbeBox[] excluded)
        {
            var region = new ProbeBox(origin - Vector3.one, origin + Vector3.one);
            var empty = new ProbeGeometryIndex(System.Array.Empty<ProbeTriangle>(), CancellationToken.None);
            return ProbeOutdoorSurface.Build(empty, region, null, null, new ProbeOutdoorSettings(), CancellationToken.None, excluded?.Select(box => (ProbeTurnedBox)box).ToList());
        }

        // The clearance's test is the final check's query (Physics.CheckSphere of 5 cm): a box on the default layer, solid or a
        // trigger the project's physics hits, moves the probe; never to an excluded place or next to a room's probe.
        [TestCase(false)]
        [TestCase(true)]
        public void ClearanceMovesProbesOutOfAWallAndRespectsExcludedDestinations(bool trigger)
        {
            bool hitTriggers = Physics.queriesHitTriggers;
            var obj = new GameObject("Probe clearance box");
            try
            {
                Physics.queriesHitTriggers = true;
                var from = new Vector3(3010f, 3020f, 3030f);
                obj.transform.position = from;
                var box = obj.AddComponent<BoxCollider>();
                box.size = Vector3.one * .12f;
                box.isTrigger = trigger;
                var solid = ProbeRun.ColliderTest(obj.scene);
                foreach (var at in new[] { from, from + Vector3.right * .10f, from + Vector3.right * .12f })
                    Assert.AreEqual(Physics.CheckSphere(at, .05f), solid(at), "the clearance and the final check are one query");
                Assert.IsTrue(solid(from + Vector3.right * .10f), "the probe sphere touches the box from outside");
                Assert.IsFalse(solid(from + Vector3.right * .12f));

                // The first free upward step is excluded, the downward step is next to a room probe.
                var excluded = new ProbeBox(from + new Vector3(-.05f, .06f, -.05f), from + new Vector3(.05f, 2.1f, .05f));
                var surface = ClearanceSurface(from, excluded);
                var room = from + Vector3.down * .2f;
                var settings = new ProbeOutdoorSettings();
                var optimizer = new ProbeOutdoorOptimizer(surface, null, null, settings, null, new[] { room }, CancellationToken.None) { Solid = solid };
                var probes = new List<ProbeCandidate> { new ProbeCandidate { position = from }, new ProbeCandidate { position = from } };
                foreach (string _ in optimizer.Clear(probes)) { }

                Assert.AreEqual(2, optimizer.Cleared);
                foreach (var probe in probes)
                {
                    Assert.AreEqual(ProbeCandidateStatus.Accepted, probe.status);
                    Assert.Greater(Vector3.Distance(box.ClosestPoint(probe.position), probe.position), .05f);
                    Assert.IsFalse(Physics.CheckSphere(probe.position, .05f));
                    Assert.IsFalse(surface.InExcluded(probe.position));
                    Assert.LessOrEqual(Vector3.Distance(probe.position, from), 2f);
                    Assert.GreaterOrEqual(Vector3.Distance(probe.position, room), settings.DuplicateDistance);
                }
                Assert.GreaterOrEqual(Vector3.Distance(probes[0].position, probes[1].position), settings.DuplicateDistance);
            }
            finally
            {
                Physics.queriesHitTriggers = hitTriggers;
                Object.DestroyImmediate(obj);
            }
        }

        // Level_Plan's BlurZone: a render effect's volume, a solid box on Ignore Raycast over the whole street. A probe in it
        // stays where it is; a probe in a wall within it moves out of the wall and stays in the volume.
        [TestCase(false)]
        [TestCase(true)]
        public void ClearanceLeavesAProbeInAnEffectsVolumeAndMovesOneOutOfAWall(bool trigger)
        {
            bool hitTriggers = Physics.queriesHitTriggers;
            var zone = new GameObject("BlurZone") { layer = 2 };
            var wall = new GameObject("Wall");
            try
            {
                Physics.queriesHitTriggers = true;
                var centre = new Vector3(4010f, 4020f, 4030f);
                zone.transform.position = centre;
                var volume = zone.AddComponent<BoxCollider>();
                volume.size = new Vector3(60f, 30f, 60f);
                volume.isTrigger = trigger;
                var inWall = centre + new Vector3(5f, 0f, 0f);
                wall.transform.position = inWall;
                wall.AddComponent<BoxCollider>().size = new Vector3(.3f, 3f, 3f);
                var solid = ProbeRun.ColliderTest(zone.scene);
                Assert.IsFalse(solid(centre), "an effect's volume is no wall");
                Assert.IsTrue(solid(inWall));
                foreach (var at in new[] { centre, inWall })
                    Assert.AreEqual(Physics.CheckSphere(at, .05f), solid(at), "the clearance and the final check are one query");

                var optimizer = new ProbeOutdoorOptimizer(ClearanceSurface(centre), null, null, new ProbeOutdoorSettings(), null, null, CancellationToken.None) { Solid = solid };
                var free = new ProbeCandidate { position = centre };
                var stuck = new ProbeCandidate { position = inWall };
                foreach (string _ in optimizer.Clear(new List<ProbeCandidate> { free, stuck })) { }

                Assert.AreEqual(ProbeCandidateStatus.Accepted, free.status);
                Assert.AreEqual(centre, free.position, "the probe in the volume is not moved");
                Assert.AreEqual(ProbeCandidateStatus.Accepted, stuck.status);
                Assert.AreEqual(1, optimizer.Cleared);
                Assert.AreEqual(0, optimizer.ClearedOut);
                Assert.IsFalse(Physics.CheckSphere(stuck.position, .05f), "out of the wall");
                Assert.IsTrue(volume.bounds.Contains(stuck.position), "still in the volume");
            }
            finally
            {
                Physics.queriesHitTriggers = hitTriggers;
                Object.DestroyImmediate(zone);
                Object.DestroyImmediate(wall);
            }
        }

        // Only transient objects in the runner's current scene: another untitled scene opened additively fails in batchmode,
        // and replacing or saving the current scene would discard or keep somebody else's edits. A solid box on the default
        // layer: what the clearance and the final check both see.
        private sealed class ClearancePhysics : System.IDisposable
        {
            private readonly List<GameObject> _objects = new List<GameObject>();
            private readonly bool _hitTriggers = Physics.queriesHitTriggers;
            public static readonly Vector3 Origin = new Vector3(3010f, 3020f, 3030f);

            public ClearancePhysics() => Physics.queriesHitTriggers = true;

            public BoxCollider Box(Vector3 at, Vector3 size)
            {
                var obj = new GameObject("Probe clearance test box");
                _objects.Add(obj);
                obj.transform.position = at;
                var box = obj.AddComponent<BoxCollider>();
                box.size = size;
                Physics.SyncTransforms();
                return box;
            }

            public void Dispose()
            {
                try
                {
                    foreach (var obj in _objects)
                        if (obj != null)
                            Object.DestroyImmediate(obj);
                    Physics.SyncTransforms();
                }
                finally { Physics.queriesHitTriggers = _hitTriggers; }
            }
        }

        // The final check of a written group.
        private static bool FinalCheck(Vector3 point) => Physics.CheckSphere(point, .05f);

        [Test]
        public void ClearanceCannotMoveIntoRenderGeometryWithoutACollider()
        {
            using var physics = new ClearancePhysics();
            var from = ClearancePhysics.Origin;
            var box = physics.Box(from, Vector3.one * .12f);
            var rendered = new ProbeTestGeometry(Matrix4x4.identity);
            int canopy = rendered.Source("", true, "Render-only canopy", 2f, .32f);
            rendered.Box(from + new Vector3(-1f, .18f, -1f), from + new Vector3(1f, .5f, 1f), canopy);
            var geometry = rendered.Build();
            var settings = new ProbeOutdoorSettings();
            Assert.IsTrue(FinalCheck(from));
            Assert.IsFalse(FinalCheck(from + Vector3.up * .2f), "physics alone accepts the upward move");
            Assert.IsTrue(geometry.IsFree(from, settings.MinClearance));
            Assert.IsFalse(geometry.IsFree(from + Vector3.up * .2f, settings.MinClearance));
            var optimizer = new ProbeOutdoorOptimizer(ClearanceSurface(from), geometry, rendered.Sources, settings, null, null, CancellationToken.None)
            {
                Solid = ProbeRun.ColliderTest(box.gameObject.scene),
            };
            var probe = new ProbeCandidate { position = from };
            foreach (string _ in optimizer.Clear(new List<ProbeCandidate> { probe })) { }

            Assert.AreEqual(ProbeCandidateStatus.Accepted, probe.status);
            Assert.AreEqual(from + Vector3.down * .2f, probe.position, "the next direction at the same distance");
            Assert.IsFalse(FinalCheck(probe.position));
            Assert.IsTrue(geometry.IsFree(probe.position, settings.MinClearance));
        }

        // The real scene's supports inside Volvol_Truck: its collider is a concave MeshCollider, which the physics query takes
        // for a surface, so a point deep inside it touches nothing. Its model is closed: a probe inside a closed body of the
        // seen geometry is moved out like one in a collider.
        [Test]
        public void ClearanceMovesAProbeOutOfAClosedModelThePhysicsDoesNotSee()
        {
            var from = new Vector3(5000f, 7000f, 5000f);
            var rendered = new ProbeTestGeometry(Matrix4x4.identity);
            int truck = rendered.Source("", false, "Volvol_Truck", 2f, 1f);
            rendered.Box(from - new Vector3(1f, .5f, .5f), from + new Vector3(1f, .5f, .5f), truck);
            var geometry = rendered.Build();
            var settings = new ProbeOutdoorSettings();
            Assert.IsTrue(ProbeCandidateGenerator.InsideSolid(geometry, from, Quaternion.identity));
            var optimizer = new ProbeOutdoorOptimizer(ClearanceSurface(from), geometry, rendered.Sources, settings, null, null, CancellationToken.None)
            {
                Solid = point => false,
            };
            Assert.IsTrue(optimizer.Occupied(from));
            var probe = new ProbeCandidate { position = from, reason = "Support in a room: test" };
            foreach (string _ in optimizer.Clear(new List<ProbeCandidate> { probe })) { }

            Assert.AreEqual(ProbeCandidateStatus.Accepted, probe.status, probe.check);
            Assert.IsFalse(ProbeCandidateGenerator.InsideSolid(geometry, probe.position, Quaternion.identity), $"out of the truck: {probe.position - from}");
            Assert.IsTrue(geometry.IsFree(probe.position, settings.MinClearance));
            Assert.AreEqual(1, optimizer.Cleared);
            var outside = from + Vector3.up * 1.5f;
            Assert.IsFalse(optimizer.Occupied(outside), "over the truck a probe stands");
        }

        [Test]
        public void ClearanceYieldsWhileEveryRealColliderEscapeIsExcluded()
        {
            using var physics = new ClearancePhysics();
            var from = ClearancePhysics.Origin;
            var box = physics.Box(from, Vector3.one * .12f);
            var solid = ProbeRun.ColliderTest(box.gameObject.scene);
            Assert.IsTrue(FinalCheck(from));
            int calls = 0;
            var excluded = new ProbeBox(from - Vector3.one * 3f, from + Vector3.one * 3f);
            var optimizer = new ProbeOutdoorOptimizer(ClearanceSurface(from, excluded), null, null, new ProbeOutdoorSettings(), null, null, CancellationToken.None)
            {
                Solid = point => { calls++; return solid(point); },
            };
            var probe = new ProbeCandidate { position = from };
            int steps = optimizer.Clear(new List<ProbeCandidate> { probe }).Count();
            Assert.GreaterOrEqual(steps, 2, "excluded attempts yield too, though they need no physics query");
            Assert.AreEqual(1, calls, "only the first overlap needs physics; every destination is excluded");
            Assert.AreEqual(ProbeCandidateStatus.Rejected, probe.status);
            Assert.AreEqual(from, probe.position);
            Assert.AreEqual(1, optimizer.ClearedOut);
            Assert.AreEqual(0, optimizer.Cleared);
        }

        [TestCase(false, 3.8f, 2f)]
        [TestCase(false, 4.2f, 0f)]
        [TestCase(true, 15.8f, 8f)]
        [TestCase(true, 16.2f, 0f)]
        public void RealColliderClearanceKeepsMovementLimitsAndDirectionOrder(bool shell, float boxSize, float expectedDistance)
        {
            using var physics = new ClearancePhysics();
            var from = ClearancePhysics.Origin + Vector3.right;
            var box = physics.Box(from, Vector3.one * boxSize);
            Assert.IsTrue(FinalCheck(from));
            var optimizer = new ProbeOutdoorOptimizer(ClearanceSurface(ClearancePhysics.Origin), null, null, new ProbeOutdoorSettings(), null, null, CancellationToken.None)
            {
                Solid = ProbeRun.ColliderTest(box.gameObject.scene),
            };
            var probe = new ProbeCandidate { position = from, reason = shell ? ProbeOutdoorOptimizer.EnvelopeReason : "street" };
            foreach (string _ in optimizer.Clear(new List<ProbeCandidate> { probe })) { }
            Assert.AreEqual(expectedDistance > 0f ? ProbeCandidateStatus.Accepted : ProbeCandidateStatus.Rejected, probe.status);
            Assert.AreEqual(from + expectedDistance * (shell ? Vector3.right : Vector3.up), probe.position);
            Assert.AreEqual(expectedDistance > 0f ? 1 : 0, optimizer.Cleared);
            Assert.AreEqual(expectedDistance > 0f ? 0 : 1, optimizer.ClearedOut);
            if (expectedDistance > 0f)
                Assert.IsFalse(FinalCheck(probe.position));
        }

        [TestCase(-1)] // more than one batch to the end
        [TestCase(0)] // cancelled before the scan
        [TestCase(100)] // cancelled while scanning
        [TestCase(300)] // cancelled after some destinations were reserved
        public void RealColliderClearanceIsBatchedAndCancellationPublishesNothing(int cancelAfterQueries)
        {
            using var physics = new ClearancePhysics();
            using var cancel = new CancellationTokenSource();
            var from = ClearancePhysics.Origin;
            var box = physics.Box(from + Vector3.right * 63.5f, new Vector3(130f, .12f, .12f));
            var solid = ProbeRun.ColliderTest(box.gameObject.scene);
            var probes = Enumerable.Range(0, 128).Select(i => new ProbeCandidate { position = from + Vector3.right * i, reason = "street" }).ToList();
            var positions = probes.Select(probe => probe.position).ToArray();
            Assert.IsTrue(positions.All(FinalCheck), "the collider holds every probe at first");
            int calls = 0, thread = Thread.CurrentThread.ManagedThreadId, batches = 0;
            var optimizer = new ProbeOutdoorOptimizer(null, null, null, new ProbeOutdoorSettings(), null, null, cancel.Token)
            {
                Solid = point =>
                {
                    Assert.AreEqual(thread, Thread.CurrentThread.ManagedThreadId, "Unity physics stays on the editor thread");
                    calls++;
                    return solid(point);
                },
            };
            using var steps = optimizer.Clear(probes).GetEnumerator();
            Assert.IsTrue(steps.MoveNext());
            Assert.AreEqual(0, calls, "the first progress step comes before the scan");
            while (cancelAfterQueries < 0 || calls < cancelAfterQueries)
            {
                int before = calls;
                bool more = steps.MoveNext();
                Assert.LessOrEqual(calls - before, ProbeOutdoorOptimizer.ClearBatchSize);
                if (!more)
                {
                    Assert.Less(cancelAfterQueries, 0, "the cancellation point comes before the end");
                    break;
                }
                Assert.Less(++batches, 100, "the clearance ends in bounded batches");
                CollectionAssert.AreEqual(positions, probes.Select(probe => probe.position), "no partial result between batches");
                Assert.AreEqual(0, optimizer.Cleared + optimizer.ClearedOut);
            }

            if (cancelAfterQueries >= 0)
            {
                int atCancel = calls;
                cancel.Cancel();
                Assert.Throws<System.OperationCanceledException>(() => steps.MoveNext());
                Assert.AreEqual(atCancel, calls, "no physics query after cancellation");
                Assert.AreEqual(0, optimizer.Cleared + optimizer.ClearedOut);
                CollectionAssert.AreEqual(positions, probes.Select(probe => probe.position));
                Assert.IsTrue(probes.All(probe => probe.status == ProbeCandidateStatus.Accepted && probe.reason == "street"));
            }
            else
            {
                Assert.Greater(batches, 1);
                Assert.AreEqual(probes.Count, optimizer.Cleared);
                Assert.AreEqual(0, optimizer.ClearedOut);
                for (int i = 0; i < probes.Count; i++)
                {
                    Assert.AreEqual(ProbeCandidateStatus.Accepted, probes[i].status);
                    Assert.AreEqual(positions[i] + Vector3.up * .2f, probes[i].position);
                    Assert.IsFalse(FinalCheck(probes[i].position));
                }
            }
        }

        [Test]
        public void ClearanceRejectsAProbeWhenEveryEscapeIsExcluded()
        {
            var excluded = new ProbeBox(Vector3.one * -3f, Vector3.one * 3f);
            var optimizer = new ProbeOutdoorOptimizer(ClearanceSurface(Vector3.zero, excluded), null, null, new ProbeOutdoorSettings(), null, null, CancellationToken.None)
            {
                Solid = point => point == Vector3.zero,
            };
            var probe = new ProbeCandidate { position = Vector3.zero };
            foreach (string _ in optimizer.Clear(new List<ProbeCandidate> { probe })) { }
            Assert.AreEqual(ProbeCandidateStatus.Rejected, probe.status);
            Assert.AreEqual(0, optimizer.Cleared);
            Assert.AreEqual(1, optimizer.ClearedOut);
        }

        [TestCase(false, 1.99f, 2f)]
        [TestCase(false, 2.01f, 0f)]
        [TestCase(true, 7.99f, 8f)]
        [TestCase(true, 8.01f, 0f)]
        public void ClearanceKeepsTheOrdinaryAndShellSearchLimits(bool shell, float blockedRadius, float expectedDistance)
        {
            var from = Vector3.right;
            var optimizer = new ProbeOutdoorOptimizer(ClearanceSurface(Vector3.zero), null, null, new ProbeOutdoorSettings(), null, null, CancellationToken.None)
            {
                Solid = point => Vector3.Distance(point, from) < blockedRadius,
            };
            var probe = new ProbeCandidate { position = from, reason = shell ? ProbeOutdoorOptimizer.EnvelopeReason : "street" };
            foreach (string _ in optimizer.Clear(new List<ProbeCandidate> { probe })) { }
            Assert.AreEqual(expectedDistance > 0 ? ProbeCandidateStatus.Accepted : ProbeCandidateStatus.Rejected, probe.status);
            Assert.AreEqual(from + expectedDistance * (shell ? Vector3.right : Vector3.up), probe.position);
        }

        [TestCase(100)]
        [TestCase(300)]
        public void CancellingDuringScanOrRelocationDiscardsPendingChanges(int cancelAfterQueries)
        {
            using var cancel = new CancellationTokenSource();
            int calls = 0, thread = Thread.CurrentThread.ManagedThreadId;
            var probes = Enumerable.Range(0, 128).Select(i => new ProbeCandidate { position = Vector3.right * i, reason = "street" }).ToList();
            var optimizer = new ProbeOutdoorOptimizer(null, null, null, new ProbeOutdoorSettings(), null, null, cancel.Token)
            {
                Solid = point =>
                {
                    Assert.AreEqual(thread, Thread.CurrentThread.ManagedThreadId);
                    calls++;
                    return point.x != 0f || point.y == 0f;
                },
            };
            using var steps = optimizer.Clear(probes).GetEnumerator();
            while (calls < cancelAfterQueries)
            {
                int before = calls;
                Assert.IsTrue(steps.MoveNext());
                Assert.LessOrEqual(calls - before, ProbeOutdoorOptimizer.ClearBatchSize);
            }
            int atCancel = calls;
            cancel.Cancel();
            Assert.Throws<System.OperationCanceledException>(() => steps.MoveNext());
            Assert.AreEqual(atCancel, calls);
            Assert.AreEqual(0, optimizer.Cleared + optimizer.ClearedOut);
            for (int i = 0; i < probes.Count; i++)
            {
                Assert.AreEqual(Vector3.right * i, probes[i].position);
                Assert.AreEqual(ProbeCandidateStatus.Accepted, probes[i].status);
                Assert.AreEqual("street", probes[i].reason);
            }
        }

        // A budget so tight the trimming runs out of probes it may take out with no harm and takes the least leant on whatever
        // they harm: the corners' probes stay (the set stays over the budget by what only they hold, and says so), and walking
        // round the outer corner takes no light from behind the building.
        [Test]
        public void TheBudgetTakesNoCornerProbeOutUnchecked()
        {
            var scene = Street(out _, out _, out _);
            var loose = new ProbeOutdoorSettings { SunDirection = Sun };
            Probes(scene, loose, out _, out var start);
            int pinned = start.Count(candidate => candidate.status == ProbeCandidateStatus.Accepted && ProbeOutdoorPlacement.Pinned(candidate));
            Assert.Greater(pinned, 0, "the street has corners and a door");
            // From a little over the pinned probes the budget comes down until the set it keeps was trimmed whatever that harmed
            // (how far depends on how many repairs the street takes; a cycle that was undone does not count).
            ProbeOutdoorSettings settings = null;
            List<Vector3> probes = null;
            ProbeOutdoorOptimizer optimizer = null;
            List<ProbeCandidate> candidates = null;
            for (int budget = pinned + 4; budget > pinned - 40; budget -= 4)
            {
                settings = new ProbeOutdoorSettings { SunDirection = Sun, MaxProbes = budget };
                probes = Probes(scene, settings, out optimizer, out candidates);
                if (optimizer.ForcedTrims > 0)
                    break;
            }
            Assert.Greater(optimizer.ForcedTrims, 0, "the budget took probes out whatever they harmed");
            var turns = candidates.Where(candidate => candidate.reason.StartsWith(ProbeOutdoorPlacement.OuterCornerPrefix + ", at the turn")).ToList();
            Assert.IsNotEmpty(turns);
            // Taken out with the harm checked (a place that leant on it failing put it back) a corner's probe may be; unchecked never.
            var lost = candidates.Where(candidate => candidate.reason.Contains(ProbeOutdoorOptimizer.TrimmedOutForced) && ProbeOutdoorPlacement.Pinned(candidate)).ToList();
            Assert.IsTrue(candidates.Any(candidate => candidate.reason.Contains(ProbeOutdoorOptimizer.TrimmedOutForced)), "some probes went unchecked");
            // Which of them the checked passes took depends on what else stands by the turn (the probes along a cover's edge are
            // no longer cleaned up, so a turn's own may be the ones no place leans on): the walk round the corner below is what
            // must not take light through the wall for it.
            string gone = string.Join("\n", turns.Where(candidate => candidate.status != ProbeCandidateStatus.Accepted)
                .Select(candidate => $"{candidate.position}: {candidate.reason}"));
            Assert.IsEmpty(lost, string.Join("\n", lost.Select(candidate => $"{candidate.position}: {candidate.reason}")));
            Assert.AreEqual(System.Math.Max(0, probes.Count - settings.MaxProbes), optimizer.KeptOverBudget);
            if (optimizer.KeptOverBudget > 0)
                StringAssert.Contains("kept rather than taken out unchecked", ProbeRun.OptimizerNote(optimizer, settings, 0));
            foreach (bool back in new[] { false, true })
            {
                var walk = Walks(settings)["outer corner"];
                var route = ProbeRoute.Of(optimizer.MeasureRoute(back ? Enumerable.Reverse(walk).ToList() : walk, probes), settings.LeakTolerance);
                Assert.AreEqual(0, route.Leaking, $"outer corner{(back ? ", back" : "")}: {route}\nturn probes taken out, budget {settings.MaxProbes}:\n{gone}");
            }
        }

        // The hall's probes by its door (the jambs inside, low and high, and the outer face), as the rooms' placement leaves
        // them, with the open space's at the budget: the points checked by the door stand in the hall, and no more of them
        // fail than when the open space is placed without them.
        [Test]
        public void TheStreetsProbesFailNoMorePointsInTheHallByItsDoor()
        {
            var scene = Street(out _, out _, out _);
            var openings = new List<Vector3>();
            foreach (float x in new[] { 14.2f, 15.3f })
                foreach (float y in new[] { .5f, 1.9f })
                {
                    openings.Add(new Vector3(x, y, 9.4f));
                    openings.Add(new Vector3(x, y, 10.3f));
                }
            var rooms = openings.Concat(new[] { new Vector3(5f, .5f, 1f), new Vector3(19f, .5f, 1f), new Vector3(5f, 3.5f, 9f), new Vector3(19f, 3.5f, 9f), new Vector3(12f, 3.5f, 5f) }).ToList();
            var settings = AtTheBudgetWithoutCorners(scene, out _);
            var interiors = new[] { new ProbeBox(new Vector3(4f, 0f, 0f), new Vector3(20f, 4.3f, 10f)) };
            var probes = Probes(scene, settings, out var optimizer, out _, null, rooms, openings, interiors);
            Assert.IsNotEmpty(optimizer.RoomChecks);
            // The hall and its doorway, to the wall's outer face and the threshold over it.
            var hall = new Bounds(new Vector3(12f, 2f, 5.15f), new Vector3(15.4f, 4f, 10.3f));
            var astray = optimizer.RoomChecks.Where(check => !hall.Contains(check.position)).Select(check => check.position.ToString()).ToList();
            Assert.IsEmpty(astray, string.Join(", ", astray));
            var blindProbes = Probes(scene, settings, out _, out _, null, rooms, null, interiors);
            int failing = optimizer.MeasureRoute(optimizer.RoomChecks.Select(check => check.position).ToList(), probes).Count(place => place.Fails);
            int failingBlind = optimizer.MeasureRoute(optimizer.RoomChecks.Select(check => check.position).ToList(), blindProbes).Count(place => place.Fails);
            Assert.LessOrEqual(failing, failingBlind, $"{optimizer.RoomChecks.Count} points by the door; taken back {optimizer.TakenBackForRooms}");
        }

        // Two storeys: a slab .3 thick 3 m up over x 10..22, z 10..22 on four pillars, walls under its west and east edges, a
        // covered street under it and its top open to the sky.
        internal static ProbeTestGeometry TwoStoreys()
        {
            var scene = new ProbeTestGeometry(Matrix4x4.identity);
            int ground = scene.Source("", true, "Ground", 48f, .1f);
            scene.Quad(new Vector3(-4f, 0f, -4f), new Vector3(-4f, 0f, 44f), new Vector3(44f, 0f, 44f), new Vector3(44f, 0f, -4f), ground);
            int slab = scene.Source("", true, "Slab", 12f, 3.3f);
            scene.Box(new Vector3(10f, 3f, 10f), new Vector3(22f, 3.3f, 22f), slab);
            scene.Box(new Vector3(10f, 0f, 10f), new Vector3(10.3f, 3f, 22f), slab);
            scene.Box(new Vector3(21.7f, 0f, 10f), new Vector3(22f, 3f, 22f), slab);
            foreach (var (x, z) in new[] { (12f, 12f), (19.6f, 12f), (12f, 19.6f), (19.6f, 19.6f) })
                scene.Box(new Vector3(x, 0f, z), new Vector3(x + .4f, 3f, z + .4f), slab);
            // A ramp up to its top from the east.
            int ramp = scene.Source("", true, "Ramp", 9f, 3.3f);
            scene.Quad(new Vector3(22f, 3.3f, 14f), new Vector3(22f, 3.3f, 18f), new Vector3(31f, 0f, 18f), new Vector3(31f, 0f, 14f), ramp);
            return scene;
        }

        // Probes of one storey weigh through the slab in the other's points no more than the tolerance: at the places under it
        // and on it, and walking across either. The weight through the slab: of the probes whose line to the point meets its
        // underside or its top (Unity's tetrahedron, ProbeInfluence). The places a metre apart: the band at the slab's rim
        // between places two metres apart is not seen by the check.
        [Test]
        public void NoLightComesThroughTheSlabBetweenTwoStoreys()
        {
            var scene = TwoStoreys();
            var settings = new ProbeOutdoorSettings { SunDirection = Sun, TargetBadShare = 0f, MeasureStep = 1f };
            var probes = Probes(scene, settings, out var optimizer);
            var plan = new Bounds(new Vector3(16f, 3.15f, 16f), new Vector3(11.4f, 20f, 11.4f));
            var over = optimizer.Places.Where(place => place.user == null && place.inside && plan.Contains(place.position)).Select(place => place.position).ToList();
            Assert.IsTrue(over.Any(point => point.y < 3f) && over.Any(point => point.y > 3.3f), "places under the slab and on it");
            var hull = ProbeLayout.Hull.Build(probes.Select(probe => new ProbeCandidate { position = probe }).ToList(), UnityEditor.Lightmapping.Tetrahedralize);
            var geometry = scene.Build();
            var points = over.Select(point => ("place", point)).ToList();
            foreach (float y in new[] { settings.MeasureHeight, 3.3f + settings.MeasureHeight })
                points.AddRange(Walk(y, new Vector2(16f, 10.8f), new Vector2(16f, 21.2f)).Select(point => ("walk", point)));
            var failures = new List<string>();
            foreach (var (what, point) in points)
            {
                var influence = ProbeInfluence.Of(point, hull, geometry, source => scene.Sources[source].architecture);
                float through = influence.Corners.Where(corner => corner.blocked && plan.Contains(corner.hit)
                    && (Mathf.Abs(corner.hit.y - 3f) < .02f || Mathf.Abs(corner.hit.y - 3.3f) < .02f)).Sum(corner => corner.weight);
                if (!influence.Inside || through > settings.LeakTolerance + 1e-4f)
                    failures.Add($"{what} {point}: through the slab {through:0.000}\n  " + string.Join("\n  ", influence.Describe(source => scene.Sources[source].path).Take(5)));
            }
            Assert.IsEmpty(failures, $"{failures.Count} of {points.Count} points\n" + string.Join("\n", failures.Take(10)));
        }

        // A place under the slab half a metre from its north rim, lit through the slab's underside from above: the support goes
        // under the slab where the line crosses it, at the place's level. Taken as a wall, a face tilted a little north would
        // send it CornerOffset north of the crossing, past the rim into the open.
        [Test]
        public void ASlabsSupportStandsUnderItWhereTheLineCrossesIt()
        {
            var scene = TwoStoreys();
            var settings = new ProbeOutdoorSettings { SunDirection = Sun };
            Probes(scene, settings, out var optimizer);
            var surface = optimizer.Surface;
            var place = optimizer.Places.Where(candidate => candidate.span >= 0 && candidate.position.y < 3f && candidate.position.x > 13f && candidate.position.x < 19f && candidate.position.z < 22f)
                .OrderBy(candidate => Mathf.Abs(candidate.position.z - 21.5f)).First();
            Assert.Greater(place.position.z, 20f, $"a place by the rim: {place.position}");
            place.leakHit = new Vector3(place.position.x, 3f, 21.6f);
            place.leakFace = Vector3.forward;
            bool UnderTheSlab(int span)
            {
                var center = surface.ColumnCenter(surface.ColumnOfSpans()[span]);
                return center.z < 22f && surface.Spans[span].ceiling <= 3.01f;
            }

            place.leakSlab = false;
            Assert.IsTrue(optimizer.Support(place, out int asWall));
            Assert.IsFalse(UnderTheSlab(asWall), "taken as a wall the support leaves the slab");
            place.leakSlab = true;
            Assert.IsTrue(optimizer.Support(place, out int asSlab));
            Assert.IsTrue(UnderTheSlab(asSlab), $"under the slab: column at {surface.ColumnCenter(surface.ColumnOfSpans()[asSlab])}, ceiling {surface.Spans[asSlab].ceiling}");
            Assert.AreEqual(surface.ColumnAt(place.leakHit), surface.ColumnOfSpans()[asSlab], "where the line crosses it");
        }

        // Level_Plan's west vestibule (Buliding_C_Hole): the point at (46.125, 18.434, -76.875) took 0.18 of its light from
        // behind the ceiling (0.13, a probe of the storey above) and a wall (0.06). Its floor 17.78, the ceiling's underside
        // 19.99 and top 20.29, the wall's face at x 47.24; the four probes of its tetrahedron as the rooms' placement left them.
        // The rooms' rule for a slab puts a column under the ceiling where the line to the probe above crosses it, at the
        // point's level: with it the point takes no more than the tolerance from behind the ceiling and the wall.
        [Test]
        public void TheVestibulesPointTakesNoLightFromTheStoreyAbove()
        {
            var scene = new ProbeTestGeometry(Matrix4x4.identity);
            int shell = scene.Source("Area_1_4_Vestibule_West", true, "SM_Buliding_C_Hole_Vestibule_West", 6f, .3f);
            scene.Box(new Vector3(42f, 17.48f, -80f), new Vector3(47.24f, 17.78f, -73f), shell);
            scene.Box(new Vector3(42f, 19.99f, -80f), new Vector3(47.24f, 20.29f, -73f), shell);
            scene.Box(new Vector3(47.24f, 17.48f, -80f), new Vector3(47.54f, 20.29f, -73f), shell);
            var geometry = scene.Build();
            var point = new Vector3(46.125f, 18.4337349f, -76.875f);
            var probes = new List<Vector3>
            {
                new Vector3(47f, 18.06f, -76f), new Vector3(48.5f, 20.44f, -78f), new Vector3(46f, 17.93f, -77f), new Vector3(45.5f, 20.73f, -76f),
                // The rest of the vestibule's and the storey above's probes round it.
                new Vector3(43f, 17.93f, -79f), new Vector3(43f, 19.84f, -79f), new Vector3(43f, 17.93f, -74f), new Vector3(43f, 19.84f, -74f),
                new Vector3(47f, 19.84f, -79f), new Vector3(47f, 17.93f, -79f), new Vector3(47f, 19.84f, -74f),
                new Vector3(43f, 20.73f, -76f), new Vector3(46f, 21.5f, -79f), new Vector3(46f, 21.5f, -73.5f),
            };
            bool Separates(int source) => scene.Sources[source].architecture;
            float Leak(List<Vector3> set) => ProbeInfluence.Of(point, ProbeLayout.Hull.Build(set.Select(p => new ProbeCandidate { position = p }).ToList(),
                UnityEditor.Lightmapping.Tetrahedralize), geometry, Separates).BlockedWeight;
            float before = Leak(probes);
            Assert.Greater(before, .1f, "the point takes light from behind the ceiling as on the level");

            // The probe above weighs most: the line to it meets the ceiling's underside.
            var above = new Vector3(45.5f, 20.73f, -76f);
            var direction = (above - point).normalized;
            Assert.IsTrue(geometry.Ray(point, direction, (above - point).magnitude, out var hit, Separates));
            var normal = Vector3.Dot(hit.normal, direction) > 0f ? -hit.normal : hit.normal;
            (float, float)? Level(Vector3 at) =>
                geometry.Ray(at, Vector3.down, 5f, out var down, Separates) && geometry.Ray(at, Vector3.up, 5f, out var up, Separates) ? (down.point.y, up.point.y) : ((float, float)?)null;
            Assert.IsTrue(ProbeLayout.SlabColumn(point, hit.point, normal, Level, new ProbeCandidateSettings().Offset, out var low, out var high));
            Assert.Less(high.y, 19.99f, "under the ceiling");
            Assert.Greater(low.y, 17.78f, "over the floor");
            Assert.AreEqual(hit.point.x, low.x, 1e-4f);
            Assert.AreEqual(hit.point.z, low.z, 1e-4f);
            float after = Leak(probes.Concat(new[] { low, high }).ToList());
            Assert.LessOrEqual(after, .1f, $"from behind the ceiling and the wall: {before:0.000} → {after:0.000}");
        }

        // A closed room on the street with its probes a couple of metres in from the walls: the points round them by the walls
        // fall in tetrahedra with the street's probes outside. The last step puts supports in the room until fewer of them
        // take light through the wall; without it none is put.
        [Test]
        public void TheLastStepPutsSupportsInARoomTheStreetLightsThroughItsWall()
        {
            var scene = new ProbeTestGeometry(Matrix4x4.identity);
            int ground = scene.Source("", true, "Ground", 48f, .1f);
            scene.Quad(new Vector3(-4f, 0f, -4f), new Vector3(-4f, 0f, 44f), new Vector3(44f, 0f, 44f), new Vector3(44f, 0f, -4f), ground);
            int walls = scene.Source("Area_Test", true, "Walls", 10f, 3.3f);
            scene.Box(new Vector3(24f, 0f, 24f), new Vector3(24.3f, 3f, 36f), walls);
            scene.Box(new Vector3(35.7f, 0f, 24f), new Vector3(36f, 3f, 36f), walls);
            scene.Box(new Vector3(24.3f, 0f, 24f), new Vector3(35.7f, 3f, 24.3f), walls);
            scene.Box(new Vector3(24.3f, 0f, 35.7f), new Vector3(35.7f, 3f, 36f), walls);
            scene.Box(new Vector3(24f, 3f, 24f), new Vector3(36f, 3.3f, 36f), walls);
            var room = new ProbeBox(new Vector3(24f, 0f, 24f), new Vector3(36f, 3.3f, 36f));
            var rooms = new List<Vector3>();
            foreach (float x in new[] { 27f, 33f })
                foreach (float z in new[] { 27f, 33f })
                    foreach (float y in new[] { .8f, 2.4f })
                        rooms.Add(new Vector3(x, y, z));

            var settings = new ProbeOutdoorSettings { SunDirection = Sun };
            Probes(scene, settings, out var optimizer, out var candidates, rooms: rooms, interiors: new[] { room });
            Assert.Greater(optimizer.RoomPoints.Count, 0, "points round the room's probes");
            Assert.Greater(optimizer.RoomPointsBadFirst, 0, "the street's probes light some of them through the wall");
            Assert.Greater(optimizer.Supports, 0);
            Assert.Less(optimizer.Curve[optimizer.Curve.Count - 1].RoomPointsBad, optimizer.RoomPointsBadFirst);
            var supports = candidates.Where(candidate => candidate.status == ProbeCandidateStatus.Accepted && candidate.reason.StartsWith(ProbeOutdoorOptimizer.ComposePrefix)).ToList();
            Assert.AreEqual(optimizer.Supports, supports.Count);
            Assert.IsTrue(supports.All(support => support.position.x > 24.3f && support.position.x < 35.7f && support.position.z > 24.3f && support.position.z < 35.7f && support.position.y < 3f),
                "in the room: " + string.Join(", ", supports.Select(support => support.position)));
            Assert.IsTrue(supports.All(ProbeOutdoorPlacement.Pinned), "the budget does not take them out unchecked");

            var off = settings.Copy();
            off.Compose = false;
            Probes(scene, off, out var without, out _, rooms: rooms, interiors: new[] { room });
            Assert.AreEqual(0, without.Supports);
            Assert.AreEqual(-1, without.RoomPointsBadFirst);
        }

        // The same room where no support may stand at a point the street lights through the wall (a small collider at each):
        // the last step puts its supports at the room's points round them that pass, and repairs them from there (Level_Plan:
        // a landing lit through its wall from a roof's rim, where a support over the lit points cuts the rim's probe off).
        [Test]
        public void TheLastStepPutsASupportAtARoomsPointThatPasses()
        {
            var scene = new ProbeTestGeometry(Matrix4x4.identity);
            int ground = scene.Source("", true, "Ground", 48f, .1f);
            scene.Quad(new Vector3(-4f, 0f, -4f), new Vector3(-4f, 0f, 44f), new Vector3(44f, 0f, 44f), new Vector3(44f, 0f, -4f), ground);
            int walls = scene.Source("Area_Test", true, "Walls", 10f, 3.3f);
            scene.Box(new Vector3(24f, 0f, 24f), new Vector3(24.3f, 3f, 36f), walls);
            scene.Box(new Vector3(35.7f, 0f, 24f), new Vector3(36f, 3f, 36f), walls);
            scene.Box(new Vector3(24.3f, 0f, 24f), new Vector3(35.7f, 3f, 24.3f), walls);
            scene.Box(new Vector3(24.3f, 0f, 35.7f), new Vector3(35.7f, 3f, 36f), walls);
            scene.Box(new Vector3(24f, 3f, 24f), new Vector3(36f, 3.3f, 36f), walls);
            var room = new ProbeBox(new Vector3(24f, 0f, 24f), new Vector3(36f, 3.3f, 36f));
            var rooms = new List<Vector3>();
            foreach (float x in new[] { 27f, 33f })
                foreach (float z in new[] { 27f, 33f })
                    foreach (float y in new[] { .8f, 2.4f })
                        rooms.Add(new Vector3(x, y, z));

            var settings = new ProbeOutdoorSettings { SunDirection = Sun };
            Probes(scene, settings, out var first, out _, rooms: rooms, interiors: new[] { room });
            var lit = first.RoomPointsFailingFirst;
            Assert.Greater(lit.Count, 0, "the street's probes light some of the room's points through the wall");
            Assert.AreEqual(first.RoomPointsBadFirst, lit.Count);
            bool AtALitPoint(Vector3 at) => lit.Any(point => (point - at).sqrMagnitude < .05f * .05f);

            Probes(scene, settings, out var optimizer, out var candidates, solid: AtALitPoint, rooms: rooms, interiors: new[] { room });
            Assert.AreEqual(lit.Count, optimizer.RoomPointsBadFirst, "the same points fail before the last step");
            var supports = candidates.Where(candidate => candidate.status == ProbeCandidateStatus.Accepted && candidate.reason.StartsWith(ProbeOutdoorOptimizer.ComposePrefix)).ToList();
            Assert.Greater(supports.Count, 0, "supports at the room's points that pass");
            Assert.IsTrue(supports.All(support => support.position.x > 24.3f && support.position.x < 35.7f && support.position.z > 24.3f
                && support.position.z < 35.7f && support.position.y < 3f), "in the room: " + string.Join(", ", supports.Select(support => support.position)));
            Assert.Less(optimizer.Curve[optimizer.Curve.Count - 1].RoomPointsBad, lit.Count);
        }

        // Points along a wall lit through it by a probe behind it: the support stands at the failing point nearest that probe,
        // among the points it is for; with none free, at the rooms' other point nearest it, not in the points' middle, where
        // those between it and the wall would still make tetrahedra with the probe behind it.
        [Test]
        public void ASupportStandsAtItsFailingPointNearestTheProbeBehindTheWall()
        {
            var behind = new Vector3(0f, 2.5f, 1.5f);
            var spots = new List<Vector3>();
            for (float z = -2f; z <= .01f; z += .5f)
                for (float x = -1f; x <= 1.01f; x += .5f)
                    spots.Add(new Vector3(x, 1.9f, z));
            var failing = spots.Where(at => at.z < -.75f && at.z > -1.75f).ToList();
            var first = ProbeOutdoorOptimizer.SpotsTowards(spots, behind, failing).First();
            Assert.IsTrue(failing.Contains(first), "a failing point first: " + first);
            Assert.AreEqual(-1f, first.z, 1e-4f, "the failing row nearest the wall");
            Assert.AreEqual(0f, first.x, 1e-4f, "facing the probe");

            var middle = spots.Aggregate(Vector3.zero, (sum, at) => sum + at) / spots.Count;
            var other = ProbeOutdoorOptimizer.SpotsTowards(spots, behind, new Vector3[0]).First();
            Assert.AreEqual(0f, other.z, 1e-4f, "by the wall");
            Assert.Greater((other - middle).magnitude, .9f, "not the points' middle");
        }

        // The same room with its player capsule centres along its walls, a metre in: the street's probes light some of them
        // through the wall. The last step repairs them as it does the points round the room's probes, by supports in the room;
        // without it as many stay lit.
        [Test]
        public void TheLastStepRepairsTheRoomsPlayerPlacesTheStreetLightsThroughItsWall()
        {
            var scene = new ProbeTestGeometry(Matrix4x4.identity);
            int ground = scene.Source("", true, "Ground", 48f, .1f);
            scene.Quad(new Vector3(-4f, 0f, -4f), new Vector3(-4f, 0f, 44f), new Vector3(44f, 0f, 44f), new Vector3(44f, 0f, -4f), ground);
            int walls = scene.Source("Area_Test", true, "Walls", 10f, 3.3f);
            scene.Box(new Vector3(24f, 0f, 24f), new Vector3(24.3f, 3f, 36f), walls);
            scene.Box(new Vector3(35.7f, 0f, 24f), new Vector3(36f, 3f, 36f), walls);
            scene.Box(new Vector3(24.3f, 0f, 24f), new Vector3(35.7f, 3f, 24.3f), walls);
            scene.Box(new Vector3(24.3f, 0f, 35.7f), new Vector3(35.7f, 3f, 36f), walls);
            scene.Box(new Vector3(24f, 3f, 24f), new Vector3(36f, 3.3f, 36f), walls);
            var room = new ProbeBox(new Vector3(24f, 0f, 24f), new Vector3(36f, 3.3f, 36f));
            var rooms = new List<Vector3>();
            foreach (float x in new[] { 27f, 33f })
                foreach (float z in new[] { 27f, 33f })
                    foreach (float y in new[] { .8f, 2.4f })
                        rooms.Add(new Vector3(x, y, z));
            var capsules = new List<ProbeUsePoint>();
            for (float along = 25.5f; along < 35f; along += .5f)
                foreach (float height in new ProbeLayoutSettings().UseHeights)
                {
                    capsules.Add(new ProbeUsePoint { position = new Vector3(25.3f, height, along), zone = "Area_Test" });
                    capsules.Add(new ProbeUsePoint { position = new Vector3(34.7f, height, along), zone = "Area_Test" });
                    capsules.Add(new ProbeUsePoint { position = new Vector3(along, height, 25.3f), zone = "Area_Test" });
                    capsules.Add(new ProbeUsePoint { position = new Vector3(along, height, 34.7f), zone = "Area_Test" });
                }

            var settings = new ProbeOutdoorSettings { SunDirection = Sun };
            var off = settings.Copy();
            off.Compose = false;
            Probes(scene, off, out var without, out _, rooms: rooms, interiors: new[] { room }, roomUsePoints: capsules);
            int lit = without.Curve[without.Curve.Count - 1].RoomCapsulesLeaking;
            Assert.Greater(lit, 0, "the street's probes light some of the room's player places through the wall");

            Probes(scene, settings, out var optimizer, out _, rooms: rooms, interiors: new[] { room }, roomUsePoints: capsules);
            Assert.Less(optimizer.Curve[optimizer.Curve.Count - 1].RoomCapsulesLeaking, lit,
                $"the last step repairs them: supports {optimizer.Supports}, taken back {optimizer.SupportsTakenBack}, points round the probes failing "
                + $"{optimizer.RoomPointsBadFirst} → {optimizer.Curve[optimizer.Curve.Count - 1].RoomPointsBad}, capsules {optimizer.ComposeChecks.Count}");
            // Its supports join no room's probe to the pavement outside across the wall.
            Assert.That(optimizer.StreetChecks, Is.Not.Empty, "the pavement round the room");
            Assert.LessOrEqual(optimizer.Curve[optimizer.Curve.Count - 1].StreetCapsulesLeaking, without.Curve[without.Curve.Count - 1].StreetCapsulesLeaking,
                $"the pavement lit by the room through its wall, of {optimizer.StreetChecks.Count}");
        }

        // A long room whose probes all stand at one end: by its far wall the street's probes stand outside, metres from any of
        // the room's probes. The points the last step measures are found there too, round the street's probes behind the wall
        // (Level_Plan: an attic under a roof's edge, lit through its wall from the roof).
        [Test]
        public void TheLastStepMeasuresARoomByTheStreetsProbesFarFromItsOwn()
        {
            var scene = new ProbeTestGeometry(Matrix4x4.identity);
            int ground = scene.Source("", true, "Ground", 48f, .1f);
            scene.Quad(new Vector3(-4f, 0f, -4f), new Vector3(-4f, 0f, 44f), new Vector3(44f, 0f, 44f), new Vector3(44f, 0f, -4f), ground);
            int walls = scene.Source("Area_Test", true, "Walls", 10f, 3.3f);
            scene.Box(new Vector3(24f, 0f, 24f), new Vector3(24.3f, 3f, 30f), walls);
            scene.Box(new Vector3(39.7f, 0f, 24f), new Vector3(40f, 3f, 30f), walls);
            scene.Box(new Vector3(24.3f, 0f, 24f), new Vector3(39.7f, 3f, 24.3f), walls);
            scene.Box(new Vector3(24.3f, 0f, 29.7f), new Vector3(39.7f, 3f, 30f), walls);
            scene.Box(new Vector3(24f, 3f, 24f), new Vector3(40f, 3.3f, 30f), walls);
            var room = new ProbeBox(new Vector3(24f, 0f, 24f), new Vector3(40f, 3.3f, 30f));
            var rooms = new List<Vector3>();
            foreach (float z in new[] { 25.5f, 28.5f })
                foreach (float y in new[] { .8f, 2.4f })
                    rooms.Add(new Vector3(26f, y, z));

            var settings = new ProbeOutdoorSettings { SunDirection = Sun };
            Probes(scene, settings, out var optimizer, out _, rooms: rooms, interiors: new[] { room });
            var far = optimizer.RoomPoints.Where(point => rooms.All(probe => (point.position - probe).magnitude > 3f)).ToList();
            Assert.Greater(far.Count, 0, "points in the room by the street's probes, far from the room's own");
            Assert.IsTrue(far.All(point => point.position.x > 24.3f && point.position.x < 39.7f && point.position.z > 24.3f && point.position.z < 29.7f && point.position.y < 3f),
                "in the room: " + string.Join(", ", far.Select(point => point.position)));
        }

        // The settings with the corners, at most as many probes as the street gets without them.
        private static ProbeOutdoorSettings AtTheBudgetWithoutCorners(ProbeTestGeometry scene, out int budget)
        {
            budget = Probes(scene, new ProbeOutdoorSettings { SunDirection = Sun, Corners = false }, out _).Count;
            return new ProbeOutdoorSettings { SunDirection = Sun, MaxProbes = budget };
        }

        // Walking a metre off the north building round its outer corner and round its wing, with no more probes than the
        // street gets without the corners, the player takes no light from behind the building, and the sun's change at the outer corner is as sharp as the truth's within 2 m and where it
        // is within a metre, whichever way the player walks.
        [Test]
        public void WalkingRoundTheCornersTakesNoLightFromBehindTheBuilding()
        {
            var scene = Street(out _, out _, out _);
            var settings = AtTheBudgetWithoutCorners(scene, out int budget);
            var probes = Probes(scene, settings, out var optimizer);
            Assert.LessOrEqual(probes.Count, budget);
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

        // Under the deck over the street, with no more probes than without the corners, the player takes no light from over
        // it or from the hall behind its wall.
        [Test]
        public void UnderTheDeckTheLightComesFromUnderIt()
        {
            var scene = Street(out _, out _, out _);
            var settings = AtTheBudgetWithoutCorners(scene, out int budget);
            var probes = Probes(scene, settings, out var optimizer);
            Assert.LessOrEqual(probes.Count, budget);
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
            // The numbers are the same under a system with a decimal comma.
            var culture = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = new CultureInfo("ru-RU");
                CollectionAssert.AreEqual(lines, influence.Describe(source => source == wall ? "Wall" : null));
                StringAssert.Contains($"weight {UiNumber.Of(behind.weight, "0.000")}, behind Wall", string.Join("\n", lines));
            }
            finally { CultureInfo.CurrentCulture = culture; }

            // The barycentric weights are Unity's own: the blend at the point from them gives back the point.
            var blended = influence.Corners.Aggregate(Vector3.zero, (sum, corner) => sum + corner.weight * corner.position);
            Assert.Less((blended - point).magnitude, 1e-3f);

            // Outside every tetrahedron: nothing to name.
            var outside = ProbeInfluence.Of(new Vector3(30f, 0f, 0f), hull, geometry, source => source == wall);
            Assert.IsFalse(outside.Inside);
            Assert.AreEqual(0f, outside.BlockedWeight);
        }
    }

    // Unity creates a local 3D physics world in Play Mode. The edit-mode runner owns this transition.
    public sealed class ProbeCornerPhysicsSceneTests
    {
        [UnityTest]
        public IEnumerator ClearanceUsesTheTargetsLocalPhysicsWorld()
        {
            yield return new EnterPlayMode();
            var scene = SceneManager.CreateScene("Local probe physics", new CreateSceneParameters(LocalPhysicsMode.Physics3D));
            try
            {
                var point = new Vector3(3010f, 3020f, 3030f);
                var obstacle = new GameObject("Local solid");
                SceneManager.MoveGameObjectToScene(obstacle, scene);
                obstacle.transform.position = point;
                obstacle.AddComponent<BoxCollider>();
                var solid = ProbeRun.ColliderTest(scene);
                Assert.AreNotEqual(Physics.defaultPhysicsScene, scene.GetPhysicsScene());
                Assert.IsFalse(Physics.CheckSphere(point, .05f, Physics.AllLayers, QueryTriggerInteraction.Collide));
                Assert.IsTrue(solid(point));
                Assert.IsFalse(solid(point + Vector3.right));
            }
            finally
            {
                SceneManager.UnloadSceneAsync(scene);
            }
        }

        // Where a player stands under a roof is read in the scene's own physics world too (Codex, PR 881).
        [UnityTest]
        public IEnumerator PlayerSpaceUsesTheScenesLocalPhysicsWorld()
        {
            yield return new EnterPlayMode();
            var scene = SceneManager.CreateScene("Local player space", new CreateSceneParameters(LocalPhysicsMode.Physics3D));
            try
            {
                var at = new Vector3(3100f, 3000f, 3100f);
                var room = new GameObject("Room");
                SceneManager.MoveGameObjectToScene(room, scene);
                void Piece(Vector3 offset, Vector3 size)
                {
                    var piece = GameObject.CreatePrimitive(PrimitiveType.Cube);
                    piece.transform.SetParent(room.transform, false);
                    piece.transform.position = at + offset;
                    piece.transform.localScale = size;
                }
                Piece(Vector3.zero, new Vector3(4f, .2f, 4f));
                Piece(new Vector3(0f, 3f, 0f), new Vector3(4f, .2f, 4f));
                Piece(new Vector3(0f, 1.5f, 2f), new Vector3(4f, 3f, .2f));
                Piece(new Vector3(0f, 1.5f, -2f), new Vector3(4f, 3f, .2f));
                Piece(new Vector3(2f, 1.5f, 0f), new Vector3(.2f, 3f, 4f));
                Piece(new Vector3(-2f, 1.5f, 0f), new Vector3(.2f, 3f, 4f));
                var player = ProbeSceneStructureReader.PlayerSpace(scene, new ProbeSceneRules());

                Assert.AreNotEqual(Physics.defaultPhysicsScene, scene.GetPhysicsScene());
                Assert.Greater(player(new Bounds(at + new Vector3(0f, 1.5f, 0f), new Vector3(4.2f, 3.2f, 4.2f))), .5f);
            }
            finally
            {
                SceneManager.UnloadSceneAsync(scene);
            }
        }

        [UnityTearDown]
        public IEnumerator ReturnToEditMode()
        {
            if (Application.isPlaying)
                yield return new ExitPlayMode();
        }
    }
}
