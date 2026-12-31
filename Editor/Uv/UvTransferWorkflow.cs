// UvTransferWorkflow.cs — UV2 Lightmap Transfer tool for Mesh Lab.
// Setup → Repack → Transfer → Apply pipeline.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEditor;

namespace SashaRX.MeshLab
{
    public partial class UvTransferWorkflow : IBenchmarkHost, IUvToolBusy
    {
        const string CancelButton = "Cancel";
        const string AutoTuneMeshCopiesTiming = "Forward auto-tune mesh copies";

        UvToolContext ctx;
        UvCanvasView canvas;

        // Surface-area scans materialize mesh vertex/index data and are far too
        // expensive to run on every OnGUI repaint. The sum last drawn stands while
        // the meshes and the context's version do; after that it is added up again
        // from each mesh's own area, which is measured once (areas).
        readonly MeshAreas areas = new MeshAreas();
        readonly List<Mesh> _areaPreviewMeshes = new List<Mesh>();
        double _areaPreview;
        bool _hasAreaPreview;
        int areaPreviewVersion;

        public Action RequestRepaint { get; set; }

        internal static bool IsBruteForcePackAvailable(int internalOversample)
        {
            int oversample = internalOversample > 0 ? internalOversample : 1;
            return oversample <= 1;
        }

        internal static bool HasIncludedTransferTargets(IEnumerable<MeshEntry> entries, int sourceLodIndex)
        {
            if (entries == null) return false;
            foreach (var e in entries)
            {
                if (e == null) continue;
                if (!e.include) continue;
                if (e.lodIndex == sourceLodIndex) continue;
                if (e.originalMesh == null) continue;
                return true;
            }
            return false;
        }

        internal static bool CanApplyUv2(bool hasRepack, bool hasTransfer)
        {
            return hasRepack || hasTransfer;
        }

        // The runs that made a new UV2 so far: a result carries the number of its run (MeshEntry.uv2Run).
        int uv2Runs;

        /// <summary>
        /// A model the pipeline can run on: a LODGroup, or meshes without one
        /// (<see cref="UvToolContext.StandaloneMesh"/>), which take a new UV2 and transfer nothing.
        /// A collision mesh or a renderer turned off, selected alone, is shown but takes no UV2.
        /// </summary>
        bool HasModel => ctx != null && (ctx.LodGroup != null || ctx.StandaloneMesh && ctx.StandaloneTakesUv2);

        /// <summary>Meshes without a LODGroup: no LODs to transfer to.</summary>
        bool WithoutLodGroup => ctx != null && ctx.LodGroup == null && ctx.StandaloneMesh;

        /// <summary>
        /// Before a run: a model without a LODGroup is read again when meshes were added under its root,
        /// removed or turned off since it was taken, so the run covers what is there now.
        /// </summary>
        void TakeModelChanges()
        {
            string model = ctx.StandaloneRoot ? ctx.StandaloneRoot.name : null;
            if (!ctx.RefreshStandaloneIfChanged()) return;
            if (!ctx.StandaloneMesh) ctx.Refresh(null);
            UvtLog.Info($"[Pipeline] The meshes under '{model}' changed: read again, {MeshCount(ctx.MeshEntries.Count)}.");
            OnRefresh();
        }

        void RefreshModel()
        {
            if (ctx.LodGroup != null) ctx.Refresh(ctx.LodGroup);
            else if (ctx.StandaloneMesh && !ctx.RefreshStandalone()) ctx.Refresh(null);
        }

        List<Mesh> GetRepackSourceMeshes()
        {
            return ctx.ForLod(ctx.SourceLodIndex)
                .Where(e => e.originalMesh != null)
                .Select(e => e.originalMesh)
                .ToList();
        }

        bool TryGetAreaPreview(List<Mesh> meshes, out double area)
        {
            bool sameMeshes = _hasAreaPreview && areaPreviewVersion == (ctx?.PreviewCacheVersion ?? 0)
                && meshes.Count == _areaPreviewMeshes.Count;
            for (int i = 0; sameMeshes && i < meshes.Count; i++)
                sameMeshes = ReferenceEquals(meshes[i], _areaPreviewMeshes[i]);

            area = sameMeshes ? _areaPreview : 0.0;
            return sameMeshes;
        }

        double CacheAreaPreview(List<Mesh> meshes, double area)
        {
            _areaPreview = area;
            _areaPreviewMeshes.Clear();
            _areaPreviewMeshes.AddRange(meshes);
            _hasAreaPreview = true;
            areaPreviewVersion = ctx?.PreviewCacheVersion ?? 0;
            return _areaPreview;
        }

        /// <summary>
        /// Total 3D surface area of the source-LOD meshes. A mesh is measured once,
        /// so neither a repaint nor a tick or a transferred target copies vertex and
        /// index arrays again. Draws no controls — the IMGUI control count must not
        /// depend on cache state.
        /// </summary>
        double GetSourceAreaPreview()
        {
            var meshes = GetRepackSourceMeshes();
            if (TryGetAreaPreview(meshes, out double area)) return area;
            return CacheAreaPreview(meshes, areas.Total(meshes));
        }

        // ── Sweep / benchmark host (Editor/Bench): the runners drive this tab's pipeline ──
        UvToolContext ISweepHost.Context => ctx;
        public SymmetrySplitShells.ThresholdMode SymmetrySplitMode { get; set; } = SymmetrySplitShells.ThresholdMode.LegacyFixed;
        void ISweepHost.ResetWorkingCopies() => ResetWorkingCopies();
        Task<bool> ISweepHost.RunPipelineAsync(string runLabel) => ExecFullPipelineImpl(runLabel, useAsync: true);
        void IBenchmarkHost.Bind(LODGroup lodGroup) { ctx.Refresh(lodGroup); OnRefresh(); }

        // ── Internal tab ──
        enum Tab { Setup, Check }
        Tab tab = Tab.Setup;

        // ── UV0 analysis ──
        readonly Dictionary<int, Uv0Report> uv0Reports = new Dictionary<int, Uv0Report>();
        bool uv0Analyzed, uv0Welded;

        // ── Symmetry Split ──
        bool splitTargetsInSymmetryStep;
        bool skipSymmetrySplitStep;
        readonly HashSet<int> lastSymmetrySplitLods = new HashSet<int>();

        // ── Pipeline stage toggles (Setup tab) ──
        // Each toggle controls whether the corresponding stage runs as part
        // of the Full Pipeline. They default ON; the user can deselect a
        // stage to skip it (useful for "transfer only" or "repack only"
        // runs without invoking Weld every time).
        bool stageRunAnalyzeUv0 = true;
        bool stageRunWeldUv0    = true;
        bool stageRunRepack     = true;
        bool stageRunTransfer   = true;

        // Optional cache/overdraw triangle ordering preserves vertex identity.
        // The actual UV-aware seam weld is Uv0Analyzer.UvEdgeWeld.
        bool stageWeldRunMeshopt = true;

        internal void AppendDiagnosticSettings(List<TransferCaseCapture.Setting> output)
        {
            void Add(string name, object value) => output.Add(new TransferCaseCapture.Setting {
                owner = "workflow", name = name, value = Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture)
            });
            Add(nameof(SymmetrySplitMode), SymmetrySplitMode);
            Add(nameof(splitTargetsInSymmetryStep), splitTargetsInSymmetryStep);
            Add(nameof(skipSymmetrySplitStep), skipSymmetrySplitStep);
            Add(nameof(splitFacesAtDonorSeams), splitFacesAtDonorSeams);
            Add(nameof(stageRunAnalyzeUv0), stageRunAnalyzeUv0);
            Add(nameof(stageRunWeldUv0), stageRunWeldUv0);
            Add(nameof(stageRunRepack), stageRunRepack);
            Add(nameof(stageRunTransfer), stageRunTransfer);
            Add(nameof(stageWeldRunMeshopt), stageWeldRunMeshopt);
        }

        // Per-stage outcome from the most recent ExecFullPipeline run.
        // Drawn as a small status icon at the right of each stage row.
        enum StageStatus { Idle, Running, Success, Failed, Skipped }
        const int kStageCount = 6; // 1..5 are used; index 0 unused for clarity
        readonly StageStatus[] stageOutcome = new StageStatus[kStageCount];

        // In-flight gate for fire-and-forget async pipeline operations.
        // The buttons Make Lightmap UVs, Make Selected Only, Repack Only,
        // Transfer to LODs and ↻ all schedule async work that yields during native
        // pack / shell transfer. Without a gate, a second click while the
        // first run is in flight launches an interleaving second run that
        // mutates shared state (stageOutcome, MeshEntries, caches,
        // ctx.HasRepack/HasTransfer) and corrupts results. The buttons
        // wrap themselves in EditorGUI.DisabledScope on this flag AND the
        // FireAndForget helper short-circuits if it's already set, so even
        // a stale event reaching the click path can't double-trigger.
        bool _pipelineInFlight;
        // The run in flight, by the words on its button.
        string runInFlight;
        readonly List<System.Action> whenIdle = new List<System.Action>();

        bool IUvToolBusy.Busy => _pipelineInFlight;

        /// <summary>
        /// Why an action that changes the model or writes its UV2 is off: the pipeline runs, or any other job does (a
        /// sweep of the Diagnostics tab runs a pipeline of its own on the same meshes, also behind this tab).
        /// The tab's own run first: it shows its own progress, which would be named as other work.
        /// </summary>
        string Busy => _pipelineInFlight ? WaitForRun(runInFlight, UvProgress.IsActive && UvProgress.Current.cancelable) : UiJob.BusyReason;

        /// <summary>Why a button waits for the tab's own run, by the run's name; Cancel only while the run can be cancelled.</summary>
        internal static string WaitForRun(string run, bool cancelable) =>
            "Wait for " + (string.IsNullOrEmpty(run) ? "the run" : "\"" + run + "\"") + " to finish" + (cancelable ? ", or cancel it at the bottom of the window." : ".");

        void IUvToolBusy.WhenIdle(System.Action action)
        {
            if (_pipelineInFlight) whenIdle.Add(action);
            else action();
        }

        /// <summary>
        /// The end of every fire-and-forget operation, whichever way it ended: the gate
        /// opens, script reloads are allowed again and whoever waited for the end is told.
        /// </summary>
        void EndPipelineOperation()
        {
            _pipelineInFlight = false;
            runInFlight = null;
            soloStage = 0;
            EditorApplication.UnlockReloadAssemblies();
            var waiting = whenIdle.ToArray();
            whenIdle.Clear();
            foreach (var action in waiting)
            {
                try { action(); }
                catch (System.Exception ex) { UvtLog.Error("[Pipeline] Cleanup after the operation failed: " + ex.Message); }
            }
        }

        /// <summary>
        /// After an await: the entries an operation started with must still be the context's.
        /// The hub holds the context still while an operation runs, but a refresh from elsewhere
        /// or a closed window can drop them, and every release walks the context's entries: a
        /// mesh handed to a dropped entry would never be destroyed. Thrown as a cancellation, so
        /// the operation's own cleanup releases what it has not handed over.
        /// </summary>
        void ThrowIfDropped(IEnumerable<MeshEntry> entries)
        {
            var held = new HashSet<MeshEntry>(ctx.MeshEntries);
            if (!entries.All(held.Contains)) throw ModelChanged();
        }

        // The entries the full pipeline started with, while it runs. Its stages look the meshes up in the context anew: after
        // an Undo that read the model again they would go on with others, not welded, not split, the copies and the unticked
        // meshes among them, and end as complete.
        MeshEntry[] startedWith;

        /// <summary>The full pipeline goes on after a wait only with the model it started on (<see cref="ThrowIfDropped"/>).</summary>
        void ThrowIfReadAgain()
        {
            if (startedWith != null) ThrowIfDropped(startedWith);
        }

        /// <summary>
        /// After a mesh was worked on by a worker: the result is of the mesh that was read, so it goes to the entry only
        /// while that is the context's (<see cref="ThrowIfDropped"/>) and still holds that mesh.
        /// </summary>
        void ThrowIfReplaced(MeshEntry entry, Mesh read)
        {
            if (read == null || entry.originalMesh != read || !ctx.MeshEntries.Contains(entry)) throw ModelChanged();
        }

        // A cancellation nobody asked for: said in the log and under the run button, which would say "Cancelled".
        OperationCanceledException ModelChanged(Exception cause = null)
        {
            UvtLog.Warn("[Pipeline] " + StoppedByReadModel);
            runProblem = StoppedByReadModel;
            return new OperationCanceledException(StoppedByReadModel, cause);
        }

        internal const string StoppedByReadModel =
            "The model was read again while the run worked on it (an Undo does that), so the run stopped. Start it again.";

        internal void RunCapturedPipeline()
        {
            if (_pipelineInFlight || UvProgress.IsActive) throw new InvalidOperationException("Wait for the active operation to finish.");
            if (!HasModel) throw new InvalidOperationException("Select a LODGroup or a mesh first.");
            string blocked = RunPipelineBlockedBy(TickedOnly);
            if (blocked != null) throw new InvalidOperationException(blocked);
            FireAndForget(ExecCapturedRunAsync, "Captured Full Pipeline");
        }

        // The run of Make Lightmap UVs with a capture armed: with some meshes unticked only the ticked ones, the others
        // keeping their UV2. The capture is armed only where the run begins to record: one that stops before it leaves none
        // armed, and one the user armed for another run stays.
        async Task ExecCapturedRunAsync()
        {
            captureThisRun = true;
            try { await ExecRunPipelineAsync(); }
            finally { captureThisRun = false; }
        }

        bool captureThisRun;

        /// <summary>
        /// Schedule a fire-and-forget async pipeline action with: (a) an
        /// in-flight gate that suppresses double-clicks, (b) Task fault
        /// observation that logs unhandled exceptions through UvtLog so the
        /// editor never silently aborts mid-pipeline, and (c) automatic UI
        /// state reset (UvProgress.Fail + Repaint) on failure.
        /// </summary>
        void FireAndForget(System.Func<Task> action, string label)
        {
            if (_pipelineInFlight)
            {
                UvtLog.Warn($"[Pipeline] '{label}' ignored — another pipeline operation is already running.");
                return;
            }
            _pipelineInFlight = true;
            runInFlight = label;
            NoteHeldBeforeRun();
            // The operation awaits native packs on worker threads and holds meshes it has not
            // handed over yet. A script reload in the middle unloads the domain under them: the
            // copies and the native atlas are orphaned and nothing after the await ever runs.
            EditorApplication.LockReloadAssemblies();
            try
            {
                var task = action();
                // Continuation runs on the editor main thread courtesy of
                // UnitySynchronizationContext, so it's safe to touch the
                // flag, UvProgress, and Repaint directly. The fall-back to
                // ExecuteSynchronously covers the case where the Task is
                // already complete at attachment time (sync path through
                // useAsync=false would land here).
                task.ContinueWith(t =>
                {
                    EndPipelineOperation();
                    NoteLostInRun();
                    if (t.IsFaulted)
                    {
                        var ex = t.Exception?.GetBaseException();
                        UvtLog.Error($"[Pipeline] '{label}' failed: {ex?.Message}");
                        if (ex != null) UvtLog.Error(ex.StackTrace);
                        RunStopped(ex);
                        // If the inner code didn't already close its
                        // UvProgress scope, fail it so the strip stops
                        // showing a stale "running…" state.
                        if (UvProgress.IsActive) UvProgress.Fail(ex?.Message ?? "error");
                    }
                    else if (t.IsCanceled && runProblem == null) fullPipelineCancelled = true;
                    if (LeftNoResult(t)) UvProgress.NoteCutShort();
                    // The run may have turned import settings off, or come to nothing after it did.
                    ReadTurnedOff();
                    importChangesRead = false;
                    RequestRepaint?.Invoke();
                }, TaskScheduler.FromCurrentSynchronizationContext());
            }
            catch (System.Exception ex)
            {
                // Synchronous throw before the Task even starts.
                EndPipelineOperation();
                NoteLostInRun();
                UvtLog.Error($"[Pipeline] '{label}' failed to start: {ex.Message}");
                RunStopped(ex);
                if (UvProgress.IsActive) UvProgress.Fail(ex.Message);
                UvProgress.NoteCutShort();
                RequestRepaint?.Invoke();
            }
        }

        // The run that just ended was refused, cancelled or stopped by an error. A run whose stage failed without one has
        // ended its progress as failed (EndProgress), which counts by itself; a stage marked as failed is no sign here: the
        // mark may be of a run before (the debug button Analyze UV0 after a Repack that failed).
        bool LeftNoResult(Task run) => run.IsFaulted || run.IsCanceled || partialRunRefused != null || fullPipelineCancelled;

        Vector2 reportScroll;

        // ── Sidecar ──
        string selectedSidecarPath;
        int setupLodSelectionId = -1;
        int setupRendererSelectionId = -1;
        bool setupSelectionHasRenderers;
        int setupStandaloneSelectionId = -1;
        List<(GameObject go, int lodIndex)> setupStandaloneSiblings;
        readonly List<(GameObject go, int lodIndex, int rendererCount, int triangleCount)> cachedSetupDetectedLods =
            new List<(GameObject, int, int, int)>();

        // ── Transfer cache ──
        sealed class CrossLodHintState
        {
            public readonly Mesh sourceMesh;
            public readonly List<GroupedShellTransfer.OverlapSourceHint> overlapHints =
                new List<GroupedShellTransfer.OverlapSourceHint>();
            public readonly List<GroupedShellTransfer.CrossLodMatchHint> matchHints =
                new List<GroupedShellTransfer.CrossLodMatchHint>();

            public CrossLodHintState(Mesh sourceMesh) => this.sourceMesh = sourceMesh;
        }

        // Shell indices are local to a source mesh. Keep cross-LOD hints isolated
        // to the source/mesh-group pair that produced them.
        readonly Dictionary<(MeshEntry source, string meshGroupKey), CrossLodHintState> crossLodHints =
            new Dictionary<(MeshEntry, string), CrossLodHintState>();

        // What the running transfer worked out from its sources: every LOD of a model takes
        // the same ones. Null outside a run.
        GroupedShellTransfer.TransferSourceCache transferSources;

        // Aggregate defects of the running auto-tune attempt's transfer stage
        // (see AutoTuneScore). Only that stage collects them; ordinary Transfer
        // runs neither measure nor retain anything for scoring.
        AutoTuneScore attemptScore;
        bool scoringAttempt;
        // Whether the last full pipeline stopped at a cancel request rather than a failure.
        bool fullPipelineCancelled;

        // ── Scene ──
        double sceneSpotLastRaycastTime;
        const double sceneSpotThrottleSec = 0.033;
        // The ray under the mouse while the tree of a mesh on it is built on a worker: asked again once it is ready.
        Ray? sceneSpotAwaited;

        // ════════════════════════════════════════════════════════════
        //  Lifecycle
        // ════════════════════════════════════════════════════════════

        public void OnActivate(UvToolContext ctx, UvCanvasView canvas)
        {
            this.ctx = ctx;
            this.canvas = canvas;
            canvas.OnDoubleClickShell = FocusSceneViewOnSpot;
            canvas.PreviewReady -= PickAwaitedSceneSpot;
            canvas.PreviewReady += PickAwaitedSceneSpot;
            ForgetSelectedObjects();
            SelectionChanges(ForgetSelectedObjects, true);
            importChangesRead = false;
            UpdateSelectedSidecar();
            ReadSettings();
            // What another tab did with the result meanwhile, a save or a drop, is not told apart here.
            heldWhenDrawn = false;
            ReadUv2Place();
            TryRestoreShellMatchFromSidecar();
        }

        public void OnDeactivate()
        {
            LeaveOwnSettings();
            RestoreAllPreviews();
            DestroySpotMaterials();
            fillData.Stop();
            sceneSpotAwaited = null;
            if (canvas != null) canvas.PreviewReady -= PickAwaitedSceneSpot;
            SelectionChanges(ForgetSelectedObjects, false);
        }

        internal void InvalidateTransferSource(Mesh mesh)
        {
            if (!mesh) return;
            areas.Drop(mesh);
            fillData.Drop(new[] { mesh });
            if(ctx?.MeshEntries!=null) foreach(var entry in ctx.MeshEntries) entry.forwardUvReference=null;
            var keys = crossLodHints.Where(kv => kv.Value.sourceMesh == mesh).Select(kv => kv.Key).ToArray();
            foreach (var key in keys) crossLodHints.Remove(key);
        }

        /// <summary><see cref="InvalidateTransferSource"/> for many meshes in one pass.</summary>
        internal void InvalidateTransferSources(IReadOnlyCollection<Mesh> meshes)
        {
            if (meshes.Count == 0) return;
            foreach (var mesh in meshes) areas.Drop(mesh);
            if(ctx?.MeshEntries!=null) foreach(var entry in ctx.MeshEntries) entry.forwardUvReference=null;
            var gone = new HashSet<Mesh>(meshes);
            fillData.Drop(gone);
            var keys = crossLodHints.Where(kv => !ReferenceEquals(kv.Value.sourceMesh, null) && gone.Contains(kv.Value.sourceMesh)).Select(kv => kv.Key).ToArray();
            foreach (var key in keys) crossLodHints.Remove(key);
        }

        public void OnRefresh()
        {
            // Every caller hands over another model (or the same one reloaded): no stage result is held for it.
            ForgetStageOutcomes();
            RefreshState(reloadSettings: true);
        }

        void RefreshState(bool reloadSettings)
        {
            uv0Reports.Clear();
            uv0Analyzed = uv0Welded = false;
            crossLodHints.Clear();
            setupLodSelectionId = -1;
            setupRendererSelectionId = -1;
            setupSelectionHasRenderers = false;
            setupStandaloneSelectionId = -1;
            cachedSetupDetectedLods.Clear();
            fillData.Clear();
            areas.Clear();
            importChangesRead = false;
            TryRestoreShellMatchFromSidecar();
            UpdateSelectedSidecar();
            if (reloadSettings) TryLoadSettingsFromSidecar();
            NoteDropped();
            ReadUv2Place();
        }

        // ════════════════════════════════════════════════════════════
        //  Fill Modes
        // ════════════════════════════════════════════════════════════

        public IEnumerable<UvCanvasView.FillModeEntry> GetFillModes()
        {
            yield return new UvCanvasView.FillModeEntry { name = "Islands", drawCallback = DrawFillShells, shellColors = true };
            yield return new UvCanvasView.FillModeEntry { name = "Status", drawCallback = DrawFillStatus };
            yield return new UvCanvasView.FillModeEntry { name = "Island Match", drawCallback = DrawFillShellMatch };
            yield return new UvCanvasView.FillModeEntry { name = "Validation", drawCallback = DrawFillValidation };
            yield return new UvCanvasView.FillModeEntry { name = "None", drawCallback = null };
        }

        void DrawFillShells(UvCanvasView cv, float cx, float cy, float sz, Mesh mesh, MeshEntry entry)
        {
            var uvs = cv.RdUvCached(mesh, ctx.PreviewUvChannel);
            var tri = cv.GetTrianglesCached(mesh);
            if (uvs == null || tri == null) return;
            int uN = uvs.Length, fN = tri.Length / 3;

            var displayUvs = cv.DisplayUvs(ctx, entry, uvs);

            int hoverShellId = canvas.HasHoveredShell && canvas.HoveredShell.meshEntry == entry ? canvas.HoveredShell.shellId : -1;
            int selectedShellId = canvas.HasSelectedShell && canvas.SelectedShell.meshEntry == entry ? canvas.SelectedShell.shellId : -1;
            cv.GlFillSh(ctx, cx, cy, sz, mesh, fN, uN, entry, hoverShellId, selectedShellId,
                canvas.CurrentPreviewMode == UvCanvasView.PreviewMode.Lightmap ? displayUvs : null);

            // Overlay validation problems on shell fill
            if (entry.validationReport?.perTriangle != null && entry.validationReport.perTriangle.Length > 0)
                cv.GlFillValidationOverlay(cx, cy, sz, displayUvs, tri, fN, uN, entry.validationReport.perTriangle);
        }

        // What Status and Validation paint, kept per entry until its data or UV changes.
        readonly UvFillData.Cache fillData;

        public UvTransferWorkflow() => fillData = new UvFillData.Cache(() => { canvas?.FillArrived(); RequestRepaint?.Invoke(); });

        void DrawFillStatus(UvCanvasView cv, float cx, float cy, float sz, Mesh mesh, MeshEntry entry)
        {
            var uvs = cv.RdUvCached(mesh, ctx.PreviewUvChannel);
            var tri = cv.GetTrianglesCached(mesh);
            if (uvs == null || tri == null) return;
            TriangleStatus[] stats = fillData.Status(entry, tri.Length / 3);
            if (stats == null || stats.Length == 0) return;
            cv.GlFillSt(cx, cy, sz, cv.DisplayUvs(ctx, entry, uvs), tri, tri.Length / 3, uvs.Length, stats);
        }

        void DrawFillShellMatch(UvCanvasView cv, float cx, float cy, float sz, Mesh mesh, MeshEntry entry)
        {
            var uvs = cv.RdUvCached(mesh, ctx.PreviewUvChannel);
            var tri = cv.GetTrianglesCached(mesh);
            if (uvs == null || tri == null) return;
            if (entry.shellTransferResult?.vertexToSourceShell == null) return;
            cv.GlFillShellMatch(cx, cy, sz, cv.DisplayUvs(ctx, entry, uvs), tri, tri.Length / 3, uvs.Length, entry.shellTransferResult.vertexToSourceShell);
        }

        void DrawFillValidation(UvCanvasView cv, float cx, float cy, float sz, Mesh mesh, MeshEntry entry)
        {
            var uvs = cv.RdUvCached(mesh, ctx.PreviewUvChannel);
            var tri = cv.GetTrianglesCached(mesh);
            if (uvs == null || tri == null) return;
            var report = fillData.Validation(entry, mesh, cv.RdUvCached(mesh, 1), tri);
            if (report?.perTriangle == null) return;
            cv.GlFillValidation(cx, cy, sz, cv.DisplayUvs(ctx, entry, uvs), tri, tri.Length / 3, uvs.Length, report.perTriangle);
        }

        // ════════════════════════════════════════════════════════════
        //  Execution Methods
        // ════════════════════════════════════════════════════════════

        void ExecAnalyzeUv0() => DrainSteps(AnalyzeUv0Steps());

        // Analyze UV0 a mesh at a time, each read here and analysed as work on arrays (RunSteps).
        IEnumerable<object> AnalyzeUv0Steps()
        {
            if (!HasModel) yield break;
            PrepareTransferInputs();
            uv0Reports.Clear();
            foreach (var e in ctx.MeshEntries.ToArray())
            {
                if (!e.include || e.originalMesh == null) continue;
                EnsureTransferWorkingMesh(e);
                ReportMesh(e);
                var read = e.originalMesh;
                var analyze = Uv0Analyzer.Analyzing(read);
                Uv0Report report = default;
                yield return (Action)(() => report = analyze());
                ThrowIfReplaced(e, read);
                uv0Reports[read.SessionId()] = report;
                yield return null;
            }
            uv0Analyzed = true;
            RequestRepaint?.Invoke();
        }

        // A stage's steps run through in the call: its own button, and the sync path of sweeps and tests.
        static void DrainSteps(IEnumerable<object> steps)
        {
            using var step = steps.GetEnumerator();
            while (step.MoveNext()) InTheCall(step.Current);
        }

        static void InTheCall(object step)
        {
            if (step is Action<CancellationToken> cancelable) cancelable(CancellationToken.None);
            else (step as Action)?.Invoke();
        }

        // A stage's steps in the pipeline: with useAsync the editor gets its frame whenever one step's time is over
        // (UiJob.SliceSeconds), so a run never holds Unity's main thread for the whole stage; else run through in the call.
        // A step that yields an Action hands over work on arrays alone, with no Unity object in it: with useAsync it runs
        // on a worker, and the steps go on once it is done. An Action with a token is such work too, of more than a moment
        // for one mesh: a Cancel is heard in the middle of it.
        // A Cancel asked for (inside the run's cancelable operation) stops the stage before its next step, the first
        // one included: a stage after the one that was cancelled does nothing. toTheEnd: steps that put meshes back, which
        // a Cancel never stops half way. resumed: called whenever the steps go on after a wait, before the next one.
        // True when every step ran; false when a Cancel stopped the stage part-way.
        internal static async Task<bool> RunSteps(IEnumerable<object> steps, bool useAsync, bool toTheEnd = false, Action resumed = null)
        {
            using var step = steps.GetEnumerator();
            var slice = System.Diagnostics.Stopwatch.StartNew();
            while (!useAsync || toTheEnd || !UvProgress.CancelRequested)
            {
                if (!step.MoveNext()) return true;
                if (!useAsync) InTheCall(step.Current);
                else if (step.Current is Action || step.Current is Action<CancellationToken>)
                {
                    if (!await RunWork(step.Current, toTheEnd)) return false;
                    resumed?.Invoke();
                    slice.Restart();
                }
                else if (slice.Elapsed.TotalSeconds > UiJob.SliceSeconds)
                {
                    await Task.Yield();
                    resumed?.Invoke();
                    slice.Restart();
                }
            }
            return false;
        }

        // The work a step handed over, on a worker. False when a Cancel stopped it half way.
        static async Task<bool> RunWork(object work, bool toTheEnd)
        {
            if (toTheEnd || !(work is Action<CancellationToken> cancelable))
            {
                await Task.Run(() => InTheCall(work));
                return true;
            }
            try { return await ReverseUvTransfer.RunForwardCpuWork(token => { cancelable(token); return true; }, true, CancellationToken.None); }
            catch (OperationCanceledException) when (UvProgress.CancelRequested) { return false; }
        }

        // The steps of a stage of the full pipeline, stopped when the model was read again under them.
        Task<bool> RunStageSteps(IEnumerable<object> steps, bool useAsync) => RunSteps(steps, useAsync, resumed: ThrowIfReadAgain);

        // The mesh a stage is at, for the strip, and the sign that the run goes on: many meshes in a row that say
        // nothing are a run that hangs to the watchdog (UvProgress).
        static void ReportMesh(MeshEntry e) => UvProgress.Report(-1f, $"'{e.originalMesh.name}' LOD{e.lodIndex}");

        // A stage a Cancel stopped part-way is not shown done: it goes back to not run.
        static StageStatus Ran(bool completed) => completed ? StageStatus.Success : StageStatus.Idle;

        // A stage that left no result: a Cancel is the user's choice, never a failure.
        static StageStatus StoppedOrFailed => UvProgress.CancelRequested ? StageStatus.Idle : StageStatus.Failed;

        /// <summary>meshopt cache/overdraw triangle ordering with original
        /// vertex identity and every vertex channel preserved. Position/UV0
        /// equality alone cannot establish chart connectivity at point contacts.
        /// The semantic UV-aware seam weld is <see cref="ExecWeldUv0"/>.
        /// </summary>
        internal void ExecMeshOptimize() => DrainSteps(MeshOptimizeSteps());

        IEnumerable<object> MeshOptimizeSteps()
        {
            if (!HasModel) yield break;
            using var previewChange = PreservePreviewDuringMeshChange();
            PrepareTransferInputs();
            // The caches are dropped however the stage ends: a Cancel stops it between meshes already changed.
            try
            {
                foreach (var e in ctx.MeshEntries.ToArray())
                {
                    if (!e.include || e.originalMesh == null) continue;
                    EnsureTransferWorkingMesh(e);
                    ReportMesh(e);
                    var read = e.originalMesh;
                    if (!MeshInspection.HasOnlyTriangles(read))
                    {
                        // The order of triangles is for the GPU's cache only: the UV2 is made without it.
                        UvtLog.Info($"[MeshOpt] '{read.name}' LOD{e.lodIndex}: face order left as imported (quads, lines or points)");
                        yield return null;
                        continue;
                    }
                    var order = MeshOptimizer.ReadUvTriangles(read);
                    var optResult = new MeshOptimizer.OptimizeResult();
                    yield return (Action)(() => optResult = MeshOptimizer.OrderUvTriangles(order));
                    ThrowIfReplaced(e, read);
                    if (optResult.ok)
                    {
                        MeshOptimizer.WriteUvTriangles(read, order);
                        UvtLog.Info($"[MeshOpt] '{e.originalMesh.name}' LOD{e.lodIndex}: "
                            + $"triangle order optimized ({optResult.originalVertexCount} verts, UV seams preserved)");
                    }
                    else UvtLog.Warn($"[MeshOpt] '{e.originalMesh.name}': {optResult.error}");
                    yield return null;
                }
            }
            finally
            {
                ctx.ClearAllCaches();
                RequestRepaint?.Invoke();
            }
        }

        /// <summary>UV-aware false-seam weld via Uv0Analyzer.UvEdgeWeld.
        /// Merges vertices that share a 3D edge AND matching UV0 on both
        /// endpoints (a real chart-interior false seam), with the
        /// instance-pair guard that blocks welds across mirror / N-fold
        /// instance shells. This is the actual "weld" — distinct from
        /// the meshopt triangle ordering in <see cref="ExecMeshOptimize"/>.
        ///
        /// When <paramref name="runMeshoptFirst"/> is true (pipeline
        /// default) meshopt triangle ordering runs before the UV weld.
        /// The edge weld decides which vertices may merge. Set false to run the
        /// pure UV weld in isolation.</summary>
        void ExecWeldUv0(bool runMeshoptFirst = true) => DrainSteps(WeldUv0Steps(runMeshoptFirst));

        IEnumerable<object> WeldUv0Steps(bool runMeshoptFirst)
        {
            if (!HasModel) yield break;
            ClearReverseSummary();
            using var previewChange = PreservePreviewDuringMeshChange();
            PrepareTransferInputs();

            // The caches are dropped however the stage ends: a Cancel stops it between meshes already changed.
            try
            {
                if (runMeshoptFirst)
                    foreach (var step in MeshOptimizeSteps()) yield return step;

                // UV-aware edge weld for all meshes.
                foreach (var e in ctx.MeshEntries.ToArray())
                {
                    if (!e.include || e.originalMesh == null) continue;
                    // Without Repack the source LOD's own UV2 is what Transfer reads. The weld
                    // compares UV0 only and keeps one vertex's UV2, so it would close a seam
                    // the source has in its UV2 alone.
                    if (ReadsOwnUv2(e))
                    {
                        UvtLog.Info($"[EdgeWeld] '{e.originalMesh.name}' LOD{e.lodIndex}: not welded; Repack is off and Transfer reads its own UV2");
                        continue;
                    }
                    // Materialise a working copy if we skipped meshopt (which
                    // is what normally clones the baseline).
                    EnsureTransferWorkingMesh(e);
                    ReportMesh(e);
                    var read = e.originalMesh;
                    var source = Uv0Analyzer.ReadEdgeWeld(read);
                    EdgeWelded welded = null;
                    if (source != null) yield return (Action)(() => welded = Uv0Analyzer.WeldEdges(source));
                    ThrowIfReplaced(e, read);
                    if (welded != null)
                    {
                        DestroyWorkingMesh(ref e.originalMesh);
                        e.originalMesh = welded.ToMesh();
                        e.wasEdgeWelded = true;
                        UvtLog.Info($"[EdgeWeld] '{e.originalMesh.name}' LOD{e.lodIndex}: edge welded");
                    }
                    yield return null;
                }

                uv0Welded = true;
            }
            finally
            {
                ctx.ClearAllCaches();
                RequestRepaint?.Invoke();
            }
        }

        void ExecSymmetrySplit(bool includeTargets, float separationThreshold = 0.10f)
            => DrainSteps(SymmetrySplitSteps(includeTargets, separationThreshold));

        IEnumerable<object> SymmetrySplitSteps(bool includeTargets, float separationThreshold)
        {
            ClearReverseSummary();
            if (!HasModel) yield break;
            using var previewChange = PreservePreviewDuringMeshChange();
            PrepareTransferInputs();
            SymmetrySplitShells.CurrentThresholdMode = SymmetrySplitMode;
            lastSymmetrySplitLods.Clear();

            // The caches are dropped however the stage ends: a Cancel stops it between meshes already changed.
            try
            {
                // Phase 1: Split source LOD and capture parameters for coordinated LOD splitting
                var splitParamsByGroup = new Dictionary<string, List<SymmetrySplitShells.SplitParams>>();

                foreach (var e in ctx.MeshEntries.ToArray())
                {
                    if (!e.include || e.lodIndex != ctx.SourceLodIndex) continue;
                    foreach (var step in SplitSourceSymmetry(e, separationThreshold, splitParamsByGroup))
                        yield return step;
                    yield return null;
                }
                if (includeTargets)
                    foreach (var e in ctx.MeshEntries.ToArray())
                    {
                        if (!e.include || e.lodIndex == ctx.SourceLodIndex) continue;
                        foreach (var step in SplitTargetSymmetry(e, separationThreshold, splitParamsByGroup))
                            yield return step;
                        yield return null;
                    }
            }
            finally
            {
                ctx.ClearAllCaches();
                RequestRepaint?.Invoke();
            }
        }

        // Cuts the UV0 shells of a mesh apart: it is read here, its shells are found and cut as work on arrays (RunSteps), and
        // the cuts are written back and said here. The cut is of a working copy, and nothing is done for a mesh with nothing
        // to cut.
        IEnumerable<object> CutShells(MeshEntry e, Func<SymmetrySplitMesh, List<UvShell>, CancellationToken, int> cutShells, Action<int> done)
        {
            EnsureTransferWorkingMesh(e);
            var read = e.originalMesh;
            var cut = SymmetrySplitMesh.Read(read);
            if (cut == null) yield break;
            cut.Mode = SymmetrySplitMode;
            int split = 0;
            yield return (Action<CancellationToken>)(token => split = cutShells(cut, UvShellExtractor.Extract(cut.Uv0, cut.Triangles), token));
            ThrowIfReplaced(e, read);
            cut.Write(read);
            if (split <= 0) yield break;
            e.wasSymmetrySplit = true;
            lastSymmetrySplitLods.Add(e.lodIndex);
            done(split);
        }

        IEnumerable<object> SplitSourceSymmetry(MeshEntry e, float separationThreshold,
            Dictionary<string, List<SymmetrySplitShells.SplitParams>> splitParamsByGroup)
        {
            var splitParams = new List<SymmetrySplitShells.SplitParams>();
            return CutShells(e, (cut, shells, token) => SymmetrySplitShells.Split(cut, shells, splitParams, separationThreshold, token),
                split =>
                {
                    UvtLog.Info($"[SymSplit] '{e.originalMesh.name}' LOD{e.lodIndex}: {split} shells split");
                    // Store params keyed by mesh group for target LOD propagation
                    splitParamsByGroup[e.meshGroupKey ?? e.renderer.name] = splitParams;
                });
        }

        static void EnsureTransferWorkingMesh(MeshEntry entry)
        {
            if (entry.originalMesh != entry.Baseline) return;
            entry.originalMesh = MeshAccess.ReadableCopy(entry.Baseline);
            entry.originalMesh.name = entry.fbxMesh.name + "_wc";
        }

        // With the cuts of the source LOD's mesh of the same part where it has any, else by what the mesh itself shows.
        IEnumerable<object> SplitTargetSymmetry(MeshEntry e, float separationThreshold,
            Dictionary<string, List<SymmetrySplitShells.SplitParams>> splitParamsByGroup)
        {
            bool coordinated = splitParamsByGroup.TryGetValue(e.meshGroupKey ?? e.renderer.name, out var prescribed) && prescribed.Count > 0;
            return CutShells(e, (cut, shells, token) => coordinated
                    ? SymmetrySplitShells.SplitWithParams(cut, shells, prescribed, separationThreshold, token)
                    : SymmetrySplitShells.Split(cut, shells, separationThreshold, token),
                split => UvtLog.Info($"[SymSplit] '{e.originalMesh.name}' LOD{e.lodIndex}: {split} shells split "
                    + (coordinated ? "(by the source LOD's cuts)" : "(independent)")));
        }

        // Async entry — button-click path; editor main thread stays responsive.
        Task ExecFullPipelineAsync() => ExecFullPipelineImpl("FullPipeline", useAsync: true);

        /// <summary>
        /// The Full Pipeline as its button runs it (awaited, the editor drawing between its steps), for a caller with no
        /// tab: Diagnostics' smoke run, over a workflow it bound to a context of its own. Whether the run completed, and
        /// whether a Cancel stopped it. Refused (not completed, not cancelled) while another operation of this workflow runs.
        /// </summary>
        internal async Task<(bool completed, bool cancelled)> RunFullPipelineUnshown()
        {
            if (_pipelineInFlight) return (false, false);
            _pipelineInFlight = true;
            try
            {
                bool completed = await ExecFullPipelineImpl("FullPipeline", useAsync: true);
                return (completed, fullPipelineCancelled);
            }
            finally { _pipelineInFlight = false; }
        }

        // The full pipeline with its diagnostics (an armed capture, the benchmark session, the forward run kept
        // for Reverse UV); a run over some meshes (pipelineScope) takes the same path. True when it completed.
        async Task<bool> ExecFullPipelineImpl(string runLabel, bool useAsync)
        {
            if (!HasModel) return false;
            TakeModelChanges();
            if (!HasModel) return false;
            if (useAsync) await PrepareTransferInputsAsync();
            // The click that starts the run returns here: nothing of the run happens inside the button's event.
            if (useAsync) await Task.Yield();
            if (!HasModel) return false;
            using var previewChange = PreservePreviewDuringMeshChange();
            PrepareTransferInputs();
            if (captureThisRun) ctx.CaptureNextTransfer = true;
            captureThisRun = false;
            var capture = TransferCaseCapture.Begin(ctx, this, runLabel);
            using var _bench = BenchmarkRecorder.NewRun(ctx, runLabel,
                splitTargetsInSymmetryStep, SymmetrySplitMode);
            BenchmarkRecorder.Current?.StageBegin("pipeline");
            bool completedSuccessfully = false;
            // A run over some meshes is no forward run of the whole model for Reverse UV to reuse.
            var start = reuseForwardRunForReverse && pipelineScope == null ? TryCaptureForwardRunStart() : null;
            try
            {
                completedSuccessfully = await ExecFullPipelineCoreImpl(useAsync);
                if (completedSuccessfully && start != null) TryRecordForwardRun(start);
            }
            finally
            {
                capture?.Finish(completedSuccessfully);
                BenchmarkRecorder.Current?.StageEnd("pipeline");
                // When the pipeline aborts early (user-cancel or exception)
                // the per-mesh shellTransferResult / validation state is stale
                // from a previous run — recording it would emit misleading
                // metrics that taint sweep winners. Skip RecordMesh entirely
                // in that case; the sweep aggregator already treats cells
                // with no CSV row as failed.
                if (completedSuccessfully && BenchmarkRecorder.Current != null)
                    foreach (var e in ctx.MeshEntries)
                    {
                        // Skip excluded entries: a user-deselected mesh has
                        // stale TransferResult/ValidationReport from a prior
                        // run and would surface as a failed row in sweep
                        // aggregates even though the pipeline never touched it.
                        if (!e.include) continue;
                        BenchmarkRecorder.Current.RecordMesh(e);
                    }
            }
            if (useAsync) await BenchmarkRecorder.FinishAsync(_bench);
            return completedSuccessfully;
        }

        /// <summary>
        /// Reimport selected model inputs without precision-losing importer
        /// operations. A changed import invalidates all dependent working meshes;
        /// an already prepared import leaves completed stages intact.
        /// </summary>
        internal bool PrepareTransferInputs()
        {
            var paths = UvTransferInputPreparation.FindPaths(ctx.MeshEntries);
            if (paths.Count == 0) return false;
            using var previewChange = PreservePreviewDuringMeshChange();
            // Renderers release owned meshes before the reset destroys them. Keep
            // MeshEntry identity, inclusion and viewport state across the reimport.
            ResetWorkingMeshesToFbx(everything: true);
            uv0Reports.Clear();
            uv0Analyzed = false;
            lastSymmetrySplitLods.Clear();
            try { UvTransferInputPreparation.Reimport(ctx.MeshEntries, paths); }
            finally
            {
                // An import keeps a mesh's identity and may move its points.
                areas.Clear();
                ctx.ClearAllCaches();
                RequestRepaint?.Invoke();
            }
            return true;
        }

        /// <summary>
        /// <see cref="PrepareTransferInputs"/> as a job, for a click's run: the working chain reset in its first step,
        /// each model's import settings set and the model reimported in a step of its own (<see cref="ModelReimport"/>),
        /// the entries bound to the new import when every model is in. The click returns at once and the run goes on
        /// after the task; a Cancel ends the task cancelled, the models not reached as they were. Where no job can start
        /// (another holds the editor), the same in the caller's call. True when inputs were reimported.
        /// </summary>
        internal Task<bool> PrepareTransferInputsAsync()
        {
            var paths = UvTransferInputPreparation.FindPaths(ctx.MeshEntries);
            if (paths.Count == 0) return Task.FromResult(false);
            // Inside another job (the Prepare chain's run) its own step holds the call: prepared here.
            if (UiJob.BusyReason != null || Application.isBatchMode) return Task.FromResult(PrepareTransferInputs());
            var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            UvTransferInputPreparation.Batch batch = null;
            IDisposable previewChange = null;
            bool started = ModelReimport.Start("Prepare UV input", paths,
                () =>
                {
                    previewChange = PreservePreviewDuringMeshChange();
                    ResetWorkingMeshesToFbx(everything: true);
                    uv0Reports.Clear();
                    uv0Analyzed = false;
                    lastSymmetrySplitLods.Clear();
                    batch = new UvTransferInputPreparation.Batch(ctx.MeshEntries, paths);
                },
                outcome =>
                {
                    try
                    {
                        if (outcome == UiJobOutcome.Done && batch != null)
                        {
                            batch.Finish();
                            done.TrySetResult(true);
                        }
                        else
                        {
                            try { batch?.FinishReached(); }
                            catch (Exception ex) { UvtLog.Warn($"[UV Input] Rebinding the models already imported failed: {ex.Message}"); }
                            UvtLog.Warn($"[UV Input] Preparing the import {outcome.ToString().ToLowerInvariant()}: the run did not start. Models not reached keep their import.");
                            if (outcome != UiJobOutcome.Cancelled) runProblem = "The model could not be reimported, so the run did not start.";
                            done.TrySetCanceled();
                        }
                    }
                    catch (Exception ex) { done.TrySetException(ex); }
                    finally
                    {
                        batch?.Dispose();
                        areas.Clear();
                        ctx.ClearAllCaches();
                        previewChange?.Dispose();
                        RequestRepaint?.Invoke();
                    }
                },
                path => batch.PrepareImporter(path));
            if (!started) return Task.FromResult(PrepareTransferInputs());
            return done.Task;
        }

        /// <summary>The inputs prepared as a job when <paramref name="useAsync"/>, else in the call.</summary>
        Task<bool> PrepareTransferInputs(bool useAsync) =>
            useAsync ? PrepareTransferInputsAsync() : Task.FromResult(PrepareTransferInputs());

        void RequirePreparedTransferInputs()
        {
            if (PrepareTransferInputs()) ThrowInputsPrepared();
        }

        static void ThrowInputsPrepared()
        {
                throw new InvalidOperationException("The model was reimported with Mesh Compression, Optimize Mesh and Weld Vertices off, "
                    + "and what was made before is gone with the old import. Press Make Lightmap UVs again before Transfer to LODs.");
        }

        /// <summary>Rewind all owned working/derived meshes to their imported
        /// baseline so full-pipeline reruns cannot accumulate previous edits.</summary>
        void ResetWorkingMeshesToFbx(bool everything = false)
        {
            ClearReverseSummary();
            lastForwardRun = null;
            if (ctx?.MeshEntries == null) return;
            foreach (var e in ctx.MeshEntries)
            {
                // A run over one mesh (RegenerateMeshGroup) keeps the other meshes' results.
                if (e == null || (!everything && !InPipelineScope(e))) continue;

                e.DropUv2Results();
                RewindWorkingMesh(e);
            }

            ctx.ClearAllCaches();
            crossLodHints.Clear();
            ctx.HasRepack = false;
            ctx.HasTransfer = false;
            uv0Welded = false;
        }

        /// <summary>
        /// The entry works from its baseline again: the scene edit when there is one, else the imported mesh. The working
        /// clone (the weld's, the symmetry split's) is the tool's and goes; the imported mesh belongs to the asset
        /// database and the scene edit to Undo, so neither is ever destroyed here.
        /// </summary>
        static void RewindWorkingMesh(MeshEntry entry)
        {
            if (entry.Baseline != null)
            {
                if (entry.originalMesh != entry.fbxMesh && entry.originalMesh != entry.sceneEditMesh) DestroyWorkingMesh(ref entry.originalMesh);
                entry.originalMesh = entry.Baseline;
            }
            entry.wasWelded = entry.wasEdgeWelded = entry.wasSymmetrySplit = false;
        }

        /// <summary>
        /// Run the auto-tune full pipeline. Returns <c>true</c> when the
        /// pipeline ran end-to-end and the in-memory per-mesh state reflects
        /// the just-completed run; returns <c>false</c> when the user
        /// cancelled or a required repack failed so the caller can skip artefact recording
        /// (stale state from a prior run would otherwise be written).
        /// Renderers showing copies of one FBX mesh (<see cref="MeshInstances"/>) are
        /// processed once: the other copies sit the run out and take its result.
        /// </summary>
        async Task<bool> ExecFullPipelineCoreImpl(bool useAsync)
        {
            uv2Runs++;
            var copies = MeshInstances.Copies(ctx.MeshEntries, ctx.SourceLodIndex);
            if (pipelineScope != null)
                copies = copies.Where(kv => InPipelineScope(kv.Key) && InPipelineScope(kv.Value)).ToDictionary(kv => kv.Key, kv => kv.Value);
            foreach (var group in copies.GroupBy(kv => kv.Value))
            {
                var copied = group.Key;
                UvtLog.Info($"[Pipeline] '{copied.fbxMesh.name}': {group.Count() + 1} renderers show one FBX mesh; it is processed once, " +
                    $"on '{(copied.renderer ? copied.renderer.name : copied.fbxMesh.name)}' (LOD{copied.lodIndex}), and the others take its result.");
            }
            // The stage fingerprints count a copy as the user included it, not as the run sets it aside.
            setAsideCopies = new HashSet<MeshEntry>(copies.Keys);
            foreach (var copy in copies.Keys) copy.include = false;
            // A target of a copy's mesh group transfers from the copy's processed entry.
            copySources = copies.Where(kv => kv.Key.lodIndex == ctx.SourceLodIndex && !string.IsNullOrEmpty(kv.Key.meshGroupKey))
                .GroupBy(kv => kv.Key.meshGroupKey).ToDictionary(g => g.Key, g => g.First().Value);
            try
            {
                bool completed = await RunFullPipelineCore(useAsync);
                if (completed) ShareCopyResults(copies);
                return completed;
            }
            finally
            {
                copySources = null;
                foreach (var copy in copies.Keys) copy.include = true;
                setAsideCopies = null;
            }
        }

        /// <summary>
        /// Run Repack only on the source LOD. As in the full pipeline, renderers showing copies of
        /// one FBX mesh are packed once and the copies take the result: the file holds one mesh,
        /// so two places in the atlas for it could not both be applied.
        /// </summary>
        async Task ExecRepackOnlyAsync()
        {
            TakeModelChanges();
            if (!HasModel) return;
            uv2Runs++;
            var copies = MeshInstances.Copies(ctx.MeshEntries, ctx.SourceLodIndex)
                .Where(kv => kv.Key.lodIndex == ctx.SourceLodIndex && kv.Value.lodIndex == ctx.SourceLodIndex)
                .ToDictionary(kv => kv.Key, kv => kv.Value);
            foreach (var copy in copies.Keys) copy.include = false;
            try
            {
                var src = ctx.ForLod(ctx.SourceLodIndex);
                await (ctx.RepackPerMesh ? ExecRepackPerMeshAsync(src) : ExecRepackAsync(src));
                ShareCopyResults(copies);
            }
            finally
            {
                foreach (var copy in copies.Keys) copy.include = true;
            }
        }

        // The processed entry for each mesh group of a source-LOD copy sitting the run out.
        Dictionary<string, MeshEntry> copySources;

        // Each copy takes the result of the entry it copies: the file holds one mesh for both.
        void ShareCopyResults(Dictionary<MeshEntry, MeshEntry> copies)
        {
            foreach (var kv in copies)
            {
                MeshEntry copy = kv.Key, copied = kv.Value;
                // The working mesh too: weld and symmetry split change it without a UV result.
                ReleaseAttemptMeshes(copy);
                copy.originalMesh = !copied.originalMesh || copied.originalMesh == copied.Baseline ? copy.Baseline : CopyOf(copied.originalMesh);
                copy.wasWelded = copied.wasWelded;
                copy.wasEdgeWelded = copied.wasEdgeWelded;
                copy.wasSymmetrySplit = copied.wasSymmetrySplit;
                copy.forwardUvReference = copied.forwardUvReference;
                copy.reverseTransferJson = copied.reverseTransferJson;
                copy.shellTransferResult = copied.shellTransferResult;
                copy.validationReport = copied.validationReport;
                ProblemOf(copy, meshProblems.TryGetValue(copied, out string why) ? why : null);
                var result = copied.repackedMesh ? copied.repackedMesh : copied.transferredMesh;
                if (!result) continue;
                copy.uv2Run = copied.uv2Run;
                copy.transferSettings = copied.transferSettings;
                if (copy.lodIndex == ctx.SourceLodIndex)
                {
                    copy.repackedMesh = CopyOf(result);
                    copy.repackedAtlasWidth = copied.repackedAtlasWidth;
                    copy.repackedAtlasHeight = copied.repackedAtlasHeight;
                    copy.diagnosticPackedAtlasWidth = copied.diagnosticPackedAtlasWidth;
                    copy.diagnosticPackedAtlasHeight = copied.diagnosticPackedAtlasHeight;
                }
                else copy.transferredMesh = CopyOf(result);
            }
            if (copies.Count > 0) ctx.ClearAllCaches();

            static Mesh CopyOf(Mesh mesh)
            {
                var copy = UnityEngine.Object.Instantiate(mesh);
                copy.name = mesh.name;
                return copy;
            }
        }

        async Task<bool> RunFullPipelineCore(bool useAsync)
        {
            PrepareTransferInputs();
            string version = UnityEditor.PackageManager.PackageInfo
                .FindForAssembly(typeof(UvTransferWorkflow).Assembly)?.version ?? "0.0.0";
            UvtLog.Info($"[Pipeline] Starting full pipeline... (v{version})");
            var clock = System.Diagnostics.Stopwatch.StartNew();

            // Reset per-stage outcome state — fresh run, fresh icons. The settings each stage runs with are taken
            // here, so every way into the pipeline (the button, a captured run) can tell a result out of date later.
            ForgetRunProblems();
            if (pipelineScope == null) leftAside = null;
            for (int i = 0; i < stageOutcome.Length; i++)
            {
                stageOutcome[i] = StageStatus.Idle;
                stageSettingsAtRun[i] = StageSettings(i);
            }

            float[] separationConfigs = { 0.10f, 0.05f, 0.20f };
            // The analyzed and welded meshes, for each retry of the auto-tune to start from.
            var savedMeshes = new Dictionary<MeshEntry, Mesh>();
            using var best = new AutoTuneChoice();

            bool aborted = false, ranThrough = false;
            startedWith = ctx.MeshEntries.ToArray();
            // Open before the first stage: Cancel and the strip are there from the start, and neither a save nor
            // another tab's job begins on meshes that are half welded.
            UvProgress.Begin("Make Lightmap UVs", cancelable: true);
            try
            {
                // Idempotency: rewind every working mesh to the pristine fbx asset
                // before stage 1. Without this each re-run welds/sym-splits on top
                // of the PREVIOUS run's already-mutated working mesh — meshopt
                // re-dedups, weld re-merges, and sym-split re-cuts an already-cut
                // shell, so identical settings produce a different (degrading)
                // result every time. Resetting here makes a full-pipeline run a
                // pure function of (fbxMesh, settings).
                ResetWorkingMeshesToFbx();
                ctx.DiagnosticCapture?.StageSafe(this, "imported");
                if (useAsync) await Task.Yield();
                ThrowIfReadAgain();

                await RunInitialPipelineStages(useAsync);
                if (UvProgress.CancelRequested)
                {
                    // Analyze / Weld stopped between meshes: some are welded and some not, so every working
                    // mesh goes back to the file's, as the run found it.
                    ResetWorkingMeshesToFbx();
                    UvtLog.Warn("[Pipeline] Cancelled by user; the working meshes are the file's again.");
                    RequestRepaint?.Invoke();
                    return false;
                }
                ctx.DiagnosticCapture?.StageSafe(this, "after-analyze-weld");

                // ── Auto-tune: try multiple SymSplit configs, pick best ──
                // Save working copies so we can restore between attempts.
                using (ForwardPerformance?.Accumulated(AutoTuneMeshCopiesTiming)) await RunStageSteps(SaveStartingMeshesSteps(savedMeshes), useAsync);

                bool hasTransferTargets = HasIncludedTransferTargets(ctx.MeshEntries, ctx.SourceLodIndex);
                if (!hasTransferTargets)
                    UvtLog.Warn("[Pipeline] No included target LOD meshes; running source repack only and skipping transfer/auto-tune.");

                aborted = await RunAutoTuneAttempts(separationConfigs, savedMeshes, best, hasTransferTargets, useAsync);
                if (best.Meshes.Count > 0 && !aborted)
                    using (ForwardPerformance?.Accumulated(AutoTuneMeshCopiesTiming)) RestoreAutoTuneChoice(best);
                ctx.DiagnosticCapture?.StageSafe(this, "selected-final");
                ranThrough = true;
            }
            finally
            {
                // Recorded before the end: ending the last open operation clears the request.
                fullPipelineCancelled = UvProgress.CancelRequested;
                startedWith = null;
                EndProgress(ranThrough && !AnyStageFailed);
                foreach (var m in savedMeshes.Values) UnityEngine.Object.DestroyImmediate(m);
            }

            if (aborted)
            {
                RequestRepaint?.Invoke();
                return false;
            }
            if (separationConfigs.Length > 1 && best.ConfigIndex > 0)
                UvtLog.Info($"[Pipeline] Auto-tune: selected config #{best.ConfigIndex} " +
                    $"(sep={separationConfigs[best.ConfigIndex]:P0})");

            UvtLog.Info($"[Pipeline] Complete in {clock.Elapsed.TotalSeconds:F1} s.");
            RequestRepaint?.Invoke();
            return true;
        }

        // The operation of a run that stands on its own, with its Cancel. False inside one that is open already: that one shows
        // the progress and hears the Cancel, and whoever began it ends it.
        static bool BeginProgress(string title)
        {
            if (UvProgress.IsActive) return false;
            UvProgress.Begin(title, cancelable: true);
            return true;
        }

        // The end of a run's operation as what it came to: the strip shows no tick over a run that was cancelled or failed.
        static void EndProgress(bool made)
        {
            if (UvProgress.CancelRequested) UvProgress.Cancel();
            else if (made) UvProgress.End();
            else UvProgress.Fail("It left no result.");
        }

        bool AnyStageFailed => Array.IndexOf(stageOutcome, StageStatus.Failed) >= 0;

        async Task RunInitialPipelineStages(bool useAsync)
        {
            // 1. Analyze (skipped via Setup stage toggle)
            if (stageRunAnalyzeUv0)
            {
                stageOutcome[1] = StageStatus.Running;
                UvProgress.SetPhase(StageTitles[1], -1f);
                try
                {
                    using (ForwardPerformance?.Measure("Forward analyze UV0")) stageOutcome[1] = Ran(await RunStageSteps(AnalyzeUv0Steps(), useAsync));
                }
                catch (Exception error) { StageStopped(1, error); throw; }
            }
            else
            {
                stageOutcome[1] = StageStatus.Skipped;
                UvtLog.Info("[Pipeline] Analyze UV0 stage SKIPPED by user toggle");
            }

            // 2. Weld (skipped via Setup stage toggle)
            if (stageRunWeldUv0)
            {
                stageOutcome[2] = StageStatus.Running;
                UvProgress.SetPhase(StageTitles[2], -1f);
                try
                {
                    using (ForwardPerformance?.Measure("Forward weld UV0")) stageOutcome[2] = Ran(await RunStageSteps(WeldUv0Steps(stageWeldRunMeshopt), useAsync));
                }
                catch (Exception error) { StageStopped(2, error); throw; }
            }
            else
            {
                stageOutcome[2] = StageStatus.Skipped;
                UvtLog.Info("[Pipeline] Weld UV0 stage SKIPPED by user toggle");
            }

        }

        async Task RunSymmetryStage(float sepThresh, bool useAsync)
        {
            // 3. SymSplit (skipped via diagnostic toggle to isolate xatlas packing)
            if (!skipSymmetrySplitStep)
            {
                stageOutcome[3] = StageStatus.Running;
                try { stageOutcome[3] = Ran(await RunStageSteps(SymmetrySplitSteps(splitTargetsInSymmetryStep, sepThresh), useAsync)); }
                catch (Exception error) { StageStopped(3, error); throw; }
            }
            else
            {
                stageOutcome[3] = StageStatus.Skipped;
                UvtLog.Info(UvtLog.Category.SymSplit, "[Pipeline] SymSplit step SKIPPED by user toggle");
            }

        }

        async Task RunRepackStage(bool useAsync)
        {
            // 4. Repack (skipped via Setup stage toggle)
            if (stageRunRepack)
            {
                stageOutcome[4] = StageStatus.Running;
                try
                {
                    var src = ctx.ForLod(ctx.SourceLodIndex);
                    if (src.Count == 0)
                    {
                        stageProblems[4] = $"no mesh of LOD{ctx.SourceLodIndex} is ticked, so there is nothing to pack.";
                        UvtLog.Error($"[Pipeline] No mesh of the source LOD{ctx.SourceLodIndex} is ticked: there is nothing to repack. Tick a mesh (the list at the right of the canvas).");
                    }
                    if (ctx.RepackPerMesh) await ExecRepackPerMeshImpl(src, useAsync);
                    else                   await ExecRepackImpl(src, useAsync);
                    stageOutcome[4] = src.Count > 0 && src.All(e => e.repackedMesh != null) ? StageStatus.Success : StoppedOrFailed;
                }
                catch (Exception error) { StageStopped(4, error); throw; }
            }
            else
            {
                stageOutcome[4] = StageStatus.Skipped;
                UvtLog.Info("[Pipeline] Repack stage SKIPPED by user toggle; Transfer reads the source LOD's own UV2");
            }

        }

        async Task RunTransferStage(bool useAsync, bool hasTransferTargets)
        {
            attemptScore = default;
            // 5. Transfer (skipped via Setup stage toggle)
            // A failed Repack does not fall back to the source's own UV2; a skipped one does.
            bool hasSource = ctx.HasRepack || (!stageRunRepack && HasTransferSource());
            if (stageRunTransfer && hasSource && hasTransferTargets)
            {
                stageOutcome[5] = StageStatus.Running;
                scoringAttempt = true;
                try
                {
                    await ExecTransferAllImpl(useAsync);
                    // A cancelled transfer may have made some of its LODs: what it made is held, and it is not done.
                    stageOutcome[5] = ctx.HasTransfer && !UvProgress.CancelRequested ? StageStatus.Success : StoppedOrFailed;
                }
                catch (Exception error) { StageStopped(5, error); throw; }
                finally { scoringAttempt = false; }
            }
            else if (hasSource)
            {
                ctx.HasTransfer = false;
                stageOutcome[5] = StageStatus.Skipped;
                if (!stageRunTransfer)
                    UvtLog.Info("[Pipeline] Transfer stage SKIPPED by user toggle");
            }
            else
            {
                stageOutcome[5] = StageStatus.Skipped;
                if (stageRunTransfer && hasTransferTargets && !stageRunRepack)
                    UvtLog.Warn("[Pipeline] Transfer SKIPPED: Repack is off and a source LOD mesh has no UV0 and UV2 of its own to transfer");
            }

        }

        // A mesh a step. A mesh that is not ticked is none of the stages': it needs no copy and gets none back.
        IEnumerable<object> SaveStartingMeshesSteps(Dictionary<MeshEntry, Mesh> savedMeshes)
        {
            foreach (var e in ctx.MeshEntries.ToArray())
            {
                if (!e.include || e.originalMesh == null || !InPipelineScope(e)) continue;
                savedMeshes[e] = UnityEngine.Object.Instantiate(e.originalMesh);
                yield return null;
            }
        }

        // Puts every mesh back to how the auto-tune found it, however far the try before came.
        async Task RestoreAutoTuneStartingMeshes(Dictionary<MeshEntry, Mesh> savedMeshes, bool useAsync)
        {
            using (ForwardPerformance?.Accumulated(AutoTuneMeshCopiesTiming))
                await RunSteps(RestoreStartingMeshesSteps(savedMeshes), useAsync, toTheEnd: true);
            ThrowIfReadAgain();
        }

        IEnumerable<object> RestoreStartingMeshesSteps(Dictionary<MeshEntry, Mesh> savedMeshes)
        {
            // Before the first mesh goes: the editor may draw between two of them.
            ctx.HasRepack = false;
            ctx.HasTransfer = false;
            lastSymmetrySplitLods.Clear();
            foreach (var kv in savedMeshes)
            {
                yield return null;
                ReleaseAttemptMeshes(kv.Key);
                kv.Key.DropUv2Results();
                // An entry the context dropped while the run awaited is released by nothing any
                // more: its attempt meshes go, and it gets no working copy back.
                if (!ctx.MeshEntries.Contains(kv.Key))
                {
                    kv.Key.originalMesh = kv.Key.Baseline;
                    continue;
                }
                kv.Key.originalMesh = UnityEngine.Object.Instantiate(kv.Value);
                kv.Key.originalMesh.name = kv.Value.name;
                kv.Key.wasSymmetrySplit = false;
            }
            ctx.ClearAllCaches();
            crossLodHints.Clear();
        }

        sealed class AutoTuneChoice : IDisposable
        {
            internal AutoTuneScore Score = AutoTuneScore.Worst;
            internal int ConfigIndex;
            internal readonly Dictionary<MeshEntry, Mesh> Meshes = new Dictionary<MeshEntry, Mesh>();
            internal readonly Dictionary<MeshEntry, (Mesh mesh, uint width, uint height, uint packedWidth, uint packedHeight)> Atlases =
                new Dictionary<MeshEntry, (Mesh, uint, uint, uint, uint)>();
            internal readonly Dictionary<MeshEntry, (bool symmetrySplit, TransferValidator.ValidationReport validation, ForwardUvReference forwardReference)> States =
                new Dictionary<MeshEntry, (bool, TransferValidator.ValidationReport, ForwardUvReference)>();
            internal readonly Dictionary<MeshEntry, (Mesh transferred, GroupedShellTransfer.TransferResult tr)> Transfers = new Dictionary<MeshEntry, (Mesh, GroupedShellTransfer.TransferResult)>();

            public void Dispose()
            {
                foreach (var mesh in Meshes.Values) UnityEngine.Object.DestroyImmediate(mesh);
                foreach (var atlas in Atlases.Values) UnityEngine.Object.DestroyImmediate(atlas.mesh);
                foreach (var transfer in Transfers.Values) UnityEngine.Object.DestroyImmediate(transfer.transferred);
                Clear();
            }

            internal void Clear() { Meshes.Clear(); Atlases.Clear(); Transfers.Clear(); States.Clear(); }
        }

        /// <summary>
        /// Skips an attempt whose symmetry split reproduced an earlier attempt's
        /// working meshes. Repack and transfer are deterministic functions of
        /// those meshes, and selection needs a strict improvement, so the repeat
        /// could neither win nor stop the search. False keeps every repeat.
        /// </summary>
        internal bool reuseIdenticalAutoTuneAttempts = true;

        /// <summary>The state an executed attempt leaves for a later identical one to reproduce.</summary>
        readonly struct AutoTuneAttempt
        {
            internal readonly string inputs;
            internal readonly bool hasRepack, hasTransfer;
            internal readonly StageStatus repack, transfer;

            internal AutoTuneAttempt(string inputs, bool hasRepack, bool hasTransfer, StageStatus repack, StageStatus transfer)
            {
                this.inputs = inputs; this.hasRepack = hasRepack; this.hasTransfer = hasTransfer;
                this.repack = repack; this.transfer = transfer;
            }
        }

        /// <summary>
        /// Fingerprints what the symmetry stage can change: each included working
        /// mesh's content and its split flag. Names are excluded because retries
        /// restore "(Clone)"-suffixed copies; they only name derived meshes and
        /// logs. Unreadable meshes cannot have been split and contribute a fixed
        /// marker. Returns null, so the attempt simply runs, if hashing fails.
        /// </summary>
        async Task<string> AutoTuneInputSignature(bool useAsync)
        {
            string signature = null;
            try { await RunStageSteps(AutoTuneInputSteps(value => signature = value), useAsync); }
            catch (Exception error) when (!(error is OperationCanceledException))
            {
                UvtLog.Warn($"[Pipeline] Auto-tune input could not be fingerprinted; the attempt runs in full: {error.Message}");
            }
            return signature;
        }

        // Vertices read before they are hashed: small meshes together, so each does not cost the editor's frame.
        const int SignatureBatchVertices = 250000;

        // The arrays are read here a mesh a step, and hashed as work of their own in the same order.
        IEnumerable<object> AutoTuneInputSteps(Action<string> over)
        {
            using var hash = new TransferMeshSnapshot.ContentHash();
            var read = new List<Action>();
            int vertices = 0;
            foreach (var e in ctx.MeshEntries.ToArray())
            {
                if (!e.include) continue;
                int split = e.wasSymmetrySplit ? 1 : 0;
                var mesh = e.originalMesh;
                read.Add(() => hash.Add(split));
                if (mesh != null && mesh.isReadable)
                {
                    read.Add(hash.Adding(mesh));
                    vertices += mesh.vertexCount;
                }
                else read.Add(() => hash.Add(-1));
                if (vertices < SignatureBatchVertices)
                {
                    yield return null;
                    continue;
                }
                yield return HashAll(read);
                read = new List<Action>();
                vertices = 0;
            }
            yield return HashAll(read);
            over(hash.Finish());

            static Action HashAll(List<Action> all) => () => all.ForEach(add => add());
        }

        // A Cancel asked for since the last look: said in the log, once, where the run ends on it.
        static bool AutoTuneCancelled()
        {
            if (!UvProgress.CancelRequested) return false;
            UvtLog.Warn("[Pipeline] Auto-tune cancelled by user.");
            return true;
        }

        async Task<bool> RunAutoTuneAttempts(float[] separationConfigs, Dictionary<MeshEntry, Mesh> savedMeshes,
            AutoTuneChoice best, bool hasTransferTargets, bool useAsync)
        {
            var attempts = new List<AutoTuneAttempt>(separationConfigs.Length);
            for (int ci = 0; ci < separationConfigs.Length; ci++)
            {
                float sepThresh = separationConfigs[ci];

                // The phase of the stage the try begins with: the one before it is the last try's.
                UvProgress.SetPhase(skipSymmetrySplitStep ? null : StageTitles[3], (float)ci / separationConfigs.Length,
                    $"Try {ci + 1} of {separationConfigs.Length}: mirrored halves {UiNumber.Of(100.0 * sepThresh, "0")} % of an island apart");
                if (AutoTuneCancelled()) return true;

                if (ci > 0)
                {
                    UvtLog.Info($"[Pipeline] Auto-tune retry #{ci} (separation={sepThresh:P0})...");
                    await RestoreAutoTuneStartingMeshes(savedMeshes, useAsync);
                }

                using (ForwardPerformance?.Accumulated("Forward symmetry split")) await RunSymmetryStage(sepThresh, useAsync);
                ctx.DiagnosticCapture?.StageSafe(this, $"attempt-{ci}-symmetry-separation-{sepThresh:R}");
                if (AutoTuneCancelled())
                {
                    // The split may have stopped between meshes: every mesh goes back to how the stage found it.
                    await RestoreAutoTuneStartingMeshes(savedMeshes, useAsync);
                    return true;
                }
                string inputs = null;
                if (reuseIdenticalAutoTuneAttempts && hasTransferTargets && separationConfigs.Length > 1)
                    using (ForwardPerformance?.Accumulated("Forward auto-tune input signature")) inputs = await AutoTuneInputSignature(useAsync);
                int repeated = inputs == null ? -1 : attempts.FindIndex(a => a.inputs == inputs);
                if (repeated >= 0)
                {
                    // The executed attempt's repack/transfer flags are what this
                    // one would have produced; the chosen meshes are restored later.
                    var same = attempts[repeated];
                    ctx.HasRepack = same.hasRepack; ctx.HasTransfer = same.hasTransfer;
                    stageOutcome[4] = same.repack; stageOutcome[5] = same.transfer;
                    attempts.Add(same);
                    UvtLog.Info($"[Pipeline] Config #{ci} (sep={sepThresh:P0}) repeats config #{repeated}'s " +
                        "symmetry split; its repack, transfer and evaluation are reused.");
                    if (AutoTuneCancelled()) return true;
                    continue;
                }
                using (ForwardPerformance?.Accumulated("Forward repack")) await RunRepackStage(useAsync);
                ctx.DiagnosticCapture?.StageSafe(this, $"attempt-{ci}-repack");
                if (AutoTuneCancelled()) return true;
                if (stageOutcome[4] == StageStatus.Failed)
                {
                    await RestoreAutoTuneStartingMeshes(savedMeshes, useAsync);
                    stageOutcome[5] = StageStatus.Skipped;
                    UvtLog.Error("[Pipeline] Repack failed for one or more included source meshes; transfer and auto-tune stopped.");
                    return true;
                }
                using (ForwardPerformance?.Accumulated("Forward transfer")) await RunTransferStage(useAsync, hasTransferTargets);
                ctx.DiagnosticCapture?.StageSafe(this, $"attempt-{ci}-transfer");
                // Judged by the LODs it reached, a try stopped part-way would seem better than a whole one.
                if (AutoTuneCancelled()) return true;
                attempts.Add(new AutoTuneAttempt(inputs, ctx.HasRepack, ctx.HasTransfer, stageOutcome[4], stageOutcome[5]));

                if (!hasTransferTargets)
                    break;

                bool perfect;
                using (ForwardPerformance?.Accumulated("Forward auto-tune evaluation")) perfect = await EvaluateAutoTuneChoice(best, ci, sepThresh, useAsync);
                // The copies of the best try may have stopped between meshes: there is no whole choice to put back.
                if (AutoTuneCancelled()) return true;
                if (perfect) break;
            }
            return false;
        }

        async Task<bool> EvaluateAutoTuneChoice(AutoTuneChoice best, int ci, float sepThresh, bool useAsync)
        {
            // Judge the attempt by the defects its targets actually carry: collapsed
            // and invalid UV faces and overlap area from each target's final
            // quality, before the shell-level counters and vertex coverage.
            var totals = GetTransferTotals(ctx.MeshEntries.Where(InPipelineScope));
            float coverage = totals.vertices > 0 ? (float)totals.transferred / totals.vertices : 0f;
            var score = attemptScore;
            score.rejectedShells = totals.rejected; score.overlapsFixed = totals.overlaps; score.coverage = coverage;

            UvtLog.Info($"[Pipeline] Config #{ci} (sep={sepThresh:P0}): {score}");

            if (score.IsBetterThan(best.Score))
            {
                best.Score = score;
                best.ConfigIndex = ci;
                using (ForwardPerformance?.Accumulated(AutoTuneMeshCopiesTiming)) await RunStageSteps(CaptureAutoTuneChoiceSteps(best), useAsync);
            }

            if (!score.Perfect) return false;
            if (ci > 0) UvtLog.Info($"[Pipeline] Perfect result on config #{ci}, stopping.");
            return true;
        }

        // The ticked meshes as the best try left them, a mesh a step.
        IEnumerable<object> CaptureAutoTuneChoiceSteps(AutoTuneChoice best)
        {
            best.Dispose();
            foreach (var e in ctx.MeshEntries.ToArray())
            {
                if (!e.include || !InPipelineScope(e)) continue;
                if (e.originalMesh != null)
                    best.Meshes[e] = UnityEngine.Object.Instantiate(e.originalMesh);
                if (e.repackedMesh != null)
                    best.Atlases[e] = (UnityEngine.Object.Instantiate(e.repackedMesh), e.repackedAtlasWidth, e.repackedAtlasHeight,
                        e.diagnosticPackedAtlasWidth, e.diagnosticPackedAtlasHeight);
                best.States[e] = (e.wasSymmetrySplit, e.validationReport, e.forwardUvReference);
                if (e.transferredMesh != null)
                    best.Transfers[e] = (UnityEngine.Object.Instantiate(e.transferredMesh),
                        e.shellTransferResult);
                yield return null;
            }
        }

        void RestoreAutoTuneChoice(AutoTuneChoice best)
        {
            foreach (var kv in best.Meshes)
            {
                ReleaseAttemptMeshes(kv.Key);
                kv.Key.originalMesh = kv.Value;
                kv.Key.originalMesh.name = kv.Value.name;
            }
            foreach (var kv in best.Atlases)
            {
                kv.Key.repackedMesh = kv.Value.mesh;
                kv.Key.repackedAtlasWidth = kv.Value.width;
                kv.Key.repackedAtlasHeight = kv.Value.height;
                kv.Key.diagnosticPackedAtlasWidth = kv.Value.packedWidth;
                kv.Key.diagnosticPackedAtlasHeight = kv.Value.packedHeight;
            }
            foreach (var kv in best.Transfers)
            {
                kv.Key.transferredMesh = kv.Value.transferred;
                kv.Key.shellTransferResult = kv.Value.tr;
            }
            foreach (var kv in best.States)
            {
                kv.Key.wasSymmetrySplit = kv.Value.symmetrySplit;
                kv.Key.validationReport = kv.Value.validation;
                kv.Key.forwardUvReference = kv.Value.forwardReference;
            }
            ctx.ClearAllCaches();
            crossLodHints.Clear();
            // Ownership has moved to the entries. Cancel/error paths instead
            // dispose the still-owned snapshot when the pipeline scope exits.
            best.Clear();
        }

        static void ReleaseAttemptMeshes(MeshEntry entry)
        {
            entry.forwardUvReference=null;
            DestroyWorkingMesh(ref entry.transferredMesh);
            DestroyWorkingMesh(ref entry.repackedMesh);
            if (entry.originalMesh != entry.fbxMesh && entry.originalMesh != entry.sceneEditMesh) DestroyWorkingMesh(ref entry.originalMesh);
        }

        // Async entry — button-click path. Editor main thread is free during
        // xatlas pack so the inline progress strip keeps repainting and Unity
        // never shows the "Hold on / Waiting for Unity's code…" busy dialog.
        Task ExecRepackAsync(List<MeshEntry> entries) => ExecRepackImpl(entries, useAsync: true);

        async Task ExecRepackImpl(List<MeshEntry> entries, bool useAsync)
        {
            if (entries.Count == 0) return;
            ClearReverseSummary();
            if (useAsync) await PrepareTransferInputsAsync();
            using var previewChange = PreservePreviewDuringMeshChange();
            PrepareTransferInputs();
            using var _bench = BenchmarkRecorder.NewRun(ctx, "Repack",
                splitTargetsInSymmetryStep, SymmetrySplitMode);
            bool ownsSession = _bench is BenchmarkRecorder;
            bool ownsProgress = BeginProgress(RepackTitle(entries.Count));
            BenchmarkRecorder.Current?.StageBegin("repack");
            bool ran = false;
            try
            {
                await ExecRepackCoreImpl(entries, useAsync);
                ran = true;
            }
            finally
            {
                BenchmarkRecorder.Current?.StageEnd("repack");
                if (ownsSession && BenchmarkRecorder.Current != null)
                    foreach (var e in entries)
                        BenchmarkRecorder.Current.RecordMesh(e);
                if (ownsProgress) EndProgress(ran && entries.All(e => e.repackedMesh != null));
                if (useAsync) await BenchmarkRecorder.FinishAsync(_bench);
            }
        }

        static string RepackTitle(int meshes) => $"{StageTitles[4]} ({meshes} mesh{(meshes == 1 ? "" : "es")})";

        // Interactive work yields to the editor. Sweep/benchmark runs use an already
        // completed task so their synchronous host never waits on the editor context.
        static Task<RepackResult[]> RepackMeshes(Mesh[] meshes, RepackOptions options, bool useAsync)
        {
            if (useAsync) return XatlasRepack.RepackMultiAsync(meshes, options);
            return Task.FromResult(XatlasRepack.RepackMulti(meshes, options));
        }

        // The collapsed shells of a mesh this small are looked for within a step; on a worker each mesh would cost a frame more.
        const int CutsInStepVertices = 1024;
        const string PreparingIslands = "Preparing the islands";

        // What a pack gives back when a Cancel came before it began: a result a mesh, none of them a failure.
        static RepackResult[] CancelledRepack(int count) =>
            Enumerable.Repeat(new RepackResult { cancelled = true, error = "cancelled" }, count).ToArray();

        async Task ExecRepackCoreImpl(List<MeshEntry> entries, bool useAsync)
        {
            uint resolvedResolution = (uint)SanitizeAtlasResolution(ctx.AtlasResolution);
            double densityResolution = 0;
            if (ctx.RepackResolutionMode == ResolutionMode.AutoFromTexelDensity)
            {
                var areaMeshes = entries.Where(e => e.originalMesh != null)
                                        .Select(e => e.originalMesh).ToList();
                double area = CacheAreaPreview(areaMeshes, areas.Total(areaMeshes));
                densityResolution = MeshAreaHelper.DensityResolution(area, ctx.LightmapDensity, ctx.TargetUvCoverage);
                resolvedResolution = MeshAreaHelper.PowerOfTwoResolution(densityResolution);
                // Charts that overflow this side with their padding are packed at the requested
                // density instead, in the atlas they need (see RepackOptions.densityResolution).
                UvtLog.Info(
                    $"[Repack] Auto-resolution: area={area:F2} m², density={ctx.LightmapDensity:F2} tex/m, " +
                    $"coverage={ctx.TargetUvCoverage:F2} → {resolvedResolution} px, more if its charts and padding overflow it");
            }
            // Stamp the recorder with the resolution xatlas will actually use,
            // not the raw UI value — relevant for AutoFromTexelDensity mode
            // where the resolved value can differ by an octave from the user
            // setting.
            BenchmarkRecorder.Current?.SetResolvedAtlasResolution((int)resolvedResolution);
            int safeShellPadding = SanitizePadding(ctx.ShellPaddingPx);
            int safeBorderPadding = SanitizePadding(ctx.BorderPaddingPx);
            UvtLog.Info($"[Repack] {entries.Count} meshes, res={resolvedResolution}, pad={safeShellPadding}, bdr={safeBorderPadding}");
            var validEntries = new List<MeshEntry>();
            var meshCopies = new List<Mesh>();
            foreach (var e in entries)
            {
                DropRepackResult(e);
                ProblemOf(e, null);
                if (e.originalMesh == null) continue;
                var uv0 = e.originalMesh.uv;
                if (uv0 == null || uv0.Length == 0)
                {
                    ProblemOf(e, NoTextureUv);
                    UvtLog.Warn("[Repack] " + e.renderer.name + ": no UV0");
                    continue;
                }
                // Handed to the shared pack, a mesh with no face at all fails it for every other mesh, or crashes it.
                if (!SubmeshTopology.HasFaces(e.originalMesh))
                {
                    ProblemOf(e, NoFaces);
                    UvtLog.Warn($"[Repack] {e.renderer.name}: {NoFaces}. It is left out of the lightmap.");
                    continue;
                }
                var cp = UnityEngine.Object.Instantiate(e.originalMesh);
                cp.name = e.originalMesh.name + "_repack";
                validEntries.Add(e);
                meshCopies.Add(cp);
            }
            if (meshCopies.Count == 0)
            {
                ctx.HasRepack = ctx.MeshEntries.Any(e => e.repackedMesh != null);
                return;
            }

            var opts = RepackOptions.Default;
            opts.resolution = resolvedResolution;
            opts.padding = (uint)safeShellPadding;
            // Border pixels are applied after conversion to the final square lightmap domain.
            opts.borderPadding = 0;
            opts.bruteForce = ctx.XatlasBruteForce;
            opts.rotateCharts = ctx.XatlasRotateCharts;
            opts.rotateChartsToAxis = ctx.XatlasRotateChartsToAxis;
            opts.normalizeTexelDensity = ctx.NormalizeTexelDensity;
            opts.reparameterizeStretchedShells = ctx.ReparameterizeStretchedShells;
            opts.stretchThreshold = ctx.StretchThreshold;
            opts.arapIterations = ctx.ArapIterations;
            opts.targetUvCoverage = ctx.TargetUvCoverage;
            opts.postPackDensityCorrection = ctx.PostPackDensityCorrection;
            opts.internalOversample = ctx.InternalOversample > 0 ? ctx.InternalOversample : 1;
            opts.maxChartSize = ctx.XatlasMaxChartSize;
            opts.bilinear = ctx.XatlasBilinear;
            opts.blockAlign = ctx.XatlasBlockAlign;
            opts.texelsPerUnit = ctx.XatlasTexelsPerUnit;
            opts.densityResolution = (float)densityResolution;

            var originalUv0 = new List<SourceTextureUvMetric.OriginalUv0>();
            // Per entry: the mesh a welded copy stands in for during the pack, and each of its vertices in that copy.
            var standsFor = new Mesh[meshCopies.Count];
            RepackResult[] results;
            try {
                try {
                    for (int i = 0; i < meshCopies.Count; ++i) {
                        // A mesh's cuts and joins a step: the editor gets its frame between meshes.
                        if (useAsync && i > 0)
                        {
                            await Task.Yield();
                            ThrowIfDropped(validEntries);
                        }
                        if (UvProgress.CancelRequested) break;
                        UvProgress.SetPhase(PreparingIslands, (float)i / meshCopies.Count, meshCopies[i].name);
                        var metric = SourceTextureUvMetric.Resolve(validEntries[i].renderer, validEntries[i].previewTexture, meshCopies[i]);
                        if (ctx.CorrectSourceTextureAspect && metric.conflictingAspects)
                            UvtLog.Warn(UvtLog.Category.Repack, $"[TextureAspect] '{meshCopies[i].name}': {metric.reason}");
                        // None of the cuts and joins below carries lines or points: such a mesh is packed as it is.
                        if (!SubmeshTopology.OnlyFaces(meshCopies[i]))
                            UvtLog.Warn(UvtLog.Category.Repack, $"[Repack] '{meshCopies[i].name}' has a submesh of lines or points: packed without cutting or joining its UV0 shells.");
                        // A collapsed UV0 shell that faces more than one way (the walls of a hole), and a
                        // collapsed strip extruded from a chart (a door frame's lip), are cut into pieces
                        // that each face one way before anything reads its charts.
                        var collapsed = await UvCollapsedShellCuts.CopyForRepackAsync(meshCopies[i],
                            useAsync && meshCopies[i].vertexCount > CutsInStepVertices);
                        if (collapsed)
                        {
                            UnityEngine.Object.DestroyImmediate(meshCopies[i]);
                            meshCopies[i] = collapsed;
                        }
                        UvMirrorUnfold.Unfolded unfolded = null;
                        var joins = (ctx.UnfoldMirroredUvShells ? UvMirrorUnfold.Joins.Mirrored : 0)
                            | (ctx.SewCutUvShells ? UvMirrorUnfold.Joins.Cut : 0);
                        var scale = ctx.CorrectSourceTextureAspect && !metric.conflictingAspects ? metric.uvScale : Vector2.one;
                        if (joins != 0)
                        {
                            // Narrow junctions are cut in the joined layout: sewn pieces show them only once they are one island.
                            unfolded = await UvMirrorUnfold.CopyForRepack(meshCopies[i], scale, joins, ctx.CutNarrowUvJunctions, useAsync);
                            if (unfolded != null)
                            {
                                // The mesh the copy stands in for waits for its lightmap; with mirror lines welded, that is the copy made so.
                                if (unfolded.standsIn && !unfolded.kept) standsFor[i] = meshCopies[i];
                                else UnityEngine.Object.DestroyImmediate(meshCopies[i]);
                                if (unfolded.kept) standsFor[i] = unfolded.kept;
                                meshCopies[i] = unfolded.mesh;
                            }
                        }
                        if (unfolded == null && ctx.CutNarrowUvJunctions)
                        {
                            var cut = await UvJunctionCuts.CopyForRepackAsync(meshCopies[i], scale, useAsync);
                            if (cut)
                            {
                                UnityEngine.Object.DestroyImmediate(meshCopies[i]);
                                meshCopies[i] = cut;
                            }
                        }
                        var saved = metric.PrepareTemporaryMesh(meshCopies[i], ctx.CorrectSourceTextureAspect);
                        originalUv0.Add(saved);
                        // The pack reads the unfolded layout; UV0 as authored comes back with the rest in finally.
                        if (unfolded != null && saved.Dimension >= 2)
                        {
                            saved.modified = true;
                            meshCopies[i].uv = unfolded.uv;
                        }
                    }
                    // Asked again after the last mesh: a Cancel that came while it was prepared starts no pack.
                    results = UvProgress.CancelRequested ? CancelledRepack(meshCopies.Count) : await RepackMeshes(meshCopies.ToArray(), opts, useAsync);
                    ThrowIfDropped(validEntries);
                }
                catch (OperationCanceledException) when (UvProgress.CancelRequested && validEntries.TrueForAll(ctx.MeshEntries.Contains))
                {
                    // A Cancel while a mesh's cuts or joins are looked for ends as one during the pack does: no mesh has a result.
                    results = CancelledRepack(meshCopies.Count);
                }
                finally {
                    for (int i = 0; i < originalUv0.Count; ++i)
                        if (meshCopies[i] != null) originalUv0[i].Restore(meshCopies[i]);
                }
                // The lightmap packed on a welded copy goes to the mesh it stood in for, which is the result.
                for (int i = 0; i < meshCopies.Count; ++i)
                {
                    if (!standsFor[i]) continue;
                    // A failed pack leaves the mesh as it was; the loop below drops it with its error.
                    var taken = results[i].ok ? UvMirrorUnfold.TakeLightmap(standsFor[i], meshCopies[i]) : standsFor[i];
                    UnityEngine.Object.DestroyImmediate(meshCopies[i]);
                    meshCopies[i] = taken;
                    if (taken != standsFor[i]) UnityEngine.Object.DestroyImmediate(standsFor[i]);
                    standsFor[i] = null;
                }
            }
            catch {
                foreach (var copy in meshCopies) if (copy) UnityEngine.Object.DestroyImmediate(copy);
                foreach (var kept in standsFor) if (kept) UnityEngine.Object.DestroyImmediate(kept);
                throw;
            }
            uint packedResolution = 0;
            // Copies below this index belong to an entry or are destroyed; the rest are still this method's.
            int handedOver = 0;
            var slice = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                for (int i = 0; i < validEntries.Count; i++)
                {
                    // Each mesh is finished whole or not begun: the editor gets its frame between two of them.
                    if (useAsync && slice.Elapsed.TotalSeconds > UiJob.SliceSeconds)
                    {
                        await Task.Yield();
                        ThrowIfDropped(validEntries);
                        slice.Restart();
                    }
                    if (!results[i].ok)
                    {
                        // A cancel request is the user's choice, not a failure of the pack.
                        if (results[i].cancelled) UvtLog.Warn("[Repack] " + validEntries[i].renderer.name + ": cancelled");
                        else
                        {
                            ProblemOf(validEntries[i], results[i].error);
                            UvtLog.Error("[Repack] " + validEntries[i].renderer.name + ": " + results[i].error);
                        }
                        UnityEngine.Object.DestroyImmediate(meshCopies[i]);
                        handedOver = i + 1;
                        validEntries[i].repackedAtlasWidth = 0;
                        validEntries[i].repackedAtlasHeight = 0;
                        continue;
                    }
                    validEntries[i].repackedMesh = meshCopies[i];
                    validEntries[i].uv2Run = uv2Runs;
                    handedOver = i + 1;
                    uint side = SourceTextureUvMetric.NormalizePackedLightmap(meshCopies[i], results[i].atlasWidth, results[i].atlasHeight);
                    uint atlas = results[i].resolution > 0 ? results[i].resolution : resolvedResolution;
                    packedResolution = Math.Max(packedResolution, atlas);
                    XatlasRepack.ApplyBorderInset(meshCopies[i], safeBorderPadding, atlas > 0 ? atlas : side);
                    validEntries[i].diagnosticPackedAtlasWidth = results[i].atlasWidth;
                    validEntries[i].diagnosticPackedAtlasHeight = results[i].atlasHeight;
                    validEntries[i].repackedAtlasWidth = side;
                    validEntries[i].repackedAtlasHeight = side;
                }
            }
            catch
            {
                // A copy that failed while it was finished stays with its entry; the ones after it have no owner yet.
                for (int i = handedOver; i < meshCopies.Count; i++)
                    if (meshCopies[i]) UnityEngine.Object.DestroyImmediate(meshCopies[i]);
                throw;
            }
            BenchmarkRecorder.Current?.SetResolvedAtlasResolution((int)packedResolution);

            // HasRepack gates the buttons that save and show UV2, so it must mean "a repacked mesh
            // exists right now", not "a repack was attempted". Setting it
            // unconditionally let a failed or cancelled run leave the button
            // enabled, applying the original UV2 to the FBX. Derive it from the
            // entries instead — per-mesh grouping calls this once per group, so a
            // later failing group must not erase an earlier group's success.
            ctx.HasRepack = ctx.MeshEntries.Any(e => e.repackedMesh != null);
            ctx.ClearAllCaches();
            RequestRepaint?.Invoke();
        }

        Task ExecRepackPerMeshAsync(List<MeshEntry> entries) => ExecRepackPerMeshImpl(entries, useAsync: true);

        async Task ExecRepackPerMeshImpl(List<MeshEntry> entries, bool useAsync)
        {
            if (entries.Count == 0) return;
            if (useAsync) await PrepareTransferInputsAsync();
            PrepareTransferInputs();
            var groups = new Dictionary<string, List<MeshEntry>>();
            foreach (var e in entries)
            {
                string key = e.meshGroupKey ?? e.renderer.name;
                if (!groups.ContainsKey(key)) groups[key] = new List<MeshEntry>();
                groups[key].Add(e);
            }
            // One operation around all the packs: a pack that ended its own would take the Cancel with it, and the next would
            // start as if none had been asked. Open only now: with one open, the inputs are not prepared as a job.
            bool ownsProgress = BeginProgress(RepackTitle(entries.Count)), ran = false;
            try
            {
                foreach (var kv in groups)
                {
                    // After Cancel no further mesh starts its repack, and none keeps an earlier run's.
                    if (UvProgress.CancelRequested) { DropRepackResults(kv.Value); continue; }
                    await ExecRepackImpl(kv.Value, useAsync);
                }
                ran = true;
            }
            finally
            {
                if (ownsProgress) EndProgress(ran && entries.All(e => e.repackedMesh != null));
            }
        }

        /// <summary>
        /// Drops the repack results of a group a cancelled run did not reach, as its repack would
        /// have before starting: an earlier run's atlas must not pass for this run's.
        /// </summary>
        void DropRepackResults(List<MeshEntry> entries)
        {
            foreach (var e in entries) DropRepackResult(e);
            ctx.HasRepack = ctx.MeshEntries.Any(e => e.repackedMesh != null);
            ctx.ClearAllCaches();
        }

        /// <summary>
        /// Drops an entry's previous repack before a new one: otherwise a failed or cancelled
        /// re-run leaves a stale repackedMesh that Save UV2 would write to the FBX (and the
        /// successful path used to overwrite the reference, leaking the old mesh).
        /// </summary>
        void DropRepackResult(MeshEntry e)
        {
            if (e.repackedMesh != null)
            {
                UnityEngine.Object.DestroyImmediate(e.repackedMesh);
                e.repackedMesh = null;
            }
            if (!string.IsNullOrEmpty(e.reverseTransferJson))
            {
                DestroyWorkingMesh(ref e.transferredMesh);
                e.reverseTransferJson = null;
                e.shellTransferResult = null; e.validationReport = null;
            }
            e.repackedAtlasWidth = 0;
            e.repackedAtlasHeight = 0;
            // Also when no new pack comes of it: what the LODs took from the atlas before is older than this from now on.
            e.uv2Run = uv2Runs;
        }

        Task ExecTransferAllAsync() => ExecTransferAllImpl(useAsync: true);

        bool HasForwardSourceAtlas()
        {
            var sources=ctx.ForLod(ctx.SourceLodIndex);
            return sources.Count>0 && sources.All(e=>e.repackedMesh!=null);
        }

        /// <summary>
        /// Whether Transfer has a source UV2 for every source entry: its repacked atlas, or
        /// its own UV2 (an authored lightmap unwrap read without Repack).
        /// </summary>
        bool HasTransferSource() => HaveUv2ToGive(ctx.ForLod(ctx.SourceLodIndex));

        static bool HaveUv2ToGive(List<MeshEntry> sources)
        {
            return sources.Count>0 && sources.All(e=>e.repackedMesh!=null || HasOwnUv2(e));
        }

        // An edge-welded mesh kept one vertex's UV2 where only its UV2 had a seam: not its own UV2 any more.
        // Transfer matches by the source's UV0 shells, so it needs UV0 as well (HasSourceUvChannels).
        static bool HasOwnUv2(MeshEntry e) => e.originalMesh && string.IsNullOrEmpty(e.reverseTransferJson) && !e.wasEdgeWelded
            && e.originalMesh.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.TexCoord0)
            && e.originalMesh.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.TexCoord1);

        /// <summary>
        /// A readable working copy of each source Transfer reads with its own UV2: an imported
        /// mesh without Read/Write cannot supply its vertices and UV channels. That UV2 must lie
        /// inside [0,1] (<see cref="RequireOwnUv2InsideUnit"/>).
        /// </summary>
        void PrepareOwnUv2Sources(List<MeshEntry> sources)
        {
            foreach (var source in sources)
            {
                if (source.repackedMesh != null || !HasOwnUv2(source)) continue;
                EnsureTransferWorkingMesh(source);
                RequireOwnUv2InsideUnit(source.originalMesh.uv2, $"'{source.originalMesh.name}' LOD{source.lodIndex}", SourceAtlasSide(source));
            }
        }

        /// <summary>
        /// Refuses a source's own UV2 that lies outside [0,1] past half a texel at
        /// <paramref name="atlasSide"/>: its LODs follow it out, and the unit clamp at publication
        /// would squash every face past the edge. Rounding past the edge is clamped as usual.
        /// </summary>
        internal static void RequireOwnUv2InsideUnit(Vector2[] uv2, string label, int atlasSide)
        {
            float overshoot = 0f; int outside = 0;
            var min = new Vector2(float.PositiveInfinity, float.PositiveInfinity);
            var max = new Vector2(float.NegativeInfinity, float.NegativeInfinity);
            foreach (var uv in uv2)
            {
                min = Vector2.Min(min, uv); max = Vector2.Max(max, uv);
                float distance = XatlasRepack.UnitOvershoot(uv);
                if (distance <= 0f) continue;
                ++outside; overshoot = Mathf.Max(overshoot, distance);
            }
            if (!XatlasRepack.ClampSquashes(overshoot, (uint)Math.Max(1, atlasSide))) return;
            throw new InvalidOperationException($"{label}: its own UV2 lies outside the lightmap's square, [0,1] (U {UiNumber.Of(min.x, "F3")}..{UiNumber.Of(max.x, "F3")}, V {UiNumber.Of(min.y, "F3")}..{UiNumber.Of(max.y, "F3")}; "
                + $"{outside} vertices, up to {UiNumber.Of(overshoot * atlasSide, "F1")} px at {atlasSide} px). The other LODs would be pressed flat against its edge. "
                + "Switch Repack Islands on in Fine-tuning to lay the lightmap UV out inside it.");
        }

        /// <summary>A source entry whose own UV2 Transfer reads because the pipeline runs without Repack.</summary>
        bool ReadsOwnUv2(MeshEntry e) => !stageRunRepack && e.lodIndex == ctx.SourceLodIndex && HasOwnUv2(e);

        /// <summary>
        /// The atlas side a source's UV2 is measured at in texels: its repacked atlas, else, for
        /// its own UV2, the side Repack would pack it at (its mesh group alone with Per-mesh repack).
        /// </summary>
        int SourceAtlasSide(MeshEntry src)
        {
            int packed=(int)Math.Max(src.repackedAtlasWidth,src.repackedAtlasHeight);
            if (packed>0) return packed;
            if (ctx.RepackResolutionMode!=ResolutionMode.AutoFromTexelDensity) return SanitizeAtlasResolution(ctx.AtlasResolution);
            var meshes=ctx.ForLod(ctx.SourceLodIndex)
                .Where(e=>e.originalMesh!=null && (!ctx.RepackPerMesh || e.meshGroupKey==src.meshGroupKey))
                .Select(e=>e.originalMesh).ToList();
            return (int)MeshAreaHelper.ComputeAutoResolution(areas.Total(meshes),
                ctx.LightmapDensity,ctx.TargetUvCoverage);
        }

        static void RequireForwardSourceAtlas(List<MeshEntry> sources)
        {
            if (sources.Any(e=>!e.repackedMesh && !string.IsNullOrEmpty(e.reverseTransferJson)))
                throw new InvalidOperationException($"The lightmap UV of LOD{sources[0].lodIndex} was made by Reverse UV, which " + TransferToLods
                    + " cannot start from. Press Make Lightmap UVs, or " + RepackOnly + " first.");
        }

        async Task ExecTransferAllImpl(bool useAsync)
        {
            using var previewChange = PreservePreviewDuringMeshChange();
            if (useAsync && await PrepareTransferInputsAsync()) ThrowInputsPrepared();
            RequirePreparedTransferInputs();
            RequireForwardSourceAtlas(ctx.ForLod(ctx.SourceLodIndex));
            PrepareOwnUv2Sources(ctx.ForLod(ctx.SourceLodIndex));
            var capture = TransferCaseCapture.Begin(ctx, this, "TransferAll");
            using var _bench = BenchmarkRecorder.NewRun(ctx, "TransferAll",
                splitTargetsInSymmetryStep, SymmetrySplitMode);
            bool ownsSession = _bench is BenchmarkRecorder;
            int targetLodCount = 0;
            for (int li = 0; li < ctx.LodCount; li++)
                if (li != ctx.SourceLodIndex) targetLodCount++;
            bool ownsProgress = BeginProgress($"{TransferToLods} ({targetLodCount} LOD{(targetLodCount == 1 ? "" : "s")})");
            BenchmarkRecorder.Current?.StageBegin("transfer");
            // Mirrors the completedSuccessfully guard in ExecFullPipelineImpl:
            // when the transfer loop is cancelled or aborts early, LODs we
            // didn't actually process keep their stale shellTransferResult /
            // validation data from a prior run. RecordMesh on those entries
            // would emit benchmark rows that misrepresent this run. Set the
            // flag only after the loop reaches its natural end.
            bool completedSuccessfully = false, noTargets = false;
            try
            {
                if (!HasIncludedTransferTargets(ctx.MeshEntries, ctx.SourceLodIndex))
                {
                    noTargets = true;
                    ctx.HasTransfer = false;
                    UvtLog.Warn("[Transfer] No included target LOD meshes; transfer skipped.");
                    RequestRepaint?.Invoke();
                    return;
                }

                DropTransferResults();
                crossLodHints.Clear();
                transferSources = new GroupedShellTransfer.TransferSourceCache();
                foreach (var source in ctx.ForLod(ctx.SourceLodIndex).Where(e => e.repackedMesh == null && HasOwnUv2(e)))
                    UvtLog.Info($"[Transfer] '{source.originalMesh.name}' LOD{source.lodIndex} has no repacked atlas; Transfer reads its own UV2 "
                        + $"(texel tolerances at {SourceAtlasSide(source)} px)");
                await TransferTargetLods(useAsync, targetLodCount);
                completedSuccessfully = !UvProgress.CancelRequested;
                RequestRepaint?.Invoke();
            }
            finally
            {
                transferSources = null;
                // "A transferred mesh exists now", as HasRepack: with none, there is nothing to save.
                // After a Cancel or an error too: the LODs it reached hold theirs.
                if (!noTargets) ctx.HasTransfer = ctx.MeshEntries.Any(e => e.transferredMesh != null);
                capture?.Finish(completedSuccessfully);
                BenchmarkRecorder.Current?.StageEnd("transfer");
                if (completedSuccessfully && ownsSession) RecordIncludedTransferMeshes();
                if (ownsProgress) EndProgress(noTargets || (completedSuccessfully && ctx.HasTransfer));
                if (useAsync) await BenchmarkRecorder.FinishAsync(_bench);
            }
        }

        /// <summary>
        /// Drops the UV2 the ticked target meshes took from an earlier layout before a new transfer: a mesh that a cancelled
        /// or failed run does not reach would keep coordinates of an atlas that is gone, and a save would write them.
        /// </summary>
        void DropTransferResults()
        {
            bool dropped = false;
            foreach (var e in ctx.MeshEntries)
            {
                if (!e.include || e.lodIndex == ctx.SourceLodIndex || !e.HasNewUv2) continue;
                dropped = true;
                // Of a Reverse UV result nothing is left without its mesh; the file may hold one of its own.
                if (!string.IsNullOrEmpty(e.reverseTransferJson))
                {
                    e.DropUv2Results();
                    SidecarStore.RestoreReverseProvenance(e);
                    continue;
                }
                DestroyWorkingMesh(ref e.transferredMesh);
                e.shellTransferResult = null; e.validationReport = null; e.forwardUvReference = null;
            }
            if (!dropped) return;
            ctx.HasTransfer = ctx.MeshEntries.Any(e => e.transferredMesh != null);
            ctx.ClearAllCaches();
        }

        async Task TransferTargetLods(bool useAsync, int targetLodCount)
        {
            int processed = 0;
            lod0Surfaces = new Dictionary<Mesh, SharedLightmapFallback.Lod0>();
            try
            {
                for (int li = 0; li < ctx.LodCount; li++)
                {
                    if (li == ctx.SourceLodIndex) continue;
                    if (UvProgress.CancelRequested)
                    {
                        UvtLog.Warn("[Transfer] Cancelled by user — stopping after LOD" + li);
                        break;
                    }
                    UvProgress.SetPhase($"Transfer → LOD{li}",
                                        fraction: targetLodCount > 0 ? (float)processed / targetLodCount : 0f,
                                        detail: $"LOD{li}");
                    using (ForwardPerformance?.Accumulated("Forward transfer LOD", li)) await ExecTransferLodImpl(li, useAsync);
                    processed++;
                }
            }
            finally { lod0Surfaces = null; }
        }

        // The LOD0 meshes as the shared-lightmap fallback searches them, kept while a run goes through the LODs: every target
        // of a source asks the same surface. Null outside a run.
        Dictionary<Mesh, SharedLightmapFallback.Lod0> lod0Surfaces;

        SharedLightmapFallback.Lod0 Lod0Surface(Mesh source)
        {
            if (lod0Surfaces != null && lod0Surfaces.TryGetValue(source, out var kept)) return kept;
            var read = new SharedLightmapFallback.Lod0(source);
            if (lod0Surfaces != null) lod0Surfaces[source] = read;
            return read;
        }

        void RecordIncludedTransferMeshes()
        {
            var recorder = BenchmarkRecorder.Current;
            if (recorder == null) return;
            foreach (var e in ctx.MeshEntries)
            {
                if (!e.include) continue;
                recorder.RecordMesh(e);
            }
        }

        internal float TransferBoundaryToleranceTexels = UvTransferTolerance.BoundaryTexels;

        /// <summary>
        /// Whether the donor-seam trial may split a static target's faces at donor seams.
        /// Off: every target keeps its triangles and the trial splits only UV seams, since
        /// new faces are edges the asset never had. A skinned or blend-shape target keeps
        /// its faces either way.
        /// </summary>
        internal bool splitFacesAtDonorSeams;

        // Opt-in benchmark wall times of ordinary Transfer stages; null outside the
        // paired performance test. Nested stages overlap and must not be summed.
        internal TransferPerformanceProfile ForwardPerformance;

        static Task<GroupedShellTransfer.TransferResult> TransferMesh(Mesh target, Mesh source,
            List<GroupedShellTransfer.OverlapSourceHint> overlapHints,
            List<GroupedShellTransfer.CrossLodMatchHint> matchHints, int atlasWidth, int atlasHeight, bool useAsync,
            TransferMatchTrace trace,float boundaryToleranceTexels,Vector2[] atlasNeighbours,GroupedShellTransfer.TransferSourceCache sources)
        {
            if (useAsync)
                return GroupedShellTransfer.TransferAsyncWithDiagnostics(target, source, overlapHints, matchHints, atlasWidth, atlasHeight, trace,boundaryToleranceTexels,atlasNeighbours,sources);
            return Task.FromResult(GroupedShellTransfer.TransferWithDiagnostics(target, source, overlapHints, matchHints, atlasWidth, atlasHeight, trace,boundaryToleranceTexels,atlasNeighbours,sources));
        }

        // Fewer than this are joined here: the wait for a worker costs the run a frame of the editor, and this less.
        const int WorkerCorners = 300000;

        /// <summary>A target with fewer faces is checked in a millisecond or two: done in the call for the same reason. The tests lower it.</summary>
        internal static int WorkerFaces { get; set; } = 1000;

        /// <summary>A target's arrays as what judges its result reads them: the mesh is read once for all of it, on the main thread.</summary>
        internal sealed class TargetArrays
        {
            internal readonly Mesh mesh;
            internal readonly Vector3[] positions;
            internal readonly int[] triangles;
            internal readonly Vector2[] uv0;

            internal TargetArrays(Mesh mesh) { this.mesh = mesh; positions = mesh.vertices; triangles = mesh.triangles; uv0 = mesh.uv; }

            internal bool Large => triangles.Length / 3 >= WorkerFaces;
        }

        // The quality of a layout on a target, and how many of its faces have no area in any layout.
        static Task<(TransferUvQuality quality, int flatFaces)> MeasureTarget(TargetArrays target, Vector2[] uv2, Matrix4x4 frame, bool useAsync) =>
            OnWorker(() => (TransferUvQuality.Measure(target.positions, target.triangles, uv2, Vector2.one, frame),
                AutoTuneScore.GeometryDegenerateFaces(target.positions, target.triangles, frame)), useAsync && target.Large);

        static Task<int> FlatFaces(TargetArrays target, Matrix4x4 frame, bool useAsync) =>
            OnWorker(() => AutoTuneScore.GeometryDegenerateFaces(target.positions, target.triangles, frame), useAsync && target.Large);

        static Task<int> CollapsedFaces(TargetArrays target, Vector2[] uv2, bool useAsync) =>
            OnWorker(() => SharedLightmapFallback.CollapsedFaceCount(target.triangles, target.positions, uv2), useAsync && target.Large);

        static Task<SharedLightmapFallback.Placement> FindLod0Places(SharedLightmapFallback.Lod0 source, TargetArrays target,
            GroupedShellTransfer.TransferResult tr, SharedLightmapFallback.Report report, bool useAsync)
        {
            var halves = SubmeshTopology.OtherHalves(target.mesh);
            return OnWorker(() => SharedLightmapFallback.Find(source, target.positions, target.triangles, halves, tr.uv2, tr.vertexToSourceShell,
                report), useAsync && (target.Large || source.Faces >= WorkerFaces));
        }

        // Work on arrays alone, with no Unity object in it: a worker's where the editor is to stay free, else done in the call.
        static Task<T> OnWorker<T>(Func<T> work, bool worker) => worker ? Task.Run(work) : Task.FromResult(work());

        /// <summary>The corners of several meshes in one array, in the order of the meshes.</summary>
        internal static Vector2[] JoinCorners(IReadOnlyList<Vector2[]> meshes)
        {
            var joined = new Vector2[meshes.Sum(corners => corners.Length)];
            int at = 0;
            foreach (var corners in meshes)
            {
                Array.Copy(corners, 0, joined, at, corners.Length);
                at += corners.Length;
            }
            return joined;
        }

        async Task ExecTransferLodImpl(int tLod, bool useAsync)
        {
            using var previewChange = PreservePreviewDuringMeshChange();
            if (useAsync && await PrepareTransferInputsAsync()) ThrowInputsPrepared();
            RequirePreparedTransferInputs();
            var targets = ctx.ForLod(tLod);
            if (targets.Count == 0) return;
            var sources = ctx.ForLod(ctx.SourceLodIndex);
            if (sources.Count == 0) return;
            RequireForwardSourceAtlas(sources);
            PrepareOwnUv2Sources(sources);
            ClearReverseSummary();

            // Source meshes packed into one atlas: each target keeps clear of the faces already
            // transferred, whatever their source, and of the other sources' own faces while
            // targets that will land on them remain.
            List<(MeshEntry source, Mesh mesh, Vector2[] corners)> atlasFaces = null;
            Dictionary<MeshEntry, int> pendingTargets = null;
            if (!ctx.RepackPerMesh && (sources.Count > 1 || targets.Count > 1))
            {
                atlasFaces = new List<(MeshEntry source, Mesh mesh, Vector2[] corners)>();
                foreach (var s in sources)
                {
                    Mesh mesh = s.repackedMesh ?? s.originalMesh;
                    if (mesh) atlasFaces.Add((s, mesh, GroupedShellTransfer.AtlasCorners(mesh)));
                }
                pendingTargets = new Dictionary<MeshEntry, int>();
                foreach (var tgt in targets)
                {
                    var s = SourceFor(tgt, sources, copySources);
                    pendingTargets[s] = pendingTargets.TryGetValue(s, out int count) ? count + 1 : 1;
                }
            }

            foreach (var tgt in targets)
            {
                if (UvProgress.CancelRequested) break;
                try { await TransferTargetMesh(tgt, sources, tLod, useAsync, atlasFaces, pendingTargets); }
                // A step that found its mesh destroyed under it: the run is stopped by what read the model, not by the mesh.
                catch (Exception error) when (!(error is OperationCanceledException) && !ctx.MeshEntries.Contains(tgt)) { throw ModelChanged(error); }
                ThrowIfDropped(new[] { tgt });
            }
        }

        // The source a target transfers from: the one of its mesh group, else the processed
        // entry of a copy in that group sitting the run out (copySources), else the first.
        internal static MeshEntry SourceFor(MeshEntry tgt, List<MeshEntry> sources, IReadOnlyDictionary<string, MeshEntry> copySources = null)
        {
            MeshEntry srcEntry = null;
            if (!string.IsNullOrEmpty(tgt.meshGroupKey))
            {
                srcEntry = sources.FirstOrDefault(s => s.meshGroupKey == tgt.meshGroupKey);
                if (srcEntry == null && copySources != null && copySources.TryGetValue(tgt.meshGroupKey, out var copied) && sources.Contains(copied))
                    srcEntry = copied;
            }
            return srcEntry ?? sources[0];
        }

        async Task TransferTargetMesh(MeshEntry tgt, List<MeshEntry> sources, int tLod, bool useAsync,
            List<(MeshEntry source, Mesh mesh, Vector2[] corners)> atlasFaces, Dictionary<MeshEntry, int> pendingTargets)
        {
            EnsureTransferWorkingMesh(tgt);
            ProblemOf(tgt, null);

            MeshEntry srcEntry = SourceFor(tgt, sources, copySources);

            Mesh srcMesh = srcEntry.repackedMesh ?? srcEntry.originalMesh;
            Mesh tgtMesh = tgt.originalMesh;
            if (srcMesh == null || tgtMesh == null)
            {
                ProblemOf(tgt, tgtMesh == null ? "its mesh is missing" : $"the mesh of LOD{ctx.SourceLodIndex} is missing");
                if (scoringAttempt) ++attemptScore.failedTargets;
                return;
            }

            string meshGroupKey = tgt.meshGroupKey ?? tgt.renderer.name;
            var hintKey = (source: srcEntry, meshGroupKey: meshGroupKey);
            if (!crossLodHints.TryGetValue(hintKey, out var hintState) || hintState.sourceMesh != srcMesh)
            {
                // Repack and auto-tune can reorder charts without changing the
                // entry/group key. Indices from another atlas are not reusable.
                hintState = new CrossLodHintState(srcMesh);
                crossLodHints[hintKey] = hintState;
            }

            if (!HasSourceUvChannels(srcMesh))
            {
                ProblemOf(tgt, $"LOD{ctx.SourceLodIndex} has no lightmap UV to give");
                if (scoringAttempt) ++attemptScore.failedTargets;
                return;
            }

            UvProgress.Report(-1f, $"Transfer LOD{tLod} ← '{tgt.renderer.name}'");
            var neighbours = atlasFaces?.Where(f => f.source != srcEntry || f.mesh != srcMesh).ToList();
            // A source read with its own UV2 has no packed size: its texel tolerances use the
            // side Repack would pack it at.
            int atlasWidth = srcEntry.repackedAtlasWidth > 0 ? (int)srcEntry.repackedAtlasWidth : SourceAtlasSide(srcEntry);
            int atlasHeight = srcEntry.repackedAtlasHeight > 0 ? (int)srcEntry.repackedAtlasHeight : atlasWidth;
            var pair = ctx.DiagnosticCapture?.BeforePair(srcEntry, tgt, srcMesh, tgtMesh, hintState.overlapHints, hintState.matchHints, TransferBoundaryToleranceTexels,
                atlasNeighbours: neighbours?.Select(f => f.mesh).ToList(), atlas: (atlasWidth, atlasHeight));
            Vector2[] atlasNeighbours = null;
            if (neighbours != null)
            {
                var corners = neighbours.ConvertAll(f => f.corners);
                atlasNeighbours = await OnWorker(() => JoinCorners(corners), useAsync && corners.Sum(mesh => (long)mesh.Length) >= WorkerCorners);
                ThrowIfDropped(new[] { tgt, srcEntry });
            }
            GroupedShellTransfer.TransferResult tr;
            using (ForwardPerformance?.Accumulated("Forward shell transfer"))
                tr = await TransferMesh(tgtMesh, srcMesh,
                    hintState.overlapHints.Count > 0 ? hintState.overlapHints : null,
                    hintState.matchHints.Count > 0 ? hintState.matchHints : null,
                    atlasWidth, atlasHeight, useAsync, pair?.trace,TransferBoundaryToleranceTexels,
                    atlasNeighbours, transferSources);
            if (tr.uv2 == null) {
                if (scoringAttempt) ++attemptScore.failedTargets;
                ctx.DiagnosticCapture?.AfterPair(pair, tgt, tr);
                ProblemOf(tgt, tgtMesh.HasVertexAttribute(VertexAttribute.TexCoord0) ? $"no island of it matches LOD{ctx.SourceLodIndex}" : NoTextureUv);
                UvtLog.Warn($"[Transfer] Failed for '{tgt.renderer.name}'"); return;
            }
            ThrowIfDropped(new[] { tgt, srcEntry });

            var renderedFrame=ctx.PreviewMatrix(tgt.renderer ? tgt.renderer.transform : null);
            tgt.forwardUvReference=null;
            var target=new TargetArrays(tgtMesh);
            TransferUvQuality beforeQuality;int flatFaces;
            using (ForwardPerformance?.Accumulated("Forward quality measure"))
                (beforeQuality,flatFaces)=await MeasureTarget(target,tr.uv2,renderedFrame,useAsync);
            ThrowIfDropped(new[] { tgt, srcEntry });
            var finalQuality=beforeQuality;
            bool seamTrial=NeedsDonorSeamTrial(beforeQuality,flatFaces);
            // New faces at donor seams are edges the asset never had, and a skinned or
            // blend-shape target would lose its deformation with them (the FBX takes no
            // new faces on a deformed mesh): the trial keeps the target's triangles and
            // splits only UV seams, unless splitFacesAtDonorSeams allows new faces on a
            // static target.
            if (seamTrial && splitFacesAtDonorSeams && useAsync) await ReadDeformersAsync(tgt.fbxMesh);
            bool keepFaces=seamTrial && (!splitFacesAtDonorSeams || KeepsFaces(tgt));
            if (keepFaces && splitFacesAtDonorSeams)
                UvtLog.Info($"[Transfer] '{tgt.renderer.name}': skinned or has blend shapes; donor seam trial keeps its faces and splits only UV seams.");
            if (seamTrial)
            {
                using var seamTiming = ForwardPerformance?.Accumulated("Forward donor seam trial");
                Mesh prepared=null;
                ForwardUvReference selectedReference=null;
                TransferUvQuality preparedQuality=null;
                // The kept-face rescue reports what it did with each defective face,
                // so a trial that keeps the transferred layout says why in the log.
                var rescue=keepFaces?new ReverseUvTransfer.ForwardRescueReport():null;
                try
                {
                    int resolution=Mathf.Max(16,Math.Max(atlasWidth,atlasHeight));
                    (Mesh mesh,int[] sources) projection;
                    if (keepFaces)
                    {
                        var recovered=await ReverseUvTransfer.RecoverForwardSurfaceAsync(srcMesh,tgtMesh,tr.uv2,tr.vertexToSourceShell,
                            resolution,useAsync,renderedFrame,performance:ForwardPerformance,keepFaces:true,legacyQuality:beforeQuality,report:rescue);
                        projection=(recovered.mesh,recovered.sources);
                        selectedReference=recovered.reference;preparedQuality=recovered.quality;
                    }
                    else
                        // The preparation reuses this measure of the legacy layout and
                        // returns its measure of the prepared mesh, in the same frame.
                        projection=await ReverseUvTransfer.PrepareForwardSeamsAsync(srcMesh,tgtMesh,tr.uv2,tr.vertexToSourceShell,
                            resolution,useAsync,trace:pair?.trace,
                            boundaryToleranceTexels:TransferBoundaryToleranceTexels,targetLocalToWorld:renderedFrame,performance:ForwardPerformance,captureReference:value=>selectedReference=value,
                            legacyQuality:beforeQuality,captureQuality:value=>preparedQuality=value);
                    prepared=projection.mesh;var projectedSources=projection.sources;
                    ThrowIfDropped(new[] { tgt, srcEntry });
                    if (prepared)
                    {
                        var quality=preparedQuality??TransferUvQuality.Measure(prepared,prepared.uv2,Vector2.one,renderedFrame);
                        if(pair?.trace!=null) pair.trace.projectedSeamQuality=quality;
                        if (TrialImproves(quality,beforeQuality,keepFaces))
                        {
                            var supersededResult = tr;
                            // Awaited before the target changes: a Cancel here leaves it as it was.
                            var described=await ReverseUvTransfer.DescribeForwardProjectionAsync(prepared,srcMesh,projectedSources,useAsync);
                            // The model may have been read anew meanwhile: a mesh given to an entry it no longer has is never released.
                            ThrowIfDropped(new[] { tgt, srcEntry });
                            if(tgt.originalMesh!=tgt.fbxMesh) DestroyWorkingMesh(ref tgt.originalMesh);
                            tgt.originalMesh=prepared;prepared=null;
                            tgt.forwardUvReference=selectedReference;finalQuality=quality;
                            tgtMesh=tgt.originalMesh;tr=described;
                            hintState.overlapHints.Clear();hintState.matchHints.Clear();
                            pair=ctx.DiagnosticCapture?.ReplacePair(pair,srcEntry,tgt,srcMesh,tgtMesh,supersededResult,TransferBoundaryToleranceTexels,projectedSources);
                            UvtLog.Info($"[Transfer] '{tgt.renderer.name}': surface projection{(keepFaces?" (faces kept)":"")}: overlaps {beforeQuality.overlapPairs} → {quality.overlapPairs}, collapsed faces {beforeQuality.degenerateFaces} → {quality.degenerateFaces}, average stretch {beforeQuality.areaWeightedAnisotropy:G5} → {quality.areaWeightedAnisotropy:G5}{(rescue!=null?"; "+rescue.Faces():string.Empty)}.");
                        }
                        else
                        {
                            if(pair?.trace!=null) pair.trace.forwardSeamRefusal="Whole-mesh quality did not improve without regressions.";
                            UvtLog.Info($"[Transfer] '{tgt.renderer.name}': donor seam trial kept the transferred layout; the trial does not improve the whole mesh: {TrialChange(beforeQuality,quality)}{(rescue!=null?"; "+rescue.Faces():string.Empty)}.");
                        }
                    }
                    else
                    {
                        if(pair?.trace!=null) pair.trace.forwardSeamRefusal=keepFaces
                            ?"The target keeps its faces; no defective face could be rescued without new faces."
                            :"No supported donor projection.";
                        UvtLog.Info($"[Transfer] '{tgt.renderer.name}': donor seam trial kept the transferred layout; {(rescue!=null?rescue.ToString():"no supported donor projection")}.");
                    }
                }
                catch(InvalidOperationException error)
                {
                    if(pair?.trace!=null) pair.trace.forwardSeamRefusal=error.Message;
                    UvtLog.Warn($"[Transfer] '{tgt.renderer.name}': retained existing topology after donor seam trial: {error.Message}");
                }
                finally {if(prepared) UnityEngine.Object.DestroyImmediate(prepared);}
                ThrowIfDropped(new[] { tgt, srcEntry });
                // The trial's mesh in the place of the transferred one.
                if (target.mesh!=tgtMesh) {target=new TargetArrays(tgtMesh);flatFaces=-1;}
            }

            // Under a shared LOD0 lightmap a face reads the light of the LOD0 surface its UV2
            // lies on, so a shell collapsed to a point or a line reads one texel or one row.
            // Its faces take the UV2 of the LOD0 surface under them, overlapping by design; so do
            // the faces stretched from one LOD0 chart to another.
            if (ctx.LodsShareLod0Lightmap)
            {
                var fallback=new SharedLightmapFallback.Report();
                SharedLightmapFallback.Placement placement;
                (Mesh mesh,int[] sources) placed;
                bool onlyFaces=SubmeshTopology.OnlyFaces(tgtMesh);
                if (!onlyFaces)
                    UvtLog.Warn($"[Transfer] '{tgt.renderer.name}' has a submesh of lines or points: faces without lightmap area stay as they were transferred.");
                using (ForwardPerformance?.Accumulated("Forward shared-lightmap fallback"))
                {
                    placement=onlyFaces ? await FindLod0Places(Lod0Surface(srcMesh),target,tr,fallback,useAsync) : null;
                    ThrowIfDropped(new[] { tgt, srcEntry });
                    placed=placement?.ToMesh(tgtMesh) ?? default;
                }
                if (placed.mesh)
                {
                    GroupedShellTransfer.TransferResult described;
                    try
                    {
                        described=await ReverseUvTransfer.DescribeForwardProjectionAsync(placed.mesh,srcMesh,placed.sources,useAsync);
                        ThrowIfDropped(new[] { tgt, srcEntry });
                    }
                    catch { UnityEngine.Object.DestroyImmediate(placed.mesh); throw; }
                    // Counted as the fallback finds them: a shell thinner than its extent has UV2 area.
                    int collapsed=placement.collapsedBefore;
                    var supersededResult=tr;
                    if(tgt.originalMesh!=tgt.fbxMesh) DestroyWorkingMesh(ref tgt.originalMesh);
                    tgt.originalMesh=placed.mesh;tgtMesh=placed.mesh;
                    // The reference records the rescue's corners, which the split no longer matches.
                    tgt.forwardUvReference=null;
                    tr=described;
                    // Only collapsed shells and faces across charts moved: the next LOD keeps this one's matches, and the
                    // published result keeps the matching's counters. Rejected shells now have UV2;
                    // those still unplaced count with the shells collapsed to a point.
                    tr.overlapHints=supersededResult.overlapHints;tr.matchHints=supersededResult.matchHints;
                    KeepMatchingCounters(tr,supersededResult);
                    pair=ctx.DiagnosticCapture?.ReplacePair(pair,srcEntry,tgt,srcMesh,tgtMesh,supersededResult,TransferBoundaryToleranceTexels,placed.sources);
                    target=new TargetArrays(tgtMesh);
                    TransferUvQuality placedQuality;
                    using (ForwardPerformance?.Accumulated("Forward quality measure"))
                        (placedQuality,flatFaces)=await MeasureTarget(target,tr.uv2,renderedFrame,useAsync);
                    int collapsedLeft=await CollapsedFaces(target,tr.uv2,useAsync);
                    ThrowIfDropped(new[] { tgt, srcEntry });
                    UvtLog.Info($"[Transfer] '{tgt.renderer.name}': shared LOD0 lightmap: {fallback}; collapsed faces {collapsed} → "
                        + $"{collapsedLeft}, overlaps {finalQuality.overlapPairs} → {placedQuality.overlapPairs}.");
                    finalQuality=placedQuality;
                }
                else if (fallback.faces>0 || fallback.across>0 || fallback.otherSide>0 || fallback.squashed>0 || fallback.farAway>0 || fallback.farAwayKept>0) UvtLog.Info($"[Transfer] '{tgt.renderer.name}': shared LOD0 lightmap: {fallback}.");
            }

            // Accumulate overlap hints for subsequent LODs
            if (tr.overlapHints != null && tr.overlapHints.Count > 0)
                hintState.overlapHints.AddRange(tr.overlapHints);
            // Replace match hints with this LOD's matches (latest LOD drives
            // next LOD's hint-guided matching; stale hints from older LODs
            // could conflict with changing geometry)
            hintState.matchHints.Clear();
            if (tr.matchHints != null && tr.matchHints.Count > 0)
                hintState.matchHints.AddRange(tr.matchHints);

            int clamped = await ApplyTransferResult(tgt, target, tr, tLod, (uint)Math.Max(atlasWidth, atlasHeight), useAsync);
            if (atlasFaces != null)
            {
                atlasFaces.Add((srcEntry, tgt.transferredMesh, GroupedShellTransfer.AtlasCorners(tgt.transferredMesh)));
                // Once every target of a source is placed, their faces stand for it.
                if (--pendingTargets[srcEntry] == 0) atlasFaces.RemoveAll(f => f.source == srcEntry && f.mesh == srcMesh);
            }
            if (scoringAttempt)
            {
                // Score what is published: the unit clamp can collapse a face.
                if (clamped > 0)
                {
                    using (ForwardPerformance?.Accumulated("Forward quality measure"))
                        (finalQuality, flatFaces) = await MeasureTarget(target, tr.uv2, renderedFrame, useAsync);
                }
                else if (flatFaces < 0) flatFaces = await FlatFaces(target, renderedFrame, useAsync);
                ThrowIfDropped(new[] { tgt, srcEntry });
                attemptScore.AddTarget(finalQuality, flatFaces);
            }
            ctx.DiagnosticCapture?.AfterPair(pair, tgt, tr);
        }

        /// <summary>The counters of the shell matching that a description of the published mesh cannot recount.</summary>
        static void KeepMatchingCounters(GroupedShellTransfer.TransferResult described, GroupedShellTransfer.TransferResult matched)
        {
            described.matchTrace = matched.matchTrace;
            described.shellsTransform = matched.shellsTransform;
            described.shellsUv0Aligned = matched.shellsUv0Aligned;
            described.shellsGeometryFallback = matched.shellsGeometryFallback;
            described.consistencyCorrected = matched.consistencyCorrected;
            described.dedupConflicts = matched.dedupConflicts;
            described.fragmentsMerged = matched.fragmentsMerged;
            described.shellsOverlapFixed = matched.shellsOverlapFixed;
            described.uv2DuplicatePairs = matched.uv2DuplicatePairs;
            described.compositeBrokenCount = matched.compositeBrokenCount;
            described.severeMismatchCount = matched.severeMismatchCount;
            described.topologyIterations = matched.topologyIterations;
            described.topologyFixed = matched.topologyFixed;
            described.topologyCapHit = matched.topologyCapHit;
        }

        /// <summary>
        /// Whether a transferred layout calls for the donor-seam trial: a face stretched
        /// past 4:1, an overlap, or a collapsed UV face. Zero-area 3D faces are degenerate
        /// in every layout, so they alone do not start it.
        /// </summary>
        internal static bool NeedsDonorSeamTrial(TransferUvQuality quality, int geometryDegenerateFaces)
            => quality.worstAnisotropy > 4 || quality.overlapPairs > 0 || quality.degenerateFaces > geometryDegenerateFaces;

        /// <summary>
        /// Whether a donor-seam trial result replaces the transfer: no new invalid,
        /// collapsed or out-of-bounds faces, no more overlap area, and either a clean
        /// atlas or progress within the legacy stretch. A kept-face rescue gives each
        /// face at most the trial's 4:1, so its stretch baseline is at least 4:1, and a
        /// removed overlap counts as progress: a target that keeps its zero-area
        /// triangles never reaches the clean atlas.
        /// </summary>
        internal static bool TrialImproves(TransferUvQuality after, TransferUvQuality before, bool keepFaces)
            => after.overlapScanComplete && after.invalidFaces<=before.invalidFaces
                && after.degenerateFaces<=before.degenerateFaces && after.outOfBoundsVertices<=before.outOfBoundsVertices
                // Preparation audits original face-pair identities.
                // Subdivision can multiply the number of contacts
                // inside an existing pair without adding an overlap.
                && after.overlapPairArea<=before.overlapPairArea*1.001+1e-14
                // An invalid atlas is not a meaningful stretch baseline
                // for its bad faces. Preparation still bounds healthy
                // faces individually and proves every changed donor.
                && (((before.overlapPairs>0 || before.degenerateFaces>0)
                        && after.overlapPairs==0 && after.degenerateFaces==0 && after.invalidFaces==0
                        && after.worstAnisotropy<=4)
                    || (UvTransferTolerance.MetricFits(after.worstAnisotropy,keepFaces?Math.Max(before.worstAnisotropy,4):before.worstAnisotropy)
                        && (after.degenerateFaces<before.degenerateFaces || after.invalidFaces<before.invalidFaces
                            || (keepFaces && after.overlapPairs<before.overlapPairs)
                            || after.areaWeightedAnisotropy<before.areaWeightedAnisotropy*.99)));

        /// <summary>The measures <see cref="TrialImproves"/> weighs, each as "before → after", for the log.</summary>
        internal static string TrialChange(TransferUvQuality before, TransferUvQuality after)
            => $"overlaps {before.overlapPairs} → {after.overlapPairs} (area {before.overlapPairArea:G4} → {after.overlapPairArea:G4}"
                + (after.overlapScanComplete ? ")" : ", scan unfinished)")
                + $", collapsed faces {before.degenerateFaces} → {after.degenerateFaces}, invalid faces {before.invalidFaces} → {after.invalidFaces}"
                + $", vertices outside 0–1 {before.outOfBoundsVertices} → {after.outOfBoundsVertices}"
                + $", worst stretch {before.worstAnisotropy:G4} → {after.worstAnisotropy:G4}"
                + $", average stretch {before.areaWeightedAnisotropy:G5} → {after.areaWeightedAnisotropy:G5}";

        /// <summary>
        /// Whether a target keeps its faces through the donor-seam trial: its subdivision
        /// carries neither skinning nor blend shapes, and the FBX takes no new faces on a
        /// deformed mesh. A scene edit of a skinned import is read without its skinning,
        /// so the import is asked too, and an import can leave blend shapes out, so the file
        /// is asked last.
        /// </summary>
        internal static bool KeepsFaces(MeshEntry target)
            => MeshAccess.IsDeformed(target.fbxMesh) || MeshAccess.IsDeformed(target.Baseline)
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
                || FbxStructureWrite.FileDeforms(target.fbxMesh)
#endif
            ;

        /// <summary>
        /// Reads, on a worker, what <see cref="KeepsFaces"/> asks the target's FBX, so the
        /// call after it finds the answer kept and holds no frame. Nothing when it is known.
        /// </summary>
        internal static async Task ReadDeformersAsync(Mesh mesh)
        {
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            if (!FbxStructureWrite.DeformsAsked(mesh, out string full, out var stamp, out _)) return;
            var names = await Task.Run(() => FbxStructureWrite.DeformedNames(full));
            FbxStructureWrite.Remember(full, stamp, names);
#else
            await Task.CompletedTask;
#endif
        }

        /// <summary><see cref="ReadDeformersAsync"/> as steps of a job's sliced stage.</summary>
        internal static IEnumerator<float> ReadDeformersSteps(Mesh mesh, float progress)
        {
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            if (!FbxStructureWrite.DeformsAsked(mesh, out string full, out var stamp, out _)) yield break;
            using var wait = UiJob.Wait("Reading the deformers of " + System.IO.Path.GetFileName(full),
                _ => FbxStructureWrite.DeformedNames(full), names => FbxStructureWrite.Remember(full, stamp, names), progress);
            while (wait.MoveNext()) yield return wait.Current;
#else
            yield break;
#endif
        }

        static bool HasSourceUvChannels(Mesh source)
        {
            // The worker builds its own shell descriptors. This guard only
            // needs channel presence; rebuilding all streams here did discarded
            // synchronous work before the first transfer await.
            if(source.vertexCount==0 || (source.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.TexCoord0)
                && source.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.TexCoord1))) return true;
            UvtLog.Error("[GroupedTransfer] Source mesh has missing or incomplete UV0/UV2");
            return false;
        }

        // The UV2 as it is published: the cuts it was sewn at closed, then inside [0,1]. How many coordinates the latter moved.
        static int FitForPublishing(Vector3[] positions, Vector2[] uv2, bool closeCuts, string named, uint atlasSide)
        {
            if (closeCuts)
            {
                // Sewn pieces arrive each from its own piece of the source: a quarter of a texel apart is one point.
                int closed = UvMirrorUnfold.CloseCuts(positions, uv2, 0.25f / Mathf.Max(1u, atlasSide));
                if (closed > 0)
                    UvtLog.Info(UvtLog.Category.Match, $"[SewCuts] {named}: {closed} vertex(es) at a cut put on the lightmap point of the vertex across it.");
            }
            int clamped = XatlasRepack.ClampUvsToUnit(uv2, out float overshoot);
            if (clamped > 0) XatlasRepack.LogUnitClamp(UvtLog.Category.Match, "[Transfer] " + named, clamped, overshoot, atlasSide);
            return clamped;
        }

        /// <summary>
        /// Publishes the transfer result, its UV2 inside [0,1]; returns the number of UV2
        /// coordinates the unit clamp moved. <paramref name="atlasSide"/> (the source atlas
        /// side in texels) tells a rounding clamp from one that squashes faces.
        /// </summary>
        async Task<int> ApplyTransferResult(MeshEntry tgt, TargetArrays target, GroupedShellTransfer.TransferResult tr, int tLod, uint atlasSide, bool useAsync)
        {
            var tgtMesh = target.mesh;
            string named = $"'{tgt.renderer.name}' LOD{tLod}";
            bool closeCuts = ctx.SewCutUvShells || ctx.UnfoldMirroredUvShells;
            int clamped = 0;
            TransferValidator.ValidationReport validation;
            // Before anything is published: a run that stops here leaves the mesh without a result, not with one unchecked.
            BenchmarkRecorder.Current?.StageBegin("validate");
            using (ForwardPerformance?.Accumulated("Forward validation"))
                validation = await OnWorker(() =>
                {
                    clamped = FitForPublishing(target.positions, tr.uv2, closeCuts, named, atlasSide);
                    var report = TransferValidator.Validate(target.triangles, target.positions, target.uv0, tr.uv2, tr);
                    // Overlaps of charts from different source charts: the lightmap bleeds across them.
                    TransferValidator.DetectUv2Overlaps(target.triangles, tr.uv2, report, tr, log: true, CancellationToken.None);
                    return report;
                }, useAsync && target.Large);
            BenchmarkRecorder.Current?.StageEnd("validate");
            ThrowIfDropped(new[] { tgt });

            // Build output mesh with UV2 applied
            var om = UnityEngine.Object.Instantiate(tgtMesh);
            om.name = tgtMesh.name + "_uvTransfer";
            if (clamped > 0) tgt.forwardUvReference=tgt.forwardUvReference?.ClampPublishedCoordinates(tgtMesh);
            om.SetUVs(1, new List<Vector2>(tr.uv2));
            DestroyWorkingMesh(ref tgt.transferredMesh);
            tgt.transferredMesh = om;
            tgt.uv2Run = uv2Runs;
            tgt.transferSettings = TransferSettings();
            if (!string.IsNullOrEmpty(tgt.reverseTransferJson)) DestroyWorkingMesh(ref tgt.repackedMesh);
            tgt.reverseTransferJson = null;
            tgt.shellTransferResult = tr;
            tgt.validationReport = validation;

            float pct = tr.verticesTotal > 0 ? tr.verticesTransferred * 100f / tr.verticesTotal : 0;
            UvtLog.Info($"[Transfer] {named}: {tr.shellsMatched} shells, {pct:F0}% vertex coverage");
            ctx.ClearAllCaches();
            return clamped;
        }

        [Obsolete("Nothing in Mesh Lab uses it; it goes in a later version.")]
        public void ExportFbxPublic(bool overwriteSource) => ctx.Assets.ExportFbxPublic(overwriteSource);
        [Obsolete("Nothing in Mesh Lab uses it; it goes in a later version.")]
        public void ExportFbxPublic(bool overwriteSource, FbxExportIntent intent) => ctx.Assets.ExportFbxPublic(overwriteSource, intent);
        [Obsolete("Nothing in Mesh Lab uses it; it goes in a later version.")]
        public void ApplyUv2Public() => ctx.Assets.ApplyUv2Public();
        [Obsolete("Nothing in Mesh Lab uses it; it goes in a later version.")]
        public void ExportVertexColorsToFbx() => ctx.Assets.ExportVertexColorsToFbx();
        [Obsolete("Nothing in Mesh Lab uses it; it goes in a later version.")]
        public void ExportVertexColorsToFbx(string path, IEnumerable<MeshEntry> entries, int uvChannelOverride = -1)
            => ctx.Assets.ExportVertexColorsToFbx(path, entries, uvChannelOverride);
        [Obsolete("Nothing in Mesh Lab uses it; it goes in a later version.")]
        public bool ExportVertexColorsToFbxAs(string sourcePath, string outputPath, IEnumerable<MeshEntry> entries, int uvChannelOverride = -1)
            => ctx.Assets.ExportVertexColorsToFbxAs(sourcePath, outputPath, entries, uvChannelOverride);
        [Obsolete("Nothing in Mesh Lab uses it; it goes in a later version.")]
        public void ExportIsolatedChannelsToFbx(string path, IEnumerable<MeshEntry> entries, FbxExportIntent intent)
            => ctx.Assets.ExportIsolatedChannelsToFbx(path, entries, intent);

        public void BeforeAssetWrite()
        {
            heldAtWrite = HoldsResult;
            RestoreAllPreviews();
        }

        // The write was made with the session's settings: they are saved, not replaced by the
        // sidecar's older ones, which would undo every change since the previous save.
        public void AfterAssetWrite()
        {
            NoteSaved();
            RefreshState(reloadSettings: false);
            SaveSettingsToSidecar();
            RequestRepaint?.Invoke();
        }

        IDisposable PreservePreviewDuringMeshChange()
        {
            // Reuse the hub's nested suspension without refreshing the imported
            // assets. Renderers must release working meshes before we destroy
            // or mutate them; repaint may run while native packing is awaited.
            var scope = ctx.Assets.PreservePreviewDuringWrite();
            try
            {
                ctx.Assets.BeforeWrite?.Invoke();
                foreach (var entry in ctx.MeshEntries)
                {
                    if (!entry.meshFilter || !entry.fbxMesh) continue;
                    // Owned copies give way to the baseline: the scene edit when there is one.
                    var baseline = entry.Baseline;
                    var shown = entry.meshFilter.sharedMesh;
                    if (shown != baseline && (shown == entry.originalMesh
                        || shown == entry.repackedMesh || shown == entry.transferredMesh))
                        entry.meshFilter.sharedMesh = baseline;
                }
                return scope;
            }
            catch { scope.Dispose(); throw; }
        }

        void RefreshSetupSelectionCache(GameObject selected, List<(GameObject go, int lodIndex)> siblings)
        {
            int selectionId = selected != null ? selected.SessionId() : -1;
            if (selectionId == setupLodSelectionId && cachedSetupDetectedLods.Count == siblings.Count)
                return;

            setupLodSelectionId = selectionId;
            cachedSetupDetectedLods.Clear();
            foreach (var (go, lodIndex) in siblings)
            {
                var renderers = LodHierarchy.SiblingRenderers(go);
                int tris = 0;
                foreach (var r in renderers)
                {
                    var mf = r.GetComponent<MeshFilter>();
                    tris += MeshHygieneUtility.GetTriangleCount(mf != null ? mf.sharedMesh : null);
                }
                cachedSetupDetectedLods.Add((go, lodIndex, renderers.Length, tris));
            }
        }

        bool SetupSelectionHasRenderers(GameObject selected)
        {
            int selectionId = selected != null ? selected.SessionId() : -1;
            if (selectionId != setupRendererSelectionId)
            {
                setupRendererSelectionId = selectionId;
                setupSelectionHasRenderers = selected != null && selected.GetComponentInChildren<Renderer>() != null;
            }
            return setupSelectionHasRenderers;
        }

        // ════════════════════════════════════════════════════════════
        //  Reset Methods
        // ════════════════════════════════════════════════════════════

        void ResetWorkingCopies()
        {
            // A save between two files reads the copies this destroys: it stops and finishes first.
            ctx.Assets.StopSave();
            var mode = canvas.CurrentPreviewMode;
            RestoreAllPreviews();
            canvas.CurrentPreviewMode = mode;
            // Destroy all working mesh copies and restore fbxMesh on MeshFilters.
            // Does NOT touch a saved UV2: that is RemoveSavedUv2.
            foreach (var e in ctx.MeshEntries)
            {
                // Restore the baseline mesh (the scene edit when there is one, else the
                // imported mesh) on the MeshFilter before destroying working copies.
                // Recorded so the reset itself is one revertible step.
                if (e.meshFilter != null && e.Baseline != null)
                {
                    Undo.RecordObject(e.meshFilter, "Reset Working Copies");
                    e.meshFilter.sharedMesh = e.Baseline;
                }
                e.DropUv2Results();
                RewindWorkingMesh(e);
                // The file may hold a UV2 Reverse UV made: its record is the file's, not the result dropped here.
                SidecarStore.RestoreReverseProvenance(e);
            }
            ctx.HasRepack = ctx.HasTransfer = false;
            uv0Analyzed = uv0Welded = false;
            ForgetStageOutcomes();
            uv0Reports.Clear();
            ctx.ClearAllCaches();
            canvas.ClearHoverState(false);
            importChangesRead = false;
            RequestRepaint?.Invoke();
        }

        static void DestroyWorkingMesh(ref Mesh mesh)
        {
            if (mesh == null) return;
            UnityEngine.Object.DestroyImmediate(mesh);
            mesh = null;
        }

        /// <summary>
        /// Restores the checker and the shell colours and resets their flags. Safe to call even if no preview is
        /// active. The lightmap preview's materials and meshes are the window's own (UvToolHub).
        /// </summary>
        void RestoreAllPreviews()
        {
            // On the scene's objects, whichever window put them there: a workflow with a canvas of its own (a benchmark
            // behind the tabs) leaves the window's.
            if (canvas.CheckerEnabled || canvas.CurrentPreviewMode == UvCanvasView.PreviewMode.Checker)
            {
                CheckerTexturePreview.Restore();
                canvas.CheckerEnabled = false;
            }
            if (canvas.CurrentPreviewMode == UvCanvasView.PreviewMode.Shells3D) ShellColorModelPreview.Restore();
            canvas.CurrentPreviewMode = UvCanvasView.PreviewMode.Off;
        }

        // ════════════════════════════════════════════════════════════
        //  Sidecar Management
        // ════════════════════════════════════════════════════════════

        // The sidecar the settings are read from and saved to: any of the model's, a UV2 in it or not.
        void UpdateSelectedSidecar()
        {
            SidecarStore.TryFindFirst(SidecarStore.FbxPaths(ctx?.MeshEntries), out _, out selectedSidecarPath);
        }

        void TryRestoreShellMatchFromSidecar()
        {
            var sidecarCache = new Dictionary<string, Uv2DataAsset>();
            foreach (var e in ctx.MeshEntries)
            {
                if (e.shellTransferResult != null || e.fbxMesh == null) continue;
                string fbxPath = AssetDatabase.GetAssetPath(e.fbxMesh);
                if (string.IsNullOrEmpty(fbxPath)) continue;
                if (!sidecarCache.TryGetValue(fbxPath, out var sidecar))
                    sidecarCache[fbxPath] = sidecar = SidecarStore.Load(fbxPath);
                if (sidecar == null) continue;
                RestoreShellMatch(e, sidecar);
            }
        }

        static void RestoreShellMatch(MeshEntry e, Uv2DataAsset sidecar)
        {
            var entry = sidecar.Find(e.fbxMesh.name);
            if (entry?.vertexToSourceShellDescriptor == null || entry.vertexToSourceShellDescriptor.Length == 0) return;
            var tr = new GroupedShellTransfer.TransferResult();
            tr.vertexToSourceShell = entry.vertexToSourceShellDescriptor;
            tr.targetShellToSourceShell = entry.targetShellToSourceShellDescriptor;
            if (e.fbxMesh.isReadable)
            {
                // Both counts over the vertices a face uses, as the transfer reports them.
                (tr.verticesTotal, tr.verticesTransferred) =
                    MeshGeometry.FaceVertexCoverage(e.fbxMesh.triangles, e.fbxMesh.vertexCount, tr.vertexToSourceShell);
            }
            else
            {
                tr.verticesTotal = e.fbxMesh.vertexCount;
                tr.verticesTransferred = tr.vertexToSourceShell.Count(v => v >= 0);
            }
            e.shellTransferResult = tr;
        }

        // ════════════════════════════════════════════════════════════
        //  Scene GUI
        // ════════════════════════════════════════════════════════════

        public void OnSceneGUI(SceneView sv)
        {
            if (!canvas.SpotMode || sv == null)
            {
                sceneSpotAwaited = null;
                if (canvas.HoverHitValid) canvas.ClearHoverState();
                return;
            }

            Event e = Event.current;
            if (e == null) return;

            UpdateSceneSpot(sv, e);
            if (e.type != EventType.Repaint) return;

            // Draw selected shell overlay in 3D
            DrawSelectedShellOverlay3D();

            DrawSceneSpotProjection();
        }

        void UpdateSceneSpot(SceneView sv, Event e)
        {
            // Raycast on MouseMove/MouseDrag, throttled to ~30fps
            if (e.type == EventType.MouseMove || e.type == EventType.MouseDrag)
            {
                double now = EditorApplication.timeSinceStartup;
                if (now - sceneSpotLastRaycastTime >= sceneSpotThrottleSec)
                {
                    sceneSpotLastRaycastTime = now;
                    RefreshSceneSpotHit(HandleUtility.GUIPointToWorldRay(e.mousePosition));
                    sv.Repaint();
                }
            }
            else if (e.type == EventType.MouseLeaveWindow && (canvas.HoverHitValid || sceneSpotAwaited != null))
            {
                sceneSpotAwaited = null;
                canvas.HoverHitValid = false;
                canvas.HoveredShellId = -1;
                sceneSpotCachedEntry = null;
                RequestRepaint?.Invoke();
            }

        }

        void PickAwaitedSceneSpot()
        {
            if (!(sceneSpotAwaited is Ray ray) || !canvas.SpotMode) return;
            RefreshSceneSpotHit(ray);
            SceneView.RepaintAll();
        }

        void RefreshSceneSpotHit(Ray ray)
        {
            bool hadHit = canvas.HoverHitValid;
            int prevShell = canvas.HoveredShellId;

            canvas.HoverHitValid = TryRaycastPreview(ray, out var hit);
            if (canvas.HoverHitValid)
            {
                canvas.UvSpot = hit.uv; canvas.HoverHitEntry = hit.meshEntry;
                canvas.HoveredShellId = hit.shellId;
                sceneSpotCachedEntry = hit.meshEntry;
            }
            else
            {
                canvas.HoveredShellId = -1;
                sceneSpotCachedEntry = null;
            }

            if (canvas.HoverHitValid != hadHit || canvas.HoveredShellId != prevShell)
                RequestRepaint?.Invoke();
        }

        void DrawSceneSpotProjection()
        {
            // Draw spot projection on all meshes
            Vector2 projUv;
            MeshEntry projEntry = null;
            bool hasProj = false;

            if (canvas.HoverHitValid)
            {
                projUv = canvas.UvSpot; projEntry = sceneSpotCachedEntry; hasProj = true;
            }
            else if (canvas.HasSelectedShell)
            {
                projUv = canvas.SelectedShell.uvHit; projEntry = canvas.SelectedShell.meshEntry; hasProj = true;
            }
            else if (canvas.HasHoveredShell)
            {
                projUv = canvas.HoveredShell.uvHit; projEntry = canvas.HoveredShell.meshEntry; hasProj = true;
            }
            else if (canvas.CanvasSpotValid)
            {
                projUv = canvas.CanvasSpotUv; hasProj = true;
            }
            else projUv = default;

            if (hasProj) DrawSpotProjectionInScene(projUv, projEntry);
        }

        MeshEntry sceneSpotCachedEntry;

        // ── 3D Spot Projection ──
        void EnsureSpotMaterials()
        {
            if (spotMat == null)
            {
                var sh = Shader.Find("Hidden/UnityMeshLab/SpotProjection");
                if (sh != null) spotMat = new Material(sh) { hideFlags = HideFlags.HideAndDontSave };
            }
            if (shellOverlayMat == null)
            {
                var sh = Shader.Find("Hidden/Internal-Colored");
                if (sh != null)
                {
                    shellOverlayMat = new Material(sh) { hideFlags = HideFlags.HideAndDontSave };
                    shellOverlayMat.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
                    shellOverlayMat.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
                    shellOverlayMat.SetInt("_Cull", (int)UnityEngine.Rendering.CullMode.Back);
                    shellOverlayMat.SetInt("_ZWrite", 0);
                    shellOverlayMat.SetInt("_ZTest", (int)UnityEngine.Rendering.CompareFunction.LessEqual);
                }
            }
        }

        Material spotMat, shellOverlayMat;

        // Hidden materials are never collected: the Scene view overlay makes them on its
        // first draw, so they go when the tab does and come back with the next draw.
        void DestroySpotMaterials()
        {
            if (spotMat != null) { UnityEngine.Object.DestroyImmediate(spotMat); spotMat = null; }
            if (shellOverlayMat != null) { UnityEngine.Object.DestroyImmediate(shellOverlayMat); shellOverlayMat = null; }
        }

        void DrawSpotProjectionInScene(Vector2 projUv, MeshEntry limitEntry = null)
        {
            EnsureSpotMaterials();
            if (spotMat == null) return;

            spotMat.SetVector("_SpotUv", new Vector4(projUv.x, projUv.y, 0f, 0f));
            spotMat.SetFloat("_SpotRadius", 0.012f);
            spotMat.SetColor("_SpotColor", new Color32(0xFF, 0xBC, 0x51, 0xFF));
            spotMat.SetFloat("_UVChannel", ctx.PreviewUvChannel);

            foreach (var entry in ctx.ForLod(ctx.PreviewLod))
            {
                if (limitEntry != null && entry != limitEntry) continue;
                var mesh = ctx.DMesh(entry);
                // A mesh without the channel is read as (0, 0) all over: a spot near there would cover it whole.
                if (mesh == null || !UvTopology.HasUv(mesh, ctx.PreviewUvChannel)) continue;
                if (entry.renderer == null) continue;
                spotMat.SetPass(0);
                Graphics.DrawMeshNow(mesh, entry.renderer.localToWorldMatrix);
            }
        }

        // The overlay's mesh arrays, read once per mesh and shape instead of on every repaint:
        // mesh.vertices and mesh.triangles each copy the whole mesh. A mesh changed in place (the
        // triangle reorder of Optimize keeps its counts) moves the context's PreviewCacheVersion on.
        Mesh shellOverlayMesh;
        int shellOverlayCacheVersion = -1;
        int shellOverlayVertexCount = -1;
        long shellOverlayIndexCount = -1;
        Vector3[] shellOverlayVerts;
        int[] shellOverlayTris;

        (Vector3[] verts, int[] tris) ShellOverlayArrays(Mesh mesh)
        {
            long indexCount = 0;
            for (int s = 0; s < mesh.subMeshCount; s++) indexCount += mesh.GetIndexCount(s);
            int version = ctx.PreviewCacheVersion;
            if (mesh != shellOverlayMesh || version != shellOverlayCacheVersion
                || mesh.vertexCount != shellOverlayVertexCount || indexCount != shellOverlayIndexCount)
            {
                shellOverlayMesh = mesh;
                shellOverlayCacheVersion = version;
                shellOverlayVertexCount = mesh.vertexCount;
                shellOverlayIndexCount = indexCount;
                shellOverlayVerts = mesh.vertices;
                shellOverlayTris = mesh.triangles;
            }
            return (shellOverlayVerts, shellOverlayTris);
        }

        void DrawSelectedShellOverlay3D()
        {
            EnsureSpotMaterials();
            var hit = canvas.SelectedShellDebug;
            if (hit?.shell == null || hit.entry?.renderer == null || shellOverlayMat == null) return;

            var mesh = hit.mesh ?? hit.entry.originalMesh;
            if (mesh == null) return;

            var (verts, tris) = ShellOverlayArrays(mesh);

            shellOverlayMat.SetPass(0);
            GL.PushMatrix();
            GL.MultMatrix(hit.entry.renderer.transform.localToWorldMatrix);

            GL.Begin(GL.TRIANGLES);
            GL.Color(new Color(0.2f, 0.6f, 1f, 0.25f));
            foreach (int face in hit.shell.faceIndices)
            {
                int i0 = face * 3;
                if (i0 + 2 >= tris.Length) continue;
                GL.Vertex(verts[tris[i0]]); GL.Vertex(verts[tris[i0 + 1]]); GL.Vertex(verts[tris[i0 + 2]]);
            }
            GL.End();

            GL.Begin(GL.LINES);
            GL.Color(new Color(0.1f, 0.4f, 1f, 0.7f));
            foreach (int face in hit.shell.faceIndices)
            {
                int i0 = face * 3;
                if (i0 + 2 >= tris.Length) continue;
                var a = verts[tris[i0]]; var b = verts[tris[i0 + 1]]; var c = verts[tris[i0 + 2]];
                GL.Vertex(a); GL.Vertex(b); GL.Vertex(b); GL.Vertex(c); GL.Vertex(c); GL.Vertex(a);
            }
            GL.End();

            GL.PopMatrix();
        }

        // ── Raycast ──
        struct SceneHit
        {
            public float distance;
            public Vector2 uv;
            public int shellId;
            public MeshEntry meshEntry;
        }

        // The nearest triangle under the mouse, through the trees the previews are drawn from: the canvas builds them on a
        // worker, one mesh at a time, and only for the meshes the ray comes near.
        bool TryRaycastPreview(Ray ray, out SceneHit bestHit)
        {
            bestHit = default;
            bestHit.distance = float.MaxValue;
            bool found = false, waits = false, treeMissing = false;
            int channel = ctx.PreviewUvChannel;

            foreach (var entry in ctx.ForLod(ctx.PreviewLod))
            {
                Mesh mesh = ctx.DMesh(entry);
                if (mesh == null || entry.renderer == null || !SubmeshTopology.OnlyFaces(mesh) || !UvTopology.HasUv(mesh, channel)) continue;

                Bounds wb = MeshGeometry.TransformBounds(mesh.bounds, entry.renderer.localToWorldMatrix);
                if (!wb.IntersectRay(ray, out float aabbDist) || aabbDist > bestHit.distance) continue;

                var tree = canvas.GetPreviewBvh(ctx, mesh, channel);
                var islands = canvas.GetPreviewShellCache(ctx, mesh, channel);
                waits |= islands == null;
                treeMissing |= tree == null;
                if (tree != null) found |= RaycastPreviewMesh(entry, mesh, tree, islands, ray, ref bestHit);
            }
            sceneSpotAwaited = waits || treeMissing ? ray : (Ray?)null;
            // A mesh not ready yet may stand before what was hit.
            return found && !treeMissing;
        }

        bool RaycastPreviewMesh(MeshEntry entry, Mesh mesh, TriangleBvh tree, PreviewShellData islands, Ray ray, ref SceneHit bestHit)
        {
            // The ray as the mesh lies. Its direction keeps the mesh's scale, so a distance along it is one of the scene.
            var toLocal = entry.renderer.worldToLocalMatrix;
            Vector3 direction = toLocal.MultiplyVector(ray.direction);
            if (!(direction.sqrMagnitude > 0f)) return false;
            var hit = tree.Raycast(toLocal.MultiplyPoint3x4(ray.origin), direction, bestHit.distance);
            if (hit.triangleIndex < 0) return false;

            var tri = canvas.GetTrianglesCached(mesh);
            var uv = canvas.RdUvCached(mesh, ctx.PreviewUvChannel);
            int f = hit.triangleIndex * 3;
            if (uv == null || f + 2 >= tri.Length) return false;
            int i0 = tri[f], i1 = tri[f + 1], i2 = tri[f + 2];
            if (i0 >= uv.Length || i1 >= uv.Length || i2 >= uv.Length) return false;

            bestHit.distance = hit.t;
            bestHit.uv = uv[i0] * hit.barycentric.x + uv[i1] * hit.barycentric.y + uv[i2] * hit.barycentric.z;
            bestHit.shellId = islands != null && islands.faceToShell.TryGetValue(hit.triangleIndex, out int shell) ? shell : -1;
            bestHit.meshEntry = entry;
            return true;
        }

        // ── Focus SceneView on double-clicked shell ──
        void FocusSceneViewOnSpot(ShellUvHit uvHit)
        {
            if (uvHit.meshEntry?.renderer == null) return;
            var mesh = ctx.DMesh(uvHit.meshEntry);
            if (mesh == null) return;

            var verts = mesh.vertices;
            var tris = mesh.triangles;
            var renderer = uvHit.meshEntry.renderer;
            var tr = renderer.transform;
            var rendererBounds = renderer.bounds;

            Vector3 worldPos = rendererBounds.center;
            Vector3 faceNormal = tr.up.sqrMagnitude > 0.001f ? tr.up : Vector3.up;
            float idealDist = Mathf.Max(rendererBounds.extents.magnitude * 1.5f, 0.3f);

            var cache = canvas.GetPreviewShellCache(ctx, mesh, ctx.PreviewUvChannel);
            if (cache?.shellById != null && cache.shellById.TryGetValue(uvHit.shellId, out var shell)
                && TryShellWorldBounds(shell, tris, verts, tr, out var shellBounds))
            {
                worldPos = shellBounds.center;
                idealDist = Mathf.Max(shellBounds.extents.magnitude * 1.5f, 0.3f);
            }
            FocusFacePoint(uvHit, tris, verts, tr, ref worldPos, ref faceNormal);

            var sv = SceneView.lastActiveSceneView;
            if (sv == null) return;
            sv.pivot = worldPos;
            sv.size = idealDist;
            sv.rotation = Quaternion.LookRotation(-faceNormal);
            sv.Repaint();
        }

        static bool TryShellWorldBounds(UvShell shell, int[] tris, Vector3[] verts, Transform tr, out Bounds sb)
        {
            bool first = true;
            sb = new Bounds();
            foreach (int face in shell.faceIndices)
            {
                int fi = face * 3;
                if (fi + 2 >= tris.Length) continue;
                for (int k = 0; k < 3; k++)
                {
                    int vi = tris[fi + k];
                    if (vi >= verts.Length) continue;
                    var wp = tr.TransformPoint(verts[vi]);
                    if (first) { sb = new Bounds(wp, Vector3.zero); first = false; }
                    else sb.Encapsulate(wp);
                }
            }
            return !first;
        }

        static void FocusFacePoint(ShellUvHit uvHit, int[] tris, Vector3[] verts, Transform tr,
            ref Vector3 worldPos, ref Vector3 faceNormal)
        {
            if (uvHit.faceIndex < 0) return;
            int i0 = uvHit.faceIndex * 3;
            if (i0 + 2 >= tris.Length) return;
            int vi0 = tris[i0], vi1 = tris[i0 + 1], vi2 = tris[i0 + 2];
            if (vi0 < 0 || vi1 < 0 || vi2 < 0 || vi0 >= verts.Length || vi1 >= verts.Length || vi2 >= verts.Length) return;
            var bary = uvHit.barycentric;
            var localPos = verts[vi0] * bary.x + verts[vi1] * bary.y + verts[vi2] * bary.z;
            worldPos = tr.TransformPoint(localPos);
            var triNormal = Vector3.Cross(verts[vi1] - verts[vi0], verts[vi2] - verts[vi0]);
            if (!(triNormal.sqrMagnitude > 1e-8f)) return;
            faceNormal = tr.TransformDirection(triNormal.normalized).normalized;
            if (faceNormal.sqrMagnitude < 0.5f)
                faceNormal = tr.up.sqrMagnitude > 0.001f ? tr.up : Vector3.up;
        }

        // ════════════════════════════════════════════════════════════
        //  Canvas Overlay & Status Bar
        // ════════════════════════════════════════════════════════════

        public void OnDrawCanvasOverlay(UvCanvasView canvas, float cx, float cy, float sz)
        {
            // Shell debug overlay is handled by canvas.DrawShellDebugOverlay
        }

        public void OnDrawToolbarExtra()
        {
            // No extra toolbar items for this tool
        }

        public void OnDrawStatusBar()
        {
            int fillIdx = canvas.ActiveFillModeIndex;
            if (canvas.FillModes.Count > fillIdx && fillIdx >= 0)
            {
                string mode = canvas.FillModes[fillIdx].name;
                if (mode == "Validation") DrawValidationLegend();
                else if (mode == "Status")
                {
                    UiStatus.Swatch(UvCanvasView.cAccept, "Good", "The island came across from the source LOD with no fault.", small: true);
                    UiStatus.Swatch(UvCanvasView.cAmbig, "Small faults", "Up to 30% of the island's faces have a fault: usable, look at it after the bake.", small: true);
                    UiStatus.Swatch(UvCanvasView.cMis, "Bad", "More than 30% of the island's faces have a fault: its light is likely wrong.", small: true);
                    UiStatus.Swatch(UvCanvasView.cReject, "No place", "The island fitted nowhere on the source LOD: its faces have no lightmap UV.", small: true);
                    if (!AnyStatusShown())
                        StatusNote("Nothing to show yet", "Status shows how each island of another LOD came across from the source LOD. Run Transfer to LODs to see it.");
                }
                else if (mode == "Island Match")
                    StatusNote("One colour: one island of LOD" + ctx.SourceLodIndex,
                        "Each island of another LOD is in the colour of the island of the source LOD it took its place from.");
            }
        }

        // The colours the canvas shows now, each with its word and how many faces have it.
        void DrawValidationLegend()
        {
            var (reports, checking) = ShownReports();
            var (faces, found) = UvTransferQuality.Found(reports);
            UiStatus.Swatch(UvCanvasView.cValClean, UvTransferQuality.Good, UvTransferQuality.GoodHelp, small: true);
            foreach (var (issue, count) in found)
                UiStatus.Swatch(IssueColour(issue), UvTransferQuality.Name(issue) + " " + count, UvTransferQuality.Help(issue), small: true);
            if (checking > 0)
            {
                StatusNote(reports.Count > 1 ? $"Checking… {reports.Count - checking} of {reports.Count} meshes" : "Checking…",
                    "The lightmap UV (UV2) of the meshes shown is checked in the background. A mesh takes its colours when its check is in.");
                return;
            }
            if (faces == 0) return;
            if (reports.Exists(report => report?.overlapScanUnfinished == true))
                StatusNote("not all overlaps", "So many faces lie on one another that not every pair of them was looked at: there may be more overlaps than shown.");
            StatusNote((found.Count == 0 ? "in " : "of ") + faces + " faces", "The lightmap UV (UV2) of the meshes shown. A LOD that took its "
                + "UV from the source LOD shows the check made then, any other mesh a check of the UV2 it has.");
        }

        static Color IssueColour(TransferValidator.TriIssue issue) => issue switch
        {
            TransferValidator.TriIssue.ZeroArea => UvCanvasView.cValZero,
            TransferValidator.TriIssue.OutOfBounds => UvCanvasView.cValOOB,
            TransferValidator.TriIssue.Overlap => UvCanvasView.cValOverlap,
            TransferValidator.TriIssue.Stretched => UvCanvasView.cValStretch,
            TransferValidator.TriIssue.TexelDensity => UvCanvasView.cValTexel,
            TransferValidator.TriIssue.Inverted => UvCanvasView.cValInverted,
            _ => UvCanvasView.cValClean,
        };

        // ════════════════════════════════════════════════════════════
        //  UI Helpers
        // ════════════════════════════════════════════════════════════

        static void StatusNote(string text, string tooltip)
        {
            if (string.IsNullOrEmpty(text)) return;
            var content = new GUIContent(text, tooltip);
            GUILayout.Label(content, EditorStyles.miniLabel, GUILayout.Width(EditorStyles.miniLabel.CalcSize(content).x));
        }

        // The checks of what the canvas shows, the isolated group only (each mesh is checked once, then kept), and how many of
        // them are not in yet.
        (List<TransferValidator.ValidationReport> reports, int checking) ShownReports()
        {
            var reports = new List<TransferValidator.ValidationReport>();
            int checking = 0;
            foreach (var e in canvas.FilteredEntries(ctx))
            {
                var m = canvas.DisplayMesh(ctx, e);
                if (m == null) continue;
                reports.Add(fillData.Validation(e, m, canvas.RdUvCached(m, 1), canvas.GetTrianglesCached(m)));
                if (fillData.IsChecking(e)) checking++;
            }
            return (reports, checking);
        }

        bool AnyStatusShown()
        {
            foreach (var e in canvas.FilteredEntries(ctx))
            {
                var m = canvas.DisplayMesh(ctx, e);
                var tri = m != null ? canvas.GetTrianglesCached(m) : null;
                if (tri != null && fillData.Status(e, tri.Length / 3) != null) return true;
            }
            return false;
        }
    }
}
