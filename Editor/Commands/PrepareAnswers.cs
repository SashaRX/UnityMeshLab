// PrepareAnswers.cs — a Prepare run's results as a command answers them: a model's outcome as a word a program can hold
// on to, beside the words a person reads; each step with what it changed or found; and once for all models what each
// failed check means (PrepareHelp), which a table of a hundred models would repeat a hundred times.

using System;
using System.Collections.Generic;
using System.Linq;

namespace SashaRX.UnityMeshLab
{
    internal static class PrepareAnswers
    {
        /// <summary>The rows of a list, the models among them, and the findings an answer in short names; the whole is in the run's file.</summary>
        internal const int RowsInShort = 60, ChecksInShort = 20;

        /// <summary>What the name of a list cut short is followed by: models_left_out is how many of models are not in it.</summary>
        internal const string LeftOut = "_left_out";

        /// <summary>The names of an answer's fields that more than one command gives: public API, never renamed.</summary>
        internal const string Model = "model", Models = "models", Files = "files";
        const string Found = "findings";

        /// <summary>"1 model", "5 models".</summary>
        internal static string Counted(int count) => MeshValidation.Plural(count, Model, Models);

        /// <summary>
        /// What came of a model, as one word. <see cref="PrepareResult.State"/> says it with the reason.
        /// <paramref name="notAll"/>: the results of an Apply with a change that was promised and not made; the runner went
        /// through all their steps and calls them applied.
        /// </summary>
        internal static string Outcome(PrepareResult result, ICollection<PrepareResult> notAll = null)
        {
            if (!result.Reached) return "not_reached";
            if (result.NoRecipe) return "no_recipe";
            if (result.Refused != null || NotAll(result, notAll)) return result.ChangesMade ? "partly_applied" : "not_applied";
            if (result.Applied) return result.Changes ? "applied" : "nothing_to_change";
            if (result.OnlyChecks) return result.BlocksApply ? "errors" : result.Level == PrepareLevel.Warning ? "warnings" : "passed";
            if (result.BlocksApply) return "stopped_by_errors";
            return result.Changes ? "would_change" : "nothing_to_change";
        }

        static bool NotAll(PrepareResult result, ICollection<PrepareResult> notAll) => notAll != null && notAll.Contains(result);

        static string State(PrepareResult result, ICollection<PrepareResult> notAll)
            => result.Refused == null && NotAll(result, notAll)
                ? $"{(result.ChangesMade ? "partly applied" : "not applied")}: a step did not make what the preview named, see not_done" : result.State();

        internal static int Count(PrepareResult result, PrepareLevel level) => result.Steps.Sum(s => s.Report.Count(level));

        internal static List<Dictionary<string, object>> Of(IEnumerable<PrepareResult> results, ICollection<PrepareResult> notAll = null)
            => results.Select(r => Of(r, notAll)).ToList();

        static Dictionary<string, object> Of(PrepareResult result, ICollection<PrepareResult> notAll)
        {
            var told = Head(result, notAll);
            told["state"] = State(result, notAll);
            if (result.Recipe != null) told["recipe"] = result.Recipe;
            var steps = new List<object>();
            var leftOut = new Dictionary<string, object>();
            foreach (var step in result.Steps)
            {
                if (step.Skipped != null && step.Report.Lines.Count == 0) leftOut[step.Step.Name] = step.Skipped;
                else steps.Add(OfStep(step));
            }
            if (steps.Count > 0) told["steps"] = steps;
            // One reason for every step says it once already, in the state.
            if (leftOut.Count > 0 && !result.NoRecipe) told["left_out"] = leftOut;
            return told;
        }

        static Dictionary<string, object> Head(PrepareResult result, ICollection<PrepareResult> notAll)
        {
            var told = new Dictionary<string, object> { [Model] = NameOf(result.Target), ["outcome"] = Outcome(result, notAll) };
            int errors = Count(result, PrepareLevel.Error), warnings = Count(result, PrepareLevel.Warning);
            if (errors > 0) told["errors"] = errors;
            if (warnings > 0) told["warnings"] = warnings;
            return told;
        }

        /// <summary>The target as a command takes it: a path, or scene:Root/Object.</summary>
        internal static string NameOf(PrepareTarget target)
            => target.Kind != PrepareTargetKind.SceneObject ? target.AssetPath
                : target.SceneObject == null ? "(a removed scene object)" : CommandTargets.ScenePrefix + target.Display;

        static Dictionary<string, object> OfStep(PrepareStepResult step)
        {
            var told = new Dictionary<string, object> { ["step"] = step.Step.Name, ["came_to"] = step.Summary };
            var findings = step.Report.Lines.OrderByDescending(l => l.level).Select(line => OfLine(line, step.Made)).ToList();
            if (findings.Count > 0) told[Found] = findings;
            return told;
        }

        static object OfLine(PrepareLine line, bool made)
        {
            var told = new Dictionary<string, object>
            {
                ["level"] = Level(line.level, made),
                ["subject"] = line.subject,
                ["check"] = line.check,
                ["message"] = line.message,
            };
            if (line.details.Count > 0) told["details"] = line.details;
            return told;
        }

        static string Level(PrepareLevel level, bool made)
        {
            switch (level)
            {
                case PrepareLevel.Error: return "error";
                case PrepareLevel.Warning: return "warning";
                case PrepareLevel.Changed: return made ? "changed" : "would_change";
                default: return "note";
            }
        }

        /// <summary>What each check with a warning or an error means and what to do about it, by its name.</summary>
        internal static Dictionary<string, object> Checks(IEnumerable<PrepareResult> results)
        {
            var told = new SortedDictionary<string, object>(StringComparer.Ordinal);
            foreach (string check in results.SelectMany(Findings).Select(l => l.check).Distinct())
                if (PrepareHelp.TryGet(check, out var hint)) told[check] = hint.Why;
            return new Dictionary<string, object>(told);
        }

        static IEnumerable<PrepareLine> Findings(PrepareResult result) => result.Steps.SelectMany(s => s.Report.Lines).Where(l => l.level >= PrepareLevel.Warning);

        /// <summary>How many models came to each outcome.</summary>
        internal static Dictionary<string, object> Counts(IEnumerable<PrepareResult> results, ICollection<PrepareResult> notAll = null)
            => results.GroupBy(r => Outcome(r, notAll)).OrderBy(g => g.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => (object)g.Count());

        /// <summary>
        /// A result in short: what it says of the run (<paramref name="told"/>), the models with their outcomes, the worst
        /// first, and the commonest findings, each list to its first rows with the number of the others.
        /// </summary>
        internal static Dictionary<string, object> InShort(Dictionary<string, object> told, IReadOnlyList<PrepareResult> results, ICollection<PrepareResult> notAll = null)
        {
            told = Cut(new Dictionary<string, object>(told)
            {
                [Models] = results.OrderByDescending(r => r.Level).Select(r => (object)Head(r, notAll)).ToList(),
            });
            var findings = results.SelectMany(r => Findings(r).Select(l => (l.check, l.level, r))).GroupBy(f => (f.check, f.level))
                .OrderByDescending(g => g.Key.level).ThenByDescending(g => g.Count()).ToList();
            if (findings.Count > ChecksInShort) told[Found + LeftOut] = findings.Count - ChecksInShort;
            told[Found] = findings.Take(ChecksInShort)
                .Select(g => (object)new Dictionary<string, object>
                {
                    ["check"] = g.Key.check,
                    ["level"] = Level(g.Key.level, false),
                    [Found] = g.Count(),
                    [Models] = g.Select(f => f.r).Distinct().Count(),
                }).ToList();
            return told;
        }

        /// <summary>The same with each list no longer than <see cref="RowsInShort"/>, and the number of its other rows beside it.</summary>
        internal static Dictionary<string, object> Cut(Dictionary<string, object> told)
        {
            var cut = new Dictionary<string, object>(told);
            foreach (var (name, rows) in told.Where(p => p.Value is List<object> list && list.Count > RowsInShort).Select(p => (p.Key, (List<object>)p.Value)))
            {
                cut[name] = rows.GetRange(0, RowsInShort);
                // The result itself may leave some out.
                cut[name + LeftOut] = rows.Count - RowsInShort + (told.TryGetValue(name + LeftOut, out object before) ? (int)before : 0);
            }
            return cut;
        }

        /// <summary>The files an Apply of these plans writes, by path; what of each.</summary>
        internal static SortedDictionary<string, string> FilesOf(PrepareWrites writes)
        {
            var files = new SortedDictionary<string, string>(StringComparer.Ordinal);
            void Add(string path, string what) => files[path] = files.TryGetValue(path, out string before) ? $"{before}; {what}" : what;
            foreach (string path in writes.fbx.Keys) Add(path, writes.FbxChanges(path));
            foreach (string path in writes.settings) Add(path, "import settings");
            foreach (string model in writes.lightmapUvs) Add(model, "its lightmap UV made");
            foreach (string path in writes.sidecars) Add(path, "what Mesh Lab keeps beside the FBX");
            foreach (string path in writes.prefabs) Add(path, System.IO.File.Exists(path) ? "the prefab changed" : "the prefab made");
            foreach (string path in writes.following.Select(PrepareWrites.PrefabOf).Where(p => p != null)) Add(path, "the prefab may change: " + Following);
            return files;
        }

        const string Following = "its steps look at the changed model";

        /// <summary>The scene objects an Apply changes, with Undo, each by its name; objects of one name in one row with their number.</summary>
        internal static List<object> ObjectsOf(PrepareWrites writes)
        {
            IEnumerable<string> Named(IEnumerable<PrepareTarget> targets, string note) => targets.Where(t => t.Kind == PrepareTargetKind.SceneObject)
                .GroupBy(NameOf).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => g.Key + (g.Count() == 1 ? "" : $" ({g.Count()} objects of this path)") + note);
            return Named(writes.objects, "").Concat(Named(writes.following, " (may change: " + Following + ")")).ToList<object>();
        }
    }
}
