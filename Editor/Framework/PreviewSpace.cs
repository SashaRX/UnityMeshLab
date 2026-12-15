using System.Collections.Generic;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>Model coordinates for the isolated canvas. The selected root and
    /// all its scene ancestors contribute no translation, rotation or scale.</summary>
    internal static class PreviewSpace
    {
        internal static Matrix4x4 LocalToRoot(Transform source, Transform root)
        {
            if (!source || !root) return Matrix4x4.identity;
            var matrix = Matrix4x4.identity;
            var current = source;
            while (current && current != root) {
                matrix = Matrix4x4.TRS(current.localPosition, current.localRotation, current.localScale) * matrix;
                current = current.parent;
            }
            // A renderer outside the selected model has no shared model frame.
            return current == root ? matrix : Matrix4x4.identity;
        }

        static readonly List<Transform> path = new List<Transform>();

        /// <summary><see cref="LocalToRoot(Transform, Transform)"/> for many sources under one root: each transform's
        /// own placement is read once, its parent's taken from <paramref name="known"/> (empty at the start of a pass,
        /// null for a transform outside the root). A level's 8,442 renderers each walked up their whole hierarchy held a
        /// Layout 234 ms.</summary>
        internal static Matrix4x4 LocalToRoot(Transform source, Transform root, Dictionary<Transform, Matrix4x4?> known)
        {
            if (!source || !root) return Matrix4x4.identity;
            path.Clear();
            Matrix4x4? above;
            var current = source;
            while (true) {
                if (!current) { above = null; break; }
                if (current == root) { above = Matrix4x4.identity; break; }
                if (known.TryGetValue(current, out above)) break;
                path.Add(current);
                current = current.parent;
            }
            for (int i = path.Count - 1; i >= 0; --i) {
                var t = path[i];
                // A renderer outside the selected model has no shared model frame.
                if (above.HasValue) above = above.Value * Matrix4x4.TRS(t.localPosition, t.localRotation, t.localScale);
                known[t] = above;
            }
            path.Clear();
            return above ?? Matrix4x4.identity;
        }

        // Foliage may expand a selected LOD child to sibling LOD renderers.
        // Express those siblings in the selected child's frame without passing
        // through world space or its potentially singular scene ancestors.
        internal static Matrix4x4 LocalToRelatedRoot(Transform source, Transform root)
        {
            if (!source || !root || source.IsChildOf(root)) return LocalToRoot(source, root);
            var sourceToCommon = Matrix4x4.identity;
            for (var common = source; common; common = common.parent) {
                if (root.IsChildOf(common))
                    return LocalToRoot(root, common).inverse * sourceToCommon;
                sourceToCommon = Matrix4x4.TRS(common.localPosition, common.localRotation, common.localScale) * sourceToCommon;
            }
            return Matrix4x4.identity;
        }
    }
}
