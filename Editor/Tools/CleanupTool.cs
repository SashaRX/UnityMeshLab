// CleanupTool.cs — Mesh/material/collider/scene hygiene tool (IUvTool tab).
// Provides scan + fix workflow for common issues after UV, LOD, collision, and FBX export operations.

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEditor;

using MaterialIssue = SashaRX.UnityMeshLab.CleanupMaterials.Issue;
using ColliderIssue = SashaRX.UnityMeshLab.CleanupColliders.Issue;
using SceneIssue = SashaRX.UnityMeshLab.CleanupScene.Issue;

namespace SashaRX.UnityMeshLab
{
    [MeshLabTool("cleanup", MeshLabLibraries.Geometry, MeshLabLibraries.Simplification, MeshLabLibraries.Assets)]
    public partial class CleanupTool : IUvTool, IUvToolSave
    {
        UvToolContext ctx;
        UvCanvasView canvas;
        Action requestRepaint;

        // ── Identity ──
        public string ToolName  => "Cleanup";
        public string ToolId    => "cleanup";
        public int    ToolOrder => 45;
        public Action RequestRepaint { set => requestRepaint = value; }

        // ── Ensure-attribute toggles ──
        bool ensureNormals, ensureTangents, ensureColors;
        bool[] ensureUv = new bool[8];
        // The chips say what the model shown has until the user changes one of them; another model starts over.
        bool wantedChosen;
        Transform wantedFor;

        // ── Split/Merge state ──
        List<MeshSplitMerge.SplitCandidate> splitCandidates;
        List<MeshSplitMerge.MergeGroup> mergeCandidates;

        // ── Scan results (null = not scanned yet, empty = scanned, no issues) ──
        List<MaterialIssue> materialIssues;
        List<ColliderIssue> colliderIssues;
        List<SceneIssue> sceneIssues;
        MeshReport meshReport;
        List<MeshHygieneUtility.ImportSettingsIssue> importIssues;

        // ── Inner types ──

        class MeshReport
        {
            public List<LodInfo> lods = new List<LodInfo>();
            public List<MeshEntry> weldCandidates = new List<MeshEntry>();
            public List<EmptyUvEntry> emptyUvEntries = new List<EmptyUvEntry>();
            public List<MeshAttributeInfo> attributes = new List<MeshAttributeInfo>();
            public List<DegenerateEntry> degenerateEntries = new List<DegenerateEntry>();
            public List<DegenerateEntry> duplicateEntries = new List<DegenerateEntry>();
            public List<UnusedVertEntry> unusedVertEntries = new List<UnusedVertEntry>();
            public List<string> unreadMeshes = new List<string>();
            // The FBX row's findings (CleanupTool.FbxFile.cs): each mesh of a model file with faults.
            public List<FbxFileFinding> fbxFindings = new List<FbxFileFinding>();
            // What the FBX row could not read, a line per file: such a file is never reported clean.
            public List<string> fbxUnread = new List<string>();
            // Faults the FBX row's Fix leaves where they are, a line per mesh with the reason.
            public List<string> fbxKept = new List<string>();
            // Why the FBX row's last Fix did not finish a file; kept until the next Fix or another model.
            public List<string> fbxFixRefusals = new List<string>();
            // The defect rows' findings (CleanupTool.MeshDefects.cs), by row.
            public Dictionary<MeshCheck, List<DefectEntry>> defects = new Dictionary<MeshCheck, List<DefectEntry>>();
            // Each row of the check table: not checked, checked, or checked before a fix that
            // may have changed it (CleanupTool.MeshChecks.cs).
            public CheckState[] states = new CheckState[MeshCheckCount];
        }

        struct DegenerateEntry
        {
            public MeshEntry entry;
            public int count;
            // Skinned or with blend shapes (its import, its scene edit or its FBX): the FBX takes
            // no new faces on such a mesh (UvTransferWorkflow.KeepsFaces), so Cleanup leaves them.
            public bool keepsFaces;
        }

        struct UnusedVertEntry
        {
            public MeshEntry entry;
            public int count;
            public bool hasBlendShapes;
        }

        struct EmptyUvEntry
        {
            public MeshEntry entry;
            public List<int> channels;
            public bool hasZeroColors;
        }

        struct MeshAttributeInfo
        {
            public MeshEntry entry;
            public string meshName;
            public int vertexCount;
            public bool hasNormals, hasTangents, hasColors;
            public bool[] hasUv; // [8]
        }

        struct MeshStats
        {
            public string name;
            public int verts;
            public int tris;
        }

        struct LodInfo
        {
            public int lodIndex;
            public int totalVerts, totalTris;
            public int deltaVerts, deltaTris;
            public List<MeshStats> meshes;
        }

        // ── Lifecycle ──

        // The meshes as they were when the tab was left, null while it is shown: the window tells only the shown tab of a
        // change, and what the checks found is of the model and the meshes they read.
        int? leftAtVersion;

        public void OnActivate(UvToolContext ctx, UvCanvasView canvas)
        {
            bool changed = leftAtVersion.HasValue && (this.ctx != ctx || leftAtVersion != ctx?.PreviewCacheVersion);
            leftAtVersion = null;
            this.ctx = ctx;
            this.canvas = canvas;
            if (changed) OnRefresh();
        }

        public void OnDeactivate()
        {
            ClearShownCheck();
            leftAtVersion = ctx?.PreviewCacheVersion;
        }

        public void OnRefresh()
        {
            if (leftAtVersion.HasValue) leftAtVersion = ctx?.PreviewCacheVersion;
            ClearShownCheck();
            materialIssues = null;
            modelMaterials = null;
            colliderIssues = null;
            sceneIssues = null;
            meshReport = null;
            splitCandidates = null;
            mergeCandidates = null;
            importIssues = null;
            sceneStayed = colliderStayed = materialStayed = null;
        }

        // ── UI: Sidebar ──

        public void OnDrawSidebar()
        {
            if (!HasModel)
            {
                DrawNoModel(Selection.activeGameObject);
                return;
            }
            if (ctx.LodGroup == null) DrawWithoutLodGroup();
            DrawUnsavedMeshes();
            DrawSkinnedNote();
            DrawCheckModel();

            DrawHierarchyGroup();
            DrawMaterialsGroup();
            DrawMeshDataGroup();
            DrawImportSettingsGroup();
        }

        // ═══════════════════════════════════════════════════════════════
        // Groups: a fold each, its rows the shared check rows (UiCheckRow)
        // ═══════════════════════════════════════════════════════════════

        const string FoldKey = "Cleanup.";

        void DrawHierarchyGroup()
        {
            UiSection.Gap();
            var scene = SceneRow();
            var colliders = ColliderRow();
            if (!UiSection.Fold(FoldKey + "Hierarchy", "Hierarchy", false, Summary(sceneIssues != null || colliderIssues != null, HierarchyCounts()))) return;

            // Where each fix writes: the scene's fixes go to a prefab by default, the colliders' (scene copies of meshes) to the instance.
            UiEditTarget.Operation(ctx.EditTarget, FixSceneOperation);
            UiEditTarget.Operation(ctx.EditTarget, FixCollidersOperation);
            DrawGroupActions("Check the scene and the colliders: reads and changes nothing.", () => { ScanScene(); ScanColliders(); },
                $"Fixes the ticked lines of both checks below. Scene: {SceneUndoWords()} Colliders: one Undo step.", FixHierarchy,
                scene.Fixable || colliders.Fixable ? FixKeptBy(scene)
                    : scene.Found + colliders.Found > 0 ? "No ticked line below has a fix."
                    : sceneIssues == null && colliderIssues == null ? "Not checked yet: press Check Model or Check All." : "Nothing found to fix.");
            DrawSceneSection(scene);
            DrawCollidersSection(colliders);
        }

        void DrawMaterialsGroup()
        {
            UiSection.Gap();
            var materials = MaterialsRow();
            if (!UiSection.Fold(FoldKey + "Materials", "Materials", true, Summary(materialIssues != null, MaterialCounts(), NothingRead))) return;

            DrawMaterialsSection(materials);
            DrawMaterialReplace();
        }

        void DrawMeshDataGroup()
        {
            UiSection.Gap();
            var rows = AllMeshChecks.Select(MeshRow).Append(SplitRow()).Append(MergeRow()).ToArray();
            if (!UiSection.Fold(FoldKey + "MeshData", "Mesh Data", false, Summary(rows.Any(r => r.Run != UiCheckRun.NotChecked), MeshCounts(), NothingRead))) return;

            if (UiActions.Button("Check All", "Check every row below on every mesh, Split / Merge included.", UiRole.Check, UiJob.BusyReason))
                Later(() => { ScanSplitMerge(); StartScanMesh(); });
            DrawMeshSection();
            DrawSplitMergeSection();
            DrawAttributesSection();
            DrawMeshRecalcSection();
        }

        void DrawImportSettingsGroup()
        {
            UiSection.Gap();
            var import = ImportRow(importIssues);
            import.NothingRead = NothingRead;
            if (!UiSection.Fold(FoldKey + "ImportSettings", "Import Settings", false, Summary(importIssues != null, ImportCounts(), NothingRead))) return;

            DrawImportSettingsSection(import);
        }

        // A group's Check All and Fix All, side by side.
        void DrawGroupActions(string checkTooltip, Action check, string fixTooltip, Action fix, string nothingToFix)
        {
            string busy = UiJob.BusyReason;
            using (new EditorGUILayout.HorizontalScope())
            {
                if (UiActions.Button("Check All", checkTooltip, UiRole.Check, busy))
                    Later(() => { check(); requestRepaint?.Invoke(); });
                if (UiActions.Button("Fix All", fixTooltip, UiRole.Apply, busy ?? nothingToFix))
                    Later(() => { fix(); requestRepaint?.Invoke(); });
            }
        }

        // Why the fix of a row that reads the model again after it waits: what another tab holds would go with the meshes
        // read before. The check alone reads nothing again.
        string FixKeptBy(UiCheck row) => UiCheckRow.OffersFix(row) ? ctx.ModelKeptBy : null;

        // A row's press, acted on after the event.
        void Act(UiCheckPress press, Action check, Action fix)
        {
            if (press == UiCheckPress.Check && check != null) Later(() => { check(); requestRepaint?.Invoke(); });
            else if (press == UiCheckPress.Fix && fix != null) Later(() => { fix(); requestRepaint?.Invoke(); });
        }

        // A check row from a list of findings: not checked while null, its level the worst of them.
        static UiCheck IssueRow<T>(string name, string tooltip, List<T> issues, Func<T, UiState> level, bool fixable, string fixTooltip)
        {
            int errors = issues?.Count(i => level(i) == UiState.Error) ?? 0;
            int found = issues?.Count ?? 0;
            return new UiCheck
            {
                Name = name,
                Tooltip = tooltip,
                Run = issues == null ? UiCheckRun.NotChecked : UiCheckRun.Checked,
                Found = found,
                Level = errors > 0 ? UiState.Error : UiState.Warning,
                Status = found > 0 ? Counted(errors, found - errors) : null,
                Fixable = fixable,
                FixTooltip = fixTooltip,
            };
        }

        // ═══════════════════════════════════════════════════════════════
        // Section 1: Fix Materials
        // ═══════════════════════════════════════════════════════════════

        UiCheck MaterialsRow()
        {
            var row = IssueRow("Material slots",
                "Empty slots, a preview material left on, LODs whose materials differ from LOD0, slots too many, one material in two slots, wrong material names in the FBX.",
                materialIssues, LevelOf, CleanupFindings.AnyTaken(materialIssues),
                "Fixes the ticked lines below on the object in the scene. One Undo step.");
            row.NothingRead = NothingRead;
            return row;
        }

        void DrawMaterialsSection(UiCheck row)
        {
            Act(UiCheckRow.Draw(row, UiJob.BusyReason), ScanMaterials, FixMaterials);
            if (materialIssues == null) return;
            DrawFindings("Cleanup.MaterialFindings", materialIssues, ref materialFocus, LevelOf);
            UiStatus.Message(UiState.Warning, materialStayed);
        }

        void ScanMaterials()
        {
            var before = materialIssues;
            materialIssues = new List<MaterialIssue>();
            materialStayed = null;
            ScanModelMaterials();
            CleanupMaterials.Scan(ctx.MeshEntries, materialIssues);
            CleanupFindings.KeepLeftOut(before, materialIssues);
            UvtLog.Info($"Material scan: {materialIssues.Count} issue(s) found.");
        }

        void FixMaterials()
        {
            var taken = CleanupFindings.Taken(materialIssues);
            if (taken.Count == 0) return;
            // A preview that is on holds the slots with its own materials: the fix changes the model's.
            MeshSplitMerge.RestorePreviews();
            CleanupMaterials.Fix(taken);
            ScanMaterials();
            materialStayed = StayedWords(CleanupFindings.Stayed(taken, materialIssues));
            requestRepaint?.Invoke();
        }

        // ═══════════════════════════════════════════════════════════════
        // Section 2: Clean Colliders
        // ═══════════════════════════════════════════════════════════════

        UiCheck ColliderRow() => IssueRow("Colliders",
            "Collision meshes drawn in the game, those no collider uses, copies of one collision mesh, and channels no collider reads.",
            colliderIssues, i => LevelOf(i.kind), CleanupFindings.AnyTaken(colliderIssues),
            "Fixes the ticked lines below on the object in the scene. One Undo step.");

        void DrawCollidersSection(UiCheck row)
        {
            Act(UiCheckRow.Draw(row, UiJob.BusyReason), ScanColliders, FixColliders);
            if (colliderIssues == null) return;
            DrawFindings("Cleanup.ColliderFindings", colliderIssues, ref colliderFocus, i => LevelOf(i.kind));
            UiStatus.Message(UiState.Warning, colliderStayed);
        }

        void ScanColliders()
        {
            var before = colliderIssues;
            colliderIssues = new List<ColliderIssue>();
            colliderStayed = null;
            var root = ModelRoot;
            if (root == null) return;
            CleanupColliders.Scan(root, colliderIssues);
            CleanupFindings.KeepLeftOut(before, colliderIssues);
            UvtLog.Info($"Collider scan: {colliderIssues.Count} issue(s) found.");
        }

        void FixColliders()
        {
            var taken = CleanupFindings.Taken(colliderIssues);
            if (taken.Count == 0) return;
            CleanupColliders.Fix(taken);
            // The scene check names collision meshes and objects too: a fix here may have mended its lines.
            if (sceneIssues != null) ScanSceneAgain();
            ScanColliders();
            colliderStayed = StayedWords(CleanupFindings.Stayed(taken, colliderIssues));
            requestRepaint?.Invoke();
        }

        void FixHierarchy()
        {
            FixScene();
            FixColliders();
        }

        // ═══════════════════════════════════════════════════════════════
        // Section 3: Scene Cleanup
        // ═══════════════════════════════════════════════════════════════

        UiCheck SceneRow() => IssueRow("Scene",
            "LOD objects no LODGroup uses, a LODGroup that differs from its hierarchy, LOD0 without its suffix, a mesh on the root, a missing collider, names.",
            sceneIssues, i => LevelOf(i.kind), CleanupFindings.AnyTaken(sceneIssues), "Fixes the ticked lines below. " + SceneUndoWords());

        // Where Fix Scene writes decides whether Ctrl+Z takes it back.
        string SceneUndoWords() => UiEditTarget.UndoWords(EditTargetChoice.Target(FixSceneOperation, ctx.EditTarget));

        void DrawSceneSection(UiCheck row)
        {
            Act(UiCheckRow.Draw(row, UiJob.BusyReason ?? FixKeptBy(row)), ScanScene, FixScene);
            if (sceneIssues == null) return;
            DrawFindings("Cleanup.SceneFindings", sceneIssues, ref sceneFocus, i => LevelOf(i.kind),
                i => i.kind == SceneIssue.Kind.OrphanedLod ? OrphanTip : null);
            UiStatus.Message(UiState.Warning, sceneStayed);
        }

        // A name alone does not keep it: an object named so and in no level is this very line. The LODGroup's own line fills the levels.
        const string OrphanTip = "The object stays unless you set the tick: then Fix deletes it. A LOD the LODGroup has no mesh for yet needs no tick: " +
            "the fix of the LODGroup's own line puts it into its level. On a copy of a prefab, choose Instance in \"Fix Scene to\" above for an " +
            "object added or renamed in the scene only: the prefab does not know it. A part the LODGroup shows nothing of stays out when it has " +
            "fewer LODs than the LODGroup, since it would be gone at the others, or when it is switched off. To place an object yourself, drag it " +
            "into a level of the LODGroup in the Inspector.";

        void ScanScene()
        {
            sceneStayed = null;
            ScanSceneAgain();
        }

        // The check alone: what a fix of this row said stays until the row is checked or fixed again.
        void ScanSceneAgain()
        {
            var before = sceneIssues;
            sceneIssues = new List<SceneIssue>();
            var root = ModelRoot;
            if (root == null) return;
            CleanupScene.Scan(root, ctx.LodGroup, sceneIssues);
            CleanupFindings.KeepLeftOut(before, sceneIssues);
            UvtLog.Info($"Scene scan: {sceneIssues.Count} issue(s) found.");
        }

        /// <summary>Fix Scene: the hierarchy fixes, written to the instance or one of its prefabs (by default the nearest).</summary>
        internal static readonly EditOperation FixSceneOperation =
            new EditOperation("Cleanup.FixScene", "Fix Scene", EditLevel.Instance, EditLevel.Prefab);

        /// <summary>Fix Colliders: on the instance only, for now: a stripped collider mesh is a copy kept in the scene until the FBX is saved.</summary>
        internal static readonly EditOperation FixCollidersOperation =
            new EditOperation("Cleanup.FixColliders", "Fix Colliders", EditLevel.Instance);

        void FixScene()
        {
            var taken = CleanupFindings.Taken(sceneIssues);
            if (taken.Count == 0) return;

            var chain = ctx.EditTarget;
            var target = EditTargetChoice.Target(FixSceneOperation, chain);
            // The objects are mapped to a prefab's through their prefab links, so any root that holds them will do.
            var sceneRoot = chain.Instance?.Root ?? ctx.ShownRoot;
            var lodGroup = ctx.LodGroup;
            bool needsRefresh;
            string failed = null;
            try
            {
                needsRefresh = EditTargetWrite.Run(target, sceneRoot, "Cleanup: Fix Scene",
                    (root, map) => CleanupScene.Fix(taken, map, lodGroup != null ? Mapped(map(lodGroup.gameObject)) : null));
            }
            catch (Exception ex)
            {
                UvtLog.Error($"[Cleanup] Fix Scene could not write to {UiEditTarget.Describe(target)}: {ex.Message}");
                needsRefresh = false;
                failed = $"Nothing was fixed: {UiEditTarget.Describe(target)} could not be written. {ex.Message}";
            }

            if (needsRefresh)
            {
                ctx.RefreshShown();
                AfterMeshesReplaced();
            }
            // Checked again by itself, the colliders too: their lines name objects this fix renamed or deleted.
            ScanScene();
            if (colliderIssues != null) ScanColliders();
            int stayed = CleanupFindings.Stayed(taken, sceneIssues);
            sceneStayed = failed ?? (UiEditTarget.SavesPrefab(target) ? StayedOnInstanceWords(stayed, target.Name) : StayedWords(stayed));
            requestRepaint?.Invoke();
        }

        static LODGroup Mapped(GameObject go) => go != null ? go.GetComponent<LODGroup>() : null;

        // ═══════════════════════════════════════════════════════════════
        // Section 4: Mesh
        // ═══════════════════════════════════════════════════════════════

        // A difference with its sign: +1,204, -96, 0.
        const string SignedCount = "+#,##0;-#,##0;0";

        void DrawMeshSection()
        {
            DrawWeldMode();
            DrawMeshCheckTable();

            if (meshReport == null || meshReport.lods.Count == 0 || ReadsNoMesh) return;

            // Per-LOD summary
            var first = meshReport.lods[0];
            if (!UiSection.Fold(FoldKey + "MeshSummary", "Vertices and triangles", false,
                    $"LOD{first.lodIndex}: {UiNumber.Count(first.totalVerts)} v, {UiNumber.Count(first.totalTris)} t")) return;
            foreach (var lod in meshReport.lods)
            {
                string delta = lod.lodIndex > 0 && meshReport.lods.Count > 1
                    ? $" (Δ {UiNumber.Of(lod.deltaVerts, SignedCount)} v, {UiNumber.Of(lod.deltaTris, SignedCount)} t)"
                    : "";
                EditorGUILayout.LabelField(
                    $"LOD{lod.lodIndex}: {UiNumber.Count(lod.totalVerts)} verts, {UiNumber.Count(lod.totalTris)} tris{delta}");
                EditorGUI.indentLevel++;
                foreach (var m in lod.meshes)
                    EditorGUILayout.LabelField($"{m.name}: {UiNumber.Count(m.verts)} v, {UiNumber.Count(m.tris)} t", EditorStyles.miniLabel);
                EditorGUI.indentLevel--;
            }
        }

        void DrawMeshRecalcSection()
        {
            if (!UiSection.Fold(FoldKey + "Recalculate", "Recalculate / Optimize", false)) return;
            UiStatus.Note("These run on every mesh of the model, whatever the checks above found.");

            string busy = UiJob.BusyReason ?? NothingToChange;
            // Two and two: with their verb the four do not fit one row of the sidebar.
            using (new EditorGUILayout.HorizontalScope())
            {
                if (UiActions.Button("Recalculate Normals", "Makes the normals of every mesh anew from its faces. An edge whose vertices are split, at a UV seam too, becomes a hard edge. One Undo step.", UiRole.Apply, busy))
                    Later(() => FixMeshRecalculate(RecalcKind.Normals));
                if (UiActions.Button("Recalculate Tangents", "Makes the tangents of every mesh anew from its normals and UV0; a normal map is read through them. One Undo step.", UiRole.Apply, busy))
                    Later(() => FixMeshRecalculate(RecalcKind.Tangents));
            }

            // Read on Layout only: Layout and Repaint draw the same controls, and the paths are
            // not resolved for every mesh on every repaint.
            if (Event.current.type == EventType.Layout)
                optimizeFbxNote = ctx.MeshEntries != null && ctx.MeshEntries.Any(e => e.include && FromFbx(e));
            using (new EditorGUILayout.HorizontalScope())
            {
                if (UiActions.Button("Recalculate Bounds", "Fits the box by which Unity decides whether a mesh is on screen to the vertices of each mesh. One Undo step.", UiRole.Apply, busy))
                    Later(() => FixMeshRecalculate(RecalcKind.Bounds));
                if (UiActions.Button("Optimize Mesh",
                        "Joins equal vertices of every mesh and puts vertices and faces in the order a graphics card reads fastest. One Undo step."
                        + (optimizeFbxNote ? " " + OptimizeFbxNote : ""), UiRole.Apply, busy))
                    Later(FixMeshOptimize);
            }
            if (optimizeFbxNote)
                UiStatus.Note(OptimizeFbxNote);
        }

        /// <summary>
        /// The row of the import settings: found only where the model has lightmap UVs for a setting to damage. On any other
        /// model they are Unity's own defaults and no fault, so the row reads OK and its tooltip alone names them.
        /// </summary>
        internal static UiCheck ImportRow(List<MeshHygieneUtility.ImportSettingsIssue> issues)
        {
            var hard = issues?.Where(i => i.isHardIssue).ToList();
            var row = IssueRow("FBX importers",
                "Import settings of the model's FBX files that change lightmap UVs made by Mesh Lab: " + ImportSettingNames +
                ". Found only on a model that has such UVs.",
                hard, LevelOf, hard != null && hard.Count > 0,
                "Asks first, then turns off " + ImportSettingNames + " on these FBX files and imports them again. No Undo.");
            row.FixLabel = "Fix and Reimport…";
            row.FixOverwrites = true;
            if (hard != null && hard.Count == 0 && issues.Count > 0)
                row.StatusTooltip = string.Join("\n", issues.Where(i => !i.isHardIssue).Select(i => i.description));
            return row;
        }

        void DrawImportSettingsSection(UiCheck row)
        {
            Act(UiCheckRow.Draw(row, UiJob.BusyReason ?? FixKeptBy(row)), ScanImportSettings, FixImportSettings);
            if (importIssues == null) return;
            foreach (var issue in importIssues.Where(i => i.isHardIssue))
                UiStatus.Line(LevelOf(issue), issue.description, LevelTip(LevelOf(issue)));
        }

        void ScanMesh()
        {
            RunToEnd(ScanMeshSteps());
        }

        // The Scan Mesh button's run: the meshes read one a frame, never a frozen editor.
        void StartScanMesh()
        {
            RunMeshJob(new UiJob("Scan Mesh").InSlices("Reading meshes", ScanMeshSteps), "Scan Mesh");
        }

        // Every row read, a mesh a step; the rows stay not checked until the last mesh is read.
        IEnumerator<float> ScanMeshSteps()
        {
            var report = meshReport = new MeshReport();
            CollectMeshStats();
            using (var read = ReadMeshSteps(null))
                while (meshReport == report && read.MoveNext())
                    yield return read.Current;
            if (meshReport != report) yield break;
            for (int i = 0; i < MeshCheckCount; i++)
                meshReport.states[i] = CheckState.Checked;
            RebuildShownShapes();

            int colorCount = meshReport.emptyUvEntries.Count(e => e.hasZeroColors);
            int totalDegen = meshReport.degenerateEntries.Sum(d => d.count);
            int totalUnused = meshReport.unusedVertEntries.Sum(u => u.count);
            int totalCopies = meshReport.duplicateEntries.Sum(d => d.count);
            UvtLog.Info($"Mesh scan: {meshReport.weldCandidates.Count} weld candidate(s), " +
                        $"{meshReport.emptyUvEntries.Count} mesh(es) with empty channels" +
                        (colorCount > 0 ? $" ({colorCount} with zero vertex colors)" : "") +
                        (totalDegen > 0 ? $", {totalDegen} degenerate tri(s) across {meshReport.degenerateEntries.Count} mesh(es)" : "") +
                        (totalCopies > 0 ? $", {totalCopies} duplicate face(s) across {meshReport.duplicateEntries.Count} mesh(es)" : "") +
                        (totalUnused > 0 ? $", {totalUnused} unused vert(s) across {meshReport.unusedVertEntries.Count} mesh(es)" : "") +
                        string.Concat(DefectChecks.Where(c => meshReport.defects.TryGetValue(c, out var l) && l.Count > 0)
                            .Select(c => $", {DefectRowName(c)}: {DefectStatus(c)}")) +
                        (meshReport.unreadMeshes.Count > 0 ? $", {meshReport.unreadMeshes.Count} mesh(es) not read" : "") +
                        ".");

        }

        const string WeldModeTooltip = "Strict: only false seams, where every UV, tangent, colour and normal agrees.\n" +
            "By Position: every vertex at one position with one normal, whatever its UVs; the kept vertex's UVs win. " +
            "Hard edges (two normals) stay split. Overwrite FBX joins the points either way; Strict keeps them apart " +
            "where an edge setting (smoothing, crease) differs, By Position keeps the hard edge.";

        // The Weld mode, for the scan and the weld fix; a change asks for a new check of the weld row.
        void DrawWeldMode()
        {
            SetWeldMode(UiFields.Choice("Weld", WeldModeTooltip, WeldSettings.Mode));
        }

        void SetWeldMode(WeldMode mode)
        {
            if (mode == WeldSettings.Mode) return;
            WeldSettings.Mode = mode;
            // Only the weld row reads the mode: it alone is checked again.
            if (meshReport != null)
            {
                meshReport.weldCandidates.Clear();
                meshReport.states[(int)MeshCheck.Weld] = CheckState.NotChecked;
            }
            // A shown weld row is no longer checked: its highlight goes with it.
            RebuildShownShapes();
            requestRepaint?.Invoke();
        }

        // The scan's weld check: strict, only false seams; a triangle with no UV0 area is no weld
        // candidate, a weld leaves it as it is. By position, every vertex that would merge.
        internal static bool IsWeldCandidate(Mesh mesh) => IsWeldCandidate(mesh, WeldSettings.Mode);

        internal static bool IsWeldCandidate(Mesh mesh, WeldMode mode) => mode == WeldMode.Strict
            ? Uv0Analyzer.Analyze(mesh).HasFalseSeams
            : Uv0Analyzer.WeldPairs(mesh, mode) > 0;

        // The vertex-data checks of one entry's mesh, which is readable.
        // only: the one check to run, or null for all of them.
        void CheckMeshData(MeshEntry e, Mesh mesh, bool hasBlendShapes, List<Vector2> tmpUv, MeshCheck? only, bool skinnedSource = false)
        {
            if (Runs(only, MeshCheck.Weld) && IsWeldCandidate(mesh))
                meshReport.weldCandidates.Add(e);

            if (Runs(only, MeshCheck.EmptyChannels))
                CheckEmptyChannels(e, mesh, tmpUv);

            if (Runs(only, MeshCheck.Degenerate) || Runs(only, MeshCheck.Duplicates))
                CheckFaces(e, mesh, only);

            CheckMeshDefects(e, mesh, skinnedSource, only);

            if (Runs(only, MeshCheck.Unused))
            {
                int unused = MeshHygieneUtility.CountUnusedVertices(mesh);
                if (unused > 0)
                {
                    meshReport.unusedVertEntries.Add(new UnusedVertEntry
                    {
                        entry = e,
                        count = unused,
                        hasBlendShapes = hasBlendShapes
                    });
                }
            }
        }

        static bool Runs(MeshCheck? only, MeshCheck check) => only == null || only == check;

        void CheckEmptyChannels(MeshEntry e, Mesh mesh, List<Vector2> tmpUv)
        {
            var emptyChannels = new List<int>();
            for (int ch = 0; ch < 8; ch++)
            {
                tmpUv.Clear();
                mesh.GetUVs(ch, tmpUv);
                if (tmpUv.Count == 0) continue; // channel not set at all, skip

                bool allZero = true;
                for (int vi = 0; vi < tmpUv.Count; vi++)
                {
                    if (tmpUv[vi].sqrMagnitude > 0f) { allZero = false; break; }
                }
                if (allZero)
                    emptyChannels.Add(ch);
            }
            // Check for zero vertex colors
            bool hasZeroColors = false;
            var colors = mesh.colors;
            if (colors != null && colors.Length > 0)
            {
                bool allZero = true;
                for (int vi = 0; vi < colors.Length; vi++)
                {
                    var c = colors[vi];
                    if (c.r > 0f || c.g > 0f || c.b > 0f || c.a > 0f)
                    { allZero = false; break; }
                }
                hasZeroColors = allZero;
            }

            if (emptyChannels.Count > 0 || hasZeroColors)
            {
                meshReport.emptyUvEntries.Add(new EmptyUvEntry
                {
                    entry = e,
                    channels = emptyChannels,
                    hasZeroColors = hasZeroColors
                });
            }

        }

        void CheckFaces(MeshEntry e, Mesh mesh, MeshCheck? only)
        {
            int degenerate = Runs(only, MeshCheck.Degenerate) ? MeshHygieneUtility.CountDegenerateTriangles(mesh) : 0;
            int copies = Runs(only, MeshCheck.Duplicates) ? MeshHygieneUtility.CountDuplicateFaces(mesh) : 0;
            bool keepsFaces = (degenerate > 0 || copies > 0) && UvTransferWorkflow.KeepsFaces(e);
            if (degenerate > 0)
            {
                meshReport.degenerateEntries.Add(new DegenerateEntry
                {
                    entry = e,
                    count = degenerate,
                    keepsFaces = keepsFaces
                });
            }

            // Duplicate faces
            if (copies > 0)
                meshReport.duplicateEntries.Add(new DegenerateEntry { entry = e, count = copies, keepsFaces = keepsFaces });
        }

        // A mesh a step: the job gives the editor its frame between two meshes.
        IEnumerator<float> FixMeshWeld()
        {
            if (meshReport == null || meshReport.weldCandidates.Count == 0) yield break;

            using var _undo = MeshHygieneUtility.BeginSlicedUndo("Cleanup: Batch Weld");
            int welded = 0;

            foreach (var e in meshReport.weldCandidates)
            {
                _undo.Pause();
                yield return 0f;
                _undo.Resume();
                if (!MeshHygieneUtility.PrepareWritable(e, "Batch Weld", out var mesh))
                    continue;

                int before = mesh.vertexCount;
                if (Uv0Analyzer.WeldInPlace(mesh, WeldSettings.Mode))
                {
                    // The optimizer's own line compares its input with its output, both after the weld.
                    int after = mesh.vertexCount;
                    MeshOptimizer.Optimize(mesh);
                    welded++;
                    UvtLog.Info($"Welded: {mesh.name} ({before} → {after} verts)");
                }
            }

            UvtLog.Info($"Batch weld complete: {welded} mesh(es) welded.");
        }

        // A mesh a step: the job gives the editor its frame between two meshes.
        IEnumerator<float> FixMeshRemoveDegenerate()
        {
            if (meshReport == null || meshReport.degenerateEntries.Count == 0) yield break;

            using var _undo = MeshHygieneUtility.BeginSlicedUndo("Cleanup: Remove Degenerate Triangles");
            int totalRemoved = 0;
            int affected = 0;

            foreach (var entry in meshReport.degenerateEntries)
            {
                _undo.Pause();
                yield return 0f;
                _undo.Resume();
                if (entry.keepsFaces) continue;
                if (!MeshHygieneUtility.PrepareWritable(entry.entry, "Remove Degenerate Triangles", out var mesh))
                    continue;
                int removed = MeshHygieneUtility.RemoveDegenerateTriangles(mesh);
                if (removed > 0)
                {
                    totalRemoved += removed;
                    affected++;
                    UvtLog.Info($"[Cleanup] {mesh.name}: removed {removed} degenerate triangle(s)");
                }
            }

            UvtLog.Info($"Removed {totalRemoved} degenerate triangle(s) across {affected} mesh(es).");
        }

        // The scan's note on the meshes whose faces Cleanup leaves (skinned or with blend shapes):
        // named, with what to do instead; empty when there are none.
        static string KeptFacesNote(List<DegenerateEntry> entries, string what)
        {
            var kept = entries.Where(d => d.keepsFaces).ToList();
            if (kept.Count == 0) return "";
            string names = string.Join(", ", kept.Select(d => d.entry.fbxMesh != null ? d.entry.fbxMesh.name : d.entry.renderer != null ? d.entry.renderer.name : "?").Distinct());
            return $"\n{kept.Sum(d => d.count)} {what} on {names} stay: "
                + (kept.Count == 1 ? "the mesh is" : "these meshes are") + " skinned or have blend shapes, and the FBX takes no new faces "
                + "on such a mesh (a save would refuse the edit). Remove them in the DCC and reimport.";
        }

        // A mesh a step: the job gives the editor its frame between two meshes.
        IEnumerator<float> FixMeshRemoveDuplicateFaces()
        {
            if (meshReport == null || meshReport.duplicateEntries.Count == 0) yield break;

            using var _undo = MeshHygieneUtility.BeginSlicedUndo("Cleanup: Remove Duplicate Faces");
            int totalRemoved = 0;
            int affected = 0;

            foreach (var entry in meshReport.duplicateEntries)
            {
                _undo.Pause();
                yield return 0f;
                _undo.Resume();
                if (entry.keepsFaces) continue;
                if (!MeshHygieneUtility.PrepareWritable(entry.entry, "Remove Duplicate Faces", out var mesh))
                    continue;
                int removed = MeshHygieneUtility.RemoveDuplicateFaces(mesh);
                if (removed > 0)
                {
                    totalRemoved += removed;
                    affected++;
                    UvtLog.Info($"[Cleanup] {mesh.name}: removed {removed} duplicate face(s)");
                }
            }

            UvtLog.Info($"Removed {totalRemoved} duplicate face(s) across {affected} mesh(es).");
        }

        // A mesh a step: the job gives the editor its frame between two meshes.
        IEnumerator<float> FixMeshRemoveUnusedVertices()
        {
            if (meshReport == null || meshReport.unusedVertEntries.Count == 0) yield break;

            using var _undo = MeshHygieneUtility.BeginSlicedUndo("Cleanup: Remove Unused Vertices");
            int totalRemoved = 0;
            int affected = 0;

            foreach (var entry in meshReport.unusedVertEntries)
            {
                _undo.Pause();
                yield return 0f;
                _undo.Resume();
                if (entry.hasBlendShapes)
                {
                    UvtLog.Warn($"[Cleanup] Skipped '{entry.entry.originalMesh?.name}' — blend shapes present.");
                    continue;
                }
                if (!MeshHygieneUtility.PrepareWritable(entry.entry, "Remove Unused Vertices", out var mesh))
                    continue;
                int removed = MeshHygieneUtility.CompactVertices(mesh);
                if (removed > 0)
                {
                    totalRemoved += removed;
                    affected++;
                    UvtLog.Info($"[Cleanup] {mesh.name}: removed {removed} unused vertex(es)");
                }
            }

            UvtLog.Info($"Removed {totalRemoved} unused vertex(es) across {affected} mesh(es).");
        }

        enum RecalcKind { Normals, Tangents, Bounds }

        void FixMeshRecalculate(RecalcKind kind)
        {
            if (!HasModel || ctx.MeshEntries == null) return;

            string label = kind switch
            {
                RecalcKind.Normals  => "Cleanup: Recalculate Normals",
                RecalcKind.Tangents => "Cleanup: Recalculate Tangents",
                RecalcKind.Bounds   => "Cleanup: Recalculate Bounds",
                _ => "Cleanup: Recalculate"
            };

            using var _undo = MeshHygieneUtility.BeginUndoGroup(label);
            int touched = 0;
            foreach (var e in ctx.MeshEntries)
            {
                if (!e.include) continue;
                if (!MeshHygieneUtility.PrepareWritable(e, label, out var mesh))
                    continue;
                switch (kind)
                {
                    case RecalcKind.Normals:  mesh.RecalculateNormals();  break;
                    case RecalcKind.Tangents: mesh.RecalculateTangents(); break;
                    case RecalcKind.Bounds:   mesh.RecalculateBounds();   break;
                }
                touched++;
            }
            UvtLog.Info($"{label}: {touched} mesh(es).");
            // Strict weld compares normals and tangents, which the normals row reads; bounds change no check.
            if (kind != RecalcKind.Bounds) AfterMeshEdit(NormalEditTouches);
            requestRepaint?.Invoke();
        }

        void FixMeshOptimize()
        {
            if (!HasModel || ctx.MeshEntries == null) return;

            using var _undo = MeshHygieneUtility.BeginUndoGroup("Cleanup: Optimize Mesh");
            int touched = 0, fromFbx = 0;
            foreach (var e in ctx.MeshEntries)
            {
                if (!e.include) continue;
                if (!MeshHygieneUtility.PrepareWritable(e, "Optimize Mesh", out var mesh))
                    continue;
                var result = MeshOptimizer.Optimize(mesh);
                if (result.ok)
                {
                    touched++;
                    if (FromFbx(e)) fromFbx++;
                    UvtLog.Info($"[Cleanup] Optimized {mesh.name}: {result.originalVertexCount} → {result.optimizedVertexCount} verts");
                }
                else if (!string.IsNullOrEmpty(result.error))
                {
                    UvtLog.Warn($"[Cleanup] Optimize failed on {mesh.name}: {result.error}");
                }
            }
            UvtLog.Info($"Optimize Mesh: {touched} mesh(es).");
            AfterMeshEdit(AllMeshChecks);
            if (fromFbx > 0)
                UvtLog.Warn($"[Cleanup] Optimize Mesh changed the scene's copy of {fromFbx} mesh(es) of an FBX. {OptimizeFbxNote}");
            requestRepaint?.Invoke();
        }

        // A save of an FBX writes its channels onto the file's own vertices: it joins points
        // only for a Weld that left the faces as they were, and never takes meshopt's order.
        // An edit it cannot take is released, and the renderer shows the file's mesh again.
        // The import keeps the file's order too: a save turns the importer's Optimize Mesh and
        // Weld Vertices off (Uv2AssetPostprocessor.PrepareImportSettings), so they are no way round.
        const string OptimizeFbxNote = "Overwrite FBX may not keep it: the file has a vertex order of its own, and a change the save cannot "
            + "take is given up for the file's mesh. Mesh Lab also turns Optimize Mesh and Weld Vertices off in the import settings of an FBX it saves.";

        bool optimizeFbxNote;

        /// <summary>Whether an entry's mesh is imported from an FBX, whose save keeps the file's own vertices.</summary>
        internal static bool FromFbx(MeshEntry entry)
        {
            var imported = entry?.fbxMesh;
            return imported != null && SidecarStore.IsFbxPath(AssetDatabase.GetAssetPath(imported));
        }

        // A mesh a step: the job gives the editor its frame between two meshes.
        IEnumerator<float> FixMeshStripUvs()
        {
            if (meshReport == null || meshReport.emptyUvEntries.Count == 0) yield break;

            using var _undo = MeshHygieneUtility.BeginSlicedUndo("Cleanup: Strip Empty Channels");
            int stripped = 0;

            foreach (var uvEntry in meshReport.emptyUvEntries)
            {
                _undo.Pause();
                yield return 0f;
                _undo.Resume();
                var entry = uvEntry.entry;
                var channels = uvEntry.channels;
                if (!MeshHygieneUtility.PrepareWritable(entry, "Strip Empty Channels", out var mesh))
                    continue;

                foreach (int ch in channels)
                    VertexChannels.SetUvs(mesh, ch, null);
                // Note: vertex colors are NOT auto-stripped — they may contain
                // valid AO/data even when all zeros (full occlusion).

                stripped += channels.Count;
                UvtLog.Info($"Stripped {channels.Count} empty UV channel(s) from {mesh.name}");
            }

            UvtLog.Info($"Stripped {stripped} empty channel(s) total.");
        }

        void FixMeshSplitByMaterial()
        {
            if (splitCandidates == null || splitCandidates.Count == 0) return;
            MeshSplitMerge.SplitByMaterial(ctx, splitCandidates, "Cleanup: Split by Material");
            AfterObjectsChanged();
        }

        void FixMeshMerge()
        {
            if (mergeCandidates == null || mergeCandidates.Count == 0) return;
            MeshSplitMerge.MergeSameMaterial(ctx, mergeCandidates, "Cleanup: Merge Same-Material");
            AfterObjectsChanged();
        }

        // Objects were made and removed: what the checks said of the old ones goes. The quick checks run again by
        // themselves; the mesh checks read every vertex and wait for Check All.
        void AfterObjectsChanged()
        {
            ClearShownCheck();
            meshReport = null;
            ScanSplitMerge();
            if (materialIssues != null) ScanMaterials();
            if (sceneIssues != null) ScanScene();
            if (colliderIssues != null) ScanColliders();
            requestRepaint?.Invoke();
        }

        // The model was read again after a fix that may have changed which meshes it has: the rows of the mesh checks are out
        // of date, and the checks that read no mesh data run again by themselves.
        void AfterMeshesReplaced()
        {
            AfterMeshEdit(AllMeshChecks);
            if (splitCandidates != null) ScanSplitMerge();
            if (materialIssues != null) ScanMaterials();
            if (importIssues != null) ScanImportSettings();
        }

        void ScanSplitMerge()
        {
            var report = MeshSplitMerge.Scan(ctx);
            splitCandidates = report.split; mergeCandidates = report.merge;
        }

        // ═══════════════════════════════════════════════════════════════
        // Section 5: Split / Merge
        // ═══════════════════════════════════════════════════════════════

        const string SplitMergeCheckTooltip = "Checks Multi-material and Same material together: reads and changes nothing.";

        UiCheck SplitRow() => new UiCheck
        {
            Name = "Multi-material",
            Tooltip = "Meshes with more than one submesh, a part per material. That is no fault; Split makes an object of each material, " +
                "where every object is to have one.",
            CheckTooltip = SplitMergeCheckTooltip,
            Run = splitCandidates == null ? UiCheckRun.NotChecked : UiCheckRun.Checked,
            NothingRead = NothingRead,
            Found = splitCandidates?.Count ?? 0,
            Level = UiState.Ok, // an offer, no finding: a sound model of two materials is OK
            Status = splitCandidates != null && splitCandidates.Count > 0 ? Meshes(splitCandidates.Count) : null,
        };

        UiCheck MergeRow() => new UiCheck
        {
            Name = "Same material",
            Tooltip = "Objects of one LOD with one material. That is no fault; Merge makes one object of them, which costs one draw call.",
            CheckTooltip = SplitMergeCheckTooltip,
            Run = mergeCandidates == null ? UiCheckRun.NotChecked : UiCheckRun.Checked,
            NothingRead = NothingRead,
            Found = mergeCandidates?.Count ?? 0,
            Level = UiState.Ok, // an offer, as above
            Status = mergeCandidates != null && mergeCandidates.Count > 0
                ? (mergeCandidates.Count == 1 ? "1 group" : mergeCandidates.Count + " groups") : null,
        };

        void DrawSplitMergeSection()
        {
            if (!HasModel) return;
            UiSection.Gap();
            EditorGUILayout.LabelField("Split / Merge", EditorStyles.boldLabel);

            Act(UiCheckRow.Draw(SplitRow(), UiJob.BusyReason), ScanSplitMerge, null);
            DrawSplitCandidates();
            Act(UiCheckRow.Draw(MergeRow(), UiJob.BusyReason), ScanSplitMerge, null);
            DrawMergeCandidates();
        }

        const string SplitKeys = "Cleanup.Split", MergeKeys = "Cleanup.Merge";
        // The focused row of each list with ticks (the keys move it, Space ticks it); -1: none yet.
        int splitFocus = -1, mergeFocus = -1;

        // The ticks have no words of their own on screen: what they do is said here, and the guide knows them by a name.
        const string SplitTip = "With the tick, Split Selected takes this mesh apart by its materials. Without it, the mesh stays whole.";
        const string MergeTip = "With the tick, Merge Selected joins these objects into one. Without it, they stay apart.";

        // The meshes Split may take, each with what it removes and creates, and the button for the chosen ones.
        void DrawSplitCandidates()
        {
            if (splitCandidates == null || splitCandidates.Count == 0) return;
            for (int i = 0; i < splitCandidates.Count; i++)
            {
                var sc = splitCandidates[i];
                if (sc.entry.renderer == null) continue;
                var mesh = sc.entry.originalMesh ?? sc.entry.fbxMesh;
                if (mesh == null) continue;

                var mats = sc.entry.renderer.sharedMaterials;
                using (var scope = new EditorGUILayout.HorizontalScope())
                {
                    if (UiList.Pressed(SplitKeys, scope.rect)) splitFocus = i;
                    if (i == splitFocus) UiList.Focus(scope.rect, EditorWindow.focusedWindow is UvToolHub);
                    sc.include = GUILayout.Toggle(sc.include, UiContent.Temp("", SplitTip), GUILayout.Width(UiTheme.CheckWidth));
                    UiLandmarks.MarkLast("Tick to split", SplitTip);
                    splitCandidates[i] = sc;
                    EditorGUILayout.LabelField($"LOD{sc.entry.lodIndex} {sc.entry.renderer.name}: {mesh.subMeshCount} submeshes", EditorStyles.miniLabel);
                }
                if (!sc.include) continue;

                // The output names, as FixMeshSplitByMaterial makes them.
                string srcName = MeshNaming.SplitLodSuffix(sc.entry.renderer.name, out string lodSuffix);
                var created = new List<string>();
                for (int s = 0; s < mesh.subMeshCount && s < mats.Length; s++)
                    created.Add($"{srcName}_{(mats[s] != null ? mats[s].name : $"mat{s}")}{lodSuffix}");
                UiStatus.Note($"Removes {sc.entry.renderer.name}; creates {string.Join(", ", created)}.");
            }

            // Up / Down move the focused mesh, Space ticks it.
            if (UiList.TickKeys(SplitKeys, splitCandidates.Count, ref splitFocus) == UiKey.Toggle)
            {
                var focused = splitCandidates[splitFocus];
                focused.include = !focused.include;
                splitCandidates[splitFocus] = focused;
                UiKeys.Use(SplitKeys);
                requestRepaint?.Invoke();
            }

            int selected = splitCandidates.Count(s => s.include);
            if (UiActions.Button($"Split Selected ({selected})", "Makes an object of each material of the ticked meshes and removes the meshes. One Undo step.", UiRole.Apply,
                    UiJob.BusyReason ?? (selected > 0 ? null : "Tick a mesh to split.")))
                Later(() => { FixMeshSplitByMaterial(); requestRepaint?.Invoke(); });
            UiStatus.Note("Overwrite FBX writes a split of an FBX node into the file: each part becomes a node of its own (beside the node, or under it when the node stays as their container) with the node's polygons as the file has them, and the node's mesh leaves the file.");
        }

        // The groups Merge may take, each with what it removes and creates, and the button for the chosen ones.
        void DrawMergeCandidates()
        {
            if (mergeCandidates == null || mergeCandidates.Count == 0) return;
            for (int i = 0; i < mergeCandidates.Count; i++)
            {
                var g = mergeCandidates[i];
                using (var scope = new EditorGUILayout.HorizontalScope())
                {
                    if (UiList.Pressed(MergeKeys, scope.rect)) mergeFocus = i;
                    if (i == mergeFocus) UiList.Focus(scope.rect, EditorWindow.focusedWindow is UvToolHub);
                    g.include = GUILayout.Toggle(g.include, UiContent.Temp("", MergeTip), GUILayout.Width(UiTheme.CheckWidth));
                    UiLandmarks.MarkLast("Tick to merge", MergeTip);
                    mergeCandidates[i] = g;
                    EditorGUILayout.LabelField($"LOD{g.lodIndex} \"{g.material.name}\": {g.entries.Count} objects", EditorStyles.miniLabel);
                }
                if (!g.include) continue;

                int totalVerts = 0;
                var removed = new List<string>();
                foreach (var e in g.entries)
                {
                    if (e.renderer == null) continue;
                    var mesh = e.originalMesh ?? e.fbxMesh;
                    int verts = mesh != null ? mesh.vertexCount : 0;
                    totalVerts += verts;
                    removed.Add($"{e.renderer.name} ({UiNumber.Count(verts)} v)");
                }
                // The kept object's name, as MeshSplitMerge.MergeSameMaterial gives it.
                string firstName = g.entries[0].renderer != null ? g.entries[0].renderer.name : "merged";
                string mergedName = ctx.LodGroup != null ? MeshNaming.LodName(MeshNaming.StripLod(firstName), g.lodIndex) : firstName;
                UiStatus.Note($"Removes {string.Join(", ", removed)}; creates {mergedName} ({UiNumber.Count(totalVerts)} v).");
            }

            // Up / Down move the focused group, Space ticks it.
            if (UiList.TickKeys(MergeKeys, mergeCandidates.Count, ref mergeFocus) == UiKey.Toggle)
            {
                var focused = mergeCandidates[mergeFocus];
                focused.include = !focused.include;
                mergeCandidates[mergeFocus] = focused;
                UiKeys.Use(MergeKeys);
                requestRepaint?.Invoke();
            }

            int selected = mergeCandidates.Count(g => g.include);
            if (UiActions.Button($"Merge Selected ({selected})", "Makes one object of each ticked group and removes the others. One Undo step.", UiRole.Apply,
                    UiJob.BusyReason ?? (selected > 0 ? null : "Tick a group to merge.")))
                Later(() => { FixMeshMerge(); requestRepaint?.Invoke(); });
            UiStatus.Note("Overwrite FBX writes a merge of FBX nodes into the file: the first object's node takes the merged geometry, the other nodes are removed.");
        }

        // ═══════════════════════════════════════════════════════════════
        // Section 6: Mesh Attributes
        // ═══════════════════════════════════════════════════════════════

        void DrawAttributesSection()
        {
            UiSection.Gap();
            bool read = meshReport != null && meshReport.attributes.Count > 0;
            if (!UiSection.Fold(FoldKey + "Attributes", "Mesh Attributes", false, read ? null : "after Check Model")) return;
            if (!read)
            {
                UiStatus.Note(NothingToChange ?? "Check Model, or Check All above, reads each mesh's channels.");
                return;
            }

            // Current state per mesh
            foreach (var attr in meshReport.attributes)
                EditorGUILayout.LabelField(new GUIContent(attr.meshName, attr.meshName), new GUIContent(Channels(attr)), EditorStyles.miniLabel);

            DrawWantedChannels();
            DrawAttributeChanges(out string adds, out string removes);
            if (adds != null) UiStatus.Note($"Apply adds {adds}.");
            if (removes != null)
                UiStatus.Line(UiState.Warning, $"Apply removes {removes}.",
                    "What the channel holds is gone from these meshes: lightmap UVs most often sit in UV1, baked occlusion in the colours.");
            if (UiActions.Button("Apply", "Adds and removes these channels on the model's copies of the meshes. An added UV channel is all zero, "
                    + "added colours are white. One Undo step.", UiRole.Apply,
                    UiJob.BusyReason ?? (adds != null || removes != null ? null : "Every mesh already has exactly these channels.")))
                Later(FixApplyAttributes);
        }

        // The channels every mesh should have, a chip each.
        void DrawWantedChannels()
        {
            UiStatus.Note("The channels every mesh is to have, now those the model has. Turn one on to add it where it is missing, off to remove it.");
            using (new EditorGUILayout.HorizontalScope())
            {
                wantedChosen |= UiActions.Chip(ref ensureNormals, "Normals", WantedTip("normals"));
                wantedChosen |= UiActions.Chip(ref ensureTangents, "Tangents", WantedTip("tangents"));
                wantedChosen |= UiActions.Chip(ref ensureColors, "Colors", WantedTip("vertex colours"));
            }
            for (int row = 0; row < 2; row++)
                using (new EditorGUILayout.HorizontalScope())
                    for (int ch = row * 4; ch < row * 4 + 4; ch++)
                        wantedChosen |= UiActions.Chip(ref ensureUv[ch], "UV" + ch, WantedTip("UV" + ch));
        }

        static string WantedTip(string channel) => $"On: every mesh has {channel}, added by Apply where missing. Off: Apply removes {channel} from every mesh.";

        // The chips on what the model has, as long as the user changed none of them: a model's own channels are never
        // compared with those of the model shown before it.
        void WantWhatTheModelHas()
        {
            var root = ModelRoot;
            if (root != wantedFor) { wantedFor = root; wantedChosen = false; }
            if (wantedChosen) return;
            ensureNormals = meshReport.attributes.Any(a => a.hasNormals);
            ensureTangents = meshReport.attributes.Any(a => a.hasTangents);
            ensureColors = meshReport.attributes.Any(a => a.hasColors);
            for (int ch = 0; ch < ensureUv.Length; ch++) ensureUv[ch] = meshReport.attributes.Any(a => a.hasUv[ch]);
        }

        // What Apply would change, a line per mesh it changes; in all, each channel with the number of its meshes, null for none.
        void DrawAttributeChanges(out string allAdds, out string allRemoves)
        {
            var added = new List<string>();
            var removed = new List<string>();
            foreach (var attr in meshReport.attributes)
            {
                var (adds, removes) = AttributeChanges(attr);
                added.AddRange(adds);
                removed.AddRange(removes);
                if (adds.Count == 0 && removes.Count == 0) continue;
                var parts = new List<string>();
                if (adds.Count > 0) parts.Add("+" + string.Join(" +", adds));
                if (removes.Count > 0) parts.Add("-" + string.Join(" -", removes));
                EditorGUILayout.LabelField(new GUIContent(attr.meshName, attr.meshName), new GUIContent(string.Join("  ", parts)), EditorStyles.miniLabel);
            }
            allAdds = InMeshes(added, "to");
            allRemoves = InMeshes(removed, "from");
        }

        /// <summary>"UV1 from 3 meshes, normals from 1 mesh": a channel named once per mesh, counted; null for none.</summary>
        internal static string InMeshes(IEnumerable<string> channels, string preposition)
        {
            var words = channels.GroupBy(c => c).Select(c => $"{c.Key} {preposition} {Meshes(c.Count())}").ToList();
            return words.Count == 0 ? null : string.Join(", ", words);
        }

        static string Channels(MeshAttributeInfo attr)
        {
            var present = new List<string>();
            if (attr.hasNormals) present.Add("normals");
            if (attr.hasTangents) present.Add("tangents");
            if (attr.hasColors) present.Add("colours");
            for (int ch = 0; ch < 8; ch++)
                if (attr.hasUv[ch]) present.Add($"UV{ch}");
            return present.Count > 0 ? string.Join(", ", present) : "(none)";
        }

        // What Apply adds to and removes from one mesh.
        (List<string> adds, List<string> removes) AttributeChanges(MeshAttributeInfo attr)
        {
            var adds = new List<string>();
            var removes = new List<string>();
            void Want(bool want, bool has, string name)
            {
                if (want && !has) adds.Add(name);
                else if (!want && has) removes.Add(name);
            }
            Want(ensureNormals, attr.hasNormals, "normals");
            Want(ensureTangents, attr.hasTangents, "tangents");
            Want(ensureColors, attr.hasColors, "colours");
            for (int ch = 0; ch < 8; ch++)
                Want(ensureUv[ch], attr.hasUv[ch], $"UV{ch}");
            return (adds, removes);
        }


        // ═══════════════════════════════════════════════════════════════
        // Section: Import Settings
        // ═══════════════════════════════════════════════════════════════

        void ScanImportSettings()
        {
            importIssues = new List<MeshHygieneUtility.ImportSettingsIssue>();
            if (!HasModel || ctx.MeshEntries == null) return;

            var fbxPaths = SidecarStore.FbxPaths(ctx.MeshEntries);
            foreach (var path in fbxPaths)
                MeshHygieneUtility.ScanImportSettings(path, importIssues);

            UvtLog.Info($"Import Settings scan: {importIssues.Count(i => i.isHardIssue)} issue(s) across {fbxPaths.Count} FBX file(s).");
        }

        const string ImportSettingNames = "Generate Lightmap UVs, Weld Vertices, Mesh Compression and Optimize Mesh";
        const int ImportFilesNamed = 10;

        /// <summary>What Fix and Reimport asks before it changes the import settings of <paramref name="paths"/>.</summary>
        internal static string ImportQuestion(IReadOnlyCollection<string> paths)
        {
            string files = string.Join("\n", paths.Take(ImportFilesNamed).Select(System.IO.Path.GetFileName));
            if (paths.Count > ImportFilesNamed) files += $"\nand {UiNumber.Count(paths.Count - ImportFilesNamed)} more";
            return $"{ImportSettingNames} are turned off in the import settings, and Unity imports again:\n\n{files}\n\n" +
                "Every scene and prefab that uses these files takes the new import. Undo does not bring the settings back: " +
                "turn them on again in the Inspector of the file.";
        }

        void FixImportSettings()
        {
            var paths = new HashSet<string>((importIssues ?? new List<MeshHygieneUtility.ImportSettingsIssue>())
                .Where(i => i.isHardIssue).Select(i => i.assetPath));
            if (paths.Count == 0) return;
            if (!UiDialogs.Ask("Fix import settings", ImportQuestion(paths), "Fix and Reimport", "Cancel")) return;
            foreach (var path in paths)
            {
                Uv2AssetPostprocessor.PrepareImportSettings(path, force: true);
                UvtLog.Info($"Import Settings: normalized '{System.IO.Path.GetFileName(path)}'.");
            }

            UvtLog.Info($"Import Settings: fixed {paths.Count} FBX file(s).");
            ctx.RefreshShown();
            // The file is imported again: every mesh of it may have changed.
            AfterMeshesReplaced();
            requestRepaint?.Invoke();
        }

        void FixApplyAttributes()
        {
            if (meshReport == null) return;

            using var _undo = MeshHygieneUtility.BeginUndoGroup("Cleanup: Apply Attributes");
            int changed = 0;

            foreach (var attr in meshReport.attributes)
            {
                var entry = attr.entry;
                if (entry.meshFilter == null) continue;

                // Check if any change needed
                bool needsChange = false;
                if (ensureNormals != attr.hasNormals) needsChange = true;
                if (ensureTangents != attr.hasTangents) needsChange = true;
                if (ensureColors != attr.hasColors) needsChange = true;
                for (int ch = 0; ch < 8; ch++)
                    if (ensureUv[ch] != attr.hasUv[ch]) needsChange = true;

                if (!needsChange) continue;

                if (!MeshHygieneUtility.PrepareWritable(entry, "Apply Attributes", out var mesh))
                    continue;

                int vertCount = mesh.vertexCount;

                // Normals
                if (ensureNormals && !attr.hasNormals)
                {
                    mesh.RecalculateNormals();
                    UvtLog.Info($"[Cleanup] {mesh.name}: added normals");
                }
                else if (!ensureNormals && attr.hasNormals)
                {
                    mesh.normals = null;
                    UvtLog.Info($"[Cleanup] {mesh.name}: removed normals");
                }

                // Tangents
                if (ensureTangents && !attr.hasTangents)
                {
                    if ((attr.hasNormals || ensureNormals) && attr.hasUv[0])
                        mesh.RecalculateTangents();
                    else
                    {
                        var tangents = new Vector4[vertCount];
                        for (int vi = 0; vi < vertCount; vi++)
                            tangents[vi] = new Vector4(1f, 0f, 0f, 1f);
                        mesh.tangents = tangents;
                    }
                    UvtLog.Info($"[Cleanup] {mesh.name}: added tangents");
                }
                else if (!ensureTangents && attr.hasTangents)
                {
                    mesh.tangents = null;
                    UvtLog.Info($"[Cleanup] {mesh.name}: removed tangents");
                }

                // Colors
                if (ensureColors && !attr.hasColors)
                {
                    var colors = new Color[vertCount];
                    for (int vi = 0; vi < vertCount; vi++)
                        colors[vi] = Color.white;
                    VertexChannels.SetColors(mesh, colors);
                    UvtLog.Info($"[Cleanup] {mesh.name}: added vertex colors");
                }
                else if (!ensureColors && attr.hasColors)
                {
                    VertexChannels.SetColors(mesh, null);
                    UvtLog.Info($"[Cleanup] {mesh.name}: removed vertex colors");
                }

                // UV channels
                for (int ch = 0; ch < 8; ch++)
                {
                    if (ensureUv[ch] && !attr.hasUv[ch])
                    {
                        VertexChannels.SetUvs(mesh, ch, new Vector2[vertCount]);
                        UvtLog.Info($"[Cleanup] {mesh.name}: added UV{ch}");
                    }
                    else if (!ensureUv[ch] && attr.hasUv[ch])
                    {
                        VertexChannels.SetUvs(mesh, ch, null);
                        UvtLog.Info($"[Cleanup] {mesh.name}: removed UV{ch}");
                    }
                }

                changed++;
            }

            UvtLog.Info($"Applied attribute changes to {changed} mesh(es).");
            wantedChosen = false;
            AfterMeshEdit(MeshCheck.Weld, MeshCheck.EmptyChannels, MeshCheck.NonFinite, MeshCheck.Normals, MeshCheck.UvArea);
            requestRepaint?.Invoke();
        }

        // ═══════════════════════════════════════════════════════════════
        // Helpers
        // ═══════════════════════════════════════════════════════════════


        // ── Unused interface methods ──

        public void OnDrawToolbarExtra() { }
        public void OnDrawStatusBar() { }
        public void OnDrawCanvasOverlay(UvCanvasView canvas, float cx, float cy, float sz) => DrawShownShapesUv(canvas, cx, cy, sz);

        public IEnumerable<UvCanvasView.FillModeEntry> GetFillModes()
        {
            yield break;
        }

        public void OnSceneGUI(SceneView sv) { }
    }
}
