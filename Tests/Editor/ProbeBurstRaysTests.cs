using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    // The probes' Burst kernels (Editor/Burst, when com.unity.burst is in the project) against the managed walk: the same
    // triangle, the same distance and the same point, bit for bit, query for query.
    public sealed class ProbeBurstRaysTests
    {
        private static IDisposable CompilerScope() => ProbeRayAcceleration.beginTestScope?.Invoke();

        // The indexes here hold the kernel to the managed walk: the meshlab-rays plugin, which answers first where it loads, stays off.
        private bool _useNative;

        [SetUp]
        public void PinManagedTree()
        {
            _useNative = TriangleRays.UseNative;
            TriangleRays.UseNative = false;
        }

        [TearDown]
        public void RestoreTree() => TriangleRays.UseNative = _useNative;

        // Inside the compiler's test scope. Ignored without com.unity.burst or with its compilation off; with it on, the kernels
        // must run compiled.
        private static void RequireCompiledBurst()
        {
            var ray = ProbeRayAcceleration.ray;
            var nearest = ProbeRayAcceleration.nearest;
            var enabled = ProbeRayAcceleration.enabled;
            if (ray == null || nearest == null || enabled == null) Assert.Ignore("com.unity.burst is not in the project.");
            if (!enabled()) Assert.Ignore("Burst compilation is off.");
            var bvh = new TriangleBvh(new[] { Vector3.zero, Vector3.right, Vector3.up }, new[] { 0, 1, 2 });
            var query = new ProbeRayAcceleration.Query
            {
                origin = new Vector3(.2f, .2f, -1f), direction = Vector3.forward, reach = 10f, pathNodes = bvh.PathNodes,
            };
            Assert.IsTrue(ray(bvh, new[] { 0 }, null, in query).native, "Burst compilation is on, but the ray kernel ran its managed copy.");
            Assert.IsTrue(nearest(bvh, new[] { 0 }, null, in query).native, "Burst compilation is on, but the nearest kernel ran its managed copy.");
        }

        // A room's worth of geometry: boxes and walls that share edges and corners, thin slivers, a degenerate triangle, and
        // sources spread from -1 (a NavMesh's unwalkable part) up.
        private static ProbeTriangle[] Clutter(System.Random random, out int sources)
        {
            var triangles = new List<ProbeTriangle>();
            sources = 12;
            void Add(Vector3 a, Vector3 b, Vector3 c, int source) =>
                triangles.Add(new ProbeTriangle(a, b, c, Vector3.Cross(b - a, c - a).normalized, source, source % 3 == 0));
            for (int box = 0; box < 40; box++)
            {
                var min = new Vector3(random.Next(-8, 8) * .5f, random.Next(0, 6) * .5f, random.Next(-8, 8) * .5f);
                var max = min + new Vector3(random.Next(1, 5) * .5f, random.Next(1, 5) * .5f, random.Next(1, 5) * .5f);
                int source = random.Next(-1, sources - 1);
                var corners = Enumerable.Range(0, 8).Select(i => new Vector3((i & 1) == 0 ? min.x : max.x, (i & 2) == 0 ? min.y : max.y,
                    (i & 4) == 0 ? min.z : max.z)).ToArray();
                foreach (var face in new[] { new[] { 0, 2, 6, 4 }, new[] { 1, 3, 7, 5 }, new[] { 0, 1, 5, 4 }, new[] { 2, 3, 7, 6 }, new[] { 0, 1, 3, 2 }, new[] { 4, 5, 7, 6 } })
                {
                    Add(corners[face[0]], corners[face[1]], corners[face[2]], source);
                    Add(corners[face[0]], corners[face[2]], corners[face[3]], source);
                }
            }
            for (int i = 0; i < 300; i++)
            {
                var a = Point(random, 5f);
                Add(a, a + Point(random, 1.5f), a + Point(random, 1.5f), random.Next(-1, sources - 1));
            }
            // Slivers and a triangle with no area.
            Add(new Vector3(0f, 1f, 0f), new Vector3(3f, 1f, 0f), new Vector3(1.5f, 1.0001f, 0f), 2);
            Add(new Vector3(-1f, 2f, 1f), new Vector3(1f, 2f, 1f), new Vector3(0f, 2f, 1f), 4);
            return triangles.ToArray();
        }

        private static Vector3 Point(System.Random random, float extent) =>
            new Vector3((float)(random.NextDouble() * 2 - 1) * extent, (float)(random.NextDouble() * 2 - 1) * extent, (float)(random.NextDouble() * 2 - 1) * extent);

        // A query point: anywhere, on a vertex, on an edge, or just off a face.
        private static Vector3 Target(System.Random random, ProbeTriangle[] triangles)
        {
            var t = triangles[random.Next(triangles.Length)];
            switch (random.Next(4))
            {
                case 0: return Point(random, 6f);
                case 1: return random.Next(3) == 0 ? t.a : random.Next(2) == 0 ? t.b : t.c;
                case 2: return Vector3.Lerp(t.a, t.b, random.Next(3) == 0 ? .5f : (float)random.NextDouble());
                default: return t.Center + t.normal * (float)(random.NextDouble() * .02 - .01);
            }
        }

        private static (bool found, ProbeSurfaceHit hit) Ray(ProbeGeometryIndex index, bool burst, Vector3 origin, Vector3 direction, float reach, ProbeSourceFilter filter)
        {
            bool off = ProbeRayAcceleration.off;
            ProbeRayAcceleration.off = !burst;
            try { return (index.Ray(origin, direction, reach, out var hit, filter), hit); }
            finally { ProbeRayAcceleration.off = off; }
        }

        private static (bool found, ProbeSurfaceHit hit) Nearest(ProbeGeometryIndex index, bool burst, Vector3 point, float radius, ProbeSourceFilter filter)
        {
            bool off = ProbeRayAcceleration.off;
            ProbeRayAcceleration.off = !burst;
            try { return (index.Nearest(point, radius, out var hit, filter), hit); }
            finally { ProbeRayAcceleration.off = off; }
        }

        private static void AssertSame((bool found, ProbeSurfaceHit hit) managed, (bool found, ProbeSurfaceHit hit) kernel, string what)
        {
            Assert.AreEqual(managed.found, kernel.found, what);
            // Exact: the same floats, not near ones.
            Assert.IsTrue(managed.hit.distance.Equals(kernel.hit.distance), $"{what}: distance {managed.hit.distance:R} / {kernel.hit.distance:R}");
            Assert.IsTrue(managed.hit.point.Equals(kernel.hit.point), $"{what}: point {managed.hit.point:F9} / {kernel.hit.point:F9}");
            Assert.AreEqual(managed.hit.source, kernel.hit.source, what);
            Assert.IsTrue(managed.hit.normal.Equals(kernel.hit.normal), what);
        }

        [Test]
        public void RaysGiveTheManagedAnswer()
        {
            using var compiler = CompilerScope();
            RequireCompiledBurst();
            var random = new System.Random(572);
            var triangles = Clutter(random, out int sources);
            var index = new ProbeGeometryIndex(triangles, CancellationToken.None);
            var filters = new[]
            {
                null,
                new ProbeSourceFilter(source => source % 3 == 0),
                new ProbeSourceFilter(source => source < 0 || source == 5),
                new ProbeSourceFilter(source => false),
            };
            int hits = 0;
            for (int i = 0; i < 20000; i++)
            {
                var origin = random.Next(4) == 0 ? Target(random, triangles) : Point(random, 7f);
                var towards = Target(random, triangles) - origin;
                if (towards.sqrMagnitude < 1e-8f) continue;
                var direction = towards.normalized;
                // Through the target, or ending on it.
                float reach = random.Next(3) == 0 ? towards.magnitude : 30f;
                var filter = filters[random.Next(filters.Length)];
                var managed = Ray(index, false, origin, direction, reach, filter);
                AssertSame(managed, Ray(index, true, origin, direction, reach, filter), $"ray {i} from {origin:F6} along {direction:F6}");
                if (managed.found) hits++;
            }
            Assert.Greater(hits, 5000, "the rays met the geometry");
            Assert.Greater(sources, 0);
        }

        [Test]
        public void NearestGivesTheManagedAnswer()
        {
            using var compiler = CompilerScope();
            RequireCompiledBurst();
            var random = new System.Random(573);
            var triangles = Clutter(random, out _);
            var index = new ProbeGeometryIndex(triangles, CancellationToken.None);
            var walls = new ProbeSourceFilter(source => source % 2 == 0);
            int found = 0;
            for (int i = 0; i < 20000; i++)
            {
                var point = Target(random, triangles) + Point(random, random.Next(3) == 0 ? .001f : .5f);
                float radius = random.Next(4) == 0 ? .05f : 2f;
                var filter = random.Next(3) == 0 ? walls : null;
                var managed = Nearest(index, false, point, radius, filter);
                AssertSame(managed, Nearest(index, true, point, radius, filter), $"point {i} at {point:F6}");
                if (managed.found) found++;
            }
            Assert.Greater(found, 5000, "the points found a surface");
        }

        // The same checks the probes run, through either path: IsFree, Visible and the rays of a probe's surroundings.
        [Test]
        public void IndexChecksGiveTheManagedAnswer()
        {
            using var compiler = CompilerScope();
            RequireCompiledBurst();
            var random = new System.Random(574);
            var triangles = Clutter(random, out _);
            var index = new ProbeGeometryIndex(triangles, CancellationToken.None);
            bool off = ProbeRayAcceleration.off;
            try
            {
                for (int i = 0; i < 3000; i++)
                {
                    var a = Point(random, 6f);
                    var b = Target(random, triangles);
                    ProbeRayAcceleration.off = true;
                    bool free = index.IsFree(a, .1f), visible = index.Visible(a, b);
                    ProbeRayAcceleration.off = false;
                    Assert.AreEqual(free, index.IsFree(a, .1f), $"free at {a:F6}");
                    Assert.AreEqual(visible, index.Visible(a, b), $"{a:F6} sees {b:F6}");
                }
            }
            finally { ProbeRayAcceleration.off = off; }
        }

        // A filter's table follows the index it is used with: one filter over two indices with other sources answers each.
        [Test]
        public void FilterAnswersEachIndexItIsUsedWith()
        {
            using var compiler = CompilerScope();
            RequireCompiledBurst();
            var square = new[] { new Vector3(-1f, -1f, 1f), new Vector3(1f, -1f, 1f), new Vector3(1f, 1f, 1f), new Vector3(-1f, 1f, 1f) };
            ProbeTriangle[] Wall(int source) => new[]
            {
                new ProbeTriangle(square[0], square[1], square[2], Vector3.back, source, true),
                new ProbeTriangle(square[0], square[2], square[3], Vector3.back, source, true),
            };
            var first = new ProbeGeometryIndex(Wall(3), CancellationToken.None);
            var second = new ProbeGeometryIndex(Wall(40), CancellationToken.None);
            var takes40 = new ProbeSourceFilter(source => source == 40);
            foreach (bool burst in new[] { false, true })
            {
                Assert.IsFalse(Ray(first, burst, Vector3.zero, Vector3.forward, 5f, takes40).found);
                Assert.IsTrue(Ray(second, burst, Vector3.zero, Vector3.forward, 5f, takes40).found);
                Assert.IsFalse(Ray(first, burst, Vector3.zero, Vector3.forward, 5f, takes40).found);
            }
        }

        // A room's calculation (candidates and layout over two rooms) gives the same probes with the kernels and without.
        [Test]
        public void RoomsLayoutIsTheSameWithAndWithoutBurst()
        {
            using var compiler = CompilerScope();
            RequireCompiledBurst();
            string Layout(bool burst)
            {
                bool off = ProbeRayAcceleration.off;
                ProbeRayAcceleration.off = !burst;
                try
                {
                    var scene = ProbeTestGeometry.Rooms(Matrix4x4.TRS(new Vector3(10f, 1f, -5f), Quaternion.Euler(0f, 37f, 0f), Vector3.one));
                    var space = ProbeSpaceAnalysis.Run(scene.Triangles, scene.Sources, scene.Triangles, new[] { "Area_A", "Area_B" }, scene.WorldBounds(.3f),
                        ProbeSpaceSettings.Prone(), CancellationToken.None);
                    var candidates = ProbeCandidateGenerator.Run(space, scene.Triangles, scene.Sources, new ProbeCandidateSettings(), CancellationToken.None, out var geometry);
                    var report = ProbeLayout.Run(space, geometry, scene.Sources, candidates, new ProbeCandidateSettings(), new ProbeLayoutSettings(), Lightmapping.Tetrahedralize);
                    return string.Join("\n", candidates.Select(c => $"{c.position.x:R} {c.position.y:R} {c.position.z:R} {c.purpose} {c.status} {c.check}"))
                        + $"\nleak {report.MaxLeak:R} outside {report.Outside} edges {report.EdgesThroughWalls}";
                }
                finally { ProbeRayAcceleration.off = off; }
            }
            Assert.AreEqual(Layout(false), Layout(true));
        }
    }
}
