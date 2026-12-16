// UvToolHub.cs — Main EditorWindow for Mesh Lab.
// Toolbar at top selects the active IUvTool; sidebar shows that tool's controls.
// UV canvas is a shared UvCanvasView component.

using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using UnityEngine;
using UnityEditor;

namespace SashaRX.UnityMeshLab
{
    public partial class UvToolHub : EditorWindow
    {
        const string WindowTitle = nameof(UvToolHub);
        const string WindowBrand = "Mesh Lab";

        // ── Tool registry ──
        List<IUvTool> tools;
        int activeToolIndex;
        bool reloadModules;
        MeshLabModuleRegistry modules;
        IUvTool ActiveTool => tools != null && activeToolIndex >= 0 && activeToolIndex < tools.Count ? tools[activeToolIndex] : null;

        /// <summary>Find a registered tool by type. Returns null if not found.</summary>
        public T FindTool<T>() where T : class, IUvTool
        {
            if (tools == null) return null;
            foreach (var t in tools)
                if (t is T result) return result;
            return null;
        }

        internal void RestoreActiveToolPreferences()
        {
            if (ActiveTool is IUvToolRestoreWindowPreferences preferences) preferences.RestoreWindowPreferences();
        }

        // ── Shared components ──
        UvToolContext ctx;
        internal UvToolContext DiagnosticContext => ctx;
        internal UvTransferWorkflow DiagnosticWorkflow => tools?.OfType<UvTransferWorkflow>().FirstOrDefault();
        UvCanvasView canvas;
        // The shared 3D viewport behind the canvas's UV | 3D switch. One instance per
        // window; every tool draws into it through IUvTool3D.
        MeshViewport3D viewport;
        UvLayer3D uvLayer;
        MeshInspection inspection;
        MeshTopologyPreview topologyPreview;
        Action<Mesh> meshInvalidated;
        Action<IReadOnlyCollection<Mesh>> meshesInvalidated;
        bool inspectMesh;
        int inspectedItem, planarProjection;
        Vector2 inspectionScroll;
        readonly Dictionary<(int, int), MeshEntry> inspectionEntries = new Dictionary<(int, int), MeshEntry>();
        bool canvas3D;
        const string Canvas3DPref = "MeshLab.Canvas3D";
        readonly List<MeshViewport3D.Item> viewportItems = new List<MeshViewport3D.Item>();
        readonly List<MeshEntry> viewportEntries = new List<MeshEntry>();   // parallel to viewportItems; null for tool content
        readonly List<MeshEntry> uvContentEntries = new List<MeshEntry>();  // a tool's own UV canvas content (IUvToolUvContent)
        int uvContentKey;
        int previewCacheVersion = -1;
        UvCanvasView.PreviewMode? suspendedPreviewMode;
        bool reapplyPreview;        // re-apply the preview once the entries list the newly selected model/LOD
        int preferredUvChannel = 1; // the channel the user picked; a LOD switch returns to it when the LOD has it
        Vector2 viewportSpotPointer;
        bool viewportSpotPointerValid, selectViewportSpotWhenReady;
        Rect canvasArea;   // the canvas column's content rect, from the last repaint
        float columnTop, columnHeight; // where the canvas and the list stand under the toolbars, from the last laid-out event

        // ── Layout ──
        float sideW = 300f;
        bool sideDragging;
        Vector2 sideScroll;
        // Right sidebar — only rendered when ActiveTool implements
        // IUvToolRightSidebar. Reapportioned by the right-edge resize handle.
        float rightSideW = 360f;
        bool rightSideDragging;
        float resizeStartX, resizeStartWidth;
        Vector2 rightSideScroll;
        Vector2 toolTabsScroll;
        // The tab and the row width the tab row was last scrolled for: a change of either brings the active tab into view.
        int shownTab = -1;
        float shownTabsWidth = -1f;
        static readonly GUIContent AllTabsLabel = new GUIContent("", "All tabs: the window is too narrow to show every one in the row.");
        int _cachedLodCount;
        int _cachedRendererCount;
        int cachedLodRendererKey;
        int _checkerUvChannel = 1;
        bool _checkerColorMode;
        bool _checkerShowR = true;
        bool _checkerShowG = true;

        // ── Selection tracking ──
        string selectedSidecarPath;
        string selectedFbxPath;
        string selectedResetLabel;
        string pendingToolId;
        string windowDebugTag;

        // The window opener and the validator submenu must share the same
        // top-level "Tools/Mesh Lab" namespace, otherwise Unity collapses the
        // action item into the submenu and the entry to open the window
        // disappears (only "Validators ▸" remains visible).
        [MenuItem("Tools/Mesh Lab/Open Mesh Lab", false, 0)]
        static void Open()
        {
            OpenWithTool(null);
        }

        internal static UvToolHub OpenWithTool(string toolId)
        {
            var w = GetWindow<UvToolHub>(WindowTitle);
            w.minSize = new Vector2(800, 500);
            w.pendingToolId = toolId;
            if (w.tools != null && w.tools.Count > 0)
                w.SelectToolById(toolId);
            return w;
        }

        void OnEnable()
        {
            wantsMouseMove = true;
            windowDebugTag = BuildWindowDebugTag();
            // Keep the actual dock/window title stable and aligned with the
            // EditorWindow type name. Unity can log "Invalid editor window"
            // on maximize/minimize for custom windows with a different title.
            titleContent = new GUIContent(WindowTitle, BuildWindowBrandText());

            // Safety: if the window was closed while a preview was active (e.g., checker
            // materials on renderers), the static IsActive flag persists across editor
            // sessions via SessionState. Restore here cleans up orphaned materials.
            if (CheckerTexturePreview.IsActive) CheckerTexturePreview.Restore();
            if (ShellColorModelPreview.IsActive) ShellColorModelPreview.Restore();

            ctx = new UvToolContext();
            ctx.BeforeRefresh += PrepareModelSelection;
            ctx.OnMeshEntriesChanged += OnContextEntriesChanged;
            ctx.OnEditTargetCounted += Repaint;
            canvas = new UvCanvasView();
            canvas.Init();
            canvas.RequestRepaint = Repaint;
            canvas.PreviewReady = OnPreviewReady;
            viewport = new MeshViewport3D { RequestRepaint = Repaint };
            uvLayer = new UvLayer3D();
            inspection = new MeshInspection();
            topologyPreview = new MeshTopologyPreview { Repaint = Repaint };
            // The context's per-mesh caches are keyed by instance ID and would outlive
            // an in-place rewrite; drop them on the same notification the views use.
            meshInvalidated = mesh => {
                ctx.ClearAllCaches();
                DiagnosticWorkflow?.InvalidateTransferSource(mesh);
            };
            VertexChannels.Changed += meshInvalidated;
            meshesInvalidated = meshes => {
                ctx.ClearAllCaches();
                DiagnosticWorkflow?.InvalidateTransferSources(meshes);
            };
            VertexChannels.ManyChanged += meshesInvalidated;
            canvas3D = EditorPrefs.GetBool(Canvas3DPref, false);

            ctx.Assets.BeforeWrite = BeforeAssetWrite;
            ctx.Assets.AfterWrite = AfterAssetWrite;
            ctx.Assets.WriteFinished = FinishAssetWrite;
            MeshLabProjectSettings.ModulesChanged -= OnModulesChanged;
            MeshLabProjectSettings.ModulesChanged += OnModulesChanged;
            ConfigureModules();
            RestoreWindowSettings();
            SelectToolById(pendingToolId);

            SceneView.duringSceneGui -= OnSceneGUI;
            SceneView.duringSceneGui += OnSceneGUI;
            Undo.undoRedoPerformed -= OnUndoRedo;
            Undo.undoRedoPerformed += OnUndoRedo;

            UvProgress.OnChanged -= OnProgressChanged;
            UvProgress.OnChanged += OnProgressChanged;
            // The Target fold shows the shown model's levels and its overrides: read again after a change of either.
            ObjectChangeEvents.changesPublished -= OnObjectChanges;
            ObjectChangeEvents.changesPublished += OnObjectChanges;
            EditorApplication.projectChanged -= ForgetEditTarget;
            EditorApplication.projectChanged += ForgetEditTarget;
        }

        // A drag in the Scene view publishes changes every frame: what they do to the Target fold is gathered and done
        // once they stop for this long, never in every frame of the drag (EditTargetChanges).
        const double ObjectChangesQuietSeconds = 0.3;
        EditTargetChanges.Effect objectChangesEffect;
        double objectChangesQuietAt;

        void OnObjectChanges(ref ObjectChangeEventStream stream)
        {
            if (ctx == null) return;
            var effect = EditTargetChanges.Of(ref stream, ctx.EditTargetShown);
            if (effect == EditTargetChanges.Effect.None) return;
            if (effect > objectChangesEffect) objectChangesEffect = effect;
            objectChangesQuietAt = EditorApplication.timeSinceStartup + ObjectChangesQuietSeconds;
            WaitForObjectChangesToStop(true);
        }

        void WaitForObjectChangesToStop(bool on) => HookUpdate(AfterObjectChangesStop, on);

        // EditorApplication.update is a static delegate field: it is set from a static method (Sonar S2696).
        static void HookUpdate(EditorApplication.CallbackFunction callback, bool on)
        {
            EditorApplication.update -= callback;
            if (on) EditorApplication.update += callback;
        }

        void AfterObjectChangesStop()
        {
            if (EditorApplication.timeSinceStartup < objectChangesQuietAt) return;
            WaitForObjectChangesToStop(false);
            var effect = objectChangesEffect;
            objectChangesEffect = EditTargetChanges.Effect.None;
            if (ctx == null) return;
            if (effect == EditTargetChanges.Effect.Chain) ctx.ForgetEditTarget();
            else ctx.RecountEditTargetOverrides();
            Repaint();
        }

        void ForgetEditTarget()
        {
            if (ctx == null) return;
            ctx.ForgetEditTarget();
            Repaint();
        }

        void OnProgressChanged()
        {
            // Snapshot updates arrive from the main thread (xatlas pack
            // polling, transfer phase reports). Just queue a repaint — when
            // the editor next pumps OnGUI it picks up UvProgress.Current.
            Repaint();
        }

        void SelectToolById(string toolId)
        {
            if (string.IsNullOrEmpty(toolId) || tools == null || tools.Count == 0) return;
            int idx = tools.FindIndex(t => t.ToolId == toolId);
            if (idx >= 0 && idx != activeToolIndex)
                SwitchTool(idx);
            pendingToolId = null;
        }

        void OnDisable()
        {
            OnLostFocus();
            // Cleanup order matters:
            // 1. Deactivate active tool (lets it restore its own preview state)
            // 2. Restore all remaining previews (checker, shell color, lightmap)
            // 3. Reset LOD forcing so the scene renders normally
            // 4. Cleanup canvas GL resources
            // 5. Destroy working meshes and restore fbxMesh on MeshFilter

            SceneView.duringSceneGui -= OnSceneGUI;
            Undo.undoRedoPerformed -= OnUndoRedo;
            UvProgress.OnChanged -= OnProgressChanged;
            ObjectChangeEvents.changesPublished -= OnObjectChanges;
            WaitForObjectChangesToStop(false);
            objectChangesEffect = EditTargetChanges.Effect.None;
            EditorApplication.projectChanged -= ForgetEditTarget;

            MeshLabProjectSettings.ModulesChanged -= OnModulesChanged;
            // A save between two files stops here and finishes its bookkeeping (the files written are imported and
            // relinked, the rest marked unsaved) while the working meshes it reads still exist (RestoreWorkingMeshes
            // stops it too, for a selection change and Undo).
            ctx?.Assets?.StopSave();
            DeactivateTool();
            if (ctx != null) {
                ctx.BeforeRefresh -= PrepareModelSelection;
                ctx.OnMeshEntriesChanged -= OnContextEntriesChanged;
                ctx.OnEditTargetCounted -= Repaint;
                ctx.ForgetEditTarget();
                ctx.Assets.BeforeWrite = null; ctx.Assets.AfterWrite = null; ctx.Assets.WriteFinished = null;
            }

            // Restore all previews
            if (canvas != null && (canvas.CheckerEnabled || CheckerTexturePreview.IsActive))
            {
                canvas.CheckerEnabled = false;
                CheckerTexturePreview.Restore();
            }
            if (ShellColorModelPreview.IsActive)
                ShellColorModelPreview.Restore();
            RestoreLightmapPreview();
            if (canvas != null) canvas.CurrentPreviewMode = UvCanvasView.PreviewMode.Off;

            if (ctx?.LodGroup != null)
                ctx.LodGroup.ForceLOD(-1);

            canvas?.Cleanup();
            DisposeUvQuality();
            viewport?.Dispose(); viewport = null;
            uvLayer?.Dispose(); uvLayer = null;
            inspection?.Dispose(); inspection = null;
            topologyPreview?.Dispose(); topologyPreview = null;
            inspectionEntries.Clear();
            VertexChannels.Changed -= meshInvalidated; meshInvalidated = null;
            VertexChannels.ManyChanged -= meshesInvalidated; meshesInvalidated = null;
            sidecarRead = null; HookSidecarRead(ReadSidecar, false);

            // An operation still in flight is asked to stop, and what it hands to the entries
            // after this point is released when it ends: no window is left to do it later.
            if (tools != null)
                foreach (var tool in tools)
                    if (tool is IUvToolBusy busy && busy.Busy)
                    {
                        UvProgress.RequestCancel();
                        busy.WhenIdle(RestoreWorkingMeshes);
                    }
            // Work that went on behind another tab ends with the window: every tab is told, shown or not.
            if (tools != null)
                foreach (var tool in tools)
                    CloseTool(tool);
            RestoreWorkingMeshes();
        }

        /// <summary>
        /// Restore only this context's temporary swaps and destroy its working meshes.
        /// Must be called before clearing or switching MeshEntries.
        /// </summary>
        void RestoreWorkingMeshes()
        {
            // A save between two files reads the working meshes this destroys: it stops and finishes first.
            ctx?.Assets?.StopSave();
            if (ctx?.MeshEntries == null) return;
            foreach (var e in ctx.MeshEntries)
            {
                // A scene edit (MeshEntry.sceneEditMesh) is the renderer's baseline: previews
                // and pipeline copies swap back to it, not to the imported mesh, and it stays.
                // A reimport that recreated the import takes the baseline with it; a working copy
                // the registry knows still names what it goes back to.
                var baseline = e.Baseline;
                if (baseline == null) baseline = SceneEditRegistry.BaselineBehindWorkingCopy(e);
                if (e.meshFilter != null && baseline != null) {
                    var current = e.meshFilter.sharedMesh;
                    bool ownedSwap = current != null && current != baseline && (current == e.transferredMesh || current == e.repackedMesh ||
                        e.originalMesh != e.fbxMesh && current == e.originalMesh);
                    // A scene result assigned by a tool/Undo must survive context refresh and window close.
                    if (ownedSwap) e.meshFilter.sharedMesh = baseline;
                }
                if (e.transferredMesh != null) { DestroyImmediate(e.transferredMesh); e.transferredMesh = null; }
                if (e.repackedMesh != null) { DestroyImmediate(e.repackedMesh); e.repackedMesh = null; }
                e.repackedAtlasWidth = 0;
                e.repackedAtlasHeight = 0;
                if (e.originalMesh != null && e.originalMesh != e.fbxMesh && e.originalMesh != e.sceneEditMesh) { DestroyImmediate(e.originalMesh); e.originalMesh = null; }
            }
        }

        static int CountValidRenderers(LODGroup lg) => lg == null ? 0 : CountValidRenderers(lg.GetLODs());

        static int CountValidRenderers(LOD[] lods)
        {
            int count = 0;
            foreach (var lod in lods)
                if (lod.renderers != null)
                    foreach (var r in lod.renderers)
                        if (r != null) count++;
            return count;
        }

        // Whether the canvas entries were collected since the window opened: an event before the first layout pass
        // (none is expected) still finds them.
        bool canvasEntriesCollected;

        // A selection change that arrived while a tool's operation was in flight; taken when it ends.
        bool selectionChangePending;

        /// <summary>
        /// A tool's operation is in flight between editor frames. It reads and writes the
        /// context's entries, so nothing the hub does on its own may rebuild them meanwhile.
        /// </summary>
        bool ToolBusy()
        {
            // A save in flight writes the model's files one by one: the model stays until it is over.
            if (ctx?.Assets != null && ctx.Assets.Saving) return true;
            if (tools == null) return false;
            foreach (var tool in tools)
                if (tool is IUvToolBusy busy && busy.Busy) return true;
            return false;
        }

        void OnSelectionChange()
        {
            if (ctx == null) return;
            // Selecting another model while a pipeline awaits its native pack used to refresh the
            // context: the run then published its meshes onto entries nothing releases any more.
            if (ToolBusy()) { selectionChangePending = true; return; }
            selectionChangePending = false;

            var go = Selection.activeGameObject;
            if (go != null)
            {
                var lg = go.GetComponentInParent<LODGroup>();
                if (lg != null && lg != ctx.LodGroup)
                {
                    PrepareModelSelection();
                    ctx.Refresh(lg);
                    _cachedLodCount = ctx.LodCount;
                    _cachedRendererCount = CountValidRenderers(lg);
                    ctx.PreviewLod = Mathf.Clamp(ctx.PreviewLod, 0, Mathf.Max(0, ctx.LodCount - 1));
                    ActiveTool?.OnRefresh(); InvalidateViewportCaches();
                }
                else if (lg == null)
                {
                    // Selected object has no LODGroup — check for standalone mesh
                    // or LOD siblings so clicking a Light/Camera doesn't disrupt workflow.
                    var mr = go.GetComponent<MeshRenderer>();
                    var mf = go.GetComponent<MeshFilter>();
                    bool isStandaloneMesh = mr != null && mf != null && mf.sharedMesh != null;

                    // Skip if already showing this standalone renderer, or the model without a
                    // LODGroup it belongs to (as a click on a LOD keeps its LODGroup).
                    bool alreadyShown = ctx.ShowsStandalone(go);
                    if (alreadyShown) { /* no-op */ }
                    else
                    {
                        bool hasMeshRelevance = isStandaloneMesh
                                             || go.GetComponentInChildren<MeshFilter>() != null
                                             || go.GetComponentInChildren<MeshRenderer>() != null
                                             || LodGroupUtility.FindLodSiblings(go) != null;
                        if (hasMeshRelevance)
                        {
                            PrepareModelSelection();

                            if (isStandaloneMesh)
                            {
                                ctx.RefreshStandalone(mr);
                                _cachedLodCount = 1;
                                _cachedRendererCount = 1;
                            }
                            else
                            {
                                ctx.Refresh(null);
                                _cachedLodCount = 0;
                                _cachedRendererCount = 0;
                            }
                            ActiveTool?.OnRefresh(); InvalidateViewportCaches();
                        }
                    }
                }
            }

            UpdateSelectedSidecar();
            Repaint();
        }

        void PrepareModelSelection()
        {
            // Work going on behind the shown tab was started on the entries about to go: it is dropped first.
            RefreshToolsBehind();
            // Restore the old model before refreshing entries, retaining the user's display mode.
            RestorePreviewOverrides();
            if (ctx.LodGroup != null) ctx.LodGroup.ForceLOD(-1);
            RestoreWorkingMeshes();
            reapplyPreview = true;
        }

        void OnContextEntriesChanged()
        {
            ctx.ForgetEditTarget();
            _cachedLodCount = ctx.LodCount;
            _cachedRendererCount = ctx.LodGroup ? CountValidRenderers(ctx.LodGroup) : ctx.MeshEntries.Count;
            cachedLodRendererKey = LodRendererKey(ctx.LodGroup);
            reapplyPreview = true;
        }

        static int LodRendererKey(LODGroup group) => group ? LodRendererKey(group.GetLODs()) : 0;

        static int LodRendererKey(LOD[] lods)
        {
            int key = 0;
            unchecked {
                foreach (var lod in lods) {
                    key = key * 31 + 1;
                    if (lod.renderers == null) continue;
                    foreach (var renderer in lod.renderers) key = key * 31 + (renderer ? renderer.GetInstanceID() : 0);
                }
            }
            return key;
        }

        void RefreshLodStructure()
        {
            if (!ctx.LodGroup || ToolBusy()) return;
            // One read of the LODs for both checks: GetLODs copies every level and its renderers.
            var lods = ctx.LodGroup.GetLODs();
            if (ctx.LodCount == _cachedLodCount && CountValidRenderers(lods) == _cachedRendererCount
                && LodRendererKey(lods) == cachedLodRendererKey) return;
            ctx.Refresh(ctx.LodGroup);
            _cachedLodCount = ctx.LodCount;
            _cachedRendererCount = CountValidRenderers(ctx.LodGroup);
            ctx.PreviewLod = Mathf.Clamp(ctx.PreviewLod, 0, Mathf.Max(0, ctx.LodCount - 1));
            ActiveTool?.OnRefresh(); InvalidateViewportCaches();
        }

        void OnUndoRedo()
        {
            if (ctx == null) return;
            ctx.Assets?.StopSave();

            // Preview modes can temporarily replace MeshFilter.sharedMesh. Restore
            // those swaps and the imported meshes before rebuilding MeshEntries,
            // otherwise Refresh can cache a preview mesh as the new baseline.
            RestorePreviewOverrides();
            RestoreWorkingMeshes();
            reapplyPreview = true;

            if (ctx.LodGroup != null)
            {
                ctx.Refresh(ctx.LodGroup);
                _cachedLodCount = ctx.LodCount;
                _cachedRendererCount = CountValidRenderers(ctx.LodGroup);
                ctx.PreviewLod = Mathf.Clamp(ctx.PreviewLod, 0, Mathf.Max(0, ctx.LodCount - 1));
            }
            else if (ctx.StandaloneMesh && !ctx.RefreshStandalone())
            {
                ctx.Refresh(null);
                _cachedLodCount = 0;
                _cachedRendererCount = 0;
            }

            ActiveTool?.OnRefresh(); InvalidateViewportCaches();
            Repaint();
        }

        void OnGUI()
        {
            if (ctx == null || canvas == null) return;
            // The lists drawn in this pass are counted for the keys (UiKeys): which one is shown to hear them.
            UiKeys.BeginWindow();
            // A draw (or a button's handler inside it) that holds the editor is named in the log.
            using var hold = UiHoldMeter.Measure("Mesh Lab window", ActiveTool?.ToolName, Event.current?.type);
            if (reloadModules) { reloadModules = false; ConfigureModules(); }
            if (tools == null || tools.Count == 0)
                EditorGUILayout.HelpBox("No tools enabled. Mesh inspection remains available; enable tools and their required libraries in Project Settings > Mesh Lab.", MessageType.Info);

            // The selection that changed during a tool's operation, now that it is over.
            if (selectionChangePending && !ToolBusy()) OnSelectionChange();

            // Detect LODGroup structural changes (e.g. LOD deleted externally, renderer removed). Read on the layout
            // pass only: Unity lays out before every event, so the event after it sees the same state, and a mouse
            // move (the window wants them) no longer reads the LODGroup twice.
            bool layoutPass = Event.current.type == EventType.Layout;
            if (layoutPass) using (UiHoldMeter.Part("LOD structure")) RefreshLodStructure();

            canvas.SyncSnapshotVersion(ctx);
            using (UiHoldMeter.Part("hub toolbar")) DrawHubToolbar();

            if (ActiveTool is IUvToolFullWindow fullWindow)
            {
                // A full-window tab takes the body, never the strips: its work in flight and its Cancel stand
                // where every other tab's do.
                float top = EditorGUIUtility.singleLineHeight + 2;
                GUILayout.BeginArea(new Rect(0, top, position.width, Mathf.Max(0, position.height - top - ProgressStripsHeight)));
                fullWindow.OnDrawWindowContent();
                GUILayout.EndArea();
                DrawProgressStrips();
                return;
            }

            var rightSidebar = ActiveTool as IUvToolRightSidebar;
            var widths = ResolveColumnWidths(position.width, sideW, rightSideW, rightSidebar != null);
            float handleW = SplitterWidth(position.width, rightSidebar != null);
            float toolbarHeight = EditorGUIUtility.singleLineHeight + 2;
            var body = new Rect(0, toolbarHeight, position.width, Mathf.Max(0, position.height - toolbarHeight - ProgressStripsHeight));
            // Areas isolate content's minimum widths (toolbars, long labels and
            // scroll views) from adjacent columns. Always use the window width,
            // even if the toolbar's GUILayout group requests a wider root.
            body.x = 0; body.width = position.width;
            var leftRect = new Rect(body.x, body.y, widths.x, body.height);
            var canvasRect = new Rect(leftRect.xMax + handleW, body.y, widths.y, body.height);
            var rightRect = new Rect(canvasRect.xMax + handleW, body.y, widths.z, body.height);
            // F over the canvas or the 3D view frames there, never the picked row of a list in a column.
            UiKeys.ViewUnderPointer(canvasRect.Contains(Event.current.mousePosition));

            // ── Left sidebar ���─
            GUILayout.BeginArea(leftRect);
            sideScroll = EditorGUILayout.BeginScrollView(sideScroll);
            // The sidebar is a settings column as wide as the user dragged it: its fields fit it (UiFields).
            float outerColumn = UiFields.BeginColumn(widths.x);
            try
            {
                using (UiHoldMeter.Part("edit target")) if (ActiveTool != null) UiEditTarget.Draw(ctx.EditTarget);
                using (UiHoldMeter.Part("sidebar")) ActiveTool?.OnDrawSidebar();
            }
            finally { UiFields.EndColumn(outerColumn); }
            EditorGUILayout.EndScrollView();
            DrawSidebarFooter();
            GUILayout.EndArea();

            DrawResizeHandle(new Rect(leftRect.xMax, body.y, handleW, body.height), false, widths, rightSidebar != null);

            // Middle column with explicit Width so it's the first thing to
            // shrink when the window is too narrow.
            GUILayout.BeginArea(canvasRect);
            // The entries the canvas and the 3D view show, collected on the layout pass and kept for the event that
            // follows it, so a mouse move or a repaint collects them once instead of twice. An event something over the
            // canvas already took (a tab switched, a button pressed) collects them again, as every event did before.
            if (layoutPass || Event.current.type == EventType.Used || !canvasEntriesCollected)
            {
                using (UiHoldMeter.Part("canvas entries")) CollectCanvasEntries();
                canvasEntriesCollected = true;
            }
            using (UiHoldMeter.Part("canvas toolbar")) DrawCanvasToolbar();
            using (UiHoldMeter.Part("inspection toolbar")) DrawInspectionToolbar();
            canvas.InspectionShading = viewport.Mode;

            // The meshes' list stands at the right of the canvas, behind a divider the user drags: the tool's own
            // (UV2 Transfer: tick, Atlas per mesh, one mesh again) or, with Atlas per mesh, the hub's atlas picker.
            var meshPanel = ActiveTool as IUvToolMeshPanel;
            bool toolMeshPanel;
            using (UiHoldMeter.Part("mesh list")) toolMeshPanel = meshPanel != null && meshPanel.HasMeshPanel;
            bool showGroupPanel = toolMeshPanel || (ctx.RepackPerMesh && ctx.MeshGroupCount(ctx.PreviewLod) > 1);
            // A mesh picked in a list no longer shown stops hiding the others (the canvas and 3D view show one
            // mesh whenever one is picked).
            if (!showGroupPanel && (ctx.IsolatedMeshGroup >= 0 || ctx.IsolatedMeshGroupKey != null))
            {
                ctx.IsolatedMeshGroup = -1;
                ctx.IsolatedMeshGroupKey = null;
            }
            // The column the canvas and the list share: never past the window's edge, where the list would be cut off.
            float canvasColumn = Mathf.Max(0f, Mathf.Min(canvasRect.width, position.width - canvasRect.x));
            float groupPanelW = showGroupPanel ? MeshGroupPanelWidth(canvasColumn, MeshGroupPanelWanted) : 0f;
            float canvasW = showGroupPanel ? MeshGroupCanvasWidth(canvasColumn, groupPanelW) : canvasColumn;

            // The canvas and the list each stand in an area of their own, at the widths worked out above: a
            // GUILayout group grows to its widest row (the status bar's fixed buttons), which pushed the list
            // past the window's edge and cut it off. The slots are taken in the layout, their places read on
            // Repaint and used by the events after it, so both passes draw the same.
            EditorGUILayout.BeginHorizontal(GUILayout.Width(canvasColumn), GUILayout.ExpandHeight(true));
            Rect canvasSlot = GUILayoutUtility.GetRect(canvasW, canvasW, 0f, float.MaxValue,
                GUILayout.Width(canvasW), GUILayout.ExpandHeight(true));
            if (showGroupPanel) DrawMeshGroupDivider(canvasColumn, groupPanelW);
            if (showGroupPanel)
                GUILayoutUtility.GetRect(groupPanelW, groupPanelW, 0f, float.MaxValue, GUILayout.Width(groupPanelW), GUILayout.ExpandHeight(true));
            EditorGUILayout.EndHorizontal();
            // Read on Repaint only: an event already used (a divider took the click) lays nothing out.
            if (Event.current.type == EventType.Repaint)
            {
                columnTop = canvasSlot.y;
                columnHeight = canvasSlot.height;
            }
            float slotTop = columnTop, slotHeight = Mathf.Max(0f, columnHeight);

            GUILayout.BeginArea(new Rect(0f, slotTop, canvasW, slotHeight));
            EditorGUILayout.BeginVertical(GUILayout.Width(canvasW), GUILayout.ExpandHeight(true));
            if (canvas3D || UseGeometry2D)
            {
                using (UiHoldMeter.Part("3D view")) DrawViewport();
            }
            else
            {
                // The canvas area always fills the column (the canvas itself draws only a
                // help box when it has nothing to show), so the switch has a place in every
                // state. Its click is taken before the canvas (spot mode eats mouse-downs)
                // and it paints after the canvas blit.
                HandleCanvasModeSwitchInput(canvasArea);
                HandleCanvasModeKey(canvasArea);
                EditorGUILayout.BeginVertical(GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
                using (UiHoldMeter.Part("UV canvas"))
                    canvas.OnGUI(ctx,
                        ActiveTool != null ? (Action<UvCanvasView, float, float, float>)ActiveTool.OnDrawCanvasOverlay : null);
                EditorGUILayout.EndVertical();
                if (Event.current.type == EventType.Repaint) canvasArea = GUILayoutUtility.GetLastRect();
                DrawCanvasModeSwitch(canvasArea);
            }
            using (UiHoldMeter.Part("status bar")) DrawStatusBar();
            EditorGUILayout.EndVertical();
            GUILayout.EndArea();

            if (showGroupPanel && groupPanelW > 0f)
            {
                GUILayout.BeginArea(new Rect(canvasColumn - groupPanelW, slotTop, groupPanelW, slotHeight));
                using (UiHoldMeter.Part("mesh list"))
                    if (toolMeshPanel) meshPanel.DrawMeshPanel(groupPanelW);
                    else DrawMeshGroupPanel(groupPanelW);
                GUILayout.EndArea();
            }

            GUILayout.EndArea();

            // Right sidebar (opt-in via IUvToolRightSidebar). The clamp + width
            // computation already happened at the top of OnGUI so we just
            // render at the resolved rightSideW here.
            if (rightSidebar != null)
            {
                DrawResizeHandle(new Rect(canvasRect.xMax, body.y, handleW, body.height), true, widths, true);
                GUILayout.BeginArea(rightRect);
                rightSideScroll = EditorGUILayout.BeginScrollView(rightSideScroll);
                using (UiHoldMeter.Part("right sidebar")) rightSidebar.OnDrawRightSidebar();
                EditorGUILayout.EndScrollView();
                GUILayout.EndArea();
            }

            // Progress strip sits at the very bottom of the window — it is a
            // status-bar-style row that doesn't displace the toolbar / sub-tabs
            // layout when the active state toggles. The reserved height is
            // unconditional so appearing / disappearing also doesn't shift.
            DrawProgressStrips();
        }

        // The strips at the bottom of the window, under whatever tab is shown.
        void DrawProgressStrips()
        {
            float height = ProgressStripsHeight;
            GUILayout.BeginArea(new Rect(0, position.height - height, position.width, height));
            DrawOwnWorkStrips();
            DrawProgressStrip();
            GUILayout.EndArea();
        }

        internal static float SplitterWidth(float width, bool right)
            => Mathf.Min(6f, Mathf.Max(0, width) / (right ? 2 : 1));

        internal static Vector3 ResolveColumnWidths(float width, float left, float right, bool hasRight)
        {
            float available = Mathf.Max(0, width - SplitterWidth(width, hasRight) * (hasRight ? 2 : 1));
            float minimum = hasRight ? 560f : 340f;
            if (available < minimum) {
                float scale = available / minimum;
                return new Vector3(220 * scale, 120 * scale, hasRight ? 220 * scale : 0);
            }
            left = Mathf.Clamp(left, 220, Mathf.Min(900, available - 120 - (hasRight ? 220 : 0)));
            right = hasRight ? Mathf.Clamp(right, 220, Mathf.Min(700, available - left - 120)) : 0;
            return new Vector3(left, available - left - right, right);
        }

        internal static Vector3 ResizeColumns(float width, Vector3 columns, float requested, bool right, bool hasRight)
        {
            float available = width - SplitterWidth(width, hasRight) * (hasRight ? 2 : 1);
            // Growing the right panel must also be able to shrink an overwide
            // left panel, rather than leaving the right splitter stuck at its minimum.
            float left = right ? Mathf.Min(columns.x, available - 120 - Mathf.Clamp(requested, 220, 700)) : requested;
            return ResolveColumnWidths(width, left, right ? requested : columns.z, hasRight);
        }

        void DrawResizeHandle(Rect r, bool right, Vector3 widths, bool hasRight)
        {
            EditorGUI.DrawRect(r, new Color(.13f, .13f, .13f));
            EditorGUIUtility.AddCursorRect(r, MouseCursor.ResizeHorizontal);
            int id = GUIUtility.GetControlID(right ? 0x4d5202 : 0x4d5201, FocusType.Passive);
            var e = Event.current;
            if (e.type == EventType.MouseDown && e.button == 0 && r.Contains(e.mousePosition)) {
                GUIUtility.hotControl = id;
                rightSideDragging = right; sideDragging = !right;
                resizeStartX = e.mousePosition.x; resizeStartWidth = right ? widths.z : widths.x;
                e.Use();
            }
            if (GUIUtility.hotControl != id) return;
            if (e.type == EventType.MouseDrag) {
                float requested = resizeStartWidth + (right ? -1 : 1) * (e.mousePosition.x - resizeStartX);
                var resolved = ResizeColumns(position.width, widths, requested, right, hasRight);
                sideW = resolved.x; if (hasRight) rightSideW = resolved.z;
                e.Use(); Repaint();
            }
            if (e.rawType == EventType.MouseUp) {
                GUIUtility.hotControl = 0; rightSideDragging = sideDragging = false; e.Use();
            }
        }

        void OnLostFocus()
        {
            SaveWindowSettings();
            if (sideDragging || rightSideDragging) GUIUtility.hotControl = 0;
            sideDragging = rightSideDragging = false;
        }

        void OnSceneGUI(SceneView sv)
        {
            using (UiHoldMeter.Measure("Mesh Lab Scene view", ActiveTool?.ToolName, Event.current?.type))
                ActiveTool?.OnSceneGUI(sv);
        }

        // ════════════════════════════════════════════════════════════
        //  Hub Toolbar (tool selector)
        // ══════��═══════════��═════════════════════════════════════════

        void DrawHubToolbar()
        {
            float height = EditorGUIUtility.singleLineHeight + 2;
            var bar = new Rect(0, 0, position.width, height);
            GUI.Box(bar, GUIContent.none, EditorStyles.toolbar);

            // Debug-only tabs (IUvToolDebugOnly) show with Show Debug UI on; when the
            // setting goes off while one is active, the hub falls back to the first tab.
            bool debug = DebugUi.Enabled;
            if (!debug && activeToolIndex >= 0 && activeToolIndex < tools.Count && tools[activeToolIndex] is IUvToolDebugOnly)
                SwitchTool(tools.FindIndex(t => !(t is IUvToolDebugOnly)));
            float brandWidth = position.width >= 1100 ? 220 : 0;
            float controlsWidth = 154 + brandWidth;
            float rowWidth = Mathf.Max(0, position.width - controlsWidth);
            DrawTabRow(rowWidth, height, debug);
            float x = rowWidth;
            if (brandWidth > 0) {
                GUI.Label(new Rect(x, 0, brandWidth, height), BuildWindowBrandText(), EditorStyles.miniLabel);
                x += brandWidth;
            }
            if (GUI.Button(new Rect(x, 0, 60, height), "Modules", EditorStyles.toolbarButton))
                SettingsService.OpenProjectSettings("Project/Mesh Lab");

            // ── Log level ──
            GUI.Label(new Rect(x + 62, 0, 24, height), "Log:", EditorStyles.miniLabel);
            var lvl = (UvtLog.Level)EditorGUI.EnumPopup(new Rect(x + 86, 0, 64, height), UvtLog.Current, EditorStyles.toolbarPopup);
            if (lvl != UvtLog.Current) UvtLog.Current = lvl;
        }

        // The tabs, in a row that scrolls when the window is too narrow for every one: the wheel over it moves it (either
        // axis), the active tab is brought into view when it or the row's width changes, and a menu at the row's end
        // lists every tab.
        void DrawTabRow(float rowWidth, float height, bool debug)
        {
            float contentWidth = MeasureTabs(debug, out float activeStart, out float activeWidth);
            bool overflows = HubTabBar.Overflows(contentWidth, rowWidth);
            float tabsWidth = overflows ? Mathf.Max(0, rowWidth - HubTabBar.MenuWidth) : rowWidth;
            if (shownTab != activeToolIndex || !Mathf.Approximately(shownTabsWidth, tabsWidth))
            {
                toolTabsScroll.x = HubTabBar.Reveal(toolTabsScroll.x, activeStart, activeWidth, contentWidth, tabsWidth);
                shownTab = activeToolIndex;
                shownTabsWidth = tabsWidth;
            }
            var e = Event.current;
            if (overflows && e.type == EventType.ScrollWheel && new Rect(0, 0, tabsWidth, height).Contains(e.mousePosition))
            {
                toolTabsScroll.x = HubTabBar.Wheel(toolTabsScroll.x, e.delta, contentWidth, tabsWidth);
                e.Use();
                Repaint();
            }
            toolTabsScroll.x = HubTabBar.Clamp(toolTabsScroll.x, contentWidth, tabsWidth);
            toolTabsScroll = GUI.BeginScrollView(new Rect(0, 0, tabsWidth, height), toolTabsScroll,
                new Rect(0, 0, contentWidth, height), false, false, GUIStyle.none, GUIStyle.none);
            float x = 0;
            for (int i = 0; i < tools.Count; i++)
            {
                if (!debug && tools[i] is IUvToolDebugOnly) continue;
                float width = TabWidth(tools[i]);
                DrawTab(i, new Rect(x, 0, width, height));
                x += width;
            }
            GUI.EndScrollView();
            if (overflows) DrawTabMenu(new Rect(tabsWidth, 0, HubTabBar.MenuWidth, height), debug);
        }

        // The width of every tab shown, and where the active one stands among them.
        float MeasureTabs(bool debug, out float activeStart, out float activeWidth)
        {
            float contentWidth = 0;
            activeStart = activeWidth = 0;
            for (int i = 0; i < tools.Count; i++)
            {
                if (!debug && tools[i] is IUvToolDebugOnly) continue;
                float width = TabWidth(tools[i]);
                if (i == activeToolIndex) { activeStart = contentWidth; activeWidth = width; }
                contentWidth += width;
            }
            return contentWidth;
        }

        void DrawTab(int index, Rect rect)
        {
            var bg = GUI.backgroundColor;
            bool selected = index == activeToolIndex;
            Color accent = UiTheme.TabAccent(tools[index].ToolId);
            float tint = EditorGUIUtility.isProSkin ? (selected ? .7f : .35f) : (selected ? .4f : .2f);
            GUI.backgroundColor = bg * Color.Lerp(Color.white, accent, tint);
            // A tab whose work is in flight says so wherever the user is: the work goes on behind the tab shown.
            var background = tools[index] as IUvToolBackground;
            bool working = background != null && background.Working;
            float fraction = working ? background.WorkProgress : 0f;
            var label = working ? new GUIContent(tools[index].ToolName, HubTabBar.ProgressTooltip(tools[index].ToolName, fraction)) : new GUIContent(tools[index].ToolName);
            if (GUI.Button(rect, label, EditorStyles.toolbarButton) && index != activeToolIndex)
            {
                // A hold of this event is the switch (the old tab let go, the new one opened and drawn): named after it.
                UiHoldMeter.Pressed("the " + tools[index].ToolName + " tab");
                SwitchTool(index);
            }
            GUI.backgroundColor = bg;
            if (selected) EditorGUI.DrawRect(new Rect(rect.x + 1, rect.yMax - 2, rect.width - 2, 2), accent);
            if (working && Event.current.type == EventType.Repaint) DrawTabProgress(rect, fraction);
        }

        // The done part of the button tinted over the bar; the tint pulses and a glint runs along the bar, so the
        // work is seen to be alive from any tab, also while its percentage stands still. Nothing repaints the row
        // for it: the window's OnInspectorUpdate already repaints it ten times a second.
        static void DrawTabProgress(Rect tab, float fraction)
        {
            double time = EditorApplication.timeSinceStartup;
            var track = HubTabBar.ProgressTrack(tab);
            EditorGUI.DrawRect(HubTabBar.ProgressWash(tab, fraction), UiTheme.TabProgressWash(HubTabBar.Pulse(time)));
            EditorGUI.DrawRect(track, fraction < 0f ? UiTheme.TabProgressUnknown : UiTheme.TabProgressTrack);
            if (fraction >= 0f) EditorGUI.DrawRect(HubTabBar.ProgressFill(track, fraction), UiTheme.TabProgress);
            EditorGUI.DrawRect(HubTabBar.ProgressGlint(track, time), UiTheme.TabProgressGlint);
        }

        // A tab's width by its name and the style's font, measured once: the row measures every tab on every event
        // of the window. A font of another size (the editor's text size changed) measures again.
        static readonly Dictionary<(string name, int size, int font), float> tabWidths = new Dictionary<(string, int, int), float>();

        static float TabWidth(IUvTool tool)
        {
            var style = EditorStyles.toolbarButton;
            var key = (tool.ToolName ?? "", style.fontSize, style.font ? style.font.GetInstanceID() : 0);
            if (!tabWidths.TryGetValue(key, out float width))
                tabWidths[key] = width = Mathf.Max(80, style.CalcSize(new GUIContent(key.Item1)).x);
            return width;
        }

        // Every tab by name, the active one ticked: what the row cannot show is one click away.
        void DrawTabMenu(Rect rect, bool debug)
        {
            if (!EditorGUI.DropdownButton(rect, AllTabsLabel, FocusType.Passive, EditorStyles.toolbarDropDown)) return;
            var menu = new GenericMenu();
            for (int i = 0; i < tools.Count; i++)
            {
                if (!debug && tools[i] is IUvToolDebugOnly) continue;
                int index = i;
                menu.AddItem(new GUIContent(tools[i].ToolName), i == activeToolIndex, () =>
                {
                    UiHoldMeter.Pressed("the " + tools[index].ToolName + " tab");
                    SwitchTool(index);
                });
            }
            menu.DropDown(rect);
        }

        // ════════════════════════════════════════════════════════════
        //  Inline progress strip — sits at the very bottom of the window
        //  (status-bar pattern). The full row width is reserved
        //  unconditionally so toggling the active state doesn't displace
        //  any layout above. When idle the strip blends into the chrome
        //  with no text or animation. When active it shows: bold primary
        //  (title · phase) on the left, optional detail right-aligned next
        //  to it, elapsed in its own column, and a properly sized Cancel
        //  button flush with the right edge.
        // ════════════════════════════════════════════════════════════
        const float kProgressStripHeight = 22f;

        // Every work in flight has its row in this one place, with its Cancel in the same spot: the job's strip, and
        // over it a row for each tab's own run (IUvToolOwnWork) that goes on beside it. Read on the layout event, so
        // the rows and the body over them agree within a frame.
        readonly List<(IUvTool tool, IUvToolOwnWork work)> ownWorkRows = new List<(IUvTool, IUvToolOwnWork)>();

        float ProgressStripsHeight
        {
            get
            {
                if (Event.current == null || Event.current.type == EventType.Layout) ReadOwnWorkRows();
                return kProgressStripHeight * OwnWorkStripRows(ownWorkRows.Count, UvProgress.IsActive);
            }
        }

        // The rows the strips take: one for each own run and one for a job in flight; an own run alone stands in the
        // place of the job's strip. Never less than the one row always kept.
        internal static int OwnWorkStripRows(int ownRuns, bool jobActive) => Mathf.Max(1, ownRuns + (jobActive ? 1 : 0));

        void ReadOwnWorkRows()
        {
            ownWorkRows.Clear();
            foreach (var tool in tools)
                if (tool is IUvToolOwnWork work && work.OwnWorkInFlight)
                    ownWorkRows.Add((tool, work));
        }

        void DrawOwnWorkStrips()
        {
            foreach (var (tool, work) in ownWorkRows)
            {
                var rect = GUILayoutUtility.GetRect(0, kProgressStripHeight, GUILayout.ExpandWidth(true), GUILayout.Height(kProgressStripHeight));
                DrawStripBackground(rect, true);
                string phase = work.OwnWorkPhase;
                DrawWorkRow(rect, string.IsNullOrEmpty(phase) ? tool.ToolName : tool.ToolName + " · " + phase, null, work.OwnWorkFraction, null,
                    true, work.OwnWorkStopping, work.StopOwnWork);
            }
        }

        // The strip's ground: as the toolbar, darker under work in flight, with a hairline over it.
        static void DrawStripBackground(Rect rect, bool active)
        {
            Color toolbarTint = EditorGUIUtility.isProSkin
                ? new Color(0.235f, 0.235f, 0.235f)
                : new Color(0.78f, 0.78f, 0.78f);
            Color activeTint = EditorGUIUtility.isProSkin
                ? new Color(0.16f, 0.16f, 0.16f)
                : new Color(0.70f, 0.70f, 0.70f);
            EditorGUI.DrawRect(rect, active ? activeTint : toolbarTint);
            var sep = new Rect(rect.x, rect.y, rect.width, 1);
            EditorGUI.DrawRect(sep, new Color(0, 0, 0, EditorGUIUtility.isProSkin ? 0.45f : 0.25f));
        }

        void DrawProgressStrip()
        {
            var snap = UvProgress.Current;

            // With a tab's own run in flight and no job, its row stands in the strip's place.
            if (!snap.active && ownWorkRows.Count > 0) return;
            var rect = GUILayoutUtility.GetRect(0, kProgressStripHeight,
                GUILayout.ExpandWidth(true), GUILayout.Height(kProgressStripHeight));
            DrawStripBackground(rect, snap.active);

            if (!snap.active)
            {
                // Idle — show last operation outcome if we have one.
                var last = UvProgress.Last;
                if (!last.valid) return;
                string symbol;
                Color symbolColor;
                switch (last.status)
                {
                    case UnityEditor.Progress.Status.Succeeded:
                        symbol = "✓"; symbolColor = new Color(0.5f, 0.95f, 0.55f); break;
                    case UnityEditor.Progress.Status.Canceled:
                        symbol = "✗"; symbolColor = new Color(1f, 0.75f, 0.30f); break;
                    case UnityEditor.Progress.Status.Failed:
                        symbol = "✗"; symbolColor = new Color(0.95f, 0.45f, 0.45f); break;
                    default:
                        symbol = "·"; symbolColor = new Color(0.75f, 0.75f, 0.75f); break;
                }
                var symRect = new Rect(rect.x + 8f, rect.y, 14f, rect.height);
                var symStyle = new GUIStyle(EditorStyles.miniBoldLabel)
                {
                    alignment = TextAnchor.MiddleLeft,
                    normal = { textColor = symbolColor },
                };
                GUI.Label(symRect, symbol, symStyle);
                var idleStyle = new GUIStyle(EditorStyles.miniLabel)
                {
                    alignment = TextAnchor.MiddleLeft,
                    normal = { textColor = new Color(0.75f, 0.75f, 0.75f) },
                };
                var idleTextRect = new Rect(rect.x + 26f, rect.y,
                                            rect.width - 32f, rect.height);
                string idleText = $"{last.title}  ·  {last.duration:0.0}s";
                GUI.Label(idleTextRect, idleText, idleStyle);
                return;
            }

            // Compose primary (title · phase) and optional detail. Drop
            // detail when it duplicates the phase verbatim.
            string primary = snap.title ?? string.Empty;
            if (!string.IsNullOrEmpty(snap.phase))
            {
                if (!string.IsNullOrEmpty(primary)) primary += " · ";
                primary += snap.phase;
            }
            string detail = snap.detail;
            if (!string.IsNullOrEmpty(detail) && !string.IsNullOrEmpty(snap.phase)
                && detail.StartsWith(snap.phase, System.StringComparison.Ordinal))
                detail = null;
            DrawWorkRow(rect, primary, detail, snap.fraction, $"{snap.Elapsed:0.0}s", snap.cancelable, snap.cancelRequested, UvProgress.RequestCancel);
            // An unknown fraction is a band that moves: keep it moving.
            if (snap.fraction < 0f) Repaint();
        }

        // Work in flight as a row of the strip, a job's and a tab's own run alike: the fill, what runs and where
        // it is, the time it took so far, and Cancel in its slot at the right edge.
        static void DrawWorkRow(Rect rect, string primary, string detail, float fraction, string elapsed, bool cancelable, bool cancelRequested, Action cancel)
        {
            // Fill — determinate fraction or animated marquee for indeterminate.
            var innerRect = new Rect(rect.x, rect.y + 1, rect.width, rect.height - 1);
            float frac = fraction;
            Color fillColor = cancelRequested
                ? new Color(0.95f, 0.55f, 0.20f, 0.50f)
                : new Color(0.30f, 0.60f, 0.95f, 0.50f);
            if (frac >= 0f)
            {
                var fill = innerRect;
                fill.width *= Mathf.Clamp01(frac);
                EditorGUI.DrawRect(fill, fillColor);
            }
            else
            {
                // Marquee — band sweeps left→right, eased so the edges of
                // the band slide off-screen rather than snapping at the rim.
                double cycle = (EditorApplication.timeSinceStartup * 0.55) % 1.0;
                float t = (float)cycle;
                float bandW = innerRect.width * 0.22f;
                float x = innerRect.x + (innerRect.width + bandW) * t - bandW;
                var fill = new Rect(x, innerRect.y, bandW, innerRect.height);
                fillColor.a = 0.38f;
                EditorGUI.DrawRect(fill, fillColor);
            }

            // Column geometry. Cancel button gets its own slot pinned to the
            // right edge; elapsed sits to its left; primary/detail share the
            // remaining width with detail right-aligned.
            const float kBtnW = 60f;
            const float kBtnPad = 6f;
            const float kElapsedW = 44f;
            const float kColGap = 8f;
            bool showCancel = cancelable || cancelRequested;
            float rightReserve = showCancel ? (kBtnW + kBtnPad) : kBtnPad;

            var elapsedRect = new Rect(rect.xMax - rightReserve - kElapsedW, rect.y,
                                       kElapsedW, rect.height);
            float primaryRight = elapsedRect.x - kColGap;
            var primaryRect = new Rect(rect.x + 8f, rect.y,
                                       primaryRight - (rect.x + 8f), rect.height);

            var primaryStyle = new GUIStyle(EditorStyles.miniBoldLabel)
            {
                alignment = TextAnchor.MiddleLeft,
                normal = { textColor = Color.white },
            };
            var detailStyle = new GUIStyle(EditorStyles.miniLabel)
            {
                alignment = TextAnchor.MiddleRight,
                normal = { textColor = new Color(0.85f, 0.85f, 0.85f) },
            };
            var elapsedStyle = new GUIStyle(EditorStyles.miniLabel)
            {
                alignment = TextAnchor.MiddleRight,
                normal = { textColor = new Color(0.75f, 0.85f, 1f) },
            };

            if (!string.IsNullOrEmpty(detail))
                GUI.Label(primaryRect, detail, detailStyle);
            GUI.Label(primaryRect, primary, primaryStyle);
            if (!string.IsNullOrEmpty(elapsed)) GUI.Label(elapsedRect, elapsed, elapsedStyle);

            // Cancel control — vertically centred against the strip and
            // sized to the strip's height (minus 4px breathing room) so it
            // sits cleanly inside the row instead of overflowing.
            if (cancelable && !cancelRequested)
            {
                float btnH = rect.height - 4f;
                var btnRect = new Rect(rect.xMax - kBtnW - kBtnPad,
                                       rect.y + (rect.height - btnH) * 0.5f,
                                       kBtnW, btnH);
                if (GUI.Button(btnRect, "Cancel", EditorStyles.miniButton))
                    cancel();
            }
            else if (cancelRequested)
            {
                var labelRect2 = new Rect(rect.xMax - kBtnW - kBtnPad, rect.y,
                                          kBtnW, rect.height);
                var cancelStyle = new GUIStyle(EditorStyles.miniLabel)
                {
                    normal = { textColor = new Color(1f, 0.7f, 0.2f) },
                    alignment = TextAnchor.MiddleCenter,
                    fontStyle = FontStyle.Italic,
                };
                GUI.Label(labelRect2, "cancelling…", cancelStyle);
            }
        }

        string BuildWindowBrandText()
        {
            string text = WindowBrand + " v" + Uv2DataAsset.ToolVersionStr;
            if (!string.IsNullOrEmpty(windowDebugTag))
                text += " [" + windowDebugTag + "]";
            return text;
        }

        static string BuildWindowDebugTag()
        {
            try
            {
                var package = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(UvToolHub).Assembly);
                string resolvedPath = package?.resolvedPath;
                if (string.IsNullOrEmpty(resolvedPath))
                    return null;

                string leaf = Path.GetFileName(resolvedPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                int atIndex = leaf.LastIndexOf('@');
                if (atIndex >= 0 && atIndex < leaf.Length - 1)
                {
                    string revision = leaf.Substring(atIndex + 1);
                    if (!string.IsNullOrEmpty(revision))
                        return revision.Length > 8 ? revision.Substring(0, 8) : revision;
                }

                return package?.version;
            }
            catch
            {
                return null;
            }
        }

        // ════════════════════════════════════════════════════════════
        //  Canvas Toolbar (LOD, UV channel, spot, zoom, etc.)
        // ���═══════════════��═════════════════════════════════════════��═

        void DrawCanvasToolbar()
        {
            EditorGUILayout.BeginHorizontal(EditorStyles.toolbar);
            DrawLodButtons();
            DrawUvCanvasToolbarBody();
        }

        // The LOD row shared by the UV and 3D canvas toolbars.
        void DrawLodButtons()
        {
            // ── LOD buttons ──
            if (ctx.LodCount > 0)
            {
                for (int i = 0; i < ctx.LodCount; i++)
                {
                    string label = i == ctx.SourceLodIndex ? "LOD" + i + "(S)" : "LOD" + i;
                    var bg = GUI.backgroundColor;
                    if (ctx.PreviewLod == i) GUI.backgroundColor = new Color(.35f, .65f, 1f);
                    else GUI.backgroundColor = new Color(.75f, .85f, .95f);
                    if (GUILayout.Button(label, EditorStyles.toolbarButton, GUILayout.Width(58)))
                        SetPreviewLod(i);
                    GUI.backgroundColor = bg;
                }

                GUILayout.Space(8);
                var sep = GUILayoutUtility.GetRect(1, 18, GUILayout.Width(1));
                EditorGUI.DrawRect(sep, new Color(.5f, .5f, .5f, .6f));
                GUILayout.Space(4);

                // ── LOD tri count ──
                long lodTris = LodTriangles();
                var triStyle = new GUIStyle(EditorStyles.toolbarButton) {
                    normal = { textColor = new Color(.3f, 1f, .5f) },
                    fontStyle = FontStyle.Bold,
                    alignment = TextAnchor.MiddleCenter
                };
                GUILayout.Label("▲ " + lodTris.ToString("N0"), triStyle, GUILayout.Width(72));
                GUILayout.Space(4);
            }
        }

        void DrawUvCanvasToolbarBody()
        {
            DrawUvChannelToggle();
            DrawSpotControls();

            // ── Zoom + Fit ──
            if (canvas3D || UseGeometry2D) {
                viewport.Lit = GUILayout.Toggle(viewport.Lit, "Lit", EditorStyles.toolbarButton, GUILayout.Width(30));
                viewport.ShowGrid = GUILayout.Toggle(viewport.ShowGrid,
                    new GUIContent(canvas3D ? "Floor" : "Grid", "Show or hide the reference grid in the preview."),
                    EditorStyles.toolbarButton, GUILayout.Width(40));
                if (canvas3D)
                    viewport.Up = (MeshViewport3D.UpAxis)EditorGUILayout.Popup((int)viewport.Up, UpAxisLabels,
                        EditorStyles.toolbarPopup, GUILayout.Width(60));
                if (GUILayout.Button("Frame", EditorStyles.toolbarButton, GUILayout.Width(44))) viewport.FrameContent();
            }
            else {
                canvas.Zoom = EditorGUILayout.Slider(canvas.Zoom, .01f, 20f, GUILayout.Width(90));
                if (GUILayout.Button("Fit", EditorStyles.toolbarButton, GUILayout.Width(28))) canvas.FitToUvBounds(ctx);
            }

            DrawToolbarTail();
        }

        static readonly GUIContent[] UpAxisLabels = {
            new GUIContent("X Up", "Use X as vertical for the perspective camera and floor."),
            new GUIContent("Y Up", "Use Y as vertical for the perspective camera and floor (Unity convention)."),
            new GUIContent("Z Up", "Use Z as vertical for the perspective camera and floor (3ds Max convention).")
        };

        long lodTrianglesKey = long.MinValue, lodTriangles;

        /// <summary>The triangles of the previewed LOD's meshes, counted again only when its meshes, the LOD or the
        /// context's version change: counted on every event, a level root's 18,493 meshes took a toolbar 30 ms.</summary>
        long LodTriangles()
        {
            var entries = ctx.ForLod(ctx.PreviewLod);
            long key;
            unchecked {
                key = ((long)ctx.PreviewCacheVersion * 31 + ctx.PreviewLod) * 31 + entries.Count;
                foreach (var e in entries) {
                    Mesh m = e.repackedMesh ?? e.originalMesh ?? e.fbxMesh;
                    key = key * 31 + (ReferenceEquals(m, null) ? 0 : m.GetInstanceID());
                }
            }
            if (key == lodTrianglesKey) return lodTriangles;
            // A mesh's count is kept while the context's version stands, so a new selection counts only its new meshes.
            if (meshTrianglesVersion != ctx.PreviewCacheVersion) { meshTriangles.Clear(); meshTrianglesVersion = ctx.PreviewCacheVersion; }
            long triangles = 0;
            foreach (var e in entries)
            {
                Mesh m = e.repackedMesh ?? e.originalMesh ?? e.fbxMesh;
                if (m == null) continue;
                int id = m.GetInstanceID();
                if (!meshTriangles.TryGetValue(id, out long count)) meshTriangles[id] = count = MeshInspection.TriangleCount(m);
                triangles += count;
            }
            if (meshTriangles.Count > 4 * entries.Count + 1024) meshTriangles.Clear();
            lodTrianglesKey = key; lodTriangles = triangles;
            return triangles;
        }

        readonly Dictionary<int, long> meshTriangles = new Dictionary<int, long>();
        int meshTrianglesVersion = int.MinValue;

        void DrawUvChannelToggle()
        {
            // ── UV channel toggle ──
            {
                var bg = GUI.backgroundColor;
                for (int ch = 0; ch < 8; ch++)
                {
                    if (!canvas.HasPreviewChannel(ctx, ch)) continue;
                    bool active = ctx.PreviewUvChannel == ch;
                    GUI.backgroundColor = active ? new Color(.4f, .55f, 1f) : new Color(.65f, .65f, .7f);
                    string lbl = "UV" + ch;
                    if (GUILayout.Button(lbl, EditorStyles.toolbarButton, GUILayout.Width(34)))
                    {
                        if (!active) OnPreviewChannelChanged(ch);
                    }
                }
                GUI.backgroundColor = bg;
            }

            GUILayout.Space(6);
        }

        void DrawSpotControls()
        {
            // ── Spot / Lock / Clear ──
            bool spotNext = GUILayout.Toggle(canvas.SpotMode, "Spot", EditorStyles.toolbarButton, GUILayout.Width(52));
            if (spotNext != canvas.SpotMode)
            {
                canvas.SpotMode = spotNext;
                if (!canvas.SpotMode) canvas.ClearHoverState();
                SceneView.RepaintAll();
            }
            bool lockNext = GUILayout.Toggle(canvas.LockSelection, "Lock", EditorStyles.toolbarButton, GUILayout.Width(40));
            if (lockNext != canvas.LockSelection) canvas.SetSelectionLock(lockNext);
            using (new EditorGUI.DisabledScope(!canvas.HasSelectedShell))
            {
                if (GUILayout.Button("Clear", EditorStyles.toolbarButton, GUILayout.Width(42)))
                {
                    canvas.ClearSpotSelection();
                }
            }

            GUILayout.Space(6);
        }

        void DrawToolbarTail()
        {
            // ── Tool extra toolbar ──
            ActiveTool?.OnDrawToolbarExtra();

            // ── Right side ──
            GUILayout.FlexibleSpace();

            // ── Reset UV2 for selected model ──
            if (selectedSidecarPath != null)
            {
                var bg3 = GUI.backgroundColor;
                GUI.backgroundColor = new Color(.95f, .35f, .3f);
                if (GUILayout.Button("Reset UV2: " + selectedResetLabel, EditorStyles.toolbarButton))
                    ResetSelectedUv2();
                GUI.backgroundColor = bg3;
                GUILayout.Space(6);
            }

            EditorGUILayout.EndHorizontal();
        }

        // ════════════════════════════════════════════════════════════
        //  3D canvas (shared viewport)
        // ════════════════════════════════════════════════════════════

        // ── In-canvas controls: a segmented pill (dark track, accent on the active
        //    segment). Input is taken BEFORE the canvas or viewport consumes the event,
        //    the visual is painted AFTER their blit, so both halves read the same rect. ──

        static readonly Color SegmentTrack = new Color(0.10f, 0.11f, 0.13f, 0.92f);
        static readonly Color SegmentAccent = new Color(0.96f, 0.52f, 0.14f, 1f);
        static readonly Color SegmentText = new Color(0.82f, 0.84f, 0.88f, 1f);
        static readonly Color SegmentTextActive = new Color(0.12f, 0.10f, 0.08f, 1f);

        static int SegmentHit(Rect rect, int count, Vector2 mouse)
        {
            if (count <= 0 || !rect.Contains(mouse)) return -1;
            return Mathf.Clamp((int)((mouse.x - rect.x) / rect.width * count), 0, count - 1);
        }

        static void DrawSegmented(Rect rect, string[] labels, int active, bool mini = false)
        {
            if (Event.current.type != EventType.Repaint) return;
            EditorGUI.DrawRect(rect, SegmentTrack);
            float w = rect.width / labels.Length;
            var style = new GUIStyle(mini ? EditorStyles.miniLabel : EditorStyles.label) { alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold };
            for (int i = 0; i < labels.Length; i++)
            {
                var cell = new Rect(rect.x + i * w, rect.y, w, rect.height);
                if (i == active) EditorGUI.DrawRect(new Rect(cell.x + 2, cell.y + 2, cell.width - 4, cell.height - 4), SegmentAccent);
                style.normal.textColor = i == active ? SegmentTextActive : SegmentText;
                GUI.Label(cell, labels[i], style);
            }
            var outline = new Color(0f, 0f, 0f, 0.5f);
            EditorGUI.DrawRect(new Rect(rect.x, rect.y, rect.width, 1), outline);
            EditorGUI.DrawRect(new Rect(rect.x, rect.yMax - 1, rect.width, 1), outline);
        }

        /// <summary>The UV | 3D switch, floating at the bottom centre of the canvas.</summary>
        static Rect CanvasModeSwitchRect(Rect canvasRect) => new Rect(canvasRect.center.x - 90f, canvasRect.yMax - 32f, 180f, 24f);
        static bool CanvasModeSwitchFits(Rect canvasRect) => canvasRect.width >= 200f && canvasRect.height >= 60f;
        static readonly string[] CanvasModeLabels = { "UV", "3D" };

        void HandleCanvasModeSwitchInput(Rect canvasRect)
        {
            if (!CanvasModeSwitchFits(canvasRect)) return;
            var e = Event.current;
            if (e.type != EventType.MouseDown || e.button != 0) return;
            int hit = SegmentHit(CanvasModeSwitchRect(canvasRect), 2, e.mousePosition);
            if (hit < 0) return;
            SetCanvas3D(hit == 1);
            e.Use();
        }

        // Tab over the canvas flips the view, unless a text field has the keyboard.
        void HandleCanvasModeKey(Rect canvasRect)
        {
            var e = Event.current;
            if (e.type != EventType.KeyDown || e.keyCode != KeyCode.Tab || GUIUtility.keyboardControl != 0) return;
            if (!canvasRect.Contains(e.mousePosition)) return;
            SetCanvas3D(!canvas3D);
            e.Use();
        }

        void DrawCanvasModeSwitch(Rect canvasRect)
        {
            if (!CanvasModeSwitchFits(canvasRect)) return;
            var rect = CanvasModeSwitchRect(canvasRect);
            DrawSegmented(rect, CanvasModeLabels, canvas3D ? 1 : 0);
            if (Event.current.type == EventType.Repaint)
                GUI.Label(new Rect(rect.xMax + 6, rect.y + 4, 60, 16), "Tab", new GUIStyle(EditorStyles.miniLabel) { normal = { textColor = new Color(0.6f, 0.62f, 0.66f) } });
        }

        // With no mesh shown (every mesh unticked) the canvas stays the UV canvas: its toolbars keep their rows, so the
        // window does not jump as meshes are ticked and unticked.
        bool UseGeometry2D => planarProjection > 0 || viewportItems.Count > 0 && (!canvas.HasPreviewChannel(ctx, ctx.PreviewUvChannel) ||
            viewportItems.Any(item => item.mesh && !inspection.OnlyTriangles(item.mesh)));

        void DrawInspectionToolbar()
        {
            EditorGUILayout.BeginHorizontal(EditorStyles.toolbar);
            // Offer only the shading modes the shown meshes actually have data for; the
            // active mode stays listed (and visibly unsupported) instead of vanishing.
            var modes = new List<MeshViewport3D.Shading>();
            var names = new List<string>(MeshViewport3D.ShadingNames.Length);
            // Each mesh's modes are looked up once, and counted for every mode from that one lookup.
            var presentOf = new int[MeshViewport3D.ShadingNames.Length];
            foreach (var item in viewportItems) {
                int mask = inspection.ModeMask(item.mesh);
                for (int mode = 0; mode < presentOf.Length; ++mode)
                    if ((mask & (1 << mode)) != 0) ++presentOf[mode];
            }
            for (int mode = 0; mode < MeshViewport3D.ShadingNames.Length; ++mode) {
                var shading = (MeshViewport3D.Shading)mode;
                int present = presentOf[mode];
                if (present == 0 && shading != viewport.Mode) continue;
                string label = MeshViewport3D.ShadingNames[mode];
                // The (n/m) count marks partial support across several meshes; the
                // active-but-unsupported mode gets its own marker instead.
                if (viewportItems.Count > 1 && present > 0 && present < viewportItems.Count) label += $" ({present}/{viewportItems.Count})";
                else if (present == 0 && viewportItems.Count > 0) label += " (no data)";
                modes.Add(shading); names.Add(label);
            }
            int selected = Mathf.Max(0, modes.IndexOf(viewport.Mode));
            var next = modes[EditorGUILayout.Popup(selected, names.ToArray(), EditorStyles.toolbarPopup, GUILayout.Width(150))];
            if (next != viewport.Mode) {
                viewport.Mode = next;
                CollectViewportItems();
                if (next >= MeshViewport3D.Shading.UV0 && next <= MeshViewport3D.Shading.UV7 && canvas.HasPreviewChannel(ctx, next - MeshViewport3D.Shading.UV0))
                    OnPreviewChannelChanged(next - MeshViewport3D.Shading.UV0);
                Repaint();
            }
            inspectMesh = GUILayout.Toggle(inspectMesh, "Inspect", EditorStyles.toolbarButton, GUILayout.Width(55));
            DrawUvQualityButton();
            if (!canvas3D) planarProjection = EditorGUILayout.Popup(planarProjection, new[] { "UV layout", "XY", "XZ", "YZ" }, EditorStyles.toolbarPopup, GUILayout.Width(85));
            if (UseGeometry2D && !canvas3D && planarProjection == 0)
                GUILayout.Label("UV layout unavailable · XY geometry", EditorStyles.miniLabel);
            else if (!canvas3D && planarProjection == 0) {
                int mapped = presentOf[(int)MeshViewport3D.Shading.UV0 + Mathf.Clamp(ctx.PreviewUvChannel, 0, 7)];
                if (mapped < viewportItems.Count) GUILayout.Label($"UV{ctx.PreviewUvChannel}: {mapped}/{viewportItems.Count} meshes", EditorStyles.miniLabel);
            }
            GUILayout.FlexibleSpace();
            EditorGUILayout.EndHorizontal();
            if (canvas3D || UseGeometry2D) topologyPreview.Toolbar(viewportItems, viewport);
            DrawUvQualityPanel();
            if (!inspectMesh || viewportItems.Count == 0) return;
            EditorGUILayout.BeginHorizontal(EditorStyles.toolbar);
            inspectedItem = Mathf.Clamp(inspectedItem, 0, viewportItems.Count - 1);
            if (viewportItems.Count > 1) {
                var meshes = viewportItems.Select(item => item.mesh.name).ToArray();
                inspectedItem = EditorGUILayout.Popup(inspectedItem, meshes, EditorStyles.toolbarPopup);
            }
            else
                GUILayout.Label(viewportItems[inspectedItem].mesh.name, EditorStyles.miniBoldLabel);
            EditorGUILayout.EndHorizontal();
            var mesh = viewportItems[inspectedItem].mesh;
            inspectionScroll = EditorGUILayout.BeginScrollView(inspectionScroll, GUILayout.Height(145));
            string text = inspection.Report(mesh);
            EditorGUILayout.SelectableLabel(text, EditorStyles.miniLabel, GUILayout.Height(Mathf.Max(140, text.Count(c => c == '\n') * 15 + 20)));
            EditorGUILayout.EndScrollView();
            EditorGUILayout.LabelField("Ctrl+click a surface to inspect that mesh. Values are in mesh local space.", EditorStyles.miniLabel);
        }

        void SetCanvas3D(bool on)
        {
            if (canvas3D == on) return;
            canvas3D = on;
            EditorPrefs.SetBool(Canvas3DPref, on);
            viewportSpotPointerValid = false; selectViewportSpotWhenReady = false;
            canvas.ForgetUvSpotPointer();
            // Hover belongs to the view it was picked in; selection carries over.
            canvas.HasHoveredShell = false; canvas.HoveredShellDebug = null; canvas.HoverHitValid = false;
            Repaint(); SceneView.RepaintAll();
        }

        /// <summary>Content for the 3D canvas: the active tool's, or the context's preview
        /// LOD meshes with their scene materials (the same meshes the UV canvas shows).</summary>
        // The placements of a collection's transforms, each read once (cleared at the start of every collection).
        readonly Dictionary<Transform, Matrix4x4?> placements = new Dictionary<Transform, Matrix4x4?>();

        List<MeshViewport3D.Item> CollectViewportItems()
        {
            // Recollect from canonical entries, never from the output list that this
            // method clears. Preview changes can require two collections in one frame.
            canvas.EntriesOverride = toolOwnsUvContent ? uvContentEntries : null;
            viewportItems.Clear(); viewportEntries.Clear();
            canvas.DisplayMeshes.Clear();
            canvas.DisplayMaterials.Clear();
            if (ActiveTool is IUvTool3D tool3D && tool3D.Get3DContent(viewportItems))
            {
                viewportItems.RemoveAll(item => !item.mesh);
                // A tool item showing the same mesh as one of the tool's UV entries gets
                // that entry, so the UV layer (fill, island borders) and spot picking work
                // on it in 3D exactly as on a context mesh; other items only get the wire.
                // The entries by the mesh they show, the first one for a mesh: thousands of items each asked of
                // every entry took seconds a frame on a level's root.
                var entryOfMesh = new Dictionary<Mesh, MeshEntry>();
                foreach (var e in canvas.Entries(ctx))
                {
                    var shown = ctx.DMesh(e);
                    if (shown != null && !entryOfMesh.ContainsKey(shown)) entryOfMesh.Add(shown, e);
                }
                foreach (var item in viewportItems)
                    viewportEntries.Add(item.mesh != null && entryOfMesh.TryGetValue(item.mesh, out var match) ? match : null);
                PrepareInspectionEntries();
                canvas.EntriesOverride = viewportEntries;
                return viewportItems;
            }
            viewportItems.Clear();
            List<string> groupKeys = canvas.EntriesOverride == null && ctx.IsolatedMeshGroup >= 0 ? ctx.BuildGroupKeys(ctx.PreviewLod) : null;
            var previewRoot = ctx.PreviewRoot;
            placements.Clear();
            foreach (var e in canvas.Entries(ctx))
            {
                if (groupKeys != null && ctx.IsolatedMeshGroup < groupKeys.Count)
                {
                    string key = e.meshGroupKey ?? (e.renderer != null ? e.renderer.name : null);
                    if (key != groupKeys[ctx.IsolatedMeshGroup]) continue;
                }
                Mesh mesh = ctx.DMesh(e);
                if (mesh == null) continue;
                var matrix = PreviewSpace.LocalToRoot(e.renderer ? e.renderer.transform : null, previewRoot, placements);
                // Surface retains the active Checker/Lightmap scene preview; channel
                // inspection samples the authored material beneath it. Avoid resolving
                // authored materials only to discard them for ordinary Surface draws:
                // without an active override that lookup scans all MeshLab windows.
                Material[] materials = null;
                if (e.renderer != null) materials = MeshViewport3D.IsMaterialMode(viewport.Mode)
                    ? OriginalPreviewMaterials(e.renderer) : e.renderer.sharedMaterials;
                viewportItems.Add(new MeshViewport3D.Item(mesh, matrix, materials));

                viewportEntries.Add(e);
            }
            placements.Clear();
            PrepareInspectionEntries();
            canvas.EntriesOverride = viewportEntries;
            return viewportItems;
        }

        bool toolOwnsUvContent;

        // The canvas entries for this frame: a tool's own UV canvas content (the Remesh &
        // Bake result) or the preview LOD's renderers; resolved every frame so it follows
        // the tool's stages, tab switches and the LOD row. A LOD switch lands here on the
        // frame after the click, once the list holds the renderers now shown: the channel
        // the user picked comes back when the new LOD has it, and the active 3D preview
        // moves to those renderers (applied from the click itself it would land on the
        // previous LOD's, which ForceLOD just hid).
        void CollectCanvasEntries()
        {
            uvContentEntries.Clear();
            toolOwnsUvContent = ActiveTool is IUvToolUvContent uvContent && uvContent.GetUvContent(uvContentEntries);
            canvas.EntriesOverride = toolOwnsUvContent ? uvContentEntries : null;
            bool dataChanged = previewCacheVersion != ctx.PreviewCacheVersion;
            KeepModelMeshes();
            if (reapplyPreview || dataChanged) using (UiHoldMeter.Part("preferred UV channel")) RestorePreferredChannel();
            using (UiHoldMeter.Part("viewport items")) CollectViewportItems();
            canvas.EntriesOverride = viewportEntries;
            int contentKey;
            using (UiHoldMeter.Part("content key")) contentKey = PreviewContentKey();
            bool contentChanged = uvContentKey != contentKey;
            if (contentChanged || dataChanged) {
                int channel = ctx.PreviewUvChannel;
                RestorePreferredChannel();
                if (channel != ctx.PreviewUvChannel) CollectViewportItems();
                canvas.ClearHoverState(); canvas.ForgetPreviewChannels();
                // Another LOD of the same model (or one of its meshes alone) keeps what was read and built of every
                // mesh: those caches are by mesh and the model's meshes stand as they were (a change of them moves
                // the context's version). Dropped, a switch read and built the LOD again in its draw, and again on
                // the way back.
                if (dataChanged || !ShowsOnlyModelEntries())
                    using (UiHoldMeter.Part("preview caches dropped")) {
                        canvas.ClearFrameCaches();
                        InvalidateViewportCaches(false);
                    }
                else {
                    viewportSpotPointerValid = false; selectViewportSpotWhenReady = false; uvQualityHasKey = false;
                    // The UV layer's textures in Lightmap mode show the lightmap, which its key does not hold: a change
                    // of a renderer's lightmap or of its texture (in the content key) draws them again.
                    if (canvas.CurrentPreviewMode == UvCanvasView.PreviewMode.Lightmap) uvLayer?.Invalidate();
                }
            }
            bool channelSwitched = canvas.EnsurePreviewChannel(ctx);
            var mode = canvas.CurrentPreviewMode;
            bool applied = false;
            if (!suspendedPreviewMode.HasValue && mode != UvCanvasView.PreviewMode.Off
                && (reapplyPreview || contentChanged || dataChanged || channelSwitched)) {
                using (UiHoldMeter.Part("3D preview " + mode)) ApplyPreviewMode(mode);
                // Shell/lightmap overrides replace and release materials. Collect their
                // new references before this frame renders, rather than one frame later.
                CollectViewportItems();
                applied = true;
            }
            // With nothing changed since it was taken, the key stands: a second pass over a level's entries is not needed.
            uvContentKey = contentChanged || dataChanged || channelSwitched || applied ? PreviewContentKey() : contentKey;
            previewCacheVersion = ctx.PreviewCacheVersion;
            reapplyPreview = false;
        }

        // The model's entries and meshes as last kept (KeepModelMeshes), by the context's version and entry count.
        readonly HashSet<MeshEntry> modelEntries = new HashSet<MeshEntry>();
        long modelEntriesKey = long.MinValue;
        // Whether every mesh of the model keeps its readable copy: past MeshInspection's limits a LOD switch prunes
        // the copies of the LOD left, and the caches read from them go with them.
        bool modelMeshesKept;

        // The readable copies of the model's meshes, every LOD, are kept and made ahead (MeshInspection.Keep): a LOD
        // switch finds them made instead of copying the LOD in its draw. Taken again when the model's meshes change.
        void KeepModelMeshes()
        {
            long key = ((long)ctx.PreviewCacheVersion << 32) ^ (uint)ctx.MeshEntries.Count;
            if (key == modelEntriesKey) return;
            modelEntriesKey = key;
            modelEntries.Clear();
            var meshes = new List<Mesh>(ctx.MeshEntries.Count);
            foreach (var entry in ctx.MeshEntries)
            {
                if (entry == null) continue;
                modelEntries.Add(entry);
                // Every mesh the entry may show (the channel picks one: UV1 a working copy, UV0 the model's own), so
                // a switch of the channel copies nothing it had either.
                if (entry.originalMesh) meshes.Add(entry.originalMesh);
                if (entry.repackedMesh) meshes.Add(entry.repackedMesh);
                if (entry.transferredMesh) meshes.Add(entry.transferredMesh);
            }
            modelMeshesKept = inspection.Keep(meshes);
        }

        // Every item shown is one of the model's entries (no tool content, no proxy of a mesh the model does not hold),
        // and the model's meshes keep their copies, so the caches read from them stay valid.
        bool ShowsOnlyModelEntries()
        {
            if (toolOwnsUvContent || !modelMeshesKept) return false;
            foreach (var entry in viewportEntries)
                if (entry == null || !modelEntries.Contains(entry)) return false;
            return true;
        }

        int PreviewContentKey()
        {
            int key = toolOwnsUvContent ? 1 : 0;
            var lightmaps = canvas.CurrentPreviewMode == UvCanvasView.PreviewMode.Lightmap ? LightmapSettings.lightmaps : null;
            unchecked {
                key = (key * 31 + ctx.SourceLodIndex) * 31 + ctx.PreviewUvChannel;
                foreach (var entry in viewportEntries) {
                    var mesh = canvas.DisplayMesh(ctx, entry);
                    key = (key * 31 + (mesh ? mesh.GetInstanceID() : 0)) * 31 + (entry?.GetHashCode() ?? 0);
                    if (lightmaps != null && entry?.renderer != null) key = AddLightmapContentKey(key, entry.renderer, lightmaps);
                }
            }
            return key;
        }

        static int AddLightmapContentKey(int key, Renderer renderer, LightmapData[] lightmaps)
        {
            unchecked {
                int index = renderer.lightmapIndex;
                key = (key * 31 + index) * 31 + renderer.lightmapScaleOffset.GetHashCode();
                var texture = index >= 0 && index < lightmaps.Length ? lightmaps[index]?.lightmapColor : null;
                key = key * 31 + (texture ? texture.GetInstanceID() : 0);
                if (texture) key = key * 31 + (int)texture.updateCount;
                return key;
            }
        }

        // Back to the channel the user picked when the entries now shown carry it. Judged
        // on the mesh the context displays AT that channel — a repacked or transferred
        // mesh holds the UV1 its original lacks — and before this frame's items are
        // collected, so they are collected from that mesh.
        void RestorePreferredChannel()
        {
            if (ctx.PreviewUvChannel == preferredUvChannel) return;
            int fallback = ctx.PreviewUvChannel;
            ctx.PreviewUvChannel = preferredUvChannel;
            foreach (var entry in canvas.Entries(ctx))
            {
                var mesh = entry != null ? ctx.DMesh(entry) : null;
                if (mesh != null && canvas.RdUvCached(mesh, preferredUvChannel) != null) { canvas.ClearHoverState(); return; }
            }
            ctx.PreviewUvChannel = fallback;
        }

        void PrepareInspectionEntries()
        {
            var active = new HashSet<(int, int)>();
            for (int i = 0; i < viewportItems.Count; ++i) {
                var item = viewportItems[i]; var entry = viewportEntries[i];
                if (!item.mesh) continue;
                viewportEntries[i] = PrepareInspectionEntry(item, entry, active, out var readable);
                canvas.DisplayMaterials[viewportEntries[i]] = item.materials;
                item.mesh = readable; viewportItems[i] = item;
            }
            foreach (var key in inspectionEntries.Keys.Where(key => !active.Contains(key)).ToArray()) inspectionEntries.Remove(key);
            inspection.Prune(viewportItems);
        }

        MeshEntry PrepareInspectionEntry(MeshViewport3D.Item item, MeshEntry entry, HashSet<(int, int)> active, out Mesh readable)
        {
            var key = (item.mesh.GetInstanceID(), entry?.GetHashCode() ?? 0);
            using (UiHoldMeter.Part("readable mesh copies")) readable = inspection.Readable(item.mesh);
            if (entry != null) {
                canvas.DisplayMeshes[entry] = readable;
                return entry;
            }
            active.Add(key);
            if (!inspectionEntries.TryGetValue(key, out var proxy)) {
                proxy = new MeshEntry();
                inspectionEntries[key] = proxy;
            }
            proxy.originalMesh = readable;
            proxy.previewTexture = null;
            if (item.materials != null)
                foreach (var material in item.materials)
                    if (material && material.HasProperty("_MainTex") && material.mainTexture) { proxy.previewTexture = material.mainTexture; break; }
            return proxy;
        }

        void InvalidateViewportCaches(bool clearInspection = true)
        {
            uvQualityHasKey = false;
            viewportSpotPointerValid = false; selectViewportSpotWhenReady = false;
            canvas?.ClearFrameCaches();
            uvLayer?.Invalidate();
            viewport?.InvalidateCaches();
            topologyPreview?.Clear();
            if (clearInspection) inspection?.Clear(); else inspection?.InvalidateData();
            canvas?.ClearInspectionCache();
        }

        // Spot mode in 3D: the face under the mouse (camera ray against the context
        // meshes) feeds the same hover/selection state the UV canvas and the tools read.
        bool pendingShellPreview;

        void OnPreviewReady()
        {
            if (pendingShellPreview && canvas.CurrentPreviewMode == UvCanvasView.PreviewMode.Shells3D)
                ApplyPreviewMode(UvCanvasView.PreviewMode.Shells3D);
            if (canvas3D && canvas.SpotMode && viewportSpotPointerValid && !canvas.SpotSelectionLocked && !topologyPreview.Active)
                RefreshViewportSpot();
        }

        void RefreshViewportSpot()
        {
            if (canvas.SpotSelectionLocked) return;
            bool found = uvLayer.Pick(viewport, canvas, ctx, viewportSpotPointer, viewportItems, viewportEntries,
                out var hit, out var debug, out var world);
            canvas.ApplySpotHit(found, hit, debug, world);
            if (selectViewportSpotWhenReady && found) {
                canvas.SelectSpotHover(); selectViewportSpotWhenReady = false;
            }
        }

        void HandleViewportSpot(Rect rect, Event e)
        {
            if (!canvas.SpotMode) { viewportSpotPointerValid = false; return; }
            if (!UvCanvasView.IsSpotInput(e.type)) return;
            viewport.PrepareRect(rect, e.type);
            if (!rect.Contains(e.mousePosition)) {
                viewportSpotPointerValid = false; selectViewportSpotWhenReady = false;
                if (!canvas.SpotSelectionLocked) canvas.ClearSpotHover();
                return;
            }
            bool select = e.type == EventType.MouseDown && e.button == 0 && !e.alt;
            if (!canvas.SpotSelectionLocked) {
                viewportSpotPointer = e.mousePosition; viewportSpotPointerValid = true;
                selectViewportSpotWhenReady = select;
                RefreshViewportSpot();
                Repaint(); SceneView.RepaintAll();
            }
            if (select) {
                if (e.clickCount == 2 && canvas.HasSelectedShell) {
                    try { canvas.OnDoubleClickShell?.Invoke(canvas.SelectedShell); }
                    catch (Exception ex) { UvtLog.Error($"[3D] Double-click shell focus failed: {ex.Message}"); }
                }
                // Surface selection consumes the left click before orbit input sees it.
                e.Use();
            }
        }

        void DrawViewport()
        {
            var rect = GUILayoutUtility.GetRect(GUIContent.none, GUIStyle.none, GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
            var items = viewportItems;
            viewport.ViewProjection = canvas3D ? MeshViewport3D.Projection.Perspective : (MeshViewport3D.Projection)Mathf.Max(1, planarProjection);
            HandleCanvasModeSwitchInput(rect);
            HandleCanvasModeKey(rect);
            if (items.Count == 0)
            {
                EditorGUI.DrawRect(rect, viewport.Background);
                GUI.Label(rect, "No meshes for this LOD.", new GUIStyle(EditorStyles.centeredGreyMiniLabel) { alignment = TextAnchor.MiddleCenter });
            }
            else
            {
                var e = Event.current;
                viewport.PrepareRect(rect, e.type);
                topologyPreview.Input(viewport, e, items);
                if (rect.Contains(e.mousePosition)) (ActiveTool as IUvTool3DInput)?.On3DInput(viewport, e);
                if (inspectMesh && e.type == EventType.MouseDown && e.button == 0 && e.control && rect.Contains(e.mousePosition) &&
                    viewport.TryScreenRay(e.mousePosition, out var origin, out var direction)) {
                    if (inspection.Pick(items, origin, direction, out int item)) { inspectedItem = item; Repaint(); }
                    e.Use();
                }
                if (!topologyPreview.Active) HandleViewportSpot(rect, e);
                var tool3D = ActiveTool as IUvTool3D;
                viewport.Draw(rect, items, view =>
                {
                    uvLayer.Draw(view, canvas, ctx, viewportItems, viewportEntries);
                    tool3D?.OnDraw3D(view);
                    topologyPreview.Draw(view, items);
                });
                if (canvas.SpotMode) canvas.DrawShellInfoPanel(rect);
                if (uvLayer.Skipped)
                    GUI.Label(new Rect(rect.x + 6, rect.yMax - EditorGUIUtility.singleLineHeight - 4, rect.width - 12, EditorGUIUtility.singleLineHeight),
                        new GUIContent($"UV layer and borders: not drawn past {UvLayer3D.MaxLayeredItems} meshes",
                            "A texture and a mesh for each of thousands of meshes would hold the window for every frame. Select fewer meshes to see them."),
                        EditorStyles.miniLabel);
            }
            DrawCanvasModeSwitch(rect);
            if (Event.current.type == EventType.Repaint) canvasArea = rect;
        }

        // ═���════════════════════════════════���═════════════════════════
        //  Status Bar
        // ═══���═════════════════════════════════════════════════���══════

        void DrawStatusBar()
        {
            EditorGUILayout.BeginHorizontal(EditorStyles.toolbar);

            // ── Fill mode dropdown ──
            var modes = canvas.FillModes;
            if (modes != null && modes.Count > 0)
            {
                var names = modes.Select(m => m.name).ToArray();
                int idx = canvas.ActiveFillModeIndex;
                if (idx < 0 || idx >= names.Length) idx = 0;
                int newIdx = EditorGUILayout.Popup(idx, names, EditorStyles.toolbarPopup, GUILayout.Width(80));
                if (newIdx != canvas.ActiveFillModeIndex)
                    canvas.ActiveFillModeIndex = newIdx;

                // Show/hide toggle
                bool fillVisible = !canvas.FillHidden;
                bool next = GUILayout.Toggle(fillVisible, fillVisible ? "\u25C9" : "\u25CB", EditorStyles.toolbarButton, GUILayout.Width(22));
                if (next != fillVisible)
                    canvas.FillHidden = !next;
            }

            GUILayout.Space(2);

            // ── Wire / Bdr toggles ──
            canvas.ShowWireframe = GUILayout.Toggle(canvas.ShowWireframe, "Wire", EditorStyles.toolbarButton, GUILayout.Width(36));
            canvas.ShowBorder = GUILayout.Toggle(canvas.ShowBorder, new GUIContent("Borders", "UV shell boundaries and seams; turn Wire off to show only these."), EditorStyles.toolbarButton, GUILayout.Width(52));

            GUILayout.Space(4);

            // ── Fill alpha slider ──
            if (!canvas.FillHidden)
            {
                var alphaRect = GUILayoutUtility.GetRect(80, 14, GUILayout.Width(80));
                alphaRect.y += 2f;
                alphaRect.height = 12f;
                EditorGUI.DrawRect(alphaRect, new Color(0.15f, 0.15f, 0.15f));
                var fillRect = new Rect(alphaRect.x, alphaRect.y, alphaRect.width * Mathf.InverseLerp(0.05f, 0.6f, canvas.FillAlpha), alphaRect.height);
                EditorGUI.DrawRect(fillRect, new Color(0.35f, 0.55f, 0.85f, 0.7f));
                var labelStyle = new GUIStyle(EditorStyles.miniLabel) { alignment = TextAnchor.MiddleCenter, normal = { textColor = Color.white } };
                GUI.Label(alphaRect, canvas.FillAlpha.ToString("F2"), labelStyle);
                var ev = Event.current;
                if ((ev.type == EventType.MouseDown || ev.type == EventType.MouseDrag) && alphaRect.Contains(ev.mousePosition))
                {
                    canvas.FillAlpha = Mathf.Lerp(0.05f, 0.6f, Mathf.Clamp01((ev.mousePosition.x - alphaRect.x) / alphaRect.width));
                    ev.Use();
                    Repaint();
                }
            }

            GUILayout.Space(4);

            // ── Preview mode dropdown ──
            {
                string[] previewModeLabels = { "Off", "Checker", "3D Shells", "Lightmap" };
                var bg2 = GUI.backgroundColor;
                if (canvas.CurrentPreviewMode != UvCanvasView.PreviewMode.Off)
                {
                    if (canvas.CurrentPreviewMode == UvCanvasView.PreviewMode.Checker) GUI.backgroundColor = new Color(1f, .4f, .3f);
                    else if (canvas.CurrentPreviewMode == UvCanvasView.PreviewMode.Lightmap) GUI.backgroundColor = new Color(.4f, .7f, 1f);
                    else GUI.backgroundColor = new Color(.35f, .85f, .4f);
                }
                var newMode = (UvCanvasView.PreviewMode)EditorGUILayout.Popup((int)canvas.CurrentPreviewMode, previewModeLabels, EditorStyles.toolbarPopup, GUILayout.Width(80));
                GUI.backgroundColor = bg2;
                if (newMode != canvas.CurrentPreviewMode)
                    ApplyPreviewMode(newMode);
            }

            // ── Checker color mode ──
            if (canvas.CurrentPreviewMode == UvCanvasView.PreviewMode.Checker)
            {
                GUILayout.Space(2);
                var bgCh = GUI.backgroundColor;
                // Color/Checker mode toggle
                GUI.backgroundColor = _checkerColorMode ? new Color(.3f, .9f, .5f) : new Color(.65f, .65f, .7f);
                if (GUILayout.Button(_checkerColorMode ? "Color" : "Grid", EditorStyles.toolbarButton, GUILayout.Width(38)))
                {
                    _checkerColorMode = !_checkerColorMode;
                    ApplyPreviewMode(UvCanvasView.PreviewMode.Off);
                    ApplyPreviewMode(UvCanvasView.PreviewMode.Checker);
                }
                GUI.backgroundColor = bgCh;

                // R/G channel mask (only in color mode)
                if (_checkerColorMode)
                {
                    GUI.backgroundColor = _checkerShowR ? new Color(1f, .3f, .3f) : new Color(.4f, .4f, .4f);
                    if (GUILayout.Button("R", EditorStyles.toolbarButton, GUILayout.Width(20)))
                    {
                        _checkerShowR = !_checkerShowR;
                        if (!_checkerShowR && !_checkerShowG) _checkerShowG = true;
                        ApplyPreviewMode(UvCanvasView.PreviewMode.Off);
                        ApplyPreviewMode(UvCanvasView.PreviewMode.Checker);
                    }
                    GUI.backgroundColor = _checkerShowG ? new Color(.3f, 1f, .3f) : new Color(.4f, .4f, .4f);
                    if (GUILayout.Button("G", EditorStyles.toolbarButton, GUILayout.Width(20)))
                    {
                        _checkerShowG = !_checkerShowG;
                        if (!_checkerShowR && !_checkerShowG) _checkerShowR = true;
                        ApplyPreviewMode(UvCanvasView.PreviewMode.Off);
                        ApplyPreviewMode(UvCanvasView.PreviewMode.Checker);
                    }
                    GUI.backgroundColor = bgCh;
                }
            }

            // ── Lightmap exposure slider ──
            if (canvas.CurrentPreviewMode == UvCanvasView.PreviewMode.Lightmap)
            {
                GUILayout.Space(2);
                var expRect = GUILayoutUtility.GetRect(60, 14, GUILayout.Width(60));
                expRect.y += 2f;
                expRect.height = 12f;
                EditorGUI.DrawRect(expRect, new Color(0.15f, 0.15f, 0.15f));
                var expFillRect = new Rect(expRect.x, expRect.y, expRect.width * Mathf.InverseLerp(0f, 2f, canvas.LmExposure), expRect.height);
                EditorGUI.DrawRect(expFillRect, new Color(0.85f, 0.7f, 0.3f, 0.7f));
                var expLabelStyle = new GUIStyle(EditorStyles.miniLabel) { alignment = TextAnchor.MiddleCenter, normal = { textColor = Color.white } };
                GUI.Label(expRect, "E:" + canvas.LmExposure.ToString("F2"), expLabelStyle);
                var ev2 = Event.current;
                if ((ev2.type == EventType.MouseDown || ev2.type == EventType.MouseDrag) && expRect.Contains(ev2.mousePosition))
                {
                    canvas.LmExposure = Mathf.Lerp(0f, 2f, Mathf.Clamp01((ev2.mousePosition.x - expRect.x) / expRect.width));
                    ev2.Use();
                    Repaint();
                }
            }

            GUILayout.Space(6);

            // ── Status info ──
            var ee = canvas.Entries(ctx);
            long tV = 0, tT = 0;
            foreach (var e in ee)
            {
                Mesh m = canvas.DisplayMesh(ctx, e);
                if (m == null)
                {
                    continue;
                }

                tV += m.vertexCount;
                tT += MeshInspection.TriangleCount(m);
            }
            string hoverInfo = canvas.HoverHitValid
                ? $" | UV:{canvas.UvSpot.x:F3},{canvas.UvSpot.y:F3} S:{canvas.HoveredShellId}"
                : (canvas.SpotMode ? " | UV:--" : string.Empty);
            string what = toolOwnsUvContent ? (ActiveTool?.ToolName ?? "Mesh") + " result" : "LOD" + ctx.PreviewLod + " " + ee.Count + "m";
            EditorGUILayout.LabelField(what + " V:" + tV + " T:" + tT + " " + ("UV" + ctx.PreviewUvChannel) + hoverInfo, EditorStyles.miniLabel);

            GUILayout.FlexibleSpace();

            // ── Tool status ──
            ActiveTool?.OnDrawStatusBar();

            EditorGUILayout.EndHorizontal();
        }

        // ══════════════════════════════════��═════════════════════════
        //  Tool Switching
        // ══════════════════════════���═════════════════════════���═══════

        void OnModulesChanged() { reloadModules = true; Repaint(); }

        void ConfigureModules()
        {
            var previous = ActiveTool;
            var settings = MeshLabProjectSettings.Instance;
            var registry = new MeshLabModuleRegistry(settings.disabledToolIds, settings.disabledLibraryIds);
            var next = registry.CreateTools(MeshLabModuleRegistry.ToolTypes(), Repaint, tools);
            bool keepActive = previous != null && next.Contains(previous) && (DebugUi.Enabled || !(previous is IUvToolDebugOnly));
            if (!keepActive) DeactivateTool();
            // A tab the settings took out is never shown again: its work behind the others ends here, as with the window.
            if (tools != null)
                foreach (var tool in tools)
                    if (!next.Contains(tool))
                        CloseTool(tool);
            modules = registry;
            tools = next;
            activeToolIndex = keepActive ? tools.IndexOf(previous) : tools.FindIndex(t => DebugUi.Enabled || !(t is IUvToolDebugOnly));
            if (!keepActive) ActivateTool();
        }

        void BeforeAssetWrite()
        {
            if (!suspendedPreviewMode.HasValue) suspendedPreviewMode = canvas.CurrentPreviewMode;
            (ActiveTool as IUvToolAssetLifecycle)?.BeforeAssetWrite();
            RestorePreviewOverrides();
            canvas.CurrentPreviewMode = suspendedPreviewMode.Value;
        }

        void AfterAssetWrite()
        {
            if (ActiveTool is IUvToolAssetLifecycle lifecycle) lifecycle.AfterAssetWrite();
            else ActiveTool?.OnRefresh();
            RefreshToolsBehind();
            InvalidateViewportCaches();
            Repaint();
        }

        void FinishAssetWrite()
        {
            if (!suspendedPreviewMode.HasValue) return;
            canvas.CurrentPreviewMode = suspendedPreviewMode.Value;
            suspendedPreviewMode = null;
            reapplyPreview = true;
            InvalidateViewportCaches();
            Repaint();
        }

        /// <summary>
        /// A tab whose work may go on behind the one shown is told of a change to the model as the shown one is:
        /// its work was started on meshes that are no longer there, and it is the tab that knows what to drop.
        /// It is told as the context's refresh begins (whoever asked for it: the hub, or a tab with a LODGroup
        /// field of its own), while the old meshes are still there, and after an asset write.
        /// </summary>
        void RefreshToolsBehind()
        {
            if (tools == null) return;
            foreach (var tool in tools)
            {
                if (ReferenceEquals(tool, ActiveTool) || !(tool is IUvToolBackground)) continue;
                try { tool.OnRefresh(); }
                catch (Exception ex) { UvtLog.Warn("[Modules] Refresh of " + tool.ToolId + " failed: " + ex.Message); }
            }
        }

        static void CloseTool(IUvTool tool)
        {
            if (!(tool is IUvToolBackground background)) return;
            try { background.OnWindowClosing(); }
            catch (Exception ex) { UvtLog.Warn("[Modules] Closing " + tool.ToolId + " failed: " + ex.Message); }
        }

        void DeactivateTool()
        {
            SaveFillPreference();
            try { ActiveTool?.OnDeactivate(); }
            catch (Exception ex) { UvtLog.Warn("[Modules] Deactivation failed: " + ex.Message); }
            if (canvas == null) return;
            ApplyPreviewMode(UvCanvasView.PreviewMode.Off);
            canvas.OnDoubleClickShell = null;
            canvas.EntriesOverride = null;
            canvas.SetFillModes(new List<UvCanvasView.FillModeEntry>());
            canvas.ClearHoverState(); canvas.ClearFrameCaches();
            InvalidateViewportCaches();
        }

        void ActivateTool()
        {
            if (ActiveTool == null) return;
            try
            {
                ActiveTool.OnActivate(ctx, canvas);
                canvas.SetFillModes(ActiveTool.GetFillModes()?.ToList() ?? new List<UvCanvasView.FillModeEntry>());
                RestoreFillPreference();
            }
            catch (Exception ex)
            {
                UvtLog.Warn("[Modules] Activation failed for " + ActiveTool.ToolId + ": " + ex.Message);
                DeactivateTool();
                // Remove only the failed module and continue with another available tool.
                tools.RemoveAt(activeToolIndex);
                activeToolIndex = tools.FindIndex(t => DebugUi.Enabled || !(t is IUvToolDebugOnly));
                ActivateTool();
            }
        }

        void SwitchTool(int index)
        {
            if (index == activeToolIndex) return;
            // The scene preview the user picked stays on across tabs. The deactivation takes it
            // off the renderers; the next frame applies it to what the new tab shows, falling
            // back to a channel those meshes have. A tab that sets its own mode keeps it.
            var mode = canvas != null ? canvas.CurrentPreviewMode : UvCanvasView.PreviewMode.Off;
            DeactivateTool();
            activeToolIndex = index;
            // The list the keys went to was the old tab's.
            UiKeys.Release();
            ActivateTool();
            if (canvas != null && ActiveTool != null && mode != UvCanvasView.PreviewMode.Off
                && canvas.CurrentPreviewMode == UvCanvasView.PreviewMode.Off)
            {
                // During an asset write the deactivation parked Off as the mode to come back to: park the picked one.
                if (suspendedPreviewMode.HasValue) suspendedPreviewMode = mode;
                canvas.CurrentPreviewMode = mode;
                reapplyPreview = true;
            }
            Repaint();
        }

        // ════��═══════════════════════════════��═══════════════════════
        //  Helpers
        // ════════════════════════════════════════════════════════════

        internal static bool TryExportToolFbx(IUvToolFbxExport exporter, bool overwriteSource)
        {
            if (exporter == null) return false;
            if (exporter.CanExportFbx) exporter.ExportFbx(overwriteSource);
            return true; // An unavailable tool result must never fall back to unrelated context meshes.
        }

        void ExportSidebarFbx(bool overwriteSource)
        {
            if (UvProgress.IsActive) return;
            if (!(ActiveTool is IUvToolFbxExport)) { ctx.Assets.ExportFbxPublic(overwriteSource); return; }
            try { BeforeAssetWrite(); TryExportToolFbx(ActiveTool as IUvToolFbxExport, overwriteSource); }
            finally { FinishAssetWrite(); }
        }

        void DrawSidebarFooter()
        {
            var previewExport = ActiveTool as IUvToolFbxExport;
            bool hasMeshEntries = ctx != null && ctx.MeshEntries != null && ctx.MeshEntries.Count > 0;
            bool hasFbxWorkflow = previewExport != null || ctx != null && !string.IsNullOrEmpty(ctx.SourceFbxPath);
            if ((!hasMeshEntries && previewExport == null) || modules.LibraryUnavailableReason(MeshLabLibraries.Assets) != null) return;

            EditorGUILayout.Space(2);
            var r = GUILayoutUtility.GetRect(0, 1, GUILayout.ExpandWidth(true));
            EditorGUI.DrawRect(r, new Color(.3f, .3f, .3f));
            EditorGUILayout.Space(2);

            if (!hasFbxWorkflow)
            {
                EditorGUILayout.HelpBox("No source FBX: this edit stays in the open session only. Mesh Lab saves results into FBX files.", MessageType.Info);
                return;
            }

            EditorGUILayout.Space(4);

            var bg = GUI.backgroundColor;
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            if (previewExport == null && !PostprocessorDefineManager.IsEnabled())
            {
                EditorGUILayout.HelpBox(
                    "Sidecar UV2 Mode is OFF. FBX overwrite/apply will use temporary sidecar replay for this import only.",
                    MessageType.Info);
            }

            if (previewExport != null)
                EditorGUILayout.HelpBox($"FBX export uses the current {ActiveTool.ToolName} result.", MessageType.Info);
            using (new EditorGUI.DisabledScope(UvProgress.IsActive || previewExport != null && !previewExport.CanExportFbx))
            {
                EditorGUILayout.BeginHorizontal();
                GUI.backgroundColor = new Color(.95f, .6f, .2f);
                if (GUILayout.Button("Overwrite FBX", GUILayout.Height(24)))
                {
                    ExportSidebarFbx(true);
                    GUI.backgroundColor = bg;
                    GUIUtility.ExitGUI();
                }
                GUI.backgroundColor = new Color(.4f, .7f, .95f);
                if (GUILayout.Button("Export New FBX", GUILayout.Height(24)))
                {
                    ExportSidebarFbx(false);
                    GUI.backgroundColor = bg;
                    GUIUtility.ExitGUI();
                }
                GUI.backgroundColor = bg;
                EditorGUILayout.EndHorizontal();
            }
#else
            EditorGUILayout.HelpBox("Install com.unity.formats.fbx for FBX export.", MessageType.Info);
#endif

            if (previewExport == null && ctx != null && !string.IsNullOrEmpty(ctx.SourceFbxPath)
                && GUILayout.Button("Backup from main", EditorStyles.miniButton))
            {
                BackupFbxFromGitMain(ctx.SourceFbxPath);
            }
        }

        // Backup from main as a job: git reads the file from the branch on a worker (an LFS file may be fetched, which
        // takes as long as the network does), Cancel clickable all along; the one file written is imported in a step.
        internal static void BackupFbxFromGitMain(string assetPath)
        {
            string repoRoot = System.IO.Path.GetDirectoryName(Application.dataPath);
            string relativePath = assetPath.Replace('\\', '/');
            // Validate before the path becomes part of a git revision: the
            // backup only ever reads repo-relative Assets/ paths. A
            // validated "main:<path>" operand can never be parsed by git
            // as an option, so nothing user-controlled can alter the
            // command's meaning.
            if (!relativePath.StartsWith("Assets/", StringComparison.Ordinal) || relativePath.Contains(".."))
            {
                UvtLog.Error($"[Backup] '{relativePath}' is not a repo-relative Assets path.");
                return;
            }
            string fullPath = System.IO.Path.GetFullPath(assetPath);
            string name = System.IO.Path.GetFileNameWithoutExtension(fullPath);
            string ext = System.IO.Path.GetExtension(fullPath);
            string backupPath = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(fullPath), name + "_main" + ext);
            int slash = relativePath.LastIndexOf('/');
            string backupAssetPath = relativePath.Substring(0, slash + 1) + name + "_main" + ext;
            string stagedPath = backupPath + ".tmp";
            string error = null;
            var job = new UiJob("Backup from main")
                .OnWorker("Reading '" + relativePath + "' from main", worker =>
                    error = ExtractFromMain(repoRoot, relativePath, stagedPath, worker.Token), stallSeconds: 0)
                .InSlices("Importing the backup", () => ImportBackup(stagedPath, backupPath, backupAssetPath, () => error))
                .Then((outcome, failure) =>
                {
                    if (failure != null) UvtLog.Error($"[Backup] Failed: {failure.Message}");
                    // Cancelled or failed before the import stage: the file read stays staged, the backup untouched.
                    DeleteStaged(stagedPath);
                });
            if (!job.Start()) UvtLog.Warn($"[Backup] not started: {UiJob.BusyReason ?? "another operation holds the editor"}");
        }

        // The staged file becomes the backup and is imported in the same step on the main thread: a cancel before
        // this step leaves the existing backup as it was, and Unity never sees a file it has not imported.
        static IEnumerator<float> ImportBackup(string stagedPath, string backupPath, string backupAssetPath, Func<string> error)
        {
            string failed = error();
            if (failed != null)
            {
                UvtLog.Error(failed);
                yield break;
            }
            if (System.IO.File.Exists(backupPath)) System.IO.File.Delete(backupPath);
            System.IO.File.Move(stagedPath, backupPath);
            // The one file written: imported alone, not the whole project refreshed.
            AssetDatabase.ImportAsset(backupAssetPath);
            UvtLog.Info($"[Backup] Saved main branch version → {backupAssetPath}");
            yield return 1f;
        }

        static void DeleteStaged(string stagedPath)
        {
            try { if (System.IO.File.Exists(stagedPath)) System.IO.File.Delete(stagedPath); }
            catch (Exception cleanup) when (cleanup is System.IO.IOException || cleanup is UnauthorizedAccessException)
            {
                // A file still held by the dying git: left beside the backup, harmless, and replaced next time.
                UvtLog.Verbose($"[Backup] '{stagedPath}' was not removed: {cleanup.Message}");
            }
        }

        // The file at relativePath on branch main written to stagedPath; null when written, else the error to log (the
        // staged file then removed). No Unity object: runs on a worker. A cancel kills git; the backup is never touched here.
        static string ExtractFromMain(string repoRoot, string relativePath, string stagedPath, System.Threading.CancellationToken token)
        {
            bool staged = false;
            try
            {
                if (!RunGit(repoRoot, new[] { "cat-file", "-e", "main:" + relativePath }, out _, out string existsErr))
                    return $"[Backup] '{relativePath}' does not exist on branch 'main'. {existsErr.Trim()}";
                token.ThrowIfCancellationRequested();
                using (var proc = StartGitBinary(repoRoot, "cat-file", "--filters", "main:" + relativePath))
                using (token.Register(() => StopGit(proc)))
                {
                    var stderrBuf = new System.Text.StringBuilder();
                    proc.ErrorDataReceived += (s, e) => { if (e.Data != null) stderrBuf.AppendLine(e.Data); };
                    proc.BeginErrorReadLine();
                    using (var fs = new System.IO.FileStream(stagedPath, System.IO.FileMode.Create, System.IO.FileAccess.Write))
                        proc.StandardOutput.BaseStream.CopyTo(fs);
                    proc.WaitForExit();
                    token.ThrowIfCancellationRequested();
                    if (proc.ExitCode != 0)
                        return $"[Backup] Failed to extract '{relativePath}' from main: {stderrBuf.ToString().Trim()}";
                }
                var stagedInfo = new System.IO.FileInfo(stagedPath);
                if (!stagedInfo.Exists || stagedInfo.Length == 0)
                    return $"[Backup] Extracted '{relativePath}' from main, but the result is empty.";
                staged = true;
                return null;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { return $"[Backup] Failed: {ex.Message}"; }
            finally
            {
                if (!staged) DeleteStaged(stagedPath);
            }
        }

        // A cancel: git is stopped. One that has ended meanwhile (or cannot be stopped any more) is left as it is.
        static void StopGit(System.Diagnostics.Process proc)
        {
            try { if (!proc.HasExited) proc.Kill(); }
            catch (Exception ended) when (ended is InvalidOperationException || ended is System.ComponentModel.Win32Exception)
            {
                UvtLog.Verbose($"[Backup] git had ended already: {ended.Message}");
            }
        }

        // The only git options this package ever passes; anything else that
        // starts with '-' is refused by StartGitBinary below.
        static readonly System.Collections.Generic.HashSet<string> AllowedGitOptions =
            new System.Collections.Generic.HashSet<string> { "-e", "--filters" };

        internal static System.Diagnostics.Process StartGitBinary(string workingDirectory, params string[] arguments)
        {
            var process = new System.Diagnostics.Process
            {
                StartInfo = new System.Diagnostics.ProcessStartInfo("git")
                {
                    WorkingDirectory = workingDirectory,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                }
            };
            // One verbatim token per git argument via ArgumentList — no
            // command-line string is assembled. Options are allow-listed and
            // callers validate their operands, so no argument can smuggle an
            // extra git option or command.
            foreach (var argument in arguments)
            {
                if (argument.StartsWith("-", StringComparison.Ordinal) && !AllowedGitOptions.Contains(argument))
                    throw new System.ArgumentException("Refusing unexpected git option: " + argument);
                process.StartInfo.ArgumentList.Add(argument);
            }
            process.Start();
            return process;
        }

        internal static bool RunGit(string workingDirectory, string[] arguments, out string stdout, out string stderr)
        {
            using (var proc = StartGitBinary(workingDirectory, arguments))
            {
                var stderrBuf = new System.Text.StringBuilder();
                proc.ErrorDataReceived += (s, e) => { if (e.Data != null) stderrBuf.AppendLine(e.Data); };
                proc.BeginErrorReadLine();
                stdout = proc.StandardOutput.ReadToEnd();
                proc.WaitForExit();
                stderr = stderrBuf.ToString();
                return proc.ExitCode == 0;
            }
        }

        internal static void NukeAllSidecarsStatic() => NukeAllSidecars();

        static void NukeAllSidecars()
        {
            // Find and delete all sidecar assets
            var sidecarGuids = AssetDatabase.FindAssets("_uv2data t:Uv2DataAsset");
            var sidecarPaths = new List<string>();
            foreach (var guid in sidecarGuids)
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (!string.IsNullOrEmpty(path) && path.EndsWith("_uv2data.asset", System.StringComparison.OrdinalIgnoreCase))
                    sidecarPaths.Add(path);
            }

            if (sidecarPaths.Count == 0)
            {
                UiDialogs.Ask("Nothing to clean",
                    "No sidecar assets found in the project.", "OK");
                return;
            }

            if (!UiDialogs.Ask("Delete All Sidecars",
                $"This will delete {sidecarPaths.Count} sidecar asset(s).\n\n" +
                "Import settings (weldVertices etc.) are left as-is —\n" +
                "they do not break meshes.\n\nThis cannot be undone.",
                "Delete", "Cancel"))
                return;

            int deleted = 0;
            foreach (var sp in sidecarPaths)
            {
                if (AssetDatabase.DeleteAsset(sp))
                    deleted++;
            }

            // Offer to disable persistent sidecar mode if active
            if (PostprocessorDefineManager.IsEnabled())
            {
                if (UiDialogs.Ask("Disable Sidecar Mode?",
                    "Sidecar UV2 Mode is currently enabled.\n" +
                    "Disable it to stop persistent UV replay on future reimports?\n" +
                    "One-shot replay during overwrite/apply will still work.",
                    "Disable", "Keep Enabled"))
                    PostprocessorDefineManager.SetEnabled(false);
            }

            UvtLog.Info($"[Cleanup] Deleted {deleted} sidecar(s).");
            UiDialogs.Ask("Done", $"Deleted {deleted} sidecar(s).", "OK");
        }

        void SetPreviewLod(int lodIndex)
        {
            if (ctx.LodCount <= 0) return;
            int clamped = Mathf.Clamp(lodIndex, 0, ctx.LodCount - 1);
            bool changed = ctx.PreviewLod != clamped;
            ctx.PreviewLod = clamped;
            // A tab showing its own content in 3D (a result, the source LOD) goes to the level pressed, also when the
            // row already stood on it: before, the row switched only the Scene view there.
            foreach (var tool in tools) (tool as IUvToolPreviewLod)?.OnPreviewLodPicked(clamped);
            if (!changed) {
                Repaint();
                return;
            }
            canvas.ClearHoverState();
            if (ctx.LodGroup != null) ctx.LodGroup.ForceLOD(clamped);
            // The canvas still lists the previous LOD's entries: CollectCanvasEntries
            // re-applies the active 3D preview next frame, to the renderers now shown.
            reapplyPreview = true;
            Repaint();
        }

        // ── Lightmap preview state ──
        struct LightmapBackup
        {
            public Renderer renderer;
            public Material[] origMaterials;
            public MeshFilter meshFilter;
            public Mesh origMesh;
            public Mesh tempMesh;
            public Material tempMat;
        }
        readonly List<LightmapBackup> lightmapBackups = new List<LightmapBackup>();
        Shader lightmapPreviewShader;

        /// <summary>A renderer's authored materials under every preview layer (<see cref="PreviewMaterials.Original"/>).</summary>
        internal static Material[] OriginalPreviewMaterials(Renderer renderer, bool forAssetWrite = false)
            => PreviewMaterials.Original(renderer, forAssetWrite);

        /// <summary>Appends the lightmap preview layers of this window and of its active tab's workflow.</summary>
        internal void CollectLightmapPreviewLayers(Renderer renderer, List<PreviewSafetyGuard.MaterialLayer> layers)
        {
            CollectLightmapMaterialLayers(renderer, layers);
            if (ActiveTool is UvTransferWorkflow workflow)
                workflow.CollectLightmapMaterialLayers(renderer, layers);
        }

        /// <summary>Appends every lightmap preview layer this window captured for the renderer.</summary>
        /// <param name="renderer">The renderer whose preview backups are requested.</param>
        /// <param name="layers">The destination list; existing entries are retained.</param>
        void CollectLightmapMaterialLayers(
            Renderer renderer, List<PreviewSafetyGuard.MaterialLayer> layers)
        {
            foreach (var backup in lightmapBackups)
                if (backup.renderer == renderer)
                    layers.Add(new PreviewSafetyGuard.MaterialLayer(backup.tempMat, backup.origMaterials));
        }

        // ── Shell color palette ──
        static readonly Color32[] shellPalette = {
            new Color(.20f,.60f,1f),  new Color(1f,.40f,.20f),
            new Color(.30f,.85f,.40f),new Color(.90f,.25f,.60f),
            new Color(.95f,.85f,.20f),new Color(.55f,.30f,.90f),
            new Color(0f,.80f,.80f),  new Color(.85f,.55f,.20f),
            new Color(.60f,.90f,.20f),new Color(.90f,.20f,.20f),
            new Color(.40f,.40f,.90f),new Color(.90f,.70f,.40f),
        };

        void RestorePreviewOverrides()
        {
            // A tab's mesh swaps were laid over the viewport previews: they come off first, so each
            // preview gives back what it found.
            PreviewMeshSwaps.RestoreAll(false);
            canvas.CheckerEnabled = false;
            // Every preview's renderers are released together: once per prefab instance, not per renderer,
            // which is what a LOD switch with a preview on spent its time on.
            using (CheckerTexturePreview.BatchReleases())
            {
                if (CheckerTexturePreview.IsActive) CheckerTexturePreview.Restore();
                if (ShellColorModelPreview.IsActive)
                    ShellColorModelPreview.Restore();
                RestoreLightmapPreview();
            }
        }

        void ApplyPreviewMode(UvCanvasView.PreviewMode newMode)
        {
            if (suspendedPreviewMode.HasValue) {
                suspendedPreviewMode = newMode;
                canvas.CurrentPreviewMode = newMode;
                return;
            }
            RestorePreviewOverrides();

            canvas.CurrentPreviewMode = newMode;

            // Ensure fill is visible in preview modes
            if (newMode != UvCanvasView.PreviewMode.Off)
            {
                canvas.FillHidden = false;
                if (canvas.FillAlpha < 0.3f) canvas.FillAlpha = 0.45f;
            }

            switch (newMode)
            {
                case UvCanvasView.PreviewMode.Checker:
                    ApplyCheckerPreview();
                    break;

                case UvCanvasView.PreviewMode.Shells3D:
                    ApplyShellPreview();
                    break;

                case UvCanvasView.PreviewMode.Lightmap:
                    ApplyLightmapPreview();
                    break;

                case UvCanvasView.PreviewMode.Off:
                    break;
            }
            Repaint();
            SceneView.RepaintAll();
        }

        void ApplyCheckerPreview()
        {
            _checkerUvChannel = ctx.PreviewUvChannel;
            canvas.CheckerColorMode = _checkerColorMode;
            canvas.CheckerShowR = _checkerShowR;
            canvas.CheckerShowG = _checkerShowG;
            var checkerEntries = new List<(Renderer renderer, Mesh meshWithUv2)>();
            bool hasCheckerUv = canvas.HasPreviewChannel(ctx, _checkerUvChannel);
            foreach (var e in canvas.Entries(ctx))
            {
                if (e == null || !e.include || e.renderer == null) continue;
                Mesh uvMesh = ctx.DMesh(e);
                var readable = canvas.DisplayMesh(ctx, e);
                if (uvMesh != null && readable != null && canvas.RdUvCached(readable, _checkerUvChannel) != null)
                    checkerEntries.Add((e.renderer, uvMesh));
            }
            if (hasCheckerUv)
            {
                canvas.CheckerEnabled = true;
                if (checkerEntries.Count > 0) CheckerTexturePreview.Apply(checkerEntries, _checkerUvChannel,
                    _checkerColorMode, _checkerShowR, _checkerShowG);
            }
            else
            {
                UvtLog.Warn($"[Checker] No meshes with UV data on channel {_checkerUvChannel}.");
            }
        }

        void ApplyShellPreview()
        {
            var shellEntries = new List<(Renderer renderer, Mesh sourceMesh, int[] faceColorKeys)>();
            bool hasShellUv = canvas.HasPreviewChannel(ctx, ctx.PreviewUvChannel);
            pendingShellPreview = false;
            foreach (var e in canvas.Entries(ctx)) {
                if (e == null || !e.include || e.renderer == null) continue;
                var mesh = canvas.DisplayMesh(ctx, e);
                if (!mesh || !UvTopology.HasUv(mesh, ctx.PreviewUvChannel) || !MeshInspection.HasOnlyTriangles(mesh)) continue;
                var colors = canvas.FaceColorKeys(ctx, mesh, e);
                if (colors == null) pendingShellPreview = true;
                else shellEntries.Add((e.renderer, mesh, colors));
            }
            if (hasShellUv) {
                // Apply the complete cohort together after background preparation.
                if (!pendingShellPreview && shellEntries.Count > 0)
                    ShellColorModelPreview.Apply(shellEntries, shellPalette);
            }
            else UvtLog.Warn($"[Shells3D] No meshes with UV{ctx.PreviewUvChannel}.");
        }

        void ApplyLightmapPreview()
        {
            try {
                foreach (var e in ctx.ForLod(ctx.PreviewLod)) ApplyLightmapPreviewEntry(e);
            }
            catch {
                // Roll back this window and turn the failed mode off before the next canvas update.
                RestoreLightmapPreviewSafe();
                throw;
            }
            if (lightmapBackups.Count == 0) UvtLog.Warn("[Lightmap] No lightmapped meshes found.");
        }

        /// <summary>Applies a lightmap preview to an eligible mesh entry and registers its material layer.</summary>
        /// <remarks>
        /// Captures the current materials and mesh for restoration; entries without usable lightmap data are skipped.
        /// Missing shaders or incomplete UV2 data also skip the preview; mesh read and import failures propagate.
        /// </remarks>
        /// <exception cref="System.InvalidOperationException">
        /// The source mesh has invalid vertex data, or requires a readable fallback but has no model importer.
        /// </exception>
        void ApplyLightmapPreviewEntry(MeshEntry e)
        {
            if (e.renderer == null) return;
            int lmIdx = e.renderer.lightmapIndex;
            if (lmIdx < 0 || lmIdx >= LightmapSettings.lightmaps.Length) return;
            var lmData = LightmapSettings.lightmaps[lmIdx];
            if (lmData.lightmapColor == null) return;
            if (lightmapPreviewShader == null) lightmapPreviewShader = Shader.Find("Unlit/Texture");
            if (lightmapPreviewShader == null) return;
            Mesh tempMesh = CreateLightmapPreviewMesh(ctx.DMesh(e), e.renderer.lightmapScaleOffset);
            if (tempMesh == null) return;
            var mat = new Material(lightmapPreviewShader) { hideFlags = HideFlags.HideAndDontSave };
            mat.mainTexture = lmData.lightmapColor;
            mat.mainTextureScale = Vector2.one;
            mat.mainTextureOffset = Vector2.zero;

            var mf = e.renderer.GetComponent<MeshFilter>();
            lightmapBackups.Add(new LightmapBackup
            {
                renderer = e.renderer,
                origMaterials = e.renderer.sharedMaterials,
                meshFilter = mf,
                origMesh = mf != null ? mf.sharedMesh : null,
                tempMesh = tempMesh,
                tempMat = mat
            });
            PreviewSafetyGuard.AddLightmapPreviewLayer();
            if (mf != null && tempMesh != null) mf.sharedMesh = tempMesh;
            var mats = new Material[e.renderer.sharedMaterials.Length];
            for (int i = 0; i < mats.Length; i++) mats[i] = mat;
            e.renderer.sharedMaterials = mats;
        }

        static Mesh CreateLightmapPreviewMesh(Mesh srcMesh, Vector4 so)
        {
            if (srcMesh == null) return null;
            var tempMesh = MeshAccess.ReadableCopy(srcMesh);
            tempMesh.name = srcMesh.name + "_LmPreview";
            tempMesh.hideFlags = HideFlags.HideAndDontSave;
            var uv1 = new List<Vector2>();
            tempMesh.GetUVs(1, uv1);
            if (uv1.Count==0 || uv1.Count!=tempMesh.vertexCount)
            {
                DestroyImmediate(tempMesh);
                return null;
            }
            var lmUvs = new Vector2[uv1.Count];
            for (int i = 0; i < uv1.Count; i++)
                lmUvs[i] = new Vector2(uv1[i].x * so.x + so.z, uv1[i].y * so.y + so.w);
            tempMesh.uv = lmUvs;
            return tempMesh;
        }

        internal void RestoreLightmapPreviewSafe()
        {
            RestoreLightmapPreview();
            if (canvas != null && canvas.CurrentPreviewMode == UvCanvasView.PreviewMode.Lightmap)
            {
                canvas.CurrentPreviewMode = UvCanvasView.PreviewMode.Off;
                Repaint();
                SceneView.RepaintAll();
            }
        }

        /// <summary>Restores captured lightmap layers in reverse order and unregisters each layer.</summary>
        /// <remarks>
        /// Releases temporary meshes and materials, then clears this window's backups.
        /// Restores a saved mesh only if it still exists and its preview mesh remains assigned.
        /// </remarks>
        void RestoreLightmapPreview()
        {
            using (CheckerTexturePreview.BatchReleases())
            {
                for (int i = lightmapBackups.Count - 1; i >= 0; i--)
                {
                    var b = lightmapBackups[i];
                    PreviewSafetyGuard.RemoveLightmapPreviewLayer();
                    if (b.renderer != null)
                    {
                        b.renderer.sharedMaterials = b.origMaterials;
                        CheckerTexturePreview.ReleasePreviewOverrides(b.renderer, b.tempMat);
                    }
                    if (b.meshFilter != null && b.origMesh != null && b.meshFilter.sharedMesh == b.tempMesh)
                        b.meshFilter.sharedMesh = b.origMesh;
                    CheckerTexturePreview.ReleasePreviewMeshOverride(b.meshFilter, b.tempMesh);
                    // Destroyed once the batch's releases ran, so a leaked override still names them.
                    CheckerTexturePreview.DestroyAfterRelease(b.tempMesh);
                    CheckerTexturePreview.DestroyAfterRelease(b.tempMat);
                }
            }
            lightmapBackups.Clear();
        }

        void OnPreviewChannelChanged(int newChannel)
        {
            ctx.PreviewUvChannel = preferredUvChannel = newChannel;
            reapplyPreview = true;
            canvas.ClearHoverState();
            canvas.HoveredShellDebug = null;
            canvas.SelectedShellDebug = null;
            Repaint();
            SceneView.RepaintAll();
        }

        // The selection's UV2 sidecar is looked for a few ms an editor tick; Reset UV2 shows once it is found.
        IEnumerator<bool> sidecarRead;

        void UpdateSelectedSidecar()
        {
            selectedSidecarPath = selectedFbxPath = selectedResetLabel = null;
            // The loaded entries' FBX files, else those under the selected object.
            var meshes = new List<Mesh>();
            if (ctx?.MeshEntries != null)
                foreach (var entry in ctx.MeshEntries)
                    if (entry != null) meshes.Add(entry.fbxMesh ?? entry.originalMesh);
            meshes.RemoveAll(mesh => mesh == null);
            var selected = Selection.activeGameObject;
            sidecarRead = SidecarStore.FindFirstSteps(meshes, true, (fbx, sidecar) =>
            {
                selectedFbxPath = fbx; selectedSidecarPath = sidecar;
                selectedResetLabel = System.IO.Path.GetFileNameWithoutExtension(fbx);
            }, selected != null ? SelectedMeshes(selected) : null).GetEnumerator();
            HookSidecarRead(ReadSidecar, true);
        }

        static IEnumerable<Mesh> SelectedMeshes(GameObject root)
        {
            if (!root) yield break;   // deleted before the look came to it
            foreach (var filter in root.GetComponentsInChildren<MeshFilter>())
                if (filter) yield return filter.sharedMesh;
        }

        static void HookSidecarRead(EditorApplication.CallbackFunction read, bool on)
        {
            EditorApplication.update -= read;
            if (on) EditorApplication.update += read;
        }

        void ReadSidecar()
        {
            var read = sidecarRead;
            if (read == null) { HookSidecarRead(ReadSidecar, false); return; }
            var watch = System.Diagnostics.Stopwatch.StartNew();
            bool more;
            try
            {
                do more = read.MoveNext();
                while (more && sidecarRead == read && watch.Elapsed.TotalSeconds < UiDestroyLater.StepSeconds);
            }
            catch (Exception ex)
            {
                UvtLog.Warn("[Reset] The selection's UV2 sidecar could not be looked for: " + ex.Message);
                more = false;
            }
            if (sidecarRead != read || more) return;
            sidecarRead = null;
            read.Dispose();
            HookSidecarRead(ReadSidecar, false);
            if (selectedSidecarPath != null) Repaint();
        }

        void ResetSelectedUv2()
        {
            if (string.IsNullOrEmpty(selectedSidecarPath) || string.IsNullOrEmpty(selectedFbxPath))
                return;

            if (!UiDialogs.Ask("Reset UV2",
                $"Delete UV2 sidecar for '{selectedResetLabel}'?\nFBX will be reimported without UV2.",
                "Delete", "Cancel"))
                return;

            // The sidecar deleted and the FBX reimported without it as a job (ModelReimport): the editor draws around
            // the import. DeleteAsset needs no project-wide Refresh.
            var previewWrite = ctx.Assets.PreservePreviewDuringWrite();
            string fbxPath = selectedFbxPath, label = selectedResetLabel;
            bool started = ModelReimport.Start("Reset UV2", new[] { fbxPath }, BeforeAssetWrite,
                outcome =>
                {
                    try
                    {
                        if (outcome == UiJobOutcome.Done) UvtLog.Info($"[Reset] Deleted sidecar for '{label}', reimported FBX");
                        if (ctx?.LodGroup != null)
                        {
                            ctx.Refresh(ctx.LodGroup);
                            ActiveTool?.OnRefresh(); InvalidateViewportCaches();
                        }
                        if (ctx != null)
                        {
                            ctx.PostResetColoring = true;
                            ctx.ShellColorKeyCache.Clear();
                            ctx.ShellColorKeyCacheDirty = true;
                        }
                        UpdateSelectedSidecar();
                        Repaint();
                    }
                    finally { previewWrite?.Dispose(); }
                },
                // The sidecar deleted and the importer set in the import's own step: a Cancel before it changes nothing.
                fbx =>
                {
                    SidecarStore.DeleteKeepingCollisionPlacement(new[] { fbx });
                    var imp = AssetImporter.GetAtPath(fbx) as ModelImporter;
                    if (imp != null)
                    {
                        if (imp.generateSecondaryUV) imp.generateSecondaryUV = false;
                        if (imp.isReadable) imp.isReadable = false;
                    }
                });
            if (!started) previewWrite?.Dispose();
        }
    }
}
