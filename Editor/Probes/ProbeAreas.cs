using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.UnityMeshLab
{
    // What an area of a scene is to the probes.
    internal enum ProbeAreaKind
    {
        // Open ground: the open-space calculation takes its colliders, and a zone under it is no room.
        Street,
        // Rooms: an object holding zones names them as one group; an object holding none is a room itself.
        Rooms,
        // Left out: its objects are not read, and the open space puts no probe in its boxes.
        Exclude,
        // The calculation's volume: its boxes and the boxes around its objects. With one on, nothing outside them is calculated:
        // a room whose middle stands outside is not listed, and the open space ends at their sides.
        Volume,
    }

    // A volume of the scene drawn by hand, in world axes.
    [Serializable]
    internal sealed class ProbeAreaBox
    {
        public Vector3 center;
        public Vector3 size = new Vector3(10f, 6f, 10f);

        public Bounds Bounds => new Bounds(center, size);
    }

    // An object of the Hierarchy an area holds: by its id (it survives a rename and a move) and by its path, to say what is
    // missing when the id no longer finds it.
    [Serializable]
    internal sealed class ProbeAreaObject
    {
        public string id;
        public string path;
        // The object last found for it: looking an id up is slow (Unity searches the scene), and the tab resolves the areas
        // again after hierarchy changes. Not saved; a destroyed object compares equal to null and is looked up again.
        [NonSerialized] public Transform found;
    }

    // One area: objects picked in the Hierarchy, a rule that picks objects by name, tag or layer, and boxes. What it picks is
    // the union of the three.
    [Serializable]
    internal sealed class ProbeArea
    {
        public string name = "Area";
        public ProbeAreaKind kind;
        public bool enabled = true;
        public List<ProbeAreaObject> objects = new List<ProbeAreaObject>();
        // The rule: an object matches when it matches every field that is set. All empty: no rule.
        public string namePrefix = "";
        public string tag = "";
        public int layer = -1;
        public List<ProbeAreaBox> boxes = new List<ProbeAreaBox>();
        // A Rooms area only: it also takes every object the scene's structure reads as a room (ProbeSceneStructure) and the
        // project's rules do not name, read again whenever the areas are: no room is listed by hand.
        public bool structure;

        public bool HasRule => !string.IsNullOrEmpty(namePrefix) || !string.IsNullOrEmpty(tag) || layer >= 0;

        public bool Matches(Transform transform)
        {
            if (!HasRule)
                return false;
            if (!string.IsNullOrEmpty(namePrefix) && !transform.name.StartsWith(namePrefix, StringComparison.Ordinal))
                return false;
            // By the string: CompareTag throws for a tag the project no longer defines.
            if (!string.IsNullOrEmpty(tag) && transform.gameObject.tag != tag)
                return false;
            return layer < 0 || transform.gameObject.layer == layer;
        }
    }

    // A scene's areas, kept per scene under Library/ like the draft: editor data, never in the scene or in git.
    [Serializable]
    internal sealed class ProbeAreaSet
    {
        public string scenePath;
        public List<ProbeArea> areas = new List<ProbeArea>();
        // Changed on every edit, for whoever caches what the areas resolve to.
        [NonSerialized] public int version;
        // The file could not be read (held by another program): the first save sets it aside instead of overwriting it.
        [NonSerialized] private bool _keepOldFile;

        public static string Folder => Path.GetFullPath(Path.Combine(Application.dataPath, "../Library/MeshLab/ProbeAreas"));

        public static ProbeAreaSet Load(string scenePath) => Load(Folder, scenePath);

        internal static ProbeAreaSet Load(string folder, string scenePath)
        {
            var set = new ProbeAreaSet { scenePath = scenePath };
            if (string.IsNullOrEmpty(scenePath))
                return set;
            var read = ProbeJsonFile.Read(ProbeDraft.PathFor(folder, scenePath), json =>
            {
                ProbeJsonFile.RequireArray(json, "areas");
                JsonUtility.FromJsonOverwrite(json, set);
                if (set.areas == null || set.areas.Contains(null))
                    throw new InvalidDataException("Invalid areas.");
            });
            if (read != ProbeJsonRead.Read)
                set.areas = new List<ProbeArea>();
            set._keepOldFile = read == ProbeJsonRead.Unreadable;
            foreach (var area in set.areas)
            {
                area.objects ??= new List<ProbeAreaObject>();
                area.boxes ??= new List<ProbeAreaBox>();
                area.objects.RemoveAll(item => item == null);
                area.boxes.RemoveAll(item => item == null);
            }
            set.scenePath = scenePath;
            return set;
        }

        public void Save() => Save(Folder);

        // An unsaved scene's areas live in memory only.
        internal void Save(string folder)
        {
            version++;
            if (string.IsNullOrEmpty(scenePath))
                return;
            string path = ProbeDraft.PathFor(folder, scenePath);
            if (_keepOldFile)
            {
                ProbeJsonFile.KeepAside(path);
                _keepOldFile = false;
            }
            ProbeJsonFile.Write(path, JsonUtility.ToJson(this, true));
        }

        public static ProbeAreaObject Reference(Transform transform) => new ProbeAreaObject
        {
            id = GlobalObjectId.GetGlobalObjectIdSlow(transform.gameObject).ToString(),
            path = ProbeSceneCapture.PathOf(transform),
        };

        // The object an entry names in the scene, by its id, else by its path; null when neither finds it.
        public static Transform Find(Scene scene, ProbeAreaObject item)
        {
            if (item.found != null && item.found.gameObject.scene == scene)
                return item.found;
            item.found = Look(scene, item);
            return item.found;
        }

        private static Transform Look(Scene scene, ProbeAreaObject item)
        {
            if (!string.IsNullOrEmpty(item.id) && GlobalObjectId.TryParse(item.id, out var id)
                && GlobalObjectId.GlobalObjectIdentifierToObjectSlow(id) is GameObject found && found.scene == scene)
                return found.transform;
            return string.IsNullOrEmpty(item.path) ? null : FindByPath(scene, item.path);
        }

        private static Transform FindByPath(Scene scene, string path)
        {
            var names = path.Split('/');
            var current = scene.GetRootGameObjects().Select(root => root.transform).FirstOrDefault(root => root.name == names[0]);
            for (int i = 1; current != null && i < names.Length; i++)
                current = current.Cast<Transform>().FirstOrDefault(child => child.name == names[i]);
            return current;
        }

        // The box around an object's enabled renderers and colliders, with what lies under it; false when it has none.
        internal static bool BoxAround(Transform transform, out Bounds box)
        {
            box = default;
            bool any = false;
            foreach (var renderer in transform.GetComponentsInChildren<Renderer>(false))
            {
                if (renderer.enabled)
                    Take(renderer.bounds, ref box, ref any);
            }
            foreach (var collider in transform.GetComponentsInChildren<Collider>(false))
            {
                if (collider.enabled)
                    Take(collider.bounds, ref box, ref any);
            }
            return any;

            void Take(Bounds bounds, ref Bounds around, ref bool has)
            {
                if (has)
                    around.Encapsulate(bounds);
                else
                    around = bounds;
                has = true;
            }
        }

        // What the enabled areas pick in the scene now. structure: false leaves out the rooms an area reads from the scene's
        // structure, for the reading that shows which rooms the rules and the areas name without it.
        public ProbeAreaScope Resolve(Scene scene, bool structure = true)
        {
            var scope = new ProbeAreaScope();
            var enabled = areas.Where(area => area.enabled).ToList();
            if (enabled.Count == 0 || !scene.IsValid() || !scene.isLoaded)
                return scope;
            scope.VolumeEnabled = enabled.Any(area => area.kind == ProbeAreaKind.Volume);
            var ruled = enabled.Where(area => area.HasRule).ToList();
            foreach (var area in enabled)
            {
                var picked = scope.Of(area.kind);
                foreach (var item in area.objects)
                {
                    var found = Find(scene, item);
                    if (found != null)
                        picked.Add(found);
                    else
                        scope.Missing.Add($"{area.name}: {item.path}");
                }
                scope.BoxesOf(area.kind).AddRange(area.boxes.Select(box => box.Bounds));
            }
            if (ruled.Count > 0)
            {
                foreach (var root in scene.GetRootGameObjects())
                {
                    foreach (var transform in root.GetComponentsInChildren<Transform>(true))
                    {
                        foreach (var area in ruled)
                        {
                            // The highest match only: what lies under it is picked with it.
                            if (area.Matches(transform) && !Under(transform.parent, area))
                                scope.Of(area.kind).Add(transform);
                        }
                    }
                }
            }
            // The volume's objects by the boxes around them.
            foreach (var picked in scope.Volumes)
            {
                if (BoxAround(picked, out var box))
                    scope.VolumeBoxes.Add(box);
            }
            // The rooms the structure reads, over the rules with every area above: what a rule or a street already takes stays.
            if (structure && enabled.Any(area => area.structure && area.kind == ProbeAreaKind.Rooms))
            {
                var rules = ProbeSceneRules.Project.WithAreas(scope);
                var read = ProbeSceneStructureReader.Read(scene, rules);
                var report = ProbeSceneStructure.Analyse(read.Nodes, ProbeSceneStructureReader.SettingsFor(rules));
                foreach (var room in report.Rooms)
                {
                    if (room.reason != ProbeStructureReason.Named)
                        scope.Rooms.Add(read.Objects[room.node]);
                }
                // What the rooms keep their walls and floors under, by its contents: read as the shell whatever it is named.
                foreach (var container in report.Containers)
                {
                    if (container.content == ProbeStructureContent.Shell)
                        scope.ShellNames.Add(container.name);
                }
            }
            return scope;

            bool Under(Transform parent, ProbeArea area)
            {
                for (; parent != null; parent = parent.parent)
                {
                    if (area.Matches(parent))
                        return true;
                }
                return false;
            }
        }
    }

    // A scene's areas as objects and boxes for one run: read on the main thread, asked of on the main thread.
    internal sealed class ProbeAreaScope
    {
        public HashSet<Transform> Streets { get; } = new HashSet<Transform>();
        public HashSet<Transform> Rooms { get; } = new HashSet<Transform>();
        public HashSet<Transform> Excluded { get; } = new HashSet<Transform>();
        // The objects of the Volume areas; their boxes are among VolumeBoxes.
        public HashSet<Transform> Volumes { get; } = new HashSet<Transform>();
        public List<Bounds> StreetBoxes { get; } = new List<Bounds>();
        public List<Bounds> RoomBoxes { get; } = new List<Bounds>();
        public List<Bounds> ExcludedBoxes { get; } = new List<Bounds>();
        // The calculation's volume: empty, the whole scene.
        public List<Bounds> VolumeBoxes { get; } = new List<Bounds>();
        // An enabled but empty volume is an empty calculation, not an unrestricted scene.
        public bool VolumeEnabled { get; set; }
        // The names (less a copy's number, ProbeSceneStructure.Plain) of the containers the scene's structure reads as holding
        // the rooms' walls and floors: architecture beside the containers the project's rules name. Filled only when a Rooms
        // area reads the rooms from the structure.
        public HashSet<string> ShellNames { get; } = new HashSet<string>(System.StringComparer.Ordinal);
        // Objects an area names that the scene no longer has, as "area: path".
        public List<string> Missing { get; } = new List<string>();

        public bool IsEmpty => Streets.Count == 0 && Rooms.Count == 0 && Excluded.Count == 0 && StreetBoxes.Count == 0 && RoomBoxes.Count == 0
            && ExcludedBoxes.Count == 0 && !HasVolume && ShellNames.Count == 0;

        public bool HasStreets => Streets.Count > 0 || StreetBoxes.Count > 0;

        // Whether an open space's region is the streets (ProbeOutdoorScope). Off: the region is everything outside the rooms, and
        // the streets still make their zones open ground, not rooms.
        public bool StreetsMakeRegion { get; set; } = true;

        public HashSet<Transform> Of(ProbeAreaKind kind) => kind == ProbeAreaKind.Street ? Streets : kind == ProbeAreaKind.Rooms ? Rooms
            : kind == ProbeAreaKind.Volume ? Volumes : Excluded;

        public List<Bounds> BoxesOf(ProbeAreaKind kind) => kind == ProbeAreaKind.Street ? StreetBoxes : kind == ProbeAreaKind.Rooms ? RoomBoxes
            : kind == ProbeAreaKind.Volume ? VolumeBoxes : ExcludedBoxes;

        public bool HasVolume => VolumeEnabled || VolumeBoxes.Count > 0;

        // Whether a point is calculated: in the volume, or anywhere when the scene has none.
        public bool InVolume(Vector3 point) => !HasVolume || VolumeBoxes.Any(box => box.Contains(point));

        // The part of a region the volume takes: the region cut to the box around the volume's boxes that reach it. False when
        // none does.
        public bool Clip(ref Bounds region)
        {
            bool any = false;
            Bounds around = default;
            foreach (var box in VolumeBoxes)
            {
                if (!box.Intersects(region))
                    continue;
                if (any)
                    around.Encapsulate(box);
                else
                    around = box;
                any = true;
            }
            if (!any)
                return false;
            var min = Vector3.Max(region.min, around.min);
            var max = Vector3.Min(region.max, around.max);
            region.SetMinMax(min, max);
            return true;
        }

        // What of a region lies outside every box: the region less each box in turn, as boxes that do not overlap.
        public static List<Bounds> Outside(Bounds region, IReadOnlyList<Bounds> boxes)
        {
            var pieces = new List<Bounds> { region };
            foreach (var box in boxes)
            {
                var left = new List<Bounds>();
                foreach (var piece in pieces)
                    Subtract(piece, box, left);
                pieces = left;
            }
            return pieces;
        }

        // A box less another: up to six slabs around what the two share, cut off side by side.
        private static void Subtract(Bounds piece, Bounds box, List<Bounds> into)
        {
            Vector3 min = piece.min, max = piece.max;
            if (box.min.x >= max.x || box.max.x <= min.x || box.min.y >= max.y || box.max.y <= min.y || box.min.z >= max.z || box.max.z <= min.z)
            {
                into.Add(piece);
                return;
            }
            for (int axis = 0; axis < 3; axis++)
            {
                if (box.min[axis] > min[axis])
                {
                    var top = max;
                    top[axis] = box.min[axis];
                    Keep(min, top, into);
                    min[axis] = box.min[axis];
                }
                if (box.max[axis] < max[axis])
                {
                    var bottom = min;
                    bottom[axis] = box.max[axis];
                    Keep(bottom, max, into);
                    max[axis] = box.max[axis];
                }
            }
        }

        private static void Keep(Vector3 min, Vector3 max, List<Bounds> into)
        {
            var slab = new Bounds();
            slab.SetMinMax(min, max);
            into.Add(slab);
        }

        public bool InStreet(Transform transform) => Within(transform, Streets);

        public bool IsExcluded(Transform transform) => Within(transform, Excluded);

        // Whether no probe goes at a point: in an Exclude area's box, or outside the calculation's volume.
        public bool InExcludedBox(Vector3 point) => ExcludedBoxes.Any(box => box.Contains(point)) || !InVolume(point);

        // Whether a street's box takes in a collider's box: the boxes pick colliders by overlap.
        public bool InStreetBox(Bounds bounds) => StreetBoxes.Any(box => box.Intersects(bounds));

        private static bool Within(Transform transform, HashSet<Transform> set)
        {
            if (set.Count == 0)
                return false;
            for (var current = transform; current != null; current = current.parent)
            {
                if (set.Contains(current))
                    return true;
            }
            return false;
        }
    }
}
