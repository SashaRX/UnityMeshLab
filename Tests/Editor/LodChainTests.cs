using System.Diagnostics;
using System.Globalization;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    /// <summary>
    /// The LOD core's chain on the reference models: each level lighter than the one before
    /// or saying why not, within its error measured on the surfaces, shape edges and seams kept
    /// by policy, the same answer every run, and in time. Pure arrays: no scene, no Unity mesh;
    /// needs the native plugin (meshoptConstraintVersion 2).
    /// </summary>
    public sealed class LodChainTests
    {
        [SetUp]
        public void NativeReady()
        {
            if (!LodReducer.NativeReady(out string reason)) Assert.Ignore(reason);
        }

        static LodLevel[] Chain(LodSurface surface, int count, LodUv2Seams uv2 = LodUv2Seams.Keep)
        {
            var settings = LodChainSettings.Default(count);
            settings.features.uv2Seams = uv2;
            return LodChain.Run(surface, settings);
        }

        /// <summary>The error a level may show: its tolerance, or the allowance when it went past it for its ceiling.</summary>
        static float Allowed(LodLevel level) => level.tolerance * (level.overTolerance ? 2 : 1) * 1.05f + 1e-5f;

        [Test]
        public void BarrierLevelsReachTheirCeilingsWithinTheError()
        {
            var surface = LodTestShapes.Barrier();
            int source = surface.TriangleCount;
            var levels = Chain(surface, 2);
            Assert.That(levels[0].triangles, Is.LessThanOrEqualTo(Mathf.CeilToInt(source / 3f)), "LOD1 ≤ 1/3 (the old generator: 1564 → 1492)");
            Assert.That(levels[1].triangles <= Mathf.CeilToInt(source / 9f) || levels[1].noLighter || levels[1].limit != LodLimit.Ceiling,
                Is.True, "LOD2 ≤ 1/9, or the level says what holds it");
            foreach (var level in levels) AssertSurface(surface, level);
        }

        [Test]
        public void BoxReducesToTwelveTriangles()
        {
            var surface = LodTestShapes.Box();
            var levels = Chain(surface, 2);
            Assert.That(levels[0].triangles, Is.EqualTo(12));
            Assert.That(levels[0].error, Is.LessThan(1e-4f));
            Assert.That(levels[1].triangles, Is.EqualTo(12), "nothing lighter keeps a box a box");
            Assert.That(levels[1].noLighter, Is.True, "and the level says so");
        }

        /// <summary>A measure that finds every run too far: the first level is then looked for by its error alone, the source's faces the last resort.</summary>
        [Test]
        public void AFirstLevelNoRunComesNearEnoughForSaysTheCeilingItWasAskedFor()
        {
            var surface = LodTestShapes.Barrier();
            var elsewhere = LodTestShapes.Barrier();
            for (int v = 0; v < elsewhere.positions.Length; v++) elsewhere.positions[v] += Vector3.right * 10f;
            var settings = LodChainSettings.Default(1);
            var level = LodChain.Run(new LodFeatures(surface, settings.features), LodChain.Distance(elsewhere), settings)[0];
            Assert.That(level.unreduced, Is.True, "the source's own faces stand in");
            Assert.That(level.triangles, Is.EqualTo(surface.TriangleCount));
            Assert.That(level.ceiling, Is.EqualTo(Mathf.FloorToInt(surface.TriangleCount * settings.ratios[0])));
        }

        [Test]
        public void NormalNoiseBelowTheShapeAngleDoesNotHoldTheBox()
        {
            var levels = Chain(LodTestShapes.Box(out _, top: LodTestShapes.BoxTop.NormalNoise), 1);
            Assert.That(levels[0].triangles, Is.EqualTo(12));
        }

        [Test]
        public void TextureSeamIsKept()
        {
            var surface = LodTestShapes.Box(out var half, top: LodTestShapes.BoxTop.TextureSeam);
            var level = Chain(surface, 1)[0];
            Assert.That(level.triangles, Is.GreaterThan(12), "the seam across the top stays");
            AssertNoTriangleCrossesTheSeam(surface, level, half);
            AssertSurface(surface, level);
        }

        [TestCase(true)]
        [TestCase(false)]
        public void LightmapSeamIsKeptOnlyWhenTheLightmapIsKept(bool keep)
        {
            var surface = LodTestShapes.Box(out var half, top: LodTestShapes.BoxTop.LightmapSeam);
            var level = Chain(surface, 1, keep ? LodUv2Seams.Keep : LodUv2Seams.Free)[0];
            if (keep)
            {
                Assert.That(level.triangles, Is.GreaterThan(12));
                AssertNoTriangleCrossesTheSeam(surface, level, half);
            }
            else Assert.That(level.triangles, Is.EqualTo(12), "Transfer rebuilds UV2: its seams hold nothing");
        }

        [Test]
        public void CylinderOutlineStaysWithinTheError()
        {
            var surface = LodTestShapes.Cylinder();
            var levels = Chain(surface, 2);
            var source = surface.AllTriangles();
            foreach (var level in levels)
            {
                float silhouette = LodMeasure.SilhouetteDeviation(surface.positions, source, level.mesh.Positions(surface), level.mesh.AllTriangles());
                // The raster's own pixel (1.1 m / 256) is the measure's resolution.
                Assert.That(silhouette, Is.LessThanOrEqualTo(Allowed(level) + 1.1f / 256 * 1.5f), $"LOD{level.lod}");
                AssertSurface(surface, level);
            }
        }

        [Test]
        public void SphereChainIsMonotone()
        {
            var surface = LodTestShapes.Sphere();
            var levels = Chain(surface, 3);
            int previous = surface.TriangleCount;
            foreach (var level in levels)
            {
                Assert.That(level.triangles, Is.LessThan(previous).Or.Matches<int>(_ => level.noLighter), $"LOD{level.lod}");
                Assert.That(level.triangles, Is.LessThanOrEqualTo(previous));
                AssertSurface(surface, level);
                previous = level.triangles;
            }
            Assert.That(levels[2].triangles, Is.LessThan(levels[0].triangles), "the far level is clearly lighter than the near one");
        }

        [Test]
        public void ChainWithOneErrorForEveryLevelNeverGetsHeavier()
        {
            // An error as a share of the diagonal is the same for every level: a level that used
            // its allowance must not be followed by a heavier one.
            foreach (var surface in new[] { LodTestShapes.Sphere(), LodTestShapes.Barrier(), LodTestShapes.Cylinder() })
            {
                var settings = LodChainSettings.Default(4);
                settings.diagonalError = .002f;
                var levels = LodChain.Run(surface, settings);
                int previous = surface.TriangleCount;
                foreach (var level in levels)
                {
                    Assert.That(level.triangles, Is.LessThanOrEqualTo(previous), $"LOD{level.lod}");
                    Assert.That(level.error, Is.LessThanOrEqualTo(Allowed(level)), $"LOD{level.lod}");
                    previous = level.triangles;
                }
            }
        }

        [Test]
        public void SameSourceGivesTheSameLevels()
        {
            var first = Chain(LodTestShapes.Barrier(), 2);
            var second = Chain(LodTestShapes.Barrier(), 2);
            for (int i = 0; i < first.Length; i++)
            {
                Assert.That(second[i].mesh.vertexSource, Is.EqualTo(first[i].mesh.vertexSource));
                Assert.That(second[i].mesh.AllTriangles(), Is.EqualTo(first[i].mesh.AllTriangles()));
                Assert.That(second[i].error, Is.EqualTo(first[i].error));
            }
        }

        [Test]
        public void EachLevelTakesAFewRunsAndTheBarrierIsQuick()
        {
            Chain(LodTestShapes.Barrier(), 2); // Warm the code paths.
            // The quickest of three: one run also counts what else the machine does meanwhile.
            LodLevel[] levels = null;
            long quickest = long.MaxValue;
            for (int i = 0; i < 3; i++)
            {
                var clock = Stopwatch.StartNew();
                levels = Chain(LodTestShapes.Barrier(), 2);
                quickest = System.Math.Min(quickest, clock.ElapsedMilliseconds);
            }
            // Six runs a level, three more for a level tried again without its shape edges, and for a
            // level above its ceiling one run per kind of hold let go, per pair and for all (3 kinds: 7).
            foreach (var level in levels)
                Assert.That(level.runs, Is.LessThanOrEqualTo(9 + (level.triangles > level.ceiling ? 7 : 0) +
                    (level.trianglesKeepingAll > 0 || level.triangles > level.ceiling * LodChain.Near ? 15 : 0)), $"LOD{level.lod}");
            Assert.That(quickest, Is.LessThan(200), "1.5k triangles, two levels");
        }

        [Test]
        public void HundredThousandTrianglesInSeconds()
        {
            var surface = LodTestShapes.Sphere(316, 160);
            Assume.That(surface.TriangleCount, Is.GreaterThan(95000));
            var clock = Stopwatch.StartNew();
            var levels = Chain(surface, 3);
            clock.Stop();
            // 2-3 s on .NET; the editor's Mono on the CI runner takes about 20 s. The bound catches a
            // run that went quadratic, not a slow machine.
            Assert.That(clock.Elapsed.TotalSeconds, Is.LessThan(60));
            Assert.That(levels[0].triangles, Is.LessThan(surface.TriangleCount / 3 + 1));
        }

        [Test]
        public void CancelStopsTheChain()
        {
            using (var cancel = new CancellationTokenSource())
            {
                cancel.Cancel();
                Assert.Throws<System.OperationCanceledException>(() =>
                    LodChain.Run(LodTestShapes.Barrier(), LodChainSettings.Default(2), cancel.Token));
            }
        }

        [Test]
        public void ToleranceFollowsTheScreen()
        {
            var settings = LodChainSettings.Default(3);
            settings.objectSize = 2;
            var tolerances = LodChain.Tolerances(LodTestShapes.Barrier(), settings);
            // One pixel of 1080 where the object fills half the screen: 2 m / 540.
            Assert.That(tolerances[0], Is.EqualTo(2f / 540).Within(1e-6f));
            Assert.That(tolerances[1], Is.EqualTo(2 * tolerances[0]).Within(1e-6f), "half the height, twice the error");
            Assert.That(tolerances[2], Is.GreaterThanOrEqualTo(tolerances[1]));
            settings.diagonalError = .01f;
            var surface = LodTestShapes.Box();
            Assert.That(LodChain.Tolerances(surface, settings)[0], Is.EqualTo(.01f * surface.Diagonal).Within(1e-6f));
        }

        /// <summary>The ridged plate's levels with a ceiling of six triangles each: only the ridge's shape edges hold them above it.</summary>
        static LodLevel[] RidgeChain(int freeFrom)
        {
            var surface = LodTestShapes.RidgedPlate();
            var settings = LodChainSettings.Default(4);
            settings.freeShapeEdgesFrom = freeFrom;
            for (int i = 0; i < settings.ratios.Length; i++) settings.ratios[i] = 6.5f / surface.TriangleCount;
            return LodChain.Run(surface, settings);
        }

        [Test]
        public void FarLevelLetsAShapeEdgeSmallerThanItsErrorGo()
        {
            var surface = LodTestShapes.RidgedPlate();
            var levels = RidgeChain(2);
            // The ridge is 5 mm high: one pixel is 3.7 mm at LOD2, 7.4 mm at LOD3.
            Assert.That(levels[1].shapeEdgesFreed, Is.False, "LOD2: the ridge is larger than the error");
            Assert.That(levels[1].limit, Is.EqualTo(LodLimit.ShapeEdge), "LOD2 says what holds it");
            Assert.That(levels[2].shapeEdgesFreed, Is.True, "LOD3: the ridge is within the error");
            Assert.That(levels[2].triangles, Is.LessThan(levels[1].triangles));
            Assert.That(levels[2].triangles, Is.LessThanOrEqualTo(levels[2].ceiling));
            foreach (var level in levels) AssertSurface(surface, level);
        }

        [Test]
        public void ShapeEdgesStayWhenFreeingIsOff()
        {
            foreach (var level in RidgeChain(0))
            {
                Assert.That(level.shapeEdgesFreed, Is.False, $"LOD{level.lod}");
                Assert.That(level.limit, Is.EqualTo(LodLimit.ShapeEdge), $"LOD{level.lod} says what holds it");
            }
        }

        [Test]
        public void LevelHeldBySeamsAfterItsShapeEdgesWentSaysSeams()
        {
            // The box's faces are texture islands: without its shape edges, its seams still hold it at 12.
            var levels = Chain(LodTestShapes.Box(), 3);
            Assert.That(levels[1].triangles, Is.EqualTo(12));
            Assert.That(levels[1].shapeEdgesFreed, Is.False);
            Assert.That(levels[1].limit, Is.EqualTo(LodLimit.Uv0Seam));
            Assert.That(LodReport.Note(levels[1]), Does.Contain("texture (UV0) seams"));
        }

        [Test]
        public void EdgesThatTakeNextToNothingAwayAreNotWhatHoldsALevel()
        {
            Assert.That(LodChain.Holds(2006, 1958, 1000), Is.False, "48 of 2,006 triangles");
            Assert.That(LodChain.Holds(2600, 1400, 1300), Is.True);
            Assert.That(LodChain.Holds(1050, 1000, 1000), Is.True, "without them the level reaches its limit");
            Assert.That(LodChain.Holds(12, 12, 4), Is.False);

            // All its edges and seams let go take 2 of the cylinder's 124 triangles: its round side holds it.
            var surface = LodTestShapes.Cylinder();
            var settings = LodChainSettings.Default(2);
            settings.ratios[0] = 1f / 4;
            settings.ratios[1] = 1f / 16;
            var held = LodChain.Run(surface, settings)[1];
            Assert.That(held.triangles, Is.GreaterThan(held.ceiling));
            Assert.That(held.limit, Is.EqualTo(LodLimit.Tolerance));
            Assert.That(held.trianglesWithoutHold, Is.EqualTo(0));
            Assert.That(LodReport.Short(held), Does.StartWith("Held by the surface"));

            settings.pixelError = 2;
            Assert.That(LodChain.Run(surface, settings)[1].triangles, Is.LessThan(held.triangles), "a larger pixel error lets it go lighter, as the tab says");
        }

        // The barrel's far level at two pixels: a try let its texture seams go for the ceiling and came out no lighter within the
        // error, so to name those seams would send the user to the texture islands. A larger pixel error is what helps.
        [Test]
        public void SeamsALevelWasTriedWithoutInVainAreNotWhatHoldsIt()
        {
            var surface = LodTestShapes.HoopedBarrel();
            foreach (float pixels in new[] { 1f, 2f })
            {
                var settings = LodChainSettings.Default(4);
                for (int i = 0; i < settings.ratios.Length; i++) settings.ratios[i] = Mathf.Pow(.3f, i + 1);
                settings.pixelError = pixels;
                foreach (var level in LodChain.Run(surface, settings))
                {
                    if (level.trianglesWithoutHold == 0) continue;
                    var named = Hold(level.limit);
                    foreach (var other in level.alsoHeldBy ?? new LodLimit[0]) named |= Hold(other);
                    Assert.That(named & ~level.refused, Is.Not.EqualTo(LodFeatures.Holds.None), $"LOD{level.lod} at {pixels} px names {named}, let go in vain");
                }
            }
        }

        // A plain box has no triangle to lose, with its texture seams or without them: they were let go in vain here too.
        [TestCase(1)]
        [TestCase(2)]
        public void SeamsWithNothingBehindThemAreNotWhatHoldsABox(int cells)
        {
            bool tried = false;
            foreach (var level in LodChain.Run(LodTestShapes.Box(cells), LodChainSettings.Default(3)))
            {
                if (level.refused == LodFeatures.Holds.None || level.trianglesWithoutHold > 0) continue;
                tried = true;
                Assert.AreEqual(LodLimit.Tolerance, level.limit, "LOD" + level.lod);
                Assert.IsNull(level.alsoHeldBy);
            }
            Assert.IsTrue(tried, "no level let its seams go in vain, or the test says nothing");
        }

        static LodFeatures.Holds Hold(LodLimit limit) => limit switch
        {
            LodLimit.ShapeEdge => LodFeatures.Holds.ShapeEdge,
            LodLimit.Uv0Seam => LodFeatures.Holds.Uv0Seam,
            LodLimit.Uv2Seam => LodFeatures.Holds.Uv2Seam,
            LodLimit.ColorSeam => LodFeatures.Holds.ColorSeam,
            LodLimit.MaterialBorder => LodFeatures.Holds.MaterialBorder,
            _ => LodFeatures.Holds.None,
        };

        [Test]
        public void ALevelThatStandsInSaysOnlyWhatHeldTheTry()
        {
            var before = new LodLevel { triangles = 2000, ceiling = 1000, limit = LodLimit.Uv0Seam, alsoHeldBy = new[] { LodLimit.Uv2Seam }, trianglesWithoutHold = 1400 };
            var surface = LodChain.Repeat(before, 500, new LodLevel { triangles = 2100, limit = LodLimit.Tolerance });
            Assert.That(surface.triangles, Is.EqualTo(2000));
            Assert.That(LodReport.Short(surface), Is.EqualTo("Held by the surface: fewer triangles would move it past the error."), "no seams of the level before");

            var seams = new LodLevel { triangles = 2100, limit = LodLimit.ColorSeam, trianglesWithoutHold = 900 };
            Assert.That(LodReport.Short(LodChain.Repeat(before, 500, seams)), Is.EqualTo("Held by vertex colour seams (without them about 900)."));
            seams.trianglesWithoutHold = 2050;
            Assert.That(LodReport.Short(LodChain.Repeat(before, 500, seams)), Is.EqualTo("Held by vertex colour seams."), "more than it has is no gain");
        }

        /// <summary>LOD1 of the sphere with small loose pieces at a ratio of 1/30: the pieces hold it far above until pruned.</summary>
        static LodLevel SmallPiecesLod1(bool reach)
        {
            var surface = LodTestShapes.SphereWithSmallPieces();
            var settings = LodChainSettings.Default(1);
            settings.ratios[0] = 1f / 30;
            settings.reachRatio = reach;
            return LodChain.Run(surface, settings)[0];
        }

        [Test]
        public void LevelFarAboveItsRatioLetsSmallPiecesGoAndSaysSo()
        {
            var kept = SmallPiecesLod1(false);
            Assert.That(kept.triangles, Is.GreaterThan(kept.ceiling * LodChain.Near), "keeping everything, LOD1 stands far above its ratio");
            Assert.That(kept.pruned, Is.False);
            Assert.That(kept.trianglesKeepingAll, Is.EqualTo(0));

            var reached = SmallPiecesLod1(true);
            Assert.That(reached.pruned, Is.True, "the small pieces went");
            Assert.That(reached.triangles, Is.LessThan(kept.triangles * .5f));
            Assert.That(reached.trianglesKeepingAll, Is.EqualTo(kept.triangles));
            Assert.That(reached.error, Is.LessThanOrEqualTo(Allowed(reached)));
            string note = LodReport.Note(reached);
            Assert.That(note, Does.Contain("small parts"));
            Assert.That(note, Does.Contain("keeping them it had"));
        }

        [Test]
        public void ReportSaysHowFarAboveItsLimitALevelStands()
        {
            var level = new LodLevel { triangles = 4362, ceiling = 263, error = .00858f, tolerance = .0194f, pixel = .00374f };
            string note = LodReport.Note(level);
            Assert.That(note, Does.StartWith("4"));
            Assert.That(note, Does.Contain("its limit of"));
            Assert.That(note, Does.Not.Contain(" of 263 tris"));
        }

        [Test]
        public void ReportWritesItsNumbersTheSameOnEveryComputer()
        {
            var level = new LodLevel
            {
                triangles = 4362, ceiling = 263, error = .00858f, tolerance = .0194f, pixel = .00374f,
                limit = LodLimit.ShapeEdge, trianglesWithoutHold = 1400
            };
            var before = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = new CultureInfo("ru-RU");   // a decimal comma, and a space between the thousands
                Assert.That(LodReport.Note(level), Does.StartWith("4,362 tris, 16.6× its limit of 263, error 8.58 mm (2.29 px, allowed 5.19 px)."));
                Assert.That(LodReport.Short(level), Does.EndWith("(without them about 1,400)."));
            }
            finally { CultureInfo.CurrentCulture = before; }
        }

        [Test]
        public void AWarningsReasonFitsOneShortSentence()
        {
            var fine = new LodLevel { triangles = 200, ceiling = 263 };
            Assert.That(LodReport.Short(fine), Is.Null, "a level as it was asked has nothing to say");

            var held = new LodLevel { triangles = 2600, ceiling = 1300, limit = LodLimit.Uv0Seam, trianglesWithoutHold = 1400 };
            Assert.That(LodReport.Short(held), Does.StartWith("Held by texture (UV0) seams (without them about 1"));

            var heavier = new LodLevel { triangles = 2600, ceiling = 1300, limit = LodLimit.Tolerance };
            Assert.That(LodReport.Short(heavier), Does.StartWith("Held by the surface"));

            var lightmap = new LodLevel { triangles = 1200, ceiling = 1300, released = LodFeatures.Holds.Uv2Seam };
            Assert.That(LodReport.LightmapSeamsLetGo(lightmap), Is.True);
            Assert.That(LodReport.Short(lightmap), Does.Contain("UV2 Transfer"));

            Assert.That(LodReport.Short(new LodLevel { triangles = 100, ceiling = 50, unreduced = true }), Does.Contain("source's faces"));
        }

        [Test]
        public void TangentIsTurnedSquareToTheLevelsNormalWithItsHandedness()
        {
            var normal = new Vector3(.3f, 1, 0).normalized;
            var tangent = LodMesh.Orthogonal(new Vector4(1, 0, 0, -1), normal);
            Assert.That(Vector3.Dot(new Vector3(tangent.x, tangent.y, tangent.z), normal), Is.EqualTo(0).Within(1e-5f));
            Assert.That(new Vector3(tangent.x, tangent.y, tangent.z).magnitude, Is.EqualTo(1).Within(1e-5f));
            Assert.That(tangent.w, Is.EqualTo(-1));
            Assert.That(tangent.x, Is.GreaterThan(.9f), "the nearest square direction");
            var along = LodMesh.Orthogonal(new Vector4(0, 1, 0, 1), Vector3.up);
            Assert.That(Vector3.Dot(new Vector3(along.x, along.y, along.z), Vector3.up), Is.EqualTo(0).Within(1e-5f));
        }

        static void AssertSurface(LodSurface surface, LodLevel level)
        {
            var positions = level.mesh.Positions(surface);
            var triangles = level.mesh.AllTriangles();
            float hausdorff = LodMeasure.Hausdorff(surface.positions, surface.AllTriangles(), positions, triangles);
            Assert.That(hausdorff, Is.LessThanOrEqualTo(Allowed(level)), $"LOD{level.lod}: Hausdorff within the error");
            Assert.That(level.error, Is.LessThanOrEqualTo(Allowed(level)), $"LOD{level.lod}: its own measure within the error");
            // meshoptimizer leaves a rare flattened triangle on a curved surface, with or without
            // moving the vertices (a 128-column sphere: 19 of 4570 before, 9 of 2928 moved).
            Assert.That(LodMeasure.CapShare(positions, triangles), Is.LessThanOrEqualTo(.01f), $"LOD{level.lod}: hardly any flattened triangles");
            Assert.That(level.triangles, Is.EqualTo(triangles.Length / 3));
        }

        /// <summary>No level triangle has vertices from both halves of the box's top (<paramref name="half"/>: 0, 1, or -1 off the top).</summary>
        static void AssertNoTriangleCrossesTheSeam(LodSurface surface, LodLevel level, int[] half)
        {
            var positions = level.mesh.Positions(surface);
            var source = level.mesh.vertexSource;
            var triangles = level.mesh.AllTriangles();
            for (int t = 0; t < triangles.Length; t += 3)
            {
                int left = 0, right = 0;
                for (int k = 0; k < 3; k++)
                {
                    int side = half[source[triangles[t + k]]];
                    if (side == 0) left++;
                    else if (side == 1) right++;
                }
                Assert.That(left == 0 || right == 0, Is.True, $"triangle {t / 3} at {positions[triangles[t]]} crosses the seam");
            }
        }
    }
}
