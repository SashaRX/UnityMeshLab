// PivotConsumers.cs — the objects that show a model whose pivot moves (PivotMove), kept in place.
//
// After the move every mesh of the model lies -P from where it lay against the model's root (P the
// new pivot in the root's space). Whoever owns an instance's placement moves its root by +P:
//   - a scene, for an instance that is no part of another prefab's instance there, or a nested one
//     whose transform the scene overrides (the fix of its prefab asset does not reach through that);
//   - a prefab asset, for an instance it holds, alike (its own root excepted: a variant of the model
//     is placed by whoever uses it).
// Every instance is checked before the write: its mesh nodes show the model's meshes, placed as in
// the model, and nothing added to it shows one of them; otherwise the write is refused.
// What was added to an instance at that level (a child object, a box, sphere or capsule collider,
// a LODGroup) stood against the old geometry; it takes the same -P in its node's space. What came
// with a base (the model, a variant) is fixed in that base, once. MeshColliders follow their mesh.
//
// Scan before the write, Apply after it: scene objects with Undo, prefab assets saved.

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal sealed class PivotConsumers
    {
        // An instance of the model: where it stands, as scanned before anything was saved, and whether its
        // placement is this level's to move (an outermost instance, or one whose transform this level overrides).
        struct Instance
        {
            public Transform root;
            public string path;
            public Vector3 position;
            public Quaternion rotation;
            public Vector3 scale;
            public bool move;
        }

        readonly List<Instance> scene = new List<Instance>();
        readonly List<KeyValuePair<string, List<Instance>>> prefabs = new List<KeyValuePair<string, List<Instance>>>();
        readonly List<string> refusals = new List<string>();
        GameObject model;

        /// <summary>Why an instance could not be kept in place, so the write must not happen; empty when it may.</summary>
        internal IReadOnlyList<string> Refusals => refusals;

        /// <summary>Scene objects that show the model's meshes outside an instance of it: they move with the meshes.</summary>
        internal int Unpacked { get; private set; }

        /// <summary>The instances of <paramref name="model"/> (at <paramref name="fbxPath"/>) before its pivot moves.</summary>
        internal static PivotConsumers Scan(GameObject model, string fbxPath)
        {
            var consumers = new PivotConsumers { model = model };
            var meshes = new HashSet<Mesh>(model.GetComponentsInChildren<MeshFilter>(true).Select(f => f.sharedMesh).Where(m => m != null));
            foreach (var root in CollisionConsumers.LoadedSceneRoots())
                foreach (var t in root.GetComponentsInChildren<Transform>(true))
                {
                    if (PrefabUtility.IsAnyPrefabInstanceRoot(t.gameObject) && IsModel(t.gameObject, model))
                    {
                        consumers.scene.Add(Scanned(t, null));
                        consumers.Check(t, null, meshes);
                    }
                    if (t.TryGetComponent(out MeshFilter filter) && filter.sharedMesh != null && meshes.Contains(filter.sharedMesh)
                        && !PrefabUtility.IsPartOfPrefabInstance(filter)) consumers.Unpacked++;
                }
            foreach (string path in CollisionConsumers.DependentPrefabs(fbxPath))
            {
                var found = new List<Instance>();
                CollisionConsumers.WithContents(path, contents =>
                {
                    foreach (var t in contents.GetComponentsInChildren<Transform>(true))
                    {
                        if (!PrefabUtility.IsAnyPrefabInstanceRoot(t.gameObject) || !IsModel(t.gameObject, model)) continue;
                        found.Add(Scanned(t, contents.transform));
                        consumers.Check(t, path, meshes);
                    }
                    return false;
                });
                if (found.Count > 0) consumers.prefabs.Add(new KeyValuePair<string, List<Instance>>(path, found));
            }
            return consumers;
        }

        // An instance as it stands now. A prefab's own root (a variant of the model) is placed by whoever uses it.
        static Instance Scanned(Transform t, Transform contents) => new Instance
        {
            root = t,
            path = contents != null ? PathBelow(contents, t) : null,
            position = t.localPosition,
            rotation = t.localRotation,
            scale = t.localScale,
            move = t != contents && (PrefabUtility.IsOutermostPrefabInstanceRoot(t.gameObject) || PlacementOverridden(t)),
        };

        // A nested instance whose position, rotation or scale this level overrides: the fix its prefab
        // asset gets does not reach through the override, so it is moved here.
        static bool PlacementOverridden(Transform t)
        {
            var outermost = PrefabUtility.GetOutermostPrefabInstanceRoot(t.gameObject);
            var source = PrefabUtility.GetCorrespondingObjectFromSource(t);
            if (outermost == null || source == null) return false;
            var modifications = PrefabUtility.GetPropertyModifications(outermost);
            return modifications != null && modifications.Any(m => m.target == source && m.propertyPath != null
                && (m.propertyPath.StartsWith("m_LocalPosition", StringComparison.Ordinal)
                    || m.propertyPath.StartsWith("m_LocalRotation", StringComparison.Ordinal)
                    || m.propertyPath.StartsWith("m_LocalScale", StringComparison.Ordinal)));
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

        void Check(Transform instanceRoot, string prefab, HashSet<Mesh> meshes)
        {
            string why = Mismatch(instanceRoot, model, meshes);
            if (why != null) refusals.Add((prefab != null ? $"in '{prefab}', " : "") + why);
        }

        /// <summary>
        /// Why moving <paramref name="instanceRoot"/> by the pivot would not keep its meshes in place, or
        /// null: a mesh node of the model shows another mesh than the model's (an edit not saved into the
        /// FBX), or stands against the root otherwise than in the model (a position, rotation or scale
        /// override below the root), so the shift made from the model's placement would not cancel there;
        /// or an object added to the instance shows one of the model's meshes, which moves with the file.
        /// </summary>
        internal static string Mismatch(Transform instanceRoot, GameObject model, HashSet<Mesh> meshes = null)
        {
            var modelRoot = model.transform;
            foreach (var filter in instanceRoot.GetComponentsInChildren<MeshFilter>(true))
            {
                var source = PrefabUtility.GetCorrespondingObjectFromOriginalSource(filter);
                if (source == null || !source.transform.IsChildOf(modelRoot))
                {
                    if (meshes != null && filter.sharedMesh != null && meshes.Contains(filter.sharedMesh))
                        return $"'{instanceRoot.name}/{filter.name}' was added to the instance and shows the model's mesh '{filter.sharedMesh.name}', which moves with the file: remove it or use a copy of the mesh first";
                    continue;
                }
                if (filter.sharedMesh != source.sharedMesh)
                    return $"'{instanceRoot.name}/{filter.name}' shows '{(filter.sharedMesh != null ? filter.sharedMesh.name : "no mesh")}' instead of the model's mesh (an edit not saved into the FBX): save it or revert it first";
                var placed = instanceRoot.worldToLocalMatrix * filter.transform.localToWorldMatrix;
                var expected = modelRoot.worldToLocalMatrix * source.transform.localToWorldMatrix;
                if (!CollisionConsumers.SameMatrix(placed, expected, 1e-4f))
                    return $"'{instanceRoot.name}/{filter.name}' is moved, turned or scaled against its root otherwise than in the model: revert that override first";
            }
            if (meshes != null)
                foreach (var collider in instanceRoot.GetComponentsInChildren<MeshCollider>(true))
                {
                    if (collider.sharedMesh == null || FromModel(collider, modelRoot)) continue;
                    bool modelMesh = meshes.Contains(collider.sharedMesh);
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
                    // mesh of the model whose node stands like this one against the root.
                    var meshNode = modelMesh ? modelRoot.GetComponentsInChildren<MeshFilter>(true).FirstOrDefault(f => f.sharedMesh == collider.sharedMesh) : null;
                    bool alike = meshNode != null && CollisionConsumers.SameMatrix(
                        modelRoot.worldToLocalMatrix * node.localToWorldMatrix, modelRoot.worldToLocalMatrix * meshNode.transform.localToWorldMatrix, 1e-4f);
                    if (!alike)
                        return $"'{instanceRoot.name}/{collider.name}' has a MeshCollider with '{collider.sharedMesh.name}', whose points do not move with the model's: it would part from the model; regenerate it after the pivot move, or remove it first";
                }
            return null;
        }

        static bool IsModel(GameObject instanceRoot, GameObject model)
            => PrefabUtility.GetCorrespondingObjectFromOriginalSource(instanceRoot) == model;

        /// <summary>
        /// Keeps every instance where it was after the pivot moved to <paramref name="pivot"/> (root
        /// space). Returns the scene roots moved, the prefab assets saved and the added objects and
        /// components moved back.
        /// </summary>
        internal (int scene, int prefabs, int added) Apply(Vector3 pivot)
        {
            int movedScene = 0, savedPrefabs = 0, added = 0;
            foreach (var instance in scene.Where(i => i.root != null))
            {
                if (instance.move)
                {
                    Undo.RecordObject(instance.root, "Move Pivot");
                    Place(instance.root, instance, pivot);
                    movedScene++;
                }
                added += KeepAdded(instance.root, instance.root, pivot, true, model.transform);
            }
            foreach (var entry in prefabs)
            {
                int addedHere = 0;
                bool saved = CollisionConsumers.WithContents(entry.Key, contents =>
                {
                    bool changed = false;
                    foreach (var instance in entry.Value)
                    {
                        var t = FindBelow(contents.transform, instance.path);
                        if (t == null || !IsModel(t.gameObject, model)) continue;
                        if (instance.move)
                        {
                            Place(t, instance, pivot);
                            changed = true;
                        }
                        int kept = KeepAdded(t, t, pivot, false, model.transform);
                        addedHere += kept;
                        changed |= kept > 0;
                    }
                    return changed;
                });
                if (!saved) continue;
                savedPrefabs++;
                added += addedHere;
            }
            return (movedScene, savedPrefabs, added);
        }

        // The instance's root by the pivot, from where it stood when scanned: a base saved since has not moved it twice.
        static void Place(Transform t, Instance scanned, Vector3 pivot)
        {
            t.localPosition = PivotMove.MovedPosition(scanned.position, scanned.rotation, scanned.scale, pivot);
            PrefabUtility.RecordPrefabInstancePropertyModifications(t);
        }

        // What stands on the instance under instanceRoot without coming from the model, from node down:
        // added at this level, or added below and placed by this level's override. Each takes the meshes'
        // move in its node's space. Only the model's own nodes are walked into: what hangs under an
        // addition moves with it.
        static int KeepAdded(Transform instanceRoot, Transform node, Vector3 pivot, bool undo, Transform modelRoot)
        {
            var offset = PivotMove.MeshOffset(instanceRoot.worldToLocalMatrix * node.localToWorldMatrix, pivot);
            int kept = 0;
            foreach (var component in node.GetComponents<Component>())
            {
                if (component == null || FromModel(component, modelRoot)) continue;
                if (!PrefabUtility.IsAddedComponentOverride(component) && !Overridden(component, "m_Center", "m_LocalReferencePoint")) continue;
                if (Shift(component, offset, undo)) kept++;
            }
            for (int i = 0; i < node.childCount; i++)
            {
                var child = node.GetChild(i);
                if (FromModel(child, modelRoot)) kept += KeepAdded(instanceRoot, child, pivot, undo, modelRoot);
                else if (PrefabUtility.IsAddedGameObjectOverride(child.gameObject) || Overridden(child, "m_LocalPosition"))
                {
                    if (undo) Undo.RecordObject(child, "Move Pivot");
                    child.localPosition += offset;
                    Recorded(child);
                    kept++;
                }
            }
            return kept;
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

        // A component placed in its object's space by a point of its own.
        static bool Shift(Component component, Vector3 offset, bool undo)
        {
            switch (component)
            {
                case BoxCollider box:
                    Record(box, undo);
                    box.center += offset;
                    Recorded(box);
                    return true;
                case SphereCollider sphere:
                    Record(sphere, undo);
                    sphere.center += offset;
                    Recorded(sphere);
                    return true;
                case CapsuleCollider capsule:
                    Record(capsule, undo);
                    capsule.center += offset;
                    Recorded(capsule);
                    return true;
                case LODGroup group:
                    Record(group, undo);
                    group.localReferencePoint += offset;
                    Recorded(group);
                    return true;
                default:
                    return false;
            }
        }

        // An object of a prefab instance keeps the change as an override only once it is recorded.
        static void Recorded(UnityEngine.Object target)
        {
            if (PrefabUtility.IsPartOfPrefabInstance(target)) PrefabUtility.RecordPrefabInstancePropertyModifications(target);
        }

        static void Record(UnityEngine.Object target, bool undo)
        {
            if (undo) Undo.RecordObject(target, "Move Pivot");
        }
    }
}
