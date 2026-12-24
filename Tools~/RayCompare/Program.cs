// Program.cs — Embree against the backends built by Backends/build.sh and TriangleBvh in C#, on the same triangles and the same
// queries. "Compare speed <scene> <backend dir> <embree library>" or "Compare answers <scene> ...": the scenes are in Scenes.cs.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using SashaRX.UnityMeshLab;
using UnityEngine;

static class Program {
    const int N = 300_000, Rounds = 5;

    static float R(System.Random r) => (float)r.NextDouble();
    static Vector3 Direction(System.Random r) {
        while (true) {
            var d = new Vector3(R(r) * 2 - 1, R(r) * 2 - 1, R(r) * 2 - 1);
            float m = d.magnitude;
            if (m > .1f && m <= 1) return d / m;
        }
    }
    static double Ms(Action a) { var sw = Stopwatch.StartNew(); a(); return sw.Elapsed.TotalMilliseconds; }
    static Ray Segment(Vector3 a, Vector3 b) { var s = b - a; float l = s.magnitude; return new Ray { o = a, d = s / l, max = l }; }

    static int Main(string[] a) {
        string mode = a[0], scene = a[1], dir = a[2], embree = a[3];
        var (v, t) = Scenes.Make(scene);
        var backends = new List<Backend> { new Library("Embree", embree) };
        foreach (var (name, file) in new[] { ("tinybvh", "libtiny4.so"), ("tinybvh HQ", "libtiny4hq.so"), ("tinybvh watertight", "libtiny2wt.so"),
            ("Burst (port)", "libburst_port.so"), ("four-wide (own)", "libwide.so") })
            if (File.Exists(Path.Combine(dir, file))) backends.Add(new Library(name, Path.Combine(dir, file)));
        backends.Add(new Managed());
        Console.WriteLine($"## {Path.GetFileNameWithoutExtension(scene)}: {t.Length / 3:N0} triangles, {N:N0} queries of a kind, {Environment.ProcessorCount} threads");
        if (mode == "speed") Speed(v, t, backends); else Answers.Run(v, t, backends);
        return 0;
    }

    internal static TriangleBvh Tree;
    internal static void Build(Vector3[] v, int[] t, List<Backend> backends, bool time) {
        double tree = double.MaxValue;
        for (int r = 0; r < (time ? Rounds : 1); r++) tree = Math.Min(tree, Ms(() => Tree = new TriangleBvh(v, t)));
        foreach (var b in backends) {
            double best = double.MaxValue;
            for (int r = 0; r < (time ? Rounds : 1); r++) { if (r > 0) b.Free(); best = Math.Min(best, Ms(() => b.Build(v, t, Tree))); }
            if (!time) continue;
            string over = b is Managed ? $"{tree:F0}" : ((Library)b).OverTree ? $"{tree + best:F0} (C# tree {tree:F0})" : $"{best:F0}";
            Console.WriteLine($"build | {b.name} | {over} ms");
        }
    }

    static void Speed(Vector3[] v, int[] t, List<Backend> backends) {
        Build(v, t, backends, true);
        var q = new Queries(v, t);
        var bits = new byte[N]; var hits = new Hit[N]; var near = new Near[N];
        foreach (var (kind, run) in new (string, Action<Backend, int>)[] {
            ("sight line", (b, n) => b.Occluded(q.sight, bits, n)), ("hemisphere occlusion", (b, n) => b.Occluded(q.hemisphere, bits, n)),
            ("closest hit", (b, n) => b.Intersect(q.free, hits, n)), ("nearest point", (b, n) => b.Nearest(q.points, q.reach, near, n)) })
            foreach (int threads in new[] { 1, Environment.ProcessorCount }) {
                var best = backends.ToDictionary(b => b, b => double.MaxValue); var worst = backends.ToDictionary(b => b, b => 0.0);
                foreach (var b in backends) run(b, Environment.ProcessorCount); // warm-up
                // The backends take turns, so a slow moment of the machine does not fall on one of them.
                for (int r = 0; r < Rounds; r++) foreach (var b in backends) { double ms = Ms(() => run(b, threads)); best[b] = Math.Min(best[b], ms); worst[b] = Math.Max(worst[b], ms); }
                double e = best[backends[0]];
                foreach (var b in backends) {
                    if (kind == "nearest point" && near.Length > 0) { b.Nearest(q.points, q.reach, near, 1); if (near[0].triangle == -2) continue; }
                    Console.WriteLine($"{kind} | {threads} thr | {b.name} | {best[b]:F1} ms | worst {worst[b]:F1} | {N / best[b] / 1000:F2} M/s | {best[b] / e:F2} x Embree's time");
                }
            }
    }
}

// The same queries for every backend, from a seed. Segments between points in the scene (Visibility's lines), short rays over the
// hemisphere of surface points (ambient occlusion, a CPU bake), long rays in any direction, points near the surface.
sealed class Queries {
    internal readonly Ray[] sight, hemisphere, free;
    internal readonly Vector3[] points; internal readonly float[] reach;
    const int N = 300_000;
    internal Queries(Vector3[] v, int[] t) {
        var rnd = new System.Random(11);
        float R() => (float)rnd.NextDouble();
        Vector3 Dir() { while (true) { var d = new Vector3(R() * 2 - 1, R() * 2 - 1, R() * 2 - 1); float m = d.magnitude; if (m > .1f && m <= 1) return d / m; } }
        Vector3 lo = v[0], hi = v[0];
        foreach (var p in v) { lo = Vector3.Min(lo, p); hi = Vector3.Max(hi, p); }
        var size = hi - lo; float diagonal = size.magnitude; bool level = size.x > 100 && size.x < 300 && size.y < 5, ball = Math.Abs(size.x - size.y) < .2f * size.x;
        sight = new Ray[N]; hemisphere = new Ray[N]; free = new Ray[N]; points = new Vector3[N]; reach = new float[N];
        Vector3 Inside() => lo + new Vector3(R() * size.x, R() * size.y, R() * size.z);
        for (int i = 0; i < N; i++) {
            Vector3 a, b;
            if (level) { a = new Vector3(R() * 200, R() * 3, R() * 200); b = a + new Vector3(R() * 60 - 30, 0, R() * 60 - 30); b.y = 1.7f; }
            else if (ball) { a = Dir() * 1.5f; b = Dir() * .3f; }
            else { a = Inside(); b = Inside(); }
            var s = b - a; float l = s.magnitude;
            sight[i] = new Ray { o = a, d = s / l, max = l };
            free[i] = new Ray { o = a, d = Dir(), max = diagonal };
            Vector3 x, n;
            while (true) {
                int f = rnd.Next(t.Length / 3) * 3; float u = R(), w = R(); if (u + w > 1) { u = 1 - u; w = 1 - w; }
                Vector3 A = v[t[f]], ab = v[t[f + 1]] - A, ac = v[t[f + 2]] - A;
                n = Vector3.Cross(ab, ac); float m = n.magnitude; if (!(m > 1e-12f)) continue;
                n = n / m; if (R() < .5f) n = -n; x = A + ab * u + ac * w; break;
            }
            var d = Dir(); if (Vector3.Dot(d, n) < 0) d = -d;
            float scale = level ? 100f : diagonal;
            hemisphere[i] = new Ray { o = x + n * (scale * 1e-5f), d = d, max = scale * .05f };
            points[i] = x + Dir() * (scale * .005f * R()); reach[i] = scale * .02f;
        }
    }
}
