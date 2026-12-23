// PrepareRecipeCount.cs — which of the project's models each recipe takes, counted on a click in the settings: a
// recipe whose pattern is a letter off takes nothing, one too wide takes models nobody meant, and neither shows
// until a run. A model goes to the first recipe that fits it, so the count is of the list as it stands.
//
// The project's folders are walked and the patterns matched on a worker, over copies of the recipes' names and folders:
// what the asset database would list in one call holds the editor in a large project.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal sealed class PrepareRecipeCount
    {
        /// <summary>The files Unity's model importer reads.</summary>
        static readonly HashSet<string> ModelFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { ".fbx", ".obj", ".dae", ".3ds", ".dxf", ".blend", ".ma", ".mb", ".max", ".c4d" };

        readonly string patterns;
        readonly int[] taken;
        readonly string[] first;

        PrepareRecipeCount(string patterns, int recipes)
        {
            this.patterns = patterns;
            taken = new int[recipes];
            first = new string[recipes];
        }

        /// <summary>Whether the count is of these recipes as they are now: their names and folders, in their order.</summary>
        internal bool IsOf(IReadOnlyList<PrepareRecipe> recipes) => patterns == PatternsOf(recipes);

        static string PatternsOf(IReadOnlyList<PrepareRecipe> recipes)
            => string.Join("\n", recipes.Select(r => $"{r?.namePattern}\t{r?.folderPattern}"));

        /// <summary>"Takes 37 models, SM_Bench the first."</summary>
        internal string Words(int recipe)
        {
            if (recipe < 0 || recipe >= taken.Length) return "";
            if (taken[recipe] == 0) return "Takes no model of this project.";
            return $"Takes {MeshValidation.Plural(taken[recipe], "model", "models")}, {(taken[recipe] == 1 ? first[recipe] : $"{first[recipe]} the first")}.";
        }

        internal int Taken(int recipe) => taken[recipe];

        /// <summary>Each model file of <paramref name="paths"/> counted for the first recipe that fits its name and folder. Pure: safe on a worker.</summary>
        internal static PrepareRecipeCount Of(IEnumerable<string> paths, IReadOnlyList<PrepareRecipe> recipes, Action alive = null)
        {
            var count = new PrepareRecipeCount(PatternsOf(recipes), recipes.Count);
            int seen = 0;
            foreach (string path in paths.Where(IsModel).OrderBy(p => p, StringComparer.Ordinal))
            {
                if (++seen % 64 == 0) alive?.Invoke();
                int slash = path.LastIndexOf('/');
                string name = Path.GetFileNameWithoutExtension(path);
                string folder = slash > 0 ? path.Substring(0, slash) : "";
                for (int i = 0; i < recipes.Count; i++)
                {
                    if (recipes[i] == null || !recipes[i].Matches(name, folder)) continue;
                    count.first[i] ??= name;
                    count.taken[i]++;
                    break;
                }
            }
            return count;
        }

        static bool IsModel(string path) => path != null && ModelFiles.Contains(Path.GetExtension(path));

        /// <summary>
        /// The model files under a folder on disk, <paramref name="named"/> as the project names it (Assets/…). Files alone:
        /// runs on a worker, however large the folder.
        /// </summary>
        internal static IEnumerable<string> ModelsUnder(string folder, string named, UiJobWorker worker) => Files(folder, named, worker).Where(IsModel);

        // The files under a folder as Unity names them (Assets/…), but for the folders it does not import: .name and name~.
        static IEnumerable<string> Files(string folder, string named, UiJobWorker worker)
        {
            worker.ThrowIfCancelled();
            foreach (string file in Directory.EnumerateFiles(folder)) yield return $"{named}/{Path.GetFileName(file)}";
            foreach (string sub in Directory.EnumerateDirectories(folder))
            {
                string name = Path.GetFileName(sub);
                if (name.StartsWith(".", StringComparison.Ordinal) || name.EndsWith("~", StringComparison.Ordinal)) continue;
                foreach (string file in Files(sub, $"{named}/{name}", worker)) yield return file;
            }
        }

        /// <summary>Counts the project's models for <paramref name="recipes"/> as a job; <paramref name="over"/> hears the count when it is done.</summary>
        internal static void Start(IReadOnlyList<PrepareRecipe> recipes, Action<PrepareRecipeCount> over)
        {
            // The recipes are edited while the worker reads: it takes copies of what decides the match.
            var copies = recipes.Select(r => r == null ? null : new PrepareRecipe { namePattern = r.namePattern, folderPattern = r.folderPattern }).ToList();
            string assets = Application.dataPath;
            PrepareRecipeCount counted = null;
            new UiJob("Prepare: Count Models")
                .OnWorker("Reading the project's folders", worker => counted = Of(Files(assets, "Assets", worker), copies, worker.Alive))
                .Then((outcome, error) =>
                {
                    if (error != null) UvtLog.Error($"[{PrepareRunner.Tag}] the models were not counted: {error.Message}");
                    if (outcome == UiJobOutcome.Done && counted != null) over(counted);
                })
                .Start();
        }
    }
}
