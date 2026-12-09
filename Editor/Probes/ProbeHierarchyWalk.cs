// ProbeHierarchyWalk.cs — a scene's objects visited as GetComponentsInChildren visits them (each root's objects depth
// first, parents before children, siblings in order; the root itself always, an object inactive in the hierarchy below it
// left out unless asked for), a few objects a step, so a read of a large scene does not hold the editor in one call.
// Main thread.

using System;
using System.Collections.Generic;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static class ProbeHierarchyWalk
    {
        /// <summary>
        /// Visits the objects under the roots in GetComponentsInChildren(includeInactive) order: a root always, an object
        /// under it only when it is active in the hierarchy (or includeInactive). visit returns true to stop the walk. A step
        /// is yielded whenever due says so (its value: the share of the roots done), also among objects passed over. An
        /// object destroyed between two steps is passed over with what was under it.
        /// </summary>
        internal static IEnumerator<float> Objects(IReadOnlyList<GameObject> roots, bool includeInactive, Func<GameObject, bool> visit, Func<bool> due)
        {
            // Each level of the walk: an object and the next of its children to visit.
            var stack = new Stack<(Transform parent, int next)>();
            for (int r = 0; r < roots.Count; r++)
            {
                var root = roots[r];
                if (root == null) continue;
                float share = r / (float)roots.Count;
                if (visit(root)) yield break;
                if (due != null && due()) yield return share;
                if (root == null || (!includeInactive && !root.activeInHierarchy)) continue;
                stack.Clear();
                stack.Push((root.transform, 0));
                while (stack.Count > 0)
                {
                    var (parent, next) = stack.Pop();
                    if (parent == null || next >= parent.childCount) continue;
                    stack.Push((parent, next + 1));
                    var child = parent.GetChild(next);
                    if (includeInactive || child.gameObject.activeSelf)
                    {
                        if (visit(child.gameObject)) yield break;
                        stack.Push((child, 0));
                    }
                    if (due != null && due()) yield return share;
                }
            }
        }

        /// <summary>The components of type T under the roots, in GetComponentsInChildren&lt;T&gt;(includeInactive) order, into found.</summary>
        internal static IEnumerator<float> Components<T>(IReadOnlyList<GameObject> roots, bool includeInactive, List<T> found, Func<bool> due)
            where T : Component
        {
            var own = new List<T>();
            return Objects(roots, includeInactive, go =>
            {
                go.GetComponents(own);
                found.AddRange(own);
                return false;
            }, due);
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
