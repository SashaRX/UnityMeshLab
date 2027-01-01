// ProbeZoneKeys.cs — which room of the scene a probe, a tick or a run means. A room is an object in the Hierarchy, and a level's
// buildings repeat a module's room names (six Area_0_0), so a room's name does not say which one: its key does. The key is the
// name when no other room object has it, so a scene of distinct names reads as before; otherwise it is the room's path in the
// Hierarchy. Keep the original path/ordinal keys wherever their saved spelling identifies just one room.

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.MeshLab
{
    internal sealed class ProbeZoneKeys
    {
        // The rooms the key of a room is counted among: every object the rules call a room, active or not, with renderers or not.
        // A room hidden for a while or a marker without meshes does not give another room of its name a different key.
        public static List<Transform> ZoneObjects(Scene scene, ProbeSceneRules rules)
        {
            List<Transform> zones = null;
            ProbeSceneStructureReader.RunToEnd(ZoneObjectsSteps(scene, rules, read => zones = read));
            return zones;
        }

        // The scene's objects a step of the walk asks about.
        private const int ZoneStep = 256;

        // What a step of the walk is at, for UiJob.Doing.
        private const string ListingRoot = "listing the objects of a root for the rooms", ZonesAsked = "which of the scene's objects are rooms";

        // ZoneObjects in the short steps of a job's sliced stage: a few hundred of the scene's objects a step; take gets them at
        // the end. An object destroyed between two steps is passed over. inactive: false for the active ones alone.
        public static IEnumerator<float> ZoneObjectsSteps(Scene scene, ProbeSceneRules rules, Action<List<Transform>> take, bool inactive = true)
        {
            var zones = new List<Transform>();
            var roots = scene.GetRootGameObjects();
            for (int index = 0; index < roots.Length; index++)
            {
                if (roots[index] == null)
                    continue;
                UiJob.Doing(ListingRoot);
                var transforms = roots[index].GetComponentsInChildren<Transform>(inactive);
                yield return index / (float)roots.Length;
                UiJob.Doing(ZonesAsked);
                for (int i = 0; i < transforms.Length; i++)
                {
                    if (transforms[i] != null && rules.IsZone(transforms[i]))
                        zones.Add(transforms[i]);
                    if (i % ZoneStep != ZoneStep - 1)
                        continue;
                    yield return (index + i / (float)transforms.Length) / roots.Length;
                    UiJob.Doing(ZonesAsked);
                }
                yield return (index + 1f) / roots.Length;
            }
            // A room destroyed after the step that found it is no room.
            zones.RemoveAll(zone => zone == null);
            take(zones);
        }

        private readonly Dictionary<Transform, string> keys = new Dictionary<Transform, string>();
        private readonly Dictionary<string, string> names = new Dictionary<string, string>(StringComparer.Ordinal);
        private ILookup<string, string> aliases;

        public bool IsKey(string stored) => stored != null && names.ContainsKey(stored);

        private ProbeZoneKeys() { }

        // The rooms the keys were read of; one destroyed since is null among them.
        public IEnumerable<Transform> Zones => keys.Keys;

        public string this[Transform zone] => keys.TryGetValue(zone, out var key) ? key : zone.name;

        // Selection needs an exact object from this scene's read, never another room with the same bare name.
        public bool TryGetKey(Transform zone, out string key) => keys.TryGetValue(zone, out key);

        // Reserve both formats already on disk (bare names and the first path/ordinal format). A spelling that
        // meant two different rooms must never pass the exact-key fast path for either of them.
        public static ProbeZoneKeys Of(IReadOnlyList<Transform> zones)
        {
            var index = new ProbeZoneKeys();
            var objects = zones.Distinct().ToList();
            var byName = objects.ToLookup(zone => zone.name, StringComparer.Ordinal);
            var occurrences = new Dictionary<string, int>(StringComparer.Ordinal);
            var entries = new List<(Transform zone, string path, int ordinal, string oldKey)>();
            foreach (var zone in objects)
            {
                string path = byName[zone.name].Count() == 1 ? zone.name : ProbeSceneCapture.PathOf(zone);
                occurrences.TryGetValue(path, out int ordinal);
                ordinal++;
                occurrences[path] = ordinal;
                entries.Add((zone, path, ordinal, ordinal == 1 ? path : path + " #" + ordinal));
            }
            var claims = entries.Select(entry => (alias: entry.oldKey, entry.zone))
                .Concat(objects.Select(zone => (alias: zone.name, zone))).Distinct().ToLookup(entry => entry.alias, entry => entry.zone);
            var reserved = new HashSet<string>(claims.Select(group => group.Key), StringComparer.Ordinal);
            foreach (var entry in entries)
            {
                string key = entry.oldKey;
                if (claims[key].Count() > 1)
                {
                    string numbered = "[room " + entry.ordinal + "]/" + entry.path;
                    key = numbered;
                    int tildes = 0;
                    while (!reserved.Add(key))
                    {
                        tildes++;
                        key = new string('~', tildes) + numbered;
                    }
                }
                index.keys.Add(entry.zone, key);
                index.names.Add(key, entry.zone.name);
            }
            index.aliases = claims.SelectMany(group => group.Select(zone => (alias: group.Key, key: index[zone])))
                .ToLookup(entry => entry.alias, entry => entry.key, StringComparer.Ordinal);
            return index;
        }

        public string NameOf(string key) => key != null && names.TryGetValue(key, out var name) ? name : null;

        private List<string> Candidates(string stored)
        {
            var matches = aliases[stored];
            if (matches.Any())
                return matches.ToList();

            // A building may have been renamed. Its old leaf could be literal or have a generated ordinal.
            // Only consider dropping an ordinal for a qualified, missing path, and keep both interpretations.
            int slash = stored.LastIndexOf('/');
            if (slash < 0)
                return new List<string>();
            string leaf = stored.Substring(slash + 1);
            string baseName = null;
            int hash = leaf.LastIndexOf(" #", StringComparison.Ordinal);
            if (hash > 0 && int.TryParse(leaf.Substring(hash + 2), out int ordinal) && ordinal >= 2
                && leaf.Substring(hash) == " #" + ordinal)
                baseName = leaf.Substring(0, hash);
            return names.Where(pair => pair.Value == leaf || pair.Value == baseName).Select(pair => pair.Key).ToList();
        }

        // A room is calculated unless the user unticked it: a room the list shows for the first time (a room found in the
        // geometry, a room added to the scene) comes ticked, and `seen` remembers every room the list has shown, so an untick
        // stays. What is kept is the user's exclusions, not a list of inclusions that each new room would have to join by hand.
        // The keys are this scene's room keys; `seen` is rebound like the ticks before this is called. True when a tick was added.
        public static bool TickNew(List<string> ticks, List<string> seen, IEnumerable<string> keys)
        {
            var known = new HashSet<string>(seen, StringComparer.Ordinal);
            bool added = false;
            foreach (string key in keys.OrderBy(key => key, StringComparer.Ordinal))
            {
                if (string.IsNullOrEmpty(key) || !known.Add(key))
                    continue;
                seen.Add(key);
                if (!ticks.Contains(key))
                {
                    ticks.Add(key);
                    added = true;
                }
            }
            return added;
        }

        public void RebindTicks(List<string> ticks)
        {
            for (int i = ticks.Count - 1; i >= 0; i--)
            {
                string stored = ticks[i];
                if (string.IsNullOrEmpty(stored) || names.ContainsKey(stored))
                    continue;
                var matches = Candidates(stored);
                // Only a bare-name tick intentionally selected all namesakes. An ambiguous old path stays inert.
                if (matches.Count == 0 || matches.Count > 1 && !matches.All(key => names[key] == stored))
                    continue;
                ticks.RemoveAt(i);
                foreach (string key in matches.OrderBy(key => key, StringComparer.Ordinal))
                    if (!ticks.Contains(key))
                        ticks.Add(key);
            }
        }

        // Missing geometry (including a switched-off namesake) is insufficient to break a tie.
        public string Resolve(string stored, Vector3 point, IReadOnlyDictionary<string, Bounds> rooms)
        {
            if (string.IsNullOrEmpty(stored))
                return null;
            if (IsKey(stored))
                return stored;
            var candidates = Candidates(stored);
            if (candidates.Count == 0 || candidates.Any(key => !rooms.ContainsKey(key)))
                return null;
            if (candidates.Count == 1)
                return candidates[0];
            var holding = candidates.Where(key =>
            {
                var box = rooms[key];
                box.Expand(ProbeDraft.RoomBoxMargin * 2f);
                return box.Contains(point);
            }).ToList();
            if (holding.Count > 0)
                return holding.Count == 1 ? holding[0] : null;
            var near = candidates.Select(key => (key, distance: Mathf.Sqrt(rooms[key].SqrDistance(point))))
                .OrderBy(room => room.distance).ToList();
            return near[0].distance <= ProbeDraft.NeighbourReach && near[1].distance > near[0].distance * 2f ? near[0].key : null;
        }
    }
}
