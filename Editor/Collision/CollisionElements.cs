using System.Collections.Generic;
using UnityEngine;

namespace SashaRX.MeshLab
{
    /// <summary>
    /// A mesh's elements: the pieces of its surface that touch at no point, as a modelling
    /// package shows them (a chair's seat, each leg, each bolt). Vertices are joined by exact
    /// position first, so a seam of the UVs or a hard edge splits nothing. The elements are
    /// numbered in the order of their first triangle, which is theirs for as long as the mesh
    /// is the same: the plan names an element by that number. Plain data, safe on a worker.
    /// </summary>
    internal static class CollisionElements
    {
        internal sealed class Found
        {
            internal int count;
            /// <summary>The element each triangle belongs to.</summary>
            internal int[] ofTriangle;
            /// <summary>Per element: its triangles, its box in the mesh's frame, and the area of its faces.</summary>
            internal int[] triangles;
            internal Vector3[] min, max;
            internal float[] area;
            /// <summary>The triangles element by element, in their own order within one, and where each element's begin (one more than the elements).</summary>
            internal int[] ordered, first;

            /// <summary>Whether the element has a surface: one of faces without area (a leftover of the modelling) can be no part.</summary>
            internal bool HasSurface(int element) => area[element] > 0f;
        }

        internal static Found Find(Vector3[] positions, int[] indices)
        {
            var slots = MeshGeometry.WeldPositions(positions, out int distinct);
            var set = new DisjointSet(distinct);
            int faces = indices.Length / 3;
            for (int t = 0; t < faces; t++)
            {
                set.Union(slots[indices[t * 3]], slots[indices[t * 3 + 1]]);
                set.Union(slots[indices[t * 3]], slots[indices[t * 3 + 2]]);
            }
            var found = new Found { ofTriangle = new int[faces] };
            var number = new Dictionary<int, int>();
            var triangles = new List<int>();
            var min = new List<Vector3>();
            var max = new List<Vector3>();
            var area = new List<float>();
            for (int t = 0; t < faces; t++)
            {
                int root = set.Find(slots[indices[t * 3]]);
                if (!number.TryGetValue(root, out int element))
                {
                    element = number.Count;
                    number.Add(root, element);
                    triangles.Add(0);
                    min.Add(positions[indices[t * 3]]);
                    max.Add(positions[indices[t * 3]]);
                    area.Add(0f);
                }
                found.ofTriangle[t] = element;
                triangles[element]++;
                Vector3 a = positions[indices[t * 3]], b = positions[indices[t * 3 + 1]], c = positions[indices[t * 3 + 2]];
                area[element] += Vector3.Cross(b - a, c - a).magnitude * .5f;
                for (int k = 0; k < 3; k++)
                {
                    var p = positions[indices[t * 3 + k]];
                    min[element] = Vector3.Min(min[element], p);
                    max[element] = Vector3.Max(max[element], p);
                }
            }
            found.count = number.Count;
            found.triangles = triangles.ToArray();
            found.min = min.ToArray();
            found.max = max.ToArray();
            found.area = area.ToArray();
            // Taking one element apart then walks its own triangles, not all of the mesh's: a kit of thousands of
            // loose pieces is taken apart in one pass.
            found.first = new int[found.count + 1];
            for (int e = 0; e < found.count; e++) found.first[e + 1] = found.first[e] + triangles[e];
            found.ordered = new int[faces];
            var next = (int[])found.first.Clone();
            for (int t = 0; t < faces; t++) found.ordered[next[found.ofTriangle[t]]++] = t;
            return found;
        }

        /// <summary>One element as a mesh of its own: its triangles on its own vertices.</summary>
        internal static void Take(Vector3[] positions, int[] indices, Found found, int element, out Vector3[] points, out int[] faces)
        {
            var remap = new Dictionary<int, int>();
            var own = new List<Vector3>();
            var list = new List<int>(found.triangles[element] * 3);
            for (int i = found.first[element]; i < found.first[element + 1]; i++) Add(positions, indices, found.ordered[i], remap, own, list);
            points = own.ToArray();
            faces = list.ToArray();
        }

        /// <summary>
        /// The mesh without the elements marked in <paramref name="taken"/>, added to a part's
        /// geometry: every point through <paramref name="place"/>, the faces turned back where
        /// that mirrors them (<paramref name="mirrored"/>, read on the main thread). With nothing
        /// found the whole mesh is added.
        /// </summary>
        internal static void AddRest(Vector3[] positions, int[] indices, Found found, bool[] taken, Matrix4x4 place, bool mirrored,
            List<Vector3> points, List<int> faces)
        {
            var remap = new Dictionary<int, int>();
            var own = new List<Vector3>();
            var list = new List<int>();
            int count = indices.Length / 3;
            for (int t = 0; t < count; t++)
                if (found == null || !taken[found.ofTriangle[t]]) Add(positions, indices, t, remap, own, list);
            int offset = points.Count;
            foreach (var point in own) points.Add(place.MultiplyPoint3x4(point));
            for (int i = 0; i + 2 < list.Count; i += 3)
            {
                faces.Add(list[i] + offset);
                faces.Add(list[mirrored ? i + 2 : i + 1] + offset);
                faces.Add(list[mirrored ? i + 1 : i + 2] + offset);
            }
        }

        static void Add(Vector3[] positions, int[] indices, int triangle, Dictionary<int, int> remap, List<Vector3> own, List<int> list)
        {
            for (int k = 0; k < 3; k++)
            {
                int vertex = indices[triangle * 3 + k];
                if (!remap.TryGetValue(vertex, out int index))
                {
                    index = own.Count;
                    remap.Add(vertex, index);
                    own.Add(positions[vertex]);
                }
                list.Add(index);
            }
        }
    }
}
