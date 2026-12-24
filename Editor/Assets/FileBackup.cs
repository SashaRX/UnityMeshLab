// FileBackup.cs — the files a write of the model's FBX changes on disk, copied as they were just before it.
//
// A write of reStruct (names and hierarchy, a removed node, a merge, a split, a baked scale) changes files Unity's Undo
// cannot bring back: the FBX and its .meta, the sidecar, and the scenes and prefabs the rebind rewrites (what they set on
// a removed node taken out of them), and a scene saved so that the rebind can rewrite it. Nothing of that is refused:
// each of those files is copied here, once, the moment before it is first written, so the write can be undone by hand.
//
// A backup is a folder under Library/MeshLab/Backups/ named by its time and model: files/ mirrors the project's paths,
// README.txt lists each file, what the write changed and how to put the files back. The newest KeepCount are kept.
//
// Begin opens a backup and makes it the current one of the thread that opened it (the main thread's write): Keep, called
// by the code that writes a file, copies into the current backup and does nothing when there is none. Add copies into a
// given backup from any thread (a worker copies a large scene before the main thread saves it).
//
// A command that prepares many models (prepare.apply) makes one backup of its own for all of them. While it runs, what any
// other backup keeps goes into that one too (Collect), so that everything the command changed is in one folder, whatever
// is pruned here meanwhile.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal sealed class FileBackup : IDisposable
    {
        internal const string FolderName = "Library/MeshLab/Backups";
        // The prefabs an edit of Cleanup or LOD Setup saves, apart: each rename there is a save, and many of them would push
        // the backups of an FBX out.
        internal const string PrefabFolderName = "Library/MeshLab/PrefabBackups";
        internal const int KeepCount = 30;

        [ThreadStatic] static FileBackup current;
        // A backup handed from one stage of a write to the next (the scenes copied before their save, then the write itself):
        // the next Begin for the same model goes on in it instead of a new folder.
        [ThreadStatic] static FileBackup carried;
        // The backup that holds every other's files too while a command's run goes on; read on the workers that copy.
        static volatile FileBackup collecting;

        /// <summary>The folder of the last backup that kept a file, for the tab's Show Backup; null before any.</summary>
        internal static string Last { get; private set; }

        readonly string projectRoot, folder, what, model;
        // The folder it stands in beside the others of its kind.
        readonly string among;
        // A folder of its owner's, not one among the backups.
        readonly bool apart;
        readonly DateTime started;
        FileBackup outer;
        bool isCurrent;
        // Went on from an earlier stage that already changed files (scenes saved): a refusal later keeps what it holds.
        bool keepOnDiscard;
        // Each file kept, by its full path: the project-relative path it was at and the copy, or null when it did not exist.
        readonly Dictionary<string, (string path, string copy)> kept = new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase);
        readonly List<string> notes = new List<string>();
        readonly List<string> failures = new List<string>();
        bool disposed;

        FileBackup(string what, string model, string projectRoot, string at = null, string among = FolderName)
        {
            this.among = among;
            this.what = what;
            this.model = model;
            this.projectRoot = Path.GetFullPath(projectRoot ?? Path.Combine(Application.dataPath, ".."));
            started = DateTime.Now;
            if (at != null)
            {
                folder = Path.Combine(this.projectRoot, at);
                apart = true;
                return;
            }
            string name = Safe(Path.GetFileNameWithoutExtension(model ?? "") ?? "");
            string stamp = started.ToString("yyyyMMdd-HHmmss-fff");
            string root = Path.Combine(this.projectRoot, among);
            folder = FreeFolder(root, string.IsNullOrEmpty(name) ? stamp : stamp + "-" + name);
        }

        // The folder of that name, or with -2, -3, ... after it while one of the name is there.
        static string FreeFolder(string root, string name)
        {
            string path = Path.Combine(root, name);
            int n = 2;
            while (Directory.Exists(path))
            {
                path = Path.Combine(root, name + "-" + n);
                n++;
            }
            return path;
        }

        static void MakeCurrent(FileBackup backup)
        {
            backup.outer = current;
            current = backup;
            backup.isCurrent = true;
        }

        static void LeaveCurrent(FileBackup backup)
        {
            if (!backup.isCurrent) return;
            backup.isCurrent = false;
            if (ReferenceEquals(current, backup)) current = backup.outer;
            backup.outer = null;
        }

        static void Kept(string folder) => Last = folder;

        /// <summary>
        /// A backup for one write, current on this thread until disposed (an outer one is current again after it). What it
        /// kept is described in its README when it is disposed; a backup that kept nothing leaves no folder.
        /// </summary>
        internal static FileBackup Begin(string what, string modelPath, string projectRoot = null)
        {
            var backup = carried;
            carried = null;
            if (backup != null && (backup.disposed || !string.Equals(backup.model, modelPath, StringComparison.Ordinal)))
            {
                backup.Dispose();
                backup = null;
            }
            if (backup != null)
            {
                backup.keepOnDiscard = true;
                backup.AddNote(what + ":");
            }
            backup ??= new FileBackup(what, modelPath, projectRoot);
            MakeCurrent(backup);
            return backup;
        }

        /// <summary>
        /// A backup filled through <see cref="Add"/> alone, from any thread: never the current one. <paramref name="at"/>: a
        /// folder of its owner's instead of one among the backups, which its owner drops when it is old.
        /// </summary>
        internal static FileBackup Detached(string what, string modelPath, string projectRoot = null, string at = null)
            => new FileBackup(what, modelPath, projectRoot, at);

        /// <summary>
        /// A backup of the prefab at <paramref name="prefabPath"/>, copied now, before an edit saves it: never the current
        /// one, among the prefabs' own backups. Dispose keeps it, Discard drops it when nothing was saved.
        /// </summary>
        internal static FileBackup OfPrefab(string what, string prefabPath, string projectRoot = null)
        {
            var backup = new FileBackup(what, prefabPath, projectRoot, among: PrefabFolderName);
            backup.Add(prefabPath);
            return backup;
        }

        /// <summary>
        /// Hands <paramref name="backup"/> to the next <see cref="Begin"/> for its model on this thread, so a write in two
        /// stages (scenes saved, then the FBX and the rebind) keeps one backup with every file as it was before the first.
        /// </summary>
        internal static void Carry(FileBackup backup)
        {
            if (carried != null && !ReferenceEquals(carried, backup)) carried.Dispose();
            carried = backup;
        }

        /// <summary>
        /// Ends a hand-over: the backup, if no Begin took it, is closed as it is (its README written). One that was taken is
        /// its write's to close, which may still be running (the window closed meanwhile).
        /// </summary>
        internal static void EndCarry(FileBackup backup)
        {
            if (!ReferenceEquals(carried, backup)) return;
            carried = null;
            backup?.Dispose();
        }

        /// <summary>
        /// Every file any backup keeps from now on goes into <paramref name="backup"/> too, until that one is closed, or with
        /// null until now. Its README is written again with each: the editor may not live to close it.
        /// </summary>
        internal static void Collect(FileBackup backup) => collecting = backup;

        /// <summary>The current backup of this thread, or null.</summary>
        internal static FileBackup Current => current;

        /// <summary>Copies <paramref name="path"/> (and its .meta) into the current backup before it is written; nothing without one.</summary>
        internal static void Keep(string path) => current?.Add(path);

        /// <summary>Notes a line of what the write changed into the current backup's README; nothing without one.</summary>
        internal static void Note(string line) => current?.AddNote(line);

        /// <summary>The backup's folder (made when the first file is kept).</summary>
        internal string Folder => folder;

        /// <summary>The project-relative paths of the files kept, in the order they were kept.</summary>
        internal IReadOnlyList<string> KeptFiles() { lock (kept) return kept.Values.Select(k => k.path).ToList(); }

        /// <summary>The files that could not be copied, with the reason: they are written all the same.</summary>
        internal IReadOnlyList<string> CopyFailures() { lock (kept) return failures.ToList(); }

        internal bool Any { get { lock (kept) return kept.Count > 0; } }

        /// <summary>Whether the file at <paramref name="path"/> itself was copied, not only its .meta.</summary>
        internal bool HasCopyOf(string path)
        {
            lock (kept) return kept.TryGetValue(FullOf(path), out var file) && file.copy != null;
        }

        string FullOf(string path) => Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(projectRoot, path));

        /// <summary>
        /// Copies the file as it is now, once: a second call for the same file keeps the first copy, the file as it was
        /// before the write. Its .meta goes with it. A file that does not exist yet is noted (a restore deletes it). A copy
        /// that fails is noted and the write goes on.
        /// </summary>
        internal void Add(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            string full = FullOf(path);
            bool isNew = AddOne(full);
            if (!full.EndsWith(".meta", StringComparison.OrdinalIgnoreCase)) isNew |= AddOne(full + ".meta");
            var all = collecting;
            if (all == null) return;
            if (!ReferenceEquals(all, this)) all.TakeFromAnother(full);
            else if (isNew) all.WriteReadme();
        }

        // Of the files that came here through other backups: each as the last write that kept it left it, null while it goes on.
        readonly Dictionary<string, (long length, DateTime time)?> followed = new Dictionary<string, (long length, DateTime time)?>(StringComparer.OrdinalIgnoreCase);

        void TakeFromAnother(string full)
        {
            lock (kept)
                if (!kept.ContainsKey(full)) followed[full] = null;
            Add(full);
        }

        static (long length, DateTime time)? StampOf(string file)
        {
            var info = new FileInfo(file);
            return info.Exists ? (info.Length, info.LastWriteTimeUtc) : ((long, DateTime)?)null;
        }

        // Whether the file was not kept yet.
        bool AddOne(string full)
        {
            string relative = Relative(full);
            lock (kept)
            {
                if (disposed || kept.ContainsKey(full)) return false;
                if (!File.Exists(full))
                {
                    // New with the write (a sidecar made, its .meta with it): to restore, it is deleted.
                    kept[full] = (relative, null);
                    return true;
                }
                string copy = Path.Combine(folder, "files", relative.Replace('/', Path.DirectorySeparatorChar));
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(copy));
                    File.Copy(full, copy, true);
                    kept[full] = (relative, copy);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    failures.Add($"'{relative}' could not be copied ({ex.Message})");
                }
                return true;
            }
        }

        internal void AddNote(string line)
        {
            if (string.IsNullOrEmpty(line)) return;
            lock (kept) notes.Add(line);
        }

        // The path under the project as the project names it; a file outside it under outside/ by its full path.
        string Relative(string full)
        {
            string root = projectRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                return full.Substring(root.Length).Replace('\\', '/');
            return "outside/" + Safe(full.Replace(':', '_')).Replace('\\', '/');
        }

        static string Safe(string name)
        {
            var invalid = new HashSet<char>(Path.GetInvalidFileNameChars().Where(c => c != '/' && c != '\\'));
            var text = new StringBuilder(name.Length);
            foreach (char c in name) text.Append(invalid.Contains(c) ? '_' : c);
            return text.ToString();
        }

        /// <summary>The README of the backup: when, what, each file and how to put it back.</summary>
        internal string Readme()
        {
            lock (kept)
            {
                var text = new StringBuilder();
                text.AppendLine($"Mesh Lab backup, {started:yyyy-MM-dd HH:mm:ss}: {what}");
                if (!string.IsNullOrEmpty(model)) text.AppendLine($"Model: {model}");
                text.AppendLine();
                text.AppendLine("The files as they were just before the write (under files/, by their paths in the project):");
                foreach (var (path, copy) in kept.Values.OrderBy(k => k.path, StringComparer.Ordinal))
                    text.AppendLine(copy != null ? "  " + path : $"  {path}  (did not exist before the write: delete it to restore)");
                if (failures.Count > 0)
                {
                    text.AppendLine();
                    text.AppendLine("Not copied (written all the same):");
                    foreach (string failure in failures) text.AppendLine("  " + failure);
                }
                if (notes.Count > 0)
                {
                    text.AppendLine();
                    text.AppendLine("What the write did:");
                    foreach (string note in notes) text.AppendLine("  " + note);
                }
                text.AppendLine();
                text.AppendLine("To undo the write: close the scenes listed above in Unity (or Unity itself), copy every file under files/ over");
                text.AppendLine("the project, keeping its path (the .meta files too: they hold the model's mesh IDs), delete the files marked");
                text.AppendLine("as new, then go back to Unity, which imports them. Scenes and prefabs then hold the model as before the write.");
                return text.ToString();
            }
        }

        /// <summary>
        /// Writes the README of what is kept so far: a backup whose write is long says how to put its files back also when the
        /// editor ends before the write does. File work alone: any thread. False when it could not be written.
        /// </summary>
        internal bool WriteReadme()
        {
            if (!Any && CopyFailures().Count == 0) return true;
            try
            {
                Directory.CreateDirectory(folder);
                WholeFile.WriteAllText(Path.Combine(folder, "README.txt"), Readme());
                return true;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                UvtLog.Warn($"[Backup] {what}: the backup's README could not be written in '{folder}' ({ex.Message})");
                return false;
            }
        }

        /// <summary>Writes the README of a backup that kept anything, drops the oldest backups past <see cref="KeepCount"/>.</summary>
        public void Dispose()
        {
            lock (kept)
            {
                if (disposed) return;
                disposed = true;
            }
            LeaveCurrent(this);
            LeaveCollecting(this);
            if (!Any && failures.Count == 0) return;
            if (HandedOver()) return;
            if (!WriteReadme()) return;
            Kept(folder);
            UvtLog.Info($"[Backup] {what}: {kept.Count} file(s) as they were before the write kept in '{folder}' (README.txt says how to put them back)");
            foreach (string failure in failures) UvtLog.Warn($"[Backup] {what}: {failure}; the write went on without its copy");
            if (apart) return;
            // The oldest backups go on a worker: a backup can hold a scene of many megabytes, and deleting folders
            // is file work alone, which the editor need not wait for. The newest are kept by name, this one among them.
            string root = Path.Combine(projectRoot, among);
            System.Threading.Tasks.Task.Run(() => Prune(root, KeepCount));
        }

        // While a run's backup collects every file, this one is a second copy of what that one has: it leaves its notes there and
        // goes, or a run over many models would push the older backups out. It stays when it holds a file in a state the run's
        // has not: a scene the person saved between two writes.
        bool HandedOver()
        {
            var all = collecting;
            if (all == null || failures.Count > 0) return false;
            string another = all.NotHeld(kept, out bool known);
            all.LeftAs(kept.Keys);
            if (another != null)
            {
                if (known) all.AddNote($"'{another}' was saved by hand during the run: as it was then, it is in '{Relative(folder)}'.");
                all.WriteReadme();
                return false;
            }
            foreach (string note in notes) all.AddNote(note);
            all.WriteReadme();
            System.Threading.Tasks.Task.Run(() => DeleteFolder(folder));
            return true;
        }

        // The first of another backup's files that is not here as it is there; null when all are. One this backup copied itself
        // counts as it is: the run's steps have changed it since. One that came through another backup is held as it was before
        // the first write; a later write has to have found it so, or as the write before left it.
        string NotHeld(IReadOnlyDictionary<string, (string path, string copy)> files, out bool known)
        {
            known = true;
            lock (kept)
                foreach (var file in files)
                {
                    known = kept.TryGetValue(file.Key, out var mine);
                    if (!known) return file.Value.path;
                    if (file.Value.copy == null || !followed.TryGetValue(file.Key, out var left)) continue;
                    var found = StampOf(file.Value.copy);
                    if (found != left && (mine.copy == null || found != StampOf(mine.copy))) return file.Value.path;
                }
            return null;
        }

        void LeftAs(IEnumerable<string> files)
        {
            lock (kept)
                foreach (string file in files)
                    if (followed.ContainsKey(file)) followed[file] = StampOf(file);
        }

        static void DeleteFolder(string folder)
        {
            try { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                // A file of it is open in another program: the folder stays, with nothing lost by it.
            }
        }

        static void LeaveCollecting(FileBackup backup)
        {
            if (ReferenceEquals(collecting, backup)) collecting = null;
        }

        /// <summary>Drops the backup of a write that wrote nothing after all: no folder, no README.</summary>
        internal void Discard()
        {
            // Files changed by an earlier stage (scenes saved) stay changed: their copies stay too.
            if (keepOnDiscard)
            {
                LeaveCurrent(this);
                Dispose();
                return;
            }
            lock (kept)
            {
                if (disposed) return;
                disposed = true;
            }
            LeaveCurrent(this);
            LeaveCollecting(this);
            DeleteFolder(folder);
        }

        // The newest backups kept, by their names (which begin with their time).
        internal static void Prune(string root, int keep)
        {
            if (!Directory.Exists(root)) return;
            foreach (string old in Directory.GetDirectories(root).OrderByDescending(d => Path.GetFileName(d), StringComparer.Ordinal).Skip(keep)) DeleteFolder(old);
        }
    }
}
