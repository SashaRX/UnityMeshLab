using System;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests {
    public class FoilUnwrapTests {
        static RemeshNative.IndexedMesh Quad() => new RemeshNative.IndexedMesh {
            positions = new[] { new Vector3(0, 0, 0), new Vector3(1, 0, 0), new Vector3(1, 0, 1), new Vector3(0, 0, 1) },
            indices = new[] { 0, 2, 1, 0, 3, 2 },
        };

        [Test]
        public void UnwrapperDefaultsToXatlasAlsoForSettingsSavedBeforeTheChoice() {
            Assert.AreEqual(RemeshUnwrapper.Xatlas, new RemeshSettings().unwrapper);
            Assert.AreEqual(RemeshUnwrapper.Xatlas, RemeshSettings.FromSavedJson("{\"voxelResolution\":64}").unwrapper);
            var chosen = new RemeshSettings { unwrapper = RemeshUnwrapper.Foil };
            Assert.AreEqual(RemeshUnwrapper.Foil, RemeshSettings.FromSavedJson(JsonUtility.ToJson(chosen)).unwrapper);
        }

        [Test]
        public void MaxPaddingFollowsFoilsPackerBoard() {
            Assert.AreEqual(8, FoilUnwrap.MaxPadding(512));
            Assert.AreEqual(16, FoilUnwrap.MaxPadding(1024));
            Assert.AreEqual(32, FoilUnwrap.MaxPadding(2048));
            Assert.AreEqual(1, FoilUnwrap.MaxPadding(64));
        }

        [Test]
        public void StretchLimitDefaultsToFoilsOwnAndIsValidated() {
            Assert.AreEqual(4.2f, new RemeshSettings().foilStretchLimit);
            Assert.AreEqual(4.2f, RemeshSettings.FromSavedJson("{\"voxelResolution\":64}").foilStretchLimit);
            Assert.Throws<ArgumentException>(() => new RemeshSettings { foilStretchLimit = 2f }.Validate());
            Assert.Throws<ArgumentException>(() => new RemeshSettings { foilStretchLimit = float.NaN }.Validate());
            Assert.DoesNotThrow(() => new RemeshSettings { foilStretchLimit = 3f }.Validate());
        }

        [Test]
        public void FinalPackingDefaultsToAutoAlsoForSettingsSavedBeforeTheChoice() {
            Assert.AreEqual(RemeshFoilPacking.Auto, new RemeshSettings().foilPacking);
            Assert.AreEqual(RemeshFoilPacking.Auto, RemeshSettings.FromSavedJson("{\"voxelResolution\":64}").foilPacking);
            var chosen = new RemeshSettings { foilPacking = RemeshFoilPacking.Xatlas };
            Assert.AreEqual(RemeshFoilPacking.Xatlas, RemeshSettings.FromSavedJson(JsonUtility.ToJson(chosen)).foilPacking);
        }

        // Two unit-area islands, one face each, 'gap' UV units apart along x.
        static RemeshNative.Geometry TwoIslands(float gap) => new RemeshNative.Geometry {
            positions = new Vector3[6],
            uv = new[] {
                new Vector2(0.1f, 0.1f), new Vector2(0.4f, 0.1f), new Vector2(0.4f, 0.4f),
                new Vector2(0.4f + gap, 0.1f), new Vector2(0.7f + gap, 0.1f), new Vector2(0.4f + gap, 0.4f),
            },
            indices = new[] { 0, 1, 2, 3, 4, 5 },
            charts = new[] { 0, 0, 0, 1, 1, 1 },
            chartCount = 2,
        };

        [Test]
        public void SmallestGapMeasuresTexelsBetweenIslandsWithinTheDistanceAsked() {
            // 3 texels apart on a 1024 atlas, looked for up to 8.
            Assert.That(FoilUnwrap.SmallestGap(TwoIslands(3f / 1024f), 1024, 8f, CancellationToken.None), Is.EqualTo(3f).Within(0.01f));
            // 12 texels apart is beyond 8: not reported.
            Assert.That(FoilUnwrap.SmallestGap(TwoIslands(12f / 1024f), 1024, 8f, CancellationToken.None), Is.EqualTo(float.PositiveInfinity));
            // Touching islands give zero, and so do crossing ones.
            Assert.That(FoilUnwrap.SmallestGap(TwoIslands(0f), 1024, 8f, CancellationToken.None), Is.EqualTo(0f).Within(1e-3f));
            Assert.That(FoilUnwrap.SmallestGap(TwoIslands(-0.05f), 1024, 8f, CancellationToken.None), Is.EqualTo(0f));
        }

        [Test]
        public void SmallestGapStaysCheapOnAFanOfLongThinFaces() {
            // A disk of 1,024 long thin faces around one centre, beside one small island: only the borders are read.
            const int spokes = 1024;
            var uv = new Vector2[spokes + 4];
            var indices = new System.Collections.Generic.List<int>();
            uv[0] = new Vector2(0.3f, 0.5f);
            for (int i = 0; i < spokes; ++i) {
                float angle = i * 2f * Mathf.PI / spokes;
                uv[1 + i] = uv[0] + 0.25f * new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
                indices.AddRange(new[] { 0, 1 + i, 1 + (i + 1) % spokes });
            }
            uv[spokes + 1] = new Vector2(0.56f, 0.5f);
            uv[spokes + 2] = new Vector2(0.7f, 0.5f);
            uv[spokes + 3] = new Vector2(0.56f, 0.6f);
            indices.AddRange(new[] { spokes + 1, spokes + 2, spokes + 3 });
            var charts = new int[uv.Length];
            charts[spokes + 1] = charts[spokes + 2] = charts[spokes + 3] = 1;
            var fan = new RemeshNative.Geometry {
                positions = new Vector3[uv.Length], uv = uv, indices = indices.ToArray(), charts = charts, chartCount = 2,
            };
            var clock = System.Diagnostics.Stopwatch.StartNew();
            float gap = FoilUnwrap.SmallestGap(fan, 2048, 64f, CancellationToken.None);
            Assert.That(gap, Is.EqualTo(0.01f * 2048).Within(0.5f));
            // A generous bound: it only catches a pathological slowdown, not a loaded runner.
            Assert.That(clock.ElapsedMilliseconds, Is.LessThan(15000));
        }

        [Test]
        public void SmallestGapIgnoresFacesOfOneIsland() {
            var one = TwoIslands(1f / 1024f);
            one.charts = new[] { 0, 0, 0, 0, 0, 0 };
            one.chartCount = 1;
            Assert.That(FoilUnwrap.SmallestGap(one, 1024, 8f, CancellationToken.None), Is.EqualTo(float.PositiveInfinity));
        }

        [Test]
        public void SharedUvEdgeKeepsOneChartAndNoExtraVertices() {
            var uv = new[] { new Vector2(0, 0), new Vector2(1, 0), new Vector2(1, 1), new Vector2(0, 1) };
            var result = FoilUnwrap.BuildGeometry(Quad(), uv, new[] { 0, 2, 1, 0, 3, 2 }, CancellationToken.None);
            Assert.AreEqual(4, result.positions.Length);
            Assert.AreEqual(1, result.chartCount);
            CollectionAssert.AreEqual(new[] { 0, 0, 0, 0 }, result.charts);
            AssertCornersInPlace(Quad(), uv, new[] { 0, 2, 1, 0, 3, 2 }, result);
            AssertTangents(result);
        }

        [Test]
        public void UvSeamSplitsVerticesIntoTwoChartsNumberedInFaceOrder() {
            var uv = new[] {
                new Vector2(0, 0), new Vector2(.4f, .4f), new Vector2(.4f, 0),
                new Vector2(.6f, 0), new Vector2(.6f, .4f), new Vector2(1, .4f),
            };
            var cornerUv = new[] { 0, 1, 2, 3, 4, 5 };
            var result = FoilUnwrap.BuildGeometry(Quad(), uv, cornerUv, CancellationToken.None);
            Assert.AreEqual(6, result.positions.Length);
            Assert.AreEqual(2, result.chartCount);
            for (int corner = 0; corner < 6; ++corner) {
                Assert.AreEqual(corner / 3, result.charts[result.indices[corner]]);
            }
            AssertCornersInPlace(Quad(), uv, cornerUv, result);
            AssertTangents(result);
        }

        [Test]
        public void CopiesOfOneWeldedPositionSharingAUvStayInOneChart() {
            // Two triangles of a quad as a soup: the diagonal's ends are duplicated in the input,
            // and foil, which welds equal positions, gives both copies the same UV index.
            var soup = new RemeshNative.IndexedMesh {
                positions = new[] {
                    new Vector3(0, 0, 0), new Vector3(1, 0, 1), new Vector3(1, 0, 0),
                    new Vector3(0, 0, 0), new Vector3(0, 0, 1), new Vector3(1, 0, 1),
                },
                indices = new[] { 0, 1, 2, 3, 4, 5 },
            };
            var uv = new[] { new Vector2(0, 0), new Vector2(1, 1), new Vector2(1, 0), new Vector2(0, 1) };
            var cornerUv = new[] { 0, 1, 2, 0, 3, 1 };
            var result = FoilUnwrap.BuildGeometry(soup, uv, cornerUv, CancellationToken.None);
            Assert.AreEqual(6, result.positions.Length, "Input vertices are never merged");
            Assert.AreEqual(1, result.chartCount);
            AssertCornersInPlace(soup, uv, cornerUv, result);
        }

        [Test]
        public void LayoutThatDoesNotMatchTheFacesIsRefused() {
            var uv = new[] { new Vector2(0, 0), new Vector2(1, 0), new Vector2(1, 1) };
            Assert.Throws<InvalidOperationException>(() => FoilUnwrap.BuildGeometry(Quad(), uv, new[] { 0, 1, 2 }, CancellationToken.None));
            Assert.Throws<InvalidOperationException>(() => FoilUnwrap.BuildGeometry(Quad(), uv, new[] { 0, 1, 2, 0, 3, 2 }, CancellationToken.None));
            Assert.Throws<InvalidOperationException>(() => FoilUnwrap.BuildGeometry(Quad(), new Vector2[0], new[] { 0, 1, 2, 0, 1, 2 }, CancellationToken.None));
            Assert.Throws<InvalidOperationException>(() => FoilUnwrap.BuildGeometry(Quad(), null, new[] { 0, 1, 2, 0, 1, 2 }, CancellationToken.None));
        }

        [Test]
        public void NativeBridgeUnwrapsAClosedBoxIntoTheUnitSquare() {
            RequireFoilNative();
            var box = Box();
            var result = FoilNative.Unwrap(box.positions, box.indices, 4, 512, 0f, false);
            Assert.AreEqual(box.indices.Length, result.cornerUv.Length);
            Assert.Greater(result.chartCount, 0);
            foreach (int index in result.cornerUv) {
                Assert.That(index, Is.InRange(0, result.uv.Length - 1));
            }
            foreach (var uv in result.uv) {
                Assert.That(uv.x, Is.InRange(0f, 1f)); Assert.That(uv.y, Is.InRange(0f, 1f));
            }
        }

        [Test]
        public void NativeBridgeReportsFoilsReasonForABrokenMesh() {
            RequireFoilNative();
            var box = Box();
            box.positions[3] = new Vector3(float.NaN, 0, 0);
            var error = Assert.Throws<InvalidOperationException>(() => FoilNative.Unwrap(box.positions, box.indices, 4, 512, 0f, false));
            StringAssert.StartsWith("foil unwrap failed: ", error.Message);
            Assert.Throws<InvalidOperationException>(() => FoilNative.Unwrap(box.positions, new int[0], 4, 512, 0f, false));
        }

        [TestCase(RemeshHardEdges.Smooth)]
        [TestCase(RemeshHardEdges.UvIslands)]
        public void UnwrapStageWithFoilKeepsTrianglesAndReturnsAValidAtlas(RemeshHardEdges hardEdges) {
            RequireFoilNative();
            RequireRemeshNative();
            const int cells = 12, stride = cells + 1;
            var p = new Vector3[stride * stride]; var t = new int[cells * cells * 6];
            for (int y = 0; y <= cells; ++y) {
                for (int x = 0; x <= cells; ++x) {
                    float u = x / (float)cells, v = y / (float)cells;
                    p[y * stride + x] = new Vector3(u, .2f * Mathf.Sin(u * Mathf.PI * 2) * Mathf.Sin(v * Mathf.PI * 2), v);
                }
            }
            for (int y = 0; y < cells; ++y) {
                for (int x = 0; x < cells; ++x) {
                    int a = y * stride + x, f = (y * cells + x) * 6;
                    t[f] = a; t[f + 1] = a + stride; t[f + 2] = a + 1;
                    t[f + 3] = a + 1; t[f + 4] = a + stride; t[f + 5] = a + stride + 1;
                }
            }
            var input = new RemeshNative.IndexedMesh { positions = p, indices = t };
            var settings = new RemeshSettings { unwrapper = RemeshUnwrapper.Foil, hardEdges = hardEdges, textureResolution = 512, padding = 4 };
            string configured = JsonUtility.ToJson(settings);
            var result = RemeshNative.Unwrap(input, settings, CancellationToken.None);
            Assert.AreEqual(configured, JsonUtility.ToJson(settings), "The unwrap must not overwrite manual options");
            Assert.AreEqual(t.Length, result.indices.Length);
            Assert.Greater(result.chartCount, 0);
            Assert.AreEqual(result.positions.Length, result.uv.Length);
            Assert.AreEqual(result.positions.Length, result.normals.Length);
            Assert.AreEqual(result.positions.Length, result.charts.Length);
            for (int i = 0; i < t.Length; ++i) {
                Assert.AreEqual(p[t[i]], result.positions[result.indices[i]], "Every source corner stays in place");
            }
            foreach (var uv in result.uv) {
                Assert.That(uv.x, Is.InRange(0f, 1f)); Assert.That(uv.y, Is.InRange(0f, 1f));
            }
            AssertTangents(result);
            Assert.IsTrue(UvChartQuality.Measure(result, CancellationToken.None).valid, "Every chart keeps one UV winding");
            var mesh = new Mesh();
            try {
                mesh.vertices = result.positions; mesh.triangles = result.indices; mesh.uv = result.uv;
                var report = TransferValidator.Validate(mesh, result.uv);
                TransferValidator.DetectUv2Overlaps(mesh, result.uv, report);
                Assert.AreEqual(0, report.zeroAreaCount); Assert.AreEqual(0, report.oobCount);
                Assert.AreEqual(0, report.overlapShellPairs + report.overlapSameSrcPairs);
            } finally {
                UnityEngine.Object.DestroyImmediate(mesh);
            }
        }

        [Test]
        public void UnwrapStageWithFoilIsRepeatable() {
            RequireFoilNative();
            RequireRemeshNative();
            var settings = new RemeshSettings { unwrapper = RemeshUnwrapper.Foil, textureResolution = 512, padding = 4 };
            var first = RemeshNative.Unwrap(Box(), settings, CancellationToken.None);
            var second = RemeshNative.Unwrap(Box(), settings, CancellationToken.None);
            Assert.AreEqual(first.chartCount, second.chartCount);
            CollectionAssert.AreEqual(first.indices, second.indices);
            CollectionAssert.AreEqual(first.uv, second.uv);
        }

        static RemeshNative.IndexedMesh Box() {
            var p = new Vector3[8];
            for (int i = 0; i < 8; ++i) {
                p[i] = new Vector3((i & 1) != 0 ? 1 : 0, (i & 2) != 0 ? .6f : 0, (i & 4) != 0 ? 1.5f : 0);
            }
            int[] t = {
                0, 2, 1, 1, 2, 3, 4, 5, 6, 5, 7, 6,
                0, 1, 4, 1, 5, 4, 2, 6, 3, 3, 6, 7,
                0, 4, 2, 2, 4, 6, 1, 3, 5, 3, 7, 5,
            };
            return new RemeshNative.IndexedMesh { positions = p, indices = t };
        }

        static void AssertCornersInPlace(RemeshNative.IndexedMesh input, Vector2[] uv, int[] cornerUv, RemeshNative.Geometry result) {
            Assert.AreEqual(input.indices.Length, result.indices.Length);
            for (int corner = 0; corner < input.indices.Length; ++corner) {
                int vertex = result.indices[corner];
                Assert.AreEqual(input.positions[input.indices[corner]], result.positions[vertex]);
                Assert.AreEqual(uv[cornerUv[corner]], result.uv[vertex]);
            }
        }

        static void AssertTangents(RemeshNative.Geometry result) {
            Assert.AreEqual(result.positions.Length, result.tangents.Length);
            foreach (var tangent in result.tangents) {
                Assert.That(Mathf.Abs(tangent.w), Is.EqualTo(1f));
                Assert.That(new Vector3(tangent.x, tangent.y, tangent.z).magnitude, Is.EqualTo(1f).Within(1e-3f));
            }
        }

        static void RequireFoilNative() {
            try {
                FoilNative.CheckAvailable();
            } catch (InvalidOperationException error) when (error.InnerException is DllNotFoundException || error.InnerException is EntryPointNotFoundException || error.InnerException is BadImageFormatException) {
                Assert.Ignore("foil native plugin unavailable: " + error.Message);
            }
        }

        static void RequireRemeshNative() {
            try {
                RemeshNative.CheckAvailable();
            } catch (InvalidOperationException error) when (error.InnerException is DllNotFoundException || error.InnerException is EntryPointNotFoundException || error.InnerException is BadImageFormatException) {
                Assert.Ignore("Remesh native plugin unavailable: " + error.Message);
            }
        }
    }
}
