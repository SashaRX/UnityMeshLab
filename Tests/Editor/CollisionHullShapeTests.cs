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
