// StandaloneRendererCount.cs — how many meshes a model without a LODGroup takes from an object
// (UvToolContext.StandaloneRenderers), counted a few objects an editor tick: Cleanup and UV2 Transfer word it for the
// selection and its parent on their first frame, and on a level's root one count took 140–310 ms of that frame.
// A count stands until the hierarchy or the selection changes; then the old one is given while the object is counted
// again. The skinned meshes, which such a model does not take, are counted beside them, for a tab to say so.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static class StandaloneRendererCount
    {
        const double StepSeconds = 0.008;

        // Counts by object, and whether the hierarchy changed since; the objects asked for, in order; the count in flight.
        static readonly Dictionary<int, (int meshes, int skinned)> known = new Dictionary<int, (int meshes, int skinned)>();
        static readonly HashSet<int> stale = new HashSet<int>();
        static readonly List<GameObject> asked = new List<GameObject>();
        static readonly List<Action> told = new List<Action>();
        static GameObject countingRoot;
        static IEnumerator<bool> counting;
        static int count, skinned;
        // The hierarchy changed while the count in flight ran: it is kept, as stale, and counted again when asked.
        static bool changedMeanwhile, watching;

        /// <summary>
        /// The meshes <paramref name="root"/> gives a model without a LODGroup; -1 while it is counted the first time, after
        /// which <paramref name="repaint"/> is called. 0 for no object.
        /// </summary>
        internal static int Of(GameObject root, Action repaint)
        {
            if (root == null) return 0;
            if (!watching)
            {
                EditorApplication.hierarchyChanged -= OnHierarchyChanged;
                EditorApplication.hierarchyChanged += OnHierarchyChanged;
                // A renderer switched on or a mesh set tells no hierarchy change: a count is also taken again for a
                // new selection, the old one given meanwhile.
                Selection.selectionChanged -= OnHierarchyChanged;
                Selection.selectionChanged += OnHierarchyChanged;
                watching = true;
            }
            int id = root.GetInstanceID();
            bool has = known.TryGetValue(id, out var value);
            if (has && !stale.Contains(id)) return value.meshes;
            if (!asked.Contains(root) && root != countingRoot) asked.Add(root);
            if (repaint != null && !told.Contains(repaint)) told.Add(repaint);
            Ticks(true);
            return has ? value.meshes : -1;
        }

        /// <summary>The skinned meshes under <paramref name="root"/>, as counted with its meshes (<see cref="Of"/>); 0 before that.</summary>
        internal static int SkinnedOf(GameObject root) =>
            root != null && known.TryGetValue(root.GetInstanceID(), out var value) ? value.skinned : 0;

        /// <summary>A skinned mesh that is drawn and in no LODGroup: such a one's meshes are asked for at its LODGroup.</summary>
        internal static bool CountsAsSkinned(SkinnedMeshRenderer renderer) => renderer != null && renderer.enabled
            && renderer.gameObject.activeInHierarchy && renderer.sharedMesh != null && renderer.GetComponentsInParent<LODGroup>(true).Length == 0;

        /// <summary>Tests: every count asked for, done now.</summary>
        internal static void RunToEnd() => Step(long.MaxValue);

        static void OnHierarchyChanged()
        {
            foreach (int id in known.Keys) stale.Add(id);
            // A count in flight goes on (a scene's scripts can change the hierarchy every frame): it stands as stale.
            if (counting != null) changedMeanwhile = true;
        }

        static void Tick() => Step(Stopwatch.GetTimestamp() + (long)(StepSeconds * Stopwatch.Frequency));

        static void Step(long until)
        {
            while (Stopwatch.GetTimestamp() < until)
            {
                if (counting == null && !Next()) break;
                if (counting.MoveNext()) continue;
                if (countingRoot != null)
                {
                    int id = countingRoot.GetInstanceID();
                    known[id] = (count, skinned);
                    if (changedMeanwhile) stale.Add(id);
                    else stale.Remove(id);
                }
                counting = null;
                countingRoot = null;
                if (asked.Count == 0) break;
            }
            if (counting != null || asked.Count > 0) return;
            Ticks(false);
            var callbacks = told.ToArray();
            told.Clear();
            foreach (var repaint in callbacks) repaint();
        }

        static bool Next()
        {
            while (asked.Count > 0)
            {
                var root = asked[0];
                asked.RemoveAt(0);
                if (root == null) continue;
                countingRoot = root;
                changedMeanwhile = false;
                counting = Count(root);
                return true;
            }
            return false;
        }

        // Every active renderer under root, in steps, as UvToolContext.StandaloneRenderers takes them.
        static IEnumerator<bool> Count(GameObject root)
        {
            count = skinned = 0;
            var stack = new Stack<Transform>();
            stack.Push(root.transform);
            int read = 0;
            while (stack.Count > 0)
            {
                var t = stack.Pop();
                // An object skipped counts as read too: a root of many objects off still gives way every few.
                if ((++read & 31) == 0) yield return true;
                if (t == null || !t.gameObject.activeInHierarchy) continue;
                for (int c = t.childCount - 1; c >= 0; c--) stack.Push(t.GetChild(c));
                var renderer = t.GetComponent<MeshRenderer>();
                if (renderer != null && UvToolContext.TakesNewUv2(renderer, root.transform)) count++;
                if (t.TryGetComponent(out SkinnedMeshRenderer bent) && CountsAsSkinned(bent)) skinned++;
            }
        }

        static void Ticks(bool on)
        {
            EditorApplication.update -= Tick;
            if (on) EditorApplication.update += Tick;
        }
    }
}
