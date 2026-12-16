using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    /// <summary>Truth independence and invalid-review controls for the optional furniture experiment.</summary>
    public class FurnitureMetricExperimentTests
    {
        const int Atlas = FurnitureMetricExperiment.Atlas;

        [Test]
        public void ACommittedExperimentUsesItsActualHeadAndRejectsAStaleManifest()
        {
            string oldHead = Environment.GetEnvironmentVariable("MESHLAB_METRIC_PACKAGE_HEAD");
            string oldManifest = Environment.GetEnvironmentVariable("MESHLAB_METRIC_MANIFEST");
            string path = Path.GetTempFileName();
            try {
                string currentHead = new string('a', 40);
                Environment.SetEnvironmentVariable("MESHLAB_METRIC_PACKAGE_HEAD", currentHead);
                Environment.SetEnvironmentVariable("MESHLAB_METRIC_MANIFEST", path);
                var manifest = new FurnitureMetricExperiment.Manifest {
                    packageHead = currentHead, models = Array.Empty<FurnitureMetricExperiment.Model>()
                };
                File.WriteAllText(path, JsonUtility.ToJson(manifest));
                Assert.AreEqual(currentHead, FurnitureMetricExperiment.Head);
                Assert.AreEqual(currentHead, FurnitureMetricExperiment.LoadManifest().packageHead);

                manifest.packageHead = FurnitureMetricExperiment.BaselineHead;
                File.WriteAllText(path, JsonUtility.ToJson(manifest));
                Assert.Throws<InvalidDataException>(() => FurnitureMetricExperiment.LoadManifest());

                manifest.packageHead = currentHead;
                manifest.baselineHead = currentHead;
                File.WriteAllText(path, JsonUtility.ToJson(manifest));
                Assert.Throws<InvalidDataException>(() => FurnitureMetricExperiment.LoadManifest());
            }
            finally {
                Environment.SetEnvironmentVariable("MESHLAB_METRIC_PACKAGE_HEAD", oldHead);
                Environment.SetEnvironmentVariable("MESHLAB_METRIC_MANIFEST", oldManifest);
                File.Delete(path);
            }
        }

        [TestCase(null)]
        [TestCase("f818aac")]
        [TestCase("zzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzz")]
        public void MissingOrInvalidCheckoutHeadCannotLabelACapture(string head)
        {
            string previous = Environment.GetEnvironmentVariable("MESHLAB_METRIC_PACKAGE_HEAD");
            try {
                Environment.SetEnvironmentVariable("MESHLAB_METRIC_PACKAGE_HEAD", head);
                Assert.Throws<InvalidDataException>(() => { _ = FurnitureMetricExperiment.Head; });
            }
            finally { Environment.SetEnvironmentVariable("MESHLAB_METRIC_PACKAGE_HEAD", previous); }
        }

        static SyntheticLodReference.Case ManualTriangle()
        {
            var source = new LodSurface(new[] { Vector3.zero, Vector3.right, Vector3.up }, new[] { new[] { 0, 1, 2 } },
                new[] { Vector3.forward, Vector3.forward, Vector3.forward },
                new[] { Vector2.zero, Vector2.right, Vector2.up },
                new[] { new Vector2(.125f, .125f), new Vector2(.625f, .125f), new Vector2(.125f, .625f) });
            // A different topology with an authored interior vertex; index 3 cannot be a
            // donor index in the three-vertex source. Its UV0 is independently authored.
            var target = new LodSurface(new[] { Vector3.zero, Vector3.right, Vector3.up, new Vector3(.25f, .25f, 0) },
                new[] { new[] { 0, 1, 3, 1, 2, 3, 2, 0, 3 } },
                new[] { Vector3.forward, Vector3.forward, Vector3.forward, Vector3.forward },
                new[] { new Vector2(.75f, -.2f), new Vector2(.1f, .3f), new Vector2(.9f, .8f), new Vector2(.4f, .5f) },
                new[] { new Vector2(.125f, .125f), new Vector2(.625f, .125f), new Vector2(.125f, .625f), new Vector2(.25f, .25f) });
            return FurnitureMetricExperiment.AuthoredCase(source, target, "authored-manual_LOD1");
        }

        [Test]
        public void ManualTruthUsesItsAuthoredVerticesWithAnUnrelatedTopology()
        {
            var target = ManualTriangle();
            Assert.Greater(target.positions.Length, target.source.positions.Length);
            var truth = SyntheticLodReference.Measure(target, (Vector2[])target.reference.Clone(), Atlas, Atlas);
            Assert.AreEqual(3, truth.aligned);
            Assert.AreEqual(0, truth.splitReference + truth.foldedReference + truth.wrongRegion);

            var bad = (Vector2[])target.reference.Clone();
            for (int v = 0; v < bad.Length; v++) bad[v] += new Vector2(2f / Atlas, 0);
            truth = SyntheticLodReference.Measure(target, bad, Atlas, Atlas);
            Assert.AreEqual(3, truth.wrongRegion);
            Assert.That(truth.texels, Is.All.EqualTo(2f));
        }

        [Test]
        public void ManualTruthDoesNotBecomeTheCandidatesNearestSurfaceAnswer()
        {
            var target = ManualTriangle();
            // Deliberately make every geometric match unavailable. The frozen reference
            // must remain the same independent answer, instead of adopting this alarm.
            for (int v = 0; v < target.source.positions.Length; v++) target.source.positions[v] += Vector3.forward * 10;
            var split = SyntheticLodReference.LodMatchSplit(target, target.reference, Atlas, Atlas);
            Assert.That(split.texels, Is.All.EqualTo(float.PositiveInfinity));
            var truth = SyntheticLodReference.Measure(target, target.reference, Atlas, Atlas);
            Assert.AreEqual(3, truth.aligned);
            Assert.AreEqual(0, truth.wrongRegion);
        }

        [Test]
        public void ManualUv0StressAndFaultsKeepTheFrozenReference()
        {
            var baseline = ManualTriangle();
            var reference = (Vector2[])baseline.reference.Clone();
            foreach (var variant in SyntheticLodStressCases.Variants(baseline)) {
                Assert.IsTrue(variant.independentReference, variant.scenario);
                var good = SyntheticLodReference.Measure(variant, variant.reference, Atlas, Atlas);
                Assert.AreEqual(variant.triangles.Length / 3, good.aligned, variant.scenario);
                var bad = SyntheticLodReferenceControls.Inject(variant, "offset-2-texel", Atlas, Atlas);
                var truth = SyntheticLodReference.Measure(variant, bad, Atlas, Atlas);
                Assert.Greater(truth.wrongRegion, 0, variant.scenario);
                Assert.AreEqual(0, truth.splitReference + truth.foldedReference, variant.scenario);
            }
            CollectionAssert.AreEqual(reference, baseline.reference);
        }

        [Test]
        public void ACollapsedManualReferenceIsExcludedRatherThanCalledClean()
        {
            var target = ManualTriangle();
            target.reference[3] = target.reference[0];
            var truth = SyntheticLodReference.Measure(target, target.reference, Atlas, Atlas);
            Assert.AreEqual(2, truth.foldedReference);
            Assert.AreEqual(1, truth.measured);
            Assert.AreEqual(1, truth.aligned);
        }

        [Test]
        public void AManualFaceTurnedOverInsideItsChartIsExcludedRatherThanCalledClean()
        {
            var target = ManualTriangle();
            // The interior vertex is drawn past the far edge: the face on that edge is turned
            // over and lies over its neighbours, which keep the chart's direction.
            target.reference[3] = new Vector2(.5f, .5f);
            var truth = SyntheticLodReference.Measure(target, target.reference, Atlas, Atlas);
            Assert.AreEqual(SyntheticLodReference.Truth.FoldedReference, truth.truth[1]);
            Assert.AreEqual(1, truth.foldedReference);
            Assert.AreEqual(2, truth.measured);
            Assert.AreEqual(2, truth.aligned);
        }

        [Test]
        public void AMirroredManualChartIsStillMeasured()
        {
            var target = ManualTriangle();
            for (int v = 0; v < target.reference.Length; v++) target.reference[v].x = 1 - target.reference[v].x;
            var truth = SyntheticLodReference.Measure(target, target.reference, Atlas, Atlas);
            Assert.AreEqual(0, truth.foldedReference + truth.splitReference);
            Assert.AreEqual(3, truth.aligned);
        }

        [Test]
        public void TheInventoryHasItsOwnOptIn()
        {
            string previous = Environment.GetEnvironmentVariable(FurnitureMetricExperiment.InventoryOutput);
            try {
                Environment.SetEnvironmentVariable(FurnitureMetricExperiment.InventoryOutput, null);
                Assert.IsFalse(FurnitureMetricExperiment.InventoryRequested);
                Environment.SetEnvironmentVariable(FurnitureMetricExperiment.InventoryOutput, " ");
                Assert.IsFalse(FurnitureMetricExperiment.InventoryRequested);
                Environment.SetEnvironmentVariable(FurnitureMetricExperiment.InventoryOutput, Path.Combine(Path.GetTempPath(), "review-manifest.json"));
                Assert.IsTrue(FurnitureMetricExperiment.InventoryRequested);
            }
            finally { Environment.SetEnvironmentVariable(FurnitureMetricExperiment.InventoryOutput, previous); }
        }

        [TestCase("missing")]
        [TestCase("constant")]
        [TestCase("nonfinite")]
        public void AnUnusableSourceAtlasCannotBecomeManualTruth(string defect)
        {
            var target = ManualTriangle();
            var source = target.source;
            var uv = (Vector2[])source.uv2.Clone();
            if (defect == "missing") uv = null;
            else if (defect == "constant") for (int i = 0; i < uv.Length; i++) uv[i] = Vector2.one;
            else uv[0].x = float.NaN;
            var unusable = new LodSurface(source.positions, source.submeshes, source.normals, source.uv0, uv);
            var manual = new LodSurface(target.positions, new[] { target.triangles }, target.normals, target.uv0, target.reference);
            Assert.Throws<InvalidDataException>(() => FurnitureMetricExperiment.AuthoredCase(unusable, manual, "invalid-reference"));
        }

        [Test]
        public void ACorrelatedUv0FaultIsWrongAndOverTheSlideLimit()
        {
            var source = SyntheticLodStressCases.Sources().First(s => s.name == "sheet").surface;
            var baseline = SyntheticLodReference.Identity(source, "correlated-control");
            var target = SyntheticLodStressCases.Variants(baseline).First(c => c.scenario == SyntheticLodStressCases.Offset);
            var frozen = (Vector2[])target.reference.Clone();
            var bad = FurnitureMetricExperiment.InjectFollowedSlide(target, Atlas, Atlas);
            var truth = SyntheticLodReference.Measure(target, bad, Atlas, Atlas);
            var split = SyntheticLodReference.LodMatchSplit(target, bad, Atlas, Atlas);
            Assert.AreEqual(target.triangles.Length / 3, truth.wrongRegion);
            for (int f = 0; f < truth.truth.Length; f++) {
                Assert.IsTrue(SyntheticLodReference.OverGapAllowance(split.texels[f], split.gapTexels[f]));
                // The whole fault is slide, far over what a slide may explain: the remainder keeps it raised.
                Assert.Greater(split.slideTexels[f], SyntheticLodReference.SlideExplainsAtMost * Atlas);
                Assert.IsTrue(SyntheticLodReference.OverGapAllowance(split.remainderTexels[f], split.gapTexels[f]));
            }
            CollectionAssert.AreEqual(frozen, target.reference);
        }

        static FurnitureMetricExperiment.Pair Reviewed() => new FurnitureMetricExperiment.Pair {
            sourceMesh = "Chair_LOD0", targetMesh = "Chair_LOD1", sourceMeshHash = new string('a', 64), targetMeshHash = new string('b', 64),
            reviewed = true, manualLod = true, reviewer = "fixture review"
        };

        [TestCase("unreviewed")]
        [TestCase("automatic-lod")]
        [TestCase("no-reviewer")]
        [TestCase("different-atlas-policy")]
        [TestCase("different-resolution")]
        [TestCase("source-hash")]
        [TestCase("target-hash")]
        public void UntrustedOrStaleManualReviewCannotProduceLabels(string change)
        {
            var pair = Reviewed();
            string sourceHash = pair.sourceMeshHash, targetHash = pair.targetMeshHash;
            switch (change) {
                case "unreviewed": pair.reviewed = false; break;
                case "automatic-lod": pair.manualLod = false; break;
                case "no-reviewer": pair.reviewer = " "; break;
                case "different-atlas-policy": pair.truthPolicy = "nearest-surface"; break;
                case "different-resolution": pair.atlasSide = 1024; break;
                case "source-hash": sourceHash = new string('c', 64); break;
                case "target-hash": targetHash = new string('c', 64); break;
            }
            Assert.Throws<InvalidDataException>(() => FurnitureMetricExperiment.ValidateReview(pair, sourceHash, targetHash));
        }

        [Test]
        public void VerifiedManualReviewIsAcceptedAndFileHashStillBindsItsTags()
        {
            var pair = Reviewed();
            Assert.DoesNotThrow(() => FurnitureMetricExperiment.ValidateReview(pair, pair.sourceMeshHash, pair.targetMeshHash));
            var model = new FurnitureMetricExperiment.Model { model = "furniture/Chair.fbx", modelHash = new string('d', 64), thinPanel = true };
            var manifest = new FurnitureMetricExperiment.Manifest { models = new[] { model } };
            Assert.AreSame(model, FurnitureMetricExperiment.FindModel(manifest, model.model, model.modelHash));
            Assert.Throws<InvalidDataException>(() => FurnitureMetricExperiment.FindModel(manifest, model.model, new string('e', 64)));
        }

        [Test]
        public void ChangedImportedUv2InvalidatesTheReviewedMeshHash()
        {
            var target = ManualTriangle();
            var mesh = new Mesh {
                name = "manual-fixture", vertices = target.positions, normals = target.normals,
                uv = target.uv0, uv2 = target.reference, triangles = target.triangles
            };
            try {
                string before = FurnitureMetricExperiment.MeshHash(mesh);
                var pair = Reviewed(); pair.targetMeshHash = before;
                var changed = (Vector2[])target.reference.Clone(); changed[0].x += .01f; mesh.uv2 = changed;
                string after = FurnitureMetricExperiment.MeshHash(mesh);
                Assert.AreNotEqual(before, after);
                Assert.Throws<InvalidDataException>(() => FurnitureMetricExperiment.ValidateReview(pair, pair.sourceMeshHash, after));
            }
            finally { UnityEngine.Object.DestroyImmediate(mesh); }
        }
    }
}
