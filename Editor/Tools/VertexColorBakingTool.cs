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
    internal sealed partial class VertexColorBakingTool : MeshLabTab, IUvToolAssetLifecycle, IUvTool3D, IUvToolUvContent, IUvToolFbxExport
    {
        UvToolContext ctx;
        UvCanvasView canvas;
        // The tab is the one shown. A bake goes on while it is not; the preview on the model is drawn only while it is.
        bool shown;

        public override string ToolName  => "Baking";
        public override string ToolId    => "vertex_color_baking";
        public override int    ToolOrder => 50;

        // ── Settings ──
        static readonly int[] sampleCounts    = { 64, 128, 256, 512 };
        static readonly string[] sampleLabels = { "64", "128", "256", "512" };
        static readonly int[] resolutions     = { 256, 512, 1024 };
        static readonly string[] resLabels    = { "256", "512", "1024" };
        static readonly string[] channelTypeNames = { "Vertex Color", "UV0", "UV1", "UV2", "UV3", "UV4" };
        static readonly string[] colorCompNames  = { "R", "G", "B", "A", "RGB" };
        static readonly string[] uvCompNames     = { "X", "Y" };
        static readonly string[] occluderModeLabels = { "Self Only", "Same Root + Nearby" };

        int channelType = MeshLabProjectSettings.Instance.aoChannelType;
        int channelComp = MeshLabProjectSettings.Instance.aoChannelComp;

        int sampleCountIndex = 2;   // 256
        int resolutionIndex  = 1;   // 512
        float maxRadius      = 10f;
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
        float spatialBlurRadius = 0.1f;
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
        int   bakeMode = 0; // 0=GPU, 1=CPU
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

        // ── Hierarchy mode (no LODGroup, all descendant MeshRenderers as one batch) ──
        bool hierarchyMode;
        GameObject hierarchyRoot;
        List<MeshEntry> hierarchyEntries = new List<MeshEntry>();
        GameObject lastHierarchySelection;
        bool lastHierarchyMode;
        bool hierarchyEntriesBuilt;
        bool hierarchyEntriesFoldout = true;
        Vector2 hierarchyEntriesScroll;
        bool fbxOverwriteFoldout = true;
        Vector2 fbxOverwriteScroll;
        Dictionary<string, bool> fbxOverwriteMap = new Dictionary<string, bool>();
        int listVisibleRows = 8;

        // ── Results ──
        Dictionary<Mesh, float[]> bakedRawAO;       // raw vertex AO (no face-area fix)
        Dictionary<Mesh, float[]> bakedFaceAreaAO;  // face-area corrected AO
        Dictionary<Mesh, float[]> bakedFinalAO;     // after blend + blur + brightness/contrast

        // The Prefab Variants the last Bake & Export All saved, offered for the scene instances of their source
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

        /// <summary>
        /// Where a batch's targets reach for occluders: each target its own bounds and radius (its bounds radius times
        /// the Occluder Radius, never past the rays' Max Radius, which nothing farther can be hit within).
        /// </summary>
        internal sealed class OccluderReach
        {
            readonly List<Bounds> bounds = new List<Bounds>();
            readonly List<Vector3> anchors = new List<Vector3>();
            readonly List<float> radii = new List<float>();
            Bounds all;
            float widest;

            internal int Count => bounds.Count;

            internal void Add(Bounds targetBounds, Vector3 anchor, float radius)
            {
                if (bounds.Count == 0) all = targetBounds;
                else all.Encapsulate(targetBounds);
                bounds.Add(targetBounds);
                anchors.Add(anchor);
                radii.Add(radius);
                widest = Mathf.Max(widest, radius);
            }

            /// <summary>A reach of one box: what reaches within <paramref name="radius"/> of it.</summary>
            internal static OccluderReach Around(Bounds targetBounds, float radius)
            {
                var reach = new OccluderReach();
                reach.Add(targetBounds, targetBounds.center, radius);
                return reach;
            }

            /// <summary>Whether a candidate with these world bounds and anchor is within some target's radius.</summary>
            internal bool Reaches(Bounds candidate, Vector3 candidateAnchor)
            {
                if (bounds.Count == 0) return false;
                // The anchors lie inside their bounds: past the widest radius from all the targets nothing reaches.
                if (MeshGeometry.BoundsDistance(all, candidate) > widest) return false;
                for (int i = 0; i < bounds.Count; i++)
                {
                    if (MeshGeometry.BoundsDistance(bounds[i], candidate) <= radii[i]) return true;
                    if ((anchors[i] - candidateAnchor).sqrMagnitude <= radii[i] * radii[i]) return true;
                }
                return false;
            }

            /// <summary>The distance from the nearest target's bounds to the candidate's.</summary>
            internal float Distance(Bounds candidate)
            {
                float nearest = float.PositiveInfinity;
                for (int i = 0; i < bounds.Count; i++)
                    nearest = Mathf.Min(nearest, MeshGeometry.BoundsDistance(bounds[i], candidate));
                return nearest;
            }
        }

        /// <summary>
        /// How far a target with these bounds reaches for occluders: its bounds radius times the Occluder Radius (any
        /// distance in Self Only, where only the other baked meshes occlude), and never past Max Radius, the rays' length.
        /// </summary>
        static float OccluderReachOf(Bounds targetBounds, VertexAOSettings settings)
        {
            float radius = settings.occluderMode == VertexAOOccluderMode.SelfOnly
                ? float.PositiveInfinity
                : Mathf.Max(targetBounds.extents.magnitude * settings.occluderRadiusMultiplier, 0.01f);
            if (settings.maxRadius > 0f)
                radius = Mathf.Min(radius, settings.maxRadius * 1.01f + 0.01f);
            return radius;
        }

        static VertexAOSettings SettingsFor(LodBakeBatch batch, VertexAOSettings settings)
            => batch == null || settings == null || float.IsNaN(batch.groundBaseY) ? settings : settings.OnGround(batch.groundBaseY);

        protected override void OnActivated()
        {
            ctx = Context;
            canvas = Canvas;
            shown = true;
            textureAo.Activate(Repaint);
            textureLight.Activate(Repaint);
            EditorApplication.hierarchyChanged += OnEditorHierarchyChanged;
            SelectionChanges(ScheduleHierarchyRefresh, true);
            // The hierarchy was not watched while another tab was shown, and a bake that ended meanwhile has its result waiting.
            hierarchyEntriesBuilt = false;
            ScheduleHierarchyRefresh();
            if (!BakeInFlight) ActivatePreview();
            if (bakeKind == BakeKind.Layers) RequestLayers();
        }

        public void BeforeAssetWrite() => RestorePreview();
        public void AfterAssetWrite() => OnRefresh();

        /// <summary>
        /// The tab is left. What showing it needs is given back: the preview on the model, the hierarchy watch.
        /// A bake in flight goes on behind the tab shown, and its result is there on return; without one the
        /// tab is cleared as before.
        /// </summary>
        protected override void OnDeactivating()
        {
            shown = false;
            textureAo.Deactivate();
            textureLight.Deactivate();
            EditorApplication.hierarchyChanged -= OnEditorHierarchyChanged;
            SelectionChanges(ScheduleHierarchyRefresh, false);
            RestorePreview();
            if (previewMaterial != null) UnityEngine.Object.DestroyImmediate(previewMaterial);
            previewMaterial = null;
            if (BakeInFlight) return;
            Forget();
        }

        // ── Work behind another tab ──

        bool BakeInFlight => activeGpuJob != null || pendingLodBatches != null || cpuJob != null;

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
                UvtLog.Info("[Vertex AO] GPU bake cancelled.");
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
            textureAo.Clear();
            textureLight.Clear();
            RestorePreview();
            Forget();
        }

        void Forget()
        {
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

        public override void OnRefresh()
        {
            ForgetLayers();
            textureAo.Clear();
            textureLight.Clear();
            CancelGpuJob();
            RestorePreview();
            ClearResults();
        }

        // Rebuild hierarchy entries only when selection / mode / root contents
        // actually changed. OnGUI fires multiple times per frame, so
        // unconditional refresh would churn GC on larger hierarchies.
        // The hierarchyChanged event flips hierarchyEntriesBuilt to false on
        // any scene mutation (add/remove/reparent/rename) — repaint rebuilds
        // the list on the next tick, picking up the change automatically.
        void RefreshHierarchyEntriesIfNeeded()
        {
            var sel = Selection.activeGameObject;
            if (hierarchyEntriesBuilt &&
                hierarchyMode == lastHierarchyMode &&
                sel == lastHierarchySelection)
                return;

            // Row-click sets Selection to a descendant so the canvas shows
            // that mesh's UV — keep the original root and mesh list intact.
            if (hierarchyEntriesBuilt &&
                hierarchyMode == lastHierarchyMode &&
                hierarchyRoot != null &&
                sel != null &&
                (sel == hierarchyRoot || sel.transform.IsChildOf(hierarchyRoot.transform)))
            {
                lastHierarchySelection = sel;
                return;
            }

            RefreshHierarchyEntries();
            lastHierarchySelection = sel;
            lastHierarchyMode = hierarchyMode;
            hierarchyEntriesBuilt = true;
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
            // While the preview is on, the MeshFilters hold its clones: the list waits for the model's own meshes.
            if (!shown || !hierarchyMode || previewActive) return;
            bool layerPreview = HideLayerPreviewForRefresh();
            RefreshHierarchyEntriesIfNeeded();
            ShowLayerPreviewAfterRefresh(layerPreview);
            Repaint();
        }

        static void SelectionChanges(Action handler, bool on)
        {
            Selection.selectionChanged -= handler;
            if (on) Selection.selectionChanged += handler;
        }

        // Rebuild hierarchy entries from the current selection. Only active
        // MeshRenderer descendants are collected; collision nodes are skipped.
        // AO application writes only to the configured vertex channel — no
        // other mesh data is touched.
        void RefreshHierarchyEntries()
        {
            // Snapshot user include toggles so selection changes don't reset
            // checkboxes the user already configured in the mesh list.
            var prevInclude = new Dictionary<int, bool>();
            foreach (var e in hierarchyEntries)
                if (e?.renderer != null)
                    prevInclude[e.renderer.GetInstanceID()] = e.include;

            hierarchyEntries.Clear();
            hierarchyRoot = Selection.activeGameObject;
            if (hierarchyRoot == null)
                return;

            var renderers = hierarchyRoot.GetComponentsInChildren<MeshRenderer>(true);
            foreach (var r in renderers)
            {
                if (r == null || !r.enabled || !r.gameObject.activeInHierarchy)
                    continue;
                if (MeshHygieneUtility.IsCollisionNodeName(r.name))
                    continue;
                var mf = r.GetComponent<MeshFilter>();
                if (mf == null || mf.sharedMesh == null)
                    continue;
                // Skip empty meshes — they can't participate in AO bake and
                // would trip GPU compute buffer creation (count must be > 0).
                if (mf.sharedMesh.vertexCount == 0)
                    continue;

                var entry = new MeshEntry
                {
                    lodIndex = 0,
                    renderer = r,
                    meshFilter = mf,
                    originalMesh = mf.sharedMesh,
                    fbxMesh = mf.sharedMesh,
                    meshGroupKey = UvToolContext.ExtractGroupKey(r.name)
                };
                if (prevInclude.TryGetValue(r.GetInstanceID(), out var prev))
                    entry.include = prev;
                hierarchyEntries.Add(entry);
            }
            // fbxOverwriteMap is resynced each paint inside DrawFbxOverwritePicker;
            // no separate sync here.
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
            if (!UiSection.Fold("VertexColors.Meshes", "Meshes", true, $"{included} / {hierarchyEntries.Count} included")) return;

            using (new EditorGUILayout.HorizontalScope())
            {
                if (UiActions.Row("All", "Include every mesh.", UiTheme.RowButtonWidth))
                    foreach (var e in hierarchyEntries) e.include = true;
                if (UiActions.Row("None", "Leave every mesh out.", UiTheme.RowButtonWidth))
                    foreach (var e in hierarchyEntries) e.include = false;
                if (UiActions.Row("Invert", "Include the meshes left out and leave out the included ones.", UiTheme.RowButtonWidth))
                    foreach (var e in hierarchyEntries) e.include = !e.include;
                GUILayout.FlexibleSpace();
            }
            listVisibleRows = UiFields.IntSlider("Rows", "Rows shown before the list scrolls: the Meshes and Overwrite FBX lists.",
                listVisibleRows, 3, 30);

            float listHeight = Mathf.Min(hierarchyEntries.Count, listVisibleRows) * UiTheme.RowHeight + UiTheme.RowGap * 2f;
            hierarchyEntriesScroll = EditorGUILayout.BeginScrollView(hierarchyEntriesScroll, false, false,
                GUIStyle.none, GUI.skin.verticalScrollbar, GUI.skin.scrollView, GUILayout.Height(listHeight));
            foreach (var e in hierarchyEntries)
            {
                if (e == null || e.renderer == null) continue;
                string fbxName = e.fbxMesh != null ? System.IO.Path.GetFileName(AssetDatabase.GetAssetPath(e.fbxMesh)) : null;
                string tooltip = string.IsNullOrEmpty(fbxName) ? "Click to select it" : fbxName + "\nClick to select it";
                using (UiList.Row())
                {
                    e.include = EditorGUILayout.Toggle(e.include, GUILayout.Width(UiTheme.RowIconButtonWidth));
                    if (GUILayout.Button(new GUIContent(e.renderer.name, tooltip), EditorStyles.label))
                    {
                        Selection.activeGameObject = e.renderer.gameObject;
                        EditorGUIUtility.PingObject(e.renderer.gameObject);
                    }
                }
            }
            EditorGUILayout.EndScrollView();
        }

        void ClearResults()
        {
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
            bakeStopwatch = null;
        }

        // ── UI ──

        // Hierarchy mode and what the tab bakes: the root's meshes, or the model the context holds.
        // False when nothing that can be baked is selected: the caller draws nothing more.
        bool DrawSelectionGate()
        {
            bool mode = UiFields.Check("Hierarchy Mode",
                "Bake every active MeshRenderer under the selected root as one batch, without a LODGroup. Only the target channel is written.",
                hierarchyMode);
            if (mode != hierarchyMode)
            {
                hierarchyMode = mode;
                ScheduleHierarchyRefresh();
            }

            if (hierarchyMode)
            {
                if (hierarchyRoot == null || hierarchyEntries.Count == 0)
                {
                    UiEmptyState.Draw("No root selected", "Select a GameObject that has active MeshRenderers under it.");
                    return false;
                }
                UiStatus.Note($"Root: {hierarchyRoot.name} ({hierarchyEntries.Count} meshes)");
                DrawHierarchyMeshList();
                return true;
            }

            if (ctx == null || ctx.MeshEntries == null || ctx.MeshEntries.Count == 0)
            {
                UiEmptyState.Draw("No model selected", "Select a LODGroup or a MeshRenderer to bake its vertex colours.");
                return false;
            }
            return true;
        }

        // How the AO is baked: device, channel, rays, the ground and what occludes.
        void DrawBakeSettings()
        {
            bool gpuAvailable = SystemInfo.supportsComputeShaders;
            UiSection.Draw("Bake", () =>
            {
                if (gpuAvailable)
                    bakeMode = UiFields.Popup("Bake Mode", "GPU: depth-map hemisphere sampling in a compute shader, fast.\nCPU: BVH ray tracing on a worker thread, slower, works everywhere.",
                        bakeMode, bakeModeLabels);
                else
                {
                    bakeMode = 1;
                    UiStatus.Line(UiState.Warning, "CPU only: " + SystemInfo.graphicsDeviceType + " has no compute shaders.",
                        "Switch the editor to DX11, DX12, Vulkan or Metal for the GPU bake.");
                }

                using (new EditorGUILayout.HorizontalScope())
                {
                    UiFields.Label("Target", "Channel the AO is stored in. RGB writes the same AO to R, G and B and keeps alpha.");
                    channelType = EditorGUILayout.Popup(channelType, channelTypeNames, GUILayout.Width(UiFields.FieldWidth - UiTheme.RowButtonWidth));
                    var compNames = channelType == 0 ? colorCompNames : uvCompNames;
                    if (channelComp >= compNames.Length) channelComp = 0;
                    channelComp = EditorGUILayout.Popup(channelComp, compNames, GUILayout.Width(UiTheme.RowButtonWidth));
                    GUILayout.FlexibleSpace();
                }

                bakeTypeIndex = UiFields.Popup("Bake Type", "Ambient Occlusion: how exposed each vertex is.\nThickness: how thin the mesh is (inverted normals, for SSS and translucency).",
                    bakeTypeIndex, bakeTypeLabels);
                sampleCountIndex = UiFields.Popup("Sample Count", "Hemisphere directions per vertex. More: smoother AO, slower bake.",
                    sampleCountIndex, sampleLabels);
                if (gpuAvailable && bakeMode == 0)
                    resolutionIndex = UiFields.Popup("Resolution", "Depth map size per direction. Larger: sharper shadow edges. GPU only.",
                        resolutionIndex, resLabels);
                maxRadius = UiFields.Slider("Radius", "Farthest distance that still occludes.", maxRadius, 0.1f, 100f);
                intensity = UiFields.Slider("Intensity", "AO contrast. Above 1: darker shadows; below 1: softer.", intensity, 0.5f, 3.0f);
            });

            UiSection.Gap();
            UiSection.Draw("Rays and occluders", () =>
            {
                if (bakeTypeIndex == 0)
                {
                    groundPlane = UiFields.Check("Ground Plane", "A virtual ground under the model, so its bottom is occluded.", groundPlane);
                    if (groundPlane)
                        groundOffset = Mathf.Max(0, UiFields.Float("Ground Offset", "Distance of the ground below the bottom of the model's bounds.", groundOffset));
                    backfaceCulling = UiFields.Check("Backface Culling", "Ignore hits on the back of triangles: less false occlusion on thin walls.", backfaceCulling);
                }
                cosineWeighted = UiFields.Check("Cosine Weighted", "On: rays near the normal count more (physically correct).\nOff: every direction counts the same (harder shadows).", cosineWeighted);
                binaryHit = UiFields.Check("Binary Hit", "On: any hit occludes fully, whatever its distance: dark corners and crevices stay.\nOff: occlusion falls with distance (1 - t / Radius), softer.", binaryHit);

                if (bakeTypeIndex != 0) return;
                occluderModeIndex = UiFields.Popup("Occluders", "Self Only: only the meshes baked occlude.\nSame Root + Nearby: other meshes of the model's root near them occlude too.",
                    occluderModeIndex, occluderModeLabels);
                if ((VertexAOOccluderMode)occluderModeIndex == VertexAOOccluderMode.SelfOnly) return;
                occluderRadiusMultiplier = UiFields.Slider("Occluder Radius", "Nearby meshes occlude when their bounds are within this multiple of a baked mesh's bounds radius, and never farther than Max Radius, the rays' length. A large selection is baked in parts, each with the occluders near its own meshes.",
                    occluderRadiusMultiplier, 0.25f, 8f);
                includeCollisionOccluders = UiFields.Check("Collision Occludes", "The root's collision meshes occlude too; without live collision objects, the sidecar's.",
                    includeCollisionOccluders);
            });
        }

        static readonly GUIContent[] TargetOptions =
        {
            new GUIContent("Vertices", "Bake into the meshes' vertices: AO into a vertex channel, colours from a stack of layers."),
            new GUIContent("Textures", "Bake into a texture in the target's UVs."),
        };

        static readonly GUIContent[] VertexKindOptions =
        {
            new GUIContent("AO", "Ambient occlusion or thickness into a vertex channel."),
            new GUIContent("Colours", "Vertex colours from a stack of layers: one solid colour, gradients, noise, palettes per piece, masks, blends. Variants are saved as FBX files of their own."),
        };

        static readonly GUIContent[] TextureKindOptions =
        {
            new GUIContent("AO", "Ambient occlusion from a source model into a texture in the target's UVs."),
            new GUIContent("Lighting", "The model as the scene lights it (its albedo under the lights with ray shadows, lightmaps, ambient and reflection probes) into a colour texture in the target's UVs."),
        };

        public override void OnDrawSidebar()
        {
            UiSection.Gap();
            DrawBakeKindSelector();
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
            {
                var targets = ActiveEntries().Where(e => e.include && e.originalMesh && e.renderer &&
                    (hierarchyMode || e.lodIndex == ctx.PreviewLod)).ToList();
                TexturePanel.Draw(targets, ResolveOccluderRoot(targets));
            }
        }

        public bool GetUvContent(List<MeshEntry> entries)
            => OnTextures && TexturePanel.GetUvContent(entries);
        public bool Get3DContent(List<MeshViewport3D.Item> items)
            => OnTextures && TexturePanel.Get3DContent(items);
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
            if (kind == BakeKind.TextureAO || kind == BakeKind.TextureLighting) textureKind = kind;
            else vertexKind = kind;
            if (bakeKind != BakeKind.AO && previewActive)
                RestorePreview();
            if (bakeKind != BakeKind.Layers) RestoreLayerPreview();
            else RequestLayers();
            if (bakeKind == BakeKind.AO && !BakeInFlight) ActivatePreview();
            Repaint();
        }

        void ExecuteBakeAndExportVariants(List<VariantExportPipeline.Variant> toExport)
        {
            if (toExport.Count == 0)
            {
                UvtLog.Warn("[Vertex Colors] No variants to export.");
                return;
            }
            // Copies: the job reads them over several frames, and an Include box changed meanwhile must not
            // change the variants still to come.
            var entries = ActiveEntries()
                .Where(e => e.include && e.renderer != null)
                .Select(e => e.Snapshot())
                .ToList();
            if (entries.Count == 0)
            {
                UvtLog.Warn("[Vertex Colors] No meshes selected.");
                return;
            }

            // In hierarchy mode ctx.SourceFbxPath can be empty (container
            // selection) or stale (from a previous selection), so resolve the
            // FBX from the included entries themselves. Reject selections that
            // span multiple FBX files — variant export writes one output FBX.
            string sourceFbxPath;
            if (hierarchyMode)
            {
                var fbxPaths = new HashSet<string>(System.StringComparer.OrdinalIgnoreCase);
                foreach (var e in entries)
                {
                    var srcMesh = e.fbxMesh ?? (e.meshFilter != null ? e.meshFilter.sharedMesh : null);
                    if (srcMesh == null) continue;
                    string p = AssetDatabase.GetAssetPath(srcMesh);
                    if (!string.IsNullOrEmpty(p) && p.EndsWith(".fbx", System.StringComparison.OrdinalIgnoreCase))
                        fbxPaths.Add(p);
                }
                if (fbxPaths.Count == 0)
                {
                    UvtLog.Error("[Vertex Colors] No source FBX resolved from the included meshes.");
                    return;
                }
                if (fbxPaths.Count > 1)
                {
                    UvtLog.Error("[Vertex Colors] Included meshes span multiple FBX files — " +
                                 "variant export needs a single source FBX. Narrow the selection.\n  " +
                                 string.Join("\n  ", fbxPaths));
                    return;
                }
                sourceFbxPath = fbxPaths.First();
            }
            else
            {
                sourceFbxPath = ctx?.SourceFbxPath;
            }
            if (string.IsNullOrEmpty(sourceFbxPath))
            {
                UvtLog.Error("[Vertex Colors] No source FBX path resolved on the current selection.");
                return;
            }

            var fbxExporter = ctx.Assets;

            var selected = SelectedObject();
            // The selection as it is at the click: the offer after the job is for these instances, not for
            // what is selected when the job ends.
            var selection = Selection.gameObjects.Append(selected).ToList();
            var sourcePrefab = VariantExportPipeline.SourcePrefabOf(selected);
            if (sourcePrefab == null)
                UvtLog.Warn("[Vertex Colors] No source prefab on selection — exporting FBX only.");

            // One variant a step, the window live: its FBX, its import and its Prefab Variant, whole. Cancel in the
            // strip stops between two variants; the ones done stay written. The variants' stacks are copied, so an
            // edit in the list meanwhile does not reach the variants still to come.
            var batch = toExport.Select(v => { v.stack = v.stack?.Clone(); return v; }).ToList();
            var results = new List<VariantExportPipeline.Result>();
            var modelRoot = LayerModelRoot(entries);
            var stackInput = LayerStackInput();
            var job = new UiJob("Export Variants")
                .InSlices("Writing " + batch.Count + " variant(s)", () => VariantExportPipeline.ExportVariantSteps(
                    fbxExporter, sourceFbxPath, sourcePrefab, entries, batch,
                    VariantExportPipeline.ConflictPolicy.Overwrite, results, modelRoot, stackInput))
                .Then((outcome, error) =>
                {
                    ReportVariants(results, batch.Count, outcome);
                    OfferVariants(results, sourcePrefab, selection);
                    Repaint();
                });
            if (!Run(job))
                UvtLog.Warn("[Vertex Colors] " + (UiJob.BusyReason ?? "The variant export could not start."));
        }

        static void ReportVariants(List<VariantExportPipeline.Result> results, int count, UiJobOutcome outcome)
        {
            int ok = results.Count(r => r.ok);
            int fail = results.Count - ok;
            string end = outcome == UiJobOutcome.Cancelled ? $" Cancelled after {results.Count} of {count}." : "";
            UvtLog.Info($"[Vertex Colors] Variant export — {ok} ok, {fail} failed (of {count}).{end}");
            foreach (var r in results)
                if (!r.ok) UvtLog.Error($"[Vertex Colors] '{r.suffix}': {r.error}");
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
            });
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

        // Bake, Load from Mesh and, in Hierarchy mode, Rebake Selected. A bake in flight shows in the strip at the
        // bottom of the window, with Cancel.
        void DrawBakeActionsRow()
        {
            string busy = BakeInFlight || TextureBakeRunning
                ? "A bake is running: the strip at the bottom of the window shows it, with Cancel."
                : UiJob.BusyReason;
            if (UiActions.Primary("Bake Vertex AO", "Bake the settings above into the included meshes. The result is previewed on the model; Apply writes it.", busy))
                Later(ExecuteBake);
            if (UiActions.Button("Load from Mesh", "Read the AO already in the target channel, to post-process it or save it again.", UiRole.Check,
                    BakeInFlight ? busy : null))
                LoadFromMesh();

            if (!hierarchyMode) return;
            var selectedEntry = FindSelectedHierarchyEntry();
            string label = selectedEntry != null ? $"Rebake Selected ({selectedEntry.renderer.name})" : "Rebake Selected";
            string blocked = busy ?? (selectedEntry == null ? "Select one of the root's meshes." : null);
            if (UiActions.Button(label, "Bake the selected mesh again with the settings above. The other meshes keep their result.",
                    UiRole.Neutral, blocked))
                ExecuteRebakeSelected(selectedEntry);
        }

        void DrawResults() => UiSection.Draw("Result", () =>
        {
            UiStatus.Line(UiState.Ok, $"{bakedVertexCount:N0} vertices, {sampleCounts[sampleCountIndex]} samples, {bakeTimeSeconds:F1} s");
            UiStatus.Note($"Target: {TargetChannelName}");
            UiStatus.Note($"Baked meshes: {lastTargetMeshCount}, nearby occluders: {lastRenderableOccluderCount}, collision occluders: {lastColliderOccluderCount}");
            if (lastUsedSidecarCollisionFallback) UiStatus.Note("Collision occluders came from the sidecar.");
        });

        // Face-area fix, blurs and levels: each change runs ApplyBlur again for the preview.
        void DrawPostProcessing() => UiSection.Draw("Post-Processing", () =>
        {
            EditorGUI.BeginChangeCheck();
            faceAreaStrength = UiFields.Slider("Face-Area Fix", "Blend the raw AO with the face-area corrected one: fixes black polygons next to open surfaces.", faceAreaStrength, 0f, 1f);
            topoBlurIter = UiFields.IntSlider("Topo Blur", "Blur along the mesh's edges, this many passes.", topoBlurIter, 0, 10);
            if (topoBlurIter > 0)
            {
                topoBlurStr = UiFields.Slider("Topo Strength", "Blend per pass of the edge blur.", topoBlurStr, 0f, 1f);
                topoCrossHardEdges = UiFields.Check("Cross Hard Edges", "The edge blur crosses hard edges.", topoCrossHardEdges);
                topoCrossUvSeams = UiFields.Check("Cross UV Seams", "The edge blur crosses UV shell borders.", topoCrossUvSeams);
            }
            spatialBlurIter = UiFields.IntSlider("3D Blur", "Blur in space, this many passes: ignores topology and crosses every seam.", spatialBlurIter, 0, 10);
            if (spatialBlurIter > 0)
            {
                spatialBlurStr = UiFields.Slider("3D Strength", "Blend per pass of the 3D blur.", spatialBlurStr, 0f, 1f);
                spatialBlurRadius = UiFields.Slider("3D Radius", "Search radius of the 3D blur, in world units.", spatialBlurRadius, 0.01f, 2f);
            }
            ppBrightness = UiFields.Slider("Brightness", "Shift the AO: + lighter, - darker.", ppBrightness, -1f, 1f);
            ppContrast = UiFields.Slider("Contrast", "AO contrast around 0.5. Above 1: sharper; below 1: flatter.", ppContrast, 0f, 3f);
            if (!hierarchyMode)
                matchLods = UiFields.Check("Match LODs", "Every lower LOD takes LOD0's AO at its nearest point of LOD0's surface (facing its way), so the shading does not jump when the LODs switch. Off: each LOD keeps its own bake.", matchLods);
            if (EditorGUI.EndChangeCheck())
                ApplyBlur();
        });

        // Apply to one renderer, or one of its submeshes, instead of every baked mesh.
        void DrawApplyFilters()
        {
            applySelectedRendererOnly = UiFields.Check("Selected Renderer Only", "Apply the AO only to the selected MeshRenderer or SkinnedMeshRenderer.",
                applySelectedRendererOnly);
            if (!applySelectedRendererOnly) return;

            var selectedRenderer = Selection.activeGameObject != null
                ? Selection.activeGameObject.GetComponentInParent<Renderer>()
                : null;
            int subCount = GetRendererSubmeshCount(selectedRenderer);
            if (selectedRenderer == null || subCount <= 0)
            {
                UiStatus.Line(UiState.Warning, "Select an object with a MeshRenderer or a SkinnedMeshRenderer.");
                return;
            }

            applySelectedSubmeshOnly = UiFields.Check("Selected Submesh Only", "Apply the AO only to the vertices of the chosen submesh; the rest stays.",
                applySelectedSubmeshOnly);
            if (applySelectedSubmeshOnly)
                selectedSubmeshIndex = UiFields.IntSlider("Submesh", "The submesh the AO is applied to.",
                    Mathf.Clamp(selectedSubmeshIndex, 0, subCount - 1), 0, subCount - 1);
        }

        // Preview, Apply, Clear and, in Hierarchy mode, which FBX files Overwrite FBX writes.
        void DrawApplyAndExportRow() => UiSection.Draw("Apply", () =>
        {
            DrawApplyFilters();
            using (new EditorGUILayout.HorizontalScope())
            {
                if (UiActions.Button(previewActive ? "Hide Preview" : "Preview",
                        previewActive ? "Put the model's own meshes back." : "Show the result on the model. Nothing is written.", UiRole.Check))
                {
                    if (previewActive) RestorePreview();
                    else ActivatePreview();
                }
                if (UiActions.Button("Apply to Mesh", "Write the AO into the meshes' target channel, with Undo. The FBX is written by Overwrite FBX below.", UiRole.Apply))
                    ApplyToMesh();
                if (UiActions.Button("Clear", "Drop the result. The meshes are not touched.", UiRole.Danger))
                {
                    RestorePreview();
                    ClearResults();
                    Repaint();
                }
            }
            if (hierarchyMode) DrawFbxOverwritePicker();
        });

        // Per-FBX overwrite picker for Hierarchy Mode. Lists each unique FBX
        // referenced by hierarchyEntries; only checked files get rewritten.
        void DrawFbxOverwritePicker()
            => FbxSaveSelection.Draw(hierarchyEntries, fbxOverwriteMap, ref fbxOverwriteFoldout, ref fbxOverwriteScroll, listVisibleRows);

        bool HasSaveEntries => ctx != null && !UvProgress.IsActive && activeGpuJob == null && cpuJob == null &&
            !OnTextures && ActiveEntries().Any(IsSaveEntry);
        public bool CanExportFbx => HasSaveEntries && ActiveEntries().Any(e => IsSaveEntry(e) &&
            SidecarStore.IsFbxPath(AssetDatabase.GetAssetPath(e.fbxMesh)) &&
            (!hierarchyMode || !fbxOverwriteMap.TryGetValue(AssetDatabase.GetAssetPath(e.fbxMesh), out var use) || use));

        bool IsSaveEntry(MeshEntry entry)
        {
            if (entry == null || !entry.include || entry.originalMesh == null || MeshNaming.IsCollision(entry.originalMesh.name)) return false;
            if (bakeKind == BakeKind.Layers) return IsLayerSaveEntry(entry);
            if (bakeKind != BakeKind.AO) return false;
            if (applySelectedRendererOnly && entry.renderer != (Selection.activeGameObject != null
                ? Selection.activeGameObject.GetComponentInParent<Renderer>() : null)) return false;
            return bakedFinalAO != null && new[] { entry.originalMesh, entry.repackedMesh, entry.transferredMesh, entry.fbxMesh }
                .Any(mesh => mesh != null && bakedFinalAO.ContainsKey(mesh));
        }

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
            if (bakeKind != BakeKind.AO) return mesh;
            if (applySelectedRendererOnly && applySelectedSubmeshOnly)
                return VertexChannels.WriteSubmesh(mesh, values, TargetChannel, selectedSubmeshIndex) ? mesh : null;
            VertexChannels.Write(mesh, values, TargetChannel);
            return mesh;
        }

        public void ExportFbx(bool overwriteSource)
        {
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
                int uv = bakeKind == BakeKind.AO ? VertexChannels.UvChannel(TargetChannel) : -1;
                var intent = uv >= 0 ? (FbxExportIntent)(1 << uv) : FbxExportIntent.VertexColors;
                // The save takes the copies over: they are destroyed when its last file is written.
                handedOff = true;
                ctx.Assets.SaveToolEntries(entries, intent, overwriteSource, Release);
            }
            finally { if (!handedOff) Release(); }
        }

        // ── Bake ──

        void ExecuteBake()
        {
            CancelGpuJob();
            RestorePreview();

            // hierarchyEntries is kept fresh by OnDrawSidebar's
            // RefreshHierarchyEntriesIfNeeded (runs every IMGUI pass when
            // preview is off). Re-refreshing here would wipe user include
            // toggles the snapshot restore in RefreshHierarchyEntries tries
            // to preserve, and is redundant inside the same OnGUI pass.
            var entries = ActiveEntries()
                .Where(e => e.include && e.renderer != null)
                .ToList();

            if (entries.Count == 0)
            {
                UvtLog.Warn("[Vertex AO] No meshes found.");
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
            depthResolution = resolutions[resolutionIndex],
            maxRadius       = maxRadius,
            intensity       = intensity,
            groundPlane     = groundPlane,
            groundOffset    = groundOffset,
            backfaceCulling = backfaceCulling,
            cosineWeighted  = cosineWeighted,
            binaryHit       = binaryHit,
            useGPU          = bakeMode == 0,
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
                UvtLog.Warn("[Vertex AO] No valid meshes to bake.");
                return;
            }

            if (!TryValidateBakeWorkload(batches, out string workloadError))
            {
                foreach (var batch in batches)
                    DisposeBatchTemporaryMeshes(batch);
                UvtLog.Warn("[Vertex AO] Bake aborted — " + workloadError);
                return;
            }
            StoreBatchStats(batches);

            bakeStopwatch = Stopwatch.StartNew();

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
                    error = $"the selected LODs contain {totalTargetVertices:N0} target vertices " +
                            $"(reached at {batch.Label}); the per-bake safety limit is " +
                            $"{MaxTargetVerticesPerBake:N0}. Exclude or simplify meshes before baking.";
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
                error = $"{batch.Label} contains {meshCount:N0} meshes ({batch.targetMeshes.Count:N0} targets, " +
                        $"{batch.occluderMeshes.Count:N0} occluders nearby); the safety limit is {MaxMeshesPerLodBatch:N0}. " +
                        "Lower the occluder radius or Max Radius.";
                return false;
            }

            long vertices = 0;
            ulong indices = 0;
            foreach (var (mesh, _) in batch.targetMeshes.Concat(batch.occluderMeshes))
            {
                if (mesh == null)
                    continue;
                vertices += mesh.vertexCount;
                indices += IndexCount(mesh);
                if (vertices > MaxVerticesPerLodBatch || indices > (ulong)MaxIndicesPerLodBatch)
                {
                    error = $"{batch.Label} requires {vertices:N0} vertices and {indices:N0} indices with its occluders; " +
                            $"the per-part safety limits are {MaxVerticesPerLodBatch:N0} vertices and " +
                            $"{MaxIndicesPerLodBatch:N0} indices. " +
                            (batch.targetMeshes.Count == 1
                                ? $"Its target \"{batch.targetMeshes[0].mesh?.name}\" is too large: exclude or simplify it."
                                : "Exclude or simplify meshes before baking.");
                    return false;
                }
            }

            error = null;
            return true;
        }

        static ulong IndexCount(Mesh mesh)
        {
            ulong indices = 0;
            for (int submesh = 0; submesh < mesh.subMeshCount; submesh++)
                indices += mesh.GetIndexCount(submesh);
            return indices;
        }

        MeshEntry FindSelectedHierarchyEntry()
        {
            if (!hierarchyMode) return null;
            var go = Selection.activeGameObject;
            if (go == null) return null;
            var mr = go.GetComponentInParent<MeshRenderer>();
            if (mr == null) return null;
            foreach (var e in hierarchyEntries)
                if (e.renderer == mr) return e;
            return null;
        }

        void ExecuteRebakeSelected(MeshEntry selEntry)
        {
            if (selEntry == null || selEntry.renderer == null)
            {
                UvtLog.Warn("[Vertex AO] Select a hierarchy mesh in the scene to rebake.");
                return;
            }

            Mesh selectedMesh = selEntry.originalMesh ?? selEntry.fbxMesh;
            if (selectedMesh == null) return;

            CancelGpuJob();
            RestorePreview();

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
                bounds = GetRendererWorldBounds(entry.renderer, mesh, matrix),
                anchor = GetRendererWorldAnchor(entry.renderer, mesh, matrix)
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
            var reach = new OccluderReach();
            var inPart = new HashSet<MeshEntry>();
            foreach (var t in part)
            {
                batch.targetEntries.Add(t.entry);
                batch.targetMeshes.Add((t.mesh, t.matrix));
                reach.Add(t.bounds, t.anchor, OccluderReachOf(t.bounds, settings));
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

            var reach = new OccluderReach();
            long vertices = 0;
            ulong indices = 0;
            foreach (var (mesh, matrix) in batch.targetMeshes)
            {
                if (mesh == null) continue;
                var bounds = TransformBounds(mesh.bounds, matrix);
                reach.Add(bounds, bounds.center, 0f);
                vertices += mesh.vertexCount;
                indices += IndexCount(mesh);
            }

            var order = Enumerable.Range(0, batch.occluderMeshes.Count)
                .OrderBy(i => batch.occluderMeshes[i].mesh == null
                    ? float.PositiveInfinity
                    : reach.Distance(TransformBounds(batch.occluderMeshes[i].mesh.bounds, batch.occluderMeshes[i].transform)))
                .ToList();

            var kept = new List<(Mesh mesh, Matrix4x4 transform)>();
            var keptIsCollider = new List<bool>();
            int meshes = batch.targetMeshes.Count;
            foreach (int i in order)
            {
                var mesh = batch.occluderMeshes[i].mesh;
                if (mesh == null) continue;
                long nextVertices = vertices + mesh.vertexCount;
                ulong nextIndices = indices + IndexCount(mesh);
                if (meshes + 1 > MaxMeshesPerLodBatch)
                    break;
                // A large occluder that does not fit is passed over: a smaller one farther on still may.
                if (nextVertices > MaxVerticesPerLodBatch || nextIndices > (ulong)MaxIndicesPerLodBatch)
                    continue;
                meshes++;
                vertices = nextVertices;
                indices = nextIndices;
                kept.Add(batch.occluderMeshes[i]);
                keptIsCollider.Add(batch.occluderIsCollider[i]);
            }

            int dropped = batch.occluderMeshes.Count - kept.Count;
            batch.occluderMeshes = kept;
            batch.occluderIsCollider = keptIsCollider;
            batch.colliderOccluderCount = keptIsCollider.Count(c => c);
            batch.renderableOccluderCount = kept.Count - batch.colliderOccluderCount;
            if (dropped > 0)
                UvtLog.Warn($"[Vertex AO] \"{batch.targetMeshes[0].mesh?.name}\": {dropped:N0} of its farthest occluders " +
                            $"left out to stay within the per-part limits ({MaxMeshesPerLodBatch:N0} meshes, " +
                            $"{MaxVerticesPerLodBatch:N0} vertices). Lower the occluder radius or Max Radius to bake with fewer.");
        }

        void CollectAdditionalOccluders(
            LodBakeBatch batch,
            List<MeshEntry> allEntries,
            VertexAOSettings settings,
            OccluderReach reach)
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
                CollectCollisionMeshCandidates(root.transform, collCandidates);
                foreach (var c in collCandidates)
                {
                    string baseName = StripColSuffix(c.mesh.name);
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
                if (!TryGetRendererOccluderData(renderer, out var mesh, out var matrix, out var bounds, out var anchor))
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
            OccluderReach reach)
        {
            int added = 0;
            var candidates = new List<(GameObject go, Mesh mesh)>();
            CollectCollisionMeshCandidates(root.transform, candidates);
            foreach (var box in root.GetComponentsInChildren<BoxCollider>(true))
            {
                if (!box.gameObject.activeInHierarchy || !EndsWithColSuffix(box.name)) continue;
                if (candidates.Any(c => c.go == box.gameObject)) continue;
                // A box out of this part's reach gets no proxy: a scene baked in parts would keep one per part.
                var boxMatrix = box.transform.localToWorldMatrix;
                var boxBounds = TransformBounds(new Bounds(box.center, box.size), boxMatrix);
                if (!reach.Reaches(boxBounds, boxMatrix.MultiplyPoint3x4(box.center))) continue;
                var data = CollisionElementPreprocessor.Box(new MeshGeometry.OrientedBounds {
                    origin = box.center, axes = new[] { Vector3.right, Vector3.up, Vector3.forward },
                    min = -box.size * .5f, max = box.size * .5f
                });
                var proxy = new Mesh { name = box.name };
                batch.temporaryMeshesToDestroy.Add(proxy);
                proxy.vertices = data.positions; proxy.triangles = data.indices; proxy.RecalculateBounds();
                candidates.Add((box.gameObject, proxy));
            }
            // CollectCollisionMeshCandidates already dedups per (GO, mesh);
            // don't dedup by mesh ID alone — instanced colliders (same
            // _COL asset at different world positions) must each contribute
            // a distinct occluder in the BVH.
            foreach (var c in candidates)
            {
                if (c.go == null || !c.go.activeInHierarchy) continue;

                var matrix = c.go.transform.localToWorldMatrix;
                var bounds = TransformBounds(c.mesh.bounds, matrix);
                var anchor = GetMeshWorldAnchor(c.mesh, matrix);
                if (!reach.Reaches(bounds, anchor))
                    continue;

                batch.AddOccluder(c.mesh, matrix, collider: true);
                added++;
            }
            return added;
        }

        // Collision detection is by MESH-NAME suffix "_COL", not by GameObject
        // node name. Walks both MeshCollider.sharedMesh and MeshFilter.
        // sharedMesh; dedups per (GO, mesh) so a GO with both MC+MF pointing
        // at the same asset isn't added twice. Strict trailing-"_COL" rule
        // mirrors the renderer-skip key (mesh name minus "_COL").
        static void CollectCollisionMeshCandidates(
            Transform root,
            List<(GameObject go, Mesh mesh)> result)
        {
            if (root == null) return;

            foreach (var mc in root.GetComponentsInChildren<MeshCollider>(true))
            {
                if (mc == null || mc.sharedMesh == null) continue;
                if (!EndsWithColSuffix(mc.sharedMesh.name)) continue;
                result.Add((mc.gameObject, mc.sharedMesh));
            }

            foreach (var mf in root.GetComponentsInChildren<MeshFilter>(true))
            {
                if (mf == null || mf.sharedMesh == null) continue;
                if (!EndsWithColSuffix(mf.sharedMesh.name)) continue;

                bool dup = false;
                for (int i = 0; i < result.Count; i++)
                {
                    if (result[i].go == mf.gameObject && result[i].mesh == mf.sharedMesh)
                    { dup = true; break; }
                }
                if (!dup) result.Add((mf.gameObject, mf.sharedMesh));
            }
        }

        // Collider mesh-name convention lives in MeshNaming (_COL, _COL_Hull{N}, _COL_*, _Collider, _Collision).
        static bool EndsWithColSuffix(string name) => MeshNaming.IsCollision(name);
        static string StripColSuffix(string name) => MeshNaming.StripCollision(name);

        void CollectSidecarCollisionOccluders(
            LodBakeBatch batch,
            Renderer[] candidateRenderers,
            OccluderReach reach)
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
                    var anchor = GetMeshWorldAnchor(mesh, matrix);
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
            else if (TryGetRendererMesh(renderer, out var mesh) && mesh != null && NamesEqual(meshName, mesh.name))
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

        static bool TryGetRendererMesh(Renderer renderer, out Mesh mesh)
        {
            mesh = null;
            if (renderer is SkinnedMeshRenderer smr && smr.sharedMesh != null)
            {
                mesh = smr.sharedMesh;
                return true;
            }

            var mf = renderer.GetComponent<MeshFilter>();
            if (mf != null && mf.sharedMesh != null)
            {
                mesh = mf.sharedMesh;
                return true;
            }

            return false;
        }

        static bool TryGetRendererOccluderData(
            Renderer renderer,
            out Mesh mesh,
            out Matrix4x4 matrix,
            out Bounds bounds,
            out Vector3 anchor)
        {
            mesh = null;
            matrix = Matrix4x4.identity;
            bounds = default;
            anchor = Vector3.zero;
            if (!TryGetRendererMesh(renderer, out mesh) || mesh == null)
                return false;

            matrix = renderer.transform.localToWorldMatrix;
            bounds = GetRendererWorldBounds(renderer, mesh, matrix);
            anchor = GetRendererWorldAnchor(renderer, mesh, matrix);
            return true;
        }

        static Bounds GetRendererWorldBounds(Renderer renderer, Mesh mesh, Matrix4x4 matrix)
        {
            if (renderer is SkinnedMeshRenderer || mesh == null)
                return renderer.bounds;
            return TransformBounds(mesh.bounds, matrix);
        }

        static Vector3 GetRendererWorldAnchor(Renderer renderer, Mesh mesh, Matrix4x4 matrix)
        {
            if (renderer is SkinnedMeshRenderer || mesh == null)
                return renderer.bounds.center;
            return GetMeshWorldAnchor(mesh, matrix);
        }

        static Vector3 GetMeshWorldAnchor(Mesh mesh, Matrix4x4 matrix)
        {
            if (mesh == null)
                return matrix.MultiplyPoint3x4(Vector3.zero);
            return matrix.MultiplyPoint3x4(mesh.bounds.center);
        }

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

            activeGpuJob = VertexAOBaker.StartGPUBake(batch.targetMeshes, batch.occluderMeshes, SettingsFor(batch, pendingBakeSettings),
                result => OnGpuLodBakeComplete(result, batch),
                error => OnGpuLodBakeError(error, batch));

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

        void OnGpuLodBakeComplete(Dictionary<Mesh, float[]> result, LodBakeBatch batch)
        {
            activeGpuJob = null;
            try
            {
                if (pendingRawAO == null) pendingRawAO = new Dictionary<Mesh, float[]>();
                foreach (var kvp in result)
                    pendingRawAO[kvp.Key] = kvp.Value;

                var faceArea = VertexAOBaker.ApplyFaceAreaCorrection(
                    result,
                    batch.targetMeshes,
                    batch.occluderMeshes,
                    SettingsFor(batch, pendingBakeSettings));
                if (pendingFaceAreaAO == null) pendingFaceAreaAO = new Dictionary<Mesh, float[]>();
                foreach (var kvp in faceArea)
                    pendingFaceAreaAO[kvp.Key] = kvp.Value;
            }
            finally
            {
                DisposeBatchTemporaryMeshes(batch);
            }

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
            if (UiJob.BusyReason == null)
            {
                StartCpuJob(batches, settings, entries, seedRaw, seedFace);
                return;
            }

            // The strip is taken (an older operation): the bake runs here, holding the editor, as it always did.
            bakedRawAO = seedRaw;
            bakedFaceAreaAO = seedFace;
            try
            {
                foreach (var batch in batches)
                {
                    LogCpuBatch(batch);
                    try
                    {
                        var batchSettings = SettingsFor(batch, settings);
                        var raw = VertexAOBaker.BakeMultiMesh(batch.targetMeshes, batch.occluderMeshes, batchSettings);
                        var face = VertexAOBaker.ApplyFaceAreaCorrection(raw, batch.targetMeshes, batch.occluderMeshes, batchSettings);
                        foreach (var kvp in raw)
                            bakedRawAO[kvp.Key] = kvp.Value;
                        foreach (var kvp in face)
                            bakedFaceAreaAO[kvp.Key] = kvp.Value;
                    }
                    finally
                    {
                        DisposeBatchTemporaryMeshes(batch);
                    }
                }
            }
            finally
            {
                // A bake that throws leaves the loop: the batches after it still hold the
                // temporary occluder meshes made for them. A batch already disposed has none left.
                foreach (var batch in batches)
                    DisposeBatchTemporaryMeshes(batch);
            }

            FinalizeBake(entries);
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
                        if (!read.Bake(() => worker.Cancelled,
                                (vertices, total) => worker.Report(total > 0 ? (float)vertices / total : -1f, "rays")))
                            worker.ThrowIfCancelled();
                        if (!read.Correct(() => worker.Cancelled))
                            worker.ThrowIfCancelled();
                        // One batch's geometry and tree at a time: the next batch builds its own.
                        read.Release();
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
                    if (outcome == UiJobOutcome.Cancelled) UvtLog.Info("[Vertex AO] CPU bake cancelled.");
                    if (shown) ActivatePreview();
                    Repaint();
                });
            cpuJob = job;
            if (Run(job)) return;
            // Nothing could start it (another job took the strip meanwhile): the meshes read for it are let go.
            cpuJob = null;
            foreach (var batch in batches)
                DisposeBatchTemporaryMeshes(batch);
            UvtLog.Warn("[Vertex AO] " + (UiJob.BusyReason ?? "The bake could not start."));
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
            try { reads[index] = VertexAOBaker.CpuBake.Read(batch.targetMeshes, batch.occluderMeshes, SettingsFor(batch, settings)); }
            finally { DisposeBatchTemporaryMeshes(batch); }
            yield return 1f;
        }

        void FinalizeBake(List<MeshEntry> entries)
        {
            bakeStopwatch?.Stop();
            bakeTimeSeconds = bakeStopwatch != null ? (float)bakeStopwatch.Elapsed.TotalSeconds : 0f;
            bakeStopwatch = null;

            bakedVertexCount = 0;
            foreach (var kvp in bakedRawAO)
                bakedVertexCount += kvp.Value.Length;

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
            RestorePreview();
            ClearResults();

            // OnDrawSidebar keeps hierarchyEntries fresh; no explicit refresh
            // here (would wipe user include toggles).
            var entries = ActiveEntries()
                .Where(e => e.include && e.renderer != null)
                .ToList();

            if (entries.Count == 0)
            {
                UvtLog.Warn("[Vertex AO] No meshes found.");
                return;
            }

            var channel = TargetChannel;
            bakedRawAO = new Dictionary<Mesh, float[]>();
            bakedFaceAreaAO = null;
            bakedVertexCount = 0;

            foreach (var e in entries)
            {
                Mesh mesh = e.originalMesh ?? e.fbxMesh;
                if (ctx != null && ctx.StandaloneMesh &&
                    e.renderer != null &&
                    TryGetRendererMesh(e.renderer, out var currentMesh) &&
                    currentMesh != null)
                {
                    mesh = currentMesh;
                }
                if (mesh == null) continue;

                var ao = VertexChannels.Read(mesh, channel);
                if (ao == null) continue;

                bakedRawAO[mesh] = ao;
                bakedVertexCount += ao.Length;
            }

            if (bakedRawAO.Count == 0)
            {
                UvtLog.Warn($"[Vertex AO] No AO data found in {TargetChannelName}.");
                bakedRawAO = null;
                return;
            }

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
                RestorePreview();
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

            // 2. 3D Spatial blur (stacks on top of topology blur)
            if (spatialBlurIter > 0)
            {
                foreach (var mesh in bakedFinalAO.Keys.ToList())
                {
                    bakedFinalAO[mesh] = VertexAOBaker.BlurAO3D(
                        bakedFinalAO[mesh], mesh.vertices,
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
        }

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
            // The Layers preview owns the model while Layers is chosen; AO's comes back on a switch to AO.
            if (bakedFinalAO == null || previewActive || bakeKind == BakeKind.Layers) return;
            PreviewMaterial();
            ActivateAoPreview();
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
                if (mesh == null || !bakedFinalAO.ContainsKey(mesh)) continue;

                var mr = e.renderer as MeshRenderer;
                if (mr == null || !previewedMeshFilters.Add(mf)) continue;

                // Backup
                previewBackups.Add((mf, mf.sharedMesh, mr.sharedMaterials));

                // Clone mesh with AO in vertex colors
                var clone = UnityEngine.Object.Instantiate(mesh);
                previewMeshes.Add(clone);
                clone.hideFlags = HideFlags.HideAndDontSave;
                clone.colors32 = VertexChannels.Greyscale(bakedFinalAO[mesh]);
                mf.sharedMesh = clone;

                var mats = new Material[mr.sharedMaterials.Length];
                for (int i = 0; i < mats.Length; i++)
                    mats[i] = previewMaterial;
                mr.sharedMaterials = mats;
            }

            previewActive = true;
            SceneView.RepaintAll();
        }

        internal void RestorePreview()
        {
            RestoreLayerPreview();
            if (!previewActive && previewBackups.Count == 0 && previewMeshes.Count == 0) return;
            foreach (var (mf, originalMesh, originalMats) in previewBackups)
            {
                if (mf == null) continue;
                mf.sharedMesh = originalMesh;
                var mr = mf.GetComponent<MeshRenderer>();
                if (mr != null) mr.sharedMaterials = originalMats;
            }
            previewBackups.Clear();
            foreach (var mesh in previewMeshes)
                if (mesh != null) UnityEngine.Object.DestroyImmediate(mesh);
            previewMeshes.Clear();
            previewActive = false;
            SceneView.RepaintAll();
            ScheduleHierarchyRefresh();
        }

    }
}
