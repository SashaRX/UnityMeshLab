// PrepareStep.cs — one step of preparing a model for the game (Preset, Materials, Colliders,
// Prefab; which of them a target takes is its recipe's, PrepareRecipe): what it would change,
// changing nothing (Plan), and the change itself (Apply), each into the step's report line by
// line. A step that cannot act on a target says why it is skipped.
//
// PrepareTarget is what a run prepares: a prefab asset (its contents are loaded, edited and
// saved), a scene object (edited with Undo) or a model asset (its importer; its hierarchy is
// the model's own and is edited through its prefab variant, PrefabStep). PrepareContext is what the steps of one
// run share: the target, the hierarchy they edit, and the edits themselves, with Undo for a
// scene object.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace SashaRX.MeshLab
{
    internal interface IPrepareStep
    {
        /// <summary>The step's name in the chain and the report ("Colliders").</summary>
        string Name { get; }

        /// <summary>What the step is for, in one phrase.</summary>
        string Purpose { get; }

        /// <summary>Why the step does not act on the run's target, or null when it does.</summary>
        string SkipReason(PrepareContext context);

        /// <summary>Reports what <see cref="Apply"/> would change; changes nothing.</summary>
        void Plan(PrepareContext context, PrepareReport report);

        /// <summary>Makes the changes <see cref="Plan"/> reports, reporting each.</summary>
        void Apply(PrepareContext context, PrepareReport report);
    }

    /// <summary>
    /// A step that changes a model asset itself, its importer or its file: it applies before the
    /// model's prefab variant is opened, so the steps after it see the reimported model.
    /// </summary>
    internal interface IImporterStep : IPrepareStep { }

    /// <summary>
    /// An importer step whose change can be made in the steps of a job's sliced stage: what would hold the editor
    /// in <see cref="IPrepareStep.Apply"/> (a file read, a build) runs on a worker meanwhile, and only what Unity
    /// cannot split (the import of the written file) is one step. A run that is not a job's (batch mode, a test)
    /// calls <see cref="IPrepareStep.Apply"/>. Stopped before its end, the step's report says what stands.
    /// </summary>
    internal interface ISlicedImporterStep : IImporterStep
    {
        /// <summary><see cref="IPrepareStep.Apply"/> in steps, each yielding its progress from 0 to 1.</summary>
        IEnumerator<float> ApplySteps(PrepareContext context, PrepareReport report);
    }

    /// <summary>
    /// A step that only checks the target and changes nothing. On a model an importer step
    /// changes first, its plan's errors wait: it checks again once the model is
    /// reimported, and an error then stops the steps after it.
    /// </summary>
    internal interface ICheckStep : IPrepareStep { }

    internal enum PrepareTargetKind { ModelAsset, PrefabAsset, SceneObject }

    /// <summary>A model asset, a prefab asset or a scene object to prepare.</summary>
    internal sealed class PrepareTarget
    {
        PrepareTarget(PrepareTargetKind kind, string assetPath, GameObject sceneObject)
        {
            Kind = kind; AssetPath = assetPath; heldObject = sceneObject;
            Remember();
        }

        GameObject heldObject;
        string scenePath;
        int sceneHandle;
        int[] place;
        string placeName;

        /// <summary>
        /// Notes where the scene object stands (its scene, its place among its siblings up to the scene's root and its
        /// name), so that it is found again after its scene was reloaded: a step that rebinds the scene file to a
        /// renamed node of the model (<see cref="FbxNodeRename"/>) reopens the scene and destroys the object.
        /// </summary>
        internal void Remember()
        {
            if (heldObject == null || !heldObject.scene.IsValid()) return;
            scenePath = heldObject.scene.path;
            sceneHandle = heldObject.scene.SessionId();
            placeName = heldObject.name;
            var indices = new List<int>();
            for (var t = heldObject.transform; t != null; t = t.parent) indices.Add(t.GetSiblingIndex());
            indices.Reverse();
            place = indices.ToArray();
        }

        GameObject FindAgain()
        {
            if (place == null || string.IsNullOrEmpty(scenePath)) return null;
            var scene = SceneManager.GetSceneByPath(scenePath);
            if (!scene.IsValid() || !scene.isLoaded) return null;
            // Not opened again since: the object was deleted, and what moved into its place is another one of its name.
            if (scene.SessionId() == sceneHandle) return null;
            var roots = scene.GetRootGameObjects();
            if (place[0] >= roots.Length) return null;
            var t = roots[place[0]].transform;
            for (int i = 1; i < place.Length; i++)
            {
                if (place[i] >= t.childCount) return null;
                t = t.GetChild(place[i]);
            }
            return t.name == placeName ? t.gameObject : null;
        }

        internal PrepareTargetKind Kind { get; }

        /// <summary>The model or prefab asset's path; null for a scene object.</summary>
        internal string AssetPath { get; }

        /// <summary>
        /// The scene object; null for an asset. One destroyed by a reload of its scene is found again where
        /// <see cref="Remember"/> last saw it (null when nothing of its name stands there, or when it was deleted).
        /// </summary>
        internal GameObject SceneObject
        {
            get
            {
                if (heldObject is null || heldObject != null) return heldObject;
                var found = FindAgain();
                if (found == null) return null;
                heldObject = found;
                Remember();
                return found;
            }
        }

        /// <summary>The asset's file name without extension, or the scene object's name (the one it had when it is gone).</summary>
        internal string Name => SceneObject != null ? SceneObject.name : placeName ?? Path.GetFileNameWithoutExtension(AssetPath);

        /// <summary>The asset's path, or the scene object's path in its scene (its name alone when it is gone).</summary>
        internal string Display => SceneObject != null ? ScenePath(SceneObject.transform) : placeName ?? AssetPath;

        /// <summary>
        /// The model the target is made from: a model's own path; a prefab's or a scene object's
        /// whose root is an instance of a model's root (a variant of it included); else the one
        /// model every mesh it renders comes from (a prefab built by hand around a model: the
        /// model under a root of its own, or its meshes on the prefab's own nodes); else null.
        /// </summary>
        internal string ModelPath
        {
            get
            {
                if (Kind == PrepareTargetKind.ModelAsset) return AssetPath;
                var root = SceneObject != null ? SceneObject : AssetDatabase.LoadAssetAtPath<GameObject>(AssetPath);
                if (root == null) return null;
                var source = PrefabUtility.GetCorrespondingObjectFromOriginalSource(root);
                if (source != null && source.transform.parent == null)
                {
                    string path = AssetDatabase.GetAssetPath(source);
                    if (AssetImporter.GetAtPath(path) is ModelImporter) return path;
                }
                return RenderedModel(root);
            }
        }

        /// <summary>
        /// The model whose meshes <paramref name="root"/> renders, when they all come from one model's file; null
        /// when it renders no model's mesh, or meshes of several models or of none (a mesh asset of its own).
        /// </summary>
        internal static string RenderedModel(GameObject root)
        {
            var meshes = root.GetComponentsInChildren<MeshFilter>(true).Select(filter => filter.sharedMesh)
                .Concat(root.GetComponentsInChildren<SkinnedMeshRenderer>(true).Select(renderer => renderer.sharedMesh))
                .Where(mesh => mesh != null).Distinct().ToList();
            if (meshes.Count == 0) return null;
            var paths = meshes.Select(AssetDatabase.GetAssetPath).Distinct(StringComparer.Ordinal).ToList();
            return paths.Count == 1 && AssetImporter.GetAtPath(paths[0]) is ModelImporter ? paths[0] : null;
        }

        /// <summary>The target for the asset at <paramref name="path"/>: a model or a prefab; null for any other asset.</summary>
        internal static PrepareTarget ForAsset(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            if (AssetImporter.GetAtPath(path) is ModelImporter) return new PrepareTarget(PrepareTargetKind.ModelAsset, path, null);
            return path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase)
                ? new PrepareTarget(PrepareTargetKind.PrefabAsset, path, null)
                : null;
        }

        internal static PrepareTarget ForSceneObject(GameObject sceneObject)
            => sceneObject != null && sceneObject.scene.IsValid() ? new PrepareTarget(PrepareTargetKind.SceneObject, null, sceneObject) : null;

        /// <summary>
        /// The selected models and prefabs in the Project window, and the selected scene
        /// objects (one under another selected object is part of it, not a target of its own). A
        /// selected node inside a model or prefab instance stands for that instance: its root is
        /// the target, since a recipe is matched by the model, not by one of its parts.
        /// </summary>
        internal static List<PrepareTarget> FromSelection()
        {
            var targets = Selection.assetGUIDs.Select(AssetDatabase.GUIDToAssetPath).Distinct(StringComparer.Ordinal)
                .Select(ForAsset).Where(t => t != null).ToList();
            var objects = SelectedInScenes().Select(InstanceRoot).Distinct().ToList();
            var selected = new HashSet<Transform>(objects.Select(go => go.transform));
            targets.AddRange(objects.Where(go => !StandsUnder(go.transform, selected)).Select(ForSceneObject));
            return targets;
        }

        /// <summary>Whether <see cref="FromSelection"/> would give a target; asked by the menu each time it opens, so it stops at the first.</summary>
        internal static bool AnySelected()
            => SelectedInScenes().Any() || Selection.assetGUIDs.Any(guid => ForAsset(AssetDatabase.GUIDToAssetPath(guid)) != null);

        static IEnumerable<GameObject> SelectedInScenes() => Selection.gameObjects.Where(go => go != null && go.scene.IsValid());

        // Whether an object above the node is one of `selected`: one walk up, however many are selected.
        static bool StandsUnder(Transform node, HashSet<Transform> selected)
        {
            for (var above = node.parent; above != null; above = above.parent)
                if (selected.Contains(above)) return true;
            return false;
        }

        /// <summary>The root of the model or prefab instance a scene object is part of, else the object itself.</summary>
        internal static GameObject InstanceRoot(GameObject sceneObject)
        {
            var root = PrefabUtility.GetNearestPrefabInstanceRoot(sceneObject);
            return root != null ? root : sceneObject;
        }

        static string ScenePath(Transform node)
        {
            var names = new List<string>();
            for (var t = node; t != null; t = t.parent) names.Add(t.name);
            names.Reverse();
            return string.Join('/', names);
        }
    }

    /// <summary>What the steps of one run share: the target, the hierarchy they edit and how they edit it.</summary>
    internal sealed class PrepareContext
    {
        internal PrepareContext(PrepareTarget target, GameObject root, bool usesUndo, string noRoot = null, PrefabOutput output = null)
        {
            Target = target; heldRoot = root; UsesUndo = usesUndo; NoRoot = noRoot; Output = output;
        }

        GameObject heldRoot;

        internal PrepareTarget Target { get; }

        /// <summary>
        /// The hierarchy the steps edit: the prefab's contents, the scene object, or a model's
        /// prefab variant; null when there is none (<see cref="NoRoot"/> says why). A scene object destroyed by a
        /// reload of its scene is the target's, found again.
        /// </summary>
        internal GameObject Root
        {
            get
            {
                if (heldRoot is null || heldRoot != null || Target.Kind != PrepareTargetKind.SceneObject) return heldRoot;
                var found = Target.SceneObject;
                if (found != null) heldRoot = found;
                return found;
            }
        }

        /// <summary>Why there is no hierarchy to edit, or null.</summary>
        internal string NoRoot { get; }

        /// <summary>A model's prefab variant (the Prefab step's), or null.</summary>
        internal PrefabOutput Output { get; }

        /// <summary>Whether edits are recorded with Undo (a scene object's are).</summary>
        internal bool UsesUndo { get; }

        /// <summary>
        /// Whether a step planned before turns the model's Preserve Hierarchy on: a mesh on the model's root, as the model is
        /// imported now, is on a node of its own when the steps after it come to it.
        /// </summary>
        internal bool RootMeshGetsNode { get; set; }

        /// <summary>The asset a search for related assets starts from: the target's, else its scene's.</summary>
        internal string NearPath => Target.AssetPath ?? Target.SceneObject?.scene.path;

        internal Component AddComponent(GameObject host, Type type) => UsesUndo ? Undo.AddComponent(host, type) : host.AddComponent(type);

        internal T AddComponent<T>(GameObject host) where T : Component => (T)AddComponent(host, typeof(T));

        /// <summary>Records <paramref name="target"/> before a change (with Undo only).</summary>
        internal void Record(Object target, string name)
        {
            if (UsesUndo) Undo.RecordObject(target, name);
        }

        /// <summary>
        /// After a change made through the object's API: an object of a prefab instance keeps it
        /// as an override (a model's variant is an instance too, edited without Undo).
        /// </summary>
        internal static void Changed(Object target)
        {
            if (PrefabUtility.IsPartOfPrefabInstance(target)) PrefabUtility.RecordPrefabInstancePropertyModifications(target);
        }

        internal void Destroy(Object target)
        {
            if (UsesUndo) Undo.DestroyObjectImmediate(target);
            else Object.DestroyImmediate(target);
        }

        readonly List<AssetImporter> pendingImports = new List<AssetImporter>();

        /// <summary>
        /// An importer step changed <paramref name="importer"/>: the model is reimported once when the steps of the
        /// pass are over (<see cref="ImportPending"/>), not once per step, since each import holds the editor.
        /// </summary>
        internal void Reimport(AssetImporter importer)
        {
            if (importer != null && !pendingImports.Contains(importer)) pendingImports.Add(importer);
        }

        /// <summary>Saves and reimports every importer the pass's steps changed, each once. The runner calls it after a pass.</summary>
        internal void ImportPending()
        {
            var importers = pendingImports.ToArray();
            pendingImports.Clear();
            foreach (var importer in importers)
                if (importer != null) importer.SaveAndReimport();
        }
    }
}
