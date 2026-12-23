// FoliageNormalsTool.cs — the Foliage Normals tab: the plant it works on, the run, what of the
// result is current, kept or only in memory, saving, and the 3D view. Its column is
// FoliageNormalsTool.Sidebar.cs. The pipeline runs as the tab's own work: it goes on behind
// another tab, progress and Cancel stand in the hub's strip.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    [MeshLabTool("foliage_normals", MeshLabLibraries.Geometry, MeshLabLibraries.Remesh, MeshLabLibraries.VertexChannels, MeshLabLibraries.Assets)]
    internal sealed partial class FoliageNormalsTool : MeshLabTab, IUvTool3D, IUvToolFbxExport, IUvToolPreviewLod, IUvToolSave, IUvToolUnsaved, IUvToolWorkRoot
    {
        internal enum Preview
        {
            SourceCards, SelectionMask, PrimitiveSamples, SourceProxy, SmoothedProxy, TransferProxy, ProxyAndMesh, TransferredNormals, BeforeAfter
        }
        public override string ToolName => "Foliage Normals";
        public override string ToolId => "foliage_normals";
        public override int ToolOrder => 36;
        internal readonly FoliageNormalsPipeline pipeline = new FoliageNormalsPipeline();
        internal FoliageNormalsSettings settings = Defaults();
        internal GameObject root;
        internal Preview preview = Preview.SelectionMask;
        internal bool afterNormals = true, showNormalDirections;
        internal bool followSelection = true;
        internal readonly FoliageNormalsPreview sourcePreview = new FoliageNormalsPreview();
        GameObject lastSelection;
        // Another plant is selected while this one's result is not saved: it is taken once the result is saved or dropped.
        bool heldBack;
        // The user let the run in flight go: what it made goes as soon as it stops.
        bool dropWhenIdle;
        bool pendingHierarchyRefresh;
        bool previewCaptured;
        GameObject previewCapturedRoot;
        float normalLength = .025f;
        internal int previewLod;
        bool showSphereEdges, assetWriteInProgress, cancelling, reloadHooked;
        // The tab was left: its model preview is let go until it is shown again (a run may go on meanwhile).
        bool away;
        internal bool showSamplePoints;
        public bool CanExportFbx => FoliageFbxExport.Available && saveProblem == null && CanApplyPreview;
        internal bool showProxyEdges = true, showProxySurface = true;
        internal float proxyOpacity = .25f;

        // What drawing asks of the result, worked out once and again after an event that can change it (ResultChanged):
        // the first compares the meshes read with the scene's.
        bool? currentResult, appliedResult, defaultStages;
        bool staleRead;
        FoliageNormalsPipeline.Stage? staleStage;
        void ResultChanged()
        {
            currentResult = appliedResult = defaultStages = null;
            staleRead = false;
        }

        /// <summary>The first stage made with other settings than those on the screen; null when the result is of these.</summary>
        internal FoliageNormalsPipeline.Stage? StaleStage
        {
            get
            {
                if (staleRead) return staleStage;
                staleStage = pipeline.StaleFrom(settings, root);
                staleRead = true;
                return staleStage;
            }
        }

        /// <summary>There is a result of these settings and of the plant as it is: it can be applied and saved.</summary>
        internal bool CanApplyPreview
        {
            get
            {
                if (pipeline.IsRunning || !pipeline.Has(FoliageNormalsPipeline.Stage.Transfer) || StaleStage != null) return false;
                currentResult ??= pipeline.CanApply;
                return currentResult.Value;
            }
        }

        bool Applied => appliedResult ??= pipeline.IsApplied;

        // Why the plant's normals cannot be saved into its FBX, known from the moment it is selected; null when they can.
        string saveProblem;
        bool saveProblemTangents;
        // The leaves the 3D view paints were read for this choice of them.
        string shownLeaves;
        // The result a new FBX holds already: nothing is lost with it.
        FoliageNormalTransfer.Diagnostics keptResult;
        // What the last Apply or save did, until the next run.
        string outcome;
        internal string Outcome => outcome;
        UiState outcomeState;
        bool outcomeCarried;

        MeshRenderer[] availableRenderers = Array.Empty<MeshRenderer>();
        Material[] availableMaterials = Array.Empty<Material>(), likelyLeaves = Array.Empty<Material>();
        string[] submeshNames = Array.Empty<string>();
        bool plantInPrefab;
        const string Prefs = "MeshLab.FoliageNormals.Settings";
        const string Fold = "FoliageNormals.";
        const string RunningBlock = "Foliage Normals is running: wait, or Cancel it in the strip at the bottom.";

        static FoliageNormalsSettings Defaults() => new FoliageNormalsSettings { sampleByCount = true, maximumPrimitiveCount = 2000 };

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
            ResultChanged();
            if (!pipeline.IsRunning)
            {
                cancelling = false;
                if (dropWhenIdle)
                {
                    dropWhenIdle = false;
                    DropResult();
                    return;
                }
            }
            if (IsActive) RefreshHierarchyWhenIdle();
            ValidateComparisonPreview();
            bool captured = pipeline.Has(FoliageNormalsPipeline.Stage.Capture);
            if (captured != previewCaptured || pipeline.CapturedRoot != previewCapturedRoot)
            {
                previewCaptured = captured;
                previewCapturedRoot = pipeline.CapturedRoot;
                ReadSaveProblem();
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
            FollowWaitingSelection();
            // The result was kept while the tab was away; a plant changed in the scene meanwhile drops it.
            ResultChanged();
            if (!pipeline.IsRunning)
            {
                RefreshFilters();
                DropChangedPlant();
                ReadSaveProblem();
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
            heldBack = false;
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
            if (heldBack && !pipeline.IsRunning && Unsaved == null)
            {
                heldBack = false;
                lastSelection = null;
                FollowWaitingSelection();
            }
            if (pipeline.IsRunning)
            {
                Repaint();
            }
        }
        void Clear()
        {
            ResultChanged();
            pendingHierarchyRefresh = false;
            heldBack = false;
            sourcePreview.Dispose();
            EditorPrefs.SetString(Prefs, JsonUtility.ToJson(settings));
            pipeline.Dispose();
        }
        public override void OnRefresh()
        {
            if (assetWriteInProgress) return;
            ResultChanged();
            RefreshFilters();
            DropChangedPlant();
            ReadSaveProblem();
            // The model's preview is not built again for a tab that was left.
            if (!away) RefreshSourcePreview();
        }

        void HierarchyChanged()
        {
            ResultChanged();
            pendingHierarchyRefresh = true;
            RefreshHierarchyWhenIdle();
            Repaint();
        }

        void RefreshHierarchyWhenIdle()
        {
            if (!pendingHierarchyRefresh || pipeline.IsRunning || assetWriteInProgress) return;
            pendingHierarchyRefresh = false;
            RefreshFilters();
            DropChangedPlant();
            ReadSaveProblem();
            RefreshSourcePreview();
        }

        // A plant that was edited, moved or given other materials is no longer the one that was read: said, never silent.
        void DropChangedPlant()
        {
            bool made = pipeline.Has(FoliageNormalsPipeline.Stage.Transfer);
            pipeline.DropChangedSource(root);
            if (made && !pipeline.Has(FoliageNormalsPipeline.Stage.Transfer))
                Tell(UiState.Warning, $"The plant changed, so its new normals no longer fit it and were dropped. Press {FoliageNormalsWords.MakeNormals} again.");
        }

        /// <summary>
        /// A setting was changed. The result stays, marked as made with other settings (<see cref="StaleStage"/>), and
        /// cannot be saved until it is made again; setting the value back makes it current again.
        /// </summary>
        internal void SettingsChanged()
        {
            ResultChanged();
            pipeline.ForgetOtherBudgetFailure(settings, root);
            bool otherLeaves = shownLeaves != LeavesKey;
            if (otherLeaves || saveProblemTangents != settings.recalculateTangents) ReadSaveProblem();
            if (otherLeaves) RefreshSourcePreview();
            EditorPrefs.SetString(Prefs, JsonUtility.ToJson(settings));
        }

        string LeavesKey => FoliageNormalsPipeline.Key(FoliageNormalsPipeline.Stage.Capture, settings, root);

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
            heldBack = false;
            if (!selected || EditorUtility.IsPersistent(selected)) return;
            var next = FoliageLodSelection.SelectionRoot(selected);
            if (!next) return;
            if (next == root) return;
            // Selecting is a look at something: it never costs a result. The window says what is held and offers the choice.
            if (pipeline.IsRunning || Unsaved != null)
            {
                heldBack = true;
                return;
            }
            SetRoot(next);
        }

        // The plant selected during a run, or while the tab was away, takes the tab: why the run of the last plant failed
        // goes with that plant, so it is said beside the new one, by the old one's name.
        void FollowWaitingSelection()
        {
            var last = root;
            string failure = pipeline.Failure;
            FollowSelection();
            if (failure != null && last && root != last) Tell(UiState.Error, $"'{last.name}': {FoliageNormalsWords.Failure(failure)}");
        }

        // ── What is only in memory (the window keeps the model meanwhile) ──

        public string Unsaved
        {
            get
            {
                if (dropWhenIdle) return null;
                if (pipeline.IsRunning) return "the leaf normals being made";
                if (!pipeline.CapturedRoot) return null;
                if (pipeline.Has(FoliageNormalsPipeline.Stage.Transfer)) return ResultKept ? null : "the new leaf normals";
                // A shape left by a run that failed or was cancelled is no work of the user's.
                bool shape = pipeline.Has(FoliageNormalsPipeline.Stage.Envelope) && pipeline.Failure == null && !pipeline.WasCancelled;
                return shape ? "the shape for the leaf normals" : null;
            }
        }

        /// <summary>
        /// The plant the unsaved work is on. The window may show a part of it, or nothing where the plant is a parent
        /// with no LODGroup and no mesh of its own.
        /// </summary>
        public GameObject WorkRoot => pipeline.CapturedRoot ? pipeline.CapturedRoot : root;

        public bool OutlivesRoot => false;

        // In a new FBX, or on the scene object where no FBX can take it.
        bool ResultKept => ReferenceEquals(keptResult, pipeline.TransferDiagnostics) ||
            (saveProblem != null || !FoliageFbxExport.Available) && Applied;

        public void DropUnsaved()
        {
            if (!pipeline.IsRunning)
            {
                DropResult();
                return;
            }
            dropWhenIdle = true;
            CancelOwnWork();
        }

        void DropResult()
        {
            outcome = null;
            pipeline.ClearFrom(FoliageNormalsPipeline.Stage.Capture);
            if (!IsActive) return;
            lastSelection = null;
            FollowSelection();
        }

        void RefreshSourcePreview()
        {
            shownLeaves = LeavesKey;
            sourcePreview.Refresh(root, settings, pipeline);
        }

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
            // What a save said is still said beside the plant that follows it, once: a save lets the selection go on.
            if (outcomeState != UiState.Ok || outcomeCarried) outcome = null;
            outcomeCarried = true;
            pipeline.ClearFrom(FoliageNormalsPipeline.Stage.Capture);
            RefreshFilters();
            StartFromTheGuess();
            ReadSaveProblem();
            RefreshSourcePreview();
            Repaint();
        }

        // A new plant starts with its likely leaves ticked, or as the whole model where the names and the cut-outs tell
        // nothing apart: never with what the plant before it had. Submeshes stay the user's: there is no guess of them.
        void StartFromTheGuess()
        {
            if (settings.selection == FoliageFaceSelection.SelectedSubmeshIndices) return;
            bool tellsApart = likelyLeaves.Length > 0 && likelyLeaves.Length < availableMaterials.Length;
            settings.selection = tellsApart ? FoliageFaceSelection.SelectedMaterials : FoliageFaceSelection.AllTriangleSubmeshes;
            if (tellsApart) settings.materials = (Material[])likelyLeaves.Clone();
        }

        void RefreshFilters()
        {
            availableRenderers = root ? root.GetComponentsInChildren<MeshRenderer>() : Array.Empty<MeshRenderer>();
            plantInPrefab = root && PrefabStageUtility.GetPrefabStage(root) != null;
            var materials = new List<Material>();
            var listed = new HashSet<Material>();
            var submeshes = new List<List<string>>();
            foreach (var r in availableRenderers)
            {
                var slots = r.sharedMaterials;
                foreach (var m in slots)
                {
                    if (m && listed.Add(m)) materials.Add(m);
                }

                var mesh = FoliageLodSelection.SharedMesh(r);
                if (!mesh) continue;
                while (submeshes.Count < mesh.subMeshCount) submeshes.Add(new List<string>());
                for (int i = 0; i < mesh.subMeshCount && i < slots.Length; i++)
                    if (slots[i] && !submeshes[i].Contains(slots[i].name)) submeshes[i].Add(slots[i].name);
            }
            availableMaterials = materials.ToArray();
            likelyLeaves = FoliageLeafMaterials.Guess(availableMaterials);
            // A ticked material deleted since is no leaf any more, nor any choice the user can see.
            if (settings.materials.Any(material => !material)) settings.materials = settings.materials.Where(material => material).ToArray();
            submeshNames = submeshes.Select((names, i) => names.Count == 0 ? $"Submesh {i}" : $"Submesh {i}: {Listed(names)}").ToArray();
        }

        // ── Saving ──

        // The FBX import settings a save needs are looked at when the plant is taken, not after the work is done.
        void ReadSaveProblem()
        {
            saveProblemTangents = settings.recalculateTangents;
            saveProblem = null;
            if (!root || !FoliageFbxExport.Available) return;
            var read = new HashSet<string>();
            foreach (var mesh in LeafMeshes())
            {
                // A copy shown by a preview for a moment is not what a run reads.
                if (!mesh || (mesh.hideFlags & HideFlags.DontSave) != 0) continue;
                string path = AssetDatabase.GetAssetPath(mesh);
                if (!read.Add(path)) continue;
                saveProblem = FoliageFbxExport.Problem(mesh, settings.recalculateTangents);
                if (saveProblem != null) return;
            }
        }

        // The meshes whose leaves were read, or before a run those the run would read.
        IEnumerable<Mesh> LeafMeshes()
        {
            if (pipeline.Has(FoliageNormalsPipeline.Stage.Capture) && StaleStage != FoliageNormalsPipeline.Stage.Capture)
                return pipeline.Targets.Select(t => t.source);
            return availableRenderers.Where(HasLeaves).Select(FoliageLodSelection.ModelMesh);
        }

        bool HasLeaves(MeshRenderer renderer)
        {
            if (!renderer || !renderer.enabled || MeshNaming.IsCollision(renderer.name)) return false;
            if (settings.filterRenderers && Array.IndexOf(settings.renderers, renderer) < 0) return false;
            return settings.selection != FoliageFaceSelection.SelectedMaterials ||
                renderer.sharedMaterials.Any(material => Array.IndexOf(settings.materials, material) >= 0);
        }

        const string PressAgain = "The plant changed: press " + FoliageNormalsWords.MakeNormals + " again.";
        const string SettingsMoved = "Settings changed: press " + FoliageNormalsWords.MakeNormals + " first.";

        public string SaveNote => "Writes the new normals of the leaves, and their tangents, into the model's FBX, for every scene and prefab that uses it. Apply to Scene is not needed for it.";

        public string SaveBlockedBy
        {
            get
            {
                if (pipeline.IsRunning) return RunningBlock;
                if (!root) return "Select a plant first.";
                if (saveProblem != null) return saveProblem;
                if (!pipeline.Has(FoliageNormalsPipeline.Stage.Transfer)) return "No result yet: press " + FoliageNormalsWords.MakeNormals + ".";
                if (StaleStage != null) return SettingsMoved;
                return CanApplyPreview ? null : PressAgain;
            }
        }

        // The button is off for it, and so is a save called from elsewhere.
        void RequireCurrentSettings()
        {
            if (StaleStage != null) throw new InvalidOperationException(SettingsMoved);
        }

        void Tell(UiState state, string words)
        {
            outcomeState = state;
            outcome = words;
            outcomeCarried = false;
        }

        void TellFailure(Exception e)
        {
            UvtLog.Error("[Foliage] " + e.Message);
            Tell(UiState.Error, FoliageNormalsWords.Failure(e.Message));
        }

        string ResultLevels => FoliageNormalsWords.Levels(pipeline.LodLevels.Length, pipeline.Targets.Count);

        internal async Task Run(FoliageNormalsPipeline.Stage to)
        {
            var runRoot = root;
            cancelling = false;
            outcome = null;
            bool made = await pipeline.Run(runRoot, settings, to);
            if (!made) OwnWorkCutShort();
            if (made && runRoot == root)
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
            try
            {
                RequireCurrentSettings();
                pipeline.Apply();
                outcome = null;
            }
            catch (Exception e) { TellFailure(e); }
            ResultChanged();
            Repaint();
        }
        public void ExportFbx(bool overwriteSource)
        {
            if (!overwriteSource) { SaveFbx(); return; }
            assetWriteInProgress = true;
            string levels = ResultLevels;
            try
            {
                RequireCurrentSettings();
                // The foliage result is written and released as a whole: every file or none (no Save Selected).
                var saved = pipeline.OverwriteFbx(sources => FbxOverwritePrompt.Ask(FbxOverwritePrompt.Title,
                    "the leaves' new normals and tangents, in every LOD", sources.Select(path => (path, -1)),
                    partial: false, changes: FbxSaveChanges.Channels(FbxExportIntent.Normals | FbxExportIntent.Tangents) + " of the leaves").Count > 0);
                if (saved.Length > 0)
                {
                    UvtLog.Info("[Foliage] Overwritten FBX: " + string.Join(", ", saved));
                    Tell(UiState.Ok, $"Written into {FileNames(saved)}: the leaf normals of {levels}. Every scene and prefab that uses the model shows them.");
                }
            }
            catch (Exception e) { TellFailure(e); }
            finally
            {
                assetWriteInProgress = false;
                OnRefresh();
                Repaint();
            }
        }

        void SaveFbx()
        {
            string folder = UiDialogs.OpenFolder("Folder for the new FBX, under Assets", Application.dataPath, "");
            if (string.IsNullOrEmpty(folder))
            {
                return;
            }

            try
            {
                RequireCurrentSettings();
                var saved = pipeline.SaveFbx(FileUtil.GetProjectRelativePath(folder));
                UvtLog.Info("[Foliage] Saved separate FBX: " + string.Join(", ", saved));
                keptResult = pipeline.TransferDiagnostics;
                Tell(UiState.Ok, $"Saved as {FileNames(saved)}, with the leaf normals of {ResultLevels}. The scene still shows the old model: put the new file into it.");
            }
            catch (Exception e) { TellFailure(e); }
            Repaint();
        }

        static string FileNames(string[] paths) => Listed(paths.Select(System.IO.Path.GetFileName).ToArray());

        // The first few by name, the rest by their number.
        static string Listed(IReadOnlyList<string> names)
        {
            const int shown = 3;
            return names.Count <= shown ? string.Join(", ", names) : string.Join(", ", names.Take(shown)) + $" and {names.Count - shown:N0} more";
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

        public override void OnDrawStatusBar() => GUILayout.Label(StatusBarText());

        string StatusBarText()
        {
            string text = pipeline.RunningStage is FoliageNormalsPipeline.Stage stage ? StageTitle(stage) : ToolName;
            if (pipeline.ElapsedSeconds > 0) text += $" · {pipeline.ElapsedSeconds:F1} s";
            if (pipeline.Primitives?.Length > 0) text += $" · {pipeline.Primitives.Length:N0} spheres";
            var shape = pipeline.Remeshed ?? pipeline.Smoothed ?? pipeline.Envelope;
            if (shape != null) text += $" · shape of {shape.TriangleCount:N0} triangles";
            var result = pipeline.TransferDiagnostics;
            if (result != null) text += $" · {result.transferred:N0} leaf vertices";
            return text;
        }
    }
}
