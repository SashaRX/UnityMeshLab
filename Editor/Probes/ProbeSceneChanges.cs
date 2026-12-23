using System.Collections.Generic;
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
        // The objects of the probe groups a draft was written to, each with its group, by instance ID, while they hold nothing but
        // the group: deleted (an Undo of the write among it), an object cannot be asked any more what it was. The IDs stay after
        // their object: a Redo gives the object back under them, and it can go again.
        static readonly Dictionary<int, int> WrittenGroups = new Dictionary<int, int>();
        // The probe groups the tab wrote and their objects, by instance ID, also with geometry beside the group (TellsOfAWrite).
        static readonly HashSet<int> OwnWrites = new HashSet<int>();

        // The tab wrote this group: its deletion changes nothing a calculation read, nor does the mark the write leaves on its
        // scene. Called in the event of the write, before the editor tells of it.
        public static void Remember(LightProbeGroup written)
        {
            if (written == null)
                return;
            OwnWrites.Add(written.GetInstanceID());
            OwnWrites.Add(written.gameObject.GetInstanceID());
            if (Matters(written.gameObject))
                return;
            if (WrittenGroups.Count == 0)
            {
                ObjectChangeEvents.changesPublished -= OnChanges;
                ObjectChangeEvents.changesPublished += OnChanges;
            }
            WrittenGroups[written.gameObject.GetInstanceID()] = written.GetInstanceID();
        }

        static bool WasWrittenGroup(int id) => WrittenGroups.ContainsKey(id) || WrittenGroups.ContainsValue(id);

        // A changed object by its ID. One gone again within the batch counts, but for a group the tab wrote: the Undo of a write
        // may tell of the group taken off its object, or changed, beside the object's deletion.
        static bool Counts(int id)
        {
            var changed = EditorUtility.InstanceIDToObject(id);
            return changed != null ? Matters(changed) : !WasWrittenGroup(id);
        }

        static void OnChanges(ref ObjectChangeEventStream stream) => ForgetGroupsWithGeometry();

        // A model put on or under such a group since makes its deletion one that counts. Looked at after every change: only then
        // is the object still there to be asked.
        internal static void ForgetGroupsWithGeometry()
        {
            foreach (int id in new List<int>(WrittenGroups.Keys))
            {
                var group = EditorUtility.InstanceIDToObject(id) as GameObject;
                if (group != null && Matters(group))
                    WrittenGroups.Remove(id);
            }
        }

        // Whether the batch tells of a probe group of this scene that the tab wrote: made, written or deleted. A write that marks
        // its group with EditorUtility.SetDirty marks the group's whole scene as changed too, and the editor tells of that mark
        // (ChangeScene) beside the group's own change, with no word of what changed: it is the write's then, not a wall's. Beside
        // any other group the mark counts: a tool that builds a level with its probes marks the scene for the walls too.
        public static bool TellsOfAWrite(ref ObjectChangeEventStream stream, Scene scene)
        {
            for (int i = 0; i < stream.length; i++)
            {
                switch (stream.GetEventType(i))
                {
                    case ObjectChangeKind.ChangeGameObjectOrComponentProperties:
                        stream.GetChangeGameObjectOrComponentPropertiesEvent(i, out var properties);
                        if (properties.scene == scene && OwnWrites.Contains(properties.instanceId)) return true;
                        break;
                    case ObjectChangeKind.ChangeGameObjectStructure:
                        stream.GetChangeGameObjectStructureEvent(i, out var structure);
                        if (structure.scene == scene && OwnWrites.Contains(structure.instanceId)) return true;
                        break;
                    case ObjectChangeKind.CreateGameObjectHierarchy:
                        stream.GetCreateGameObjectHierarchyEvent(i, out var created);
                        if (created.scene == scene && OwnWrites.Contains(created.instanceId)) return true;
                        break;
                    case ObjectChangeKind.DestroyGameObjectHierarchy:
                        stream.GetDestroyGameObjectHierarchyEvent(i, out var destroyed);
                        if (destroyed.scene == scene && OwnWrites.Contains(destroyed.instanceId)) return true;
                        break;
                }
            }
            return false;
        }

        // One batch of changes, as ObjectChangeEvents.changesPublished gives it. Changes to assets are not looked at.
        public static bool Affects(ref ObjectChangeEventStream stream, Scene scene)
        {
            for (int i = 0; i < stream.length; i++)
            {
                switch (stream.GetEventType(i))
                {
                    case ObjectChangeKind.ChangeScene:
                        stream.GetChangeSceneEvent(i, out var whole);
                        if (whole.scene == scene && !TellsOfAWrite(ref stream, scene)) return true;
                        break;
                    case ObjectChangeKind.ChangeGameObjectOrComponentProperties:
                        stream.GetChangeGameObjectOrComponentPropertiesEvent(i, out var properties);
                        if (properties.scene == scene && Counts(properties.instanceId)) return true;
                        break;
                    case ObjectChangeKind.ChangeGameObjectStructure:
                        stream.GetChangeGameObjectStructureEvent(i, out var structure);
                        if (structure.scene == scene && Counts(structure.instanceId)) return true;
                        break;
                    case ObjectChangeKind.ChangeGameObjectStructureHierarchy:
                        stream.GetChangeGameObjectStructureHierarchyEvent(i, out var hierarchy);
                        if (hierarchy.scene == scene && Counts(hierarchy.instanceId)) return true;
                        break;
                    case ObjectChangeKind.CreateGameObjectHierarchy:
                        stream.GetCreateGameObjectHierarchyEvent(i, out var created);
                        if (created.scene == scene && Counts(created.instanceId)) return true;
                        break;
                    case ObjectChangeKind.ChangeGameObjectParent:
                        stream.GetChangeGameObjectParentEvent(i, out var parent);
                        if ((parent.previousScene == scene || parent.newScene == scene) && Counts(parent.instanceId)) return true;
                        break;
                    // What was destroyed or replaced cannot be asked what it was; a group the tab wrote is known.
                    case ObjectChangeKind.DestroyGameObjectHierarchy:
                        stream.GetDestroyGameObjectHierarchyEvent(i, out var destroyed);
                        if (destroyed.scene == scene && !WasWrittenGroup(destroyed.instanceId)) return true;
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
        public static bool Matters(Object changed)
        {
            var component = changed as Component;
            var gameObject = component != null ? component.gameObject : changed as GameObject;
            if (gameObject == null)
                return true;
            if (component is LightProbeGroup)
                return false;
            if (ProbeBakeryLights.IsSource(component))
                return true;
            bool geometry = gameObject.GetComponentInChildren<Renderer>(true) != null || gameObject.GetComponentInChildren<Collider>(true) != null
                || gameObject.GetComponentInChildren<Light>(true) != null
                || ((component == null || component is Transform) && ProbeBakeryLights.HasSourceBelow(gameObject));
            // A probe group's own object, written or moved, with nothing seen and nothing stopping the player on it or under it.
            if (!geometry && gameObject.TryGetComponent<LightProbeGroup>(out _))
                return false;
            if (component == null || component is Renderer || component is Collider || component is MeshFilter || component is LODGroup || component is Light)
                return true;
            // A move matters when something under it is seen or stops the player.
            return component is Transform && geometry;
        }
    }
}
