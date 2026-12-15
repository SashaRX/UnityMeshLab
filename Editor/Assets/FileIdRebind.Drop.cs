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

        // The time limit of a match, here: a field of another file of this partial class may not be set yet when these are.
        static readonly TimeSpan DropMatchTimeout = TimeSpan.FromMinutes(1);
        static readonly Regex LineHeader = new Regex(@"^--- !u!(\d+) &(-?\d+)", RegexOptions.Compiled, DropMatchTimeout);
        static readonly Regex TargetItem = new Regex(@"^\s*- target: \{fileID: (-?\d+), guid: ([0-9a-f]{32})", RegexOptions.Compiled, DropMatchTimeout);
        static readonly Regex ReferenceItem = new Regex(@"^\s*- \{fileID: (-?\d+), guid: ([0-9a-f]{32}), type: \d+\}\s*$", RegexOptions.Compiled, DropMatchTimeout);
        static readonly Regex AddedItem = new Regex(@"^\s*- targetCorrespondingSourceObject: \{fileID: (-?\d+), guid: ([0-9a-f]{32})", RegexOptions.Compiled, DropMatchTimeout);
        static readonly Regex AddedObject = new Regex(@"^\s*addedObject: \{fileID: (-?\d+)\}", RegexOptions.Compiled, DropMatchTimeout);
        static readonly Regex LocalItem = new Regex(@"^\s*- (?:component: )?\{fileID: (-?\d+)\}\s*$", RegexOptions.Compiled, DropMatchTimeout);
        static readonly Regex Owner = new Regex(@"^\s*(m_GameObject|m_Father|m_PrefabInstance|m_TransformParent): \{fileID: (-?\d+)\}", RegexOptions.Compiled, DropMatchTimeout);
        static readonly Regex KeyOnly = new Regex(@"^(\s*)([A-Za-z_][A-Za-z0-9_]*):\s*$", RegexOptions.Compiled, DropMatchTimeout);
        static readonly Regex LocalReference = new Regex(@"\{fileID: (-?\d+)\}", RegexOptions.Compiled, DropMatchTimeout);
        static readonly Regex SourceReference = new Regex(@"\{fileID: (-?\d+), guid: ([0-9a-f]{32}), type: (\d+)\}", RegexOptions.Compiled, DropMatchTimeout);
        // Serialized field names can include Unicode and compiler-generated <Property>k__BackingField names.
        const string ScalarKey = @"[^\s:'""{}\[\],#]+";
        // What stands before a reference that is a YAML value: an indent, a list's dash, a key. Text in a string has more.
        static readonly Regex ValuePrefix = new Regex(@"^\s*(?:- )?(?:" + ScalarKey + @": )?$", RegexOptions.Compiled, DropMatchTimeout);
        // A scalar that opens with a quote: its quote, after the indent, a list's dash, a key.
        static readonly Regex QuotedStart = new Regex(@"^\s*(?:- )?(?:" + ScalarKey + @": )?(['""])", RegexOptions.Compiled, DropMatchTimeout);
        static readonly Regex BlockScalarStart = new Regex(@"^(\s*)(- )?(" + ScalarKey + @": )?[|>](?:[1-9][+-]?|[+-][1-9]?)?\s*(?:#.*)?$", RegexOptions.Compiled, DropMatchTimeout);
        static readonly Regex Corresponding = new Regex(@"^  m_CorrespondingSourceObject: \{fileID: (-?\d+), guid: ([0-9a-f]{32}), type: \d+\}", RegexOptions.Compiled, DropMatchTimeout);
        static readonly Regex InstanceSource = new Regex(@"^  m_SourcePrefab: \{fileID: -?\d+, guid: ([0-9a-f]{32}), type: \d+\}", RegexOptions.Compiled, DropMatchTimeout);
        const int GameObjectClass = 1, TransformClass = 4, RectTransformClass = 224, SceneRootsClass = 1660057539;

        // A document of a YAML asset: its lines [start, end), class and ID, and what it hangs on.
        sealed class Doc
        {
            internal int start, end, type;
            internal long id;
            internal long gameObject, father, prefabInstance, transformParent;
            // The object of the source asset this one stands for (an instance's object): its ID and the asset's GUID.
            internal long correspondingId;
            internal string correspondingGuid;
            internal bool deleted;

            // A Transform (or RectTransform) takes its GameObject with it.
            internal bool IsTransform => type == TransformClass || type == RectTransformClass;
            // The fields of what it hangs on read so far: Unity writes its own before a script's, which may share a name.
            internal readonly HashSet<string> read = new HashSet<string>(StringComparer.Ordinal);

            internal bool HangsOn(HashSet<long> gone)
                => gone.Contains(id) || gone.Contains(gameObject) || gone.Contains(father)
                    || gone.Contains(prefabInstance) || gone.Contains(transformParent);
        }

        /// <summary>
        /// <paramref name="text"/> without what it sets on the objects <paramref name="removed"/> of the asset
        /// <paramref name="source"/>: the overrides of an instance of the asset that target one, the components and child
        /// objects the instance adds to one (deleted with everything below them, nested instances included), and the
        /// references to one or to what was deleted (now <c>{fileID: 0}</c>; an entry of a GameObject's components, a
        /// Transform's children or a scene's roots leaves its list). <paramref name="gone"/> takes the IDs of this file's
        /// own objects that leave with them (an instance's object of a removed one, what was added): the objects a file
        /// built on this one loses in turn. Pure text; any thread.
        /// </summary>
        internal static string Drop(string text, string source, ICollection<long> removed, Dropped count, out HashSet<long> gone)
            => Drop(text, source, removed, count, null, out gone);

        /// <summary>
        /// As above; <paramref name="objectsOf"/> answers, by an asset's GUID, the IDs of every object the asset holds (those
        /// of the prefabs nested in it as it names them): a nested instance deleted from the file takes them with it, under
        /// the IDs this file gives them, which have no document of their own here (a reference or override of one is
        /// dropped as of a removed object). Null: only the objects with a document leave.
        /// </summary>
        internal static string Drop(string text, string source, ICollection<long> removed, Dropped count,
            Func<string, ICollection<long>> objectsOf, out HashSet<long> gone)
        {
            if (removed == null || removed.Count == 0 || text.IndexOf(source, StringComparison.Ordinal) < 0)
            {
                gone = new HashSet<long>();
                return text;
            }
            var pass = new DropPass(text, source, removed, count) { objectsOf = objectsOf };
            pass.Instances();
            pass.Subtrees();
            pass.Clear();
            pass.EmptyLists();
            gone = pass.gone;
            return pass.Text();
        }

        // One file's drop: its lines, the ones cut, the lists that lost entries, its documents, the IDs gone.
        sealed class DropPass
        {
            readonly List<string> lines;
            readonly bool[] cut;
            readonly HashSet<int> emptied = new HashSet<int>();
            readonly List<Doc> docs;
            // The document each line is of (null before the first header).
            readonly Doc[] docOf;
            // Lines that continue a quoted or block scalar from above: text, never a reference or ownership field.
            readonly bool[] inString;
            readonly string source;
            readonly ICollection<long> removed;
            readonly Dropped count;
            internal readonly HashSet<long> gone = new HashSet<long>();
            internal Func<string, ICollection<long>> objectsOf;

            internal DropPass(string text, string source, ICollection<long> removed, Dropped count)
            {
                lines = new List<string>(text.Split('\n'));
                cut = new bool[lines.Count];
                inString = StringLines(lines);
                docs = ReadDocs(lines, inString);
                docOf = new Doc[lines.Count];
                foreach (var doc in docs)
                    for (int i = doc.start; i < doc.end; i++) docOf[i] = doc;
                this.source = source;
                this.removed = removed;
                this.count = count;
            }

            // An instance of the asset: its overrides, its lists of removed and added things, for the removed objects.
            internal void Instances()
            {
                foreach (var doc in docs)
                {
                    if (doc.type != PrefabInstanceClass || !InstanceOf(doc)) continue;
                    for (int i = doc.start + 1; i < doc.end; i++)
                        if (!cut[i] && !inString[i]) InstanceLine(i, doc.end);
                    foreach (long id in removed) gone.Add((doc.id ^ id) & InstanceMask);
                }
                // A scene names an instance's object by an ID of its own (not the instance's ^ the source's): the document
                // that stands for a removed object of the asset goes by what it says it stands for.
                foreach (var doc in docs)
                    if (doc.correspondingGuid == source && removed.Contains(doc.correspondingId)) gone.Add(doc.id);
                gone.Remove(0);
            }

            void InstanceLine(int i, int end)
            {
                string line = lines[i].TrimEnd('\r');
                var target = TargetItem.Match(line);
                var listed = target.Success ? target : ReferenceItem.Match(line);
                if (listed.Success)
                {
                    if (!Names(listed, source, removed)) return;
                    CutItem(i, end);
                    count.overrides++;
                    return;
                }
                var added = AddedItem.Match(line);
                if (!added.Success || !Names(added, source, removed)) return;
                int after = CutItem(i, end);
                for (int j = i + 1; j < after; j++)
                {
                    var obj = AddedObject.Match(lines[j]);
                    if (obj.Success && long.TryParse(obj.Groups[1].Value, out long id) && id != 0) gone.Add(id);
                }
                count.added++;
            }

            bool InstanceOf(Doc doc) => NestedSource(lines, inString, doc) == source;

            // A deleted instance's objects that have no document here: every object of its asset, under this file's IDs.
            void ImplicitObjects(Doc doc)
            {
                if (objectsOf == null || doc.type != PrefabInstanceClass) return;
                string of = NestedSource(lines, inString, doc);
                if (of == null) return;
                foreach (long id in objectsOf(of))
                {
                    long here = (doc.id ^ id) & InstanceMask;
                    if (here != 0) gone.Add(here);
                }
            }

            // What hangs on a gone object goes with it: a component on its GameObject, a child under its Transform, a
            // nested instance under it and that instance's objects; a gone Transform takes its GameObject.
            internal void Subtrees()
            {
                bool more = gone.Count > 0;
                while (more)
                {
                    more = false;
                    foreach (var doc in docs.Where(d => !d.deleted && d.HangsOn(gone)))
                    {
                        doc.deleted = true;
                        gone.Add(doc.id);
                        ImplicitObjects(doc);
                        if (doc.IsTransform && doc.gameObject != 0) gone.Add(doc.gameObject);
                        more = true;
                    }
                }
                foreach (var doc in docs.Where(d => d.deleted))
                    for (int i = doc.start; i < doc.end; i++) cut[i] = true;
            }

            // What still stands: an entry of a hierarchy list naming a gone object leaves the list; any other reference
            // names nothing, an entry of another list keeping its slot so that the data paired with its index (a renderer's
            // bones and bind poses) still holds.
            internal void Clear()
            {
                for (int i = 0; i < lines.Count; i++)
                {
                    if (cut[i] || inString[i]) continue;
                    var item = LocalItem.Match(lines[i].TrimEnd('\r'));
                    if (item.Success && long.TryParse(item.Groups[1].Value, out long itemId) && gone.Contains(itemId)
                        && Structural(i))
                    {
                        CutItem(i, lines.Count);
                        count.cleared++;
                        continue;
                    }
                    ClearLine(i);
                }
            }

            // Whether the entry at line i is of a list that is the hierarchy itself: a GameObject's components, a Transform's
            // children, a scene's roots, as the object's own field (a script's list of the same name keeps its slots).
            bool Structural(int i)
            {
                var doc = docOf[i];
                string key = ListKey(i, out int keyIndent);
                if (doc == null || key == null || keyIndent != 2) return false;
                return (key == "m_Component" && doc.type == GameObjectClass)
                    || (key == "m_Children" && doc.IsTransform)
                    || (key == "m_Roots" && doc.type == SceneRootsClass);
            }

            void ClearLine(int i)
            {
                int cleared = 0;
                string after = LocalReference.Replace(lines[i], m =>
                    IsValue(m) && long.TryParse(m.Groups[1].Value, out long id) && id != 0 && gone.Contains(id) ? Cleared(ref cleared) : m.Value);
                after = SourceReference.Replace(after, m =>
                    IsValue(m) && m.Groups[2].Value == source && long.TryParse(m.Groups[1].Value, out long id) && removed.Contains(id)
                        ? Cleared(ref cleared) : m.Value);
                if (cleared == 0) return;
                lines[i] = after;
                count.cleared += cleared;
            }

            // A list whose every entry left is written as Unity writes an empty one.
            internal void EmptyLists()
            {
                foreach (int key in emptied.Where(k => !cut[k]))
                {
                    var m = KeyOnly.Match(lines[key].TrimEnd('\r'));
                    if (!m.Success || HasEntries(key, m.Groups[1].Value.Length)) continue;
                    bool cr = lines[key].EndsWith("\r", StringComparison.Ordinal);
                    lines[key] = m.Groups[1].Value + m.Groups[2].Value + ": []" + (cr ? "\r" : "");
                }
            }

            bool HasEntries(int key, int indent)
            {
                int next = key + 1;
                while (next < lines.Count && cut[next]) next++;
                if (next >= lines.Count) return false;
                string following = lines[next].TrimEnd('\r');
                int at = Indent(following);
                return at > indent || (at == indent && IsEntry(following, at));
            }

            internal string Text()
            {
                var kept = new List<string>(lines.Count);
                for (int i = 0; i < lines.Count; i++)
                    if (!cut[i]) kept.Add(lines[i]);
                return string.Join("\n", kept);
            }

            // The key of the list whose entry starts at line i: the nearest line above at the entry's indent that is no entry.
            string ListKey(int i, out int indent)
            {
                indent = Indent(lines[i]);
                for (int k = i - 1; k >= 0; k--)
                {
                    if (cut[k]) continue;
                    string line = lines[k].TrimEnd('\r');
                    int at = Indent(line);
                    if (at < indent) return null;
                    if (at > indent || IsEntry(line, at)) continue;
                    var m = KeyOnly.Match(line);
                    return m.Success ? m.Groups[2].Value : null;
                }
                return null;
            }

            // Cuts the list entry starting at line i (its "- " line and the lines indented deeper), up to limit; notes the
            // list's key so that an emptied list is written as []. Answers the line after the entry.
            int CutItem(int i, int limit)
            {
                int indent = Indent(lines[i]);
                int end = i + 1;
                while (end < limit && !EndsEntry(lines[end].TrimEnd('\r'), indent)) end++;
                for (int j = i; j < end; j++) cut[j] = true;
                int key = KeyAbove(i, indent);
                if (key >= 0) emptied.Add(key);
                return end;
            }

            int KeyAbove(int i, int indent)
            {
                for (int k = i - 1; k >= 0; k--)
                {
                    if (cut[k]) continue;
                    string line = lines[k].TrimEnd('\r');
                    int at = Indent(line);
                    if (at > indent || (at == indent && IsEntry(line, at))) continue;
                    return at == indent ? k : -1;
                }
                return -1;
            }
        }

        // Lines that carry on a scalar opened above. A quoted string ends at its closing quote; a literal/folded block
        // ends at the next nonempty line outside its indentation. Neither contains YAML references or owner fields.
        static bool[] StringLines(List<string> lines)
        {
            var inString = new bool[lines.Count];
            char open = '\0';
            int blockIndent = -1;
            for (int i = 0; i < lines.Count; i++)
            {
                string line = lines[i].TrimEnd('\r');
                if (blockIndent >= 0 && (string.IsNullOrWhiteSpace(line) || Indent(line) > blockIndent))
                {
                    inString[i] = true;
                    continue;
                }
                blockIndent = -1;
                inString[i] = open != '\0';
                open = OpenAfter(line, open);
                if (!inString[i] && open == '\0')
                {
                    var block = BlockScalarStart.Match(line);
                    if (block.Success)
                        blockIndent = block.Groups[1].Value.Length + (block.Groups[2].Success && block.Groups[3].Success ? 2 : 0);
                }
            }
            return inString;
        }

        // The quote a string is still open by after the line, given the one open before it ('\0' for none).
        static char OpenAfter(string line, char open)
        {
            if (open != '\0') return CloseAt(line, 0, open) >= 0 ? '\0' : open;
            var m = QuotedStart.Match(line);
            if (!m.Success) return '\0';
            char quote = m.Groups[1].Value[0];
            return CloseAt(line, m.Groups[1].Index + 1, quote) < 0 ? quote : '\0';
        }

        // Where a scalar quoted by quote closes on the line from position from, or -1: '' is a single quote in a
        // single-quoted one, a backslash escapes in a double-quoted one.
        static int CloseAt(string line, int from, char quote)
        {
            int j = from;
            while (j < line.Length)
            {
                char c = line[j];
                bool escapes = (quote == '"' && c == '\\')
                    || (quote == '\'' && c == quote && j + 1 < line.Length && line[j + 1] == '\'');
                if (escapes) j += 2;
                else if (c == quote) return j;
                else j++;
            }
            return -1;
        }

        // The GUID of the asset an instance document is of: the document's own field, at its indent, never text in an
        // override's value. Null when it names none.
        static string NestedSource(List<string> lines, bool[] inString, Doc doc)
        {
            for (int i = doc.start + 1; i < doc.end; i++)
            {
                if (inString[i]) continue;
                var m = InstanceSource.Match(lines[i]);
                if (m.Success) return m.Groups[1].Value;
            }
            return null;
        }

        // Whether a matched reference is a YAML value (a key's, a list entry's), not text inside a string value.
        static bool IsValue(Match m) => ValuePrefix.IsMatch(LineBefore(m));

        static string LineBefore(Match m)
        {
            string text = m.Result("$`");
            int start = text.LastIndexOf('\n') + 1;
            return text.Substring(start);
        }

        static bool EndsEntry(string line, int indent) => line.Length > 0 && Indent(line) <= indent;

        static bool IsEntry(string line, int at) => string.CompareOrdinal(line, at, "- ", 0, 2) == 0;

        static string Cleared(ref int cleared)
        {
            cleared++;
            return "{fileID: 0}";
        }

        static bool Names(Match match, string source, ICollection<long> removed)
            => match.Groups[2].Value == source && long.TryParse(match.Groups[1].Value, out long id) && removed.Contains(id);

        static List<Doc> ReadDocs(List<string> lines, bool[] inString)
        {
            var docs = new List<Doc>();
            Doc doc = null;
            string ownerGroup = null;
            for (int i = 0; i < lines.Count; i++)
            {
                if (inString[i]) continue;
                var header = LineHeader.Match(lines[i]);
                if (!header.Success)
                {
                    int indent = Indent(lines[i]);
                    if (indent <= 2 && !string.IsNullOrWhiteSpace(lines[i]))
                    {
                        var key = KeyOnly.Match(lines[i]);
                        ownerGroup = indent == 2 && key.Success ? key.Groups[2].Value : null;
                    }
                    if (doc != null) ReadOwner(doc, lines[i], ownerGroup);
                    continue;
                }
                if (doc != null) doc.end = i;
                doc = new Doc { start = i, end = lines.Count };
                int.TryParse(header.Groups[1].Value, out doc.type);
                long.TryParse(header.Groups[2].Value, out doc.id);
                docs.Add(doc);
                ownerGroup = null;
            }
            return docs;
        }

        // What a document hangs on, from one of its lines: only its own fields (two spaces in), not a nested mapping's of
        // the same name; an instance's parent is in its m_Modification.
        static void ReadOwner(Doc doc, string line, string ownerGroup)
        {
            var corresponding = Corresponding.Match(line);
            if (corresponding.Success && doc.read.Add("m_CorrespondingSourceObject")
                && long.TryParse(corresponding.Groups[1].Value, out long source))
            {
                doc.correspondingId = source;
                doc.correspondingGuid = corresponding.Groups[2].Value;
                return;
            }
            var owner = Owner.Match(line);
            if (!owner.Success || !long.TryParse(owner.Groups[2].Value, out long id)) return;
            string field = owner.Groups[1].Value;
            if (field == "m_TransformParent")
            {
                if (doc.type == PrefabInstanceClass && Indent(line) == 4 && ownerGroup == "m_Modification"
                    && doc.read.Add(field)) doc.transformParent = id;
                return;
            }
            // The object's own field: two spaces in, the first of its name (a script's field of that name comes later).
            if (Indent(line) != 2 || !doc.read.Add(field)) return;
            if (field == "m_GameObject" && doc.type != GameObjectClass) doc.gameObject = id;
            else if (field == "m_Father" && doc.IsTransform) doc.father = id;
            else if (field == "m_PrefabInstance") doc.prefabInstance = id;
        }

        static int Indent(string line)
        {
            int at = 0;
            while (at < line.Length && line[at] == ' ') at++;
            return at;
        }
    }
}
