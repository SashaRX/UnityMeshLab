using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;
using static SashaRX.MeshLab.FiniteValues;

namespace SashaRX.MeshLab
{
    /// <summary>Geometry boundaries after position welding. UV and normal seams do not create holes.</summary>
    internal sealed class ViewportTopology
    {
        internal sealed class Edge
        {
            internal int a, b, uses;
            /// <summary>Only the line Unity splits a quad along: no edge of the model.</summary>
            internal bool diagonal;
        }
        internal sealed class Rim
        {
            internal int[] edges;
            internal bool closed;
            internal float length;
            internal string Reason => closed ? "Closed boundary loop. It may be an intentional opening." : "Open or branched boundary; not a simple hole loop.";
        }
        internal Vector3[] positions;
        internal int[] triangles, vertexRepresentatives, edgeToRim;
        /// <summary>Per triangle, whether it is the first half of a quad and the next one the second; null when there are no quads.</summary>
        internal bool[] firstHalves;
        internal Edge[] edges;
        internal Rim[] rims;
        internal TriangleBvh bvh;
        internal Bounds bounds;
        internal int nonmanifoldEdges;

        /// <summary>The first triangle of the face a triangle is of: its own, or the first half of its quad.</summary>
        internal int FaceOf(int triangle) => triangle > 0 && firstHalves != null && firstHalves[triangle - 1] ? triangle - 1 : triangle;

        /// <summary>The corners of the face that starts at a triangle (<see cref="FaceOf"/>), in order: three, or a quad's four.</summary>
        internal Vector3[] FaceCorners(int triangle)
        {
            int t = triangle * 3;
            Vector3 a = positions[triangles[t]], b = positions[triangles[t + 1]], c = positions[triangles[t + 2]];
            return firstHalves != null && firstHalves[triangle] ? new[] { a, b, c, positions[triangles[t + 5]] } : new[] { a, b, c };
        }

        internal static ViewportTopology Build(Vector3[] positions, int[] triangles, CancellationToken token, bool[] firstHalves = null)
        {
            if (triangles.Length % 3 != 0) throw new ArgumentException("Viewport triangle indices must be complete faces.");
            var result = new ViewportTopology { positions = positions, triangles = triangles, firstHalves = firstHalves };
            var weld = MeshGeometry.WeldPositions(positions, out int count);
            var representatives = new int[count];
            for (int i = 0; i < weld.Length; ++i) representatives[weld[i]] = i;
            var used = new HashSet<int>();
            var edges = new List<Edge>(); var lookup = new Dictionary<(int, int), int>();
            for (int f = 0; f < triangles.Length; f += 3) {
                token.ThrowIfCancellationRequested();
                int a = triangles[f], b = triangles[f + 1], c = triangles[f + 2];
                if (a < 0 || b < 0 || c < 0 || a >= positions.Length || b >= positions.Length || c >= positions.Length)
                    throw new ArgumentException("Invalid mesh index in viewport topology.");
                used.Add(weld[a]); used.Add(weld[b]); used.Add(weld[c]);
                if (weld[a] == weld[b] || weld[b] == weld[c] || weld[c] == weld[a] ||
                    Vector3.Cross(positions[b] - positions[a], positions[c] - positions[a]).sqrMagnitude == 0) continue;
                // The diagonal is from corner 0 to corner 2: the last side of the first half, the first of the second.
                Add(a, b, firstHalves != null && f > 0 && firstHalves[f / 3 - 1]); Add(b, c); Add(c, a, firstHalves != null && firstHalves[f / 3]);
            }
            void Add(int a, int b, bool diagonal = false)
            {
                int wa = weld[a], wb = weld[b];
                var key = wa < wb ? (wa, wb) : (wb, wa);
                if (!lookup.TryGetValue(key, out int index)) {
                    index = edges.Count; lookup.Add(key, index);
                    edges.Add(new Edge { a = representatives[key.Item1], b = representatives[key.Item2], diagonal = true });
                }
                ++edges[index].uses;
                edges[index].diagonal &= diagonal;
            }
            var incident = new Dictionary<int, List<int>>();
            for (int i = 0; i < edges.Count; ++i) {
                token.ThrowIfCancellationRequested();
                var edge = edges[i];
                // A quad whose other half has no area ends at its diagonal; one lying on another shares its diagonal with it.
                edge.diagonal &= edge.uses > 1;
                if (edge.uses > 2 && !edge.diagonal) ++result.nonmanifoldEdges;
                if (edge.uses != 1) continue;
                foreach (int v in new[] { edge.a, edge.b }) {
                    if (!incident.TryGetValue(v, out var list)) incident[v] = list = new List<int>();
                    list.Add(i);
                }
            }
            var rims = new List<Rim>(); var seen = new HashSet<int>();
            for (int seed = 0; seed < edges.Count; ++seed) {
                if (edges[seed].uses != 1 || !seen.Add(seed)) continue;
                var group = new List<int>(); var queue = new Queue<int>(); queue.Enqueue(seed);
                bool closed = true; float length = 0;
                while (queue.Count > 0) {
                    token.ThrowIfCancellationRequested();
                    int index = queue.Dequeue(); group.Add(index); var edge = edges[index];
                    length += Vector3.Distance(positions[edge.a], positions[edge.b]);
                    foreach (int v in new[] { edge.a, edge.b }) {
                        closed &= incident[v].Count == 2;
                        foreach (int other in incident[v]) if (seen.Add(other)) queue.Enqueue(other);
                    }
                }
                group.Sort(); rims.Add(new Rim { edges = group.ToArray(), closed = closed, length = length });
            }
            result.edges = edges.ToArray(); result.rims = rims.ToArray();
            result.edgeToRim = new int[result.edges.Length];
            Array.Fill(result.edgeToRim, -1);
            for (int rim = 0; rim < result.rims.Length; ++rim)
                foreach (int edge in result.rims[rim].edges) result.edgeToRim[edge] = rim;
            var visibleVertices = new List<int>();
            for (int i = 0; i < representatives.Length; ++i) if (triangles.Length == 0 || used.Contains(i)) visibleVertices.Add(representatives[i]);
            result.vertexRepresentatives = visibleVertices.ToArray();
            result.bounds = BoundsOf(positions, result.vertexRepresentatives);
            token.ThrowIfCancellationRequested();
            if (triangles.Length > 0) result.bvh = new TriangleBvh(positions, triangles);
            return result;
        }

        // A vertex with no place, which a broken import leaves, would make bounds that hold nothing.
        static Bounds BoundsOf(Vector3[] positions, int[] vertices)
        {
            Vector3 low = Vector3.positiveInfinity, high = Vector3.negativeInfinity;
            foreach (int vertex in vertices) {
                var at = positions[vertex];
                if (!Finite(at)) continue;
                low = Vector3.Min(low, at); high = Vector3.Max(high, at);
            }
            return low.x > high.x ? default : new Bounds((low + high) * .5f, high - low);
        }
    }
}
