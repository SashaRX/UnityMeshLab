// VertexColorBakingTool.cs — the Baking tab, drawn through the shared layer (Editor/Ui).
// Vertices: AO (GPU or CPU BVH ray tracing) and Colours (a stack of layers; a solid colour is a stack of one
// solid layer). Textures: AO from a source model into the target's UVs.
// GPU: the tab's own run, advanced from the editor update; CPU: a UiJob (worker thread).
// Export Variants: a UiJob, one variant (FBX, import, Prefab Variant) a step.
// Each goes on behind another tab; progress and Cancel stand in the hub's bottom strip.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEditor;

namespace SashaRX.UnityMeshLab
{
    [MeshLabTool("vertex_color_baking", MeshLabLibraries.Baking, MeshLabLibraries.Assets)]
    internal sealed partial class VertexColorBakingTool : MeshLabTab, IUvToolAssetLifecycle, IUvTool3D, IUvToolUvContent,
        IUvToolFbxExport, IUvToolSave, IUvToolUnsaved, IUvToolWorkRoot, IUvToolWindowPreferences
    {
        UvToolContext ctx;
        // The tab is the one shown. A bake goes on while it is not; the preview on the model is drawn only while it is.
        bool shown;

        public override string ToolName  => "Baking";
        public override string ToolId    => "vertex_color_baking";
        public override int    ToolOrder => 50;

        // ── Settings ──
        static readonly int[] sampleCounts    = { 64, 128, 256, 512 };
        static readonly string[] sampleLabels = { "64 (draft)", "128", "256 (normal)", "512 (high)" };
        static readonly string[] channelTypeNames = Enumerable.Range(0, UvTargets).Select(TextureAoBakePanel.UvLabel).Prepend("Vertex Color").ToArray();
        static readonly string[] colorCompNames  = { "R", "G", "B", "A", "RGB" };
        static readonly string[] uvCompNames     = { "X", "Y" };
        static readonly string[] occluderModeLabels = { "The Baked Meshes", "This Object's Meshes Too" };

        int channelType = MeshLabProjectSettings.Instance.aoChannelType;
        int channelComp = MeshLabProjectSettings.Instance.aoChannelComp;

        int sampleCountIndex = 2;   // 256
        float maxRadius      = 10f;
        // The radius follows the size of the model until the user sets one.
        bool  radiusAuto     = true;
        float intensity      = 1.0f;
        bool  groundPlane    = true;
        float groundOffset   = 0.01f;
        AOTargetChannel TargetChannel =>
            channelType == 0
                ? (channelComp == 4 ? AOTargetChannel.VertexColorRGB : (AOTargetChannel)channelComp)
                : (AOTargetChannel)(4 + (channelType - 1) * 2 + channelComp);

        string TargetChannelName => VertexChannels.Name(TargetChannel);

        // ── Post-processing ──
        // Topology blur
        int   topoBlurIter = 0;
        float topoBlurStr  = 0.5f;
        bool  topoCrossHardEdges = true;
        bool  topoCrossUvSeams   = true;
        // 3D Spatial blur
        int   spatialBlurIter = 0;
        float spatialBlurStr  = 0.5f;
        float spatialBlurRadius = 0.1f; // metres
        // Face-area correction + levels
        float faceAreaStrength = 0f;
        float ppBrightness = 0f;
        float ppContrast   = 1f;
        // Lower LODs take LOD0's AO at their nearest point (VertexLodMatch), so a LOD switch shows the same shading.
        bool matchLods = true;
        // The map from the lower LODs to LOD0's surface, for the result it was made for (bakedRawAO's meshes).
        VertexLodMatch.Sample[][] aoLodMap;
        List<Mesh> aoLodMeshes;
        Dictionary<Mesh, float[]> aoLodMapFor;
        // Bake settings
        bool  backfaceCulling = true;
        bool  cosineWeighted  = true;
        bool  binaryHit       = false;
        int   bakeMode = 0; // 0=GPU, 1=CPU; as set: without compute shaders the bake runs on the CPU
        int   bakeTypeIndex = 0; // 0=AO, 1=Thickness
        int   occluderModeIndex = (int)VertexAOOccluderMode.SameRootNearby;
        float occluderRadiusMultiplier = 2.0f;
        bool  includeCollisionOccluders;
        static readonly string[] bakeModeLabels = { "GPU", "CPU" };
        static readonly string[] bakeTypeLabels = { "Ambient Occlusion", "Thickness" };
        // Hard safety ceilings prevent crafted or accidental LOD meshes from exhausting
        // editor/GPU memory. A LOD is baked in parts (see BuildLodBatches), each with the
        // occluders near its own targets; the per-part ceilings bound one part's tree and
        // buffers, and parts are split until they fit. The per-bake ceiling bounds the
        // retained result arrays.
        const long MaxVerticesPerLodBatch = 5_000_000;
        const long MaxIndicesPerLodBatch = 30_000_000;
        const long MaxTargetVerticesPerBake = 10_000_000;
        const int MaxMeshesPerLodBatch = 2048;
        // A LOD's targets go to parts of at most this many, split in space, so a part's
        // occluders are those near its own targets and not around a whole scene.
        const int MaxTargetsPerPart = 128;
        bool applySelectedRendererOnly;
        bool applySelectedSubmeshOnly;
        int selectedSubmeshIndex;

        // ── What is baked: into the vertices (AO, Colours) or into a texture (AO, Lighting) ──
        // A solid colour is no kind of its own: it is the Colours stack of one solid layer.
        internal enum BakeKind { AO = 0, TextureAO = 2, Layers = 3, TextureLighting = 4 }
        BakeKind bakeKind = BakeKind.AO;
        // The vertex kind shown last, so Vertices comes back to it after Textures.
        BakeKind vertexKind = BakeKind.AO;
        // The texture kind shown last, so Textures comes back to it after Vertices.
        BakeKind textureKind = BakeKind.TextureAO;
        bool OnTextures => bakeKind == BakeKind.TextureAO || bakeKind == BakeKind.TextureLighting;
        readonly TextureAoBakePanel textureAo = new TextureAoBakePanel();
        readonly TextureAoBakePanel textureLight = new TextureAoBakePanel(lighting: true);
        // The texture bake shown now (AO when the vertices are shown).
        TextureAoBakePanel TexturePanel => bakeKind == BakeKind.TextureLighting ? textureLight : textureAo;
        bool TextureBakeRunning => textureAo.IsRunning || textureLight.IsRunning;
        // A texture for every level of the LODGroup, or for the level the canvas shows.
        bool textureAllLevels;

        // ── Hierarchy mode (no LODGroup, all descendant MeshRenderers as one batch) ──
        bool hierarchyMode;
        GameObject hierarchyRoot;
        List<MeshEntry> hierarchyEntries = new List<MeshEntry>();
        GameObject lastHierarchySelection;
        bool lastHierarchyMode;
        bool hierarchyEntriesBuilt;
        Vector2 hierarchyEntriesScroll;
        Vector2 fbxOverwriteScroll;
        Dictionary<string, bool> fbxOverwriteMap = new Dictionary<string, bool>();
        int listVisibleRows = 8;

        // ── Results ──
        Dictionary<Mesh, float[]> bakedRawAO;       // raw vertex AO (no face-area fix)
        Dictionary<Mesh, float[]> bakedFaceAreaAO;  // face-area corrected AO
        Dictionary<Mesh, float[]> bakedFinalAO;     // after blend + blur + brightness/contrast

        // The Prefab Variants the last Export Variants saved, offered for the scene instances of their source
        // prefab that were selected then.
        sealed class VariantOffer
        {
            public string SourceName { get; }
            public List<(GameObject prefab, string path)> Variants { get; }
            public List<GameObject> Instances { get; }

            public VariantOffer(string sourceName, List<(GameObject prefab, string path)> variants, List<GameObject> instances)
            {
                SourceName = sourceName;
                Variants = variants;
                Instances = instances;
            }
        }
        VariantOffer variantOffer;
        float bakeTimeSeconds;
        int   bakedVertexCount;
        int   lastTargetMeshCount;
        int   lastRenderableOccluderCount;
        int   lastColliderOccluderCount;
        bool  lastUsedSidecarCollisionFallback;

        // ── Async GPU bake ──
        VertexAOBaker.GpuAOBakeJob activeGpuJob;
        List<LodBakeBatch> pendingLodBatches;
        int pendingLodBatchIndex;
        Dictionary<Mesh, float[]> pendingRawAO;
        Dictionary<Mesh, float[]> pendingFaceAreaAO;
        List<MeshEntry> pendingBakeEntries;
        VertexAOSettings pendingBakeSettings;
        Stopwatch bakeStopwatch;
        // The CPU bake: a job that reads the meshes a LOD a step and bakes on a worker.
        UiJob cpuJob;

        // ── Preview ──
        // The user wants the result on the model: Hide keeps it off until it is shown again or something new is baked.
        bool aoPreviewOn = true;
        bool previewActive;
        List<(MeshFilter mf, Mesh originalMesh, Material[] originalMats)> previewBackups
            = new List<(MeshFilter, Mesh, Material[])>();
        Material previewMaterial;
        readonly List<Mesh> previewMeshes = new List<Mesh>();

        // ── Lifecycle ──

        internal static AOTargetChannel? LastAppliedTargetChannel
        { get => VertexChannels.LastAppliedTargetChannel; private set => VertexChannels.LastAppliedTargetChannel = value; }

        class LodBakeBatch
        {
            public int lodIndex;
            // Which part of its LOD this batch is, when the LOD's targets were split in space.
            public int partIndex;
            public int partCount = 1;
            // The base of the ground plane every part of the LOD stands on; NaN: under this batch's own targets.
            public float groundBaseY = float.NaN;
            public List<MeshEntry> targetEntries = new List<MeshEntry>();
            public List<(Mesh mesh, Matrix4x4 transform)> targetMeshes = new List<(Mesh mesh, Matrix4x4 transform)>();
            public List<(Mesh mesh, Matrix4x4 transform)> occluderMeshes = new List<(Mesh mesh, Matrix4x4 transform)>();
            // Beside occluderMeshes: whether each occluder is collision geometry.
            public List<bool> occluderIsCollider = new List<bool>();
            public List<Mesh> temporaryMeshesToDestroy = new List<Mesh>();
            public int renderableOccluderCount;
            public int colliderOccluderCount;
            public bool usedSidecarCollisionFallback;
            // Optional: renderers already folded into occluderMeshes manually
            // (rebake-selected adds hierarchy siblings). CollectAdditionalOccluders
            // skips them to avoid double-add.
            public HashSet<int> preAddedOccluderRendererIds;

            public string Label => partCount > 1 ? $"LOD{lodIndex} part {partIndex + 1}/{partCount}" : $"LOD{lodIndex}";

            public void AddOccluder(Mesh mesh, Matrix4x4 transform, bool collider)
            {
                occluderMeshes.Add((mesh, transform));
                occluderIsCollider.Add(collider);
                if (collider) colliderOccluderCount++;
                else renderableOccluderCount++;
            }
        }

        static VertexAOSettings SettingsFor(LodBakeBatch batch, VertexAOSettings settings)
            => batch == null || settings == null || float.IsNaN(batch.groundBaseY) ? settings : settings.OnGround(batch.groundBaseY);

        protected override void OnActivated()
        {
            ctx = Context;
            shown = true;
            refreshedFor = Selection.activeGameObject;
            textureAo.Activate(Repaint);
            textureLight.Activate(Repaint);
            EditorApplication.hierarchyChanged += OnEditorHierarchyChanged;
            SelectionChanges(ScheduleHierarchyRefresh, true);
            // The hierarchy was not watched while another tab was shown, and a bake that ended meanwhile has its result
            // waiting: the root is read again and what is kept is held against the model.
            hierarchyEntriesBuilt = false;
            ScheduleHierarchyRefresh();
            if (!BakeInFlight) ActivatePreview();
            CheckResultsLater();
            if (bakeKind == BakeKind.Layers) { RequestLayers(); AskLayerCheck(true); }
        }

        public void BeforeAssetWrite() => RestorePreview();
        public void AfterAssetWrite() => OnRefresh();

        /// <summary>
        /// The tab is left. What showing it needs is given back: the preview on the model, the hierarchy watch.
        /// A bake in flight goes on behind the tab shown, and a result is there on return while its meshes stand.
        /// </summary>
        protected override void OnDeactivating()
        {
            shown = false;
            SaveWindowPreferences();
            LeaveLayerStack();
            textureAo.Deactivate();
            textureLight.Deactivate();
            EditorApplication.hierarchyChanged -= OnEditorHierarchyChanged;
            SelectionChanges(ScheduleHierarchyRefresh, false);
            StopHierarchyRead();
            RestorePreview();
            if (previewMaterial != null) UnityEngine.Object.DestroyImmediate(previewMaterial);
            previewMaterial = null;
            ForgetLayers();
        }

        // ── Work behind another tab ──

        bool BakeInFlight => activeGpuJob != null || pendingLodBatches != null || cpuJob != null || queuedCpu != null;

        // The GPU bake and the texture bake are the tab's own runs (the CPU bake is its job): the strip at the
        // bottom of the window shows them, with Cancel.
        bool GpuBakeInFlight => activeGpuJob != null || pendingLodBatches != null;

        protected override bool OwnWork => GpuBakeInFlight || TextureBakeRunning;

        protected override float OwnWorkProgress => GpuBakeInFlight
            ? BakeProgress(pendingLodBatches?.Count ?? 0, pendingLodBatchIndex, activeGpuJob != null ? activeGpuJob.Progress : 0f)
            : -1f;

        protected override string OwnWorkWords => GpuBakeInFlight
            ? (activeGpuJob != null && !string.IsNullOrEmpty(activeGpuJob.StatusText) ? activeGpuJob.StatusText : "Vertex AO on the GPU")
            : textureAo.IsRunning ? "Texture AO" : textureLight.IsRunning ? "Texture Lighting" : null;

        protected override void CancelOwnWork()
        {
            if (GpuBakeInFlight)
            {
                CancelGpuJob();
                OwnWorkCutShort();
                UvtLog.Info("[Vertex AO] GPU bake cancelled.");
                bakeOutcome = (UiState.Skipped, CancelledText);
                if (shown) ActivatePreview();
            }
            textureAo.Cancel();
            textureLight.Cancel();
            Repaint();
        }

        /// <summary>
        /// How far a bake of <paramref name="batches"/> LODs is, the <paramref name="done"/> finished ones and
        /// the part of the one in flight; below 0 when there is no bake to measure (the texture bake has no measure).
        /// </summary>
        internal static float BakeProgress(int batches, int done, float current) =>
            batches <= 0 ? -1f : Mathf.Clamp01((Mathf.Clamp(done, 0, batches) + Mathf.Clamp01(current)) / batches);

        protected override void OnClosing()
        {
            shown = false;
            LeaveLayerStack();
            textureAo.Clear();
            textureLight.Clear();
            RestorePreview();
            Forget();
        }

        void Forget()
        {
            StopHierarchyRead();
            ForgetLayers();
            CancelGpuJob();
            ClearResults();
            hierarchyEntries.Clear();
            hierarchyRoot = null;
            lastHierarchySelection = null;
            lastHierarchyMode = false;
            hierarchyEntriesBuilt = false;
            fbxOverwriteMap.Clear();
        }

        // The model was read anew: another one, the same after a save or an Undo, or a part of the root clicked. A bake in
        // flight was for the meshes as they were and stops; what is baked stays where its meshes are still the model's.
        public override void OnRefresh()
        {
            var selected = Selection.activeGameObject;
            bool clicked = selected != refreshedFor;
            refreshedFor = selected;
            // In Hierarchy Mode a click on a part of the listed root shows that part in the window, and the work is on the
            // root: nothing of it stops, and the preview the window took off comes back.
            if (clicked && hierarchyMode && PartOfRoot(selected))
            {
                RestorePreview();
                ShowLayerPreview();
                CheckResultsLater();
                return;
            }
            // What the last press came to was said of the model before.
            if (clicked) bakeOutcome = applyOutcome = variantOutcome = null;
            LeaveLayerStack();
            ForgetLayers();
            textureAo.Stop();
            textureLight.Stop();
            CancelGpuJob();
            RestorePreview();
            CheckResultsLater();
        }

        // What was selected at the last refresh: another object means a click, the same one an Undo or a save.
        GameObject refreshedFor;

        bool PartOfRoot(GameObject go) => go != null && hierarchyRoot != null && go.transform.IsChildOf(hierarchyRoot.transform);

        // Rebuild hierarchy entries only when selection / mode / root contents
        // actually changed. OnGUI fires multiple times per frame, so
        // unconditional refresh would churn GC on larger hierarchies.
        // The hierarchyChanged event flips hierarchyEntriesBuilt to false on
        // any scene mutation (add/remove/reparent/rename) — repaint rebuilds
        // the list on the next tick, picking up the change automatically.
        void RefreshHierarchyEntriesIfNeeded()
        {
            var sel = Selection.activeGameObject;
            var root = HierarchyRootFor(sel);
            bool listed = hierarchyEntriesBuilt && hierarchyMode == lastHierarchyMode;
            if (listed && (sel == lastHierarchySelection || hierarchyRoot != null && root == hierarchyRoot))
            {
                // Back on the listed root while another was being read: that read would list a root no longer selected.
                if (hierarchyRead != null && root != hierarchyReadRoot) StopHierarchyRead();
                lastHierarchySelection = sel;
                return;
            }

            // A read of this root in flight is not begun again (a scene's scripts can change the hierarchy every
            // frame): it is read once more after it ends.
            if (hierarchyRead != null && root == hierarchyReadRoot && hierarchyMode == hierarchyReadMode)
            {
                hierarchyReadAgain = true;
                return;
            }
            StartHierarchyRead(root);
        }

        // The root whose meshes are listed for a selection: the listed one while a part of it is selected (a click on a
        // row selects its mesh, so the canvas shows it) or while a result on it is not saved, else what is selected.
        GameObject HierarchyRootFor(GameObject selected)
        {
            if (hierarchyRoot == null || !hierarchyMode || !lastHierarchyMode) return selected;
            return PartOfRoot(selected) || Unsaved != null ? hierarchyRoot : selected;
        }

        void OnEditorHierarchyChanged()
        {
            hierarchyEntriesBuilt = false;
            ScheduleHierarchyRefresh();
        }

        // Drawing only draws: the root's meshes are read again after the selection, the hierarchy or the mode
        // changed, in the editor tick after it, never inside OnGUI.
        bool hierarchyRefreshQueued;

        void ScheduleHierarchyRefresh()
        {
            if (hierarchyRefreshQueued) return;
            hierarchyRefreshQueued = true;
            Later(RefreshHierarchyNow);
        }

        void RefreshHierarchyNow()
        {
            hierarchyRefreshQueued = false;
            // The previews' clones in the MeshFilters are read through as the model's own meshes (ModelMeshOf).
            if (!shown) return;
            LookForSkinned();
            if (!hierarchyMode) return;
            RefreshHierarchyEntriesIfNeeded();
            Repaint();
        }

        // The object selected, or the root listed, has meshes that move with bones and none the tab takes: its name, for the
        // empty state to say so. Looked for after a change, never while drawing.
        string skinnedOnly;

        void LookForSkinned()
        {
            if (hierarchyMode) return;
            var go = ctx?.MeshEntries == null || ctx.MeshEntries.Count == 0 ? Selection.activeGameObject : null;
            string found = go != null && go.GetComponentInChildren<MeshRenderer>(true) == null &&
                           go.GetComponentInChildren<SkinnedMeshRenderer>(true) != null ? go.name : null;
            if (found == skinnedOnly) return;
            skinnedOnly = found;
            Repaint();
        }

        // The root's meshes read in the editor ticks after a change, a few ms a tick: a level's root holds thousands,
        // which one GetComponentsInChildren took 70–160 ms to give. The list drawn meanwhile is the last one read.
        IEnumerator<bool> hierarchyRead;
        GameObject hierarchyReadRoot;
        bool hierarchyReadMode, hierarchyReadAgain;
        double hierarchyReadRepaintAt;
        UiPreviewScheduler.Work hierarchyReadWork;

        void StartHierarchyRead(GameObject root)
        {
            StopHierarchyRead();
            hierarchyReadRoot = root;
            hierarchyReadMode = hierarchyMode;
            hierarchyReadAgain = false;
            hierarchyRead = ReadHierarchySteps(root);
            hierarchyReadWork ??= new UiPreviewScheduler.Work(AdvanceHierarchyRead);
            hierarchyReadWork.Schedule();
        }

        void StopHierarchyRead()
        {
            var stopped = hierarchyRead;
            hierarchyRead = null;
            hierarchyReadWork?.Cancel();
            stopped?.Dispose();
        }

        UiPreviewScheduler.Result AdvanceHierarchyRead(long until)
        {
            try
            {
                if (hierarchyRead == null || !shown || !hierarchyMode)
                {
                    StopHierarchyRead();
                    return UiPreviewScheduler.Result.Done;
                }
                using (UiHoldMeter.Measure(ToolName + ": reading the root's meshes"))
                {
                    while (hierarchyRead != null && System.Diagnostics.Stopwatch.GetTimestamp() < until)
                    {
                        var read = hierarchyRead;
                        bool more = read.MoveNext();
                        if (read != hierarchyRead) break; // a source event replaced this generation
                        if (!more) StopHierarchyRead();
                    }
                }
                // The window is drawn when the read ends, and about ten times a second meanwhile, not every tick.
                if (hierarchyRead == null || EditorApplication.timeSinceStartup >= hierarchyReadRepaintAt)
                {
                    hierarchyReadRepaintAt = EditorApplication.timeSinceStartup + 0.1;
                    Repaint();
                }
                return hierarchyRead == null ? UiPreviewScheduler.Result.Done : UiPreviewScheduler.Result.Continue;
            }
            catch
            {
                StopHierarchyRead();
                hierarchyEntriesBuilt = false;
                throw;
            }
        }

        static void SelectionChanges(Action handler, bool on)
        {
            Selection.selectionChanged -= handler;
            if (on) Selection.selectionChanged += handler;
        }

        // Rebuild hierarchy entries from the selection, a few objects a step. Only active MeshRenderer
        // descendants are collected, in the hierarchy's order; collision nodes are skipped. AO application
        // writes only to the configured vertex channel — no other mesh data is touched.
        internal IEnumerator<bool> ReadHierarchySteps(GameObject root)
        {
            var entries = new List<MeshEntry>();
            var stack = new Stack<Transform>();
            if (root != null) stack.Push(root.transform);
            int read = 0;
            bool skinned = false;
            while (stack.Count > 0)
            {
                var t = stack.Pop();
                // An object skipped counts as read too: a root of many objects off still gives way every few.
                if ((++read & 31) == 0) yield return true;
                // Deleted, or turned off since: an object off is off with everything under it.
                if (t == null || !t.gameObject.activeInHierarchy) continue;
                for (int c = t.childCount - 1; c >= 0; c--) stack.Push(t.GetChild(c));
                var entry = HierarchyEntryOf(t);
                if (entry != null) entries.Add(entry);
                else skinned |= t.TryGetComponent<SkinnedMeshRenderer>(out _);
            }

            // The user's include ticks as they stand now, not as they stood when the read began: the list
            // stays in use while it runs, and a selection change keeps the ticks already set.
            var include = new Dictionary<int, bool>();
            foreach (var e in hierarchyEntries)
                if (e?.renderer != null)
                    include[e.renderer.GetInstanceID()] = e.include;
            foreach (var e in entries)
                if (include.TryGetValue(e.renderer.GetInstanceID(), out var on))
                    e.include = on;
            hierarchyEntries.Clear();
            hierarchyEntries.AddRange(entries);
            hierarchyRoot = root;
            skinnedOnly = skinned && entries.Count == 0 ? root.name : null;
            lastHierarchySelection = root;
            lastHierarchyMode = hierarchyMode;
            hierarchyEntriesBuilt = true;
            // What the colour layers paint follows the list read, and a result stays where its meshes are still listed.
            if (bakeKind == BakeKind.Layers) AskLayerCheck(true);
            CheckResultsLater();
            if (hierarchyReadAgain)
            {
                hierarchyReadAgain = false;
                hierarchyEntriesBuilt = false;
                ScheduleHierarchyRefresh();
            }
            // fbxOverwriteMap is resynced each paint inside DrawFbxOverwritePicker;
            // no separate sync here.
        }

        MeshEntry HierarchyEntryOf(Transform t)
        {
            var r = t.GetComponent<MeshRenderer>();
            if (r == null || !r.enabled)
                return null;
            if (MeshHygieneUtility.IsCollisionNodeName(r.name))
                return null;
            var mf = t.GetComponent<MeshFilter>();
            var mesh = mf != null ? ModelMeshOf(mf) : null;
            // Skip empty meshes — they can't participate in AO bake and
            // would trip GPU compute buffer creation (count must be > 0).
            if (mesh == null || mesh.vertexCount == 0)
                return null;
            var entry = new MeshEntry
            {
                lodIndex = 0,
                renderer = r,
                meshFilter = mf,
                originalMesh = mesh,
                fbxMesh = mesh,
                meshGroupKey = UvToolContext.ExtractGroupKey(r.name)
            };
            return entry;
        }

        // Keep fbxOverwriteMap in sync with unique FBX asset paths referenced
        // by INCLUDED hierarchyEntries. Excluded meshes drop out of the
        // overwrite picker — only FBX files that AO actually applied to are
        // candidates for re-save. New paths default to checked; paths that
        // disappear (entry unchecked or removed) are dropped.
        void SyncFbxOverwriteMap()
            => FbxSaveSelection.Sync(hierarchyEntries, fbxOverwriteMap);

        // Entries that drive bake / load / apply / preview.
        IEnumerable<MeshEntry> ActiveEntries()
        {
            if (hierarchyMode)
                return hierarchyEntries;
            return ctx != null && ctx.MeshEntries != null
                ? (IEnumerable<MeshEntry>)ctx.MeshEntries
                : System.Array.Empty<MeshEntry>();
        }

        // The meshes of the root, each with its include check (Hierarchy mode): what Bake and Apply act on.
        // A click on a name selects it, so the canvas shows that mesh; the root and its list stay.
        void DrawHierarchyMeshList()
        {
            int included = 0;
            foreach (var e in hierarchyEntries) if (e.include) included++;
            if (!UiSection.Fold("VertexColors.Meshes", "Meshes", true, $"{included} of {hierarchyEntries.Count} ticked")) return;

            // An include changed: what the colour layers paint is checked again at once.
            bool includes = false;
            using (new EditorGUILayout.HorizontalScope())
            {
                if (UiActions.Row("All", "Tick every mesh.", UiTheme.RowButtonWidth))
                {
                    foreach (var e in hierarchyEntries) e.include = true;
                    includes = true;
                }
                if (UiActions.Row("None", "Untick every mesh.", UiTheme.RowButtonWidth))
                {
                    foreach (var e in hierarchyEntries) e.include = false;
                    includes = true;
                }
                if (UiActions.Row("Invert", "Tick the meshes left out and untick the others.", UiTheme.RowButtonWidth))
                {
                    foreach (var e in hierarchyEntries) e.include = !e.include;
                    includes = true;
                }
                GUILayout.FlexibleSpace();
            }
            listVisibleRows = UiFields.IntSlider("Rows", "Rows shown before the list scrolls: the Meshes and FBX Files lists.",
                listVisibleRows, 3, 30);

            float listHeight = Mathf.Min(hierarchyEntries.Count, listVisibleRows) * UiTheme.RowHeight + UiTheme.RowGap * 2f;
            hierarchyEntriesScroll = EditorGUILayout.BeginScrollView(hierarchyEntriesScroll, false, false,
                GUIStyle.none, GUI.skin.verticalScrollbar, GUI.skin.scrollView, GUILayout.Height(listHeight));
            // Only the rows in view are drawn (the FBX name of each is an asset lookup), with the space of the rest
            // above and below them, as UiList.Rows lays out a long list.
            int shown = 0;
            foreach (var e in hierarchyEntries)
                if (e != null && e.renderer != null) shown++;
            UiList.InView(hierarchyEntriesScroll.y, listHeight, shown, out int first, out int last);
            GUILayout.Space(first * UiTheme.RowHeight);
            string rebakeBlockedBy = bakeKind == BakeKind.AO ? BakeBlockedBy : null;
            MeshEntry rebake = null;
            int index = -1;
            foreach (var e in hierarchyEntries)
            {
                if (e == null || e.renderer == null) continue;
                if (++index < first) continue;
                if (index >= last) break;
                string fbxName = e.fbxMesh != null ? System.IO.Path.GetFileName(AssetDatabase.GetAssetPath(e.fbxMesh)) : null;
                string tooltip = (string.IsNullOrEmpty(fbxName) ? "" : fbxName + "\n") + "Click to select it: the window then shows this mesh. The root and the results stay.";
                using (UiList.Row())
                {
                    bool include = EditorGUILayout.Toggle(e.include, GUILayout.Width(UiTheme.RowIconButtonWidth));
                    includes |= include != e.include;
                    e.include = include;
                    if (GUILayout.Button(new GUIContent(e.renderer.name, tooltip), EditorStyles.label))
                    {
                        Selection.activeGameObject = e.renderer.gameObject;
                        EditorGUIUtility.PingObject(e.renderer.gameObject);
                    }
                    if (bakeKind != BakeKind.AO) continue;
                    GUILayout.FlexibleSpace();
                    if (UiActions.Row(HasAoOf(e) ? "Rebake" : "Bake Alone", "Bake this mesh alone with the settings below. The other meshes keep their result.",
                            UiTheme.RowWideButtonWidth, UiRole.Neutral, rebakeBlockedBy)) rebake = e;
                }
            }
            GUILayout.Space((shown - last) * UiTheme.RowHeight);
            EditorGUILayout.EndScrollView();
            if (rebake != null) Later(() => ExecuteRebakeSelected(rebake));
            if (!includes) return;
            if (bakeKind == BakeKind.Layers) AskLayerCheck(true);
            Later(MeasureModel);
        }

        bool HasAoOf(MeshEntry e) => bakedRawAO != null && ((e.originalMesh != null && bakedRawAO.ContainsKey(e.originalMesh)) ||
                                                           (e.fbxMesh != null && bakedRawAO.ContainsKey(e.fbxMesh)));

        void ClearResults()
        {
            aoOrigin = null;
            aoUnsaved.Clear();
            CountUnsaved();
            bakedPrints.Clear();
            bakedRawAO = null;
            aoLodMap = null;
            aoLodMeshes = null;
            aoLodMapFor = null;
            bakedFaceAreaAO = null;
            bakedFinalAO = null;
            bakedVertexCount = 0;
            lastTargetMeshCount = 0;
            lastRenderableOccluderCount = 0;
            lastColliderOccluderCount = 0;
            lastUsedSidecarCollisionFallback = false;
        }

        void CancelGpuJob()
        {
            CancelQueuedCpu();
            // The CPU job's own end disposes the meshes it read from (StartCpuJob).
            var cpu = cpuJob;
            cpuJob = null;
            cpu?.Cancel();
            if (activeGpuJob != null && activeGpuJob.IsRunning)
                activeGpuJob.Cancel();
            RepaintsDuringBake(RepaintDuringBake, false);
            activeGpuJob = null;
            DisposePendingBatchTempMeshes();
            pendingLodBatches = null;
            pendingLodBatchIndex = 0;
            pendingRawAO = null;
            pendingFaceAreaAO = null;
            pendingBakeEntries = null;
            pendingBakeSettings = null;
            pendingAoOrigin = null;
            bakeStopwatch = null;
        }

        // ── UI ──

        // Hierarchy mode and what the tab bakes: the root's meshes, or the model the context holds.
        // False when nothing that can be baked is selected: the caller draws nothing more.
        bool DrawSelectionGate()
        {
            bool mode = UiFields.Check("Hierarchy Mode",
                "Off: work on the selected model, a LODGroup or one mesh.\nOn: work on every visible mesh under the selected object at once, such as a room or a group of props. A click on one of them keeps the group.",
                hierarchyMode);
            if (mode != hierarchyMode) Later(() => SwitchHierarchyMode(mode));

            if (hierarchyMode)
            {
                // Another root is being read: the list shown is the old root's, and no command takes its meshes.
                bool readingAnother = hierarchyRead != null && hierarchyReadRoot != hierarchyRoot;
                if (hierarchyRoot == null || hierarchyEntries.Count == 0 || readingAnother)
                {
                    if (hierarchyRead != null)
                        UiStatus.Line(UiState.Running, hierarchyReadRoot != null
                            ? $"Reading the meshes under '{hierarchyReadRoot.name}'…" : "Reading the root's meshes…");
                    else UiEmptyState.Draw("Nothing to bake under the selected object", SkinnedWords() +
                        "In the Hierarchy, select an object with visible meshes under it: a room, or a group of props. For one model, turn Hierarchy Mode off.");
                    return false;
                }
                UiStatus.Note($"Works on the {hierarchyEntries.Count} meshes under '{hierarchyRoot.name}'.");
                DrawHierarchyMeshList();
                return true;
            }

            if (ctx == null || ctx.MeshEntries == null || ctx.MeshEntries.Count == 0)
            {
                UiEmptyState.Draw(skinnedOnly == null ? "No model selected" : "This model cannot be baked", SkinnedWords() +
                    "In the Hierarchy, select a model in the scene: an object with a mesh, or one with a LODGroup. For several models at once, turn Hierarchy Mode on and select the object they are under.");
                return false;
            }
            return true;
        }

        // A character is selected and nothing happens: the reason, before what to select instead.
        string SkinnedWords() => skinnedOnly == null ? ""
            : $"'{skinnedOnly}' has only skinned meshes, which move with bones: this tab takes meshes without bones.\n";

        // The other mode works on other meshes: a result that is not saved goes only when the user says so.
        void SwitchHierarchyMode(bool mode)
        {
            if (mode == hierarchyMode) return;
            if (Unsaved is string work)
            {
                if (!UiDialogs.Ask("Hierarchy Mode", $"Not saved: {work}. The other mode works on other meshes, and this work would be lost.",
                        "Switch and Lose It", "Cancel")) return;
                DropUnsaved();
            }
            LeaveLayerStack();
            hierarchyMode = mode;
            ScheduleHierarchyRefresh();
            AskLayerCheckIfShown();
            CheckResultsLater();
            Repaint();
        }

        void AskLayerCheckIfShown()
        {
            if (bakeKind == BakeKind.Layers) AskLayerCheck(true);
        }

        // What a first bake asks: what is baked, where it goes, how far, how finely. The rest is under Fine-tuning.
        void DrawBakeSettings() => UiSection.Draw("Bake", () =>
        {
            int type = UiFields.Popup("Bake Type", "Ambient Occlusion: how open each vertex is. White: in the open, black: in a crevice.\nThickness: how thin the model is at each vertex, for light shining through leaves, wax or skin. White: thin, black: thick.",
                bakeTypeIndex, bakeTypeLabels);
            if (type != bakeTypeIndex)
            {
                bakeTypeIndex = type;
                FollowModelSize();
            }
            DrawTarget();
            DrawRadius();
            sampleCountIndex = UiFields.Popup("Rays", "How many directions are looked in from each vertex. More: smoother, and slower to bake.",
                sampleCountIndex, sampleLabels);
            if (bakeTypeIndex == 0)
                groundPlane = UiFields.Check("Ground Plane", "The model stands on a ground, which darkens its bottom. Off for what hangs in the air or stands on a wall.", groundPlane);
            if (UiSection.Tuning("VertexColors.Tuning", BakeTuningIsDefault, ResetBakeTuning)) DrawBakeTuning();
        }, "What is baked, into which channel, how far a surface looks for others and how finely.", "VertexColors.Bake");

        // The channel the result goes into, and a warning where the model keeps something of its own there.
        void DrawTarget()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                UiFields.Label("Target", "Where in the mesh the result is stored: the channel the model's shader reads it from.\nVertex Color: a component of the vertex colours; RGB writes the same value to R, G and B and keeps alpha.\nUV0 and UV1 hold the textures' and the lightmap's layout. UV1 is the set Unity calls UV2.");
                channelType = EditorGUILayout.Popup(channelType, channelTypeNames, GUILayout.Width(UiFields.FieldWidth - UiTheme.RowButtonWidth));
                var compNames = channelType == 0 ? colorCompNames : uvCompNames;
                if (channelComp >= compNames.Length) channelComp = 0;
                channelComp = EditorGUILayout.Popup(channelComp, compNames, GUILayout.Width(UiTheme.RowButtonWidth));
                GUILayout.FlexibleSpace();
            }
            string taken = TargetTaken(channelType, channelComp, modelChannels);
            if (taken == null) return;
            if (channelType == 0) UiStatus.Note(taken);
            else UiStatus.Line(UiState.Warning, taken);
        }

        /// <summary>
        /// What a write into a channel would replace on meshes that carry <paramref name="channels"/> (bit 0 the vertex
        /// colours, bit 1 on UV0 and up); null when nothing stands there.
        /// </summary>
        internal static string TargetTaken(int type, int component, int channels)
        {
            if (type < 0 || type > UvTargets || (channels & (1 << type)) == 0) return null;
            switch (type)
            {
                case 0: return $"These meshes already have vertex colours: {colorCompNames[component]} is replaced, the rest stays.";
                case 1: return "The texture UVs of these meshes are here. They would be overwritten, and the textures would break.";
                case 2: return "The lightmap UVs of these meshes are here (Unity calls them UV2). They would be overwritten, and lightmaps would break.";
                default: return $"These meshes already have data in UV{type - 1}: its {uvCompNames[component]} would be overwritten.";
            }
        }

        void DrawRadius()
        {
            float set = UiFields.Slider("Radius", "How far away a surface can still darken another, in metres. Props: 0.5 to 2, buildings: 5 to 10. For Thickness: about as much as the thickest part.\nToo large: everything turns grey. Too small: only the tightest corners darken.",
                maxRadius, MinRadius, 100f, "Auto", "Follow the size of the model: a fifth of its diagonal, for Thickness its shortest side.", out bool auto);
            if (auto)
            {
                radiusAuto = true;
                FollowModelSize();
                // The number under the cursor of a field in focus would stay the old one.
                GUIUtility.keyboardControl = 0;
            }
            else if (!Mathf.Approximately(set, maxRadius))
            {
                radiusAuto = false;
                maxRadius = set;
            }
            if (modelSize == Vector3.zero) return;
            UiStatus.Note($"The model is {Metres(modelSize.x)} × {Metres(modelSize.y)} × {Metres(modelSize.z)} m." +
                          (radiusAuto ? " The radius follows its size." : ""));
        }

        /// <summary>A length as the fields beside it write one: 0.31, 1.6, 12.</summary>
        internal static string Metres(float value) => UiNumber.Of(value, value >= 10f ? "0" : value >= 1f ? "0.0" : "0.00");

        void DrawBakeTuning()
        {
            if (SystemInfo.supportsComputeShaders)
                bakeMode = UiFields.Popup("Device", "Where the rays are traced. GPU: fast. CPU: slower, works on every machine. Both give the same result.",
                    bakeMode, bakeModeLabels);
            else
                UiStatus.Line(UiState.Warning, "The bake runs on the CPU: " + SystemInfo.graphicsDeviceType + " has no compute shaders.",
                    "Switch the editor to DX11, DX12, Vulkan or Metal to bake on the GPU.");
            intensity = UiFields.Slider("Darkness", "How dark the occluded places get. Above 1: darker, below 1: lighter.", intensity, 0.5f, 3.0f);
            cosineWeighted = UiFields.Check("Favour Straight Rays", "On: what stands straight in front of a surface darkens it more than what stands to its side, as light does (cosine weighted).\nOff: every direction counts the same, for harder shadows.", cosineWeighted);
            binaryHit = UiFields.Check("Ignore Distance", "On: anything within the radius darkens fully, however far it is; corners and crevices stay dark.\nOff: what is farther darkens less.", binaryHit);
            if (bakeTypeIndex != 0) return;

            backfaceCulling = UiFields.Check("Ignore Back Faces", "A face seen from behind does not darken. Less false shadow on thin walls and open meshes; turn it off for one-sided planes that should cast shadow both ways.", backfaceCulling);
            if (groundPlane)
                groundOffset = Mathf.Max(0, UiFields.Float("Ground Offset", "How far below the lowest point of the model the ground is, in metres.", groundOffset));
            occluderModeIndex = UiFields.Popup("Shadow From", "The Baked Meshes: only the meshes being baked darken each other.\nThis Object's Meshes Too: other meshes close by that stand under the same object in the Hierarchy darken them too. That object is the LODGroup, without one the prefab, and for a mesh in neither of them, or in Hierarchy Mode, the top object of the Hierarchy it stands under. What stands outside that object, a wall beside a crate, does not.",
                occluderModeIndex, occluderModeLabels);
            if ((VertexAOOccluderMode)occluderModeIndex == VertexAOOccluderMode.SelfOnly) return;
            occluderRadiusMultiplier = UiFields.Slider("Nearby Within", "Which meshes count as near: those within this many times the size of the baked mesh, and never farther than Radius. A large selection is baked in parts, each with the meshes near its own.",
                occluderRadiusMultiplier, 0.25f, 8f);
            includeCollisionOccluders = UiFields.Check("Colliders Cast Too", "The model's collision meshes darken it too, each in place of the mesh it belongs to; where the scene has none, those saved with the model are taken.",
                includeCollisionOccluders);
        }

        static readonly GUIContent[] TargetOptions =
        {
            new GUIContent("Vertices", "Bake into the meshes' vertices: no texture is needed, and the detail is as fine as the mesh."),
            new GUIContent("Textures", "Bake into a texture laid out in the model's own UVs."),
        };

        static readonly GUIContent[] VertexKindOptions =
        {
            new GUIContent("AO", "Soft shadows in corners and crevices (ambient occlusion), or how thin the model is, into a vertex channel."),
            new GUIContent("Colours", "Vertex colours from a stack of layers: one solid colour, gradients, noise, a palette per piece or the scene's light, with masks and blends. Variants are saved as FBX files of their own."),
        };

        static readonly GUIContent[] TextureKindOptions =
        {
            new GUIContent("AO", "Soft shadows in corners and crevices (ambient occlusion) into a texture in the model's UVs."),
            new GUIContent("Lighting", "The model as the scene lights it (its albedo under the lights with ray shadows, lightmaps, ambient and reflection probes) into a colour texture in the model's UVs. Light alone, per vertex: Vertices, Colours, a layer with Fill set to Lighting."),
        };

        public override void OnDrawSidebar()
        {
            RestorePreferences();
            UiSection.Gap();
            DrawBakeKindSelector();
            DrawPreviewNotice();
            UiSection.Gap();

            if (!DrawSelectionGate()) return;
            UiSection.Gap();

            if (bakeKind == BakeKind.AO)
            {
                DrawBakeSettings();
                UiSection.Gap();
                DrawBakeActionsRow();
                if (bakedFinalAO == null || bakedFinalAO.Count == 0) return;
                UiSection.Gap();
                DrawResults();
                UiSection.Gap();
                DrawPostProcessing();
                UiSection.Gap();
                DrawApplyAndExportRow();
            }
            else if (bakeKind == BakeKind.Layers)
                DrawLayers();
            else
                DrawTextures();
        }

        // While a preview stands in for the model, a line over everything says that nothing happened to the materials.
        void DrawPreviewNotice()
        {
            if (!previewActive && layerPreviewBackups.Count == 0) return;
            UiSection.Gap();
            using (new EditorGUILayout.HorizontalScope())
            {
                UiStatus.Line(UiState.Warning, "The Scene view shows the preview, not the materials.",
                    "The model's own meshes and materials come back when the preview is hidden, another tab is opened, the scene is saved or Play starts. Nothing of the preview is saved.");
                if (UiActions.Row("Hide", "Show the model with its own materials. The result stays; 'Show on Model' brings the preview back.", UiTheme.RowButtonWidth))
                    Later(HidePreview);
            }
        }

        void HidePreview()
        {
            if (previewActive) aoPreviewOn = false;
            if (bakeKind == BakeKind.Layers) layerPreviewOn = false;
            RestorePreview();
            Repaint();
        }

        // ── Textures: which meshes a texture is baked for ──

        void DrawTextures()
        {
            int levels = hierarchyMode || ctx.LodGroup == null ? 1 : ctx.LodCount;
            bool all = textureAllLevels && levels > 1;
            var targets = ActiveEntries().Where(e => e.include && e.originalMesh && e.renderer &&
                (hierarchyMode || all || e.lodIndex == ctx.PreviewLod)).ToList();
            TexturePanel.Draw(targets, ResolveOccluderRoot(targets), TickWords, levels <= 1 ? null : new TextureAoBakePanel.Levels
            {
                count = levels,
                chosen = all ? levels : Mathf.Clamp(ctx.PreviewLod, 0, levels - 1),
                choose = ChooseTextureLevel,
                show = ShowLevel,
            });
        }

        // The level baked into is the one the canvas shows: choosing it here shows it there, as the LOD buttons over the
        // canvas choose it here.
        void ChooseTextureLevel(int level)
        {
            textureAllLevels = level >= ctx.LodCount;
            if (!textureAllLevels) ShowLevel(level);
            Repaint();
        }

        void ShowLevel(int level)
        {
            if (hierarchyMode || ctx == null || level < 0 || level >= ctx.LodCount || ctx.PreviewLod == level) return;
            ctx.PreviewLod = level;
            ctx.HoldSceneLod(level);
        }

        public bool GetUvContent(List<MeshEntry> entries)
            => OnTextures && TexturePanel.GetUvContent(entries);
        public bool Get3DContent(List<MeshViewport3D.Item> items)
            => OnTextures && ctx != null && TexturePanel.Get3DContent(items, hierarchyMode ? -1 : ctx.PreviewLod);
        public void OnDraw3D(MeshViewport3D view) { }

        // Vertices or Textures, then what is baked there. A row of one choice is not drawn.
        void DrawBakeKindSelector()
        {
            BakeKind kind = bakeKind;
            using (new EditorGUILayout.HorizontalScope())
            {
                int target = UiActions.Segments(OnTextures ? 1 : 0, TargetOptions);
                if (target != (OnTextures ? 1 : 0))
                    kind = target == 1 ? textureKind : vertexKind;
            }
            if (kind != BakeKind.TextureAO && kind != BakeKind.TextureLighting)
                using (new EditorGUILayout.HorizontalScope())
                {
                    int index = UiActions.Segments(kind == BakeKind.Layers ? 1 : 0, VertexKindOptions);
                    kind = index == 1 ? BakeKind.Layers : BakeKind.AO;
                }
            else
                using (new EditorGUILayout.HorizontalScope())
                {
                    int index = UiActions.Segments(kind == BakeKind.TextureLighting ? 1 : 0, TextureKindOptions);
                    kind = index == 1 ? BakeKind.TextureLighting : BakeKind.TextureAO;
                }
            SetBakeKind(kind);
        }

        void SetBakeKind(BakeKind kind)
        {
            if (kind == bakeKind) return;
            bakeKind = kind;
            bakeOutcome = applyOutcome = null;
            if (kind == BakeKind.TextureAO || kind == BakeKind.TextureLighting) textureKind = kind;
            else vertexKind = kind;
            if (bakeKind != BakeKind.AO && previewActive)
                RestorePreview();
            if (bakeKind != BakeKind.Layers) RestoreLayerPreview();
            else { RequestLayers(); AskLayerCheck(true); }
            if (bakeKind == BakeKind.AO && !BakeInFlight) ActivatePreview();
            Repaint();
        }

        void ExecuteBakeAndExportVariants(List<VariantExportPipeline.Variant> toExport)
        {
            variantOutcome = null;
            // Copies: the job reads them over several frames, and an Include box changed meanwhile must not
            // change the variants still to come.
            var entries = ActiveEntries()
                .Where(e => e.include && e.renderer != null)
                .Select(e => e.Snapshot())
                .ToList();
            // In hierarchy mode ctx.SourceFbxPath can be empty (container selection) or stale (from a previous
            // selection): the FBX is the included meshes' own, one file for them all.
            string sourceFbxPath = VariantSource(hierarchyMode
                ? entries.Select(e => AssetDatabase.GetAssetPath(FbxMeshOf(e))).ToList()
                : new List<string> { ctx?.SourceFbxPath }, out string noSource);
            string wrong = toExport.Count == 0 ? "Add a variant first." : VariantProblem(toExport)
                ?? (entries.Count == 0 ? "No mesh to export: every mesh is left out. To take one, " + TickWords : noSource);
            if (wrong != null)
            {
                variantOutcome = Refused(wrong);
                Repaint();
                return;
            }

            var fbxExporter = ctx.Assets;

            var selected = SelectedObject();
            // The selection as it is at the click: the offer after the job is for these instances, not for
            // what is selected when the job ends.
            var selection = Selection.gameObjects.Append(selected).ToList();
            var sourcePrefab = VariantExportPipeline.SourcePrefabOf(selected);
            toExport = VariantsToWrite(toExport, sourceFbxPath, sourcePrefab != null ? AssetDatabase.GetAssetPath(sourcePrefab) : null);
            if (toExport.Count == 0) return;

            // One variant a step, the window live: its FBX, its import and its Prefab Variant, whole. Cancel in the
            // strip stops between two variants; the ones done stay written. The variants' stacks are copied, so an
            // edit in the list meanwhile does not reach the variants still to come.
            var batch = toExport.Select(v => { v.stack = v.stack?.Clone(); return v; }).ToList();
            var results = new List<VariantExportPipeline.Result>();
            var modelRoot = LayerModelRoot(entries);
            var stackInput = LayerStackInput(entries);
            var job = new UiJob("Export Variants")
                .InSlices("Writing " + batch.Count + " variant(s)", () => VariantExportPipeline.ExportVariantSteps(
                    fbxExporter, sourceFbxPath, sourcePrefab, entries, batch,
                    VariantExportPipeline.ConflictPolicy.Overwrite, results, modelRoot, stackInput))
                .Then((outcome, error) =>
                {
                    variantFilesUntil = 0;
                    variantOutcome = VariantsOutcome(results, batch.Count, outcome, error);
                    foreach (var failed in results.Where(result => !result.ok))
                        UvtLog.Error($"[Vertex Colors] '{failed.suffix}': {failed.error}");
                    OfferVariants(results, sourcePrefab, selection);
                    Repaint();
                });
            if (!Run(job)) variantOutcome = Refused(UiJob.BusyReason ?? "The export could not start.");
        }

        // Files of these names that are there are replaced only as the user picks them, in the window every overwrite asks
        // in; a variant with no file yet is written either way. Nothing when the user cancels.
        internal static List<VariantExportPipeline.Variant> VariantsToWrite(List<VariantExportPipeline.Variant> variants, string sourceFbxPath,
            string sourcePrefabPath, Func<string, bool> exists = null)
        {
            var there = VariantFilesThere(variants, sourceFbxPath, sourcePrefabPath, exists ?? System.IO.File.Exists);
            if (there.Count == 0) return variants;
            // A Prefab Variant there may hold work of its own, which its new version does not.
            var prefabs = there.Where(t => t.prefab != null).Select(t => System.IO.Path.GetFileName(t.prefab)).ToList();
            var picked = FbxOverwritePrompt.Ask(FbxOverwritePrompt.Title, "the model in each variant's vertex colours",
                there.Select(t => (t.file, -1, t.words)), rewrites: true,
                loses: prefabs.Count == 0 ? null
                    : "These prefabs are replaced whole, and what was added to them by hand (components, changed values) is gone: " + string.Join(", ", prefabs) + ".");
            if (picked.Count == 0) return new List<VariantExportPipeline.Variant>();
            var left = new HashSet<string>(there.Where(t => !picked.Contains(t.file)).Select(t => t.suffix), StringComparer.OrdinalIgnoreCase);
            return variants.Where(v => !left.Contains(v.suffix)).ToList();
        }

        /// <summary>
        /// The variants an export would write over something: the file that stands for each in the question, its FBX or,
        /// where only that is there, its Prefab Variant (<paramref name="exists"/> tells), and the prefab, null when it is not there.
        /// </summary>
        internal static List<(string suffix, string file, string words, string prefab)> VariantFilesThere(
            IEnumerable<VariantExportPipeline.Variant> variants, string sourceFbxPath, string sourcePrefabPath, Func<string, bool> exists)
        {
            var there = new List<(string, string, string, string)>();
            foreach (var v in variants)
            {
                string fbx = VariantExportPipeline.OutputFbxPath(sourceFbxPath, v.suffix);
                string prefab = VariantExportPipeline.OutputPrefabPath(sourcePrefabPath, v.suffix);
                if (!exists(fbx)) fbx = null;
                if (prefab != null && !exists(prefab)) prefab = null;
                if (fbx == null && prefab == null) continue;
                there.Add((v.suffix, fbx ?? prefab, "variant " + v.suffix + (fbx != null && prefab != null ? ", and " + System.IO.Path.GetFileName(prefab) : ""), prefab));
            }
            return there;
        }

        /// <summary>What an export of <paramref name="count"/> variants came to, in a line under its button.</summary>
        internal static (UiState state, string text) VariantsOutcome(IReadOnlyList<VariantExportPipeline.Result> results, int count,
            UiJobOutcome outcome, Exception error)
        {
            int ok = results.Count(r => r.ok);
            var failed = results.Where(r => !r.ok).ToList();
            string saved = ok == 0 ? "" : $"Saved {ok} of {count}: {string.Join(", ", results.Where(r => r.ok).Select(r => System.IO.Path.GetFileName(r.fbxPath)))}. ";
            if (outcome == UiJobOutcome.Cancelled) return (UiState.Skipped, saved + "Cancelled: the rest is not written.");
            if (error != null) return (UiState.Error, saved + "The export failed: " + error.Message);
            if (failed.Count > 0)
                return (UiState.Error, saved + "Not saved: " + string.Join(" ", failed.Select(r => string.IsNullOrEmpty(r.suffix) ? r.error : $"{r.suffix}: {r.error}")));
            return (UiState.Ok, saved.TrimEnd());
        }

        // The Prefab Variants just saved, offered for the selected instances of their source prefab.
        void OfferVariants(List<VariantExportPipeline.Result> results, GameObject sourcePrefab, List<GameObject> selection)
        {
            variantOffer = null;
            var saved = results.Where(r => r.ok && !string.IsNullOrEmpty(r.prefabPath))
                .Select(r => (prefab: AssetDatabase.LoadAssetAtPath<GameObject>(r.prefabPath), path: r.prefabPath))
                .Where(v => v.prefab != null).ToList();
            if (sourcePrefab != null && saved.Count > 0)
            {
                variantOffer = new VariantOffer(sourcePrefab.transform.root.name, saved,
                    VariantExportPipeline.InstancesOf(sourcePrefab, selection));
            }
        }

        // The prefab the variants are made from: the nearest prefab around what they are painted from.
        internal GameObject ResolveSourcePrefab() => VariantExportPipeline.SourcePrefabOf(SelectedObject());

        // The object the model was selected through: the root of Hierarchy mode, else the LODGroup's, else the
        // first mesh's. In Hierarchy mode the context may still hold an earlier selection; its prefab is not the
        // one painted.
        GameObject SelectedObject()
        {
            if (hierarchyMode) return hierarchyRoot;
            GameObject go = ctx?.LodGroup != null ? ctx.LodGroup.gameObject : null;
            if (go == null && ctx?.MeshEntries != null && ctx.MeshEntries.Count > 0)
                go = ctx.MeshEntries[0].renderer != null ? ctx.MeshEntries[0].renderer.gameObject : null;
            return go;
        }

        // The variants just saved, each with a button that puts it in place of the selected instances.
        void DrawVariantOffer()
        {
            if (variantOffer == null) return;
            variantOffer.Instances.RemoveAll(i => i == null);
            UiSection.Gap();
            UiSection.Draw("Prefab Variants", () =>
            {
                var offer = variantOffer;
                var prefabs = offer.Variants.Where(v => v.prefab != null).ToList();
                foreach (var (prefab, path) in prefabs)
                    UiStatus.Line(UiState.Ok, $"{prefab.name}: a Prefab Variant of {offer.SourceName}", path);
                foreach (var prefab in prefabs.Select(v => v.prefab))
                    DrawUseVariantButton(offer, prefab);
                if (UiActions.Button("Keep the Scene as It Is", "Close this offer; the variants stay in the project."))
                    variantOffer = null;
            }, "The prefabs just saved in the variants' colours. Put one in place of the objects that were selected, or leave the scene as it is.");
        }

        void DrawUseVariantButton(VariantOffer offer, GameObject prefab)
        {
            int count = offer.Instances.Count;
            string blockedBy = count == 0
                ? $"No instance of {offer.SourceName} was selected in the scene. A prefab inside another prefab's instance is changed in that prefab."
                : UiJob.BusyReason;
            string instances = count == 1 ? "1 Instance" : $"{count} Instances";
            if (UiActions.Button($"Use {prefab.name} on {instances}",
                    $"The selected instance(s) of {offer.SourceName} become instances of {prefab.name}: their place, name and overrides stay. Undo puts them back.",
                    UiRole.Apply, blockedBy))
                Later(() => UseVariant(prefab));
            // The button carries a prefab's name: the guide finds it under this one.
            UiLandmarks.MarkLast("Use Variant", "Put this variant in place of the objects that were selected in the scene.");
        }

        void UseVariant(GameObject prefab)
        {
            if (variantOffer == null || prefab == null) return;
            // The shown model gives back its preview and working meshes first: a mesh swapped in for a preview
            // would otherwise stay on the instances as an override of the variant.
            RestorePreview();
            ctx?.RefreshShown();
            int swapped = VariantExportPipeline.UseVariant(variantOffer.Instances, prefab);
            UvtLog.Info($"[Vertex Colors] {swapped} instance(s) of '{variantOffer.SourceName}' now use '{prefab.name}'.");
            variantOffer = null;
            // The instances show the variant FBX's meshes now: the model is read again, with them and that FBX.
            ctx?.RefreshShown();
            OnRefresh();
            Repaint();
        }

        string BakeBlockedBy => BakeInFlight || TextureBakeRunning
            ? "A bake is running: the strip at the bottom of the window shows it, with Cancel."
            : UiJob.BusyReason;

        // Bake and Load from Mesh, and what the last press came to. A bake in flight shows in the strip at the bottom of
        // the window, with Cancel.
        void DrawBakeActionsRow()
        {
            string busy = BakeBlockedBy;
            string blocked = busy ?? (ActiveEntries().Any(e => e.include && e.renderer != null) ? null
                : hierarchyMode ? "Tick a mesh in the Meshes list." : "Every mesh of this model is left out: " + TickWords);
            if (UiActions.Primary("Bake Vertex AO", "Bake by the settings above and show the result on the model, dark where it is occluded. Nothing is saved yet.", blocked))
                Later(ExecuteBake);
            if (UiActions.Button("Load from Mesh", "Take the values already stored in the target channel of these meshes as the result, to adjust them and save them again.", UiRole.Check,
                    BakeInFlight ? busy : null))
                Later(LoadFromMesh);
            DrawOutcome(bakeOutcome);
        }

        static string Meshes(int count) => count == 1 ? "1 mesh" : $"{UiNumber.Count(count)} meshes";

        void DrawResults() => UiSection.Draw("Result", () =>
        {
            string size = $"{UiNumber.Count(bakedVertexCount)} vertices of {Meshes(bakedRawAO?.Count ?? 0)}";
            if (aoOrigin?.readFrom != null)
                UiStatus.Line(UiState.Ok, $"Read from {aoOrigin.readFrom}: {size}.");
            else if (aoOrigin != null)
            {
                var by = aoOrigin.settings;
                bool stale = !by.Equals(TraceSettings);
                UiStatus.Line(stale ? UiState.Stale : UiState.Ok, $"{size}, {by.rays} rays, radius {Metres(by.radius)} m, {UiNumber.Of(bakeTimeSeconds, "0.0")} s.");
                if (stale) UiStatus.Note("The settings changed since this bake: bake again to use them.");
                if (aoOrigin.mixed) UiStatus.Note("Some meshes were baked again by other settings than the rest.");
                if (aoOrigin.nearby + aoOrigin.colliders > 0)
                    UiStatus.Note($"Darkened also by {Meshes(aoOrigin.nearby)} nearby and {aoOrigin.colliders} collision meshes" +
                                  (aoOrigin.savedColliders ? ", taken from what is saved with the model." : "."));
            }
            UiStatus.Note($"It goes into {TargetChannelName}.");
            if (UnsavedWords(aoUnsavedInFbx, aoUnsavedInScene, bakedRawAO?.Count ?? 0) is string unsaved)
                UiStatus.Line(UiState.Warning, unsaved,
                    "The result is kept while this window is open and the meshes stay as they are, also when another tab is opened. Pressing Play or compiling scripts drops it.");
        }, "What was baked or read, the channel it goes into and whether it is saved.");

        // The darkest faces lifted, the smoothing and the levels: each change works the result out again for the preview.
        void DrawPostProcessing() => UiSection.Draw("Adjust", () =>
        {
            EditorGUI.BeginChangeCheck();
            ppBrightness = UiFields.Slider("Brightness", "Above 0: lighter, below 0: darker.", ppBrightness, -1f, 1f);
            ppContrast = UiFields.Slider("Contrast", "Above 1: darks and lights drift apart, below 1: flatter.", ppContrast, 0f, 3f);
            DrawAoSmoothing();
            faceAreaStrength = UiFields.Slider("Fix Black Faces", "Lightens faces that turned black next to open surfaces because one of their corners is buried in another mesh. 0: off.", faceAreaStrength, 0f, 1f);
            if (!hierarchyMode)
                matchLods = UiFields.Check("Match LODs", "On: every lower LOD takes the values LOD0 has at the same place, so the shading does not jump when the LODs switch.\nOff: each LOD keeps its own bake.", matchLods);
            if (EditorGUI.EndChangeCheck())
                AdjustChanged();
            if (UiActions.Button("Reset", "Put every adjustment back: the result as it was baked.", UiRole.Neutral, AdjustIsDefault ? "Nothing is adjusted." : null))
            {
                ResetAdjust();
                AdjustChanged();
            }
        }, "Changes the result without baking again. The preview on the model follows.");

        void DrawAoSmoothing()
        {
            topoBlurIter = UiFields.IntSlider(SmoothSurfaceLabel, SmoothSurfaceTooltip, topoBlurIter, 0, MaxSmoothPasses);
            if (topoBlurIter > 0)
            {
                topoBlurStr = UiFields.Slider(SurfaceStrengthLabel, SurfaceStrengthTooltip, topoBlurStr, 0f, 1f);
                topoCrossHardEdges = UiFields.Check(CrossHardEdgesLabel, CrossHardEdgesTooltip, topoCrossHardEdges);
                topoCrossUvSeams = UiFields.Check(CrossUvSeamsLabel, CrossUvSeamsTooltip, topoCrossUvSeams);
            }
            spatialBlurIter = UiFields.IntSlider(SmoothSpaceLabel, SmoothSpaceTooltip, spatialBlurIter, 0, MaxSmoothPasses);
            if (spatialBlurIter > 0)
            {
                spatialBlurStr = UiFields.Slider(SpaceStrengthLabel, SpaceStrengthTooltip, spatialBlurStr, 0f, 1f);
                spatialBlurRadius = UiFields.Slider(SpaceRadiusLabel, "How far around a vertex the smoothing reaches, in metres.", spatialBlurRadius, 0.01f, 2f);
            }
        }

        // The two smoothings, under one name each in AO and in Colours.
        const int MaxSmoothPasses = 10;
        const string SmoothSurfaceLabel = "Smooth Along Surface", SmoothSurfaceTooltip = "Smooths from vertex to vertex along the surface, this many times. 0: off.";
        const string SurfaceStrengthLabel = "Surface Strength", SurfaceStrengthTooltip = "How far each time moves a vertex towards its neighbours.";
        const string CrossHardEdgesLabel = "Cross Hard Edges", CrossHardEdgesTooltip = "On: the smoothing goes on over hard edges. Off: it stops at them.";
        const string CrossUvSeamsLabel = "Cross UV Seams", CrossUvSeamsTooltip = "On: the smoothing goes on from one UV island to the next. Off: it stops at the islands' borders.";
        const string SmoothSpaceLabel = "Smooth in Space", SmoothSpaceTooltip = "Smooths over everything close by, this many times, also between pieces that do not touch. 0: off.";
        const string SpaceStrengthLabel = "Space Strength", SpaceStrengthTooltip = "How far each time moves a vertex towards what is around it.";
        const string SpaceRadiusLabel = "Space Radius";

        // An adjusted result is another one than what was baked, read or saved.
        void AdjustChanged()
        {
            if (bakedRawAO != null) MarkUnsaved(bakedRawAO.Keys);
            applyOutcome = null;
            ApplyBlur();
        }

        // Apply to one object, or one of its submeshes, instead of every baked mesh.
        void DrawApplyFilters()
        {
            if (!UiSection.Fold("VertexColors.ApplyPart", "Only a Part of the Model", false,
                    !applySelectedRendererOnly ? "off" : applySelectedSubmeshOnly ? $"the selected object, submesh {selectedSubmeshIndex}" : "the selected object")) return;
            applySelectedRendererOnly = UiFields.Check("Selected Object Only", "Apply and Overwrite FBX write only the object selected in the Hierarchy.",
                applySelectedRendererOnly);
            if (!applySelectedRendererOnly) return;

            var selectedRenderer = Selection.activeGameObject != null
                ? Selection.activeGameObject.GetComponentInParent<Renderer>()
                : null;
            int subCount = GetRendererSubmeshCount(selectedRenderer);
            if (selectedRenderer == null || subCount <= 0)
            {
                UiStatus.Line(UiState.Warning, "Select one of the baked objects in the Hierarchy.");
                return;
            }

            applySelectedSubmeshOnly = UiFields.Check("One Submesh Only", "Write only the vertices of one submesh, the part of the object under one material. In a model imported with Keep Quads the quads and the triangles of one material are two submeshes.",
                applySelectedSubmeshOnly);
            if (applySelectedSubmeshOnly)
                selectedSubmeshIndex = UiFields.IntSlider("Submesh", "The submesh written, in the order of the object's materials.",
                    Mathf.Clamp(selectedSubmeshIndex, 0, subCount - 1), 0, subCount - 1);
        }

        const string ShowOnModelLabel = "Show on Model";
        const string ApplyLabel = "Apply (Not Saved)";

        // The preview, Apply, Clear and, in Hierarchy mode, which FBX files Overwrite FBX writes.
        void DrawApplyAndExportRow() => UiSection.Draw("Show and Apply", () =>
        {
            bool show = UiFields.Check(ShowOnModelLabel, "Show the result on the model, in the Scene view and in the 3D view here, in grey instead of its materials. Nothing is written.", previewActive);
            if (show != previewActive) Later(() => ShowAoPreview(show));
            DrawApplyFilters();
            using (new EditorGUILayout.HorizontalScope())
            {
                if (UiActions.Button(ApplyLabel, $"Write the result into {TargetChannelName} of the meshes in memory, to see it under their own materials. Every object with these meshes shows it. It is lost when the model is imported again: Overwrite FBX saves it. Undo takes it back.", UiRole.Apply))
                    Later(ApplyToMesh);
                if (UiActions.Button("Clear", "Drop the result. What was applied or saved stays.", UiRole.Danger))
                    Later(ClearAo);
            }
            DrawOutcome(applyOutcome);
            if (hierarchyMode) DrawFbxOverwritePicker();
        }, "See the result on the model and try it in the meshes, before Overwrite FBX saves it.");

        void ShowAoPreview(bool show)
        {
            aoPreviewOn = show;
            if (show) ActivatePreview(); else RestorePreview();
            Repaint();
        }

        void ClearAo()
        {
            RestorePreview();
            ClearResults();
            bakeOutcome = applyOutcome = null;
            Repaint();
        }

        // Per-FBX overwrite picker for Hierarchy Mode. Lists each unique FBX
        // referenced by hierarchyEntries; only checked files get rewritten.
        void DrawFbxOverwritePicker()
            => FbxSaveSelection.Draw("VertexColors.FbxFiles", hierarchyEntries, fbxOverwriteMap, ref fbxOverwriteScroll, listVisibleRows);

        bool HasSaveEntries => ctx != null && !UvProgress.IsActive && activeGpuJob == null && cpuJob == null &&
            !OnTextures && HoldsSaveResult && ActiveEntries().Any(IsSaveEntry);

        // Something to save at all: an AO result, or the colours of a stack in use on the model. A save writes what the
        // preview shows, applied or not. Asked before the entries: the footer asks every event, and a level's root holds
        // thousands of them (Hierarchy Mode).
        bool HoldsSaveResult => bakeKind == BakeKind.AO ? bakedFinalAO != null && bakedFinalAO.Count > 0
            : bakeKind == BakeKind.Layers && (layerInUse ? LayerColorsReady : appliedLayerMeshes.Count > 0);
        public bool CanExportFbx => HasSaveEntries && ActiveEntries().Any(e => IsSaveEntry(e) &&
            SidecarStore.IsFbxPath(AssetDatabase.GetAssetPath(e.fbxMesh)) &&
            (!hierarchyMode || !fbxOverwriteMap.TryGetValue(AssetDatabase.GetAssetPath(e.fbxMesh), out var use) || use));

        bool IsSaveEntry(MeshEntry entry)
        {
            if (entry == null || !entry.include || entry.originalMesh == null) return false;
            // The result's own tests first: a mesh's name is a string made anew each time it is read.
            if (bakeKind == BakeKind.Layers) return IsLayerSaveEntry(entry) && !MeshNaming.IsCollision(entry.originalMesh.name);
            if (bakeKind != BakeKind.AO || bakedFinalAO == null) return false;
            if (!bakedFinalAO.ContainsKey(entry.originalMesh) && !Baked(entry.repackedMesh) && !Baked(entry.transferredMesh) && !Baked(entry.fbxMesh))
                return false;
            if (applySelectedRendererOnly && entry.renderer != (Selection.activeGameObject != null
                ? Selection.activeGameObject.GetComponentInParent<Renderer>() : null)) return false;
            return !MeshNaming.IsCollision(entry.originalMesh.name);
        }

        bool Baked(Mesh mesh) => mesh != null && bakedFinalAO.ContainsKey(mesh);

        internal List<MeshEntry> SaveEntries(List<Mesh> owned)
        {
            var entries = new List<MeshEntry>();
            foreach (var entry in ActiveEntries())
            {
                if (!IsSaveEntry(entry)) continue;
                var mesh = CloneSaveMesh(entry, owned);
                if (mesh == null) continue;
                var copy = entry.PreviewCopy(mesh);
                // The AO channel is this tab's edit: Apply wrote it into the imported mesh too, so that
                // mesh is no baseline for it.
                if (bakeKind == BakeKind.AO)
                {
                    int uv = VertexChannels.UvChannel(TargetChannel);
                    copy.writtenChannels = uv >= 0 ? (FbxExportIntent)(1 << uv) : FbxExportIntent.VertexColors;
                }
                // So are applied colours: a Read/Write-disabled import would otherwise count as unedited.
                else if (bakeKind == BakeKind.Layers)
                    copy.writtenChannels = FbxExportIntent.VertexColors;
                entries.Add(copy);
            }
            return entries;
        }

        Mesh SaveSeed(MeshEntry entry, out float[] values)
        {
            values = null;
            if (bakeKind != BakeKind.AO) return ctx.Assets.GetResultMesh(entry);
            foreach (var mesh in new[] { entry.originalMesh, entry.repackedMesh, entry.transferredMesh, entry.fbxMesh })
                if (mesh != null && bakedFinalAO != null && bakedFinalAO.TryGetValue(mesh, out values)) return mesh;
            return null;
        }

        Mesh CloneSaveMesh(MeshEntry entry, List<Mesh> owned)
        {
            var seed = SaveSeed(entry, out var values);
            if (seed == null) return null;
            var mesh = UnityEngine.Object.Instantiate(seed);
            owned.Add(mesh);
            if (bakeKind != BakeKind.AO)
            {
                if (LayerColorsOf(seed) is Color[] colors) VertexChannels.SetColors(mesh, colors);
                return mesh;
            }
            if (applySelectedRendererOnly && applySelectedSubmeshOnly)
                return VertexChannels.WriteSubmesh(mesh, values, TargetChannel, selectedSubmeshIndex) ? mesh : null;
            VertexChannels.Write(mesh, values, TargetChannel);
            return mesh;
        }

        public void ExportFbx(bool overwriteSource)
        {
            // The model changed since the colours were worked out: they are worked out again, and nothing is written.
            if (bakeKind == BakeKind.Layers && LayerColorsReady && LayersOutOfDate()) return;
            var owned = new List<Mesh>();
            void Release() { foreach (var mesh in owned.Where(m => m != null)) UnityEngine.Object.DestroyImmediate(mesh); }
            bool handedOff = false;
            try
            {
                var entries = SaveEntries(owned);
                if (hierarchyMode)
                {
                    SyncFbxOverwriteMap();
                    entries = entries.Where(e => fbxOverwriteMap.TryGetValue(AssetDatabase.GetAssetPath(e.fbxMesh), out var use) && use).ToList();
                }
                if (entries.Count == 0)
                {
                    applyOutcome = Refused(bakeKind == BakeKind.AO && applySelectedRendererOnly && applySelectedSubmeshOnly
                        ? $"Nothing was saved: the selected object has no submesh {selectedSubmeshIndex}."
                        : "Nothing was saved. " + SaveBlockedBy);
                    Repaint();
                    return;
                }
                int uv = bakeKind == BakeKind.AO ? VertexChannels.UvChannel(TargetChannel) : -1;
                var intent = uv >= 0 ? (FbxExportIntent)(1 << uv) : FbxExportIntent.VertexColors;
                // The save takes the copies over: they are destroyed when its last file is written.
                handedOff = true;
                var asked = AskSave(entries, overwriteSource);
                applyOutcome = null;
                var assets = ctx.Assets;
                assets.SaveToolEntries(entries, intent, overwriteSource, Release, _ => SaveEnded(asked, assets.LastToolSave));
            }
            finally { if (!handedOff) Release(); }
        }

        // ── Bake ──

        const string CancelledText = "Cancelled. What was there before stays.";

        // The result there was before stays, and comes back on the model.
        void NotBaked(string why, UiState state = UiState.Warning)
        {
            bakeOutcome = Refused(why, state);
            OwnWorkCutShort();
            if (shown) ActivatePreview();
            Repaint();
        }

        void ExecuteBake()
        {
            CancelGpuJob();
            RestorePreview();
            bakeOutcome = applyOutcome = null;

            // The root's list is read in the editor ticks after a change (RefreshHierarchyNow), with the user's ticks
            // kept: it is taken as it stands.
            var entries = ActiveEntries()
                .Where(e => e.include && e.renderer != null)
                .ToList();

            if (entries.Count == 0)
            {
                NotBaked("Nothing to bake: every mesh is left out. To take one, " + TickWords);
                return;
            }

            var settings = BuildSettingsFromUI();

            // Color-space sanity: AO is computed + stored in LINEAR [0,1].
            // In a Linear-space project the preview shader renders linearly
            // and Unity does the final linear→sRGB for display; vertex-color
            // writes are raw byte-remapped (no gamma conversion). In a Gamma
            // project the byte value is displayed as-is. Log once so the
            // user can verify this matches their shader's expectations.
            UvtLog.Info($"[Vertex AO] Project color space: {PlayerSettings.colorSpace}. " +
                        $"AO values are linear in [0,1]; vertex color / UV writes store them as-is.");

            var batches = BuildLodBatches(entries, settings);
            RunBatches(batches, settings, entries, seedFromExisting: false);
        }

        VertexAOSettings BuildSettingsFromUI() => new VertexAOSettings
        {
            sampleCount     = sampleCounts[sampleCountIndex],
            maxRadius       = maxRadius,
            intensity       = intensity,
            groundPlane     = groundPlane,
            groundOffset    = groundOffset,
            backfaceCulling = backfaceCulling,
            cosineWeighted  = cosineWeighted,
            binaryHit       = binaryHit,
            useGPU          = bakeMode == 0 && SystemInfo.supportsComputeShaders,
            bakeType        = (AOBakeType)bakeTypeIndex,
            occluderMode    = bakeTypeIndex == 0
                ? (VertexAOOccluderMode)occluderModeIndex
                : VertexAOOccluderMode.SelfOnly,
            occluderRadiusMultiplier = Mathf.Max(occluderRadiusMultiplier, 0.01f),
            includeCollisionOccluders = bakeTypeIndex == 0 && includeCollisionOccluders
        };

        // Kick off batches via GPU (async) or CPU (sync). When seedFromExisting
        // is true, pre-populate pending dicts from current bakedRaw/FaceArea so
        // a partial rebake merges into existing results instead of replacing.
        void RunBatches(
            List<LodBakeBatch> batches,
            VertexAOSettings settings,
            List<MeshEntry> entries,
            bool seedFromExisting)
        {
            if (batches.Count == 0)
            {
                NotBaked("Nothing to bake: these objects show no mesh.");
                return;
            }

            if (!TryValidateBakeWorkload(batches, out string workloadError))
            {
                foreach (var batch in batches)
                    DisposeBatchTemporaryMeshes(batch);
                NotBaked("Not baked. " + workloadError, UiState.Error);
                return;
            }
            StoreBatchStats(batches);

            bakeStopwatch = Stopwatch.StartNew();
            var traced = TraceSettings;
            pendingAoOrigin = new AoOrigin
            {
                settings = traced,
                nearby = lastRenderableOccluderCount, colliders = lastColliderOccluderCount, savedColliders = lastUsedSidecarCollisionFallback,
                mixed = seedFromExisting && aoOrigin != null && (aoOrigin.mixed || !aoOrigin.settings.Equals(traced)),
            };

            var seedRaw = seedFromExisting && bakedRawAO != null
                ? new Dictionary<Mesh, float[]>(bakedRawAO)
                : new Dictionary<Mesh, float[]>();
            var seedFace = seedFromExisting && bakedFaceAreaAO != null
                ? new Dictionary<Mesh, float[]>(bakedFaceAreaAO)
                : new Dictionary<Mesh, float[]>();

            if (settings.useGPU && SystemInfo.supportsComputeShaders)
            {
                pendingLodBatches = batches;
                pendingLodBatchIndex = 0;
                pendingRawAO = seedRaw;
                pendingFaceAreaAO = seedFace;
                pendingBakeEntries = entries;
                pendingBakeSettings = settings;

                // Subscribe repaint pump so progress bar updates.
                RepaintsDuringBake(RepaintDuringBake, true);
                StartNextGpuLodBatch();
            }
            else
            {
                if (settings.useGPU && !SystemInfo.supportsComputeShaders)
                    UvtLog.Warn("[Vertex AO] Compute shaders not supported. Falling back to CPU.");
                ExecuteBakeCPU(batches, settings, entries, seedRaw, seedFace);
            }
        }

        /// <summary>
        /// Pre-flight check run before any bake work starts. Refuses workloads whose
        /// size would exhaust editor/GPU memory instead of discovering it mid-bake.
        /// </summary>
        static bool TryValidateBakeWorkload(List<LodBakeBatch> batches, out string error)
        {
            long totalTargetVertices = 0;

            foreach (var batch in batches)
            {
                if (!PartFits(batch, out error))
                    return false;

                foreach (var (mesh, _) in batch.targetMeshes)
                    totalTargetVertices += mesh != null ? mesh.vertexCount : 0;

                if (totalTargetVertices > MaxTargetVerticesPerBake)
                {
                    error = $"More than {UiNumber.Count(MaxTargetVerticesPerBake)} vertices to bake at once ({UiNumber.Count(totalTargetVertices)} with {batch.Label}). " +
                            "Leave some meshes out, or simplify them.";
                    return false;
                }
            }

            error = null;
            return true;
        }

        /// <summary>Whether one batch's targets and occluders fit the per-part ceilings; the reason when they do not.</summary>
        static bool PartFits(LodBakeBatch batch, out string error)
        {
            int meshCount = batch.targetMeshes.Count + batch.occluderMeshes.Count;
            if (meshCount > MaxMeshesPerLodBatch)
            {
                error = $"{batch.Label} takes {UiNumber.Count(meshCount)} meshes ({UiNumber.Count(batch.targetMeshes.Count)} to bake, " +
                        $"{UiNumber.Count(batch.occluderMeshes.Count)} nearby); the most is {UiNumber.Count(MaxMeshesPerLodBatch)}. " +
                        "Lower Radius or, under Fine-tuning, Nearby Within.";
                return false;
            }

            long vertices = 0;
            ulong indices = 0;
            foreach (var (mesh, _) in batch.targetMeshes.Concat(batch.occluderMeshes))
            {
                if (mesh == null)
                    continue;
                vertices += mesh.vertexCount;
                indices += VertexAOOccluders.IndexCount(mesh);
                if (vertices > MaxVerticesPerLodBatch || indices > (ulong)MaxIndicesPerLodBatch)
                {
                    error = $"{batch.Label} takes more than {UiNumber.Count(MaxVerticesPerLodBatch)} vertices or {UiNumber.Count(MaxIndicesPerLodBatch / 3)} triangles " +
                            "with the meshes nearby. " +
                            (batch.targetMeshes.Count == 1
                                ? $"'{batch.targetMeshes[0].mesh?.name}' is too large: leave it out, or simplify it."
                                : "Leave some meshes out, or simplify them.");
                    return false;
                }
            }

            error = null;
            return true;
        }

        // One mesh of the root baked alone, the others' results kept: the button on its row in the Meshes list.
        void ExecuteRebakeSelected(MeshEntry selEntry)
        {
            if (selEntry == null || selEntry.renderer == null)
            {
                bakeOutcome = Refused("That mesh is no longer in the scene.");
                return;
            }

            Mesh selectedMesh = selEntry.originalMesh ?? selEntry.fbxMesh;
            if (selectedMesh == null) return;

            CancelGpuJob();
            RestorePreview();
            bakeOutcome = applyOutcome = null;

            var settings = BuildSettingsFromUI();

            // Single-target batch, as one part of a full bake: the other hierarchy targets within its reach occlude
            // it, CollectAdditionalOccluders layers in nearby / collision geometry per the occluder mode (skipping
            // the renderers pre-added), and it stands on the ground of the whole hierarchy.
            var target = PartTargetOf(selEntry, selectedMesh);
            var included = new List<PartTarget>();
            foreach (var e in hierarchyEntries)
            {
                if (!e.include || e.renderer == null) continue;
                Mesh m = e == selEntry ? selectedMesh : e.originalMesh ?? e.fbxMesh;
                if (m != null) included.Add(e == selEntry ? target : PartTargetOf(e, m));
            }
            if (!included.Contains(target)) included.Add(target);
            var batch = BuildPart(0, new List<PartTarget> { target }, included,
                included.Min(t => t.bounds.min.y), hierarchyEntries, settings);
            if (!PartFits(batch, out _))
                KeepNearestOccluders(batch);

            RunBatches(
                new List<LodBakeBatch> { batch },
                settings,
                new List<MeshEntry> { selEntry },
                seedFromExisting: true);
        }

        // A target of a part: its entry, mesh, placement and world bounds.
        sealed class PartTarget
        {
            public MeshEntry entry;
            public Mesh mesh;
            public Matrix4x4 matrix;
            public Bounds bounds;
            public Vector3 anchor;
        }

        static PartTarget PartTargetOf(MeshEntry entry, Mesh mesh)
        {
            var matrix = entry.renderer.transform.localToWorldMatrix;
            return new PartTarget
            {
                entry = entry, mesh = mesh, matrix = matrix,
                bounds = VertexAOOccluders.RendererWorldBounds(entry.renderer, mesh, matrix),
                anchor = VertexAOOccluders.RendererWorldAnchor(entry.renderer, mesh, matrix)
            };
        }

        /// <summary>
        /// The bake's batches: per LOD, its targets in parts split in space, each part with the occluders within reach
        /// of its own targets (the targets of the other parts among them). A part over the safety limits is split
        /// again; a single target still over them keeps its nearest occluders. Every part of a LOD stands on the
        /// LOD's ground.
        /// </summary>
        List<LodBakeBatch> BuildLodBatches(List<MeshEntry> entries, VertexAOSettings settings)
        {
            var batches = new List<LodBakeBatch>();

            foreach (var group in entries.GroupBy(e => e.lodIndex).OrderBy(g => g.Key))
            {
                var targets = new List<PartTarget>();
                foreach (var entry in group)
                {
                    if (entry?.renderer == null)
                        continue;

                    Mesh mesh = entry.originalMesh ?? entry.fbxMesh;
                    if (mesh == null)
                        continue;

                    targets.Add(PartTargetOf(entry, mesh));
                }

                if (targets.Count == 0)
                    continue;

                float groundBaseY = targets.Min(t => t.bounds.min.y);
                var parts = new List<LodBakeBatch>();
                BuildParts(group.Key, targets, targets, groundBaseY, entries, settings, parts);
                for (int i = 0; i < parts.Count; i++)
                {
                    parts[i].partIndex = i;
                    parts[i].partCount = parts.Count;
                    // One part bakes as the whole LOD did, on its own targets' ground.
                    if (parts.Count == 1) parts[i].groundBaseY = float.NaN;
                }
                if (parts.Count > 1)
                    UvtLog.Info($"[Vertex AO] LOD{group.Key}: {targets.Count:N0} targets baked in {parts.Count} parts, " +
                                "each with the occluders near its own targets.");
                batches.AddRange(parts);
            }

            return batches;
        }

        void BuildParts(int lodIndex, List<PartTarget> part, List<PartTarget> lodTargets, float groundBaseY,
            List<MeshEntry> entries, VertexAOSettings settings, List<LodBakeBatch> parts)
        {
            if (part.Count > MaxTargetsPerPart)
            {
                SplitPart(lodIndex, part, lodTargets, groundBaseY, entries, settings, parts);
                return;
            }

            var batch = BuildPart(lodIndex, part, lodTargets, groundBaseY, entries, settings);
            if (PartFits(batch, out _))
            {
                parts.Add(batch);
                return;
            }
            if (part.Count > 1)
            {
                DisposeBatchTemporaryMeshes(batch);
                SplitPart(lodIndex, part, lodTargets, groundBaseY, entries, settings, parts);
                return;
            }
            KeepNearestOccluders(batch);
            parts.Add(batch);
        }

        void SplitPart(int lodIndex, List<PartTarget> part, List<PartTarget> lodTargets, float groundBaseY,
            List<MeshEntry> entries, VertexAOSettings settings, List<LodBakeBatch> parts)
        {
            // Halves at the median along the longest side of the targets' centres.
            var box = new Bounds(part[0].bounds.center, Vector3.zero);
            foreach (var t in part) box.Encapsulate(t.bounds.center);
            var size = box.size;
            int axis = size.x >= size.y && size.x >= size.z ? 0 : size.y >= size.z ? 1 : 2;
            var sorted = part.OrderBy(t => t.bounds.center[axis]).ToList();
            int half = sorted.Count / 2;
            BuildParts(lodIndex, sorted.GetRange(0, half), lodTargets, groundBaseY, entries, settings, parts);
            BuildParts(lodIndex, sorted.GetRange(half, sorted.Count - half), lodTargets, groundBaseY, entries, settings, parts);
        }

        LodBakeBatch BuildPart(int lodIndex, List<PartTarget> part, List<PartTarget> lodTargets, float groundBaseY,
            List<MeshEntry> entries, VertexAOSettings settings)
        {
            var batch = new LodBakeBatch { lodIndex = lodIndex, groundBaseY = groundBaseY };
            var reach = new VertexAOOccluderReach();
            var inPart = new HashSet<MeshEntry>();
            foreach (var t in part)
            {
                batch.targetEntries.Add(t.entry);
                batch.targetMeshes.Add((t.mesh, t.matrix));
                reach.Add(t.bounds, t.anchor, VertexAOOccluders.ReachOf(t.bounds, settings));
                inPart.Add(t.entry);
            }

            // The LOD's other targets occlude this part as they did when the LOD was baked whole, in any occluder mode.
            if (part.Count < lodTargets.Count)
            {
                batch.preAddedOccluderRendererIds = new HashSet<int>();
                foreach (var t in lodTargets)
                {
                    if (inPart.Contains(t.entry) || !reach.Reaches(t.bounds, t.anchor))
                        continue;
                    batch.AddOccluder(t.mesh, t.matrix, collider: false);
                    batch.preAddedOccluderRendererIds.Add(t.entry.renderer.GetInstanceID());
                }
            }

            CollectAdditionalOccluders(batch, entries, settings, reach);
            return batch;
        }

        /// <summary>
        /// A single target whose occluders still pass the per-part limits keeps the nearest of them, as many as fit:
        /// the far ones darken it least.
        /// </summary>
        static void KeepNearestOccluders(LodBakeBatch batch)
        {
            if (batch.targetMeshes.Count == 0 || batch.occluderMeshes.Count == 0)
                return;

            int dropped = VertexAOOccluders.KeepNearest(batch.targetMeshes, ref batch.occluderMeshes, ref batch.occluderIsCollider,
                MaxMeshesPerLodBatch, MaxVerticesPerLodBatch, MaxIndicesPerLodBatch);
            batch.colliderOccluderCount = batch.occluderIsCollider.Count(c => c);
            batch.renderableOccluderCount = batch.occluderMeshes.Count - batch.colliderOccluderCount;
            if (dropped > 0)
                UvtLog.Warn($"[Vertex AO] \"{batch.targetMeshes[0].mesh?.name}\": {dropped:N0} of its farthest occluders " +
                            $"left out to stay within the per-part limits ({MaxMeshesPerLodBatch:N0} meshes, " +
                            $"{MaxVerticesPerLodBatch:N0} vertices). Lower Radius or Nearby Within to bake with fewer.");
        }

        void CollectAdditionalOccluders(
            LodBakeBatch batch,
            List<MeshEntry> allEntries,
            VertexAOSettings settings,
            VertexAOOccluderReach reach)
        {
            if (batch == null || batch.targetEntries.Count == 0)
                return;
            if (settings.bakeType != AOBakeType.AmbientOcclusion)
                return;
            if (settings.occluderMode == VertexAOOccluderMode.SelfOnly)
                return;

            var root = ResolveOccluderRoot(batch.targetEntries);
            if (root == null)
                return;

            var candidateRenderers = root.GetComponentsInChildren<Renderer>(true);
            if (candidateRenderers == null || candidateRenderers.Length == 0)
                return;

            var targetRendererIds = new HashSet<int>(
                batch.targetEntries
                    .Where(e => e.renderer != null)
                    .Select(e => e.renderer.GetInstanceID()));

            var alternateLodRendererIds = new HashSet<int>();
            if (ctx?.LodGroup != null)
            {
                foreach (var entry in allEntries)
                {
                    if (entry?.renderer == null || entry.lodIndex == batch.lodIndex)
                        continue;
                    alternateLodRendererIds.Add(entry.renderer.GetInstanceID());
                }
            }

            // When colliders are enabled as occluders, a collider mesh whose
            // .name ends with "_COL" REPLACES the renderer whose mesh name
            // equals the collider base (the collider name minus "_COL"). The
            // suffix lives on the mesh asset name — the GameObject node may
            // be named anything. Pre-walk collision mesh candidates to
            // collect base keys; renderers whose mesh name matches are
            // skipped below.
            HashSet<string> collCoveredKeys = null;
            if (settings.includeCollisionOccluders)
            {
                collCoveredKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var collCandidates = new List<(GameObject go, Mesh mesh)>();
                VertexAOOccluders.CollisionMeshCandidates(root.transform, collCandidates);
                foreach (var c in collCandidates)
                {
                    string baseName = MeshNaming.StripCollision(c.mesh.name);
                    if (!string.IsNullOrEmpty(baseName))
                        collCoveredKeys.Add(baseName);
                }
            }

            var seenRenderers = new HashSet<int>();
            foreach (var renderer in candidateRenderers)
            {
                if (renderer == null || !renderer.enabled || !renderer.gameObject.activeInHierarchy)
                    continue;

                int rendererId = renderer.GetInstanceID();
                if (!seenRenderers.Add(rendererId))
                    continue;
                if (targetRendererIds.Contains(rendererId))
                    continue;
                if (alternateLodRendererIds.Contains(rendererId))
                    continue;
                if (batch.preAddedOccluderRendererIds != null &&
                    batch.preAddedOccluderRendererIds.Contains(rendererId))
                    continue;
                if (MeshHygieneUtility.IsCollisionNodeName(renderer.name))
                    continue;
                if (!VertexAOOccluders.TryGetRendererOccluderData(renderer, out var mesh, out var matrix, out var bounds, out var anchor))
                    continue;
                if (collCoveredKeys != null && collCoveredKeys.Count > 0 &&
                    mesh != null && collCoveredKeys.Contains(mesh.name))
                    continue; // replaced by matching "<meshName>_COL" collider below
                if (!reach.Reaches(bounds, anchor))
                    continue;

                batch.AddOccluder(mesh, matrix, collider: false);
            }

            if (!settings.includeCollisionOccluders)
                return;

            int liveColliderCount = CollectLiveCollisionOccluders(batch, root, reach);
            if (liveColliderCount > 0 || string.IsNullOrEmpty(ctx?.SourceFbxPath))
                return;

            CollectSidecarCollisionOccluders(batch, candidateRenderers, reach);
        }

        GameObject ResolveOccluderRoot(List<MeshEntry> targetEntries)
        {
            // Hierarchy mode searches across the whole scene root (not only
            // under the user-selected subtree) so a single selected mesh can
            // still pick up nearby occluders / _COL* siblings from elsewhere
            // in the level. Targets themselves are filtered out via
            // targetRendererIds in CollectAdditionalOccluders; range test
            // keeps things local.
            if (hierarchyMode && hierarchyRoot != null)
                return hierarchyRoot.transform.root.gameObject;

            if (ctx?.LodGroup != null)
                return ctx.LodGroup.gameObject;

            var firstRenderer = targetEntries.FirstOrDefault(e => e?.renderer != null)?.renderer;
            if (firstRenderer == null)
                return null;

            var prefabRoot = PrefabUtility.GetNearestPrefabInstanceRoot(firstRenderer.gameObject);
            return prefabRoot != null ? prefabRoot : firstRenderer.transform.root.gameObject;
        }

        int CollectLiveCollisionOccluders(
            LodBakeBatch batch,
            GameObject root,
            VertexAOOccluderReach reach)
            => VertexAOOccluders.LiveCollision(root, reach, batch.temporaryMeshesToDestroy,
                (mesh, matrix) => batch.AddOccluder(mesh, matrix, collider: true));

        void CollectSidecarCollisionOccluders(
            LodBakeBatch batch,
            Renderer[] candidateRenderers,
            VertexAOOccluderReach reach)
        {
            var sidecarEntries = SidecarStore.CollisionMeshes(ctx.SourceFbxPath);
            var collisionSources = SidecarStore.CollisionSources(ctx.SourceFbxPath);
            if (sidecarEntries == null || sidecarEntries.Count == 0)
                return;

            var seenHullKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool addedAny = false;

            foreach (var (meshName, meshes, _) in sidecarEntries)
            {
                if (meshes == null || meshes.Count == 0)
                    continue;

                foreach (var mesh in meshes)
                {
                    if (mesh != null && !batch.temporaryMeshesToDestroy.Contains(mesh))
                        batch.temporaryMeshesToDestroy.Add(mesh);
                }

                collisionSources.TryGetValue(meshName, out var sourceMetadata);
                string sourceName = string.IsNullOrEmpty(sourceMetadata?.sourceMeshName) ? meshName : sourceMetadata.sourceMeshName;
                var matchedRenderer = FindBestSidecarRenderer(sourceName, candidateRenderers, batch, sourceMetadata);
                if (matchedRenderer == null)
                    continue;

                var matrix = matchedRenderer.transform.localToWorldMatrix;
                for (int i = 0; i < meshes.Count; i++)
                {
                    var mesh = meshes[i];
                    if (mesh == null)
                        continue;

                    string hullKey = $"{meshName}:{i}";
                    if (!seenHullKeys.Add(hullKey))
                        continue;

                    var bounds = TransformBounds(mesh.bounds, matrix);
                    var anchor = VertexAOOccluders.MeshWorldAnchor(mesh, matrix);
                    if (!reach.Reaches(bounds, anchor))
                        continue;

                    batch.AddOccluder(mesh, matrix, collider: true);
                    addedAny = true;
                }
            }

            batch.usedSidecarCollisionFallback = addedAny;
        }

        Renderer FindBestSidecarRenderer(string meshName, Renderer[] candidateRenderers, LodBakeBatch batch, CollisionMeshEntry sourceMetadata = null)
        {
            Renderer best = null;
            int bestScore = 0;

            foreach (var renderer in candidateRenderers)
            {
                if (renderer == null || !renderer.enabled || !renderer.gameObject.activeInHierarchy)
                    continue;

                if (!string.IsNullOrEmpty(sourceMetadata?.sourceMeshName) && !string.IsNullOrEmpty(sourceMetadata.sourceHierarchyPath))
                {
                    var original = PrefabUtility.GetCorrespondingObjectFromOriginalSource(renderer.transform);
                    string path = original != null ? CollisionHierarchyAnalyzer.RelativePath(original.root, original)
                        : CollisionHierarchyAnalyzer.RelativePath(ctx.LodGroup != null ? ctx.LodGroup.transform : renderer.transform.root, renderer.transform);
                    if (path != sourceMetadata.sourceHierarchyPath) continue;
                }

                int score = GetSidecarRendererScore(meshName, renderer, batch);
                if (score <= 0 || score <= bestScore)
                    continue;

                bestScore = score;
                best = renderer;
            }

            return best;
        }

        int GetSidecarRendererScore(string meshName, Renderer renderer, LodBakeBatch batch)
        {
            int score = 0;
            string rendererGroupKey = UvToolContext.ExtractGroupKey(renderer.name);
            if (NamesEqual(meshName, rendererGroupKey))
                score = 40;
            else if (VertexAOOccluders.TryGetRendererMesh(renderer, out var mesh) && mesh != null && NamesEqual(meshName, mesh.name))
                score = 30;
            else if (NamesEqual(meshName, renderer.name))
                score = 20;

            if (score == 0)
                return 0;

            var ownerEntry = ctx?.MeshEntries?.FirstOrDefault(e => e?.renderer == renderer);
            if (ownerEntry != null && ownerEntry.lodIndex == batch.lodIndex)
                score += 5;
            if (batch.targetEntries.Any(e => e?.renderer == renderer))
                score += 10;

            return score;
        }

        static bool NamesEqual(string a, string b)
            => !string.IsNullOrEmpty(a) &&
               !string.IsNullOrEmpty(b) &&
               string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        static Bounds TransformBounds(Bounds localBounds, Matrix4x4 matrix) => MeshGeometry.TransformBounds(localBounds, matrix);

        void StoreBatchStats(List<LodBakeBatch> batches)
        {
            lastTargetMeshCount = batches.Sum(b => b.targetMeshes.Count);
            lastRenderableOccluderCount = batches.Sum(b => b.renderableOccluderCount);
            lastColliderOccluderCount = batches.Sum(b => b.colliderOccluderCount);
            lastUsedSidecarCollisionFallback = batches.Any(b => b.usedSidecarCollisionFallback);
        }

        void DisposePendingBatchTempMeshes()
        {
            if (pendingLodBatches == null)
                return;

            foreach (var batch in pendingLodBatches)
                DisposeBatchTemporaryMeshes(batch);
        }

        static void DisposeBatchTemporaryMeshes(LodBakeBatch batch)
        {
            if (batch?.temporaryMeshesToDestroy == null)
                return;

            foreach (var mesh in batch.temporaryMeshesToDestroy)
            {
                if (mesh != null)
                    UnityEngine.Object.DestroyImmediate(mesh);
            }
            batch.temporaryMeshesToDestroy.Clear();
        }

        void StartNextGpuLodBatch()
        {
            if (pendingLodBatches == null || pendingLodBatchIndex >= pendingLodBatches.Count)
            {
                bakedRawAO = pendingRawAO ?? new Dictionary<Mesh, float[]>();
                bakedFaceAreaAO = pendingFaceAreaAO;
                pendingLodBatches = null;
                pendingLodBatchIndex = 0;
                pendingRawAO = null;
                pendingFaceAreaAO = null;

                var finalEntries = pendingBakeEntries ?? new List<MeshEntry>();
                pendingBakeEntries = null;
                pendingBakeSettings = null;
                FinalizeBake(finalEntries);
                return;
            }

            var batch = pendingLodBatches[pendingLodBatchIndex];

            VertexAOBaker.GpuAOBakeJob job = null;
            job = VertexAOBaker.StartGPUBake(batch.targetMeshes, batch.occluderMeshes, SettingsFor(batch, pendingBakeSettings),
                result => OnGpuLodBakeComplete(result, job.Corrected, batch),
                error => OnGpuLodBakeError(error, batch));
            activeGpuJob = job;

            if (activeGpuJob == null)
            {
                UvtLog.Warn($"[Vertex AO] GPU setup failed on {batch.Label}. Falling back to CPU for the rest.");
                ExecuteRemainingCpuBatchesFrom(pendingLodBatchIndex);
                return;
            }

            UvtLog.Info(
                $"[Vertex AO] GPU bake started for {batch.Label} ({pendingLodBatchIndex + 1}/{pendingLodBatches.Count}) — " +
                $"targets={batch.targetMeshes.Count}, nearby={batch.renderableOccluderCount}, collision={batch.colliderOccluderCount}" +
                (batch.usedSidecarCollisionFallback ? ", sidecar collision fallback." : "."));
        }

        void OnGpuLodBakeComplete(Dictionary<Mesh, float[]> result, Dictionary<Mesh, float[]> corrected, LodBakeBatch batch)
        {
            activeGpuJob = null;
            if (pendingRawAO == null) pendingRawAO = new Dictionary<Mesh, float[]>();
            foreach (var kvp in result)
                pendingRawAO[kvp.Key] = kvp.Value;
            if (pendingFaceAreaAO == null) pendingFaceAreaAO = new Dictionary<Mesh, float[]>();
            foreach (var kvp in corrected)
                pendingFaceAreaAO[kvp.Key] = kvp.Value;
            DisposeBatchTemporaryMeshes(batch);

            pendingLodBatchIndex++;
            StartNextGpuLodBatch();
        }

        void OnGpuLodBakeError(string error, LodBakeBatch batch)
        {
            UvtLog.Error($"[Vertex AO] GPU bake failed on {batch.Label}: {error}. Falling back to CPU for the rest.");
            activeGpuJob = null;
            ExecuteRemainingCpuBatchesFrom(pendingLodBatchIndex);
        }

        void ExecuteRemainingCpuBatchesFrom(int startIndex)
        {
            if (pendingLodBatches == null || pendingBakeSettings == null)
                return;

            // The LODs left go to the CPU job, with what the GPU baked so far as its seed.
            var remaining = pendingLodBatches.GetRange(startIndex, pendingLodBatches.Count - startIndex);
            var settings = pendingBakeSettings;
            var entries = pendingBakeEntries ?? new List<MeshEntry>();
            var seedRaw = pendingRawAO ?? new Dictionary<Mesh, float[]>();
            var seedFace = pendingFaceAreaAO ?? new Dictionary<Mesh, float[]>();
            pendingLodBatches = null;
            pendingLodBatchIndex = 0;
            pendingRawAO = null;
            pendingFaceAreaAO = null;
            pendingBakeEntries = null;
            pendingBakeSettings = null;
            RepaintsDuringBake(RepaintDuringBake, false);
            ExecuteBakeCPU(remaining, settings, entries, seedRaw, seedFace);
        }

        // EditorApplication.update is a static delegate: it is set from a static helper (Sonar S2696).
        static void RepaintsDuringBake(EditorApplication.CallbackFunction repaint, bool on)
        {
            EditorApplication.update -= repaint;
            if (on) EditorApplication.update += repaint;
        }

        void RepaintDuringBake()
        {
            if (activeGpuJob == null || !activeGpuJob.IsRunning)
            {
                RepaintsDuringBake(RepaintDuringBake, false);
                return;
            }
            Repaint();
        }

        void ExecuteBakeCPU(
            List<LodBakeBatch> batches,
            VertexAOSettings settings,
            List<MeshEntry> entries,
            Dictionary<Mesh, float[]> seedRaw = null,
            Dictionary<Mesh, float[]> seedFace = null)
        {
            seedRaw = seedRaw ?? new Dictionary<Mesh, float[]>();
            seedFace = seedFace ?? new Dictionary<Mesh, float[]>();
            if (UiJob.BusyReason is string busy)
            {
                // The strip is taken (a GPU bake failed while another job ran): the bake waits for it, never holding
                // the editor, and starts once it is free; CancelGpuJob (refresh, closing, a new bake) drops it.
                UvtLog.Info("[Vertex AO] The CPU bake waits: " + busy);
                CancelQueuedCpu();
                queuedCpuBatches = batches;
                queuedCpu = () =>
                {
                    if (UiJob.BusyReason != null) return;
                    EditorApplication.update -= queuedCpu;
                    queuedCpu = null;
                    queuedCpuBatches = null;
                    StartCpuJob(batches, settings, entries, seedRaw, seedFace);
                };
                EditorApplication.update += queuedCpu;
                return;
            }
            StartCpuJob(batches, settings, entries, seedRaw, seedFace);
        }

        // A CPU bake waiting for the strip, and the batches it holds.
        EditorApplication.CallbackFunction queuedCpu;
        List<LodBakeBatch> queuedCpuBatches;

        void CancelQueuedCpu()
        {
            if (queuedCpu != null) EditorApplication.update -= queuedCpu;
            queuedCpu = null;
            if (queuedCpuBatches != null)
                foreach (var batch in queuedCpuBatches)
                    DisposeBatchTemporaryMeshes(batch);
            queuedCpuBatches = null;
        }

        static void LogCpuBatch(LodBakeBatch batch) => UvtLog.Info(
            $"[Vertex AO] CPU bake for {batch.Label} — targets={batch.targetMeshes.Count}, nearby={batch.renderableOccluderCount}, collision={batch.colliderOccluderCount}" +
            (batch.usedSidecarCollisionFallback ? ", sidecar collision fallback." : "."));

        /// <summary>
        /// The CPU bake as a job, so the editor stays live: a batch at a time, its meshes read on the main thread (the
        /// batch's temporary occluder meshes are let go once read), its rays and face-area correction on a worker, then
        /// its geometry and tree dropped before the next batch reads: only the answers stay. The result is taken on the
        /// main thread. Cancel in the strip stops it; a cancelled bake leaves the earlier result.
        /// </summary>
        void StartCpuJob(List<LodBakeBatch> batches, VertexAOSettings settings, List<MeshEntry> entries,
            Dictionary<Mesh, float[]> seedRaw, Dictionary<Mesh, float[]> seedFace)
        {
            var reads = new VertexAOBaker.CpuBake[batches.Count];
            UiJob job = null;
            job = new UiJob("Vertex AO (CPU)");
            for (int i = 0; i < batches.Count; i++)
            {
                int index = i;
                var batch = batches[i];
                string which = batches.Count > 1 ? $" ({batch.Label}, {i + 1}/{batches.Count})" : "";
                job.InSlices("Reading meshes" + which, () => ReadCpuBatch(batch, settings, reads, index))
                    .OnWorker("Baking" + which, worker =>
                    {
                        var read = reads[index];
                        if (read == null) return;
                        try
                        {
                            if (!read.Bake(() => worker.Cancelled,
                                    (vertices, total) => worker.Report(total > 0 ? (float)vertices / total : -1f, "rays")))
                                worker.ThrowIfCancelled();
                            if (!read.Correct(() => worker.Cancelled))
                                worker.ThrowIfCancelled();
                        }
                        finally
                        {
                            // One batch's geometry and tree at a time, also when cancelled or failed: the worker that
                            // built the tree frees it, after its last query (never the job's end, which may come first).
                            read.Release();
                        }
                    });
            }
            job.InSlices("Taking the result", () => TakeCpuResult(reads, seedRaw, seedFace, () => ReferenceEquals(cpuJob, job)))
                .Then((outcome, error) =>
                {
                    foreach (var batch in batches)
                        DisposeBatchTemporaryMeshes(batch);
                    if (!ReferenceEquals(cpuJob, job)) return;
                    cpuJob = null;
                    if (outcome == UiJobOutcome.Done)
                    {
                        bakedRawAO = seedRaw;
                        bakedFaceAreaAO = seedFace;
                        FinalizeBake(entries);
                        return;
                    }
                    bakeStopwatch = null;
                    pendingAoOrigin = null;
                    if (outcome == UiJobOutcome.Cancelled)
                    {
                        UvtLog.Info("[Vertex AO] CPU bake cancelled.");
                        bakeOutcome = (UiState.Skipped, CancelledText);
                    }
                    else bakeOutcome = Refused("The bake failed: " + (error?.Message ?? "the Console says why."), UiState.Error);
                    if (shown) ActivatePreview();
                    Repaint();
                });
            cpuJob = job;
            if (Run(job)) return;
            // Nothing could start it (another job took the strip meanwhile): the meshes read for it are let go.
            cpuJob = null;
            foreach (var batch in batches)
                DisposeBatchTemporaryMeshes(batch);
            pendingAoOrigin = null;
            bakeOutcome = Refused(UiJob.BusyReason ?? "The bake could not start.");
            OwnWorkCutShort();
        }

        /// <summary>The baked answers moved into the seed maps, a batch a step.</summary>
        static IEnumerator<float> TakeCpuResult(VertexAOBaker.CpuBake[] reads, Dictionary<Mesh, float[]> seedRaw,
            Dictionary<Mesh, float[]> seedFace, Func<bool> current)
        {
            for (int i = 0; i < reads.Length; i++)
            {
                if (!current()) yield break;
                var read = reads[i];
                if (read == null) continue;
                foreach (var kvp in read.Raw()) seedRaw[kvp.Key] = kvp.Value;
                foreach (var kvp in read.Face()) seedFace[kvp.Key] = kvp.Value;
                yield return (i + 1f) / reads.Length;
            }
        }

        static IEnumerator<float> ReadCpuBatch(LodBakeBatch batch, VertexAOSettings settings, VertexAOBaker.CpuBake[] reads, int index)
        {
            LogCpuBatch(batch);
            try
            {
                var reading = VertexAOBaker.CpuBake.Reading(batch.targetMeshes, batch.occluderMeshes, SettingsFor(batch, settings), out var bake);
                while (reading.MoveNext()) yield return reading.Current;
                reads[index] = bake;
            }
            finally { DisposeBatchTemporaryMeshes(batch); }
        }

        void FinalizeBake(List<MeshEntry> entries)
        {
            bakeStopwatch?.Stop();
            bakeTimeSeconds = bakeStopwatch != null ? (float)bakeStopwatch.Elapsed.TotalSeconds : 0f;
            bakeStopwatch = null;

            CountBakedVertices();
            PrintBakedMeshes();
            aoOrigin = pendingAoOrigin ?? new AoOrigin { settings = TraceSettings };
            pendingAoOrigin = null;
            // One mesh baked again: the others are as saved as they were.
            var baked = new HashSet<Mesh>(entries.SelectMany(ResultMeshesOf));
            // A mesh left out of this bake has no result any more: nothing of it waits for a save.
            aoUnsaved.IntersectWith(bakedRawAO.Keys);
            MarkUnsaved(bakedRawAO.Keys.Where(baked.Contains));
            aoPreviewOn = true;
            bakeOutcome = applyOutcome = null;

            ApplyBlurInternal();

            int lodCount = entries.Select(e => e.lodIndex).Distinct().Count();
            string bakeTypeName = bakeTypeIndex == 0 ? "AO" : "Thickness";
            UvtLog.Info(
                $"[Vertex AO] Baked {bakeTypeName} for {bakedVertexCount} vertices across {lodCount} LOD(s) in {bakeTimeSeconds:F1}s " +
                $"(targets={lastTargetMeshCount}, nearby={lastRenderableOccluderCount}, collision={lastColliderOccluderCount}" +
                (lastUsedSidecarCollisionFallback ? ", sidecar collision fallback)." : ")."));

            // Behind another tab the result waits: the model is repainted with it when the tab is shown again.
            if (shown) ActivatePreview();
            Repaint();
        }

        void LoadFromMesh()
        {
            bakeOutcome = applyOutcome = null;
            var entries = ActiveEntries()
                .Where(e => e.include && e.renderer != null)
                .ToList();

            if (entries.Count == 0)
            {
                bakeOutcome = Refused("Nothing to read: every mesh is left out. To take one, " + TickWords);
                Repaint();
                return;
            }

            // The meshes in the scene are the preview's clones until it is taken off.
            RestorePreview();
            var channel = TargetChannel;
            var values = new Dictionary<Mesh, float[]>();

            foreach (var e in entries)
            {
                Mesh mesh = e.originalMesh ?? e.fbxMesh;
                if (ctx != null && ctx.StandaloneMesh &&
                    e.renderer != null &&
                    VertexAOOccluders.TryGetRendererMesh(e.renderer, out var currentMesh) &&
                    currentMesh != null)
                {
                    mesh = currentMesh;
                }
                if (mesh == null) continue;

                var ao = VertexChannels.Read(mesh, channel);
                if (ao == null) continue;

                values[mesh] = ao;
            }

            // Nothing there: the result already here stays.
            if (values.Count == 0)
            {
                bakeOutcome = Refused($"Nothing is stored in {TargetChannelName} of these meshes. Choose the Target the values were saved into, or bake.");
                ActivatePreview();
                Repaint();
                return;
            }

            ClearResults();
            bakedRawAO = values;
            CountBakedVertices();
            PrintBakedMeshes();
            aoOrigin = new AoOrigin { readFrom = TargetChannelName };
            aoPreviewOn = true;
            lastTargetMeshCount = bakedRawAO.Count;
            lastRenderableOccluderCount = 0;
            lastColliderOccluderCount = 0;
            lastUsedSidecarCollisionFallback = false;
            bakeTimeSeconds = 0;
            ApplyBlurInternal();
            ActivatePreview();
            Repaint();
            UvtLog.Info($"[Vertex AO] Loaded {bakedVertexCount} vertices from {TargetChannelName}");
        }

        void ApplyBlur()
        {
            if (bakedRawAO == null) return;
            // Reset to raw, then apply blur
            bakedFinalAO = new Dictionary<Mesh, float[]>();
            foreach (var kvp in bakedRawAO)
                bakedFinalAO[kvp.Key] = (float[])kvp.Value.Clone();
            ApplyBlurInternal();
            if (previewActive)
            {
                // Re-create preview with updated blur results
                RestoreAoPreview();
                ActivatePreview();
            }
            Repaint();
        }

        void ApplyBlurInternal()
        {
            if (bakedRawAO == null) return;

            // Start from raw or face-area-blended base
            bakedFinalAO = new Dictionary<Mesh, float[]>();
            foreach (var mesh in bakedRawAO.Keys)
            {
                float[] faa = null;
                if (faceAreaStrength > 0f && bakedFaceAreaAO != null) bakedFaceAreaAO.TryGetValue(mesh, out faa);
                bakedFinalAO[mesh] = VertexChannels.Blend(bakedRawAO[mesh], faa, faceAreaStrength);
            }

            // 1. Topology blur
            if (topoBlurIter > 0)
            {
                foreach (var mesh in bakedFinalAO.Keys.ToList())
                {
                    var uv0List = new List<Vector2>();
                    mesh.GetUVs(0, uv0List);
                    var uv0Arr = uv0List.Count == mesh.vertexCount ? uv0List.ToArray() : null;

                    bakedFinalAO[mesh] = VertexAOBaker.BlurAO(
                        bakedFinalAO[mesh], mesh.triangles, mesh.vertexCount,
                        topoBlurIter, topoBlurStr,
                        mesh.vertices, mesh.normals, uv0Arr,
                        topoCrossHardEdges, topoCrossUvSeams);
                }
            }

            // 2. 3D Spatial blur (stacks on top of topology blur), over the vertices at their size in the scene: the
            // radius is in metres on a scaled object too.
            if (spatialBlurIter > 0)
            {
                var scales = SceneScales();
                foreach (var mesh in bakedFinalAO.Keys.ToList())
                {
                    var positions = mesh.vertices;
                    if (scales.TryGetValue(mesh, out var scale) && scale != Vector3.one)
                        for (int i = 0; i < positions.Length; i++) positions[i] = Vector3.Scale(positions[i], scale);
                    bakedFinalAO[mesh] = VertexAOBaker.BlurAO3D(
                        bakedFinalAO[mesh], positions,
                        spatialBlurIter, spatialBlurStr, spatialBlurRadius);
                }
            }

            // 3. Brightness / Contrast
            if (ppBrightness != 0f || ppContrast != 1f)
                foreach (var ao in bakedFinalAO.Values)
                    VertexChannels.Levels(ao, ppBrightness, ppContrast);

            // 4. The lower LODs take LOD0's values.
            if (matchLods && !hierarchyMode) MatchAoLods();
        }

        // How large each mesh stands in the scene: the scale of the first object that shows it.
        Dictionary<Mesh, Vector3> SceneScales()
        {
            var scales = new Dictionary<Mesh, Vector3>();
            foreach (var e in ActiveEntries())
            {
                if (e == null || e.renderer == null) continue;
                foreach (var mesh in new[] { e.originalMesh, e.fbxMesh, e.repackedMesh, e.transferredMesh })
                    if (mesh != null && !scales.ContainsKey(mesh)) scales[mesh] = e.renderer.transform.lossyScale;
            }
            return scales;
        }

        // Each lower LOD's AO becomes LOD0's at the nearest point of LOD0's surface. The map is made once per bake.
        void MatchAoLods()
        {
            if (aoLodMapFor != bakedRawAO || aoLodMap == null)
            {
                aoLodMapFor = bakedRawAO;
                aoLodMeshes = new List<Mesh>();
                aoLodMap = null;
                var entries = ActiveEntries();
                var owners = new List<MeshEntry>();
                foreach (var mesh in bakedRawAO.Keys)
                {
                    var owner = entries.FirstOrDefault(e => e != null && e.renderer != null &&
                        (e.originalMesh == mesh || e.fbxMesh == mesh || e.repackedMesh == mesh || e.transferredMesh == mesh));
                    if (owner == null) continue;
                    aoLodMeshes.Add(mesh);
                    owners.Add(owner);
                }
                var root = LayerModelRoot(owners);
                var worldToModel = root != null ? root.worldToLocalMatrix : Matrix4x4.identity;
                var read = new List<VertexPaintMesh>();
                for (int i = 0; i < aoLodMeshes.Count; i++)
                    read.Add(VertexPaintMesh.Read(aoLodMeshes[i], worldToModel * owners[i].renderer.transform.localToWorldMatrix,
                        owners[i].lodIndex, i));
                aoLodMap = VertexLodMatch.Map(read);
            }
            if (aoLodMap == null) return;
            var values = aoLodMeshes.Select(m => bakedFinalAO.TryGetValue(m, out var v) ? v : null).ToArray();
            VertexLodMatch.Apply(aoLodMap, values);
        }

        // ── Apply ──

        void ApplyToMesh()
        {
            if (bakedFinalAO == null) return;
            RestorePreview();

            var channel = TargetChannel;
            LastAppliedTargetChannel = channel;
            var appliedMeshes = new HashSet<Mesh>();
            var inScene = new List<Mesh>();
            int results = 0, inFbx = 0;
            var selectedRenderer = Selection.activeGameObject != null
                ? Selection.activeGameObject.GetComponentInParent<Renderer>()
                : null;
            foreach (var kvp in bakedFinalAO)
            {
                Mesh seedMesh = kvp.Key;
                var ao = kvp.Value;
                if (seedMesh == null || ao == null) continue;

                // AO bake runs on original working meshes, but FBX export can use
                // repacked/transferred variants. Mirror AO into all mesh variants
                // of the same entry so overwrite export persists the selected channel.
                var targetMeshes = new List<Mesh> { seedMesh };
                MeshEntry owner = ActiveEntries().FirstOrDefault(e =>
                    e.originalMesh == seedMesh ||
                    e.fbxMesh == seedMesh ||
                    e.repackedMesh == seedMesh ||
                    e.transferredMesh == seedMesh);
                if (owner != null)
                {
                    if (owner.originalMesh != null) targetMeshes.Add(owner.originalMesh);
                    if (owner.repackedMesh != null) targetMeshes.Add(owner.repackedMesh);
                    if (owner.transferredMesh != null) targetMeshes.Add(owner.transferredMesh);
                    if (owner.fbxMesh != null) targetMeshes.Add(owner.fbxMesh);
                }

                if (applySelectedRendererOnly)
                {
                    if (selectedRenderer == null)
                        continue;
                    if (owner == null || owner.renderer != selectedRenderer)
                        continue;
                }
                results++;
                // A mesh of the scene has no other place to be saved in than the scene.
                if (targetMeshes.Any(m => m != null && SidecarStore.IsFbxPath(AssetDatabase.GetAssetPath(m)))) inFbx++;
                else inScene.Add(seedMesh);
                foreach (var mesh in targetMeshes)
                {
                    if (mesh == null) continue;
                    if (!appliedMeshes.Add(mesh)) continue;
                    if (mesh.vertexCount != ao.Length) continue;

                    if (applySelectedRendererOnly && applySelectedSubmeshOnly)
                    {
                        if (!VertexChannels.WriteSubmesh(mesh, ao, channel, selectedSubmeshIndex, "Write AO Channel"))
                        {
                            UvtLog.Warn($"[Vertex AO] Submesh index {selectedSubmeshIndex} is out of range for mesh '{mesh.name}'.");
                            continue;
                        }
                    }
                    else
                    {
                        VertexChannels.Write(mesh, ao, channel, "Write AO Channel");
                    }
                    EditorUtility.SetDirty(mesh);
                }
            }

            UvtLog.Info($"[Vertex AO] Applied to {appliedMeshes.Count} mesh(es) → {TargetChannelName}");
            if (results == 0)
            {
                applyOutcome = Refused("Nothing applied: 'Selected Object Only' is on, and the selected object has no result.");
                Repaint();
                return;
            }
            // Applied to be seen under the model's own materials.
            aoPreviewOn = false;
            applyOutcome = AppliedOutcome(results, inFbx);
            if (!(applySelectedRendererOnly && applySelectedSubmeshOnly)) TakeAsSaved(inScene);
            Repaint();
        }

        /// <summary>What an Apply says under its button: how many meshes took the result, and that the file did not.</summary>
        internal static (UiState state, string text) AppliedOutcome(int meshes, int inFbx) => inFbx > 0
            ? (UiState.Warning, $"Applied to {Meshes(meshes)}. Not in the FBX yet: click Overwrite FBX.")
            : (UiState.Ok, $"Applied to {Meshes(meshes)}. They come from no FBX file: save the scene to keep it.");

        static int GetRendererSubmeshCount(Renderer renderer)
        {
            if (renderer == null) return 0;
            if (renderer is SkinnedMeshRenderer smr && smr.sharedMesh != null)
                return smr.sharedMesh.subMeshCount;
            var mf = renderer.GetComponent<MeshFilter>();
            if (mf != null && mf.sharedMesh != null)
                return mf.sharedMesh.subMeshCount;
            return 0;
        }

        // ── Preview ──

        void ActivatePreview()
        {
            // The Layers preview owns the model while Layers is chosen, and a texture is shown in the canvas; AO's comes
            // back on a switch to AO.
            if (bakedFinalAO == null || previewActive || !aoPreviewOn || bakeKind != BakeKind.AO) return;
            PreviewMaterial();
            ActivateAoPreview();
        }

        // A preview went on the model or off it: the Scene view and the window's own canvas both show the model as it stands.
        void RepaintViews()
        {
            SceneView.RepaintAll();
            Repaint();
        }

        // The unlit material the previews show vertex colours with, made once.
        Material PreviewMaterial()
        {
            if (previewMaterial == null)
            {
                var sh = Shader.Find("Hidden/Internal-Colored");
                previewMaterial = new Material(sh)
                {
                    hideFlags = HideFlags.HideAndDontSave
                };
                previewMaterial.SetInt("_SrcBlend", (int)BlendMode.One);
                previewMaterial.SetInt("_DstBlend", (int)BlendMode.Zero);
                previewMaterial.SetInt("_Cull", (int)CullMode.Back);
                previewMaterial.SetInt("_ZWrite", 1);
            }
            return previewMaterial;
        }

        void ActivateAoPreview()
        {
            var previewedMeshFilters = new HashSet<MeshFilter>();
            foreach (var e in ActiveEntries())
            {
                if (!e.include || e.renderer == null) continue;
                var mf = e.meshFilter;
                if (mf == null) continue;
                Mesh mesh = e.originalMesh ?? e.fbxMesh;
                // A mesh changed since the bake is not painted with values of another vertex count.
                if (mesh == null || !bakedFinalAO.TryGetValue(mesh, out var values) || values.Length != mesh.vertexCount) continue;

                var mr = e.renderer as MeshRenderer;
                if (mr == null || !previewedMeshFilters.Add(mf)) continue;

                // Backup
                previewBackups.Add((mf, mf.sharedMesh, mr.sharedMaterials));

                // Clone mesh with AO in vertex colors
                var readable = MeshAccess.Readable(mesh, out bool isCopy);
                var clone = isCopy ? readable : UnityEngine.Object.Instantiate(mesh);
                previewMeshes.Add(clone);
                aoPreviewOwnMeshes[clone] = mf.sharedMesh;
                clone.hideFlags = HideFlags.HideAndDontSave;
                clone.colors32 = VertexChannels.Greyscale(values);
                mf.sharedMesh = clone;

                var mats = new Material[mr.sharedMaterials.Length];
                for (int i = 0; i < mats.Length; i++)
                    mats[i] = previewMaterial;
                mr.sharedMaterials = mats;
            }

            // Nothing of the result is on the model shown: there is no preview to take off.
            if (previewBackups.Count == 0) return;
            previewActive = true;
            PreviewMeshSwaps.Register(aoPreviewOwner, RestoreAoPreviewFor, CollectAoMaterialLayers);
            RepaintViews();
        }

        // While its clones stand in the MeshFilters the AO preview is listed in PreviewMeshSwaps, under a key of its own
        // beside the colour layers': a scene or prefab save, a scene closing, play mode and the hub's rebuild after Undo
        // put the model's own meshes and materials back first, so nothing of the preview is saved or read as the model's.
        readonly object aoPreviewOwner = new object();
        // The model's own mesh under each clone (ModelMeshOf).
        readonly Dictionary<Mesh, Mesh> aoPreviewOwnMeshes = new Dictionary<Mesh, Mesh>();

        // The authored slots under the preview material, so a material inspection reads them, not the preview.
        void CollectAoMaterialLayers(Renderer renderer, List<PreviewSafetyGuard.MaterialLayer> layers)
        {
            foreach (var (filter, _, materials) in previewBackups)
                if (filter != null && filter.GetComponent<MeshRenderer>() == renderer)
                    layers.Add(new PreviewSafetyGuard.MaterialLayer(previewMaterial, materials));
        }

        // showAgain: a save or play mode puts the preview back afterwards, after the save's own delayed steps, as the
        // colour layers' does (ShowLayerPreviewAfterSave); another preview taking the model does not.
        void RestoreAoPreviewFor(bool showAgain)
        {
            RestoreAoPreview();
            if (showAgain) UiLater.Run(ShowAoPreviewAfterSave);
        }

        void ShowAoPreviewAfterSave() => UiLater.Run(ShowKeptAoPreview);

        void ShowKeptAoPreview()
        {
            if (shown && !BakeInFlight) ActivatePreview();
        }

        internal void RestorePreview()
        {
            RestoreLayerPreview();
            RestoreAoPreview();
        }

        void RestoreAoPreview()
        {
            if (!previewActive && previewBackups.Count == 0 && previewMeshes.Count == 0) return;
            foreach (var (mf, originalMesh, originalMats) in previewBackups)
            {
                if (mf == null) continue;
                mf.sharedMesh = originalMesh;
                // A material assigned over the preview meanwhile stays.
                var mr = mf.GetComponent<MeshRenderer>();
                if (mr != null) mr.sharedMaterials = PreviewSafetyGuard.MaterialsForWrite(mr, originalMats, previewMaterial);
            }
            previewBackups.Clear();
            foreach (var mesh in previewMeshes)
                if (mesh != null) UnityEngine.Object.DestroyImmediate(mesh);
            previewMeshes.Clear();
            aoPreviewOwnMeshes.Clear();
            previewActive = false;
            PreviewMeshSwaps.Unregister(aoPreviewOwner);
            RepaintViews();
        }

    }
}
