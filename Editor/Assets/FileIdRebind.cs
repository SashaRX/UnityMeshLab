// FileIdRebind.cs — moves the project's references to an asset's objects from their old local
// file IDs to new ones, in the text (YAML) files under Assets/: what a model's rename needs, since
// Unity numbers a model's objects by their place in its hierarchy. A prefab or scene that holds an
// instance of the asset names the instance's objects by IDs made from the instance's own ID and the
// source object's, so those move too, and the files that reference that prefab's objects after them.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using UnityEditor;

namespace SashaRX.MeshLab
{
    internal static partial class FileIdRebind
    {
        // An object inside a prefab instance: (instance ID ^ source object ID) without the sign bit.
        const long InstanceMask = 0x7FFFFFFFFFFFFFFF;
        const int PrefabInstanceClass = 1001;
        // A scene of hundreds of megabytes is read in seconds; a match that runs this long is a fault.
        static readonly TimeSpan Timeout = TimeSpan.FromMinutes(1);

        // A reference into another file, on one line. Unity breaks it before "type" where the line passes 80 columns, as a
        // model object's long ID makes it (unless the project keeps inline mappings on one line): then up to the line's end.
        static readonly Regex Referenced = new Regex(@"\{fileID: (-?\d+), guid: ([0-9a-f]{32}),(?: type: \d+\}|\s*$)", RegexOptions.Compiled, Timeout);
        // The line such a reference goes on in.
        static readonly Regex Continued = new Regex(@"^\s+type: \d+\}\s*$", RegexOptions.Compiled, Timeout);
        // The same reference behind a key so long that the break comes before "guid" already, and the line it goes on in.
        static readonly Regex Opened = new Regex(@"\{fileID: (-?\d+),\s*$", RegexOptions.Compiled, Timeout);
        static readonly Regex AssetBelow = new Regex(@"^\s+guid: ([0-9a-f]{32}), type: \d+\}\s*$", RegexOptions.Compiled, Timeout);
        static readonly Regex Local = new Regex(@"\{fileID: (-?\d+)\}", RegexOptions.Compiled, Timeout);
        static readonly Regex Header = new Regex(@"^--- !u!(\d+) &(-?\d+)", RegexOptions.Compiled | RegexOptions.Multiline, Timeout);
        const string SourcePrefabField = "  m_SourcePrefab: {";
        static readonly Regex SourcePrefab = new Regex(@"^  m_SourcePrefab: \{fileID: -?\d+, guid: ([0-9a-f]{32}),", RegexOptions.Compiled, Timeout);

        static readonly string[] TextExtensions = { ".prefab", ".unity", ".asset", ".mat", ".controller", ".overrideController", ".playable", ".anim", ".preset" };

        static bool IsPrefab(string file) => file.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase);

        /// <summary>Whether the project writes its assets as text, which the rebind reads and writes.</summary>
        internal static bool ProjectIsText => EditorSettings.serializationMode == SerializationMode.ForceText;

        /// <summary>
        /// Rewrites, in the text assets under Assets/, every reference to an object of the asset
        /// <paramref name="guid"/> whose ID <paramref name="moved"/> holds, and the IDs an instance of it
        /// gives those objects in a prefab or scene, following prefabs built on such a prefab. Answers
        /// the project paths of the files written; each is written once, whole or not at all. A file that could not be
        /// written goes to <paramref name="failed"/> with the reason, and the others are still written. First, with the
        /// files' old IDs: what the files set on the objects <paramref name="dropped"/> (which left the asset) taken out
        /// of them by <see cref="Drop"/>, through the prefabs built on an instance of it; <paramref name="droppedWords"/>
        /// takes a line per file of what it lost.
        /// </summary>
        internal static List<string> Apply(string guid, IReadOnlyDictionary<long, long> moved, List<string> failed,
            Removal dropped, List<string> droppedWords)
            => Apply(guid, moved, failed, dropped, droppedWords, null, null);

        /// <summary>
        /// As above, leaving the files in <paramref name="skip"/> as they are (a loaded scene whose file must not be
        /// reloaded over its unsaved changes); those that would have changed go to <paramref name="skipped"/>.
        /// </summary>
        internal static List<string> Apply(string guid, IReadOnlyDictionary<long, long> moved, List<string> failed,
            Removal dropped, List<string> droppedWords, ICollection<string> skip, List<string> skipped)
        {
            bool dropping = dropped != null && dropped.ids.Count > 0;
            bool moving = moved != null && moved.Count > 0;
            if (string.IsNullOrEmpty(guid) || !(moving || dropping)) return new List<string>();
            // The project as read before the change, brought up to date: only the files changed since are read again.
            var read = FilesNow(guid);
            var known = dropping ? KnownBefore(guid, dropped.ids, moved) : null;
            var passes = new Passes(read, g => ObjectIdsOf(g, known), read.ahead, CancellationToken.None);
            read.ahead = null;
            passes.Make(guid, dropped, moved);
            var texts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var changed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (file, text) in passes.Changed)
            {
                if (skip != null && skip.Contains(file))
                {
                    skipped?.Add(file);
                    continue;
                }
                changed.Add(file);
                texts[file] = text;
            }
            return WriteChanged(changed, texts, failed, passes.lost, droppedWords);
        }

        // The objects of the assets a drop asks about, beginning with the edited one's. It is imported already, while an
        // instance of it saved in the files names its objects by the old IDs: its objects now, the moved ones as they were
        // and the removed ones.
        static Dictionary<string, HashSet<long>> KnownBefore(string guid, ICollection<long> dropped, IReadOnlyDictionary<long, long> moved)
        {
            var known = new Dictionary<string, HashSet<long>>(StringComparer.Ordinal);
            var before = ObjectIdsOf(guid, known);
            if (moved != null) before.UnionWith(moved.Keys);
            before.UnionWith(dropped);
            return known;
        }

        // What each file lost, said only of the files written; one left as it was still refers to the removed objects.
        static void DropWords(Dictionary<string, Dropped> lost, List<string> written, List<string> words)
        {
            var done = new HashSet<string>(written, StringComparer.OrdinalIgnoreCase);
            foreach (var pair in lost.Where(p => p.Value.Any).OrderBy(p => p.Key, StringComparer.Ordinal))
                words.Add(done.Contains(pair.Key)
                    ? $"'{pair.Key}' lost what it set on the removed nodes: {pair.Value.Words()}"
                    : $"'{pair.Key}' was not written: cleanup was not applied; references and overrides of the removed objects remain");
        }

        // Keep the write and its report together: planned losses are not evidence that a file was changed.
        internal static List<string> WriteChanged(HashSet<string> changed, Dictionary<string, string> texts, List<string> failed,
            Dictionary<string, Dropped> lost, List<string> droppedWords)
        {
            var written = new List<string>();
            foreach (string file in changed.OrderBy(f => f, StringComparer.Ordinal))
            {
                // One file that cannot be written (locked, read-only) leaves it as it was; the rest still follow.
                // The file as it was goes to the write's backup first (Undo cannot bring a rewritten file back).
                FileBackup.Keep(file);
                try { WholeFile.WriteAllText(file, texts[file]); written.Add(file); }
                catch (Exception ex) when (failed != null && (ex is IOException || ex is UnauthorizedAccessException))
                {
                    failed.Add($"'{file}' could not be written ({ex.Message}); its reference changes were not applied");
                }
            }
            if (written.Count > 0) ReferenceIndex.Saved();
            if (lost != null && droppedWords != null) DropWords(lost, written, droppedWords);
            return written;
        }

        // Every object the asset with GUID guid holds, by the IDs it names them by: a prefab's documents and, through each
        // instance in it, the objects of the asset nested there (which have no document of their own unless overridden); a
        // model's (or a binary asset's) objects as Unity numbers them. What an instance of it deleted from a file takes
        // along. Read once per asset; main thread (Unity is asked for the path and a model's objects).
        static HashSet<long> ObjectIdsOf(string guid, Dictionary<string, HashSet<long>> known)
        {
            if (known.TryGetValue(guid, out var ids)) return ids;
            // Set before the walk: a prefab never holds itself, and a broken project's loop ends here.
            known[guid] = ids = new HashSet<long>();
            string path = AssetDatabase.GUIDToAssetPath(guid);
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return ids;
            // From disk: the files are written only after every drop, so this is the text the instances' IDs were made of.
            string text = IsPrefab(path) ? File.ReadAllText(path) : null;
            if (text != null && IsText(text))
            {
                var lines = new TextLines(text);
                foreach (var doc in ReadDocs(lines))
                {
                    ids.Add(doc.id);
                    if (doc.type != PrefabInstanceClass) continue;
                    string nested = NestedSource(lines, doc);
                    if (nested == null) continue;
                    foreach (long id in ObjectIdsOf(nested, known)) ids.Add((doc.id ^ id) & InstanceMask);
                }
            }
            else
            {
                foreach (var obj in AssetDatabase.LoadAllAssetsAtPath(path))
                    if (obj != null && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(obj, out string _, out long local)) ids.Add(local);
            }
            ids.Remove(0);
            return ids;
        }

        static bool IsText(string text) => text.StartsWith("%YAML", StringComparison.Ordinal);

        /// <summary>
        /// The scenes, prefabs and assets under Assets/ saved as binary that use the model at
        /// <paramref name="modelPath"/> (directly or through a prefab): the rebind cannot rewrite them.
        /// </summary>
        internal static List<string> BinaryDependents(string modelPath)
        {
            var read = FilesOf(AssetDatabase.AssetPathToGUID(modelPath));
            // The index knows the binary users; only a binary file it has not read the dependencies of (none after
            // ReadBinaryNames) is asked about by itself.
            var found = read.BinaryUsers.ToList();
            foreach (string file in read.BinaryUnread)
                if (AssetDatabase.GetDependencies(file, true).Contains(modelPath, StringComparer.OrdinalIgnoreCase)) found.Add(file);
            found.Sort(StringComparer.Ordinal);
            return found.Distinct(StringComparer.Ordinal).ToList();
        }

        /// <summary>
        /// Whether Unity makes <paramref name="file"/> again itself and always saves it as binary: a scene's baked lighting
        /// (LightingData.asset), which a light bake writes anew. Its references to a model do not hold a rename back.
        /// </summary>
        internal static bool RemadeByUnity(string file)
            => AssetDatabase.GetMainAssetTypeAtPath(file) == typeof(LightingDataAsset);

        static bool StartsAsText(string file)
        {
            // A UTF-8 byte order mark before the header is text too (ReadAllText drops it).
            var head = new byte[8];
            int count;
            using (var stream = File.OpenRead(file))
                count = stream.Read(head, 0, head.Length);
            int at = count >= 3 && head[0] == 0xEF && head[1] == 0xBB && head[2] == 0xBF ? 3 : 0;
            if (count - at < 5) return true;
            return System.Text.Encoding.ASCII.GetString(head, at, 5) == "%YAML";
        }

        /// <summary>
        /// <paramref name="text"/> with the references to <paramref name="source"/>'s moved objects
        /// rewritten; <paramref name="inner"/> takes the IDs that moved inside this file (objects of an
        /// instance of <paramref name="source"/>), already rewritten here.
        /// </summary>
        internal static string Rewrite(string text, string source, IReadOnlyDictionary<long, long> moved, out Dictionary<long, long> inner)
        {
            var lines = new TextLines(text);
            inner = Rebind(lines, source, moved, out bool changed);
            return changed ? lines.Text : text;
        }

        // As Rewrite, over a file's lines, which take the new IDs; answers what moved inside the file.
        static Dictionary<long, long> Rebind(TextLines text, string source, IReadOnlyDictionary<long, long> moved, out bool changed)
        {
            var lines = text.lines;
            var inner = InstanceIds(text, source, moved);
            Func<long, bool> movedHere = inner.ContainsKey, movedThere = moved.ContainsKey;
            changed = false;
            for (int i = 0; i < lines.Count; i++)
            {
                // The drop and the subsequent rebind must agree about strings: a kept override's text is never an ID.
                if (text.inString[i]) continue;
                bool header = inner.Count > 0 && HeaderAt(lines.At(i), out _, out long own) && inner.ContainsKey(own);
                if (!header && !(lines.HoldsBrace(i) && MayName(lines, i, source, movedHere, movedThere))) continue;
                string had = lines[i], line = header
                    ? Header.Replace(had, m =>
                        long.TryParse(m.Groups[2].Value, out long id) && inner.TryGetValue(id, out long now) ? $"--- !u!{m.Groups[1].Value} &{now}" : m.Value)
                    : Local.Replace(EachReference(lines, i, had, source, (m, id) => moved.TryGetValue(id, out long now) ? WithId(m, now) : m.Value), m =>
                        IsValue(m) && long.TryParse(m.Groups[1].Value, out long id) && inner.TryGetValue(id, out long now) ? $"{{fileID: {now}}}" : m.Value);
                if (string.Equals(line, had, StringComparison.Ordinal)) continue;
                lines[i] = line;
                changed = true;
            }
            return inner;
        }

        // Line i (as it stands by now in `line`) with each reference to an object of the source as `becomes` makes it.
        static string EachReference(YamlLines lines, int i, string line, string source, Func<Match, long, string> becomes)
        {
            bool below = GoesOn(lines.At(i)) && i + 1 < lines.Count && AssetBelow.Match(lines[i + 1]).Groups[1].Value == source;
            if (!below && line.IndexOf(source, StringComparison.Ordinal) < 0) return line;
            return (below ? Opened : Referenced).Replace(line, m =>
                IsValue(m) && (below || m.Groups[2].Value == source) && long.TryParse(m.Groups[1].Value, out long id) ? becomes(m, id) : m.Value);
        }

        // The matched reference with another ID, broken over two lines where it was.
        static string WithId(Match m, long id)
        {
            var had = m.Groups[1];
            int at = had.Index - m.Index;
            return m.Value.Substring(0, at) + id.ToString(CultureInfo.InvariantCulture) + m.Value.Substring(at + had.Length);
        }

        // The IDs this file gives the moved objects of each instance of source it holds, old to new.
        static Dictionary<long, long> InstanceIds(TextLines text, string source, IReadOnlyDictionary<long, long> moved)
        {
            var inner = new Dictionary<long, long>();
            foreach (var (instance, of) in InstancesIn(text))
            {
                if (of != source) continue;
                foreach (var pair in moved)
                    inner[(instance ^ pair.Key) & InstanceMask] = (instance ^ pair.Value) & InstanceMask;
            }
            return inner;
        }

        // The prefab instances of a file: each one's own ID and the GUID of the asset it is an instance of.
        static IEnumerable<(long id, string source)> InstancesIn(TextLines text)
        {
            var lines = text.lines;
            long instance = 0;
            bool open = false;
            for (int i = 0; i < lines.Count; i++)
            {
                if (text.inString[i]) continue;
                if (HeaderAt(lines.At(i), out int type, out long id))
                {
                    open = type == PrefabInstanceClass;
                    instance = id;
                    continue;
                }
                if (!open || !lines.HoldsBrace(i) || !lines.At(i).Has(0, SourcePrefabField)) continue;
                var asset = SourcePrefab.Match(lines[i]);
                if (!asset.Success) continue;
                yield return (instance, asset.Groups[1].Value);
                open = false;
            }
        }

        // Unity may break the line before "type", here and in the patterns below.
        static readonly Regex PlacementOverride = new Regex(
            @"target: \{fileID: (-?\d+), guid: ([0-9a-f]{32}),\s+type: \d+\}\s*\r?\n\s*propertyPath: m_Local(Position|Rotation|Scale)\b",
            RegexOptions.Compiled, Timeout);

        /// <summary>
        /// The text assets under Assets/ that override the local position, rotation or scale of one of
        /// <paramref name="ids"/> (objects of the asset <paramref name="guid"/>) on an instance of it,
        /// directly or through a prefab built on such an instance.
        /// </summary>
        internal static List<string> PlacementOverrides(string guid, IEnumerable<long> ids) => Using(guid, ids, Naming.Placement);

        /// <summary>
        /// The text assets under Assets/ that name one of <paramref name="ids"/> (objects of the asset
        /// <paramref name="guid"/>): override it, refer to it or add to it, directly or through a prefab
        /// built on an instance of it.
        /// </summary>
        internal static List<string> References(string guid, IEnumerable<long> ids) => Using(guid, ids, Naming.Reference);

        /// <summary>
        /// As <see cref="References(string, IEnumerable{long})"/>, for each of <paramref name="sets"/> by itself, in one pass
        /// over the files: the answer at a set's place is what asking for that set alone gives.
        /// </summary>
        internal static List<string>[] References(string guid, IReadOnlyList<IEnumerable<long>> sets) => Using(guid, sets, Naming.Reference);

        // The value an override sets on a property of an object: the text before it, the object, its asset, the value.
        static Regex OverrideOf(string property) => new Regex(
            @"(target: \{fileID: (-?\d+), guid: ([0-9a-f]{32}),\s+type: \d+\}\s*\r?\n\s*propertyPath: (?:" + property + @")\s*\r?\n\s*value: )([^\r\n]*)",
            RegexOptions.Compiled, Timeout);

        static readonly Regex ScaleValue = OverrideOf(@"m_LocalScale\.[xyz]");
        static readonly Regex LodGroupValue = OverrideOf(@"m_Size|m_LocalReferencePoint\.[xyz]");

        // A change of the numbers that overrides set on some objects: of which property, what each number becomes, and how a
        // warning names it and says what is left to do by hand.
        sealed class ValueChange
        {
            internal Regex property;
            internal Func<float, float> becomes;
            internal string what, byHand;

            internal static ValueChange DividedScale(float factor) => new ValueChange
            {
                property = ScaleValue, becomes = v => v / factor, what = "the model's scale",
                byHand = "divide the model's scale set there by the factor baked by hand",
            };

            internal static ValueChange GrownLodGroup(float factor) => new ValueChange
            {
                property = LodGroupValue, becomes = v => v * factor, what = "the size of the model's LODGroup",
                byHand = "Recalculate Bounds of the model's LODGroup there by hand",
            };
        }

        /// <summary>
        /// <paramref name="text"/> with every override of the local scale of one of <paramref name="ids"/> (objects of the
        /// asset <paramref name="guid"/>) divided by <paramref name="factor"/>; <paramref name="unread"/> takes a value that
        /// is no number, left as it is.
        /// </summary>
        internal static string DivideScaleValues(string text, string guid, ICollection<long> ids, float factor, List<string> unread)
            => ChangeValues(text, guid, ids, ValueChange.DividedScale(factor), unread);

        /// <summary>
        /// As <see cref="DivideScaleValues"/>, for the size and the reference point of LODGroups, multiplied by the factor.
        /// </summary>
        internal static string GrowLodGroupValues(string text, string guid, ICollection<long> ids, float factor, List<string> unread)
            => ChangeValues(text, guid, ids, ValueChange.GrownLodGroup(factor), unread);

        static string ChangeValues(string text, string guid, ICollection<long> ids, ValueChange change, List<string> unread)
        {
            // The lines, once an override of these objects is met; the matches come in the order of the text.
            TextLines lines = null;
            int line = 0, at = 0;
            return change.property.Replace(text, m =>
            {
                if (m.Groups[3].Value != guid || !long.TryParse(m.Groups[2].Value, out long id) || !ids.Contains(id)) return m.Value;
                lines ??= new TextLines(text);
                for (int next = text.IndexOf('\n', at, m.Index - at); next >= 0; next = text.IndexOf('\n', at, m.Index - at))
                {
                    line++;
                    at = next + 1;
                }
                // Text that reads like an override, inside a string.
                if (lines.inString[line]) return m.Value;
                string value = m.Groups[4].Value.Trim();
                if (!float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out float number))
                {
                    unread?.Add(value);
                    return m.Value;
                }
                return m.Groups[1].Value + FloatText(change.becomes(number));
            });
        }

        // A float as Unity writes it: the shortest text that reads back to the same bits.
        static string FloatText(float value)
        {
            string text = value.ToString("R", CultureInfo.InvariantCulture);
            return float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out float back)
                && BitConverter.SingleToInt32Bits(back) == BitConverter.SingleToInt32Bits(value)
                ? text : value.ToString("G9", CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Divides by <paramref name="factor"/> every override of the local scale of one of <paramref name="ids"/> (objects
        /// of the asset <paramref name="guid"/>) in the text assets under Assets/, on an instance of it or through a prefab
        /// built on one, but in the files of <paramref name="skip"/> (whose instances are still followed). What a model's Bake Scale
        /// needs: the model grew by the factor, so every scale set on it again shrinks by it. Answers the files written,
        /// each whole or not at all; a file that could not be written goes to <paramref name="failed"/>, the rest still are.
        /// </summary>
        internal static List<string> DivideScaleOverrides(string guid, IEnumerable<long> ids, float factor, ICollection<string> skip, List<string> failed)
            => factor > 0 ? ChangeOverrides(guid, ids, ValueChange.DividedScale(factor), skip, failed) : new List<string>();

        /// <summary>
        /// As <see cref="DivideScaleOverrides"/>, for the size and the reference point set again on the LODGroups
        /// <paramref name="ids"/> of the asset, multiplied by the factor: they are lengths in the model's own space, which grew.
        /// </summary>
        internal static List<string> GrowLodGroupOverrides(string guid, IEnumerable<long> ids, float factor, ICollection<string> skip, List<string> failed)
            => factor > 0 ? ChangeOverrides(guid, ids, ValueChange.GrownLodGroup(factor), skip, failed) : new List<string>();

        static List<string> ChangeOverrides(string guid, IEnumerable<long> ids, ValueChange change, ICollection<string> skip, List<string> failed)
        {
            var written = new List<string>();
            if (string.IsNullOrEmpty(guid)) return written;
            // The project as read before the change, brought up to date: the holder was saved since.
            var read = FilesNow(guid);
            var files = read.Users;
            var texts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var changed = new SortedSet<string>(StringComparer.Ordinal);
            var unread = new List<string>();
            var pending = new Queue<(string guid, HashSet<long> ids)>();
            pending.Enqueue((guid, new HashSet<long>(ids)));
            var visited = new Dictionary<string, HashSet<long>>(StringComparer.Ordinal);
            while (pending.Count > 0)
            {
                var (source, watched) = pending.Dequeue();
                if (!visited.TryGetValue(source, out var seen)) visited[source] = seen = new HashSet<long>();
                watched.ExceptWith(seen);
                if (watched.Count == 0) continue;
                seen.UnionWith(watched);
                foreach (string file in files)
                {
                    if (!read.Names(file, source)) continue;
                    if (!texts.TryGetValue(file, out string text)) text = read.Text(file);
                    if (skip == null || !skip.Contains(file))
                    {
                        int before = unread.Count;
                        string after = ChangeValues(text, source, watched, change, unread);
                        if (unread.Count > before) failed?.Add($"'{file}' sets {change.what} to '{unread[before]}', which is no number: left as it is");
                        if (after != text) { text = after; changed.Add(file); }
                    }
                    texts[file] = text;
                    if (BuiltOn(read, file, source, watched) is (string prefab, HashSet<long> inner)) pending.Enqueue((prefab, inner));
                }
            }
            foreach (string file in changed)
            {
                // The file as it was goes to the write's backup first (Undo cannot bring a rewritten file back).
                FileBackup.Keep(file);
                try { WholeFile.WriteAllText(file, texts[file]); written.Add(file); }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    failed?.Add($"'{file}' could not be written ({ex.Message}): {change.byHand}");
                }
            }
            if (written.Count > 0) ReferenceIndex.Saved();
            return written;
        }

        static readonly Regex Added = new Regex(
            @"targetCorrespondingSourceObject: \{fileID: (-?\d+), guid: ([0-9a-f]{32})",
            RegexOptions.Compiled, Timeout);

        /// <summary>
        /// The text assets under Assets/ that add to one of <paramref name="ids"/> (objects of the asset
        /// <paramref name="guid"/>) on an instance of it, directly or through a prefab built on one.
        /// </summary>
        internal static List<string> AddedTo(string guid, IEnumerable<long> ids) => Using(guid, ids, Naming.Added);

        // As a PrefabInstance lists what it adds (m_AddedGameObjects, m_AddedComponents): the object of the asset it is added to,
        // and the file's own object that is added.
        static readonly Regex Addition = new Regex(
            @"targetCorrespondingSourceObject: \{fileID: (-?\d+), guid: ([0-9a-f]{32}),\s+type: \d+\}\s+(?:insertIndex: -?\d+\s+)?addedObject: \{fileID: (-?\d+)\}",
            RegexOptions.Compiled, Timeout);

        const int BoxColliderClass = 65, SphereColliderClass = 135, CapsuleColliderClass = 136, LodGroupClass = 205;

        static readonly HashSet<int> StandByAPoint = new HashSet<int>
            { TransformClass, RectTransformClass, BoxColliderClass, SphereColliderClass, CapsuleColliderClass, LodGroupClass };

        // Every addition of the text that stands by a point of its own, by the asset and the object it is added to. One whose
        // object the file does not hold counts: it cannot be told apart.
        static IEnumerable<(string guid, long id)> AddedAtPointIn(string text)
        {
            Dictionary<long, int> classes = null;
            foreach (Match m in Addition.Matches(text))
            {
                if (!long.TryParse(m.Groups[1].Value, out long id) || !long.TryParse(m.Groups[3].Value, out long added)) continue;
                if (classes == null)
                {
                    classes = new Dictionary<long, int>();
                    foreach (Match header in Header.Matches(text))
                        if (int.TryParse(header.Groups[1].Value, out int type) && long.TryParse(header.Groups[2].Value, out long own)) classes[own] = type;
                }
                if (!classes.TryGetValue(added, out int kind) || StandByAPoint.Contains(kind)) yield return (m.Groups[2].Value, id);
            }
        }

        /// <summary>
        /// As <see cref="AddedTo"/>, for what stands by a point of its own: a child object, a box, sphere or capsule collider,
        /// a LODGroup. A script or a MeshCollider follows the mesh wherever its points go.
        /// </summary>
        internal static List<string> AddedAtPoint(string guid, IEnumerable<long> ids) => Using(guid, ids, Naming.AddedAtPoint);

        /// <summary>
        /// The scenes and prefabs under Assets/ saved as text that use the asset <paramref name="guid"/> themselves, not
        /// through another asset. Touches no Unity object (a worker's check of a staged change).
        /// </summary>
        internal static List<string> DirectUsers(string guid)
        {
            // A file uses the asset itself when it names its GUID.
            var read = FilesOf(guid);
            return read.Users.Where(f => (IsPrefab(f) || f.EndsWith(".unity", StringComparison.OrdinalIgnoreCase))
                    && read.Text(f).IndexOf(guid, StringComparison.Ordinal) >= 0)
                .ToList();
        }

        /// <summary>How a file names an asset's objects, as <see cref="Using"/> looks for them.</summary>
        internal enum Naming { Reference, Placement, Added, AddedAtPoint }

        internal const int Namings = (int)Naming.AddedAtPoint + 1;

        /// <summary>The IDs every asset's objects are named by in <paramref name="text"/>, by the asset's GUID, in one pass
        /// over it.</summary>
        internal static Dictionary<string, long[]> AllIdsIn(Naming naming, string text)
        {
            var all = new Dictionary<string, List<long>>(StringComparer.Ordinal);
            void Add(string guid, long id)
            {
                if (!all.TryGetValue(guid, out var ids))
                {
                    ids = new List<long>();
                    all.Add(guid, ids);
                }
                ids.Add(id);
            }
            if (naming == Naming.Reference)
            {
                const string prefix = "fileID: ", needle = "guid: ";
                int at = 0;
                while ((at = text.IndexOf(needle, at, StringComparison.Ordinal)) >= 0)
                {
                    int found = at, after = at + needle.Length;
                    at = after;
                    // The ID ends at the comma before it, on the same line or, behind a long key, on the one above.
                    int end = found - 1;
                    while (end >= 0 && (text[end] == ' ' || text[end] == '\n' || text[end] == '\r')) end--;
                    if (end < 0 || end == found - 1 || text[end] != ',' || after + 32 > text.Length || !IsGuid(text, after)) continue;
                    int start = end;
                    while (start > 0 && text[start - 1] >= '0' && text[start - 1] <= '9') start--;
                    if (start >= end) continue;
                    if (start > 0 && text[start - 1] == '-') start--;
                    int before = start - prefix.Length;
                    if (before >= 0 && string.CompareOrdinal(text, before, prefix, 0, prefix.Length) == 0
                        && long.TryParse(text.Substring(start, end - start), out long id))
                        Add(text.Substring(after, 32), id);
                }
            }
            else if (naming == Naming.AddedAtPoint)
            {
                foreach (var (guid, id) in AddedAtPointIn(text)) Add(guid, id);
            }
            else
            {
                var regex = naming == Naming.Placement ? PlacementOverride : Added;
                foreach (Match m in regex.Matches(text))
                    if (long.TryParse(m.Groups[1].Value, out long id)) Add(m.Groups[2].Value, id);
            }
            return all.ToDictionary(pair => pair.Key, pair => pair.Value.ToArray(), StringComparer.Ordinal);
        }

        static List<string> Using(string guid, IEnumerable<long> ids, Naming naming) => Using(guid, new[] { ids }, naming)[0];

        // The files using an object of each set, in one pass. An object goes along with the sets it is of, by their places in
        // the list: one array shared by all that are of the same sets.
        static List<string>[] Using(string guid, IReadOnlyList<IEnumerable<long>> sets, Naming naming)
        {
            var found = sets.Select(_ => new SortedSet<string>(StringComparer.Ordinal)).ToArray();
            var read = FilesOf(guid);
            var files = read.Users;
            var asked = new Dictionary<long, int[]>();
            for (int set = 0; set < sets.Count; set++)
            {
                var of = new[] { set };
                foreach (long id in sets[set]) Join(asked, id, of);
            }
            var pending = new Queue<(string guid, Dictionary<long, int[]> ids)>();
            pending.Enqueue((guid, asked));
            var visited = new Dictionary<string, Dictionary<long, int[]>>(StringComparer.Ordinal);
            var named = new HashSet<int>();
            while (pending.Count > 0)
            {
                var (source, reached) = pending.Dequeue();
                // Several nested prefab paths can reach the same source IDs. Their direct and instance references
                // have already been checked; only propagate the newly reached IDs.
                if (!visited.TryGetValue(source, out var seen)) visited[source] = seen = new Dictionary<long, int[]>();
                var watched = new Dictionary<long, int[]>();
                foreach (var pair in reached)
                    if (Join(seen, pair.Key, pair.Value)) watched.Add(pair.Key, pair.Value);
                if (watched.Count == 0) continue;
                foreach (string file in files)
                {
                    // What the file names, worked out once per text (on the worker that read the project, ahead of
                    // the plan): a level's scene searched again by each check held a main-thread step 60 ms.
                    if (!read.Names(file, source)) continue;
                    named.Clear();
                    foreach (long id in read.NamedIds(naming, file, source))
                    {
                        if (!watched.TryGetValue(id, out var of)) continue;
                        named.UnionWith(of);
                        if (named.Count == sets.Count) break;
                    }
                    foreach (int set in named) found[set].Add(file);
                    var instances = InstancesOf(read, file, source, out string prefab);
                    if (instances.Count == 0) continue;
                    var inner = new Dictionary<long, int[]>();
                    foreach (long instance in instances)
                        foreach (var pair in watched) Join(inner, (instance ^ pair.Key) & InstanceMask, pair.Value);
                    pending.Enqueue((prefab, inner));
                }
            }
            return found.Select(f => f.ToList()).ToArray();
        }

        // Notes that the object is of these sets too; false when that was known.
        static bool Join(Dictionary<long, int[]> ids, long id, int[] of)
        {
            if (!ids.TryGetValue(id, out var had))
            {
                ids.Add(id, of);
                return true;
            }
            if (ReferenceEquals(had, of) || of.All(had.Contains)) return false;
            ids[id] = had.Union(of).ToArray();
            return true;
        }

        // The objects ids of source as the files built on this prefab name them, with the prefab's GUID; null for a file
        // that is no prefab or holds no instance of source.
        static (string guid, HashSet<long> ids)? BuiltOn(ProjectFiles read, string file, string source, HashSet<long> ids)
        {
            var instances = InstancesOf(read, file, source, out string guid);
            if (instances.Count == 0 || ids.Count == 0) return null;
            var inner = new HashSet<long>();
            foreach (long instance in instances) inner.UnionWith(ids.Select(id => (instance ^ id) & InstanceMask));
            return (guid, inner);
        }

        // The instances of source a prefab holds, with the prefab's GUID; none for a file that is no prefab, or whose GUID
        // is not known, so that no other file can be built on it.
        static List<long> InstancesOf(ProjectFiles read, string file, string source, out string guid)
        {
            guid = IsPrefab(file) ? read.GuidOf(file) : null;
            return string.IsNullOrEmpty(guid) ? new List<long>()
                : read.Instances(file).Where(i => i.source == source).Select(i => i.id).ToList();
        }
    }
}
