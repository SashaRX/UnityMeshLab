using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>
    /// Diagnostics: LOD Gen's level distance (<see cref="LodDistance"/>) measured with the C# walk and with the Burst kernel
    /// (<see cref="TriangleBvhAcceleration"/>) on generated surfaces (a wavy grid of 500,000 triangles against a level of
    /// 20,000, and the same split into separate parts), then the LOD Gen core (<see cref="LodChain.Run(LodFeatures, LodDistance, LodChainSettings, CancellationToken)"/>,
    /// 3 levels) the same two ways. Each is sampled several times, the two in turns (C# first on even samples, Burst first
    /// on odd), and reported as median / p95 / min with the bytes allocated; the whole surface is also measured on 1, 2, 4
    /// and all threads. The line says whether the Burst calls ran compiled (not Burst's C# stand-in) and whether every
    /// number agreed to the bit. From the menu on a job's worker, or in batch mode through <see cref="RunBatch"/>.
    /// </summary>
    internal static class LodDistanceBench
    {
        const string MenuPath = DiagnosticsMenu.Root + "LOD Distance Timing (C# vs Burst)";
        const string Tag = "[LOD distance bench]";

        internal sealed class Settings
        {
            internal int samples = 9;
            internal int threadSamples = 5;
            internal int lodGenSamples = 3;
            internal bool threads = true;
            internal bool lodGen = true;
            // The LOD Gen surface: an n×n grid (2·n² triangles).
            internal int lodGenGrid = 300;
            // The measured surfaces: an n×n source grid (and the same in tiles of 4×4 quads, n a multiple of 4) against a
            // level of m×m quads, step source quads each. Tests make them small.
            internal int sourceGrid = 500;
            internal int levelGrid = 100;
            internal int levelStep = 5;
        }

        /// <summary>
        /// A run's results as data: each measured pair (both surfaces at all threads, the whole surface at each thread count,
        /// the LOD Gen core) with its samples, and whether the LOD Gen levels agreed. <see cref="Failure"/> is the verdict
        /// the batch entry exits by; <see cref="Text"/> the report a person reads.
        /// </summary>
        internal sealed class Result
        {
            internal readonly List<Measured> measured = new List<Measured>();
            internal bool hook, enabled, levelsSame = true;
            internal string text;
            internal string Text => text;

            internal long Compiled => measured.Sum(m => m.pair.compiled);
            internal long StandIn => measured.Sum(m => m.pair.standIn);

            /// <summary>
            /// Null when every number and level agreed to the bit and every measure ran the kernel compiled on every call;
            /// else why not: what differed, which measures ran a call as Burst's C# stand-in, which ran no compiled call
            /// (Burst absent or off, or a thread count where the kernel was never reached).
            /// </summary>
            internal string Failure
            {
                get
                {
                    var why = new List<string>();
                    var different = measured.Where(m => !m.Same).Select(m => m.name).ToList();
                    if (!levelsSame) different.Add("LOD Gen levels");
                    if (different.Count > 0) why.Add("different: " + string.Join("; ", different));
                    var standIn = measured.Where(m => m.pair.standIn > 0).Select(m => m.name).ToList();
                    if (standIn.Count > 0) why.Add("Burst ran as its C# stand-in in: " + string.Join("; ", standIn));
                    var notCompiled = measured.Where(m => m.pair.compiled == 0).Select(m => m.name).ToList();
                    if (notCompiled.Count > 0)
                        why.Add((!hook ? "Burst absent; " : !enabled ? "Burst compilation off; " : "") +
                            "no compiled kernel call in: " + string.Join("; ", notCompiled));
                    return why.Count == 0 ? null : string.Join(" / ", why);
                }
            }
        }

        internal sealed class Measured
        {
            internal string name;
            internal PairResult pair;
            // The number the other measures of the same surface gave (threads against all threads), or null.
            internal int? reference;
            internal bool Same => pair.same && (reference == null || pair.csharp.bits == reference.Value);
        }

        // 1 from the start until the worker itself is over: a cancelled job leaves its worker behind, and that worker still
        // turns the kernel off and on (TriangleBvhAcceleration.off), so no second run starts beside it.
        static int running;

        [MenuItem(MenuPath, validate = true)]
        static bool CanRun() => DebugUi.Enabled && UiJob.BusyReason == null && Volatile.Read(ref running) == 0;

        [MenuItem(MenuPath, false, DiagnosticsMenu.Timing)]
        static void Run()
        {
            if (UiJob.BusyReason != null) { UvtLog.Warn(Tag + " " + UiJob.BusyReason); return; }
            if (Interlocked.CompareExchange(ref running, 1, 0) != 0) { UvtLog.Warn(Tag + " The last run is still measuring."); return; }
            string report = null;
            int started = 0;
            new UiJob("LOD distance bench")
                .OnWorker("Measuring", worker =>
                {
                    Volatile.Write(ref started, 1);
                    try
                    {
                        var result = Measure(worker);
                        report = result.Text;
                    }
                    finally { Volatile.Write(ref running, 0); }
                }, stallSeconds: 0)
                .Then((outcome, error) =>
                {
                    if (Volatile.Read(ref started) == 0) Volatile.Write(ref running, 0);   // over before its worker began
                    if (error != null) UvtLog.Error(Tag + " " + error.Message);
                    else if (report != null) UvtLog.Info(Tag + "\n" + report);
                })
                .Start();
        }

        /// <summary>
        /// Batch mode: <c>Unity -batchmode -projectPath &lt;project&gt; -executeMethod SashaRX.UnityMeshLab.LodDistanceBench.RunBatch
        /// [-lodBenchSamples 9] [-lodBenchReport &lt;file&gt;] -logFile -</c>. Measures on the calling thread (no editor to keep
        /// free), logs the report, writes it to the file when given, and exits by <see cref="Result.Failure"/>: 1 when a number
        /// or a level differed, a Burst call ran as its C# stand-in, or a measure (any thread count included) ran no compiled
        /// kernel call, Burst absent or off among them; 0 when none of these; 2 when the run threw.
        /// </summary>
        public static void RunBatch()
        {
            var settings = new Settings();
            string file = null;
            var args = Environment.GetCommandLineArgs();
            for (int i = 0; i + 1 < args.Length; i++)
            {
                if (args[i] == "-lodBenchSamples" && int.TryParse(args[i + 1], out int n) && n > 0) settings.samples = n;
                if (args[i] == "-lodBenchReport") file = args[i + 1];
            }
            int code = 0;
            try
            {
                var result = Measure(null, settings);
                UvtLog.Info(Tag + "\n" + result.Text);
                if (!string.IsNullOrEmpty(file)) WholeFile.WriteAllText(file, result.Text);
                code = result.Failure == null ? 0 : 1;
            }
            catch (Exception e)
            {
                UvtLog.Error(Tag + " " + e);
                code = 2;
            }
            if (Application.isBatchMode) EditorApplication.Exit(code);
        }

        internal static Result Measure(UiJobWorker worker = null, Settings settings = null)
        {
            settings ??= new Settings();
            var text = new StringBuilder();
            var result = new Result();
            bool hook = TriangleBvhAcceleration.worst != null && TriangleBvhAcceleration.enabled != null;
            bool on = hook && TriangleBvhAcceleration.enabled();
            result.hook = hook;
            result.enabled = on;
            text.Append($"{UnityVersion()}, {Environment.ProcessorCount} cores, Burst ")
                .Append(!hook ? "absent (com.unity.burst not in the project): both columns are C#" : on ? "on" : "off (Jobs > Burst > Enable Compilation)")
                .Append($", {settings.samples} samples, order C#/Burst then Burst/C#.\n");

            Grid(settings.sourceGrid, 1, out var source, out var sourceTriangles);
            Grid(settings.levelGrid, settings.levelStep, out var level, out var levelTriangles);
            Pieces(settings.sourceGrid, out var pieces, out var pieceTriangles);
            worker?.Report(.02f, "Building the trees");
            var whole = new LodDistance(source, sourceTriangles);
            var parted = new LodDistance(pieces, pieceTriangles);
            int? reference = null;

            // Both columns at all threads.
            foreach (var (name, distance, piecesMayGo, at) in new[] { ("whole", whole, false, .05f), ("parts", parted, true, .25f) })
            {
                worker?.Report(at, "Measuring " + name);
                distance.Measure(level, levelTriangles, piecesMayGo);   // warm the tree, the caches and the kernel
                var pair = Pair(settings.samples, worker, () => distance.Measure(level, levelTriangles, piecesMayGo));
                Line(text, name + ", all threads", pair);
                result.measured.Add(new Measured { name = name + ", all threads", pair = pair });
                if (!piecesMayGo) reference = pair.csharp.bits;
            }

            // The whole surface on 1, 2, 4 and every thread: the same number, the time per thread count.
            if (settings.threads)
            {
                worker?.Report(.45f, "Threads");
                var counts = new List<int> { 1, 2, 4, Environment.ProcessorCount };
                counts = counts.Where(c => c <= Environment.ProcessorCount).Distinct().OrderBy(c => c).ToList();
                text.Append("threads (whole):");
                int was = LodDistance.MaxThreads;
                try
                {
                    foreach (int count in counts)
                    {
                        LodDistance.MaxThreads = count;
                        var pair = Pair(settings.threadSamples, worker, () => whole.Measure(level, levelTriangles, false));
                        var measured = new Measured { name = $"whole, {count} thread{(count == 1 ? "" : "s")}", pair = pair, reference = reference };
                        result.measured.Add(measured);
                        text.Append($" {count}: C# {pair.csharp.Median:0} / {Kernel(pair)} {pair.burst.Median:0} ms{(measured.Same ? "" : " DIFFERENT")};");
                    }
                }
                finally { LodDistance.MaxThreads = was; }
                text.Length--;
                text.Append(" (medians).\n");
            }

            // The LOD Gen core: features and the distance's trees made once, the 3 levels made each sample.
            if (settings.lodGen)
            {
                worker?.Report(.6f, "LOD Gen");
                if (!LodReducer.NativeReady(out string why)) text.Append($"LOD Gen core: skipped, {why}.\n");
                else
                {
                    var surface = WavySurface(settings.lodGenGrid);
                    var features = new LodFeatures(surface, LodFeatures.Settings.Default);
                    var distance = LodChain.Distance(surface);
                    var chain = LodChainSettings.Default(3);
                    LodLevel[] firstLevels = null;
                    bool levelsSame = true;
                    var pair = Pair(settings.lodGenSamples, worker, () =>
                    {
                        var levels = LodChain.Run(features, distance, chain, worker?.Token ?? default);
                        if (firstLevels == null) firstLevels = levels;
                        else levelsSame &= SameLevels(firstLevels, levels);
                        return levels.Length == 0 ? 0f : levels[levels.Length - 1].error;
                    });
                    result.levelsSame = levelsSame;
                    result.measured.Add(new Measured { name = "LOD Gen core", pair = pair });
                    Line(text, $"LOD Gen core, 3 levels of {UiNumber.Count(2L * settings.lodGenGrid * settings.lodGenGrid)}-triangle grid", pair,
                        levelsSame ? " levels identical:" + string.Concat(firstLevels.Select(l => $" {l.triangles}")) : " levels DIFFERENT");
                }
            }
            string failure = result.Failure;
            text.Append(failure == null
                ? $"PASS: every number the same to the bit, {result.Compiled} kernel calls compiled, none as the C# stand-in."
                : "FAIL: " + failure + ".");
            result.text = text.ToString();
            return result;
        }

        // The editor's version; the benchmark also runs outside Unity (Tools~ harnesses), where the call has no engine.
        static string UnityVersion()
        {
            try { return "Unity " + EngineVersion(); }
            catch (Exception) { return "outside Unity (.NET " + Environment.Version + ")"; }
        }

        // Its own method: outside Unity the engine call fails as this method is compiled, inside the caller's try.
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static string EngineVersion() => Application.unityVersion;

        internal sealed class Series
        {
            internal readonly List<double> ms = new List<double>();
            internal readonly List<long> bytes = new List<long>();
            internal int bits;
            internal bool varied;
            internal int collections;
            internal double Median => Stat(ms, .5);
            internal double P95 => Stat(ms, .95);
            internal double Min => ms.Count == 0 ? 0 : ms.Min();
            internal long MedianBytes => (long)Stat(bytes.Select(b => (double)b).ToList(), .5);

            internal void Add(double time, long allocated, float value)
            {
                int b = BitConverter.SingleToInt32Bits(value);
                if (ms.Count > 0 && b != bits) varied = true;
                bits = b;
                ms.Add(time);
                bytes.Add(allocated);
            }
        }

        internal sealed class PairResult
        {
            internal readonly Series csharp = new Series(), burst = new Series();
            internal long compiled, standIn;
            internal bool same => !csharp.varied && !burst.varied && csharp.bits == burst.bits;
        }

        /// <summary>Nearest rank: the smallest sample with at least <paramref name="q"/> of them at or below it.</summary>
        internal static double Stat(IList<double> values, double q)
        {
            if (values.Count == 0) return 0;
            var sorted = values.OrderBy(v => v).ToArray();
            int rank = (int)Math.Ceiling(q * sorted.Length) - 1;
            return sorted[Math.Max(0, Math.Min(sorted.Length - 1, rank))];
        }

        static PairResult Pair(int samples, UiJobWorker worker, Func<float> measure)
        {
            var result = new PairResult();
            long compiled = TriangleBvhAcceleration.CompiledCalls, standIn = TriangleBvhAcceleration.StandInCalls;
            for (int i = 0; i < samples; i++)
            {
                worker?.Token.ThrowIfCancellationRequested();
                worker?.Alive();
                bool csharpFirst = (i & 1) == 0;
                Sample(csharpFirst, csharpFirst ? result.csharp : result.burst, measure);
                Sample(!csharpFirst, csharpFirst ? result.burst : result.csharp, measure);
            }
            result.compiled = TriangleBvhAcceleration.CompiledCalls - compiled;
            result.standIn = TriangleBvhAcceleration.StandInCalls - standIn;
            return result;
        }

        static void Sample(bool managed, Series into, Func<float> measure)
        {
            bool was = TriangleBvhAcceleration.off;
            TriangleBvhAcceleration.off = managed;
            try
            {
                long before = Allocated();
                int collections = GC.CollectionCount(0);
                var watch = Stopwatch.StartNew();
                float value = measure();
                double ms = watch.Elapsed.TotalMilliseconds;
                into.Add(ms, Allocated() - before, value);
                into.collections += GC.CollectionCount(0) - collections;
            }
            finally { TriangleBvhAcceleration.off = was; }
        }

        // The second column's name by what ran: every call compiled, none counted (the kernel off or never reached), or some
        // as Burst's C# stand-in.
        static string Kernel(PairResult pair) =>
            pair.compiled > 0 && pair.standIn == 0 ? "Burst"
            : pair.compiled + pair.standIn == 0 ? "Burst off (C# again)"
            : $"Burst NOT compiled in {pair.standIn} of {pair.compiled + pair.standIn} calls";

        static void Line(StringBuilder text, string name, PairResult pair, string tail = "")
        {
            string kernel = Kernel(pair);
            double speed = pair.burst.Median > 0 ? pair.csharp.Median / pair.burst.Median : 0;
            text.Append($"{name}: C# median {pair.csharp.Median:0} p95 {pair.csharp.P95:0} min {pair.csharp.Min:0} ms, {Kb(pair.csharp)}; ")
                .Append($"{kernel} median {pair.burst.Median:0} p95 {pair.burst.P95:0} min {pair.burst.Min:0} ms, {Kb(pair.burst)}; ")
                .Append($"×{UiNumber.Of(speed, "0.00")}; ")
                .Append(pair.same ? "same to the bit." : $"DIFFERENT {Exact(pair.csharp.bits)} vs {Exact(pair.burst.bits)}{(pair.csharp.varied || pair.burst.varied ? " (varied between samples)" : "")}.")
                .Append(tail).Append('\n');
        }

        // The value a sample ended with, as the shortest text that reads back to the same bits.
        static string Exact(int bits) => BitConverter.Int32BitsToSingle(bits).ToString("R", CultureInfo.InvariantCulture);

        // Bytes allocated by every thread over a sample (the editor's own allocations meanwhile included), where the runtime
        // counts them (GC.GetTotalAllocatedBytes, not in every profile Unity compiles against: looked up once); else the
        // managed heap's growth, which a collection in between makes smaller.
        static readonly Func<bool, long> totalAllocated = TotalAllocated();
        static Func<bool, long> TotalAllocated()
        {
            var method = typeof(GC).GetMethod("GetTotalAllocatedBytes", new[] { typeof(bool) });
            return method == null ? null : (Func<bool, long>)Delegate.CreateDelegate(typeof(Func<bool, long>), method);
        }
        static long Allocated() => totalAllocated != null ? totalAllocated(false) : GC.GetTotalMemory(false);
        static string Kb(Series series) =>
            $"{series.MedianBytes / 1024.0:0} KB {(totalAllocated != null ? "allocated" : "heap growth")}, {series.collections} gen0 GCs";

        static bool SameLevels(LodLevel[] a, LodLevel[] b)
        {
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++)
                if (a[i].triangles != b[i].triangles || BitConverter.SingleToInt32Bits(a[i].error) != BitConverter.SingleToInt32Bits(b[i].error))
                    return false;
            return true;
        }

        // An n×n grid with two waves and a ripple, the LOD Gen benchmark's surface: one submesh, UVs on the grid.
        static LodSurface WavySurface(int n)
        {
            var positions = new Vector3[(n + 1) * (n + 1)];
            var uv = new Vector2[positions.Length];
            for (int i = 0; i < positions.Length; i++)
            {
                int x = i % (n + 1), y = i / (n + 1);
                positions[i] = new Vector3(x * .01f, .03f * Mathf.Sin(x / 7f) + .03f * Mathf.Cos(y / 11f) + .01f * Mathf.Sin((x + y) / 3f), y * .01f);
                uv[i] = new Vector2((float)x / n, (float)y / n);
            }
            Grid(n, 1, out _, out var triangles);
            return new LodSurface(positions, new[] { triangles }, null, uv);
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
