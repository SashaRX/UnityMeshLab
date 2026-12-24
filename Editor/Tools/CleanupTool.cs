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
            public List<WeldEntry> weldCandidates = new List<WeldEntry>();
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

        struct WeldEntry
        {
            public MeshEntry entry;
            // A weld writes the mesh anew without its blend shapes, so Cleanup leaves such a mesh.
            public bool hasBlendShapes;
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

        struct LodInfo
        {
            public int lodIndex;
            public int totalVerts, totalTris;
            public int deltaVerts, deltaTris;
            public MeshLinesList meshes;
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
            // An Undo reads the model again without waiting for the tab: a check or a fix in flight works on what is gone.
            meshJob?.Cancel();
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
            Act(UiCheckRow.Draw(row, UiJob.BusyReason ?? (JoinsSlots(materialIssues) ? MeshFixKeptBy(row) : null)), ScanMaterials, FixMaterials);
            if (materialIssues == null) return;
            DrawFindings("Cleanup.MaterialFindings", materialIssues, ref materialFocus, LevelOf);
            UiStatus.Message(UiState.Warning, materialStayed);
        }

        // Of the material fixes the one that changes a mesh: two slots with one material become one submesh.
        internal static bool JoinsSlots(List<MaterialIssue> issues)
        {
            for (int i = 0; i < (issues?.Count ?? 0); i++)
                if (issues[i].kind == MaterialIssue.Kind.DuplicateSlot && issues[i].Repair != null && !issues[i].LeftOut) return true;
            return false;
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
            // Joined slots are another mesh: what its rows found is of the one before.
            if (CleanupMaterials.Fix(taken)) AfterMeshEdit(AllMeshChecks);
            AfterMaterialsChanged();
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
                lod.meshes.Draw();
                EditorGUI.indentLevel--;
            }
        }

        void DrawMeshRecalcSection()
        {
            if (!UiSection.Fold(FoldKey + "Recalculate", "Recalculate / Optimize", false)) return;
            UiStatus.Note("These run on every mesh of the model, whatever the checks above found.");

            string busy = UiJob.BusyReason ?? NothingToChange ?? newUv2Held;
            // Two and two: with their verb the four do not fit one row of the sidebar.
            using (new EditorGUILayout.HorizontalScope())
            {
                if (UiActions.Button("Recalculate Normals", "Makes the normals of every mesh anew from its faces. An edge whose vertices are split, at a UV seam too, becomes a hard edge. One Undo step.", UiRole.Apply, busy))
                    Later(() => StartMeshEdit("Recalculate Normals", () => FixMeshRecalculate(RecalcKind.Normals)));
                if (UiActions.Button("Recalculate Tangents", "Makes the tangents of every mesh anew from its normals and UV0; a normal map is read through them. One Undo step.", UiRole.Apply, busy))
                    Later(() => StartMeshEdit("Recalculate Tangents", () => FixMeshRecalculate(RecalcKind.Tangents)));
            }

            // Read on Layout only: Layout and Repaint draw the same controls, and the paths are
            // not resolved for every mesh on every repaint.
            if (Event.current.type == EventType.Layout)
                optimizeFbxNote = ctx.MeshEntries != null && ctx.MeshEntries.Any(e => e.include && MeshHygieneUtility.FromFbx(e));
            using (new EditorGUILayout.HorizontalScope())
            {
                if (UiActions.Button("Recalculate Bounds", "Fits the box by which Unity decides whether a mesh is on screen to the vertices of each mesh. One Undo step.", UiRole.Apply, busy))
                    Later(() => StartMeshEdit("Recalculate Bounds", () => FixMeshRecalculate(RecalcKind.Bounds)));
                if (UiActions.Button("Optimize Mesh",
                        "Joins equal vertices of every mesh and puts vertices and faces in the order a graphics card reads fastest. A mesh with bones or blend shapes stays as it is. One Undo step."
                        + (optimizeFbxNote ? " " + OptimizeFbxNote : ""), UiRole.Apply, busy))
                    Later(() => StartMeshEdit("Optimize Mesh", FixMeshOptimize));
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
            UiJob.RunToEnd(ScanMeshSteps());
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

        // The Weld mode, for the scan and the weld fix; a change asks for a new check of the weld row. Off while a job runs,
        // as the buttons beside it are: the job walks the meshes this mode found, and a change would take them away under it.
        void DrawWeldMode()
        {
            using (new EditorGUI.DisabledScope(UiJob.BusyReason != null))
                SetWeldMode(UiFields.Choice("Weld", WeldModeTooltip, WeldSettings.Mode));
        }

        void SetWeldMode(WeldMode mode)
        {
            if (mode == WeldSettings.Mode || Busy) return;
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

        IEnumerator<float> FixMeshWeld()
        {
            foreach (var kept in meshReport.weldCandidates.Where(w => w.hasBlendShapes)) SayKeptForShapes(kept.entry);
            // One mode for all of them: the one the row was checked with.
            var mode = WeldSettings.Mode;
            // What the worker found on the mesh whose turn it is.
            WeldFound found = null;
            return EditMeshes("Cleanup: Batch Weld", meshReport.weldCandidates.Where(w => !w.hasBlendShapes), w => w.entry,
                (w, mesh) => Weld(mesh, mode, found?.For(w.entry)),
                RowTouches(MeshCheck.Weld), (meshes, _) => UvtLog.Info($"Batch weld complete: {meshes} mesh(es) welded."),
                before: (w, progress) => FindWeld(w.entry, mode, progress, f => found = f), after: (_, mesh, change) => OptimizeWelded(mesh, change));
        }

        // The weld of one mesh as a worker found it, and how often the mesh had been changed when it was read.
        sealed class WeldFound
        {
            internal Mesh source;
            internal int changes;
            internal Dictionary<int, int> map;

            // Null when the mesh is another one by now: the weld finds its vertices itself.
            internal Dictionary<int, int> For(MeshEntry entry)
                => source != null && (entry.originalMesh ?? entry.fbxMesh) == source && EditorUtility.GetDirtyCount(source) == changes ? map : null;
        }

        static IEnumerator<float> FindWeld(MeshEntry entry, WeldMode mode, float progress, Action<WeldFound> take)
        {
            take(null);
            var source = entry.originalMesh ?? entry.fbxMesh;
            if (source == null || !source.isReadable) return Enumerable.Empty<float>().GetEnumerator();
            int changes = EditorUtility.GetDirtyCount(source);
            var search = Uv0Analyzer.ReadWeldMap(source, mode);
            return UiJob.Wait("Finding the vertices to weld", _ => search(),
                map => take(new WeldFound { source = source, changes = changes, map = map }), progress);
        }

        static void SayKeptForShapes(MeshEntry entry) => UvtLog.Warn($"[Cleanup] Skipped '{entry.originalMesh?.name}' — blend shapes present.");

        static MeshChange Weld(Mesh mesh, WeldMode mode, Dictionary<int, int> found)
        {
            int before = mesh.vertexCount;
            return Uv0Analyzer.WeldInPlace(mesh, mode, found) ? Welded(mesh, before) : null;
        }

        static MeshChange OptimizeWelded(Mesh mesh, MeshChange weld)
        {
            // The optimizer carries no bone weights over: a deformed mesh gets the weld alone.
            if (MeshAccess.IsDeformed(mesh)) return weld;
            int before = mesh.vertexCount + weld.Count;
            MeshOptimizer.OptimizeKeepingSeams(mesh);
            return Welded(mesh, before);
        }

        // The count the mesh ends with: the optimizer gives a vertex two submeshes share to each of them.
        static MeshChange Welded(Mesh mesh, int before)
            => new MeshChange(before - mesh.vertexCount, $"Welded: {mesh.name} ({before} → {mesh.vertexCount} verts)");

        IEnumerator<float> FixMeshRemoveDegenerate()
            => EditMeshes("Cleanup: Remove Degenerate Triangles", meshReport.degenerateEntries.Where(d => !d.keepsFaces), d => d.entry,
                (_, mesh) => Removed(mesh, MeshHygieneUtility.RemoveDegenerateTriangles(mesh), "degenerate triangle(s)"), RowTouches(MeshCheck.Degenerate),
                (meshes, removed) => UvtLog.Info($"Removed {removed} degenerate triangle(s) across {meshes} mesh(es)."));

        static MeshChange Removed(Mesh mesh, int removed, string what)
            => removed > 0 ? new MeshChange(removed, $"[Cleanup] {mesh.name}: removed {removed} {what}") : null;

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

        IEnumerator<float> FixMeshRemoveDuplicateFaces()
            => EditMeshes("Cleanup: Remove Duplicate Faces", meshReport.duplicateEntries.Where(d => !d.keepsFaces), d => d.entry,
                (_, mesh) => Removed(mesh, MeshHygieneUtility.RemoveDuplicateFaces(mesh), "duplicate face(s)"), RowTouches(MeshCheck.Duplicates),
                (meshes, removed) => UvtLog.Info($"Removed {removed} duplicate face(s) across {meshes} mesh(es)."));

        IEnumerator<float> FixMeshRemoveUnusedVertices()
        {
            foreach (var kept in meshReport.unusedVertEntries.Where(u => u.hasBlendShapes)) SayKeptForShapes(kept.entry);
            return EditMeshes("Cleanup: Remove Unused Vertices", meshReport.unusedVertEntries.Where(u => !u.hasBlendShapes), u => u.entry,
                (_, mesh) => Removed(mesh, MeshHygieneUtility.CompactVertices(mesh), "unused vertex(es)"), RowTouches(MeshCheck.Unused),
                (meshes, removed) => UvtLog.Info($"Removed {removed} unused vertex(es) across {meshes} mesh(es)."));
        }

        enum RecalcKind { Normals, Tangents, Bounds }

        // The meshes a button that works on the whole model takes.
        IEnumerable<MeshEntry> IncludedEntries() => HasModel ? ctx.MeshEntries.Where(e => e.include) : Enumerable.Empty<MeshEntry>();

        IEnumerator<float> FixMeshRecalculate(RecalcKind kind)
        {
            string label = "Cleanup: Recalculate " + kind;
            // Strict weld compares normals and tangents, which the normals row reads; bounds change no check.
            var touches = kind == RecalcKind.Bounds ? Array.Empty<MeshCheck>() : NormalEditTouches;
            return EditMeshes(label, IncludedEntries(), e => e, (_, mesh) => Recalculate(mesh, kind), touches, (meshes, _) =>
            {
                UvtLog.Info($"{label}: {meshes} mesh(es).");
                AfterMeshEdit(touches);
            });
        }

        static MeshChange Recalculate(Mesh mesh, RecalcKind kind)
        {
            switch (kind)
            {
                case RecalcKind.Normals:  mesh.RecalculateNormals();  break;
                case RecalcKind.Tangents: mesh.RecalculateTangents(); break;
                default:                  mesh.RecalculateBounds();   break;
            }
            return new MeshChange(1, null);
        }

        IEnumerator<float> FixMeshOptimize()
        {
            var entries = IncludedEntries().Where(e => !KeptFromOptimizer(e));
            return EditMeshes("Cleanup: Optimize Mesh", entries, e => e, Optimize, AllMeshChecks, (meshes, fromFbx) =>
            {
                UvtLog.Info($"Optimize Mesh: {meshes} mesh(es).");
                AfterMeshEdit(AllMeshChecks);
                if (fromFbx > 0)
                    UvtLog.Warn($"[Cleanup] Optimize Mesh changed the scene's copy of {fromFbx} mesh(es) of an FBX. {OptimizeFbxNote}");
            });
        }

        static bool KeptFromOptimizer(MeshEntry entry)
        {
            var mesh = entry.originalMesh ?? entry.fbxMesh;
            if (mesh == null) return false;
            string why = MeshAccess.IsDeformed(mesh) ? "is skinned or has blend shapes"
                : HasSubmesh(mesh, topology => topology != MeshTopology.Triangles && topology != MeshTopology.Quads) ? "has a submesh of lines or points"
                : null;
            if (why == null) return false;
            UvtLog.Warn($"[Cleanup] Optimize Mesh left '{mesh.name}' as it is: it {why}, which it would lose.");
            return true;
        }

        static bool HasSubmesh(Mesh mesh, Func<MeshTopology, bool> ofTopology)
            => Enumerable.Range(0, mesh.subMeshCount).Any(s => ofTopology(mesh.GetTopology(s)));

        // Counted in what it changed: the meshes of an FBX, whose save may not keep the new order.
        static MeshChange Optimize(MeshEntry entry, Mesh mesh)
        {
            var result = MeshOptimizer.OptimizeKeepingSeams(mesh);
            if (result.ok)
                return new MeshChange(MeshHygieneUtility.FromFbx(entry) ? 1 : 0, $"[Cleanup] Optimized {mesh.name}: {result.originalVertexCount} → {result.optimizedVertexCount} verts");
            if (!string.IsNullOrEmpty(result.error)) UvtLog.Warn($"[Cleanup] Optimize failed on {mesh.name}: {result.error}");
            return null;
        }

        // A save of an FBX writes its channels onto the file's own vertices: it joins points
        // only for a Weld that left the faces as they were, and never takes meshopt's order.
        // An edit it cannot take is released, and the renderer shows the file's mesh again.
        // The import keeps the file's order too: a save turns the importer's Optimize Mesh and
        // Weld Vertices off (Uv2AssetPostprocessor.PrepareImportSettings), so they are no way round.
        const string OptimizeFbxNote = "Overwrite FBX may not keep it: the file has a vertex order of its own, and a change the save cannot "
            + "take is given up for the file's mesh. Mesh Lab also turns Optimize Mesh and Weld Vertices off in the import settings of an FBX it saves.";

        bool optimizeFbxNote;

        IEnumerator<float> FixMeshStripUvs()
            => EditMeshes("Cleanup: Strip Empty Channels", meshReport.emptyUvEntries.Where(e => e.channels.Count > 0), e => e.entry,
                (found, mesh) => StripUvs(mesh, found.channels), RowTouches(MeshCheck.EmptyChannels),
                (_, stripped) => UvtLog.Info($"Stripped {stripped} empty channel(s) total."));

        // Vertex colours are not taken off: all zero, they may still be valid AO (full occlusion).
        static MeshChange StripUvs(Mesh mesh, List<int> channels)
        {
            foreach (int ch in channels)
                VertexChannels.SetUvs(mesh, ch, null);
            return new MeshChange(channels.Count, $"Stripped {channels.Count} empty UV channel(s) from {mesh.name}");
        }

        // The ticked meshes, as they are ticked now: the ticks can change while the job runs.
        void FixMeshSplitByMaterial()
        {
            if (splitCandidates == null) return;
            var taken = splitCandidates.Where(s => s.include).Select(s => new MeshSplitMerge.SplitCandidate { entry = s.entry }).ToList();
            StartMeshEdit("Split by Material", () => ChangeObjects(MeshSplitMerge.SplitSteps(ctx, taken, "Cleanup: Split by Material",
                () => StillShown(taken.Select(s => s.entry)), _ => AfterObjectsChanged())));
        }

        void FixMeshMerge()
        {
            if (mergeCandidates == null) return;
            var taken = mergeCandidates.Where(g => g.include)
                .Select(g => new MeshSplitMerge.MergeGroup { lodIndex = g.lodIndex, material = g.material, entries = g.entries }).ToList();
            StartMeshEdit("Merge Same Material", () => ChangeObjects(MeshSplitMerge.MergeSteps(ctx, taken, "Cleanup: Merge Same-Material",
                () => StillShown(taken.SelectMany(g => g.entries)), _ => AfterObjectsChanged())));
        }

        // The steps of a split or a merge; the last one reads the model again, which is this tab's own change of it.
        IEnumerator<float> ChangeObjects(IEnumerator<float> steps)
        {
            using (steps)
                for (bool more = true; more;)
                {
                    OwnNotices(() => more = steps.MoveNext());
                    if (more) yield return steps.Current;
                }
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

        // The slots hold other materials: what the check of them said is out of date, and so is what can be split or merged,
        // which goes by them.
        void AfterMaterialsChanged()
        {
            ScanMaterials();
            if (splitCandidates != null) ScanSplitMerge();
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
            ListSplitMergeWords();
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
            for (int i = 0; i < LinesShown(SplitKeys, splitCandidates.Count); i++)
            {
                var sc = splitCandidates[i];
                if (sc.entry.renderer == null || (sc.entry.originalMesh ?? sc.entry.fbxMesh) == null) continue;
                using (var scope = new EditorGUILayout.HorizontalScope())
                {
                    if (UiList.Pressed(SplitKeys, scope.rect)) splitFocus = i;
                    if (i == splitFocus) UiList.Focus(scope.rect, EditorWindow.focusedWindow is UvToolHub);
                    sc.include = GUILayout.Toggle(sc.include, UiContent.Temp("", SplitTip), GUILayout.Width(UiTheme.CheckWidth));
                    UiLandmarks.MarkLast("Tick to split", SplitTip);
                    splitCandidates[i] = sc;
                    EditorGUILayout.LabelField(splitWords[i].title, EditorStyles.miniLabel);
                }
                if (sc.include) UiStatus.Note(splitWords[i].note);
            }
            DrawMoreLines(SplitKeys, splitCandidates.Count);

            if (TickKey(SplitKeys, splitCandidates.Count, ref splitFocus))
            {
                var focused = splitCandidates[splitFocus];
                focused.include = !focused.include;
                splitCandidates[splitFocus] = focused;
                UiKeys.Use(SplitKeys);
                requestRepaint?.Invoke();
            }

            int selected = splitCandidates.Count(s => s.include);
            if (UiActions.Button($"Split Selected ({selected})", "Makes an object of each material of the ticked meshes and removes the meshes. One Undo step.", UiRole.Apply,
                    UiJob.BusyReason ?? (selected > 0 ? newUv2Held : "Tick a mesh to split.")))
                Later(FixMeshSplitByMaterial);
            UiStatus.Note("Overwrite FBX writes a split of an FBX node into the file: each part becomes a node of its own (beside the node, or under it when the node stays as their container) with the node's polygons as the file has them, and the node's mesh leaves the file.");
        }

        // The groups Merge may take, each with what it removes and creates, and the button for the chosen ones.
        void DrawMergeCandidates()
        {
            if (mergeCandidates == null || mergeCandidates.Count == 0) return;
            for (int i = 0; i < LinesShown(MergeKeys, mergeCandidates.Count); i++)
            {
                var g = mergeCandidates[i];
                using (var scope = new EditorGUILayout.HorizontalScope())
                {
                    if (UiList.Pressed(MergeKeys, scope.rect)) mergeFocus = i;
                    if (i == mergeFocus) UiList.Focus(scope.rect, EditorWindow.focusedWindow is UvToolHub);
                    g.include = GUILayout.Toggle(g.include, UiContent.Temp("", MergeTip), GUILayout.Width(UiTheme.CheckWidth));
                    UiLandmarks.MarkLast("Tick to merge", MergeTip);
                    mergeCandidates[i] = g;
                    EditorGUILayout.LabelField(mergeWords[i].title, EditorStyles.miniLabel);
                }
                if (g.include) UiStatus.Note(mergeWords[i].note);
            }
            DrawMoreLines(MergeKeys, mergeCandidates.Count);

            if (TickKey(MergeKeys, mergeCandidates.Count, ref mergeFocus))
            {
                var focused = mergeCandidates[mergeFocus];
                focused.include = !focused.include;
                mergeCandidates[mergeFocus] = focused;
                UiKeys.Use(MergeKeys);
                requestRepaint?.Invoke();
            }

            int selected = mergeCandidates.Count(g => g.include);
            if (UiActions.Button($"Merge Selected ({selected})", "Makes one object of each ticked group and removes the others. One Undo step.", UiRole.Apply,
                    UiJob.BusyReason ?? (selected > 0 ? newUv2Held : "Tick a group to merge.")))
                Later(FixMeshMerge);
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
            channelLines.Draw();

            DrawWantedChannels();
            // On Layout: Layout and Repaint draw the same lines.
            if (changesStale && Event.current.type == EventType.Layout) ListAttributeChanges();
            changeLines.Draw();
            if (allAdds != null) UiStatus.Note($"Apply adds {allAdds}.");
            if (allRemoves != null)
                UiStatus.Line(UiState.Warning, $"Apply removes {allRemoves}.",
                    "What the channel holds is gone from these meshes: lightmap UVs most often sit in UV1, baked occlusion in the colours.");
            if (UiActions.Button("Apply", "Adds and removes these channels on the model's copies of the meshes. An added UV channel is all zero, "
                    + "added colours are white. One Undo step.", UiRole.Apply,
                    UiJob.BusyReason ?? (allAdds != null || allRemoves != null ? newUv2Held : "Every mesh already has exactly these channels.")))
                Later(() => StartMeshEdit("Apply Attributes", FixApplyAttributes));
        }

        // The channels every mesh should have, a chip each.
        void DrawWantedChannels()
        {
            bool chosen = false;
            UiStatus.Note("The channels every mesh is to have, now those the model has. Turn one on to add it where it is missing, off to remove it.");
            using (new EditorGUILayout.HorizontalScope())
            {
                chosen |= UiActions.Chip(ref ensureNormals, "Normals", WantedTip("normals"));
                chosen |= UiActions.Chip(ref ensureTangents, "Tangents", WantedTip("tangents"));
                chosen |= UiActions.Chip(ref ensureColors, "Colors", WantedTip("vertex colours"));
            }
            for (int row = 0; row < 2; row++)
                using (new EditorGUILayout.HorizontalScope())
                    for (int ch = row * 4; ch < row * 4 + 4; ch++)
                        chosen |= UiActions.Chip(ref ensureUv[ch], "UV" + ch, WantedTip("UV" + ch));
            if (!chosen) return;
            wantedChosen = changesStale = true;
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

        // The chips as the channels every mesh is to have.
        MeshAttributeInfo Wanted() => new MeshAttributeInfo
        {
            hasNormals = ensureNormals,
            hasTangents = ensureTangents,
            hasColors = ensureColors,
            hasUv = (bool[])ensureUv.Clone(),
        };

        // What Apply adds to and removes from one mesh.
        static (List<string> adds, List<string> removes) AttributeChanges(MeshAttributeInfo attr, MeshAttributeInfo wanted)
        {
            var adds = new List<string>();
            var removes = new List<string>();
            void Want(bool want, bool has, string name)
            {
                if (want && !has) adds.Add(name);
                else if (!want && has) removes.Add(name);
            }
            Want(wanted.hasNormals, attr.hasNormals, "normals");
            Want(wanted.hasTangents, attr.hasTangents, "tangents");
            Want(wanted.hasColors, attr.hasColors, "colours");
            for (int ch = 0; ch < 8; ch++)
                Want(wanted.hasUv[ch], attr.hasUv[ch], $"UV{ch}");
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
            var paths = (importIssues ?? new List<MeshHygieneUtility.ImportSettingsIssue>())
                .Where(i => i.isHardIssue).Select(i => i.assetPath).Distinct().ToList();
            if (paths.Count == 0) return;
            if (!UiDialogs.Ask("Fix import settings", ImportQuestion(paths), "Fix and Reimport", "Cancel")) return;
            ReimportWithFixedSettings(paths);
        }

        // The files imported in one pass, as a job: a Cancel before that pass leaves them as they were.
        void ReimportWithFixedSettings(IReadOnlyList<string> paths)
        {
            int set = 0;
            SavedUv2Removal.ReimportShown(ctx, "Fix import settings", paths, path =>
            {
                Uv2AssetPostprocessor.PrepareImportSettings(path, force: true, import: false);
                set++;
            }, () =>
            {
                if (set == 0) return;
                UvtLog.Info($"Import Settings: fixed {set} FBX file(s).");
                // The files are imported again, by a job that failed or was stopped too late as well: every mesh of them may have changed.
                OwnNotices(() =>
                {
                    ctx.RefreshShown();
                    AfterMeshesReplaced();
                });
                requestRepaint?.Invoke();
            });
        }

        IEnumerator<float> FixApplyAttributes()
        {
            // As the chips stand now: one pressed while the job runs is for the next Apply.
            var wanted = Wanted();
            return EditMeshes("Cleanup: Apply Attributes", meshReport.attributes.Where(a => a.entry.meshFilter != null && Differs(a, wanted)), a => a.entry,
                (attr, mesh) => SetAttributes(attr, wanted, mesh), AttributeEditTouches, (meshes, _) =>
                {
                    UvtLog.Info($"Applied attribute changes to {meshes} mesh(es).");
                    if (!Differs(wanted, Wanted())) wantedChosen = false;
                    AfterMeshEdit(AttributeEditTouches);
                });
        }

        static readonly MeshCheck[] AttributeEditTouches =
        {
            MeshCheck.Weld, MeshCheck.EmptyChannels, MeshCheck.NonFinite, MeshCheck.Normals, MeshCheck.UvArea,
        };

        static bool Differs(MeshAttributeInfo attr, MeshAttributeInfo wanted)
        {
            var (adds, removes) = AttributeChanges(attr, wanted);
            return adds.Count > 0 || removes.Count > 0;
        }

        // The channels wanted, added and removed on one mesh.
        static MeshChange SetAttributes(MeshAttributeInfo attr, MeshAttributeInfo wanted, Mesh mesh)
        {
            int vertCount = mesh.vertexCount;
            if (wanted.hasNormals && !attr.hasNormals) mesh.RecalculateNormals();
            else if (!wanted.hasNormals && attr.hasNormals) mesh.normals = null;

            if (wanted.hasTangents && !attr.hasTangents)
            {
                if ((attr.hasNormals || wanted.hasNormals) && attr.hasUv[0]) mesh.RecalculateTangents();
                else mesh.tangents = Enumerable.Repeat(new Vector4(1f, 0f, 0f, 1f), vertCount).ToArray();
            }
            else if (!wanted.hasTangents && attr.hasTangents) mesh.tangents = null;

            if (wanted.hasColors != attr.hasColors)
                VertexChannels.SetColors(mesh, wanted.hasColors ? Enumerable.Repeat(Color.white, vertCount).ToArray() : null);

            for (int ch = 0; ch < 8; ch++)
                if (wanted.hasUv[ch] != attr.hasUv[ch])
                    VertexChannels.SetUvs(mesh, ch, wanted.hasUv[ch] ? new Vector2[vertCount] : null);

            var (adds, removes) = AttributeChanges(attr, wanted);
            var words = new List<string>();
            if (adds.Count > 0) words.Add("added " + string.Join(", ", adds));
            if (removes.Count > 0) words.Add("removed " + string.Join(", ", removes));
            return new MeshChange(adds.Count + removes.Count, $"[Cleanup] {mesh.name}: {string.Join("; ", words)}");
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
