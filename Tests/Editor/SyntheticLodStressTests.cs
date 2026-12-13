using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    /// <summary>Detector calibration and end-to-end transfer measurements, never a transfer implementation.</summary>
    // No [NonParallelizable]: Unity's test framework ships NUnit 3.5, which has no such attribute (the
    // assembly would not compile in the editor), and runs EditMode tests one after another anyway.
    public class SyntheticLodStressTests
    {
        const int Atlas = 1024;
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

        static SyntheticLodReference.Case Sheet() => SyntheticLodReference.Identity(
            SyntheticLodStressCases.Sources().First(s => s.name == "sheet").surface, "sheet");

        static IEnumerable<TestCaseData> Thresholds()
        {
            foreach (int atlas in new[] { 512, 1024 }) {
                yield return new TestCaseData("offset-0.125-texel", .125f, SyntheticLodReference.Truth.Aligned, atlas);
                yield return new TestCaseData("offset-0.25-texel", .25f, SyntheticLodReference.Truth.Aligned, atlas);
                yield return new TestCaseData("offset-0.5-texel", .5f, SyntheticLodReference.Truth.Shifted, atlas);
                yield return new TestCaseData("offset-1-texel", 1f, SyntheticLodReference.Truth.Shifted, atlas);
                yield return new TestCaseData("offset-2-texel", 2f, SyntheticLodReference.Truth.WrongRegion, atlas);
            }
        }

        [TestCaseSource(nameof(Thresholds))]
        public void ControlledTexelOffsetsKeepTheirKnownTruth(string injection, float distance, object expected, int atlas)
        {
            var target = Sheet();
            var before = (Vector2[])target.reference.Clone();
            var uv = SyntheticLodReferenceControls.Inject(target, injection, atlas, atlas / 2);
            var truth = SyntheticLodReference.Measure(target, uv, atlas, atlas / 2);
            var charts = SyntheticLodReference.Charts(target.source.positions, target.source.uv2, target.sourceTriangles, out _);
            int selected = charts[target.vertexSource[target.triangles[0]]];
            for (int f = 0; f < truth.truth.Length; f++) {
                bool changed = charts[target.vertexSource[target.triangles[f * 3]]] == selected;
                Assert.AreEqual(changed ? (SyntheticLodReference.Truth)expected : SyntheticLodReference.Truth.Aligned, truth.truth[f]);
                Assert.AreEqual(changed ? distance : 0, truth.texels[f], 1e-5f);
            }
            CollectionAssert.AreEqual(before, target.reference);
            Assert.AreEqual(target.triangles.Length / 3, truth.measured);
        }

        [TestCase("mirror-chart", "validator:Inverted")]
        [TestCase("collapse-chart", "validator:ZeroArea")]
        [TestCase("out-of-bounds", "validator:OutOfBounds")]
        [TestCase("chart-overlap", "validator:Overlap")]
        public void KnownDefectsReachTheExistingValidator(string injection, string check)
        {
            var target = Sheet();
            var uv = SyntheticLodReferenceControls.Inject(target, injection, Atlas, Atlas);
            var row = SyntheticLodReference.RunControl(target, uv, Atlas, Atlas, injection, perFace: true);
            Assert.Greater(row.wrongRegion, 0);
            Assert.Greater(row.aligned, 0, "An untouched chart remains a simultaneous negative control.");
            Assert.Greater(row.checks.Single(c => c.check == check).onWrongRegion, 0, check);
            Assert.AreEqual("injected", row.sampleKind);
            Assert.IsFalse(row.diagnosticsAvailable);
            Assert.IsFalse(row.autoTuneAvailable);
            Assert.IsFalse(row.checks.Single(c => c.check == "shell-status").available);
            Assert.IsFalse(row.checks.Single(c => c.check == "validator:Stretched").available);
            Consistent(row);
        }

        [Test]
        public void ASharedCornerInjectionLabelsEveryAffectedFace()
        {
            var target = Sheet();
            int vertex = target.triangles[0];
            var uv = SyntheticLodReferenceControls.Inject(target, "single-corner-2-texel", Atlas, Atlas);
            var row = SyntheticLodReference.RunControl(target, uv, Atlas, Atlas, "single-corner-2-texel", perFace: true);
            int expected = 0;
            for (int f = 0; f < row.faces; f++) {
                bool incident = target.triangles[f * 3] == vertex || target.triangles[f * 3 + 1] == vertex || target.triangles[f * 3 + 2] == vertex;
                Assert.AreEqual(incident, row.faceInjected[f]);
                Assert.AreEqual(incident ? (int)SyntheticLodReference.Truth.WrongRegion : (int)SyntheticLodReference.Truth.Aligned, row.faceTruth[f]);
                if (incident) ++expected;
            }
            Assert.Greater(expected, 1, "This control must exercise a shared vertex.");
            Assert.AreEqual(expected, row.injectedFaces);
            Assert.AreEqual(expected, row.wrongRegion);
        }

        [Test]
        public void AnUnavailableCheckCannotInflateTheExistingUnion()
        {
            var truth = new SyntheticLodReference.FaceTruth {
                truth = new[] { SyntheticLodReference.Truth.WrongRegion, SyntheticLodReference.Truth.Aligned },
                texels = new[] { 2f, 0f }, measured = 2, wrongRegion = 1, aligned = 1
            };
            var row = new SyntheticLodReference.Row();
            SyntheticLodReference.Tally(row, truth, new[] {
                ("shell-status", new[] { true, true }), ("candidate:control", new[] { true, true })
            }, perFace: true, new HashSet<string> { "shell-status" });
            Assert.AreEqual(0, row.wrongCaughtByAny);
            Assert.AreEqual(1, row.wrongMissedByAll);
            Assert.AreEqual(0, row.alignedRaisedByAny);
            Assert.AreEqual(0, row.checks[0].raised);
            CollectionAssert.AreEqual(new[] { 2, 2 }, row.faceChecks);
        }

        [Test]
        public void ValidMirroredReferenceIsMeasuredAsAFalseAlarmForLocation()
        {
            var source = SyntheticLodStressCases.Sources().First(s => s.name == "mirrored-reference").surface;
            var target = SyntheticLodReference.Identity(source, "mirrored-reference");
            var row = SyntheticLodReference.RunControl(target, (Vector2[])target.reference.Clone(), Atlas, Atlas);
            Assert.AreEqual(row.faces, row.aligned);
            Assert.AreEqual(0, row.foldedReference);
            Assert.Greater(row.checks.Single(c => c.check == "validator:Inverted").onAligned, 0);
            Assert.AreEqual("reference", row.sampleKind);
        }

        /// <summary>
        /// Runs without the private corpus. Optional JSONL output is created once outside the
        /// project's Assets/Packages. A missing native reducer leaves an explicit skipped row;
        /// the analytic controls still run. A thrown case leaves no terminal complete row.
        /// </summary>
        [Test, Timeout(3600000)]
        public void MeasureStressMatrix()
        {
            using var writer = OpenCapture();
            int cases = 0;
            var models = new HashSet<string>();
            foreach (var (name, source) in SyntheticLodStressCases.Sources()) {
                var baseline = SyntheticLodReference.Identity(source, name);
                baseline.geometry = name;
                foreach (var target in WithBaseline(baseline)) MeasureTarget(target, name, allControls: true);
            }
            if (LodReducer.NativeReady(out string reason)) {
                foreach (var name in new[] { "box", "sphere" }) {
                    var source = name == "box" ? LodTestShapes.Box() : LodTestShapes.Sphere();
                    foreach (bool moved in new[] { false, true }) {
                        var skipped = new List<string>();
                        var levels = SyntheticLodReference.Levels(source, name, new[] { .01f, .02f }, skipped, moved);
                        Assert.IsNotEmpty(levels, name + ": expected a genuinely reduced level.");
                        foreach (var baseline in levels) {
                            baseline.geometry = name;
                            foreach (var target in WithBaseline(baseline)) MeasureTarget(target, name, allControls: false);
                        }
                        foreach (string line in skipped)
                            Write(new SyntheticLodReference.Row { status = "skipped", model = name, group = name, level = line });
                    }
                }
            }
            else {
                Write(new SyntheticLodReference.Row { status = "skipped", level = "reduced stress levels", error = reason });
                TestContext.WriteLine("Reduced stress levels not measured: " + reason);
            }
            Write(new SyntheticLodReference.Row { status = "complete", fileCount = models.Count, caseCount = cases, errorCount = 0 });
            TestContext.WriteLine($"Synthetic stress capture: {cases} measured rows (targets and their controls), {models.Count} sources.");

            void MeasureTarget(SyntheticLodReference.Case target, string model, bool allControls)
            {
                models.Add(model);
                var sourceUv0 = (Vector2[])target.source.uv0.Clone();
                var sourceUv2 = (Vector2[])target.source.uv2.Clone();
                var reference = (Vector2[])target.reference.Clone();
                var row = SyntheticLodReference.Run(target, Atlas, Atlas, perFace: true);
                Record(row, model);
                TestContext.WriteLine(SyntheticLodReference.Describe(row));
                IEnumerable<string> injections = allControls ? SyntheticLodReferenceControls.Names(target) : new[] { "none" };
                foreach (string injection in injections) {
                    var uv = SyntheticLodReferenceControls.Inject(target, injection, Atlas, Atlas);
                    var control = SyntheticLodReference.RunControl(target, uv, Atlas, Atlas, injection, perFace: true);
                    Record(control, model);
                    if (injection == "none") Assert.AreEqual(control.measured, control.aligned, target.name);
                }
                CollectionAssert.AreEqual(sourceUv0, target.source.uv0, "Source UV0 mutated.");
                CollectionAssert.AreEqual(sourceUv2, target.source.uv2, "Source UV2 mutated.");
                CollectionAssert.AreEqual(reference, target.reference, "Reference mutated.");
            }

            void Record(SyntheticLodReference.Row row, string model)
            {
                row.model = model; row.group = model;
                Consistent(row); ++cases; Write(row);
            }

            void Write(SyntheticLodReference.Row row) { writer?.WriteLine(JsonUtility.ToJson(row)); }
        }

        static IEnumerable<SyntheticLodReference.Case> WithBaseline(SyntheticLodReference.Case baseline)
        {
            yield return baseline;
            foreach (var variant in SyntheticLodStressCases.Variants(baseline)) yield return variant;
        }

        static StreamWriter OpenCapture()
        {
            string output = Environment.GetEnvironmentVariable("MESHLAB_SYNTHETIC_STRESS_OUTPUT");
            if (string.IsNullOrEmpty(output)) return null;
            output = Path.GetFullPath(output);
            string project = Path.GetDirectoryName(Application.dataPath);
            foreach (string forbidden in new[] { Application.dataPath, Path.Combine(project, "Packages") })
                Assert.IsFalse(output.StartsWith(Path.GetFullPath(forbidden) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
            Directory.CreateDirectory(Path.GetDirectoryName(output));
            return new StreamWriter(new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.Read)) { AutoFlush = true };
        }

        static void Consistent(SyntheticLodReference.Row row)
        {
            Assert.AreEqual(row.triangles, row.faces);
            Assert.AreEqual(row.faces, row.measured + row.splitReference + row.foldedReference);
            Assert.AreEqual(row.measured, row.aligned + row.shifted + row.wrongRegion);
            Assert.AreEqual(row.wrongRegion, row.wrongCaughtByAny + row.wrongMissedByAll);
            Assert.That(row.alignedRaisedByAny, Is.InRange(0, row.aligned));
        }
    }
}
