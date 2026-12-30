using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace SashaRX.MeshLab
{
    /// <summary>Selected source LOD only. Authored renderer nodes are independent
    /// boundaries, including instances sharing a mesh asset under different parents.</summary>
    internal static class CollisionHierarchyAnalyzer
    {
        // Root-relative, escaped names with ordinals among same-named siblings.
        // Unrelated collision/LOD nodes added by an export do not shift these ordinals.
        internal static string RelativePath(Transform root, Transform node)
        {
            if (root == null || node == null) return null;
            var parts = new List<string>();
            while (node != null && node != root)
            {
                var parent = node.parent;
                string name = node.name;
                int ordinal = 0;
                if (parent != null)
                    for (int i = 0, index = node.GetSiblingIndex(); i < index; i++)
                        if (parent.GetChild(i).name == name) ordinal++;
                parts.Add(PathPart(name, ordinal));
                node = parent;
            }
            if (node != root) return null;
            parts.Reverse();
            return parts.Count == 0 ? "." : string.Join("/", parts);
        }

        /// <summary>The node at <paramref name="path"/> (as <see cref="RelativePath"/> writes it) below <paramref name="root"/>; null when there is none.</summary>
        internal static Transform Find(Transform root, string path)
        {
            if (root == null || string.IsNullOrEmpty(path)) return null;
            if (path == ".") return root;
            var node = root;
            foreach (string part in path.Split('/'))
            {
                // A bracket of the name itself is escaped: the only one opens the ordinal.
                int mark = part.IndexOf('[');
                if (mark < 0) return null;
                string name = part.Substring(0, mark), ordinal = part.Substring(mark);
                Transform next = null;
                for (int i = 0, seen = 0; i < node.childCount && next == null; i++)
                {
                    var child = node.GetChild(i);
                    if (System.Uri.EscapeDataString(child.name) != name) continue;
                    if (ordinal == $"[{seen}]") next = child;
                    else seen++;
                }
                if (next == null) return null;
                node = next;
            }
            return node;
        }

        /// <summary>
        /// <see cref="RelativePath"/> and <see cref="Find"/> for a look at many nodes: a hierarchy is walked once, the first
        /// time a node of it is asked about. Of one pass and never kept past it, since the hierarchy changes after.
        /// </summary>
        internal sealed class Paths
        {
            readonly Dictionary<Transform, HierarchyPaths<Transform>> below = new Dictionary<Transform, HierarchyPaths<Transform>>();

            internal string Of(Transform root, Transform node) => root != null && node != null ? Below(root).PathOf(node) : null;

            internal Transform At(Transform root, string path) => root != null ? Below(root).Find(path) : null;

            HierarchyPaths<Transform> Below(Transform root)
            {
                if (!below.TryGetValue(root, out var paths))
                    below[root] = paths = new HierarchyPaths<Transform>(root, node => node.name, node => node.Cast<Transform>());
                return paths;
            }
        }

        internal static string PathPart(string name, int ordinal)
            => $"{System.Uri.EscapeDataString(name)}[{ordinal}]";

        /// <summary>The name of the node at the end of <paramref name="path"/> (as <see cref="RelativePath"/> writes it), for messages.</summary>
        internal static string NodeName(string path)
        {
            if (string.IsNullOrEmpty(path)) return path;
            string part = path.Substring(path.LastIndexOf('/') + 1);
            int ordinal = part.LastIndexOf('[');
            return System.Uri.UnescapeDataString(ordinal > 0 ? part.Substring(0, ordinal) : part);
        }

        internal static string InstanceKey(string meshName, string path)
        {
            if (string.IsNullOrEmpty(path)) return meshName;
            using (var hash = System.Security.Cryptography.SHA256.Create())
            {
                var bytes = hash.ComputeHash(System.Text.Encoding.UTF8.GetBytes(path));
                return meshName + InstanceMark + System.BitConverter.ToString(bytes, 0, 8).Replace("-", "");
            }
        }

        const string InstanceMark = "_Instance";
        const int InstanceDigits = 16;

        /// <summary>
        /// The mesh a saved collision node is of, read back from the name <see cref="InstanceKey"/> gave it
        /// ("Wall_LOD0_Instance3FA9…_COL", or a hull below it); null for a node named by anyone else. With no
        /// sidecar beside the file this name is all that tells the collision Mesh Lab made from one made by hand.
        /// </summary>
        internal static string InstanceMesh(string nodeName)
        {
            if (!MeshNaming.IsCollision(nodeName)) return null;
            string key = MeshNaming.StripCollision(nodeName);
            int mark = key.LastIndexOf(InstanceMark, System.StringComparison.Ordinal);
            if (mark <= 0) return null;
            int from = mark + InstanceMark.Length;
            if (key.Length < from + InstanceDigits) return null;
            for (int i = from; i < from + InstanceDigits; i++)
                if (!(key[i] >= '0' && key[i] <= '9' || key[i] >= 'A' && key[i] <= 'F')) return null;
            // A number after it is what a 3D program gives a copy of the node.
            return key.Length == from + InstanceDigits || key[from + InstanceDigits] == '.' ? key.Substring(0, mark) : null;
        }

        internal sealed class Source
        {
            internal MeshEntry entry;
            internal string path;
            internal int depth;
            internal bool visited;
        }

        internal static List<Source> Analyze(Transform root, List<MeshEntry> entries, int lod)
        {
            var selected = new List<Source>();
            var nodes = new Dictionary<Transform, List<Source>>();
            foreach (var entry in entries)
            {
                if (!entry.include || entry.lodIndex != lod) continue;
                var source = new Source { entry = entry };
                selected.Add(source);
                if (entry.renderer == null) continue;
                var node = entry.renderer.transform;
                if (!nodes.TryGetValue(node, out var list)) nodes[node] = list = new List<Source>();
                list.Add(source);
            }
            var result = new List<Source>();
            if (root != null) Visit(root, root.name, 0, nodes, result);
            // Detached sources are unusual but retain the existing API behavior.
            foreach (var source in selected) if (!source.visited) {
                var entry = source.entry;
                source.path = entry.renderer != null ? entry.renderer.name : (entry.fbxMesh != null ? entry.fbxMesh.name : entry.originalMesh?.name);
                result.Add(source);
            }
            return result;
        }

        static void Visit(Transform node, string path, int depth, Dictionary<Transform, List<Source>> nodes, List<Source> output)
        {
            if (nodes.TryGetValue(node, out var sources)) foreach (var source in sources) {
                source.path = path; source.depth = depth; source.visited = true; output.Add(source);
            }
            for (int i = 0; i < node.childCount; i++) {
                var child = node.GetChild(i);
                Visit(child, path + "/" + child.name + "[" + i + "]", depth + 1, nodes, output);
            }
        }
    }
}
