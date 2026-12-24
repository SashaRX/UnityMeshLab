// MeshDefects.cs — the mesh defects Cleanup's check table reports beside its own rows:
// values that are not numbers, normals and tangents that are not unit length, edges that
// do not join exactly two faces, faces wound against their neighbours, faces with area that
// have none in a UV channel, bone weights that do not add up, and a placement or a size
// that points to an import error. Every helper reads plain arrays (no Unity object), so a
// test or a worker can run it; edges are compared by vertex position, so a UV or normal seam
// is no edge of its own.

using System;
using System.Collections.Generic;
using UnityEngine;
using static SashaRX.UnityMeshLab.FiniteValues;

namespace SashaRX.UnityMeshLab
{
    internal static class MeshDefects
    {
        /// <summary>How far a normal's or a tangent's length may be from one (import rounding).</summary>
        internal const float UnitTolerance = 1e-3f;

        /// <summary>A face's doubled area in a UV channel at most this is none (a 16k texel is about 4e-9).</summary>
        internal const double ZeroUvArea = 1e-12;

        /// <summary>How far a vertex's bone weights may add up away from one.</summary>
        internal const float WeightTolerance = 1e-3f;

        /// <summary>The influences per vertex Unity's default skin quality takes; more are dropped.</summary>
        internal const int MaxInfluences = 4;

        /// <summary>A model larger than this (metres, its longest side) is most likely imported in the wrong units.</summary>
        internal const float LargestSize = 1000f;

        /// <summary>A model smaller than this (metres, its longest side) is most likely imported in the wrong units.</summary>
        internal const float SmallestSize = 0.001f;

        // ── Values ──


        /// <summary>
        /// Marks in <paramref name="bad"/> the vertices whose value in one stream is NaN or
        /// infinite; true when the stream has any.
        /// </summary>
        internal static bool MarkNonFinite<T>(IReadOnlyList<T> values, Func<T, bool> finite, bool[] bad)
        {
            if (values == null) return false;
            bool any = false;
            for (int i = 0; i < values.Count && i < bad.Length; ++i)
                if (!finite(values[i])) { bad[i] = true; any = true; }
            return any;
        }

        /// <summary>
        /// The vertices with a value in any stream that is NaN or infinite, and the names of the streams that have one, for
        /// every check of a mesh: a stream added here is found and shown alike by all of them. A stream the mesh does not
        /// have is null; <paramref name="uv"/> gives the values of a UV channel (0 to 7) and may give the same list anew
        /// for each.
        /// </summary>
        internal static (bool[] bad, List<string> streams) NonFiniteVertices(Vector3[] positions, Vector3[] normals, Vector4[] tangents,
            Func<int, IReadOnlyList<Vector4>> uv)
        {
            var bad = new bool[positions.Length];
            var streams = new List<string>();
            if (MarkNonFinite(positions, Finite, bad)) streams.Add("positions");
            if (MarkNonFinite(normals, Finite, bad)) streams.Add("normals");
            if (MarkNonFinite(tangents, Finite, bad)) streams.Add("tangents");
            for (int channel = 0; channel < 8; ++channel)
                if (MarkNonFinite(uv(channel), Finite, bad)) streams.Add("UV" + channel);
            return (bad, streams);
        }

        // ── Normals and tangents ──

        /// <summary>Whether a normal (or a tangent's direction) is zero, not a number or infinite: it has no direction.</summary>
        internal static bool NoDirection(Vector3 v) => !Finite(v) || v.sqrMagnitude < 1e-12f;

        /// <summary>Whether a direction that has one is longer or shorter than one.</summary>
        internal static bool NotUnit(Vector3 v) => !NoDirection(v) && Mathf.Abs(v.magnitude - 1f) > UnitTolerance;

        /// <summary>Whether a tangent's sign (w) is something other than +1 or −1.</summary>
        internal static bool BadSign(float w) => !Finite(w) || Mathf.Abs(Mathf.Abs(w) - 1f) > UnitTolerance;

        /// <summary>What <see cref="NormalFindings"/> found on one mesh.</summary>
        internal struct NormalReport
        {
            /// <summary>Vertices whose normal has no direction.</summary>
            public int zeroNormals;
            /// <summary>Vertices whose normal has a direction but not unit length.</summary>
            public int unnormalized;
            /// <summary>Vertices whose tangent has no direction (left as they are: the normal map decides it).</summary>
            public int zeroTangents;
            /// <summary>Vertices whose tangent is not unit length or whose sign is not ±1.</summary>
            public int badTangents;
            /// <summary>Normals without direction that a face with area gives one, and every other fixable vertex.</summary>
            public int fixable;
            public bool[] vertices;

            public int Count => vertices == null ? 0 : CountTrue(vertices);
        }

        /// <summary>
        /// The normals and tangents that are not unit length, by vertex. A normal without
        /// direction is fixable when a face with area uses its vertex; a tangent without
        /// direction is reported and left.
        /// </summary>
        internal static NormalReport NormalFindings(Vector3[] positions, int[] triangles, Vector3[] normals, Vector4[] tangents)
        {
            int n = positions.Length;
            var report = new NormalReport { vertices = new bool[n] };
            bool hasNormals = normals != null && normals.Length == n;
            bool hasTangents = tangents != null && tangents.Length == n;
            Vector3[] faceNormals = null;
            for (int i = 0; i < n; ++i)
            {
                bool fixable = false;
                if (hasNormals)
                {
                    var v = normals[i];
                    if (NoDirection(v))
                    {
                        report.zeroNormals++;
                        report.vertices[i] = true;
                        faceNormals ??= NormalsOfFaces(positions, triangles);
                        fixable |= !NoDirection(faceNormals[i]);
                    }
                    else if (NotUnit(v)) { report.unnormalized++; report.vertices[i] = true; fixable = true; }
                }
                if (hasTangents)
                {
                    var t = tangents[i];
                    var d = new Vector3(t.x, t.y, t.z);
                    if (NoDirection(d)) { report.zeroTangents++; report.vertices[i] = true; }
                    else if (NotUnit(d) || BadSign(t.w)) { report.badTangents++; report.vertices[i] = true; fixable = true; }
                }
                if (fixable) report.fixable++;
            }
            return report;
        }

        /// <summary>
        /// Fixes what <see cref="NormalFindings"/> calls fixable, in place: a normal is scaled to
        /// unit length, a normal without direction takes the area-weighted normal of its faces,
        /// a tangent's direction is scaled to unit length and its sign set to ±1. Returns the
        /// vertices changed.
        /// </summary>
        internal static int FixNormals(Vector3[] positions, int[] triangles, Vector3[] normals, Vector4[] tangents)
        {
            int n = positions.Length;
            int changed = 0;
            bool hasNormals = normals != null && normals.Length == n;
            bool hasTangents = tangents != null && tangents.Length == n;
            Vector3[] faceNormals = null;
            for (int i = 0; i < n; ++i)
            {
                bool touched = false;
                if (hasNormals)
                {
                    var v = normals[i];
                    if (NoDirection(v))
                    {
                        faceNormals ??= NormalsOfFaces(positions, triangles);
                        if (!NoDirection(faceNormals[i])) { normals[i] = faceNormals[i]; touched = true; }
                    }
                    else if (NotUnit(v)) { normals[i] = Unit(v); touched = true; }
                }
                if (hasTangents)
                {
                    var t = tangents[i];
                    var d = new Vector3(t.x, t.y, t.z);
                    if (!NoDirection(d) && (NotUnit(d) || BadSign(t.w)))
                    {
                        d = Unit(d);
                        float w = Finite(t.w) && t.w < 0f ? -1f : 1f;
                        tangents[i] = new Vector4(d.x, d.y, d.z, w);
                        touched = true;
                    }
                }
                if (touched) changed++;
            }
            return changed;
        }

        // A direction scaled to unit length in double: Unity's normalized returns zero under a
        // length of 1e-5, which a small face's normal (2 mm sides: 4e-6) is.
        internal static Vector3 Unit(Vector3 v) => Unit(v.x, v.y, v.z, Length(v.x, v.y, v.z));

        static Vector3 Unit(double x, double y, double z, double length)
            => new Vector3((float)(x / length), (float)(y / length), (float)(z / length));

        static double Length(double x, double y, double z) => Math.Sqrt(x * x + y * y + z * z);

        // The normals of a vertex's faces cancel each other out when no more of their sum is left than this share of them:
        // two faces back to back leave rounding, and that is no direction.
        const double CancelledShare = 1e-6;

        // Each vertex's unit normal from the (area-weighted) normals of the faces that use it, zero where they give none.
        // The areas are measured against each other and never against a length: a face of 0.4 mm has a direction as clear
        // as one of a metre. A face without area for its size has only a direction of rounding, and is left out.
        static Vector3[] NormalsOfFaces(Vector3[] positions, int[] triangles)
        {
            var sum = new (double x, double y, double z, double length)[positions.Length];
            var flat = MeshValidation.DegenerateFaceMask(positions, triangles);
            for (int f = 0; f < flat.Length; ++f)
            {
                if (flat[f]) continue;
                int i0 = triangles[f * 3], i1 = triangles[f * 3 + 1], i2 = triangles[f * 3 + 2];
                Vector3 a = positions[i0], b = positions[i1], c = positions[i2];
                double ux = (double)b.x - a.x, uy = (double)b.y - a.y, uz = (double)b.z - a.z;
                double vx = (double)c.x - a.x, vy = (double)c.y - a.y, vz = (double)c.z - a.z;
                double x = uy * vz - uz * vy, y = uz * vx - ux * vz, z = ux * vy - uy * vx;
                double length = Length(x, y, z);
                if (!Finite(length)) continue;
                Add(i0); Add(i1); Add(i2);

                void Add(int vertex)
                {
                    ref var total = ref sum[vertex];
                    total = (total.x + x, total.y + y, total.z + z, total.length + length);
                }
            }
            return Array.ConvertAll(sum, total =>
            {
                double left = Length(total.x, total.y, total.z);
                return left > CancelledShare * total.length ? Unit(total.x, total.y, total.z, left) : Vector3.zero;
            });
        }

        // ── Edges and winding ──

        /// <summary>What <see cref="Edges"/> found on one mesh.</summary>
        internal sealed class EdgeReport
        {
            /// <summary>Edges more than two faces share, each as two vertices of one of its faces.</summary>
            public readonly List<(int a, int b)> nonManifold = new List<(int a, int b)>();
            /// <summary>Edges of one face only: the rim of a hole or of an open surface.</summary>
            public readonly List<(int a, int b)> open = new List<(int a, int b)>();
            /// <summary>Per face: wound against its neighbours (the smaller side of its piece).</summary>
            public bool[] flipped;
            public int FlippedCount => flipped == null ? 0 : CountTrue(flipped);
        }

        struct EdgeFaces
        {
            public int count;
            public int f0, f1;
            public bool forward0, forward1;   // the face runs the edge from its smaller slot to its larger
            public int va, vb;                // the first face's own vertices on the edge
        }

        /// <summary>
        /// The edges by position that do not join exactly two faces, and the faces wound
        /// against their neighbours: across an edge two faces should run it in opposite
        /// directions. Each piece of faces joined by such edges is wound one way from one of
        /// its faces, and the smaller side is marked; a piece that cannot be wound one way
        /// (a Möbius strip) marks nothing. Faces with a repeated position are left out.
        /// </summary>
        internal static EdgeReport Edges(Vector3[] positions, int[] triangles)
        {
            var report = new EdgeReport();
            int faceCount = triangles.Length / 3;
            report.flipped = new bool[faceCount];
            var slots = MeshGeometry.WeldPositions(positions, out _);
            var edges = new Dictionary<long, EdgeFaces>(triangles.Length / 2 + 1, PackedKeyComparer.Instance);
            var valid = new bool[faceCount];
            for (int f = 0; f < faceCount; ++f)
            {
                int i0 = triangles[f * 3], i1 = triangles[f * 3 + 1], i2 = triangles[f * 3 + 2];
                if (!InRange(i0, positions) || !InRange(i1, positions) || !InRange(i2, positions)) continue;
                int a = slots[i0], b = slots[i1], c = slots[i2];
                if (a == b || b == c || a == c) continue;
                valid[f] = true;
                AddEdge(edges, f, a, b, i0, i1);
                AddEdge(edges, f, b, c, i1, i2);
                AddEdge(edges, f, c, a, i2, i0);
            }

            // Neighbours across edges of exactly two faces: same = they run it the same way.
            // A face has three edges, so at most three such neighbours: three slots a face, in edge order.
            var linkOther = new int[faceCount * 3];
            var linkSame = new bool[faceCount * 3];
            var linkCount = new byte[faceCount];
            foreach (var e in edges.Values)
            {
                if (e.count == 1) { report.open.Add((e.va, e.vb)); continue; }
                if (e.count > 2) { report.nonManifold.Add((e.va, e.vb)); continue; }
                if (e.f0 == e.f1) continue;
                bool same = e.forward0 == e.forward1;
                Link(linkOther, linkSame, linkCount, e.f0, e.f1, same);
                Link(linkOther, linkSame, linkCount, e.f1, e.f0, same);
            }

            // Each piece wound from its first face: side 1 faces run against it.
            var side = new sbyte[faceCount];
            for (int f = 0; f < faceCount; ++f) side[f] = -1;
            var piece = new List<int>();
            var stack = new Stack<int>();
            for (int seed = 0; seed < faceCount; ++seed)
            {
                if (!valid[seed] || side[seed] >= 0) continue;
                piece.Clear();
                side[seed] = 0;
                stack.Push(seed);
                bool orientable = true;
                int against = 0;
                while (stack.Count > 0)
                {
                    int f = stack.Pop();
                    piece.Add(f);
                    if (side[f] == 1) against++;
                    for (int l = f * 3, end = l + linkCount[f]; l < end; ++l)
                    {
                        int other = linkOther[l];
                        bool same = linkSame[l];
                        sbyte want = (sbyte)(same ? 1 - side[f] : side[f]);
                        if (side[other] < 0) { side[other] = want; stack.Push(other); }
                        else if (side[other] != want) orientable = false;
                    }
                }
                if (!orientable || against == 0) continue;
                // The smaller side is the one wound wrong; on a tie, the side away from the first face.
                sbyte wrong = (sbyte)(against * 2 <= piece.Count ? 1 : 0);
                foreach (int f in piece) report.flipped[f] = side[f] == wrong;
            }
            return report;
        }

        static void Link(int[] other, bool[] same, byte[] count, int face, int to, bool alike)
        {
            int slot = face * 3 + count[face]++;
            other[slot] = to;
            same[slot] = alike;
        }

        static void AddEdge(Dictionary<long, EdgeFaces> edges, int face, int a, int b, int va, int vb)
        {
            bool forward = a < b;
            long key = forward ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;
            edges.TryGetValue(key, out var e);
            if (e.count == 0) { e.f0 = face; e.forward0 = forward; e.va = va; e.vb = vb; }
            else if (e.count == 1) { e.f1 = face; e.forward1 = forward; }
            e.count++;
            edges[key] = e;
        }

        // ── UV area ──

        /// <summary>
        /// The faces (in triangle order) that have area in 3D and none in <paramref name="uv"/>:
        /// all three corners on one point or one line of the layout. A face with no area in 3D
        /// is the degenerate check's, and one with a UV that is not a number is the NaN check's.
        /// </summary>
        internal static bool[] ZeroUvAreaFaces(Vector3[] positions, int[] triangles, IReadOnlyList<Vector2> uv)
        {
            var mask = new bool[triangles.Length / 3];
            if (uv == null || uv.Count != positions.Length) return mask;
            var degenerate = MeshValidation.DegenerateFaceMask(positions, triangles);
            for (int f = 0; f < mask.Length; ++f)
            {
                if (degenerate[f]) continue;
                int i0 = triangles[f * 3], i1 = triangles[f * 3 + 1], i2 = triangles[f * 3 + 2];
                Vector2 a = uv[i0], b = uv[i1], c = uv[i2];
                if (!Finite(a) || !Finite(b) || !Finite(c)) continue;
                double area = Math.Abs(((double)b.x - a.x) * ((double)c.y - a.y) - ((double)c.x - a.x) * ((double)b.y - a.y));
                mask[f] = area <= ZeroUvArea;
            }
            return mask;
        }

        // ── Bone weights ──

        /// <summary>
        /// The vertices whose weights do not add up to one, and those with more than
        /// <see cref="MaxInfluences"/> influences, from <c>Mesh.GetBonesPerVertex</c> and
        /// <c>Mesh.GetAllBoneWeights</c>. A vertex with no influence at all is not counted:
        /// a mesh skinned in part leaves the rest to its root.
        /// </summary>
        internal static (bool[] unnormalized, bool[] overLimit) BoneWeights(IReadOnlyList<byte> bonesPerVertex, IReadOnlyList<BoneWeight1> weights)
        {
            int n = bonesPerVertex?.Count ?? 0;
            var unnormalized = new bool[n];
            var over = new bool[n];
            int at = 0;
            for (int v = 0; v < n; ++v)
            {
                int count = bonesPerVertex[v];
                float sum = 0f;
                for (int k = 0; k < count && at + k < weights.Count; ++k) sum += weights[at + k].weight;
                at += count;
                if (count == 0) continue;
                unnormalized[v] = !Finite(sum) || Mathf.Abs(sum - 1f) > WeightTolerance;
                over[v] = count > MaxInfluences;
            }
            return (unnormalized, over);
        }

        // ── Placement and size ──

        /// <summary>Whether a scale mirrors what it scales (an odd number of negative axes): normals and the bake turn inside out.</summary>
        internal static bool Mirrors(Vector3 lossyScale) => lossyScale.x * lossyScale.y * lossyScale.z < 0f;

        /// <summary>The longest side of a mesh's bounds at a scale, in metres.</summary>
        internal static float Size(Bounds localBounds, Vector3 lossyScale)
        {
            var s = Vector3.Scale(localBounds.size, new Vector3(Mathf.Abs(lossyScale.x), Mathf.Abs(lossyScale.y), Mathf.Abs(lossyScale.z)));
            return Mathf.Max(s.x, Mathf.Max(s.y, s.z));
        }

        /// <summary>Whether a size points to an import in the wrong units; a mesh with no extent (a point) is not judged.</summary>
        internal static bool SuspiciousSize(float size) => Finite(size) && size > 0f && (size > LargestSize || size < SmallestSize);

        // ── ──

        internal static int CountTrue(bool[] mask)
        {
            int n = 0;
            foreach (bool b in mask) if (b) n++;
            return n;
        }

        static bool InRange(int index, Vector3[] positions) => index >= 0 && index < positions.Length;
    }
}
