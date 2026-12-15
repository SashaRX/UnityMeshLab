// EditTargetChanges.cs — what a batch of the editor's object changes does to the shown model's levels (the hub's
// Target fold): nothing (a change outside the shown object), its overrides only (a property of the shown object), or
// the whole chain (its structure, a mesh it renders, its parent, an object destroyed, an asset, a prefab update).
// Reading the chain walks every mesh of the shown object and counting its overrides is PrefabUtility calls of up to
// ~100 ms each, and a drag in the Scene view publishes a batch every frame: the hub forgot the chain on each one and
// read it again in the next frame of the window, which held the editor through the whole drag. The hub now acts on
// the answer once the changes stop (UvToolHub.AfterObjectChangesStop).

using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static class EditTargetChanges
    {
        /// <summary>What a batch of changes asks of the Target fold, in rising order: a larger one covers a smaller.</summary>
        internal enum Effect { None, Overrides, Chain }

        /// <summary>What the changes in <paramref name="stream"/> do to the chain of <paramref name="shown"/> (main thread).</summary>
        internal static Effect Of(ref ObjectChangeEventStream stream, GameObject shown)
        {
            if (shown == null) return Effect.None;
            var root = shown.transform;
            var effect = Effect.None;
            for (int i = 0; i < stream.length && effect != Effect.Chain; i++)
            {
                var one = OfEvent(ref stream, i, root);
                if (one > effect) effect = one;
            }
            return effect;
        }

        static Effect OfEvent(ref ObjectChangeEventStream stream, int i, Transform root)
        {
            switch (stream.GetEventType(i))
            {
                case ObjectChangeKind.ChangeGameObjectOrComponentProperties:
                    stream.GetChangeGameObjectOrComponentPropertiesEvent(i, out var properties);
                    return OfProperties(EditorUtility.InstanceIDToObject(properties.instanceId), root);
                case ObjectChangeKind.ChangeGameObjectStructure:
                    stream.GetChangeGameObjectStructureEvent(i, out var structure);
                    return Inside(structure.instanceId, root) ? Effect.Chain : Effect.None;
                case ObjectChangeKind.ChangeGameObjectStructureHierarchy:
                    stream.GetChangeGameObjectStructureHierarchyEvent(i, out var hierarchy);
                    return Inside(hierarchy.instanceId, root) ? Effect.Chain : Effect.None;
                case ObjectChangeKind.CreateGameObjectHierarchy:
                    stream.GetCreateGameObjectHierarchyEvent(i, out var created);
                    return Inside(created.instanceId, root) ? Effect.Chain : Effect.None;
                case ObjectChangeKind.ChangeGameObjectParent:
                    stream.GetChangeGameObjectParentEvent(i, out var parent);
                    // Moved in (it is inside now) or moved out (its old parent is).
                    return Inside(parent.instanceId, root) || Inside(parent.previousParentInstanceId, root) ? Effect.Chain : Effect.None;
                default:
                    // An object destroyed (no longer there to ask where it was), a scene, an asset, a prefab update, an order.
                    return Effect.Chain;
            }
        }

        static Effect OfProperties(Object changed, Transform root)
        {
            var gameObject = GameObjectOf(changed);
            if (gameObject == null) return Effect.Chain;
            if (!gameObject.transform.IsChildOf(root)) return Effect.None;
            // A mesh set: the models the object renders may be others now.
            return changed is MeshFilter || changed is SkinnedMeshRenderer ? Effect.Chain : Effect.Overrides;
        }

        static bool Inside(int instanceId, Transform root)
        {
            var gameObject = GameObjectOf(EditorUtility.InstanceIDToObject(instanceId));
            return gameObject != null && gameObject.transform.IsChildOf(root);
        }

        // The object a change names, or the object of the component it names; null for one destroyed or an asset that is neither.
        static GameObject GameObjectOf(Object changed) => changed is Component component ? component.gameObject : changed as GameObject;
    }
}
