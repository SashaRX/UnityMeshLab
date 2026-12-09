// MeshElements.cs — a mesh's elements: the pieces whose polygons share no point with another's
// (an element as 3ds Max and Maya name it). Pure data, safe on a worker.
using System.Collections.Generic;

namespace SashaRX.UnityMeshLab
{
    internal static class MeshElements
    {
        /// <summary>
        /// The element of each polygon, given the polygons' corner counts and their corners' points
        /// (<paramref name="corners"/> in polygon order), numbered from 0 in the order of each
        /// element's first polygon. Polygons sharing a point are of one element.
        /// </summary>
        internal static int[] PolygonGroups(IReadOnlyList<int> sizes, IReadOnlyList<int> corners, int pointCount, out int count)
        {
            var points = new DisjointSet(pointCount);
            for (int p = 0, c = 0; p < sizes.Count; c += sizes[p], p++)
                for (int k = 1; k < sizes[p]; k++) points.Union(corners[c], corners[c + k]);
            var groups = new int[sizes.Count];
            var number = new Dictionary<int, int>();
            for (int p = 0, c = 0; p < sizes.Count; c += sizes[p], p++)
            {
                int root = sizes[p] > 0 ? points.Find(corners[c]) : -1 - p;
                if (!number.TryGetValue(root, out int group)) number[root] = group = number.Count;
                groups[p] = group;
            }
            count = number.Count;
            return groups;
        }

        /// <summary>
        /// A set of places told within a hair (a millionth of their extent): the places of picked vertices, asked of the
        /// same mesh imported again, whose positions may differ in the last bits.
        /// </summary>
        internal sealed class Places
        {
            readonly Dictionary<(long, long, long), List<UnityEngine.Vector3>> cells = new Dictionary<(long, long, long), List<UnityEngine.Vector3>>();
            readonly float reach;
            readonly HashSet<UnityEngine.Vector3> exact = new HashSet<UnityEngine.Vector3>(ExactVector3Comparer.Instance);

            internal Places(IReadOnlyList<UnityEngine.Vector3> points)
            {
                float extent = 0f;
                if (points.Count > 0)
                {
                    var min = points[0];
                    var max = points[0];
                    foreach (var p in points) { min = UnityEngine.Vector3.Min(min, p); max = UnityEngine.Vector3.Max(max, p); }
                    var size = max - min;
                    extent = UnityEngine.Mathf.Max(size.x, UnityEngine.Mathf.Max(size.y, size.z));
                    foreach (var p in points) extent = UnityEngine.Mathf.Max(extent, UnityEngine.Mathf.Abs(p.x), UnityEngine.Mathf.Abs(p.y), UnityEngine.Mathf.Abs(p.z));
                }
                reach = UnityEngine.Mathf.Max(extent * 1e-6f, 1e-7f);
                foreach (var p in points)
                {
                    exact.Add(p);
                    var key = Key(p);
                    if (!cells.TryGetValue(key, out var list)) cells[key] = list = new List<UnityEngine.Vector3>();
                    list.Add(p);
                }
            }

            (long, long, long) Key(UnityEngine.Vector3 p) =>
                ((long)System.Math.Floor(p.x / reach), (long)System.Math.Floor(p.y / reach), (long)System.Math.Floor(p.z / reach));

            /// <summary>Whether the place is one of the set's, bit for bit.</summary>
            internal bool ContainsExactly(UnityEngine.Vector3 p) => exact.Contains(p);

            internal bool Contains(UnityEngine.Vector3 p)
            {
                var (x, y, z) = Key(p);
                for (long dx = -1; dx <= 1; dx++)
                    for (long dy = -1; dy <= 1; dy++)
                        for (long dz = -1; dz <= 1; dz++)
                            if (InCell((x + dx, y + dy, z + dz), p)) return true;
                return false;
            }

            bool InCell((long, long, long) key, UnityEngine.Vector3 p)
            {
                if (!cells.TryGetValue(key, out var list)) return false;
                foreach (var q in list)
                    if (UnityEngine.Mathf.Abs(q.x - p.x) <= reach && UnityEngine.Mathf.Abs(q.y - p.y) <= reach && UnityEngine.Mathf.Abs(q.z - p.z) <= reach)
                        return true;
                return false;
            }
        }
    }
}
