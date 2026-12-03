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
    public sealed class RemeshBakeTool : IUvTool, IUvToolRightSidebar, IUvTool3D, IUvTool3DInput, IUvToolUvContent, IUvToolWindowPreferences, IUvToolFbxExport, IUvToolMeshExport
    {
        public string ToolName => "Remesh & Bake";
        public string ToolId => "remesh_bake";
        public int ToolOrder => 35;
        public Action RequestRepaint { private get; set; }

        // Settings survive domain reloads and tab switches so a tuned pipeline
        // does not silently reset to defaults between runs.
        const string SettingsKey = "MeshLab.RemeshBake.Settings";

        static readonly string[] StageTitles = { "1 · Voxel remesh", "2 · Simplify", "3 · Normals & UV", "4 · Bake" };
        static readonly string[] SampleNames = { "1 (off)", "4 (2×2)", "9 (3×3)", "16 (4×4)" };
        static readonly int[] SampleCounts = { 1, 4, 9, 16 };

        GameObject source, lastSelection;
        readonly RemeshSettings settings = new RemeshSettings();
        readonly RemeshPipeline pipeline = new RemeshPipeline();
        readonly RemeshCaptureHighlight highlight = new RemeshCaptureHighlight();
        bool highlightCapture;
        internal bool highlightFilterPreview;
        bool highlightQueued;
        readonly bool[] folds = { true, true, true, true };
        bool chartFold;
        bool structureProxyAdvanced;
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
            public bool[] folds = { true, true, true, true };
            public bool chartFold;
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
            if (window.folds != null)
                Array.Copy(window.folds, folds, Math.Min(window.folds.Length, folds.Length));
            chartFold = window.chartFold;
            highlightFilterPreview = window.highlightFilterPreview;
            maximumClosureArea = Mathf.Max(0,window.maximumClosureArea);
            previews.RestoreWindowSettings();
            pipeline.Changed = () => { saveStatus = null; RequestRepaint?.Invoke(); };
        }

        void IUvToolWindowPreferences.SaveWindowPreferences() => SaveSettings();

        internal void SaveSettings()
        {
            EditorPrefs.SetString(SettingsKey, JsonUtility.ToJson(settings));
            MeshLabWindowPreferences.Save("RemeshBake", new WindowSettings { folds = folds, chartFold = chartFold,
                highlightFilterPreview = highlightFilterPreview, maximumClosureArea = maximumClosureArea });
            previews.SaveWindowSettings();
        }

        public void OnActivate(UvToolContext ctx, UvCanvasView canvas)
        {
            this.ctx = ctx;
            FollowSelection();
            FollowSelectionChanges(FollowSelection, true);
            EditorApplication.hierarchyChanged -= InvalidateSourcePreview;
            EditorApplication.hierarchyChanged += InvalidateSourcePreview;
            previews.RequestRepaint = () => RequestRepaint?.Invoke();
            // Result/preview objects carry HideAndDontSave, so they survive scene loads but
            // would leak across a domain reload once this instance is discarded.
            AssemblyReloadEvents.beforeAssemblyReload -= SaveSettingsAndClear;
            AssemblyReloadEvents.beforeAssemblyReload += SaveSettingsAndClear;
        }
        public void OnDeactivate()
        {
            FollowSelectionChanges(FollowSelection, false);
            AssemblyReloadEvents.beforeAssemblyReload -= SaveSettingsAndClear;
            SaveSettingsAndClear();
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
            RequestRepaint?.Invoke();
        }
        internal void SetSource(GameObject root)
        {
            if (source == root) return;
            source = root;
            InvalidateSourcePreview();
        }

        void InvalidateSourcePreview() { sourcePreviewDirty = true; InvalidateHighlight(); RequestRepaint?.Invoke(); }

        internal void ClearSourcePreview()
        {
            QueueSourcePreview(RebuildSourcePreview, false);
            sourcePreviewQueued = false;
            foreach (var mesh in ownedSourceMeshes) if (mesh) UnityEngine.Object.DestroyImmediate(mesh);
            ownedSourceMeshes.Clear(); sourceEntries.Clear(); sourceRenderers.Clear();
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
                    QueueSourcePreview(RebuildSourcePreview, true);
                }
                return;
            }
            RebuildSourcePreview();
        }

        static void QueueSourcePreview(EditorApplication.CallbackFunction rebuild, bool queued)
        {
            EditorApplication.update -= rebuild;
            if (queued) EditorApplication.update += rebuild;
        }

        void RebuildSourcePreview()
        {
            if (EditorApplication.isCompiling || EditorApplication.isUpdating) return;
            var root = source ? source : pipeline.CapturedSource;
            ClearSourcePreview();
            previewSourceRoot = root; previewLod0Only = settings.lod0Only; sourcePreviewDirty = false;
            if (!root) return;
            try {
                foreach (var renderer in RemeshSource.CollectRenderers(root, settings.lod0Only)) {
                    Mesh mesh = ReadSourcePreviewMesh(renderer);
                    if (!mesh || mesh.vertexCount == 0) continue;
                    if (!mesh.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.Position))
                        throw new InvalidOperationException($"Mesh '{mesh.name}' has no Position vertex component.");
                    // Preview copies never substitute meshes in the scene's renderers.
                    sourceEntries.Add(new MeshEntry { originalMesh = mesh, fbxMesh = mesh, previewTexture = SourcePreviewTexture(renderer) });
                    sourceRenderers.Add(renderer);
                    previewData.sourceVertices += mesh.vertexCount;
                    previewData.sourceTriangles += TriangleCount(mesh);
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException || ex is ArgumentException) {
                // Do not retain a partial preview or retry this failure every repaint.
                ClearSourcePreview();
                previewSourceRoot = root; previewLod0Only = settings.lod0Only; sourcePreviewDirty = false;
                sourcePreviewError = ex.Message;
            }
            finally { RequestRepaint?.Invoke(); }
        }

        Mesh ReadSourcePreviewMesh(Renderer renderer)
        {
            if (renderer is SkinnedMeshRenderer skin) {
                var posed = new Mesh { name = skin.sharedMesh.name, hideFlags = HideFlags.HideAndDontSave };
                ownedSourceMeshes.Add(posed);
                // The same posed bake as the capture, so the preview shows the pose the
                // remesh will see; Get3DContent applies the renderer matrix once.
                RemeshSource.BakePosed(skin, posed);
                CopySkinAttributes(skin.sharedMesh, posed);
                return posed;
            }
            var mesh = MeshAccess.Readable(renderer.GetComponent<MeshFilter>().sharedMesh, out bool isCopy);
            if (isCopy) ownedSourceMeshes.Add(mesh);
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
        public void OnRefresh() { InvalidateSourcePreview(); }
        public void OnDrawToolbarExtra()
        {
            if (!previews.IsSource && MeshUvState.IsDraft(previews.DisplayMesh(previewData)))
                GUILayout.Label(new GUIContent("Draft UV0", "Temporary normalized XY; unwrap before UV-dependent processing or baking."), EditorStyles.miniLabel);
        }
        public void OnDrawStatusBar() { GUILayout.Label(Status, EditorStyles.miniLabel); }
        // The canvas's UV mode shows the selected stage, including the source before
        // any stages run, and the result's atlas once Normals & UV ran: the same
        // shells, wire, border and spot picking as any mesh, over the baked base color
        // (checker when the canvas asks for it). "Islands" tints every UV shell.
        public IEnumerable<UvCanvasView.FillModeEntry> GetFillModes()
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
        public void OnSceneGUI(SceneView sv)
        {
            if (!highlightCapture || !source) return;
            EnsureHighlight();
            highlight.Draw();
        }
        public void OnDrawCanvasOverlay(UvCanvasView canvas, float cx, float cy, float sz) { }

        string Status => saveStatus ?? pipeline.Status;

        // Scene paint of the capture: what the filters keep and drop, before any stage runs.
        void DrawHighlightToggle()
        {
            bool on = EditorGUILayout.Toggle(new GUIContent("Highlight capture in Scene",
                "Paint the source in the Scene view as the remesh stage will see it: green = captured, orange = dropped as a small part, " +
                "red = dropped as a rod, grey = renderer excluded (LOD1+, collision, disabled). Follows the filter sliders live."), highlightCapture);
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
                if (highlight.Error != null) EditorGUILayout.HelpBox(highlight.Error, MessageType.Warning);
                else if (!string.IsNullOrEmpty(highlight.Summary)) EditorGUILayout.LabelField(highlight.Summary, EditorStyles.wordWrappedMiniLabel);
                EditorGUILayout.LabelField("green captured · orange small part · red rod · grey excluded", EditorStyles.centeredGreyMiniLabel);
                if (GUILayout.Button("Refresh highlight", EditorStyles.miniButton)) { InvalidateHighlight(); }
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
            RequestRepaint?.Invoke(); SceneView.RepaintAll();
        }

        public void OnDrawRightSidebar()
        {
            SyncPreviewData();
            if (sourcePreviewQueued) EditorGUILayout.LabelField("Preparing source preview…", EditorStyles.wordWrappedMiniLabel);
            if (sourcePreviewError != null) {
                EditorGUILayout.HelpBox(sourcePreviewError, MessageType.Warning);
                if (GUILayout.Button("Retry source preview")) InvalidateSourcePreview();
            }
            previews.Draw(previewData);
            DrawSyntheticFaceSelection();
            using (new EditorGUI.DisabledScope(!previews.IsSource)) {
                bool on = EditorGUILayout.ToggleLeft(new GUIContent("Part filter highlight",
                    "Source preview: green kept, orange removed by size, red removed by thickness. Follows the Remesh filter settings, including fully removed hierarchy nodes."), highlightFilterPreview);
                if (on != highlightFilterPreview) { highlightFilterPreview = on; RequestRepaint?.Invoke(); }
            }
            if (highlightFilterPreview && previews.IsSource) {
                EnsureHighlight();
                EditorGUILayout.LabelField("green kept · orange small · red thin", EditorStyles.wordWrappedMiniLabel);
                if (highlight.Error != null) EditorGUILayout.HelpBox(highlight.Error, MessageType.Warning);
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
            previewData.source = pipeline.Primary != null ? pipeline.ProjectionSource(pipeline.Primary, settings) : null;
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
        public bool Get3DContent(List<MeshViewport3D.Item> items)
        {
            SyncPreviewData();
            if (previews.IsSource) {
                if (highlightFilterPreview) {
                    EnsureHighlight();
                    if (highlight.FillPreview(items)) return true;
                }
                for (int i = 0; i < sourceEntries.Count; ++i) {
                    var renderer = sourceRenderers[i];
                    if (renderer) items.Add(new MeshViewport3D.Item(sourceEntries[i].originalMesh,
                        PreviewSpace.LocalToRoot(renderer.transform, previewSourceRoot ? previewSourceRoot.transform : null), renderer.sharedMaterials));
                }
                return true;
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
            using (new EditorGUI.DisabledScope(pipeline.IsRunning)) {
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
                    RequestRepaint?.Invoke();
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
            pipeline.RebuildSyntheticPreview(); input.Use(); RequestRepaint?.Invoke();
        }

        public void OnDrawSidebar()
        {
            EditorGUILayout.LabelField("High-poly → Low-poly", EditorStyles.boldLabel);
            bool busy = pipeline.IsRunning;
            using (new EditorGUI.DisabledScope(busy)) {
                SetSource((GameObject)EditorGUILayout.ObjectField("Source root", source, typeof(GameObject), true));
                using (new EditorGUI.DisabledScope(!source || UvProgress.IsActive))
                    if (GUILayout.Button("Run all stages", GUILayout.Height(26))) Start(RemeshPipeline.Stage.Bake, true);

                if (StageHeader(RemeshPipeline.Stage.Remesh)) {
                    settings.sourceShape = (RemeshShape)EditorGUILayout.EnumPopup(new GUIContent("Shape",
                        "LOD0: voxelize the captured geometry. Bounding box: one box per renderer along the renderer's own axes — a far-LOD proxy; " +
                        "materials and lighting bake from the original geometry, projected onto the box faces. Hull: a coarse blocky voxel hull " +
                        "simplified to a small triangle budget, keeping L/T footprints, courtyards and roof steps. " +
                        "Structure Proxy: experimental planar reconstruction with explicit aperture and slab policies, without global voxelization."), settings.sourceShape);
                    if (settings.sourceShape == RemeshShape.Hull) {
                        settings.hullResolution = EditorGUILayout.IntSlider(new GUIContent("Hull resolution", "Voxels along the longest axis of the coarse pass."), settings.hullResolution, 8, 64);
                        settings.hullTriangles = Mathf.Clamp(EditorGUILayout.IntField(new GUIContent("Hull triangles", "Triangle budget the hull is simplified to."), settings.hullTriangles), 12, 100000);
                    }
                    if (settings.sourceShape == RemeshShape.StructureProxy) DrawStructureProxySettings();
                    settings.minPartSize = EditorGUILayout.Slider(new GUIContent("Exclude parts smaller than",
                        "Connected pieces whose bounds diagonal is below this fraction of the model's diagonal (bolts, railings, debris) are left out before any shape is built. 0 = keep everything."),
                        settings.minPartSize, 0, 0.2f);
                    settings.minRodVoxels = EditorGUILayout.Slider(new GUIContent("Exclude rods thinner than (voxels)",
                        "Connected pieces whose cross-section — the two smaller of their extents along their own axes — is under this many voxel cells " +
                        "(pipes, cables, railings, bolts) are left out; the grid cannot carry their section anyway. Sheets of any thickness (gate leaves, " +
                        "glass panes, decals) stay. A cell is the model's longest side divided by the voxel (or hull) resolution. 0 = keep everything."),
                        settings.minRodVoxels, 0, 4f);
                    settings.lod0Only = EditorGUILayout.Toggle(new GUIContent("LOD0 only",
                        "Capture ignores meshes named Name_LOD1 and higher; LODGroups already contribute LOD0 only."), settings.lod0Only);
                    settings.keepHierarchy = EditorGUILayout.Toggle(new GUIContent("Keep hierarchy",
                        "Remesh every renderer SEPARATELY and save the result as a hierarchy of meshes with per-node baked materials under one root, instead of welding everything into one mesh with one material."), settings.keepHierarchy);
                    if (settings.sourceShape == RemeshShape.StructureProxy && settings.keepHierarchy)
                        EditorGUILayout.HelpBox("Each renderer is reconstructed separately in its own local units. Planes cannot merge across renderers; the triangle budget still applies to the total output.", MessageType.Info);
                    DrawHighlightToggle();
                    using (new EditorGUI.DisabledScope(settings.sourceShape != RemeshShape.LOD0)) {
                        settings.voxelResolution = EditorGUILayout.IntSlider(new GUIContent("Voxel resolution",
                            "Voxels along the model's longest axis. Higher values preserve finer geometry and increase memory use and processing time."),
                            settings.voxelResolution, 4, RemeshSettings.MaxVoxelResolution);
                        settings.solve = EditorGUILayout.Toggle("Fit source surface", settings.solve);
                        settings.shell = EditorGUILayout.Toggle("Two-sided shell", settings.shell);
                        settings.trimToSource = EditorGUILayout.Toggle(new GUIContent("Trim to source surface",
                            "After the voxel remesh, drop the faces the source has no surface for. The voxelizer closes an open sheet (a wall, a roof " +
                            "plane, a curtain) into a thin slab; its back side and rims have no source face nearby with an aligned normal and go. " +
                            "Closed sources are left whole. Turn off to keep the slab, e.g. with Two-sided shell."), settings.trimToSource);
                    }
                    using (new EditorGUI.DisabledScope(settings.sourceShape == RemeshShape.BoundingBox || settings.sourceShape == RemeshShape.StructureProxy ||
                        settings.sourceShape == RemeshShape.LOD0 && settings.shell)) {
                        settings.planarCap = EditorGUILayout.Toggle(new GUIContent("Close holes before remesh",
                            "Weld coincident positions in geometry-only support, then close selected loops using Caps, Bridge or Automatic. " +
                            "Original material/UV donors are preserved. " +
                            "Synthetic surfaces project from the original donor; missing projections remain visible as magenta."), settings.planarCap);
                        if (settings.planarCap) {
                            settings.closureMode = (RemeshClosureMode)EditorGUILayout.EnumPopup(new GUIContent("Closure method","Caps: planar disks and local plane patches. Surface Caps: curved disks with fixed rim vertices. Bridge: exactly two rims; unequal counts supported. Automatic: joins continuing edges or opposite thin skins; other contours try planar Caps, then a curved disk. All methods check topology and intersections within the affected element."),settings.closureMode);
                            if (settings.closureMode == RemeshClosureMode.Bridge || settings.closureMode == RemeshClosureMode.Automatic) {
                                settings.bridgeCapFallback = EditorGUILayout.Toggle(new GUIContent("Cap on Bridge refusal",
                                    "If a paired Bridge fails, try a separate planar Cap on each rim. Each Cap is audited independently. " +
                                    "This can leave separate closed pieces or remove a handle; successful Bridges are kept."), settings.bridgeCapFallback);
                                if (settings.bridgeCapFallback) EditorGUILayout.HelpBox(
                                    "A separate Cap closes each end instead of reconnecting them. Inspect Cap / Bridge before Remesh.", MessageType.Info);
                            }
                            settings.planarCapLocalPlanes = EditorGUILayout.Toggle(new GUIContent("Local compound caps",
                                "Allow a uniquely supported split into two continuous planar arcs. Close the first arc, recheck the new boundary, " +
                                "then recheck the remaining contour. Three-plane corner closures reconstruct their common corner. Ambiguous or intersecting closures are refused; source rim vertices remain fixed."), settings.planarCapLocalPlanes);
                            bool allLoops = string.Equals(settings.planarCapLoops?.Trim(),"all",StringComparison.OrdinalIgnoreCase);
                            bool chooseAll = EditorGUILayout.Toggle(new GUIContent("All boundaries",
                                "Close every detected opening with the chosen method. Bridge requires exactly two loops; use loop numbers to select a pair."),allLoops);
                            if (chooseAll != allLoops) settings.planarCapLoops = chooseAll ? "all" : "0";
                            if (!chooseAll) settings.planarCapLoops = EditorGUILayout.TextField(new GUIContent("Closure loop numbers",
                                "Contour IDs, not a hole count. Comma-separated numbers starting at 0 (e.g. 0,1). Prepare first to inspect available IDs. Solid remesh requires every opening to be closed."),settings.planarCapLoops);
                            if (pipeline.Has(RemeshPipeline.Stage.Prepare) && !string.IsNullOrEmpty(pipeline.ClosureLoopRanges))
                                EditorGUILayout.LabelField("Last prepared loops: " + pipeline.ClosureLoopRanges, EditorStyles.wordWrappedMiniLabel);
                            settings.capPlaneTolerance = Mathf.Max(0,EditorGUILayout.FloatField(new GUIContent("Cap plane tolerance",
                                "Minimum plane-fit tolerance in source-local units (default 0.01). The effective tolerance also allows 0.1% of the local contour span. Boundary vertices stay fixed; topology and intersection checks still apply."),settings.capPlaneTolerance));
                        }
                    }
                    settings.sourceBackfaces = (RemeshBackfaces)EditorGUILayout.EnumPopup(new GUIContent("Source backfaces",
                        "Whether the source's back faces count as surface. From materials: two-sided when a material's cull mode is Off or its double-sided " +
                        "switch is on (a Cull Off written into the shader itself is not detectable — use Always). The trim still keeps one sheet; the result " +
                        "material renders both sides instead, and the bake samples two-sided faces from either side. Never: only fronts count."), settings.sourceBackfaces);
                    StageButton(RemeshPipeline.Stage.Prepare, settings.sourceShape == RemeshShape.StructureProxy ? "Prepare source" : "Prepare / inspect Cap & Bridge");
                    if (pipeline.Has(RemeshPipeline.Stage.Prepare))
                        EditorGUILayout.LabelField(pipeline.ClosureSummary, EditorStyles.wordWrappedMiniLabel);
                    if (!string.IsNullOrEmpty(pipeline.ClosureSelectionWarning))
                        EditorGUILayout.HelpBox(pipeline.ClosureSelectionWarning, MessageType.Warning);
                    EditorGUILayout.LabelField(settings.sourceShape == RemeshShape.StructureProxy
                        ? "Common small-part and rod filters apply before reconstruction. Cap / Bridge is bypassed; the original uncapped geometry supplies the bake."
                        : "Closes one contour (or one Bridge pair) at a time. Preparation stops before native Remesh; inspect the Cap / Bridge preview first.", EditorStyles.wordWrappedMiniLabel);
                    if (settings.sourceShape == RemeshShape.StructureProxy && !string.IsNullOrEmpty(pipeline.StructureProxySummary))
                        EditorGUILayout.LabelField(pipeline.StructureProxySummary, EditorStyles.wordWrappedMiniLabel);
                    StageButton(RemeshPipeline.Stage.Remesh, "Remesh");
                }
                if (StageHeader(RemeshPipeline.Stage.Simplify)) {
                    bool preserveStructure = settings.sourceShape == RemeshShape.StructureProxy;
                    if (preserveStructure)
                        EditorGUILayout.HelpBox("Structure Proxy keeps the reconstructed contours unchanged. Generic simplification is bypassed; tune its triangle budget and reconstruction settings above.", MessageType.Info);
                    using (new EditorGUI.DisabledScope(preserveStructure))
                        settings.simplify = EditorGUILayout.Toggle("Simplify", settings.simplify);
                    using (new EditorGUI.DisabledScope(!settings.simplify || preserveStructure)) {
                        settings.maximumError = EditorGUILayout.Slider(new GUIContent("Maximum error",
                            "Relative to the mesh size. Flat areas collapse first; raise it for fewer triangles."), settings.maximumError, 0, 0.2f);
                        using (new EditorGUILayout.HorizontalScope()) {
                            settings.targetTriangles = Mathf.Clamp(EditorGUILayout.IntField(new GUIContent("Stop at triangles",
                                "A nonzero count stops reduction even if the shape could be represented with fewer triangles. 0 = reduce until Maximum error is reached."),
                                settings.targetTriangles), 0, 5000000);
                            using (new EditorGUI.DisabledScope(settings.targetTriangles == 0))
                                if (GUILayout.Button(new GUIContent("Error only", "Remove the triangle-count stop. Flat surfaces can collapse to a few faces; Maximum error still protects the shape."), GUILayout.Width(75)))
                                    settings.targetTriangles = 0;
                        }
                        EditorGUILayout.LabelField(settings.targetTriangles == 0 ? "Adaptive reduction: surface error only." :
                            $"Stops at {settings.targetTriangles:N0} triangles even if further reduction is possible.", EditorStyles.wordWrappedMiniLabel);
                        settings.regularize = (RemeshRegularize)EditorGUILayout.EnumPopup(new GUIContent("Regularize",
                            "None keeps density where the shape needs it; Light/Strong even out triangle sizes."), settings.regularize);
                        settings.preserveFolds = EditorGUILayout.Toggle("Preserve folds", settings.preserveFolds);
                        settings.pruneSmallParts = EditorGUILayout.Toggle("Remove small parts", settings.pruneSmallParts);
                    }
                    if (pipeline.Has(RemeshPipeline.Stage.Simplify) && settings.simplify && !preserveStructure)
                        EditorGUILayout.LabelField($"Achieved error {pipeline.SimplifyError:0.#####}", EditorStyles.miniLabel);
                    StageButton(RemeshPipeline.Stage.Simplify, preserveStructure ? "Continue with reconstructed geometry" : "Simplify");
                }
                if (StageHeader(RemeshPipeline.Stage.Unwrap)) {
                    settings.hardEdges = (RemeshHardEdges)EditorGUILayout.EnumPopup(new GUIContent("Hard edges",
                        "Final normals after unwrap. Angle: crease angle. UV islands: hard along island borders, smooth inside. These modes do not change UV charting."), settings.hardEdges);
                    bool angle = settings.hardEdges == RemeshHardEdges.Angle || settings.hardEdges == RemeshHardEdges.UvIslandsAndAngle;
                    using (new EditorGUI.DisabledScope(!angle))
                        settings.normalCrease = EditorGUILayout.Slider("Crease angle", settings.normalCrease, 0, 180);
                    settings.normalWeighting = (RemeshNormalWeighting)EditorGUILayout.EnumPopup(new GUIContent("Normal weighting",
                        "How face normals are weighted when the UV-split vertex normals are regenerated — the Blender Weighted Normal " +
                        "analog. Face area is meshopt's own accumulation; corner angle pulls sharp corners harder; both multiply them."),
                        settings.normalWeighting);
                    settings.normalSmoothing = EditorGUILayout.Slider(new GUIContent("Normal smoothing",
                        "Applied after UV generation, so it works with every hard-edge mode: smoothing flows along the surface " +
                        "and stops at crease edges and island borders alike."),
                        settings.normalSmoothing, 0, 10);
                    settings.textureResolution = EditorGUILayout.IntPopup("Texture size", settings.textureResolution,
                        new[] { "512", "1024", "2048", "4096" }, new[] { 512, 1024, 2048, 4096 });
                    settings.padding = EditorGUILayout.IntSlider("Atlas padding", settings.padding, 1, 32);
                    settings.reduceUvFragmentation = EditorGUILayout.Toggle(new GUIContent("Reduce UV fragmentation",
                        "Compare the current chart settings with two alternatives; keep fewer islands and small fragments only within bounded UV stretch. " +
                        "Crease edges, island size limits and packing stay as configured. Adds up to two unwrap passes on the worker."),
                        settings.reduceUvFragmentation);
                    settings.mergeCharts = EditorGUILayout.Toggle(new GUIContent("Merge charts",
                        "Deterministically merges adjacent island pairs whose seam UVs align within bounded stretch and texel density, " +
                        "respecting max island area/border. Relaxes the resulting UV islands to reduce distortion before packing. Adds one xatlas pack pass on the worker."),
                        settings.mergeCharts);
                    chartFold = EditorGUILayout.Foldout(chartFold, "Islands & packing", true);
                    if (chartFold) {
                        using (new EditorGUI.IndentLevelScope()) {
                            if (GUILayout.Button(new GUIContent("Recommended xatlas settings", "Apply tested island-growth and packing defaults."))) {
                                settings.ApplyDefaultXatlasSettings();
                                SaveSettings();
                            }
                            settings.chartMaxCost = EditorGUILayout.Slider(new GUIContent("Max cost", "Lower = more, smaller islands."), settings.chartMaxCost, 0.1f, 10);
                            settings.chartNormalDeviation = EditorGUILayout.Slider(new GUIContent("Normal deviation", "Penalty for bending inside one island."), settings.chartNormalDeviation, 0, 10);
                            settings.chartNormalSeam = EditorGUILayout.Slider(new GUIContent("Hard edge seam", "Prefer island borders on hard edges (>1000 always)."), settings.chartNormalSeam, 0, 1000);
                            settings.chartStraightness = EditorGUILayout.Slider(new GUIContent("Straightness", "Prefer straight island borders."), settings.chartStraightness, 0, 20);
                            settings.chartRoundness = EditorGUILayout.Slider(new GUIContent("Roundness", "Prefer compact islands."), settings.chartRoundness, 0, 1);
                            settings.chartIterations = EditorGUILayout.IntSlider("Iterations", settings.chartIterations, 1, 16);
                            settings.maxChartArea = Mathf.Max(0, EditorGUILayout.FloatField(new GUIContent("Max island area", "Source units², 0 = no limit."), settings.maxChartArea));
                            settings.maxChartBoundary = Mathf.Max(0, EditorGUILayout.FloatField(new GUIContent("Max island border", "Source units, 0 = no limit."), settings.maxChartBoundary));
                            settings.packRotate = EditorGUILayout.Toggle("Rotate islands", settings.packRotate);
                            settings.packBlockAlign = EditorGUILayout.Toggle("Align to 4×4 blocks", settings.packBlockAlign);
                            settings.packBruteForce = EditorGUILayout.Toggle(new GUIContent("Best packing (slow)"), settings.packBruteForce);
                        }
                    }
                    StageButton(RemeshPipeline.Stage.Unwrap, "Unwrap");
                }
                if (StageHeader(RemeshPipeline.Stage.Bake)) {
                    if (settings.sourceShape == RemeshShape.StructureProxy)
                        EditorGUILayout.HelpBox("Structure Proxy always bakes from the original captured source, including filtered-out windows and detail. The saved donor preference for other shapes is unchanged.", MessageType.Info);
                    else settings.bakeFilteredParts = EditorGUILayout.Toggle(new GUIContent("Bake filtered-out parts",
                            "Project materials, lighting, AO and vertex colors from the full captured source, including small and thin parts removed before Remesh. In Keep hierarchy, also includes fully filtered renderers. Only Bake needs to rerun; projection distance and backface rules still apply."), settings.bakeFilteredParts);
                    settings.bakeMode = (RemeshBakeMode)EditorGUILayout.EnumPopup(new GUIContent("Bake mode",
                        "Materials transfers the source maps. Beauty bakes the object as the player sees it — realtime/mixed light with ray shadows, " +
                        "lightmaps, ambient and reflection probes folded into one lit BaseColor texture; the saved material becomes Unlit. " +
                        "Specular uses the scene view camera's position at bake time."), settings.bakeMode);
                    if (settings.sourceShape == RemeshShape.LOD0) {
                        settings.projectionDistance = EditorGUILayout.Slider(new GUIContent("Projection / bounds",
                            "Ray travel each way from the result surface, as a fraction of the source diagonal. The cage preview in the 3D view shows the shells the rays start and end on."),
                            settings.projectionDistance, 0.001f, 0.2f);
                        settings.cageSmoothing = EditorGUILayout.Slider(new GUIContent("Cage smoothing",
                            "Smoothing passes over the cage directions (welded across UV and crease splits, kept apart on double-sided sheets). 0 casts along the raw averaged normals; more flattens the decimation's sliver noise out of the ray directions."),
                            settings.cageSmoothing, 0f, 10f);
                        settings.cageFit = EditorGUILayout.Toggle(new GUIContent("Fit cage to source",
                            "Measure where the source sits along each cage ray and reach that far (1× to 8× the projection distance), instead of one global distance: fewer missed texels where the decimation drifted, no deep rays where it stayed close."),
                            settings.cageFit);
                    }
                    else
                        settings.proxyDepth = EditorGUILayout.Slider(new GUIContent("Proxy search depth",
                            "How deep behind a proxy face a texel looks for the source, as a fraction of the model's diagonal: the ray along the face " +
                            "normal, then the nearest surface within the same reach. Short keeps each face to what sits behind it and bakes fast; " +
                            "long lets a face see across courtyards and costs a full traversal per empty texel."), settings.proxyDepth, 0.01f, 1f);
                    settings.bakeSamples = EditorGUILayout.IntPopup(new GUIContent("Samples per texel", "Integrate texel coverage over the surface, including neighbouring faces across UV seams. More samples capture finer texture detail."),
                        settings.bakeSamples, Array.ConvertAll(SampleNames, n => new GUIContent(n)), SampleCounts);
                    settings.dilationRadius = Mathf.Clamp(EditorGUILayout.IntField(new GUIContent("Dilation radius (px)",
                        "After atlas padding, extend each shell by this additional radius, sampling the connected 3D surface across UV seams. Open edges clamp to their surface boundary. 0 keeps padding alone."),
                        settings.dilationRadius), 0, RemeshSettings.MaxDilationRadius);
                    using (new EditorGUI.DisabledScope(!GpuBvh.Supported))
                        settings.gpuProjection = EditorGUILayout.Toggle(new GUIContent("GPU projection",
                            GpuBvh.Supported ? "Run the projection rays and nearest-point fallbacks on the GPU (BvhQueries.compute). Same results as the CPU BVH, usually several times faster on large atlases."
                                             : "This platform has no compute shaders; the bake runs on the CPU."), settings.gpuProjection);
                    settings.bakeSourceAO = EditorGUILayout.Toggle(new GUIContent("Bake source AO",
                        "Calculate ambient occlusion at projected source samples instead of only transferring the material's AO map. AO rays run on CPU workers."), settings.bakeSourceAO);
                    if (settings.bakeSourceAO) {
                        settings.sourceAO ??= new SourceAoSettings();
                        TextureAoBakePanel.DrawSourceSettings(settings.sourceAO);
                        settings.multiplySourceAO = EditorGUILayout.Toggle("Multiply source AO map", settings.multiplySourceAO);
                    }
                    settings.transferVertexColor = EditorGUILayout.Toggle("Vertex color (RGB)", settings.transferVertexColor);
                    settings.transferVertexAlpha = EditorGUILayout.Toggle("Vertex alpha", settings.transferVertexAlpha);
                    settings.vertexColorTint = EditorGUILayout.Toggle(new GUIContent("Vertex color tints albedo",
                        "Multiply the projected albedo by the source vertex color (RGB), the way vertex-tinting shaders read it. Meshes without vertex colors are unaffected; turn off for shaders that ignore the vertex color."), settings.vertexColorTint);
                    if (pipeline.Has(RemeshPipeline.Stage.Remesh) && !settings.UseUnfilteredBakeSource && !pipeline.SourceHasColors && (settings.transferVertexColor || settings.transferVertexAlpha))
                        EditorGUILayout.HelpBox("The source has no vertex colors; the transfer writes white.", MessageType.None);
                    StageButton(RemeshPipeline.Stage.Bake, "Bake");
                }
                EditorGUILayout.HelpBox(settings.sourceShape == RemeshShape.StructureProxy
                    ? "Experimental planar reconstruction. Verify silhouettes, real openings and projection quality. It does not automatically recognize building structure."
                    : "Experimental voxel remesh. Thin details and small gaps may disappear.", MessageType.Info);
            }
            if (busy)
                using (new EditorGUI.DisabledScope(!pipeline.CanCancel))
                    if (GUILayout.Button("Cancel (after current native phase)")) pipeline.Cancel();
            var maps = pipeline.Maps;
            EditorGUILayout.HelpBox(Status, maps != null && maps.misses > 0 ? MessageType.Warning : MessageType.None);
            if (pipeline.Has(RemeshPipeline.Stage.Bake)) DrawSave();
        }

        void DrawSave()
        {
            var result = pipeline.ResultMesh;
            EditorGUILayout.LabelField(pipeline.IsHierarchy
                ? $"{pipeline.Nodes.Count} node(s) · largest {result.vertexCount:N0} vertices · {result.GetIndexCount(0) / 3:N0} triangles"
                : $"{result.vertexCount:N0} vertices · {result.GetIndexCount(0) / 3:N0} triangles");
            settings.normalizeSize = EditorGUILayout.Toggle(new GUIContent("Normalize saved transform",
                "Bakes the captured world rotation and scale into the saved geometry, preserving its size and orientation " +
                "with Position 0, Rotation 0, Scale 1 (100% in a meter-based 3ds Max scene). Normalized FBX uses meters and Z-up axes. Off: the saved transform carries the " +
                "source's scale instead. Keep-hierarchy saves always carry the scale on the root."),
                settings.normalizeSize);
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            var fbxSettings = FbxWriteSettings.FromProject();
            EditorGUILayout.LabelField("FBX output", fbxSettings.FormatName +
                (fbxSettings.EmbedTextures ? ", embedded textures" : ", external textures"));
            if (GUILayout.Button("FBX export settings…")) SettingsService.OpenProjectSettings("Project/Mesh Lab");
#else
            EditorGUILayout.HelpBox("Install com.unity.formats.fbx for FBX export.", MessageType.None);
#endif
            EditorGUILayout.LabelField("Save using the shared footer below (includes maps and prefab).", EditorStyles.wordWrappedMiniLabel);
        }

        void DrawStructureProxySettings()
        {
            if (settings.structureProxy == null) settings.structureProxy = new StructureProxySettings();
            var s = settings.structureProxy;
            s.Algorithm = (StructureProxyAlgorithm)EditorGUILayout.EnumPopup("Structure algorithm", s.Algorithm);
            bool persistent = s.Algorithm == StructureProxyAlgorithm.PersistentEnvelope;
            EditorGUILayout.HelpBox(persistent
                ? "Experimental persistent envelope. Uses captured structure and geometric evidence to select supported planes. Evidence can be incomplete; inspect every side, projections, courtyards and real damage. Distances and regions use capture-local units, not world metres."
                : "Experimental planar reconstruction, not automatic building recognition. Distances and region bounds use capture-local units (not world metres). Inspect silhouettes and damage before using the result.", MessageType.Info);
            if (persistent) DrawPersistentStructureSettings(s);
            s.MaxTriangleCount = Mathf.Max(1, EditorGUILayout.IntField(new GUIContent("Structure triangle budget",
                "Maximum triangles across the complete result. An oversized candidate is rejected, never silently decimated or exported as success."), s.MaxTriangleCount));
            s.CellSize = EditorGUILayout.FloatField(new GUIContent("Contour cell size", "2D sampling spacing in capture-local units. Narrower features can alias; lower values need more memory."), s.CellSize);
            s.ContourTolerance = EditorGUILayout.FloatField(new GUIContent("Contour reduction tolerance", "Maximum displacement from the sampled contour in capture-local units. 0 preserves raster edges exactly. Protected opening edges stay fixed; inspect damage and silhouettes after reduction."), s.ContourTolerance);
            s.PlaneDistanceTolerance = EditorGUILayout.FloatField(new GUIContent("Plane distance tolerance", "Maximum source-vertex distance from its grouped plane in capture-local units."), s.PlaneDistanceTolerance);
            s.PlaneAngleDegrees = EditorGUILayout.Slider(new GUIContent("Plane angle tolerance", "Maximum normal difference in degrees; damage contours still need inspection."), s.PlaneAngleDegrees, 0, 30);
            s.FillSmallHoles = EditorGUILayout.Toggle(new GUIContent(persistent ? "Fill apertures on other planes" : "Flatten bounded apertures", "Fill enclosed plane holes only when both limits below are met. This does not identify windows semantically. Protect true passages and courtyard openings with regions."), s.FillSmallHoles);
            bool facadeFill = persistent && s.Persistent != null && s.Persistent.FlattenFacadeOpenings;
            if (s.FillSmallHoles || facadeFill) {
                s.MaximumHoleArea = EditorGUILayout.FloatField(new GUIContent("Maximum aperture area", "Both area and diameter must be positive. Area is in squared capture-local units."), s.MaximumHoleArea);
                s.MaximumHoleDiameter = EditorGUILayout.FloatField(new GUIContent("Maximum aperture diameter", "Maximum diameter in capture-local units. Larger openings and edge-connected damage stay open."), s.MaximumHoleDiameter);
                EditorGUILayout.HelpBox("Windows and damage can be the same size. Both limits must be positive; zero disables facade filling. Protect real passages and courtyards with Keep enclosed openings. Protect boundary movement alone allows bounded windows to fill while freezing rupture contours. Filled windows use the original-source bake.", MessageType.Warning);
            }
            s.ExtrusionDepth = EditorGUILayout.FloatField(new GUIContent("Explicit slab depth", "0 keeps reconstructed surfaces. A positive capture-local depth adds a slab behind every reconstructed plane. This is an authored policy, not proven source thickness; slabs may overlap."), s.ExtrusionDepth);
            s.MinimumComponentArea = EditorGUILayout.FloatField(new GUIContent("Minimum planar component area", "Remove disconnected planar components below this area in squared capture-local units. 0 keeps all components."), s.MinimumComponentArea);
            settings.voxelResolution = EditorGUILayout.IntSlider(new GUIContent("Part-filter reference resolution", "Used only to size the common rod filter in this mode; reconstruction itself is not voxelized."), settings.voxelResolution, 4, RemeshSettings.MaxVoxelResolution);
            structureProxyAdvanced = EditorGUILayout.Foldout(structureProxyAdvanced, "Regions, diagnostics and resource limits", true);
            if (!structureProxyAdvanced) return;
            s.SampleVisibility = EditorGUILayout.Toggle(new GUIContent("Sample visibility diagnostics", "Sparse normal-ray samples report exposure and thickness hints. They are not a proof of exterior visibility or a watertight volume."), s.SampleVisibility);
            s.CullOccludedPatches = EditorGUILayout.Toggle(new GUIContent("Heuristic occlusion cull (risky)", "Opt-in removal using sparse face-centroid rays. Visible recesses or damage may be removed. Off by default."), s.CullOccludedPatches);
            if (s.CullOccludedPatches) EditorGUILayout.HelpBox("Occlusion removal uses only sparse samples, not a visibility proof. It may remove visible structure. Inspect the result from all directions.", MessageType.Warning);
            s.MaximumThicknessProbe = EditorGUILayout.FloatField(new GUIContent("Maximum thickness probe", "Diagnostic ray reach in capture-local units; never used as automatic slab depth."), s.MaximumThicknessProbe);
            s.MaxGridCells = EditorGUILayout.IntField("Maximum cells per patch", s.MaxGridCells);
            s.MaxTotalGridCells = EditorGUILayout.IntField("Maximum total cells", s.MaxTotalGridCells);
            s.MaxPlaneComparisons = EditorGUILayout.IntField("Maximum plane comparisons", s.MaxPlaneComparisons);
            var regions = s.Regions ?? Array.Empty<StructureProxyRegion>();
            int count = Mathf.Clamp(EditorGUILayout.IntField("Policy region count", regions.Length), 0, 64);
            if (count != regions.Length) Array.Resize(ref regions, count);
            for (int i = 0; i < regions.Length; ++i) {
                var region = regions[i];
                region.Bounds = EditorGUILayout.BoundsField($"Region {i + 1} (local)", region.Bounds);
                region.ProtectBoundary = EditorGUILayout.Toggle(new GUIContent("Protect boundary movement", "Freeze contour/join displacement in this region while permitting explicitly bounded enclosed-aperture filling. This does not force all small source details to remain."), region.ProtectBoundary);
                region.ProtectOpenings = EditorGUILayout.Toggle(new GUIContent("Keep enclosed openings", "Preserve enclosed holes and their boundaries, including true passages and courtyards. This is the existing ProtectOpenings policy and also prevents window filling in this region."), region.ProtectOpenings);
                region.ExcludeGeometry = EditorGUILayout.Toggle(new GUIContent("Exclude contained triangles", "Only source triangles wholly within this region are excluded. This affects geometry, not the original bake donor."), region.ExcludeGeometry);
                regions[i] = region;
            }
            s.Regions = regions;
        }

        static void DrawPersistentStructureSettings(StructureProxySettings settings)
        {
            if (settings.Persistent == null) settings.Persistent = new StructureProxyPersistentSettings();
            var p = settings.Persistent;
            p.FlattenFacadeOpenings = EditorGUILayout.Toggle(new GUIContent("Opaque facade apertures",
                "Explicit envelope policy for selected facade patches. Window appearance comes from the original source bake. This does not identify windows semantically; protect courtyards and real breaks with regions."), p.FlattenFacadeOpenings);
            if (p.FlattenFacadeOpenings)
                EditorGUILayout.HelpBox("Selected facades may cover enclosed apertures. Protect real openings and courtyards before reconstruction. Thin source details remain in the bake donor.", MessageType.Warning);
            p.DominantSpanFraction = EditorGUILayout.FloatField(new GUIContent("Dominant span fraction", "Structural span relative to captured geometry size; not a fixed building height."), p.DominantSpanFraction);
            p.MinimumAreaFraction = EditorGUILayout.FloatField(new GUIContent("Minimum area fraction", "Structural support area relative to squared captured geometry size."), p.MinimumAreaFraction);
            p.RequireExteriorEvidence = EditorGUILayout.Toggle(new GUIContent("Require exterior evidence", "Source ray samples support patch selection but cannot prove exterior visibility."), p.RequireExteriorEvidence);
            p.ExteriorSamplesPerPatch = EditorGUILayout.IntField("Exterior samples per patch", p.ExteriorSamplesPerPatch);
            p.PreserveSlabOwners = EditorGUILayout.Toggle(new GUIContent("Retain supported slab owners", "Use owner bounds together with geometric support. Thin bounds alone are not proof of a slab."), p.PreserveSlabOwners);
            p.MaximumSlabThicknessRatio = EditorGUILayout.FloatField("Maximum slab thickness ratio", p.MaximumSlabThicknessRatio);
            p.RecoverSourceTransitions = EditorGUILayout.Toggle(new GUIContent("Recover source gaps (experimental)", "Recover connected source sheets supported by two distinct emitted primary-plane boundaries and missing sampled source coverage."), p.RecoverSourceTransitions);
            if (p.RecoverSourceTransitions)
                EditorGUILayout.HelpBox("Experimental gap recovery uses boundary contacts and sampled source coverage. Review the resulting seams and triangle count; this is not a completeness or watertightness guarantee. Disabled by default; existing saved choices remain unchanged.", MessageType.Warning);
            p.EnableSharedPlaneJoins = EditorGUILayout.Toggle(new GUIContent("Bounded plane-edge joins", "Only finite neighboring edges may move within the limits. This is not global closure or watertight certification."), p.EnableSharedPlaneJoins);
            if (p.EnableSharedPlaneJoins) {
                p.MaximumJoinDistance = EditorGUILayout.FloatField("Maximum join displacement", p.MaximumJoinDistance);
                p.MaximumJoinResidual = EditorGUILayout.FloatField("Maximum join plane residual", p.MaximumJoinResidual);
            }
            p.ExactContourRecovery = EditorGUILayout.Toggle(new GUIContent("Recover exact sampled contours", "If contour reduction is unsafe, retain the exact sampled boundary and report the recovery. The total triangle budget still applies."), p.ExactContourRecovery);
            p.SupplementInstancePrimitives = EditorGUILayout.Toggle(new GUIContent("Supplement omitted structural owners", "Experimental opt-in: add measured supports/slabs or validated source-backed planar sheets after ownership, visibility, overlap and protection checks. Planar sheets also need visibility against the retained proxy. The combined triangle budget still applies."), p.SupplementInstancePrimitives);
            p.EnableBoundedBoundaryCleanup = EditorGUILayout.Toggle(new GUIContent("Bound near-collinear boundary cleanup",
                "Experimental, disabled by default. Reduce near-straight contours only with a per-plane displacement and topology certificate. Contacts with retained noncoplanar patches are not certified. Protected contours never move. Filled-hole domains use a separate certificate against the approved policy surface and retain original filled footprints. Removed-component domains keep their exact path."), p.EnableBoundedBoundaryCleanup);
            if (p.EnableBoundedBoundaryCleanup) {
                p.MaximumBoundedBoundarySurfaceError = EditorGUILayout.FloatField(new GUIContent("Maximum boundary-cleanup surface error",
                    "Explicit two-way allowance in capture-local geometry units, including certified contour displacement and float rounding. Reports distinguish source-supported and approved policy surfaces. Plane and contour tolerances remain additional limits."), p.MaximumBoundedBoundarySurfaceError);
                EditorGUILayout.HelpBox("Bounded cleanup changes geometry within an explicit allowance. Filled-hole domains are compared with their already-approved policy surface, not the original source. No global source-surface or cross-patch seam guarantee is implied. Inspect all silhouettes and damage; the triangle budget still applies.", MessageType.Warning);
            }
            p.EnableCoarseShell = EditorGUILayout.Toggle(new GUIContent("Rebuild certified coarse shell",
                "Experimental, disabled by default. Replace admitted source-supported plane families with new simple geometry only after an independent error and boundary certificate. Failed proofs retain the prior family and report a conflict."), p.EnableCoarseShell);
            if (p.EnableCoarseShell) {
                p.MaximumCoarseShellSurfaceError = EditorGUILayout.FloatField(new GUIContent("Maximum coarse-shell surface error",
                    "Explicit maximum source-to-shell and shell-to-source distance in capture-local geometry units, not pixels or world metres. Independent of grouping, contour and join tolerances. The triangle budget and protected boundaries still apply."), p.MaximumCoarseShellSurfaceError);
                EditorGUILayout.HelpBox("Coarse-shell reconstruction requires an explicit geometric error allowance. The initial 0.055 capture-local units is not a visual quality guarantee. Unsupported replacements report a conflict; inspect every side before using a result.", MessageType.Warning);
            }
        }

        bool StageHeader(RemeshPipeline.Stage stage)
        {
            int i = (int)stage;
            string summary = pipeline.Summary(stage);
            bool stale = pipeline.IsStale(stage, settings, source);
            string title = stage == RemeshPipeline.Stage.Remesh && settings.sourceShape == RemeshShape.StructureProxy
                ? "1 - Structure Proxy (experimental)" : StageTitles[i];
            string label = title + (summary == null ? "" : "   -   " + summary + (stale ? " (settings changed)" : ""));
            EditorGUILayout.Space(3);
            folds[i] = EditorGUILayout.Foldout(folds[i], label, true, EditorStyles.foldoutHeader);
            return folds[i];
        }

        void StageButton(RemeshPipeline.Stage stage, string label)
        {
            using (new EditorGUI.DisabledScope(!source && (!pipeline.Has(RemeshPipeline.Stage.Prepare) || stage == RemeshPipeline.Stage.Prepare) || UvProgress.IsActive))
                if (GUILayout.Button(label)) Start(stage, false);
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
            catch (Exception e) { UvtLog.Error("[Remesh] Stage failed: " + e); saveStatus = e.Message; RequestRepaint?.Invoke(); return; }
            if (ok)
                previews.Show(target == RemeshPipeline.Stage.Prepare ? RemeshPreview.Stage.Closure : target == RemeshPipeline.Stage.Remesh ? RemeshPreview.Stage.Remesh :
                    target == RemeshPipeline.Stage.Simplify ? RemeshPreview.Stage.Simplified : RemeshPreview.Stage.Result);
            else if (pipeline.Has(RemeshPipeline.Stage.Prepare) && !pipeline.Has(RemeshPipeline.Stage.Remesh))
                previews.Show(RemeshPreview.Stage.Closure);
            RequestRepaint?.Invoke();
        }

        public bool CanSaveMeshAssets => !pipeline.IsRunning && !UvProgress.IsActive && pipeline.Has(RemeshPipeline.Stage.Bake);
        public bool CanExportFbx => CanSaveMeshAssets;
        public void SaveMeshAssets() => Save(meshAssetsOnly: true);

        internal static string SourceFbx(GameObject capturedSource) => MeshAssetOperations.ResolveModelFbx(capturedSource);

        public void ExportFbx(bool overwriteSource)
        {
            if (!CanExportFbx) return;
            string target = null;
            if (overwriteSource)
            {
                target = pipeline.CapturedFbxPath;
                if (target == null || !(AssetImporter.GetAtPath(target) is ModelImporter)) { saveStatus = "Captured model must belong to a single source FBX. Use Export New FBX."; UvtLog.Warn("[Remesh] " + saveStatus); return; }
                if (!EditorUtility.DisplayDialog("Overwrite Source FBX",
                    "Replace '" + System.IO.Path.GetFileName(target) + "' with the complete baked Remesh result?\n\n" +
                    "This replaces the model geometry and LOD hierarchy with the captured result. Maps, materials and a prefab are saved alongside it.", "Overwrite", "Cancel")) return;
            }
            Save(outputFbxPath: target);
        }

        void Save(string outputFbxPath = null, bool meshAssetsOnly = false)
        {
            string parent = (pipeline.CapturedFbxPath != null ? RemeshExporter.ResolveDefaultFolder(pipeline.CapturedFbxPath)
                : RemeshExporter.ResolveDefaultFolder(pipeline.CapturedSource)) ?? RemeshExporter.PickFolder(out saveStatus);
            if (parent == null) return;
            try { saveStatus = RemeshExporter.Export(pipeline, settings, parent, outputFbxPath, meshAssetsOnly, fbxModel: !meshAssetsOnly); }
            catch (Exception e) { saveStatus = e.Message; }
            RequestRepaint?.Invoke();
        }
    }
}
