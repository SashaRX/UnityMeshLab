// VariantExportPipeline.cs — bake → FBX export → prefab clone for solid color variants.
// Used by VertexColorBakingTool to produce {baseName}_{suffix}.fbx + matching prefab.

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static class VariantExportPipeline
    {
        public enum ConflictPolicy { Overwrite, AutoIncrement, Cancel }

        public struct Variant
        {
            public Color  color;
            public string suffix;
        }

        public struct Result
        {
            public bool   ok;
            public string error;
            public string suffix;
            public Color  color;
            public string fbxPath;
            public string prefabPath;
        }

        public static bool ValidateSuffix(string suffix, out string error)
        {
            error = null;
            if (string.IsNullOrEmpty(suffix))
            {
                error = "Suffix is empty.";
                return false;
            }
            if (!System.Text.RegularExpressions.Regex.IsMatch(suffix, @"^[A-Za-z0-9_]+$"))
            {
                error = "Suffix may contain only letters, digits, and underscore.";
                return false;
            }
            return true;
        }

        // The meshes a variant paints: every mesh variant of an included, non-collision
        // entry (originalMesh, repackedMesh, transferredMesh, fbxMesh), each once.
        internal static List<Mesh> PaintableMeshes(IEnumerable<MeshEntry> entries)
        {
            var meshes = new List<Mesh>();
            if (entries == null) return meshes;
            var seen = new HashSet<Mesh>();
            foreach (var entry in entries)
            {
                if (entry == null || entry.renderer == null || !entry.include) continue;
                if (MeshNaming.IsCollision(entry.renderer.name)) continue;
                foreach (var mesh in new[] { entry.originalMesh, entry.repackedMesh, entry.transferredMesh, entry.fbxMesh })
                    if (mesh != null && mesh.vertexCount > 0 && seen.Add(mesh)) meshes.Add(mesh);
            }
            return meshes;
        }

        // Paint mesh.colors32 with a uniform colour across every mesh variant of an
        // entry. Returns the number of distinct meshes painted.
        public static int BakeSolidColorOnEntries(IEnumerable<MeshEntry> entries, Color color)
        {
            var meshes = PaintableMeshes(entries);
            foreach (var mesh in meshes)
                VertexChannels.FillColors(mesh, color, "Bake Solid Color");
            return meshes.Count;
        }

        // A variant's entries: every entry PaintableMeshes would paint, once more, its mesh a
        // copy of the entry's working mesh in the variant's colour, marked as a written
        // channel. The save takes the colour as an edit from the copy alone: the scene and
        // asset meshes are never painted, and a Read/Write-disabled import (which the save
        // otherwise counts as unedited) is no exception. The copies go into owned.
        internal static List<MeshEntry> PaintedCopies(IEnumerable<MeshEntry> entries, Color color, List<Mesh> owned)
        {
            var copies = new List<MeshEntry>();
            if (entries == null) return copies;
            foreach (var entry in entries)
            {
                if (entry == null || entry.renderer == null || !entry.include) continue;
                if (MeshNaming.IsCollision(entry.renderer.name)) continue;
                var seed = entry.repackedMesh ?? entry.transferredMesh ?? entry.originalMesh ?? entry.fbxMesh;
                if (seed == null || seed.vertexCount == 0) continue;
                var mesh = UnityEngine.Object.Instantiate(seed);
                mesh.name = seed.name;
                mesh.hideFlags = HideFlags.HideAndDontSave;
                owned.Add(mesh);
                VertexChannels.FillColors(mesh, color, null);
                var copy = entry.PreviewCopy(mesh);
                copy.writtenChannels |= FbxExportIntent.VertexColors;
                copies.Add(copy);
            }
            return copies;
        }

        // Run a batch of variants against the same source FBX/prefab, all at once (the editor waits).
        // The tab runs the same steps as a job: ExportVariantSteps.
        public static IList<Result> ExportVariants(
            MeshAssetOperations fbxExporter,
            string sourceFbxPath,
            GameObject sourcePrefab,
            IList<MeshEntry> entries,
            IList<Variant> variants,
            ConflictPolicy conflictPolicy)
        {
            var results = new List<Result>();
            using (var steps = ExportVariantSteps(fbxExporter, sourceFbxPath, sourcePrefab, entries, variants, conflictPolicy, results))
                while (steps.MoveNext())
                {
                    // Each step writes one variant whole; the wrapper only runs them to the end.
                }
            return results;
        }

        /// <summary>
        /// A batch of variants as the steps of a job, one variant a step: its FBX written and imported, then its
        /// prefab cloned, each step whole, so a cancel between two steps leaves every variant done or not begun.
        /// Each yields the share of the batch done; <paramref name="results"/> takes a result per variant done
        /// (or the reasons the batch did not start).
        /// </summary>
        // Each variant must finish its export + import + prefab clone cycle
        // before the next one starts — wrapping the loop in
        // StartAssetEditing/StopAssetEditing would defer ImportAsset and
        // SaveAndReimport, so BuildPrefabClone would observe the just-
        // exported FBX as "no meshes" and fail. A single Refresh at the
        // end keeps the project view in sync without batching imports.
        internal static IEnumerator<float> ExportVariantSteps(
            MeshAssetOperations fbxExporter,
            string sourceFbxPath,
            GameObject sourcePrefab,
            IList<MeshEntry> entries,
            IList<Variant> variants,
            ConflictPolicy conflictPolicy,
            List<Result> results)
        {
            if (!Validate(fbxExporter, sourceFbxPath, entries, variants, results)) yield break;
            // Each variant paints copies of the meshes (PaintedCopies), never the
            // scene or asset meshes, so nothing is left to restore afterwards.
            try
            {
                for (int i = 0; i < variants.Count; i++)
                {
                    results.Add(ExportSingleVariant(fbxExporter, sourceFbxPath, sourcePrefab, entries, variants[i], conflictPolicy));
                    yield return (i + 1f) / variants.Count;
                }
            }
            finally
            {
                AssetDatabase.Refresh();
            }
        }

        static bool Validate(MeshAssetOperations fbxExporter, string sourceFbxPath, IList<MeshEntry> entries,
            IList<Variant> variants, List<Result> results)
        {
            if (fbxExporter == null)
            {
                results.Add(Fail("", default, "Internal error: fbxExporter is null."));
                return false;
            }
            if (string.IsNullOrEmpty(sourceFbxPath))
            {
                results.Add(Fail("", default, "Source FBX path is empty."));
                return false;
            }
            if (entries == null || entries.Count == 0)
            {
                results.Add(Fail("", default, "No mesh entries supplied."));
                return false;
            }
            if (variants == null || variants.Count == 0)
            {
                results.Add(Fail("", default, "No variants supplied."));
                return false;
            }

            // Validate all suffixes upfront; one bad suffix shouldn't cancel
            // the whole batch silently — surface every failure at once.
            bool anyInvalid = false;
            foreach (var v in variants)
            {
                if (!ValidateSuffix(v.suffix, out string err))
                {
                    results.Add(Fail(v.suffix, v.color, err));
                    anyInvalid = true;
                }
            }
            if (anyInvalid) return false;

            // Detect duplicate suffixes inside the batch — would either fight
            // for the same output path or auto-increment unpredictably.
            // Case-insensitive: case-insensitive filesystems (default on Windows
            // and macOS) collapse "Red" and "red" to the same FBX path, which
            // would silently clobber one variant's output with the other.
            var dupes = variants
                .GroupBy(v => v.suffix, StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Count() > 1)
                .Select(g => g.Key)
                .ToList();
            if (dupes.Count > 0)
            {
                results.Add(Fail("", default, "Duplicate suffix(es) in batch: " + string.Join(", ", dupes)));
                return false;
            }
            return true;
        }

        static Result ExportSingleVariant(
            MeshAssetOperations fbxExporter,
            string sourceFbxPath,
            GameObject sourcePrefab,
            IList<MeshEntry> entries,
            Variant variant,
            ConflictPolicy policy)
        {
            if (!ResolveOutputPaths(sourceFbxPath, sourcePrefab, variant.suffix, policy,
                                    out string outFbxPath, out string outPrefabPath, out string err))
                return Fail(variant.suffix, variant.color, err);

            var owned = new List<Mesh>();
            try
            {
                var painted = PaintedCopies(entries, variant.color, owned);
                if (painted.Count == 0)
                    return Fail(variant.suffix, variant.color, "No paintable meshes (all collision, excluded, or empty).");
                if (!fbxExporter.ExportVertexColorsToFbxAs(sourceFbxPath, outFbxPath, painted))
                    return Fail(variant.suffix, variant.color, "FBX export failed (see Console).");
            }
            finally
            {
                foreach (var mesh in owned) UnityEngine.Object.DestroyImmediate(mesh);
            }

            // Force-reimport so AssetDatabase exposes the new sub-meshes BEFORE
            // we try to bind them into the prefab clone below.
            AssetDatabase.ImportAsset(outFbxPath, ImportAssetOptions.ForceUpdate);

            string prefabPathOut = null;
            if (sourcePrefab != null && !string.IsNullOrEmpty(outPrefabPath))
            {
                try
                {
                    BuildPrefabClone(sourcePrefab, sourceFbxPath, outFbxPath, outPrefabPath);
                    prefabPathOut = outPrefabPath;
                }
                catch (Exception ex)
                {
                    UvtLog.Error($"[VariantExport] Prefab clone failed for '{variant.suffix}': {ex.Message}");
                    return new Result
                    {
                        ok = false,
                        error = "Prefab clone failed: " + ex.Message,
                        suffix = variant.suffix,
                        color = variant.color,
                        fbxPath = outFbxPath,
                    };
                }
            }

            UvtLog.Info(
                $"[VariantExport] '{variant.suffix}' done — FBX={outFbxPath}" +
                (prefabPathOut != null ? $", Prefab={prefabPathOut}" : " (no prefab)"));
            return new Result
            {
                ok = true,
                suffix = variant.suffix,
                color = variant.color,
                fbxPath = outFbxPath,
                prefabPath = prefabPathOut,
            };
        }

        /// <summary>
        /// The prefab asset a scene object's variants are cloned from: the root of the asset of the nearest prefab
        /// instance around it, null when it is no prefab's. An object inside a prefab nested in another (a prefab
        /// placed in a level prefab) gives the nested prefab's own asset, never an object inside the outer asset,
        /// which is no prefab root to instantiate and unpack.
        /// </summary>
        internal static GameObject SourcePrefabOf(GameObject go)
        {
            if (go == null) return null;
            string path = PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(go);
            return string.IsNullOrEmpty(path) ? null : AssetDatabase.LoadAssetAtPath<GameObject>(path);
        }

        // Clone the source prefab, point every mesh it takes from the source FBX (MeshFilter, SkinnedMeshRenderer,
        // MeshCollider) at the variant FBX's mesh of the same file identity, unpack so the result is a standalone
        // prefab (full clone, no variant relationship), and save. Meshes of other files are left as they are.
        internal static void BuildPrefabClone(GameObject sourcePrefab, string sourceFbxPath, string newFbxPath, string outPrefabPath)
        {
            var newMeshes = new VariantMeshes(newFbxPath);
            if (newMeshes.Count == 0)
                throw new Exception($"New FBX '{newFbxPath}' contains no meshes.");

            // Only an asset's root makes a prefab instance root to unpack: an object inside the asset stands for it.
            var sourceRoot = sourcePrefab.transform.root.gameObject;
            var clone = PrefabUtility.InstantiatePrefab(sourceRoot) as GameObject;
            if (clone == null)
                throw new Exception("PrefabUtility.InstantiatePrefab returned null.");

            try
            {
                // Unpack so we can save the result as a brand-new prefab root
                // instead of a variant of the source.
                PrefabUtility.UnpackPrefabInstance(clone, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);

                int swapped = 0, unmatched = 0;
                Mesh Swap(Mesh mesh)
                {
                    if (mesh == null || !string.Equals(AssetDatabase.GetAssetPath(mesh), sourceFbxPath, StringComparison.OrdinalIgnoreCase))
                        return mesh;
                    var found = newMeshes.Find(mesh);
                    if (found == null) { unmatched++; return mesh; }
                    swapped++;
                    return found;
                }
                foreach (var mf in clone.GetComponentsInChildren<MeshFilter>(true))
                    mf.sharedMesh = Swap(mf.sharedMesh);
                foreach (var smr in clone.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                    smr.sharedMesh = Swap(smr.sharedMesh);
                foreach (var mc in clone.GetComponentsInChildren<MeshCollider>(true))
                {
                    var mesh = Swap(mc.sharedMesh);
                    if (mesh != mc.sharedMesh) mc.sharedMesh = mesh;
                }
                if (swapped == 0)
                    throw new InvalidOperationException($"No mesh of the prefab could be remapped to the new FBX (none of its meshes comes from '{sourceFbxPath}' under a name the new FBX has).");
                if (unmatched > 0)
                    UvtLog.Warn($"[VariantExport] {unmatched} mesh reference(s) in the prefab clone had no matching mesh in '{newFbxPath}' and still point at '{sourceFbxPath}'.");

                PrefabUtility.SaveAsPrefabAsset(clone, outPrefabPath);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(clone);
            }
        }

        /// <summary>
        /// The meshes of a variant FBX, found for a mesh of its source: by the local file identifier Unity gives a
        /// mesh of that name and place in the file (the variant is the source with other colours, so the two agree),
        /// else by name when the name is the only one of its kind in both files.
        /// </summary>
        sealed class VariantMeshes
        {
            readonly Dictionary<long, Mesh> byId = new Dictionary<long, Mesh>();
            readonly Dictionary<string, List<Mesh>> byName = new Dictionary<string, List<Mesh>>(StringComparer.Ordinal);

            public VariantMeshes(string path)
            {
                foreach (var mesh in AssetDatabase.LoadAllAssetsAtPath(path).OfType<Mesh>())
                {
                    if (AssetDatabase.TryGetGUIDAndLocalFileIdentifier(mesh, out _, out long id)) byId[id] = mesh;
                    if (!byName.TryGetValue(mesh.name, out var list)) byName[mesh.name] = list = new List<Mesh>();
                    list.Add(mesh);
                }
            }

            public int Count => byName.Count;

            public Mesh Find(Mesh source)
            {
                if (AssetDatabase.TryGetGUIDAndLocalFileIdentifier(source, out _, out long id) &&
                    byId.TryGetValue(id, out var same) && same.name == source.name)
                    return same;
                if (!byName.TryGetValue(source.name, out var named) || named.Count != 1) return null;
                string sourcePath = AssetDatabase.GetAssetPath(source);
                int inSource = AssetDatabase.LoadAllAssetsAtPath(sourcePath).OfType<Mesh>().Count(m => m.name == source.name);
                return inSource == 1 ? named[0] : null;
            }
        }

        static bool ResolveOutputPaths(
            string sourceFbxPath,
            GameObject sourcePrefab,
            string suffix,
            ConflictPolicy policy,
            out string outFbxPath,
            out string outPrefabPath,
            out string error)
        {
            outFbxPath = null;
            outPrefabPath = null;
            error = null;

            string fbxDir = System.IO.Path.GetDirectoryName(sourceFbxPath)?.Replace('\\', '/');
            string fbxBase = System.IO.Path.GetFileNameWithoutExtension(sourceFbxPath);
            if (string.IsNullOrEmpty(fbxDir) || string.IsNullOrEmpty(fbxBase))
            {
                error = $"Cannot derive output paths from source FBX '{sourceFbxPath}'.";
                return false;
            }

            string prefabDir = null, prefabBase = null;
            if (sourcePrefab != null)
            {
                string prefabSrcPath = AssetDatabase.GetAssetPath(sourcePrefab);
                if (!string.IsNullOrEmpty(prefabSrcPath) &&
                    prefabSrcPath.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase))
                {
                    prefabDir = System.IO.Path.GetDirectoryName(prefabSrcPath)?.Replace('\\', '/');
                    prefabBase = System.IO.Path.GetFileNameWithoutExtension(prefabSrcPath);
                }
            }

            string MakeFbx(string s) => $"{fbxDir}/{fbxBase}_{s}.fbx";
            string MakePrefab(string s) => prefabBase == null ? null : $"{prefabDir}/{prefabBase}_{s}.prefab";

            string finalSuffix = suffix;
            if (policy == ConflictPolicy.Cancel)
            {
                if (System.IO.File.Exists(MakeFbx(finalSuffix)))
                {
                    error = $"Output FBX exists: {MakeFbx(finalSuffix)}";
                    return false;
                }
                var pp = MakePrefab(finalSuffix);
                if (pp != null && System.IO.File.Exists(pp))
                {
                    error = $"Output Prefab exists: {pp}";
                    return false;
                }
            }
            else if (policy == ConflictPolicy.AutoIncrement)
            {
                // Test the current candidate, then bump if it conflicts. The
                // exhaustion check sits BEFORE the bump so the final candidate
                // (`{suffix}_99`) actually gets tested instead of being prepared
                // and then immediately discarded.
                int attempt = 2;
                while (true)
                {
                    bool fbxConflict = System.IO.File.Exists(MakeFbx(finalSuffix));
                    var pp = MakePrefab(finalSuffix);
                    bool prefabConflict = pp != null && System.IO.File.Exists(pp);
                    if (!fbxConflict && !prefabConflict) break;
                    if (attempt >= 100)
                    {
                        error = "Auto-increment exhausted after 99 attempts.";
                        return false;
                    }
                    finalSuffix = $"{suffix}_{attempt}";
                    attempt++;
                }
            }
            // Overwrite: nothing to check; caller accepted clobber.

            outFbxPath = MakeFbx(finalSuffix);
            outPrefabPath = MakePrefab(finalSuffix);
            return true;
        }

        static Result Fail(string suffix, Color color, string error)
        {
            return new Result { ok = false, error = error, suffix = suffix, color = color };
        }
    }
}
