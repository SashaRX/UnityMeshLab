using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    // Original dependency-free implementation: occupancy loops, bounded RDP, even-odd slabs.
    // No polygon is replaced by a convex hull; all hole loops participate in triangulation.
    internal static class StructureProxyContours
    {
        internal sealed class Result
        {
            internal readonly List<Vector2> Positions = new List<Vector2>();
            internal readonly List<int> Indices = new List<int>();
            internal int OriginalVertices, SimplifiedVertices;
        }
        struct Edge { internal Vector2Int A, B; }
        struct Segment { internal Vector2Int A, B; }
        struct Slab { internal double X0, X1, L0, L1, H0, H1; }
        sealed class Budget
        {
            internal long Used;
            internal int Limit;
            internal CancellationToken Token;
            internal void Check() { if ((++Used & 255) == 0) Token.ThrowIfCancellationRequested(); if (Used > Limit) throw new InvalidOperationException("Structure contour work limit exceeded; no candidate published."); }
        }

        internal static Result Build(bool[] cells, int width, int height, double tolerance,
            Func<Vector2Int, Vector2Int, bool> protectedEdge, int limit, CancellationToken token)
        {
            var budget = new Budget { Limit = limit, Token = token };
            var loops = Trace(cells, width, height, budget);
            var result = new Result();
            foreach (var loop in loops) result.OriginalVertices += loop.Count;
            var simplified = new List<List<Vector2Int>>();
            foreach (var loop in loops) simplified.Add(Simplify(loop, tolerance, protectedEdge, budget));
            Validate(loops, simplified, budget);
            foreach (var loop in simplified) result.SimplifiedVertices += loop.Count;
            Triangulate(simplified, result, budget);
            return result;
        }

        static List<List<Vector2Int>> Trace(bool[] cells, int width, int height, Budget budget)
        {
            var edges = new List<Edge>(); var outgoing = new Dictionary<Vector2Int, List<int>>();
            Action<Vector2Int, Vector2Int> add = (a, b) => { int id = edges.Count; edges.Add(new Edge { A = a, B = b }); if (!outgoing.TryGetValue(a, out var list)) outgoing.Add(a, list = new List<int>()); list.Add(id); };
            for (int y = 0; y < height; ++y) for (int x = 0; x < width; ++x)
            {
                budget.Check(); if (!cells[y * width + x]) continue;
                if (y == 0 || !cells[(y - 1) * width + x]) add(new Vector2Int(x, y), new Vector2Int(x + 1, y));
                if (x == width - 1 || !cells[y * width + x + 1]) add(new Vector2Int(x + 1, y), new Vector2Int(x + 1, y + 1));
                if (y == height - 1 || !cells[(y + 1) * width + x]) add(new Vector2Int(x + 1, y + 1), new Vector2Int(x, y + 1));
                if (x == 0 || !cells[y * width + x - 1]) add(new Vector2Int(x, y + 1), new Vector2Int(x, y));
            }
            var used = new bool[edges.Count]; var loops = new List<List<Vector2Int>>();
            for (int seed = 0; seed < edges.Count; ++seed)
            {
                if (used[seed]) continue; var loop = new List<Vector2Int>(); int current = seed;
                while (true)
                {
                    budget.Check(); if (used[current]) throw new InvalidOperationException("Contour repeated an edge.");
                    used[current] = true; var edge = edges[current]; loop.Add(edge.A);
                    if (edge.B == edges[seed].A) break;
                    int next = -1, best = int.MinValue; var direction = edge.B - edge.A;
                    foreach (int candidate in outgoing[edge.B])
                    {
                        if (used[candidate]) continue; var delta = edges[candidate].B - edge.B;
                        int cross = direction.x * delta.y - direction.y * delta.x;
                        int dot = direction.x * delta.x + direction.y * delta.y;
                        int score = cross > 0 ? 3 : dot > 0 ? 2 : cross < 0 ? 1 : 0;
                        if (score > best) { best = score; next = candidate; }
                    }
                    if (next < 0) throw new InvalidOperationException("Open occupancy contour."); current = next;
                }
                // Collinear removal is exact, including protected boundaries.
                var clean = new List<Vector2Int>();
                for (int i = 0; i < loop.Count; ++i) if (Cross(loop[(i + loop.Count - 1) % loop.Count], loop[i], loop[(i + 1) % loop.Count]) != 0) clean.Add(loop[i]);
                if (clean.Count < 3) throw new InvalidOperationException("Collapsed occupancy contour.");
                loops.Add(clean);
            }
            return loops;
        }

        static List<Vector2Int> Simplify(List<Vector2Int> loop, double tolerance,
            Func<Vector2Int, Vector2Int, bool> protectedEdge, Budget budget)
        {
            if (tolerance <= 0 || loop.Count <= 3) return new List<Vector2Int>(loop);
            int first = 0;
            for (int i = 1; i < loop.Count; ++i) if (loop[i].x < loop[first].x || loop[i].x == loop[first].x && loop[i].y < loop[first].y) first = i;
            var points = new List<Vector2Int>(); for (int i = 0; i < loop.Count; ++i) points.Add(loop[(first + i) % loop.Count]); points.Add(points[0]);
            int opposite = 1; double farthest = 0;
            for (int i = 1; i < points.Count - 1; ++i) { double d = Squared(points[i], points[0]); if (d > farthest) { farthest = d; opposite = i; } }
            var keep = new bool[points.Count]; var protect = new bool[points.Count]; keep[0] = keep[opposite] = keep[points.Count - 1] = true;
            for (int i = 0; i < points.Count - 1; ++i) if (protectedEdge != null && protectedEdge(points[i], points[i + 1])) protect[i] = protect[i + 1] = true;
            var stack = new Stack<(int, int)>(); stack.Push((0, opposite)); stack.Push((opposite, points.Count - 1));
            while (stack.Count > 0)
            {
                var range = stack.Pop(); int split = -1; double largest = tolerance * tolerance;
                for (int i = range.Item1 + 1; i < range.Item2; ++i)
                {
                    budget.Check(); if (protect[i]) { split = i; break; }
                    double d = DistanceSquared(points[i], points[range.Item1], points[range.Item2]); if (d > largest) { largest = d; split = i; }
                }
                if (split < 0) continue; keep[split] = true; stack.Push((range.Item1, split)); stack.Push((split, range.Item2));
            }
            var output = new List<Vector2Int>(); for (int i = 0; i < points.Count - 1; ++i) if (keep[i]) output.Add(points[i]);
            if (output.Count < 3 || Math.Sign(Area(output)) != Math.Sign(Area(loop))) return new List<Vector2Int>(loop);
            return output;
        }

        static void Validate(List<List<Vector2Int>> original, List<List<Vector2Int>> loops, Budget budget)
        {
            for (int a = 0; a < loops.Count; ++a)
            {
                if (Math.Sign(Area(loops[a])) != Math.Sign(Area(original[a]))) throw new InvalidOperationException("Contour orientation changed.");
                for (int b = a; b < loops.Count; ++b)
                for (int i = 0; i < loops[a].Count; ++i) for (int j = 0; j < loops[b].Count; ++j)
                {
                    budget.Check(); if (a == b && (i == j || (i + 1) % loops[a].Count == j || (j + 1) % loops[b].Count == i)) continue;
                    if (Crosses(loops[a][i], loops[a][(i + 1) % loops[a].Count], loops[b][j], loops[b][(j + 1) % loops[b].Count])) throw new InvalidOperationException(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                        "Simplified contours intersect; reduce contour tolerance. Loops={0}; loopA={1} ({2}->{3} vertices), edgeA={4}->{5}; loopB={6} ({7}->{8} vertices), edgeB={9}->{10}.",
                        loops.Count, a, original[a].Count, loops[a].Count, loops[a][i], loops[a][(i + 1) % loops[a].Count],
                        b, original[b].Count, loops[b].Count, loops[b][j], loops[b][(j + 1) % loops[b].Count]));
                }
                for (int b = 0; b < loops.Count; ++b)
                {
                    if (a == b) continue;
                    // A retained vertex of each loop must preserve its nesting relation.
                    var point = loops[a][0];
                    if (Inside(point, original[b]) != Inside(point, loops[b])) throw new InvalidOperationException("Contour simplification changes hole nesting; reduce tolerance.");
                }
            }
        }

        static void Triangulate(List<List<Vector2Int>> loops, Result result, Budget budget)
        {
            var xs = new SortedSet<int>(); var segments = new List<Segment>(); double expected = 0;
            foreach (var loop in loops) { expected += Area(loop); for (int i = 0; i < loop.Count; ++i) { xs.Add(loop[i].x); segments.Add(new Segment { A = loop[i], B = loop[(i + 1) % loop.Count] }); } }
            var xvalues = new List<int>(xs); var slabs = new List<Slab>(); var splitY = new Dictionary<double, SortedSet<double>>();
            Action<double, double> addY = (x, y) => { if (!splitY.TryGetValue(x, out var set)) splitY.Add(x, set = new SortedSet<double>()); set.Add(y); };
            for (int i = 0; i + 1 < xvalues.Count; ++i)
            {
                double x0 = xvalues[i], x1 = xvalues[i + 1], middle = (x0 + x1) * .5;
                var active = new List<Segment>(); foreach (var segment in segments) { budget.Check(); if (middle > Math.Min(segment.A.x, segment.B.x) && middle < Math.Max(segment.A.x, segment.B.x)) active.Add(segment); }
                active.Sort((a, b) => Y(a, middle).CompareTo(Y(b, middle)));
                if (active.Count % 2 != 0) throw new InvalidOperationException("Odd contour crossing count.");
                for (int j = 0; j < active.Count; j += 2)
                {
                    var slab = new Slab { X0 = x0, X1 = x1, L0 = Y(active[j], x0), L1 = Y(active[j], x1), H0 = Y(active[j + 1], x0), H1 = Y(active[j + 1], x1) };
                    if (slab.H0 < slab.L0 || slab.H1 < slab.L1) throw new InvalidOperationException("Contour slab has crossed edges.");
                    slabs.Add(slab); addY(x0, slab.L0); addY(x0, slab.H0); addY(x1, slab.L1); addY(x1, slab.H1);
                }
            }
            var vertices = new Dictionary<(double, double), int>();
            Func<double, double, int> vertex = (x, y) => { if (!vertices.TryGetValue((x, y), out int id)) { id = result.Positions.Count; vertices.Add((x, y), id); result.Positions.Add(new Vector2((float)x, (float)y)); } return id; };
            double actual = 0;
            foreach (var slab in slabs)
            {
                var polygon = new List<(double x, double y)> { (slab.X0, slab.L0), (slab.X1, slab.L1) };
                foreach (double y in splitY[slab.X1]) { budget.Check(); if (y > slab.L1 && y < slab.H1) polygon.Add((slab.X1, y)); }
                if (slab.H1 != slab.L1) polygon.Add((slab.X1, slab.H1));
                polygon.Add((slab.X0, slab.H0)); var left = new List<double>(); foreach (double y in splitY[slab.X0]) { budget.Check(); if (y > slab.L0 && y < slab.H0) left.Add(y); } left.Reverse(); foreach (double y in left) polygon.Add((slab.X0, y));
                if (polygon[polygon.Count - 1] == polygon[0]) polygon.RemoveAt(polygon.Count - 1);
                if (polygon.Count < 3) continue;
                int[] ids = new int[polygon.Count]; for (int i = 0; i < ids.Length; ++i) ids[i] = vertex(polygon[i].x, polygon[i].y);
                bool strictQuad = ids.Length == 4;
                if (strictQuad) for (int i = 0; i < 4; ++i) { var a = polygon[i]; var b = polygon[(i + 1) % 4]; var c = polygon[(i + 2) % 4]; if ((b.x - a.x) * (c.y - b.y) - (b.y - a.y) * (c.x - b.x) <= 0) strictQuad = false; }
                if (ids.Length == 3 || strictQuad) { AddTriangle(ids[0], ids[1], ids[2], result, ref actual); if (ids.Length == 4) AddTriangle(ids[0], ids[2], ids[3], result, ref actual); }
                else { double cx = 0, cy = 0; foreach (var p in polygon) { cx += p.x; cy += p.y; } int center = vertex(cx / polygon.Count, cy / polygon.Count); for (int i = 0; i < ids.Length; ++i) AddTriangle(center, ids[i], ids[(i + 1) % ids.Length], result, ref actual); }
            }
            if (Math.Abs(actual - expected) > Math.Max(1e-5, Math.Abs(expected) * 2e-6)) throw new InvalidOperationException("Contour cap area validation failed.");
        }

        static void AddTriangle(int a, int b, int c, Result output, ref double area)
        {
            var p = output.Positions[a]; var q = output.Positions[b]; var r = output.Positions[c]; double cross = ((double)q.x - p.x) * (r.y - p.y) - ((double)q.y - p.y) * (r.x - p.x);
            if (cross <= 0) throw new InvalidOperationException("Degenerate or flipped contour triangle.");
            output.Indices.Add(a); output.Indices.Add(b); output.Indices.Add(c); area += cross * .5;
        }
        static double Y(Segment s, double x) => x == s.A.x ? s.A.y : x == s.B.x ? s.B.y : s.A.y + (x - s.A.x) * (s.B.y - s.A.y) / (s.B.x - s.A.x);
        static double Cross(Vector2Int a, Vector2Int b, Vector2Int c) => ((double)b.x - a.x) * (c.y - a.y) - ((double)b.y - a.y) * (c.x - a.x);
        static double Squared(Vector2Int a, Vector2Int b) => ((double)a.x - b.x) * (a.x - b.x) + ((double)a.y - b.y) * (a.y - b.y);
        static double DistanceSquared(Vector2Int p, Vector2Int a, Vector2Int b) { double length = Squared(a, b); if (length == 0) return Squared(p, a); double t = Math.Max(0, Math.Min(1, (((double)p.x - a.x) * (b.x - a.x) + ((double)p.y - a.y) * (b.y - a.y)) / length)); double x = p.x - a.x - t * (b.x - a.x), y = p.y - a.y - t * (b.y - a.y); return x * x + y * y; }
        static double Area(List<Vector2Int> loop) { double area = 0; for (int i = 0; i < loop.Count; ++i) { var a = loop[i]; var b = loop[(i + 1) % loop.Count]; area += (double)a.x * b.y - (double)a.y * b.x; } return area * .5; }
        static bool Crosses(Vector2Int a, Vector2Int b, Vector2Int c, Vector2Int d)
        {
            double x = Cross(a, b, c), y = Cross(a, b, d), z = Cross(c, d, a), w = Cross(c, d, b);
            if (x * y < 0 && z * w < 0) return true;
            if (x == 0 && y == 0 && z == 0 && w == 0)
            {
                // Positive-length overlap is forbidden even when both endpoints coincide.
                // A single shared endpoint is the only permitted collinear contact.
                if (a.x != b.x) return Math.Max(Math.Min(a.x, b.x), Math.Min(c.x, d.x)) < Math.Min(Math.Max(a.x, b.x), Math.Max(c.x, d.x));
                return Math.Max(Math.Min(a.y, b.y), Math.Min(c.y, d.y)) < Math.Min(Math.Max(a.y, b.y), Math.Max(c.y, d.y));
            }
            // Reject new T contacts and overlaps; shared endpoints can represent two corner-touching components.
            return x == 0 && Interior(c, a, b) || y == 0 && Interior(d, a, b) ||
                z == 0 && Interior(a, c, d) || w == 0 && Interior(b, c, d);
        }
        static bool Interior(Vector2Int p, Vector2Int a, Vector2Int b) => p != a && p != b &&
            p.x >= Math.Min(a.x, b.x) && p.x <= Math.Max(a.x, b.x) && p.y >= Math.Min(a.y, b.y) && p.y <= Math.Max(a.y, b.y);
        static bool Inside(Vector2Int p, List<Vector2Int> loop) { bool inside = false; for (int i = 0, j = loop.Count - 1; i < loop.Count; j = i++) { var a = loop[i]; var b = loop[j]; if ((a.y > p.y) != (b.y > p.y) && p.x < (double)(b.x - a.x) * (p.y - a.y) / (b.y - a.y) + a.x) inside = !inside; } return inside; }
    }
}
