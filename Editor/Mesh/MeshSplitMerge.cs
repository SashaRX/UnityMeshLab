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
    /// their stored width), keep the renderer settings, layer, tag and static flags, record Undo for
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
                    if (parts > 1) report.split.Add(new SplitCandidate { entry = e, parts = PartNames(ctx, e, mesh, mats) });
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

        // The meshes made for a split or a merge until they are put on the model; what is left of them goes with the scope: a
        // run stopped before that leaves nothing behind.
        sealed class BuiltMeshes : System.IDisposable
        {
            readonly HashSet<Mesh> meshes = new HashSet<Mesh>();

            public Mesh Add(Mesh mesh)
            {
                // Nothing in the scene holds it between two frames: without this Unity unloads it with the unused assets.
                mesh.hideFlags = HideFlags.HideAndDontSave;
                meshes.Add(mesh);
                return mesh;
            }

            /// <summary>The mesh is the scene's from here on.</summary>
            public Mesh Take(Mesh mesh)
            {
                meshes.Remove(mesh);
                mesh.hideFlags = HideFlags.None;
                return mesh;
            }

            public void Dispose()
            {
                foreach (var mesh in meshes) if (mesh != null) Object.DestroyImmediate(mesh);
                meshes.Clear();
            }
        }

        // The mesh an entry had when a part was built of it, to tell at the end whether it is still that one.
        readonly struct Input
        {
            public readonly MeshEntry entry;
            readonly Mesh mesh, shown;
            readonly int changes;

            public Input(MeshEntry entry, Mesh mesh)
            {
                shown = entry.meshFilter ? entry.meshFilter.sharedMesh : null;
                this.entry = entry;
                this.mesh = mesh;
                changes = EditorUtility.GetDirtyCount(mesh);
            }

            public bool Stands => entry.renderer != null && mesh != null && (entry.originalMesh ?? entry.fbxMesh) == mesh
                && EditorUtility.GetDirtyCount(mesh) == changes && PreviewMeshSwaps.StillShows(entry, shown);
        }

        const string ReadAgain = "the model was read again while it ran, so nothing was changed. Run it again.";

        /// <summary>
        /// Replaces every included candidate by one child per part under one material, named
        /// <c>{base}_{material}{lodSuffix}</c> (<see cref="PartName"/>; the LOD suffix stays last so the
        /// group key still pairs them), with the source renderer's settings and the source's layer, tag and static
        /// flags, slotted into the LODGroup where the source was. A source that is the model's own object
        /// (the LODGroup's, or in a model without one the mesh shown alone or the shown root) stays as the
        /// container of its parts and the context shows it again, so the parts stay the model the tab
        /// works on.
        /// Returns how many were split.
        /// </summary>
        public static int SplitByMaterial(UvToolContext ctx, IEnumerable<SplitCandidate> candidates, string undoLabel)
        {
            int split = 0;
            UiJob.RunToEnd(SplitSteps(ctx, candidates, undoLabel, null, count => split = count));
            return split;
        }

        // The names of the objects the split makes, one per material; a part without faces makes none.
        static List<string> PartNames(UvToolContext ctx, MeshEntry entry, Mesh mesh, Material[] materials)
            => SubmeshTopology.MaterialParts(mesh, materials).Where(piece => !NoFaces(mesh, piece))
                .Select(piece => PartName(ctx, entry, piece[0], SlotOf(materials, piece[0]))).ToList();

        static bool NoFaces(Mesh mesh, List<int> submeshes) => submeshes.TrueForAll(s => MeshFaces.TriangleCount(mesh, s) == 0);

        static Material SlotOf(Material[] materials, int submesh) => submesh < materials.Length ? materials[submesh] : null;

        // A mesh taken apart: a mesh per part under one material with faces.
        sealed class BuiltSplit
        {
            public Input Source { get; }
            public string Name { get; }
            public int SubMeshCount { get; }
            public List<(Mesh mesh, List<int> submeshes)> Parts { get; } = new List<(Mesh, List<int>)>();
            /// <summary>What each part holds, for its record: read in the steps, where the meshes are made.</summary>
            public Dictionary<Mesh, string> Contents { get; } = new Dictionary<Mesh, string>();

            public BuiltSplit(MeshEntry entry, Mesh mesh)
            {
                Source = new Input(entry, mesh);
                Name = entry.renderer.name;
                SubMeshCount = mesh.subMeshCount;
            }

            /// <summary>Whether each part is still of one material: its quads and its triangles are two submeshes and take two slots.</summary>
            public bool KeepsParts(Material[] materials)
                => Parts.TrueForAll(part => part.submeshes.TrueForAll(s => SlotOf(materials, s) == SlotOf(materials, part.submeshes[0])));
        }

        /// <summary>
        /// <see cref="SplitByMaterial"/> in steps for a job: the meshes of the parts are made a part a step, with nothing of the
        /// scene changed, and the last step puts them all in place in one Undo step and gives <paramref name="done"/> how many
        /// were split. Disposed before, it leaves the scene as it was. <paramref name="stands"/>, when given, is asked before
        /// that step: false, and nothing is changed.
        /// </summary>
        public static IEnumerator<float> SplitSteps(UvToolContext ctx, IEnumerable<SplitCandidate> candidates, string undoLabel,
            System.Func<bool> stands, System.Action<int> done)
        {
            var taken = candidates.Where(c => c != null && c.include && c.entry != null).Select(c => c.entry).ToList();
            var splits = new List<BuiltSplit>();
            using var built = new BuiltMeshes();
            RestorePreviews();
            for (int i = 0; i < taken.Count; i++)
            {
                yield return i / (taken.Count + 1f);
                var e = taken[i];
                var mesh = e.originalMesh ?? e.fbxMesh;
                if (mesh == null || e.renderer == null || e.meshFilter == null) continue;
                // A preview turned on since the last step holds the slots with its own materials.
                var pieces = SubmeshTopology.MaterialParts(mesh, PreviewMaterials.Original(e.renderer, forAssetWrite: true));
                if (pieces.Count <= 1) continue;
                var split = new BuiltSplit(e, mesh);
                UiJob.Doing(split.Name);
                // A mesh imported without Read/Write is read through a copy; the importer is not touched.
                var readable = MeshAccess.Readable(mesh, out bool isCopy);
                using var copy = new ReadableCopies(isCopy ? readable : null);
                bool keepsContent = MeshSplitRecords.KeepsContent(e);
                var vertices = new SourceVertices(readable);
                yield return i / (taken.Count + 1f);
                // The faces are read a part a step, and a mesh changed since its vertices were read has none that fit them.
                for (int p = 0; p < pieces.Count && split.Source.Stands; p++)
                {
                    if (NoFaces(readable, pieces[p])) continue;
                    var part = built.Add(vertices.Extract(readable, pieces[p]));
                    split.Parts.Add((part, pieces[p]));
                    if (keepsContent) split.Contents[part] = MeshMergeRecords.Content(part);
                    yield return (i + (p + 1f) / pieces.Count) / (taken.Count + 1f);
                }
                if (split.Source.Stands) splits.Add(split);
                else WarnChanged(split);
            }
            yield return taken.Count / (taken.Count + 1f);
            UiJob.Doing("the parts put in place");
            if (stands != null && !stands())
            {
                UvtLog.Warn("[Split] " + ReadAgain);
                yield break;
            }
            // A preview turned on meanwhile holds the slots with its own materials.
            RestorePreviews();
            int count = 0;
            MeshHygieneUtility.AsOneUndoStep(undoLabel, () => count = PutSplits(ctx, splits, built, undoLabel));
            done(count);
        }

        static void WarnChanged(BuiltSplit split)
            => UvtLog.Warn($"[Split] '{split.Name}' was changed while the split ran and stays as it is. Run it again.");

        static int PutSplits(UvToolContext ctx, List<BuiltSplit> splits, BuiltMeshes built, string undoLabel)
        {
            int split = 0;
            GameObject shownContainer = null;
            foreach (var one in splits)
            {
                if (!one.Source.Stands || !one.KeepsParts(one.Source.entry.renderer.sharedMaterials))
                {
                    WarnChanged(one);
                    continue;
                }
                if (one.Parts.Count == 0)
                {
                    UvtLog.Warn($"Split '{one.Name}': every submesh is empty; nothing to split, the object stays.");
                    continue;
                }
                var container = PutSplit(ctx, one, built, undoLabel);
                if (container != null) shownContainer = container;
                split++;
            }
            UvtLog.Info($"Split {split} multi-material mesh(es).");
            if (split > 0 && shownContainer != null && ctx.LodGroup == null) ctx.RefreshStandaloneHierarchy(shownContainer);
            else if (split > 0) ctx.RefreshShown();
            return split;
        }

        /// <summary>
        /// The name of the part of <paramref name="entry"/> that holds the submesh <paramref name="submesh"/> with
        /// <paramref name="material"/>: <c>{base}_{material}{lodSuffix}</c>. The LODGroup's own object is named for the whole
        /// model; its parts are objects of its level and take the level's suffix.
        /// </summary>
        internal static string PartName(UvToolContext ctx, MeshEntry entry, int submesh, Material material)
        {
            var source = entry.renderer;
            string part = $"{MeshNaming.SplitLodSuffix(source.name, out string lodSuffix)}_{(material != null ? material.name : $"mat{submesh}")}";
            bool wholeModel = lodSuffix.Length == 0 && ctx.LodGroup != null && ctx.LodGroup.transform == source.transform;
            return wholeModel ? MeshNaming.LodName(part, entry.lodIndex) : part + lodSuffix;
        }

        // The parts in the place of the source; the object that stays to hold them, null when they stand beside it.
        static GameObject PutSplit(UvToolContext ctx, BuiltSplit split, BuiltMeshes built, string undoLabel)
        {
            var e = split.Source.entry;
            var mats = e.renderer.sharedMaterials;
            if (mats.Length != split.SubMeshCount)
                UvtLog.Warn($"Split '{split.Name}': material count ({mats.Length}) != submesh count ({split.SubMeshCount}) — " +
                            (mats.Length < split.SubMeshCount ? "some submeshes will have no material." : "extra material slots will be dropped."));
            var source = e.renderer.transform;
            var staticFlags = GameObjectUtility.GetStaticEditorFlags(e.renderer.gameObject);
            var container = PartsContainer(ctx, source);
            var created = new List<Renderer>();
            var parts = new List<(Mesh mesh, List<int> submeshes, Material material)>();
            foreach (var (partMesh, submeshes) in split.Parts)
            {
                int s = submeshes[0];
                var material = SlotOf(mats, s);
                string childName = PartName(ctx, e, s, material);
                if (s < mats.Length && material == null)
                    UvtLog.Warn($"Split '{split.Name}': material slot [{s}] is null — child '{childName}' will have no material.");
                var mesh = built.Take(partMesh);
                mesh.name = childName;
                Undo.RegisterCreatedObjectUndo(mesh, undoLabel);

                var go = new GameObject(childName);
                Undo.RegisterCreatedObjectUndo(go, undoLabel);
                PlacePart(go.transform, source, container);
                GameObjectUtility.SetStaticEditorFlags(go, staticFlags);
                go.layer = source.gameObject.layer;
                // An object that stays keeps its tag for itself: a search by tag finds one object.
                if (container == null) go.tag = source.gameObject.tag;
                go.AddComponent<MeshFilter>().sharedMesh = mesh;
                var mr = go.AddComponent<MeshRenderer>();
                mr.sharedMaterials = Enumerable.Repeat(material, submeshes.Count).ToArray();
                RendererSettings.Copy(e.renderer, mr, includeMaterials: false);
                created.Add(mr);
                parts.Add((mesh, submeshes, material));
            }
            // Read before the source goes: the node of its FBX that the save takes apart.
            foreach (var record in MeshSplitRecords.ForSplit(e, parts, container != null, split.Contents)) MeshSplitRecords.Add(record);
            ReplaceInLodGroup(ctx.LodGroup, e.renderer, created, undoLabel);
            UvtLog.Info($"Split {split.Name}: {split.Parts.Count} materials → {created.Count} objects");
            if (container == null)
            {
                RemoveSource(e.renderer.gameObject);
                return null;
            }
            RemoveRendering(source.gameObject);
            return source.gameObject;
        }

        /// <summary>
        /// Merges every included group into its first renderer: the other renderers'
        /// geometry is brought into the first one's local space with every attribute,
        /// the first object keeps its components, references and static flags and is
        /// renamed <c>{base}_LOD{n}</c> (<see cref="MergedNames"/>: the LODGroup's own object and one in a
        /// model without a LODGroup keep their name), the others leave the LODGroup and are
        /// destroyed. An object that has another material by now than the group's is left out, with a
        /// warning.
        /// When the objects are nodes of the first one's FBX, the merge is a scene edit of the
        /// first node's mesh with a <see cref="MeshMergeRecords"/> entry: Overwrite FBX writes
        /// the merged geometry into that node and removes the other nodes from the file.
        /// Returns how many groups were merged.
        /// </summary>
        public static int MergeSameMaterial(UvToolContext ctx, IEnumerable<MergeGroup> groups, string undoLabel)
        {
            int merged = 0;
            UiJob.RunToEnd(MergeSteps(ctx, groups, undoLabel, null, count => merged = count));
            return merged;
        }

        // A group's merged mesh, with what it was made of.
        sealed class BuiltMerge
        {
            public MergeGroup Group { get; }
            public string Name { get; }
            public MeshEntry First => Group.entries[0];
            public List<(Input input, Matrix4x4 toFirst)> Parts { get; } = new List<(Input, Matrix4x4)>();
            public Mesh Mesh { get; set; }
            /// <summary>What the FBX save needs, read while the merged objects are all there; null when the merge is no file's.</summary>
            public MeshMergeRecords.Record Record { get; set; }

            public BuiltMerge(MergeGroup group)
            {
                Group = group;
                Name = $"'{group.material.name}' in LOD{group.lodIndex}";
            }

            /// <summary>Whether every object is still where it was, with the mesh and the material it had.</summary>
            public bool Stands
            {
                get
                {
                    if (First.renderer == null || First.meshFilter == null) return false;
                    var worldToFirst = First.renderer.transform.worldToLocalMatrix;
                    return Parts.TrueForAll(part => part.input.Stands && HasOnly(part.input.entry, Group.material)
                        && part.toFirst.Equals(worldToFirst * part.input.entry.renderer.transform.localToWorldMatrix));
                }
            }
        }

        // A preview turned on while a merge makes its meshes holds the slots with a material of its own.
        static bool HasOnly(MeshEntry entry, Material material)
        {
            var mesh = entry.originalMesh ?? entry.fbxMesh;
            var materials = PreviewMaterials.Original(entry.renderer, forAssetWrite: true);
            return mesh != null && materials.Length == mesh.subMeshCount && System.Array.TrueForAll(materials, own => own == material);
        }

        /// <summary>
        /// <see cref="MergeSameMaterial"/> in steps for a job: a group's merged mesh a step, with nothing of the scene changed,
        /// and the last step puts them all in place, as in <see cref="SplitSteps"/>.
        /// </summary>
        public static IEnumerator<float> MergeSteps(UvToolContext ctx, IEnumerable<MergeGroup> groups, string undoLabel,
            System.Func<bool> stands, System.Action<int> done)
        {
            var taken = groups.Where(g => g != null && g.include && g.material != null).ToList();
            var merges = new List<BuiltMerge>();
            using var built = new BuiltMeshes();
            RestorePreviews();
            for (int i = 0; i < taken.Count; i++)
            {
                yield return i / (taken.Count + 1f);
                if (taken[i].material == null) continue;
                UiJob.Doing(taken[i].material.name);
                var merge = BuildMerge(taken[i], built);
                if (merge != null) merges.Add(merge);
            }
            yield return taken.Count / (taken.Count + 1f);
            UiJob.Doing("the merged meshes put in place");
            if (stands != null && !stands())
            {
                UvtLog.Warn("[Merge] " + ReadAgain);
                yield break;
            }
            // A preview turned on meanwhile holds the slots with its own materials.
            RestorePreviews();
            int count = 0;
            MeshHygieneUtility.AsOneUndoStep(undoLabel, () => count = PutMerges(ctx, merges, built, undoLabel));
            done(count);
        }

        // Null when there are no two objects of the group to merge.
        static BuiltMerge BuildMerge(MergeGroup offered, BuiltMeshes built)
        {
            var merge = new BuiltMerge(WithItsMaterial(offered));
            var entries = merge.Group.entries;
            if (entries.Count < 2) return null;
            var first = merge.First;
            if (first?.renderer == null || first.meshFilter == null || (first.originalMesh ?? first.fbxMesh) == null) return null;

            var meshes = new List<(Mesh mesh, Matrix4x4 toFirst)>();
            using var copies = new ReadableCopies(null);
            var worldToFirst = first.renderer.transform.worldToLocalMatrix;
            foreach (var e in entries)
            {
                var mesh = e?.originalMesh ?? e?.fbxMesh;
                if (mesh == null || e.renderer == null) continue;
                var toFirst = worldToFirst * e.renderer.transform.localToWorldMatrix;
                merge.Parts.Add((new Input(e, mesh), toFirst));
                // A mesh imported without Read/Write is read through a copy; the importer is not touched.
                var readable = MeshAccess.Readable(mesh, out bool isCopy);
                if (isCopy) copies.Add(readable);
                meshes.Add((readable, toFirst));
            }
            if (meshes.Count < 2) return null;
            merge.Mesh = built.Add(Combine(meshes, first.renderer.name));
            // Read before anything is destroyed: which nodes of the first object's FBX the merge takes in.
            merge.Record = FileRecord(merge.Group);
            if (merge.Record != null)
            {
                // The save copies the file's polygons only for a merge of the file's own meshes.
                bool fromFile = entries.TrueForAll(e => e?.renderer == null || MeshMergeRecords.FileInputUntouched(e));
                merge.Record.made = fromFile ? MeshMergeRecords.Content(merge.Mesh) : "";
            }
            return merge;
        }

        static int PutMerges(UvToolContext ctx, List<BuiltMerge> merges, BuiltMeshes built, string undoLabel)
        {
            int merged = 0;
            var users = new MeshUsers();
            foreach (var merge in merges)
            {
                if (!merge.Stands)
                {
                    UvtLog.Warn($"[Merge] An object of {merge.Name} was changed while the merge ran, so the group stays as it is. Run it again.");
                    continue;
                }
                PutMerge(ctx, merge, built.Take(merge.Mesh), users, undoLabel);
                merged++;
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
        /// What the merge of <paramref name="group"/> calls the object it keeps and that object's mesh. In a LODGroup both
        /// are named for their LOD, but the LODGroup's own object keeps its name, which is the whole model's; without a
        /// LODGroup the object keeps its name and gives it to the mesh.
        /// </summary>
        internal static (string objectName, string meshName) MergedNames(UvToolContext ctx, MergeGroup group)
        {
            var kept = group.entries[0].renderer;
            if (ctx.LodGroup == null) return (kept.name, kept.name);
            string ofItsLod = MeshNaming.LodName(MeshNaming.StripLod(kept.name), group.lodIndex);
            return (kept.transform == ctx.LodGroup.transform ? kept.name : ofItsLod, ofItsLod);
        }

        static void PutMerge(UvToolContext ctx, BuiltMerge merge, Mesh mergedMesh, MeshUsers users, string undoLabel)
        {
            var first = merge.First;
            var destroy = new List<GameObject>();
            var absorbedEdits = new List<(Mesh edit, MeshFilter filter)>();
            foreach (var (input, _) in merge.Parts)
            {
                var e = input.entry;
                if (e != first) destroy.Add(e.renderer.gameObject);
                if (e.sceneEditMesh != null && !EditorUtility.IsPersistent(e.sceneEditMesh)) absorbedEdits.Add((e.sceneEditMesh, e.meshFilter));
            }

            var (objectName, meshName) = MergedNames(ctx, merge.Group);
            mergedMesh.name = meshName;
            Undo.RegisterCreatedObjectUndo(mergedMesh, undoLabel);
            Undo.RecordObject(first.meshFilter, undoLabel);
            Undo.RecordObject(first.renderer, undoLabel);
            Undo.RecordObject(first.renderer.gameObject, undoLabel);
            users.Moved(first.meshFilter, first.meshFilter.sharedMesh, mergedMesh);
            first.meshFilter.sharedMesh = mergedMesh;
            first.renderer.sharedMaterials = Enumerable.Repeat(merge.Group.material, mergedMesh.subMeshCount).ToArray();
            first.renderer.gameObject.name = objectName;
            // Refresh restores the context before rebuilding entries. The merge is
            // the new scene baseline, so restoration must keep it alive; a scene edit it
            // absorbed is no longer this entry's (its link stays for the Undo that brings it back).
            // From an FBX, the merged mesh is the first renderer's scene edit of its imported
            // mesh, which the FBX save writes as that node's geometry, and the record tells the
            // save which nodes the merge removed; otherwise it stands on its own.
            if (merge.Record != null)
            {
                first.originalMesh = first.sceneEditMesh = mergedMesh;
                merge.Record.merged = mergedMesh;
                SceneEditRegistry.Register(first.meshFilter, first.fbxMesh, mergedMesh);
                MeshMergeRecords.Add(merge.Record);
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
                if (edit != null && !users.Shows(edit, filter)) Undo.DestroyObjectImmediate(edit);
            if (PrefabUtility.IsPartOfPrefabInstance(first.renderer))
            {
                PrefabUtility.RecordPrefabInstancePropertyModifications(first.renderer);
                PrefabUtility.RecordPrefabInstancePropertyModifications(first.meshFilter);
                PrefabUtility.RecordPrefabInstancePropertyModifications(first.renderer.gameObject);
            }
            UvtLog.Info($"Created merged object: {objectName} ({mergedMesh.vertexCount} verts)");
        }

        // The group without the objects that were given another material since the scan (a replacement, the Inspector): the
        // merged object takes the group's one material, which would put the old one back on them.
        static MergeGroup WithItsMaterial(MergeGroup group)
        {
            var same = new MergeGroup { lodIndex = group.lodIndex, material = group.material };
            foreach (var e in group.entries)
            {
                if (e?.renderer == null || HasOnly(e, group.material)) same.entries.Add(e);
                else UvtLog.Warn($"[Merge] '{e.renderer.name}' is left out: its material is not '{group.material.name}' any more.");
            }
            return same;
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
            => source == null || submeshes.All(s => source.GetIndexCount(s) == 0) ? null : new SourceVertices(source).Extract(source, submeshes);

        // The vertices of a mesh that is taken apart, read once for all its parts: Unity hands out a whole copy of an
        // attribute with every read.
        sealed class SourceVertices
        {
            readonly string name;
            readonly Vector3[] positions, normals;
            readonly Vector4[] tangents;
            readonly Color[] colors;
            readonly BoneWeight[] weights;
            readonly List<(int channel, int width, Vector4[] values)> uvs = new List<(int, int, Vector4[])>();

            public SourceVertices(Mesh source)
            {
                name = source.name;
                positions = source.vertices;
                normals = source.normals;
                tangents = source.tangents;
                colors = source.colors;
                weights = source.boneWeights;
                var uv = new List<Vector4>();
                for (int ch = 0; ch < 8; ch++)
                {
                    if (!source.HasVertexAttribute(UvAttribute(ch))) continue;
                    source.GetUVs(ch, uv);
                    uvs.Add((ch, source.GetVertexAttributeDimension(UvAttribute(ch)), uv.ToArray()));
                }
            }

            public Mesh Extract(Mesh source, IReadOnlyList<int> submeshes)
            {
                var faces = submeshes.Select(s => source.GetIndices(s)).ToList();
                var remap = new Dictionary<int, int>();
                var used = new List<int>();
                foreach (int v in faces.SelectMany(f => f)) if (remap.TryAdd(v, used.Count)) used.Add(v);
                var mesh = new Mesh { name = name, indexFormat = used.Count > 65535 ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16 };
                mesh.SetVertices(Of(positions, used));
                if (normals.Length == positions.Length) mesh.normals = Of(normals, used);
                if (tangents.Length == positions.Length) mesh.tangents = Of(tangents, used);
                if (colors.Length == positions.Length) mesh.colors = Of(colors, used);
                if (weights.Length == positions.Length) mesh.boneWeights = Of(weights, used);
                foreach (var (channel, width, values) in uvs)
                {
                    var own = Of(values, used);
                    if (width <= 2) mesh.SetUVs(channel, System.Array.ConvertAll(own, v => (Vector2)v));
                    else if (width == 3) mesh.SetUVs(channel, System.Array.ConvertAll(own, v => (Vector3)v));
                    else mesh.SetUVs(channel, own);
                }
                mesh.subMeshCount = faces.Count;
                for (int s = 0; s < faces.Count; s++)
                    mesh.SetIndices(System.Array.ConvertAll(faces[s], v => remap[v]), source.GetTopology(submeshes[s]), s);
                mesh.RecalculateBounds();
                return mesh;
            }

            static T[] Of<T>(T[] values, List<int> vertices)
            {
                var own = new T[vertices.Count];
                for (int i = 0; i < own.Length; i++) own[i] = values[vertices[i]];
                return own;
            }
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
            foreach (var (mesh, _) in parts)
            {
                totalVerts += mesh.vertexCount;
                hasNormals |= mesh.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.Normal);
                hasTangents |= mesh.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.Tangent);
                hasColors |= mesh.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.Color);
                for (int ch = 0; ch < 8; ch++)
                {
                    if (!mesh.HasVertexAttribute(UvAttribute(ch))) continue;
                    hasUv[ch] = true;
                    uvDim[ch] = Mathf.Max(uvDim[ch], mesh.GetVertexAttributeDimension(UvAttribute(ch)));
                }
            }
            var probe = new List<Vector4>();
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

        // The node that holds a split's parts: the source itself when it is the LODGroup's own object, the mesh
        // shown alone or the shown model's own object, so the parts stay inside the model; null when they go
        // beside the source (a mesh under any of these).
        static Transform PartsContainer(UvToolContext ctx, Transform source)
        {
            if (ctx == null || source == null) return null;
            if (ctx.LodGroup != null) return ctx.LodGroup.transform == source ? source : null;
            if (!ctx.StandaloneMesh) return null;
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
        // alone: their references are the hierarchy, which the parts leave by being destroyed. referrers: who refers to
        // the parts, read before; null: every component is asked here.
        static void RemapAdopted(Dictionary<Object, Object> map, string undoLabel, SceneReferrers referrers)
        {
            if (map.Count == 0) return;
            // The nodes took the parts' components a moment ago, with what they referred to.
            if (referrers != null)
                foreach (var node in map.Values.OfType<GameObject>()) referrers.Add(node);
            foreach (var component in referrers?.Of(map.Keys) ?? SceneComponents())
                if (component != null && !(component is Transform) && !map.ContainsKey(component.gameObject)) Remap(component, map, undoLabel);
        }

        static IEnumerable<Component> SceneComponents()
            => CollisionConsumers.LoadedSceneRoots().SelectMany(root => root.GetComponentsInChildren<Component>(true));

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
            if (SceneReferrers.RefersToNone(component, map.Keys)) return;
            using var serialized = new SerializedObject(component);
            using var property = serialized.GetIterator();
            bool changed = false, enter = true;
            while (property.Next(enter))
            {
                enter = !SerializedReferences.NoneIn(property);
                if (property.propertyType != SerializedPropertyType.ObjectReference || property.objectReferenceValue == null) continue;
                if (!map.TryGetValue(property.objectReferenceValue, out var to)) continue;
                property.objectReferenceValue = to;
                changed = true;
            }
            if (!changed) return;
            Undo.RecordObject(component, undoLabel);
            serialized.ApplyModifiedProperties();
        }

        // The entries that show a part of a split written into the file, each with its record.
        static IEnumerable<(MeshEntry entry, MeshRenderer part, MeshSplitRecords.Record record)> WrittenParts(UvToolContext ctx, string fbxPath)
        {
            foreach (var entry in ctx.MeshEntries.ToList())
            {
                var record = MeshSplitRecords.Find(entry?.fbxMesh ?? entry?.originalMesh, fbxPath);
                if (record != null && !record.Refused && entry.renderer is MeshRenderer part && part != null) yield return (entry, part, record);
            }
        }

        /// <summary>
        /// The objects <see cref="AdoptWrittenSplits"/> will take out of the scene for these files, each with its components:
        /// what <see cref="SceneReferrers.Read"/> asks the scenes for before it.
        /// </summary>
        internal static IEnumerable<Object> PartsToAdopt(UvToolContext ctx, IEnumerable<string> fbxPaths)
        {
            if (ctx?.MeshEntries == null) yield break;
            foreach (string fbxPath in fbxPaths)
                foreach (var (_, part, record) in WrittenParts(ctx, fbxPath))
                {
                    if (ImportedCounterpart(part, record.name, fbxPath) == null) continue;
                    yield return part.gameObject;
                    foreach (var component in part.GetComponents<Component>())
                        if (component != null) yield return component;
                }
        }

        internal static int AdoptWrittenSplits(UvToolContext ctx, string fbxPath, SceneReferrers referrers = null)
        {
            if (ctx?.MeshEntries == null || string.IsNullOrEmpty(fbxPath)) return 0;
            const string undoLabel = "Adopt Written Split";
            var fileMeshes = AssetDatabase.LoadAllAssetsAtPath(fbxPath).OfType<Mesh>().ToList();
            var map = new Dictionary<Object, Object>();
            int adopted = 0;
            foreach (var (entry, part, record) in WrittenParts(ctx, fbxPath))
            {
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
            RemapAdopted(map, undoLabel, referrers);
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
