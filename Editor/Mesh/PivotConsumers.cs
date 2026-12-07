// PivotConsumers.cs — the objects that show a model whose pivot moves (PivotMove), kept in place.
//
// After the move every mesh of the model lies -P from where it lay against the model's root (P the
// new pivot in the root's space). Whoever owns an instance's placement moves its root by +P:
//   - a scene, for an instance that is no part of another prefab's instance there;
//   - a prefab asset, for an instance it holds (its own root excepted: a variant of the model is
//     placed by whoever uses it).
// What was added to an instance at that level (a child object, a box, sphere or capsule collider,
// a LODGroup) stood against the old geometry; it takes the same -P in its node's space. What came
// with a base (the model, a variant) is fixed in that base, once. MeshColliders follow their mesh.
//
// Scan before the write, Apply after it: scene objects with Undo, prefab assets saved.

using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal sealed class PivotConsumers
    {
        readonly List<Transform> scene = new List<Transform>();
        readonly List<string> prefabs = new List<string>();
        GameObject model;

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
                    if (PrefabUtility.IsOutermostPrefabInstanceRoot(t.gameObject) && IsModel(t.gameObject, model)) consumers.scene.Add(t);
                    if (t.TryGetComponent(out MeshFilter filter) && filter.sharedMesh != null && meshes.Contains(filter.sharedMesh)
                        && !PrefabUtility.IsPartOfPrefabInstance(filter)) consumers.Unpacked++;
                }
            consumers.prefabs.AddRange(CollisionConsumers.DependentPrefabs(fbxPath));
            return consumers;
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
            foreach (var root in scene.Where(t => t != null))
            {
                Undo.RecordObject(root, "Move Pivot");
                root.localPosition = PivotMove.MovedPosition(root.localPosition, root.localRotation, root.localScale, pivot);
                PrefabUtility.RecordPrefabInstancePropertyModifications(root);
                added += KeepAdded(root, root, pivot, true);
                movedScene++;
            }
            foreach (string path in prefabs)
            {
                int addedHere = 0;
                bool saved = CollisionConsumers.WithContents(path, contents =>
                {
                    bool changed = false;
                    foreach (var t in contents.GetComponentsInChildren<Transform>(true))
                    {
                        if (!PrefabUtility.IsOutermostPrefabInstanceRoot(t.gameObject) || !IsModel(t.gameObject, model)) continue;
                        if (t != contents.transform)
                        {
                            t.localPosition = PivotMove.MovedPosition(t.localPosition, t.localRotation, t.localScale, pivot);
                            changed = true;
                        }
                        int kept = KeepAdded(t, t, pivot, false);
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

        // What was added to the instance under instanceRoot at this level, from node down: each
        // added child and added collider or LODGroup takes the meshes' move in its node's space.
        static int KeepAdded(Transform instanceRoot, Transform node, Vector3 pivot, bool undo)
        {
            var offset = PivotMove.MeshOffset(instanceRoot.worldToLocalMatrix * node.localToWorldMatrix, pivot);
            int kept = 0;
            foreach (var component in node.GetComponents<Component>())
            {
                if (component == null || !PrefabUtility.IsAddedComponentOverride(component)) continue;
                if (Shift(component, offset, undo)) kept++;
            }
            for (int i = 0; i < node.childCount; i++)
            {
                var child = node.GetChild(i);
                if (PrefabUtility.IsAddedGameObjectOverride(child.gameObject))
                {
                    if (undo) Undo.RecordObject(child, "Move Pivot");
                    child.localPosition += offset;
                    kept++;
                }
                else kept += KeepAdded(instanceRoot, child, pivot, undo);
            }
            return kept;
        }

        // A component placed in its object's space by a point of its own.
        static bool Shift(Component component, Vector3 offset, bool undo)
        {
            switch (component)
            {
                case BoxCollider box:
                    Record(box, undo);
                    box.center += offset;
                    return true;
                case SphereCollider sphere:
                    Record(sphere, undo);
                    sphere.center += offset;
                    return true;
                case CapsuleCollider capsule:
                    Record(capsule, undo);
                    capsule.center += offset;
                    return true;
                case LODGroup group:
                    Record(group, undo);
                    group.localReferencePoint += offset;
                    return true;
                default:
                    return false;
            }
        }

        static void Record(UnityEngine.Object target, bool undo)
        {
            if (undo) Undo.RecordObject(target, "Move Pivot");
        }
    }
}
