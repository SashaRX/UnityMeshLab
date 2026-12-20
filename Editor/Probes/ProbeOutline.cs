// ProbeOutline.cs — the outline of a set of cells of a grid: closed loops along the cells' edges, the inside on the left,
// straightened by Douglas-Peucker and read for vertices. One reader of shape for every slice of the structure placement: a
// light volume's slice in a layer (its corners are the shadow's and the cover's corners), and the free air's slice (its holes
// are walls and objects, its turns their corners). Pure data.
using System;
using System.Collections.Generic;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static class ProbeOutline
    {
        internal struct Vertex
        {
            // In grid units: a cell (x, z) spans x..x+1, z..z+1.
            public Vector2 point;
            // The inside's side: the bisector of the turn, pointing into the cells (unit, grid units).
            public Vector2 inward;
            // How far the outline turns here, degrees; positive: the inside is convex here (an outer corner of the set).
            public float turn;
            // The loop goes round a hole of the set (a wall, an object standing in the air).
            public bool hole;
            // The loop's area in cells (positive).
            public float area;
            // Its place in the polygon it was read off (Vertices).
            public int index;
        }

        // A turn's rank at a point where loops touch, by the turn (straight, left, back, right): left first.
        private static readonly int[] TurnOrder = { 1, 0, 3, 2 };

        private static readonly Vector2Int[] Steps = { new Vector2Int(1, 0), new Vector2Int(0, 1), new Vector2Int(-1, 0), new Vector2Int(0, -1) };

        // The loops round the cells `inside` holds, each a list of grid points in order with the inside on the left; a loop
        // round the set's outside goes counter-clockwise, a loop round a hole clockwise.
        public static List<List<Vector2Int>> Loops(Func<Vector2Int, bool> inside, IEnumerable<Vector2Int> cells) => Loops(inside, null, cells);

        // apart: two inside cells next to one another with a wall between (null: none); the edge between them is outline
        // on both sides, a slit into the set.
        public static List<List<Vector2Int>> Loops(Func<Vector2Int, bool> inside, Func<Vector2Int, Vector2Int, bool> apart, IEnumerable<Vector2Int> cells)
        {
            bool Out(Vector2Int cell, Vector2Int next) => !inside(next) || (apart != null && apart(cell, next));
            // Every edge of an inside cell with outside beyond it, directed so the inside is on its left: from its start point.
            var edges = new Edges();
            foreach (var cell in cells)
            {
                // Bottom (z), right (x + 1), top (z + 1), left (x): walked counter-clockwise round the cell.
                if (Out(cell, cell + new Vector2Int(0, -1))) edges.Add(cell, 0);
                if (Out(cell, cell + new Vector2Int(1, 0))) edges.Add(cell + new Vector2Int(1, 0), 1);
                if (Out(cell, cell + new Vector2Int(0, 1))) edges.Add(cell + new Vector2Int(1, 1), 2);
                if (Out(cell, cell + new Vector2Int(-1, 0))) edges.Add(cell + new Vector2Int(0, 1), 3);
            }
            return edges.WalkLoops();
        }

        // The directed edges of an outline by their start points, walked into loops.
        private sealed class Edges
        {
            private readonly Dictionary<Vector2Int, List<int>> _from = new Dictionary<Vector2Int, List<int>>(GridKeyComparer.Cell2);
            private readonly List<Vector2Int> _starts = new List<Vector2Int>();
            private readonly List<int> _directions = new List<int>();
            private bool[] _used;

            public void Add(Vector2Int start, int direction)
            {
                if (!_from.TryGetValue(start, out var list))
                {
                    list = new List<int>(1);
                    _from.Add(start, list);
                }
                list.Add(_starts.Count);
                _starts.Add(start);
                _directions.Add(direction);
            }

            public List<List<Vector2Int>> WalkLoops()
            {
                _used = new bool[_starts.Count];
                var loops = new List<List<Vector2Int>>();
                for (int e = 0; e < _starts.Count; e++)
                {
                    if (_used[e])
                        continue;
                    var loop = Walk(e);
                    if (loop.Count >= 4)
                        loops.Add(loop);
                }
                return loops;
            }

            private List<Vector2Int> Walk(int edge)
            {
                var loop = new List<Vector2Int>();
                while (edge >= 0 && !_used[edge])
                {
                    _used[edge] = true;
                    loop.Add(_starts[edge]);
                    edge = Next(_starts[edge] + Steps[_directions[edge]], _directions[edge]);
                }
                return loop;
            }

            // At a point where two loops touch by a corner, the sharpest left turn keeps each loop to its own cells.
            private int Next(Vector2Int at, int came)
            {
                if (!_from.TryGetValue(at, out var list))
                    return -1;
                int best = -1, bestTurn = int.MaxValue;
                foreach (int candidate in list)
                {
                    // 1: left, 0: straight, 3: right; left first.
                    int order = _used[candidate] ? int.MaxValue : TurnOrder[((_directions[candidate] - came) % 4 + 4) % 4];
                    if (order < bestTurn)
                    {
                        bestTurn = order;
                        best = candidate;
                    }
                }
                return best;
            }
        }

        // Signed area of a loop in cells: positive counter-clockwise.
        public static float Area(IReadOnlyList<Vector2> loop)
        {
            float twice = 0f;
            for (int i = 0; i < loop.Count; i++)
            {
                var a = loop[i];
                var b = loop[(i + 1) % loop.Count];
                twice += a.x * b.y - b.x * a.y;
            }
            return twice * .5f;
        }

        // Remove raster steps only where an alternating, monotone chain can be the boundary of a straight line.
        // A diagonal at any angle can have different horizontal/vertical run lengths; requiring unit turns only worked
        // at 45 degrees. Do not raise the general outline tolerance: it also controls real corners, notches and holes.
        public static List<Vector2Int> Destair(IReadOnlyList<Vector2Int> loop) => Destair(loop, false);

        // folded: the loop may pass a point more than once, round a wall standing in the set or along two floors one over
        // the other (ProbeStructurePlacement walks a stairwell so). Its runs are straightened one by one all the same: a
        // run ends where the loop turns back, so the two faces of a wall are never cut into each other. Such a loop meets
        // itself by what it is, so of the checks at the end it keeps the winding alone: it is good for reading corners
        // off, not for telling what lies inside it.
        public static List<Vector2Int> Destair(IReadOnlyList<Vector2Int> loop, bool folded) => Destair(loop, folded, null);

        // places: filled with the place in `loop` of each point returned (a folded loop passes a point twice, so the
        // point alone does not say which pass a corner is on).
        public static List<Vector2Int> Destair(IReadOnlyList<Vector2Int> loop, bool folded, List<int> places)
        {
            var points = new List<Vector2Int>();
            var at = new List<int>();
            int count = loop.Count;
            for (int i = 0; i < count; i++)
                if (loop[i] - loop[(i + count - 1) % count] != loop[(i + 1) % count] - loop[i])
                {
                    points.Add(loop[i]);
                    at.Add(i);
                }
            places?.Clear();
            places?.AddRange(at);
            int n = points.Count;
            // A slit may walk the same point twice. Its two sides must not be shortcut into each other.
            bool repeats = new HashSet<Vector2Int>(points, GridKeyComparer.Cell2).Count != n;
            if (n < 6 || (repeats && !folded))
                return points;
            var turns = new int[n];
            for (int i = 0; i < n; i++)
            {
                var into = points[i] - points[(i + n - 1) % n];
                var outOf = points[(i + 1) % n] - points[i];
                turns[i] = Math.Sign((long)into.x * outOf.y - (long)into.y * outOf.x);
            }

            // Consecutive equal turns reverse one axis and delimit monotone runs. Canonicalise the cut so changing
            // the first edge of a loop (e.g. by enumerating cells in another order) cannot change the stair removal.
            int start = -1;
            for (int i = 0; i < n; i++)
                if (RunStart(turns, i) && (start < 0 || points[i].x < points[start].x
                    || (points[i].x == points[start].x && points[i].y < points[start].y)))
                    start = i;
            if (start < 0)
                return points;

            // Pad both ends with the neighbouring turn so a run can include the first/last raster step at its ends.
            var path = new List<Vector2Int>(n + 2) { points[(start + n - 1) % n] };
            var cuts = new List<int>();
            for (int i = 0; i < n; i++)
            {
                int index = (start + i) % n;
                path.Add(points[index]);
                if (RunStart(turns, index))
                    cuts.Add(i + 1);
            }
            path.Add(path[1]);
            cuts.Add(n + 1);

            var spans = new List<RasterSpan>();
            for (int i = 0; i + 1 < cuts.Count; i++)
                FindRasterSpans(path, cuts[i], cuts[i + 1] - 1, spans);
            if (spans.Count == 0)
                return points;

            // Adjacent diagonal sides of a rotated outline may share one grid edge across the real corner. Split it
            // at a grid point only if both extended sides are still valid digital straight lines.
            spans.Sort((a, b) => a.first.CompareTo(b.first));
            var junctions = new Dictionary<int, Vector2Int>();
            if (spans.Count > 1)
                for (int i = 0; i < spans.Count; i++)
                    JoinRasterSpans(path, n, spans[i], spans[(i + 1) % spans.Count], junctions);

            var remove = new bool[n];
            var endpoint = new bool[n];
            foreach (var span in spans)
            {
                endpoint[(span.from + n - 1) % n] = endpoint[(span.to + n - 1) % n] = true;
                for (int i = span.from + 1; i < span.to; i++)
                    remove[(i + n - 1) % n] = true;
            }
            var kept = new List<Vector2Int>(n);
            var keptAt = new List<int>(n);
            for (int i = 0; i < n; i++)
            {
                if (remove[i] && !endpoint[i])
                    continue;
                bool moved = junctions.TryGetValue(i, out var junction);
                var point = moved ? junction : path[i + 1];
                if (kept.Count > 0 && kept[kept.Count - 1] == point)
                    continue;
                kept.Add(point);
                // A corner moved along a side of the loop is at the pass of its point nearest the one it was moved from.
                int from = at[(start + i) % n];
                keptAt.Add(moved ? PlaceNear(loop, from, point) : from);
            }
            if (kept.Count > 1 && kept[0] == kept[kept.Count - 1])
            {
                kept.RemoveAt(kept.Count - 1);
                keptAt.RemoveAt(keptAt.Count - 1);
            }
            // Individual digital straight lines can still cross at a narrow or irregular neck. Never turn a region
            // into a zero-area wall, reverse a hole, or introduce a touch/crossing between nonadjacent sides.
            if (kept.Count < 3 || Winding(kept) != Winding(points))
                return points;
            if (!repeats && (new HashSet<Vector2Int>(kept, GridKeyComparer.Cell2).Count != kept.Count || OutlineCrosses(kept)))
                return points;
            places?.Clear();
            places?.AddRange(keptAt);
            return kept;
        }

        // The place in a loop of a point of it, the nearest to `from` either way; `from` where the loop has no such point.
        private static int PlaceNear(IReadOnlyList<Vector2Int> loop, int from, Vector2Int point)
        {
            int count = loop.Count;
            for (int step = 0; step * 2 <= count; step++)
            {
                int ahead = (from + step) % count, behind = ((from - step) % count + count) % count;
                if (loop[ahead] == point)
                    return ahead;
                if (loop[behind] == point)
                    return behind;
            }
            return from;
        }

        private static int Winding(List<Vector2Int> points)
        {
            double twiceArea = 0;
            var origin = points[0];
            for (int i = 0; i < points.Count; i++)
            {
                var a = points[i];
                var b = points[(i + 1) % points.Count];
                twiceArea += ((double)a.x - origin.x) * ((double)b.y - origin.y)
                    - ((double)a.y - origin.y) * ((double)b.x - origin.x);
            }
            return Math.Sign(twiceArea);
        }

        private struct EdgeBounds
        {
            public int index, minX, maxX, minY, maxY;
        }

        private static bool OutlineCrosses(List<Vector2Int> polygon)
        {
            // Sweep bounding boxes along X before testing the exact segments; long straight raster runs have
            // already collapsed to one edge, and disjoint bounds need no pairwise intersection test.
            int count = polygon.Count;
            var edges = new EdgeBounds[count];
            for (int i = 0; i < count; i++)
            {
                var a = polygon[i];
                var b = polygon[(i + 1) % count];
                edges[i] = new EdgeBounds
                {
                    index = i, minX = Math.Min(a.x, b.x), maxX = Math.Max(a.x, b.x),
                    minY = Math.Min(a.y, b.y), maxY = Math.Max(a.y, b.y)
                };
            }
            Array.Sort(edges, (a, b) => a.minX.CompareTo(b.minX));
            for (int i = 0; i < count; i++)
            {
                var a = edges[i];
                for (int j = i + 1; j < count && edges[j].minX <= a.maxX; j++)
                {
                    var b = edges[j];
                    int delta = Math.Abs(a.index - b.index);
                    if (delta == 1 || delta == count - 1 || b.minY > a.maxY || b.maxY < a.minY)
                        continue;
                    var p = polygon[a.index];
                    var q = polygon[(a.index + 1) % count];
                    var r = polygon[b.index];
                    var s = polygon[(b.index + 1) % count];
                    if (CrossSide(p, q, r) * CrossSide(p, q, s) <= 0
                        && CrossSide(r, s, p) * CrossSide(r, s, q) <= 0)
                        return true; // Includes nonadjacent touching and collinear overlap.
                }
            }
            return false;
        }

        private static int CrossSide(Vector2Int a, Vector2Int b, Vector2Int c)
            => Math.Sign(((double)b.x - a.x) * ((double)c.y - a.y) - ((double)b.y - a.y) * ((double)c.x - a.x));

        private static bool RunStart(int[] turns, int i)
        {
            int previous = turns[(i + turns.Length - 1) % turns.Length];
            return turns[i] == 0 || previous == 0 || turns[i] == previous;
        }

        private sealed class RasterSpan
        {
            // first/last are the original alternating run; from/to include optional end steps.
            public int first, last, from, to;
            public RasterLine line;
        }

        private static void FindRasterSpans(List<Vector2Int> path, int first, int last, List<RasterSpan> spans)
        {
            if (last - first < 2)
                return; // A notch's short opposite turns alone are not evidence of a raster staircase.
            for (int extension = 0; extension < 4; extension++)
            {
                int from = first - (extension < 2 ? 1 : 0);
                int to = last + (extension % 2 == 0 ? 1 : 0);
                if (to - from < 3 || to - from >= path.Count - 3 || !TryRasterLine(path, from, to, out var line))
                    continue;
                if (TryRasterLine(path, first, last, out var core))
                    line = core;
                spans.Add(new RasterSpan { first = first, last = last, from = from, to = to, line = line });
                return;
            }

            // A monotone outline can contain a real bend or a long jog. Split there instead of discarding the full run.
            var pending = new Stack<(int from, int to)>();
            pending.Push((first, last));
            while (pending.Count > 0)
            {
                var (from, to) = pending.Pop();
                if (to - from < 3)
                    continue;
                if (TryRasterLine(path, from, to, out var line))
                {
                    int extendedFrom = from, extendedTo = to;
                    if (from == first && TryRasterLine(path, from - 1, to, out _))
                        extendedFrom--;
                    if (to == last && TryRasterLine(path, extendedFrom, to + 1, out _))
                        extendedTo++;
                    spans.Add(new RasterSpan
                    {
                        first = from, last = to, from = extendedFrom, to = extendedTo, line = line
                    });
                    continue;
                }
                int worst = from + 1;
                float distance = -1f;
                for (int i = from + 1; i < to; i++)
                {
                    float d = Distance(path[i], path[from], path[to]);
                    if (d > distance)
                    {
                        distance = d;
                        worst = i;
                    }
                }
                pending.Push((from, worst));
                pending.Push((worst, to));
            }
        }

        private struct RasterLine
        {
            // A representative line from the feasible region, in grid coordinates: x*X + y*Y = C.
            public double x, y, c;
        }

        // Strict separation: a line passing exactly through differently classified cell centres is not
        // evidence of a straight edge (for example, a single missing raster cell on a long diagonal).
        private const double RasterMargin = 1e-8;
        private const double RasterEpsilon = 1e-12;

        private static bool TryRasterLine(List<Vector2Int> path, int from, int to, out RasterLine line,
            Vector2Int? before = null, Vector2Int? after = null)
        {
            var origin = before ?? path[from];
            var end = after ?? path[to];
            int sx = Math.Sign((long)end.x - origin.x), sy = Math.Sign((long)end.y - origin.y);
            line = default;
            if (sx == 0 || sy == 0)
                return false;
            // The major axis can be either X or Y. In its positive local coordinates all admissible lines are
            // y=m*x+b, 0<=m<=1. Test both charts rather than guessing the angle from quantised end points.
            return FitRaster(path, from, to, before, after, origin, sx, sy, false, out line)
                || FitRaster(path, from, to, before, after, origin, sx, sy, true, out line);
        }

        private static bool FitRaster(List<Vector2Int> path, int from, int to, Vector2Int? before, Vector2Int? after,
            Vector2Int origin, int sx, int sy, bool swap, out RasterLine line)
        {
            // Each unit boundary edge separates two neighbouring cell centres. A straight physical edge must cross
            // the segment joining those centres. The first and last unit edges of a straight run give the tightest
            // inequalities, so even a very long run costs only two clips, independent of its length.
            // Intersect these linear inequalities in (slope, intercept) space; a nonempty convex region is a certificate
            // of digital straightness. This handles every rational/irrational slope without a run-length pattern table.
            var region = new List<(double m, double b)> { (0, -2), (1, -2), (1, 2), (0, 2) };
            var scratch = new List<(double m, double b)>();
            line = default;
            for (int i = from - 1; i <= to; i++)
            {
                if ((i == from - 1 && !before.HasValue) || (i == to && !after.HasValue))
                    continue;
                var a = i == from - 1 ? before.Value : path[i];
                var b = i == to ? after.Value : path[i + 1];
                // Whole grid steps from the origin, so whether an edge runs along x or along y is an exact comparison.
                long x = ((long)a.x - origin.x) * sx, y = ((long)a.y - origin.y) * sy;
                long xx = ((long)b.x - origin.x) * sx, yy = ((long)b.y - origin.y) * sy;
                if (swap)
                {
                    (x, y) = (y, x);
                    (xx, yy) = (yy, xx);
                }
                if (xx < x || yy < y || (xx != x && yy != y))
                    return false; // A reversal is an actual notch/slit, not a monotone digitisation.
                if (xx != x)
                {
                    ClipRaster(ref region, ref scratch, -(x + .5), -1, -y + .5);
                    ClipRaster(ref region, ref scratch, xx - .5, 1, y + .5);
                }
                else if (yy != y)
                {
                    ClipRaster(ref region, ref scratch, -(x + .5), -1, -yy + .5);
                    ClipRaster(ref region, ref scratch, x - .5, 1, y + .5);
                }
                if (region.Count == 0)
                    return false;
            }

            double m = 0, intercept = 0;
            foreach (var vertex in region)
            {
                m += vertex.m;
                intercept += vertex.b;
            }
            m /= region.Count;
            intercept /= region.Count;
            line.x = (swap ? 1 : -m) * sx;
            line.y = (swap ? -m : 1) * sy;
            line.c = intercept + line.x * origin.x + line.y * origin.y;
            return true;
        }

        private static void ClipRaster(ref List<(double m, double b)> region, ref List<(double m, double b)> scratch,
            double a, double b, double c)
        {
            if (region.Count == 0)
                return;
            scratch.Clear();
            var previous = region[region.Count - 1];
            double prior = a * previous.m + b * previous.b - c + RasterMargin;
            foreach (var point in region)
            {
                double next = a * point.m + b * point.b - c + RasterMargin;
                if ((prior > 0) != (next > 0))
                {
                    double t = prior / (prior - next);
                    AddRasterPoint(scratch, (previous.m + t * (point.m - previous.m), previous.b + t * (point.b - previous.b)));
                }
                if (next <= 0)
                    AddRasterPoint(scratch, point);
                previous = point;
                prior = next;
            }
            if (scratch.Count > 1 && SameRasterPoint(scratch[0], scratch[scratch.Count - 1]))
                scratch.RemoveAt(scratch.Count - 1);
            (region, scratch) = (scratch, region);
        }

        private static void AddRasterPoint(List<(double m, double b)> points, (double m, double b) point)
        {
            if (points.Count == 0 || !SameRasterPoint(points[points.Count - 1], point))
                points.Add(point);
        }

        private static bool SameRasterPoint((double m, double b) a, (double m, double b) b)
            => Math.Abs(a.m - b.m) < RasterEpsilon && Math.Abs(a.b - b.b) < RasterEpsilon;

        private static double LineDistance(RasterLine line, Vector2Int point)
            => Math.Abs(line.x * point.x + line.y * point.y - line.c) / Math.Sqrt(line.x * line.x + line.y * line.y);

        private static void JoinRasterSpans(List<Vector2Int> path, int count, RasterSpan left, RasterSpan right,
            Dictionary<int, Vector2Int> junctions)
        {
            int gap = (right.first - left.last + count) % count;
            if (gap == 2 && left.to == left.last + 1 && right.from == right.first - 1)
            {
                // Both runs want the intervening vertex, e.g. at the end of a two-cell-wide 45-degree strip.
                // Keep the cap: assign its shared endpoint to the nearer fitted side instead of collapsing both.
                var shared = path[left.to];
                double dl = LineDistance(left.line, shared), dr = LineDistance(right.line, shared);
                if (dl >= dr - RasterMargin)
                    left.to = left.last;
                if (dr >= dl - RasterMargin)
                    right.from = right.first;
                return;
            }
            if (gap != 1)
                return;
            var a = path[left.last];
            var b = path[right.first];
            var f = left.line;
            var g = right.line;
            double det = f.x * g.y - f.y * g.x;
            if (Math.Abs(det) < .2)
                return; // Nearly parallel sides do not establish a reliable corner.
            double x = (f.c * g.y - f.y * g.c) / det;
            double y = (f.x * g.c - f.c * g.x) / det;
            bool vertical = a.x == b.x;
            if (!vertical && a.y != b.y)
                return;
            double along = vertical ? y : x;
            double min = vertical ? Math.Min(a.y, b.y) : Math.Min(a.x, b.x);
            double max = vertical ? Math.Max(a.y, b.y) : Math.Max(a.x, b.x);
            double clamped = Math.Max(min, Math.Min(max, along));
            double across = vertical ? x - a.x : y - a.y;
            // Only a junction within raster uncertainty is eligible. In all cases the actual two partial edges
            // below must independently pass the exact cell-centre separation test; no global tolerance is raised.
            if (across * across + (along - clamped) * (along - clamped) > 4)
                return;
            long low = (long)Math.Max(min, Math.Ceiling(along - 3));
            long high = (long)Math.Min(max, Math.Floor(along + 3));
            double best = 9;
            Vector2Int corner = default;
            bool found = false;
            for (long at = low; at <= high; at++)
            {
                double error = across * across + (at - along) * (at - along);
                if (error >= best)
                    continue;
                var candidate = vertical ? new Vector2Int(a.x, (int)at) : new Vector2Int((int)at, a.y);
                if (!TryRasterLine(path, left.first, left.last, out _, after: candidate)
                    || !TryRasterLine(path, right.first, right.last, out _, before: candidate))
                    continue;
                best = error;
                corner = candidate;
                found = true;
            }
            if (!found)
                return;
            left.to = left.last;
            right.from = right.first;
            junctions[left.last - 1] = junctions[right.first - 1] = corner;
        }

        // A closed loop straightened: no point of it further than `tolerance` from the polygon left (grid units). Cut at its
        // two farthest points, each half simplified on its own.
        public static List<Vector2> Simplify(IReadOnlyList<Vector2Int> loop, float tolerance) => Simplify(loop, tolerance, null);

        // places: filled with the place in `loop` of each point left.
        public static List<Vector2> Simplify(IReadOnlyList<Vector2Int> loop, float tolerance, List<int> places)
        {
            var points = new List<Vector2>(loop.Count);
            foreach (var point in loop)
                points.Add(point);
            places?.Clear();
            for (int i = 0; places != null && i < points.Count; i++)
                places.Add(i);
            if (points.Count < 4)
                return points;
            int far = 0;
            float farthest = -1f;
            for (int i = 1; i < points.Count; i++)
            {
                float distance = (points[i] - points[0]).sqrMagnitude;
                if (distance > farthest)
                {
                    farthest = distance;
                    far = i;
                }
            }
            var keep = new bool[points.Count];
            keep[0] = keep[far] = true;
            Mark(points, 0, far, tolerance, keep);
            Mark(points, far, points.Count, tolerance, keep);
            var result = new List<Vector2>();
            places?.Clear();
            for (int i = 0; i < points.Count; i++)
                if (keep[i])
                {
                    result.Add(points[i]);
                    places?.Add(i);
                }
            // The cut's own points stay only where the outline turns there.
            for (int i = result.Count - 1; i >= 0 && result.Count > 3; i--)
            {
                var previous = result[(i + result.Count - 1) % result.Count];
                var next = result[(i + 1) % result.Count];
                if (Distance(result[i], previous, next) > tolerance)
                    continue;
                result.RemoveAt(i);
                places?.RemoveAt(i);
            }
            return result;
        }

        // Douglas-Peucker between points[from] and points[to % count], iterative.
        private static void Mark(List<Vector2> points, int from, int to, float tolerance, bool[] keep)
        {
            var stack = new Stack<(int a, int b)>();
            stack.Push((from, to));
            while (stack.Count > 0)
            {
                var (a, b) = stack.Pop();
                if (b - a < 2)
                    continue;
                var start = points[a];
                var end = points[b % points.Count];
                int worst = -1;
                float worstDistance = tolerance;
                for (int i = a + 1; i < b; i++)
                {
                    float distance = Distance(points[i], start, end);
                    if (distance > worstDistance)
                    {
                        worstDistance = distance;
                        worst = i;
                    }
                }
                if (worst < 0)
                    continue;
                keep[worst] = true;
                stack.Push((a, worst));
                stack.Push((worst, b));
            }
        }

        private static float Distance(Vector2 point, Vector2 a, Vector2 b)
        {
            var line = b - a;
            float length = line.sqrMagnitude;
            if (length < 1e-8f)
                return (point - a).magnitude;
            float t = Mathf.Clamp01(Vector2.Dot(point - a, line) / length);
            return (point - (a + line * t)).magnitude;
        }

        // A loop straightened to one segment (no area) is a wall standing free inside the set (walked down one side and back up the
        // other): its two ends are its vertices, each facing away from the wall along it, a full turn.
        private static List<Vertex> Ends(IReadOnlyList<Vector2> polygon, float minFace)
        {
            var vertices = new List<Vertex>();
            var a = Farthest(polygon, polygon[0]);
            var b = Farthest(polygon, a);
            var along = b - a;
            if (along.magnitude < minFace)
                return vertices;
            along.Normalize();
            vertices.Add(new Vertex { point = a, inward = -along, turn = 180f, hole = false, area = 0f });
            vertices.Add(new Vertex { point = b, inward = along, turn = 180f, hole = false, area = 0f });
            return vertices;
        }

        // The free ends of the walls a loop walks round, by their place in the loop: where it comes to a point and goes back
        // the way it came, along the wall's other face. Each faces away from the wall along its last cells, a full turn; a
        // wall shorter than `minFace` (grid units) has none. A loop round a wall standing free in the set has two; a wall
        // that branches, or that stands out of the set's rim into it, has one at each of its free ends.
        public static List<(int index, Vertex vertex)> Tips(IReadOnlyList<Vector2Int> loop, float minFace)
        {
            var tips = new List<(int index, Vertex vertex)>();
            int count = loop.Count;
            if (count < 4)
                return tips;
            // How far back along the wall its direction is read: far enough for a wall aslant to the grid, a run of steps.
            int run = Mathf.Max(4, Mathf.CeilToInt(minFace * 2f));
            for (int i = 0; i < count; i++)
            {
                if (loop[(i + count - 1) % count] != loop[(i + 1) % count])
                    continue;
                Vector2 tip = loop[i];
                Vector2 back = tip;
                // While the two faces run together: where they part, the wall meets another.
                for (int j = 1; j <= run && 2 * j <= count; j++)
                {
                    var before = loop[((i - j) % count + count) % count];
                    if (before != loop[(i + j) % count])
                        break;
                    back = before;
                }
                var along = tip - back;
                if (along.magnitude < minFace)
                    continue;
                tips.Add((i, new Vertex { point = tip, inward = along.normalized, turn = 180f, hole = false, area = 0f }));
            }
            return tips;
        }

        private static Vector2 Farthest(IReadOnlyList<Vector2> polygon, Vector2 from)
        {
            var far = from;
            float farthest = -1f;
            foreach (var point in polygon)
            {
                float distance = (point - from).sqrMagnitude;
                if (distance > farthest)
                {
                    farthest = distance;
                    far = point;
                }
            }
            return far;
        }

        // The vertices of a straightened loop that turn by at least `minTurn` degrees, with the faces on both sides at least
        // `minFace` long (grid units): a corner, not a step of the cells.
        public static List<Vertex> Vertices(IReadOnlyList<Vector2> polygon, float minTurn, float minFace)
        {
            var vertices = new List<Vertex>();
            int count = polygon.Count;
            if (count < 2)
                return vertices;
            float area = Area(polygon);
            if (count == 2 || Mathf.Abs(area) < 1e-3f)
                return Ends(polygon, minFace);
            bool hole = area < 0f;
            for (int i = 0; i < count; i++)
            {
                var previous = polygon[(i + count - 1) % count];
                var point = polygon[i];
                var next = polygon[(i + 1) % count];
                Vector2 into = point - previous, outOf = next - point;
                if (into.magnitude < minFace || outOf.magnitude < minFace)
                    continue;
                into.Normalize();
                outOf.Normalize();
                // Left turn (counter-clockwise) with the inside on the left: the inside is convex here.
                float cross = into.x * outOf.y - into.y * outOf.x;
                float turn = Vector2.SignedAngle(into, outOf);
                if (Mathf.Abs(turn) < minTurn)
                    continue;
                // The inside is on the left of both faces: the bisector of their left normals points into it.
                var left = Vector2.Perpendicular(into) + Vector2.Perpendicular(outOf);
                if (left.sqrMagnitude < 1e-6f)
                    left = Vector2.Perpendicular(into);
                vertices.Add(new Vertex { point = point, inward = left.normalized, turn = cross >= 0f ? Mathf.Abs(turn) : -Mathf.Abs(turn), hole = hole, area = Mathf.Abs(area), index = i });
            }
            return vertices;
        }
    }
}
