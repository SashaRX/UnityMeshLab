// VariantExportPipeline.cs — the variants of the Baking tab's Colours: each a layer stack (or one solid colour) worked
// out over copies of the model's meshes, saved as {baseName}_{suffix}.fbx beside the model's FBX and, for a prefab, as a
// Prefab Variant showing it.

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
            // The variant's vertex colours as a layer stack (the Baking tab's Colours); null paints color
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

        /// <summary>The FBX file a variant is written to, beside its source.</summary>
        internal static string OutputFbxPath(string sourceFbxPath, string suffix)
        {
            string dir = System.IO.Path.GetDirectoryName(sourceFbxPath)?.Replace('\\', '/');
            return $"{dir}/{System.IO.Path.GetFileNameWithoutExtension(sourceFbxPath)}_{suffix}.fbx";
        }

        /// <summary>
        /// The Prefab Variant a variant is saved as, beside the prefab it is made from; null when that is no .prefab file
        /// (the scene shows the model's FBX itself, or no prefab): none is saved then.
        /// </summary>
        internal static string OutputPrefabPath(string sourcePrefabPath, string suffix)
        {
            if (string.IsNullOrEmpty(sourcePrefabPath) || !sourcePrefabPath.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase)) return null;
            string dir = System.IO.Path.GetDirectoryName(sourcePrefabPath)?.Replace('\\', '/');
            return $"{dir}/{System.IO.Path.GetFileNameWithoutExtension(sourcePrefabPath)}_{suffix}.prefab";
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
            IReadOnlyDictionary<Mesh, Color[]> stackInput, List<Mesh> owned, BatchLighting batch = null)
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
            if (variant.stack != null) PaintStack(copies, seeds, variant.stack, modelRoot, stackInput, batch);
            return copies;
        }

        // The copies read as one model, the stack worked out over it and each copy given its colours.
        // The scene's light read once for an export batch and given to each variant's copies (null: none read yet).
        internal sealed class BatchLighting { public VertexSceneLighting captured; }

        static void PaintStack(List<MeshEntry> copies, List<Mesh> seeds, VertexColorStack stack, Transform modelRoot,
            IReadOnlyDictionary<Mesh, Color[]> stackInput, BatchLighting batch)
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
            {
                var lighting = batch?.captured?.For(model);
                if (lighting == null)
                {
                    lighting = VertexSceneLighting.Capture(modelRoot != null ? modelRoot : copies[0].renderer.transform.root,
                        worldToModel.inverse, copies.Select(c => c.renderer).ToList(), model);
                    if (batch != null) batch.captured = lighting;
                }
                model.lighting = lighting;
            }
            var colors = VertexColorStackEval.Evaluate(stack, model);
            for (int i = 0; i < copies.Count; i++)
                if (colors[i] != null && colors[i].Length == copies[i].originalMesh.vertexCount)
                    VertexChannels.SetColors(copies[i].originalMesh, colors[i]);
        }

        // Run a batch of variants against the same source FBX/prefab, all at once (the editor waits).
        // The tab runs the same steps as a job: ExportVariantSteps.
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
            using (var steps = ExportVariantSteps(fbxExporter, sourceFbxPath, sourcePrefab, entries, variants, conflictPolicy,
                       results, modelRoot, stackInput))
                while (steps.MoveNext())
                {
                    // Each step writes one variant whole; the wrapper only runs them to the end.
                }
            return results;
        }

        /// <summary>
        /// A batch of variants as the steps of a job, one variant a step: its FBX written and imported, then its
        /// Prefab Variant saved, each step whole, so a cancel between two steps leaves every variant done or not
        /// begun. Each yields the share of the batch done; <paramref name="results"/> takes a result per variant
        /// done (or the reasons the batch did not start).
        /// </summary>
        // Each variant must finish its export + import + prefab variant cycle
        // before the next one starts — wrapping the loop in
        // StartAssetEditing/StopAssetEditing would defer the FBX's import,
        // so BuildPrefabVariant would observe the just-exported FBX as
        // "no meshes" and fail. Every file is written and imported through
        // the AssetDatabase, so no Refresh follows: one would import every
        // other asset changed on disk meanwhile.
        internal static IEnumerator<float> ExportVariantSteps(
            MeshAssetOperations fbxExporter,
            string sourceFbxPath,
            GameObject sourcePrefab,
            IList<MeshEntry> entries,
            IList<Variant> variants,
            ConflictPolicy conflictPolicy,
            List<Result> results,
            Transform modelRoot = null,
            IReadOnlyDictionary<Mesh, Color[]> stackInput = null)
        {
            if (!Validate(fbxExporter, sourceFbxPath, entries, variants, results)) yield break;
            // The objects' names as the batch starts: a name decides what is collision (left unpainted), so a
            // rename between two variants would change which meshes a variant paints.
            var names = Names(entries);
            // And their placement in the model's frame: a stack's gradients and fields read the meshes there, so
            // an object moved, turned or scaled between two variants would paint the later ones differently.
            var placements = Placements(entries, modelRoot);
            // And the scene's light, read by the first variant that needs it and kept for the rest: a light
            // changed between two variants would bake the later ones differently.
            var lighting = new BatchLighting();
            // Each variant paints copies of the meshes (PaintedCopies), never the
            // scene or asset meshes, so nothing is left to restore afterwards.
            for (int i = 0; i < variants.Count; i++)
            {
                string renamed = RenamedEntry(entries, names);
                if (renamed != null)
                {
                    results.Add(Fail(variants[i].suffix, variants[i].color,
                        $"'{renamed}' was renamed while the export ran: export again."));
                    yield return (i + 1f) / variants.Count;
                    continue;
                }
                string moved = variants[i].stack != null ? MovedEntry(entries, modelRoot, placements) : null;
                if (moved != null)
                {
                    results.Add(Fail(variants[i].suffix, variants[i].color,
                        $"'{moved}' was moved, turned or scaled while the export ran: export again."));
                    yield return (i + 1f) / variants.Count;
                    continue;
                }
                results.Add(ExportSingleVariant(fbxExporter, sourceFbxPath, sourcePrefab, entries, variants[i], conflictPolicy,
                    modelRoot, stackInput, lighting));
                yield return (i + 1f) / variants.Count;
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

        static List<string> Names(IList<MeshEntry> entries)
            => entries.Select(e => e != null && e.renderer != null ? e.renderer.name : null).ToList();

        internal static List<Matrix4x4?> Placements(IList<MeshEntry> entries, Transform modelRoot)
            => entries.Select(e => e != null && e.renderer != null ? Placement(e, modelRoot) : (Matrix4x4?)null).ToList();

        static Matrix4x4 Placement(MeshEntry e, Transform modelRoot)
            => (modelRoot != null ? modelRoot.worldToLocalMatrix : Matrix4x4.identity) * e.renderer.transform.localToWorldMatrix;

        // The name of the first included, live entry whose placement in the model's frame changed since the batch
        // started (the model root itself moving moves nothing in its frame). Null when none did.
        internal static string MovedEntry(IList<MeshEntry> entries, Transform modelRoot, IList<Matrix4x4?> placements)
        {
            for (int i = 0; i < entries.Count && i < placements.Count; i++)
            {
                var e = entries[i];
                if (e == null || !e.include || e.renderer == null || placements[i] == null) continue;
                var now = Placement(e, modelRoot);
                var was = placements[i].Value;
                for (int k = 0; k < 16; k++)
                    if (Mathf.Abs(now[k] - was[k]) > 1e-5f) return e.renderer.name;
            }
            return null;
        }

        // The name the first included, live entry had when the batch started, when its object's name changed since.
        internal static string RenamedEntry(IList<MeshEntry> entries, IList<string> names)
        {
            for (int i = 0; i < entries.Count && i < names.Count; i++)
            {
                var e = entries[i];
                if (e == null || !e.include || e.renderer == null || names[i] == null) continue;
                if (e.renderer.name != names[i]) return names[i];
            }
            return null;
        }

        // What the first included entry lost after it was taken, named for the log: its renderer (the scene
        // object deleted) or one of its meshes (an Undo's RestoreWorkingMeshes). A destroyed Unity object is not
        // null to ?? or ReferenceEquals, so such an entry would be skipped or painted from a dead seed, and the
        // variant FBX would keep that mesh's old colours. Null when every included entry is whole.
        internal static string DestroyedMesh(IEnumerable<MeshEntry> entries)
        {
            if (entries == null) return null;
            static bool Gone(UnityEngine.Object o) => !ReferenceEquals(o, null) && o == null;
            foreach (var e in entries)
            {
                if (e == null || !e.include) continue;
                if (Gone(e.renderer)) return "an object removed from the scene";
                if (e.renderer == null) continue;
                if (Gone(e.repackedMesh) || Gone(e.transferredMesh) || Gone(e.originalMesh) || Gone(e.fbxMesh))
                    return "'" + e.renderer.name + "'";
            }
            return null;
        }

        static Result ExportSingleVariant(
            MeshAssetOperations fbxExporter,
            string sourceFbxPath,
            GameObject sourcePrefab,
            IList<MeshEntry> entries,
            Variant variant,
            ConflictPolicy policy,
            Transform modelRoot,
            IReadOnlyDictionary<Mesh, Color[]> stackInput,
            BatchLighting batch)
        {
            if (!ResolveOutputPaths(sourceFbxPath, sourcePrefab, variant.suffix, policy,
                                    out string outFbxPath, out string outPrefabPath, out string err))
                return Fail(variant.suffix, variant.color, err);

            // An entry whose renderer or mesh is gone since the click (an Undo restored the working meshes, the
            // object was deleted while the export ran as a job) would be left out or painted from a dead mesh:
            // the variant fails before any file is written.
            string gone = DestroyedMesh(entries);
            if (gone != null)
                return Fail(variant.suffix, variant.color,
                    $"A mesh of {gone} was removed or replaced while the export ran (an Undo, a deletion, a reload): export again.");

            var owned = new List<Mesh>();
            try
            {
                var painted = PaintedCopies(entries, variant, modelRoot, stackInput, owned, batch);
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
                    BuildPrefabVariant(sourcePrefab, sourceFbxPath, outFbxPath, outPrefabPath);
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
        /// Saves a Prefab Variant of the source prefab's asset root at <paramref name="outPrefabPath"/>, every mesh it
        /// takes from the source FBX (MeshFilter, SkinnedMeshRenderer, MeshCollider) showing the new FBX's mesh of the
        /// same file identity. Meshes of other files are left as they are. The variant keeps the source's components
        /// and settings and follows its later changes; the swapped meshes are its only overrides.
        /// </summary>
        internal static GameObject BuildPrefabVariant(GameObject sourcePrefab, string sourceFbxPath, string newFbxPath, string outPrefabPath)
        {
            var newMeshes = new VariantMeshes(newFbxPath);
            if (newMeshes.Count == 0)
                throw new InvalidOperationException($"New FBX '{newFbxPath}' contains no meshes.");

            // Only an asset's root makes a prefab instance root to save a variant from: an object inside the
            // asset stands for it.
            var sourceRoot = sourcePrefab.transform.root.gameObject;
            var instance = PrefabUtility.InstantiatePrefab(sourceRoot) as GameObject;
            if (instance == null)
                throw new InvalidOperationException("PrefabUtility.InstantiatePrefab returned null.");

            try
            {
                int unmatched = SwapMeshes(instance, sourceFbxPath, newMeshes, out int swapped);
                if (swapped == 0)
                    throw new InvalidOperationException($"No mesh of the prefab could be remapped to the new FBX (none of its meshes comes from '{sourceFbxPath}' under a name the new FBX has).");
                if (unmatched > 0)
                    UvtLog.Warn($"[VariantExport] {unmatched} mesh reference(s) of '{sourceRoot.name}' have no matching mesh in '{newFbxPath}': the variant still shows '{sourceFbxPath}' there.");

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

        // Each mesh of the instance taken from the source FBX (MeshFilter, SkinnedMeshRenderer, MeshCollider) takes
        // the new FBX's mesh of the same file identity, recorded as an override. Returns the references left
        // without one.
        static int SwapMeshes(GameObject instance, string sourceFbxPath, VariantMeshes newMeshes, out int swapped)
        {
            int done = 0, unmatched = 0;
            Mesh Swap(Mesh mesh)
            {
                if (mesh == null || !string.Equals(AssetDatabase.GetAssetPath(mesh), sourceFbxPath, StringComparison.OrdinalIgnoreCase))
                    return mesh;
                var found = newMeshes.Find(mesh);
                if (found == null) { unmatched++; return mesh; }
                done++;
                return found;
            }
            foreach (var mf in instance.GetComponentsInChildren<MeshFilter>(true))
            {
                var mesh = Swap(mf.sharedMesh);
                if (mesh == mf.sharedMesh) continue;
                mf.sharedMesh = mesh;
                PrefabUtility.RecordPrefabInstancePropertyModifications(mf);
            }
            foreach (var smr in instance.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                var mesh = Swap(smr.sharedMesh);
                if (mesh == smr.sharedMesh) continue;
                smr.sharedMesh = mesh;
                PrefabUtility.RecordPrefabInstancePropertyModifications(smr);
            }
            foreach (var mc in instance.GetComponentsInChildren<MeshCollider>(true))
            {
                var mesh = Swap(mc.sharedMesh);
                if (mesh == mc.sharedMesh) continue;
                mc.sharedMesh = mesh;
                PrefabUtility.RecordPrefabInstancePropertyModifications(mc);
            }
            swapped = done;
            return unmatched;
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

            string prefabSrcPath = sourcePrefab != null ? AssetDatabase.GetAssetPath(sourcePrefab) : null;
            string MakeFbx(string s) => OutputFbxPath(sourceFbxPath, s);
            string MakePrefab(string s) => OutputPrefabPath(prefabSrcPath, s);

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
            // Overwrite: nothing to check; the caller asked the user about the files there, the prefab's too.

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
