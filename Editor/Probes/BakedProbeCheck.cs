using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;

namespace SashaRX.UnityMeshLab
{
    // spec stage 9: after a bake, probes that came out black or far darker than every probe they are blended with. Such a probe sits
    // inside a model, under a floor or behind a wall (it sees back faces), and darkens dynamic objects around it. Reads the baked
    // data only; nothing in the scene changes.
    internal static class BakedProbeCheck
    {
        // How dark a found probe is: exactly 0 0 0 (every coefficient zero: nothing reached it, or it was never baked), black
        // (almost no light), or only much darker than its neighbours.
        internal enum Darkness
        {
            Zero,
            Black,
            Darker,
        }

        internal readonly struct Room
        {
            // A live Transform has a nonzero instance ID. Zero is the bucket outside all room boxes.
            public static readonly Room Outside = new Room(0, ProbeResultSummary.NoZone);
            public readonly int id;
            public readonly string label;

            public Room(int id, string label) => (this.id, this.label) = (id, label);
        }

        internal sealed class Finding
        {
            public Darkness kind;
            // Every coefficient of the baked probe is exactly zero.
            public bool zero;
            public int index;
            public Vector3 position;
            public float luminance;
            public float neighbours;
            public string reason;
            // The room whose box holds the probe, the smallest when boxes nest.
            public Room room = Room.Outside;
            public LightProbeGroup group;
            public int groupIndex = -1;
            // Distance from the baked position to the group's probe now.
            public float shift;

            public Finding MemberwiseCopy() => (Finding)MemberwiseClone();
        }

        // Darker than this share of the median of its neighbours (the probes it shares a tetrahedron edge with) is suspicious;
        // at or below `black` it is black whatever the neighbours.
        public const float DarkRatio = .2f;
        public const float Black = 1e-3f;

        public static List<Finding> Run(Vector3[] positions, SphericalHarmonicsL2[] baked, ProbeLayout.Tetrahedralizer tetrahedralize,
            float darkRatio = DarkRatio, float black = Black) => Judge(Measure(positions, baked, tetrahedralize), darkRatio, black);

        // Every baked probe with its light and the median of its neighbours' (0: none), no reason yet: measured once, judged
        // again at another threshold without a new tetrahedralization.
        public static List<Finding> Measure(Vector3[] positions, SphericalHarmonicsL2[] baked, ProbeLayout.Tetrahedralizer tetrahedralize)
        {
            var measured = new List<Finding>();
            if (positions.Length == 0)
                return measured;
            var luminance = baked.Select(Luminance).ToArray();
            var neighbours = Neighbours(positions, tetrahedralize);
            for (int i = 0; i < positions.Length; i++)
            {
                var around = neighbours[i].Select(n => luminance[n]).OrderBy(value => value).ToList();
                float median = around.Count == 0 ? 0f : around.Count % 2 == 1 ? around[around.Count / 2] : (around[around.Count / 2 - 1] + around[around.Count / 2]) * .5f;
                measured.Add(new Finding { index = i, position = positions[i], luminance = luminance[i], neighbours = median, zero = IsZero(baked[i]) });
            }
            return measured;
        }

        // The dark ones of the measured probes, new findings with their reason: black at or below `black`, or darker than
        // `darkRatio` of the median of their neighbours. The measured list is not changed.
        public static List<Finding> Judge(IEnumerable<Finding> measured, float darkRatio = DarkRatio, float black = Black)
        {
            var findings = new List<Finding>();
            foreach (var probe in measured)
            {
                Darkness kind;
                string reason;
                if (probe.zero)
                    (kind, reason) = (Darkness.Zero, "exactly 0 0 0: no light at all, or not baked");
                else if (probe.luminance <= black)
                    (kind, reason) = (Darkness.Black, "black: almost no light from any side");
                else if (probe.neighbours > 0f && probe.luminance < darkRatio * probe.neighbours)
                    (kind, reason) = (Darkness.Darker, $"{probe.neighbours / Mathf.Max(probe.luminance, 1e-6f):0} times darker than its neighbours");
                else
                    continue;
                var finding = probe.MemberwiseCopy();
                finding.kind = kind;
                finding.reason = reason;
                findings.Add(finding);
            }
            return findings;
        }

        // The assigned sun's channel in this bake, only when no other baked light claims it. Channels can be reused by
        // non-overlapping Mixed lights, so a changed channel alone does not identify its source. Include inactive lights:
        // disabling a light does not remove its contribution from the baked data. Read Unity objects on the main thread.
        public static int SunOcclusionChannel(Light sun, IEnumerable<Light> lights)
        {
            if (sun == null || sun.type != LightType.Directional || !sun.isActiveAndEnabled || lights == null)
                return -1;
            int channel = ShadowmaskChannel(sun);
            if (channel < 0)
                return -1;
            bool found = false;
            foreach (var light in lights)
            {
                if (light == sun)
                    found = true;
                else if (light != null && ShadowmaskChannel(light) == channel)
                    return -1;
            }
            return found ? channel : -1;
        }

        private static int ShadowmaskChannel(Light light)
        {
            // Use the bake result, not the current authoring mode (third-party bakers may configure the companion Light).
            var output = light.bakingOutput;
            return output.isBaked && output.lightmapBakeType == LightmapBakeType.Mixed && output.mixedLightingMode == MixedLightingMode.Shadowmask
                && output.occlusionMaskChannel >= 0 && output.occlusionMaskChannel < 4 ? output.occlusionMaskChannel : -1;
        }

        // Snapshot Unity identities and readable labels together when the baked probes are measured.
        public static List<(Room room, Bounds bounds)> IdentifyRooms(IReadOnlyList<(Transform zone, Bounds bounds)> boxes)
        {
            var shared = new HashSet<string>(boxes.GroupBy(box => box.zone.name)
                .Where(group => group.Count() > 1).Select(group => group.Key)) { Room.Outside.label };
            var used = new HashSet<string> { Room.Outside.label };
            var rooms = new List<(Room, Bounds)>(boxes.Count);
            foreach (var box in boxes)
            {
                string label = shared.Contains(box.zone.name)
                    ? $"{box.zone.gameObject.scene.name}: {ProbeSceneCapture.PathOf(box.zone)}" : box.zone.name;
                string unique = label;
                int number = 1;
                while (!used.Add(unique))
                    unique = $"{label} ({++number})";
                rooms.Add((new Room(box.zone.GetInstanceID(), unique), box.bounds));
            }
            return rooms;
        }

        public static List<(Room room, int count)> ByZone(IEnumerable<Finding> findings) =>
            findings.GroupBy(finding => finding.room.id).Select(group => (room: group.First().room, count: group.Count()))
                .OrderByDescending(pair => pair.count).ThenBy(pair => pair.room.label, System.StringComparer.Ordinal)
                .ThenBy(pair => pair.room.id).ToList();

        // The panel rows and Scene view marks use the same selection. A null ID selects every room.
        public static IEnumerable<Finding> ShownDark(IEnumerable<Finding> findings, int? roomId, Darkness? kind) =>
            findings.Where(finding => (!roomId.HasValue || finding.room.id == roomId) && (!kind.HasValue || finding.kind == kind));

        public static void MapToZones(IEnumerable<Finding> findings, IReadOnlyList<(Room room, Bounds bounds)> zones)
        {
            foreach (var finding in findings)
                finding.room = RoomAt(finding.position, zones);
        }

        // The room whose box holds a point, the smallest of them; outside every box Room.Outside.
        public static Room RoomAt(Vector3 position, IReadOnlyList<(Room room, Bounds bounds)> zones)
        {
            var found = Room.Outside;
            float smallest = float.PositiveInfinity;
            foreach (var (room, bounds) in zones)
            {
                float volume = bounds.size.x * bounds.size.y * bounds.size.z;
                if (bounds.Contains(position) && volume < smallest)
                {
                    smallest = volume;
                    found = room;
                }
            }
            return found;
        }

        public static bool IsZero(SphericalHarmonicsL2 sh)
        {
            for (int channel = 0; channel < 3; channel++)
                for (int coefficient = 0; coefficient < 9; coefficient++)
                    if (sh[channel, coefficient] != 0f)
                        return false;
            return true;
        }

        // Average light of the probe over all directions: the constant (L0) term, as luminance.
        public static float Luminance(SphericalHarmonicsL2 sh) => .2126f * sh[0, 0] + .7152f * sh[1, 0] + .0722f * sh[2, 0];

        /// <summary>
        /// A tetrahedralizer that hands back a tetrahedralization already made of the same positions: the editor call made on
        /// the main thread, the measure over it run on a worker.
        /// </summary>
        internal static ProbeLayout.Tetrahedralizer Given(int[] indices, Vector3[] output) =>
            (Vector3[] positions, out int[] tetrahedra, out Vector3[] placed) =>
            {
                tetrahedra = indices;
                placed = output;
            };

        // Each probe's neighbours: the probes it shares a tetrahedron with in Unity's tetrahedralization of them all.
        internal static List<int>[] Neighbours(Vector3[] positions, ProbeLayout.Tetrahedralizer tetrahedralize)
        {
            var neighbours = Enumerable.Range(0, positions.Length).Select(_ => new List<int>()).ToArray();
            if (positions.Length < 4)
                return neighbours;
            tetrahedralize(positions, out var indices, out var output);
            var byPosition = new Dictionary<Vector3, int>(ExactVector3Comparer.Instance);
            for (int i = 0; i < positions.Length; i++)
                byPosition.TryAdd(positions[i], i);
            int Original(int k) => byPosition.TryGetValue(output[k], out int i) ? i : -1;
            for (int t = 0; t + 3 < indices.Length; t += 4)
            {
                for (int a = 0; a < 4; a++)
                    for (int b = 0; b < 4; b++)
                    {
                        int from = Original(indices[t + a]), to = Original(indices[t + b]);
                        if (a != b && from >= 0 && to >= 0 && !neighbours[from].Contains(to))
                            neighbours[from].Add(to);
                    }
            }
            return neighbours;
        }

        // Which group and probe of the open scene each finding is: the nearest group probe within `MatchDistance`. A group edited
        // after the bake (a group rebuilt, probes moved) no longer sits exactly on the baked positions; `shift` says by how much.
        public const float MatchDistance = .05f;

        public static void MapToGroups(List<Finding> findings)
        {
            using (var steps = MapToGroupsSteps(findings))
                while (steps.MoveNext())
                {
                    // Every step at once: the caller waits for the whole match.
                }
        }

        // Findings matched in one step, the rest wait for the next: a tab's job stays well inside its step budget.
        const int MatchedPerStep = 4096;

        /// <summary>
        /// <see cref="MapToGroups"/> in steps, for a tab's <c>UiJob.InSlices</c>: a group's probes read per step, then the
        /// findings matched a batch per step. Main thread (the groups are scene objects).
        /// </summary>
        internal static IEnumerator<float> MapToGroupsSteps(List<Finding> findings)
        {
            var cells = new Dictionary<Vector3Int, List<(Vector3 position, LightProbeGroup group, int index)>>(GridKeyComparer.Cell3);
            var groups = Object.FindObjectsByType<LightProbeGroup>(FindObjectsSortMode.None).OrderBy(found => found.GetInstanceID()).ToArray();
            int batches = (findings.Count + MatchedPerStep - 1) / MatchedPerStep;
            float total = Mathf.Max(1, groups.Length + batches);
            for (int g = 0; g < groups.Length; g++)
            {
                var group = groups[g];
                if (group == null)
                    continue;
                var local = group.probePositions;
                var transform = group.transform;
                for (int i = 0; i < local.Length; i++)
                {
                    var position = transform.TransformPoint(local[i]);
                    var key = Cell(position);
                    if (!cells.TryGetValue(key, out var list))
                        cells[key] = list = new List<(Vector3, LightProbeGroup, int)>();
                    list.Add((position, group, i));
                }
                yield return (g + 1) / total;
            }
            for (int f = 0; f < findings.Count; f++)
            {
                var finding = findings[f];
                Match(finding);
                if ((f + 1) % MatchedPerStep == 0 && f + 1 < findings.Count)
                    yield return (groups.Length + (f + 1) / MatchedPerStep) / total;
            }
            yield return 1f;

            void Match(Finding finding)
            {
                float best = MatchDistance;
                var center = Cell(finding.position);
                for (int x = -1; x <= 1; x++)
                    for (int y = -1; y <= 1; y++)
                        for (int z = -1; z <= 1; z++)
                        {
                            if (!cells.TryGetValue(center + new Vector3Int(x, y, z), out var list))
                                continue;
                            foreach (var (position, group, index) in list)
                            {
                                float distance = (position - finding.position).magnitude;
                                if (distance > best)
                                    continue;
                                best = distance;
                                (finding.group, finding.groupIndex, finding.shift) = (group, index, distance);
                            }
                        }
            }

            static Vector3Int Cell(Vector3 position) => Vector3Int.FloorToInt(position / MatchDistance);
        }
    }
}
