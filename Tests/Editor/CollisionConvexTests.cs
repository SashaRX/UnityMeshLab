using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    // A model as one convex shape: its hull on a few corners, a box where a box follows it, or
    // the primitive that stands closest, each around every point of the model.
    public class CollisionConvexTests
    {
        readonly List<Vector3> points = new List<Vector3>();
        readonly List<int> indices = new List<int>();

        [SetUp]
        public void Clear()
        {
            points.Clear();
            indices.Clear();
        }

        CollisionConvex.Result Build(CollisionConvex.Want want, int maxVertices = 16)
        {
            var result = CollisionConvex.Build(points.ToArray(), indices.ToArray(),
                new CollisionConvex.Settings { want = want, tolerance = .02f, maxVertices = maxVertices });
            Assert.That(result.ok, Is.True, result.error);
            Assert.That(result.triangles, Is.EqualTo(result.indices.Length / 3));
            Assert.That(CollisionTestShapes.Watertight(result.positions, result.indices, out string reason), Is.True, reason);
            Assert.That(CollisionTestShapes.Volume(result.positions, result.indices), Is.GreaterThan(0), "faces outwards");
            return result;
        }

        void Box(float x0, float y0, float z0, float x1, float y1, float z1) =>
            CollisionTestShapes.AddBox(points, indices, new Vector3(x0, y0, z0), new Vector3(x1, y1, z1));

        void Dense(int levels)
        {
            var p = points.ToArray();
            var i = indices.ToArray();
            for (int l = 0; l < levels; l++) CollisionTestShapes.Subdivide(ref p, ref i);
            points.Clear(); points.AddRange(p);
            indices.Clear(); indices.AddRange(i);
        }

        // A ball of this radius about a centre: a subdivided box pushed out to the sphere.
        void Ball(Vector3 center, float radius)
        {
            Box(-1, -1, -1, 1, 1, 1);
            Dense(3);
            for (int v = 0; v < points.Count; v++) points[v] = center + points[v].normalized * radius;
        }

        void Turn(Quaternion rotation)
        {
            for (int v = 0; v < points.Count; v++) points[v] = rotation * points[v];
        }

        // How far the model's farthest point lies outside the shape's faces.
        float Outside(CollisionConvex.Result result)
        {
            float worst = 0;
            for (int i = 0; i + 2 < result.indices.Length; i += 3)
            {
                Vector3 a = result.positions[result.indices[i]], b = result.positions[result.indices[i + 1]], c = result.positions[result.indices[i + 2]];
                var normal = Vector3.Cross(b - a, c - a).normalized;
                foreach (var p in points) worst = Mathf.Max(worst, Vector3.Dot(p - a, normal));
            }
            return worst;
        }

        static float[] Sorted(Vector3 size)
        {
            var sides = new[] { size.x, size.y, size.z };
            System.Array.Sort(sides);
            return sides;
        }

        static readonly Vector2[] Corner = { new Vector2(0, 0), new Vector2(2, 0), new Vector2(2, .5f), new Vector2(.5f, .5f), new Vector2(.5f, 2), new Vector2(0, 2) };

        [Test]
        public void Box_AsAHull_IsTheBox()
        {
            Box(-1, 0, -.5f, 1, 1, .5f);
            Dense(2);
            var result = Build(CollisionConvex.Want.Hull);
            Assert.That(result.kind, Is.EqualTo(CollisionConvex.Kind.Box));
            Assert.That(result.triangles, Is.EqualTo(12));
            Assert.That(Sorted(result.size), Is.EqualTo(new[] { 1f, 1f, 2f }).Within(1e-4f));
            Assert.That((result.center - new Vector3(0, .5f, 0)).magnitude, Is.LessThan(1e-4f));
            Assert.That(result.air, Is.LessThan(1e-4f));
        }

        [Test]
        public void PartNoBoxFollows_IsItsHull_AroundAllOfIt()
        {
            CollisionTestShapes.AddPrism(points, indices, Corner, 1);
            Dense(2);
            var result = Build(CollisionConvex.Want.Hull);
            Assert.That(result.kind, Is.EqualTo(CollisionConvex.Kind.Hull));
            Assert.That(result.positions.Length, Is.LessThanOrEqualTo(16));
            Assert.That(Outside(result), Is.LessThan(.02f * result.diagonal));
            // The corner's hull: the prism of its five outer corners.
            Assert.That(CollisionTestShapes.Volume(result.positions, result.indices), Is.EqualTo(2.875f).Within(.03f));
            // It stands over the inner corner, as far as that is from the slanted face.
            Assert.That(result.air, Is.GreaterThan(.5f));
        }

        [Test]
        public void HullKeepsToItsCorners()
        {
            Ball(Vector3.zero, 1);
            var result = Build(CollisionConvex.Want.Hull, 8);
            Assert.That(result.kind, Is.EqualTo(CollisionConvex.Kind.Hull));
            Assert.That(result.positions.Length, Is.LessThanOrEqualTo(8));
        }

        [Test]
        public void TurnedBox_IsABoxAlongItsOwnSides()
        {
            Box(-1.5f, -.25f, -.5f, 1.5f, .25f, .5f);
            Dense(1);
            Turn(Quaternion.AngleAxis(33, new Vector3(1, 2, .5f).normalized));
            var result = Build(CollisionConvex.Want.Box);
            Assert.That(result.kind, Is.EqualTo(CollisionConvex.Kind.Box));
            Assert.That(Sorted(result.size), Is.EqualTo(new[] { .5f, 1f, 3f }).Within(1e-3f));
            Assert.That(result.air, Is.LessThan(1e-3f));
            Assert.That(Outside(result), Is.LessThan(1e-3f));
        }

        [Test]
        public void Ball_AsAPrimitive_IsASphere()
        {
            var center = new Vector3(.3f, -2, 1);
            Ball(center, 1.5f);
            var result = Build(CollisionConvex.Want.Primitive);
            Assert.That(result.kind, Is.EqualTo(CollisionConvex.Kind.Sphere));
            Assert.That(result.radius, Is.EqualTo(1.5f).Within(.01f));
            Assert.That((result.center - center).magnitude, Is.LessThan(.01f));
            foreach (var p in points) Assert.That((p - result.center).magnitude, Is.LessThanOrEqualTo(result.radius * 1.0001f));
            Assert.That(result.positions.Length, Is.EqualTo(2 + (CollisionConvex.CapRings * 2 - 1) * CollisionConvex.Sides));
        }

        [Test]
        public void StraightTube_AsAPrimitive_IsACapsule_APlankABox()
        {
            Box(-1.5f, 0, -.4f, 1.5f, .1f, .4f);
            Dense(1);
            Assert.That(Build(CollisionConvex.Want.Primitive).kind, Is.EqualTo(CollisionConvex.Kind.Box));

            Clear();
            CollisionTestShapes.AddTube(points, indices, new[] { new Vector2(-1.5f, 0), new Vector2(0, 0), new Vector2(1.5f, 0) }, .2f, 12);
            Assert.That(Build(CollisionConvex.Want.Primitive).kind, Is.EqualTo(CollisionConvex.Kind.Capsule), "round all along: closer than a box's corners");

            var capsule = Build(CollisionConvex.Want.Capsule);
            Assert.That(capsule.kind, Is.EqualTo(CollisionConvex.Kind.Capsule));
            Assert.That(capsule.radius, Is.EqualTo(.2f).Within(.002f));
            Assert.That(capsule.height, Is.EqualTo(3.4f).Within(.01f), "the round ends stand past the flat ones");
            Assert.That(Mathf.Abs(capsule.axes[0].x), Is.EqualTo(1).Within(1e-3f));
            Assert.That(capsule.center.magnitude, Is.LessThan(.01f));
            Assert.That(capsule.air, Is.EqualTo(.2f).Within(.02f));
        }

        [Test]
        public void RoundEndedRod_AsAPrimitive_IsACapsule()
        {
            // A capsule's own mesh, turned: the model is a rod with round ends.
            CollisionTestShapes.AddTube(points, indices, new[] { new Vector2(-1.5f, 0), new Vector2(0, 0), new Vector2(1.5f, 0) }, .2f, 12);
            var rod = Build(CollisionConvex.Want.Capsule);
            points.Clear(); points.AddRange(rod.positions);
            indices.Clear(); indices.AddRange(rod.indices);
            var axis = Quaternion.AngleAxis(40, Vector3.up) * Vector3.right;
            Turn(Quaternion.AngleAxis(40, Vector3.up));

            // The mesh stands around its capsule, so the rod is as much thicker and longer as its corners stand out.
            float thick = 0;
            foreach (var p in rod.positions) thick = Mathf.Max(thick, new Vector2(p.y, p.z).magnitude);
            Assert.That(thick, Is.InRange(.2f, .2f * 1.08f));
            var result = Build(CollisionConvex.Want.Primitive);
            Assert.That(result.kind, Is.EqualTo(CollisionConvex.Kind.Capsule));
            Assert.That(result.radius, Is.EqualTo(thick).Within(.005f));
            Assert.That(result.height, Is.EqualTo(3f + thick * 2).Within(.02f));
            Assert.That(Mathf.Abs(Vector3.Dot(result.axes[0], axis)), Is.EqualTo(1).Within(.01f));
            // Its mesh stands around it again, by its corners over its sides.
            Assert.That(result.air, Is.LessThan(thick * .15f));
        }

        [Test]
        public void EveryPrimitiveHoldsEveryPoint()
        {
            CollisionTestShapes.AddPrism(points, indices, Corner, 1);
            Dense(1);
            Turn(Quaternion.AngleAxis(20, new Vector3(0, 1, 1).normalized));
            var box = Build(CollisionConvex.Want.Box);
            Assert.That(Outside(box), Is.LessThan(1e-3f));
            var sphere = Build(CollisionConvex.Want.Sphere);
            var capsule = Build(CollisionConvex.Want.Capsule);
            // Their meshes too: the faces between a round shape's corners stand outside it.
            Assert.That(Outside(sphere), Is.LessThan(1e-3f));
            Assert.That(Outside(capsule), Is.LessThan(1e-3f));
            float half = capsule.height * .5f - capsule.radius;
            foreach (var p in points)
            {
                Assert.That((p - sphere.center).magnitude, Is.LessThanOrEqualTo(sphere.radius * 1.0001f));
                float along = Mathf.Clamp(Vector3.Dot(p - capsule.center, capsule.axes[0]), -half, half);
                Assert.That((p - capsule.center - capsule.axes[0] * along).magnitude, Is.LessThanOrEqualTo(capsule.radius * 1.0001f));
            }
        }

        [Test]
        public void SphereAroundABox_ItsMeshHoldsTheCornersBetweenItsOwn()
        {
            Box(-1, -1, -1, 1, 1, 1);
            var sphere = Build(CollisionConvex.Want.Sphere);
            Assert.That(sphere.radius, Is.EqualTo(Mathf.Sqrt(3)).Within(1e-4f));
            Assert.That(Outside(sphere), Is.LessThan(1e-4f));
            // No farther out than the faces need: a twelve-sided ring's corners stand a few hundredths over its sides.
            foreach (var p in sphere.positions) Assert.That(p.magnitude, Is.InRange(sphere.radius, sphere.radius * 1.08f));
        }

        [Test]
        public void SmallestSphere_OfABoxIsThroughItsCorners_OfACardThroughItsOutline()
        {
            var corners = new List<Vector3>();
            for (int i = 0; i < 8; i++) corners.Add(new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -2 : 2, (i & 4) == 0 ? -3 : 3) + Vector3.one);
            corners.Add(Vector3.one);
            var ball = CollisionConvex.Enclosing(corners);
            Assert.That(System.Math.Sqrt(ball.r2), Is.EqualTo(Mathf.Sqrt(14)).Within(1e-5));
            Assert.That((new Vector3((float)ball.x, (float)ball.y, (float)ball.z) - Vector3.one).magnitude, Is.LessThan(1e-5f));

            var card = new List<Vector3> { new Vector3(0, 0, 0), new Vector3(4, 0, 0), new Vector3(4, 3, 0), new Vector3(0, 3, 0), new Vector3(1, 1, 0) };
            ball = CollisionConvex.Enclosing(card);
            Assert.That(System.Math.Sqrt(ball.r2), Is.EqualTo(2.5).Within(1e-5));
            Assert.That(ball.z, Is.EqualTo(0).Within(1e-6));

            var line = new List<Vector3> { new Vector3(0, 0, 0), new Vector3(1, 1, 1), new Vector3(3, 3, 3), new Vector3(2, 2, 2) };
            Assert.That(System.Math.Sqrt(CollisionConvex.Enclosing(line).r2), Is.EqualTo(Mathf.Sqrt(27) * .5f).Within(1e-5));
        }

        [Test]
        public void Card_AsAHull_IsAThinBox()
        {
            points.AddRange(new[] { new Vector3(0, 0, 0), new Vector3(2, 0, 0), new Vector3(2, 1, 0), new Vector3(0, 1, 0) });
            indices.AddRange(new[] { 0, 1, 2, 0, 2, 3 });
            var result = Build(CollisionConvex.Want.Hull);
            Assert.That(result.kind, Is.EqualTo(CollisionConvex.Kind.Box));
            var sides = Sorted(result.size);
            Assert.That(sides[0], Is.GreaterThan(0).And.LessThan(.05f));
            Assert.That(sides[1], Is.EqualTo(1).Within(1e-4f));
            Assert.That(sides[2], Is.EqualTo(2).Within(1e-4f));
        }

        [Test]
        public void SettingsOutOfRange_AreRefused()
        {
            Box(0, 0, 0, 1, 1, 1);
            foreach (var settings in new[]
            {
                new CollisionConvex.Settings { tolerance = 0, maxVertices = 16 },
                new CollisionConvex.Settings { tolerance = .5f, maxVertices = 16 },
                new CollisionConvex.Settings { tolerance = .02f, maxVertices = 3 },
                new CollisionConvex.Settings { tolerance = .02f, maxVertices = 256 },
            })
            {
                var result = CollisionConvex.Build(points.ToArray(), indices.ToArray(), settings);
                Assert.That(result.ok, Is.False);
                Assert.That(result.error, Is.Not.Empty);
            }
        }

        [Test]
        public void MeshWithoutArea_IsRefused()
        {
            points.AddRange(new[] { Vector3.zero, Vector3.right, Vector3.right * 2 });
            indices.AddRange(new[] { 0, 1, 2 });
            var result = CollisionConvex.Build(points.ToArray(), indices.ToArray(), CollisionConvex.Settings.Default);
            Assert.That(result.ok, Is.False);
            Assert.That(result.error, Is.Not.Empty);
        }
    }
}
