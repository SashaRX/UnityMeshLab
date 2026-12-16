using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>
    /// The Remesh &amp; Bake tab: source selection, per-stage settings and buttons, the
    /// right-sidebar previews and the save action. The stage work itself lives in
    /// <see cref="RemeshPipeline"/>, the export in <see cref="RemeshExporter"/>.
    /// </summary>
    [MeshLabTool("remesh_bake", MeshLabLibraries.Remesh, MeshLabLibraries.Baking, MeshLabLibraries.Assets)]
    internal sealed class RemeshBakeTool : MeshLabTab, IUvToolRightSidebar, IUvTool3D, IUvTool3DInput, IUvToolUvContent, IUvToolWindowPreferences, IUvToolFbxExport
    {
        public override string ToolName => "Remesh & Bake";
        public override string ToolId => "remesh_bake";
        public override int ToolOrder => 35;

        // Settings survive domain reloads and tab switches so a tuned pipeline
        // does not silently reset to defaults between runs.
        const string SettingsKey = "MeshLab.RemeshBake.Settings";

        static readonly string[] SampleNames = { "1 (off)", "4 (2×2)", "9 (3×3)", "16 (4×4)" };
        static readonly int[] SampleCounts = { 1, 4, 9, 16 };

        GameObject source, lastSelection;
        readonly RemeshSettings settings = new RemeshSettings();
        readonly RemeshPipeline pipeline = new RemeshPipeline();
        readonly RemeshCaptureHighlight highlight = new RemeshCaptureHighlight();
        bool highlightCapture;
        internal bool highlightFilterPreview;
        bool highlightQueued;
        readonly RemeshPreview previews = new RemeshPreview();
        readonly RemeshPreview.Data previewData = new RemeshPreview.Data();
        string saveStatus;
        UvToolContext ctx;
        // The result mesh as a canvas entry: one stable instance so the canvas's hover
        // and selection survive repaints; its mesh follows the pipeline.
        readonly MeshEntry resultEntry = new MeshEntry { include = true };
        readonly List<MeshEntry> sourceEntries = new List<MeshEntry>();
        readonly List<Renderer> sourceRenderers = new List<Renderer>();
        readonly List<Mesh> ownedSourceMeshes = new List<Mesh>();
        readonly Dictionary<Mesh, Mesh> readableSourceMeshes = new Dictionary<Mesh, Mesh>();
        GameObject previewSourceRoot;
        bool sourcePreviewDirty = true, previewLod0Only;
        bool sourcePreviewQueued;
        string sourcePreviewError;
        internal GameObject Source => source;
        readonly PreviewWork<TriangleBvh> syntheticPickWork = new PreviewWork<TriangleBvh>("[Remesh] Cap picking");
        RemeshNative.IndexedMesh syntheticPickInput;
        float maximumClosureArea;

        [Serializable]
        sealed class WindowSettings
        {
            public bool highlightFilterPreview;
            public float maximumClosureArea;
        }

        public RemeshBakeTool()
        {
            string json = EditorPrefs.GetString(SettingsKey, "");
            if (!string.IsNullOrEmpty(json)) {
                var restored = RemeshSettings.FromSavedJson(json);
                if (restored != null) settings = restored;
            }
            var window = MeshLabWindowPreferences.Load<WindowSettings>("RemeshBake");
            highlightFilterPreview = window.highlightFilterPreview;
            maximumClosureArea = Mathf.Max(0,window.maximumClosureArea);
            previews.RestoreWindowSettings();
            pipeline.Changed = () => { saveStatus = null; Repaint(); };
        }

        void IUvToolWindowPreferences.SaveWindowPreferences() => SaveSettings();

        internal void SaveSettings()
        {
            EditorPrefs.SetString(SettingsKey, JsonUtility.ToJson(settings));
            MeshLabWindowPreferences.Save("RemeshBake", new WindowSettings {
                highlightFilterPreview = highlightFilterPreview, maximumClosureArea = maximumClosureArea });
            previews.SaveWindowSettings();
        }

        protected override void OnActivated()
        {
            ctx = Context;
            FollowSelection();
            FollowSelectionChanges(FollowSelection, true);
            EditorApplication.hierarchyChanged -= InvalidateSourcePreview;
            EditorApplication.hierarchyChanged += InvalidateSourcePreview;
            previews.RequestRepaint = () => Repaint();
            // Result/preview objects carry HideAndDontSave, so they survive scene loads but
            // would leak across a domain reload once this instance is discarded.
            AssemblyReloadEvents.beforeAssemblyReload -= SaveSettingsAndClear;
            AssemblyReloadEvents.beforeAssemblyReload += SaveSettingsAndClear;
        }
        // Leaving the tab gives back what showing it needs: the source preview, the Scene paint, the selection
        // watch. A run goes on behind the next tab and keeps its stages; the window closing or a script reload ends it.
        protected override void OnDeactivating()
        {
            FollowSelectionChanges(FollowSelection, false);
            SaveSettings();
            syntheticPickWork.Dispose(); syntheticPickInput = null;
            highlight.Dispose();
            QueueHighlight(RebuildHighlight, false);
            highlightQueued = false;
            EditorApplication.hierarchyChanged -= InvalidateHighlight;
            EditorApplication.hierarchyChanged -= InvalidateSourcePreview;
            ClearSourcePreview();
        }

        protected override void OnClosing()
        {
            AssemblyReloadEvents.beforeAssemblyReload -= SaveSettingsAndClear;
            SaveSettingsAndClear();
        }

        // ── A run behind another tab: the hub's strip shows it and cancels it ──

        protected override bool OwnWork => pipeline.IsRunning;
        protected override float OwnWorkProgress => RunProgress;
        protected override string OwnWorkWords => pipeline.RunningStage is RemeshPipeline.Stage stage ? StageWords(stage) : null;

        static string StageWords(RemeshPipeline.Stage stage) =>
            stage == RemeshPipeline.Stage.Prepare ? "Prepare" : StageTitles[(int)stage];
        protected override bool OwnWorkCancelling => pipeline.IsRunning && !pipeline.CanCancel;
        protected override void CancelOwnWork()
        {
            if (pipeline.CanCancel) pipeline.Cancel();
        }

        // Selection.selectionChanged is a static delegate field, so the one place that
        // writes it is static too; remove-then-add keeps the subscription single.
        static void FollowSelectionChanges(Action handler, bool follow)
        {
            Selection.selectionChanged -= handler;
            if (follow) Selection.selectionChanged += handler;
        }

        void SaveSettingsAndClear()
        {
            SaveSettings();
            previews.Dispose();
            pipeline.Dispose();
            syntheticPickWork.Dispose(); syntheticPickInput = null;
            highlight.Dispose();
            QueueHighlight(RebuildHighlight, false);
            highlightQueued = false;
            EditorApplication.hierarchyChanged -= InvalidateHighlight;
            EditorApplication.hierarchyChanged -= InvalidateSourcePreview;
            ClearSourcePreview();
        }

        // Source root follows the hierarchy selection, as the status text asks. A pick
        // made in the field holds until the selection changes, also across tab
        // switches. A LOD child resolves to its LODGroup so the bake keeps the
        // LOD0-only contract. Selections without a mesh or skinned renderer (lights,
        // cameras) and selections made during a bake leave the source as is.
        internal void FollowSelection()
        {
            var selected = Selection.activeGameObject;
            if (selected == lastSelection) return;
            lastSelection = selected;
            if (!selected || pipeline.IsRunning) return;
            var group = selected.GetComponentInParent<LODGroup>();
            var root = group ? group.gameObject : selected;
            if (!root.GetComponentInChildren<MeshRenderer>() && !root.GetComponentInChildren<SkinnedMeshRenderer>()) return;
            SetSource(root);
            Repaint();
        }
        internal void SetSource(GameObject root)
        {
            if (source == root) return;
            source = root;
            InvalidateSourcePreview();
        }

        void InvalidateSourcePreview() { sourcePreviewDirty = true; InvalidateHighlight(); Repaint(); }

        internal void ClearSourcePreview()
        {
            QueueSourcePreview(false);
            sourcePreviewQueued = false;
            sourcePreviewBuild?.Dispose();
            sourcePreviewBuild = null;
            ClearSourceMeshes();
        }

        // The copies go a few an editor tick (8,458 of them held the tab's leaving 570 ms).
        void ClearSourceMeshes()
        {
            foreach (var mesh in ownedSourceMeshes) if (mesh) UiDestroyLater.Destroy(mesh);
            ownedSourceMeshes.Clear(); sourceEntries.Clear(); sourceRenderers.Clear();
            readableSourceMeshes.Clear();
            previewData.sourceVertices = previewData.sourceTriangles = 0;
            previewSourceRoot = null; sourcePreviewDirty = true;
            sourcePreviewError = null;
        }

        void EnsureSourcePreview()
        {
            var root = source ? source : pipeline.CapturedSource;
            if (!sourcePreviewDirty && root == previewSourceRoot && settings.lod0Only == previewLod0Only) return;
            if (Event.current != null) {
                // MeshAccess may need an importer round trip. Never reimport or
                // bake a skin during Layout/Repaint, where failure breaks GUI state.
                if (root != previewSourceRoot || settings.lod0Only != previewLod0Only) ClearSourcePreview();
                if (!sourcePreviewQueued) {
                    sourcePreviewQueued = true;
                    QueueSourcePreview(true);
                }
                return;
            }
            ClearSourcePreview();
            using var build = SourcePreviewSteps();
            bool more = true;
            while (more) more = build.MoveNext();
        }

        void QueueSourcePreview(bool queued)
        {
            if (!queued) { sourcePreviewTicks?.Cancel(); return; }
            sourcePreviewTicks ??= new UiPreviewScheduler.Work(RebuildSourcePreview);
            sourcePreviewTicks.Schedule();
        }

        // A source's preview is read a few renderers an editor tick (a large root's 560–1,210 ms in one tick before).
        IEnumerator<bool> sourcePreviewBuild;
        UiPreviewScheduler.Work sourcePreviewTicks;

        UiPreviewScheduler.Result RebuildSourcePreview(long until)
        {
            if (EditorApplication.isCompiling || EditorApplication.isUpdating) return UiPreviewScheduler.Result.Wait;
            if (sourcePreviewBuild == null) sourcePreviewBuild = SourcePreviewSteps();
            var build = sourcePreviewBuild;
            bool more;
            try {
                do more = build.MoveNext();
                while (more && sourcePreviewBuild == build && System.Diagnostics.Stopwatch.GetTimestamp() < until);
            }
            catch (Exception ex) {
                // Said in the tab and in the log, never an empty preview without a word, nor a retry every tick.
                UvtLog.Error("[Remesh] Source preview: " + ex.Message);
                var root = previewSourceRoot;
                ClearSourcePreview();
                previewSourceRoot = root; previewLod0Only = settings.lod0Only; sourcePreviewDirty = false;
                sourcePreviewError = ex.Message;
                Repaint();
                return UiPreviewScheduler.Result.Done;
            }
            if (sourcePreviewBuild != build) return UiPreviewScheduler.Result.Continue;
            if (!more) {
                build.Dispose();
                sourcePreviewBuild = null;
                sourcePreviewQueued = false;
            }
            Repaint();
            return more ? UiPreviewScheduler.Result.Continue : UiPreviewScheduler.Result.Done;
        }

        // The entries are shown once every renderer is read: never a part of a source.
        IEnumerator<bool> SourcePreviewSteps()
        {
            var root = source ? source : pipeline.CapturedSource;
            ClearSourceMeshes();
            previewSourceRoot = root; previewLod0Only = settings.lod0Only; sourcePreviewDirty = false;
            if (!root) yield break;
            var renderers = new List<Renderer>();
            foreach (bool step in RemeshSource.CollectRendererSteps(root, settings.lod0Only, renderers)) yield return step;
            var entries = new List<MeshEntry>();
            var read = new List<Renderer>();
            int vertices = 0, triangles = 0;
            foreach (var renderer in renderers) {
                string error = ReadSourcePreview(renderer, entries, read, ref vertices, ref triangles);
                if (error != null) {
                    // Do not retain a partial preview or retry this failure every repaint.
                    ClearSourceMeshes();
                    previewSourceRoot = root; previewLod0Only = settings.lod0Only; sourcePreviewDirty = false;
                    sourcePreviewError = error;
                    yield break;
                }
                yield return true;
            }
            sourceEntries.AddRange(entries);
            sourceRenderers.AddRange(read);
            previewData.sourceVertices = vertices;
            previewData.sourceTriangles = triangles;
        }

        string ReadSourcePreview(Renderer renderer, List<MeshEntry> entries, List<Renderer> read, ref int vertices, ref int triangles)
        {
            try {
                if (!renderer) return null;
                Mesh mesh = ReadSourcePreviewMesh(renderer);
                if (!mesh || mesh.vertexCount == 0) return null;
                if (!mesh.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.Position))
                    throw new InvalidOperationException($"Mesh '{mesh.name}' has no Position vertex component.");
                // Preview copies never substitute meshes in the scene's renderers.
                entries.Add(new MeshEntry { originalMesh = mesh, fbxMesh = mesh, previewTexture = SourcePreviewTexture(renderer) });
                read.Add(renderer);
                vertices += mesh.vertexCount;
                triangles += TriangleCount(mesh);
                return null;
            }
            catch (Exception ex) when (ex is InvalidOperationException || ex is ArgumentException) {
                return ex.Message;
            }
        }

        Mesh ReadSourcePreviewMesh(Renderer renderer)
        {
            if (renderer is SkinnedMeshRenderer skin) {
                var posed = new Mesh { name = skin.sharedMesh.name, hideFlags = HideFlags.HideAndDontSave };
                ownedSourceMeshes.Add(posed);
                // The same posed bake as the capture, so the preview shows the pose the
                // remesh will see; Get3DContent applies the renderer matrix once.
                SkinnedMeshPose.Bake(skin, posed);
                CopySkinAttributes(skin.sharedMesh, posed);
                return posed;
            }
            var filter = renderer.GetComponent<MeshFilter>();
            var original = filter ? filter.sharedMesh : null;
            if (!original) return null;
            if (readableSourceMeshes.TryGetValue(original, out var shared)) return shared;
            // Static prefab instances share geometry; only a skinned pose belongs to an individual renderer.
            var mesh = MeshAccess.Readable(original, out bool isCopy);
            if (isCopy) ownedSourceMeshes.Add(mesh);
            readableSourceMeshes.Add(original, mesh);
            return mesh;
        }

        static void CopySkinAttributes(Mesh sourceMesh, Mesh posed)
        {
            // BakeMesh supplies deformed channels, but omits authored skin attributes.
            var authored = MeshAccess.Readable(sourceMesh, out bool authoredCopy);
            try {
                posed.bindposes = authored.bindposes;
                using (var counts = authored.GetBonesPerVertex())
                using (var weights = authored.GetAllBoneWeights())
                    if (weights.Length > 0) posed.SetBoneWeights(counts, weights);
            }
            finally { if (authoredCopy) UnityEngine.Object.DestroyImmediate(authored); }
        }

        static Texture SourcePreviewTexture(Renderer renderer)
        {
            foreach (var material in renderer.sharedMaterials)
                if (material && material.HasProperty("_MainTex") && material.mainTexture) return material.mainTexture;
            return null;
        }

        static int TriangleCount(Mesh mesh)
        {
            int count = 0;
            for (int sub = 0; sub < mesh.subMeshCount; ++sub)
                if (mesh.GetTopology(sub) == MeshTopology.Triangles) count += (int)mesh.GetIndexCount(sub) / 3;
            return count;
        }
        // Hub context (LODGroup selection, Undo) does not feed this tool: the source
        // snapshot is captured when the remesh stage runs, so a running bake must not be cancelled here.
        public override void OnRefresh() { InvalidateSourcePreview(); }
        public override void OnDrawToolbarExtra()
        {
            if (!previews.IsSource && MeshUvState.IsDraft(previews.DisplayMesh(previewData)))
                GUILayout.Label(new GUIContent("Draft UV0", "Temporary normalized XY; unwrap before UV-dependent processing or baking."), EditorStyles.miniLabel);
        }
        public override void OnDrawStatusBar() { GUILayout.Label(Status, EditorStyles.miniLabel); }
        // The canvas's UV mode shows the selected stage, including the source before
        // any stages run, and the result's atlas once Normals & UV ran: the same
        // shells, wire, border and spot picking as any mesh, over the baked base color
        // (checker when the canvas asks for it). "Islands" tints every UV shell.
        public override IEnumerable<UvCanvasView.FillModeEntry> GetFillModes()
        {
            yield return new UvCanvasView.FillModeEntry { name = "Islands", drawCallback = DrawFillIslands };
            yield return new UvCanvasView.FillModeEntry { name = "None", drawCallback = null };
        }

        public bool GetUvContent(List<MeshEntry> entries)
        {
            SyncPreviewData();
            if (previews.IsSource) { entries.AddRange(sourceEntries); return true; }
            var mesh = previews.DisplayMesh(previewData);
            // A captured stage without UVs is still this tool's content. Do not
            // silently fall back to the source LOD behind the user's chosen stage.
            if (!mesh) return pipeline.Nodes.Count > 0;
            resultEntry.originalMesh = resultEntry.fbxMesh = mesh;
            resultEntry.previewTexture = mesh == pipeline.ResultMesh ? pipeline.BaseColorPreview : null;
            entries.Add(resultEntry);
            return true;
        }

        void DrawFillIslands(UvCanvasView cv, float cx, float cy, float sz, Mesh mesh, MeshEntry entry)
        {
            if (ctx == null) return;
            var uvs = cv.RdUvCached(mesh, ctx.PreviewUvChannel);
            var tri = cv.GetTrianglesCached(mesh);
            if (uvs == null || tri == null) return;
            int hover = cv.HasHoveredShell && cv.HoveredShell.meshEntry == entry ? cv.HoveredShell.shellId : -1;
            int selected = cv.HasSelectedShell && cv.SelectedShell.meshEntry == entry ? cv.SelectedShell.shellId : -1;
            cv.GlFillSh(ctx, cx, cy, sz, mesh, tri.Length / 3, uvs.Length, entry, hover, selected, null);
        }
        public override void OnSceneGUI(SceneView sv)
        {
            if (!highlightCapture || !source) return;
            EnsureHighlight();
            highlight.Draw();
        }

        string Status => saveStatus ?? pipeline.Status;

        // Scene paint of the capture: what the filters keep and drop, before any stage runs.
        void DrawHighlightToggle()
        {
            bool on = UiFields.Check("Highlight in Scene",
                "Paint the source in the Scene view as the remesh stage will see it: green = captured, orange = dropped as a small part, " +
                "red = dropped as a rod, grey = renderer excluded (LOD1+, collision, disabled). Follows the filter sliders live.", highlightCapture);
            if (on != highlightCapture) {
                highlightCapture = on;
                if (on) { EditorApplication.hierarchyChanged -= InvalidateHighlight; EditorApplication.hierarchyChanged += InvalidateHighlight; }
                else { EditorApplication.hierarchyChanged -= InvalidateHighlight; if (!highlightFilterPreview) highlight.Clear(); }
                SceneView.RepaintAll();
            }
            if (!highlightCapture) return;
            // The paint follows the filter sliders live: a changed key repaints the Scene,
            // which rebuilds the highlight lazily in OnSceneGUI.
            if (highlight.Key != RemeshCaptureHighlight.KeyFor(source, settings)) SceneView.RepaintAll();
            using (new EditorGUI.IndentLevelScope()) {
                if (highlight.Error != null) UiStatus.Message(UiState.Warning, highlight.Error);
                else if (!string.IsNullOrEmpty(highlight.Summary)) EditorGUILayout.LabelField(highlight.Summary, EditorStyles.wordWrappedMiniLabel);
                EditorGUILayout.LabelField("green captured · orange small part · red rod · grey excluded", EditorStyles.centeredGreyMiniLabel);
                if (UiActions.Button("Refresh highlight", "Paint the capture again.")) { InvalidateHighlight(); }
            }
        }

        void InvalidateHighlight() { highlight.Clear(); SceneView.RepaintAll(); }

        void EnsureHighlight()
        {
            var root = source ? source : pipeline.CapturedSource;
            if (!root || highlightQueued || highlight.Key == RemeshCaptureHighlight.KeyFor(root, settings)) return;
            // Capture once after a selection/settings change, outside IMGUI drawing.
            highlight.Clear();
            highlightQueued = true;
            QueueHighlight(RebuildHighlight, true);
        }

        static void QueueHighlight(EditorApplication.CallbackFunction rebuild, bool queued)
        {
            EditorApplication.delayCall -= rebuild;
            if (queued) EditorApplication.delayCall += rebuild;
        }

        void RebuildHighlight()
        {
            highlightQueued = false;
            if (!highlightCapture && !highlightFilterPreview) return;
            highlight.Build(source ? source : pipeline.CapturedSource, settings);
            Repaint(); SceneView.RepaintAll();
        }

        public void OnDrawRightSidebar()
        {
            SyncPreviewData();
            if (sourcePreviewQueued) EditorGUILayout.LabelField("Preparing source preview…", EditorStyles.wordWrappedMiniLabel);
            if (sourcePreviewError != null) {
                UiStatus.Message(UiState.Warning, sourcePreviewError);
                if (GUILayout.Button("Retry source preview")) InvalidateSourcePreview();
            }
            previews.Draw(previewData);
            DrawSyntheticFaceSelection();
            using (new EditorGUI.DisabledScope(!previews.IsSource)) {
                bool on = EditorGUILayout.ToggleLeft(new GUIContent("Part filter highlight",
                    "Source preview: green kept, orange removed by size, red removed by thickness. Follows the Remesh filter settings, including fully removed hierarchy nodes."), highlightFilterPreview);
                if (on != highlightFilterPreview) { highlightFilterPreview = on; Repaint(); }
            }
            if (highlightFilterPreview && previews.IsSource) {
                EnsureHighlight();
                EditorGUILayout.LabelField("green kept · orange small · red thin", EditorStyles.wordWrappedMiniLabel);
                if (highlight.Error != null) UiStatus.Message(UiState.Warning, highlight.Error);
                else EditorGUILayout.LabelField(highlightQueued ? "Preparing filter preview…" : highlight.Summary, EditorStyles.wordWrappedMiniLabel);
            }
        }

        void SyncPreviewData()
        {
            if (pipeline.Nodes.Count == 0) previews.Show(RemeshPreview.Stage.Source);
            if (previews.IsSource) EnsureSourcePreview();
            previewData.meshes[(int)RemeshPreview.Stage.Source] = pipeline.SourceMesh;
            previewData.meshes[(int)RemeshPreview.Stage.Remesh] = pipeline.VoxelMesh;
            previewData.meshes[(int)RemeshPreview.Stage.Simplified] = pipeline.SimplifiedMesh;
            previewData.meshes[(int)RemeshPreview.Stage.Result] = pipeline.ResultMesh;
            previewData.meshes[(int)RemeshPreview.Stage.Closure] = pipeline.ClosureMesh;
            previewData.closureRims = pipeline.ClosureRims;
            previewData.closurePatchFaces = pipeline.ClosurePatchFaces;
            previewData.closureContourNames = pipeline.ClosureContourNames;
            previewData.closureContourEdges = pipeline.ClosureContourEdges;
            previewData.closureContourColors = pipeline.ClosureContourColors;
            previewData.closureContourReasons = pipeline.ClosureContourReasons;
            previewData.closureContourInfo = pipeline.ClosureContourInfo;
            previewData.closureSummary = pipeline.ClosureSummary;
            previewData.closureSelectionWarning = pipeline.ClosureSelectionWarning;
            previewData.closureLoopRanges = pipeline.ClosureLoopRanges;
            previewData.closureReady = pipeline.Has(RemeshPipeline.Stage.Prepare);
            previewData.closureStale = pipeline.IsStale(RemeshPipeline.Stage.Prepare, settings, source);
            previewData.geometry = pipeline.Geometry; previewData.maps = pipeline.Maps; previewData.baseColor = pipeline.BaseColorPreview;
            previewData.trimMask = pipeline.TrimMaskMesh;
            previewData.syntheticMask = pipeline.SyntheticMaskMesh;
            previewData.syntheticLabels = pipeline.Primary?.syntheticFaces;
            previewData.spaceToWorld = pipeline.PreviewSpaceToWorld;
            // Live from the current settings so the cage preview reflects projection
            // distance changes before a re-bake; zero until a source snapshot exists.
            previewData.cageDistance = pipeline.SourceDiagonal * settings.projectionDistance;
            previewData.cageSmoothing = settings.cageSmoothing;
            previewData.cageFit = settings.cageFit && settings.sourceShape == RemeshShape.LOD0;
            previewData.sourceBackfaces = settings.sourceBackfaces;
            previewData.source = pipeline.Primary != null ? pipeline.ProjectionSource(pipeline.Primary, settings.bakeFilteredParts) : null;
            previewData.twoSided = pipeline.Primary?.twoSided ?? false;
            previewData.remeshReady = pipeline.Has(RemeshPipeline.Stage.Remesh);
            previewData.simplifyReady = pipeline.Has(RemeshPipeline.Stage.Simplify);
            previewData.unwrapReady = pipeline.Has(RemeshPipeline.Stage.Unwrap);
            previewData.bakeReady = pipeline.Has(RemeshPipeline.Stage.Bake);
            previewData.remeshStale = previewData.closureStale || pipeline.IsStale(RemeshPipeline.Stage.Remesh, settings, source);
            previewData.simplifyStale = previewData.remeshStale || pipeline.IsStale(RemeshPipeline.Stage.Simplify, settings, source);
            previewData.unwrapStale = previewData.simplifyStale || pipeline.IsStale(RemeshPipeline.Stage.Unwrap, settings, source);
            previewData.bakeStale = previewData.unwrapStale || pipeline.IsStale(RemeshPipeline.Stage.Bake, settings, source);
            previewData.runningStage = pipeline.RunningStage;
            previewData.progress = pipeline.IsRunning && UvProgress.Current.active ? UvProgress.Current.fraction : -1;
        }

        // The shared 3D canvas shows the selected pipeline stage (in capture space) with
        // the right sidebar's surface and overlay toggles. Source shows the original
        // hierarchy with all UV channels, also before any stage runs.
        // The placements of the source's transforms during one Get3DContent, each read once.
        readonly Dictionary<Transform, Matrix4x4?> sourcePlacements = new Dictionary<Transform, Matrix4x4?>();

        public bool Get3DContent(List<MeshViewport3D.Item> items)
        {
            SyncPreviewData();
            if (previews.IsSource) {
                if (highlightFilterPreview) {
                    EnsureHighlight();
                    if (highlight.FillPreview(items)) return true;
                }
                var previewRoot = previewSourceRoot ? previewSourceRoot.transform : null;
                sourcePlacements.Clear();
                for (int i = 0; i < sourceEntries.Count; ++i) {
                    var renderer = sourceRenderers[i];
                    // Only the level the hub's LOD row shows, as the Scene view does.
                    if (renderer && (ctx == null || !ctx.OutsidePreviewLod(renderer))) items.Add(new MeshViewport3D.Item(sourceEntries[i].originalMesh,
                        PreviewSpace.LocalToRoot(renderer.transform, previewRoot, sourcePlacements), renderer.sharedMaterials));
                }
                sourcePlacements.Clear();
                // A level the source does not take (LOD0 only) shows the model's own meshes of it.
                return items.Count > 0 || sourceEntries.Count == 0;
            }
            return previews.Fill3D(previewData, items);
        }

        public void OnDraw3D(MeshViewport3D view) => previews.Overlay3D(previewData, view);

        void DrawSyntheticFaceSelection()
        {
            var node = pipeline.Primary;
            if (!previews.ShowsSyntheticFaces || node?.syntheticFaces == null) return;
            EnsureSyntheticPicking(node);
            int selected = 0, synthetic = 0, mixed = 0;
            for (int f = 0; f < node.syntheticFaces.Length; ++f) {
                if (node.selectedSyntheticFaces[f]) ++selected;
                if (node.syntheticFaces[f] > 0) ++synthetic;
                else if (node.syntheticFaces[f] < 0) ++mixed;
            }
            EditorGUILayout.LabelField($"{synthetic} closure · {mixed} mixed · {selected} selected", EditorStyles.wordWrappedMiniLabel);
            // The save job reads the nodes' meshes and maps: nothing here changes them while it runs.
            using (new EditorGUI.DisabledScope(pipeline.IsRunning || Busy)) {
                maximumClosureArea = Mathf.Max(0,EditorGUILayout.FloatField(new GUIContent("Max region area (m²)","Select connected masked regions by their total surface area in model coordinates, not by triangle count. Mixed regions require manual inspection."),maximumClosureArea));
                if (GUILayout.Button("Select closure regions by area")) {
                    Array.Clear(node.selectedSyntheticFaces,0,node.selectedSyntheticFaces.Length);
                    var regions = node.syntheticRegions;
                    for (int r = 0; r < regions.faces.Count; ++r) {
                        if (regions.labels[r] > 0 && regions.areas[r] <= maximumClosureArea) {
                            foreach (int f in regions.faces[r]) node.selectedSyntheticFaces[f] = true;
                        }
                    }
                    pipeline.RebuildSyntheticPreview();
                }
                if (GUILayout.Button("Select closure faces")) {
                    for (int f = 0; f < node.syntheticFaces.Length; ++f) node.selectedSyntheticFaces[f] = node.syntheticFaces[f] > 0;
                    pipeline.RebuildSyntheticPreview();
                }
                if (GUILayout.Button("Clear face selection")) {
                    Array.Clear(node.selectedSyntheticFaces, 0, node.selectedSyntheticFaces.Length);
                    pipeline.RebuildSyntheticPreview();
                }
                using (new EditorGUI.DisabledScope(selected == 0)) if (GUILayout.Button("Remove selected closure faces")) {
                    previews.Invalidate();
                    try { pipeline.RemoveSelectedSyntheticFaces(); }
                    catch (InvalidOperationException ex) { saveStatus = ex.Message; }
                }
                using (new EditorGUI.DisabledScope(ReferenceEquals(node.simplified, node.completeSimplified)))
                    if (GUILayout.Button("Restore removed faces")) { previews.Invalidate(); pipeline.RestoreSyntheticFaces(); }
            }
        }

        void EnsureSyntheticPicking(RemeshPipeline.Node node)
        {
            if (node.syntheticPickBvh != null || ReferenceEquals(syntheticPickInput, node.simplified)) return;
            var input = node.simplified; syntheticPickInput = input;
            syntheticPickWork.Enqueue(() => token => { token.ThrowIfCancellationRequested(); return new TriangleBvh(input.positions, input.indices); },
                bvh => {
                    if (ReferenceEquals(node.simplified, input)) node.syntheticPickBvh = bvh;
                    Repaint();
                });
        }

        void IUvTool3DInput.On3DInput(MeshViewport3D view, Event input)
        {
            var node = pipeline.Primary;
            if (pipeline.IsRunning || !previews.ShowsSyntheticFaces || node?.syntheticPickBvh == null ||
                input.type != EventType.MouseDown || input.button != 0 || !input.shift || input.alt || input.control ||
                !view.TryScreenRay(input.mousePosition, out var origin, out var direction)) return;
            var inverse = pipeline.PreviewSpaceToWorld.inverse;
            var hit = node.syntheticPickBvh.Raycast(inverse.MultiplyPoint3x4(origin), inverse.MultiplyVector(direction).normalized, float.PositiveInfinity);
            if (hit.triangleIndex < 0 || node.syntheticFaces[hit.triangleIndex] == 0) return;
            int region = node.syntheticRegions.faceRegion[hit.triangleIndex];
            bool select = !node.selectedSyntheticFaces[hit.triangleIndex];
            foreach (int face in node.syntheticRegions.faces[region]) node.selectedSyntheticFaces[face] = select;
            pipeline.RebuildSyntheticPreview(); input.Use(); Repaint();
        }

        // ── Sidebar: the source and the run, the four stages one under another, the save ──

        static readonly string[] StageTitles = { "Voxel remesh", "Simplify", "Normals & UV", "Bake" };
        static readonly string[] StageTooltips =
        {
            "Capture the source, close its holes if asked, and rebuild it as one closed surface on a voxel grid (or a box / hull proxy).",
            "Reduce the remeshed surface to the triangles its shape needs.",
            "Unwrap the low-poly mesh into one atlas and set its normals.",
            "Project the source's materials (or its lit look), AO and vertex colours onto the atlas.",
        };
        static readonly string[] TextureSizes = { "512", "1024", "2048", "4096" };
        static readonly int[] TextureSizeValues = { 512, 1024, 2048, 4096 };
        const string Fold = "RemeshBake.";
        const string RunningBlock = "Remesh & Bake is running: wait, or Cancel it in the strip at the bottom.";

        static float RunProgress => UvProgress.Current.active ? UvProgress.Current.fraction : -1f;

        /// <summary>A stage as its row shows it: running, not run, made with other settings, or current.</summary>
        internal UiStage StageRow(RemeshPipeline.Stage stage)
        {
            int i = (int)stage;
            var row = new UiStage { Number = i + 1, Title = StageTitles[i], Tooltip = StageTooltips[i], Summary = pipeline.Summary(stage) };
            var running = pipeline.RunningStage;
            if (pipeline.IsRunning && (running == stage || stage == RemeshPipeline.Stage.Remesh && running == RemeshPipeline.Stage.Prepare))
            {
                row.State = UiState.Running;
                row.Progress = RunProgress;
            }
            else if (!pipeline.Has(stage)) row.State = UiState.NotRun;
            else if (pipeline.IsStale(stage, settings, source)) row.State = UiState.Stale;
            else row.State = UiState.Ok;
            return row;
        }

        string StageBlockedBy(RemeshPipeline.Stage stage)
        {
            if (pipeline.IsRunning) return RunningBlock;
            if (UvProgress.IsActive) return UiJob.BusyReason ?? "Another operation is running.";
            if (!source && (!pipeline.Has(RemeshPipeline.Stage.Prepare) || stage == RemeshPipeline.Stage.Prepare)) return "Select a model root first.";
            return null;
        }

        public override void OnDrawSidebar()
        {
            bool busy = pipeline.IsRunning;
            using (new EditorGUI.DisabledScope(busy))
            {
                UiSection.Draw("High-poly → Low-poly", () =>
                {
                    SetSource(UiFields.Object("Source root", "A static model root; a LODGroup contributes its LOD0 only. Follows the Hierarchy selection.", source));
                    if (!source && pipeline.Nodes.Count == 0) UiStatus.Line(UiState.NotRun, "Select a model root in the Hierarchy.");
                    UiStatus.Note("Experimental voxel remesh: thin details and small gaps may disappear.");
                });
                DrawRemeshStage();
                DrawSimplifyStage();
                DrawUnwrapStage();
                DrawBakeStage();
            }
            UiSection.Gap();
            if (UiActions.Primary("Run all stages", "Run every stage again, from the capture to the bake.", RunAllBlockedBy(busy)))
                Start(RemeshPipeline.Stage.Bake, true);
            var maps = pipeline.Maps;
            if (!busy)
            {
                if (maps != null && maps.misses > 0) UiStatus.Message(UiState.Warning, Status);
                else UiStatus.Note(Status);
            }
            if (pipeline.Has(RemeshPipeline.Stage.Bake)) DrawSave();
        }

        string RunAllBlockedBy(bool busy)
        {
            if (busy) return RunningBlock;
            if (UvProgress.IsActive) return UiJob.BusyReason ?? "Another operation is running.";
            return source ? null : "Select a model root first.";
        }

        void DrawRemeshStage()
        {
            var stage = StageRow(RemeshPipeline.Stage.Remesh);
            if (!UiStageRow.Header(Fold + "Remesh", stage)) return;
            settings.sourceShape = UiFields.Choice("Shape",
                "LOD0: voxelize the captured geometry. Bounding box: one box per renderer along the renderer's own axes — a far-LOD proxy; " +
                "materials and lighting bake from the original geometry, projected onto the box faces. Hull: a coarse blocky voxel hull " +
                "simplified to a small triangle budget, keeping L/T footprints, courtyards and roof steps.", settings.sourceShape);
            if (settings.sourceShape == RemeshShape.Hull)
            {
                settings.hullResolution = UiFields.IntSlider("Hull resolution", "Voxels along the longest axis of the coarse pass.", settings.hullResolution, 8, 64);
                settings.hullTriangles = Mathf.Clamp(UiFields.Int("Hull triangles", "Triangle budget the hull is simplified to.", settings.hullTriangles), 12, 100000);
            }
            settings.minPartSize = UiFields.Slider("Skip parts under",
                "Connected pieces whose bounds diagonal is below this fraction of the model's diagonal (bolts, railings, debris) are left out before any shape is built. 0 = keep everything.",
                settings.minPartSize, 0, 0.2f);
            settings.minRodVoxels = UiFields.Slider("Skip rods under (voxels)",
                "Connected pieces whose cross-section — the two smaller of their extents along their own axes — is under this many voxel cells " +
                "(pipes, cables, railings, bolts) are left out; the grid cannot carry their section anyway. Sheets of any thickness (gate leaves, " +
                "glass panes, decals) stay. A cell is the model's longest side divided by the voxel (or hull) resolution. 0 = keep everything.",
                settings.minRodVoxels, 0, 4f);
            settings.lod0Only = UiFields.Check("LOD0 only", "Capture ignores meshes named Name_LOD1 and higher; LODGroups already contribute LOD0 only.", settings.lod0Only);
            settings.keepHierarchy = UiFields.Check("Keep hierarchy",
                "Remesh every renderer SEPARATELY and save the result as a hierarchy of meshes with per-node baked materials under one root, instead of welding everything into one mesh with one material.",
                settings.keepHierarchy);
            DrawHighlightToggle();
            using (new EditorGUI.DisabledScope(settings.sourceShape != RemeshShape.LOD0))
            {
                settings.voxelResolution = UiFields.IntSlider("Voxel resolution",
                    "Voxels along the model's longest axis. Higher values preserve finer geometry and increase memory use and processing time.",
                    settings.voxelResolution, 4, RemeshSettings.MaxVoxelResolution);
                settings.solve = UiFields.Check("Fit source surface", "Move the voxel surface onto the source's own surface.", settings.solve);
                settings.shell = UiFields.Check("Two-sided shell", "Build a shell around open sheets instead of closing them.", settings.shell);
                settings.trimToSource = UiFields.Check("Trim to source",
                    "After the voxel remesh, drop the faces the source has no surface for. The voxelizer closes an open sheet (a wall, a roof " +
                    "plane, a curtain) into a thin slab; its back side and rims have no source face nearby with an aligned normal and go. " +
                    "Closed sources are left whole. Turn off to keep the slab, e.g. with Two-sided shell.", settings.trimToSource);
            }
            DrawClosure();
            settings.sourceBackfaces = UiFields.Choice("Source backfaces",
                "Whether the source's back faces count as surface. From materials: two-sided when a material's cull mode is Off or its double-sided " +
                "switch is on (a Cull Off written into the shader itself is not detectable — use Always). The trim still keeps one sheet; the result " +
                "material renders both sides instead, and the bake samples two-sided faces from either side. Never: only fronts count.", settings.sourceBackfaces);
            if (pipeline.Has(RemeshPipeline.Stage.Prepare)) UiStatus.Note(pipeline.ClosureSummary);
            if (!string.IsNullOrEmpty(pipeline.ClosureSelectionWarning)) UiStatus.Message(UiState.Warning, pipeline.ClosureSelectionWarning);
            using (new EditorGUILayout.HorizontalScope())
            {
                if (UiStageRow.Action("Prepare", "Capture and close the holes, then stop before the native remesh: inspect the Cap / Bridge preview first. " +
                        "Closes one contour (or one Bridge pair) at a time.", stage, StageBlockedBy(RemeshPipeline.Stage.Prepare), UiRole.Check))
                    Start(RemeshPipeline.Stage.Prepare, false);
                if (UiStageRow.Action("Remesh", "Run this stage, bringing the capture up to date first.", stage, StageBlockedBy(RemeshPipeline.Stage.Remesh)))
                    Start(RemeshPipeline.Stage.Remesh, false);
            }
        }

        void DrawClosure()
        {
            using (new EditorGUI.DisabledScope(settings.sourceShape == RemeshShape.BoundingBox ||
                settings.sourceShape == RemeshShape.LOD0 && settings.shell))
            {
                settings.planarCap = UiFields.Check("Close holes",
                    "Weld coincident positions in geometry-only support, then close selected loops using Caps, Bridge or Automatic. " +
                    "Original material/UV donors are preserved. " +
                    "Synthetic surfaces project from the original donor; missing projections remain visible as magenta.", settings.planarCap);
                if (!settings.planarCap) return;
                settings.closureMode = UiFields.Choice("Closure method",
                    "Caps: planar disks and local plane patches. Surface Caps: curved disks with fixed rim vertices. Bridge: exactly two rims; unequal counts supported. " +
                    "Automatic: joins continuing edges or opposite thin skins; other contours try planar Caps, then a curved disk. All methods check topology and intersections within the affected element.",
                    settings.closureMode);
                if (settings.closureMode == RemeshClosureMode.Bridge || settings.closureMode == RemeshClosureMode.Automatic)
                {
                    settings.bridgeCapFallback = UiFields.Check("Cap on Bridge refusal",
                        "If a paired Bridge fails, try a separate planar Cap on each rim. Each Cap is audited independently. " +
                        "This can leave separate closed pieces or remove a handle; successful Bridges are kept. Inspect Cap / Bridge before Remesh.",
                        settings.bridgeCapFallback);
                }
                settings.planarCapLocalPlanes = UiFields.Check("Local compound caps",
                    "Allow a uniquely supported split into two continuous planar arcs. Close the first arc, recheck the new boundary, " +
                    "then recheck the remaining contour. Three-plane corner closures reconstruct their common corner. Ambiguous or intersecting closures are refused; source rim vertices remain fixed.",
                    settings.planarCapLocalPlanes);
                bool allLoops = string.Equals(settings.planarCapLoops?.Trim(), "all", StringComparison.OrdinalIgnoreCase);
                bool chooseAll = UiFields.Check("All boundaries",
                    "Close every detected opening with the chosen method. Bridge requires exactly two loops; use loop numbers to select a pair.", allLoops);
                if (chooseAll != allLoops) settings.planarCapLoops = chooseAll ? "all" : "0";
                if (!chooseAll)
                    settings.planarCapLoops = UiFields.Text("Loop numbers",
                        "Contour IDs, not a hole count. Comma-separated numbers starting at 0 (e.g. 0,1). Prepare first to inspect available IDs. Solid remesh requires every opening to be closed.",
                        settings.planarCapLoops);
                if (pipeline.Has(RemeshPipeline.Stage.Prepare) && !string.IsNullOrEmpty(pipeline.ClosureLoopRanges))
                    UiStatus.Note("Last prepared loops: " + pipeline.ClosureLoopRanges);
                settings.capPlaneTolerance = Mathf.Max(0, UiFields.Float("Cap plane tolerance",
                    "Minimum plane-fit tolerance in source-local units (default 0.01). The effective tolerance also allows 0.1% of the local contour span. Boundary vertices stay fixed; topology and intersection checks still apply.",
                    settings.capPlaneTolerance));
            }
        }

        void DrawSimplifyStage()
        {
            var stage = StageRow(RemeshPipeline.Stage.Simplify);
            if (!settings.simplify && stage.State != UiState.Running) stage.State = UiState.Skipped;
            bool simplify = settings.simplify;
            bool open = UiStageRow.Header(Fold + "Simplify", stage, ref simplify);
            settings.simplify = simplify;
            if (!open) return;
            settings.maximumError = UiFields.Slider("Maximum error", "Relative to the mesh size. Flat areas collapse first; raise it for fewer triangles.", settings.maximumError, 0, 0.2f);
            settings.targetTriangles = Mathf.Clamp(UiFields.Int("Stop at triangles",
                "A nonzero count stops reduction even if the shape could be represented with fewer triangles. 0 = reduce until Maximum error is reached.",
                settings.targetTriangles), 0, 5000000);
            // The button stands on a line of its own: beside the field it pushed the 300 px sidebar into a horizontal scrollbar.
            if (settings.targetTriangles > 0)
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.FlexibleSpace();
                    if (UiActions.Row("Error only", "Remove the triangle-count stop. Flat surfaces can collapse to a few faces; Maximum error still protects the shape.",
                            UiTheme.RowWideButtonWidth))
                        settings.targetTriangles = 0;
                }
            UiStatus.Note(settings.targetTriangles == 0 ? "Adaptive reduction: surface error only." :
                $"Stops at {settings.targetTriangles:N0} triangles even if further reduction is possible.");
            settings.regularize = UiFields.Choice("Regularize", "None keeps density where the shape needs it; Light/Strong even out triangle sizes.", settings.regularize);
            settings.preserveFolds = UiFields.Check("Preserve folds", "Keep fold lines between opposite-facing triangles.", settings.preserveFolds);
            settings.pruneSmallParts = UiFields.Check("Remove small parts", "Drop pieces the reduction leaves too small to matter.", settings.pruneSmallParts);
            if (pipeline.Has(RemeshPipeline.Stage.Simplify)) UiStatus.Note($"Achieved error {pipeline.SimplifyError:0.#####}");
            if (UiStageRow.Action("Simplify", "Run this stage, bringing the earlier ones up to date first.", stage, StageBlockedBy(RemeshPipeline.Stage.Simplify)))
                Start(RemeshPipeline.Stage.Simplify, false);
        }

        void DrawUnwrapStage()
        {
            var stage = StageRow(RemeshPipeline.Stage.Unwrap);
            if (!UiStageRow.Header(Fold + "Unwrap", stage)) return;
            settings.hardEdges = UiFields.Choice("Hard edges",
                "Final normals after unwrap. Angle: crease angle. UV islands: hard along island borders, smooth inside. These modes do not change UV charting.", settings.hardEdges);
            bool angle = settings.hardEdges == RemeshHardEdges.Angle || settings.hardEdges == RemeshHardEdges.UvIslandsAndAngle;
            using (new EditorGUI.DisabledScope(!angle))
                settings.normalCrease = UiFields.Slider("Crease angle", "Faces meeting at more than this angle get a hard edge.", settings.normalCrease, 0, 180);
            settings.normalWeighting = UiFields.Choice("Normal weighting",
                "How face normals are weighted when the UV-split vertex normals are regenerated — the Blender Weighted Normal " +
                "analog. Face area is meshopt's own accumulation; corner angle pulls sharp corners harder; both multiply them.", settings.normalWeighting);
            settings.normalSmoothing = UiFields.Slider("Normal smoothing",
                "Applied after UV generation, so it works with every hard-edge mode: smoothing flows along the surface " +
                "and stops at crease edges and island borders alike.", settings.normalSmoothing, 0, 10);
            settings.unwrapper = UiFields.Choice("Unwrapper",
                "Which library cuts the islands. Xatlas (the default) cuts and packs them with the island and packing options below. " +
                "Foil cuts and packs them itself: a denser atlas and a faster unwrap on the meshes compared so far, with more stretch; " +
                "Final packing below says who places its islands at the end. Foil cannot be interrupted: after Cancel the run waits " +
                "a few seconds for it, then ends and leaves it to finish unused.", settings.unwrapper);
            bool foil = settings.unwrapper == RemeshUnwrapper.Foil;
            int size = Math.Max(0, Array.IndexOf(TextureSizeValues, settings.textureResolution));
            settings.textureResolution = TextureSizeValues[UiFields.Popup("Texture size", "The atlas's side in pixels.", size, TextureSizes)];
            settings.padding = UiFields.IntSlider("Atlas padding", "Pixels between islands.", settings.padding, 1, 32);
            if (foil) {
                settings.foilPacking = UiFields.Choice("Final packing",
                    "Who places foil's islands in the atlas, as the last step of the Unwrap stage; the islands themselves stay as foil cut them. " +
                    "Auto: foil's own placement, checked after the unwrap: where two islands stand closer than Atlas padding " +
                    "(or the padding is more than foil can leave), xatlas packs the islands again. " +
                    "Foil: foil's placement always, gaps as foil left them. " +
                    "Xatlas: xatlas always packs foil's islands again, with the packing options of Islands & packing.", settings.foilPacking);
                UiStatus.Note(FoilPackingWords(settings));
                settings.foilStretchLimit = UiFields.Slider("Foil stretch limit",
                    "How much stretch an island may hold before foil cuts it again (its symmetric Dirichlet limit: 2 would be an island with no stretch at all, which only a flat piece reaches, so the limit starts at 2.5). " +
                    "Lower gives less stretch and more islands. 4.2 is foil's own default.", settings.foilStretchLimit, 2.5f, 20f);
            }
            using (new EditorGUI.DisabledScope(foil)) {
                settings.reduceUvFragmentation = UiFields.Check("Reduce fragmentation",
                    foil ? "Xatlas only: foil chooses its own islands." :
                    "Compare the current chart settings with two alternatives; keep fewer islands and small fragments only within bounded UV stretch. " +
                    "Crease edges, island size limits and packing stay as configured. Adds up to two unwrap passes on the worker.", settings.reduceUvFragmentation);
            }
            settings.mergeCharts = UiFields.Check("Merge charts",
                "Deterministically merges adjacent island pairs whose seam UVs align within bounded stretch and texel density, " +
                "respecting max island area/border. Relaxes the resulting UV islands to reduce distortion before packing. Adds one xatlas pack pass on the worker.",
                settings.mergeCharts);
            if (UiSection.Fold(Fold + "Islands", "Islands & packing", false))
            {
                if (foil)
                    UiStatus.Note("Foil cuts its own islands: the cutting options here do not apply. Max island area and border still limit Merge charts, " +
                        "and the packing options apply only when xatlas packs: after Merge charts, under Final packing Xatlas, " +
                        "and under Auto when xatlas packs again (a gap under Atlas padding, or more padding than foil can leave).");
                if (UiActions.Button("Recommended xatlas settings", "Apply tested island-growth and packing defaults."))
                {
                    settings.ApplyDefaultXatlasSettings();
                    SaveSettings();
                }
                settings.chartMaxCost = UiFields.Slider("Max cost", "Lower = more, smaller islands.", settings.chartMaxCost, 0.1f, 10);
                settings.chartNormalDeviation = UiFields.Slider("Normal deviation", "Penalty for bending inside one island.", settings.chartNormalDeviation, 0, 10);
                settings.chartNormalSeam = UiFields.Slider("Hard edge seam", "Prefer island borders on hard edges (>1000 always).", settings.chartNormalSeam, 0, 1000);
                settings.chartStraightness = UiFields.Slider("Straightness", "Prefer straight island borders.", settings.chartStraightness, 0, 20);
                settings.chartRoundness = UiFields.Slider("Roundness", "Prefer compact islands.", settings.chartRoundness, 0, 1);
                settings.chartIterations = UiFields.IntSlider("Iterations", "Island growth passes.", settings.chartIterations, 1, 16);
                settings.maxChartArea = Mathf.Max(0, UiFields.Float("Max island area", "Source units², 0 = no limit.", settings.maxChartArea));
                settings.maxChartBoundary = Mathf.Max(0, UiFields.Float("Max island border", "Source units, 0 = no limit.", settings.maxChartBoundary));
                settings.packRotate = UiFields.Check("Rotate islands", "Let the packer turn islands.", settings.packRotate);
                settings.packBlockAlign = UiFields.Check("Align to 4×4 blocks", "Place islands on 4×4 pixel blocks, for block compression.", settings.packBlockAlign);
                settings.packBruteForce = UiFields.Check("Best packing (slow)", "Try every placement: tighter atlas, much longer pack.", settings.packBruteForce);
            }
            if (UiStageRow.Action("Unwrap", "Run this stage, bringing the earlier ones up to date first.", stage, StageBlockedBy(RemeshPipeline.Stage.Unwrap)))
                Start(RemeshPipeline.Stage.Unwrap, false);
        }

        void DrawBakeStage()
        {
            var stage = StageRow(RemeshPipeline.Stage.Bake);
            if (!UiStageRow.Header(Fold + "Bake", stage)) return;
            settings.bakeFilteredParts = UiFields.Check("Bake filtered-out parts",
                "Project materials, lighting, AO and vertex colors from the full captured source, including small and thin parts removed before Remesh. In Keep hierarchy, also includes fully filtered renderers. Only Bake needs to rerun; projection distance and backface rules still apply.",
                settings.bakeFilteredParts);
            settings.bakeMode = UiFields.Choice("Bake mode",
                "Materials transfers the source maps. Beauty bakes the object as the player sees it — realtime/mixed light with ray shadows, " +
                "lightmaps, ambient and reflection probes folded into one lit BaseColor texture; the saved material becomes Unlit. " +
                "Specular uses the scene view camera's position at bake time.", settings.bakeMode);
            if (settings.sourceShape == RemeshShape.LOD0)
            {
                settings.projectionDistance = UiFields.Slider("Projection / bounds",
                    "Ray travel each way from the result surface, as a fraction of the source diagonal. The cage preview in the 3D view shows the shells the rays start and end on.",
                    settings.projectionDistance, 0.001f, 0.2f);
                settings.cageSmoothing = UiFields.Slider("Cage smoothing",
                    "Smoothing passes over the cage directions (welded across UV and crease splits, kept apart on double-sided sheets). 0 casts along the raw averaged normals; more flattens the decimation's sliver noise out of the ray directions.",
                    settings.cageSmoothing, 0f, 10f);
                settings.cageFit = UiFields.Check("Fit cage to source",
                    "Measure where the source sits along each cage ray and reach that far (1× to 8× the projection distance), instead of one global distance: fewer missed texels where the decimation drifted, no deep rays where it stayed close.",
                    settings.cageFit);
            }
            else
                settings.proxyDepth = UiFields.Slider("Proxy search depth",
                    "How deep behind a proxy face a texel looks for the source, as a fraction of the model's diagonal: the ray along the face " +
                    "normal, then the nearest surface within the same reach. Short keeps each face to what sits behind it and bakes fast; " +
                    "long lets a face see across courtyards and costs a full traversal per empty texel.", settings.proxyDepth, 0.01f, 1f);
            int samples = Math.Max(0, Array.IndexOf(SampleCounts, settings.bakeSamples));
            settings.bakeSamples = SampleCounts[UiFields.Popup("Samples per texel",
                "Integrate texel coverage over the surface, including neighbouring faces across UV seams. More samples capture finer texture detail.", samples, SampleNames)];
            settings.dilationRadius = Mathf.Clamp(UiFields.Int("Dilation (px)",
                "After atlas padding, extend each shell by this additional radius, sampling the connected 3D surface across UV seams. Open edges clamp to their surface boundary. 0 keeps padding alone.",
                settings.dilationRadius), 0, RemeshSettings.MaxDilationRadius);
            using (new EditorGUI.DisabledScope(!GpuBvh.Supported))
                settings.gpuProjection = UiFields.Check("GPU projection",
                    GpuBvh.Supported ? "Run the projection rays and nearest-point fallbacks on the GPU (BvhQueries.compute). Same results as the CPU BVH, usually several times faster on large atlases."
                                     : "This platform has no compute shaders; the bake runs on the CPU.", settings.gpuProjection);
            settings.bakeSourceAO = UiFields.Check("Bake source AO",
                "Calculate ambient occlusion at projected source samples instead of only transferring the material's AO map. AO rays run on CPU workers.", settings.bakeSourceAO);
            if (settings.bakeSourceAO)
            {
                settings.sourceAO ??= new SourceAoSettings();
                TextureAoBakePanel.DrawSourceSettings(settings.sourceAO);
                settings.multiplySourceAO = UiFields.Check("Multiply source AO map", "Multiply the calculated AO by the material's own AO map.", settings.multiplySourceAO);
            }
            settings.transferVertexColor = UiFields.Check("Vertex color (RGB)", "Bake the source's vertex colour into the result's.", settings.transferVertexColor);
            settings.transferVertexAlpha = UiFields.Check("Vertex alpha", "Bake the source's vertex alpha into the result's.", settings.transferVertexAlpha);
            settings.vertexColorTint = UiFields.Check("Vertex color tints albedo",
                "Multiply the projected albedo by the source vertex color (RGB), the way vertex-tinting shaders read it. Meshes without vertex colors are unaffected; turn off for shaders that ignore the vertex color.",
                settings.vertexColorTint);
            if (pipeline.Has(RemeshPipeline.Stage.Remesh) && !pipeline.SourceHasColors && (settings.transferVertexColor || settings.transferVertexAlpha))
                UiStatus.Note("The source has no vertex colors; the transfer writes white.");
            if (UiStageRow.Action("Bake", "Run this stage, bringing the earlier ones up to date first.", stage, StageBlockedBy(RemeshPipeline.Stage.Bake)))
                Start(RemeshPipeline.Stage.Bake, false);
        }

        void DrawSave()
        {
            var result = pipeline.ResultMesh;
            using var saving = new EditorGUI.DisabledScope(Busy);
            UiSection.Draw("Result", () =>
            {
                UiStatus.Line(UiState.Ok, pipeline.IsHierarchy
                    ? $"{pipeline.Nodes.Count} node(s) · largest {result.vertexCount:N0} vertices · {result.GetIndexCount(0) / 3:N0} triangles"
                    : $"{result.vertexCount:N0} vertices · {result.GetIndexCount(0) / 3:N0} triangles");
                settings.normalizeSize = UiFields.Check("Normalize transform",
                    "Bakes the captured world rotation and scale into the saved geometry, preserving its size and orientation " +
                    "with Position 0, Rotation 0, Scale 1 (100% in a meter-based 3ds Max scene). Normalized FBX uses meters and Z-up axes. Off: the saved transform carries the " +
                    "source's scale instead. Keep-hierarchy saves always carry the scale on the root.", settings.normalizeSize);
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
                var fbxSettings = FbxWriteSettings.FromProject();
                UiStatus.Note("FBX output: " + fbxSettings.FormatName + ", external textures");
                if (UiActions.Button("FBX export settings…", "Open Project Settings > Mesh Lab.")) SettingsService.OpenProjectSettings("Project/Mesh Lab");
#else
                UiStatus.Note("Install com.unity.formats.fbx for FBX export.");
#endif
                UiStatus.Note("Save with the shared footer below (maps and prefab included).");
            });
        }

        // Runs the clicked stage, first bringing every earlier stage up to date (missing
        // output or changed settings). "Run all" re-runs everything.
        void Start(RemeshPipeline.Stage target, bool all)
        {
            var from = all ? RemeshPipeline.Stage.Prepare : pipeline.FirstStale(target, settings, source);
            // Preview caches key on mesh instances the run is about to destroy.
            previews.Invalidate();
            saveStatus = null;
            _ = ShowWhenDone(pipeline.Run(source, settings, from, target), target);
            // Run() has already changed the sidebar (Cancel button, cleared results);
            // end this event before IMGUI asks for controls the layout pass never
            // registered. Kept synchronous: ExitGUI must unwind this GUI event's stack.
            GUIUtility.ExitGUI();
        }

        // The caller discards the task, so a failure past the pipeline's own catch would
        // otherwise vanish as an unobserved task exception; it is logged here instead,
        // as the former async void did through Unity's synchronization context.
        async Task ShowWhenDone(Task<bool> run, RemeshPipeline.Stage target)
        {
            bool ok;
            try { ok = await run; }
            catch (Exception e) { UvtLog.Error("[Remesh] Stage failed: " + e); saveStatus = e.Message; Repaint(); return; }
            if (ok)
                previews.Show(target == RemeshPipeline.Stage.Prepare ? RemeshPreview.Stage.Closure : target == RemeshPipeline.Stage.Remesh ? RemeshPreview.Stage.Remesh :
                    target == RemeshPipeline.Stage.Simplify ? RemeshPreview.Stage.Simplified : RemeshPreview.Stage.Result);
            else if (pipeline.Has(RemeshPipeline.Stage.Prepare) && !pipeline.Has(RemeshPipeline.Stage.Remesh))
                previews.Show(RemeshPreview.Stage.Closure);
            Repaint();
        }

        public bool CanExportFbx => !pipeline.IsRunning && !Busy && !UvProgress.IsActive && UiJob.BusyReason == null && pipeline.Has(RemeshPipeline.Stage.Bake);

        internal static string SourceFbx(GameObject capturedSource) => MeshAssetOperations.ResolveModelFbx(capturedSource);

        public void ExportFbx(bool overwriteSource)
        {
            if (!CanExportFbx) return;
            string target = null;
            if (overwriteSource)
            {
                target = pipeline.CapturedFbxPath;
                if (target == null || !(AssetImporter.GetAtPath(target) is ModelImporter)) { saveStatus = "Captured model must belong to a single source FBX. Use Export New FBX."; UvtLog.Warn("[Remesh] " + saveStatus); return; }
                if (!FbxOverwritePrompt.Ask(FbxOverwritePrompt.Title, "the complete baked Remesh result: the model's geometry and LOD hierarchy, with maps, materials and a prefab saved beside it",
                        new[] { (target, -1) }, rewrites: true, changes: "rebuilt: geometry, LODs, materials").Contains(target)) return;
            }
            Save(outputFbxPath: target);
        }

        void Save(string outputFbxPath = null)
        {
            string parent = (pipeline.CapturedFbxPath != null ? RemeshExporter.ResolveDefaultFolder(pipeline.CapturedFbxPath)
                : RemeshExporter.ResolveDefaultFolder(pipeline.CapturedSource)) ?? RemeshExporter.PickFolder(out saveStatus);
            if (parent == null) return;
            // The save as a job: the maps encoded on a worker, every file written and imported in a step of its own,
            // the editor drawing meanwhile. The stages wait for it (UvProgress is busy), so the nodes stand still.
            saveStatus = null;
            var save = new UiJob("Save Remesh result").InSlices("Saving the result",
                () => RemeshExporter.ExportSteps(pipeline, settings, parent, outputFbxPath, fbxModel: true, said => saveStatus = said, sliced: true));
            save.Then((outcome, error) => {
                if (error != null) saveStatus = error.Message;
                else if (saveStatus == null) saveStatus = "Save cancelled: nothing saved.";
                Repaint();
            });
            if (!Run(save)) saveStatus = UiJob.BusyReason ?? "Another operation is running.";
            Repaint();
        }

        // One line under Final packing: what the Unwrap stage will do with these settings.
        static string FoilPackingWords(RemeshSettings settings)
        {
            switch (settings.foilPacking)
            {
                case RemeshFoilPacking.Foil:
                    return "Foil places the islands; gaps may be under Atlas padding.";
                case RemeshFoilPacking.Xatlas:
                    return "Foil cuts the islands, xatlas places them.";
                default:
                    int limit = FoilUnwrap.MaxPadding(settings.textureResolution);
                    return settings.padding > limit
                        ? $"Foil leaves at most {limit} px at this size: xatlas will place the islands."
                        : "Foil places the islands; xatlas places them again only if a gap is under Atlas padding.";
            }
        }
    }
}
