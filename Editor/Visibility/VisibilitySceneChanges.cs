// VisibilitySceneChanges.cs — whether an edit in the open scenes can change what a visibility run found, and in which words
// to say so. A run reads the shown renderers with their meshes and materials, the terrains and where the player walks; an
// edit of anything else (a light, a script's field, a probe group, a renamed object, an empty one, the order in the
// Hierarchy, a material's colour) leaves its result as good as it was. With the renderers and materials the run read
// (VisibilityScene.readRenderers, readMaterials) an object whose name alone changed is told from one turned off; without
// them (a result kept from an earlier session) every edit of an object with geometry counts. What was deleted cannot be
// asked what it was: it counts, unless it was made since and held nothing. Reads Unity objects: main thread.

using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SashaRX.UnityMeshLab
{
    internal static class VisibilitySceneChanges
    {
        /// <summary>What a run read, for telling a change of it from any other; the default: not known.</summary>
        internal struct Read
        {
            // By instance id: VisibilityScene.readRenderers and readMaterials. Null: not known.
            public Dictionary<int, int> renderers;
            public Dictionary<int, string> materials;
            public VisibilitySettings settings;
            // The renderers the tab turned on or off since, with what else of them bears on the view (ViewSignature): no
            // change of theirs that leaves it alone counts.
            public Dictionary<int, string> toggled;
        }

        // Objects made since that held no geometry: their deletion changes nothing. Kept small.
        static readonly HashSet<int> CreatedEmpty = new HashSet<int>();
        const int MostCreated = 4096;
        // An object with more renderers under it than this is not looked through: its edit counts.
        const int MostRenderers = 4096;

        /// <summary>
        /// The first of a batch of changes that a run's result does not survive, in words that go on after "since the
        /// result": "'Crate_03' moved". Null when none does.
        /// </summary>
        internal static string First(ref ObjectChangeEventStream stream, in Read read)
        {
            for (int i = 0; i < stream.length; i++)
            {
                string what = One(ref stream, i, read);
                if (what != null) return what;
            }
            return null;
        }

        static string One(ref ObjectChangeEventStream stream, int i, in Read read)
        {
            switch (stream.GetEventType(i))
            {
                case ObjectChangeKind.ChangeGameObjectOrComponentProperties:
                    stream.GetChangeGameObjectOrComponentPropertiesEvent(i, out var properties);
                    return Changed(EditorUtility.InstanceIDToObject(properties.instanceId), read);
                case ObjectChangeKind.CreateGameObjectHierarchy:
                {
                    stream.GetCreateGameObjectHierarchyEvent(i, out var e);
                    var made = EditorUtility.InstanceIDToObject(e.instanceId) as GameObject;
                    // Made and gone again within the batch.
                    if (made == null) return null;
                    if (HasGeometry(made, false)) return Named(made) + " was added";
                    if (CreatedEmpty.Count >= MostCreated) CreatedEmpty.Clear();
                    CreatedEmpty.Add(e.instanceId);
                    return null;
                }
                case ObjectChangeKind.DestroyGameObjectHierarchy:
                    stream.GetDestroyGameObjectHierarchyEvent(i, out var destroyed);
                    return CreatedEmpty.Contains(destroyed.instanceId) ? null : "an object was deleted";
                case ObjectChangeKind.ChangeGameObjectParent:
                    stream.GetChangeGameObjectParentEvent(i, out var parent);
                    return Of(parent.instanceId, "was put under another object");
                case ObjectChangeKind.ChangeGameObjectStructure:
                {
                    // A component added or removed; what was removed cannot be asked, what is left can.
                    stream.GetChangeGameObjectStructureEvent(i, out var e);
                    var go = EditorUtility.InstanceIDToObject(e.instanceId) as GameObject;
                    return go != null && HoldsGeometry(go) ? "a component of " + Named(go) + " was added or removed" : null;
                }
                case ObjectChangeKind.ChangeGameObjectStructureHierarchy:
                    stream.GetChangeGameObjectStructureHierarchyEvent(i, out var hierarchy);
                    return Of(hierarchy.instanceId, "changed with what is under it");
                case ObjectChangeKind.UpdatePrefabInstances:
                {
                    stream.GetUpdatePrefabInstancesEvent(i, out var e);
                    for (int n = 0; n < e.instanceIds.Length; n++)
                    {
                        string what = Of(e.instanceIds[n], "was updated from its prefab");
                        if (what != null) return what;
                    }
                    return null;
                }
                case ObjectChangeKind.ChangeScene:
                    stream.GetChangeSceneEvent(i, out var whole);
                    return "scene '" + whole.scene.name + "' changed as a whole";
                case ObjectChangeKind.ChangeAssetObjectProperties:
                    stream.GetChangeAssetObjectPropertiesEvent(i, out var asset);
                    return AssetChanged(EditorUtility.InstanceIDToObject(asset.instanceId), read);
                default:
                    // Children in another order, an asset made or deleted (what uses it says so itself).
                    return null;
            }
        }

        // An object by its id, when it holds geometry on it or under it; one that is gone counts.
        static string Of(int id, string words)
        {
            var go = EditorUtility.InstanceIDToObject(id) as GameObject;
            if (go == null) return "an object was deleted";
            return HasGeometry(go, true) ? Named(go) + " " + words : null;
        }

        /// <summary>One object whose properties changed: a game object (its name, layer, activity) or a component of one.</summary>
        internal static string Changed(Object changed, in Read read)
        {
            var component = changed as Component;
            var go = component != null ? component.gameObject : changed as GameObject;
            if (go == null) return changed == null ? "an object was deleted" : null;
            if (component is Transform) return HasGeometry(go, false) ? Named(go) + " moved" : null;
            if (component == null) return HasGeometry(go, true) && !SameShown(go, read) ? Named(go) + " was turned on or off, or changed its layer" : null;
            if (component is Renderer renderer) return SameView(renderer, read) ? null : Named(go) + " looks different";
            if (component is MeshFilter) return HasGeometry(go, false) ? Named(go) + " has another mesh" : null;
            if (component is LODGroup) return "the LOD Group of " + Named(go) + " changed";
            if (VisibilityWalkingChanges.Walked(component)) return "a " + ObjectNames.NicifyVariableName(component.GetType().Name) + " of " + Named(go) + " changed";
            // A light, a script, a probe group, an audio source.
            return null;
        }

        // Whether the renderer shows as the run read it, or was turned on or off by the tab and shows what it did.
        static bool SameView(Renderer renderer, in Read read)
        {
            string now = VisibilityScene.ViewSignature(renderer);
            int id = renderer.GetInstanceID();
            if (read.toggled != null && read.toggled.TryGetValue(id, out var signature) && signature == now) return true;
            if (read.renderers == null || read.settings == null) return false;
            bool was = read.renderers.TryGetValue(id, out int hash), shown = Shown(renderer, read.settings);
            return was == shown && (!was || hash == now.GetHashCode());
        }

        static bool Shown(Renderer renderer, VisibilitySettings settings) =>
            VisibilityScene.Renderable(renderer) && VisibilityScene.Wanted(renderer.gameObject, settings);

        // Whether the renderers on the object and under it are shown where the run read them, and only there: its activity and
        // layer are what they were, and its name alone changed. An object with colliders and no renderer cannot tell.
        static bool SameShown(GameObject go, in Read read)
        {
            // Static only judges by the object's static flags, which change by the same event as its name.
            if (read.renderers == null || read.settings == null || read.settings.staticOnly) return false;
            var renderers = go.GetComponentsInChildren<Renderer>(true);
            if (renderers.Length == 0 || renderers.Length > MostRenderers) return false;
            foreach (var renderer in renderers)
            {
                int id = renderer.GetInstanceID();
                if (read.toggled != null && read.toggled.ContainsKey(id)) continue;
                if (read.renderers.ContainsKey(id) != Shown(renderer, read.settings)) return false;
            }
            return true;
        }

        /// <summary>An asset edited in memory: a mesh, a terrain's data, a material the run read that blocks otherwise now.</summary>
        internal static string AssetChanged(Object asset, in Read read)
        {
            if (asset is Material material)
            {
                if (read.materials == null) return "the material '" + material.name + "' changed";
                return read.materials.TryGetValue(material.GetInstanceID(), out var was) && was != VisibilityScene.SurfaceSignature(material)
                    ? "the material '" + material.name + "' changed" : null;
            }
            if (asset is Mesh mesh) return "the mesh '" + mesh.name + "' changed";
            if (asset is TerrainData) return "a terrain changed";
            return null;
        }

        // Something seen or walked on or against, on the object or under it.
        static bool HasGeometry(GameObject go, bool inactive)
        {
            if (go.GetComponentInChildren<Renderer>(inactive) != null || go.GetComponentInChildren<Collider>(inactive) != null
                || go.GetComponentInChildren<Terrain>(inactive) != null) return true;
            foreach (var behaviour in go.GetComponentsInChildren<Behaviour>(inactive))
                if (behaviour != null && VisibilityWalkingChanges.Walked(behaviour)) return true;
            return false;
        }

        // The same on the object itself.
        static bool HoldsGeometry(GameObject go)
        {
            foreach (var component in go.GetComponents<Component>())
                if (component != null && (component is Renderer || component is MeshFilter || component is LODGroup || VisibilityWalkingChanges.Walked(component)))
                    return true;
            return false;
        }

        static string Named(GameObject go) => "'" + go.name + "'";
    }
}
