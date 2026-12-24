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
            /// <summary>The mesh a duplicate slot is joined in; null for the other kinds.</summary>
            public MeshEntry entry;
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

            public string Description => description;
            public string Key => $"{kind}:{CleanupFindings.KeyOf(renderer)}:{slotKey ?? submeshIndex.ToString()}:{fbxPath}:{remapSourceName}";
            public string Repair => repair;
            public bool LeftOut { get; set; }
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

        // The part under one material each slot is of (SubmeshTopology.MaterialParts); a slot past the mesh's submeshes
        // is a part of its own.
        static int[] PartsOfSlots(Material[] materials, Mesh mesh)
        {
            var partOf = new int[mesh != null ? Mathf.Max(materials.Length, mesh.subMeshCount) : materials.Length];
            var parts = mesh != null ? SubmeshTopology.MaterialParts(mesh, materials) : new List<List<int>>();
            for (int p = 0; p < parts.Count; p++) foreach (int slot in parts[p]) partOf[slot] = p;
            for (int slot = mesh != null ? mesh.subMeshCount : 0, next = parts.Count; slot < partOf.Length; slot++) partOf[slot] = next++;
            return partOf;
        }

        static Material[] PartMaterials(Material[] materials, Mesh mesh)
        {
            var partOf = PartsOfSlots(materials, mesh);
            return Enumerable.Range(0, materials.Length).GroupBy(slot => partOf[slot]).OrderBy(part => part.Key)
                .Select(part => materials[part.First()]).ToArray();
        }

        static string PutLod0s(Material suggested) => suggested != null ? $"puts LOD0's \"{suggested.name}\" there" : null;

        /// <summary>Appends the material issues of <paramref name="entries"/> and their FBX imports.</summary>
        internal static void Scan(IReadOnlyList<MeshEntry> entries, List<Issue> issues)
        {
            // LOD0's materials by mesh group, one per part under one material: with Keep Quads one material can stand
            // in two slots of one LOD (its quads, its triangles) and in one of another, so slot numbers do not compare.
            var lod0Mats = new Dictionary<string, Material[]>();
            foreach (var e in entries)
            {
                if (e.lodIndex != 0 || e.renderer == null) continue;
                string key = e.meshGroupKey ?? e.renderer.name;
                if (!lod0Mats.ContainsKey(key))
                    lod0Mats[key] = PartMaterials(OwnMaterials(e.renderer), e.meshFilter != null ? e.meshFilter.sharedMesh : null);
            }

            foreach (var e in entries)
            {
                if (e.renderer == null || e.meshFilter == null) continue;
                var mats = OwnMaterials(e.renderer);
                var mesh = e.meshFilter.sharedMesh;
                if (mesh == null) continue;
                var partOf = PartsOfSlots(mats, mesh);

                // Check null material slots (empty slots within valid submesh range)
                for (int i = 0; i < mats.Length && i < mesh.subMeshCount; i++)
                {
                    if (mats[i] == null)
                    {
                        string key = e.meshGroupKey ?? e.renderer.name;
                        Material suggested = null;
                        if (lod0Mats.TryGetValue(key, out var l0Null) && partOf[i] < l0Null.Length)
                            suggested = Usable(l0Null[partOf[i]]);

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
                        if (lod0Mats.TryGetValue(key, out var l0) && partOf[i] < l0.Length)
                            suggested = Usable(l0[partOf[i]]);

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
                        for (int i = 0; i < mats.Length; i++)
                        {
                            var own = partOf[i] < l0.Length ? l0[partOf[i]] : null;
                            // A slot empty here or in LOD0 is a finding of its own.
                            if (mats[i] == own || mats[i] == null || Usable(own) == null) continue;
                            // Skip if already flagged as a preview material
                            if (Usable(mats[i]) == null) continue;
                            issues.Add(new Issue
                            {
                                kind = Issue.Kind.MismatchedMaterial,
                                renderer = e.renderer,
                                submeshIndex = i,
                                current = mats[i],
                                suggested = own,
                                description = $"{e.renderer.name} (LOD{e.lodIndex}): slot {i} has \"{mats[i].name}\", LOD0 has \"{own.name}\"",
                                repair = PutLod0s(own),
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

                // Check duplicate material slots (same material in multiple submeshes; its quads and its triangles are
                // two submeshes of a Keep Quads import, which no join makes one)
                if (mats.Length > 1 && mesh.subMeshCount > 1)
                {
                    // An FBX model's slots are its node's: a save cannot drop one, and refuses the whole file, with every
                    // other change waiting for it, when the model in the scene has fewer.
                    bool keepsSlots = MeshHygieneUtility.FromFbx(e);
                    var seen = new Dictionary<(int material, MeshTopology topology), int>(); // → first slot index
                    for (int i = 0; i < mats.Length && i < mesh.subMeshCount; i++)
                    {
                        if (mats[i] == null) continue;
                        int matId = mats[i].GetInstanceID();
                        var part = (matId, mesh.GetTopology(i));
                        if (seen.TryGetValue(part, out int firstSlot))
                        {
                            issues.Add(new Issue
                            {
                                kind = Issue.Kind.DuplicateSlot,
                                renderer = e.renderer,
                                entry = e,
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
                            seen[part] = i;
                        }
                    }
                }
            }

            // Scan FBX importer material remaps
            foreach (string fbxPath in SidecarStore.FbxPaths(entries))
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
                        issues.Add(new Issue
                        {
                            kind = Issue.Kind.ImporterRemap,
                            fbxPath = fbxPath,
                            remapSourceName = mat.name,
                            current = mat,
                            description = $"{fbxName}: a material in the file is named \"{mat.name}\", the name a preview or an export left" + RenameIt
                        });
                    }
                }
            }
        }

        /// <summary>
        /// Fixes the scene's renderer issues among <paramref name="issues"/> in one Undo group: a slot takes its
        /// suggestion, extra slots go, a slot with the material of an earlier one joins it. A material's name in the
        /// file is not fixed here: it is the 3D program's. True when slots were joined, which changes meshes.
        /// </summary>
        internal static bool Fix(List<Issue> issues)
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
                            MeshHygieneUtility.RecordOverride(r);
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
                                MeshHygieneUtility.RecordOverride(r);
                                UvtLog.Info($"Trimmed materials on {r.name}: {mats.Length} → {trimmed.Length}");
                            }
                            processed.Add(r);
                        }
                        break;
                }
            }

            // The slots of a renderer in one go: each index is the scan's, and joining a slot moves those after it.
            var joined = new List<Mesh>();
            MeshUsers users = null;
            foreach (var slots in issues.Where(i => i.kind == Issue.Kind.DuplicateSlot && i.renderer != null).GroupBy(i => i.entry))
            {
                users ??= new MeshUsers();
                var mesh = JoinSlots(slots.Key, new HashSet<int>(slots.Select(i => i.submeshIndex)), users);
                if (mesh != null) joined.Add(mesh);
            }
            VertexChannels.RaiseChanged(joined);
            return joined.Count > 0;
        }

        const string JoinUndo = "Merge Duplicate Material Slots";

        /// <summary>
        /// Joins each of <paramref name="slots"/> into the first slot of the entry's renderer with the same material, in the
        /// entry's own mesh where it alone shows it and else on a copy, as the tab's other mesh fixes edit one, and returns
        /// the mesh it has now; null when nothing was joined. Every other slot stays: another pair left without its tick,
        /// and empty slots, which share nothing.
        /// </summary>
        static Mesh JoinSlots(MeshEntry entry, HashSet<int> slots, MeshUsers users)
        {
            var renderer = entry.renderer;
            var mesh = entry.originalMesh ?? entry.fbxMesh;
            if (mesh == null || mesh.subMeshCount <= 1) return null;
            // The slots were read off the mesh shown. It may be the one a working copy of UV2 Transfer was taken from, with the
            // same parts; one put there since the model was read is not this entry's to edit.
            var shown = entry.meshFilter != null ? entry.meshFilter.sharedMesh : null;
            if (shown == null || shown != mesh && (shown != entry.Baseline || shown.subMeshCount != mesh.subMeshCount))
            {
                UvtLog.Warn($"[Cleanup] {renderer.name}: shows another mesh than when the model was read, so its slots stay. Select the model again, then check it again.");
                return null;
            }
            var into = JoinedParts(renderer, mesh, slots);
            int parts = into.Length;
            var kept = Enumerable.Range(0, parts).Where(s => into[s] == s).ToList();
            if (kept.Count == parts) return null;

            var edited = MeshHygieneUtility.CopyToEdit(entry, out _);
            if (edited == null) return null;
            var topology = kept.Select(k => edited.GetTopology(k)).ToList();
            var indices = kept.Select(k => Enumerable.Range(0, parts).Where(s => into[s] == k)
                .SelectMany(s => edited.GetIndices(s)).ToArray()).ToList();
            edited.subMeshCount = kept.Count;
            for (int k = 0; k < kept.Count; k++) edited.SetIndices(indices[k], topology[k], k);

            // The slots are this renderer's: another one that shows the mesh keeps its parts.
            var placed = MeshHygieneUtility.PutInPlace(entry, edited, JoinUndo, users, forThisRenderer: true);
            if (placed == null)
            {
                UnityEngine.Object.DestroyImmediate(edited);
                return null;
            }
            var mats = renderer.sharedMaterials;
            Undo.RecordObject(renderer, JoinUndo);
            renderer.sharedMaterials = kept.Where(k => k < mats.Length).Select(k => mats[k]).Concat(mats.Skip(parts)).ToArray();
            MeshHygieneUtility.RecordOverride(renderer);

            UvtLog.Info($"Merged submeshes on {renderer.name}: {parts} → {kept.Count} submeshes");
            return placed;
        }

        // The part each part of the mesh goes to: itself, or for one of the slots the first with its material.
        static int[] JoinedParts(Renderer renderer, Mesh mesh, HashSet<int> slots)
        {
            var mats = renderer.sharedMaterials;
            int parts = mesh.subMeshCount;

            // The slot a part goes to: its own, or the first with its material and its kind of face.
            int SlotOf(int s)
            {
                if (!slots.Contains(s) || s >= mats.Length || mats[s] == null || !MeshFaces.Is(mesh.GetTopology(s))) return s;
                if (s == parts - 1 && mats.Length > parts)
                {
                    // A slot too many draws the last part again: with another part last it would draw that one.
                    UvtLog.Warn($"[Cleanup] {renderer.name}: slot {s} is not joined while the renderer has more slots than the mesh has parts.");
                    return s;
                }
                return Enumerable.Range(0, s + 1).First(first => mats[first] == mats[s] && mesh.GetTopology(first) == mesh.GetTopology(s));
            }
            return Enumerable.Range(0, parts).Select(SlotOf).ToArray();
        }
    }
}
