// ModelImportBatch.cs — the files of a save written first, then imported together.
//
// A save of several FBX files (a model of several files, a run over several models) wrote and
// imported one file after another: each import a pass of the asset database of its own, one
// model at a time. With a batch the save has two stages. First every file is written: a file's
// steps run until its file is on disk and its import settings are set, then wait (Wait) while
// the next file's steps run. Then the waiting files are imported in one pass (ImportAll):
// StartAssetEditing, an import of each, StopAssetEditing, which with Parallel Import on imports
// the models side by side in Unity's import workers. Then each file's steps go on after their
// import (the scene relinked, the sidecar and the welds following the written file), in order.
//
// Until the import the save can still be taken back: each file is kept before its write (Keep),
// and a file whose steps are stopped while they wait (Cancel, an error in another file) gets its
// bytes and its .meta back, whole (WholeFile), as if it had never been written. From the import
// on, the save goes to its end. While the files wait, the editor does not import them on its own
// (auto refresh is held off); an import of a waiting file that happens anyway (an explicit
// refresh) is followed by the batch's own, with the same marks.

using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;

namespace SashaRX.MeshLab
{
    internal sealed class ModelImportBatch : IDisposable
    {
        /// <summary>A file's copy from before its write: the batch puts it back when the file's steps stop before the import.</summary>
        internal sealed class Kept
        {
            internal string path;
            internal string file;
            internal string meta;
            internal bool hadMeta;
        }

        /// <summary>A written file waiting for the batch's import.</summary>
        internal sealed class Ticket
        {
            internal readonly string path;
            internal readonly Action<string, ImportAssetOptions> import;
            internal readonly Kept kept;
            /// <summary>The file's import asked Uv2AssetPostprocessor to skip its sidecar (the FBX holds what it would replay).</summary>
            internal readonly bool overwriteMark;

            /// <summary>The import ran (or failed: <see cref="Error"/>): the file's steps go on after it.</summary>
            internal bool Over { get; set; }
            /// <summary>What the file's import threw, null when it ran.</summary>
            internal Exception Error { get; set; }
            internal bool RolledBack { get; set; }
            /// <summary>
            /// What the file's save changed beside the file (a sidecar's names) and takes back when the file is put back:
            /// run before the file and its .meta go back, so an import that the put-back runs reads them as they were.
            /// </summary>
            internal Action undo;
            /// <summary>
            /// What the file's save made beside the file (the maps it took out of it): removed once the file is back as it was.
            /// A file that could not be put back uses it still.
            /// </summary>
            internal Action putBack;

            internal Ticket(string path, Action<string, ImportAssetOptions> import, Kept kept, bool overwriteMark)
            {
                this.path = path;
                this.import = import;
                this.kept = kept;
                this.overwriteMark = overwriteMark;
            }
        }

        // Where the files are kept until the import: Library/MeshLab/SaveBatch/<batch>.
        readonly string folder = Path.Combine(Path.GetDirectoryName(UnityEngine.Application.dataPath) ?? ".", "Library", "MeshLab", "SaveBatch",
            Guid.NewGuid().ToString("N"));
        const string MetaSuffix = ".meta";

        readonly List<Ticket> tickets = new List<Ticket>();
        bool autoRefreshHeld;
        bool imported;

        /// <summary>Holds off the editor's auto refresh until the batch is disposed: a written file waits for the batch's import.</summary>
        internal ModelImportBatch()
        {
            AssetDatabase.DisallowAutoRefresh();
            autoRefreshHeld = true;
        }

        /// <summary>Files waiting for the import, not yet imported or put back.</summary>
        internal int Waiting
        {
            get
            {
                int n = 0;
                foreach (var t in tickets) if (!t.Over && !t.RolledBack) n++;
                return n;
            }
        }

        /// <summary>Whether <see cref="ImportAll"/> has run: no file waits any more, a later one is imported on its own.</summary>
        internal bool Imported => imported;

        /// <summary>
        /// Keeps <paramref name="path"/> (the file and its .meta) before its write, so the batch can put it back. A file
        /// that does not exist yet is kept as missing: putting it back deletes it.
        /// </summary>
        internal Kept Keep(string path)
        {
            var kept = new Kept { path = path };
            Directory.CreateDirectory(folder);
            string name = Hash128Of(path);
            string full = Path.GetFullPath(path);
            if (File.Exists(full))
            {
                kept.file = Path.Combine(folder, name + ".file");
                CopyWritable(full, kept.file);
            }
            string meta = full + MetaSuffix;
            if (File.Exists(meta))
            {
                kept.meta = Path.Combine(folder, name + MetaSuffix);
                CopyWritable(meta, kept.meta);
                kept.hadMeta = true;
            }
            return kept;
        }

        // The copy of a read-only file is read-only too, and Windows would neither copy over it nor delete it with the folder.
        static void CopyWritable(string file, string copy)
        {
            File.Copy(file, copy, true);
            File.SetAttributes(copy, FileAttributes.Normal);
        }

        /// <summary>
        /// The file at <paramref name="path"/> is written and waits for the batch's import, which
        /// <paramref name="import"/> runs (null: AssetDatabase.ImportAsset). Its steps wait while
        /// <see cref="Ticket.Over"/> is false, and put the file back (<see cref="RollBack"/>) when stopped before it.
        /// </summary>
        internal Ticket Wait(string path, Kept kept, Action<string, ImportAssetOptions> import = null)
        {
            if (imported) throw new InvalidOperationException("The batch's files were imported already; a file written later imports on its own.");
            var ticket = new Ticket(path, import, kept, Uv2AssetPostprocessor.fbxOverwritePaths.Contains(path));
            tickets.Add(ticket);
            return ticket;
        }

        /// <summary>
        /// Imports the waiting files in one pass of the asset database. Each file's failure is its own (its ticket's
        /// <see cref="Ticket.Error"/>); the files' sidecar marks are taken back after the pass.
        /// </summary>
        internal void ImportAll()
        {
            imported = true;
            var due = new List<Ticket>();
            foreach (var t in tickets) if (!t.Over && !t.RolledBack) due.Add(t);
            if (due.Count == 0) return;
            // An import of a waiting file meanwhile (an explicit refresh) took its one-shot mark: the batch's import has it again.
            foreach (var t in due)
                if (t.overwriteMark) Uv2AssetPostprocessor.fbxOverwritePaths.Add(t.path);
            ReleaseAutoRefresh();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                ModelImportPass.Run(due.Count == 1 ? "Unity's import of the written FBX" : $"Unity's import of {due.Count} written FBX files", due.Count, () =>
                {
                    // The copies the writes read go in this pass, not in a refresh of their own.
                    FbxTempFolder.DeleteSpent();
                    foreach (var t in due) Import(t);
                });
            }
            finally
            {
                foreach (var t in due)
                {
                    if (t.overwriteMark) Uv2AssetPostprocessor.fbxOverwritePaths.Remove(t.path);
                    t.Over = true;
                }
                UvtLog.Info(FormattableString.Invariant($"[FBX Export] {due.Count} written file(s) imported together in {clock.Elapsed.TotalSeconds:F2} s."));
            }
        }

        // One file's import inside the batch's pass; its failure is its own.
        static void Import(Ticket t)
        {
            try
            {
                if (t.import != null) t.import(t.path, ImportAssetOptions.ForceUpdate);
                else AssetDatabase.ImportAsset(t.path, ImportAssetOptions.ForceUpdate);
            }
            catch (Exception error) { t.Error = error; }
        }

        /// <summary>
        /// Puts the file of <paramref name="ticket"/> back as it was before its write (its steps stopped before the import):
        /// its bytes and its .meta, each whole, and its sidecar mark taken back.
        /// </summary>
        internal static void RollBack(Ticket ticket)
        {
            if (ticket == null || ticket.Over || ticket.RolledBack) return;
            ticket.RolledBack = true;
            Run(ticket, ticket.undo, "taking back what its save changed beside the file failed");
            if (ticket.overwriteMark) Uv2AssetPostprocessor.fbxOverwritePaths.Remove(ticket.path);
            if (PutBack(ticket.kept)) Run(ticket, ticket.putBack, "removing what its save made beside the file failed");
        }

        // The file goes back whatever happens to what stands beside it.
        static void Run(Ticket ticket, Action step, string failed)
        {
            try { step?.Invoke(); }
            catch (Exception error) { UvtLog.Error($"[FBX Export] '{ticket.path}': {failed}: {error.Message}"); }
        }

        /// <summary>
        /// Puts a kept file back (the file's own steps stopped after its write, before it waited). False when it could not
        /// be: the file holds the save, and the log says so.
        /// </summary>
        internal static bool PutBack(Kept kept)
        {
            if (kept == null) return true;
            string full = Path.GetFullPath(kept.path);
            try
            {
                if (kept.file != null) WholeFile.WriteAllBytes(full, File.ReadAllBytes(kept.file));
                else if (File.Exists(full)) File.Delete(full);
                bool settingsChanged = false;
                if (kept.hadMeta)
                {
                    byte[] meta = File.ReadAllBytes(kept.meta);
                    string metaPath = full + MetaSuffix;
                    settingsChanged = !File.Exists(metaPath) || !SameBytes(meta, File.ReadAllBytes(metaPath));
                    if (settingsChanged) WholeFile.WriteAllBytes(metaPath, meta);
                }
                // The importer the save set up (Generate Lightmap UVs off, material remaps) reads its .meta again: the file
                // is the one imported before, so this import brings back what was there.
                if (settingsChanged) AssetDatabase.ImportAsset(kept.path, ImportAssetOptions.ForceUpdate);
                UvtLog.Info($"[FBX Export] '{kept.path}' put back as it was before the save, which stopped.");
                return true;
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                UvtLog.Error($"[FBX Export] '{kept.path}' was written, and putting it back after the save stopped failed: {error.Message}. " +
                    "The file holds the save; reimport it.");
                return false;
            }
        }

        /// <summary>
        /// Whether a kept file and its .meta are on disk as they were kept: a write that stopped before its end changed
        /// nothing. A file that cannot be read is taken as changed: <see cref="PutBack"/> tries it and says why it could not.
        /// </summary>
        internal static bool Untouched(Kept kept)
        {
            string full = Path.GetFullPath(kept.path);
            try { return Same(kept.file, full) && Same(kept.meta, full + MetaSuffix); }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException) { return false; }
        }

        /// <summary>Whether <paramref name="file"/> is as <paramref name="copy"/> holds it: a null copy is of a file that was not there.</summary>
        internal static bool Same(string copy, string file)
            => copy == null || !File.Exists(file) ? copy == null && !File.Exists(file) : SameBytes(File.ReadAllBytes(copy), File.ReadAllBytes(file));

        internal static bool SameBytes(byte[] a, byte[] b)
        {
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }

        static string Hash128Of(string path) => UnityEngine.Hash128.Compute(path).ToString();

        void ReleaseAutoRefresh()
        {
            if (!autoRefreshHeld) return;
            autoRefreshHeld = false;
            AssetDatabase.AllowAutoRefresh();
        }

        public void Dispose()
        {
            // A file still waiting (its steps never ended nor stopped) is put back too: nothing imports it any more. One
            // file that cannot be put back is its own: the others are still put back, and the editor's refresh released.
            foreach (var t in tickets)
            {
                try { RollBack(t); }
                catch (Exception error)
                {
                    UvtLog.Error($"[FBX Export] '{t.path}' could not be put back after the save stopped: {error.Message}. The file holds the save; reimport it.");
                }
            }
            ReleaseAutoRefresh();
            try { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                UvtLog.Verbose($"[FBX Export] The copies kept for the save under '{folder}' could not be removed: {error.Message}");
            }
        }
    }
}
