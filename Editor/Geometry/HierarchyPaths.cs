using System;
using System.Collections.Generic;
using System.Linq;

namespace SashaRX.MeshLab
{
    /// <summary>
    /// Every node of a hierarchy with the path <see cref="CollisionHierarchyAnalyzer.RelativePath"/> gives it, read in one
    /// walk: same-named siblings are counted once per parent, where asking for each node goes over its earlier siblings
    /// again at every level. A snapshot of one state of the hierarchy, of Unity's nodes or of any other tree of names.
    /// </summary>
    internal sealed class HierarchyPaths<T> where T : class
    {
        readonly Dictionary<string, T> byPath = new Dictionary<string, T>(StringComparer.Ordinal);
        readonly Dictionary<T, string> pathOf = new Dictionary<T, string>();
        readonly List<(T node, string path)> entries = new List<(T, string)>();
        internal T Root { get; }
        internal IReadOnlyList<(T node, string path)> Entries => entries;

        internal HierarchyPaths(T root, Func<T, string> nameOf, Func<T, IEnumerable<T>> childrenOf)
            : this(root, node => childrenOf(node).Select(child => (child, nameOf(child)))) { }

        /// <summary>As above, each child with the name its path takes.</summary>
        internal HierarchyPaths(T root, Func<T, IEnumerable<(T node, string name)>> childrenOf)
        {
            Root = root;
            Visit(root, ".", childrenOf);
        }

        internal T Find(string path) => path != null && byPath.TryGetValue(path, out var node) ? node : null;

        /// <summary>The node's path, or null for one that is not in the hierarchy.</summary>
        internal string PathOf(T node) => node != null && pathOf.TryGetValue(node, out string path) ? path : null;

        void Visit(T node, string path, Func<T, IEnumerable<(T node, string name)>> childrenOf)
        {
            byPath.Add(path, node);
            pathOf.Add(node, path);
            entries.Add((node, path));
            var seen = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var (child, name) in childrenOf(node))
            {
                seen.TryGetValue(name, out int ordinal);
                seen[name] = ordinal + 1;
                string part = CollisionHierarchyAnalyzer.PathPart(name, ordinal);
                Visit(child, path == "." ? part : string.Join("/", path, part), childrenOf);
            }
        }
    }
}
