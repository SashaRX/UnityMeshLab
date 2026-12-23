using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>Source-document shading exports through the shared FBX core.</summary>
    internal static class FoliageFbxExport
    {
        internal static bool Available
        {
            get
            {
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
                return true;
#else
                return false;
#endif
            }
        }

        /// <summary>
        /// Why new normals of this mesh cannot be saved into its FBX, for the user; null when they can.
        /// <paramref name="tangents"/>: the result has tangents of its own. Known before anything is calculated.
        /// </summary>
        internal static string Problem(Mesh mesh, bool tangents)
        {
            string path = AssetDatabase.GetAssetPath(mesh);
            if (string.IsNullOrEmpty(path))
                return $"'{mesh.name}' is a copy in this scene, not the mesh of a model, so its normals cannot be saved into an FBX." +
                    // Apply to Scene made it in an earlier session: which mesh it was made from is no longer known.
                    (mesh.name.EndsWith(FoliageTargetSnapshot.ResultSuffix, StringComparison.Ordinal)
                        ? " An earlier Apply to Scene made it: put the model's own mesh back into the Mesh Filter first." : "");
            string file = Path.GetFileName(path);
            if (!SidecarStore.IsFbxPath(path) || !(AssetImporter.GetAtPath(path) is ModelImporter importer))
                return $"'{mesh.name}' comes from {file}, which is no FBX, so its normals cannot be saved into one.";
            if (importer.importNormals != ModelImporterNormals.Import)
                return $"{file} takes no normals from the file (Normals = {importer.importNormals}), so new ones saved there would not be seen. " +
                    "Set Normals = Import in the model's import settings.";
            if (tangents && importer.importTangents == ModelImporterTangents.None)
                return $"{file} is imported without tangents (Tangents = None). Turn {FoliageNormalsWords.RecalculateTangents} off, " +
                    "or choose another Tangents setting in the model's import settings.";
            return null;
        }

        /// <summary>
        /// Writes the results into the FBX files they came from: all of them or none. A file that cannot be written or
        /// imported stops the save, and those written before it are put back.
        /// </summary>
        internal static string[] Overwrite(IReadOnlyList<FoliageTargetSnapshot> targets,
            Func<IReadOnlyList<string>, bool> confirm, Action<string, ImportAssetOptions> importAsset = null)
        {
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            var groups = GroupSources(targets);
            if (groups.Count == 0) throw new InvalidOperationException("No foliage results to export.");
            if (confirm == null || !confirm(groups.Keys.ToArray())) return Array.Empty<string>();
            // Validate every group before any source file is changed or imported.
            var prepared = groups.Select(group => {
                PrepareGroup(group.Key, group.Value, importAsset, out var entries, out var selection);
                return (source: group.Key, targets: group.Value, entries, selection);
            }).ToArray();
            foreach (var group in prepared) {
                group.selection.allowSourceOverwrite = true;
                if (!FbxChannelWrite.Write(group.source, group.entries, FbxExportIntent.Normals | FbxExportIntent.Tangents,
                    null, null, shadingSelection: group.selection, validationOnly: true))
                    throw new InvalidOperationException($"Foliage FBX preflight failed for '{group.source}'. No source was overwritten.");
            }
            // It holds the files' copies only: each file is imported on its own.
            using var copies = new ModelImportBatch();
            EditorApplication.LockReloadAssemblies();
            try
            {
                // Every copy is made before the first write: one that cannot be stops the save with nothing changed.
                var sources = prepared.Select(group => new OverwrittenSource
                {
                    before = copies.Keep(group.source),
                    relinks = group.targets.Select(t => (t.filter, name: t.source.name)).ToArray(),
                    selection = group.selection,
                    importer = group.selection.importAsset,
                }).ToArray();
                for (int i = 0; i < prepared.Length; i++)
                {
                    if (OverwriteSource(prepared[i].source, prepared[i].entries, sources[i])) continue;
                    var left = sources.Take(i + 1).Where(source => !PutBack(source)).Select(source => Path.GetFileName(source.before.path)).ToArray();
                    throw new InvalidOperationException(FoliageNormalsWords.OverwriteStopped(Path.GetFileName(prepared[i].source), left));
                }
                return prepared.Select(group => group.source).ToArray();
            }
            finally { EditorApplication.UnlockReloadAssemblies(); }
#else
            throw new InvalidOperationException("Install Unity FBX Exporter (com.unity.formats.fbx) to overwrite FBX.");
#endif
        }

        internal static string[] Save(IReadOnlyList<FoliageTargetSnapshot> targets, string folder, Action<string, ImportAssetOptions> importAsset = null)
        {
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            var groups = GroupSources(targets);
            if (groups.Count == 0) throw new InvalidOperationException("No foliage results to export.");
            if (!MeshAssetOperations.EnsureOutputFolder(folder)) throw new InvalidOperationException("Choose a writable folder under Assets.");
            var paths = new List<string>();
            var ownership = new List<FbxSourceDocument.MediaOwnership>();
            UnityEditor.EditorApplication.LockReloadAssemblies();
            try
            {
                foreach (var group in groups) SaveGroup(group.Key, group.Value, folder, paths, ownership, importAsset);
                return paths.ToArray();
            }
            catch
            {
                RemoveFailedOutputs(paths, ownership);
                throw;
            }
            finally { UnityEditor.EditorApplication.UnlockReloadAssemblies(); }
#else
            throw new InvalidOperationException("Install Unity FBX Exporter (com.unity.formats.fbx) to save a separate FBX.");
#endif
        }

#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
        // A file an overwrite writes: as it was before, the scene's objects that show its meshes, and how it is imported.
        sealed class OverwrittenSource
        {
            internal ModelImportBatch.Kept before;
            internal (MeshFilter filter, string name)[] relinks;
            internal FbxExport.ShadingSelection selection;
            internal Action<string, ImportAssetOptions> importer;
        }

        static bool OverwriteSource(string path, List<MeshEntry> entries, OverwrittenSource source)
        {
            bool importAttempted = false;
            source.selection.importAsset = (imported, options) => { importAttempted = true; source.importer(imported, options); };
            try
            {
                bool written = FbxExport.WriteChannels(path, entries, FbxExportIntent.Normals | FbxExportIntent.Tangents, null, null, null, source.selection);
                if (importAttempted) RelinkSourceMeshes(path, source.relinks);
                return written;
            }
            catch (Exception ex)
            {
                UvtLog.Error("[FBX Export] " + ex.Message);
                return false;
            }
        }

        // The file as it was before the save, and what the scene shows of it; false when it holds the save still.
        static bool PutBack(OverwrittenSource source)
        {
            string path = source.before.path;
            if (ModelImportBatch.Untouched(source.before)) return true;
            if (!ModelImportBatch.PutBack(source.before)) return false;
            foreach (var error in source.selection.mediaOwnership.Rollback())
                UvtLog.Warn($"[Foliage] A texture that the stopped save had taken out of '{path}' could not be removed: {error.Message}");
            try
            {
                source.importer(path, ImportAssetOptions.ForceUpdate);
                RelinkSourceMeshes(path, source.relinks);
            }
            catch (Exception ex) { UvtLog.Warn($"[Foliage] '{path}' is as it was before the save, but importing it again failed: {ex.Message}. Reimport it once the cause is fixed."); }
            return true;
        }

        static Dictionary<string, List<FoliageTargetSnapshot>> GroupSources(IReadOnlyList<FoliageTargetSnapshot> targets)
        {
            var groups = new Dictionary<string, List<FoliageTargetSnapshot>>(StringComparer.OrdinalIgnoreCase);
            foreach (var target in targets)
            {
                string source = AssetDatabase.GetAssetPath(target.source);
                ValidateSource(target, source);
                if (!groups.TryGetValue(source, out var group))
                {
                    group = new List<FoliageTargetSnapshot>();
                    groups.Add(source, group);
                }
                group.Add(target);
            }
            return groups;
        }

        static void ValidateSource(FoliageTargetSnapshot target, string source)
        {
            string problem = Problem(target.source, target.working && target.working.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.Tangent));
            if (problem != null) throw new InvalidOperationException(problem);
            if (((ModelImporter)AssetImporter.GetAtPath(source)).meshCompression != ModelImporterMeshCompression.Off)
                UvtLog.Warn($"[Foliage] '{source}' uses lossy Mesh Compression. The FBX document preserves excluded normals, UVs and colours exactly; its Unity importer can quantize them on reimport. Disable Mesh Compression on the output FBX for uncompressed shading.");
        }

        static void SaveGroup(string source, List<FoliageTargetSnapshot> targets, string folder, List<string> paths, List<FbxSourceDocument.MediaOwnership> ownership, Action<string, ImportAssetOptions> importAsset)
        {
            string candidate = Path.Combine(folder, Path.GetFileNameWithoutExtension(source) + "_FoliageNormals.fbx").Replace('\\', '/');
            string output = AssetDatabase.GenerateUniqueAssetPath(candidate);
            if (string.IsNullOrEmpty(output) || string.Equals(Path.GetFullPath(output), Path.GetFullPath(source), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Choose a separate FBX destination.");
            PrepareGroup(source, targets, importAsset, out var entries, out var selection);
            paths.Add(output);
            ownership.Add(selection.mediaOwnership);
            bool written;
            try { written = FbxExport.WriteChannels(source, entries, FbxExportIntent.Normals | FbxExportIntent.Tangents, output, null, null, selection); }
            catch (FbxExport.PostCommitException ex)
            {
                // The output is committed and owns its media: the failed-save cleanup leaves it
                // alone and removes only the groups before it.
                paths.RemoveAt(paths.Count - 1);
                ownership.RemoveAt(ownership.Count - 1);
                throw new InvalidOperationException($"FBX export for '{source}' wrote '{output}', but {ex.Message} Fix the cause and reimport it; earlier outputs of this save were removed.", ex);
            }
            if (!written)
                throw new InvalidOperationException($"FBX export failed for '{source}'. See the Mesh Lab log; no result was accepted.");
        }

        static void PrepareGroup(string source, List<FoliageTargetSnapshot> targets, Action<string, ImportAssetOptions> importAsset,
            out List<MeshEntry> entries, out FbxExport.ShadingSelection selection)
        {
            entries = new List<MeshEntry>();
            selection = new FbxExport.ShadingSelection();
            if (importAsset != null) selection.importAsset = importAsset;
            foreach (var target in targets)
            {
                if (selection.submeshes.TryGetValue(target.source.name, out var first) && !SameSelection(first, target.selectedSubmeshes))
                    throw new InvalidOperationException($"'{target.source.name}' is instanced with different foliage selections; export those instances separately.");
                selection.submeshes[target.source.name] = (bool[])target.selectedSubmeshes.Clone();
                CaptureSourceNode(source, target, selection);
                entries.Add(new MeshEntry { fbxMesh = target.source, originalMesh = target.original, transferredMesh = target.working, include = true });
            }
        }

        static void RelinkSourceMeshes(string source, (MeshFilter filter, string name)[] relinks)
        {
            var meshes = AssetDatabase.LoadAllAssetsAtPath(source).OfType<UnityEngine.Mesh>().ToArray();
            foreach (var (filter, name) in relinks)
            {
                if (!filter || EditorUtility.IsPersistent(filter)) continue;
                var fresh = meshes.SingleOrDefault(mesh => mesh.name == name);
                if (!fresh || filter.sharedMesh == fresh) continue;
                Undo.RecordObject(filter, "Relink Foliage FBX");
                filter.sharedMesh = fresh;
                PrefabUtility.RecordPrefabInstancePropertyModifications(filter);
            }
        }

        static void CaptureSourceNode(string source, FoliageTargetSnapshot target, FbxExport.ShadingSelection selection)
        {
            var node = PrefabUtility.GetCorrespondingObjectFromOriginalSource(target.renderer);
            if (node == null || !string.Equals(AssetDatabase.GetAssetPath(node), source, StringComparison.OrdinalIgnoreCase)) return;
            if (!selection.sourceNodes.TryGetValue(target.source.name, out var nodes))
            {
                nodes = new HashSet<string>(StringComparer.Ordinal);
                selection.sourceNodes.Add(target.source.name, nodes);
            }
            nodes.Add(node.name);
        }

        static void RemoveFailedOutputs(List<string> paths, List<FbxSourceDocument.MediaOwnership> ownership)
        {
            for (int i = 0; i < paths.Count; i++)
            {
                string path = paths[i];
                try
                {
                    FbxExternalMedia.DeleteCreated(Path.GetFullPath(path));
                }
                catch (Exception error)
                {
                    UvtLog.Error("[Foliage] Failed export could not be removed: " + path + ". " + error.Message);
                    continue; // Its committed FBX still owns its media.
                }
                foreach (var error in ownership[i].Rollback())
                    UvtLog.Error("[Foliage] Failed export media could not be removed: " + error.Message);
            }
        }

        static bool SameSelection(bool[] a, bool[] b)
        {
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }
#endif
    }
}
