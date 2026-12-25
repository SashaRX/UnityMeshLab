using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace SashaRX.MeshLab
{
    /// <summary>Existing-edge paths from reflex border corners across narrow joins.
    /// UV shape alone proposes cuts; a compactness gate keeps ordinary charts intact.</summary>
    internal static class UvJunctionCuts
    {
        internal sealed class Plan
        {
            internal int[] regions;
            internal int cuts, originalCharts, charts;
        }

        /// <summary>An edge of the layout, by the vertices of the first face that has it, and all faces that do.</summary>
        internal sealed class Edge
        {
            internal int a, b;
            internal readonly List<int> faces = new List<int>(2);
        }

        /// <summary>The border of a chart wound one way: the vertex after and before each vertex on it.</summary>
        internal sealed class Border
        {
            internal int sign;
            internal readonly Dictionary<int, int> next = new Dictionary<int, int>(), previous = new Dictionary<int, int>();

            /// <summary>
            /// Whether the chart turns inwards at a vertex of its border, by more than the rounding of its UVs can
            /// bend a straight one. The shorter the edges, the wider that is: a fixed angle takes every other vertex
            /// of a turned, finely divided border for a corner.
            /// </summary>
            internal bool Reflex(Vector2[] uv, int v)
            {
                var incoming = uv[v] - uv[previous[v]]; var outgoing = uv[next[v]] - uv[v];
                double before = Math.Sqrt((double)incoming.sqrMagnitude), after = Math.Sqrt((double)outgoing.sqrMagnitude);
                double off = Rounding(uv[v]);
                return MeshGeometry.Cross(incoming, outgoing) * sign < -1e-6 * before * after - off * (before + after);
            }
        }

        /// <summary>
        /// How far a UV may lie off its place: Float32 rounds it to within half of 2^-23 of its distance from
        /// the origin at every step it went through (the import, the metric, a sewing).
        /// </summary>
        internal static double Rounding(Vector2 uv) => 4.8e-7 * Math.Max(Math.Abs(uv.x), Math.Abs(uv.y));

        internal struct Box
        {
            internal Vector2 axis, min, max;
            internal double Area => (double)(max.x - min.x) * (max.y - min.y);
            internal Vector2 Project(Vector2 p) => new Vector2(Vector2.Dot(p, axis), axis.x * p.y - axis.y * p.x);
        }

        static long Key(int a, int b) => ((long)Math.Min(a, b) << 32) | (uint)Math.Max(a, b);

        /// <summary>The charts of a layout, faces joined through the edges they share, in the order of their first faces, each with its edges.</summary>
        internal static List<(int[] faces, List<Edge> edges)> Charts(int[] triangles, CancellationToken token)
        {
            int faceCount = triangles.Length / 3;
            var edges = new Dictionary<long, Edge>(PackedKeyComparer.Instance);
            var connected = new DisjointSet(faceCount);
            for (int f = 0; f < faceCount; ++f)
            {
                if ((f & 1023) == 0) token.ThrowIfCancellationRequested();
                for (int k = 0; k < 3; ++k)
                {
                    int a = triangles[f * 3 + k], b = triangles[f * 3 + (k + 1) % 3];
                    long key = Key(a, b);
                    if (!edges.TryGetValue(key, out var edge))
                    {
                        edge = new Edge { a = a, b = b };
                        edges.Add(key, edge);
                    }
                    else connected.Union(f, edge.faces[0]);
                    edge.faces.Add(f);
                }
            }
            var byComponent = edges.Values.GroupBy(e => connected.Find(e.faces[0])).ToDictionary(g => g.Key, g => g.ToList());
            return Enumerable.Range(0, faceCount).GroupBy(connected.Find).OrderBy(g => g.Min())
                .Select(g => (g.ToArray(), byComponent[g.Key])).ToList();
        }

        /// <summary>
        /// The border of a chart; null when its faces do not all turn one way with an area, an edge
        /// has more than two faces, or the border meets itself, is open or is not there.
        /// </summary>
        internal static Border BorderOf(Vector2[] uv, int[] triangles, int[] faces, List<Edge> edges)
        {
            var border = new Border();
            foreach (int f in faces)
            {
                int t = f * 3;
                double area = MeshGeometry.Cross(uv[triangles[t + 1]] - uv[triangles[t]], uv[triangles[t + 2]] - uv[triangles[t]]);
                if (double.IsNaN(area) || double.IsInfinity(area)) return null;
                int current = Math.Sign(area);
                if (current == 0 || border.sign != 0 && border.sign != current) return null;
                border.sign = current;
            }
            foreach (var edge in edges)
            {
                if (edge.faces.Count > 2) return null;
                if (edge.faces.Count != 1) continue;
                if (border.next.ContainsKey(edge.a) || border.previous.ContainsKey(edge.b)) return null;
                border.next.Add(edge.a, edge.b); border.previous.Add(edge.b, edge.a);
            }
            return border.next.Count == 0 || border.next.Keys.Any(v => !border.previous.ContainsKey(v)) ? null : border;
        }

        /// <param name="firstHalves">Per triangle, whether it and the next one are a quad (<see cref="SubmeshTopology.FirstHalves"/>):
        /// no cut runs along a quad's diagonal, which would make the whole submesh triangles. Null: no quads.</param>
        internal static Plan Find(Vector2[] uv, int[] triangles, CancellationToken token = default, bool[] firstHalves = null)
        {
            var plan = new Plan { regions = new int[triangles.Length / 3] };
            foreach (var (faces, partEdges) in Charts(triangles, token))
            {
                token.ThrowIfCancellationRequested();
                ++plan.originalCharts;
                // Bounds on the optional search, not a refusal of the input mesh.
                // Large or nonmanifold charts retain their original placement.
                var selected = faces.Length <= 8192 ? Propose(uv, triangles, faces, partEdges, firstHalves, token) : new HashSet<long>(PackedKeyComparer.Instance);
                var slots = faces.Select((f, i) => (f, i)).ToDictionary(p => p.f, p => p.i);
                var split = new DisjointSet(faces.Length);
                foreach (var edge in partEdges)
                    if (!selected.Contains(Key(edge.a, edge.b)))
                        for (int i = 1; i < edge.faces.Count; ++i) split.Union(slots[edge.faces[0]], slots[edge.faces[i]]);
                var pieces = faces.GroupBy(f => split.Find(slots[f])).Select(g => g.ToArray()).OrderBy(g => g.Min()).ToArray();
                if (pieces.Length > 1 && WorthCutting(uv, triangles, faces, pieces, token))
                {
                    foreach (var edge in partEdges)
                        if (edge.faces.Count == 2 && split.Find(slots[edge.faces[0]]) != split.Find(slots[edge.faces[1]])) ++plan.cuts;
                    foreach (var piece in pieces)
                    {
                        foreach (int f in piece) plan.regions[f] = plan.charts;
                        ++plan.charts;
                    }
                }
                else
                {
                    foreach (int f in faces) plan.regions[f] = plan.charts;
                    ++plan.charts;
                }
            }
            return plan;
        }

        static HashSet<long> Propose(Vector2[] uv, int[] triangles, int[] faces, List<Edge> edges, bool[] firstHalves, CancellationToken token)
        {
            var selected = new HashSet<long>(PackedKeyComparer.Instance);
            var border = BorderOf(uv, triangles, faces, edges);
            if (border == null) return selected;
            var next = border.next; var previous = border.previous;
            var internalEdges = new Dictionary<int, List<Edge>>();
            foreach (var edge in edges)
                // A quad's diagonal is no edge of the model: no path runs along it.
                if (edge.faces.Count == 2 && (firstHalves == null || !firstHalves[edge.faces[0]] || edge.faces[1] != edge.faces[0] + 1))
                    foreach (int v in new[] { edge.a, edge.b })
                    {
                        if (!internalEdges.TryGetValue(v, out var list))
                        {
                            list = new List<Edge>();
                            internalEdges.Add(v, list);
                        }
                        list.Add(edge);
                    }
            var reflex = new HashSet<int>(next.Keys.Where(v => border.Reflex(uv, v)));
            long remaining = 2000000;
            foreach (int v in reflex.OrderBy(v => v))
            {
                token.ThrowIfCancellationRequested();
                if (!internalEdges.ContainsKey(v)) continue;
                double run = Math.Max(BorderRun(v, next, uv, ref remaining), BorderRun(v, previous, uv, ref remaining));
                if (remaining < 0) return new HashSet<long>(PackedKeyComparer.Instance);
                var path = AcrossJoin(v, uv, internalEdges, next, reflex, run * .5, token, ref remaining);
                if (remaining < 0) return new HashSet<long>(PackedKeyComparer.Instance);
                foreach (long edge in path) selected.Add(edge);
            }
            return selected;
        }

        // A join may contain intermediate tessellation vertices. Search through
        // the interior, stop at its opposite border and avoid a bent detour that
        // would just peel triangles off the corner. No face interior is changed.
        static List<long> AcrossJoin(int start, Vector2[] uv, Dictionary<int, List<Edge>> edges,
            Dictionary<int, int> border, HashSet<int> reflex, double limit, CancellationToken token, ref long remaining)
        {
            var queue = new SortedSet<(double distance, int vertex)> { (0, start) };
            var distances = new Dictionary<int, double> { [start] = 0 };
            var parents = new Dictionary<int, int>();
            int winner = -1; double best = double.MaxValue; bool paired = false;
            while (queue.Count > 0)
            {
                token.ThrowIfCancellationRequested();
                if (--remaining < 0) return new List<long>();
                var item = queue.Min; queue.Remove(item);
                if (item.distance > limit || item.distance > best * 1.00001) break;
                int v = item.vertex;
                if (v != start && border.ContainsKey(v))
                {
                    double chord = (uv[start] - uv[v]).magnitude;
                    if (chord <= 0 || item.distance > chord * 1.25) continue;
                    bool joinsReflex = reflex.Contains(v), tie = Math.Abs(item.distance - best) <= best * 1e-5;
                    if (winner < 0 || (!tie && item.distance < best) || (tie && joinsReflex && !paired)
                        || (tie && joinsReflex == paired && v < winner))
                    { winner = v; best = item.distance; paired = joinsReflex; }
                    continue;
                }
                if (!edges.TryGetValue(v, out var incident)) continue;
                foreach (var edge in incident)
                {
                    if (--remaining < 0) return new List<long>();
                    int other = edge.a == v ? edge.b : edge.a;
                    double distance = item.distance + (uv[v] - uv[other]).magnitude;
                    if (distance > limit || (distances.TryGetValue(other, out double old) && distance >= old)) continue;
                    if (distances.TryGetValue(other, out old)) queue.Remove((old, other));
                    distances[other] = distance; parents[other] = v; queue.Add((distance, other));
                }
            }
            var result = new List<long>();
            for (int v = winner; v >= 0 && v != start; v = parents[v]) result.Add(Key(v, parents[v]));
            return result;
        }

        static double BorderRun(int start, Dictionary<int, int> walk, Vector2[] uv, ref long remaining)
        {
            int v = start; double length = 0;
            var direction = uv[walk[start]] - uv[start];
            do
            {
                if (--remaining < 0) return 0;
                int end = walk[v]; var edge = uv[end] - uv[v];
                if (Vector2.Dot(edge, direction) <= 0
                    || Math.Abs(MeshGeometry.Cross(edge, direction)) > 1e-5 * Math.Sqrt((double)edge.sqrMagnitude * direction.sqrMagnitude)) break;
                length += edge.magnitude; v = end;
            } while (v != start);
            return length;
        }

        static bool WorthCutting(Vector2[] uv, int[] triangles, int[] faces, int[][] pieces, CancellationToken token)
        {
            double area = BestBox(uv, triangles, faces, token).Area;
            double sum = 0;
            foreach (var piece in pieces) sum += BestBox(uv, triangles, piece, token).Area;
            return area > 0 && sum < area * .85;
        }

        internal static Box BestBox(Vector2[] uv, int[] triangles, int[] faces, CancellationToken token)
        {
            var best = MeasureBox(uv, triangles, faces, Vector2.right);
            // At most 64 directions; samples include every edge on small fixtures.
            int step = Math.Max(1, (faces.Length * 3 + 63) / 64);
            for (int i = 0; i < faces.Length * 3; i += step)
            {
                token.ThrowIfCancellationRequested();
                int t = faces[i / 3] * 3; int k = i % 3;
                var axis = uv[triangles[t + (k + 1) % 3]] - uv[triangles[t + k]];
                if (axis.sqrMagnitude == 0) continue;
                var box = MeasureBox(uv, triangles, faces, axis.normalized);
                if (box.Area < best.Area) best = box;
            }
            return best;
        }

        internal static Box AxisBox(Vector2[] uv, int[] triangles, int[] faces)
            => MeasureBox(uv, triangles, faces, Vector2.right);

        static Box MeasureBox(Vector2[] uv, int[] triangles, int[] faces, Vector2 axis)
        {
            var box = new Box { axis = axis, min = new Vector2(float.MaxValue, float.MaxValue), max = new Vector2(float.MinValue, float.MinValue) };
            foreach (int f in faces)
                for (int k = 0; k < 3; ++k)
                {
                    var p = box.Project(uv[triangles[f * 3 + k]]);
                    box.min = Vector2.Min(box.min, p); box.max = Vector2.Max(box.max, p);
                }
            return box;
        }

        /// <summary>
        /// A copy of <paramref name="source"/> cut along the edges found, for the repack; null when nothing is cut,
        /// or when a submesh is lines or points, which no copy carries.
        /// </summary>
        internal static Mesh CopyForRepack(Mesh source, Vector2 metric, CancellationToken token = default)
            => Read(source, metric, out var uv, out var topology) ? Cut(source, topology, Find(uv, topology.Triangles, token, topology.FirstHalves())) : null;

        /// <summary>
        /// The same copy, with <paramref name="useAsync"/> the cuts found on a worker, where the operation's
        /// Cancel stops it: the calling thread reads the mesh and makes the copy.
        /// </summary>
        internal static async Task<Mesh> CopyForRepackAsync(Mesh source, Vector2 metric, bool useAsync, CancellationToken token = default)
        {
            if (!Read(source, metric, out var uv, out var topology)) return null;
            var plan = await ReverseUvTransfer.RunForwardCpuWork(t => Find(uv, topology.Triangles, t, topology.FirstHalves()), useAsync, token);
            return Cut(source, topology, plan);
        }

        // What the cuts are found from; false for a mesh without a UV0, which has no charts, or with lines or points.
        static bool Read(Mesh source, Vector2 metric, out Vector2[] uv, out SubmeshTopology topology)
        {
            uv = source.uv.Select(p => Vector2.Scale(p, metric)).ToArray();
            topology = uv.Length == source.vertexCount ? SubmeshTopology.Capture(source) : null;
            return topology != null;
        }

        static Mesh Cut(Mesh source, SubmeshTopology topology, Plan plan)
        {
            var triangles = topology.Triangles;
            if (plan.cuts == 0) return null;
            var tags = new Vector2[triangles.Length];
            for (int i = 0; i < tags.Length; ++i) tags[i] = new Vector2(plan.regions[i / 3], 0);
            var copy = ReverseUvMesh.Copy(source, triangles, tags, topology);
            copy.name = source.name;
            UvtLog.Info(UvtLog.Category.Repack, $"[JunctionCuts] '{source.name}': {plan.originalCharts} → {plan.charts} charts; {plan.cuts} existing-edge cuts; UV0 and donor corners preserved.");
            return copy;
        }

        internal static Vector2[] Pack(Vector3[] corners, Vector2[] pixels, int padding, CancellationToken token, bool alignToAxis = true)
        {
            var unique = new Dictionary<(Vector3, Vector2), int>();
            var uv = new List<Vector2>(); var indices = new int[corners.Length];
            for (int i = 0; i < indices.Length; ++i)
            {
                var key = (corners[i], pixels[i]);
                if (!unique.TryGetValue(key, out int vertex))
                { vertex = uv.Count; unique.Add(key, vertex); uv.Add(pixels[i]); }
                indices[i] = vertex;
            }
            var array = uv.ToArray(); var plan = Find(array, indices, token);
            if (plan.cuts == 0) return pixels;
            var pieces = Enumerable.Range(0, plan.regions.Length).GroupBy(f => plan.regions[f])
                .Select(g => (faces: g.ToArray(), box: alignToAxis ? BestBox(array, indices, g.ToArray(), token)
                    : AxisBox(array, indices, g.ToArray()))).ToArray();
            double rectangles = pieces.Sum(p => (p.box.max.x - p.box.min.x + padding) * (double)(p.box.max.y - p.box.min.y + padding));
            float shelf = Math.Max(pieces.Max(p => p.box.max.x - p.box.min.x), (float)Math.Sqrt(rectangles * 1.25));
            var output = new Vector2[pixels.Length]; float x = 0, y = 0, height = 0;
            foreach (var piece in pieces.OrderByDescending(p => p.box.max.y - p.box.min.y).ThenBy(p => p.faces[0]))
            {
                token.ThrowIfCancellationRequested();
                float width = piece.box.max.x - piece.box.min.x, h = piece.box.max.y - piece.box.min.y;
                if (x > 0 && x + width > shelf) { y += height + padding; x = 0; height = 0; }
                foreach (int f in piece.faces)
                    for (int k = 0; k < 3; ++k)
                        output[f * 3 + k] = piece.box.Project(pixels[f * 3 + k]) - piece.box.min + new Vector2(x, y);
                x += width + padding; height = Math.Max(height, h);
            }
            UvtLog.Info(UvtLog.Category.Repack, $"[JunctionCuts] Reverse charts: {plan.originalCharts} → {plan.charts}; {plan.cuts} existing-edge cuts.");
            return output;
        }
    }
}
