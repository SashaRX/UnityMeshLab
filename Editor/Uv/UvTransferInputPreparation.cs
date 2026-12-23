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
                        UvtLog.Warn($"[UV Input] Cannot rebind '{binding.name}' in '{binding.path}' after the stop. Press Make Lightmap UVs again.");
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
            Remember(path, importer, generateUv2: false);
            UvtLog.Info($"[UV Input] Reimport '{path}': compression {importer.meshCompression} → Off, "
                + $"optimization {importer.meshOptimizationFlags} → None, weld {importer.weldVertices} → false.");
            importer.meshCompression = ModelImporterMeshCompression.Off;
            importer.meshOptimizationFlags = 0;
            importer.weldVertices = false;
            AssetDatabase.WriteImportSettingsIfDirty(path);
        }

        // ── The settings turned off for a new UV2, to be put back when it does not stay ──

        // As they were before the first run, by the file's GUID. In the project's user settings, as the UV2 tried on a
        // model (UvTransferTriedImports): the .meta they were turned off in outlives the session, so this does too.
        const string TurnedOffKey = "MeshLab.UvInputImport";

        [Serializable]
        sealed class ImportSettings
        {
            public string guid;
            public int compression, optimization;
            public bool weld, generateUv2;
        }

        [Serializable]
        sealed class Memory
        {
            public List<ImportSettings> models = new List<ImportSettings>();
        }

        static Memory memory;

        static List<ImportSettings> Models
        {
            get
            {
                if (memory != null) return memory.models;
                try { memory = JsonUtility.FromJson<Memory>(EditorUserSettings.GetConfigValue(TurnedOffKey) ?? "") ?? new Memory(); }
                catch (ArgumentException) { memory = new Memory(); }
                memory.models ??= new List<ImportSettings>();
                memory.models.RemoveAll(was => was == null || string.IsNullOrEmpty(was.guid));
                return memory.models;
            }
        }

        static void WriteMemory() => EditorUserSettings.SetConfigValue(TurnedOffKey, JsonUtility.ToJson(new Memory { models = Models }));

        /// <summary>
        /// Notes the settings of the model at <paramref name="path"/> that are on now and about to be turned off; with
        /// <paramref name="generateUv2"/> Generate Lightmap UVs among them.
        /// </summary>
        internal static void Remember(string path, ModelImporter importer, bool generateUv2)
        {
            generateUv2 &= importer.generateSecondaryUV;
            if (!NeedsPreparation(importer) && !generateUv2) return;
            var was = Remembered(path);
            if (was == null)
            {
                was = new ImportSettings { guid = AssetDatabase.AssetPathToGUID(path) };
                Models.Add(was);
            }
            // A second run finds most of them off already: what the first one found is what goes back, unless it was turned on since.
            if (importer.meshCompression != ModelImporterMeshCompression.Off) was.compression = (int)importer.meshCompression;
            if (importer.meshOptimizationFlags != 0) was.optimization = (int)importer.meshOptimizationFlags;
            was.weld |= importer.weldVertices;
            was.generateUv2 |= generateUv2;
            WriteMemory();
        }

        static ImportSettings Remembered(string path)
        {
            if (Models.Count == 0) return null;
            string guid = AssetDatabase.AssetPathToGUID(path);
            return string.IsNullOrEmpty(guid) ? null : Models.Find(was => was.guid == guid);
        }

        /// <summary>The models of <paramref name="paths"/> with import settings turned off here that are still off.</summary>
        internal static List<string> TurnedOffHere(IEnumerable<string> paths) => paths.Where(path => TurnedOffWords(path).Length > 0).ToList();

        /// <summary>What was turned off on the model and is still off, in the words of its Inspector; empty for nothing.</summary>
        internal static string TurnedOffWords(string path)
        {
            var was = Remembered(path);
            if (was == null || !(AssetImporter.GetAtPath(path) is ModelImporter now)) return "";
            var words = new List<string>();
            if (was.compression != 0 && now.meshCompression == ModelImporterMeshCompression.Off)
                words.Add("Mesh Compression (" + (ModelImporterMeshCompression)was.compression + ")");
            if (was.optimization != 0 && now.meshOptimizationFlags == 0) words.Add("Optimize Mesh");
            if (was.weld && !now.weldVertices) words.Add("Weld Vertices");
            if (was.generateUv2 && !now.generateSecondaryUV) words.Add("Generate Lightmap UVs");
            return string.Join(", ", words);
        }

        /// <summary>The model's import settings as they were before the run, one turned on since left as it is; its import follows.</summary>
        internal static void PutBack(string path)
        {
            var was = Remembered(path);
            if (was == null || !(AssetImporter.GetAtPath(path) is ModelImporter importer)) return;
            if (was.compression != 0 && importer.meshCompression == ModelImporterMeshCompression.Off)
                importer.meshCompression = (ModelImporterMeshCompression)was.compression;
            if (was.optimization != 0 && importer.meshOptimizationFlags == 0) importer.meshOptimizationFlags = (MeshOptimizationFlags)was.optimization;
            if (was.weld) importer.weldVertices = true;
            if (was.generateUv2) importer.generateSecondaryUV = true;
            AssetDatabase.WriteImportSettingsIfDirty(path);
            Keep(new[] { path });
        }

        /// <summary>The settings stay as they are now: the UV2 made with them is in the FBX.</summary>
        internal static void Keep(IEnumerable<string> paths)
        {
            if (Models.Count == 0) return;
            var guids = new HashSet<string>(paths.Select(path => AssetDatabase.AssetPathToGUID(path)), StringComparer.Ordinal);
            if (Models.RemoveAll(was => guids.Contains(was.guid)) > 0) WriteMemory();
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
                    throw new InvalidOperationException($"Cannot uniquely rebind UV input '{binding.name}' in '{binding.path}'. Press Make Lightmap UVs again.");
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
