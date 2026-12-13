// ImportMarks.cs — what the editor tells the model postprocessor (Uv2AssetPostprocessor) about the next
// import of a model: bypass it, skip its sidecar (the FBX was overwritten), let it manage the import
// settings, replay UV2 once from entries handed over in memory.
//
// With Parallel Import on (Project Settings ▸ Editor ▸ Asset Pipeline), Unity imports models in import
// worker processes, each with its own domain: a static set the editor fills is empty there, and the
// postprocessor would run as if no mark was given (a stale sidecar replayed over a UV1 just written, a
// raw read that is not raw). So a mark is a file under Library/, which every process of the project
// sees: the editor writes it before the import, the postprocessor reads it, and whoever takes it
// (a one-shot mark consumed by the import, the owner after the import) deletes it. A domain reload of
// the main editor drops the marks, as it dropped the static sets before.

using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>A set of model paths marked for their next import, kept where an import worker sees it.</summary>
    internal sealed class ImportMarks : IEnumerable<string>
    {
        const string RootFolder = "MeshLab/ImportMarks";
        const string Extension = ".txt";

        readonly string kind;

        internal ImportMarks(string kind) => this.kind = kind;

        /// <summary>Library/MeshLab/ImportMarks, shared by the editor and its import workers.</summary>
        internal static string Root => Path.Combine(Path.GetDirectoryName(Application.dataPath) ?? ".", "Library", RootFolder);

        string Folder => Path.Combine(Root, kind);

        string FileOf(string path) => Path.Combine(Folder, Hash128.Compute(path) + Extension);

        /// <summary>Marks <paramref name="path"/>; false when it was marked already. Throws when the mark cannot be written.</summary>
        internal bool Add(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            string file = FileOf(path);
            if (File.Exists(file)) return false;
            Directory.CreateDirectory(Folder);
            // Whole or not at all: a worker reading it meanwhile never sees half a mark.
            WholeFile.WriteAllText(file, path);
            return true;
        }

        /// <summary>Takes the mark of <paramref name="path"/> away; false when it had none.</summary>
        internal bool Remove(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            string file = FileOf(path);
            try
            {
                if (!File.Exists(file)) return false;
                File.Delete(file);
                return true;
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                // Another process took it meanwhile, or the file is held: the mark is as good as gone for this import.
                UvtLog.Verbose($"[Import] The '{kind}' mark of '{path}' could not be removed: {error.Message}");
                return false;
            }
        }

        internal bool Contains(string path) => !string.IsNullOrEmpty(path) && File.Exists(FileOf(path));

        internal void Clear() => DeleteFolder(Folder);

        public IEnumerator<string> GetEnumerator()
        {
            var paths = new List<string>();
            string[] files;
            // The folder taken away meanwhile (a Clear, the reload's sweep): no marks.
            try { files = Directory.Exists(Folder) ? Directory.GetFiles(Folder, "*" + Extension) : Array.Empty<string>(); }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException) { files = Array.Empty<string>(); }
            foreach (string file in files)
            {
                string path = ReadText(file);
                if (!string.IsNullOrEmpty(path)) paths.Add(path);
            }
            return paths.GetEnumerator();
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        static string ReadText(string file)
        {
            try { return File.ReadAllText(file); }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException) { return null; }
        }

        static void DeleteFolder(string folder)
        {
            try { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                UvtLog.Warn($"[Import] Old import marks under '{folder}' could not be removed: {error.Message}");
            }
        }

        // A domain reload of the main editor starts with no marks, as the static sets did; an import worker's
        // domain never clears them, the editor's own are in use.
        [InitializeOnLoadMethod]
        static void AfterReload()
        {
            if (AssetDatabase.IsAssetImportWorkerProcess()) return;
            DeleteFolder(Root);
        }

        /// <summary>UV2 entries handed to the postprocessor for one import (sidecar mode off), as a file a worker reads.</summary>
        internal sealed class Entries
        {
            [Serializable]
            sealed class Stored
            {
                public string path;
                public List<MeshUv2Entry> entries;
            }

            readonly ImportMarks marks;

            internal Entries(string kind) => marks = new ImportMarks(kind);

            /// <summary>Hands <paramref name="entries"/> over for <paramref name="path"/>; none or empty takes them back.</summary>
            internal void Set(string path, List<MeshUv2Entry> entries)
            {
                if (string.IsNullOrEmpty(path)) return;
                if (entries == null || entries.Count == 0)
                {
                    marks.Remove(path);
                    return;
                }
                Directory.CreateDirectory(marks.Folder);
                WholeFile.WriteAllText(marks.FileOf(path), JsonUtility.ToJson(new Stored { path = path, entries = new List<MeshUv2Entry>(entries) }));
            }

            internal bool TryGetValue(string path, out List<MeshUv2Entry> entries)
            {
                entries = null;
                if (string.IsNullOrEmpty(path)) return false;
                string json = ReadText(marks.FileOf(path));
                if (string.IsNullOrEmpty(json)) return false;
                try
                {
                    var stored = JsonUtility.FromJson<Stored>(json);
                    if (stored == null || stored.path != path) return false;
                    entries = stored.entries;
                    return entries != null;
                }
                catch (ArgumentException error)
                {
                    UvtLog.Warn($"[Import] The UV2 handed over for '{path}' could not be read: {error.Message}");
                    return false;
                }
            }

            internal bool Remove(string path) => marks.Remove(path);

            internal bool ContainsKey(string path) => marks.Contains(path);

            internal void Clear() => marks.Clear();
        }
    }
}
