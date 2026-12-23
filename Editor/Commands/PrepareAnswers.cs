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
        /// <summary>The models and the findings an answer in short names; the whole is in the run's file.</summary>
        internal const int ModelsInShort = 60, ChecksInShort = 20;

        /// <summary>The names of an answer's fields that more than one command gives: public API, never renamed.</summary>
        internal const string Model = "model", Models = "models", Files = "files";

        /// <summary>What came of a model, as one word. <see cref="PrepareResult.State"/> says it with the reason.</summary>
        internal static string Outcome(PrepareResult result)
        {
            if (!result.Reached) return "not_reached";
            if (result.NoRecipe) return "no_recipe";
            if (result.Refused != null) return result.PartlyApplied ? "partly_applied" : "not_applied";
            if (result.Applied) return result.Changes ? "applied" : "nothing_to_change";
            if (result.OnlyChecks) return result.BlocksApply ? "errors" : result.Level == PrepareLevel.Warning ? "warnings" : "passed";
            if (result.BlocksApply) return "stopped_by_errors";
            return result.Changes ? "would_change" : "nothing_to_change";
        }

        internal static int Count(PrepareResult result, PrepareLevel level) => result.Steps.Sum(s => s.Report.Count(level));

        internal static Dictionary<string, object> Of(PrepareResult result)
        {
            var told = Head(result);
            told["state"] = result.State();
            if (result.Recipe != null) told["recipe"] = result.Recipe;
            var steps = new List<object>();
            var leftOut = new Dictionary<string, object>();
            foreach (var step in result.Steps)
            {
                if (step.Skipped != null && step.Report.Lines.Count == 0) leftOut[step.Step.Name] = step.Skipped;
                else steps.Add(Of(step));
            }
            if (steps.Count > 0) told["steps"] = steps;
            // One reason for every step says it once already, in the state.
            if (leftOut.Count > 0 && !result.NoRecipe) told["left_out"] = leftOut;
            return told;
        }

        static Dictionary<string, object> Head(PrepareResult result)
        {
            var told = new Dictionary<string, object> { [Model] = NameOf(result.Target), ["outcome"] = Outcome(result) };
            int errors = Count(result, PrepareLevel.Error), warnings = Count(result, PrepareLevel.Warning);
            if (errors > 0) told["errors"] = errors;
            if (warnings > 0) told["warnings"] = warnings;
            return told;
        }

        /// <summary>The target as a command takes it: a path, or scene:Root/Object.</summary>
        internal static string NameOf(PrepareTarget target)
            => target.Kind != PrepareTargetKind.SceneObject ? target.AssetPath
                : target.SceneObject == null ? "(a removed scene object)" : CommandTargets.ScenePrefix + target.Display;

        static Dictionary<string, object> Of(PrepareStepResult step)
        {
            var told = new Dictionary<string, object> { ["step"] = step.Step.Name, ["came_to"] = step.Summary };
            var findings = step.Report.Lines.OrderByDescending(l => l.level).Select(line => Of(line, step.Made)).ToList();
            if (findings.Count > 0) told["findings"] = findings;
            return told;
        }

        static object Of(PrepareLine line, bool made)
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
        internal static Dictionary<string, object> Counts(IEnumerable<PrepareResult> results)
            => results.GroupBy(Outcome).OrderBy(g => g.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => (object)g.Count());

        /// <summary>The results in short: the models with their outcomes, the worst first, and the commonest findings.</summary>
        internal static Dictionary<string, object> InShort(IReadOnlyList<PrepareResult> results)
        {
            var told = new Dictionary<string, object>
            {
                [Models] = results.OrderByDescending(r => r.Level).Take(ModelsInShort).Select(r => (object)Head(r)).ToList(),
            };
            if (results.Count > ModelsInShort) told["models_left_out"] = results.Count - ModelsInShort;
            told["findings"] = results.SelectMany(r => Findings(r).Select(l => (l.check, l.level, r))).GroupBy(f => (f.check, f.level))
                .OrderByDescending(g => g.Key.level).ThenByDescending(g => g.Count()).Take(ChecksInShort)
                .Select(g => (object)new Dictionary<string, object>
                {
                    ["check"] = g.Key.check,
                    ["level"] = Level(g.Key.level, false),
                    ["findings"] = g.Count(),
                    [Models] = g.Select(f => f.r).Distinct().Count(),
                }).ToList();
            return told;
        }

        /// <summary>The files an Apply of these plans writes, by path; what of each.</summary>
        internal static SortedDictionary<string, string> FilesOf(PrepareWrites writes)
        {
            var files = new SortedDictionary<string, string>(StringComparer.Ordinal);
            void Add(string path, string what) => files[path] = files.TryGetValue(path, out string before) ? $"{before}; {what}" : what;
            foreach (string path in writes.fbx.Keys) Add(path, writes.FbxChanges(path));
            foreach (string path in writes.settings) Add(path, "import settings");
            foreach (string path in writes.sidecars) Add(path, "the lightmap UV, kept beside the FBX");
            foreach (string path in writes.prefabs) Add(path, System.IO.File.Exists(path) ? "the prefab changed" : "the prefab made");
            return files;
        }
    }
}
