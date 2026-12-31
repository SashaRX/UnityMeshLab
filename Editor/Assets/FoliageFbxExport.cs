using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace SashaRX.MeshLab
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

        /// <summary>What the steps of a save came to; read once they are over or stopped.</summary>
        internal sealed class Outcome
        {
            /// <summary>The files written; none while the save is not finished, or when it stopped.</summary>
            internal string[] written = Array.Empty<string>();
            /// <summary>The names of the files a stopped overwrite could not put back: they hold the new normals.</summary>
            internal string[] left = Array.Empty<string>();
            /// <summary>The names of the new files a stopped save could not delete.</summary>
            internal string[] created = Array.Empty<string>();
        }

        /// <summary>
        /// The results by the FBX each came from, as a save takes them. Throws, in the user's words, when one of them
        /// cannot be saved.
        /// </summary>
        internal static Dictionary<string, List<FoliageTargetSnapshot>> BySource(IReadOnlyList<FoliageTargetSnapshot> targets)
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
            if (groups.Count == 0) throw new InvalidOperationException("No foliage results to export.");
            return groups;
        }

        static void ValidateSource(FoliageTargetSnapshot target, string source)
        {
            string problem = Problem(target.source, target.working && target.working.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.Tangent));
            if (problem != null) throw new InvalidOperationException(problem);
            if (((ModelImporter)AssetImporter.GetAtPath(source)).meshCompression != ModelImporterMeshCompression.Off)
                UvtLog.Warn($"[Foliage] '{source}' uses lossy Mesh Compression. The FBX document preserves excluded normals, UVs and colours exactly; its Unity importer can quantize them on reimport. Disable Mesh Compression on the output FBX for uncompressed shading.");
        }

        /// <summary><see cref="OverwriteSteps"/> in one call, once <paramref name="confirm"/> agreed to the files.</summary>
        internal static string[] Overwrite(IReadOnlyList<FoliageTargetSnapshot> targets,
            Func<IReadOnlyList<string>, bool> confirm, Action<string, ImportAssetOptions> importAsset = null)
        {
            var groups = BySource(targets);
            if (confirm == null || !confirm(groups.Keys.ToArray())) return Array.Empty<string>();
            var outcome = new Outcome();
            Drain(OverwriteSteps(groups, importAsset, false, outcome));
            return outcome.written;
        }

        /// <summary><see cref="SaveSteps"/> in one call.</summary>
        internal static string[] Save(IReadOnlyList<FoliageTargetSnapshot> targets, string folder, Action<string, ImportAssetOptions> importAsset = null)
        {
            var outcome = new Outcome();
            Drain(SaveSteps(BySource(targets), folder, importAsset, false, outcome));
            return outcome.written;
        }

        internal static void Drain(IEnumerator<float> steps)
        {
            using (steps)
                while (steps.MoveNext()) { /* every step in this call */ }
        }

        /// <summary>
        /// Writes the results into the FBX files they came from, in the steps of a job's sliced stage
        /// (<paramref name="sliced"/>: each FBX is read on a worker): all of them or none. A file that cannot be written or
        /// imported stops the save, and it and those written before it are put back; so they are when the steps are left
        /// before their end (Cancel). Ask the user before the first step.
        /// </summary>
        internal static IEnumerator<float> OverwriteSteps(Dictionary<string, List<FoliageTargetSnapshot>> groups,
            Action<string, ImportAssetOptions> importAsset, bool sliced, Outcome outcome)
        {
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            return OverwriteSources(groups, importAsset, sliced, outcome);
#else
            throw new InvalidOperationException("Install Unity FBX Exporter (com.unity.formats.fbx) to overwrite FBX.");
#endif
        }

        /// <summary>
        /// Writes the results into new FBX files in <paramref name="folder"/>, in steps as <see cref="OverwriteSteps"/>:
        /// all of them or none. A folder no file can go into is refused here, before the first step.
        /// </summary>
        internal static IEnumerator<float> SaveSteps(Dictionary<string, List<FoliageTargetSnapshot>> groups, string folder,
            Action<string, ImportAssetOptions> importAsset, bool sliced, Outcome outcome)
        {
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            if (!MeshAssetOperations.EnsureOutputFolder(folder)) throw new InvalidOperationException("Choose a writable folder under Assets.");
            return SaveVariants(groups, folder, importAsset, sliced, outcome);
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

        // How much of an overwrite's progress the check of every file is; the writes are the rest.
        const float CheckShare = 0.3f;

        static IEnumerator<float> OverwriteSources(Dictionary<string, List<FoliageTargetSnapshot>> groups,
            Action<string, ImportAssetOptions> importAsset, bool sliced, Outcome outcome)
        {
            // Validate every group before any source file is changed or imported.
            var prepared = groups.Select(group => {
                PrepareGroup(group.Key, group.Value, importAsset, out var entries, out var selection);
                selection.allowSourceOverwrite = true;
                return (source: group.Key, targets: group.Value, entries, selection);
            }).ToArray();
            for (int i = 0; i < prepared.Length; i++)
            {
                var group = prepared[i];
                var check = new FbxChannelWrite.WriteRun();
                using (var steps = FbxChannelWrite.WriteSteps(group.source, group.entries, Shading, null, null, null, group.selection, true, null, check, sliced))
                    while (steps.MoveNext()) yield return CheckShare * (i + steps.Current) / prepared.Length;
                if (check.outcome != FbxWriteOutcome.Written)
                    throw new InvalidOperationException($"Foliage FBX preflight failed for '{group.source}'. No source was overwritten.");
            }
            // It holds the files' copies only: each file is imported on its own.
            using var copies = new ModelImportBatch();
            var sources = new List<OverwrittenSource>();
            // The files to put back when the save does not get to its end: an error, or steps left by a Cancel.
            int begun = 0;
            EditorApplication.LockReloadAssemblies();
            try
            {
                // Every copy is made before the first write: one that cannot be stops the save with nothing changed.
                foreach (var group in prepared)
                {
                    sources.Add(new OverwrittenSource
                    {
                        before = copies.Keep(group.source),
                        relinks = group.targets.Select(t => (t.filter, name: t.source.name)).ToArray(),
                        selection = group.selection,
                        importer = group.selection.importAsset,
                    });
                    yield return CheckShare;
                }
                for (int i = 0; i < prepared.Length; i++)
                {
                    // Between two files the steps can be left; after the last one the save is whole.
                    if (i > 0) yield return CheckShare + (1 - CheckShare) * i / prepared.Length;
                    begun = i + 1;
                    var write = new SourceWrite(sources[i]);
                    using (var steps = write.Steps(prepared[i].source, prepared[i].entries, sliced))
                        while (steps.MoveNext()) yield return CheckShare + (1 - CheckShare) * (i + steps.Current) / prepared.Length;
                    if (write.Written) continue;
                    begun = 0;
                    outcome.left = PutBack(sources.Take(i + 1));
                    throw new InvalidOperationException(FoliageNormalsWords.OverwriteStopped(Path.GetFileName(prepared[i].source), outcome.left));
                }
                begun = 0;
                outcome.written = prepared.Select(group => group.source).ToArray();
            }
            finally
            {
                try { if (begun > 0) outcome.left = PutBack(sources.Take(begun)); }
                finally { EditorApplication.UnlockReloadAssemblies(); }
            }
        }

        static IEnumerator<float> SaveVariants(Dictionary<string, List<FoliageTargetSnapshot>> groups, string folder,
            Action<string, ImportAssetOptions> importAsset, bool sliced, Outcome outcome)
        {
            var paths = new List<string>();
            var ownership = new List<FbxSourceDocument.MediaOwnership>();
            bool whole = false;
            int saved = 0;
            EditorApplication.LockReloadAssemblies();
            try
            {
                foreach (var group in groups)
                {
                    if (saved > 0) yield return (float)saved / groups.Count;
                    using (var steps = SaveGroup(group.Key, group.Value, folder, paths, ownership, importAsset, sliced))
                        while (steps.MoveNext()) yield return (saved + steps.Current) / groups.Count;
                    saved++;
                }
                whole = true;
                outcome.written = paths.ToArray();
            }
            finally
            {
                try { if (!whole) outcome.created = RemoveFailedOutputs(paths, ownership); }
                finally { EditorApplication.UnlockReloadAssemblies(); }
            }
        }

        const FbxExportIntent Shading = FbxExportIntent.Normals | FbxExportIntent.Tangents;

        // One FBX written in steps; an error that stops it is kept here, not thrown: C# cannot yield under a catch.
        sealed class FileWrite
        {
            internal Exception error;
            readonly FbxChannelWrite.WriteRun run = new FbxChannelWrite.WriteRun();

            internal bool Written => error == null && run.outcome == FbxWriteOutcome.Written;

            internal IEnumerator<float> Steps(string source, List<MeshEntry> entries, string output, FbxExport.ShadingSelection selection, bool sliced)
            {
                using var steps = FbxChannelWrite.WriteSteps(source, entries, Shading, output, null, null, selection, false, null, run, sliced);
                while (Next(steps, source, selection)) yield return steps.Current;
            }

            bool Next(IEnumerator<float> steps, string source, FbxExport.ShadingSelection selection)
            {
                try { return steps.MoveNext(); }
                catch (Exception ex) when (!(ex is OperationCanceledException))
                {
                    error = ex;
                    // The file is written then, and its caller says what that means for the save.
                    if (ex is FbxExport.PostCommitException) return false;
                    UvtLog.Error($"[FBX Export] '{source}' {(selection.allowSourceOverwrite ? "overwrite did not complete" : "was not written")}: {ex.Message}");
                    UvtLog.Verbose(ex.ToString());
                    return false;
                }
            }
        }

        // A source file written over, and the scene's objects given its new meshes once it was imported.
        sealed class SourceWrite
        {
            readonly OverwrittenSource source;
            readonly FileWrite file = new FileWrite();
            bool importAttempted, relinked;

            internal SourceWrite(OverwrittenSource source) { this.source = source; }

            internal bool Written => file.Written && relinked;

            internal IEnumerator<float> Steps(string path, List<MeshEntry> entries, bool sliced)
            {
                source.selection.importAsset = (imported, options) => { importAttempted = true; source.importer(imported, options); };
                using (var steps = file.Steps(path, entries, null, source.selection, sliced))
                    while (steps.MoveNext()) yield return steps.Current;
                relinked = Relink(path);
            }

            bool Relink(string path)
            {
                try
                {
                    if (file.error is FbxExport.PostCommitException) UvtLog.Error("[FBX Export] " + file.error.Message);
                    else if (importAttempted) RelinkSourceMeshes(path, source.relinks);
                    return true;
                }
                catch (Exception ex)
                {
                    UvtLog.Error("[FBX Export] " + ex.Message);
                    return false;
                }
            }
        }

        // Puts back the files a stopped overwrite had begun, and gives the names of those that could not be.
        static string[] PutBack(IEnumerable<OverwrittenSource> begun) =>
            begun.Where(source => !PutBack(source)).Select(source => Path.GetFileName(source.before.path)).ToArray();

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

        static IEnumerator<float> SaveGroup(string source, List<FoliageTargetSnapshot> targets, string folder, List<string> paths,
            List<FbxSourceDocument.MediaOwnership> ownership, Action<string, ImportAssetOptions> importAsset, bool sliced)
        {
            string candidate = Path.Combine(folder, Path.GetFileNameWithoutExtension(source) + "_FoliageNormals.fbx").Replace('\\', '/');
            string output = AssetDatabase.GenerateUniqueAssetPath(candidate);
            if (string.IsNullOrEmpty(output) || string.Equals(Path.GetFullPath(output), Path.GetFullPath(source), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Choose a separate FBX destination.");
            PrepareGroup(source, targets, importAsset, out var entries, out var selection);
            paths.Add(output);
            ownership.Add(selection.mediaOwnership);
            var write = new FileWrite();
            using (var steps = write.Steps(source, entries, output, selection, sliced))
                while (steps.MoveNext()) yield return steps.Current;
            if (write.error is FbxExport.PostCommitException committed)
            {
                // The output is committed and owns its media: the failed-save cleanup leaves it
                // alone and removes only the groups before it.
                paths.RemoveAt(paths.Count - 1);
                ownership.RemoveAt(ownership.Count - 1);
                throw new InvalidOperationException($"FBX export for '{source}' wrote '{output}', but {committed.Message} Fix the cause and reimport it; earlier outputs of this save were removed.", committed);
            }
            if (!write.Written)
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

        // Deletes the new files of a stopped save, and gives the names of those that could not be.
        static string[] RemoveFailedOutputs(List<string> paths, List<FbxSourceDocument.MediaOwnership> ownership)
        {
            var left = new List<string>();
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
                    left.Add(Path.GetFileName(path));
                    continue; // Its committed FBX still owns its media.
                }
                foreach (var error in ownership[i].Rollback())
                    UvtLog.Error("[Foliage] Failed export media could not be removed: " + error.Message);
            }
            return left.ToArray();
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
