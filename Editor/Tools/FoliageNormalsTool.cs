// FoliageNormalsTool.cs — the Foliage Normals tab, drawn through the shared layer (Editor/Ui).
// A pipeline of stages (Capture, Scatter, Build Proxy, Smooth, Remesh, Transfer), each a
// UiStageRow: its state, what it holds, its settings and its action. The pipeline runs as the
// tab's own work: it goes on behind another tab, progress and Cancel stand in the hub's strip.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    [MeshLabTool("foliage_normals", MeshLabLibraries.Geometry, MeshLabLibraries.Remesh, MeshLabLibraries.VertexChannels, MeshLabLibraries.Assets)]
    internal sealed class FoliageNormalsTool : MeshLabTab, IUvTool3D, IUvToolFbxExport, IUvToolPreviewLod
    {
        internal enum Preview
        {
            SourceCards, SelectionMask, PrimitiveSamples, SourceProxy, SmoothedProxy, TransferProxy, ProxyAndMesh, TransferredNormals, BeforeAfter
        }
        public override string ToolName => "Foliage Normals";
        public override string ToolId => "foliage_normals";
        public override int ToolOrder => 36;
        internal readonly FoliageNormalsPipeline pipeline = new FoliageNormalsPipeline();
        internal FoliageNormalsSettings settings = new FoliageNormalsSettings { sampleByCount = true, maximumPrimitiveCount = 2000 };
        internal GameObject root;
        internal Preview preview = Preview.SelectionMask;
        internal bool afterNormals = true, showNormalDirections;
        internal bool followSelection = true;
        internal readonly FoliageNormalsPreview sourcePreview = new FoliageNormalsPreview();
        GameObject lastSelection, pendingRoot;
        bool hasPendingRoot, pendingHierarchyRefresh;
        bool previewCaptured;
        GameObject previewCapturedRoot;
        float normalLength = .025f;
        internal int previewLod;
        bool showSphereEdges, assetWriteInProgress, cancelling, reloadHooked;
        // The tab was left: its model preview is let go until it is shown again (a run may go on meanwhile).
        bool away;
        internal bool showSamplePoints;
        public bool CanExportFbx => FoliageFbxExport.Available && CanApplyPreview;
        internal bool showProxyEdges = true, showProxySurface = true;
        internal float proxyOpacity = .25f;
        bool? previewCanApply;
        internal bool CanApplyPreview
        {
            get
            {
                if (pipeline.IsRunning || !pipeline.Has(FoliageNormalsPipeline.Stage.Transfer)) return false;
                if (!previewCanApply.HasValue) previewCanApply = pipeline.CanApply;
                return previewCanApply.Value;
            }
        }
        MeshRenderer[] availableRenderers = Array.Empty<MeshRenderer>();
        Material[] availableMaterials = Array.Empty<Material>();
        int submeshCount;
        const string Prefs = "MeshLab.FoliageNormals.Settings";
        const string Fold = "FoliageNormals.";
        const string RunningBlock = "Foliage Normals is running: wait, or Cancel it in the strip at the bottom.";

        public FoliageNormalsTool()
        {
            string json = EditorPrefs.GetString(Prefs, "");
            if (!string.IsNullOrEmpty(json))
            {
                try
                {
                    settings = RestoreSettings(json);
                }
                catch (Exception e) { UvtLog.Warn("[Foliage] Saved settings invalid; using defaults. " + e.Message); }
            }
            // Scene references belong to the current selection, never to persisted instance IDs.
            settings.renderers = Array.Empty<MeshRenderer>();
            settings.materials = Array.Empty<Material>();
            settings.filterRenderers = false;
            pipeline.Changed = PipelineChanged;
        }

        void PipelineChanged()
        {
            previewCanApply = null;
            if (!pipeline.IsRunning) cancelling = false;
            if (IsActive) RefreshHierarchyWhenIdle();
            ValidateComparisonPreview();
            bool captured = pipeline.Has(FoliageNormalsPipeline.Stage.Capture);
            if (captured != previewCaptured || pipeline.CapturedRoot != previewCapturedRoot)
            {
                previewCaptured = captured;
                previewCapturedRoot = pipeline.CapturedRoot;
                if (IsActive) RefreshSourcePreview();
            }
            if (IsActive) Repaint();
        }

        void ValidateComparisonPreview()
        {
            if (preview != Preview.BeforeAfter || pipeline.Has(FoliageNormalsPipeline.Stage.Transfer)) return;
            preview = Preview.TransferredNormals;
            afterNormals = false;
        }

        internal static FoliageNormalsSettings RestoreSettings(string json)
        {
            var restored = JsonUtility.FromJson<FoliageNormalsSettings>(json);
            if (json.IndexOf("\"remeshProxy\"", StringComparison.Ordinal) < 0)
            {
                // Migrate preferences saved before the Remesh stage. Explicitly saved
                // disabled settings still stay disabled, and invalid new values fail.
                var defaults = new FoliageNormalsSettings();
                restored.remeshProxy = defaults.remeshProxy;
                restored.remeshEdgeLength = defaults.remeshEdgeLength;
                restored.remeshIterations = defaults.remeshIterations;
                restored.remeshRelaxation = defaults.remeshRelaxation;
                restored.maximumProxyTriangles = defaults.maximumProxyTriangles;
            }
            if (json.IndexOf("\"automaticProxyTriangleBudget\"", StringComparison.Ordinal) < 0)
                restored.automaticProxyTriangleBudget = true;
            if (json.IndexOf("\"sampleRadiusVariation\"", StringComparison.Ordinal) < 0)
                restored.sampleRadiusVariation = 0; // retain uniform radii in existing preferences
            if (restored.automaticProxyTriangleBudget)
                restored.maximumProxyTriangles = Mathf.Clamp(restored.maximumProxyTriangles, 4, FoliageNormalsSettings.HardProxyTriangleCap);
            if (json.IndexOf("\"sampleByCount\"", StringComparison.Ordinal) < 0) restored.sampleByCount = true;
            if (json.IndexOf("\"normalRelaxIterations\"", StringComparison.Ordinal) < 0) restored.normalRelaxIterations = 3;
            if (json.IndexOf("\"normalRelaxStrength\"", StringComparison.Ordinal) < 0) restored.normalRelaxStrength = .5f;
            restored.ClampSampleBudgets();
            restored.Validate();
            return restored;
        }

        // ── Lifecycle ──

        protected override void OnActivated()
        {
            away = false;
            sourcePreview.Repaint = Repaint;
            if (!reloadHooked)
            {
                // A run kept while the tab is away still ends before a script reload.
                AssemblyReloadEvents.beforeAssemblyReload += Clear;
                reloadHooked = true;
            }
            FollowSelection();
            // The result was kept while the tab was away; what changed in the scene meanwhile drops it.
            previewCanApply = null;
            if (!pipeline.IsRunning)
            {
                RefreshFilters();
                pipeline.InvalidateChanged(settings, root);
            }
            RefreshSourcePreview();
            FollowSelectionChanges(FollowSelection, true);
            EditorApplication.hierarchyChanged += HierarchyChanged;
            EditorApplication.projectChanged += OnRefresh;
            SubscribeUndo(OnRefresh);
            SubscribeSourceChanges(SourceChannelsChanged, SourcesChannelsChanged);
            SubscribeTick(Tick);
        }

        // Leaving the tab gives back what showing it needs; a run goes on behind the next tab, and its result stays.
        protected override void OnDeactivating()
        {
            away = true;
            FollowSelectionChanges(FollowSelection, false);
            EditorApplication.hierarchyChanged -= HierarchyChanged;
            EditorApplication.projectChanged -= OnRefresh;
            UnsubscribeUndo(OnRefresh);
            UnsubscribeSourceChanges(SourceChannelsChanged, SourcesChannelsChanged);
            UnsubscribeTick(Tick);
            // A selection made while away is followed on return.
            lastSelection = null;
            hasPendingRoot = false;
            pendingRoot = null;
            pendingHierarchyRefresh = false;
            sourcePreview.Dispose();
            EditorPrefs.SetString(Prefs, JsonUtility.ToJson(settings));
        }

        protected override void OnClosing()
        {
            if (reloadHooked) AssemblyReloadEvents.beforeAssemblyReload -= Clear;
            reloadHooked = false;
            Clear();
        }

        // ── Work behind another tab: the hub's strip shows it and cancels it ──

        protected override bool OwnWork => pipeline.IsRunning;
        protected override string OwnWorkWords =>
            pipeline.RunningStage is FoliageNormalsPipeline.Stage stage ? $"{StageTitle(stage)} · {pipeline.ElapsedSeconds:F0} s" : null;
        protected override bool OwnWorkCancelling => cancelling && pipeline.IsRunning;
        protected override void CancelOwnWork()
        {
            if (!pipeline.IsRunning) return;
            cancelling = true;
            pipeline.Cancel();
        }

        static void SubscribeTick(EditorApplication.CallbackFunction tick)
        {
            EditorApplication.update += tick;
        }
        static void UnsubscribeTick(EditorApplication.CallbackFunction tick)
        {
            EditorApplication.update -= tick;
        }
        static void SubscribeSourceChanges(Action<Mesh> changed, Action<IReadOnlyCollection<Mesh>> many)
        {
            VertexChannels.Changed += changed;
            VertexChannels.ManyChanged += many;
        }
        static void UnsubscribeSourceChanges(Action<Mesh> changed, Action<IReadOnlyCollection<Mesh>> many)
        {
            VertexChannels.Changed -= changed;
            VertexChannels.ManyChanged -= many;
        }
        static void SubscribeUndo(Undo.UndoRedoCallback refresh)
        {
            Undo.undoRedoPerformed += refresh;
        }
        static void UnsubscribeUndo(Undo.UndoRedoCallback refresh)
        {
            Undo.undoRedoPerformed -= refresh;
        }
        void Tick()
        {
            if (hasPendingRoot && !pipeline.IsRunning)
            {
                var next = pendingRoot;
                hasPendingRoot = false;
                pendingRoot = null;
                SetRoot(next);
            }
            if (pipeline.IsRunning)
            {
                Repaint();
            }
        }
        void Clear()
        {
            previewCanApply = null;
            pendingHierarchyRefresh = false;
            hasPendingRoot = false;
            pendingRoot = null;
            sourcePreview.Dispose();
            EditorPrefs.SetString(Prefs, JsonUtility.ToJson(settings));
            pipeline.Dispose();
        }
        public override void OnRefresh()
        {
            if (assetWriteInProgress) return;
            previewCanApply = null;
            if (!pipeline.IsRunning)
            {
                pipeline.InvalidateChanged(settings, root);
            }
            // The model's preview is not built again for a tab that was left.
            if (!away) RefreshSourcePreview();
        }

        void HierarchyChanged()
        {
            previewCanApply = null;
            pendingHierarchyRefresh = true;
            RefreshHierarchyWhenIdle();
            Repaint();
        }

        void RefreshHierarchyWhenIdle()
        {
            if (!pendingHierarchyRefresh || pipeline.IsRunning || assetWriteInProgress) return;
            pendingHierarchyRefresh = false;
            RefreshFilters();
            pipeline.InvalidateChanged(settings, root);
            RefreshSourcePreview();
        }

        void SourceChannelsChanged(Mesh mesh)
        {
            if (pipeline.Targets.Any(t => t.source == mesh || t.applied == mesh) ||
                availableRenderers.Any(r => r && FoliageLodSelection.SharedMesh(r) == mesh) ||
                sourcePreview.ContainsSource(mesh)) OnRefresh();
        }

        // Many meshes at once (a preview's copies going): the meshes this tab reads are gathered once, never looked
        // for again per mesh (31,824 copies of a level took 401 s that way).
        void SourcesChannelsChanged(IReadOnlyCollection<Mesh> meshes)
        {
            if (sourcePreview.Clearing) return;
            var watched = new HashSet<Mesh>();
            foreach (var target in pipeline.Targets)
            {
                if (target.source) watched.Add(target.source);
                if (target.applied) watched.Add(target.applied);
            }
            foreach (var renderer in availableRenderers)
            {
                var mesh = renderer ? FoliageLodSelection.SharedMesh(renderer) : null;
                if (mesh) watched.Add(mesh);
            }
            sourcePreview.AddSources(watched);
            if (meshes.Any(mesh => mesh && watched.Contains(mesh))) OnRefresh();
        }

        static void FollowSelectionChanges(Action handler, bool follow)
        {
            Selection.selectionChanged -= handler;
            if (follow) Selection.selectionChanged += handler;
        }

        internal void FollowSelection()
        {
            if (!followSelection) return;
            var selected = Selection.activeGameObject;
            if (selected == lastSelection) return;
            lastSelection = selected;
            hasPendingRoot = false;
            pendingRoot = null;
            if (!selected || EditorUtility.IsPersistent(selected)) return;
            var next = FoliageLodSelection.SelectionRoot(selected);
            if (!next) return;
            if (next == root) return;
            if (pipeline.IsRunning)
            {
                pendingRoot = next;
                hasPendingRoot = true;
                pipeline.Cancel();
                return;
            }
            SetRoot(next);
        }

        void RefreshSourcePreview() => sourcePreview.Refresh(root, settings, pipeline);

        internal void SetRoot(GameObject source)
        {
            if (pipeline.IsRunning)
            {
                return;
            }

            root = source;
            pendingHierarchyRefresh = false;
            settings.renderers = Array.Empty<MeshRenderer>();
            settings.materials = Array.Empty<Material>();
            settings.filterRenderers = false;
            previewLod = 0;
            preview = Preview.SelectionMask;
            pipeline.ClearFrom(FoliageNormalsPipeline.Stage.Capture);
            RefreshFilters();
            RefreshSourcePreview();
            Repaint();
        }

        void RefreshFilters()
        {
            availableRenderers = root ? root.GetComponentsInChildren<MeshRenderer>() : Array.Empty<MeshRenderer>();
            var materials = new List<Material>();
            var listed = new HashSet<Material>();
            submeshCount = 0;
            foreach (var r in availableRenderers)
            {
                foreach (var m in r.sharedMaterials)
                {
                    if (m && listed.Add(m)) materials.Add(m);
                }

                var f = r.GetComponent<MeshFilter>();
                if (f && f.sharedMesh)
                {
                    submeshCount = Math.Max(submeshCount, f.sharedMesh.subMeshCount);
                }
            }
            availableMaterials = materials.ToArray();
        }


        // ── Sidebar: the source, the stages one under another, the output, the preview ──

        bool VoxelSource => settings.normalSource == FoliageNormalSource.VoxelEnvelope;

        static string StageTitle(FoliageNormalsPipeline.Stage stage) => stage switch
        {
            FoliageNormalsPipeline.Stage.Capture => "Capture",
            FoliageNormalsPipeline.Stage.Scatter => "Scatter",
            FoliageNormalsPipeline.Stage.Envelope => "Build Proxy",
            FoliageNormalsPipeline.Stage.Smooth => "Smooth",
            FoliageNormalsPipeline.Stage.Remesh => "Remesh Proxy",
            _ => "Transfer",
        };

        /// <summary>The stages this source runs: a sphere or a hemisphere needs no scatter, smoothing or remesh.</summary>
        internal IEnumerable<FoliageNormalsPipeline.Stage> Stages()
        {
            yield return FoliageNormalsPipeline.Stage.Capture;
            if (VoxelSource) yield return FoliageNormalsPipeline.Stage.Scatter;
            yield return FoliageNormalsPipeline.Stage.Envelope;
            if (VoxelSource)
            {
                yield return FoliageNormalsPipeline.Stage.Smooth;
                yield return FoliageNormalsPipeline.Stage.Remesh;
            }
            yield return FoliageNormalsPipeline.Stage.Transfer;
        }

        /// <summary>A stage as its row shows it: its number among this source's stages, its state and what it holds.</summary>
        internal UiStage StageRow(FoliageNormalsPipeline.Stage stage, string tooltip)
        {
            int number = Stages().TakeWhile(s => s != stage).Count() + 1;
            var row = new UiStage { Number = number, Title = StageTitle(stage), Tooltip = tooltip };
            if (pipeline.RunningStage == stage)
            {
                row.State = UiState.Running;
                row.Progress = -1f;
                return row;
            }
            if (stage == FoliageNormalsPipeline.Stage.Envelope && pipeline.EnvelopeBudgetExceeded != null)
            {
                row.State = UiState.Error;
                row.Summary = $"{pipeline.EnvelopeBudgetExceeded.TriangleCount:N0} tris, over the budget";
                return row;
            }
            if (!pipeline.Has(stage))
            {
                row.State = UiState.NotRun;
                return row;
            }
            row.State = UiState.Ok;
            switch (stage)
            {
                case FoliageNormalsPipeline.Stage.Capture:
                    row.Summary = $"{pipeline.Targets.Count:N0} meshes, {pipeline.CaptureSourceCount:N0} proxy sources";
                    break;
                case FoliageNormalsPipeline.Stage.Scatter when pipeline.Samples != null:
                    var s = pipeline.Samples;
                    row.Summary = $"{s.samples.Length:N0} spheres, islands {s.coveredIslands:N0}/{s.islands:N0}";
                    if (s.coveredIslands < s.islands) row.State = UiState.Warning;
                    break;
                case FoliageNormalsPipeline.Stage.Envelope:
                    row.Summary = pipeline.Envelope != null ? $"{pipeline.Envelope.TriangleCount:N0} tris, {pipeline.ProxyComponents} parts" : pipeline.NormalSource.ToString();
                    break;
                case FoliageNormalsPipeline.Stage.Smooth when pipeline.SmoothDiagnostics != null:
                    row.Summary = $"volume {pipeline.SmoothDiagnostics.VolumeChange:+0.0%;-0.0%;0%}";
                    break;
                case FoliageNormalsPipeline.Stage.Remesh when pipeline.Remeshed != null:
                    row.Summary = $"{pipeline.Remeshed.TriangleCount:N0} tris";
                    break;
                case FoliageNormalsPipeline.Stage.Transfer when pipeline.TransferDiagnostics != null:
                    var t = pipeline.TransferDiagnostics;
                    row.Summary = t.misses > 0 ? $"{t.transferred:N0} vertices, {t.misses:N0} missed" : $"{t.transferred:N0} vertices";
                    if (t.transferred == 0) row.State = UiState.Warning;
                    break;
            }
            return row;
        }

        public override void OnDrawSidebar()
        {
            string busy = pipeline.IsRunning ? RunningBlock : null;
            using (new EditorGUI.DisabledScope(pipeline.IsRunning))
            {
                EditorGUI.BeginChangeCheck();
                DrawSource();
                DrawCapture(busy);
                if (VoxelSource)
                {
                    DrawScatter(busy);
                    DrawEnvelope(busy);
                    DrawSmooth(busy);
                    DrawRemesh(busy);
                }
                else DrawShape(busy);
                DrawTransfer(busy);
                if (EditorGUI.EndChangeCheck())
                {
                    pipeline.InvalidateChanged(settings, root);
                    RefreshSourcePreview();
                    EditorPrefs.SetString(Prefs, JsonUtility.ToJson(settings));
                }
            }
            DrawOutput(busy);
            DrawPreviewSettings();
            DrawDiagnostics();
        }

        void DrawSource()
        {
            UiSection.Draw("Source", () =>
            {
                bool follow = UiFields.Check("Follow selection", "Take the foliage root from the object selected in the scene.", followSelection);
                if (follow != followSelection)
                {
                    followSelection = follow;
                    lastSelection = null;
                    if (follow) FollowSelection();
                }
                var selectedRoot = UiFields.Object("Root", "The foliage object: a LODGroup's root or a single model in the scene.", root);
                if (selectedRoot != root) SetRoot(selectedRoot);
                settings.normalSource = UiFields.Choice("Proxy shape",
                    "Where the new normals come from. Voxel Envelope: a volume wrapped around spheres scattered over the foliage. " +
                    "Sphere and Hemisphere: one smooth shape, stretched to the fit bounds; no Scatter, Smooth or Remesh.", settings.normalSource);
                if (!root) UiStatus.Line(UiState.NotRun, "Select a foliage object in the scene.");
                if (!string.IsNullOrEmpty(sourcePreview.Error)) UiStatus.Message(UiState.Warning, sourcePreview.Error);
            });
        }

        void DrawCapture(string busy)
        {
            var stage = StageRow(FoliageNormalsPipeline.Stage.Capture,
                "Read the foliage faces of every LOD. Normals go to the selected mesh family in every LOD; selected submesh numbers follow their materials across LODs.");
            if (!UiStageRow.Header(Fold + "Capture", stage)) return;
            settings.lod0Only = UiFields.Check("LOD0 proxy source", "Build the proxy from LOD0 only; off: from the lowest LOD there is.", settings.lod0Only);
            settings.selection = UiFields.Choice("Foliage faces", "Which faces are foliage: they get the new normals and build the proxy.", settings.selection);
            DrawRendererSelection();
            DrawFaceSelection();
            if (UiStageRow.Action("Capture", "Read the foliage faces again, dropping every later stage.", stage, busy ?? NoRoot))
                RunFrom(FoliageNormalsPipeline.Stage.Capture);
        }

        string NoRoot => root ? null : "Select a foliage object first.";

        void DrawRendererSelection()
        {
            bool useFilter = UiFields.Check("Choose renderers", "Take only the renderers ticked below.", settings.filterRenderers);
            if (useFilter && !settings.filterRenderers)
            {
                settings.renderers = (MeshRenderer[])availableRenderers.Clone();
            }

            settings.filterRenderers = useFilter;
            if (useFilter)
            {
                var selected = new List<MeshRenderer>(settings.renderers);
                foreach (var r in availableRenderers)
                {
                    ToggleList(selected, r, r.name);
                }

                settings.renderers = selected.ToArray();
                if (selected.Count == 0) UiStatus.Line(UiState.Warning, "No renderer ticked: tick at least one before Capture.");
            }
            else
            {
                settings.renderers = Array.Empty<MeshRenderer>();
            }
        }

        void DrawFaceSelection()
        {
            if (settings.selection == FoliageFaceSelection.SelectedMaterials)
            {
                var selected = new List<Material>(settings.materials);
                foreach (var m in availableMaterials)
                {
                    ToggleList(selected, m, m.name);
                }

                settings.materials = selected.ToArray();
            }
            if (settings.selection == FoliageFaceSelection.SelectedSubmeshIndices)
            {
                var selected = new List<int>(settings.submeshes);
                for (int i = 0; i < submeshCount; i++)
                {
                    ToggleList(selected, i, "Submesh " + i);
                }

                settings.submeshes = selected.ToArray();
            }
        }

        void DrawScatter(string busy)
        {
            var stage = StageRow(FoliageNormalsPipeline.Stage.Scatter, "Scatter spheres over the foliage faces: the volume the proxy wraps.");
            if (!UiStageRow.Header(Fold + "Scatter", stage)) return;
            settings.sampleByCount = UiFields.Check("By primitive count", "An exact count of spheres spread by surface area; off: by spacing.", settings.sampleByCount);
            settings.maximumPrimitiveCount = Mathf.Clamp(UiFields.DelayedInt(settings.sampleByCount ? "Primitive count" : "Maximum primitives",
                $"Spheres in all, 1 to {FoliageNormalsSettings.HardPrimitiveCap:N0}; with a count the radius follows the density.", settings.maximumPrimitiveCount),
                1, FoliageNormalsSettings.HardPrimitiveCap);
            if (!settings.sampleByCount)
            {
                settings.relativeSpacing = UiFields.Check("Relative to bounds", "Spacing as a share of the model's diagonal; off: in capture units.", settings.relativeSpacing);
                settings.sampleSpacing = UiFields.Float(settings.relativeSpacing ? "Spacing / diagonal" : "Spacing", "The distance between spheres.", settings.sampleSpacing);
                settings.minimumSamplesPerIsland = UiFields.IntSlider("Minimum / island", "Spheres every separate piece of foliage gets at least.", settings.minimumSamplesPerIsland, 1, 100);
                settings.includeSourceVertices = UiFields.Check("Include vertices", "A sphere on every vertex too.", settings.includeSourceVertices);
                settings.includeTriangleCentroids = UiFields.Check("Include centroids", "A sphere in every triangle's centre too.", settings.includeTriangleCentroids);
                settings.dedupSpacingFraction = UiFields.Slider("Dedup / spacing", "Spheres closer than this share of the spacing become one.", settings.dedupSpacingFraction, .001f, 1);
            }
            settings.radiusMultiplier = UiFields.Slider("Radius / spacing", "A sphere's radius as a share of the spacing.", settings.radiusMultiplier, .1f, 10);
            settings.sampleRadiusVariation = UiFields.Slider("Radius variation", "Random radius spread around the base size. Zero keeps uniform spheres; Seed repeats the pattern.", settings.sampleRadiusVariation, 0, .95f);
            settings.deterministicSeed = UiFields.Int("Seed", "The same seed gives the same spheres.", settings.deterministicSeed);
            if (UiStageRow.Action("Scatter", "Scatter the spheres, dropping the proxy built from the old ones.", stage, busy ?? NoRoot))
                RunFrom(FoliageNormalsPipeline.Stage.Scatter);
        }

        void DrawEnvelope(string busy)
        {
            var stage = StageRow(FoliageNormalsPipeline.Stage.Envelope, "Wrap the spheres in one closed surface through a voxel grid.");
            if (!UiStageRow.Header(Fold + "Envelope", stage)) return;
            settings.voxelResolution = UiFields.IntSlider("Voxel resolution", "Voxels along the longest side: finer follows the spheres closer, with more triangles.", settings.voxelResolution, 4, 256);
            settings.primitiveSubdivision = UiFields.IntSlider("Sphere subdivision", "How round each sphere is when voxelized.", settings.primitiveSubdivision, 0, 1);
            settings.automaticProxyTriangleBudget = UiFields.Check("Automatic triangle budget",
                $"The budget fits the proxy, up to {FoliageNormalsSettings.HardProxyTriangleCap:N0} triangles; the voxel resolution is kept.", settings.automaticProxyTriangleBudget);
            if (!settings.automaticProxyTriangleBudget)
                settings.maximumProxyTriangles = Mathf.Clamp(UiFields.DelayedInt("Triangle budget", "The most triangles the proxy may have.", settings.maximumProxyTriangles),
                    4, FoliageNormalsSettings.HardProxyTriangleCap);
            DrawEnvelopeBudgetRecovery(busy);
            if (UiStageRow.Action("Build Proxy", "Build the proxy, dropping the later stages.", stage, busy ?? NoRoot))
                RunFrom(FoliageNormalsPipeline.Stage.Envelope);
        }

        void DrawEnvelopeBudgetRecovery(string busy)
        {
            var failure = pipeline.EnvelopeBudgetExceeded;
            if (failure == null) return;
            if (failure.TriangleCount > FoliageNormalsSettings.HardProxyTriangleCap)
            {
                UiStatus.Message(UiState.Error, $"{pipeline.Status} The proxy exceeds the {FoliageNormalsSettings.HardProxyTriangleCap:N0}-triangle hard cap: lower Voxel resolution and build again.");
                return;
            }
            UiStatus.Message(UiState.Error, pipeline.Status);
            if (UiActions.Button($"Set budget to {failure.TriangleCount:N0} and rebuild", "Raise the budget to what the proxy needs and build it again.",
                    UiRole.Neutral, busy) && pipeline.IncreaseEnvelopeBudget(settings, root))
            {
                GUI.changed = true;
                _ = Run(FoliageNormalsPipeline.Stage.Envelope);
            }
        }

        void DrawSmooth(string busy)
        {
            var stage = StageRow(FoliageNormalsPipeline.Stage.Smooth, "Smooth the proxy (Taubin) so its normals turn gently.");
            if (!UiStageRow.Header(Fold + "Smooth", stage)) return;
            settings.smoothingIterations = UiFields.IntSlider("Iterations", "Smoothing passes; 0 keeps the voxel surface.", settings.smoothingIterations, 0, 100);
            settings.smoothingStrength = UiFields.Slider("Strength", "How far a pass moves the surface.", settings.smoothingStrength, 0, 1);
            if (UiSection.Fold(Fold + "Taubin", "Taubin parameters", false))
            {
                settings.lambda = UiFields.Float("Lambda (+)", "The shrinking step of a pass.", settings.lambda);
                settings.mu = UiFields.Float("Mu (−)", "The inflating step that keeps the volume.", settings.mu);
            }
            if (UiStageRow.Action("Smooth", "Smooth the proxy again, dropping the later stages.", stage, busy ?? NoRoot))
                RunFrom(FoliageNormalsPipeline.Stage.Smooth);
        }

        void DrawRemesh(string busy)
        {
            var stage = StageRow(FoliageNormalsPipeline.Stage.Remesh,
                "Even out the proxy's triangles: split, collapse and flip edges, then relax and project onto the smoothed envelope. Transfer uses this final proxy.");
            if (!settings.remeshProxy) stage.State = UiState.Skipped;
            if (!UiStageRow.Header(Fold + "Remesh", stage, ref settings.remeshProxy)) return;
            settings.remeshEdgeLength = UiFields.Float("Edge length", "The target edge length; 0: the envelope's mean edge length.", settings.remeshEdgeLength);
            settings.remeshIterations = UiFields.IntSlider("Iterations", "Remesh passes.", settings.remeshIterations, 1, 20);
            settings.remeshRelaxation = UiFields.Slider("Tangential relaxation", "How far vertices slide along the surface to even out the triangles.", settings.remeshRelaxation, 0, 1);
            if (UiStageRow.Action("Remesh", "Remesh the proxy again, dropping the transfer.", stage, busy ?? NoRoot))
                RunFrom(FoliageNormalsPipeline.Stage.Remesh);
        }

        void DrawShape(string busy)
        {
            var stage = StageRow(FoliageNormalsPipeline.Stage.Envelope,
                "One smooth shape with smooth surface normals, read by the same nearest-triangle transfer.");
            if (!UiStageRow.Header(Fold + "Shape", stage)) return;
            settings.autoFitProxy = UiFields.Check("Auto fit", "Fit the shape to the meshes the proxy is built from.", settings.autoFitProxy);
            if (settings.autoFitProxy)
                settings.proxyFit = UiFields.Choice("Fit to",
                    "Object Bounding Box: each axis fits the full bounds of the proxy's meshes, excluded submeshes too; other renderers and transfer-only LODs do not enlarge it.",
                    settings.proxyFit);
            settings.proxyCenter = UiFields.Vector(settings.autoFitProxy ? "Center offset" : "Center", "In the root's local space.", settings.proxyCenter);
            if (settings.autoFitProxy)
                settings.proxyRadiusScale = UiFields.Slider("Size multiplier", "The fitted size times this.", settings.proxyRadiusScale, .01f, 4);
            else
                settings.proxyRadius = UiFields.Float("Radius", "In capture units.", settings.proxyRadius);
            if (settings.normalSource == FoliageNormalSource.Hemisphere)
                settings.proxyRotation = UiFields.Vector("Rotation",
                    "In the root's local space. An open hemisphere, no base cap, its axis the root's +Y; auto fit puts its base at the bottom of the fit bounds along that axis.",
                    settings.proxyRotation);
            settings.proxySegments = (UiFields.IntSlider("Segments", "Segments around the shape, a multiple of 4.", settings.proxySegments, 16, 128) + 2) / 4 * 4;
            if (UiStageRow.Action("Build Proxy", "Build the shape, dropping the transfer.", stage, busy ?? NoRoot))
                RunFrom(FoliageNormalsPipeline.Stage.Envelope);
        }

        void DrawTransfer(string busy)
        {
            var stage = StageRow(FoliageNormalsPipeline.Stage.Transfer, "Give every foliage vertex the normal of the nearest point of the proxy, in every LOD.");
            if (!UiStageRow.Header(Fold + "Transfer", stage)) return;
            settings.maxTransferDistance = UiFields.Float("Max distance", "Vertices farther from the proxy keep their normal; 0: chosen from the model.", settings.maxTransferDistance);
            settings.transferBlend = UiFields.Slider("Blend", "1: the proxy's normal; less: blended with the vertex's own.", settings.transferBlend, 0, 1);
            settings.alignToOriginalHemisphere = UiFields.Check("Align original hemisphere", "Flip a new normal that points away from the face's own side.", settings.alignToOriginalHemisphere);
            settings.gpuProjection = UiFields.Check("GPU projection", "Find the nearest proxy points on the GPU.", settings.gpuProjection);
            settings.recalculateTangents = UiFields.Check("Recalculate tangents", "Tangents from the new normals.", settings.recalculateTangents);
            settings.relaxTransferredNormals = UiFields.Check("Relax normals",
                "Smooth directions across connected selected faces after the transfer, in every target LOD. Geometry, excluded faces and missed vertices stay unchanged.",
                settings.relaxTransferredNormals);
            if (settings.relaxTransferredNormals)
            {
                settings.normalRelaxIterations = UiFields.IntSlider("Relax iterations", "Relaxing passes over the new normals.", settings.normalRelaxIterations, 0, 100);
                settings.normalRelaxStrength = UiFields.Slider("Relax strength", "How far a pass turns a normal toward its neighbours.", settings.normalRelaxStrength, 0, 1);
            }
            if (UiStageRow.Action(settings.relaxTransferredNormals ? "Transfer + relax" : "Transfer",
                    "Transfer the normals again with the proxy kept.", stage, busy ?? NoRoot))
                RunFrom(FoliageNormalsPipeline.Stage.Transfer);
        }

        void DrawOutput(string busy)
        {
            UiSection.Gap();
            if (UiActions.Primary("Build + Transfer", "Run every stage not yet run, through Transfer.", busy ?? NoRoot))
            {
                _ = Run(FoliageNormalsPipeline.Stage.Transfer);
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                string applyBlocked = busy ?? (!CanApplyPreview ? "Build and transfer a current result first."
                    : pipeline.InPrefabMode ? "Not in Prefab Mode: open the object in a scene to apply the result." : null);
                if (UiActions.Button("Apply to Scene", "Put the new normals on the scene's meshes, one Undo step.", UiRole.Apply, applyBlocked))
                    ApplyToScene();
                if (UiActions.Button("Clear", "Drop every stage's result.", UiRole.Danger, busy))
                    pipeline.ClearFrom(FoliageNormalsPipeline.Stage.Capture);
            }
            UiStatus.Note(FoliageFbxExport.Available ? "Save to FBX with the shared footer below."
                : "Install Unity FBX Exporter (com.unity.formats.fbx) to save a separate FBX.");
            if (!pipeline.IsRunning) UiStatus.Note(pipeline.Status);
        }

        static void ToggleList<T>(List<T> list, T value, string label)
        {
            bool had = list.Contains(value), use = EditorGUILayout.ToggleLeft(label, had);
            if (use && !had)
            {
                list.Add(value);
            }
            else if (!use && had)
            {
                list.Remove(value);
            }
        }

        void RunFrom(FoliageNormalsPipeline.Stage stage)
        {
            pipeline.ClearFrom(stage);
            _ = Run(stage);
        }

        void DrawPreviewSettings()
        {
            if (!UiSection.Fold(Fold + "Preview", "Preview", true, PreviewName(preview))) return;
            EditorGUI.BeginChangeCheck();
            preview = UiFields.Choice("Display",
                "Selection Mask: green = proxy source, amber = transfer only in other LODs, grey = excluded. Primitive Samples: translucent spheres at the Scatter radius. " +
                "Proxy And Mesh: the latest proxy, or the Scatter spheres before Build Proxy. Before/After keeps the camera fixed; Side by side shows both.", preview);
            DrawNormalComparison();
            DrawLodPreview();
            using (new EditorGUI.DisabledScope(pipeline.Samples == null))
                showSamplePoints = UiFields.Check("Sample points", "The points Scatter took, in green.", showSamplePoints);
            if (UsesScatterPreview) showSphereEdges = UiFields.Check("Sphere edges", "The spheres' wireframe.", showSphereEdges);
            else showProxyEdges = UiFields.Check("Proxy edges", "The proxy's wireframe.", showProxyEdges);
            if (CombinedPreview)
            {
                showProxySurface = UiFields.Check(UsesScatterPreview ? "Sphere surface" : "Proxy surface", "Its surface, see-through, over the model.", showProxySurface);
                using (new EditorGUI.DisabledScope(!showProxySurface))
                    proxyOpacity = UiFields.Slider("Opacity", "How solid that surface is.", proxyOpacity, 0, 1);
            }
            if (EditorGUI.EndChangeCheck()) Repaint();
        }

        static string PreviewName(Preview p) => ObjectNames.NicifyVariableName(p.ToString());

        // The hub's LOD row picks the level shown, as the tab's Preview LOD field does, where the tab has that level.
        public void OnPreviewLodPicked(int lod)
        {
            var levels = sourcePreview.Levels.Length > 0 ? sourcePreview.Levels : pipeline.LodLevels;
            if (Array.IndexOf(levels, lod) < 0 || previewLod == lod) return;
            previewLod = lod;
            Repaint();
        }

        void DrawLodPreview()
        {
            var levels = sourcePreview.Levels.Length > 0 ? sourcePreview.Levels : pipeline.LodLevels;
            if (levels.Length == 0) return;
            int index = Math.Max(0, Array.IndexOf(levels, previewLod));
            previewLod = levels[UiFields.Popup("Preview LOD", $"{pipeline.Targets.Count} meshes in all LODs, {pipeline.CaptureSourceCount} proxy sources.",
                index, Array.ConvertAll(levels, level => "LOD" + level))];
        }

        static readonly GUIContent[] Comparison =
        {
            new GUIContent("Before", "The model's own normals."),
            new GUIContent("After", "The transferred normals."),
            new GUIContent("Side by side", "Before on the left, after on the right."),
        };

        void DrawNormalComparison()
        {
            bool inPlace = preview == Preview.TransferredNormals || preview == Preview.ProxyAndMesh;
            int current = preview == Preview.BeforeAfter ? 2 : inPlace ? (afterNormals ? 1 : 0) : -1;
            string noResult = pipeline.Has(FoliageNormalsPipeline.Stage.Transfer) ? null : "Transfer first.";
            int pressed;
            // On a row of its own: beside a label the three would not fit the sidebar.
            using (new EditorGUILayout.HorizontalScope())
            {
                pressed = UiActions.SegmentPressed(current, Comparison, new[] { null, noResult, noResult });
                GUILayout.FlexibleSpace();
            }
            if (pressed == 0 || pressed == 1) SetNormalComparison(pressed == 1);
            else if (pressed == 2) preview = Preview.BeforeAfter;
            showNormalDirections = UiFields.Check("Normal directions", "Lines along the normals: before in cyan, after in yellow.", showNormalDirections);
            if (showNormalDirections) normalLength = UiFields.Slider("Line length", "As a share of the model's diagonal.", normalLength, .001f, .1f);
        }

        internal void SetNormalComparison(bool after)
        {
            afterNormals = after;
            if (preview != Preview.ProxyAndMesh) preview = Preview.TransferredNormals;
            Repaint();
        }

        internal async Task Run(FoliageNormalsPipeline.Stage to)
        {
            var runRoot = root;
            cancelling = false;
            if (await pipeline.Run(runRoot, settings, to) && runRoot == root && !hasPendingRoot)
            {
                switch (to)
                {
                    case FoliageNormalsPipeline.Stage.Capture:
                        preview = Preview.SelectionMask;
                        break;
                    case FoliageNormalsPipeline.Stage.Scatter:
                        preview = Preview.PrimitiveSamples;
                        break;
                    case FoliageNormalsPipeline.Stage.Envelope:
                        preview = Preview.SourceProxy;
                        break;
                    case FoliageNormalsPipeline.Stage.Smooth:
                        preview = Preview.SmoothedProxy;
                        break;
                    case FoliageNormalsPipeline.Stage.Remesh:
                        preview = Preview.TransferProxy;
                        break;
                    default:
                        preview = Preview.TransferredNormals;
                        afterNormals = true;
                        break;
                }
            }
            cancelling = false;
            Repaint();
        }
        internal void ApplyToScene()
        {
            try { pipeline.Apply(); }
            catch (Exception e)
            {
                previewCanApply = null;
                UvtLog.Error("[Foliage] " + e.Message);
            }
            Repaint();
        }
        public void ExportFbx(bool overwriteSource)
        {
            if (!overwriteSource) { SaveFbx(); return; }
            assetWriteInProgress = true;
            try
            {
                // The foliage result is written and released as a whole: every file or none (no Save Selected).
                var saved = pipeline.OverwriteFbx(sources => FbxOverwritePrompt.Ask(FbxOverwritePrompt.Title,
                    "foliage normals and tangents of the selected submeshes in every captured LOD", sources.Select(path => (path, -1)),
                    partial: false, changes: FbxSaveChanges.Channels(FbxExportIntent.Normals | FbxExportIntent.Tangents) + " of foliage").Count > 0);
                if (saved.Length > 0) UvtLog.Info("[Foliage] Overwritten FBX: " + string.Join(", ", saved));
            }
            catch (Exception e) { UvtLog.Error("[Foliage] " + e.Message); }
            finally
            {
                assetWriteInProgress = false;
                OnRefresh();
                Repaint();
            }
        }

        void SaveFbx()
        {
            string folder = UiDialogs.OpenFolder("Save separate foliage FBX", Application.dataPath, "");
            if (string.IsNullOrEmpty(folder))
            {
                return;
            }

            try
            {
                var saved = pipeline.SaveFbx(FileUtil.GetProjectRelativePath(folder));
                UvtLog.Info("[Foliage] Saved separate FBX: " + string.Join(", ", saved));
            }
            catch (Exception e) { UvtLog.Error("[Foliage] " + e.Message); }
        }
        void DrawDiagnostics()
        {
            if (!pipeline.Has(FoliageNormalsPipeline.Stage.Capture) || !UiSection.Fold(Fold + "Numbers", "Numbers", false)) return;
            var s = pipeline.Samples;
            if (s != null)
            {
                EditorGUILayout.LabelField($"{s.faces:N0} selected faces · area {s.area:G5} · {s.islands:N0} islands\n" +
                $"{s.generated:N0} samples → {s.deduplicated:N0} dedup → {s.samples.Length:N0} primitives · {s.skippedDegenerate} degenerate\n" +
                $"Neighbour min/mean/max: {s.minNeighbour:G4}/{s.meanNeighbour:G4}/{s.maxNeighbour:G4}", EditorStyles.wordWrappedMiniLabel);
                if (pipeline.Primitives?.Length > 0)
                    EditorGUILayout.LabelField($"Base sphere radius: {s.spacing * settings.radiusMultiplier:G5} capture units · variation ±{settings.sampleRadiusVariation:P0} · Scatter preview: {pipeline.ScatterPreviewCount:N0} / {pipeline.Primitives.Length:N0} spheres", EditorStyles.wordWrappedMiniLabel);
                if (s.retainedForIslandMinimum > 0)
                    EditorGUILayout.LabelField($"{s.retainedForIslandMinimum:N0} close samples retained to preserve Minimum / island.", EditorStyles.wordWrappedMiniLabel);
            }

            if (pipeline.Envelope != null)
            {
                EditorGUILayout.LabelField($"{pipeline.Envelope.TriangleCount:N0} proxy triangles · {pipeline.ProxyComponents} components", EditorStyles.miniLabel);
            }

            if (pipeline.ShapeProxy != null)
            {
                EditorGUILayout.LabelField($"{pipeline.ProxyName}\nCenter {pipeline.ShapeProxy.center} · radii {pipeline.ShapeProxy.radii} · axis {pipeline.ShapeProxy.axis}", EditorStyles.wordWrappedMiniLabel);
            }

            if (pipeline.SmoothDiagnostics != null)
            {
                EditorGUILayout.LabelField($"Volume change: {pipeline.SmoothDiagnostics.VolumeChange:P1}", EditorStyles.miniLabel);
            }

            if (pipeline.RemeshDiagnostics != null)
            {
                EditorGUILayout.LabelField(pipeline.RemeshDiagnostics.ToString(), EditorStyles.wordWrappedMiniLabel);
            }

            if (pipeline.TransferDiagnostics != null)
            {
                EditorGUILayout.LabelField(pipeline.TransferDiagnostics.ToString(), EditorStyles.wordWrappedMiniLabel);
            }
        }

        bool CombinedPreview => preview == Preview.ProxyAndMesh || preview == Preview.PrimitiveSamples;
        bool UsesScatterPreview => preview == Preview.PrimitiveSamples ||
            preview == Preview.ProxyAndMesh && !pipeline.RemeshedMesh && !pipeline.SmoothedMesh && !pipeline.EnvelopeMesh;

        public bool Get3DContent(List<MeshViewport3D.Item> items)
        {
            ValidateComparisonPreview();
            var proxy = PreviewProxy();
            if (proxy && !CombinedPreview)
            {
                items.Add(new MeshViewport3D.Item(proxy, Matrix4x4.identity));
                return true;
            }
            // Worked out once for every source: the offset is the bounds of them all, and a level's root has thousands.
            float offset = preview == Preview.BeforeAfter ? ComparisonOffset() : 0;
            var targets = TargetsByRenderer();
            foreach (var source in sourcePreview.Sources(previewLod))
            {
                if (preview == Preview.SelectionMask && source.mask)
                {
                    items.Add(new MeshViewport3D.Item(source.mask, source.matrix) { ShadingOverride = MeshViewport3D.Shading.VertexColors });
                    continue;
                }
                FoliageTargetSnapshot target = null;
                if (source.renderer != null) targets.TryGetValue(source.renderer, out target);
                AddTargetPreview(items, source, target, offset);
            }
            if (CombinedPreview && proxy)
                items.Add(new MeshViewport3D.Item(proxy, Matrix4x4.identity) { WireOnly = true, SuppressWire = UsesScatterPreview ? !showSphereEdges : !showProxyEdges });
            return true;
        }

        Mesh PreviewProxy()
        {
            switch (preview)
            {
                case Preview.PrimitiveSamples: return pipeline.ScatterMesh;
                case Preview.SourceProxy: return pipeline.EnvelopeMesh;
                case Preview.SmoothedProxy: return pipeline.SmoothedMesh;
                case Preview.TransferProxy: return pipeline.RemeshedMesh;
                case Preview.ProxyAndMesh:
                    if (pipeline.RemeshedMesh) return pipeline.RemeshedMesh;
                    if (pipeline.SmoothedMesh) return pipeline.SmoothedMesh;
                    return pipeline.EnvelopeMesh ? pipeline.EnvelopeMesh : pipeline.ScatterMesh;
                default: return null;
            }
        }

        // The pipeline's targets by renderer, the first for a renderer: a lookup instead of a search per source.
        Dictionary<MeshRenderer, FoliageTargetSnapshot> TargetsByRenderer()
        {
            var byRenderer = new Dictionary<MeshRenderer, FoliageTargetSnapshot>();
            foreach (var target in pipeline.Targets)
                if (target?.renderer != null && !byRenderer.ContainsKey(target.renderer)) byRenderer.Add(target.renderer, target);
            return byRenderer;
        }

        void AddTargetPreview(List<MeshViewport3D.Item> items, FoliageNormalsPreview.Source source, FoliageTargetSnapshot target, float offset)
        {
            var original = target?.original ? target.original : source.mesh;
            var result = target?.working ? target.working : original;
            if (preview == Preview.BeforeAfter)
            {
                items.Add(new MeshViewport3D.Item(original, Matrix4x4.Translate(Vector3.left * offset) * source.matrix, source.materials));
                items.Add(new MeshViewport3D.Item(result, Matrix4x4.Translate(Vector3.right * offset) * source.matrix, source.materials));
            }
            else
            {
                bool after = (preview == Preview.TransferredNormals || preview == Preview.ProxyAndMesh) && afterNormals;
                items.Add(new MeshViewport3D.Item(after ? result : original, source.matrix, source.materials));
            }
        }

        public void OnDraw3D(MeshViewport3D view)
        {
            DrawCombinedProxySurface(view);
            if (showProxyEdges && !view.Wireframe && !CombinedPreview)
            {
                var proxy = PreviewProxy();
                if (proxy)
                {
                    view.DrawWire(proxy, Matrix4x4.identity, view.WireColor);
                }
            }
            if (showSamplePoints && pipeline.Samples != null)
            {
                DrawSamples(view);
            }
            if (!showNormalDirections)
            {
                return;
            }

            var before = new List<Vector3>();
            var after = new List<Vector3>();
            AppendPreviewNormalLines(before, after);
            view.DrawLines(before, Matrix4x4.identity, FoliagePalette.NormalBefore);
            view.DrawLines(after, Matrix4x4.identity, FoliagePalette.NormalAfter);
        }

        void DrawCombinedProxySurface(MeshViewport3D view)
        {
            if (!CombinedPreview || !showProxySurface || proxyOpacity <= 0) return;
            var proxy = PreviewProxy();
            if (proxy) view.DrawHighlightMesh(proxy, Matrix4x4.identity, FoliagePalette.ProxySurface(proxyOpacity));
        }

        internal void AppendPreviewNormalLines(List<Vector3> before, List<Vector3> after)
        {
            float offset = preview == Preview.BeforeAfter ? ComparisonOffset() : 0;
            float length = (pipeline.Has(FoliageNormalsPipeline.Stage.Capture) ? pipeline.CaptureBounds : sourcePreview.Bounds(previewLod)).size.magnitude * normalLength;
            var targets = TargetsByRenderer();
            foreach (var source in sourcePreview.Sources(previewLod))
            {
                FoliageTargetSnapshot t = null;
                if (source.renderer != null) targets.TryGetValue(source.renderer, out t);
                if (t == null)
                {
                    if (!pipeline.Has(FoliageNormalsPipeline.Stage.Capture))
                        FoliageNormalsPreview.AppendSourceNormalLines(source, length, before);
                    continue;
                }
                AppendTargetNormalLines(t, offset, length, before, after);
            }
        }

        void AppendTargetNormalLines(FoliageTargetSnapshot target, float offset, float length, List<Vector3> before, List<Vector3> after)
        {
            bool resultNormals = afterNormals && (preview == Preview.TransferredNormals || preview == Preview.ProxyAndMesh);
            if (preview == Preview.BeforeAfter || !resultNormals)
                FoliageNormalsPreview.AppendNormalLines(target, false, Vector3.left * offset, length, before);
            if (preview == Preview.BeforeAfter || resultNormals)
                FoliageNormalsPreview.AppendNormalLines(target, true, Vector3.right * offset, length, after);
        }

        float ComparisonOffset()
        {
            var bounds = pipeline.CaptureBounds;
            if (sourcePreview.Sources(previewLod).Any()) bounds.Encapsulate(sourcePreview.Bounds(previewLod));
            var size = bounds.size;
            return (size.x > 0 ? size.x : size.magnitude) * .65f;
        }

        void DrawSamples(MeshViewport3D view)
        {
            var p = pipeline.Samples.samples;
            var subset = new List<Vector3>();
            int n = Math.Min(FoliagePrimitiveBuilder.MaximumPreviewPrimitives, p.Length);
            for (int i = 0; i < n; i++)
            {
                subset.Add(p[(int)((long)i * p.Length / n)]);
            }

            view.DrawPoints(subset, Matrix4x4.identity, FoliagePalette.Samples, 4);
        }

        public override void OnDrawStatusBar() => GUILayout.Label($"{pipeline.RunningStage?.ToString() ?? "Foliage"} · {pipeline.NormalSource} · {pipeline.ElapsedSeconds:F1}s · {pipeline.Primitives?.Length ?? 0:N0} primitives · {(pipeline.Remeshed ?? pipeline.Smoothed ?? pipeline.Envelope)?.TriangleCount ?? 0:N0} proxy triangles / {pipeline.ProxyComponents} components · {pipeline.TransferDiagnostics?.transferred ?? 0:N0} transferred / {pipeline.TransferDiagnostics?.misses ?? 0:N0} missed");
    }
}
