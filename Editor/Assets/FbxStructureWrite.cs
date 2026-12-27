// FbxStructureWrite.cs — the geometry a save adds to or replaces in an FBX beyond
// per-vertex channels: generated LODs, collision from the sidecar, and meshes whose faces
// MeshLab changed. It is written into the same FBX document as the channel edits
// (FbxChannelWrite), through the FBX SDK, without re-exporting the file:
//
//   • a generated LOD becomes a node next to the node it was generated from, with that
//     node's transform and materials, named so Unity groups it with its siblings;
//   • collision becomes `{key}_COL` (or a `{key}_COL` container of `_COL_Hull{i}` nodes)
//     next to its source node; one already in the file with the same geometry is left alone;
//   • a mesh with changed faces gets a new FBX mesh on the same node(s);
//   • a Merge Same-Material of nodes of the file (MeshMergeRecords) is the kept node's
//     changed faces, and the nodes it merged away are removed;
//   • a renderer whose materials changed gets them in its node's slots (an FBX material
//     named after each Unity material, mapped to it on the importer).
//
// A node is removed only when a new one takes its name, a merge took it in or saved collision leaves it no place;
// a source node is renamed only to its LOD0 name beside new levels, and moved only where the save sets its pivot.
// Unity-space geometry goes
// back into control-point space through the map fitted to the source mesh's tagged import
// (FbxSpaceFit), so it lands exactly where Unity shows it, whatever the import settings.
// What cannot be placed that way is refused with the reason, and the file is not written.

#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using FbxDouble3 = Autodesk.Fbx.FbxDouble3;
using FbxMesh = Autodesk.Fbx.FbxMesh;
using FbxNode = Autodesk.Fbx.FbxNode;
using FbxScene = Autodesk.Fbx.FbxScene;
using Object = UnityEngine.Object;

namespace SashaRX.MeshLab
{
    /// <summary>What a save adds to or replaces in one FBX beyond per-vertex channels.</summary>
    internal sealed class FbxStructurePlan : IDisposable
    {
        internal sealed class NewLod
        {
            public string name, sourceName;
            public Mesh mesh;
            /// <summary>The generated renderer's materials where they differ from its source renderer's; null when they do not.</summary>
            public Material[] materials, replaced;
            /// <summary>The file has a node of this name beside the source: the write takes it out and puts the level in its place.</summary>
            public bool takesPlace;
        }

        /// <summary>A renderer whose materials differ from the ones its mesh's node gives it.</summary>
        internal sealed class MaterialEdit
        {
            /// <summary>The FBX mesh, and the node the renderer is (its GameObject's name).</summary>
            public string meshName, nodeName;
            /// <summary>
            /// The renderer is no prefab instance of the model: its node is known only by its
            /// current name, which tells nothing among several nodes of one mesh.
            /// </summary>
            public bool nameOnly;
            /// <summary>The renderer's materials, and the model's it replaces, per submesh.</summary>
            public Material[] materials, replaced;
            /// <summary>The renderer is a merge's kept object: its node is the one the merge resolves.</summary>
            public MeshMergeRecords.Part mergeKept;
        }

        /// <summary>One mesh's points moved by one vector (<see cref="pointShifts"/>).</summary>
        internal sealed class PointShift
        {
            public string name;
            public Vector3 offset;
            public Vector3[] expected;
        }

        /// <summary>
        /// A node of the file whose pivot moves (<see cref="nodeMoves"/>): the node goes to
        /// <see cref="pivot"/> (its own Unity space), the children in <see cref="kept"/> stay where they
        /// are and those in <see cref="carried"/> move with it (their points shifted as its own are).
        /// </summary>
        internal sealed class NodeMove
        {
            /// <summary>The node's path below the imported root (CollisionHierarchyAnalyzer.RelativePath).</summary>
            public string path;
            /// <summary>
            /// The node is the imported root itself, whose place in the file is the model's: it stays, and the
            /// children in <see cref="kept"/> take the move back, as the points of its own mesh do.
            /// </summary>
            public bool ofRoot;
            public Vector3 pivot;
            /// <summary>The node's placement in the imported root's space.</summary>
            public Matrix4x4 rootFromNode;
            /// <summary>A mesh of the model, and its node's placement in the root's space: what relates Unity's space to the file's.</summary>
            public string referenceMesh;
            public Matrix4x4 rootFromReference;
            /// <summary>The node's local position its import must have afterwards.</summary>
            public Vector3 expected;
            /// <summary>Its children kept in place, by path, with the local position each must import at.</summary>
            public readonly List<(string path, Vector3 expected)> kept = new List<(string, Vector3)>();
            /// <summary>Its children that move with it, by path.</summary>
            public readonly List<string> carried = new List<string>();
        }

        /// <summary>
        /// A Merge Same-Material of nodes of the file: the kept node's mesh is in
        /// <see cref="reshaped"/> with the merged geometry, and the absorbed nodes are removed.
        /// </summary>
        internal sealed class Merge
        {
            public MeshMergeRecords.Part kept;
            public readonly List<MeshMergeRecords.Part> absorbed = new List<MeshMergeRecords.Part>();
            /// <summary>
            /// The merged mesh is the merge's own, untouched since: the kept node takes the polygons
            /// of the merged nodes as the file has them, not Unity's triangles.
            /// </summary>
            public bool exact;
        }

        /// <summary>
        /// A Split by Material of a node of the file: each part becomes a node of its own, beside
        /// the source node or under it, and the source node's mesh leaves the file (the node with
        /// it, unless it stays as the parts' container or for its children).
        /// </summary>
        internal sealed class Split
        {
            public MeshMergeRecords.Part source;
            public bool underSource;
            /// <summary>The split's id (<see cref="MeshSplitRecords.Record.splitId"/>): the save takes every part of it, or none.</summary>
            public string splitId;
            public readonly List<SplitPart> parts = new List<SplitPart>();
        }

        internal sealed class SplitPart
        {
            public string name;
            public Mesh mesh;
            /// <summary>The source's submeshes the part holds, all of one material slot of the file (<see cref="MeshSplitRecords.Record.Submeshes"/>).</summary>
            public int[] submeshes = { 0 };
            /// <summary>The part renderer's material where it differs from the submesh's at the split; null when it does not.</summary>
            public Material material, replaced;
            /// <summary>The part's mesh is the split's own, untouched since: its node takes the source's polygons as the file has them.</summary>
            public bool exact;
        }

        internal readonly List<NewLod> lods = new List<NewLod>();
        internal readonly List<Split> splits = new List<Split>();
        internal readonly List<(string name, Mesh mesh)> reshaped = new List<(string, Mesh)>();
        /// <summary>
        /// FBX meshes whose result has the file's faces on fewer vertices (a Weld): their
        /// coincident control points are joined in the file, polygons and channels kept.
        /// </summary>
        internal readonly List<string> joins = new List<string>();
        /// <summary>From the sidecar; the meshes are owned by the plan.</summary>
        internal readonly List<(string key, List<Mesh> meshes, bool convex)> collisions = new List<(string, List<Mesh>, bool)>();
        internal readonly Dictionary<string, CollisionMeshEntry> collisionSources = new Dictionary<string, CollisionMeshEntry>(StringComparer.Ordinal);
        /// <summary>Keys of generated collision whose nodes leave the file though no entry written names them as replaced (a save that only removes).</summary>
        internal readonly List<string> removedCollisionKeys = new List<string>();
        /// <summary>
        /// Collision nodes made by hand that leave the file, the collision written taking their place: each one's
        /// path below the imported root (CollisionHierarchyAnalyzer.RelativePath). One that holds a node that is
        /// no collision node refuses the save; one the file does not have at that path is left out with a warning.
        /// </summary>
        internal readonly List<string> removedHandMade = new List<string>();
        internal readonly List<MaterialEdit> materials = new List<MaterialEdit>();
        internal readonly List<Merge> merges = new List<Merge>();
        /// <summary>
        /// Collision nodes to put at the model root's placement: each node's path below the
        /// imported root (CollisionHierarchyAnalyzer.RelativePath) and its mesh in the root's
        /// space, owned by the plan.
        /// </summary>
        internal readonly List<(string path, Mesh mesh)> rootPlacements = new List<(string, Mesh)>();
        /// <summary>
        /// FBX meshes whose points all move by one vector (a pivot move): the Unity mesh's name, the
        /// offset in that mesh's space, and the positions its import must have afterwards (checked by
        /// a trial import before the file is replaced). Faces, UVs, normals and nodes are kept.
        /// </summary>
        internal readonly List<PointShift> pointShifts = new List<PointShift>();
        /// <summary>
        /// Nodes whose pivot moves (a part's pivot): the node's translation takes the move, its children
        /// kept in place take it back; its points are shifted through <see cref="pointShifts"/>.
        /// </summary>
        internal readonly List<NodeMove> nodeMoves = new List<NodeMove>();
        internal readonly List<string> refusals = new List<string>();
        /// <summary>
        /// The source nodes that take the suffix <c>_LOD0</c> in the same write, so that the generated levels beside
        /// them group with them (CafeTable_Leg beside CafeTable_Leg_LOD1); null when none does.
        /// </summary>
        internal FbxNodeRename.InSave nodeRenames;
        /// <summary>A mesh written whole carries UV1 work (repack, transfer) of its own.</summary>
        internal bool wholeMeshUv1Edited;

        public bool IsEmpty => lods.Count == 0 && reshaped.Count == 0 && joins.Count == 0 && collisions.Count == 0 && materials.Count == 0 && refusals.Count == 0
            && rootPlacements.Count == 0 && merges.Count == 0 && splits.Count == 0 && pointShifts.Count == 0 && nodeMoves.Count == 0
            && removedCollisionKeys.Count == 0 && removedHandMade.Count == 0;

        /// <summary>Meshes written whole by the structure step; the channel step leaves them out.</summary>
        internal ICollection<string> WholeMeshNames() => new HashSet<string>(lods.Select(l => l.name).Concat(reshaped.Select(r => r.name))
            .Concat(splits.SelectMany(split => split.parts.Select(part => part.name))), StringComparer.Ordinal);

        public void Dispose()
        {
            foreach (var (_, meshes, _) in collisions)
                foreach (var mesh in meshes)
                    if (mesh != null) Object.DestroyImmediate(mesh);
            collisions.Clear();
            foreach (var (_, mesh) in rootPlacements)
                if (mesh != null) Object.DestroyImmediate(mesh);
            rootPlacements.Clear();
        }
    }

    internal static class FbxStructureWrite
    {
        internal static FbxStructurePlan CollisionPlan(Uv2DataAsset data)
        {
            var plan = new FbxStructurePlan();
            plan.collisions.AddRange(SidecarStore.CollisionMeshes(data.collisionEntries));
            foreach (var entry in data.collisionEntries)
                if (entry != null && !string.IsNullOrEmpty(entry.meshGroupKey))
                    plan.collisionSources[entry.meshGroupKey] = entry;
            if (data.collisionRemovals != null)
            {
                plan.removedCollisionKeys.AddRange(data.collisionRemovals.keys);
                plan.removedHandMade.AddRange(data.collisionRemovals.handMade);
            }
            return plan;
        }

        // ── Plan (Unity side, before anything is imported) ──

        /// <summary>
        /// The structure changes of one FBX group: entries whose mesh the file does not have
        /// (generated LODs, paired with the source-LOD mesh they were generated from), FBX
        /// meshes whose faces or points changed, renderers whose materials changed, and the
        /// sidecar's collision. Changed normals and tangents are channel work (FbxChannelWrite).
        /// <paramref name="faces"/>: what a check run before it found of the group's faces; a mesh it does not know is
        /// compared here.
        /// </summary>
        internal static FbxStructurePlan Plan(string fbxPath, List<(MeshEntry entry, Mesh resultMesh)> group, int sourceLodIndex,
            FaceCheck faces = null)
        {
            var plan = new FbxStructurePlan();
            bool InFile(MeshEntry e) => e.fbxMesh != null
                && string.Equals(AssetDatabase.GetAssetPath(e.fbxMesh), fbxPath, StringComparison.OrdinalIgnoreCase);
            var sources = group.Where(p => InFile(p.entry) && p.entry.lodIndex == sourceLodIndex).Select(p => p.entry.fbxMesh.name).ToList();
            string file = System.IO.Path.GetFileName(fbxPath);
            foreach (var (entry, result) in group)
            {
                bool uv1Work = entry.repackedMesh != null || entry.transferredMesh != null;
                if (InFile(entry))
                {
                    PlanFileMesh(plan, fbxPath, entry, result, uv1Work, faces);
                    continue;
                }
                plan.wholeMeshUv1Edited |= uv1Work;
                // A part of a split of one of the file's nodes becomes a node of its own.
                var split = MeshSplitRecords.Find(entry.fbxMesh ?? entry.originalMesh, fbxPath);
                if (split != null)
                {
                    PlanSplitPart(plan, split, entry, result);
                    continue;
                }
                string name = FbxExport.ResolveExportMeshName(entry, result);
                // Generated LODs are named after their source: base (pipeline suffixes and LOD stripped) + _LOD{n}.
                string stem = MeshNaming.StripPipelineSuffixes(name);
                var from = sources.Where(n => MeshNaming.StripPipelineSuffixes(n) == stem).Distinct().ToList();
                // Two branches generating one name would write one node: the file keeps names unique per LOD.
                if (plan.lods.Any(l => l.name == name))
                    plan.refusals.Add($"'{name}' is generated more than once (by same-named meshes in different branches); the file can take one node of that name");
                else if (from.Count == 1)
                {
                    var lod = new FbxStructurePlan.NewLod { name = name, sourceName = from[0], mesh = result };
                    // The node starts with its source node's materials; a generated renderer
                    // given others since takes them into its own slots.
                    var source = group.Select(p => p.entry).FirstOrDefault(e => InFile(e) && e.lodIndex == sourceLodIndex && e.fbxMesh.name == from[0]);
                    CaptureGeneratedLodMaterials(lod, entry, source, fbxPath);
                    plan.lods.Add(lod);
                }
                else plan.refusals.Add($"'{name}' cannot be paired with the LOD{sourceLodIndex} mesh of '{System.IO.Path.GetFileName(fbxPath)}' it was generated from");
            }
            foreach (var split in plan.splits) RequireEveryPart(plan, split);
            PlanSourceRenames(plan, fbxPath);
            plan.collisions.AddRange(SidecarStore.CollisionMeshes(fbxPath));
            foreach (var source in SidecarStore.CollisionSources(fbxPath))
                plan.collisionSources[source.Key] = source.Value;
            // Existing collision nodes outside the requested edits stay in the document,
            // including their surface channels. Only an explicit collision replacement
            // or rebuild strips those channels; their presence must not block a UV save.
            return plan;
        }

        // A generated level is named after its source's base (CafeTable_Leg_LOD1). Unity's import groups
        // levels by one base name with _LOD<N> suffixes, so a source node with no suffix takes _LOD0 in
        // the same write, as LOD Gen named its object in the scene: through the shared node rename, which
        // keeps the mesh's ID and rebinds what uses the model. The node at the model's root (an FBX's only
        // node) keeps its name: its levels are named after its key instead.
        static void PlanSourceRenames(FbxStructurePlan plan, string fbxPath)
        {
            if (plan.lods.Count == 0) return;
            var model = AssetDatabase.LoadAssetAtPath<GameObject>(fbxPath);
            if (model == null) return;
            NoteTakenPlaces(plan, model.transform);
            var changes = new List<FbxNodeRename.Change>();
            var planned = new HashSet<Transform>();
            foreach (var lod in plan.lods)
            {
                if (!MeshNaming.TryParseLod(lod.name, out string levelBase, out _)) continue;
                var nodes = model.GetComponentsInChildren<MeshFilter>(true)
                    .Where(f => f.sharedMesh != null && f.sharedMesh.name == lod.sourceName
                        && string.Equals(AssetDatabase.GetAssetPath(f.sharedMesh), fbxPath, StringComparison.OrdinalIgnoreCase))
                    .Select(f => f.transform).Distinct().ToList();
                // Several nodes of the mesh, or the root: left to the write, which refuses what it cannot place.
                if (nodes.Count != 1 || nodes[0] == model.transform) continue;
                var node = nodes[0];
                if (MeshNaming.HasLodSuffix(node.name) || !string.Equals(node.name, levelBase, StringComparison.OrdinalIgnoreCase)) continue;
                if (planned.Add(node))
                    changes.Add(new FbxNodeRename.Change(CollisionHierarchyAnalyzer.RelativePath(model.transform, node), node.name + "_LOD0"));
            }
            if (changes.Count == 0) return;
            plan.nodeRenames = FbxNodeRename.InSave.Take(fbxPath, changes, out string refusal);
            if (refusal != null)
                plan.refusals.Add($"{string.Join(", ", changes.Select(c => $"'{CollisionHierarchyAnalyzer.NodeName(c.path)}'"))} must take the suffix _LOD0 " +
                    $"for the generated levels to group with it, and the rename cannot be made: {refusal}");
        }

        // Which levels take the place of a node of the file: one of the level's name beside the node of its source, as
        // Apply looks for it (RemoveNamed). The overwrite question says replaced of these, and added of the others.
        internal static void NoteTakenPlaces(FbxStructurePlan plan, Transform model)
        {
            var bySource = plan.lods.ToLookup(l => l.sourceName, StringComparer.Ordinal);
            if (bySource.Count == 0) return;
            var nodes = model.GetComponentsInChildren<Transform>(true).Where(t => t != model).ToList();
            var names = new HashSet<(Transform parent, string name)>(nodes.Select(t => (t.parent, t.name)));
            foreach (var node in nodes)
            {
                var mesh = node.TryGetComponent<MeshFilter>(out var filter) ? filter.sharedMesh : null;
                if (mesh == null) continue;
                foreach (var lod in bySource[mesh.name]) lod.takesPlace |= names.Contains((node.parent, lod.name));
            }
        }

        // The split node's mesh leaves the file with the save: a part left out of it (not loaded, not
        // exported, its object deleted) would take its submesh's faces with it.
        static void RequireEveryPart(FbxStructurePlan plan, FbxStructurePlan.Split split)
        {
            // By submesh: two parts of one material carry one name, and one of them alone must not pass for both.
            var missing = MeshSplitRecords.PartsOf(split.splitId).Where(r => !split.parts.Exists(p => p.submeshes[0] == r.submesh)).Select(r => $"'{r.name}'").Distinct().ToList();
            if (missing.Count > 0)
                plan.refusals.Add($"'{split.source.nodeName}' was split, but its part(s) {string.Join(", ", missing)} are not in this save " +
                    "(left out, or their objects deleted); save every part of a split together, or Undo the split");
        }

        static void CaptureGeneratedLodMaterials(FbxStructurePlan.NewLod lod, MeshEntry entry, MeshEntry source, string fbxPath)
        {
            if (entry.renderer == null || source?.renderer == null || !ImportsMaterials(fbxPath)) return;
            var sourceMaterials = PreviewMaterials.Original(source.renderer, forAssetWrite: true);
            var materials = WithoutStrayPreviews(PreviewMaterials.Original(entry.renderer, forAssetWrite: true),
                sourceMaterials, entry.renderer.name);
            if (materials.SequenceEqual(sourceMaterials)) return;
            lod.materials = (Material[])materials.Clone();
            lod.replaced = (Material[])sourceMaterials.Clone();
        }

        // Instances of one FBX mesh share it: the same new geometry twice is one replacement,
        // different geometry cannot both be written.
        static void AddReshaped(FbxStructurePlan plan, string name, Mesh mesh)
        {
            int at = plan.reshaped.FindIndex(r => r.name == name);
            if (at < 0) { plan.reshaped.Add((name, mesh)); return; }
            if (!SameMeshData(plan.reshaped[at].mesh, mesh))
                plan.refusals.Add($"'{name}' is instanced and its instances were edited differently; they share one FBX mesh");
        }

        // Everything a whole-mesh write takes from the mesh: positions, faces, normals,
        // tangents, colours and every UV channel.
        static bool SameMeshData(Mesh a, Mesh b)
        {
            if (a == b) return true;
            if (a.subMeshCount != b.subMeshCount || !a.vertices.SequenceEqual(b.vertices) || !a.normals.SequenceEqual(b.normals)
                || !a.tangents.SequenceEqual(b.tangents) || !a.colors.SequenceEqual(b.colors)) return false;
            for (int s = 0; s < a.subMeshCount; s++)
                if (a.GetTopology(s) != b.GetTopology(s) || !a.GetIndices(s).SequenceEqual(b.GetIndices(s))) return false;
            var uvA = new List<Vector4>();
            var uvB = new List<Vector4>();
            for (int ch = 0; ch < 8; ch++)
            {
                a.GetUVs(ch, uvA);
                b.GetUVs(ch, uvB);
                if (!uvA.SequenceEqual(uvB)) return false;
            }
            return true;
        }

        // The renderer's materials against the ones its mesh's node gives it in the model: the
        // prefab source renderer's, or, for a renderer that is no prefab instance (unpacked,
        // assembled by hand, standalone), the model's renderers that show the same mesh. With
        // material import off the model has no assignments of its own, so there is nothing to write.
        internal static FbxStructurePlan.MaterialEdit MaterialChange(MeshEntry entry, MeshMergeRecords.Part mergeKept = null)
        {
            if (entry?.renderer == null || entry.fbxMesh == null) return null;
            string path = AssetDatabase.GetAssetPath(entry.fbxMesh);
            if (!ImportsMaterials(path)) return null;
            // A save can run without a hub callback, or while a preview is
            // active. Read its captured authored slots without touching the scene.
            var materials = PreviewMaterials.Original(entry.renderer, forAssetWrite: true);
            Material[] model;
            var source = PrefabUtility.GetCorrespondingObjectFromSource(entry.renderer);
            if (source != null) model = source.sharedMaterials;
            else
            {
                var root = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (root == null) return null;
                var counterparts = root.GetComponentsInChildren<Renderer>(true).Where(r => RendererMesh(r) == entry.fbxMesh).ToList();
                // The node of the renderer's name is its counterpart; only without one is a
                // match with any instance of the mesh taken as no change.
                // A merge's kept object is renamed; its node is the one the merge recorded.
                string nodeName = mergeKept?.nodeName ?? entry.renderer.name;
                var named = counterparts.FirstOrDefault(r => r.name == nodeName);
                if (named != null) model = named.sharedMaterials;
                else if (counterparts.Count == 0 || counterparts.Any(r => materials.SequenceEqual(r.sharedMaterials))) return null;
                else model = counterparts[0].sharedMaterials;
            }
            materials = WithoutStrayPreviews(materials, model, entry.renderer.name);
            if (mergeKept == null) materials = MaterialSlotConsumers.OnFile(RendererMesh(entry.renderer), materials, entry.fbxMesh, model);
            // Merged quads and triangles of one material are two submeshes here and one slot of the kept node.
            if (mergeKept != null)
                while (materials.Length > model.Length && Array.IndexOf(materials, materials[materials.Length - 1]) < materials.Length - 1)
                    Array.Resize(ref materials, materials.Length - 1);
            if (materials.SequenceEqual(model)) return null;
            return new FbxStructurePlan.MaterialEdit
                // A prefab instance's child may be renamed, at any level of nested prefabs: its
                // model node is its original source's name.
                { meshName = entry.fbxMesh.name, nodeName = mergeKept?.nodeName ?? (source != null ? PrefabUtility.GetCorrespondingObjectFromOriginalSource(entry.renderer).name : entry.renderer.name),
                  nameOnly = source == null, materials = (Material[])materials.Clone(), replaced = (Material[])model.Clone(), mergeKept = mergeKept };
        }

        /// <summary>
        /// The slots still holding a Mesh Lab preview material that no active preview accounts for
        /// (copied onto another renderer or brought back by Undo) keep the model's material: a
        /// preview is never an authored assignment, and the FBX cannot map it to an asset.
        /// </summary>
        internal static Material[] WithoutStrayPreviews(Material[] materials, Material[] model, string what)
        {
            Material[] kept = null;
            for (int s = 0; s < materials.Length; s++)
            {
                var material = materials[s];
                if (material == null || material.shader == null || !CheckerTexturePreview.IsPreviewShader(material.shader.name)) continue;
                kept ??= (Material[])materials.Clone();
                kept[s] = s < model.Length ? model[s] : null;
                UvtLog.Warn($"[FBX Export] '{what}': submesh {s} still shows the preview material '{material.name}' without its preview; " +
                    $"the save keeps the model's '{(kept[s] != null ? kept[s].name : "None")}'. Reassign the renderer's material to clear it from the scene.");
            }
            return kept ?? materials;
        }

        /// <summary>
        /// The plan changes a slot to a material the source FBX does not itself import, which
        /// reaches Unity only through the written file's importer remap.
        /// </summary>
        internal static bool NeedsImporterRemap(FbxStructurePlan plan, string sourceFbxPath)
        {
            bool Foreign(Material[] materials, Material[] replaced)
            {
                if (materials == null) return false;
                for (int s = 0; s < materials.Length; s++)
                {
                    if (materials[s] == (replaced != null && s < replaced.Length ? replaced[s] : null)) continue;
                    if (materials[s] == null || !string.Equals(AssetDatabase.GetAssetPath(materials[s]), sourceFbxPath, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
                return false;
            }
            // A split part's own material is written through the same slot replacement.
            bool ForeignPart(FbxStructurePlan.SplitPart part) => part.material != null && Foreign(new[] { part.material }, new[] { part.replaced });
            return plan.materials.Any(e => Foreign(e.materials, e.replaced)) || plan.lods.Any(l => Foreign(l.materials, l.replaced))
                || plan.splits.Any(split => split.parts.Any(ForeignPart));
        }

        internal static bool ImportsMaterials(string fbxPath)
            => AssetImporter.GetAtPath(fbxPath) is ModelImporter importer && importer.materialImportMode != ModelImporterMaterialImportMode.None;

        /// <summary>The mesh a renderer shows: a skinned one's own, else its MeshFilter's; null without one.</summary>
        internal static Mesh RendererMesh(Renderer renderer)
            => renderer is SkinnedMeshRenderer skinned ? skinned.sharedMesh
             : renderer.TryGetComponent<MeshFilter>(out var filter) ? filter.sharedMesh : null;

        // Per file and write time: the names of its deformed meshes and of their nodes.
        static readonly Dictionary<string, (DateTime stamp, HashSet<string> names)> deformedNames
            = new Dictionary<string, (DateTime, HashSet<string>)>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Whether the FBX that <paramref name="mesh"/> was imported from skins it or gives it
        /// blend shapes (a mesh or node of its name has a deformer), which the save refuses to
        /// give new faces. The import can leave them out (Import BlendShapes off), so the file
        /// is asked. False for a mesh not imported from an FBX, or a file the SDK cannot read.
        /// </summary>
        internal static bool FileDeforms(Mesh mesh)
        {
            if (!DeformsAsked(mesh, out string full, out var stamp, out bool deforms)) return deforms;
            var names = DeformedNames(full);
            if (names == null) return false;
            Remember(full, stamp, names);
            return names.Contains(mesh.name);
        }

        /// <summary>
        /// Whether <see cref="FileDeforms"/> would read the file: true with the file and its
        /// write time when the answer is not known yet; false with the answer otherwise.
        /// </summary>
        internal static bool DeformsAsked(Mesh mesh, out string full, out DateTime stamp, out bool deforms)
        {
            full = null; stamp = default; deforms = false;
            string path = mesh ? AssetDatabase.GetAssetPath(mesh) : null;
            if (string.IsNullOrEmpty(path) || !path.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase)) return false;
            full = PhysicalPath(path);
            stamp = System.IO.File.GetLastWriteTimeUtc(full);
            lock (deformedNames)
                if (deformedNames.TryGetValue(full, out var cached) && cached.stamp == stamp)
                {
                    deforms = cached.names.Contains(mesh.name);
                    return false;
                }
            return true;
        }

        /// <summary>
        /// The names of the file's deformed meshes and of their nodes, read through the FBX
        /// SDK: no Unity object, safe on a worker. Null for a file the SDK cannot read.
        /// </summary>
        internal static HashSet<string> DeformedNames(string full)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            try
            {
                using var document = FbxSourceDocument.Load(full);
                foreach (var fileMesh in document.Meshes)
                {
                    if (!FbxStructureEdit.HasDeformers(fileMesh)) continue;
                    names.Add(fileMesh.GetName());
                    for (int i = 0; i < fileMesh.GetNodeCount(); i++)
                        if (fileMesh.GetNode(i) is FbxNode node) names.Add(node.GetName());
                }
            }
            catch (Exception error) when (error is InvalidOperationException || error is System.IO.IOException) { return null; }
            return names;
        }

        /// <summary>Keeps what <see cref="DeformedNames"/> read for the file at that write time.</summary>
        internal static void Remember(string full, DateTime stamp, HashSet<string> names)
        {
            if (names == null) return;
            lock (deformedNames) deformedNames[full] = (stamp, names);
        }

        // Faces differ from the import: per submesh, the same faces (as position loops, any
        // starting corner, same winding) in any order and any vertex numbering. Vertex dedup,
        // UV welds and symmetry splits keep that and are channel work, not geometry; a
        // re-triangulated quad, a flipped or moved face, or a submesh change is geometry.
        internal static bool GeometryDiffers(Mesh imported, Mesh result, FaceCheck known = null)
        {
            if (result == null || result == imported) return false;
            return known != null && known.Knows(imported, result, out bool differs) ? differs : ReadFaces(imported, result).Differ();
        }

        // The faces of both meshes as plain arrays (main thread); comparing them needs no Unity object.
        static FacePair ReadFaces(Mesh imported, Mesh result)
        {
            Mesh source = null, target = null;
            bool ownsSource = false, ownsTarget = false;
            try {
                // Transfer seam recovery may change faces even when the source FBX
                // has Read/Write disabled. Compare its Editor snapshot rather than
                // treating inaccessible runtime buffers as unchanged geometry.
                source = MeshAccess.Readable(imported, out ownsSource);
                target = MeshAccess.Readable(result, out ownsTarget);
                return new FacePair(source, target);
            }
            finally {
                if (ownsTarget) UnityEngine.Object.DestroyImmediate(target);
                if (ownsSource) UnityEngine.Object.DestroyImmediate(source);
            }
        }

        /// <summary>
        /// Which meshes of a file's group have other faces than the file, found ahead of the plan in steps of a job: the
        /// meshes read a pair a step, their faces compared on a worker, since comparing every face of a model on the main
        /// thread held the editor for seconds. The answers are for the plan made right after it: they are not looked at
        /// again when a mesh changes.
        /// </summary>
        internal sealed class FaceCheck
        {
            // Vertices held at once before the pairs read so far are compared.
            const int BatchVertices = 200000;

            readonly Dictionary<(Mesh imported, Mesh result), bool> answers = new Dictionary<(Mesh, Mesh), bool>();

            internal bool Knows(Mesh imported, Mesh result, out bool differs) => answers.TryGetValue((imported, result), out differs);

            /// <summary><paramref name="withEdits"/>: the scene edits too, which the save releases when the file has their faces.</summary>
            internal IEnumerator<float> Steps(string fbxPath, List<(MeshEntry entry, Mesh resultMesh)> group, bool withEdits)
            {
                var pairs = Pairs(fbxPath, group, withEdits);
                var held = new List<((Mesh, Mesh) meshes, FacePair faces)>();
                int vertices = 0;
                for (int i = 0; i < pairs.Count; i++)
                {
                    float progress = (float)i / pairs.Count;
                    var faces = Read(pairs[i].imported, pairs[i].result);
                    if (faces != null)
                    {
                        held.Add((pairs[i], faces));
                        vertices += faces.VertexCount;
                    }
                    yield return progress;
                    if (vertices < BatchVertices && i + 1 < pairs.Count) continue;
                    var batch = held;
                    held = new List<((Mesh, Mesh), FacePair)>();
                    vertices = 0;
                    using var compare = UiJob.Wait("Comparing the faces with " + System.IO.Path.GetFileName(fbxPath),
                        stopped => batch.ConvertAll(p => { stopped.ThrowIfCancellationRequested(); return p.faces.Differ(); }),
                        differ => { for (int k = 0; k < batch.Count; k++) answers[batch[k].meshes] = differ[k]; }, progress);
                    while (compare.MoveNext()) yield return compare.Current;
                }
            }

            static List<(Mesh imported, Mesh result)> Pairs(string fbxPath, List<(MeshEntry entry, Mesh resultMesh)> group, bool withEdits)
            {
                var pairs = new List<(Mesh, Mesh)>();
                foreach (var (entry, result) in group)
                {
                    // A merge is written whole whatever its faces are.
                    if (entry?.fbxMesh == null || result == null || MeshMergeRecords.Find(entry.sceneEditMesh, fbxPath) != null) continue;
                    if (result != entry.fbxMesh) pairs.Add((entry.fbxMesh, result));
                    var edit = entry.sceneEditMesh;
                    if (withEdits && edit != null && edit != result && edit != entry.fbxMesh) pairs.Add((entry.fbxMesh, edit));
                }
                return pairs.Distinct().ToList();
            }

            static FacePair Read(Mesh imported, Mesh result)
            {
                try { return ReadFaces(imported, result); }
                catch (Exception ex)
                {
                    // The plan reads the pair again and says why it cannot be saved.
                    UvtLog.Verbose($"[FBX Export] '{result.name}': its faces could not be read ahead of the plan ({ex.Message}).");
                    return null;
                }
            }
        }

        // A mesh the file has: written whole when its faces changed, its points joined when a
        // Weld left the faces on fewer vertices, and its renderer's material changes.
        static void PlanFileMesh(FbxStructurePlan plan, string fbxPath, MeshEntry entry, Mesh result, bool uv1Work, FaceCheck faces)
        {
            string name = entry.fbxMesh.name;
            var merge = MeshMergeRecords.Find(entry.sceneEditMesh, fbxPath);
            if (merge != null) PlanMerge(plan, merge, name, result, uv1Work);
            else if (GeometryDiffers(entry.fbxMesh, result, faces))
            {
                AddReshaped(plan, name, result);
                plan.wholeMeshUv1Edited |= uv1Work;
            }
            else if (FewerVertices(entry.fbxMesh, result) && !plan.joins.Contains(name))
                plan.joins.Add(name);
            var edit = MaterialChange(entry, merge != null && !merge.Refused ? merge.kept : null);
            if (edit != null) plan.materials.Add(edit);
        }

        // A merge writes its geometry into the kept node's mesh, as any edit of its faces, and
        // drops the nodes it took in. Two renderers of one node (scene instances of the model)
        // are one merge only when they took in the same nodes: the file keeps one mesh for the
        // node, so a node that only one of them took in would lose its faces, even where the
        // two results look alike.
        static void PlanMerge(FbxStructurePlan plan, MeshMergeRecords.Record merge, string name, Mesh result, bool uv1Work)
        {
            if (merge.Refused) { plan.refusals.Add(merge.refusal); return; }
            var planned = plan.merges.Find(m => SamePart(m.kept, merge.kept));
            if (planned != null && !SameParts(planned.absorbed, merge.absorbed))
            {
                plan.refusals.Add($"Two objects of the FBX node '{merge.kept.nodeName}' merged different nodes into it; the file has one mesh for that node");
                return;
            }
            AddReshaped(plan, name, result);
            plan.wholeMeshUv1Edited |= uv1Work;
            bool exact = result == merge.merged && merge.Untouched(result);
            if (planned != null) { planned.exact &= exact; return; }
            planned = new FbxStructurePlan.Merge { kept = merge.kept, exact = exact };
            foreach (var part in merge.absorbed)
                if (!planned.absorbed.Exists(p => SamePart(p, part))) planned.absorbed.Add(part);
            plan.merges.Add(planned);
        }

        // The parts of one split are one change of the file: their source node is taken apart once.
        static void PlanSplitPart(FbxStructurePlan plan, MeshSplitRecords.Record record, MeshEntry entry, Mesh result)
        {
            if (record.Refused)
            {
                if (!plan.refusals.Contains(record.refusal)) plan.refusals.Add(record.refusal);
                return;
            }
            var split = plan.splits.Find(s => SamePart(s.source, record.source));
            if (split == null)
            {
                split = new FbxStructurePlan.Split { source = record.source, underSource = record.underSource, splitId = record.splitId };
                plan.splits.Add(split);
            }
            if (split.parts.Exists(p => p.name == record.name))
            {
                plan.refusals.Add($"'{record.source.nodeName}' was split into two parts named '{record.name}' (two submeshes of one material); the file needs one name per node");
                return;
            }
            var part = new FbxStructurePlan.SplitPart { name = record.name, mesh = result, submeshes = record.Submeshes, exact = result == record.part && record.Untouched(result) };
            if (entry.renderer != null && ImportsMaterials(record.fbxPath))
            {
                // Against the model's own material of the submesh: one given the renderer before
                // the split is as much the renderer's as one given its part after it.
                var original = ModelSubmeshMaterial(record) ?? record.material;
                var materials = PreviewMaterials.Original(entry.renderer, forAssetWrite: true);
                var now = WithoutStrayPreviews(materials, Enumerable.Repeat(original, materials.Length).ToArray(), entry.renderer.name);
                if (now.Length > 0 && now[0] != original) { part.material = now[0]; part.replaced = original; }
                // A cleared material has no slot to write: the part would keep the source's.
                if (now.Length > 0 && now[0] == null && original != null)
                    plan.refusals.Add($"'{record.name}': the part has no material; the FBX cannot hold an empty slot, so give it one first");
                else if (now.Take(result.subMeshCount).Any(m => m != now[0]))
                    plan.refusals.Add($"'{record.name}': its quads and its triangles share one material slot of the FBX and were given different materials; give them one");
            }
            split.parts.Add(part);
        }

        // The material the imported model gives the split node's submesh; null where the model has no such node.
        static Material ModelSubmeshMaterial(MeshSplitRecords.Record record)
        {
            var model = AssetDatabase.LoadAssetAtPath<GameObject>(record.fbxPath);
            if (model == null) return null;
            foreach (var renderer in model.GetComponentsInChildren<Renderer>(true))
            {
                var mesh = RendererMesh(renderer);
                if (renderer.name != record.source.nodeName || mesh == null || mesh.name != record.source.meshName) continue;
                var materials = renderer.sharedMaterials;
                return record.submesh < materials.Length ? materials[record.submesh] : null;
            }
            return null;
        }

        static bool SamePart(MeshMergeRecords.Part a, MeshMergeRecords.Part b)
            => a.meshName == b.meshName && a.nodeName == b.nodeName;

        static bool SameParts(List<MeshMergeRecords.Part> a, List<MeshMergeRecords.Part> b)
            => a.TrueForAll(p => b.Exists(q => SamePart(p, q))) && b.TrueForAll(p => a.Exists(q => SamePart(p, q)));

        // The file's faces on fewer vertices: a Weld joined vertices the import keeps apart,
        // which it does (welding off) only for separate points of the file at one position.
        // Channels are written corner by corner and cannot join points, so the save joins
        // those points in the file (FbxSourceDocument.JoinWeldedPoints).
        static bool FewerVertices(Mesh imported, Mesh result)
            => imported != null && result != null && result != imported && result.vertexCount < imported.vertexCount;

        // A positive FBX point count can still be a partial join, and a save that joins none can
        // hold the Weld. The import decides, corner by corner of each face, whatever order the
        // importer gives faces and vertices: each corner has the result's UVs and colours, and
        // no vertex of the result is held by vertices of the import alike in every channel
        // (separate points of the file). The import derives normals and tangents itself and
        // shares or splits vertices by them, which changes nothing a save writes.
        /// <summary><paramref name="why"/> says what in the import does not match.</summary>
        internal static bool ImportKeepsWeld(Mesh imported, Mesh result, out string why)
        {
            why = WeldMismatch(imported, result);
            return why == null;
        }

        static string WeldMismatch(Mesh imported, Mesh result)
        {
            if (imported == null || result == null) return "the file's mesh was not found after the import";
            if (imported.subMeshCount != result.subMeshCount)
                return $"the import has {imported.subMeshCount} submesh(es), the result {result.subMeshCount}";
            Mesh copy = null;
            try
            {
                if (!imported.isReadable) copy = MeshAccess.ReadableCopy(imported);
                var file = copy != null ? copy : imported;
                int[][] Triangles(Mesh mesh) => Enumerable.Range(0, mesh.subMeshCount).Select(mesh.GetTriangles).ToArray();
                for (int sub = 0; sub < result.subMeshCount; ++sub)
                    if (!Polygonal(result.GetTopology(sub)) || !Polygonal(file.GetTopology(sub))) return $"submesh {sub} is not made of faces";
                var wanted = new CornerChannels(result);
                var found = new CornerChannels(file);
                var pairing = new WeldPairing { cornerDifference = (r, i) => wanted.WrittenDifference(r, found, i), samePoint = found.Alike };
                return pairing.Mismatch(result.vertices, Triangles(result), file.vertices, Triangles(file));
            }
            catch (Exception ex)
            {
                return $"the import could not be read ({ex.Message})";
            }
            finally { if (copy != null) Object.DestroyImmediate(copy); }
        }

        // Unity's import merges UV values closer than about 1e-3 on one point (see
        // FbxSourceDocument.PreserveSmallUvSeams), so a result that came from an import holds
        // one of them where the file, on points of their own, holds each: twice that is one value.
        const float CornerValueTolerance = 2e-3f;

        // A mesh's vertex channels: those a save writes (UVs, colours) and those the import derives.
        sealed class CornerChannels
        {
            readonly List<(string name, Vector4[] values)> written = new List<(string, Vector4[])>();
            readonly List<Vector4[]> derived = new List<Vector4[]>();

            internal CornerChannels(Mesh mesh)
            {
                int count = mesh.vertexCount;
                var colors = mesh.colors;
                if (colors.Length == count) written.Add(("colour", Array.ConvertAll(colors, c => (Vector4)c)));
                for (int channel = 0; channel < 8; ++channel)
                {
                    var uvs = new List<Vector4>();
                    mesh.GetUVs(channel, uvs);
                    if (uvs.Count == count) written.Add(("UV" + channel, uvs.ToArray()));
                }
                var normals = mesh.normals;
                if (normals.Length == count) derived.Add(Array.ConvertAll(normals, n => (Vector4)n));
                var tangents = mesh.tangents;
                if (tangents.Length == count) derived.Add(tangents);
            }

            // The first written channel of this mesh's vertex the other mesh's vertex does not have, or null.
            internal string WrittenDifference(int vertex, CornerChannels other, int otherVertex)
            {
                foreach (var (name, values) in written)
                {
                    var theirs = other.written.FirstOrDefault(c => c.name == name).values;
                    if (theirs == null) return $"the import has no {name}";
                    if (!Close(values[vertex], theirs[otherVertex])) return $"{name} is {theirs[otherVertex]:F6} for {values[vertex]:F6}";
                }
                return null;
            }

            // Two vertices with the same values in every channel, the derived ones included.
            // Exactly the same: nearby values on separate points are a seam the file keeps.
            internal bool Alike(int a, int b)
                => written.All(c => c.values[a].Equals(c.values[b])) && derived.All(values => values[a].Equals(values[b]));

            static bool Close(Vector4 a, Vector4 b)
                => Mathf.Abs(a.x - b.x) <= CornerValueTolerance && Mathf.Abs(a.y - b.y) <= CornerValueTolerance
                && Mathf.Abs(a.z - b.z) <= CornerValueTolerance && Mathf.Abs(a.w - b.w) <= CornerValueTolerance;
        }

        /// <summary>
        /// Whether the found faces are the wanted ones corner by corner: the same triangles by
        /// position, each found corner accepted by its wanted vertex
        /// (<paramref name="cornerDifference"/> null), and no wanted vertex held by two found
        /// vertices that are one point twice (<paramref name="samePoint"/>; without it any two
        /// are). Positions are one within the Weld's reach, as a join keeps one of the points it
        /// joins; a triangle without area has no corner values to compare, and its
        /// corners at one place are two points of one polygon, which stay apart in any file.
        /// Coincident faces are paired by the corners that accept each other.
        /// </summary>
        internal static bool SameWeldConnectivity(Vector3[] expected, int[][] wanted, Vector3[] actual, int[][] found,
            Func<int, int, string> cornerDifference = null, Func<int, int, bool> samePoint = null)
            => new WeldPairing { cornerDifference = cornerDifference, samePoint = samePoint }.Mismatch(expected, wanted, actual, found) == null;

        // The found vertices that hold each wanted vertex's corners.
        sealed class WeldPairing
        {
            internal Func<int, int, string> cornerDifference;
            internal Func<int, int, bool> samePoint;
            readonly Dictionary<int, List<int>> holders = new Dictionary<int, List<int>>();
            // Found vertices at one place in one triangle: two points of one polygon, which no file joins.
            readonly HashSet<(int, int)> onePolygon = new HashSet<(int, int)>();

            // What keeps the found faces from being the wanted ones, or null.
            internal string Mismatch(Vector3[] expected, int[][] wanted, Vector3[] actual, int[][] found)
            {
                if (wanted.Length != found.Length) return $"{found.Length} submesh(es) for {wanted.Length}";
                var places = new PositionIds();
                int[] expectedPlace = Array.ConvertAll(expected, places.Of);
                int[] actualPlace = Array.ConvertAll(actual, places.Of);
                for (int sub = 0; sub < wanted.Length; ++sub)
                {
                    string why = TakeFaces(expectedPlace, wanted[sub], actualPlace, found[sub]);
                    if (why != null) return $"submesh {sub}: {why}";
                }
                return SeparatePoints();
            }

            // Pairs one submesh's found corners with its wanted ones, corner by corner of a face.
            string TakeFaces(int[] expected, int[] source, int[] actual, int[] target)
            {
                if (source.Length != target.Length) return $"the import has {target.Length / 3} triangle(s), the result {source.Length / 3}";
                var corners = new Dictionary<(int, int, int), List<int>>();
                for (int i = 0; i < source.Length; ++i)
                {
                    var key = Corner(expected, source, i);
                    if (!corners.TryGetValue(key, out var held))
                    {
                        held = new List<int>();
                        corners.Add(key, held);
                    }
                    held.Add(source[i]);
                }
                for (int i = 0; i < target.Length; ++i)
                {
                    var key = Corner(actual, target, i);
                    if (!corners.TryGetValue(key, out var open) || open.Count == 0)
                        return $"triangle {i / 3} of the import is not a triangle of the result";
                    bool hasArea = key.Item1 != key.Item2 && key.Item2 != key.Item3 && key.Item3 != key.Item1;
                    int following = target[i - i % 3 + (i + 1) % 3];
                    if (key.Item1 == key.Item2 && following != target[i])
                    {
                        onePolygon.Add((target[i], following));
                        onePolygon.Add((following, target[i]));
                    }
                    string why = Take(open, target[i], hasArea);
                    if (why != null) return $"triangle {i / 3} of the import, vertex {target[i]}: {why}";
                }
                return null;
            }

            static (int, int, int) Corner(int[] places, int[] indices, int i)
            {
                int start = i - i % 3;
                return (places[indices[i]], places[indices[start + (i + 1) % 3]], places[indices[start + (i + 2) % 3]]);
            }

            // Takes, of the wanted vertices still open at a corner, the first that accepts the found vertex.
            string Take(List<int> open, int actual, bool compare)
            {
                int at = cornerDifference == null || !compare ? 0 : open.FindIndex(e => cornerDifference(e, actual) == null);
                if (at < 0) return cornerDifference(open[0], actual);
                int expected = open[at];
                open.RemoveAt(at);
                if (!holders.TryGetValue(expected, out var held))
                {
                    held = new List<int>();
                    holders.Add(expected, held);
                }
                if (!held.Contains(actual)) held.Add(actual);
                return null;
            }

            // A wanted vertex held by two found vertices that are one point twice: the points are
            // apart. Not so where one of them stands in a triangle with another holder of that
            // vertex: a polygon cannot hold one point twice, so the file keeps that point its own.
            string SeparatePoints()
            {
                foreach (var held in holders.Values)
                {
                    var free = held.Where(v => !held.Any(other => onePolygon.Contains((v, other)))).ToList();
                    for (int a = 0; a < free.Count; ++a)
                        for (int b = a + 1; b < free.Count; ++b)
                            if (samePoint == null || samePoint(free[a], free[b]))
                                return $"vertices {free[a]} and {free[b]} of the import are one vertex of the result and alike in every channel: the file keeps their points apart";
                }
                return null;
            }
        }

        // One id for the positions within the Weld's reach of each other (the first seen stands for its place).
        internal sealed class PositionIds
        {
            const float Reach = 1e-5f;
            const float Cell = 1e-3f;
            readonly Dictionary<(long, long, long), List<(Vector3 position, int id)>> cells = new Dictionary<(long, long, long), List<(Vector3, int)>>();
            int count;

            internal int Of(Vector3 p)
            {
                long x = CellOf(p.x), y = CellOf(p.y), z = CellOf(p.z);
                // A neighbouring cell can hold the place only when its border is within reach: for nearly every point
                // that is its own cell alone, where asking all 27 took most of a save's plan on a dense mesh.
                var (fromX, toX) = CellsInReach(p.x, x);
                var (fromY, toY) = CellsInReach(p.y, y);
                var (fromZ, toZ) = CellsInReach(p.z, z);
                for (long dx = fromX; dx <= toX; ++dx)
                    for (long dy = fromY; dy <= toY; ++dy)
                        for (long dz = fromZ; dz <= toZ; ++dz)
                            if (cells.TryGetValue((x + dx, y + dy, z + dz), out var near) && Find(near, p, out int id)) return id;
                if (!cells.TryGetValue((x, y, z), out var own))
                {
                    own = new List<(Vector3, int)>();
                    cells.Add((x, y, z), own);
                }
                own.Add((p, count));
                return count++;
            }

            static long CellOf(float at) => (long)Mathf.Floor(at / Cell);

            // The cells beside its own that hold a place within reach, as offsets; twice the reach covers the rounding.
            static (long from, long to) CellsInReach(float at, long cell) => (CellOf(at - 2 * Reach) - cell, CellOf(at + 2 * Reach) - cell);

            static bool Find(List<(Vector3 position, int id)> near, Vector3 p, out int id)
            {
                foreach (var (position, held) in near)
                {
                    if (Mathf.Abs(position.x - p.x) > Reach || Mathf.Abs(position.y - p.y) > Reach || Mathf.Abs(position.z - p.z) > Reach) continue;
                    id = held;
                    return true;
                }
                id = -1;
                return false;
            }
        }

        // Two meshes' faces as plain arrays, read on the main thread and compared on any.
        sealed class FacePair
        {
            readonly Vector3[] imported, result;
            readonly List<(int size, int[] imported, int[] result)> submeshes = new List<(int, int[], int[])>();
            // The submeshes alone tell them apart; no vertices are read then.
            readonly bool otherSubmeshes;

            internal int VertexCount => otherSubmeshes ? 0 : imported.Length + result.Length;

            internal FacePair(Mesh imported, Mesh result)
            {
                otherSubmeshes = imported.subMeshCount != result.subMeshCount;
                for (int s = 0; s < imported.subMeshCount && !otherSubmeshes; s++)
                {
                    var topology = imported.GetTopology(s);
                    if (topology == result.GetTopology(s))
                        submeshes.Add((topology == MeshTopology.Quads ? 4 : 3, imported.GetIndices(s), result.GetIndices(s)));
                    // A Keep Quads import whose result stores each quad as Unity's two triangles has the
                    // same faces; channels are written onto the quad polygons corner by corner.
                    else if (Polygonal(topology) && Polygonal(result.GetTopology(s)))
                        submeshes.Add((3, imported.GetTriangles(s), result.GetTriangles(s)));
                    else otherSubmeshes = true;
                }
                if (otherSubmeshes) return;
                this.imported = imported.vertices;
                this.result = result.vertices;
            }

            internal bool Differ()
            {
                if (otherSubmeshes || submeshes.Exists(s => s.imported.Length != s.result.Length)) return true;
                // Most of a save: the file's own vertices and faces, with other UVs or colours on them.
                if (submeshes.TrueForAll(s => s.imported.SequenceEqual(s.result)) && imported.SequenceEqual(result)) return false;
                // A Weld's join keeps one of the points it joins, so the file's vertex may stand
                // within the Weld's reach of the result's: that is the same place, not a moved face.
                var places = new PositionIds();
                int[] importedPlaces = Array.ConvertAll(imported, places.Of);
                int[] resultPlaces = Array.ConvertAll(result, places.Of);
                return submeshes.Exists(s => !SameFaces(importedPlaces, s.imported, resultPlaces, s.result, s.size));
            }
        }

        static bool Polygonal(MeshTopology topology) => topology == MeshTopology.Triangles || topology == MeshTopology.Quads;

        static bool SameFaces(int[] aPlaces, int[] aIndices, int[] bPlaces, int[] bIndices, int size)
        {
            if (aIndices.Length != bIndices.Length) return false;
            var counts = new Dictionary<(int, int, int, int), int>();
            for (int f = 0; f + size <= aIndices.Length; f += size)
            {
                var key = FaceLoop(aPlaces, aIndices, f, size);
                counts.TryGetValue(key, out int n);
                counts[key] = n + 1;
            }
            for (int f = 0; f + size <= bIndices.Length; f += size)
            {
                var key = FaceLoop(bPlaces, bIndices, f, size);
                if (!counts.TryGetValue(key, out int n) || n == 0) return false;
                counts[key] = n - 1;
            }
            return true;
        }

        // The face's places in winding order, started at the rotation that is smallest.
        static (int, int, int, int) FaceLoop(int[] places, int[] indices, int start, int size)
        {
            int best = 0;
            for (int r = 1; r < size; r++)
                if (CompareRotations(places, indices, start, size, r, best) < 0) best = r;
            int At(int k) => k < size ? places[indices[start + (best + k) % size]] : -1;
            return (At(0), At(1), At(2), At(3));
        }

        static int CompareRotations(int[] places, int[] indices, int start, int size, int r1, int r2)
        {
            for (int k = 0; k < size; k++)
            {
                int c = places[indices[start + (r1 + k) % size]].CompareTo(places[indices[start + (r2 + k) % size]]);
                if (c != 0) return c;
            }
            return 0;
        }

        // ── Apply (FBX document, after the channel edits) ──

        /// <summary>What a mesh written whole carries besides positions, faces and normals.</summary>
        internal sealed class Options
        {
            public bool swapUv, preserveHierarchy, writeTangents;
            /// <summary>UV sets every mesh gets, warned about when missing (the baked UV1).</summary>
            public int requiredUvSets;
            /// <summary>UV sets the save may write: a mesh carries them from MeshLab's work when the file lacks them.</summary>
            public int editableUvSets;
            /// <summary>The save writes vertex colours: a mesh carries them even when its source had none.</summary>
            public bool writeColors;
            /// <summary>
            /// 'Generate Lightmap UVs' stays on: the import replaces UV1 whatever the file holds, so
            /// a source's set there is still written (its set count is kept) but is no UV1 write.
            /// </summary>
            public bool uv1Regenerated;
            /// <summary>The import keeps quads (Keep Quads): a level or a reduced mesh made from one of quads is written as quads too.</summary>
            public bool keepsQuads;
            /// <summary>Set by <see cref="Apply"/>: some mesh got the UV set Unity imports as UV1.</summary>
            public bool uv1Written;
            /// <summary>Filled by <see cref="Apply"/>: the FBX meshes it wrote whole (generated LODs, replaced geometry).</summary>
            public readonly List<FbxMesh> wholeMeshes = new List<FbxMesh>();
            /// <summary>Filled by <see cref="Apply"/>: the FBX meshes a merge destroyed with the last node showing them.</summary>
            public readonly List<FbxMesh> removedMeshes = new List<FbxMesh>();
            /// <summary>Filled by <see cref="Apply"/>: what the save loses of the file, to warn of once it is written (quads and n-gons that become triangles).</summary>
            public readonly List<string> warnings = new List<string>();
            /// <summary>The FBX file being written; new materials' texture paths are made relative to it.</summary>
            public string fbxPath;
            /// <summary>The FBX the document was loaded from; its own materials are reused as they are.</summary>
            public string sourceFbxPath;
            /// <summary>The importer's material remaps already in place, by FBX material name.</summary>
            public Dictionary<string, Material> existingRemaps = new Dictionary<string, Material>(StringComparer.Ordinal);
            /// <summary>Filled by <see cref="Apply"/>: FBX material name → the Unity material the importer must map it to.</summary>
            public readonly Dictionary<string, Material> materialRemaps = new Dictionary<string, Material>(StringComparer.Ordinal);
            /// <summary>Set by <see cref="Apply"/>: a mesh's UV set names as the file stores them.</summary>
            internal Func<string, List<string>> uvSetNamesOf;
            /// <summary>Set by <see cref="Apply"/>: whether a mesh has smoothing groups in the file (null when unknown).</summary>
            internal Func<string, bool?> smoothingOf;
            /// <summary>Set by <see cref="Apply"/>: how Unity's import cut a mesh's polygons of more than four corners (null when unknown).</summary>
            internal Func<FbxMesh, Func<int, IReadOnlyList<int[]>>> ngonCut;
            /// <summary>Set by <see cref="Apply"/>: the names of the materials the file had before the save.</summary>
            internal HashSet<string> sceneMaterials = new HashSet<string>(StringComparer.Ordinal);

            // The FBX material name for a Unity material: its own name made FBX-safe (ASCII
            // letters, digits and underscores, as the pipeline's naming rules require), unless
            // that name already maps (in this save or in the importer) to another material, or
            // names a material of the file that is not mapped to this one (its other nodes
            // would follow the remap).
            internal string MaterialName(Material material)
            {
                string stem = MeshHygieneUtility.SanitizeName(material.name);
                string name = stem;
                int n = 0;
                while (MapsElsewhere(name, material))
                    name = $"{stem}_{++n}";
                materialRemaps[name] = material;
                return name;
            }

            bool MapsElsewhere(string name, Material material)
            {
                if (materialRemaps.TryGetValue(name, out var mapped)) return mapped != material;
                bool remapped = existingRemaps.TryGetValue(name, out var existing) && existing != null;
                if (remapped) return existing != material;
                return sceneMaterials.Contains(name);
            }
        }

        // A source mesh as the document and its tagged import know it.
        sealed class Reference
        {
            public string name;
            public FbxMesh mesh;
            public FbxNode node;
            public FbxSpaceFit fit;
            public bool reverse;
            public bool instanceResolved;
            /// <summary>Node material index per Unity submesh; null when the node has no materials.</summary>
            public int[] submeshMaterials;
            /// <summary>Of a split's source, the Unity submesh each polygon was imported into; -1 for one Unity shows no face of.</summary>
            public int[] polygonSubmeshes;
            public int uvSets;
            /// <summary>The file's names of those sets; null when they could not be read.</summary>
            public List<string> uvNames;
            public bool colors;
        }

        /// <summary>
        /// Writes <paramref name="plan"/> into <paramref name="document"/>; returns the number of
        /// nodes added or meshes replaced, with one line per change in <paramref name="log"/>.
        /// Throws <see cref="FbxStructureRefusalException"/> for what cannot be placed.
        /// </summary>
        internal static int Apply(FbxSourceDocument document, Dictionary<string, FbxChannelWrite.Tagged> tagged,
            FbxStructurePlan plan, Options options, List<string> log)
        {
            int changes = 0;
            UiJob.RunToEnd(ApplySteps(document, tagged, plan, options, log, false, made => changes = made));
            return changes;
        }

        /// <summary>
        /// <see cref="Apply"/> in the steps of a job, <paramref name="done"/> getting the number at the end: every source
        /// checked, then each level, collision, moved, replaced or split mesh a step of its own. Unity's meshes are read on
        /// the main thread, one a step; the mesh a level or a replaced one is written as is built from what was read on a
        /// worker when <paramref name="sliced"/>. The progress yielded goes from 0 to 1.
        /// </summary>
        internal static IEnumerator<float> ApplySteps(FbxSourceDocument document, Dictionary<string, FbxChannelWrite.Tagged> tagged,
            FbxStructurePlan plan, Options options, List<string> log, bool sliced, Action<int> done)
        {
            // Each item is met twice, checked and then written, and a split part once more.
            float items = 2f * (plan.lods.Count + plan.collisions.Count + plan.reshaped.Count) + plan.rootPlacements.Count + plan.splits.Sum(s => s.parts.Count);
            int met = 0;
            float Met() => Math.Min(1f, ++met / Math.Max(1f, items));
            bool preserveHierarchy = options.preserveHierarchy;
            if (plan.refusals.Count > 0) throw new FbxStructureRefusalException(plan.refusals[0]);
            var scene = document.Scene;
            options.uvSetNamesOf = document.UvSetNames;
            options.smoothingOf = document.HasSmoothing;
            options.ngonCut = mesh =>
            {
                foreach (var tag in tagged.Values)
                    if (!tag.ambiguous && tag.ordinal < document.Meshes.Count && document.Meshes[tag.ordinal] == mesh)
                        return FbxPolygonCopy.UnityCut(mesh, tag.TriangleCorners());
                return null;
            };
            options.sceneMaterials = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < scene.GetMaterialCount(); i++)
            {
                var material = scene.GetMaterial(i);
                if (material != null) options.sceneMaterials.Add(material.GetName());
            }
            var references = new Dictionary<string, Reference>(StringComparer.Ordinal);
            Reference Ref(string name)
            {
                if (!references.TryGetValue(name, out var r)) references[name] = r = Resolve(document, tagged, name);
                return r;
            }
            var collisionReferences = new Dictionary<string, Reference>(StringComparer.Ordinal);
            Reference CollisionRef(string key)
            {
                if (collisionReferences.TryGetValue(key, out var existing)) return existing;
                plan.collisionSources.TryGetValue(key, out var metadata);
                string sourceName = string.IsNullOrEmpty(metadata?.sourceMeshName) ? key : metadata.sourceMeshName;
                string path = string.IsNullOrEmpty(metadata?.sourceMeshName) ? null :
                    !string.IsNullOrEmpty(metadata.sourceDocumentHierarchyPath) ? metadata.sourceDocumentHierarchyPath : metadata.sourceHierarchyPath;
                var resolved = Resolve(document, tagged, CollisionSource(tagged, sourceName), path);
                collisionReferences[key] = resolved;
                return resolved;
            }

            // Every source is resolved and checked before the document changes: a mesh being
            // replaced may also be the source of a LOD or a collider.
            // A merge's kept node is the reference of its reshaped mesh, whichever nodes share that mesh.
            var mergeRemovals = new List<(FbxStructurePlan.Merge merge, FbxNode node)>();
            var keptNodes = new Dictionary<(string mesh, string node), FbxNode>();
            foreach (var merge in plan.merges)
            {
                var kept = MeshNodeOf(document, tagged, merge.kept, null)
                    ?? throw new FbxStructureRefusalException($"'{merge.kept.nodeName}', which the merge kept, is not a node of the FBX");
                keptNodes[(merge.kept.meshName, merge.kept.nodeName)] = kept;
                references[merge.kept.meshName] = Resolve(document, tagged, merge.kept.meshName, node: kept);
                mergeRemovals.AddRange(MergeRemovals(document, tagged, merge, kept).Select(node => (merge, node)));
            }
            RequireSeparateMerges(keptNodes, mergeRemovals);
            RequireMergesApartFromLods(plan, keptNodes, mergeRemovals);
            var splitSources = SplitSources(document, tagged, plan, keptNodes, mergeRemovals, preserveHierarchy);
            foreach (var lod in plan.lods)
            {
                RequireLodSibling(scene, Ref(lod.sourceName), lod.name, preserveHierarchy, plan.nodeRenames);
                RequirePlaceable(Ref(lod.sourceName), lod.mesh, lod.name);
                yield return Met();
            }
            // Identical geometry does not make a persisted source path valid: a
            // renamed or moved renderer must be regenerated before a document save.
            foreach (var collision in plan.collisions)
                if (plan.collisionSources.TryGetValue(collision.key, out var metadata) &&
                    !string.IsNullOrEmpty(metadata?.sourceMeshName) && !string.IsNullOrEmpty(metadata.sourceHierarchyPath))
                    CollisionRef(collision.key);
            var collisions = new List<(string key, List<Mesh> meshes, bool convex)>();
            foreach (var collision in plan.collisions)
            {
                yield return Met();
                if (CollisionUnchanged(collision, tagged)) continue;
                collisions.Add(collision);
                var (key, meshes, _) = collision;
                var source = CollisionRef(key);
                RequireSiblingRoom(scene, source, preserveHierarchy);
                foreach (var mesh in meshes) RequirePlaceable(source, mesh, key + "_COL");
                // The `{key}_COL` subtree the write replaces must be this tool's, as for a superseded one.
                foreach (var old in FbxStructureEdit.ChildrenNamed(source.node.GetParent(), key + "_COL"))
                    RequireOwnedCollisionSubtree(old, key);
            }
            foreach (var (name, mesh) in plan.reshaped)
            {
                RequirePlaceable(Ref(name), mesh, name);
                yield return Met();
            }
            var shifts = ShiftTargets(tagged, plan, Ref);
            var moves = NodeMoveTargets(document, plan, Ref, preserveHierarchy);
            var placements = plan.rootPlacements.Select(p => (target: RootPlacementTarget(document, tagged, p.path, preserveHierarchy), p.mesh)).ToList();
            foreach (var (target, mesh) in placements) RequirePlaceable(target, mesh, target.name);
            foreach (var lod in plan.lods.Where(l => l.materials != null))
                RequireMaterials(Ref(lod.sourceName).submeshMaterials, lod.materials, lod.replaced, lod.name);
            var materialTargets = new List<(FbxStructurePlan.MaterialEdit edit, FbxNode node, int[] slots)>();
            var editedNodes = new Dictionary<(int mesh, int node), FbxStructurePlan.MaterialEdit>();
            foreach (var edit in plan.materials)
            {
                FbxNode keptNode = null;
                if (edit.mergeKept != null) keptNodes.TryGetValue((edit.mergeKept.meshName, edit.mergeKept.nodeName), out keptNode);
                var (target, key) = MaterialTarget(document, tagged, edit, keptNode);
                // Several renderers of one node (scene instances of the model) can take one set.
                if (editedNodes.TryGetValue(key, out var earlier))
                {
                    if (earlier.materials.SequenceEqual(edit.materials)) continue;
                    throw new FbxStructureRefusalException($"'{edit.nodeName}': renderers of the same FBX node were given different materials; the node can hold one set");
                }
                editedNodes[key] = edit;
                materialTargets.Add(target);
            }

            var obsoleteNodes = ObsoleteCollisionNodes(scene, plan);
            // The meshes made by hand are found while the document is as the import saw it; one under a node that
            // leaves anyway, or that is such a node, goes with it.
            var handMadeNodes = new List<FbxNode>();
            foreach (var node in HandMadeCollisionNodes(document, plan))
                if (!Under(node, obsoleteNodes) && !Under(node, handMadeNodes)) handMadeNodes.Add(node);
            int changes = obsoleteNodes.Count + handMadeNodes.Count;
            foreach (var obsolete in obsoleteNodes)
            {
                log.Add($"'{obsolete.GetName()}': removed superseded managed collision node");
                FbxStructureEdit.RemoveSubtree(obsolete);
            }
            foreach (var handMade in handMadeNodes)
            {
                log.Add($"'{handMade.GetName()}': removed the collision mesh made by hand");
                FbxStructureEdit.RemoveSubtree(handMade);
            }
            // Material edits first: a generated LOD starts with its source node's materials,
            // which must already be the ones the source renderer was given.
            foreach (var (edit, node, slots) in materialTargets)
            {
                int changed = ReplaceSlots(scene, node, node.GetMesh()?.GetName(), slots, edit.materials, edit.replaced, options);
                if (changed == 0) continue;
                log.Add($"'{edit.nodeName}': {changed} material slot(s) take the renderer's materials");
                changes++;
            }
            foreach (var lod in plan.lods)
            {
                var r = Ref(lod.sourceName);
                int removed = RemoveNamed(r.node.GetParent(), lod.name);
                float progress = Met();
                var read = SourceOf(lod.mesh, r, options);
                bool quads = QuadsAgain(r, options);
                FbxMeshData data = null;
                using (var building = document.Work($"Building '{lod.name}'", () =>
                    {
                        if (quads) read.PairIntoQuads();
                        data = FbxMeshData.FromTriangles(read, r.fit, r.reverse, r.submeshMaterials);
                    }, progress, sliced))
                    while (building.MoveNext()) yield return building.Current;
                var node = FbxStructureEdit.AddSibling(r.node, lod.name, true);
                FbxStructureEdit.AddMaterials(node, r.node, Enumerable.Range(0, r.node.GetMaterialCount()));
                // The LOD's mesh is made from its source's and carries its UV set names.
                int slots = lod.materials != null ? ReplaceSlots(scene, node, r.mesh.GetName(), r.submeshMaterials, lod.materials, lod.replaced, options) : 0;
                FbxMesh lodMesh = null;
                using (var writing = document.Work($"Writing '{lod.name}'", () => lodMesh = FbxStructureEdit.CreateMesh(scene, lod.name, data), progress, sliced))
                    while (writing.MoveNext()) yield return writing.Current;
                node.SetNodeAttribute(lodMesh);
                options.wholeMeshes.Add(lodMesh);
                log.Add($"'{lod.name}': {data.polygonSizes.Length} polygon(s) next to '{r.node.GetName()}'{(removed > 0 ? " (replacing the node of that name)" : "")}" +
                    (slots > 0 ? $", {slots} material slot(s) of its own" : ""));
                changes++;
            }
            foreach (var collision in collisions)
            {
                changes += WriteCollision(scene, CollisionRef(collision.key), collision, log);
                yield return Met();
            }
            foreach (var (target, mesh) in placements)
            {
                var before = FbxPolygonCopy.Affine.Placement(target.node);
                FbxStructureEdit.ResetTransform(target.node);
                if (!FbxStructureEdit.SamePlacement(target.node.GetParent(), target.node, false))
                    throw new FbxStructureRefusalException($"'{target.node.GetName()}' does not sit at the model root's placement after its transform was reset");
                // The file's polygons moved by the offset the node no longer has: nothing is rebuilt.
                var replacement = MovedCollision(scene, target, mesh, before, options);
                if (replacement == null)
                {
                    var placed = CollisionData(mesh, target);
                    NoteTriangulation(options, target.node.GetName(), target.mesh, placed);
                    replacement = FbxStructureEdit.CreateMesh(scene, target.mesh.GetName(), placed);
                }
                FbxStructureEdit.ReplaceMesh(target.mesh, replacement);
                log.Add($"'{target.node.GetName()}': its offset from the model root baked into its mesh; the node sits at the root's placement");
                changes++;
                yield return Met();
            }
            foreach (var (name, mesh) in plan.reshaped)
            {
                var r = Ref(name);
                // A merge untouched since takes the merged nodes' polygons as the file has them.
                var merge = plan.merges.Find(m => m.exact && m.kept.meshName == name);
                var replacement = merge != null ? ExactMerge(scene, r, merge, mergeRemovals, mesh, options) : null;
                string how = "copied from the merged nodes as they are";
                // Any other change of faces keeps the file's polygons Unity still shows as they were.
                if (replacement == null)
                {
                    replacement = KeptPolygons(scene, r, tagged.TryGetValue(name, out var tag) ? tag : null, mesh, options, out int changedFaces);
                    if (replacement != null)
                        how = changedFaces == 0 ? "the file's polygons kept" : $"the file's polygons kept, {changedFaces} changed face(s) from Unity's mesh";
                }
                float progress = Met();
                if (replacement == null)
                {
                    var read = SourceOf(mesh, r, options);
                    bool quads = LodSourceReductions.FullOf(mesh) != null && QuadsAgain(r, options);
                    void FromUnitysMesh()
                    {
                        if (quads) read.PairIntoQuads();
                        var data = FbxMeshData.FromTriangles(read, r.fit, r.reverse, r.submeshMaterials);
                        NoteTriangulation(options, name, r.mesh, data);
                        replacement = FbxStructureEdit.CreateMesh(scene, r.mesh.GetName(), data);
                    }
                    using (var building = document.Work($"Building '{name}'", FromUnitysMesh, progress, sliced))
                        while (building.MoveNext()) yield return building.Current;
                    how = "from Unity's mesh";
                }
                int polygons = replacement.GetPolygonCount();
                int nodes = FbxStructureEdit.ReplaceMesh(r.mesh, replacement);
                options.wholeMeshes.Add(replacement);
                log.Add($"'{name}': geometry replaced ({polygons} polygon(s) {how}, {nodes} node(s); node, transform and materials kept)");
                changes++;
                yield return progress;
            }
            foreach (var (split, r) in splitSources)
            {
                var read = new SplitRead(r, options);
                foreach (var part in split.parts)
                {
                    WriteSplitPart(scene, split, part, read, options, log);
                    yield return Met();
                }
                RemoveSplitSource(split, r, options, log);
                changes += split.parts.Count + 1;
            }
            foreach (var (shift, r) in shifts)
            {
                ShiftPoints(r, shift.offset);
                log.Add($"'{shift.name}': every point moved by ({shift.offset.x:G6}, {shift.offset.y:G6}, {shift.offset.z:G6}) for the pivot; faces, channels and nodes kept");
                changes++;
            }
            foreach (var move in moves)
            {
                MoveNode(move);
                log.Add($"'{move.node.GetName()}': pivot moved, {move.kept.Count} child node(s) kept in place");
                changes++;
            }
            // After the kept node took the merged geometry: a node it shared its mesh with keeps that mesh alive.
            foreach (var (merge, node) in mergeRemovals)
            {
                string removed = node.GetName();
                // RemoveSubtree destroys the mesh with the last node showing it.
                var mesh = node.GetMesh();
                if (mesh != null && mesh.GetNodeCount() == 1) options.removedMeshes.Add(mesh);
                FbxStructureEdit.RemoveSubtree(node);
                log.Add($"'{removed}': removed, merged into '{merge.kept.nodeName}'");
                changes++;
            }
            // Last: the nodes above are found by the names the import gave them.
            if (plan.nodeRenames != null)
            {
                plan.nodeRenames.Edit(document);
                foreach (var (oldName, newName) in plan.nodeRenames.Names)
                {
                    log.Add($"'{oldName}': renamed '{newName}', so that its generated levels group with it");
                    changes++;
                }
            }
            done(changes);
        }

        // The FBX mesh of each point shift, checked before the document changes: one node shows it (the
        // points of a mesh several nodes share would move under each of them), and no other shift or
        // whole-mesh write takes it.
        static List<(FbxStructurePlan.PointShift shift, Reference r)> ShiftTargets(Dictionary<string, FbxChannelWrite.Tagged> tagged,
            FbxStructurePlan plan, Func<string, Reference> resolve)
        {
            var targets = new List<(FbxStructurePlan.PointShift, Reference)>();
            if (plan.pointShifts.Count == 0) return targets;
            if (plan.merges.Count > 0 || plan.splits.Count > 0)
                throw new FbxStructureRefusalException("a pivot move is saved on its own, not with a merge or a split of nodes");
            var taken = new HashSet<FbxMesh>(plan.reshaped.Select(r => resolve(r.name).mesh));
            foreach (var shift in plan.pointShifts)
            {
                if (tagged.TryGetValue(shift.name, out var tag) && tag.ambiguous)
                    throw new FbxStructureRefusalException($"'{shift.name}': several meshes of the FBX import under that name; which one it is cannot be told");
                var r = resolve(shift.name);
                if (r.mesh.GetNodeCount() > 1)
                    throw new FbxStructureRefusalException($"'{shift.name}': its FBX mesh is shown by {r.mesh.GetNodeCount()} nodes; moving its points would move it under each of them");
                // The shift is made for the pose the file stands in: under an animated node it would turn or
                // scale with the animation, and the root's move would not cancel it in other poses.
                for (var node = r.mesh.GetNode(0); node != null; node = node.GetParent())
                    if (FbxStructureEdit.HasTransformAnimation(node))
                        throw new FbxStructureRefusalException($"'{shift.name}': '{node.GetName()}' is animated; the pivot of an animated model cannot be moved through its points");
                if (!taken.Add(r.mesh))
                    throw new FbxStructureRefusalException($"'{shift.name}': its FBX mesh is edited twice in one save");
                targets.Add((shift, r));
            }
            return targets;
        }

        // Every control point by the offset, taken into the mesh's own space through the import's map.
        static void ShiftPoints(Reference r, Vector3 offset)
        {
            r.fit.OffsetToFbx(offset.x, offset.y, offset.z, out double fx, out double fy, out double fz);
            for (int i = 0; i < r.mesh.GetControlPointsCount(); i++)
            {
                var point = r.mesh.GetControlPointAt(i);
                point[0] += fx;
                point[1] += fy;
                point[2] += fz;
                r.mesh.SetControlPointAt(point, i);
            }
        }

        // ── Node pivot ──

        sealed class NodeMoveTarget
        {
            public FbxNode node;
            public readonly List<FbxNode> kept = new List<FbxNode>();
            // The node's translation change (its parent's space), and its children's (its own space).
            public double[] translation, back;
        }

        // Each node move's node and children, resolved and checked, and the vectors it takes, worked out
        // before the document changes. The pivot's Unity vector reaches the file through a mesh of the
        // model: Unity's space of that mesh maps into its control points (the import's fit), and those
        // through the mesh's node into the scene; the node's and its parent's global transforms bring
        // that vector into their own spaces.
        static List<NodeMoveTarget> NodeMoveTargets(FbxSourceDocument document, FbxStructurePlan plan, Func<string, Reference> resolve, bool preserveHierarchy)
        {
            var targets = new List<NodeMoveTarget>();
            if (plan.nodeMoves.Count == 0) return targets;
            if (plan.nodeMoves.Count > 1)
                throw new FbxStructureRefusalException("one part's pivot is moved at a time");
            if (plan.merges.Count > 0 || plan.splits.Count > 0)
                throw new FbxStructureRefusalException("a pivot move is saved on its own, not with a merge or a split of nodes");
            foreach (var move in plan.nodeMoves)
            {
                var node = (move.ofRoot ? FbxNodeRename.ImportRoot(document.Scene, preserveHierarchy) : NodeAtImportedPath(document, move.path, preserveHierarchy))
                    ?? throw new FbxStructureRefusalException($"'{CollisionHierarchyAnalyzer.NodeName(move.path)}' is not a node of the FBX");
                string name = node.GetName();
                for (var at = node; at != null; at = at.GetParent())
                    if (FbxStructureEdit.HasTransformAnimation(at))
                        throw new FbxStructureRefusalException($"'{name}': '{at.GetName()}' is animated; the pivot of an animated part cannot be moved");
                var target = new NodeMoveTarget { node = node };
                var carried = new HashSet<FbxNode>();
                foreach (var path in move.carried)
                    carried.Add(NodeAtImportedPath(document, path, preserveHierarchy)
                        ?? throw new FbxStructureRefusalException($"'{CollisionHierarchyAnalyzer.NodeName(path)}' is not a node of the FBX"));
                // A carried child's points take the part's shift in its own space: an animated turn or scale would part them.
                foreach (var child in carried)
                    if (FbxStructureEdit.HasTransformAnimation(child))
                        throw new FbxStructureRefusalException($"'{child.GetName()}' moves with '{name}' and is animated; its points would not stay with the part");
                foreach (var (path, _) in move.kept)
                    target.kept.Add(NodeAtImportedPath(document, path, preserveHierarchy)
                        ?? throw new FbxStructureRefusalException($"'{CollisionHierarchyAnalyzer.NodeName(path)}' is not a node of the FBX"));
                // Under the root nothing moves that is not named: a camera Unity leaves out of the import stays as it is.
                for (int i = 0; i < node.GetChildCount() && !move.ofRoot; i++)
                {
                    var child = node.GetChild(i);
                    if (target.kept.Contains(child)) continue;
                    if (!carried.Contains(child))
                        throw new FbxStructureRefusalException($"'{name}': its child node '{child.GetName()}' is not in Unity's import of the model, and would move with it");
                }
                foreach (var child in target.kept)
                {
                    if (child.GetParent() != node)
                        throw new FbxStructureRefusalException($"'{child.GetName()}' is not a child of '{name}' in the FBX");
                    if (FbxStructureEdit.HasTransformCurves(child))
                        throw new FbxStructureRefusalException($"'{child.GetName()}' has transform curves, which would put its old place back when they play");
                }
                if (!move.ofRoot && FbxStructureEdit.HasTransformCurves(node))
                    throw new FbxStructureRefusalException($"'{name}' has transform curves, which would put its old place back when they play");
                var reference = resolve(move.referenceMesh);
                var global = SceneVector(move, reference);
                var nodeLinear = FbxPolygonCopy.Affine.Of(node.EvaluateGlobalTransform()).linear;
                target.back = Solve3(nodeLinear, global)
                    ?? throw new FbxStructureRefusalException($"'{name}' is scaled to zero in the FBX");
                if (move.ofRoot)
                {
                    target.translation = new double[3];
                    targets.Add(target);
                    continue;
                }
                var parent = node.GetParent();
                var parentLinear = parent != null ? FbxPolygonCopy.Affine.Of(parent.EvaluateGlobalTransform()).linear : FbxPolygonCopy.Affine.Identity().linear;
                target.translation = Solve3(parentLinear, global)
                    ?? throw new FbxStructureRefusalException($"'{name}': its parent is scaled to zero in the FBX");
                targets.Add(target);
            }
            return targets;
        }

        // The node's pivot as a vector of the FBX scene: from the node's Unity space into the reference
        // mesh's, into its control points, and through its node's placement.
        static double[] SceneVector(FbxStructurePlan.NodeMove move, Reference reference)
        {
            var inRoot = move.rootFromNode.MultiplyVector(move.pivot);
            if (Mathf.Abs(move.rootFromReference.determinant) < 1e-12f)
                throw new FbxStructureRefusalException($"'{move.referenceMesh}' is scaled to zero in Unity's import");
            var inReference = move.rootFromReference.inverse.MultiplyVector(inRoot);
            reference.fit.OffsetToFbx(inReference.x, inReference.y, inReference.z, out double fx, out double fy, out double fz);
            var placement = FbxPolygonCopy.Affine.Placement(reference.node).linear;
            return new[]
            {
                placement[0] * fx + placement[1] * fy + placement[2] * fz,
                placement[3] * fx + placement[4] * fy + placement[5] * fz,
                placement[6] * fx + placement[7] * fy + placement[8] * fz,
            };
        }

        // x with m·x = b (m row by row), or null when m has no inverse.
        internal static double[] Solve3(double[] m, double[] b)
        {
            double det = RowMajor3x3.Determinant(m);
            double scale = 0;
            foreach (double v in m) scale = Math.Max(scale, Math.Abs(v));
            if (scale == 0 || Math.Abs(det) <= 1e-12 * scale * scale * scale) return null;
            var x = new double[3];
            for (int column = 0; column < 3; column++)
            {
                var replaced = (double[])m.Clone();
                for (int row = 0; row < 3; row++) replaced[row * 3 + column] = b[row];
                x[column] = RowMajor3x3.Determinant(replaced) / det;
            }
            return x;
        }

        // The node goes to its pivot (its translation, in its parent's space); the children it does not
        // carry take that back in its space, so they stay where they were.
        static void MoveNode(NodeMoveTarget move)
        {
            var t = move.node.LclTranslation.Get();
            move.node.LclTranslation.Set(new FbxDouble3(t[0] + move.translation[0], t[1] + move.translation[1], t[2] + move.translation[2]));
            foreach (var child in move.kept)
            {
                var c = child.LclTranslation.Get();
                child.LclTranslation.Set(new FbxDouble3(c[0] - move.back[0], c[1] - move.back[1], c[2] - move.back[2]));
            }
        }

        // The node at a path below the imported root (CollisionHierarchyAnalyzer.RelativePath), mesh or not,
        // read from the root the import takes (the file's single top node when it drops the hierarchy's top).
        static FbxNode NodeAtImportedPath(FbxSourceDocument document, string importedPath, bool preserveHierarchy)
        {
            if (string.IsNullOrEmpty(importedPath) || importedPath == ".") return null;
            return FbxNodeRename.FbxNodeAt(FbxNodeRename.ImportRoot(document.Scene, preserveHierarchy), importedPath);
        }

        // A mesh written whole is built from Unity's mesh, which the import triangulated: the quads
        // and n-gons its FBX mesh had and the new one lacks are triangles from this save on.
        // Fewer of them with no more triangles than before is faces removed, not triangulated; and
        // the triangles gained bound how many can have been: a quad makes two, an n-gon three or more.
        static void NoteTriangulation(Options options, string name, FbxMesh old, FbxMeshData replacement)
        {
            var (quads, ngons) = FbxPolygonChecks.LargePolygons(old);
            int gained = replacement.polygonSizes.Count(size => size == 3) - (old.GetPolygonCount() - quads - ngons);
            if (gained <= 0) return;
            // One budget for both: the n-gons take three triangles each, the quads two of what is left.
            // The faces are not matched one to one, so the count is an upper bound and is worded as one.
            int lostNgons = Math.Max(0, Math.Min(ngons - replacement.polygonSizes.Count(size => size > 4), gained / 3));
            int lostQuads = Math.Max(0, Math.Min(quads - replacement.polygonSizes.Count(size => size == 4), (gained - lostNgons * 3) / 2));
            string lost = FbxPolygonChecks.Triangulated(lostQuads, lostNgons, 0, 0);
            if (lost != null)
                options.warnings.Add($"'{name}': its geometry is written whole from Unity's mesh, so up to {lost} of the file became triangles " +
                    "(Unity's import triangulates them; quads stay with Keep Quads on the importer, n-gons never do)");
        }

        // The same for a mesh that keeps the file's polygons beside its changed faces: the quads the
        // change left out, as far as triangles stand in their place (faces only taken away leave none).
        static void NoteChangedQuads(Options options, Reference r, List<int> kept, List<int> changedSizes)
        {
            int lost = FbxPolygonChecks.LargePolygons(r.mesh).quads - kept.Count(p => r.mesh.GetPolygonSize(p) == 4) - changedSizes.Count(size => size == 4);
            string quads = FbxPolygonChecks.Triangulated(Math.Min(lost, changedSizes.Count(size => size == 3) / 2), 0, 0, 0);
            if (quads != null)
                options.warnings.Add($"'{r.name}': up to {quads} whose faces were changed are triangles in the file now (quads stay with Keep Quads on the importer)");
        }

        // ── Split ──

        // Every split's source node, resolved and checked before the document changes: a node of the
        // file the save does not also merge, reshape or generate a LOD from, with room for its parts.
        static List<(FbxStructurePlan.Split split, Reference source)> SplitSources(FbxSourceDocument document,
            Dictionary<string, FbxChannelWrite.Tagged> tagged, FbxStructurePlan plan, Dictionary<(string mesh, string node), FbxNode> keptNodes,
            List<(FbxStructurePlan.Merge merge, FbxNode node)> mergeRemovals, bool preserveHierarchy)
        {
            var sources = new List<(FbxStructurePlan.Split, Reference)>();
            RequireDistinctPartNames(plan.splits);
            foreach (var split in plan.splits)
            {
                var node = MeshNodeOf(document, tagged, split.source, null)
                    ?? throw new FbxStructureRefusalException($"'{split.source.nodeName}', which was split, is not a node of the FBX");
                RequireSplitAlone(split, node, plan, keptNodes, mergeRemovals, sources);
                var source = Resolve(document, tagged, split.source.meshName, node: node);
                RequireSplitRoom(document, split, source, preserveHierarchy);
                source.polygonSubmeshes = PolygonSubmeshes(source.mesh, tagged[split.source.meshName]);
                sources.Add((split, source));
            }
            return sources;
        }

        // No two parts of this save share a name: the parts are found again by name after the import.
        static void RequireDistinctPartNames(List<FbxStructurePlan.Split> splits)
        {
            var owners = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var split in splits)
                foreach (var part in split.parts)
                {
                    if (owners.TryGetValue(part.name, out var other))
                        throw new FbxStructureRefusalException($"'{part.name}' would be the name of a part of '{other}' and of '{split.source.nodeName}'; rename a node or a material so their parts differ");
                    owners.Add(part.name, split.source.nodeName);
                }
        }

        // The split node is in no other change of this save.
        static void RequireSplitAlone(FbxStructurePlan.Split split, FbxNode node, FbxStructurePlan plan, Dictionary<(string mesh, string node), FbxNode> keptNodes,
            List<(FbxStructurePlan.Merge merge, FbxNode node)> mergeRemovals, List<(FbxStructurePlan.Split, Reference)> sources)
        {
            string nodeName = split.source.nodeName;
            if (keptNodes.ContainsValue(node) || mergeRemovals.Exists(m => m.node == node))
                throw new FbxStructureRefusalException($"'{nodeName}' was split and is also in a merge; save one of them, then make the other");
            if (sources.Exists(s => s.Item2.node == node))
                throw new FbxStructureRefusalException($"'{nodeName}' was split twice (by two objects of that node); the file can take it apart once");
            if (plan.lods.Exists(l => l.sourceName == split.source.meshName) || plan.reshaped.Exists(r => r.name == split.source.meshName))
                throw new FbxStructureRefusalException($"'{nodeName}' was split while another object of its mesh '{split.source.meshName}' has edited faces or generated LODs; save one of them first");
        }

        // The parts have a place: beside the node or under it, under names not taken there.
        static void RequireSplitRoom(FbxSourceDocument document, FbxStructurePlan.Split split, Reference source, bool preserveHierarchy)
        {
            string nodeName = split.source.nodeName;
            var node = source.node;
            if (split.underSource) RequireNoAnimation(source);
            else RequireSiblingRoom(document.Scene, source, preserveHierarchy);
            // A node that stays loses its mesh, which other nodes showing it would lose too.
            if ((split.underSource || node.GetChildCount() > 0) && source.mesh.GetNodeCount() > 1)
                throw new FbxStructureRefusalException($"'{nodeName}' stays in the file after its split (it holds the parts or children of its own), but its mesh '{split.source.meshName}' is shown by other nodes too; the file cannot take it off this node alone");
            var siblings = split.underSource ? node : node.GetParent();
            foreach (var part in split.parts)
            {
                RequirePlaceable(source, part.mesh, part.name);
                if (FbxStructureEdit.ChildrenNamed(siblings, part.name).Exists(n => n != node))
                    throw new FbxStructureRefusalException($"'{part.name}', a part of the split of '{nodeName}', is the name of a node already there");
                if (MeshNamed(document.Scene.GetRootNode(), part.name, node))
                    throw new FbxStructureRefusalException($"'{part.name}', a part of the split of '{nodeName}', is the name of a mesh elsewhere in the file; the import would not tell the two apart");
            }
        }

        // A node other than the split one that shows a mesh by that name (its own or its mesh's):
        // the parts are found again by mesh name after the import.
        static bool MeshNamed(FbxNode node, string name, FbxNode except)
        {
            if (node == null) return false;
            var mesh = node.GetMesh();
            if (node != except && mesh != null && (node.GetName() == name || mesh.GetName() == name)) return true;
            for (int i = 0; i < node.GetChildCount(); i++)
                if (MeshNamed(node.GetChild(i), name, except)) return true;
            return false;
        }

        static void RequireNoAnimation(Reference source)
        {
            if (FbxStructureEdit.HasTransformAnimation(source.node))
                throw new FbxStructureRefusalException($"'{source.node.GetName()}' has an animated transform; its parts would not follow the animation");
        }

        // Each part a node with its mesh and the source's material of its submesh (or the part
        // renderer's own), beside the source or under it; then the source's mesh leaves the file,
        // and the source node with it unless it holds the parts or children of its own.
        static void WriteSplitPart(FbxScene scene, FbxStructurePlan.Split split, FbxStructurePlan.SplitPart part, SplitRead read, Options options, List<string> log)
        {
            var r = read.source;
            int slot = r.submeshMaterials != null && part.submeshes[0] < r.submeshMaterials.Length ? r.submeshMaterials[part.submeshes[0]] : -1;
            int[] slots = slot >= 0 ? new[] { 0 } : null;
            // An untouched part takes the source's polygons of its material as the file has them.
            var mesh = part.exact && slot >= 0 ? ExactSplitPart(scene, part, read, slot, 0, options) : null;
            string how = "copied as they are";
            if (mesh == null)
            {
                var data = FbxMeshData.FromTriangles(SourceOf(part.mesh, r, options), r.fit, r.reverse, slots);
                NoteTriangulation(options, part.name, r.mesh, data);
                mesh = FbxStructureEdit.CreateMesh(scene, part.name, data);
                how = "from Unity's mesh";
            }
            var node = split.underSource ? FbxStructureEdit.AddChild(r.node, part.name, r.node) : FbxStructureEdit.AddSibling(r.node, part.name, true);
            if (slot >= 0) FbxStructureEdit.AddMaterials(node, r.node, new[] { slot });
            int own = slot >= 0 && part.material != null
                ? ReplaceSlots(scene, node, r.mesh.GetName(), slots, new[] { part.material }, new[] { part.replaced }, options) : 0;
            node.SetNodeAttribute(mesh);
            options.wholeMeshes.Add(mesh);
            log.Add($"'{part.name}': {mesh.GetPolygonCount()} polygon(s) of '{split.source.nodeName}' (submesh {string.Join(" and ", part.submeshes)}, {how}) " +
                (split.underSource ? "under it" : "next to it") + (own > 0 ? ", with the renderer's material" : ""));
        }

        // The source's mesh leaves the file, and the source node with it unless it holds the parts
        // or children of its own.
        static void RemoveSplitSource(FbxStructurePlan.Split split, Reference r, Options options, List<string> log)
        {
            string sourceName = r.node.GetName();
            var sourceMesh = r.node.GetMesh();
            bool lastNode = sourceMesh != null && sourceMesh.GetNodeCount() == 1;
            if (lastNode) options.removedMeshes.Add(sourceMesh);
            if (split.underSource || r.node.GetChildCount() > 0)
            {
                // The node stays (it holds the parts, or children of its own): only its mesh goes,
                // the one node showing it (SplitSources).
                sourceMesh.Destroy();
                log.Add($"'{sourceName}': its mesh left the file, split into {split.parts.Count} node(s); the node stays");
            }
            else
            {
                FbxStructureEdit.RemoveSubtree(r.node);
                log.Add($"'{sourceName}': split into {split.parts.Count} node(s) and removed");
            }
        }

        // ── Polygons copied as the file has them ──

        // A split part's polygons: the source mesh's of the part's material slot, on the part
        // node's own slot. Under Keep Quads the slot's quads and its triangles are two submeshes, two
        // parts where the renderer showed them in two materials: each takes the polygons of its own,
        // and one Unity shows no face of goes with the slot's first.
        static FbxMesh ExactSplitPart(FbxScene scene, FbxStructurePlan.SplitPart part, SplitRead read, int slot, int partSlot, Options options)
        {
            using var shared = read.Share();
            return Exact(scene, part.name, new List<FbxPolygonCopy.Piece> { read.PieceOf(part, slot) }, partSlot, part.mesh, read.source, options);
        }

        // What the parts of one split take from the mesh they were in, read once for all of them: its topology and
        // layers, its polygons' materials and Unity's cut of its n-gons are each a walk over the whole mesh, and a
        // split makes a part per material. Used while the source mesh stands in the file as it was.
        sealed class SplitRead
        {
            internal readonly Reference source;
            readonly Options options;
            readonly FbxPolygonCopy.KeptReads reads = new FbxPolygonCopy.KeptReads();
            int[] materials;
            List<string> uvNames;
            Func<int, IReadOnlyList<int[]>> ngon;

            internal SplitRead(Reference source, Options options)
            {
                this.source = source;
                this.options = options;
            }

            // Open around the building of one part: the parts are written a step each, and other work runs between them.
            internal IDisposable Share() => reads.Share();

            internal FbxPolygonCopy.Piece PieceOf(FbxStructurePlan.SplitPart part, int slot)
            {
                if (materials == null)
                {
                    materials = FbxStructureEdit.PolygonMaterials(source.mesh);
                    uvNames = options.uvSetNamesOf?.Invoke(source.mesh.GetName());
                    ngon = options.ngonCut?.Invoke(source.mesh);
                }
                int first = Array.IndexOf(source.submeshMaterials, slot);
                var polygons = FbxPolygonCopy.PolygonsOfMaterial(materials, slot)
                    .FindAll(p => Array.IndexOf(part.submeshes, source.polygonSubmeshes[p] < 0 ? first : source.polygonSubmeshes[p]) >= 0);
                return new FbxPolygonCopy.Piece { mesh = source.mesh, polygons = polygons, uvNames = uvNames, ngon = ngon };
            }
        }

        // A merge's polygons: the kept node's mesh as it is, then each merged node's, placed in the
        // kept node's space by where the two nodes put their meshes in the file.
        static FbxMesh ExactMerge(FbxScene scene, Reference r, FbxStructurePlan.Merge merge,
            List<(FbxStructurePlan.Merge merge, FbxNode node)> removals, Mesh result, Options options)
        {
            var pieces = new List<FbxPolygonCopy.Piece>
            {
                new FbxPolygonCopy.Piece { mesh = r.mesh, uvNames = options.uvSetNamesOf?.Invoke(r.mesh.GetName()), ngon = options.ngonCut?.Invoke(r.mesh) },
            };
            FbxPolygonCopy.Affine toKept;
            try { toKept = FbxPolygonCopy.Affine.Placement(r.node).Inverse(); }
            catch (System.IO.InvalidDataException error)
            {
                options.warnings.Add($"'{merge.kept.nodeName}': {error.Message} The merge is written from Unity's mesh.");
                return null;
            }
            foreach (var (m, node) in removals)
            {
                var mesh = m == merge ? node.GetMesh() : null;
                if (mesh == null) continue;
                pieces.Add(new FbxPolygonCopy.Piece
                {
                    mesh = mesh, place = FbxPolygonCopy.Affine.Then(FbxPolygonCopy.Affine.Placement(node), toKept),
                    uvNames = options.uvSetNamesOf?.Invoke(mesh.GetName()), ngon = options.ngonCut?.Invoke(mesh),
                });
            }
            int material = r.submeshMaterials != null && r.submeshMaterials.Length > 0 ? r.submeshMaterials[0] : -1;
            return Exact(scene, r.mesh.GetName(), pieces, material, result, r, options);
        }

        // The copy, when it holds what Unity shows: at least the triangles of the result (a polygon
        // of n corners makes n - 2), and the result's points where the copy has its points (an
        // object moved apart from its node since would land elsewhere). Otherwise null, with the
        // reason: the save then writes Unity's mesh.
        static FbxMesh Exact(FbxScene scene, string name, List<FbxPolygonCopy.Piece> pieces, int material, Mesh result, Reference r, Options options)
        {
            if (pieces.Any(p => ShadedBySmoothingAlone(p.mesh, options)))
            {
                options.warnings.Add($"'{name}': the file shades it by smoothing groups alone, which a copy of its polygons cannot keep; it is written from Unity's mesh");
                return null;
            }
            int unity = UnityTriangles(result);
            int file = pieces.Sum(p => FbxPolygonCopy.Triangles(p.mesh, p.polygons ?? Enumerable.Range(0, p.mesh.GetPolygonCount())));
            if (file < unity)
            {
                options.warnings.Add($"'{name}': Unity shows {unity} triangle(s) where the file's polygons make {file}; it is written from Unity's mesh");
                return null;
            }
            FbxMesh made;
            try { made = FbxPolygonCopy.Build(scene, name, pieces, material, options.warnings); }
            catch (System.IO.InvalidDataException error)
            {
                options.warnings.Add($"{error.Message}; '{name}' is written from Unity's mesh");
                return null;
            }
            var expected = FbxMeshData.FromTriangles(SourceOf(result, r, options), r.fit, r.reverse, null);
            // A UV set the save writes for this mesh (a lightmap UV baked into the file) that the
            // file's polygons do not carry: the copy would leave it out or zero it.
            if (FbxLayerChannels.UvElements(made).Count < expected.uvs.Count)
            {
                made.Destroy();
                options.warnings.Add($"'{name}': the file's polygons lack UV set(s) the save writes for it (a lightmap UV baked into the file); it is written from Unity's mesh");
                return null;
            }
            if (!SamePoints(FbxStructureEdit.ControlPoints(made), expected.controlPoints) || !SameCorners(made, expected))
            {
                made.Destroy();
                options.warnings.Add($"'{name}': the scene shows its faces elsewhere than the file's nodes put them (an object moved or turned since); it is written from Unity's mesh");
                return null;
            }
            return made;
        }

        // A collision mesh taken to the root's placement: its own polygons and values, each point
        // where the node's old placement put it, now in the space of its reset node.
        static FbxMesh MovedCollision(FbxScene scene, Reference target, Mesh placed, FbxPolygonCopy.Affine before, Options options)
        {
            FbxPolygonCopy.Affine move;
            try { move = FbxPolygonCopy.Affine.Then(before, FbxPolygonCopy.Affine.Placement(target.node).Inverse()); }
            catch (System.IO.InvalidDataException error)
            {
                options.warnings.Add($"'{target.node.GetName()}': {error.Message} Its collision is written from Unity's mesh.");
                return null;
            }
            var piece = new FbxPolygonCopy.Piece
            {
                mesh = target.mesh, place = move, uvNames = options.uvSetNamesOf?.Invoke(target.mesh.GetName()), ngon = options.ngonCut?.Invoke(target.mesh),
                // A collision mesh carries no UV sets and no vertex colours (Documentation~/Dev/Fbx/FBX.md §3).
                shapeOnly = true,
            };
            FbxMesh made;
            try { made = FbxPolygonCopy.Build(scene, target.mesh.GetName(), new List<FbxPolygonCopy.Piece> { piece }, FbxPolygonCopy.KeepMaterials, options.warnings); }
            catch (System.IO.InvalidDataException error)
            {
                options.warnings.Add($"{error.Message}; '{target.node.GetName()}' is written from Unity's mesh");
                return null;
            }
            if (SamePoints(FbxStructureEdit.ControlPoints(made), CollisionData(placed, target).controlPoints)) return made;
            made.Destroy();
            options.warnings.Add($"'{target.node.GetName()}': its collision in the root's space is not where the file's points move to; it is written from Unity's mesh");
            return null;
        }

        // A mesh whose faces changed (a Cleanup fix, Edit Faces, a Prepare repair): every polygon of
        // the file whose faces Unity still shows with the same values (positions, normals, UVs,
        // colours, submesh) stays as the file has it; the faces left over (new, moved or edited
        // ones) are written from Unity's mesh, as triangles (quads under Keep Quads). Null when
        // the import's corners cannot be told or the channels differ (a set added or removed):
        // the save then writes the mesh whole from Unity's.
        static FbxMesh KeptPolygons(FbxScene scene, Reference r, FbxChannelWrite.Tagged tag, Mesh result, Options options, out int changedFaces)
        {
            changedFaces = 0;
            if (tag?.submeshCorners == null || tag.cornerPositions == null) return null;
            // The faces are told apart without their tangents (the import's tags hold none): a save
            // that writes tangents writes the mesh whole, so an edited tangent frame is never lost.
            if (options.writeTangents) return null;
            // A file whose shading is its smoothing groups alone (no normals) cannot keep it on
            // copied polygons (the wrapper reads no smoothing): the mesh is written whole with
            // Unity's normals, and its smoothing then follows them.
            if (ShadedBySmoothingAlone(r.mesh, options)) return null;
            var readable = MeshAccess.Readable(result, out bool copy);
            FbxMesh temporary = null;
            try
            {
                var keys = new FaceKeys(tag, readable);
                if (!keys.SameChannels) return null;
                var topology = new FbxLayerChannels.Topology(r.mesh);
                var resultFaces = ResultFaces(readable, keys, out var pool);
                var polygonFaces = ImportFaces(tag, topology, keys, readable, out var split);
                if (polygonFaces == null) return null;
                var used = new bool[resultFaces.Count];
                var kept = Unchanged(topology, polygonFaces, split, pool, used);
                var pieces = new List<FbxPolygonCopy.Piece>
                {
                    new FbxPolygonCopy.Piece { mesh = r.mesh, polygons = kept, uvNames = options.uvSetNamesOf?.Invoke(r.mesh.GetName()), ngon = options.ngonCut?.Invoke(r.mesh) },
                };
                changedFaces = used.Count(u => !u);
                // A file without normals cannot keep edited ones on its polygons: the mesh is then written whole.
                if (changedFaces > 0 && FbxLayerChannels.NormalElement(r.mesh) == null && NormalsEdited(tag, readable, topology, used.Length - changedFaces))
                    return null;
                if (changedFaces > 0) temporary = ChangedFaces(scene, r, result, options, resultFaces, used, pieces);
                var made = BuildKept(scene, r, result, options, pieces);
                if (made != null) NoteChangedQuads(options, r, kept, resultFaces.Where((_, i) => !used[i]).Select(f => f.vertices.Length).ToList());
                return made;
            }
            finally
            {
                temporary?.Destroy();
                if (copy) Object.DestroyImmediate(readable);
            }
        }

        // A mesh of the file with smoothing groups and no normals: its shading lives in the
        // smoothing alone, which the wrapper cannot read and a copy of its polygons would lose.
        static bool ShadedBySmoothingAlone(FbxMesh mesh, Options options)
            => FbxLayerChannels.NormalElement(mesh) == null && options.smoothingOf?.Invoke(mesh.GetName()) == true;

        // Whether more faces match the import when their normals are left out than with them: some
        // faces changed only in their normals, which a file without normals cannot hold.
        static bool NormalsEdited(FbxChannelWrite.Tagged tag, Mesh readable, FbxLayerChannels.Topology topology, int unchanged)
        {
            var keys = new FaceKeys(tag, readable, withNormals: false);
            var resultFaces = ResultFaces(readable, keys, out var pool);
            var polygonFaces = ImportFaces(tag, topology, keys, readable, out var split);
            if (polygonFaces == null) return true;
            var used = new bool[resultFaces.Count];
            Unchanged(topology, polygonFaces, split, pool, used);
            return used.Count(u => u) > unchanged;
        }

        // The result's faces, each with its key in the pool.
        static List<(int submesh, int[] vertices)> ResultFaces(Mesh readable, FaceKeys keys, out Dictionary<(int, long, long, long, long), List<int>> pool)
        {
            pool = new Dictionary<(int, long, long, long, long), List<int>>();
            var resultFaces = new List<(int submesh, int[] vertices)>();
            for (int s = 0; s < readable.subMeshCount; s++)
            {
                var t = readable.GetTopology(s);
                if (t != MeshTopology.Triangles && t != MeshTopology.Quads) continue;
                int size = t == MeshTopology.Quads ? 4 : 3;
                var indices = readable.GetIndices(s);
                for (int f = 0; f + size <= indices.Length; f += size)
                {
                    var face = new int[size];
                    Array.Copy(indices, f, face, 0, size);
                    var key = keys.ResultFace(s, face);
                    if (!pool.TryGetValue(key, out var list)) pool[key] = list = new List<int>();
                    list.Add(resultFaces.Count);
                    resultFaces.Add((s, face));
                }
            }
            return resultFaces;
        }

        // The import's faces of each polygon of the file; a polygon whose faces mix corners of
        // others is split. Null when the tags name corners the file does not have. A quad (Keep Quads)
        // in a submesh the edit left as triangles is Unity's two triangles of it: one edited quad
        // makes its whole submesh triangles, and the others are kept by their halves.
        static Dictionary<int, List<(int, long, long, long, long)>> ImportFaces(FbxChannelWrite.Tagged tag, FbxLayerChannels.Topology topology, FaceKeys keys, Mesh result, out HashSet<int> split)
        {
            var polygonFaces = new Dictionary<int, List<(int, long, long, long, long)>>();
            split = new HashSet<int>();
            for (int s = 0; s < tag.submeshCorners.Length && s < tag.submeshFaceSizes.Length; s++)
            {
                int size = tag.submeshFaceSizes[s];
                var corners = tag.submeshCorners[s];
                bool byHalves = size == 4 && s < result.subMeshCount && result.GetTopology(s) == MeshTopology.Triangles;
                for (int f = 0; f + size <= corners.Length; f += size)
                {
                    var face = new int[size];
                    Array.Copy(corners, f, face, 0, size);
                    if (face.Any(c => c < 0 || c >= topology.CornerCount)) return null;
                    if (MixesPolygons(face, topology, split)) continue;
                    int p = topology.cornerPolygon[face[0]];
                    if (!polygonFaces.TryGetValue(p, out var list)) polygonFaces[p] = list = new List<(int, long, long, long, long)>();
                    if (byHalves)
                    {
                        list.Add(keys.FileFace(s, new[] { face[0], face[1], face[2] }));
                        list.Add(keys.FileFace(s, new[] { face[0], face[2], face[3] }));
                    }
                    else list.Add(keys.FileFace(s, face));
                }
            }
            return polygonFaces;
        }

        // A face across polygons: none of them is kept (each goes in split), or the face would be there twice.
        static bool MixesPolygons(int[] face, FbxLayerChannels.Topology topology, HashSet<int> split)
        {
            int p = topology.cornerPolygon[face[0]];
            if (Array.TrueForAll(face, c => topology.cornerPolygon[c] == p)) return false;
            foreach (int c in face) split.Add(topology.cornerPolygon[c]);
            return true;
        }

        // The file's polygons Unity still shows face for face; their faces are marked used.
        static List<int> Unchanged(FbxLayerChannels.Topology topology, Dictionary<int, List<(int, long, long, long, long)>> polygonFaces,
            HashSet<int> split, Dictionary<(int, long, long, long, long), List<int>> pool, bool[] used)
        {
            var kept = new List<int>();
            for (int p = 0; p < topology.polygonSizes.Length; p++)
            {
                if (split.Contains(p)) continue;
                // A polygon Unity shows no face of (one without area) stays as the file has it.
                if (!polygonFaces.TryGetValue(p, out var faces) || AllTaken(faces, pool, used)) kept.Add(p);
            }
            return kept;
        }

        // Every face of a polygon matched to an unused face of the result (marked used), or none.
        static bool AllTaken(List<(int, long, long, long, long)> faces, Dictionary<(int, long, long, long, long), List<int>> pool, bool[] used)
        {
            var taken = new List<int>();
            foreach (var key in faces)
            {
                int at = pool.TryGetValue(key, out var list) ? list.FindIndex(i => !used[i]) : -1;
                if (at < 0) break;
                used[list[at]] = true;
                taken.Add(list[at]);
            }
            if (taken.Count == faces.Count) return true;
            foreach (int i in taken) used[i] = false;
            return false;
        }

        // The kept polygons and the changed faces as one mesh, when it puts its points where
        // Unity's mesh has them; otherwise null.
        static FbxMesh BuildKept(FbxScene scene, Reference r, Mesh result, Options options, List<FbxPolygonCopy.Piece> pieces)
        {
            FbxMesh made;
            try { made = FbxPolygonCopy.Build(scene, r.mesh.GetName(), pieces, FbxPolygonCopy.KeepMaterials, options.warnings); }
            catch (System.IO.InvalidDataException error)
            {
                options.warnings.Add($"{error.Message}; '{r.name}' is written from Unity's mesh");
                return null;
            }
            var expected = FbxMeshData.FromTriangles(SourceOf(result, r, options), r.fit, r.reverse, null);
            if (SamePoints(FbxStructureEdit.ControlPoints(made), expected.controlPoints)) return made;
            made.Destroy();
            return null;
        }

        // The result's faces no polygon of the file kept, as a temporary mesh written from Unity's
        // and added to the pieces; null when there are none.
        static FbxMesh ChangedFaces(FbxScene scene, Reference r, Mesh result, Options options,
            List<(int submesh, int[] vertices)> resultFaces, bool[] used, List<FbxPolygonCopy.Piece> pieces)
        {
            var source = SourceOf(result, r, options);
            // A file without normals has them calculated on import: the changed faces go in
            // without normals too, or the kept polygons would be given flat ones beside them.
            if (FbxLayerChannels.NormalElement(r.mesh) == null) source.normals = null;
            for (int s = 0; s < source.submeshTriangles.Length; s++)
            {
                if (source.submeshTriangles[s] == null) continue;
                var left = new List<int>();
                for (int i = 0; i < resultFaces.Count; i++)
                    if (!used[i] && resultFaces[i].submesh == s) left.AddRange(resultFaces[i].vertices);
                source.submeshTriangles[s] = left.ToArray();
            }
            if (LodSourceReductions.FullOf(result) != null && QuadsAgain(r, options)) source.PairIntoQuads();
            var changed = FbxMeshData.FromTriangles(source, r.fit, r.reverse, r.submeshMaterials);
            if (changed.polygonSizes.Length == 0) return null;
            var temporary = FbxStructureEdit.CreateMesh(scene, r.mesh.GetName() + "__changed", changed);
            pieces.Add(new FbxPolygonCopy.Piece { mesh = temporary, uvNames = changed.uvNames, weld = true });
            return temporary;
        }

        // A face's key: its submesh and, from the corner with the smallest, each corner's values
        // in winding order (position, normal, every UV set, colour), quantized finely enough that
        // only equal values meet. The import's faces read their corners' values from the tags,
        // the result's from its vertices.
        sealed class FaceKeys
        {
            readonly FbxChannelWrite.Tagged tag;
            readonly Vector3[] positions, normals;
            readonly Color[] colors;
            readonly List<Vector2>[] uvs = new List<Vector2>[8];
            readonly bool[] channels = new bool[8];
            readonly double positionQuantum;
            internal readonly bool SameChannels;

            internal FaceKeys(FbxChannelWrite.Tagged tag, Mesh result, bool withNormals = true)
            {
                this.tag = tag;
                positions = result.vertices;
                var n = result.normals;
                normals = withNormals && n != null && n.Length == positions.Length && tag.normals != null ? n : null;
                var c = result.colors;
                colors = c != null && c.Length == positions.Length && tag.colors != null ? c : null;
                bool same = (n != null && n.Length == positions.Length) == (tag.normals != null)
                    && (c != null && c.Length == positions.Length) == (tag.colors != null);
                for (int ch = 0; ch < 8; ch++)
                {
                    var list = new List<Vector2>();
                    result.GetUVs(ch, list);
                    bool has = list.Count == positions.Length && list.Count > 0;
                    if (has != (tag.uvs[ch] != null)) same = false;
                    if (has && tag.uvs[ch] != null) { uvs[ch] = list; channels[ch] = true; }
                }
                SameChannels = same;
                float extent = 0;
                foreach (var p in positions) extent = Mathf.Max(extent, Mathf.Abs(p.x), Mathf.Abs(p.y), Mathf.Abs(p.z));
                positionQuantum = Math.Max(extent * 1e-6, 1e-9);
            }

            internal (int, long, long, long, long) ResultFace(int submesh, int[] vertices)
            {
                var hashes = new long[vertices.Length];
                for (int k = 0; k < vertices.Length; k++)
                {
                    int v = vertices[k];
                    var h = new Hash();
                    h.Position(positions[v], positionQuantum);
                    if (normals != null) h.Values(normals[v].x, normals[v].y, normals[v].z);
                    for (int ch = 0; ch < 8; ch++) if (channels[ch]) h.Values(uvs[ch][v].x, uvs[ch][v].y);
                    if (colors != null) h.Values(colors[v].r, colors[v].g, colors[v].b, colors[v].a);
                    hashes[k] = h.value;
                }
                return Key(submesh, hashes);
            }

            internal (int, long, long, long, long) FileFace(int submesh, int[] corners)
            {
                var hashes = new long[corners.Length];
                for (int k = 0; k < corners.Length; k++)
                {
                    int c = corners[k];
                    var h = new Hash();
                    h.Position(new Vector3(tag.cornerPositions[c * 3], tag.cornerPositions[c * 3 + 1], tag.cornerPositions[c * 3 + 2]), positionQuantum);
                    if (normals != null) h.Values(tag.normals[c].x, tag.normals[c].y, tag.normals[c].z);
                    for (int ch = 0; ch < 8; ch++) if (channels[ch]) h.Values(tag.uvs[ch][c].x, tag.uvs[ch][c].y);
                    if (colors != null) h.Values(tag.colors[c].r, tag.colors[c].g, tag.colors[c].b, tag.colors[c].a);
                    hashes[k] = h.value;
                }
                return Key(submesh, hashes);
            }

            static (int, long, long, long, long) Key(int submesh, long[] hashes)
            {
                int first = 0;
                for (int k = 1; k < hashes.Length; k++) if (hashes[k] < hashes[first]) first = k;
                long At(int k) => k < hashes.Length ? hashes[(first + k) % hashes.Length] : 0;
                return (submesh * 8 + hashes.Length, At(0), At(1), At(2), At(3));
            }

            struct Hash
            {
                internal long value;
                void Add(long v) { unchecked { value = (value ^ v) * 1099511628211L + 14695981039346656037UL.GetHashCode(); } }
                internal void Position(Vector3 p, double quantum)
                {
                    Add((long)Math.Round(p.x / quantum)); Add((long)Math.Round(p.y / quantum)); Add((long)Math.Round(p.z / quantum));
                }
                internal void Values(params float[] values)
                {
                    foreach (float v in values) Add((long)Math.Round(v * 1e6));
                }
            }
        }

        static int UnityTriangles(Mesh mesh)
        {
            int triangles = 0;
            for (int s = 0; s < mesh.subMeshCount; s++)
            {
                var descriptor = mesh.GetSubMesh(s);
                triangles += descriptor.topology == MeshTopology.Quads ? descriptor.indexCount / 2
                    : descriptor.topology == MeshTopology.Triangles ? descriptor.indexCount / 3 : 0;
            }
            return triangles;
        }

        // Every point of each set lies within reach of a point of the other: the reach a thousandth
        // of a percent of the larger extent (an import round trip's float precision).
        internal static bool SamePoints(double[] a, double[] b) => SamePoints(a, b, null, null);

        // With uvs (2 per point), a point counts as covered only by one that also has its UV:
        // a turned object can keep its point set while its texture turns with it.
        internal static bool SamePoints(double[] a, double[] b, double[] aUv, double[] bUv)
            => SamePoints(a, b, aUv != null && bUv != null ? new[] { Channel.Of(aUv, bUv, a.Length / 3, 1e-6, 0) } : Array.Empty<Channel>());

        // Each channel (values per point, as many per point on both sides) must match too.
        static bool SamePoints(double[] a, double[] b, Channel[] channels)
        {
            if (a.Length == 0 || b.Length == 0) return a.Length == b.Length;
            var reach = new Reach { point = ReachOf(a, b, 1e-9), channels = channels };
            if (!Covered(a, b, reach)) return false;
            foreach (var channel in channels) (channel.a, channel.b) = (channel.b, channel.a);
            return Covered(b, a, reach);
        }

        sealed class Reach
        {
            public double point;
            public Channel[] channels;
        }

        // A per-point attribute both sides have (a UV set, the colours), with how far values may differ.
        sealed class Channel
        {
            public double[] a, b;
            public int stride;
            public double reach;

            public static Channel Of(double[] a, double[] b, int points, double least, double fixedReach)
                => new Channel { a = a, b = b, stride = points > 0 ? a.Length / points : 0, reach = fixedReach > 0 ? fixedReach : ReachOf(a, b, least) };
        }

        static double ReachOf(double[] a, double[] b, double least)
        {
            double extent = 0;
            foreach (double v in a) extent = Math.Max(extent, Math.Abs(v));
            foreach (double v in b) extent = Math.Max(extent, Math.Abs(v));
            return Math.Max(extent * 1e-5, least);
        }

        // Every corner of the copy has a corner of Unity's mesh at its point with its UVs (every set
        // the save writes: a baked lightmap UV too) and its colour, and the other way round. A
        // channel missing on either side is not compared; without both the points alone decide.
        static bool SameCorners(FbxMesh made, FbxMeshData expected)
        {
            var topology = new FbxLayerChannels.Topology(made);
            int corners = topology.cornerControlPoint.Length;
            var channels = new List<Channel>();
            var sets = FbxLayerChannels.UvElements(made);
            for (int set = 0; set < Math.Min(sets.Count, expected.uvs.Count); set++)
                channels.Add(Channel.Of(FbxLayerChannels.ReadUv(sets[set], topology), expected.uvs[set], corners, 1e-6, 0));
            var color = FbxLayerChannels.ColorElement(made);
            // Unity keeps a colour in 8 bits a component: a reach of more than half a step.
            if (color != null && expected.colors != null)
                channels.Add(Channel.Of(FbxLayerChannels.ReadColor(color, topology), expected.colors, corners, 0, 0.01));
            if (channels.Count == 0) return true;
            var points = CornerPoints(FbxStructureEdit.ControlPoints(made), topology.cornerControlPoint);
            return SamePoints(points, CornerPoints(expected.controlPoints, expected.polygonVertices), channels.ToArray());
        }

        static double[] CornerPoints(double[] controlPoints, int[] cornerPoint)
        {
            var points = new double[cornerPoint.Length * 3];
            for (int c = 0; c < cornerPoint.Length; c++)
                Array.Copy(controlPoints, cornerPoint[c] * 3, points, c * 3, 3);
            return points;
        }

        static bool Covered(double[] points, double[] by, Reach reach)
        {
            var cells = new Dictionary<(long, long, long), List<int>>();
            for (int i = 0; i < by.Length / 3; i++)
            {
                var cell = Cell(by, i, reach.point);
                if (!cells.TryGetValue(cell, out var list))
                {
                    list = new List<int>();
                    cells[cell] = list;
                }
                list.Add(i);
            }
            for (int i = 0; i < points.Length / 3; i++)
                if (!Near(points, i, by, cells, reach)) return false;
            return true;
        }

        static (long, long, long) Cell(double[] p, int i, double reach)
            => ((long)Math.Floor(p[i * 3] / reach), (long)Math.Floor(p[i * 3 + 1] / reach), (long)Math.Floor(p[i * 3 + 2] / reach));

        // A point of `by` within reach of point i, looked for in the cells around its own.
        static bool Near(double[] points, int i, double[] by, Dictionary<(long, long, long), List<int>> cells, Reach reach)
        {
            var (x, y, z) = Cell(points, i, reach.point);
            // Its own cell first: the point it was made from is there but for a rounding, and the other 26 are seldom asked.
            if (AnyWithin(points, i, by, (x, y, z), cells, reach)) return true;
            for (long dx = -1; dx <= 1; dx++)
                for (long dy = -1; dy <= 1; dy++)
                    for (long dz = -1; dz <= 1; dz++)
                        if ((dx != 0 || dy != 0 || dz != 0) && AnyWithin(points, i, by, (x + dx, y + dy, z + dz), cells, reach)) return true;
            return false;
        }

        static bool AnyWithin(double[] points, int i, double[] by, (long, long, long) cell, Dictionary<(long, long, long), List<int>> cells, Reach reach)
        {
            if (!cells.TryGetValue(cell, out var list)) return false;
            foreach (int j in list)
                if (Within(points, i, by, j, reach)) return true;
            return false;
        }

        static bool Within(double[] a, int i, double[] b, int j, Reach reach)
        {
            double ex = a[i * 3] - b[j * 3], ey = a[i * 3 + 1] - b[j * 3 + 1], ez = a[i * 3 + 2] - b[j * 3 + 2];
            if (ex * ex + ey * ey + ez * ez > reach.point * reach.point) return false;
            foreach (var channel in reach.channels)
            {
                double sum = 0;
                for (int k = 0; k < channel.stride; k++)
                {
                    double e = channel.a[i * channel.stride + k] - channel.b[j * channel.stride + k];
                    sum += e * e;
                }
                if (!(sum <= channel.reach * channel.reach)) return false;
            }
            return true;
        }

        // ── Materials ──

        // The node a material edit is about, and the node material slot of each submesh.
        // Keyed by the mesh's ordinal and the node's index among the mesh's nodes.
        static ((FbxStructurePlan.MaterialEdit edit, FbxNode node, int[] slots) target, (int mesh, int node) key) MaterialTarget(
            FbxSourceDocument document, Dictionary<string, FbxChannelWrite.Tagged> tagged, FbxStructurePlan.MaterialEdit edit, FbxNode keptNode)
        {
            if (!tagged.TryGetValue(edit.meshName, out var tag))
                throw new FbxStructureRefusalException($"'{edit.meshName}' is not a mesh of the FBX (or its corner tags did not survive the import)");
            if (tag.ambiguous)
                throw new FbxStructureRefusalException($"'{edit.nodeName}': several meshes of the FBX import as '{edit.meshName}'; which one it shows cannot be told");
            var mesh = document.Meshes[tag.ordinal];
            // A merge's kept object is the node the merge resolved.
            int index = keptNode != null ? NodeIndex(mesh, keptNode) : NamedNodeIndex(mesh, edit);
            if (index < 0)
                throw new FbxStructureRefusalException($"'{edit.nodeName}': which node of the instanced mesh '{edit.meshName}' it is cannot be told");
            var node = mesh.GetNode(index);
            var slots = SubmeshSlots(mesh, node, tag);
            RequireMaterials(slots, edit.materials, edit.replaced, edit.nodeName);
            return ((edit, node, slots), (tag.ordinal, index));
        }

        // Merges of differently merged instances of one model must not share a node: one kept by
        // two merges, one merge's kept node taken in by another, or a node taken in by two, would
        // lose or double geometry in the file.
        static void RequireSeparateMerges(Dictionary<(string mesh, string node), FbxNode> keptNodes,
            List<(FbxStructurePlan.Merge merge, FbxNode node)> removals)
        {
            var kept = new List<FbxNode>();
            foreach (var pair in keptNodes)
            {
                if (kept.Contains(pair.Value))
                    throw new FbxStructureRefusalException($"'{pair.Key.node}': two merges keep the same FBX node; the file can hold one of them");
                kept.Add(pair.Value);
            }
            var taken = new List<(FbxStructurePlan.Merge merge, FbxNode node)>();
            foreach (var removal in removals)
            {
                string name = removal.node.GetName();
                if (kept.Contains(removal.node))
                    throw new FbxStructureRefusalException($"'{name}' is kept by one merge and merged into '{removal.merge.kept.nodeName}' by another; the file cannot do both");
                var other = taken.Find(t => t.node == removal.node);
                if (other.node != null && other.merge != removal.merge)
                    throw new FbxStructureRefusalException($"'{name}' is merged into both '{other.merge.kept.nodeName}' and '{removal.merge.kept.nodeName}'; the file can hold its faces once");
                taken.Add(removal);
            }
        }

        // A generated LOD replaces the node of its name: a merge's kept node of that name would lose
        // the merged geometry, and a merged-away one would be removed twice.
        static void RequireMergesApartFromLods(FbxStructurePlan plan, Dictionary<(string mesh, string node), FbxNode> keptNodes,
            List<(FbxStructurePlan.Merge merge, FbxNode node)> removals)
        {
            var nodes = keptNodes.Values.Concat(removals.Select(r => r.node));
            foreach (var node in nodes)
            {
                string name = node.GetName();
                if (plan.lods.Exists(l => string.Equals(l.name, name, StringComparison.Ordinal)))
                    throw new FbxStructureRefusalException($"'{name}' is in a merge and is also the name of a LOD this save generates; save the merge first, then generate the LOD");
            }
        }

        static int NodeIndex(FbxMesh mesh, FbxNode node)
        {
            for (int i = 0; i < mesh.GetNodeCount(); i++)
                if (mesh.GetNode(i) == node) return i;
            return -1;
        }

        // The node of the edit's name among its mesh's nodes, or the mesh's only node.
        static int NamedNodeIndex(FbxMesh mesh, FbxStructurePlan.MaterialEdit edit)
        {
            // A renamed unpacked copy may carry another node's name.
            if (edit.nameOnly && mesh.GetNodeCount() > 1)
                throw new FbxStructureRefusalException($"'{edit.nodeName}' is no prefab instance of the model and '{edit.meshName}' is instanced by several nodes; which node it is cannot be told from its name");
            int index = -1, matches = 0;
            for (int i = 0; i < mesh.GetNodeCount(); i++)
            {
                if (mesh.GetNode(i).GetName() != edit.nodeName) continue;
                index = i;
                matches++;
            }
            if (matches > 1)
                throw new FbxStructureRefusalException($"'{edit.nodeName}': several nodes of that name show the instanced mesh '{edit.meshName}'; which one it is cannot be told");
            return matches == 0 && mesh.GetNodeCount() == 1 ? 0 : index;
        }

        // ── Merge ──

        // The node a renderer stands for: among its mesh's nodes the one of its node's name. Null for
        // a merged-away node the file no longer has; refused when which node it is cannot be told.
        static FbxNode MeshNodeOf(FbxSourceDocument document, Dictionary<string, FbxChannelWrite.Tagged> tagged,
            MeshMergeRecords.Part part, FbxNode except)
        {
            if (!tagged.TryGetValue(part.meshName, out var tag))
            {
                // Its mesh is not in the import: a node already gone when no node has its name; a
                // node of that name may show another mesh, so it is never taken by its name alone.
                if (!FbxStructureEdit.FindNodes(document.Scene, part.nodeName).Exists(n => n != except)) return null;
                throw new FbxStructureRefusalException(
                    $"'{part.nodeName}': its mesh '{part.meshName}' is not in the FBX's import, but a node of that name is; whether it is the merged-away node cannot be told");
            }
            if (tag.ambiguous)
                throw new FbxStructureRefusalException($"'{part.nodeName}': several meshes of the FBX import as '{part.meshName}'; which one it shows cannot be told");
            var mesh = document.Meshes[tag.ordinal];
            var named = new List<FbxNode>();
            for (int i = 0; i < mesh.GetNodeCount(); i++)
                if (mesh.GetNode(i).GetName() == part.nodeName) named.Add(mesh.GetNode(i));
            if (named.Count > 1)
                throw new FbxStructureRefusalException($"'{part.nodeName}': several nodes of that name show '{part.meshName}'; which one it is cannot be told");
            if (named.Count == 1) return named[0];
            // A merged-away node the file no longer has at all, while its mesh lives on in another
            // node: never taken for that other node.
            if (except != null && FbxStructureEdit.FindNodes(document.Scene, part.nodeName).Count == 0) return null;
            throw new FbxStructureRefusalException($"'{part.nodeName}': no node of that name shows '{part.meshName}' in the FBX");
        }

        // The nodes a merge removes, checked before the document changes: each has no children
        // (they would go with it), and no node beyond the merge's own shows the kept mesh (it
        // would take the merged geometry too). A part whose mesh the file no longer has is
        // gone already (a save wrote the merge, and an Undo brought the scene edit back).
        static List<FbxNode> MergeRemovals(FbxSourceDocument document, Dictionary<string, FbxChannelWrite.Tagged> tagged,
            FbxStructurePlan.Merge merge, FbxNode kept)
        {
            var removed = new List<FbxNode>();
            foreach (var part in merge.absorbed)
            {
                var node = MeshNodeOf(document, tagged, part, kept);
                if (node == null || removed.Contains(node)) continue;
                if (node == kept)
                    throw new FbxStructureRefusalException($"'{part.nodeName}' is the node the merge kept; the file cannot drop it");
                if (node.GetChildCount() > 0)
                    throw new FbxStructureRefusalException($"'{part.nodeName}', merged into '{merge.kept.nodeName}', has child nodes, which removing it from the file would drop");
                removed.Add(node);
            }
            var mesh = kept.GetMesh();
            for (int i = 0; i < mesh.GetNodeCount(); i++)
            {
                var node = mesh.GetNode(i);
                if (node != kept && !removed.Contains(node))
                    throw new FbxStructureRefusalException(
                        $"'{merge.kept.meshName}' is also shown by '{node.GetName()}', which the merge into '{merge.kept.nodeName}' did not take in; that node would take the merged geometry too");
            }
            return removed;
        }

        // What a slot write needs: a slot for each changed submesh and an asset to map it to.
        static void RequireMaterials(int[] slots, Material[] materials, Material[] replaced, string what)
        {
            if (materials.Length < replaced.Length)
                throw new FbxStructureRefusalException(
                    $"'{what}': the renderer has {materials.Length} material(s) where the import gives it {replaced.Length}; the FBX node's slots are not dropped by a document save");
            for (int s = 0; s < materials.Length; s++)
            {
                if (materials[s] == (s < replaced.Length ? replaced[s] : null)) continue;
                if (slots == null || s >= slots.Length || slots[s] < 0)
                    throw new FbxStructureRefusalException($"'{what}': submesh {s} has no material slot in the FBX to take '{(materials[s] != null ? materials[s].name : "None")}'");
                if (materials[s] == null)
                    throw new FbxStructureRefusalException($"'{what}': submesh {s} has no material; the FBX cannot hold an empty slot");
                if (!EditorUtility.IsPersistent(materials[s]))
                    throw new FbxStructureRefusalException($"'{what}': material '{materials[s].name}' is not an asset, so the import cannot be mapped to it");
            }
        }

        // The slots of the submeshes whose material changed take an FBX material named after
        // the Unity material (the scene's own of that name, or a new one), and the importer
        // maps that name to the asset. Other slots and other nodes are left as they are.
        static int ReplaceSlots(FbxScene scene, FbxNode node, string uvSetMesh, int[] slots, Material[] materials, Material[] replaced, Options options)
        {
            // A node without materials has no slot, and RequireMaterials refused every change that would need one: what
            // is left is a renderer with an empty slot more than the import gives it, which the file has no place for.
            if (slots == null) return 0;
            // Submeshes sharing a slot must all ask for one material, changed or not: the slot
            // can hold only one. A submesh no polygon tells about (-1) holds no slot.
            var wanted = new Dictionary<int, Material>();
            for (int s = 0; s < materials.Length && s < slots.Length; s++)
            {
                if (slots[s] < 0) continue;
                if (wanted.TryGetValue(slots[s], out var earlier) && earlier != materials[s])
                    throw new FbxStructureRefusalException($"'{node.GetName()}': submeshes sharing material slot {slots[s]} were given different materials");
                wanted[slots[s]] = materials[s];
            }
            // All slots change in one step: two submeshes exchanging materials are no duplicate.
            var bySlot = new Dictionary<int, Autodesk.Fbx.FbxSurfaceMaterial>();
            for (int s = 0; s < materials.Length && s < slots.Length; s++)
            {
                if (slots[s] < 0 || materials[s] == (s < replaced.Length ? replaced[s] : null) || bySlot.ContainsKey(slots[s])) continue;
                bySlot[slots[s]] = FbxMaterial(scene, uvSetMesh, materials[s], options);
            }
            if (bySlot.Count > 0) FbxStructureEdit.SetMaterials(node, bySlot);
            return bySlot.Count;
        }

        // The FBX material for a Unity material: the file's own of its name, or a new one
        // carrying the material's colour and main texture (the file renders textured outside
        // Unity; inside Unity the importer remap maps it to the asset).
        static Autodesk.Fbx.FbxSurfaceMaterial FbxMaterial(FbxScene scene, string uvSetMesh, Material material, Options options)
        {
            // A material the file itself imports (another of its slots' materials) is that FBX
            // material: no copy. While the importer remaps its name to another asset, every slot
            // of that name shows that asset; dropping the remap would change the slots this save
            // does not touch, so the file's own material cannot come back for one slot.
            if (!string.IsNullOrEmpty(options.sourceFbxPath)
                && string.Equals(AssetDatabase.GetAssetPath(material), options.sourceFbxPath, StringComparison.OrdinalIgnoreCase)
                && scene.GetMaterial(material.name) is Autodesk.Fbx.FbxSurfaceMaterial own)
            {
                if (options.existingRemaps.TryGetValue(material.name, out var mapped) && mapped != null && mapped != material)
                    throw new FbxStructureRefusalException(
                        $"'{material.name}' is remapped on the importer to '{mapped.name}', which every slot of that name shows; " +
                        "the file's own material cannot come back for one slot (change the remap in the importer's Materials tab)");
                return own;
            }
            string name = options.MaterialName(material);
            var existing = scene.GetMaterial(name);
            if (existing != null) return existing;
            var color = material.HasProperty("_BaseColor") ? material.GetColor("_BaseColor")
                : material.HasProperty("_Color") ? material.GetColor("_Color") : Color.white;
            var texture = MainTexture(material);
            string assetPath = texture != null ? AssetDatabase.GetAssetPath(texture) : null;
            // Only an image file can be the FBX texture's file: a texture embedded in another
            // model (a sub-asset of an .fbx) or generated in memory leaves the colour alone.
            if (string.IsNullOrEmpty(assetPath) || !(AssetImporter.GetAtPath(assetPath) is TextureImporter)) { texture = null; assetPath = null; }
            // A package's assets live elsewhere on disk (Library/PackageCache, a local package's folder).
            string file = assetPath == null ? null : PhysicalPath(assetPath);
            if (file != null && !System.IO.File.Exists(file)) { texture = null; file = null; }
            string relative = null;
            if (file != null && !string.IsNullOrEmpty(options.fbxPath))
            {
                string folder = System.IO.Path.GetDirectoryName(PhysicalPath(options.fbxPath));
                relative = System.IO.Path.GetRelativePath(folder, file).Replace('\\', '/');
            }
            // The wrapper does not expose a layer element's name; the file's own names are read from it.
            var uvSets = uvSetMesh != null ? options.uvSetNamesOf?.Invoke(uvSetMesh) : null;
            string uvSet = uvSets != null && uvSets.Count > 0 ? uvSets[0] : null;
            return FbxStructureEdit.NewMaterial(scene, name, color.r, color.g, color.b, texture != null ? MeshHygieneUtility.SanitizeName(texture.name) : null,
                file, relative, uvSet);
        }

        static string PhysicalPath(string path) => AssetFilePath.Physical(path);

        // The texture the shader declares as its main one ([MainTexture]), else the first of the
        // common base-colour names. material.mainTexture would log an error on a shader with neither.
        static Texture MainTexture(Material material)
        {
            var shader = material.shader;
            if (shader != null)
                for (int i = 0; i < shader.GetPropertyCount(); i++)
                    if (shader.GetPropertyType(i) == UnityEngine.Rendering.ShaderPropertyType.Texture
                        && (shader.GetPropertyFlags(i) & UnityEngine.Rendering.ShaderPropertyFlags.MainTexture) != 0)
                        return material.GetTexture(shader.GetPropertyNameId(i));
            foreach (string name in MainTextureNames)
                if (material.HasProperty(name)) return material.GetTexture(name);
            return null;
        }

        static readonly string[] MainTextureNames = { "_BaseMap", "_MainTex", "_BaseColorMap", "_AlbedoMap", "_Albedo" };

        static Reference Resolve(FbxSourceDocument document, Dictionary<string, FbxChannelWrite.Tagged> tagged, string name, string sourcePath = null,
            FbxNode node = null)
        {
            if (!tagged.TryGetValue(name, out var tag))
                throw new FbxStructureRefusalException($"'{name}' is not a mesh of the FBX (or its corner tags did not survive the import)");
            var mesh = document.Meshes[tag.ordinal];
            if (FbxStructureEdit.HasDeformers(mesh))
                throw new FbxStructureRefusalException($"'{name}' is skinned or has blend shapes; geometry made from it cannot be placed through its import");
            bool given = node != null;
            node ??= string.IsNullOrEmpty(sourcePath) ? FbxStructureEdit.NodeOf(mesh, name) : CollisionNode(document, mesh, sourcePath);
            node = node
                ?? throw new FbxStructureRefusalException($"'{name}' is instanced by several nodes and none is named after it");

            var (fit, reverse) = FitOf(mesh, tag, name);
            // A submesh no polygon tells about takes the first slot.
            var submeshMaterials = SubmeshSlots(mesh, node, tag)?.Select(slot => Math.Max(slot, 0)).ToArray();
            int uvSets = FbxLayerChannels.UvElements(mesh).Count;
            // A material's texture finds its UV set by name: a rebuilt mesh keeps the source's.
            var uvNames = document.UvSetNames(mesh.GetName());
            return new Reference
            {
                name = name, mesh = mesh, node = node, fit = fit, reverse = reverse, submeshMaterials = submeshMaterials,
                instanceResolved = given || !string.IsNullOrEmpty(sourcePath),
                uvSets = uvSets, uvNames = uvNames != null && uvNames.Count == uvSets ? uvNames : null,
                colors = FbxLayerChannels.ColorElement(mesh) != null,
            };
        }

        // The node of the mesh at a path of the document, as ImportedCollisionDocumentPath gave it when the collision was saved.
        // A path that no node of the import has is one in the file's own names, as sidecars of older versions hold it.
        static FbxNode CollisionNode(FbxSourceDocument document, FbxMesh mesh, string path)
        {
            var root = document.Scene.GetRootNode();
            var node = FbxNodeRename.FbxNodeAt(root, path) ?? FbxNodeRename.FbxNodeAt(root, path, fileNames: true);
            return node != null && node.GetMesh() == mesh ? node
                : throw new FbxStructureRefusalException($"collision path '{path}' has no source node in the FBX");
        }

        // Resolve the import's omitted outer wrapper once, while saving metadata.
        // Later document writes use the exact saved path; new ancestors cannot
        // masquerade as an arbitrary wrapper through a suffix match.
        internal static string ImportedCollisionDocumentPath(FbxSourceDocument document, string importedPath)
            => string.IsNullOrEmpty(importedPath) ? null : ImportedCollisionNode(document, importedPath).path;

        static (FbxNode node, string path) ImportedCollisionNode(FbxSourceDocument document, string importedPath)
        {
            var found = AtImportedPath(document, importedPath, true);
            return found.node != null ? found
                : throw new FbxStructureRefusalException($"collision import path '{importedPath}' has no source node in the FBX");
        }

        // The node at a path below the imported root, and its path in the document: the path as it is, or behind the
        // file's one top node, which Unity's import leaves out. Followed from the top a name at a time: writing out the
        // path of every node to compare it walks the siblings of each, which grows with the square of the file's objects.
        static (FbxNode node, string path) AtImportedPath(FbxSourceDocument document, string importedPath, bool meshOnly)
        {
            var root = document.Scene.GetRootNode();
            string wrappedPath = null;
            if (root.GetChildCount() == 1)
            {
                wrappedPath = CollisionHierarchyAnalyzer.PathPart(root.GetChild(0).GetName(), 0);
                if (importedPath != ".") wrappedPath += "/" + importedPath;
            }
            FbxNode At(string path)
            {
                var node = path != null ? FbxNodeRename.FbxNodeAt(root, path) : null;
                return node != null && meshOnly && node.GetMesh() == null ? null : node;
            }
            var own = At(importedPath);
            var wrapped = At(wrappedPath);
            if (own != null && wrapped != null)
                throw new FbxStructureRefusalException($"collision import path '{importedPath}' matches multiple FBX nodes");
            return own != null ? (own, importedPath) : (wrapped, wrappedPath);
        }

        /// <summary>
        /// The map from <paramref name="mesh"/>'s control points to its Unity import (the tagged
        /// one), and whether the import reversed the winding. Refused when the import is not an
        /// affine image of the control points.
        /// </summary>
        internal static (FbxSpaceFit fit, bool reverse) FitOf(FbxMesh mesh, FbxChannelWrite.Tagged tag, string name)
        {
            var topology = new FbxLayerChannels.Topology(mesh);
            int relation = FbxSpaceFit.WindingRelation(topology.polygonSizes, tag.TriangleCorners());
            // No triangle tells (all degenerate): Unity mirrors X on import and reverses the winding.
            if (relation == 0) relation = -1;
            var fit = FbxSpaceFit.FitCorners(FbxStructureEdit.ControlPoints(mesh), topology.cornerControlPoint, tag.cornerPositions, relation, out string error)
                ?? throw new FbxStructureRefusalException($"'{name}': {error}");
            return (fit, relation < 0);
        }

        // The node material slot of each Unity submesh (read from the polygons the submesh was
        // imported from); -1 where no polygon tells. Null when the node has no materials.
        static int[] SubmeshSlots(FbxMesh mesh, FbxNode node, FbxChannelWrite.Tagged tag)
        {
            if (node.GetMaterialCount() == 0) return null;
            var topology = new FbxLayerChannels.Topology(mesh);
            var polygonMaterials = FbxStructureEdit.PolygonMaterials(mesh);
            var slots = new int[Math.Max(1, tag.submeshCorners.Length)];
            for (int s = 0; s < slots.Length; s++)
            {
                var corners = s < tag.submeshCorners.Length ? tag.submeshCorners[s] : Array.Empty<int>();
                int at = Array.FindIndex(corners, c => c >= 0 && c < topology.CornerCount);
                int material = at >= 0 ? polygonMaterials[topology.cornerPolygon[corners[at]]] : -1;
                slots[s] = material >= 0 && material < node.GetMaterialCount() ? material : -1;
            }
            return slots;
        }

        // The Unity submesh each polygon was imported into; -1 for one Unity shows no face of.
        static int[] PolygonSubmeshes(FbxMesh mesh, FbxChannelWrite.Tagged tag)
        {
            var topology = new FbxLayerChannels.Topology(mesh);
            var submeshes = new int[topology.polygonSizes.Length];
            Array.Fill(submeshes, -1);
            for (int s = 0; s < tag.submeshCorners.Length; s++)
                foreach (int c in tag.submeshCorners[s])
                    if (c >= 0 && c < topology.CornerCount && submeshes[topology.cornerPolygon[c]] < 0) submeshes[topology.cornerPolygon[c]] = s;
            return submeshes;
        }

        // The mesh a sidecar collision entry was made from: the mesh of that name, else the one
        // LOD0 (or unsuffixed) mesh whose group key it is.
        static string CollisionSource(Dictionary<string, FbxChannelWrite.Tagged> tagged, string key)
        {
            if (tagged.ContainsKey(key)) return key;
            var matches = tagged.Keys.Where(n => !MeshNaming.IsCollision(n) && MeshNaming.GroupKey(n) == key && MeshNaming.LodIndex(n) <= 0).ToList();
            if (matches.Count == 1) return matches[0];
            throw new FbxStructureRefusalException(matches.Count == 0
                ? $"collision '{key}': no mesh of the FBX is named '{key}' or has it as its group key"
                : $"collision '{key}': {string.Join(", ", matches.Select(m => $"'{m}'"))} all have that group key");
        }

        static void RequireLodSibling(FbxScene scene, Reference source, string name, bool preserveHierarchy, FbxNodeRename.InSave renames)
        {
            string sourceNode = source.node.GetName();
            // A source the same write renames is grouped by its new name.
            string renamed = renames?.Names.FirstOrDefault(n => n.oldName == sourceNode).newName;
            if (renamed != null) sourceNode = renamed;
            if (!MeshNaming.TryParseLod(sourceNode, out string sourceBase, out _) || !MeshNaming.TryParseLod(name, out string newBase, out _)
                || !string.Equals(sourceBase, newBase, StringComparison.OrdinalIgnoreCase))
                throw new FbxStructureRefusalException(
                    $"'{name}' would not be grouped with '{sourceNode}': Unity groups LODs by one base name with _LOD<N> suffixes, " +
                    "and renaming the source node is the explicit hierarchy normalisation (Normalize in LOD Setup)");
            RequireSiblingRoom(scene, source, preserveHierarchy);
        }

        // A flat source's import tells the map only within its plane. Off it the fit assumes a
        // similarity, which holds when the plane maps without stretch and the geometric
        // scaling Unity bakes in is uniform; otherwise geometry leaving the plane has no
        // known place in the file.
        static void RequirePlaceable(Reference source, Mesh mesh, string name)
        {
            if (!source.fit.Flat || (source.fit.Conformal && FbxStructureEdit.UniformGeometricScaling(source.node))) return;
            foreach (var v in mesh.vertices)
                if (!source.fit.OnPlane(v.x, v.y, v.z))
                    throw new FbxStructureRefusalException(
                        $"'{name}' leaves the plane of the flat mesh '{source.name}', and its import does not tell how the file's space scales off that plane");
        }

        static void RequireSiblingRoom(FbxScene scene, Reference source, bool preserveHierarchy)
        {
            if (source.mesh.GetNodeCount() > 1 && !source.instanceResolved)
                throw new FbxStructureRefusalException(
                    $"'{source.name}' is instanced by {source.mesh.GetNodeCount()} nodes; which instance a node next to it belongs with cannot be told from the mesh");
            if (FbxStructureEdit.HasTransformAnimation(source.node))
                throw new FbxStructureRefusalException(
                    $"'{source.node.GetName()}' has an animated transform; a node next to it would not follow the animation");
            if (!preserveHierarchy && FbxStructureEdit.IsSoleTopNode(scene, source.node))
                throw new FbxStructureRefusalException(
                    $"'{source.node.GetName()}' is the FBX's only top-level node, which Unity imports as the model root; a node next to it " +
                    "would change the imported hierarchy (use Normalize in LOD Setup first)");
        }

        /// <summary>
        /// The collision node at <paramref name="importedPath"/> (below the imported root) as a
        /// reference to its own mesh, refused unless its transform can simply be reset: a
        /// child of the node Unity imports as the root (the FBX's only top-level node, unless
        /// Preserve Hierarchy is on; else the scene root), with no child nodes, no animated
        /// transform, and a mesh of its own that nothing deforms.
        /// </summary>
        static Reference RootPlacementTarget(FbxSourceDocument document, Dictionary<string, FbxChannelWrite.Tagged> tagged,
            string importedPath, bool preserveHierarchy)
        {
            var node = (string.IsNullOrEmpty(importedPath) ? null : ImportedCollisionNode(document, importedPath).node)
                ?? throw new FbxStructureRefusalException($"collision path '{importedPath}' has no mesh node in the FBX");
            string name = node.GetName();
            var mesh = node.GetMesh();
            int ordinal = document.Meshes.IndexOf(mesh);
            var tag = tagged.Values.FirstOrDefault(t => t.ordinal == ordinal);
            if (tag == null || tag.ambiguous)
                throw new FbxStructureRefusalException($"'{name}': its mesh cannot be told apart in the import (its corner tags did not survive, or another mesh imports under its name)");
            string refusal = ResetRefusal(document.Scene, node, mesh, preserveHierarchy);
            if (refusal != null) throw new FbxStructureRefusalException($"'{name}' {refusal}");
            var (fit, reverse) = FitOf(mesh, tag, name);
            return new Reference { name = name, mesh = mesh, node = node, fit = fit, reverse = reverse, instanceResolved = true };
        }

        // Why resetting the node's transform would not put its mesh at the imported root's
        // placement and nothing else, or null when it would.
        static string ResetRefusal(FbxScene scene, FbxNode node, FbxMesh mesh, bool preserveHierarchy)
        {
            if (mesh.GetNodeCount() > 1)
                return $"shares its mesh with {mesh.GetNodeCount() - 1} other node(s), which baking this node's offset into it would move";
            if (FbxStructureEdit.HasDeformers(mesh)) return "is skinned or has blend shapes";
            if (node.GetChildCount() > 0) return "has child nodes, which would move with it";
            if (FbxStructureEdit.HasTransformCurves(node)) return "has transform curves, which would put the offset back when they play";
            var root = scene.GetRootNode();
            var importedRoot = !preserveHierarchy && root.GetChildCount() == 1 ? root.GetChild(0) : root;
            return node.GetParent() == importedRoot ? null
                : $"sits under '{node.GetParent()?.GetName()}', not directly under the model root; only a direct child takes the root's placement by resetting its transform";
        }

        // Removes the siblings a new node replaces (same name, same parent); a node with children
        // is not ours to drop, and a same-named node elsewhere in the file is another branch's.
        static int RemoveNamed(FbxNode parent, string name)
        {
            var nodes = FbxStructureEdit.ChildrenNamed(parent, name);
            foreach (var node in nodes)
            {
                if (node.GetChildCount() > 0)
                    throw new FbxStructureRefusalException($"'{name}' already exists with child nodes; replacing it would drop them");
                FbxStructureEdit.RemoveSubtree(node);
            }
            return nodes.Count;
        }

        // Positions, normals and faces: triangles and quads (Keep Quads imports) both go in as
        // polygons of their own size.
        static FbxMeshData.Source ShapeOf(Mesh mesh)
        {
            var source = new FbxMeshData.Source
            {
                positions = Flatten(mesh.vertices),
                submeshTriangles = new int[mesh.subMeshCount][],
                submeshFaceSizes = new int[mesh.subMeshCount],
            };
            for (int s = 0; s < mesh.subMeshCount; s++)
            {
                var topology = mesh.GetTopology(s);
                source.submeshTriangles[s] = MeshFaces.Is(topology) ? mesh.GetIndices(s) : null;
                source.submeshFaceSizes[s] = topology == MeshTopology.Quads ? 4 : 3;
            }
            var normals = mesh.normals;
            if (normals.Length == mesh.vertexCount) source.normals = Flatten(normals);
            return source;
        }

        // Whether a mesh LOD Gen made from this one goes into the file as quads: the reducer works on triangles, and the
        // file's author works on quads that the import keeps. A model imported as triangles gets back the triangles
        // that were looked at, never a quad for the import to cut along the other diagonal.
        static bool QuadsAgain(Reference source, Options options) => options.keepsQuads && FbxPolygonChecks.LargePolygons(source.mesh).quads > 0;

        static FbxMeshData.Source SourceOf(Mesh mesh, Reference reference, Options options)
        {
            var source = ShapeOf(mesh);
            // Unity reads a tangent frame from the file only when the importer imports tangents.
            var tangents = options.writeTangents ? mesh.tangents : null;
            if (tangents != null && tangents.Length == mesh.vertexCount)
            {
                source.tangents = new float[tangents.Length * 4];
                for (int v = 0; v < tangents.Length; v++)
                {
                    source.tangents[v * 4] = tangents[v].x; source.tangents[v * 4 + 1] = tangents[v].y;
                    source.tangents[v * 4 + 2] = tangents[v].z; source.tangents[v * 4 + 3] = tangents[v].w;
                }
            }

            // The UV sets the source FBX mesh has, and the ones MeshLab's work added (a repacked
            // UV1 the file never had). A channel Unity generates on import (lightmap UVs) is
            // not editable and stays out of the file, unless UV1 is being baked.
            if (reference.uvNames != null) source.uvNames.AddRange(reference.uvNames);
            var list = new List<Vector2>();
            int required = Math.Max(reference.uvSets, options.requiredUvSets);
            int sets = Math.Max(required, options.editableUvSets);
            for (int set = 0; set < sets; set++)
            {
                int channel = FbxChannelWrite.FbxUvSet(set, options.swapUv);
                mesh.GetUVs(channel, list);
                if (list.Count != mesh.vertexCount)
                {
                    // Sets go in order: a later one past this gap would be renumbered.
                    for (int later = set + 1; later < sets; later++)
                    {
                        mesh.GetUVs(FbxChannelWrite.FbxUvSet(later, options.swapUv), list);
                        if (list.Count == mesh.vertexCount)
                            throw new FbxStructureRefusalException(
                                $"'{mesh.name}' has no UV{channel} but has UV{FbxChannelWrite.FbxUvSet(later, options.swapUv)}; written whole it would renumber its UV sets");
                    }
                    // A baked UV1 switches 'Generate Lightmap UVs' off for the whole model: a mesh
                    // written without one would lose its lightmap UVs on reimport.
                    if (set < options.requiredUvSets)
                        throw new FbxStructureRefusalException(
                            $"'{mesh.name}' has no UV{channel}, and writing UV1 switches 'Generate Lightmap UVs' off for the whole model");
                    if (set < required)
                        UvtLog.Warn($"[FBX Export] '{mesh.name}' has no UV{channel}; it gets {set} of the {required} UV set(s) of '{reference.name}'.");
                    break;
                }
                var uv = new float[list.Count * 2];
                for (int v = 0; v < list.Count; v++) { uv[v * 2] = list[v].x; uv[v * 2 + 1] = list[v].y; }
                source.uvs.Add(uv);
                options.uv1Written |= channel == 1 && !options.uv1Regenerated;
            }
            var colors = mesh.colors;
            if ((reference.colors || options.writeColors) && colors.Length == mesh.vertexCount)
            {
                source.colors = new float[colors.Length * 4];
                for (int v = 0; v < colors.Length; v++)
                {
                    source.colors[v * 4] = colors[v].r; source.colors[v * 4 + 1] = colors[v].g;
                    source.colors[v * 4 + 2] = colors[v].b; source.colors[v * 4 + 3] = colors[v].a;
                }
            }
            return source;
        }

        static float[] Flatten(Vector3[] vectors)
        {
            var result = new float[vectors.Length * 3];
            for (int i = 0; i < vectors.Length; i++) { result[i * 3] = vectors[i].x; result[i * 3 + 1] = vectors[i].y; result[i * 3 + 2] = vectors[i].z; }
            return result;
        }

        // ── Collision ──

        // The node layout FbxExport.InjectCollisionMeshes has always written: one `{key}_COL`
        // mesh node for a single simplified collider, else a `{key}_COL` container of hulls.
        static bool IsSingle((string key, List<Mesh> meshes, bool convex) collision) => !collision.convex && collision.meshes.Count == 1;

        static string HullName(string key, int hull) => $"{key}_COL_Hull{hull}";

        static List<FbxNode> ObsoleteCollisionNodes(FbxScene scene, FbxStructurePlan plan)
        {
            var keys = ReplacedCollisionKeys(plan);
            var nodes = new List<FbxNode>();
            CollectObsoleteCollisionNodes(scene.GetRootNode(), keys, nodes);
            return nodes;
        }

        static HashSet<string> ReplacedCollisionKeys(FbxStructurePlan plan)
        {
            var active = new HashSet<string>(plan.collisions.Select(c => c.key), StringComparer.Ordinal);
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (string removed in plan.removedCollisionKeys)
                if (!string.IsNullOrEmpty(removed) && !active.Contains(removed)) keys.Add(removed);
            foreach (string key in active)
                if (plan.collisionSources.TryGetValue(key, out var entry) && entry.replacedMeshGroupKeys != null)
                    foreach (string oldKey in entry.replacedMeshGroupKeys)
                        if (!string.IsNullOrEmpty(oldKey) && !active.Contains(oldKey)) keys.Add(oldKey);
            return keys;
        }

        static void CollectObsoleteCollisionNodes(FbxNode node, HashSet<string> keys, List<FbxNode> output)
        {
            foreach (string key in keys)
            {
                if (!MeshNaming.IsCollisionOf(node.GetName(), key)) continue;
                RequireOwnedCollisionSubtree(node, key);
                output.Add(node);
                return;
            }
            for (int i = 0; i < node.GetChildCount(); i++)
                CollectObsoleteCollisionNodes(node.GetChild(i), keys, output);
        }

        // The nodes of the collision meshes made by hand the plan takes out of the file.
        static List<FbxNode> HandMadeCollisionNodes(FbxSourceDocument document, FbxStructurePlan plan)
        {
            var nodes = new List<FbxNode>();
            foreach (string path in plan.removedHandMade)
            {
                var node = NodeAtImportedPath(document, path);
                string name = CollisionHierarchyAnalyzer.NodeName(path);
                if (node == null)
                {
                    UvtLog.Warn($"[FBX Export] '{name}', the collision mesh made by hand, is not in the file at its place in the import; it was not removed.");
                    continue;
                }
                if (!MeshNaming.IsCollision(node.GetName()))
                    throw new FbxStructureRefusalException($"'{node.GetName()}' is no collision node; it cannot be removed as a collision mesh made by hand");
                // One that has the name of a collision the plan holds is that collision's node: the write replaces
                // it, or it already is what the plan asks for and stays.
                if (plan.collisions.Any(collision => MeshNaming.IsCollisionOf(node.GetName(), collision.key))) continue;
                RequireCollisionSubtree(node, node.GetName());
                nodes.Add(node);
            }
            return nodes;
        }

        // The node at a path below the imported root: the file's own path, or the one behind the wrapper node
        // Unity's import leaves out (as ImportedCollisionDocumentPath reads a source's), whatever the node holds.
        static FbxNode NodeAtImportedPath(FbxSourceDocument document, string importedPath)
            => string.IsNullOrEmpty(importedPath) || importedPath == "." ? null : AtImportedPath(document, importedPath, false).node;

        // Whether a node is one of the nodes, or stands under one.
        static bool Under(FbxNode node, List<FbxNode> nodes)
        {
            for (var at = node; at != null; at = at.GetParent())
                if (nodes.Contains(at)) return true;
            return false;
        }

        // A collision mesh made by hand leaves with everything under it: what stands there must be collision too.
        static void RequireCollisionSubtree(FbxNode node, string name)
        {
            for (int i = 0; i < node.GetChildCount(); i++)
            {
                var child = node.GetChild(i);
                if (!MeshNaming.IsCollision(child.GetName()))
                    throw new FbxStructureRefusalException($"'{name}', the collision mesh made by hand, holds '{child.GetName()}', which is no collision node; it cannot be removed safely");
                RequireCollisionSubtree(child, name);
            }
        }

        static void RequireOwnedCollisionSubtree(FbxNode node, string key)
        {
            for (int i = 0; i < node.GetChildCount(); i++)
            {
                var child = node.GetChild(i);
                if (!MeshNaming.IsCollisionOf(child.GetName(), key))
                    throw new FbxStructureRefusalException($"'{node.GetName()}' contains unrelated child '{child.GetName()}'; superseded collision cannot be removed safely");
                RequireOwnedCollisionSubtree(child, key);
            }
        }

        static int WriteCollision(FbxScene scene, Reference r, (string key, List<Mesh> meshes, bool convex) collision, List<string> log)
        {
            string name = collision.key + "_COL";
            var replaced = FbxStructureEdit.ChildrenNamed(r.node.GetParent(), name);
            int removed = replaced.Count;
            foreach (var old in replaced) FbxStructureEdit.RemoveSubtree(old);
            // Colliders never render: positions, triangles and normals only, no material
            // (TS_UnityExport_SDK PIPELINE_RULES: no UV, no vertex colour, no material on _COL).

            if (IsSingle(collision))
            {
                var node = FbxStructureEdit.AddSibling(r.node, name, true);
                node.SetNodeAttribute(FbxStructureEdit.CreateMesh(scene, name, CollisionData(collision.meshes[0], r)));
            }
            else
            {
                var container = FbxStructureEdit.AddSibling(r.node, name, false);
                for (int i = 0; i < collision.meshes.Count; i++)
                {
                    var hull = FbxStructureEdit.AddChild(container, HullName(collision.key, i), r.node);
                    if (!FbxStructureEdit.SamePlacement(r.node, hull, true))
                        throw new FbxStructureRefusalException($"'{HullName(collision.key, i)}' does not land where '{r.node.GetName()}' is");
                    hull.SetNodeAttribute(FbxStructureEdit.CreateMesh(scene, HullName(collision.key, i), CollisionData(collision.meshes[i], r)));
                }
            }
            log.Add($"'{name}': {collision.meshes.Count} collision mesh(es) next to '{r.node.GetName()}'{(removed > 0 ? " (replacing the node of that name)" : "")}");
            return 1;
        }

        // Positions, faces and normals only.
        static FbxMeshData CollisionData(Mesh mesh, Reference r) => FbxMeshData.FromTriangles(ShapeOf(mesh), r.fit, r.reverse, null);

        // The file already holds this collision: same node layout, same triangles on the same
        // points (within the precision an import round trip leaves).
        static bool CollisionUnchanged((string key, List<Mesh> meshes, bool convex) collision, Dictionary<string, FbxChannelWrite.Tagged> tagged)
        {
            bool single = IsSingle(collision);
            if (single == tagged.ContainsKey(HullName(collision.key, 0))) return false;
            if (!single && (tagged.ContainsKey(collision.key + "_COL") || tagged.ContainsKey(HullName(collision.key, collision.meshes.Count)))) return false;
            for (int i = 0; i < collision.meshes.Count; i++)
            {
                string name = single ? collision.key + "_COL" : HullName(collision.key, i);
                if (!tagged.TryGetValue(name, out var tag) || !SameGeometry(tag, collision.meshes[i])) return false;
                // UVs or colours on the stored collider: rewritten without them.
                if (tag.uvs.Any(uv => uv != null) || tag.colors != null) return false;
            }
            return true;
        }

        // Same triangles on the same points, same winding (within the precision an import
        // round trip leaves): the imported corners snap to the stored vertices, then both
        // triangle lists compare as multisets of point loops.
        static bool SameGeometry(FbxChannelWrite.Tagged tag, Mesh mesh)
        {
            var triangles = mesh.triangles;
            var importedCorners = tag.TriangleCorners();
            if (importedCorners.Length != triangles.Length) return false;

            var stored = mesh.vertices;
            var pointOf = new int[stored.Length];
            var firstAt = new Dictionary<Vector3, int>(ExactVector3Comparer.Instance);
            for (int v = 0; v < stored.Length; v++)
            {
                if (!firstAt.TryGetValue(stored[v], out int point)) firstAt[stored[v]] = point = v;
                pointOf[v] = point;
            }
            float scale = 0;
            foreach (var p in stored) scale = Mathf.Max(scale, Mathf.Abs(p.x), Mathf.Abs(p.y), Mathf.Abs(p.z));
            var grid = new PointGrid(stored, 1e-5f * Mathf.Max(scale, 1e-3f));

            var counts = new Dictionary<(int, int, int), int>();
            for (int t = 0; t + 2 < triangles.Length; t += 3)
            {
                var key = Loop(pointOf[triangles[t]], pointOf[triangles[t + 1]], pointOf[triangles[t + 2]]);
                counts.TryGetValue(key, out int n);
                counts[key] = n + 1;
            }
            var snapped = new int[3];
            for (int t = 0; t + 2 < importedCorners.Length; t += 3)
            {
                for (int k = 0; k < 3; k++)
                {
                    int c = importedCorners[t + k];
                    if (c < 0 || c * 3 + 2 >= tag.cornerPositions.Length) return false;
                    int v = grid.Nearest(new Vector3(tag.cornerPositions[c * 3], tag.cornerPositions[c * 3 + 1], tag.cornerPositions[c * 3 + 2]));
                    if (v < 0) return false;
                    snapped[k] = pointOf[v];
                }
                var key = Loop(snapped[0], snapped[1], snapped[2]);
                if (!counts.TryGetValue(key, out int n) || n == 0) return false;
                counts[key] = n - 1;
            }
            return true;
        }

        // A triangle as a loop of points, started at its smallest: any starting corner, same winding.
        static (int, int, int) Loop(int a, int b, int c)
        {
            if (a <= b && a <= c) return (a, b, c);
            return b <= c ? (b, c, a) : (c, a, b);
        }

        // Vertices bucketed in tolerance-sized cells, for nearest-within-tolerance lookups.
        sealed class PointGrid
        {
            readonly Vector3[] points;
            readonly float tolerance;
            readonly Dictionary<(long, long, long), List<int>> cells = new Dictionary<(long, long, long), List<int>>();

            public PointGrid(Vector3[] points, float tolerance)
            {
                this.points = points;
                this.tolerance = tolerance;
                for (int i = 0; i < points.Length; i++)
                {
                    var cell = Cell(points[i]);
                    if (!cells.TryGetValue(cell, out var list)) cells[cell] = list = new List<int>(1);
                    list.Add(i);
                }
            }

            (long, long, long) Cell(Vector3 p) => ((long)Math.Floor(p.x / tolerance), (long)Math.Floor(p.y / tolerance), (long)Math.Floor(p.z / tolerance));

            /// <summary>The closest point within tolerance of <paramref name="p"/>, or -1.</summary>
            public int Nearest(Vector3 p)
            {
                var (cx, cy, cz) = Cell(p);
                int best = -1;
                float bestDistance = tolerance * tolerance;
                for (long dx = -1; dx <= 1; dx++)
                    for (long dy = -1; dy <= 1; dy++)
                        for (long dz = -1; dz <= 1; dz++)
                            if (cells.TryGetValue((cx + dx, cy + dy, cz + dz), out var list))
                                best = Closest(list, p, best, ref bestDistance);
                return best;
            }

            int Closest(List<int> candidates, Vector3 p, int best, ref float bestDistance)
            {
                foreach (int i in candidates)
                {
                    float d = (points[i] - p).sqrMagnitude;
                    if (d <= bestDistance) { bestDistance = d; best = i; }
                }
                return best;
            }
        }
    }
}
#endif
