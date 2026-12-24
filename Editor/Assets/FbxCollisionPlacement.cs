// FbxCollisionPlacement.cs — bakes a collision node's offset from the model root into its
// mesh, in the FBX itself: the node's transform is reset so it sits at the root's
// placement, and its control points take the positions its mesh has in the root's space.
// A MeshCollider on the root then lands where the mesh lies. No mesh asset is copied.
//
// The write goes through FbxChannelWrite (one document load, an atomic save, the
// reimport and relink). Before the file is replaced, the edited document is imported once
// with the model's settings and every baked node checked: at the root's placement, its
// surface where it was. Otherwise the bake is refused and the file is left as it was.
//
// A collision node the sidecar's collision entries write is left alone: the next save
// would write it back next to its source node.
//
// In sidecar mode, CollisionRootPlacement puts collision at the root through the sidecar on
// every import instead, leaving the file as it is. Both keep the objects that use a moved mesh
// (scenes, prefab assets) in place through CollisionConsumers.

#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SashaRX.UnityMeshLab
{
    internal static class FbxCollisionPlacement
    {
        // One name in both menus, and in it what changes: the file here, the import in CollisionRootPlacement.
        const string Item = "Move Collision to Model Origin (Changes FBX)";
        const string MenuPath = "Assets/Mesh Lab/" + Item;
        const string ToolsMenuPath = "Tools/Mesh Lab/Collision/" + Item;

        /// <summary>How far a baked surface may lie from where it was, relative to the mesh's size (at least 0.1 mm).</summary>
        const float SurfaceTolerance = 1e-4f;

        /// <summary>
        /// The collision nodes of the model at <paramref name="fbxPath"/> (named as collision by
        /// MeshNaming) that sit off the root's placement, each with its mesh in the root's space;
        /// <paramref name="skipped"/> names the ones left as they are and why;
        /// <paramref name="meshes"/> gives each baked mesh's node path, and
        /// <paramref name="offsets"/> each such node's placement in the root's space.
        /// The caller disposes the plan.
        /// </summary>
        internal static FbxStructurePlan Plan(string fbxPath, out List<string> skipped, out Dictionary<Mesh, string> meshes,
            out Dictionary<string, Matrix4x4> offsets)
        {
            skipped = new List<string>();
            meshes = new Dictionary<Mesh, string>();
            offsets = new Dictionary<string, Matrix4x4>(StringComparer.Ordinal);
            var plan = new FbxStructurePlan();
            var root = AssetDatabase.LoadAssetAtPath<GameObject>(fbxPath);
            if (root == null) return plan;
            var managed = SidecarStore.CollisionSources(fbxPath).Keys.ToList();
            try
            {
                // The legacy finder also takes "_COLOR"-like names; a render mesh written as
                // collision would lose its UVs, colours and materials.
                foreach (var node in MeshHygieneUtility.FindCollisionObjects(root.transform).Where(n => MeshNaming.IsCollision(n.name)))
                {
                    var mesh = node.TryGetComponent(out MeshFilter filter) ? filter.sharedMesh : null;
                    if (mesh == null || LodHierarchy.OffsetFromRoot(root.transform, node.transform) == null) continue;
                    string reason = SkipReason(root.transform, node.transform, managed);
                    if (reason != null)
                    {
                        skipped.Add($"'{node.name}' {reason}");
                        continue;
                    }
                    var offset = root.transform.worldToLocalMatrix * node.transform.localToWorldMatrix;
                    var rootMesh = MeshAccess.ReadableCopy(mesh);
                    rootMesh.name = mesh.name;
                    MeshGeometry.TransformCollisionMesh(rootMesh, offset);
                    rootMesh.RecalculateNormals();
                    string path = CollisionHierarchyAnalyzer.RelativePath(root.transform, node.transform);
                    meshes[mesh] = path;
                    offsets[path] = offset;
                    plan.rootPlacements.Add((path, rootMesh));
                }
            }
            catch
            {
                plan.Dispose();
                throw;
            }
            return plan;
        }

        // Why a collision node off the root's placement is left as it is, or null when it is baked.
        static string SkipReason(Transform root, Transform node, List<string> managed)
        {
            string key = managed.FirstOrDefault(k => MeshNaming.IsCollisionOf(node.name, k));
            if (key != null) return $"is written from the sidecar's collision entry '{key}'; the next save would put it back next to its source";
            if (node.parent != root) return $"sits under '{node.parent.name}', not directly under the model root";
            if (node.childCount > 0) return "has child nodes, which would move with it";
            return null;
        }

        /// <summary>
        /// Imports the edited <paramref name="document"/> once with the source's settings and
        /// checks each node of <paramref name="placements"/>: at the root's placement, its
        /// surface where the planned mesh's is. Throws a refusal naming the first that is not.
        /// </summary>
        internal static void Verify(FbxSourceDocument document, string sourceFbxPath, List<(string path, Mesh mesh)> placements)
        {
            string problem = FbxChannelWrite.ImportEditedCopy(document, sourceFbxPath, path =>
            {
                var root = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (root == null) return "the edited file did not import as a model";
                return placements.Select(p => PlacementProblem(root.transform, p.path, p.mesh)).FirstOrDefault(p => p != null);
            });
            if (problem != null)
                throw new FbxStructureRefusalException($"{problem}; the collision offsets were not baked and the file is unchanged");
        }

        // What is wrong with the baked node at nodePath in the imported edit, or null.
        static string PlacementProblem(Transform root, string nodePath, Mesh expected)
        {
            var node = CollisionHierarchyAnalyzer.Find(root, nodePath);
            var mesh = node != null && node.TryGetComponent(out MeshFilter filter) ? filter.sharedMesh : null;
            if (mesh == null) return $"'{nodePath}' has no mesh in the edited file";
            string offset = LodHierarchy.OffsetFromRoot(root, node);
            if (offset != null) return $"'{node.name}' imports off the root's placement ({offset})";
            string surface = SurfaceDifference(mesh, expected);
            return surface == null ? null : $"'{node.name}': {surface}";
        }

        /// <summary>
        /// Null when every vertex of each mesh lies on the other's surface within the
        /// tolerance; else how far the farthest lies.
        /// </summary>
        internal static string SurfaceDifference(Mesh imported, Mesh expected)
        {
            float tolerance = SurfaceTolerance * Mathf.Max(1f, expected.bounds.size.magnitude);
            float farthest = Mathf.Max(Farthest(imported.vertices, expected), Farthest(expected.vertices, imported));
            return farthest <= tolerance ? null : $"its surface moved by up to {farthest:G3} m";
        }

        static float Farthest(Vector3[] points, Mesh surface)
        {
            var bvh = new TriangleBvh(surface.vertices, surface.triangles);
            float farthest = 0f;
            foreach (var p in points)
            {
                var hit = bvh.FindNearest(p);
                farthest = Mathf.Max(farthest, hit.triangleIndex < 0 ? float.PositiveInfinity : Vector3.Distance(p, hit.point));
            }
            return farthest;
        }

        /// <summary>
        /// Bakes the offsets of the collision nodes of the model at <paramref name="fbxPath"/>
        /// into the file. False when nothing was written (nothing to bake, or a refusal, logged).
        /// </summary>
        internal static bool BakeOffsets(string fbxPath)
        {
            bool written = false;
            UiJob.RunToEnd(BakeSteps(fbxPath, new CollisionConsumers.ProjectPrefabs(), false, () => written = true));
            return written;
        }

        /// <summary>
        /// <see cref="BakeOffsets"/> over the files the user lets it replace, as a job: the project's prefabs and the
        /// FBX read and edited while the editor draws. False when it did not start (the reason logged) or no file was allowed.
        /// </summary>
        internal static bool StartBake(IReadOnlyList<string> paths)
        {
            string busy = UiJob.BusyReason;
            if (busy == null) return CollisionMoveJob.Start(Item, Approved(paths.ToList()), (path, project) => BakeSteps(path, project, true, null));
            UvtLog.Warn($"[Collision] {Item} was not started: {busy}");
            return false;
        }

        /// <summary>
        /// The bake in steps: the objects that use the collision read a scene root or a prefab a step, the FBX in the steps
        /// of <see cref="FbxChannelWrite.WriteSteps"/> (<paramref name="sliced"/>: a job's, its file read and edited on a
        /// worker), its save and import with the scenes' objects set back in one step, then a prefab a step, a Cancel
        /// waiting for the last. <paramref name="written"/> hears of a file replaced. Yields the share done.
        /// </summary>
        static IEnumerator<float> BakeSteps(string fbxPath, CollisionConsumers.ProjectPrefabs project, bool sliced, Action written)
        {
            using var plan = Plan(fbxPath, out var skipped, out var meshes, out var offsets);
            foreach (string reason in skipped) UvtLog.Warn($"[Collision] {reason}; not baked.");
            if (plan.rootPlacements.Count == 0)
            {
                UvtLog.Info($"[Collision] '{fbxPath}': no collision node off the root's placement to bake.");
                yield break;
            }
            // Every baked node goes to the root's placement; the objects that use its mesh (in the
            // loaded scenes and in prefab assets) are checked now and kept in place after the write.
            var atRoot = offsets.Keys.ToDictionary(path => path, _ => Matrix4x4.identity, StringComparer.Ordinal);
            using var watch = new ChangeWatch();
            watch.Start();
            var consumers = new CollisionConsumers();
            using (var scan = consumers.Scanning(fbxPath, AssetDatabase.LoadAssetAtPath<GameObject>(fbxPath), meshes, project))
                while (scan.MoveNext()) yield return .3f * scan.Current;
            var refusals = consumers.Refusals.Concat(consumers.SceneProblems(offsets, atRoot)).ToList();
            using (var problems = consumers.PrefabProblems(offsets, atRoot, refusals))
                while (problems.MoveNext()) yield return .3f + .05f * problems.Current;
            // Refusals read before something changed may no longer hold: the write stops at the change itself.
            if (refusals.Count > 0 && !watch.Changed)
            {
                UvtLog.Error($"[Collision] '{fbxPath}' was not written: {string.Join("; ", refusals)}.");
                yield break;
            }
            var outcome = FbxWriteOutcome.NotWritten;
            using (var write = WriteSteps(fbxPath, plan, watch, sliced, result => outcome = result))
                while (write.MoveNext()) yield return .35f + .6f * write.Current;
            if (watch.Changed) project.Forget();
            if (outcome == FbxWriteOutcome.NotWritten || outcome == FbxWriteOutcome.Unchanged) yield break;
            // The file is written and imported from here on, with or without every import setting: its collision lies at
            // the root, so the objects that used the old placement follow now, the scenes' in the step of the import.
            using var hold = UiJob.HoldCancel();
            if (outcome == FbxWriteOutcome.WrittenUnconfigured)
                UvtLog.Warn($"[Collision] '{fbxPath}' was written, but the save did not finish (see the Console); the objects that use its collision are kept in place all the same.");
            consumers.ApplyToScenes(offsets, atRoot);
            using (var follow = consumers.ApplyToPrefabs(offsets, atRoot))
                while (follow.MoveNext()) yield return .95f + .05f * follow.Current;
            UvtLog.Info($"[Collision] '{fbxPath}': {plan.rootPlacements.Count} collision node(s) baked to the root's placement"
                + (consumers.Moved > 0 ? $"; {consumers.Moved} scene object(s) that do not follow the model's transforms were moved to keep their collision where it was" : "")
                + (consumers.SavedPrefabs > 0 ? $"; {consumers.SavedPrefabs} prefab asset(s) holding their own copy were saved with it kept where it was" : "")
                + (consumers.RootColliders > 0 ? $"; {consumers.RootColliders} MeshCollider(s) on the model's root now lie where the model shows their node" : "") + ".");
            written?.Invoke();
        }

        // The FBX written with the plan, unless something changed before its save (watch): what was read of the scenes and
        // prefabs no longer holds then. No step ends between the save and the scene relinked to its import. `over` hears what it came to.
        static IEnumerator<float> WriteSteps(string fbxPath, FbxStructurePlan plan, ChangeWatch watch, bool sliced, Action<FbxWriteOutcome> over)
        {
            var bindings = FbxExport.CaptureSceneMeshReferences(fbxPath, Array.Empty<MeshEntry>());
            var run = new FbxChannelWrite.WriteRun();
            string refused = null;
            Exception unfinished = null;
            watch.WritingFile = true;
            try
            {
                using var steps = FbxChannelWrite.WriteSteps(fbxPath, Array.Empty<MeshEntry>(), FbxExportIntent.None, null, null, plan, null, false, null, run, sliced);
                while (true)
                {
                    if (watch.Changed && !run.written)
                    {
                        UvtLog.Warn($"[Collision] '{fbxPath}' was not written: something in an open scene or the project changed meanwhile. Run it again.");
                        yield break;
                    }
                    bool more = false;
                    try { more = steps.MoveNext(); }
                    catch (FbxStructureRefusalException ex) { refused = ex.Message; }
                    catch (FbxExport.PostCommitException ex) { unfinished = ex; }
                    if (!more) break;
                    if (!run.written) yield return steps.Current;
                }
            }
            finally
            {
                watch.Stop();
                // A write stopped before the save (Cancel, a change) leaves the scenes' meshes as the user set them.
                if (run.written) Relink(bindings, fbxPath);
            }
            if (refused != null) UvtLog.Error($"[Collision] '{fbxPath}' was not written: {refused}");
            else if (unfinished != null)
            {
                // The file is replaced; what followed the replacement failed. Its collision lies at
                // the root from its next import on, so the objects that used the old placement follow.
                UvtLog.Error($"[Collision] {unfinished.Message} '{fbxPath}' holds the baked collision; the objects that use it are kept in place, and the file needs a reimport once the cause is fixed.");
                UvtLog.Verbose(unfinished.ToString());
                over(FbxWriteOutcome.WrittenUnconfigured);
            }
            else if (run.over) over(run.outcome);
        }

        // A relink that fails must not stop the objects that use the collision being kept in place.
        static void Relink(FbxExport.SceneMeshBindings bindings, string fbxPath)
        {
            try { bindings?.Relink(fbxPath); }
            catch (Exception ex)
            {
                UvtLog.Error($"[Collision] '{fbxPath}' was written, but relinking the objects that show its meshes failed: {ex.Message}");
                UvtLog.Verbose(ex.ToString());
            }
        }

        static IEnumerable<string> SelectedModels() => ModelSelection.Paths(path
            => path.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase) && AssetImporter.GetAtPath(path) is ModelImporter, original: true);

        [MenuItem(MenuPath, true)]
        [MenuItem(ToolsMenuPath, true)]
        static bool CanBakeSelection() => SelectedModels().Any();

        [MenuItem(MenuPath, false, 2001)]
        [MenuItem(ToolsMenuPath, false, 40)]
        static void BakeSelection()
        {
            StartBake(SelectedModels().ToList());
        }

        /// <summary>The files the user lets the bake replace: asked once for them all, as every save that overwrites an FBX.</summary>
        internal static List<string> Approved(List<string> paths)
        {
            var approved = FbxOverwritePrompt.Ask(FbxOverwritePrompt.Title,
                "the collision meshes moved to the model's origin, where a Mesh Collider on the model's root lies",
                paths.Select(path => (path, -1)), changes: "collision moved to the origin");
            return paths.FindAll(approved.Contains);
        }
    }
}
#endif
