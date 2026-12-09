using System;
using System.Collections.Generic;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>
    /// A part of a model's surface on its way to a collision shape: its own points and triangles,
    /// in the model's frame, with its convex hull. <see cref="Cut"/> splits it by a plane across an
    /// axis of the frame, <see cref="Islands"/> into the pieces that do not touch. Plain data.
    /// </summary>
    internal sealed class CollisionPiece
    {
        internal Vector3[] points;
        internal int[] triangles;
        internal Vector3 min, max;
        /// <summary>The hull's corners and outward triangles; empty for a flat piece.</summary>
        internal Vector3[] hullPoints = Array.Empty<Vector3>();
        internal int[] hullTriangles = Array.Empty<int>();
        internal double volume;
        /// <summary>The air under the hull (<see cref="CollisionAir"/>), once measured; −1 before.</summary>
        internal float air = -1;

        internal bool Flat => hullTriangles.Length == 0;
        internal float Diagonal => (max - min).magnitude;

        internal CollisionPiece(Vector3[] points, int[] triangles)
        {
            this.points = points;
            this.triangles = triangles;
            Bound();
            if (ConvexHull.Build(points, out hullPoints, out hullTriangles)) volume = ConvexHull.Volume(hullPoints, hullTriangles);
            else { hullPoints = Array.Empty<Vector3>(); hullTriangles = Array.Empty<int>(); }
        }

        void Bound()
        {
            min = max = points.Length > 0 ? points[0] : Vector3.zero;
            foreach (var p in points) { min = Vector3.Min(min, p); max = Vector3.Max(max, p); }
        }

        internal float Area()
        {
            double area = 0;
            for (int i = 0; i + 2 < triangles.Length; i += 3)
                area += Vector3.Cross(points[triangles[i + 1]] - points[triangles[i]], points[triangles[i + 2]] - points[triangles[i]]).magnitude * .5;
            return (float)area;
        }

        /// <summary>
        /// Per triangle: whether the piece of the surface it belongs to is closed (every edge of the
        /// piece between exactly two of its triangles).
        /// </summary>
        internal static bool[] ClosedTriangles(int vertexCount, int[] triangles)
        {
            var set = new DisjointSet(vertexCount);
            for (int i = 0; i + 2 < triangles.Length; i += 3)
            {
                set.Union(triangles[i], triangles[i + 1]);
                set.Union(triangles[i], triangles[i + 2]);
            }
            var uses = new Dictionary<long, int>(triangles.Length, PackedKeyComparer.Instance);
            for (int i = 0; i + 2 < triangles.Length; i += 3)
                for (int k = 0; k < 3; k++)
                {
                    int a = triangles[i + k], b = triangles[i + (k + 1) % 3];
                    long key = a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;
                    uses.TryGetValue(key, out int count);
                    uses[key] = count + 1;
                }
            var open = new HashSet<int>();
            foreach (var use in uses)
                if (use.Value != 2) open.Add(set.Find((int)(use.Key >> 32)));
            var closed = new bool[triangles.Length / 3];
            for (int t = 0; t < closed.Length; t++) closed[t] = !open.Contains(set.Find(triangles[t * 3]));
            return closed;
        }

        /// <summary>The pieces of the surface that share no vertex, each a piece of its own.</summary>
        internal static List<CollisionPiece> Islands(Vector3[] points, int[] triangles)
        {
            var set = new DisjointSet(points.Length);
            for (int i = 0; i + 2 < triangles.Length; i += 3)
            {
                set.Union(triangles[i], triangles[i + 1]);
                set.Union(triangles[i], triangles[i + 2]);
            }
            var byRoot = new Dictionary<int, List<int>>();
            var order = new List<int>();
            for (int i = 0; i + 2 < triangles.Length; i += 3)
            {
                int root = set.Find(triangles[i]);
                if (!byRoot.TryGetValue(root, out var list)) { byRoot[root] = list = new List<int>(); order.Add(root); }
                list.Add(triangles[i]); list.Add(triangles[i + 1]); list.Add(triangles[i + 2]);
            }
            var pieces = new List<CollisionPiece>(order.Count);
            foreach (int root in order) pieces.Add(Compact(points, byRoot[root]));
            return pieces;
        }

        static CollisionPiece Compact(Vector3[] points, List<int> faces)
        {
            var remap = new Dictionary<int, int>();
            var own = new List<Vector3>();
            var indices = new int[faces.Count];
            for (int i = 0; i < faces.Count; i++)
            {
                if (!remap.TryGetValue(faces[i], out int index))
                {
                    index = own.Count;
                    remap.Add(faces[i], index);
                    own.Add(points[faces[i]]);
                }
                indices[i] = index;
            }
            return new CollisionPiece(own.ToArray(), indices);
        }

        /// <summary>
        /// The surface on each side of the plane <paramref name="axis"/> = <paramref name="at"/>: a
        /// triangle across it is cut, a vertex within <paramref name="epsilon"/> of it lies on it.
        /// Either side may be empty (null).
        /// </summary>
        internal void Cut(int axis, float at, float epsilon, out CollisionPiece low, out CollisionPiece high)
        {
            var side = new int[points.Length];
            for (int v = 0; v < points.Length; v++)
            {
                float d = points[v][axis] - at;
                side[v] = d > epsilon ? 1 : d < -epsilon ? -1 : 0;
            }
            var all = new List<Vector3>(points);
            var lowFaces = new List<int>();
            var highFaces = new List<int>();
            var crossings = new Dictionary<long, int>(PackedKeyComparer.Instance);
            var polygon = new int[4];
            for (int i = 0; i + 2 < triangles.Length; i += 3)
            {
                int a = triangles[i], b = triangles[i + 1], c = triangles[i + 2];
                int least = Math.Min(side[a], Math.Min(side[b], side[c]));
                int most = Math.Max(side[a], Math.Max(side[b], side[c]));
                if (most <= 0) { lowFaces.Add(a); lowFaces.Add(b); lowFaces.Add(c); continue; }
                if (least >= 0) { highFaces.Add(a); highFaces.Add(b); highFaces.Add(c); continue; }
                Clip(a, b, c, -1, lowFaces);
                Clip(a, b, c, 1, highFaces);
            }
            low = lowFaces.Count > 0 ? Compact(all.ToArray(), lowFaces) : null;
            high = highFaces.Count > 0 ? Compact(all.ToArray(), highFaces) : null;

            // The part of triangle a, b, c on the side asked for, as a fan.
            void Clip(int a, int b, int c, int keep, List<int> output)
            {
                int count = 0;
                Span<int> corner = stackalloc int[3] { a, b, c };
                for (int k = 0; k < 3; k++)
                {
                    int from = corner[k], to = corner[(k + 1) % 3];
                    if (side[from] != -keep) polygon[count++] = from;
                    if (side[from] * side[to] < 0) polygon[count++] = Crossing(from, to);
                }
                for (int k = 1; k + 1 < count; k++) { output.Add(polygon[0]); output.Add(polygon[k]); output.Add(polygon[k + 1]); }
            }

            int Crossing(int from, int to)
            {
                long key = from < to ? ((long)from << 32) | (uint)to : ((long)to << 32) | (uint)from;
                if (crossings.TryGetValue(key, out int index)) return index;
                var p = points[from];
                var q = points[to];
                float t = (at - p[axis]) / (q[axis] - p[axis]);
                var point = p + (q - p) * t;
                point[axis] = at;
                index = all.Count;
                all.Add(point);
                crossings.Add(key, index);
                return index;
            }
        }
    }
}
