// CleanupMaterials: the material checks of the Cleanup tab and their fixes, apart from the tab:
// empty slots, preview (hidden) shaders, LOD1+ slots that differ from LOD0, extra slots, one
// material in several slots, and bad materials an FBX import holds or remaps.
using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static class CleanupMaterials
    {
        internal struct Issue : ICleanupFinding
        {
            public enum Kind { HiddenShader, MismatchedMaterial, ExtraSlot, ImporterRemap, DuplicateSlot, NullSlot }
            public Kind kind;
            public Renderer renderer;
            public int submeshIndex;
            public Material current;
            public Material suggested;
            public string description;
            // For ImporterRemap kind
            public string fbxPath;
            public string remapSourceName;
            /// <summary>What Fix does about it; null when no fix exists (<see cref="ICleanupFinding.Repair"/>).</summary>
            public string repair;
            public bool leftOut;

            public string Description => description;
            public string Key => $"{kind}:{CleanupFindings.KeyOf(renderer)}:{submeshIndex}:{fbxPath}:{remapSourceName}";
            public string Repair => repair;
            public bool LeftOut { get => leftOut; set => leftOut = value; }
        }

        const string PickIt = ": pick one in the Inspector";

        // A material that can stand in a slot; null for none and for a preview material of the tool.
        static Material Usable(Material material)
            => material != null && !material.shader.name.StartsWith(CheckerTexturePreview.ToolShaderPrefix) ? material : null;

        // The slots as the model has them: a preview that is on (Checker, Shells) puts its own materials there meanwhile.
        static Material[] OwnMaterials(Renderer renderer) => PreviewMaterials.Original(renderer, forAssetWrite: true);

        static string PutLod0s(Material suggested) => suggested != null ? $"puts LOD0's \"{suggested.name}\" there" : null;

        /// <summary>Appends the material issues of <paramref name="entries"/> and their FBX imports.</summary>
        internal static void Scan(IReadOnlyList<MeshEntry> entries, List<Issue> issues)
        {
            // Build LOD0 material map: groupKey → Material[]
            var lod0Mats = new Dictionary<string, Material[]>();
            foreach (var e in entries)
            {
                if (e.lodIndex != 0 || e.renderer == null) continue;
                string key = e.meshGroupKey ?? e.renderer.name;
                if (!lod0Mats.ContainsKey(key))
                    lod0Mats[key] = OwnMaterials(e.renderer);
            }

            foreach (var e in entries)
            {
                if (e.renderer == null || e.meshFilter == null) continue;
                var mats = OwnMaterials(e.renderer);
                var mesh = e.meshFilter.sharedMesh;
                if (mesh == null) continue;

                // Check null material slots (empty slots within valid submesh range)
                for (int i = 0; i < mats.Length && i < mesh.subMeshCount; i++)
                {
                    if (mats[i] == null)
                    {
                        string key = e.meshGroupKey ?? e.renderer.name;
                        Material suggested = null;
                        if (lod0Mats.TryGetValue(key, out var l0Null) && i < l0Null.Length)
                            suggested = Usable(l0Null[i]);

                        issues.Add(new Issue
                        {
                            kind = Issue.Kind.NullSlot,
                            renderer = e.renderer,
                            submeshIndex = i,
                            current = null,
                            suggested = suggested,
                            description = $"{e.renderer.name}: slot {i} has no material" + (suggested == null ? PickIt : ""),
                            repair = PutLod0s(suggested),
                        });
                    }
                }

                // Check hidden shaders
                for (int i = 0; i < mats.Length; i++)
                {
                    if (mats[i] == null) continue;
                    if (mats[i].shader.name.StartsWith(CheckerTexturePreview.ToolShaderPrefix))
                    {
                        string key = e.meshGroupKey ?? e.renderer.name;
                        Material suggested = null;
                        if (lod0Mats.TryGetValue(key, out var l0) && i < l0.Length)
                            suggested = Usable(l0[i]);

                        issues.Add(new Issue
                        {
                            kind = Issue.Kind.HiddenShader,
                            renderer = e.renderer,
                            submeshIndex = i,
                            current = mats[i],
                            suggested = suggested,
                            description = $"{e.renderer.name}: a preview material of Mesh Lab is left in slot {i}" + (suggested == null ? PickIt : ""),
                            repair = PutLod0s(suggested),
                        });
                    }
                }

                // Check LOD1+ material mismatch with LOD0
                if (e.lodIndex > 0)
                {
                    string key = e.meshGroupKey ?? e.renderer.name;
                    if (lod0Mats.TryGetValue(key, out var l0))
                    {
                        int count = Mathf.Min(mats.Length, l0.Length);
                        for (int i = 0; i < count; i++)
                        {
                            // A slot empty here or in LOD0 is a finding of its own.
                            if (mats[i] == l0[i] || mats[i] == null || Usable(l0[i]) == null) continue;
                            // Skip if already flagged as a preview material
                            if (Usable(mats[i]) == null) continue;
                            issues.Add(new Issue
                            {
                                kind = Issue.Kind.MismatchedMaterial,
                                renderer = e.renderer,
                                submeshIndex = i,
                                current = mats[i],
                                suggested = l0[i],
                                description = $"{e.renderer.name} (LOD{e.lodIndex}): slot {i} has \"{mats[i].name}\", LOD0 has \"{l0[i].name}\"",
                                repair = PutLod0s(l0[i]),
                            });
                        }
                    }
                }

                // Check extra material slots
                if (mats.Length > mesh.subMeshCount)
                {
                    issues.Add(new Issue
                    {
                        kind = Issue.Kind.ExtraSlot,
                        renderer = e.renderer,
                        submeshIndex = mesh.subMeshCount,
                        current = null,
                        suggested = null,
                        description = $"{e.renderer.name}: {mats.Length} material slots for a mesh with {(mesh.subMeshCount == 1 ? "1 part" : mesh.subMeshCount + " parts")}; the last part is drawn again for each slot too many",
                        repair = mats.Length - mesh.subMeshCount == 1 ? "removes the last slot" : $"removes the last {mats.Length - mesh.subMeshCount} slots",
                    });
                }

                // Check duplicate material slots (same material in multiple submeshes)
                if (mats.Length > 1 && mesh.subMeshCount > 1)
                {
                    var seen = new Dictionary<int, int>(); // materialInstanceID → first slot index
                    for (int i = 0; i < mats.Length && i < mesh.subMeshCount; i++)
                    {
                        if (mats[i] == null) continue;
                        int matId = mats[i].GetInstanceID();
                        if (seen.TryGetValue(matId, out int firstSlot))
                        {
                            issues.Add(new Issue
                            {
                                kind = Issue.Kind.DuplicateSlot,
                                renderer = e.renderer,
                                submeshIndex = i,
                                current = mats[i],
                                suggested = null,
                                description = $"{e.renderer.name}: \"{mats[i].name}\" is in slots {firstSlot} and {i}, which costs a draw call more",
                                repair = "joins the two slots",
                            });
                        }
                        else
                        {
                            seen[matId] = i;
                        }
                    }
                }
            }

            // Scan FBX importer material remaps
            var fbxPaths = new HashSet<string>();
            foreach (var e in entries)
            {
                Mesh m = e.fbxMesh ?? e.originalMesh;
                if (m == null) continue;
                string p = AssetDatabase.GetAssetPath(m);
                if (!string.IsNullOrEmpty(p) && p.EndsWith(".fbx", System.StringComparison.OrdinalIgnoreCase))
                    fbxPaths.Add(p);
            }

            // Collect correct materials from LOD0 scene renderers
            var correctMats = new Dictionary<string, Material>();
            foreach (var e in entries)
            {
                if (e.lodIndex != 0 || e.renderer == null) continue;
                foreach (var mat in OwnMaterials(e.renderer))
                {
                    if (mat != null && !mat.shader.name.StartsWith(CheckerTexturePreview.ToolShaderPrefix))
                        correctMats[mat.name] = mat;
                }
            }

            foreach (string fbxPath in fbxPaths)
            {
                var imp = AssetImporter.GetAtPath(fbxPath) as ModelImporter;
                if (imp == null) continue;
                string fbxName = System.IO.Path.GetFileName(fbxPath);

                // Check external object map (user remaps)
                var map = imp.GetExternalObjectMap();
                foreach (var kvp in map)
                {
                    if (kvp.Key.type != typeof(Material)) continue;
                    string sourceName = kvp.Key.name;
                    if (string.IsNullOrEmpty(sourceName)) continue;

                    // Check SOURCE name (material name baked into FBX).
                    // Both naming generations must be matched: these names are baked
                    // into FBX files already on disk, so assets exported before the
                    // Hidden/LightmapUvTool -> Hidden/UnityMeshLab rename still carry
                    // the legacy prefix and must stay cleanable.
                    bool sourceIsHidden = sourceName.StartsWith("Hidden_UnityMeshLab")
                                       || sourceName.StartsWith("Hidden/UnityMeshLab")
                                       || sourceName.StartsWith("Hidden_LightmapUvTool")
                                       || sourceName.StartsWith("Hidden/LightmapUvTool");
                    bool sourceIsDefault = sourceName == "Lit" || sourceName == "Standard"
                                        || sourceName == "No Name";

                    if (sourceIsHidden || sourceIsDefault)
                    {
                        var mat = kvp.Value as Material;
                        issues.Add(new Issue
                        {
                            kind = Issue.Kind.ImporterRemap,
                            fbxPath = fbxPath,
                            remapSourceName = sourceName,
                            current = mat,
                            suggested = mat, // remap is already correct, FBX needs re-export
                            description = $"{fbxName}: a material in the file is named \"{sourceName}\"" +
                                (mat != null ? $" (the import shows \"{mat.name}\" for it)" : "") +
                                "; Overwrite FBX writes the right name"
                        });
                    }
                }

                // Also check FBX embedded materials (not yet remapped)
                var subAssets = AssetDatabase.LoadAllAssetsAtPath(fbxPath);
                foreach (var asset in subAssets)
                {
                    var mat = asset as Material;
                    if (mat == null) continue;

                    bool isHidden = mat.name.StartsWith("Hidden_UnityMeshLab")
                                 || mat.name.StartsWith("Hidden_LightmapUvTool")
                                 || mat.shader.name.StartsWith(CheckerTexturePreview.ToolShaderPrefix);
                    bool isDefault = mat.name == "Lit" || mat.name == "No Name"
                                  || (mat.name == "Standard" && mat.shader.name == "Standard");

                    // Skip if already covered by remap scan
                    bool alreadyCovered = false;
                    foreach (var kvp in map)
                    {
                        if (kvp.Key.type == typeof(Material) && kvp.Key.name == mat.name)
                        { alreadyCovered = true; break; }
                    }
                    if (alreadyCovered) continue;

                    if (isHidden || isDefault)
                    {
                        Material suggested = null;
                        if (correctMats.TryGetValue(mat.name, out var found))
                            suggested = found;

                        issues.Add(new Issue
                        {
                            kind = Issue.Kind.ImporterRemap,
                            fbxPath = fbxPath,
                            remapSourceName = mat.name,
                            current = mat,
                            suggested = suggested,
                            description = $"{fbxName}: a material in the file is named \"{mat.name}\", the name a preview or an export left; " +
                                "Overwrite FBX writes the right name"
                        });
                    }
                }
            }
        }

        /// <summary>
        /// Fixes the scene's renderer issues among <paramref name="issues"/> in one Undo group: a slot takes its
        /// suggestion, extra slots go, slots sharing a material become one submesh. Importer remaps are not
        /// fixed here: they need the FBX overwritten.
        /// </summary>
        internal static void Fix(List<Issue> issues)
        {
            using var _undo = MeshHygieneUtility.BeginUndoGroup("Cleanup: Fix Materials");
            var processed = new HashSet<Renderer>();

            // Fix scene renderer issues
            foreach (var issue in issues)
            {
                if (issue.kind == Issue.Kind.ImporterRemap) continue;

                var r = issue.renderer;
                if (r == null) continue;

                Undo.RecordObject(r, "Cleanup Materials");
                var mats = r.sharedMaterials;

                switch (issue.kind)
                {
                    case Issue.Kind.NullSlot:
                    case Issue.Kind.HiddenShader:
                    case Issue.Kind.MismatchedMaterial:
                        if (issue.suggested != null && issue.submeshIndex < mats.Length)
                        {
                            mats[issue.submeshIndex] = issue.suggested;
                            r.sharedMaterials = mats;
                            UvtLog.Info($"Fixed material [{issue.submeshIndex}] on {r.name}");
                        }
                        else
                        {
                            UvtLog.Warn($"No LOD0 material available for {r.name} slot [{issue.submeshIndex}]");
                        }
                        break;

                    case Issue.Kind.ExtraSlot:
                        if (!processed.Contains(r))
                        {
                            var mesh = r.GetComponent<MeshFilter>()?.sharedMesh;
                            if (mesh != null)
                            {
                                var trimmed = new Material[mesh.subMeshCount];
                                Array.Copy(mats, trimmed, Mathf.Min(mats.Length, trimmed.Length));
                                r.sharedMaterials = trimmed;
                                UvtLog.Info($"Trimmed materials on {r.name}: {mats.Length} → {trimmed.Length}");
                            }
                            processed.Add(r);
                        }
                        break;
                }
            }

            // Fix duplicate material slots — merge submeshes sharing the same material
            var dupRenderers = new HashSet<Renderer>();
            foreach (var issue in issues)
            {
                if (issue.kind != Issue.Kind.DuplicateSlot) continue;
                if (issue.renderer == null || dupRenderers.Contains(issue.renderer)) continue;
                dupRenderers.Add(issue.renderer);

                var mf = issue.renderer.GetComponent<MeshFilter>();
                if (mf == null) continue;
                var mesh = mf.sharedMesh;
                if (mesh == null || mesh.subMeshCount <= 1) continue;

                var mats = issue.renderer.sharedMaterials;

                // Group submeshes by material
                var matGroups = new Dictionary<int, List<int>>(); // matInstanceID → list of submesh indices
                for (int s = 0; s < mesh.subMeshCount && s < mats.Length; s++)
                {
                    int matId = mats[s] != null ? mats[s].GetInstanceID() : -1;
                    if (!matGroups.ContainsKey(matId))
                        matGroups[matId] = new List<int>();
                    matGroups[matId].Add(s);
                }

                if (matGroups.Count == mesh.subMeshCount) continue; // no duplicates

                // A readable copy through MeshData: no importer flip, no reimport.
                var newMesh = MeshAccess.ReadableCopy(mesh);
                newMesh.name = mesh.name;

                // Build merged submeshes
                var newMats = new List<Material>();
                var mergedSubs = new List<int[]>();
                foreach (var kvp in matGroups)
                {
                    var indices = kvp.Value;
                    Material mat = indices[0] < mats.Length ? mats[indices[0]] : null;
                    newMats.Add(mat);

                    // Combine triangle indices from all submeshes in this group
                    var combinedTris = new List<int>();
                    foreach (int s in indices)
                        combinedTris.AddRange(newMesh.GetTriangles(s));
                    mergedSubs.Add(combinedTris.ToArray());
                }

                // Apply to new mesh
                newMesh.subMeshCount = mergedSubs.Count;
                for (int s = 0; s < mergedSubs.Count; s++)
                    newMesh.SetTriangles(mergedSubs[s], s);

                // The copy exists only in the scene: Undo takes it away again with the assignment.
                Undo.RegisterCreatedObjectUndo(newMesh, "Merge Duplicate Material Slots");
                Undo.RecordObject(mf, "Merge Duplicate Material Slots");
                mf.sharedMesh = newMesh;
                Undo.RecordObject(issue.renderer, "Merge Duplicate Material Slots");
                issue.renderer.sharedMaterials = newMats.ToArray();

                UvtLog.Info($"Merged submeshes on {issue.renderer.name}: {mesh.subMeshCount} → {mergedSubs.Count} submeshes");
            }

            // ImporterRemap issues are not fixable — they require "Overwrite Source FBX"
        }
    }
}
