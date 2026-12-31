using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.MeshLab.Tests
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
        public void SourceClosureAcceptsSplitVerticesAndSeparateClosedComponents()
        {
            var geometry = new ProbeTestGeometry(Matrix4x4.TRS(new Vector3(101f, 202f, 303f), Quaternion.Euler(17f, 29f, 43f), Vector3.one));
            int closed = geometry.Source("Test", false, "Closed boxes", 2f, 1f);
            geometry.Box(-Vector3.one, Vector3.one, closed);
            geometry.Box(new Vector3(3f, -1f, -1f), new Vector3(4f, 1f, 1f), closed);
            int open = geometry.Source("Test", true, "Open wall", 2f, 0f);
            geometry.Quad(new Vector3(6f, -1f, -1f), new Vector3(6f, 1f, -1f), new Vector3(6f, 1f, 1f), new Vector3(6f, -1f, 1f), open);
            var index = geometry.Build();
            // ProbeGeometryIndex stores separate vertices per triangle. Closure must match positions, remain source-local,
            // and cache safely when worker queries ask about the same immutable source concurrently.
            System.Threading.Tasks.Parallel.For(0, 30, query =>
            {
                int source = query % 3 == 0 ? closed : query % 3 == 1 ? open : 99;
                Assert.AreEqual(source == closed, index.IsClosedSource(source));
            });
        }

        [TestCase(0)]
        [TestCase(1)]
        [TestCase(2)]
        public void SourceClosureRejectsHolesInconsistentWindingAndDuplicateFaces(int defect)
        {
            var geometry = new ProbeTestGeometry(Matrix4x4.identity);
            int source = geometry.Source("Test", false, "Closed box", 2f, 1f);
            geometry.Box(-Vector3.one, Vector3.one, source);
            Assert.IsTrue(geometry.Build().IsClosedSource(source), "the unmodified control must be closed");
            var triangles = geometry.Triangles.ToList();
            var first = triangles[0];
            if (defect == 0)
                triangles.RemoveAt(0);
            else if (defect == 1)
                triangles[0] = new ProbeTriangle(first.a, first.c, first.b, -first.normal, first.source, first.architecture);
            else
                triangles.Add(first);
            Assert.IsFalse(new ProbeGeometryIndex(triangles.ToArray(), CancellationToken.None).IsClosedSource(source));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void SourceClosureRejectsOpenSlabsRegardlessOfTheirRotation(bool rotated)
        {
            var matrix = rotated ? Matrix4x4.Rotate(Quaternion.Euler(37f, 23f, 11f)) : Matrix4x4.identity;
            var geometry = new ProbeTestGeometry(matrix);
            int source = geometry.Source("Test", true, "Open slab", 20f, .26f);
            // Large parallel faces can catch every ray in a finite containment sample. Their boundary edges still prove
            // that the source is open, so they cannot grant permission to cross a wall as an initial-solid exit.
            geometry.Quad(new Vector3(.13f, -10f, -10f), new Vector3(.13f, 10f, -10f), new Vector3(.13f, 10f, 10f), new Vector3(.13f, -10f, 10f), source);
            geometry.Quad(new Vector3(-.13f, -10f, 10f), new Vector3(-.13f, 10f, 10f), new Vector3(-.13f, 10f, -10f), new Vector3(-.13f, -10f, -10f), source);
            Assert.IsFalse(geometry.Build().IsClosedSource(source));
        }

        [Test]
        public void AClosedEdgePairingWithoutVolumeIsRejected()
        {
            var triangles = FlatSource();
            var edges = triangles.SelectMany(face => new[] { (face.a, face.b), (face.b, face.c), (face.c, face.a) }).ToArray();
            Assert.AreEqual(edges.Length, edges.Distinct().Count());
            Assert.IsTrue(edges.All(edge => edges.Contains((edge.Item2, edge.Item1))));
            Assert.IsFalse(new ProbeGeometryIndex(triangles, CancellationToken.None).IsClosedSource(0));
        }

        [Test]
        public void ASeparateClosedSolidDoesNotGiveAFlatComponentVolume()
        {
            var geometry = new ProbeTestGeometry(Matrix4x4.identity);
            int source = geometry.Source("Test", false, "Mixed components", 2f, 1f);
            geometry.Box(new Vector3(5f, -1f, -1f), new Vector3(6f, 1f, 1f), source);
            Assert.IsTrue(geometry.Build().IsClosedSource(source), "the separate box is a closed, nonzero-volume control");
            var index = new ProbeGeometryIndex(geometry.Triangles.Concat(FlatSource()).ToArray(), CancellationToken.None);
            Assert.IsFalse(index.IsClosedSource(source), "the closed box cannot authorize crossing a flat wall in the same source");
        }

        private static ProbeTriangle[] FlatSource()
        {
            var a = new Vector3(-1f, -1f, 0f);
            var b = new Vector3(1f, -1f, 0f);
            var c = new Vector3(1f, 1f, 0f);
            var d = new Vector3(-1f, 1f, 0f);
            // Two sides of a flat quad use different diagonals. Every directed edge has exactly one reverse, just as a
            // tetrahedron does, but these four coplanar faces enclose no volume.
            return new[]
            {
                new ProbeTriangle(a, b, c, Vector3.forward, 0, true), new ProbeTriangle(a, c, d, Vector3.forward, 0, true),
                new ProbeTriangle(a, d, b, Vector3.back, 0, true), new ProbeTriangle(b, d, c, Vector3.back, 0, true),
            };
        }

        [Test]
        public void SourceClosureDoesNotWeldASubToleranceCrack()
        {
            var geometry = new ProbeTestGeometry(Matrix4x4.identity);
            int source = geometry.Source("Test", false, "Cracked box", 2f, 1f);
            geometry.Box(-Vector3.one, Vector3.one, source);
            var triangles = geometry.Triangles;
            var face = triangles[0];
            var cracked = face.a + Vector3.forward * .000001f;
            Assert.IsTrue(cracked == face.a, "the crack is below Vector3.operator=='s approximate comparison");
            Assert.IsFalse(cracked.Equals(face.a), "the endpoints are still different positions");
            triangles[0] = new ProbeTriangle(cracked, face.b, face.c, face.normal, face.source, face.architecture);
            Assert.IsFalse(new ProbeGeometryIndex(triangles, CancellationToken.None).IsClosedSource(source));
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

        // A collider of an object scaled apart along its axes is still a sphere or a capsule to the physics: its radius goes by
        // the larger scale across it, a capsule's height by the scale along it. One rule for the probes' walls and Visibility's.
        [Test]
        public void ASphereAndACapsuleOfAScaledObjectAreTheOnesThePhysicsHas()
        {
            var ball = new GameObject("Ball_Scaled");
            var pole = new GameObject("Pole_Scaled");
            try
            {
                ball.transform.position = new Vector3(4f, 0f, 0f);
                ball.transform.localScale = new Vector3(1f, 3f, -2f);
                var sphere = ball.AddComponent<SphereCollider>();
                (sphere.center, sphere.radius) = (new Vector3(0f, 1f, 0f), .5f);
                var round = new System.Collections.Generic.List<ProbeTriangle>();
                ProbeColliderCapture.SphereShape(sphere, ball.transform.localToWorldMatrix)(round);
                AssertExtents(round, new Vector3(4f, 3f, 0f), Vector3.one * 1.5f);

                pole.transform.localScale = new Vector3(2f, 1f, 3f);
                var capsule = pole.AddComponent<CapsuleCollider>();
                (capsule.direction, capsule.radius, capsule.height) = (2, .3f, 2f);
                var tall = new System.Collections.Generic.List<ProbeTriangle>();
                ProbeColliderCapture.CapsuleShape(capsule, pole.transform.localToWorldMatrix)(tall);
                AssertExtents(tall, Vector3.zero, new Vector3(.6f, .6f, 3f));

                var capture = new VisibilityWalls.Capture(_ => true);
                capture.Add(sphere);
                capture.Add(capsule);
                CollectionAssert.AreEqual(round.Concat(tall).Select(triangle => triangle.a), capture.primitives.Select(triangle => triangle.a));
            }
            finally
            {
                Object.DestroyImmediate(ball);
                Object.DestroyImmediate(pole);
            }
        }

        // A mirrored copy of a kit piece (one scale below nothing) is ground as the piece itself is: its top looks up, and the
        // open space finds a floor there.
        [TestCase(true, false)]
        [TestCase(true, true)]
        [TestCase(false, true)]
        public void TheFloorOfAMirroredColliderIsAFloor(bool mirrored, bool box)
        {
            var slab = GameObject.CreatePrimitive(PrimitiveType.Cube);
            try
            {
                slab.transform.position = new Vector3(3000f, -.1f, 3000f);
                slab.transform.localScale = new Vector3(mirrored ? -24f : 24f, .2f, 24f);
                if (!box)
                {
                    var mesh = slab.GetComponent<MeshFilter>().sharedMesh;
                    Object.DestroyImmediate(slab.GetComponent<Collider>());
                    slab.AddComponent<MeshCollider>().sharedMesh = mesh;
                }
                Physics.SyncTransforms();
                var at = new Vector3(3000f, 0f, 3000f);
                var region = new Bounds(at + Vector3.up, new Vector3(20f, 6f, 20f));
                var colliders = ProbeColliderCapture.Capture(slab.scene, region, null, 0);
                Assert.AreEqual((box ? 1 : 0, box ? 0 : 1), (colliders.Boxes, colliders.Meshes));

                var index = new ProbeGeometryIndex(colliders.Triangles, CancellationToken.None);
                Assert.IsTrue(index.Ray(at + Vector3.up, Vector3.down, 3f, out var hit));
                Assert.Greater(hit.normal.y, .99f, "the top looks up");
                Assert.IsTrue(index.Ray(at + Vector3.down * 2f, Vector3.up, 3f, out var under));
                Assert.Less(under.normal.y, -.99f, "the underside looks down");

                var surface = ProbeOutdoorSurface.Build(index, new ProbeBox(region.min, region.max), null, null, new ProbeOutdoorSettings(), CancellationToken.None);
                int span = surface.SpanAt(at + Vector3.up, 2f);
                Assert.GreaterOrEqual(span, 0, "the player stands on it");
                Assert.AreEqual(0f, surface.Spans[span].floor, .01f);
            }
            finally
            {
                Object.DestroyImmediate(slab);
            }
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

        // The meshlab-rays plugin (where it loads) and the managed tree on the same soup: the same distances, filtered by
        // source and not, rays starting on a surface included.
        [Test]
        public void ThePluginAnswersAsTheManagedTree()
        {
            if (!TriangleRays.NativeAvailable) Assert.Ignore("The meshlab-rays plugin is not loaded here.");
            var random = new System.Random(19);
            var triangles = RandomSoup(random, 800);
            bool useNative = TriangleRays.UseNative;
            ProbeGeometryIndex native, managed;
            try
            {
                TriangleRays.UseNative = true;
                native = new ProbeGeometryIndex(triangles, CancellationToken.None);
                TriangleRays.UseNative = false;
                managed = new ProbeGeometryIndex(triangles, CancellationToken.None);
            }
            finally { TriangleRays.UseNative = useNative; }
            Assert.IsTrue(native.Native);
            Assert.IsFalse(managed.Native);
            var odd = new ProbeSourceFilter(source => (source & 1) == 1);
            foreach (var filter in new[] { null, odd })
            {
                for (int i = 0; i < 400; i++)
                {
                    var origin = i % 4 == 0 ? triangles[random.Next(triangles.Length)].Center : RandomPoint(random, 6f);
                    var direction = RandomPoint(random, 1f).normalized;
                    bool a = native.Ray(origin, direction, 20f, out var hitA, filter);
                    bool b = managed.Ray(origin, direction, 20f, out var hitB, filter);
                    Assert.AreEqual(b, a, "ray {0}", i);
                    if (a) Assert.AreEqual(hitB.distance, hitA.distance, Epsilon, "ray {0}", i);
                    if (a && filter != null) Assert.IsTrue(filter.Accepts(hitA.source), "ray {0} met a source the filter leaves out", i);

                    var p = RandomPoint(random, 6f);
                    a = native.Nearest(p, 3f, out hitA, filter);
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
