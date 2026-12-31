using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace SashaRX.MeshLab.Tests
{
    public class DiagnosticsTabTests
    {
        // ── What the tab says ──

        [TestCase(24, 24, false, "24 of 24 runs")]
        [TestCase(3, 24, true, "stopped after 3 of 24 runs")]
        [TestCase(1, 1, false, "1 of 1 run")]
        public void ARunSaysHowFarItGot(int done, int asked, bool stopped, string words)
            => Assert.AreEqual(words, DiagnosticResults.Count(done, asked, "run", "runs", stopped));

        [Test]
        public void AResultKeepsTheFirstLineOfAReason()
        {
            Assert.AreEqual("It broke", DiagnosticResults.FirstLine("It broke\r\n  at Somewhere"));
            Assert.AreEqual("no reason given", DiagnosticResults.FirstLine(null));
        }

        static TransferCaseCapture.Manifest Capture(string status, params string[] pairs) => new TransferCaseCapture.Manifest
        {
            run = "Full Pipeline", status = status, createdUtc = "2026-01-02T03:04:05.0000000Z",
            pairs = pairs.Select(p => new TransferCaseCapture.Pair { status = p }).ToList(),
        };

        [Test]
        public void ACaptureOfTheModelIsToldFromACaptureOfARun()
        {
            var alone = Capture("complete");
            alone.run = TransferCaseCapture.ModelOnly;
            var model = TransferCaseCapture.Told(alone);
            Assert.AreEqual(UiState.Ok, model.state);
            StringAssert.Contains("cannot be replayed", model.words);
            var single = TransferCaseCapture.Told(Capture("complete"));
            Assert.AreEqual(UiState.Ok, single.state);
            StringAssert.Contains("no other LODs", single.words, "a run on a model of one LOD is a run");
            var run = TransferCaseCapture.Told(Capture("complete", "complete", "superseded", "failed"));
            Assert.AreEqual(UiState.Ok, run.state);
            StringAssert.Contains("1 of 2 transfers finished", run.words);
            Assert.AreEqual(UiState.Warning, TransferCaseCapture.Told(Capture("aborted", "pending")).state);
            Assert.AreEqual(UiState.Error, TransferCaseCapture.Told(Capture("capture-failed", "pending")).state);
        }

        [Test]
        public void OnlyACaptureWithAFinishedRunCanBeReplayed()
        {
            var last = new LastTransferCapture();
            last.Look("", null);
            Assert.AreEqual(LastTransferCapture.NoCapture, last.BlockedBy);
            Assert.IsNull(last.Words);

            var run = LastTransferCapture.Summarise(Capture("complete", "complete", "superseded", "failed"));
            Assert.AreEqual((1, 2), (run.finished, run.pairs));
            Assert.AreEqual(new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc), run.made);
            Assert.AreEqual(0, LastTransferCapture.Summarise(Capture("complete")).finished);
            Assert.IsNotNull(LastTransferCapture.Summarise((TransferCaseCapture.Manifest)null).error);
        }

        [Test]
        public void AManifestThatCannotBeReadSaysSo()
        {
            string path = Path.Combine(Path.GetTempPath(), "meshlab_capture_" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                Assert.IsNotNull(LastTransferCapture.Summarise(path).error, "a file that is gone");
                File.WriteAllText(path, "not a manifest");
                Assert.IsNotNull(LastTransferCapture.Summarise(path).error);
                File.WriteAllText(path, JsonUtility.ToJson(Capture("complete", "complete")));
                var read = LastTransferCapture.Summarise(path);
                Assert.IsNull(read.error);
                Assert.AreEqual(1, read.finished);
            }
            finally { File.Delete(path); }
        }

        [Test]
        public void AReplaySaysWhetherItCameOutAsCaptured()
        {
            TransferCaseReplay.PairReport Pair(bool same) => new TransferCaseReplay.PairReport { baselineEqual = same, repeatEqual = true };
            var same = new TransferCaseReplay.Report { complete = true, pairs = { Pair(true), Pair(true) } };
            Assert.AreEqual((UiState.Ok, "Replayed twice: 2 of 2 transfers gave the same UV2 as the capture."), TransferDiagnosticCommands.ReplayTold(same));
            var other = new TransferCaseReplay.Report { pairs = { Pair(true), Pair(false) } };
            Assert.AreEqual((UiState.Warning, "Replayed twice: only 1 of 2 transfers gave the same UV2 as the capture."), TransferDiagnosticCommands.ReplayTold(other));
        }

        [Test]
        public void AComparisonSaysWhenItWasStoppedOrFailed()
        {
            TransferBenchmark.Report Of(int done, bool complete, bool cancelled, string error = null) => new TransferBenchmark.Report
                { requestedCases = 4, completedCases = done, complete = complete, cancelled = cancelled, error = error };
            Assert.AreEqual((UiState.Ok, "Transfer methods compared: 4 of 4 cases."), TransferBenchmarkCommands.Told(Of(4, true, false)));
            Assert.AreEqual((UiState.Warning, "Transfer methods compared: stopped after 1 of 4 cases."), TransferBenchmarkCommands.Told(Of(1, false, true)));
            Assert.AreEqual(UiState.Warning, TransferBenchmarkCommands.Told(Of(4, false, false)).state);
            Assert.AreEqual(UiState.Error, TransferBenchmarkCommands.Told(Of(2, false, false, "It broke")).state);
        }

        [Test]
        public void ABenchmarkNamesTheShownModelsItLeftWithTheirImportSettingsOff()
        {
            Assert.IsEmpty(DiagnosticsTool.KeptOffWords(Array.Empty<string>()));
            Assert.AreEqual(" Crate.fbx is shown in Mesh Lab and keeps its import settings off: Put Import Settings Back in UV2 Transfer turns them on again.",
                DiagnosticsTool.KeptOffWords(new[] { "Assets/Props/Crate.fbx" }));
            StringAssert.StartsWith(" Crate.fbx, Lid.fbx are shown", DiagnosticsTool.KeptOffWords(new[] { "Assets/Crate.fbx", "Assets/Lid.fbx" }));
        }

        // ── The benchmark's own bench ──

        // The fields of the context that are the model shown, how it is shown, or what was worked out from it.
        static readonly string[] NotSettings =
        {
            nameof(UvToolContext.LodGroup), nameof(UvToolContext.SourceLodIndex), nameof(UvToolContext.MeshEntries),
            nameof(UvToolContext.IsolatedMeshGroup), nameof(UvToolContext.IsolatedMeshGroupKey), nameof(UvToolContext.PreviewUvChannel),
            nameof(UvToolContext.PreviewLod), "ShellColorKeyCacheDirty", nameof(UvToolContext.PostResetColoring),
            nameof(UvToolContext.HasRepack), nameof(UvToolContext.HasTransfer), nameof(UvToolContext.SourceFbxPath),
        };

        [Test]
        public void ABenchmarkTakesOverEverySettingOfTheWindow()
        {
            var fields = typeof(UvToolContext).GetFields(BindingFlags.Public | BindingFlags.Instance)
                .Where(f => !f.IsInitOnly && !NotSettings.Contains(f.Name)).ToList();
            var from = new UvToolContext();
            foreach (var field in fields)
            {
                object was = field.GetValue(from);
                switch (was)
                {
                    case bool on: field.SetValue(from, !on); break;
                    case int number: field.SetValue(from, number + 1); break;
                    case float number: field.SetValue(from, number + 1f); break;
                    case ResolutionMode mode: field.SetValue(from, mode == ResolutionMode.Manual ? ResolutionMode.AutoFromTexelDensity : ResolutionMode.Manual); break;
                    case UvTransferPipeline.PipelineSettings _:
                        field.SetValue(from, new UvTransferPipeline.PipelineSettings { savePath = "Assets/Elsewhere" });
                        break;
                    case null when field.FieldType != typeof(string) || IsModel(field): break;
                    default: if (!IsModel(field)) Assert.Fail(field.Name + " is a new field: a setting to copy (BenchmarkStage.CopySettings) or one of NotSettings"); break;
                }
            }
            var to = new UvToolContext();
            BenchmarkStage.CopySettings(from, to);
            foreach (var field in fields.Where(f => !IsModel(f)))
                Assert.AreEqual(field.GetValue(from), field.GetValue(to), field.Name + " reaches the benchmark");
        }

        [Test]
        public void ABenchmarkKeepsItsSettingsOnEveryModel()
        {
            var first = new GameObject("first");
            var second = new GameObject("second");
            var symmetry = SymmetrySplitShells.CurrentThresholdMode;
            string folder = Path.Combine(Path.GetTempPath(), "meshlab_stage_" + Guid.NewGuid().ToString("N"), "sweep_stage");
            var stage = new BenchmarkStage(new UvToolContext { AtlasResolution = 777, LodsShareLod0Lightmap = true }, SymmetrySplitShells.ThresholdMode.Adaptive);
            try
            {
                var context = stage.Host.Context;
                stage.Host.Bind(first.AddComponent<LODGroup>());
                Assert.IsTrue(context.LodsShareLod0Lightmap, "a model the benchmark comes to does not bring settings of its own");
                Assert.IsTrue(context.SettingsLent);
                var host = new Host { context = context };
                var matrix = new TestSuiteAsset.SweepMatrix
                    { atlasResolutions = new[] { 256 }, shellPaddingPxVariants = new[] { 2 }, arapIterationsVariants = new[] { 0 } };
                using (var cells = SweepRunner.Cells(host, matrix, folder, new SweepRunner.InFlight(), null))
                {
                    Assert.IsTrue(cells.MoveNext());
                    host.runs[0].SetResult(true);
                    RunOut(cells);
                }
                Assert.IsTrue(context.SettingsLent, "the benchmark has them until it is over");
                stage.Host.Bind(null);
                stage.Host.Bind(second.AddComponent<LODGroup>());
                Assert.IsTrue(context.LodsShareLod0Lightmap);
                Assert.AreEqual(777, context.AtlasResolution);
                Assert.AreEqual(0, context.SourceLodIndex);
            }
            finally
            {
                stage.Close();
                SymmetrySplitShells.CurrentThresholdMode = symmetry;
                Object.DestroyImmediate(first);
                Object.DestroyImmediate(second);
                if (Directory.Exists(Path.GetDirectoryName(folder))) Directory.Delete(Path.GetDirectoryName(folder), true);
            }
        }

        // The model without a LODGroup, found by the names of its fields.
        static bool IsModel(FieldInfo field) => field.Name.StartsWith("Standalone", StringComparison.Ordinal);

        // ── A benchmark's count ──

        sealed class InstantHost : IBenchmarkHost
        {
            internal string writes;
            public UvToolContext Context { get; } = new UvToolContext();
            public SymmetrySplitShells.ThresholdMode SymmetrySplitMode { get; set; }
            public void ResetWorkingCopies() { }
            public void Bind(LODGroup lodGroup) => Context.LodGroup = lodGroup;
            public Task<bool> RunPipelineAsync(string runLabel)
            {
                if (writes != null) NameLastCsv(writes);
                return Task.FromResult(writes != null);
            }
        }

        static void NameLastCsv(string path)
            => typeof(BenchmarkRecorder).GetProperty(nameof(BenchmarkRecorder.LastWrittenCsvPath)).SetValue(null, path);

        [TestCase(256, true, 1)]
        [TestCase(256, false, 0)]
        [TestCase(1, true, 0)]
        public void ABenchmarkCountsOnlyTheModelsThatGaveAResult(int resolution, bool writes, int counted)
        {
            string asset = "Assets/__MeshLabBench_" + Guid.NewGuid().ToString("N") + ".prefab";
            string folder = Path.Combine(Path.GetTempPath(), "meshlab_bench_" + Guid.NewGuid().ToString("N"));
            string lastCsv = BenchmarkRecorder.LastWrittenCsvPath;
            var symmetry = SymmetrySplitShells.CurrentThresholdMode;
            var model = new GameObject("model", typeof(LODGroup));
            var suite = ScriptableObject.CreateInstance<TestSuiteAsset>();
            try
            {
                suite.cases.Add(new TestSuiteAsset.TestCase { label = "model", fbxAsset = PrefabUtility.SaveAsPrefabAsset(model, asset) });
                suite.techniques = new TestSuiteAsset.BenchTechniques { legacyXatlasSweep = true, hierarchicalProbe = false, hierarchicalRepack = false, stageDSweep = false };
                suite.sweep = new TestSuiteAsset.SweepMatrix
                    { atlasResolutions = new[] { resolution }, shellPaddingPxVariants = new[] { 2 }, arapIterationsVariants = new[] { 0 } };
                if (resolution < 64) LogAssert.Expect(LogType.Error, new System.Text.RegularExpressions.Regex("atlas resolution"));
                Directory.CreateDirectory(folder);
                string csv = Path.Combine(folder, "cell.csv");
                File.WriteAllText(csv, "");
                int gave = -1;
                using (var cases = BenchmarkRunner.Cases(new InstantHost { writes = writes ? csv : null }, suite, n => gave = n, Path.Combine(folder, "bench")))
                    RunOut(cases);
                Assert.AreEqual(counted, gave);
            }
            finally
            {
                NameLastCsv(lastCsv);
                SymmetrySplitShells.CurrentThresholdMode = symmetry;
                Object.DestroyImmediate(model);
                Object.DestroyImmediate(suite);
                AssetDatabase.DeleteAsset(asset);
                if (Directory.Exists(folder)) Directory.Delete(folder, true);
            }
        }

        // ── The sweep behind another tab ──

        sealed class Host : ISweepHost
        {
            internal UvToolContext context;
            internal readonly List<TaskCompletionSource<bool>> runs = new List<TaskCompletionSource<bool>>();
            public UvToolContext Context => context;
            public SymmetrySplitShells.ThresholdMode SymmetrySplitMode { get; set; }
            public void ResetWorkingCopies() { }
            public Task<bool> RunPipelineAsync(string runLabel)
            {
                runs.Add(new TaskCompletionSource<bool>());
                return runs[runs.Count - 1].Task;
            }
        }

        static void RunOut(IEnumerator<float> steps)
        {
            while (steps.MoveNext()) System.Threading.Thread.Yield();
        }

        [Test]
        public void ASweepKeepsItsSettingsWhileAnotherTabLoadsTheModels()
        {
            string folder = Path.Combine(Path.GetTempPath(), "meshlab_sweep_" + Guid.NewGuid().ToString("N"), "sweep_test");
            var root = new GameObject("sweep");
            var symmetry = SymmetrySplitShells.CurrentThresholdMode;
            try
            {
                var context = new UvToolContext { LodGroup = root.AddComponent<LODGroup>(), AtlasResolution = 777, RepackPerMesh = true, SourceLodIndex = 1 };
                var host = new Host { context = context };
                var matrix = new TestSuiteAsset.SweepMatrix
                {
                    atlasResolutions = new[] { 256, 512 }, shellPaddingPxVariants = new[] { 2 }, arapIterationsVariants = new[] { 0 },
                };
                float coverage = context.TargetUvCoverage;
                context.CaptureNextTransfer = true;
                int gave = -1;
                using (var cells = SweepRunner.Cells(host, matrix, folder, new SweepRunner.InFlight(), n => gave = n))
                {
                    foreach (int resolution in matrix.atlasResolutions)
                    {
                        Assert.IsTrue(cells.MoveNext());
                        Assert.AreEqual(resolution, context.AtlasResolution);
                        // What UV2 Transfer does when it is opened on a model with settings of its own.
                        context.AtlasResolution = 4096;
                        context.RepackPerMesh = false;
                        context.TargetUvCoverage = .33f;
                        context.SourceLodIndex = 0;
                        Assert.IsTrue(cells.MoveNext());
                        Assert.AreEqual(resolution, context.AtlasResolution, "the cell in flight keeps its resolution");
                        Assert.IsTrue(context.RepackPerMesh);
                        Assert.AreEqual(coverage, context.TargetUvCoverage, "what the matrix does not name is the same in every cell");
                        Assert.IsTrue(context.SettingsLent);
                        Assert.IsFalse(context.CaptureNextTransfer, "the capture waits for the user's own run");
                        Assert.AreEqual(1, context.SourceLodIndex);
                        host.runs[host.runs.Count - 1].SetResult(true);
                        Assert.IsTrue(cells.MoveNext(), "the end of the cell is a step");
                    }
                    RunOut(cells);
                }
                Assert.IsTrue(File.Exists(Path.Combine(folder, "manifest.json")));
                Assert.IsTrue(File.Exists(Path.Combine(Path.GetDirectoryName(folder), "Archive", "sweep_test.zip")), "the sweep is over with its archive written");
                Assert.AreEqual(2, host.runs.Count);
                Assert.AreEqual(0, gave, "neither run wrote a result");
                Assert.AreEqual(777, context.AtlasResolution, "the settings come back");
                Assert.IsFalse(context.SettingsLent);
                Assert.IsTrue(context.CaptureNextTransfer);
            }
            finally
            {
                SymmetrySplitShells.CurrentThresholdMode = symmetry;
                Object.DestroyImmediate(root);
                if (Directory.Exists(Path.GetDirectoryName(folder))) Directory.Delete(Path.GetDirectoryName(folder), true);
            }
        }

        [Test]
        public void LeavingTheIdleTabLetsGoOfItsWorkflow()
        {
            var tool = new DiagnosticsTool();
            var field = typeof(DiagnosticsTool).GetField("workflow", BindingFlags.NonPublic | BindingFlags.Instance);
            tool.OnActivate(new UvToolContext(), new UvCanvasView());
            Assert.IsNotNull(field.GetValue(tool));
            tool.OnDeactivate();
            Assert.IsNull(field.GetValue(tool));
            tool.OnWindowClosing();
        }
    }
}
