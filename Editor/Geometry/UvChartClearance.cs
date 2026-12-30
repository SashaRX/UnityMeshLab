using System;
using System.Collections.Generic;
using UnityEngine;
using static SashaRX.MeshLab.FiniteValues;

namespace SashaRX.MeshLab
{
    /// <summary>
    /// The gaps a packer left between UV charts, kept while charts are edited after the pack.
    /// A chart scaled around its centroid stays inside its bounding box but not inside its own
    /// footprint: a concave chart (an L, a U, a frame) pulls its inner edges into the hole the
    /// packer filled with other charts. <see cref="TryMove"/> takes new coordinates for some
    /// vertices only when every triangle they move stays at least the padding away from every
    /// triangle they leave in place, or no closer than it already was.
    /// </summary>
    internal sealed class UvChartClearance
    {
        // One layer per mesh sharing the atlas; a face is numbered across all layers.
        readonly Vector2[][] uvs;
        readonly int[][] tris;
        readonly int[] faceOffset, faceLayer;
        readonly List<int>[][] vertexFaces;
        // Append-only: a moved face is added again at its new place, and every
        // candidate is measured at its current coordinates, so a stale entry
        // only costs a comparison.
        readonly Dictionary<long, List<int>> cells = new Dictionary<long, List<int>>(PackedKeyComparer.Instance);
        readonly float cellSize;
        // movedIndex: a moved face's place in the current move; wholeStamp: every corner moves.
        readonly int[] movedStamp, wholeStamp, movedIndex, seenStamp;
        readonly HashSet<int> moving = new HashSet<int>();
        int moveId, queryId;

        /// <summary>The smallest gap kept between charts that were apart, whatever the margin.</summary>
        internal const float MinimumGap = 1e-5f;

        internal UvChartClearance(Vector2[] uv, int[] tris) : this(new[] { uv }, new[] { tris }) { }

        /// <summary>The charts of several meshes packed into one atlas; a null layer has no faces.</summary>
        internal UvChartClearance(IReadOnlyList<Vector2[]> uvs, IReadOnlyList<int[]> tris)
        {
            int layers = uvs.Count;
            this.uvs = new Vector2[layers][];
            this.tris = new int[layers][];
            faceOffset = new int[layers + 1];
            vertexFaces = new List<int>[layers][];
            for (int l = 0; l < layers; ++l)
            {
                bool present = uvs[l] != null && tris[l] != null;
                this.uvs[l] = present ? uvs[l] : Array.Empty<Vector2>();
                this.tris[l] = present ? tris[l] : Array.Empty<int>();
                vertexFaces[l] = new List<int>[this.uvs[l].Length];
                faceOffset[l + 1] = faceOffset[l] + this.tris[l].Length / 3;
            }
            int faceCount = faceOffset[layers];
            faceLayer = new int[faceCount];
            for (int l = 0; l < layers; ++l)
                for (int g = faceOffset[l]; g < faceOffset[l + 1]; ++g) faceLayer[g] = l;
            movedStamp = new int[faceCount];
            wholeStamp = new int[faceCount];
            movedIndex = new int[faceCount];
            seenStamp = new int[faceCount];

            var valid = IndexFaces(out float meanExtent);
            // About one cell per average triangle; never so fine that a large
            // triangle spans more than a few thousand cells.
            cellSize = Mathf.Clamp(meanExtent > 0f ? meanExtent : 1f / 64f, 1f / 256f, 1f / 8f);
            for (int g = 0; g < faceCount; ++g)
                if (valid[g]) Insert(g);
        }

        // Records the faces of each vertex; answers which faces are valid and their mean extent.
        bool[] IndexFaces(out float meanExtent)
        {
            var valid = new bool[faceLayer.Length];
            double extent = 0;
            int measured = 0;
            for (int g = 0; g < valid.Length; ++g)
            {
                if (!ValidFace(g)) continue;
                valid[g] = true;
                Corners(g, out var a, out var b, out var c, out int layer, out int f);
                for (int k = 0; k < 3; ++k)
                    (vertexFaces[layer][tris[layer][f * 3 + k]] ??= new List<int>(6)).Add(g);
                Vector2 min = Vector2.Min(a, Vector2.Min(b, c)), max = Vector2.Max(a, Vector2.Max(b, c));
                extent += Math.Max(max.x - min.x, max.y - min.y);
                ++measured;
            }
            meanExtent = measured > 0 ? (float)(extent / measured) : 0f;
            return valid;
        }

        internal bool TryMove(IReadOnlyList<int> vertices, Vector2[] proposed, float margin)
            => TryMove(0, vertices, proposed, margin);

        /// <summary>Moves <paramref name="vertices"/> of mesh <paramref name="layer"/> to
        /// <paramref name="proposed"/> (same order) and keeps the move when no moved triangle
        /// comes closer than min(<paramref name="margin"/>, its distance before the move) to a
        /// triangle that stayed, or to another moved one unless both move whole. Otherwise
        /// every vertex goes back and the answer is false.</summary>
        internal bool TryMove(int layer, IReadOnlyList<int> vertices, Vector2[] proposed, float margin)
        {
            // Overlapping and touching both measure zero: without a gap of its own a zero
            // margin could not tell a move onto a neighbour from one that keeps clear.
            margin = Math.Max(margin, MinimumGap);
            var uv = uvs[layer];
            var moved = MovedFaces(layer, vertices);
            var before = new Vector2[moved.Count * 3];
            for (int i = 0; i < moved.Count; ++i)
                Corners(moved[i], out before[i * 3], out before[i * 3 + 1], out before[i * 3 + 2], out _, out _);
            var previous = new Vector2[vertices.Count];
            for (int i = 0; i < vertices.Count; ++i)
            {
                previous[i] = uv[vertices[i]];
                uv[vertices[i]] = proposed[i];
            }

            // Indexed at the new place before the checks, so a moved face finds the others
            // moved with it; a refused move leaves stale entries, measured where they are.
            foreach (int g in moved) Insert(g);
            for (int i = 0; i < moved.Count; ++i)
            {
                if (StaysClear(moved[i], before, margin)) continue;
                for (int j = 0; j < vertices.Count; ++j) uv[vertices[j]] = previous[j];
                return false;
            }
            return true;
        }

        // The faces using any of the vertices, stamped with the current move and, when all
        // three corners move, as moving whole: the move scales those alike, so they keep
        // clear of one another. A face across a chart boundary moves only some corners.
        List<int> MovedFaces(int layer, IReadOnlyList<int> vertices)
        {
            var faces = vertexFaces[layer];
            ++moveId;
            moving.Clear();
            foreach (int v in vertices) moving.Add(v);
            var t = tris[layer];
            var moved = new List<int>();
            foreach (int v in vertices)
            {
                if ((uint)v >= (uint)faces.Length || faces[v] == null) continue;
                foreach (int g in faces[v])
                {
                    if (movedStamp[g] == moveId) continue;
                    movedStamp[g] = moveId;
                    movedIndex[g] = moved.Count;
                    moved.Add(g);
                    int f = (g - faceOffset[layer]) * 3;
                    if (moving.Contains(t[f]) && moving.Contains(t[f + 1]) && moving.Contains(t[f + 2]))
                        wholeStamp[g] = moveId;
                }
            }
            return moved;
        }

        // A moved face at its new place against every face near it that stayed, and against
        // the faces moved with it unless both move whole.
        bool StaysClear(int face, Vector2[] before, float margin)
        {
            const float tolerance = 1e-7f;
            Corners(face, out var a, out var b, out var c, out _, out _);
            int offset = movedIndex[face] * 3;
            bool whole = wholeStamp[face] == moveId;
            var pad = new Vector2(margin, margin);
            foreach (int g in Near(Vector2.Min(a, Vector2.Min(b, c)) - pad, Vector2.Max(a, Vector2.Max(b, c)) + pad))
            {
                bool gMoved = movedStamp[g] == moveId;
                if (g == face || (gMoved && whole && wholeStamp[g] == moveId)) continue;
                Corners(g, out var p, out var q, out var r, out _, out _);
                float now = Distance(a, b, c, p, q, r);
                if (now >= margin) continue;
                float then;
                if (gMoved)
                {
                    int o = movedIndex[g] * 3;
                    then = Distance(before[offset], before[offset + 1], before[offset + 2], before[o], before[o + 1], before[o + 2]);
                }
                else then = Distance(before[offset], before[offset + 1], before[offset + 2], p, q, r);
                if (now < Math.Min(margin, then) - tolerance) return false;
            }
            return true;
        }

        // Faces whose cells meet the box, each once.
        IEnumerable<int> Near(Vector2 min, Vector2 max)
        {
            ++queryId;
            int x0 = Cell(min.x), y0 = Cell(min.y);
            int width = Cell(max.x) - x0 + 1, height = Cell(max.y) - y0 + 1;
            for (int n = 0; n < width * height; ++n)
            {
                if (!cells.TryGetValue(Key(x0 + n % width, y0 + n / width), out var list)) continue;
                foreach (int g in list)
                {
                    if (seenStamp[g] == queryId) continue;
                    seenStamp[g] = queryId;
                    yield return g;
                }
            }
        }

        /// <summary>
        /// Distance between two UV triangles. Triangles that meet give zero when they only
        /// touch and minus the depth of their overlap otherwise, so a touch that a move
        /// turns into an overlap is a narrowing like any other.
        /// </summary>
        internal static float Distance(Vector2 a, Vector2 b, Vector2 c, Vector2 p, Vector2 q, Vector2 r)
        {
            float depth = Penetration(a, b, c, p, q, r);
            if (depth >= 0f) return -depth;
            // Two disjoint convex polygons are closest at a vertex of one and an edge of the other.
            float d = float.PositiveInfinity;
            d = Math.Min(d, PointToTriangleEdges(a, p, q, r));
            d = Math.Min(d, PointToTriangleEdges(b, p, q, r));
            d = Math.Min(d, PointToTriangleEdges(c, p, q, r));
            d = Math.Min(d, PointToTriangleEdges(p, a, b, c));
            d = Math.Min(d, PointToTriangleEdges(q, a, b, c));
            d = Math.Min(d, PointToTriangleEdges(r, a, b, c));
            return Mathf.Sqrt(d);
        }

        static float PointToTriangleEdges(Vector2 point, Vector2 a, Vector2 b, Vector2 c)
            => Math.Min(PointToSegment(point, a, b), Math.Min(PointToSegment(point, b, c), PointToSegment(point, c, a)));

        /// <summary>The squared distance from a point to a segment.</summary>
        internal static float PointToSegment(Vector2 p, Vector2 a, Vector2 b)
        {
            Vector2 ab = b - a;
            float lengthSq = Vector2.Dot(ab, ab);
            float t = lengthSq > 0f ? Mathf.Clamp01(Vector2.Dot(p - a, ab) / lengthSq) : 0f;
            return (a + ab * t - p).sqrMagnitude;
        }

        // The least overlap of the triangles' projections over the separating axes (the six
        // edge normals and the two UV axes): negative when an axis separates them, zero when
        // they touch, else how deep they overlap. A zero-length edge gives no axis.
        static float Penetration(Vector2 a, Vector2 b, Vector2 c, Vector2 p, Vector2 q, Vector2 r)
        {
            float depth = OverlapAcross(Vector2.right, a, b, c, p, q, r);
            depth = Math.Min(depth, OverlapAcross(Vector2.up, a, b, c, p, q, r));
            depth = Math.Min(depth, OverlapAcross(b - a, a, b, c, p, q, r));
            depth = Math.Min(depth, OverlapAcross(c - b, a, b, c, p, q, r));
            depth = Math.Min(depth, OverlapAcross(a - c, a, b, c, p, q, r));
            depth = Math.Min(depth, OverlapAcross(q - p, a, b, c, p, q, r));
            depth = Math.Min(depth, OverlapAcross(r - q, a, b, c, p, q, r));
            return Math.Min(depth, OverlapAcross(p - r, a, b, c, p, q, r));
        }

        // The overlap of the projections on the unit normal of the edge, negative when they are apart
        static float OverlapAcross(Vector2 edge, Vector2 a, Vector2 b, Vector2 c, Vector2 p, Vector2 q, Vector2 r)
        {
            var axis = Perpendicular(edge);
            float length = axis.magnitude;
            if (length < 1e-10f) return float.PositiveInfinity;
            axis /= length;
            float a0 = Vector2.Dot(axis, a), a1 = Vector2.Dot(axis, b), a2 = Vector2.Dot(axis, c);
            float b0 = Vector2.Dot(axis, p), b1 = Vector2.Dot(axis, q), b2 = Vector2.Dot(axis, r);
            return Math.Min(Math.Max(a0, Math.Max(a1, a2)), Math.Max(b0, Math.Max(b1, b2)))
                - Math.Max(Math.Min(a0, Math.Min(a1, a2)), Math.Min(b0, Math.Min(b1, b2)));
        }

        void Corners(int g, out Vector2 a, out Vector2 b, out Vector2 c, out int layer, out int f)
        {
            layer = faceLayer[g];
            f = g - faceOffset[layer];
            var t = tris[layer]; var uv = uvs[layer];
            a = uv[t[f * 3]]; b = uv[t[f * 3 + 1]]; c = uv[t[f * 3 + 2]];
        }

        static Vector2 Perpendicular(Vector2 v)
        {
            float x = -v.y, y = v.x;
            return new Vector2(x, y);
        }

        bool ValidFace(int g)
        {
            int layer = faceLayer[g], f = g - faceOffset[layer];
            var t = tris[layer]; var uv = uvs[layer];
            int a = t[f * 3], b = t[f * 3 + 1], c = t[f * 3 + 2];
            if ((uint)a >= (uint)uv.Length || (uint)b >= (uint)uv.Length || (uint)c >= (uint)uv.Length) return false;
            return Finite(uv[a]) && Finite(uv[b]) && Finite(uv[c]);
        }


        void Insert(int g)
        {
            Corners(g, out var a, out var b, out var c, out _, out _);
            Vector2 min = Vector2.Min(a, Vector2.Min(b, c)), max = Vector2.Max(a, Vector2.Max(b, c));
            int x0 = Cell(min.x), y0 = Cell(min.y);
            int width = Cell(max.x) - x0 + 1, height = Cell(max.y) - y0 + 1;
            for (int n = 0; n < width * height; ++n)
            {
                long key = Key(x0 + n % width, y0 + n / width);
                if (!cells.TryGetValue(key, out var list))
                {
                    list = new List<int>(4);
                    cells.Add(key, list);
                }
                list.Add(g);
            }
        }

        // Clamped so a stray coordinate far outside the atlas cannot make a face span
        // millions of cells; out-of-range faces share the border cells instead.
        int Cell(float value) => (int)Math.Floor(Mathf.Clamp(value, -1f, 2f) / cellSize);

        static long Key(int x, int y) => ((long)x << 32) ^ (uint)y;
    }
}
