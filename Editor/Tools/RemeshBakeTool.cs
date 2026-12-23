using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>
    /// The Remesh &amp; Bake tab: which model it works on, what the canvas shows of it and the right column.
    /// The left column stands in RemeshBakeTool.Stages.cs (the settings most people need, the run, the four stages)
    /// and RemeshBakeTool.Result.cs (the result, its save, and the work that is not saved yet). The stage work itself
    /// lives in <see cref="RemeshPipeline"/>, the export in <see cref="RemeshExporter"/>.
    /// </summary>
    [MeshLabTool("remesh_bake", MeshLabLibraries.Remesh, MeshLabLibraries.Baking, MeshLabLibraries.Assets)]
    internal sealed partial class RemeshBakeTool : MeshLabTab, IUvToolRightSidebar, IUvTool3D, IUvTool3DInput, IUvToolUvContent, IUvToolWindowPreferences,
        IUvToolFbxExport, IUvToolOwnSave, IUvToolUnsaved, IUvToolWorkRoot, IUvToolOwnModel
    {
        public override string ToolName => "Remesh & Bake";
        public override string ToolId => "remesh_bake";
        public override int ToolOrder => 35;

        // Settings survive domain reloads and tab switches so a tuned pipeline
        // does not silently reset to defaults between runs.
        const string SettingsKey = "MeshLab.LessonWalk.RemeshBake";

        GameObject source, lastSelection;
        readonly RemeshSettings settings = new RemeshSettings();
        readonly RemeshPipeline pipeline = new RemeshPipeline();
        readonly RemeshCaptureHighlight highlight = new RemeshCaptureHighlight();
        // Show left-out parts: the original painted by what the size limits keep, in the Scene view and the canvas alike.
        internal bool highlightFilterPreview;
        bool highlightQueued;
        readonly RemeshPreview previews = new RemeshPreview();
        readonly RemeshPreview.Data previewData = new RemeshPreview.Data();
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
        // A root of several meshes without a LODGroup is no model of the window's, and the tab works on it all the same.
        GameObject IUvToolOwnModel.Model => source;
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
            previews.PickPart = LookAtPart;
            pipeline.Changed = () => Repaint();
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
            stage == RemeshPipeline.Stage.Prepare ? "Reading the model" : StageTitles[(int)stage];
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
            EditorApplication.hierarchyChanged -= InvalidateSourcePreview;
            ClearSourcePreview();
        }

        // Source root follows the hierarchy selection, as the status text asks. A pick
        // made in the field holds until the selection changes, also across tab
        // switches. A LOD child resolves to its LODGroup so the bake keeps the
        // LOD0-only contract. Selections without a mesh or skinned renderer (lights,
        // cameras) and selections made during a bake leave the source as is, and so does
        // any selection while a result is not saved: the box Result would then stand under
        // another model's name. That selection is taken once the result is saved or dropped.
        internal void FollowSelection()
        {
            var selected = Selection.activeGameObject;
            if (selected == lastSelection || pipeline.Unsaved) return;
            lastSelection = selected;
            // The tab's own Show and Place in Scene select objects to look at, not to remesh.
            if (selected && shownObjects.Contains(selected)) return;
            shownObjects.Clear();
            if (!selected || pipeline.IsRunning) return;
            var group = selected.GetComponentInParent<LODGroup>();
            var root = group ? group.gameObject : selected;
            if (!root.GetComponentInChildren<MeshRenderer>() && !root.GetComponentInChildren<SkinnedMeshRenderer>()) return;
            SetSource(root);
            Repaint();
        }

        readonly HashSet<GameObject> shownObjects = new HashSet<GameObject>();

        // Selects objects in the scene without taking one as the source.
        void SelectToLook(params GameObject[] objects)
        {
            shownObjects.Clear();
            foreach (var go in objects) if (go) shownObjects.Add(go);
            if (shownObjects.Count == 0) return;
            var picked = new GameObject[shownObjects.Count];
            shownObjects.CopyTo(picked);
            Selection.objects = picked;
            EditorGUIUtility.PingObject(picked[0]);
        }

        internal void SetSource(GameObject root)
        {
            if (source == root) return;
            source = root;
            // The canvas goes with the model: the stages it would still show are of the one before.
            if (root && pipeline.Nodes.Count > 0) previews.Show(RemeshPreview.Stage.Source);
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
            sourceDiagonal = sourceLongestSide = 0;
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
            var bounds = new Bounds(); bool measured = false;
            foreach (var renderer in renderers) {
                int before = entries.Count;
                string error = ReadSourcePreview(renderer, entries, read, ref vertices, ref triangles);
                if (error == null && entries.Count > before)
                    Encapsulate(ref bounds, ref measured, entries[before].originalMesh.bounds, PreviewSpace.LocalToRoot(renderer.transform, root.transform));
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
            var size = Vector3.Scale(bounds.size, root.transform.lossyScale);
            sourceDiagonal = size.magnitude;
            sourceLongestSide = Mathf.Max(Mathf.Abs(size.x), Mathf.Abs(size.y), Mathf.Abs(size.z));
        }

        // The original's size in the scene, for the settings that are parts of it; 0 until its preview is read.
        float sourceDiagonal, sourceLongestSide;

        static void Encapsulate(ref Bounds all, ref bool measured, Bounds local, Matrix4x4 toRoot)
        {
            for (int corner = 0; corner < 8; ++corner) {
                var p = toRoot.MultiplyPoint3x4(local.center + Vector3.Scale(local.extents,
                    new Vector3((corner & 1) == 0 ? -1 : 1, (corner & 2) == 0 ? -1 : 1, (corner & 4) == 0 ? -1 : 1)));
                if (measured) all.Encapsulate(p); else { all = new Bounds(p, Vector3.zero); measured = true; }
            }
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
                GUILayout.Label(new GUIContent("Temporary UVs", "This stage has no real UVs yet: the ones shown are a flat projection. The stage Normals & UV makes the real ones."), EditorStyles.miniLabel);
        }
        // As small as the window's own words beside it, which it does not push out of the bar; the tooltip has the whole of it.
        public override void OnDrawStatusBar()
        {
            string words = saveError ?? savedAs ?? pipeline.Status;
            if (string.IsNullOrEmpty(words)) return;
            GUILayout.Label(UiContent.Temp(words, words), EditorStyles.miniLabel, GUILayout.MinWidth(UiTheme.NumberWidth));
        }
        // The canvas's UV mode shows the selected stage, including the source before
        // any stages run, and the result's atlas once Normals & UV ran: the same
        // islands, wire, border and spot picking as any mesh, over the baked base color
        // (checker when the canvas asks for it). "Islands" tints every UV island.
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
            if (!highlightFilterPreview || !source) return;
            EnsureHighlight();
            highlight.Draw();
        }

        internal const string LeftOutKey = "Green kept, orange small, red thin. Grey, in the Scene view: ignored (a lower LOD, a collision mesh, switched off).";

        // One paint in both views: the Scene view and the canvas's Source stage.
        void DrawLeftOutParts()
        {
            bool on = UiFields.Check("Show left-out parts",
                "Paints the original in the Scene view, and in the canvas under Source, by what the remesh will read. It follows the two sliders above.", highlightFilterPreview);
            if (on != highlightFilterPreview) ShowLeftOutParts(on);
            if (!on) return;
            // Asked for before the key is drawn: asked for later, by the canvas, its line would come after the layout.
            EnsureHighlight();
            DrawLeftOutKey();
        }

        void ShowLeftOutParts(bool on)
        {
            highlightFilterPreview = on;
            if (on) previews.Show(RemeshPreview.Stage.Source); else highlight.Clear();
            Repaint(); SceneView.RepaintAll();
        }

        void DrawLeftOutKey()
        {
            // The paint follows the sliders: a changed key repaints the Scene view, which has it built again.
            if (highlight.Key != RemeshCaptureHighlight.KeyFor(source ? source : pipeline.CapturedSource, settings)) SceneView.RepaintAll();
            UiStatus.Note(LeftOutKey);
            if (highlight.Error != null) UiStatus.Message(UiState.Warning, highlight.Error);
            else UiStatus.Note(highlightQueued ? "Reading the parts…" : highlight.Summary);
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
            if (queued) UiLater.RunOnce(rebuild);
            else UiLater.Cancel(rebuild);
        }

        void RebuildHighlight()
        {
            highlightQueued = false;
            if (!highlightFilterPreview) return;
            highlight.Build(source ? source : pipeline.CapturedSource, settings);
            Repaint(); SceneView.RepaintAll();
        }

        public override void OnDrawCanvasOverlay(UvCanvasView canvas, float cx, float cy, float sz) => CanvasShows(uv: true);

        // Which of its two views the canvas draws, told by which one asked the tab for an overlay. The right
        // column says it, since a stage picked there is only seen in 3D.
        bool canvasShowsUv;

        void CanvasShows(bool uv)
        {
            if (canvasShowsUv == uv) return;
            canvasShowsUv = uv;
            Repaint();
        }

        float rightColumn;
        bool rightShowsUvHint;

        public void OnDrawRightSidebar()
        {
            // The hub gives the fields of this column no width: it is read from the column itself.
            Rect column = GUILayoutUtility.GetRect(0f, 0f, GUILayout.ExpandWidth(true));
            if (Event.current.type == EventType.Repaint) rightColumn = column.width;
            if (Event.current.type == EventType.Layout)
            {
                rightShowsUvHint = canvasShowsUv;
                if (!staleIsRead) ReadStale();
                staleIsRead = false;
            }
            float outer = UiFields.BeginColumn(rightColumn);
            try { DrawRightColumn(); }
            finally { UiFields.EndColumn(outer); }
        }

        void DrawRightColumn()
        {
            SyncPreviewData();
            if (sourcePreviewQueued) UiStatus.Note("Reading the original for its preview…");
            if (sourcePreviewError != null) {
                UiStatus.Message(UiState.Warning, "The original cannot be shown: " + sourcePreviewError);
                if (UiActions.Button("Read Again", "Reads the original for its preview once more, after its mesh was corrected.")) InvalidateSourcePreview();
            }
            previews.Draw(previewData);
            DrawSyntheticFaceSelection();
            // The key to the parts left out stands under the stages: under a texture it would read as the key to that.
            if (!highlightFilterPreview || !previews.IsSource || previews.ShowsTextures) return;
            EnsureHighlight();
            DrawLeftOutKey();
        }

        // Another part of a hierarchy is looked at: its source is brought into its own space on a worker.
        void LookAtPart(int index)
        {
            if (index < 0 || index >= pipeline.Nodes.Count) return;
            previews.Invalidate();
            _ = LookAt(pipeline.Nodes[index]);
        }

        async Task LookAt(RemeshPipeline.Node node)
        {
            try { await pipeline.ShowPart(node); }
            catch (Exception e) { UvtLog.Error("[Remesh] Part preview: " + e); }
            Repaint();
        }

        string[] partNames = Array.Empty<string>();
        RemeshPipeline.Node partNamesOf;

        // The parts as the list "Part" names them, numbered: a name that repeats would make two rows one.
        void SyncParts()
        {
            previewData.otherParts.Clear();
            var nodes = pipeline.Nodes;
            if (!pipeline.IsHierarchy || nodes.Count < 2) { previewData.partNames = null; previewData.part = 0; partNamesOf = null; return; }
            if (partNames.Length != nodes.Count || partNamesOf != nodes[0])
            {
                partNamesOf = nodes[0];
                partNames = new string[nodes.Count];
                for (int i = 0; i < nodes.Count; ++i) partNames[i] = PartName(i, nodes[i].name);
            }
            var primary = pipeline.Primary;
            for (int i = 0; i < nodes.Count; ++i) {
                var node = nodes[i];
                if (node == primary) { previewData.part = i; continue; }
                var shape = previews.Shape(node);
                if (shape) previewData.otherParts.Add((shape, pipeline.PlaceOf(node)));
            }
            previewData.partNames = partNames;
        }

        // A slash would open a submenu.
        internal static string PartName(int index, string name) => (index + 1) + "  " + (name ?? "").Replace('/', '∕');

        void SyncPreviewData()
        {
            if (pipeline.Nodes.Count == 0) previews.Show(RemeshPreview.Stage.Source);
            if (previews.IsSource) EnsureSourcePreview();
            if (Event.current == null) ReadStale();
            SyncParts();
            previewData.canvasShowsUv = rightShowsUvHint;
            previewData.showIn3D = Context?.ShowModelIn3D;
            previewData.hasSource = source || pipeline.CapturedSource;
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
            previewData.closureStale = OutOfDate(RemeshPipeline.Stage.Prepare);
            previewData.geometry = pipeline.Geometry; previewData.maps = pipeline.Maps; previewData.baseColor = pipeline.BaseColorPreview;
            previewData.trimMask = pipeline.TrimMaskMesh;
            previewData.syntheticMask = pipeline.SyntheticMaskMesh;
            previewData.syntheticLabels = pipeline.Primary?.syntheticFaces;
            previewData.spaceToWorld = pipeline.PreviewSpaceToWorld;
            previewData.closureSpace = pipeline.ClosureSpaceToWorld;
            // Live from the current settings so the cage preview reflects projection
            // distance changes before a re-bake; zero until a source snapshot exists, and for
            // a box or a hull, whose bake looks straight in by the search depth and has no cage.
            previewData.cageDistance = settings.sourceShape == RemeshShape.LOD0 ? pipeline.SourceDiagonal * settings.projectionDistance : 0;
            previewData.cageSmoothing = settings.cageSmoothing;
            previewData.cageFit = settings.cageFit && settings.sourceShape == RemeshShape.LOD0;
            previewData.sourceBackfaces = settings.sourceBackfaces;
            previewData.source = pipeline.Primary != null ? pipeline.ProjectionSource(pipeline.Primary, settings.bakeFilteredParts) : null;
            previewData.twoSided = pipeline.Primary?.twoSided ?? false;
            previewData.remeshReady = pipeline.Has(RemeshPipeline.Stage.Remesh);
            previewData.simplifyReady = pipeline.Has(RemeshPipeline.Stage.Simplify);
            previewData.unwrapReady = pipeline.Has(RemeshPipeline.Stage.Unwrap);
            previewData.bakeReady = pipeline.Has(RemeshPipeline.Stage.Bake);
            previewData.remeshStale = OutOfDate(RemeshPipeline.Stage.Remesh);
            previewData.simplifyStale = OutOfDate(RemeshPipeline.Stage.Simplify);
            previewData.unwrapStale = OutOfDate(RemeshPipeline.Stage.Unwrap);
            previewData.bakeStale = OutOfDate(RemeshPipeline.Stage.Bake);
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

        public void OnDraw3D(MeshViewport3D view)
        {
            CanvasShows(uv: false);
            previews.Overlay3D(previewData, view);
        }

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
            UiStatus.Note($"{UiNumber.Count(synthetic)} lid faces, {UiNumber.Count(mixed)} partly lid, {UiNumber.Count(selected)} picked");
            // The save job reads the nodes' meshes and maps: nothing here changes them while it runs.
            string blocked = pipeline.IsRunning || Busy ? RunningBlock : null;
            maximumClosureArea = Mathf.Max(0, UiFields.Float("Largest lid (m²)",
                "Pick Lids by Area takes the lids up to this area: the whole lid, in square metres of the scene, at the size the model had when Remesh read it. Lids that are partly original surface are never taken: pick those by hand.", maximumClosureArea));
            if (UiActions.Button("Pick Lids by Area", "Picks every lid up to the area above.", blockedBy: blocked)) {
                Array.Clear(node.selectedSyntheticFaces, 0, node.selectedSyntheticFaces.Length);
                var regions = node.syntheticRegions;
                for (int r = 0; r < regions.faces.Count; ++r) {
                    if (regions.labels[r] > 0 && regions.areas[r] <= maximumClosureArea) {
                        foreach (int f in regions.faces[r]) node.selectedSyntheticFaces[f] = true;
                    }
                }
                pipeline.RebuildSyntheticPreview();
            }
            if (UiActions.Button("Pick All Lids", "Picks every face that is wholly lid.", blockedBy: blocked)) {
                for (int f = 0; f < node.syntheticFaces.Length; ++f) node.selectedSyntheticFaces[f] = node.syntheticFaces[f] > 0;
                pipeline.RebuildSyntheticPreview();
            }
            string nonePicked = blocked ?? (selected == 0 ? "Pick a lid first: Shift-click it in the canvas." : null);
            if (UiActions.Button("Clear Pick", "Picks nothing.", blockedBy: nonePicked)) {
                Array.Clear(node.selectedSyntheticFaces, 0, node.selectedSyntheticFaces.Length);
                pipeline.RebuildSyntheticPreview();
            }
            if (UiActions.Button("Remove Picked Lids", "Opens the picked holes again in the new mesh, to save the triangles nobody sees. The UVs and textures are then made again.", blockedBy: nonePicked))
                WhenResultMayGo(() => {
                    ForgetSave(); previews.Invalidate();
                    try { pipeline.RemoveSelectedSyntheticFaces(); }
                    catch (InvalidOperationException ex) { UvtLog.Warn("[Remesh] " + ex.Message); }
                });
            if (UiActions.Button("Put Lids Back", "Brings the removed lids back. The UVs and textures are then made again.",
                    blockedBy: blocked ?? (ReferenceEquals(node.simplified, node.completeSimplified) ? "No lid was removed." : null)))
                WhenResultMayGo(() => { ForgetSave(); previews.Invalidate(); pipeline.RestoreSyntheticFaces(); });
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
    }
}
