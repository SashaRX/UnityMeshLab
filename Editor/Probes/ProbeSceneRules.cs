using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.UnityMeshLab
{
    // How a project lays out a scene the probes are placed in: which objects are rooms, which hold the walls, what one piece
    // of furniture is, what counts as glass. Project Settings ▸ Mesh Lab ▸ Light Probes: Scene holds one; the defaults are the
    // layout the generator was written for. Names are compared exactly, case included; glass words ignore case.
    [Serializable]
    internal sealed class ProbeSceneRules
    {
        // The project's rules, kept by Project Settings (MeshLabProjectSettings, in the main editor assembly, which sets this
        // on load): the probes and Visibility read them through Project, never through the settings themselves.
        internal static Func<ProbeSceneRules> ProjectSource { get; set; }

        /// <summary>The project's rules; the defaults where it has none.</summary>
        internal static ProbeSceneRules Project => ProjectSource?.Invoke() ?? new ProbeSceneRules();

        // An object whose name starts with this is a room (a zone); its name is the zone's. Empty: the scene has no zones.
        public string zonePrefix = "Area_";
        // An object named as a zone under (or itself) an object with one of these names is open ground, the street, not a room:
        // what lies under it is filed under no zone, and the open-space calculation takes it.
        public List<string> openGroundContainers = new List<string> { "OutdoorArea" };
        // Renderers on or under an object with one of these names are the shell: walls, floors, ceilings.
        public List<string> architectureContainers = new List<string> { "StaticModules" };
        // A direct child of an object with one of these names is one object (a chair with its parts); elsewhere the scene root is.
        public List<string> objectContainers = new List<string> { "StaticModules", "StaticProps", "DynamicProps" };
        // A material is glass when its name holds one of these words…
        public List<string> glassWords = new List<string> { "glass" };
        // …or when it is drawn after the opaque geometry (render queue above 2500).
        public bool transparentIsGlass = true;
        // Objects under a component from one of these namespaces are probe tooling, not scene geometry.
        public List<string> ignoredNamespaces = new List<string> { "MagicLightProbes" };
        // An object with a component of one of these types (the class name, or with its namespace) is a moving one (a network
        // door, a breakable pane): its renderers that are not baked into the lightmaps get a probe at their centre. Empty: none.
        public List<string> centreComponents = new List<string>();
        // The scene root whose sphere colliders are probes placed by hand, to compare a result with. Empty: none.
        public string referenceRoot = "Probs";
        // The layer of the player's body: colliders that layer does not collide with do not stop the player.
        public int playerLayer = 3;

        // A scene's areas over the rules (ProbeAreaSet): never saved with them, set on a copy by WithAreas.
        [NonSerialized] private ProbeAreaScope _areas;
        // The rooms of one scene by their keys (ProbeZoneKeys), set on a copy by ForScene; null: a room is filed by its name.
        [NonSerialized] private ProbeZoneKeys _zoneKeys;
        public ProbeZoneKeys ZoneKeys => _zoneKeys;

        public ProbeAreaScope Areas => _areas;

        // These rules with a scene's areas: a street is open ground, a room area's object holding no zone is a room, an
        // excluded object is not read.
        public ProbeSceneRules WithAreas(ProbeAreaScope areas)
        {
            var copy = (ProbeSceneRules)MemberwiseClone();
            copy._areas = areas != null && !areas.IsEmpty ? areas : null;
            // The areas change which objects are rooms: keys read before do not hold.
            copy._zoneKeys = null;
            return copy;
        }

        // These rules with no rooms named: no zone prefix and no areas, so every room is left to be found in the geometry
        // (ProbeRoomFinder) and calculated by its box.
        public ProbeSceneRules WithoutRooms()
        {
            var copy = (ProbeSceneRules)MemberwiseClone();
            copy.zonePrefix = "";
            copy._areas = null;
            copy._zoneKeys = null;
            return copy;
        }

        // These rules with the keys of a scene's rooms: a room is filed by its key, which tells two rooms of one name apart.
        public ProbeSceneRules ForScene(Scene scene) => WithZoneKeys(ProbeZoneKeys.Of(ProbeZoneKeys.ZoneObjects(scene, this)));

        // These rules with the keys of rooms read before (ProbeZoneKeys.ZoneObjectsSteps over these rules): ForScene in steps.
        public ProbeSceneRules WithZoneKeys(ProbeZoneKeys keys)
        {
            var copy = (ProbeSceneRules)MemberwiseClone();
            copy._zoneKeys = keys;
            return copy;
        }

        // A room object's key: its name, or with ForScene its path when another room has the name.
        public string KeyOf(Transform zone) =>
            _zoneKeys != null ? _zoneKeys[zone] : zone.name;

        public bool IsZone(Transform transform)
        {
            if (IsOpenGround(transform))
                return false;
            if (!string.IsNullOrEmpty(zonePrefix) && transform.name.StartsWith(zonePrefix, StringComparison.Ordinal))
                return true;
            return _areas != null && _areas.Rooms.Contains(transform) && !HoldsZone(transform);
        }

        // Whether a named zone lies under an object: a room area's object holding zones names a group of rooms, not a room.
        private bool HoldsZone(Transform transform)
        {
            if (string.IsNullOrEmpty(zonePrefix))
                return false;
            // Active ones only, as the zones are listed.
            foreach (var child in transform.GetComponentsInChildren<Transform>(false))
            {
                if (child != transform && child.name.StartsWith(zonePrefix, StringComparison.Ordinal))
                    return true;
            }
            return false;
        }

        // Whether an object is, or lies under, an open-ground container or a street area.
        public bool IsOpenGround(Transform transform)
        {
            if (_areas != null && _areas.InStreet(transform))
                return true;
            if (openGroundContainers == null || openGroundContainers.Count == 0)
                return false;
            for (var current = transform; current != null; current = current.parent)
            {
                if (Named(openGroundContainers, current.name))
                    return true;
            }
            return false;
        }

        // The zone an object is filed under: the nearest object up its parents named as a zone, itself included; by its key.
        public string ZoneOf(Transform transform)
        {
            // Open ground inside a larger zone (a level filed as one) is still under no room.
            if (IsOpenGround(transform))
                return null;
            var zone = ZoneRootOf(transform);
            return zone != null ? KeyOf(zone) : null;
        }

        public Transform ZoneRootOf(Transform transform)
        {
            for (var current = transform; current != null; current = current.parent)
            {
                if (IsZone(current))
                    return current;
            }
            return null;
        }

        // Whether an object is an architecture container or lies under one, looking no higher than stop (null: up to the scene
        // root). A container may hold its mesh itself: a garage's shell as one object of the zone (SM_GarageRoom_A_1_2).
        // A container is one the rules name, or one the scene's structure read as holding the rooms' walls and floors
        // (ProbeAreaScope.ShellObjects, with a Rooms area that reads the structure).
        // A model the structure read as a room's shell by itself (ProbeAreaScope.ShellPieces) is architecture as well.
        public bool IsArchitecture(Transform transform, Transform stop = null) => Shell(transform, stop, true);

        // Whether an object stands under a container of a room's shell, which bounds the room (ProbeSceneCapture's zone box):
        // not a piece read as the shell among the room's props, which is its architecture and no bound of it.
        public bool BoundsRoom(Transform transform, Transform stop = null) => Shell(transform, stop, false);

        private bool Shell(Transform transform, Transform stop, bool pieces)
        {
            var shells = _areas?.ShellObjects;
            var shellPieces = pieces ? _areas?.ShellPieces : null;
            for (var current = transform; current != null && current != stop; current = current.parent)
            {
                if (Named(architectureContainers, current.name) || shells != null && shells.Contains(current)
                    || shellPieces != null && shellPieces.Contains(current))
                    return true;
            }
            return false;
        }

        // The object a renderer belongs to: the child of an object container, or the scene root.
        public Transform ObjectOf(Transform transform)
        {
            var current = transform;
            while (current.parent != null && !Named(objectContainers, current.parent.name))
                current = current.parent;
            return current;
        }

        public bool IsGlass(Material material)
        {
            if (material == null)
                return false;
            if (transparentIsGlass && material.renderQueue > (int)UnityEngine.Rendering.RenderQueue.GeometryLast)
                return true;
            if (glassWords == null)
                return false;
            foreach (string word in glassWords)
            {
                if (!string.IsNullOrWhiteSpace(word) && material.name.IndexOf(word.Trim(), StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }
            return false;
        }

        public bool IsIgnored(Transform transform)
        {
            if (_areas != null && _areas.IsExcluded(transform))
                return true;
            if (ignoredNamespaces == null || ignoredNamespaces.Count == 0)
                return false;
            foreach (var behaviour in transform.GetComponentsInParent<MonoBehaviour>(true))
            {
                // Missing scripts come back as null.
                if (behaviour != null && IgnoresNamespace(behaviour.GetType().Namespace))
                    return true;
            }
            return false;
        }

        // Whether a type's namespace is one of the ignored ones, or lies inside one.
        public bool IgnoresNamespace(string space)
        {
            if (space == null || ignoredNamespaces == null)
                return false;
            foreach (string ignored in ignoredNamespaces)
            {
                if (string.IsNullOrWhiteSpace(ignored))
                    continue;
                string name = ignored.Trim();
                // The namespace itself or one inside it, never a longer name that only starts the same.
                if (space.StartsWith(name, StringComparison.Ordinal) && (space.Length == name.Length || space[name.Length] == '.'))
                    return true;
            }
            return false;
        }

        // Whether an object carries a component named in centreComponents. Missing scripts are no type.
        public bool IsCentreObject(GameObject gameObject)
        {
            if (centreComponents == null || centreComponents.Count == 0)
                return false;
            foreach (var component in gameObject.GetComponents<Component>())
            {
                if (component == null)
                    continue;
                var type = component.GetType();
                foreach (string name in centreComponents)
                {
                    if (!string.IsNullOrWhiteSpace(name) && (name.Trim() == type.Name || name.Trim() == type.FullName))
                        return true;
                }
            }
            return false;
        }

        private static bool Named(List<string> names, string name) => names != null && names.Contains(name);
    }
}
