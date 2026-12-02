// ProbeZoneKeys.cs — which room of the scene a probe, a tick or a run means. A room is an object in the Hierarchy, and a level's
// buildings repeat a module's room names (six Area_0_0), so a room's name does not say which one: its key does. The key is the
// name when no other room object has it, so a scene of distinct names reads as before; otherwise it is the room's path in the
// Hierarchy (BigBuildings/Univer/Area_0_0), with " #2", " #3"… after the first for a path two objects share.

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.UnityMeshLab
{
    internal static class ProbeZoneKeys
    {
        // The rooms the key of a room is counted among: every object the rules call a room, active or not, with renderers or not.
        // A room hidden for a while or a marker without meshes does not give another room of its name a different key.
        public static List<Transform> ZoneObjects(Scene scene, ProbeSceneRules rules)
        {
            var zones = new List<Transform>();
            foreach (var root in scene.GetRootGameObjects())
            {
                foreach (var transform in root.GetComponentsInChildren<Transform>(true))
                {
                    if (rules.IsZone(transform))
                        zones.Add(transform);
                }
            }
            return zones;
        }

        // Each room object with its key, in the order given (the Hierarchy's).
        public static Dictionary<Transform, string> Of(IReadOnlyList<Transform> zones)
        {
            var names = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var zone in zones)
                names[zone.name] = names.TryGetValue(zone.name, out int count) ? count + 1 : 1;
            var paths = new Dictionary<string, int>(StringComparer.Ordinal);
            var keys = new Dictionary<Transform, string>();
            foreach (var zone in zones)
            {
                if (keys.ContainsKey(zone))
                    continue;
                string key = names[zone.name] == 1 ? zone.name : ProbeSceneCapture.PathOf(zone);
                if (paths.TryGetValue(key, out int seen))
                {
                    paths[key] = seen + 1;
                    key += " #" + (seen + 1);
                }
                else
                {
                    paths[key] = 1;
                }
                keys[zone] = key;
            }
            return keys;
        }

        // The room's own name in a key: its last path part, without the " #n" of a shared path.
        public static string NameOf(string key)
        {
            if (string.IsNullOrEmpty(key))
                return key;
            int hash = key.LastIndexOf(" #", StringComparison.Ordinal);
            if (hash > 0 && hash + 2 < key.Length && key.Skip(hash + 2).All(char.IsDigit))
                key = key.Substring(0, hash);
            int slash = key.LastIndexOf('/');
            return slash >= 0 ? key.Substring(slash + 1) : key;
        }

        // Whether a stored room (a key, or the bare name earlier drafts and results wrote) may be the room with this key: the same
        // key, or the key's own name. A name says only that it may be: the place decides (Resolve).
        public static bool MayBe(string stored, string key) =>
            stored != null && key != null && (stored == key || stored == NameOf(key) && NameOf(stored) == stored);

        // The scene's room a stored room means at a point (a probe's place; null: no place, as for a tick). A key of the scene is
        // itself. A name or a key the scene no longer has (a building renamed, a room that got a namesake) is found by its name:
        // the one room of that name, or of several the one whose box (grown by margin) holds the point, else the nearest one
        // within reach when no other is as near. Null when the stored room is not decided so: no room of that name, or the
        // point between rooms of that name.
        public static string Resolve(string stored, Vector3? at, IReadOnlyList<(string key, Bounds box)> rooms, float margin, float reach)
        {
            if (string.IsNullOrEmpty(stored))
                return null;
            if (rooms.Any(room => room.key == stored))
                return stored;
            string name = NameOf(stored);
            var named = rooms.Where(room => NameOf(room.key) == name).ToList();
            if (named.Count == 1)
                return named[0].key;
            if (named.Count == 0 || at == null)
                return null;
            var point = at.Value;
            var holding = named.Where(room =>
            {
                var box = room.box;
                box.Expand(margin * 2f);
                return box.Contains(point);
            }).ToList();
            if (holding.Count == 1)
                return holding[0].key;
            if (holding.Count > 1)
                return null;
            var near = named.Select(room => (room.key, distance: Mathf.Sqrt(room.box.SqrDistance(point)))).OrderBy(room => room.distance).ToList();
            if (near[0].distance > reach || near[1].distance <= near[0].distance * 2f)
                return null;
            return near[0].key;
        }
    }
}
