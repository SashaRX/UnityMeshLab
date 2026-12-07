// FileIdRebind.cs — moves the project's references to an asset's objects from their old local
// file IDs to new ones, in the text (YAML) files under Assets/: what a model's rename needs, since
// Unity numbers a model's objects by their place in its hierarchy. A prefab or scene that holds an
// instance of the asset names the instance's objects by IDs made from the instance's own ID and the
// source object's, so those move too, and the files that reference that prefab's objects after them.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;

namespace SashaRX.UnityMeshLab
{
    internal static class FileIdRebind
    {
        // An object inside a prefab instance: (instance ID ^ source object ID) without the sign bit.
        const long InstanceMask = 0x7FFFFFFFFFFFFFFF;
        const int PrefabInstanceClass = 1001;

        static readonly Regex Referenced = new Regex(@"\{fileID: (-?\d+), guid: ([0-9a-f]{32}), type: (\d+)\}", RegexOptions.Compiled);
        static readonly Regex Local = new Regex(@"\{fileID: (-?\d+)\}", RegexOptions.Compiled);
        static readonly Regex Header = new Regex(@"^--- !u!(\d+) &(-?\d+)", RegexOptions.Compiled | RegexOptions.Multiline);
        static readonly Regex SourcePrefab = new Regex(@"m_SourcePrefab: \{fileID: -?\d+, guid: ([0-9a-f]{32}), type: \d+\}", RegexOptions.Compiled);

        static readonly string[] TextExtensions = { ".prefab", ".unity", ".asset", ".mat", ".controller", ".overrideController", ".playable", ".anim" };

        /// <summary>Whether the project writes its assets as text, which the rebind reads and writes.</summary>
        internal static bool ProjectIsText => EditorSettings.serializationMode == SerializationMode.ForceText;

        /// <summary>
        /// Rewrites, in the text assets under Assets/, every reference to an object of the asset
        /// <paramref name="guid"/> whose ID <paramref name="moved"/> holds, and the IDs an instance of it
        /// gives those objects in a prefab or scene, following prefabs built on such a prefab. Answers
        /// the project paths of the files written; each is written whole or not at all.
        /// </summary>
        internal static List<string> Apply(string guid, IReadOnlyDictionary<long, long> moved)
        {
            var written = new List<string>();
            if (string.IsNullOrEmpty(guid) || moved == null || moved.Count == 0) return written;
            var files = TextAssets();
            var texts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var changed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var pending = new Queue<(string guid, IReadOnlyDictionary<long, long> moved)>();
            pending.Enqueue((guid, moved));
            // A prefab never holds itself, so each step goes one level up the nesting and the queue ends.
            while (pending.Count > 0)
            {
                var (source, map) = pending.Dequeue();
                foreach (string file in files)
                {
                    // Only the files that name an asset in question are kept in memory.
                    if (!texts.TryGetValue(file, out string text)) text = File.ReadAllText(file);
                    if (text.IndexOf(source, StringComparison.Ordinal) < 0 || !text.StartsWith("%YAML", StringComparison.Ordinal)) continue;
                    texts[file] = text;
                    string rewritten = Rewrite(text, source, map, out var inner);
                    if (!ReferenceEquals(rewritten, text) && rewritten != text) { texts[file] = rewritten; changed.Add(file); }
                    if (inner.Count > 0 && file.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase))
                        pending.Enqueue((AssetDatabase.AssetPathToGUID(file), inner));
                }
            }
            foreach (string file in changed.OrderBy(f => f, StringComparer.Ordinal))
            {
                WholeFile.WriteAllText(file, texts[file]);
                written.Add(file);
            }
            return written;
        }

        /// <summary>
        /// <paramref name="text"/> with the references to <paramref name="source"/>'s moved objects
        /// rewritten; <paramref name="inner"/> takes the IDs that moved inside this file (objects of an
        /// instance of <paramref name="source"/>), already rewritten here.
        /// </summary>
        internal static string Rewrite(string text, string source, IReadOnlyDictionary<long, long> moved, out Dictionary<long, long> inner)
        {
            text = Referenced.Replace(text, m =>
                m.Groups[2].Value == source && long.TryParse(m.Groups[1].Value, out long id) && moved.TryGetValue(id, out long now)
                    ? $"{{fileID: {now}, guid: {source}, type: {m.Groups[3].Value}}}"
                    : m.Value);
            inner = InstanceIds(text, source, moved);
            if (inner.Count == 0) return text;
            var local = inner;
            text = Header.Replace(text, m =>
                long.TryParse(m.Groups[2].Value, out long id) && local.TryGetValue(id, out long now) ? $"--- !u!{m.Groups[1].Value} &{now}" : m.Value);
            return Local.Replace(text, m =>
                long.TryParse(m.Groups[1].Value, out long id) && local.TryGetValue(id, out long now) ? $"{{fileID: {now}}}" : m.Value);
        }

        // The IDs this file gives the moved objects of each instance of source it holds, old to new.
        static Dictionary<long, long> InstanceIds(string text, string source, IReadOnlyDictionary<long, long> moved)
        {
            var inner = new Dictionary<long, long>();
            var headers = Header.Matches(text);
            for (int i = 0; i < headers.Count; i++)
            {
                if (!int.TryParse(headers[i].Groups[1].Value, out int type) || type != PrefabInstanceClass) continue;
                if (!long.TryParse(headers[i].Groups[2].Value, out long instance)) continue;
                int end = i + 1 < headers.Count ? headers[i + 1].Index : text.Length;
                var prefab = SourcePrefab.Match(text, headers[i].Index, end - headers[i].Index);
                if (!prefab.Success || prefab.Groups[1].Value != source) continue;
                foreach (var pair in moved)
                    inner[(instance ^ pair.Key) & InstanceMask] = (instance ^ pair.Value) & InstanceMask;
            }
            return inner;
        }

        static List<string> TextAssets()
            => Directory.EnumerateFiles("Assets", "*", SearchOption.AllDirectories)
                .Where(f => TextExtensions.Any(e => f.EndsWith(e, StringComparison.OrdinalIgnoreCase)))
                .Select(f => f.Replace('\\', '/'))
                .ToList();
    }
}
