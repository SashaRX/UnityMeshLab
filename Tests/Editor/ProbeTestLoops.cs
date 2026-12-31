using System;
using System.Collections.Generic;
using UnityEngine;

namespace SashaRX.MeshLab.Tests
{
    // The loops round a flat set of cells, the input of the tests of ProbeOutline. The placement walks its loops over the air's
    // floors itself (ProbeStructurePlacement).
    internal static class ProbeTestLoops
    {
        // A turn's rank at a point where loops touch, by the turn (straight, left, back, right): left first.
        private static readonly int[] TurnOrder = { 1, 0, 3, 2 };

        private static readonly Vector2Int[] Steps = { new Vector2Int(1, 0), new Vector2Int(0, 1), new Vector2Int(-1, 0), new Vector2Int(0, -1) };

        // The loops round the cells `inside` holds, each a list of grid points in order with the inside on the left; a loop
        // round the set's outside goes counter-clockwise, a loop round a hole clockwise.
        public static List<List<Vector2Int>> Of(Func<Vector2Int, bool> inside, IEnumerable<Vector2Int> cells) => Of(inside, null, cells);

        // apart: two inside cells next to one another with a wall between (null: none); the edge between them is outline
        // on both sides, a slit into the set.
        public static List<List<Vector2Int>> Of(Func<Vector2Int, bool> inside, Func<Vector2Int, Vector2Int, bool> apart, IEnumerable<Vector2Int> cells)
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
    }
}
