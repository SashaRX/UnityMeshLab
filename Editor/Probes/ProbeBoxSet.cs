// ProbeBoxSet.cs — boxes asked which of them hold a point, many points over: the boxes filed by the cells of a grid
// their footprints reach, so a point is tested against the boxes of its own cell and not against every box (a draft of
// thousands of probes against the boxes of every room of a level was seconds of the editor's main thread).

using System.Collections.Generic;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal sealed class ProbeBoxSet
    {
        // The side of a cell: about a room.
        private const float CellSize = 8f;
        // A box over more cells than this (a level's box) is asked of every point instead of filed under each.
        private const int MaxCells = 1024;

        private readonly IReadOnlyList<ProbeTurnedBox> _boxes;
        private readonly Dictionary<Vector2Int, List<int>> _cells = new Dictionary<Vector2Int, List<int>>(GridKeyComparer.Cell2);
        private readonly List<int> _everywhere = new List<int>();

        public ProbeBoxSet(IReadOnlyList<ProbeTurnedBox> boxes)
        {
            _boxes = boxes;
            for (int index = 0; index < boxes.Count; index++)
                File(index);
        }

        public int Count => _boxes.Count;

        private static int Cell(float value) => Mathf.FloorToInt(value / CellSize);

        private void File(int index)
        {
            var box = _boxes[index];
            var half = box.Extents;
            // A turned box's footprint is within the circle around its corners.
            float reachX = half.x, reachZ = half.z;
            if (box.Turned)
                reachX = reachZ = Mathf.Sqrt(half.x * half.x + half.z * half.z);
            float fromX = box.center.x - reachX, toX = box.center.x + reachX, fromZ = box.center.z - reachZ, toZ = box.center.z + reachZ;
            // A box with no finite place, or over too many cells, is asked of every point.
            bool finite = !float.IsNaN(fromX + toX + fromZ + toZ) && !float.IsInfinity(fromX + toX + fromZ + toZ);
            if (!finite || ((double)toX - fromX) / CellSize + 1.0 > MaxCells || ((double)toZ - fromZ) / CellSize + 1.0 > MaxCells)
            {
                _everywhere.Add(index);
                return;
            }
            int x0 = Cell(fromX), x1 = Cell(toX), z0 = Cell(fromZ), z1 = Cell(toZ);
            if ((long)(x1 - x0 + 1) * (z1 - z0 + 1) > MaxCells)
            {
                _everywhere.Add(index);
                return;
            }
            for (int x = x0; x <= x1; x++)
                for (int z = z0; z <= z1; z++)
                {
                    var cell = new Vector2Int(x, z);
                    if (!_cells.TryGetValue(cell, out var list))
                        _cells[cell] = list = new List<int>();
                    list.Add(index);
                }
        }

        private List<int> CellOf(Vector3 point) =>
            _cells.TryGetValue(new Vector2Int(Cell(point.x), Cell(point.z)), out var list) ? list : null;

        /// <summary>Whether a box holds the point.</summary>
        public bool Any(Vector3 point) => First(point) >= 0;

        /// <summary>The first box, in the order given, that holds the point; -1: none.</summary>
        public int First(Vector3 point)
        {
            int first = FirstOf(_everywhere, point);
            int inCell = FirstOf(CellOf(point), point);
            if (first < 0)
                return inCell;
            return inCell >= 0 && inCell < first ? inCell : first;
        }

        // Both lists hold their boxes in rising order.
        private int FirstOf(List<int> indices, Vector3 point)
        {
            if (indices == null)
                return -1;
            foreach (int index in indices)
                if (_boxes[index].Contains(point))
                    return index;
            return -1;
        }

        /// <summary>Every box that holds the point, added to <paramref name="into"/> (in no order across the two lists).</summary>
        public void All(Vector3 point, List<int> into)
        {
            Holding(_everywhere, point, into);
            Holding(CellOf(point), point, into);
        }

        private void Holding(List<int> indices, Vector3 point, List<int> into)
        {
            if (indices == null)
                return;
            foreach (int index in indices)
                if (_boxes[index].Contains(point))
                    into.Add(index);
        }
    }
}
