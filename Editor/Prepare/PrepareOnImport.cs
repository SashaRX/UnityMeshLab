// PrepareOnImport.cs — prepares a model the first time it is imported, for a recipe with Run on
// First Import on (Project Settings ▸ Mesh Lab ▸ Prepare: Recipes; off in every recipe by default).
// A model is new when Unity imports it without import settings: no .meta yet, as a file just
// added to the project. PrepareOnImportWatcher hears of each import before it begins, through the
// one callback of Unity's that is no part of an asset's import (OnPreprocessAsset): a method for
// models would import every model of a project again as Mesh Lab comes into it. The import may run
// in an import worker (Parallel Import), so a new model is noted as a file under Library/, and the
// notes are the queue: the main editor takes them once its imports are over (the watcher's
// all-assets callback) or after a domain reload, and takes the waiting models through their recipes'
// chains as Prepare ▸ Apply would: as one job (PrepareJob), a model after another, the editor
// live meanwhile and Cancel in its place, each result logged. A model's note goes when that job
// is over, whichever way: a run cancelled or stopped by an error is not started again by itself,
// and the log names the models it did not reach. In play mode, while a player builds or while
// another operation holds the editor, the notes wait. In batch mode, where nothing draws, the
// models are prepared in the call. A reimport never runs it.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace SashaRX.MeshLab
{
    internal static class PrepareOnImport
    {
        const string NotesFolder = "MeshLabPrepareOnImport";

        static bool scheduled;

        /// <summary>Where new models are noted: Library/, shared by the editor and its import workers.</summary>
        static string Notes => Path.Combine(Path.GetDirectoryName(Application.dataPath) ?? ".", "Library", NotesFolder);

        static string NoteOf(string path) => Path.Combine(Notes, Hash128.Compute(path) + ".txt");

        /// <summary>A model is being imported, in whatever process: a new one is noted for the main editor.</summary>
        internal static void Imported(string path, bool isNew)
        {
            if (!isNew || string.IsNullOrEmpty(path)) return;
            try
            {
                Directory.CreateDirectory(Notes);
                File.WriteAllText(NoteOf(path), path);
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                UvtLog.Warn($"[{PrepareRunner.Tag}] '{path}' is new, but could not be noted for Run on First Import: {error.Message}");
            }
        }

        /// <summary>Whether <paramref name="path"/> waits to be prepared as a new model.</summary>
        internal static bool IsPending(string path) => File.Exists(NoteOf(path));

        /// <summary>
        /// In the main editor, after imports: a waiting model that was moved waits at its new
        /// path (<paramref name="moved"/>[i] from <paramref name="movedFrom"/>[i]), and the
        /// waiting models are prepared once the editor is idle.
        /// </summary>
        internal static void AfterImports(IReadOnlyList<string> moved, IReadOnlyList<string> movedFrom)
        {
            for (int i = 0; i < Math.Min(moved.Count, movedFrom.Count); i++)
            {
                if (!IsPending(movedFrom[i])) continue;
                Imported(moved[i], true);
                Remove(NoteOf(movedFrom[i]));
            }
            Schedule();
        }

        // After a domain reload (a script change, entering play mode) the notes are still there.
        [InitializeOnLoadMethod]
        static void AfterReload() => Schedule();

        static void Schedule()
        {
            if (scheduled || AssetDatabase.IsAssetImportWorkerProcess() || !Directory.Exists(Notes)) return;
            if (!Directory.EnumerateFiles(Notes, "*.txt").Any()) return;
            scheduled = true;
            UiLater.Run(RunPending);
        }

        // The run in flight took the notes it found; one imported meanwhile waits for its end.
        static bool running;

        internal const string JobTitle = "Prepare: Run on First Import";

        static void RunPending()
        {
            scheduled = false;
            if (running) return;
            // In play mode, while a player builds or another operation holds the editor, the models wait for it to be idle again.
            if (EditorApplication.isPlayingOrWillChangePlaymode || BuildPipeline.isBuildingPlayer || UiJob.BusyReason != null)
            {
                scheduled = true;
                UiLater.Run(RunPending);
                return;
            }
            if (!Directory.Exists(Notes)) return;
            var recipes = MeshLabProjectSettings.Instance.recipes;
            // No recipe runs on import, as in a project that never asked for it: no model's importer is opened to find that out.
            if (recipes == null || !recipes.Any(r => r != null && r.runOnImport))
            {
                foreach (string note in Directory.GetFiles(Notes, "*.txt")) Remove(note);
                return;
            }
            var notes = new List<string>();
            var paths = new List<string>();
            foreach (string note in Directory.GetFiles(Notes, "*.txt"))
            {
                string path = Read(note);
                // A note that names nothing is done with; the others go when their run is over.
                if (path == null) Remove(note);
                else
                {
                    notes.Add(note);
                    paths.Add(path);
                }
            }
            var targets = Waiting(paths, recipes);
            // No model takes a recipe that runs on import: their notes are done with.
            if (targets.Count == 0)
            {
                foreach (string note in notes) Remove(note);
                return;
            }
            // In batch mode nothing draws and the editor may quit before a job's frames come: in the call, as a batch run.
            if (Application.isBatchMode)
            {
                InTheCall(targets);
                foreach (string note in notes) Remove(note);
                return;
            }
            var job = Job(targets, (outcome, results) =>
            {
                running = false;
                foreach (string note in notes) Remove(note);
                // Models imported while the run was at work.
                Schedule();
            });
            // Not started: the notes stay, for the next imports or the next reload to look at.
            running = job.Start();
            if (!running)
                UvtLog.Warn($"[{PrepareRunner.Tag}] {JobTitle} was not started: {UiJob.BusyReason ?? "another operation holds the editor"}");
        }

        // Each model of the paths whose recipe runs on import, with its chain, named in the log when there is any.
        static List<(PrepareTarget target, PrepareChain chain)> Waiting(IReadOnlyList<string> paths, IReadOnlyList<PrepareRecipe> recipes)
        {
            var targets = new List<(PrepareTarget target, PrepareChain chain)>();
            foreach (string path in paths.Distinct(StringComparer.Ordinal))
            {
                // A model that cannot be read as a target is logged with its path and leaves the others to be prepared.
                try
                {
                    var chain = Chain(path, recipes, out var target);
                    if (chain != null) targets.Add((target, chain));
                }
                catch (Exception error)
                {
                    UvtLog.Error($"[{PrepareRunner.Tag}] '{path}': preparing it on import failed: {error}");
                }
            }
            if (targets.Count > 0)
                UvtLog.Info($"[{PrepareRunner.Tag}] new to the project, prepared by {(targets.Count == 1 ? "its recipe" : "their recipes")} on the first import: "
                    + string.Join(", ", targets.Select(t => $"'{t.target.AssetPath}'")));
            return targets;
        }

        // Batch mode: each model through its chain where it is called; a failure is logged and leaves the others to be prepared.
        static void InTheCall(List<(PrepareTarget target, PrepareChain chain)> targets)
        {
            foreach (var (target, chain) in targets)
            {
                try { PrepareRunner.Apply(target, chain).Log(); }
                catch (Exception error)
                {
                    UvtLog.Error($"[{PrepareRunner.Tag}] '{target.AssetPath}': preparing it on import failed: {error}");
                }
            }
        }

        static UiJob Job(List<(PrepareTarget target, PrepareChain chain)> targets, Action<UiJobOutcome, IReadOnlyList<PrepareResult>> over)
            => PrepareJob.Make(JobTitle, targets, true, (outcome, results) =>
            {
                PrepareRunner.LogRun("Run on First Import", targets.Count, outcome, results, false);
                if (outcome != UiJobOutcome.Done)
                {
                    var reached = new HashSet<string>(results.Select(r => r.Target.AssetPath), StringComparer.Ordinal);
                    var left = targets.Select(t => t.target.AssetPath).Where(p => !reached.Contains(p)).ToList();
                    if (left.Count > 0)
                        UvtLog.Warn($"[{PrepareRunner.Tag}] Run on First Import did not reach {string.Join(", ", left.Select(p => $"'{p}'"))}: "
                            + "it does not start again by itself; prepare them from the Prepare tab");
                }
                over?.Invoke(outcome, results);
            });

        /// <summary>
        /// The job that takes each model of <paramref name="paths"/> whose recipe runs on import through its chain, not
        /// started; null when none does. Each result is logged as its model's turn ends; <paramref name="over"/> hears
        /// how the job ended and the results of the models it reached, after the log has named those it did not.
        /// </summary>
        internal static UiJob JobFor(IReadOnlyList<string> paths, IReadOnlyList<PrepareRecipe> recipes,
            Action<UiJobOutcome, IReadOnlyList<PrepareResult>> over = null)
        {
            var targets = Waiting(paths, recipes);
            return targets.Count == 0 ? null : Job(targets, over);
        }

        static string Read(string note)
        {
            try { return File.ReadAllText(note); }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                UvtLog.Verbose($"[{PrepareRunner.Tag}] a Run on First Import note was not read: {error.Message}");
                return null;
            }
        }

        static void Remove(string note)
        {
            try { File.Delete(note); }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                UvtLog.Verbose($"[{PrepareRunner.Tag}] a Run on First Import note was not removed: {error.Message}");
            }
        }

        /// <summary>
        /// The chain Run on First Import applies to the model at <paramref name="path"/>, with its
        /// <paramref name="target"/>; null when it is no model (any more), or takes no recipe that runs on import.
        /// </summary>
        internal static PrepareChain Chain(string path, IReadOnlyList<PrepareRecipe> recipes, out PrepareTarget target)
        {
            target = PrepareTarget.ForAsset(path);
            if (target == null || target.Kind != PrepareTargetKind.ModelAsset) return null;
            // The first recipe that matches has the word, as in every run; the steps are built only for one that runs on import.
            var recipe = PrepareRecipes.Match(PrepareRecipes.Subjects(target), recipes).recipe;
            return recipe != null && recipe.runOnImport ? PrepareRecipes.Chain(target, recipes) : null;
        }
    }

    /// <summary>
    /// The main editor's call after each batch of imports, for PrepareOnImport, PreparedModels, the UV2 put on a model for one
    /// import, the files a command's run wrote and the jobs that watch the project's prefabs; and the call before the import of
    /// a model. Neither adds anything to an asset's import: Unity leaves OnPreprocessAsset and the all-assets callback out of
    /// what an import depends on. A method for models or textures here would import all of a project's again.
    /// </summary>
    internal sealed class PrepareOnImportWatcher : AssetPostprocessor
    {
        // In whatever process imports the asset, for every asset of the project: nothing but the look at a model.
        void OnPreprocessAsset()
        {
            if (!(assetImporter is ModelImporter model)) return;
            // An import a click ran in its own call is named in the log (never one of a job's steps).
            UiHoldMeter.Imported(assetPath);
            PrepareOnImport.Imported(assetPath, model.importSettingsMissing);
        }

        static void OnPostprocessAllAssets(string[] importedAssets, string[] deletedAssets, string[] movedAssets, string[] movedFromAssetPaths)
        {
            // A deleted model's note goes when the queue is run: the model is no model any more.
            if (importedAssets.Length + deletedAssets.Length + movedAssets.Length == 0) return;
            // First: whoever hears of the import after it finds the UV2 on the model.
            Uv2ForOneImport.AfterImports(importedAssets);
            PrepareOnImport.AfterImports(movedAssets, movedFromAssetPaths);
            PreparedModels.AfterImports(importedAssets, deletedAssets, movedAssets, movedFromAssetPaths);
            UvTransferTriedImports.AfterImports(importedAssets, deletedAssets);
            CommandRuns.AfterImports(importedAssets, deletedAssets);
            ChangeWatch.AfterImports(importedAssets.Concat(movedAssets), deletedAssets.Concat(movedFromAssetPaths));
        }
    }
}
