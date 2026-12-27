using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SashaRX.MeshLab.Tests
{
    public class JointAtlasDensityTests
    {
        static readonly int[] QuadTriangles = { 0, 1, 2, 0, 2, 3 };

        [TestCase(0.75f, 0.75)]
        [TestCase(0f, 2.0)]
        public void SharedBudget_GivesDifferentSizedSurfacesTheSameDensity(float coverage, double totalUvArea)
        {
            var meshes = new[] { Quad(1), Quad(4) };
            try
            {
                var uv = meshes.Select(m => Flatten(m.uv)).ToArray();
                var tris = meshes.Select(m => m.triangles).ToArray();
                var positions = meshes.Select(m => m.vertices).ToArray();
                var shells = meshes.Select(m => UvShellExtractor.Extract(m.uv, m.triangles)).ToArray();
                TexelDensityNormalizer.NormalizeBatch(uv, shells, tris, positions, coverage);
                double smallArea = UvArea(uv[0], tris[0]), largeArea = UvArea(uv[1], tris[1]);
                Assert.That(smallArea + largeArea, Is.EqualTo(totalUvArea).Within(1e-6));
                Assert.That(largeArea / smallArea, Is.EqualTo(16).Within(1e-4));
                CollectionAssert.AreEqual(new[] { Vector2.zero, Vector2.right, Vector2.one, Vector2.up }, meshes[0].uv);
            }
            finally { Destroy(meshes); }
        }

        [Test]
        public void SingleMeshBatch_MatchesSingleMeshNormalization()
        {
            var mesh = Quad(2);
            try
            {
                var separate = Flatten(mesh.uv);
                var batch = (float[])separate.Clone();
                var shells = UvShellExtractor.Extract(mesh.uv, mesh.triangles);
                TexelDensityNormalizer.Normalize(separate, shells, mesh.triangles, mesh.vertices);
                TexelDensityNormalizer.NormalizeBatch(new[] { batch }, new[] { shells },
                    new[] { mesh.triangles }, new[] { mesh.vertices });
                CollectionAssert.AreEqual(separate, batch);
            }
            finally { Object.DestroyImmediate(mesh); }
        }

        // A shell whose UV0 is collapsed to a speck (a trim-sheet texel) is as far off in its
        // bounds as in its area: it reaches the density of the others, not a tenth of it.
        // 1e-7: a UV area of 1e-14, under the old absolute 1e-12 floor. The speck sits near the
        // origin, where a float resolves it, and the normal quad away from it.
        [TestCase(1e-5f)]
        [TestCase(1e-7f)]
        public void CollapsedShell_ReachesTheDensityPastTheFixedClamp(float speck)
        {
            var mesh = TwoQuads(new Vector2(.4f, .4f), new Vector2(speck, speck));
            try
            {
                var uv = Flatten(mesh.uv);
                var shells = UvShellExtractor.Extract(mesh.uv, mesh.triangles);
                Assert.AreEqual(2, shells.Count);
                TexelDensityNormalizer.Normalize(uv, shells, mesh.triangles, mesh.vertices);
                double first = UvArea(uv, mesh.triangles.Take(6).ToArray());
                double second = UvArea(uv, mesh.triangles.Skip(6).ToArray());
                Assert.That(second / first, Is.EqualTo(1d).Within(1e-3));
            }
            finally { Object.DestroyImmediate(mesh); }
        }

        // Every shell of the mesh collapsed: its own density is ~1e-14, the coverage budget
        // gives it its size.
        [Test]
        public void AllCollapsedMesh_TakesTheCoverageBudget()
        {
            var mesh = new Mesh
            {
                name = "DensityCollapsedQuad",
                vertices = new[] { Vector3.zero, Vector3.right, Vector3.right + Vector3.up, Vector3.up },
                uv = new[] { new Vector2(1e-5f, 1e-5f), new Vector2(1.01e-5f, 1e-5f), new Vector2(1.01e-5f, 1.01e-5f), new Vector2(1e-5f, 1.01e-5f) },
                triangles = QuadTriangles
            };
            try
            {
                var uv = Flatten(mesh.uv);
                var shells = UvShellExtractor.Extract(mesh.uv, mesh.triangles);
                TexelDensityNormalizer.Normalize(uv, shells, mesh.triangles, mesh.vertices);
                Assert.That(UvArea(uv, mesh.triangles), Is.EqualTo(.75).Within(1e-3));
            }
            finally { Object.DestroyImmediate(mesh); }
        }

        // A UV sliver: almost no UV area, a UV length. Reaching the density by area would grow
        // it far past its 3D length (×10 under the old clamp: a strip three UV units long became
        // a chart 30 atlas widths long). It ends at most twice its 3D length at the density.
        [TestCase(.4f)]
        [TestCase(3f)]
        public void SliverShell_EndsAtMostTwiceItsLength(float uvLength)
        {
            var mesh = TwoQuads(new Vector2(.4f, .4f), new Vector2(uvLength, 1e-6f));
            try
            {
                var uv = Flatten(mesh.uv);
                var shells = UvShellExtractor.Extract(mesh.uv, mesh.triangles);
                TexelDensityNormalizer.Normalize(uv, shells, mesh.triangles, mesh.vertices);
                var xs = uv.Skip(8).Where((_, i) => i % 2 == 0).ToArray();
                // Coverage budget 0.75 over two 1 m² quads: density 0.375, a 1 m edge is sqrt(0.375) long.
                Assert.That(xs.Max() - xs.Min(), Is.LessThanOrEqualTo(2 * Math.Sqrt(.375) * 1.001));
            }
            finally { Object.DestroyImmediate(mesh); }
        }

        [Test]
        public void ThinTriangleWithLongEdges_StaysWithinTheBudget()
        {
            // Long edges, almost no 3D area: its edges ask for a large UV, its area for a small one.
            var mesh = new Mesh
            {
                name = "DensityThinTriangle",
                vertices = new[] { Vector3.zero, Vector3.right, new Vector3(2f, .01f, 0f) },
                uv = new[] { Vector2.zero, Vector2.right, Vector2.up },
                triangles = new[] { 0, 1, 2 }
            };
            try
            {
                var uv = Flatten(mesh.uv);
                var shells = UvShellExtractor.Extract(mesh.uv, mesh.triangles);
                TexelDensityNormalizer.Normalize(uv, shells, mesh.triangles, mesh.vertices);
                Assert.That(UvArea(uv, mesh.triangles), Is.LessThanOrEqualTo(.75 * 1.001));
            }
            finally { Object.DestroyImmediate(mesh); }
        }

        [Test]
        public void SpikeOutOfARoundShell_IsHeldByItsLongestEdge()
        {
            // A fan of 20 triangles over a unit 20-gon, UV = XY, one rim UV vertex pulled out to (1000, 0).
            const int sides = 20;
            var vertices = new List<Vector3> { Vector3.zero };
            for (int i = 0; i < sides; i++)
            {
                float angle = i * 2f * Mathf.PI / sides;
                vertices.Add(new Vector3(Mathf.Cos(angle), Mathf.Sin(angle), 0f));
            }
            var uvs = vertices.Select(v => new Vector2(v.x, v.y)).ToArray();
            uvs[1] = new Vector2(1000f, 0f);
            var triangles = Enumerable.Range(0, sides).SelectMany(i => new[] { 0, 1 + i, 1 + (i + 1) % sides }).ToArray();
            var mesh = new Mesh { name = "DensitySpike", vertices = vertices.ToArray(), uv = uvs, triangles = triangles };
            try
            {
                var uv = Flatten(mesh.uv);
                var shells = UvShellExtractor.Extract(mesh.uv, mesh.triangles);
                TexelDensityNormalizer.Normalize(uv, shells, mesh.triangles, mesh.vertices);
                double area3D = sides * .5 * Math.Sin(2 * Math.PI / sides);
                double root = Math.Sqrt(.75 / area3D);
                for (int t = 0; t < triangles.Length; t += 3)
                    for (int e = 0; e < 3; e++)
                    {
                        int a = triangles[t + e], b = triangles[t + (e + 1) % 3];
                        double lengthUv = Math.Sqrt(Math.Pow(uv[a * 2] - uv[b * 2], 2) + Math.Pow(uv[a * 2 + 1] - uv[b * 2 + 1], 2));
                        Assert.That(lengthUv, Is.LessThanOrEqualTo(2 * root * (vertices[a] - vertices[b]).magnitude * 1.001));
                    }
            }
            finally { Object.DestroyImmediate(mesh); }
        }

        static Mesh TwoQuads(Vector2 firstUvSize, Vector2 secondUvSize)
        {
            Vector3[] Corners(Vector3 o) => new[] { o, o + Vector3.right, o + Vector3.right + Vector3.up, o + Vector3.up };
            Vector2[] Uv(Vector2 o, Vector2 s) => new[] { o, o + new Vector2(s.x, 0), o + s, o + new Vector2(0, s.y) };
            return new Mesh
            {
                name = "DensityTwoQuads",
                vertices = Corners(Vector3.zero).Concat(Corners(Vector3.right * 2)).ToArray(),
                uv = Uv(new Vector2(.5f, .5f), firstUvSize).Concat(Uv(new Vector2(1e-5f, 1e-5f), secondUvSize)).ToArray(),
                triangles = QuadTriangles.Concat(QuadTriangles.Select(i => i + 4)).ToArray()
            };
        }

        [TestCase(true)]
        [TestCase(false)]
        public void NativeJointAtlas_RespectsDensityOptionAndPreservesUv0(bool normalize)
        {
            RequireNative();
            var meshes = new[] { Quad(1), Quad(4) };
            var before = meshes.Select(m => m.uv).ToArray();
            try
            {
                var options = Options(); options.normalizeTexelDensity = normalize;
                Pack(meshes, options);
                double ratio = Density(meshes[0]) / Density(meshes[1]);
                Assert.That(ratio, Is.EqualTo(normalize ? 1d : 16d).Within(normalize ? .03 : .1));
                for (int m = 0; m < meshes.Length; ++m) CollectionAssert.AreEqual(before[m], meshes[m].uv);
            }
            finally { Destroy(meshes); }
        }

        [TestCase(8.23, 32f, .75f, 128u)]
        [TestCase(0.0, 32f, .75f, 64u)]
        [TestCase(0.01, 32f, .75f, 64u)]
        [TestCase(1e6, 32f, .75f, 4096u)]
        public void AutoResolution_RoundsTheDensityResolution(double area, float density, float coverage, uint expected)
        {
            Assert.AreEqual(expected, MeshAreaHelper.ComputeAutoResolution(area, density, coverage));
            Assert.AreEqual(expected, MeshAreaHelper.PowerOfTwoResolution(MeshAreaHelper.DensityResolution(area, density, coverage)));
        }

        // Many small charts at a low resolution: fitted at xatlas's 75% estimate, they and
        // their padding overflow the atlas and the whole layout, padding included, is scaled
        // down. Packed at the requested density they keep it at the resolution reported.
        [TestCase(false)]
        [TestCase(true)]
        public void OverflowingCharts_KeepTheRequestedDensityAndPadding(bool atDensity)
        {
            RequireNative();
            const int tiles = 64; const float size = .1f, density = 32f;
            var mesh = Tiles(tiles, size);
            try
            {
                var options = Options(); options.padding = 4;
                double needed = MeshAreaHelper.DensityResolution(tiles * size * size, density, options.targetUvCoverage);
                options.resolution = MeshAreaHelper.PowerOfTwoResolution(needed);
                if (atDensity) options.densityResolution = (float)needed;
                var result = XatlasRepack.RepackMulti(new[] { mesh }, options)[0];
                Assert.IsTrue(result.ok, result.error);
                Assert.AreEqual(tiles, (int)result.chartCount);
                SourceTextureUvMetric.NormalizePackedLightmap(mesh, result.atlasWidth, result.atlasHeight);
                // The UVs are normalized by the packed atlas: a side past the reported one scales it down.
                double scale = result.resolution * (double)options.internalOversample / Math.Max(result.atlasWidth, result.atlasHeight);
                if (!atDensity)
                {
                    Assert.AreEqual(options.resolution, result.resolution);
                    Assert.That(scale, Is.LessThan(1d));
                    return;
                }
                Assert.That(result.resolution, Is.GreaterThanOrEqualTo(options.resolution));
                Assert.That(scale, Is.GreaterThanOrEqualTo(1d));
                Assert.That(MinimumGap(mesh, tiles) * result.resolution, Is.GreaterThanOrEqualTo(options.padding));
                Assert.That(Math.Sqrt(Density(mesh)) * result.resolution, Is.GreaterThanOrEqualTo(density * .999));
            }
            finally { Object.DestroyImmediate(mesh); }
        }

        /// <summary>
        /// The retry's density cap is xatlas's own estimate for the fitted pack, whose texel count
        /// is at least 1: a UV area under 0.75 (density normalization off) does not raise it.
        /// </summary>
        [TestCase(.75, 288.0)]
        [TestCase(3.0, 144.0)]
        [TestCase(.75e-4, 288.0)]
        public void TheRetryCapIsXatlasEstimateForTheFittedPack(double uvArea, double expected)
        {
            Assert.That(XatlasRepack.FittedTexelsPerUnit(256, 16, uvArea), Is.EqualTo(expected).Within(1e-9));
        }

        /// <summary>
        /// The retry packs the charts the session computed again: computing them again for
        /// UV meshes appends a second copy of every chart.
        /// </summary>
        [Test]
        public void TheDensityRetryPacksEachChartOnce()
        {
            RequireNative();
            const int tiles = 64; const float size = .1f;
            var mesh = Tiles(tiles, size);
            try
            {
                var options = Options(); options.padding = 4;
                double needed = MeshAreaHelper.DensityResolution(tiles * size * size, 32f, options.targetUvCoverage);
                options.resolution = MeshAreaHelper.PowerOfTwoResolution(needed);
                options.densityResolution = (float)needed;
                var result = XatlasRepack.RepackSingle(mesh, options);
                Assert.IsTrue(result.ok, result.error);
                Assert.AreEqual(tiles, (int)result.chartCount);
            }
            finally { Object.DestroyImmediate(mesh); }
        }

        /// <summary>
        /// A density whose own side is past the resolution (where the resolution stops at its
        /// 4096 px limit) is not packed again: that atlas would be larger still.
        /// </summary>
        [Test]
        public void ADensityPastTheResolutionKeepsTheFittedPack()
        {
            RequireNative();
            var mesh = Tiles(64, .1f);
            try
            {
                var options = Options(); options.padding = 4; options.resolution = 64;
                options.densityResolution = 65f;
                var result = XatlasRepack.RepackMulti(new[] { mesh }, options)[0];
                Assert.IsTrue(result.ok, result.error);
                Assert.AreEqual(64u, result.resolution);
                Assert.That(Math.Max(result.atlasWidth, result.atlasHeight), Is.GreaterThan(64 * options.internalOversample), "The fitted pack overflowed.");
            }
            finally { Object.DestroyImmediate(mesh); }
        }

        // Optional local corpus supplied by prepare-transfer-benchmark.ps1.
        // Imported assets stay untouched; both paths pack owned mesh copies.
        [TestCase(false, false), TestCase(true, false), TestCase(true, true), Category("LocalAssetBenchmark")]
        public void CabinetJointAtlas_RecordsPerMeshAndSharedBudgetComparison(bool postCorrection, bool arap)
        {
            const string asset = "Assets/TransferBenchmarkInputs/Grandma_Cabinet_B_Destructed.fbx";
            var source = AssetDatabase.LoadAllAssetsAtPath(asset).OfType<Mesh>()
                .Where(m => m.name.Contains("_LOD0", StringComparison.Ordinal)).OrderBy(m => m.name).ToArray();
            if (source.Length == 0) Assert.Ignore("Local cabinet corpus is not installed.");
            RequireNative();
            var control = source.Select(m => Object.Instantiate(m)).ToArray();
            var shared = source.Select(m => Object.Instantiate(m)).ToArray();
            try
            {
                var options = Options();
                options.postPackDensityCorrection = postCorrection;
                foreach (var mesh in control.Concat(shared))
                {
                    var uv = mesh.uv;
                    for (int i = 0; i < uv.Length; ++i) uv[i] = Vector2.Scale(uv[i], new Vector2(Mathf.Sqrt(.5f), Mathf.Sqrt(2f)));
                    mesh.uv = uv;
                }
                foreach (var mesh in control)
                {
                    var uv = Flatten(mesh.uv);
                    TexelDensityNormalizer.Normalize(uv, UvShellExtractor.Extract(mesh.uv, mesh.triangles),
                        mesh.triangles, mesh.vertices, targetCoverage: options.targetUvCoverage);
                    mesh.uv = Enumerable.Range(0, mesh.vertexCount).Select(i => new Vector2(uv[i * 2], uv[i * 2 + 1])).ToArray();
                }
                options.normalizeTexelDensity = false;
                Pack(control, options);
                options.normalizeTexelDensity = true;
                options.reparameterizeStretchedShells = arap;
                Pack(shared, options);
                var rows = new List<string> { "mesh,control_median_uv_area_per_3d_area,shared_median_uv_area_per_3d_area,shared_arap,post_correction" };
                var before = control.Select(Density).ToArray();
                var after = shared.Select(Density).ToArray();
                for (int i = 0; i < source.Length; ++i)
                    rows.Add($"{source[i].name},{before[i].ToString("R", CultureInfo.InvariantCulture)},{after[i].ToString("R", CultureInfo.InvariantCulture)},{arap},{postCorrection}");
                string output = Path.GetFullPath(Path.Combine(Application.dataPath,
                    $"../BenchmarkReports/shared-atlas-density-{(postCorrection ? "corrected" : "raw")}-{(arap ? "arap" : "authored")}.csv"));
                Directory.CreateDirectory(Path.GetDirectoryName(output));
                File.WriteAllLines(output, rows);
                double oldSpread = Math.Sqrt(before.Max() / before.Min());
                double newSpread = Math.Sqrt(after.Max() / after.Min());
                UvtLog.Info($"[DensityBench] {source.Length} source meshes, linear density spread {oldSpread:F3}x -> {newSpread:F3}x; report: {output}");
                Assert.That(oldSpread, Is.GreaterThan(3d));
                // A uniform chart scale cannot equalise varying triangle densities
                // inside an unrelaxed authored chart. The native quad oracle above
                // checks the exact density contract; this corpus checks the large
                // cross-mesh regression while retaining those real source defects.
                Assert.That(newSpread, Is.LessThan(postCorrection ? 1.2d : 1.5d));
            }
            finally { Destroy(control); Destroy(shared); }
        }

        static RepackOptions Options()
        {
            var options = RepackOptions.Default;
            options.resolution = 512; options.padding = 2;
            options.reparameterizeStretchedShells = false;
            options.postPackDensityCorrection = false;
            return options;
        }

        /// <summary>Ignores the test where the xatlas library is missing or a pack of the editor uses it: the check drops the atlas in hand.</summary>
        internal static void RequireNative()
        {
            if (!XatlasRepack.TryAcquireNativeSession()) Assert.Ignore("xatlas native session is busy.");
            try { XatlasNative.xatlasCreate(); XatlasNative.xatlasDestroy(); }
            catch (DllNotFoundException) { Assert.Ignore("xatlas native plugin unavailable."); }
            catch (EntryPointNotFoundException) { Assert.Ignore("xatlas native entry points unavailable."); }
            finally { XatlasRepack.ReleaseNativeSession(); }
        }

        static void Pack(Mesh[] meshes, RepackOptions options)
        {
            var result = XatlasRepack.RepackMulti(meshes, options);
            for (int m = 0; m < meshes.Length; ++m)
            {
                Assert.IsTrue(result[m].ok, result[m].error);
                SourceTextureUvMetric.NormalizePackedLightmap(meshes[m], result[m].atlasWidth, result[m].atlasHeight);
            }
        }

        static Mesh Quad(float size)
        {
            return new Mesh
            {
                name = "DensityQuad" + size.ToString(CultureInfo.InvariantCulture),
                vertices = new[] { Vector3.zero, Vector3.right * size, (Vector3.right + Vector3.up) * size, Vector3.up * size },
                uv = new[] { Vector2.zero, Vector2.right, Vector2.one, Vector2.up },
                triangles = QuadTriangles
            };
        }

        /// <summary>Square tiles of <paramref name="size"/> metres, each its own UV0 shell, apart in 3D and UV0.</summary>
        static Mesh Tiles(int count, float size)
        {
            var vertices = new List<Vector3>(); var uv = new List<Vector2>(); var triangles = new List<int>();
            for (int t = 0; t < count; ++t)
            {
                var cell = new Vector2(t % 8, t / 8);
                foreach (var corner in new[] { Vector2.zero, Vector2.right, Vector2.one, Vector2.up })
                {
                    vertices.Add((Vector3)(cell * 2f + corner) * size);
                    uv.Add(cell * 2f + corner);
                }
                triangles.AddRange(QuadTriangles.Select(i => t * 4 + i));
            }
            return new Mesh { name = "DensityTiles", vertices = vertices.ToArray(), uv = uv.ToArray(), triangles = triangles.ToArray() };
        }

        /// <summary>The least gap between two tiles' UV2 rectangles, along either axis.</summary>
        static double MinimumGap(Mesh mesh, int tiles)
        {
            var uv2 = mesh.uv2;
            var boxes = Enumerable.Range(0, tiles).Select(t =>
            {
                var corners = uv2.Skip(t * 4).Take(4).ToArray();
                return (min: new Vector2(corners.Min(p => p.x), corners.Min(p => p.y)), max: new Vector2(corners.Max(p => p.x), corners.Max(p => p.y)));
            }).ToArray();
            double gap = double.MaxValue;
            for (int a = 0; a < tiles; ++a)
                for (int b = a + 1; b < tiles; ++b)
                {
                    double dx = Math.Max(boxes[b].min.x - boxes[a].max.x, boxes[a].min.x - boxes[b].max.x);
                    double dy = Math.Max(boxes[b].min.y - boxes[a].max.y, boxes[a].min.y - boxes[b].max.y);
                    gap = Math.Min(gap, Math.Max(dx, dy));
                }
            return gap;
        }

        [Test]
        public void PanelMirroredInUv0_IsUnfoldedSoNoTexelServesBothHalves()
        {
            // Ventilation_Cabinet_Support_A's top plate: four faces fanned about its middle,
            // mirrored in UV0 there. Neither half is stretched, so it was never unwrapped
            // again and its halves shared every lightmap texel.
            var positions = new[]
            {
                new Vector3(0, 0, 0), new Vector3(.8f, 0, 0), new Vector3(.8f, .05f, 0),
                new Vector3(0, .05f, 0), new Vector3(-.8f, .05f, 0), new Vector3(-.8f, 0, 0)
            };
            var triangles = new[] { 0, 1, 2, 0, 2, 3, 0, 3, 4, 0, 4, 5 };
            var mirrored = positions.Select(p => new Vector2(.2f + .8f * Mathf.Abs(p.x), .5f + .8f * p.y)).ToArray();
            var shells = UvShellExtractor.Extract(mirrored, triangles);
            Assert.That(shells.Count, Is.EqualTo(1));
            Dictionary<int, Vector2> Layout(float[] flat) => Enumerable.Range(0, positions.Length).ToDictionary(i => i, i => ReadUv(flat, i));
            var uv = Flatten(mirrored);
            Assert.That(TransferCandidateQuality.Measure(shells[0], triangles, positions, Layout(uv)).overlapPairs,
                Is.GreaterThan(0), "the halves start on one rectangle");

            XatlasRepack.ReparameterizeStretchedShells(RepackOptions.Default, shells, triangles, positions, uv);

            var unfolded = TransferCandidateQuality.Measure(shells[0], triangles, positions, Layout(uv));
            Assert.That(unfolded.overlapPairs, Is.Zero, "each half has texels of its own");
            Assert.That(unfolded.worstAnisotropy, Is.LessThan(1.5), "unfolding stretches neither half");
        }

        [TestCase(1f, 1f, 1f, false, 0f)]
        [TestCase(.001f, .001f, .001f, false, 0f)]
        [TestCase(1f, 2f, 4f, false, 0f)]
        [TestCase(1f, 2f, 4f, true, 0f)]
        // At 8192 m each corner is representable, but the centroid lies between floats on all axes.
        [TestCase(1f / 1024, 3f / 1024, 5f / 1024, false, 8192f)]
        public void ClosedShellCollapsedToAPoint_ProjectsOntoPrincipalPlane(float x, float y, float z,
            bool rotated, float offset)
        {
            // A closed box whose UV0 is one point: ARAP has no boundary to start from.
            var size = new Vector3(x, y, z);
            var corners = new[]
            {
                new Vector3(0, 0, 0), new Vector3(1, 0, 0), new Vector3(1, 1, 0), new Vector3(0, 1, 0),
                new Vector3(0, 0, 1), new Vector3(1, 0, 1), new Vector3(1, 1, 1), new Vector3(0, 1, 1)
            }.Select(p => Vector3.Scale(p, size)).ToArray();
            var rotation = rotated ? new Quaternion(1f / 3f, 2f / 3f, 0, 2f / 3f) : Quaternion.identity;
            var positions = corners.Select(p => rotation * p + Vector3.one * offset).ToArray();
            var triangles = new[]
            {
                0, 2, 1, 0, 3, 2, 4, 5, 6, 4, 6, 7, 0, 1, 5, 0, 5, 4,
                2, 3, 7, 2, 7, 6, 1, 2, 6, 1, 6, 5, 0, 4, 7, 0, 7, 3
            };
            var point = Enumerable.Repeat(new Vector2(.3f, .3f), positions.Length).ToArray();
            var shells = UvShellExtractor.Extract(point, triangles);
            Assert.That(shells.Count, Is.EqualTo(1));
            var uv = Flatten(point);
            XatlasRepack.ReparameterizeStretchedShells(RepackOptions.Default, shells, triangles, positions, uv);
            if (x == y && y == z)
            {
                // A cube admits any principal plane. Its three unit edges project to
                // the columns of a 2x3 matrix whose rows must be orthonormal.
                Vector2 origin = ReadUv(uv, 0);
                var edges = new[] { 1, 3, 4 }.Select(i => (ReadUv(uv, i) - origin) / x).ToArray();
                Assert.That(edges.Sum(e => e.x * e.x), Is.EqualTo(1).Within(1e-5));
                Assert.That(edges.Sum(e => e.y * e.y), Is.EqualTo(1).Within(1e-5));
                Assert.That(edges.Sum(e => e.x * e.y), Is.EqualTo(0).Within(1e-5));
                Assert.That(UvArea(uv, triangles), Is.GreaterThanOrEqualTo(2.0 * x * x * .999));
                return;
            }

            // Each vertex must project to its local YZ corner, up to a rigid 2D transform.
            var projected = corners.Select(p => new Vector2(p.y, p.z)).ToArray();
            AssertProjectedDistances(uv, Enumerable.Range(0, corners.Length).ToArray(), projected, 1e-5f * z);
            Assert.That(UvArea(uv, triangles), Is.EqualTo(2.0 * y * z).Within(1e-5 * y * z));
        }

        [Test]
        public void CollapsedYzQuad_PreservesDistancesAtOriginalVertexIndices()
        {
            // The quad's vertex indices are sparse and out of order in the mesh.
            int[] indices = { 5, 1, 4, 2 };
            var corners = new[] { Vector2.zero, new Vector2(2, 0), new Vector2(2, 4), new Vector2(0, 4) };
            var positions = new Vector3[6];
            var sourceUv = Enumerable.Repeat(new Vector2(7, -3), positions.Length).ToArray();
            for (int i = 0; i < indices.Length; i++)
            {
                positions[indices[i]] = new Vector3(3, corners[i].x, corners[i].y);
                sourceUv[indices[i]] = new Vector2(i, 0); // A line in UV space.
            }
            var triangles = QuadTriangles.Select(i => indices[i]).ToArray();
            var originalTriangles = (int[])triangles.Clone();
            var originalPositions = (Vector3[])positions.Clone();
            var shell = UvShellExtractor.Extract(sourceUv, triangles).Single();
            var uv = Flatten(sourceUv);

            Assert.IsTrue(XatlasRepack.ProjectCollapsedShell(shell, triangles, positions, uv));
            AssertProjectedDistances(uv, indices, corners, 1e-5f);
            Assert.That(UvArea(uv, triangles), Is.EqualTo(8).Within(1e-5));
            Assert.AreEqual(sourceUv[0], ReadUv(uv, 0));
            Assert.AreEqual(sourceUv[3], ReadUv(uv, 3));
            CollectionAssert.AreEqual(originalTriangles, triangles);
            CollectionAssert.AreEqual(originalPositions, positions);
        }

        [TestCase(1e-5f)]
        [TestCase(1e-7f)]
        public void ScaledDownChart_IsNotTakenForCollapsed(float scale)
        {
            // A chart only shrunk (a trim-sheet texel) keeps its shape: the density pass sizes it.
            var positions = new[] { Vector3.zero, Vector3.right, new Vector3(1, 1, 0), Vector3.up };
            var source = positions.Select(p => new Vector2(.001f + p.x * scale, .001f + p.y * scale)).ToArray();
            var shell = UvShellExtractor.Extract(source, QuadTriangles).Single();
            var uv = Flatten(source);
            var before = (float[])uv.Clone();
            Assert.IsFalse(XatlasRepack.ProjectCollapsedShell(shell, QuadTriangles, positions, uv));
            CollectionAssert.AreEqual(before, uv);
        }

        [TestCase(1e-4f)]
        [TestCase(1e-7f)]
        public void CollapsedChartOfATinyModel_IsProjected(float scale)
        {
            // 3D area down to 1e-14: whether a shell has area is judged against its size.
            var corners = new[] { Vector2.zero, Vector2.right, Vector2.one, Vector2.up };
            var positions = corners.Select(c => new Vector3(c.x * scale, c.y * scale, 0)).ToArray();
            var source = Enumerable.Repeat(new Vector2(.5f, .5f), positions.Length).ToArray();
            var shell = UvShellExtractor.Extract(source, QuadTriangles).Single();
            var uv = Flatten(source);
            Assert.IsTrue(XatlasRepack.ProjectCollapsedShell(shell, QuadTriangles, positions, uv));
            Assert.That(UvArea(uv, QuadTriangles), Is.EqualTo((double)scale * scale).Within(1e-3).Percent);
        }

        // A strip of four 1 m quads, rows of two vertices; UV0 healthy over its first two quads and
        // collapsed onto a line over the last two (Univer_Interior_Core: collapsed pieces sewn to a
        // piece with UV area). Too much of it has UV area to be taken for collapsed.
        static void HalfCollapsedStrip(Func<int, int, Vector3> position, out Vector3[] positions, out int[] triangles, out Vector2[] uv)
        {
            positions = new Vector3[10];
            uv = new Vector2[10];
            for (int row = 0; row < 5; row++)
                for (int col = 0; col < 2; col++)
                {
                    positions[row * 2 + col] = position(row, col);
                    uv[row * 2 + col] = new Vector2(col * .1f, Mathf.Min(row, 2) * .1f);
                }
            var faces = new List<int>();
            for (int row = 0; row < 4; row++)
            {
                int a = row * 2, b = a + 1, c = a + 3, d = a + 2;
                faces.AddRange(new[] { a, b, c, a, c, d });
            }
            triangles = faces.ToArray();
        }

        [Test]
        public void FlatShellWithCollapsedFaces_IsProjectedOntoItsPlane()
        {
            HalfCollapsedStrip((row, col) => new Vector3(col, row, .2f * col), out var positions, out var triangles, out var source);
            var shell = UvShellExtractor.Extract(source, triangles).Single();
            var uv = Flatten(source);
            Assert.IsFalse(XatlasRepack.ProjectCollapsedShell(shell, triangles, positions, uv), "half the strip has UV area");

            Assert.IsTrue(XatlasRepack.ProjectFlatShell(shell, triangles, positions, uv));
            double area3D = 0;
            for (int t = 0; t < triangles.Length; t += 3)
                area3D += Vector3.Cross(positions[triangles[t + 1]] - positions[triangles[t]], positions[triangles[t + 2]] - positions[triangles[t]]).magnitude * .5;
            Assert.That(UvArea(uv, triangles), Is.EqualTo(area3D).Within(1e-3).Percent, "every face takes its own area");
            var projected = shell.vertexIndices.ToDictionary(v => v, v => ReadUv(uv, v));
            var quality = TransferCandidateQuality.Measure(shell, triangles, positions, projected);
            Assert.That(quality.worstAnisotropy, Is.LessThan(1.01), "a flat shell projects without stretch");
            Assert.AreEqual(0, quality.overlapPairs);
        }

        [Test]
        public void ShellWithCollapsedFacesFoldedOverItself_IsNotProjected()
        {
            // The collapsed half is folded back over the healthy half 0.3 m above it: a projection
            // would lay the two halves on each other.
            HalfCollapsedStrip((row, col) => row <= 2 ? new Vector3(col, row, 0) : new Vector3(col, 2 - (row - 2) * .5f, .3f),
                out var positions, out var triangles, out var source);
            var shell = UvShellExtractor.Extract(source, triangles).Single();
            var uv = Flatten(source);
            var before = (float[])uv.Clone();
            Assert.IsFalse(XatlasRepack.ProjectFlatShell(shell, triangles, positions, uv));
            CollectionAssert.AreEqual(before, uv);
        }

        [Test]
        public void ShellWithoutCollapsedFaces_IsNotProjected()
        {
            // A chart with UV area on every face keeps its authored shape, however it is stretched.
            var positions = new[] { Vector3.zero, Vector3.right, new Vector3(1, 1, 0), Vector3.up };
            var source = new[] { Vector2.zero, new Vector2(.001f, 0), new Vector2(.001f, 1), Vector2.up };
            var shell = UvShellExtractor.Extract(source, QuadTriangles).Single();
            var uv = Flatten(source);
            var before = (float[])uv.Clone();
            Assert.IsFalse(XatlasRepack.ProjectFlatShell(shell, QuadTriangles, positions, uv));
            CollectionAssert.AreEqual(before, uv);
        }

        static Vector2 ReadUv(float[] uv, int i) => new Vector2(uv[i * 2], uv[i * 2 + 1]);

        static void AssertProjectedDistances(float[] uv, int[] indices, Vector2[] expected, float tolerance)
        {
            for (int i = 0; i < indices.Length; i++)
                for (int j = 0; j < i; j++)
                    Assert.That(Vector2.Distance(ReadUv(uv, indices[i]), ReadUv(uv, indices[j])),
                        Is.EqualTo(Vector2.Distance(expected[i], expected[j])).Within(tolerance),
                        $"Projected distance between vertices {indices[i]} and {indices[j]}");
        }

        static float[] Flatten(Vector2[] uv) => uv.SelectMany(p => new[] { p.x, p.y }).ToArray();

        static double UvArea(float[] uv, int[] tris)
        {
            double area = 0;
            for (int t = 0; t < tris.Length; t += 3)
            {
                int a = tris[t] * 2, b = tris[t + 1] * 2, c = tris[t + 2] * 2;
                area += Math.Abs((uv[b] - uv[a]) * (uv[c + 1] - uv[a + 1]) - (uv[c] - uv[a]) * (uv[b + 1] - uv[a + 1])) * .5;
            }
            return area;
        }

        static double Density(Mesh mesh)
        {
            var ratios = new List<double>();
            var uv = mesh.uv2; var p = mesh.vertices; var tris = mesh.triangles;
            for (int t = 0; t < tris.Length; t += 3)
            {
                int a = tris[t], b = tris[t + 1], c = tris[t + 2];
                double world = Vector3.Cross(p[b] - p[a], p[c] - p[a]).magnitude * .5;
                double area = Math.Abs((uv[b].x - uv[a].x) * (uv[c].y - uv[a].y) - (uv[c].x - uv[a].x) * (uv[b].y - uv[a].y)) * .5;
                if (world > 1e-12 && area > 1e-12) ratios.Add(area / world);
            }
            ratios.Sort();
            Assert.IsNotEmpty(ratios, mesh.name);
            return ratios[ratios.Count / 2];
        }

        static void Destroy(IEnumerable<Mesh> meshes)
        {
            foreach (var mesh in meshes) if (mesh) Object.DestroyImmediate(mesh);
        }
    }

    /// <summary>The scale range of a shell from its edges, without a Mesh.</summary>
    public class ShellScaleRangeTests
    {
        // A strip 1 m by 1 cm drawn to scale, and a face in the same shell with an edge of the
        // given length drawn seven times too long.
        static float Upper(float edge)
        {
            var positions = new[]
            {
                Vector3.zero, Vector3.right, new Vector3(1f, .01f, 0f), new Vector3(0f, .01f, 0f),
                Vector3.zero, new Vector3(edge, 0f, 0f), new Vector3(0f, edge, 0f)
            };
            var uv = new float[] { 0, 0, 1, 0, 1, .01f, 0, .01f, 0, 0, edge * 7, 0, 0, edge };
            var triangles = new[] { 0, 1, 2, 0, 2, 3, 4, 5, 6 };
            var shell = new UvShell { faceIndices = new List<int> { 0, 1, 2 } };
            TexelDensityNormalizer.ShellScaleRange(shell, uv, triangles, positions, 1.0, .1f, 10f, out _, out float hi);
            return hi;
        }

        [Test]
        public void AnEdgeFarShorterThanTheShellDoesNotHoldItsScale()
        {
            // 0.05 mm against a 1 m strip: seven times too long is still under a hundredth of
            // the strip, so the strip's own edges give the limit, twice their length.
            Assert.That(Upper(5e-5f), Is.EqualTo(2f).Within(1e-3));
        }

        [Test]
        public void AnEdgeOfTheShellsOwnSizeStillHoldsIt()
        {
            // 5 cm drawn seven times too long may end twice its length: 2 / 7.
            Assert.That(Upper(.05f), Is.EqualTo(2f / 7f).Within(1e-3));
        }
    }
}
