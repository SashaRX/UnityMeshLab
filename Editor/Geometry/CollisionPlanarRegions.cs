using System;
using System.Collections.Generic;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>
    /// Rebuilds the flat areas of a collision mesh. A flat region is neighbouring faces whose
    /// normals stay within <see cref="Settings.angle"/> of its first face and whose corners stay
    /// within <see cref="Settings.planeTolerance"/> of its plane. Inside a region a vertex with no
    /// edge of the region's outline goes (collapsed onto a neighbour), and so does a vertex on a
    /// straight run of the outline whose faces all lie in flat regions, in every region alike, so
    /// no T-junction is left. Then the edges inside each region are flipped until the region is
    /// the constrained Delaunay triangulation of its remaining vertices (Lawson): the outline is
    /// the constraint, the smallest angle is the largest those vertices allow. Faces outside flat
    /// regions are not touched. Arrays in, arrays out: safe on a worker.
    /// </summary>
    internal static class CollisionPlanarRegions
    {
        internal struct Settings
        {
            /// <summary>Degrees between a face's normal and its region's.</summary>
            internal float angle;
            /// <summary>Model units: how far a corner may stand from its region's plane.</summary>
            internal float planeTolerance;
        }

        internal const float DefaultAngle = 1f;

        internal struct Stats
        {
            internal int regions, removedVertices, flips;
        }

        sealed class Work
        {
            internal Vector3[] positions;
            internal int[] tris;
            internal bool[] alive;
            internal int[] region;
            internal Vector3[] regionNormal;
            internal List<int>[] vertexFaces;
            internal int liveFaces;
            // Outline points taken out so far, by the outline edge (smaller vertex first) that now spans them.
            internal readonly Dictionary<(int, int), List<Vector3>> dropped = new Dictionary<(int, int), List<Vector3>>();
            // Edges (smaller vertex first) whose two faces turn by more than the angle: kept as outline.
            internal readonly HashSet<(int, int)> creases = new HashSet<(int, int)>();
        }

        /// <summary>Rebuilds the flat regions of the mesh; the positions are never moved.</summary>
        internal static void Rebuild(Vector3[] positions, int[] indices, Settings settings,
            out Vector3[] outPositions, out int[] outIndices, out Stats stats)
        {
            stats = default;
            var work = new Work { positions = positions, tris = (int[])indices.Clone(), alive = new bool[indices.Length / 3] };
            for (int f = 0; f < work.alive.Length; f++) work.alive[f] = true;
            work.liveFaces = work.alive.Length;
            FindRegions(work, settings, out stats.regions);
            BuildVertexFaces(work);
            stats.removedVertices = RemoveFlatVertices(work, settings.planeTolerance);
            stats.flips = FlipToDelaunay(work);
            Compact(work, out outPositions, out outIndices);
        }

        // ── Regions ──

        static void FindRegions(Work work, Settings settings, out int flatRegions)
        {
            int faceCount = work.alive.Length;
            work.region = new int[faceCount];
            for (int f = 0; f < faceCount; f++) work.region[f] = -1;
            var normals = new Vector3[faceCount];
            for (int f = 0; f < faceCount; f++) normals[f] = Normal(work.positions, work.tris, f);
            float cosine = Mathf.Cos(Mathf.Clamp(settings.angle, 0, 90) * Mathf.Deg2Rad);
            var neighbours = FaceNeighbours(work, normals, cosine);
            var regionNormals = new List<Vector3>();
            flatRegions = 0;
            for (int seed = 0; seed < faceCount; seed++)
            {
                if (work.region[seed] >= 0 || normals[seed] == Vector3.zero) continue;
                regionNormals.Add(normals[seed]);
                if (GrowRegion(work, seed, regionNormals.Count - 1, normals, neighbours, cosine, settings.planeTolerance) > 1) flatRegions++;
            }
            work.regionNormal = regionNormals.ToArray();
        }

        // Faces across an edge within the angle of each other; an edge turned further is a crease
        // that no region crosses and that the rebuild keeps as outline.
        static List<int>[] FaceNeighbours(Work work, Vector3[] normals, float cosine)
        {
            int faceCount = normals.Length;
            var neighbours = new List<int>[faceCount];
            for (int f = 0; f < faceCount; f++) neighbours[f] = new List<int>(3);
            foreach (var pair in CollisionSurfaceRegions.EdgeFaces(work.tris))
            {
                var list = pair.Value;
                if (list.Count != 2) continue;
                if (Vector3.Dot(normals[list[0]], normals[list[1]]) < cosine)
                {
                    work.creases.Add(pair.Key);
                    continue;
                }
                neighbours[list[0]].Add(list[1]);
                neighbours[list[1]].Add(list[0]);
            }
            return neighbours;
        }

        // Breadth first from the seed across edges that are no crease: faces turned within the
        // angle of the seed and lying on its plane. Returns the region's face count.
        static int GrowRegion(Work work, int seed, int id, Vector3[] normals, List<int>[] neighbours, float cosine, float tolerance)
        {
            var n = normals[seed];
            float offset = Vector3.Dot(n, work.positions[work.tris[seed * 3]]);
            work.region[seed] = id;
            int size = 1;
            var queue = new Queue<int>();
            queue.Enqueue(seed);
            while (queue.Count > 0)
            {
                foreach (int g in neighbours[queue.Dequeue()])
                {
                    if (work.region[g] >= 0 || Vector3.Dot(normals[g], n) < cosine || !OnPlane(work, g, n, offset, tolerance)) continue;
                    work.region[g] = id;
                    size++;
                    queue.Enqueue(g);
                }
            }
            return size;
        }

        static bool OnPlane(Work work, int f, Vector3 n, float offset, float tolerance)
        {
            for (int k = 0; k < 3; k++)
                if (Mathf.Abs(Vector3.Dot(n, work.positions[work.tris[f * 3 + k]]) - offset) > tolerance) return false;
            return true;
        }

        static Vector3 Normal(Vector3[] p, int[] t, int f)
        {
            var n = Vector3.Cross(p[t[f * 3 + 1]] - p[t[f * 3]], p[t[f * 3 + 2]] - p[t[f * 3]]);
            float length = n.magnitude;
            return length > 1e-30f ? n / length : Vector3.zero;
        }

        static void BuildVertexFaces(Work work)
        {
            work.vertexFaces = new List<int>[work.positions.Length];
            for (int v = 0; v < work.vertexFaces.Length; v++) work.vertexFaces[v] = new List<int>(6);
            for (int f = 0; f < work.alive.Length; f++)
                for (int k = 0; k < 3; k++) work.vertexFaces[work.tris[f * 3 + k]].Add(f);
        }

        // ── Vertex removal ──

        static int RemoveFlatVertices(Work work, float tolerance)
        {
            int removed = 0;
            bool changed = true;
            while (changed)
            {
                changed = false;
                for (int v = 0; v < work.positions.Length; v++)
                    if (TryRemove(work, v, tolerance)) { removed++; changed = true; }
            }
            return removed;
        }

        static bool TryRemove(Work work, int v, float tolerance)
        {
            var faces = work.vertexFaces[v];
            if (faces.Count == 0) return false;
            // Every face round the vertex lies in a flat region of more than one face.
            foreach (int f in faces)
                if (work.region[f] < 0) return false;
            var outline = OutlineNeighbours(work, v);
            if (outline == null) return false;
            if (outline.Count == 0) return CollapseInside(work, v);
            return outline.Count == 2 && TryRemoveOnOutline(work, v, outline[0], outline[1], tolerance);
        }

        // Inside one region: onto any neighbour that leaves every face turned the same way.
        static bool CollapseInside(Work work, int v)
        {
            foreach (int u in Neighbours(work, v))
                if (Collapse(work, v, u)) return true;
            return false;
        }

        static bool TryRemoveOnOutline(Work work, int v, int a, int b, float tolerance)
        {
            Vector3 pa = work.positions[a], pb = work.positions[b];
            if (!Straight(pa, work.positions[v], pb, tolerance)) return false;
            // The new edge stands for every outline point taken out along it so far, not only for v:
            // checked against all of them, the outline never drifts further than the tolerance.
            var spanned = Spanned(work, a, v, b);
            foreach (var point in spanned)
                if (SegmentDistance(pa, pb, point) > tolerance) return false;
            if (!Collapse(work, v, a) && !Collapse(work, v, b)) return false;
            work.dropped.Remove(Edge(a, v));
            work.dropped.Remove(Edge(v, b));
            work.dropped[Edge(a, b)] = spanned;
            // A crease through v stays a crease along the edge that now spans it.
            bool before = work.creases.Remove(Edge(a, v));
            bool after = work.creases.Remove(Edge(v, b));
            if (before || after) work.creases.Add(Edge(a, b));
            return true;
        }

        static (int, int) Edge(int a, int b) => a < b ? (a, b) : (b, a);

        static List<Vector3> Spanned(Work work, int a, int v, int b)
        {
            var points = new List<Vector3> { work.positions[v] };
            if (work.dropped.TryGetValue(Edge(a, v), out var before)) points.AddRange(before);
            if (work.dropped.TryGetValue(Edge(v, b), out var after)) points.AddRange(after);
            return points;
        }

        static float SegmentDistance(Vector3 a, Vector3 b, Vector3 p)
        {
            var ab = b - a;
            float lengthSq = ab.sqrMagnitude;
            float t = lengthSq > 0 ? Mathf.Clamp01(Vector3.Dot(p - a, ab) / lengthSq) : 0;
            return (p - (a + ab * t)).magnitude;
        }

        /// <summary>
        /// The far ends of the vertex's outline edges: an edge with one face, or with faces of two
        /// regions. Null when an edge has more than two faces (left alone).
        /// </summary>
        static List<int> OutlineNeighbours(Work work, int v)
        {
            var result = new List<int>(2);
            foreach (int u in Neighbours(work, v))
            {
                int count = EdgeFaceCount(work, v, u, out bool split);
                if (count > 2) return null;
                if (count == 1 || split) result.Add(u);
            }
            return result;
        }

        // Live faces on edge vu, and whether they lie in different regions.
        static int EdgeFaceCount(Work work, int v, int u, out bool split)
        {
            int count = 0, first = -1;
            split = false;
            foreach (int f in work.vertexFaces[v])
            {
                if (!HasVertex(work, f, u)) continue;
                count++;
                if (first < 0) first = work.region[f];
                else split |= work.region[f] != first;
            }
            split |= work.creases.Contains(Edge(v, u));
            return count;
        }

        static bool Straight(Vector3 a, Vector3 v, Vector3 b, float tolerance)
        {
            var ab = b - a;
            float length = ab.magnitude;
            if (length <= 0) return false;
            var dir = ab / length;
            float t = Vector3.Dot(v - a, dir);
            if (t <= 0 || t >= length) return false;
            return (v - (a + dir * t)).magnitude <= tolerance;
        }

        static SortedSet<int> Neighbours(Work work, int v)
        {
            var set = new SortedSet<int>();
            foreach (int f in work.vertexFaces[v])
                for (int k = 0; k < 3; k++)
                {
                    int w = work.tris[f * 3 + k];
                    if (w != v) set.Add(w);
                }
            return set;
        }

        static bool HasVertex(Work work, int f, int v) =>
            work.tris[f * 3] == v || work.tris[f * 3 + 1] == v || work.tris[f * 3 + 2] == v;

        /// <summary>Moves v onto u when the mesh stays manifold and no face turns over or loses its area.</summary>
        static bool Collapse(Work work, int v, int u)
        {
            var shared = new List<int>(2);
            var kept = new List<int>();
            foreach (int f in work.vertexFaces[v])
                if (HasVertex(work, f, u)) shared.Add(f); else kept.Add(f);
            if (!CanCollapse(work, v, u, shared, kept)) return false;
            ApplyCollapse(work, v, u, shared, kept);
            return true;
        }

        static bool CanCollapse(Work work, int v, int u, List<int> shared, List<int> kept)
        {
            if (shared.Count == 0 || work.liveFaces - shared.Count < 4) return false;
            if (!LinkCondition(work, v, u, shared) || ErasesAVertex(work, v, u, shared, kept)) return false;
            foreach (int f in kept)
                if (!StaysTurned(work, f, v, u)) return false;
            return true;
        }

        // A corner of the shared faces left with no face: the collapse would erase a piece of the
        // mesh (a lone face, say) rather than simplify it.
        static bool ErasesAVertex(Work work, int v, int u, List<int> shared, List<int> kept)
        {
            foreach (int f in shared)
                for (int k = 0; k < 3; k++)
                {
                    int w = work.tris[f * 3 + k];
                    if (w == v || (w == u && kept.Count > 0)) continue;
                    if (AllShared(work.vertexFaces[w], shared)) return true;
                }
            return false;
        }

        static bool AllShared(List<int> faces, List<int> shared)
        {
            foreach (int f in faces)
                if (!shared.Contains(f)) return false;
            return true;
        }

        static void ApplyCollapse(Work work, int v, int u, List<int> shared, List<int> kept)
        {
            foreach (int f in shared)
            {
                work.alive[f] = false;
                work.liveFaces--;
                for (int k = 0; k < 3; k++) work.vertexFaces[work.tris[f * 3 + k]].Remove(f);
            }
            foreach (int f in kept)
            {
                for (int k = 0; k < 3; k++)
                    if (work.tris[f * 3 + k] == v) work.tris[f * 3 + k] = u;
                work.vertexFaces[u].Add(f);
            }
            work.vertexFaces[v].Clear();
        }

        // The vertices next to both ends are exactly the far corners of the faces they share;
        // any other common neighbour would fold the surface into a non-manifold edge.
        static bool LinkCondition(Work work, int v, int u, List<int> shared)
        {
            var far = new HashSet<int>();
            foreach (int f in shared)
                for (int k = 0; k < 3; k++)
                {
                    int w = work.tris[f * 3 + k];
                    if (w != v && w != u) far.Add(w);
                }
            var nu = Neighbours(work, u);
            foreach (int w in Neighbours(work, v))
                if (w != u && nu.Contains(w) && !far.Contains(w)) return false;
            return true;
        }

        static bool StaysTurned(Work work, int f, int v, int u)
        {
            var n = work.regionNormal[work.region[f]];
            Vector3 a = work.positions[work.tris[f * 3]], b = work.positions[work.tris[f * 3 + 1]], c = work.positions[work.tris[f * 3 + 2]];
            double before = Area(a, b, c, n);
            if (work.tris[f * 3] == v) a = work.positions[u];
            else if (work.tris[f * 3 + 1] == v) b = work.positions[u];
            else c = work.positions[u];
            double after = Area(a, b, c, n);
            return before > 0 && after > 0 && !Thin(a, b, c);
        }

        // Signed area of the triangle projected on the plane with normal n (doubles).
        static double Area(Vector3 a, Vector3 b, Vector3 c, Vector3 n)
        {
            double abx = (double)b.x - a.x, aby = (double)b.y - a.y, abz = (double)b.z - a.z;
            double acx = (double)c.x - a.x, acy = (double)c.y - a.y, acz = (double)c.z - a.z;
            double x = aby * acz - abz * acy, y = abz * acx - abx * acz, z = abx * acy - aby * acx;
            return x * n.x + y * n.y + z * n.z;
        }

        // A face whose height is a millionth of its longest side has no usable area.
        static bool Thin(Vector3 a, Vector3 b, Vector3 c)
        {
            double cross = Vector3.Cross(b - a, c - a).magnitude;
            double longest = Math.Max((b - a).sqrMagnitude, Math.Max((c - b).sqrMagnitude, (a - c).sqrMagnitude));
            return cross <= 1e-6 * longest;
        }

        // ── Lawson flips ──

        static int FlipToDelaunay(Work work)
        {
            int flips = 0;
            // Each flip lowers the sum of the faces' circumcircle measure; the cap only guards
            // against rounding cycles.
            int cap = 64 * work.alive.Length + 64;
            bool changed = true;
            while (changed && flips < cap)
            {
                changed = false;
                var edges = InnerEdges(work);
                foreach (var edge in edges)
                {
                    if (flips >= cap) break;
                    if (TryFlip(work, edge.Key.Item1, edge.Key.Item2)) { flips++; changed = true; }
                }
            }
            return flips;
        }

        // Edges with two live faces of the same flat region, in a fixed order.
        static SortedDictionary<(int, int), bool> InnerEdges(Work work)
        {
            var edges = new SortedDictionary<(int, int), bool>();
            var seen = new Dictionary<(int, int), (int count, int region)>();
            for (int f = 0; f < work.alive.Length; f++)
            {
                if (!work.alive[f] || work.region[f] < 0) continue;
                for (int k = 0; k < 3; k++)
                    Count(edges, seen, work.tris[f * 3 + k], work.tris[f * 3 + (k + 1) % 3], work.region[f]);
            }
            return edges;
        }

        // The second face of an edge in the first face's region makes it inner; a third undoes it.
        static void Count(SortedDictionary<(int, int), bool> edges, Dictionary<(int, int), (int count, int region)> seen, int a, int b, int region)
        {
            var key = a < b ? (a, b) : (b, a);
            if (!seen.TryGetValue(key, out var entry))
            {
                seen[key] = (1, region);
                return;
            }
            seen[key] = (entry.count + 1, entry.region);
            if (entry.count == 1 && entry.region == region) edges[key] = true;
            else edges.Remove(key);
        }

        static bool TryFlip(Work work, int a, int b)
        {
            if (!FacesOnEdge(work, a, b, out int f, out int g)) return false;
            int c = Opposite(work, f, a, b), d = Opposite(work, g, a, b);
            if (c == d || Connected(work, c, d)) return false;
            var n = work.regionNormal[work.region[f]];
            Vector3 pa = work.positions[a], pb = work.positions[b], pc = work.positions[c], pd = work.positions[d];
            if (!InCircle(pa, pb, pc, pd, n)) return false;
            // f: a b c and g: b a d become a d c and b c d, wound as before.
            if (Area(pa, pd, pc, n) <= 0 || Area(pb, pc, pd, n) <= 0 || Thin(pa, pd, pc) || Thin(pb, pc, pd)) return false;
            Set(work, f, a, d, c);
            Set(work, g, b, c, d);
            work.vertexFaces[b].Remove(f);
            work.vertexFaces[d].Add(f);
            work.vertexFaces[a].Remove(g);
            work.vertexFaces[c].Add(g);
            return true;
        }

        /// <summary>The two faces of one region on edge ab, f running a → b and g running b → a.</summary>
        static bool FacesOnEdge(Work work, int a, int b, out int f, out int g)
        {
            f = -1;
            g = -1;
            foreach (int face in work.vertexFaces[a])
            {
                if (!HasVertex(work, face, b)) continue;
                if (f < 0) f = face;
                else if (g < 0) g = face;
                else return false;
            }
            if (f < 0 || g < 0 || work.region[f] != work.region[g] || work.creases.Contains(Edge(a, b))) return false;
            if (!Runs(work, f, a, b)) (f, g) = (g, f);
            return Runs(work, f, a, b) && Runs(work, g, b, a);
        }

        static bool Runs(Work work, int f, int from, int to)
        {
            for (int k = 0; k < 3; k++)
                if (work.tris[f * 3 + k] == from && work.tris[f * 3 + (k + 1) % 3] == to) return true;
            return false;
        }

        static int Opposite(Work work, int f, int a, int b)
        {
            for (int k = 0; k < 3; k++)
            {
                int w = work.tris[f * 3 + k];
                if (w != a && w != b) return w;
            }
            return -1;
        }

        static bool Connected(Work work, int c, int d)
        {
            foreach (int f in work.vertexFaces[c])
                if (HasVertex(work, f, d)) return true;
            return false;
        }

        static void Set(Work work, int f, int first, int second, int third)
        {
            work.tris[f * 3] = first; work.tris[f * 3 + 1] = second; work.tris[f * 3 + 2] = third;
        }

        /// <summary>
        /// Whether d lies strictly inside the circle through a, b, c (counter-clockwise about n),
        /// in the plane's own coordinates and doubles; a point on the circle does not flip.
        /// </summary>
        internal static bool InCircle(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 n)
        {
            var u = Vector3.Cross(n, Mathf.Abs(n.x) < .9f ? Vector3.right : Vector3.up).normalized;
            var w = Vector3.Cross(n, u);
            double ax = Dot(a - d, u), ay = Dot(a - d, w), bx = Dot(b - d, u), by = Dot(b - d, w), cx = Dot(c - d, u), cy = Dot(c - d, w);
            double det = (ax * ax + ay * ay) * (bx * cy - cx * by) - (bx * bx + by * by) * (ax * cy - cx * ay) + (cx * cx + cy * cy) * (ax * by - bx * ay);
            double scale = Math.Max(ax * ax + ay * ay, Math.Max(bx * bx + by * by, cx * cx + cy * cy));
            // Float positions: cocircular corners (a rectangle, an isosceles trapezoid) come out
            // within about 1e-7 of the circle; they must not flip back and forth.
            return det > 1e-6 * scale * scale;
        }

        static double Dot(Vector3 a, Vector3 b) => (double)a.x * b.x + (double)a.y * b.y + (double)a.z * b.z;

        /// <summary>
        /// Edges inside a flat region that are not locally Delaunay: a flip would raise the
        /// smallest angle. 0 for a mesh <see cref="Rebuild"/> made.
        /// </summary>
        internal static int NonDelaunayEdges(Vector3[] positions, int[] indices, Settings settings)
        {
            var work = new Work { positions = positions, tris = (int[])indices.Clone(), alive = new bool[indices.Length / 3] };
            for (int f = 0; f < work.alive.Length; f++) work.alive[f] = true;
            work.liveFaces = work.alive.Length;
            FindRegions(work, settings, out _);
            BuildVertexFaces(work);
            int count = 0;
            foreach (var edge in InnerEdges(work).Keys)
                if (WouldFlip(work, edge.Item1, edge.Item2)) count++;
            return count;
        }

        static bool WouldFlip(Work work, int a, int b)
        {
            if (!FacesOnEdge(work, a, b, out int f, out int g)) return false;
            int c = Opposite(work, f, a, b), d = Opposite(work, g, a, b);
            var n = work.regionNormal[work.region[f]];
            Vector3 pa = work.positions[a], pb = work.positions[b], pc = work.positions[c], pd = work.positions[d];
            return InCircle(pa, pb, pc, pd, n) && Area(pa, pd, pc, n) > 0 && Area(pb, pc, pd, n) > 0;
        }

        // ── Output ──

        static void Compact(Work work, out Vector3[] positions, out int[] indices)
        {
            var remap = new int[work.positions.Length];
            for (int v = 0; v < remap.Length; v++) remap[v] = -1;
            var points = new List<Vector3>();
            var tris = new List<int>(work.liveFaces * 3);
            for (int f = 0; f < work.alive.Length; f++)
            {
                if (!work.alive[f]) continue;
                for (int k = 0; k < 3; k++)
                {
                    int v = work.tris[f * 3 + k];
                    if (remap[v] < 0) { remap[v] = points.Count; points.Add(work.positions[v]); }
                    tris.Add(remap[v]);
                }
            }
            positions = points.ToArray();
            indices = tris.ToArray();
        }
    }
}
