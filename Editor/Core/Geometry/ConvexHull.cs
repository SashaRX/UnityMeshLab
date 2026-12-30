using System;
using System.Collections.Generic;
using UnityEngine;

namespace SashaRX.MeshLab
{
    /// <summary>
    /// The one convex hull of a set of points (quickhull, in doubles): the hull's corners, each one of
    /// the points, and its triangles facing outwards (Unity front = Cross(b − a, c − a)). Points that
    /// lie in one plane, on one line or at one place have no hull: <see cref="Build"/> answers false
    /// and the caller makes what it needs of a flat set. Arrays in, arrays out: safe on a worker.
    /// </summary>
    internal static class ConvexHull
    {
        /// <summary>A point nearer a face than this fraction of the points' size lies on it.</summary>
        internal const double RelativeEpsilon = 1e-7;

        sealed class Face
        {
            internal int a, b, c;
            internal double nx, ny, nz, offset;
            internal List<int> outside;
            internal int farthest;
            internal double farthestDistance;
            internal bool dead;
            internal int mark;
        }

        /// <summary>
        /// The hull of <paramref name="points"/>. False when they span no volume (fewer than four,
        /// or all in one plane within the epsilon).
        /// </summary>
        internal static bool Build(IReadOnlyList<Vector3> points, out Vector3[] vertices, out int[] triangles)
        {
            vertices = Array.Empty<Vector3>();
            triangles = Array.Empty<int>();
            int count = points.Count;
            if (count < 4) return false;

            double minX = double.MaxValue, minY = double.MaxValue, minZ = double.MaxValue;
            double maxX = double.MinValue, maxY = double.MinValue, maxZ = double.MinValue;
            int lowX = 0, highX = 0;
            for (int i = 0; i < count; i++)
            {
                var p = points[i];
                if (p.x < minX) { minX = p.x; lowX = i; }
                if (p.x > maxX) { maxX = p.x; highX = i; }
                if (p.y < minY) minY = p.y;
                if (p.y > maxY) maxY = p.y;
                if (p.z < minZ) minZ = p.z;
                if (p.z > maxZ) maxZ = p.z;
            }
            double size = Math.Max(maxX - minX, Math.Max(maxY - minY, maxZ - minZ));
            if (!(size > 0)) return false;
            double epsilon = size * RelativeEpsilon;

            // The first tetrahedron: the two points farthest apart of the extremes, the one farthest
            // from their line, the one farthest from their plane.
            int p0 = lowX, p1 = highX;
            double best = DistanceSq(points[p0], points[p1]);
            for (int i = 0; i < count; i++)
            {
                double d = DistanceSq(points[lowX], points[i]);
                if (d > best) { best = d; p0 = lowX; p1 = i; }
            }
            if (best <= epsilon * epsilon) return false;
            int p2 = -1;
            best = epsilon * epsilon;
            for (int i = 0; i < count; i++)
            {
                double d = LineDistanceSq(points[p0], points[p1], points[i]);
                if (d > best) { best = d; p2 = i; }
            }
            if (p2 < 0) return false;
            Plane(points[p0], points[p1], points[p2], out double nx, out double ny, out double nz, out double offset);
            int p3 = -1;
            best = epsilon;
            for (int i = 0; i < count; i++)
            {
                double d = Math.Abs(nx * points[i].x + ny * points[i].y + nz * points[i].z - offset);
                if (d > best) { best = d; p3 = i; }
            }
            if (p3 < 0) return false;
            if (nx * points[p3].x + ny * points[p3].y + nz * points[p3].z - offset > 0) { int t = p1; p1 = p2; p2 = t; }

            var faces = new List<Face>(64);
            var edges = new Dictionary<long, int>(256, PackedKeyComparer.Instance);
            AddFace(points, faces, edges, p0, p1, p2);
            AddFace(points, faces, edges, p0, p3, p1);
            AddFace(points, faces, edges, p1, p3, p2);
            AddFace(points, faces, edges, p2, p3, p0);
            for (int i = 0; i < count; i++)
            {
                if (i == p0 || i == p1 || i == p2 || i == p3) continue;
                Assign(points, faces, 0, faces.Count, i, epsilon);
            }

            var open = new OpenFaces(faces);
            open.Add(0);

            var visible = new List<int>();
            var horizon = new List<(int a, int b)>();
            var orphans = new List<int>();
            var stack = new Stack<int>();
            int pass = 0;
            // A point joins the hull at most once: the loop ends.
            for (int guard = 0; guard <= count; guard++)
            {
                int start = open.Take();
                if (start < 0) break;
                int eye = faces[start].farthest;
                var e = points[eye];

                // The faces the point sees, from the one it is farthest over, across shared edges.
                pass++;
                visible.Clear();
                horizon.Clear();
                stack.Push(start);
                faces[start].mark = pass;
                while (stack.Count > 0)
                {
                    int f = stack.Pop();
                    visible.Add(f);
                    var face = faces[f];
                    for (int k = 0; k < 3; k++)
                    {
                        int a = k == 0 ? face.a : k == 1 ? face.b : face.c;
                        int b = k == 0 ? face.b : k == 1 ? face.c : face.a;
                        if (!edges.TryGetValue(Key(b, a), out int n)) continue;
                        var next = faces[n];
                        if (next.mark == pass) continue;
                        if (next.nx * e.x + next.ny * e.y + next.nz * e.z - next.offset > epsilon)
                        {
                            next.mark = pass;
                            stack.Push(n);
                        }
                    }
                }
                foreach (int f in visible)
                {
                    var face = faces[f];
                    for (int k = 0; k < 3; k++)
                    {
                        int a = k == 0 ? face.a : k == 1 ? face.b : face.c;
                        int b = k == 0 ? face.b : k == 1 ? face.c : face.a;
                        if (!edges.TryGetValue(Key(b, a), out int n) || faces[n].mark != pass) horizon.Add((a, b));
                    }
                }
                orphans.Clear();
                foreach (int f in visible)
                {
                    var face = faces[f];
                    face.dead = true;
                    edges.Remove(Key(face.a, face.b));
                    edges.Remove(Key(face.b, face.c));
                    edges.Remove(Key(face.c, face.a));
                    if (face.outside != null)
                        foreach (int p in face.outside) if (p != eye) orphans.Add(p);
                    face.outside = null;
                }
                int first = faces.Count;
                foreach (var (a, b) in horizon) AddFace(points, faces, edges, a, b, eye);
                foreach (int p in orphans) Assign(points, faces, first, faces.Count, p, epsilon);
                open.Add(first);
            }

            var remap = new Dictionary<int, int>();
            var corners = new List<Vector3>();
            var indices = new List<int>();
            foreach (var face in faces)
            {
                if (face.dead) continue;
                indices.Add(Corner(points, remap, corners, face.a));
                indices.Add(Corner(points, remap, corners, face.b));
                indices.Add(Corner(points, remap, corners, face.c));
            }
            if (indices.Count < 12) return false;
            vertices = corners.ToArray();
            triangles = indices.ToArray();
            return true;
        }

        /// <summary>The volume inside closed triangles that face outwards.</summary>
        internal static double Volume(Vector3[] vertices, int[] triangles) =>
            vertices.Length == 0 ? 0 : MeshGeometry.SignedVolume(vertices, triangles, vertices[0]);

        /// <summary>
        /// The faces with points outside them as a heap: the one whose farthest point stands farthest first, at a tie the
        /// one made first. Points are given only to the faces of the round that makes them, so a face put in once they are
        /// given out keeps its place; one that died meanwhile is passed over when its turn comes.
        /// </summary>
        sealed class OpenFaces
        {
            readonly List<Face> faces;
            readonly List<int> heap = new List<int>();

            internal OpenFaces(List<Face> faces) => this.faces = faces;

            /// <summary>The faces from <paramref name="first"/> on, their points given out.</summary>
            internal void Add(int first)
            {
                for (int f = first; f < faces.Count; f++)
                    if (faces[f].farthestDistance > 0) Push(f);
            }

            /// <summary>The next face alive, taken out; -1 when there is none.</summary>
            internal int Take()
            {
                while (heap.Count > 0)
                {
                    int top = heap[0], last = heap.Count - 1;
                    heap[0] = heap[last];
                    heap.RemoveAt(last);
                    Sink();
                    if (!faces[top].dead) return top;
                }
                return -1;
            }

            bool Before(int a, int b)
            {
                double x = faces[a].farthestDistance, y = faces[b].farthestDistance;
                return x > y || !(x < y) && a < b;
            }

            void Push(int face)
            {
                heap.Add(face);
                for (int at = heap.Count - 1; at > 0;)
                {
                    int above = (at - 1) / 2;
                    if (!Before(heap[at], heap[above])) return;
                    (heap[at], heap[above]) = (heap[above], heap[at]);
                    at = above;
                }
            }

            void Sink()
            {
                for (int at = 0; ;)
                {
                    int next = 2 * at + 1;
                    if (next >= heap.Count) return;
                    if (next + 1 < heap.Count && Before(heap[next + 1], heap[next])) next++;
                    if (!Before(heap[next], heap[at])) return;
                    (heap[at], heap[next]) = (heap[next], heap[at]);
                    at = next;
                }
            }
        }

        static int Corner(IReadOnlyList<Vector3> points, Dictionary<int, int> remap, List<Vector3> corners, int point)
        {
            if (!remap.TryGetValue(point, out int index))
            {
                index = corners.Count;
                remap.Add(point, index);
                corners.Add(points[point]);
            }
            return index;
        }

        static long Key(int a, int b) => ((long)a << 32) | (uint)b;

        static void AddFace(IReadOnlyList<Vector3> points, List<Face> faces, Dictionary<long, int> edges, int a, int b, int c)
        {
            var face = new Face { a = a, b = b, c = c };
            Plane(points[a], points[b], points[c], out face.nx, out face.ny, out face.nz, out face.offset);
            int index = faces.Count;
            faces.Add(face);
            edges[Key(a, b)] = index;
            edges[Key(b, c)] = index;
            edges[Key(c, a)] = index;
        }

        // The point goes to the first face it is outside of: any such face will do.
        static void Assign(IReadOnlyList<Vector3> points, List<Face> faces, int from, int to, int point, double epsilon)
        {
            var p = points[point];
            for (int f = from; f < to; f++)
            {
                var face = faces[f];
                if (face.dead) continue;
                double d = face.nx * p.x + face.ny * p.y + face.nz * p.z - face.offset;
                if (d <= epsilon) continue;
                face.outside ??= new List<int>();
                face.outside.Add(point);
                if (d > face.farthestDistance) { face.farthestDistance = d; face.farthest = point; }
                return;
            }
        }

        static void Plane(Vector3 a, Vector3 b, Vector3 c, out double nx, out double ny, out double nz, out double offset)
        {
            double ux = (double)b.x - a.x, uy = (double)b.y - a.y, uz = (double)b.z - a.z;
            double vx = (double)c.x - a.x, vy = (double)c.y - a.y, vz = (double)c.z - a.z;
            nx = uy * vz - uz * vy;
            ny = uz * vx - ux * vz;
            nz = ux * vy - uy * vx;
            double length = Math.Sqrt(nx * nx + ny * ny + nz * nz);
            if (length > 0) { nx /= length; ny /= length; nz /= length; }
            offset = nx * a.x + ny * a.y + nz * a.z;
        }

        static double DistanceSq(Vector3 a, Vector3 b)
        {
            double x = (double)a.x - b.x, y = (double)a.y - b.y, z = (double)a.z - b.z;
            return x * x + y * y + z * z;
        }

        static double LineDistanceSq(Vector3 a, Vector3 b, Vector3 p)
        {
            double ux = (double)b.x - a.x, uy = (double)b.y - a.y, uz = (double)b.z - a.z;
            double vx = (double)p.x - a.x, vy = (double)p.y - a.y, vz = (double)p.z - a.z;
            double cx = uy * vz - uz * vy, cy = uz * vx - ux * vz, cz = ux * vy - uy * vx;
            double length = ux * ux + uy * uy + uz * uz;
            return length > 0 ? (cx * cx + cy * cy + cz * cz) / length : 0;
        }
    }
}
