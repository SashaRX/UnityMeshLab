using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace SashaRX.MeshLab
{
    // The region asked for needs more cells than the limit allows: fewer zones at once, or a larger cell.
    internal sealed class ProbeGridTooLargeException : InvalidOperationException
    {
        public ProbeGridTooLargeException(string message, long cells = 0, long maxCells = 0) : base(message)
        {
            Cells = cells;
            MaxCells = maxCells;
        }

        // The cells the grid would have needed and the limit it ran into (0 when not known).
        public long Cells { get; }
        public long MaxCells { get; }
    }

    // Occupancy grid, its axes turned about the vertical by Rotation (aligned with the walls of the analysed rooms, so a
    // turned room voxelizes like an axis-aligned one). Origin and sizes are in the grid's own axes; Center and TryCell take
    // and give world positions. Layers (y) are outermost so a horizontal slice is contiguous.
    internal sealed class ProbeVoxelGrid
    {
        public const short NoArea = -1;

        public ProbeVoxelGrid(Bounds bounds, float cellSize, long maxCells) : this(bounds, Quaternion.identity, cellSize, maxCells)
        {
        }

        // localBounds: in the grid's axes (world turned back by the inverse rotation). anchor: a point of the rooms in the grid's
        // axes (their corner) that lattices over the grid (use points, wall slots) count from, instead of the region's corner.
        public ProbeVoxelGrid(Bounds localBounds, Quaternion rotation, float cellSize, long maxCells, Vector3? anchor = null)
        {
            var bounds = localBounds;
            Anchor = anchor ?? bounds.min;
            Rotation = rotation;
            Inverse = Quaternion.Inverse(rotation);
            Aligned = Quaternion.Angle(rotation, Quaternion.identity) < 1e-3f;
            CellSize = cellSize;
            Origin = bounds.min;
            SizeX = Math.Max(1, Mathf.CeilToInt(bounds.size.x / cellSize));
            SizeY = Math.Max(1, Mathf.CeilToInt(bounds.size.y / cellSize));
            SizeZ = Math.Max(1, Mathf.CeilToInt(bounds.size.z / cellSize));
            long cells = (long)SizeX * SizeY * SizeZ;
            if (cells > maxCells)
                throw new ProbeGridTooLargeException($"The rooms are too large to read at once: {SizeX}×{SizeY}×{SizeZ} cells of {cellSize:0.##} m, {cells} in all, and {maxCells} at most. Tick fewer rooms or make the "
                    + "Cell size larger (Fine-tuning).", cells, maxCells);

            Solid = new byte[cells];
            Area = new short[cells];
            Array.Fill(Area, NoArea);
        }

        // In the grid's own axes; its y is the world y (the rotation is about the vertical).
        public Vector3 Origin { get; }
        public Quaternion Rotation { get; }
        // In the grid's axes; AnchorCell is its cell.
        public Vector3 Anchor { get; }
        // The origin sits a whole number of cells from the anchor: rounding, not flooring, keeps float noise from shifting it.
        public Vector3Int AnchorCell => Vector3Int.RoundToInt((Anchor - Origin) / CellSize);
        public Quaternion Inverse { get; }
        public bool Aligned { get; }
        public float CellSize { get; }
        public int SizeX { get; }
        public int SizeY { get; }
        public int SizeZ { get; }
        public int LayerStride => SizeX * SizeZ;
        public int Count => Solid.Length;

        // ProbeGeometryClass bits of every triangle that touches the cell.
        public byte[] Solid { get; }
        // Zone of the first Architecture triangle that touched the cell, NoArea otherwise.
        public short[] Area { get; }

        public int Index(int x, int y, int z) => x + SizeX * (z + SizeZ * y);

        public void Coordinates(int index, out int x, out int y, out int z)
        {
            y = index / LayerStride;
            int rest = index - y * LayerStride;
            z = rest / SizeX;
            x = rest - z * SizeX;
        }

        public Vector3 LocalCenter(int x, int y, int z) => Origin + new Vector3((x + .5f) * CellSize, (y + .5f) * CellSize, (z + .5f) * CellSize);

        public Vector3 Center(int x, int y, int z) => Aligned ? LocalCenter(x, y, z) : Rotation * LocalCenter(x, y, z);

        public Vector3 Center(int index)
        {
            Coordinates(index, out int x, out int y, out int z);
            return Center(x, y, z);
        }

        public Vector3 ToLocal(Vector3 world) => Aligned ? world : Inverse * world;

        // A direction in the grid's axes (e.g. between two cells) in the world.
        public Vector3 ToWorldDirection(Vector3 local) => Aligned ? local : Rotation * local;

        public bool TryCell(Vector3 position, out int index)
        {
            var local = (ToLocal(position) - Origin) / CellSize;
            int x = Mathf.FloorToInt(local.x), y = Mathf.FloorToInt(local.y), z = Mathf.FloorToInt(local.z);
            bool inside = x >= 0 && y >= 0 && z >= 0 && x < SizeX && y < SizeY && z < SizeZ;
            index = inside ? Index(x, y, z) : -1;
            return inside;
        }

        public bool OnBoundary(int x, int y, int z) =>
            x == 0 || y == 0 || z == 0 || x == SizeX - 1 || y == SizeY - 1 || z == SizeZ - 1;
    }

    // Conservative rasterization: a cell is marked when the triangle overlaps its box at all (separating axis test),
    // so zero-thickness walls, door leaves and glass leave no 6-connected gaps.
    internal static class ProbeVoxelizer
    {
        private const float BoxPadding = 1e-4f;
        // From so many cells in a triangle's box on, asking its plane per row costs less than the box tests it saves.
        private const int NarrowedCells = 512;

        public static void Rasterize(ProbeVoxelGrid grid, ProbeTriangle[] triangles, IReadOnlyList<ProbeGeometrySource> sources, IReadOnlyList<short> sourceZones, CancellationToken cancel) =>
            ForEachCell(grid, triangles, cancel, (triangle, index) =>
            {
                int source = triangles[triangle].source;
                byte kind = (byte)sources[source].kind;
                grid.Solid[index] |= kind;
                if ((kind & (byte)ProbeGeometryClass.Architecture) != 0 && grid.Area[index] == ProbeVoxelGrid.NoArea)
                    grid.Area[index] = sourceZones[source];
            });

        // Marks every cell any triangle touches with 1, e.g. the player's colliders on the same grid as the visible geometry.
        public static void RasterizeMask(ProbeVoxelGrid grid, ProbeTriangle[] triangles, byte[] mask, CancellationToken cancel) =>
            ForEachCell(grid, triangles, cancel, (_, index) => mask[index] = 1);

        // Calls visit(triangle, cell) for every cell a triangle overlaps, in triangle order within a slab of layers.
        private static void ForEachCell(ProbeVoxelGrid grid, ProbeTriangle[] triangles, CancellationToken cancel, Action<int, int> visit)
        {
            // Into the grid's axes once; the box tests then stay axis-aligned.
            if (!grid.Aligned)
            {
                var local = new ProbeTriangle[triangles.Length];
                for (int i = 0; i < triangles.Length; i++)
                {
                    var t = triangles[i];
                    local[i] = new ProbeTriangle(grid.Inverse * t.a, grid.Inverse * t.b, grid.Inverse * t.c, grid.Inverse * t.normal, t.source, t.architecture);
                }
                triangles = local;
            }
            // Each slab of layers is written by exactly one worker, so cells never race and the first-area rule stays deterministic.
            int slabs = Math.Min(grid.SizeY, Environment.ProcessorCount * 4);
            var buckets = new List<int>[slabs];
            for (int i = 0; i < slabs; i++)
                buckets[i] = new List<int>();
            for (int i = 0; i < triangles.Length; i++)
            {
                // Widened by one cell: the padded box test can touch the neighbouring layer.
                var bounds = triangles[i].Bounds;
                int from = SlabOf(grid, slabs, CellOf(grid, bounds.min.y, 1) - 1);
                int to = SlabOf(grid, slabs, CellOf(grid, bounds.max.y, 1) + 1);
                for (int slab = from; slab <= to; slab++)
                    buckets[slab].Add(i);
            }

            Parallel.For(0, slabs, new ParallelOptions { CancellationToken = cancel }, slab =>
            {
                int yFrom = slab * grid.SizeY / slabs;
                int yTo = (slab + 1) * grid.SizeY / slabs - 1;
                foreach (int i in buckets[slab])
                {
                    cancel.ThrowIfCancellationRequested();
                    Cover(grid, i, triangles[i], yFrom, yTo, visit);
                }
            });
        }

        public static bool TriangleOverlapsBox(Vector3 center, float half, Vector3 a, Vector3 b, Vector3 c)
        {
            var v0 = a - center; var v1 = b - center; var v2 = c - center;
            if (Math.Min(v0.x, Math.Min(v1.x, v2.x)) > half || Math.Max(v0.x, Math.Max(v1.x, v2.x)) < -half) return false;
            if (Math.Min(v0.y, Math.Min(v1.y, v2.y)) > half || Math.Max(v0.y, Math.Max(v1.y, v2.y)) < -half) return false;
            if (Math.Min(v0.z, Math.Min(v1.z, v2.z)) > half || Math.Max(v0.z, Math.Max(v1.z, v2.z)) < -half) return false;

            var e0 = v1 - v0; var e1 = v2 - v1; var e2 = v0 - v2;
            var normal = Vector3.Cross(e0, e1);
            if (Math.Abs(Vector3.Dot(normal, v0)) > half * (Math.Abs(normal.x) + Math.Abs(normal.y) + Math.Abs(normal.z))) return false;

            return !Separated(Vector3.Cross(Vector3.right, e0), v0, v1, v2, half)
                && !Separated(Vector3.Cross(Vector3.right, e1), v0, v1, v2, half)
                && !Separated(Vector3.Cross(Vector3.right, e2), v0, v1, v2, half)
                && !Separated(Vector3.Cross(Vector3.up, e0), v0, v1, v2, half)
                && !Separated(Vector3.Cross(Vector3.up, e1), v0, v1, v2, half)
                && !Separated(Vector3.Cross(Vector3.up, e2), v0, v1, v2, half)
                && !Separated(Vector3.Cross(Vector3.forward, e0), v0, v1, v2, half)
                && !Separated(Vector3.Cross(Vector3.forward, e1), v0, v1, v2, half)
                && !Separated(Vector3.Cross(Vector3.forward, e2), v0, v1, v2, half);
        }

        private static bool Separated(Vector3 axis, Vector3 v0, Vector3 v1, Vector3 v2, float half)
        {
            float p0 = Vector3.Dot(axis, v0), p1 = Vector3.Dot(axis, v1), p2 = Vector3.Dot(axis, v2);
            float radius = half * (Math.Abs(axis.x) + Math.Abs(axis.y) + Math.Abs(axis.z));
            return Math.Min(p0, Math.Min(p1, p2)) > radius || Math.Max(p0, Math.Max(p1, p2)) < -radius;
        }

        private static void Cover(ProbeVoxelGrid grid, int triangleIndex, in ProbeTriangle triangle, int yFrom, int yTo, Action<int, int> visit)
        {
            var bounds = triangle.Bounds;
            int x0 = Clamp(CellOf(grid, bounds.min.x, 0) - 1, grid.SizeX), x1 = Clamp(CellOf(grid, bounds.max.x, 0) + 1, grid.SizeX);
            int y0 = Math.Max(yFrom, Clamp(CellOf(grid, bounds.min.y, 1) - 1, grid.SizeY)), y1 = Math.Min(yTo, Clamp(CellOf(grid, bounds.max.y, 1) + 1, grid.SizeY));
            int z0 = Clamp(CellOf(grid, bounds.min.z, 2) - 1, grid.SizeZ), z1 = Clamp(CellOf(grid, bounds.max.z, 2) + 1, grid.SizeZ);
            float half = grid.CellSize * .5f + BoxPadding;
            bool large = (long)(x1 - x0 + 1) * (y1 - y0 + 1) * (z1 - z0 + 1) >= NarrowedCells;
            var plane = large ? new RowPlane(grid, triangle, half) : default;

            for (int y = y0; y <= y1; y++)
                for (int z = z0; z <= z1; z++)
                {
                    int from = x0, to = x1;
                    if (large)
                        (from, to) = plane.Narrow(grid.LocalCenter(x0, y, z), x0, x1);
                    for (int x = from; x <= to; x++)
                    {
                        if (TriangleOverlapsBox(grid.LocalCenter(x, y, z), half, triangle.a, triangle.b, triangle.c))
                            visit(triangleIndex, grid.Index(x, y, z));
                    }
                }
        }

        // Where a triangle's plane passes a row of cells along x. A large slanted triangle (a roof, a ramp) touches a thin
        // layer of its bounding box; the cells of a row the plane stays clear of need no box test, which rejects each of them
        // by its own plane test.
        private readonly struct RowPlane
        {
            // The row's cells are taken this much wider than the box test needs, in cells: more than its rounding can add.
            private const double Slack = .25;

            private readonly Vector3 _on;
            private readonly double _x, _y, _z, _reach, _step;
            private readonly bool _usable;

            public RowPlane(ProbeVoxelGrid grid, in ProbeTriangle triangle, float half)
            {
                _on = triangle.a;
                double ux = (double)triangle.b.x - _on.x, uy = (double)triangle.b.y - _on.y, uz = (double)triangle.b.z - _on.z;
                double vx = (double)triangle.c.x - _on.x, vy = (double)triangle.c.y - _on.y, vz = (double)triangle.c.z - _on.z;
                _x = uy * vz - uz * vy;
                _y = uz * vx - ux * vz;
                _z = ux * vy - uy * vx;
                double normal = Math.Abs(_x) + Math.Abs(_y) + Math.Abs(_z);
                _reach = (half + Slack * grid.CellSize) * normal;
                _step = _x * grid.CellSize;

                // The box test takes the normal from floats, at each cell anew. On a sliver of a triangle that normal is mostly
                // rounding and may accept a cell away from the plane: there every cell is asked, as the box test alone would.
                var bounds = triangle.Bounds;
                double extent = Largest(bounds.max - bounds.min) + 2.0 * grid.CellSize;
                double far = Math.Max(Largest(bounds.min), Largest(bounds.max)) + extent;
                _usable = 1e-5 * extent * extent * extent + 1e-6 * far * normal < Slack * grid.CellSize * normal;
            }

            // Of the cells first..last those the plane can touch (none: the end before the start); centre is the first one's.
            public (int from, int to) Narrow(Vector3 centre, int first, int last)
            {
                if (!_usable)
                    return (first, last);
                double away = _x * ((double)centre.x - _on.x) + _y * ((double)centre.y - _on.y) + _z * ((double)centre.z - _on.z);
                // The plane runs along the row: all of it or nothing.
                if (Math.Abs(_step) <= 1e-9 * _reach)
                    return Math.Abs(away) > _reach ? (first, first - 1) : (first, last);
                double one = (-_reach - away) / _step, other = (_reach - away) / _step;
                double from = Math.Max(0.0, Math.Ceiling(Math.Min(one, other)));
                double to = Math.Min(last - first, Math.Floor(Math.Max(one, other)));
                return from > to ? (first, first - 1) : (first + (int)from, first + (int)to);
            }

            private static double Largest(Vector3 v) => Math.Max(Math.Abs(v.x), Math.Max(Math.Abs(v.y), Math.Abs(v.z)));
        }

        private static int CellOf(ProbeVoxelGrid grid, float value, int axis) => Mathf.FloorToInt((value - grid.Origin[axis]) / grid.CellSize);

        private static int SlabOf(ProbeVoxelGrid grid, int slabs, int layer) =>
            ((Clamp(layer, grid.SizeY) + 1) * slabs - 1) / grid.SizeY;

        private static int Clamp(int value, int size) => Math.Max(0, Math.Min(size - 1, value));
    }
}
