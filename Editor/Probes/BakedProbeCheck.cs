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
        internal sealed class Finding
        {
            public int index;
            public Vector3 position;
            public float luminance;
            public float neighbours;
            public string reason;
            public LightProbeGroup group;
            public int groupIndex = -1;
            // Distance from the baked position to the group's probe now.
            public float shift;
        }

        // Darker than this share of the median of its neighbours (the probes it shares a tetrahedron edge with) is suspicious;
        // at or below `black` it is black whatever the neighbours.
        public const float DarkRatio = .2f;
        public const float Black = 1e-3f;

        public static List<Finding> Run(Vector3[] positions, SphericalHarmonicsL2[] baked, ProbeLayout.Tetrahedralizer tetrahedralize,
            float darkRatio = DarkRatio, float black = Black)
        {
            var findings = new List<Finding>();
            if (positions.Length == 0)
                return findings;
            var luminance = baked.Select(Luminance).ToArray();
            var neighbours = Neighbours(positions, tetrahedralize);
            for (int i = 0; i < positions.Length; i++)
            {
                var around = neighbours[i].Select(n => luminance[n]).OrderBy(value => value).ToList();
                float median = around.Count == 0 ? 0f : around.Count % 2 == 1 ? around[around.Count / 2] : (around[around.Count / 2 - 1] + around[around.Count / 2]) * .5f;
                string reason = luminance[i] <= black ? "black: almost no light from any side"
                    : around.Count > 0 && luminance[i] < darkRatio * median ? $"{median / Mathf.Max(luminance[i], 1e-6f):0} times darker than its neighbours"
                    : null;
                if (reason != null)
                    findings.Add(new Finding { index = i, position = positions[i], luminance = luminance[i], neighbours = median, reason = reason });
            }
            return findings;
        }

        // Average light of the probe over all directions: the constant (L0) term, as luminance.
        public static float Luminance(SphericalHarmonicsL2 sh) => .2126f * sh[0, 0] + .7152f * sh[1, 0] + .0722f * sh[2, 0];

        private static List<int>[] Neighbours(Vector3[] positions, ProbeLayout.Tetrahedralizer tetrahedralize)
        {
            var neighbours = Enumerable.Range(0, positions.Length).Select(_ => new List<int>()).ToArray();
            if (positions.Length < 4)
                return neighbours;
            tetrahedralize(positions, out var indices, out var output);
            var byPosition = new Dictionary<Vector3, int>();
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
            var cells = new Dictionary<Vector3Int, List<(Vector3 position, LightProbeGroup group, int index)>>();
            foreach (var group in Object.FindObjectsByType<LightProbeGroup>(FindObjectsSortMode.None).OrderBy(found => found.GetInstanceID()))
            {
                var local = group.probePositions;
                for (int i = 0; i < local.Length; i++)
                {
                    var position = group.transform.TransformPoint(local[i]);
                    var key = Cell(position);
                    if (!cells.TryGetValue(key, out var list))
                        cells[key] = list = new List<(Vector3, LightProbeGroup, int)>();
                    list.Add((position, group, i));
                }
            }
            foreach (var finding in findings)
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
