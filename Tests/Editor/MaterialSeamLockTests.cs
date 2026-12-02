using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public class MaterialSeamLockTests
    {
        // Two quads side by side, the seam on x = 1. The seam's two vertices are doubled:
        // one copy for each material slot, as an import leaves them.
        static readonly Vector3[] Positions =
        {
            new Vector3(0, 0, 0), new Vector3(1, 0, 0), new Vector3(1, 1, 0), new Vector3(0, 1, 0),
            new Vector3(1, 0, 0), new Vector3(2, 0, 0), new Vector3(2, 1, 0), new Vector3(1, 1, 0),
        };
        static readonly int[] Left = { 0, 1, 2, 0, 2, 3 };
        static readonly int[] Right = { 4, 5, 6, 4, 6, 7 };

        [Test]
        public void VerticesOnASeamBetweenTwoSlotsAreLockedOnBothSides()
        {
            var locks = MeshSimplifier.MaterialSeamLocks(Positions, new List<int[]> { Left, Right });
            CollectionAssert.AreEqual(new byte[] { 0, 1, 1, 0, 1, 0, 0, 1 }, locks,
                "Both copies of a seam position are locked; the slots' own vertices stay free.");
        }

        [Test]
        public void AMeshWhoseSlotsDoNotMeetHasNoLocks()
        {
            var apart = (Vector3[])Positions.Clone();
            for (int i = 4; i < apart.Length; i++) apart[i] += new Vector3(5, 0, 0);
            Assert.IsNull(MeshSimplifier.MaterialSeamLocks(apart, new List<int[]> { Left, Right }));
            Assert.IsNull(MeshSimplifier.MaterialSeamLocks(Positions, new List<int[]> { Left }), "One slot has no seam.");
            Assert.IsNull(MeshSimplifier.MaterialSeamLocks(Positions, new List<int[]> { Left, new int[0] }), "An empty slot meets nothing.");
        }

        [Test]
        public void ASharedIndexIsASeamToo()
        {
            // The same vertices used by both slots, with no doubled copies.
            var locks = MeshSimplifier.MaterialSeamLocks(Positions, new List<int[]> { Left, new[] { 1, 5, 6, 1, 6, 2 } });
            Assert.AreEqual(1, locks[1]);
            Assert.AreEqual(1, locks[2]);
            Assert.AreEqual(1, locks[4], "A copy at a seam position is locked even when no triangle of this run uses it.");
            Assert.AreEqual(0, locks[5]);
        }
    }
}
