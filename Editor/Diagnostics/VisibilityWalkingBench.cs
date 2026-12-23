// VisibilityWalkingBench.cs — the Visibility tab's "Reading where the player walks" timed before and after it ran in steps,
// on the open scenes or a COPY of a level opened unsaved: the read in one call (as it ran before: the editor held for all of
// it), the read in steps as the tab's job runs it, a Cancel in the middle and a read after it, and the walkings compared.
// Writes one JSON report and the timings to the log. Never saves a scene or an asset; the NavMesh is left as it was.
//
// Interactive: Tools > Mesh Lab > Diagnostics > Visibility Walking Timing (the open scenes, the tab's default settings).
// Batch (no -quit, no -nographics: the read runs from the editor update; the editor exits when the report is written):
//   Unity.exe -batchmode -projectPath P -executeMethod SashaRX.UnityMeshLab.VisibilityWalkingBench.RunBatch
//     -walkBenchScenes "Assets/Copy/Level_Plan.unity;Assets/Copy/Level_Plan_Interiors.unity"   first Single, the rest Additive
//     [-walkBenchOut D:\Temp\walking.json]     report (default: Library/MeshLab/VisibilityWalkingBench.json)
//     [-walkBenchSettings D:\Temp\vis.json]    VisibilitySettings as JsonUtility writes them (default: the tab's defaults)
//     [-walkBenchCancelAfter 3]                seconds into the read in steps before its Cancel (default 3)
// Exit code in batch: 0 done, 1 failed (the report holds the error).

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    public static class VisibilityWalkingBench
    {
        const string DefaultOut = "Library/MeshLab/VisibilityWalkingBench.json";

        const string MenuPath = DiagnosticsMenu.Root + "Visibility Walking Timing";

        [MenuItem(MenuPath, validate = true)]
        static bool CanRunHere() => DebugUi.Enabled && UiJob.BusyReason == null;

        [MenuItem(MenuPath, false, DiagnosticsMenu.Timing + 1)]
        static void RunHere()
        {
            if (UiJob.BusyReason != null)
            {
                UvtLog.Warn("[Visibility bench] " + UiJob.BusyReason);
                return;
            }
            new Run(new VisibilitySettings(), DefaultOut, 3.0, batch: false).Start();
        }

        /// <summary>The batch entry (-executeMethod).</summary>
        public static void RunBatch()
        {
            string output = Arg("-walkBenchOut") ?? DefaultOut;
            try
            {
                var settings = new VisibilitySettings();
                string settingsPath = Arg("-walkBenchSettings");
                if (!string.IsNullOrEmpty(settingsPath)) JsonUtility.FromJsonOverwrite(File.ReadAllText(settingsPath), settings);
                OpenScenes(Arg("-walkBenchScenes"));
                double cancelAfter = double.TryParse(Arg("-walkBenchCancelAfter"), NumberStyles.Float, CultureInfo.InvariantCulture, out var c) ? c : 3.0;
                new Run(settings, output, cancelAfter, batch: true).Start();
            }
            catch (Exception error)
            {
                TryWrite(output, "{\"error\":" + Quote(error.ToString()) + "}");
                EditorApplication.Exit(1);
            }
        }

        /// <summary>
        /// The scenes a batch bench measures, "a.unity;b.unity": the first Single, the rest Additive; nothing for none. Batch
        /// only, before the bench starts (VisibilityRayBench opens its scenes here too). Never saves.
        /// </summary>
        internal static void OpenScenes(string scenes)
        {
            if (string.IsNullOrEmpty(scenes)) return;
            var paths = scenes.Split(';').Where(p => !string.IsNullOrWhiteSpace(p)).ToArray();
            for (int i = 0; i < paths.Length; i++)
                EditorSceneManager.OpenScene(paths[i].Trim(), i == 0 ? OpenSceneMode.Single : OpenSceneMode.Additive);
        }

        // Writes the report; false (the reason in the log) when it cannot be written: a batch run still exits.
        static bool TryWrite(string path, string text)
        {
            try
            {
                Write(path, text);
                return true;
            }
            catch (Exception error)
            {
                UvtLog.Error("[Visibility bench] The report could not be written to " + path + ": " + error.Message);
                return false;
            }
        }

        internal static string Arg(string name)
        {
            var args = Environment.GetCommandLineArgs();
            for (int i = 0; i + 1 < args.Length; i++)
                if (args[i] == name) return args[i + 1];
            return null;
        }

        internal static void Write(string path, string text)
        {
            var folder = Path.GetDirectoryName(Path.GetFullPath(path));
            if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);
            WholeFile.WriteAllText(path, text);
        }

        internal static string Quote(string text) => "\"" + (text ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n").Replace("\r", "") + "\"";

        static string Num(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

        // One bench, advanced from the editor update: whole, steps, cancel, steps again.
        sealed class Run
        {
            readonly VisibilitySettings settings;
            readonly string output;
            readonly double cancelAfter;
            readonly bool batch;
            readonly StringBuilder json = new StringBuilder("{");
            readonly Stopwatch clock = new Stopwatch();
            readonly List<double> frames = new List<double>();
            int stage;
            double lastFrame = -1, cancelAt = -1;
            UiJob job;
            UiJobOutcome outcome;
            Exception failure;
            // Why the bench could not compare (a read that failed or gave nothing): the batch run exits with 1.
            string failed;
            VisibilityScene.WalkingRead read;
            VisibilityWalking whole;
            bool over;
            int dataBefore, navMeshBefore;

            internal Run(VisibilitySettings settings, string output, double cancelAfter, bool batch)
            {
                this.settings = settings;
                this.output = output;
                this.cancelAfter = cancelAfter;
                this.batch = batch;
            }

            internal void Start()
            {
                dataBefore = NavMeshDataCount();
                navMeshBefore = ProbeNavMeshCapture.Triangulate().TriangleCount;
                json.Append("\"unity\":").Append(Quote(Application.unityVersion));
                json.Append(",\"scenes\":[").Append(string.Join(",", Enumerable.Range(0, UnityEngine.SceneManagement.SceneManager.sceneCount)
                    .Select(i => Quote(UnityEngine.SceneManagement.SceneManager.GetSceneAt(i).path)))).Append("]");
                json.Append(",\"settings\":").Append(JsonUtility.ToJson(settings));
                Whole();
                Updates(Step, true);
            }

            // Before: the read in one call, the editor held for all of it.
            void Whole()
            {
                var once = new VisibilityScene.WalkingRead(settings, inSteps: false);
                var c = Stopwatch.StartNew();
                once.Drain();
                double ms = c.Elapsed.TotalMilliseconds;
                whole = once.Walking;
                if (whole == null) failed = "The read in one call gave no walking: " + once.Error;
                json.Append(",\"whole\":{\"totalMs\":").Append(Num(ms)).Append(",\"longestHoldMs\":").Append(Num(ms))
                    .Append(",\"error\":").Append(Quote(once.Error)).Append(",\"triangles\":").Append(whole == null ? 0 : whole.indices.Length / 3)
                    .Append(",\"parts\":").Append(Parts(once.Timings)).Append("}");
                UvtLog.Info("[Visibility bench] Before (one call): " + once.Timings.Report("whole"));
            }

            void StartSteps()
            {
                read = new VisibilityScene.WalkingRead(settings, inSteps: true);
                job = new UiJob("Visibility walking bench").InSlices("Reading where the player walks", read.Run,
                    VisibilityScene.WalkingRead.SliceSeconds, () => read.Doing);
                job.Then((ended, error) =>
                {
                    outcome = ended;
                    failure = error;
                    over = true;
                });
                over = false;
                frames.Clear();
                lastFrame = -1;
                clock.Restart();
                if (!job.Start()) throw new InvalidOperationException(UiJob.BusyReason ?? "The read could not start.");
            }

            void Step()
            {
                try
                {
                    double now = clock.Elapsed.TotalMilliseconds;
                    if (lastFrame >= 0) frames.Add(now - lastFrame);
                    lastFrame = now;
                    switch (stage)
                    {
                        case 0:
                            StartSteps();
                            stage = 1;
                            break;
                        case 1:
                            if (!over) break;
                            Steps("steps");
                            if (Required("steps")) return;
                            StartSteps();
                            cancelAt = cancelAfter * 1000;
                            stage = 2;
                            break;
                        case 2:
                            if (!over && now >= cancelAt)
                            {
                                job.Cancel();
                                cancelAt = now;
                                stage = 3;
                            }
                            else if (over)
                            {
                                json.Append(",\"cancel\":{\"skipped\":\"the read ended before ").Append(Num(cancelAfter)).Append(" s\"}");
                                StartSteps();
                                stage = 4;
                            }
                            break;
                        case 3:
                            if (!over) break;
                            double answered = now - cancelAt;
                            json.Append(",\"cancel\":{\"atMs\":").Append(Num(cancelAt)).Append(",\"doing\":").Append(Quote(read.Doing))
                                .Append(",\"answeredMs\":").Append(Num(answered)).Append(",\"walkingGiven\":").Append(read.Walking != null ? "true" : "false")
                                .Append(",\"buildsAlive\":").Append(ProbeNavMeshBuild.Alive)
                                .Append(",\"navMeshDataLeft\":").Append(NavMeshDataCount() - dataBefore)
                                .Append(",\"navMeshTrianglesChanged\":").Append(ProbeNavMeshCapture.Triangulate().TriangleCount - navMeshBefore).Append("}");
                            StartSteps();
                            stage = 4;
                            break;
                        case 4:
                            if (!over) break;
                            Steps("afterCancel");
                            if (Required("afterCancel")) return;
                            Finish(failed == null ? 0 : 1);
                            break;
                    }
                }
                catch (Exception error)
                {
                    json.Append(",\"error\":").Append(Quote(error.ToString()));
                    Finish(1);
                }
            }

            // After: the read in steps, how the editor's frames went meanwhile, and its walking against the one-call read's.
            void Steps(string key)
            {
                var t = read.Timings;
                var gaps = frames.ToList();
                json.Append(",\"").Append(key).Append("\":{\"totalMs\":").Append(Num(clock.Elapsed.TotalMilliseconds))
                    .Append(",\"error\":").Append(Quote(read.Error))
                    .Append(",\"mainMs\":").Append(Num(t.MainTotal)).Append(",\"mainRuns\":").Append(t.Runs.Count)
                    .Append(",\"mainRunP95Ms\":").Append(Num(t.P95Run)).Append(",\"mainRunMaxMs\":").Append(Num(t.LongestRun))
                    .Append(",\"editorFrames\":").Append(gaps.Count)
                    .Append(",\"editorFrameP95Ms\":").Append(Num(VisibilityReadTimings.Percentile(gaps, .95)))
                    .Append(",\"editorFrameMaxMs\":").Append(Num(VisibilityReadTimings.Percentile(gaps, 1)))
                    .Append(",\"parts\":").Append(Parts(t))
                    .Append(",\"compare\":").Append(Compare(whole, read.Walking, settings)).Append("}");
                UvtLog.Info("[Visibility bench] After (" + key + "): " + t.Report(key) + string.Format(CultureInfo.InvariantCulture,
                    "\n  editor frames {0}: p95 {1:0.0} ms, longest {2:0.0} ms", gaps.Count,
                    VisibilityReadTimings.Percentile(gaps, .95), VisibilityReadTimings.Percentile(gaps, 1)));
            }

            // A read that had to give the walking and did not: the bench ends as failed. True when it ended.
            bool Required(string key)
            {
                if (outcome == UiJobOutcome.Done && read.Walking != null) return false;
                failed = failed ?? $"The read \"{key}\" ended {outcome}: " + (failure?.Message ?? read.Error ?? "no walking");
                Finish(1);
                return true;
            }

            void Finish(int code)
            {
                Updates(Step, false);
                if (job != null && job.IsRunning) job.Cancel();
                if (failed != null) json.Append(",\"failed\":").Append(Quote(failed));
                json.Append(",\"buildsAliveAtEnd\":").Append(ProbeNavMeshBuild.Alive)
                    .Append(",\"navMeshDataLeftAtEnd\":").Append(NavMeshDataCount() - dataBefore).Append("}");
                bool written = TryWrite(output, json.ToString());
                if (written) UvtLog.Info("[Visibility bench] Report: " + Path.GetFullPath(output));
                if (failed != null) UvtLog.Warn("[Visibility bench] " + failed);
                if (batch) EditorApplication.Exit(written ? code : 1);
            }

            static int NavMeshDataCount() =>
#if MESHLAB_AI_MODULE
                Resources.FindObjectsOfTypeAll<UnityEngine.AI.NavMeshData>().Length;
#else
                0;
#endif
        }

        // EditorApplication.update is a static event: set from a static method.
        static void Updates(EditorApplication.CallbackFunction step, bool on)
        {
            EditorApplication.update -= step;
            if (on) EditorApplication.update += step;
        }

        static string Parts(VisibilityReadTimings timings) =>
            "[" + string.Join(",", timings.Parts.Select(p => "{\"scene\":" + Quote(p.scene) + ",\"part\":" + Quote(p.name) + ",\"wallMs\":" + Num(p.wall)
                + ",\"mainMs\":" + Num(p.main) + ",\"steps\":" + p.steps + ",\"longestStepMs\":" + Num(p.longest) + ",\"workerMs\":" + Num(p.worker) + "}")) + "]";

        // The two walkings' triangles as multisets (exact corners), their notes, and the places a run lays out on each.
        static string Compare(VisibilityWalking a, VisibilityWalking b, VisibilitySettings settings)
        {
            if (a == null || b == null) return "{\"comparable\":false}";
            var left = Keys(a);
            var right = Keys(b);
            int onlyA = 0, onlyB = 0;
            foreach (var pair in left)
            {
                right.TryGetValue(pair.Key, out int other);
                if (pair.Value > other) onlyA += pair.Value - other;
            }
            foreach (var pair in right)
            {
                left.TryGetValue(pair.Key, out int other);
                if (pair.Value > other) onlyB += pair.Value - other;
            }
            bool notes = a.notes.SequenceEqual(b.notes);
            var placesA = VisibilityPlaces.Place(a.vertices, a.indices, settings);
            var placesB = VisibilityPlaces.Place(b.vertices, b.indices, settings);
            bool samePlaces = placesA != null && placesB != null && placesA.places.SequenceEqual(placesB.places);
            return "{\"comparable\":true,\"trianglesWhole\":" + a.indices.Length / 3 + ",\"trianglesSteps\":" + b.indices.Length / 3
                + ",\"onlyInWhole\":" + onlyA + ",\"onlyInSteps\":" + onlyB + ",\"sameNotes\":" + (notes ? "true" : "false")
                + ",\"placesWhole\":" + (placesA?.places.Length ?? -1) + ",\"placesSteps\":" + (placesB?.places.Length ?? -1)
                + ",\"samePlaces\":" + (samePlaces ? "true" : "false") + "}";
        }

        static Dictionary<(Vector3, Vector3, Vector3), int> Keys(VisibilityWalking walking)
        {
            var keys = new Dictionary<(Vector3, Vector3, Vector3), int>();
            for (int i = 0; i + 2 < walking.indices.Length; i += 3)
            {
                var corners = new[] { walking.vertices[walking.indices[i]], walking.vertices[walking.indices[i + 1]], walking.vertices[walking.indices[i + 2]] }
                    .OrderBy(p => p.x).ThenBy(p => p.y).ThenBy(p => p.z).ToArray();
                var key = (corners[0], corners[1], corners[2]);
                keys.TryGetValue(key, out int n);
                keys[key] = n + 1;
            }
            return keys;
        }
    }
}
