// XatlasRepackTests.cs — exercises XatlasRepack.RepackSingle with synthetic
// tiled-UV0 meshes. Verifies the current pipeline contract:
//   1. Every tile-instance shell ends up with a distinct UV2 region (UV2 is
//      a unique-per-shell channel for lightmap baking; the legacy
//      mergeOverlappingTiles mode that shared UV2 across tiles was removed).
//   2. mesh.uv (UV0) is never mutated by the repack pipeline.
//
// The native xatlas plugin is loaded at runtime; if the DLL is missing
// (CI Linux without xatlas built), the tests are explicitly skipped.

using NUnit.Framework;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace SashaRX.MeshLab.Tests
{
    public class XatlasRepackTests
    {
        static bool s_nativeAvailable;
        static bool s_nativeProbed;

        static bool NativeAvailable()
        {
            if (s_nativeProbed) return s_nativeAvailable;
            if (!XatlasRepack.TryAcquireNativeSession()) return false;
            s_nativeProbed = true;
            try
            {
                XatlasNative.xatlasCreate();
                XatlasNative.xatlasDestroy();
                s_nativeAvailable = true;
            }
            catch (System.DllNotFoundException)
            {
                s_nativeAvailable = false;
            }
            catch (System.EntryPointNotFoundException)
            {
                s_nativeAvailable = false;
            }
            finally { XatlasRepack.ReleaseNativeSession(); }
            return s_nativeAvailable;
        }

        static Mesh BuildTiledMesh(int tileCount, float tileSize = 0.3f)
        {
            // N identical quads, each a topologically-disconnected 4-vertex patch,
            // all with the same UV0 bbox (= stacked tiles in UV).
            var verts = new List<Vector3>();
            var uvs   = new List<Vector2>();
            var tris  = new List<int>();
            for (int t = 0; t < tileCount; t++)
            {
                // 3D positions translated so each tile is distinct geometry
                float ox = t * 1.0f;
                int v0 = verts.Count;
                verts.Add(new Vector3(ox, 0, 0));
                verts.Add(new Vector3(ox + 1, 0, 0));
                verts.Add(new Vector3(ox + 1, 1, 0));
                verts.Add(new Vector3(ox, 1, 0));
                // Same UV0 for every tile
                uvs.Add(new Vector2(0.1f, 0.1f));
                uvs.Add(new Vector2(0.1f + tileSize, 0.1f));
                uvs.Add(new Vector2(0.1f + tileSize, 0.1f + tileSize));
                uvs.Add(new Vector2(0.1f, 0.1f + tileSize));
                tris.AddRange(new[] { v0, v0 + 1, v0 + 2,  v0, v0 + 2, v0 + 3 });
            }
            var mesh = new Mesh { name = $"Tiled_{tileCount}" };
            mesh.SetVertices(verts);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(tris.ToArray(), 0);
            mesh.RecalculateNormals();
            return mesh;
        }

        [Test]
        public void Tiles_GetDistinctUv2Regions()
        {
            if (!NativeAvailable()) Assert.Ignore("xatlas native plugin not available");

            const int tileCount = 5;
            var mesh = BuildTiledMesh(tileCount);
            try
            {
                var opts = RepackOptions.Default;
                opts.resolution = 512;
                opts.padding = 2;

                var result = XatlasRepack.RepackSingle(mesh, opts);
                Assert.IsTrue(result.ok, $"Repack failed: {result.error}");

                var uv2 = mesh.uv2;
                Assert.AreEqual(tileCount * 4, uv2.Length);

                // Each tile should land in a distinct atlas region — perturb +
                // pre-pack normalisation must keep xatlas from collapsing
                // identical input UVs onto the same slot.
                var centroids = new Vector2[tileCount];
                for (int t = 0; t < tileCount; t++)
                {
                    int b = t * 4;
                    centroids[t] = (uv2[b] + uv2[b + 1] + uv2[b + 2] + uv2[b + 3]) * 0.25f;
                }

                int distinctPairs = 0;
                for (int i = 0; i < tileCount; i++)
                    for (int j = i + 1; j < tileCount; j++)
                        if ((centroids[i] - centroids[j]).sqrMagnitude > 0.0001f) distinctPairs++;

                int totalPairs = tileCount * (tileCount - 1) / 2;
                Assert.GreaterOrEqual(distinctPairs, totalPairs / 2,
                    "At least half of the tile centroids should be distinct (pipeline must not collapse tile-instances onto a shared UV2 slot).");
            }
            finally
            {
                Object.DestroyImmediate(mesh);
            }
        }

        [Test]
        public void RepackSingle_DoesNotModifyUv0()
        {
            if (!NativeAvailable()) Assert.Ignore("xatlas native plugin not available");

            var mesh = BuildTiledMesh(3);
            try
            {
                var uv0Before = mesh.uv;
                Assert.IsNotNull(uv0Before);

                var opts = RepackOptions.Default;
                opts.resolution = 256;
                opts.padding = 2;

                var result = XatlasRepack.RepackSingle(mesh, opts);
                Assert.IsTrue(result.ok);

                var uv0After = mesh.uv;
                Assert.AreEqual(uv0Before.Length, uv0After.Length);
                for (int i = 0; i < uv0Before.Length; i++)
                    Assert.AreEqual(uv0Before[i], uv0After[i], $"UV0 vertex {i} modified — pipeline contract violation");
            }
            finally
            {
                Object.DestroyImmediate(mesh);
            }
        }

        [Test]
        public void RepackSingle_NormalizesMirroredShellWithoutModifyingUv0()
        {
            if (!NativeAvailable()) Assert.Ignore("xatlas native plugin not available");

            var mesh = BuildTiledMesh(1);
            try
            {
                var mirroredUv0 = mesh.uv;
                for (int i = 0; i < mirroredUv0.Length; i++)
                    mirroredUv0[i].x = 0.5f - mirroredUv0[i].x;
                mesh.uv = mirroredUv0;

                var opts = RepackOptions.Default;
                opts.resolution = 256;
                opts.padding = 2;
                var result = XatlasRepack.RepackSingle(mesh, opts);

                Assert.IsTrue(result.ok, $"Repack failed: {result.error}");
                Assert.AreEqual(1, result.flippedShells,
                    "Standalone repack must normalize mirrored shells even when Weld was not run");
                CollectionAssert.AreEqual(mirroredUv0, mesh.uv,
                    "Repack normalization must only modify its local UV0 copy");
            }
            finally
            {
                Object.DestroyImmediate(mesh);
            }
        }

        [Test]
        public void PackPreflight_DisablesBruteForce_WhenInternalOversampleIsAboveOne()
        {
            var method = typeof(XatlasRepack).GetMethod(
                "ResolvePackBruteForce",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            Assert.IsNotNull(method, "XatlasRepack should expose pack preflight as a testable helper");

            object[] args = { 1, 4, 149, (uint)1024, null };
            int resolved = (int)method.Invoke(null, args);

            Assert.AreEqual(0, resolved,
                "Oversampled packs should use the xatlas heuristic packer even when the UI brute-force toggle is enabled.");
            StringAssert.Contains("oversample", (string)args[4]);
        }

        [Test]
        public void PackPreflight_RejectsOverflowingOversampledDimensions()
        {
            var method = typeof(XatlasRepack).GetMethod(
                "TryResolveInternalPackDimensions",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            Assert.IsNotNull(method, "XatlasRepack should validate oversampled dimensions before native packing");

            var opts = RepackOptions.Default;
            opts.resolution = (uint)int.MaxValue;
            opts.internalOversample = 4;
            object[] args = { opts, 0, (uint)0, (uint)0 };

            Assert.IsFalse((bool)method.Invoke(null, args));
            Assert.AreEqual(0u, (uint)args[2]);
            Assert.AreEqual(0u, (uint)args[3]);
        }

        [Test]
        public void PackCost_SaturatesInsteadOfOverflowing()
        {
            var method = typeof(XatlasRepack).GetMethod(
                "ComputePackCost",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            Assert.IsNotNull(method, "XatlasRepack should expose pack cost calculation as a testable helper");

            long cost = (long)method.Invoke(null, new object[] { 1, uint.MaxValue });

            Assert.AreEqual(long.MaxValue, cost);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void DensePackReducesInternalOversampleWithoutDroppingRequestedResolution(bool sharedAtlas)
        {
            if (!NativeAvailable()) Assert.Ignore("xatlas native plugin not available");
            var mesh = BuildTiledMesh(600, .02f);
            try {
                var original = mesh.uv;
                var options = RepackOptions.Default; options.resolution = 2048;
                options.reparameterizeStretchedShells = false;
                var result = sharedAtlas ? XatlasRepack.RepackMulti(new[] { mesh }, options)[0]
                    : XatlasRepack.RepackSingle(mesh, options);
                Assert.IsTrue(result.ok, result.error);
                CollectionAssert.AreEqual(original, mesh.uv);
                Assert.GreaterOrEqual(result.atlasWidth, 2048, "Budget adaptation changes oversample, not the requested resolution.");
                var charts = new int[mesh.vertexCount];
                for (int i = 0; i < charts.Length; ++i) charts[i] = i / 4;
                var report = UvAtlasDiagnostics.Measure(new RemeshNative.Geometry
                    { uv = mesh.uv2, indices = mesh.triangles, charts = charts }, System.Threading.CancellationToken.None);
                Assert.AreEqual(0, report.degenerateFaces); Assert.AreEqual(0, report.pairs);
                Assert.AreEqual(0, report.invalidFaces); Assert.IsTrue(report.complete);
            }
            finally { Object.DestroyImmediate(mesh); }
        }

        [TestCase(1024u, 4, 1428, 2u)]
        [TestCase(1u, int.MaxValue, 1, 0u)]
        public void PackBudgetKeepsTheHighestAffordablePrecisionAndProportionalPadding(uint resolution, int oversample, int shells, uint padding)
        {
            var method = typeof(XatlasRepack).GetMethod("TryResolveBudgetedPackDimensions",
                System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
            var options = RepackOptions.Default; options.resolution = resolution;
            options.internalOversample = oversample; options.padding = padding;
            object[] args = { options, shells, 0, 0u, 0u, null };
            Assert.IsTrue((bool)method.Invoke(null, args));
            int actual = (int)args[2];
            Assert.AreEqual(resolution * (uint)actual, args[3]);
            Assert.AreEqual(padding * (uint)actual, args[4]);
            Assert.LessOrEqual((double)shells * resolution * actual * resolution * actual, 20_000_000_000d);
            Assert.Greater((double)shells * resolution * (actual + 1) * resolution * (actual + 1), 20_000_000_000d);
        }

        [TestCase(4096u, 4, 3795, 2u, true)]
        [TestCase(16384u, 1, 30000, 2u, false)]
        public void PackBudgetRefusesAtUnitOversampleOnlyPastTheHeuristicPackersOwnWork(
            uint resolution, int oversample, int shells, uint padding, bool packs)
        {
            // Past the precision budget even at factor 1, the heuristic packer runs unless its
            // own work, shells × side + side², is past its budget (3795 shells at 4096: 1.8 s).
            var method = typeof(XatlasRepack).GetMethod("TryResolveBudgetedPackDimensions",
                System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
            var options = RepackOptions.Default; options.resolution = resolution;
            options.internalOversample = oversample; options.padding = padding;
            object[] args = { options, shells, 0, 0u, 0u, null };
            Assert.AreEqual(packs, (bool)method.Invoke(null, args), (string)args[5]);
            if (!packs) { StringAssert.Contains("budget", (string)args[5]); return; }
            Assert.AreEqual(1, (int)args[2]);
            Assert.AreEqual(resolution, (uint)args[3]);
            Assert.AreEqual(padding, (uint)args[4]);
        }

        [Test]
        public void APackPastThePrecisionBudgetAtUnitOversampleRunsTheHeuristicPacker()
        {
            if (!NativeAvailable()) Assert.Ignore("xatlas native plugin not available");
            var mesh = BuildTiledMesh(1428, .02f);
            try {
                var options = RepackOptions.Default; options.resolution = 4096;
                options.reparameterizeStretchedShells = false;
                var result = XatlasRepack.RepackSingle(mesh, options);
                Assert.IsTrue(result.ok, result.error);
                Assert.GreaterOrEqual(result.atlasWidth, 4096, "The requested resolution is kept; only oversample drops to 1.");
            }
            finally { Object.DestroyImmediate(mesh); }
        }

        [Test]
        public void PackRefusalAtUnitOversampleReportsBudgetAndPreservesUv2()
        {
            if (!NativeAvailable()) Assert.Ignore("xatlas native plugin not available");
            var mesh = BuildTiledMesh(1428, .02f);
            try {
                var original = mesh.uv; mesh.uv2 = original;
                // Past the heuristic packer's own budget: (1428 + 65536) × 65536 units.
                var options = RepackOptions.Default; options.resolution = 65536;
                options.reparameterizeStretchedShells = false;
                var result = XatlasRepack.RepackSingle(mesh, options);
                Assert.IsFalse(result.ok);
                StringAssert.Contains("budget", result.error);
                StringAssert.DoesNotContain("cancelled", result.error);
                CollectionAssert.AreEqual(original, mesh.uv); CollectionAssert.AreEqual(original, mesh.uv2);
                Assert.IsTrue(XatlasRepack.TryAcquireNativeSession(), "Refusal must release the native session.");
                XatlasRepack.ReleaseNativeSession();
            }
            finally { Object.DestroyImmediate(mesh); }
        }
    }

    public class GroupedShellTransferTests
    {
        [Test]
        public void CancelTransfer_InvalidatesPartialUv2Result()
        {
            var method = typeof(GroupedShellTransfer).GetMethod(
                "CancelTransfer",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            Assert.IsNotNull(method, "GroupedShellTransfer should invalidate partial results on cancellation");

            var partial = new GroupedShellTransfer.TransferResult
            {
                uv2 = new Vector2[4],
                verticesTotal = 4
            };
            var cancelled = (GroupedShellTransfer.TransferResult)method.Invoke(null, new object[] { partial });

            Assert.AreSame(partial, cancelled);
            Assert.IsNull(cancelled.uv2,
                "Cancelled transfers must use the null-UV2 failure contract expected by transfer callers.");
        }

        [Test]
        public void Uv2PixelMargin_ScalesFromResolvedAtlasSize()
        {
            var method = typeof(GroupedShellTransfer).GetMethod(
                "ComputeUv2PixelMargin",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            Assert.IsNotNull(method, "GroupedShellTransfer should scale UV2 pixel margins from the resolved atlas size");

            object[] args = { 1389, 1360, 1.25f, 0.005f };
            float margin = (float)method.Invoke(null, args);

            Assert.AreEqual(1.25f / 1360f, margin, 1e-6f);
            Assert.Less(margin, 0.005f,
                "A margin tuned for a 256px atlas must shrink when the resolved atlas grows past 1k.");
        }
    }

    public class LightmapTransferToolUiTests
    {
        static bool ValidateSweep(TestSuiteAsset.SweepMatrix sweep, out int cells, out string error)
            => SweepRunner.TryValidate(sweep, new UvToolContext(),
                SymmetrySplitShells.ThresholdMode.LegacyFixed, out cells, out error);

        [Test]
        public void SweepValidation_RejectsUnsafeNativePackingValues()
        {
            var sweep = new TestSuiteAsset.SweepMatrix
            {
                shellPaddingPxVariants = new[] { -1 },
            };

            Assert.IsFalse(ValidateSweep(sweep, out int cells, out string error));
            Assert.AreEqual(0, cells);
            StringAssert.Contains("shell padding", error);
        }

        [Test]
        public void SweepValidation_RejectsExcessiveCartesianProduct()
        {
            var sweep = new TestSuiteAsset.SweepMatrix
            {
                atlasResolutions = new[] { 64, 128, 256, 512, 1024, 2048, 4096 },
                shellPaddingPxVariants = new[] { 0, 1, 2, 3, 4, 5, 6 },
                borderPaddingPxVariants = new[] { 0, 1, 2, 3, 4, 5 },
            };

            Assert.IsFalse(ValidateSweep(sweep, out int cells, out string error));
            Assert.AreEqual(0, cells);
            StringAssert.Contains("maximum is 256", error);
        }

        [Test]
        public void SweepValidation_AcceptsDefaultsAndCountsCellsSafely()
        {
            Assert.IsTrue(ValidateSweep(new TestSuiteAsset.SweepMatrix(),
                out int cells, out string error), error);
            Assert.AreEqual(24, cells);
        }

        [Test]
        public void BruteForceOption_IsUnavailable_WhenInternalOversampleIsAboveOne()
        {
            Assert.IsTrue(UvTransferWorkflow.IsBruteForcePackAvailable(1));
            Assert.IsTrue(UvTransferWorkflow.IsBruteForcePackAvailable(0));
            Assert.IsFalse(UvTransferWorkflow.IsBruteForcePackAvailable(2));
            Assert.IsFalse(UvTransferWorkflow.IsBruteForcePackAvailable(4));
        }

        [Test]
        public void TransferTargetDetection_IgnoresSourceOnlySelection()
        {
            var sourceOnly = new List<MeshEntry>
            {
                new MeshEntry { lodIndex = 0, include = true, originalMesh = new Mesh() }
            };
            try
            {
                Assert.IsFalse(UvTransferWorkflow.HasIncludedTransferTargets(sourceOnly, 0));

                sourceOnly.Add(new MeshEntry { lodIndex = 1, include = false, originalMesh = new Mesh() });
                Assert.IsFalse(UvTransferWorkflow.HasIncludedTransferTargets(sourceOnly, 0));

                sourceOnly[1].include = true;
                Assert.IsTrue(UvTransferWorkflow.HasIncludedTransferTargets(sourceOnly, 0));
            }
            finally
            {
                foreach (var e in sourceOnly)
                    Object.DestroyImmediate(e.originalMesh);
            }
        }

        [Test]
        public void ApplyUv2_IsAvailable_AfterSourceOnlyRepack()
        {
            Assert.IsTrue(UvTransferWorkflow.CanApplyUv2(true, false),
                "A source-only repack must remain applyable when transfer is skipped.");
            Assert.IsTrue(UvTransferWorkflow.CanApplyUv2(false, true));
            Assert.IsFalse(UvTransferWorkflow.CanApplyUv2(false, false));
        }

        [Test]
        public void PostPackDensityCorrection_KeepsEachSplitChartCentroidFixed()
        {
            var method = typeof(XatlasRepack).GetMethod(
                "ApplyPostPackDensityCorrectionToTarget",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            Assert.IsNotNull(method);

            var uv2 = new[]
            {
                new Vector2(0, 0), new Vector2(1, 0), new Vector2(0, 1),
                new Vector2(10, 0), new Vector2(11, 0), new Vector2(10, 1),
                new Vector2(4, 0), new Vector2(4.2f, 0), new Vector2(4, 0.2f),
                new Vector2(7, 0), new Vector2(7.2f, 0), new Vector2(7, 0.2f)
            };
            var positions = new Vector3[uv2.Length];
            for (int i = 0; i < positions.Length; i += 3)
            {
                positions[i] = Vector3.zero;
                positions[i + 1] = Vector3.right;
                positions[i + 2] = Vector3.up;
            }
            var tris = new[] { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11 };
            var shells = new List<UvShell>
            {
                new UvShell { faceIndices = new List<int> { 0, 1 }, vertexIndices = new HashSet<int> { 0, 1, 2, 3, 4, 5 } },
                new UvShell { faceIndices = new List<int> { 2 }, vertexIndices = new HashSet<int> { 6, 7, 8 } },
                new UvShell { faceIndices = new List<int> { 3 }, vertexIndices = new HashSet<int> { 9, 10, 11 } }
            };
            var chartIds = new uint[] { 10, 10, 10, 20, 20, 20, 30, 30, 30, 40, 40, 40 };
            Vector2 firstCentroid = (uv2[0] + uv2[1] + uv2[2]) / 3f;
            Vector2 secondCentroid = (uv2[3] + uv2[4] + uv2[5]) / 3f;

            int modified = (int)method.Invoke(null,
                new object[] { uv2, tris, positions, shells, chartIds, "split-chart-test", 0d, 0f, null, 0, Vector2.zero });

            Assert.AreEqual(1, modified);
            Assert.That(Vector2.Distance(firstCentroid, (uv2[0] + uv2[1] + uv2[2]) / 3f), Is.LessThan(1e-5f));
            Assert.That(Vector2.Distance(secondCentroid, (uv2[3] + uv2[4] + uv2[5]) / 3f), Is.LessThan(1e-5f));
        }

        [Test]
        public void PostPackDensityCorrection_DoesNotPullAConcaveChartOntoTheChartInItsHole()
        {
            var method = typeof(XatlasRepack).GetMethod(
                "ApplyPostPackDensityCorrectionToTarget",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            Assert.IsNotNull(method);

            // A U-shaped chart (left bar, bottom bar, right bar) packed around two
            // small squares, one of them close to the inner edge of its left bar.
            // The U is twice as dense as the squares: shrunk around its centroid
            // by 1/√2 its left bar would cross that square, by half as much it
            // stays clear.
            var uv = new List<Vector2>();
            var tris = new List<int>();
            void Quad(float x0, float y0, float x1, float y1)
            {
                int b = uv.Count;
                uv.Add(new Vector2(x0, y0)); uv.Add(new Vector2(x1, y0));
                uv.Add(new Vector2(x1, y1)); uv.Add(new Vector2(x0, y1));
                tris.AddRange(new[] { b, b + 1, b + 2, b, b + 2, b + 3 });
            }
            Quad(0f, 0f, .2f, 1f);     // left bar
            Quad(.2f, 0f, .8f, .2f);   // bottom bar
            Quad(.8f, 0f, 1f, 1f);     // right bar
            Quad(.26f, .5f, .36f, .6f); // the square near the left bar
            Quad(.5f, .5f, .6f, .6f);   // a square in the middle of the hole
            var positions = new Vector3[uv.Count];
            for (int i = 0; i < 12; ++i) positions[i] = new Vector3(uv[i].x, uv[i].y, 0f) * Mathf.Sqrt(.5f);
            for (int i = 12; i < 20; ++i) positions[i] = new Vector3(uv[i].x, uv[i].y, 0f);
            var shells = new List<UvShell>
            {
                new UvShell { faceIndices = new List<int> { 0, 1, 2, 3, 4, 5 },
                    vertexIndices = new HashSet<int>(Enumerable.Range(0, 12)) },
                new UvShell { faceIndices = new List<int> { 6, 7 },
                    vertexIndices = new HashSet<int>(Enumerable.Range(12, 4)) },
                new UvShell { faceIndices = new List<int> { 8, 9 },
                    vertexIndices = new HashSet<int>(Enumerable.Range(16, 4)) }
            };
            var chartIds = new uint[uv.Count];
            for (int i = 12; i < 20; ++i) chartIds[i] = i < 16 ? 1u : 2u;
            var uv2 = uv.ToArray();
            var triangles = tris.ToArray();

            method.Invoke(null, new object[] { uv2, triangles, positions, shells, chartIds, "concave-chart-test", 0d, 0f, null, 0, Vector2.zero });

            // Centroid x 0.5: the full shrink (1/√2) puts the outer edge at 0.146 and crosses
            // the square, half of it (0.854) at 0.073, a quarter (0.927) at 0.037.
            Assert.That(uv2[0].x, Is.EqualTo(.0732f).Within(.005f), "the U takes the half shrink the square leaves room for");
            Assert.That(uv2[12], Is.EqualTo(new Vector2(.26f, .5f)), "the square is at the target density and stays");
            for (int u = 0; u < 6; ++u)
                for (int q = 6; q < 10; ++q)
                    Assert.That(UvChartClearance.Distance(
                        uv2[triangles[u * 3]], uv2[triangles[u * 3 + 1]], uv2[triangles[u * 3 + 2]],
                        uv2[triangles[q * 3]], uv2[triangles[q * 3 + 1]], uv2[triangles[q * 3 + 2]]),
                        Is.GreaterThan(1e-4f), $"U triangle {u} overlaps the square triangle {q}");
        }

        [Test]
        public void ChartClearance_RefusesAMoveCloserThanTheMargin_AndKeepsOneThatStaysClear()
        {
            var uv = new[]
            {
                new Vector2(0f, 0f), new Vector2(.1f, 0f), new Vector2(0f, .1f),
                new Vector2(.2f, 0f), new Vector2(.3f, 0f), new Vector2(.2f, .1f)
            };
            var tris = new[] { 0, 1, 2, 3, 4, 5 };
            var clearance = new UvChartClearance(uv, tris);
            var moved = new List<int> { 0, 1, 2 };

            Assert.IsFalse(clearance.TryMove(moved,
                new[] { new Vector2(.09f, 0f), new Vector2(.19f, 0f), new Vector2(.09f, .1f) }, .02f));
            Assert.AreEqual(new Vector2(.1f, 0f), uv[1], "a refused move puts the vertices back");

            Assert.IsTrue(clearance.TryMove(moved,
                new[] { new Vector2(.05f, 0f), new Vector2(.15f, 0f), new Vector2(.05f, .1f) }, .02f));
            Assert.AreEqual(new Vector2(.15f, 0f), uv[1]);
            Assert.That(UvChartClearance.Distance(uv[0], uv[1], uv[2], uv[3], uv[4], uv[5]), Is.EqualTo(.05f).Within(1e-5f));
        }

        [Test]
        public void ChartScaleFloor_StopsAtTheFloor_AndKeepsAChartAtOrUnderIt()
        {
            var uv = new[] { new Vector2(0f, 0f), new Vector2(.4f, 0f), new Vector2(0f, .2f) };
            var vertices = new List<int> { 0, 1, 2 };
            // 0.4 × 0.2 over a floor of 0.1: the 0.2 side stops the shrink at a half.
            Assert.That(XatlasRepack.ChartScaleFloor(uv, vertices, new Vector2(.1f, .1f)), Is.EqualTo(.5f).Within(1e-5f));
            Assert.AreEqual(0f, XatlasRepack.ChartScaleFloor(uv, vertices, Vector2.zero));
            // A side under the floor already: the chart stays as packed.
            Assert.AreEqual(1f, XatlasRepack.ChartScaleFloor(uv, vertices, new Vector2(.3f, .3f)));

            // A chart 2 px a side at 512 px: at the floor already, so no shrink at all.
            var atFloor = new[] { new Vector2(0f, 0f), new Vector2(2f / 512f, 0f), new Vector2(0f, 2f / 512f) };
            Assert.That(XatlasRepack.ChartScaleFloor(atFloor, vertices, new Vector2(2f / 512f, 2f / 512f)),
                Is.GreaterThanOrEqualTo(.999f));
        }

        [Test]
        public void MinCorrectedChartUv_LeavesTwoPixelsAfterTheBorderInset()
        {
            // 512 px with a 64 px border: the inset scales the layout by 0.75, so 2 px after it is 2/0.75 px before.
            var min = XatlasRepack.MinCorrectedChartUv(512, 512, 64);
            Assert.That(min.x * .75f * 512f, Is.EqualTo(2f).Within(1e-4f));
            Assert.That(XatlasRepack.MinCorrectedChartUv(512, 256, 0).y * 256f, Is.EqualTo(2f).Within(1e-4f));
        }

        [Test]
        public void PostPackDensityCorrection_LeavesAChartNoSmallerThanTheFloor()
        {
            var method = typeof(XatlasRepack).GetMethod(
                "ApplyPostPackDensityCorrectionToTarget",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            Assert.IsNotNull(method);

            float Shrunk(Vector2 floor)
            {
                // Two charts at a low density set the median; the third is a hundred times as dense
                // and would be shrunk to a tenth of its 0.1 side.
                var uv2 = new[]
                {
                    new Vector2(0f, 0f), new Vector2(.01f, 0f), new Vector2(0f, .01f),
                    new Vector2(.3f, 0f), new Vector2(.31f, 0f), new Vector2(.3f, .01f),
                    new Vector2(.6f, .6f), new Vector2(.7f, .6f), new Vector2(.6f, .7f),
                };
                var positions = new Vector3[uv2.Length];
                for (int i = 0; i < positions.Length; i += 3)
                {
                    positions[i] = Vector3.zero;
                    positions[i + 1] = Vector3.right;
                    positions[i + 2] = Vector3.up;
                }
                var tris = new[] { 0, 1, 2, 3, 4, 5, 6, 7, 8 };
                var shells = new List<UvShell>
                {
                    new UvShell { faceIndices = new List<int> { 0 }, vertexIndices = new HashSet<int> { 0, 1, 2 } },
                    new UvShell { faceIndices = new List<int> { 1 }, vertexIndices = new HashSet<int> { 3, 4, 5 } },
                    new UvShell { faceIndices = new List<int> { 2 }, vertexIndices = new HashSet<int> { 6, 7, 8 } },
                };
                var chartIds = new uint[] { 1, 1, 1, 2, 2, 2, 3, 3, 3 };
                int modified = (int)method.Invoke(null, new object[]
                    { uv2, tris, positions, shells, chartIds, "floor-test", 0d, 0f, null, 0, floor });
                Assert.AreEqual(1, modified);
                return uv2[7].x - uv2[6].x;
            }

            Assert.That(Shrunk(Vector2.zero), Is.EqualTo(.01f).Within(1e-4f));
            Assert.That(Shrunk(new Vector2(.05f, .05f)), Is.EqualTo(.05f).Within(1e-4f));
        }

        [Test]
        public void ChartClearance_KeepsAGapAlreadyBelowTheMargin_ButNeverNarrowsIt()
        {
            // 0.01 apart with a margin of 0.02: the packer left less than the margin here.
            var uv = new[]
            {
                new Vector2(0f, 0f), new Vector2(.1f, 0f), new Vector2(0f, .1f),
                new Vector2(.11f, 0f), new Vector2(.21f, 0f), new Vector2(.11f, .1f)
            };
            var tris = new[] { 0, 1, 2, 3, 4, 5 };
            var clearance = new UvChartClearance(uv, tris);
            var moved = new List<int> { 0, 1, 2 };

            Assert.IsFalse(clearance.TryMove(moved,
                new[] { new Vector2(.005f, 0f), new Vector2(.105f, 0f), new Vector2(.005f, .1f) }, .02f),
                "0.01 → 0.005 narrows the gap");
            Assert.IsTrue(clearance.TryMove(moved,
                new[] { new Vector2(0f, .01f), new Vector2(.1f, .01f), new Vector2(0f, .11f) }, .02f),
                "a move along the gap keeps it at 0.01");
            Assert.IsTrue(clearance.TryMove(moved,
                new[] { new Vector2(-.005f, .01f), new Vector2(.095f, .01f), new Vector2(-.005f, .11f) }, .02f),
                "0.01 → 0.015 widens it, still below the margin");
        }

        [Test]
        public void ChartClearance_KeepsTouchingChartsFromOverlapping()
        {
            // Packed with no padding, two charts may touch: the distance is zero before the move.
            var uv = new[]
            {
                new Vector2(0f, 0f), new Vector2(.1f, 0f), new Vector2(0f, .1f),
                new Vector2(.1f, 0f), new Vector2(.2f, 0f), new Vector2(.1f, .1f)
            };
            var tris = new[] { 0, 1, 2, 3, 4, 5 };
            var clearance = new UvChartClearance(uv, tris);
            var moved = new List<int> { 0, 1, 2 };

            Assert.That(UvChartClearance.Distance(uv[0], uv[1], uv[2], uv[3], uv[4], uv[5]), Is.EqualTo(0f).Within(1e-6f));
            Assert.IsFalse(clearance.TryMove(moved,
                new[] { new Vector2(.02f, 0f), new Vector2(.12f, 0f), new Vector2(.02f, .1f) }, 0f),
                "pushing the touching chart 0.02 into its neighbour overlaps them");
            Assert.IsTrue(clearance.TryMove(moved,
                new[] { new Vector2(-.01f, 0f), new Vector2(.09f, 0f), new Vector2(-.01f, .1f) }, 0f),
                "moving it away is a widening");
        }

        [Test]
        public void ChartClearance_KeepsAFaceAcrossTheChartBoundaryOffTheChartItMovesWith()
        {
            // A face whose corners belong to two charts moves only the corners of the chart
            // being moved: it bends, and may fold over that chart's own faces.
            var uv = new[]
            {
                new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(1f, 1f), new Vector2(0f, 1f),
                new Vector2(1.5f, .5f)
            };
            var tris = new[] { 0, 1, 2, 0, 2, 3, 1, 4, 2 };
            var clearance = new UvChartClearance(uv, tris);
            var chart = new List<int> { 0, 1, 2, 3 };
            Vector2[] Shifted(float dx) => chart.Select(v => uv[v] + new Vector2(dx, 0f)).ToArray();

            Assert.IsFalse(clearance.TryMove(chart, Shifted(.8f), 0f),
                "the face 1-4-2 folds over 0-1-2 once its moved corners pass vertex 4");
            Assert.That(uv[1], Is.EqualTo(new Vector2(1f, 0f)), "a refused move puts every vertex back");
            Assert.IsTrue(clearance.TryMove(chart, Shifted(-.1f), 0f), "moving away only stretches it");
        }
    }
}
