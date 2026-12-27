// PrepareCommands.cs — the commands of the Prepare chain, the one way a caller has models changed: the recipes, a preview
// that says what each step would change and which files that writes, and the Apply of that very preview.
//
// Apply takes nothing but a preview's run: what a person agreed to is what was shown to them. It makes the preview's
// targets, chains and plans again from its arguments and refuses when anything they hang on has changed since (a model,
// the object in the scene, the recipe, a file to be written, Mesh Lab itself) or when the plans say anything else than
// they did (PreparePromise: a material of the project, an open scene). The files are copied first: an FBX, its import
// settings, a sidecar and a prefab have no Undo. What a step rewrites beyond a model's own files (the scenes that use a
// renamed node) goes into the same copies as it is written. At its end it says which files were written, told by the
// editor's own imports and the files' times, so a file nobody expected is in the list too, and which of the promises were
// not kept.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.MeshLab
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
                "Works out what Prepare would do to models and changes nothing: each step's changes and warnings, the errors that would stop it, and the files it would write (what a LOD's new names rewrite elsewhere in the project is told under also). Steps: "
                + "Validate, Fix (repairs in the FBX), Preset (import settings), Materials, LOD, UV2 (lightmap UV), Collision, Colliders, Prefab. LOD, UV2 and Collision are off in a recipe until turned on: "
                + "ask for them with \"with\". LODs and collision are made only for a model that has none. UV2 is made for every model that has none made by Mesh Lab and kept beside its FBX "
                + "(a lightmap UV that came with the file is replaced; with uv2_kept_beside_the_fbx false in editor.status it lasts only until the model is imported again).",
                CommandEffect.ReadOnly, Preview, CommandTargets.Parameters.Concat(PrepareChoice.Parameters).ToArray())
            {
                Gives = "For each model an outcome (would_change, nothing_to_change, stopped_by_errors, no_recipe) with its steps, whose findings name what a step cannot make, and the number of its warnings; writes: the files that change or may change; also: what the list of files does not say, to be told to the person too; and, for prepare.apply, the run to give it.",
                Guide = "prepare",
                Example = "{\"models\": [\"Assets/Props/SM_Chair.fbx\"], \"with\": [\"LOD\", \"Collision\"], \"lod_count\": 2}",
                TakesTime = true,
                NeedsIdleEditor = true,
            };
            yield return new MeshLabCommand(ApplyId,
                "Does what a preview showed, as it was shown. It refuses when a model, its files, the recipe or the settings changed since: preview again then. Get the person's consent to the preview's files first.",
                CommandEffect.WritesFiles, Apply,
                CommandParameter.Text("preview", "The run of the preview to carry out, as its answer gives it.").Needed(),
                CommandParameter.Texts(PrepareAnswers.Models, "Only these of the preview's models, named as the preview names them; all of them when left out."),
                CommandParameter.Flag("copies", "Whether the files are copied before they are changed. Without copies only your version control takes a change back.", true))
            {
                Gives = "For each model an outcome (applied, nothing_to_change, partly_applied, not_applied) with its steps; not_done: what the preview named and a step did not make, with its reason; files: what was written; copies: the folder with the files as they were; "
                    + "left_out_of_the_preview: the models it did not touch because errors stop them, no recipe takes them or a step cannot make what they lack; no_recipe_takes: how many more models of the folders no recipe takes "
                    + "(neither is given when models names some of the preview's). A scene object stands under models by its name now, since the Prefab step takes SM_ off it; not_done names it as the preview did.",
                Changes = "The files the preview lists under writes: FBX files, their .meta files, _uv2data.asset files, prefabs. The LOD step gives the model's nodes the name …_LOD0 and rewrites the scenes, prefabs and other assets that use them to follow; they are copied too. "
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
            var targets = CommandTargets.Of(run, toWrite: true);
            var chains = new List<(PrepareTarget target, PrepareChain chain)>();
            var stamps = new Dictionary<PrepareTarget, (string files, string recipe)>();
            var outcome = new Outcome();
            PrepareChain Chain(PrepareTarget target)
            {
                var chain = choice.Chain(target);
                // A model of a folder that no recipe takes is not what the folder was named for.
                if (chain.Recipe == null && targets.FromFolders.Contains(target))
                {
                    outcome.unmatched.Add(target);
                    return null;
                }
                // Before the run reads anything: what changes while it goes on is a change it knows nothing of.
                stamps[target] = PrepareRunStamp.Kept(target, chain);
                return chain;
            }
            run.StartJob(targets.Stages(new UiJob("Agent: Preview Prepare"))
                .InSlices("Finding each model's recipe", () => targets.Chains(Chain, chains))
                .InSlices("Planning the steps", () => PrepareJob.Targets(chains, false, outcome.Add, outcome.Failed)),
                ended => Previewed(run, ended, outcome, stamps, outcome.NotReached(targets.All)));
        }

        // What a run over models came to: the results, and the models it has none of, with why.
        sealed class Outcome
        {
            internal readonly List<PrepareResult> results = new List<PrepareResult>();
            internal readonly List<object> failed = new List<object>();
            /// <summary>The models of the folders that no recipe takes.</summary>
            internal readonly HashSet<PrepareTarget> unmatched = new HashSet<PrepareTarget>();
            // A model an error stopped may have its result too: it is one model.
            readonly HashSet<PrepareTarget> reached = new HashSet<PrepareTarget>();

            internal void Add(PrepareResult result)
            {
                results.Add(result);
                reached.Add(result.Target);
            }

            internal void Failed(PrepareTarget target, Exception error)
            {
                failed.Add(ModelCommands.Failed(target, error));
                reached.Add(target);
            }

            internal List<object> NotReached(IEnumerable<PrepareTarget> of)
                => of.Where(t => !reached.Contains(t) && !unmatched.Contains(t)).Select(t => (object)PrepareAnswers.NameOf(t)).ToList();
        }

        static void Previewed(CommandRun run, UiJobOutcome ended, Outcome outcome, Dictionary<PrepareTarget, (string files, string recipe)> stamps, List<object> notReached)
        {
            var results = outcome.results;
            var writes = PrepareWrites.Of(results);
            var files = PrepareAnswers.FilesOf(writes);
            var told = new Dictionary<string, object> { ["outcomes"] = PrepareAnswers.Counts(results) };
            ModelCommands.AddTo(told, outcome.failed, notReached);
            if (outcome.unmatched.Count > 0) told[NoRecipe] = Unmatched(outcome.unmatched.Count);
            told["writes"] = files.Select(f => (object)new Dictionary<string, object> { ["file"] = f.Key, ["what"] = f.Value }).ToList();
            var objects = PrepareAnswers.ObjectsOf(writes);
            if (objects.Count > 0) told["changes_in_the_scene_with_undo"] = objects;
            var also = Also(results);
            if (also.Count > 0) told["also"] = also;
            Remember(run, outcome, stamps, files.Keys);
            string list = files.Count > PrepareAnswers.RowsInShort ? $"which files are written (all {files.Count} are in the run's file, under result, writes)" : "which files are written";
            string words = Words(writes, outcome, notReached.Count);
            if (ended == UiJobOutcome.Cancelled) words = $"Stopped before its end, so it cannot be carried out: preview again. Of the models it had looked at by then: {words}";
            run.Answer(words, ModelCommands.With(told, new Dictionary<string, object> { ["checks"] = PrepareAnswers.Checks(results), [PrepareAnswers.Models] = PrepareAnswers.Of(results) }),
                outcome.failed.Count == 0 && notReached.Count == 0,
                writes.Any && ended == UiJobOutcome.Done ? $"To do it: tell the person {list}, get their consent, then {run.Way.Apply(run.Id)}." : null,
                () => PrepareAnswers.InShort(told, results));
        }

        // What an Apply would write, and the models it would not touch: silence about those would read as nothing being wrong.
        static string Words(PrepareWrites writes, Outcome outcome, int notReached)
        {
            var rest = new List<string>();
            void Rest(int count, string one, string more) { if (count > 0) rest.Add($"{PrepareAnswers.Counted(count)} {(count == 1 ? one : more)}"); }
            if (writes.Any) Rest(writes.stopped, "is stopped by its errors", "are stopped by their errors");
            Rest(outcome.results.Count(r => r.NoRecipe) + outcome.unmatched.Count, "is taken by no recipe", "are taken by no recipe");
            // LODs that cannot be made change nothing: that is not a model as its recipe wants it.
            Rest(outcome.results.Count(r => !r.BlocksApply && StepWarning(r) != null), "has warnings of a step, see its findings", "have warnings of a step, see their findings");
            Rest(outcome.failed.Count, "could not be looked at", "could not be looked at");
            Rest(notReached, "was not reached", "were not reached");
            string would = writes.Any || writes.stopped > 0 || rest.Count == 0 ? writes.Words() : "Nothing would be written.";
            return rest.Count == 0 ? would : $"{would} {string.Join(", ", rest)}.";
        }

        // What a step (none that only checks) could not do or warns of, the first of it; null for nothing.
        static string StepWarning(PrepareResult result)
            => result.Steps.Where(s => !(s.Step is ICheckStep)).SelectMany(s => s.Report.Lines.Where(l => l.level == PrepareLevel.Warning).Select(l => $"{s.Step.Name}: {l.message}")).FirstOrDefault();

        // What the list of files does not say of what an Apply does.
        static List<object> Also(IReadOnlyList<PrepareResult> results)
        {
            var also = new List<object>();
            var renamed = results.Where(r => !r.BlocksApply && Plans(r, LodStep.StepName)).Select(r => PrepareAnswers.NameOf(r.Target)).ToList();
            if (renamed.Count > 0) also.Add($"The LOD step names the models' nodes …_LOD0 where they are not named so yet: the scenes, prefabs and other assets of the project that use {PrepareRunStamp.Named(renamed)} are rewritten to follow.");
            var dirty = Enumerable.Range(0, SceneManager.sceneCount).Select(SceneManager.GetSceneAt)
                .Where(s => s.isLoaded && s.isDirty).Select(s => string.IsNullOrEmpty(s.path) ? "a scene never saved" : s.path).ToList();
            if (dirty.Count > 0 && results.Any(r => r.Changes)) also.Add($"Unsaved changes in {string.Join(", ", dirty)}: where such a scene uses a model, Fix leaves objects in its file, and LOD makes no LODs while the model's nodes are not named …_LOD0. Ask the person to save first.");
            var stage = PrefabStageUtility.GetCurrentPrefabStage();
            if (stage != null && renamed.Count > 0) also.Add($"The prefab {stage.assetPath} is open: where it uses a model whose nodes are not named …_LOD0 yet, LOD makes no LODs. Ask the person to close it first.");
            // An object's own steps leave its scene unsaved, and the next model's file is not changed under an unsaved scene.
            foreach (var scene in results.Where(r => r.Target.Kind == PrepareTargetKind.SceneObject && r.Target.SceneObject != null && r.Changes && !r.BlocksApply).GroupBy(r => PlaceOf(r.Target.SceneObject)))
                if (scene.Skip(1).Any(r => Plans(r, LodStep.StepName) || Plans(r, FixStep.StepName)))
                    also.Add($"{scene.Count()} objects of {scene.Key} are prepared: the first leaves the scene unsaved, and the FBX files of the others are then not cleaned up or given LODs. Give the FBX files themselves, or preview and apply the objects one at a time, with the scene saved between.");
            return also;
        }

        static bool Plans(PrepareResult result, string step) => result.Steps.Any(s => s.Step.Name == step && s.Changes);

        // A scene number can be reused after restarting the editor. Reloads keep this key.
        static string SceneSession()
        {
            const string key = "SashaRX.UnityMeshLab.Prepare.SceneSession";
            string session = SessionState.GetString(key, "");
            if (session.Length != 0) return session;
            session = Guid.NewGuid().ToString("N");
            SessionState.SetString(key, session);
            return session;
        }

        // What Apply holds the project against: the targets with what their run hangs on and what was said of them, the files as
        // they are, and the models it will leave out.
        static void Remember(CommandRun run, Outcome outcome, Dictionary<PrepareTarget, (string files, string recipe)> stamps, IEnumerable<string> files)
        {
            run.Kept["mesh_lab"] = EditorCommands.Version;
            if (outcome.results.Any(r => r.Changes && !r.BlocksApply && r.Target.SceneObject != null))
                run.Kept["scene_session"] = SceneSession();
            run.Kept[PrepareAnswers.Files] = files.ToDictionary(f => f, f => (object)StampOf(f));
            run.Kept["targets"] = outcome.results.Where(r => r.Changes && !r.BlocksApply).Select(r => (object)new Dictionary<string, object>
            {
                ["name"] = PrepareAnswers.NameOf(r.Target),
                ["object"] = r.Target.SceneObject == null ? 0 : r.Target.SceneObject.SessionId(),
                [PrepareAnswers.Files] = stamps[r.Target].files,
                ["recipe"] = stamps[r.Target].recipe,
                ["plan"] = PreparePromise.Of(r).Select(p => (object)p.Kept()).ToList(),
            }).ToList();
            string Why(PrepareResult r) => r.NoRecipe ? "no recipe takes it" : r.BlocksApply ? "errors stop it" : r.Changes ? null : StepWarning(r);
            run.Kept[LeftOut] = outcome.results.Select(r => (r.Target, why: Why(r))).Where(r => r.why != null)
                .Select(r => (object)new Dictionary<string, object> { [PrepareAnswers.Model] = PrepareAnswers.NameOf(r.Target), ["because"] = r.why })
                .Concat(outcome.failed).ToList();
            if (outcome.unmatched.Count > 0) run.Kept[NoRecipe] = Unmatched(outcome.unmatched.Count);
        }

        const string LeftOut = "left_out_of_the_preview", NoRecipe = "no_recipe_takes";

        static string Unmatched(int count) => $"{count} more {(count == 1 ? "model" : "models")} of the folders";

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
            internal List<PreparePromise> plan;
            internal PrepareTarget target;
        }

        // The preview an Apply carries out: what of it was asked for, and what it was made against.
        sealed class Consent
        {
            internal string preview;
            internal List<Agreed> agreed;
            /// <summary>The files the preview named, each with its stamp.</summary>
            internal Dictionary<string, object> files;
            /// <summary>The models of the preview nothing is done to, with why; none when the caller named the models.</summary>
            internal List<object> leftOut;
            /// <summary>How many more models of the folders no recipe takes, in words, as the preview said it; null for none.</summary>
            internal object unmatched;
            internal PrepareChoice choice;

            /// <summary>The files copied before the first is changed: what the preview named and what is there already of the rest.</summary>
            internal readonly List<string> copied = new List<string>();
            /// <summary>How each model and its sidecar stood when it was last looked at: none is changed that another program wrote since.</summary>
            internal readonly Dictionary<string, string> stands = new Dictionary<string, string>(StringComparer.Ordinal);
            /// <summary>The models and sidecars of the targets the run has come to: from then on their changes are its own.</summary>
            internal readonly HashSet<string> changed = new HashSet<string>(StringComparer.Ordinal);
            /// <summary>Those that another program wrote during the run and the run therefore left alone.</summary>
            internal readonly HashSet<string> leftAlone = new HashSet<string>(StringComparer.Ordinal);
            /// <summary>The files a run over the models may write that are not there yet.</summary>
            internal readonly HashSet<string> absent = new HashSet<string>(StringComparer.Ordinal);
            internal readonly List<(PrepareTarget target, PrepareChain chain)> chains = new List<(PrepareTarget target, PrepareChain chain)>();
        }

        static void Apply(CommandRun run)
        {
            string previewed = run.Arguments.Text("preview").Trim();
            var record = CommandRuns.Record(previewed) ?? throw new CommandRefusedException($"There is no run '{previewed}': make a preview first ({run.Way.Name(PreviewId)}) and give its run.");
            if (record.TryGetValue("command", out object command) && command as string != PreviewId) throw new CommandRefusedException($"The run {previewed} is a {run.Way.Name($"{command}")}: {run.Way.Name(ApplyId)} takes the run of a {run.Way.Name(PreviewId)}.");
            if (record.TryGetValue("state", out object state) && state as string != CommandRun.Word(CommandState.Done)) throw new CommandRefusedException($"The preview {previewed} is {state}: only one that is done can be carried out.");
            if (!(record.TryGetValue("kept", out object keeps) && keeps is Dictionary<string, object> kept) || !(kept["targets"] is List<object> listed) || !(kept[PrepareAnswers.Files] is Dictionary<string, object> files))
                throw new CommandRefusedException($"The record of the preview {previewed} is not whole: preview again.");
            if (kept["mesh_lab"] as string != EditorCommands.Version) throw new CommandRefusedException("Mesh Lab was updated since the preview: preview again.");
            var agreed = listed.Cast<Dictionary<string, object>>().Select(t => new Agreed
            {
                name = (string)t["name"], files = (string)t[PrepareAnswers.Files], recipe = (string)t["recipe"], id = (int)(long)t["object"],
                plan = ((List<object>)t["plan"]).Cast<Dictionary<string, object>>().Select(PreparePromise.From).ToList(),
            }).ToList();
            if (agreed.Count == 0) throw new CommandRefusedException($"The preview {previewed} has nothing to do: no model would change, or errors stop those that would.");
            var names = run.Arguments.SomeTexts(PrepareAnswers.Models, "all of the preview's");
            var asked = CommandArguments.Take(CommandCatalogue.Find(PreviewId), (Dictionary<string, object>)record["arguments"], new List<string>());
            var chosen = Chosen(agreed, names);
            if (chosen.Any(a => a.id != 0) && (!kept.TryGetValue("scene_session", out object session) || session as string != SceneSession()))
                throw new CommandRefusedException("This scene preview belongs to another or unknown editor session. Preview again.");
            Carry(run, new Consent
            {
                preview = previewed,
                agreed = chosen,
                files = files,
                leftOut = names.Count == 0 ? (List<object>)kept[LeftOut] : new List<object>(),
                unmatched = names.Count == 0 && kept.TryGetValue(NoRecipe, out object unmatched) ? unmatched : null,
                choice = PrepareChoice.Of(asked),
            });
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

        static void Carry(CommandRun run, Consent consent)
        {
            string changed = null;
            var began = DateTime.UtcNow;
            var outcome = new Outcome();
            var backup = run.Arguments.Flag("copies") ? FileBackup.Detached($"prepare.apply {run.Id}, asked for through Mesh Lab's commands", null, at: CommandRuns.CopiesOf(run.Id)) : null;

            IEnumerator<float> Compare()
            {
                for (int i = 0; i < consent.agreed.Count; i++)
                {
                    changed = Differs(consent.agreed[i], consent);
                    if (changed != null) yield break;
                    yield return (i + 1f) / consent.agreed.Count;
                }
            }
            IEnumerator<float> PlanAgain()
            {
                if (changed != null) yield break;
                var plans = new List<PrepareResult>();
                using (var planning = PrepareJob.Targets(consent.chains, false, plans.Add,
                    (target, error) => changed ??= $"{PrepareAnswers.NameOf(target)} could not be looked at again, nothing was changed: {error.Message}"))
                    while (changed == null && planning.MoveNext()) yield return planning.Current;
                changed ??= OtherPlan(consent, plans);
            }
            void Copy(UiJobWorker worker)
            {
                if (changed != null) return;
                CommandRuns.DropOld(consent.preview);
                if (backup == null) return;
                for (int i = 0; i < consent.copied.Count; i++)
                {
                    worker.ThrowIfCancelled();
                    worker.Report((float)i / consent.copied.Count, Path.GetFileName(consent.copied[i]));
                    backup.Add(consent.copied[i]);
                }
                var not = backup.CopyFailures().ToList();
                // Written now: the editor may not live to the end of a long run.
                if (not.Count == 0 && !backup.WriteReadme()) not.Add("the README.txt of the copies could not be written");
                if (not.Count > 0)
                    changed = $"The files could not be copied first, nothing was changed: {string.Join("; ", not)}. Free the file or the disk space and apply again. Going on without copies (copies: false) is the person's decision: ask them.";
            }
            IEnumerator<float> Prepare()
            {
                if (changed != null) yield break;
                // The scenes and prefabs a step rewrites are found as it goes: they are copied then, into the same folder.
                FileBackup.Collect(backup);
                // The answer has the results: the Console alone hears them here.
                void Each(PrepareResult result)
                {
                    CommandRun.ToConsole(result.Log);
                    outcome.Add(result);
                }
                for (int i = 0; i < consent.chains.Count; i++)
                {
                    var one = consent.chains[i];
                    // A long run: the file may have been exported again since it was looked at and copied.
                    var others = ModelFilesOf(one.target).Where(f => consent.stands.TryGetValue(f, out string stood) && stood != StampOf(f)).ToList();
                    if (others.Count > 0)
                    {
                        consent.leftAlone.UnionWith(others.Except(consent.changed));
                        foreach (string file in others) backup?.AddNote($"'{file}' was changed by another program during the run: copied back, it takes that change away.");
                        outcome.Failed(one.target, new CommandRefusedException(others[0] + Again));
                        continue;
                    }
                    consent.changed.UnionWith(ModelFilesOf(one.target));
                    using (var turn = PrepareJob.Targets(new[] { one }, true, Each, outcome.Failed))
                        while (turn.MoveNext()) yield return (i + turn.Current) / consent.chains.Count;
                    // Changed by this run itself: another target made from the model finds them so.
                    foreach (string file in ModelFilesOf(one.target)) consent.stands[file] = StampOf(file);
                }
            }

            run.StartJob(new UiJob("Agent: Apply Prepare")
                .InSlices("Checking that nothing changed since the preview", Compare)
                .InSlices("Planning once more", PlanAgain)
                .OnWorker("Copying the files first", Copy)
                .InSlices("Preparing the models", Prepare),
                ended =>
                {
                    FileBackup.Collect(null);
                    // Stopped before the first model: nothing was changed, and nothing is to be put back.
                    bool none = changed != null || outcome.results.Count + outcome.failed.Count == 0;
                    if (!none) backup?.Dispose();
                    // On a worker: a large file may be on its way into the folder still, and deleting many takes a while.
                    else if (backup != null) System.Threading.Tasks.Task.Run(backup.Discard);
                    if (changed != null) throw new CommandRefusedException(changed);
                    Applied(run, consent, outcome, began, none ? null : backup);
                });
        }

        const string Again = " changed since the preview: preview again.";

        // Makes a target's chain again, as its preview made it; what no longer holds, or null.
        static string Differs(Agreed of, Consent consent)
        {
            of.target = of.id == 0 ? PrepareTarget.ForAsset(of.name) : PrepareTarget.ForSceneObject(SessionIds.ToObject(of.id) as GameObject);
            if (of.target == null) return $"{of.name} is gone since the preview: preview again.";
            var chain = consent.choice.Chain(of.target);
            var (now, recipe) = PrepareRunStamp.Kept(of.target, chain);
            if (recipe != of.recipe) return $"The recipe of {of.name}, or a setting it takes," + Again;
            if (now != of.files) return of.name + Again;
            foreach (string file in ModelFilesOf(of.target)) consent.stands[file] = StampOf(file);
            foreach (string file in FilesOf(of.target))
            {
                if (consent.copied.Contains(file)) continue;
                bool named = consent.files.TryGetValue(file, out object then), there = File.Exists(file);
                if (named && StampOf(file) != then as string) return file + Again;
                if (!there) consent.absent.Add(file);
                // Also one nobody named: a step may find on the changed model what no plan could tell.
                if (named || there) consent.copied.Add(file);
            }
            consent.chains.Add((of.target, chain));
            return null;
        }

        // The plans made again beside those that were shown; what they say differently, or null.
        static string OtherPlan(Consent consent, List<PrepareResult> plans)
        {
            foreach (var of in consent.agreed)
            {
                var plan = plans.FirstOrDefault(p => p.Target == of.target);
                if (plan == null) return $"{of.name} is gone since the preview: preview again.";
                if (plan.BlocksApply) return $"{of.name}: errors stop it now, which they did not in the preview. Preview again.";
                string other = PreparePromise.Differs(of.plan, PreparePromise.Of(plan));
                if (other != null) return $"What would be done to {of.name}{Again} {char.ToUpperInvariant(other[0])}{other.Substring(1)}";
            }
            string file = PrepareAnswers.FilesOf(PrepareWrites.Of(plans)).Keys.FirstOrDefault(f => !consent.files.ContainsKey(f));
            return file == null ? null : $"{file} would be written now, which the preview did not name: preview again.";
        }

        // Every file a run over the target may write.
        static IEnumerable<string> FilesOf(PrepareTarget target)
        {
            string prefab = PrepareWrites.PrefabOf(target);
            return prefab == null ? ModelFilesOf(target) : ModelFilesOf(target).Prepend(prefab);
        }

        static IEnumerable<string> ModelFilesOf(PrepareTarget target)
        {
            string model = target.ModelPath;
            if (model == null) yield break;
            yield return model;
            yield return SidecarStore.PathFor(model);
        }

        static void Applied(CommandRun run, Consent consent, Outcome outcome, DateTime began, FileBackup backup)
        {
            var results = outcome.results;
            var notDone = NotDone(consent.agreed, results, out var notAll);
            // Stopped while it was checked: the models it had not come to have no target yet.
            var notReached = outcome.NotReached(consent.agreed.Select(a => a.target).Where(t => t != null))
                .Concat(consent.agreed.Where(a => a.target == null).Select(a => (object)a.name)).ToList();
            var files = Written(run, consent, began);
            var told = new Dictionary<string, object> { ["preview"] = consent.preview, ["outcomes"] = PrepareAnswers.Counts(results, notAll) };
            ModelCommands.AddTo(told, outcome.failed, notReached);
            if (notDone.Count > 0) told["not_done"] = notDone;
            if (consent.leftOut.Count > 0) told[LeftOut] = consent.leftOut;
            if (consent.unmatched != null) told[NoRecipe] = consent.unmatched;
            told[PrepareAnswers.Files] = files;
            if (backup != null && backup.Any) told["copies"] = new Dictionary<string, object> { ["folder"] = CommandRuns.CopiesOf(run.Id), ["how_to_put_them_back"] = "README.txt in it" };
            var scenes = results.Where(r => r.Target.Kind == PrepareTargetKind.SceneObject && r.ChangesMade && r.Target.SceneObject != null).Select(r => PlaceOf(r.Target.SceneObject)).Distinct().ToList();
            bool ok = outcome.failed.Count == 0 && notReached.Count == 0 && notDone.Count == 0 && results.All(r => r.Refused == null);
            string models = PrepareAnswers.Counted(results.Count(r => r.ChangesMade));
            string leftOut = consent.leftOut.Count == 0 ? "" : $" {PrepareAnswers.Counted(consent.leftOut.Count)} of the preview left out, see {LeftOut}.";
            run.Answer($"{models} prepared, {MeshValidation.Plural(files.Count(f => ((Dictionary<string, object>)f)["what"] as string != Deleted), "file", "files")} written{(ok ? "" : "; not everything was done, see not_done, failed, not_reached and the models' outcomes")}.{leftOut}",
                ModelCommands.With(told, new Dictionary<string, object> { ["checks"] = PrepareAnswers.Checks(results), [PrepareAnswers.Models] = PrepareAnswers.Of(results, notAll) }), ok,
                scenes.Count == 0 ? null : $"Objects were changed in {string.Join(", ", scenes)}, which is not saved: tell the person to look and save it (Undo takes it back).",
                () => PrepareAnswers.InShort(told, results, notAll));
        }

        // Where an object of the Hierarchy is saved: its scene, or the prefab that is open for editing.
        static string PlaceOf(GameObject node)
        {
            var stage = PrefabStageUtility.GetPrefabStage(node);
            return stage != null ? stage.assetPath : string.IsNullOrEmpty(node.scene.path) ? "a scene never saved" : node.scene.path;
        }

        // The changes the preview named that no step made. A step that could not make one leaves a warning, and the run goes on.
        static List<object> NotDone(List<Agreed> agreed, List<PrepareResult> results, out HashSet<PrepareResult> notAll)
        {
            var notDone = new List<object>();
            notAll = new HashSet<PrepareResult>();
            // A model file is changed once, for the first of the run's targets that is made from it: the others find it done.
            var made = new HashSet<(string model, string step)>();
            foreach (var result in results)
            {
                var of = agreed.FirstOrDefault(a => a.target == result.Target);
                // An object removed meanwhile has no model any more.
                string model = result.Target.Kind == PrepareTargetKind.SceneObject && result.Target.SceneObject == null ? null : result.Target.ModelPath;
                foreach (var step in result.Steps)
                {
                    bool ofTheModel = step.Step is IImporterStep;
                    if (of == null || ofTheModel && made.Contains((model, step.Step.Name))) continue;
                    if (ofTheModel && step.Changes && step.Made) made.Add((model, step.Step.Name));
                    var promised = of.plan.Where(p => p.step == step.Step.Name);
                    // One the run did not come to, or whose changes were not saved, kept nothing: why is the run's to say.
                    bool ran = step.Skipped == null && (step.Made || result.Applied);
                    if (ran && step.Step is MaterialStep) promised = PreparePromise.OfSlots(promised, step.Report.Lines, $"'{model}'");
                    var open = ran ? PreparePromise.NotKept(promised, step.Report.Lines, follows: !ofTheModel) : promised.Select(p => (promise: p, because: result.Refused)).ToList();
                    foreach (var (promise, because) in open)
                    {
                        notAll.Add(result);
                        notDone.Add(new Dictionary<string, object>
                        {
                            [PrepareAnswers.Model] = of.name, ["step"] = promise.step, ["subject"] = promise.subject, ["promised"] = promise.message,
                            ["because"] = because ?? result.Refused ?? (step.Skipped != null ? step.Summary : "the step found nothing to do for it"),
                        });
                    }
                }
            }
            return notDone;
        }

        const string Deleted = "deleted";

        // The files written since the run began, of those it may write and of all the editor imported meanwhile (a prefab
        // imported again because its model changed was not written).
        static List<object> Written(CommandRun run, Consent consent, DateTime began)
        {
            bool Newer(string path) => File.Exists(path) && File.GetLastWriteTimeUtc(path) >= began;
            var files = new List<object>();
            foreach (string path in new SortedSet<string>(consent.copied.Concat(consent.absent).Concat(run.TouchedAssets), StringComparer.Ordinal))
            {
                // A folder is imported and deleted as a file is.
                if (consent.leftAlone.Contains(path) || Directory.Exists(path) || Path.GetExtension(path).Length == 0) continue;
                bool file = Newer(path);
                string what = !File.Exists(path) ? run.TouchedAssets.Contains(path) ? Deleted : null
                    : file ? consent.absent.Contains(path) ? "made" : "written"
                    : Newer(path + ".meta") ? "its import settings" : null;
                if (what != null) files.Add(new Dictionary<string, object> { ["file"] = path, ["what"] = what });
            }
            return files;
        }
    }
}
