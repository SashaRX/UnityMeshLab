// PivotConsumers.cs — the objects that show a model whose pivot moves (PivotMove), kept in place.
//
// After the move every mesh of the model lies -P from where it lay against the model's root (P the
// new pivot in the model root's space). Each instance's root moves by its shift S (P, or where P's
// point of the geometry stands in an instance that places the reference mesh node otherwise), and
// each mesh node it places otherwise than the model takes the rest in its position (KeepNodes). Every
// level (the scenes, each prefab asset holding the model; a variant's own root excepted, placed by
// whoever uses it) pins these values; Apply sets only those its saved bases did not already give.
// Every instance is checked before the write: its mesh nodes show the model's meshes, and nothing
// added to it shows one of them, no collider would part from them; otherwise the write is refused.
// What was added to an instance at that level (a child object, a box, sphere or capsule collider,
// a LODGroup) stood against the old geometry; it takes the same -P in its node's space. What came
// with a base (the model, a variant) is fixed in that base, once. MeshColliders follow their mesh.
//
// Scan before the write works out every value from what stands then; Apply after it sets them: prefab
// assets saved, a base before a prefab built on it, then scene objects with Undo. Values, not steps: a
// level sets only what its saved bases left elsewhere, so nothing moves twice.

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal sealed class PivotConsumers
    {
        // One value to set after the write, worked out before anything was saved: a base saved since (the
        // model, a variant) has then moved nothing twice. In a scene the object itself; in a prefab asset
        // the object by its path below the contents' root and its component's index (-1: the Transform).
        struct Edit
        {
            public UnityEngine.Object target;
            public string path;
            public int component;
            public Vector3 value;
            public bool root;
            public bool node; // a mesh node of the model pinned where it keeps its geometry
        }

        readonly List<Edit> scene = new List<Edit>();
        readonly List<KeyValuePair<string, List<Edit>>> prefabs = new List<KeyValuePair<string, List<Edit>>>();
        // Each refusal once, with every place it was found (a scene's instance and the prefab it comes from say the same).
        readonly List<string> refusals = new List<string>();
        readonly Dictionary<string, List<string>> refusedAt = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        GameObject model;

        /// <summary>Why an instance could not be kept in place, so the write must not happen; empty when it may.</summary>
        internal List<string> RefusalLines() => refusals.Select(why => $"{why} (in {string.Join(", ", refusedAt[why])})").ToList();

        /// <summary>Whether any instance could not be kept in place.</summary>
        internal bool Refused => refusals.Count > 0;

        /// <summary>The prefab assets <see cref="Applying"/> may save, once <see cref="Scanning"/> is over.</summary>
        internal IEnumerable<string> PrefabFiles => prefabs.Select(p => p.Key);

        /// <summary>The files of the open scenes with an object to set back in place. Main thread.</summary>
        internal List<string> SceneFiles() => scene.Select(e => e.target).OfType<Component>().Where(c => c != null)
            .Select(c => c.gameObject.scene.path).Where(p => !string.IsNullOrEmpty(p)).Distinct(StringComparer.Ordinal).ToList();

        // A collision mesh whose MeshColliders stand on another node than its own: its points take the shift
        // that keeps them with those colliders (in its own space), not its node's.
        readonly Dictionary<Mesh, Vector3> colliderOffsets = new Dictionary<Mesh, Vector3>();
        readonly Dictionary<Mesh, string> colliderNodes = new Dictionary<Mesh, string>();
        // The meshes something shows where their own node's shift is the one that keeps them in place,
        // with each such user's placement against its instance's root and where it was met (a prefab's path, or null for the open scenes).
        readonly Dictionary<Mesh, List<(Matrix4x4 placed, string at)>> standard = new Dictionary<Mesh, List<(Matrix4x4, string)>>();
        // Where each collider offset was first met.
        readonly Dictionary<Mesh, string> colliderAt = new Dictionary<Mesh, string>();

        /// <summary>
        /// The collision meshes whose points move otherwise than by their node's shift, so that the
        /// MeshColliders showing them on another node stay with the model; in each mesh's own space.
        /// </summary>
        internal IReadOnlyDictionary<Mesh, Vector3> MeshOffsets => colliderOffsets;

        /// <summary>What the user should know after the write: collision nodes that no longer line up with their mesh.</summary>
        internal readonly List<string> notes = new List<string>();

        void Refuse(string prefab, string why)
        {
            if (!refusedAt.TryGetValue(why, out var places))
            {
                places = new List<string>();
                refusedAt.Add(why, places);
                refusals.Add(why);
            }
            string place = prefab != null ? $"'{prefab}'" : "the open scenes";
            if (!places.Contains(place)) places.Add(place);
        }

        /// <summary>Scene objects that show the model's meshes outside an instance of it: they move with the meshes.</summary>
        internal int Unpacked { get; private set; }

        string fbxPath;
        Vector3 pivot;
        Transform reference;
        // The model's meshes, each with the first of its nodes that shows it.
        Dictionary<Mesh, MeshFilter> meshes;
        // A part's pivot (BeginPart): the model's node that moves, pivot in its own space; the children that
        // move with it; the meshes whose points shift by -pivot (its own and theirs); each MeshCollider met,
        // whether it stands on the part or a child that moves with it, where (a prefab's path, or null for the
        // open scenes) and how it is named, checked once the scan is over.
        Transform part;
        readonly HashSet<Transform> carried = new HashSet<Transform>();
        readonly HashSet<Mesh> partMeshes = new HashSet<Mesh>();
        readonly List<(bool onPart, Mesh mesh, string at, string where)> partColliders = new List<(bool, Mesh, string, string)>();
        // Each renderer met on an object that does not move with the part, showing a mesh of the model: it parts
        // from a mesh whose points follow the part's MeshColliders.
        readonly List<(Mesh mesh, string at, string where)> partRenderers = new List<(Mesh, string, string)>();

        /// <summary>
        /// The instances of <paramref name="model"/> (at <paramref name="fbxPath"/>) before its pivot moves to
        /// <paramref name="pivot"/> (root space), none read yet: <see cref="Scanning"/> reads them, with the values that
        /// keep each in place.
        /// </summary>
        internal static PivotConsumers Begin(GameObject model, string fbxPath, Vector3 pivot, Transform reference)
            => new PivotConsumers
            {
                model = model, fbxPath = fbxPath, pivot = pivot, reference = reference, meshes = MeshesOf(model),
            };

        // The meshes the model shows, each with the first of its nodes that shows it.
        static Dictionary<Mesh, MeshFilter> MeshesOf(GameObject model)
        {
            var meshes = new Dictionary<Mesh, MeshFilter>();
            foreach (var filter in model.GetComponentsInChildren<MeshFilter>(true))
                if (filter.sharedMesh != null) meshes.TryAdd(filter.sharedMesh, filter);
            return meshes;
        }

        /// <summary>
        /// The consumers of a move of one part's pivot, none read yet: <paramref name="part"/> (a node of
        /// <paramref name="model"/>) goes to <paramref name="pivot"/> (its own space), the
        /// <paramref name="carriedNodes"/> among its children move with it, its other children stay. The model's root
        /// is a part too: the model's own pivot moved, those of its nodes kept; <paramref name="reference"/> is then the
        /// mesh node the pivot was placed by.
        /// </summary>
        internal static PivotConsumers BeginPart(GameObject model, string fbxPath, Transform part, Vector3 pivot, IEnumerable<Transform> carriedNodes, Transform reference = null)
        {
            var consumers = Begin(model, fbxPath, pivot, reference);
            consumers.part = part;
            consumers.carried.UnionWith(carriedNodes);
            foreach (var node in consumers.carried.Append(part))
                if (node.TryGetComponent(out MeshFilter filter) && filter.sharedMesh != null) consumers.partMeshes.Add(filter.sharedMesh);
            return consumers;
        }

        /// <summary>
        /// Reads the instances in steps a <c>UiJob</c> runs a few a frame: in the scenes an instance or some
        /// objects a step (a level often stands under one root), the project's prefabs a step each to find
        /// those that use the model, then a prefab that does a step. Yields the share done.
        /// </summary>
        internal IEnumerator<float> Scanning()
        {
            var roots = CollisionConsumers.LoadedSceneRoots().ToList();
            for (int r = 0; r < roots.Count; r++)
            {
                if (roots[r] != null)
                    using (var reading = ScanSceneRoot(roots[r]))
                        while (reading.MoveNext()) yield return .1f * (r + reading.Current) / roots.Count;
                yield return .1f * (r + 1) / roots.Count;
            }
            var paths = new List<string>();
            var finding = CollisionConsumers.DependentPrefabs(fbxPath, paths);
            while (finding.MoveNext()) yield return .1f + .6f * finding.Current;
            for (int p = 0; p < paths.Count; p++)
            {
                ScanPrefab(paths[p]);
                yield return .7f + .3f * (p + 1) / paths.Count;
            }
            if (part == null) CheckColliderOffsets();
            else CheckPartColliders();
        }

        // A collision mesh moved for the colliders on another node must not also be shown where its own
        // node's shift is needed (a collider on its own node, one placed as its node): it cannot follow both.
        void CheckColliderOffsets()
        {
            var modelRoot = model.transform;
            foreach (var pair in colliderOffsets)
            {
                if (!meshes.TryGetValue(pair.Key, out var meshNode)) continue;
                // Compared where the node puts them, in the root's space: a node's scale makes a small
                // difference in the mesh's own space a large one on the model.
                var inModel = modelRoot.worldToLocalMatrix * meshNode.transform.localToWorldMatrix;
                var own = PivotMove.MeshOffset(inModel, pivot);
                // Each user that needs the node's own shift, measured where it shows the mesh (its own scale counted).
                var parted = standard.TryGetValue(pair.Key, out var users)
                    ? users.Where(user => !Near(user.placed.MultiplyVector(own), user.placed.MultiplyVector(pair.Value))).ToList()
                    : new List<(Matrix4x4 placed, string at)>();
                if (parted.Count > 0)
                {
                    var why = $"'{pair.Key.name}' is the mesh of MeshColliders on '{colliderNodes[pair.Key]}' and also stands with its own node '{meshNode.name}', placed otherwise: its points cannot follow both; remove one of them first";
                    Refuse(colliderAt[pair.Key], why);
                    foreach (var user in parted) Refuse(user.at, why);
                    continue;
                }
                if (Near(inModel.MultiplyVector(own), inModel.MultiplyVector(pair.Value))) continue;
                notes.Add($"'{pair.Key.name}' moved with the MeshCollider on '{colliderNodes[pair.Key]}'; its own node '{meshNode.name}' no longer lines up with the model");
            }
        }

        bool Near(Vector3 a, Vector3 b) => (a - b).magnitude <= 1e-5f * Mathf.Max(1f, pivot.magnitude);

        // How many objects of a scene that are no instance of the model one step looks at.
        const int ObjectsAStep = 256;

        // The instances under a root of a scene, one a step. An object gone since the walk began changed the scene, which
        // the write refuses by itself.
        IEnumerator<float> ScanSceneRoot(GameObject root)
        {
            var all = root.GetComponentsInChildren<Transform>(true);
            for (int i = 0; i < all.Length; i++)
            {
                var t = all[i];
                if (t == null) continue;
                bool instance = PrefabUtility.IsAnyPrefabInstanceRoot(t.gameObject) && IsModel(t.gameObject, model);
                if (instance && Checked(t, null)) scene.AddRange(InstanceEdits(t, null, null));
                if (t.TryGetComponent(out MeshFilter filter) && filter.sharedMesh != null && (part == null ? meshes.ContainsKey(filter.sharedMesh) : partMeshes.Contains(filter.sharedMesh))
                    && !PrefabUtility.IsPartOfPrefabInstance(filter)) Unpacked++;
                if (instance || i % ObjectsAStep == ObjectsAStep - 1) yield return (i + 1f) / all.Length;
            }
        }

        void ScanPrefab(string path)
        {
            var found = new List<Edit>();
            CollisionConsumers.WithContents(path, contents =>
            {
                foreach (var t in contents.GetComponentsInChildren<Transform>(true))
                {
                    if (!PrefabUtility.IsAnyPrefabInstanceRoot(t.gameObject) || !IsModel(t.gameObject, model) || !Checked(t, path)) continue;
                    foreach (var edit in InstanceEdits(t, contents.transform, path))
                        found.Add(Addressed(edit, contents.transform));
                }
                return false;
            });
            if (found.Count > 0) prefabs.Add(new KeyValuePair<string, List<Edit>>(path, found));
        }

        bool Checked(Transform instanceRoot, string prefab) => part == null ? Check(instanceRoot, prefab) : CheckPart(instanceRoot, prefab);

        List<Edit> InstanceEdits(Transform t, Transform contents, string prefab) => part == null ? Edits(t, contents, prefab) : PartEdits(t, contents);

        // ── A part's pivot ──

        // The instance's object for a node of the model; null when it has none.
        static Transform InstanceNode(Transform instanceRoot, Transform modelNode)
        {
            foreach (var node in instanceRoot.GetComponentsInChildren<Transform>(true))
                if (PrefabUtility.GetCorrespondingObjectFromOriginalSource(node) == modelNode) return node;
            return null;
        }

        // Whether the instance's object stands for the part or a child that moves with it.
        bool OnPart(Transform node)
        {
            if (node == null) return false;
            var source = PrefabUtility.GetCorrespondingObjectFromOriginalSource(node);
            return source != null && (source == part || carried.Contains(source));
        }

        // Whether the part's move keeps this instance in place: the moved meshes are shown only by the part
        // and the children moving with it, as the model shows them. MeshColliders are noted for the check
        // once the scan is over; one on the part with a mesh that does not move with it is refused, unless
        // a collision mesh of the model, whose points then follow it.
        bool CheckPart(Transform instanceRoot, string prefab)
        {
            if (InstanceNode(instanceRoot, part) == null) return false;
            // A child carried with the part moves by the pivot in the part's space; its points shift by -pivot in
            // its own, which cancels only where it stands against the part with no turn or scale, as in the model.
            foreach (var node in instanceRoot.GetComponentsInChildren<Transform>(true))
            {
                if (node == null || !carried.Contains(PrefabUtility.GetCorrespondingObjectFromOriginalSource(node))) continue;
                if (!PivotMove.StandsUnturned(node))
                {
                    Refuse(prefab, $"'{instanceRoot.name}/{node.name}' moves with '{part.name}' and is turned or scaled against it here: its points would not stay; revert that override first");
                    return false;
                }
            }
            foreach (var filter in instanceRoot.GetComponentsInChildren<MeshFilter>(true))
            {
                var source = PrefabUtility.GetCorrespondingObjectFromOriginalSource(filter);
                // Whether its object moves with the part, and whether the filter is the model's own there.
                bool hostMoves = OnPart(filter.transform);
                if (hostMoves && filter.sharedMesh != null && (source == null || filter.sharedMesh != source.sharedMesh))
                {
                    string what = source == null ? "was added on it" : "replaces the model's mesh (an edit not saved into the FBX)";
                    Refuse(prefab, $"'{instanceRoot.name}/{filter.name}' shows '{filter.sharedMesh.name}', which {what}: it would move with '{part.name}' while its points do not; remove or revert it first");
                    return false;
                }
                if (!hostMoves && filter.sharedMesh != null && meshes.ContainsKey(filter.sharedMesh)
                    && filter.TryGetComponent(out MeshRenderer renderer) && renderer.enabled && filter.gameObject.activeInHierarchy)
                    partRenderers.Add((filter.sharedMesh, prefab, $"'{instanceRoot.name}/{filter.name}' shows '{filter.sharedMesh.name}'"));
                if (!hostMoves && filter.sharedMesh != null && partMeshes.Contains(filter.sharedMesh))
                {
                    Refuse(prefab, $"'{instanceRoot.name}/{filter.name}' shows '{filter.sharedMesh.name}', which moves with '{part.name}' while this object does not: remove it or use a copy of the mesh first");
                    return false;
                }
            }
            foreach (var collider in instanceRoot.GetComponentsInChildren<MeshCollider>(true))
            {
                var mesh = collider.sharedMesh;
                if (mesh == null) continue;
                bool onPart = OnPart(collider.transform);
                string where = $"'{instanceRoot.name}/{collider.name}' has a MeshCollider with '{mesh.name}'";
                partColliders.Add((onPart, mesh, prefab, where));
                if (!onPart || partMeshes.Contains(mesh) || colliderOffsets.ContainsKey(mesh)) continue;
                if (!meshes.ContainsKey(mesh) || !MeshNaming.IsCollision(mesh.name))
                {
                    Refuse(prefab, $"{where}, which does not move with '{part.name}': it would part from it; regenerate it after the pivot move, or remove it first");
                    return false;
                }
                // The collision mesh's points take the part's shift: the collider stays with the part.
                colliderOffsets.Add(mesh, -pivot);
                colliderNodes.Add(mesh, collider.name);
                colliderAt.Add(mesh, prefab);
            }
            return true;
        }

        // Once every instance is read: a MeshCollider stays only where it moves as its mesh's points do.
        void CheckPartColliders()
        {
            foreach (var (onPart, mesh, at, where) in partColliders)
            {
                bool moves = partMeshes.Contains(mesh) || colliderOffsets.ContainsKey(mesh);
                if (onPart == moves) continue;
                Refuse(at, onPart
                    ? $"{where}, which does not move with '{part.name}': it would part from it; regenerate it after the pivot move, or remove it first"
                    : $"{where}, which moves with '{part.name}' while this collider does not: it would part from it; regenerate it after the pivot move, or remove it first");
            }
            // A collision mesh that follows the part's colliders must not be seen where it stays.
            foreach (var (mesh, at, where) in partRenderers)
                if (colliderOffsets.ContainsKey(mesh))
                    Refuse(at, $"{where}, whose points move with the MeshCollider on '{colliderNodes[mesh]}' while this object does not: hide its renderer or remove it first");
            foreach (var mesh in colliderOffsets.Keys)
                if (meshes.TryGetValue(mesh, out var meshNode))
                    notes.Add($"'{mesh.name}' moved with the MeshCollider on '{colliderNodes[mesh]}'; its own node '{meshNode.name}' no longer lines up with the model");
        }

        // What keeps one instance in place when a part's pivot moves: the part's object goes to the pivot
        // (through its own rotation and scale here), each child of the model it does not carry takes the
        // pivot back, and what was added on the part or a carried child (a child object, a box, sphere or
        // capsule collider, a LODGroup) takes it back in that node's space. Values, pinned at every level.
        // The model's root as the part: a prefab's own root (contents), a variant of the model, is placed by whoever uses it.
        List<Edit> PartEdits(Transform instanceRoot, Transform contents)
        {
            var modelRoot = model.transform;
            var edits = new List<Edit>();
            var node = InstanceNode(instanceRoot, part);
            var shift = part == modelRoot ? OwnShift(instanceRoot) : pivot;
            if (node != contents)
                edits.Add(new Edit { target = node, value = PivotMove.MovedPosition(node.localPosition, node.localRotation, node.localScale, shift), root = true });
            KeepAddedOnPart(node, shift, modelRoot, edits);
            for (int i = 0; i < node.childCount; i++)
            {
                var child = node.GetChild(i);
                if (!FromModel(child, modelRoot)) continue;
                if (OnPart(child)) KeepAddedOnPart(child, shift, modelRoot, edits);
                else edits.Add(new Edit { target = child, value = child.localPosition - shift, root = true });
            }
            return edits;
        }

        // How far the root of an instance goes when the model's pivot moves alone: to the point of the geometry it was placed
        // at (RootShift). By the model's own move where points follow it (a mesh on the root, a carried collision node, a
        // MeshCollider on the root): those moved so in the file, the same for every instance.
        Vector3 OwnShift(Transform instanceRoot)
            => partMeshes.Count > 0 || instanceRoot.TryGetComponent<MeshCollider>(out _) ? pivot : RootShift(instanceRoot, pivot, model.transform, reference);

        // What stands on a node that moves with the part without coming from the model takes the pivot back.
        static void KeepAddedOnPart(Transform node, Vector3 pivot, Transform modelRoot, List<Edit> edits)
        {
            foreach (var component in node.GetComponents<Component>())
            {
                if (component == null || component is Transform || !Get(component, out var value)) continue;
                if (FromModel(component, modelRoot) && !Overridden(component, "m_Center", "m_LocalReferencePoint")) continue;
                edits.Add(new Edit { target = component, value = value - pivot });
            }
            for (int i = 0; i < node.childCount; i++)
            {
                var child = node.GetChild(i);
                if (!FromModel(child, modelRoot)) edits.Add(new Edit { target = child, value = child.localPosition - pivot });
            }
        }

        // What keeps one instance in place: its root by its shift (a prefab's own root, a variant of the
        // model, is placed by whoever uses it), its mesh nodes, and what was added to it at this level.
        // The root and the mesh nodes are pinned at every level, as values: Apply sets one only where it
        // differs once the bases are saved, so a level whose instance needs another shift than its base
        // gave (an override of a node, a scale) keeps its own, and one that follows its base gets nothing.
        List<Edit> Edits(Transform t, Transform contents, string prefab)
        {
            var modelRoot = model.transform;
            var edits = new List<Edit>();
            var shift = RootShift(t, pivot, modelRoot, reference);
            if (t != contents)
                edits.Add(new Edit { target = t, value = PivotMove.MovedPosition(t.localPosition, t.localRotation, t.localScale, shift), root = true });
            var moved = new Dictionary<Transform, Vector3>();
            KeepNodes(t, t, Vector3.zero, pivot, shift, modelRoot, edits, moved);
            KeepAdded(t, t, shift, modelRoot, edits, moved);
            string why = ColliderLeft(t, shift, moved, prefab);
            if (why != null) Refuse(prefab, why);
            return edits;
        }

        // A MeshCollider of the model's mesh on a node of the model, not the node showing that mesh: its
        // points move by the mesh's shift and its node by what the root and KeepNodes give it. It stays
        // on the geometry only where the two add up to the root's shift back. A collision mesh (_COL) that
        // would part takes, instead of its node's shift, the one that keeps it with this collider: one
        // shift for every such collider, checked against those already met.
        string ColliderLeft(Transform instanceRoot, Vector3 shift, Dictionary<Transform, Vector3> moved, string prefab)
        {
            var modelRoot = model.transform;
            foreach (var collider in instanceRoot.GetComponentsInChildren<MeshCollider>(true))
            {
                var mesh = collider.sharedMesh;
                if (mesh == null || !meshes.TryGetValue(mesh, out var meshNode)) continue;
                var placed = instanceRoot.worldToLocalMatrix * collider.transform.localToWorldMatrix;
                if (FollowsOwnNode(collider))
                {
                    Standard(mesh, placed, prefab);
                    continue;
                }
                if (!moved.TryGetValue(collider.transform, out var nodeMoved)) continue; // on an added object: Mismatch refuses it
                var offset = colliderOffsets.TryGetValue(mesh, out var taken)
                    ? taken
                    : PivotMove.MeshOffset(modelRoot.worldToLocalMatrix * meshNode.transform.localToWorldMatrix, pivot);
                var left = nodeMoved + placed.MultiplyVector(offset) + shift;
                float tolerance = 1e-5f * Mathf.Max(1f, Mathf.Max(pivot.magnitude, shift.magnitude));
                if (left.magnitude <= tolerance)
                {
                    if (!colliderOffsets.ContainsKey(mesh)) Standard(mesh, placed, prefab);
                    continue;
                }
                string where = $"'{instanceRoot.name}/{collider.name}' has a MeshCollider with '{mesh.name}'";
                if (colliderOffsets.ContainsKey(mesh))
                    return $"{where}, placed otherwise than the other MeshColliders with it (on '{colliderNodes[mesh]}'): its points cannot follow all of them; remove one first";
                if (!MeshNaming.IsCollision(mesh.name) || Mathf.Abs(placed.determinant) < 1e-12f)
                    return $"{where} that would part from the model by {PivotMove.Format(left)}: regenerate it after the pivot move, or remove it first";
                // The collision mesh's points take the shift that keeps them with this collider.
                colliderOffsets.Add(mesh, placed.inverse.MultiplyVector(-(shift + nodeMoved)));
                colliderNodes.Add(mesh, collider.name);
                colliderAt.Add(mesh, prefab);
            }
            return null;
        }

        void Standard(Mesh mesh, Matrix4x4 placed, string prefab)
        {
            if (!standard.TryGetValue(mesh, out var users))
            {
                users = new List<(Matrix4x4, string)>();
                standard.Add(mesh, users);
            }
            users.Add((placed, prefab));
        }

        /// <summary>
        /// Where an instance's root goes (its own space) for the model's pivot moved to
        /// <paramref name="pivot"/> (the model root's space): the same point of the geometry, read
        /// through <paramref name="reference"/>'s node as the instance places it. An instance whose
        /// node stands as in the model (or none named) takes the pivot itself.
        /// </summary>
        internal static Vector3 RootShift(Transform instanceRoot, Vector3 pivot, Transform modelRoot, Transform reference)
        {
            if (reference == null) return pivot;
            foreach (var node in instanceRoot.GetComponentsInChildren<Transform>(true))
            {
                if (PrefabUtility.GetCorrespondingObjectFromOriginalSource(node) != reference) continue;
                var placed = instanceRoot.worldToLocalMatrix * node.localToWorldMatrix;
                var inModel = modelRoot.worldToLocalMatrix * reference.localToWorldMatrix;
                if (Mathf.Abs(placed.determinant) < 1e-12f || Mathf.Abs(inModel.determinant) < 1e-12f) return pivot;
                return placed.MultiplyPoint3x4(inModel.inverse.MultiplyPoint3x4(pivot));
            }
            return pivot;
        }

        // A mesh node of the model placed against the instance's root otherwise than in the model (an
        // override, a LOD rebuild's move): the file shifts its points by the model's placement, so its
        // position takes the rest. In the moved root's space its points must stand where they stood less
        // the root's shift S (RootShift): with N its placement now, d the points' shift, the node goes to
        // N's position - S - N·d (no change for a node placed as in the model, where S is the pivot).
        // Only positions change, so a node's change in the root's space carries to what hangs below it;
        // moved collects that per node. Each level sets
        // the value it reads (a value, not a step: a level above that set it too changes nothing twice).
        static void KeepNodes(Transform instanceRoot, Transform node, Vector3 above, Vector3 pivot, Vector3 shift, Transform modelRoot, List<Edit> edits, Dictionary<Transform, Vector3> moved)
        {
            var total = above;
            if (node != instanceRoot && node.TryGetComponent(out MeshFilter filter) && filter.sharedMesh != null
                && PrefabUtility.GetCorrespondingObjectFromOriginalSource(filter) is MeshFilter source && source.sharedMesh == filter.sharedMesh
                && source.transform.IsChildOf(modelRoot))
            {
                var placed = instanceRoot.worldToLocalMatrix * node.localToWorldMatrix;
                var inModel = modelRoot.worldToLocalMatrix * source.transform.localToWorldMatrix;
                if (Mathf.Abs(placed.determinant) > 1e-12f && Mathf.Abs(inModel.determinant) > 1e-12f)
                {
                    Vector3 position = placed.GetColumn(3);
                    var wanted = position - shift - placed.MultiplyVector(PivotMove.MeshOffset(inModel, pivot));
                    var change = wanted - (position + above);
                    // Pinned even when it is no change here: a base saved first may move it (Apply skips an equal value).
                    var parent = instanceRoot.worldToLocalMatrix * node.parent.localToWorldMatrix;
                    edits.Add(new Edit { target = node, value = node.localPosition + parent.inverse.MultiplyVector(change), node = true });
                    total += change;
                }
            }
            moved[node] = total;
            for (int i = 0; i < node.childCount; i++)
            {
                var child = node.GetChild(i);
                if (FromModel(child, modelRoot)) KeepNodes(instanceRoot, child, total, pivot, shift, modelRoot, edits, moved);
            }
        }

        // A prefab's edit by where its object lies below the contents, which are loaded afresh to apply it.
        static Edit Addressed(Edit edit, Transform contents)
        {
            var component = edit.target as Component;
            edit.path = PathBelow(contents, component.transform);
            edit.component = component is Transform ? -1 : Array.IndexOf(component.GetComponents<Component>(), component);
            edit.target = null;
            return edit;
        }

        static UnityEngine.Object Resolve(Transform contents, Edit edit)
        {
            var t = FindBelow(contents, edit.path);
            if (t == null) return null;
            if (edit.component < 0) return t;
            var components = t.GetComponents<Component>();
            return edit.component < components.Length ? components[edit.component] : null;
        }

        static string PathBelow(Transform root, Transform t)
        {
            var indices = new List<int>();
            for (var at = t; at != root; at = at.parent) indices.Add(at.GetSiblingIndex());
            indices.Reverse();
            return string.Join("/", indices);
        }

        static Transform FindBelow(Transform root, string path)
        {
            if (string.IsNullOrEmpty(path)) return root;
            var at = root;
            foreach (string part in path.Split('/'))
            {
                int index = int.Parse(part, System.Globalization.CultureInfo.InvariantCulture);
                if (index >= at.childCount) return null;
                at = at.GetChild(index);
            }
            return at;
        }

        // Whether the instance can be kept in place at all; a refusal otherwise (its values are then not worked out).
        bool Check(Transform instanceRoot, string prefab)
        {
            string why = Mismatch(instanceRoot, model, meshes);
            if (why == null) return true;
            Refuse(prefab, why);
            return false;
        }

        /// <summary>
        /// Why moving <paramref name="instanceRoot"/> by the pivot would not keep its meshes in place, or
        /// null: a mesh node of the model shows another mesh than the model's (an edit not saved into the
        /// FBX), or stands against the root otherwise than in the model (a position, rotation or scale
        /// override below the root), so the shift made from the model's placement would not cancel there;
        /// or an object added to the instance shows one of the model's meshes, which moves with the file.
        /// </summary>
        internal static string Mismatch(Transform instanceRoot, GameObject model, IReadOnlyDictionary<Mesh, MeshFilter> meshes = null)
        {
            var modelRoot = model.transform;
            foreach (var filter in instanceRoot.GetComponentsInChildren<MeshFilter>(true))
            {
                var source = PrefabUtility.GetCorrespondingObjectFromOriginalSource(filter);
                if (source == null || !source.transform.IsChildOf(modelRoot))
                {
                    if (meshes != null && filter.sharedMesh != null && meshes.ContainsKey(filter.sharedMesh))
                        return $"'{instanceRoot.name}/{filter.name}' was added to the instance and shows the model's mesh '{filter.sharedMesh.name}', which moves with the file: remove it or use a copy of the mesh first";
                    // On an object of its own it is kept in place with that object; on a node of the model it
                    // moves with the root while its points do not.
                    var host = PrefabUtility.GetCorrespondingObjectFromOriginalSource(filter.transform);
                    if (filter.sharedMesh != null && host != null && host.IsChildOf(modelRoot))
                        return $"'{instanceRoot.name}/{filter.name}' shows '{filter.sharedMesh.name}', added on a node of the model: it would part from the model; move it to a child object of its own or remove it first";
                    continue;
                }
                if (filter.sharedMesh != source.sharedMesh)
                    return filter.sharedMesh == null
                        ? $"'{instanceRoot.name}/{filter.name}' shows no mesh where the model has '{source.sharedMesh.name}': Use the Model's Meshes puts it back (Undo takes it back)"
                        : $"'{instanceRoot.name}/{filter.name}' shows '{filter.sharedMesh.name}' instead of the model's mesh (a copy kept in the scene or prefab, not in the FBX): the pivot move would part it from the model. Use the Model's Meshes puts the model's back (Undo takes it back)";
                // A node moved, turned or scaled against its root otherwise than in the model is kept in
                // place by KeepNodes (its position takes what the shift made from the model's placement
                // leaves over); only one scaled to nothing has no way back from its points.
                var placed = instanceRoot.worldToLocalMatrix * filter.transform.localToWorldMatrix;
                if (Mathf.Abs(placed.determinant) < 1e-12f)
                    return $"'{instanceRoot.name}/{filter.name}' is scaled to zero against its root: give it a scale first";
            }
            // What a base (a variant) added was kept in place in that base, in its node's space there: where
            // this level places the node otherwise, the base's fix does not fit here.
            var rootSource = PrefabUtility.GetCorrespondingObjectFromSource(instanceRoot);
            foreach (var node in instanceRoot.GetComponentsInChildren<Transform>(true))
            {
                if (!FromModel(node, modelRoot) || !HoldsInherited(node, modelRoot)) continue;
                var nodeSource = PrefabUtility.GetCorrespondingObjectFromSource(node);
                if (rootSource == null || nodeSource == null) continue;
                if (!CollisionConsumers.SameMatrix(instanceRoot.worldToLocalMatrix * node.localToWorldMatrix,
                        rootSource.worldToLocalMatrix * nodeSource.localToWorldMatrix, 1e-4f))
                    return $"'{instanceRoot.name}/{node.name}' holds objects a base prefab added, and is moved, turned or scaled against its root otherwise than there: revert that override first";
            }
            if (meshes != null)
                foreach (var collider in instanceRoot.GetComponentsInChildren<MeshCollider>(true))
                {
                    if (collider.sharedMesh == null) continue;
                    // One the model brings (Generate Colliders) moves with the file only while it keeps the
                    // model's mesh and stands against the root as in the model.
                    if (PrefabUtility.GetCorrespondingObjectFromOriginalSource(collider) is MeshCollider own && own.transform.IsChildOf(modelRoot))
                    {
                        if (collider.sharedMesh != own.sharedMesh)
                            return $"'{instanceRoot.name}/{collider.name}' has its MeshCollider set to '{collider.sharedMesh.name}' instead of the model's mesh, which does not move with the file: revert that override first";
                        if (!FollowsOwnNode(collider) && !CollisionConsumers.SameMatrix(instanceRoot.worldToLocalMatrix * collider.transform.localToWorldMatrix,
                                modelRoot.worldToLocalMatrix * own.transform.localToWorldMatrix, 1e-4f))
                            return $"'{instanceRoot.name}/{collider.name}' (MeshCollider) is moved, turned or scaled against its root otherwise than in the model: revert that override first";
                        continue;
                    }
                    bool modelMesh = meshes.TryGetValue(collider.sharedMesh, out var meshNode);
                    var node = PrefabUtility.GetCorrespondingObjectFromOriginalSource(collider.transform);
                    bool onModelNode = node != null && node.IsChildOf(modelRoot);
                    // On an added object it moves with that object, which is kept in place: right for a mesh of
                    // its own, wrong for one of the model's, which moves with the file as well.
                    if (!onModelNode)
                    {
                        if (modelMesh)
                            return $"'{instanceRoot.name}/{collider.name}' has a MeshCollider with the model's mesh '{collider.sharedMesh.name}' on an added object: it would part from the model; remove it or use a copy of the mesh first";
                        continue;
                    }
                    // On a node of the model it moves with the root: it stays with the geometry only through a
                    // mesh of the model whose node stands in the model as this collider stands now against the
                    // instance's root (its node's own overrides counted).
                    bool alike = modelMesh && CollisionConsumers.SameMatrix(
                        instanceRoot.worldToLocalMatrix * collider.transform.localToWorldMatrix, modelRoot.worldToLocalMatrix * meshNode.transform.localToWorldMatrix, 1e-4f);
                    // A collision mesh's points follow its colliders (ColliderLeft): only the others are refused here.
                    if (!alike && !FollowsOwnNode(collider) && !(modelMesh && MeshNaming.IsCollision(collider.sharedMesh.name)))
                        return $"'{instanceRoot.name}/{collider.name}' has a MeshCollider with '{collider.sharedMesh.name}', whose points do not move with the model's: it would part from the model; regenerate it after the pivot move, or remove it first";
                }
            return null;
        }

        /// <summary>
        /// The mesh nodes of the model in <paramref name="instanceRoot"/> that show another mesh than the model's
        /// own on that node: copies a scene edit left (the hub's save does not know one it did not make this
        /// session). Only the pivot move minds them; the hierarchy edits keep them as they are.
        /// </summary>
        internal static List<MeshFilter> Swapped(Transform instanceRoot, GameObject model)
        {
            var found = new List<MeshFilter>();
            if (instanceRoot == null || model == null) return found;
            var modelRoot = model.transform;
            foreach (var filter in instanceRoot.GetComponentsInChildren<MeshFilter>(true))
            {
                var source = PrefabUtility.GetCorrespondingObjectFromOriginalSource(filter);
                if (source != null && source.transform.IsChildOf(modelRoot) && filter.sharedMesh != source.sharedMesh) found.Add(filter);
            }
            return found;
        }

        /// <summary>
        /// Puts the model's own mesh back on each of <paramref name="filters"/>, as one Undo step: the copy each
        /// showed stays in the scene's undo history, so Undo shows it again. Returns how many changed.
        /// </summary>
        internal static int UseModelMeshes(IReadOnlyList<MeshFilter> filters)
        {
            int changed = 0;
            // A group of its own: one Undo takes back this and nothing done before it.
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("Use the Model's Meshes");
            foreach (var filter in filters)
            {
                if (filter == null) continue;
                var source = PrefabUtility.GetCorrespondingObjectFromOriginalSource(filter);
                if (source == null || filter.sharedMesh == source.sharedMesh) continue;
                Undo.RecordObject(filter, "Use the Model's Meshes");
                filter.sharedMesh = source.sharedMesh;
                PrefabUtility.RecordPrefabInstancePropertyModifications(filter);
                changed++;
            }
            Undo.CollapseUndoOperations(group);
            return changed;
        }

        // A MeshCollider on a node of the model that shows the same mesh of the model: it stays with that
        // node's geometry, wherever the node stands (KeepNodes keeps the node in place).
        static bool FollowsOwnNode(MeshCollider collider)
        {
            if (!collider.TryGetComponent(out MeshFilter filter) || filter.sharedMesh != collider.sharedMesh) return false;
            return PrefabUtility.GetCorrespondingObjectFromOriginalSource(filter) is MeshFilter source && source.sharedMesh == filter.sharedMesh;
        }

        static bool IsModel(GameObject instanceRoot, GameObject model)
            => PrefabUtility.GetCorrespondingObjectFromOriginalSource(instanceRoot) == model;

        /// <summary>
        /// What <see cref="Applying"/> did, once it is over: the scene roots moved, the prefab assets saved, the added
        /// objects and components moved back and the prefab assets whose save failed.
        /// </summary>
        internal (int scene, int prefabs, int added, List<string> unsaved) Applied { get; private set; } = (0, 0, 0, new List<string>());

        /// <summary>
        /// Keeps every instance where it was after the pivot moved, in steps a <c>UiJob</c> runs a few a frame: a prefab asset a step (a base
        /// before what is built on it), then the scene objects. Yields the share done.
        /// </summary>
        internal IEnumerator<float> Applying()
        {
            int movedScene = 0, savedPrefabs = 0, added = 0;
            var unsaved = new List<string>();
            Applied = (0, 0, 0, unsaved);
            // Prefab assets first, a base before what is built on it; the scene last: each level then sets
            // only what its bases, saved, did not already put where it belongs.
            for (int p = 0; p < prefabs.Count; p++)
            {
                var entry = prefabs[p];
                int addedHere = 0;
                bool saved = CollisionConsumers.WithContents(entry.Key, contents =>
                {
                    bool changed = false;
                    foreach (var edit in entry.Value)
                    {
                        var target = Resolve(contents.transform, edit);
                        if (target == null || Holds(target, edit.value) || !Set(target, edit.value)) continue;
                        changed = true;
                        if (!edit.root && !edit.node) addedHere++;
                    }
                    return changed;
                }, out bool failed);
                if (failed) unsaved.Add(entry.Key);
                if (saved)
                {
                    savedPrefabs++;
                    added += addedHere;
                }
                Applied = (movedScene, savedPrefabs, added, unsaved);
                yield return .9f * (p + 1) / Math.Max(1, prefabs.Count);
            }
            foreach (var edit in scene)
            {
                if (edit.target == null || Holds(edit.target, edit.value)) continue;
                Undo.RecordObject(edit.target, "Move Pivot");
                if (!Set(edit.target, edit.value)) continue;
                if (edit.root) movedScene++;
                else if (!edit.node) added++;
            }
            Applied = (movedScene, savedPrefabs, added, unsaved);
            yield return 1f;
        }

        // Whether target already stands at value (a base saved before put it there): nothing to set, no override made.
        static bool Holds(UnityEngine.Object target, Vector3 value)
            => Get(target, out var now) && (now - value).sqrMagnitude <= HoldsTolerance * HoldsTolerance;

        // Bounded on its own, not by the placement: a root far from its parent's origin still takes a small shift.
        const float HoldsTolerance = 1e-6f;

        // What stands on the instance under instanceRoot without coming from the model, from node down:
        // added at this level, or added below and placed by this level's override. Each takes the meshes'
        // move in its node's space, from its value now. Only the model's own nodes are walked into: what
        // hangs under an addition moves with it.
        static void KeepAdded(Transform instanceRoot, Transform node, Vector3 shift, Transform modelRoot, List<Edit> edits, Dictionary<Transform, Vector3> moved)
        {
            // The root moves by shift and the node by what KeepNodes gave it (and its nodes above): what it holds takes the rest.
            moved.TryGetValue(node, out var nodeMoved);
            var offset = PivotMove.MeshOffset(instanceRoot.worldToLocalMatrix * node.localToWorldMatrix, shift + nodeMoved);
            foreach (var component in node.GetComponents<Component>())
            {
                // One the model brings is fixed by the file's own import, unless this level overrides its point.
                // What a base added is pinned here too: this instance's shift may differ from the base's
                // (Apply sets it only where the saved base left it elsewhere).
                if (component == null || component is Transform || !Get(component, out var value)) continue;
                if (FromModel(component, modelRoot) && !Overridden(component, "m_Center", "m_LocalReferencePoint")) continue;
                edits.Add(new Edit { target = component, value = value + offset });
            }
            for (int i = 0; i < node.childCount; i++)
            {
                var child = node.GetChild(i);
                if (FromModel(child, modelRoot)) KeepAdded(instanceRoot, child, shift, modelRoot, edits, moved);
                else edits.Add(new Edit { target = child, value = child.localPosition + offset });
            }
        }

        // Whether node holds what a base added and this level leaves to that base: a child or a placed
        // component neither added nor placed here.
        static bool HoldsInherited(Transform node, Transform modelRoot)
        {
            for (int i = 0; i < node.childCount; i++)
            {
                var child = node.GetChild(i);
                if (!FromModel(child, modelRoot) && !PrefabUtility.IsAddedGameObjectOverride(child.gameObject) && !Overridden(child, "m_LocalPosition"))
                    return true;
            }
            foreach (var component in node.GetComponents<Component>())
            {
                if (component == null || component is Transform || FromModel(component, modelRoot) || !Get(component, out _)) continue;
                if (!PrefabUtility.IsAddedComponentOverride(component) && !Overridden(component, "m_Center", "m_LocalReferencePoint"))
                    return true;
            }
            return false;
        }

        static bool FromModel(Component component, Transform modelRoot)
            => PrefabUtility.GetCorrespondingObjectFromOriginalSource(component) is Component source && source.transform.IsChildOf(modelRoot);

        // Whether this level overrides one of the object's properties named by the prefixes: then the fix
        // its prefab asset gets does not reach through, and it is placed here.
        static bool Overridden(Component component, params string[] properties)
        {
            var source = PrefabUtility.GetCorrespondingObjectFromSource(component);
            var outermost = PrefabUtility.GetOutermostPrefabInstanceRoot(component.gameObject);
            if (source == null || outermost == null) return false;
            var modifications = PrefabUtility.GetPropertyModifications(outermost);
            return modifications != null && modifications.Any(m => m.target == source && m.propertyPath != null
                && properties.Any(p => m.propertyPath.StartsWith(p, StringComparison.Ordinal)));
        }

        // The point by which an object stands in its parent's or its own space: a Transform's position, a
        // box, sphere or capsule collider's centre, a LODGroup's reference point.
        static bool Get(UnityEngine.Object target, out Vector3 value)
        {
            switch (target)
            {
                case Transform t: value = t.localPosition; return true;
                case BoxCollider box: value = box.center; return true;
                case SphereCollider sphere: value = sphere.center; return true;
                case CapsuleCollider capsule: value = capsule.center; return true;
                case LODGroup group: value = group.localReferencePoint; return true;
                default: value = default; return false;
            }
        }

        static bool Set(UnityEngine.Object target, Vector3 value)
        {
            switch (target)
            {
                case Transform t: t.localPosition = value; break;
                case BoxCollider box: box.center = value; break;
                case SphereCollider sphere: sphere.center = value; break;
                case CapsuleCollider capsule: capsule.center = value; break;
                case LODGroup group: group.localReferencePoint = value; break;
                default: return false;
            }
            // An object of a prefab instance keeps the change as an override only once it is recorded.
            MeshHygieneUtility.RecordOverride(target);
            return true;
        }
    }
}
