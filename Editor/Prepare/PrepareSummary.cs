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
            /// <summary>Each column's cell, and the step's summary as the cell's words (a tooltip, the CSV).</summary>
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
            foreach (var result in results)
                foreach (var step in result.Steps)
                    if (step.Skipped == null && !summary.steps.Contains(step.Step.Name))
                        summary.steps.Add(step.Step.Name);
            // The chain's order, whichever target first took a step.
            var order = results.SelectMany(r => r.Steps.Select((s, i) => (s.Step.Name, i)))
                .GroupBy(p => p.Name).ToDictionary(g => g.Key, g => g.Min(p => p.i), StringComparer.Ordinal);
            summary.steps.Sort((a, b) => order[a].CompareTo(order[b]));
            foreach (var result in results)
            {
                var row = new Row { result = result, cells = new Cell[summary.steps.Count], words = new string[summary.steps.Count] };
                for (int c = 0; c < summary.steps.Count; c++)
                {
                    var step = result.Steps.FirstOrDefault(s => s.Step.Name == summary.steps[c]);
                    row.cells[c] = step == null || step.Skipped != null ? Cell.Skipped : Of(step.Report.Level);
                    row.words[c] = step == null ? "not reached" : step.Summary;
                }
                row.overall = result.Refused != null ? Cell.Error : Of(result.Level);
                summary.rows.Add(row);
            }
            return summary;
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
        /// Two rows by a column: -1 the target's name, -2 the target as a whole, else a step's cell (more to look at
        /// after less); rows equal in it keep the run's order.
        /// </summary>
        internal int Compare(Row a, Row b, int column)
        {
            int by = column == -1 ? string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase)
                : column == -2 ? a.overall.CompareTo(b.overall)
                : a.cells[column].CompareTo(b.cells[column]);
            return by;
        }

        /// <summary>The table as CSV: the target, its path, its recipe, the whole, then each step as its word and its summary.</summary>
        internal string Csv()
        {
            var text = new StringBuilder("Target,Path,Recipe,Result");
            foreach (string step in steps) text.Append(',').Append(CsvUtil.Escape(step)).Append(',').Append(CsvUtil.Escape(step + " details"));
            foreach (var row in rows)
            {
                text.Append('\n').Append(CsvUtil.Escape(row.Name)).Append(',').Append(CsvUtil.Escape(row.result.Target.Display))
                    .Append(',').Append(CsvUtil.Escape(row.result.Recipe ?? "")).Append(',').Append(CsvUtil.Escape(row.result.State()));
                for (int c = 0; c < steps.Count; c++)
                    text.Append(',').Append(CsvUtil.Escape(Word(row.cells[c]))).Append(',').Append(CsvUtil.Escape(row.words[c]));
            }
            return text.Append('\n').ToString();
        }
    }
}
