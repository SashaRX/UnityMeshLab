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
using UnityEditor;

namespace SashaRX.UnityMeshLab
{
    internal static partial class FileIdRebind
    {
        // An object inside a prefab instance: (instance ID ^ source object ID) without the sign bit.
        const long InstanceMask = 0x7FFFFFFFFFFFFFFF;
        const int PrefabInstanceClass = 1001;
        // A scene of hundreds of megabytes is read in seconds; a match that runs this long is a fault.
        static readonly TimeSpan Timeout = TimeSpan.FromMinutes(1);

        // Up to the GUID: a project that does not write inline mappings on one line has the type on the next.
        static readonly Regex Referenced = new Regex(@"\{fileID: (-?\d+), guid: ([0-9a-f]{32})(?=,)", RegexOptions.Compiled, Timeout);
        static readonly Regex Local = new Regex(@"\{fileID: (-?\d+)\}", RegexOptions.Compiled, Timeout);
        static readonly Regex Header = new Regex(@"^--- !u!(\d+) &(-?\d+)", RegexOptions.Compiled | RegexOptions.Multiline, Timeout);
        static readonly Regex SourcePrefab = new Regex(@"^  m_SourcePrefab: \{fileID: -?\d+, guid: ([0-9a-f]{32}), type: \d+\}\r?$", RegexOptions.Compiled, Timeout);

        static readonly string[] TextExtensions = { ".prefab", ".unity", ".asset", ".mat", ".controller", ".overrideController", ".playable", ".anim" };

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
            var read = For(guid);
            read?.Refresh();
            if (read != null && !read.Covers(guid)) read = null;
            var files = read?.Users ?? TextAssets();
            // Only the files that name an asset in question are kept in memory.
            var texts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (read != null)
                foreach (string file in files) texts[file] = read.Text(file);
            var changed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var lost = dropping ? DropAll(guid, dropped, moved, files, texts, changed, read) : null;
            if (moving) RebindAll(guid, moved, files, texts, changed, read);
            if (skip != null)
                foreach (string file in skip)
                    if (changed.Remove(file)) skipped?.Add(file);
            return WriteChanged(changed, texts, failed, lost, droppedWords);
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

        static void RebindAll(string guid, IReadOnlyDictionary<long, long> moved, List<string> files, Dictionary<string, string> texts,
            HashSet<string> changed, ProjectFiles read)
        {
            var pending = new Queue<(string guid, IReadOnlyDictionary<long, long> moved)>();
            pending.Enqueue((guid, moved));
            // A prefab never holds itself, so each step goes one level up the nesting and the queue ends.
            while (pending.Count > 0)
            {
                var (source, map) = pending.Dequeue();
                foreach (string file in files)
                    RewriteFile(file, source, map, texts, changed, pending, read);
            }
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
            if (lost != null && droppedWords != null) DropWords(lost, written, droppedWords);
            return written;
        }

        // Drop through every file, then through the files built on a prefab that lost objects, one nesting level a step.
        static Dictionary<string, Dropped> DropAll(string guid, Removal dropped, IReadOnlyDictionary<long, long> moved,
            List<string> files, Dictionary<string, string> texts,
            HashSet<string> changed, ProjectFiles read)
        {
            var lost = new Dictionary<string, Dropped>(StringComparer.OrdinalIgnoreCase);
            var pending = new Queue<(string guid, Removal removal)>();
            pending.Enqueue((guid, new Removal(dropped.ids, dropped.standIns, dropped.followedBy)));
            var visited = new Dictionary<string, HashSet<long>>(StringComparer.Ordinal);
            var known = new Dictionary<string, HashSet<long>>(StringComparer.Ordinal);
            // The edited asset is imported already: an instance of it saved in the files names its objects by the old
            // IDs, which are its objects now, the moved ones as they were and the removed ones.
            var before = ObjectIdsOf(guid, known);
            if (moved != null) before.UnionWith(moved.Keys);
            before.UnionWith(dropped.ids);
            Func<string, ICollection<long>> objectsOf = g => ObjectIdsOf(g, known);
            string TextOf(string file) => texts.TryGetValue(file, out string text) ? text : File.ReadAllText(file);
            var setByNumber = new LevelsSetByNumber(() => files.Select(TextOf), PrefabText);
            while (pending.Count > 0)
            {
                var (source, removal) = pending.Dequeue();
                var ids = removal.ids;
                if (!visited.TryGetValue(source, out var seen)) visited[source] = seen = new HashSet<long>();
                ids.ExceptWith(seen);
                if (ids.Count == 0) continue;
                seen.UnionWith(ids);
                foreach (string file in files)
                    DropFile(file, source, removal, texts, changed, lost, pending, read, objectsOf, setByNumber);
            }
            return lost;
        }

        static void DropFile(string file, string source, Removal removal, Dictionary<string, string> texts, HashSet<string> changed,
            Dictionary<string, Dropped> lost, Queue<(string guid, Removal removal)> pending, ProjectFiles read,
            Func<string, ICollection<long>> objectsOf, LevelsSetByNumber setByNumber)
        {
            if (!texts.TryGetValue(file, out string text)) text = File.ReadAllText(file);
            if (text.IndexOf(source, StringComparison.Ordinal) < 0 || !IsText(text)) return;
            // Only a prefab has files built on it.
            string fileGuid = !file.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase) ? null : read?.GuidOf(file) ?? AssetDatabase.AssetPathToGUID(file);
            bool builtOn = !string.IsNullOrEmpty(fileGuid);
            if (!lost.TryGetValue(file, out var count)) lost[file] = count = new Dropped();
            string after = Drop(text, source, removal, count, objectsOf, out Removal inner, builtOn ? id => setByNumber.Contains(fileGuid, id) : null);
            texts[file] = after;
            if (after != text) changed.Add(file);
            if (builtOn && inner.ids.Count > 0) pending.Enqueue((fileGuid, inner));
        }

        // The prefab of that GUID as its file has it; null for another asset, or one saved as binary.
        static string PrefabText(string guid)
        {
            string path = AssetDatabase.GUIDToAssetPath(guid);
            if (string.IsNullOrEmpty(path) || !path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase) || !File.Exists(path)) return null;
            string text = File.ReadAllText(path);
            return IsText(text) ? text : null;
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
            string text = PrefabText(guid);
            if (text != null)
            {
                var lines = new YamlLines(text);
                var inString = StringLines(lines);
                foreach (var doc in ReadDocs(lines, inString))
                {
                    ids.Add(doc.id);
                    if (doc.type != PrefabInstanceClass) continue;
                    string nested = NestedSource(lines, inString, doc);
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

        static void RewriteFile(string file, string source, IReadOnlyDictionary<long, long> map, Dictionary<string, string> texts,
            HashSet<string> changed, Queue<(string guid, IReadOnlyDictionary<long, long> moved)> pending, ProjectFiles read)
        {
            if (!texts.TryGetValue(file, out string text)) text = File.ReadAllText(file);
            if (text.IndexOf(source, StringComparison.Ordinal) < 0 || !IsText(text)) return;
            texts[file] = text;
            string rewritten = Rewrite(text, source, map, out var inner);
            if (rewritten != text) { texts[file] = rewritten; changed.Add(file); }
            if (inner.Count > 0 && file.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase))
                pending.Enqueue((read?.GuidOf(file) ?? AssetDatabase.AssetPathToGUID(file), inner));
        }

        static bool IsText(string text) => text.StartsWith("%YAML", StringComparison.Ordinal);

        /// <summary>
        /// The scenes, prefabs and assets under Assets/ saved as binary that use the model at
        /// <paramref name="modelPath"/> (directly or through a prefab): the rebind cannot rewrite them.
        /// </summary>
        internal static List<string> BinaryDependents(string modelPath)
        {
            var found = new List<string>();
            var read = For(AssetDatabase.AssetPathToGUID(modelPath));
            // The project read for the model knows its binary users from the index; only a binary file the index has
            // not read the dependencies of (none after ReadBinaryNames) is asked about by itself.
            if (read != null) found.AddRange(read.BinaryUsers);
            foreach (string file in read != null ? read.BinaryUnread.ToList() : TextAssets())
            {
                if (read == null && StartsAsText(file)) continue;
                if (AssetDatabase.GetDependencies(file, true).Contains(modelPath, StringComparer.OrdinalIgnoreCase)) found.Add(file);
            }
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
            var lines = new YamlLines(text);
            var inString = StringLines(lines);
            inner = InstanceIds(lines, inString, source, moved);
            var local = inner;
            Func<long, bool> movedHere = local.ContainsKey, movedThere = moved.ContainsKey;
            for (int i = 0; i < lines.Count; i++)
            {
                // The drop and the subsequent rebind must agree about strings: a kept override's text is never an ID.
                if (inString[i]) continue;
                bool header = local.Count > 0 && HeaderAt(lines.At(i), out _, out long own) && local.ContainsKey(own);
                if (!header && !(lines.HoldsBrace(i) && MayName(lines.At(i), source, movedHere, movedThere))) continue;
                string line = Referenced.Replace(lines[i], m =>
                    IsValue(m) && m.Groups[2].Value == source && long.TryParse(m.Groups[1].Value, out long id) && moved.TryGetValue(id, out long now)
                        ? $"{{fileID: {now}, guid: {source}" : m.Value);
                if (local.Count > 0)
                {
                    line = Header.Replace(line, m =>
                        long.TryParse(m.Groups[2].Value, out long id) && local.TryGetValue(id, out long now) ? $"--- !u!{m.Groups[1].Value} &{now}" : m.Value);
                    line = Local.Replace(line, m =>
                        IsValue(m) && long.TryParse(m.Groups[1].Value, out long id) && local.TryGetValue(id, out long now) ? $"{{fileID: {now}}}" : m.Value);
                }
                lines[i] = line;
            }
            return lines.Text();
        }

        // The IDs this file gives the moved objects of each instance of source it holds, old to new.
        static Dictionary<long, long> InstanceIds(string text, string source, IReadOnlyDictionary<long, long> moved)
        {
            var lines = new YamlLines(text);
            return InstanceIds(lines, StringLines(lines), source, moved);
        }

        static Dictionary<long, long> InstanceIds(YamlLines lines, bool[] inString, string source, IReadOnlyDictionary<long, long> moved)
        {
            var inner = new Dictionary<long, long>();
            long instance = 0;
            bool prefab = false;
            for (int i = 0; i < lines.Count; i++)
            {
                if (inString[i]) continue;
                if (HeaderAt(lines.At(i), out int type, out long id))
                {
                    prefab = type == PrefabInstanceClass;
                    instance = id;
                    continue;
                }
                if (!prefab || !lines.HoldsBrace(i) || !lines.At(i).Has(0, SourcePrefabField)) continue;
                var asset = SourcePrefab.Match(lines[i]);
                if (!asset.Success || asset.Groups[1].Value != source) continue;
                foreach (var pair in moved)
                    inner[(instance ^ pair.Key) & InstanceMask] = (instance ^ pair.Value) & InstanceMask;
                prefab = false;
            }
            return inner;
        }

        static readonly Regex PlacementOverride = new Regex(
            @"target: \{fileID: (-?\d+), guid: ([0-9a-f]{32}),\s+type: \d+\}\s*\r?\n\s*propertyPath: m_Local(Position|Rotation|Scale)\b",
            RegexOptions.Compiled, Timeout);

        /// <summary>The IDs of <paramref name="guid"/>'s objects whose local position, rotation or scale <paramref name="text"/> overrides.</summary>
        internal static IEnumerable<long> PlacementOverrideIds(string text, string guid)
        {
            foreach (Match m in PlacementOverride.Matches(text))
                if (m.Groups[2].Value == guid && long.TryParse(m.Groups[1].Value, out long id)) yield return id;
        }

        /// <summary>
        /// The text assets under Assets/ that override the local position, rotation or scale of one of
        /// <paramref name="ids"/> (objects of the asset <paramref name="guid"/>) on an instance of it,
        /// directly or through a prefab built on such an instance.
        /// </summary>
        internal static List<string> PlacementOverrides(string guid, IEnumerable<long> ids) => Using(guid, ids, Naming.Placement);

        /// <summary>The IDs of <paramref name="guid"/>'s objects that <paramref name="text"/> names: an override's target, a reference, an object added to one.</summary>
        internal static IEnumerable<long> ReferencedIds(string text, string guid)
        {
            // Search for the wanted GUID, not every fileID in a level (tens of thousands of unrelated references).
            if (guid == null || guid.Length != 32 || !IsGuid(guid, 0)) yield break;
            const string prefix = "fileID: ";
            string needle = ", guid: " + guid;
            int at = 0;
            while ((at = text.IndexOf(needle, at, StringComparison.Ordinal)) >= 0)
            {
                int end = at;
                int start = end;
                while (start > 0 && text[start - 1] >= '0' && text[start - 1] <= '9') start--;
                if (start < end)
                {
                    if (start > 0 && text[start - 1] == '-') start--;
                    int before = start - prefix.Length;
                    if (before >= 0 && string.CompareOrdinal(text, before, prefix, 0, prefix.Length) == 0
                        && long.TryParse(text.Substring(start, end - start), out long id))
                        yield return id;
                }
                at += needle.Length;
            }
        }

        /// <summary>
        /// The text assets under Assets/ that name one of <paramref name="ids"/> (objects of the asset
        /// <paramref name="guid"/>): override it, refer to it or add to it, directly or through a prefab
        /// built on an instance of it.
        /// </summary>
        internal static List<string> References(string guid, IEnumerable<long> ids) => Using(guid, ids, Naming.Reference);

        static readonly Regex ScaleOverride = new Regex(
            @"target: \{fileID: (-?\d+), guid: ([0-9a-f]{32}),\s+type: \d+\}\s*\r?\n\s*propertyPath: m_LocalScale\b",
            RegexOptions.Compiled, Timeout);

        /// <summary>The IDs of <paramref name="guid"/>'s objects whose local scale <paramref name="text"/> overrides.</summary>
        internal static IEnumerable<long> ScaleOverrideIds(string text, string guid)
        {
            foreach (Match m in ScaleOverride.Matches(text))
                if (m.Groups[2].Value == guid && long.TryParse(m.Groups[1].Value, out long id)) yield return id;
        }

        static readonly Regex ScaleValue = new Regex(
            @"(target: \{fileID: (-?\d+), guid: ([0-9a-f]{32}),\s+type: \d+\}\s*\r?\n\s*propertyPath: m_LocalScale\.[xyz]\s*\r?\n\s*value: )([^\r\n]*)",
            RegexOptions.Compiled, Timeout);

        /// <summary>
        /// <paramref name="text"/> with every override of the local scale of one of <paramref name="ids"/> (objects of the
        /// asset <paramref name="guid"/>) divided by <paramref name="factor"/>; <paramref name="unread"/> takes a value that
        /// is no number, left as it is.
        /// </summary>
        internal static string DivideScaleValues(string text, string guid, ICollection<long> ids, float factor, List<string> unread)
            => ScaleValue.Replace(text, m =>
            {
                if (m.Groups[3].Value != guid || !long.TryParse(m.Groups[2].Value, out long id) || !ids.Contains(id)) return m.Value;
                string value = m.Groups[4].Value.Trim();
                if (!float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out float scale))
                {
                    unread?.Add(value);
                    return m.Value;
                }
                return m.Groups[1].Value + FloatText(scale / factor);
            });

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
        {
            var written = new List<string>();
            if (string.IsNullOrEmpty(guid) || factor <= 0) return written;
            // The project as read before the change, brought up to date: the holder was saved since.
            var read = For(guid);
            read?.Refresh();
            if (read != null && !read.Covers(guid)) read = null;
            var files = read?.Users ?? TextAssets();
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
                    if (!texts.TryGetValue(file, out string text)) text = read != null ? read.Text(file) : File.ReadAllText(file);
                    if (text.IndexOf(source, StringComparison.Ordinal) < 0 || !IsText(text)) continue;
                    if (skip == null || !skip.Contains(file))
                    {
                        int before = unread.Count;
                        string divided = DivideScaleValues(text, source, watched, factor, unread);
                        if (unread.Count > before) failed?.Add($"'{file}' sets the model's scale to '{unread[before]}', which is no number: left as it is");
                        if (divided != text) { text = divided; changed.Add(file); }
                    }
                    texts[file] = text;
                    if (!file.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase)) continue;
                    var inner = InstanceIds(text, source, watched.ToDictionary(id => id, id => id));
                    string fileGuid = read != null ? read.GuidOf(file) : AssetDatabase.AssetPathToGUID(file);
                    if (inner.Count > 0 && !string.IsNullOrEmpty(fileGuid)) pending.Enqueue((fileGuid, new HashSet<long>(inner.Keys)));
                }
            }
            foreach (string file in changed)
            {
                // The file as it was goes to the write's backup first (Undo cannot bring a rewritten file back).
                FileBackup.Keep(file);
                try { WholeFile.WriteAllText(file, texts[file]); written.Add(file); }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    failed?.Add($"'{file}' could not be written ({ex.Message}): divide the model's scale set there by the factor baked by hand");
                }
            }
            return written;
        }

        static readonly Regex Added = new Regex(
            @"targetCorrespondingSourceObject: \{fileID: (-?\d+), guid: ([0-9a-f]{32})",
            RegexOptions.Compiled, Timeout);

        /// <summary>
        /// The IDs of <paramref name="guid"/>'s objects that <paramref name="text"/> adds to: a child object or a
        /// component added on an instance (its m_AddedGameObjects / m_AddedComponents entry names the target).
        /// </summary>
        internal static IEnumerable<long> AddedToIds(string text, string guid)
        {
            foreach (Match m in Added.Matches(text))
                if (m.Groups[2].Value == guid && long.TryParse(m.Groups[1].Value, out long id)) yield return id;
        }

        /// <summary>
        /// The text assets under Assets/ that add to one of <paramref name="ids"/> (objects of the asset
        /// <paramref name="guid"/>) on an instance of it, directly or through a prefab built on one.
        /// </summary>
        internal static List<string> AddedTo(string guid, IEnumerable<long> ids) => Using(guid, ids, Naming.Added);

        // As a PrefabInstance lists what it adds (m_AddedGameObjects, m_AddedComponents): the object of the asset it is added to,
        // and the file's own object that is added. Unity may break the line before "type".
        static readonly Regex Addition = new Regex(
            @"targetCorrespondingSourceObject: \{fileID: (-?\d+), guid: ([0-9a-f]{32}),\s+type: \d+\}\s+(?:insertIndex: -?\d+\s+)?addedObject: \{fileID: (-?\d+)\}",
            RegexOptions.Compiled, Timeout);

        static readonly Regex ObjectHeader = new Regex(@"^--- !u!(\d+) &(-?\d+)", RegexOptions.Compiled | RegexOptions.Multiline, Timeout);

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
                    foreach (Match header in ObjectHeader.Matches(text))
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
        /// The scenes and prefabs under Assets/ that use the asset at <paramref name="path"/>, with GUID <paramref name="guid"/>,
        /// themselves, not through another asset. Touches no Unity object where the project read in use covers the asset
        /// (a worker's check of a staged change).
        /// </summary>
        internal static List<string> DirectUsers(string path, string guid)
        {
            // Read before: a file uses the asset itself when it names its GUID.
            var read = For(guid);
            if (read != null)
                return read.Users.Where(f => (f.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".unity", StringComparison.OrdinalIgnoreCase))
                        && read.Text(f).IndexOf(guid, StringComparison.Ordinal) >= 0)
                    .ToList();
            return TextAssets().Where(f => (f.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".unity", StringComparison.OrdinalIgnoreCase))
                    && AssetDatabase.GetDependencies(f, false).Contains(path, StringComparer.OrdinalIgnoreCase))
                .ToList();
        }

        /// <summary>How a file names an asset's objects, as <see cref="Using"/> looks for them.</summary>
        internal enum Naming { Reference, Placement, Scale, Added, AddedAtPoint }

        internal const int Namings = (int)Naming.AddedAtPoint + 1;

        internal static IEnumerable<long> IdsIn(Naming naming, string text, string guid)
        {
            switch (naming)
            {
                case Naming.Placement: return PlacementOverrideIds(text, guid);
                case Naming.Scale: return ScaleOverrideIds(text, guid);
                case Naming.Added: return AddedToIds(text, guid);
                case Naming.AddedAtPoint: return AddedAtPointIn(text).Where(added => added.guid == guid).Select(added => added.id);
                default: return ReferencedIds(text, guid);
            }
        }

        /// <summary>The IDs every asset's objects are named by in <paramref name="text"/>, by the asset's GUID, in one pass
        /// over it: what <see cref="IdsIn"/> answers for each GUID alone.</summary>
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
                const string prefix = "fileID: ", needle = ", guid: ";
                int at = 0;
                while ((at = text.IndexOf(needle, at, StringComparison.Ordinal)) >= 0)
                {
                    int end = at, start = at, after = at + needle.Length;
                    at = after;
                    if (after + 32 > text.Length || !IsGuid(text, after)) continue;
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
                var regex = naming == Naming.Placement ? PlacementOverride : naming == Naming.Scale ? ScaleOverride : Added;
                foreach (Match m in regex.Matches(text))
                    if (long.TryParse(m.Groups[1].Value, out long id)) Add(m.Groups[2].Value, id);
            }
            return all.ToDictionary(pair => pair.Key, pair => pair.Value.ToArray(), StringComparer.Ordinal);
        }

        static List<string> Using(string guid, IEnumerable<long> ids, Naming naming)
        {
            var found = new SortedSet<string>(StringComparer.Ordinal);
            var read = For(guid);
            var files = read?.Users ?? TextAssets();
            var pending = new Queue<(string guid, HashSet<long> ids)>();
            pending.Enqueue((guid, new HashSet<long>(ids)));
            var visited = new Dictionary<string, HashSet<long>>(StringComparer.Ordinal);
            while (pending.Count > 0)
            {
                var (source, watched) = pending.Dequeue();
                // Several nested prefab paths can reach the same source IDs. Their direct and instance references
                // have already been checked; only propagate the newly reached IDs.
                if (!visited.TryGetValue(source, out var seen)) visited[source] = seen = new HashSet<long>();
                watched.ExceptWith(seen);
                if (watched.Count == 0) continue;
                seen.UnionWith(watched);
                foreach (string file in files)
                {
                    string text = read != null ? read.Text(file) : File.ReadAllText(file);
                    IEnumerable<long> named;
                    if (read != null)
                    {
                        // What the file names, worked out once per text (on the worker that read the project, ahead of
                        // the plan): a level's scene searched again by each check held a main-thread step 60 ms.
                        if (!read.Names(file, source)) continue;
                        named = read.NamedIds(naming, file, source);
                    }
                    else
                    {
                        if (text.IndexOf(source, StringComparison.Ordinal) < 0 || !IsText(text)) continue;
                        named = IdsIn(naming, text, source);
                    }
                    if (named.Any(watched.Contains)) found.Add(file);
                    if (!file.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase)) continue;
                    var inner = InstanceIds(text, source, watched.ToDictionary(id => id, id => id));
                    // A file read through the project read has its GUID from there (no Unity call: a worker may ask).
                    string fileGuid = read != null ? read.GuidOf(file) : AssetDatabase.AssetPathToGUID(file);
                    if (inner.Count > 0 && !string.IsNullOrEmpty(fileGuid)) pending.Enqueue((fileGuid, new HashSet<long>(inner.Keys)));
                }
            }
            return found.ToList();
        }

        static List<string> TextAssets()
            => Directory.EnumerateFiles("Assets", "*", SearchOption.AllDirectories)
                .Where(f => TextExtensions.Any(e => f.EndsWith(e, StringComparison.OrdinalIgnoreCase)))
                .Select(f => f.Replace('\\', '/'))
                .ToList();
    }
}
