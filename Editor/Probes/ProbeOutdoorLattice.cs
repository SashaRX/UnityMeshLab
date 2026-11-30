using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    // The base probes of an open space: a node every GridStep on the world's multiples of it, and at each node, for every
    // level the player can be at there, a probe low over the ground and one above it.
    internal static class ProbeOutdoorLattice
    {
        // geometry: what a probe must stay clear of (the scene's triangles); null skips the check.
        public static List<ProbeCandidate> Generate(ProbeOutdoorSurface surface, ProbeGeometryIndex geometry, ProbeOutdoorSettings settings, CancellationToken cancel)
        {
            var cells = new SortedDictionary<(int z, int x), List<int>>();
            for (int column = 0; column < surface.ColumnCount; column++)
            {
                if (surface.Start[column] == surface.Start[column + 1])
                    continue;
                var center = surface.ColumnCenter(column);
                var key = (Mathf.RoundToInt(center.z / settings.GridStep), Mathf.RoundToInt(center.x / settings.GridStep));
                for (int i = surface.Start[column]; i < surface.Start[column + 1]; i++)
                {
                    if (!surface.Spans[i].reachable || surface.Spans[i].interior)
                        continue;
                    if (!cells.TryGetValue(key, out var list))
                        cells[key] = list = new List<int>();
                    list.Add(i);
                }
            }

            var columnOf = new int[surface.Spans.Length];
            for (int column = 0; column < surface.ColumnCount; column++)
                for (int i = surface.Start[column]; i < surface.Start[column + 1]; i++)
                    columnOf[i] = column;

            var candidates = new List<ProbeCandidate>();
            foreach (var cell in cells)
            {
                cancel.ThrowIfCancellationRequested();
                var node = new Vector3(cell.Key.x * settings.GridStep, 0f, cell.Key.z * settings.GridStep);
                var byHeight = cell.Value.OrderBy(i => surface.Spans[i].floor).ToList();
                int first = 0;
                for (int i = 1; i <= byHeight.Count; i++)
                {
                    // Measured from the level's lowest floor, not from the floor before: a ramp between two levels in one cell
                    // must not chain them into one.
                    if (i < byHeight.Count && surface.Spans[byHeight[i]].floor - surface.Spans[byHeight[first]].floor <= settings.LevelGap)
                        continue;
                    Place(surface, geometry, settings, node, byHeight.GetRange(first, i - first), columnOf, candidates);
                    first = i;
                }
            }
            return candidates;
        }

        // One level of one cell: the probes go over the free place nearest to the node.
        private static void Place(ProbeOutdoorSurface surface, ProbeGeometryIndex geometry, ProbeOutdoorSettings settings, Vector3 node,
            List<int> level, int[] columnOf, List<ProbeCandidate> candidates)
        {
            float Distance(int span) { var c = surface.ColumnCenter(columnOf[span]); return (c.x - node.x) * (c.x - node.x) + (c.z - node.z) * (c.z - node.z); }
            ProbeCandidate blocked = null, lowOnly = null, highBlocked = null;
            foreach (int index in level.OrderBy(Distance).ThenBy(i => surface.Spans[i].floor))
            {
                var span = surface.Spans[index];
                var ground = surface.ColumnCenter(columnOf[index]);
                ground.y = span.floor;
                float room = span.ceiling - span.floor - settings.MinClearance;
                var low = Make(ground + Vector3.up * Mathf.Min(settings.LowHeight, room), ProbeCandidatePurpose.OutdoorLow,
                    "Lattice of the open space, low over the ground", geometry, settings);
                if (low.status == ProbeCandidateStatus.Rejected)
                {
                    blocked = blocked ?? low;
                    continue;
                }
                float highY = Mathf.Min(settings.HighHeight, room);
                if (highY - (low.position.y - span.floor) < settings.MinLayerGap)
                {
                    candidates.Add(low);
                    return;
                }
                var high = Make(ground + Vector3.up * highY, ProbeCandidatePurpose.OutdoorHigh,
                    float.IsPositiveInfinity(span.ceiling) ? "Lattice of the open space, over the player's head" : "Lattice of the open space, under what is overhead",
                    geometry, settings);
                if (high.status == ProbeCandidateStatus.Rejected)
                {
                    // A model hangs over this place: the pair goes to the next place free at both heights.
                    if (lowOnly == null)
                    {
                        lowOnly = low;
                        highBlocked = high;
                    }
                    continue;
                }
                candidates.Add(low);
                candidates.Add(high);
                return;
            }
            // No place free at both heights: the low probe alone where it stood free. What was rejected is kept, so the debug
            // view and the report can say why a cell has a probe less.
            if (lowOnly != null)
            {
                candidates.Add(lowOnly);
                candidates.Add(highBlocked);
            }
            else if (blocked != null)
                candidates.Add(blocked);
        }

        private static ProbeCandidate Make(Vector3 position, ProbeCandidatePurpose purpose, string reason, ProbeGeometryIndex geometry, ProbeOutdoorSettings settings)
        {
            var candidate = new ProbeCandidate { position = position, found = position, purpose = purpose, reason = reason, status = ProbeCandidateStatus.Accepted };
            if (geometry == null)
                return candidate;
            if (geometry.Nearest(position, 2f, out var nearest))
                candidate.clearance = nearest.distance;
            if (!geometry.IsFree(position, settings.MinClearance))
                ProbeCandidateGenerator.Reject(candidate, "No free place over the ground in this cell: inside a model or too close to a surface");
            else
                candidate.check = "Free place over ground the player can reach";
            return candidate;
        }
    }
}
