using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    /// <summary>Regression tests for fixture truth, provenance and actual indexed seam changes.</summary>
    public class SyntheticLodStressCasesTests
    {
        const int Atlas = 1024;

        static IEnumerable<TestCaseData> Sources()
        {
            foreach (var source in SyntheticLodStressCases.Sources()) yield return new TestCaseData(source.name);
        }

        static SyntheticLodReference.Case Baseline(string name)
        {
            var source = SyntheticLodStressCases.Sources().First(item => item.name == name);
            var target = SyntheticLodReference.Identity(source.surface, name);
            target.geometry = name;
            return target;
        }

        static Dictionary<string, SyntheticLodReference.Case> Variants(SyntheticLodReference.Case baseline)
            => SyntheticLodStressCases.Variants(baseline).ToDictionary(target => target.scenario);

        [TestCaseSource(nameof(Sources))]
        public void Uv0ChangesKeepEveryCornersIndependentReference(string name)
        {
            var baseline = Baseline(name);
            var positions = (Vector3[])baseline.positions.Clone();
            var triangles = (int[])baseline.triangles.Clone();
            var texture = (Vector2[])baseline.uv0.Clone();
            var reference = (Vector2[])baseline.reference.Clone();
            var sourceTexture = (Vector2[])baseline.source.uv0.Clone();
            var sourceReference = (Vector2[])baseline.source.uv2.Clone();

            foreach (var target in SyntheticLodStressCases.Variants(baseline)) {
                Assert.AreSame(baseline.source, target.source);
                Assert.AreNotSame(baseline.uv0, target.uv0);
                Assert.AreNotSame(baseline.reference, target.reference);
                Assert.AreNotSame(target.uv0, target.reference);
                Assert.AreNotSame(baseline.vertexSource, target.vertexSource);
                Assert.AreEqual(name, target.geometry);
                AssertCorners(baseline, target);
                Assert.IsTrue(CornerTextureChanged(baseline, target) || target.positions.Length != baseline.positions.Length,
                    target.scenario + " must change coordinates or the seam topology.");

                var truth = SyntheticLodReference.Measure(target, target.reference, Atlas, Atlas);
                Assert.AreEqual(baseline.triangles.Length / 3, truth.aligned, target.scenario);
                Assert.AreEqual(0, truth.splitReference + truth.foldedReference, target.scenario);

                // Deliberately edit the returned texture array: neither the oracle nor a later
                // variant/source may acquire the same edit through an aliased buffer.
                Vector2 expected = target.reference[0];
                target.uv0[0] += new Vector2(13, 17);
                Assert.AreEqual(expected, target.reference[0]);
                CollectionAssert.AreEqual(texture, baseline.uv0);
                CollectionAssert.AreEqual(reference, baseline.reference);
                CollectionAssert.AreEqual(positions, baseline.positions);
                CollectionAssert.AreEqual(triangles, baseline.triangles);
                CollectionAssert.AreEqual(sourceTexture, baseline.source.uv0);
                CollectionAssert.AreEqual(sourceReference, baseline.source.uv2);
            }
        }

        static void AssertCorners(SyntheticLodReference.Case baseline, SyntheticLodReference.Case target)
        {
            Assert.AreEqual(baseline.triangles.Length, target.triangles.Length, target.scenario);
            for (int c = 0; c < baseline.triangles.Length; c++) {
                int before = baseline.triangles[c], after = target.triangles[c];
                Assert.AreEqual(baseline.positions[before], target.positions[after], target.scenario + ": geometry corner " + c);
                Assert.AreEqual(baseline.reference[before], target.reference[after], target.scenario + ": reference corner " + c);
                if (baseline.normals != null) Assert.AreEqual(baseline.normals[before], target.normals[after]);
                // A seam weld may select another render vertex with the same position and
                // reference. Check donor meaning, not equality of two equivalent indices.
                int donor = target.vertexSource[after], previousDonor = baseline.vertexSource[before];
                Assert.AreEqual(baseline.source.positions[previousDonor], target.source.positions[donor]);
                Assert.AreEqual(baseline.source.uv2[previousDonor], target.source.uv2[donor]);
            }
        }

        static bool CornerTextureChanged(SyntheticLodReference.Case baseline, SyntheticLodReference.Case target)
        {
            for (int c = 0; c < baseline.triangles.Length; c++)
                if (!baseline.uv0[baseline.triangles[c]].Equals(target.uv0[target.triangles[c]])) return true;
            return false;
        }

        [Test]
        public void OffsetScaleAndShellMirrorAreIndependentOperations()
        {
            var baseline = Baseline("sheet");
            var variants = Variants(baseline);
            for (int v = 0; v < baseline.uv0.Length; v++) {
                Assert.AreEqual(baseline.uv0[v] + SyntheticLodStressCases.TextureOffset,
                    variants[SyntheticLodStressCases.Offset].uv0[v]);
                var delta = baseline.uv0[v] - SyntheticLodStressCases.TexturePivot;
                Assert.AreEqual(SyntheticLodStressCases.TexturePivot + new Vector2(delta.x * 1.75f, delta.y * .625f),
                    variants[SyntheticLodStressCases.Scale].uv0[v]);
            }
            var mirrored = variants[SyntheticLodStressCases.MirroredShells];
            Assert.Less(SignedArea(mirrored, 0), 0, "The first texture shell is mirrored.");
            Assert.Greater(SignedArea(mirrored, 2), 0, "The second texture shell is left alone.");
            CollectionAssert.AreEqual(baseline.reference, mirrored.reference);
        }

        static double SignedArea(SyntheticLodReference.Case target, int face)
        {
            Vector2 a = target.uv0[target.triangles[face * 3]], b = target.uv0[target.triangles[face * 3 + 1]], c = target.uv0[target.triangles[face * 3 + 2]];
            return ((double)b.x - a.x) * ((double)c.y - a.y) - ((double)b.y - a.y) * ((double)c.x - a.x);
        }

        [Test]
        public void AddedSeamsReallySeparateIndexedShellsAndRetainCornerDonors()
        {
            var baseline = Baseline("sheet");
            var split = Variants(baseline)[SyntheticLodStressCases.AddedSeams];
            Assert.AreEqual(2, UvShellExtractor.Extract(baseline.uv0, baseline.triangles).Count);
            Assert.AreEqual(4, UvShellExtractor.Extract(split.uv0, split.triangles).Count);
            Assert.AreEqual(baseline.triangles.Length, split.positions.Length);
            CollectionAssert.AreEqual(Enumerable.Range(0, split.positions.Length), split.triangles);
            for (int c = 0; c < split.triangles.Length; c++)
                Assert.AreEqual(baseline.vertexSource[baseline.triangles[c]], split.vertexSource[c]);
            AssertCorners(baseline, split);
        }

        [Test]
        public void RemovedAndMovedSeamsUseDifferentEdgesWhileKeepingTheSameLightmap()
        {
            var baseline = Baseline("uv0-seam-sheet");
            var variants = Variants(baseline);
            var joined = variants[SyntheticLodStressCases.RemovedSeams];
            var moved = variants[SyntheticLodStressCases.MovedSeams];
            Assert.AreEqual(2, UvShellExtractor.Extract(baseline.uv0, baseline.triangles).Count);
            Assert.AreEqual(1, UvShellExtractor.Extract(joined.uv0, joined.triangles).Count);
            Assert.AreEqual(2, UvShellExtractor.Extract(moved.uv0, moved.triangles).Count);
            Assert.AreEqual(12, baseline.positions.Length);
            Assert.AreEqual(9, joined.positions.Length);
            Assert.AreEqual(12, moved.positions.Length);

            // The bottom vertical edge is split only in the source; the left horizontal
            // edge is split only in the moved target. These are actual index changes.
            foreach (var point in new[] { new Vector3(.5f, 0, 0), new Vector3(.5f, .5f, 0) }) {
                Assert.AreNotEqual(IndexAt(baseline, 0, point), IndexAt(baseline, 5, point));
                Assert.AreEqual(IndexAt(joined, 0, point), IndexAt(joined, 5, point));
                Assert.AreEqual(IndexAt(moved, 0, point), IndexAt(moved, 5, point));
            }
            foreach (var point in new[] { new Vector3(0, .5f, 0), new Vector3(.5f, .5f, 0) }) {
                Assert.AreEqual(IndexAt(baseline, 1, point), IndexAt(baseline, 2, point));
                Assert.AreEqual(IndexAt(joined, 1, point), IndexAt(joined, 2, point));
                Assert.AreNotEqual(IndexAt(moved, 1, point), IndexAt(moved, 2, point));
                Assert.AreNotEqual(moved.uv0[IndexAt(moved, 1, point)], moved.uv0[IndexAt(moved, 2, point)]);
                Assert.AreEqual(moved.reference[IndexAt(moved, 1, point)], moved.reference[IndexAt(moved, 2, point)]);
            }
            AssertCorners(baseline, joined);
            AssertCorners(baseline, moved);
        }

        static int IndexAt(SyntheticLodReference.Case target, int face, Vector3 point)
        {
            for (int c = 0; c < 3; c++) {
                int index = target.triangles[face * 3 + c];
                if (target.positions[index].Equals(point)) return index;
            }
            throw new ArgumentException("The face does not contain " + point, nameof(point));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void SeamRemovalDoesNotMergeDifferentLightmapAnswersOrHardNormals(bool hardNormals)
        {
            var baseline = Baseline("uv0-seam-sheet");
            for (int v = 6; v < baseline.positions.Length; v++) {
                if (hardNormals) baseline.normals[v] = Vector3.back;
                else baseline.reference[v] += new Vector2(.125f, 0);
            }
            var variants = Variants(baseline);
            Assert.IsFalse(variants.ContainsKey(SyntheticLodStressCases.RemovedSeams));
            Assert.IsFalse(variants.ContainsKey(SyntheticLodStressCases.MovedSeams));
        }

        [Test]
        public void ASourceWithoutATextureSeamDoesNotProduceANoOpRemoval()
        {
            var variants = Variants(Baseline("sheet"));
            Assert.AreEqual(5, variants.Count);
            Assert.IsFalse(variants.ContainsKey(SyntheticLodStressCases.RemovedSeams));
            Assert.IsFalse(variants.ContainsKey(SyntheticLodStressCases.MovedSeams));
        }

        [Test]
        public void EditingAnEarlierVariantCannotChangeALaterVariant()
        {
            var baseline = Baseline("uv0-seam-sheet");
            var expected = Variants(baseline);
            foreach (var target in SyntheticLodStressCases.Variants(baseline)) {
                CollectionAssert.AreEqual(expected[target.scenario].uv0, target.uv0, target.scenario);
                CollectionAssert.AreEqual(expected[target.scenario].reference, target.reference, target.scenario);
                for (int v = 0; v < target.uv0.Length; v++) target.uv0[v] += new Vector2(19, 23);
            }
        }

        [Test]
        public void MirroredReferenceChartsRemainValidGroundTruth()
        {
            var baseline = Baseline("mirrored-reference");
            SyntheticLodReference.Charts(baseline.source.positions, baseline.source.uv2, baseline.sourceTriangles, out var winding);
            CollectionAssert.AreEquivalent(new sbyte[] { -1, 1 }, winding);
            var truth = SyntheticLodReference.Measure(baseline, baseline.reference, Atlas, Atlas);
            Assert.AreEqual(4, truth.aligned);
            Assert.AreEqual(0, truth.foldedReference + truth.splitReference);
        }

        [Test]
        public void ThinFacesHaveNonzeroGeometryAndAnIsotropicReference()
        {
            var baseline = Baseline("thin-strip");
            Assert.AreEqual(4096, (baseline.positions.Max(p => p.x) - baseline.positions.Min(p => p.x))
                / (baseline.positions.Max(p => p.y) - baseline.positions.Min(p => p.y)));
            for (int f = 0; f < baseline.triangles.Length / 3; f++) {
                var a = baseline.positions[baseline.triangles[f * 3]];
                var b = baseline.positions[baseline.triangles[f * 3 + 1]];
                var c = baseline.positions[baseline.triangles[f * 3 + 2]];
                Assert.Greater(Vector3.Cross(b - a, c - a).sqrMagnitude, 0);
            }
            var quality = TransferUvQuality.MeasureTriangles(baseline.positions, baseline.triangles, baseline.reference, Vector2.one, Matrix4x4.identity);
            Assert.AreEqual(0, quality.invalidFaces + quality.degenerateFaces);
            Assert.That(quality.faceAnisotropy, Is.All.InRange(.999f, 1.001f));
            var truth = SyntheticLodReference.Measure(baseline, baseline.reference, Atlas, Atlas);
            Assert.AreEqual(2, truth.aligned);
            Assert.AreEqual(0, truth.foldedReference + truth.splitReference);
        }

        [Test]
        public void VariantConstructionKeepsMovedPositionsAndLevelMetadata()
        {
            var baseline = Baseline("uv0-seam-sheet");
            baseline.profile = SyntheticLodReference.Moved;
            baseline.allowedError = .01f; baseline.reachedError = .008f;
            for (int v = 0; v < baseline.positions.Length; v++) {
                var p = baseline.positions[v];
                baseline.positions[v] = p + new Vector3(0, 0, .01f + p.x * .02f);
            }
            foreach (var target in SyntheticLodStressCases.Variants(baseline)) {
                Assert.AreEqual(SyntheticLodReference.Moved, target.profile);
                Assert.AreEqual(baseline.allowedError, target.allowedError);
                Assert.AreEqual(baseline.reachedError, target.reachedError);
                AssertCorners(baseline, target);
            }
        }

        [TestCaseSource(nameof(Sources))]
        public void VariantConstructionIsRepeatableAndTextureValuesDoNotDependOnTheOracle(string name)
        {
            var baseline = Baseline(name);
            var first = Variants(baseline);
            // Change the withheld answer by a constant, retaining only equality at shared
            // seams. The texture changes must still be exactly the same; the seam guard
            // may inspect reference equality but must never manufacture UV0 from UV2.
            for (int v = 0; v < baseline.reference.Length; v++) baseline.reference[v] += new Vector2(.0625f, .03125f);
            var second = Variants(baseline);
            CollectionAssert.AreEqual(first.Keys, second.Keys);
            foreach (string scenario in first.Keys) {
                CollectionAssert.AreEqual(first[scenario].positions, second[scenario].positions);
                CollectionAssert.AreEqual(first[scenario].triangles, second[scenario].triangles);
                CollectionAssert.AreEqual(first[scenario].uv0, second[scenario].uv0);
                CollectionAssert.AreEqual(first[scenario].vertexSource, second[scenario].vertexSource);
                Assert.AreEqual(first[scenario].name, second[scenario].name);
            }
        }
    }
}
