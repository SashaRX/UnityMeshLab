// PrepareTool.cs — the Prepare tab: the prepare chain (PrepareRunner) over the models, prefabs and scene objects
// selected in the Project window or a scene. The settings column holds the selection with the recipe each target takes
// and a line per step: whether it runs, what it comes to for this selection, and, where the recipe has it off, a button
// that turns it on there. A step unticked here is left out of the runs up to the next Apply; the recipe stays as it is.
// Under the column, always in view, stand Preview and Apply with what an Apply would write.
//
// Preview plans the chain and changes nothing. Apply writes the models' own FBX files, which no Undo takes back, so it
// goes by a preview: the one on screen while it still holds, else one made first; the FBX files it would replace are
// asked for once, in a list. Both runs are the tab's job, a target a step. A result says when it is no longer about
// the selection, or about the files and recipes as they are now (PrepareRunStamp): a chain keeps its recipe's settings as
// they were when the run began, so a recipe edited while a preview runs leaves that preview out of date, never applied.
//
// The result pane is in PrepareTool.Results.cs, a finding drawn on the model in PrepareTool.Finding.cs, and the menu
// Validate Models, which shows its answer here, in PrepareTool.Validate.cs.

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    [MeshLabTool(Id, MeshLabLibraries.Hierarchy, MeshLabLibraries.Assets)]
    internal sealed partial class PrepareTool : MeshLabTab, IUvToolFullWindow
    {
        const string Id = "prepare";
        const string OffThisRun = "left out of this run";
        const string ColumnsKey = "Prepare.Columns";
        const string About = "Brings models to the rules of your project: checks each one, repairs it and makes its prefab. "
            + "What is done to which model is written in a recipe, chosen by the model's name and folder.";
        const string NothingSelected = "Select FBX models or prefabs in the Project window, or objects in a scene.";
        const string NoRecipe = "No recipe takes this selection. A recipe says which steps run; it is chosen by the model's name or folder.";
        // How many of a long selection the column lists.
        const int MaxListed = 6;

        readonly HashSet<string> leftOut = new HashSet<string>(StringComparer.Ordinal);
        List<(PrepareTarget target, PrepareChain chain)> selection = new List<(PrepareTarget, PrepareChain)>();
        // What the column shows of the selection, worked out when it changes: drawing only draws.
        List<StepRow> stepRows = new List<StepRow>();
        HashSet<string> selectionKeys = new HashSet<string>(StringComparer.Ordinal);
        string selectionName, folderWithoutRecipe;
        // The folder a recipe of its own can be made for, the general recipe that takes its models now, and why there is no such folder.
        string ownFolder, ownProblem;
        PrepareRecipe generalRecipe;
        IReadOnlyList<string> lost = Array.Empty<string>();
        int withRecipe;
        Vector2 settingsScroll;

        /// <summary>A step of the chain as the column shows it for the selection.</summary>
        sealed class StepRow
        {
            internal string name, purpose, does;
            /// <summary>How many targets run it.</summary>
            internal int on;
            /// <summary>The recipes of the selection that have it off.</summary>
            internal List<PrepareRecipe> off;
            /// <summary>With nothing selected: a new project's recipe has it off.</summary>
            internal bool offAtFirst;
        }

        public override string ToolName => "Prepare";
        public override string ToolId => Id;
        public override int ToolOrder => 46;

        protected override void OnActivated()
        {
            Listen(this, true);
            ReadSelection();
            CheckStale();
            TakeValidation();
        }

        // A run in flight goes on behind the next tab: it took its targets when it started.
        protected override void OnDeactivating() => Listen(this, false);

        // The steps edit through the runner; the scene view only shows a finding asked for (Show in Scene).
        public override void OnSceneGUI(SceneView sv)
        {
            if (Event.current.type == EventType.Repaint) DrawFinding();
        }

        // The tab shown, for the menu that hands it a run; and the events it follows while shown, which are static.
        static PrepareTool shown;

        static void Listen(PrepareTool tab, bool on)
        {
            Selection.selectionChanged -= tab.OnSelectionChanged;
            MeshLabProjectSettings.Changed -= tab.OnSelectionChanged;
            PreparedModels.Changed -= tab.OnSelectionChanged;
            EditorApplication.projectChanged -= tab.OnFilesChanged;
            EditorApplication.hierarchyChanged -= tab.OnFilesChanged;
            Undo.undoRedoPerformed -= tab.OnFilesChanged;
            shown = on ? tab : null;
            if (!on) return;
            Selection.selectionChanged += tab.OnSelectionChanged;
            MeshLabProjectSettings.Changed += tab.OnSelectionChanged;
            PreparedModels.Changed += tab.OnSelectionChanged;
            EditorApplication.projectChanged += tab.OnFilesChanged;
            EditorApplication.hierarchyChanged += tab.OnFilesChanged;
            Undo.undoRedoPerformed += tab.OnFilesChanged;
        }

        void OnSelectionChanged()
        {
            ReadSelection();
            CheckStale();
            Repaint();
        }

        // Several events of one import or edit are looked at once.
        void OnFilesChanged() => UiLater.RunOnce(LookAgain);

        void LookAgain()
        {
            if (!IsActive || Busy) return;
            CheckStale();
            Repaint();
        }

        // The selected targets, their chains and what the column says of them.
        void ReadSelection()
        {
            selection = PrepareTarget.FromSelection().Select(t => (t, PrepareRunner.Chain(t))).ToList();
            selectionKeys = KeysOf(selection);
            lost = PreparedModels.Lost;
            withRecipe = selection.Count(s => s.chain.Recipe != null);
            selectionName = string.Join(", ", selection.GroupBy(s => s.target.Kind).Select(g => KindCount(g.Key, g.Count())));
            folderWithoutRecipe = selection.Where(s => s.chain.Recipe == null).Select(s => PrepareRecipes.FolderFor(s.target)).FirstOrDefault(f => f.Length > 0);
            // Offered once every model has a recipe: a folder that none takes is asked about first.
            (generalRecipe, ownFolder, ownProblem) = withRecipe < selection.Count ? (null, null, null) : PrepareRecipes.OwnForAll(selection
                .Select(s => (s.chain.Recipe, PrepareRecipes.FolderFor(s.target), (IReadOnlyList<PrepareRecipes.Subject>)PrepareRecipes.Subjects(s.target))).ToList());
            var kinds = selection.Select(s => s.target.Kind).Distinct().ToList();
            // The steps of the first target; without one, of a recipe as a new project has it: what the tab would do.
            var steps = selection.Count > 0 ? selection[0].chain.Steps : new PrepareRecipe { colliderSurfaces = false }.Steps();
            stepRows = steps.Select((step, i) =>
            {
                var on = selection.Where(s => i < s.chain.Steps.Count && !(s.chain.Steps[i] is SkippedStep)).ToList();
                return new StepRow
                {
                    name = step.Name,
                    purpose = step.Purpose,
                    does = PrepareStepWords.Does(on.Count > 0 ? on[0].chain.Steps[i] : step, kinds),
                    on = on.Count,
                    off = selection.Where(s => s.chain.Recipe != null && !s.chain.Recipe.Has(step.Name)).Select(s => s.chain.Recipe).Distinct().ToList(),
                    offAtFirst = selection.Count == 0 && step is SkippedStep,
                };
            }).ToList();
        }

        static HashSet<string> KeysOf(IEnumerable<(PrepareTarget target, PrepareChain chain)> targets)
            => new HashSet<string>(targets.Select(t => TargetKey(t.target)), StringComparer.Ordinal);

        static string TargetKey(PrepareTarget target)
            => target.SceneObject != null ? "scene:" + target.SceneObject.GetInstanceID() : "asset:" + target.AssetPath;

        public void OnDrawWindowContent() => UiColumns.Draw(ColumnsKey, ref settingsScroll, DrawChainColumn, DrawResultPane, DrawActions);

        // ── The settings column: what is selected and the steps of the runs over it ──

        void DrawChainColumn()
        {
            UiStatus.Note(About);
            using (new EditorGUI.DisabledScope(Busy))
            {
                DrawLost();
                DrawSelection();
                UiSection.Gap();
                UiSection.Draw("Steps", DrawSteps, "What runs on each selected model, in this order. Untick a step to leave it out up to the next Apply.");
            }
            UiSection.Gap();
            if (UiActions.Button("Edit Recipes…", "Opens the recipes in Project Settings ▸ Mesh Lab, at the one the selection takes: which models it takes, its steps with their "
                    + "settings, and the requirements Validate checks. A change there is for every model of the recipe."))
                Later(() => MeshLabProjectSettingsPage.Open(selection.Select(s => s.chain.Recipe).FirstOrDefault(r => r != null)));
        }

        // The models a new export brought back without what an Apply had written into them.
        void DrawLost()
        {
            if (lost.Count == 0) return;
            UiSection.Draw("Exported Again", () =>
            {
                UiStatus.Line(UiState.Warning, $"{PrepareRunStamp.Named(lost.Select(System.IO.Path.GetFileNameWithoutExtension).ToList())} came back from the 3D program without the LODs or collision "
                    + "Prepare had written into the FBX. The prefab has lost them too.", string.Join("\n", lost));
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (UiActions.Button("Prepare Again", $"Selects {MeshValidation.Plural(lost.Count, "this model", "these models")} and applies the recipe: "
                            + "what is missing is made again. It asks before the FBX is replaced.", UiRole.Apply, JobBlockedBy))
                        Later(PrepareLost);
                    if (UiActions.Button("Leave as Exported", "The new file is as it should be: stop saying that these models have lost their LODs or collision."))
                        Later(LeaveLost);
                    GUILayout.FlexibleSpace();
                }
            });
            UiSection.Gap();
        }

        void LeaveLost()
        {
            foreach (string path in lost.ToList()) PreparedModels.Forget(path);
        }

        void PrepareLost()
        {
            Selection.objects = lost.Select(AssetDatabase.LoadMainAssetAtPath).Where(o => o != null).ToArray();
            StartRun(true);
        }

        void DrawSelection()
        {
            if (selection.Count == 0)
            {
                UiEmptyState.Draw("Nothing selected", NothingSelected + " Preview then shows what each of them needs.");
                return;
            }
            UiSection.Draw("Selected: " + selectionName, () =>
            {
                foreach (var (target, chain) in selection.Take(MaxListed)) DrawTarget(target, chain);
                if (selection.Count > MaxListed) UiStatus.Note($"… and {selection.Count - MaxListed} more.");
                DrawWithoutRecipe();
                DrawOwnRecipe();
            }, "What Preview and Apply work on, each with the recipe it takes. Click a name to find it.");
        }

        void DrawWithoutRecipe()
        {
            int without = selection.Count - withRecipe;
            if (without == 0) return;
            UiStatus.Line(UiState.Warning, (withRecipe == 0 ? "" : $"{without} of {selection.Count} take no recipe and are left as they are. ")
                + "A recipe takes a model by its name or folder.");
            if (folderWithoutRecipe == null) return;
            if (UiActions.Button("Add a Recipe for This Folder…", $"Adds a recipe that takes every model in '{folderWithoutRecipe}' and under it, with the usual steps on, "
                    + "and opens it in Project Settings to look through. It changes no model."))
                Later(() => MeshLabProjectSettingsPage.Open(MeshLabProjectSettings.AddRecipeFor(folderWithoutRecipe)));
        }

        // What must move, or needs other steps, takes a recipe of its own: the general one is for everything of its name.
        void DrawOwnRecipe()
        {
            if (generalRecipe == null) return;
            string copies = ownProblem != null ? "Copies the recipe they take now for the models of their folder." :
                $"Copies the recipe '{generalRecipe.name}' for the models in '{ownFolder}' and under it, puts the copy before it, and opens the copy in Project Settings. "
                + $"The recipe '{generalRecipe.name}' stays as it is, and no model is changed.";
            if (!UiActions.Button("A Recipe of Their Own for This Folder…",
                    "For models that need other steps than the rest: what moves, for example, must not be Static. " + copies, blockedBy: ownProblem))
                return;
            var (folder, general) = (ownFolder, generalRecipe);
            Later(() => MeshLabProjectSettingsPage.Open(MeshLabProjectSettings.AddRecipeFor(folder, general)));
        }

        static void DrawTarget(PrepareTarget target, PrepareChain chain)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label(KindName(target.Kind), EditorStyles.miniLabel, GUILayout.Width(UiTheme.RowLabelWidth));
                // What the lesson waits for: it is about a model's file, and a scene object may be selected instead.
                if (target.Kind == PrepareTargetKind.ModelAsset) UiLandmarks.MarkLast("FBX", "The row is a model's file.");
                if (GUILayout.Button(new GUIContent(target.Name, target.Display), EditorStyles.label)) Ping(target);
                GUILayout.FlexibleSpace();
                UiStatus.Line(chain.Recipe != null ? UiState.Ok : UiState.Skipped, chain.Recipe != null ? chain.Recipe.name : "no recipe", chain.Match);
            }
            // For the guide under the box's name, never under the model's: a model may be called what a control is.
            UiLandmarks.MarkLast("Selected", $"{target.Display}. Click the name to find it. {chain.Match}.");
        }

        static string KindCount(PrepareTargetKind kind, int count)
        {
            switch (kind)
            {
                case PrepareTargetKind.ModelAsset: return $"{count} FBX";
                case PrepareTargetKind.PrefabAsset: return MeshValidation.Plural(count, "prefab", "prefabs");
                default: return MeshValidation.Plural(count, "scene object", "scene objects");
            }
        }

        static string KindName(PrepareTargetKind kind)
        {
            switch (kind)
            {
                case PrepareTargetKind.ModelAsset: return "FBX";
                case PrepareTargetKind.PrefabAsset: return "Prefab";
                default: return "Scene object";
            }
        }

        static void Ping(PrepareTarget target)
        {
            var obj = target.SceneObject != null ? target.SceneObject : AssetDatabase.LoadMainAssetAtPath(target.AssetPath);
            if (obj != null) EditorGUIUtility.PingObject(obj);
        }

        void DrawSteps()
        {
            for (int i = 0; i < stepRows.Count; i++) DrawStep(i, stepRows[i]);
            if (!UiSection.Fold("Prepare.StepsHelp", "What the Steps Do", false)) return;
            for (int i = 0; i < stepRows.Count; i++) UiStatus.Note($"{i + 1} {stepRows[i].name}. {stepRows[i].purpose}");
        }

        // A step on one line: its tick, what it does to this selection, and a way to turn it on where the recipe has it off.
        void DrawStep(int index, StepRow step)
        {
            // Off for every model a recipe takes: a tick would promise a step that does not run.
            bool offered = selection.Count == 0 ? !step.offAtFirst : step.on > 0;
            bool ticked = offered && !leftOut.Contains(step.name);
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(!offered))
                {
                    bool now = UiFields.Tick($"{index + 1}  {step.name}", step.purpose + "\n\n"
                        + (offered ? "Untick to leave it out of Preview and of the next Apply; it is ticked again after that. The recipe stays as it is."
                            : step.offAtFirst ? "It is off at first. Once a model is selected, Turn On stands beside it and turns it on in the model's recipe."
                            : withRecipe == 0 ? "It runs once a recipe takes the selection." : "It is off in the recipe."), ticked, UiTheme.CheckNameWidth);
                    if (now != ticked)
                    {
                        if (now) leftOut.Remove(step.name);
                        else leftOut.Add(step.name);
                    }
                }
                UiStatus.Note(StepWords(step, ticked));
                GUILayout.FlexibleSpace();
                if (step.off.Count > 0 && withRecipe > 0 && UiActions.Row("Turn On", TurnOnTooltip(step), UiTheme.RowWideButtonWidth))
                    Later(() => TurnOn(step));
            }
            if (ticked && step.name == ColliderStep.StepName && NeedsPrefab)
                UiStatus.Line(UiState.Warning, $"Needs {stepRows.FindIndex(s => s.name == PrefabStep.StepName) + 1} {PrefabStep.StepName}: an FBX keeps its colliders in its prefab.");
        }

        string StepWords(StepRow step, bool ticked)
        {
            if (selection.Count == 0) return step.does;
            if (withRecipe == 0) return "no recipe takes the selection";
            if (step.on == 0) return step.off.Count == 1 ? $"off in the recipe '{step.off[0].name}'" : "off in the recipes";
            if (!ticked) return "left out up to the next Apply";
            return step.on < withRecipe ? $"{step.does} (on for {step.on} of {withRecipe})" : step.does;
        }

        static string TurnOnTooltip(StepRow step)
            => $"Turns {step.name} on in {(step.off.Count == 1 ? "the recipe" : "the recipes")} {string.Join(", ", step.off.Select(r => $"'{r.name}'"))}, for every model "
                + "it takes from now on. Its settings are under Edit Recipes…\n\n" + step.purpose;

        void TurnOn(StepRow step)
        {
            foreach (var recipe in step.off) recipe.Turn(step.name, true);
            leftOut.Remove(step.name);
            MeshLabProjectSettings.SaveAndTell();
        }

        // Colliders of an FBX go into the prefab step 9 makes: without that step there is nowhere to put them.
        bool NeedsPrefab => selection.Any(s => s.target.Kind == PrepareTargetKind.ModelAsset && s.chain.Recipe != null
            && s.chain.Recipe.colliders && (!s.chain.Recipe.prefab || leftOut.Contains(PrefabStep.StepName)));

        // ── Preview and Apply, in view under the column ──

        void DrawActions()
        {
            UiSection.Gap();
            string blocked = selection.Count == 0 ? NothingSelected : withRecipe == 0 ? NoRecipe : JobBlockedBy;
            DrawLeftOut();
            if (blocked == null) DrawWrites();
            if (UiActions.Button("Preview", "Shows what Apply would do, model by model. Changes nothing.", UiRole.Check, blocked))
                Later(() => StartRun(false));
            if (UiActions.Primary("Apply", "Makes the changes: in the FBX files, their import settings and the prefabs. It asks before it replaces an FBX.\n\n"
                    + "An error that Fix, Preset or UV2 can cure is checked again after them; any other error stops Apply before a file is written.", blocked, UiRole.Overwrite))
                Later(() => StartRun(true));
            UiSection.Gap();
        }

        void DrawLeftOut()
        {
            var without = stepRows.Where(s => s.on > 0 && leftOut.Contains(s.name)).Select(s => s.name).ToList();
            if (without.Count == 0) return;
            using (new EditorGUILayout.HorizontalScope())
            {
                UiStatus.Line(UiState.Warning, "Without: " + string.Join(", ", without));
                // Off with the ticks: the run under way goes without these steps to its end.
                if (UiActions.Row("Tick Again", "Puts these steps back into the runs.", UiTheme.RowLabelWidth, blockedBy: Busy ? JobBlockedBy : null)) leftOut.Clear();
            }
        }

        // What an Apply writes, as far as a preview has shown it.
        void DrawWrites()
        {
            if (PreviewHolds) UiStatus.Line(writes.Files ? UiState.Warning : UiState.NotRun, writes.Words());
            else UiStatus.Note("Apply previews first, and asks before it replaces an FBX file.");
            UiLandmarks.MarkLast("What Apply writes", "What a press on Apply would write, and whether Undo takes it back.");
        }

        // ── The runs: the tab's job, a target a step ──

        void StartRun(bool apply)
        {
            ReadSelection();
            CheckStale();
            if (withRecipe == 0) return;
            if (apply && PreviewHolds)
            {
                AskAndApply();
                return;
            }
            // Each target with its chain as this run takes it: the steps unticked left out.
            var targets = selection.Select(picked => (picked.target, picked.chain.Without(leftOut, OffThisRun))).ToList();
            RunOver(targets, "Preview", false, leftOut, outcome =>
            {
                if (apply && outcome == UiJobOutcome.Done) Later(ApplyWhatWasLookedAt);
            });
        }

        // The Apply a preview was made for goes on only while what the preview read still stands: a recipe edited or an FBX
        // exported meanwhile would be written over by a plan that knows nothing of it.
        void ApplyWhatWasLookedAt()
        {
            CheckStale();
            if (stale == null)
            {
                AskAndApply();
                return;
            }
            afterwards = $"Nothing was applied: {stale} while Prepare looked at the models. Press Apply again.";
            UvtLog.Warn($"[{PrepareRunner.Tag}] {afterwards}");
            Repaint();
        }

        // Applies what the preview on screen planned, once the FBX files it would replace are agreed to.
        void AskAndApply()
        {
            var targets = writes.Agreed(run.targets);
            if (targets.Count == 0) return;
            // The steps the preview went without, which its chains go without too.
            var without = run.leftOut;
            // Of the selection the preview was made over: another may have been made while it ran.
            RunOver(targets, "Apply", true, without, outcome =>
            {
                // Left out up to this Apply: a step forgotten here would be missing from every later batch.
                if (outcome == UiJobOutcome.Done) leftOut.ExceptWith(without);
            }, about: run.selection);
        }

        // One target after another (PrepareJob.Targets): the editor has a frame between two steps, and a cancel stops at
        // the next one; stopped on the way, the target in flight gives the run as far as it came. The targets' chains are
        // without the steps of `without`, and were made just now or still hold (CheckStale): the run's stamp is taken here.
        // `about` is the selection it was asked for over: the one of this moment when none is given.
        void RunOver(List<(PrepareTarget target, PrepareChain chain)> targets, string what, bool apply, ICollection<string> without,
            Action<UiJobOutcome> over = null, bool whole = true, ICollection<string> about = null)
        {
            var reached = new List<PrepareResult>();
            var request = new Shown
            {
                what = what, preview = !apply, whole = whole, targets = targets, stamp = new PrepareRunStamp(targets),
                selection = new HashSet<string>(about ?? selectionKeys, StringComparer.Ordinal), leftOut = new HashSet<string>(without, StringComparer.Ordinal),
            };
            bool started = Run(new UiJob(apply ? PrepareJob.ApplyTitle : PrepareJob.PreviewTitle)
                .InSlices(apply ? "Applying the recipes" : "Looking at the models", () => PrepareJob.Targets(targets, apply, result =>
                {
                    result.Log();
                    reached.Add(result);
                }))
                .Then((outcome, error) =>
                {
                    ShowRun(request, reached, outcome);
                    over?.Invoke(outcome);
                }));
            if (!started) UvtLog.Warn($"[{PrepareRunner.Tag}] {what} was not started: {JobBlockedBy ?? "another operation holds the editor"}");
        }

        /// <summary>A run whose result the pane shows: what it was asked for, and what it was read from.</summary>
        sealed class Shown
        {
            internal string what;
            internal bool preview;
            /// <summary>The recipes' whole chains ran, less the steps left out; false for a run of the checks alone.</summary>
            internal bool whole;
            internal List<(PrepareTarget target, PrepareChain chain)> targets;
            /// <summary>The selection it was started over, and the steps left out of it.</summary>
            internal HashSet<string> selection, leftOut;
            /// <summary>The recipes and files as they were when the chains were made.</summary>
            internal PrepareRunStamp stamp;
            internal UiJobOutcome outcome;
        }

        // The run on screen; null before the first.
        Shown run;
        // What an Apply of the preview on screen writes.
        PrepareWrites writes = PrepareWrites.Of(null);
        // What changed since the run on screen was made, in words; null while it holds.
        string stale;

        void CheckStale() => stale = run?.stamp.Changed();

        bool OfThisSelection => run != null && run.selection.SetEquals(selectionKeys);

        // The preview on screen is of this selection as it stands, all of it (one made after an Apply is of the models that
        // Apply took), with the steps ticked now: an Apply does what it says.
        bool PreviewHolds => run != null && run.preview && run.whole && run.outcome == UiJobOutcome.Done && stale == null
            && OfThisSelection && run.targets.Count == selection.Count && run.leftOut.SetEquals(leftOut);
    }
}
