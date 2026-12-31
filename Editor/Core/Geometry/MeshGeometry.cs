using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEngine;

namespace SashaRX.MeshLab
{
    /// <summary>
    /// The one home for the small geometry routines every projecting or baking tool
    /// needs — face normals, bit-exact position welding, evenly spread sample
    /// directions, 2D barycentrics, distances between boxes. Pure math, thread-safe, no
    /// UnityEngine.Object access except the owned-mesh channel completion helper,
    /// so the array routines run inside the bake workers. <see cref="TriangleBvh"/>
    /// (3D) and <see cref="TriangleBvh2D"/> (UV space) are the spatial queries; this
    /// class is what feeds them and reads their answers.
    /// </summary>
    internal static class MeshGeometry
    {
        /// <summary>Principal extents, largest first, and the axis of least thickness.
        /// Uses unique geometric positions so UV seams do not bias the fit.</summary>
        internal struct OrientedBounds
        {
            internal Vector3 origin, min, max;
            internal Vector3[] axes;
            internal Vector3 Size => max - min;
            internal Vector3 Point(Vector3 local) => origin + axes[0] * local.x + axes[1] * local.y + axes[2] * local.z;
        }

        internal static Vector3 PrincipalExtents(List<Vector3> points, out Vector3 normal)
        {
            var bounds = PrincipalBounds(points);
            var size = bounds.Size;
            int smallest = size.x <= size.y ? 0 : 1;
            if (size.z < size[smallest]) smallest = 2;
            normal = points.Count > 0 ? bounds.axes[smallest] : Vector3.zero;
            var extents = new[] { size.x, size.y, size.z };
            Array.Sort(extents);
            return new Vector3(extents[2], extents[1], extents[0]);
        }

        /// <summary>PCA frame with tight projected bounds. Axes retain their handedness.</summary>
        internal static OrientedBounds PrincipalBounds(List<Vector3> points)
        {
            int n = points.Count;
            if (n == 0) return new OrientedBounds { axes = new[] { Vector3.right, Vector3.up, Vector3.forward } };
            Vector3 mean = Vector3.zero;
            foreach (var p in points) mean += p;
            mean /= n;
            // Covariance (symmetric 3×3), then Jacobi rotations to diagonalize it.
            double xx = 0, yy = 0, zz = 0, xy = 0, xz = 0, yz = 0;
            foreach (var p in points) {
                double dx = p.x - mean.x, dy = p.y - mean.y, dz = p.z - mean.z;
                xx += dx * dx; yy += dy * dy; zz += dz * dz; xy += dx * dy; xz += dx * dz; yz += dy * dz;
            }
            var a = new double[3, 3] { { xx, xy, xz }, { xy, yy, yz }, { xz, yz, zz } };
            var v = new double[3, 3] { { 1, 0, 0 }, { 0, 1, 0 }, { 0, 0, 1 } };
            for (int sweep = 0; sweep < 32; ++sweep) {
                double off = a[0, 1] * a[0, 1] + a[0, 2] * a[0, 2] + a[1, 2] * a[1, 2];
                if (off < 1e-24) break;
                for (int p = 0; p < 2; ++p)
                    for (int q = p + 1; q < 3; ++q) {
                        if (Math.Abs(a[p, q]) < 1e-30) continue;
                        SymmetricEigen3.Rotate(a, v, p, q);
                    }
            }
            var bounds = new OrientedBounds { origin = mean, axes = new Vector3[3] };
            for (int axis = 0; axis < 3; ++axis)
            {
                var dir = new Vector3((float)v[0, axis], (float)v[1, axis], (float)v[2, axis]);
                bounds.axes[axis] = dir;
                float lo = float.MaxValue, hi = float.MinValue;
                foreach (var p in points)
                {
                    float d = Vector3.Dot(p - mean, dir);
                    lo = Mathf.Min(lo, d);
                    hi = Mathf.Max(hi, d);
                }
                bounds.min[axis] = lo;
                bounds.max[axis] = hi;
            }
            return bounds;
        }

        /// <summary>Triangle-surface proximity from vertex/face, edge/edge and
        /// edge/face intersection tests; independent of tessellation density.</summary>
        internal static bool TrianglesWithin(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 e, Vector3 f, float reachSq)
        {
            if ((a - TriangleBvh.ClosestPointOnTriangle(a, d, e, f, out _)).sqrMagnitude <= reachSq ||
                (b - TriangleBvh.ClosestPointOnTriangle(b, d, e, f, out _)).sqrMagnitude <= reachSq ||
                (c - TriangleBvh.ClosestPointOnTriangle(c, d, e, f, out _)).sqrMagnitude <= reachSq ||
                (d - TriangleBvh.ClosestPointOnTriangle(d, a, b, c, out _)).sqrMagnitude <= reachSq ||
                (e - TriangleBvh.ClosestPointOnTriangle(e, a, b, c, out _)).sqrMagnitude <= reachSq ||
                (f - TriangleBvh.ClosestPointOnTriangle(f, a, b, c, out _)).sqrMagnitude <= reachSq) return true;
            if (SegmentHitsTriangle(a, b, d, e, f) || SegmentHitsTriangle(b, c, d, e, f) || SegmentHitsTriangle(c, a, d, e, f) ||
                SegmentHitsTriangle(d, e, a, b, c) || SegmentHitsTriangle(e, f, a, b, c) || SegmentHitsTriangle(f, d, a, b, c)) return true;
            return SegmentDistanceSquared(a, b, d, e) <= reachSq || SegmentDistanceSquared(a, b, e, f) <= reachSq || SegmentDistanceSquared(a, b, f, d) <= reachSq ||
                SegmentDistanceSquared(b, c, d, e) <= reachSq || SegmentDistanceSquared(b, c, e, f) <= reachSq || SegmentDistanceSquared(b, c, f, d) <= reachSq ||
                SegmentDistanceSquared(c, a, d, e) <= reachSq || SegmentDistanceSquared(c, a, e, f) <= reachSq || SegmentDistanceSquared(c, a, f, d) <= reachSq;
        }

        static bool SegmentHitsTriangle(Vector3 a, Vector3 b, Vector3 p, Vector3 q, Vector3 r)
        {
            var direction = b - a;
            if (direction.sqrMagnitude == 0) return false;
            var frame = new TriangleBvh.RayFrame(direction);
            return TriangleBvh.Watertight(in frame, a, p, q, r, 1f, out _, out _);
        }

        internal static double Dot(Vector3 a, Vector3 b) => (double)a.x * b.x + (double)a.y * b.y + (double)a.z * b.z;

        /// <summary>The order of two positions by x, then y, then z: one order for the ends of an edge, whichever face names them.</summary>
        internal static int ComparePositions(Vector3 a, Vector3 b)
        {
            int order = a.x.CompareTo(b.x);
            if (order == 0) order = a.y.CompareTo(b.y);
            return order == 0 ? a.z.CompareTo(b.z) : order;
        }

        /// <summary>The cross product of two UV vectors: positive when <paramref name="b"/> turns counter-clockwise from <paramref name="a"/>.</summary>
        internal static double Cross(Vector2 a, Vector2 b) => (double)a.x * b.y - (double)a.y * b.x;

        /// <summary>
        /// Twice the signed area of a UV triangle, positive when it winds counter-clockwise. The coordinates are
        /// promoted before they are subtracted, so a triangle a few Float32 steps wide keeps its area and its sign.
        /// </summary>
        internal static double DoubledUvArea(Vector2 a, Vector2 b, Vector2 c)
            => ((double)b.x - a.x) * ((double)c.y - a.y) - ((double)b.y - a.y) * ((double)c.x - a.x);

        // Clamped segment/segment closest points; double intermediates avoid an
        // absolute parallelism threshold that would change with mesh scale.
        static double SegmentDistanceSquared(Vector3 p, Vector3 q, Vector3 r, Vector3 t)
        {
            var u = q - p; var v = t - r; var w = p - r;
            double a = Dot(u, u), b = Dot(u, v), c = Dot(v, v), d = Dot(u, w), e = Dot(v, w);
            double s, k;
            if (a == 0) { s = 0; k = c > 0 ? Math.Clamp(e / c, 0, 1) : 0; }
            else if (c == 0) { k = 0; s = Math.Clamp(-d / a, 0, 1); }
            else
            {
                double denominator = a * c - b * b;
                s = denominator > 0 ? Math.Clamp((b * e - c * d) / denominator, 0, 1) : 0;
                k = (b * s + e) / c;
                if (k < 0) { k = 0; s = Math.Clamp(-d / a, 0, 1); }
                else if (k > 1) { k = 1; s = Math.Clamp((b - d) / a, 0, 1); }
            }
            double x = w.x + u.x * s - v.x * k, y = w.y + u.y * s - v.y * k, z = w.z + u.z * s - v.z * k;
            return x * x + y * y + z * z;
        }

        // Unity's Vector3.Normalize applies an absolute 1e-5 length cutoff. Area
        // vectors of valid millimetre-scale triangles are much smaller than that.
        // Callers decide degeneracy before normalizing; preserve every nonzero direction.
        internal static Vector3 UnitDirection(Vector3 vector)
        {
            float length = vector.magnitude;
            return length > 0f ? vector / length : Vector3.zero;
        }

        internal static float CornerAngle(Vector3 u, Vector3 v)
        {
            var a = UnitDirection(u); var b = UnitDirection(v);
            if (a == Vector3.zero || b == Vector3.zero) return 0f;
            return Mathf.Acos(Mathf.Clamp(Vector3.Dot(a, b), -1f, 1f));
        }

        /// <summary>Unit face normals from the winding (Unity front = Cross(b − a, c − a)); zero for degenerate faces.</summary>
        public static Vector3[] FaceNormals(Vector3[] positions, int[] indices)
        {
            var normals = new Vector3[indices.Length / 3];
            for (int f = 0; f < normals.Length; ++f) {
                int a = indices[f * 3], b = indices[f * 3 + 1], c = indices[f * 3 + 2];
                Vector3 n = Vector3.Cross(positions[b] - positions[a], positions[c] - positions[a]);
                float length = n.magnitude;
                normals[f] = length > 1e-30f ? n / length : Vector3.zero;
            }
            return normals;
        }

        /// <summary>Area-weighted smooth normals, welded across identical positions.
        /// A cancelling fan uses its largest face; unused/degenerate vertices use up.</summary>
        internal static Vector3[] AveragedNormals(Vector3[] positions, int[] indices, CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            var slots = WeldPositions(positions, out int count);
            var sums = new Vector3[count]; var largest = new Vector3[count];
            for (int f = 0; f < indices.Length; f += 3) {
                if ((f & 4095) == 0) token.ThrowIfCancellationRequested();
                int a = indices[f], b = indices[f + 1], c = indices[f + 2];
                var face = Vector3.Cross(positions[b] - positions[a], positions[c] - positions[a]);
                for (int k = 0; k < 3; ++k) {
                    int slot = slots[indices[f + k]];
                    sums[slot] += face;
                    if (face.sqrMagnitude > largest[slot].sqrMagnitude) largest[slot] = face;
                }
            }
            var result = new Vector3[positions.Length];
            for (int i = 0; i < result.Length; ++i) {
                if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
                int slot = slots[i];
                var n = UnitDirection(sums[slot]);
                if (!UsableNormal(n)) n = UnitDirection(largest[slot]);
                result[i] = UsableNormal(n) ? n : Vector3.up;
            }
            return result;
        }

        internal static bool UsableNormal(Vector3 normal) =>
            !float.IsNaN(normal.x) && !float.IsNaN(normal.y) && !float.IsNaN(normal.z) &&
            !float.IsInfinity(normal.x) && !float.IsInfinity(normal.y) && !float.IsInfinity(normal.z) && normal.sqrMagnitude > 1e-12f;

        /// <summary>Preserve supplied normals, repairing only missing/invalid entries.</summary>
        internal static Vector3[] NormalsOrFallback(Vector3[] positions, int[] indices, Vector3[] normals, CancellationToken token = default)
        {
            if (normals == null || normals.Length != positions.Length) return AveragedNormals(positions, indices, token);
            bool valid = true;
            foreach (var n in normals) if (!UsableNormal(n)) { valid = false; break; }
            if (valid) return normals;
            var result = (Vector3[])normals.Clone(); var fallback = AveragedNormals(positions, indices, token);
            for (int i = 0; i < result.Length; ++i) if (!UsableNormal(result[i])) result[i] = fallback[i];
            return result;
        }

        /// <summary>Temporary planar UV0 from normalized local X/Y; flat axes map to 0.5.</summary>
        internal static Vector2[] NormalizedXYUv(Vector3[] positions, CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            var uv = new Vector2[positions.Length];
            if (positions.Length == 0) return uv;
            Vector3 mn = positions[0], mx = positions[0];
            for (int i = 0; i < positions.Length; ++i) {
                if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
                mn = Vector3.Min(mn, positions[i]); mx = Vector3.Max(mx, positions[i]);
            }
            double width = (double)mx.x - mn.x, height = (double)mx.y - mn.y;
            for (int i = 0; i < uv.Length; ++i) {
                if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
                uv[i] = new Vector2(width > 0 ? (float)(((double)positions[i].x - mn.x) / width) : .5f,
                    height > 0 ? (float)(((double)positions[i].y - mn.y) / height) : .5f);
            }
            return uv;
        }

        /// <summary>Complete an owned triangle mesh without replacing authored channels.</summary>
        internal static void EnsureMeshChannels(Mesh mesh)
        {
            var p = mesh.vertices;
            if (p.Length == 0) return;
            var n = mesh.normals;
            var repaired = NormalsOrFallback(p, mesh.triangles, n);
            if (!ReferenceEquals(n, repaired)) mesh.normals = repaired;
            if (mesh.uv.Length != p.Length) {
                MeshUvState.SetGeneratedUv(mesh, NormalizedXYUv(p));
            }
        }

        /// <summary>
        /// Welds vertices by exact position: slot[i] is the index of vertex i's
        /// position among the distinct ones (0..count−1). Exact, not tolerance-based,
        /// because every producer in this package (xatlas, the simplifier, the capture)
        /// copies coordinates verbatim when it splits a vertex. The two zeros are one
        /// coordinate: the mirrored half of a mesh holds -0 on its seam.
        /// </summary>
        public static int[] WeldPositions(Vector3[] positions, out int count)
        {
            if (positions.Length >= NativeWeldVertices && NativeWeldAllowed && !HoldsNaN(positions))
            {
                var weld = WeldPositionsNative(positions, out count);
                if (weld != null) return weld;
            }
            return WeldPositionsManaged(positions, out count);
        }

        // meshoptimizer's position remap (in the xatlas-unity plugin) on a large mesh: it compares coordinates as floats,
        // so NaN meets nothing, where the managed weld goes by bits and joins equal ones. Without a NaN the two are one
        // test and give the same slots; a mesh with one stays with the managed weld.
        const int NativeWeldVertices = 4096;
        static int nativeWeld;   // 0 untried, 1 loaded, -1 missing

        // Tests: the managed weld alone, to compare with the plugin's.
        internal static bool NativeWeldAllowed { get; set; } = true;

        // Tests: whether the plugin's remap has answered (not the managed weld standing in for a missing entry point).
        internal static bool NativeWeldRan => Volatile.Read(ref nativeWeld) > 0;

        static bool HoldsNaN(Vector3[] positions)
        {
            foreach (var p in positions)
                if (float.IsNaN(p.x) || float.IsNaN(p.y) || float.IsNaN(p.z)) return true;
            return false;
        }

        // A coordinate as the weld compares it: its bits, those of -0 taken as those of +0.
        static int WeldKey(float value)
        {
            int bits = BitConverter.SingleToInt32Bits(value);
            return bits == int.MinValue ? 0 : bits;
        }

        static int[] WeldPositionsNative(Vector3[] positions, out int count)
        {
            count = 0;
            if (Volatile.Read(ref nativeWeld) < 0) return null;
            var first = new uint[positions.Length];
            try
            {
                if (meshoptPositionRemap(positions, (uint)positions.Length, first) != 0) return null;
            }
            catch (Exception e) when (e is DllNotFoundException || e is EntryPointNotFoundException || e is BadImageFormatException)
            {
                Volatile.Write(ref nativeWeld, -1);
                return null;
            }
            Volatile.Write(ref nativeWeld, 1);
            // first[i]: the first vertex at i's position (i itself when new), so slots number the positions in the order
            // they first appear, as the managed weld does.
            var slots = new int[positions.Length];
            for (int i = 0; i < positions.Length; ++i)
                slots[i] = first[i] == (uint)i ? count++ : slots[first[i]];
            return slots;
        }

        // The plugin's own export (Native~/xatlas-unity-bridge.cpp): meshopt_* itself is not exported on Windows. A plugin
        // built before it has no such entry point, and the weld stays managed.
        [System.Runtime.InteropServices.DllImport("xatlas-unity")]
        static extern int meshoptPositionRemap(Vector3[] positions, uint vertexCount, uint[] destination);

        internal static int[] WeldPositionsManaged(Vector3[] positions, out int count)
        {
            var slots = new int[positions.Length];
            var map = new Dictionary<(int, int, int), int>(positions.Length);
            for (int i = 0; i < positions.Length; ++i) {
                var p = positions[i];
                var key = (WeldKey(p.x), WeldKey(p.y), WeldKey(p.z));
                if (!map.TryGetValue(key, out int slot)) { slot = map.Count; map[key] = slot; }
                slots[i] = slot;
            }
            count = map.Count;
            return slots;
        }

        /// <summary>
        /// Whether the faces enclose a volume: every edge, by position, borders exactly two
        /// faces. Faces with a repeated position or an index out of range are left out; no
        /// faces enclose nothing.
        /// </summary>
        internal static bool IsClosed(Vector3[] positions, int[] indices)
        {
            var slots = WeldPositions(positions, out _);
            var faces = new Dictionary<long, int>(PackedKeyComparer.Instance);
            for (int t = 0; t + 2 < indices.Length; t += 3)
            {
                int i0 = indices[t], i1 = indices[t + 1], i2 = indices[t + 2];
                if ((uint)i0 >= (uint)slots.Length || (uint)i1 >= (uint)slots.Length || (uint)i2 >= (uint)slots.Length) continue;
                int a = slots[i0], b = slots[i1], c = slots[i2];
                if (a == b || b == c || a == c) continue;
                CountEdge(faces, a, b); CountEdge(faces, b, c); CountEdge(faces, c, a);
            }
            return faces.Count > 0 && faces.Values.All(n => n == 2);
        }

        static void CountEdge(Dictionary<long, int> faces, int a, int b)
        {
            long key = a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;
            faces.TryGetValue(key, out int n);
            faces[key] = n + 1;
        }

        /// <summary>
        /// The vertices each vertex shares an edge with, lowest first, so that a sum over them comes out the same in every
        /// run. With <paramref name="taking"/> only edges between vertices it marks count; a vertex without any has an empty array.
        /// </summary>
        internal static int[][] VertexNeighbours(int vertexCount, int[] indices, bool[] taking, CancellationToken token)
        {
            var sets = new HashSet<int>[vertexCount];
            for (int t = 0; t + 2 < indices.Length; t += 3)
            {
                if ((t & 1023) == 0) token.ThrowIfCancellationRequested();
                int a = indices[t], b = indices[t + 1], c = indices[t + 2];
                AddNeighbours(sets, a, b, taking); AddNeighbours(sets, b, c, taking); AddNeighbours(sets, c, a, taking);
            }
            var neighbours = new int[vertexCount][];
            for (int v = 0; v < vertexCount; v++)
            {
                if ((v & 1023) == 0) token.ThrowIfCancellationRequested();
                var set = sets[v];
                if (set == null) { neighbours[v] = Array.Empty<int>(); continue; }
                neighbours[v] = new int[set.Count];
                set.CopyTo(neighbours[v]);
                Array.Sort(neighbours[v]);
            }
            return neighbours;
        }

        static void AddNeighbours(HashSet<int>[] sets, int a, int b, bool[] taking)
        {
            if (a == b || taking != null && !(taking[a] && taking[b])) return;
            (sets[a] ??= new HashSet<int>()).Add(b);
            (sets[b] ??= new HashSet<int>()).Add(a);
        }

        /// <summary>Transform an owned collision mesh, preserving outward winding under reflection and each submesh's topology.</summary>
        internal static void TransformCollisionMesh(Mesh mesh, Matrix4x4 matrix)
        {
            var vertices = mesh.vertices;
            for (int i = 0; i < vertices.Length; ++i) vertices[i] = matrix.MultiplyPoint3x4(vertices[i]);
            mesh.vertices = vertices;
            if (matrix.determinant < 0)
                for (int s = 0; s < mesh.subMeshCount; ++s)
                {
                    var topology = mesh.GetTopology(s);
                    if (!MeshFaces.Is(topology)) continue;
                    // The corners after the first in reverse: a b c → a c b, a b c d → a d c b.
                    int corners = topology == MeshTopology.Quads ? 4 : 3;
                    var indices = mesh.GetIndices(s);
                    for (int i = 0; i + corners <= indices.Length; i += corners)
                        Array.Reverse(indices, i + 1, corners - 1);
                    mesh.SetIndices(indices, topology, s);
                }
            mesh.RecalculateBounds();
        }

        /// <summary>
        /// count unit directions evenly spread over the sphere (Fibonacci / golden
        /// spiral), deterministic. Hemisphere sampling filters by dot(dir, normal).
        /// </summary>
        public static Vector3[] SphereDirections(int count)
        {
            var directions = new Vector3[count];
            float golden = Mathf.PI * (3f - Mathf.Sqrt(5f));
            for (int i = 0; i < count; ++i) {
                float y = 1f - 2f * (i + 0.5f) / count;
                float r = Mathf.Sqrt(Mathf.Max(0f, 1f - y * y));
                float a = golden * i;
                directions[i] = new Vector3(Mathf.Cos(a) * r, y, Mathf.Sin(a) * r);
            }
            return directions;
        }

        /// <summary>
        /// Barycentric weights (u, v, w) of p in the 2D triangle abc, either winding, in
        /// double so a sliver's determinant neither underflows nor needs a scale cutoff;
        /// false when the triangle is degenerate or the weights are not finite.
        /// </summary>
        public static bool Barycentric(Vector2 p, Vector2 a, Vector2 b, Vector2 c, out Vector3 weights)
        {
            double bx = (double)b.x - a.x, by = (double)b.y - a.y, cx = (double)c.x - a.x, cy = (double)c.y - a.y;
            double px = (double)p.x - a.x, py = (double)p.y - a.y, det = bx * cy - by * cx;
            weights = default;
            if (det == 0 || double.IsNaN(det) || double.IsInfinity(det)) return false;
            double v = (px * cy - py * cx) / det, w = (bx * py - by * px) / det;
            weights = new Vector3((float)(1 - v - w), (float)v, (float)w);
            return !float.IsNaN(weights.x) && !float.IsNaN(weights.y) && !float.IsNaN(weights.z) &&
                !float.IsInfinity(weights.x) && !float.IsInfinity(weights.y) && !float.IsInfinity(weights.z);
        }

        /// <summary>True when the 3D triangle abc has a nonzero, finite area. Double intermediates: no float underflow and no absolute scale cutoff.</summary>
        public static bool HasArea(Vector3 a, Vector3 b, Vector3 c)
        {
            double area = SquaredArea(a, b, c);
            return area > 0 && !double.IsInfinity(area);
        }

        /// <summary>
        /// Whether each half of a quad a b c d (a b c, and a c d) has a say in what the two take together: one without
        /// area, or with under a fiftieth of the other's, has none. A corner on the diagonal leaves such a half: its
        /// normal is the rounding's, and no cut along the diagonal is worth its light.
        /// </summary>
        internal static (bool first, bool second) HalvesWithSay(Vector3 a, Vector3 b, Vector3 c, Vector3 d)
        {
            const double share = .02 * .02; // of the squared area
            double first = SquaredArea(a, b, c), second = SquaredArea(a, c, d);
            return (first > 0 && first >= share * second, second > 0 && second >= share * first);
        }

        /// <summary>The square of twice the area of the 3D triangle abc, in doubles.</summary>
        static double SquaredArea(Vector3 a, Vector3 b, Vector3 c)
        {
            double abx = (double)b.x - a.x, aby = (double)b.y - a.y, abz = (double)b.z - a.z;
            double acx = (double)c.x - a.x, acy = (double)c.y - a.y, acz = (double)c.z - a.z;
            double x = aby * acz - abz * acy, y = abz * acx - abx * acz, z = abx * acy - aby * acx;
            return x * x + y * y + z * z;
        }

        /// <summary>
        /// The volume inside closed triangles, positive where they face outwards. Any origin gives the volume; one on the
        /// mesh keeps the precision of a mesh far from zero.
        /// </summary>
        internal static double SignedVolume(Vector3[] positions, int[] indices, Vector3 origin)
        {
            double volume = 0;
            for (int i = 0; i + 2 < indices.Length; i += 3) volume += SixFaceVolumes(positions, indices, i, origin);
            return volume / 6;
        }

        /// <summary>What the face whose corners start at <paramref name="corner"/> adds to the volume: the tetrahedron it makes with the origin.</summary>
        internal static double FaceVolume(Vector3[] positions, int[] indices, int corner, Vector3 origin) =>
            SixFaceVolumes(positions, indices, corner, origin) / 6;

        static double SixFaceVolumes(Vector3[] positions, int[] indices, int corner, Vector3 origin)
        {
            var a = positions[indices[corner]] - origin;
            var b = positions[indices[corner + 1]] - origin;
            var c = positions[indices[corner + 2]] - origin;
            return a.x * ((double)b.y * c.z - (double)b.z * c.y) +
                a.y * ((double)b.z * c.x - (double)b.x * c.z) +
                a.z * ((double)b.x * c.y - (double)b.y * c.x);
        }

        /// <summary>
        /// How many vertices a face uses. A vertex outside every face (Unity imports an FBX
        /// control point outside every polygon as one) has no surface to carry a UV.
        /// </summary>
        internal static int FaceVertexCount(int[] indices, int vertexCount) =>
            FaceVertexCoverage(indices, vertexCount, null).total;

        /// <summary>The vertices a face uses, and how many of them have a source (<paramref name="sources"/>[v] &gt;= 0).</summary>
        internal static (int total, int transferred) FaceVertexCoverage(int[] indices, int vertexCount, int[] sources)
        {
            var used = new bool[vertexCount];
            int total = 0, transferred = 0;
            foreach (int i in indices)
            {
                if (i < 0 || i >= vertexCount || used[i]) continue;
                used[i] = true; ++total;
                if (sources != null && i < sources.Length && sources[i] >= 0) ++transferred;
            }
            return (total, transferred);
        }

        /// <summary>The corners of the axis-aligned box of the vertices a face uses; of all vertices when there are no faces.</summary>
        internal static (Vector3 min, Vector3 max) FaceBounds(Vector3[] positions, int[] indices)
        {
            Vector3 min = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue), max = -min;
            if (indices.Length == 0)
                foreach (var p in positions) { min = Vector3.Min(min, p); max = Vector3.Max(max, p); }
            foreach (int i in indices) { min = Vector3.Min(min, positions[i]); max = Vector3.Max(max, positions[i]); }
            return (min, max);
        }

        /// <summary>Some triangles of a mesh, given by their corners, on vertices of their own: the ones they use, in the order of first use.</summary>
        internal static void Submesh(Vector3[] positions, List<int> corners, out Vector3[] own, out int[] indices)
        {
            var slots = new Dictionary<int, int>();
            var kept = new List<Vector3>();
            indices = new int[corners.Count];
            for (int i = 0; i < corners.Count; i++)
            {
                if (!slots.TryGetValue(corners[i], out int slot))
                {
                    slot = kept.Count;
                    slots.Add(corners[i], slot);
                    kept.Add(positions[corners[i]]);
                }
                indices[i] = slot;
            }
            own = kept.ToArray();
        }

        /// <summary>The axis-aligned box that encloses <paramref name="bounds"/> after <paramref name="matrix"/> (all eight corners carried through).</summary>
        public static Bounds TransformBounds(Bounds bounds, Matrix4x4 matrix)
        {
            Vector3 c = bounds.center, e = bounds.extents;
            var mn = new Vector3(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
            var mx = new Vector3(float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity);
            for (int ix = -1; ix <= 1; ix += 2)
                for (int iy = -1; iy <= 1; iy += 2)
                    for (int iz = -1; iz <= 1; iz += 2)
                    {
                        Vector3 w = matrix.MultiplyPoint3x4(c + Vector3.Scale(e, new Vector3(ix, iy, iz)));
                        mn = Vector3.Min(mn, w); mx = Vector3.Max(mx, w);
                    }
            return new Bounds((mn + mx) * 0.5f, mx - mn);
        }

        /// <summary>Distance between two boxes; 0 when they touch or overlap.</summary>
        public static float BoundsDistance(Bounds a, Bounds b)
        {
            float dx = Mathf.Max(0f, Mathf.Max(a.min.x - b.max.x, b.min.x - a.max.x));
            float dy = Mathf.Max(0f, Mathf.Max(a.min.y - b.max.y, b.min.y - a.max.y));
            float dz = Mathf.Max(0f, Mathf.Max(a.min.z - b.max.z, b.min.z - a.max.z));
            return Mathf.Sqrt(dx * dx + dy * dy + dz * dz);
        }
    }
}
