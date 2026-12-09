// FileIdRebind.ProjectFiles.cs — the project's text assets read once, on a worker, for the checks and the rebind of
// one model's change: what FileIdRebind otherwise reads of the whole project on the main thread, holding the editor
// for as long as the project takes to read (Apply Names froze Unity on a large project).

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
        /// The text assets under Assets/ as one model's change needs them: every file's size and time, the files saved as
        /// binary, and the text of each file that names the model or, through any chain of names, an asset that does (its
        /// users). Read on a worker by <see cref="Read"/>, brought up to date on the main thread by <see cref="Refresh"/>
        /// (only the files whose size or time changed are read again), and used by FileIdRebind while <see cref="Use"/>
        /// holds it.
        /// </summary>
        internal sealed class ProjectFiles
        {
            internal readonly string guid;
            readonly Dictionary<string, (long length, long written)> stamps = new Dictionary<string, (long, long)>(StringComparer.Ordinal);
            // Each text file: the GUIDs it names that are a text asset's or the model's.
            readonly Dictionary<string, string[]> names = new Dictionary<string, string[]>(StringComparer.Ordinal);
            readonly Dictionary<string, string> guidOf = new Dictionary<string, string>(StringComparer.Ordinal);
            readonly Dictionary<string, string> fileOf = new Dictionary<string, string>(StringComparer.Ordinal);
            readonly HashSet<string> binary = new HashSet<string>(StringComparer.Ordinal);
            readonly Dictionary<string, string> texts = new Dictionary<string, string>(StringComparer.Ordinal);
            readonly HashSet<string> users = new HashSet<string>(StringComparer.Ordinal);

            ProjectFiles(string guid) { this.guid = guid; }

            /// <summary>The files saved as binary.</summary>
            internal IReadOnlyCollection<string> Binary => binary;

            /// <summary>The text files that name the model or an asset in its chain of users, in path order.</summary>
            internal List<string> Users => texts.Keys.OrderBy(f => f, StringComparer.Ordinal).ToList();

            /// <summary>The text of one of <see cref="Users"/>.</summary>
            internal string Text(string file) => texts[file];

            /// <summary>Whether <paramref name="assetGuid"/> is the model or one of its users: every file naming it is among <see cref="Users"/>.</summary>
            internal bool Covers(string assetGuid) => assetGuid == guid || (fileOf.TryGetValue(assetGuid, out string file) && users.Contains(file));

            /// <summary>The GUID of a text asset, as its .meta file has it; null when it has none.</summary>
            internal string GuidOf(string file) => guidOf.TryGetValue(file, out string g) ? g : null;

            /// <summary>Reads the project's text assets for the model of <paramref name="modelGuid"/>. Any thread; touches no Unity object.</summary>
            internal static ProjectFiles Read(string modelGuid, Action<float> progress, CancellationToken token)
            {
                var files = new ProjectFiles(modelGuid);
                var all = Listed().ToList();
                // The GUIDs first: a file names assets that come later in the listing.
                for (int i = 0; i < all.Count; i++)
                {
                    token.ThrowIfCancellationRequested();
                    files.stamps[all[i].path] = all[i].stamp;
                    files.TakeGuid(all[i].path);
                    progress?.Invoke(0.2f * (i + 1) / all.Count);
                }
                for (int i = 0; i < all.Count; i++)
                {
                    token.ThrowIfCancellationRequested();
                    files.TakeNames(all[i].path, keep: false);
                    progress?.Invoke(0.2f + 0.8f * (i + 1) / all.Count);
                }
                files.Close();
                return files;
            }

            /// <summary>
            /// Reads again the files changed, added or deleted since the last read, by their size and time, and the
            /// users with them. Main thread or worker; one listing of Assets/ and the changed files read.
            /// </summary>
            internal void Refresh()
            {
                var changed = new List<(string path, (long, long) stamp)>();
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var (path, stamp) in Listed())
                {
                    seen.Add(path);
                    if (stamps.TryGetValue(path, out var was) && was == stamp) continue;
                    changed.Add((path, stamp));
                }
                var gone = stamps.Keys.Where(f => !seen.Contains(f)).ToList();
                foreach (string file in gone)
                {
                    stamps.Remove(file);
                    names.Remove(file);
                    binary.Remove(file);
                    texts.Remove(file);
                    if (guidOf.TryGetValue(file, out string g)) { fileOf.Remove(g); guidOf.Remove(file); }
                }
                if (changed.Count == 0 && gone.Count == 0) return;
                foreach (var (file, _) in changed) TakeGuid(file);
                // A file's time is taken once it is read: one that failed is read again by the next refresh.
                foreach (var (file, stamp) in changed)
                {
                    stamps[file] = stamp;
                    try { TakeNames(file, keep: true); }
                    catch
                    {
                        stamps.Remove(file);
                        throw;
                    }
                }
                Close();
            }

            void TakeGuid(string file)
            {
                if (guidOf.TryGetValue(file, out string old)) { fileOf.Remove(old); guidOf.Remove(file); }
                string g = MetaGuid(file);
                if (g == null) return;
                guidOf[file] = g;
                fileOf[g] = file;
            }

            // What the file names; its text kept (a refresh: few files) or read again by Close if it is a user.
            void TakeNames(string file, bool keep)
            {
                texts.Remove(file);
                string text;
                try { text = File.ReadAllText(file); }
                catch (Exception ex) when (ex is FileNotFoundException || ex is DirectoryNotFoundException)
                {
                    // Deleted since the listing: as if absent. A file that cannot be read (locked) fails the read, as the
                    // whole-project read did: a user left out would keep references the rebind did not follow.
                    stamps.Remove(file);
                    names.Remove(file);
                    binary.Remove(file);
                    return;
                }
                if (!IsText(text))
                {
                    names.Remove(file);
                    binary.Add(file);
                    return;
                }
                binary.Remove(file);
                var named = NamedGuids(text).Where(g => g == guid || fileOf.ContainsKey(g)).Distinct(StringComparer.Ordinal).ToArray();
                if (named.Length == 0) names.Remove(file);
                else
                {
                    names[file] = named;
                    if (keep) texts[file] = text;
                }
            }

            // The users: the files naming the model, then the files naming one of those, until none is added.
            void Close()
            {
                var namedBy = new Dictionary<string, List<string>>(StringComparer.Ordinal);
                foreach (var pair in names)
                    foreach (string g in pair.Value)
                    {
                        if (!namedBy.TryGetValue(g, out var list)) namedBy[g] = list = new List<string>();
                        list.Add(pair.Key);
                    }
                users.Clear();
                var pending = new Queue<string>();
                pending.Enqueue(guid);
                var reached = new HashSet<string>(StringComparer.Ordinal) { guid };
                while (pending.Count > 0)
                {
                    if (!namedBy.TryGetValue(pending.Dequeue(), out var files)) continue;
                    foreach (string file in files)
                        if (users.Add(file) && guidOf.TryGetValue(file, out string g) && reached.Add(g)) pending.Enqueue(g);
                }
                foreach (string file in texts.Keys.Where(f => !users.Contains(f)).ToList()) texts.Remove(file);
                foreach (string file in users)
                    if (!texts.ContainsKey(file))
                        texts[file] = File.ReadAllText(file);
            }

            static IEnumerable<(string path, (long length, long written) stamp)> Listed()
            {
                var assets = new DirectoryInfo("Assets");
                if (!assets.Exists) yield break;
                int skip = assets.FullName.Length;
                foreach (var info in assets.EnumerateFiles("*", SearchOption.AllDirectories))
                {
                    string name = info.Name;
                    if (!TextExtensions.Any(e => name.EndsWith(e, StringComparison.OrdinalIgnoreCase))) continue;
                    string path = "Assets" + info.FullName.Substring(skip).Replace('\\', '/');
                    yield return (path, (info.Length, info.LastWriteTimeUtc.Ticks));
                }
            }

            static string MetaGuid(string file)
            {
                try
                {
                    foreach (string line in File.ReadLines(file + ".meta"))
                        if (line.StartsWith("guid: ", StringComparison.Ordinal) && line.Length >= 38) return line.Substring(6, 32);
                }
                catch (Exception ex) when (ex is FileNotFoundException || ex is DirectoryNotFoundException) { }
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
        }

        [ThreadStatic] static ProjectFiles held;

        /// <summary>
        /// Lets FileIdRebind's reads of the project for the model of <paramref name="files"/> take it instead of reading
        /// every file, until the scope is disposed. A read for another asset, outside its users, still reads the project.
        /// </summary>
        internal static IDisposable Use(ProjectFiles files) => new Held(files);

        sealed class Held : IDisposable
        {
            readonly ProjectFiles before;
            internal Held(ProjectFiles files) { before = held; held = files; }
            public void Dispose() => held = before;
        }

        // The project as read for this asset; null when the read must go over every file.
        static ProjectFiles For(string assetGuid) => held != null && held.Covers(assetGuid) ? held : null;
    }
}
