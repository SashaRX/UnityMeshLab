using NUnit.Framework;
using UnityEngine;

namespace SashaRX.MeshLab.Tests
{
    // MeshGeometry.WeldPositions on a large mesh goes through meshoptimizer's position remap (xatlas-unity plugin): the same
    // slots as the managed weld, -0 and +0 one coordinate in both, and a mesh holding NaN (where they differ) keeps the
    // managed weld.
    public sealed class WeldPositionsNativeTests
    {
        static Vector3[] Points(int n, float shared)
        {
            var points = new Vector3[n];
            var rnd = new System.Random(9);
            for (int i = 0; i < n; i++)
                points[i] = i % 3 == 0 && i > 0 ? points[rnd.Next(i)] : new Vector3(i % 97 * .1f, i / 97 % 13 * .1f, shared);
            return points;
        }

        static void AssertSameAsManaged(Vector3[] points)
        {
            var managed = MeshGeometry.WeldPositionsManaged(points, out int managedCount);
            var welded = MeshGeometry.WeldPositions(points, out int count);
            Assert.AreEqual(managedCount, count);
            CollectionAssert.AreEqual(managed, welded);
        }

        [Test]
        public void ALargeMeshWeldsToTheManagedSlots()
        {
            AssertSameAsManaged(Points(20000, 1f));
            // The plugin ships for Windows and Linux; there the answer must have come from it, not the fallback.
            if (!System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.OSX))
                Assert.IsTrue(MeshGeometry.NativeWeldRan, "the plugin's meshoptPositionRemap was not reached");
        }

        [TestCase(8)]
        [TestCase(20000)]
        public void TheTwoZerosAreOneCoordinate(int count)
        {
            var points = Points(count, 0f);
            int seam = count - 1;
            points[seam] = new Vector3(points[5].x, points[5].y, -0f);
            var slots = MeshGeometry.WeldPositions(points, out _);
            Assert.AreEqual(slots[5], slots[seam], "a mirrored half holds -0 on its seam, the other half +0");
            AssertSameAsManaged(points);
        }

        [Test]
        public void EqualNaNsKeepTheManagedWeld()
        {
            var points = Points(20000, 0f);
            points[7] = new Vector3(float.NaN, 0, 0);
            points[8] = points[7];
            var slots = MeshGeometry.WeldPositions(points, out _);
            Assert.AreEqual(slots[7], slots[8]);
            AssertSameAsManaged(points);
        }
    }
}
