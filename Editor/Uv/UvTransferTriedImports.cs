// UvTransferTriedImports.cs — which models show a UV2 that no file holds: put on them for one import ("Try UV2 on the
// Model"), gone with the next import of the file, whoever makes it. Kept as long as the import itself, through a script
// reload and a restart of the editor, in the project's user settings: never in a file others get. What was put on each is
// kept as long, under Library/: another try of the model imports its file anew, and puts these on again beside the new ones.
// The UV2 is on the meshes as the editor holds them (Uv2ForOneImport), and an editor started again reads them from the
// import, without it: what was tried is put on them again then.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace SashaRX.MeshLab
{
    internal static class UvTransferTriedImports
    {
        const string Key = "MeshLab.TriedUv2";
        // The models the try in flight imports (GUIDs), null outside one: those imports are its own.
        static HashSet<string> trying;
        // The models' GUIDs: a file moved in the project is not imported again.
        static HashSet<string> tried;

        static HashSet<string> Tried => tried ??= new HashSet<string>(
            (EditorUserSettings.GetConfigValue(Key) ?? "").Split(new[] { '|' }, StringSplitOptions.RemoveEmptyEntries), StringComparer.Ordinal);

        /// <summary>The model file at <paramref name="path"/> shows a UV2 tried on it, saved nowhere.</summary>
        internal static bool Holds(string path)
        {
            if (Tried.Count == 0 || string.IsNullOrEmpty(path)) return false;
            string guid = AssetDatabase.AssetPathToGUID(path);
            return Tried.Contains(guid) && !SessionState.GetBool(FailedKey + guid, false);
        }

        /// <summary>Runs <paramref name="put"/>, the import that puts the UV2 on the models at <paramref name="paths"/>.</summary>
        internal static void Try(IEnumerable<string> paths, Action put)
        {
            using (Begin(paths)) put();
        }

        /// <summary>
        /// Begins a try on the models at <paramref name="paths"/>: until the scope is disposed their imports put the UV2 on
        /// them. So do those at <paramref name="alongside"/>, which the try imports with them for other work: what an earlier
        /// try put on one of these stays noted. The scope may stay open between two frames, and an import of any other model
        /// is what it always is.
        /// </summary>
        internal static IDisposable Begin(IEnumerable<string> paths, IEnumerable<string> alongside = null)
        {
            var guids = Guids(paths);
            foreach (string guid in guids)
            {
                // A failed restore keeps its file for the next restart, never for merging into a fresh try.
                if (Tried.Add(guid) || SessionState.GetBool(FailedKey + guid, false)) DeleteEntries(guid);
                SessionState.EraseBool(FailedKey + guid);
            }
            Keep();
            if (alongside != null) guids.UnionWith(Guids(alongside));
            trying = guids;
            return new TryScope();
        }

        static HashSet<string> Guids(IEnumerable<string> paths) =>
            new HashSet<string>(paths.Select(path => AssetDatabase.AssetPathToGUID(path)), StringComparer.Ordinal);

        sealed class TryScope : IDisposable
        {
            public void Dispose() => EndTry();

            static void EndTry() => trying = null;
        }

        internal static void Forget(IEnumerable<string> paths)
        {
            // Asked after every import of the project: most have no model tried.
            if (Tried.Count == 0) return;
            bool changed = false;
            foreach (string path in paths)
            {
                string guid = AssetDatabase.AssetPathToGUID(path);
                if (!Tried.Remove(guid)) continue;
                DeleteEntries(guid);
                // Another try of the model is put on it again as any other.
                SessionState.EraseBool(PutBackKey + "." + guid);
                SessionState.EraseBool(FailedKey + guid);
                changed = true;
            }
            if (changed) Keep();
        }

        // ── What was tried ──

        [Serializable]
        sealed class Stored
        {
            public List<MeshUv2Entry> entries;
        }

        static string FileOf(string guid) =>
            Path.Combine(Path.GetDirectoryName(Application.dataPath) ?? ".", "Library", "MeshLab", "TriedUv2", guid + ".json");

        /// <summary>Notes the UV2 the try in flight puts on the model at <paramref name="path"/>, mesh by mesh; nothing outside a try.</summary>
        internal static void KeepEntries(string path, List<MeshUv2Entry> entries)
        {
            if (trying == null || !Holds(path)) return;
            string file = FileOf(AssetDatabase.AssetPathToGUID(path));
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                WholeFile.WriteAllText(file, JsonUtility.ToJson(new Stored { entries = entries }));
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                UvtLog.Warn($"[Try UV2] What is tried on '{path}' could not be noted: {error.Message}. Another try takes the UV2 off the meshes it does not make anew.");
            }
        }

        /// <summary>The UV2 the model at <paramref name="path"/> shows from a try, mesh by mesh; empty when it shows none.</summary>
        internal static List<MeshUv2Entry> Entries(string path)
        {
            if (!Holds(path)) return new List<MeshUv2Entry>();
            string file = FileOf(AssetDatabase.AssetPathToGUID(path));
            try
            {
                var stored = File.Exists(file) ? JsonUtility.FromJson<Stored>(File.ReadAllText(file)) : null;
                var entries = stored?.entries ?? new List<MeshUv2Entry>();
                if (entries.Any(entry => string.IsNullOrEmpty(entry?.meshName))) return new List<MeshUv2Entry>();
                return entries;
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is ArgumentException)
            {
                UvtLog.Warn($"[Try UV2] What was tried on '{path}' could not be read: {error.Message}");
                return new List<MeshUv2Entry>();
            }
        }

        static void DeleteEntries(string guid)
        {
            string file = FileOf(guid);
            try { if (File.Exists(file)) File.Delete(file); }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                UvtLog.Verbose($"[Try UV2] '{file}' could not be removed: {error.Message}");
            }
        }

        // ── After a restart of the editor ──

        const string FailedKey = "MeshLab.TriedUv2.Failed.";
        const string PutBackKey = "MeshLab.TriedUv2.PutBack";

        [InitializeOnLoadMethod]
        static void AfterReload()
        {
            // UiLater loses its queue on a script reload. Only a finished pass can be skipped.
            if (AssetDatabase.IsAssetImportWorkerProcess() || SessionState.GetBool(PutBackKey, false)) return;
            UiLater.Run(() => PutBackNext(PutBackSteps()));
        }

        // A model an update.
        static void PutBackNext(IEnumerator<string> models)
        {
            // A try spans frames. Its intermediate raw import must stay raw until the entries are built.
            if (AdvanceRestore(models)) UiLater.Run(() => PutBackNext(models));
            else
            {
                models.Dispose();
                SessionState.SetBool(PutBackKey, true);
            }
        }

        internal static bool AdvanceRestore(IEnumerator<string> models) => trying != null || models.MoveNext();

        // Replaying a remap twice would apply it to vertices already moved by the first pass.
        internal static void Shown(string path)
        {
            if (!SessionState.GetBool(PutBackKey, false))
                SessionState.SetBool(PutBackKey + "." + AssetDatabase.AssetPathToGUID(path), true);
        }

        /// <summary>
        /// Puts what was tried on each model on it again, a model a step, each named. Only over meshes as their import has
        /// them, as an editor just started holds them.
        /// </summary>
        internal static IEnumerator<string> PutBackSteps()
        {
            foreach (string guid in Tried.ToList())
            {
                if (SessionState.GetBool(PutBackKey + "." + guid, false)) continue;
                string path = AssetDatabase.GUIDToAssetPath(guid);
                // Imported since: it shows what its file holds.
                if (!Holds(path)) continue;
                bool restored = false;
                try
                {
                    restored = Uv2ForOneImport.Put(path, Entries(path));
                    if (!restored)
                        UvtLog.Warn($"[Try UV2] Could not restore all the lightmap UVs of '{path}'. Check the model before baking.");
                }
                catch (Exception error) { UvtLog.Error($"[Try UV2] What was tried on '{path}' could not be put on it again: {error}"); }
                if (restored) SessionState.SetBool(PutBackKey + "." + guid, true);
                else SessionState.SetBool(FailedKey + guid, true);
                yield return path;
            }
        }

        static void Keep() => EditorUserSettings.SetConfigValue(Key, string.Join("|", Tried));

        /// <summary>After each batch of imports (PrepareOnImportWatcher): a file imported or deleted shows what was tried on it no more.</summary>
        internal static void AfterImports(string[] imported, string[] deleted)
        {
            Forget(trying == null ? imported : imported.Where(path => !trying.Contains(AssetDatabase.AssetPathToGUID(path))));
            Forget(deleted);
        }
    }
}
