using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.UnityMeshLab
{
    // One LightProbeGroup of a scene as the Groups step lists it: where its probes are, which rooms they stand in and how many
    // sit on top of another group's probes.
    internal sealed class ProbeGroupInfo
    {
        public LightProbeGroup group;
        public string path;
        public bool active;
        public Vector3[] positions = Array.Empty<Vector3>();
        public Bounds bounds;
        // Rooms by the number of the group's probes in their boxes, most first; a probe in two overlapping boxes counts in both.
        public List<(string room, int count)> rooms = new List<(string room, int count)>();
        public int outsideRooms;
        // Probes closer than ProbeGroupsOverview.DuplicateDistance to a probe of another active group, and to another of its own.
        public int sharedWithOthers;
        public int duplicatesInside;
        public List<string> overlapsWith = new List<string>();

        public int Count => positions.Length;
    }

    internal static class ProbeGroupsOverview
    {
        public const float DuplicateDistance = ProbeAssembly.DuplicateDistance;

        // Every LightProbeGroup of the scene, inactive ones too, in Hierarchy order, with its probes in world space.
        public static List<ProbeGroupInfo> Read(Scene scene, IReadOnlyList<(string room, Bounds box)> rooms)
        {
            var groups = new List<ProbeGroupInfo>();
            if (!scene.IsValid() || !scene.isLoaded)
                return groups;
            foreach (var root in scene.GetRootGameObjects())
            {
                foreach (var group in root.GetComponentsInChildren<LightProbeGroup>(true))
                {
                    var transform = group.transform;
                    var positions = (group.probePositions ?? Array.Empty<Vector3>()).Select(transform.TransformPoint).ToArray();
                    groups.Add(new ProbeGroupInfo
                    {
                        group = group,
                        path = ProbeSceneCapture.PathOf(transform),
                        active = group.enabled && group.gameObject.activeInHierarchy,
                        positions = positions,
                        bounds = BoundsOf(positions, transform.position),
                    });
                }
            }
            Describe(groups, rooms);
            return groups;
        }

        // The rooms each group's probes stand in and the probes two groups share; only active groups are compared, as only
        // they are baked.
        public static void Describe(IReadOnlyList<ProbeGroupInfo> groups, IReadOnlyList<(string room, Bounds box)> rooms)
        {
            foreach (var info in groups)
            {
                var counts = new Dictionary<string, int>();
                int outside = 0;
                foreach (var position in info.positions)
                {
                    bool inside = false;
                    foreach (var (room, box) in rooms)
                    {
                        if (!box.Contains(position))
                            continue;
                        counts[room] = counts.TryGetValue(room, out int count) ? count + 1 : 1;
                        inside = true;
                    }
                    if (!inside)
                        outside++;
                }
                info.rooms = counts.OrderByDescending(pair => pair.Value).ThenBy(pair => pair.Key, StringComparer.Ordinal)
                    .Select(pair => (pair.Key, pair.Value)).ToList();
                info.outsideRooms = outside;
                info.sharedWithOthers = 0;
                info.duplicatesInside = 0;
                info.overlapsWith.Clear();
            }

            var hash = new Dictionary<Vector3Int, List<(int group, int probe)>>();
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
            float limit = DuplicateDistance * DuplicateDistance;
            for (int g = 0; g < groups.Count; g++)
            {
                if (!groups[g].active)
                    continue;
                var others = new HashSet<int>();
                var positions = groups[g].positions;
                for (int p = 0; p < positions.Length; p++)
                {
                    bool shared = false, twin = false;
                    var cell = Cell(positions[p]);
                    for (int x = -1; x <= 1; x++)
                    for (int y = -1; y <= 1; y++)
                    for (int z = -1; z <= 1; z++)
                    {
                        if (!hash.TryGetValue(cell + new Vector3Int(x, y, z), out var list))
                            continue;
                        foreach (var (other, probe) in list)
                        {
                            if (other == g && probe == p || (groups[other].positions[probe] - positions[p]).sqrMagnitude > limit)
                                continue;
                            if (other == g)
                                twin = true;
                            else
                            {
                                shared = true;
                                others.Add(other);
                            }
                        }
                    }
                    if (shared)
                        groups[g].sharedWithOthers++;
                    if (twin)
                        groups[g].duplicatesInside++;
                }
                groups[g].overlapsWith = others.OrderBy(other => other).Select(other => groups[other].group != null ? groups[other].group.name : groups[other].path).ToList();
            }
        }

        private static Vector3Int Cell(Vector3 position) => Vector3Int.FloorToInt(position / DuplicateDistance);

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
