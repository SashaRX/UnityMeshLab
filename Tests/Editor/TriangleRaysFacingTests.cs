using NUnit.Framework;
using UnityEngine;

namespace SashaRX.MeshLab.Tests
{
    // TriangleRays' facing queries (Remesh & Bake's CPU resolver): the plugin's answers against TriangleBvh's
    // RaycastFacingFiltered, RaycastClosestToTarget and FindNearestNormalFiltered on the same triangles, normals and two-sided
    // faces. Skipped where the meshlab-rays plugin is not in the package.
    public sealed class TriangleRaysFacingTests
    {
        static TriangleRays Native(Vector3[] vertices, int[] triangles)
        {
            if (!TriangleRays.NativeAvailable) Assert.Ignore("The meshlab-rays plugin is not in this package.");
            var rays = TriangleRays.Build(vertices, triangles);
            Assert.IsTrue(rays.Native, "a valid mesh goes to the plugin");
            return rays;
        }

        static TriangleRays.Facing Facing(Vector3[] vertices, int[] triangles)
        {
            var normals = MeshGeometry.FaceNormals(vertices, triangles);
            var rnd = new System.Random(17);
            var either = new bool[normals.Length];
            for (int i = 0; i < either.Length; i++) either[i] = rnd.Next(10) == 0;
            return new TriangleRays.Facing(normals, either);
        }

        static Vector3 Point(System.Random rnd)
            => new Vector3((float)rnd.NextDouble() * 40, (float)rnd.NextDouble() * 3, (float)rnd.NextDouble() * 40);

        [Test]
        public void FacingRayAgreesWithTheManagedTree()
        {
            TriangleRaysTests.Scene(out var vertices, out var triangles);
            var bvh = new TriangleBvh(vertices, triangles);
            using var rays = Native(vertices, triangles);
            using var facing = Facing(vertices, triangles);
            var rnd = new System.Random(21);
            int hits = 0, differ = 0;
            const int n = 20000;
            for (int i = 0; i < n; i++)
            {
                var o = Point(rnd);
                var d = TriangleRaysTests.Direction(rnd);
                var m = bvh.RaycastFacingFiltered(o, d, 30f, facing.normals, facing.either);
                var e = rays.Raycast(o, d, 30f, facing);
                if (m.triangleIndex >= 0) hits++;
                if ((m.triangleIndex < 0) != (e.triangleIndex < 0) || (m.triangleIndex >= 0 && Mathf.Abs(m.t - e.t) > 1e-4f * Mathf.Max(1f, m.t)))
                    differ++;
                // The filter holds: a hit faces against the ray, or counts from either side.
                if (e.triangleIndex >= 0)
                    Assert.IsTrue(Vector3.Dot(facing.normals[e.triangleIndex], d) <= 0f || facing.either[e.triangleIndex], "hit on a face turned away");
            }
            Assert.Greater(hits, n / 10);
            Assert.LessOrEqual(differ, n / 10000, "facing hits at another distance");
        }

        [Test]
        public void FacingRayPastItsStartAgreesWithTheManagedTree()
        {
            TriangleRaysTests.Scene(out var vertices, out var triangles);
            var bvh = new TriangleBvh(vertices, triangles);
            using var rays = Native(vertices, triangles);
            using var facing = Facing(vertices, triangles);
            var rnd = new System.Random(43);
            int hits = 0, passed = 0, differ = 0;
            const int n = 20000;
            for (int i = 0; i < n; i++)
            {
                var o = Point(rnd);
                var d = TriangleRaysTests.Direction(rnd);
                float past = (float)rnd.NextDouble() * 4f;
                var m = bvh.RaycastFacingFiltered(o, d, 30f, past, facing.normals, facing.either);
                var e = rays.Raycast(o, d, 30f, past, facing);
                if (m.triangleIndex >= 0) hits++;
                var first = bvh.RaycastFacingFiltered(o, d, 30f, facing.normals, facing.either);
                if (first.triangleIndex >= 0 && first.t <= past) passed++;
                // Nothing met before it: the same hit as from the start.
                else Assert.AreEqual(first.triangleIndex, m.triangleIndex);
                if ((m.triangleIndex < 0) != (e.triangleIndex < 0) || (m.triangleIndex >= 0 && Mathf.Abs(m.t - e.t) > 1e-4f * Mathf.Max(1f, m.t)))
                    differ++;
                Assert.GreaterOrEqual(e.t, past, "a hit past the start");
                Assert.GreaterOrEqual(m.t, past, "a hit past the start");
            }
            Assert.Greater(hits, n / 10);
            Assert.Greater(passed, n / 20, "rays that go on past a face");
            Assert.LessOrEqual(differ, n / 5000, "facing hits at another distance");
        }

        [Test]
        public void ClosestToTargetAgreesWithTheManagedTree([Values(false, true)] bool filtered)
        {
            TriangleRaysTests.Scene(out var vertices, out var triangles);
            var bvh = new TriangleBvh(vertices, triangles);
            using var rays = Native(vertices, triangles);
            using var facing = Facing(vertices, triangles);
            var use = filtered ? facing : null;
            var rnd = new System.Random(filtered ? 23 : 29);
            int hits = 0, differ = 0;
            const int n = 20000;
            for (int i = 0; i < n; i++)
            {
                var o = Point(rnd);
                var d = TriangleRaysTests.Direction(rnd);
                float reach = 1f + (float)rnd.NextDouble() * 20f, target = reach * (float)rnd.NextDouble();
                var m = bvh.RaycastClosestToTarget(o, d, reach, target, use?.normals, use?.either);
                var e = rays.RaycastClosestToTarget(o, d, reach, target, use);
                if (m.triangleIndex >= 0) hits++;
                // Two hits as near the target are a tie: either may be named, at the same distance from it.
                bool same = (m.triangleIndex < 0) == (e.triangleIndex < 0)
                    && (m.triangleIndex < 0 || Mathf.Abs(Mathf.Abs(m.t - target) - Mathf.Abs(e.t - target)) <= 1e-4f * Mathf.Max(1f, reach));
                if (!same) differ++;
                Assert.LessOrEqual(e.t, reach, "a hit within reach");
                Assert.GreaterOrEqual(e.t, 0f, "a hit ahead of the origin");
            }
            Assert.Greater(hits, n / 10);
            Assert.LessOrEqual(differ, n / 5000, "hits nearest the target answered otherwise");
        }

        [Test]
        public void NearestFacingAgreesWithTheManagedTree()
        {
            TriangleRaysTests.Scene(out var vertices, out var triangles);
            var bvh = new TriangleBvh(vertices, triangles);
            using var rays = Native(vertices, triangles);
            using var facing = Facing(vertices, triangles);
            var rnd = new System.Random(31);
            int found = 0, differ = 0;
            const int n = 20000;
            for (int i = 0; i < n; i++)
            {
                var p = Point(rnd);
                var normal = TriangleRaysTests.Direction(rnd);
                float reach = (float)rnd.NextDouble() * 4f;
                var m = bvh.FindNearestNormalFiltered(p, normal, facing.normals, 0f, reach, facing.either);
                var e = rays.FindNearest(p, normal, 0f, reach, facing);
                if (m.triangleIndex >= 0) found++;
                if ((m.triangleIndex < 0) != (e.triangleIndex < 0) || (m.triangleIndex >= 0 && Mathf.Abs(m.distSq - e.distSq) > 1e-5f * Mathf.Max(1f, m.distSq)))
                    differ++;
            }
            Assert.Greater(found, n / 10);
            Assert.LessOrEqual(differ, n / 10000, "nearest facing points at another distance");
        }

        [Test]
        public void ASurfaceJustBehindTheOriginIsNotOnTheSegment()
        {
            // A triangle crossing the ray's line a hair behind its origin: the tree misses it, and so must the ray cast back.
            var vertices = new[] { new Vector3(-1, -1, -0.000005f), new Vector3(1, -1, -0.000005f), new Vector3(0, 1, -0.000005f) };
            var triangles = new[] { 0, 1, 2 };
            using var rays = Native(vertices, triangles);
            var bvh = new TriangleBvh(vertices, triangles);
            Assert.AreEqual(-1, bvh.RaycastClosestToTarget(Vector3.zero, Vector3.forward, 2f, 1f).triangleIndex);
            Assert.AreEqual(-1, rays.RaycastClosestToTarget(Vector3.zero, Vector3.forward, 2f, 1f, null).triangleIndex);
        }

        [Test]
        public void WithoutThePluginTheManagedTreeAnswers()
        {
            TriangleRaysTests.Scene(out var vertices, out var triangles);
            bool native = TriangleRays.UseNative;
            try
            {
                TriangleRays.UseNative = false;
                using var rays = TriangleRays.Build(vertices, triangles);
                using var facing = Facing(vertices, triangles);
                Assert.IsFalse(rays.Native);
                var bvh = new TriangleBvh(vertices, triangles);
                var o = new Vector3(20, 1.5f, 20);
                var d = new Vector3(.6f, 0, .8f);
                var m = bvh.RaycastClosestToTarget(o, d, 30f, 10f, facing.normals, facing.either);
                var e = rays.RaycastClosestToTarget(o, d, 30f, 10f, facing);
                Assert.AreEqual(m.triangleIndex, e.triangleIndex);
                Assert.AreEqual(m.t, e.t, 0f, "the managed tree's own distance");
            }
            finally { TriangleRays.UseNative = native; }
        }
    }
}
