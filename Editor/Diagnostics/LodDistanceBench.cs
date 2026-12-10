using System;
using System.Diagnostics;
using System.Threading;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>
    /// Diagnostics: LOD Gen's level distance (<see cref="LodDistance"/>) measured with the C# walk and with the Burst kernel
    /// (<see cref="TriangleBvhAcceleration"/>), one after the other on the same generated surface (a wavy grid of 500,000
    /// triangles against a level of 20,000, and the same split into separate parts), on a job's worker. Logs both times and
    /// whether the numbers agree to the bit. The two run in turns (C#, Burst, Burst, C#), each its best of two, and the line
    /// says whether the Burst calls ran compiled.
    /// </summary>
    internal static class LodDistanceBench
    {
        const string MenuPath = "Tools/Mesh Lab/Diagnostics/LOD Distance Timing (C# vs Burst)";

        // 1 from the start until the worker itself is over: a cancelled job leaves its worker behind, and that worker still
        // turns the kernel off and on (TriangleBvhAcceleration.off), so no second run starts beside it.
        static int running;

        [MenuItem(MenuPath, validate = true)]
        static bool CanRun() => UiJob.BusyReason == null && Volatile.Read(ref running) == 0;

        [MenuItem(MenuPath)]
        static void Run()
        {
            if (UiJob.BusyReason != null) { UvtLog.Warn("[LOD distance bench] " + UiJob.BusyReason); return; }
            if (Interlocked.CompareExchange(ref running, 1, 0) != 0) { UvtLog.Warn("[LOD distance bench] The last run is still measuring."); return; }
            string report = null;
            int started = 0;
            new UiJob("LOD distance bench")
                .OnWorker("Measuring", worker =>
                {
                    Volatile.Write(ref started, 1);
                    try { report = Measure(worker); }
                    finally { Volatile.Write(ref running, 0); }
                }, stallSeconds: 0)
                .Then((outcome, error) =>
                {
                    if (Volatile.Read(ref started) == 0) Volatile.Write(ref running, 0);   // over before its worker began
                    if (error != null) UvtLog.Error("[LOD distance bench] " + error.Message);
                    else if (report != null) UvtLog.Info("[LOD distance bench] " + report);
                })
                .Start();
        }

        internal static string Measure(UiJobWorker worker = null)
        {
            Grid(500, 1, out var source, out var sourceTriangles);
            Grid(100, 5, out var level, out var levelTriangles);
            Pieces(500, out var pieces, out var pieceTriangles);
            worker?.Report(.05f, "Building the trees");
            var whole = new LodDistance(source, sourceTriangles);
            var parted = new LodDistance(pieces, pieceTriangles);
            string line = "";
            foreach (var (name, distance, piecesMayGo) in new[] { ("whole", whole, false), ("parts", parted, true) })
            {
                worker?.Token.ThrowIfCancellationRequested();
                worker?.Report(piecesMayGo ? .6f : .2f, "Measuring " + name);
                distance.Measure(level, levelTriangles, piecesMayGo);   // warm the tree and the caches
                long compiled = TriangleBvhAcceleration.CompiledCalls, standIn = TriangleBvhAcceleration.StandInCalls;
                // In turns, so neither always runs on the cache the other warmed.
                float managed = Time(distance, level, levelTriangles, piecesMayGo, true, out double managed1);
                float burst = Time(distance, level, levelTriangles, piecesMayGo, false, out double burst1);
                Time(distance, level, levelTriangles, piecesMayGo, false, out double burst2);
                Time(distance, level, levelTriangles, piecesMayGo, true, out double managed2);
                long ranCompiled = TriangleBvhAcceleration.CompiledCalls - compiled, ranStandIn = TriangleBvhAcceleration.StandInCalls - standIn;
                string kernel = ranCompiled > 0 && ranStandIn == 0 ? "Burst"
                    : ranCompiled + ranStandIn == 0 ? "Burst off, C# again"
                    : $"Burst NOT compiled in {ranStandIn} of {ranCompiled + ranStandIn} calls";
                line += $"{name}: C# {Math.Min(managed1, managed2):0} ms ({managed1:0}, {managed2:0}), {kernel} {Math.Min(burst1, burst2):0} ms ({burst1:0}, {burst2:0}), " +
                    $"{(BitConverter.SingleToInt32Bits(managed) == BitConverter.SingleToInt32Bits(burst) ? "same to the bit" : $"DIFFERENT {managed:R} vs {burst:R}")}. ";
            }
            return line.TrimEnd() + " Order: C#, Burst, Burst, C#.";
        }

        static float Time(LodDistance distance, Vector3[] level, int[] triangles, bool piecesMayGo, bool managed, out double ms)
        {
            bool was = TriangleBvhAcceleration.off;
            TriangleBvhAcceleration.off = managed;
            try
            {
                var watch = Stopwatch.StartNew();
                float value = distance.Measure(level, triangles, piecesMayGo);
                ms = watch.Elapsed.TotalMilliseconds;
                return value;
            }
            finally { TriangleBvhAcceleration.off = was; }
        }

        // An n×n grid of quads 1 cm × step, with a wave the level does not follow exactly.
        static void Grid(int n, int step, out Vector3[] vertices, out int[] triangles)
        {
            vertices = new Vector3[(n + 1) * (n + 1)];
            for (int y = 0; y <= n; y++)
                for (int x = 0; x <= n; x++)
                {
                    float gx = x * step, gy = y * step;
                    vertices[y * (n + 1) + x] = new Vector3(gx * .01f, .03f * Mathf.Sin(gx / 7f) + .03f * Mathf.Cos(gy / 11f), gy * .01f);
                }
            triangles = new int[n * n * 6];
            int k = 0;
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    int a = y * (n + 1) + x, b = a + 1, c = a + n + 1, d = c + 1;
                    triangles[k++] = a; triangles[k++] = c; triangles[k++] = b;
                    triangles[k++] = b; triangles[k++] = c; triangles[k++] = d;
                }
        }

        // The grid cut into tiles of 4×4 quads, each its own part, lifted by its own amount.
        static void Pieces(int n, out Vector3[] vertices, out int[] triangles)
        {
            int tiles = n / 4;
            vertices = new Vector3[tiles * tiles * 25];
            triangles = new int[tiles * tiles * 96];
            int v = 0, k = 0;
            for (int ty = 0; ty < tiles; ty++)
                for (int tx = 0; tx < tiles; tx++)
                {
                    float lift = ((tx * 73856093 ^ ty * 19349663) & 1023) / 1023f * .02f;   // a fixed lift per tile
                    int first = v;
                    for (int y = 0; y <= 4; y++)
                        for (int x = 0; x <= 4; x++)
                        {
                            int gx = tx * 4 + x, gy = ty * 4 + y;
                            vertices[v++] = new Vector3(gx * .01f, .03f * Mathf.Sin(gx / 7f) + .03f * Mathf.Cos(gy / 11f) + lift, gy * .01f);
                        }
                    for (int y = 0; y < 4; y++)
                        for (int x = 0; x < 4; x++)
                        {
                            int a = first + y * 5 + x;
                            triangles[k++] = a; triangles[k++] = a + 5; triangles[k++] = a + 1;
                            triangles[k++] = a + 1; triangles[k++] = a + 5; triangles[k++] = a + 6;
                        }
                }
        }
    }
}
