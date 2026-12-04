using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.UnityMeshLab
{
    // Whether what the editor reports as changed touches what a calculation read from a scene: its geometry, its colliders and
    // the objects its zones are found by. A light probe group does not (writing one is what a result is for; its object does when it also carries geometry), nor does a
    // component that is neither a transform nor geometry. Reads Unity objects: main thread.
    internal static class ProbeSceneChanges
    {
        // One batch of changes, as ObjectChangeEvents.changesPublished gives it. Changes to assets are not looked at.
        public static bool Affects(ref ObjectChangeEventStream stream, Scene scene, bool probeUsers = false)
        {
            for (int i = 0; i < stream.length; i++)
            {
                switch (stream.GetEventType(i))
                {
                    case ObjectChangeKind.ChangeScene:
                        stream.GetChangeSceneEvent(i, out var whole);
                        if (whole.scene == scene) return true;
                        break;
                    case ObjectChangeKind.ChangeGameObjectOrComponentProperties:
                        stream.GetChangeGameObjectOrComponentPropertiesEvent(i, out var properties);
                        if (properties.scene == scene && Matters(EditorUtility.InstanceIDToObject(properties.instanceId), probeUsers)) return true;
                        break;
                    case ObjectChangeKind.ChangeGameObjectStructure:
                        stream.GetChangeGameObjectStructureEvent(i, out var structure);
                        if (structure.scene == scene && Matters(EditorUtility.InstanceIDToObject(structure.instanceId), probeUsers)) return true;
                        break;
                    case ObjectChangeKind.ChangeGameObjectStructureHierarchy:
                        stream.GetChangeGameObjectStructureHierarchyEvent(i, out var hierarchy);
                        if (hierarchy.scene == scene && Matters(EditorUtility.InstanceIDToObject(hierarchy.instanceId), probeUsers)) return true;
                        break;
                    case ObjectChangeKind.CreateGameObjectHierarchy:
                        stream.GetCreateGameObjectHierarchyEvent(i, out var created);
                        if (created.scene == scene && Matters(EditorUtility.InstanceIDToObject(created.instanceId), probeUsers)) return true;
                        break;
                    case ObjectChangeKind.ChangeGameObjectParent:
                        stream.GetChangeGameObjectParentEvent(i, out var parent);
                        if ((parent.previousScene == scene || parent.newScene == scene) && Matters(EditorUtility.InstanceIDToObject(parent.instanceId), probeUsers)) return true;
                        break;
                    // What was destroyed or replaced cannot be asked what it was.
                    case ObjectChangeKind.DestroyGameObjectHierarchy:
                        stream.GetDestroyGameObjectHierarchyEvent(i, out var destroyed);
                        if (destroyed.scene == scene) return true;
                        break;
                    case ObjectChangeKind.UpdatePrefabInstances:
                        stream.GetUpdatePrefabInstancesEvent(i, out var prefabs);
                        if (prefabs.scene == scene) return true;
                        break;
                }
            }
            return false;
        }

        // One changed object: a game object, or the component of it that changed. An object the editor no longer has counts.
        public static bool Matters(Object changed, bool probeUsers = false)
        {
            var component = changed as Component;
            var gameObject = component != null ? component.gameObject : changed as GameObject;
            if (gameObject == null)
                return true;
            // Prediction also reads standalone probe anchors and custom proxy volumes. Keep the placement run's default
            // policy, but invalidate this broader snapshot when those sample positions can move.
            if (probeUsers && (component is Transform || component is LightProbeProxyVolume))
                return true;
            if (component is LightProbeGroup)
                return false;
            bool geometry = gameObject.GetComponentInChildren<Renderer>(true) != null || gameObject.GetComponentInChildren<Collider>(true) != null;
            // A probe group's own object, written or moved, with nothing seen and nothing stopping the player on it or under it.
            if (!geometry && gameObject.TryGetComponent<LightProbeGroup>(out _))
                return false;
            if (component == null || component is Renderer || component is Collider || component is MeshFilter || component is LODGroup)
                return true;
            // A move matters when something under it is seen or stops the player.
            return component is Transform && geometry;
        }
    }
}
