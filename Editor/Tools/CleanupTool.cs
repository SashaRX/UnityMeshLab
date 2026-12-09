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
    public partial class CleanupTool : IUvTool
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

        public void OnActivate(UvToolContext ctx, UvCanvasView canvas)
        {
            this.ctx = ctx;
            this.canvas = canvas;
        }

        public void OnDeactivate() { ClearShownCheck(); }

        public void OnRefresh()
        {
            ClearShownCheck();
            materialIssues = null;
            modelMaterials = null;
            colliderIssues = null;
            sceneIssues = null;
            meshReport = null;
            splitCandidates = null;
            mergeCandidates = null;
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
            DrawGroupActions("Check the scene and the colliders.", () => { ScanScene(); ScanColliders(); },
                "Fix what the scene and collider checks found in the scene.", () => { FixScene(); FixColliders(); },
                scene.Found + colliders.Found > 0);
            DrawSceneSection(scene);
            DrawCollidersSection(colliders);
        }

        void DrawMaterialsGroup()
        {
            UiSection.Gap();
            var materials = MaterialsRow();
            if (!UiSection.Fold(FoldKey + "Materials", "Materials", true, Summary(materialIssues != null, MaterialCounts()))) return;

            DrawMaterialsSection(materials);
            DrawMaterialReplace();
        }

        void DrawMeshDataGroup()
        {
            UiSection.Gap();
            var rows = AllMeshChecks.Select(MeshRow).Append(SplitRow()).Append(MergeRow()).ToArray();
            if (!UiSection.Fold(FoldKey + "MeshData", "Mesh Data", false, Summary(rows.Any(r => r.Run != UiCheckRun.NotChecked), MeshCounts()))) return;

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
            var import = ImportRow();
            if (!UiSection.Fold(FoldKey + "ImportSettings", "Import Settings", false, Summary(importIssues != null, ImportCounts()))) return;

            DrawImportSettingsSection(import);
        }

        // A group's Check All and Fix All, side by side.
        void DrawGroupActions(string checkTooltip, Action check, string fixTooltip, Action fix, bool found)
        {
            string busy = UiJob.BusyReason;
            using (new EditorGUILayout.HorizontalScope())
            {
                if (UiActions.Button("Check All", checkTooltip, UiRole.Check, busy))
                    Later(() => { check(); requestRepaint?.Invoke(); });
                if (UiActions.Button("Fix All", fixTooltip, UiRole.Apply, busy ?? (found ? null : "Nothing found to fix: Check first.")))
                    Later(() => { fix(); requestRepaint?.Invoke(); });
            }
        }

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

        UiCheck MaterialsRow() => IssueRow("Material slots",
            "Empty slots, a tool's preview material left on, LODs whose materials differ from LOD0, spare and repeated slots, materials named in the FBX.",
            materialIssues, i => LevelOf(i.kind), materialIssues != null && materialIssues.Any(i => i.kind != MaterialIssue.Kind.ImporterRemap),
            "Fix the scene's material slots (Undo); the materials named in the FBX need Overwrite FBX.");

        void DrawMaterialsSection(UiCheck row)
        {
            Act(UiCheckRow.Draw(row, UiJob.BusyReason), ScanMaterials, FixMaterials);
            if (materialIssues == null || materialIssues.Count == 0) return;

            foreach (var issue in materialIssues)
                UiStatus.Line(LevelOf(issue.kind), issue.description, LevelTip(LevelOf(issue.kind)));
            if (materialIssues.Any(i => i.kind == MaterialIssue.Kind.ImporterRemap))
                UiStatus.Note("The material names of the FBX's own slots are in the file: Overwrite FBX at the bottom of the window writes them anew.");
        }

        void ScanMaterials()
        {
            materialIssues = new List<MaterialIssue>();
            ScanModelMaterials();
            CleanupMaterials.Scan(ctx.MeshEntries, materialIssues);
            UvtLog.Info($"Material scan: {materialIssues.Count} issue(s) found.");
        }

        void FixMaterials()
        {
            if (materialIssues == null || materialIssues.Count == 0) return;
            CleanupMaterials.Fix(materialIssues);
            materialIssues = null;
            requestRepaint?.Invoke();
        }

        // ═══════════════════════════════════════════════════════════════
        // Section 2: Clean Colliders
        // ═══════════════════════════════════════════════════════════════

        UiCheck ColliderRow() => IssueRow("Colliders",
            "Collision meshes with channels they do not need, copies of one collision mesh, collision objects drawn in the game.",
            colliderIssues, i => LevelOf(i.kind), colliderIssues != null && colliderIssues.Any(i => i.gameObject != null),
            "Fix the scene's collision objects (Undo).");

        void DrawCollidersSection(UiCheck row)
        {
            Act(UiCheckRow.Draw(row, UiJob.BusyReason), ScanColliders, FixColliders);
            if (colliderIssues == null || colliderIssues.Count == 0) return;

            foreach (var issue in colliderIssues)
                UiStatus.Line(LevelOf(issue.kind), issue.description, LevelTip(LevelOf(issue.kind)));
        }

        void ScanColliders()
        {
            colliderIssues = new List<ColliderIssue>();
            var root = ModelRoot;
            if (root == null) return;
            CleanupColliders.Scan(root, colliderIssues);
            UvtLog.Info($"Collider scan: {colliderIssues.Count} issue(s) found.");
        }

        void FixColliders()
        {
            if (colliderIssues == null || colliderIssues.Count == 0) return;
            CleanupColliders.Fix(colliderIssues);
            colliderIssues = null;
            requestRepaint?.Invoke();
        }

        // ═══════════════════════════════════════════════════════════════
        // Section 3: Scene Cleanup
        // ═══════════════════════════════════════════════════════════════

        UiCheck SceneRow() => IssueRow("Scene",
            "LOD objects no LODGroup uses, a LODGroup that differs from its hierarchy, LOD0 without its suffix, a mesh on the root, a missing collider, names.",
            sceneIssues, i => LevelOf(i.kind), true, "Fix what can be fixed in the scene (Undo), then check again.");

        void DrawSceneSection(UiCheck row)
        {
            Act(UiCheckRow.Draw(row, UiJob.BusyReason), ScanScene, FixScene);
            if (sceneIssues == null) return;
            foreach (var issue in sceneIssues)
                UiStatus.Line(LevelOf(issue.kind), issue.description, LevelTip(LevelOf(issue.kind)));
        }

        void ScanScene()
        {
            sceneIssues = new List<SceneIssue>();
            var root = ModelRoot;
            if (root == null) return;
            CleanupScene.Scan(root, ctx.LodGroup, sceneIssues);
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
            if (sceneIssues == null || sceneIssues.Count == 0) return;

            var chain = ctx.EditTarget;
            var target = EditTargetChoice.Target(FixSceneOperation, chain);
            // The objects are mapped to a prefab's through their prefab links, so any root that holds them will do.
            var sceneRoot = chain.Instance?.Root ?? ctx.ShownRoot;
            var issues = sceneIssues;
            var lodGroup = ctx.LodGroup;
            bool needsRefresh;
            try
            {
                needsRefresh = EditTargetWrite.Run(target, sceneRoot, "Cleanup: Fix Scene",
                    (root, map) => CleanupScene.Fix(issues, map, lodGroup != null ? Mapped(map(lodGroup.gameObject)) : null));
            }
            catch (Exception ex)
            {
                UvtLog.Error($"[Cleanup] Fix Scene could not write to {UiEditTarget.Describe(target)}: {ex.Message}");
                needsRefresh = false;
            }

            sceneIssues = null;

            if (needsRefresh)
            {
                ctx.RefreshShown();
                requestRepaint?.Invoke();
            }
        }

        static LODGroup Mapped(GameObject go) => go != null ? go.GetComponent<LODGroup>() : null;

        // ═══════════════════════════════════════════════════════════════
        // Section 4: Mesh
        // ═══════════════════════════════════════════════════════════════

        void DrawMeshSection()
        {
            DrawWeldMode();
            DrawMeshCheckTable();

            if (meshReport == null || meshReport.lods.Count == 0) return;

            // Per-LOD summary
            var first = meshReport.lods[0];
            if (!UiSection.Fold(FoldKey + "MeshSummary", "Vertices and triangles", false,
                    $"LOD{first.lodIndex}: {first.totalVerts:N0} v, {first.totalTris:N0} t")) return;
            foreach (var lod in meshReport.lods)
            {
                string delta = lod.lodIndex > 0 && meshReport.lods.Count > 1
                    ? $" (Δ {lod.deltaVerts:+#,##0;-#,##0;0} v, {lod.deltaTris:+#,##0;-#,##0;0} t)"
                    : "";
                EditorGUILayout.LabelField(
                    $"LOD{lod.lodIndex}: {lod.totalVerts:N0} verts, {lod.totalTris:N0} tris{delta}");
                EditorGUI.indentLevel++;
                foreach (var m in lod.meshes)
                    EditorGUILayout.LabelField($"{m.name}: {m.verts:N0} v, {m.tris:N0} t", EditorStyles.miniLabel);
                EditorGUI.indentLevel--;
            }
        }

        void DrawMeshRecalcSection()
        {
            if (!UiSection.Fold(FoldKey + "Recalculate", "Recalculate / Optimize", false)) return;
            UiStatus.Note("Standalone operations on the meshes shown (a LODGroup or a model without one).");

            string busy = UiJob.BusyReason;
            using (new EditorGUILayout.HorizontalScope())
            {
                if (UiActions.Button("Normals", "Recalculate the normals of the scene's copy of each mesh (Undo).", UiRole.Apply, busy))
                    Later(() => FixMeshRecalculate(RecalcKind.Normals));
                if (UiActions.Button("Tangents", "Recalculate the tangents of the scene's copy of each mesh (Undo).", UiRole.Apply, busy))
                    Later(() => FixMeshRecalculate(RecalcKind.Tangents));
                if (UiActions.Button("Bounds", "Recalculate the bounds of the scene's copy of each mesh (Undo).", UiRole.Apply, busy))
                    Later(() => FixMeshRecalculate(RecalcKind.Bounds));
            }

            // Read on Layout only: Layout and Repaint draw the same controls, and the paths are
            // not resolved for every mesh on every repaint.
            if (Event.current.type == EventType.Layout)
                optimizeFbxNote = ctx.MeshEntries != null && ctx.MeshEntries.Any(e => e.include && FromFbx(e));
            if (UiActions.Button("Optimize Mesh (meshopt)",
                    "Reorders and merges the vertices of the scene's copy of each mesh."
                    + (optimizeFbxNote ? " " + OptimizeFbxNote : ""), UiRole.Apply, busy))
                Later(FixMeshOptimize);
            if (optimizeFbxNote)
                UiStatus.Note(OptimizeFbxNote);
        }

        UiCheck ImportRow() => IssueRow("FBX importers",
            "Unity's own vertex weld and secondary UV generator break the tool's lightmap UV2: they stay off. " +
            "The tool turns them off on every reimport; this check reads the importers of the model's FBX files as they are.",
            importIssues, LevelOf, importIssues != null && importIssues.Any(i => i.isHardIssue),
            "Turn the weld and the UV generator off on these FBX importers, and reimport them.");

        void DrawImportSettingsSection(UiCheck row)
        {
            Act(UiCheckRow.Draw(row, UiJob.BusyReason), ScanImportSettings, FixImportSettings);
            if (importIssues == null) return;
            foreach (var issue in importIssues)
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

            // Initialize desired-state toggles from current mesh attributes (union),
            // but only on first scan (all toggles false = never initialized)
            bool anyToggle = ensureNormals || ensureTangents || ensureColors;
            if (!anyToggle) for (int ch = 0; ch < 8; ch++) if (ensureUv[ch]) { anyToggle = true; break; }
            if (!anyToggle && meshReport.attributes.Count > 0)
            {
                foreach (var attr in meshReport.attributes)
                {
                    if (attr.hasNormals) ensureNormals = true;
                    if (attr.hasTangents) ensureTangents = true;
                    if (attr.hasColors) ensureColors = true;
                    for (int ch = 0; ch < 8; ch++)
                        if (attr.hasUv[ch]) ensureUv[ch] = true;
                }
            }
        }

        static readonly GUIContent WeldModeLabel = new GUIContent("Weld",
            "Strict: only false seams, where every UV, tangent, colour and normal agrees.\n" +
            "By Position: every vertex at one position with one normal, whatever its UVs; the kept vertex's UVs win. " +
            "Hard edges (two normals) stay split. Overwrite FBX joins the points either way; Strict keeps them apart " +
            "where an edge setting (smoothing, crease) differs, By Position keeps the hard edge.");

        // The Weld mode, for the scan and the weld fix; a change asks for a new check of the weld row.
        void DrawWeldMode()
        {
            var mode = (WeldMode)EditorGUILayout.EnumPopup(WeldModeLabel, WeldSettings.Mode);
            SetWeldMode(mode);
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
        const string OptimizeFbxNote = "Saving the FBX is not sure to keep it: the file keeps its own vertex order, and an "
            + "edit the save cannot take is released for the file's mesh. The import gives the file's order again: "
            + "Mesh Lab turns the importer's Optimize Mesh and Weld Vertices off on an FBX it saves.";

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
            splitCandidates = null; mergeCandidates = null; meshReport = null;
            requestRepaint?.Invoke();
        }

        void FixMeshMerge()
        {
            if (mergeCandidates == null || mergeCandidates.Count == 0) return;
            MeshSplitMerge.MergeSameMaterial(ctx, mergeCandidates, "Cleanup: Merge Same-Material");
            splitCandidates = null; mergeCandidates = null; meshReport = null;
            requestRepaint?.Invoke();
        }

        void ScanSplitMerge()
        {
            var report = MeshSplitMerge.Scan(ctx);
            splitCandidates = report.split; mergeCandidates = report.merge;
        }

        // ═══════════════════════════════════════════════════════════════
        // Section 5: Split / Merge
        // ═══════════════════════════════════════════════════════════════

        UiCheck SplitRow() => new UiCheck
        {
            Name = "Multi-material",
            Tooltip = "Meshes with more than one submesh: Split makes an object of each material.",
            Run = splitCandidates == null ? UiCheckRun.NotChecked : UiCheckRun.Checked,
            Found = splitCandidates?.Count ?? 0,
            Level = UiState.Warning,
            Status = splitCandidates != null && splitCandidates.Count > 0 ? Meshes(splitCandidates.Count) : null,
        };

        UiCheck MergeRow() => new UiCheck
        {
            Name = "Same material",
            Tooltip = "Objects of one LOD with one material: Merge makes one object of them.",
            Run = mergeCandidates == null ? UiCheckRun.NotChecked : UiCheckRun.Checked,
            Found = mergeCandidates?.Count ?? 0,
            Level = UiState.Warning,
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
                    sc.include = EditorGUILayout.Toggle(sc.include, GUILayout.Width(UiTheme.CheckWidth));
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
            if (UiActions.Button($"Split Selected ({selected})", "Make an object of each material of the chosen meshes (Undo).", UiRole.Apply,
                    UiJob.BusyReason ?? (selected > 0 ? null : "Choose a mesh to split.")))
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
                    g.include = EditorGUILayout.Toggle(g.include, GUILayout.Width(UiTheme.CheckWidth));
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
                    removed.Add($"{e.renderer.name} ({verts:N0} v)");
                }
                // The kept object's name, as MeshSplitMerge.MergeSameMaterial gives it.
                string firstName = g.entries[0].renderer != null ? g.entries[0].renderer.name : "merged";
                string mergedName = ctx.LodGroup != null ? MeshNaming.LodName(MeshNaming.StripLod(firstName), g.lodIndex) : firstName;
                UiStatus.Note($"Removes {string.Join(", ", removed)}; creates {mergedName} ({totalVerts:N0} v).");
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
            if (UiActions.Button($"Merge Selected ({selected})", "Make one object of each chosen group (Undo).", UiRole.Apply,
                    UiJob.BusyReason ?? (selected > 0 ? null : "Choose a group to merge.")))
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
            if (!UiSection.Fold(FoldKey + "Attributes", "Mesh Attributes", false, read ? null : "after Check All")) return;
            if (!read)
            {
                UiStatus.Note("Check All above reads each mesh's channels.");
                return;
            }

            // Current state per mesh
            foreach (var attr in meshReport.attributes)
                EditorGUILayout.LabelField(new GUIContent(attr.meshName, attr.meshName), new GUIContent(Channels(attr)), EditorStyles.miniLabel);

            DrawWantedChannels();
            var (toAdd, toRemove) = DrawAttributeChanges();

            var changes = new List<string>();
            if (toAdd > 0) changes.Add($"+{toAdd} add");
            if (toRemove > 0) changes.Add($"-{toRemove} remove");
            string label = changes.Count > 0 ? $"Apply ({string.Join(", ", changes)})" : "Apply";
            if (UiActions.Button(label, "Add and remove the channels on the scene's copy of each mesh (Undo).", UiRole.Apply,
                    UiJob.BusyReason ?? (changes.Count > 0 ? null : "Every mesh already has these channels.")))
                Later(FixApplyAttributes);
        }

        // The channels every mesh should have, a chip each.
        void DrawWantedChannels()
        {
            UiStatus.Note("The channels every mesh should have: on adds a missing one, off removes it.");
            using (new EditorGUILayout.HorizontalScope())
            {
                UiActions.Chip(ref ensureNormals, "Normals", "Every mesh has normals.");
                UiActions.Chip(ref ensureTangents, "Tangents", "Every mesh has tangents.");
                UiActions.Chip(ref ensureColors, "Colors", "Every mesh has vertex colours.");
            }
            for (int row = 0; row < 2; row++)
                using (new EditorGUILayout.HorizontalScope())
                    for (int ch = row * 4; ch < row * 4 + 4; ch++)
                        UiActions.Chip(ref ensureUv[ch], "UV" + ch, $"Every mesh has UV{ch}.");
        }

        // What Apply would change, a line per mesh it changes; the channels added and removed in all.
        (int toAdd, int toRemove) DrawAttributeChanges()
        {
            int toAdd = 0, toRemove = 0;
            foreach (var attr in meshReport.attributes)
            {
                var (adds, removes) = AttributeChanges(attr);
                toAdd += adds.Count;
                toRemove += removes.Count;
                if (adds.Count == 0 && removes.Count == 0) continue;
                var parts = new List<string>();
                if (adds.Count > 0) parts.Add("+" + string.Join(" +", adds));
                if (removes.Count > 0) parts.Add("-" + string.Join(" -", removes));
                EditorGUILayout.LabelField(new GUIContent(attr.meshName, attr.meshName), new GUIContent(string.Join("  ", parts)), EditorStyles.miniLabel);
            }
            return (toAdd, toRemove);
        }

        static string Channels(MeshAttributeInfo attr)
        {
            var present = new List<string>();
            if (attr.hasNormals) present.Add("N");
            if (attr.hasTangents) present.Add("T");
            if (attr.hasColors) present.Add("C");
            for (int ch = 0; ch < 8; ch++)
                if (attr.hasUv[ch]) present.Add($"UV{ch}");
            return present.Count > 0 ? string.Join(" ", present) : "(none)";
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
            Want(ensureNormals, attr.hasNormals, "N");
            Want(ensureTangents, attr.hasTangents, "T");
            Want(ensureColors, attr.hasColors, "C");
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

            var fbxPaths = new HashSet<string>();
            foreach (var e in ctx.MeshEntries)
            {
                Mesh m = e.fbxMesh ?? e.originalMesh;
                if (m == null) continue;
                string p = AssetDatabase.GetAssetPath(m);
                if (!string.IsNullOrEmpty(p) && p.EndsWith(".fbx", System.StringComparison.OrdinalIgnoreCase))
                    fbxPaths.Add(p);
            }

            foreach (var path in fbxPaths)
                MeshHygieneUtility.ScanImportSettings(path, importIssues);

            UvtLog.Info($"Import Settings scan: {importIssues.Count} issue(s) across {fbxPaths.Count} FBX file(s).");
        }

        void FixImportSettings()
        {
            if (importIssues == null || importIssues.Count == 0) return;

            // Unique asset paths with hard issues.
            var paths = new HashSet<string>();
            foreach (var i in importIssues)
                if (i.isHardIssue) paths.Add(i.assetPath);

            if (paths.Count == 0)
            {
                UvtLog.Info("Import Settings: nothing to fix (only informational issues).");
                importIssues = null;
                requestRepaint?.Invoke();
                return;
            }

            foreach (var path in paths)
            {
                Uv2AssetPostprocessor.PrepareImportSettings(path, force: true);
                UvtLog.Info($"Import Settings: normalized '{System.IO.Path.GetFileName(path)}'.");
            }

            UvtLog.Info($"Import Settings: fixed {paths.Count} FBX file(s).");
            importIssues = null;
            ctx.RefreshShown();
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
