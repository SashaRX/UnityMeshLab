using System;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    // TriangleRays: the plugin's answers (Embree) against TriangleBvh's on the same triangles, and the managed path the
    // tree falls back to. The native half is skipped where the meshlab-rays plugin is not in the package (macOS for now).
    public sealed class TriangleRaysTests
    {
        // Boxes and bent sheets scattered over a 40 m square: walls, gaps, faces at every angle.
        internal static void Scene(out Vector3[] vertices, out int[] triangles)
        {
            var rnd = new System.Random(11);
            var v = new System.Collections.Generic.List<Vector3>();
            var t = new System.Collections.Generic.List<int>();
            float R() => (float)rnd.NextDouble();
            for (int b = 0; b < 300; b++)
            {
                var min = new Vector3(R() * 40, R() * 3, R() * 40);
                var max = min + new Vector3(.1f + R() * 3, .1f + R() * 3, .1f + R() * 3);
                int first = v.Count;
                for (int i = 0; i < 8; i++)
                    v.Add(new Vector3((i & 1) != 0 ? max.x : min.x, (i & 2) != 0 ? max.y : min.y, (i & 4) != 0 ? max.z : min.z));
                foreach (int k in new[] { 0, 2, 3, 0, 3, 1, 4, 5, 7, 4, 7, 6, 0, 1, 5, 0, 5, 4, 2, 6, 7, 2, 7, 3, 0, 4, 6, 0, 6, 2, 1, 3, 7, 1, 7, 5 })
                    t.Add(first + k);
            }
            for (int s = 0; s < 100; s++)
            {
                int first = v.Count;
                var o = new Vector3(R() * 40, R() * 3, R() * 40);
                for (int i = 0; i < 4; i++) v.Add(o + new Vector3(R() * 2 - 1, R() * 2 - 1, R() * 2 - 1));
                t.AddRange(new[] { first, first + 1, first + 2, first, first + 2, first + 3 });
            }
            vertices = v.ToArray();
            triangles = t.ToArray();
        }

        internal static Vector3 Direction(System.Random rnd)
        {
            while (true)
            {
                var d = new Vector3((float)rnd.NextDouble() * 2 - 1, (float)rnd.NextDouble() * 2 - 1, (float)rnd.NextDouble() * 2 - 1);
                float m = d.magnitude;
                if (m > .1f && m <= 1) return d / m;
            }
        }

        static TriangleRays Native(Vector3[] vertices, int[] triangles)
        {
            if (!TriangleRays.NativeAvailable) Assert.Ignore("The meshlab-rays plugin is not in this package.");
            var rays = TriangleRays.Build(vertices, triangles);
            Assert.IsTrue(rays.Native, "a valid mesh goes to the plugin");
            return rays;
        }

        [Test]
        public void OcclusionAgreesWithTheManagedTree()
        {
            Scene(out var vertices, out var triangles);
            var bvh = new TriangleBvh(vertices, triangles);
            using var rays = Native(vertices, triangles);
            var rnd = new System.Random(3);
            int differ = 0, blocked = 0;
            const int n = 20000;
            for (int i = 0; i < n; i++)
            {
                var a = new Vector3((float)rnd.NextDouble() * 44 - 2, (float)rnd.NextDouble() * 4, (float)rnd.NextDouble() * 44 - 2);
                var b = new Vector3((float)rnd.NextDouble() * 44 - 2, (float)rnd.NextDouble() * 4, (float)rnd.NextDouble() * 44 - 2);
                var d = b - a;
                float l = d.magnitude;
                bool managed = bvh.Occluded(a, d / l, l);
                if (managed) blocked++;
                if (managed != rays.Occluded(a, d / l, l)) differ++;
            }
            Assert.Greater(blocked, n / 10, "the scene blocks a fair share of the segments");
            // A segment grazing an edge or ending on a face may go either way; no more than one in ten thousand.
            Assert.LessOrEqual(differ, n / 10000, "segments answered otherwise");
        }

        [Test]
        public void ClosestHitAgreesWithTheManagedTree()
        {
            Scene(out var vertices, out var triangles);
            var bvh = new TriangleBvh(vertices, triangles);
            using var rays = Native(vertices, triangles);
            var rnd = new System.Random(5);
            int hits = 0, differ = 0;
            const int n = 20000;
            for (int i = 0; i < n; i++)
            {
                var o = new Vector3((float)rnd.NextDouble() * 40, (float)rnd.NextDouble() * 3, (float)rnd.NextDouble() * 40);
                var d = Direction(rnd);
                var m = bvh.Raycast(o, d, 30f);
                var e = rays.Raycast(o, d, 30f);
                if (m.triangleIndex >= 0) hits++;
                bool same = (m.triangleIndex < 0) == (e.triangleIndex < 0)
                    && (m.triangleIndex < 0 || Mathf.Abs(m.t - e.t) <= 1e-4f * Mathf.Max(1f, m.t));
                if (!same) differ++;
                if (e.triangleIndex >= 0)
                {
                    // The weights place the hit where the distance says, on the triangle named.
                    int f = e.triangleIndex * 3;
                    var p = vertices[triangles[f]] * e.barycentric.x + vertices[triangles[f + 1]] * e.barycentric.y + vertices[triangles[f + 2]] * e.barycentric.z;
                    Assert.Less((p - (o + d * e.t)).magnitude, 1e-3f, "hit point from the weights");
                }
            }
            Assert.Greater(hits, n / 10);
            Assert.LessOrEqual(differ, n / 10000, "hits at another distance");
        }

        [Test]
        public void NearestPointAgreesWithTheManagedTree()
        {
            Scene(out var vertices, out var triangles);
            var bvh = new TriangleBvh(vertices, triangles);
            using var rays = Native(vertices, triangles);
            var rnd = new System.Random(9);
            for (int i = 0; i < 5000; i++)
            {
                var p = new Vector3((float)rnd.NextDouble() * 44 - 2, (float)rnd.NextDouble() * 6 - 1, (float)rnd.NextDouble() * 44 - 2);
                float reach = i % 2 == 0 ? 1.5f : float.MaxValue;
                var m = reach < float.MaxValue ? bvh.FindNearest(p, reach) : bvh.FindNearest(p);
                var e = rays.FindNearest(p, reach);
                Assert.AreEqual(m.triangleIndex < 0, e.triangleIndex < 0, $"found or not at {p}");
                if (m.triangleIndex < 0) continue;
                Assert.AreEqual(m.distSq, e.distSq, 1e-5f * Mathf.Max(1f, m.distSq), $"distance at {p}");
            }
        }

        [Test]
        public void NoReachFindsNothingOnEitherTree()
        {
            Scene(out var vertices, out var triangles);
            bool was = TriangleRays.UseNative;
            try
            {
                foreach (bool native in new[] { true, false })
                {
                    TriangleRays.UseNative = native;
                    using var rays = TriangleRays.Build(vertices, triangles);
                    Assert.AreEqual(-1, rays.FindNearest(new Vector3(20, 1, 20), 0f).triangleIndex, "native " + native);
                }
            }
            finally
            {
                TriangleRays.UseNative = was;
            }
        }

        [Test]
        public void WithoutThePluginTheManagedTreeAnswers()
        {
            Scene(out var vertices, out var triangles);
            bool was = TriangleRays.UseNative;
            TriangleRays.UseNative = false;
            try
            {
                using var rays = TriangleRays.Build(vertices, triangles);
                Assert.IsFalse(rays.Native);
                var bvh = new TriangleBvh(vertices, triangles);
                var o = new Vector3(20, 1, -5);
                var hit = rays.Raycast(o, Vector3.forward, 60f);
                Assert.AreEqual(bvh.Raycast(o, Vector3.forward, 60f).triangleIndex, hit.triangleIndex);
                Assert.AreEqual(bvh.Occluded(o, Vector3.forward, 60f), rays.Occluded(o, Vector3.forward, 60f));
            }
            finally
            {
                TriangleRays.UseNative = was;
            }
        }

        [Test]
        public void AnIndexOutOfRangeStaysOnTheManagedTree()
        {
            // The plugin never takes it: the managed tree gets it and refuses it as it always has.
            var vertices = new[] { Vector3.zero, Vector3.right, Vector3.forward };
            var triangles = new[] { 0, 1, 2, 0, 2, 7 };
            Assert.Throws<System.IndexOutOfRangeException>(() => new TriangleBvh(vertices, triangles));
            Assert.Throws<System.IndexOutOfRangeException>(() => TriangleRays.Build(vertices, triangles));
        }

        [Test]
        public void TheTreeAnswersFromManyThreadsAtOnce()
        {
            Scene(out var vertices, out var triangles);
            using var rays = TriangleRays.Build(vertices, triangles);
            var a = new Vector3[4000];
            var b = new Vector3[a.Length];
            var rnd = new System.Random(13);
            for (int i = 0; i < a.Length; i++)
            {
                a[i] = new Vector3((float)rnd.NextDouble() * 40, (float)rnd.NextDouble() * 3, (float)rnd.NextDouble() * 40);
                b[i] = a[i] + Direction(rnd) * 10f;
            }
            var serial = new bool[a.Length];
            for (int i = 0; i < a.Length; i++) serial[i] = rays.Occluded(a[i], (b[i] - a[i]).normalized, (b[i] - a[i]).magnitude);
            var parallel = new bool[a.Length];
            System.Threading.Tasks.Parallel.For(0, a.Length, i => parallel[i] = rays.Occluded(a[i], (b[i] - a[i]).normalized, (b[i] - a[i]).magnitude));
            CollectionAssert.AreEqual(serial, parallel);
        }
    }
}
