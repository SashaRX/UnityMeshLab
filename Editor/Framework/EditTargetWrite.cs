// EditTargetWrite.cs — an edit of a selected object's objects and components made at the level
// its operation writes to (EditOperation, EditTargetChoice).
//
// The edit is written once, against a root and a map from the scene's objects to the objects
// it edits. At the instance level (or in Prefab Mode) it edits the scene's objects with Undo, as
// it always did: on a prefab instance its changes are the instance's overrides. At a prefab
// level the prefab's contents are loaded, the scene's objects are mapped to theirs by their
// place under the root, the edit runs there, and the prefab is saved when it changed: every
// instance takes the change, and the variants made from it where they do not override it. A
// prefab's save is not undone by Undo; the operation's row says so, and the prefab as it was
// before the save is kept (FileBackup.OfPrefab, BackupOf).

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SashaRX.UnityMeshLab
{
    internal static class EditTargetWrite
    {
        /// <summary>
        /// An edit: the root it edits (the scene object, or the prefab contents' root), a map from
        /// the scene's objects to the edited ones (null for one that has no counterpart), and true
        /// when it changed something.
        /// </summary>
        internal delegate bool Edit(GameObject root, Func<GameObject, GameObject> map);

        /// <summary>
        /// Runs <paramref name="edit"/> on <paramref name="sceneRoot"/>'s level <paramref name="target"/>:
        /// on the scene's objects for the instance level, a prefab open in Prefab Mode or no target;
        /// in the prefab's contents, saved, for a prefab level. True when the edit changed something.
        /// </summary>
        internal static bool Run(EditTargetLink target, GameObject sceneRoot, string undoLabel, Edit edit)
        {
            if (sceneRoot == null || edit == null) return false;
            if (target == null || target.Level == EditLevel.Instance || target.OpenInPrefabMode)
            {
                using (MeshHygieneUtility.BeginUndoGroup(undoLabel))
                    return edit(sceneRoot, go => go);
            }
            if (target.Level != EditLevel.Prefab)
                throw new InvalidOperationException($"{undoLabel}: a {target.Kind} is written by its own save, not by an object edit.");

            var contents = PrefabUtility.LoadPrefabContents(target.AssetPath);
            try
            {
                var map = MapInto(sceneRoot, contents, target.AssetPath);
                bool changed = edit(contents, go => go != null && map.TryGetValue(go, out var mapped) ? mapped : null);
                if (changed)
                {
                    RecordInstanceChanges(contents);
                    using var backup = FileBackup.OfPrefab($"{undoLabel}, saved in '{target.AssetPath}'", target.AssetPath);
                    // Undo does not bring the file back, so nothing is saved over one that could not be copied.
                    if (!backup.HasCopyOf(target.AssetPath))
                    {
                        string why = string.Join("; ", backup.CopyFailures());
                        backup.Discard();
                        throw new InvalidOperationException($"{undoLabel}: nothing was saved, since no copy of the prefab could be made first: {why}.");
                    }
                    PrefabUtility.SaveAsPrefabAsset(contents, target.AssetPath, out bool saved);
                    if (!saved)
                    {
                        backup.Discard();
                        throw new InvalidOperationException($"{undoLabel}: '{target.AssetPath}' could not be saved.");
                    }
                    SessionState.SetString(BackupKey + target.AssetPath, backup.Folder);
                    UvtLog.Info($"{undoLabel}: saved in {target.Kind.ToLowerInvariant()} '{target.AssetPath}'.");
                }
                return changed;
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(contents);
            }
        }

        const string BackupKey = "SashaRX.UnityMeshLab.EditTargetWrite.Backup.";

        /// <summary>The folder with the prefab at <paramref name="assetPath"/> as it was before the last edit saved it in this
        /// session; null when none did.</summary>
        internal static string BackupOf(string assetPath)
        {
            string folder = string.IsNullOrEmpty(assetPath) ? "" : SessionState.GetString(BackupKey + assetPath, "");
            return folder.Length > 0 ? folder : null;
        }

        /// <summary>
        /// The objects under <paramref name="sceneRoot"/> by their counterparts in <paramref name="contentsRoot"/>,
        /// the loaded contents of the prefab at <paramref name="assetPath"/>: found through Unity's prefab link
        /// (the object of that prefab each scene object comes from), never by name. An object the instance or a
        /// variant nearer to it added has none, and stays out of the map.
        /// </summary>
        internal static Dictionary<GameObject, GameObject> MapInto(GameObject sceneRoot, GameObject contentsRoot, string assetPath)
        {
            var map = new Dictionary<GameObject, GameObject>();
            if (sceneRoot == null || contentsRoot == null || string.IsNullOrEmpty(assetPath)) return map;
            var asset = AssetDatabase.LoadAssetAtPath<GameObject>(assetPath);
            if (asset == null) return map;
            // The loaded contents are a copy of the asset, object for object in the same order.
            var contentsOf = new Dictionary<GameObject, GameObject>();
            Pair(asset.transform, contentsRoot.transform, contentsOf);
            foreach (var go in sceneRoot.GetComponentsInChildren<Transform>(true).Select(t => t.gameObject))
            {
                var source = PrefabUtility.GetCorrespondingObjectFromSourceAtPath(go, assetPath);
                if (source != null && contentsOf.TryGetValue(source, out var counterpart)) map[go] = counterpart;
            }
            return map;
        }

        static void Pair(Transform asset, Transform contents, Dictionary<GameObject, GameObject> contentsOf)
        {
            contentsOf[asset.gameObject] = contents.gameObject;
            int n = Mathf.Min(asset.childCount, contents.childCount);
            for (int i = 0; i < n; i++) Pair(asset.GetChild(i), contents.GetChild(i), contentsOf);
        }

        /// <summary>
        /// A variant's contents (and a prefab's nested prefabs) are instances of their bases: a value set there
        /// without a recorded modification may not stay an override when the asset is saved. Record every object
        /// and component that belongs to an instance, so what the edit changed is kept.
        /// </summary>
        static void RecordInstanceChanges(GameObject contents)
        {
            foreach (var t in contents.GetComponentsInChildren<Transform>(true))
            {
                if (!PrefabUtility.IsPartOfPrefabInstance(t.gameObject)) continue;
                PrefabUtility.RecordPrefabInstancePropertyModifications(t.gameObject);
                foreach (var component in t.GetComponents<Component>())
                    if (component != null && PrefabUtility.IsPartOfPrefabInstance(component))
                        PrefabUtility.RecordPrefabInstancePropertyModifications(component);
            }
        }

        /// <summary>Destroys <paramref name="target"/>: with Undo in a scene, at once in a prefab's loaded contents (they are not in Undo's history).</summary>
        internal static void Destroy(Object target)
        {
            if (target == null || EditorUtility.IsPersistent(target)) return;
            var go = target as GameObject ?? (target as Component)?.gameObject;
            if (IsPrefabContents(go)) Object.DestroyImmediate(target);
            else Undo.DestroyObjectImmediate(target);
        }

        /// <summary>An object of prefab contents loaded by <see cref="PrefabUtility.LoadPrefabContents"/> (a preview scene's).</summary>
        internal static bool IsPrefabContents(GameObject go) => go != null && EditorSceneManager.IsPreviewScene(go.scene)
            && PrefabStageUtility.GetPrefabStage(go) == null;
    }
}
