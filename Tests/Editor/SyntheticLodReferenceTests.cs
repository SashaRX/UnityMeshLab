using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    /// <summary>
    /// The reference measure itself on hand-made sheets, then the whole run on the LOD
    /// generator's test shapes: LOD0 onto itself, and levels reduced from it.
    /// </summary>
    public class SyntheticLodReferenceTests
    {
        const int Atlas = 512;

        int iterations, fixes;
        bool cap;

        [SetUp]
        public void SetUp()
        {
            iterations = GroupedShellTransfer.LastTopologyIterations; fixes = GroupedShellTransfer.LastTopologyFixed;
            cap = GroupedShellTransfer.LastTopologyCapHit;
        }

        [TearDown]
        public void TearDown()
        {
            GroupedShellTransfer.LastTopologyIterations = iterations; GroupedShellTransfer.LastTopologyFixed = fixes;
            GroupedShellTransfer.LastTopologyCapHit = cap;
        }

        /// <summary>
        /// Two unit squares side by side in the plane, each a lightmap chart of its own
        /// (vertices 0-3 and 4-7, two triangles each). With <paramref name="apart"/> the first
        /// square's triangles share no vertex: its diagonal is doubled, UV2 and all.
        /// </summary>
        static LodSurface Sheet(bool apart = false)
        {
            var positions = new List<Vector3>(); var uv0 = new List<Vector2>(); var uv2 = new List<Vector2>();
            var normals = new List<Vector3>(); var triangles = new List<int>();
            for (int square = 0; square < 2; square++) {
                var chart = new Vector2(square * .5f, 0);
                int a = Corner(square, 0, 0, chart), b = Corner(square, 1, 0, chart), c = Corner(square, 1, 1, chart), d = Corner(square, 0, 1, chart);
                triangles.AddRange(new[] { a, b, c });
                if (apart && square == 0) { a = Corner(square, 0, 0, chart); c = Corner(square, 1, 1, chart); }
                triangles.AddRange(new[] { a, c, d });
            }
            return new LodSurface(positions.ToArray(), new[] { triangles.ToArray() }, normals.ToArray(), uv0.ToArray(), uv2.ToArray());

            int Corner(int square, int i, int j, Vector2 chart)
            {
                positions.Add(new Vector3(square + i, j, 0)); normals.Add(Vector3.back);
                uv0.Add(new Vector2((square + i) * .5f, j)); uv2.Add(chart + new Vector2(i, j) * .4f);
                return positions.Count - 1;
            }
        }

        [Test]
        public void TheReferenceItselfIsAlignedOnEveryFace()
        {
            var target = SyntheticLodReference.Identity(Sheet(), "sheet");
            var truth = SyntheticLodReference.Measure(target, target.reference, Atlas, Atlas);
            Assert.AreEqual(4, truth.measured);
            Assert.AreEqual(4, truth.aligned);
            Assert.AreEqual(0f, truth.worstTexels);
            Assert.That(truth.truth, Is.All.EqualTo(SyntheticLodReference.Truth.Aligned));
        }

        [Test]
        public void AFaceIsClassedByItsFarthestCornerInTexels()
        {
            var target = SyntheticLodReference.Identity(Sheet(), "sheet");
            var uv = (Vector2[])target.reference.Clone();
            // Vertex 1 is in the first face alone, vertex 3 in the second alone; the atlas is twice as wide as high.
            uv[1] += new Vector2(.5f / 512, 0);
            uv[3] += new Vector2(0, 2f / 256);
            var truth = SyntheticLodReference.Measure(target, uv, 512, 256);
            Assert.AreEqual(.5f, truth.texels[0], 1e-3f);
            Assert.AreEqual(2f, truth.texels[1], 1e-3f);
            Assert.AreEqual(SyntheticLodReference.Truth.Shifted, truth.truth[0]);
            Assert.AreEqual(SyntheticLodReference.Truth.WrongRegion, truth.truth[1]);
            Assert.AreEqual(SyntheticLodReference.Truth.Aligned, truth.truth[2]);
            Assert.AreEqual(SyntheticLodReference.Truth.Aligned, truth.truth[3]);
            Assert.AreEqual((2, 1, 1), (truth.aligned, truth.shifted, truth.wrongRegion));
            Assert.AreEqual(2f, truth.worstTexels, 1e-3f);
        }

        [Test]
        public void AUvThatIsNotANumberReadsTheWrongRegion()
        {
            var target = SyntheticLodReference.Identity(Sheet(), "sheet");
            var uv = (Vector2[])target.reference.Clone();
            uv[1] = new Vector2(float.NaN, 0);
            var truth = SyntheticLodReference.Measure(target, uv, Atlas, Atlas);
            Assert.AreEqual(SyntheticLodReference.Truth.WrongRegion, truth.truth[0]);
            Assert.AreEqual(SyntheticLodReference.NotFinite, truth.texels[0]);
            Assert.AreEqual(1, truth.notFinite);
            Assert.AreEqual(0f, truth.worstTexels, "The worst distance is over the faces that have one.");
        }

        [Test]
        public void AFaceAcrossTwoLightmapChartsHasNoReference()
        {
            var target = SyntheticLodReference.Identity(Sheet(), "sheet");
            target.triangles = new[] { 0, 1, 5 };
            var truth = SyntheticLodReference.Measure(target, target.reference, Atlas, Atlas);
            Assert.AreEqual(SyntheticLodReference.Truth.SplitReference, truth.truth[0]);
            Assert.AreEqual((0, 1), (truth.measured, truth.splitReference));
        }

        [Test]
        public void AFaceTurnedOverOrCollapsedInTheReferenceIsSetApart()
        {
            var target = SyntheticLodReference.Identity(Sheet(), "sheet");
            target.triangles = new[] { 0, 2, 1, 0, 1, 1, 0, 1, 2 };
            var truth = SyntheticLodReference.Measure(target, target.reference, Atlas, Atlas);
            Assert.AreEqual(SyntheticLodReference.Truth.FoldedReference, truth.truth[0]);
            Assert.AreEqual(SyntheticLodReference.Truth.FoldedReference, truth.truth[1]);
            Assert.AreEqual(SyntheticLodReference.Truth.Aligned, truth.truth[2]);
            Assert.AreEqual((1, 2), (truth.measured, truth.foldedReference));
        }

        [Test]
        public void VerticesAtOnePointWithOneUv2AreOneChart()
        {
            var sheet = Sheet(apart: true);
            var charts = SyntheticLodReference.Charts(sheet.positions, sheet.uv2, sheet.AllTriangles(), out var winding);
            var first = sheet.AllTriangles().Take(6).Select(v => charts[v]).Distinct().ToArray();
            var second = sheet.AllTriangles().Skip(6).Select(v => charts[v]).Distinct().ToArray();
            Assert.AreEqual(1, first.Length, "The doubled diagonal does not cut the chart.");
            Assert.AreEqual(1, second.Length);
            Assert.AreNotEqual(first[0], second[0], "The two squares stay two charts.");
            Assert.AreEqual(1, winding[first[0]]);

            var target = SyntheticLodReference.Identity(sheet, "sheet");
            Assert.AreEqual(4, SyntheticLodReference.Measure(target, target.reference, Atlas, Atlas).measured);
        }

        [Test]
        public void ChecksAreCountedAgainstTheTruth()
        {
            var truth = new SyntheticLodReference.FaceTruth {
                truth = new[] {
                    SyntheticLodReference.Truth.WrongRegion, SyntheticLodReference.Truth.WrongRegion, SyntheticLodReference.Truth.Shifted,
                    SyntheticLodReference.Truth.Aligned, SyntheticLodReference.Truth.Aligned, SyntheticLodReference.Truth.SplitReference },
                texels = new float[6], measured = 5, aligned = 2, shifted = 1, wrongRegion = 2, splitReference = 1
            };
            var checks = new List<(string, bool[])> {
                ("validator", new[] { true, false, false, true, false, true }),
                ("validator:Inverted", new[] { true, false, false, false, false, false }),
                ("candidate:nearer", new[] { false, true, true, false, false, false })
            };
            var row = new SyntheticLodReference.Row();
            SyntheticLodReference.Tally(row, truth, checks, perFace: true);
            Assert.AreEqual((1, 1, 1, 1), (row.wrongCaughtByAny, row.wrongMissedByAll, row.shiftedMissedByAll, row.alignedRaisedByAny),
                "A check the tool does not have yet catches nothing for it.");
            Assert.AreEqual((3, 1, 0, 1), (row.checks[0].raised, row.checks[0].onWrongRegion, row.checks[0].onShifted, row.checks[0].onAligned),
                "A raise on a face without a reference is counted as raised only.");
            Assert.IsTrue(row.checks[0].existing);
            Assert.IsFalse(row.checks[2].existing);
            Assert.AreEqual((2, 1, 1, 0), (row.checks[2].raised, row.checks[2].onWrongRegion, row.checks[2].onShifted, row.checks[2].onAligned));
            Assert.AreEqual(new[] { 3, 4, 4, 1, 0, 1 }, row.faceChecks);
            Assert.AreEqual(new[] { 2, 2, 1, 0, 0, 3 }, row.faceTruth);
            Assert.AreEqual(row.wrongRegion, row.wrongCaughtByAny + row.wrongMissedByAll);
        }

        [Test]
        public void TheLod0MatchReadsTheDistanceFromLod0sOwnUv2()
        {
            var target = SyntheticLodReference.Identity(Sheet(), "sheet");
            SyntheticLodReference.LodMatch(target, target.reference, Atlas, Atlas, out var share, out var texels);
            Assert.That(share, Is.All.LessThan(1e-5f));
            Assert.That(texels, Is.All.LessThan(1e-2f));

            // The first square's chart moved a tenth of the atlas to the side; the UV2 box is .9 by .4.
            var uv = (Vector2[])target.reference.Clone();
            for (int v = 0; v < 4; v++) uv[v] += new Vector2(.1f, 0);
            SyntheticLodReference.LodMatch(target, uv, Atlas, Atlas, out share, out texels);
            float diagonal = new Vector2(.9f, .4f).magnitude;
            Assert.AreEqual(.1f / diagonal, share[0], 1e-4f);
            Assert.AreEqual(51.2f, texels[1], 1e-2f);
            Assert.Less(share[2], 1e-5f);
            Assert.Greater(share[0], (float)SyntheticLodReference.LodMatchTolerance);
        }

        [Test]
        public void AFaceFarFromLod0HasNoLod0Match()
        {
            var target = SyntheticLodReference.Identity(Sheet(), "sheet");
            for (int v = 0; v < 4; v++) target.positions[v] += new Vector3(0, 0, 10);
            SyntheticLodReference.LodMatch(target, target.reference, Atlas, Atlas, out var share, out var texels);
            Assert.IsTrue(float.IsPositiveInfinity(share[0]) && float.IsPositiveInfinity(texels[1]));
            Assert.Less(share[2], 1e-5f);
        }

        [Test]
        public void TheGapAllowanceGrowsWithTheDistanceFromLod0()
        {
            // The sheet's lightmap is .4 of the atlas per unit: 204.8 texels per unit at 512.
            var target = SyntheticLodReference.Identity(Sheet(), "sheet");
            SyntheticLodReference.LodMatch(target, target.reference, Atlas, Atlas, out _, out _, out var gap);
            Assert.That(gap, Is.All.LessThan(1e-3f));

            // The first square floats .002 off LOD0 (the reach is 1 % of the diagonal, .022).
            for (int v = 0; v < 4; v++) target.positions[v] += new Vector3(0, 0, .002f);
            SyntheticLodReference.LodMatch(target, target.reference, Atlas, Atlas, out _, out var texels, out gap);
            Assert.AreEqual(.4096f, gap[0], 1e-3f);
            Assert.AreEqual(.4096f, gap[1], 1e-3f);
            Assert.Less(gap[2], 1e-3f);
            Assert.That(texels, Is.All.LessThan(1e-2f));
        }

        [Test]
        public void TheGapCandidateAllowsWhatTheGapExplainsAndNoMore()
        {
            var target = SyntheticLodReference.Identity(Sheet(), "sheet");
            for (int v = 0; v < 4; v++) target.positions[v] += new Vector3(0, 0, .002f);

            // 1.5 texels off: over one texel, under 1 + 2 * .41 on the floating square.
            var uv = (Vector2[])target.reference.Clone();
            for (int v = 0; v < 8; v++) uv[v] += new Vector2(1.5f / Atlas, 0);
            SyntheticLodReference.LodMatch(target, uv, Atlas, Atlas, out _, out var texels, out var gap);
            Assert.AreEqual(1.5f, texels[0], 1e-2f);
            Assert.Greater(texels[0], SyntheticLodReference.WrongRegionTexels);
            Assert.IsFalse(SyntheticLodReference.OverGapAllowance(texels[0], gap[0]));
            // The square that lies on LOD0 has no allowance: the same 1.5 texels is raised.
            Assert.IsTrue(SyntheticLodReference.OverGapAllowance(texels[2], gap[2]));

            // 3 texels off is past the allowance too.
            for (int v = 0; v < 4; v++) uv[v] += new Vector2(1.5f / Atlas, 0);
            SyntheticLodReference.LodMatch(target, uv, Atlas, Atlas, out _, out texels, out gap);
            Assert.IsTrue(SyntheticLodReference.OverGapAllowance(texels[0], gap[0]));
        }

        [Test]
        public void TheGapCandidateRaisesAFaceWithNoLod0InReach()
        {
            var target = SyntheticLodReference.Identity(Sheet(), "sheet");
            for (int v = 0; v < 4; v++) target.positions[v] += new Vector3(0, 0, 10);
            SyntheticLodReference.LodMatch(target, target.reference, Atlas, Atlas, out _, out var texels, out var gap);
            Assert.AreEqual(0f, gap[0]);
            Assert.IsTrue(SyntheticLodReference.OverGapAllowance(texels[0], gap[0]));
            Assert.IsFalse(SyntheticLodReference.OverGapAllowance(texels[2], gap[2]));
            Assert.IsTrue(SyntheticLodReference.OverGapAllowance(float.NaN, 0));
        }

        /// <summary>
        /// The sheet and a second sheet in the same place that faces the other way, as the two
        /// sides of a thin board do: the same positions, the winding and the normals turned,
        /// the lightmap charts half an atlas up.
        /// </summary>
        static LodSurface BackToBack(float scale)
        {
            var front = Sheet();
            int count = front.positions.Length;
            var positions = new Vector3[count * 2]; var normals = new Vector3[count * 2];
            var uv0 = new Vector2[count * 2]; var uv2 = new Vector2[count * 2];
            for (int v = 0; v < count; v++) {
                positions[v] = positions[count + v] = front.positions[v] * scale;
                normals[v] = Vector3.back; normals[count + v] = Vector3.forward;
                uv0[v] = uv0[count + v] = front.uv0[v];
                uv2[v] = front.uv2[v]; uv2[count + v] = front.uv2[v] + new Vector2(0, .5f);
            }
            var triangles = front.AllTriangles();
            var all = new int[triangles.Length * 2];
            for (int i = 0; i < triangles.Length; i += 3) {
                all[i] = triangles[i]; all[i + 1] = triangles[i + 1]; all[i + 2] = triangles[i + 2];
                all[triangles.Length + i] = triangles[i] + count; all[triangles.Length + i + 1] = triangles[i + 2] + count;
                all[triangles.Length + i + 2] = triangles[i + 1] + count;
            }
            return new LodSurface(positions, new[] { all }, normals, uv0, uv2);
        }

        /// <summary>
        /// Two sides of one board lie in one place: the nearest LOD0 point is on either, and
        /// only the side that faces the same way has the face's own UV2. The second size is a
        /// board whose faces are too small for a float normal to survive normalizing.
        /// </summary>
        [TestCase(1f)]
        [TestCase(1e-4f)]
        public void TheFacingMatchReadsTheSideThatFacesTheSameWay(float scale)
        {
            var target = SyntheticLodReference.Identity(BackToBack(scale), "board");
            var split = SyntheticLodReference.LodMatchSplit(target, target.reference, Atlas, Atlas);
            Assert.AreEqual(8, split.texels.Length);
            Assert.That(split.texels, Is.All.LessThan(1e-2f));
            Assert.That(split.remainderTexels, Is.All.LessThan(1e-2f));
            Assert.That(split.slideTexels, Is.All.LessThan(1e-2f));

            // The front side given the back side's UV2 is half an atlas off, on every face of it.
            var uv = (Vector2[])target.reference.Clone();
            for (int v = 0; v < 8; v++) uv[v] = target.reference[v + 8];
            split = SyntheticLodReference.LodMatchSplit(target, uv, Atlas, Atlas);
            for (int f = 0; f < 4; f++) {
                Assert.AreEqual(Atlas * .5f, split.texels[f], 1e-1f);
                Assert.AreEqual(Atlas * .5f, split.remainderTexels[f], 1e-1f);
            }
        }

        [Test]
        public void ATextureStepIsReadInLightmapTexelsThroughTheLod0Triangle()
        {
            // UV0 one unit wide and high over half the lightmap's width and a quarter of its height.
            Vector2 ta = Vector2.zero, tb = Vector2.right, tc = Vector2.up;
            Vector2 la = new Vector2(.1f, .1f), lb = new Vector2(.6f, .1f), lc = new Vector2(.1f, .35f);
            Assert.IsTrue(SyntheticLodReference.TextureSlide(ta, tb, tc, la, lb, lc, new Vector2(.3f, .5f), new Vector2(.2f, .3f), 512, 256,
                out double x, out double y));
            Assert.AreEqual(.1 * .5 * 512, x, 1e-3);
            Assert.AreEqual(.2 * .25 * 256, y, 1e-3);
            // The same step where the texture is mirrored in U runs the other way in the lightmap.
            Assert.IsTrue(SyntheticLodReference.TextureSlide(tb, ta, tc + Vector2.right, la, lb, lc, new Vector2(.3f, .5f), new Vector2(.2f, .3f), 512, 256,
                out x, out y));
            Assert.AreEqual(-.1 * .5 * 512, x, 1e-3);
            Assert.AreEqual(.2 * .25 * 256, y, 1e-3);
            // A LOD0 triangle without area in UV0 has no map to read a step through.
            Assert.IsFalse(SyntheticLodReference.TextureSlide(ta, tb, tb * 2, la, lb, lc, new Vector2(.3f, .5f), new Vector2(.2f, .3f), 512, 256, out x, out y));
            Assert.AreEqual(0, x);
            Assert.AreEqual(0, y);
            Assert.IsFalse(SyntheticLodReference.TextureSlide(ta, ta, ta, la, lb, lc, Vector2.one, Vector2.zero, 512, 256, out _, out _));
        }

        [Test]
        public void ALightmapThatMovedWithTheTextureHasASlideAndNoRemainder()
        {
            // On the sheet .0075 of UV0 across is .006 of the lightmap: 3.072 texels at 512,
            // under the 4 a slide may explain there.
            const float step = .006f * Atlas;
            var target = SyntheticLodReference.Identity(Sheet(), "sheet");
            var uv = (Vector2[])target.reference.Clone();
            for (int v = 0; v < 4; v++) { target.uv0[v] += new Vector2(.0075f, 0); uv[v] += new Vector2(.006f, 0); }
            var split = SyntheticLodReference.LodMatchSplit(target, uv, Atlas, Atlas);
            for (int f = 0; f < 2; f++) {
                Assert.AreEqual(step, split.texels[f], 1e-2f);
                Assert.AreEqual(step, split.slideTexels[f], 1e-2f);
                Assert.Less(split.remainderTexels[f], 1e-2f);
                Assert.IsTrue(SyntheticLodReference.OverGapAllowance(split.texels[f], split.gapTexels[f]));
                Assert.IsFalse(SyntheticLodReference.OverGapAllowance(split.remainderTexels[f], split.gapTexels[f]));
            }
            // The square whose texture stayed has neither.
            for (int f = 2; f < 4; f++) {
                Assert.Less(split.texels[f], 1e-2f);
                Assert.Less(split.slideTexels[f], 1e-2f);
            }

            // The texture moved and the lightmap stayed: a slide, and nothing off in the lightmap.
            split = SyntheticLodReference.LodMatchSplit(target, target.reference, Atlas, Atlas);
            Assert.AreEqual(step, split.slideTexels[0], 1e-2f);
            Assert.Less(split.texels[0], 1e-2f);
            Assert.Less(split.remainderTexels[0], 1e-2f);
        }

        [Test]
        public void ASlideExplainsNoMoreThanItsLimit()
        {
            // The lightmap followed a texture that moved .025 across: 10.24 texels at 512, over
            // the 4 texels a slide may explain there. What is over the limit stays a remainder.
            float limit = SyntheticLodReference.SlideExplainsAtMost * Atlas;
            Assert.AreEqual(4f, limit, 1e-4f);
            var target = SyntheticLodReference.Identity(Sheet(), "sheet");
            var uv = (Vector2[])target.reference.Clone();
            for (int v = 0; v < 4; v++) { target.uv0[v] += new Vector2(.025f, 0); uv[v] += new Vector2(.02f, 0); }
            var split = SyntheticLodReference.LodMatchSplit(target, uv, Atlas, Atlas);
            for (int f = 0; f < 2; f++) {
                Assert.AreEqual(.02f * Atlas, split.texels[f], 1e-2f);
                Assert.AreEqual(.02f * Atlas, split.slideTexels[f], 1e-2f);
                Assert.AreEqual(.02f * Atlas - limit, split.remainderTexels[f], 1e-2f);
                Assert.IsTrue(SyntheticLodReference.OverGapAllowance(split.remainderTexels[f], split.gapTexels[f]));
            }
        }

        [Test]
        public void ALightmapThatMovedAloneKeepsItsRemainder()
        {
            var target = SyntheticLodReference.Identity(Sheet(), "sheet");
            var uv = (Vector2[])target.reference.Clone();
            for (int v = 0; v < 4; v++) uv[v] += new Vector2(4f / Atlas, 0);
            var split = SyntheticLodReference.LodMatchSplit(target, uv, Atlas, Atlas);
            for (int f = 0; f < 2; f++) {
                Assert.AreEqual(4f, split.texels[f], 1e-2f);
                Assert.Less(split.slideTexels[f], 1e-2f);
                Assert.AreEqual(4f, split.remainderTexels[f], 1e-2f);
                Assert.IsTrue(SyntheticLodReference.OverGapAllowance(split.remainderTexels[f], split.gapTexels[f]));
            }

            // Half of it explained by the texture: the remainder is the other half.
            for (int v = 0; v < 4; v++) target.uv0[v] += new Vector2(.0025f, 0);
            split = SyntheticLodReference.LodMatchSplit(target, uv, Atlas, Atlas);
            Assert.AreEqual(4f, split.texels[0], 1e-2f);
            Assert.AreEqual(.002f * Atlas, split.slideTexels[0], 1e-2f);
            Assert.AreEqual(4f - .002f * Atlas, split.remainderTexels[0], 1e-2f);

            // A slide that points away from the mismatch explains none of it: the remainder is never more than the match.
            for (int v = 0; v < 4; v++) target.uv0[v] -= new Vector2(.0125f, 0);
            split = SyntheticLodReference.LodMatchSplit(target, uv, Atlas, Atlas);
            Assert.AreEqual(.008f * Atlas, split.slideTexels[0], 1e-2f);
            Assert.AreEqual(4f, split.remainderTexels[0], 1e-2f);
        }

        [Test]
        public void WithoutATextureTheRemainderIsTheMatch()
        {
            var target = SyntheticLodReference.Identity(Sheet(), "sheet");
            target.uv0 = null;
            var uv = (Vector2[])target.reference.Clone();
            for (int v = 0; v < 4; v++) uv[v] += new Vector2(3f / Atlas, 0);
            var split = SyntheticLodReference.LodMatchSplit(target, uv, Atlas, Atlas);
            Assert.AreEqual(3f, split.texels[0], 1e-2f);
            Assert.AreEqual(3f, split.remainderTexels[0], 1e-2f);
            Assert.AreEqual(0f, split.slideTexels[0]);
        }

        [Test]
        public void AFaceWithNoLod0InReachHasNoRemainderToAllow()
        {
            var target = SyntheticLodReference.Identity(Sheet(), "sheet");
            for (int v = 0; v < 4; v++) target.positions[v] += new Vector3(0, 0, 10);
            var split = SyntheticLodReference.LodMatchSplit(target, target.reference, Atlas, Atlas);
            Assert.IsTrue(float.IsPositiveInfinity(split.texels[0]));
            Assert.IsTrue(float.IsPositiveInfinity(split.remainderTexels[0]));
            Assert.AreEqual(0f, split.gapTexels[0]);
            Assert.AreEqual(0f, split.slideTexels[0]);
            Assert.IsTrue(SyntheticLodReference.OverGapAllowance(split.remainderTexels[0], split.gapTexels[0]));
            Assert.Less(split.texels[2], 1e-2f);
        }

        static int Raised(float[] texels, float[] gap)
        {
            int raised = 0;
            for (int f = 0; f < texels.Length; f++) if (SyntheticLodReference.OverGapAllowance(texels[f], gap[f])) raised++;
            return raised;
        }

        /// <summary>
        /// A wardrobe of butt-jointed boards with its own UV2, which is right on every face.
        /// Where a board's end lies on another board's side the nearest LOD0 point is on
        /// either board, so the plain match reads the neighbour's chart on some faces and
        /// raises them; the match at the nearest point that faces the same way raises none.
        /// </summary>
        [Test]
        public void TouchingBoardsRaiseThePlainMatchAndNotTheFacingOne()
        {
            var target = SyntheticLodReference.Identity(LodFurnitureShapes.Cabinet(.1f), "cabinet");
            SyntheticLodReference.LodMatch(target, target.reference, Atlas, Atlas, out _, out var texels, out var gap);
            var split = SyntheticLodReference.LodMatchSplit(target, target.reference, Atlas, Atlas);
            int plain = Raised(texels, gap);
            TestContext.WriteLine("faces " + texels.Length + ", plain match raises " + plain + ", facing match " + Raised(split.texels, split.gapTexels));
            Assert.Greater(plain, 0);
            Assert.AreEqual(0, Raised(split.texels, split.gapTexels));
            Assert.AreEqual(0, Raised(split.remainderTexels, split.gapTexels));
            Assert.That(split.slideTexels, Is.All.LessThan(1e-2f));
        }

        /// <summary>
        /// Levels reduced from a chair (a cushion, legs, a thin bent back), each with the UV2
        /// the harness holds to be right: LOD0's at every vertex. On the curved parts the
        /// texture of a level slides along the surface and the lightmap with it, and the match,
        /// plain or facing, raises a good share of these faces. The remainder raises fewer: the
        /// slide explains the rest, up to its limit. The counts are written to the test's output.
        /// </summary>
        [TestCase(false)]
        [TestCase(true)]
        public void TheRemainderAllowsWhatTheSlideOfAReducedLevelExplains(bool moved)
        {
            if (!LodReducer.NativeReady(out string reason)) Assert.Ignore(reason);
            var levels = SyntheticLodReference.Levels(LodFurnitureShapes.Chair(.04f), "chair", SyntheticLodReference.DefaultErrors, new List<string>(), moved);
            Assert.IsNotEmpty(levels, "No level came out lighter than LOD0.");
            int faces = 0, plain = 0, facing = 0, rest = 0;
            foreach (var level in levels) {
                SyntheticLodReference.LodMatch(level, level.reference, Atlas, Atlas, out _, out var texels, out var gap);
                var split = SyntheticLodReference.LodMatchSplit(level, level.reference, Atlas, Atlas);
                int levelPlain = Raised(texels, gap), levelFacing = Raised(split.texels, split.gapTexels), levelRest = Raised(split.remainderTexels, split.gapTexels);
                TestContext.WriteLine(level.name + ": faces " + texels.Length + ", plain match raises " + levelPlain + ", facing match " + levelFacing
                    + ", remainder " + levelRest);
                for (int f = 0; f < texels.Length; f++) Assert.LessOrEqual(split.remainderTexels[f], split.texels[f], level.name + ", face " + f);
                faces += texels.Length; plain += levelPlain; facing += levelFacing; rest += levelRest;
            }
            Assert.Greater(plain * 10, faces, "The plain match was to raise over a tenth of these faces.");
            Assert.Greater(facing * 10, faces, "Facing alone does not explain a slide.");
            // The slide limit gives back the faces of the chair whose slide is over 4 texels: in
            // Unity the remainder raised 157 against 429 of the plain match on kept levels (37 %)
            // and 215 against 887 on moved ones (24 %). Held under two fifths of the plain match.
            Assert.Less(rest * 5, plain * 2);
        }

        [Test]
        public void TexelDensityIsTexelsPerUnitOfLength()
        {
            double density = SyntheticLodReference.TexelDensity(Vector3.zero, Vector3.right, Vector3.up,
                Vector2.zero, new Vector2(.25f, 0), new Vector2(0, .25f), 512, 512);
            Assert.AreEqual(128, density, 1e-3);
            // A lightmap twice as wide as tall in texels: the root of 256 * 128.
            density = SyntheticLodReference.TexelDensity(Vector3.zero, Vector3.right, Vector3.up,
                Vector2.zero, new Vector2(.25f, 0), new Vector2(0, .25f), 1024, 512);
            Assert.AreEqual(System.Math.Sqrt(256 * 128), density, 1e-3);
            Assert.AreEqual(0, SyntheticLodReference.TexelDensity(Vector3.zero, Vector3.right, Vector3.right * 2,
                Vector2.zero, Vector2.right, Vector2.up, 512, 512));
        }

        static IEnumerable<TestCaseData> Shapes()
        {
            yield return new TestCaseData("barrier").SetName("Barrier");
            yield return new TestCaseData("box").SetName("Box");
            yield return new TestCaseData("cylinder").SetName("Cylinder");
            yield return new TestCaseData("sphere").SetName("Sphere");
            yield return new TestCaseData("pieces").SetName("SphereWithSmallPieces");
            yield return new TestCaseData("twins").SetName("TwoBoxesOnOneUv0");
        }

        /// <summary>
        /// Two boxes side by side that read one region of the texture (the same UV0, as two
        /// equal parts of one model often do) and have a half of the lightmap each. UV0 alone
        /// does not say which half a face belongs to.
        /// </summary>
        static LodSurface Twins()
        {
            var box = LodTestShapes.Box();
            int count = box.positions.Length;
            var positions = new Vector3[count * 2]; var normals = new Vector3[count * 2];
            var uv0 = new Vector2[count * 2]; var uv2 = new Vector2[count * 2];
            for (int v = 0; v < count; v++) {
                positions[v] = box.positions[v]; positions[count + v] = box.positions[v] + new Vector3(1.5f, 0, 0);
                normals[v] = normals[count + v] = box.normals[v];
                uv0[v] = uv0[count + v] = box.uv0[v];
                uv2[v] = new Vector2(box.uv2[v].x * .5f, box.uv2[v].y);
                uv2[count + v] = new Vector2(box.uv2[v].x * .5f + .5f, box.uv2[v].y);
            }
            var triangles = box.AllTriangles();
            var all = new int[triangles.Length * 2];
            for (int i = 0; i < triangles.Length; i++) { all[i] = triangles[i]; all[triangles.Length + i] = triangles[i] + count; }
            return new LodSurface(positions, new[] { all }, normals, uv0, uv2);
        }

        static LodSurface Shape(string name) => name switch {
            "barrier" => LodTestShapes.Barrier(),
            "box" => LodTestShapes.Box(),
            "cylinder" => LodTestShapes.Cylinder(),
            "pieces" => LodTestShapes.SphereWithSmallPieces(),
            "twins" => Twins(),
            _ => LodTestShapes.Sphere()
        };

        static void Consistent(SyntheticLodReference.Row row)
        {
            Assert.AreEqual(row.triangles, row.faces);
            Assert.AreEqual(row.faces, row.measured + row.splitReference + row.foldedReference, row.level);
            Assert.AreEqual(row.measured, row.aligned + row.shifted + row.wrongRegion, row.level);
            Assert.AreEqual(row.wrongRegion, row.wrongCaughtByAny + row.wrongMissedByAll, row.level);
        }

        /// <summary>
        /// The control: LOD0's UV2 transferred onto LOD0. There is no reduction to blame here:
        /// no face joins two charts, and on these shapes the transfer gives every face that has
        /// a reference its own UV2 back. A face off here is the transfer's or the measure's.
        /// </summary>
        [TestCaseSource(nameof(Shapes))]
        public void Lod0OntoItselfIsAligned(string shape)
        {
            var row = SyntheticLodReference.Run(SyntheticLodReference.Identity(Shape(shape), shape + " LOD0"), Atlas, Atlas);
            TestContext.WriteLine(SyntheticLodReference.Describe(row));
            Consistent(row);
            Assert.AreEqual(0, row.splitReference);
            Assert.AreEqual(row.measured, row.aligned, "Worst face: " + row.worstTexels + " texels.");
            // The candidate with a gap allowance is listed, is not one of the tool's checks, and raises no aligned face here.
            SyntheticLodReference.CheckTally gap = null;
            foreach (var check in row.checks) if (check.check == "candidate:lod0-match-1-texel-gap") gap = check;
            Assert.IsNotNull(gap);
            Assert.IsFalse(gap.existing);
            Assert.AreEqual(0, gap.onAligned);
            // So are the facing match and the remainder.
            foreach (string name in new[] { "candidate:lod0-match-facing-gap", "candidate:lod0-remainder-gap" }) {
                SyntheticLodReference.CheckTally candidate = null;
                foreach (var check in row.checks) if (check.check == name) candidate = check;
                Assert.IsNotNull(candidate, name);
                Assert.IsFalse(candidate.existing, name);
                Assert.AreEqual(0, candidate.onAligned, name);
            }
        }

        [Test]
        public void TheSplitIsWrittenPerFaceWhenAskedFor()
        {
            var target = SyntheticLodReference.Identity(Sheet(), "sheet");
            for (int v = 0; v < 4; v++) target.positions[v] += new Vector3(0, 0, 10);
            var row = SyntheticLodReference.RunControl(target, target.reference, Atlas, Atlas, "none", perFace: true);
            Assert.AreEqual(4, row.faceFacingTexels.Length);
            Assert.AreEqual(4, row.faceFacingGapTexels.Length);
            Assert.AreEqual(4, row.faceSlideTexels.Length);
            Assert.AreEqual(4, row.faceRemainderTexels.Length);
            // No LOD0 in reach is written as the number that stands for it, not as infinity (JSON has none).
            Assert.AreEqual(SyntheticLodReference.NotFinite, row.faceFacingTexels[0]);
            Assert.AreEqual(SyntheticLodReference.NotFinite, row.faceRemainderTexels[0]);
            Assert.Less(row.faceFacingTexels[2], 1e-2f);
            row = SyntheticLodReference.RunControl(target, target.reference, Atlas, Atlas, "none");
            Assert.IsNull(row.faceRemainderTexels);
        }

        /// <summary>
        /// Levels reduced from a test shape with their vertices kept in place: each is lighter
        /// than the one before, takes every vertex from LOD0, and keeps a reference on its faces
        /// while lightmap seams are kept. What each check raises on them is written to the
        /// test's output; how well the transfer does is not asserted here.
        /// </summary>
        [TestCaseSource(nameof(Shapes))]
        public void ReducedLevelsAreMeasuredAgainstLod0sUv2(string shape) => Reduced(shape, moved: false);

        /// <summary>
        /// The same levels as LOD Gen makes them by default, their kept vertices moved to hold
        /// the shape: the reference is still LOD0's UV2 at the vertex each one was.
        /// </summary>
        [TestCaseSource(nameof(Shapes))]
        public void LevelsWithMovedVerticesAreMeasuredAgainstTheUv2LodGenGives(string shape) => Reduced(shape, moved: true);

        static void Reduced(string shape, bool moved)
        {
            if (!LodReducer.NativeReady(out string reason)) Assert.Ignore(reason);
            var source = Shape(shape);
            var skipped = new List<string>();
            var levels = SyntheticLodReference.Levels(source, shape, SyntheticLodReference.DefaultErrors, skipped, moved);
            foreach (string line in skipped) TestContext.WriteLine("skipped " + line);
            Assert.IsNotEmpty(levels, "No level came out lighter than LOD0.");
            int before = source.TriangleCount;
            foreach (var level in levels) {
                Assert.Less(level.triangles.Length / 3, before, level.name);
                before = level.triangles.Length / 3;
                for (int v = 0; v < level.positions.Length; v++) {
                    if (!moved) Assert.AreEqual(source.positions[level.vertexSource[v]], level.positions[v], level.name + ": a kept vertex stays where it was.");
                    Assert.AreEqual(source.uv0[level.vertexSource[v]], level.uv0[v]);
                    Assert.AreEqual(source.uv2[level.vertexSource[v]], level.reference[v]);
                }
                var row = SyntheticLodReference.Run(level, Atlas, Atlas);
                TestContext.WriteLine(SyntheticLodReference.Describe(row));
                Consistent(row);
                Assert.AreEqual(moved ? SyntheticLodReference.Moved : SyntheticLodReference.Kept, row.profile);
                Assert.AreEqual(0, row.splitReference, level.name + ": with lightmap seams kept no face joins two charts.");
            }
        }
    }
}
