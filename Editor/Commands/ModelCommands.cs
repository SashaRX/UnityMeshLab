// ModelCommands.cs — the commands that look at models and change nothing: which there are and which recipe takes each,
// what one is made of, and what is wrong with them by the project's own requirements.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static class ModelCommands
    {
        internal const string FindId = "models.find";
        const long FindLimit = 200;

        internal static IEnumerable<MeshLabCommand> All()
        {
            yield return new MeshLabCommand(FindId,
                "Lists the models of a folder and everything under it, each with the Prepare recipe that takes it.",
                CommandEffect.ReadOnly, Find,
                CommandParameter.Text("folder", "The folder to look in.").Otherwise("Assets"),
                CommandParameter.Text("name", "Only models of this name, with the file's ending or without: * stands for any run of characters, ? for one, ; parts several. SM_* is every SM_ model, *.fbx every FBX."),
                CommandParameter.Whole("limit", "The most to list; all are counted.", 1, 5000).Otherwise(FindLimit))
            {
                Gives = "The number of models and, for each, its path, its file's size and its recipe (null: no recipe takes it, Prepare leaves it as it is unless one is named).",
                Guide = "prepare",
                Example = "{\"folder\": \"Assets/Props\", \"name\": \"SM_*\"}",
                TakesTime = true,
            };
            yield return new MeshLabCommand("model.inspect",
                "What a model is made of: its meshes with their triangles, vertices, UV channels and vertex colours, LOD levels, colliders and collision meshes, materials, size, import settings, what Mesh Lab keeps for it, and its recipe.",
                CommandEffect.ReadOnly, ModelFacts.Inspect,
                CommandParameter.Text(PrepareAnswers.Model, $"A model or a prefab (Assets/…), or an object of an open scene as {CommandTargets.ScenePrefix}Root/Child.").Needed())
            {
                Gives = "The facts by subject. size is the first level's, in metres, as the model stands in a scene: y is up. Of a long list the first 100 rows, with the number of the others beside it. "
                    + "has_lightmap_uv_made_here is about a UV that Mesh Lab made and keeps beside the FBX: false when the project keeps none there (editor.status: uv2_kept_beside_the_fbx).",
                Example = "{\"model\": \"Assets/Props/SM_Chair.fbx\"}",
                TakesTime = true,
            };
            yield return new MeshLabCommand("model.validate",
                "Checks models against the requirements of their recipe (the default ones where no recipe takes them): broken and tiny faces, flipped normals, UVs, vertex limit, scale and units, LOD chain, names. Changes nothing.",
                CommandEffect.ReadOnly, Validate, CommandTargets.Parameters)
            {
                Gives = "For each model an outcome (passed, warnings, errors) and its findings with the object each is about; under checks, why each finding matters and what to do about it.",
                Guide = "prepare",
                Example = "{\"models\": [\"Assets/Props\"]}",
                TakesTime = true,
                NeedsIdleEditor = true,
            };
        }

        // ── models.find ──

        static void Find(CommandRun run)
        {
            string asked = run.Arguments.Text("folder");
            string folder = CommandTargets.ProjectPath(asked);
            if (folder == null || !AssetDatabase.IsValidFolder(folder)) throw new CommandRefusedException($"There is no folder '{asked}'.");
            string pattern = run.Arguments.Text("name");
            bool named = !string.IsNullOrWhiteSpace(pattern);
            int limit = run.Arguments.Whole("limit") ?? (int)FindLimit;
            // The recipes are edited while the worker reads: it takes copies of what decides the match.
            var recipes = MeshLabProjectSettings.Instance.recipes.Where(r => r != null)
                .Select(r => new PrepareRecipe { name = r.name, namePattern = r.namePattern, folderPattern = r.folderPattern }).ToList();
            string onDisk = CommandTargets.OnDisk(folder);
            int count = 0;
            var models = new List<object>();
            run.StartJob(new UiJob("Agent: Find Models").OnWorker("Reading the folders", worker =>
            {
                foreach (string path in PrepareRecipeCount.ModelsUnder(onDisk, folder, worker).OrderBy(p => p, StringComparer.Ordinal))
                {
                    if (count % 64 == 0) worker.Alive();
                    string name = Path.GetFileNameWithoutExtension(path);
                    // With its ending too: *.fbx and SM_Chair.fbx are how a caller asks as well.
                    if (named && !PrepareRecipes.NameMatches(pattern, name) && !PrepareRecipes.NameMatches(pattern, Path.GetFileName(path))) continue;
                    count++;
                    if (models.Count >= limit) continue;
                    string under = path.Substring(0, path.LastIndexOf('/'));
                    models.Add(new Dictionary<string, object>
                    {
                        [PrepareAnswers.Model] = path,
                        ["kilobytes"] = new FileInfo(onDisk + path.Substring(folder.Length)).Length / 1024,
                        ["recipe"] = recipes.FirstOrDefault(r => r.Matches(name, under))?.name,
                    });
                }
            }), outcome =>
            {
                var found = new Dictionary<string, object> { ["count"] = count, [PrepareAnswers.Models] = models };
                run.Answer($"{PrepareAnswers.Counted(count)}{(named ? $" named {pattern}" : "")} in {folder}{(models.Count < count ? $", the first {models.Count} listed" : "")}.", found, brief: () => PrepareAnswers.Cut(found));
            });
        }

        // ── model.validate ──

        static void Validate(CommandRun run)
        {
            var targets = CommandTargets.Of(run, toWrite: false);
            var chains = new List<(PrepareTarget target, PrepareChain chain)>();
            var results = new List<PrepareResult>();
            var failed = new List<object>();
            var stopped = new List<PrepareTarget>();
            void Fails(PrepareTarget target, Exception error)
            {
                failed.Add(Failed(target, error));
                stopped.Add(target);
            }
            run.StartJob(targets.Stages(new UiJob("Agent: Check Models"))
                .InSlices("Finding each model's recipe", () => targets.Chains(target => PrepareRunner.Chain(target).ChecksOnly(), chains))
                .InSlices("Checking the models", () => PrepareJob.Targets(chains, false, results.Add, Fails)),
                outcome =>
                {
                    int errors = results.Count(r => r.BlocksApply), warnings = results.Count(r => !r.BlocksApply && r.Level == PrepareLevel.Warning);
                    var told = new Dictionary<string, object> { ["outcomes"] = PrepareAnswers.Counts(results) };
                    var reached = new HashSet<PrepareTarget>(results.Select(r => r.Target).Concat(stopped));
                    var notReached = targets.All.Where(t => !reached.Contains(t)).Select(t => (object)PrepareAnswers.NameOf(t)).ToList();
                    AddTo(told, failed, notReached);
                    run.Answer($"{PrepareAnswers.Counted(results.Count)} checked: {errors} with errors, {warnings} with warnings, {results.Count - errors - warnings} passed.",
                        With(told, new Dictionary<string, object> { ["checks"] = PrepareAnswers.Checks(results), [PrepareAnswers.Models] = PrepareAnswers.Of(results) }),
                        failed.Count == 0 && notReached.Count == 0,
                        brief: () => PrepareAnswers.InShort(told, results));
                });
        }

        internal static object Failed(PrepareTarget target, Exception error)
            => new Dictionary<string, object> { [PrepareAnswers.Model] = PrepareAnswers.NameOf(target), ["error"] = error is CommandRefusedException ? error.Message : $"{error.GetType().Name}: {error.Message}" };

        /// <summary>What a run did not come through: the models an error stopped at, and those that were not reached.</summary>
        internal static void AddTo(Dictionary<string, object> told, List<object> failed, List<object> notReached)
        {
            if (failed.Count > 0) told["failed"] = failed;
            if (notReached.Count > 0) told["not_reached"] = notReached;
        }

        internal static Dictionary<string, object> With(Dictionary<string, object> told, Dictionary<string, object> more)
        {
            var both = new Dictionary<string, object>(told);
            foreach (var pair in more) both[pair.Key] = pair.Value;
            return both;
        }
    }
}
