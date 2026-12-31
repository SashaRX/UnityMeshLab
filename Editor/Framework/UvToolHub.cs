// UvToolHub.cs — Main EditorWindow for Mesh Lab.
// Two rows at the top select the active IUvTool (UvToolHub.Tabs.cs); sidebar shows that tool's controls.
// UV canvas is a shared UvCanvasView component.

using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using UnityEngine;
using UnityEditor;

namespace SashaRX.MeshLab
{
    public partial class UvToolHub : EditorWindow
    {
        // The window's name everywhere the user meets it: its tab, the menu, the log.
        const string WindowTitle = "Mesh Lab";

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
        readonly List<MeshViewport3D.Item> viewportItems = new List<MeshViewport3D.Item>();
        readonly List<MeshEntry> viewportEntries = new List<MeshEntry>();   // parallel to viewportItems; null for tool content
        readonly List<MeshEntry> uvContentEntries = new List<MeshEntry>();  // a tool's own UV canvas content (IUvToolUvContent)
        int uvContentKey;
        int previewCacheVersion = -1;
        UvCanvasView.PreviewMode? suspendedPreviewMode;
        bool reapplyPreview;        // re-apply the preview once the entries list the newly selected model/LOD
        int preferredUvChannel = 1; // the channel the user picked; a LOD switch returns to it when the LOD has it
        Vector2 viewportSpotPointer;
        // Where the left button went down over the 3D view with Spot on: it comes up there for a click, elsewhere for a turn.
        Vector2? viewportSpotPress;
        const float SpotClickSlop = 4f;
        bool viewportSpotPointerValid, selectViewportSpotWhenReady;
        Rect canvasArea;   // the canvas column's content rect, from the last repaint
        float columnTop, columnHeight; // where the canvas and the list stand under the toolbars, from the last laid-out event

        // ── Layout ──
        float sideW = UiTheme.SidebarWidth;
        bool sideDragging;
        Vector2 sideScroll;
        float sideFootHeight;   // the save buttons under what the sidebar scrolls, from the last repaint
        // Right sidebar — only rendered when ActiveTool implements
        // IUvToolRightSidebar. Reapportioned by the right-edge resize handle.
        float rightSideW = 360f;
        // What the canvas keeps beside the right column: its rest width, or less once a divider was dragged so.
        float canvasLeast = UiTheme.CanvasMinWidth;
        bool rightSideDragging;
        float resizeStartX, resizeStartWidth;
        Vector2 rightSideScroll;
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

        // An item of its own under Tools/Mesh Lab, beside the submenus: an item named "Tools/Mesh Lab"
        // itself would be lost under the submenu of that name.
        [MenuItem("Tools/Mesh Lab/Open Mesh Lab", false, 0)]
        static void Open()
        {
            OpenWithTool(null);
        }

        internal static UvToolHub OpenWithTool(string toolId)
        {
            var w = GetWindow<UvToolHub>(WindowTitle);
            w.KeepLeastSize();
            w.pendingToolId = toolId;
            if (w.tools != null && w.tools.Count > 0)
                w.SelectToolById(toolId);
            return w;
        }

        // The windows that may have a lightmap preview on the model: a search through all loaded objects for them, once a
        // renderer, is what the 3D view of a level spent its repaints on.
        static readonly List<UvToolHub> openWindows = new List<UvToolHub>();
        internal static IReadOnlyList<UvToolHub> OpenWindows => openWindows;

        void OnEnable()
        {
            openWindows.Add(this);
            wantsMouseMove = true;
            windowDebugTag = BuildWindowDebugTag();
            titleContent = new GUIContent(WindowTitle, VersionText());

            // Safety: if the window was closed while a preview was active (e.g., checker
            // materials on renderers), the static IsActive flag persists across editor
            // sessions via SessionState. Restore here cleans up orphaned materials.
            if (CheckerTexturePreview.IsActive) CheckerTexturePreview.Restore();
            if (ShellColorModelPreview.IsActive) ShellColorModelPreview.Restore();

            ctx = new UvToolContext();
            ctx.BeforeRefresh += PrepareModelSelection;
            ctx.OnMeshEntriesChanged += OnContextEntriesChanged;
            ctx.OnEditTargetCounted += Repaint;
            ctx.ShowModelIn3D = () => SetCanvas3D(true);
            ctx.KeepsModel = WhyModelIsKept;
            ctx.NamesUnsaved = next => HeldOnModel(tools, ShownModel, next);
            ctx.DropsUnsaved = DropUnsavedOnModel;
            ctx.NamesUnsavedIn = files => HeldOnImport(tools, ShownModel,
                root => SidecarStore.FbxPaths(root).Exists(path => files.Contains(path, StringComparer.OrdinalIgnoreCase)));
            ctx.SavedUv2Removed = AfterSavedUv2Removed;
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
            HookUpdate(LookBehindOtherWindows, true);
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

        internal void SelectToolById(string toolId)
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
            ForgetGuide();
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
            HookUpdate(LookBehindOtherWindows, false);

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
                ctx.SavedUv2Removed = null;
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
            openWindows.Remove(this);
            DropShellPreview();
            if (canvas != null) canvas.CurrentPreviewMode = UvCanvasView.PreviewMode.Off;

            ctx?.HoldSceneLod(-1);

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

        void PrepareModelSelection()
        {
            // Work going on behind the shown tab was started on the entries about to go: it is dropped first.
            RefreshToolsBehind();
            NoteModelWithoutGroup();
            // Restore the old model before refreshing entries, retaining the user's display mode.
            RestorePreviewOverrides();
            ctx.HoldSceneLod(-1);
            RestoreWorkingMeshes();
            reapplyPreview = true;
        }

        void OnContextEntriesChanged()
        {
            ctx.ForgetEditTarget();
            _cachedLodCount = ctx.LodCount;
            _cachedRendererCount = ctx.LodGroup ? CountValidRenderers(ctx.LodGroup) : ctx.MeshEntries.Count;
            cachedLodRendererKey = LodRendererKey(ctx.LodGroup);
            FollowGroupRoot();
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
                    foreach (var renderer in lod.renderers) key = key * 31 + (renderer ? renderer.SessionId() : 0);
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
            // A slider of a tab taken back changes nothing of the model: what other tabs made of it stays.
            if (TabTookUndo(tools) && ModelStandsAsRead()) { Repaint(); return; }
            ctx.Assets?.StopSave();
            var held = WorkByTab(tools);

            // Preview modes can temporarily replace MeshFilter.sharedMesh. Restore
            // those swaps and the imported meshes before rebuilding MeshEntries,
            // otherwise Refresh can cache a preview mesh as the new baseline.
            RestorePreviewOverrides();
            RestoreWorkingMeshes();
            reapplyPreview = true;

            var group = ctx.LodGroup ? ctx.LodGroup : GroupPutBack();
            if (group != null)
            {
                ctx.Refresh(group);
                _cachedLodCount = ctx.LodCount;
                _cachedRendererCount = CountValidRenderers(ctx.LodGroup);
                ctx.PreviewLod = Mathf.Clamp(ctx.PreviewLod, 0, Mathf.Max(0, ctx.LodCount - 1));
            }
            else if (ctx.StandaloneMesh ? !ctx.RefreshStandalone() : ctx.MeshEntries.Count > 0 && !ShowWithoutGroup())
            {
                ctx.Refresh(null);
                _cachedLodCount = 0;
                _cachedRendererCount = 0;
            }

            ActiveTool?.OnRefresh(); InvalidateViewportCaches();
            SayUndoDropped(held);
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

            // The selection that changed during a tool's operation, now that it is over.
            if (selectionChangePending && !ToolBusy()) OnSelectionChange();

            // Detect LODGroup structural changes (e.g. LOD deleted externally, renderer removed). Read on the layout
            // pass only: Unity lays out before every event, so the event after it sees the same state, and a mouse
            // move (the window wants them) no longer reads the LODGroup twice.
            bool layoutPass = Event.current.type == EventType.Layout;
            if (layoutPass) using (UiHoldMeter.Part("LOD structure")) { RefreshLodStructure(); FollowHeldModel(); MeasureHeldStrip(); }
            // Before the Target fold is drawn: a tab that works on one of an object's models says which object that is.
            var modelPick = ActiveTool as IUvToolModelPick;
            if (layoutPass) ctx.EditTargetRoot = modelPick?.ReadModels();

            canvas.SyncSnapshotVersion(ctx);
            BeginGuide(layoutPass);
            using var tabWidth = UiColumns.Body(BodyWidth);
            using (UiHoldMeter.Part("hub toolbar")) { DrawHubToolbar(); DrawHeldStrip(TabRowHeight * 2f); }

            if (ActiveTool is IUvToolFullWindow fullWindow)
            {
                // A full-window tab takes the body, never the strips: its work in flight and its Cancel stand
                // where every other tab's do.
                float top = HubToolbarHeight;
                var whole = new Rect(0, top, BodyWidth, Mathf.Max(0, position.height - top - ProgressStripsHeight));
                UiLandmarks.Column(whole);
                UiLandmarks.DrawnByWindow(false);
                GUILayout.BeginArea(whole);
                fullWindow.OnDrawWindowContent();
                GUILayout.EndArea();
                DrawGuide();
                DrawProgressStrips();
                EndGuide();
                return;
            }

            var rightSidebar = ActiveTool as IUvToolRightSidebar;
            var widths = ResolveColumnWidths(BodyWidth, sideW, rightSideW, rightSidebar != null, canvasLeast);
            float handleW = SplitterWidth(BodyWidth, rightSidebar != null);
            float toolbarHeight = HubToolbarHeight;
            // Areas isolate content's minimum widths (toolbars, long labels and
            // scroll views) from adjacent columns. Always use the window width
            // (less the guide's, while it stands beside the tab), even if the
            // toolbar's GUILayout group requests a wider root.
            var body = new Rect(0, toolbarHeight, BodyWidth, Mathf.Max(0, position.height - toolbarHeight - ProgressStripsHeight));
            var leftRect = new Rect(body.x, body.y, widths.x, body.height);
            var canvasRect = new Rect(leftRect.xMax + handleW, body.y, widths.y, body.height);
            var rightRect = new Rect(canvasRect.xMax + handleW, body.y, widths.z, body.height);
            // F over the canvas or the 3D view frames there, never the picked row of a list in a column.
            UiKeys.ViewUnderPointer(canvasRect.Contains(Event.current.mousePosition));

            // ── Left sidebar ���─
            // What is scrolled behind the foot is not on the screen for the guide, though it lies inside the sidebar.
            UiLandmarks.Column(UiColumns.OverFoot(leftRect, sideFootHeight));
            GUILayout.BeginArea(leftRect);
            sideScroll = EditorGUILayout.BeginScrollView(sideScroll);
            // The sidebar is a settings column as wide as the user dragged it: its fields fit it (UiFields).
            float outerColumn = UiFields.BeginColumn(widths.x);
            try
            {
                if (ActiveTool == null)
                    UiStatus.Message(UiState.Warning, "Every tab is turned off in Project Settings > Mesh Lab. The model can still be looked at here.");
                using (UiHoldMeter.Part("edit target")) if (ActiveTool != null) UiEditTarget.Draw(ctx.EditTarget, pick: ActiveTool as IUvToolModelPick);
                UiLandmarks.DrawnByWindow(false);
                using (UiHoldMeter.Part("sidebar")) ActiveTool?.OnDrawSidebar();
            }
            finally { UiFields.EndColumn(outerColumn); }
            UiLandmarks.DrawnByWindow(true);
            EditorGUILayout.EndScrollView();
            if (Event.current.type == EventType.Repaint) sideFootHeight = Mathf.Max(0f, leftRect.height - GUILayoutUtility.GetLastRect().yMax);
            UiLandmarks.Column(leftRect);
            DrawSidebarFooter();
            GUILayout.EndArea();

            DrawResizeHandle(new Rect(leftRect.xMax, body.y, handleW, body.height), false, widths, rightSidebar != null);

            // Middle column with explicit Width so it's the first thing to
            // shrink when the window is too narrow.
            UiLandmarks.Column(canvasRect);
            GUILayout.BeginArea(canvasRect);
            // The entries the canvas and the 3D view show, collected on the layout pass and kept for the event that
            // follows it, so a mouse move or a repaint collects them once instead of twice. An event something over the
            // canvas already took (a tab switched, a button pressed) collects them again, as every event did before.
            if (layoutPass || Event.current.type == EventType.Used || !canvasEntriesCollected)
            {
                using (UiHoldMeter.Part("canvas entries")) CollectCanvasEntries();
                canvasEntriesCollected = true;
            }
            using (UiHoldMeter.Part("canvas toolbar")) DrawCanvasToolbar(canvasRect.width);
            using (UiHoldMeter.Part("inspection toolbar")) DrawInspectionToolbar(canvasRect.width);
            canvas.InspectionShading = viewport.Mode;

            // The meshes' list stands at the right of the canvas, behind a divider the user drags: the tool's own
            // (UV2 Transfer: tick, Atlas per mesh, one mesh again) or, with Atlas per mesh, the hub's atlas picker.
            var meshPanel = ActiveTool as IUvToolMeshPanel;
            bool toolMeshPanel;
            using (UiHoldMeter.Part("mesh list")) toolMeshPanel = meshPanel != null && meshPanel.HasMeshPanel;
            bool atlasPerMesh = ctx.RepackPerMesh && ctx.MeshGroupCount(ctx.PreviewLod) > 1;
            // Over a tab's own meshes (reStruct's) the picker picks nothing, in the 3D view or in a flat one, and its lit mesh
            // would read as the part picked in the tab. Said by the layout, for both passes.
            if (layoutPass) pickerHidden = toolOwns3DContent;
            bool showGroupPanel = toolMeshPanel || (atlasPerMesh && !pickerHidden);
            // A mesh picked in a list the model no longer has stops hiding the others (the canvas and 3D view show one
            // mesh whenever one is picked).
            if (!toolMeshPanel && !atlasPerMesh && (ctx.IsolatedMeshGroup >= 0 || ctx.IsolatedMeshGroupKey != null))
            {
                ctx.IsolatedMeshGroup = -1;
                ctx.IsolatedMeshGroupKey = null;
            }
            // The column the canvas and the list share: never past the window's edge, where the list would be cut off.
            float canvasColumn = Mathf.Max(0f, Mathf.Min(canvasRect.width, BodyWidth - canvasRect.x));
            float groupPanelW = showGroupPanel ? MeshGroupPanelWidth(canvasColumn, MeshGroupPanelWanted) : 0f;
            float canvasW = showGroupPanel ? MeshGroupCanvasWidth(canvasColumn, groupPanelW) : canvasColumn;

            // The canvas, the bar under it and the list each stand in an area of their own, at the widths worked out
            // above: a GUILayout group grows to its widest row (the bar's fixed buttons), which pushed the list past the
            // window's edge and laid the canvas out past its column. The slots are taken in the layout, their places read on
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

            float barHeight = Mathf.Min(slotHeight, StatusBarHeight(canvasW));
            GUILayout.BeginArea(new Rect(0f, slotTop, canvasW, slotHeight - barHeight));
            EditorGUILayout.BeginVertical(GUILayout.Width(canvasW), GUILayout.ExpandHeight(true));
            if (canvas3D || UseGeometry2D)
            {
                using (UiHoldMeter.Part("3D view")) DrawViewport();
            }
            else
            {
                // The canvas area always fills the column (with nothing to show the canvas says
                // so on its own ground), so the switch has a place in every state. Its click is taken before the canvas (spot mode eats mouse-downs)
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
            EditorGUILayout.EndVertical();
            GUILayout.EndArea();
            GUILayout.BeginArea(new Rect(0f, slotTop + slotHeight - barHeight, canvasW, barHeight));
            using (UiHoldMeter.Part("status bar")) DrawStatusBar(canvasW);
            GUILayout.EndArea();

            if (showGroupPanel && groupPanelW > 0f)
            {
                GUILayout.BeginArea(new Rect(canvasColumn - groupPanelW, slotTop, groupPanelW, slotHeight));
                using (UiHoldMeter.Part("mesh list"))
                    if (toolMeshPanel)
                    {
                        // The list is the tab's: the guide explains it on the tab's page.
                        UiLandmarks.DrawnByWindow(false);
                        meshPanel.DrawMeshPanel(groupPanelW);
                        UiLandmarks.DrawnByWindow(true);
                    }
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
                UiLandmarks.Column(rightRect);
                UiLandmarks.DrawnByWindow(false);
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
            DrawGuide();
            DrawProgressStrips();
            EndGuide();
        }

        // The strips at the bottom of the window, under whatever tab is shown.
        void DrawProgressStrips()
        {
            float height = ProgressStripsHeight;
            var strips = new Rect(0, position.height - height, position.width, height);
            UiLandmarks.Column(strips);
            UiLandmarks.DrawnByWindow(true);
            GUILayout.BeginArea(strips);
            DrawOwnWorkStrips();
            DrawProgressStrip();
            GUILayout.EndArea();
        }

        internal static float SplitterWidth(float width, bool right)
            => Mathf.Min(6f, Mathf.Max(0, width) / (right ? 2 : 1));

        // The least the canvas is left with by any divider.
        const float DraggedCanvasLeast = 120f;

        /// <summary>
        /// The widths of the sidebar, the canvas and the right column (0 without one) in a window this wide. The right column
        /// gives way first: the canvas keeps <paramref name="canvasLeast"/> while that column has more than its own least.
        /// </summary>
        internal static Vector3 ResolveColumnWidths(float width, float left, float right, bool hasRight, float canvasLeast = UiTheme.CanvasMinWidth)
        {
            float available = Mathf.Max(0, width - SplitterWidth(width, hasRight) * (hasRight ? 2 : 1));
            float minimum = hasRight ? 560f : 340f;
            if (available < minimum) {
                float scale = available / minimum;
                return new Vector3(220 * scale, 120 * scale, hasRight ? UiTheme.RightColumnMinWidth * scale : 0);
            }
            left = Mathf.Clamp(left, 220, Mathf.Min(900, available - DraggedCanvasLeast - (hasRight ? UiTheme.RightColumnMinWidth : 0)));
            right = hasRight ? Mathf.Clamp(right, UiTheme.RightColumnMinWidth, Mathf.Max(UiTheme.RightColumnMinWidth, Mathf.Min(700, available - left - canvasLeast))) : 0;
            return new Vector3(left, available - left - right, right);
        }

        internal static Vector3 ResizeColumns(float width, Vector3 columns, float requested, bool right, bool hasRight)
        {
            float available = width - SplitterWidth(width, hasRight) * (hasRight ? 2 : 1);
            // Growing the right panel must also be able to shrink an overwide
            // left panel, rather than leaving the right splitter stuck at its minimum.
            float left = right ? Mathf.Min(columns.x, available - DraggedCanvasLeast - Mathf.Clamp(requested, UiTheme.RightColumnMinWidth, 700)) : requested;
            return ResolveColumnWidths(width, left, right ? requested : columns.z, hasRight, DraggedCanvasLeast);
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
                var resolved = ResizeColumns(BodyWidth, widths, requested, right, hasRight);
                sideW = resolved.x;
                if (hasRight)
                {
                    rightSideW = resolved.z;
                    // Left narrower by the user's own hand, the canvas stays so.
                    canvasLeast = Mathf.Clamp(resolved.y, DraggedCanvasLeast, UiTheme.CanvasMinWidth);
                }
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
        const float SeenSeconds = .5f;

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
                    true, work.OwnWorkStopping, CancelTooltip(false), work.StopOwnWork);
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
                // One done before it could be seen (a tab reading what it shows) is no news.
                var last = UvProgress.Last;
                if (!last.valid || last.status == UnityEditor.Progress.Status.Succeeded && last.duration < SeenSeconds) return;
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
                string idleText = last.title + "  ·  " + UiNumber.Of(last.duration, "0.0") + "s";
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
            DrawWorkRow(rect, primary, detail, snap.fraction, UiNumber.Of(snap.Elapsed, "0.0") + "s", snap.cancelable, snap.cancelRequested,
                CancelTooltip(UiEscapeStop.Works), UvProgress.RequestCancel);
            // An unknown fraction is a band that moves: keep it moving.
            if (snap.fraction < 0f) Repaint();
        }

        const string CancelLabel = "Cancel";

        /// <summary>
        /// What the strip's Cancel does. <paramref name="escapeStops"/>: the work may hold the editor, when the button cannot
        /// be pressed, and Escape held down stops it here (<see cref="UiEscapeStop"/>).
        /// </summary>
        internal static string CancelTooltip(bool escapeStops) =>
            "Stop this work. It can take a moment to end."
            + (escapeStops ? "\nWhen Unity does not answer and the button cannot be pressed, hold Escape down: it does the same." : "");

        // Work in flight as a row of the strip, a job's and a tab's own run alike: the fill, what runs and where
        // it is, the time it took so far, and Cancel in its slot at the right edge.
        static void DrawWorkRow(Rect rect, string primary, string detail, float fraction, string elapsed, bool cancelable, bool cancelRequested,
            string cancelTooltip, Action cancel)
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
                bool pressed = GUI.Button(btnRect, UiContent.Temp(CancelLabel, cancelTooltip), EditorStyles.miniButton);
                UiLandmarks.Mark(CancelLabel, cancelTooltip, btnRect);
                if (pressed)
                {
                    UiLandmarks.Pressed(CancelLabel);
                    cancel();
                }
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

        string VersionText()
        {
            string text = WindowTitle + " v" + Uv2DataAsset.ToolVersionStr;
            if (!string.IsNullOrEmpty(windowDebugTag) && !IsVersion(windowDebugTag, Uv2DataAsset.ToolVersionStr))
                text += " [" + windowDebugTag + "]";
            return text;
        }

        /// <summary>
        /// The tag of the package's folder is the version itself, whole or cut short, and no commit: written after it, the
        /// version would stand there twice.
        /// </summary>
        internal static bool IsVersion(string tag, string version) => version.StartsWith(tag, StringComparison.Ordinal);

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

        /// <summary>The UV | 3D switch, floating at the bottom centre of the canvas; a narrow canvas has a narrower one.</summary>
        internal static Rect CanvasModeSwitchRect(Rect canvasRect)
        {
            float width = Mathf.Min(180f, canvasRect.width - 16f);
            return new Rect(canvasRect.center.x - width * .5f, canvasRect.yMax - 32f, width, 24f);
        }
        internal static bool CanvasModeSwitchFits(Rect canvasRect) => canvasRect.width >= 72f && canvasRect.height >= 60f;
        static readonly string[] CanvasModeLabels = { "UV", "3D" };
        static readonly string[] CanvasModeTooltips = {
            "Show the UV layout of the model (Tab over the canvas switches the view).",
            "Show the model itself, with what the tab made on it (Tab over the canvas switches the view)."
        };

        void HandleCanvasModeSwitchInput(Rect canvasRect)
        {
            if (!CanvasModeSwitchFits(canvasRect)) return;
            var e = Event.current;
            if (e.type != EventType.MouseDown || e.button != 0) return;
            int hit = SegmentHit(CanvasModeSwitchRect(canvasRect), 2, e.mousePosition);
            if (hit < 0) return;
            UiLandmarks.Pressed(CanvasModeLabels[hit]);
            SetCanvas3D(hit == 1);
            e.Use();
        }

        // Tab over the canvas flips the view, unless a text field has the keyboard.
        void HandleCanvasModeKey(Rect canvasRect)
        {
            var e = Event.current;
            if (e.type != EventType.KeyDown || e.keyCode != KeyCode.Tab || EditorGUIUtility.editingTextField) return;
            if (!canvasRect.Contains(e.mousePosition)) return;
            SetCanvas3D(!canvas3D);
            e.Use();
        }

        void DrawCanvasModeSwitch(Rect canvasRect)
        {
            if (!CanvasModeSwitchFits(canvasRect)) return;
            var rect = CanvasModeSwitchRect(canvasRect);
            DrawSegmented(rect, CanvasModeLabels, canvas3D ? 1 : 0);
            for (int i = 0; i < CanvasModeLabels.Length; i++)
            {
                var half = new Rect(rect.x + i * rect.width / 2f, rect.y, rect.width / 2f, rect.height);
                GUI.Label(half, UiContent.Temp("", CanvasModeTooltips[i]));
                UiLandmarks.Mark(CanvasModeLabels[i], CanvasModeTooltips[i], half);
            }
            if (Event.current.type != EventType.Repaint) return;
            // On a ground of its own, or the lines of the layout run through the words; left out where they do not fit.
            var hint = new Rect(rect.xMax, rect.y, CanvasModeHintWidth, rect.height);
            if (hint.xMax > canvasRect.xMax) return;
            EditorGUI.DrawRect(hint, SegmentTrack);
            GUI.Label(new Rect(hint.x + 6f, hint.y + 4f, hint.width - 6f, 16f), "Tab key",
                new GUIStyle(EditorStyles.miniLabel) { normal = { textColor = new Color(0.6f, 0.62f, 0.66f) } });
        }

        // "Tab key", beside the switch.
        const float CanvasModeHintWidth = 56f;

        // With no mesh shown (every mesh unticked) the canvas stays the UV canvas: its toolbars keep their rows, so the
        // window does not jump as meshes are ticked and unticked.
        bool UseGeometry2D => planarProjection > 0 || LayoutBlockedBy() != null;

        internal const string LayoutNoChannel = "no UVs in this channel";
        internal const string LayoutNoFaces = "lines or points in the model";

        string LayoutBlockedBy() => viewportItems.Count == 0 ? null
            : LayoutBlockedBy(viewportItems, canvas.HasPreviewChannel(ctx, ctx.PreviewUvChannel), inspection, out _);

        /// <summary>
        /// Why the canvas draws the model from the front in place of its UV layout, null while the layout can be shown:
        /// nothing shown has the channel, or <paramref name="mesh"/> has a submesh of lines or points. The quads of a
        /// model imported with Keep Quads are faces and have a layout.
        /// </summary>
        internal static string LayoutBlockedBy(IReadOnlyList<MeshViewport3D.Item> shown, bool hasChannel, MeshInspection inspection, out Mesh mesh)
        {
            mesh = null;
            if (shown.Count == 0) return null;
            if (!hasChannel) return LayoutNoChannel;
            foreach (var item in shown) {
                if (!item.mesh || inspection.OnlyFaces(item.mesh)) continue;
                mesh = item.mesh;
                return LayoutNoFaces;
            }
            return null;
        }

        // The model drawn in place of its layout says why, or it reads as a layout that went missing.
        void DrawLayoutBlockedBy()
        {
            string reason = LayoutBlockedBy(viewportItems, canvas.HasPreviewChannel(ctx, ctx.PreviewUvChannel), inspection, out var mesh);
            string tooltip = mesh ? $"'{mesh.name}' has a submesh of lines or points, which have no UV layout. The model is shown from the front. Untick the mesh to see the layout of the others."
                : $"Nothing shown has UV{ctx.PreviewUvChannel}. The model is shown from the front. Choose another UV channel above the canvas.";
            GUILayout.Label(new GUIContent($"No UV layout: {reason} · XY view", tooltip), EditorStyles.miniLabel);
        }

        static readonly string[] PlanarViews = { "UV layout", "XY", "XZ", "YZ" };

        readonly UiToolbarRows inspectionRows = new UiToolbarRows();

        void DrawInspectionToolbar(float width)
        {
            inspectionRows.Begin(width);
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
            var next = modes[UiToolbar.Popup(selected, names.ToArray(), "Shading",
                "What the surface shows: the model shaded, or its vertex colours, normals, tangents or a UV channel as colours. Only what the meshes have is listed.", 150f)];
            if (next != viewport.Mode) {
                viewport.Mode = next;
                CollectViewportItems();
                if (next >= MeshViewport3D.Shading.UV0 && next <= MeshViewport3D.Shading.UV7 && canvas.HasPreviewChannel(ctx, next - MeshViewport3D.Shading.UV0))
                    OnPreviewChannelChanged(next - MeshViewport3D.Shading.UV0);
                Repaint();
            }
            inspectionRows.Next();
            inspectMesh = UiToolbar.Toggle(inspectMesh, "Inspect", "List what a mesh holds: its size, channels, submeshes and bounds. Ctrl+click a surface to choose the mesh.", 55f);
            inspectionRows.Next();
            DrawUvQualityButton();
            inspectionRows.Next();
            if (!canvas3D) planarProjection = UiToolbar.Popup(planarProjection, PlanarViews, "Flat view",
                "The UV layout, or the model seen straight from the front, the top or the side.", 85f);
            inspectionRows.Next();
            if (UseGeometry2D && !canvas3D && planarProjection == 0)
                DrawLayoutBlockedBy();
            else if (!canvas3D && planarProjection == 0) {
                int mapped = presentOf[(int)MeshViewport3D.Shading.UV0 + Mathf.Clamp(ctx.PreviewUvChannel, 0, 7)];
                if (mapped < viewportItems.Count) GUILayout.Label($"UV{ctx.PreviewUvChannel}: {mapped}/{viewportItems.Count} meshes", EditorStyles.miniLabel);
            }
            if (inspectionRows.End()) Repaint();
            if (canvas3D || UseGeometry2D) topologyPreview.Toolbar(viewportItems, viewport, width);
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

        // The user turned the canvas: this tab opens so from now on.
        void SetCanvas3D(bool on)
        {
            if (ActiveTool != null) canvasOfTab[ActiveTool.ToolId] = on;
            TurnCanvas(on);
        }

        // Which way each tab's canvas was left (true: 3D). A tab not turned yet opens as its work is seen: UV2 Transfer
        // on the UV layout, a pivot, a collider or a LOD level on the model (HubTabInfo.WorksInUv).
        readonly Dictionary<string, bool> canvasOfTab = new Dictionary<string, bool>();

        bool CanvasOfTab(string toolId) => canvasOfTab.TryGetValue(toolId, out bool on) ? on : OpensIn3D(tools.Find(tool => tool.ToolId == toolId));

        /// <summary>
        /// The view a tab opens in while the user has not turned it: the table's word, and for a project's own tab the one
        /// it draws in (IUvTool3D, else its overlay on the UV canvas).
        /// </summary>
        internal static bool OpensIn3D(IUvTool tool)
        {
            var info = HubTabGroups.Info(tool?.ToolId);
            return info != null ? !info.WorksInUv : tool is IUvTool3D;
        }

        void TurnCanvas(bool on)
        {
            if (canvas3D == on) return;
            canvas3D = on;
            viewportSpotPointerValid = false; selectViewportSpotWhenReady = false;
            canvas.ForgetUvSpotPointer();
            // Hover belongs to the view it was picked in; selection carries over.
            canvas.ClearSpotHover();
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
            bool ownContent = ActiveTool is IUvTool3D tool3D && tool3D.Get3DContent(viewportItems);
            if (ownContent != toolOwns3DContent)
            {
                toolOwns3DContent = ownContent;
                Repaint();
            }
            if (ownContent)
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
                // A tab's preview on the model (Baking's result) is seen here as in the Scene view, whose materials the item
                // wears already: without its colours they paint the model white.
                viewportItems.Add(new MeshViewport3D.Item(mesh, matrix, materials) { Worn = PreviewMeshSwaps.Worn(e, mesh) });

                viewportEntries.Add(e);
            }
            placements.Clear();
            PrepareInspectionEntries();
            canvas.EntriesOverride = viewportEntries;
            return viewportItems;
        }

        bool toolOwnsUvContent;
        // The tab shown draws meshes of its own in the 3D view, as the last collection found; whether the atlas picker is left out for it.
        bool toolOwns3DContent, pickerHidden;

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
                    // In Lightmap mode the UV layer's textures show the UVs where the renderer has them in the lightmap, which
                    // their key does not hold: a change of that place (in the content key) draws them again.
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
                    key = (key * 31 + (mesh ? mesh.SessionId() : 0)) * 31 + (entry?.GetHashCode() ?? 0);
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
                key = key * 31 + (texture ? texture.SessionId() : 0);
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
            var key = (item.mesh.SessionId(), entry?.GetHashCode() ?? 0);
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
        void OnPreviewReady()
        {
            if (awaitedShells.Count > 0 && canvas.CurrentPreviewMode == UvCanvasView.PreviewMode.Shells3D) {
                // Only the meshes still waited for are asked, and what they lack goes to the workers.
                int none = 0;
                awaitedShells.RemoveAll(awaited => !awaited.mesh || canvas.ShellColorsReady(ctx, awaited.mesh, awaited.entry, ref none));
                if (awaitedShells.Count == 0) ApplyPreviewMode(UvCanvasView.PreviewMode.Shells3D);
            }
            if (canvas3D && canvas.SpotMode && viewportSpotPointerValid && !canvas.SpotSelectionLocked && !topologyPreview.Active && uvLayer.PickWaits)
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
            bool select = SpotClick(rect, e);
            if (!select && !UvCanvasView.IsSpotInput(e.type)) return;
            viewport.PrepareRect(rect, e.type);
            if (!rect.Contains(e.mousePosition)) {
                viewportSpotPointerValid = false; selectViewportSpotWhenReady = false;
                if (!canvas.SpotSelectionLocked) canvas.ClearSpotHover();
                return;
            }
            if (!canvas.SpotSelectionLocked) {
                viewportSpotPointer = e.mousePosition; viewportSpotPointerValid = true;
                selectViewportSpotWhenReady = select;
                RefreshViewportSpot();
                Repaint(); SceneView.RepaintAll();
            }
            if (e.type == EventType.MouseDown && e.button == 0 && e.clickCount == 2 && canvas.HasSelectedShell) {
                viewportSpotPress = null;
                try { canvas.OnDoubleClickShell?.Invoke(canvas.SelectedShell); }
                catch (Exception ex) { UvtLog.Error($"[3D] Double-click shell focus failed: {ex.Message}"); }
                e.Use();
            }
        }

        // True when the left button came up where it went down. The view turns by a drag with it, as without Spot, so
        // the press itself picks nothing and is left to the view.
        bool SpotClick(Rect rect, Event e)
        {
            if (e.button != 0) return false;
            if (e.type == EventType.MouseDown)
            {
                viewportSpotPress = !e.alt && rect.Contains(e.mousePosition) ? e.mousePosition : (Vector2?)null;
                return false;
            }
            if (e.type != EventType.MouseUp) return false;
            var press = viewportSpotPress;
            viewportSpotPress = null;
            return press.HasValue && (e.mousePosition - press.Value).sqrMagnitude <= SpotClickSlop * SpotClickSlop;
        }

        void Inspect(int item) { inspectedItem = item; Repaint(); }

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
                GUI.Label(rect, UvCanvasView.EmptyWords(ctx), new GUIStyle(EditorStyles.centeredGreyMiniLabel) { alignment = TextAnchor.MiddleCenter, wordWrap = true });
            }
            else
            {
                var e = Event.current;
                viewport.PrepareRect(rect, e.type);
                // The tab first: a click it waits for (a point for the pivot, an element) is its own, also with Pick or Holes of
                // the bar on. It uses such a click, and those two then leave it; every other click reaches them as before.
                if (rect.Contains(e.mousePosition)) (ActiveTool as IUvTool3DInput)?.On3DInput(viewport, e);
                topologyPreview.Input(viewport, e, items);
                if (inspectMesh && e.type == EventType.MouseDown && e.button == 0 && e.control && rect.Contains(e.mousePosition) &&
                    viewport.TryScreenRay(e.mousePosition, out var origin, out var direction)) {
                    if (inspection.Pick(items, origin, direction, out int item, Inspect)) Inspect(item);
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
            UpdateSelectedSidecar();   // the write may have made the file Remove Saved UV2 is about, or emptied it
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
            if (ctx != null) ctx.EditTargetRoot = null;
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
            if (ActiveTool != null) TurnCanvas(CanvasOfTab(ActiveTool.ToolId));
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
            if (!(ActiveTool is IUvToolFbxExport exporter)) { ctx.Assets.ExportFbxPublic(overwriteSource); return; }
            // A save that goes on as a job after this call holds a scope of its own: the previews come back, and the views
            // drop what they read of the old files, once after its last file.
            using (ctx.Assets.PreservePreviewDuringWrite())
            {
                BeforeAssetWrite();
                TryExportToolFbx(exporter, overwriteSource);
            }
        }

        // Get Version from main as a job: git reads the file from the branch on a worker (an LFS file may be fetched, which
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
            string backupAssetPath = MainVersionPath(relativePath);
            string backupPath = System.IO.Path.GetFullPath(backupAssetPath);
            string stagedPath = backupPath + ".tmp";
            string error = null;
            var job = new UiJob("Get version from main")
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

        // Every sidecar of the project, after one question that says how many there are and what goes with them.
        static void NukeAllSidecars()
        {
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
                UiDialogs.Ask("Delete All Sidecars", "There is no sidecar (_uv2data.asset) in this project: nothing to delete.", "OK");
                return;
            }

            string files = MeshValidation.Plural(sidecarPaths.Count, "sidecar", "sidecars");
            if (!UiDialogs.Ask("Delete All Sidecars",
                $"Delete {files} (_uv2data.asset) from this project?\n\n"
                + "Lost with them: the lightmap UVs and collision that are not saved into the FBX files, and the settings Mesh Lab keeps for each model. "
                + "The FBX files and their import settings stay as they are.\n\n"
                + (PostprocessorDefineManager.IsEnabled() ? "Sidecar UV2 Mode stays on: a sidecar is made again when a lightmap UV is saved.\n\n" : "")
                + "There is no Undo.",
                "Delete", "Cancel"))
                return;

            // One pass of the asset database for all of them, not one each.
            var kept = new List<string>();
            AssetDatabase.DeleteAssets(sidecarPaths.ToArray(), kept);
            UvtLog.Info($"[Sidecar] deleted {sidecarPaths.Count - kept.Count} of {files}.");
            if (kept.Count == 0) return;
            UvtLog.Warn("[Sidecar] Unity could not delete: " + string.Join(", ", kept));
            UiDialogs.Ask("Delete All Sidecars", $"{kept.Count} of {files} could not be deleted; the Console lists them. A file may be read-only or locked by version control.", "OK");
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
                // The level the canvas stands on already, pressed after Auto: the Scene view goes back to it.
                ctx.HoldSceneLod(clamped);
                Repaint();
                return;
            }
            canvas.ClearHoverState();
            ctx.HoldSceneLod(clamped);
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
        // Every layer this window put on a renderer: the 3D view asks for each shown renderer on every repaint.
        readonly Dictionary<Renderer, List<PreviewSafetyGuard.MaterialLayer>> lightmapLayers =
            new Dictionary<Renderer, List<PreviewSafetyGuard.MaterialLayer>>();
        Shader lightmapPreviewShader;

        /// <summary>A renderer's authored materials under every preview layer (<see cref="PreviewMaterials.Original"/>).</summary>
        internal static Material[] OriginalPreviewMaterials(Renderer renderer, bool forAssetWrite = false)
            => PreviewMaterials.Original(renderer, forAssetWrite);

        /// <summary>The mesh that this window's lightmap preview replaced with <paramref name="preview"/>; null when it is no copy of this window's.</summary>
        internal Mesh MeshUnderLightmapPreview(Mesh preview)
        {
            foreach (var backup in lightmapBackups)
                if (backup.tempMesh == preview) return backup.origMesh;
            return null;
        }

        /// <summary>Appends every lightmap preview layer this window captured for the renderer.</summary>
        /// <param name="renderer">The renderer whose preview backups are requested.</param>
        /// <param name="layers">The destination list; existing entries are retained.</param>
        internal void CollectLightmapPreviewLayers(Renderer renderer, List<PreviewSafetyGuard.MaterialLayer> layers)
        {
            if (lightmapLayers.TryGetValue(renderer, out var captured)) layers.AddRange(captured);
        }

        // The canvas's island colours, as a mesh holds them: one island has one colour in both views.
        static readonly Color32[] shellPalette = Array.ConvertAll(UvCanvasView.pal, color => (Color32)color);

        void RestorePreviewOverrides()
        {
            // A tab's mesh swaps were laid over the viewport previews: they come off first, so each
            // preview gives back what it found.
            PreviewMeshSwaps.RestoreAll(false);
            canvas.CheckerEnabled = false;
            DropShellPreview();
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

            // The canvas shows by its fill what the preview shows on the model; its strength stays the user's.
            if (newMode != UvCanvasView.PreviewMode.Off) canvas.FillHidden = false;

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

        // The meshes the UV islands preview waits for: their colours are still being worked out.
        readonly List<(Mesh mesh, MeshEntry entry)> awaitedShells = new List<(Mesh, MeshEntry)>();
        PreviewCopies shellCopies;

        void ApplyShellPreview()
        {
            if (!canvas.HasPreviewChannel(ctx, ctx.PreviewUvChannel)) {
                UvtLog.Warn($"[Shells3D] No meshes with UV{ctx.PreviewUvChannel}.");
                return;
            }
            // A transfer takes every preview off by itself before it reads the scene.
            shellCopies ??= new PreviewCopies(ColorShells, PutShellsOn, () => canvas.CurrentPreviewMode == UvCanvasView.PreviewMode.Shells3D,
                ShellColorModelPreview.Restore);
            int atOnce = ShellPreviewColors.VerticesAtOnce;
            foreach (var e in canvas.Entries(ctx)) {
                if (e == null || !e.include || e.renderer == null) continue;
                var mesh = canvas.DisplayMesh(ctx, e);
                if (!mesh || !UvTopology.HasUv(mesh, ctx.PreviewUvChannel) || !SubmeshTopology.OnlyFaces(mesh)) continue;
                if (!canvas.ShellColorsReady(ctx, mesh, e, ref atOnce)) awaitedShells.Add((mesh, e));
                shellCopies.Add(e, mesh);
            }
            // Apply the complete cohort together after background preparation.
            if (awaitedShells.Count > 0) shellCopies.Drop();
            else shellCopies.Start();
        }

        Mesh ColorShells(MeshEntry entry, Mesh mesh)
        {
            var keys = canvas.FaceColorKeys(ctx, mesh, entry);
            if (keys != null) return ShellColorModelPreview.Colored(mesh, shellPalette, keys);
            // Its islands changed since: the whole is made again once they are there.
            shellCopies.Drop();
            awaitedShells.Add((mesh, entry));
            return null;
        }

        void PutShellsOn(List<(MeshEntry entry, Mesh copy)> colored)
        {
            if (colored.Count == 0) return;
            ShellColorModelPreview.ApplyColored(colored.ConvertAll(shell => (shell.entry.renderer, shell.copy)));
            Repaint(); SceneView.RepaintAll();
        }

        internal void DropShellPreview()
        {
            awaitedShells.Clear();
            shellCopies?.Drop();
        }

        PreviewCopies lightmapCopies;

        void ApplyLightmapPreview() => ApplyLightmapPreviewTo(ctx.ForLod(ctx.PreviewLod));

        /// <summary>Shows the entries' meshes with their lightmap, each of those that has one.</summary>
        /// <remarks>
        /// Captures the current materials and mesh for restoration; entries without usable lightmap data are skipped.
        /// Missing shaders or incomplete UV2 data also skip the preview; mesh read and import failures propagate, with
        /// this window's preview taken off and its mode turned off before the next canvas update.
        /// </remarks>
        /// <exception cref="System.InvalidOperationException">
        /// A source mesh has invalid vertex data, or requires a readable fallback but has no model importer.
        /// </exception>
        void ApplyLightmapPreviewTo(List<MeshEntry> entries)
        {
            if (lightmapPreviewShader == null) lightmapPreviewShader = Shader.Find("Unlit/Texture");
            if (lightmapPreviewShader == null) return;
            lightmapCopies ??= new PreviewCopies((entry, mesh) => CreateLightmapPreviewMesh(mesh, entry.renderer.lightmapScaleOffset),
                PutLightmapsOn, () => canvas.CurrentPreviewMode == UvCanvasView.PreviewMode.Lightmap, RestoreLightmapPreviewSafe);
            // Read once: the property makes the whole array anew each time.
            var lightmaps = LightmapSettings.lightmaps;
            foreach (var entry in entries)
            {
                var mesh = ctx.DMesh(entry);
                if (mesh && LightmapOf(entry.renderer, lightmaps)) lightmapCopies.Add(entry, mesh);
            }
            lightmapCopies.Start();
        }

        static Texture2D LightmapOf(Renderer renderer, LightmapData[] lightmaps)
        {
            int index = renderer ? renderer.lightmapIndex : -1;
            return index >= 0 && index < lightmaps.Length ? lightmaps[index]?.lightmapColor : null;
        }

        void PutLightmapsOn(List<(MeshEntry entry, Mesh copy)> copies)
        {
            var lightmaps = LightmapSettings.lightmaps;
            // The copies carry each renderer's place in the lightmap in their UVs: one material for a lightmap shows them all.
            var materials = new Dictionary<Texture2D, Material>();
            foreach (var (entry, copy) in copies)
            {
                var lightmap = LightmapOf(entry.renderer, lightmaps);
                // Taken away while the copies were made.
                if (!lightmap) { DestroyImmediate(copy); continue; }
                if (!materials.TryGetValue(lightmap, out var material))
                    materials[lightmap] = material = new Material(lightmapPreviewShader) { hideFlags = HideFlags.HideAndDontSave, mainTexture = lightmap };
                PutLightmapOn(entry.renderer, copy, material);
            }
            if (lightmapBackups.Count == 0) UvtLog.Warn("[Lightmap] No lightmapped meshes found.");
            Repaint(); SceneView.RepaintAll();
        }

        void PutLightmapOn(Renderer renderer, Mesh copy, Material material)
        {
            var filter = renderer.GetComponent<MeshFilter>();
            var authored = renderer.sharedMaterials;
            lightmapBackups.Add(new LightmapBackup
            {
                renderer = renderer,
                origMaterials = authored,
                meshFilter = filter,
                origMesh = filter != null ? filter.sharedMesh : null,
                tempMesh = copy,
                tempMat = material
            });
            if (!lightmapLayers.TryGetValue(renderer, out var layers)) lightmapLayers[renderer] = layers = new List<PreviewSafetyGuard.MaterialLayer>();
            layers.Add(new PreviewSafetyGuard.MaterialLayer(material, authored));
            PreviewSafetyGuard.AddLightmapPreviewLayer();
            if (filter != null) filter.sharedMesh = copy;
            var shown = new Material[authored.Length];
            for (int i = 0; i < shown.Length; i++) shown[i] = material;
            renderer.sharedMaterials = shown;
        }

        static Mesh CreateLightmapPreviewMesh(Mesh srcMesh, Vector4 so)
        {
            // A mesh without the channel is not copied only to find that out.
            if (srcMesh == null || !UvTopology.HasUv(srcMesh, 1)) return null;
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
            lightmapBackups.Clear(); lightmapLayers.Clear();
            // Last: when putting the copies on failed half way, some of them stood on the renderers until here.
            lightmapCopies?.Drop();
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

        // The selection's UV2 sidecar is looked for a few ms an editor tick; Remove Saved UV2 shows once it is found.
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

        // The button over the canvas and UV2 Transfer's of the same name are one action (SavedUv2Removal).
        void ResetSelectedUv2()
        {
            if (string.IsNullOrEmpty(selectedSidecarPath) || string.IsNullOrEmpty(selectedFbxPath))
                return;

            // Every file of the model shown, else the one found under the selected object.
            var files = SavedUv2Removal.Files(SidecarStore.FbxPaths(ctx.MeshEntries));
            if (!files.Contains(selectedFbxPath)) files = SavedUv2Removal.Files(new[] { selectedFbxPath });
            // Taken away meanwhile, by a pull: the bar only has not heard of it.
            if (files.Count == 0) { UpdateSelectedSidecar(); return; }
            string busy = UiJob.BusyReason;
            if (busy != null) ShowNotification(new GUIContent(busy));
            else if (SavedUv2Removal.Ask(ctx, files, ctx.UnsavedIn(files)) && !SavedUv2Removal.Start(ctx, files))
                ShowNotification(new GUIContent(SavedUv2Removal.NotStarted));
        }

        // The saved UV2 went, by the button over the canvas or the tab's own. shown: of the model shown, read again by now.
        void AfterSavedUv2Removed(bool shown)
        {
            if (shown)
            {
                if (ActiveTool is UvTransferWorkflow workflow) workflow.AfterSavedUv2Removed();
                else ActiveTool?.OnRefresh();
                InvalidateViewportCaches();
                ctx.PostResetColoring = true;
            }
            UpdateSelectedSidecar();
            Repaint();
        }

        // The user takes next over the work that is in no file yet; a tab whose work goes on there keeps it.
        void DropUnsaved(GameObject next) => DropUnsaved(tool => !WorksOn(tool, next));

        void DropUnsaved(Predicate<IUvTool> goes)
        {
            foreach (var tool in tools)
                if (HeldBy(tool) != null && goes(tool)) ((IUvToolUnsaved)tool).DropUnsaved();
        }

        // Only the work HeldOnModel names: next takes the shown model's place, and the rest goes on without it.
        void DropUnsavedOnModel(GameObject next)
        {
            var shown = ShownModel;
            DropUnsaved(tool => GoesWithModel(tool, shown, next));
        }
    }
}
