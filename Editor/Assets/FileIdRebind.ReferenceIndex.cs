// FileIdRebind.ReferenceIndex.cs — which GUIDs every text asset under Assets/ names, kept for the whole session and
// in Library/ between sessions: a model's change reads its users from here instead of reading every file of the
// project each time (Bake Scale sat 21 s on "reading the project's files" for a model of two meshes).

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SashaRX.UnityMeshLab
{
    internal static partial class FileIdRebind
    {
        /// <summary>
        /// Every text asset under Assets/ with its size and time, its .meta's, its GUID, whether it is saved as binary and
        /// the GUIDs it names. Brought up to date by <see cref="Update"/>, which lists Assets/ and reads only the files
        /// added or changed since (by size and time), in parallel; kept in memory for the session and in
        /// Library/MeshLab/ReferenceIndex.bin for the next. Any thread; touches no Unity object. One update at a time.
        /// </summary>
        internal sealed class ReferenceIndex
        {
            internal sealed class Entry
            {
                internal (long length, long written) stamp;
                internal (long length, long written) metaStamp;
                internal string guid;
                internal bool binary;
                // The GUIDs the file names. A binary file's are not in its text: they are what Unity's asset database
                // says it depends on directly, read on the main thread a few files a step (ReadBinaryNames); until
                // then namesRead is false and the file is asked about by itself. Direct ones only, so the entry holds
                // while the file does: a chain through other indexed files follows their own names as they stand now.
                internal string[] names = Array.Empty<string>();
                internal bool namesRead;
                // A binary file that depends on a scene, prefab or asset the index does not list (one in a package):
                // the chain through it is not in the index, so the file is still asked about by itself, each time.
                internal bool reachesOutside;
            }

            const int FormatVersion = 3;
            const string CachePath = "Library/MeshLab/ReferenceIndex.bin";
            static readonly object gate = new object();
            static ReferenceIndex shared;

            static int saves, listings;

            /// <summary>Counts the saves of files the index lists: Unity's own as it begins one, and those written here as text.</summary>
            internal static int Saves => Volatile.Read(ref saves);

            /// <summary>How often Assets/ was listed in this session.</summary>
            internal static int Listings => Volatile.Read(ref listings);

            /// <summary>To be called after a file the index lists was written without Unity's asset save.</summary>
            internal static void Saved() => Interlocked.Increment(ref saves);

            // Told by Unity of every asset, prefab and scene it is about to write: it finds the method by its name.
            internal sealed class UnitySaves : UnityEditor.AssetModificationProcessor
            {
                internal static string[] OnWillSaveAssets(string[] paths)
                {
                    if (paths != null && paths.Any(Indexed)) Saved();
                    return paths;
                }
            }

            readonly Dictionary<string, Entry> entries = new Dictionary<string, Entry>(StringComparer.Ordinal);
            Dictionary<string, string> fileOf;
            Dictionary<string, List<string>> namedBy;

            /// <summary>How many files the last update read again; the rest were taken from the index.</summary>
            internal int LastRead { get; private set; }

            /// <summary>
            /// The session's index brought up to date, loaded from Library/ the first time. <paramref name="progress"/> takes
            /// a fraction and a line with the counts. Callers use what it answers only inside <see cref="With"/>.
            /// </summary>
            internal static void Update(Action<float, string> progress, CancellationToken token)
            {
                lock (gate)
                {
                    shared ??= Load() ?? new ReferenceIndex();
                    if (shared.Refresh(progress, token)) shared.Save();
                }
            }

            /// <summary>Reads the session's index under its lock (after <see cref="Update"/>).</summary>
            internal static T With<T>(Func<ReferenceIndex, T> read)
            {
                lock (gate)
                {
                    shared ??= Load() ?? new ReferenceIndex();
                    return read(shared);
                }
            }

            /// <summary>Drops the session's index from memory; the next use loads it from Library/ (tests).</summary>
            internal static void DropFromMemory()
            {
                lock (gate) shared = null;
            }

            internal bool TryGet(string file, out Entry entry) => entries.TryGetValue(file, out entry);

            /// <summary>The binary files whose names have not been read from the asset database yet, with their stamps.</summary>
            internal List<(string file, (long, long) stamp)> BinaryUnread()
                => entries.Where(e => e.Value.binary && !e.Value.namesRead).Select(e => (e.Key, e.Value.stamp)).ToList();

            /// <summary>
            /// The binary files whose use of an asset the index cannot answer: names not read yet, or a dependency on a file
            /// it does not list. A check asks the asset database about these by themselves.
            /// </summary>
            internal IEnumerable<string> BinaryToAsk()
                => entries.Where(e => e.Value.binary && (!e.Value.namesRead || e.Value.reachesOutside)).Select(e => e.Key);

            /// <summary>
            /// What the asset database says the binary file depends on directly, by GUID, and whether one of those is a
            /// file the index does not list; kept only while the file stands as it was listed (an update since, which read
            /// it again, keeps its own entry).
            /// </summary>
            internal bool SetBinaryNames(string file, (long, long) stamp, string[] guids, bool reachesOutside)
            {
                if (!entries.TryGetValue(file, out var entry) || !entry.binary || entry.namesRead || entry.stamp != stamp) return false;
                // The maps are kept up to date here instead of built again over the whole index on the next question.
                if (namedBy != null)
                {
                    foreach (string g in entry.names)
                        if (namedBy.TryGetValue(g, out var list)) list.Remove(file);
                    foreach (string g in guids)
                    {
                        if (!namedBy.TryGetValue(g, out var list)) namedBy[g] = list = new List<string>();
                        list.Add(file);
                    }
                }
                entry.names = guids;
                entry.namesRead = true;
                entry.reachesOutside = reachesOutside;
                dirty = true;
                return true;
            }

            bool dirty;

            /// <summary>Keeps the session's index in Library/ when names were added to it since it was last kept.</summary>
            internal static void SaveIfChanged()
            {
                lock (gate)
                {
                    if (shared == null || !shared.dirty) return;
                    shared.Save();
                }
            }

            /// <summary>The text files that name <paramref name="assetGuid"/>, or, through any chain of names, a file that does.</summary>
            internal HashSet<string> Users(string assetGuid)
            {
                Index();
                var users = new HashSet<string>(StringComparer.Ordinal);
                var pending = new Queue<string>();
                var reached = new HashSet<string>(StringComparer.Ordinal) { assetGuid };
                pending.Enqueue(assetGuid);
                while (pending.Count > 0)
                {
                    if (!namedBy.TryGetValue(pending.Dequeue(), out var files)) continue;
                    foreach (string file in files)
                        if (users.Add(file) && entries[file].guid is string g && reached.Add(g)) pending.Enqueue(g);
                }
                return users;
            }

            /// <summary>
            /// The files ending in one of <paramref name="extensions"/> that <paramref name="files"/> name, directly or through
            /// one another.
            /// </summary>
            internal HashSet<string> Named(IEnumerable<string> files, string[] extensions)
            {
                Index();
                var named = new HashSet<string>(StringComparer.Ordinal);
                var pending = new Queue<string>(files);
                while (pending.Count > 0)
                {
                    if (!entries.TryGetValue(pending.Dequeue(), out var entry)) continue;
                    foreach (string g in entry.names)
                        if (fileOf.TryGetValue(g, out string next) && extensions.Any(e => next.EndsWith(e, StringComparison.OrdinalIgnoreCase)) && named.Add(next))
                            pending.Enqueue(next);
                }
                return named;
            }

            /// <summary>
            /// The GUIDs <paramref name="file"/> names, directly or through the indexed files it names, that the index
            /// lists no file for (scripts, textures, and a package's prefabs and assets): the chain past them is not in it.
            /// Null when the chain reaches a binary file whose names the index does not hold (<see cref="BinaryToAsk"/>).
            /// </summary>
            internal HashSet<string> NamesOutside(string file)
            {
                Index();
                var outside = new HashSet<string>(StringComparer.Ordinal);
                var seen = new HashSet<string>(StringComparer.Ordinal) { file };
                var pending = new Queue<string>();
                pending.Enqueue(file);
                while (pending.Count > 0)
                {
                    if (!entries.TryGetValue(pending.Dequeue(), out var entry)) continue;
                    if (entry.binary && (!entry.namesRead || entry.reachesOutside)) return null;
                    foreach (string g in entry.names)
                    {
                        if (fileOf.TryGetValue(g, out string next)) { if (seen.Add(next)) pending.Enqueue(next); }
                        else outside.Add(g);
                    }
                }
                return outside;
            }

            void Index()
            {
                if (namedBy != null) return;
                fileOf = new Dictionary<string, string>(StringComparer.Ordinal);
                namedBy = new Dictionary<string, List<string>>(StringComparer.Ordinal);
                foreach (var pair in entries)
                {
                    if (pair.Value.guid != null) fileOf[pair.Value.guid] = pair.Key;
                    foreach (string g in pair.Value.names)
                    {
                        if (!namedBy.TryGetValue(g, out var list)) namedBy[g] = list = new List<string>();
                        list.Add(pair.Key);
                    }
                }
            }

            // The listing, then the files added or changed read again in parallel. True when anything changed.
            bool Refresh(Action<float, string> progress, CancellationToken token)
            {
                progress?.Invoke(0f, "listing Assets/");
                var stamps = Listing(token);
                // Taken out with the files read, at the end: an update cancelled or failed half way leaves the index as it was.
                var gone = entries.Keys.Where(f => !stamps.ContainsKey(f) || !IsTextAsset(f)).ToList();
                var changed = new List<string>();
                foreach (var pair in stamps)
                {
                    if (!IsTextAsset(pair.Key)) continue;
                    stamps.TryGetValue(pair.Key + ".meta", out var meta);
                    if (entries.TryGetValue(pair.Key, out var known) && known.stamp == pair.Value && known.metaStamp == meta) continue;
                    changed.Add(pair.Key);
                }
                LastRead = changed.Count;
                if (changed.Count == 0 && gone.Count == 0)
                {
                    progress?.Invoke(1f, $"{entries.Count} files, none changed");
                    return false;
                }
                var read = new Entry[changed.Count];
                int done = 0;
                var options = new ParallelOptions { CancellationToken = token, MaxDegreeOfParallelism = Math.Max(2, Environment.ProcessorCount) };
                try
                {
                    Parallel.For(0, changed.Count, options, i => read[i] = ReadOne(changed[i]));
                }
                catch (AggregateException ex) when (ex.InnerExceptions.Count == 1)
                {
                    // The one file that could not be read, as itself.
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerExceptions[0]).Throw();
                }
                Entry ReadOne(string file)
                {
                    stamps.TryGetValue(file + ".meta", out var meta);
                    var entry = ReadEntry(file, stamps[file], meta);
                    int now = Interlocked.Increment(ref done);
                    if ((now & 63) == 0 || now == changed.Count)
                        progress?.Invoke(0.05f + 0.95f * now / changed.Count, $"{now} of {changed.Count} new or changed files read");
                    return entry;
                }
                foreach (string file in gone) entries.Remove(file);
                for (int i = 0; i < changed.Count; i++)
                    if (read[i] == null) entries.Remove(changed[i]);
                    else entries[changed[i]] = read[i];
                fileOf = null;
                namedBy = null;
                return true;
            }

            static bool IsTextAsset(string file) => TextExtensions.Any(e => file.EndsWith(e, StringComparison.OrdinalIgnoreCase));

            // Every file under Assets/ (assets and .meta files) with its size and time, by its project path.
            static Dictionary<string, (long, long)> Listing(CancellationToken token)
            {
                Interlocked.Increment(ref listings);
                var stamps = new Dictionary<string, (long, long)>(StringComparer.Ordinal);
                var assets = new DirectoryInfo("Assets");
                if (!assets.Exists) return stamps;
                int skip = assets.FullName.Length;
                foreach (var info in assets.EnumerateFiles("*", SearchOption.AllDirectories))
                {
                    if ((stamps.Count & 1023) == 0) token.ThrowIfCancellationRequested();
                    string name = info.Name;
                    if (!IsTextAsset(name) && !(name.EndsWith(".meta", StringComparison.OrdinalIgnoreCase) && IsTextAsset(name.Substring(0, name.Length - 5))))
                        continue;
                    stamps["Assets" + info.FullName.Substring(skip).Replace('\\', '/')] = (info.Length, info.LastWriteTimeUtc.Ticks);
                }
                return stamps;
            }

            // One file read: null when it went since the listing. A file that cannot be read (locked) fails the update: a
            // user left out would keep references a rebind did not follow.
            static Entry ReadEntry(string file, (long, long) stamp, (long, long) meta)
            {
                string text;
                try
                {
                    // A binary file (lighting data, a NavMesh: often tens of MB) is known by its first bytes, not read whole.
                    if (!StartsAsText(file)) return new Entry { stamp = stamp, metaStamp = meta, guid = MetaGuid(file), binary = true };
                    text = File.ReadAllText(file);
                }
                catch (Exception ex) when (ex is FileNotFoundException || ex is DirectoryNotFoundException) { return null; }
                var entry = new Entry { stamp = stamp, metaStamp = meta, guid = MetaGuid(file), namesRead = true };
                if (!IsText(text)) { entry.binary = true; entry.namesRead = false; }
                else entry.names = NamedGuids(text).Distinct(StringComparer.Ordinal).Select(string.Intern).ToArray();
                return entry;
            }

            static ReferenceIndex Load()
            {
                try
                {
                    if (!File.Exists(CachePath)) return null;
                    using var reader = new BinaryReader(File.OpenRead(CachePath));
                    if (reader.ReadInt32() != FormatVersion) return null;
                    var table = new string[reader.ReadInt32()];
                    for (int i = 0; i < table.Length; i++) table[i] = string.Intern(reader.ReadString());
                    var index = new ReferenceIndex();
                    int count = reader.ReadInt32();
                    for (int i = 0; i < count; i++)
                    {
                        string file = reader.ReadString();
                        var entry = new Entry
                        {
                            stamp = (reader.ReadInt64(), reader.ReadInt64()),
                            metaStamp = (reader.ReadInt64(), reader.ReadInt64()),
                        };
                        int g = reader.ReadInt32();
                        entry.guid = g < 0 ? null : table[g];
                        entry.binary = reader.ReadBoolean();
                        entry.namesRead = reader.ReadBoolean();
                        entry.reachesOutside = reader.ReadBoolean();
                        entry.names = new string[reader.ReadInt32()];
                        for (int n = 0; n < entry.names.Length; n++) entry.names[n] = table[reader.ReadInt32()];
                        index.entries[file] = entry;
                    }
                    return index;
                }
                catch (Exception ex) when (ex is IOException || ex is EndOfStreamException || ex is IndexOutOfRangeException || ex is UnauthorizedAccessException)
                {
                    // A damaged or older file: the index is read again from the project.
                    return null;
                }
            }

            void Save()
            {
                dirty = false;
                var table = new Dictionary<string, int>(StringComparer.Ordinal);
                int Id(string g)
                {
                    if (g == null) return -1;
                    if (!table.TryGetValue(g, out int id)) table[g] = id = table.Count;
                    return id;
                }
                var rows = entries.Select(e => (file: e.Key, entry: e.Value, guid: Id(e.Value.guid), names: e.Value.names.Select(Id).ToArray())).ToList();
                using var memory = new MemoryStream();
                using (var writer = new BinaryWriter(memory))
                {
                    writer.Write(FormatVersion);
                    writer.Write(table.Count);
                    foreach (var g in table.OrderBy(p => p.Value)) writer.Write(g.Key);
                    writer.Write(rows.Count);
                    foreach (var row in rows)
                    {
                        writer.Write(row.file);
                        writer.Write(row.entry.stamp.length);
                        writer.Write(row.entry.stamp.written);
                        writer.Write(row.entry.metaStamp.length);
                        writer.Write(row.entry.metaStamp.written);
                        writer.Write(row.guid);
                        writer.Write(row.entry.binary);
                        writer.Write(row.entry.namesRead);
                        writer.Write(row.entry.reachesOutside);
                        writer.Write(row.names.Length);
                        foreach (int n in row.names) writer.Write(n);
                    }
                }
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(CachePath));
                    WholeFile.WriteAllBytes(CachePath, memory.ToArray());
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    // Not kept for the next session; this one still has it in memory.
                }
            }
        }
    }
}
