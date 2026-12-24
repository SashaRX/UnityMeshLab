// PrepareTool.Results.cs — what the last run of the Prepare tab came to: its headline (PrepareSummary.Headline), whether
// it is still about the selection and the files as they are, and the models. One is shown as its block, a row per step
// with its report's lines under it; several as a table, a row per model and a column per step (PrepareSummary), ordered
// by any column, the picked row's block under it, and the table saved as CSV.
//
// A plan is never shown as done: a step that would change something has the sign of what has not run and says "would
// change", also in an Apply that was stopped. A step that ran and found nothing has the green tick; the skip sign is
// only for one that did not run. Under a warning or an error stands why it matters and how it is fixed (PrepareHelp),
// and, for an error of Validate, the way to the recipe's requirement that made it one; once for the lines of one check.

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal sealed partial class PrepareTool
    {
        // A step's name beside its fold arrow in a result, a line's level in words, and a line under its step.
        const float StepWidth = UiTheme.CheckNameWidth, LevelWidth = UiTheme.RowLabelWidth, LineIndent = 2f * UiTheme.StateIconWidth;

        readonly Dictionary<string, bool> openRows = new Dictionary<string, bool>(StringComparer.Ordinal);
        List<PrepareResult> results = new List<PrepareResult>();
        string headline, afterwards;
        // The run as one table, its rows as the user ordered them, and the row whose block is shown under it.
        PrepareSummary summary = PrepareSummary.Of(Array.Empty<PrepareResult>());
        readonly List<PrepareSummary.Row> listed = new List<PrepareSummary.Row>();
        UiSort tableSort;
        PrepareSummary.Row pickedRow;
        Vector2 tableScroll, pickedScroll, resultScroll;
        float tableViewHeight;
        const string TableKey = "Prepare.Table", TableKeys = "Prepare.Table";
        const string TargetTitle = "Model", ResultTitle = "Result";

        // What the run did, also when it was cancelled or failed on the way: the models it did not come to have a row too.
        void ShowRun(Shown shown, List<PrepareResult> reached, UiJobOutcome outcome)
        {
            run = shown;
            run.outcome = outcome;
            // An Apply wrote the files itself. What else changed while the run went on, a recipe or a file, is told at once.
            if (!shown.preview) run.stamp.TakeFiles();
            CheckStale();
            results = shown.targets.Select(t => reached.FirstOrDefault(r => r.Target == t.target) ?? PrepareResult.NotReached(t.target, t.chain)).ToList();
            writes = PrepareWrites.Of(shown.preview ? results : null);
            headline = PrepareSummary.Headline($"{shown.what} at {DateTime.Now:HH:mm:ss}", shown.targets.Count, outcome, results, shown.preview);
            afterwards = shown.preview ? null : Afterwards(shown);
            summary = PrepareSummary.Of(results);
            // The first model that asks for a look: an error, then a warning; else the first.
            pickedRow = summary.rows.FirstOrDefault(r => r.overall == PrepareSummary.Cell.Error)
                ?? summary.rows.FirstOrDefault(r => r.overall == PrepareSummary.Cell.Warning)
                ?? summary.rows.FirstOrDefault();
            OrderTable();
            openRows.Clear();
            HideFinding();   // the run may have changed the mesh it was drawn from
            ReadSelection();
            Repaint();
        }

        // What the user has to know once an Apply is over: what a later export does to it, and which steps it went without.
        string Afterwards(Shown shown)
        {
            var words = new List<string>();
            if (results.Any(r => r.Steps.Any(s => s.Made && s.Changes && (s.Step is FixStep || s.Step is LodStep || s.Step is CollisionStep))))
                words.Add("What was written into the FBX is lost when the model is exported again over it: run Prepare again then.");
            var without = stepRows.Where(s => shown.leftOut.Contains(s.name)).Select(s => s.name).ToList();
            if (without.Count > 0) words.Add($"Left out of this run: {string.Join(", ", without)}.");
            return words.Count == 0 ? null : string.Join(" ", words);
        }

        void DrawResultPane()
        {
            if (run == null || results.Count == 0)
            {
                if (Busy) UiEmptyState.Draw("Running…", "The result appears here when the run is over. The editor stays usable meanwhile.");
                else UiEmptyState.Draw("No result yet", "Select models and press Preview: it lists what each of them needs and changes nothing. Apply then makes the changes.");
                return;
            }
            UiStatus.Line(RunState(), headline);
            if (!OfThisSelection) UiStatus.Line(UiState.Stale, $"Result of an earlier selection: {PrepareRunStamp.Named(results.Select(r => r.Target.Name).ToList())}.");
            if (stale != null) UiStatus.Line(UiState.Stale, $"Out of date: {stale} since. Press Preview to look again.");
            UiStatus.Note(afterwards);
            if (results.Count == 1)
            {
                DrawScrolled(ref resultScroll, () => DrawResult(0, results[0]));
                return;
            }
            // Stacked under the settings the whole tab scrolls: the table, then the picked model's block.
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

        // ── The table of a run over several models: a row per model, a column per step it took ──

        float cellWidth, wordWidth;

        void DrawTable()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                UiStatus.Note($"{summary.Count(PrepareSummary.Cell.Warning)} with warnings, {summary.Count(PrepareSummary.Cell.Error)} with errors. Pick a row for its report.");
                GUILayout.FlexibleSpace();
                if (UiActions.Row("Save CSV…", "Saves the table as a CSV file for a spreadsheet: a row per model, what each step came to and what it found.",
                        UiTheme.RowWideButtonWidth))
                    Later(SaveTable);
            }
            wordWidth = EditorStyles.label.CalcSize(UiContent.Temp(PrepareSummary.WordOf(PrepareSummary.Cell.WouldChange), null)).x;
            cellWidth = CellWidth(summary.steps.Count + 1, wordWidth);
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
            bool picked = row == pickedRow;
            using (var scope = UiList.Row(picked, EditorWindow.focusedWindow is UvToolHub))
            {
                if (UiList.Pressed(TableKeys, scope.rect)) Pick(row);
                if (GUILayout.Button(new GUIContent(row.Name, row.result.Target.Display), EditorStyles.label, GUILayout.MinWidth(UiTheme.NumberWidth), GUILayout.ExpandWidth(true)))
                {
                    UiKeys.Claim(TableKeys);
                    Pick(row);
                }
                DrawCell(row.overall, row.Word, row.result.State(), picked);
                for (int c = 0; c < row.cells.Length; c++) DrawCell(row.cells[c], PrepareSummary.WordOf(row.cells[c]), row.words[c], picked);
            }
        }

        // After the event: the picked row's block stands under the table, and one with more lines than the block laid out
        // for this event would ask for controls the layout has no place for.
        void Pick(PrepareSummary.Row row) => Later(() =>
        {
            pickedRow = row;
            Repaint();
        });

        // The width of a state column: a word's where the pane holds every column at it, else narrower down to the state's
        // icon, so that every step's column and its header stay in the pane (a name keeps a number's width at least).
        static float CellWidth(int count, float word)
        {
            float room = UiColumns.ResultWidth - UiTheme.NumberWidth - GUI.skin.verticalScrollbar.fixedWidth;
            return Mathf.Clamp(room / Mathf.Max(1, count), UiTheme.StateIconWidth, word);
        }

        // A cell in its word, or as its icon (the word first in the tooltip) where the column is narrower than a word.
        void DrawCell(PrepareSummary.Cell cell, string word, string words, bool picked)
        {
            var state = CellState(cell);
            if (cellWidth >= wordWidth) UiStatus.Text(state, word, cellWidth, words, picked);
            else UiStatus.Text(state, UiTheme.Glyph(state), cellWidth, word + "\n" + words, picked);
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

        // Done and found nothing: the green tick; planned: the sign of what has not run; left out: the skip sign.
        static UiState CellState(PrepareSummary.Cell cell)
        {
            switch (cell)
            {
                case PrepareSummary.Cell.Unchanged: case PrepareSummary.Cell.Changed: return UiState.Ok;
                case PrepareSummary.Cell.WouldChange: return UiState.NotRun;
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
            UvtLog.Info($"[{PrepareRunner.Tag}] table of {MeshValidation.Plural(summary.rows.Count, "model", "models")} saved: {path}");
        }

        // The run as one state: an error or a warning of any model first, then what is still to be done.
        UiState RunState()
        {
            var states = summary.rows.Select(r => CellState(r.overall)).ToList();
            foreach (var state in new[] { UiState.Error, UiState.Warning, UiState.NotRun, UiState.Ok })
                if (states.Contains(state)) return state;
            return UiState.Skipped;
        }

        static UiState StepState(PrepareStepResult step)
            => step.Skipped != null ? UiState.Skipped : CellState(PrepareSummary.Of(step.Report.Level, step.Made));

        void DrawResult(int index, PrepareResult result)
        {
            UiSection.Draw(null, () =>
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    UiStatus.Icon(CellState(summary.rows[index].overall));
                    if (GUILayout.Button(new GUIContent(result.Target.Name, result.Target.Display), EditorStyles.boldLabel)) Ping(result.Target);
                    GUILayout.FlexibleSpace();
                }
                // The steps' rows below have the names of the ticks in the column: the guide tells them apart by this title.
                int block = UiLandmarks.MarkLast("What was found", "What the run found on this model, a row for each step.");
                // A line of its own: why an Apply stopped is a sentence.
                UiStatus.Note(char.ToUpperInvariant(result.State()[0]) + result.State().Substring(1) + ".");
                if (result.Target.Kind == PrepareTargetKind.SceneObject && result.Steps.Any(s => s.Step is IImporterStep && s.Changes && s.Made))
                    UiStatus.Line(UiState.Warning, "Undo takes back the object, not its FBX: the model's file or its import settings were changed too.");
                if (result.Recipe != null) UiStatus.Note(result.Recipe);
                for (int s = 0; s < result.Steps.Count; s++) DrawStepRow($"{index}/{s}", s, result.Steps[s], result);
                UiLandmarks.Ends(block);
            });
        }

        void DrawStepRow(string key, int index, PrepareStepResult step, PrepareResult result)
        {
            bool hasLines = step.Skipped == null && step.Report.Lines.Count > 0;
            if (!openRows.TryGetValue(key, out bool open)) open = step.Report.Level >= PrepareLevel.Warning;
            using (new EditorGUILayout.HorizontalScope())
            {
                UiStatus.Icon(StepState(step));
                string title = $"{index + 1}  {step.Step.Name}";
                var rect = GUILayoutUtility.GetRect(StepWidth, EditorGUIUtility.singleLineHeight, GUILayout.Width(StepWidth));
                if (hasLines) open = UiSection.Foldout(rect, open, new GUIContent(title), EditorStyles.foldout);
                else EditorGUI.LabelField(rect, title);
                UiLandmarks.Mark(title, step.Step.Purpose, rect);
                UiStatus.Note(step.Summary);
            }
            openRows[key] = open;
            if (!hasLines || !open) return;
            foreach (var (line, last) in PrepareHelp.ByCheck(step.Report.Lines)) DrawLine(line, last, step, result);
        }

        // `last` of the lines of its check: what they share, why it matters and the recipe's rule, stands once, under it.
        void DrawLine(PrepareLine line, bool last, PrepareStepResult step, PrepareResult result)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Space(LineIndent);
                UiStatus.Text(CellState(PrepareSummary.Of(line.level, step.Made)), PrepareReport.Word(line.level, step.Made), LevelWidth);
                // What is of the line stands close under its words, the gap past it: it reads as this line's, not the next one's.
                using (new EditorGUILayout.VerticalScope())
                {
                    UiStatus.Note($"{line.subject} — {line.check}: {line.message}");
                    foreach (string detail in line.details) UiStatus.Note(detail);
                    DrawHint(line, last, result.Target);
                    if (last && line.level == PrepareLevel.Error && step.Step is ValidateStep checks) DrawRule(line, checks.Requirements);
                }
            }
            if (last && (line.level >= PrepareLevel.Warning || line.details.Count > 0)) GUILayout.Space(UiTheme.SectionGap);
        }

        // A warning or an error says, under its message, why it matters and how it is fixed
        // (PrepareHelp); a mesh finding has a button that draws its faces, edges or vertices on
        // the model in the Scene view and frames them (FindingGeometry).
        void DrawHint(PrepareLine line, bool last, PrepareTarget target)
        {
            if (line.level < PrepareLevel.Warning) return;
            string why = last && PrepareHelp.TryGet(line.check, out var hint) ? hint.Why : null;
            bool draws = FindingGeometry.Draws(line.check);
            if (why == null && !draws) return;
            using (new EditorGUILayout.HorizontalScope())
            {
                UiStatus.Note(why);
                if (last && line.check == ModelRequirements.LightmapUvCheck && UiActions.Row("Move UVs In",
                        "Moves the lightmap UVs that lie outside [0,1] onto its edge, in the model's FBX, and previews again. It asks before the file is replaced; there is no Undo.\n\n"
                        + "For UVs a little outside. Far outside, their faces are squashed onto the edge: make a new layout in UV2 Transfer instead.",
                        UiTheme.RowLabelWidth, UiRole.Overwrite, JobBlockedBy))
                    Later(() => MoveUvsIn(target));
                if (!draws) return;
                // A subject is a path within its target: two instances of one model have the same.
                string key = TargetKey(target) + "|" + line.subject + "|" + line.check;
                bool drawn = shownKey == key;
                if (!UiActions.Row(drawn ? "Hide" : "Show in Scene", "Draws the faces, edges or vertices this finding is about on the object, and frames them in the Scene view.",
                        UiTheme.RowLabelWidth, UiRole.Neutral, target.Kind == PrepareTargetKind.SceneObject ? null : OnlyInAScene))
                    return;
                if (drawn) Later(HideFinding);
                else Later(() => ShowFinding(key, target, line));
            }
        }

        // An error is one by the recipe's requirement of that name: a project that does not hold to it says so there.
        void DrawRule(PrepareLine line, ModelRequirements requirements)
        {
            // The default requirements of a model no recipe takes are nobody's to change.
            var recipe = MeshLabProjectSettings.Instance.recipes?.Find(r => r != null && r.requirements == requirements);
            string rule = ModelRequirements.RowOf(line.check)?.Check;
            if (rule == null || recipe == null) return;
            using (new EditorGUILayout.HorizontalScope())
            {
                UiStatus.Note($"Not a rule of your project? Set '{rule}' to Warning in the recipe.");
                if (UiActions.Row("Open Recipe", $"Opens the recipe's requirements in Project Settings, where '{rule}' is Off, Warning or Error.", UiTheme.RowLabelWidth))
                    Later(() => MeshLabProjectSettingsPage.OpenRequirements(recipe));
            }
        }

        // The Fix step's move for this one model, asked for by hand: whatever the recipe's limit and whether or not the
        // recipe has the step on. The tab's job: the FBX written in steps (the file loaded on a worker), then the
        // results' models previewed again, one a step, by the recipes as they are then.
        void MoveUvsIn(PrepareTarget target)
        {
            var step = new FixStep(float.MaxValue, ModelFixes.LightmapUv);
            var context = new PrepareContext(target, target.SceneObject, target.Kind == PrepareTargetKind.SceneObject);
            string skipped = step.SkipReason(context);
            if (skipped != null)
            {
                UvtLog.Warn($"[{PrepareRunner.Tag}] {target.Display}: the lightmap UVs were not moved: {skipped}");
                return;
            }
            var picked = FbxOverwritePrompt.Ask("Lightmap UV: Overwrite FBX", "the lightmap UVs outside [0,1], moved onto its edge. There is no Undo",
                new[] { (target.ModelPath, -1, "lightmap UVs moved into [0,1]") }, partial: false);
            if (picked.Count == 0) return;
            var again = run;
            var kept = results.ToList();
            // Of the run on screen until the second look begins: a move that stops before it leaves that run, and what changed since.
            var targets = again.targets;
            var stamp = again.stamp;
            var previews = new List<PrepareResult>();
            IEnumerator<float> Move()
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
                .InSlices("Moving lightmap UVs into [0,1]", Move)
                .InSlices("Previewing again", () =>
                {
                    targets = again.targets.Select(t => (t.target, ChainAgain(again, t.target))).ToList();
                    stamp = new PrepareRunStamp(targets);
                    return PrepareJob.Targets(targets, false, result =>
                    {
                        result.Log();
                        previews.Add(result);
                    });
                })
                .Then((outcome, error) =>
                {
                    // Cancelled or failed on the way, or a scene object gone since: a row not reached keeps its last result.
                    previews.AddRange(kept.Where(last => previews.All(p => p.Target != last.Target)));
                    ShowRun(new Shown
                    {
                        what = "Preview", preview = true, whole = again.whole, targets = targets, stamp = stamp, selection = again.selection, leftOut = again.leftOut,
                    }, previews, outcome);
                }));
        }

        // A target's chain by its recipe as it is now, for a run like the one given: without the same steps, or the checks alone.
        static PrepareChain ChainAgain(Shown like, PrepareTarget target)
        {
            var chain = PrepareRunner.Chain(target);
            return like.whole ? chain.Without(like.leftOut, OffThisRun) : chain.ChecksOnly();
        }
    }
}
