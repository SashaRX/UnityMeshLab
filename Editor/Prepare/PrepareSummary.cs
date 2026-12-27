// PrepareSummary.cs — a run over several targets as one table: a row per target, a column per step of the chain, each
// cell what the step came to for that target (left out, nothing to do, would change, changed, a warning, an error). The
// Prepare tab draws it over the picked target's report, and a batch run writes it as a CSV file (PrepareBatch
// -prepareTable). A step every target left out has no column: the table shows what the run did.
//
// The run in one sentence is Headline: the tab's line over its result, the menu's and Run on First Import's line in the
// log. What a preview found is told as what would change, never as changed. Pure data: no Unity object is read.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace SashaRX.MeshLab
{
    internal sealed class PrepareSummary
    {
        /// <summary>What a step came to for one target, in the order of how much it asks of the user.</summary>
        internal enum Cell { Skipped, Unchanged, WouldChange, Changed, Warning, Error }

        /// <summary>One target of the run.</summary>
        internal sealed class Row
        {
            internal PrepareResult result;
            /// <summary>Each column's cell, and the step's result in words (<see cref="Words"/>: a tooltip, the CSV).</summary>
            internal Cell[] cells;
            internal string[] words;
            /// <summary>The target as a whole: an Error when it was not applied.</summary>
            internal Cell overall;
            internal string Name => result.Target.Name;

            /// <summary>The Result column's word: how the target came out of the run.</summary>
            internal string Word
            {
                get
                {
                    if (!result.Reached) return "not reached";
                    if (result.NoRecipe) return "no recipe";
                    if (result.Refused == null) return WordOf(overall);
                    return result.PartlyApplied ? "in part" : "not applied";
                }
            }
        }

        /// <summary>The step names the run's targets took, in the chain's order; a step every target left out is not one.</summary>
        internal readonly List<string> steps = new List<string>();
        internal readonly List<Row> rows = new List<Row>();

        /// <summary>The table of <paramref name="results"/>, a row each in their order.</summary>
        internal static PrepareSummary Of(IReadOnlyList<PrepareResult> results)
        {
            var summary = new PrepareSummary();
            results ??= Array.Empty<PrepareResult>();
            summary.steps.AddRange(StepsTaken(results));
            foreach (var result in results) summary.rows.Add(RowOf(result, summary.steps));
            return summary;
        }

        // The steps some target took, in the chain's order (whichever target first took a step).
        static IEnumerable<string> StepsTaken(IReadOnlyList<PrepareResult> results)
        {
            var order = new Dictionary<string, int>(StringComparer.Ordinal);
            var taken = new HashSet<string>(StringComparer.Ordinal);
            foreach (var result in results)
                for (int i = 0; i < result.Steps.Count; i++)
                {
                    var step = result.Steps[i];
                    string name = step.Step.Name;
                    order[name] = order.TryGetValue(name, out int at) ? Math.Min(at, i) : i;
                    if (step.Skipped == null) taken.Add(name);
                }
            return taken.OrderBy(name => order[name]);
        }

        static Row RowOf(PrepareResult result, List<string> steps)
        {
            var row = new Row { result = result, cells = new Cell[steps.Count], words = new string[steps.Count] };
            for (int c = 0; c < steps.Count; c++)
            {
                var step = result.Steps.FirstOrDefault(s => s.Step.Name == steps[c]);
                row.cells[c] = step == null ? Cell.Skipped : Of(step);
                row.words[c] = step == null ? "not reached" : Words(step);
            }
            if (result.Refused != null) row.overall = Cell.Error;
            else if (!result.Reached || result.NoRecipe) row.overall = Cell.Skipped;
            else row.overall = Of(result.Steps.Select(LevelOf).DefaultIfEmpty(PrepareLevel.Unchanged).Max(), result.ChangesMade);
            return row;
        }

        // The level a step stands at in the run: an error that waits for another step to change the model
        // (PrepareStepResult.Deferred) stops nothing yet, so it is one to look at, as the headline counts it.
        static PrepareLevel LevelOf(PrepareStepResult step)
            => step.Deferred != null && step.Report.Level == PrepareLevel.Error ? PrepareLevel.Warning : step.Report.Level;

        /// <summary>What a step came to for its target, as a cell.</summary>
        internal static Cell Of(PrepareStepResult step) => step.Skipped != null ? Cell.Skipped : Of(LevelOf(step), step.Made);

        /// <summary>
        /// A step's result in words: its summary (with why it was left out, or why its errors wait), then each line of its
        /// report with its subject and details, one a line: what a cell's tooltip and the CSV's details column hold.
        /// </summary>
        internal static string Words(PrepareStepResult step)
        {
            var text = new StringBuilder(step.Summary);
            if (step.Skipped != null) return text.ToString();
            foreach (var line in step.Report.Lines)
            {
                text.Append('\n').Append(PrepareReport.Word(line.level, step.Made)).Append(": ");
                if (!string.IsNullOrEmpty(line.subject)) text.Append(line.subject).Append(": ");
                text.Append(line.message);
                if (line.details != null)
                    foreach (string detail in line.details) text.Append("\n  ").Append(detail);
            }
            return text.ToString();
        }

        /// <summary>A report's level as a cell; <paramref name="made"/>: whether its changes stand.</summary>
        internal static Cell Of(PrepareLevel level, bool made)
        {
            switch (level)
            {
                case PrepareLevel.Changed: return made ? Cell.Changed : Cell.WouldChange;
                case PrepareLevel.Warning: return Cell.Warning;
                case PrepareLevel.Error: return Cell.Error;
                default: return Cell.Unchanged;
            }
        }

        /// <summary>A cell in a word or two: what a column of the table shows.</summary>
        internal static string WordOf(Cell cell)
        {
            switch (cell)
            {
                case Cell.Changed: return "changed";
                case Cell.WouldChange: return "would change";
                case Cell.Warning: return "warning";
                case Cell.Error: return "error";
                case Cell.Unchanged: return "ok";
                default: return "—";
            }
        }

        /// <summary>How many targets came to <paramref name="cell"/> as a whole.</summary>
        internal int Count(Cell cell) => rows.Count(r => r.overall == cell);

        /// <summary>
        /// The run in a sentence: "Preview: 3 models, 2 would change, 1 would be stopped by errors. Nothing has been changed."
        /// <paramref name="asked"/>: how many targets it was started over; those it has no result of, or that it was stopped
        /// before, are counted as not reached. <paramref name="what"/>: "Preview", "Apply", with a time or where it came from.
        /// </summary>
        internal static string Headline(string what, int asked, UiJobOutcome outcome, IReadOnlyList<PrepareResult> results, bool preview)
        {
            var reached = results.Where(r => r.Reached).ToList();
            var parts = new List<string>();
            int left = Math.Max(asked, results.Count) - reached.Count;
            parts.Add(left == 0 ? Counted(reached.Count, results) : $"{reached.Count} of {Counted(reached.Count + left, results)} done, {left} {(outcome == UiJobOutcome.Done ? "without a result" : "not reached")}");
            void Say(int count, string words) { if (count > 0) parts.Add($"{count} {words}"); }
            int stopped = reached.Count(r => r.Refused != null && !r.PartlyApplied);
            int without = reached.Count(r => r.NoRecipe);
            if (preview && reached.Count > 0 && reached.All(r => r.OnlyChecks))
            {
                Say(reached.Count(r => r.Level == PrepareLevel.Error), "with errors");
                Say(reached.Count(r => r.Level == PrepareLevel.Warning), "with warnings");
                Say(reached.Count(r => r.Level < PrepareLevel.Warning), "passed");
            }
            else if (preview)
            {
                int blocked = reached.Count(r => r.BlocksApply);
                Say(reached.Count(r => r.Changes && !r.BlocksApply), "would change");
                Say(blocked, "would be stopped by errors");
                Say(reached.Count(r => !r.Changes && !r.BlocksApply && !r.NoRecipe), "with nothing to change");
            }
            else
            {
                Say(reached.Count(r => r.Refused == null && r.ChangesMade), "changed");
                Say(reached.Count(r => r.PartlyApplied), "changed only in part");
                Say(stopped, "not applied");
                Say(reached.Count(r => r.Refused == null && !r.ChangesMade && !r.NoRecipe), "already prepared");
            }
            Say(without, "with no recipe");
            string ended = outcome == UiJobOutcome.Done ? "" : outcome == UiJobOutcome.Cancelled ? ", cancelled" : ", stopped by an error";
            bool changed = !preview && reached.Any(r => r.ChangesMade);
            return $"{what}{ended}: {string.Join(", ", parts)}.{(changed ? "" : " Nothing has been changed.")}";
        }

        // Models where the run was over models alone, else by what they are.
        static string Counted(int count, IReadOnlyList<PrepareResult> results)
        {
            var kinds = results.Select(r => r.Target.Kind).Distinct().ToList();
            if (kinds.Count != 1) return MeshValidation.Plural(count, "object", "objects");
            switch (kinds[0])
            {
                case PrepareTargetKind.ModelAsset: return MeshValidation.Plural(count, "model", "models");
                case PrepareTargetKind.PrefabAsset: return MeshValidation.Plural(count, "prefab", "prefabs");
                default: return MeshValidation.Plural(count, "scene object", "scene objects");
            }
        }

        /// <summary>
        /// Two rows by a column: <see cref="NameColumn"/>, <see cref="ResultColumn"/>, else a step's cell (more to look at
        /// after less); rows equal in it keep the run's order.
        /// </summary>
        internal static int Compare(Row a, Row b, int column)
        {
            if (column == NameColumn) return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            if (column == ResultColumn) return a.overall.CompareTo(b.overall);
            return a.cells[column].CompareTo(b.cells[column]);
        }

        /// <summary>The columns <see cref="Compare"/> takes besides the steps': the target's name and its whole result.</summary>
        internal const int NameColumn = -1, ResultColumn = -2;

        /// <summary>The table as CSV: the target, its path, its recipe, the whole, then each step as its word and its words on one line.</summary>
        internal string Csv()
        {
            var text = new StringBuilder("Target,Path,Recipe,Result");
            foreach (string step in steps) text.Append(',').Append(CsvUtil.Escape(step)).Append(',').Append(CsvUtil.Escape(step + " details"));
            foreach (var row in rows)
            {
                text.Append('\n').Append(CsvUtil.Escape(row.Name)).Append(',').Append(CsvUtil.Escape(row.result.Target.Display))
                    .Append(',').Append(CsvUtil.Escape(row.result.Recipe ?? "")).Append(',').Append(CsvUtil.Escape(row.result.State()));
                for (int c = 0; c < steps.Count; c++)
                    text.Append(',').Append(CsvUtil.Escape(WordOf(row.cells[c]))).Append(',').Append(CsvUtil.Escape(OneLine(row.words[c])));
            }
            return text.Append('\n').ToString();
        }

        // A cell's words on one line of the CSV: a detail after "; ", a line of the report after " | ".
        static string OneLine(string words) => words.Replace("\n  ", "; ").Replace("\n", " | ");
    }
}
