using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public class CollisionHullShapeTests
    {
        static List<Vector3> Corners(Vector3 center, Vector3 size)
        {
            var points = new List<Vector3>();
            for (int i = 0; i < 8; i++)
                points.Add(center + new Vector3(((i & 1) == 0 ? -.5f : .5f) * size.x, ((i & 2) == 0 ? -.5f : .5f) * size.y, ((i & 4) == 0 ? -.5f : .5f) * size.z));
            return points;
        }

        static List<Vector3> TurnedAboutY(IEnumerable<Vector3> points, float degrees)
        {
            float c = Mathf.Cos(degrees * Mathf.Deg2Rad), s = Mathf.Sin(degrees * Mathf.Deg2Rad);
            return points.Select(p => new Vector3(p.x * c + p.z * s, p.y, p.z * c - p.x * s)).ToList();
        }

        static void AssertNear(Vector3 expected, Vector3 actual, float delta)
        {
            Assert.AreEqual(expected.x, actual.x, delta);
            Assert.AreEqual(expected.y, actual.y, delta);
            Assert.AreEqual(expected.z, actual.z, delta);
        }

        [Test]
        public void ABoxAlongTheAxesIsReadWithItsCentreAndSize()
        {
            var center = new Vector3(1.5f, -.25f, 3);
            var size = new Vector3(4, .2f, 1.1f);
            Assert.IsTrue(CollisionHullShape.TryAxisBox(Corners(center, size), out var foundCenter, out var foundSize));
            AssertNear(center, foundCenter, 1e-5f);
            AssertNear(size, foundSize, 1e-5f);
        }

        [Test]
        public void ACubeIsABox()
        {
            Assert.IsTrue(CollisionHullShape.TryAxisBox(Corners(Vector3.zero, Vector3.one * 2), out _, out var size));
            AssertNear(Vector3.one * 2, size, 1e-6f);
        }

        [Test]
        public void AnImportedBoxWithACornerPerFaceIsStillABox()
        {
            // An imported mesh splits each corner for the three faces that meet there.
            var corners = Corners(new Vector3(0, 1, 0), new Vector3(2, 2, .3f));
            var split = corners.Concat(corners).Concat(corners).ToList();
            Assert.IsTrue(CollisionHullShape.TryAxisBox(split, out var center, out var size));
            AssertNear(new Vector3(0, 1, 0), center, 1e-6f);
            AssertNear(new Vector3(2, 2, .3f), size, 1e-6f);
        }

        [Test]
        public void ABoxTurnedAgainstTheAxesIsNone()
        {
            var turned = TurnedAboutY(Corners(Vector3.zero, new Vector3(4, 1, .5f)), 20);
            Assert.IsFalse(CollisionHullShape.TryAxisBox(turned, out _, out _));
            Assert.IsTrue(CollisionHullShape.HasVolume(turned), "it is still a hull");
        }

        [Test]
        public void ABoxTurnedByLessThanThePointsTellApartIsABox()
        {
            // 0.001° over 4 m moves a corner 0.035 mm: within a ten-thousandth of the diagonal.
            var turned = TurnedAboutY(Corners(Vector3.zero, new Vector3(4, 1, .5f)), .001f);
            Assert.IsTrue(CollisionHullShape.TryAxisBox(turned, out _, out _));
        }

        [Test]
        public void AShapeThatIsNotABoxIsNone()
        {
            var wedge = Corners(Vector3.zero, Vector3.one);
            wedge[7] = new Vector3(.5f, .2f, .5f);
            Assert.IsFalse(CollisionHullShape.TryAxisBox(wedge, out _, out _), "a corner pulled in");
            var missing = Corners(Vector3.zero, Vector3.one).Take(7).Concat(new[] { new Vector3(-.5f, -.5f, -.5f) }).ToList();
            Assert.IsFalse(CollisionHullShape.TryAxisBox(missing, out _, out _), "a corner without a point");
            var extra = Corners(Vector3.zero, Vector3.one);
            extra.Add(new Vector3(0, .5f, 0));
            Assert.IsFalse(CollisionHullShape.TryAxisBox(extra, out _, out _), "a point in the middle of a face");
            Assert.IsFalse(CollisionHullShape.TryAxisBox(null, out _, out _));
            Assert.IsFalse(CollisionHullShape.TryAxisBox(new List<Vector3>(), out _, out _));
        }

        [Test]
        public void ASheetIsNoBoxAndHasNoVolume()
        {
            var sheet = Corners(Vector3.zero, new Vector3(2, 0, 2));
            Assert.IsFalse(CollisionHullShape.TryAxisBox(sheet, out _, out _));
            Assert.IsFalse(CollisionHullShape.HasVolume(sheet));
            var tilted = TurnedAboutY(sheet.Select(p => new Vector3(p.x, p.x * .5f, p.z)), 33);
            Assert.IsFalse(CollisionHullShape.HasVolume(tilted), "whatever way it faces");
        }

        [Test]
        public void VolumeNeedsFourPointsOffOnePlane()
        {
            var tetrahedron = new List<Vector3> { Vector3.zero, Vector3.right, Vector3.up, Vector3.forward };
            Assert.IsTrue(CollisionHullShape.HasVolume(tetrahedron));
            Assert.IsFalse(CollisionHullShape.HasVolume(tetrahedron.Take(3).ToList()), "a triangle");
            Assert.IsFalse(CollisionHullShape.HasVolume(new List<Vector3> { Vector3.zero, Vector3.right, Vector3.right * 2, Vector3.right * 3 }), "a line");
            Assert.IsFalse(CollisionHullShape.HasVolume(Enumerable.Repeat(Vector3.one, 6).ToList()), "one point");
            Assert.IsFalse(CollisionHullShape.HasVolume(null));
        }

        // A round shape's mesh as the generator gives it: around a cloud of points on the shape.
        static CollisionConvex.Result Round(CollisionConvex.Want want, Vector3 center, Vector3 half)
        {
            var points = new List<Vector3>();
            var indices = new List<int>();
            CollisionTestShapes.AddBox(points, indices, center - half, center + half);
            var result = CollisionConvex.Build(points.ToArray(), indices.ToArray(),
                new CollisionConvex.Settings { want = want, tolerance = .02f, maxVertices = 16 });
            Assert.IsTrue(result.ok, result.error);
            return result;
        }

        [Test]
        public void ASpheresMeshIsReadAsTheSphereInsideIt()
        {
            var center = new Vector3(1.5f, -.25f, 3);
            var made = Round(CollisionConvex.Want.Sphere, center, new Vector3(1, .5f, .25f));
            Assert.AreEqual(CollisionConvex.Kind.Sphere, made.kind);
            Assert.IsTrue(CollisionHullShape.TrySphere(made.positions, made.indices, out var found, out float radius));
            AssertNear(made.center, found, 1e-5f);
            Assert.AreEqual(made.radius, radius, made.radius * 1e-4f);
            // An imported mesh splits its corners; the faces still name the same places.
            var split = made.positions.Concat(made.positions).ToList();
            var faces = made.indices.Select((index, i) => i % 2 == 0 ? index : index + made.positions.Length).ToList();
            Assert.IsTrue(CollisionHullShape.TrySphere(split, faces, out _, out float again));
            Assert.AreEqual(radius, again, 1e-5f);
            Assert.IsFalse(CollisionHullShape.TryAxisCapsule(made.positions, made.indices, out _, out _, out _, out _), "a sphere has no length");
            Assert.IsFalse(CollisionHullShape.TryAxisBox(made.positions, out _, out _));
        }

        [TestCase(0)]
        [TestCase(1)]
        [TestCase(2)]
        public void ACapsulesMeshAlongAnAxisIsReadAsTheCapsuleInsideIt(int axis)
        {
            var half = new Vector3(.2f, .2f, .2f);
            half[axis] = 1.5f;
            var center = new Vector3(-2, 1, .5f);
            var made = Round(CollisionConvex.Want.Capsule, center, half);
            Assert.AreEqual(CollisionConvex.Kind.Capsule, made.kind);
            Assert.IsTrue(CollisionHullShape.TryAxisCapsule(made.positions, made.indices, out var found, out float radius, out float height, out int direction));
            Assert.AreEqual(axis, direction);
            AssertNear(made.center, found, 1e-5f);
            Assert.AreEqual(made.radius, radius, made.radius * 1e-4f);
            Assert.AreEqual(made.height, height, made.height * 1e-4f);
            Assert.IsFalse(CollisionHullShape.TrySphere(made.positions, made.indices, out _, out _));
        }

        [Test]
        public void ACapsuleTurnedAgainstTheAxesIsNone()
        {
            var made = Round(CollisionConvex.Want.Capsule, Vector3.zero, new Vector3(1.5f, .2f, .2f));
            var turned = TurnedAboutY(made.positions, 20);
            Assert.IsFalse(CollisionHullShape.TryAxisCapsule(turned, made.indices, out _, out _, out _, out _));
            Assert.IsTrue(CollisionHullShape.HasVolume(turned), "it is still a hull");
        }

        [Test]
        public void CornersFewAndFarApartAreNoRoundShape()
        {
            var points = new List<Vector3>();
            var indices = new List<int>();
            CollisionTestShapes.AddBox(points, indices, -Vector3.one, Vector3.one);
            Assert.IsFalse(CollisionHullShape.TrySphere(points, indices, out _, out _), "a cube's corners lie on a sphere, its faces far inside it");
            points.Clear();
            indices.Clear();
            CollisionTestShapes.AddBox(points, indices, new Vector3(-2, -.3f, -.3f), new Vector3(2, .3f, .3f));
            Assert.IsFalse(CollisionHullShape.TryAxisCapsule(points, indices, out _, out _, out _, out _), "a bar");
            Assert.IsFalse(CollisionHullShape.TrySphere(null, null, out _, out _));
            Assert.IsFalse(CollisionHullShape.TryAxisCapsule(points, new List<int> { 0, 1, 99 }, out _, out _, out _, out _), "a face that names no point");
        }

        [Test]
        public void ACylinderWithFlatEndsIsNoCapsule()
        {
            // A capsule's mesh with its caps pressed flat onto its ends.
            var made = Round(CollisionConvex.Want.Capsule, Vector3.zero, new Vector3(1.5f, .2f, .2f));
            float end = made.height * .5f - made.radius;
            var flat = made.positions.Select(p => new Vector3(Mathf.Clamp(p.x, -end, end), p.y, p.z)).ToList();
            Assert.IsFalse(CollisionHullShape.TryAxisCapsule(flat, made.indices, out _, out _, out _, out _));
        }

        [Test]
        public void AThinPanelIsABoxWithVolume()
        {
            var panel = Corners(Vector3.zero, new Vector3(2, 2, .01f));
            Assert.IsTrue(CollisionHullShape.HasVolume(panel));
            Assert.IsTrue(CollisionHullShape.TryAxisBox(panel, out _, out var size));
            Assert.AreEqual(.01f, size.z, 1e-6f);
        }
    }
}
