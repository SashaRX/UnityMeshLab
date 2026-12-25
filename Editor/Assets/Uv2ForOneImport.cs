// Uv2ForOneImport.cs — a UV2 that no file holds, put on a model's imported meshes until the model is imported again: Try UV2
// on the Model, Prepare's UV2 step with the sidecars off, a rebuilt FBX that another package may unwrap anew on its import.
//
// It is handed over before the import (Give) and put on the meshes right after it, on the main thread, by the all-assets
// callback (PrepareOnImportWatcher), wherever Unity imported the model, in the editor or in an import worker. So a project
// without sidecars needs no postprocessor of ours in its models' import, which would import every model of the project again
// as Mesh Lab comes (Uv2AssetPostprocessor says why).
//
// The meshes are changed as Unity holds them, not in its import cache. They are kept loaded (DontUnloadUnusedAsset), or
// Unity would drop them with the scene and read them again without the UV2, and are not marked as changed: there is no file
// to save them to. An import of the model reads them anew. A restart of the editor does too, and what was tried is put on
// them again then (UvTransferTriedImports.PutBackSteps).

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SashaRX.MeshLab
{
    internal static class Uv2ForOneImport
    {
        // By the model's path. The main editor's own: a domain reload drops what waits, as it stops who waits for it.
        static readonly Dictionary<string, List<MeshUv2Entry>> waiting = new Dictionary<string, List<MeshUv2Entry>>(StringComparer.Ordinal);

        /// <summary>The next import of the model at <paramref name="path"/> shows <paramref name="entries"/>; none or empty takes back what waits.</summary>
        internal static void Give(string path, List<MeshUv2Entry> entries)
        {
            if (string.IsNullOrEmpty(path)) return;
            if (entries == null || entries.Count == 0) waiting.Remove(path);
            else waiting[path] = new List<MeshUv2Entry>(entries);
        }

        internal static bool Waits(string path) => !string.IsNullOrEmpty(path) && waiting.ContainsKey(path);

        /// <summary>After a batch of imports (PrepareOnImportWatcher): each model that had a UV2 waiting takes it.</summary>
        internal static void AfterImports(IEnumerable<string> imported)
        {
            if (waiting.Count == 0) return;
            foreach (string path in imported.Where(path => Waits(path) && !ReadAsTheFileHasIt(path)).ToList())
            {
                var entries = waiting[path];
                waiting.Remove(path);
                // One model's failure is its own: the others still take theirs, and so do the other listeners of the import.
                try { Put(path, entries); }
                catch (Exception error) { UvtLog.Error($"[UV2] '{path}': the new UV2 could not be put on the model: {error}"); }
            }
        }

        // An import that reads the file as it is, on the way to the one the UV2 waits for.
        static bool ReadAsTheFileHasIt(string path) =>
            Uv2AssetPostprocessor.bypassPaths.Contains(path) || Uv2AssetPostprocessor.uvInputPaths.Contains(path);

        /// <summary>
        /// Puts <paramref name="entries"/> on the meshes of the model at <paramref name="path"/> as they were imported;
        /// how many took theirs. Never twice after one import: an entry fits the mesh as the file gives it.
        /// </summary>
        internal static int Put(string path, List<MeshUv2Entry> entries)
        {
            var root = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (root == null || entries == null || entries.Count == 0) return 0;
            // An asset object of no file, for this call alone: Unity keeps one that nothing destroys.
            var data = ScriptableObject.CreateInstance<Uv2DataAsset>();
            int put = 0;
            try
            {
                data.entries = entries;
                foreach (var mesh in Uv2AssetPostprocessor.MeshesOf(root))
                    if (PutOn(mesh, data)) put++;
            }
            finally { Object.DestroyImmediate(data); }
            if (put > 0) UvtLog.Info($"[UV2] '{path}': the new UV2 is on {MeshValidation.Plural(put, "mesh", "meshes")} until the model is imported again.");
            return put;
        }

        // The entry goes on a readable copy, which then takes the imported mesh's place in the same object: the scenes and
        // prefabs keep their reference, and a model with Read/Write off takes its UV2 too.
        static bool PutOn(Mesh mesh, Uv2DataAsset data)
        {
            if (!mesh.isReadable && (mesh.blendShapeCount > 0 || mesh.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.BlendIndices)))
            {
                // Their bones and shapes are not in what the editor gives of such a mesh.
                UvtLog.Warn($"[UV2] '{mesh.name}' has bones or blend shapes and Read/Write off: turn on Read/Write in its model's import settings to put a UV2 on it.");
                return false;
            }
            var copy = mesh.isReadable ? Object.Instantiate(mesh) : MeshAccess.ReadableCopy(mesh);
            try
            {
                copy.name = mesh.name;
                if (Uv2AssetPostprocessor.ApplyEntries(new[] { copy }, data).applied == 0) return false;
                var flags = mesh.hideFlags;
                EditorUtility.CopySerialized(copy, mesh);
                mesh.hideFlags = flags | HideFlags.DontUnloadUnusedAsset;
                EditorUtility.ClearDirty(mesh);
                return true;
            }
            finally { Object.DestroyImmediate(copy); }
        }
    }
}
