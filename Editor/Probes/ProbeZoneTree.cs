// ProbeZoneTree.cs — the scene's rooms as the Light Probes tab lists them: a tree like the Hierarchy, each room under the
// objects that hold it, in the Hierarchy's order. Pure data in and out.

using System;
using System.Collections.Generic;
using System.Linq;

namespace SashaRX.UnityMeshLab
{
    internal sealed class ProbeZoneNode
    {
        public string name;
        // The objects from the scene root down to this node, each by its identity, joined by '/' (a '/' or a backslash in an
        // identity escaped by a backslash): what a folded group is remembered by. Two nodes never share it, not even two
        // siblings of one name, and reordering siblings does not move it from one to the other.
        public string path;
        // The names from the scene root down to this node, joined by '/', as the Hierarchy would read them.
        public string label;
        // The room's key (ProbeZoneKeys) when this object is a room, else null: its name, or its path when another room has the
        // name. A room may also hold rooms.
        public string zone;
        public readonly List<ProbeZoneNode> children = new List<ProbeZoneNode>();
    }

    internal static class ProbeZoneTree
    {
        // Each room as the chain of objects from the scene root down to it, the last being the room itself, in the Hierarchy's
        // order. Each object comes with its name and its identity: a string no other object under the same parent has and that
        // stays with the object when its siblings move (the tab passes the object's GlobalObjectId).
        // keys: each room's key, in the order of the chains; null: a room is keyed by its name.
        public static List<ProbeZoneNode> Build(IEnumerable<IReadOnlyList<(string name, string identity)>> chains, IReadOnlyList<string> keys = null)
        {
            var roots = new List<ProbeZoneNode>();
            int index = -1;
            foreach (var chain in chains)
            {
                index++;
                var level = roots;
                string path = null, label = null;
                ProbeZoneNode node = null;
                foreach (var (name, identity) in chain)
                {
                    string part = Escape(identity);
                    path = path == null ? part : path + "/" + part;
                    label = label == null ? name : label + "/" + name;
                    string key = path;
                    node = level.Find(candidate => candidate.path == key);
                    if (node == null)
                    {
                        node = new ProbeZoneNode { name = name, path = path, label = label };
                        level.Add(node);
                    }
                    level = node.children;
                }
                if (node != null)
                    node.zone = keys != null ? keys[index] : node.name;
            }
            return roots;
        }

        internal static string Escape(string name) => name.Replace("\\", "\\\\").Replace("/", "\\/");

        // The rooms of a node and of everything under it, each once.
        public static List<string> ZonesUnder(ProbeZoneNode node)
        {
            var found = new List<string>();
            Collect(node, found);
            return found.Distinct(StringComparer.Ordinal).ToList();
        }

        static void Collect(ProbeZoneNode node, List<string> found)
        {
            if (node.zone != null)
                found.Add(node.zone);
            foreach (var child in node.children)
                Collect(child, found);
        }

        // The rooms that pass, with the objects above them; a room that fails stays only as a group holding rooms that pass.
        public static List<ProbeZoneNode> Filter(IEnumerable<ProbeZoneNode> nodes, Func<string, bool> keep)
        {
            var kept = new List<ProbeZoneNode>();
            foreach (var node in nodes)
            {
                var children = Filter(node.children, keep);
                bool passes = node.zone != null && keep(node.zone);
                if (!passes && children.Count == 0)
                    continue;
                var copy = new ProbeZoneNode { name = node.name, path = node.path, label = node.label, zone = passes ? node.zone : null };
                copy.children.AddRange(children);
                kept.Add(copy);
            }
            return kept;
        }

        // The rows on screen: each node with its depth, the children of a folded group left out.
        public static List<(ProbeZoneNode node, int depth)> Rows(IEnumerable<ProbeZoneNode> roots, Func<ProbeZoneNode, bool> folded)
        {
            var rows = new List<(ProbeZoneNode, int)>();
            AddRows(roots, 0, folded, rows);
            return rows;
        }

        static void AddRows(IEnumerable<ProbeZoneNode> nodes, int depth, Func<ProbeZoneNode, bool> folded, List<(ProbeZoneNode, int)> rows)
        {
            foreach (var node in nodes)
            {
                rows.Add((node, depth));
                if (node.children.Count > 0 && !folded(node))
                    AddRows(node.children, depth + 1, folded, rows);
            }
        }
    }
}
