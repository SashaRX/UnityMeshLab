// EditTargetWrite.cs — an edit of a selected object's objects and components made at the level
// its operation writes to (EditOperation, EditTargetChoice).
//
// The edit is written once, against a root and a map from the scene's objects to the objects
// it edits. At the instance level (or in Prefab Mode) it edits the scene's objects with Undo, as
// it always did: on a prefab instance its changes are the instance's overrides. At a prefab
// level the prefab's contents are loaded, the scene's objects are mapped to theirs by their
// place under the root, the edit runs there, and the prefab is saved when it changed: every
// instance takes the change, and the variants made from it where they do not override it. A
// prefab's save is not undone by Undo; the operation's row says so.

using System;
using System.Collections.Generic;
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
                var map = MapInto(sceneRoot, contents);
                bool changed = edit(contents, go => go != null && map.TryGetValue(go, out var mapped) ? mapped : null);
                if (changed)
                {
                    PrefabUtility.SaveAsPrefabAsset(contents, target.AssetPath, out bool saved);
                    if (!saved) throw new InvalidOperationException($"{undoLabel}: '{target.AssetPath}' could not be saved.");
                    UvtLog.Info($"{undoLabel}: saved in {target.Kind.ToLowerInvariant()} '{target.AssetPath}'.");
                }
                return changed;
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(contents);
            }
        }

        /// <summary>
        /// The objects under <paramref name="sceneRoot"/> by the object at the same place under
        /// <paramref name="contentsRoot"/>: the same sibling index and name at every step down. An
        /// object the instance added, or one whose place differs, has none.
        /// </summary>
        internal static Dictionary<GameObject, GameObject> MapInto(GameObject sceneRoot, GameObject contentsRoot)
        {
            var map = new Dictionary<GameObject, GameObject>();
            if (sceneRoot == null || contentsRoot == null) return map;
            Walk(sceneRoot.transform, contentsRoot.transform, map);
            return map;
        }

        static void Walk(Transform scene, Transform contents, Dictionary<GameObject, GameObject> map)
        {
            map[scene.gameObject] = contents.gameObject;
            // A child the instance added shifts nothing in the prefab: match the prefab's children to the
            // instance's own by source where the instance is linked, else by place and name.
            int next = 0;
            for (int i = 0; i < scene.childCount; i++)
            {
                var child = scene.GetChild(i);
                if (PrefabUtility.IsAddedGameObjectOverride(child.gameObject)) continue;
                if (next >= contents.childCount) break;
                var counterpart = contents.GetChild(next);
                if (counterpart.name != child.name)
                {
                    counterpart = FindByName(contents, child.name, next);
                    if (counterpart == null) continue;
                }
                next = counterpart.GetSiblingIndex() + 1;
                Walk(child, counterpart, map);
            }
        }

        static Transform FindByName(Transform parent, string name, int from)
        {
            for (int i = from; i < parent.childCount; i++)
                if (parent.GetChild(i).name == name) return parent.GetChild(i);
            return null;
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
