// VariantExportPipeline.cs — bake → FBX export → Prefab Variant for solid color variants.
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
            // The variant's vertex colours as a layer stack (the Vertex Color tab's Layers); null paints color
            // over the whole model, as a stack of one solid layer would.
            public VertexColorStack stack;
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
            => PaintedCopies(entries, new Variant { color = color }, null, null, owned);

        // As above, the copies painted with the variant's stack when it has one: the stack worked out over the
        // copies together, in the frame of modelRoot (null: world space), each entry at its LOD, so a gradient
        // spans the whole model and an element's colour is the same on every LOD, as the tab's preview shows.
        // stackInput (may be null) holds, by working mesh, the colours the stack starts from where they are not
        // the mesh's own: after the tab applied a stack, the colours from before, so an Existing source, Start
        // from Existing or a channel mask reads what the preview read, never the stack's own result.
        internal static List<MeshEntry> PaintedCopies(IEnumerable<MeshEntry> entries, Variant variant, Transform modelRoot,
            IReadOnlyDictionary<Mesh, Color[]> stackInput, List<Mesh> owned)
        {
            var copies = new List<MeshEntry>();
            var seeds = new List<Mesh>();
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
                if (variant.stack == null) VertexChannels.FillColors(mesh, variant.color, null);
                var copy = entry.PreviewCopy(mesh);
                copy.writtenChannels |= FbxExportIntent.VertexColors;
                copies.Add(copy);
                seeds.Add(seed);
            }
            if (variant.stack != null) PaintStack(copies, seeds, variant.stack, modelRoot, stackInput);
            return copies;
        }

        // The copies read as one model, the stack worked out over it and each copy given its colours.
        static void PaintStack(List<MeshEntry> copies, List<Mesh> seeds, VertexColorStack stack, Transform modelRoot,
            IReadOnlyDictionary<Mesh, Color[]> stackInput)
        {
            var worldToModel = modelRoot != null ? modelRoot.worldToLocalMatrix : Matrix4x4.identity;
            var meshes = new List<VertexPaintMesh>(copies.Count);
            for (int i = 0; i < copies.Count; i++)
            {
                var e = copies[i];
                var toModel = worldToModel * e.renderer.transform.localToWorldMatrix;
                var read = VertexPaintMesh.Read(e.originalMesh, toModel, e.lodIndex, i);
                if (stackInput != null && stackInput.TryGetValue(seeds[i], out var input) &&
                    (input == null || input.Length == read.VertexCount))
                    read.colors = input;
                meshes.Add(read);
            }
            var model = new VertexPaintModel(meshes);
            if (stack.NeedsLighting && copies.Count > 0)
                model.lighting = VertexSceneLighting.Capture(modelRoot != null ? modelRoot : copies[0].renderer.transform.root,
                    worldToModel.inverse, copies.Select(c => c.renderer).ToList(), model);
            var colors = VertexColorStackEval.Evaluate(stack, model);
            for (int i = 0; i < copies.Count; i++)
                if (colors[i] != null && colors[i].Length == copies[i].originalMesh.vertexCount)
                    VertexChannels.SetColors(copies[i].originalMesh, colors[i]);
        }

        // Run a batch of variants against the same source FBX/prefab. Each
        // variant must finish its export + import + prefab variant cycle
        // before the next one starts — wrapping the loop in
        // StartAssetEditing/StopAssetEditing would defer the FBX's import,
        // so BuildPrefabVariant would observe the just-exported FBX as
        // "no meshes" and fail. Every file is written and imported through
        // the AssetDatabase, so no Refresh follows: one would import every
        // other asset changed on disk meanwhile.
        public static IList<Result> ExportVariants(
            MeshAssetOperations fbxExporter,
            string sourceFbxPath,
            GameObject sourcePrefab,
            IList<MeshEntry> entries,
            IList<Variant> variants,
            ConflictPolicy conflictPolicy,
            Transform modelRoot = null,
            IReadOnlyDictionary<Mesh, Color[]> stackInput = null)
        {
            var results = new List<Result>();

            if (fbxExporter == null)
            {
                results.Add(Fail("", default, "Internal error: fbxExporter is null."));
                return results;
            }
            if (string.IsNullOrEmpty(sourceFbxPath))
            {
                results.Add(Fail("", default, "Source FBX path is empty."));
                return results;
            }
            if (entries == null || entries.Count == 0)
            {
                results.Add(Fail("", default, "No mesh entries supplied."));
                return results;
            }
            if (variants == null || variants.Count == 0)
            {
                results.Add(Fail("", default, "No variants supplied."));
                return results;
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
            if (anyInvalid) return results;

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
                return results;
            }

            // Each variant paints copies of the meshes (PaintedCopies), never the
            // scene or asset meshes, so nothing is left to restore afterwards.
            foreach (var v in variants)
                results.Add(ExportSingleVariant(fbxExporter, sourceFbxPath, sourcePrefab, entries, v, conflictPolicy, modelRoot, stackInput));
            return results;
        }

        static Result ExportSingleVariant(
            MeshAssetOperations fbxExporter,
            string sourceFbxPath,
            GameObject sourcePrefab,
            IList<MeshEntry> entries,
            Variant variant,
            ConflictPolicy policy,
            Transform modelRoot,
            IReadOnlyDictionary<Mesh, Color[]> stackInput)
        {
            if (!ResolveOutputPaths(sourceFbxPath, sourcePrefab, variant.suffix, policy,
                                    out string outFbxPath, out string outPrefabPath, out string err))
                return Fail(variant.suffix, variant.color, err);

            var owned = new List<Mesh>();
            try
            {
                var painted = PaintedCopies(entries, variant, modelRoot, stackInput, owned);
                if (painted.Count == 0)
                    return Fail(variant.suffix, variant.color, "No paintable meshes (all collision, excluded, or empty).");
                if (!fbxExporter.ExportVertexColorsToFbxAs(sourceFbxPath, outFbxPath, painted))
                    return Fail(variant.suffix, variant.color, "FBX export failed (see Console).");
            }
            finally
            {
                foreach (var mesh in owned) UnityEngine.Object.DestroyImmediate(mesh);
            }

            // The save imported the new FBX with its final settings: its meshes are there to bind.
            string prefabPathOut = null;
            if (sourcePrefab != null && !string.IsNullOrEmpty(outPrefabPath))
            {
                try
                {
                    BuildPrefabVariant(sourcePrefab, outFbxPath, outPrefabPath);
                    prefabPathOut = outPrefabPath;
                }
                catch (Exception ex)
                {
                    UvtLog.Error($"[VariantExport] Prefab variant failed for '{variant.suffix}': {ex.Message}");
                    return new Result
                    {
                        ok = false,
                        error = "Prefab variant failed: " + ex.Message,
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
        /// The prefab asset a scene object's Prefab Variants are made from: the root of the asset of the nearest prefab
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

        /// <summary>
        /// Saves a Prefab Variant of the source prefab's asset root at <paramref name="outPrefabPath"/>, every
        /// MeshFilter showing the mesh of the new FBX by the same name. The variant keeps the source's components
        /// and settings and follows its later changes; the swapped meshes are its only overrides.
        /// </summary>
        internal static GameObject BuildPrefabVariant(GameObject sourcePrefab, string newFbxPath, string outPrefabPath)
        {
            var newMeshesByName = new Dictionary<string, Mesh>(StringComparer.Ordinal);
            foreach (var mesh in AssetDatabase.LoadAllAssetsAtPath(newFbxPath).OfType<Mesh>())
                if (!newMeshesByName.ContainsKey(mesh.name)) newMeshesByName[mesh.name] = mesh;
            if (newMeshesByName.Count == 0)
                throw new InvalidOperationException($"New FBX '{newFbxPath}' contains no meshes.");

            // Only an asset's root makes a prefab instance root to save a variant from: an object inside the
            // asset stands for it.
            var sourceRoot = sourcePrefab.transform.root.gameObject;
            var instance = PrefabUtility.InstantiatePrefab(sourceRoot) as GameObject;
            if (instance == null)
                throw new InvalidOperationException("PrefabUtility.InstantiatePrefab returned null.");

            try
            {
                int unmatched = SwapMeshes(instance, newMeshesByName, out int swapped);
                if (swapped == 0)
                    throw new InvalidOperationException("No mesh references could be remapped to the new FBX (sub-mesh names must match).");
                if (unmatched > 0)
                    UvtLog.Warn($"[VariantExport] {unmatched} MeshFilter(s) of '{sourceRoot.name}' have no mesh of that name in '{newFbxPath}': the variant shows the original there.");

                // An instance root saved as a new asset is a Prefab Variant of its prefab.
                var saved = PrefabUtility.SaveAsPrefabAsset(instance, outPrefabPath, out bool success);
                if (!success || saved == null)
                    throw new InvalidOperationException($"'{outPrefabPath}' could not be saved.");
                return saved;
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(instance);
            }
        }

        // Each MeshFilter of the instance takes the new mesh of its mesh's name, recorded as an override.
        // Returns the filters left without one.
        static int SwapMeshes(GameObject instance, Dictionary<string, Mesh> newMeshesByName, out int swapped)
        {
            swapped = 0;
            int unmatched = 0;
            foreach (var mf in instance.GetComponentsInChildren<MeshFilter>(true))
            {
                if (mf == null || mf.sharedMesh == null) continue;
                if (!newMeshesByName.TryGetValue(mf.sharedMesh.name, out var newMesh)) { unmatched++; continue; }
                mf.sharedMesh = newMesh;
                PrefabUtility.RecordPrefabInstancePropertyModifications(mf);
                swapped++;
            }
            return unmatched;
        }

        /// <summary>
        /// The scene objects a variant of <paramref name="sourcePrefab"/> can stand in for: the outermost prefab
        /// instance root of each selected object, when it is an instance of that prefab, each once. A prefab placed
        /// inside another one's instance is the outer prefab's to change, and is left out.
        /// </summary>
        internal static List<GameObject> InstancesOf(GameObject sourcePrefab, IEnumerable<GameObject> selected)
        {
            var roots = new List<GameObject>();
            if (sourcePrefab == null || selected == null) return roots;
            string sourcePath = AssetDatabase.GetAssetPath(sourcePrefab);
            if (string.IsNullOrEmpty(sourcePath)) return roots;
            foreach (var go in selected)
            {
                if (go == null || EditorUtility.IsPersistent(go)) continue;
                var root = PrefabUtility.GetOutermostPrefabInstanceRoot(go);
                if (root == null || roots.Contains(root)) continue;
                if (PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(root) == sourcePath) roots.Add(root);
            }
            return roots;
        }

        /// <summary>
        /// Makes each instance an instance of <paramref name="variantPrefab"/>, its overrides and name kept, in one
        /// Undo step. Only an outermost instance of the variant's own source prefab is swapped: one changed to
        /// another prefab since it was offered is left. Returns the number of instances swapped.
        /// </summary>
        internal static int UseVariant(IEnumerable<GameObject> instances, GameObject variantPrefab)
        {
            if (variantPrefab == null || instances == null) return 0;
            var source = PrefabUtility.GetCorrespondingObjectFromSource(variantPrefab);
            string sourcePath = source != null ? AssetDatabase.GetAssetPath(source) : null;
            if (string.IsNullOrEmpty(sourcePath)) return 0;
            var settings = new PrefabReplacingSettings
            {
                logInfo = false,
                changeRootNameToAssetName = false,
                // Objects matched by hierarchy and every override kept that can be: the defaults.
            };
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName($"Use {variantPrefab.name}");
            int swapped = 0;
            foreach (var root in instances)
            {
                if (root == null || !PrefabUtility.IsOutermostPrefabInstanceRoot(root)) continue;
                if (PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(root) != sourcePath) continue;
                PrefabUtility.ReplacePrefabAssetOfPrefabInstance(root, variantPrefab, settings, InteractionMode.UserAction);
                swapped++;
            }
            Undo.CollapseUndoOperations(group);
            return swapped;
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
