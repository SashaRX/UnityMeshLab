using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    // MeshGeometry.WeldPositions on a large mesh goes through meshoptimizer's position remap (xatlas-unity plugin): the same
    // slots as the managed weld by bits, and a mesh holding -0 or NaN (where the two tests differ) keeps the managed weld.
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

        [Test]
        public void NegativeZeroAndNaNKeepTheWeldByBits()
        {
            var points = Points(20000, 0f);
            points[5] = new Vector3(points[5].x, points[5].y, -0f);
            AssertSameAsManaged(points);
            points[7] = new Vector3(float.NaN, 0, 0);
            points[8] = points[7];
            AssertSameAsManaged(points);
        }
    }
}
