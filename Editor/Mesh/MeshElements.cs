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
    }
}
