using System.Collections.Generic;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>
    /// A collision mesh's vertices joined by position alone: a collider has no use for UVs,
    /// normals or colours, so the corners a model splits at UV seams and hard edges are one
    /// vertex, and so are corners an export left a hair apart. Positions within the tolerance of
    /// an earlier kept position take its slot; the slot keeps the first position seen.
    /// </summary>
    internal static class CollisionWeld
    {
        /// <summary>Corners closer than this fraction of the mesh's diagonal are one vertex.</summary>
        internal const float RelativeTolerance = 1e-5f;

        // Cells along an axis at most: the cell grows past twice the tolerance for a mesh wider than this.
        const float MaxCells = 1 << 20;

        /// <summary>slot[i]: the welded vertex of position i (0..count−1), in first-seen order.</summary>
        internal static int[] Slots(Vector3[] positions, float tolerance, out int count, out Vector3[] welded)
        {
            var slots = new int[positions.Length];
            var kept = new List<Vector3>(positions.Length);
            if (!(tolerance > 0))
            {
                slots = MeshGeometry.WeldPositions(positions, out count);
                welded = new Vector3[count];
                for (int v = 0; v < positions.Length; v++) welded[slots[v]] = positions[v];
                return slots;
            }
            // Cells counted from the mesh's own corner, so their range follows the mesh's size and
            // not its offset from the origin; never more than about a million along an axis.
            var origin = positions.Length > 0 ? positions[0] : Vector3.zero;
            var top = origin;
            foreach (var q in positions) { origin = Vector3.Min(origin, q); top = Vector3.Max(top, q); }
            var size = top - origin;
            float cell = Mathf.Max(tolerance * 2, Mathf.Max(size.x, Mathf.Max(size.y, size.z)) / MaxCells);
            var grid = new Dictionary<(int, int, int), List<int>>();
            float limit = tolerance * tolerance;
            for (int v = 0; v < positions.Length; v++)
            {
                var p = positions[v];
                var key = Cell(p - origin, cell);
                int found = Nearby(grid, key, kept, p, limit);
                if (found < 0)
                {
                    found = kept.Count;
                    kept.Add(p);
                    if (!grid.TryGetValue(key, out var list)) grid[key] = list = new List<int>(1);
                    list.Add(found);
                }
                slots[v] = found;
            }
            count = kept.Count;
            welded = kept.ToArray();
            return slots;
        }

        /// <summary>The weld tolerance for these positions: <see cref="RelativeTolerance"/> of their diagonal.</summary>
        internal static float Tolerance(Vector3[] positions) => CollisionSimplifier.Diagonal(positions) * RelativeTolerance;

        static (int, int, int) Cell(Vector3 p, float cell) =>
            (Mathf.FloorToInt(p.x / cell), Mathf.FloorToInt(p.y / cell), Mathf.FloorToInt(p.z / cell));

        static int Nearby(Dictionary<(int, int, int), List<int>> grid, (int x, int y, int z) key, List<Vector3> kept, Vector3 p, float limit)
        {
            for (int dx = -1; dx <= 1; dx++)
                for (int dy = -1; dy <= 1; dy++)
                    for (int dz = -1; dz <= 1; dz++)
                    {
                        if (!grid.TryGetValue((key.x + dx, key.y + dy, key.z + dz), out var list)) continue;
                        foreach (int k in list)
                            if ((kept[k] - p).sqrMagnitude <= limit) return k;
                    }
            return -1;
        }
    }
}
