using System;
using System.Collections.Generic;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    /// <summary>
    /// Furniture-like LOD0 surfaces for the LOD0 match: boards that butt against each other
    /// (their hidden faces lie in one plane), a thin back, a door a little off the carcass, a
    /// thin bent shell, a cushion resting on a board, legs that end inside it. Every grid is a
    /// lightmap chart of its own, the charts packed on shelves; UV0 is the same packing
    /// mirrored in U, with equal parts sharing one place where a model would share texture.
    /// </summary>
    internal static class LodFurnitureShapes
    {
        sealed class Chart { public int first, count; public float w, h; public string uv0Key; }

        sealed class Builder
        {
            public readonly List<Vector3> P = new List<Vector3>(), N = new List<Vector3>();
            public readonly List<Vector2> local = new List<Vector2>();
            public readonly List<int> T = new List<int>();
            public readonly List<Chart> charts = new List<Chart>();

            /// <summary>A grid over (u,v) in [0,1]²: its own vertices and one chart; flat is the chart's coordinates in world units.</summary>
            public void Grid(int nu, int nv, Func<float, float, Vector3> position, Func<float, float, Vector3> normal,
                Func<float, float, Vector2> flat, string uv0Key = null)
            {
                nu = Math.Max(1, nu); nv = Math.Max(1, nv);
                int first = P.Count;
                Vector2 low = new Vector2(float.MaxValue, float.MaxValue), high = -low;
                for (int j = 0; j <= nv; j++)
                    for (int i = 0; i <= nu; i++) {
                        float u = (float)i / nu, v = (float)j / nv;
                        var p = position(u, v);
                        P.Add(new Vector3(p.x + 0f, p.y + 0f, p.z + 0f)); N.Add(normal(u, v).normalized);
                        var c = flat(u, v); local.Add(c); low = Vector2.Min(low, c); high = Vector2.Max(high, c);
                    }
                for (int k = first; k < P.Count; k++) local[k] -= low;
                var size = high - low;
                int firstTriangle = T.Count;
                for (int j = 0; j < nv; j++)
                    for (int i = 0; i < nu; i++) {
                        int a = first + j * (nu + 1) + i, b = a + 1, d = a + nu + 1, c = d + 1;
                        Add(a, b, c); Add(a, c, d);
                    }
                // One winding in the chart too: mirror its coordinates when they run against the surface.
                double area = 0;
                for (int t = firstTriangle; t < T.Count; t += 3) {
                    Vector2 a = local[T[t]], b = local[T[t + 1]], c = local[T[t + 2]];
                    area += (b.x - a.x) * (c.y - a.y) - (b.y - a.y) * (c.x - a.x);
                }
                if (area < 0) for (int k = first; k < P.Count; k++) local[k] = new Vector2(size.x - local[k].x, local[k].y);
                charts.Add(new Chart { first = first, count = P.Count - first, w = size.x, h = size.y, uv0Key = uv0Key });
            }

            void Add(int a, int b, int c)
            {
                var n = Vector3.Cross(P[b] - P[a], P[c] - P[a]);
                if (!(n.sqrMagnitude > 1e-18f)) return;
                if (Vector3.Dot(n, N[a] + N[b] + N[c]) < 0) { T.Add(a); T.Add(c); T.Add(b); }
                else { T.Add(a); T.Add(b); T.Add(c); }
            }

            public void Box(Vector3 min, Vector3 max, float cell, string uv0Key = null)
            {
                var size = max - min;
                for (int axis = 0; axis < 3; axis++)
                    for (int side = 0; side < 2; side++) {
                        int ua = (axis + 1) % 3, va = (axis + 2) % 3;
                        float at = side == 0 ? min[axis] : max[axis];
                        var n = Vector3.zero; n[axis] = side == 0 ? -1 : 1;
                        float w = size[ua], h = size[va];
                        Vector3 At(float u, float v) { var p = Vector3.zero; p[axis] = at; p[ua] = min[ua] + u * w; p[va] = min[va] + v * h; return p; }
                        Grid(Cells(w, cell), Cells(h, cell), At, (u, v) => n, (u, v) => new Vector2(u * w, v * h),
                            uv0Key == null ? null : uv0Key + ":" + axis + side);
                    }
            }

            static int Cells(float length, float cell) => Math.Max(1, Mathf.CeilToInt(length / cell - 1e-4f));

            /// <summary>A thin shell bent around a vertical axis: outer and inner faces, and the rim.</summary>
            public void BentPanel(Vector3 centre, float radius, float halfAngle, float height, float thickness, float cell)
            {
                float outer = radius + thickness * .5f, inner = radius - thickness * .5f;
                int na = Cells(2 * halfAngle * radius, cell), nh = Cells(height, cell);
                Vector3 Radial(float a) => new Vector3(Mathf.Sin(a), 0, Mathf.Cos(a));
                float A(float u) => -halfAngle + 2 * halfAngle * u;
                Grid(na, nh, (u, v) => centre + Radial(A(u)) * outer + Vector3.up * (v * height), (u, v) => Radial(A(u)),
                    (u, v) => new Vector2(A(u) * outer, v * height));
                Grid(na, nh, (u, v) => centre + Radial(A(u)) * inner + Vector3.up * (v * height), (u, v) => -Radial(A(u)),
                    (u, v) => new Vector2(A(u) * inner, v * height));
                foreach (float y in new[] { 0f, height })
                    Grid(na, 1, (u, v) => centre + Radial(A(u)) * (inner + v * thickness) + Vector3.up * y, (u, v) => y > 0 ? Vector3.up : Vector3.down,
                        (u, v) => new Vector2(A(u) * radius, v * thickness));
                foreach (float u0 in new[] { 0f, 1f }) {
                    var side = Vector3.Cross(Vector3.up, Radial(A(u0))) * (u0 > 0 ? 1 : -1);
                    Grid(1, nh, (u, v) => centre + Radial(A(u0)) * (inner + u * thickness) + Vector3.up * (v * height), (u, v) => side,
                        (u, v) => new Vector2(u * thickness, v * height));
                }
            }

            /// <summary>A cushion: a rounded box as one chart around its middle and a seam down one side.</summary>
            public void Cushion(Vector3 centre, Vector3 half, int columns, int rows, float roundness = .35f)
            {
                Vector3 At(float u, float v)
                {
                    float lon = u * 2 * Mathf.PI, lat = (v - .5f) * Mathf.PI;
                    float cx = Mathf.Cos(lat) * Mathf.Cos(lon), cy = Mathf.Sin(lat), cz = Mathf.Cos(lat) * Mathf.Sin(lon);
                    return new Vector3(Pow(cx) * half.x, Pow(cy) * half.y, Pow(cz) * half.z);
                }
                float Pow(float x) => Mathf.Sign(x) * Mathf.Pow(Mathf.Abs(x), roundness + (1 - roundness) * .5f);
                Vector3 Normal(float u, float v)
                {
                    const float e = 1e-3f;
                    var du = At(Mathf.Min(1, u + e), v) - At(Mathf.Max(0, u - e), v);
                    var dv = At(u, Mathf.Min(1, v + e)) - At(u, Mathf.Max(0, v - e));
                    var n = Vector3.Cross(dv, du);
                    var p = At(u, v);
                    if (!(n.sqrMagnitude > 1e-20f)) n = new Vector3(0, p.y, 0);
                    if (Vector3.Dot(n, p) < 0) n = -n;
                    return n;
                }
                float girth = 2 * Mathf.PI * Mathf.Sqrt((half.x * half.x + half.z * half.z) * .5f), span = Mathf.PI * Mathf.Sqrt((half.y * half.y + half.x * half.z) * .5f);
                Grid(columns, rows, (u, v) => centre + At(u, v), Normal, (u, v) => new Vector2(u * girth, v * span));
            }

            /// <summary>An upright leg: its side as one chart with a seam, and two caps.</summary>
            public void Leg(Vector3 foot, float radius, float height, int sides, int rings)
            {
                Vector3 Radial(float u) => new Vector3(Mathf.Cos(u * 2 * Mathf.PI), 0, Mathf.Sin(u * 2 * Mathf.PI));
                Grid(sides, rings, (u, v) => foot + Radial(u) * radius + Vector3.up * (v * height), (u, v) => Radial(u),
                    (u, v) => new Vector2(u * 2 * Mathf.PI * radius, v * height));
                foreach (float y in new[] { 0f, height })
                    Grid(sides, 2, (u, v) => foot + Radial(u) * (radius * v) + Vector3.up * y, (u, v) => y > 0 ? Vector3.up : Vector3.down,
                        (u, v) => new Vector2(Radial(u).x, Radial(u).z) * (radius * v));
            }

            public LodSurface Surface()
            {
                var uv2 = Pack(c => null, widestFirst: false);
                // The texture is laid out on its own: other shelves than the lightmap's, so a chart's place in
                // UV0 says nothing of its place in UV2, and mirrored in U, which turns every chart over in UV0
                // only (the transfer reads UV0 by place, not by winding).
                var uv0 = Pack(c => c.uv0Key, widestFirst: true);
                for (int i = 0; i < uv0.Length; i++) uv0[i] = new Vector2(1 - uv0[i].x, uv0[i].y);
                return new LodSurface(P.ToArray(), new[] { T.ToArray() }, N.ToArray(), uv0, uv2);
            }

            /// <summary>Charts on shelves, tallest or widest first, four texels of a 1024 atlas apart; charts with one key share one place.</summary>
            Vector2[] Pack(Func<Chart, string> key, bool widestFirst)
            {
                var places = new List<(float w, float h, List<Chart> charts)>();
                var byKey = new Dictionary<string, int>();
                foreach (var chart in charts) {
                    string k = key(chart);
                    if (k != null && byKey.TryGetValue(k, out int at)) {
                        var place = places[at];
                        place.charts.Add(chart);
                        places[at] = (Mathf.Max(place.w, chart.w), Mathf.Max(place.h, chart.h), place.charts);
                        continue;
                    }
                    if (k != null) byKey[k] = places.Count;
                    places.Add((chart.w, chart.h, new List<Chart> { chart }));
                }
                var order = new List<int>();
                for (int i = 0; i < places.Count; i++) order.Add(i);
                order.Sort((a, b) => {
                    float first = widestFirst ? places[a].w : places[a].h, second = widestFirst ? places[b].w : places[b].h;
                    return second != first ? second.CompareTo(first) : a.CompareTo(b);
                });
                double area = 0; float widest = 0;
                foreach (var place in places) { area += (double)place.w * place.h; widest = Mathf.Max(widest, place.w); }
                float side = Mathf.Max(widest, (float)Math.Sqrt(area)) * 1.05f;
                var origin = new Vector2[places.Count];
                while (true) {
                    float pad = side * 4f / 1024f, x = pad, y = pad, row = 0;
                    bool fits = true;
                    foreach (int i in order) {
                        var place = places[i];
                        if (x + place.w + pad > side) { x = pad; y += row + pad; row = 0; }
                        if (x + place.w + pad > side || y + place.h + pad > side) { fits = false; break; }
                        origin[i] = new Vector2(x, y);
                        x += place.w + pad; row = Mathf.Max(row, place.h);
                    }
                    if (fits) break;
                    side *= 1.05f;
                }
                var uv = new Vector2[P.Count];
                for (int i = 0; i < places.Count; i++)
                    foreach (var chart in places[i].charts)
                        for (int k = chart.first; k < chart.first + chart.count; k++) uv[k] = (origin[i] + local[k]) / side;
                return uv;
            }
        }

        /// <summary>A wardrobe 0.8 × 2 × 0.5 m of 18 mm boards: sides, top and bottom butt-jointed, four shelves alike (one place in UV0), a 4 mm back, a door 2 mm off the carcass.</summary>
        internal static LodSurface Cabinet(float cell = .05f)
        {
            const float w = .8f, h = 2f, d = .5f, t = .018f;
            var b = new Builder();
            b.Box(new Vector3(0, 0, 0), new Vector3(t, h, d), cell);
            b.Box(new Vector3(w - t, 0, 0), new Vector3(w, h, d), cell);
            b.Box(new Vector3(t, h - t, 0), new Vector3(w - t, h, d), cell);
            b.Box(new Vector3(t, 0, 0), new Vector3(w - t, t, d), cell);
            for (int k = 1; k <= 4; k++)
                b.Box(new Vector3(t, k * .39f, .02f), new Vector3(w - t, k * .39f + t, d), cell, "shelf");
            b.Box(new Vector3(0, 0, -.004f), new Vector3(w, h, 0), cell);
            b.Box(new Vector3(0, 0, d + .002f), new Vector3(w, h, d + .002f + t), cell);
            return b.Surface();
        }

        /// <summary>A chair: a seat board on four legs that end inside it, a cushion resting on the board, a 12 mm bent back.</summary>
        internal static LodSurface Chair(float cell = .025f)
        {
            var b = new Builder();
            b.Box(new Vector3(-.22f, .42f, -.22f), new Vector3(.22f, .44f, .22f), cell);
            foreach (float x in new[] { -.19f, .19f })
                foreach (float z in new[] { -.19f, .19f })
                    b.Leg(new Vector3(x, 0, z), .018f, .43f, 12, 8);
            b.Cushion(new Vector3(0, .475f, 0), new Vector3(.21f, .036f, .21f), 48, 20);
            b.BentPanel(new Vector3(0, .46f, -.84f), .62f, .36f, .42f, .012f, cell);
            return b.Surface();
        }
    }
}
