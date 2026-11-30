using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    // The base probes of an open space: a node every GridStep on the world's multiples of it, and at each node, for every
    // level the player can be at there, a probe low over the ground and one above it. Refine adds the same pairs on a finer
    // lattice where the light changes.
    internal static class ProbeOutdoorLattice
    {
        private const string Base = "Lattice of the open space";

        // geometry: what a probe must stay clear of (the scene's triangles); null skips the check.
        public static List<ProbeCandidate> Generate(ProbeOutdoorSurface surface, ProbeGeometryIndex geometry, ProbeOutdoorSettings settings, CancellationToken cancel)
        {
            var columnOf = ColumnOf(surface);
            var candidates = new List<ProbeCandidate>();
            foreach (var cell in Cells(surface, settings.GridStep))
            {
                cancel.ThrowIfCancellationRequested();
                var node = new Vector3(cell.Key.x * settings.GridStep, 0f, cell.Key.z * settings.GridStep);
                foreach (var level in Levels(surface, cell.Value, settings))
                    Place(surface, geometry, settings, node, level, columnOf, candidates, Base);
            }
            return candidates;
        }

        // What Refine added, by why.
        internal struct Refined
        {
            public int CoverEdges, Entrances;
        }

        // The probes a lattice of GridStep misses: where the light changes within a step. A finer lattice (RefineStep) is laid
        // only over the cells at the edge of what is overhead (a cell mostly under cover next to one mostly under the sky, both
        // get probes: the pair across the edge) and over the doorsteps of the rooms, where the rooms' own probes begin. The
        // surface must have its cover marked. existing: the probes already there, none is doubled. Only accepted probes return.
        public static List<ProbeCandidate> Refine(ProbeOutdoorSurface surface, ProbeGeometryIndex geometry, ProbeOutdoorSettings settings,
            IEnumerable<ProbeCandidate> existing, CancellationToken cancel, out Refined counts)
        {
            counts = default;
            var added = new List<ProbeCandidate>();
            float step = settings.RefineStep;
            if (step <= 0f)
                return added;
            var columnOf = ColumnOf(surface);
            var cells = new Dictionary<(int z, int x), List<(List<int> spans, float floor, bool covered, bool entrance)>>();
            var order = new List<(int z, int x)>();
            foreach (var cell in Cells(surface, step))
            {
                cancel.ThrowIfCancellationRequested();
                order.Add(cell.Key);
                cells[cell.Key] = Levels(surface, cell.Value, settings).Select(level => (level, surface.Spans[level[0]].floor,
                    level.Count(i => surface.Spans[i].covered) * 2 > level.Count, level.Any(i => surface.Spans[i].entrance))).ToList();
            }

            var taken = new Dictionary<Vector3Int, List<Vector3>>();
            foreach (var candidate in existing.Where(candidate => candidate.status == ProbeCandidateStatus.Accepted))
                Take(taken, candidate.position, settings.RefineSpacing);
            var placed = new List<ProbeCandidate>();
            foreach (var key in order)
            {
                cancel.ThrowIfCancellationRequested();
                foreach (var level in cells[key])
                {
                    bool edge = false;
                    foreach (var next in new[] { (key.z, key.x - 1), (key.z, key.x + 1), (key.z - 1, key.x), (key.z + 1, key.x) })
                        edge |= cells.TryGetValue(next, out var others)
                            && others.Any(other => other.covered != level.covered && Mathf.Abs(other.floor - level.floor) <= settings.LevelGap);
                    if (!edge && !level.entrance)
                        continue;
                    placed.Clear();
                    Place(surface, geometry, settings, new Vector3(key.x * step, 0f, key.z * step), level.spans, columnOf, placed,
                        level.entrance ? "By the way into a room" : level.covered ? "Edge of a cover, the side under it" : "Edge of a cover, the side under the sky");
                    int kept = 0;
                    foreach (var candidate in placed.Where(candidate => candidate.status == ProbeCandidateStatus.Accepted))
                    {
                        if (Near(taken, candidate.position, settings.RefineSpacing))
                            continue;
                        Take(taken, candidate.position, settings.RefineSpacing);
                        added.Add(candidate);
                        kept++;
                    }
                    if (level.entrance) counts.Entrances += kept;
                    else counts.CoverEdges += kept;
                }
            }
            return added;
        }

        private static Vector3Int Bucket(Vector3 position, float size) =>
            new Vector3Int(Mathf.FloorToInt(position.x / size), Mathf.FloorToInt(position.y / size), Mathf.FloorToInt(position.z / size));

        private static void Take(Dictionary<Vector3Int, List<Vector3>> taken, Vector3 position, float size)
        {
            var bucket = Bucket(position, size);
            if (!taken.TryGetValue(bucket, out var list))
                taken[bucket] = list = new List<Vector3>();
            list.Add(position);
        }

        private static bool Near(Dictionary<Vector3Int, List<Vector3>> taken, Vector3 position, float size)
        {
            var bucket = Bucket(position, size);
            for (int x = -1; x <= 1; x++)
                for (int y = -1; y <= 1; y++)
                    for (int z = -1; z <= 1; z++)
                        if (taken.TryGetValue(bucket + new Vector3Int(x, y, z), out var list) && list.Any(other => (other - position).sqrMagnitude < size * size))
                            return true;
            return false;
        }

        private static int[] ColumnOf(ProbeOutdoorSurface surface)
        {
            var columnOf = new int[surface.Spans.Length];
            for (int column = 0; column < surface.ColumnCount; column++)
                for (int i = surface.Start[column]; i < surface.Start[column + 1]; i++)
                    columnOf[i] = column;
            return columnOf;
        }

        // The places probes can go (reachable, outside the rooms) by the node of a lattice of this step they are nearest to.
        private static SortedDictionary<(int z, int x), List<int>> Cells(ProbeOutdoorSurface surface, float step)
        {
            var cells = new SortedDictionary<(int z, int x), List<int>>();
            for (int column = 0; column < surface.ColumnCount; column++)
            {
                if (surface.Start[column] == surface.Start[column + 1])
                    continue;
                var center = surface.ColumnCenter(column);
                var key = (Mathf.RoundToInt(center.z / step), Mathf.RoundToInt(center.x / step));
                for (int i = surface.Start[column]; i < surface.Start[column + 1]; i++)
                {
                    if (!surface.Spans[i].reachable || surface.Spans[i].interior)
                        continue;
                    if (!cells.TryGetValue(key, out var list))
                        cells[key] = list = new List<int>();
                    list.Add(i);
                }
            }
            return cells;
        }

        // The floors of one cell by level, lowest first. Measured from the level's lowest floor, not from the floor before: a
        // ramp between two levels in one cell must not chain them into one.
        private static List<List<int>> Levels(ProbeOutdoorSurface surface, List<int> cell, ProbeOutdoorSettings settings)
        {
            var levels = new List<List<int>>();
            var byHeight = cell.OrderBy(i => surface.Spans[i].floor).ToList();
            int first = 0;
            for (int i = 1; i <= byHeight.Count; i++)
            {
                if (i < byHeight.Count && surface.Spans[byHeight[i]].floor - surface.Spans[byHeight[first]].floor <= settings.LevelGap)
                    continue;
                levels.Add(byHeight.GetRange(first, i - first));
                first = i;
            }
            return levels;
        }

        // One level of one cell: the probes go over the free place nearest to the node.
        private static void Place(ProbeOutdoorSurface surface, ProbeGeometryIndex geometry, ProbeOutdoorSettings settings, Vector3 node,
            List<int> level, int[] columnOf, List<ProbeCandidate> candidates, string what)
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
                    what + ", low over the ground", geometry, settings);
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
                    what + (float.IsPositiveInfinity(span.ceiling) ? ", over the player's head" : ", under what is overhead"),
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
