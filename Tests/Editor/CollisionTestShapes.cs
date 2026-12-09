using System.Collections.Generic;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    /// <summary>Models built in the tests, and measures of a collision mesh against its source.</summary>
    internal static class CollisionTestShapes
    {
        /// <summary>A box of <paramref name="size"/> centred at the origin, each face an n × n grid of quads.</summary>
        internal static void GridBox(Vector3 size, int n, out Vector3[] positions, out int[] indices)
        {
            var points = new List<Vector3>();
            var tris = new List<int>();
            var lookup = new Dictionary<Vector3Int, int>();
            int Point(int i, int j, int k)
            {
                var key = new Vector3Int(i, j, k);
                if (lookup.TryGetValue(key, out int index)) return index;
                lookup.Add(key, points.Count);
                points.Add(new Vector3(size.x * ((float)i / n - .5f), size.y * ((float)j / n - .5f), size.z * ((float)k / n - .5f)));
                return points.Count - 1;
            }
            for (int axis = 0; axis < 3; axis++)
                for (int side = 0; side <= n; side += n)
                {
                    int u = (axis + 1) % 3, v = (axis + 2) % 3;
                    for (int a = 0; a < n; a++)
                        for (int b = 0; b < n; b++)
                        {
                            int Corner(int da, int db)
                            {
                                var c = new int[3];
                                c[axis] = side; c[u] = a + da; c[v] = b + db;
                                return Point(c[0], c[1], c[2]);
                            }
                            int p00 = Corner(0, 0), p10 = Corner(1, 0), p11 = Corner(1, 1), p01 = Corner(0, 1);
                            if (side == n) tris.AddRange(new[] { p00, p10, p11, p00, p11, p01 });
                            else tris.AddRange(new[] { p00, p11, p10, p00, p01, p11 });
                        }
                }
            positions = points.ToArray();
            indices = tris.ToArray();
        }

        /// <summary>
        /// The profile of a road barrier (counter-clockwise in XY): two feet with a rectangular
        /// cut-out between them, vertical walls to 0.15, a shallow slope to 0.35, a steep one to
        /// the top. L and R lie on the straight walls, splitting them; they are no shape corners.
        /// </summary>
        internal static readonly Vector2[] BarrierProfile =
        {
            new Vector2(-.3f, 0), new Vector2(-.1f, 0), new Vector2(-.1f, .1f), new Vector2(.1f, .1f), new Vector2(.1f, 0),
            new Vector2(.3f, 0), new Vector2(.3f, .1f), new Vector2(.3f, .15f), new Vector2(.15f, .35f), new Vector2(.08f, .8f),
            new Vector2(-.08f, .8f), new Vector2(-.15f, .35f), new Vector2(-.3f, .15f), new Vector2(-.3f, .1f)
        };
        internal const float BarrierLength = 2f;
        /// <summary>Profile vertices on a straight wall (no shape edge along them).</summary>
        internal static readonly int[] BarrierStraight = { 6, 13 };

        // Convex pieces of the profile; each fanned from its first point.
        static readonly int[][] BarrierCap =
        {
            new[] { 0, 1, 2, 13 }, new[] { 4, 5, 6, 3 }, new[] { 12, 13, 2, 3, 6, 7 }, new[] { 12, 7, 8, 11 }, new[] { 11, 8, 9, 10 }
        };

        /// <summary>The barrier extruded along Z from 0 to <see cref="BarrierLength"/>, subdivided <paramref name="levels"/> times.</summary>
        internal static void Barrier(int levels, out Vector3[] positions, out int[] indices)
        {
            int n = BarrierProfile.Length;
            var points = new List<Vector3>();
            foreach (var p in BarrierProfile) points.Add(new Vector3(p.x, p.y, 0));
            foreach (var p in BarrierProfile) points.Add(new Vector3(p.x, p.y, BarrierLength));
            var tris = new List<int>();
            for (int i = 0; i < n; i++)
            {
                int j = (i + 1) % n;
                tris.AddRange(new[] { i, j, j + n, i, j + n, i + n });
            }
            foreach (var piece in BarrierCap)
                for (int k = 1; k + 1 < piece.Length; k++)
                {
                    tris.AddRange(new[] { piece[0] + n, piece[k] + n, piece[k + 1] + n });
                    tris.AddRange(new[] { piece[0], piece[k + 1], piece[k] });
                }
            positions = points.ToArray();
            indices = tris.ToArray();
            for (int l = 0; l < levels; l++) Subdivide(ref positions, ref indices);
        }

        /// <summary>Each triangle into four at its edges' midpoints; a shared edge gets one midpoint.</summary>
        internal static void Subdivide(ref Vector3[] positions, ref int[] indices)
        {
            var source = positions;
            var points = new List<Vector3>(source);
            var mids = new Dictionary<(int, int), int>();
            var tris = new List<int>(indices.Length * 4);
            int Mid(int a, int b)
            {
                var key = a < b ? (a, b) : (b, a);
                if (mids.TryGetValue(key, out int m)) return m;
                points.Add((source[key.Item1] + source[key.Item2]) * .5f);
                mids.Add(key, points.Count - 1);
                return points.Count - 1;
            }
            for (int f = 0; f < indices.Length; f += 3)
            {
                int a = indices[f], b = indices[f + 1], c = indices[f + 2];
                int ab = Mid(a, b), bc = Mid(b, c), ca = Mid(c, a);
                tris.AddRange(new[] { a, ab, ca, ab, b, bc, ca, bc, c, ab, bc, ca });
            }
            positions = points.ToArray();
            indices = tris.ToArray();
        }

        /// <summary>Every edge borders exactly two faces, once in each direction, and no face lacks area.</summary>
        internal static bool Watertight(Vector3[] positions, int[] indices, out string reason)
        {
            reason = null;
            var directed = new HashSet<(int, int)>();
            for (int f = 0; f < indices.Length; f += 3)
            {
                if (!MeshGeometry.HasArea(positions[indices[f]], positions[indices[f + 1]], positions[indices[f + 2]]))
                { reason = $"face {f / 3} has no area"; return false; }
                for (int k = 0; k < 3; k++)
                    if (!directed.Add((indices[f + k], indices[f + (k + 1) % 3])))
                    { reason = $"edge {indices[f + k]}-{indices[f + (k + 1) % 3]} used twice in one direction"; return false; }
            }
            foreach (var edge in directed)
                if (!directed.Contains((edge.Item2, edge.Item1))) { reason = $"edge {edge.Item1}-{edge.Item2} is open"; return false; }
            return true;
        }

        /// <summary>How much of segment ab the mesh's edges cover (0-1), edges lying along it within <paramref name="tolerance"/>.</summary>
        internal static float EdgeCoverage(Vector3[] positions, int[] indices, Vector3 a, Vector3 b, float tolerance)
        {
            var dir = b - a;
            float length = dir.magnitude;
            dir /= length;
            var intervals = new List<Vector2>();
            var seen = new HashSet<(int, int)>();
            for (int f = 0; f < indices.Length; f += 3)
                for (int k = 0; k < 3; k++)
                {
                    int p = indices[f + k], q = indices[f + (k + 1) % 3];
                    if (!seen.Add(p < q ? (p, q) : (q, p))) continue;
                    float tp = Vector3.Dot(positions[p] - a, dir), tq = Vector3.Dot(positions[q] - a, dir);
                    if ((positions[p] - (a + dir * tp)).magnitude > tolerance || (positions[q] - (a + dir * tq)).magnitude > tolerance) continue;
                    intervals.Add(new Vector2(Mathf.Clamp(Mathf.Min(tp, tq), 0, length), Mathf.Clamp(Mathf.Max(tp, tq), 0, length)));
                }
            intervals.Sort((x, y) => x.x.CompareTo(y.x));
            float covered = 0, reach = 0;
            foreach (var interval in intervals)
            {
                if (interval.y <= reach) continue;
                covered += interval.y - Mathf.Max(interval.x, reach);
                reach = interval.y;
            }
            return covered / length;
        }

        /// <summary>The largest distance from points sampled on one surface to the other, both ways.</summary>
        internal static float SampledDistance(Vector3[] aPositions, int[] aIndices, Vector3[] bPositions, int[] bIndices, int samplesPerEdge = 6)
        {
            return Mathf.Max(OneWay(aPositions, aIndices, new TriangleBvh(bPositions, bIndices), samplesPerEdge),
                OneWay(bPositions, bIndices, new TriangleBvh(aPositions, aIndices), samplesPerEdge));
        }

        static float OneWay(Vector3[] positions, int[] indices, TriangleBvh target, int n)
        {
            float worst = 0;
            for (int f = 0; f < indices.Length; f += 3)
            {
                Vector3 a = positions[indices[f]], b = positions[indices[f + 1]], c = positions[indices[f + 2]];
                for (int i = 0; i <= n; i++)
                    for (int j = 0; i + j <= n; j++)
                    {
                        var point = a + (b - a) * ((float)i / n) + (c - a) * ((float)j / n);
                        worst = Mathf.Max(worst, target.FindNearest(point).distSq);
                    }
            }
            return Mathf.Sqrt(worst);
        }

        /// <summary>The smallest corner angle of a triangle, degrees.</summary>
        internal static float MinAngle(Vector3 a, Vector3 b, Vector3 c) =>
            Mathf.Min(Vector3.Angle(b - a, c - a), Mathf.Min(Vector3.Angle(a - b, c - b), Vector3.Angle(a - c, b - c)));

        /// <summary>Faces with a corner under <paramref name="degrees"/>, as a fraction of all.</summary>
        internal static float NeedleFraction(Vector3[] positions, int[] indices, float degrees)
        {
            int needles = 0;
            for (int f = 0; f < indices.Length; f += 3)
                if (MinAngle(positions[indices[f]], positions[indices[f + 1]], positions[indices[f + 2]]) < degrees) needles++;
            return indices.Length == 0 ? 0 : needles * 3f / indices.Length;
        }
        /// <summary>A box between two corners, added to a model's points and faces: its own element, closed, facing outwards.</summary>
        internal static void AddBox(List<Vector3> points, List<int> indices, Vector3 min, Vector3 max)
        {
            int first = points.Count;
            for (int i = 0; i < 8; i++)
                points.Add(new Vector3((i & 1) == 0 ? min.x : max.x, (i & 2) == 0 ? min.y : max.y, (i & 4) == 0 ? min.z : max.z));
            foreach (int i in new[] { 0, 4, 6, 0, 6, 2, 1, 3, 7, 1, 7, 5, 0, 1, 5, 0, 5, 4, 2, 6, 7, 2, 7, 3, 0, 2, 3, 0, 3, 1, 4, 5, 7, 4, 7, 6 })
                indices.Add(first + i);
        }

        /// <summary>
        /// A closed prism over an outline in XY, convex or star-shaped from its first corner (counter-clockwise
        /// seen from +Z), from z = 0 to <paramref name="depth"/>, added to a model as one element.
        /// </summary>
        internal static void AddPrism(List<Vector3> points, List<int> indices, Vector2[] outline, float depth)
        {
            int first = points.Count, n = outline.Length;
            foreach (var p in outline) points.Add(new Vector3(p.x, p.y, 0));
            foreach (var p in outline) points.Add(new Vector3(p.x, p.y, depth));
            for (int i = 0; i < n; i++)
            {
                int j = (i + 1) % n;
                indices.AddRange(new[] { first + i, first + j, first + n + j, first + i, first + n + j, first + n + i });
            }
            for (int i = 1; i + 1 < n; i++)
            {
                indices.AddRange(new[] { first, first + i + 1, first + i });
                indices.AddRange(new[] { first + n, first + n + i, first + n + i + 1 });
            }
        }

        /// <summary>
        /// A closed round tube of <paramref name="sides"/> sides along a path in the XY plane, a ring at
        /// every point of the path (mitred where the path turns), capped at both ends: one element.
        /// </summary>
        internal static void AddTube(List<Vector3> points, List<int> indices, Vector2[] path, float radius, int sides)
        {
            int first = points.Count, rings = path.Length;
            for (int r = 0; r < rings; r++)
            {
                var before = (path[r] - path[Mathf.Max(r - 1, 0)]).normalized;
                var after = (path[Mathf.Min(r + 1, rings - 1)] - path[r]).normalized;
                var along = (before + after).normalized;
                // Across the path in its plane, stretched so the mitred ring keeps the tube round on both sides.
                var across = new Vector2(-along.y, along.x) / Mathf.Max(.2f, Vector2.Dot(along, r == 0 ? after : before));
                for (int s = 0; s < sides; s++)
                {
                    float angle = s * 2 * Mathf.PI / sides;
                    points.Add(new Vector3(path[r].x, path[r].y, 0) + (Vector3)(across * (Mathf.Cos(angle) * radius)) + Vector3.forward * (Mathf.Sin(angle) * radius));
                }
            }
            for (int r = 0; r + 1 < rings; r++)
                for (int s = 0; s < sides; s++)
                {
                    int a = first + r * sides + s, b = first + r * sides + (s + 1) % sides, c = a + sides, d = b + sides;
                    indices.AddRange(new[] { a, d, c, a, b, d });
                }
            int last = first + (rings - 1) * sides;
            for (int s = 1; s + 1 < sides; s++)
            {
                indices.AddRange(new[] { first, first + s + 1, first + s });
                indices.AddRange(new[] { last, last + s, last + s + 1 });
            }
        }

        /// <summary>The volume a closed surface facing outwards encloses.</summary>
        internal static float Volume(Vector3[] positions, int[] indices)
        {
            double volume = 0;
            for (int f = 0; f + 2 < indices.Length; f += 3)
                volume += Vector3.Dot(positions[indices[f]], Vector3.Cross(positions[indices[f + 1]], positions[indices[f + 2]])) / 6.0;
            return (float)volume;
        }
    }
}
