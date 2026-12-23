using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    // Read from a fresh Unity import, not from buffers that were already quantized.
    // Only explicit UV stage actions call this; selection and package installation do not.
    internal static class UvTransferInputPreparation
    {
        internal static List<string> FindPaths(IEnumerable<MeshEntry> entries)
        {
            var paths = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in entries)
            {
                if (entry == null || !entry.include || !entry.fbxMesh) continue;
                string path = AssetDatabase.GetAssetPath(entry.fbxMesh);
                if (AssetImporter.GetAtPath(path) is ModelImporter importer && NeedsPreparation(importer))
                    paths.Add(path);
            }
            return paths.OrderBy(p => p, StringComparer.Ordinal).ToList();
        }

        static bool NeedsPreparation(ModelImporter importer) =>
            importer.meshCompression != ModelImporterMeshCompression.Off
            || importer.meshOptimizationFlags != 0 || importer.weldVertices;

        sealed class Binding
        {
            internal MeshEntry entry;
            internal string path, name;
            internal long id;
            internal Mesh mesh;
        }

        /// <summary>
        /// A reimport of <paramref name="paths"/> in the steps of a job (<see cref="ModelReimport"/>): made with the
        /// entries bound and the sidecar replay off, <see cref="PrepareImporter"/> for each model in the step of the
        /// models' import, <see cref="Finish"/> once every model is imported; dispose it whatever the end.
        /// </summary>
        internal sealed class Batch : IDisposable
        {
            readonly List<Binding> bindings;
            readonly List<string> bypassed = new List<string>();
            readonly HashSet<string> reached = new HashSet<string>(StringComparer.Ordinal);

            internal Batch(List<MeshEntry> entries, List<string> paths)
            {
                bindings = Bindings(entries, paths);
                foreach (string path in paths)
                    if (Uv2AssetPostprocessor.bypassPaths.Add(path)) bypassed.Add(path);
            }

            /// <summary>The model's import settings set and written; its import follows in the same step.</summary>
            internal void PrepareImporter(string path)
            {
                // Counted before the import: one that throws may still have replaced the meshes.
                reached.Add(path);
                SetImporter(path);
            }

            /// <summary>The entries bound to the new import, once every model is imported.</summary>
            internal void Finish() => Rebind(bindings);

            /// <summary>
            /// After a cancel or a failure: the entries of the models already imported bound to their
            /// new meshes (the old ones are gone), each that can be; the models not reached keep theirs.
            /// </summary>
            internal void FinishReached()
            {
                foreach (var binding in bindings)
                {
                    if (!reached.Contains(binding.path)) continue;
                    var mesh = SceneEditRegistry.FindImported(binding.path, binding.id, binding.name);
                    if (!mesh)
                    {
                        UvtLog.Warn($"[UV Input] Cannot rebind '{binding.name}' in '{binding.path}' after the stop. Run Setup again.");
                        continue;
                    }
                    Rebind(binding.entry, mesh);
                }
            }

            public void Dispose()
            {
                foreach (string path in bypassed) Uv2AssetPostprocessor.bypassPaths.Remove(path);
                bypassed.Clear();
            }
        }

        static List<Binding> Bindings(List<MeshEntry> entries, List<string> paths)
        {
            var changed = new HashSet<string>(paths, StringComparer.Ordinal);
            var bindings = new List<Binding>();
            foreach (var entry in entries)
            {
                if (entry == null || !entry.fbxMesh) continue;
                string path = AssetDatabase.GetAssetPath(entry.fbxMesh);
                if (!changed.Contains(path)) continue;
                if (!AssetDatabase.TryGetGUIDAndLocalFileIdentifier(entry.fbxMesh, out string _, out long id))
                    throw new InvalidOperationException($"Cannot identify UV input '{entry.fbxMesh.name}' in '{path}'.");
                bindings.Add(new Binding { entry = entry, path = path, name = entry.fbxMesh.name, id = id });
            }
            return bindings;
        }

        static void SetImporter(string path)
        {
            var importer = AssetImporter.GetAtPath(path) as ModelImporter;
            if (importer == null) throw new InvalidOperationException($"UV input importer disappeared: '{path}'.");
            Remember(path, importer);
            UvtLog.Info($"[UV Input] Reimport '{path}': compression {importer.meshCompression} → Off, "
                + $"optimization {importer.meshOptimizationFlags} → None, weld {importer.weldVertices} → false.");
            importer.meshCompression = ModelImporterMeshCompression.Off;
            importer.meshOptimizationFlags = 0;
            importer.weldVertices = false;
            AssetDatabase.WriteImportSettingsIfDirty(path);
        }

        // ── The settings turned off, to be put back when nothing came of the run ──

        // As they were before the first run of this session, by the file's GUID.
        const string TurnedOffKey = "MeshLab.UvInputImport.";

        [Serializable]
        sealed class ImportSettings
        {
            public int compression, optimization;
            public bool weld;
        }

        static void Remember(string path, ModelImporter importer)
        {
            string key = TurnedOffKey + AssetDatabase.AssetPathToGUID(path);
            // A second run finds them off already: what the first one found is what goes back.
            if (!string.IsNullOrEmpty(SessionState.GetString(key, "")) || !NeedsPreparation(importer)) return;
            SessionState.SetString(key, JsonUtility.ToJson(new ImportSettings
            {
                compression = (int)importer.meshCompression, optimization = (int)importer.meshOptimizationFlags, weld = importer.weldVertices,
            }));
        }

        static ImportSettings Remembered(string path)
        {
            string json = SessionState.GetString(TurnedOffKey + AssetDatabase.AssetPathToGUID(path), "");
            return string.IsNullOrEmpty(json) ? null : JsonUtility.FromJson<ImportSettings>(json);
        }

        /// <summary>The models of <paramref name="paths"/> whose import settings a run of this session turned off and that are still off.</summary>
        internal static List<string> TurnedOffHere(IEnumerable<string> paths) => paths.Where(path => Remembered(path) != null
            && AssetImporter.GetAtPath(path) is ModelImporter importer && !NeedsPreparation(importer)).ToList();

        /// <summary>What was turned off on the model, in the words of its Inspector.</summary>
        internal static string TurnedOffWords(string path)
        {
            var was = Remembered(path);
            if (was == null) return "";
            var words = new List<string>();
            if (was.compression != 0) words.Add("Mesh Compression (" + (ModelImporterMeshCompression)was.compression + ")");
            if (was.optimization != 0) words.Add("Optimize Mesh");
            if (was.weld) words.Add("Weld Vertices");
            return string.Join(", ", words);
        }

        /// <summary>The model's import settings as they were before the run; its import follows.</summary>
        internal static void PutBack(string path)
        {
            var was = Remembered(path);
            if (was == null || !(AssetImporter.GetAtPath(path) is ModelImporter importer)) return;
            importer.meshCompression = (ModelImporterMeshCompression)was.compression;
            importer.meshOptimizationFlags = (MeshOptimizationFlags)was.optimization;
            importer.weldVertices = was.weld;
            AssetDatabase.WriteImportSettingsIfDirty(path);
            Keep(new[] { path });
        }

        /// <summary>The settings stay as they are now: the result made with them was saved.</summary>
        internal static void Keep(IEnumerable<string> paths)
        {
            foreach (string path in paths) SessionState.EraseString(TurnedOffKey + AssetDatabase.AssetPathToGUID(path));
        }

        /// <summary>The reimport in the caller's call, every model in one batched import (batch mode, tests, a job already running).</summary>
        internal static void Reimport(List<MeshEntry> entries, List<string> paths)
        {
            var bindings = Bindings(entries, paths);

            // Old sidecar topology/UV replay must not replace the fresh file input.
            // Keep the guard until the editing scope has drained its deferred imports.
            var bypassed = new List<string>();
            try
            {
                foreach (string path in paths)
                {
                    if (Uv2AssetPostprocessor.bypassPaths.Add(path)) bypassed.Add(path);
                }
                using (new AssetDatabase.AssetEditingScope())
                {
                    foreach (string path in paths)
                    {
                        SetImporter(path);
                        AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
                    }
                }
            }
            finally
            {
                foreach (string path in bypassed) Uv2AssetPostprocessor.bypassPaths.Remove(path);
            }
            Rebind(bindings);
        }

        static void Rebind(List<Binding> bindings)
        {
            foreach (var binding in bindings)
            {
                // By local id, else by a name unique in the file: some importers regenerate
                // sub-asset ids after changing welding.
                binding.mesh = SceneEditRegistry.FindImported(binding.path, binding.id, binding.name);
                if (!binding.mesh)
                    throw new InvalidOperationException($"Cannot uniquely rebind UV input '{binding.name}' in '{binding.path}'. Run Setup again.");
                if (!(AssetImporter.GetAtPath(binding.path) is ModelImporter importer) || NeedsPreparation(importer))
                    throw new InvalidOperationException($"UV input '{binding.path}' is still compressed or optimized after reimport.");
            }
            // Resolve every binding before publishing any of them. Excluded entries in
            // the same FBX must also follow the replacement sub-assets.
            foreach (var binding in bindings) Rebind(binding.entry, binding.mesh);
        }

        /// <summary>
        /// Gives <paramref name="entry"/> the reimported <paramref name="imported"/> as its file
        /// reference and, while the renderer shows the imported mesh, as its working mesh and the
        /// renderer's. A scene edit (<see cref="MeshEntry.sceneEditMesh"/>) stays the renderer's
        /// mesh and the entry's baseline: the pipeline keeps working from the edited geometry, and
        /// the edit now stands for the reimported mesh.
        /// </summary>
        internal static void Rebind(MeshEntry entry, Mesh imported)
        {
            entry.fbxMesh = imported;
            if (entry.sceneEditMesh != null)
            {
                entry.originalMesh = entry.sceneEditMesh;
                SceneEditRegistry.Register(entry.meshFilter, imported, entry.sceneEditMesh);
                return;
            }
            entry.originalMesh = imported;
            if (entry.meshFilter && entry.meshFilter.sharedMesh != imported)
            {
                Undo.RecordObject(entry.meshFilter, "Prepare UV transfer input");
                entry.meshFilter.sharedMesh = imported;
                if (PrefabUtility.IsPartOfPrefabInstance(entry.meshFilter))
                    PrefabUtility.RecordPrefabInstancePropertyModifications(entry.meshFilter);
            }
        }
    }
}
