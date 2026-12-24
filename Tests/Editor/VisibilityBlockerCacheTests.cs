using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    // The recent blockers tried before the scene's tree: the same answers, fewer traversals.
    public sealed class VisibilityBlockerCacheTests
    {
        // A closed box: twelve triangles, faces outward.
        internal static int[] Box(List<Vector3> vertices, Vector3 min, Vector3 max)
        {
            int first = vertices.Count;
            for (int i = 0; i < 8; i++)
                vertices.Add(new Vector3((i & 1) == 0 ? min.x : max.x, (i & 2) == 0 ? min.y : max.y, (i & 4) == 0 ? min.z : max.z));
            int[] faces =
            {
                0, 2, 3, 1, // -z
                4, 5, 7, 6, // +z
                0, 4, 6, 2, // -x
                1, 3, 7, 5, // +x
                0, 1, 5, 4, // -y
                2, 6, 7, 3, // +y
            };
            var tris = new int[36];
            for (int f = 0; f < 6; f++)
            {
                int a = first + faces[f * 4], b = first + faces[f * 4 + 1], c = first + faces[f * 4 + 2], d = first + faces[f * 4 + 3];
                tris[f * 6] = a; tris[f * 6 + 1] = b; tris[f * 6 + 2] = c;
                tris[f * 6 + 3] = a; tris[f * 6 + 4] = c; tris[f * 6 + 5] = d;
            }
            return tris;
        }

        // Closed buildings on a grid with streets between them, the ground under all; the streets' crossings as places.
        internal static (List<Vector3> vertices, List<int> occluders, List<Vector3> places) Town(int blocks)
        {
            var vertices = new List<Vector3>();
            var occluders = new List<int>();
            var places = new List<Vector3>();
            const float pitch = 16f, size = 10f;
            float extent = blocks * pitch;
            occluders.AddRange(Box(vertices, new Vector3(-pitch, -1f, -pitch), new Vector3(extent, 0f, extent)));
            for (int x = 0; x < blocks; x++)
                for (int z = 0; z < blocks; z++)
                {
                    var corner = new Vector3(x * pitch, 0f, z * pitch);
                    occluders.AddRange(Box(vertices, corner, corner + new Vector3(size, 6f + (x * 7 + z * 3) % 9, size)));
                    places.Add(corner + new Vector3(size + (pitch - size) * .5f, 0f, size + (pitch - size) * .5f));
                    places.Add(corner + new Vector3(-(pitch - size) * .5f, 0f, size * .5f));
                }
            return (vertices, occluders, places);
        }

        private static List<(Vector3 origin, Vector3 direction, float reach)> Lines(Vector3[] points, Vector3[] eyes)
        {
            var lines = new List<(Vector3, Vector3, float)>(points.Length * eyes.Length);
            foreach (var p in points)
                foreach (var e in eyes)
                {
                    var ray = e - p;
                    lines.Add((p, ray.normalized, ray.magnitude));
                }
            return lines;
        }

        [Test]
        public void RecentBlockersGiveTheTreesAnswer()
        {
            var (vertices, occluders, places) = Town(8);
            var bvh = new TriangleBvh(vertices.ToArray(), occluders.ToArray());
            var random = new System.Random(7);
            Vector3 Somewhere() => new Vector3((float)random.NextDouble() * 140f - 10f, (float)random.NextDouble() * 16f - 2f,
                (float)random.NextDouble() * 140f - 10f);
            var recent = new[] { -1, -1, -1, -1, -1, -1, -1, -1 };
            long hits = 0;
            int blocked = 0;
            for (int i = 0; i < 20000; i++)
            {
                var from = Somewhere();
                var ray = Somewhere() - from;
                float reach = ray.magnitude;
                if (reach < 1e-3f) continue;
                var direction = ray / reach;
                bool expected = bvh.Occluded(from, direction, reach);
                Assert.AreEqual(expected, bvh.Occluded(from, direction, reach, recent, ref hits), $"line {i}");
                if (expected) blocked++;
            }
            Assert.Greater(blocked, 0);
            Assert.Greater(hits, 0);
        }

        [Test]
        public void ObjectInsideABuildingIsProvedNeverSeenByItsWalls()
        {
            var (vertices, occluders, places) = Town(4);
            var inside = new Vector3(16f + 5f, 2f, 16f + 5f);
            var crate = Box(vertices, inside - Vector3.one * .5f, inside + Vector3.one * .5f);
            var scene = new VisibilityScene
            {
                vertices = vertices.ToArray(), occluders = occluders.ToArray(), ground = places.ToArray(), spacingUsed = 6f,
            };
            scene.targets.Add(new VisibilityTarget
            {
                name = "crate", path = "crate", triangles = crate, triangleCount = crate.Length / 3,
                bounds = new Bounds(inside, Vector3.one), renderers = new Renderer[0],
            });
            var progress = new VisibilityProgress();

            // The recent blockers are the tree walk's (managed or Burst): the plugin answers each line in one occlusion query of its
            // own and keeps none, so the run is pinned off the plugin.
            bool native = TriangleRays.UseNative;
            VisibilityResult result;
            try
            {
                TriangleRays.UseNative = false;
                result = VisibilityAnalysis.Run(scene, new VisibilitySettings(), progress, CancellationToken.None)[0];
            }
            finally { TriangleRays.UseNative = native; }
            Assert.IsFalse(progress.nativeOn, "the run took the tree walk");

            Assert.AreEqual(VisibilityState.Hidden, result.state);
            Assert.AreEqual(progress.rays, progress.hiddenRays);
            TestContext.Out.WriteLine($"{progress.rays} rays, {progress.blockerHits} answered by a recent blocker.");
            Assert.Greater(progress.blockerHits, progress.rays / 2, "The building's walls block most lines.");
        }

        // Not a check of speed (a machine's load varies): prints the time of the same lines with and without recent blockers.
        [Test]
        public void LinesFromHiddenObjectsTimedWithAndWithoutRecentBlockers()
        {
            var (vertices, occluders, places) = Town(12);
            var bvh = new TriangleBvh(vertices.ToArray(), occluders.ToArray());
            var eyes = new Vector3[places.Count];
            for (int i = 0; i < eyes.Length; i++) eyes[i] = places[i] + Vector3.up * 1.7f;
            var points = new List<Vector3>();
            for (int b = 0; b < 12; b++)
                for (int s = 0; s < 32; s++)
                    points.Add(new Vector3(b * 16f + 1f + s % 8, .5f + s / 8, b * 16f + 2f + s % 5));
            var lines = Lines(points.ToArray(), eyes);

            long plain = Time(lines, l => bvh.Occluded(l.origin, l.direction, l.reach), null, out int plainBlocked);
            var recent = new[] { -1, -1, -1, -1, -1, -1, -1, -1 };
            long hits = 0;
            long cached = Time(lines, l => bvh.Occluded(l.origin, l.direction, l.reach, recent, ref hits), () => hits = 0, out int cachedBlocked);

            Assert.AreEqual(plainBlocked, cachedBlocked);
            TestContext.Out.WriteLine($"{lines.Count} lines, {plainBlocked} blocked: {plain} ms through the tree, {cached} ms with recent " +
                $"blockers ({hits} answered by them, {(double)plain / Mathf.Max(1, cached):0.0}x).");
        }

        private delegate bool Query((Vector3 origin, Vector3 direction, float reach) line);

        // The lines' time after a warm-up of the first thousand; warmed is called between the two.
        private static long Time(List<(Vector3 origin, Vector3 direction, float reach)> lines, Query query, System.Action warmed, out int blocked)
        {
            for (int i = 0; i < Mathf.Min(1000, lines.Count); i++) query(lines[i]);
            warmed?.Invoke();
            blocked = 0;
            var clock = Stopwatch.StartNew();
            foreach (var line in lines)
                if (query(line)) blocked++;
            return clock.ElapsedMilliseconds;
        }
    }
}
