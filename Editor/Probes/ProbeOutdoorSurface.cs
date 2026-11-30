using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    // An open space is too large for the interiors' 5 cm voxels: it is read as columns, each with the places a player can stand
    // at (a floor and the free height over it), found by rays through the colliders that stop the player.
    internal sealed class ProbeOutdoorSettings
    {
        // Side of a column. One ray per column: an obstacle thinner than this can be missed.
        public float ColumnSize = .5f;
        public float PoseHeight = 1.7f;
        public float StepHeight = .4f;
        // Steepest ground the player stands on, degrees from the horizontal.
        public float MaxSlope = 45f;
        // A NavMesh triangle marks the floor of its column within this height of it.
        public float NavMeshReach = 1f;
        public long MaxColumns = 4_000_000;

        // The base lattice: one node every GridStep, a probe low over the ground and one above it.
        public float GridStep = 8f;
        public float LowHeight = .5f;
        public float HighHeight = 2.5f;
        public float MinClearance = .15f;
        // The two probes of a node closer than this (under a low ceiling) are one probe.
        public float MinLayerGap = .5f;
        // Floors of one lattice cell further apart than this in height are different levels (a bridge over a road): each gets
        // its own probes.
        public float LevelGap = 2f;
    }

    internal struct ProbeOutdoorSpan
    {
        public float floor;
        // Underside of whatever is over the floor; infinity under the sky.
        public float ceiling;
        public Vector3 normal;
        public bool reachable;
        // Inside a room the interior calculation covers: walked through, given no probes here.
        public bool interior;
    }

    internal sealed class ProbeOutdoorSurface
    {
        // Rays skip this much under a hit, so a surface is not hit twice.
        private const float Skip = .001f;
        private const int MaxHitsPerColumn = 64;

        public ProbeBox Region { get; private set; }
        public float ColumnSize { get; private set; }
        public int SizeX { get; private set; }
        public int SizeZ { get; private set; }
        // Spans of column i are Spans[Start[i]] .. Spans[Start[i + 1] - 1], top first.
        public int[] Start { get; private set; }
        public ProbeOutdoorSpan[] Spans { get; private set; }
        // False when no NavMesh triangle marked a floor: every floor then counts as reachable.
        public bool Seeded { get; private set; }
        public int ReachableCount { get; private set; }
        public List<string> Notes { get; } = new List<string>();

        private float _originX, _originZ;

        public int ColumnCount => SizeX * SizeZ;

        // Columns stand on the world's multiples of the column size, so two regions side by side read the same places.
        public Vector3 ColumnCenter(int column) => new Vector3(_originX + column % SizeX * ColumnSize, 0f, _originZ + column / SizeX * ColumnSize);

        public int ColumnAt(Vector3 point)
        {
            int x = Mathf.RoundToInt((point.x - _originX) / ColumnSize);
            int z = Mathf.RoundToInt((point.z - _originZ) / ColumnSize);
            return x < 0 || z < 0 || x >= SizeX || z >= SizeZ ? -1 : z * SizeX + x;
        }

        // The span of the point's column whose floor is nearest to the point's height.
        public int SpanAt(Vector3 point, float reach)
        {
            int column = ColumnAt(point);
            if (column < 0)
                return -1;
            int best = -1;
            float bestDistance = reach;
            for (int i = Start[column]; i < Start[column + 1]; i++)
            {
                float distance = Mathf.Abs(Spans[i].floor - point.y);
                if (distance <= bestDistance)
                {
                    bestDistance = distance;
                    best = i;
                }
            }
            return best;
        }

        // colliders: what stops the player. navMesh: the walkable surface as its author baked it (may be empty).
        // interiors: boxes of the rooms calculated as interiors.
        public static ProbeOutdoorSurface Build(ProbeGeometryIndex colliders, ProbeBox region, IReadOnlyList<ProbeTriangle> navMesh,
            IReadOnlyList<ProbeBox> interiors, ProbeOutdoorSettings settings, CancellationToken cancel)
        {
            float size = settings.ColumnSize;
            var surface = new ProbeOutdoorSurface { Region = region, ColumnSize = size };
            surface._originX = Mathf.Ceil(region.min.x / size) * size;
            surface._originZ = Mathf.Ceil(region.min.z / size) * size;
            surface.SizeX = Mathf.Max(0, Mathf.FloorToInt((region.max.x - surface._originX) / size) + 1);
            surface.SizeZ = Mathf.Max(0, Mathf.FloorToInt((region.max.z - surface._originZ) / size) + 1);
            long columns = (long)surface.SizeX * surface.SizeZ;
            if (columns > settings.MaxColumns)
                throw new InvalidOperationException($"The region takes {columns} columns, over the limit of {settings.MaxColumns}: make it smaller or the columns larger.");

            surface.Cast(colliders, interiors, settings, cancel);
            surface.Reach(navMesh, settings, cancel);
            return surface;
        }

        private void Cast(ProbeGeometryIndex colliders, IReadOnlyList<ProbeBox> interiors, ProbeOutdoorSettings settings, CancellationToken cancel)
        {
            float minUp = Mathf.Cos(settings.MaxSlope * Mathf.Deg2Rad) - 1e-4f;
            float top = Region.max.y + 1f, bottom = Region.min.y - 1f;
            var spans = new List<ProbeOutdoorSpan>();
            Start = new int[ColumnCount + 1];
            for (int column = 0; column < ColumnCount; column++)
            {
                if (column % SizeX == 0)
                    cancel.ThrowIfCancellationRequested();
                Start[column] = spans.Count;
                var center = ColumnCenter(column);
                float from = top, ceiling = float.PositiveInfinity;
                for (int hits = 0; hits < MaxHitsPerColumn && from > bottom; hits++)
                {
                    if (!colliders.Ray(new Vector3(center.x, from, center.z), Vector3.down, from - bottom, out var hit))
                        break;
                    float y = hit.point.y;
                    if (hit.normal.y >= minUp && ceiling - y >= settings.PoseHeight)
                        spans.Add(new ProbeOutdoorSpan { floor = y, ceiling = ceiling, normal = hit.normal, interior = Inside(interiors, new Vector3(center.x, y + .1f, center.z)) });
                    ceiling = y;
                    from = y - Skip;
                }
            }
            Start[ColumnCount] = spans.Count;
            Spans = spans.ToArray();
        }

        private static bool Inside(IReadOnlyList<ProbeBox> boxes, Vector3 point)
        {
            if (boxes == null)
                return false;
            for (int i = 0; i < boxes.Count; i++)
                if (boxes[i].ContainsXZ(point) && point.y >= boxes[i].min.y && point.y <= boxes[i].max.y)
                    return true;
            return false;
        }

        private void Reach(IReadOnlyList<ProbeTriangle> navMesh, ProbeOutdoorSettings settings, CancellationToken cancel)
        {
            var queue = new Queue<int>();
            if (navMesh != null)
                foreach (var triangle in navMesh)
                    Seed(triangle, settings.NavMeshReach, queue);
            cancel.ThrowIfCancellationRequested();

            Seeded = queue.Count > 0;
            if (!Seeded)
            {
                for (int i = 0; i < Spans.Length; i++)
                    Spans[i].reachable = true;
                ReachableCount = Spans.Length;
                if (Spans.Length > 0)
                    Notes.Add("No NavMesh in the region: every place with room to stand counts as reachable, roofs included.");
                return;
            }

            var columnOf = new int[Spans.Length];
            for (int column = 0; column < ColumnCount; column++)
                for (int i = Start[column]; i < Start[column + 1]; i++)
                    columnOf[i] = column;

            ReachableCount = queue.Count;
            int steps = 0;
            while (queue.Count > 0)
            {
                if ((++steps & 0xFFF) == 0)
                    cancel.ThrowIfCancellationRequested();
                int span = queue.Dequeue();
                int column = columnOf[span], x = column % SizeX, z = column / SizeX;
                if (x > 0) Spread(span, column - 1, -ColumnSize, 0f, settings, queue);
                if (x < SizeX - 1) Spread(span, column + 1, ColumnSize, 0f, settings, queue);
                if (z > 0) Spread(span, column - SizeX, 0f, -ColumnSize, settings, queue);
                if (z < SizeZ - 1) Spread(span, column + SizeX, 0f, ColumnSize, settings, queue);
            }
        }

        // Marks the floors under a NavMesh triangle, by the columns whose centre it covers.
        private void Seed(ProbeTriangle triangle, float reach, Queue<int> queue)
        {
            var box = triangle.Bounds;
            int x0 = Mathf.Max(0, Mathf.CeilToInt((box.min.x - _originX) / ColumnSize)), x1 = Mathf.Min(SizeX - 1, Mathf.FloorToInt((box.max.x - _originX) / ColumnSize));
            int z0 = Mathf.Max(0, Mathf.CeilToInt((box.min.z - _originZ) / ColumnSize)), z1 = Mathf.Min(SizeZ - 1, Mathf.FloorToInt((box.max.z - _originZ) / ColumnSize));
            float area = Cross(triangle.b - triangle.a, triangle.c - triangle.a);
            if (Mathf.Abs(area) < 1e-9f)
                return;
            for (int z = z0; z <= z1; z++)
                for (int x = x0; x <= x1; x++)
                {
                    var p = new Vector3(_originX + x * ColumnSize, 0f, _originZ + z * ColumnSize);
                    float u = Cross(triangle.b - p, triangle.c - p) / area, v = Cross(triangle.c - p, triangle.a - p) / area, w = 1f - u - v;
                    if (u < 0f || v < 0f || w < 0f)
                        continue;
                    p.y = triangle.a.y * u + triangle.b.y * v + triangle.c.y * w;
                    int span = SpanAt(p, reach);
                    if (span < 0 || Spans[span].reachable)
                        continue;
                    Spans[span].reachable = true;
                    queue.Enqueue(span);
                }
        }

        private static float Cross(Vector3 a, Vector3 b) => a.z * b.x - a.x * b.z;

        // A step from one floor to the next column's: the height may differ from where the slope of either floor leads by the
        // step height, and the two must share room to stand.
        private void Spread(int from, int column, float dx, float dz, ProbeOutdoorSettings settings, Queue<int> queue)
        {
            var a = Spans[from];
            for (int i = Start[column]; i < Start[column + 1]; i++)
            {
                var b = Spans[i];
                if (b.reachable)
                    continue;
                float rise = b.floor - a.floor;
                float bySlopeA = -(a.normal.x * dx + a.normal.z * dz) / a.normal.y, bySlopeB = -(b.normal.x * dx + b.normal.z * dz) / b.normal.y;
                if (Mathf.Min(Mathf.Abs(rise - bySlopeA), Mathf.Abs(rise - bySlopeB)) > settings.StepHeight)
                    continue;
                if (Mathf.Min(a.ceiling, b.ceiling) - Mathf.Max(a.floor, b.floor) < settings.PoseHeight)
                    continue;
                Spans[i].reachable = true;
                ReachableCount++;
                queue.Enqueue(i);
            }
        }
    }
}
