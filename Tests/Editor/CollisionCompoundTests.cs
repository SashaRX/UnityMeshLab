using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    // A part as a few convex shapes of its own elements: each element whole, a box where a box
    // follows it, the nearest joined down to Max Shapes, small and hidden ones left out, and
    // every shape convex and around what it was made of.
    public class CollisionCompoundTests
    {
        readonly List<Vector3> points = new List<Vector3>();
        readonly List<int> indices = new List<int>();

        [SetUp]
        public void Clear()
        {
            points.Clear();
            indices.Clear();
        }

        static CollisionCompound.Settings With(int maxShapes = 8, float minDetail = .04f, float tolerance = .02f)
        {
            var settings = CollisionCompound.Settings.Default;
            settings.maxShapes = maxShapes;
            settings.minDetail = minDetail;
            settings.tolerance = tolerance;
            return settings;
        }

        CollisionCompound.Result Build(CollisionCompound.Settings? settings = null)
        {
            var result = CollisionCompound.Build(points.ToArray(), indices.ToArray(), settings ?? CollisionCompound.Settings.Default);
            Assert.That(result.ok, Is.True, result.error);
            Assert.That(result.shapes.Count, Is.EqualTo(result.boxes + result.hulls));
            int triangles = 0;
            foreach (var shape in result.shapes) triangles += shape.indices.Length / 3;
            Assert.That(result.triangles, Is.EqualTo(triangles));
            return result;
        }

        void Box(float x0, float y0, float z0, float x1, float y1, float z1) =>
            CollisionTestShapes.AddBox(points, indices, new Vector3(x0, y0, z0), new Vector3(x1, y1, z1));

        // A table: a top and four legs under its corners, each an element of its own.
        void Table()
        {
            Box(-1, .9f, -.6f, 1, 1, .6f);
            Box(-.95f, 0, -.55f, -.8f, .9f, -.4f);
            Box(.8f, 0, -.55f, .95f, .9f, -.4f);
            Box(-.95f, 0, .4f, -.8f, .9f, .55f);
            Box(.8f, 0, .4f, .95f, .9f, .55f);
        }

        // How far outside the nearest shape a point of the source stands: 0 when some shape holds it.
        static float Outside(CollisionCompound.Result result, Vector3 point)
        {
            float best = float.MaxValue;
            foreach (var shape in result.shapes)
            {
                float worst = 0;
                for (int t = 0; t < shape.indices.Length; t += 3)
                {
                    Vector3 a = shape.positions[shape.indices[t]], b = shape.positions[shape.indices[t + 1]], c = shape.positions[shape.indices[t + 2]];
                    var normal = Vector3.Cross(b - a, c - a);
                    if (normal.sqrMagnitude < 1e-12f) continue;
                    worst = Mathf.Max(worst, Vector3.Dot(point - a, normal.normalized));
                }
                best = Mathf.Min(best, worst);
            }
            return best;
        }

        // A shape is around what it was made of up to half the tolerance: a corner nearer than that to a hull on fewer is left to it.
        void AssertHoldsEveryPoint(CollisionCompound.Result result)
        {
            foreach (var point in points) Assert.That(Outside(result, point), Is.LessThanOrEqualTo(result.tolerance * .5f + 1e-4f), point.ToString());
        }

        static void AssertConvexAndClosed(CollisionCompound.Result result)
        {
            foreach (var shape in result.shapes)
            {
                Assert.That(CollisionTestShapes.Watertight(shape.positions, shape.indices, out string reason), Is.True, reason);
                // Convex: no corner of the shape stands in front of one of its faces.
                for (int t = 0; t < shape.indices.Length; t += 3)
                {
                    Vector3 a = shape.positions[shape.indices[t]], b = shape.positions[shape.indices[t + 1]], c = shape.positions[shape.indices[t + 2]];
                    var normal = Vector3.Cross(b - a, c - a);
                    if (normal.sqrMagnitude < 1e-12f) continue;
                    foreach (var corner in shape.positions)
                        Assert.That(Vector3.Dot(corner - a, normal.normalized), Is.LessThan(1e-3f));
                }
            }
        }

        [Test]
        public void EachElement_IsAShapeOfItsOwn_ABoxWhereItIsOne()
        {
            Table();
            var result = Build();
            Assert.That(result.elements, Is.EqualTo(5));
            Assert.That(result.boxes, Is.EqualTo(5));
            Assert.That(result.hulls, Is.EqualTo(0));
            Assert.That(result.triangles, Is.EqualTo(60));
            Assert.That(result.joinedAt, Is.EqualTo(result.tolerance), "nothing was joined for the limit");
            AssertHoldsEveryPoint(result);
            AssertConvexAndClosed(result);
        }

        [Test]
        public void OverTheLimit_TheNearestAreJoined_AndTheResultSaysHowFar()
        {
            Table();
            var result = Build(With(maxShapes: 3));
            Assert.That(result.shapes.Count, Is.LessThanOrEqualTo(3));
            Assert.That(result.shapes.Count, Is.GreaterThan(1), "the limit is a most, not one hull");
            Assert.That(result.joinedAt, Is.GreaterThan(result.tolerance));
            AssertHoldsEveryPoint(result);
            AssertConvexAndClosed(result);
        }

        [Test]
        public void ALimitOfOne_IsOneShapeAroundThePart()
        {
            Table();
            var result = Build(With(maxShapes: 1));
            Assert.That(result.shapes.Count, Is.EqualTo(1));
            AssertHoldsEveryPoint(result);
            AssertConvexAndClosed(result);
        }

        [Test]
        public void ElementsOneShapeFollows_AreJoinedWithinTheTolerance()
        {
            // Two planks end to end, a hair between them: one box follows both.
            Box(0, 0, 0, 1, .1f, .3f);
            Box(1.01f, 0, 0, 2, .1f, .3f);
            var result = Build();
            Assert.That(result.elements, Is.EqualTo(2));
            Assert.That(result.shapes.Count, Is.EqualTo(1));
            Assert.That(result.boxes, Is.EqualTo(1));
            Assert.That(result.joinedAt, Is.EqualTo(result.tolerance));
        }

        [Test]
        public void ASmallElement_IsLeftOut_AndOneInsideAnothersShapeIsLeftToIt()
        {
            Box(-1, 0, -1, 1, 1, 1);
            // A bolt beside the body, and a block inside it.
            Box(1.2f, .5f, 0, 1.25f, .55f, .05f);
            Box(-.2f, .2f, -.2f, .2f, .6f, .2f);
            var result = Build();
            Assert.That(result.elements, Is.EqualTo(3));
            Assert.That(result.shapes.Count, Is.EqualTo(1));
            Assert.That(result.leftOut, Is.EqualTo(1));
            Assert.That(result.absorbed, Is.EqualTo(1));
            // With no detail limit the bolt is a shape too.
            Assert.That(Build(With(minDetail: 0)).shapes.Count, Is.EqualTo(2));
        }

        [Test]
        public void ARoundElement_IsAHullOnTheCornersAllowed_AroundIt()
        {
            CollisionTestShapes.AddTube(points, indices, new[] { new Vector2(0, 0), new Vector2(2, 0) }, .4f, 24);
            var settings = CollisionCompound.Settings.Default;
            settings.maxVertices = 12;
            var result = Build(settings);
            Assert.That(result.shapes.Count, Is.EqualTo(1));
            foreach (var shape in result.shapes) Assert.That(shape.positions.Length, Is.LessThanOrEqualTo(12));
            AssertConvexAndClosed(result);
        }

        [Test]
        public void ABentElement_IsNotCut_ItsHullClosesTheBend()
        {
            // An L in one piece: one element, so one shape, whatever air stands in its corner.
            CollisionTestShapes.AddPrism(points, indices, new[]
            {
                new Vector2(0, 0), new Vector2(2, 0), new Vector2(2, .5f), new Vector2(.5f, .5f), new Vector2(.5f, 2), new Vector2(0, 2),
            }, .5f);
            var result = Build();
            Assert.That(result.elements, Is.EqualTo(1));
            Assert.That(result.shapes.Count, Is.EqualTo(1));
            AssertHoldsEveryPoint(result);
        }

        [Test]
        public void SettingsOutOfRange_AndAMeshWithNoSurface_AreRefusedInWords()
        {
            Table();
            var result = CollisionCompound.Build(points.ToArray(), indices.ToArray(), With(maxShapes: 0));
            Assert.That(result.ok, Is.False);
            Assert.That(result.error, Does.Contain("Max Shapes"));
            var flat = CollisionCompound.Build(new[] { Vector3.zero, Vector3.right, Vector3.right * 2 }, new[] { 0, 1, 2 }, CollisionCompound.Settings.Default);
            Assert.That(flat.ok, Is.False);
            Assert.That(flat.error, Is.Not.Empty);
        }
    }
}
