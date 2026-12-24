// VisibilityRayBench.cs — the Visibility analysis A/B over its ray paths on one captured scene: native (the meshlab-rays
// plugin), the Burst kernel over TriangleBvh and the managed C# walk, the same scene, the same eyes, the same points and
// settings for each. Per run: the tree's build, the casting, the whole run, the process's memory at its peak; per path the
// state of every object, and between two paths the objects judged differently, the false "Never seen" first. Rays only:
// the GPU views are off (settings.render = false), so every line of sight is a ray on the path measured.
//
// A path that did not run as asked fails the bench instead of passing on another: native must report nativeOn (the plugin
// loaded with this side's ABI), Burst must report its kernel compiled for every object (no fallback to its managed copy),
// C# neither. Never saves a scene or an asset; open COPIES of the levels (Tools~/run-visibility-ray-bench.ps1 makes them).
//
// Batch (no -quit, no -nographics: the runs are advanced from the editor update; the editor exits when the report is written):
//   Unity.exe -batchmode -projectPath P -executeMethod SashaRX.UnityMeshLab.VisibilityRayBench.RunBatch
//     -rayBenchScenes "Assets/MeshLabBench/Level_Plan.unity;Assets/MeshLabBench/Level_Plan_Interiors.unity"  first Single
//     [-rayBenchOut D:\Temp\rays]               folder for report.json and objects.csv (default Library/MeshLab/VisibilityRayBench)
//     [-rayBenchSettings D:\Temp\vis.json]      VisibilitySettings as JsonUtility writes them (default: the tab's defaults)
//     [-rayBenchModes native,burst,managed]     the paths, in this order every round (default all three)
//     [-rayBenchRepeat 3]                       measured rounds after one warm-up round (default 3)
// Exit code in batch: 0 every run valid, 1 a run invalid or failed (the report says which and why).

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    public static class VisibilityRayBench
    {
        const string DefaultOut = "Library/MeshLab/VisibilityRayBench";

        internal enum RayPath { Native, Burst, Managed }

        /// <summary>The batch entry (-executeMethod).</summary>
        public static void RunBatch()
        {
            string output = VisibilityWalkingBench.Arg("-rayBenchOut") ?? DefaultOut;
            try
            {
                var settings = new VisibilitySettings();
                string settingsPath = VisibilityWalkingBench.Arg("-rayBenchSettings");
                if (!string.IsNullOrEmpty(settingsPath)) JsonUtility.FromJsonOverwrite(File.ReadAllText(settingsPath), settings);
                // Rays only: the views would answer most lines before any path cast them.
                settings.render = false;
                var paths = ParsePaths(VisibilityWalkingBench.Arg("-rayBenchModes") ?? "native,burst,managed");
                int repeat = int.TryParse(VisibilityWalkingBench.Arg("-rayBenchRepeat"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var r) ? Math.Max(1, r) : 3;
                VisibilityWalkingBench.OpenScenes(VisibilityWalkingBench.Arg("-rayBenchScenes"));
                new Bench(settings, paths, repeat, output).Start();
            }
            catch (Exception error)
            {
                Fail(output, error.ToString());
            }
        }

        static void Fail(string output, string error)
        {
            try { VisibilityWalkingBench.Write(System.IO.Path.Combine(output, "report.json"), "{\"error\":" + VisibilityWalkingBench.Quote(error) + "}"); }
            catch (Exception write) { UvtLog.Error("[Visibility ray bench] " + write.Message); }
            UvtLog.Error("[Visibility ray bench] " + error);
            EditorApplication.Exit(1);
        }

        internal static RayPath[] ParsePaths(string text)
        {
            var paths = new List<RayPath>();
            foreach (var word in text.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (!Enum.TryParse(word.Trim(), true, out RayPath path)) throw new ArgumentException("Unknown path '" + word + "': native, burst or managed.");
                if (!paths.Contains(path)) paths.Add(path);
            }
            if (paths.Count == 0) throw new ArgumentException("No path to measure.");
            return paths.ToArray();
        }

        /// <summary>The words the tab gives a result: Never seen, Under the ground, Too far, Mostly hidden, Visible.</summary>
        internal static string Class(VisibilityResult result) => result.state switch
        {
            VisibilityState.Hidden when result.tooFar => "Too far",
            VisibilityState.Hidden => result.underGround ? "Under the ground" : "Never seen",
            VisibilityState.MostlyHidden => "Mostly hidden",
            _ => "Visible",
        };

        /// <summary>Sets the switches for a path; the returned scope puts them back.</summary>
        internal static IDisposable Use(RayPath path)
        {
            bool native = TriangleRays.UseNative, off = VisibilityRayAcceleration.off;
            TriangleRays.UseNative = path == RayPath.Native;
            VisibilityRayAcceleration.off = path == RayPath.Managed;
            return new Restore(() =>
            {
                TriangleRays.UseNative = native;
                VisibilityRayAcceleration.off = off;
            });
        }

        /// <summary>Why a run did not take the path asked (null: it did). No pass through a fallback.</summary>
        internal static string Invalid(RayPath path, VisibilityProgress progress)
        {
            switch (path)
            {
                case RayPath.Native:
                    return progress.nativeOn ? null : "Native asked, but the run was not in the plugin (meshlab-rays missing or another ABI).";
                case RayPath.Burst:
                    if (progress.nativeOn) return "Burst asked, but the run was in the plugin.";
                    if (!progress.burstOn) return "Burst asked, but the kernel was not there (com.unity.burst missing or its compilation off).";
                    if (progress.burstManaged > 0) return $"Burst asked, but {progress.burstManaged} objects ran its managed copy (not compiled).";
                    return null;
                default:
                    return progress.nativeOn || progress.burstOn ? "C# asked, but the run was in the plugin or Burst." : null;
            }
        }

        sealed class Restore : IDisposable
        {
            Action undo;
            public Restore(Action undo) => this.undo = undo;
            public void Dispose()
            {
                undo?.Invoke();
                undo = null;
            }
        }

        // One run of the analysis and what it measured.
        sealed class Run
        {
            public RayPath path;
            public int round; // -1: the warm-up
            public double totalMs, buildMs, castMs;
            public long rays, peakPrivate, basePrivate, baseManaged, peakManaged;
            public string invalid;
            public List<VisibilityResult> results;
        }

        sealed class Bench
        {
            readonly VisibilitySettings settings;
            readonly RayPath[] paths;
            readonly int repeat;
            readonly string output;
            readonly List<Run> runs = new List<Run>();
            readonly Queue<(RayPath path, int round)> todo = new Queue<(RayPath, int)>();
            VisibilityScene scene;
            double captureMs;
            Task<List<VisibilityResult>> working;
            Run current;
            VisibilityProgress progress;
            IDisposable switches, compiler;
            Timer sampler;
            Stopwatch clock;

            internal Bench(VisibilitySettings settings, RayPath[] paths, int repeat, string output)
            {
                this.settings = settings;
                this.paths = paths;
                this.repeat = repeat;
                this.output = output;
            }

            internal void Start()
            {
                var c = Stopwatch.StartNew();
                scene = VisibilityScene.Capture(settings, out string error);
                captureMs = c.Elapsed.TotalMilliseconds;
                if (scene == null) throw new InvalidOperationException("The scene could not be read: " + error);
                // Burst compiles its kernel at once inside this scope, instead of running its managed copy meanwhile.
                compiler = VisibilityRayAcceleration.beginTestScope?.Invoke();
                for (int round = -1; round < repeat; round++)
                    foreach (var path in paths) todo.Enqueue((path, round));
                Listen(Step, true);
            }

            void Step()
            {
                try
                {
                    if (working != null)
                    {
                        if (!working.IsCompleted) return;
                        Finish();
                    }
                    if (todo.Count == 0)
                    {
                        Listen(Step, false);
                        End();
                        return;
                    }
                    Begin(todo.Dequeue());
                }
                catch (Exception error)
                {
                    Listen(Step, false);
                    Cleanup();
                    Fail(output, error.ToString());
                }
            }

            static void Listen(EditorApplication.CallbackFunction step, bool on)
            {
                if (on) EditorApplication.update += step;
                else EditorApplication.update -= step;
            }

            void Begin((RayPath path, int round) next)
            {
                // The managed base after a full collection (GetTotalMemory(true) collects and waits for the finalizers), so
                // the previous run's garbage is not counted against this one.
                long baseManaged = GC.GetTotalMemory(true);
                using (var process = Process.GetCurrentProcess())
                    current = new Run { path = next.path, round = next.round, basePrivate = process.PrivateMemorySize64, baseManaged = baseManaged };
                current.peakPrivate = current.basePrivate;
                current.peakManaged = current.baseManaged;
                var run = current;
                sampler = new Timer(_ => Sample(run), null, 0, 20);
                switches = Use(next.path);
                progress = new VisibilityProgress();
                var p = progress;
                var s = scene;
                var set = settings;
                clock = Stopwatch.StartNew();
                var started = clock;
                // The run's time stops on the worker as it ends, not at the next editor update that sees it done.
                working = Task.Run(() =>
                {
                    try { return VisibilityAnalysis.Run(s, set, p, CancellationToken.None); }
                    finally { started.Stop(); }
                });
            }

            static void Sample(Run run)
            {
                try
                {
                    using var process = Process.GetCurrentProcess();
                    long privateBytes = process.PrivateMemorySize64, managed = GC.GetTotalMemory(false);
                    lock (run)
                    {
                        run.peakPrivate = Math.Max(run.peakPrivate, privateBytes);
                        run.peakManaged = Math.Max(run.peakManaged, managed);
                    }
                }
                catch (InvalidOperationException)
                {
                    // The process's numbers could not be read this time: the next sample takes them.
                }
            }

            void Finish()
            {
                double total = clock.Elapsed.TotalMilliseconds; // stopped by the worker
                sampler.Dispose();
                sampler = null;
                Sample(current);
                switches.Dispose();
                switches = null;
                if (working.IsFaulted) throw working.Exception.GetBaseException();
                current.results = working.Result;
                working = null;
                current.totalMs = total;
                current.buildMs = progress.buildSeconds * 1000;
                current.castMs = progress.castSeconds * 1000;
                current.rays = Interlocked.Read(ref progress.rays);
                current.invalid = Invalid(current.path, progress);
                runs.Add(current);
                UvtLog.Info($"[Visibility ray bench] {current.path} {(current.round < 0 ? "warm-up" : "round " + (current.round + 1))}: " +
                    $"total {current.totalMs:0} ms, tree {current.buildMs:0} ms, rays {current.castMs:0} ms ({current.rays:N0})" +
                    (current.invalid != null ? " INVALID: " + current.invalid : ""));
            }

            void Cleanup()
            {
                sampler?.Dispose();
                switches?.Dispose();
                compiler?.Dispose();
                sampler = null;
                switches = compiler = null;
            }

            void End()
            {
                Cleanup();
                var measured = runs.Where(r => r.round >= 0).ToList();
                bool valid = runs.All(r => r.invalid == null);
                var json = new StringBuilder("{");
                json.Append("\"unity\":").Append(VisibilityWalkingBench.Quote(Application.unityVersion));
                json.Append(",\"valid\":").Append(valid ? "true" : "false");
                json.Append(",\"scenes\":[").Append(string.Join(",", Enumerable.Range(0, UnityEngine.SceneManagement.SceneManager.sceneCount)
                    .Select(i => VisibilityWalkingBench.Quote(UnityEngine.SceneManagement.SceneManager.GetSceneAt(i).path)))).Append("]");
                json.Append(",\"settings\":").Append(JsonUtility.ToJson(settings));
                json.Append(",\"scene\":{\"captureMs\":").Append(Num(captureMs))
                    .Append(",\"triangles\":").Append(scene.occluders.Length / 3)
                    .Append(",\"cutoutTriangles\":").Append(scene.clip == null || scene.clip.maskOf == null ? 0 : scene.clip.maskOf.Count(m => m >= 0))
                    .Append(",\"objects\":").Append(scene.targets.Count)
                    .Append(",\"eyes\":").Append(scene.eyes?.Length ?? 0).Append("}");
                json.Append(",\"runs\":[").Append(string.Join(",", runs.Select(RunJson))).Append("]");
                json.Append(",\"paths\":{").Append(string.Join(",", paths.Select(p => VisibilityWalkingBench.Quote(p.ToString()) + ":" + Summary(measured.Where(r => r.path == p && r.invalid == null).ToList())))).Append("}");
                var first = paths.ToDictionary(p => p, p => measured.FirstOrDefault(r => r.path == p && r.invalid == null));
                var csvPaths = paths.Where(p => first[p] != null).ToArray();
                var pairs = Pairs(first);
                json.Append(",\"comparisons\":[").Append(string.Join(",", pairs)).Append("]");
                json.Append(",\"repeatable\":{").Append(string.Join(",", paths.Select(p => VisibilityWalkingBench.Quote(p.ToString()) + ":" + Repeatable(measured.Where(r => r.path == p && r.invalid == null).ToList())))).Append("}");
                json.Append("}");
                VisibilityWalkingBench.Write(System.IO.Path.Combine(output, "report.json"), json.ToString());
                VisibilityWalkingBench.Write(System.IO.Path.Combine(output, "objects.csv"), Csv(csvPaths, first));
                UvtLog.Info("[Visibility ray bench] Report: " + System.IO.Path.GetFullPath(System.IO.Path.Combine(output, "report.json")) + (valid ? "" : " (INVALID runs: see the report)"));
                if (Application.isBatchMode) EditorApplication.Exit(valid ? 0 : 1);
            }

            List<string> Pairs(Dictionary<RayPath, Run> first)
            {
                var pairs = new List<string>();
                for (int a = 0; a < paths.Length; a++)
                    for (int b = a + 1; b < paths.Length; b++)
                        if (first[paths[a]] != null && first[paths[b]] != null)
                            pairs.Add(Compare(paths[a], first[paths[a]].results, paths[b], first[paths[b]].results));
                return pairs;
            }

            static string RunJson(Run r) =>
                "{\"path\":\"" + r.path + "\",\"round\":" + r.round + ",\"totalMs\":" + Num(r.totalMs) + ",\"buildMs\":" + Num(r.buildMs) +
                ",\"castMs\":" + Num(r.castMs) + ",\"rays\":" + r.rays +
                ",\"peakPrivateMB\":" + Num((r.peakPrivate - r.basePrivate) / 1048576.0) + ",\"peakManagedMB\":" + Num((r.peakManaged - r.baseManaged) / 1048576.0) +
                ",\"invalid\":" + (r.invalid == null ? "null" : VisibilityWalkingBench.Quote(r.invalid)) + "}";

            static string Summary(List<Run> list)
            {
                if (list.Count == 0) return "null";
                double Median(Func<Run, double> f)
                {
                    var v = list.Select(f).OrderBy(x => x).ToArray();
                    return v.Length % 2 == 1 ? v[v.Length / 2] : (v[v.Length / 2 - 1] + v[v.Length / 2]) * .5;
                }
                var results = list.FirstOrDefault(r => r.results != null)?.results;
                string classes = results == null ? "{}" : "{" + string.Join(",", results.GroupBy(Class).OrderBy(g => g.Key)
                    .Select(g => VisibilityWalkingBench.Quote(g.Key) + ":" + g.Count())) + "}";
                return "{\"medianTotalMs\":" + Num(Median(r => r.totalMs)) + ",\"medianBuildMs\":" + Num(Median(r => r.buildMs)) +
                    ",\"medianCastMs\":" + Num(Median(r => r.castMs)) + ",\"medianPeakPrivateMB\":" + Num(Median(r => (r.peakPrivate - r.basePrivate) / 1048576.0)) +
                    ",\"rays\":" + list[0].rays + ",\"classes\":" + classes + "}";
            }

            // The objects two paths judge differently; a false Never seen is one path's Never seen where the other saw it.
            static string Compare(RayPath a, List<VisibilityResult> ra, RayPath b, List<VisibilityResult> rb)
            {
                int same = 0, aNever = 0, bNever = 0, other = 0;
                var lines = new List<string>();
                for (int i = 0; i < ra.Count && i < rb.Count; i++)
                {
                    string ca = Class(ra[i]), cb = Class(rb[i]);
                    if (ca == cb) { same++; continue; }
                    if (ca == "Never seen" && rb[i].state != VisibilityState.Hidden) aNever++;
                    else if (cb == "Never seen" && ra[i].state != VisibilityState.Hidden) bNever++;
                    else other++;
                    if (lines.Count < 500)
                        lines.Add("{\"object\":" + VisibilityWalkingBench.Quote(ra[i].target.path) + ",\"" + a + "\":" + VisibilityWalkingBench.Quote(ca) +
                            ",\"" + b + "\":" + VisibilityWalkingBench.Quote(cb) + ",\"seen\":[" + ra[i].seen + "," + rb[i].seen + "],\"samples\":" + ra[i].samples + "}");
                }
                return "{\"a\":\"" + a + "\",\"b\":\"" + b + "\",\"same\":" + same + ",\"differ\":" + (ra.Count - same) +
                    ",\"falseNeverSeenIn" + a + "\":" + aNever + ",\"falseNeverSeenIn" + b + "\":" + bNever + ",\"otherDifferences\":" + other +
                    ",\"objects\":[" + string.Join(",", lines) + "]}";
            }

            // Whether a path judges every object alike round after round.
            static string Repeatable(List<Run> list)
            {
                if (list.Count < 2) return "null";
                int differ = 0;
                for (int k = 1; k < list.Count; k++)
                    for (int i = 0; i < list[0].results.Count; i++)
                        if (Class(list[0].results[i]) != Class(list[k].results[i])) differ++;
                return "{\"rounds\":" + list.Count + ",\"differences\":" + differ + "}";
            }

            string Csv(RayPath[] csvPaths, Dictionary<RayPath, Run> first)
            {
                var csv = new StringBuilder("object,triangles");
                foreach (var p in csvPaths) csv.Append(',').Append(p).Append(",").Append(p).Append(" seen/samples");
                csv.Append('\n');
                for (int i = 0; i < scene.targets.Count; i++)
                {
                    var target = scene.targets[i];
                    csv.Append(CsvField(target.path)).Append(',').Append(target.triangleCount);
                    foreach (var p in csvPaths)
                    {
                        var r = first[p].results[i];
                        csv.Append(',').Append(Class(r)).Append(',').Append(r.seen).Append('/').Append(r.samples);
                    }
                    csv.Append('\n');
                }
                return csv.ToString();
            }

            static string CsvField(string text) => "\"" + (text ?? "").Replace("\"", "\"\"") + "\"";

            static string Num(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
        }
    }
}
