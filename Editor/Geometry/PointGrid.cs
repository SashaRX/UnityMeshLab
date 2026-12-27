using System;
using System.Collections.Generic;
using UnityEngine;
using static SashaRX.MeshLab.FiniteValues;

namespace SashaRX.MeshLab
{
    /// <summary>
    /// Points bucketed in cells as wide as a search radius, for "nearest point within the radius" and "every
    /// point within the radius" lookups without a scan of every point. Answers as the full scan does: the point
    /// with the smallest squared distance below the radius squared, the lowest index among equal distances, -1
    /// when none is that close.
    /// </summary>
    internal sealed class PointGrid
    {
        readonly Vector3[] points;
        readonly float radiusSquared;
        readonly double cell;
        readonly Dictionary<(long, long, long), List<int>> cells = new Dictionary<(long, long, long), List<int>>();

        /// <param name="points">Kept by reference: not changed while the grid is in use.</param>
        /// <param name="radiusSquared">A point is found when its squared distance is strictly below this.</param>
        internal PointGrid(Vector3[] points, float radiusSquared)
        {
            if (points == null) throw new ArgumentNullException(nameof(points));
            if (!(radiusSquared > 0f) || float.IsInfinity(radiusSquared))
                throw new ArgumentOutOfRangeException(nameof(radiusSquared), "A positive, finite squared radius is required.");
            this.points = points;
            this.radiusSquared = radiusSquared;
            // A cell at least as wide as the radius: every point within it lies in the 27 cells around a query.
            cell = Math.Sqrt(radiusSquared) * 1.0001;
            for (int i = 0; i < points.Length; i++)
            {
                if (!TryCell(points[i], out var key)) continue; // a non-finite point is never within any radius
                if (!cells.TryGetValue(key, out var list)) cells[key] = list = new List<int>(1);
                list.Add(i);
            }
        }

        bool TryCell(Vector3 p, out (long, long, long) key)
        {
            key = default;
            if (!Finite(p.x) || !Finite(p.y) || !Finite(p.z)) return false;
            key = ((long)Math.Floor(p.x / cell), (long)Math.Floor(p.y / cell), (long)Math.Floor(p.z / cell));
            return true;
        }


        /// <summary>The nearest point within the radius of <paramref name="p"/>, or -1.</summary>
        internal int Nearest(Vector3 p)
        {
            if (!TryCell(p, out var key)) return -1;
            var (cx, cy, cz) = key;
            int best = -1;
            float bestDistance = radiusSquared;
            for (long dx = -1; dx <= 1; dx++)
                for (long dy = -1; dy <= 1; dy++)
                    for (long dz = -1; dz <= 1; dz++)
                    {
                        if (!cells.TryGetValue((cx + dx, cy + dy, cz + dz), out var list)) continue;
                        foreach (int i in list)
                        {
                            float d = Vector3.SqrMagnitude(points[i] - p);
                            if (d < bestDistance || (d == bestDistance && best >= 0 && i < best))
                            {
                                bestDistance = d;
                                best = i;
                            }
                        }
                    }
            return best;
        }

        /// <summary>Adds the number of every point within the radius of <paramref name="p"/> to <paramref name="found"/>, in no order.</summary>
        internal void Within(Vector3 p, List<int> found)
        {
            if (!TryCell(p, out var key)) return;
            var (cx, cy, cz) = key;
            for (long dx = -1; dx <= 1; dx++)
                for (long dy = -1; dy <= 1; dy++)
                    for (long dz = -1; dz <= 1; dz++)
                    {
                        if (!cells.TryGetValue((cx + dx, cy + dy, cz + dz), out var list)) continue;
                        foreach (int i in list)
                            if (Vector3.SqrMagnitude(points[i] - p) < radiusSquared) found.Add(i);
                    }
        }
    }
}
