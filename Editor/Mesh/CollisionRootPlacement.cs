// CollisionRootPlacement.cs — a collision node off the model root's placement put at that
// placement through the sidecar (sidecar mode): the FBX keeps its offset, the sidecar lists
// the node, and every import bakes the offset into the imported mesh and resets the node, so
// a MeshCollider on the root lands where the mesh lies. FbxCollisionPlacement is the version
// that writes the same into the FBX itself.
//
// Nodes are listed in sidecar mode only; once listed they stay placed on every import, whatever
// the mode, until Clear drops them (and keeps the objects that use them in place again).
//
// A listed node is a direct child of the root named as collision (MeshNaming), holding only
// collision nodes (a hull container); each mesh in it is used by that node alone. A node that
// stops qualifying is left where the file puts it, with a warning, and the import goes on.
//
// The objects that use a moved mesh follow (CollisionConsumers): an unpacked copy or an
// instance with its own transform override, in a scene (with Undo) or saved in a prefab asset,
// is moved so its collision stays where it was.

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace SashaRX.MeshLab
{
    internal static class CollisionRootPlacement
    {
        // The same names in both menus, beside FbxCollisionPlacement's: one moves the collision in the file, one on every import.
        const string PlaceItem = "Move Collision to Model Origin on Import (Sidecar)";
        const string ClearItem = "Stop Moving Collision on Import (Sidecar)";
        const string PlaceMenu = "Assets/Mesh Lab/" + PlaceItem;
        const string ClearMenu = "Assets/Mesh Lab/" + ClearItem;
        const string ToolsPlaceMenu = "Tools/Mesh Lab/Collision/" + PlaceItem;
        const string ToolsClearMenu = "Tools/Mesh Lab/Collision/" + ClearItem;

        // ── On import ──

        /// <summary>
        /// Puts each listed collision node of the imported model at the root's placement: its
        /// meshes take the positions they have in the root's space and its transforms are reset.
        /// One that no longer qualifies, or that the import's clips animate (<paramref name="animated"/>,
        /// their transform paths), is named in a warning and left as it is.
        /// </summary>
        internal static void ApplyOnImport(GameObject root, IList<string> paths, string modelPath, ICollection<string> animated = null)
        {
            if (root == null || paths == null || paths.Count == 0) return;
            var users = MeshUsers(root);
            foreach (string path in paths)
            {
                var node = CollisionHierarchyAnalyzer.Find(root.transform, path);
                string problem = node == null ? "is not in the model"
                    : Refusal(root.transform, node, users) ?? CurveRefusal(root.transform, node, animated);
                if (problem != null)
                {
                    UvtLog.Warn($"[Collision] '{modelPath}': '{CollisionHierarchyAnalyzer.NodeName(path)}' {problem}; the sidecar does not place it at the root.");
                    continue;
                }
                PlaceAtRoot(root.transform, node);
            }
        }

        static void PlaceAtRoot(Transform root, Transform node)
        {
            var filters = node.GetComponentsInChildren<MeshFilter>(true).Where(f => f.sharedMesh != null).ToList();
            var toRoot = filters.Select(f => root.worldToLocalMatrix * f.transform.localToWorldMatrix).ToList();
            // On import a mesh takes the change whether or not the model's Read/Write is on.
            for (int i = 0; i < filters.Count; i++) MeshTransform.BakeMatrix(filters[i].sharedMesh, toRoot[i], importing: true);
            foreach (var t in node.GetComponentsInChildren<Transform>(true))
            {
                t.localPosition = Vector3.zero;
                t.localRotation = Quaternion.identity;
                t.localScale = Vector3.one;
            }
        }

        // Why the node cannot be placed at the root, or null.
        static string Refusal(Transform root, Transform node, Dictionary<Mesh, int> users)
        {
            if (node.parent != root) return "is not directly under the model root";
            var other = node.GetComponentsInChildren<Transform>(true).FirstOrDefault(t => !MeshNaming.IsCollision(t.name));
            if (other != null) return $"holds '{other.name}', which is no collision node and would move with it";
            if (node.GetComponentsInChildren<SkinnedMeshRenderer>(true).Length > 0) return "is skinned";
            var parent = node.GetComponentsInChildren<MeshFilter>(true).FirstOrDefault(f => f.transform.childCount > 0);
            if (parent != null) return $"has '{parent.name}' with a mesh and child nodes (only a container without a mesh holds hulls)";
            return node.GetComponentsInChildren<MeshFilter>(true).Select(f => MeshRefusal(f.sharedMesh, users)).FirstOrDefault(r => r != null);
        }

        static string MeshRefusal(Mesh mesh, Dictionary<Mesh, int> users)
        {
            if (mesh == null) return null;
            if (users.TryGetValue(mesh, out int count) && count > 1) return $"shares its mesh '{mesh.name}' with another node";
            return mesh.blendShapeCount > 0 ? $"has blend shapes on '{mesh.name}'" : null;
        }

        // How many renderers (static or skinned) show each mesh of the model.
        static Dictionary<Mesh, int> MeshUsers(GameObject root)
        {
            var users = new Dictionary<Mesh, int>();
            var meshes = root.GetComponentsInChildren<MeshFilter>(true).Select(f => f.sharedMesh)
                .Concat(root.GetComponentsInChildren<SkinnedMeshRenderer>(true).Select(s => s.sharedMesh));
            foreach (var mesh in meshes.Where(m => m != null))
            {
                users.TryGetValue(mesh, out int count);
                users[mesh] = count + 1;
            }
            return users;
        }

        // ── Which nodes ──

        /// <summary>
        /// The collision nodes of the model at <paramref name="fbxPath"/> to place at the root:
        /// direct children of the root named as collision with a mesh off the root's placement;
        /// <paramref name="skipped"/> names the ones that cannot be placed and why.
        /// </summary>
        internal static List<Transform> Candidates(string fbxPath, out List<string> skipped)
        {
            var model = AssetDatabase.LoadAssetAtPath<GameObject>(fbxPath);
            if (model == null) { skipped = new List<string>(); return new List<Transform>(); }
            return Candidates(model, AnimatedPaths(fbxPath), out skipped);
        }

        /// <summary>As above, with the transform paths the model's animation moves.</summary>
        internal static List<Transform> Candidates(GameObject model, ICollection<string> animated, out List<string> skipped)
        {
            skipped = new List<string>();
            var result = new List<Transform>();
            var root = model.transform;
            var users = MeshUsers(model);
            foreach (Transform node in root)
            {
                if (!MeshNaming.IsCollision(node.name) || !OffRoot(root, node)) continue;
                string reason = Refusal(root, node, users) ?? CurveRefusal(root, node, animated);
                if (reason != null) skipped.Add($"'{node.name}' {reason}");
                else result.Add(node);
            }
            return result;
        }

        static bool OffRoot(Transform root, Transform node) => node.GetComponentsInChildren<MeshFilter>(true)
            .Any(f => f.sharedMesh != null && LodHierarchy.OffsetFromRoot(root, f.transform) != null);

        static string CurveRefusal(Transform root, Transform node, ICollection<string> animated)
        {
            if (animated == null || animated.Count == 0) return null;
            return node.GetComponentsInChildren<Transform>(true).Any(t => animated.Contains(AnimationUtility.CalculateTransformPath(t, root)))
                ? "has transform curves in the model's animation, which would put the offset back when they play"
                : null;
        }

        // The transform paths the model's own clips animate.
        static HashSet<string> AnimatedPaths(string fbxPath)
        {
            var paths = new HashSet<string>(StringComparer.Ordinal);
            foreach (var clip in AssetDatabase.LoadAllAssetRepresentationsAtPath(fbxPath).OfType<AnimationClip>())
                if (!clip.name.StartsWith("__preview__", StringComparison.Ordinal)) paths.UnionWith(TransformPaths(clip));
            return paths;
        }

        /// <summary>The transform paths <paramref name="clip"/> has curves on.</summary>
        internal static IEnumerable<string> TransformPaths(AnimationClip clip)
            => AnimationUtility.GetCurveBindings(clip).Where(b => b.type == typeof(Transform)).Select(b => b.path);

        // ── Place and clear ──

        /// <summary>
        /// Lists the collision nodes of the model at <paramref name="fbxPath"/> that sit off the
        /// root's placement in its sidecar and reimports it, so the import puts them at the root;
        /// the FBX is left as it is. False when nothing changed (nothing to place, or a refusal, logged).
        /// </summary>
        internal static bool PlaceInSidecar(string fbxPath) => Moved(changed => PlaceSteps(fbxPath, new CollisionConsumers.ProjectPrefabs(), changed));

        /// <summary><see cref="PlaceInSidecar"/> over several models as a job. False when it did not start, the reason logged.</summary>
        internal static bool StartPlace(IReadOnlyList<string> paths)
            => CollisionMoveJob.Start(PlaceItem, paths, (path, project) => PlaceSteps(path, project, null));

        static IEnumerator<float> PlaceSteps(string fbxPath, CollisionConsumers.ProjectPrefabs project, Action changed)
        {
            if (!fbxPath.StartsWith("Assets/", StringComparison.Ordinal))
            {
                UvtLog.Warn($"[Collision] '{fbxPath}' is not in the project's Assets, so it can have no sidecar.");
                yield break;
            }
            var tops = Candidates(fbxPath, out var skipped);
            foreach (string reason in skipped) UvtLog.Warn($"[Collision] {reason}; not placed.");
            if (tops.Count == 0)
            {
                UvtLog.Info($"[Collision] '{fbxPath}': no collision node off the root's placement to place.");
                yield break;
            }
            var root = tops[0].parent;
            var paths = SidecarStore.CollisionAtRoot(fbxPath);
            var added = tops.Select(t => CollisionHierarchyAnalyzer.RelativePath(root, t)).Where(p => !paths.Contains(p)).ToList();
            paths.AddRange(added);
            var effect = new Effect();
            // No step ends between the sidecar's change being followed everywhere and the list and the log below.
            using (var steps = ReimportSteps(fbxPath, tops, paths, project, effect))
                while (steps.MoveNext()) yield return steps.Current;
            if (!effect.changed) yield break;
            var placed = KeepPlaced(fbxPath, paths);
            UvtLog.Info($"[Collision] '{fbxPath}': {added.Count(placed.Contains)} collision node(s) placed at the root's placement by the sidecar; the FBX is unchanged"
                + Summary(effect, "now lie where the model shows their node") + ".");
            changed?.Invoke();
        }

        // The steps run out in one call; whether they changed the model.
        static bool Moved(Func<Action, IEnumerator<float>> move)
        {
            bool changed = false;
            UiJob.RunToEnd(move(() => changed = true));
            return changed;
        }

        /// <summary>
        /// Drops the collision nodes the sidecar of <paramref name="fbxPath"/> places at the root
        /// and reimports the model, so they are back where the file puts them.
        /// </summary>
        internal static bool ClearSidecar(string fbxPath) => Moved(changed => ClearSteps(fbxPath, new CollisionConsumers.ProjectPrefabs(), changed));

        /// <summary><see cref="ClearSidecar"/> over several models as a job. False when it did not start, the reason logged.</summary>
        internal static bool StartClear(IReadOnlyList<string> paths)
            => CollisionMoveJob.Start(ClearItem, paths, (path, project) => ClearSteps(path, project, null));

        static IEnumerator<float> ClearSteps(string fbxPath, CollisionConsumers.ProjectPrefabs project, Action changed)
        {
            var paths = SidecarStore.CollisionAtRoot(fbxPath);
            var model = AssetDatabase.LoadAssetAtPath<GameObject>(fbxPath);
            if (paths.Count == 0 || model == null) yield break;
            var tops = paths.Select(p => CollisionHierarchyAnalyzer.Find(model.transform, p)).Where(t => t != null).ToList();
            var effect = new Effect();
            using (var steps = ReimportSteps(fbxPath, tops, new List<string>(), project, effect))
                while (steps.MoveNext()) yield return steps.Current;
            if (!effect.changed) yield break;
            UvtLog.Info($"[Collision] '{fbxPath}': {paths.Count} collision node(s) back where the FBX puts them" + Summary(effect, "lie off their node's placement again") + ".");
            changed?.Invoke();
        }

        static string Summary(Effect effect, string rootColliders)
            => (effect.moved > 0 ? $"; {effect.moved} scene object(s) that do not follow the model's transforms were moved to keep their collision where it was" : "")
            + (effect.prefabs > 0 ? $"; {effect.prefabs} prefab asset(s) holding their own copy were saved with it kept where it was" : "")
            + (effect.rootColliders > 0 ? $"; {effect.rootColliders} MeshCollider(s) on the model's root {rootColliders}" : "");

        // The listed paths whose nodes now sit at the root's placement; the rest the import refused (and named).
        static List<string> KeepPlaced(string fbxPath, List<string> paths)
        {
            var model = AssetDatabase.LoadAssetAtPath<GameObject>(fbxPath);
            var placed = paths.Where(p =>
            {
                var node = model != null ? CollisionHierarchyAnalyzer.Find(model.transform, p) : null;
                return node != null && !OffRoot(model.transform, node);
            }).ToList();
            if (placed.Count != paths.Count) SidecarStore.SetCollisionAtRoot(fbxPath, placed);
            return placed;
        }

        // ── The sidecar change and its consumers ──

        /// <summary>What a sidecar change did to the objects that use the moved meshes; nothing changed while <see cref="changed"/> is false.</summary>
        sealed class Effect
        {
            public bool changed;
            public int moved, prefabs, rootColliders;
        }

        /// <summary>
        /// Sets the sidecar's list to <paramref name="paths"/> and reimports the model, keeping
        /// every object that shows a mesh of <paramref name="tops"/> where it was (CollisionConsumers:
        /// loaded scenes and prefab assets). Refused before anything changes when an object
        /// cannot follow, or changed while the users were read; undone (the list put back and the model reimported)
        /// when one would need a sheared transform. In steps: the users read a scene root or a prefab a step, the
        /// sidecar's change with the import and the scenes' objects one step, for Unity's import cannot be split,
        /// then a prefab a step, a Cancel waiting for the last. Yields the share done.
        /// </summary>
        static IEnumerator<float> ReimportSteps(string fbxPath, List<Transform> tops, List<string> paths, CollisionConsumers.ProjectPrefabs project, Effect effect)
        {
            var model = AssetDatabase.LoadAssetAtPath<GameObject>(fbxPath);
            var before = RootSpace(model, tops);
            var consumers = new CollisionConsumers();
            using (var watch = new ChangeWatch())
            {
                watch.Start();
                using (var scan = consumers.Scanning(fbxPath, model, before.meshes, project))
                    while (scan.MoveNext()) yield return .6f * scan.Current;
                yield return .6f;
                if (watch.Changed)
                {
                    UvtLog.Warn($"[Collision] '{fbxPath}': the sidecar was not changed: something in an open scene or the project changed while its users were read. Run it again.");
                    yield break;
                }
                if (consumers.Refusals.Count > 0)
                {
                    UvtLog.Error($"[Collision] '{fbxPath}': the sidecar was not changed: {string.Join("; ", consumers.Refusals)}.");
                    yield break;
                }
            }
            using var hold = UiJob.HoldCancel();
            var previous = SidecarStore.CollisionAtRoot(fbxPath);
            SidecarStore.SetCollisionAtRoot(fbxPath, paths);
            Import(fbxPath);
            var after = RootSpace(AssetDatabase.LoadAssetAtPath<GameObject>(fbxPath), before.matrices.Keys);
            var problems = consumers.SceneProblems(before.matrices, after);
            if (problems.Count == 0)
            {
                consumers.ApplyToScenes(before.matrices, after);
                using var check = consumers.PrefabProblems(before.matrices, after, problems);
                while (check.MoveNext()) yield return .7f + .15f * check.Current;
            }
            if (problems.Count > 0)
            {
                SidecarStore.SetCollisionAtRoot(fbxPath, previous);
                Import(fbxPath);
                consumers.SetScenesBack();
                UvtLog.Error($"[Collision] '{fbxPath}': the sidecar was put back: {string.Join("; ", problems)}.");
                yield break;
            }
            using (var follow = consumers.ApplyToPrefabs(before.matrices, after))
                while (follow.MoveNext()) yield return .85f + .15f * follow.Current;
            effect.changed = true;
            (effect.moved, effect.prefabs, effect.rootColliders) = (consumers.Moved, consumers.SavedPrefabs, consumers.RootColliders);
        }

        // Each mesh node of the tops: its path and its placement in the root's space, and its mesh.
        static (Dictionary<string, Matrix4x4> matrices, Dictionary<Mesh, string> meshes) RootSpace(GameObject model, IEnumerable<Transform> tops)
        {
            var matrices = new Dictionary<string, Matrix4x4>(StringComparer.Ordinal);
            var meshes = new Dictionary<Mesh, string>();
            var below = new CollisionHierarchyAnalyzer.Paths();
            foreach (var top in tops)
                foreach (var filter in top.GetComponentsInChildren<MeshFilter>(true))
                {
                    if (filter.sharedMesh == null) continue;
                    string path = below.Of(model.transform, filter.transform);
                    matrices[path] = model.transform.worldToLocalMatrix * filter.transform.localToWorldMatrix;
                    meshes[filter.sharedMesh] = path;
                }
            return (matrices, meshes);
        }

        // The same nodes in the reimported model.
        static Dictionary<string, Matrix4x4> RootSpace(GameObject model, IEnumerable<string> paths)
        {
            var matrices = new Dictionary<string, Matrix4x4>(StringComparer.Ordinal);
            if (model == null) return matrices;
            var below = new CollisionHierarchyAnalyzer.Paths();
            foreach (string path in paths)
            {
                var node = below.At(model.transform, path);
                if (node != null) matrices[path] = model.transform.worldToLocalMatrix * node.localToWorldMatrix;
            }
            return matrices;
        }

        // Prefab instances in the loaded scenes are merged with the reimported model as part of the import.
        static void Import(string fbxPath)
            => AssetDatabase.ImportAsset(fbxPath, ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);

        // ── Menu ──

        static IEnumerable<string> SelectedModels() => ModelSelection.Paths(path
            => path.StartsWith("Assets/", StringComparison.Ordinal) && AssetImporter.GetAtPath(path) is ModelImporter, original: true);

        [MenuItem(PlaceMenu, true)]
        [MenuItem(ToolsPlaceMenu, true)]
        static bool CanPlaceSelection() => PostprocessorDefineManager.IsEnabled() && SelectedModels().Any();

        [MenuItem(PlaceMenu, false, 2002)]
        [MenuItem(ToolsPlaceMenu, false, 41)]
        static void PlaceSelection()
        {
            StartPlace(SelectedModels().ToList());
        }

        [MenuItem(ClearMenu, true)]
        [MenuItem(ToolsClearMenu, true)]
        static bool CanClearSelection() => SelectedModels().Any(path => SidecarStore.CollisionAtRoot(path).Count > 0);

        [MenuItem(ClearMenu, false, 2003)]
        [MenuItem(ToolsClearMenu, false, 42)]
        static void ClearSelection()
        {
            StartClear(SelectedModels().ToList());
        }
    }
}
