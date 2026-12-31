// DiagnosticsTool.cs — the Diagnostics tab: a UV2 run captured for the developer and replayed, the parameter sweep and
// the benchmark over a suite's models (run through the shared UV workflow library), reports on models, log filters.
// Shown only with Project Settings ▸ Mesh Lab ▸ Debug ▸ Show Debug UI; the production tabs stay clean.
//
// A sweep runs on the model shown and a benchmark on models of its own (BenchmarkStage). Both go on when the tab is
// left, as the work of every tab does. What the last capture, sweep or report came to stands under its buttons with
// the file it wrote (DiagnosticResults), whether it was started here or from the menu.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace SashaRX.MeshLab
{
    [MeshLabTool("diagnostics", MeshLabLibraries.Bench, MeshLabLibraries.Assets)]
    internal sealed class DiagnosticsTool : MeshLabTab, IUvToolDebugOnly, IUvToolSave
    {
        [Serializable]
        sealed class Preferences
        {
            public string suite = "";
        }

        const string NoModel = "Select a model in the Hierarchy.";
        const string NoLodGroup = "Select a model with a LOD group in the Hierarchy.";
        const string NoSuite = "Choose a test suite, or make one with New Suite.";
        const string NoValidSettings = "The suite has no valid settings to try.";
        // The page of a sweep's or a benchmark's folder that compares its runs.
        const string ResultPage = "index.html";

        UvTransferWorkflow workflow;
        UvCanvasView workflowCanvas;
        // The sweep in flight works on the shown model's meshes; a benchmark does not.
        bool sweeping, modelChanged;

        TestSuiteAsset suite;
        bool preferencesRead;
        readonly LastTransferCapture lastCapture = new LastTransferCapture();
        // What the two FBX metrics buttons would take, looked at when the selection changes.
        string hierarchyModel;
        int projectFbx;

        public override string ToolName => "Diagnostics";
        public override string ToolId => "diagnostics";
        public override int ToolOrder => 90;

        string IUvToolSave.SaveNote => "This tab changes nothing in the model. A save writes what the other tabs changed in it.";
        string IUvToolSave.SaveBlockedBy => null;

        // ── The tab shown, left and closed ──

        protected override void OnActivated()
        {
            if (!preferencesRead)
            {
                preferencesRead = true;
                string path = AssetDatabase.GUIDToAssetPath(LoadPreferences<Preferences>().suite);
                if (!string.IsNullOrEmpty(path)) suite = AssetDatabase.LoadAssetAtPath<TestSuiteAsset>(path);
            }
            DiagnosticResults.Changed -= Repaint;
            DiagnosticResults.Changed += Repaint;
            SelectionChanges(OnSelectionChanged, true);
            OnSelectionChanged();
            // A sweep that went on behind another tab still runs on it.
            if (workflow != null) return;
            workflowCanvas = new UvCanvasView();
            workflowCanvas.Init();
            workflow = new UvTransferWorkflow { RequestRepaint = Repaint };
            workflow.OnActivate(Context, workflowCanvas);
        }

        protected override void OnDeactivating()
        {
            StopListening();
            if (!Busy) ReleaseWorkflow();
            else WhenIdle(() => { if (!IsActive) ReleaseWorkflow(); });
        }

        protected override void OnClosing()
        {
            StopListening();
            WhenIdle(ReleaseWorkflow);
        }

        void StopListening()
        {
            DiagnosticResults.Changed -= Repaint;
            SelectionChanges(OnSelectionChanged, false);
        }

        // Selection.selectionChanged is a static delegate field, not an event: set from a static method.
        static void SelectionChanges(Action handler, bool on)
        {
            Selection.selectionChanged -= handler;
            if (on) Selection.selectionChanged += handler;
        }

        void ReleaseWorkflow()
        {
            workflow?.OnDeactivate();
            workflowCanvas?.Cleanup();
            workflow = null;
            workflowCanvas = null;
        }

        public override void OnRefresh()
        {
            if (!sweeping)
            {
                workflow?.OnRefresh();
                return;
            }
            // Its meshes are about to go: the runs left would be of another model.
            if (modelChanged) return;
            modelChanged = true;
            CancelJob();
            WhenIdle(() => workflow?.OnRefresh());
        }

        void OnSelectionChanged()
        {
            var group = Selection.activeGameObject ? Selection.activeGameObject.GetComponentInParent<LODGroup>() : null;
            hierarchyModel = group && !EditorUtility.IsPersistent(group) ? group.name : null;
            projectFbx = FbxMetricsExporter.SelectedFbx().Count;
            Repaint();
        }

        // ── Sidebar ──

        public override void OnDrawSidebar()
        {
            DebugUi.Banner();
            UiSection.Gap();
            UiSection.Draw("Transfer capture", DrawCapture,
                "A UV2 run written to files with everything that goes into it, so that the developer can run it again: send its folder with a report of a wrong result.");
            UiSection.Gap();
            UiSection.Draw("Sweep and benchmark", DrawBench,
                "The UV2 pipeline run with many settings or on many models, to compare. The UVs it makes are not saved into a model.");
            UiSection.Gap();
            UiSection.Draw("Reports", DrawReports, "Measurements of models written to files under BenchmarkReports.");
            UiSection.Gap();
            UiSection.Draw("Log", DebugUi.LogFilters, "What Mesh Lab writes to the Console.");
        }

        void DrawCapture()
        {
            bool recording = Context.DiagnosticCapture != null;
            // A manifest being written changes with every mesh: it is read once the run is over.
            if (Event.current.type == EventType.Layout && !recording) lastCapture.Look(TransferCaseCapture.LastManifest, Repaint);
            string busy = recording ? "Wait until the captured run is over." : JobBlockedBy;
            string blocked = busy ?? (Context.MeshEntries.Count == 0 ? NoModel : null);

            if (UiActions.Primary("Run UV2 Transfer and Capture It",
                    "Runs UV2 Transfer on the model in Mesh Lab, with the settings of its tab, and writes a capture of the run.", blocked))
                Later(RunCaptured);
            using (new EditorGUI.DisabledScope(busy != null))
                Context.CaptureNextTransfer = UiFields.Check("Capture the next UV2 run",
                    "The next run of UV2 Transfer, started in its own tab, writes a capture. Off again once it has.", Context.CaptureNextTransfer);
            if (UiActions.Button("Capture the Model As It Is Now",
                    "Writes the model's meshes in memory to files. No run is in such a capture, so it cannot be replayed.", blockedBy: blocked))
                Later(() => TransferDiagnosticCommands.CaptureCurrentSafe(Context));

            UiSection.Gap();
            UiStatus.Note(lastCapture.Words);
            string replayBlocked = busy ?? lastCapture.BlockedBy;
            if (UiActions.Button("Replay Last Capture (Twice)",
                    "Runs the transfers of the last capture again, twice, and compares the lightmap UVs with the captured ones. The scene does not change.",
                    blockedBy: replayBlocked))
                Later(TransferDiagnosticCommands.ReplayLast);
            if (UiActions.Button("Replay a Capture File…", "The same with a manifest.json you choose, from another project or computer.", blockedBy: busy))
                Later(TransferDiagnosticCommands.ReplayFile);
            if (UiActions.Button("Compare Transfer Methods on Last Capture",
                    "Runs every way of transferring UV2 on the last capture and writes how good and how fast each one was.", blockedBy: replayBlocked))
                Later(TransferBenchmarkCommands.LastCapture);
            if (UiActions.Button("Compare Transfer Methods on Test Meshes", "The same on simple meshes made for it: needs no capture.", blockedBy: busy))
                Later(TransferBenchmarkCommands.Synthetic);
            DrawResult(DiagnosticGroup.Capture);
        }

        // The tab of UV2 Transfer is opened first: its workflow takes the model shown when it is.
        static void RunCaptured()
        {
            UvToolHub.OpenWithTool("uv2_transfer");
            TransferDiagnosticCommands.RunCapturedPipeline();
        }

        void DrawBench()
        {
            using (new EditorGUI.DisabledScope(Busy))
            {
                var chosen = UiFields.Object("Test suite",
                    "The settings to try and the models to try them on: an asset, edited in the Inspector.", suite, allowSceneObjects: false);
                if (chosen != suite) ChooseSuite(chosen);
            }
            if (UiActions.Button("New Suite", "Makes a test suite in the folder selected in the Project window, with a matrix of 24 runs to start from.",
                    blockedBy: JobBlockedBy))
                Later(() => ChooseSuite(TestSuiteAsset.CreateAsset()));

            int runs = 0;
            string invalid = null;
            if (suite && suite.sweep != null)
                SweepRunner.TryValidate(suite.sweep, Context, workflow.SymmetrySplitMode, out runs, out invalid);
            UiStatus.Message(UiState.Error, invalid);
            int cases = suite && suite.cases != null ? suite.cases.Count : 0;

            UiSection.Gap();
            string blocked = JobBlockedBy ?? (!suite ? NoSuite : null);
            bool sweeps = !suite || suite.techniques == null || suite.techniques.legacyXatlasSweep;
            if (UiActions.Button("Run Sweep on the Model in Mesh Lab" + (runs > 0 ? $" ({runs})" : ""),
                    "Runs UV2 Transfer on the model once for each combination of the suite's settings and writes a page that compares them. " +
                    "The settings are put back at the end; the last run's lightmap UVs stay on the model, not saved. As for any UV2 run, " +
                    "Mesh Compression, Optimize Mesh and Weld Vertices are switched off in the model's import settings: Discard New UV2 in UV2 Transfer puts them back.",
                    blockedBy: blocked ?? (invalid != null || runs == 0 ? NoValidSettings : !Context.LodGroup ? NoLodGroup : null)))
                Later(RunSweep);
            if (UiActions.Button("Run Benchmark on the Suite's Models" + (cases > 0 ? $" ({cases})" : ""),
                    "Puts each model of the suite in the scene for a moment and runs every technique the suite names on it. " +
                    "The scene stays as it is. The models are reimported without Mesh Compression, Optimize Mesh and Weld Vertices, " +
                    "and get their import settings back at the end. A model shown in Mesh Lab keeps them off: Put Import Settings Back in UV2 Transfer turns them on again.",
                    blockedBy: blocked ?? (cases == 0 ? "Add models to the suite's Cases in the Inspector." : sweeps && invalid != null ? NoValidSettings : null)))
                Later(RunBenchmark);
            if (Busy)
                UiStatus.Line(UiState.Running, "It goes on when you leave this tab. Its progress and Cancel are at the bottom of the window.");
            if (UiActions.Button("Rebuild a Report…",
                    "Makes the comparison page again from the files of a run that Unity did not live to finish.", blockedBy: JobBlockedBy))
                Later(RebuildReport);
            DrawResult(DiagnosticGroup.Bench);
        }

        void DrawReports()
        {
            int levels = Context.LodCount;
            if (UiActions.Button("Probe the LODs of the Model in Mesh Lab",
                    "For each face of the detailed LODs: the place on the simplest LOD it would take its lightmap UV from, and how well it fits.",
                    blockedBy: JobBlockedBy ?? (!Context.LodGroup ? NoLodGroup : levels < 2 ? "The model needs two LODs or more." : null)))
                Later(() => HierarchicalDiag.ProbeAndTell(Context.LodGroup));
            if (UiActions.Button("Export FBX Metrics of the Hierarchy Selection",
                    hierarchyModel == null ? "Numbers and UV pictures of each mesh of a LOD group."
                        : "Numbers and UV pictures of each mesh of " + hierarchyModel + ".",
                    blockedBy: JobBlockedBy ?? (hierarchyModel == null ? "Select an object of a LOD group in the Hierarchy." : null)))
                Later(FbxMetricsExporter.ExportForSceneLodGroup);
            if (UiActions.Button("Export FBX Metrics of the Project Selection" + (projectFbx > 0 ? $" ({projectFbx})" : ""),
                    "Numbers and UV pictures of each mesh of the FBX files selected in the Project window.",
                    blockedBy: JobBlockedBy ?? (projectFbx == 0 ? "Select FBX files in the Project window." : null)))
                Later(FbxMetricsExporter.ExportForSelection);
            string reports = SweepRunner.ReportsRoot();
            if (UiActions.Button("Open the Reports Folder", "BenchmarkReports beside Assets: every capture, sweep, benchmark and report.",
                    blockedBy: Directory.Exists(reports) ? null : "There are no reports yet."))
                EditorUtility.RevealInFinder(reports);
            DrawResult(DiagnosticGroup.Reports);
        }

        static void DrawResult(DiagnosticGroup group)
        {
            if (!DiagnosticResults.TryGet(group, out var result)) return;
            UiSection.Gap();
            UiStatus.Line(result.state, result.time.ToShortTimeString() + "  " + result.words, result.path);
            if (string.IsNullOrEmpty(result.path)) return;
            if (UiActions.Button("Show File", "Opens the folder with the result: " + result.path)) Reveal(result.path);
        }

        // A result deleted since is said, not shown as the folder above it.
        static void Reveal(string path)
        {
            if (File.Exists(path) || Directory.Exists(path)) EditorUtility.RevealInFinder(path);
            else UvtLog.Warn(UvtLog.Category.Benchmark, "The result is no longer there: " + path);
        }

        // ── Sweep and benchmark ──

        void ChooseSuite(TestSuiteAsset chosen)
        {
            suite = chosen;
            SavePreferences(new Preferences { suite = chosen ? AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(chosen)) : "" });
            Repaint();
        }

        void RunSweep()
        {
            if (workflow == null || !suite || !workflow.MayDropNewUvs()) return;
            string folder = SweepRunner.NewFolder();
            int done = 0;
            SweepRunner.TryValidate(suite.sweep, Context, workflow.SymmetrySplitMode, out int runs, out _);
            var job = SweepRunner.Job(workflow, suite.sweep, folder, completed => done = completed);
            if (job == null) return;
            modelChanged = false;
            job.Then((outcome, error) =>
            {
                sweeping = false;
                string count = DiagnosticResults.Count(done, runs, "run", "runs", outcome != UiJobOutcome.Done);
                Tell("Sweep", folder, count + (modelChanged ? ": the model changed" : ""), done < runs, outcome, error);
            });
            // Set before the start: a job may end in its first step.
            sweeping = true;
            if (!Run(job)) sweeping = false;
        }

        void RunBenchmark()
        {
            if (workflow == null || !suite) return;
            string folder = BenchmarkRunner.NewFolder();
            int done = 0, cases = suite.cases.Count;
            bool over = false;
            // The models it reimports get their settings back, but for the ones in the window: their meshes are in use there.
            var models = suite.cases.Where(c => c != null && c.fbxAsset).Select(c => AssetDatabase.GetAssetPath(c.fbxAsset))
                .Where(path => !string.IsNullOrEmpty(path)).Distinct().ToList();
            models = models.Except(UvTransferInputPreparation.TurnedOffHere(models)).ToList();
            var shown = models.Intersect(SidecarStore.FbxPaths(Context.MeshEntries).Append(Context.SourceFbxPath)).ToList();
            models = models.Except(shown).ToList();
            var stage = new BenchmarkStage(Context, workflow.SymmetrySplitMode);
            var job = BenchmarkRunner.Job(stage.Host, suite, folder, completed =>
            {
                done = completed;
                over = true;
                stage.Close();
            });
            if (job == null)
            {
                stage.Close();
                return;
            }
            job.Then((outcome, error) =>
            {
                // Cancelled before its first case nothing of it ran. A run it failed in closes the stage once it has stopped.
                if (!over && outcome == UiJobOutcome.Cancelled) stage.Close();
                Tell("Benchmark", folder, DiagnosticResults.Count(done, cases, "model", "models", outcome != UiJobOutcome.Done), done < cases, outcome, error,
                    KeptOffWords(UvTransferInputPreparation.TurnedOffHere(shown)));
                PutImportBack(models);
            });
            if (!Run(job)) stage.Close();
        }

        // The runs switched import settings off on the models: they go back as a job of their own, once this one is over.
        void PutImportBack(List<string> models)
        {
            var changed = UvTransferInputPreparation.TurnedOffHere(models);
            if (changed.Count > 0)
                Later(() => ModelReimport.Start("Put import settings back", changed, null, null, UvTransferInputPreparation.PutBack));
        }

        /// <summary>That the models <paramref name="fbxPaths"/>, shown in the window, did not get their import settings back; empty for none.</summary>
        internal static string KeptOffWords(IReadOnlyList<string> fbxPaths)
        {
            if (fbxPaths.Count == 0) return "";
            string stands = fbxPaths.Count == 1 ? " is shown in Mesh Lab and keeps its" : " are shown in Mesh Lab and keep their";
            return " " + string.Join(", ", fbxPaths.Select(Path.GetFileName)) + stands
                + " import settings off: Put Import Settings Back in UV2 Transfer turns them on again.";
        }

        // partly: some of what was asked gave no result, each with its reason in the Console. also: a sentence more for the line.
        static void Tell(string what, string folder, string count, bool partly, UiJobOutcome outcome, Exception error, string also = "")
        {
            string page = Path.Combine(folder, ResultPage);
            string path = File.Exists(page) ? page : Directory.Exists(folder) ? folder : null;
            if (outcome == UiJobOutcome.Failed)
            {
                if (error != null) UvtLog.Error(UvtLog.Category.Benchmark, $"[Bench] {what} failed: {error.Message}");
                string reason = DiagnosticResults.FirstLine(error?.Message);
                if (also.Length > 0) reason = reason.TrimEnd('.') + "." + also;
                DiagnosticResults.Tell(DiagnosticGroup.Bench, UiState.Error, $"{what} failed, {count}: {reason}", path);
                return;
            }
            bool whole = outcome == UiJobOutcome.Done && !partly;
            string why = outcome == UiJobOutcome.Done && partly ? " The others gave no result: the Console says why." : "";
            DiagnosticResults.Tell(DiagnosticGroup.Bench, whole ? UiState.Ok : UiState.Warning, $"{what}: {count}.{why}{also}", path);
        }

        static void RebuildReport()
        {
            string reports = SweepRunner.ReportsRoot();
            string picked = UiDialogs.OpenFolder("Folder of the run under BenchmarkReports", Directory.Exists(reports) ? reports : Path.GetDirectoryName(reports), "");
            if (string.IsNullOrEmpty(picked)) return;
            try
            {
                string rebuilt = BenchmarkRunner.RebuildReport(picked, out string from);
                if (string.IsNullOrEmpty(rebuilt))
                    DiagnosticResults.Tell(DiagnosticGroup.Bench, UiState.Warning, "No runs of a sweep were found in that folder: its files are named *_sweep_res….csv.", picked);
                else DiagnosticResults.Tell(DiagnosticGroup.Bench, UiState.Ok, "The report was made again from " + from + ".", Path.Combine(rebuilt, ResultPage));
            }
            catch (Exception ex)
            {
                UvtLog.Error(UvtLog.Category.Benchmark, $"[Sweep] Rebuild threw: {ex.Message}");
                DiagnosticResults.Failed(DiagnosticGroup.Bench, "The report was not made again", ex.Message);
            }
        }
    }
}
