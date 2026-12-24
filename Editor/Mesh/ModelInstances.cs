// ModelInstances.cs — where the copies of an FBX model stand: whether an object is the root of one, which models stand in a
// hierarchy (a prefab built of several), and the first copy of a file in the open scenes. Asked by the prefab links Unity
// keeps, never by names. A model is known by its file's name (.fbx): its importer is loaded for none of them, which cost a
// frame of the window hundreds of milliseconds on an object of many models.

using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.UnityMeshLab
{
    internal static class ModelInstances
    {
        /// <summary>A model in a hierarchy: its file and the first object that is a copy of it.</summary>
        internal readonly struct Found
        {
            internal readonly string path;
            internal readonly GameObject instance;

            internal Found(string path, GameObject instance) { this.path = path; this.instance = instance; }
        }

        /// <summary>
        /// The model <paramref name="go"/> is a copy of: the root of a prefab instance, nested or not, whose original is an
        /// FBX's root (a variant of the model is a copy too). Null for every other object, the parts of a copy included.
        /// </summary>
        internal static GameObject ModelOf(GameObject go, out string path)
        {
            path = null;
            if (go == null || !PrefabUtility.IsAnyPrefabInstanceRoot(go)) return null;
            var source = PrefabUtility.GetCorrespondingObjectFromOriginalSource(go);
            if (source == null || source.transform.parent != null) return null;
            string file = AssetDatabase.GetAssetPath(source);
            if (!SidecarStore.IsFbxPath(file)) return null;
            path = file;
            return source;
        }

        /// <summary>
        /// The models with a copy at or under <paramref name="root"/>, each file once with its first copy, in the
        /// Hierarchy's order. False when more than <paramref name="mostObjects"/> objects stand there, or more than
        /// <paramref name="mostModels"/> models: nothing is listed then.
        /// </summary>
        internal static bool Under(GameObject root, int mostObjects, int mostModels, List<Found> found)
        {
            found.Clear();
            if (root == null) return true;
            var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int seen = 0;
            foreach (var go in Walk(root))
            {
                if (ModelOf(go, out string path) != null && known.Add(path)) found.Add(new Found(path, go));
                if (++seen <= mostObjects && found.Count <= mostModels) continue;
                found.Clear();
                return false;
            }
            return true;
        }

        /// <summary>
        /// The object whose models a tab offers for <paramref name="selected"/>. A part of a model (<paramref name="model"/>,
        /// the copy it stands in; null when it is in none): the object offered <paramref name="before"/> while the selection
        /// is still in it, so that the list stays as its models are gone through, else the prefab the model is nested in,
        /// else the model alone. Any other object: the prefab it stands in, or itself. In Prefab Mode the prefab's contents.
        /// </summary>
        internal static GameObject RootFor(GameObject selected, GameObject model, GameObject before)
        {
            if (selected == null || EditorUtility.IsPersistent(selected)) return null;
            var stage = PrefabStageUtility.GetPrefabStage(selected);
            if (stage != null) return stage.prefabContentsRoot;
            if (model == null)
            {
                var prefab = PrefabUtility.GetNearestPrefabInstanceRoot(selected);
                return prefab != null ? prefab : selected;
            }
            if (before != null && selected.transform.IsChildOf(before.transform)) return before;
            for (var t = model.transform.parent; t != null; t = t.parent)
                if (PrefabUtility.IsAnyPrefabInstanceRoot(t.gameObject) && ModelOf(t.gameObject, out _) == null) return t.gameObject;
            return model;
        }

        /// <summary>
        /// Looks through the open scenes (the prefab open in Prefab Mode included) for a copy of the asset at
        /// <paramref name="path"/>, a model or a prefab, a slice of a frame at a time: the first active one, else the first
        /// that is turned off. <paramref name="done"/> is given it, or null.
        /// </summary>
        internal static IEnumerator<float> Looking(string path, Action<GameObject> done)
        {
            GameObject off = null;
            foreach (var (go, progress) in WalkOpen())
            {
                if (go != null && IsCopyOf(go, path))
                {
                    if (go.activeInHierarchy) { done(go); yield break; }
                    if (off == null) off = go;
                }
                yield return progress;
            }
            done(off);
        }

        // Every object of the open scenes, with how far through their roots it stands.
        static IEnumerable<(GameObject go, float progress)> WalkOpen()
        {
            var roots = OpenRoots();
            for (int i = 0; i < roots.Count; i++)
            {
                if (roots[i] == null) continue;
                foreach (var go in Walk(roots[i])) yield return (go, (float)i / roots.Count);
            }
        }

        static bool IsCopyOf(GameObject go, string path)
        {
            if (!PrefabUtility.IsAnyPrefabInstanceRoot(go)) return false;
            return SidecarStore.IsFbxPath(path)
                ? ModelOf(go, out string model) != null && string.Equals(model, path, StringComparison.OrdinalIgnoreCase)
                : string.Equals(PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(go), path, StringComparison.OrdinalIgnoreCase);
        }

        static List<GameObject> OpenRoots()
        {
            var roots = new List<GameObject>();
            var stage = PrefabStageUtility.GetCurrentPrefabStage();
            if (stage != null && stage.prefabContentsRoot != null) roots.Add(stage.prefabContentsRoot);
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                if (scene.isLoaded) roots.AddRange(scene.GetRootGameObjects());
            }
            return roots;
        }

        // An object and everything below it, in the Hierarchy's order. An object destroyed between two steps ends its branch.
        static IEnumerable<GameObject> Walk(GameObject root)
        {
            var open = new Stack<Transform>();
            open.Push(root.transform);
            while (open.Count > 0)
            {
                var t = open.Pop();
                if (t == null) continue;
                yield return t.gameObject;
                if (t == null) continue;
                for (int i = t.childCount - 1; i >= 0; i--) open.Push(t.GetChild(i));
            }
        }
    }
}
