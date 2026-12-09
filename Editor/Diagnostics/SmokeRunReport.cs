// SmokeRunReport.cs — what a smoke run (SmokeRun.cs) found, as data and as the files it writes: one row per
// model and stage with its time, the holds of the editor's main thread, the errors and warnings logged and,
// for UV2, the quality of the result; the list of models a run takes, read from a text file or the command
// line. Pure data: nothing here touches a Unity object, so the tests read it without an editor scene.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace SashaRX.UnityMeshLab
{
    /// <summary>How a stage of a model ended.</summary>
    internal enum SmokeStatus { Ok, Warning, Failed, Skipped, Cancelled }

    /// <summary>One stage of one model: its time, the holds and the log lines it met, what it said.</summary>
    internal sealed class SmokeStage
    {
        /// <summary>A hold of the main thread over this long is counted (the user sees the editor stop).</summary>
        internal const double HoldSeconds = 0.1;

        /// <summary>The messages of a stage the report quotes; the rest are counted.</summary>
        internal const int QuotedMessages = 3;

        internal string model, stage;
        internal SmokeStatus status = SmokeStatus.Ok;
        internal double seconds;
        /// <summary>Why the stage ended as it did, or what it made.</summary>
        internal string note = "";

        /// <summary>Named holds: a job's step over budget, a span of the hold meter, a step of the run itself.</summary>
        internal readonly List<(string where, double seconds)> holds = new List<(string, double)>();
        /// <summary>Frames that came this long after the one before (whatever held the editor meanwhile, named or not).</summary>
        internal readonly List<double> gaps = new List<double>();

        internal int errors, warnings;
        internal readonly List<string> quoted = new List<string>();

        /// <summary>UV2 stage only: the quality of the result.</summary>
        internal SmokeUvQuality uv;

        internal void Hold(string where, double held)
        {
            if (held >= HoldSeconds) holds.Add((where, held));
        }

        internal void Gap(double gap)
        {
            if (gap >= HoldSeconds) gaps.Add(gap);
        }

        /// <summary>A line of the log met while the stage ran; an error or a warning turns an Ok stage into a Warning.</summary>
        internal void Log(bool error, string message)
        {
            if (error) errors++;
            else warnings++;
            if (quoted.Count < QuotedMessages) quoted.Add((error ? "error: " : "warning: ") + FirstLine(message));
        }

        /// <summary>The longest named hold, or null.</summary>
        internal (string where, double seconds)? Longest => holds.Count == 0 ? ((string, double)?)null : holds.OrderByDescending(h => h.seconds).First();

        internal double LongestGap => gaps.Count == 0 ? 0 : gaps.Max();

        /// <summary>The status as written: a stage that ended Ok with errors in the log is no Ok.</summary>
        internal SmokeStatus Final => status == SmokeStatus.Ok && (errors > 0 || warnings > 0) ? SmokeStatus.Warning : status;

        static string FirstLine(string message)
        {
            string line = (message ?? "").Split('\n')[0].Trim();
            return line.Length > 300 ? line.Substring(0, 300) + "…" : line;
        }
    }

    /// <summary>A UV2 result in numbers (TransferUvQuality over each mesh the pipeline made), summed over the meshes.</summary>
    internal sealed class SmokeUvQuality
    {
        internal int meshes, faces, degenerate, invalid, stretched, overlapPairs, outOfBoundsVertices;
        internal double worstAnisotropy;
        /// <summary>What the transfer to the other LODs came to: their vertices, those that took a UV2, the shells left out.</summary>
        internal int vertices, transferred, shellsRejected;

        /// <summary>The share of the faces with a fault (no area in UV2, not finite, stretched), from 0 to 1.</summary>
        internal double FaultShare => faces == 0 ? 0 : (double)(degenerate + invalid + stretched) / faces;

        internal double TransferredShare => vertices == 0 ? 1 : (double)transferred / vertices;

        public override string ToString() => string.Format(CultureInfo.InvariantCulture,
            "{0} meshes, {1} faces: no UV area {2}, not finite {3}, stretched {4}, overlapping pairs {5}, vertices out of 0..1 {6}, worst anisotropy {7:F1}; " +
            "LODs: {8:P1} of the vertices transferred, {9} shells left out",
            meshes, faces, degenerate, invalid, stretched, overlapPairs, outOfBoundsVertices, worstAnisotropy, TransferredShare, shellsRejected);
    }

    /// <summary>A whole run: its stages in order, and how it ended.</summary>
    internal sealed class SmokeReport
    {
        internal readonly List<SmokeStage> stages = new List<SmokeStage>();
        internal string started = "", version = "", unity = "", copies = "";
        internal double seconds;
        internal bool stopped;
        internal string stoppedWhy;

        internal IEnumerable<string> Models => stages.Select(s => s.model).Distinct();

        /// <summary>Whether a stage failed: the run's exit code in batch mode is 1 then.</summary>
        internal bool Failed => stopped || stages.Any(s => s.Final == SmokeStatus.Failed);

        internal static readonly string[] Columns =
        {
            "model", "stage", "status", "seconds", "holds", "longest_hold_ms", "longest_hold_where", "frame_gaps", "longest_gap_ms",
            "errors", "warnings", "note", "messages",
            "uv_meshes", "uv_faces", "uv_no_area", "uv_not_finite", "uv_stretched", "uv_overlap_pairs", "uv_out_of_bounds_vertices",
            "uv_worst_anisotropy", "uv_fault_share", "uv_transferred_share", "uv_shells_rejected",
        };

        /// <summary>One line per stage, the columns above; numbers with a point, whatever the machine's culture.</summary>
        internal string Csv()
        {
            var text = new StringBuilder(string.Join(",", Columns)).Append('\n');
            foreach (var s in stages)
            {
                var longest = s.Longest;
                var cells = new List<string>
                {
                    s.model, s.stage, s.Final.ToString(), Number(s.seconds, "F2"), s.holds.Count.ToString(CultureInfo.InvariantCulture),
                    longest == null ? "" : Number(longest.Value.seconds * 1000, "F0"), longest?.where ?? "",
                    s.gaps.Count.ToString(CultureInfo.InvariantCulture), s.gaps.Count == 0 ? "" : Number(s.LongestGap * 1000, "F0"),
                    s.errors.ToString(CultureInfo.InvariantCulture), s.warnings.ToString(CultureInfo.InvariantCulture), s.note, string.Join(" | ", s.quoted),
                };
                var uv = s.uv;
                if (uv == null) cells.AddRange(Enumerable.Repeat("", 11));
                else cells.AddRange(new[]
                {
                    Int(uv.meshes), Int(uv.faces), Int(uv.degenerate), Int(uv.invalid), Int(uv.stretched), Int(uv.overlapPairs), Int(uv.outOfBoundsVertices),
                    Number(uv.worstAnisotropy, "F2"), Number(uv.FaultShare, "F4"), Number(uv.TransferredShare, "F4"), Int(uv.shellsRejected),
                });
                text.Append(string.Join(",", cells.Select(Escape))).Append('\n');
            }
            return text.ToString();
        }

        /// <summary>The run for a person: the totals, a table of every model by stage, then each problem in words.</summary>
        internal string Markdown()
        {
            var text = new StringBuilder("# Mesh Lab smoke run\n\n");
            text.Append($"Started {started}, Mesh Lab {version}, Unity {unity}, {Number(seconds, "F0")} s. Copies in `{copies}`.\n\n");
            if (stopped) text.Append($"**The run stopped before its end:** {stoppedWhy}\n\n");
            var names = stages.Select(s => s.stage).Distinct().ToList();
            int failed = stages.Count(s => s.Final == SmokeStatus.Failed);
            int holds = stages.Sum(s => s.holds.Count);
            text.Append($"{Models.Count()} models, {stages.Count} stages: {failed} failed, ")
                .Append($"{stages.Count(s => s.Final == SmokeStatus.Warning)} with warnings, {holds} holds of the main thread over {SmokeStage.HoldSeconds * 1000:F0} ms, ")
                .Append($"{stages.Sum(s => s.errors)} errors and {stages.Sum(s => s.warnings)} warnings logged.\n\n");

            text.Append("| Model | ").Append(string.Join(" | ", names)).Append(" |\n|---|").Append(string.Concat(names.Select(_ => "---|"))).Append('\n');
            foreach (string model in Models)
            {
                text.Append("| ").Append(Cell(Path.GetFileName(model)));
                foreach (string name in names)
                {
                    var s = stages.FirstOrDefault(x => x.model == model && x.stage == name);
                    text.Append(" | ").Append(s == null ? "" : Summary(s));
                }
                text.Append(" |\n");
            }

            var problems = stages.Where(s => s.Final != SmokeStatus.Ok && s.Final != SmokeStatus.Skipped || s.holds.Count > 0).ToList();
            if (problems.Count > 0) text.Append("\n## What to look at\n");
            foreach (var s in problems)
            {
                text.Append($"\n**{Cell(Path.GetFileName(s.model))} · {s.stage}** — {s.Final}, {Number(s.seconds, "F1")} s");
                if (!string.IsNullOrEmpty(s.note)) text.Append(": ").Append(s.note);
                text.Append('\n');
                foreach (var (where, held) in s.holds.OrderByDescending(h => h.seconds).Take(5))
                    text.Append($"- hold {held * 1000:F0} ms: {where}\n");
                if (s.holds.Count > 5) text.Append($"- … {s.holds.Count - 5} more holds\n");
                foreach (string message in s.quoted) text.Append("- ").Append(message).Append('\n');
                int more = s.errors + s.warnings - s.quoted.Count;
                if (more > 0) text.Append($"- … {more} more log lines\n");
                if (s.uv != null) text.Append("- UV2: ").Append(s.uv).Append('\n');
            }
            return text.ToString();
        }

        // A table cell: the status mark, the time, and what stands out.
        static string Summary(SmokeStage s)
        {
            string mark;
            switch (s.Final)
            {
                case SmokeStatus.Ok: mark = "ok"; break;
                case SmokeStatus.Warning: mark = "⚠"; break;
                case SmokeStatus.Failed: mark = "✖"; break;
                case SmokeStatus.Cancelled: mark = "cancelled"; break;
                default: mark = "skipped"; break;
            }
            var text = new StringBuilder(mark);
            if (s.Final != SmokeStatus.Skipped) text.Append(' ').Append(Number(s.seconds, "F1")).Append(" s");
            if (s.holds.Count > 0) text.Append($", {s.holds.Count} holds (max {s.Longest.Value.seconds * 1000:F0} ms)");
            if (s.errors > 0) text.Append($", {s.errors} errors");
            if (s.uv != null) text.Append($", UV faults {s.uv.FaultShare:P1}");
            return text.ToString();
        }

        static string Cell(string value) => (value ?? "").Replace("|", "\\|").Replace("\n", " ");

        static string Int(int value) => value.ToString(CultureInfo.InvariantCulture);

        static string Number(double value, string format) => value.ToString(format, CultureInfo.InvariantCulture);

        static string Escape(string value)
        {
            value = value ?? "";
            return value.IndexOfAny(new[] { ',', '"', '\n', '\r' }) < 0 ? value : "\"" + value.Replace("\"", "\"\"") + "\"";
        }
    }

    /// <summary>The models a run takes: model files and folders, read from a list file or the command line.</summary>
    internal static class SmokeList
    {
        /// <summary>The list a run takes when it is given none, beside the project's other settings.</summary>
        internal const string DefaultPath = "ProjectSettings/MeshLabSmokeModels.txt";

        /// <summary>The models a run takes at most when it is given no limit.</summary>
        internal const int DefaultLimit = 20;

        /// <summary>What a new list says.</summary>
        internal const string Template =
            "# Mesh Lab smoke run: the models it takes, one per line, each a model file or a folder of models under Assets/.\n" +
            "# A folder gives its .fbx files, in name order. Lines starting with # are notes. The run copies each model and\n" +
            "# works on the copy only (Assets/MeshLabSmoke/<time>/): the files listed here are never changed.\n" +
            "#\n" +
            "# Assets/Models/Environment/Transport/SM_Car.fbx\n" +
            "# Assets/Models/Environment/Props\n";

        /// <summary>The entries of a list: its lines without notes, blanks and spaces around, separators as '/', in order, each once.</summary>
        internal static List<string> Parse(string text)
        {
            var entries = new List<string>();
            foreach (string raw in (text ?? "").Split('\n'))
            {
                string line = raw.Trim().Trim('"').Replace('\\', '/').TrimEnd('/');
                if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal)) continue;
                if (!entries.Contains(line, StringComparer.OrdinalIgnoreCase)) entries.Add(line);
            }
            return entries;
        }

        /// <summary>
        /// The model files the entries name: a file as it is, a folder as the model files under it (<paramref name="filesUnder"/>,
        /// in name order), each once, at most <paramref name="limit"/>. A model under <paramref name="skipUnder"/> (the run's
        /// own copies) is left out, and so is an entry that is neither.
        /// </summary>
        internal static List<string> Models(IEnumerable<string> entries, Func<string, bool> isFile, Func<string, IEnumerable<string>> filesUnder,
            int limit, string skipUnder, ICollection<string> unknown = null)
        {
            var models = new List<string>();
            foreach (string entry in entries)
            {
                IEnumerable<string> found;
                if (isFile(entry)) found = new[] { entry };
                else
                {
                    var under = filesUnder(entry)?.ToList();
                    if (under == null)
                    {
                        unknown?.Add(entry);
                        continue;
                    }
                    found = under.OrderBy(p => p, StringComparer.OrdinalIgnoreCase);
                }
                foreach (string model in found)
                {
                    if (models.Count >= limit) return models;
                    if (IsModel(model) && !Under(model, skipUnder) && !models.Contains(model, StringComparer.OrdinalIgnoreCase)) models.Add(model);
                }
            }
            return models;
        }

        /// <summary>A file a run takes: an FBX, the format every stage of the run writes.</summary>
        internal static bool IsModel(string path) => path.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase);

        internal static bool Under(string path, string folder)
            => !string.IsNullOrEmpty(folder) && path.Replace('\\', '/').StartsWith(folder.TrimEnd('/') + "/", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// The command line's options: -smokeList (a list file), -smokeModels (entries split by ';', taken in place of a
        /// list), -smokeOut (the report's folder), -smokeLimit (models at most). A name is matched whatever its case.
        /// </summary>
        internal sealed class Options
        {
            internal string list = DefaultPath;
            internal List<string> models;
            internal string output;
            internal int limit = DefaultLimit;
        }

        internal static Options ParseArguments(IReadOnlyList<string> args)
        {
            var options = new Options();
            for (int i = 0; i + 1 < args.Count; i++)
            {
                string name = args[i], value = args[i + 1];
                if (value.StartsWith("-", StringComparison.Ordinal)) continue;
                if (Is(name, "-smokeList")) options.list = value;
                else if (Is(name, "-smokeModels")) options.models = Parse(value.Replace(';', '\n'));
                else if (Is(name, "-smokeOut")) options.output = value;
                else if (Is(name, "-smokeLimit") && int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int limit) && limit > 0)
                    options.limit = limit;
            }
            return options;
        }

        static bool Is(string arg, string name) => string.Equals(arg, name, StringComparison.OrdinalIgnoreCase);
    }
}
