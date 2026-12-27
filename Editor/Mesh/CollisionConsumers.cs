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
//
// Each has a form in steps for a UiJob's slices (Scanning, PrefabProblems, ApplyToPrefabs: a prefab a step), which the call
// in one piece runs out. ProjectPrefabs reads what the project's prefabs are made of once for a job over several models.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.MeshLab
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
        // The scene objects moved, each with the transform it had and the one it was given.
        readonly List<((Transform node, Vector3 position, Quaternion rotation, Vector3 scale) had, Matrix4x4 given)> moved
            = new List<((Transform, Vector3, Quaternion, Vector3), Matrix4x4)>();
        // Each prefab's file as it stood when it was read.
        readonly Dictionary<string, DateTime> stamps = new Dictionary<string, DateTime>(StringComparer.Ordinal);

        static DateTime Stamp(string prefab) => File.GetLastWriteTimeUtc(prefab);

        // Open in Prefab Mode with changes that are not saved yet: its file written now would go under them.
        internal static bool EditedInPrefabMode(string prefab)
        {
            var stage = PrefabStageUtility.GetCurrentPrefabStage();
            return stage != null && stage.scene.isDirty && string.Equals(stage.assetPath, prefab, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Why the change must not happen; empty when it may.</summary>
        internal IReadOnlyList<string> Refusals => refusals;

        /// <summary>MeshColliders on the root of an instance of the model using a moving mesh: they follow their node.</summary>
        internal int RootColliders { get; private set; }

        /// <summary>How many scene objects were moved to keep their mesh in place.</summary>
        internal int Moved => moved.Count;

        /// <summary>How many prefab assets were saved with their objects kept in place.</summary>
        internal int SavedPrefabs { get; private set; }

        /// <summary>
        /// The consumers of <paramref name="meshes"/> (each mesh with the path of its node in the
        /// model at <paramref name="fbxPath"/>), before they move.
        /// </summary>
        internal static CollisionConsumers Scan(string fbxPath, GameObject model, Dictionary<Mesh, string> meshes)
        {
            var consumers = new CollisionConsumers();
            UiJob.RunToEnd(consumers.Scanning(fbxPath, model, meshes, new ProjectPrefabs()));
            return consumers;
        }

        /// <summary>
        /// <see cref="Scan"/> in steps: a scene root a step, the project's prefabs an asset a step where
        /// <paramref name="project"/> does not hold them yet, then a prefab that uses the model a step. Yields the share done.
        /// </summary>
        internal IEnumerator<float> Scanning(string fbxPath, GameObject model, Dictionary<Mesh, string> meshes, ProjectPrefabs project)
        {
            var roots = LoadedSceneRoots().ToList();
            for (int r = 0; r < roots.Count; r++)
            {
                if (roots[r] != null) ScanRoot(roots[r], null, model, meshes);
                yield return .1f * (r + 1) / roots.Count;
            }
            using (var reading = project.Reading())
                while (reading.MoveNext()) yield return .1f + .6f * reading.Current;
            var users = project.UsersOf(fbxPath);
            for (int p = 0; p < users.Count; p++)
            {
                stamps[users[p]] = Stamp(users[p]);
                WithContents(users[p], root => { ScanRoot(root, users[p], model, meshes); return false; });
                yield return .7f + .3f * (p + 1) / users.Count;
            }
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
            var problems = SceneProblems(before, after);
            UiJob.RunToEnd(PrefabProblems(before, after, problems));
            return problems;
        }

        /// <summary><see cref="Problems"/> of the objects in the loaded scenes.</summary>
        internal List<string> SceneProblems(Dictionary<string, Matrix4x4> before, Dictionary<string, Matrix4x4> after)
            => SceneLocals(before, after).Where(l => !IsTrs(l.local)).Select(l => Sheared($"'{l.node.name}'")).ToList();

        /// <summary><see cref="Problems"/> of the objects in prefab assets, added to <paramref name="problems"/>, a prefab a step. Yields the share done.</summary>
        internal IEnumerator<float> PrefabProblems(Dictionary<string, Matrix4x4> before, Dictionary<string, Matrix4x4> after, List<string> problems)
        {
            for (int p = 0; p < prefabs.Count; p++)
            {
                var (path, uses) = (prefabs[p].Key, prefabs[p].Value);
                WithContents(path, root =>
                {
                    foreach (var (node, local) in PrefabLocals(root, uses, before, after))
                        if (!IsTrs(local)) problems.Add(Sheared($"'{node.name}' in '{path}'"));
                    return false;
                });
                yield return (float)(p + 1) / prefabs.Count;
            }
        }

        static string Sheared(string where) => $"{where} would need a sheared transform to keep its collision where it was";

        /// <summary>
        /// Gives each object the local transform that keeps its mesh where it was: a scene object
        /// with Undo, a prefab asset saved. An object already there (one that follows the model) is
        /// left alone. Returns how many scene objects moved and how many prefab assets were saved.
        /// </summary>
        internal (int moved, int prefabs) Apply(Dictionary<string, Matrix4x4> before, Dictionary<string, Matrix4x4> after)
        {
            ApplyToScenes(before, after);
            UiJob.RunToEnd(ApplyToPrefabs(before, after));
            return (Moved, SavedPrefabs);
        }

        /// <summary><see cref="Apply"/> for the objects in the loaded scenes: at once, so that no scene is drawn with one out of place.</summary>
        internal void ApplyToScenes(Dictionary<string, Matrix4x4> before, Dictionary<string, Matrix4x4> after)
        {
            foreach (var (node, local) in SceneLocals(before, after))
            {
                var had = (node, node.localPosition, node.localRotation, node.localScale);
                if (Set(node, local, true)) moved.Add((had, Local(node)));
            }
        }

        /// <summary><see cref="Apply"/> for the prefab assets, a prefab a step. Yields the share done.</summary>
        internal IEnumerator<float> ApplyToPrefabs(Dictionary<string, Matrix4x4> before, Dictionary<string, Matrix4x4> after)
        {
            for (int p = 0; p < prefabs.Count; p++)
            {
                var (path, uses) = (prefabs[p].Key, prefabs[p].Value);
                // Saved by someone since it was read (the editor runs between the steps): the places read would go over that change.
                if (!Stamp(path).Equals(stamps[path]) || EditedInPrefabMode(path))
                {
                    UvtLog.Warn($"[Collision] '{path}' was changed while the collision was moved and is left as it is: check that its collision stands where it did.");
                    yield return (float)(p + 1) / prefabs.Count;
                    continue;
                }
                bool changed = WithContents(path, root =>
                {
                    bool any = false;
                    foreach (var (node, local) in PrefabLocals(root, uses, before, after))
                        any |= Set(node, local, false);
                    return any;
                });
                if (changed) SavedPrefabs++;
                yield return (float)(p + 1) / prefabs.Count;
            }
        }

        /// <summary>
        /// The objects <see cref="ApplyToScenes"/> moved, back at the transforms they had: the meshes did not move after all.
        /// One moved again since, by the user, stays there.
        /// </summary>
        internal void SetScenesBack()
        {
            foreach (var ((node, position, rotation, scale), given) in moved)
            {
                if (node == null) continue;
                if (SameMatrix(Local(node), given)) Set(node, position, rotation, scale, true);
                else UvtLog.Warn($"[Collision] '{node.name}' was moved meanwhile and is left where it stands: check its collision.");
            }
            moved.Clear();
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
            Set(node, local.GetColumn(3), local.rotation, local.lossyScale, undo);
            return true;
        }

        static void Set(Transform node, Vector3 position, Quaternion rotation, Vector3 scale, bool undo)
        {
            if (undo) Undo.RecordObject(node, "Keep Collision in Place");
            node.localPosition = position;
            node.localRotation = rotation;
            node.localScale = scale;
            if (PrefabUtility.IsPartOfPrefabInstance(node)) PrefabUtility.RecordPrefabInstancePropertyModifications(node);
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
            UiJob.RunToEnd(DependentPrefabs(fbxPath, found));
            return found;
        }

        /// <summary>
        /// <see cref="DependentPrefabs(string)"/> in steps for a <c>UiJob</c>'s slices, an asset a step: yields the share
        /// of the project's prefabs looked at; <paramref name="found"/> holds the list, in order, once it is over.
        /// </summary>
        internal static IEnumerator<float> DependentPrefabs(string fbxPath, List<string> found)
        {
            found.Clear();
            var project = new ProjectPrefabs();
            using (var reading = project.Reading())
                while (reading.MoveNext()) yield return .9f * reading.Current;
            found.AddRange(project.UsersOf(fbxPath));
            yield return 1f;
        }

        /// <summary>
        /// The project's prefabs with what each asset they reach uses directly, read once and asked for each model which
        /// prefabs use it. Each asset is read once and remembered (a recursive read per prefab took minutes in a large
        /// project); who reaches a model is walked back from it, so a cycle among the assets leaves nobody out.
        /// </summary>
        internal sealed class ProjectPrefabs : IDisposable
        {
            readonly Func<IEnumerable<string>> find;
            readonly Func<string, IEnumerable<string>> usedDirectly;
            // Null until all are read.
            List<string> paths;
            readonly Dictionary<string, List<string>> graph = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            readonly Dictionary<string, List<string>> usersDirectly = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

            internal ProjectPrefabs() : this(
                () => AssetDatabase.FindAssets("t:Prefab", new[] { "Assets" }).Select(AssetDatabase.GUIDToAssetPath),
                at => at.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) ? Array.Empty<string>() : AssetDatabase.GetDependencies(at, false)) { }

            /// <summary>Over prefabs and direct dependencies of the caller's (a test's).</summary>
            internal ProjectPrefabs(Func<IEnumerable<string>> find, Func<string, IEnumerable<string>> usedDirectly)
            {
                this.find = find;
                this.usedDirectly = usedDirectly;
            }

            // The prefabs changed since they were read, true for one that still stands.
            readonly Dictionary<string, bool> changed = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            // Those a Reading read again, until TakeReadAgain.
            readonly HashSet<string> readAgain = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            /// <summary>Whether a prefab changed since the last <see cref="Reading"/>.</summary>
            internal bool HasChanged => changed.Count > 0;

            /// <summary>From here on until <see cref="Dispose"/>, a prefab made, changed or deleted is read again by the next <see cref="Reading"/>.</summary>
            internal void WatchProject() => ChangeWatch.PrefabsChanged += Changed;

            public void Dispose() => ChangeWatch.PrefabsChanged -= Changed;

            internal void Changed(IReadOnlyList<string> present, IReadOnlyList<string> gone)
            {
                foreach (string path in gone) changed[path] = false;
                foreach (string path in present) changed[path] = true;
            }

            /// <summary>Reads them, an asset a step; once they are read, only those changed since. Yields the share done.</summary>
            internal IEnumerator<float> Reading()
            {
                if (paths != null)
                {
                    using var again = ReadingChanged();
                    while (again.MoveNext()) yield return again.Current;
                    yield break;
                }
                Forget();
                var found = find().Distinct(StringComparer.Ordinal).ToList();
                var pending = new Stack<string>();
                for (int i = 0; i < found.Count; i++)
                {
                    pending.Push(found[i]);
                    while (TakeNext(pending)) yield return (float)i / found.Count;
                }
                paths = found;
            }

            IEnumerator<float> ReadingChanged()
            {
                var pending = new Stack<string>();
                int done = 0;
                while (changed.Count > 0)
                {
                    done++;
                    var (path, stands) = (changed.First().Key, changed.First().Value);
                    changed.Remove(path);
                    readAgain.Add(path);
                    paths.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
                    if (graph.TryGetValue(path, out var direct))
                        foreach (string d in direct) usersDirectly[d].Remove(path);
                    graph.Remove(path);
                    if (!stands) continue;
                    paths.Add(path);
                    pending.Push(path);
                    while (TakeNext(pending)) yield return (float)done / (done + changed.Count);
                }
            }

            // Reads the next asset not read yet; false when none is left.
            bool TakeNext(Stack<string> pending)
            {
                while (pending.Count > 0)
                {
                    string at = pending.Pop();
                    if (graph.ContainsKey(at)) continue;
                    Take(at, pending);
                    return true;
                }
                return false;
            }

            void Take(string at, Stack<string> pending)
            {
                var direct = usedDirectly(at).Where(d => !string.Equals(d, at, StringComparison.OrdinalIgnoreCase)).ToList();
                graph[at] = direct;
                foreach (string d in direct)
                {
                    pending.Push(d);
                    if (!usersDirectly.TryGetValue(d, out var list)) usersDirectly[d] = list = new List<string>();
                    list.Add(at);
                }
            }

            // What a reading left half done took is read again.
            void Forget()
            {
                changed.Clear();
                readAgain.Clear();
                graph.Clear();
                usersDirectly.Clear();
            }

            /// <summary>The prefabs read again since this was asked last, those deleted too, with every asset that holds one of them.</summary>
            internal HashSet<string> TakeReadAgain()
            {
                var touched = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string path in readAgain) touched.UnionWith(Reached(path, usersDirectly, null));
                readAgain.Clear();
                return touched;
            }

            /// <summary>The prefabs that use the model at <paramref name="fbxPath"/>, a base before what is built on it: ordered by how many other using prefabs each reaches.</summary>
            internal List<string> UsersOf(string fbxPath)
            {
                var users = Reached(fbxPath, usersDirectly, null);
                users.Remove(fbxPath);
                var prefabUsers = paths.Where(users.Contains).ToList();
                var below = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                foreach (string prefab in prefabUsers)
                    below[prefab] = Reached(prefab, graph, fbxPath).Count(d => d != prefab && d.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase) && users.Contains(d));
                return prefabUsers.OrderBy(p => below[p]).ThenBy(p => p, StringComparer.Ordinal).ToList();
            }

            // Every asset reached from one along the links, itself among them; what lies behind `last` is not looked at.
            static HashSet<string> Reached(string from, Dictionary<string, List<string>> links, string last)
            {
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { from };
                var pending = new Stack<string>();
                pending.Push(from);
                while (pending.Count > 0)
                {
                    string at = pending.Pop();
                    if (string.Equals(at, last, StringComparison.OrdinalIgnoreCase) || !links.TryGetValue(at, out var next)) continue;
                    foreach (string asset in next)
                        if (seen.Add(asset)) pending.Push(asset);
                }
                return seen;
            }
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
