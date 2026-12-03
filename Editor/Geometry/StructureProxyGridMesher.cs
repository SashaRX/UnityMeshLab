using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>Bounded two-dimensional occupancy only; never a three-dimensional voxel hull.</summary>
    internal sealed class StructureProxyGridMesher
    {
        internal sealed class Output
        {
            internal readonly List<Vector3> Positions = new List<Vector3>();
            internal readonly List<int> Indices = new List<int>();
            internal readonly List<string> PatchIds = new List<string>();
        }

        readonly int width, height;
        readonly float step, originX, originY;
        readonly bool[] occupied;
        internal int FilledHoles { get; private set; }
        internal int RemovedComponents { get; private set; }
        internal int OccupiedCount { get; private set; }
        internal int InteriorRetopologyWork { get; private set; }
        internal int InteriorRetopologyRemovedVertices { get; private set; }
        internal bool InteriorRetopologyAttempted { get; private set; }
        internal int OriginalBoundaryVertices { get; private set; }
        internal int SimplifiedBoundaryVertices { get; private set; }
        internal readonly List<float> RemainingEnclosedHoleAreas = new List<float>();

        StructureProxyGridMesher(int width, int height, float step, float originX, float originY)
        {
            this.width = width; this.height = height; this.step = step;
            this.originX = originX; this.originY = originY;
            occupied = new bool[checked(width * height)];
        }

        internal static StructureProxyGridMesher Rasterize(StructureProxyBuilder.Patch patch,
            StructureProxySettings settings, ref long totalCells, CancellationToken token)
        {
            var min = new Vector2(float.MaxValue, float.MaxValue);
            var max = new Vector2(float.MinValue, float.MinValue);
            foreach (var f in patch.Faces) foreach (var p in new[] { f.A, f.B, f.C })
            {
                var q = Project(p, patch); min = Vector2.Min(min, q); max = Vector2.Max(max, q);
            }
            // One empty cell of padding, plus room for a closing to grow before it shrinks.
            int pad = 1 + ClosingRadius(settings.MaximumGapWidth, settings.CellSize);
            double x0 = Math.Floor((double)min.x / settings.CellSize) - pad;
            double y0 = Math.Floor((double)min.y / settings.CellSize) - pad;
            double w = Math.Ceiling((double)max.x / settings.CellSize) - x0 + pad;
            double h = Math.Ceiling((double)max.y / settings.CellSize) - y0 + pad;
            if (w < 1 || h < 1 || w > int.MaxValue || h > int.MaxValue || w * h > settings.MaxGridCells ||
                w * h + totalCells > settings.MaxTotalGridCells)
                throw new InvalidOperationException(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "Planar occupancy limit exceeded ({0}). Patch={1}; normal={2}; projectedMin={3}; projectedMax={4}; width={5:R}; height={6:R}; requestedCells={7:R}; consumedCells={8}; faces={9}; perPatchLimit={10}; aggregateLimit={11}. No partial candidate published.",
                    w * h > settings.MaxGridCells ? "per-patch" : "aggregate", patch.Report.Id, patch.Normal,
                    min, max, w, h, w * h, totalCells, patch.Faces.Count, settings.MaxGridCells, settings.MaxTotalGridCells));
            int width = (int)w, height = (int)h; totalCells += (long)width * height;
            var grid = new StructureProxyGridMesher(width, height, settings.CellSize,
                (float)(x0 * settings.CellSize), (float)(y0 * settings.CellSize));
            foreach (var face in patch.Faces)
            {
                token.ThrowIfCancellationRequested();
                grid.RasterizeTriangle(Project(face.A, patch), Project(face.B, patch), Project(face.C, patch), token);
            }
            return grid;
        }

        // A split is permitted only across a full empty projected band. Connected rings and
        // nested islands therefore stay in one domain. No triangle is cut or approximated here.
        // Two bounded sorting passes avoid recursive splitting's pathological quadratic work.
        internal static List<StructureProxyBuilder.Patch> PartitionEmptyBands(StructureProxyBuilder.Patch patch,
            StructureProxySettings settings, CancellationToken token)
        {
            var domains = new List<StructureProxyBuilder.Patch> { patch };
            for (int axis = 0; axis < 2; ++axis)
            {
                var next = new List<StructureProxyBuilder.Patch>();
                foreach (var domain in domains)
                {
                    var intervals = new List<(double min, double max, StructureProxyBuilder.Face face)>();
                    foreach (var face in domain.Faces)
                    {
                        token.ThrowIfCancellationRequested();
                        var a = Project(face.A, patch); var b = Project(face.B, patch); var c = Project(face.C, patch);
                        double min = Math.Min(a[axis], Math.Min(b[axis], c[axis]));
                        double max = Math.Max(a[axis], Math.Max(b[axis], c[axis]));
                        // Integer grid alignment matches Rasterize. Padding exceeds diagonal
                        // connectivity and the numerical inside-triangle tolerance.
                        intervals.Add((Math.Floor(min / settings.CellSize) - 2,
                            Math.Ceiling(max / settings.CellSize) + 2, face));
                    }
                    intervals.Sort((a, b) => { int order = a.min.CompareTo(b.min); return order != 0 ? order : a.face.SourceIndex.CompareTo(b.face.SourceIndex); });
                    StructureProxyBuilder.Patch current = null; double end = double.NegativeInfinity;
                    foreach (var interval in intervals)
                    {
                        token.ThrowIfCancellationRequested();
                        if (current == null || interval.min > end)
                        {
                            current = new StructureProxyBuilder.Patch { Normal = patch.Normal, Distance = patch.Distance, U = patch.U, V = patch.V };
                            current.Report.Id = patch.Report.Id;
                            next.Add(current); end = interval.max;
                        }
                        else end = Math.Max(end, interval.max);
                        current.Faces.Add(interval.face);
                    }
                }
                domains = next;
            }
            return domains;
        }

        static Vector2 Project(Vector3 p, StructureProxyBuilder.Patch patch) =>
            new Vector2(Vector3.Dot(p, patch.U), Vector3.Dot(p, patch.V));
        static float Cross(Vector2 a, Vector2 b) => a.x * b.y - a.y * b.x;

        void RasterizeTriangle(Vector2 a, Vector2 b, Vector2 c, CancellationToken token)
        {
            int left = Mathf.Clamp(Mathf.FloorToInt((Mathf.Min(a.x, Mathf.Min(b.x, c.x)) - originX) / step), 0, width - 1);
            int right = Mathf.Clamp(Mathf.CeilToInt((Mathf.Max(a.x, Mathf.Max(b.x, c.x)) - originX) / step), 0, width - 1);
            int bottom = Mathf.Clamp(Mathf.FloorToInt((Mathf.Min(a.y, Mathf.Min(b.y, c.y)) - originY) / step), 0, height - 1);
            int top = Mathf.Clamp(Mathf.CeilToInt((Mathf.Max(a.y, Mathf.Max(b.y, c.y)) - originY) / step), 0, height - 1);
            for (int y = bottom; y <= top; ++y)
            {
                token.ThrowIfCancellationRequested();
                for (int x = left; x <= right; ++x)
                {
                    var p = new Vector2(originX + (x + .5f) * step, originY + (y + .5f) * step);
                    if (Cross(b - a, p - a) >= -1e-7f && Cross(c - b, p - b) >= -1e-7f && Cross(a - c, p - c) >= -1e-7f)
                        occupied[y * width + x] = true;
                }
            }
        }

        internal void ApplyPolicy(StructureProxyBuilder.Patch patch, StructureProxySettings settings, CancellationToken token)
        {
            var protection = new bool[occupied.Length];
            var boundaryProtection = new bool[occupied.Length];
            for (int i = 0; i < protection.Length; ++i)
            {
                if ((i & 1023) == 0) token.ThrowIfCancellationRequested();
                if (settings.Regions.Length == 0) continue;
                int x = i % width, y = i / width;
                var center = World(x + .5f, y + .5f, 0, patch);
                var extent = (Abs(patch.U) + Abs(patch.V)) * (step * .5f) + Abs(patch.Normal) * settings.PlaneDistanceTolerance;
                var cell = new Bounds(center, extent * 2);
                foreach (var region in settings.Regions)
                    if (region.Bounds.Intersects(cell))
                    {
                        if (region.ProtectOpenings) protection[i] = true;
                        if (region.ProtectOpenings || region.ProtectBoundary) boundaryProtection[i] = true;
                    }
            }
            // Closing and opening both move exterior contours, so both keep every protected cell.
            int close = ClosingRadius(settings.MaximumGapWidth, step), open = OpeningRadius(settings.MinimumFeatureWidth, step);
            if (close > 0) { Morph(close, true, boundaryProtection, token); Morph(close, false, boundaryProtection, token); }
            if (open > 0) { Morph(open, false, boundaryProtection, token); Morph(open, true, boundaryProtection, token); }
            if (settings.MinimumComponentArea > 0)
                ApplyComponents(true, boundaryProtection, settings, token);
            if (settings.FillSmallHoles && settings.MaximumHoleArea > 0 && settings.MaximumHoleDiameter > 0)
                ApplyComponents(false, protection, settings, token);
            foreach (bool cell in occupied) if (cell) ++OccupiedCount;
        }

        // Half the structuring square, in cells. A (2r+1)-cell closing bridges gaps of at most
        // 2r cells and an opening removes features of at most 2r cells, so neither may exceed
        // the requested width; a width too small to change a cell gives 0. The radius is also
        // capped by the grid, beyond which a larger square changes nothing.
        internal static int ClosingRadius(float width, float step) =>
            width > 0 ? Math.Min(MaxRadius, (int)Math.Floor(width / step * .5f)) : 0;
        internal static int OpeningRadius(float width, float step) =>
            width > step ? Math.Min(MaxRadius, (int)Math.Floor((width / step - 1) * .5f)) : 0;
        const int MaxRadius = 1 << 20;

        // Separable square dilation (grow) or erosion (shrink) by r cells with a sliding count
        // per row and column, so the cost does not depend on r; protected cells keep their
        // state. Cells outside the grid count as empty.
        void Morph(int r, bool grow, bool[] protection, CancellationToken token)
        {
            var source = (bool[])occupied.Clone(); var row = new bool[occupied.Length];
            for (int pass = 0; pass < 2; ++pass)
            {
                var input = pass == 0 ? source : row; var output = pass == 0 ? row : occupied;
                int lines = pass == 0 ? height : width, length = pass == 0 ? width : height;
                int stride = pass == 0 ? 1 : width;
                for (int line = 0; line < lines; ++line)
                {
                    if ((line & 63) == 0) token.ThrowIfCancellationRequested();
                    int start = pass == 0 ? line * width : line;
                    // Occupied cells in the window [k - r, k + r], clipped to the line.
                    int count = 0;
                    for (int k = 0; k <= Math.Min(r, length - 1); ++k) if (input[start + k * stride]) ++count;
                    for (int k = 0; k < length; ++k)
                    {
                        int window = Math.Min(k + r, length - 1) - Math.Max(k - r, 0) + 1;
                        bool outside = k - r < 0 || k + r >= length;
                        output[start + k * stride] = grow ? count > 0 : count == window && !outside;
                        int enter = k + r + 1, leave = k - r;
                        if (enter < length && input[start + enter * stride]) ++count;
                        if (leave >= 0 && input[start + leave * stride]) --count;
                    }
                }
            }
            for (int i = 0; i < occupied.Length; ++i) if (protection[i]) occupied[i] = source[i];
        }

        static Vector3 Abs(Vector3 p) => new Vector3(Mathf.Abs(p.x), Mathf.Abs(p.y), Mathf.Abs(p.z));

        void ApplyComponents(bool solid, bool[] protection, StructureProxySettings settings, CancellationToken token)
        {
            var seen = new bool[occupied.Length]; var queue = new List<int>();
            for (int seed = 0; seed < occupied.Length; ++seed)
            {
                if ((seed & 1023) == 0) token.ThrowIfCancellationRequested();
                if (seen[seed] || occupied[seed] != solid) continue;
                queue.Clear(); queue.Add(seed); seen[seed] = true;
                int minX = width, minY = height, maxX = 0, maxY = 0;
                bool border = false, protect = false;
                for (int cursor = 0; cursor < queue.Count; ++cursor)
                {
                    if ((cursor & 1023) == 0) token.ThrowIfCancellationRequested();
                    int cell = queue[cursor], x = cell % width, y = cell / width;
                    minX = Math.Min(minX, x); minY = Math.Min(minY, y); maxX = Math.Max(maxX, x); maxY = Math.Max(maxY, y);
                    border |= x == 0 || y == 0 || x == width - 1 || y == height - 1; protect |= protection[cell];
                    for (int dy = -1; dy <= 1; ++dy) for (int dx = -1; dx <= 1; ++dx)
                    {
                        // Empty space uses eight-neighbour connectivity: diagonal escape routes stay open.
                        if ((dx == 0 && dy == 0) || (solid && dx != 0 && dy != 0)) continue;
                        int nx = x + dx, ny = y + dy;
                        if (nx < 0 || ny < 0 || nx >= width || ny >= height) continue;
                        int next = ny * width + nx;
                        if (seen[next] || occupied[next] != solid) continue;
                        seen[next] = true; queue.Add(next);
                    }
                }
                double area = queue.Count * (double)step * step;
                double diameter = Math.Sqrt((maxX - minX + 1.0) * (maxX - minX + 1.0) + (maxY - minY + 1.0) * (maxY - minY + 1.0)) * step;
                bool change = !protect && (solid ? area < settings.MinimumComponentArea :
                    !border && area <= settings.MaximumHoleArea && diameter <= settings.MaximumHoleDiameter);
                if (!change)
                {
                    if (!solid && !border) RemainingEnclosedHoleAreas.Add((float)area);
                    continue;
                }
                foreach (int cell in queue) occupied[cell] = !solid;
                if (solid) ++RemovedComponents; else ++FilledHoles;
            }
        }

        struct Rect
        {
            internal int X0, Y0, X1, Y1;
        }

        List<Rect> Rectangles(CancellationToken token)
        {
            var used = new bool[occupied.Length]; var result = new List<Rect>();
            for (int y = 0; y < height; ++y) for (int x = 0; x < width; ++x)
            {
                if ((x & 1023) == 0) token.ThrowIfCancellationRequested();
                if (!At(x, y) || used[y * width + x]) continue;
                int right = x + 1;
                while (right < width && At(right, y) && !used[y * width + right]) ++right;
                int top = y + 1;
                while (top < height)
                {
                    bool full = true;
                    for (int column = x; column < right; ++column)
                        if (!At(column, top) || used[top * width + column]) { full = false; break; }
                    if (!full) break; ++top;
                }
                for (int row = y; row < top; ++row) for (int column = x; column < right; ++column) used[row * width + column] = true;
                result.Add(new Rect { X0 = x, Y0 = y, X1 = right, Y1 = top });
            }
            return result;
        }

        bool At(int x, int y) => x >= 0 && y >= 0 && x < width && y < height && occupied[y * width + x];
        Vector3 World(float x, float y, float depth, StructureProxyBuilder.Patch patch) =>
            patch.U * (originX + x * step) + patch.V * (originY + y * step) + patch.Normal * (patch.Distance + depth);

        internal void Emit(StructureProxyBuilder.Patch patch, StructureProxySettings settings, Output output, CancellationToken token,
            int maximumInteriorRetopologyWork = 0)
        {
            InteriorRetopologyWork = InteriorRetopologyRemovedVertices = 0; InteriorRetopologyAttempted = false;
            Func<Vector2Int, Vector2Int, bool> protectedEdge = (a, b) =>
            {
                var pa = World(a.x, a.y, 0, patch); var pb = World(b.x, b.y, 0, patch);
                var bounds = new Bounds((pa + pb) * .5f, Abs(pa - pb) + Abs(patch.Normal) * (2 * settings.PlaneDistanceTolerance));
                foreach (var region in settings.Regions) if ((region.ProtectOpenings || region.ProtectBoundary) && region.Bounds.Intersects(bounds)) return true;
                return false;
            };
            StructureProxyContours.Result mesh;
            try
            {
                mesh = StructureProxyContours.Build(occupied, width, height, settings.ContourTolerance / step,
                    protectedEdge, settings.MaxPlaneComparisons, token);
            }
            catch (InvalidOperationException exception)
            {
                double sourceArea = 0; foreach (var face in patch.Faces) sourceArea += face.Area;
                throw new InvalidOperationException(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "{0} Plane={1}; faces={2}; sourceArea={3:R}; grid={4}x{5}; origin=({6:R},{7:R}); step={8:R}; occupied={9}; contourTolerance={10:R}.",
                    exception.Message, patch.Report.Id, patch.Faces.Count, sourceArea, width, height,
                    originX, originY, step, OccupiedCount, settings.ContourTolerance), exception);
            }
            OriginalBoundaryVertices = mesh.OriginalVertices; SimplifiedBoundaryVertices = mesh.SimplifiedVertices;
            int offset = output.Positions.Count, count = mesh.Positions.Count;
            var world = new List<Vector3>(count);
            foreach (var p in mesh.Positions) world.Add(World(p.x, p.y, 0, patch));
            if (maximumInteriorRetopologyWork > 0 && settings.ExtrusionDepth == 0)
            {
                InteriorRetopologyAttempted = true;
                bool reduced = StructureProxyRasterInteriorRetopology.TryReduce(mesh.Positions, world, mesh.Indices,
                    patch.Normal, settings.PlaneAngleDegrees, maximumInteriorRetopologyWork, token,
                    out var replacement, out int removed, out int work);
                InteriorRetopologyWork = work;
                if (reduced)
                {
                    mesh.Indices.Clear(); mesh.Indices.AddRange(replacement);
                    InteriorRetopologyRemovedVertices = removed;
                }
            }
            token.ThrowIfCancellationRequested();
            output.Positions.AddRange(world);
            if (settings.ExtrusionDepth > 0) foreach (var p in mesh.Positions) output.Positions.Add(World(p.x, p.y, -settings.ExtrusionDepth, patch));
            var edges = new Dictionary<(int, int), (int a, int b, int count)>();
            for (int i = 0; i < mesh.Indices.Count; i += 3)
            {
                token.ThrowIfCancellationRequested(); int a = mesh.Indices[i], b = mesh.Indices[i + 1], c = mesh.Indices[i + 2];
                Triangle(offset + a, offset + b, offset + c, patch, output);
                if (settings.ExtrusionDepth <= 0) continue;
                Triangle(offset + count + a, offset + count + c, offset + count + b, patch, output);
                for (int edge = 0; edge < 3; ++edge)
                {
                    int x = mesh.Indices[i + edge], y = mesh.Indices[i + (edge + 1) % 3]; var key = (Math.Min(x, y), Math.Max(x, y));
                    if (edges.TryGetValue(key, out var prior))
                    {
                        if (prior.count != 1 || prior.a != y || prior.b != x) throw new InvalidOperationException("Nonmanifold contour cap edge.");
                        edges[key] = (prior.a, prior.b, 2);
                    }
                    else edges.Add(key, (x, y, 1));
                }
            }
            if (settings.ExtrusionDepth <= 0) return;
            foreach (var edge in edges.Values)
            {
                if (edge.count != 1) continue;
                int a = offset + edge.a, b = offset + edge.b;
                Triangle(a, a + count, b + count, patch, output); Triangle(a, b + count, b, patch, output);
            }
        }

        // Kept only as an uncalled historical implementation, never a quality fallback.
        void EmitRectanglesDiagnostic(StructureProxyBuilder.Patch patch, StructureProxySettings settings, Output output, CancellationToken token)
        {
            var rectangles = Rectangles(token); var corners = new HashSet<Vector2Int>();
            foreach (var r in rectangles)
            {
                corners.Add(new Vector2Int(r.X0, r.Y0)); corners.Add(new Vector2Int(r.X1, r.Y0));
                corners.Add(new Vector2Int(r.X1, r.Y1)); corners.Add(new Vector2Int(r.X0, r.Y1));
            }
            var vertices = new Dictionary<(int, int, bool), int>(); long comparisons = 0;
            foreach (var r in rectangles)
            {
                token.ThrowIfCancellationRequested();
                var loop = Boundary(r, corners, ref comparisons, settings.MaxPlaneComparisons, token);
                EmitCap(loop, r, false, vertices, patch, settings, output);
                if (settings.ExtrusionDepth <= 0) continue;
                EmitCap(loop, r, true, vertices, patch, settings, output);
                for (int i = 0; i < loop.Count; ++i)
                {
                    var a = loop[i]; var b = loop[(i + 1) % loop.Count];
                    int x = (a.x + b.x) / 2, y = (a.y + b.y) / 2;
                    bool exterior = a.y == b.y ? !At(x, a.y == r.Y0 ? a.y - 1 : a.y) : !At(a.x == r.X0 ? a.x - 1 : a.x, y);
                    if (!exterior) continue;
                    int at = Vertex(a.x * 2, a.y * 2, false, vertices, patch, settings, output);
                    int ab = Vertex(a.x * 2, a.y * 2, true, vertices, patch, settings, output);
                    int bt = Vertex(b.x * 2, b.y * 2, false, vertices, patch, settings, output);
                    int bb = Vertex(b.x * 2, b.y * 2, true, vertices, patch, settings, output);
                    Triangle(at, ab, bb, patch, output); Triangle(at, bb, bt, patch, output);
                }
            }
        }

        static List<Vector2Int> Boundary(Rect r, HashSet<Vector2Int> corners, ref long comparisons, int limit, CancellationToken token)
        {
            var bottom = new List<Vector2Int>(); var right = new List<Vector2Int>();
            var top = new List<Vector2Int>(); var left = new List<Vector2Int>();
            foreach (var p in corners)
            {
                if (++comparisons > limit) throw new InvalidOperationException("Conforming contour subdivision work limit exceeded.");
                if ((comparisons & 1023) == 0) token.ThrowIfCancellationRequested();
                if (p.y == r.Y0 && p.x >= r.X0 && p.x < r.X1) bottom.Add(p);
                if (p.x == r.X1 && p.y >= r.Y0 && p.y < r.Y1) right.Add(p);
                if (p.y == r.Y1 && p.x > r.X0 && p.x <= r.X1) top.Add(p);
                if (p.x == r.X0 && p.y > r.Y0 && p.y <= r.Y1) left.Add(p);
            }
            bottom.Sort((a, b) => a.x.CompareTo(b.x)); right.Sort((a, b) => a.y.CompareTo(b.y));
            top.Sort((a, b) => b.x.CompareTo(a.x)); left.Sort((a, b) => b.y.CompareTo(a.y));
            bottom.AddRange(right); bottom.AddRange(top); bottom.AddRange(left); return bottom;
        }

        void EmitCap(List<Vector2Int> loop, Rect r, bool back, Dictionary<(int, int, bool), int> vertices,
            StructureProxyBuilder.Patch patch, StructureProxySettings settings, Output output)
        {
            var ids = new int[loop.Count];
            for (int i = 0; i < ids.Length; ++i) ids[i] = Vertex(loop[i].x * 2, loop[i].y * 2, back, vertices, patch, settings, output);
            if (ids.Length == 4)
            {
                CapTriangle(ids[0], ids[1], ids[2], back, patch, output);
                CapTriangle(ids[0], ids[2], ids[3], back, patch, output); return;
            }
            int center = Vertex(r.X0 + r.X1, r.Y0 + r.Y1, back, vertices, patch, settings, output);
            for (int i = 0; i < ids.Length; ++i) CapTriangle(center, ids[i], ids[(i + 1) % ids.Length], back, patch, output);
        }

        int Vertex(int x2, int y2, bool back, Dictionary<(int, int, bool), int> vertices,
            StructureProxyBuilder.Patch patch, StructureProxySettings settings, Output output)
        {
            var key = (x2, y2, back);
            if (vertices.TryGetValue(key, out int id)) return id;
            id = output.Positions.Count; vertices.Add(key, id);
            output.Positions.Add(World(x2 * .5f, y2 * .5f, back ? -settings.ExtrusionDepth : 0, patch)); return id;
        }

        static void CapTriangle(int a, int b, int c, bool back, StructureProxyBuilder.Patch patch, Output output) =>
            Triangle(a, back ? c : b, back ? b : c, patch, output);

        static void Triangle(int a, int b, int c, StructureProxyBuilder.Patch patch, Output output)
        {
            if (output.Indices.Count / 3 >= 2000000) throw new InvalidOperationException("Hard reconstruction output limit exceeded.");
            output.Indices.Add(a); output.Indices.Add(b); output.Indices.Add(c); output.PatchIds.Add(patch.Report.Id);
        }
    }
}
