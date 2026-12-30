using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.MeshLab.Tests
{
    // The one convex hull: its corners are points of the set, its triangles face outwards, every
    // point of the set lies inside; a set without volume has no hull.
    public class ConvexHullTests
    {
        static List<Vector3> BoxPoints(Vector3 min, Vector3 max, int inner)
        {
            var points = new List<Vector3>();
            for (int i = 0; i < 8; i++)
                points.Add(new Vector3((i & 1) == 0 ? min.x : max.x, (i & 2) == 0 ? min.y : max.y, (i & 4) == 0 ? min.z : max.z));
            var random = new System.Random(7);
            for (int i = 0; i < inner; i++)
                points.Add(new Vector3(
                    Mathf.Lerp(min.x, max.x, (float)random.NextDouble()),
                    Mathf.Lerp(min.y, max.y, (float)random.NextDouble()),
                    Mathf.Lerp(min.z, max.z, (float)random.NextDouble())));
            return points;
        }

        static float Outside(Vector3[] vertices, int[] triangles, Vector3 point)
        {
            float outside = float.MinValue;
            for (int i = 0; i < triangles.Length; i += 3)
            {
                var a = vertices[triangles[i]];
                var normal = Vector3.Cross(vertices[triangles[i + 1]] - a, vertices[triangles[i + 2]] - a).normalized;
                outside = Mathf.Max(outside, Vector3.Dot(normal, point - a));
            }
            return outside;
        }

        [Test]
        public void Box_WithPointsInside_IsItsEightCorners()
        {
            var points = BoxPoints(new Vector3(-1, 0, 2), new Vector3(3, 1, 4), 200);
            Assert.That(ConvexHull.Build(points, out var vertices, out var triangles), Is.True);
            Assert.That(vertices.Length, Is.EqualTo(8));
            Assert.That(triangles.Length, Is.EqualTo(36));
            Assert.That(ConvexHull.Volume(vertices, triangles), Is.EqualTo(4 * 1 * 2).Within(1e-4));
        }

        [Test]
        public void Triangles_FaceOutwards()
        {
            var points = BoxPoints(Vector3.zero, Vector3.one, 0);
            ConvexHull.Build(points, out var vertices, out var triangles);
            var centre = Vector3.one * .5f;
            for (int i = 0; i < triangles.Length; i += 3)
            {
                var a = vertices[triangles[i]];
                var normal = Vector3.Cross(vertices[triangles[i + 1]] - a, vertices[triangles[i + 2]] - a);
                Assert.That(Vector3.Dot(normal, a - centre), Is.GreaterThan(0), "a triangle faces the centre");
            }
        }

        [Test]
        public void EveryPoint_IsInsideTheHull()
        {
            var random = new System.Random(11);
            var points = new List<Vector3>();
            for (int i = 0; i < 500; i++)
                points.Add(new Vector3((float)random.NextDouble() - .5f, (float)random.NextDouble() - .5f, (float)random.NextDouble() - .5f).normalized * (float)(.5 + random.NextDouble()));
            Assert.That(ConvexHull.Build(points, out var vertices, out var triangles), Is.True);
            foreach (var p in points) Assert.That(Outside(vertices, triangles, p), Is.LessThan(1e-4f));
            Assert.That(CollisionTestShapes.Watertight(vertices, triangles, out string reason), Is.True, reason);
        }

        [Test]
        public void Sphere_KeepsEveryPointAsACorner()
        {
            var points = new List<Vector3>();
            for (int ring = 1; ring < 8; ring++)
                for (int side = 0; side < 12; side++)
                {
                    float polar = Mathf.PI * ring / 8, turn = 2 * Mathf.PI * side / 12;
                    points.Add(new Vector3(Mathf.Sin(polar) * Mathf.Cos(turn), Mathf.Cos(polar), Mathf.Sin(polar) * Mathf.Sin(turn)));
                }
            points.Add(Vector3.up);
            points.Add(Vector3.down);
            Assert.That(ConvexHull.Build(points, out var vertices, out var triangles), Is.True);
            Assert.That(vertices.Length, Is.EqualTo(points.Count));
            Assert.That(triangles.Length / 3, Is.EqualTo(2 * points.Count - 4));
        }

        // Every point is a corner here, so the hull grows by one point at a time to some ten thousand faces.
        [Test]
        public void DenseSphere_KeepsEveryPointAsACorner()
        {
            var random = new System.Random(3);
            var points = new List<Vector3>();
            for (int i = 0; i < 5000; i++)
            {
                double height = 2 * random.NextDouble() - 1, turn = 2 * System.Math.PI * random.NextDouble(), radius = System.Math.Sqrt(1 - height * height);
                points.Add(new Vector3((float)(radius * System.Math.Cos(turn)), (float)height, (float)(radius * System.Math.Sin(turn))));
            }
            Assert.That(ConvexHull.Build(points, out var vertices, out var triangles), Is.True);
            Assert.That(vertices.Length, Is.EqualTo(points.Count));
            Assert.That(triangles.Length / 3, Is.EqualTo(2 * points.Count - 4));
            Assert.That(CollisionTestShapes.Watertight(vertices, triangles, out string reason), Is.True, reason);
            Assert.That(ConvexHull.Volume(vertices, triangles), Is.EqualTo(4 * System.Math.PI / 3).Within(.02));
        }

        [Test]
        public void FlatLineAndSinglePoint_HaveNoHull()
        {
            var flat = new List<Vector3> { Vector3.zero, Vector3.right, Vector3.forward, new Vector3(1, 0, 1), new Vector3(.3f, 0, .6f) };
            Assert.That(ConvexHull.Build(flat, out _, out _), Is.False);
            var line = new List<Vector3> { Vector3.zero, Vector3.right, Vector3.right * 2, Vector3.right * 3 };
            Assert.That(ConvexHull.Build(line, out _, out _), Is.False);
            var one = new List<Vector3> { Vector3.one, Vector3.one, Vector3.one, Vector3.one };
            Assert.That(ConvexHull.Build(one, out _, out _), Is.False);
            Assert.That(ConvexHull.Build(new List<Vector3> { Vector3.zero, Vector3.one }, out _, out _), Is.False);
        }

        [Test]
        public void SmallAndFarFromTheOrigin_StillBuilds()
        {
            var points = BoxPoints(new Vector3(1000, 1000, 1000), new Vector3(1000.01f, 1000.02f, 1000.03f), 20);
            Assert.That(ConvexHull.Build(points, out var vertices, out _), Is.True);
            Assert.That(vertices.Length, Is.EqualTo(8));
        }
    }
}
