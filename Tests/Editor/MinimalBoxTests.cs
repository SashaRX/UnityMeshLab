// MinimalBoxTests.cs — the box of least volume around a part, found along its faces.
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public class MinimalBoxTests
    {
        // A closed box of the given size, turned by the given rotation, as triangles.
        static (Vector3[] positions, int[] indices) Box(Vector3 size, Quaternion turn, Vector3 offset)
        {
            var corners = new Vector3[8];
            for (int i = 0; i < 8; i++)
                corners[i] = turn * Vector3.Scale(new Vector3((i & 1) - .5f, ((i >> 1) & 1) - .5f, ((i >> 2) & 1) - .5f), size) + offset;
            int[] quads = { 0, 2, 3, 1, 4, 5, 7, 6, 0, 1, 5, 4, 2, 6, 7, 3, 0, 4, 6, 2, 1, 3, 7, 5 };
            var indices = new int[36];
            for (int q = 0; q < 6; q++)
            {
                int a = quads[q * 4], b = quads[q * 4 + 1], c = quads[q * 4 + 2], d = quads[q * 4 + 3];
                new[] { a, b, c, a, c, d }.CopyTo(indices, q * 6);
            }
            return (corners, indices);
        }

        [Test]
        public void ABoxAlongItsNodeKeepsTheNodesAxes()
        {
            var (positions, indices) = Box(new Vector3(2, 1, 3), Quaternion.identity, Vector3.one);
            var box = MinimalBox.Of(positions, indices);
            Assert.IsFalse(MinimalBox.IsTurned(box));
            Assert.That(Vector3.Distance(box.Size, new Vector3(2, 1, 3)), Is.LessThan(1e-4f));
        }

        [Test]
        public void ATurnedBoxIsFoundSquareWithItsSides()
        {
            var turn = Quaternion.Euler(10, 30, -20);
            var (positions, indices) = Box(new Vector3(2, 1, 3), turn, new Vector3(5, 0, -2));
            var box = MinimalBox.Of(positions, indices);
            Assert.IsTrue(MinimalBox.IsTurned(box));
            var sizes = new[] { box.Size.x, box.Size.y, box.Size.z }.OrderBy(v => v).ToArray();
            Assert.That(sizes[0], Is.EqualTo(1f).Within(1e-3f));
            Assert.That(sizes[1], Is.EqualTo(2f).Within(1e-3f));
            Assert.That(sizes[2], Is.EqualTo(3f).Within(1e-3f));
            Assert.That(Quaternion.Angle(MinimalBox.Rotation(box), turn), Is.LessThan(.1f), "its axes are the box's own, each in the place of the node axis it is nearest");
            var centre = box.Point((box.min + box.max) * .5f);
            Assert.That(Vector3.Distance(centre, new Vector3(5, 0, -2)), Is.LessThan(1e-3f));
        }

        [Test]
        public void ATiltedTriangleGetsAFlatBox()
        {
            var positions = new[] { Vector3.zero, new Vector3(1, 0, 1), new Vector3(0, 1, 1) };
            var box = MinimalBox.Of(positions, new[] { 0, 1, 2 });
            var sizes = new[] { box.Size.x, box.Size.y, box.Size.z }.OrderBy(v => v).ToArray();
            Assert.That(sizes[0], Is.LessThan(1e-4f), "the box lies in the triangle's plane");
        }

        [Test]
        public void ACancelledSearchStops()
        {
            var (positions, indices) = Box(new Vector3(2, 1, 3), Quaternion.Euler(0, 30, 0), Vector3.zero);
            using var cancel = new System.Threading.CancellationTokenSource();
            cancel.Cancel();
            Assert.Throws<System.OperationCanceledException>(() => MinimalBox.Of(positions, indices, cancel.Token));
        }
    }
}
