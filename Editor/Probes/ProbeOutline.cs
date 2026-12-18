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

        // A loop's turning points with the steps of the cells along an edge aslant to the grid taken out: a turn between two
        // edges one cell long next to another such turn going the other way is a step of a staircase (left, right, left, ...),
        // not a corner. A notch keeps its corners, a straight edge has none to take. Without it
        // a diagonal stairwell's or wall's edge at a room's tolerance (0.6 of a cell) kept every step, each face too short to be
        // a corner: the band had no corner at all. A tolerance raised to a whole cell straightened the room's own corners too.
        public static List<Vector2Int> Destair(IReadOnlyList<Vector2Int> loop)
        {
            var points = new List<Vector2Int>();
            int count = loop.Count;
            for (int i = 0; i < count; i++)
                if (loop[i] - loop[(i + count - 1) % count] != loop[(i + 1) % count] - loop[i])
                    points.Add(loop[i]);
            int n = points.Count;
            if (n < 6)
                return points;
            var turns = new int[n];
            for (int i = 0; i < n; i++)
            {
                Vector2Int into = points[i] - points[(i + n - 1) % n], outOf = points[(i + 1) % n] - points[i];
                turns[i] = Math.Sign(into.x * outOf.y - into.y * outOf.x);
            }
            // Both of a turn's edges one cell long; a step turns the other way from a neighbour that is such a turn too, so a
            // notch's inner turns (whose neighbours across the notch's mouth have a long edge) stay.
            var unit = new bool[n];
            for (int i = 0; i < n; i++)
                unit[i] = Unit(points[(i + n - 1) % n], points[i]) && Unit(points[i], points[(i + 1) % n]);
            var kept = new List<Vector2Int>(n);
            for (int i = 0; i < n; i++)
            {
                int previous = (i + n - 1) % n, next = (i + 1) % n;
                bool step = turns[i] != 0 && unit[i]
                    && ((unit[previous] && turns[previous] == -turns[i]) || (unit[next] && turns[next] == -turns[i]));
                if (!step)
                    kept.Add(points[i]);
            }
            return kept.Count >= 3 ? kept : points;
        }

        private static bool Unit(Vector2Int a, Vector2Int b) => Math.Abs(a.x - b.x) + Math.Abs(a.y - b.y) == 1;

        // A closed loop straightened: no point of it further than `tolerance` from the polygon left (grid units). Cut at its
        // two farthest points, each half simplified on its own.
        public static List<Vector2> Simplify(IReadOnlyList<Vector2Int> loop, float tolerance)
        {
            var points = new List<Vector2>(loop.Count);
            foreach (var point in loop)
                points.Add(point);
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
            for (int i = 0; i < points.Count; i++)
                if (keep[i])
                    result.Add(points[i]);
            // The cut's own points stay only where the outline turns there.
            for (int i = result.Count - 1; i >= 0 && result.Count > 3; i--)
            {
                var previous = result[(i + result.Count - 1) % result.Count];
                var next = result[(i + 1) % result.Count];
                if (Distance(result[i], previous, next) <= tolerance)
                    result.RemoveAt(i);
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
                vertices.Add(new Vertex { point = point, inward = left.normalized, turn = cross >= 0f ? Mathf.Abs(turn) : -Mathf.Abs(turn), hole = hole, area = Mathf.Abs(area) });
            }
            return vertices;
        }
    }
}
