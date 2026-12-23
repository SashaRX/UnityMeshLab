// VisibilitySceneChanges.cs — whether an edit in the open scenes can change what a visibility run found, and in which words
// to say so. A run reads the shown renderers with their meshes and materials, the terrains and where the player walks; an
// edit of anything else (a light, a script's field, a probe group, a renamed object, an empty one, the order in the
// Hierarchy, a material's colour) leaves its result as good as it was. With what the run read (VisibilityScene.readRenderers,
// readMaterials, readObjects) an object whose name alone changed is told from one turned off, moved to another layer or
// named as a door, and a deleted one that held something from one that did not; without it (a result kept from an earlier
// session) every edit that may be such a change counts: a result wrongly taken as current turns off what the player sees.
// Reads Unity objects: main thread.

using System;
using System.Collections.Generic;
using System.IO;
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
            // The objects as the run found them (VisibilityScene.readObjects); null: not known.
            public VisibilityReadObjects objects;
            // The scenes changed since the run, and the user took its result all the same: what stood under an object then may
            // stand under another now.
            public bool changedSince;

            internal bool Known => renderers != null && objects != null && settings != null;

            // Whether the object of the id may have held something a run reads, on it or under it.
            internal bool MayHaveHeld(int id) => !Known || changedSince || objects.Held(id);
        }

        // Objects made since that held no geometry: their deletion changes nothing. Kept small.
        static readonly HashSet<int> CreatedEmpty = new HashSet<int>();
        const int MostCreated = 4096;
        // An object with more renderers under it than this is not looked through: its edit counts.
        const int MostRenderers = 4096;

        /// <summary>
        /// A run starts, or a result is taken as it stands: an object made empty before it may hold a level's walls by then,
        /// and its deletion is judged by what it was then.
        /// </summary>
        internal static void ForgetMade() => CreatedEmpty.Clear();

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
                    return Deleted(destroyed.instanceId, read);
                case ObjectChangeKind.ChangeGameObjectParent:
                    stream.GetChangeGameObjectParentEvent(i, out var parent);
                    return Of(parent.instanceId, "was put under another object", read, mayLose: false);
                case ObjectChangeKind.ChangeGameObjectStructure:
                    stream.GetChangeGameObjectStructureEvent(i, out var structure);
                    return StructureChanged(structure.instanceId, read);
                case ObjectChangeKind.ChangeGameObjectStructureHierarchy:
                    stream.GetChangeGameObjectStructureHierarchyEvent(i, out var hierarchy);
                    return Of(hierarchy.instanceId, "changed with what is under it", read, mayLose: true);
                case ObjectChangeKind.UpdatePrefabInstances:
                {
                    stream.GetUpdatePrefabInstancesEvent(i, out var e);
                    for (int n = 0; n < e.instanceIds.Length; n++)
                    {
                        string what = Of(e.instanceIds[n], "was updated from its prefab", read, mayLose: true);
                        if (what != null) return what;
                    }
                    return null;
                }
                case ObjectChangeKind.ChangeScene:
                    stream.GetChangeSceneEvent(i, out var whole);
                    // A probe group the Light Probes tab wrote marks its scene so too: a run reads no probes.
                    return ProbeSceneChanges.TellsOfAWrite(ref stream, whole.scene) ? null : "scene '" + whole.scene.name + "' changed as a whole";
                case ObjectChangeKind.ChangeAssetObjectProperties:
                    stream.GetChangeAssetObjectPropertiesEvent(i, out var asset);
                    return AssetChanged(EditorUtility.InstanceIDToObject(asset.instanceId), read);
                default:
                    // Children in another order, an asset made or deleted (what uses it says so itself).
                    return null;
            }
        }

        /// <summary>An object gone with all under it: it counts unless it is known to have held nothing a run reads.</summary>
        internal static string Deleted(int id, in Read read) =>
            CreatedEmpty.Contains(id) || !read.MayHaveHeld(id) ? null : "an object was deleted";

        // An object by its id, when it holds geometry on it or under it, or (mayLose: the change takes objects away) may have
        // held some that is gone now.
        static string Of(int id, string words, in Read read, bool mayLose)
        {
            var go = EditorUtility.InstanceIDToObject(id) as GameObject;
            if (go == null) return Deleted(id, read);
            bool counts = HasGeometry(go, true) || mayLose && !CreatedEmpty.Contains(id) && read.MayHaveHeld(id);
            return counts ? Named(go) + " " + words : null;
        }

        /// <summary>
        /// A component added to the object or removed from it. What was removed cannot be asked: with what the run read it is
        /// found missing (the collider of an invisible wall leaves a bare object behind), without it every such edit counts,
        /// but on an object made since that holds nothing.
        /// </summary>
        internal static string StructureChanged(int id, in Read read)
        {
            var go = EditorUtility.InstanceIDToObject(id) as GameObject;
            if (go == null) return Deleted(id, read);
            string words = "a component of " + Named(go) + " was added or removed";
            if (!read.Known) return HasGeometry(go, true) || !CreatedEmpty.Contains(id) ? words : null;
            // Off then and now: no part of the run.
            if (!go.activeInHierarchy && !read.objects.WasOn(go)) return null;
            if (!read.objects.SameParts(go)) return words;
            // A component that marks a door (ProbeSceneRules.centreComponents) opens what is under it.
            string door = read.objects.Door(go);
            return door == null ? null : Named(go) + " " + door;
        }

        /// <summary>One object whose properties changed: a game object (its name, layer, activity) or a component of one.</summary>
        internal static string Changed(Object changed, in Read read)
        {
            var component = changed as Component;
            var go = component != null ? component.gameObject : changed as GameObject;
            if (go == null) return changed == null ? "an object was deleted" : null;
            if (component is Transform) return HasGeometry(go, false) ? Named(go) + " moved" : null;
            if (component == null) return OwnChanged(go, read);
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

        // A game object's own properties, one event for them all: its name, layer, tag, static flags and activity. Which of
        // them changed is told by what the run found.
        static string OwnChanged(GameObject go, in Read read)
        {
            if (!read.Known) return HasGeometry(go, true) ? Named(go) + " was renamed, turned on or off, or put on another layer" : null;
            bool on = go.activeInHierarchy;
            if (on != read.objects.WasOn(go)) return Switched(go, on, read) ? Named(go) + (on ? " was added or turned on" : " was turned off") : null;
            // Off then and now, whatever it is called.
            if (!on) return null;
            string what = read.objects.Door(go) ?? read.objects.Own(go);
            return what == null ? null : Named(go) + " " + what;
        }

        // Whether turning the object on or off showed or hid a renderer other than the run read it, or put in or took away
        // something the player walks on or against: an invisible wall has a collider and nothing to show.
        static bool Switched(GameObject go, bool on, in Read read)
        {
            var renderers = go.GetComponentsInChildren<Renderer>(true);
            if (renderers.Length > MostRenderers) return true;
            foreach (var renderer in renderers)
            {
                int id = renderer.GetInstanceID();
                if (read.toggled != null && read.toggled.ContainsKey(id)) continue;
                if (read.renderers.ContainsKey(id) != Shown(renderer, read.settings)) return true;
            }
            foreach (var collider in go.GetComponentsInChildren<Collider>(true))
                if (InPlay(collider, on, read)) return true;
            foreach (var behaviour in go.GetComponentsInChildren<Behaviour>(true))
                if (behaviour != null && VisibilityWalkingChanges.Walked(behaviour) && InPlay(behaviour, on, read)) return true;
            return false;
        }

        // A component of an object turned off counts when its object was on, of one turned on when it is on now.
        static bool InPlay(Component component, bool on, in Read read) =>
            on ? component.gameObject.activeInHierarchy : read.objects.WasOn(component.gameObject);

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

        // Behind the words of a file that changed: a search of the whole project for its uses would hold the editor.
        const string NotChecked = " (whether this level uses it was not checked)";

        /// <summary>Whether the words are of a file that was imported or deleted: the scenes themselves did not change.</summary>
        internal static bool IsOfAFile(string what) => what != null && what.EndsWith(NotChecked, StringComparison.Ordinal);

        /// <summary>
        /// Whether a change is to be named in place of the one named before it: a change of the scene in place of a file, which
        /// the level may not use. Left unnamed, it would be taken along when the user takes the file as harmless.
        /// </summary>
        internal static bool Outranks(string what, string named) => IsOfAFile(named) && !IsOfAFile(what);

        // The files a level's meshes and objects come from. Unity tells of an import as of no change in the scenes that use it.
        static readonly HashSet<string> GeometryFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".fbx", ".obj", ".blend", ".dae", ".3ds", ".max", ".ma", ".mb", ".prefab", ".mesh",
        };

        /// <summary>
        /// The first of the assets imported or deleted that may be part of what a run read, in the same words; null: none is.
        /// A model, a prefab, a mesh, a terrain's data, a NavMesh; whether the open scenes use it is not known, so it counts,
        /// and the words say so (<see cref="NotChecked"/>).
        /// <paramref name="typeOf"/>: the main type of an .asset, which may be anything.
        /// </summary>
        internal static string Imported(IEnumerable<string> imported, IEnumerable<string> deleted, Func<string, Type> typeOf)
        {
            foreach (string path in imported)
                if (IsGeometryFile(path) || IsAsset(path) && IsGeometryType(typeOf(path))) return "'" + Path.GetFileName(path) + "' was imported" + NotChecked;
            foreach (string path in deleted)
                // What a deleted .asset held cannot be asked; the light bake's own file held no geometry.
                if (IsGeometryFile(path) || IsAsset(path) && Path.GetFileName(path) != "LightingData.asset") return "'" + Path.GetFileName(path) + "' was deleted" + NotChecked;
            return null;
        }

        static bool IsGeometryFile(string path) => !string.IsNullOrEmpty(path) && GeometryFiles.Contains(Path.GetExtension(path));

        static bool IsAsset(string path) => !string.IsNullOrEmpty(path) && path.EndsWith(".asset", StringComparison.OrdinalIgnoreCase);

        static bool IsGeometryType(Type type) => type != null && (type == typeof(Mesh) || type == typeof(TerrainData) || type.Name == "NavMeshData");

        // Something seen or walked on or against, on the object or under it.
        internal static bool HasGeometry(GameObject go, bool inactive)
        {
            if (go.GetComponentInChildren<Renderer>(inactive) != null || go.GetComponentInChildren<Collider>(inactive) != null
                || go.GetComponentInChildren<Terrain>(inactive) != null) return true;
            foreach (var behaviour in go.GetComponentsInChildren<Behaviour>(inactive))
                if (behaviour != null && VisibilityWalkingChanges.Walked(behaviour)) return true;
            return false;
        }

        static string Named(GameObject go) => "'" + go.name + "'";
    }
}
