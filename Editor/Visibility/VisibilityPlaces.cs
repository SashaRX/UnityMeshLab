// VisibilityPlaces.cs — where the eyes of a visibility run stand: places on the walkable triangles (the NavMesh), either on
// one grid of the spacing or denser at the walking's edges (walls, corners, doorways, ledges), where what a player sees
// changes over a step, and sparser in the open, where it barely changes. Pure data in and out: the tab's live preview
// runs it on a worker, the run's capture on the main thread.

using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static class VisibilityPlaces
    {
        /// <summary>The places of a run and what they were laid out with.</summary>
        internal sealed class Layout
        {
            // The places the eyes stand over.
            public Vector3[] places = Array.Empty<Vector3>();
            // Every place of the fine grid the places were picked from (the places themselves on one grid): the floors the
            // analysis's under-the-ground check reads, one per grid column and storey.
            public Vector3[] floor = Array.Empty<Vector3>();
            // Each place's gap to its neighbours, metres (the spacing on one grid).
            public float[] gaps = Array.Empty<float>();
            // The spacing in the open and at the edges (equal on one grid), widened when the places did not fit the limit.
            public float spacing, edgeSpacing;
            public bool widened;
        }

        // Points of one grid cell closer in height than this are one place; further apart, two floors.
        internal const float FloorGap = .25f;
        // A triangle smaller than a cell adds its centre only where no place of the cell is this close in height.
        internal const float SmallTriangleGap = 1f;
        // Two neighbouring cells' places are one walk (a step, a stair, a ramp) when their heights differ by at most this.
        const float StepRise = .75f;
        // Places further apart in height than this never crowd each other out (two storeys).
        const float StoreyGap = 1f;
        // How fast the gap grows away from an edge: metres of gap per metre from it.
        internal const float EdgeGrowth = .5f;
        // The fine grid may hold this many times the place limit before the spacing is widened.
        const int CandidateFactor = 16;

        /// <summary>Why there are no places when Place gives none, with the two settings that help, by their names in the tab.</summary>
        internal const string TooManyWords = "What the player walks on is too large for the Place limit, even with the places far apart. "
            + "Raise Place limit under Fine-tuning, or Spacing under Places.";

        /// <summary>
        /// The places on the triangles for the settings; null when even a widened spacing gives more than the place limit.
        /// </summary>
        internal static Layout Place(Vector3[] vertices, int[] indices, VisibilitySettings settings, CancellationToken cancel = default)
        {
            float open = Mathf.Max(.25f, settings.viewpointSpacing);
            float edge = settings.denserAtEdges ? Mathf.Clamp(settings.edgeSpacing, .25f, open) : open;
            int limit = Mathf.Max(1, settings.maxViewpoints);
            for (int attempt = 0; attempt < 8; attempt++, open *= 1.5f, edge *= 1.5f)
            {
                cancel.ThrowIfCancellationRequested();
                var layout = edge >= open - 1e-4f ? OneGrid(vertices, indices, open, limit) : Denser(vertices, indices, edge, open, limit, cancel);
                if (layout == null) continue;
                layout.widened = attempt > 0;
                return layout;
            }
            return null;
        }

        static Layout OneGrid(Vector3[] vertices, int[] indices, float spacing, int limit)
        {
            var grid = Cells(vertices, indices, spacing, limit);
            if (grid == null) return null;
            var places = Flatten(grid);
            var gaps = new float[places.Length];
            for (int i = 0; i < gaps.Length; i++) gaps[i] = spacing;
            return new Layout { places = places, floor = places, gaps = gaps, spacing = spacing, edgeSpacing = spacing };
        }

        static Layout Denser(Vector3[] vertices, int[] indices, float edge, float open, int limit, CancellationToken cancel)
        {
            int candidates = (long)limit * CandidateFactor > int.MaxValue ? int.MaxValue : limit * CandidateFactor;
            var cells = Cells(vertices, indices, edge, candidates);
            if (cells == null) return null;
            var layout = Thin(cells, edge, open, cancel);
            return layout.places.Length > limit ? null : layout;
        }

        /// <summary>
        /// The places of one grid of the spacing on the triangles, by cell: one per cell and floor, a triangle smaller than a
        /// cell giving its centre. Null past the limit.
        /// </summary>
        internal static Dictionary<(int, int), List<Vector3>> Cells(Vector3[] vertices, int[] indices, float spacing, int limit)
        {
            var cells = new Dictionary<(int, int), List<Vector3>>();
            var small = new List<int>();
            int count = 0;
            for (int i = 0; i + 2 < indices.Length; i += 3)
            {
                int added = OnGrid(cells, vertices[indices[i]], vertices[indices[i + 1]], vertices[indices[i + 2]], spacing, limit - count, out bool any);
                if (added < 0) return null;
                count += added;
                if (!any) small.Add(i);
            }
            // The centres of triangles smaller than a cell come after every grid place, so which is kept does not depend on
            // the triangles' order: a centre within SmallTriangleGap of a place of its cell (a step, a kerb) is the same floor.
            foreach (int i in small)
            {
                var centre = (vertices[indices[i]] + vertices[indices[i + 1]] + vertices[indices[i + 2]]) / 3f;
                var key = (Mathf.FloorToInt(centre.x / spacing), Mathf.FloorToInt(centre.z / spacing));
                if (!AddPlace(cells, key, centre, SmallTriangleGap)) continue;
                count++;
                if (count > limit) return null;
            }
            return cells;
        }

        // The grid's points on one triangle added to their cells; any: the triangle holds a grid point. Returns the places
        // added, or -1 as soon as they pass room (the place limit left), so a huge triangle is never filled past it.
        static int OnGrid(Dictionary<(int, int), List<Vector3>> cells, Vector3 a, Vector3 b, Vector3 c, float spacing, int room, out bool any)
        {
            any = false;
            int added = 0;
            float minX = Mathf.Min(a.x, Mathf.Min(b.x, c.x)), maxX = Mathf.Max(a.x, Mathf.Max(b.x, c.x));
            float minZ = Mathf.Min(a.z, Mathf.Min(b.z, c.z)), maxZ = Mathf.Max(a.z, Mathf.Max(b.z, c.z));
            for (int gx = Mathf.CeilToInt(minX / spacing - .5f); (gx + .5f) * spacing <= maxX; gx++)
                for (int gz = Mathf.CeilToInt(minZ / spacing - .5f); (gz + .5f) * spacing <= maxZ; gz++)
                {
                    float px = (gx + .5f) * spacing, pz = (gz + .5f) * spacing;
                    if (!OnTriangleXZ(a, b, c, px, pz, out float y)) continue;
                    any = true;
                    if (!AddPlace(cells, (gx, gz), new Vector3(px, y, pz), FloorGap)) continue;
                    added++;
                    if (added > room) return -1;
                }
            return added;
        }

        internal static Vector3[] Flatten(Dictionary<(int, int), List<Vector3>> cells)
        {
            int count = 0;
            foreach (var places in cells.Values) count += places.Count;
            var result = new List<Vector3>(count);
            foreach (var places in cells.Values) result.AddRange(places);
            return result.ToArray();
        }

        // Adds the place to its cell unless one there is within gap in height (the same floor).
        static bool AddPlace(Dictionary<(int, int), List<Vector3>> cells, (int, int) key, Vector3 place, float gap)
        {
            if (!cells.TryGetValue(key, out var places))
                cells[key] = places = new List<Vector3>(1);
            foreach (var other in places)
                if (Mathf.Abs(other.y - place.y) < gap) return false;
            places.Add(place);
            return true;
        }

        internal static bool OnTriangleXZ(Vector3 a, Vector3 b, Vector3 c, float x, float z, out float y)
        {
            y = 0f;
            float d = (b.z - c.z) * (a.x - c.x) + (c.x - b.x) * (a.z - c.z);
            if (Mathf.Abs(d) < 1e-8f) return false;
            float u = ((b.z - c.z) * (x - c.x) + (c.x - b.x) * (z - c.z)) / d;
            float v = ((c.z - a.z) * (x - c.x) + (a.x - c.x) * (z - c.z)) / d;
            float w = 1f - u - v;
            if (u < 0f || v < 0f || w < 0f) return false;
            y = u * a.y + v * b.y + w * c.y;
            return true;
        }

        // A place of the fine grid: its cell and its point.
        struct Node
        {
            public int gx, gz;
            public Vector3 point;
        }

        /// <summary>
        /// The fine grid's places thinned: a place at an edge of the walking (a neighbouring cell with no place it can step to)
        /// keeps the edge spacing, one further away a gap that grows with the distance up to the open spacing. Picked from the
        /// edges outwards, each kept when no place kept before is within its gap, so every place of the fine grid has a kept
        /// one within its gap.
        /// </summary>
        static Layout Thin(Dictionary<(int, int), List<Vector3>> cells, float edge, float open, CancellationToken cancel)
        {
            var nodes = Nodes(cells, out var byCell);
            var steps = EdgeSteps(nodes, byCell, cancel);
            var order = new int[nodes.Count];
            for (int i = 0; i < order.Length; i++) order[i] = i;
            // From the edges outwards; within one distance by cell and height, so the result does not depend on the triangles' order.
            Array.Sort(order, (x, y) => Compare(nodes, steps, x, y));

            var kept = new List<Vector3>();
            var gaps = new List<float>();
            var near = new Dictionary<(int, int), List<int>>();
            foreach (int n in order)
            {
                if ((kept.Count & 1023) == 0) cancel.ThrowIfCancellationRequested();
                var p = nodes[n].point;
                float gap = Mathf.Min(open, edge + EdgeGrowth * steps[n] * edge);
                if (Crowded(near, kept, p, gap, open)) continue;
                var key = (Mathf.FloorToInt(p.x / open), Mathf.FloorToInt(p.z / open));
                if (!near.TryGetValue(key, out var list)) near[key] = list = new List<int>(2);
                list.Add(kept.Count);
                kept.Add(p);
                gaps.Add(gap);
            }
            var floor = new Vector3[nodes.Count];
            for (int i = 0; i < floor.Length; i++) floor[i] = nodes[i].point;
            return new Layout { places = kept.ToArray(), floor = floor, gaps = gaps.ToArray(), spacing = open, edgeSpacing = edge };
        }

        static List<Node> Nodes(Dictionary<(int, int), List<Vector3>> cells, out Dictionary<(int, int), List<int>> byCell)
        {
            var nodes = new List<Node>();
            byCell = new Dictionary<(int, int), List<int>>(cells.Count);
            foreach (var cell in cells)
            {
                var ids = new List<int>(cell.Value.Count);
                foreach (var point in cell.Value)
                {
                    ids.Add(nodes.Count);
                    nodes.Add(new Node { gx = cell.Key.Item1, gz = cell.Key.Item2, point = point });
                }
                byCell[cell.Key] = ids;
            }
            return nodes;
        }

        static int Compare(List<Node> nodes, int[] steps, int x, int y)
        {
            int c = steps[x].CompareTo(steps[y]);
            if (c != 0) return c;
            c = nodes[x].gx.CompareTo(nodes[y].gx);
            if (c != 0) return c;
            c = nodes[x].gz.CompareTo(nodes[y].gz);
            return c != 0 ? c : nodes[x].point.y.CompareTo(nodes[y].point.y);
        }

        // Whether a kept place stands within the gap of p, horizontally, on the same storey.
        static bool Crowded(Dictionary<(int, int), List<int>> near, List<Vector3> kept, Vector3 p, float gap, float open)
        {
            int cx = Mathf.FloorToInt(p.x / open), cz = Mathf.FloorToInt(p.z / open);
            float gapSq = gap * gap;
            for (int dx = -1; dx <= 1; dx++)
                for (int dz = -1; dz <= 1; dz++)
                    if (near.TryGetValue((cx + dx, cz + dz), out var list) && Within(list, kept, p, gapSq)) return true;
            return false;
        }

        static bool Within(List<int> list, List<Vector3> kept, Vector3 p, float gapSq)
        {
            foreach (int k in list)
            {
                var q = kept[k];
                if (Mathf.Abs(q.y - p.y) >= StoreyGap) continue;
                float x = q.x - p.x, z = q.z - p.z;
                if (x * x + z * z < gapSq) return true;
            }
            return false;
        }

        // Each fine place's distance from the walking's edge in grid steps (0: at an edge): a place is at an edge when one of
        // its eight neighbouring cells has no place it can step to (a wall, a hole, a drop, the NavMesh's end), and the
        // distance spreads from those to the places joined by steps.
        static int[] EdgeSteps(List<Node> nodes, Dictionary<(int, int), List<int>> byCell, CancellationToken cancel)
        {
            var steps = new int[nodes.Count];
            var joined = new List<int>[nodes.Count];
            var queue = new Queue<int>();
            for (int n = 0; n < nodes.Count; n++)
            {
                if ((n & 4095) == 0) cancel.ThrowIfCancellationRequested();
                joined[n] = Links(nodes, byCell, n, out bool edge);
                steps[n] = edge ? 0 : int.MaxValue;
                if (edge) queue.Enqueue(n);
            }
            Spread(steps, joined, queue);
            // A walking with no edge at all (never on a real level): everything is open.
            for (int n = 0; n < steps.Length; n++)
                if (steps[n] == int.MaxValue) steps[n] = 1 << 20;
            return steps;
        }

        // The distance from the edges, a step at a time through the joined places.
        static void Spread(int[] steps, List<int>[] joined, Queue<int> queue)
        {
            while (queue.Count > 0)
            {
                int n = queue.Dequeue();
                foreach (int m in joined[n])
                {
                    if (steps[m] != int.MaxValue) continue;
                    steps[m] = steps[n] + 1;
                    queue.Enqueue(m);
                }
            }
        }

        // The places of the eight neighbouring cells n steps to; edge: one of those cells has none.
        static List<int> Links(List<Node> nodes, Dictionary<(int, int), List<int>> byCell, int n, out bool edge)
        {
            var links = new List<int>(8);
            edge = false;
            for (int dx = -1; dx <= 1; dx++)
                for (int dz = -1; dz <= 1; dz++)
                {
                    if (dx == 0 && dz == 0) continue;
                    int step = Step(nodes, byCell, n, nodes[n].gx + dx, nodes[n].gz + dz);
                    if (step < 0) edge = true;
                    else links.Add(step);
                }
            return links;
        }

        // The place of the cell n steps to (the nearest in height within StepRise), or -1.
        static int Step(List<Node> nodes, Dictionary<(int, int), List<int>> byCell, int n, int gx, int gz)
        {
            if (!byCell.TryGetValue((gx, gz), out var ids)) return -1;
            int best = -1;
            float bestRise = StepRise;
            foreach (int m in ids)
            {
                float rise = Mathf.Abs(nodes[m].point.y - nodes[n].point.y);
                if (rise > bestRise) continue;
                bestRise = rise;
                best = m;
            }
            return best;
        }
    }
}
