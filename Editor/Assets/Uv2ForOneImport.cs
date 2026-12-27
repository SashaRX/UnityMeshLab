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
        static readonly Dictionary<string, Request> waiting = new Dictionary<string, Request>(StringComparer.Ordinal);

        // Removed from the queue means the import ran. Only the caller knows whether it can discard its working meshes.
        internal sealed class Request
        {
            internal readonly List<MeshUv2Entry> entries;
            internal readonly bool byName;
            internal bool applied;

            internal Request(List<MeshUv2Entry> entries, bool byName)
            {
                this.entries = new List<MeshUv2Entry>(entries);
                this.byName = byName;
            }
        }

        /// <summary>The next import of the model at <paramref name="path"/> shows <paramref name="entries"/>; none or empty takes back what waits.</summary>
        internal static Request Give(string path, List<MeshUv2Entry> entries, bool byName = true)
        {
            if (string.IsNullOrEmpty(path)) return null;
            if (entries == null || entries.Count == 0)
            {
                waiting.Remove(path);
                return null;
            }
            var request = new Request(entries, byName);
            waiting[path] = request;
            return request;
        }

        internal static bool Waits(string path) => !string.IsNullOrEmpty(path) && waiting.ContainsKey(path);

        /// <summary>After a batch of imports (PrepareOnImportWatcher): each model that had a UV2 waiting takes it.</summary>
        internal static void AfterImports(IEnumerable<string> imported)
        {
            if (waiting.Count == 0) return;
            foreach (string path in imported)
            {
                if (string.IsNullOrEmpty(path) || !waiting.TryGetValue(path, out var request) || ReadAsTheFileHasIt(path)) continue;
                waiting.Remove(path);
                // One model's failure is its own: the others still take theirs, and so do the other listeners of the import.
                try
                {
                    request.applied = Put(path, request.entries, request.byName);
                    if (request.applied && request.byName) UvTransferTriedImports.Shown(path);
                }
                catch (Exception error) { UvtLog.Error($"[UV2] '{path}': the new UV2 could not be put on the model: {error}"); }
            }
        }

        // An import that reads the file as it is, on the way to the one the UV2 waits for.
        static bool ReadAsTheFileHasIt(string path) =>
            Uv2AssetPostprocessor.bypassPaths.Contains(path) || Uv2AssetPostprocessor.uvInputPaths.Contains(path);

        /// <summary>
        /// Puts <paramref name="entries"/> on the meshes of the model at <paramref name="path"/> as they were imported;
        /// true when every requested mesh took its UV2. A rebuilt FBX may have new names, so it keeps fingerprint fallback.
        /// </summary>
        internal static bool Put(string path, List<MeshUv2Entry> entries, bool byName = true)
        {
            var root = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (root == null || entries == null || entries.Count == 0) return false;
            // A try reads and imports the same file. An unselected mesh (including collision) can have
            // exactly the same fingerprint as the selected one. It must not take that mesh's UV2.
            var staged = byName ? new List<(Mesh target, Mesh copy)>() : null;
            int put = 0;
            var data = ScriptableObject.CreateInstance<Uv2DataAsset>();
            try
            {
                data.entries = entries;
                var meshes = Uv2AssetPostprocessor.MeshesOf(root);
                if (byName && !SelectRequested(meshes, entries)) return false;
                foreach (var mesh in meshes)
                {
                    if (PutOn(mesh, data, staged)) put++;
                    else if (byName) return false;
                }
                // A restart has no second import to undo a partly restored model. Validate all copies first.
                if (staged != null)
                    foreach (var pair in staged) Commit(pair.target, pair.copy);
            }
            finally
            {
                if (staged != null)
                    foreach (var pair in staged) Object.DestroyImmediate(pair.copy);
                Object.DestroyImmediate(data);
            }
            if (put > 0) UvtLog.Info($"[UV2] '{path}': the new UV2 is on {MeshValidation.Plural(put, "mesh", "meshes")} until the model is imported again.");
            return put > 0;
        }

        // One entry per distinct mesh. Two nodes referencing the same mesh are already deduplicated by MeshesOf.
        static bool SelectRequested(List<Mesh> meshes, List<MeshUv2Entry> entries)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in entries)
                if (string.IsNullOrEmpty(entry?.meshName) || !names.Add(entry.meshName)) return false;
            meshes.RemoveAll(mesh => !names.Contains(mesh.name));
            return meshes.Count == names.Count && names.SetEquals(meshes.Select(mesh => mesh.name));
        }

        static void Commit(Mesh mesh, Mesh copy)
        {
            var flags = mesh.hideFlags;
            EditorUtility.CopySerialized(copy, mesh);
            mesh.hideFlags = flags | HideFlags.DontUnloadUnusedAsset;
            EditorUtility.ClearDirty(mesh);
        }

        static bool PutOn(Mesh mesh, Uv2DataAsset data, List<(Mesh target, Mesh copy)> staged)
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
                // Rebuilt files keep best-effort replay and only one temporary mesh at a time.
                if (staged == null) Commit(mesh, copy);
                else
                {
                    staged.Add((mesh, copy));
                    copy = null; // The caller now owns it.
                }
                return true;
            }
            finally { if (copy != null) Object.DestroyImmediate(copy); }
        }
    }
}
