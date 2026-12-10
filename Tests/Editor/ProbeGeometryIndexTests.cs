using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public sealed class ProbeGeometryIndexTests
    {
        private const float Epsilon = 1e-4f;

        [Test]
        public void NearestMatchesBruteForce()
        {
            var random = new System.Random(7);
            var triangles = RandomSoup(random, 500);
            var index = new ProbeGeometryIndex(triangles, CancellationToken.None);
            for (int i = 0; i < 300; i++)
            {
                var p = RandomPoint(random, 6f);
                float expected = triangles.Min(triangle => (triangle.Closest(p) - p).magnitude);
                Assert.IsTrue(index.Nearest(p, 100f, out var hit));
                Assert.AreEqual(expected, hit.distance, Epsilon);
            }
        }

        [Test]
        public void BvhBuildStopsWhenCancelled()
        {
            var triangles = RandomSoup(new System.Random(3), 50);
            var vertices = triangles.SelectMany(triangle => new[] { triangle.a, triangle.b, triangle.c }).ToArray();
            var indices = Enumerable.Range(0, vertices.Length).ToArray();
            using (var source = new CancellationTokenSource())
            {
                source.Cancel();
                Assert.Throws<System.OperationCanceledException>(() => new TriangleBvh(vertices, indices, source.Token));
            }
            Assert.DoesNotThrow(() => new TriangleBvh(vertices, indices, CancellationToken.None));
        }

        [Test]
        public void RayMatchesBruteForce()
        {
            var random = new System.Random(11);
            var triangles = RandomSoup(random, 500);
            var index = new ProbeGeometryIndex(triangles, CancellationToken.None);
            for (int i = 0; i < 300; i++)
            {
                var origin = RandomPoint(random, 6f);
                var direction = RandomPoint(random, 1f).normalized;
                float expected = float.PositiveInfinity;
                foreach (var triangle in triangles)
                {
                    if (triangle.Ray(origin, direction, out float distance) && distance < expected)
                        expected = distance;
                }

                bool found = index.Ray(origin, direction, 100f, out var hit);
                Assert.AreEqual(!float.IsPositiveInfinity(expected), found);
                if (found)
                    Assert.AreEqual(expected, hit.distance, Epsilon);
            }
        }

        [Test]
        public void RayThroughSharedEdgeIsNotLost()
        {
            // A square split along its diagonal; rays aimed exactly at the diagonal must hit one of the halves.
            var a = new Vector3(0f, 0f, 1f); var b = new Vector3(1f, 0f, 1f); var c = new Vector3(1f, 1f, 1f); var d = new Vector3(0f, 1f, 1f);
            var triangles = new[] { new ProbeTriangle(a, b, c, Vector3.back, 0, true), new ProbeTriangle(a, c, d, Vector3.back, 0, true) };
            var index = new ProbeGeometryIndex(triangles, CancellationToken.None);
            var random = new System.Random(3);
            for (int i = 0; i < 2000; i++)
            {
                float t = (float)random.NextDouble();
                var target = new Vector3(t, t, 1f);
                var origin = new Vector3((float)random.NextDouble(), (float)random.NextDouble(), -1f);
                Assert.IsTrue(index.Ray(origin, (target - origin).normalized, 10f, out _), $"Missed the shared edge at {target:F6} from {origin:F6}");
            }
        }

        [Test]
        public void TriangleBoxOverlapIsConservative()
        {
            var a = new Vector3(0f, 0f, 0f); var b = new Vector3(1f, 0f, 0f); var c = new Vector3(0f, 1f, 0f);
            Assert.IsTrue(ProbeVoxelizer.TriangleOverlapsBox(new Vector3(.25f, .25f, 0f), .05f, a, b, c), "ProbeBox around a point of the triangle");
            Assert.IsTrue(ProbeVoxelizer.TriangleOverlapsBox(new Vector3(.25f, .25f, .049f), .05f, a, b, c), "Plane just inside the box");
            Assert.IsFalse(ProbeVoxelizer.TriangleOverlapsBox(new Vector3(.25f, .25f, .06f), .05f, a, b, c), "Plane outside the box");
            Assert.IsFalse(ProbeVoxelizer.TriangleOverlapsBox(new Vector3(.8f, .8f, 0f), .05f, a, b, c), "Beyond the hypotenuse");
        }

        [Test]
        public void SnapshotBoxIsClosedWithOutwardNormals()
        {
            var snapshot = new ProbeGeometrySnapshot();
            var bounds = new Bounds(new Vector3(1f, .3f, -2f), new Vector3(.4f, .6f, .5f));
            snapshot.AddBox(bounds, new ProbeGeometrySource { path = "Stool", kind = ProbeGeometryClass.Furniture });
            var triangles = snapshot.BuildTriangles(CancellationToken.None);
            Assert.AreEqual(12, triangles.Length);
            var padded = bounds;
            padded.Expand(1e-4f);
            foreach (var triangle in triangles)
            {
                Assert.IsTrue(padded.Contains(triangle.a) && padded.Contains(triangle.b) && padded.Contains(triangle.c));
                Assert.Greater(Vector3.Dot(triangle.normal, triangle.Center - bounds.center), 0f);
            }
            var index = new ProbeGeometryIndex(triangles, CancellationToken.None);
            foreach (var direction in new[] { Vector3.up, Vector3.down, Vector3.left, Vector3.right, Vector3.forward, Vector3.back })
                Assert.IsTrue(index.Ray(bounds.center, direction, 5f, out _), $"ProbeBox open towards {direction}");
        }

        [Test]
        public void ColliderShapesHaveTheirExtents()
        {
            var capsule = new System.Collections.Generic.List<ProbeTriangle>();
            ProbeColliderCapture.AddCapsule(capsule, new Vector3(1f, 2f, 3f), Vector3.up, .3f, 2f);
            AssertExtents(capsule, new Vector3(1f, 2f, 3f), new Vector3(.3f, 1f, .3f));

            var sphere = new System.Collections.Generic.List<ProbeTriangle>();
            ProbeColliderCapture.AddCapsule(sphere, Vector3.zero, Vector3.up, .5f, 0f);
            AssertExtents(sphere, Vector3.zero, Vector3.one * .5f);

            var box = new System.Collections.Generic.List<ProbeTriangle>();
            ProbeColliderCapture.AddBox(box, new Vector3(0f, .5f, 0f), new Vector3(2f, 1f, 4f), Matrix4x4.TRS(Vector3.right * 10f, Quaternion.Euler(0f, 90f, 0f), Vector3.one));
            Assert.AreEqual(12, box.Count);
            AssertExtents(box, new Vector3(10f, .5f, 0f), new Vector3(2f, .5f, 1f));
        }

        private static void AssertExtents(System.Collections.Generic.List<ProbeTriangle> triangles, Vector3 center, Vector3 extents)
        {
            var points = triangles.SelectMany(triangle => new[] { triangle.a, triangle.b, triangle.c }).ToList();
            var min = new Vector3(points.Min(p => p.x), points.Min(p => p.y), points.Min(p => p.z));
            var max = new Vector3(points.Max(p => p.x), points.Max(p => p.y), points.Max(p => p.z));
            // A 12-sided ring is inscribed: its flats lie up to 3.5 % inside the true radius.
            Assert.Less(((min + max) * .5f - center).magnitude, .01f);
            var half = (max - min) * .5f;
            for (int axis = 0; axis < 3; axis++)
                Assert.That(half[axis], Is.InRange(extents[axis] * .96f, extents[axis] + .001f), $"axis {axis}");
        }

        [Test]
        public void SourceFilterSkipsExcludedTriangles()
        {
            var near = new ProbeTriangle(new Vector3(-1, -1, 1), new Vector3(-1, 1, 1), new Vector3(1, 0, 1), Vector3.back, 0, false);
            var far = new ProbeTriangle(new Vector3(-1, -1, 3), new Vector3(-1, 1, 3), new Vector3(1, 0, 3), Vector3.back, 1, true);
            var index = new ProbeGeometryIndex(new[] { near, far }, CancellationToken.None);

            Assert.IsTrue(index.Ray(Vector3.zero, Vector3.forward, 10f, out var any));
            Assert.AreEqual(0, any.source);
            Assert.IsTrue(index.Ray(Vector3.zero, Vector3.forward, 10f, out var filtered, source => source == 1));
            Assert.AreEqual(1, filtered.source);
            Assert.IsTrue(index.Nearest(Vector3.zero, 10f, out var nearest, source => source == 1));
            Assert.AreEqual(3f, nearest.distance, Epsilon);
        }

        [Test]
        public void SnapshotKeepsFrontFaceUnderMirrorAndRotation()
        {
            // Clockwise from -Z, so the front face looks towards -Z.
            var vertices = new[] { Vector3.zero, Vector3.up, Vector3.right };
            var submeshes = new[] { new[] { 0, 1, 2 } };

            AssertDirection(Vector3.back, SingleNormal(vertices, submeshes, Matrix4x4.identity));
            AssertDirection(Vector3.back, SingleNormal(vertices, submeshes, Matrix4x4.Scale(new Vector3(-1f, 1f, 1f))));
            AssertDirection(Vector3.left, SingleNormal(vertices, submeshes, Matrix4x4.TRS(new Vector3(5f, 0f, 2f), Quaternion.Euler(0f, 90f, 0f), Vector3.one * 2f)));
        }

        private static void AssertDirection(Vector3 expected, Vector3 actual) =>
            Assert.Less((expected - actual).magnitude, Epsilon, $"Expected {expected}, got {actual}");

        private static Vector3 SingleNormal(Vector3[] vertices, int[][] submeshes, Matrix4x4 matrix)
        {
            var snapshot = new ProbeGeometrySnapshot();
            int mesh = snapshot.AddMesh(vertices, submeshes);
            snapshot.AddInstance(mesh, matrix, new[] { new ProbeGeometrySource { path = "Test" } });
            var triangles = snapshot.BuildTriangles(CancellationToken.None);
            Assert.AreEqual(1, triangles.Length);
            return triangles[0].normal;
        }

        // Embree (where the meshlab-rays plugin loads) and the managed tree on the same soup: the same distances, filtered by
        // source and not, rays starting on a surface included.
        [Test]
        public void EmbreeAnswersAsTheManagedTree()
        {
            if (!TriangleRays.NativeAvailable) Assert.Ignore("The meshlab-rays plugin is not loaded here.");
            var random = new System.Random(19);
            var triangles = RandomSoup(random, 800);
            bool useNative = TriangleRays.UseNative;
            ProbeGeometryIndex embree, managed;
            try
            {
                TriangleRays.UseNative = true;
                embree = new ProbeGeometryIndex(triangles, CancellationToken.None);
                TriangleRays.UseNative = false;
                managed = new ProbeGeometryIndex(triangles, CancellationToken.None);
            }
            finally { TriangleRays.UseNative = useNative; }
            Assert.IsTrue(embree.Native);
            Assert.IsFalse(managed.Native);
            var odd = new ProbeSourceFilter(source => (source & 1) == 1);
            foreach (var filter in new[] { null, odd })
            {
                for (int i = 0; i < 400; i++)
                {
                    var origin = i % 4 == 0 ? triangles[random.Next(triangles.Length)].Center : RandomPoint(random, 6f);
                    var direction = RandomPoint(random, 1f).normalized;
                    bool a = embree.Ray(origin, direction, 20f, out var hitA, filter);
                    bool b = managed.Ray(origin, direction, 20f, out var hitB, filter);
                    Assert.AreEqual(b, a, "ray {0}", i);
                    if (a) Assert.AreEqual(hitB.distance, hitA.distance, Epsilon, "ray {0}", i);
                    if (a && filter != null) Assert.IsTrue(filter.Accepts(hitA.source), "ray {0} met a source the filter leaves out", i);

                    var p = RandomPoint(random, 6f);
                    a = embree.Nearest(p, 3f, out hitA, filter);
                    b = managed.Nearest(p, 3f, out hitB, filter);
                    Assert.AreEqual(b, a, "point {0}", i);
                    if (a) Assert.AreEqual(hitB.distance, hitA.distance, Epsilon, "point {0}", i);
                    if (a && filter != null) Assert.IsTrue(filter.Accepts(hitA.source), "point {0} found a source the filter leaves out", i);
                }
            }
        }

        private static ProbeTriangle[] RandomSoup(System.Random random, int count) =>
            Enumerable.Range(0, count).Select(i =>
            {
                var center = RandomPoint(random, 5f);
                var a = center + RandomPoint(random, .5f);
                var b = center + RandomPoint(random, .5f);
                var c = center + RandomPoint(random, .5f);
                return new ProbeTriangle(a, b, c, Vector3.Cross(b - a, c - a).normalized, i, false);
            }).ToArray();

        private static Vector3 RandomPoint(System.Random random, float extent) =>
            new Vector3(Value(random, extent), Value(random, extent), Value(random, extent));

        private static float Value(System.Random random, float extent) => (float)(random.NextDouble() * 2 - 1) * extent;
    }
}
