// UvFillDataTests.cs — the UV2 Transfer tab's Status and Validation fills: a triangle takes
// its shell's transfer status, and a mesh's own UV2 is checked for overlaps when it has no
// transfer report.
using System.Collections;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace SashaRX.MeshLab.Tests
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
        public void AMeshsOwnUv2OverlapsAreFound()
        {
            var mesh = TwoQuadsOnOnePlace(out var uv);
            try
            {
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

        // Two separate quads laid on the same place in UV2: every triangle overlaps.
        static Mesh TwoQuadsOnOnePlace(out Vector2[] uv)
        {
            uv = new[]
            {
                new Vector2(.1f, .1f), new Vector2(.5f, .1f), new Vector2(.5f, .5f), new Vector2(.1f, .5f),
                new Vector2(.2f, .2f), new Vector2(.6f, .2f), new Vector2(.6f, .6f), new Vector2(.2f, .6f),
            };
            return new Mesh
            {
                vertices = new[]
                {
                    new Vector3(0, 0, 0), new Vector3(1, 0, 0), new Vector3(1, 1, 0), new Vector3(0, 1, 0),
                    new Vector3(2, 0, 0), new Vector3(3, 0, 0), new Vector3(3, 1, 0), new Vector3(2, 1, 0),
                },
                triangles = new[] { 0, 1, 2, 0, 2, 3, 4, 5, 6, 4, 6, 7 },
                uv = uv,
                uv2 = uv,
            };
        }

        /// <summary>
        /// In the window a mesh is checked on a worker and the window told when that is in. The check is kept while the UV2
        /// holds the same values, whatever arrays the canvas reads them into, and made anew when they or the mesh changed.
        /// </summary>
        [UnityTest]
        public IEnumerator TheWindowsCheckRunsOnAWorkerAndIsKeptUntilTheUvChanges()
        {
            var mesh = TwoQuadsOnOnePlace(out var uv);
            try
            {
                var tri = mesh.triangles;
                var entry = new MeshEntry();
                int told = 0;
                var cache = new UvFillData.Cache(() => told++);

                Assert.IsNull(cache.Validation(entry, mesh, uv, tri));
                Assert.IsTrue(cache.IsChecking(entry));
                while (cache.IsChecking(entry)) yield return null;
                Assert.AreEqual(1, told);
                var report = cache.Validation(entry, mesh, uv, tri);
                Assert.AreEqual(4, report.overlapTriangleCount);
                Assert.AreSame(report, cache.Validation(entry, mesh, mesh.uv2, mesh.triangles), "read again, not changed");

                uv = mesh.uv2;
                for (int i = 4; i < 8; i++) uv[i] += Vector2.one * .35f;
                Assert.IsNull(cache.Validation(entry, mesh, uv, tri), "the report is of another UV2");
                while (cache.IsChecking(entry)) yield return null;
                Assert.AreEqual(0, cache.Validation(entry, mesh, uv, tri).overlapTriangleCount);

                cache.Drop(new[] { mesh });
                Assert.IsNull(cache.Validation(entry, mesh, uv, tri), "the mesh was rewritten in place");
                Assert.IsTrue(cache.IsChecking(entry));
                cache.Clear();
                Assert.IsFalse(cache.IsChecking(entry));
            }
            finally { Object.DestroyImmediate(mesh); }
        }

        /// <summary>The model's 3D layer keeps the picture it drew while the check ran, until the canvas says a fill has more
        /// to paint.</summary>
        [UnityTest]
        public IEnumerator AModelDrawnBeforeItsCheckIsInIsDrawnAgain()
        {
            var mesh = TwoQuadsOnOnePlace(out _);
            var canvas = new UvCanvasView();
            var workflow = new UvTransferWorkflow();
            try
            {
                var ctx = new UvToolContext { PreviewUvChannel = 1 };
                var entry = new MeshEntry { originalMesh = mesh };
                workflow.OnActivate(ctx, canvas);
                int drawn = canvas.DrawBufferRevision, repaints = 0;
                canvas.RequestRepaint = () => repaints++;

                workflow.GetFillModes().Single(mode => mode.name == "Validation").drawCallback(canvas, 0, 0, 32, mesh, entry);
                Assert.AreEqual(drawn, canvas.DrawBufferRevision, "the check is not in yet: nothing was painted");
                double until = UnityEditor.EditorApplication.timeSinceStartup + 15;
                while (repaints == 0 && UnityEditor.EditorApplication.timeSinceStartup < until) yield return null;

                Assert.AreEqual(1, repaints);
                Assert.AreNotEqual(drawn, canvas.DrawBufferRevision, "the 3D layer keeps the picture without the fill");
            }
            finally
            {
                workflow.OnDeactivate();
                canvas.Cleanup();
                Object.DestroyImmediate(mesh);
            }
        }
    }
}
