using System.Collections.Generic;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    /// <summary>
    /// The reference models of the LOD generator's tests, built as plain arrays: a concrete
    /// barrier (a chamfered block with a slot cut into its base, dense along its length, hard
    /// normals on every face, a lightmap chart per face), a box with a dense grid on every
    /// face, a barrel (smooth sides, hard rims), and small sheets for the seam rules.
    /// </summary>
    internal static class LodTestShapes
    {
        /// <summary>
        /// The barrier's cross-section, counter-clockwise: a slot in the base, steep lower
        /// sides, nearly upright upper sides, chamfers (27° from the upper sides) and a flat top.
        /// </summary>
        static readonly Vector2[] BarrierProfile =
        {
            new Vector2(-.30f, 0), new Vector2(-.10f, 0), new Vector2(-.10f, .10f), new Vector2(.10f, .10f),
            new Vector2(.10f, 0), new Vector2(.30f, 0), new Vector2(.30f, .08f), new Vector2(.12f, .23f),
            new Vector2(.09f, .75f), new Vector2(.06f, .80f), new Vector2(-.06f, .80f), new Vector2(-.09f, .75f),
            new Vector2(-.12f, .23f), new Vector2(-.30f, .08f)
        };

        internal const float BarrierLength = 2f;

        /// <summary>
        /// About 1.5 k triangles: every side face split into strips along the length and
        /// across its width, the end caps triangulated over the same border points. The UVs
        /// wrap around the sides without a break (one seam under the base); each face has a
        /// lightmap chart of its own.
        /// </summary>
        internal static LodSurface Barrier(int lengthSegments = 30, float acrossStep = .12f)
        {
            var builder = new Builder();
            var profile = SubdividedProfile(acrossStep, out var faceOf);
            int faces = BarrierProfile.Length;
            float perimeter = 0;
            for (int f = 0; f < faces; f++)
            {
                Vector2 a = BarrierProfile[f], b = BarrierProfile[(f + 1) % faces];
                var normal2 = new Vector2(b.y - a.y, a.x - b.x).normalized;
                var normal = new Vector3(normal2.x, normal2.y, 0);
                var points = new List<Vector2>();
                for (int i = 0; i < profile.Count; i++) if (faceOf[i] == f) points.Add(profile[i]);
                points.Add(b);
                float faceLength = (b - a).magnitude;
                var chart = builder.Chart(faceLength, BarrierLength);
                float u = perimeter;
                var rows = new int[points.Count, lengthSegments + 1];
                for (int i = 0; i < points.Count; i++)
                {
                    float along = (points[i] - a).magnitude;
                    for (int j = 0; j <= lengthSegments; j++)
                    {
                        float z = BarrierLength * j / lengthSegments;
                        rows[i, j] = builder.Vertex(new Vector3(points[i].x, points[i].y, z), normal,
                            new Vector2(u + along, z), chart.At(along / faceLength, (float)j / lengthSegments));
                    }
                }
                perimeter += faceLength;
                for (int i = 0; i + 1 < points.Count; i++)
                    for (int j = 0; j < lengthSegments; j++)
                        builder.Quad(rows[i, j], rows[i + 1, j], rows[i + 1, j + 1], rows[i, j + 1]);
            }
            Cap(builder, profile, 0, -1);
            Cap(builder, profile, BarrierLength, 1);
            return builder.Surface();
        }

        static List<Vector2> SubdividedProfile(float step, out List<int> faceOf)
        {
            var points = new List<Vector2>();
            faceOf = new List<int>();
            for (int f = 0; f < BarrierProfile.Length; f++)
            {
                Vector2 a = BarrierProfile[f], b = BarrierProfile[(f + 1) % BarrierProfile.Length];
                int n = Mathf.Max(1, Mathf.RoundToInt((b - a).magnitude / step));
                for (int i = 0; i < n; i++) { points.Add(Vector2.Lerp(a, b, (float)i / n)); faceOf.Add(f); }
            }
            return points;
        }

        static void Cap(Builder builder, List<Vector2> profile, float z, int side)
        {
            var normal = new Vector3(0, 0, side);
            var chart = builder.Chart(.6f, .8f);
            var indices = new int[profile.Count];
            for (int i = 0; i < profile.Count; i++)
                indices[i] = builder.Vertex(new Vector3(profile[i].x, profile[i].y, z), normal,
                    new Vector2(profile[i].x, profile[i].y), chart.At((profile[i].x + .3f) / .6f, profile[i].y / .8f));
            foreach (var (a, b, c) in EarClip(profile))
            {
                if (side < 0) builder.Triangle(indices[a], indices[c], indices[b]);
                else builder.Triangle(indices[a], indices[b], indices[c]);
            }
        }

        /// <summary>A counter-clockwise simple polygon in triangles; points on a straight run are kept as corners of thin fans.</summary>
        static List<(int, int, int)> EarClip(List<Vector2> polygon)
        {
            var remaining = new List<int>();
            for (int i = 0; i < polygon.Count; i++) remaining.Add(i);
            var triangles = new List<(int, int, int)>();
            int guard = polygon.Count * polygon.Count;
            while (remaining.Count > 3 && guard-- > 0)
            {
                bool clipped = false;
                for (int i = 0; i < remaining.Count && !clipped; i++)
                {
                    int p = remaining[(i + remaining.Count - 1) % remaining.Count], c = remaining[i], n = remaining[(i + 1) % remaining.Count];
                    if (Cross(polygon[c] - polygon[p], polygon[n] - polygon[c]) <= 1e-7f) continue;
                    bool inside = false;
                    foreach (int o in remaining)
                        if (o != p && o != c && o != n && Inside(polygon[o], polygon[p], polygon[c], polygon[n])) { inside = true; break; }
                    if (inside) continue;
                    triangles.Add((p, c, n));
                    remaining.RemoveAt(i);
                    clipped = true;
                }
                if (!clipped) break;
            }
            if (remaining.Count == 3) triangles.Add((remaining[0], remaining[1], remaining[2]));
            return triangles;
        }

        static float Cross(Vector2 a, Vector2 b) => a.x * b.y - a.y * b.x;

        static bool Inside(Vector2 p, Vector2 a, Vector2 b, Vector2 c) =>
            Cross(b - a, p - a) >= 0 && Cross(c - b, p - b) >= 0 && Cross(a - c, p - c) >= 0;

        /// <summary>How the top face of <see cref="Box"/> is split.</summary>
        internal enum BoxTop
        {
            Plain,
            /// <summary>Every quad of the top face has vertices of its own, normals tilted up to 3° (an import's smoothing noise).</summary>
            NormalNoise,
            /// <summary>The top face's two halves have texture coordinates apart: a texture seam across it.</summary>
            TextureSeam,
            /// <summary>The top face's two halves are two lightmap charts: a lightmap seam across it.</summary>
            LightmapSeam
        }

        /// <summary>
        /// A box <paramref name="size"/> across, each face an n×n grid (n even) with vertices
        /// of its own; <paramref name="half"/> tells, per vertex, the half of the top face it
        /// belongs to (0 for x below the middle, 1 above, -1 off the top face).
        /// </summary>
        internal static LodSurface Box(out int[] half, int n = 10, float size = 1, BoxTop top = BoxTop.Plain)
        {
            n += n & 1;
            var builder = new Builder();
            var halves = new List<int>();
            var axes = new[] { Vector3.right, Vector3.left, Vector3.up, Vector3.down, Vector3.forward, Vector3.back };
            foreach (var normal in axes)
            {
                var tangent = Mathf.Abs(normal.y) > .5f ? Vector3.right : Vector3.Cross(Vector3.up, normal);
                var bitangent = Vector3.Cross(normal, tangent);
                var chart = builder.Chart(1, 1);
                var second = builder.Chart(1, 1);
                bool split = normal.y > .5f && top != BoxTop.Plain;
                // Whole steps first, so the faces that share an edge put its points at the same bits.
                Vector3 Point(int i, int j) => (normal * (n / 2) + tangent * (i - n / 2) + bitangent * (j - n / 2)) * (size / n);
                int Corner(int i, int j, int side, Vector3 tilt)
                {
                    float u = (float)i / n, v = (float)j / n;
                    var texture = new Vector2(u, v);
                    var lightmap = chart.At(u, v);
                    if (side == 1 && top == BoxTop.TextureSeam) texture += new Vector2(.25f, 0);
                    if (side == 1 && top == BoxTop.LightmapSeam) lightmap = second.At(u, v);
                    halves.Add(normal.y > .5f ? side : -1);
                    return builder.Vertex(Point(i, j), (normal + tilt).normalized, texture, lightmap);
                }
                if (split && top == BoxTop.NormalNoise)
                {
                    for (int i = 0; i < n; i++)
                        for (int j = 0; j < n; j++)
                        {
                            var tilt = Tilt(i * n + j, 3);
                            int side = i < n / 2 ? 0 : 1;
                            builder.Quad(Corner(i, j, side, tilt), Corner(i + 1, j, side, tilt), Corner(i + 1, j + 1, side, tilt), Corner(i, j + 1, side, tilt));
                        }
                    continue;
                }
                var grid = new int[n + 1, n + 1, 2];
                for (int i = 0; i <= n; i++)
                    for (int j = 0; j <= n; j++)
                    {
                        grid[i, j, 0] = i <= n / 2 || !split ? Corner(i, j, 0, Vector3.zero) : -1;
                        grid[i, j, 1] = split && i >= n / 2 ? Corner(i, j, 1, Vector3.zero) : grid[i, j, 0];
                    }
                for (int i = 0; i < n; i++)
                    for (int j = 0; j < n; j++)
                    {
                        int side = i < n / 2 ? 0 : 1;
                        builder.Quad(grid[i, j, side], grid[i + 1, j, side], grid[i + 1, j + 1, side], grid[i, j + 1, side]);
                    }
            }
            half = halves.ToArray();
            return builder.Surface();
        }

        internal static LodSurface Box(int n = 10, float size = 1) => Box(out _, n, size);

        /// <summary>
        /// A flat plate <paramref name="size"/> wide with a ridge <paramref name="ridge"/> high
        /// across its middle, sides at 45°: hard edges at its foot and top, and one texture and
        /// one lightmap chart over all of it, so only the shape edges hold the ridge.
        /// </summary>
        internal static LodSurface RidgedPlate(int n = 20, float size = 1, float ridge = .005f)
        {
            var builder = new Builder();
            var chart = builder.Chart(1, 1);
            var xs = new List<float>();
            for (int i = 0; i <= n; i++) xs.Add(size * i / n);
            float middle = size / 2;
            xs.Add(middle - ridge); xs.Add(middle + ridge);
            xs.Sort();
            float Height(float x) => Mathf.Max(0, ridge - Mathf.Abs(x - middle));
            for (int i = 0; i + 1 < xs.Count; i++)
            {
                float x0 = xs[i], x1 = xs[i + 1];
                var a = new Vector3(x0, Height(x0), 0);
                var b = new Vector3(x1, Height(x1), 0);
                var normal = Vector3.Cross(Vector3.forward, b - a).normalized;
                if (normal.y < 0) normal = -normal;
                int Corner(float x, float z) => builder.Vertex(new Vector3(x, Height(x), z), normal,
                    new Vector2(x / size, z / size), chart.At(x / size, z / size));
                for (int j = 0; j < n; j++)
                {
                    float z0 = size * j / n, z1 = size * (j + 1) / n;
                    builder.Quad(Corner(x0, z0), Corner(x0, z1), Corner(x1, z1), Corner(x1, z0));
                }
            }
            return builder.Surface();
        }

        /// <summary>A small tilt, up to <paramref name="degrees"/>, the same for the same <paramref name="seed"/>.</summary>
        static Vector3 Tilt(int seed, float degrees)
        {
            uint h = (uint)seed * 2654435761u;
            float x = ((h & 0xffff) / 65535f - .5f) * 2, z = (((h >> 16) & 0xffff) / 65535f - .5f) * 2;
            return new Vector3(x, 0, z) * Mathf.Tan(degrees * Mathf.Deg2Rad) / 1.5f;
        }

        /// <summary>A barrel: smooth sides of <paramref name="sides"/> columns, flat caps with hard rims, a texture seam down one side.</summary>
        internal static LodSurface Cylinder(int sides = 32, int rings = 8, float radius = .3f, float height = 1)
        {
            var builder = new Builder();
            var chart = builder.Chart(2 * Mathf.PI * radius, height);
            var grid = new int[sides + 1, rings + 1];
            for (int i = 0; i <= sides; i++)
            {
                // The texture seam's second column stands on the first one's points.
                float angle = 2 * Mathf.PI * (i % sides) / sides;
                var normal = new Vector3(Mathf.Cos(angle), 0, Mathf.Sin(angle));
                for (int j = 0; j <= rings; j++)
                {
                    float y = height * j / rings;
                    grid[i, j] = builder.Vertex(new Vector3(normal.x * radius, y, normal.z * radius), normal,
                        new Vector2((float)i / sides, (float)j / rings), chart.At((float)i / sides, (float)j / rings));
                }
            }
            for (int i = 0; i < sides; i++)
                for (int j = 0; j < rings; j++)
                    builder.Quad(grid[i, j], grid[i, j + 1], grid[i + 1, j + 1], grid[i + 1, j]);
            for (int cap = 0; cap < 2; cap++)
            {
                float y = cap * height;
                var normal = cap == 0 ? Vector3.down : Vector3.up;
                var capChart = builder.Chart(2 * radius, 2 * radius);
                int center = builder.Vertex(Vector3.up * y, normal, new Vector2(.5f, .5f), capChart.At(.5f, .5f));
                var rim = new int[sides];
                for (int i = 0; i < sides; i++)
                {
                    float angle = 2 * Mathf.PI * i / sides;
                    float x = Mathf.Cos(angle), z = Mathf.Sin(angle);
                    rim[i] = builder.Vertex(new Vector3(x * radius, y, z * radius), normal,
                        new Vector2(.5f + x / 2, .5f + z / 2), capChart.At(.5f + x / 2, .5f + z / 2));
                }
                for (int i = 0; i < sides; i++)
                {
                    int a = rim[i], b = rim[(i + 1) % sides];
                    if (cap == 0) builder.Triangle(center, a, b);
                    else builder.Triangle(center, b, a);
                }
            }
            return builder.Surface();
        }

        /// <summary>
        /// A barrel as an artist's file may hold it: a bulging side and hoops standing out of it in a second material, two lids,
        /// every face of the side with vertices of its own, and no lightmap UVs.
        /// </summary>
        internal static LodSurface HoopedBarrel(int sides = 40, int rows = 16)
        {
            var points = new List<Vector3>();
            var normals = new List<Vector3>();
            var uv = new List<Vector2>();
            var body = new List<int>();
            var hoops = new List<int>();
            static float Radius(float y) => .34f + .08f * Mathf.Sin(Mathf.PI * y);
            void Around(List<int> into, float y0, float r0, float y1, float r1, float v0, float v1)
            {
                for (int s = 0; s < sides; s++)
                {
                    int at = points.Count;
                    for (int k = 0; k < 4; k++)
                    {
                        float angle = 2 * Mathf.PI * (s + (k & 1)) / sides, radius = k < 2 ? r0 : r1;
                        points.Add(new Vector3(Mathf.Cos(angle) * radius, k < 2 ? y0 : y1, Mathf.Sin(angle) * radius));
                        uv.Add(new Vector2(.02f + .96f * (s + (k & 1)) / sides, k < 2 ? v0 : v1));
                    }
                    var normal = Vector3.Cross(points[at + 2] - points[at], points[at + 1] - points[at]).normalized;
                    for (int k = 0; k < 4; k++) normals.Add(normal);
                    into.AddRange(new[] { at, at + 2, at + 1, at + 1, at + 2, at + 3 });
                }
            }
            void Lid(float y, float radius, bool up, Vector2 center)
            {
                int middle = points.Count;
                for (int s = -1; s <= sides; s++)
                {
                    float angle = 2 * Mathf.PI * s / sides;
                    var side = s < 0 ? Vector2.zero : new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
                    points.Add(new Vector3(side.x * radius, y, side.y * radius));
                    normals.Add(up ? Vector3.up : Vector3.down);
                    uv.Add(center + side * .13f);
                }
                for (int s = 0; s < sides; s++)
                    body.AddRange(up ? new[] { middle, middle + 2 + s, middle + 1 + s } : new[] { middle, middle + 1 + s, middle + 2 + s });
            }
            for (int i = 0; i < rows; i++)
            {
                float y0 = i / (float)rows, y1 = (i + 1) / (float)rows;
                Around(body, y0, Radius(y0), y1, Radius(y1), .02f + .5f * y0, .02f + .5f * y1);
            }
            Around(body, 1, Radius(1), 1, .3f, .53f, .55f);
            Around(body, 1, .3f, .96f, .3f, .55f, .57f);
            Lid(.96f, .3f, true, new Vector2(.16f, .85f));
            Lid(0, Radius(0), false, new Vector2(.46f, .85f));
            for (int hoop = 0; hoop < 4; hoop++)
            {
                float y = new[] { .08f, .32f, .68f, .92f }[hoop], low = y - .025f, high = y + .025f, v = .58f + .03f * hoop;
                Around(hoops, low, Radius(low), low, Radius(low) + .014f, v, v + .004f);
                Around(hoops, low, Radius(low) + .014f, high, Radius(high) + .014f, v + .004f, v + .02f);
                Around(hoops, high, Radius(high) + .014f, high, Radius(high), v + .02f, v + .024f);
            }
            return new LodSurface(points.ToArray(), new[] { body.ToArray(), hoops.ToArray() }, normals.ToArray(), uv.ToArray());
        }

        /// <summary>A UV sphere, smooth all over: a curved surface whose levels get lighter as their error grows.</summary>
        internal static LodSurface Sphere(int columns = 64, int rows = 32, float radius = .5f)
        {
            var builder = new Builder();
            var chart = builder.Chart(2, 1);
            var grid = new int[columns + 1, rows + 1];
            for (int i = 0; i <= columns; i++)
                for (int j = 0; j <= rows; j++)
                {
                    float longitude = 2 * Mathf.PI * (i % columns) / columns, latitude = Mathf.PI * j / rows;
                    var normal = new Vector3(Mathf.Sin(latitude) * Mathf.Cos(longitude), -Mathf.Cos(latitude), Mathf.Sin(latitude) * Mathf.Sin(longitude));
                    if (j == 0 || j == rows) normal = new Vector3(0, j == 0 ? -1 : 1, 0);
                    float u = (float)i / columns, v = (float)j / rows;
                    grid[i, j] = builder.Vertex(normal * radius, normal, new Vector2(u, v), chart.At(u, v));
                }
            for (int i = 0; i < columns; i++)
                for (int j = 0; j < rows; j++)
                {
                    if (j > 0) builder.Triangle(grid[i, j], grid[i, j + 1], grid[i + 1, j]);
                    if (j < rows - 1) builder.Triangle(grid[i + 1, j], grid[i, j + 1], grid[i + 1, j + 1]);
                }
            return builder.Surface();
        }

        /// <summary>
        /// A smooth sphere with <paramref name="pieces"/> small loose spheres around it, each its
        /// own piece and texture island (bolts, chain links, spokes): the small pieces hold a
        /// level far above a low ratio until they are pruned.
        /// </summary>
        internal static LodSurface SphereWithSmallPieces(int pieces = 60, float pieceRadius = .0015f)
        {
            var parts = new List<LodSurface> { Sphere(32, 16) };
            for (int k = 0; k < pieces; k++)
            {
                float angle = k * 2.399963f, y = 1 - 2 * (k + .5f) / pieces, ring = Mathf.Sqrt(1 - y * y);
                var at = new Vector3(Mathf.Cos(angle) * ring, y, Mathf.Sin(angle) * ring) * .6f;
                parts.Add(Moved(Sphere(10, 6, pieceRadius), at));
            }
            return Joined(parts);
        }

        static LodSurface Moved(LodSurface surface, Vector3 by)
        {
            var positions = new Vector3[surface.positions.Length];
            for (int i = 0; i < positions.Length; i++) positions[i] = surface.positions[i] + by;
            return new LodSurface(positions, surface.submeshes, surface.normals, surface.uv0, surface.uv2);
        }

        static LodSurface Joined(List<LodSurface> parts)
        {
            var positions = new List<Vector3>();
            var normals = new List<Vector3>();
            var uv0 = new List<Vector2>();
            var uv2 = new List<Vector2>();
            var triangles = new List<int>();
            foreach (var part in parts)
            {
                int offset = positions.Count;
                positions.AddRange(part.positions); normals.AddRange(part.normals); uv0.AddRange(part.uv0); uv2.AddRange(part.uv2);
                foreach (var submesh in part.submeshes)
                    foreach (int index in submesh) triangles.Add(index + offset);
            }
            return new LodSurface(positions.ToArray(), new[] { triangles.ToArray() }, normals.ToArray(), uv0.ToArray(), uv2.ToArray());
        }

        sealed class Builder
        {
            readonly List<Vector3> positions = new List<Vector3>();
            readonly List<Vector3> normals = new List<Vector3>();
            readonly List<Vector2> uv0 = new List<Vector2>();
            readonly List<Vector2> uv2 = new List<Vector2>();
            readonly List<int> triangles = new List<int>();
            int charts;

            internal int Vertex(Vector3 position, Vector3 normal, Vector2 texture, Vector2 lightmap)
            {
                // Adding zero turns -0 into 0: a point reached from two sides gets the same bits.
                positions.Add(new Vector3(position.x + 0f, position.y + 0f, position.z + 0f)); normals.Add(normal); uv0.Add(texture); uv2.Add(lightmap);
                return positions.Count - 1;
            }

            internal void Triangle(int a, int b, int c) { triangles.Add(a); triangles.Add(b); triangles.Add(c); }

            internal void Quad(int a, int b, int c, int d) { Triangle(a, b, c); Triangle(a, c, d); }

            /// <summary>A lightmap chart in a cell of its own (eight cells to a row).</summary>
            internal Chart Chart(float width, float height)
            {
                int cell = charts++;
                return new Chart(new Vector2(cell % 8, cell / 8) / 8f, 1f / 8 * .9f, width, height);
            }

            internal LodSurface Surface() => new LodSurface(positions.ToArray(), new[] { triangles.ToArray() },
                normals.ToArray(), uv0.ToArray(), uv2.ToArray());
        }

        readonly struct Chart
        {
            readonly Vector2 origin;
            readonly Vector2 scale;

            internal Chart(Vector2 origin, float cell, float width, float height)
            {
                this.origin = origin;
                float longest = Mathf.Max(width, height);
                scale = new Vector2(cell * width / longest, cell * height / longest);
            }

            internal Vector2 At(float u, float v) => origin + new Vector2(u * scale.x, v * scale.y);
        }
    }
}
