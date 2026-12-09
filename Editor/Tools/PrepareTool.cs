// PrepareTool.cs — the Prepare tab: the prepare chain (PrepareRunner) over the models, prefabs
// and scene objects selected in the Project window or a scene. The settings column holds the
// selection with the recipe each target takes, a box per step of the chain (what it does, and
// whether it runs this time: a run's choice, the recipes stay as they are, Edit Recipes opens
// them in Project Settings), and Preview and Apply. Preview plans the chain and changes nothing.
// Apply makes the changes, an Error in a plan blocking it. Both are the tab's job, a target a
// step. The result pane shows a run over one target as its block, a row per step with its report's lines under
// it; a run over several as one table, a row per target and a column per step (PrepareSummary), ordered by any
// column, the picked row's block under it, and the table saved as CSV.

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    [MeshLabTool("prepare", MeshLabLibraries.Hierarchy, MeshLabLibraries.Assets)]
    internal sealed class PrepareTool : MeshLabTab, IUvToolFullWindow
    {
        const string OffThisRun = "off for this run";
        const string ColumnsKey = "Prepare.Columns";
        const string About = "Checks the selected models, prefabs and scene objects against their recipe and makes them ready: "
            + "the fixes in the FBX, the importer, materials, collision where the recipe asks for it, colliders, the prefab.";
        const string NothingSelected = "Select FBX models, prefabs or scene objects in the Project window or a scene.";
        // A step's name beside its fold arrow in a result, a line's level in words, a line under its step, and how
        // many of a long selection the column lists.
        const float StepWidth = UiTheme.CheckNameWidth, LevelWidth = UiTheme.NumberWidth, LineIndent = 2f * UiTheme.StateIconWidth;
        const int MaxListed = 12;

        readonly HashSet<string> offThisRun = new HashSet<string>(StringComparer.Ordinal);
        readonly Dictionary<string, bool> openRows = new Dictionary<string, bool>(StringComparer.Ordinal);
        List<(PrepareTarget target, PrepareChain chain)> selection = new List<(PrepareTarget, PrepareChain)>();
        List<PrepareResult> results = new List<PrepareResult>();
        // The run as one table, its rows as the user ordered them, and the row whose block is shown under it.
        PrepareSummary summary = PrepareSummary.Of(Array.Empty<PrepareResult>());
        readonly List<PrepareSummary.Row> listed = new List<PrepareSummary.Row>();
        UiSort tableSort;
        PrepareSummary.Row pickedRow;
        Vector2 tableScroll, pickedScroll;
        float tableViewHeight;
        const string TableKey = "Prepare.Table", TableKeys = "Prepare.Table";
        const string TargetTitle = "Target", ResultTitle = "Result";
        IReadOnlyList<IPrepareStep> chainSteps;
        string resultTitle;
        Vector2 settingsScroll, resultScroll;

        public override string ToolName => "Prepare";
        public override string ToolId => "prepare";
        public override int ToolOrder => 46;

        protected override void OnActivated()
        {
            Listen(OnSelectionChanged, true);
            ReadSelection();
        }

        // A run in flight goes on behind the next tab: it took its targets when it started.
        protected override void OnDeactivating() => Listen(OnSelectionChanged, false);

        // The steps edit through the runner; the scene view only shows a finding asked for (Show in Scene).
        public override void OnSceneGUI(SceneView sv)
        {
            if (Event.current.type == EventType.Repaint) DrawFinding();
        }

        // The tab follows the selection and the recipes; their events are static.
        static void Listen(Action handler, bool on)
        {
            if (on)
            {
                Selection.selectionChanged += handler;
                MeshLabProjectSettings.Changed += handler;
            }
            else
            {
                Selection.selectionChanged -= handler;
                MeshLabProjectSettings.Changed -= handler;
            }
        }

        void OnSelectionChanged()
        {
            ReadSelection();
            Repaint();
        }

        // The selected targets and their chains; the chain's steps (names, purposes) from the first, else a recipe's.
        void ReadSelection()
        {
            selection = PrepareTarget.FromSelection().Select(t => (t, PrepareRunner.Chain(t))).ToList();
            chainSteps = selection.Count > 0 ? selection[0].chain.Steps : new PrepareRecipe { colliderSurfaces = false }.Steps();
        }

        public void OnDrawWindowContent() => UiColumns.Draw(ColumnsKey, ref settingsScroll, DrawChainColumn, DrawResultPane);

        // ── The settings column: what is selected, the steps of this run, Preview and Apply ──

        void DrawChainColumn()
        {
            UiStatus.Note(About);
            using (new EditorGUI.DisabledScope(Busy))
            {
                DrawSelection();
                UiSection.Gap();
                for (int i = 0; i < chainSteps.Count; i++) DrawStep(i, chainSteps[i]);
            }
            UiSection.Gap();
            DrawActions();
            UiSection.Gap();
            if (UiActions.Button("Edit Recipes…", "Open the recipes in Project Settings ▸ Mesh Lab: the steps, their settings and the requirements Validate checks."))
                SettingsService.OpenProjectSettings("Project/Mesh Lab");
        }

        void DrawSelection()
        {
            if (selection.Count == 0)
            {
                UiEmptyState.Draw("Nothing selected", NothingSelected);
                return;
            }
            UiSection.Draw("Selected: " + SelectionName(), () =>
            {
                foreach (var (target, chain) in selection.Take(MaxListed)) DrawTarget(target, chain);
                if (selection.Count > MaxListed)
                    UiStatus.Note($"… and {selection.Count - MaxListed} more.");
                int without = selection.Count - WithRecipe;
                if (without > 0)
                    UiStatus.Line(UiState.Warning, $"{without} of {selection.Count} with no recipe: no step runs on {(without == 1 ? "it" : "them")}.",
                        "A recipe takes a target by its name or folder. Add one in Edit Recipes…");
            }, "What the chain runs on: the selection in the Project window or a scene, each with the recipe it takes.");
        }

        static void DrawTarget(PrepareTarget target, PrepareChain chain)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label(KindName(target.Kind), EditorStyles.miniLabel, GUILayout.Width(UiTheme.RowLabelWidth));
                if (GUILayout.Button(new GUIContent(target.Name, target.Display), EditorStyles.label)) Ping(target);
                GUILayout.FlexibleSpace();
                UiStatus.Line(chain.Recipe != null ? UiState.Ok : UiState.Skipped, chain.Recipe != null ? chain.Recipe.name : "no recipe", chain.Match);
            }
        }

        string SelectionName()
        {
            var kinds = selection.GroupBy(s => s.target.Kind).Select(g => KindCount(g.Key, g.Count()));
            return string.Join(", ", kinds);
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

        // A step of the chain: whether it runs this time, what it does, and what the selection's recipes say of it.
        void DrawStep(int index, IPrepareStep step)
        {
            UiSection.Draw(null, () =>
            {
                bool on = !offThisRun.Contains(step.Name);
                bool next = EditorGUILayout.ToggleLeft(new GUIContent($"{index + 1}  {step.Name}",
                    "Run this step this time; the recipes are unchanged."), on, EditorStyles.boldLabel);
                if (next != on)
                {
                    if (next) offThisRun.Remove(step.Name);
                    else offThisRun.Add(step.Name);
                }
                UiStatus.Note(step.Purpose);
                if (selection.Count > 0)
                    UiStatus.Line(next ? StepState(index) : UiState.Skipped, next ? InRecipes(index) : "Off for this run.");
            });
        }

        int OnInRecipes(int index) => selection.Count(s => index < s.chain.Steps.Count && !(s.chain.Steps[index] is SkippedStep));

        // The targets a recipe takes: a step's line counts these, the rest are named once under the selection.
        int WithRecipe => selection.Count(s => s.chain.Recipe != null);

        // On for every target a recipe takes, for some, or for none: a step no recipe runs is not this run's to turn on.
        UiState StepState(int index)
        {
            int on = OnInRecipes(index);
            if (on == 0) return UiState.Skipped;
            return on >= WithRecipe ? UiState.Ok : UiState.Warning;
        }

        // "On in the recipe of all 3", "On for 2 of 3; off in the recipe of the rest."
        string InRecipes(int index)
        {
            int on = OnInRecipes(index), with = WithRecipe;
            if (with == 0) return "Off: no recipe matches.";
            if (on == 0) return "Off in the recipe.";
            if (on >= with) return with == 1 ? "On in the recipe." : $"On in the recipe of all {with}.";
            return $"On for {on} of {with}; off in the recipe of the rest.";
        }

        // Preview looks, Apply is the tab's one main action. Both wait for a selection and for the job in flight.
        void DrawActions()
        {
            string blocked = selection.Count == 0 ? NothingSelected : JobBlockedBy;
            if (UiActions.Button("Preview", "Plan every step and change nothing.", UiRole.Check, blocked))
                Later(() => StartRun(false));
            if (UiActions.Primary("Apply", "Make the changes; an error in any step's plan blocks them.", blocked))
                Later(() => StartRun(true));
        }

        // ── The run: the tab's job, a target a step ──

        void StartRun(bool apply)
        {
            ReadSelection();
            if (selection.Count == 0) return;
            // Each target with its chain as this run takes it: the steps turned off for the run left out.
            var targets = selection.Select(picked => (picked.target, picked.chain.Without(offThisRun, OffThisRun))).ToList();
            var runs = new List<PrepareResult>();
            // One target after another (PrepareJob.Targets): the editor has a frame between two steps, and a cancel
            // stops at the next one; stopped on the way, the target in flight gives the run as far as it came.
            Run(new UiJob(apply ? PrepareJob.ApplyTitle : PrepareJob.PreviewTitle)
                .InSlices(apply ? "Applying the chain" : "Planning the chain", () => PrepareJob.Targets(targets, apply, result =>
                {
                    result.Log();
                    runs.Add(result);
                }))
                .Then((outcome, error) => ShowRun(runs, apply ? "Apply" : "Preview", outcome)));
        }

        // What the run did, also when it was cancelled or failed on the way: the targets it reached.
        void ShowRun(List<PrepareResult> runs, string what, UiJobOutcome outcome)
        {
            results = runs;
            summary = PrepareSummary.Of(runs);
            // The first target that asks for a look: an error, then a warning; else the first.
            pickedRow = summary.rows.FirstOrDefault(r => r.overall == PrepareSummary.Cell.Error)
                ?? summary.rows.FirstOrDefault(r => r.overall == PrepareSummary.Cell.Warning)
                ?? summary.rows.FirstOrDefault();
            OrderTable();
            openRows.Clear();
            HideFinding();   // the run may have changed the mesh it was drawn from
            resultTitle = $"{what} at {DateTime.Now:HH:mm:ss}" + (outcome == UiJobOutcome.Done ? "" : outcome == UiJobOutcome.Cancelled ? ", cancelled" : ", failed");
            ReadSelection();
            Repaint();
        }

        // ── The result pane: a block per target, a row per step, its lines under it ──

        void DrawResultPane()
        {
            if (results.Count == 0)
            {
                if (Busy) UiEmptyState.Draw("Running…", "The result appears when the run is over. The editor stays usable meanwhile.");
                else UiEmptyState.Draw("No result yet", "Preview the chain to see what it finds and would change, or Apply it.");
                return;
            }
            UiStatus.Line(ResultState(), $"{resultTitle}: {ResultCounts()}");
            if (results.Count == 1)
            {
                DrawScrolled(ref resultScroll, () => DrawResult(0, results[0]));
                return;
            }
            // Stacked under the settings the whole tab scrolls: the table, then the picked target's block.
            if (UiColumns.ResultStacked)
            {
                DrawTable();
                DrawPicked();
            }
            else UiSplit.Stack(TableKey, UiTheme.StackedListHeight, DrawTable, () => DrawScrolled(ref pickedScroll, DrawPicked));
        }

        // Beside the settings a pane scrolls on its own, up and down only; stacked under them the whole tab scrolls.
        static void DrawScrolled(ref Vector2 scroll, Action body)
        {
            if (UiColumns.ResultStacked)
            {
                body();
                return;
            }
            scroll = EditorGUILayout.BeginScrollView(scroll, false, false, GUIStyle.none, GUI.skin.verticalScrollbar, GUIStyle.none);
            body();
            EditorGUILayout.EndScrollView();
        }

        // ── The table of a run over several targets: a row per target, a column per step it took ──

        float cellWidth = UiTheme.NumberWidth;

        void DrawTable()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                UiStatus.Note($"{MeshValidation.Plural(summary.rows.Count, "target", "targets")}: {summary.Count(PrepareSummary.Cell.Changed)} changed, "
                    + $"{summary.Count(PrepareSummary.Cell.Warning)} with warnings, {summary.Count(PrepareSummary.Cell.Error)} with errors. Pick a row for its report.");
                GUILayout.FlexibleSpace();
                if (UiActions.Row("Save CSV…", "Save the table as a CSV file: a row per target, each step's state and what its report says.",
                        UiTheme.RowWideButtonWidth))
                    Later(SaveTable);
            }
            cellWidth = CellWidth(summary.steps.Count + 1);
            var columns = new List<(string title, float width, bool sorts)> { (TargetTitle, 0f, true), (ResultTitle, cellWidth, true) };
            columns.AddRange(summary.steps.Select(step => (step, cellWidth, true)));
            if (UiList.Header(ref tableSort, columns.ToArray()))
            {
                OrderTable();
                Repaint();
            }
            UiList.Rows(ref tableScroll, ref tableViewHeight, listed, DrawTableRow);
            var key = UiList.Keys(TableKeys, ref tableScroll, tableViewHeight, listed.Count, () => pickedRow != null ? listed.IndexOf(pickedRow) : -1, out int at);
            if (UiKeys.Moves(key) && at >= 0)
            {
                pickedRow = listed[at];
                Repaint();
            }
        }

        void DrawTableRow(PrepareSummary.Row row)
        {
            using (var scope = UiList.Row(row == pickedRow, EditorWindow.focusedWindow is UvToolHub))
            {
                if (UiList.Pressed(TableKeys, scope.rect)) pickedRow = row;
                if (GUILayout.Button(new GUIContent(row.Name, row.result.Target.Display), EditorStyles.label, GUILayout.MinWidth(UiTheme.NumberWidth), GUILayout.ExpandWidth(true)))
                {
                    UiKeys.Claim(TableKeys);
                    pickedRow = row;
                }
                DrawCell(row.overall, row.result.State());
                for (int c = 0; c < row.cells.Length; c++) DrawCell(row.cells[c], row.words[c]);
            }
        }

        // The width of a state column: a word's where the pane holds every column at it, else narrower down to the state's
        // icon, so that every step's column and its header stay in the pane (a name keeps a word's width at least).
        static float CellWidth(int count)
        {
            float room = UiColumns.ResultWidth - UiTheme.NumberWidth - GUI.skin.verticalScrollbar.fixedWidth;
            return Mathf.Clamp(room / Mathf.Max(1, count), UiTheme.StateIconWidth, UiTheme.NumberWidth);
        }

        // A cell in its word, or as its icon (the word first in the tooltip) where the column is narrower than a word.
        void DrawCell(PrepareSummary.Cell cell, string words)
        {
            var state = CellState(cell);
            if (cellWidth >= UiTheme.NumberWidth) UiStatus.Text(state, PrepareSummary.Word(cell), cellWidth, words);
            else UiStatus.Text(state, UiTheme.Glyph(state), cellWidth, PrepareSummary.Word(cell) + "\n" + words);
        }

        // The picked row's block: its steps, their lines and hints, as a run over one target shows it.
        void DrawPicked()
        {
            int index = pickedRow == null ? -1 : results.IndexOf(pickedRow.result);
            if (index < 0) UiStatus.Note("Pick a row of the table for its report.");
            else DrawResult(index, results[index]);
        }

        // The rows as the table is ordered: by a column the user clicked, rows equal in it in the run's order.
        void OrderTable()
        {
            listed.Clear();
            listed.AddRange(summary.rows);
            if (!tableSort.Active) return;
            int column;
            if (tableSort.by == TargetTitle) column = PrepareSummary.NameColumn;
            else if (tableSort.by == ResultTitle) column = PrepareSummary.ResultColumn;
            else column = summary.steps.IndexOf(tableSort.by);
            // A step this run has no column for (the table was ordered by it in an earlier run): the run's order.
            if (column == -1 && tableSort.by != TargetTitle) return;
            var order = summary.rows.Select((row, i) => (row, i)).ToDictionary(p => p.row, p => p.i);
            listed.Sort((a, b) =>
            {
                int by = tableSort.Order(PrepareSummary.Compare(a, b, column));
                return by != 0 ? by : order[a].CompareTo(order[b]);
            });
        }

        static UiState CellState(PrepareSummary.Cell cell)
        {
            switch (cell)
            {
                case PrepareSummary.Cell.Changed: return UiState.Ok;
                case PrepareSummary.Cell.Warning: return UiState.Warning;
                case PrepareSummary.Cell.Error: return UiState.Error;
                default: return UiState.Skipped;
            }
        }

        void SaveTable()
        {
            string path = UiDialogs.SaveFile("Save the Prepare table", "", "Prepare " + DateTime.Now.ToString("yyyy-MM-dd HH-mm"), "csv");
            if (string.IsNullOrEmpty(path)) return;
            WholeFile.WriteAllText(path, summary.Csv());
            UvtLog.Info($"[{PrepareRunner.Tag}] table of {MeshValidation.Plural(summary.rows.Count, "target", "targets")} saved: {path}");
        }

        UiState ResultState() => results.Select(r => r.Refused != null ? UiState.Error : LevelState(r.Level)).Aggregate(UiState.Skipped, UiStatus.Worst);

        string ResultCounts()
        {
            int blocked = results.Count(r => r.Refused != null);
            int changed = results.Count(r => r.Changes);
            return $"{MeshValidation.Plural(results.Count, "target", "targets")}, {changed} with changes, {blocked} not applied";
        }

        // A report's level as the layer's state: nothing to do, done, look at it, blocks Apply.
        static UiState LevelState(PrepareLevel level)
        {
            switch (level)
            {
                case PrepareLevel.Changed: return UiState.Ok;
                case PrepareLevel.Warning: return UiState.Warning;
                case PrepareLevel.Error: return UiState.Error;
                default: return UiState.Skipped;
            }
        }

        void DrawResult(int index, PrepareResult result)
        {
            UiSection.Draw(null, () =>
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    UiStatus.Icon(result.Refused != null ? UiState.Error : LevelState(result.Level));
                    if (GUILayout.Button(new GUIContent(result.Target.Name, result.Target.Display), EditorStyles.boldLabel)) Ping(result.Target);
                    GUILayout.FlexibleSpace();
                    if (result.Refused != null) UiStatus.Line(UiState.Error, result.State());
                    else GUILayout.Label(result.State(), EditorStyles.miniLabel);
                }
                if (result.Recipe != null) UiStatus.Note(result.Recipe);
                for (int s = 0; s < result.Steps.Count; s++) DrawStepRow($"{index}/{s}", s, result.Steps[s], result.Target);
            });
        }

        void DrawStepRow(string key, int index, PrepareStepResult step, PrepareTarget target)
        {
            bool hasLines = step.Skipped == null && step.Report.Lines.Count > 0;
            if (!openRows.TryGetValue(key, out bool open)) open = step.Report.Level >= PrepareLevel.Warning;
            using (new EditorGUILayout.HorizontalScope())
            {
                UiStatus.Icon(step.Skipped != null ? UiState.Skipped : LevelState(step.Report.Level));
                string title = $"{index + 1}  {step.Step.Name}";
                var rect = GUILayoutUtility.GetRect(StepWidth, EditorGUIUtility.singleLineHeight, GUILayout.Width(StepWidth));
                if (hasLines) open = EditorGUI.Foldout(rect, open, title, true);
                else EditorGUI.LabelField(rect, title);
                UiStatus.Note(step.Summary);
            }
            openRows[key] = open;
            if (!hasLines || !open) return;
            foreach (var line in step.Report.Lines.OrderByDescending(l => l.level)) DrawLine(line, target);
        }

        void DrawLine(PrepareLine line, PrepareTarget target)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Space(LineIndent);
                UiStatus.Text(LevelState(line.level), line.level.ToString(), LevelWidth);
                UiStatus.Note($"{line.subject} — {line.check}: {line.message}");
            }
            foreach (string detail in line.details) DrawUnderLine(() => UiStatus.Note(detail));
            DrawHint(line, target);
        }

        // Under a line's words, past its level.
        static void DrawUnderLine(Action body)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Space(LineIndent + LevelWidth + UiTheme.RowGap * 2f);
                body();
            }
        }

        // A warning or an error says, under its message, why it matters and how it is fixed
        // (PrepareHelp); a mesh finding has a button that draws its faces, edges or vertices on
        // the model in the Scene view and frames them (FindingGeometry).
        void DrawHint(PrepareLine line, PrepareTarget target)
        {
            if (line.level < PrepareLevel.Warning) return;
            bool hasHint = PrepareHelp.TryGet(line.check, out var hint);
            bool draws = FindingGeometry.Draws(line.check);
            if (!hasHint && !draws) return;
            DrawUnderLine(() =>
            {
                UiStatus.Note(hasHint ? hint.Why : "");
                if (line.check == LightmapCheck && UiActions.Row("Fix: clamp UV",
                        "Clamp the model's lightmap UVs that lie outside [0,1] onto the unit square's edge, in its FBX, now, and preview again. "
                        + "However far out they lie: far out, their faces are squashed on the edge and a repack is the better fix. "
                        + "The file's change has no Undo.", UiTheme.RowLabelWidth, UiRole.Apply, JobBlockedBy))
                    Later(() => ClampLightmap(target));
                if (!draws) return;
                // A subject is a path within its target: two instances of one model have the same.
                string key = TargetKey(target) + "|" + line.subject + "|" + line.check;
                bool shown = shownKey == key;
                if (!UiActions.Row(shown ? "Hide" : "Show in Scene", "Draw the faces, edges or vertices this finding is about on the model, and frame them in the Scene view.",
                        UiTheme.RowLabelWidth))
                    return;
                if (shown) Later(HideFinding);
                else Later(() => ShowFinding(key, target, line));
            });
        }

        const string LightmapCheck = "Lightmap UV";

        // The Fix step's clamp for this one target, asked for by hand: whatever the recipe's limit
        // and whether or not the recipe has the step on. The preview follows, on the fixed model. The
        // tab's job: the FBX write in steps (the file loaded on a worker), then the results' targets previewed again, one a step.
        void ClampLightmap(PrepareTarget target)
        {
            var step = new FixStep(float.MaxValue, ModelFixes.LightmapUv);
            var context = new PrepareContext(target, target.SceneObject, target.Kind == PrepareTargetKind.SceneObject);
            string skipped = step.SkipReason(context);
            if (skipped != null)
            {
                UvtLog.Warn($"[{PrepareRunner.Tag}] {target.Display}: the lightmap UVs were not clamped: {skipped}");
                return;
            }
            var again = results.ToList();
            var previews = new List<PrepareResult>();
            IEnumerator<float> Clamp()
            {
                var report = new PrepareReport(target.Display);
                try
                {
                    using var steps = step.ApplySteps(context, report);
                    while (steps.MoveNext()) yield return steps.Current;
                }
                finally { report.Log(FixStep.StepName); }
            }
            Run(new UiJob("Prepare: Fix")
                .InSlices("Clamping lightmap UVs into [0,1]", Clamp)
                .InSlices("Previewing again", () => PreviewAgain(again, previews))
                .Then((outcome, error) =>
                {
                    // Cancelled or failed on the way: the rows not reached keep their last result.
                    previews.AddRange(again.Skip(previews.Count));
                    ShowRun(previews, "Preview", outcome);
                }));
        }

        // The results' own targets previewed again, whatever is selected now: the row a fix was
        // asked from shows the fixed model. A scene object deleted since keeps its last result.
        IEnumerator<float> PreviewAgain(List<PrepareResult> again, List<PrepareResult> previews)
        {
            for (int i = 0; i < again.Count; i++)
            {
                var target = again[i].Target;
                if (target.Kind == PrepareTargetKind.SceneObject && target.SceneObject == null) previews.Add(again[i]);
                else
                {
                    var chain = PrepareRunner.Chain(target).Without(offThisRun, OffThisRun);
                    using (var read = ModelFileReads.Prefetch(target.ModelPath, chain, (float)i / again.Count))
                        while (read.MoveNext()) yield return read.Current;
                    var preview = PrepareRunner.Preview(target, chain);
                    preview.Log();
                    previews.Add(preview);
                }
                yield return (i + 1f) / again.Count;
            }
        }

        static string TargetKey(PrepareTarget target)
            => target.SceneObject != null ? "scene:" + target.SceneObject.GetInstanceID() : "asset:" + target.AssetPath;

        // ── A finding drawn on the model ──

        string shownKey;
        Transform shownNode;
        SkinnedMeshRenderer shownSkin;   // its pose is read again at each repaint: bones and animation previews move it
        FindingShape shownShape;
        string shownLabel;
        const int MaxDrawn = 4000;

        void HideFinding()
        {
            shownKey = null; shownNode = null; shownShape = null; shownLabel = null; shownSkin = null;
            SceneView.RepaintAll();
            Repaint();
        }

        // Selects the node the finding is about and, when it is in a scene, draws the finding on it.
        void ShowFinding(string key, PrepareTarget target, PrepareLine line)
        {
            HideFinding();
            var node = SubjectNode(target, line.subject);
            if (node == null) return;
            Selection.activeObject = node;
            EditorGUIUtility.PingObject(node);
            if (!node.scene.IsValid())
            {
                UvtLog.Info($"[{PrepareRunner.Tag}] {line.subject}: the finding is drawn on a scene object; place the model in a scene and prepare that object to see it");
                return;
            }
            var mesh = SubjectMesh(node, line.subject, out var skinned);
            if (mesh == null) return;
            var requirements = PrepareRunner.Chain(target).Recipe?.requirements;
            var readable = MeshAccess.Readable(mesh, out bool isCopy);
            FindingShape shape;
            try { shape = FindingGeometry.Build(line.check, readable, requirements); }
            finally { if (isCopy) UnityEngine.Object.DestroyImmediate(readable); }
            if (shape == null || shape.IsEmpty)
            {
                UvtLog.Info($"[{PrepareRunner.Tag}] {line.subject}: nothing of '{line.check}' is left on the mesh to draw; run Preview again");
                return;
            }
            if (skinned != null) Pose(shape, skinned);
            shownKey = key; shownNode = node.transform; shownShape = shape; shownSkin = skinned;
            shownLabel = $"{line.check}: {line.message}";
            Frame(shownNode, shape);
            SceneView.RepaintAll();
            Repaint();
        }

        // The mesh a finding is about: the node's render mesh or a collider's (a collision mesh is
        // checked too), the one the subject names when the node carries several.
        static Mesh SubjectMesh(GameObject node, string subject, out SkinnedMeshRenderer skinned)
        {
            skinned = null;
            var meshes = new List<Mesh>();
            if (node.TryGetComponent(out MeshFilter filter) && filter.sharedMesh != null) meshes.Add(filter.sharedMesh);
            if (node.TryGetComponent(out SkinnedMeshRenderer renderer) && renderer.sharedMesh != null) meshes.Add(renderer.sharedMesh);
            meshes.AddRange(node.GetComponents<MeshCollider>().Select(c => c.sharedMesh).Where(m => m != null));
            if (meshes.Count == 0) return null;
            // 'path' (mesh 'Name'): the second quoted name; without it the mesh is named as its node.
            var quoted = (subject ?? "").Split('\'');
            string name = quoted.Length > 3 ? quoted[3] : node.name;
            var mesh = meshes.FirstOrDefault(m => m.name == name) ?? meshes[0];
            if (renderer != null && renderer.sharedMesh == mesh) skinned = renderer;
            return mesh;
        }

        // A skinned mesh is drawn where it is rendered: its vertices in the current pose, not in
        // the bind pose its shared mesh holds. The bake keeps the vertex order.
        static void Pose(FindingShape shape, SkinnedMeshRenderer skinned)
        {
            var baked = new Mesh { hideFlags = HideFlags.HideAndDontSave };
            try
            {
                skinned.BakeMesh(baked, true);
                if (baked.vertexCount == shape.positions.Length) shape.positions = baked.vertices;
            }
            finally { UnityEngine.Object.DestroyImmediate(baked); }
        }

        static void Frame(Transform node, FindingShape shape)
        {
            var view = SceneView.lastActiveSceneView;
            if (view == null) return;
            bool any = false;
            var bounds = new Bounds();
            foreach (int i in shape.Vertices())
            {
                var p = node.TransformPoint(shape.positions[i]);
                if (any) bounds.Encapsulate(p);
                else { bounds = new Bounds(p, Vector3.zero); any = true; }
            }
            if (!any) return;
            // A single vertex or a sliver frames to nothing: keep some of the model around it.
            float room = Mathf.Max(bounds.size.magnitude, .25f);
            bounds.Expand(room);
            view.Frame(bounds, false);
        }

        void DrawFinding()
        {
            if (shownShape == null) return;
            if (shownNode == null) { HideFinding(); return; }
            var shape = shownShape;
            if (shownSkin != null) Pose(shape, shownSkin);
            var zTest = Handles.zTest;
            var color = Handles.color;
            Handles.zTest = UnityEngine.Rendering.CompareFunction.Always;
            Vector3 P(int i) => shownNode.TransformPoint(shape.positions[i]);
            Handles.color = PreparePalette.FindingFill;
            for (int t = 0; t + 2 < shape.triangles.Count && t < MaxDrawn * 3; t += 3)
                Handles.DrawAAConvexPolygon(P(shape.triangles[t]), P(shape.triangles[t + 1]), P(shape.triangles[t + 2]));
            Handles.color = PreparePalette.FindingLine;
            for (int t = 0; t + 2 < shape.triangles.Count && t < MaxDrawn * 3; t += 3)
                Handles.DrawAAPolyLine(2f, P(shape.triangles[t]), P(shape.triangles[t + 1]), P(shape.triangles[t + 2]), P(shape.triangles[t]));
            for (int e = 0; e + 1 < shape.edges.Count && e < MaxDrawn * 2; e += 2)
                Handles.DrawAAPolyLine(4f, P(shape.edges[e]), P(shape.edges[e + 1]));
            for (int k = 0; k < shape.points.Count && k < MaxDrawn; ++k)
            {
                var p = P(shape.points[k]);
                Handles.DotHandleCap(0, p, Quaternion.identity, HandleUtility.GetHandleSize(p) * .04f, EventType.Repaint);
            }
            Handles.Label(shownNode.position, shownLabel, EditorStyles.whiteBoldLabel);
            Handles.color = color;
            Handles.zTest = zTest;
        }

        static GameObject SubjectNode(PrepareTarget target, string subject)
        {
            // A prefab's own hierarchy, not its model's: a node may be the prefab's alone.
            string asset = target.Kind == PrepareTargetKind.PrefabAsset ? target.AssetPath : target.ModelPath ?? target.AssetPath;
            var root = target.SceneObject != null ? target.SceneObject : AssetDatabase.LoadAssetAtPath<GameObject>(asset ?? "");
            if (root == null) return null;
            string path = PrepareHelp.SubjectPath(subject);
            if (string.IsNullOrEmpty(path) || path == root.name) return root;
            var node = root.transform.Find(path);
            // A part (a LOD chain's subject) is named by its group key: its first node.
            if (node == null)
                node = root.GetComponentsInChildren<Transform>(true).FirstOrDefault(t => t != root.transform && MeshNaming.GroupKey(t.name) == path);
            return node != null ? node.gameObject : root;
        }
    }
}
