// FileIdRebind.Drop.cs — what scenes and prefabs set on objects that leave a model's file, taken out of their
// text (YAML) when the user asks a write to go on without those objects: an override of a removed object, a
// component or child object added to one (with everything below that child), and a reference to one (left as
// none). An instance's objects of a nested prefab follow, as the rebind follows them: what a prefab loses, the
// files built on it lose too.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace SashaRX.UnityMeshLab
{
    internal static partial class FileIdRebind
    {
        /// <summary>What one file lost to <see cref="Drop"/>.</summary>
        internal sealed class Dropped
        {
            /// <summary>Overrides of a removed object, and entries of the lists of components and objects an instance removes.</summary>
            internal int overrides;
            /// <summary>Components and child objects added to a removed object (each child with everything below it).</summary>
            internal int added;
            /// <summary>References to a removed object or to what was added to one, now pointing at nothing.</summary>
            internal int cleared;

            internal bool Any => overrides + added + cleared > 0;

            internal string Words()
            {
                var parts = new List<string>();
                if (overrides > 0) parts.Add($"{overrides} override(s)");
                if (added > 0) parts.Add($"{added} added component(s)/object(s)");
                if (cleared > 0) parts.Add($"{cleared} reference(s) cleared");
                return string.Join(", ", parts);
            }
        }

        static readonly Regex LineHeader = new Regex(@"^--- !u!(\d+) &(-?\d+)", RegexOptions.Compiled, Timeout);
        static readonly Regex TargetItem = new Regex(@"^\s*- target: \{fileID: (-?\d+), guid: ([0-9a-f]{32})", RegexOptions.Compiled, Timeout);
        static readonly Regex ReferenceItem = new Regex(@"^\s*- \{fileID: (-?\d+), guid: ([0-9a-f]{32}), type: \d+\}\s*$", RegexOptions.Compiled, Timeout);
        static readonly Regex AddedItem = new Regex(@"^\s*- targetCorrespondingSourceObject: \{fileID: (-?\d+), guid: ([0-9a-f]{32})", RegexOptions.Compiled, Timeout);
        static readonly Regex AddedObject = new Regex(@"^\s*addedObject: \{fileID: (-?\d+)\}", RegexOptions.Compiled, Timeout);
        static readonly Regex LocalItem = new Regex(@"^\s*- (?:component: )?\{fileID: (-?\d+)\}\s*$", RegexOptions.Compiled, Timeout);
        static readonly Regex Owner = new Regex(@"^\s*(m_GameObject|m_Father|m_PrefabInstance|m_TransformParent): \{fileID: (-?\d+)\}", RegexOptions.Compiled, Timeout);
        static readonly Regex KeyOnly = new Regex(@"^(\s*)([A-Za-z_][A-Za-z0-9_]*):\s*$", RegexOptions.Compiled, Timeout);

        // A document of a YAML asset: its lines [start, end), class and ID, and what it hangs on.
        sealed class Doc
        {
            internal int start, end, type;
            internal long id;
            internal long gameObject, father, prefabInstance, transformParent;
            internal bool deleted;
        }

        /// <summary>
        /// <paramref name="text"/> without what it sets on the objects <paramref name="removed"/> of the asset
        /// <paramref name="source"/>: the overrides of an instance of the asset that target one, the components and child
        /// objects the instance adds to one (deleted with everything below them, nested instances included), and the
        /// references to one or to what was deleted (now <c>{fileID: 0}</c>). <paramref name="gone"/> takes the IDs of
        /// this file's own objects that leave with them (an instance's object of a removed one, what was added): the
        /// objects a file built on this one loses in turn. Pure text; any thread.
        /// </summary>
        internal static string Drop(string text, string source, ICollection<long> removed, Dropped count, out HashSet<long> gone)
        {
            gone = new HashSet<long>();
            if (removed == null || removed.Count == 0 || text.IndexOf(source, StringComparison.Ordinal) < 0) return text;
            var lines = new List<string>(text.Split('\n'));
            var cut = new bool[lines.Count];
            var emptied = new HashSet<int>();
            var docs = ReadDocs(lines);

            // An instance of the asset: its overrides, its lists of removed and added things, for the removed objects.
            foreach (var doc in docs)
            {
                if (doc.type != PrefabInstanceClass || !InstanceOf(lines, doc, source)) continue;
                for (int i = doc.start + 1; i < doc.end; i++)
                {
                    if (cut[i]) continue;
                    string line = lines[i].TrimEnd('\r');
                    var target = TargetItem.Match(line);
                    var listed = target.Success ? target : ReferenceItem.Match(line);
                    if (listed.Success)
                    {
                        if (Names(listed, source, removed))
                        {
                            CutItem(lines, cut, emptied, i, doc.end);
                            count.overrides++;
                        }
                        continue;
                    }
                    var added = AddedItem.Match(line);
                    if (added.Success && Names(added, source, removed))
                    {
                        int end = CutItem(lines, cut, emptied, i, doc.end);
                        for (int j = i + 1; j < end; j++)
                        {
                            var obj = AddedObject.Match(lines[j]);
                            if (obj.Success && long.TryParse(obj.Groups[1].Value, out long id) && id != 0) gone.Add(id);
                        }
                        count.added++;
                    }
                }
                foreach (long id in removed) gone.Add((doc.id ^ id) & InstanceMask);
            }

            // What hangs on a gone object goes with it: a component on its GameObject, a child under its Transform, a
            // nested instance under it and that instance's objects; a gone Transform takes its GameObject.
            gone.Remove(0);
            for (bool more = gone.Count > 0; more;)
            {
                more = false;
                foreach (var doc in docs)
                {
                    if (doc.deleted) continue;
                    if (gone.Contains(doc.id) || gone.Contains(doc.gameObject) || gone.Contains(doc.father)
                        || gone.Contains(doc.prefabInstance) || gone.Contains(doc.transformParent))
                    {
                        doc.deleted = true;
                        gone.Add(doc.id);
                        if ((doc.type == 4 || doc.type == 224) && doc.gameObject != 0) gone.Add(doc.gameObject);
                        more = true;
                    }
                }
            }
            foreach (var doc in docs.Where(d => d.deleted))
                for (int i = doc.start; i < doc.end; i++) cut[i] = true;

            // What still stands: an entry of a list naming a gone object leaves the list, any other reference names nothing.
            for (int i = 0; i < lines.Count; i++)
            {
                if (cut[i]) continue;
                string line = lines[i].TrimEnd('\r');
                // Only the hierarchy's own lists lose the entry; any other list keeps its slot, naming nothing, so the
                // indices that other data pairs with it (a renderer's bones and bind poses) still hold.
                var item = LocalItem.Match(line);
                if (item.Success && long.TryParse(item.Groups[1].Value, out long itemId) && gone.Contains(itemId)
                    && StructuralLists.Contains(ListKey(lines, cut, i) ?? ""))
                {
                    CutItem(lines, cut, emptied, i, lines.Count);
                    count.cleared++;
                    continue;
                }
                int cleared = 0;
                var lost = gone;
                string after = Local.Replace(lines[i], m =>
                    long.TryParse(m.Groups[1].Value, out long id) && id != 0 && lost.Contains(id) ? Cleared(ref cleared) : m.Value);
                after = Referenced.Replace(after, m =>
                    m.Groups[2].Value == source && long.TryParse(m.Groups[1].Value, out long id) && removed.Contains(id) ? Cleared(ref cleared) : m.Value);
                if (cleared > 0) { lines[i] = after; count.cleared += cleared; }
            }

            // A list whose every entry left is written as Unity writes an empty one.
            foreach (int key in emptied)
            {
                if (cut[key]) continue;
                var m = KeyOnly.Match(lines[key].TrimEnd('\r'));
                if (!m.Success) continue;
                int indent = m.Groups[1].Value.Length;
                int next = key + 1;
                while (next < lines.Count && cut[next]) next++;
                if (next < lines.Count)
                {
                    string following = lines[next].TrimEnd('\r');
                    int at = Indent(following);
                    if (at > indent || (at == indent && following.Substring(at).StartsWith("- ", StringComparison.Ordinal))) continue;
                }
                bool cr = lines[key].EndsWith("\r", StringComparison.Ordinal);
                lines[key] = m.Groups[1].Value + m.Groups[2].Value + ": []" + (cr ? "\r" : "");
            }

            var kept = new List<string>(lines.Count);
            for (int i = 0; i < lines.Count; i++)
                if (!cut[i]) kept.Add(lines[i]);
            return string.Join("\n", kept);
        }

        // The lists whose entries are the hierarchy itself: a GameObject's components, a Transform's children, a scene's roots.
        static readonly HashSet<string> StructuralLists = new HashSet<string>(StringComparer.Ordinal) { "m_Component", "m_Children", "m_Roots" };

        // The key of the list whose entry starts at line i: the nearest line above at the entry's indent that is no entry.
        static string ListKey(List<string> lines, bool[] cut, int i)
        {
            int indent = Indent(lines[i]);
            for (int k = i - 1; k >= 0; k--)
            {
                if (cut[k]) continue;
                string line = lines[k].TrimEnd('\r');
                int at = Indent(line);
                if (at < indent) return null;
                if (at > indent || line.Substring(at).StartsWith("- ", StringComparison.Ordinal)) continue;
                var m = KeyOnly.Match(line);
                return m.Success ? m.Groups[2].Value : null;
            }
            return null;
        }

        static string Cleared(ref int cleared)
        {
            cleared++;
            return "{fileID: 0}";
        }

        static bool Names(Match match, string source, ICollection<long> removed)
            => match.Groups[2].Value == source && long.TryParse(match.Groups[1].Value, out long id) && removed.Contains(id);

        static bool InstanceOf(List<string> lines, Doc doc, string source)
        {
            for (int i = doc.start + 1; i < doc.end; i++)
            {
                var m = SourcePrefab.Match(lines[i]);
                if (m.Success) return m.Groups[1].Value == source;
            }
            return false;
        }

        static List<Doc> ReadDocs(List<string> lines)
        {
            var docs = new List<Doc>();
            Doc doc = null;
            for (int i = 0; i < lines.Count; i++)
            {
                var header = LineHeader.Match(lines[i]);
                if (header.Success)
                {
                    if (doc != null) doc.end = i;
                    doc = new Doc { start = i, end = lines.Count };
                    int.TryParse(header.Groups[1].Value, out doc.type);
                    long.TryParse(header.Groups[2].Value, out doc.id);
                    docs.Add(doc);
                    continue;
                }
                if (doc == null) continue;
                var owner = Owner.Match(lines[i]);
                if (!owner.Success || !long.TryParse(owner.Groups[2].Value, out long id)) continue;
                // Only the document's own fields (two spaces in), not a nested mapping's of the same name.
                if (Indent(lines[i]) != 2 && owner.Groups[1].Value != "m_TransformParent") continue;
                switch (owner.Groups[1].Value)
                {
                    case "m_GameObject": doc.gameObject = id; break;
                    case "m_Father": doc.father = id; break;
                    case "m_PrefabInstance": doc.prefabInstance = id; break;
                    case "m_TransformParent": if (doc.type == PrefabInstanceClass) doc.transformParent = id; break;
                }
            }
            return docs;
        }

        static int Indent(string line)
        {
            int at = 0;
            while (at < line.Length && line[at] == ' ') at++;
            return at;
        }

        // Cuts the list entry starting at line i (its "- " line and the lines indented deeper), up to limit; notes the
        // list's key so that an emptied list is written as []. Answers the line after the entry.
        static int CutItem(List<string> lines, bool[] cut, HashSet<int> emptied, int i, int limit)
        {
            int indent = Indent(lines[i]);
            int end = i + 1;
            while (end < limit)
            {
                string line = lines[end].TrimEnd('\r');
                if (line.Length > 0 && Indent(line) <= indent) break;
                end++;
            }
            for (int j = i; j < end; j++) cut[j] = true;
            for (int k = i - 1; k >= 0; k--)
            {
                if (cut[k]) continue;
                string line = lines[k].TrimEnd('\r');
                int at = Indent(line);
                if (at < indent || (at == indent && !line.Substring(at).StartsWith("- ", StringComparison.Ordinal)))
                {
                    if (at == indent) emptied.Add(k);
                    break;
                }
            }
            return end;
        }
    }
}
