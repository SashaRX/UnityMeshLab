// ProbeHierarchyWalk.cs — a scene's components gathered as GetComponentsInChildren gathers them (each root's objects
// depth first, parents before children, siblings in order; an inactive object and all under it left out unless asked
// for), a few objects a step, so a read of a large scene does not hold the editor in one call. Main thread.

using System;
using System.Collections.Generic;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static class ProbeHierarchyWalk
    {
        /// <summary>
        /// The components of type T under the roots, in GetComponentsInChildren&lt;T&gt;(includeInactive) order, into
        /// found. A step is yielded whenever due says so (its value: the roots done, a share). An object destroyed
        /// between two steps is passed over with what was under it.
        /// </summary>
        internal static IEnumerator<float> Components<T>(IReadOnlyList<GameObject> roots, bool includeInactive, List<T> found, Func<bool> due)
            where T : Component
        {
            var stack = new Stack<Transform>();
            var own = new List<T>();
            for (int r = 0; r < roots.Count; r++)
            {
                var root = roots[r];
                if (root == null) continue;
                stack.Clear();
                stack.Push(root.transform);
                while (stack.Count > 0)
                {
                    var t = stack.Pop();
                    if (t == null) continue;
                    var go = t.gameObject;
                    if (!includeInactive && !go.activeSelf) continue;
                    go.GetComponents(own);
                    found.AddRange(own);
                    for (int c = t.childCount - 1; c >= 0; c--) stack.Push(t.GetChild(c));
                    if (due != null && due()) yield return roots.Count == 0 ? 1f : r / (float)roots.Count;
                }
            }
        }

        /// <summary>Runs a stepped read to its end in one call.</summary>
        internal static void Drain(IEnumerator<float> steps)
        {
            using (steps)
                while (steps.MoveNext())
                {
                    // Each step does its own work; nothing waits between them.
                }
        }
    }
}
