using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.UnityMeshLab
{
    // One LightProbeGroup of a scene as the Groups step lists it: where its probes are, which rooms they stand in and how many
    // sit on top of another group's probes.
    internal sealed class ProbeGroupInfo
    {
        public LightProbeGroup group;
        // The group's name and path as they were read: Describe, on a worker, names the groups a group shares probes with.
        public string name;
        public string path;
        // Baked: the component on and its GameObject active in the Hierarchy.
        public bool active;
        public Vector3[] positions = Array.Empty<Vector3>();
        public Bounds bounds;
        // Rooms by the number of the group's probes in their boxes, most first; a probe in two overlapping boxes counts in both.
        public List<(string room, int count)> rooms = new List<(string room, int count)>();
        public int outsideRooms;
        // Only for an active group, against the other active groups: probes closer than ProbeGroupsOverview.DuplicateDistance to a
        // probe of another group, and to another of its own.
        public int sharedWithOthers;
        public int duplicatesInside;
        public List<string> overlapsWith = new List<string>();

        public int Count => positions.Length;
    }

    internal static class ProbeGroupsOverview
    {
        public const float DuplicateDistance = ProbeAssembly.DuplicateDistance;

        public static bool IsActive(LightProbeGroup group) => group.enabled && group.gameObject.activeInHierarchy;

        // Every LightProbeGroup of the scene, inactive ones too, in Hierarchy order, with its probes in world space. In one call:
        // GroupsSteps run to their end, then Describe.
        public static List<ProbeGroupInfo> Read(Scene scene, IReadOnlyList<(string room, ProbeTurnedBox box)> rooms)
        {
            List<ProbeGroupInfo> groups = null;
            ProbeSceneStructureReader.RunToEnd(GroupsSteps(scene, read => groups = read));
            Describe(groups, rooms);
            return groups;
        }

        // The scene's groups in the short steps of a job's sliced stage: a root's components a step, then a group's probes a step.
        // take gets them at the end, not yet described: Describe and Duplicates are pure data, for a worker. A group destroyed
        // between two steps is passed over.
        public static IEnumerator<float> GroupsSteps(Scene scene, Action<List<ProbeGroupInfo>> take)
        {
            var groups = new List<ProbeGroupInfo>();
            if (!scene.IsValid() || !scene.isLoaded)
            {
                take(groups);
                yield break;
            }
            // Each group once, in the order first found: one moved under a root read later is not listed twice.
            var found = new List<LightProbeGroup>();
            var seen = new HashSet<LightProbeGroup>();
            var roots = scene.GetRootGameObjects();
            for (int index = 0; index < roots.Length; index++)
            {
                if (roots[index] != null)
                    found.AddRange(roots[index].GetComponentsInChildren<LightProbeGroup>(true).Where(seen.Add));
                yield return .5f * (index + 1f) / roots.Length;
            }
            for (int i = 0; i < found.Count; i++)
            {
                var group = found[i];
                // Destroyed, or moved to another scene between two steps: not this scene's.
                if (group != null && group.gameObject.scene == scene)
                    groups.Add(InfoOf(group));
                yield return .5f + .5f * (i + 1f) / found.Count;
            }
            take(groups);
        }

        // Whether every group read is still in the scene it was read from: one moved to another scene since is not that scene's.
        public static bool StillIn(Scene scene, IReadOnlyList<ProbeGroupInfo> groups) =>
            groups.All(info => info.group == null || info.group.gameObject.scene == scene);

        // A group as the list keeps it: everything a worker reads of it, read here on the main thread.
        private static ProbeGroupInfo InfoOf(LightProbeGroup group)
        {
            var transform = group.transform;
            var positions = (group.probePositions ?? Array.Empty<Vector3>()).Select(transform.TransformPoint).ToArray();
            return new ProbeGroupInfo
            {
                group = group,
                name = group.name,
                path = ProbeSceneCapture.PathOf(transform),
                active = IsActive(group),
                positions = positions,
                bounds = BoundsOf(positions, transform.position),
            };
        }

        // The rooms each group's probes stand in, and the probes active groups share: only they are baked. Pure data: safe on a
        // worker.
        public static void Describe(IReadOnlyList<ProbeGroupInfo> groups, IReadOnlyList<(string room, ProbeTurnedBox box)> rooms)
        {
            foreach (var info in groups)
                CountRooms(info, rooms);
            var hash = Hash(groups);
            for (int g = 0; g < groups.Count; g++)
            {
                if (groups[g].active)
                    CompareWithOthers(groups, hash, g);
            }
        }

        private static void CountRooms(ProbeGroupInfo info, IReadOnlyList<(string room, ProbeTurnedBox box)> rooms)
        {
            var counts = new Dictionary<string, int>();
            int outside = 0;
            foreach (var position in info.positions)
            {
                bool inside = false;
                foreach (var (room, _) in rooms.Where(pair => pair.box.Contains(position)))
                {
                    counts[room] = counts.TryGetValue(room, out int count) ? count + 1 : 1;
                    inside = true;
                }
                if (!inside)
                    outside++;
            }
            info.rooms = counts.OrderByDescending(pair => pair.Value).ThenBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => (pair.Key, pair.Value)).ToList();
            info.outsideRooms = outside;
            info.sharedWithOthers = 0;
            info.duplicatesInside = 0;
            info.overlapsWith = new List<string>();
        }

        // The active groups' probes by cell of DuplicateDistance: two probes that close share a cell or touch neighbouring ones.
        private static Dictionary<Vector3Int, List<(int group, int probe)>> Hash(IReadOnlyList<ProbeGroupInfo> groups)
        {
            var hash = new Dictionary<Vector3Int, List<(int group, int probe)>>(GridKeyComparer.Cell3);
            for (int g = 0; g < groups.Count; g++)
            {
                if (!groups[g].active)
                    continue;
                var positions = groups[g].positions;
                for (int p = 0; p < positions.Length; p++)
                {
                    var key = Cell(positions[p]);
                    if (!hash.TryGetValue(key, out var list))
                        hash[key] = list = new List<(int group, int probe)>();
                    list.Add((g, p));
                }
            }
            return hash;
        }

        private static void CompareWithOthers(IReadOnlyList<ProbeGroupInfo> groups, Dictionary<Vector3Int, List<(int group, int probe)>> hash, int g)
        {
            var info = groups[g];
            var others = new HashSet<int>();
            for (int p = 0; p < info.positions.Length; p++)
            {
                var near = Near(hash, info.positions[p])
                    .Where(entry => (entry.group != g || entry.probe != p)
                        && (groups[entry.group].positions[entry.probe] - info.positions[p]).sqrMagnitude <= DuplicateDistance * DuplicateDistance)
                    .ToList();
                if (near.Any(entry => entry.group == g))
                    info.duplicatesInside++;
                var foreign = near.Where(entry => entry.group != g).Select(entry => entry.group).ToList();
                if (foreign.Count > 0)
                    info.sharedWithOthers++;
                others.UnionWith(foreign);
            }
            info.overlapsWith = others.OrderBy(other => other).Select(other => groups[other].name ?? groups[other].path).ToList();
        }

        // The probes in the cell of a position and in the 26 around it.
        private static IEnumerable<(int group, int probe)> Near(Dictionary<Vector3Int, List<(int group, int probe)>> hash, Vector3 position)
        {
            var cell = Cell(position);
            for (int i = 0; i < 27; i++)
            {
                var offset = new Vector3Int(i % 3 - 1, i / 3 % 3 - 1, i / 9 - 1);
                if (!hash.TryGetValue(cell + offset, out var list))
                    continue;
                foreach (var entry in list)
                    yield return entry;
            }
        }

        private static Vector3Int Cell(Vector3 position) => Vector3Int.FloorToInt(position / DuplicateDistance);

        // The active groups' probes that stand on an earlier one closer than DuplicateDistance: earlier in their own group, or in
        // a group before theirs in the Hierarchy. They add nothing to the bake. By group, the indices of the copies.
        public static Dictionary<ProbeGroupInfo, List<int>> Duplicates(IReadOnlyList<ProbeGroupInfo> groups)
        {
            var copies = new Dictionary<ProbeGroupInfo, List<int>>();
            var kept = new ProbeOutdoorOptimizer.SpatialSet(Enumerable.Empty<Vector3>(), DuplicateDistance);
            foreach (var info in groups.Where(info => info.active))
            {
                for (int p = 0; p < info.positions.Length; p++)
                {
                    if (!kept.Near(info.positions[p]))
                    {
                        kept.Add(info.positions[p]);
                        continue;
                    }
                    if (!copies.TryGetValue(info, out var list))
                        copies[info] = list = new List<int>();
                    list.Add(p);
                }
            }
            return copies;
        }

        // Takes the copies (Duplicates) out of their groups, one Undo step. The number taken out.
        public static int RemoveDuplicates(IReadOnlyList<ProbeGroupInfo> groups)
        {
            var copies = Duplicates(groups);
            if (copies.Count == 0)
                return 0;
            Undo.SetCurrentGroupName("Remove duplicate light probes");
            int removed = 0;
            foreach (var pair in copies)
            {
                var group = pair.Key.group;
                if (group == null)
                    continue;
                var drop = new HashSet<int>(pair.Value);
                Undo.RecordObject(group, "Remove duplicate light probes");
                group.probePositions = group.probePositions.Where((_, index) => !drop.Contains(index)).ToArray();
                EditorUtility.SetDirty(group);
                if (PrefabUtility.IsPartOfPrefabInstance(group))
                    PrefabUtility.RecordPrefabInstancePropertyModifications(group);
                removed += drop.Count;
            }
            return removed;
        }

        private static Bounds BoundsOf(IReadOnlyList<Vector3> positions, Vector3 fallback)
        {
            if (positions.Count == 0)
                return new Bounds(fallback, Vector3.zero);
            var bounds = new Bounds(positions[0], Vector3.zero);
            foreach (var position in positions)
                bounds.Encapsulate(position);
            return bounds;
        }
    }
}
