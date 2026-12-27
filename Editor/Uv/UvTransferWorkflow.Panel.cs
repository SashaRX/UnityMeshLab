// UvTransferWorkflow.Panel.cs — the UV2 Transfer tab's sidebar, drawn through the shared layer (Editor/Ui,
// Documentation~/Dev/UI_GUIDELINES.md), in two pages. Setup: the model, the two choices a bake needs (how fine, one
// lightmap or one per LOD), the run, what came of it and the save, with the stages and their settings under
// Fine-tuning (UvTransferWorkflow.Stages.cs). Check & Save: whether the result is good for a bake, each LOD's
// problems, and the ways to keep the new UV2, try it or go back (UvTransferWorkflow.Result.cs).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace SashaRX.MeshLab
{
    public partial class UvTransferWorkflow
    {
        const string Fold = "Uv2Transfer.";
        const string NoModel = "Select a LODGroup or a mesh first.";

        static readonly GUIContent[] Pages =
        {
            new GUIContent("Setup", "Choose the model and how fine its lightmap UVs are, make them, and save."),
            new GUIContent("Check & Save", "See whether the new lightmap UVs are good for a bake, save them, try them on the model or go back."),
        };

        const string SweepHasSettings = "A sweep of the Diagnostics tab has the settings here for its runs. Yours come back when it is over.";

        public void OnDrawSidebar() => WatchSettings(() =>
        {
            ReadDueSettings();
            using (new EditorGUILayout.HorizontalScope())
            {
                tab = (Tab)UiActions.Segments((int)tab, Pages);
                GUILayout.FlexibleSpace();
            }
            UiSection.Gap();
            if (HasModel) DrawPlaceLine();
            if (tab == Tab.Check) DrawCheck();
            else DrawSetup();
        });

        // ──────────────── Setup ────────────────

        void DrawSetup()
        {
            DrawModelField();
            if (ctx.SettingsLent)
                UiStatus.Line(UiState.Running, SweepHasSettings);
            if (ctx.LodGroup == null)
            {
                if (!ctx.StandaloneMesh) { DrawMissingLodGroupSetup(); return; }
                DrawWithoutLodGroupSetup();
            }
            DrawLayoutSize();
            if (ctx.LodGroup != null) DrawWhoseLightmap();
            DrawRun();
            DrawRunSelected();
            DrawRunResult();
            EditorGUILayout.Space(UiTheme.RowGap);
            DrawSaveButton();
            DrawFineTuning();
            DrawExperimental();

            // UV0 Analysis & Fix behind Show Debug UI; the sweep, the benchmark and the log filters are in Diagnostics.
            if (DebugUi.Enabled) DrawSetupDebugSection();
        }

        void DrawModelField()
        {
            LODGroup group;
            bool changed;
            using (new EditorGUI.DisabledScope(Busy != null))
            {
                EditorGUI.BeginChangeCheck();
                group = UiFields.Object("LODGroup",
                    "The model. One LOD gets a new lightmap layout, LOD0 as a rule, and the other LODs take the same one. Selecting a model in the Hierarchy fills this.", ctx.LodGroup);
                changed = EditorGUI.EndChangeCheck();
            }
            if (!changed || !MayDropResult(group ? group.gameObject : null)) return;
            // The context takes the group itself: until then what the window does to the old one is on the old one.
            ctx.Refresh(group);
            OnRefresh();
        }

        // ──────────────── The two choices a bake needs ────────────────

        // How fine the layout is: one row and one line under it, whichever way its size is given (Fine-tuning).
        void DrawLayoutSize()
        {
            UiSection.Gap();
            // A run in flight reads it mesh by mesh: it holds still until the run is over.
            using var running = new EditorGUI.DisabledScope(SettingsHeld);
            double area = GetSourceAreaPreview();
            string surface = area.ToString("0.##", CultureInfo.InvariantCulture) + " m² of surface" + (SourceIsScaled ? " (at scale 1)" : "");
            if (ctx.RepackResolutionMode == ResolutionMode.Manual)
            {
                ctx.AtlasResolution = UiFields.Int("Resolution (px)",
                    "The side of the layout in pixels, a power of two (64 to 4096) as a rule. The size is fixed because Fine-tuning ▸ Layout size from says so.",
                    ctx.AtlasResolution);
                double density = area > 0.0 ? Mathf.Max(1, ctx.AtlasResolution) / Math.Sqrt(area / Mathf.Max(0.0001f, ctx.TargetUvCoverage)) : 0.0;
                UiStatus.Note(surface + ", about " + density.ToString("0.#", CultureInfo.InvariantCulture) + " texels per meter.");
                return;
            }
            ctx.LightmapDensity = UiFields.Slider("Texels per meter",
                "How many lightmap pixels a meter of the model gets in the layout. Set it to your scene's Lightmap Resolution. It decides how fine the layout "
                + "and the space between its islands are; the density of the bake itself is set in the Lighting window and by the object's Scale In Lightmap.\n"
                + "More: finer, and a larger layout. Usual: 5 to 20 for props, 1 to 5 for large pieces of a scene.",
                ctx.LightmapDensity, 0.5f, 100f);
            UiStatus.Note(surface + ", a layout of at least " + MeshAreaHelper.ComputeAutoResolution(area, ctx.LightmapDensity, ctx.TargetUvCoverage) + " px.");
        }

        // The surface is measured on the mesh alone: one mesh at several scales has one layout.
        bool SourceIsScaled => ctx.MeshEntries.Any(e => e.renderer != null && e.lodIndex == ctx.SourceLodIndex
            && (e.renderer.transform.lossyScale - Vector3.one).sqrMagnitude > 1e-4f);

        static readonly GUIContent[] LightmapOwners =
        {
            new GUIContent("Its own", "Every LOD is baked and has its own place in the lightmap: what Unity does. The default."),
            new GUIContent("LOD0's", "Only LOD0 is baked. A part of a LOD that finds no place of its own takes the light of the LOD0 surface under it, over other parts if need be."),
        };

        void DrawWhoseLightmap()
        {
            EditorGUILayout.Space(UiTheme.RowGap);
            // A run in flight reads the choice: it holds still until the run is over.
            using var running = new EditorGUI.DisabledScope(SettingsHeld);
            int shared = UiSetting.Segments(null, "Lightmap of each LOD",
                ctx.LodsShareLod0Lightmap
                    ? "All LODs show LOD0's lightmap: for Bakery, or a script that gives them LOD0's. Saves lightmap memory."
                    : "Unity bakes every LOD into a place of its own. Right unless you know the LODs share one.",
                ctx.LodsShareLod0Lightmap ? 1 : 0, LightmapOwners);
            ctx.LodsShareLod0Lightmap = shared == 1;
        }

        // ──────────────── The run ────────────────

        void DrawRun()
        {
            UiSection.Gap();
            // With some meshes unticked in the list the run takes only the ticked ones; the others keep their UV2.
            var tickedOnly = TickedOnly;
            string label = "Make Lightmap UVs";
            string tooltip = "Makes the model's lightmap UV (UV2) from its texture UV: packs its islands anew without overlaps, then lays the same layout on "
                + "the other LODs. It is the full pipeline, every stage switched on in Fine-tuning. Nothing is saved until you save.";
            if (tickedOnly != null)
            {
                label += " (" + tickedOnly.Count + " / " + (panelParts?.Count ?? MeshParts(ctx.MeshEntries).Count) + ")";
                tooltip += "\nOnly the meshes ticked in the list at the right (" + Names(tickedOnly) + "), each with its LODs. The others keep the UV2 they have, except copies "
                    + "of a ticked mesh, which take its result. " + (ctx.RepackPerMesh ? "Each mesh gets a layout of its own (Atlas per mesh)."
                        : "The ticked meshes share one new layout of their own; tick every mesh for one layout over the whole model.");
            }
            if (_pipelineInFlight)
            {
                // Off without a line of its own: the line under it says what runs, and the column keeps its height.
                using (new EditorGUI.DisabledScope(true)) UiActions.Primary(label, Busy);
                if (runInFlight != MakeSelectedOnly) DrawRunProgress();
                return;
            }
            string blocked = RunPipelineBlockedBy(tickedOnly);
            if (UiActions.Primary(label, tooltip, blocked)) FireAndForget(ExecRunPipelineAsync, "Make Lightmap UVs");
        }

        // The run in flight, on the button that started it.
        static void DrawRunProgress()
        {
            if (Event.current.type == EventType.Repaint)
                UiSteps.DrawProgress(GUILayoutUtility.GetLastRect(), UiState.Running, UvProgress.IsActive ? UvProgress.Current.fraction : -1f);
        }

        // The meshes Make Selected Only takes, read once per layout event.
        List<string> selectedMeshes;

        // For a model of several meshes a second button under the main one: the selected mesh alone. It always stands there,
        // off until a mesh is selected (why is its tooltip), so nothing moves when a row is clicked.
        void DrawRunSelected()
        {
            if (Event.current.type == EventType.Layout && (!_pipelineInFlight || selectedMeshes == null)) selectedMeshes = SelectedMeshes();
            var keys = selectedMeshes;
            if (keys == null) return;
            // A long name is cut by the button, never widens the column.
            if (UiActions.Button(SelectedOnlyLabel(keys, MeshParts(ShownEntries).Count), SelectedOnlyTooltip(keys), UiRole.Neutral,
                    SelectedOnlyBlockedBy(keys), GUILayout.MinWidth(UiTheme.SmallLabelWidth)))
                FireAndForget(() => ExecRunSelectedAsync(keys), MakeSelectedOnly);
            if (_pipelineInFlight && runInFlight == MakeSelectedOnly) DrawRunProgress();
            if (!ctx.RepackPerMesh) UiStatus.Note(SharedLayoutNote);
        }

        internal const string SharedLayoutNote =
            "All meshes share one layout: one made alone can lie over the others there. With Atlas per mesh it cannot.";

        internal static string SelectedOnlyLabel(List<string> keys, int meshes)
        {
            if (keys.Count == 0) return MakeSelectedOnly;
            return MakeSelectedOnly + " (" + (keys.Count == 1 ? keys[0] : keys.Count + " / " + meshes) + ")";
        }

        string SelectedOnlyTooltip(List<string> keys) =>
            "Makes the lightmap UVs of the selected mesh alone" + (keys.Count == 0 ? "" : " (" + Names(keys) + ")") + ", with its ticked LODs and the settings here: "
            + "the one picked in the Meshes list, or the meshes of the model selected in the Hierarchy. The others keep the UV2 they have, "
            + "except copies of it, which take its result. Nothing is saved until you save.\n"
            + (ctx.RepackPerMesh ? "Each mesh gets a layout of its own (Atlas per mesh)."
                : "The meshes made share one new layout of their own over the whole square. Where the others stay in the layout of the whole model, they can lie "
                    + "over one another: make the whole model again, or turn on Atlas per mesh and make every mesh once.");

        // Why Make Selected Only cannot run over keys, the meshes selected now, or null.
        string SelectedOnlyBlockedBy(List<string> keys) =>
            RunBlockedBy ?? (keys.Count == 0 ? "No mesh is selected. Click a mesh's name in the list at the right, or select it in the Hierarchy." : null)
            ?? NoSourceTicked(keys) ?? NothingToMake(keys);

        // Why Make Lightmap UVs cannot run over the meshes ticked now, tickedOnly (null: every mesh), or null.
        string RunPipelineBlockedBy(List<string> tickedOnly) =>
            RunBlockedBy ?? (tickedOnly != null && tickedOnly.Count == 0
                ? "No mesh is ticked in the list at the right. Tick the meshes to work on, or All." : null)
            ?? NoSourceTicked(tickedOnly) ?? NothingToMake(null);

        static string Names(List<string> keys) => string.Join(", ", keys.Take(5)) + (keys.Count > 5 ? ", …" : "");

        // Why a run over keys (null: every mesh) has nothing to pack: none of their source-LOD meshes is ticked. Null when it has.
        string NoSourceTicked(List<string> keys)
        {
            if (keys != null && keys.Count == 0) return null;
            if (ctx.MeshEntries.Any(e => e != null && e.include && e.lodIndex == ctx.SourceLodIndex && (keys == null || keys.Contains(PartKey(e))))) return null;
            return "LOD" + ctx.SourceLodIndex + (keys == null ? "" : " of " + Names(keys)) + " is not ticked, and the layout is made from it. Tick it "
                + TicksPlace(TicksInMeshList) + ".";
        }

        // Why the stages switched on would leave no lightmap UV in a run over keys (null: every ticked mesh); null when they make one.
        string NothingToMake(List<string> keys)
        {
            if (stageRunRepack) return null;
            string off = StageTitles[4] + " is switched off in Fine-tuning";
            if (WithoutLodGroup) return off + ": without other LODs there is nothing else to make.";
            if (!stageRunTransfer) return off + ", and " + TransferToLods + " too: the run would make nothing.";
            string of = keys == null ? "" : " of " + Names(keys);
            bool Taken(MeshEntry e) => e != null && e.include && (keys == null || keys.Contains(PartKey(e)));
            if (!ctx.MeshEntries.Any(e => Taken(e) && e.lodIndex != ctx.SourceLodIndex))
                return off + ", and no other LOD" + of + " is ticked to take the layout of LOD" + ctx.SourceLodIndex + ": the run would make nothing.";
            // The run starts from the imported mesh: its own UV2 is what Transfer would give to the LODs.
            bool ownUv2 = ctx.ForLod(ctx.SourceLodIndex).Where(Taken).All(e =>
            {
                var mesh = e.Baseline ? e.Baseline : e.originalMesh;
                return mesh && mesh.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.TexCoord0)
                    && mesh.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.TexCoord1);
            });
            return ownUv2 ? null : off + ", and LOD" + ctx.SourceLodIndex + of + " has no lightmap UV of its own to give to the other LODs.";
        }

        string RunBlockedBy => Busy ?? (HasModel ? null : NoModel);

        // Why a button that makes a LODGroup is off: it reads the model anew, and what any tab holds of it unsaved would go.
        string CreateLodGroupBlockedBy => Busy ?? ctx.ModelKeptBy;

        // ──────────────── Setup without a model ────────────────

        void DrawMissingLodGroupSetup()
        {
            var selected = Selection.activeGameObject;
            var siblings = LodGroupUtility.FindLodSiblings(selected);

            if (siblings != null && siblings.Count > 0)
                DrawDetectedLodGroupSetup(selected, siblings);
            else if (LodGroupUtility.HasAmbiguousLodChains(selected))
            {
                UiStatus.Message(UiState.Warning, "Multiple LOD chains detected. Select a mesh from the chain to create its " +
                    "LODGroup, or gather every chain into one LODGroup here by the _LOD{N} names.");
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
                        $"LOD{lodIndex}: {go.name}  ({rendererCount} renderer{(rendererCount != 1 ? "s" : "")}, {UiNumber.Count(triangleCount)} tris)");
                if (!UiActions.Button("Create LODGroup",
                        "Create a LODGroup from these LOD objects, to continue. " + AddLodGroupOptions.SwitchedOffTooltip + "With Undo.",
                        UiRole.Apply, CreateLodGroupBlockedBy)) return;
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
                UiStatus.Message(UiState.Warning, "The objects under it form no LODGroup yet. Create LODGroup gathers " +
                    "them into one LODGroup: names ending _LOD{N} go to LOD N, the rest of a chain to LOD0, a mesh with fewer LODs " +
                    "than the group (none, or a chain that ends early) stays out of it or fills the levels it misses, by the switch below; LODGroups below are replaced by the new one, their meshes parts with the LODs they have there.");
                DrawAddLodGroupByNameButton(selected);
                return;
            }
            // One block, two ways: a model without LODs needs no LODGroup, so that comes first.
            if (UiEmptyState.Draw("No LODGroup on '" + selected.name + "'",
                    "Its " + MeshCount(meshes) + " can take a new lightmap UV as they are, or be gathered into a LODGroup so that their LODs take it too.",
                    "New UV2 Without LODGroup", TakeWithoutLodGroupTooltip(selected)))
                TakeWithoutLodGroup(selected);
            EditorGUILayout.Space(UiTheme.RowGap);
            DrawAddLodGroupByNameButton(selected);
        }

        void DrawAddLodGroupByNameButton(GameObject selected)
        {
            AddLodGroupOptions.DrawCheck();
            if (!UiActions.Button("Create LODGroup",
                    "Gather the renderers into one LODGroup on '" + selected.name + "': names ending _LOD{N} go to LOD N, " +
                    "the rest of a chain to LOD0, a mesh with fewer LODs than the group stays out of it or fills the levels it misses (the switch); LODGroups below are " +
                    "replaced by the new one, their meshes parts with the LODs they have there. " + AddLodGroupOptions.SwitchedOffTooltip + "With Undo.", UiRole.Apply, CreateLodGroupBlockedBy)) return;
            AddLodGroupByName(selected);
            GUIUtility.ExitGUI();
        }

        // ──────────────── Setup without a LODGroup ────────────────
        //
        // A model without LODs (an interior part, a prop): its meshes all count as LOD0 and the
        // pipeline builds one new UV2 for them. Its first four stages run as for a LODGroup's source
        // LOD; there is nothing to transfer.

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
                    UiStatus.Line(UiState.Ok, model + ": " + MeshCount(count) + " without LODs",
                        "These meshes get one new layout together, or one each with Atlas per mesh. There are no other LODs to give it to.");
                else
                    UiStatus.Message(UiState.Warning, model + " takes no lightmap UV: a collision mesh, a renderer turned off " +
                        "or one inside a LODGroup is only shown. Select the model it belongs to.");

                DrawWithoutLodGroupOffers(selected, root, takes);
            });
        }

        // What the selection offers beside the model shown: a LODGroup for LOD objects found next to it, or the
        // model a single shown mesh belongs to.
        void DrawWithoutLodGroupOffers(GameObject selected, GameObject root, bool takes)
        {
            var (siblings, meshes) = SetupStandaloneSelection(selected);
            if (takes && siblings != null && siblings.Count > 0)
            {
                UiStatus.Message(UiState.Warning, "LOD objects found next to it. Create a LODGroup, so that they take the lightmap UV too.");
                if (UiActions.Button("Create LODGroup",
                        "Create a LODGroup from the LOD objects found next to the selection; they then take the new lightmap UV too. " +
                        AddLodGroupOptions.SwitchedOffTooltip + "With Undo.",
                        UiRole.Apply, CreateLodGroupBlockedBy))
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
                if (modelMeshes > 1 && UiActions.Button($"All {modelMeshes} Meshes Under '{model.name}'",
                        TakeWithoutLodGroupTooltip(model), blockedBy: Busy) && MayDropResult(model))
                    TakeWithoutLodGroup(model);
            }
        }

        static GameObject ParentOf(GameObject go) => go.transform.parent ? go.transform.parent.gameObject : null;

        static string MeshCount(int meshes) => meshes + " mesh" + (meshes == 1 ? "" : "es");

        static string TakeWithoutLodGroupTooltip(GameObject selected) =>
            "Take every active mesh under '" + selected.name + "' outside a LODGroup, collision meshes left out, " +
            "as one model without LODs: they get a new lightmap UV together.";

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
            bool everyLevel = AddLodGroupOptions.NoLodsInEveryLevel;
            var lodGroup = LodHierarchy.CreateByName(selected, everyLevel, out int levels, out int removed, out int withoutLods,
                out int shortChains, out int chainsLeftOut, out int turnedOff);
            if (lodGroup == null) return;
            UvtLog.Info($"[Setup] Created LODGroup on '{selected.name}': {levels} LOD level(s) by name" +
                (removed > 0 ? $", {removed} LODGroup(s) below replaced" : "") +
                AddLodGroupOptions.Words(withoutLods, shortChains, chainsLeftOut, turnedOff, everyLevel) + ".");
            ctx.Refresh(lodGroup);
            OnRefresh();
            RequestRepaint?.Invoke();
            // The hierarchy changed under this draw: end it, as every other Create LODGroup here does.
            GUIUtility.ExitGUI();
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
            if (UiActions.Button("Analyze UV0", "Count the islands and false seams of every ticked mesh's texture UV.",
                    UiRole.Check, Busy))
                RunAfterPreparedInputs(ExecAnalyzeUv0, "Analyze UV0");
            if (!uv0Analyzed) return;
            bool anyIssues = DrawUv0Reports();
            bool hasTargetLods = ctx.MeshEntries.Any(e => e.include && e.lodIndex != ctx.SourceLodIndex);
            if ((anyIssues || hasTargetLods) && !uv0Welded)
            {
                if (UiActions.Button("Weld (false seams + source-guided)", "Weld the false seams found, guided by the source LOD.",
                        UiRole.Overwrite, Busy))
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
                string text = r.meshName + ": " + r.totalShells + " islands";
                if (seams) text += ", " + r.falseSeamPairs + " false seams";
                UiStatus.Line(r.HasIssues ? UiState.Warning : UiState.Ok, r.HasIssues ? text : text + ", no issues");
            }
            return anyIssues;
        }

        // ──────────────── Check & Save page ────────────────

        void DrawCheck()
        {
            if (!HasModel)
            {
                UiEmptyState.Draw("No model", "Select a model in the Hierarchy, or set its LODGroup on the Setup page.");
                return;
            }
            DrawRunResult();
            UiSection.Gap();
            if (SourceMissing)
            {
                if (UiEmptyState.Draw("LOD" + ctx.SourceLodIndex + " has no lightmap UV yet",
                        "Make it on the Setup page first" + (NoOtherLods ? "." : "; the other LODs take it from there."),
                        "Go to Setup", "Show the page with the button Make Lightmap UVs."))
                {
                    tab = Tab.Setup;
                    GUIUtility.ExitGUI();
                }
            }
            else
            {
                UiSection.Draw("Quality", DrawQuality, "How the other LODs took the source LOD's lightmap UV, checked when it was laid on them.");
                if (!NoOtherLods)
                {
                    EditorGUILayout.Space(UiTheme.RowGap);
                    DrawTransferAction();
                }
            }
            UiSection.Gap();
            UiSection.Draw("Keep it or go back", () =>
            {
                DrawSaveButton();
                DrawTryButton();
                DrawGoBackButtons();
            });
        }

        // No level takes the source LOD's layout: a model without LODs, or a LODGroup of one level.
        bool NoOtherLods => WithoutLodGroup || ctx.MeshEntries.All(e => e == null || e.lodIndex == ctx.SourceLodIndex);

        // Whether the page sends to Setup for the source LOD's layout first. With no other LODs a result held is all there is
        // to make, also where a mesh got none: the line over this names it and says why.
        bool SourceMissing => !HaveUv2ToGive(ctx.ForLod(ctx.SourceLodIndex).Where(e => !LeftWithoutUv2(e)).ToList()) && !(NoOtherLods && HoldsResult);

        void DrawQuality()
        {
            if (NoOtherLods)
            {
                UiStatus.Line(UiState.Skipped, "No other LODs to check",
                    "To check the layout itself, show UV1 in the canvas and choose Validation as its fill.");
                // It hides faces of that fill, and what was ticked on the last model is ticked on this one.
                DrawProblemFilter();
                return;
            }
            var targets = ctx.MeshEntries.Where(e => e != null && e.include && e.lodIndex != ctx.SourceLodIndex).ToList();
            var verdict = ctx.HasTransfer ? UvTransferQuality.Verdict(targets, ctx.LodsShareLod0Lightmap) : null;
            if (verdict.HasValue) UiStatus.Line(verdict.Value.state, verdict.Value.words);
            else if (ctx.HasTransfer) UiStatus.Line(UiState.NotRun, "Not checked: Reverse UV writes its own report to the Console.");
            else UiStatus.Line(UiState.NotRun, "No new UV2 on the other LODs yet.", "Make Lightmap UVs or " + TransferToLods + " lays it on them and checks it.");

            reportScroll = EditorGUILayout.BeginScrollView(reportScroll, GUILayout.Height(reportHeight));
            using (new EditorGUILayout.VerticalScope())
                for (int li = 0; li < ctx.LodCount; li++)
                {
                    if (li == ctx.SourceLodIndex) continue;
                    var entries = ctx.ForLod(li);
                    if (entries.Count == 0) continue;
                    if (!UiSection.Fold(Fold + "Report" + li, "LOD" + li, false, UvTransferQuality.Short(entries, ctx.LodsShareLod0Lightmap))) continue;
                    foreach (var e in entries) DrawQualityRow(e);
                }
            if (Event.current.type == EventType.Repaint) FitReport(GUILayoutUtility.GetLastRect().yMax);
            EditorGUILayout.EndScrollView();
            DrawProblemFilter();
        }

        // The place of the levels' rows: as tall as they were drawn last, up to the most a stacked list takes. Given only
        // that most, the layout takes all of it, and two rows stand over an empty box.
        float reportHeight = UiTheme.StackedListHeight;

        void FitReport(float rows)
        {
            float height = Mathf.Min(rows + UiTheme.SectionGap, UiTheme.StackedListHeight);
            if (Mathf.Approximately(height, reportHeight)) return;
            reportHeight = height;
            RequestRepaint?.Invoke();
        }

        void DrawQualityRow(MeshEntry e)
        {
            var result = e.shellTransferResult;
            meshProblems.TryGetValue(e, out string why);
            string name = e.renderer ? e.renderer.name : e.meshGroupKey;
            if (!HasNewUv2(e)) UiStatus.Line(why != null ? UiState.Error : UiState.NotRun, name + ": " + (why ?? "no new UV2"));
            else UiStatus.Note(name);
            if (result == null) return;
            Bar(UvTransferQuality.Placed, UvTransferQuality.PlacedHelp, result.verticesTransferred, result.verticesTotal, UvCanvasView.cAccept);
            if (result.verticesTransferred < result.verticesTotal)
                Bar(UvTransferQuality.NotPlaced, UvTransferQuality.NotPlacedHelp, result.verticesTotal - result.verticesTransferred, result.verticesTotal, UvCanvasView.cReject);
            var report = e.validationReport;
            if (report != null)
            {
                Bar(UvTransferQuality.Good, UvTransferQuality.GoodHelp, report.cleanCount, report.totalTriangles, UvCanvasView.cValClean);
                foreach (var (issue, count) in UvTransferQuality.Found(new[] { report }).found)
                    Bar(UvTransferQuality.Name(issue), UvTransferQuality.Help(issue), count, report.totalTriangles, IssueColour(issue));
            }
            EditorGUILayout.Space(UiTheme.RowGap);
        }

        // A share of a mesh as a bar in the canvas's colour for it, over the shared progress track.
        static void Bar(string label, string tooltip, int n, int total, Color colour)
        {
            float share = total > 0 ? (float)n / total : 0;
            var r = GUILayoutUtility.GetRect(0, UiTheme.RowButtonHeight, GUILayout.ExpandWidth(true));
            if (Event.current.type == EventType.Repaint)
            {
                EditorGUI.DrawRect(r, UiTheme.TabProgressTrack);
                EditorGUI.DrawRect(new Rect(r.x, r.y, r.width * share, r.height), colour);
            }
            GUI.Label(new Rect(r.x + UiTheme.RowGap * 2, r.y, r.width, r.height),
                UiContent.Temp(label + ": " + UvTransferQuality.Share(n, total) + " (" + n.ToString("N0", CultureInfo.InvariantCulture) + ")", tooltip), EditorStyles.miniLabel);
        }

        void DrawProblemFilter()
        {
            if (canvas == null) return;
            var mask = canvas.ValidationFilterMask;
            if (!UiSection.Fold(Fold + "ValidationOverlay", "Show only in the canvas", false, mask == TransferValidator.TriIssue.None ? null : "on")) return;
            var before = mask;
            foreach (var issue in UvTransferQuality.Issues)
            {
                bool on = (mask & issue) != 0;
                if (UiFields.Check(UvTransferQuality.Name(issue), UvTransferQuality.Help(issue), on) == on) continue;
                mask ^= issue;
            }
            UiStatus.Note(mask == TransferValidator.TriIssue.None ? "None ticked: every face is drawn." : "Only faces with a ticked problem are drawn.");
            if (mask == before) return;
            canvas.ValidationFilterMask = mask;
            RequestRepaint?.Invoke();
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
