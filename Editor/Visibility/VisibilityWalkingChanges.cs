// VisibilityWalkingChanges.cs — whether an edit in the open scenes touches where the player walks (the walking the places
// lie on), so the walking read for them is kept across edits that do not: a tab that swaps a model's meshes for its
// working copies and back, a light, a script's field, a probe group, a renamed object with nothing under it that stops the
// player. What the walking is read from: the colliders (what the NavMeshes are built from, the walls), the NavMesh and
// A* Pathfinding components, terrains, and the build region of each scene (VisibilityScene.WalkingRead.NavigationRegionSteps:
// the objects judged and the colliders, padded) — a renderer touches the walking only when it now reaches past the region
// the walking was built over (a region that would shrink leaves walking the objects no longer stand over: places where
// nothing is judged, no harm to a run). What cannot be told after the fact (an object destroyed, a component added or
// removed, a scene changed whole, prefab instances updated) touches it, unless the object was created since and touched
// nothing then. Reads Unity objects: main thread.

using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace SashaRX.UnityMeshLab
{
    internal static class VisibilityWalkingChanges
    {
        // A subtree with more renderers than this is not looked through: the change touches the walking.
        const int MostRenderers = 4096;

        // Objects created since that touched nothing (no collider, no NavMesh, every renderer inside the region): their
        // destruction touches nothing either. Kept small: an id seen once and dropped when the set grows.
        static readonly HashSet<int> CreatedApart = new HashSet<int>();
        const int MostCreated = 4096;

        // The meshes NavMesh builds of a walking read were made of (the walls read keeps its own: VisibilityWalls).
        static readonly HashSet<int> ColliderMeshes = new HashSet<int>();
        const int MostMeshes = 1 << 16;

        /// <summary>Notes the meshes a NavMesh build read from its mesh colliders (main thread).</summary>
        internal static void NoteColliderMeshes(IEnumerable<int> meshes)
        {
            if (ColliderMeshes.Count >= MostMeshes) ColliderMeshes.Clear();
            ColliderMeshes.UnionWith(meshes);
        }

        // The meshes of the renderers a build region was made of, with their bounds as read: an edit that moves a mesh's
        // bounds moves the region (WalkingRead.NavigationRegionSteps); one that keeps them (colours, UVs) does not.
        static readonly Dictionary<int, Bounds> RegionMeshes = new Dictionary<int, Bounds>();

        /// <summary>Notes the meshes of an object's renderers that set a build region, with their bounds (main thread).</summary>
        internal static void NoteRegionMeshes(GameObject gameObject)
        {
            if (gameObject == null) return;
            if (RegionMeshes.Count >= MostMeshes) RegionMeshes.Clear();
            foreach (var renderer in gameObject.GetComponentsInChildren<Renderer>(false))
            {
                Mesh mesh = renderer is SkinnedMeshRenderer skinned ? skinned.sharedMesh
                    : renderer.TryGetComponent<MeshFilter>(out var filter) ? filter.sharedMesh : null;
                if (mesh != null) RegionMeshes[mesh.GetInstanceID()] = mesh.bounds;
            }
        }

        // Whether a mesh that set a build region has bounds other than those read.
        static bool RegionMeshMoved(Mesh mesh) =>
            RegionMeshes.TryGetValue(mesh.GetInstanceID(), out var bounds) && bounds != mesh.bounds;

        /// <summary>
        /// A walking was read or taken anew (main thread): objects created before it are judged by what they are now, so a
        /// created object that has since got a collider is no longer let go when it is destroyed.
        /// </summary>
        internal static void Read() => CreatedApart.Clear();

        /// <summary>
        /// Whether a batch of changes touches the walkings read (their regions say where a renderer may stand); toggled: the
        /// renderers the Visibility tab turned on or off itself, with what of them bears on the view (no change then).
        /// walkings null: their regions are not known (kept on disk only), and any renderer may touch them.
        /// </summary>
        internal static bool Touch(ref ObjectChangeEventStream stream, Dictionary<int, string> toggled, IEnumerable<VisibilityWalking> walkings)
        {
            List<VisibilityWalking> read = null;
            for (int i = 0; i < stream.length; i++)
            {
                switch (stream.GetEventType(i))
                {
                    case ObjectChangeKind.ChangeGameObjectOrComponentProperties:
                    {
                        stream.GetChangeGameObjectOrComponentPropertiesEvent(i, out var e);
                        var changed = EditorUtility.InstanceIDToObject(e.instanceId);
                        if (toggled != null && toggled.TryGetValue(e.instanceId, out var signature)
                            && changed is Renderer renderer && VisibilityScene.ViewSignature(renderer) == signature)
                            continue;
                        if (Changed(changed, read ?? (read = List(walkings)))) return true;
                        break;
                    }
                    case ObjectChangeKind.CreateGameObjectHierarchy:
                    {
                        stream.GetCreateGameObjectHierarchyEvent(i, out var e);
                        var created = EditorUtility.InstanceIDToObject(e.instanceId) as GameObject;
                        if (created == null || Subtree(created, read ?? (read = List(walkings)))) return true;
                        if (CreatedApart.Count >= MostCreated) CreatedApart.Clear();
                        CreatedApart.Add(e.instanceId);
                        break;
                    }
                    case ObjectChangeKind.ChangeGameObjectParent:
                    {
                        stream.GetChangeGameObjectParentEvent(i, out var e);
                        var moved = EditorUtility.InstanceIDToObject(e.instanceId) as GameObject;
                        if (moved == null || Subtree(moved, read ?? (read = List(walkings)))) return true;
                        break;
                    }
                    case ObjectChangeKind.DestroyGameObjectHierarchy:
                    {
                        stream.GetDestroyGameObjectHierarchyEvent(i, out var e);
                        // Looked up, not taken out: one batch is judged more than once (the cache, the tab), and an
                        // instance id is never given again in a session; the set empties at the next read.
                        if (!CreatedApart.Contains(e.instanceId)) return true;
                        break;
                    }
                    case ObjectChangeKind.ChangeAssetObjectProperties:
                    {
                        stream.GetChangeAssetObjectPropertiesEvent(i, out var e);
                        if (AssetTouches(EditorUtility.InstanceIDToObject(e.instanceId), read ?? (read = List(walkings)))) return true;
                        break;
                    }
                    case ObjectChangeKind.CreateAssetObject:
                    case ObjectChangeKind.DestroyAssetObject:
                        // An asset made or removed is used by no collider yet, or its collider's own change says so.
                        break;
                    default:
                        // A component added or removed (what was removed cannot be asked), a scene changed whole, prefab
                        // instances updated, children reordered: read again.
                        return true;
                }
            }
            return false;
        }

        static List<VisibilityWalking> List(IEnumerable<VisibilityWalking> walkings)
        {
            if (walkings == null) return null;
            var list = new List<VisibilityWalking>();
            if (walkings != null)
                foreach (var walking in walkings)
                    if (walking != null) list.Add(walking);
            return list;
        }

        // One object whose properties changed: a game object (name, layer, active, static), or one of its components.
        internal static bool Changed(Object changed, List<VisibilityWalking> walkings)
        {
            var component = changed as Component;
            var gameObject = component != null ? component.gameObject : changed as GameObject;
            // Gone, or an object of no scene: what it was cannot be told.
            if (gameObject == null) return true;
            if (component == null || component is Transform)
                // Its name, layer or activity, or a move: everything under it.
                return Subtree(gameObject, walkings);
            if (Walked(component)) return true;
            if (component is Renderer || component is MeshFilter || component is LODGroup)
                return Renderers(gameObject, walkings, children: component is LODGroup);
            // A light, a script, a probe group, an audio source: no part of the walking.
            return false;
        }

        // A component the walking is read from, whatever of it changed.
        internal static bool Walked(Component component)
        {
            if (component is Collider || component is Terrain) return true;
            // Every component of a level is asked: a type's name is read once.
            var type = component.GetType();
            if (!WalkedTypes.TryGetValue(type, out bool walked)) WalkedTypes[type] = walked = Walked(type);
            return walked;
        }

        static readonly Dictionary<Type, bool> WalkedTypes = new Dictionary<Type, bool>();

        static bool Walked(Type type)
        {
            string name = type.Name, space = type.Namespace ?? "";
            // Unity's NavMesh components (NavMeshSurface, NavMeshModifier, NavMeshLink, NavMeshObstacle, OffMeshLink) and
            // A* Pathfinding's (its graphs, AstarPath), by name: neither assembly is referenced.
            return name.IndexOf("NavMesh", StringComparison.Ordinal) >= 0 || name.IndexOf("OffMeshLink", StringComparison.Ordinal) >= 0
                || name == "AstarPath" || space == "Pathfinding" || space.StartsWith("Pathfinding.", StringComparison.Ordinal);
        }

        // An object and everything under it: a collider, a terrain or a NavMesh component touches the walking (on or off: a
        // change of activity turns it on or off), a renderer when it reaches past its scene's region.
        static bool Subtree(GameObject gameObject, List<VisibilityWalking> walkings)
        {
            if (gameObject.GetComponentInChildren<Collider>(true) != null || gameObject.GetComponentInChildren<Terrain>(true) != null)
                return true;
            foreach (var behaviour in gameObject.GetComponentsInChildren<Behaviour>(true))
                if (behaviour != null && Walked(behaviour)) return true;
            return Renderers(gameObject, walkings, children: true);
        }

        // Whether a renderer on the object (or under it) that is on now reaches past every region read for its scene.
        static bool Renderers(GameObject gameObject, List<VisibilityWalking> walkings, bool children)
        {
            var renderers = children ? gameObject.GetComponentsInChildren<Renderer>(false) : gameObject.GetComponents<Renderer>();
            if (renderers.Length == 0) return false;
            if (renderers.Length > MostRenderers) return true;
            string scene = SceneKey(gameObject.scene);
            foreach (var renderer in renderers)
            {
                if (renderer == null || !renderer.enabled || !renderer.gameObject.activeInHierarchy) continue;
                if (Outside(renderer.bounds, scene, walkings)) return true;
            }
            return false;
        }

        /// <summary>
        /// Whether bounds of an object of the scene reach past the region a walking read for it was built over: no walking
        /// built one for the scene (its own NavMesh was read whole), and the objects play no part; no walkings known (null),
        /// and they may.
        /// </summary>
        internal static bool Outside(Bounds bounds, string scene, List<VisibilityWalking> walkings)
        {
            // Regions not known: any renderer may reach past one.
            if (walkings == null) return true;
            foreach (var walking in walkings)
                foreach (var region in walking.regions)
                    if (region.scene == scene && !(region.bounds.Contains(bounds.min) && region.bounds.Contains(bounds.max)))
                        return true;
            return false;
        }

        /// <summary>The kept collider mesh reads of the meshes these changes edit in memory are dropped (main thread).</summary>
        internal static void ForgetEditedMeshes(ref ObjectChangeEventStream stream)
        {
            for (int i = 0; i < stream.length; i++)
            {
                if (stream.GetEventType(i) != ObjectChangeKind.ChangeAssetObjectProperties) continue;
                stream.GetChangeAssetObjectPropertiesEvent(i, out var e);
                if (EditorUtility.InstanceIDToObject(e.instanceId) is Mesh mesh) VisibilityWalls.ForgetMesh(mesh);
            }
        }

        // An asset a collider or a NavMesh is made of, or a mesh whose renderer set a build region and whose bounds moved,
        // edited in memory (an import counts on its own: AssetChanges).
        // A walking taken from disk (or none known) was read by another editor session: which meshes it was built from is
        // not known here, and any mesh edit may touch it.
        internal static bool AssetTouches(Object asset, List<VisibilityWalking> walkings)
        {
            if (asset == null) return false;
            if (asset is TerrainData) return true;
            if (asset is Mesh mesh)
                return walkings == null || walkings.Exists(w => w.fromDisk)
                    || VisibilityWalls.ReadColliderMesh(mesh) || ColliderMeshes.Contains(mesh.GetInstanceID())
                    || RegionMeshMoved(mesh);
            return asset.GetType().Name == "NavMeshData";
        }

        /// <summary>
        /// A scene was saved, perhaps under a new path (Save As) or for the first time: the regions read for it by its handle
        /// take its name now (main thread).
        /// </summary>
        internal static void Saved(Scene scene, IEnumerable<VisibilityWalking> walkings)
        {
            string key = SceneKey(scene);
            foreach (var walking in walkings)
                for (int i = 0; i < walking.regions.Count; i++)
                {
                    var region = walking.regions[i];
                    if (region.handle != scene.handle || region.scene == key) continue;
                    region.scene = key;
                    walking.regions[i] = region;
                }
        }

        /// <summary>A walking taken from disk: its regions get the handles of the open scenes at their paths (main thread).</summary>
        internal static void Opened(VisibilityWalking walking)
        {
            for (int i = 0; i < walking.regions.Count; i++)
            {
                var region = walking.regions[i];
                var scene = SceneManager.GetSceneByPath(region.scene);
                if (!scene.IsValid()) continue;
                region.handle = scene.handle;
                walking.regions[i] = region;
            }
        }

        /// <summary>A scene as a walking's region names it: its path, or for an unsaved one its handle.</summary>
        internal static string SceneKey(Scene scene) =>
            string.IsNullOrEmpty(scene.path) ? "#" + scene.handle.ToString(System.Globalization.CultureInfo.InvariantCulture) : scene.path;
    }
}
