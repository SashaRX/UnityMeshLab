// UvTransferWorkflow.cs — UV2 Lightmap Transfer tool for Mesh Lab.
// Setup → Repack → Transfer → Apply pipeline.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEditor;

namespace SashaRX.UnityMeshLab
{
    public partial class UvTransferWorkflow : IBenchmarkHost, IUvToolBusy
    {
        const string CancelButton = "Cancel";
        const string AutoTuneMeshCopiesTiming = "Forward auto-tune mesh copies";

        UvToolContext ctx;
        UvCanvasView canvas;

        // Surface-area scans materialize mesh vertex/index data and are far too
        // expensive to run on every OnGUI repaint. Cache the result keyed by the
        // exact mesh references it was computed from, and recompute only when
        // that set changes (or when an actual repack refreshes it).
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
        /// Cached total 3D surface area of the source-LOD meshes. Recomputed only
        /// when the mesh set changes, so a repaint no longer copies every vertex
        /// and index array. Draws no controls — the IMGUI control count must not
        /// depend on cache state.
        /// </summary>
        double GetSourceAreaPreview()
        {
            var meshes = GetRepackSourceMeshes();
            if (TryGetAreaPreview(meshes, out double area)) return area;
            return CacheAreaPreview(meshes, MeshAreaHelper.ComputeTotal3DAreaMeters(meshes));
        }

        // ── Sweep / benchmark host (Editor/Bench): the runners drive this tab's pipeline ──
        UvToolContext ISweepHost.Context => ctx;
        public SymmetrySplitShells.ThresholdMode SymmetrySplitMode { get; set; } = SymmetrySplitShells.ThresholdMode.LegacyFixed;
        void ISweepHost.ResetWorkingCopies() => ResetWorkingCopies();
        void ISweepHost.RunPipeline(string runLabel) => ExecFullPipeline(runLabel);
        void IBenchmarkHost.Bind(LODGroup lodGroup) { ctx.Refresh(lodGroup); OnRefresh(); }

        // ── Internal tab ──
        enum Tab { Setup, Repack, Transfer }
        Tab tab = Tab.Setup;

        // ── UV0 analysis ──
        readonly Dictionary<int, Uv0Report> uv0Reports = new Dictionary<int, Uv0Report>();
        bool uv0Analyzed, uv0Welded;

        // ── Foldouts ──
        readonly Dictionary<int, bool> lodFoldouts = new Dictionary<int, bool>();
        readonly Dictionary<int, bool> transferLodFoldouts = new Dictionary<int, bool>();
        readonly Dictionary<int, bool> reportLodFoldouts = new Dictionary<int, bool>();
        bool foldUv0Analysis;
        bool foldValidationOverlay;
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
        // The "Run Full Pipeline", "Run Repack only", "Run Transfer only",
        // "Repack All" (Repack tab), and "Transfer All Targets" (Transfer
        // tab) buttons all schedule async work that yields during native
        // pack / shell transfer. Without a gate, a second click while the
        // first run is in flight launches an interleaving second run that
        // mutates shared state (stageOutcome, MeshEntries, caches,
        // ctx.HasRepack/HasTransfer) and corrupts results. The buttons
        // wrap themselves in EditorGUI.DisabledScope on this flag AND the
        // FireAndForget helper short-circuits if it's already set, so even
        // a stale event reaching the click path can't double-trigger.
        bool _pipelineInFlight;
        readonly List<System.Action> whenIdle = new List<System.Action>();

        bool IUvToolBusy.Busy => _pipelineInFlight;

        /// <summary>Why an action that changes the model or writes its UV2 is off while the pipeline runs.</summary>
        string PipelineBusy => _pipelineInFlight ? "Wait for the pipeline to finish." : null;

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
            foreach (var entry in entries)
                if (!ctx.MeshEntries.Contains(entry))
                    throw new System.OperationCanceledException("The model in Mesh Lab changed while the operation ran; its results were discarded.");
        }

        internal void RunCapturedPipeline()
        {
            if (_pipelineInFlight || UvProgress.IsActive) throw new InvalidOperationException("Wait for the active operation to finish.");
            if (!HasModel) throw new InvalidOperationException("Select a LODGroup or a mesh first.");
            ctx.CaptureNextTransfer = true;
            FireAndForget(ExecFullPipelineAsync, "Captured Full Pipeline");
        }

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
                    if (t.IsFaulted)
                    {
                        var ex = t.Exception?.GetBaseException();
                        UvtLog.Error($"[Pipeline] '{label}' failed: {ex?.Message}");
                        if (ex != null) UvtLog.Error(ex.StackTrace);
                        // If the inner code didn't already close its
                        // UvProgress scope, fail it so the strip stops
                        // showing a stale "running…" state.
                        if (UvProgress.IsActive) UvProgress.Fail(ex?.Message ?? "error");
                    }
                    RequestRepaint?.Invoke();
                }, TaskScheduler.FromCurrentSynchronizationContext());
            }
            catch (System.Exception ex)
            {
                // Synchronous throw before the Task even starts.
                EndPipelineOperation();
                UvtLog.Error($"[Pipeline] '{label}' failed to start: {ex.Message}");
                if (UvProgress.IsActive) UvProgress.Fail(ex.Message);
                RequestRepaint?.Invoke();
            }
        }
        Vector2 reportScroll;

        // ── Sidecar ──
        string selectedSidecarPath, selectedResetLabel;
        int setupLodSelectionId = -1;
        int setupRendererSelectionId = -1;
        bool setupSelectionHasRenderers;
        int setupStandaloneSelectionId = -1;
        int setupStandaloneMeshCount;
        List<(GameObject go, int lodIndex)> setupStandaloneSiblings;
        int setupStandaloneParentCount = -1;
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

        // Aggregate defects of the running auto-tune attempt's transfer stage
        // (see AutoTuneScore). Only that stage collects them; ordinary Transfer
        // runs neither measure nor retain anything for scoring.
        AutoTuneScore attemptScore;
        bool scoringAttempt;
        // Whether the last full pipeline stopped at a cancel request rather than a failure.
        bool fullPipelineCancelled;

        // ── Preview ──
        // Three mutually-exclusive preview modes. Only one should be active at a time.
        // lightmapBackups stores original renderer materials for restoration when
        // lightmap preview is active.
        bool checkerEnabled, shellColorPreviewEnabled;
        Material lightmapPreviewMat;
        bool lightmapPreviewActive;
        readonly Dictionary<Renderer, Material[]> lightmapBackups = new Dictionary<Renderer, Material[]>();

        /// <summary>Appends this workflow's lightmap preview layer for the renderer, if one exists.</summary>
        /// <param name="renderer">The renderer whose preview backup is requested.</param>
        /// <param name="layers">The destination list; existing entries are retained.</param>
        /// <exception cref="System.ArgumentNullException"><paramref name="renderer"/> is null.</exception>
        internal void CollectLightmapMaterialLayers(
            Renderer renderer, List<PreviewSafetyGuard.MaterialLayer> layers)
        {
            if (lightmapBackups.TryGetValue(renderer, out var materials))
                layers.Add(new PreviewSafetyGuard.MaterialLayer(lightmapPreviewMat, materials));
        }

        // ── Scene ──
        double sceneSpotLastRaycastTime;
        const double sceneSpotThrottleSec = 0.033;
        // Per-hover triangle budget for the SceneView pick. Sized to cover a typical
        // 20-50k tri LOD0 game mesh (and a few of them) so hover keeps working on
        // real assets, while still bounding the per-mousemove cost.
        const int sceneSpotTriangleBudget = 100000;
        double sceneSpotLastBudgetWarnTime;
        const double sceneSpotBudgetWarnIntervalSec = 5.0;

        // ════════════════════════════════════════════════════════════
        //  Lifecycle
        // ════════════════════════════════════════════════════════════

        public void OnActivate(UvToolContext ctx, UvCanvasView canvas)
        {
            this.ctx = ctx;
            this.canvas = canvas;
            canvas.OnDoubleClickShell = FocusSceneViewOnSpot;
            UpdateSelectedSidecar();
            TryLoadSettingsFromSidecar();
            TryRestoreShellMatchFromSidecar();
        }

        public void OnDeactivate()
        {
            RestoreAllPreviews();
            DestroySpotMaterials();
        }

        internal void InvalidateTransferSource(Mesh mesh)
        {
            if (!mesh) return;
            if(ctx?.MeshEntries!=null) foreach(var entry in ctx.MeshEntries) entry.forwardUvReference=null;
            var keys = crossLodHints.Where(kv => kv.Value.sourceMesh == mesh).Select(kv => kv.Key).ToArray();
            foreach (var key in keys) crossLodHints.Remove(key);
        }

        public void OnRefresh() => RefreshState(reloadSettings: true);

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
            TryRestoreShellMatchFromSidecar();
            UpdateSelectedSidecar();
            if (reloadSettings) TryLoadSettingsFromSidecar();
        }

        // ════════════════════════════════════════════════════════════
        //  Fill Modes
        // ════════════════════════════════════════════════════════════

        public IEnumerable<UvCanvasView.FillModeEntry> GetFillModes()
        {
            yield return new UvCanvasView.FillModeEntry { name = "Shells", drawCallback = DrawFillShells, shellColors = true };
            yield return new UvCanvasView.FillModeEntry { name = "Status", drawCallback = DrawFillStatus };
            yield return new UvCanvasView.FillModeEntry { name = "Shell Match", drawCallback = DrawFillShellMatch };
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
        readonly UvFillData.Cache fillData = new UvFillData.Cache();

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
            cv.GlFillShellMatch(cx, cy, sz, uvs, tri, tri.Length / 3, uvs.Length, entry.shellTransferResult.vertexToSourceShell);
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
        //  Sidebar
        // ════════════════════════════════════════════════════════════

        public void OnDrawSidebar()
        {
            EditorGUILayout.BeginHorizontal(EditorStyles.toolbar);
            TBtn("Setup", Tab.Setup);
            TBtn("Repack", Tab.Repack);
            TBtn("Transfer", Tab.Transfer);
            EditorGUILayout.EndHorizontal();
            EditorGUILayout.Space(2);
            switch (tab)
            {
                case Tab.Setup:    DrawSetup();    break;
                case Tab.Repack:   DrawRepack();   break;
                case Tab.Transfer: DrawTransfer(); break;
            }
        }

        void TBtn(string l, Tab t)
        {
            var bg = GUI.backgroundColor;
            if (tab == t) GUI.backgroundColor = new Color(.35f,.65f,1f);
            if (GUILayout.Button(l, EditorStyles.toolbarButton)) tab = t;
            GUI.backgroundColor = bg;
        }

        // ──────────────── Setup ────────────────

        void DrawSetup()
        {
            EditorGUI.BeginChangeCheck();
            ctx.LodGroup = (LODGroup)EditorGUILayout.ObjectField("LODGroup", ctx.LodGroup, typeof(LODGroup), true);
            if (EditorGUI.EndChangeCheck()) { ctx.Refresh(ctx.LodGroup); OnRefresh(); }

            if (ctx.LodGroup != null)
            {
                ctx.SourceLodIndex = EditorGUILayout.IntSlider("Source LOD", ctx.SourceLodIndex, 0, ctx.LodCount - 1);
                EditorGUILayout.Space(2);
                DrawMeshPartsSection();
                DrawSetupLods();
            }
            else if (ctx.StandaloneMesh) DrawWithoutLodGroupSetup();
            else { DrawMissingLodGroupSetup(); return; }

            if (selectedSidecarPath != null)
            {
                EditorGUILayout.Space(4);
                EditorGUILayout.HelpBox("UV2 applied: " + selectedResetLabel + "\n" + selectedSidecarPath, MessageType.Info);
            }

            bool anyModified = ctx.MeshEntries.Any(e => e.wasWelded || e.repackedMesh != null || e.transferredMesh != null);
            if (anyModified)
            {
                EditorGUILayout.Space(2);
                ColorBtn(new Color(.9f,.35f,.35f), "Reset All Working Copies", 20, ResetWorkingCopies);
            }

            EditorGUILayout.Space(6);
            DrawPipelineSection();

            // ── Debug / diagnostics ──
            // Hidden by default — toggleable from Project Settings ▸ Mesh Lab
            // ▸ Developer. Houses UV0 Analysis & Fix; the sweep, the benchmark
            // and the log filters live in the Diagnostics tab.
            if (DebugUi.Enabled)
                DrawSetupDebugSection();
        }

        void DrawMissingLodGroupSetup()
        {
            var selected = Selection.activeGameObject;
            var siblings = LodGroupUtility.FindLodSiblings(selected);

            if (siblings != null && siblings.Count > 0)
            {
                DrawDetectedLodGroupSetup(selected, siblings);
            }
            else if (LodGroupUtility.HasAmbiguousLodChains(selected))
            {
                EditorGUILayout.HelpBox("Multiple LOD chains detected. Select a mesh from the chain to create its LODGroup, " +
                    "or gather every chain into one LODGroup here by the _LOD{N} names.", MessageType.Info);
                EditorGUILayout.Space(6);
                DrawAddLodGroupByNameButton(selected);
            }
            else if (selected != null && SetupSelectionHasRenderers(selected))
            {
                DrawRendererLodGroupSetup(selected);
            }
            else
            {
                EditorGUILayout.HelpBox(
                    "Assign LODGroup or select a GameObject.",
                    MessageType.Info);
            }
        }

        void DrawDetectedLodGroupSetup(GameObject selected, List<(GameObject go, int lodIndex)> siblings)
        {
            RefreshSetupSelectionCache(selected, siblings);
            EditorGUILayout.HelpBox(
                "LOD objects detected but no LODGroup assigned. Create one to continue.",
                MessageType.Info);
            EditorGUILayout.Space(4);
            EditorGUILayout.LabelField("Detected LODs", EditorStyles.boldLabel);
            foreach (var (go, lodIndex, rendererCount, triangleCount) in cachedSetupDetectedLods)
            {
                EditorGUILayout.LabelField(
                    $"  LOD{lodIndex}: {go.name}  ({rendererCount} renderer{(rendererCount != 1 ? "s" : "")}, {triangleCount:N0} tris)",
                    EditorStyles.miniLabel);
            }

            EditorGUILayout.Space(6);
            var bgc = GUI.backgroundColor;
            GUI.backgroundColor = new Color(.4f, .8f, .4f);
            if (GUILayout.Button("Add LOD Group", GUILayout.Height(28)))
            {
                var lodGroup = LodGroupUtility.CreateLodGroupStatic(siblings);
                ctx.Refresh(lodGroup);
                OnRefresh();
                RequestRepaint?.Invoke();
            }
            GUI.backgroundColor = bgc;
        }

        void DrawRendererLodGroupSetup(GameObject selected)
        {
            int meshes = SetupStandaloneSelection(selected).meshes;
            if (meshes == 0)
            {
                EditorGUILayout.HelpBox(
                    "No LOD siblings detected, but child renderers found.\n" +
                    "Add LOD Group gathers them into one LODGroup: names ending _LOD{N} go to LOD N, the rest to LOD0; " +
                    "LODGroups below are replaced.",
                    MessageType.Info);
                EditorGUILayout.Space(6);
                DrawAddLodGroupByNameButton(selected);
                return;
            }
            // One block, two ways: a model without LODs needs no LODGroup, so that comes first.
            if (UiEmptyState.Draw("No LODGroup on '" + selected.name + "'",
                    "Its " + MeshCount(meshes) + " can take a new UV2 as they are, with nothing to transfer, " +
                    "or be gathered into a LODGroup to transfer to their LODs.",
                    "New UV2 Without LODGroup", TakeWithoutLodGroupTooltip(selected)))
                TakeWithoutLodGroup(selected);
            EditorGUILayout.Space(UiTheme.RowGap);
            if (UiActions.Button("Add LOD Group",
                    "Gather the renderers into one LODGroup on '" + selected.name + "': names ending _LOD{N} go to LOD N, " +
                    "the rest to LOD0; LODGroups below are replaced. With Undo.", UiRole.Apply))
            {
                AddLodGroupByName(selected);
                GUIUtility.ExitGUI();
            }
        }

        // ──────────────── Setup without a LODGroup ────────────────
        //
        // A model without LODs (an interior part, a prop): its meshes all count as LOD0 and the
        // pipeline builds one new UV2 for them. Analyze, Weld, Symmetry Split and Repack run as for
        // a LODGroup's source LOD; there is nothing to transfer, and Apply UV2 follows right here.
        // Drawn through the shared layer (Editor/Ui, Documentation~/UI_GUIDELINES.md).

        const string StandaloneMeshesFold = "Uv2Transfer.WithoutLodGroup.Meshes";

        void DrawWithoutLodGroupSetup()
        {
            var selected = Selection.activeGameObject;
            var root = ctx.StandaloneRoot;
            int count = ctx.MeshEntries.Count;
            var first = ctx.MeshEntries[0].renderer;
            string model = root ? "'" + root.name + "'" : first ? "'" + first.name + "'" : "This mesh";
            UiSection.Draw("Without LODGroup", () =>
            {
                bool takes = ctx.StandaloneTakesUv2;
                if (takes)
                    UiStatus.Line(UiState.Ok, model + ": " + MeshCount(count) + " as LOD0, a new UV2",
                        "Run Full Pipeline builds one new UV2 atlas for these meshes (one per mesh with Atlas per mesh): " +
                        "Analyze, Weld, Symmetry Split and Repack as for a LODGroup's source LOD. There are no LODs to transfer to; " +
                        "Apply UV2 writes the result.");
                else
                    UiStatus.Message(UiState.Warning, model + " takes no new UV2: a collision mesh, a renderer turned off " +
                        "or one inside a LODGroup is only shown. Select the model it belongs to.");

                var (siblings, meshes) = SetupStandaloneSelection(selected);
                if (takes && siblings != null && siblings.Count > 0)
                {
                    UiStatus.Message(UiState.Warning, "LOD objects found next to it. Add a LODGroup to transfer the UV2 to them.");
                    if (UiActions.Button("Add LOD Group",
                            "Create a LODGroup from the LOD objects found next to the selection; the pipeline then transfers the UV2 to them.",
                            UiRole.Apply, PipelineBusy))
                    {
                        var lodGroup = LodGroupUtility.CreateLodGroupStatic(siblings);
                        ctx.Refresh(lodGroup);
                        OnRefresh();
                        RequestRepaint?.Invoke();
                        GUIUtility.ExitGUI();
                    }
                }
                else if (!root && selected != null)
                {
                    // One mesh shown: offer the model it belongs to, the selection's or its parent's meshes.
                    var model = meshes > 1 ? selected : selected.transform.parent ? selected.transform.parent.gameObject : null;
                    int modelMeshes = model == selected ? meshes : SetupStandaloneParentMeshCount(model);
                    if (modelMeshes > 1 && UiActions.Button("All " + modelMeshes + " Meshes Under '" + model.name + "'",
                            TakeWithoutLodGroupTooltip(model), blockedBy: PipelineBusy))
                        TakeWithoutLodGroup(model);
                }

                if (!UiSection.Fold(StandaloneMeshesFold, "Meshes", count <= 8, count.ToString())) return;
                var parts = MeshParts(ctx.MeshEntries.Where(e => e.renderer != null && e.originalMesh != null));
                if (parts.Count > 1) { DrawMeshPartRows(parts); return; }
                using (new EditorGUI.DisabledScope(_pipelineInFlight))
                    foreach (var e in ctx.MeshEntries)
                        if (e.renderer != null && e.originalMesh != null) DrawSetupMeshRow(e);
            });
        }

        static string MeshCount(int meshes) => meshes + " mesh" + (meshes == 1 ? "" : "es");

        static string TakeWithoutLodGroupTooltip(GameObject selected) =>
            "Take every active mesh under '" + selected.name + "' outside a LODGroup, collision meshes left out, " +
            "as one model without LODs: the pipeline builds a new UV2 for them and transfers nothing.";

        void TakeWithoutLodGroup(GameObject selected)
        {
            ctx.RefreshStandaloneHierarchy(selected);
            UvtLog.Info($"[Setup] '{selected.name}' without a LODGroup: {MeshCount(ctx.MeshEntries.Count)} take a new UV2.");
            OnRefresh();
            RequestRepaint?.Invoke();
            GUIUtility.ExitGUI();
        }

        /// <summary>
        /// The LOD objects next to the selection and how many meshes a model without a LODGroup
        /// would take from it: read once per selection, not on every repaint.
        /// </summary>
        (List<(GameObject go, int lodIndex)> siblings, int meshes) SetupStandaloneSelection(GameObject selected)
        {
            int selectionId = selected != null ? selected.GetInstanceID() : -1;
            if (selectionId != setupStandaloneSelectionId)
            {
                setupStandaloneSelectionId = selectionId;
                setupStandaloneMeshCount = UvToolContext.StandaloneRenderers(selected).Count;
                setupStandaloneSiblings = selected != null ? LodGroupUtility.FindLodSiblings(selected) : null;
                setupStandaloneParentCount = -1;
            }
            return (setupStandaloneSiblings, setupStandaloneMeshCount);
        }

        // The meshes under the selection's parent, read with the selection's (SetupStandaloneSelection
        // is called first and resets it when the selection changes).
        int SetupStandaloneParentMeshCount(GameObject parent)
        {
            if (setupStandaloneParentCount < 0)
                setupStandaloneParentCount = UvToolContext.StandaloneRenderers(parent).Count;
            return setupStandaloneParentCount;
        }

        void DrawAddLodGroupByNameButton(GameObject selected)
        {
            var bgc = GUI.backgroundColor;
            GUI.backgroundColor = new Color(.4f, .8f, .4f);
            if (GUILayout.Button("Add LOD Group", GUILayout.Height(28))) AddLodGroupByName(selected);
            GUI.backgroundColor = bgc;
        }

        void AddLodGroupByName(GameObject selected)
        {
            var lodGroup = LodHierarchy.CreateByName(selected, out int levels, out int removed);
            if (lodGroup == null) return;
            UvtLog.Info($"[Setup] Created LODGroup on '{selected.name}': {levels} LOD level(s) by name" +
                (removed > 0 ? $", {removed} LODGroup(s) below replaced." : "."));
            ctx.Refresh(lodGroup);
            OnRefresh();
            RequestRepaint?.Invoke();
        }

        void DrawSetupLods()
        {
            for (int li = 0; li < ctx.LodCount; li++)
            {
                var ee = ctx.MeshEntries.Where(e => e.lodIndex == li).ToList();
                if (ee.Count == 0) continue;
                bool src = li == ctx.SourceLodIndex;
                var c = GUI.contentColor;
                if (src) GUI.contentColor = new Color(.4f,.85f,1f);
                string header = (src ? "LOD " + li + " (Source)" : "LOD " + li + " (Target)") + "  [" + ee.Count + "]";
                if (!lodFoldouts.ContainsKey(li)) lodFoldouts[li] = false;
                lodFoldouts[li] = EditorGUILayout.Foldout(lodFoldouts[li], header, true);
                GUI.contentColor = c;
                if (!lodFoldouts[li]) continue;
                if (ee.Count > 1) DrawLodIncludeRow(li, ee);
                using (new EditorGUI.DisabledScope(_pipelineInFlight))
                    foreach (var e in ee)
                        DrawSetupMeshRow(e);
            }

        }

        static void DrawSetupMeshRow(MeshEntry e)
        {
            EditorGUILayout.BeginHorizontal();
            e.include = EditorGUILayout.Toggle(e.include, GUILayout.Width(14));
            string badge = SetupMeshBadge(e);
            string name = e.renderer.name;
            if (name.Length > 22) name = name.Substring(0, 20) + "..";
            EditorGUILayout.LabelField(badge + name, EditorStyles.miniLabel, GUILayout.MinWidth(60));
            var m = e.originalMesh;
            EditorGUILayout.LabelField("V:" + m.vertexCount + " T:" + MeshHygieneUtility.GetTriangleCount(m), EditorStyles.miniLabel, GUILayout.Width(80));
            EditorGUILayout.EndHorizontal();
        }

        static string SetupMeshBadge(MeshEntry entry)
        {
            if (entry.repackedMesh != null) return "[R]";
            if (entry.transferredMesh != null) return "[T]";
            if (entry.wasWelded) return "[W]";
            return entry.hasExistingUv2 ? "[UV2]" : "";
        }

        // ──────────────── Setup tab debug section ──────────────────────
        //
        // UV0 Analysis & Fix — a diagnostic that edits this tab's working
        // meshes, so it stays here. Gated by Show Debug UI (DebugUi.Enabled)
        // so shipping artists see a clean Setup tab.
        void DrawSetupDebugSection()
        {
            EditorGUILayout.Space(10);
            DebugUi.Banner();
            EditorGUILayout.Space(4);
            foldUv0Analysis = EditorGUILayout.Foldout(foldUv0Analysis, "UV0 Analysis & Fix", true);
            if (!foldUv0Analysis) return;
            ColorBtn(new Color(.5f,.7f,.9f), "Analyze UV0", 22, ExecAnalyzeUv0);
            if (!uv0Analyzed) return;
            bool anyIssues = DrawUv0Reports();
            bool hasTargetLods = ctx.MeshEntries.Any(e => e.include && e.lodIndex != ctx.SourceLodIndex);
            if ((anyIssues || hasTargetLods) && !uv0Welded)
                ColorBtn(new Color(.9f,.7f,.2f), "Weld (false seams + source-guided)", 22,
                    () => ExecWeldUv0(runMeshoptFirst: stageWeldRunMeshopt));
            else if (uv0Welded)
                EditorGUILayout.LabelField("UV0 welded", EditorStyles.miniLabel);
        }

        bool DrawUv0Reports()
        {
            bool anyIssues = false;
            foreach (var r in uv0Reports.Values)
            {
                EditorGUILayout.LabelField(r.meshName + ": " + r.totalShells + " shells", EditorStyles.miniLabel);
                if (r.falseSeamPairs > 0) { anyIssues = true; EditorGUILayout.LabelField($"  {r.falseSeamPairs} false seams", EditorStyles.miniLabel); }
                if (!r.HasIssues) EditorGUILayout.LabelField("  No issues", EditorStyles.miniLabel);
            }
            return anyIssues;
        }

        // ──────────────── Pipeline section (Setup tab) ────────────────
        //
        // Replaces the old freestanding "Repack" header + scattered SymSplit
        // toggles with a single stage-oriented panel. Each stage:
        //   • can be toggled on/off (skipped from the Full Pipeline run);
        //   • has its specific settings nested directly underneath when on;
        //   • shows a coloured stripe on the left for at-a-glance state.
        // The big "Run Full Pipeline" button at the bottom drives every
        // enabled stage in order: Analyze → Weld → SymSplit → Repack → Transfer.
        void DrawPipelineSection()
        {
            EditorGUILayout.LabelField("Pipeline", EditorStyles.boldLabel);
            EditorGUILayout.LabelField(
                "Toggle stages to include in Run Full Pipeline. Stage-specific settings appear when enabled.",
                EditorStyles.miniLabel);
            EditorGUILayout.Space(2);

            // 1. Analyze UV0 — diagnostic only, cheap.
            DrawStageRow(1, "Analyze UV0",
                "Diagnose UV0 seams and count shells. Cheap; recommended to leave on.",
                ref stageRunAnalyzeUv0, hasSettings: false, drawSettings: null);

            // 2. Weld UV0 — UV-aware false-seam weld (+ optional meshopt
            //    GPU dedup as a clearly-separated sub-step).
            DrawStageRow(2, "Weld UV0",
                "Merge false-seam vertices (UV0 verts that share a 3D edge + matching UV "
                + "but were split). Instance-pair guard blocks welds across mirror / N-fold "
                + "shells. Required for clean shell extraction in Repack and Transfer.",
                ref stageRunWeldUv0, hasSettings: true, drawSettings: DrawWeldStageSettings);

            // 3. Symmetry split — uses inverted skipSymmetrySplitStep field
            // so existing diagnostic flag continues to work elsewhere.
            bool runSym = !skipSymmetrySplitStep;
            DrawStageRow(3, "Symmetry Split",
                "Split mirrored / overlapping UV0 shells in the source so each "
                + "physical surface gets its own atlas tile. Auto-tunes the "
                + "separation threshold across a few values and picks the best.",
                ref runSym, hasSettings: true, drawSettings: DrawSymmetryStageSettings);
            skipSymmetrySplitStep = !runSym;

            // 4. Repack — main settings live here so users see resolution etc.
            // at the same place as the stage toggle.
            DrawStageRow(4, "Repack (xatlas)",
                "Pack source LOD UVs into a clean UV2 atlas using xatlas. "
                + "Auto-resolution from texel density is the default; the "
                + "Mode picker below switches to manual resolution.",
                ref stageRunRepack, hasSettings: true, drawSettings: DrawRepackStageSettings);

            // 5. Transfer: nothing to transfer to without a LODGroup.
            bool hasTargets = ctx.LodGroup != null && HasIncludedTransferTargets(ctx.MeshEntries, ctx.SourceLodIndex);
            if (WithoutLodGroup)
            {
                // Repack makes the new UV2 here: without it the run ends with nothing to apply.
                if (!stageRunRepack)
                    UiStatus.Message(UiState.Warning, "Repack is off: without a LODGroup the pipeline then builds no new UV2.");
                // The step stays in the list, marked as not needed, so the order reads the same.
                UiStatus.Line(UiState.Skipped, "5  Transfer to LODs: no LODGroup, nothing to transfer",
                    "A model without a LODGroup has only LOD0: its new UV2 is the result of Repack.");
                DrawPipelineActions(false);
                return;
            }
            DrawStageRow(5, "Transfer to LODs",
                hasTargets
                    ? "Project source UV2 onto every included target LOD."
                    : "No target LODs included — Transfer will skip even when enabled.",
                ref stageRunTransfer, hasSettings: true, drawSettings: DrawTransferStageSettings, dimmed: !hasTargets);

            DrawPipelineActions(hasTargets);
        }


        void DrawTransferStageSettings()
        {
            EditorGUI.BeginChangeCheck();
            bool share = EditorGUILayout.ToggleLeft(
                new GUIContent("One lightmap for all LODs (LOD0's)",
                    "On: the model is baked once, for LOD0, and every other LOD reads that same lightmap, so its UV2 must lie over "
                    + "LOD0's (one atlas and scale/offset for the LODGroup, as Bakery's shared LOD UVs). Off: each LOD is baked into a lightmap of its own. "
                    + "A target shell collapsed to a point or a line (a rejected shell stays at 0,0) would read one texel; "
                    + "its faces take the UV2 of the source LOD's surface under them instead (LOD0 unless Source LOD is set to another), overlapping other faces there. "
                    + "Reverse UV: an island of a coarser LOD that continues on no LOD0 face takes the UV2 of the LOD0 surface under it, and no atlas space. "
                    + "Leave off when each LOD bakes into a lightmap of its own. Saved in the sidecar."),
                ctx.LodsShareLod0Lightmap);
            if (!EditorGUI.EndChangeCheck()) return;
            ctx.LodsShareLod0Lightmap = share;
            // A refresh of the same model before the next save must not restore the stored value.
            lodsShareLod0LightmapChanged = true;
        }

        void DrawWeldStageSettings()
        {
            stageWeldRunMeshopt = EditorGUILayout.ToggleLeft(
                new GUIContent("Pre-optimize (triangle order)",
                    "Order triangles for GPU cache/overdraw locality while preserving "
                    + "vertex identity, UV streams and chart seams. The UV-aware "
                    + "edge weld follows this step."),
                stageWeldRunMeshopt);
        }


        void DrawSymmetryStageSettings()
        {
            SymmetrySplitMode = (SymmetrySplitShells.ThresholdMode)EditorGUILayout.EnumPopup(
                new GUIContent("Threshold mode",
                    "Strategy for picking the SymSplit separation threshold. "
                    + "Legacy Fixed uses 0.10; Adaptive picks per-shell from area."),
                SymmetrySplitMode);
            SymmetrySplitShells.CurrentThresholdMode = SymmetrySplitMode;
            // Advanced / debug-only toggle — hidden from production UI.
            if (DebugUi.Enabled)
            {
                splitTargetsInSymmetryStep = EditorGUILayout.ToggleLeft(
                    new GUIContent("Split the other LODs too (debug)",
                        "Off: only the source LOD's mirrored shells are split; the other LODs take their UV2 from it in Transfer. "
                        + "On: the split is also run on every included LOD's own mesh. "
                        + "Coordinated across LODs so each surface keeps its identity."),
                    splitTargetsInSymmetryStep);
            }
        }


        const string AtlasPerMeshLabel = "Atlas per mesh";
        const string AtlasPerMeshTooltip =
            "Off: every mesh of the model shares one UV2 atlas over [0,1], for one lightmap of the whole model.\n"
            + "On: each mesh (its LODs together, by name without _LOD{N}) gets a UV2 atlas of its own over the whole [0,1] square, "
            + "for a lightmap per mesh. The atlases then lie on top of each other, so the canvas lists the meshes at its right "
            + "(the divider beside it is dragged) to see one atlas at a time.";

        void DrawRepackStageSettings()
        {
            // Vertical layout — sidebar is narrow and the previous
            // three-column row truncated labels ("Resolutior", "Pa",
            // "B "). One control per line, default labelWidth handles
            // alignment correctly even under indentLevel.

            // Mode picker — using friendly labels so the enum value
            // "AutoFromTexelDensity" doesn't show up as a run-on.
            int modeIdx = ctx.RepackResolutionMode == ResolutionMode.AutoFromTexelDensity ? 1 : 0;
            int newModeIdx = EditorGUILayout.Popup(
                new GUIContent("Mode",
                    "Manual: pick atlas resolution (px) — the tool reports effective texel density.\n"
                    + "Auto from texel density: pick target tex/m — the tool derives atlas size from "
                    + "total 3D area."),
                modeIdx,
                new[] { "Manual", "Auto from texel density" });
            ctx.RepackResolutionMode = newModeIdx == 1
                ? ResolutionMode.AutoFromTexelDensity
                : ResolutionMode.Manual;

            // Show only the active driver — opposite mode's field
            // would confuse the user (Manual Resolution staying on
            // screen while Auto-mode preview says "atlas 64 px" was
            // exactly the contradiction we just had).
            if (ctx.RepackResolutionMode == ResolutionMode.Manual)
            {
                ctx.AtlasResolution = EditorGUILayout.IntField(
                    new GUIContent("Resolution (px)",
                        "Atlas resolution in pixels. Power-of-two values recommended (64..4096)."),
                    ctx.AtlasResolution);
            }
            else
            {
                ctx.LightmapDensity = EditorGUILayout.Slider(
                    new GUIContent("Texels per meter",
                        "Target lightmap density. Atlas size = ceil_pow2(sqrt(area × density² / coverage))."),
                    ctx.LightmapDensity, 0.5f, 100f);
            }

            ctx.ShellPaddingPx = EditorGUILayout.IntSlider(
                new GUIContent("Shell padding (px)",
                    "Inter-shell padding in atlas pixels. Prevents bleed between neighbours."),
                ctx.ShellPaddingPx, 0, 16);
            ctx.BorderPaddingPx = EditorGUILayout.IntSlider(
                new GUIContent("Border padding (px)",
                    "Atlas-edge padding in pixels."),
                ctx.BorderPaddingPx, 0, 16);

            ctx.RepackPerMesh = UiFields.Check(AtlasPerMeshLabel, AtlasPerMeshTooltip, ctx.RepackPerMesh);
            DrawJunctionCutOption();

            // Texel density preview — live summary of the resolved
            // atlas size so the user sees what xatlas will actually
            // pack into without having to switch to the Repack tab.
            double total3DArea = GetSourceAreaPreview();
            string previewLine;
            if (ctx.RepackResolutionMode == ResolutionMode.AutoFromTexelDensity)
            {
                uint autoRes = MeshAreaHelper.ComputeAutoResolution(
                    total3DArea, ctx.LightmapDensity, ctx.TargetUvCoverage);
                previewLine =
                    $"area {total3DArea:F2} m²  ·  density {ctx.LightmapDensity:F1} tex/m  " +
                    $"→  atlas ≥ {autoRes} px";
            }
            else
            {
                int resForDisplay = Mathf.Max(1, ctx.AtlasResolution);
                double effDensity = total3DArea > 0.0
                    ? resForDisplay / System.Math.Sqrt(total3DArea / Mathf.Max(0.0001f, ctx.TargetUvCoverage))
                    : 0.0;
                previewLine =
                    $"area {total3DArea:F2} m²  ·  atlas {resForDisplay} px  " +
                    $"→  effective ≈ {effDensity:F1} tex/m";
            }
            EditorGUILayout.LabelField(previewLine, EditorStyles.miniLabel);
        }

        void DrawPipelineActions(bool hasTargets)
        {
            // Primary action — wrapped in EditorGUI.DisabledScope on the
            // in-flight gate so the button visibly greys out while a run is
            // active. FireAndForget catches Task faults so an exception
            // mid-pipeline can't leave the strip stuck on a stale phase.
            EditorGUILayout.Space(6);
            using (new EditorGUI.DisabledScope(_pipelineInFlight || !HasModel))
            {
                ColorBtn(new Color(.2f, .75f, .95f), "▶ Run Full Pipeline", 30,
                    () => FireAndForget(ExecFullPipelineAsync, "Run Full Pipeline"));

                // Step shortcuts for iterative work — bypasses the full
                // pipeline and runs only the named stage so the user can poke
                // at Repack (resolution / padding tweaks) or Transfer (LOD
                // inclusion tweaks) in a tight loop without re-running
                // Analyze / Weld / SymSplit every time.
                using (new EditorGUILayout.HorizontalScope())
                {
                    using (new EditorGUI.DisabledScope(!HasModel))
                    {
                        if (GUILayout.Button(new GUIContent("Run Repack only",
                                "Skip Analyze / Weld / SymSplit and run only Repack on the source LOD."),
                                GUILayout.Height(22)))
                            FireAndForget(ExecRepackOnlyAsync, "Run Repack only");
                    }
                    if (!WithoutLodGroup) DrawRunTransferOnlyButton(hasTargets);
                }
                if (!WithoutLodGroup) DrawReverseTransferActions();
            }
            // Without a LODGroup the result is final after Repack: apply it from Setup.
            if (!WithoutLodGroup || !CanApplyUv2(ctx.HasRepack, ctx.HasTransfer)) return;
            using (new EditorGUI.DisabledScope(_pipelineInFlight)) DrawApplyUv2Actions();
        }

        void DrawRunTransferOnlyButton(bool hasTargets)
        {
            using (new EditorGUI.DisabledScope(!HasTransferSource() || !hasTargets))
            {
                if (GUILayout.Button(new GUIContent("Run Transfer only",
                        "Re-run Transfer against the source UV2: the repacked atlas, else the source LOD's own UV2."),
                        GUILayout.Height(22)))
                {
                    FireAndForget(ExecTransferAllAsync, "Run Transfer only");
                }
            }
        }

        // Single pipeline stage row: ordinal badge + coloured state stripe +
        // toggle label + optional nested settings (drawn when enabled).
        void DrawStageRow(int ordinal, string title, string tooltip,
                          ref bool enabled, bool hasSettings, Action drawSettings,
                          bool dimmed = false)
        {
            // Reserve the row rect so we can paint a left stripe before the
            // controls. Default control height is the IMGUI single-line height.
            float lineH = EditorGUIUtility.singleLineHeight + 2f;
            var rowRect = GUILayoutUtility.GetRect(0, lineH, GUILayout.ExpandWidth(true));

            // Left stripe: green when enabled, grey when disabled.
            var stripeRect = new Rect(rowRect.x, rowRect.y + 1, 3f, rowRect.height - 2);
            Color stripeColor = new Color(0.40f, 0.40f, 0.40f);
            if (enabled) stripeColor = dimmed ? new Color(0.45f, 0.55f, 0.45f) : new Color(0.35f, 0.78f, 0.45f);
            EditorGUI.DrawRect(stripeRect, stripeColor);

            // Ordinal badge — small numbered chip on the left.
            var ordRect = new Rect(rowRect.x + 8f, rowRect.y, 18f, rowRect.height);
            var ordStyle = new GUIStyle(EditorStyles.miniBoldLabel)
            {
                alignment = TextAnchor.MiddleLeft,
                normal = { textColor = enabled ? new Color(0.85f, 0.85f, 0.85f) : new Color(0.55f, 0.55f, 0.55f) },
            };
            GUI.Label(ordRect, ordinal.ToString(), ordStyle);

            // Status icon (right side) — outcome of the most recent run.
            const float iconW = 18f;
            var status = ordinal >= 0 && ordinal < stageOutcome.Length
                ? stageOutcome[ordinal] : StageStatus.Idle;
            string icon = null;
            Color iconColor = default;
            switch (status)
            {
                case StageStatus.Running:
                    icon = "…"; iconColor = new Color(0.45f, 0.75f, 1f); break;
                case StageStatus.Success:
                    icon = "✓"; iconColor = new Color(0.45f, 0.90f, 0.55f); break;
                case StageStatus.Failed:
                    icon = "✗"; iconColor = new Color(0.95f, 0.45f, 0.45f); break;
                case StageStatus.Skipped:
                    icon = "⏭"; iconColor = new Color(0.65f, 0.65f, 0.65f); break;
            }
            if (icon != null)
            {
                var iconRect = new Rect(rowRect.xMax - iconW - 4f, rowRect.y, iconW, rowRect.height);
                var iconStyle = new GUIStyle(EditorStyles.miniBoldLabel)
                {
                    alignment = TextAnchor.MiddleCenter,
                    normal = { textColor = iconColor },
                };
                GUI.Label(iconRect, icon, iconStyle);
            }

            // Toggle + bold label.
            float toggleRightInset = (icon != null ? iconW + 8f : 4f);
            var toggleRect = new Rect(rowRect.x + 26f, rowRect.y,
                                      rowRect.width - 30f - toggleRightInset, rowRect.height);
            var oldColor = GUI.contentColor;
            if (dimmed) GUI.contentColor = new Color(1f, 1f, 1f, 0.6f);
            enabled = EditorGUI.ToggleLeft(toggleRect, new GUIContent(title, tooltip), enabled, EditorStyles.boldLabel);
            GUI.contentColor = oldColor;

            // Nested per-stage settings.
            if (hasSettings && enabled && drawSettings != null)
            {
                EditorGUI.indentLevel++;
                drawSettings();
                EditorGUI.indentLevel--;
                EditorGUILayout.Space(2);
            }
        }

        // ──────────────── Repack ────────────────
        //
        // Standalone Repack tab — surfaces every xatlas setting for the user
        // who wants to drive Repack on its own (e.g. iterating on resolution
        // / brute force / oversample without running Analyze + Weld + Transfer).
        // Settings are grouped into four collapsible sections so the panel
        // is navigable instead of one 25-row flat list:
        //   • Resolution      — atlas size, padding, density target
        //   • Pack Quality    — packer choice, rotation, oversample, max chart
        //   • Density         — per-shell normalisation, ARAP, coverage, clamp
        //   • Compression     — bilinear safety, block alignment
        //   • Advanced (debug)— manual texels-per-UV-unit, post-pack correction
        //                       (gated by Project Settings ▸ Mesh Lab ▸ Show
        //                       Debug UI — these are tuning knobs for the
        //                       package author, not production users).

        bool foldRepackResolution = true;
        bool foldRepackQuality    = true;
        bool foldRepackDensity    = true;
        bool foldRepackCompression;
        bool foldRepackAdvanced;

        void DrawRepack()
        {
            H("xatlas Repack");
            if (!HasModel) { Warn("Select a LODGroup or a mesh first."); return; }

            // ── Resolution & padding ───────────────────────────────────
            foldRepackResolution = EditorGUILayout.Foldout(foldRepackResolution, "Resolution", true);
            if (foldRepackResolution)
            {
                EditorGUI.indentLevel++;
                DrawRepackResolutionControls();
                EditorGUI.indentLevel--;
            }

            // ── Pack quality ───────────────────────────────────────────
            EditorGUILayout.Space(2);
            foldRepackQuality = EditorGUILayout.Foldout(foldRepackQuality, "Pack Quality", true);
            if (foldRepackQuality)
            {
                EditorGUI.indentLevel++;
                DrawRepackQualityControls();
                EditorGUI.indentLevel--;
            }

            // ── Density ────────────────────────────────────────────────
            EditorGUILayout.Space(2);
            foldRepackDensity = EditorGUILayout.Foldout(foldRepackDensity, "Density", true);
            if (foldRepackDensity)
            {
                EditorGUI.indentLevel++;
                DrawRepackDensityControls();
                EditorGUI.indentLevel--;
            }

            // ── Compression ────────────────────────────────────────────
            EditorGUILayout.Space(2);
            foldRepackCompression = EditorGUILayout.Foldout(foldRepackCompression, "Compression", true);
            if (foldRepackCompression)
            {
                EditorGUI.indentLevel++;
                DrawRepackCompressionControls();
                EditorGUI.indentLevel--;
            }

            // ── Advanced (debug only) ──────────────────────────────────
            if (DebugUi.Enabled)
            {
                EditorGUILayout.Space(2);
                foldRepackAdvanced = EditorGUILayout.Foldout(foldRepackAdvanced, "Advanced (debug)", true);
                if (foldRepackAdvanced)
                {
                    EditorGUI.indentLevel++;
                    DrawRepackAdvancedControls();
                    EditorGUI.indentLevel--;
                }
            }

            // ── Action ─────────────────────────────────────────────────
            EditorGUILayout.Space(6);
            ctx.RepackPerMesh = UiFields.Check(AtlasPerMeshLabel, AtlasPerMeshTooltip, ctx.RepackPerMesh);
            using (new EditorGUI.DisabledScope(_pipelineInFlight))
            {
                // Copies of one FBX mesh are packed once, as in Run Repack only and the full pipeline.
                ColorBtn(new Color(.3f,.8f,.4f), "Repack All", 26, () => FireAndForget(ExecRepackOnlyAsync, "Repack All"));
            }
            if (!HasForwardSourceAtlas()) return;
            if (!WithoutLodGroup)
            {
                EditorGUILayout.HelpBox("Repack done. Preview UV1, then Transfer.", MessageType.Info);
                return;
            }
            UiStatus.Line(UiState.Ok, "Repack done. Preview UV1, then Apply UV2",
                "Without a LODGroup there is nothing to transfer: the repacked UV2 is the result.");
            if (CanApplyUv2(ctx.HasRepack, ctx.HasTransfer)) DrawApplyUv2Actions();
        }

        void DrawRepackResolutionControls()
        {
            // Friendly Popup instead of EnumPopup so "AutoFromTexelDensity"
            // doesn't show up as a run-on label. Order matches the enum.
            int modeIdx = ctx.RepackResolutionMode == ResolutionMode.AutoFromTexelDensity ? 1 : 0;
            int newModeIdx = EditorGUILayout.Popup(
                new GUIContent("Mode",
                    "Manual: pick atlas resolution (power of two), tool shows effective density.\n"
                    + "Auto from texel density: pick target texels/m, tool sizes atlas from total 3D area "
                    + "rounded up to next power of two, clamped to [64, 4096]."),
                modeIdx,
                new[] { "Manual", "Auto from texel density" });
            ctx.RepackResolutionMode = newModeIdx == 1
                ? ResolutionMode.AutoFromTexelDensity
                : ResolutionMode.Manual;

            double total3DArea = GetSourceAreaPreview();

            if (ctx.RepackResolutionMode == ResolutionMode.Manual)
            {
                ctx.AtlasResolution = EditorGUILayout.IntField(
                    new GUIContent("Resolution (px)",
                        "Atlas resolution in pixels. Power-of-two values recommended (64..4096)."),
                    ctx.AtlasResolution);
                int resForDisplay = Mathf.Max(1, ctx.AtlasResolution);
                double effDensity = total3DArea > 0.0
                    ? resForDisplay / System.Math.Sqrt(total3DArea / Mathf.Max(0.0001f, ctx.TargetUvCoverage))
                    : 0.0;
                EditorGUILayout.LabelField(" ",
                    $"area {total3DArea:F2} m² · effective ≈ {effDensity:F1} tex/m",
                    EditorStyles.miniLabel);
            }
            else
            {
                ctx.LightmapDensity = EditorGUILayout.Slider(
                    new GUIContent("Texels per meter",
                        "Target density. Atlas size = ceil_pow2(sqrt(area × density² / coverage)); when the charts "
                        + "and the shell padding overflow it, Repack packs them at this density instead and takes the "
                        + "power of two their atlas needs. Typical: 5–20 for props, 1–5 for large environment pieces."),
                    ctx.LightmapDensity, 0.5f, 100f);
                uint autoRes = MeshAreaHelper.ComputeAutoResolution(
                    total3DArea, ctx.LightmapDensity, ctx.TargetUvCoverage);
                EditorGUILayout.LabelField(" ",
                    $"area {total3DArea:F2} m² · at least {autoRes} px",
                    EditorStyles.miniLabel);
            }

            ctx.ShellPaddingPx = EditorGUILayout.IntSlider(
                new GUIContent("Shell Padding (px)",
                    "Inter-shell padding in atlas pixels. Prevents bleed between neighbours."),
                ctx.ShellPaddingPx, 0, 16);
            ctx.BorderPaddingPx = EditorGUILayout.IntSlider(
                new GUIContent("Border Padding (px)",
                    "Atlas-edge padding in pixels."),
                ctx.BorderPaddingPx, 0, 16);
        }

        void DrawRepackQualityControls()
        {
            bool bruteForceAvailable = IsBruteForcePackAvailable(ctx.InternalOversample);
            using (new EditorGUI.DisabledScope(!bruteForceAvailable))
            {
                ctx.XatlasBruteForce = EditorGUILayout.ToggleLeft(
                    new GUIContent("Brute force pack",
                        "Run xatlas's exhaustive packer (slower, tighter atlas). Only active when "
                        + "Internal pack oversample is 1×; 2×+ forces the heuristic packer."),
                    ctx.XatlasBruteForce);
            }
            if (!bruteForceAvailable)
                EditorGUILayout.LabelField(" ", "Heuristic packer forced by oversample > 1", EditorStyles.miniLabel);

            ctx.XatlasRotateCharts = EditorGUILayout.ToggleLeft(
                new GUIContent("Rotate charts",
                    "xatlas may rotate charts to fit better (recommended)."),
                ctx.XatlasRotateCharts);
            using (new EditorGUI.DisabledScope(!ctx.XatlasRotateCharts))
            {
                EditorGUI.indentLevel++;
                ctx.XatlasRotateChartsToAxis = EditorGUILayout.ToggleLeft(
                    new GUIContent("Align charts to axis",
                        "Rotate each chart toward its compact bounding-box axes before packing. "
                        + "With this off, Rotate charts still permits quarter-turn placement."),
                    ctx.XatlasRotateChartsToAxis);
                EditorGUI.indentLevel--;
            }

            int[] osValues = { 1, 2, 4, 8, 16 };
            string[] osLabels = { "1× (off)", "2×", "4×", "8×", "16×" };
            int currentOs = Mathf.Max(1, ctx.InternalOversample);
            int osIdx = 0;
            for (int i = 0; i < osValues.Length; i++)
                if (osValues[i] == currentOs) { osIdx = i; break; }
            int newOsIdx = EditorGUILayout.Popup(
                new GUIContent("Internal oversample",
                    "Internal atlas = user resolution × this factor. Mitigates xatlas's per-chart "
                    + "ceil(extents) stretch that breaks uniform density for sub-pixel shells. "
                    + "The pack budget may reduce this factor while retaining the requested resolution. "
                    + "4× cuts density spread from ~14× down to ~2×. 2×+ forces heuristic packer."),
                osIdx, osLabels);
            ctx.InternalOversample = osValues[Mathf.Clamp(newOsIdx, 0, osValues.Length - 1)];

            ctx.XatlasMaxChartSize = EditorGUILayout.IntField(
                new GUIContent("Max chart size (px)",
                    "Hard cap on individual chart dimension. 0 = unbounded — one huge chart could "
                    + "force atlas growth past requested resolution. Cap to atlas resolution or smaller."),
                ctx.XatlasMaxChartSize);
            if (ctx.XatlasMaxChartSize < 0) ctx.XatlasMaxChartSize = 0;
        }

        void DrawJunctionCutOption()
        {
            ctx.CutNarrowUvJunctions = EditorGUILayout.ToggleLeft(
                new GUIContent("Cut narrow UV junctions (experimental)",
                    "Separate U/T/F/E/H/O/X/C branches and frame corners along paths of existing mesh edges before Repack or Reverse UV preparation. Requires a compactness improvement. With mirrored halves unfolded or cut pieces sewn, the cuts are made in the joined islands. Source UV0 and geometry are preserved."),
                ctx.CutNarrowUvJunctions);
            ctx.UnfoldMirroredUvShells = EditorGUILayout.ToggleLeft(
                new GUIContent("Unfold mirrored halves (experimental)",
                    "Two shells mirrored in UV0 that meet along an edge of the model in one plane (a table top mirrored down its middle) are packed as one island: one half is turned over across the shared edge and laid against the other, so the lightmap has no seam and no padding there. The mesh's vertices on the mirror line stay as they are unless they are the same on both sides. A shell folded over itself (both halves on the vertices of the mirror line) is unfolded the same way, with or without Symmetry Split. Nothing is joined where the unfolded half would overlap. Source UV0 is preserved."),
                ctx.UnfoldMirroredUvShells);
            ctx.SewCutUvShells = EditorGUILayout.ToggleLeft(
                new GUIContent("Sew pieces cut for the atlas (experimental)",
                    "A flat surface cut into pieces so each fits the texture atlas (no tiling) is packed as one island: pieces that share an edge of the model in one plane but lie elsewhere in UV0 are laid side by side, so the lightmap has no seam at the cuts. A piece at another UV0 density is made larger or smaller to its neighbour's, up to twice; nothing is joined where it would overlap. Source UV0 and the mesh's vertices are preserved."),
                ctx.SewCutUvShells);
        }

        void DrawRepackDensityControls()
        {
            DrawJunctionCutOption();
            ctx.CorrectSourceTextureAspect = EditorGUILayout.ToggleLeft(
                new GUIContent("Correct source texture proportions",
                    "Use source texture width/height and material tiling before packing UV2 into a square lightmap. Source UV0 is preserved."),
                ctx.CorrectSourceTextureAspect);
            ctx.NormalizeTexelDensity = EditorGUILayout.ToggleLeft(
                new GUIContent("Normalize texel density",
                    "Per-shell UV0 rescale so UV-area is proportional to 3D surface area. "
                    + "Produces uniform texels-per-world-unit in the baked lightmap."),
                ctx.NormalizeTexelDensity);
            using (new EditorGUI.DisabledScope(!ctx.NormalizeTexelDensity))
            {
                EditorGUI.indentLevel++;
                ctx.ReparameterizeStretchedShells = EditorGUILayout.ToggleLeft(
                    new GUIContent("Auto-fix stretched shells (ARAP)",
                        "Test ARAP when mean Sander L² exceeds the threshold or local triangle anisotropy exceeds 1.25. "
                        + "Keep candidates only when they improve quality without adding collapsed faces or overlaps."),
                    ctx.ReparameterizeStretchedShells);
                using (new EditorGUI.DisabledScope(!ctx.ReparameterizeStretchedShells))
                {
                    EditorGUI.indentLevel++;
                    ctx.StretchThreshold = EditorGUILayout.Slider(
                        new GUIContent("L² stretch threshold",
                            "1.0 = isometric, 1.5 = typical unwrap (default), 2.0 = noticeable, 3.0+ = severe."),
                        ctx.StretchThreshold, 1.0f, 3.0f);
                    ctx.ArapIterations = EditorGUILayout.IntSlider(
                        new GUIContent("ARAP iterations",
                            "Local-global iteration count. 50 default; 100–200 for highly twisted strips."),
                        ctx.ArapIterations, 10, 200);
                    EditorGUI.indentLevel--;
                }
                ctx.TargetUvCoverage = EditorGUILayout.Slider(
                    new GUIContent("UV coverage budget",
                        "Fraction of [0,1]² normalized UVs sum to. Lower → safer fit, smaller charts; "
                        + "higher → tighter pack but risk of overflow + downscale."),
                    ctx.TargetUvCoverage, 0.3f, 0.95f);
                EditorGUI.indentLevel--;
            }
        }

        void DrawRepackCompressionControls()
        {
            ctx.XatlasBilinear = EditorGUILayout.ToggleLeft(
                new GUIContent("Bilinear-safe padding",
                    "Pad each chart by 1 extra texel so bilinear sampling doesn't leak neighbours. "
                    + "Default ON for lightmap use."),
                ctx.XatlasBilinear);
            ctx.XatlasBlockAlign = EditorGUILayout.ToggleLeft(
                new GUIContent("Block-align (BC/DXT)",
                    "Snap chart placement to 4×4 texel blocks. Required for BC1/DXT compressed "
                    + "lightmaps to avoid color bleed across block boundaries. Costs ~3-8% packing."),
                ctx.XatlasBlockAlign);
            using (new EditorGUI.DisabledScope(!ctx.XatlasBlockAlign))
            {
                int[] blockSizes = { 4, 5, 6, 8, 10, 12 };
                string[] blockLabels = { "4×4 (BC/ETC/DXT)", "5×5 (ASTC)", "6×6 (ASTC)", "8×8 (ASTC)", "10×10 (ASTC)", "12×12 (ASTC)" };
                int currentIdx = System.Array.IndexOf(blockSizes, ctx.XatlasBlockSize);
                if (currentIdx < 0) currentIdx = 0;
                EditorGUI.indentLevel++;
                int newIdx = EditorGUILayout.Popup(
                    new GUIContent("Block size",
                        "Compression block size. 4×4 covers BC1/BC3/BC5/BC7/ETC2/DXT*."),
                    currentIdx, blockLabels);
                ctx.XatlasBlockSize = blockSizes[newIdx];
                EditorGUI.indentLevel--;
            }
        }

        void DrawRepackAdvancedControls()
        {
            ctx.PostPackDensityCorrection = EditorGUILayout.ToggleLeft(
                new GUIContent("Post-pack density correction (experimental)",
                    "After pack, shrink over-dense shells toward the median around each packed chart's UV2 centroid. "
                    + "Each chart stays inside its packed bounds. Shrink-only; leaves gaps."),
                ctx.PostPackDensityCorrection);
            ctx.XatlasTexelsPerUnit = EditorGUILayout.FloatField(
                new GUIContent("Texels per UV unit (manual)",
                    "Override xatlas's auto-derived texel density. 0 = auto-derive from atlas resolution. "
                    + "Manual value pins a fixed texels-per-UV-unit for cross-lightmap density parity."),
                ctx.XatlasTexelsPerUnit);
            if (ctx.XatlasTexelsPerUnit < 0f) ctx.XatlasTexelsPerUnit = 0f;
            // SymSplit thresholds shared with Setup tab — duplicated here for
            // convenience when iterating on Repack only.
            SymmetrySplitMode = (SymmetrySplitShells.ThresholdMode)EditorGUILayout.EnumPopup(
                new GUIContent("SymSplit thresholds",
                    "Shared with Setup tab. Strategy for picking the SymSplit separation threshold."),
                SymmetrySplitMode);
            SymmetrySplitShells.CurrentThresholdMode = SymmetrySplitMode;
        }

        // ──────────────── Transfer ────────────────

        void DrawTransfer()
        {
            H("UV Transfer (Source → Targets)");
            if (WithoutLodGroup)
            {
                UiStatus.Line(UiState.Skipped, "No LODGroup: nothing to transfer",
                    "The new UV2 is built by Run Full Pipeline in Setup or by Repack, and applied from there or here.");
                if (CanApplyUv2(ctx.HasRepack, ctx.HasTransfer)) DrawApplyUv2Actions();
                return;
            }
            if (ctx.LodGroup == null) { Warn("Set LODGroup first."); return; }
            if (!HasTransferSource()) { Warn("Run Repack on the selected forward source LOD first, or give it a UV2 of its own."); return; }

            // Per-LOD summary card. ✓ when every included entry in the LOD
            // has a transferredMesh, dimmed dot otherwise. Header carries
            // mesh count and aggregate vertex coverage so the user sees the
            // shape of the result without expanding each row.
            for (int li = 0; li < ctx.LodCount; li++)
            {
                if (li == ctx.SourceLodIndex) continue;
                var ee = ctx.ForLod(li);
                if (ee.Count == 0) continue;
                DrawTransferLodCard(li, ee);
            }

            EditorGUILayout.Space(6);
            using (new EditorGUI.DisabledScope(_pipelineInFlight))
            {
                ColorBtn(new Color(.3f,.6f,1f), "Transfer All Targets", 26,
                    () => FireAndForget(ExecTransferAllAsync, "Transfer All Targets"));
            }

            if (ctx.HasTransfer) DrawTransferQualityReport();
            if (CanApplyUv2(ctx.HasRepack, ctx.HasTransfer)) DrawApplyUv2Actions();
        }

        void DrawTransferLodCard(int li, List<MeshEntry> ee)
        {
            bool allDone = ee.All(e => e.transferredMesh != null);
            bool noneDone = ee.All(e => e.transferredMesh == null);

            var totals = GetTransferTotals(ee);
            float coverage = totals.vertices > 0 ? totals.transferred * 100f / totals.vertices : 0f;
            string headerIcon = "◐";
            if (allDone) headerIcon = "✓";
            else if (noneDone) headerIcon = "•";
            string plural = ee.Count == 1 ? "" : "es";
            string summary = $"   LOD{li}  ·  {ee.Count} mesh{plural}";
            if (totals.vertices > 0) summary += $"  ·  {coverage:F0}% verts";

            // Status colour on the icon glyph; the foldout label itself
            // stays the default colour so it remains readable.
            var oldContent = GUI.contentColor;
            GUI.contentColor = new Color(0.95f, 0.78f, 0.35f);
            if (allDone) GUI.contentColor = new Color(0.45f, 0.90f, 0.55f);
            else if (noneDone) GUI.contentColor = new Color(0.65f, 0.65f, 0.65f);
            if (!transferLodFoldouts.ContainsKey(li)) transferLodFoldouts[li] = false;
            transferLodFoldouts[li] = EditorGUILayout.Foldout(transferLodFoldouts[li], headerIcon + summary, true);
            GUI.contentColor = oldContent;
            if (!transferLodFoldouts[li]) return;

            EditorGUI.indentLevel++;
            foreach (var e in ee)
            {
                DrawTransferMeshRow(e, oldContent);
            }
            EditorGUI.indentLevel--;
        }

        static void DrawTransferMeshRow(MeshEntry e, Color oldContent)
        {
            string extra = "";
            if (e.shellTransferResult != null)
            {
                var r = e.shellTransferResult;
                float p = r.verticesTotal > 0 ? r.verticesTransferred * 100f / r.verticesTotal : 0f;
                extra = $"  ·  {r.shellsMatched} sh  ·  {p:F0}%";
            }
            string rowIcon = e.transferredMesh != null ? "✓" : "•";
            GUI.contentColor = e.transferredMesh != null
                ? new Color(0.45f, 0.90f, 0.55f)
                : new Color(0.65f, 0.65f, 0.65f);
            EditorGUILayout.LabelField(rowIcon + "  " + e.renderer.name + extra, EditorStyles.miniLabel);
            GUI.contentColor = oldContent;
        }

        void DrawTransferQualityReport()
        {
            EditorGUILayout.Space(8);
            H("Quality Report");
            reportScroll = EditorGUILayout.BeginScrollView(reportScroll, GUILayout.MaxHeight(250));
            for (int li = 0; li < ctx.LodCount; li++)
            {
                if (li == ctx.SourceLodIndex) continue;
                var ee = ctx.ForLod(li);
                if (!ee.Any(e => e.shellTransferResult != null)) continue;
                if (!reportLodFoldouts.ContainsKey(li)) reportLodFoldouts[li] = false;
                reportLodFoldouts[li] = EditorGUILayout.Foldout(reportLodFoldouts[li], "LOD" + li, true);
                if (!reportLodFoldouts[li]) continue;
                foreach (var e in ee) DrawTransferQualityRow(e);
            }
            EditorGUILayout.EndScrollView();

            DrawValidationOverlay();
        }

        void DrawTransferQualityRow(MeshEntry e)
        {
            if (e.shellTransferResult != null)
            {
                var r = e.shellTransferResult;
                EditorGUILayout.LabelField("  " + e.renderer.name, EditorStyles.miniLabel);
                Bar("OK", r.verticesTransferred, r.verticesTotal, UvCanvasView.cAccept);
                Bar("Miss", r.verticesTotal - r.verticesTransferred, r.verticesTotal, UvCanvasView.cReject);
                var vr = e.validationReport;
                if (vr != null)
                {
                    Bar("Clean", vr.cleanCount + vr.invertedCount, vr.totalTriangles, UvCanvasView.cValClean);
                    if (vr.stretchedCount > 0) Bar("Str", vr.stretchedCount, vr.totalTriangles, UvCanvasView.cValStretch);
                    if (vr.zeroAreaCount > 0) Bar("0A", vr.zeroAreaCount, vr.totalTriangles, UvCanvasView.cValZero);
                    if (vr.oobCount > 0) Bar("OB", vr.oobCount, vr.totalTriangles, UvCanvasView.cValOOB);
                    if (vr.overlapShellPairs > 0) Bar("Ov", vr.overlapTriangleCount, vr.totalTriangles, UvCanvasView.cValOverlap);
                }
            }
            EditorGUILayout.Space(2);
        }

        void DrawValidationOverlay()
        {
            EditorGUILayout.Space(4);
            foldValidationOverlay = EditorGUILayout.Foldout(foldValidationOverlay, "Validation Overlay", true);
            if (foldValidationOverlay)
            {
                EditorGUI.indentLevel++;
                var mask = canvas != null ? canvas.ValidationFilterMask : TransferValidator.TriIssue.None;
                bool changed = false;
                changed |= ToggleIssueBit(ref mask, TransferValidator.TriIssue.Inverted,    "Inverted");
                changed |= ToggleIssueBit(ref mask, TransferValidator.TriIssue.Stretched,   "Stretched");
                changed |= ToggleIssueBit(ref mask, TransferValidator.TriIssue.ZeroArea,    "ZeroArea");
                changed |= ToggleIssueBit(ref mask, TransferValidator.TriIssue.OutOfBounds, "OutOfBounds");
                changed |= ToggleIssueBit(ref mask, TransferValidator.TriIssue.Overlap,     "Overlap");
                changed |= ToggleIssueBit(ref mask, TransferValidator.TriIssue.TexelDensity,"TexelDensity");
                if (changed && canvas != null)
                {
                    canvas.ValidationFilterMask = mask;
                    RequestRepaint?.Invoke();
                }
                EditorGUILayout.LabelField(
                    mask == TransferValidator.TriIssue.None ? "(all triangles drawn)" : $"mask: {mask}",
                    EditorStyles.miniLabel);
                EditorGUI.indentLevel--;
            }
        }

        // Drawn through the shared layer (Editor/Ui): it ends the pipeline both with a LODGroup and
        // without one. The source LOD can be applied right after Repack, with no LOD to transfer to.
        void DrawApplyUv2Actions()
        {
            UiSection.Gap();
            UiSection.Draw("Apply UV2", () =>
            {
                if (UiActions.Button("Apply UV2 to FBX",
                        "Write the new UV2 into the model: stored for its import (the sidecar when sidecars are on) and the FBX reimported. " +
                        "Runs on the main thread: the reimport cannot be split.", UiRole.Apply, PipelineBusy))
                    ApplyUv2ToFbx();
                EditorGUILayout.Space(UiTheme.RowGap);
                if (UiActions.Button("Reset UV2 (Delete Sidecar)",
                        "Delete the model's sidecar, keeping collision placement, and reimport: the FBX's own UV2 comes back.", UiRole.Danger, PipelineBusy))
                    ResetUv2FromFbx();
                EditorGUILayout.Space(UiTheme.RowGap);
                if (UiActions.Button("Reset Pipeline State",
                        "Delete every sidecar of the model and reimport, after a confirmation.", UiRole.Danger, PipelineBusy))
                    ResetPipelineState();
            });
        }

        static (int vertices, int transferred, int rejected, int overlaps) GetTransferTotals(IEnumerable<MeshEntry> entries)
        {
            int vertices = 0, transferred = 0, rejected = 0, overlaps = 0;
            foreach (var entry in entries)
            {
                var result = entry.shellTransferResult;
                if (result == null) continue;
                vertices += result.verticesTotal;
                transferred += result.verticesTransferred;
                // A shell collapsed to a point reads one texel, as unlit as a rejected one.
                rejected += result.shellsRejected + result.shellsCollapsedToPoint;
                overlaps += result.shellsOverlapFixed;
            }
            return (vertices, transferred, rejected, overlaps);
        }

        // ════════════════════════════════════════════════════════════
        //  Execution Methods
        // ════════════════════════════════════════════════════════════

        void ExecAnalyzeUv0()
        {
            if (!HasModel) return;
            PrepareTransferInputs();
            uv0Reports.Clear();
            foreach (var e in ctx.MeshEntries)
            {
                if (!e.include || e.originalMesh == null) continue;
                EnsureTransferWorkingMesh(e);
                var report = Uv0Analyzer.Analyze(e.originalMesh);
                uv0Reports[e.originalMesh.GetInstanceID()] = report;
            }
            uv0Analyzed = true;
            RequestRepaint?.Invoke();
        }

        /// <summary>meshopt cache/overdraw triangle ordering with original
        /// vertex identity and every vertex channel preserved. Position/UV0
        /// equality alone cannot establish chart connectivity at point contacts.
        /// The semantic UV-aware seam weld is <see cref="ExecWeldUv0"/>.
        /// </summary>
        void ExecMeshOptimize()
        {
            if (!HasModel) return;
            using var previewChange = PreservePreviewDuringMeshChange();
            PrepareTransferInputs();
            foreach (var e in ctx.MeshEntries)
            {
                if (!e.include || e.originalMesh == null) continue;
                if (e.originalMesh == e.Baseline)
                {
                    e.originalMesh = MeshAccess.ReadableCopy(e.Baseline);
                    e.originalMesh.name = e.fbxMesh.name + "_wc";
                }
                var optResult = MeshOptimizer.OptimizeUvTriangleOrder(e.originalMesh);
                if (optResult.ok)
                {
                    UvtLog.Info($"[MeshOpt] '{e.originalMesh.name}' LOD{e.lodIndex}: "
                        + $"triangle order optimized ({optResult.originalVertexCount} verts, UV seams preserved)");
                }
                else UvtLog.Warn($"[MeshOpt] '{e.originalMesh.name}': {optResult.error}");
            }
            ctx.ClearAllCaches();
            RequestRepaint?.Invoke();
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
        void ExecWeldUv0(bool runMeshoptFirst = true)
        {
            if (!HasModel) return;
            ClearReverseSummary();
            using var previewChange = PreservePreviewDuringMeshChange();
            PrepareTransferInputs();

            if (runMeshoptFirst)
                ExecMeshOptimize();

            // UV-aware edge weld for all meshes.
            foreach (var e in ctx.MeshEntries)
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
                if (e.originalMesh == e.Baseline)
                {
                    e.originalMesh = MeshAccess.ReadableCopy(e.Baseline);
                    e.originalMesh.name = e.fbxMesh.name + "_wc";
                }
                var welded = Uv0Analyzer.UvEdgeWeld(e.originalMesh);
                if (welded != null && welded != e.originalMesh)
                {
                    DestroyWorkingMesh(ref e.originalMesh);
                    e.originalMesh = welded;
                    e.wasEdgeWelded = true;
                    UvtLog.Info($"[EdgeWeld] '{e.originalMesh.name}' LOD{e.lodIndex}: edge welded");
                }
            }

            uv0Welded = true;
            ctx.ClearAllCaches();
            RequestRepaint?.Invoke();
        }

        void ExecSymmetrySplit(bool includeTargets, float separationThreshold = 0.10f)
        {
            ClearReverseSummary();
            if (!HasModel) return;
            using var previewChange = PreservePreviewDuringMeshChange();
            PrepareTransferInputs();
            SymmetrySplitShells.CurrentThresholdMode = SymmetrySplitMode;
            lastSymmetrySplitLods.Clear();

            // Phase 1: Split source LOD and capture parameters for coordinated LOD splitting
            var splitParamsByGroup = new Dictionary<string, List<SymmetrySplitShells.SplitParams>>();

            foreach (var e in ctx.MeshEntries)
            {
                if (!e.include || e.lodIndex != ctx.SourceLodIndex) continue;
                SplitSourceSymmetry(e, separationThreshold, splitParamsByGroup);
            }
            if (includeTargets)
                foreach (var e in ctx.MeshEntries)
                {
                    if (!e.include || e.lodIndex == ctx.SourceLodIndex) continue;
                    SplitTargetSymmetry(e, separationThreshold, splitParamsByGroup);
                }

            ctx.ClearAllCaches();
            RequestRepaint?.Invoke();
        }

        void SplitSourceSymmetry(MeshEntry e, float separationThreshold,
            Dictionary<string, List<SymmetrySplitShells.SplitParams>> splitParamsByGroup)
        {
            EnsureTransferWorkingMesh(e);
            var uv0 = e.originalMesh.uv;
            if (uv0 == null || uv0.Length == 0) return;
            var shells = UvShellExtractor.Extract(uv0, e.originalMesh.triangles);
            int split = SymmetrySplitShells.Split(e.originalMesh, shells, out var splitParams, separationThreshold);
            if (split > 0)
            {
                e.wasSymmetrySplit = true;
                lastSymmetrySplitLods.Add(e.lodIndex);
                UvtLog.Info($"[SymSplit] '{e.originalMesh.name}' LOD{e.lodIndex}: {split} shells split");
                // Store params keyed by mesh group for target LOD propagation
                string key = e.meshGroupKey ?? e.renderer.name;
                splitParamsByGroup[key] = splitParams;
            }
        }

        static void EnsureTransferWorkingMesh(MeshEntry entry)
        {
            if (entry.originalMesh != entry.Baseline) return;
            entry.originalMesh = MeshAccess.ReadableCopy(entry.Baseline);
            entry.originalMesh.name = entry.fbxMesh.name + "_wc";
        }

        void SplitTargetSymmetry(MeshEntry e, float separationThreshold,
            Dictionary<string, List<SymmetrySplitShells.SplitParams>> splitParamsByGroup)
        {
            EnsureTransferWorkingMesh(e);
            var uv0 = e.originalMesh.uv;
            if (uv0 == null || uv0.Length == 0) return;
            var shells = UvShellExtractor.Extract(uv0, e.originalMesh.triangles);

            // Try coordinated split with source LOD parameters
            string key = e.meshGroupKey ?? e.renderer.name;
            int split = 0;
            if (splitParamsByGroup.TryGetValue(key, out var prescribed) && prescribed.Count > 0)
            {
                split = SymmetrySplitShells.SplitWithParams(e.originalMesh, shells, prescribed);
                if (split > 0)
                    UvtLog.Info($"[SymSplit] '{e.originalMesh.name}' LOD{e.lodIndex}: {split} shells split (coordinated)");
            }
            // Fallback to independent detection if no prescribed params
            if (split == 0)
            {
                split = SymmetrySplitShells.Split(e.originalMesh, shells, separationThreshold);
                if (split > 0)
                    UvtLog.Info($"[SymSplit] '{e.originalMesh.name}' LOD{e.lodIndex}: {split} shells split (independent)");
            }
            if (split > 0) { e.wasSymmetrySplit = true; lastSymmetrySplitLods.Add(e.lodIndex); }
        }

        // Sync entry — used by sweep loops where each cell runs end-to-end
        // before the loop moves on. Editor blocks for the cell duration.
        void ExecFullPipeline(string runLabel) => ExecFullPipelineImpl(runLabel, useAsync: false).GetAwaiter().GetResult();

        // Async entry — button-click path; editor main thread stays responsive.
        Task ExecFullPipelineAsync() => ExecFullPipelineImpl("FullPipeline", useAsync: true);

        async Task ExecFullPipelineImpl(string runLabel, bool useAsync)
        {
            if (!HasModel) return;
            TakeModelChanges();
            if (!HasModel) return;
            using var previewChange = PreservePreviewDuringMeshChange();
            PrepareTransferInputs();
            var capture = TransferCaseCapture.Begin(ctx, this, runLabel);
            using var _bench = BenchmarkRecorder.NewRun(ctx, runLabel,
                splitTargetsInSymmetryStep, SymmetrySplitMode);
            BenchmarkRecorder.Current?.StageBegin("pipeline");
            bool completedSuccessfully = false;
            var start = reuseForwardRunForReverse ? TryCaptureForwardRunStart() : null;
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
                ctx.ClearAllCaches();
                RequestRepaint?.Invoke();
            }
            return true;
        }

        void RequirePreparedTransferInputs()
        {
            if (PrepareTransferInputs())
                throw new InvalidOperationException("UV inputs were reimported without mesh compression, optimization or importer welding. "
                    + "Previous working meshes and atlases were invalidated. Run Full Pipeline (or repeat Weld/Symmetry and Repack) before Transfer.");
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

                e.forwardUvReference=null;
                // Drop derived meshes produced by an earlier run.
                if (e.transferredMesh != null)
                {
                    UnityEngine.Object.DestroyImmediate(e.transferredMesh);
                    e.transferredMesh = null;
                }
                if (e.repackedMesh != null)
                {
                    UnityEngine.Object.DestroyImmediate(e.repackedMesh);
                    e.repackedMesh = null;
                }
                e.repackedAtlasWidth = 0;
                e.repackedAtlasHeight = 0;
                e.diagnosticPackedAtlasWidth = e.diagnosticPackedAtlasHeight = 0;
                e.transferState = null;
                e.shellTransferResult = null;
                e.validationReport = null;
                e.reverseTransferJson = null;

                // Rewind the working mesh to its baseline: the scene edit when there is
                // one, else the imported fbx asset. The stale working clone (weld /
                // sym-split product) is destroyed — it is ours, never the asset (owned by
                // the AssetDatabase) and never the scene edit (owned by Undo).
                if (e.Baseline != null)
                {
                    if (e.originalMesh != null && e.originalMesh != e.fbxMesh && e.originalMesh != e.sceneEditMesh)
                        UnityEngine.Object.DestroyImmediate(e.originalMesh);
                    e.originalMesh = e.Baseline;
                }

                e.wasWelded = false;
                e.wasEdgeWelded = false;
                e.wasSymmetrySplit = false;
            }

            ctx.ClearAllCaches();
            crossLodHints.Clear();
            ctx.HasRepack = false;
            ctx.HasTransfer = false;
            uv0Welded = false;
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
            var copies = MeshInstances.Copies(ctx.MeshEntries, ctx.SourceLodIndex);
            if (pipelineScope != null)
                copies = copies.Where(kv => InPipelineScope(kv.Key) && InPipelineScope(kv.Value)).ToDictionary(kv => kv.Key, kv => kv.Value);
            foreach (var group in copies.GroupBy(kv => kv.Value))
            {
                var copied = group.Key;
                UvtLog.Info($"[Pipeline] '{copied.fbxMesh.name}': {group.Count() + 1} renderers show one FBX mesh; it is processed once, " +
                    $"on '{(copied.renderer ? copied.renderer.name : copied.fbxMesh.name)}' (LOD{copied.lodIndex}), and the others take its result.");
            }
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
                var result = copied.repackedMesh ? copied.repackedMesh : copied.transferredMesh;
                if (!result) continue;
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

            // Reset per-stage outcome state — fresh run, fresh icons.
            for (int i = 0; i < stageOutcome.Length; i++) stageOutcome[i] = StageStatus.Idle;

            // Idempotency: rewind every working mesh to the pristine fbx asset
            // before stage 1. Without this each re-run welds/sym-splits on top
            // of the PREVIOUS run's already-mutated working mesh — meshopt
            // re-dedups, weld re-merges, and sym-split re-cuts an already-cut
            // shell, so identical settings produce a different (degrading)
            // result every time. Resetting here makes a full-pipeline run a
            // pure function of (fbxMesh, settings).
            ResetWorkingMeshesToFbx();
            ctx.DiagnosticCapture?.StageSafe(this, "imported");

            RunInitialPipelineStages();
            ctx.DiagnosticCapture?.StageSafe(this, "after-analyze-weld");

            // ── Auto-tune: try multiple SymSplit configs, pick best ──
            // Save working copies so we can restore between attempts.
            var savedMeshes = new Dictionary<MeshEntry, Mesh>();
            using (ForwardPerformance?.Accumulated(AutoTuneMeshCopiesTiming))
                foreach (var e in ctx.MeshEntries)
                    if (e.originalMesh != null && InPipelineScope(e))
                        savedMeshes[e] = UnityEngine.Object.Instantiate(e.originalMesh);

            float[] separationConfigs = { 0.10f, 0.05f, 0.20f };
            bool hasTransferTargets = HasIncludedTransferTargets(ctx.MeshEntries, ctx.SourceLodIndex);
            if (!hasTransferTargets)
                UvtLog.Warn("[Pipeline] No included target LOD meshes; running source repack only and skipping transfer/auto-tune.");

            using var best = new AutoTuneChoice();

            bool aborted = false;
            UvProgress.Begin("Auto-tune Pipeline", cancelable: true);
            try
            {
                aborted = await RunAutoTuneAttempts(separationConfigs, savedMeshes, best, hasTransferTargets, useAsync);
                if (best.Meshes.Count > 0 && !aborted)
                    using (ForwardPerformance?.Accumulated(AutoTuneMeshCopiesTiming)) RestoreAutoTuneChoice(best);
                ctx.DiagnosticCapture?.StageSafe(this, "selected-final");
            }
            finally
            {
                // Recorded before Cancel: ending the last open operation clears the request.
                fullPipelineCancelled = UvProgress.CancelRequested;
                if (fullPipelineCancelled) UvProgress.Cancel(); else UvProgress.End();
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

        void RunInitialPipelineStages()
        {
            // 1. Analyze (skipped via Setup stage toggle)
            if (stageRunAnalyzeUv0)
            {
                stageOutcome[1] = StageStatus.Running;
                try
                {
                    using (ForwardPerformance?.Measure("Forward analyze UV0")) ExecAnalyzeUv0();
                    stageOutcome[1] = StageStatus.Success;
                }
                catch { stageOutcome[1] = StageStatus.Failed; throw; }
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
                try
                {
                    using (ForwardPerformance?.Measure("Forward weld UV0")) ExecWeldUv0(runMeshoptFirst: stageWeldRunMeshopt);
                    stageOutcome[2] = StageStatus.Success;
                }
                catch { stageOutcome[2] = StageStatus.Failed; throw; }
            }
            else
            {
                stageOutcome[2] = StageStatus.Skipped;
                UvtLog.Info("[Pipeline] Weld UV0 stage SKIPPED by user toggle");
            }

        }

        void RunSymmetryStage(float sepThresh)
        {
            // 3. SymSplit (skipped via diagnostic toggle to isolate xatlas packing)
            if (!skipSymmetrySplitStep)
            {
                stageOutcome[3] = StageStatus.Running;
                try { ExecSymmetrySplit(splitTargetsInSymmetryStep, sepThresh); stageOutcome[3] = StageStatus.Success; }
                catch { stageOutcome[3] = StageStatus.Failed; throw; }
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
                    if (ctx.RepackPerMesh) await ExecRepackPerMeshImpl(src, useAsync);
                    else                   await ExecRepackImpl(src, useAsync);
                    stageOutcome[4] = src.Count > 0 && src.All(e => e.repackedMesh != null)
                        ? StageStatus.Success : StageStatus.Failed;
                }
                catch { stageOutcome[4] = StageStatus.Failed; throw; }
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
                    stageOutcome[5] = ctx.HasTransfer ? StageStatus.Success : StageStatus.Failed;
                }
                catch { stageOutcome[5] = StageStatus.Failed; throw; }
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

        void RestoreAutoTuneStartingMeshes(Dictionary<MeshEntry, Mesh> savedMeshes)
        {
            // Restore saved meshes
            foreach (var kv in savedMeshes)
            {
                ReleaseAttemptMeshes(kv.Key);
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
                kv.Key.repackedMesh = null;
                kv.Key.repackedAtlasWidth = 0;
                kv.Key.repackedAtlasHeight = 0;
                kv.Key.transferredMesh = null;
                kv.Key.shellTransferResult = null;
            }
            ctx.ClearAllCaches();
            crossLodHints.Clear();
            ctx.HasRepack = false;
            ctx.HasTransfer = false;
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
        string AutoTuneInputSignature()
        {
            try
            {
                using var hash = new TransferMeshSnapshot.ContentHash();
                foreach (var e in ctx.MeshEntries)
                {
                    if (!e.include) continue;
                    hash.Add(e.wasSymmetrySplit ? 1 : 0);
                    if (e.originalMesh != null && e.originalMesh.isReadable) hash.Add(e.originalMesh);
                    else hash.Add(-1);
                }
                return hash.Finish();
            }
            catch (Exception error)
            {
                UvtLog.Warn($"[Pipeline] Auto-tune input could not be fingerprinted; the attempt runs in full: {error.Message}");
                return null;
            }
        }

        async Task<bool> RunAutoTuneAttempts(float[] separationConfigs, Dictionary<MeshEntry, Mesh> savedMeshes,
            AutoTuneChoice best, bool hasTransferTargets, bool useAsync)
        {
            var attempts = new List<AutoTuneAttempt>(separationConfigs.Length);
            for (int ci = 0; ci < separationConfigs.Length; ci++)
            {
                float sepThresh = separationConfigs[ci];

                UvProgress.Report(
                    (float)ci / separationConfigs.Length,
                    $"Config {ci + 1}/{separationConfigs.Length} (separation={sepThresh:P0})");
                if (UvProgress.CancelRequested)
                {
                    UvtLog.Warn("[Pipeline] Auto-tune cancelled by user.");
                    return true;
                }

                if (ci > 0)
                {
                    UvtLog.Info($"[Pipeline] Auto-tune retry #{ci} (separation={sepThresh:P0})...");
                    using (ForwardPerformance?.Accumulated(AutoTuneMeshCopiesTiming)) RestoreAutoTuneStartingMeshes(savedMeshes);
                }

                using (ForwardPerformance?.Accumulated("Forward symmetry split")) RunSymmetryStage(sepThresh);
                ctx.DiagnosticCapture?.StageSafe(this, $"attempt-{ci}-symmetry-separation-{sepThresh:R}");
                string inputs = null;
                if (reuseIdenticalAutoTuneAttempts && hasTransferTargets && separationConfigs.Length > 1)
                    using (ForwardPerformance?.Accumulated("Forward auto-tune input signature")) inputs = AutoTuneInputSignature();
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
                    if (UvProgress.CancelRequested) return true;
                    continue;
                }
                using (ForwardPerformance?.Accumulated("Forward repack")) await RunRepackStage(useAsync);
                ctx.DiagnosticCapture?.StageSafe(this, $"attempt-{ci}-repack");
                if (UvProgress.CancelRequested) return true;
                if (stageOutcome[4] == StageStatus.Failed)
                {
                    RestoreAutoTuneStartingMeshes(savedMeshes);
                    stageOutcome[5] = StageStatus.Skipped;
                    UvtLog.Error("[Pipeline] Repack failed for one or more included source meshes; transfer and auto-tune stopped.");
                    return true;
                }
                using (ForwardPerformance?.Accumulated("Forward transfer")) await RunTransferStage(useAsync, hasTransferTargets);
                ctx.DiagnosticCapture?.StageSafe(this, $"attempt-{ci}-transfer");
                attempts.Add(new AutoTuneAttempt(inputs, ctx.HasRepack, ctx.HasTransfer, stageOutcome[4], stageOutcome[5]));

                if (!hasTransferTargets)
                    break;

                bool perfect;
                using (ForwardPerformance?.Accumulated("Forward auto-tune evaluation")) perfect = EvaluateAutoTuneChoice(best, ci, sepThresh);
                if (perfect) break;
            }
            return false;
        }

        bool EvaluateAutoTuneChoice(AutoTuneChoice best, int ci, float sepThresh)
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
                using (ForwardPerformance?.Accumulated(AutoTuneMeshCopiesTiming)) CaptureAutoTuneChoice(best);
            }


            if (!score.Perfect) return false;
            if (ci > 0) UvtLog.Info($"[Pipeline] Perfect result on config #{ci}, stopping.");
            return true;
        }

        void CaptureAutoTuneChoice(AutoTuneChoice best)
        {
            // Save best meshes
            best.Dispose();
            foreach (var e in ctx.MeshEntries)
            {
                if (!InPipelineScope(e)) continue;
                if (e.originalMesh != null)
                    best.Meshes[e] = UnityEngine.Object.Instantiate(e.originalMesh);
                if (e.repackedMesh != null)
                    best.Atlases[e] = (UnityEngine.Object.Instantiate(e.repackedMesh), e.repackedAtlasWidth, e.repackedAtlasHeight,
                        e.diagnosticPackedAtlasWidth, e.diagnosticPackedAtlasHeight);
                best.States[e] = (e.wasSymmetrySplit, e.validationReport, e.forwardUvReference);
                if (e.transferredMesh != null)
                    best.Transfers[e] = (UnityEngine.Object.Instantiate(e.transferredMesh),
                        e.shellTransferResult);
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
            using var previewChange = PreservePreviewDuringMeshChange();
            PrepareTransferInputs();
            using var _bench = BenchmarkRecorder.NewRun(ctx, "Repack",
                splitTargetsInSymmetryStep, SymmetrySplitMode);
            bool ownsSession = _bench is BenchmarkRecorder;
            bool ownsProgress = !UvProgress.IsActive;
            if (ownsProgress)
                UvProgress.Begin($"Repack ({entries.Count} mesh{(entries.Count == 1 ? "" : "es")})",
                                 cancelable: true);
            BenchmarkRecorder.Current?.StageBegin("repack");
            try { await ExecRepackCoreImpl(entries, useAsync); }
            finally
            {
                BenchmarkRecorder.Current?.StageEnd("repack");
                if (ownsSession && BenchmarkRecorder.Current != null)
                    foreach (var e in entries)
                        BenchmarkRecorder.Current.RecordMesh(e);
                if (ownsProgress) UvProgress.End();
            }
        }

        // Interactive work yields to the editor. Sweep/benchmark runs use an already
        // completed task so their synchronous host never waits on the editor context.
        static Task<RepackResult[]> RepackMeshes(Mesh[] meshes, RepackOptions options, bool useAsync)
        {
            if (useAsync) return XatlasRepack.RepackMultiAsync(meshes, options);
            return Task.FromResult(XatlasRepack.RepackMulti(meshes, options));
        }

        async Task ExecRepackCoreImpl(List<MeshEntry> entries, bool useAsync)
        {
            uint resolvedResolution = (uint)SanitizeAtlasResolution(ctx.AtlasResolution);
            double densityResolution = 0;
            if (ctx.RepackResolutionMode == ResolutionMode.AutoFromTexelDensity)
            {
                var areaMeshes = entries.Where(e => e.originalMesh != null)
                                        .Select(e => e.originalMesh).ToList();
                double area = CacheAreaPreview(
                    areaMeshes, MeshAreaHelper.ComputeTotal3DAreaMeters(areaMeshes));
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
                if (e.originalMesh == null) continue;
                var uv0 = e.originalMesh.uv;
                if (uv0 == null || uv0.Length == 0) { UvtLog.Warn("[Repack] " + e.renderer.name + ": no UV0"); continue; }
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
            opts.blockSize = ctx.XatlasBlockSize;
            opts.texelsPerUnit = ctx.XatlasTexelsPerUnit;
            opts.densityResolution = (float)densityResolution;

            var originalUv0 = new List<SourceTextureUvMetric.OriginalUv0>();
            // Per entry: the mesh a welded copy stands in for during the pack, and each of its vertices in that copy.
            var standsFor = new Mesh[meshCopies.Count];
            RepackResult[] results;
            try {
                try {
                    for (int i = 0; i < meshCopies.Count; ++i) {
                        var metric = SourceTextureUvMetric.Resolve(validEntries[i].renderer, validEntries[i].previewTexture, meshCopies[i]);
                        if (ctx.CorrectSourceTextureAspect && metric.conflictingAspects)
                            UvtLog.Warn(UvtLog.Category.Repack, $"[TextureAspect] '{meshCopies[i].name}': {metric.reason}");
                        // A collapsed UV0 shell that faces more than one way (the walls of a hole), and a
                        // collapsed strip extruded from a chart (a door frame's lip), are cut into pieces
                        // that each face one way before anything reads its charts.
                        var collapsed = UvCollapsedShellCuts.CopyForRepack(meshCopies[i]);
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
                            unfolded = UvMirrorUnfold.CopyForRepack(meshCopies[i], scale, joins, ctx.CutNarrowUvJunctions);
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
                            var cut = UvJunctionCuts.CopyForRepack(meshCopies[i], scale);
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
                    results = await RepackMeshes(meshCopies.ToArray(), opts, useAsync);
                    ThrowIfDropped(validEntries);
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
            try
            {
                for (int i = 0; i < validEntries.Count; i++)
                {
                    if (!results[i].ok)
                    {
                        // A cancel request is the user's choice, not a failure of the pack.
                        if (results[i].cancelled) UvtLog.Warn("[Repack] " + validEntries[i].renderer.name + ": cancelled");
                        else UvtLog.Error("[Repack] " + validEntries[i].renderer.name + ": " + results[i].error);
                        UnityEngine.Object.DestroyImmediate(meshCopies[i]);
                        handedOver = i + 1;
                        validEntries[i].repackedAtlasWidth = 0;
                        validEntries[i].repackedAtlasHeight = 0;
                        continue;
                    }
                    validEntries[i].repackedMesh = meshCopies[i];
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

            // HasRepack gates the Apply UV2 UI, so it must mean "a repacked mesh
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
            PrepareTransferInputs();
            var groups = new Dictionary<string, List<MeshEntry>>();
            foreach (var e in entries)
            {
                string key = e.meshGroupKey ?? e.renderer.name;
                if (!groups.ContainsKey(key)) groups[key] = new List<MeshEntry>();
                groups[key].Add(e);
            }
            foreach (var kv in groups)
            {
                // After Cancel no further mesh starts its repack, and none keeps an earlier run's.
                if (UvProgress.CancelRequested) { DropRepackResults(kv.Value); continue; }
                await ExecRepackImpl(kv.Value, useAsync);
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
        /// re-run leaves a stale repackedMesh that Apply UV2 would write to the FBX (and the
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
                e.transferState = null; e.shellTransferResult = null; e.validationReport = null;
            }
            e.repackedAtlasWidth = 0;
            e.repackedAtlasHeight = 0;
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
        bool HasTransferSource()
        {
            var sources=ctx.ForLod(ctx.SourceLodIndex);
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
            throw new InvalidOperationException($"{label}: its own UV2 lies outside [0,1] (U {min.x:F3}..{max.x:F3}, V {min.y:F3}..{max.y:F3}; "
                + $"{outside} vertices, up to {overshoot * atlasSide:F1} px at {atlasSide} px). Its LODs would be clamped flat against the atlas edge. "
                + "Turn Repack on to lay the lightmap out inside [0,1].");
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
            return (int)MeshAreaHelper.ComputeAutoResolution(MeshAreaHelper.ComputeTotal3DAreaMeters(meshes),
                ctx.LightmapDensity,ctx.TargetUvCoverage);
        }

        static void RequireForwardSourceAtlas(List<MeshEntry> sources)
        {
            if (sources.Any(e=>!e.repackedMesh && !string.IsNullOrEmpty(e.reverseTransferJson)))
                throw new InvalidOperationException("Reverse UV is a separate transfer mode. Repack the selected forward source LOD or run Full Pipeline before ordinary Transfer.");
        }

        async Task ExecTransferAllImpl(bool useAsync)
        {
            using var previewChange = PreservePreviewDuringMeshChange();
            RequirePreparedTransferInputs();
            RequireForwardSourceAtlas(ctx.ForLod(ctx.SourceLodIndex));
            PrepareOwnUv2Sources(ctx.ForLod(ctx.SourceLodIndex));
            var capture = TransferCaseCapture.Begin(ctx, this, "TransferAll");
            using var _bench = BenchmarkRecorder.NewRun(ctx, "TransferAll",
                splitTargetsInSymmetryStep, SymmetrySplitMode);
            bool ownsSession = _bench is BenchmarkRecorder;
            bool ownsProgress = !UvProgress.IsActive;
            int targetLodCount = 0;
            for (int li = 0; li < ctx.LodCount; li++)
                if (li != ctx.SourceLodIndex) targetLodCount++;
            if (ownsProgress)
                UvProgress.Begin($"UV2 Transfer ({targetLodCount} target LOD{(targetLodCount == 1 ? "" : "s")})",
                                 cancelable: true);
            BenchmarkRecorder.Current?.StageBegin("transfer");
            // Mirrors the completedSuccessfully guard in ExecFullPipelineImpl:
            // when the transfer loop is cancelled or aborts early, LODs we
            // didn't actually process keep their stale shellTransferResult /
            // validation data from a prior run. RecordMesh on those entries
            // would emit benchmark rows that misrepresent this run. Set the
            // flag only after the loop reaches its natural end.
            bool completedSuccessfully = false;
            try
            {
                if (!HasIncludedTransferTargets(ctx.MeshEntries, ctx.SourceLodIndex))
                {
                    ctx.HasTransfer = false;
                    UvtLog.Warn("[Transfer] No included target LOD meshes; transfer skipped.");
                    RequestRepaint?.Invoke();
                    return;
                }

                crossLodHints.Clear();
                foreach (var source in ctx.ForLod(ctx.SourceLodIndex).Where(e => e.repackedMesh == null && HasOwnUv2(e)))
                    UvtLog.Info($"[Transfer] '{source.originalMesh.name}' LOD{source.lodIndex} has no repacked atlas; Transfer reads its own UV2 "
                        + $"(texel tolerances at {SourceAtlasSide(source)} px)");
                await TransferTargetLods(useAsync, targetLodCount);
                ctx.HasTransfer = !UvProgress.CancelRequested;
                completedSuccessfully = !UvProgress.CancelRequested;
                RequestRepaint?.Invoke();
            }
            finally
            {
                capture?.Finish(completedSuccessfully);
                BenchmarkRecorder.Current?.StageEnd("transfer");
                if (completedSuccessfully && ownsSession) RecordIncludedTransferMeshes();
                if (ownsProgress)
                {
                    if (UvProgress.CancelRequested) UvProgress.Cancel();
                    else UvProgress.End();
                }
            }
        }

        async Task TransferTargetLods(bool useAsync, int targetLodCount)
        {
            int processed = 0;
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
            TransferMatchTrace trace,float boundaryToleranceTexels,Vector2[] atlasNeighbours)
        {
            if (useAsync)
                return GroupedShellTransfer.TransferAsyncWithDiagnostics(target, source, overlapHints, matchHints, atlasWidth, atlasHeight, trace,boundaryToleranceTexels,atlasNeighbours);
            return Task.FromResult(GroupedShellTransfer.TransferWithDiagnostics(target, source, overlapHints, matchHints, atlasWidth, atlasHeight, trace,boundaryToleranceTexels,atlasNeighbours));
        }

        async Task ExecTransferLodImpl(int tLod, bool useAsync)
        {
            using var previewChange = PreservePreviewDuringMeshChange();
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
                await TransferTargetMesh(tgt, sources, tLod, useAsync, atlasFaces, pendingTargets);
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

            MeshEntry srcEntry = SourceFor(tgt, sources, copySources);

            Mesh srcMesh = srcEntry.repackedMesh ?? srcEntry.originalMesh;
            Mesh tgtMesh = tgt.originalMesh;
            if (srcMesh == null || tgtMesh == null)
            {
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
            Vector2[] atlasNeighbours = neighbours?.SelectMany(f => f.corners).ToArray();
            GroupedShellTransfer.TransferResult tr;
            using (ForwardPerformance?.Accumulated("Forward shell transfer"))
                tr = await TransferMesh(tgtMesh, srcMesh,
                    hintState.overlapHints.Count > 0 ? hintState.overlapHints : null,
                    hintState.matchHints.Count > 0 ? hintState.matchHints : null,
                    atlasWidth, atlasHeight, useAsync, pair?.trace,TransferBoundaryToleranceTexels,
                    atlasNeighbours);
            if (tr.uv2 == null) {
                if (scoringAttempt) ++attemptScore.failedTargets;
                ctx.DiagnosticCapture?.AfterPair(pair, tgt, tr);
                UvtLog.Warn($"[Transfer] Failed for '{tgt.renderer.name}'"); return;
            }

            var renderedFrame=ctx.PreviewMatrix(tgt.renderer ? tgt.renderer.transform : null);
            tgt.forwardUvReference=null;
            TransferUvQuality beforeQuality;
            using (ForwardPerformance?.Accumulated("Forward quality measure"))
                beforeQuality=TransferUvQuality.Measure(tgtMesh,tr.uv2,Vector2.one,renderedFrame);
            var finalQuality=beforeQuality;
            bool seamTrial=NeedsDonorSeamTrial(beforeQuality,AutoTuneScore.GeometryDegenerateFaces(tgtMesh,renderedFrame));
            // New faces at donor seams are edges the asset never had, and a skinned or
            // blend-shape target would lose its deformation with them (the FBX takes no
            // new faces on a deformed mesh): the trial keeps the target's triangles and
            // splits only UV seams, unless splitFacesAtDonorSeams allows new faces on a
            // static target.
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
                    if (prepared)
                    {
                        var quality=preparedQuality??TransferUvQuality.Measure(prepared,prepared.uv2,Vector2.one,renderedFrame);
                        if(pair?.trace!=null) pair.trace.projectedSeamQuality=quality;
                        if (TrialImproves(quality,beforeQuality,keepFaces))
                        {
                            var supersededResult = tr;
                            if(tgt.originalMesh!=tgt.fbxMesh) DestroyWorkingMesh(ref tgt.originalMesh);
                            tgt.originalMesh=prepared;prepared=null;
                            tgt.forwardUvReference=selectedReference;finalQuality=quality;
                            tgtMesh=tgt.originalMesh;tr=ReverseUvTransfer.DescribeForwardProjection(tgtMesh,srcMesh,projectedSources);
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
            }

            // Under a shared LOD0 lightmap a face reads the light of the LOD0 surface its UV2
            // lies on, so a shell collapsed to a point or a line reads one texel or one row.
            // Its faces take the UV2 of the LOD0 surface under them, overlapping by design; so do
            // the faces stretched from one LOD0 chart to another.
            if (ctx.LodsShareLod0Lightmap)
            {
                var fallback=new SharedLightmapFallback.Report();
                (Mesh mesh,int[] sources) placed;
                using (ForwardPerformance?.Accumulated("Forward shared-lightmap fallback"))
                    placed=SharedLightmapFallback.Apply(srcMesh,tgtMesh,tr.uv2,tr.vertexToSourceShell,fallback);
                if (placed.mesh)
                {
                    // Counted as the fallback finds them: a shell thinner than its extent has UV2 area.
                    int collapsed=SharedLightmapFallback.CollapsedFaceCount(tgtMesh,tr.uv2);
                    var supersededResult=tr;
                    if(tgt.originalMesh!=tgt.fbxMesh) DestroyWorkingMesh(ref tgt.originalMesh);
                    tgt.originalMesh=placed.mesh;tgtMesh=placed.mesh;
                    // The reference records the rescue's corners, which the split no longer matches.
                    tgt.forwardUvReference=null;
                    tr=ReverseUvTransfer.DescribeForwardProjection(tgtMesh,srcMesh,placed.sources);
                    // Only collapsed shells and faces across charts moved: the next LOD keeps this one's matches, and the
                    // published result keeps the matching's counters. Rejected shells now have UV2;
                    // those still unplaced count with the shells collapsed to a point.
                    tr.overlapHints=supersededResult.overlapHints;tr.matchHints=supersededResult.matchHints;
                    KeepMatchingCounters(tr,supersededResult);
                    pair=ctx.DiagnosticCapture?.ReplacePair(pair,srcEntry,tgt,srcMesh,tgtMesh,supersededResult,TransferBoundaryToleranceTexels,placed.sources);
                    TransferUvQuality placedQuality;
                    using (ForwardPerformance?.Accumulated("Forward quality measure"))
                        placedQuality=TransferUvQuality.Measure(tgtMesh,tr.uv2,Vector2.one,renderedFrame);
                    UvtLog.Info($"[Transfer] '{tgt.renderer.name}': shared LOD0 lightmap: {fallback}; collapsed faces {collapsed} → "
                        + $"{SharedLightmapFallback.CollapsedFaceCount(tgtMesh,tr.uv2)}, overlaps {finalQuality.overlapPairs} → {placedQuality.overlapPairs}.");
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

            int clamped = ApplyTransferResult(tgt, tgtMesh, tr, tLod, (uint)Math.Max(atlasWidth, atlasHeight));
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
                    {
                        finalQuality = TransferUvQuality.Measure(tgtMesh, tr.uv2, Vector2.one, renderedFrame);
                    }
                }
                attemptScore.AddTarget(finalQuality, AutoTuneScore.GeometryDegenerateFaces(tgtMesh, renderedFrame));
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

        /// <summary>
        /// Publishes the transfer result, its UV2 inside [0,1]; returns the number of UV2
        /// coordinates the unit clamp moved. <paramref name="atlasSide"/> (the source atlas
        /// side in texels) tells a rounding clamp from one that squashes faces.
        /// </summary>
        int ApplyTransferResult(MeshEntry tgt, Mesh tgtMesh, GroupedShellTransfer.TransferResult tr, int tLod, uint atlasSide)
        {
            // Build output mesh with UV2 applied
            var om = UnityEngine.Object.Instantiate(tgtMesh);
            om.name = tgtMesh.name + "_uvTransfer";
            if (ctx.SewCutUvShells || ctx.UnfoldMirroredUvShells)
            {
                // Sewn pieces arrive each from its own piece of the source: a quarter of a texel apart is one point.
                int closed = UvMirrorUnfold.CloseCuts(tgtMesh.vertices, tr.uv2, 0.25f / Mathf.Max(1u, atlasSide));
                if (closed > 0)
                    UvtLog.Info(UvtLog.Category.Match, $"[SewCuts] '{tgt.renderer.name}' LOD{tLod}: {closed} vertex(es) at a cut put on the lightmap point of the vertex across it.");
            }
            int clamped = XatlasRepack.ClampUvsToUnit(tr.uv2, out float overshoot);
            if (clamped > 0)
            {
                tgt.forwardUvReference=tgt.forwardUvReference?.ClampPublishedCoordinates(tgtMesh);
                XatlasRepack.LogUnitClamp(UvtLog.Category.Match, $"[Transfer] '{tgt.renderer.name}' LOD{tLod}", clamped, overshoot, atlasSide);
            }
            om.SetUVs(1, new List<Vector2>(tr.uv2));
            DestroyWorkingMesh(ref tgt.transferredMesh);
            tgt.transferredMesh = om;
            if (!string.IsNullOrEmpty(tgt.reverseTransferJson)) DestroyWorkingMesh(ref tgt.repackedMesh);
            tgt.reverseTransferJson = null;
            tgt.shellTransferResult = tr;

            // Validation
            BenchmarkRecorder.Current?.StageBegin("validate");
            using (ForwardPerformance?.Accumulated("Forward validation"))
            {
                tgt.validationReport = TransferValidator.Validate(tgtMesh, tr.uv2, tr);
                // Overlaps of charts from different source charts: the lightmap bleeds across them.
                TransferValidator.DetectUv2Overlaps(tgtMesh, tr.uv2, tgt.validationReport, tr);
            }
            BenchmarkRecorder.Current?.StageEnd("validate");

            float pct = tr.verticesTotal > 0 ? tr.verticesTransferred * 100f / tr.verticesTotal : 0;
            UvtLog.Info($"[Transfer] '{tgt.renderer.name}' LOD{tLod}: {tr.shellsMatched} shells, {pct:F0}% vertex coverage");
            ctx.ClearAllCaches();
            return clamped;
        }

        void ApplyUv2ToFbx() => ctx.Assets.ApplyUv2Public();
        public void ExportFbxPublic(bool overwriteSource) => ctx.Assets.ExportFbxPublic(overwriteSource);
        public void ExportFbxPublic(bool overwriteSource, FbxExportIntent intent) => ctx.Assets.ExportFbxPublic(overwriteSource, intent);
        public void ApplyUv2Public() => ctx.Assets.ApplyUv2Public();
        public void ExportVertexColorsToFbx() => ctx.Assets.ExportVertexColorsToFbx();
        public void ExportVertexColorsToFbx(string path, IEnumerable<MeshEntry> entries, int uvChannelOverride = -1)
            => ctx.Assets.ExportVertexColorsToFbx(path, entries, uvChannelOverride);
        public bool ExportVertexColorsToFbxAs(string sourcePath, string outputPath, IEnumerable<MeshEntry> entries, int uvChannelOverride = -1)
            => ctx.Assets.ExportVertexColorsToFbxAs(sourcePath, outputPath, entries, uvChannelOverride);
        public void ExportIsolatedChannelsToFbx(string path, IEnumerable<MeshEntry> entries, FbxExportIntent intent)
            => ctx.Assets.ExportIsolatedChannelsToFbx(path, entries, intent);

        public void BeforeAssetWrite() => RestoreAllPreviews();
        // The write was made with the session's settings: they are saved, not replaced by the
        // sidecar's older ones, which would undo every change since the previous save.
        public void AfterAssetWrite()
        {
            RefreshState(reloadSettings: false);
            SaveSettingsToSidecar();
            lodsShareLod0LightmapChanged = false;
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
            int selectionId = selected != null ? selected.GetInstanceID() : -1;
            if (selectionId == setupLodSelectionId && cachedSetupDetectedLods.Count == siblings.Count)
                return;

            setupLodSelectionId = selectionId;
            cachedSetupDetectedLods.Clear();
            foreach (var (go, lodIndex) in siblings)
            {
                var renderers = go.GetComponentsInChildren<Renderer>();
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
            int selectionId = selected != null ? selected.GetInstanceID() : -1;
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
            var mode = canvas.CurrentPreviewMode;
            RestoreAllPreviews();
            canvas.CurrentPreviewMode = mode;
            // Destroy all working mesh copies and restore fbxMesh on MeshFilters.
            // Does NOT delete sidecar assets — use ResetUv2FromFbx for that.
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
                DestroyWorkingMesh(ref e.transferredMesh);
                DestroyWorkingMesh(ref e.repackedMesh);
                e.repackedAtlasWidth = 0;
                e.repackedAtlasHeight = 0;
                if (e.originalMesh != null && e.originalMesh != e.fbxMesh && e.originalMesh != e.sceneEditMesh) DestroyWorkingMesh(ref e.originalMesh);
                if (e.Baseline != null) e.originalMesh = e.Baseline;
                e.shellTransferResult = null;
                e.wasWelded = e.wasEdgeWelded = e.wasSymmetrySplit = false;
            }
            ctx.HasRepack = ctx.HasTransfer = false;
            uv0Analyzed = uv0Welded = false;
            uv0Reports.Clear();
            ctx.ClearAllCaches();
            canvas.ClearHoverState(false);
            RequestRepaint?.Invoke();
        }

        static void DestroyWorkingMesh(ref Mesh mesh)
        {
            if (mesh == null) return;
            UnityEngine.Object.DestroyImmediate(mesh);
            mesh = null;
        }

        void ResetUv2FromFbx()
        {
            if (!HasModel) return;
            using var previewWrite = ctx.Assets.PreservePreviewDuringWrite();
            ctx.Assets.BeforeWrite?.Invoke();
            var fbxPaths = SidecarStore.FbxPaths(ctx.MeshEntries);
            SidecarStore.DeleteKeepingCollisionPlacement(fbxPaths);
            AssetDatabase.Refresh();
            foreach (string fbx in fbxPaths)
                AssetDatabase.ImportAsset(fbx, ImportAssetOptions.ForceUpdate);
            AssetDatabase.Refresh();

            RefreshModel();
            OnRefresh();
            RequestRepaint?.Invoke();
        }

        void ResetPipelineState()
        {
            if (!HasModel) return;
            if (!EditorUtility.DisplayDialog("Reset Pipeline State", "Delete all sidecars and reset?", "Reset", CancelButton)) return;

            using var previewWrite = ctx.Assets.PreservePreviewDuringWrite();
            ctx.Assets.BeforeWrite?.Invoke();
            var fbxPaths = SidecarStore.FbxPaths(ctx.MeshEntries);
            SidecarStore.DeleteKeepingCollisionPlacement(fbxPaths);
            AssetDatabase.Refresh();
            foreach (string fbx in fbxPaths)
                AssetDatabase.ImportAsset(fbx, ImportAssetOptions.ForceUpdate);
            AssetDatabase.Refresh();
            RefreshModel();
            OnRefresh();
            RequestRepaint?.Invoke();
        }

        /// <summary>
        /// Restores all three preview systems (checker, shell color, lightmap)
        /// and resets their flags. Safe to call even if no preview is active.
        /// </summary>
        void RestoreAllPreviews()
        {
            // Restore checker (may be activated from tool or from UvToolHub)
            if (checkerEnabled || canvas.CheckerEnabled || CheckerTexturePreview.IsActive)
            {
                CheckerTexturePreview.Restore();
                checkerEnabled = false;
                canvas.CheckerEnabled = false;
            }
            if (shellColorPreviewEnabled || ShellColorModelPreview.IsActive)
            {
                ShellColorModelPreview.Restore();
                shellColorPreviewEnabled = false;
            }
            if (lightmapPreviewActive) RestoreLightmapPreview();
            canvas.CurrentPreviewMode = UvCanvasView.PreviewMode.Off;
        }

        void RestoreLightmapPreview()
        {
            foreach (var kv in lightmapBackups)
                if (kv.Key != null) kv.Key.sharedMaterials = kv.Value;
            lightmapBackups.Clear();
            lightmapPreviewActive = false;
            if (lightmapPreviewMat != null) { UnityEngine.Object.DestroyImmediate(lightmapPreviewMat); lightmapPreviewMat = null; }
        }

        // ════════════════════════════════════════════════════════════
        //  Sidecar Management
        // ════════════════════════════════════════════════════════════

        void UpdateSelectedSidecar()
        {
            selectedSidecarPath = selectedResetLabel = null;
            if (!SidecarStore.TryFindFirst(SidecarStore.FbxPaths(ctx?.MeshEntries), out string selectedFbxPath, out selectedSidecarPath))
                return;
            selectedResetLabel = System.IO.Path.GetFileNameWithoutExtension(selectedFbxPath);
        }

        void TryLoadSettingsFromSidecar()
        {
            // Another model without stored settings must not inherit the shared-lightmap
            // option: it changes the transferred UV2. A refresh of the same model keeps it.
            UnityEngine.Object model = ctx.LodGroup;
            if (!model) model = ctx.StandaloneRoot;
            if (!model && ctx.MeshEntries.Count > 0) model = ctx.MeshEntries[0].renderer;
            if (model != settingsModel)
            {
                settingsModel = model;
                lodsShareLod0LightmapChanged = false;
                ctx.LodsShareLod0Lightmap = false;
            }
            var s = SidecarStore.LoadSettings(selectedSidecarPath);
            if (s == null) return;
            ctx.AtlasResolution = SanitizeAtlasResolution(s.atlasResolution);
            ctx.ShellPaddingPx = SanitizePadding(s.shellPaddingPx);
            ctx.BorderPaddingPx = SanitizePadding(s.borderPaddingPx);
            ctx.RepackPerMesh = s.repackPerMesh;
            if (!lodsShareLod0LightmapChanged) ctx.LodsShareLod0Lightmap = s.lodsShareLod0Lightmap;
            SymmetrySplitMode = Enum.IsDefined(typeof(SymmetrySplitShells.ThresholdMode), s.symmetrySplitThresholdMode)
                ? (SymmetrySplitShells.ThresholdMode)s.symmetrySplitThresholdMode
                : SymmetrySplitShells.ThresholdMode.LegacyFixed;
            SymmetrySplitShells.CurrentThresholdMode = SymmetrySplitMode;
            ctx.SourceLodIndex = Mathf.Clamp(s.sourceLodIndex, 0, Mathf.Max(0, ctx.LodCount - 1));
            ctx.PipeSettings.saveNewMeshAssets = s.saveNewMeshAssets;
            if (IsSafeAssetFolderPath(s.savePath)) ctx.PipeSettings.savePath = s.savePath;
        }

        // The UI exposes atlas resolution as a free IntField, so the ceiling is
        // only here to keep a forged sidecar (or a typo) from turning into an
        // absurd xatlas allocation. It is deliberately far above the 4096 the
        // presets offer so manually typed values are never silently reduced.
        internal static int SanitizeAtlasResolution(int resolution) => Mathf.Clamp(resolution, 64, 16384);

        internal static int SanitizePadding(int padding) => Mathf.Clamp(padding, 0, 16);

        internal static bool IsSafeAssetFolderPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            string normalized = path.Replace('\\', '/').TrimEnd('/');
            if (normalized != "Assets" && !normalized.StartsWith("Assets/", StringComparison.Ordinal))
                return false;

            var segments = normalized.Split('/');
            foreach (string segment in segments)
                if (segment.Length == 0 || segment == "." || segment == "..") return false;
            return true;
        }

        UnityEngine.Object settingsModel;
        bool lodsShareLod0LightmapChanged;

        void SaveSettingsToSidecar()
        {
            SidecarStore.SaveSettings(selectedSidecarPath, s =>
            {
                s.atlasResolution = ctx.AtlasResolution;
                s.shellPaddingPx = ctx.ShellPaddingPx;
                s.borderPaddingPx = ctx.BorderPaddingPx;
                s.repackPerMesh = ctx.RepackPerMesh;
                s.lodsShareLod0Lightmap = ctx.LodsShareLod0Lightmap;
                s.symmetrySplitThresholdMode = (int)SymmetrySplitMode;
                s.sourceLodIndex = ctx.SourceLodIndex;
                s.saveNewMeshAssets = ctx.PipeSettings.saveNewMeshAssets;
                s.savePath = ctx.PipeSettings.savePath;
            });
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
                    RefreshSceneSpotHit(sv, e.mousePosition);
                }
            }
            else if (e.type == EventType.MouseLeaveWindow && canvas.HoverHitValid)
            {
                canvas.HoverHitValid = false;
                canvas.HoveredShellId = -1;
                sceneSpotCachedEntry = null;
                RequestRepaint?.Invoke();
            }

        }

        void RefreshSceneSpotHit(SceneView sv, Vector2 mousePosition)
        {
            var ray = HandleUtility.GUIPointToWorldRay(mousePosition);
            bool hadHit = canvas.HoverHitValid;
            int prevShell = canvas.HoveredShellId;

            canvas.HoverHitValid = TryRaycastPreview(ray, out var hit);
            if (canvas.HoverHitValid)
            {
                canvas.HoverWorldPos = hit.worldPos;
                canvas.UvSpot = hit.uv;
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
            sv.Repaint();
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
            spotMat.SetFloat("_UseUv2", ctx.PreviewUvChannel == 1 ? 1f : 0f);

            foreach (var entry in ctx.ForLod(ctx.PreviewLod))
            {
                if (limitEntry != null && entry != limitEntry) continue;
                var mesh = ctx.DMesh(entry);
                if (mesh == null) continue;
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
            public Vector3 worldPos;
            public Vector2 uv;
            public int shellId;
            public MeshEntry meshEntry;
        }

        // Hover runs every ~33 ms, so the skip notice is rate-limited — but it must
        // not be silent: a skipped mesh simply stops responding to SceneView hover.
        void WarnHoverBudgetSkip(Mesh mesh)
        {
            double now = EditorApplication.timeSinceStartup;
            if (now - sceneSpotLastBudgetWarnTime < sceneSpotBudgetWarnIntervalSec) return;
            sceneSpotLastBudgetWarnTime = now;
            UvtLog.Warn($"[SceneSpot] Hover pick skipped '{(mesh != null ? mesh.name : "<null>")}' — " +
                        $"exceeds the {sceneSpotTriangleBudget} triangle budget per hover. " +
                        "Use the UV canvas or a lower preview LOD to inspect it.");
        }

        bool TryRaycastPreview(Ray ray, out SceneHit bestHit)
        {
            bestHit = default;
            bestHit.distance = float.PositiveInfinity;
            bool found = false;
            int remainingTriangleBudget = sceneSpotTriangleBudget;

            foreach (var entry in ctx.ForLod(ctx.PreviewLod))
            {
                Mesh mesh = ctx.DMesh(entry);
                if (mesh == null || entry.renderer == null) continue;

                Matrix4x4 l2w = entry.renderer.localToWorldMatrix;
                Bounds wb = TransformBounds(mesh.bounds, l2w);
                if (!wb.IntersectRay(ray, out float aabbDist) || aabbDist > bestHit.distance) continue;

                if (!FitsSceneTriangleBudget(mesh, remainingTriangleBudget))
                {
                    WarnHoverBudgetSkip(mesh);
                    continue;
                }

                found |= RaycastPreviewMesh(entry, mesh, l2w, ray, ref remainingTriangleBudget, ref bestHit);
            }
            return found;
        }

        static bool FitsSceneTriangleBudget(Mesh mesh, int remainingTriangleBudget)
        {
            // Inspect index metadata before reading mesh arrays: those properties make
            // full managed copies and shell extraction is linear in the face count.
            // Skip a mesh rather than partially testing it, which could report a false hit.
            ulong meshIndexCount = 0;
            for (int subMesh = 0; subMesh < mesh.subMeshCount; subMesh++)
            {
                ulong indexCount = mesh.GetIndexCount(subMesh);
                if (indexCount > (ulong)remainingTriangleBudget * 3UL - meshIndexCount)
                {
                    meshIndexCount = ulong.MaxValue;
                    break;
                }
                meshIndexCount += indexCount;
            }
            return meshIndexCount != ulong.MaxValue;
        }

        bool RaycastPreviewMesh(MeshEntry entry, Mesh mesh, Matrix4x4 l2w, Ray ray,
            ref int remainingTriangleBudget, ref SceneHit bestHit)
        {
            bool found = false;
            var v = mesh.vertices;
            var tri = canvas.GetTrianglesCached(mesh);
            var uv = canvas.RdUvCached(mesh, ctx.PreviewUvChannel);
            if (v == null || tri == null || uv == null) return false;
            if (tri.Length / 3 > remainingTriangleBudget)
            {
                WarnHoverBudgetSkip(mesh);
                return false;
            }
            remainingTriangleBudget -= tri.Length / 3;
            int[] faceToShell = ctx.UvPreviewShellCache.GetFaceToShell(mesh, ctx.PreviewUvChannel, uv, tri);

            for (int f = 0; f + 2 < tri.Length; f += 3)
            {
                int i0 = tri[f], i1 = tri[f + 1], i2 = tri[f + 2];
                if (i0 >= uv.Length || i1 >= uv.Length || i2 >= uv.Length) continue;
                if (!RaycastSceneTriangle(ray, l2w, v, tri, f, out float t, out var barycentric)) continue;
                if (t < 0f || t >= bestHit.distance) continue;

                bestHit.distance = t;
                bestHit.worldPos = ray.origin + ray.direction * t;
                bestHit.uv = uv[i0] * barycentric.x + uv[i1] * barycentric.y + uv[i2] * barycentric.z;
                bestHit.shellId = (faceToShell != null && f / 3 < faceToShell.Length) ? faceToShell[f / 3] : -1;
                bestHit.meshEntry = entry;
                found = true;
            }
            return found;
        }

        static bool RaycastSceneTriangle(Ray ray, Matrix4x4 l2w, Vector3[] v, int[] tri, int f,
            out float t, out Vector3 barycentric)
        {
            t = 0; barycentric = default;
            int i0 = tri[f], i1 = tri[f + 1], i2 = tri[f + 2];
            if (i0 >= v.Length || i1 >= v.Length || i2 >= v.Length) return false;

            Vector3 p0 = l2w.MultiplyPoint3x4(v[i0]);
            Vector3 p1 = l2w.MultiplyPoint3x4(v[i1]);
            Vector3 p2 = l2w.MultiplyPoint3x4(v[i2]);

            if (!RayTriMT(ray, p0, p1, p2, out t, out float b1, out float b2)) return false;
            barycentric = new Vector3(1f - b1 - b2, b1, b2);
            return true;
        }

        static Bounds TransformBounds(Bounds b, Matrix4x4 m) => MeshGeometry.TransformBounds(b, m);

        static bool RayTriMT(Ray ray, Vector3 v0, Vector3 v1, Vector3 v2, out float t, out float u, out float v)
        {
            t = u = v = 0f;
            Vector3 e1 = v1 - v0, e2 = v2 - v0;
            Vector3 p = Vector3.Cross(ray.direction, e2);
            float det = Vector3.Dot(e1, p);
            if (Mathf.Abs(det) < 1e-7f) return false;
            float inv = 1f / det;
            Vector3 s = ray.origin - v0;
            u = Vector3.Dot(s, p) * inv;
            if (u < 0f || u > 1f) return false;
            Vector3 q = Vector3.Cross(s, e1);
            v = Vector3.Dot(ray.direction, q) * inv;
            if (v < 0f || u + v > 1f) return false;
            t = Vector3.Dot(e2, q) * inv;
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
                if (mode == "Validation")
                {
                    Sw("\u2713", UvCanvasView.cValClean); Sw("Str", UvCanvasView.cValStretch);
                    Sw("0A", UvCanvasView.cValZero); Sw("OB", UvCanvasView.cValOOB);
                    Sw("Txl", UvCanvasView.cValTexel); Sw("Ov", UvCanvasView.cValOverlap);
                    StatusNote(ValidationSummary(), "The shown meshes' lightmap UV (UV2): triangles with each problem. A transferred LOD shows the transfer's own check, any other mesh a check of its current UV2.");
                }
                else if (mode == "Status")
                {
                    Sw("Ok", UvCanvasView.cAccept); Sw("Am", UvCanvasView.cAmbig);
                    Sw("Mi", UvCanvasView.cMis); Sw("Rj", UvCanvasView.cReject);
                    if (!AnyStatusShown())
                        StatusNote("No transfer", "Status shows how each chart of a transferred LOD came across (Ok, Degraded, Poor, Rejected); run Transfer to see it.");
                }
                else if (mode == "Shell Match")
                {
                    EditorGUILayout.LabelField("ShellMatch", EditorStyles.miniLabel, GUILayout.Width(70));
                }
            }
        }

        // ════════════════════════════════════════════════════════════
        //  UI Helpers
        // ════════════════════════════════════════════════════════════

        static void H(string t) { EditorGUILayout.Space(2); EditorGUILayout.LabelField(t, EditorStyles.boldLabel); }
        static void Warn(string t) { EditorGUILayout.HelpBox(t, MessageType.Warning); }

        static bool ToggleIssueBit(ref TransferValidator.TriIssue mask, TransferValidator.TriIssue bit, string label)
        {
            bool on = (mask & bit) != 0;
            bool newOn = EditorGUILayout.ToggleLeft(label, on);
            if (newOn == on) return false;
            if (newOn) mask |= bit;
            else       mask &= ~bit;
            return true;
        }

        static void ColorBtn(Color col, string l, int h, Action a)
        {
            var b = GUI.backgroundColor; GUI.backgroundColor = col;
            if (GUILayout.Button(l, GUILayout.Height(h))) a();
            GUI.backgroundColor = b;
        }

        void Bar(string label, int n, int total, Color col)
        {
            float pct = total > 0 ? (float)n / total : 0;
            var r = GUILayoutUtility.GetRect(0, 14, GUILayout.ExpandWidth(true));
            EditorGUI.DrawRect(r, new Color(.15f,.15f,.15f));
            EditorGUI.DrawRect(new Rect(r.x, r.y, r.width * pct, r.height), col);
            var s = new GUIStyle(EditorStyles.miniLabel) { alignment = TextAnchor.MiddleLeft };
            s.normal.textColor = Color.white;
            EditorGUI.LabelField(new Rect(r.x+4, r.y, r.width, r.height), label + ": " + n + " (" + (pct*100).ToString("F0") + "%)", s);
        }

        static void StatusNote(string text, string tooltip)
        {
            if (string.IsNullOrEmpty(text)) return;
            var content = new GUIContent(text, tooltip);
            GUILayout.Label(content, EditorStyles.miniLabel, GUILayout.Width(EditorStyles.miniLabel.CalcSize(content).x));
        }

        // The Validation counts of what the canvas shows (the isolated group only) (each mesh is checked once, then kept).
        string ValidationSummary()
        {
            var reports = new List<TransferValidator.ValidationReport>();
            foreach (var e in canvas.FilteredEntries(ctx))
            {
                var m = canvas.DisplayMesh(ctx, e);
                if (m == null) continue;
                reports.Add(fillData.Validation(e, m, canvas.RdUvCached(m, 1), canvas.GetTrianglesCached(m)));
            }
            return UvFillData.Summary(reports);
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

        void Sw(string l, Color c)
        {
            var r = GUILayoutUtility.GetRect(30, 16, GUILayout.Width(30));
            EditorGUI.DrawRect(new Rect(r.x, r.y+2, 10, 12), c);
            var style = new GUIStyle(EditorStyles.miniLabel) { normal = { textColor = new Color(.85f,.85f,.85f) } };
            GUI.Label(new Rect(r.x+12, r.y, 18, 16), l, style);
        }
    }
}
