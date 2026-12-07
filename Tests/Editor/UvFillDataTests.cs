// UvFillDataTests.cs — the UV2 Transfer tab's Status and Validation fills: a triangle takes
// its shell's transfer status, and a mesh's own UV2 is checked for overlaps when it has no
// transfer report.
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public class UvFillDataTests
    {
        [Test]
        public void StatusFollowsEachFacesShell()
        {
            var tr = new GroupedShellTransfer.TransferResult
            {
                faceToTargetShell = new[] { 0, 1, 2, -1, 3 },
                targetShellStatus = new[]
                {
                    GroupedShellTransfer.ShellStatus.Accepted, GroupedShellTransfer.ShellStatus.Degraded,
                    GroupedShellTransfer.ShellStatus.Poor, GroupedShellTransfer.ShellStatus.Rejected,
                },
            };
            var status = UvFillData.StatusFromShells(tr, 6);
            Assert.AreEqual(new[]
            {
                TriangleStatus.Accepted, TriangleStatus.Ambiguous, TriangleStatus.UnavoidableMismatch,
                TriangleStatus.None, TriangleStatus.Rejected, TriangleStatus.None,
            }, status);
        }

        [Test]
        public void NoStatusWithoutATransfer()
        {
            Assert.IsNull(UvFillData.StatusFromShells(null, 4));
            Assert.IsNull(UvFillData.StatusFromShells(new GroupedShellTransfer.TransferResult(), 4));
        }

        [Test]
        public void SummaryNamesTheProblems()
        {
            var clean = new TransferValidator.ValidationReport { totalTriangles = 12 };
            Assert.AreEqual("UV2 clean (12 tri)", UvFillData.Summary(new[] { clean }));
            var bad = new TransferValidator.ValidationReport { totalTriangles = 4, overlapTriangleCount = 2, oobCount = 1 };
            Assert.AreEqual("Overlap 2, Outside 0-1 1 tri", UvFillData.Summary(new[] { clean, bad, null }));
            Assert.AreEqual("", UvFillData.Summary(new TransferValidator.ValidationReport[0]));
        }

        [Test]
        public void AMeshsOwnUv2OverlapsAreFound()
        {
            // Two separate quads laid on the same place in UV2: every triangle overlaps.
            var mesh = new Mesh();
            try
            {
                mesh.vertices = new[]
                {
                    new Vector3(0, 0, 0), new Vector3(1, 0, 0), new Vector3(1, 1, 0), new Vector3(0, 1, 0),
                    new Vector3(2, 0, 0), new Vector3(3, 0, 0), new Vector3(3, 1, 0), new Vector3(2, 1, 0),
                };
                mesh.triangles = new[] { 0, 1, 2, 0, 2, 3, 4, 5, 6, 4, 6, 7 };
                var uv = new[]
                {
                    new Vector2(.1f, .1f), new Vector2(.5f, .1f), new Vector2(.5f, .5f), new Vector2(.1f, .5f),
                    new Vector2(.2f, .2f), new Vector2(.6f, .2f), new Vector2(.6f, .6f), new Vector2(.2f, .6f),
                };
                mesh.SetUVs(0, new List<Vector2>(uv));
                mesh.SetUVs(1, new List<Vector2>(uv));
                var entry = new MeshEntry();
                var report = new UvFillData.Cache().Validation(entry, mesh, uv, mesh.triangles);
                Assert.IsNotNull(report);
                Assert.AreEqual(4, report.overlapTriangleCount);
                Assert.AreEqual(0, report.cleanCount, "an overlapping triangle is not clean");
                foreach (var issue in report.perTriangle)
                    Assert.IsTrue((issue & TransferValidator.TriIssue.Overlap) != 0);
            }
            finally { Object.DestroyImmediate(mesh); }
        }
    }
}
