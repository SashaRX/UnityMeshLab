// PrepareRunStamp.cs — what a run's result was read from, so that the Prepare tab can say when it no longer holds: the
// files of its targets and of their models, a scene object as it stands, and the recipes with the settings they share.
// A preview is applied without being made again only while its stamp still stands.
//
// Taken when a run's chains are made, before the run: a recipe holds its settings' copies in its chain from then on, so
// what is edited or exported while the run goes on is a change it knows nothing of. A run that writes the files itself
// takes them again at its end (TakeFiles).
//
// Reads assets' hashes and components' change counts on the main thread; asked after an event that may have changed
// them (a selection, an import, a setting, an edit), never while drawing.

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal sealed class PrepareRunStamp
    {
        sealed class Subject
        {
            internal PrepareTarget target;
            internal string name, model, stamp;
        }

        readonly List<Subject> subjects = new List<Subject>();
        readonly List<PrepareRecipe> used;
        readonly string recipes;

        /// <summary>The state of <paramref name="targets"/> and of their recipes as they are now.</summary>
        internal PrepareRunStamp(IEnumerable<(PrepareTarget target, PrepareChain chain)> targets)
        {
            var all = targets.ToList();
            used = all.Select(t => t.chain.Recipe).Where(r => r != null).Distinct().ToList();
            recipes = RecipesNow();
            foreach (var (target, _) in all)
            {
                string model = target.ModelPath;
                subjects.Add(new Subject { target = target, name = target.Name, model = model, stamp = Of(target, model) });
            }
        }

        /// <summary>
        /// The files and objects as the run itself left them, once it is over. The recipes stay as they were when its chains
        /// were made: one edited meanwhile is told.
        /// </summary>
        internal void TakeFiles()
        {
            foreach (var subject in subjects)
            {
                // A scene object may have taken its prefab's name.
                subject.name = subject.target.Name ?? subject.name;
                subject.model = subject.target.ModelPath;
                subject.stamp = Of(subject.target, subject.model);
            }
        }

        /// <summary>What changed since, in words ("SM_Chair and 2 more changed", "the recipe changed"); null while nothing did.</summary>
        internal string Changed()
        {
            if (recipes != RecipesNow()) return used.Count == 1 ? $"the recipe '{used[0].name}' changed" : "the recipes changed";
            var changed = subjects.Where(s => s.stamp != Of(s.target, s.model)).Select(s => s.name).ToList();
            return changed.Count == 0 ? null : $"{Named(changed)} changed";
        }

        /// <summary>"SM_Chair", "SM_Chair and SM_Table", "SM_Chair and 4 more".</summary>
        internal static string Named(IReadOnlyList<string> names)
        {
            if (names.Count == 0) return "";
            if (names.Count == 1) return names[0];
            return names.Count == 2 ? $"{names[0]} and {names[1]}" : $"{names[0]} and {names.Count - 1} more";
        }

        // Which recipe a model takes hangs on every recipe's name and folder, in their order; what it does, on its own fields,
        // while it is still the recipe in that place: the chains hold the used ones, whatever the settings hold by now.
        string RecipesNow()
        {
            var settings = MeshLabProjectSettings.Instance;
            var patterns = (settings.recipes ?? new List<PrepareRecipe>()).Where(r => r != null).Select(r => $"{r.namePattern}\t{r.folderPattern}\t{used.IndexOf(r)}");
            return string.Join("\n", patterns.Concat(used.Select(Does)).Append(JsonUtility.ToJson(settings.surfaceBinding))
                .Concat(settings.lodGroupComponents ?? new List<string>()));
        }

        // The recipe's fields, and what its preset sets: the fields name the preset alone.
        static string Does(PrepareRecipe recipe)
        {
            string fields = JsonUtility.ToJson(recipe);
            return recipe.preset && recipe.importerPreset != null ? fields + "\n" + PresetStep.Sets(recipe.importerPreset) : fields;
        }

        /// <summary>
        /// What one target's run hangs on, as two short texts to keep in a file: its own files or the object as it stands,
        /// and the recipe of its chain with the settings the recipes share. A preview kept in a file is held against them; one
        /// of a scene object holds only while the editor stays open.
        /// </summary>
        internal static (string files, string recipe) Kept(PrepareTarget target, PrepareChain chain)
        {
            var settings = MeshLabProjectSettings.Instance;
            string rules = "";
            if (chain.Recipe != null)
            {
                // The preset by its path and what it sets: in the fields it is an ID of this session of the editor.
                var copy = chain.Recipe.Copy();
                copy.importerPreset = null;
                rules = Does(copy) + (chain.Recipe.importerPreset == null ? "" : AssetDatabase.GetAssetPath(chain.Recipe.importerPreset) + PresetStep.Sets(chain.Recipe.importerPreset));
            }
            rules = string.Join("\n", (settings.lodGroupComponents ?? new List<string>()).Prepend(JsonUtility.ToJson(settings.surfaceBinding)).Prepend(rules));
            return (Of(target, target.ModelPath), Hash128.Compute(rules).ToString());
        }

        static string Of(PrepareTarget target, string model)
        {
            string stamp = model == null ? "" : AssetDatabase.GetAssetDependencyHash(model).ToString();
            if (target.Kind != PrepareTargetKind.SceneObject)
                return target.AssetPath == model ? stamp : stamp + AssetDatabase.GetAssetDependencyHash(target.AssetPath);
            var root = target.SceneObject;
            if (root == null) return "removed";
            long edits = 0;
            int parts = 0;
            foreach (var component in root.GetComponentsInChildren<Component>(true))
            {
                if (component == null) continue;
                parts++;
                edits += EditorUtility.GetDirtyCount(component);
                if (component is Transform node) edits += EditorUtility.GetDirtyCount(node.gameObject);
            }
            return FormattableString.Invariant($"{stamp} {root.GetInstanceID()} {parts} {edits}");
        }
    }
}
