// PrepareReport.cs — what a model check or a prepare step found or did, line by line,
// with the level that decides whether Apply may run: an Error line blocks it, a
// Warning is shown and lets it run.

using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace SashaRX.UnityMeshLab
{
    /// <summary>How a check or step left its subject. Ordered: the worst line is the report's level.</summary>
    internal enum PrepareLevel { Unchanged, Changed, Warning, Error }

    /// <summary>
    /// One finding: its level, the subject (an asset, node or mesh), the check and what it
    /// found, with the details it covers (a property each, say), if any.
    /// </summary>
    internal readonly struct PrepareLine
    {
        internal readonly PrepareLevel level;
        internal readonly string subject;
        internal readonly string check;
        internal readonly string message;
        internal readonly IReadOnlyList<string> details;

        internal PrepareLine(PrepareLevel level, string subject, string check, string message, IReadOnlyList<string> details = null)
        {
            this.level = level; this.subject = subject; this.check = check; this.message = message;
            this.details = details ?? System.Array.Empty<string>();
        }

        public override string ToString()
            => $"{level}: {subject} — {check}: {message}" + string.Concat(details.Select(d => "\n    " + d));
    }

    /// <summary>The lines of one asset's check or preparation.</summary>
    internal sealed class PrepareReport
    {
        readonly List<PrepareLine> lines = new List<PrepareLine>();

        internal PrepareReport(string asset) { Asset = asset ?? string.Empty; }

        /// <summary>The asset the report is about (its path, or a scene object's name).</summary>
        internal string Asset { get; }

        internal IReadOnlyList<PrepareLine> Lines => lines;

        /// <summary>The worst level of any line; Unchanged without lines.</summary>
        internal PrepareLevel Level => lines.Count == 0 ? PrepareLevel.Unchanged : lines.Max(l => l.level);

        /// <summary>An Error line blocks Apply; warnings are only shown.</summary>
        internal bool BlocksApply => Level == PrepareLevel.Error;

        internal void Add(PrepareLevel level, string subject, string check, string message, IReadOnlyList<string> details = null)
            => lines.Add(new PrepareLine(level, subject, check, message, details));

        /// <summary>Adds a finding at the level a requirement sets; nothing when it is off.</summary>
        internal void Add(RequirementLevel requirement, string subject, string check, string message)
        {
            if (requirement == RequirementLevel.Off) return;
            Add(requirement == RequirementLevel.Error ? PrepareLevel.Error : PrepareLevel.Warning, subject, check, message);
        }

        internal int Count(PrepareLevel level) => lines.Count(l => l.level == level);

        /// <summary>
        /// One line per level count, e.g. "2 errors, 1 warning, 3 changes made"; "no findings" without lines. A change that
        /// was only planned (<paramref name="made"/> false) says so: "would make 3 changes".
        /// </summary>
        internal string Summary(bool made = true)
        {
            int errors = Count(PrepareLevel.Error), warnings = Count(PrepareLevel.Warning), changed = Count(PrepareLevel.Changed);
            var parts = new List<string>();
            if (errors > 0) parts.Add($"{errors} error{(errors == 1 ? "" : "s")}");
            if (warnings > 0) parts.Add($"{warnings} warning{(warnings == 1 ? "" : "s")}");
            if (changed > 0) parts.Add($"{(made ? "" : "would make ")}{changed} change{(changed == 1 ? "" : "s")}{(made ? " made" : "")}");
            return parts.Count == 0 ? "no findings" : string.Join(", ", parts);
        }

        /// <summary>A line's level as the user reads it: a change that was only planned is "Would change", never "Changed".</summary>
        internal static string Word(PrepareLevel level, bool made)
        {
            switch (level)
            {
                case PrepareLevel.Changed: return made ? "Changed" : "Would change";
                case PrepareLevel.Unchanged: return "Note";
                default: return level.ToString();
            }
        }

        public override string ToString()
        {
            var text = new StringBuilder($"{Asset}: {Summary()}");
            foreach (var line in lines.OrderByDescending(l => l.level)) text.Append("\n  ").Append(line);
            return text.ToString();
        }

        /// <summary>The summary, then each line at its level (Error, Warn, Info).</summary>
        internal void Log(string tag)
        {
            string head = $"[{tag}] '{Asset}': {Summary()}{(BlocksApply ? "; Apply is blocked until the errors are fixed" : "")}";
            if (BlocksApply) UvtLog.Error(head);
            else if (Level == PrepareLevel.Warning) UvtLog.Warn(head);
            else UvtLog.Info(head);
            foreach (var line in lines.OrderByDescending(l => l.level))
            {
                string text = $"[{tag}] '{Asset}' {line.subject} — {line.check}: {line.message}"
                    + string.Concat(line.details.Select(d => "\n    " + d));
                if (line.level == PrepareLevel.Error) UvtLog.Error(text);
                else if (line.level == PrepareLevel.Warning) UvtLog.Warn(text);
                else UvtLog.Info(text);
            }
        }
    }
}
