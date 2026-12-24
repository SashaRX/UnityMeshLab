using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>
    /// Split-by-material and merge-same-material over a LODGroup's renderers: the one
    /// implementation behind the Cleanup and LOD Setup tabs (each used to carry its
    /// own, and they had drifted — one dropped tangents, colours and UV2 on merge, the
    /// other lost static flags on split). Scan finds the candidates; the two operations
    /// take the candidates the user kept, do the geometry with every vertex attribute
    /// (positions, normals, tangents, colours, bone weights, all eight UV channels at
    /// their stored width), keep the renderer settings and static flags, record Undo for
    /// everything they touch, rewrite the LODGroup in place and record prefab-instance
    /// modifications. Names follow <see cref="MeshNaming"/>.
    /// </summary>
    internal static class MeshSplitMerge
    {
        /// <summary>A renderer whose mesh has several parts (<see cref="SubmeshTopology.MaterialParts"/>): one child per material after the split.</summary>
        public sealed class SplitCandidate
        {
            public MeshEntry entry;
            public bool include = true;
            /// <summary>The names of the objects the split makes, one per material; a part without faces makes none.</summary>
            internal List<string> parts;
        }

        /// <summary>Single-material renderers of one LOD level sharing a material: one mesh after the merge.</summary>
        public sealed class MergeGroup
        {
            public int lodIndex;
            public Material material;
            public List<MeshEntry> entries = new List<MeshEntry>();
            public bool include = true;
        }

        public sealed class Report
        {
            public List<SplitCandidate> split = new List<SplitCandidate>();
            public List<MergeGroup> merge = new List<MergeGroup>();
        }

        /// <summary>Split candidates (multi-submesh meshes) and merge groups (single-material meshes per LOD and material) of the context.</summary>
        public static Report Scan(UvToolContext ctx)
        {
            var report = new Report();
            var mergeMap = new Dictionary<(int lod, int material), MergeGroup>();
            for (int li = 0; li < ctx.LodCount; li++)
                foreach (var e in ctx.ForLod(li))
                {
                    var mesh = e.originalMesh ?? e.fbxMesh;
                    if (mesh == null || e.renderer == null) continue;
                    // The object's own materials, also while a preview shows its own on it.
                    var mats = PreviewMaterials.Original(e.renderer, forAssetWrite: true);
                    int parts = SubmeshTopology.MaterialParts(mesh, mats).Count;
                    if (parts > 1) report.split.Add(new SplitCandidate { entry = e, parts = PartNames(e.renderer.name, mesh, mats) });
                    if (parts == 1 && mats.Length == mesh.subMeshCount && mats[0] != null)
                    {
                        var key = (li, mats[0].GetInstanceID());
                        if (!mergeMap.TryGetValue(key, out var group))
                            mergeMap[key] = group = new MergeGroup { lodIndex = li, material = mats[0] };
                        group.entries.Add(e);
                    }
                }
            foreach (var group in mergeMap.Values)
                if (group.entries.Count > 1) report.merge.Add(group);
            UvtLog.Info($"Split/Merge scan: {report.split.Count} split candidate(s), {report.merge.Count} merge group(s).");
            return report;
        }

        // The readable copies made of meshes imported without Read/Write, destroyed with the scope.
        readonly struct ReadableCopies : System.IDisposable
        {
            readonly List<Mesh> meshes;
            public ReadableCopies(Mesh first) { meshes = new List<Mesh>(); if (first != null) meshes.Add(first); }
            public void Add(Mesh mesh) => meshes.Add(mesh);
            public void Dispose() { foreach (var mesh in meshes) if (mesh != null) Object.DestroyImmediate(mesh); }
        }

        static List<string> PartNames(string name, Mesh mesh, Material[] mats)
        {
            string baseName = MeshNaming.SplitLodSuffix(name, out string lodSuffix);
            return SubmeshTopology.MaterialParts(mesh, mats).Where(piece => !NoFaces(mesh, piece))
                .Select(piece => PartName(baseName, lodSuffix, mats, piece[0])).ToList();
        }

        static bool NoFaces(Mesh mesh, List<int> submeshes) => submeshes.TrueForAll(s => MeshFaces.TriangleCount(mesh, s) == 0);

        static string PartName(string baseName, string lodSuffix, Material[] materials, int submesh)
            => $"{baseName}_{(submesh < materials.Length && materials[submesh] != null ? materials[submesh].name : $"mat{submesh}")}{lodSuffix}";

        /// <summary>
        /// Replaces every included candidate by one child per part under one material, named
        /// <c>{base}_{material}{lodSuffix}</c> (the LOD suffix stays last so the group
        /// key still pairs them), with the source renderer's settings and static flags,
        /// slotted into the LODGroup where the source was. In a model without a LODGroup shown alone
        /// or from its own object, the source object stays as the container of its parts and the
        /// context shows it again, so the parts stay the model the tab works on.
        /// Returns how many were split.
        /// </summary>
        public static int SplitByMaterial(UvToolContext ctx, IEnumerable<SplitCandidate> candidates, string undoLabel)
        {
            RestorePreviews();
            using var _undo = MeshHygieneUtility.BeginUndoGroup(undoLabel);
            int split = 0;
            GameObject shownContainer = null;
            foreach (var sc in candidates)
            {
                if (sc == null || !sc.include) continue;
                var e = sc.entry;
                var srcMesh = e?.originalMesh ?? e?.fbxMesh;
                if (srcMesh == null || e.renderer == null || e.meshFilter == null) continue;
                // A mesh imported without Read/Write is read through a copy; the importer is not touched.
                srcMesh = MeshAccess.Readable(srcMesh, out bool srcIsCopy);
                using var _srcCopy = new ReadableCopies(srcIsCopy ? srcMesh : null);
                int subCount = srcMesh.subMeshCount;
                var mats = e.renderer.sharedMaterials;
                var pieces = SubmeshTopology.MaterialParts(srcMesh, mats);
                if (pieces.Count <= 1) continue;

                if (mats.Length != subCount)
                    UvtLog.Warn($"Split '{e.renderer.name}': material count ({mats.Length}) != submesh count ({subCount}) — " +
                                (mats.Length < subCount ? "some submeshes will have no material." : "extra material slots will be dropped."));
                string baseName = MeshNaming.SplitLodSuffix(e.renderer.name, out string lodSuffix);
                var source = e.renderer.transform;
                var staticFlags = GameObjectUtility.GetStaticEditorFlags(e.renderer.gameObject);
                var container = StandaloneContainer(ctx, source);
                var created = new List<Renderer>();
                var parts = new List<(Mesh mesh, List<int> submeshes, Material material)>();
                foreach (var piece in pieces)
                {
                    int s = piece[0];
                    if (NoFaces(srcMesh, piece)) continue;
                    if (s < mats.Length && mats[s] == null)
                        UvtLog.Warn($"Split '{e.renderer.name}': material slot [{s}] is null — child '{baseName}_mat{s}{lodSuffix}' will have no material.");
                    string childName = PartName(baseName, lodSuffix, mats, s);
                    var mesh = ExtractSubmeshes(srcMesh, piece);
                    mesh.name = childName;

                    var go = new GameObject(childName);
                    Undo.RegisterCreatedObjectUndo(go, undoLabel);
                    PlacePart(go.transform, source, container);
                    GameObjectUtility.SetStaticEditorFlags(go, staticFlags);
                    go.AddComponent<MeshFilter>().sharedMesh = mesh;
                    var mr = go.AddComponent<MeshRenderer>();
                    mr.sharedMaterials = Enumerable.Repeat(s < mats.Length ? mats[s] : null, piece.Count).ToArray();
                    RendererSettings.Copy(e.renderer, mr, includeMaterials: false);
                    created.Add(mr);
                    parts.Add((mesh, piece, mr.sharedMaterial));
                }
                if (created.Count == 0)
                {
                    UvtLog.Warn($"Split '{e.renderer.name}': every submesh is empty; nothing to split, the object stays.");
                    continue;
                }
                // Read before the source goes: the node of its FBX that the save takes apart.
                foreach (var record in MeshSplitRecords.ForSplit(e, parts, container != null)) MeshSplitRecords.Add(record);
                ReplaceInLodGroup(ctx.LodGroup, e.renderer, created, undoLabel);
                UvtLog.Info($"Split {e.renderer.name}: {pieces.Count} materials → {created.Count} objects");
                if (container != null) { RemoveRendering(source.gameObject); shownContainer = source.gameObject; }
                else RemoveSource(e.renderer.gameObject);
                split++;
            }
            UvtLog.Info($"Split {split} multi-material mesh(es).");
            if (split > 0 && shownContainer != null) ctx.RefreshStandaloneHierarchy(shownContainer);
            else if (split > 0) ctx.RefreshShown();
            return split;
        }

        /// <summary>
        /// Merges every included group into its first renderer: the other renderers'
        /// geometry is brought into the first one's local space with every attribute,
        /// the first object keeps its components, references and static flags and is
        /// renamed <c>{base}_LOD{n}</c> (in a model without a LODGroup it keeps its name), the
        /// others leave the LODGroup and are destroyed.
        /// When the objects are nodes of the first one's FBX, the merge is a scene edit of the
        /// first node's mesh with a <see cref="MeshMergeRecords"/> entry: Overwrite FBX writes
        /// the merged geometry into that node and removes the other nodes from the file.
        /// Returns how many groups were merged.
        /// </summary>
        public static int MergeSameMaterial(UvToolContext ctx, IEnumerable<MergeGroup> groups, string undoLabel)
        {
            RestorePreviews();
            using var _undo = MeshHygieneUtility.BeginUndoGroup(undoLabel);
            int merged = 0;
            foreach (var group in groups)
            {
                if (group == null || !group.include || group.entries.Count < 2) continue;
                var first = group.entries[0];
                if (first.renderer == null || first.meshFilter == null) continue;
                var firstMesh = first.originalMesh ?? first.fbxMesh;
                if (firstMesh == null) continue;
                // Read before anything is destroyed: which nodes of the first object's FBX the merge takes in.
                var record = FileRecord(group);
                // The save copies the file's polygons only for a merge of the file's own meshes.
                bool fromFile = record != null && group.entries.TrueForAll(e => e?.renderer == null || MeshMergeRecords.FileInputUntouched(e));
                var parts = new List<(Mesh mesh, Matrix4x4 toFirst)>();
                var destroy = new List<GameObject>();
                var absorbedEdits = new List<(Mesh edit, MeshFilter filter)>();
                using var copies = new ReadableCopies(null);
                Matrix4x4 worldToFirst = first.renderer.transform.worldToLocalMatrix;
                foreach (var e in group.entries)
                {
                    var mesh = e.originalMesh ?? e.fbxMesh;
                    if (mesh == null || e.renderer == null) continue;
                    // A mesh imported without Read/Write is read through a copy; the importer is not touched.
                    mesh = MeshAccess.Readable(mesh, out bool isCopy);
                    if (isCopy) copies.Add(mesh);
                    parts.Add((mesh, worldToFirst * e.renderer.transform.localToWorldMatrix));
                    if (e != first) destroy.Add(e.renderer.gameObject);
                    if (e.sceneEditMesh != null && !EditorUtility.IsPersistent(e.sceneEditMesh)) absorbedEdits.Add((e.sceneEditMesh, e.meshFilter));
                }
                if (parts.Count < 2) continue;

                // In a LODGroup the kept object is named for its LOD; a model without one keeps its name.
                string name = ctx.LodGroup != null ? MeshNaming.LodName(MeshNaming.StripLod(first.renderer.name), group.lodIndex) : first.renderer.name;
                var mergedMesh = Combine(parts, name);
                Undo.RegisterCreatedObjectUndo(mergedMesh, undoLabel);
                Undo.RecordObject(first.meshFilter, undoLabel);
                Undo.RecordObject(first.renderer, undoLabel);
                Undo.RecordObject(first.renderer.gameObject, undoLabel);
                first.meshFilter.sharedMesh = mergedMesh;
                first.renderer.sharedMaterials = Enumerable.Repeat(group.material, mergedMesh.subMeshCount).ToArray();
                first.renderer.gameObject.name = name;
                // Refresh restores the context before rebuilding entries. The merge is
                // the new scene baseline, so restoration must keep it alive; a scene edit it
                // absorbed is no longer this entry's (its link stays for the Undo that brings it back).
                // From an FBX, the merged mesh is the first renderer's scene edit of its imported
                // mesh, which the FBX save writes as that node's geometry, and the record tells the
                // save which nodes the merge removed; otherwise it stands on its own.
                if (record != null)
                {
                    first.originalMesh = first.sceneEditMesh = mergedMesh;
                    record.merged = mergedMesh;
                    record.made = fromFile ? MeshMergeRecords.Content(mergedMesh) : "";
                    SceneEditRegistry.Register(first.meshFilter, first.fbxMesh, mergedMesh);
                    MeshMergeRecords.Add(record);
                }
                else
                {
                    first.fbxMesh = first.originalMesh = mergedMesh;
                    first.sceneEditMesh = null;
                }
                RemoveFromLodGroup(ctx.LodGroup, destroy, undoLabel);
                foreach (var go in destroy)
                {
                    if (go == null) continue;
                    UvtLog.Info($"Merged: {go.name}");
                    // A node with children or other components stays as their container.
                    RemoveSource(go);
                }
                // The scene edits the merge absorbed go through Undo with it: the merged state keeps
                // no copy of them, and the Undo of the merge brings them back onto their renderers.
                // One that another renderer still shows (a duplicate) stays.
                foreach (var (edit, filter) in absorbedEdits)
                    if (edit != null && !LodGroupUtility.IsMeshReferenced(edit, filter)) Undo.DestroyObjectImmediate(edit);
                if (PrefabUtility.IsPartOfPrefabInstance(first.renderer))
                {
                    PrefabUtility.RecordPrefabInstancePropertyModifications(first.renderer);
                    PrefabUtility.RecordPrefabInstancePropertyModifications(first.meshFilter);
                    PrefabUtility.RecordPrefabInstancePropertyModifications(first.renderer.gameObject);
                }
                merged++;
                UvtLog.Info($"Created merged object: {name} ({mergedMesh.vertexCount} verts)");
            }
            UvtLog.Info($"Merged {merged} group(s).");
            if (merged > 0 && ctx.LodGroup == null) ctx.RefreshShown();
            else if (merged > 0)
            {
                ctx.Refresh(ctx.LodGroup);
                ctx.LodGroup.RecalculateBounds();
                var lods = ctx.LodGroup.GetLODs();
                for (int li = 0; li < lods.Length; li++)
                    if (lods[li].renderers == null || lods[li].renderers.Length == 0)
                        UvtLog.Warn($"[Merge] LOD{li} has no renderers after merge.");
            }
            return merged;
        }

        /// <summary>
        /// What the FBX save needs to write a merge into the first object's file: its node and
        /// the nodes of the others, or why it cannot (a part from another file, or generated).
        /// Null when the first object is not from an FBX: the merge then stays a scene object.
        /// </summary>
        internal static MeshMergeRecords.Record FileRecord(MergeGroup group)
        {
            var first = group.entries[0];
            string fbxPath = first?.renderer != null && first.fbxMesh != null ? AssetDatabase.GetAssetPath(first.fbxMesh) : null;
            if (!SidecarStore.IsFbxPath(fbxPath)) return null;
            // An earlier merge keeps the node it recorded, whatever its object is called since (Merge renames it).
            var kept = MeshMergeRecords.Find(first.sceneEditMesh, fbxPath)?.kept ?? MeshMergeRecords.PartOf(first, fbxPath);
            // The kept object's node cannot be told: the merge is still the file's, refused with the reason.
            if (kept == null)
                return new MeshMergeRecords.Record
                {
                    fbxPath = fbxPath,
                    kept = new MeshMergeRecords.Part { meshName = first.fbxMesh.name, nodeName = first.renderer.name },
                    refusal = $"'{first.renderer.name}' keeps the merge but which node of '{System.IO.Path.GetFileName(fbxPath)}' it is cannot be told " +
                        "(another model's, or an unpacked object of a mesh several nodes show), so the file cannot take the merge",
                };
            var record = new MeshMergeRecords.Record { fbxPath = fbxPath, kept = kept };
            var taken = new List<MeshMergeRecords.Part>();
            foreach (var e in group.entries)
                if (e?.renderer != null && (e.originalMesh ?? e.fbxMesh) != null) AddPart(record, e, first, taken);
            return record;
        }

        // A part that is an earlier merge is the node that merge kept, and brings the nodes it took in and its refusal.
        // Two objects of this merge that are one node of the file (copies of it) would put its faces
        // in twice: refused, as is a node an earlier merge took in that is now the one kept.
        static void AddPart(MeshMergeRecords.Record record, MeshEntry e, MeshEntry first, List<MeshMergeRecords.Part> taken)
        {
            var earlier = MeshMergeRecords.Find(e.sceneEditMesh, record.fbxPath);
            if (earlier != null)
            {
                record.Refuse(earlier.refusal);
                if (earlier.absorbed.Exists(p => SameNode(p, record.kept)))
                    record.Refuse($"'{record.kept.nodeName}' was taken in by an earlier merge and is now the node kept; the file cannot hold both");
                foreach (var p in earlier.absorbed) AddAbsorbed(record, p);
            }
            if (e == first) return;
            var part = earlier?.kept ?? MeshMergeRecords.PartOf(e, record.fbxPath);
            var kept = record.kept;
            string file = System.IO.Path.GetFileName(record.fbxPath);
            if (part == null)
                record.Refuse($"'{e.renderer.name}' was merged into '{first.renderer.name}' but which node of '{file}' it is cannot be told (made in the scene, another model's, or an unpacked object of a mesh several nodes show), so the file cannot drop it");
            else if (SameNode(part, kept))
                record.Refuse($"'{e.renderer.name}' and '{first.renderer.name}' are both the FBX node '{kept.nodeName}', so the file cannot drop one of them");
            else if (taken.Exists(p => SameNode(p, part)))
                record.Refuse($"'{e.renderer.name}' is the FBX node '{part.nodeName}' a second time in this merge; the file holds its faces once");
            else
            {
                taken.Add(part);
                AddAbsorbed(record, part);
            }
        }

        static bool SameNode(MeshMergeRecords.Part a, MeshMergeRecords.Part b)
            => a.meshName == b.meshName && a.nodeName == b.nodeName;

        static void AddAbsorbed(MeshMergeRecords.Record record, MeshMergeRecords.Part part)
        {
            if (part == null || SameNode(part, record.kept)) return;
            if (!record.absorbed.Exists(p => SameNode(p, part))) record.absorbed.Add(part);
        }

        /// <summary>
        /// The faces of <paramref name="submeshes"/> of <paramref name="source"/> as a mesh
        /// of their own: vertices compacted, every attribute the source has copied
        /// (normals, tangents, colours, bone weights, all eight UV channels at their
        /// stored width), a submesh for each at its own topology. Readable source required.
        /// </summary>
        public static Mesh ExtractSubmeshes(Mesh source, IReadOnlyList<int> submeshes)
        {
            if (source == null) return null;
            var faces = submeshes.Select(s => source.GetIndices(s)).ToList();
            if (faces.TrueForAll(f => f.Length == 0)) return null;
            var used = faces.SelectMany(f => f).Distinct().ToList();
            int n = used.Count;
            var remap = new Dictionary<int, int>(n);
            for (int i = 0; i < n; i++) remap.Add(used[i], i);
            var mesh = new Mesh { name = source.name, indexFormat = n > 65535 ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16 };
            var positions = source.vertices;
            var pos = new Vector3[n];
            for (int i = 0; i < n; i++) pos[i] = positions[used[i]];
            mesh.SetVertices(pos);
            var normals = source.normals;
            if (normals != null && normals.Length == positions.Length) { var a = new Vector3[n]; for (int i = 0; i < n; i++) { a[i] = normals[used[i]]; } mesh.normals = a; }
            var tangents = source.tangents;
            if (tangents != null && tangents.Length == positions.Length) { var a = new Vector4[n]; for (int i = 0; i < n; i++) { a[i] = tangents[used[i]]; } mesh.tangents = a; }
            var colors = source.colors;
            if (colors != null && colors.Length == positions.Length) { var a = new Color[n]; for (int i = 0; i < n; i++) { a[i] = colors[used[i]]; } mesh.colors = a; }
            var weights = source.boneWeights;
            if (weights != null && weights.Length == positions.Length) { var a = new BoneWeight[n]; for (int i = 0; i < n; i++) { a[i] = weights[used[i]]; } mesh.boneWeights = a; }
            var uv = new List<Vector4>();
            for (int ch = 0; ch < 8; ch++)
            {
                uv.Clear(); source.GetUVs(ch, uv);
                if (uv.Count != positions.Length) continue;
                int dim = source.HasVertexAttribute(UvAttribute(ch)) ? source.GetVertexAttributeDimension(UvAttribute(ch)) : 2;
                var a = new List<Vector4>(n);
                for (int i = 0; i < n; i++) a.Add(uv[used[i]]);
                if (dim <= 2) mesh.SetUVs(ch, a.Select(v => (Vector2)v).ToList());
                else if (dim == 3) mesh.SetUVs(ch, a.Select(v => (Vector3)v).ToList());
                else mesh.SetUVs(ch, a);
            }
            mesh.subMeshCount = faces.Count;
            for (int s = 0; s < faces.Count; s++)
                mesh.SetIndices(System.Array.ConvertAll(faces[s], v => remap[v]), source.GetTopology(submeshes[s]), s);
            mesh.RecalculateBounds();
            return mesh;
        }

        // Every part's vertices and directions carried into the first part's space
        // (normals by the inverse transpose; a mirroring matrix flips the part's winding
        // and tangent handedness); attributes a part lacks are filled with neutral values
        // so the channel survives. Quads stay quads: parts of quads and parts of triangles
        // make one submesh of each, as a Keep Quads import has them.
        internal static Mesh Combine(List<(Mesh mesh, Matrix4x4 toFirst)> parts, string name)
        {
            bool hasNormals = false, hasTangents = false, hasColors = false;
            var hasUv = new bool[8]; var uvDim = new int[8];
            int totalVerts = 0;
            var probe = new List<Vector4>();
            foreach (var (mesh, _) in parts)
            {
                totalVerts += mesh.vertexCount;
                hasNormals |= mesh.normals != null && mesh.normals.Length == mesh.vertexCount;
                hasTangents |= mesh.tangents != null && mesh.tangents.Length == mesh.vertexCount;
                hasColors |= mesh.colors != null && mesh.colors.Length == mesh.vertexCount;
                for (int ch = 0; ch < 8; ch++)
                {
                    probe.Clear(); mesh.GetUVs(ch, probe);
                    if (probe.Count != mesh.vertexCount) continue;
                    hasUv[ch] = true;
                    int dim = mesh.HasVertexAttribute(UvAttribute(ch)) ? mesh.GetVertexAttributeDimension(UvAttribute(ch)) : 2;
                    uvDim[ch] = Mathf.Max(uvDim[ch], dim);
                }
            }
            var pos = new List<Vector3>(totalVerts);
            var normals = hasNormals ? new List<Vector3>(totalVerts) : null;
            var tangents = hasTangents ? new List<Vector4>(totalVerts) : null;
            var colors = hasColors ? new List<Color>(totalVerts) : null;
            var uvs = new List<Vector4>[8];
            for (int ch = 0; ch < 8; ch++) uvs[ch] = hasUv[ch] ? new List<Vector4>(totalVerts) : null;
            var faces = new List<(MeshTopology topology, List<int> indices)>();
            foreach (var (mesh, toFirst) in parts)
            {
                int offset = pos.Count, count = mesh.vertexCount;
                bool mirrored = toFirst.determinant < 0f;
                var normalMatrix = toFirst.inverse.transpose;
                var p = mesh.vertices;
                for (int i = 0; i < count; i++) pos.Add(toFirst.MultiplyPoint3x4(p[i]));
                if (normals != null)
                {
                    var n = mesh.normals;
                    bool own = n != null && n.Length == count;
                    for (int i = 0; i < count; i++) normals.Add(own ? normalMatrix.MultiplyVector(n[i]).normalized : Vector3.up);
                }
                if (tangents != null)
                {
                    var t = mesh.tangents;
                    bool own = t != null && t.Length == count;
                    for (int i = 0; i < count; i++)
                    {
                        if (!own) { tangents.Add(new Vector4(1, 0, 0, 1)); continue; }
                        var d = toFirst.MultiplyVector(new Vector3(t[i].x, t[i].y, t[i].z)).normalized;
                        tangents.Add(new Vector4(d.x, d.y, d.z, mirrored ? -t[i].w : t[i].w));
                    }
                }
                if (colors != null)
                {
                    var c = mesh.colors;
                    bool own = c != null && c.Length == count;
                    for (int i = 0; i < count; i++) colors.Add(own ? c[i] : Color.white);
                }
                for (int ch = 0; ch < 8; ch++)
                {
                    if (uvs[ch] == null) continue;
                    probe.Clear(); mesh.GetUVs(ch, probe);
                    bool own = probe.Count == count;
                    for (int i = 0; i < count; i++) uvs[ch].Add(own ? probe[i] : Vector4.zero);
                }
                for (int s = 0; s < mesh.subMeshCount; s++)
                {
                    var topology = mesh.GetTopology(s);
                    if (!MeshFaces.Is(topology) || mesh.GetIndexCount(s) == 0) continue;
                    int at = faces.FindIndex(f => f.topology == topology);
                    if (at < 0) { at = faces.Count; faces.Add((topology, new List<int>())); }
                    int corners = topology == MeshTopology.Quads ? 4 : 3;
                    var own = mesh.GetIndices(s);
                    // Mirrored, the corners after the first in reverse: a c b, a d c b.
                    for (int i = 0; i + corners <= own.Length; i += corners)
                        for (int k = 0; k < corners; k++) faces[at].indices.Add(own[i + (mirrored ? (corners - k) % corners : k)] + offset);
                }
            }
            var merged = new Mesh { name = name, indexFormat = pos.Count > 65535 ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16 };
            merged.SetVertices(pos);
            if (normals != null) merged.SetNormals(normals);
            if (tangents != null) merged.SetTangents(tangents);
            if (colors != null) merged.SetColors(colors);
            for (int ch = 0; ch < 8; ch++)
            {
                if (uvs[ch] == null) continue;
                if (uvDim[ch] <= 2) merged.SetUVs(ch, uvs[ch].Select(v => (Vector2)v).ToList());
                else if (uvDim[ch] == 3) merged.SetUVs(ch, uvs[ch].Select(v => (Vector3)v).ToList());
                else merged.SetUVs(ch, uvs[ch]);
            }
            merged.subMeshCount = Mathf.Max(1, faces.Count);
            for (int s = 0; s < faces.Count; s++) merged.SetIndices(faces[s].indices.ToArray(), faces[s].topology, s);
            merged.RecalculateBounds();
            return merged;
        }

        // The split source, or an object a merge took in, goes away with its mesh — unless the node carries children or
        // components beyond its mesh pair (a collider, a script), in which case the node
        // stays as their container and only its MeshFilter and MeshRenderer are removed.
        static void RemoveSource(GameObject source)
        {
            bool keepNode = source.transform.childCount > 0 || source.GetComponents<Component>().Length > 3;
            if (!keepNode) { Undo.DestroyObjectImmediate(source); return; }
            RemoveRendering(source);
        }

        // The source node kept as a container: only its renderer and mesh filter go.
        static void RemoveRendering(GameObject source)
        {
            var mr = source.GetComponent<MeshRenderer>();
            var mf = source.GetComponent<MeshFilter>();
            if (mr != null) Undo.DestroyObjectImmediate(mr);
            if (mf != null) Undo.DestroyObjectImmediate(mf);
            UvtLog.Info($"'{source.name}': the node stays as a container for its children / other components.");
        }

        // The node that holds a split's parts in a model without a LODGroup: the source itself when it
        // is the mesh shown alone or the shown model's own object, so the parts stay inside what the
        // context shows; null when they go beside the source (a LODGroup, or a mesh under the shown root).
        internal static Transform StandaloneContainer(UvToolContext ctx, Transform source)
        {
            if (ctx == null || ctx.LodGroup != null || !ctx.StandaloneMesh || source == null) return null;
            bool shownRoot = ctx.StandaloneRoot != null && ctx.StandaloneRoot.transform == source;
            return ctx.StandaloneRoot == null || shownRoot ? source : null;
        }

        // A part beside the source, where the source was, or inside the container at its origin.
        static void PlacePart(Transform part, Transform source, Transform container)
        {
            if (container != null)
            {
                part.SetParent(container, false);
                part.localPosition = Vector3.zero;
                part.localRotation = Quaternion.identity;
                part.localScale = Vector3.one;
                return;
            }
            part.SetParent(source.parent, false);
            part.localPosition = source.localPosition;
            part.localRotation = source.localRotation;
            part.localScale = source.localScale;
        }

        /// <summary>
        /// After a split was written into <paramref name="fbxPath"/> and the file reimported: a part
        /// object inside an instance of the model gives its place (its LOD slots, its materials) to
        /// the imported node of its name beside it and goes; a part with no such counterpart (the
        /// object is no instance of the model) shows the file's mesh of its name. Returns the parts
        /// that took the file's node or mesh.
        /// </summary>
        // What the user gave the part object besides its mesh and renderer (a collider, scripts,
        // child objects) moves onto the imported node before the part goes, with references to
        // the part's objects turned to the node's; a MeshCollider of the part's mesh takes the
        // node's, and a hidden or switched-off part leaves the node so.
        // The part's place, components, children, layer and visibility go to the imported node; the
        // part → node pairs go into the map every reference is remapped through once all parts are
        // adopted (a part may point at another part).
        static void CarryAdded(MeshRenderer part, MeshRenderer imported, string undoLabel, Dictionary<Object, Object> map)
        {
            map[part.gameObject] = imported.gameObject;
            map[part.transform] = imported.transform;
            map[part] = imported;
            if (part.TryGetComponent<MeshFilter>(out var filter) && imported.TryGetComponent<MeshFilter>(out var nodeFilter)) map[filter] = nodeFilter;
            KeepPlace(part.transform, imported.transform, undoLabel);
            CopyComponents(part, imported, map);
            for (int i = part.transform.childCount - 1; i >= 0; i--)
                Undo.SetTransformParent(part.transform.GetChild(i), imported.transform, true, undoLabel);
            KeepObjectSettings(part.gameObject, imported.gameObject, undoLabel);
            KeepHidden(part, imported, undoLabel);
        }

        // Every reference to an adopted part in the loaded scenes (the copied components, the moved
        // children, the nodes' own renderers, any other object) goes to the node. Transforms are left
        // alone: their references are the hierarchy, which the parts leave by being destroyed.
        static void RemapAdopted(Dictionary<Object, Object> map, string undoLabel)
        {
            if (map.Count == 0) return;
            foreach (var root in CollisionConsumers.LoadedSceneRoots())
                foreach (var component in root.GetComponentsInChildren<Component>(true))
                    if (component != null && !(component is Transform) && !map.ContainsKey(component.gameObject)) Remap(component, map, undoLabel);
        }

        // The part's layer, tag and static flags (Split copies the node's onto the parts; the user
        // may have changed them since) go to the node: a collider keeps the layer it collides on.
        static void KeepObjectSettings(GameObject part, GameObject node, string undoLabel)
        {
            var flags = GameObjectUtility.GetStaticEditorFlags(part);
            if (part.layer == node.layer && part.CompareTag(node.tag) && flags == GameObjectUtility.GetStaticEditorFlags(node)) return;
            Undo.RecordObject(node, undoLabel);
            node.layer = part.layer;
            node.tag = part.tag;
            GameObjectUtility.SetStaticEditorFlags(node, flags);
        }

        // A part the user moved keeps its place: the node takes it (as the instance's override).
        static void KeepPlace(Transform part, Transform node, string undoLabel)
        {
            if (part.localToWorldMatrix == node.localToWorldMatrix) return;
            Undo.RecordObject(node, undoLabel);
            if (part.parent == node.parent)
            {
                node.localPosition = part.localPosition;
                node.localRotation = part.localRotation;
                node.localScale = part.localScale;
            }
            else node.SetPositionAndRotation(part.position, part.rotation);
            if (PrefabUtility.IsPartOfPrefabInstance(node)) PrefabUtility.RecordPrefabInstancePropertyModifications(node);
        }

        static void CopyComponents(MeshRenderer part, MeshRenderer imported, Dictionary<Object, Object> map)
        {
            var partMesh = part.TryGetComponent<MeshFilter>(out var filter) ? filter.sharedMesh : null;
            var nodeMesh = imported.TryGetComponent<MeshFilter>(out var nodeFilter) ? nodeFilter.sharedMesh : null;
            foreach (var component in part.GetComponents<Component>())
            {
                if (component == null || component is Transform || component is MeshFilter || component is MeshRenderer) continue;
                var copy = Undo.AddComponent(imported.gameObject, component.GetType());
                if (copy == null)
                {
                    UvtLog.Warn($"[Split] '{part.name}': its {component.GetType().Name} could not be moved onto the imported node; add it there again");
                    continue;
                }
                EditorUtility.CopySerialized(component, copy);
                if (copy is MeshCollider collider && collider.sharedMesh == partMesh) collider.sharedMesh = nodeMesh;
                map[component] = copy;
            }
        }

        static void KeepHidden(MeshRenderer part, MeshRenderer imported, string undoLabel)
        {
            if (!part.enabled) imported.enabled = false;
            if (!part.gameObject.activeSelf)
            {
                Undo.RecordObject(imported.gameObject, undoLabel);
                imported.gameObject.SetActive(false);
            }
            if (!PrefabUtility.IsPartOfPrefabInstance(imported)) return;
            PrefabUtility.RecordPrefabInstancePropertyModifications(imported);
            PrefabUtility.RecordPrefabInstancePropertyModifications(imported.gameObject);
        }

        // A component's references to the part's objects point at the node's instead.
        static void Remap(Component component, Dictionary<Object, Object> map, string undoLabel)
        {
            var serialized = new SerializedObject(component);
            var property = serialized.GetIterator();
            bool changed = false;
            while (property.Next(true))
            {
                if (property.propertyType != SerializedPropertyType.ObjectReference || property.objectReferenceValue == null) continue;
                if (!map.TryGetValue(property.objectReferenceValue, out var to)) continue;
                property.objectReferenceValue = to;
                changed = true;
            }
            if (!changed) return;
            Undo.RecordObject(component, undoLabel);
            serialized.ApplyModifiedProperties();
        }

        internal static int AdoptWrittenSplits(UvToolContext ctx, string fbxPath)
        {
            if (ctx?.MeshEntries == null || string.IsNullOrEmpty(fbxPath)) return 0;
            const string undoLabel = "Adopt Written Split";
            var fileMeshes = AssetDatabase.LoadAllAssetsAtPath(fbxPath).OfType<Mesh>().ToList();
            var map = new Dictionary<Object, Object>();
            int adopted = 0;
            foreach (var entry in ctx.MeshEntries.ToList())
            {
                var record = MeshSplitRecords.Find(entry?.fbxMesh ?? entry?.originalMesh, fbxPath);
                if (record == null || record.Refused || !(entry.renderer is MeshRenderer part) || part == null) continue;
                var imported = ImportedCounterpart(part, record.name, fbxPath);
                if (imported != null)
                {
                    ReplaceInLodGroup(ctx.LodGroup, part, new List<Renderer> { imported }, undoLabel);
                    // The imported node takes what the part had: its materials and renderer settings.
                    var materials = OnSubmeshesOf(imported.GetComponent<MeshFilter>().sharedMesh, record.part, PreviewMaterials.Original(part, forAssetWrite: true));
                    Undo.RecordObject(imported, undoLabel);
                    RendererSettings.Copy(part, imported, includeMaterials: false);
                    if (!materials.SequenceEqual(imported.sharedMaterials)) imported.sharedMaterials = materials;
                    PrefabUtility.RecordPrefabInstancePropertyModifications(imported);
                    CarryAdded(part, imported, undoLabel, map);
                    adopted++;
                    continue;
                }
                var named = fileMeshes.Where(m => m.name == record.name).ToList();
                var filter = entry.meshFilter;
                if (named.Count != 1 || filter == null) continue;
                if (filter.sharedMesh != named[0])
                {
                    var own = part.sharedMaterials;
                    var fitted = OnSubmeshesOf(named[0], record.part, own);
                    Undo.RecordObject(filter, undoLabel);
                    filter.sharedMesh = named[0];
                    if (fitted.Length != own.Length)
                    {
                        Undo.RecordObject(part, undoLabel);
                        part.sharedMaterials = fitted;
                    }
                }
                adopted++;
            }
            RemapAdopted(map, undoLabel);
            // The parts go only now: until every reference is remapped, one may still point at them.
            foreach (var part in map.Keys.OfType<GameObject>().ToList()) Undo.DestroyObjectImmediate(part);
            if (adopted > 0) UvtLog.Info($"[Split] {adopted} part(s) show the nodes written into '{System.IO.Path.GetFileName(fbxPath)}'.");
            return adopted;
        }

        // A part's materials on the mesh the file gave back for it. The file has one slot for the part's quads and
        // triangles, and an edit since the split can bring them back as one submesh, where a material too many draws it
        // twice, or as two, where one too few leaves the second out.
        static Material[] OnSubmeshesOf(Mesh written, Mesh part, Material[] materials)
        {
            if (written.subMeshCount == part.subMeshCount || materials.Length == 0) return materials;
            int last = Mathf.Clamp(part.subMeshCount, 1, materials.Length) - 1;
            return Enumerable.Range(0, written.subMeshCount).Select(s => materials[Mathf.Min(s, last)])
                .Concat(materials.Skip(part.subMeshCount)).ToArray();
        }

        // The one renderer of the model's instance named <paramref name="name"/> next to the part,
        // showing a mesh of the file; null when there is none or several.
        static MeshRenderer ImportedCounterpart(MeshRenderer part, string name, string fbxPath)
        {
            var parent = part.transform.parent;
            if (parent == null) return null;
            MeshRenderer found = null;
            foreach (Transform sibling in parent)
            {
                if (sibling == part.transform || sibling.name != name || !PrefabUtility.IsPartOfPrefabInstance(sibling.gameObject)) continue;
                if (!sibling.TryGetComponent<MeshRenderer>(out var renderer) || !sibling.TryGetComponent<MeshFilter>(out var filter)) continue;
                if (filter.sharedMesh == null || !string.Equals(AssetDatabase.GetAssetPath(filter.sharedMesh), fbxPath, System.StringComparison.OrdinalIgnoreCase)) continue;
                if (found != null) return null;
                found = renderer;
            }
            return found;
        }

        static UnityEngine.Rendering.VertexAttribute UvAttribute(int channel) => UnityEngine.Rendering.VertexAttribute.TexCoord0 + channel;

        // The source renderer's slot in every LOD level takes the created renderers.
        static void ReplaceInLodGroup(LODGroup lodGroup, Renderer source, List<Renderer> created, string undoLabel)
        {
            if (lodGroup == null) return;
            Undo.RecordObject(lodGroup, undoLabel);
            var lods = lodGroup.GetLODs();
            for (int li = 0; li < lods.Length; li++)
            {
                if (lods[li].renderers == null) continue;
                var renderers = new List<Renderer>(lods[li].renderers);
                int at = renderers.IndexOf(source);
                if (at < 0) continue;
                renderers.RemoveAt(at);
                renderers.InsertRange(at, created);
                lods[li].renderers = renderers.ToArray();
            }
            lodGroup.SetLODs(lods);
            if (PrefabUtility.IsPartOfPrefabInstance(lodGroup)) PrefabUtility.RecordPrefabInstancePropertyModifications(lodGroup);
        }

        static void RemoveFromLodGroup(LODGroup lodGroup, List<GameObject> gone, string undoLabel)
        {
            if (lodGroup == null) return;
            Undo.RecordObject(lodGroup, undoLabel);
            var lods = lodGroup.GetLODs();
            for (int li = 0; li < lods.Length; li++)
            {
                if (lods[li].renderers == null) continue;
                lods[li].renderers = lods[li].renderers.Where(r => r != null && !gone.Contains(r.gameObject)).ToArray();
            }
            lodGroup.SetLODs(lods);
            if (PrefabUtility.IsPartOfPrefabInstance(lodGroup)) PrefabUtility.RecordPrefabInstancePropertyModifications(lodGroup);
        }

        // A checker or shell-colour preview swaps the renderers' materials; read the
        // real ones, and never let a preview material survive on a new child.
        // Every preview off (Checker, Shell Color, LOD Setup, each hub's Lightmap): the slots
        // show the renderers' own materials before they are read or changed.
        internal static void RestorePreviews() => PreviewSafetyGuard.RestoreAll();
    }
}
