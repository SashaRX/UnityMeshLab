// Answers.cs — how the backends' answers differ, and who is right: a disputed ray is judged against every triangle in double.
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

static class Answers {
    static Vector3[] V; static int[] T;

    // Every triangle against one ray in double, Woop's test. best: the closest hit in [0, max); margin: how near a ray that decides
    // comes to an edge (the smallest weight of the triangle hit), and to the segment's end.
    static double Judge(in Ray r, out int triangle) {
        double best = double.MaxValue; triangle = -1;
        double[] d = { r.d.x, r.d.y, r.d.z }, o = { r.o.x, r.o.y, r.o.z };
        int kz = Math.Abs(d[0]) > Math.Abs(d[1]) ? Math.Abs(d[0]) > Math.Abs(d[2]) ? 0 : 2 : Math.Abs(d[1]) > Math.Abs(d[2]) ? 1 : 2, kx = (kz + 1) % 3, ky = (kx + 1) % 3;
        double sx = d[kx] / d[kz], sy = d[ky] / d[kz], sz = 1 / d[kz];
        for (int f = 0; f < T.Length; f += 3) {
            Vector3 a = V[T[f]], b = V[T[f + 1]], c = V[T[f + 2]];
            double az = a[kz] - o[kz], bz = b[kz] - o[kz], cz = c[kz] - o[kz];
            double ax = a[kx] - o[kx] - sx * az, ay = a[ky] - o[ky] - sy * az, bx = b[kx] - o[kx] - sx * bz, by = b[ky] - o[ky] - sy * bz, cx = c[kx] - o[kx] - sx * cz, cy = c[ky] - o[ky] - sy * cz;
            double u = cx * by - cy * bx, v = ax * cy - ay * cx, w = bx * ay - by * ax;
            if ((u < 0 || v < 0 || w < 0) && (u > 0 || v > 0 || w > 0)) continue;
            double det = u + v + w; if (det == 0) continue;
            double t = (u * az + v * bz + w * cz) * sz / det;
            if (t >= 0 && t < r.max && t < best) { best = t; triangle = f / 3; }
        }
        return best;
    }

    // The distance from p to the nearest triangle, in double: the plane where p falls inside, else the nearest of the three sides.
    static double JudgePoint(Vector3 p) {
        double best = double.MaxValue;
        for (int f = 0; f < T.Length; f += 3) {
            var c = new double[3][]; for (int k = 0; k < 3; k++) { var w = V[T[f + k]]; c[k] = new[] { (double)w.x - p.x, (double)w.y - p.y, (double)w.z - p.z }; }
            double Dot(double[] a, double[] b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
            double[] Sub(double[] a, double[] b) => new[] { a[0] - b[0], a[1] - b[1], a[2] - b[2] };
            double[] Cross(double[] a, double[] b) => new[] { a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0] };
            var n = Cross(Sub(c[1], c[0]), Sub(c[2], c[0])); double nn = Dot(n, n);
            if (nn > 0) {
                bool inside = true;
                for (int k = 0; k < 3; k++) if (Dot(Cross(c[k], c[(k + 1) % 3]), n) < 0) inside = false;
                if (inside) { double h = Dot(n, c[0]); best = Math.Min(best, h * h / nn); }
            }
            for (int k = 0; k < 3; k++) {
                var e = Sub(c[(k + 1) % 3], c[k]); double ee = Dot(e, e), t = ee > 0 ? Math.Clamp(-Dot(c[k], e) / ee, 0, 1) : 0;
                var q = new[] { c[k][0] + t * e[0], c[k][1] + t * e[1], c[k][2] + t * e[2] }; best = Math.Min(best, Dot(q, q));
            }
        }
        return Math.Sqrt(best);
    }

    static void Occlusion(string kind, Ray[] rays, List<Backend> backends) {
        int n = rays.Length; var truth = new byte[n]; var mine = new byte[n];
        backends[0].Occluded(rays, truth, Environment.ProcessorCount);
        foreach (var b in backends.Skip(1)) {
            b.Occluded(rays, mine, Environment.ProcessorCount);
            var differ = Enumerable.Range(0, n).Where(i => mine[i] != truth[i]).ToList();
            var judged = differ.Take(60).ToList(); int wrong = 0, embreeWrong = 0;
            foreach (int i in judged) { Judge(rays[i], out int f); if (f >= 0 == (mine[i] != 0)) embreeWrong++; else wrong++; }
            if (b == backends[1]) Console.WriteLine($"{kind} | Embree blocks {truth.Count(x => x != 0)} of {n:N0}");
            Console.WriteLine($"{kind} | {b.name} | {differ.Count} of {n:N0} differ ({differ.Count(i => mine[i] == 0)} let through) | judged {judged.Count}: it errs {wrong}, Embree errs {embreeWrong}");
        }
    }

    static void Closest(string kind, Ray[] rays, List<Backend> backends) {
        int n = rays.Length; var truth = new Hit[n]; var mine = new Hit[n];
        backends[0].Intersect(rays, truth, Environment.ProcessorCount);
        foreach (var b in backends.Skip(1)) {
            b.Intersect(rays, mine, Environment.ProcessorCount);
            int tie = 0; double worst = 0; var differ = new List<int>();
            for (int i = 0; i < n; i++) {
                bool h = mine[i].triangle >= 0, e = truth[i].triangle >= 0;
                double off = h && e ? Math.Abs(mine[i].t - truth[i].t) / Math.Max(1e-3, truth[i].t) : 0;
                if (h != e || off > 1e-3) { differ.Add(i); continue; }
                worst = Math.Max(worst, off); if (h && mine[i].triangle != truth[i].triangle) tie++;
            }
            var judged = differ.Take(60).ToList(); int wrong = 0, embreeWrong = 0;
            foreach (int i in judged) {
                double t = Judge(rays[i], out int f);
                bool Right(Hit h) => h.triangle < 0 ? f < 0 : f >= 0 && Math.Abs(h.t - t) <= 1e-3 * Math.Max(1e-3, t);
                if (!Right(mine[i])) wrong++; if (!Right(truth[i])) embreeWrong++;
            }
            Console.WriteLine($"{kind} | {b.name} | {differ.Count} of {n:N0} differ | {tie} name another triangle at the same place | largest distance error {worst:E1} | judged {judged.Count}: it errs {wrong}, Embree errs {embreeWrong}");
        }
    }

    static void Points(Queries q, List<Backend> backends) {
        int n = q.points.Length; var truth = new Near[n]; var mine = new Near[n];
        backends[0].Nearest(q.points, q.reach, truth, Environment.ProcessorCount);
        foreach (var b in backends.Skip(1)) {
            b.Nearest(q.points, q.reach, mine, Environment.ProcessorCount); if (mine[0].triangle == -2) continue;
            int tie = 0; double worst = 0; var differ = new List<int>();
            for (int i = 0; i < n; i++) {
                if (mine[i].triangle < 0 != truth[i].triangle < 0) { differ.Add(i); continue; }
                if (mine[i].triangle < 0) continue;
                double off = Math.Abs(Math.Sqrt(mine[i].distSq) - Math.Sqrt(truth[i].distSq)) / q.reach[i]; worst = Math.Max(worst, off);
                if (off > 1e-4) differ.Add(i); else if (mine[i].triangle != truth[i].triangle) tie++;
            }
            var judged = differ.Take(60).ToList(); int wrong = 0, embreeWrong = 0;
            foreach (int i in judged) {
                double d = JudgePoint(q.points[i]), reach = q.reach[i]; bool none = d >= reach;
                bool Right(Near h) => h.triangle < 0 ? d >= reach * (1 - 1e-4) : Math.Abs(Math.Sqrt(h.distSq) - d) <= 1e-4 * reach;
                if (!Right(mine[i])) wrong++; if (!Right(truth[i])) embreeWrong++;
            }
            Console.WriteLine($"nearest point | {b.name} | {differ.Count} of {n:N0} differ | {tie} name another triangle at the same distance | largest difference {worst:E1} of the reach | judged {judged.Count}: it errs {wrong}, Embree errs {embreeWrong}");
        }
    }

    // Rays aimed at the vertices and edges two triangles share, from the point given: each must be stopped.
    static Ray[] AtEdges(Func<Vector3, Vector3> from, int n) {
        var rnd = new System.Random(5); var r = new Ray[n];
        for (int i = 0; i < n; i++) {
            int f = rnd.Next(T.Length / 3) * 3, k = rnd.Next(3);
            Vector3 a = V[T[f + k]], b = V[T[f + (k + 1) % 3]]; float w = i % 3 == 0 ? 0 : i % 3 == 1 ? .5f : (float)rnd.NextDouble();
            Vector3 at = a + (b - a) * w, o = from(at), s = at - o; float l = s.magnitude;
            if (!(l > 1e-6f)) { i--; continue; }
            r[i] = new Ray { o = o, d = s / l, max = l * 1.5f };
        }
        return r;
    }
    static void Leaks(string what, Ray[] rays, List<Backend> backends) {
        var bits = new byte[rays.Length]; var hits = new Hit[rays.Length];
        foreach (var b in backends) {
            b.Occluded(rays, bits, Environment.ProcessorCount); b.Intersect(rays, hits, Environment.ProcessorCount);
            Console.WriteLine($"leaks, {what} | {b.name} | occlusion {bits.Count(x => x == 0)}, closest hit {hits.Count(h => h.triangle < 0)} of {rays.Length:N0} slip through");
        }
    }

    internal static void Run(Vector3[] v, int[] t, List<Backend> backends) {
        V = v; T = t;
        Program.Build(v, t, backends, false);
        var q = new Queries(v, t);
        Occlusion("sight line", q.sight, backends);
        Occlusion("hemisphere occlusion", q.hemisphere, backends);
        Closest("closest hit", q.free, backends);
        Points(q, backends);
        if (v.Length < 110_000 && Math.Abs(v[0].x) < 2) { // the model: closed, so nothing may leave it
            var rnd = new System.Random(3);
            // At its two poles the model is open: a ring of vertices at different heights on the axis.
            bool OffThePoles(Ray r) { var p = r.o + r.d * (r.max / 1.5f); return p.x * p.x + p.z * p.z > .0025f; }
            Leaks("closed model, from inside", AtEdges(_ => new Vector3((float)rnd.NextDouble() * .4f - .2f, (float)rnd.NextDouble() * .4f - .2f, (float)rnd.NextDouble() * .4f - .2f), 1_000_000).Where(OffThePoles).ToArray(), backends);
        }
        else if (v[0].sqrMagnitude == 0) { // the level: its ground is a grid without holes
            (V, T) = (v, t.Take(200 * 200 * 6).ToArray());
            var rnd = new System.Random(3);
            // An outer edge of the ground belongs to one triangle only: a ray there may pass.
            bool Inner(Ray r) { var p = r.o + r.d * (r.max / 1.5f); return p.x > .5f && p.z > .5f && p.x < 199.5f && p.z < 199.5f; }
            Leaks("ground from above, slanted", AtEdges(p => p + new Vector3((float)rnd.NextDouble() * 9 - 4.5f, 5 + (float)rnd.NextDouble() * 5, (float)rnd.NextDouble() * 9 - 4.5f), 1_000_000).Where(Inner).ToArray(), backends);
            Leaks("ground straight down", AtEdges(p => p + new Vector3(0, 10, 0), 1_000_000).Where(Inner).ToArray(), backends);
        }
    }
}
