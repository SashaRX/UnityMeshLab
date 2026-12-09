using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    // The axes a collision shape is built along: the node's when the large flat faces lie
    // along them, else the normals of those faces; a statistic of the points never turns them.
    public class CollisionFrameTests
    {
        static void AddBox(List<Vector3> points, List<int> indices, Vector3 min, Vector3 max)
        {
            int first = points.Count;
            for (int i = 0; i < 8; i++)
                points.Add(new Vector3((i & 1) == 0 ? min.x : max.x, (i & 2) == 0 ? min.y : max.y, (i & 4) == 0 ? min.z : max.z));
            foreach (int i in new[] { 0, 2, 3, 0, 3, 1, 4, 5, 7, 4, 7, 6, 0, 1, 5, 0, 5, 4, 2, 6, 7, 2, 7, 3, 0, 4, 6, 0, 6, 2, 1, 3, 7, 1, 7, 5 })
                indices.Add(first + i);
        }

        // A 2 × 1 × 1 m block with a 30 cm knob on one end of its top.
        static (Vector3[] positions, int[] indices) KnobbedBlock()
        {
            var points = new List<Vector3>();
            var indices = new List<int>();
            AddBox(points, indices, Vector3.zero, new Vector3(2, 1, 1));
            AddBox(points, indices, new Vector3(1.6f, 1, .1f), new Vector3(1.9f, 1.3f, .4f));
            return (points.ToArray(), indices.ToArray());
        }

        static Vector3[] Turned(Vector3[] positions, Quaternion rotation) => positions.Select(p => rotation * p).ToArray();

        static void AssertSameAxis(Vector3 expected, Vector3 actual, string what)
            => Assert.Less(Vector3.Cross(expected, actual).magnitude, 1e-3f, $"{what}: {actual} is not along {expected}");

        [Test]
        public void ABlockAlongItsAxesKeepsThemWhateverDetailItCarries()
        {
            var (positions, indices) = KnobbedBlock();
            var axes = CollisionFrame.Axes(positions, indices);
            Assert.IsTrue(CollisionFrame.IsNodeFrame(axes));
        }

        [Test]
        public void ATurnedBlockIsFramedByItsSides()
        {
            var turn = Quaternion.Euler(0, 30, 0);
            var (positions, indices) = KnobbedBlock();
            var axes = CollisionFrame.Axes(Turned(positions, turn), indices);

            AssertSameAxis(turn * Vector3.right, axes[0], "x");
            AssertSameAxis(Vector3.up, axes[1], "y");
            AssertSameAxis(turn * Vector3.forward, axes[2], "z");
            Assert.Greater(Vector3.Dot(Vector3.Cross(axes[0], axes[1]), axes[2]), .999f, "right-handed");
            var size = CollisionFrame.Bounds(Turned(positions, turn), axes).Size;
            Assert.AreEqual(2f, size.x, 1e-4f);
            Assert.AreEqual(1.3f, size.y, 1e-4f);
            Assert.AreEqual(1f, size.z, 1e-4f);
        }

        [Test]
        public void ABlockTiltedOnTwoAxesIsFramedByItsSides()
        {
            var turn = Quaternion.Euler(20, 35, 10);
            var (positions, indices) = KnobbedBlock();
            var axes = CollisionFrame.Axes(Turned(positions, turn), indices);
            var expected = new[] { turn * Vector3.right, turn * Vector3.up, turn * Vector3.forward };
            foreach (var axis in axes)
                Assert.IsTrue(expected.Any(e => Vector3.Cross(e, axis).magnitude < 1e-3f), $"{axis} is a side's normal");
            Assert.Greater(Vector3.Dot(Vector3.Cross(axes[0], axes[1]), axes[2]), .999f, "right-handed");
        }

        [Test]
        public void AMillimetreBlockIsFramedAsAMetreOne()
        {
            // Vector3.normalized zeroes a vector shorter than 1e-5: a small part's face normals must not.
            var turn = Quaternion.Euler(0, 30, 0);
            var (positions, indices) = KnobbedBlock();
            var small = Turned(positions.Select(p => p * .001f).ToArray(), turn);
            var axes = CollisionFrame.Axes(small, indices);

            AssertSameAxis(turn * Vector3.right, axes[0], "x");
            AssertSameAxis(Vector3.up, axes[1], "y");
            AssertSameAxis(turn * Vector3.forward, axes[2], "z");
            Assert.AreEqual(.002f, CollisionFrame.Bounds(small, axes).Size.x, 1e-6f);
        }

        [Test]
        public void ABlockOffItsAxesByLessThanTheSnapKeepsThem()
        {
            var (positions, indices) = KnobbedBlock();
            var axes = CollisionFrame.Axes(Turned(positions, Quaternion.Euler(0, .5f, 0)), indices);
            Assert.IsTrue(CollisionFrame.IsNodeFrame(axes));
        }

        [Test]
        public void ABallKeepsTheNodeAxes()
        {
            var points = new List<Vector3>();
            var indices = new List<int>();
            const int rings = 16, segments = 24;
            for (int r = 0; r <= rings; r++)
                for (int s = 0; s <= segments; s++)
                {
                    float theta = Mathf.PI * r / rings, phi = 2 * Mathf.PI * s / segments + .3f;
                    points.Add(new Vector3(Mathf.Sin(theta) * Mathf.Cos(phi), Mathf.Cos(theta), Mathf.Sin(theta) * Mathf.Sin(phi)));
                }
            for (int r = 0; r < rings; r++)
                for (int s = 0; s < segments; s++)
                {
                    int a = r * (segments + 1) + s, b = a + segments + 1;
                    indices.AddRange(new[] { a, b, a + 1, a + 1, b, b + 1 });
                }
            Assert.IsTrue(CollisionFrame.IsNodeFrame(CollisionFrame.Axes(points.ToArray(), indices.ToArray())));
        }

        [Test]
        public void NothingFlatKeepsTheNodeAxes()
        {
            Assert.IsTrue(CollisionFrame.IsNodeFrame(CollisionFrame.Axes(new[] { Vector3.one, Vector3.one, Vector3.one }, new[] { 0, 1, 2 })));
            Assert.AreEqual(Vector3.zero, CollisionFrame.Bounds(new List<Vector3>(), CollisionFrame.Axes(new Vector3[0], new int[0])).Size);
        }
    }
}
