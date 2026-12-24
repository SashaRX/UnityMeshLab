// CommandTargets.cs — the models a command is asked for, as its caller names them: a model's or a prefab's path, a folder
// (every model under it), an object of an open scene by its path in the hierarchy, or what is selected in the editor. A
// name that stands for nothing is said with the rest that is wrong, before anything runs.
//
// The folders are walked on a worker, by the files' names: what the asset database would list in one call holds the
// editor in a large project.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.UnityMeshLab
{
    internal sealed class CommandTargets
    {
        internal const string Models = PrepareAnswers.Models, Selection = "selection";

        /// <summary>What an object of an open scene is named with: scene:Props/SM_Chair.</summary>
        internal const string ScenePrefix = "scene:";

        readonly List<string> folders = new List<string>();
        readonly HashSet<string> known = new HashSet<string>(StringComparer.Ordinal);
        List<string> listed = new List<string>();

        /// <summary>The targets, those named one by one first; a folder's are among them once <see cref="Stages"/> has run.</summary>
        internal List<PrepareTarget> All { get; } = new List<PrepareTarget>();

        /// <summary>The targets of <see cref="All"/> that a folder gave: nobody named them, so one that nothing takes is only counted.</summary>
        internal HashSet<PrepareTarget> FromFolders { get; } = new HashSet<PrepareTarget>();

        internal static CommandParameter[] Parameters => new[]
        {
            CommandParameter.Texts(Models, "Which ones: paths of models and prefabs (Assets/Props/SM_Chair.fbx), folders (every model under them), and objects of the open scenes as "
                + ScenePrefix + "Props/SM_Chair."),
            CommandParameter.Flag(Selection, "Also what is selected in the editor: models, prefabs, folders and scene objects.", false),
        };

        /// <summary>The targets the arguments of <paramref name="run"/> name. Refuses with every name that stands for nothing.</summary>
        /// <param name="toWrite">Whether they are to be changed: a package's models are not the project's to change.</param>
        internal static CommandTargets Of(CommandRun run, bool toWrite)
        {
            var arguments = run.Arguments;
            var targets = new CommandTargets();
            var problems = new List<string>();
            foreach (string name in arguments.Texts(Models))
            {
                string problem = targets.Add(name.Trim(), run.Way);
                if (problem != null) problems.Add(problem);
            }
            if (arguments.Flag(Selection)) targets.AddSelection();
            if (toWrite) problems.AddRange(targets.NotOurs());
            if (problems.Count > 0) throw new CommandRefusedException(string.Join(" ", problems));
            if (targets.All.Count == 0 && targets.folders.Count == 0)
                throw new CommandRefusedException(arguments.Flag(Selection)
                    ? "Nothing that can be prepared is selected in the editor: a model, a prefab, a folder or an object of the scene."
                    : $"No model is named: give {Models} (paths, folders, {ScenePrefix}Root/Object) or {Selection}: true.");
            return targets;
        }

        // What of the targets lies in a package, named, selected or the model a prefab or an object is made from: its files are
        // not the project's to change, and an update of the package would take the change back.
        IEnumerable<string> NotOurs()
        {
            bool Ours(string path) => path == null || path == "Assets" || path.StartsWith("Assets/", StringComparison.Ordinal);
            foreach (string folder in folders.Where(f => !Ours(f))) yield return $"'{folder}' is not under Assets: a package's files are not changed.";
            foreach (var target in All)
            {
                string model = target.ModelPath;
                if (!Ours(target.AssetPath)) yield return $"'{target.AssetPath}' is not under Assets: a package's files are not changed.";
                else if (!Ours(model)) yield return $"'{PrepareAnswers.NameOf(target)}' is made from '{model}', which is not under Assets: a package's files are not changed.";
            }
        }

        string Add(string name, CommandWay way)
        {
            if (name.StartsWith(ScenePrefix, StringComparison.OrdinalIgnoreCase))
            {
                var found = InScenes(name.Substring(ScenePrefix.Length), $"select the one that is meant and give {Selection}: true", out string problem);
                if (found != null) Take(PrepareTarget.ForSceneObject(PrepareTarget.InstanceRoot(found)));
                return problem;
            }
            string path = ProjectPath(name);
            if (path == null) return NoAsset(name, way);
            if (AssetDatabase.IsValidFolder(path))
            {
                folders.Add(path);
                return null;
            }
            var target = PrepareTarget.ForAsset(path);
            if (target == null) return $"'{path}' is neither a model nor a prefab.";
            Take(target);
            return null;
        }

        /// <summary>That a name stands for no asset, with the command that lists them.</summary>
        internal static string NoAsset(string name, CommandWay way) => $"There is no asset at '{name}': {way.Name(ModelCommands.FindId)} lists the models.";

        void AddSelection()
        {
            folders.AddRange(UnityEditor.Selection.assetGUIDs.Select(AssetDatabase.GUIDToAssetPath).Where(AssetDatabase.IsValidFolder));
            foreach (var target in PrepareTarget.FromSelection()) Take(target);
        }

        bool Take(PrepareTarget target)
        {
            string key = target.SceneObject != null ? ScenePrefix + target.SceneObject.GetInstanceID() : target.AssetPath;
            if (!known.Add(key)) return false;
            All.Add(target);
            return true;
        }

        /// <summary>
        /// A path as the project names it, from one with either kind of slash, in another case, or from the disk's root; null
        /// when no asset is there.
        /// </summary>
        internal static string ProjectPath(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;
            string path = name.Trim().Replace('\\', '/').TrimEnd('/');
            string project = Path.GetDirectoryName(Application.dataPath)?.Replace('\\', '/').TrimEnd('/') + "/";
            if (path.StartsWith(project, StringComparison.OrdinalIgnoreCase)) path = path.Substring(project.Length);
            if (path.StartsWith("./", StringComparison.Ordinal)) path = path.Substring(2);
            string guid = AssetDatabase.AssetPathToGUID(path, AssetPathToGUIDOptions.OnlyExistingAssets);
            string named = string.IsNullOrEmpty(guid) ? null : AssetDatabase.GUIDToAssetPath(guid);
            return string.IsNullOrEmpty(named) ? null : named;
        }

        /// <summary>Where a folder of the project is on the disk: a package's is not under the project's own.</summary>
        internal static string OnDisk(string folder)
        {
            var package = UnityEditor.PackageManager.PackageInfo.FindForAssetPath(folder);
            return package == null ? Path.GetFullPath(folder) : package.resolvedPath + folder.Substring(package.assetPath.Length);
        }

        /// <summary>What a command does that takes one object by its path and cannot take the selection.</summary>
        internal const string AnotherName = "give the model's file, or an object with a path of its own";

        /// <summary>
        /// The object at <paramref name="path"/> (Root/Child) in the prefab that is open for editing, else in the open scenes:
        /// what stands in the Hierarchy. Null with the <paramref name="problem"/> when there is none, or when several have
        /// that path: which is meant is not guessed, <paramref name="ofSeveral"/> says what the caller does then.
        /// </summary>
        internal static GameObject InScenes(string path, string ofSeveral, out string problem)
        {
            string rest = (path ?? "").Trim().Trim('/');
            var found = new List<GameObject>();
            var stage = PrefabStageUtility.GetCurrentPrefabStage();
            if (stage != null) Find(stage.scene.GetRootGameObjects(), rest, found);
            bool inPrefab = found.Count > 0;
            for (int i = 0; !inPrefab && i < SceneManager.sceneCount; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                if (scene.isLoaded) Find(scene.GetRootGameObjects(), rest, found);
            }
            problem = found.Count == 1 ? null
                : found.Count == 0 ? $"No open scene has an object '{path}'."
                : $"{found.Count} objects of the open scenes have the path '{path}': {ofSeveral}.";
            return found.Count == 1 ? found[0] : null;
        }

        // An object's own name may have a slash in it: the name is taken off the front of what is left of the path.
        static void Find(IEnumerable<GameObject> level, string rest, List<GameObject> found)
        {
            foreach (var node in level)
            {
                if (node.name == rest) found.Add(node);
                else if (rest.StartsWith(node.name + "/", StringComparison.Ordinal))
                    Find(node.transform.Cast<Transform>().Select(child => child.gameObject), rest.Substring(node.name.Length + 1), found);
            }
        }

        /// <summary>
        /// Adds the stages that list the folders' models to <paramref name="job"/>: nothing when no folder is named.
        /// </summary>
        internal UiJob Stages(UiJob job)
        {
            if (folders.Count == 0) return job;
            var walked = folders.Distinct(StringComparer.Ordinal).ToList();
            var onDisk = walked.Select(OnDisk).ToList();
            return job
                .OnWorker("Reading the folders", worker =>
                {
                    var files = new SortedSet<string>(StringComparer.Ordinal);
                    for (int i = 0; i < walked.Count; i++)
                        foreach (string file in PrepareRecipeCount.ModelsUnder(onDisk[i], walked[i], worker))
                        {
                            files.Add(file);
                            if (files.Count % 64 == 0) worker.Alive();
                        }
                    listed = files.ToList();
                })
                .InSlices("Looking at the models", LookAtListed);
        }

        /// <summary>The targets with the chain <paramref name="of"/> gives each, a target a step; one it gives none is left out.</summary>
        internal IEnumerator<float> Chains(Func<PrepareTarget, PrepareChain> of, List<(PrepareTarget target, PrepareChain chain)> into)
        {
            for (int i = 0; i < All.Count; i++)
            {
                var chain = of(All[i]);
                if (chain != null) into.Add((All[i], chain));
                yield return (i + 1f) / All.Count;
            }
        }

        IEnumerator<float> LookAtListed()
        {
            for (int i = 0; i < listed.Count; i++)
            {
                var target = PrepareTarget.ForAsset(listed[i]);
                // A model file the project imports in a way of its own is no model.
                if (target != null && Take(target)) FromFolders.Add(target);
                yield return (i + 1f) / listed.Count;
            }
        }
    }
}
