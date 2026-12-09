// PrepareSummary.cs — a run over several targets as one table: a row per target, a column per step of the chain, each
// cell what the step came to for that target (left out, as it was, changed, a warning, an error). The Prepare tab
// draws it over the picked target's report, and a batch run writes it as a CSV file (PrepareBatch -prepareTable). A
// step every target left out has no column: the table shows what the run did. Pure data: no Unity object is read.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace SashaRX.UnityMeshLab
{
    internal sealed class PrepareSummary
    {
        /// <summary>What a step came to for one target, in the order of how much it asks of the user.</summary>
        internal enum Cell { Skipped, Unchanged, Changed, Warning, Error }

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
                row.cells[c] = step == null || step.Skipped != null ? Cell.Skipped : Of(step.Report.Level);
                row.words[c] = step == null ? "not reached" : Words(step);
            }
            row.overall = result.Refused != null ? Cell.Error : Of(result.Level);
            return row;
        }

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
                text.Append('\n').Append(line.level).Append(": ");
                if (!string.IsNullOrEmpty(line.subject)) text.Append(line.subject).Append(": ");
                text.Append(line.message);
                if (line.details != null)
                    foreach (string detail in line.details) text.Append("\n  ").Append(detail);
            }
            return text.ToString();
        }

        static Cell Of(PrepareLevel level)
        {
            switch (level)
            {
                case PrepareLevel.Changed: return Cell.Changed;
                case PrepareLevel.Warning: return Cell.Warning;
                case PrepareLevel.Error: return Cell.Error;
                default: return Cell.Unchanged;
            }
        }

        /// <summary>A cell in a word or two: what a column of the table shows.</summary>
        internal static string Word(Cell cell)
        {
            switch (cell)
            {
                case Cell.Changed: return "changed";
                case Cell.Warning: return "warning";
                case Cell.Error: return "error";
                case Cell.Unchanged: return "as it was";
                default: return "—";
            }
        }

        /// <summary>How many targets came to <paramref name="cell"/> as a whole.</summary>
        internal int Count(Cell cell) => rows.Count(r => r.overall == cell);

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
                    text.Append(',').Append(CsvUtil.Escape(Word(row.cells[c]))).Append(',').Append(CsvUtil.Escape(OneLine(row.words[c])));
            }
            return text.Append('\n').ToString();
        }

        // A cell's words on one line of the CSV: a detail after "; ", a line of the report after " | ".
        static string OneLine(string words) => words.Replace("\n  ", "; ").Replace("\n", " | ");
    }
}
