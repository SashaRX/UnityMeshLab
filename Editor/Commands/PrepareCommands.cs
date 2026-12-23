// PrepareCommands.cs — the commands of the Prepare chain, the one way a caller has models changed: the recipes, a preview
// that says what each step would change and which files that writes, and the Apply of that very preview.
//
// Apply takes nothing but a preview's run: what a person agreed to is what was shown to them. It makes the preview's
// targets and chains again from its arguments and refuses when anything they hang on has changed since (a model, the object
// in the scene, the recipe, a file to be written, Mesh Lab itself). The files to be written are copied first: an FBX, its
// import settings, a sidecar and a prefab have no Undo. At its end it says which files were written, told by the
// editor's own imports and the files' times, so a file nobody expected is in the list too.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.UnityMeshLab
{
    internal static class PrepareCommands
    {
        internal const string PreviewId = "prepare.preview", ApplyId = "prepare.apply";

        internal static IEnumerable<MeshLabCommand> All()
        {
            yield return new MeshLabCommand("prepare.recipes",
                "The project's Prepare recipes: which models each takes, its steps with their settings, and the requirements models are held to. A recipe is changed by a person in Project Settings > Mesh Lab > Prepare: Recipes.",
                CommandEffect.ReadOnly, Recipes)
            {
                Gives = "The recipes in their order (a model takes the first that fits it), the built-in one, and what each step does.",
                Guide = "settings",
            };
            yield return new MeshLabCommand(PreviewId,
                "Works out what Prepare would do to models and changes nothing: each step's changes and warnings, the errors that would stop it, and every file it would write. Steps: "
                + "Validate, Fix (repairs in the FBX), Preset (import settings), Materials, LOD, UV2 (lightmap UV), Collision, Colliders, Prefab. LOD, UV2 and Collision are off in a recipe until turned on: "
                + "ask for them with \"with\". They are made only for a model that has none.",
                CommandEffect.ReadOnly, Preview, CommandTargets.Parameters.Concat(PrepareChoice.Parameters).ToArray())
            {
                Gives = "For each model an outcome (would_change, nothing_to_change, stopped_by_errors, no_recipe) with its steps; writes: the files; and, for prepare.apply, the run to give it.",
                Guide = "prepare",
                Example = "{\"models\": [\"Assets/Props/SM_Chair.fbx\"], \"with\": [\"LOD\", \"Collision\"], \"lod_count\": 2}",
                TakesTime = true,
                NeedsIdleEditor = true,
            };
            yield return new MeshLabCommand(ApplyId,
                "Does what a preview showed, as it was shown. It refuses when a model, its files, the recipe or the settings changed since: preview again then. Get the person's consent to the preview's files first.",
                CommandEffect.WritesFiles, Apply,
                CommandParameter.Text("preview", $"The run of the {PreviewId} to carry out.").Needed(),
                CommandParameter.Texts(PrepareAnswers.Models, "Only these of the preview's models, named as the preview names them; all of them when left out."),
                CommandParameter.Flag("copies", "Whether the files are copied before they are changed. Without copies only your version control takes a change back.", true))
            {
                Gives = "For each model an outcome (applied, nothing_to_change, partly_applied, not_applied) with its steps; not_done: what the preview promised and a step did not make, with its reason; files: what was written; copies: where the files are as they were.",
                Changes = "The files the preview lists under writes: FBX files, their .meta files, _uv2data.asset files, prefabs. The LOD step gives the model's nodes the name …_LOD0 and rewrites the scenes and prefabs that use them to follow. "
                    + "Assets with unsaved edits are saved on the way. Files have no Undo: the copies' README.txt says how to put them back. An object of the scene is changed with Undo, in one step, and its scene is left unsaved.",
                Guide = "prepare",
                Example = "{\"preview\": \"20270104-153012-1\"}",
                TakesTime = true,
                NeedsIdleEditor = true,
            };
        }

        // ── prepare.recipes ──

        static void Recipes(CommandRun run)
        {
            var recipes = MeshLabProjectSettings.Instance.recipes.Where(r => r != null).ToList();
            run.Answer($"{MeshValidation.Plural(recipes.Count, "recipe", "recipes")}: {string.Join(", ", recipes.Select(r => r.name))}.", new Dictionary<string, object>
            {
                ["recipes"] = recipes.Select(r => (object)Of(r)).ToList(),
                ["built_in"] = Of(PrepareRecipe.StaticMeshes()),
                ["steps"] = new PrepareRecipe { colliderSurfaces = false }.Steps().Select(s => (object)new Dictionary<string, object> { ["step"] = s.Name, ["does"] = s.Purpose }).ToList(),
                ["collision_kinds"] = CollisionPresets.Kinds,
            });
        }

        static Dictionary<string, object> Of(PrepareRecipe recipe) => new Dictionary<string, object>
        {
            ["recipe"] = recipe.name,
            ["takes"] = recipe.Patterns(),
            ["on_first_import"] = recipe.runOnImport,
            ["steps_on"] = PrepareRecipe.StepNames.Where(recipe.Has).ToList(),
            ["steps_off"] = PrepareRecipe.StepNames.Where(s => !recipe.Has(s)).ToList(),
            ["fix_takes_out"] = recipe.fixScene,
            ["importer_preset"] = recipe.importerPreset == null ? null : AssetDatabase.GetAssetPath(recipe.importerPreset),
            ["lod_count"] = recipe.lodCount,
            ["collision_kind"] = string.IsNullOrEmpty(recipe.collisionKind) ? CollisionStep.DefaultKind : recipe.collisionKind,
            ["prefab_static"] = recipe.prefabStatic,
            ["requirements"] = ModelRequirements.Rows.Select(row => (object)Of(row, recipe.requirements ?? new ModelRequirements())).ToList(),
        };

        static Dictionary<string, object> Of(ModelRequirements.Row row, ModelRequirements of)
        {
            var told = new Dictionary<string, object> { ["check"] = row.Check, ["level"] = row.Get(of) };
            foreach (var limit in row.Limits) told[limit.Label] = Math.Round(limit.Get(of), 4);
            return told;
        }

        // ── prepare.preview ──

        static void Preview(CommandRun run)
        {
            var choice = PrepareChoice.Of(run.Arguments);
            var targets = CommandTargets.Of(run.Arguments, toWrite: true);
            var chains = new List<(PrepareTarget target, PrepareChain chain)>();
            var stamps = new Dictionary<PrepareTarget, (string files, string recipe)>();
            var results = new List<PrepareResult>();
            var failed = new List<object>();
            int unmatched = 0;
            PrepareChain Chain(PrepareTarget target)
            {
                var chain = choice.Chain(target);
                // A model of a folder that no recipe takes is not what the folder was named for.
                if (chain.Recipe == null && targets.FromFolders.Contains(target))
                {
                    unmatched++;
                    return null;
                }
                // Before the run reads anything: what changes while it goes on is a change it knows nothing of.
                stamps[target] = PrepareRunStamp.Kept(target, chain);
                return chain;
            }
            run.StartJob(targets.Stages(new UiJob("Agent: Preview Prepare"))
                .InSlices("Finding each model's recipe", () => targets.Chains(Chain, chains))
                .InSlices("Planning the steps", () => PrepareJob.Targets(chains, false, results.Add, (target, error) => failed.Add(ModelCommands.Failed(target, error)))),
                outcome => Previewed(run, outcome, results, failed, stamps, unmatched, chains.Count - results.Count - failed.Count));
        }

        static void Previewed(CommandRun run, UiJobOutcome outcome, List<PrepareResult> results, List<object> failed,
            Dictionary<PrepareTarget, (string files, string recipe)> stamps, int unmatched, int notReached)
        {
            var writes = PrepareWrites.Of(results);
            var files = PrepareAnswers.FilesOf(writes);
            var told = new Dictionary<string, object> { ["outcomes"] = PrepareAnswers.Counts(results) };
            ModelCommands.AddTo(told, failed, notReached);
            if (unmatched > 0) told["no_recipe_takes"] = $"{unmatched} more models of the folders";
            told["writes"] = files.Select(f => (object)new Dictionary<string, object> { ["file"] = f.Key, ["what"] = f.Value }).ToList();
            if (writes.objects.Count > 0) told["changes_in_the_scene_with_undo"] = writes.objects;
            var also = Also(results);
            if (also.Count > 0) told["also"] = also;
            Remember(run, results, stamps, files.Keys);
            bool any = writes.Any && outcome == UiJobOutcome.Done;
            run.Answer(writes.Words(), ModelCommands.With(told, new Dictionary<string, object> { ["checks"] = PrepareAnswers.Checks(results), [PrepareAnswers.Models] = results.Select(PrepareAnswers.Of).ToList() }),
                failed.Count == 0 && notReached == 0,
                any ? $"To do it: tell the person which files are written, get their consent, then {ApplyId} {{\"preview\": \"{run.Id}\"}}." : null,
                () => ModelCommands.With(told, PrepareAnswers.InShort(results)));
        }

        // What the list of files does not say of what an Apply does.
        static List<object> Also(IReadOnlyList<PrepareResult> results)
        {
            var also = new List<object>();
            var renamed = results.Where(r => !r.BlocksApply && r.Steps.Any(s => s.Step.Name == LodStep.StepName && s.Changes)).Select(r => PrepareAnswers.NameOf(r.Target)).ToList();
            if (renamed.Count > 0) also.Add($"The LOD step names the models' nodes …_LOD0 where they are not named so yet: the scenes and prefabs of the project that use {PrepareRunStamp.Named(renamed)} are rewritten to follow.");
            var dirty = Enumerable.Range(0, SceneManager.sceneCount).Select(SceneManager.GetSceneAt)
                .Where(s => s.isLoaded && s.isDirty).Select(s => string.IsNullOrEmpty(s.path) ? "a scene never saved" : s.path).ToList();
            if (dirty.Count > 0 && results.Any(r => r.Changes)) also.Add($"Unsaved changes in {string.Join(", ", dirty)}: where such a scene uses a model, Fix leaves objects in its file and LOD does not rename its nodes. Ask the person to save first.");
            return also;
        }

        // What Apply holds the project against: the targets with what their run hangs on, and the files as they are.
        static void Remember(CommandRun run, List<PrepareResult> results, Dictionary<PrepareTarget, (string files, string recipe)> stamps, IEnumerable<string> files)
        {
            run.Kept["mesh_lab"] = EditorCommands.Version;
            run.Kept[PrepareAnswers.Files] = files.ToDictionary(f => f, f => (object)StampOf(f));
            run.Kept["targets"] = results.Where(r => r.Changes && !r.BlocksApply).Select(r => (object)new Dictionary<string, object>
            {
                ["name"] = PrepareAnswers.NameOf(r.Target),
                ["object"] = r.Target.SceneObject == null ? 0 : r.Target.SceneObject.GetInstanceID(),
                [PrepareAnswers.Files] = stamps[r.Target].files,
                ["recipe"] = stamps[r.Target].recipe,
                ["steps"] = r.Steps.Where(s => s.Changes).Select(s => s.Step.Name).ToList(),
            }).ToList();
        }

        // A file as it stands: its length and time, and its import settings'.
        static string StampOf(string path) => $"{LengthAndTime(path)} {LengthAndTime(path + ".meta")}";

        static string LengthAndTime(string path)
        {
            var file = new FileInfo(path);
            return file.Exists ? FormattableString.Invariant($"{file.Length} {file.LastWriteTimeUtc.Ticks}") : "none";
        }

        // ── prepare.apply ──

        // A target of the preview, as its record names it.
        sealed class Agreed
        {
            internal string name, files, recipe;
            internal int id;
            internal List<string> steps;
            internal PrepareTarget target;
        }

        static void Apply(CommandRun run)
        {
            string previewed = run.Arguments.Text("preview").Trim();
            var record = CommandRuns.Record(previewed) ?? throw new CommandRefusedException($"There is no run '{previewed}': make a preview first ({PreviewId}) and give its run.");
            if (record.TryGetValue("command", out object command) && command as string != PreviewId) throw new CommandRefusedException($"The run {previewed} is a {command}: {ApplyId} takes the run of a {PreviewId}.");
            if (record.TryGetValue("state", out object state) && state as string != CommandRun.Word(CommandState.Done)) throw new CommandRefusedException($"The preview {previewed} is {state}: only one that is done can be carried out.");
            if (!(record.TryGetValue("kept", out object keeps) && keeps is Dictionary<string, object> kept) || !(kept["targets"] is List<object> listed) || !(kept[PrepareAnswers.Files] is Dictionary<string, object> files))
                throw new CommandRefusedException($"The record of the preview {previewed} is not whole: preview again.");
            if (kept["mesh_lab"] as string != EditorCommands.Version) throw new CommandRefusedException("Mesh Lab was updated since the preview: preview again.");
            var agreed = listed.Cast<Dictionary<string, object>>().Select(t => new Agreed
            {
                name = (string)t["name"], files = (string)t[PrepareAnswers.Files], recipe = (string)t["recipe"], id = (int)(long)t["object"],
                steps = ((List<object>)t["steps"]).Cast<string>().ToList(),
            }).ToList();
            if (agreed.Count == 0) throw new CommandRefusedException($"The preview {previewed} has nothing to do: no model would change, or errors stop those that would.");
            agreed = Chosen(agreed, run.Arguments.Texts(PrepareAnswers.Models));
            var asked = CommandArguments.Take(CommandCatalogue.Find(PreviewId), (Dictionary<string, object>)record["arguments"], new List<string>());
            Carry(run, previewed, agreed, files, PrepareChoice.Of(asked));
        }

        // The models named, of those the preview would change.
        static List<Agreed> Chosen(List<Agreed> agreed, IReadOnlyList<string> names)
        {
            if (names.Count == 0) return agreed;
            var chosen = new List<Agreed>();
            foreach (string name in names.Select(n => n.Trim().Replace('\\', '/')))
            {
                var found = agreed.Where(a => string.Equals(a.name, name, StringComparison.OrdinalIgnoreCase)).ToList();
                if (found.Count == 0) throw new CommandRefusedException($"The preview would not change '{name}', or errors stop it. It would change {string.Join(", ", agreed.Take(20).Select(a => a.name))}{(agreed.Count > 20 ? "…" : "")}.");
                chosen.AddRange(found.Except(chosen));
            }
            return chosen;
        }

        static void Carry(CommandRun run, string previewed, List<Agreed> agreed, Dictionary<string, object> files, PrepareChoice choice)
        {
            string changed = null;
            var began = DateTime.UtcNow;
            var chains = new List<(PrepareTarget target, PrepareChain chain)>();
            var results = new List<PrepareResult>();
            var failed = new List<object>();
            // Only what the chosen models write: a preview's other files stay as they are.
            var written = new List<string>();
            var backup = run.Arguments.Flag("copies") ? FileBackup.Detached($"prepare.apply {run.Id}, asked for through Mesh Lab's commands", null, at: CommandRuns.CopiesOf(run.Id)) : null;

            IEnumerator<float> Compare()
            {
                for (int i = 0; i < agreed.Count; i++)
                {
                    changed = Differs(agreed[i], files, choice, chains, written);
                    if (changed != null) yield break;
                    yield return (i + 1f) / agreed.Count;
                }
            }
            void Copy(UiJobWorker worker)
            {
                if (changed != null) return;
                CommandRuns.DropOld();
                if (backup == null) return;
                for (int i = 0; i < written.Count; i++)
                {
                    worker.ThrowIfCancelled();
                    worker.Report((float)i / written.Count, Path.GetFileName(written[i]));
                    backup.Add(written[i]);
                }
                var not = backup.CopyFailures();
                if (not.Count > 0) changed = $"The files could not be copied first, nothing was changed: {string.Join("; ", not)}. Give copies: false to go on without copies.";
            }
            IEnumerator<float> Prepare() => changed != null ? Enumerable.Empty<float>().GetEnumerator()
                : PrepareJob.Targets(chains, true, result => { result.Log(); results.Add(result); }, (target, error) => failed.Add(ModelCommands.Failed(target, error)));

            run.StartJob(new UiJob("Agent: Apply Prepare")
                .InSlices("Checking that nothing changed since the preview", Compare)
                .OnWorker("Copying the files first", Copy)
                .InSlices("Preparing the models", Prepare),
                outcome =>
                {
                    if (changed != null)
                    {
                        backup?.Discard();
                        throw new CommandRefusedException(changed);
                    }
                    // Stopped before the first model: nothing was changed, and nothing is to be put back.
                    bool none = results.Count + failed.Count == 0;
                    if (none) backup?.Discard();
                    else backup?.Dispose();
                    Applied(run, previewed, agreed, results, failed, chains.Count, written, began, none ? null : backup);
                });
        }

        // Makes a target's chain again, as its preview made it; what no longer holds, or null.
        static string Differs(Agreed of, Dictionary<string, object> files, PrepareChoice choice, List<(PrepareTarget target, PrepareChain chain)> chains, List<string> written)
        {
            const string again = " changed since the preview: preview again.";
            of.target = of.id == 0 ? PrepareTarget.ForAsset(of.name) : PrepareTarget.ForSceneObject(EditorUtility.InstanceIDToObject(of.id) as GameObject);
            if (of.target == null) return $"{of.name} is gone since the preview: preview again.";
            var chain = choice.Chain(of.target);
            var (now, recipe) = PrepareRunStamp.Kept(of.target, chain);
            if (recipe != of.recipe) return $"The recipe of {of.name}, or a setting it takes," + again;
            if (now != of.files) return of.name + again;
            foreach (string file in FilesOf(of.target))
            {
                if (!files.TryGetValue(file, out object then) || written.Contains(file)) continue;
                if (StampOf(file) != then as string) return file + again;
                written.Add(file);
            }
            chains.Add((of.target, chain));
            return null;
        }

        // Every file a run over the target may write.
        static IEnumerable<string> FilesOf(PrepareTarget target)
        {
            string model = target.ModelPath;
            if (target.Kind == PrepareTargetKind.PrefabAsset) yield return target.AssetPath;
            if (target.Kind == PrepareTargetKind.ModelAsset) yield return PrefabStep.VariantPath(target.AssetPath);
            if (model == null) yield break;
            yield return model;
            yield return SidecarStore.PathFor(model);
        }

        static void Applied(CommandRun run, string previewed, List<Agreed> agreed, List<PrepareResult> results, List<object> failed, int asked, List<string> written, DateTime began, FileBackup backup)
        {
            var notDone = NotDone(agreed, results);
            int notReached = asked - results.Count - failed.Count;
            var files = Written(run, written, began);
            var told = new Dictionary<string, object> { ["preview"] = previewed, ["outcomes"] = PrepareAnswers.Counts(results) };
            ModelCommands.AddTo(told, failed, notReached);
            if (notDone.Count > 0) told["not_done"] = notDone;
            told[PrepareAnswers.Files] = files;
            if (backup != null && backup.Any) told["copies"] = new Dictionary<string, object> { ["folder"] = backup.Folder.Replace('\\', '/'), ["how_to_put_them_back"] = "README.txt in it" };
            var others = OtherCopies(began);
            if (others.Count > 0) told["copies_of_the_scenes_and_prefabs_rewritten"] = others;
            var scenes = results.Where(r => r.Target.Kind == PrepareTargetKind.SceneObject && r.ChangesMade && r.Target.SceneObject != null).Select(r => r.Target.SceneObject.scene.path).Distinct().ToList();
            int stopped = results.Count(r => r.Refused != null);
            bool ok = failed.Count == 0 && notReached == 0 && stopped == 0 && notDone.Count == 0;
            string models = MeshValidation.Plural(results.Count(r => r.ChangesMade), "model", "models");
            run.Answer($"{models} prepared, {MeshValidation.Plural(files.Count, "file", "files")} written{(ok ? "" : "; not everything was done, see not_done, failed and the models' outcomes")}.",
                ModelCommands.With(told, new Dictionary<string, object> { ["checks"] = PrepareAnswers.Checks(results), [PrepareAnswers.Models] = results.Select(PrepareAnswers.Of).ToList() }), ok,
                scenes.Count == 0 ? null : $"Objects were changed in {string.Join(", ", scenes.Select(s => string.IsNullOrEmpty(s) ? "a scene never saved" : s))}, which is not saved: tell the person to look and save it (Undo takes it back).",
                () => ModelCommands.With(told, PrepareAnswers.InShort(results)));
        }

        // A step that could not make what its plan promised leaves a warning, and the run goes on: it is said here for itself.
        static List<object> NotDone(List<Agreed> agreed, List<PrepareResult> results)
        {
            var notDone = new List<object>();
            foreach (var result in results)
            {
                var of = agreed.FirstOrDefault(a => a.target == result.Target);
                if (of == null) continue;
                foreach (var step in result.Steps.Where(s => of.steps.Contains(s.Step.Name) && !(s.Changes && s.Made)))
                    notDone.Add(new Dictionary<string, object>
                    {
                        [PrepareAnswers.Model] = of.name,
                        ["step"] = step.Step.Name,
                        ["because"] = step.Report.Lines.Where(l => l.level >= PrepareLevel.Warning).OrderByDescending(l => l.level).Select(l => l.message).FirstOrDefault() ?? result.Refused ?? step.Summary,
                    });
            }
            return notDone;
        }

        // The files written since the run began, of those the preview named and of all the editor imported meanwhile (a prefab
        // imported again because its model changed was not written).
        static List<object> Written(CommandRun run, List<string> named, DateTime began)
        {
            bool Newer(string path) => File.Exists(path) && File.GetLastWriteTimeUtc(path) >= began;
            var files = new List<object>();
            foreach (string path in new SortedSet<string>(named.Concat(run.TouchedAssets), StringComparer.Ordinal))
            {
                bool exists = File.Exists(path), file = Newer(path), settings = Newer(path + ".meta");
                if (exists && !file && !settings) continue;
                if (!exists && !run.TouchedAssets.Contains(path)) continue;
                files.Add(new Dictionary<string, object>
                {
                    ["file"] = path,
                    ["what"] = !exists ? "deleted" : File.GetCreationTimeUtc(path) >= began && !named.Contains(path) ? "made" : file ? "written" : "its import settings",
                });
            }
            return files;
        }

        // A renamed node's scenes and prefabs are copied by the rename itself, a folder a model.
        static List<string> OtherCopies(DateTime began)
            => !Directory.Exists(FileBackup.FolderName) ? new List<string>()
                : Directory.GetDirectories(FileBackup.FolderName).Where(d => Directory.GetCreationTimeUtc(d) >= began).Select(d => d.Replace('\\', '/')).OrderBy(d => d, StringComparer.Ordinal).ToList();
    }
}
