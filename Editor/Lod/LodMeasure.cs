using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>
    /// How far a generated level is from its source, measured on the surfaces: the two-sided
    /// distance between them (sampled, through <see cref="TriangleBvh"/>), how far the
    /// source's shape edges are from the level's, the share of needle triangles, how far the
    /// outline moves in six views. Pure data: the tests and the report read the same numbers.
    /// </summary>
    internal static class LodMeasure
    {
        /// <summary>
        /// The largest distance from a point of one surface to the other, both ways, with
        /// <paramref name="samples"/> points spread over each surface by area, and every
        /// triangle's vertices, edge midpoints and centre.
        /// </summary>
        internal static float Hausdorff(Vector3[] sourcePositions, int[] source, Vector3[] levelPositions, int[] level, int samples = 20000)
        {
            if (source.Length == 0 || level.Length == 0) return float.PositiveInfinity;
            return Mathf.Max(OneSided(sourcePositions, source, levelPositions, level, samples),
                OneSided(levelPositions, level, sourcePositions, source, samples));
        }

        static float OneSided(Vector3[] positions, int[] from, Vector3[] toPositions, int[] to, int samples)
        {
            var tree = new TriangleBvh(toPositions, to);
            float area = 0;
            for (int t = 0; t + 2 < from.Length; t += 3) area += Area(positions[from[t]], positions[from[t + 1]], positions[from[t + 2]]);
            float worst = 0;
            var gate = new object();
            // Triangle after triangle on the cores: the tree is only read, and the answer is a maximum,
            // the same whatever order the ranges end in.
            Parallel.ForEach(Partitioner.Create(0, from.Length / 3, 256), range =>
            {
                float local = 0;
                for (int t = range.Item1 * 3; t < range.Item2 * 3; t += 3)
                {
                    Vector3 a = positions[from[t]], b = positions[from[t + 1]], c = positions[from[t + 2]];
                    int n = area > 0 ? Mathf.Clamp(Mathf.CeilToInt(Mathf.Sqrt(samples * Area(a, b, c) / area)), 1, 64) : 1;
                    for (int i = 0; i <= n; i++)
                        for (int j = 0; i + j <= n; j++)
                        {
                            float u = (float)i / n, v = (float)j / n;
                            local = Farther(a + (b - a) * u + (c - a) * v, local);
                        }
                    // However small the triangle, its edges' midpoints and its centre are measured.
                    local = Farther((a + b) * .5f, local);
                    local = Farther((b + c) * .5f, local);
                    local = Farther((c + a) * .5f, local);
                    local = Farther((a + b + c) / 3, local);
                }
                lock (gate) worst = Mathf.Max(worst, local);
            });
            return worst;

            // The larger of the point's distance and the largest so far. A point with the surface within
            // that largest cannot raise it, and the tree answers that sooner than the nearest point:
            // only a point farther off is measured in full, so the maximum is the same, to the bit.
            float Farther(Vector3 point, float largest)
            {
                if (largest > 0 && tree.AnyWithin(point, largest * largest)) return largest;
                float distance = Mathf.Sqrt(tree.FindNearest(point).distSq);
                return distance > largest ? distance : largest;
            }
        }

        static float Area(Vector3 a, Vector3 b, Vector3 c) => Vector3.Cross(b - a, c - a).magnitude * .5f;

        /// <summary>The share of triangles with an angle over <paramref name="degrees"/>: a vertex sitting on the line of the opposite side.</summary>
        internal static float CapShare(Vector3[] positions, int[] triangles, float degrees = 170)
        {
            int count = triangles.Length / 3;
            if (count == 0) return 0;
            int caps = 0;
            for (int t = 0; t < count; t++)
            {
                Vector3 a = positions[triangles[t * 3]], b = positions[triangles[t * 3 + 1]], c = positions[triangles[t * 3 + 2]];
                if (LargestAngle(a, b, c) > degrees) caps++;
            }
            return (float)caps / count;
        }

        internal static float LargestAngle(Vector3 a, Vector3 b, Vector3 c)
        {
            if (!MeshGeometry.HasArea(a, b, c)) return 180;
            float x = Vector3.Angle(b - a, c - a), y = Vector3.Angle(a - b, c - b);
            return Mathf.Max(x, Mathf.Max(y, 180 - x - y));
        }

        /// <summary>The share of triangles whose smallest angle is under <paramref name="degrees"/>; triangles without area count.</summary>
        internal static float NeedleShare(Vector3[] positions, int[] triangles, float degrees = 5)
        {
            int count = triangles.Length / 3;
            if (count == 0) return 0;
            int needles = 0;
            for (int t = 0; t < count; t++)
            {
                Vector3 a = positions[triangles[t * 3]], b = positions[triangles[t * 3 + 1]], c = positions[triangles[t * 3 + 2]];
                if (SmallestAngle(a, b, c) < degrees) needles++;
            }
            return (float)needles / count;
        }

        internal static float SmallestAngle(Vector3 a, Vector3 b, Vector3 c)
        {
            if (!MeshGeometry.HasArea(a, b, c)) return 0;
            float x = Vector3.Angle(b - a, c - a), y = Vector3.Angle(a - b, c - b);
            return Mathf.Min(x, Mathf.Min(y, 180 - x - y));
        }

        /// <summary>
        /// The largest distance from a point on one of the source's shape edges to the nearest
        /// shape edge of the level (read with the same settings): zero when every edge of the
        /// source's shape is still there, as long as an edge that is gone.
        /// </summary>
        internal static float ShapeEdgeDeviation(LodFeatures source, LodFeatures level, int samplesPerEdge = 8)
        {
            if (source.shapeEdges.Count == 0) return 0;
            if (level.shapeEdges.Count == 0) return float.PositiveInfinity;
            float worst = 0;
            foreach (var (a, b) in source.shapeEdges)
            {
                Vector3 p = source.slotPositions[a], q = source.slotPositions[b];
                for (int i = 0; i <= samplesPerEdge; i++)
                {
                    var point = Vector3.Lerp(p, q, (float)i / samplesPerEdge);
                    float nearest = float.PositiveInfinity;
                    foreach (var (c, d) in level.shapeEdges)
                        nearest = Mathf.Min(nearest, SegmentDistance(point, level.slotPositions[c], level.slotPositions[d]));
                    worst = Mathf.Max(worst, nearest);
                }
            }
            return worst;
        }

        static float SegmentDistance(Vector3 point, Vector3 a, Vector3 b)
        {
            var ab = b - a;
            float length = ab.sqrMagnitude;
            float t = length > 0 ? Mathf.Clamp01(Vector3.Dot(point - a, ab) / length) : 0;
            return (point - (a + ab * t)).magnitude;
        }

        /// <summary>The six directions the outline is compared in: the three axes and three diagonals.</summary>
        internal static readonly Vector3[] Views =
        {
            Vector3.right, Vector3.up, Vector3.forward,
            new Vector3(1, 1, 0).normalized, new Vector3(1, 0, 1).normalized, new Vector3(0, 1, 1).normalized
        };

        /// <summary>
        /// The largest distance the outline moves in any of the six views, in the mesh's units:
        /// both outlines drawn into masks <paramref name="resolution"/> pixels across the
        /// two of them, every pixel one covers and the other does not measured to the other.
        /// </summary>
        internal static float SilhouetteDeviation(Vector3[] sourcePositions, int[] source, Vector3[] levelPositions, int[] level, int resolution = 256)
        {
            // The views on the cores: each is drawn and measured on its own, and the answer is their largest.
            var each = new float[Views.Length];
            Parallel.For(0, Views.Length, v => each[v] = Silhouette(sourcePositions, source, levelPositions, level, Views[v], resolution));
            float worst = 0;
            foreach (float deviation in each) worst = Mathf.Max(worst, deviation);
            return worst;
        }

        static float Silhouette(Vector3[] positions, int[] source, Vector3[] levelPositions, int[] level, Vector3 view, int resolution)
        {
            var right = Vector3.Cross(view, Mathf.Abs(view.y) < .9f ? Vector3.up : Vector3.forward).normalized;
            var up = Vector3.Cross(right, view);
            var min = new Vector2(float.MaxValue, float.MaxValue);
            var max = -min;
            Grow(positions, source);
            Grow(levelPositions, level);
            float span = Mathf.Max(max.x - min.x, max.y - min.y);
            if (span <= 0) return 0;
            float pixel = span * 1.1f / resolution;
            var origin = (min + max) / 2 - new Vector2(pixel, pixel) * (resolution / 2f);
            var a = Mask(positions, source, right, up, origin, pixel, resolution);
            var b = Mask(levelPositions, level, right, up, origin, pixel, resolution);
            var toA = Distances(a, resolution);
            var toB = Distances(b, resolution);
            float worst = 0;
            for (int i = 0; i < a.Length; i++)
            {
                if (a[i] && !b[i]) worst = Mathf.Max(worst, toB[i]);
                else if (b[i] && !a[i]) worst = Mathf.Max(worst, toA[i]);
            }
            return worst * pixel;

            // The raster spans both outlines, so a level reaching past the source is measured, not clipped.
            void Grow(Vector3[] points, int[] triangles)
            {
                foreach (int index in triangles)
                {
                    var p = new Vector2(Vector3.Dot(points[index], right), Vector3.Dot(points[index], up));
                    min = Vector2.Min(min, p); max = Vector2.Max(max, p);
                }
            }
        }

        static bool[] Mask(Vector3[] positions, int[] triangles, Vector3 right, Vector3 up, Vector2 origin, float pixel, int resolution)
        {
            var mask = new bool[resolution * resolution];
            for (int t = 0; t + 2 < triangles.Length; t += 3)
            {
                var p0 = Project(positions[triangles[t]]);
                var p1 = Project(positions[triangles[t + 1]]);
                var p2 = Project(positions[triangles[t + 2]]);
                int x0 = Mathf.Max(0, Mathf.FloorToInt(Mathf.Min(p0.x, Mathf.Min(p1.x, p2.x))));
                int x1 = Mathf.Min(resolution - 1, Mathf.CeilToInt(Mathf.Max(p0.x, Mathf.Max(p1.x, p2.x))));
                int y0 = Mathf.Max(0, Mathf.FloorToInt(Mathf.Min(p0.y, Mathf.Min(p1.y, p2.y))));
                int y1 = Mathf.Min(resolution - 1, Mathf.CeilToInt(Mathf.Max(p0.y, Mathf.Max(p1.y, p2.y))));
                float area = Cross(p1 - p0, p2 - p0);
                if (Mathf.Abs(area) < 1e-12f) continue;
                for (int y = y0; y <= y1; y++)
                    for (int x = x0; x <= x1; x++)
                    {
                        var c = new Vector2(x + .5f, y + .5f);
                        float w0 = Cross(p1 - c, p2 - c) / area, w1 = Cross(p2 - c, p0 - c) / area, w2 = 1 - w0 - w1;
                        if (w0 >= 0 && w1 >= 0 && w2 >= 0) mask[y * resolution + x] = true;
                    }
            }
            return mask;

            Vector2 Project(Vector3 p) => (new Vector2(Vector3.Dot(p, right), Vector3.Dot(p, up)) - origin) / pixel;
        }

        static float Cross(Vector2 a, Vector2 b) => a.x * b.y - a.y * b.x;

        /// <summary>Each pixel's distance, in pixels, to the nearest covered one (two-pass chamfer, 1 and √2).</summary>
        static float[] Distances(bool[] mask, int resolution)
        {
            var d = new float[mask.Length];
            const float far = 1e9f, diagonal = 1.41421356f;
            for (int i = 0; i < d.Length; i++) d[i] = mask[i] ? 0 : far;
            for (int y = 0; y < resolution; y++)
                for (int x = 0; x < resolution; x++)
                {
                    int i = y * resolution + x;
                    if (x > 0) d[i] = Math.Min(d[i], d[i - 1] + 1);
                    if (y > 0)
                    {
                        d[i] = Math.Min(d[i], d[i - resolution] + 1);
                        if (x > 0) d[i] = Math.Min(d[i], d[i - resolution - 1] + diagonal);
                        if (x < resolution - 1) d[i] = Math.Min(d[i], d[i - resolution + 1] + diagonal);
                    }
                }
            for (int y = resolution - 1; y >= 0; y--)
                for (int x = resolution - 1; x >= 0; x--)
                {
                    int i = y * resolution + x;
                    if (x < resolution - 1) d[i] = Math.Min(d[i], d[i + 1] + 1);
                    if (y < resolution - 1)
                    {
                        d[i] = Math.Min(d[i], d[i + resolution] + 1);
                        if (x < resolution - 1) d[i] = Math.Min(d[i], d[i + resolution + 1] + diagonal);
                        if (x > 0) d[i] = Math.Min(d[i], d[i + resolution - 1] + diagonal);
                    }
                }
            return d;
        }

        /// <summary>Every list of a level's submeshes as one list.</summary>
        internal static int[] Flatten(int[][] submeshes)
        {
            var all = new List<int>();
            foreach (var list in submeshes) all.AddRange(list);
            return all.ToArray();
        }
    }
}
