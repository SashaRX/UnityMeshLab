// UvTransferWorkflow.Panel.cs — the UV2 Transfer tab's sidebar, drawn through the shared layer (Editor/Ui,
// Documentation~/UI_GUIDELINES.md): two pages, Setup (the model, its LODs and the pipeline's stages) and Transfer
// (what each target LOD took, the quality report, Apply UV2). The pipeline's five stages are UiStageRow headers
// like Remesh & Bake's and Foliage Normals': number, state, title, what the stage holds, "(settings changed)"
// while its result is older than its settings, a switch for the Full Pipeline run. Every Repack setting stands
// under the Repack stage and nowhere else.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    public partial class UvTransferWorkflow
    {
        const string Fold = "Uv2Transfer.";
        const string NoModel = "Select a LODGroup or a mesh first.";

        static readonly GUIContent[] Pages =
        {
            new GUIContent("Setup", "The model, its LODs and the pipeline's stages with their settings."),
            new GUIContent("Transfer", "What each target LOD took from the source, the quality report and Apply UV2."),
        };

        static readonly string[] StageTitles = { "", "Analyze UV0", "Weld UV0", "Symmetry Split", "Repack (xatlas)", "Transfer to LODs" };

        static readonly string[] StageTooltips =
        {
            "",
            "Diagnose UV0 seams and count shells. Cheap; recommended to leave on.",
            "Merge false-seam vertices (UV0 verts that share a 3D edge + matching UV but were split). Instance-pair guard " +
            "blocks welds across mirror / N-fold shells. Required for clean shell extraction in Repack and Transfer.",
            "Split mirrored / overlapping UV0 shells in the source so each physical surface gets its own atlas tile. " +
            "Auto-tunes the separation threshold across a few values and picks the best.",
            "Pack source LOD UVs into a clean UV2 atlas using xatlas. Every Repack setting is here.",
            "Project source UV2 onto every included target LOD.",
        };

        // The stage a single-stage run (Repack only, Transfer only) works on; 0 while none runs.
        int soloStage;

        // What each stage's settings were when its result was made: a result older than its settings is out of date.
        readonly string[] stageSettingsAtRun = new string[kStageCount];

        public void OnDrawSidebar()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.FlexibleSpace();
                tab = (Tab)UiActions.Segments((int)tab, Pages);
                GUILayout.FlexibleSpace();
            }
            UiSection.Gap();
            if (tab == Tab.Transfer) DrawTransfer();
            else DrawSetup();
        }

        // ──────────────── Setup ────────────────

        void DrawSetup()
        {
            EditorGUI.BeginChangeCheck();
            var group = UiFields.Object("LODGroup",
                "The model's LODGroup: its source LOD gets the new UV2 atlas, the other LODs take it by Transfer.", ctx.LodGroup);
            if (EditorGUI.EndChangeCheck())
            {
                ctx.LodGroup = group;
                ctx.Refresh(ctx.LodGroup);
                OnRefresh();
            }

            if (ctx.LodGroup != null)
            {
                // A run reads the source LOD target by target: it holds still while one is in flight.
                using (new EditorGUI.DisabledScope(_pipelineInFlight))
                    ctx.SourceLodIndex = UiFields.IntSlider("Source LOD",
                        "The LOD whose UV0 is repacked into the new UV2 and transferred to the others.",
                        ctx.SourceLodIndex, 0, ctx.LodCount - 1);
                DrawSetupLods();
            }
            else if (ctx.StandaloneMesh) DrawWithoutLodGroupSetup();
            else { DrawMissingLodGroupSetup(); return; }

            if (selectedSidecarPath != null)
                UiStatus.Line(UiState.Ok, "UV2 applied: " + selectedResetLabel, selectedSidecarPath);

            if (ctx.MeshEntries.Any(e => e.wasWelded || e.repackedMesh != null || e.transferredMesh != null)
                && UiActions.Button("Reset All Working Copies",
                    "Drop every welded, repacked and transferred working mesh: the meshes go back to the model's own.",
                    UiRole.Danger, PipelineBusy))
                ResetWorkingCopies();

            DrawPipelineSection();

            // UV0 Analysis & Fix behind Show Debug UI; the sweep, the benchmark and the log filters are in Diagnostics.
            if (DebugUi.Enabled) DrawSetupDebugSection();
        }

        void DrawMissingLodGroupSetup()
        {
            var selected = Selection.activeGameObject;
            var siblings = LodGroupUtility.FindLodSiblings(selected);

            if (siblings != null && siblings.Count > 0)
                DrawDetectedLodGroupSetup(selected, siblings);
            else if (LodGroupUtility.HasAmbiguousLodChains(selected))
            {
                UiStatus.Message(UiState.Warning, "Multiple LOD chains detected. Select a mesh from the chain to create its " +
                    "LODGroup" + (SetupOtherModels(selected) == null ? ", or gather every chain into one LODGroup here by the _LOD{N} names." : "."));
                DrawAddLodGroupByNameButton(selected);
            }
            else if (selected != null && SetupSelectionHasRenderers(selected))
                DrawRendererLodGroupSetup(selected);
            else
                UiEmptyState.Draw("No model",
                    "Assign a LODGroup above, or select a model in the Hierarchy: a LODGroup, its LOD objects or meshes without LODs.");
        }

        void DrawDetectedLodGroupSetup(GameObject selected, List<(GameObject go, int lodIndex)> siblings)
        {
            RefreshSetupSelectionCache(selected, siblings);
            UiSection.Draw("LOD objects without a LODGroup", () =>
            {
                foreach (var (go, lodIndex, rendererCount, triangleCount) in cachedSetupDetectedLods)
                    UiStatus.Line(UiState.NotRun,
                        $"LOD{lodIndex}: {go.name}  ({rendererCount} renderer{(rendererCount != 1 ? "s" : "")}, {triangleCount:N0} tris)");
                if (!UiActions.Button("Add LOD Group", "Create a LODGroup from these LOD objects, to continue. With Undo.",
                        UiRole.Apply, PipelineBusy)) return;
                var lodGroup = LodGroupUtility.CreateLodGroupStatic(siblings);
                ctx.Refresh(lodGroup);
                OnRefresh();
                RequestRepaint?.Invoke();
                GUIUtility.ExitGUI();
            });
        }

        void DrawRendererLodGroupSetup(GameObject selected)
        {
            int meshes = SetupStandaloneSelection(selected).meshes;
            if (meshes < 0)
            {
                UiStatus.Line(UiState.Running, "Counting the meshes under '" + selected.name + "'…");
                return;
            }
            if (meshes == 0)
            {
                if (SetupOtherModels(selected) != null)
                {
                    // Every mesh below is inside a model's own LODGroup: a level or a set of models, never wrapped.
                    DrawAddLodGroupByNameButton(selected);
                    return;
                }
                UiStatus.Message(UiState.Warning, "No LOD siblings detected, but child renderers found. Add LOD Group gathers " +
                    "them into one LODGroup: names ending _LOD{N} go to LOD N, the rest to LOD0; LODGroups below are replaced.");
                DrawAddLodGroupByNameButton(selected);
                return;
            }
            // One block, two ways: a model without LODs needs no LODGroup, so that comes first.
            if (UiEmptyState.Draw("No LODGroup on '" + selected.name + "'",
                    "Its " + MeshCount(meshes) + " can take a new UV2 as they are, with nothing to transfer, " +
                    "or be gathered into a LODGroup to transfer to their LODs.",
                    "New UV2 Without LODGroup", TakeWithoutLodGroupTooltip(selected)))
                TakeWithoutLodGroup(selected);
            EditorGUILayout.Space(UiTheme.RowGap);
            DrawAddLodGroupByNameButton(selected);
        }

        void DrawAddLodGroupByNameButton(GameObject selected)
        {
            string models = SetupOtherModels(selected);
            if (models != null)
            {
                UiStatus.Message(UiState.Warning, models + ".");
                return;
            }
            if (!UiActions.Button("Add LOD Group",
                    "Gather the renderers into one LODGroup on '" + selected.name + "': names ending _LOD{N} go to LOD N, " +
                    "the rest to LOD0; LODGroups below are replaced. With Undo.", UiRole.Apply, PipelineBusy)) return;
            AddLodGroupByName(selected);
            GUIUtility.ExitGUI();
        }

        // ──────────────── Setup without a LODGroup ────────────────
        //
        // A model without LODs (an interior part, a prop): its meshes all count as LOD0 and the
        // pipeline builds one new UV2 for them. Analyze, Weld, Symmetry Split and Repack run as for
        // a LODGroup's source LOD; there is nothing to transfer, and Apply UV2 follows right here.

        const string StandaloneMeshesFold = "Uv2Transfer.WithoutLodGroup.Meshes";

        void DrawWithoutLodGroupSetup()
        {
            var selected = Selection.activeGameObject;
            var root = ctx.StandaloneRoot;
            int count = ctx.MeshEntries.Count;
            var first = ctx.MeshEntries[0].renderer;
            string model = "This mesh";
            if (root) model = "'" + root.name + "'";
            else if (first) model = "'" + first.name + "'";
            UiSection.Draw("Without LODGroup", () =>
            {
                bool takes = ctx.StandaloneTakesUv2;
                if (takes)
                    UiStatus.Line(UiState.Ok, model + ": " + MeshCount(count) + " as LOD0, a new UV2",
                        "Run Full Pipeline builds one new UV2 atlas for these meshes (one per mesh with Atlas per mesh): " +
                        "Analyze, Weld, Symmetry Split and Repack as for a LODGroup's source LOD. There are no LODs to transfer to; " +
                        "Apply UV2 writes the result.");
                else
                    UiStatus.Message(UiState.Warning, model + " takes no new UV2: a collision mesh, a renderer turned off " +
                        "or one inside a LODGroup is only shown. Select the model it belongs to.");

                DrawWithoutLodGroupOffers(selected, root, takes);

                // Several meshes are listed in the column at the right of the canvas.
                if (MeshParts(ctx.MeshEntries.Where(e => e.renderer != null && e.originalMesh != null)).Count > 1) return;
                if (!UiSection.Fold(StandaloneMeshesFold, "Meshes", count <= 8, count.ToString())) return;
                // A run switches meshes off for its length (a run over one mesh): the switches wait for it.
                using (new EditorGUI.DisabledScope(_pipelineInFlight))
                    foreach (var e in ctx.MeshEntries)
                        if (e.renderer != null && e.originalMesh != null) DrawSetupMeshRow(e);
            });
        }

        // What the selection offers beside the model shown: a LODGroup for LOD objects found next to it, or the
        // model a single shown mesh belongs to.
        void DrawWithoutLodGroupOffers(GameObject selected, GameObject root, bool takes)
        {
            var (siblings, meshes) = SetupStandaloneSelection(selected);
            if (takes && siblings != null && siblings.Count > 0)
            {
                UiStatus.Message(UiState.Warning, "LOD objects found next to it. Add a LODGroup to transfer the UV2 to them.");
                if (UiActions.Button("Add LOD Group",
                        "Create a LODGroup from the LOD objects found next to the selection; the pipeline then transfers the UV2 to them.",
                        UiRole.Apply, PipelineBusy))
                {
                    var lodGroup = LodGroupUtility.CreateLodGroupStatic(siblings);
                    ctx.Refresh(lodGroup);
                    OnRefresh();
                    RequestRepaint?.Invoke();
                    GUIUtility.ExitGUI();
                }
            }
            else if (!root && selected != null)
            {
                // One mesh shown: offer the model it belongs to, the selection's or its parent's meshes.
                var model = meshes > 1 ? selected : ParentOf(selected);
                int modelMeshes = model == selected ? meshes : SetupStandaloneParentMeshCount(model);
                if (modelMeshes > 1 && UiActions.Button("All " + modelMeshes + " Meshes Under '" + model.name + "'",
                        TakeWithoutLodGroupTooltip(model), blockedBy: PipelineBusy))
                    TakeWithoutLodGroup(model);
            }
        }

        // Read again for another selection or after the hierarchy changed (an instance dragged in, a group removed).
        string SetupOtherModels(GameObject selected)
        {
            WatchHierarchy();
            int selectionId = selected != null ? selected.GetInstanceID() : -1;
            if (selectionId != setupOtherModelsSelectionId || hierarchyStamp != setupOtherModelsStamp)
            {
                setupOtherModelsSelectionId = selectionId;
                setupOtherModelsStamp = hierarchyStamp;
                setupOtherModels = LodHierarchy.OtherModelsBelow(selected);
            }
            return setupOtherModels;
        }

        // Hierarchy changes since the domain loaded: one hook for every instance of the tab.
        static bool watchingHierarchy;
        static int hierarchyStamp;

        static void WatchHierarchy()
        {
            if (watchingHierarchy) return;
            EditorApplication.hierarchyChanged += OnHierarchyChangedForSetup;
            watchingHierarchy = true;
        }

        static void OnHierarchyChangedForSetup() => hierarchyStamp++;

        static GameObject ParentOf(GameObject go) => go.transform.parent ? go.transform.parent.gameObject : null;

        static string MeshCount(int meshes) => meshes + " mesh" + (meshes == 1 ? "" : "es");

        static string TakeWithoutLodGroupTooltip(GameObject selected) =>
            "Take every active mesh under '" + selected.name + "' outside a LODGroup, collision meshes left out, " +
            "as one model without LODs: the pipeline builds a new UV2 for them and transfers nothing.";

        void TakeWithoutLodGroup(GameObject selected)
        {
            ctx.RefreshStandaloneHierarchy(selected);
            UvtLog.Info($"[Setup] '{selected.name}' without a LODGroup: {MeshCount(ctx.MeshEntries.Count)} take a new UV2.");
            OnRefresh();
            RequestRepaint?.Invoke();
            GUIUtility.ExitGUI();
        }

        /// <summary>
        /// The LOD objects next to the selection and how many meshes a model without a LODGroup
        /// would take from it: read once per selection, not on every repaint.
        /// </summary>
        (List<(GameObject go, int lodIndex)> siblings, int meshes) SetupStandaloneSelection(GameObject selected)
        {
            int selectionId = selected != null ? selected.GetInstanceID() : -1;
            if (selectionId != setupStandaloneSelectionId)
            {
                setupStandaloneSelectionId = selectionId;
                setupStandaloneSiblings = selected != null ? LodGroupUtility.FindLodSiblings(selected) : null;
            }
            // Counted a few objects a tick (a level's root took 110–270 ms of a frame): -1 meanwhile.
            return (setupStandaloneSiblings, StandaloneRendererCount.Of(selected, RepaintAfterCount));
        }

        // The meshes under the selection's parent; -1 while counted.
        int SetupStandaloneParentMeshCount(GameObject parent) => StandaloneRendererCount.Of(parent, RepaintAfterCount);

        void RepaintAfterCount() => RequestRepaint?.Invoke();

        void AddLodGroupByName(GameObject selected)
        {
            string models = LodHierarchy.OtherModelsBelow(selected);
            if (models != null)
            {
                UvtLog.Warn("[Setup] No LODGroup made: " + models + ".");
                return;
            }
            var lodGroup = LodHierarchy.CreateByName(selected, out int levels, out int removed);
            if (lodGroup == null) return;
            UvtLog.Info($"[Setup] Created LODGroup on '{selected.name}': {levels} LOD level(s) by name" +
                (removed > 0 ? $", {removed} LODGroup(s) below replaced." : "."));
            ctx.Refresh(lodGroup);
            OnRefresh();
            RequestRepaint?.Invoke();
        }

        void DrawSetupLods()
        {
            for (int li = 0; li < ctx.LodCount; li++)
            {
                var ee = ctx.MeshEntries.Where(e => e.lodIndex == li).ToList();
                if (ee.Count == 0) continue;
                bool src = li == ctx.SourceLodIndex;
                int included = ee.Count(e => e.include);
                string summary = included == ee.Count ? MeshCount(ee.Count) : included + " of " + MeshCount(ee.Count);
                if (!UiSection.Fold(Fold + "Lod" + li, "LOD " + li + (src ? " (source)" : " (target)"), false, summary)) continue;
                if (ee.Count > 1) DrawLodIncludeRow(li, ee);
                using (new EditorGUI.DisabledScope(_pipelineInFlight))
                    foreach (var e in ee) DrawSetupMeshRow(e);
            }
        }

        static void DrawSetupMeshRow(MeshEntry e)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                e.include = EditorGUILayout.Toggle(GUIContent.none, e.include, GUILayout.Width(UiTheme.CheckWidth));
                var m = e.originalMesh;
                string counts = "V:" + m.vertexCount + " T:" + MeshHygieneUtility.GetTriangleCount(m);
                GUILayout.Label(new GUIContent(SetupMeshBadge(e) + e.renderer.name, e.renderer.name + "\n" + counts +
                    "\n[R] repacked, [T] transferred, [W] welded, [UV2] has a UV2 of its own"), EditorStyles.miniLabel, GUILayout.MinWidth(UiTheme.FieldMinWidth));
                GUILayout.Label(counts, EditorStyles.miniLabel, GUILayout.Width(UiTheme.RowLabelWidth));
            }
        }

        static string SetupMeshBadge(MeshEntry entry)
        {
            if (entry.repackedMesh != null) return "[R] ";
            if (entry.transferredMesh != null) return "[T] ";
            if (entry.wasWelded) return "[W] ";
            return entry.hasExistingUv2 ? "[UV2] " : "";
        }

        // A button's stage that edits the working meshes: the inputs, when they still need preparing, are reimported
        // first as a job, never in the click.
        void RunAfterPreparedInputs(Action action, string label)
            => FireAndForget(async () => { await PrepareTransferInputsAsync(); action(); }, label);

        // UV0 Analysis & Fix: a diagnostic that edits this tab's working meshes, so it stays here, behind Show Debug UI.
        void DrawSetupDebugSection()
        {
            UiSection.Gap();
            DebugUi.Banner();
            if (!UiSection.Fold(Fold + "Uv0Analysis", "UV0 Analysis & Fix", false)) return;
            if (UiActions.Button("Analyze UV0", "Count the shells and false seams of every included mesh's UV0.",
                    UiRole.Check, PipelineBusy))
                RunAfterPreparedInputs(ExecAnalyzeUv0, "Analyze UV0");
            if (!uv0Analyzed) return;
            bool anyIssues = DrawUv0Reports();
            bool hasTargetLods = ctx.MeshEntries.Any(e => e.include && e.lodIndex != ctx.SourceLodIndex);
            if ((anyIssues || hasTargetLods) && !uv0Welded)
            {
                if (UiActions.Button("Weld (false seams + source-guided)", "Weld the false seams found, guided by the source LOD.",
                        UiRole.Overwrite, PipelineBusy))
                    RunAfterPreparedInputs(() => ExecWeldUv0(runMeshoptFirst: stageWeldRunMeshopt), "Weld UV0");
            }
            else if (uv0Welded) UiStatus.Line(UiState.Ok, "UV0 welded");
        }

        bool DrawUv0Reports()
        {
            bool anyIssues = false;
            foreach (var r in uv0Reports.Values)
            {
                bool seams = r.falseSeamPairs > 0;
                anyIssues |= seams;
                string text = r.meshName + ": " + r.totalShells + " shells";
                if (seams) text += ", " + r.falseSeamPairs + " false seams";
                UiStatus.Line(r.HasIssues ? UiState.Warning : UiState.Ok, r.HasIssues ? text : text + ", no issues");
            }
            return anyIssues;
        }

        // ──────────────── Pipeline (Setup page) ────────────────
        //
        // The five stages as UiStageRow headers: the switch puts a stage in Run Full Pipeline, the stage's settings
        // follow its header while it is on. Run Full Pipeline drives every stage on, in order.

        void DrawPipelineSection()
        {
            // The stages without folds: a stage switched on shows its settings at once (Sasha: folds only added clicks).
            UiSection.Gap();
            UiStageRow.Switch(Stage(1), ref stageRunAnalyzeUv0);

            if (UiStageRow.Switch(Stage(2), ref stageRunWeldUv0))
                using (new EditorGUI.DisabledScope(_pipelineInFlight))
                    stageWeldRunMeshopt = UiFields.Check("Pre-optimize order",
                    "Order triangles for GPU cache/overdraw locality while preserving vertex identity, UV streams and chart seams. " +
                    "The UV-aware edge weld follows this step.", stageWeldRunMeshopt);

            bool runSym = !skipSymmetrySplitStep;
            if (UiStageRow.Switch(Stage(3), ref runSym)) DrawSymmetryStageSettings();
            skipSymmetrySplitStep = !runSym;

            // Repack only stays at hand with the stage switched off for the full run: the switch is not the action.
            if (UiStageRow.Switch(Stage(4), ref stageRunRepack)) DrawRepackStage();
            else DrawRepackOnlyAction();

            if (WithoutLodGroup)
            {
                // Repack makes the new UV2 here: without it the run ends with nothing to apply.
                if (!stageRunRepack)
                    UiStatus.Message(UiState.Warning, "Repack is off: without a LODGroup the pipeline then builds no new UV2.");
                // The step stays in the list, marked as not needed, so the order reads the same.
                UiStatus.Line(UiState.Skipped, "5  Transfer to LODs: no LODGroup, nothing to transfer",
                    "A model without a LODGroup has only LOD0: its new UV2 is the result of Repack.");
            }
            else if (UiStageRow.Switch(Stage(5), ref stageRunTransfer)) DrawTransferStage();

            UiSection.Gap();
            // With some meshes unticked in the list the run takes only the ticked ones; the others keep their UV2.
            // Two runs: Run Full Pipeline over the ticked meshes (every mesh when all are ticked), and beside it,
            // for a model of several meshes, Run Selected Only over the mesh picked in the list, isolated. The second
            // is always drawn (off until a mesh is picked) so nothing moves when a row is clicked.
            var tickedOnly = TickedOnly;
            int partCount = panelParts?.Count ?? MeshParts(ctx.MeshEntries).Count;
            string atlasWords = ctx.RepackPerMesh ? "Each mesh run gets an atlas of its own (Atlas per mesh)."
                : "The meshes run share one new atlas of their own; run every mesh for one atlas over the whole model.";
            string runLabel = tickedOnly == null ? "Run Full Pipeline" : "Run Full Pipeline  (" + tickedOnly.Count + " / " + partCount + ")";
            string runTooltip = tickedOnly == null
                ? "Run every stage switched on, in order: Analyze, Weld, Symmetry Split, Repack, Transfer, for every mesh."
                : "Run every stage switched on for the meshes ticked in the list at the right (" + Names(tickedOnly) + "), each with "
                    + "its LODs. The unticked meshes keep the UV2 they have, except copies of a ticked mesh (same FBX file, name and "
                    + "content), which take its result. " + atlasWords;
            string runBlocked = RunBlockedBy ?? (tickedOnly != null && tickedOnly.Count == 0
                ? "No mesh is ticked in the list at the right. Tick the meshes to run, or All." : null)
                ?? NoSourceTicked(tickedOnly);
            if (UiActions.Primary(runLabel, runTooltip, runBlocked))
                FireAndForget(ExecRunPipelineAsync, runLabel.Trim());

            if (partCount > 1)
            {
                var selectedKeys = selectedOnly;
                string selLabel = selectedKeys == null ? "Run Selected Only"
                    : "Run Selected Only  (" + (selectedKeys.Count == 1 ? selectedKeys[0] : selectedKeys.Count + " / " + partCount) + ")";
                string selTooltip = "Run every stage switched on for the mesh picked in the Meshes list only (click its name; or the "
                    + "model's meshes selected in the Hierarchy), with its LODs: an isolated run. The other meshes keep the UV2 they "
                    + "have, except copies of it (same FBX file, name and content) and their LODs, which take its result. " + atlasWords;
                string selBlocked = RunBlockedBy ?? (selectedKeys == null
                    ? "No mesh is picked: click a mesh's name in the Meshes list at the right (it must be ticked)." : null)
                    ?? NoSourceTicked(selectedKeys);
                if (UiActions.Button(selLabel, selTooltip, UiRole.Primary, selBlocked))
                    FireAndForget(ExecRunSelectedAsync, selLabel.Trim());
            }
            if (partialRunRefused != null) UiStatus.Message(UiState.Warning, partialRunRefused);

            if (!WithoutLodGroup)
            {
                UiSection.Gap();
                if (UiSection.Fold(Fold + "ReverseUv", "Reverse UV: coarse → fine (experimental)", false))
                    DrawReverseTransferActions();
            }
            // Without a LODGroup the result is final after Repack: apply it from Setup.
            if (WithoutLodGroup && CanApplyUv2(ctx.HasRepack, ctx.HasTransfer)) DrawApplyUv2Actions();
        }

        static string Names(List<string> keys) => string.Join(", ", keys.Take(5)) + (keys.Count > 5 ? ", …" : "");

        // Why a run over keys has nothing to pack: none of their source-LOD meshes is ticked. Null when it has.
        string NoSourceTicked(List<string> keys)
        {
            if (keys == null || keys.Count == 0) return null;
            if (ctx.MeshEntries.Any(e => e != null && e.include && e.lodIndex == ctx.SourceLodIndex && keys.Contains(PartKey(e)))) return null;
            return "No LOD" + ctx.SourceLodIndex + " (source) mesh of " + Names(keys) + " is ticked: there is nothing to pack. "
                + "Tick its LOD" + ctx.SourceLodIndex + " in the list at the right.";
        }

        string RunBlockedBy => PipelineBusy ?? (HasModel ? null : NoModel);

        UiStage Stage(int n)
        {
            var row = new UiStage { Number = n, Title = StageTitles[n], Tooltip = StageTooltips[n], Summary = StageSummary(n) };
            var outcome = stageOutcome[n];
            if (outcome == StageStatus.Running || _pipelineInFlight && soloStage == n)
            {
                row.State = UiState.Running;
                row.Progress = UvProgress.IsActive ? UvProgress.Current.fraction : -1f;
                return row;
            }
            row.State = outcome switch
            {
                StageStatus.Success => UiState.Ok,
                StageStatus.Failed => UiState.Error,
                StageStatus.Skipped => UiState.Skipped,
                _ => StageHolds(n) ? UiState.Ok : UiState.NotRun,
            };
            if (row.State == UiState.Ok && stageSettingsAtRun[n] != null && stageSettingsAtRun[n] != StageSettings(n))
                row.State = UiState.Stale;
            // Transfer alone takes the atlas as it is: an out-of-date atlas leaves the Transfer made from it out of date.
            if (n == 5 && row.State == UiState.Ok && Stage(4).State == UiState.Stale)
                row.State = UiState.Stale;
            return row;
        }

        // A stage run on its own (Repack only, Transfer only, the debug Analyze / Weld) holds a result the
        // Full Pipeline's outcome does not record.
        bool StageHolds(int n) => n switch
        {
            1 => uv0Analyzed,
            2 => uv0Welded,
            4 => HasModel && HasForwardSourceAtlas(),
            5 => ctx.HasTransfer,
            _ => false,
        };

        string StageSummary(int n)
        {
            switch (n)
            {
                case 1:
                    if (!uv0Analyzed) return null;
                    int shells = uv0Reports.Values.Sum(r => r.totalShells);
                    int seams = uv0Reports.Values.Sum(r => r.falseSeamPairs);
                    return shells + " shells" + (seams > 0 ? ", " + seams + " false seams" : "");
                case 3:
                    return lastSymmetrySplitLods.Count > 0
                        ? "split on LOD " + string.Join(", ", lastSymmetrySplitLods.OrderBy(l => l)) : null;
                case 4:
                    return ctx.RepackResolutionMode == ResolutionMode.Manual
                        ? Mathf.Max(1, ctx.AtlasResolution) + " px"
                        : ctx.LightmapDensity.ToString("0.#", CultureInfo.InvariantCulture) + " tex/m";
                case 5:
                    var totals = GetTransferTotals(ctx.MeshEntries.Where(e => e.lodIndex != ctx.SourceLodIndex));
                    return totals.vertices > 0 ? (totals.transferred * 100f / totals.vertices).ToString("F0", CultureInfo.InvariantCulture) + "% verts" : null;
            }
            return null;
        }

        // A stage's settings as one string, compared with the string taken when its result was made. Transfer takes
        // Repack's atlas, so its result is out of date with Repack's settings too.
        string StageSettings(int n)
        {
            var c = CultureInfo.InvariantCulture;
            switch (n)
            {
                case 2: return stageWeldRunMeshopt.ToString();
                case 3: return SymmetrySplitMode + "|" + splitTargetsInSymmetryStep;
                case 4:
                    return string.Join("|", ctx.SourceLodIndex, SourceMeshesKey(), ctx.RepackResolutionMode, ctx.AtlasResolution, ctx.LightmapDensity.ToString(c),
                        ctx.ShellPaddingPx, ctx.BorderPaddingPx, ctx.RepackPerMesh, ctx.CutNarrowUvJunctions, ctx.UnfoldMirroredUvShells,
                        ctx.SewCutUvShells, ctx.CorrectSourceTextureAspect, ctx.NormalizeTexelDensity, ctx.ReparameterizeStretchedShells,
                        ctx.StretchThreshold.ToString(c), ctx.ArapIterations, ctx.TargetUvCoverage.ToString(c), ctx.XatlasBruteForce,
                        ctx.XatlasRotateCharts, ctx.XatlasRotateChartsToAxis, ctx.InternalOversample, ctx.XatlasMaxChartSize,
                        ctx.XatlasBilinear, ctx.XatlasBlockAlign, ctx.XatlasBlockSize, ctx.PostPackDensityCorrection,
                        ctx.XatlasTexelsPerUnit.ToString(c));
                case 5:
                    return string.Join("|", ctx.LodsShareLod0Lightmap, ctx.SourceLodIndex, TargetMeshesKey(),
                        TransferBoundaryToleranceTexels.ToString(c), StageSettings(4));
            }
            return null;
        }

        // The source LOD's meshes in the pack: a mesh included after the Repack has no atlas yet.
        string SourceMeshesKey() => IncludedMeshesKey(e => e.lodIndex == ctx.SourceLodIndex);

        // The target LODs' meshes: one included after the Transfer has no UV2 from it yet.
        string TargetMeshesKey() => IncludedMeshesKey(e => e.lodIndex != ctx.SourceLodIndex);

        // The meshes the user included, a copy of one FBX mesh that a full run sets aside counted as included.
        string IncludedMeshesKey(Func<MeshEntry, bool> where) => string.Join(",", ctx.MeshEntries
            .Where(e => (e.include || setAsideCopies != null && setAsideCopies.Contains(e)) && where(e))
            .Select(e => e.renderer ? e.renderer.GetInstanceID() : 0));

        HashSet<MeshEntry> setAsideCopies;

        void DrawSymmetryStageSettings()
        {
            // A run in flight reads a stage's settings as it reaches the stage: they hold still until it is over.
            using var running = new EditorGUI.DisabledScope(_pipelineInFlight);
            SymmetrySplitMode = UiFields.Choice("Threshold mode",
                "Strategy for picking the SymSplit separation threshold. Legacy Fixed uses 0.10; Adaptive picks per-shell from area.",
                SymmetrySplitMode);
            SymmetrySplitShells.CurrentThresholdMode = SymmetrySplitMode;
            // Advanced / debug-only toggle — hidden from production UI.
            if (DebugUi.Enabled)
                splitTargetsInSymmetryStep = UiFields.Check("Split other LODs",
                    "Debug. Off: only the source LOD's mirrored shells are split; the other LODs take their UV2 from it in Transfer. " +
                    "On: the split is also run on every included LOD's own mesh. Coordinated across LODs so each surface keeps its identity.",
                    splitTargetsInSymmetryStep);
        }

        void DrawTransferStage()
        {
            bool hasTargets = HasIncludedTransferTargets(ctx.MeshEntries, ctx.SourceLodIndex);
            // A run in flight reads the switch: it holds still until the run is over.
            using (new EditorGUI.DisabledScope(_pipelineInFlight))
                DrawShareLightmapSwitch();
            // Why Transfer cannot run is the button's tooltip, never a line of its own: the column keeps its height
            // whatever is ticked (Sasha: a line that comes and goes makes the panel jump).
            string blocked = PipelineBusy;
            if (blocked == null && !hasTargets) blocked = "No target LOD is included: tick a mesh of another LOD (the meshes at the right of the canvas).";
            else if (blocked == null && !HasTransferSource()) blocked = "Run Repack on the source LOD first, or give it a UV2 of its own.";
            if (UiStageRow.Action("Transfer only", "Re-run Transfer against the source UV2: the repacked atlas, else the source LOD's own UV2.",
                    Stage(5), blocked))
                RunStage(5, ExecTransferAllAsync, "Run Transfer only");
        }

        void DrawShareLightmapSwitch()
        {
            EditorGUI.BeginChangeCheck();
            bool share = UiFields.Check("One lightmap for LODs",
                "On: the model is baked once, for LOD0, and every other LOD reads that same lightmap, so its UV2 must lie over " +
                "LOD0's (one atlas and scale/offset for the LODGroup, as Bakery's shared LOD UVs). Off: each LOD is baked into a lightmap of its own. " +
                "A target shell collapsed to a point or a line (a rejected shell stays at 0,0) would read one texel; " +
                "its faces take the UV2 of the source LOD's surface under them instead (LOD0 unless Source LOD is set to another), overlapping other faces there. " +
                "Reverse UV: an island of a coarser LOD that continues on no LOD0 face takes the UV2 of the LOD0 surface under it, and no atlas space. " +
                "Leave off when each LOD bakes into a lightmap of its own. Saved in the sidecar.",
                ctx.LodsShareLod0Lightmap);
            if (EditorGUI.EndChangeCheck())
            {
                ctx.LodsShareLod0Lightmap = share;
                // A refresh of the same model before the next save must not restore the stored value.
                lodsShareLod0LightmapChanged = true;
            }
        }

        void RunStage(int n, Func<System.Threading.Tasks.Task> run, string label)
        {
            if (_pipelineInFlight) return;
            soloStage = n;
            FireAndForget(() => RunStageRecorded(n, run), label);
            if (!_pipelineInFlight) soloStage = 0;
        }

        /// <summary>
        /// A stage run on its own records its outcome as the Full Pipeline does: Running meanwhile,
        /// Failed on an error, OK only when it left a result, and only then are its settings the ones
        /// its result was made with. A cancel or a failure drops the earlier result, so it never stays OK.
        /// </summary>
        async System.Threading.Tasks.Task RunStageRecorded(int n, Func<System.Threading.Tasks.Task> run)
        {
            string settings = StageSettings(n);
            SetStageOutcome(n, StageStatus.Running);
            try
            {
                await run();
            }
            catch
            {
                SetStageOutcome(n, StageStatus.Failed);
                throw;
            }
            finally
            {
                // A Repack, done or not, has dropped the atlas the earlier Transfer was made from.
                if (n == 4) ForgetTransferOutcome();
            }
            // No result without an error is a cancel: the row says what is held now, nothing.
            bool holds = StageHolds(n);
            SetStageOutcome(n, holds ? StageStatus.Success : StageStatus.Idle);
            if (holds) stageSettingsAtRun[n] = settings;
        }

        void SetStageOutcome(int n, StageStatus status) => stageOutcome[n] = status;

        /// <summary>The working copies are gone: no stage holds a result, whatever it did before.</summary>
        void ForgetStageOutcomes()
        {
            for (int i = 0; i < stageOutcome.Length; i++) stageOutcome[i] = StageStatus.Idle;
            System.Array.Clear(stageSettingsAtRun, 0, stageSettingsAtRun.Length);
        }

        /// <summary>
        /// A new atlas leaves a Transfer made from the old one behind: held, it is out of date
        /// (a fingerprint no settings match), else not run.
        /// </summary>
        void ForgetTransferOutcome()
        {
            stageOutcome[5] = StageStatus.Idle;
            stageSettingsAtRun[5] = string.Empty;
        }

        // ──────────────── Repack: every setting, in one place ────────────────

        // Atlas per mesh stands over the meshes' list at the right of the canvas (UvTransferWorkflow.MeshParts.cs).

        void DrawRepackStage()
        {
            // Per-mesh repack reads these group by group: they hold still while a run is in flight.
            using (new EditorGUI.DisabledScope(_pipelineInFlight))
                DrawRepackSettings();
            DrawRepackOnlyAction();
            if (HasForwardSourceAtlas())
                UiStatus.Line(UiState.Ok, WithoutLodGroup ? "Repacked: preview UV1, then Apply UV2" : "Repacked: preview UV1, then Transfer",
                    WithoutLodGroup ? "Without a LODGroup there is nothing to transfer: the repacked UV2 is the result." : null);
        }

        void DrawRepackSettings()
        {
            DrawRepackResolutionControls();
            if (UiSection.Fold(Fold + "Repack.Quality", "Pack quality", false, QualitySummary())) DrawRepackQualityControls();
            if (UiSection.Fold(Fold + "Repack.Islands", "Islands & density", false)) DrawRepackDensityControls();
            if (UiSection.Fold(Fold + "Repack.Compression", "Compression", false,
                    ctx.XatlasBlockAlign ? ctx.XatlasBlockSize + "×" + ctx.XatlasBlockSize + " blocks" : null))
                DrawRepackCompressionControls();
            if (DebugUi.Enabled && UiSection.Fold(Fold + "Repack.Advanced", "Advanced (debug)", false)) DrawRepackAdvancedControls();
        }

        void DrawRepackOnlyAction()
        {
            // Copies of one FBX mesh are packed once, as in the full pipeline.
            if (UiStageRow.Action("Repack only", "Skip Analyze / Weld / Symmetry Split and run only Repack on the source LOD.",
                    Stage(4), RunBlockedBy))
                RunStage(4, ExecRepackOnlyAsync, "Run Repack only");
        }

        string QualitySummary()
        {
            int oversample = Mathf.Max(1, ctx.InternalOversample);
            string packer = ctx.XatlasBruteForce && IsBruteForcePackAvailable(ctx.InternalOversample) ? "brute force" : "heuristic";
            return oversample > 1 ? packer + ", " + oversample + "× oversample" : packer;
        }

        void DrawRepackResolutionControls()
        {
            int modeIdx = ctx.RepackResolutionMode == ResolutionMode.AutoFromTexelDensity ? 1 : 0;
            modeIdx = UiFields.Popup("Mode",
                "Manual: pick atlas resolution (power of two), tool shows effective density.\n" +
                "Auto from texel density: pick target texels/m, tool sizes atlas from total 3D area " +
                "rounded up to next power of two, clamped to [64, 4096].",
                modeIdx, new[] { "Manual", "Auto from density" });
            ctx.RepackResolutionMode = modeIdx == 1 ? ResolutionMode.AutoFromTexelDensity : ResolutionMode.Manual;

            double total3DArea = GetSourceAreaPreview();
            if (ctx.RepackResolutionMode == ResolutionMode.Manual)
            {
                ctx.AtlasResolution = UiFields.Int("Resolution (px)",
                    "Atlas resolution in pixels. Power-of-two values recommended (64..4096).", ctx.AtlasResolution);
                int resForDisplay = Mathf.Max(1, ctx.AtlasResolution);
                double effDensity = total3DArea > 0.0
                    ? resForDisplay / Math.Sqrt(total3DArea / Mathf.Max(0.0001f, ctx.TargetUvCoverage))
                    : 0.0;
                UiStatus.Note($"area {total3DArea:F2} m² · effective ≈ {effDensity:F1} tex/m");
            }
            else
            {
                ctx.LightmapDensity = UiFields.Slider("Texels per meter",
                    "Target density. Atlas size = ceil_pow2(sqrt(area × density² / coverage)); when the charts " +
                    "and the shell padding overflow it, Repack packs them at this density instead and takes the " +
                    "power of two their atlas needs. Typical: 5–20 for props, 1–5 for large environment pieces.",
                    ctx.LightmapDensity, 0.5f, 100f);
                uint autoRes = MeshAreaHelper.ComputeAutoResolution(total3DArea, ctx.LightmapDensity, ctx.TargetUvCoverage);
                UiStatus.Note($"area {total3DArea:F2} m² · at least {autoRes} px");
            }

            ctx.ShellPaddingPx = UiFields.IntSlider("Shell padding (px)",
                "Inter-shell padding in atlas pixels. Prevents bleed between neighbours.", ctx.ShellPaddingPx, 0, 16);
            ctx.BorderPaddingPx = UiFields.IntSlider("Border padding (px)", "Atlas-edge padding in pixels.", ctx.BorderPaddingPx, 0, 16);
        }

        void DrawRepackQualityControls()
        {
            bool bruteForceAvailable = IsBruteForcePackAvailable(ctx.InternalOversample);
            using (new EditorGUI.DisabledScope(!bruteForceAvailable))
                ctx.XatlasBruteForce = UiFields.Check("Brute force pack",
                    "Run xatlas's exhaustive packer (slower, tighter atlas). Only active when Internal oversample is 1×; " +
                    "2×+ forces the heuristic packer." + (bruteForceAvailable ? "" : "\nNow: heuristic packer forced by oversample > 1."),
                    ctx.XatlasBruteForce);

            ctx.XatlasRotateCharts = UiFields.Check("Rotate charts", "xatlas may rotate charts to fit better (recommended).",
                ctx.XatlasRotateCharts);
            using (new EditorGUI.DisabledScope(!ctx.XatlasRotateCharts))
                ctx.XatlasRotateChartsToAxis = UiFields.Check("Align charts to axis",
                    "Rotate each chart toward its compact bounding-box axes before packing. " +
                    "With this off, Rotate charts still permits quarter-turn placement.", ctx.XatlasRotateChartsToAxis);

            int[] osValues = { 1, 2, 4, 8, 16 };
            string[] osLabels = { "1× (off)", "2×", "4×", "8×", "16×" };
            int osIdx = Math.Max(0, Array.IndexOf(osValues, Mathf.Max(1, ctx.InternalOversample)));
            osIdx = UiFields.Popup("Internal oversample",
                "Internal atlas = user resolution × this factor. Mitigates xatlas's per-chart ceil(extents) stretch that breaks " +
                "uniform density for sub-pixel shells. The pack budget may reduce this factor while retaining the requested resolution. " +
                "4× cuts density spread from ~14× down to ~2×. 2×+ forces heuristic packer.",
                osIdx, osLabels);
            ctx.InternalOversample = osValues[Mathf.Clamp(osIdx, 0, osValues.Length - 1)];

            ctx.XatlasMaxChartSize = Mathf.Max(0, UiFields.Int("Max chart size (px)",
                "Hard cap on individual chart dimension. 0 = unbounded — one huge chart could force atlas growth past requested " +
                "resolution. Cap to atlas resolution or smaller.", ctx.XatlasMaxChartSize));
        }

        void DrawRepackDensityControls()
        {
            ctx.CutNarrowUvJunctions = UiFields.Check("Cut narrow junctions",
                "Experimental. Separate U/T/F/E/H/O/X/C branches and frame corners along paths of existing mesh edges before Repack " +
                "or Reverse UV preparation. Requires a compactness improvement. With mirrored halves unfolded or cut pieces sewn, " +
                "the cuts are made in the joined islands. Source UV0 and geometry are preserved.", ctx.CutNarrowUvJunctions);
            ctx.UnfoldMirroredUvShells = UiFields.Check("Unfold mirrored halves",
                "Experimental. Two shells mirrored in UV0 that meet along an edge of the model in one plane (a table top mirrored down " +
                "its middle) are packed as one island: one half is turned over across the shared edge and laid against the other, so " +
                "the lightmap has no seam and no padding there. The mesh's vertices on the mirror line stay as they are unless they are " +
                "the same on both sides. A shell folded over itself (both halves on the vertices of the mirror line) is unfolded the " +
                "same way, with or without Symmetry Split. Nothing is joined where the unfolded half would overlap. Source UV0 is preserved.",
                ctx.UnfoldMirroredUvShells);
            ctx.SewCutUvShells = UiFields.Check("Sew cut pieces",
                "Experimental. A flat surface cut into pieces so each fits the texture atlas (no tiling) is packed as one island: " +
                "pieces that share an edge of the model in one plane but lie elsewhere in UV0 are laid side by side, so the lightmap " +
                "has no seam at the cuts. A piece at another UV0 density is made larger or smaller to its neighbour's, up to twice; " +
                "nothing is joined where it would overlap. Source UV0 and the mesh's vertices are preserved.", ctx.SewCutUvShells);
            ctx.CorrectSourceTextureAspect = UiFields.Check("Correct texture aspect",
                "Use source texture width/height and material tiling before packing UV2 into a square lightmap. Source UV0 is preserved.",
                ctx.CorrectSourceTextureAspect);
            ctx.NormalizeTexelDensity = UiFields.Check("Normalize texel density",
                "Per-shell UV0 rescale so UV-area is proportional to 3D surface area. " +
                "Produces uniform texels-per-world-unit in the baked lightmap.", ctx.NormalizeTexelDensity);
            using (new EditorGUI.DisabledScope(!ctx.NormalizeTexelDensity))
            {
                ctx.ReparameterizeStretchedShells = UiFields.Check("Fix stretched (ARAP)",
                    "Auto-fix stretched shells: test ARAP when mean Sander L² exceeds the threshold or local triangle anisotropy " +
                    "exceeds 1.25. Keep candidates only when they improve quality without adding collapsed faces or overlaps.",
                    ctx.ReparameterizeStretchedShells);
                using (new EditorGUI.DisabledScope(!ctx.ReparameterizeStretchedShells))
                {
                    ctx.StretchThreshold = UiFields.Slider("L² stretch threshold",
                        "1.0 = isometric, 1.5 = typical unwrap (default), 2.0 = noticeable, 3.0+ = severe.", ctx.StretchThreshold, 1.0f, 3.0f);
                    ctx.ArapIterations = UiFields.IntSlider("ARAP iterations",
                        "Local-global iteration count. 50 default; 100–200 for highly twisted strips.", ctx.ArapIterations, 10, 200);
                }
                ctx.TargetUvCoverage = UiFields.Slider("UV coverage budget",
                    "Fraction of [0,1]² normalized UVs sum to. Lower → safer fit, smaller charts; " +
                    "higher → tighter pack but risk of overflow + downscale.", ctx.TargetUvCoverage, 0.3f, 0.95f);
            }
        }

        void DrawRepackCompressionControls()
        {
            ctx.XatlasBilinear = UiFields.Check("Bilinear-safe padding",
                "Pad each chart by 1 extra texel so bilinear sampling doesn't leak neighbours. Default ON for lightmap use.",
                ctx.XatlasBilinear);
            ctx.XatlasBlockAlign = UiFields.Check("Block-align",
                "Snap chart placement to compression blocks (BC/DXT 4×4, ASTC). Required for compressed lightmaps to avoid colour " +
                "bleed across block boundaries. Costs ~3-8% packing.", ctx.XatlasBlockAlign);
            using (new EditorGUI.DisabledScope(!ctx.XatlasBlockAlign))
            {
                int[] blockSizes = { 4, 5, 6, 8, 10, 12 };
                string[] blockLabels = { "4×4 (BC/ETC/DXT)", "5×5 (ASTC)", "6×6 (ASTC)", "8×8 (ASTC)", "10×10 (ASTC)", "12×12 (ASTC)" };
                int currentIdx = Math.Max(0, Array.IndexOf(blockSizes, ctx.XatlasBlockSize));
                int newIdx = UiFields.Popup("Block size", "Compression block size. 4×4 covers BC1/BC3/BC5/BC7/ETC2/DXT*.",
                    currentIdx, blockLabels);
                ctx.XatlasBlockSize = blockSizes[Mathf.Clamp(newIdx, 0, blockSizes.Length - 1)];
            }
        }

        void DrawRepackAdvancedControls()
        {
            ctx.PostPackDensityCorrection = UiFields.Check("Post-pack density fix",
                "Experimental post-pack density correction: after pack, shrink over-dense shells toward the median around each " +
                "packed chart's UV2 centroid. Each chart stays inside its packed bounds. Shrink-only; leaves gaps.",
                ctx.PostPackDensityCorrection);
            ctx.XatlasTexelsPerUnit = Mathf.Max(0f, UiFields.Float("Texels per UV unit",
                "Override xatlas's auto-derived texel density. 0 = auto-derive from atlas resolution. " +
                "Manual value pins a fixed texels-per-UV-unit for cross-lightmap density parity.", ctx.XatlasTexelsPerUnit));
        }

        // ──────────────── Reverse UV (experimental) ────────────────

        void DrawReverseTransferActions()
        {
            UiStatus.Note("Freeze ordinary Transfer, cut the coarsest foundation, then match whole islands towards LOD0. " +
                "Repack the completed groups together.");
            // A run in flight reads these: they hold still until it is over.
            using (new EditorGUI.DisabledScope(PipelineBusy != null))
                DrawReverseTransferSettings();
            bool twoLods = ctx.LodGroup && ctx.MeshEntries.Where(e => e.include).Select(e => e.lodIndex).Distinct().Count() >= 2;
            if (UiActions.Button("Run Reverse UV", "Match whole islands of the coarser LODs towards LOD0, then repack the groups together.",
                    UiRole.Neutral, PipelineBusy ?? (twoLods ? null : "Include meshes of at least two LODs."))
                && ConfirmReverseReimport())
                FireAndForget(() => RunReverseTransfer(true), "Reverse UV");
            if (!string.IsNullOrEmpty(reverseSummary)) UiStatus.Line(UiState.Ok, reverseSummary);
        }

        void DrawReverseTransferSettings()
        {
            reversePrepareSeed = UiFields.Check("Prepare with Transfer",
                "Prepare with ordinary Transfer: run Analyze / Weld / Symmetry / Repack / Transfer on detached copies. " +
                "Uses the Repack junction-cut settings. Disable to regroup an existing forward result.", reversePrepareSeed);
            reversePreserveOverlap = UiFields.Check("Allow detail overlap",
                "Allow projected detail overlap: details can inherit the light under them. " +
                "Overlap ancestry is saved; ordered baking is not implemented yet.", reversePreserveOverlap);
            reverseFillAtlas = UiFields.Check("Fill atlas uniformly",
                "After packing at the requested density, try denser atlases whose padding grows by the same factor, so a bake at the " +
                "requested density keeps the padding between charts. A denser atlas is kept only when it packs tighter.", reverseFillAtlas);
            reverseReach = UiFields.Float("Projection reach", "How far a detail projects onto the finer LOD, in model units.", reverseReach);
        }

        // ──────────────── Transfer page ────────────────

        void DrawTransfer()
        {
            if (WithoutLodGroup)
            {
                UiStatus.Line(UiState.Skipped, "No LODGroup: nothing to transfer",
                    "The new UV2 is built by Run Full Pipeline in Setup or by Repack, and applied from there or here.");
                if (CanApplyUv2(ctx.HasRepack, ctx.HasTransfer)) DrawApplyUv2Actions();
                return;
            }
            if (ctx.LodGroup == null) { UiEmptyState.Draw("No LODGroup", "Set the model's LODGroup on the Setup page first."); return; }
            if (!HasTransferSource())
            {
                UiStatus.Message(UiState.Warning, "Run Repack on the selected forward source LOD first, or give it a UV2 of its own.");
                return;
            }

            UiSection.Draw("Targets", DrawTransferTargets);

            UiSection.Gap();
            if (UiActions.Primary("Transfer All Targets", "Project the source UV2 onto every included target LOD.", PipelineBusy))
                RunStage(5, ExecTransferAllAsync, "Transfer All Targets");

            if (ctx.HasTransfer) DrawTransferQualityReport();
            if (CanApplyUv2(ctx.HasRepack, ctx.HasTransfer)) DrawApplyUv2Actions();
        }

        void DrawTransferTargets()
        {
            for (int li = 0; li < ctx.LodCount; li++)
            {
                if (li == ctx.SourceLodIndex) continue;
                var ee = ctx.ForLod(li);
                if (ee.Count > 0) DrawTransferLodCard(li, ee);
            }
        }

        static void DrawTransferLodCard(int li, List<MeshEntry> ee)
        {
            int done = ee.Count(e => e.transferredMesh != null);
            var totals = GetTransferTotals(ee);
            string summary = done + " of " + ee.Count;
            if (done == ee.Count) summary = "done";
            else if (done == 0) summary = "not run";
            summary += ", " + MeshCount(ee.Count);
            if (totals.vertices > 0) summary += ", " + (totals.transferred * 100f / totals.vertices).ToString("F0", CultureInfo.InvariantCulture) + "% verts";
            if (!UiSection.Fold(Fold + "Target" + li, "LOD" + li, false, summary)) return;
            foreach (var e in ee) DrawTransferMeshRow(e);
        }

        static void DrawTransferMeshRow(MeshEntry e)
        {
            string extra = "";
            if (e.shellTransferResult != null)
            {
                var r = e.shellTransferResult;
                float p = r.verticesTotal > 0 ? r.verticesTransferred * 100f / r.verticesTotal : 0f;
                extra = $"  ·  {r.shellsMatched} sh  ·  {p:F0}%";
            }
            UiStatus.Line(e.transferredMesh != null ? UiState.Ok : UiState.NotRun, e.renderer.name + extra);
        }

        void DrawTransferQualityReport()
        {
            UiSection.Gap();
            UiSection.Draw("Quality Report", () =>
            {
                reportScroll = EditorGUILayout.BeginScrollView(reportScroll, GUILayout.MaxHeight(UiTheme.StackedListHeight));
                for (int li = 0; li < ctx.LodCount; li++)
                {
                    if (li == ctx.SourceLodIndex) continue;
                    var ee = ctx.ForLod(li);
                    if (!ee.Any(e => e.shellTransferResult != null)) continue;
                    if (!UiSection.Fold(Fold + "Report" + li, "LOD" + li, false)) continue;
                    foreach (var e in ee) DrawTransferQualityRow(e);
                }
                EditorGUILayout.EndScrollView();
                DrawValidationOverlay();
            });
        }

        static void DrawTransferQualityRow(MeshEntry e)
        {
            if (e.shellTransferResult == null) return;
            var r = e.shellTransferResult;
            UiStatus.Note(e.renderer.name);
            Bar("OK", r.verticesTransferred, r.verticesTotal, UvCanvasView.cAccept);
            Bar("Miss", r.verticesTotal - r.verticesTransferred, r.verticesTotal, UvCanvasView.cReject);
            var vr = e.validationReport;
            if (vr != null)
            {
                Bar("Clean", vr.cleanCount + vr.invertedCount, vr.totalTriangles, UvCanvasView.cValClean);
                if (vr.stretchedCount > 0) Bar("Str", vr.stretchedCount, vr.totalTriangles, UvCanvasView.cValStretch);
                if (vr.zeroAreaCount > 0) Bar("0A", vr.zeroAreaCount, vr.totalTriangles, UvCanvasView.cValZero);
                if (vr.oobCount > 0) Bar("OB", vr.oobCount, vr.totalTriangles, UvCanvasView.cValOOB);
                if (vr.overlapShellPairs > 0) Bar("Ov", vr.overlapTriangleCount, vr.totalTriangles, UvCanvasView.cValOverlap);
            }
            EditorGUILayout.Space(UiTheme.RowGap);
        }

        // A share of a mesh as a bar in the canvas's colour for it, over the shared progress track.
        static void Bar(string label, int n, int total, Color colour)
        {
            float pct = total > 0 ? (float)n / total : 0;
            var r = GUILayoutUtility.GetRect(0, UiTheme.RowButtonHeight, GUILayout.ExpandWidth(true));
            if (Event.current.type == EventType.Repaint)
            {
                EditorGUI.DrawRect(r, UiTheme.TabProgressTrack);
                EditorGUI.DrawRect(new Rect(r.x, r.y, r.width * pct, r.height), colour);
            }
            GUI.Label(new Rect(r.x + UiTheme.RowGap * 2, r.y, r.width, r.height),
                label + ": " + n + " (" + (pct * 100).ToString("F0", CultureInfo.InvariantCulture) + "%)", EditorStyles.miniLabel);
        }

        void DrawValidationOverlay()
        {
            if (!UiSection.Fold(Fold + "ValidationOverlay", "Validation Overlay", false)) return;
            var mask = canvas != null ? canvas.ValidationFilterMask : TransferValidator.TriIssue.None;
            bool changed = false;
            changed |= ToggleIssueBit(ref mask, TransferValidator.TriIssue.Inverted, "Inverted");
            changed |= ToggleIssueBit(ref mask, TransferValidator.TriIssue.Stretched, "Stretched");
            changed |= ToggleIssueBit(ref mask, TransferValidator.TriIssue.ZeroArea, "Zero area");
            changed |= ToggleIssueBit(ref mask, TransferValidator.TriIssue.OutOfBounds, "Out of bounds");
            changed |= ToggleIssueBit(ref mask, TransferValidator.TriIssue.Overlap, "Overlap");
            changed |= ToggleIssueBit(ref mask, TransferValidator.TriIssue.TexelDensity, "Texel density");
            if (changed && canvas != null)
            {
                canvas.ValidationFilterMask = mask;
                RequestRepaint?.Invoke();
            }
            UiStatus.Note(mask == TransferValidator.TriIssue.None ? "(all triangles drawn)" : $"mask: {mask}");
        }

        static bool ToggleIssueBit(ref TransferValidator.TriIssue mask, TransferValidator.TriIssue bit, string label)
        {
            bool on = (mask & bit) != 0;
            bool newOn = UiFields.Check(label, "Draw only the triangles with this problem in the UV canvas.", on);
            if (newOn == on) return false;
            if (newOn) mask |= bit;
            else mask &= ~bit;
            return true;
        }

        // It ends the pipeline both with a LODGroup and without one. The source LOD can be applied right after
        // Repack, with no LOD to transfer to.
        void DrawApplyUv2Actions()
        {
            UiSection.Gap();
            UiSection.Draw("Apply UV2", () =>
            {
                if (UiActions.Button("Apply UV2 to FBX",
                        "Write the new UV2 into the model: stored for its import (the sidecar when sidecars are on) and the FBX reimported. " +
                        "Runs on the main thread: the reimport cannot be split.", UiRole.Apply, PipelineBusy))
                    ApplyUv2ToFbx();
                EditorGUILayout.Space(UiTheme.RowGap);
                if (UiActions.Button("Reset UV2 (Delete Sidecar)",
                        "Delete the model's sidecar, keeping collision placement, and reimport: the FBX's own UV2 comes back.", UiRole.Danger, PipelineBusy))
                    ResetUv2FromFbx();
                EditorGUILayout.Space(UiTheme.RowGap);
                if (UiActions.Button("Reset Pipeline State",
                        "Delete every sidecar of the model and reimport, after a confirmation.", UiRole.Danger, PipelineBusy))
                    ResetPipelineState();
            });
        }

        static (int vertices, int transferred, int rejected, int overlaps) GetTransferTotals(IEnumerable<MeshEntry> entries)
        {
            int vertices = 0, transferred = 0, rejected = 0, overlaps = 0;
            foreach (var result in entries.Select(entry => entry.shellTransferResult).Where(result => result != null))
            {
                vertices += result.verticesTotal;
                transferred += result.verticesTransferred;
                // A shell collapsed to a point reads one texel, as unlit as a rejected one.
                rejected += result.shellsRejected + result.shellsCollapsedToPoint;
                overlaps += result.shellsOverlapFixed;
            }
            return (vertices, transferred, rejected, overlaps);
        }
    }
}
