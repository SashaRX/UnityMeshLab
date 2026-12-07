// MeshStructureConsumers.cs — the objects beyond the edited model that show meshes a Split by
// Material or a Merge Same-Material takes out of the FBX: in the loaded scenes and in the
// prefab assets that use the model (an instance of it, a variant, an unpacked copy saved as a
// prefab), kept bound after the save.
//
// Scan, before the write: every MeshFilter showing a mesh that leaves the file (a split node's,
// a merged-away node's), and every LODGroup holding such a renderer or one of a merge's kept
// mesh, with its slots as object paths. Refused: an object showing a merged-away node's mesh
// where nothing in its scene or prefab shows the node that took the faces in (they would be
// gone there), and a MeshCollider on a merged-away node's mesh (its collision would be lost).
//
// Apply, after the write and its import: an object of an instance of the model needs nothing
// (the import gives it the file's new nodes); any other object that showed a split node's mesh
// becomes the container of the parts, one child per part with the file's mesh, the material
// it showed on that submesh and its renderer settings and static flags (a MeshCollider follows
// onto each part); one that showed a merged-away mesh loses its renderer and filter (the kept
// object shows those faces), and goes when nothing else is on it. Each LODGroup takes the parts
// where the split renderer was and drops the merged-away ones, and its bounds are calculated
// again. A scene object changes with Undo; a prefab asset is saved, a base before the prefabs
// built on it.

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.UnityMeshLab
{
    internal sealed class MeshStructureConsumers
    {
        /// <summary>A split written into the file: the node's mesh leaves it, its parts are new meshes of these names.</summary>
        internal sealed class Split
        {
            public string sourceMesh;
            public readonly List<(string name, int submesh)> parts = new List<(string, int)>();
        }

        // A mesh's role in the save.
        enum Role { None, SplitSource, Absorbed, Kept }

        sealed class Use
        {
            public string path;
            public Role role;
            public int split;
            public bool modelNode;
        }

        sealed class LodSlots
        {
            public string path;
            public List<List<(string path, Role role, int split)>> levels;
        }

        sealed class Root
        {
            public GameObject scene;
            public string prefab;
            public readonly List<Use> uses = new List<Use>();
            public readonly List<LodSlots> lods = new List<LodSlots>();
        }

        const string UndoLabel = "Keep Objects Bound To The Saved FBX";

        readonly string fbxPath;
        readonly List<Split> splits;
        readonly Dictionary<string, Role> roles = new Dictionary<string, Role>(StringComparer.Ordinal);
        readonly Dictionary<string, int> splitOf = new Dictionary<string, int>(StringComparer.Ordinal);
        readonly List<Root> roots = new List<Root>();
        readonly List<string> refusals = new List<string>();

        /// <summary>Why the save must not happen; empty when it may.</summary>
        internal IReadOnlyList<string> Refusals => refusals;

        MeshStructureConsumers(string fbxPath, List<Split> splits, IEnumerable<string> absorbed, IEnumerable<string> kept)
        {
            this.fbxPath = fbxPath;
            this.splits = splits;
            foreach (var name in kept) roles[name] = Role.Kept;
            foreach (var name in absorbed) roles[name] = Role.Absorbed;
            for (int i = 0; i < splits.Count; i++)
            {
                roles[splits[i].sourceMesh] = Role.SplitSource;
                splitOf[splits[i].sourceMesh] = i;
                foreach (var (name, _) in splits[i].parts) roles[name] = Role.Kept;
            }
        }

        /// <summary>The consumers of the meshes the save takes out of <paramref name="fbxPath"/>, before it writes.</summary>
        internal static MeshStructureConsumers Scan(string fbxPath, List<Split> splits, IEnumerable<string> absorbed, IEnumerable<string> kept)
        {
            var consumers = new MeshStructureConsumers(fbxPath, splits, absorbed, kept);
            if (!consumers.roles.Values.Any(r => r == Role.SplitSource || r == Role.Absorbed)) return consumers;
            foreach (var root in CollisionConsumers.LoadedSceneRoots()) consumers.ScanRoot(root, null);
            foreach (string prefab in CollisionConsumers.DependentPrefabs(fbxPath))
                CollisionConsumers.WithContents(prefab, root => { consumers.ScanRoot(root, prefab); return false; });
            return consumers;
        }

        bool IsFileMesh(Mesh mesh) => mesh != null && string.Equals(AssetDatabase.GetAssetPath(mesh), fbxPath, StringComparison.OrdinalIgnoreCase);

        Role RoleOf(Mesh mesh) => IsFileMesh(mesh) && roles.TryGetValue(mesh.name, out var role) ? role : Role.None;

        Role RoleOf(Renderer renderer)
            => renderer is MeshRenderer && renderer.TryGetComponent<MeshFilter>(out var filter) ? RoleOf(filter.sharedMesh) : Role.None;

        void ScanRoot(GameObject gameObject, string prefab)
        {
            var root = new Root { scene = prefab == null ? gameObject : null, prefab = prefab };
            var transform = gameObject.transform;
            string Where(Component c) => prefab == null ? $"'{c.name}'" : $"'{c.name}' in '{prefab}'";
            bool showsKept = gameObject.GetComponentsInChildren<MeshFilter>(true).Any(f => RoleOf(f.sharedMesh) == Role.Kept);
            foreach (var filter in gameObject.GetComponentsInChildren<MeshFilter>(true))
            {
                var role = RoleOf(filter.sharedMesh);
                if (role != Role.SplitSource && role != Role.Absorbed) continue;
                bool modelNode = ModelNode(filter.gameObject);
                if (role == Role.Absorbed && !modelNode && !showsKept)
                    refusals.Add($"{Where(filter)} shows '{filter.sharedMesh.name}', which the merge takes out of the file, and nothing beside it shows the node that takes its faces in");
                root.uses.Add(new Use
                {
                    path = CollisionHierarchyAnalyzer.RelativePath(transform, filter.transform), role = role, modelNode = modelNode,
                    split = role == Role.SplitSource ? splitOf[filter.sharedMesh.name] : -1,
                });
            }
            foreach (var collider in gameObject.GetComponentsInChildren<MeshCollider>(true))
                if (RoleOf(collider.sharedMesh) == Role.Absorbed && !ModelNode(collider.gameObject))
                    refusals.Add($"{Where(collider)} has a MeshCollider using '{collider.sharedMesh.name}', which the merge takes out of the file; give it the kept node's mesh first");
            foreach (var group in gameObject.GetComponentsInChildren<LODGroup>(true))
            {
                var levels = group.GetLODs().Select(lod => (lod.renderers ?? new Renderer[0]).Where(r => r != null)
                    .Select(r => (CollisionHierarchyAnalyzer.RelativePath(transform, r.transform), RoleOf(r), RoleOf(r) == Role.SplitSource ? splitOf[((MeshRenderer)r).GetComponent<MeshFilter>().sharedMesh.name] : -1))
                    .ToList()).ToList();
                if (levels.Any(level => level.Any(slot => slot.Item2 != Role.None)))
                    root.lods.Add(new LodSlots { path = CollisionHierarchyAnalyzer.RelativePath(transform, group.transform), levels = levels });
            }
            if (root.uses.Count > 0 || root.lods.Count > 0) roots.Add(root);
        }

        // An object of an instance of the model: the import gives it the file's nodes.
        bool ModelNode(GameObject gameObject)
        {
            if (!PrefabUtility.IsPartOfPrefabInstance(gameObject)) return false;
            var source = PrefabUtility.GetCorrespondingObjectFromOriginalSource(gameObject);
            return source != null && string.Equals(AssetDatabase.GetAssetPath(source), fbxPath, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// After the write and its import: binds every scanned object to the file's new meshes and
        /// fixes the LODGroups. Returns how many scene objects and prefab assets changed.
        /// </summary>
        internal (int sceneObjects, int prefabs) Apply()
        {
            if (roots.Count == 0) return (0, 0);
            var meshes = AssetDatabase.LoadAllAssetsAtPath(fbxPath).OfType<Mesh>().ToList();
            var model = AssetDatabase.LoadAssetAtPath<GameObject>(fbxPath);
            int sceneObjects = 0, prefabs = 0;
            foreach (var root in roots)
            {
                if (root.prefab == null)
                {
                    if (root.scene == null) continue;
                    int changed = ApplyRoot(root, root.scene, meshes, model, true);
                    if (changed > 0) { sceneObjects += changed; EditorSceneManagerMarkDirty(root.scene.scene); }
                    continue;
                }
                if (CollisionConsumers.WithContents(root.prefab, contents => ApplyRoot(root, contents, meshes, model, false) > 0)) prefabs++;
            }
            if (sceneObjects + prefabs > 0)
                UvtLog.Info($"[FBX Export] Kept bound to '{System.IO.Path.GetFileName(fbxPath)}': {sceneObjects} scene object(s), {prefabs} prefab asset(s).");
            return (sceneObjects, prefabs);
        }

        static void EditorSceneManagerMarkDirty(Scene scene)
        {
            if (scene.IsValid()) UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(scene);
        }

        int ApplyRoot(Root root, GameObject gameObject, List<Mesh> meshes, GameObject model, bool undo)
        {
            int changed = 0;
            var transform = gameObject.transform;
            // A split object's renderer path → the renderers that took its place.
            var replaced = new Dictionary<string, List<Renderer>>(StringComparer.Ordinal);
            foreach (var use in root.uses)
            {
                if (use.modelNode) continue;
                var node = CollisionHierarchyAnalyzer.Find(transform, use.path);
                if (node == null || !node.TryGetComponent<MeshFilter>(out var filter) || filter.sharedMesh != null) continue;
                if (use.role == Role.SplitSource)
                {
                    var parts = SplitInto(node, splits[use.split], meshes, model, undo);
                    if (parts.Count > 0) { replaced[use.path] = parts; changed++; }
                }
                else if (use.role == Role.Absorbed)
                {
                    RemoveRendering(node.gameObject, undo);
                    changed++;
                }
            }
            foreach (var slots in root.lods)
            {
                var groupNode = CollisionHierarchyAnalyzer.Find(transform, slots.path);
                if (groupNode == null || !groupNode.TryGetComponent<LODGroup>(out var group)) continue;
                if (Rebind(group, slots, transform, replaced, undo)) changed++;
            }
            return changed;
        }

        // The object becomes the container of the split's parts: one child per part.
        List<Renderer> SplitInto(Transform node, Split split, List<Mesh> meshes, GameObject model, bool undo)
        {
            var created = new List<Renderer>();
            node.TryGetComponent<MeshRenderer>(out var source);
            var materials = source != null ? source.sharedMaterials : new Material[0];
            node.TryGetComponent<MeshCollider>(out var collider);
            var flags = GameObjectUtility.GetStaticEditorFlags(node.gameObject);
            foreach (var (name, submesh) in split.parts)
            {
                var mesh = meshes.Where(m => m.name == name).ToList();
                if (mesh.Count != 1) continue;
                var part = new GameObject(name);
                if (undo) Undo.RegisterCreatedObjectUndo(part, UndoLabel);
                part.transform.SetParent(node, false);
                part.layer = node.gameObject.layer;
                GameObjectUtility.SetStaticEditorFlags(part, flags);
                part.AddComponent<MeshFilter>().sharedMesh = mesh[0];
                var renderer = part.AddComponent<MeshRenderer>();
                if (source != null) RendererSettings.Copy(source, renderer, includeMaterials: false);
                renderer.sharedMaterial = submesh < materials.Length && materials[submesh] != null ? materials[submesh] : ModelMaterial(model, name);
                if (collider != null)
                {
                    var partCollider = part.AddComponent<MeshCollider>();
                    partCollider.sharedMesh = mesh[0];
                    partCollider.convex = collider.convex;
                    partCollider.isTrigger = collider.isTrigger;
                    partCollider.sharedMaterial = collider.sharedMaterial;
                }
                created.Add(renderer);
            }
            if (created.Count == 0) return created;
            if (collider != null && (collider.sharedMesh == null)) Remove(collider, undo);
            RemoveRendering(node.gameObject, undo, keepObject: true);
            return created;
        }

        static Material ModelMaterial(GameObject model, string name)
            => model != null ? model.GetComponentsInChildren<MeshRenderer>(true).FirstOrDefault(r => r.name == name)?.sharedMaterial : null;

        static void RemoveRendering(GameObject gameObject, bool undo, bool keepObject = false)
        {
            if (gameObject.TryGetComponent<MeshRenderer>(out var renderer)) Remove(renderer, undo);
            if (gameObject.TryGetComponent<MeshFilter>(out var filter)) Remove(filter, undo);
            if (keepObject || gameObject.transform.childCount > 0 || gameObject.GetComponents<Component>().Length > 1) return;
            if (PrefabUtility.IsPartOfPrefabInstance(gameObject)) return;
            if (undo) Undo.DestroyObjectImmediate(gameObject);
            else UnityEngine.Object.DestroyImmediate(gameObject);
        }

        static void Remove(Component component, bool undo)
        {
            if (undo) Undo.DestroyObjectImmediate(component);
            else UnityEngine.Object.DestroyImmediate(component, true);
        }

        // Each level as scanned: a split renderer gives its place to the parts (made here, or the
        // model's nodes the import put under it or beside it), a merged-away one is dropped, the
        // others stay. Bounds follow the meshes.
        bool Rebind(LODGroup group, LodSlots slots, Transform root, Dictionary<string, List<Renderer>> replaced, bool undo)
        {
            var lods = group.GetLODs();
            bool changed = false;
            for (int level = 0; level < lods.Length && level < slots.levels.Count; level++)
            {
                var renderers = new List<Renderer>();
                foreach (var (path, role, split) in slots.levels[level])
                {
                    if (role == Role.Absorbed) continue;
                    if (role == Role.SplitSource)
                    {
                        renderers.AddRange(replaced.TryGetValue(path, out var made) ? made : ImportedParts(root, path, splits[split]));
                        continue;
                    }
                    var node = CollisionHierarchyAnalyzer.Find(root, path);
                    if (node != null && node.TryGetComponent<Renderer>(out var renderer)) renderers.Add(renderer);
                }
                // Renderers the level held that the scan did not list (none of the save's) stay too.
                foreach (var r in lods[level].renderers ?? new Renderer[0])
                    if (r != null && !renderers.Contains(r) && RoleOf(r) == Role.None && !slots.levels[level].Exists(s => s.path == CollisionHierarchyAnalyzer.RelativePath(root, r.transform)))
                        renderers.Add(r);
                var now = renderers.Distinct().ToArray();
                if (lods[level].renderers != null && now.SequenceEqual(lods[level].renderers)) continue;
                lods[level].renderers = now;
                changed = true;
            }
            if (undo) Undo.RecordObject(group, UndoLabel);
            if (changed) group.SetLODs(lods);
            group.RecalculateBounds();
            if (PrefabUtility.IsPartOfPrefabInstance(group)) PrefabUtility.RecordPrefabInstancePropertyModifications(group);
            return true;
        }

        // The parts the import placed for a split node of an instance of the model: its children of
        // the parts' names (the node stayed as their container), else its former siblings of them.
        static List<Renderer> ImportedParts(Transform root, string path, Split split)
        {
            var found = new List<Renderer>();
            var node = CollisionHierarchyAnalyzer.Find(root, path);
            int slash = path.LastIndexOf('/');
            var parent = node != null ? node : slash < 0 ? root : CollisionHierarchyAnalyzer.Find(root, path.Substring(0, slash));
            if (parent == null) return found;
            foreach (var (name, _) in split.parts)
            {
                var child = parent.Find(name);
                if (child == null && node != null && node.parent != null) child = node.parent.Find(name);
                if (child != null && child.TryGetComponent<MeshRenderer>(out var renderer)) found.Add(renderer);
            }
            return found;
        }
    }
}
