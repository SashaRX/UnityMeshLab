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
            /// <summary>Slots of a LODGroup's level that show the nearest LOD left of a removed renderer's part (<see cref="DropPass.Levels"/>).</summary>
            internal int stoodIn;
            /// <summary>Levels that left a LODGroup of the file with the last renderer they showed of their own.</summary>
            internal int levels;

            internal bool Any => overrides + added + cleared + stoodIn + levels > 0;

            internal void Add(Dropped more)
            {
                overrides += more.overrides;
                added += more.added;
                cleared += more.cleared;
                stoodIn += more.stoodIn;
                levels += more.levels;
            }

            internal string Words()
            {
                var parts = new List<string>();
                if (overrides > 0) parts.Add($"{overrides} override(s)");
                if (added > 0) parts.Add($"{added} added component(s)/object(s)");
                if (cleared > 0) parts.Add($"{cleared} reference(s) cleared");
                if (stoodIn > 0) parts.Add($"{stoodIn} LOD slot(s) now show the nearest LOD left of the same part");
                if (levels > 0) parts.Add($"{levels} LOD level(s) with nothing of their own taken out");
                return string.Join(", ", parts);
            }
        }

        // The time limit of a match, here: a field of another file of this partial class may not be set yet when these are.
        static readonly TimeSpan DropMatchTimeout = TimeSpan.FromMinutes(1);
        static readonly Regex TargetItem = new Regex(@"^\s*- target: \{fileID: (-?\d+), guid: ([0-9a-f]{32})", RegexOptions.Compiled, DropMatchTimeout);
        static readonly Regex ReferenceItem = new Regex(@"^\s*- \{fileID: (-?\d+), guid: ([0-9a-f]{32}),(?: type: \d+\})?\s*$", RegexOptions.Compiled, DropMatchTimeout);
        static readonly Regex AddedItem = new Regex(@"^\s*- targetCorrespondingSourceObject: \{fileID: (-?\d+), guid: ([0-9a-f]{32})", RegexOptions.Compiled, DropMatchTimeout);
        static readonly Regex AddedObject = new Regex(@"^\s*addedObject: \{fileID: (-?\d+)\}", RegexOptions.Compiled, DropMatchTimeout);
        static readonly Regex LocalItem = new Regex(@"^\s*- (?:component: )?\{fileID: (-?\d+)\}\s*$", RegexOptions.Compiled, DropMatchTimeout);
        static readonly Regex KeyOnly = new Regex(@"^(\s*)([A-Za-z_][A-Za-z0-9_]*):\s*$", RegexOptions.Compiled, DropMatchTimeout);
        // Serialized field names can include Unicode and compiler-generated <Property>k__BackingField names.
        const string ScalarKey = @"[^\s:'""{}\[\],#]+";
        // What stands before a reference that is a YAML value: an indent, a list's dash, a key. Text in a string has more.
        static readonly Regex ValuePrefix = new Regex(@"^\s*(?:- )?(?:" + ScalarKey + @": )?$", RegexOptions.Compiled, DropMatchTimeout);
        // A scalar that opens with a quote: its quote, after a list's dash or a key, one of them at least. A quote that begins
        // a line by itself is of a text without quotes that Unity wrapped there.
        static readonly Regex QuotedStart = new Regex(@"^\s*(?:- (?:" + ScalarKey + @": )?|" + ScalarKey + @": )(['""])", RegexOptions.Compiled, DropMatchTimeout);
        static readonly Regex BlockScalarStart = new Regex(@"^(\s*)(- )?(" + ScalarKey + @": )?[|>](?:[1-9][+-]?|[+-][1-9]?)?\s*(?:#.*)?$", RegexOptions.Compiled, DropMatchTimeout);
        static readonly Regex Corresponding = new Regex(@"^  m_CorrespondingSourceObject: \{fileID: (-?\d+), guid: ([0-9a-f]{32})", RegexOptions.Compiled, DropMatchTimeout);
        const int GameObjectClass = 1, TransformClass = 4, RectTransformClass = 224, SceneRootsClass = 1660057539;

        // The fields a document hangs on something by, and the one that says what it stands for.
        [Flags] enum OwnFields { None = 0, CorrespondingSourceObject = 1, GameObject = 2, Father = 4, PrefabInstance = 8, TransformParent = 16 }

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
            internal OwnFields read;

            // Whether it is the first of its name; noted as read.
            internal bool First(OwnFields field)
            {
                if ((read & field) != 0) return false;
                read |= field;
                return true;
            }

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
            => Drop(text, source, new Removal(removed), count, null, out gone);

        /// <summary>
        /// As above; <paramref name="objectsOf"/> answers, by an asset's GUID, the IDs of every object the asset holds (those
        /// of the prefabs nested in it as it names them): a nested instance deleted from the file takes them with it, under
        /// the IDs this file gives them, which have no document of their own here (a reference or override of one is
        /// dropped as of a removed object). Null: only the objects with a document leave. In a LODGroup the renderer that
        /// stands in for a removed one (<see cref="Removal.standIns"/>) takes its slot, and a level left with nothing of its
        /// own goes (<see cref="DropPass.Levels"/>).
        /// </summary>
        internal static string Drop(string text, string source, ICollection<long> removed, Dropped count,
            Func<string, ICollection<long>> objectsOf, out HashSet<long> gone)
            => Drop(text, source, new Removal(removed), count, objectsOf, out gone);

        internal static string Drop(string text, string source, Removal removal, Dropped count,
            Func<string, ICollection<long>> objectsOf, out HashSet<long> gone)
        {
            string after = Drop(text, source, removal, count, objectsOf, out Removal inner);
            gone = inner.ids;
            return after;
        }

        /// <summary>
        /// As above; <paramref name="inner"/> is what the file's own objects lose with it, for the files built on this one.
        /// <paramref name="setByNumber"/> answers whether one of those sets levels of the LODGroup of that ID by their number:
        /// its levels and slots keep their places then.
        /// </summary>
        internal static string Drop(string text, string source, Removal removal, Dropped count, Func<string, ICollection<long>> objectsOf,
            out Removal inner, Func<long, bool> setByNumber = null)
        {
            if (removal.ids.Count == 0 || text.IndexOf(source, StringComparison.Ordinal) < 0)
            {
                inner = new Removal(null);
                return text;
            }
            var lines = new TextLines(text);
            return Drop(lines, source, removal, count, objectsOf, setByNumber, out inner) ? lines.Text : text;
        }

        // As above, over a file's lines, which lose what is dropped; whether anything was.
        static bool Drop(TextLines text, string source, Removal removal, Dropped count, Func<string, ICollection<long>> objectsOf,
            Func<long, bool> setByNumber, out Removal inner)
        {
            var pass = new DropPass(text, source, removal, count) { objectsOf = objectsOf, setByNumber = setByNumber };
            pass.Instances();
            pass.Followed();
            pass.Subtrees();
            pass.Levels();
            pass.Clear();
            pass.EmptyLists();
            inner = pass.Inner;
            return pass.Close();
        }

        // One file's drop: its lines, the ones cut, the lists that lost entries, its documents, the IDs gone.
        sealed partial class DropPass
        {
            readonly TextLines text;
            readonly YamlLines lines;
            // How often a line was set before this pass.
            readonly int sets;
            readonly bool[] cut;
            readonly HashSet<int> emptied = new HashSet<int>();
            readonly List<Doc> docs;
            // Lines that continue a quoted or block scalar from above: text, never a reference or ownership field.
            readonly bool[] inString;
            readonly string source;
            readonly HashSet<long> removed;
            readonly Dictionary<long, long[]> standIns;
            readonly Dictionary<long, long> followedBy;
            readonly Dropped count;
            readonly HashSet<long> gone = new HashSet<long>();
            internal Func<string, ICollection<long>> objectsOf;

            internal DropPass(TextLines text, string source, Removal removal, Dropped count)
            {
                this.text = text;
                lines = text.lines;
                sets = lines.Sets;
                cut = new bool[lines.Count];
                inString = text.inString;
                docs = ReadDocs(text);
                this.source = source;
                removed = removal.ids;
                standIns = removal.standIns;
                followedBy = removal.followedBy;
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
                    foreach (var pair in standIns)
                        innerStandIns[(doc.id ^ pair.Key) & InstanceMask] = Array.ConvertAll(pair.Value, id => (doc.id ^ id) & InstanceMask);
                    foreach (var pair in followedBy) innerFollowedBy[(doc.id ^ pair.Key) & InstanceMask] = (doc.id ^ pair.Value) & InstanceMask;
                }
                // A scene names an instance's object by an ID of its own (not the instance's ^ the source's): the document
                // that stands for a removed object of the asset goes by what it says it stands for.
                foreach (var doc in docs)
                    if (doc.correspondingGuid == source && removed.Contains(doc.correspondingId)) gone.Add(doc.id);
                gone.Remove(0);
            }

            // The document the line is of; null before the first header.
            Doc DocOf(int line)
            {
                int from = 0, to = docs.Count;
                while (from < to)
                {
                    int middle = (from + to) / 2;
                    if (docs[middle].start <= line) from = middle + 1; else to = middle;
                }
                return from == 0 ? null : docs[from - 1];
            }

            void InstanceLine(int i, int end)
            {
                // Each kind of entry opens with a dash and names the object it is about in braces.
                if (!lines.HoldsBrace(i) || !lines.At(i).Has(lines.At(i).First, "- ")) return;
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

            bool InstanceOf(Doc doc) => NestedSource(text, doc) == source;

            // A deleted instance's objects that have no document here: every object of its asset, under this file's IDs.
            void ImplicitObjects(Doc doc)
            {
                if (objectsOf == null || doc.type != PrefabInstanceClass) return;
                string of = NestedSource(text, doc);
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
                Func<long, bool> left = gone.Contains, leftSource = removed.Contains;
                for (int i = 0; i < lines.Count; i++)
                {
                    if (cut[i] || inString[i] || !lines.HoldsBrace(i) || !MayName(lines, i, source, left, leftSource)
                        || SaysWhatFollowed(i)) continue;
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
                var doc = DocOf(i);
                string key = ListKey(i, out int keyIndent);
                if (doc == null || key == null || keyIndent != 2) return false;
                return (key == "m_Component" && doc.type == GameObjectClass)
                    || (key == "m_Children" && doc.IsTransform)
                    || (key == "m_Roots" && doc.type == SceneRootsClass);
            }

            void ClearLine(int i)
            {
                int cleared = 0;
                string after = Local.Replace(lines[i], m =>
                    IsValue(m) && long.TryParse(m.Groups[1].Value, out long id) && id != 0 && gone.Contains(id) ? Cleared(ref cleared) : m.Value);
                after = EachReference(lines, i, after, source, (m, id) => removed.Contains(id) ? ClearedReference(i, m, ref cleared) : m.Value);
                if (cleared == 0) return;
                lines[i] = after;
                count.cleared += cleared;
            }

            // A reference broken over two lines leaves with the rest of it on the next one; the line's own end stays.
            string ClearedReference(int i, Match m, ref int cleared)
            {
                if (m.Value.EndsWith("}", StringComparison.Ordinal)) return Cleared(ref cleared);
                if (i + 1 >= lines.Count || !(Continued.IsMatch(lines[i + 1]) || AssetBelow.IsMatch(lines[i + 1]))) return m.Value;
                cut[i + 1] = true;
                return Cleared(ref cleared) + (m.Value.EndsWith("\r", StringComparison.Ordinal) ? "\r" : "");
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
                var following = lines.Trimmed(next);
                int at = following.Indent;
                return at > indent || (at == indent && IsEntry(following, at));
            }

            // The lines cut leave the text; whether anything changed.
            internal bool Close()
            {
                bool set = lines.Sets != sets;
                return text.Remove(cut) || set;
            }

            // The key of the list whose entry starts at line i: the nearest line above at the entry's indent that is no entry.
            string ListKey(int i, out int indent)
            {
                indent = lines.At(i).Indent;
                for (int k = i - 1; k >= 0; k--)
                {
                    if (cut[k]) continue;
                    var line = lines.Trimmed(k);
                    int at = line.Indent;
                    if (at < indent) return null;
                    if (at > indent || IsEntry(line, at)) continue;
                    var m = KeyOnly.Match(line.ToString());
                    return m.Success ? m.Groups[2].Value : null;
                }
                return null;
            }

            // Cuts the list entry starting at line i (its "- " line and the lines indented deeper), up to limit; notes the
            // list's key so that an emptied list is written as []. Answers the line after the entry.
            int CutItem(int i, int limit)
            {
                int indent = lines.At(i).Indent;
                int end = i + 1;
                while (end < limit && !EndsEntry(lines.Trimmed(end), indent)) end++;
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
                    var line = lines.Trimmed(k);
                    int at = line.Indent;
                    if (at > indent || (at == indent && IsEntry(line, at))) continue;
                    return at == indent ? k : -1;
                }
                return -1;
            }
        }

        // Lines that carry on a scalar opened above. A quoted string ends at its closing quote; a literal/folded block
        // ends at the next nonempty line outside its indentation. Neither contains YAML references or owner fields. Unity
        // indents what carries on a scalar, so a document's header always ends the one above it.
        static bool[] StringLines(YamlLines lines)
        {
            var inString = new bool[lines.Count];
            char open = '\0';
            int blockIndent = -1;
            for (int i = 0; i < lines.Count; i++)
            {
                if ((open != '\0' || blockIndent >= 0) && lines.At(i).Has(0, HeaderStart)) (open, blockIndent) = ('\0', -1);
                if (blockIndent >= 0)
                {
                    var line = lines.Trimmed(i);
                    if (line.IsBlank || line.Indent > blockIndent)
                    {
                        inString[i] = true;
                        continue;
                    }
                }
                blockIndent = -1;
                inString[i] = open != '\0';
                // Only a quote opens or closes a quoted string, only a bar or an angle bracket a block.
                if (lines.HoldsQuote(i)) open = OpenAfter(lines[i].TrimEnd('\r'), open);
                if (!inString[i] && open == '\0' && lines.HoldsBlock(i)) blockIndent = BlockIndent(lines[i].TrimEnd('\r'));
            }
            return inString;
        }

        // How far in the block scalar that the line opens has its key, or -1 when it opens none.
        static int BlockIndent(string line)
        {
            var block = BlockScalarStart.Match(line);
            if (!block.Success) return -1;
            return block.Groups[1].Value.Length + (block.Groups[2].Success && block.Groups[3].Success ? 2 : 0);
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
        static string NestedSource(TextLines text, Doc doc)
        {
            var lines = text.lines;
            for (int i = doc.start + 1; i < doc.end; i++)
            {
                if (text.inString[i] || !lines.HoldsBrace(i) || !lines.At(i).Has(0, SourcePrefabField)) continue;
                var m = SourcePrefab.Match(lines[i]);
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

        static bool EndsEntry(Line line, int indent) => line.Length > 0 && line.Indent <= indent;

        static bool IsEntry(Line line, int at) => line.Has(at, "- ");

        static string Cleared(ref int cleared)
        {
            cleared++;
            return "{fileID: 0}";
        }

        static bool Names(Match match, string source, ICollection<long> removed)
            => match.Groups[2].Value == source && long.TryParse(match.Groups[1].Value, out long id) && removed.Contains(id);

        static List<Doc> ReadDocs(TextLines text)
        {
            var lines = text.lines;
            var docs = new List<Doc>();
            Doc doc = null;
            bool inModification = false;
            for (int i = 0; i < lines.Count; i++)
            {
                if (text.inString[i]) continue;
                var line = lines.At(i);
                if (!HeaderAt(line, out int type, out long id))
                {
                    // Only an instance keeps what it hangs on in a group of its own fields.
                    if (doc != null && doc.type == PrefabInstanceClass && line.Indent <= 2 && !line.IsBlank) inModification = IsModification(line);
                    if (doc != null && lines.HoldsBrace(i)) ReadOwner(doc, line, inModification);
                    continue;
                }
                if (doc != null) doc.end = i;
                doc = new Doc { start = i, end = lines.Count, type = type, id = id };
                docs.Add(doc);
                inModification = false;
            }
            return docs;
        }

        const string CorrespondingField = "  m_CorrespondingSourceObject: {", ModificationField = "  m_Modification:";

        // The line that opens an instance's m_Modification, with nothing after its key.
        static bool IsModification(Line line) => line.Has(0, ModificationField) && KeyOnly.IsMatch(line.ToString());

        // What a document hangs on, from one of its lines: only its own fields (two spaces in), not a nested mapping's of
        // the same name; an instance's parent is in its m_Modification.
        static void ReadOwner(Doc doc, Line line, bool inModification)
        {
            int indent = line.Indent;
            if ((indent != 2 && indent != 4) || !line.Has(indent, "m_")) return;
            if (line.Has(0, CorrespondingField))
            {
                ReadCorresponding(doc, line.ToString());
                return;
            }
            var field = OwnerField(line, indent, out long id);
            if (field == OwnFields.None) return;
            if (field == OwnFields.TransformParent)
            {
                if (doc.type == PrefabInstanceClass && indent == 4 && inModification && doc.First(field)) doc.transformParent = id;
                return;
            }
            // The object's own field: two spaces in, the first of its name (a script's field of that name comes later).
            if (indent == 2 && doc.First(field)) SetOwner(doc, field, id);
        }

        static void SetOwner(Doc doc, OwnFields field, long id)
        {
            if (field == OwnFields.GameObject && doc.type != GameObjectClass) doc.gameObject = id;
            else if (field == OwnFields.Father && doc.IsTransform) doc.father = id;
            else if (field == OwnFields.PrefabInstance) doc.prefabInstance = id;
        }

        static void ReadCorresponding(Doc doc, string line)
        {
            var corresponding = Corresponding.Match(line);
            if (!corresponding.Success || !doc.First(OwnFields.CorrespondingSourceObject)
                || !long.TryParse(corresponding.Groups[1].Value, out long source)) return;
            doc.correspondingId = source;
            doc.correspondingGuid = corresponding.Groups[2].Value;
        }

        // The field at a place of the line that names an object of this file ("m_Father: {fileID: 5}"), and the object's ID.
        static OwnFields OwnerField(Line line, int at, out long id)
        {
            id = 0;
            foreach (var (name, field) in OwnerFields)
            {
                if (!line.Has(at, name)) continue;
                int number = at + name.Length + FileIdStart.Length;
                return line.Has(at + name.Length, FileIdStart) && line.Number(number, out id, out int end) && line.Has(end, "}") ? field : OwnFields.None;
            }
            return OwnFields.None;
        }

        static readonly (string name, OwnFields field)[] OwnerFields =
        {
            ("m_GameObject: ", OwnFields.GameObject), ("m_Father: ", OwnFields.Father),
            ("m_PrefabInstance: ", OwnFields.PrefabInstance), ("m_TransformParent: ", OwnFields.TransformParent),
        };
    }
}
