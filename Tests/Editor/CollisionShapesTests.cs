using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.MeshLab.Tests
{
    // A collider as a few simple shapes: a box where a box follows the part, parts apart kept
    // apart, a part no convex shape follows cut along the model's axes, nothing standing in the
    // air farther than the tolerance.
    public class CollisionShapesTests
    {
        sealed class Model
        {
            internal readonly List<Vector3> points = new List<Vector3>();
            internal readonly List<int> indices = new List<int>();

            internal Model Box(Vector3 min, Vector3 max, Quaternion? turn = null)
            {
                int first = points.Count;
                for (int i = 0; i < 8; i++)
                {
                    var p = new Vector3((i & 1) == 0 ? min.x : max.x, (i & 2) == 0 ? min.y : max.y, (i & 4) == 0 ? min.z : max.z);
                    points.Add(turn.HasValue ? turn.Value * p : p);
                }
                foreach (int i in new[] { 0, 4, 6, 0, 6, 2, 1, 3, 7, 1, 7, 5, 0, 1, 5, 0, 5, 4, 2, 6, 7, 2, 7, 3, 0, 2, 3, 0, 3, 1, 4, 5, 7, 4, 7, 6 })
                    indices.Add(first + i);
                return this;
            }

            internal CollisionShapes.Result Build(CollisionShapes.Settings? settings = null) =>
                CollisionShapes.Build(points.ToArray(), indices.ToArray(), settings ?? CollisionShapes.Settings.Default);
        }

        // A closed prism over an outline in XY (counter-clockwise seen from +Z), from z = 0 to depth: one element.
        static Model Prism(Vector2[] outline, float depth)
        {
            var model = new Model();
            int n = outline.Length;
            foreach (var p in outline) model.points.Add(new Vector3(p.x, p.y, 0));
            foreach (var p in outline) model.points.Add(new Vector3(p.x, p.y, depth));
            for (int i = 0; i < n; i++)
            {
                int j = (i + 1) % n;
                model.indices.AddRange(new[] { i, j, n + j, i, n + j, n + i });
            }
            // The caps as ear-free fans only for outlines star-shaped from their first corner's neighbour: the tests use such.
            var ears = Triangulate(outline);
            for (int i = 0; i < ears.Count; i += 3)
            {
                model.indices.AddRange(new[] { ears[i], ears[i + 2], ears[i + 1] });
                model.indices.AddRange(new[] { n + ears[i], n + ears[i + 1], n + ears[i + 2] });
            }
            return model;
        }

        // Ear clipping of a simple counter-clockwise polygon.
        static List<int> Triangulate(Vector2[] outline)
        {
            var left = Enumerable.Range(0, outline.Length).ToList();
            var triangles = new List<int>();
            int guard = 0;
            while (left.Count > 3 && guard++ < 1000)
            {
                for (int i = 0; i < left.Count; i++)
                {
                    int a = left[(i + left.Count - 1) % left.Count], b = left[i], c = left[(i + 1) % left.Count];
                    if (Cross(outline[b] - outline[a], outline[c] - outline[b]) <= 1e-9f) continue;
                    bool empty = true;
                    foreach (int other in left)
                        if (other != a && other != b && other != c && Inside(outline[other], outline[a], outline[b], outline[c])) { empty = false; break; }
                    if (!empty) continue;
                    triangles.AddRange(new[] { a, b, c });
                    left.RemoveAt(i);
                    break;
                }
            }
            triangles.AddRange(left);
            return triangles;
        }

        static float Cross(Vector2 u, Vector2 v) => u.x * v.y - u.y * v.x;

        static bool Inside(Vector2 p, Vector2 a, Vector2 b, Vector2 c) =>
            Cross(b - a, p - a) >= 0 && Cross(c - b, p - b) >= 0 && Cross(a - c, p - c) >= 0;

        static float Volume(CollisionShapes.Result result) =>
            (float)result.shapes.Sum(shape => ConvexHull.Volume(shape.positions, shape.indices));

        static void AssertClosedOutwards(CollisionShapes.Result result)
        {
            foreach (var shape in result.shapes)
            {
                Assert.That(CollisionTestShapes.Watertight(shape.positions, shape.indices, out string reason), Is.True, reason);
                Assert.That(ConvexHull.Volume(shape.positions, shape.indices), Is.GreaterThan(0), "a shape is inside out");
            }
        }

        [Test]
        public void Box_IsOneBoxOfItsSize()
        {
            var result = new Model().Box(new Vector3(-1, 0, -.5f), new Vector3(1, 1, .5f)).Build();
            Assert.That(result.ok, Is.True, result.error);
            Assert.That(result.shapes.Count, Is.EqualTo(1));
            var shape = result.shapes[0];
            Assert.That(shape.kind, Is.EqualTo(CollisionShapes.Kind.Box));
            Assert.That(shape.indices.Length, Is.EqualTo(36));
            Assert.That((shape.size - new Vector3(2, 1, 1)).magnitude, Is.LessThan(1e-4f));
            Assert.That((shape.center - new Vector3(0, .5f, 0)).magnitude, Is.LessThan(1e-4f));
            AssertClosedOutwards(result);
        }

        [Test]
        public void DenseBox_IsOneBoxOfTwelveTriangles()
        {
            // The box the Collision tab's job tests generate from: 432 triangles on a grid.
            CollisionTestShapes.GridBox(new Vector3(2, 1, 1), 6, out var positions, out var indices);
            var result = CollisionShapes.Build(positions, indices, CollisionShapes.Settings.Default);
            Assert.That(result.ok, Is.True, result.error);
            Assert.That(result.shapes.Count, Is.EqualTo(1));
            Assert.That(result.shapes[0].kind, Is.EqualTo(CollisionShapes.Kind.Box));
            Assert.That(result.shapes[0].positions.Length, Is.EqualTo(8));
            Assert.That(result.triangles, Is.EqualTo(12));
            Assert.That(Sorted(result.shapes[0].size), Is.EqualTo(new[] { 1f, 1f, 2f }).Within(1e-4f));
        }

        [Test]
        public void TurnedBox_IsABoxAlongItsOwnFaces()
        {
            var turn = Quaternion.AngleAxis(30, Vector3.up);
            var result = new Model().Box(new Vector3(-1, 0, -.25f), new Vector3(1, 1, .25f), turn).Build();
            Assert.That(result.shapes.Count, Is.EqualTo(1));
            var shape = result.shapes[0];
            Assert.That(shape.kind, Is.EqualTo(CollisionShapes.Kind.Box));
            // Not the box along the node's axes, which is larger: the part's own.
            Assert.That(Volume(result), Is.EqualTo(2 * 1 * .5f).Within(1e-3f));
            var sizes = new[] { shape.size.x, shape.size.y, shape.size.z }.OrderBy(v => v).ToArray();
            Assert.That(sizes[0], Is.EqualTo(.5f).Within(1e-3f));
            Assert.That(sizes[1], Is.EqualTo(1f).Within(1e-3f));
            Assert.That(sizes[2], Is.EqualTo(2f).Within(1e-3f));
        }

        [Test]
        public void TwoBoxesApart_StayTwo_AndTheGapStaysOpen()
        {
            var result = new Model()
                .Box(new Vector3(0, 0, 0), new Vector3(1, 1, 1))
                .Box(new Vector3(1.5f, 0, 0), new Vector3(2.5f, 1, 1)).Build();
            Assert.That(result.shapes.Count, Is.EqualTo(2));
            Assert.That(result.shapes.All(s => s.kind == CollisionShapes.Kind.Box), Is.True);
            Assert.That(Volume(result), Is.EqualTo(2f).Within(1e-3f));
        }

        [Test]
        public void TwoBoxesAHairApart_AreOneShape()
        {
            // 5 mm between two 1 m blocks: far under twice the tolerance.
            var result = new Model()
                .Box(new Vector3(0, 0, 0), new Vector3(1, 1, 1))
                .Box(new Vector3(1.005f, 0, 0), new Vector3(2, 1, 1)).Build();
            Assert.That(result.shapes.Count, Is.EqualTo(1));
            Assert.That(result.shapes[0].kind, Is.EqualTo(CollisionShapes.Kind.Box));
        }

        [Test]
        public void LShapedBlock_IsTwoBoxes_WithNothingInItsCorner()
        {
            var outline = new[] { new Vector2(0, 0), new Vector2(2, 0), new Vector2(2, 1), new Vector2(1, 1), new Vector2(1, 2), new Vector2(0, 2) };
            var result = Prism(outline, 1).Build();
            Assert.That(result.ok, Is.True, result.error);
            Assert.That(result.elements, Is.EqualTo(1));
            Assert.That(result.shapes.Count, Is.EqualTo(2));
            Assert.That(result.shapes.All(s => s.kind == CollisionShapes.Kind.Box), Is.True);
            Assert.That(Volume(result), Is.EqualTo(3f).Within(.01f));
            AssertClosedOutwards(result);
        }

        [Test]
        public void Channel_KeepsItsOpening()
        {
            // A U: two walls 0.2 wide on a 0.2 floor, the opening 1.6 wide.
            var outline = new[] {
                new Vector2(0, 0), new Vector2(2, 0), new Vector2(2, 1), new Vector2(1.8f, 1),
                new Vector2(1.8f, .2f), new Vector2(.2f, .2f), new Vector2(.2f, 1), new Vector2(0, 1) };
            var result = Prism(outline, 1).Build();
            Assert.That(result.shapes.Count, Is.EqualTo(3));
            Assert.That(result.shapes.All(s => s.kind == CollisionShapes.Kind.Box), Is.True);
            float solid = 2 * .2f + 2 * (.2f * .8f);
            Assert.That(Volume(result), Is.EqualTo(solid).Within(.01f));
        }

        [Test]
        public void Table_IsATopAndFourLegs()
        {
            var model = new Model().Box(new Vector3(0, .7f, 0), new Vector3(2, .8f, 1));
            foreach (var corner in new[] { new Vector3(.05f, 0, .05f), new Vector3(1.85f, 0, .05f), new Vector3(.05f, 0, .85f), new Vector3(1.85f, 0, .85f) })
                model.Box(corner, corner + new Vector3(.1f, .7f, .1f));
            var result = model.Build();
            Assert.That(result.elements, Is.EqualTo(5));
            Assert.That(result.shapes.Count, Is.EqualTo(5));
            Assert.That(result.boxes, Is.EqualTo(5));
            Assert.That(result.triangles, Is.EqualTo(60));
        }

        [Test]
        public void BoxWithoutUnderside_IsOneSolidBox()
        {
            var model = new Model().Box(Vector3.zero, new Vector3(1, 1, 1));
            // The −y face (third pair of triangles) goes.
            model.indices.RemoveRange(12, 6);
            var result = model.Build();
            Assert.That(result.shapes.Count, Is.EqualTo(1));
            Assert.That(result.shapes[0].kind, Is.EqualTo(CollisionShapes.Kind.Box));
        }

        [Test]
        public void Sheet_IsAThinBox()
        {
            var model = new Model();
            model.points.AddRange(new[] { new Vector3(0, 0, 0), new Vector3(2, 0, 0), new Vector3(2, 1, 0), new Vector3(0, 1, 0) });
            model.indices.AddRange(new[] { 0, 1, 2, 0, 2, 3 });
            var result = model.Build();
            Assert.That(result.ok, Is.True, result.error);
            Assert.That(result.shapes.Count, Is.EqualTo(1));
            var size = result.shapes[0].size;
            Assert.That(Mathf.Min(size.x, Mathf.Min(size.y, size.z)), Is.LessThan(.05f).And.GreaterThan(0));
            AssertClosedOutwards(result);
        }

        // An outline in XY as a sheet without thickness: one element, not closed.
        static Model Plate(Vector2[] outline, Quaternion? turn = null)
        {
            var model = new Model();
            foreach (var p in outline) model.points.Add((turn ?? Quaternion.identity) * new Vector3(p.x, p.y, 0));
            model.indices.AddRange(Triangulate(outline));
            return model;
        }

        static float[] Sorted(Vector3 size)
        {
            var sides = new[] { size.x, size.y, size.z };
            System.Array.Sort(sides);
            return sides;
        }

        [Test]
        public void LShapedSheet_IsTwoThinBoxes_WithNothingInItsCorner()
        {
            var outline = new[] { new Vector2(0, 0), new Vector2(2, 0), new Vector2(2, 1), new Vector2(1, 1), new Vector2(1, 2), new Vector2(0, 2) };
            var result = Plate(outline).Build();
            Assert.That(result.ok, Is.True, result.error);
            Assert.That(result.shapes.Count, Is.EqualTo(2));
            float area = 0;
            foreach (var shape in result.shapes)
            {
                var sides = Sorted(shape.size);
                Assert.That(sides[0], Is.LessThan(.05f).And.GreaterThan(0));
                area += sides[1] * sides[2];
            }
            // The plate's own area, not its square's of 4.
            Assert.That(area, Is.EqualTo(3).Within(.05f));
            AssertClosedOutwards(result);
        }

        [Test]
        public void TurnedSheet_IsAThinBoxOfItsOwnSides()
        {
            var outline = new[] { new Vector2(0, 0), new Vector2(2, 0), new Vector2(2, 1), new Vector2(0, 1) };
            var inPlane = Quaternion.AngleAxis(30, Vector3.forward);
            foreach (var turn in new[] { inPlane, Quaternion.AngleAxis(40, Vector3.up) * Quaternion.AngleAxis(25, Vector3.right) * inPlane })
            {
                var result = Plate(outline, turn).Build();
                Assert.That(result.ok, Is.True, result.error);
                Assert.That(result.shapes.Count, Is.EqualTo(1));
                var sides = Sorted(result.shapes[0].size);
                Assert.That(sides[0], Is.LessThan(.05f).And.GreaterThan(0));
                Assert.That(sides[1], Is.EqualTo(1).Within(.01f), "A box along the sheet's diagonal is wider than the sheet.");
                Assert.That(sides[2], Is.EqualTo(2).Within(.01f));
                AssertClosedOutwards(result);
            }
        }

        [Test]
        public void BoltOnAPlate_GetsNoShapeOfItsOwn_AndThePlateStaysABox()
        {
            var result = new Model()
                .Box(new Vector3(0, 0, 0), new Vector3(2, .2f, 1))
                .Box(new Vector3(1, .2f, .5f), new Vector3(1.03f, .23f, .53f)).Build();
            Assert.That(result.shapes.Count, Is.EqualTo(1));
            Assert.That(result.shapes[0].kind, Is.EqualTo(CollisionShapes.Kind.Box));
            Assert.That((result.shapes[0].size - new Vector3(2, .2f, 1)).magnitude, Is.LessThan(1e-3f));
            Assert.That(result.leftOut + result.absorbed, Is.EqualTo(1));
        }

        [Test]
        public void OnlySmallParts_AreNotLeftOut()
        {
            // A model of nothing but small parts is made of them.
            var model = new Model();
            for (int i = 0; i < 4; i++) model.Box(new Vector3(i * 10, 0, 0), new Vector3(i * 10 + .1f, .1f, .1f));
            var result = model.Build();
            Assert.That(result.ok, Is.True, result.error);
            Assert.That(result.shapes.Count, Is.EqualTo(4));
        }

        [Test]
        public void MaxShapes_IsKept_AndTheResultSaysHowFarItJoined()
        {
            var model = new Model();
            for (int i = 0; i < 8; i++) model.Box(new Vector3(i * .3f, 0, 0), new Vector3(i * .3f + .2f, 1, 1));
            var settings = CollisionShapes.Settings.Default;
            Assert.That(model.Build(settings).shapes.Count, Is.EqualTo(8));
            settings.maxShapes = 3;
            var result = model.Build(settings);
            Assert.That(result.shapes.Count, Is.LessThanOrEqualTo(3));
            Assert.That(result.joinedAt, Is.GreaterThan(result.tolerance));
        }

        [Test]
        public void Cylinder_IsOneHullWithinItsCorners()
        {
            var outline = new Vector2[24];
            for (int i = 0; i < 24; i++) outline[i] = new Vector2(Mathf.Cos(2 * Mathf.PI * i / 24), Mathf.Sin(2 * Mathf.PI * i / 24)) * .5f;
            var settings = CollisionShapes.Settings.Default;
            var result = Prism(outline, 2).Build(settings);
            Assert.That(result.shapes.Count, Is.EqualTo(1));
            Assert.That(result.shapes[0].kind, Is.EqualTo(CollisionShapes.Kind.Hull));
            Assert.That(result.shapes[0].positions.Length, Is.LessThanOrEqualTo(settings.maxVertices));
            AssertClosedOutwards(result);
        }

        [TestCase(4)]
        [TestCase(5)]
        [TestCase(7)]
        public void FewCorners_AreNeverExceeded(int corners)
        {
            var outline = new Vector2[24];
            for (int i = 0; i < 24; i++) outline[i] = new Vector2(Mathf.Cos(2 * Mathf.PI * i / 24), Mathf.Sin(2 * Mathf.PI * i / 24)) * .5f;
            var settings = CollisionShapes.Settings.Default;
            settings.maxVertices = corners;
            var result = Prism(outline, 2).Build(settings);
            Assert.That(result.ok, Is.True, result.error);
            foreach (var shape in result.shapes)
                Assert.That(shape.positions.Length, Is.LessThanOrEqualTo(shape.kind == CollisionShapes.Kind.Box ? 8 : corners));
            Assert.That(result.shapes.Exists(shape => shape.kind == CollisionShapes.Kind.Hull), Is.True);
            AssertClosedOutwards(result);
        }

        [Test]
        public void SameModel_SameShapes()
        {
            var outline = new[] { new Vector2(0, 0), new Vector2(2, 0), new Vector2(2, 1), new Vector2(1, 1), new Vector2(1, 2), new Vector2(0, 2) };
            var first = Prism(outline, 1).Box(new Vector3(3, 0, 0), new Vector3(4, 2, 1)).Build();
            var second = Prism(outline, 1).Box(new Vector3(3, 0, 0), new Vector3(4, 2, 1)).Build();
            Assert.That(second.shapes.Count, Is.EqualTo(first.shapes.Count));
            for (int i = 0; i < first.shapes.Count; i++)
            {
                Assert.That(second.shapes[i].positions, Is.EqualTo(first.shapes[i].positions));
                Assert.That(second.shapes[i].indices, Is.EqualTo(first.shapes[i].indices));
            }
        }

        [Test]
        public void BadInput_IsAnError_NotAnException()
        {
            var settings = CollisionShapes.Settings.Default;
            Assert.That(CollisionShapes.Build(new Vector3[0], new int[0], settings).ok, Is.False);
            var line = new[] { Vector3.zero, Vector3.right, Vector3.right * 2 };
            Assert.That(CollisionShapes.Build(line, new[] { 0, 1, 2 }, settings).ok, Is.False);
            settings.tolerance = 0;
            Assert.That(new Model().Box(Vector3.zero, Vector3.one).Build(settings).ok, Is.False);
        }

        [Test]
        public void Air_IsNoneOnTheModel_AndTheGapOverAnOpening()
        {
            // An open channel: its hull's top stands 0.8 over the floor.
            var outline = new[] {
                new Vector2(0, 0), new Vector2(2, 0), new Vector2(2, 1), new Vector2(1.8f, 1),
                new Vector2(1.8f, .2f), new Vector2(.2f, .2f), new Vector2(.2f, 1), new Vector2(0, 1) };
            var model = Prism(outline, 1);
            var points = model.points.ToArray();
            var indices = model.indices.ToArray();
            var air = new CollisionAir(points, indices, CollisionPiece.ClosedTriangles(points.Length, indices));
            Assert.That(air.At(new Vector3(1, .1f, .5f), Vector3.up, .05f), Is.EqualTo(0), "inside the floor");
            Assert.That(air.At(new Vector3(1, 0, .5f), Vector3.down, .05f), Is.EqualTo(0).Within(1e-5f), "on the surface");
            Assert.That(air.At(new Vector3(1, 1, .5f), Vector3.up, .05f, true), Is.EqualTo(.8f).Within(1e-3f), "over the opening");
            Assert.That(air.At(new Vector3(1, 1, .5f), Vector3.up, .05f), Is.GreaterThan(.05f));
        }

        [Test]
        public void AirReachesTheFarEndOfALongThinFace_WhoseThirdCornerStandsNearOneEnd()
        {
            // A sheet from x = 0 to 5.1; the face over it reaches x = 10 with its third corner near x = 0.
            var sheet = new[] { new Vector3(0, 0, -1), new Vector3(5.1f, 0, -1), new Vector3(5.1f, 0, 1), new Vector3(0, 0, 1) };
            var air = new CollisionAir(sheet, new[] { 0, 2, 1, 0, 3, 2 });
            var face = new[] { new Vector3(0, 0, 0), new Vector3(0, .01f, 0), new Vector3(10, 0, 0) };
            foreach (var order in new[] { new[] { 0, 1, 2 }, new[] { 0, 2, 1 } })
            {
                Assert.That(air.Measure(face, order, .1f, 100, whole: true), Is.GreaterThan(4.5f), "the far end of the face is measured");
                // Over the area: ∫(x - 5.1)(10 - x) dx from 5.1 to 10 over ∫(10 - x) dx from 0 to 10 = 4.9³ / 6 / 50 ≈ 0.392.
                Assert.That(air.Mean(face, order, .1f), Is.EqualTo(.392f).Within(.03f), "the mean is over the face's area, the far end included");
            }
        }

        [Test]
        public void WorkOverTheCoresPreservesTheBodyException()
        {
            var cause = new InvalidOperationException("shape failed");
            var thrown = Assert.Throws<InvalidOperationException>(() =>
                CollisionShapes.Each(8, CancellationToken.None, i => { if (i == 3) throw cause; }));
            Assert.AreSame(cause, thrown);
        }

        [Test]
        public void WorkOverTheCoresStillPrioritizesRequestedCancellation()
        {
            using var cancel = new CancellationTokenSource();
            Assert.Throws<OperationCanceledException>(() => CollisionShapes.Each(8, cancel.Token, i =>
            {
                cancel.Cancel();
                throw new InvalidOperationException("cancelled shape");
            }));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void LongWorkOverTheCores_DoesEveryItemOnce(bool inTurn)
        {
            var done = new int[50];
            CollisionShapes.EachLong(Enumerable.Range(0, done.Length), CancellationToken.None, i => Interlocked.Increment(ref done[i]), inTurn);
            Assert.That(done, Is.All.EqualTo(1));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void LongWorkOverTheCores_EndsWithWhatItsBodyThrew(bool inTurn)
        {
            // The words of a missing library reach the user from here: not the loop's own exception around them.
            var thrown = Assert.Throws<InvalidOperationException>(() => CollisionShapes.EachLong(Enumerable.Range(0, 8), CancellationToken.None,
                i => { if (i == 3) throw new InvalidOperationException("no library"); }, inTurn));
            Assert.AreEqual("no library", thrown.Message);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void LongWorkOverTheCores_LastItemCanCancel(bool inTurn)
        {
            using var cancel = new CancellationTokenSource();
            Assert.Throws<OperationCanceledException>(() => CollisionShapes.EachLong(new[] { 0 }, cancel.Token,
                _ => cancel.Cancel(), inTurn));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void LongWorkOverTheCores_CancelledByABody_EndsAsACancel(bool inTurn)
        {
            using var cancel = new CancellationTokenSource();
            int started = 0;
            Assert.That(() => CollisionShapes.EachLong(Enumerable.Range(0, 1000), cancel.Token, i =>
            {
                Interlocked.Increment(ref started);
                cancel.Cancel();
            }, inTurn), Throws.InstanceOf<OperationCanceledException>());
            Assert.That(started, Is.LessThan(1000), "no item is started after the cancel");
            if (inTurn) Assert.AreEqual(1, started, "the loop itself observes cancellation before starting the next item");
        }
    }
}
