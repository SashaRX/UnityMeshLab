using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    /// <summary>
    /// The coverage the transfer logs at Verbose: how much of a target shell lies on the source shell it was matched to.
    /// </summary>
    public class CoverageSplitSolverTests
    {
        static readonly Vector3[] Square = { Vector3.zero, Vector3.right, Vector3.right + Vector3.forward, Vector3.forward };
        static readonly int[] Triangles = { 0, 2, 1, 0, 3, 2 };

        // A target square facing up over a source square, matched one to one; the normals as Mesh.normals gives them.
        static float Coverage(Vector3[] sourceNormals)
        {
            var uv = new[] { Vector2.zero, Vector2.right, Vector2.one, Vector2.up };
            var shells = UvShellExtractor.Extract(uv, Triangles);
            var up = new[] { Vector3.up, Vector3.up, Vector3.up, Vector3.up };
            var coverage = CoverageSplitSolver.ComputeShellCoverage3D(shells, Square, up, Triangles,
                shells, Square, sourceNormals, Triangles, new[] { 0 }, 0.1f, 0.5f);
            Assert.AreEqual(1, coverage.Length);
            return coverage[0];
        }

        [Test]
        public void ASourceWithoutNormalsIsCoveredByDistanceAlone()
        {
            Assert.AreEqual(1f, Coverage(new Vector3[0]));
            Assert.AreEqual(1f, Coverage(null));
        }

        [Test]
        public void ASourceFacingAwayCoversNothing()
            => Assert.AreEqual(0f, Coverage(new[] { Vector3.down, Vector3.down, Vector3.down, Vector3.down }));
    }
}
