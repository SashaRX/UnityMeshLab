// Program.cs — TriangleRays on the plugin (Embree) against TriangleRays on TriangleBvh (C#), on the same triangles and the same
// queries: build time, occlusion (Visibility's lines, wall tests), closest hit (Light Probes, Remesh & Bake, Vertex AO on the
// CPU), nearest point (transfer, Collision's measures). One thread and every thread. Answers compared query by query.
// Run: see README.md.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using SashaRX.UnityMeshLab;
using UnityEngine;

static class Program
{
    static readonly List<Vector3> V = new List<Vector3>();
    static readonly List<int> T = new List<int>();

    static void Box(Vector3 mn, Vector3 mx)
    {
        int b = V.Count;
        for (int i = 0; i < 8; i++) V.Add(new Vector3((i & 1) != 0 ? mx.x : mn.x, (i & 2) != 0 ? mx.y : mn.y, (i & 4) != 0 ? mx.z : mn.z));
        foreach (var k in new[] { 0, 2, 3, 0, 3, 1, 4, 5, 7, 4, 7, 6, 0, 1, 5, 0, 5, 4, 2, 6, 7, 2, 7, 3, 0, 4, 6, 0, 6, 2, 1, 3, 7, 1, 7, 5 }) T.Add(b + k);
    }

    static void Sphere(Vector3 c, float r, int seg, int rings, System.Random rnd)
    {
        int b = V.Count;
        for (int i = 0; i <= rings; i++)
            for (int j = 0; j < seg; j++)
            {
                double th = Math.PI * i / rings, ph = 2 * Math.PI * j / seg;
                float rr = r * (1 + 0.15f * (float)rnd.NextDouble());
                V.Add(c + new Vector3((float)(Math.Sin(th) * Math.Cos(ph)), (float)Math.Cos(th), (float)(Math.Sin(th) * Math.Sin(ph))) * rr);
            }
        for (int i = 0; i < rings; i++)
            for (int j = 0; j < seg; j++)
            {
                int a = b + i * seg + j, bb = b + i * seg + (j + 1) % seg, cc = a + seg, d = bb + seg;
                T.Add(a); T.Add(cc); T.Add(bb); T.Add(bb); T.Add(cc); T.Add(d);
            }
    }

    static void Ground(float size, float step)
    {
        int n = (int)(size / step), b = V.Count;
        for (int i = 0; i <= n; i++) for (int j = 0; j <= n; j++) V.Add(new Vector3(i * step, 0, j * step));
        for (int i = 0; i < n; i++)
            for (int j = 0; j < n; j++)
            {
                int a = b + i * (n + 1) + j;
                T.Add(a); T.Add(a + 1); T.Add(a + n + 1); T.Add(a + 1); T.Add(a + n + 2); T.Add(a + n + 1);
            }
    }

    // A 200 m level: ground, 14 × 14 rooms of thin walls with doorways and a ceiling, props (boxes, lumpy spheres) everywhere.
    static (Vector3[], int[]) Level(int props, System.Random rnd)
    {
        V.Clear(); T.Clear();
        Ground(200, 1f);
        for (int rx = 0; rx < 14; rx++)
            for (int rz = 0; rz < 14; rz++)
            {
                float x0 = 5 + rx * 13.5f, z0 = 5 + rz * 13.5f;
                Box(new Vector3(x0, 0, z0), new Vector3(x0 + 5, 3, z0 + .2f)); Box(new Vector3(x0 + 6.2f, 0, z0), new Vector3(x0 + 12, 3, z0 + .2f));
                Box(new Vector3(x0, 0, z0 + 11.8f), new Vector3(x0 + 12, 3, z0 + 12));
                Box(new Vector3(x0, 0, z0), new Vector3(x0 + .2f, 3, z0 + 5)); Box(new Vector3(x0, 0, z0 + 6.2f), new Vector3(x0 + .2f, 3, z0 + 12));
                Box(new Vector3(x0 + 11.8f, 0, z0), new Vector3(x0 + 12, 3, z0 + 12));
                Box(new Vector3(x0, 3, z0), new Vector3(x0 + 12, 3.2f, z0 + 12));
            }
        for (int p = 0; p < props; p++)
        {
            var c = new Vector3((float)rnd.NextDouble() * 195 + 2, (float)rnd.NextDouble() * 2.5f, (float)rnd.NextDouble() * 195 + 2);
            if (p % 3 == 0) Box(c, c + new Vector3(.3f + (float)rnd.NextDouble(), .3f + (float)rnd.NextDouble(), .3f + (float)rnd.NextDouble()));
            else Sphere(c, .2f + .5f * (float)rnd.NextDouble(), 20, 12, rnd);
        }
        return (V.ToArray(), T.ToArray());
    }

    // One dense closed model (a lumpy sphere), as a transfer or a bake sees it.
    static (Vector3[], int[]) Model(int seg, int rings, System.Random rnd)
    {
        V.Clear(); T.Clear();
        Sphere(Vector3.zero, 1, seg, rings, rnd);
        return (V.ToArray(), T.ToArray());
    }

    static Vector3 Direction(System.Random r)
    {
        while (true)
        {
            var d = new Vector3((float)r.NextDouble() * 2 - 1, (float)r.NextDouble() * 2 - 1, (float)r.NextDouble() * 2 - 1);
            float m = d.magnitude;
            if (m > .1f && m <= 1) return d / m;
        }
    }

    static double Ms(Action a)
    {
        var sw = Stopwatch.StartNew();
        a();
        return sw.Elapsed.TotalMilliseconds;
    }

    static void For(int n, int threads, Action<int> body)
    {
        if (threads == 1) { for (int i = 0; i < n; i++) body(i); return; }
        const int Block = 4096;
        Parallel.For(0, (n + Block - 1) / Block, new ParallelOptions { MaxDegreeOfParallelism = threads },
            c => { for (int i = c * Block, end = Math.Min(n, i + Block); i < end; i++) body(i); });
    }

    static void Main()
    {
        int threads = Environment.ProcessorCount;
        var rnd = new System.Random(7);
        TriangleRays.UseNative = true;
        if (!TriangleRays.NativeAvailable) { Console.WriteLine("meshlab-rays not found: put the built library beside the program."); return; }
        Console.WriteLine($"{threads} threads\n");
        Console.WriteLine("| Scene | Query | C# 1 thr | Embree 1 thr | × | C# all | Embree all | × | Answers |");
        Console.WriteLine("|---|---|---:|---:|---:|---:|---:|---:|---|");
        foreach (var (name, props) in new[] { ("level 0.4M", 900), ("level 1.2M", 3300) })
        {
            var (v, t) = Level(props, rnd);
            Bench(name, v, t, threads, rnd, true);
        }
        var (mv, mt) = Model(400, 250, rnd);
        Bench("model 0.2M", mv, mt, threads, rnd, false);
        Cutouts(threads, rnd);
    }

    // Visibility's lines through a level whose props are alpha-tested (TriangleAlphaClip): a 16 × 16 mask with holes, read at
    // UVs from the positions, tiled, Mirror on one axis.
    static void Cutouts(int threads, System.Random rnd)
    {
        var (verts, tris) = Level(900, rnd);
        int tc = tris.Length / 3;
        var texels = new byte[256];
        for (int i = 0; i < texels.Length; i++) texels[i] = (byte)(rnd.Next(3) == 0 ? 20 : 230);
        var clip = new TriangleAlphaClip
        {
            maskOf = new int[tc], uvs = new Vector2[verts.Length], texels = texels,
            masks = new[] { new TriangleAlphaClip.Mask { width = 16, height = 16, threshold = TriangleAlphaClip.Threshold(.5f),
                scaleOffset = new Vector4(1.5f, 2f, .1f, 0f), wrapV = TriangleAlphaClip.Mirror } },
        };
        // The ground and the rooms stay solid; the props (after them) take the mask.
        int firstProp = 200 * 200 * 2 + 14 * 14 * 7 * 12;
        for (int f = 0; f < tc; f++) clip.maskOf[f] = f >= firstProp ? 0 : -1;
        for (int v = 0; v < verts.Length; v++) clip.uvs[v] = new Vector2(verts[v].x + verts[v].y * .37f, verts[v].z - verts[v].y * .21f);
        TriangleRays managed = null, native = null;
        TriangleRays.UseNative = false;
        double bm = Ms(() => managed = TriangleRays.Build(verts, tris, clip));
        TriangleRays.UseNative = true;
        double bn = Ms(() => native = TriangleRays.Build(verts, tris, clip));
        string name = "level 0.4M cutouts";
        Console.WriteLine($"| {name} ({tc:N0} tris) | build | {bm:F0} ms | {bn:F0} ms | {bm / bn:F1} | | | | {(native.Native ? "" : "NOT NATIVE")} |");
        const int n = 1_000_000;
        var o = new Vector3[n]; var d = new Vector3[n]; var l = new float[n];
        for (int i = 0; i < n; i++)
        {
            var a = new Vector3((float)rnd.NextDouble() * 200, (float)rnd.NextDouble() * 3, (float)rnd.NextDouble() * 200);
            var b = a + new Vector3((float)rnd.NextDouble() * 60 - 30, 0, (float)rnd.NextDouble() * 60 - 30);
            b.y = 1.7f;
            var s = b - a; l[i] = s.magnitude; o[i] = a; d[i] = s / l[i];
        }
        var om = new bool[n]; var on = new bool[n];
        Row(name, "occluded", n, threads, i => om[i] = managed.Occluded(o[i], d[i], l[i]), i => on[i] = native.Occluded(o[i], d[i], l[i]),
            () => Compare(n, i => om[i] == on[i]));
        native.Dispose();
    }

    static void Bench(string name, Vector3[] verts, int[] tris, int threads, System.Random rnd, bool level)
    {
        TriangleRays managed = null, native = null;
        TriangleRays.UseNative = false;
        double bm = Ms(() => managed = TriangleRays.Build(verts, tris));
        TriangleRays.UseNative = true;
        double bn = Ms(() => native = TriangleRays.Build(verts, tris));
        Console.WriteLine($"| {name} ({tris.Length / 3:N0} tris) | build | {bm:F0} ms | {bn:F0} ms | {bm / bn:F1} | | | | |");

        int n = level ? 1_000_000 : 500_000;
        var o = new Vector3[n];
        var d = new Vector3[n];
        var l = new float[n];
        for (int i = 0; i < n; i++)
        {
            Vector3 a, b;
            if (level)
            {
                a = new Vector3((float)rnd.NextDouble() * 200, (float)rnd.NextDouble() * 3, (float)rnd.NextDouble() * 200);
                b = a + new Vector3((float)rnd.NextDouble() * 60 - 30, 0, (float)rnd.NextDouble() * 60 - 30);
                b.y = 1.7f;
            }
            else { a = Direction(rnd) * 1.5f; b = Direction(rnd) * .3f; }
            var s = b - a;
            l[i] = s.magnitude; o[i] = a; d[i] = s / l[i];
        }
        var om = new bool[n]; var on = new bool[n];
        Row(name, "occluded", n, threads, i => om[i] = managed.Occluded(o[i], d[i], l[i]), i => on[i] = native.Occluded(o[i], d[i], l[i]), () => Compare(n, i => om[i] == on[i]));

        for (int i = 0; i < n; i++) { d[i] = Direction(rnd); l[i] = 50; }
        var hm = new TriangleBvh.RayHit[n]; var hn = new TriangleBvh.RayHit[n];
        Row(name, "closest hit", n, threads, i => hm[i] = managed.Raycast(o[i], d[i], l[i]), i => hn[i] = native.Raycast(o[i], d[i], l[i]),
            () => Compare(n, i => (hm[i].triangleIndex < 0) == (hn[i].triangleIndex < 0) && (hm[i].triangleIndex < 0 || Math.Abs(hm[i].t - hn[i].t) <= 1e-4f * Math.Max(1, hm[i].t))));

        int tc = tris.Length / 3;
        for (int i = 0; i < n; i++)
        {
            int f = rnd.Next(tc) * 3;
            var c = (verts[tris[f]] + verts[tris[f + 1]] + verts[tris[f + 2]]) / 3f;
            o[i] = c + Direction(rnd) * (level ? .5f : .02f) * (float)rnd.NextDouble();
            l[i] = level ? 2f : 1f;
        }
        var nm = new TriangleBvh.HitResult[n]; var nn = new TriangleBvh.HitResult[n];
        Row(name, "nearest point", n, threads, i => nm[i] = managed.FindNearest(o[i], l[i]), i => nn[i] = native.FindNearest(o[i], l[i]),
            () => Compare(n, i => (nm[i].triangleIndex < 0) == (nn[i].triangleIndex < 0) && (nm[i].triangleIndex < 0 || Math.Abs(nm[i].distSq - nn[i].distSq) <= 1e-6f * Math.Max(1, nm[i].distSq))));
        native.Dispose();
    }

    static string Compare(int n, Func<int, bool> same)
    {
        int differ = 0;
        for (int i = 0; i < n; i++) if (!same(i)) differ++;
        return differ == 0 ? $"all {n:N0} alike" : $"{differ:N0} of {n:N0} differ";
    }

    static void Row(string scene, string query, int n, int threads, Action<int> managed, Action<int> native, Func<string> compare)
    {
        For(n, threads, managed); For(n, threads, native); // warm-up: JIT, caches
        double m1 = Ms(() => For(n, 1, managed)), n1 = Ms(() => For(n, 1, native));
        double mt = Ms(() => For(n, threads, managed)), nt = Ms(() => For(n, threads, native));
        Console.WriteLine($"| {scene} | {query} ({n / 1000:N0}k) | {m1:F0} ms | {n1:F0} ms | {m1 / n1:F1} | {mt:F0} ms | {nt:F0} ms | {mt / nt:F1} | {compare()} |");
    }
}
