// CleanupMaterials: the material checks of the Cleanup tab and their fixes, apart from the tab:
// empty slots, preview (hidden) shaders, LOD1+ slots that differ from LOD0, extra slots, one
// material in several slots, and bad materials an FBX import holds or remaps.
using System;
using System.Collections.Generic;
using System.Linq;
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
            /// <summary>What names the slot where its number does not last (joining a slot moves those after it); null: the number.</summary>
            public string slotKey;
            public bool leftOut;

            public string Description => description;
            public string Key => $"{kind}:{CleanupFindings.KeyOf(renderer)}:{slotKey ?? submeshIndex.ToString()}:{fbxPath}:{remapSourceName}";
            public string Repair => repair;
            public bool LeftOut { get => leftOut; set => leftOut = value; }
        }

        const string PickIt = ": pick one in the Inspector";
        // No save renames a material of a file, and a remap in the import settings leaves its name as it is.
        const string RenameIt = "; rename it in the 3D program and export the model again";
        const string KeepsSlots = "; the FBX keeps its slots, so join them in the 3D program";

        // A material that can stand in a slot; null for none and for a preview material of the tool.
        static Material Usable(Material material)
            => material != null && !CheckerTexturePreview.IsToolShader(material.shader.name) ? material : null;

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
                    if (CheckerTexturePreview.IsToolShader(mats[i].shader.name))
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
                    // An FBX model's slots are its node's: a save cannot drop one, and refuses the whole file, with every
                    // other change waiting for it, when the model in the scene has fewer.
                    bool keepsSlots = FromFbx(e);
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
                                slotKey = matId + "/" + mesh.GetIndexCount(i),
                                description = $"{e.renderer.name}: \"{mats[i].name}\" is in slots {firstSlot} and {i}, which costs a draw call more"
                                    + (keepsSlots ? KeepsSlots : ""),
                                repair = keepsSlots ? null : "joins the two slots",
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
                    if (mat != null && !CheckerTexturePreview.IsToolShader(mat.shader.name))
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
                            suggested = mat,
                            description = $"{fbxName}: a material in the file is named \"{sourceName}\"" +
                                (mat != null ? $" (the import shows \"{mat.name}\" for it)" : "") + RenameIt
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
                                 || CheckerTexturePreview.IsToolShader(mat.shader.name);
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
                            description = $"{fbxName}: a material in the file is named \"{mat.name}\", the name a preview or an export left" + RenameIt
                        });
                    }
                }
            }
        }

        /// <summary>
        /// Fixes the scene's renderer issues among <paramref name="issues"/> in one Undo group: a slot takes its
        /// suggestion, extra slots go, a slot with the material of an earlier one joins it. A material's name in the
        /// file is not fixed here: it is the 3D program's.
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

            // The slots of a renderer in one go: each index is the scan's, and joining a slot moves those after it.
            foreach (var slots in issues.Where(i => i.kind == Issue.Kind.DuplicateSlot && i.renderer != null).GroupBy(i => i.renderer))
                JoinSlots(slots.Key, new HashSet<int>(slots.Select(i => i.submeshIndex)));
        }

        /// <summary>
        /// Joins each of <paramref name="slots"/> into the first slot of <paramref name="renderer"/> with the same material,
        /// on a copy of its mesh. Every other slot stays: another pair left without its tick, and empty slots, which share
        /// nothing.
        /// </summary>
        static void JoinSlots(Renderer renderer, HashSet<int> slots)
        {
            var mf = renderer.GetComponent<MeshFilter>();
            var mesh = mf != null ? mf.sharedMesh : null;
            if (mesh == null || mesh.subMeshCount <= 1) return;
            var mats = renderer.sharedMaterials;
            int parts = mesh.subMeshCount;

            // The slot each part goes to: its own, or the first with its material.
            var into = new int[parts];
            for (int s = 0; s < parts; s++)
            {
                into[s] = s;
                if (!slots.Contains(s) || s >= mats.Length || mats[s] == null || mesh.GetTopology(s) != MeshTopology.Triangles) continue;
                if (s == parts - 1 && mats.Length > parts)
                {
                    // A slot too many draws the last part again: with another part last it would draw that one.
                    UvtLog.Warn($"[Cleanup] {renderer.name}: slot {s} is not joined while the renderer has more slots than the mesh has parts.");
                    continue;
                }
                int first = Array.IndexOf(mats, mats[s]);
                if (first < s && mesh.GetTopology(first) == MeshTopology.Triangles) into[s] = first;
            }
            var kept = Enumerable.Range(0, parts).Where(s => into[s] == s).ToList();
            if (kept.Count == parts) return;

            // A readable copy through MeshData: no importer flip, no reimport.
            var newMesh = MeshAccess.ReadableCopy(mesh);
            newMesh.name = mesh.name;
            var topology = kept.Select(k => newMesh.GetTopology(k)).ToList();
            var indices = kept.Select(k => Enumerable.Range(0, parts).Where(s => into[s] == k)
                .SelectMany(s => newMesh.GetIndices(s)).ToArray()).ToList();
            newMesh.subMeshCount = kept.Count;
            for (int k = 0; k < kept.Count; k++) newMesh.SetIndices(indices[k], topology[k], k);
            var newMats = kept.Where(k => k < mats.Length).Select(k => mats[k]).Concat(mats.Skip(parts)).ToArray();

            // The copy exists only in the scene: Undo takes it away again with the assignment.
            Undo.RegisterCreatedObjectUndo(newMesh, "Merge Duplicate Material Slots");
            Undo.RecordObject(mf, "Merge Duplicate Material Slots");
            mf.sharedMesh = newMesh;
            Undo.RecordObject(renderer, "Merge Duplicate Material Slots");
            renderer.sharedMaterials = newMats;

            UvtLog.Info($"Merged submeshes on {renderer.name}: {parts} → {kept.Count} submeshes");
        }

        // Whether an entry's mesh is an FBX's, changed in the scene or not.
        static bool FromFbx(MeshEntry entry)
        {
            var imported = entry.fbxMesh != null ? entry.fbxMesh : entry.originalMesh;
            return imported != null && SidecarStore.IsFbxPath(AssetDatabase.GetAssetPath(imported));
        }
    }
}
