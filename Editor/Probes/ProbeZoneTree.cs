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
        // The names from the scene root down to this node, joined by '/' (a '/' or a backslash in a name escaped by a backslash, so two
        // nodes never share it): what a folded group is remembered by.
        public string path;
        // The room's name when this object is a room, else null. A room may also hold rooms.
        public string zone;
        public readonly List<ProbeZoneNode> children = new List<ProbeZoneNode>();
    }

    internal static class ProbeZoneTree
    {
        // Each room with the names of the objects above it, root first. Objects of one name under one parent are one node.
        public static List<ProbeZoneNode> Build(IEnumerable<(IReadOnlyList<string> ancestors, string zone)> zones)
        {
            var roots = new List<ProbeZoneNode>();
            foreach (var (ancestors, zone) in zones)
            {
                var level = roots;
                string path = null;
                ProbeZoneNode node = null;
                foreach (string name in ancestors.Append(zone))
                {
                    string part = Escape(name);
                    path = path == null ? part : path + "/" + part;
                    string key = path;
                    node = level.Find(candidate => candidate.path == key);
                    if (node == null)
                    {
                        node = new ProbeZoneNode { name = name, path = path };
                        level.Add(node);
                    }
                    level = node.children;
                }
                if (node != null)
                    node.zone = zone;
            }
            return roots;
        }

        static string Escape(string name) => name.Replace("\\", "\\\\").Replace("/", "\\/");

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
                var copy = new ProbeZoneNode { name = node.name, path = node.path, zone = passes ? node.zone : null };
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
