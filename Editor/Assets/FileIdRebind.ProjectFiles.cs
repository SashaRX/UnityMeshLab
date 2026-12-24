// FileIdRebind.ProjectFiles.cs — one model's users among the project's text assets, taken from the reference index
// on a worker, for the checks and the rebind of one change: what FileIdRebind otherwise reads of the whole project on
// the main thread, holding the editor for as long as the project takes to read (Apply Names froze Unity on a large project).

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace SashaRX.UnityMeshLab
{
    internal static partial class FileIdRebind
    {
        /// <summary>
        /// The text assets under Assets/ as one model's change needs them: the files saved as binary, and the text of each
        /// file that names the model or, through any chain of names, an asset that does (its users), as the project's
        /// <see cref="ReferenceIndex"/> finds them. Read on a worker by <see cref="Read"/>, brought up to date on the main
        /// thread by <see cref="Refresh"/>, and used by FileIdRebind while <see cref="Use"/> holds it.
        /// </summary>
        internal sealed class ProjectFiles
        {
            internal readonly string guid;
            // Taken from the project's reference index at the last read or refresh.
            HashSet<string> users = new HashSet<string>(StringComparer.Ordinal);
            // The binary files among the users (by what the asset database says they depend on), and the binary files
            // whose dependencies were not read into the index yet: only those are asked about one by one.
            HashSet<string> binaryUsers = new HashSet<string>(StringComparer.Ordinal);
            HashSet<string> binaryUnread = new HashSet<string>(StringComparer.Ordinal);
            Dictionary<string, string> guidOf = new Dictionary<string, string>(StringComparer.Ordinal);
            readonly HashSet<string> userGuids = new HashSet<string>(StringComparer.Ordinal);
            // Each user's text, with the size and time it was read at.
            readonly Dictionary<string, (string text, (long, long) stamp)> texts = new Dictionary<string, (string, (long, long))>(StringComparer.Ordinal);

            ProjectFiles(string guid) { this.guid = guid; }

            /// <summary>The passes of the change over these files as <see cref="ApplyAhead"/> made them; <see cref="Apply(string,
            /// IReadOnlyDictionary{long, long}, List{string}, Removal, List{string})"/> takes those that still hold.</summary>
            internal Passes ahead;

            /// <summary>Counts the changes of what this holds (a user's text read again, one come or gone): a result worked out of it is of the version it was worked at.</summary>
            internal int Version { get; private set; }

            /// <summary>The files saved as binary that use the model, directly or through a chain of assets, as far as the index knows them.</summary>
            internal IReadOnlyCollection<string> BinaryUsers => binaryUsers;

            /// <summary>The files saved as binary whose use of the model the index cannot answer: dependencies not read yet (<see cref="ReadBinaryNames"/>), or one on a file it does not list.</summary>
            internal IReadOnlyCollection<string> BinaryUnread => binaryUnread;

            /// <summary>Writes the index with what <see cref="ReadBinaryNames"/> added to it, and takes the users from it again. Main thread or worker.</summary>
            internal void KeepNames()
            {
                ReferenceIndex.SaveIfChanged();
                Take(CancellationToken.None);
            }

            /// <summary>The text files that name the model or an asset in its chain of users, in path order.</summary>
            internal List<string> Users => texts.Keys.OrderBy(f => f, StringComparer.Ordinal).ToList();

            /// <summary>The text of one of <see cref="Users"/>.</summary>
            internal string Text(string file) => texts[file].text;

            /// <summary>Whether <paramref name="assetGuid"/> is the model or one of its users: every file naming it is among <see cref="Users"/>.</summary>
            internal bool Covers(string assetGuid) => assetGuid == guid || userGuids.Contains(assetGuid);

            // What each user's text names, by the text it was worked out of (a text read again is worked out again).
            readonly System.Collections.Concurrent.ConcurrentDictionary<string, Named> named =
                new System.Collections.Concurrent.ConcurrentDictionary<string, Named>(StringComparer.Ordinal);

            sealed class Named
            {
                internal string text;
                internal bool yaml;
                internal HashSet<string> guids;
                internal readonly Dictionary<string, long[]>[] ids = new Dictionary<string, long[]>[Namings];
                internal List<(long id, string source)> instances;
            }

            Named NamedIn(string file)
            {
                string text = Text(file);
                if (named.TryGetValue(file, out var had) && ReferenceEquals(had.text, text)) return had;
                var fresh = new Named { text = text, yaml = IsText(text), guids = new HashSet<string>(NamedGuids(text), StringComparer.Ordinal) };
                named[file] = fresh;
                return fresh;
            }

            /// <summary>Whether <paramref name="file"/> (one of <see cref="Users"/>) is a text asset that names <paramref name="assetGuid"/>.</summary>
            internal bool Names(string file, string assetGuid)
            {
                var n = NamedIn(file);
                return n.yaml && n.guids.Contains(assetGuid);
            }

            /// <summary>The IDs of <paramref name="assetGuid"/>'s objects <paramref name="file"/> names as <paramref name="naming"/> says.</summary>
            internal IEnumerable<long> NamedIds(Naming naming, string file, string assetGuid)
            {
                var n = NamedIn(file);
                var all = n.ids[(int)naming];
                if (all == null)
                {
                    all = AllIdsIn(naming, n.text);
                    n.ids[(int)naming] = all;
                }
                return all.TryGetValue(assetGuid, out var ids) ? ids : Array.Empty<long>();
            }

            /// <summary>The prefab instances in <paramref name="file"/> (one of <see cref="Users"/>): each one's own ID and the
            /// GUID of the asset it is an instance of.</summary>
            internal IReadOnlyList<(long id, string source)> Instances(string file)
            {
                var n = NamedIn(file);
                return n.instances ??= InstancesIn(new TextLines(n.text)).ToList();
            }

            /// <summary>Works out what every user's text names, each way a check on the main thread asks: on a worker, ahead of
            /// the checks that would otherwise search the texts there. Touches no Unity object.</summary>
            internal void WorkOutNames(CancellationToken token)
            {
                foreach (string file in texts.Keys.ToList())
                {
                    token.ThrowIfCancellationRequested();
                    if (!NamedIn(file).yaml) continue;
                    foreach (Naming naming in new[] { Naming.Reference, Naming.Placement, Naming.Added, Naming.AddedAtPoint })
                    {
                        token.ThrowIfCancellationRequested();
                        NamedIds(naming, file, guid);
                    }
                    // What is built on a prefab names its objects through its instances: asked of prefabs alone.
                    if (file.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase)) Instances(file);
                }
            }

            /// <summary>The GUID of one of <see cref="Users"/>, as its .meta file has it; null when it has none.</summary>
            internal string GuidOf(string file) => guidOf.TryGetValue(file, out string g) ? g : null;

            /// <summary>
            /// The model's users read from the project's reference index, brought up to date first (on the first use of a
            /// session it is loaded from Library/, and only the files changed since are read). Any thread; touches no Unity
            /// object. <paramref name="progress"/> takes a fraction and a line with the counts.
            /// </summary>
            internal static ProjectFiles Read(string modelGuid, Action<float, string> progress, CancellationToken token)
            {
                var files = new ProjectFiles(modelGuid);
                files.Look(progress, token);
                return files;
            }

            /// <summary>
            /// Brings the index up to date (one listing of Assets/, the changed files read) and reads again the users whose
            /// size or time changed. Main thread or worker. Done once while <see cref="Use"/> holds this, which is one step of
            /// the main thread, however often it is asked, until something is saved there: the checks of a write each save
            /// first and then ask.
            /// </summary>
            internal void Refresh(CancellationToken token = default)
            {
                if (!ReferenceEquals(held, this) || looked != ReferenceIndex.Saves) Look(null, token);
            }

            // How many saves the last look at the project had seen; negative when the project may have changed otherwise.
            int looked = -1;

            // A new step begins: what was saved from outside since the last one is unknown.
            internal void LookAgain() => looked = -1;

            void Look(Action<float, string> progress, CancellationToken token)
            {
                int saves = ReferenceIndex.Saves;
                ReferenceIndex.Update(progress, token);
                Take(token);
                looked = saves;
            }

            /// <summary>
            /// Reads again the users whose size or time changed, without listing the project: what a save between the
            /// stages of one change wrote. A file that newly names the model is found by the next <see cref="Refresh"/>.
            /// Main thread or worker.
            /// </summary>
            internal void RefreshUsers()
            {
                foreach (string file in texts.Keys.ToList())
                {
                    var info = new FileInfo(file);
                    if (!info.Exists)
                    {
                        texts.Remove(file);
                        Version++;
                        continue;
                    }
                    var stamp = (info.Length, info.LastWriteTimeUtc.Ticks);
                    if (texts[file].stamp == stamp) continue;
                    texts[file] = (File.ReadAllText(file), stamp);
                    Version++;
                }
            }

            // The users and the binary files as the index has them; the texts of the users read where they changed.
            void Take(CancellationToken token)
            {
                var stamps = ReferenceIndex.With(index =>
                {
                    users = index.Users(guid);
                    binaryUnread = new HashSet<string>(index.BinaryToAsk(), StringComparer.Ordinal);
                    binaryUsers = new HashSet<string>(StringComparer.Ordinal);
                    guidOf = new Dictionary<string, string>(StringComparer.Ordinal);
                    var found = new Dictionary<string, (long, long)>(StringComparer.Ordinal);
                    foreach (string file in users)
                    {
                        index.TryGet(file, out var entry);
                        if (entry.guid != null) guidOf[file] = entry.guid;
                        // A binary user has no text to read: it is named, and refused by the checks that ask.
                        if (entry.binary) binaryUsers.Add(file);
                        else found[file] = entry.stamp;
                    }
                    return found;
                });
                userGuids.Clear();
                userGuids.UnionWith(guidOf.Values);
                foreach (string file in texts.Keys.Where(f => !users.Contains(f) || binaryUsers.Contains(f)).ToList())
                {
                    texts.Remove(file);
                    Version++;
                }
                foreach (var pair in stamps)
                {
                    token.ThrowIfCancellationRequested();
                    if (texts.TryGetValue(pair.Key, out var had) && had.stamp == pair.Value) continue;
                    // A user gone since the index read it is left out; one that cannot be read fails the read.
                    try { texts[pair.Key] = (File.ReadAllText(pair.Key), pair.Value); }
                    catch (Exception ex) when (ex is FileNotFoundException || ex is DirectoryNotFoundException) { texts.Remove(pair.Key); }
                    Version++;
                }
            }
        }

        static string MetaGuid(string file)
        {
            try
            {
                foreach (string line in File.ReadLines(file + ".meta"))
                    if (line.StartsWith("guid: ", StringComparison.Ordinal) && line.Length >= 38) return line.Substring(6, 32);
            }
            catch (Exception ex) when (ex is FileNotFoundException || ex is DirectoryNotFoundException)
            {
                // No .meta: the file has no GUID yet.
            }
            return null;
        }

        static IEnumerable<string> NamedGuids(string text)
        {
            int at = 0;
            while ((at = text.IndexOf("guid: ", at, StringComparison.Ordinal)) >= 0)
            {
                at += 6;
                if (at + 32 <= text.Length && IsGuid(text, at)) yield return text.Substring(at, 32);
            }
        }

        static bool IsGuid(string text, int at)
        {
            for (int i = at; i < at + 32; i++)
            {
                char c = text[i];
                if (!(c >= '0' && c <= '9' || c >= 'a' && c <= 'f')) return false;
            }
            return true;
        }

        [ThreadStatic] static ProjectFiles held;

        /// <summary>
        /// Lets FileIdRebind's reads of the project for the model of <paramref name="files"/> take it instead of reading
        /// it again, until the scope is disposed. A read for another asset, outside its users, still reads the project.
        /// </summary>
        internal static IDisposable Use(ProjectFiles files)
        {
            var before = held;
            Hold(files);
            // Taken up again inside the same step, it stands as it was.
            if (!ReferenceEquals(before, files)) files?.LookAgain();
            return new Held(before);
        }

        static void Hold(ProjectFiles files) => held = files;

        sealed class Held : IDisposable
        {
            readonly ProjectFiles before;
            internal Held(ProjectFiles before) => this.before = before;
            public void Dispose() => Hold(before);
        }

        // The project as the change under way read it for this asset (Use); outside one, read now from the reference index:
        // one listing of Assets/ and the files changed since the last.
        static ProjectFiles FilesOf(string assetGuid)
            => held != null && held.Covers(assetGuid) ? held : ProjectFiles.Read(assetGuid, null, CancellationToken.None);

        // As FilesOf, brought up to date with what was saved since they were read.
        static ProjectFiles FilesNow(string assetGuid)
        {
            var files = FilesOf(assetGuid);
            if (ReferenceEquals(files, held)) files.Refresh();
            return files;
        }
    }
}
