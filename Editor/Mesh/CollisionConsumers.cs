// CollisionConsumers.cs — the objects that show or collide with collision meshes about to move
// into the model root's space (FbxCollisionPlacement bakes them into the FBX,
// CollisionRootPlacement on import through the sidecar): in the loaded scenes, and in the
// prefab assets that use the model (an unpacked copy saved as a prefab, e.g. by Variant
// Export, keeps its own transforms just as one in a scene does).
//
// Scan, before the change: each object showing a moving mesh, with its placement, and why the
// change must be refused — the object has child objects of its own (they would move with it),
// or a MeshCollider uses a moving mesh away from its node (its collision would move; on the
// root of an instance of the model it lands where the model shows the node, the point of the
// change). Problems: an object a Transform cannot keep in place (it would need shear). Apply,
// after the change: each object takes the local transform that keeps its mesh where it was,
// a scene object with Undo, a prefab asset saved.

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.UnityMeshLab
{
    internal sealed class CollisionConsumers
    {
        // Scene objects, and per prefab asset its objects by path below the prefab's root (the
        // contents are loaded again for each pass); each with its old placement, as scanned (for a
        // prefab, in its contents: a root a saved base has already moved is not moved again), and
        // the path of the model node whose mesh it shows.
        readonly List<(Transform node, Matrix4x4 world, string path)> scene = new List<(Transform, Matrix4x4, string)>();
        // In the order they were scanned: a base before the prefabs built on it.
        readonly List<KeyValuePair<string, List<(string node, Matrix4x4 world, string path)>>> prefabs
            = new List<KeyValuePair<string, List<(string, Matrix4x4, string)>>>();
        readonly List<string> refusals = new List<string>();

        /// <summary>Why the change must not happen; empty when it may.</summary>
        internal IReadOnlyList<string> Refusals => refusals;

        /// <summary>MeshColliders on the root of an instance of the model using a moving mesh: they follow their node.</summary>
        internal int RootColliders { get; private set; }

        /// <summary>
        /// The consumers of <paramref name="meshes"/> (each mesh with the path of its node in the
        /// model at <paramref name="fbxPath"/>), before they move.
        /// </summary>
        internal static CollisionConsumers Scan(string fbxPath, GameObject model, Dictionary<Mesh, string> meshes)
        {
            var consumers = new CollisionConsumers();
            foreach (var root in LoadedSceneRoots()) consumers.ScanRoot(root, null, model, meshes);
            foreach (string prefab in DependentPrefabs(fbxPath))
                WithContents(prefab, root => { consumers.ScanRoot(root, prefab, model, meshes); return false; });
            return consumers;
        }

        void ScanRoot(GameObject root, string prefab, GameObject model, Dictionary<Mesh, string> meshes)
        {
            foreach (var filter in root.GetComponentsInChildren<MeshFilter>(true))
            {
                if (filter.sharedMesh == null || !meshes.TryGetValue(filter.sharedMesh, out string path)) continue;
                var node = filter.transform;
                if (node.childCount > 0)
                    refusals.Add($"{Where(filter, prefab)} has child objects of its own, which would move with '{filter.sharedMesh.name}'");
                else if (prefab == null)
                    scene.Add((node, node.localToWorldMatrix, path));
                else
                    Uses(prefab).Add((CollisionHierarchyAnalyzer.RelativePath(root.transform, node), node.localToWorldMatrix, path));
            }
            foreach (var collider in root.GetComponentsInChildren<MeshCollider>(true))
            {
                var follow = Follow(collider, meshes.ContainsKey, model);
                if (follow == ColliderFollow.OnModelRoot) RootColliders++;
                else if (follow == ColliderFollow.Moves)
                    refusals.Add($"{Where(collider, prefab)} has a MeshCollider using '{collider.sharedMesh.name}' away from its node; moving that mesh "
                        + "into the root's space would move this collision (give the node its own collider, or clear this one)");
            }
        }

        List<(string, Matrix4x4, string)> Uses(string prefab)
        {
            int at = prefabs.FindIndex(p => p.Key == prefab);
            if (at >= 0) return prefabs[at].Value;
            var uses = new List<(string, Matrix4x4, string)>();
            prefabs.Add(new KeyValuePair<string, List<(string, Matrix4x4, string)>>(prefab, uses));
            return uses;
        }

        static string Where(Component component, string prefab) => prefab == null ? $"'{component.name}'" : $"'{component.name}' in '{prefab}'";

        /// <summary>
        /// The objects a Transform cannot keep in place when their nodes go from
        /// <paramref name="before"/> to <paramref name="after"/> (placements in the root's space by node path).
        /// </summary>
        internal List<string> Problems(Dictionary<string, Matrix4x4> before, Dictionary<string, Matrix4x4> after)
        {
            var problems = new List<string>();
            foreach (var (node, local) in SceneLocals(before, after))
                if (!IsTrs(local)) problems.Add($"'{node.name}' would need a sheared transform to keep its collision where it was");
            foreach (var prefab in prefabs)
                WithContents(prefab.Key, root =>
                {
                    foreach (var (node, local) in PrefabLocals(root, prefab.Value, before, after))
                        if (!IsTrs(local)) problems.Add($"'{node.name}' in '{prefab.Key}' would need a sheared transform to keep its collision where it was");
                    return false;
                });
            return problems;
        }

        /// <summary>
        /// Gives each object the local transform that keeps its mesh where it was: a scene object
        /// with Undo, a prefab asset saved. An object already there (one that follows the model) is
        /// left alone. Returns how many scene objects moved and how many prefab assets were saved.
        /// </summary>
        internal (int moved, int prefabs) Apply(Dictionary<string, Matrix4x4> before, Dictionary<string, Matrix4x4> after)
        {
            int moved = 0, saved = 0;
            foreach (var (node, local) in SceneLocals(before, after))
                if (Set(node, local, true)) moved++;
            foreach (var prefab in prefabs)
            {
                bool changed = WithContents(prefab.Key, root =>
                {
                    bool any = false;
                    foreach (var (node, local) in PrefabLocals(root, prefab.Value, before, after))
                        any |= Set(node, local, false);
                    return any;
                });
                if (changed) saved++;
            }
            return (moved, saved);
        }

        IEnumerable<(Transform node, Matrix4x4 local)> SceneLocals(Dictionary<string, Matrix4x4> before, Dictionary<string, Matrix4x4> after)
        {
            foreach (var (node, world, path) in scene)
                if (node != null && after.TryGetValue(path, out var placed))
                    yield return (node, UnderParent(node, world * before[path].inverse * placed));
        }

        static IEnumerable<(Transform node, Matrix4x4 local)> PrefabLocals(GameObject root, List<(string node, Matrix4x4 world, string path)> uses,
            Dictionary<string, Matrix4x4> before, Dictionary<string, Matrix4x4> after)
        {
            foreach (var (nodePath, world, path) in uses)
            {
                var node = CollisionHierarchyAnalyzer.Find(root.transform, nodePath);
                if (node != null && after.TryGetValue(path, out var placed))
                    yield return (node, UnderParent(node, world * before[path].inverse * placed));
            }
        }

        // The mesh moved from its node's old placement to the new one, so the object keeps it where
        // it was at its old placement less that move, under its parent as it is now.
        static Matrix4x4 UnderParent(Transform node, Matrix4x4 world) => node.parent != null ? node.parent.worldToLocalMatrix * world : world;

        static bool Set(Transform node, Matrix4x4 local, bool undo)
        {
            if (SameMatrix(Local(node), local)) return false;
            if (undo) Undo.RecordObject(node, "Keep Collision in Place");
            node.localPosition = local.GetColumn(3);
            node.localRotation = local.rotation;
            node.localScale = local.lossyScale;
            if (PrefabUtility.IsPartOfPrefabInstance(node)) PrefabUtility.RecordPrefabInstancePropertyModifications(node);
            return true;
        }

        // ── Where the consumers are ──

        /// <summary>The roots of every loaded scene (inactive objects are under them too).</summary>
        internal static IEnumerable<GameObject> LoadedSceneRoots()
        {
            for (int s = 0; s < SceneManager.sceneCount; s++)
            {
                var scene = SceneManager.GetSceneAt(s);
                if (!scene.isLoaded) continue;
                foreach (var root in scene.GetRootGameObjects()) yield return root;
            }
        }

        /// <summary>
        /// The project's prefab assets that use the model at <paramref name="fbxPath"/>, directly (its
        /// meshes, or an instance of it) or through another prefab (a variant of one that does), a
        /// base before the prefabs built on it: a prefab that follows its base needs nothing once
        /// the base is saved.
        /// </summary>
        internal static IEnumerable<string> DependentPrefabs(string fbxPath)
        {
            var found = new List<string>();
            var walk = DependentPrefabs(fbxPath, found);
            while (walk.MoveNext()) { /* each step does its work */ }
            return found;
        }

        /// <summary>
        /// <see cref="DependentPrefabs(string)"/> in steps, a prefab a step, for a <c>UiJob</c>'s slices:
        /// yields the share of the project's prefabs looked at; <paramref name="found"/> holds the list,
        /// in order, once it is over. Each asset's direct dependencies are read once and remembered
        /// (a recursive read per prefab took minutes in a large project); who reaches the model is then
        /// walked back from it, so a cycle among the assets leaves nobody out.
        /// </summary>
        internal static IEnumerator<float> DependentPrefabs(string fbxPath, List<string> found)
        {
            found.Clear();
            var paths = AssetDatabase.FindAssets("t:Prefab", new[] { "Assets" })
                .Select(AssetDatabase.GUIDToAssetPath)
                .Distinct(StringComparer.Ordinal)
                .ToList();
            // The graph of direct dependencies under every prefab, each asset read once.
            var graph = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
            var pending = new Stack<string>();
            for (int i = 0; i < paths.Count; i++)
            {
                pending.Push(paths[i]);
                while (pending.Count > 0)
                {
                    string at = pending.Pop();
                    if (graph.ContainsKey(at) || string.Equals(at, fbxPath, StringComparison.OrdinalIgnoreCase)) continue;
                    var direct = at.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) ? Array.Empty<string>()
                        : AssetDatabase.GetDependencies(at, false).Where(d => !string.Equals(d, at, StringComparison.OrdinalIgnoreCase)).ToArray();
                    graph[at] = direct;
                    foreach (string d in direct) pending.Push(d);
                }
                yield return .9f * (i + 1) / paths.Count;
            }
            // Who reaches the model, walked back from it (a cycle among the assets changes nothing).
            var users = UsersOf(fbxPath, graph);
            var prefabUsers = paths.Where(users.Contains).ToList();
            // A base before what is built on it: ordered by how many other using prefabs each reaches.
            var below = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (string prefab in prefabUsers)
                below[prefab] = Reached(prefab, graph).Count(d => d != prefab && d.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase) && users.Contains(d));
            found.AddRange(prefabUsers.OrderBy(p => below[p]).ThenBy(p => p, StringComparer.Ordinal));
            yield return 1f;
        }

        static HashSet<string> UsersOf(string fbxPath, Dictionary<string, string[]> graph)
        {
            var back = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in graph)
                foreach (string d in entry.Value)
                {
                    if (!back.TryGetValue(d, out var list)) back[d] = list = new List<string>();
                    list.Add(entry.Key);
                }
            var users = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var queue = new Queue<string>();
            queue.Enqueue(fbxPath);
            while (queue.Count > 0)
                if (back.TryGetValue(queue.Dequeue(), out var list))
                    foreach (string user in list)
                        if (users.Add(user)) queue.Enqueue(user);
            return users;
        }

        static HashSet<string> Reached(string from, Dictionary<string, string[]> graph)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { from };
            var pending = new Stack<string>();
            pending.Push(from);
            while (pending.Count > 0)
                if (graph.TryGetValue(pending.Pop(), out var direct))
                    foreach (string d in direct)
                        if (seen.Add(d)) pending.Push(d);
            return seen;
        }

        // Loads the prefab's contents, runs work on them and saves them when it reports a change.
        // True when they were changed and saved.
        internal static bool WithContents(string prefab, Func<GameObject, bool> work) => WithContents(prefab, work, out _);

        // As above; failed says the work changed them but the save did not succeed.
        internal static bool WithContents(string prefab, Func<GameObject, bool> work, out bool failed)
        {
            failed = false;
            var root = PrefabUtility.LoadPrefabContents(prefab);
            try
            {
                if (!work(root)) return false;
                PrefabUtility.SaveAsPrefabAsset(root, prefab, out bool success);
                if (!success) UvtLog.Error($"'{prefab}' could not be saved.");
                failed = !success;
                return success;
            }
            finally { PrefabUtility.UnloadPrefabContents(root); }
        }

        // ── Colliders ──

        enum ColliderFollow { Unaffected, WithItsObject, OnModelRoot, Moves }

        static ColliderFollow Follow(MeshCollider collider, Func<Mesh, bool> moving, GameObject model)
        {
            var mesh = collider.sharedMesh;
            if (mesh == null || !moving(mesh)) return ColliderFollow.Unaffected;
            if (collider.TryGetComponent(out MeshFilter filter) && filter.sharedMesh == mesh) return ColliderFollow.WithItsObject;
            return model != null && PrefabUtility.GetCorrespondingObjectFromOriginalSource(collider.gameObject) == model
                ? ColliderFollow.OnModelRoot
                : ColliderFollow.Moves;
        }

        // ── Matrices ──

        internal static Matrix4x4 Local(Transform t) => Matrix4x4.TRS(t.localPosition, t.localRotation, t.localScale);

        /// <summary>Whether a Transform's position, rotation and scale can hold <paramref name="m"/>: it has no shear.</summary>
        internal static bool IsTrs(Matrix4x4 m) => SameMatrix(Matrix4x4.TRS(m.GetColumn(3), m.rotation, m.lossyScale), m, 1e-4f);

        /// <summary>Entry by entry, within the tolerance relative to the entry's size (at least 1).</summary>
        internal static bool SameMatrix(Matrix4x4 a, Matrix4x4 b, float tolerance = 1e-5f)
        {
            for (int i = 0; i < 16; i++)
                if (Mathf.Abs(a[i] - b[i]) > tolerance * Mathf.Max(1f, Mathf.Abs(b[i]))) return false;
            return true;
        }
    }
}
