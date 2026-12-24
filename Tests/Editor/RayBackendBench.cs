// Experiment (Tools~/RayCompare): Embree, the Burst kernels Mesh Lab has, a four-wide Burst kernel and the C# tree on the same
// triangles and the same rays, in the editor. It asserts only that each path is the one asked for; the numbers go to the output.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace SashaRX.UnityMeshLab.Tests
{
    internal static class RayBenchScenes {
        static readonly List<Vector3> V = new List<Vector3>();
        static readonly List<int> T = new List<int>();

        static void Box(Vector3 mn, Vector3 mx) {
            int b = V.Count;
            for (int i = 0; i < 8; i++) V.Add(new Vector3((i & 1) != 0 ? mx.x : mn.x, (i & 2) != 0 ? mx.y : mn.y, (i & 4) != 0 ? mx.z : mn.z));
            foreach (var k in new[] { 0, 2, 3, 0, 3, 1, 4, 5, 7, 4, 7, 6, 0, 1, 5, 0, 5, 4, 2, 6, 7, 2, 7, 3, 0, 4, 6, 0, 6, 2, 1, 3, 7, 1, 7, 5 }) T.Add(b + k);
        }

        static void Sphere(Vector3 c, float r, int seg, int rings, System.Random rnd) {
            int b = V.Count;
            for (int i = 0; i <= rings; i++)
                for (int j = 0; j < seg; j++) {
                    double th = Math.PI * i / rings, ph = 2 * Math.PI * j / seg;
                    float rr = r * (1 + 0.15f * (float)rnd.NextDouble());
                    V.Add(c + new Vector3((float)(Math.Sin(th) * Math.Cos(ph)), (float)Math.Cos(th), (float)(Math.Sin(th) * Math.Sin(ph))) * rr);
                }
            for (int i = 0; i < rings; i++)
                for (int j = 0; j < seg; j++) {
                    int a = b + i * seg + j, bb = b + i * seg + (j + 1) % seg, cc = a + seg, d = bb + seg;
                    T.Add(a); T.Add(cc); T.Add(bb); T.Add(bb); T.Add(cc); T.Add(d);
                }
        }

        static void Ground(float size, float step) {
            int n = (int)(size / step), b = V.Count;
            for (int i = 0; i <= n; i++) for (int j = 0; j <= n; j++) V.Add(new Vector3(i * step, 0, j * step));
            for (int i = 0; i < n; i++)
                for (int j = 0; j < n; j++) {
                    int a = b + i * (n + 1) + j;
                    T.Add(a); T.Add(a + 1); T.Add(a + n + 1); T.Add(a + 1); T.Add(a + n + 2); T.Add(a + n + 1);
                }
        }

        static void Level(int props, System.Random rnd) {
            Ground(200, 1f);
            for (int rx = 0; rx < 14; rx++)
                for (int rz = 0; rz < 14; rz++) {
                    float x0 = 5 + rx * 13.5f, z0 = 5 + rz * 13.5f;
                    Box(new Vector3(x0, 0, z0), new Vector3(x0 + 5, 3, z0 + .2f)); Box(new Vector3(x0 + 6.2f, 0, z0), new Vector3(x0 + 12, 3, z0 + .2f));
                    Box(new Vector3(x0, 0, z0 + 11.8f), new Vector3(x0 + 12, 3, z0 + 12));
                    Box(new Vector3(x0, 0, z0), new Vector3(x0 + .2f, 3, z0 + 5)); Box(new Vector3(x0, 0, z0 + 6.2f), new Vector3(x0 + .2f, 3, z0 + 12));
                    Box(new Vector3(x0 + 11.8f, 0, z0), new Vector3(x0 + 12, 3, z0 + 12));
                    Box(new Vector3(x0, 3, z0), new Vector3(x0 + 12, 3.2f, z0 + 12));
                }
            for (int p = 0; p < props; p++) {
                var c = new Vector3((float)rnd.NextDouble() * 195 + 2, (float)rnd.NextDouble() * 2.5f, (float)rnd.NextDouble() * 195 + 2);
                if (p % 3 == 0) Box(c, c + new Vector3(.3f + (float)rnd.NextDouble(), .3f + (float)rnd.NextDouble(), .3f + (float)rnd.NextDouble()));
                else Sphere(c, .2f + .5f * (float)rnd.NextDouble(), 20, 12, rnd);
            }
        }

        internal static (Vector3[] v, int[] t) Make(string name) {
            V.Clear(); T.Clear();
            var rnd = new System.Random(7);
            if (name == "level04") Level(900, rnd);
            else if (name == "level12") Level(3300, rnd);
            else Sphere(Vector3.zero, 1, 400, 250, rnd);
            return (V.ToArray(), T.ToArray());
        }
    }

    public sealed class RayBackendBench
    {
        const int N = 100_000, Block = 512, Rounds = 5;

        sealed class Rays { public Vector3[] o, d, end; public float[] reach; }

        static Vector3 Direction(System.Random r)
        {
            while (true)
            {
                var d = new Vector3((float)r.NextDouble() * 2 - 1, (float)r.NextDouble() * 2 - 1, (float)r.NextDouble() * 2 - 1);
                float m = d.magnitude;
                if (m > .1f && m <= 1f) return d / m;
            }
        }

        static double Ms(Action a) { var clock = Stopwatch.StartNew(); a(); return clock.Elapsed.TotalMilliseconds; }

        static void Blocks(int threads, Action<int, int> run)
        {
            int blocks = (N + Block - 1) / Block;
            if (threads == 1) { for (int b = 0; b < blocks; b++) run(b * Block, Math.Min(Block, N - b * Block)); return; }
            Parallel.For(0, blocks, new ParallelOptions { MaxDegreeOfParallelism = threads }, b => run(b * Block, Math.Min(Block, N - b * Block)));
        }

        [TestCase("level04"), TestCase("model")]
        public void Measure(string scene)
        {
            using var compiler = VisibilityRayAcceleration.beginTestScope?.Invoke();
            // Without com.unity.burst in the project (the CI's template has none) only Embree and the C# tree are measured.
            bool burst = WideRayHook.Build != null;
            if (burst) VisibilityBurstRaysTests.RequireCompiledBurst();
            Assert.IsTrue(TriangleRays.NativeAvailable, "meshlab-rays does not load");
            var report = new StringBuilder();
            void Line(string text) { report.AppendLine("RAYBENCH " + text); }
            int cores = Environment.ProcessorCount;
            Line($"{scene} | {SystemInfo.processorType} | {cores} threads | Unity {Application.unityVersion} | {N} queries of a kind, best of {Rounds} rounds | Burst {(burst ? "on" : "not in the project")}");

            var (v, t) = RayBenchScenes.Make(scene);
            bool level = scene != "model";
            TriangleBvh tree = null;
            TriangleRays embree = null;
            IWideRays wide = null;
            double treeMs = double.MaxValue, embreeMs = double.MaxValue, wideMs = double.MaxValue;
            bool native = TriangleRays.UseNative;
            TriangleRays.UseNative = true;
            try
            {
                for (int r = 0; r < Rounds; r++)
                {
                    treeMs = Math.Min(treeMs, Ms(() => tree = new TriangleBvh(v, t)));
                    embree?.Dispose();
                    embreeMs = Math.Min(embreeMs, Ms(() => embree = TriangleRays.Build(v, t)));
                    if (!burst) continue;
                    wide?.Dispose();
                    wideMs = Math.Min(wideMs, Ms(() => wide = WideRayHook.Build(tree)));
                }
                Assert.IsTrue(embree.Native, "Embree asked, the tree is managed");
                if (burst) Assert.IsTrue(wide.Compiled, "the four-wide kernel ran its managed copy");
                Line($"{t.Length / 3} triangles | build: Embree {embreeMs:F0} ms, C# tree {treeMs:F0} ms, four-wide on top of it {(burst ? wideMs : 0):F0} ms");
                Compare(Line, v, t, level, cores, tree, embree, wide);
            }
            finally
            {
                TriangleRays.UseNative = native;
                embree?.Dispose();
                wide?.Dispose();
            }
            Debug.Log(report.ToString());
            TestContext.Out.WriteLine(report.ToString());
        }

        static void Compare(Action<string> line, Vector3[] v, int[] t, bool level, int cores, TriangleBvh tree, TriangleRays embree, IWideRays wide)
        {
            var rnd = new System.Random(11);
            float R() => (float)rnd.NextDouble();
            Rays New() => new Rays { o = new Vector3[N], d = new Vector3[N], end = new Vector3[N], reach = new float[N] };
            Rays sight = New(), hemisphere = New(), free = New(), near = New();
            for (int i = 0; i < N; i++)
            {
                Vector3 a, b;
                if (level) { a = new Vector3(R() * 200, R() * 3, R() * 200); b = a + new Vector3(R() * 60 - 30, 0, R() * 60 - 30); b.y = 1.7f; }
                else { a = Direction(rnd) * 1.5f; b = Direction(rnd) * .3f; }
                var s = b - a;
                float l = s.magnitude;
                sight.o[i] = a; sight.d[i] = s / l; sight.reach[i] = l; sight.end[i] = b;
                free.o[i] = a; free.d[i] = Direction(rnd); free.reach[i] = level ? 280f : 4f;
                Vector3 x, n;
                while (true)
                {
                    int f = rnd.Next(t.Length / 3) * 3;
                    float u = R(), w = R();
                    if (u + w > 1f) { u = 1f - u; w = 1f - w; }
                    Vector3 A = v[t[f]], ab = v[t[f + 1]] - A, ac = v[t[f + 2]] - A;
                    n = Vector3.Cross(ab, ac);
                    float m = n.magnitude;
                    if (!(m > 1e-12f)) continue;
                    n /= m;
                    if (R() < .5f) n = -n;
                    x = A + ab * u + ac * w;
                    break;
                }
                var d = Direction(rnd);
                if (Vector3.Dot(d, n) < 0f) d = -d;
                float scale = level ? 100f : 4f;
                hemisphere.o[i] = x + n * (scale * 1e-5f); hemisphere.d[i] = d; hemisphere.reach[i] = scale * .05f;
                hemisphere.end[i] = hemisphere.o[i] + d * hemisphere.reach[i];
                near.o[i] = x + Direction(rnd) * (scale * .005f * R()); near.reach[i] = scale * .02f;
            }
            var order = new int[N];
            for (int i = 0; i < N; i++) order[i] = i;
            var sources = new int[t.Length / 3];
            int path = tree.PathNodes, unlike = 0;
            var bits = new byte[N];
            var truth = new byte[N];
            var face = new int[N];
            var at = new float[N];
            var truthFace = new int[N];
            var truthAt = new float[N];

            // Embree and the C# tree as TriangleRays calls them, a query a call; the Burst kernels of today through the hooks the
            // tools call; the four-wide kernel a block of queries a call, and a query a call.
            foreach (var (kind, rays) in new[] { ("sight line", sight), ("hemisphere occlusion", hemisphere) })
            {
                Blocks(cores, (s, c) => { for (int i = s; i < s + c; i++) truth[i] = embree.Occluded(rays.o[i], rays.d[i], rays.reach[i]) ? (byte)1 : (byte)0; });
                Table(line, kind, cores,
                    ("Embree", (s, c) => { for (int i = s; i < s + c; i++) bits[i] = embree.Occluded(rays.o[i], rays.d[i], rays.reach[i]) ? (byte)1 : (byte)0; }),
                    ("four-wide Burst, blocks", (s, c) => wide.Occluded(rays.o, rays.d, rays.reach, s, c, bits)),
                    ("four-wide Burst, one a call", (s, c) => { for (int i = s; i < s + c; i++) wide.Occluded(rays.o, rays.d, rays.reach, i, 1, bits); }),
                    ("Burst today", (s, c) =>
                    {
                        for (int i = s; i < s + c; i++)
                        {
                            var q = new VisibilityRayAcceleration.Query { point = rays.o[i], normal = rays.d[i], maxDistance = float.MaxValue, backFaces = true, start = i, count = 1 };
                            var answer = VisibilityRayAcceleration.sees(tree, rays.end, order, null, in q);
                            if (!answer.native) throw new InvalidOperationException("the Burst kernel ran its managed copy");
                            bits[i] = answer.eye < 0 ? (byte)1 : (byte)0;
                        }
                    }),
                    ("C# (Mono)", (s, c) => { for (int i = s; i < s + c; i++) bits[i] = tree.Occluded(rays.o[i], rays.d[i], rays.reach[i]) ? (byte)1 : (byte)0; }));
                if (wide == null) continue;
                wide.Occluded(rays.o, rays.d, rays.reach, 0, N, bits);
                unlike = 0;
                for (int i = 0; i < N; i++) if (bits[i] != truth[i]) unlike++;
                line($"{kind} | four-wide Burst: {unlike} of {N} answers unlike Embree's");
            }

            Blocks(cores, (s, c) => { for (int i = s; i < s + c; i++) { var h = embree.Raycast(free.o[i], free.d[i], free.reach[i]); truthFace[i] = h.triangleIndex; truthAt[i] = h.t; } });
            Table(line, "closest hit", cores,
                ("Embree", (s, c) => { for (int i = s; i < s + c; i++) { var h = embree.Raycast(free.o[i], free.d[i], free.reach[i]); face[i] = h.triangleIndex; at[i] = h.t; } }),
                ("four-wide Burst, blocks", (s, c) => wide.Closest(free.o, free.d, free.reach, s, c, face, at)),
                ("four-wide Burst, one a call", (s, c) => { for (int i = s; i < s + c; i++) wide.Closest(free.o, free.d, free.reach, i, 1, face, at); }),
                ("Burst today", (s, c) =>
                {
                    for (int i = s; i < s + c; i++)
                    {
                        var q = new ProbeRayAcceleration.Query { origin = free.o[i], direction = free.d[i], reach = free.reach[i], pathNodes = path };
                        var answer = ProbeRayAcceleration.ray(tree, sources, null, in q);
                        if (!answer.native) throw new InvalidOperationException("the Burst kernel ran its managed copy");
                        face[i] = answer.triangle; at[i] = answer.t;
                    }
                }),
                ("C# (Mono)", (s, c) => { for (int i = s; i < s + c; i++) { var h = tree.Raycast(free.o[i], free.d[i], free.reach[i]); face[i] = h.triangleIndex; at[i] = h.t; } }));
            if (wide != null)
            {
                wide.Closest(free.o, free.d, free.reach, 0, N, face, at);
                unlike = 0;
                for (int i = 0; i < N; i++)
                    if (face[i] < 0 != truthFace[i] < 0 || face[i] >= 0 && Math.Abs(at[i] - truthAt[i]) > 1e-3f * Math.Max(1e-3f, truthAt[i])) unlike++;
                line($"closest hit | four-wide Burst: {unlike} of {N} answers unlike Embree's");
            }

            Blocks(cores, (s, c) => { for (int i = s; i < s + c; i++) { var h = embree.FindNearest(near.o[i], near.reach[i]); truthFace[i] = h.triangleIndex; truthAt[i] = h.distSq; } });
            Table(line, "nearest point", cores,
                ("Embree", (s, c) => { for (int i = s; i < s + c; i++) { var h = embree.FindNearest(near.o[i], near.reach[i]); face[i] = h.triangleIndex; at[i] = h.distSq; } }),
                ("four-wide Burst, blocks", (s, c) => wide.Nearest(near.o, near.reach, s, c, face, at)),
                ("four-wide Burst, one a call", (s, c) => { for (int i = s; i < s + c; i++) wide.Nearest(near.o, near.reach, i, 1, face, at); }),
                ("Burst today", (s, c) =>
                {
                    for (int i = s; i < s + c; i++)
                    {
                        var q = new ProbeRayAcceleration.Query { origin = near.o[i], reach = near.reach[i], pathNodes = path };
                        var answer = ProbeRayAcceleration.nearest(tree, sources, null, in q);
                        if (!answer.native) throw new InvalidOperationException("the Burst kernel ran its managed copy");
                        face[i] = answer.triangle; at[i] = answer.distSq;
                    }
                }),
                ("C# (Mono)", (s, c) => { for (int i = s; i < s + c; i++) { var h = tree.FindNearest(near.o[i], near.reach[i]); face[i] = h.triangleIndex; at[i] = h.distSq; } }));
            if (wide == null) return;
            wide.Nearest(near.o, near.reach, 0, N, face, at);
            unlike = 0;
            for (int i = 0; i < N; i++)
                if (face[i] < 0 != truthFace[i] < 0 || face[i] >= 0 && Math.Abs(Math.Sqrt(at[i]) - Math.Sqrt(truthAt[i])) > 1e-4 * near.reach[i]) unlike++;
            line($"nearest point | four-wide Burst: {unlike} of {N} answers unlike Embree's");
        }

        static void Table(Action<string> line, string kind, int cores, params (string name, Action<int, int> run)[] paths)
        {
            if (WideRayHook.Build == null) paths = Array.FindAll(paths, p => !p.name.Contains("Burst"));
            foreach (int threads in new[] { 1, cores })
            {
                var best = new double[paths.Length];
                var worst = new double[paths.Length];
                for (int p = 0; p < paths.Length; p++) { best[p] = double.MaxValue; Blocks(cores, paths[p].run); }
                // The paths take turns, so a slow moment of the machine does not fall on one of them.
                for (int r = 0; r < Rounds; r++)
                    for (int p = 0; p < paths.Length; p++)
                    {
                        double ms = Ms(() => Blocks(threads, paths[p].run));
                        best[p] = Math.Min(best[p], ms);
                        worst[p] = Math.Max(worst[p], ms);
                    }
                for (int p = 0; p < paths.Length; p++)
                    line($"{kind} | {threads} thr | {paths[p].name} | {best[p]:F1} ms, worst {worst[p]:F1} | {N / best[p] / 1000:F2} M/s | {best[p] / best[0]:F2} x Embree's time");
            }
        }
    }
}
