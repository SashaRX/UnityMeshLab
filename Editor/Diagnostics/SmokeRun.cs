// SmokeRun.cs — takes a list of real models through Mesh Lab's whole chain and writes what happened: each model
// is copied (Assets/MeshLabSmoke/<time>/), and the COPY goes through Prepare (its recipe's chain), the UV2 Transfer
// Full Pipeline, LOD generation, the hub's Save into the FBX and the Collision tab's making, then is read back.
// Per model and stage the report holds the time, the holds of the main thread over 100 ms (a job's step over
// budget, a span of UiHoldMeter, a step of the run itself, a frame that came late), the errors and warnings
// logged, and the UV2 result's quality. The listed files are never changed: every write goes to the copy, and
// the save's overwrite question is answered for the copies only.
//
// The run never holds the editor itself: it is advanced from the editor update, one short step a frame, and
// each stage is the tool's own job (Prepare, LOD, Collision, Save) or awaited task (UV2), run as a button runs
// it, with its Cancel in the strip at the bottom of Mesh Lab. A Cancel there stops the run after that stage;
// Tools ▸ Mesh Lab ▸ Diagnostics ▸ Smoke Run ▸ Stop stops it too. Its own holds are the ones Unity cannot
// split: a copy's import, a mesh read for the UV2 measure.
//
// Interactive: Tools ▸ Mesh Lab ▸ Diagnostics ▸ Smoke Run ▸ Run the List (ProjectSettings/MeshLabSmokeModels.txt,
// Edit the List makes it), or Run Selected Models (the models and folders selected in the Project window).
// Frame gaps are only meaningful in batch mode or with the editor in focus (an editor in the background ticks slowly).
// Batch (no -quit: the run goes on from the editor update and exits when the report is written):
//   Unity.exe -batchmode -projectPath P -executeMethod SashaRX.UnityMeshLab.SmokeRun.RunBatch
//     [-smokeList D:\smoke.txt]                      the list (default: ProjectSettings/MeshLabSmokeModels.txt)
//     [-smokeModels "Assets/A.fbx;Assets/Props"]     entries in place of a list
//     [-smokeOut D:\Temp\smoke]                      the report's folder (default: Library/MeshLab/Smoke/<time>)
//     [-smokeLimit 20]                               models at most (default 20)
// Writes report.md, report.csv and log.txt. Exit code in batch: 0 every stage ran, 1 a stage failed, the run
// stopped or the report could not be written, 2 the run could not start.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>Public only for Unity -executeMethod.</summary>
    public static class SmokeRun
    {
        const string Menu = DiagnosticsMenu.Root + "Smoke Run/";
        internal const string EditListPath = Menu + "Edit the List";
        internal const string Tag = "[Smoke]";

        /// <summary>Where the copies go: a run's own folder under it, a model's folder under that.</summary>
        internal const string CopiesRoot = "Assets/MeshLabSmoke";

        const string DefaultOut = "Library/MeshLab/Smoke";

        static Run running;

        /// <summary>Whether a run is going on.</summary>
        internal static bool Running => running != null;

        [MenuItem(Menu + "Run the List", validate = true)]
        static bool CanRunList() => DebugUi.Enabled && running == null && UiJob.BusyReason == null;

        [MenuItem(Menu + "Run the List", false, DiagnosticsMenu.Smoke)]
        static void RunList()
        {
            if (!File.Exists(SmokeList.DefaultPath))
            {
                EditList();
                UvtLog.Warn($"{Tag} {SmokeList.DefaultPath} had no models: it is made now, with what it takes. Fill it, then Run the List again.");
                return;
            }
            Start(SmokeList.Parse(File.ReadAllText(SmokeList.DefaultPath)), SmokeList.DefaultLimit, null, batch: false);
        }

        [MenuItem(Menu + "Run Selected Models", validate = true)]
        static bool CanRunSelected() => DebugUi.Enabled && running == null && UiJob.BusyReason == null && Selection.assetGUIDs.Length > 0;

        [MenuItem(Menu + "Run Selected Models", false, DiagnosticsMenu.Smoke + 1)]
        static void RunSelected()
            => Start(Selection.assetGUIDs.Select(AssetDatabase.GUIDToAssetPath).Where(p => !string.IsNullOrEmpty(p)).ToList(),
                SmokeList.DefaultLimit, null, batch: false);

        [MenuItem(EditListPath, false, DiagnosticsMenu.Smoke + 2)]
        static void EditList()
        {
            if (!File.Exists(SmokeList.DefaultPath)) WholeFile.WriteAllText(SmokeList.DefaultPath, SmokeList.Template);
            EditorUtility.OpenWithDefaultApp(Path.GetFullPath(SmokeList.DefaultPath));
        }

        // A run in flight can be stopped whatever the setting says by now.
        [MenuItem(Menu + "Stop", validate = true)]
        static bool CanStop() => running != null;

        [MenuItem(Menu + "Stop", false, DiagnosticsMenu.Smoke + 3)]
        static void StopFromMenu() => running?.Stop("Stop was chosen in the menu");

        [MenuItem(Menu + "Delete the Copies", validate = true)]
        static bool CanDeleteCopies() => DebugUi.Enabled && running == null && AssetDatabase.IsValidFolder(CopiesRoot);

        [MenuItem(Menu + "Delete the Copies", false, DiagnosticsMenu.Smoke + 4)]
        static void DeleteCopies()
        {
            if (UiDialogs.Ask("Delete the smoke run's copies", $"Delete {CopiesRoot} and every copy the smoke runs made in it? The listed models are not touched.", "Delete", "Cancel"))
                AssetDatabase.DeleteAsset(CopiesRoot);
        }

        /// <summary>The batch entry (-executeMethod). Do not pass -quit: the run exits the editor when its report is written.</summary>
        public static void RunBatch()
        {
            var options = SmokeList.ParseArguments(Environment.GetCommandLineArgs());
            var entries = options.models;
            if (entries == null)
            {
                if (!File.Exists(options.list))
                {
                    UvtLog.Error($"{Tag} no list of models: {options.list} does not exist (give -smokeList or -smokeModels)");
                    Exit(2);
                    return;
                }
                entries = SmokeList.Parse(File.ReadAllText(options.list));
            }
            if (!Start(entries, options.limit, options.output, batch: true)) Exit(2);
        }

        static void Exit(int code)
        {
            if (Application.isBatchMode) EditorApplication.Exit(code);
        }

        static bool Start(List<string> entries, int limit, string output, bool batch)
        {
            if (running != null || UiJob.BusyReason != null)
            {
                UvtLog.Warn($"{Tag} not started: {(running != null ? "a smoke run is going on" : UiJob.BusyReason)}");
                return false;
            }
            if (entries.Count == 0)
            {
                UvtLog.Warn($"{Tag} not started: the list names no model");
                return false;
            }
            running = new Run(entries, limit, output, batch);
            running.Begin();
            return true;
        }

        // One run: its steps advanced from the editor update, a step a frame, waiting on what the step started.
        sealed class Run
        {
            readonly List<string> entries;
            readonly int limit;
            readonly bool batch;
            readonly string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            readonly string output;
            readonly SmokeReport report = new SmokeReport();
            readonly Stopwatch clock = new Stopwatch();
            readonly object logLock = new object();
            readonly StringBuilder log = new StringBuilder();
            const int LogLimit = 4 * 1024 * 1024;

            IEnumerator<Func<bool>> steps;
            Func<bool> waiting;
            // The stage that runs now; read by the log's handler on any thread.
            volatile SmokeStage stage;
            // What the run's own step does now, named in a hold it makes.
            string doing = "starting";
            long lastTick;
            bool stopAsked;
            string stopWhy;
            Func<FbxOverwriteChoice, HashSet<string>> answerBefore;

            // Static: what a run changes of the editor's update and of the one run going on.
            static void Listen(Run run) => EditorApplication.update += run.Tick;

            static void Unlisten(Run run) => EditorApplication.update -= run.Tick;

            static void Ended() => running = null;

            internal Run(List<string> entries, int limit, string output, bool batch)
            {
                this.entries = entries;
                this.limit = limit;
                this.batch = batch;
                this.output = string.IsNullOrEmpty(output) ? Path.Combine(DefaultOut, stamp) : output;
            }

            internal void Begin()
            {
                clock.Start();
                report.started = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
                report.unity = Application.unityVersion;
                report.version = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(SmokeRun).Assembly)?.version ?? "?";
                report.copies = CopiesRoot + "/" + stamp;
                // A script reload would drop the run with its copies half made.
                EditorApplication.LockReloadAssemblies();
                Application.logMessageReceivedThreaded += Logged;
                UiHoldMeter.Reported += Held;
                // The save asks which files to overwrite: the copies, and never another file.
                answerBefore = FbxOverwritePrompt.Answer;
                FbxOverwritePrompt.Answer = OnlyCopies;
                steps = Steps();
                Listen(this);
                UvtLog.Info($"{Tag} started: {entries.Count} entries, at most {limit} models; copies in {report.copies}, report in {output}");
            }

            internal void Stop(string why)
            {
                if (stopAsked) return;
                stopAsked = true;
                stopWhy = why;
                UvtLog.Info($"{Tag} stopping: {why}");
                UiJob.Current?.Cancel();
                if (UvProgress.IsActive) UvProgress.RequestCancel();
            }

            static HashSet<string> OnlyCopies(FbxOverwriteChoice choice)
            {
                string root = Path.GetFullPath(CopiesRoot).Replace('\\', '/');
                return new HashSet<string>(choice.rows.Select(row => row.path)
                    .Where(path => SmokeList.Under(Path.GetFullPath(path).Replace('\\', '/'), root)));
            }

            internal void Tick()
            {
                long now = Stopwatch.GetTimestamp();
                if (lastTick != 0) stage?.Gap(Seconds(now - lastTick));
                try
                {
                    var during = stage;
                    long from = Stopwatch.GetTimestamp();
                    bool more;
                    try
                    {
                        if (waiting != null && !waiting()) return;
                        waiting = null;
                        more = steps.MoveNext();
                    }
                    catch (Exception error)
                    {
                        UvtLog.Error($"{Tag} the run failed while {doing}: {error}");
                        report.stopped = true;
                        report.stoppedWhy = $"an error while {doing}: {error.Message}";
                        more = false;
                    }
                    (during ?? stage)?.Hold($"the smoke run's own step: {doing}", Seconds(Stopwatch.GetTimestamp() - from));
                    if (more) waiting = steps.Current;
                    else Finish();
                }
                finally { lastTick = Stopwatch.GetTimestamp(); }
            }

            static double Seconds(long ticks) => ticks / (double)Stopwatch.Frequency;

            void Logged(string message, string trace, LogType type)
            {
                lock (logLock)
                {
                    if (log.Length < LogLimit)
                        log.Append(DateTime.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture)).Append(' ').Append(type).Append(' ')
                            .Append(stage == null ? "" : $"[{Path.GetFileName(stage.model)} · {stage.stage}] ").Append(message).Append('\n');
                    var now = stage;
                    if (now == null || type == LogType.Log) return;
                    now.Log(type != LogType.Warning, message);
                }
            }

            void Held(string where, double seconds) => stage?.Hold("hold meter: " + where, seconds);

            // ── The stages ──

            IEnumerator<Func<bool>> Steps()
            {
                doing = "finding the models";
                var unknown = new List<string>();
                var found = Task.Run(() => SmokeList.Models(entries, File.Exists, FilesUnder, limit, CopiesRoot, unknown));
                yield return () => found.IsCompleted;
                if (found.IsFaulted) throw found.Exception.GetBaseException();
                var models = found.Result;
                foreach (string entry in unknown) UvtLog.Warn($"{Tag} '{entry}' is neither a model file nor a folder: left out");
                if (models.Count == 0)
                {
                    report.stopped = true;
                    report.stoppedWhy = "the list names no FBX model that exists";
                    yield break;
                }
                doing = "making the copies' folder";
                string runFolder = Folder(Folder(null, CopiesRoot), stamp);

                for (int i = 0; i < models.Count && !stopAsked; i++)
                {
                    UvtLog.Info($"{Tag} model {i + 1}/{models.Count}: {models[i]}");
                    foreach (var wait in Model(models[i], Folder(runFolder, $"{i + 1:00}_{Path.GetFileNameWithoutExtension(models[i])}")))
                        yield return wait;
                }
            }

            // One model's stages, its copy in folder.
            IEnumerable<Func<bool>> Model(string model, string folder)
            {
                string copy = null;
                foreach (var wait in Stage(model, "Copy", s => Copy(model, folder, s, c => copy = c))) yield return wait;
                if (copy == null) yield break;
                var stages = new List<(string name, Func<SmokeStage, IEnumerator<Func<bool>>> body)> { ("Prepare", s => Prepare(copy, s)) };
                var bench = new Bench();
                try
                {
                    stages.Add(("UV2", s => Uv2(copy, bench, s)));
                    stages.Add(("LOD", s => Lods(bench, s)));
                    stages.Add(("Save", s => Save(copy, bench, s)));
                    foreach (var (name, body) in stages)
                    {
                        if (stopAsked) yield break;
                        foreach (var wait in Stage(model, name, body)) yield return wait;
                    }
                }
                finally
                {
                    doing = "closing the model's instance";
                    bench.Close();
                }
                if (!stopAsked) foreach (var wait in Stage(model, "Collision", s => Collision(copy, bench, s))) yield return wait;
                if (!stopAsked) foreach (var wait in Stage(model, "Check", s => Check(copy, bench, s))) yield return wait;
            }

            static IEnumerable<string> FilesUnder(string folder)
                => Directory.Exists(folder)
                    ? Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Where(SmokeList.IsModel).Select(p => p.Replace('\\', '/'))
                    : null;

            // A folder under parent (made when it is not there); the root when parent is null.
            static string Folder(string parent, string name)
            {
                string path = parent == null ? name : parent + "/" + name;
                if (AssetDatabase.IsValidFolder(path)) return path;
                string guid = AssetDatabase.CreateFolder(parent ?? Path.GetDirectoryName(name).Replace('\\', '/'), parent == null ? Path.GetFileName(name) : name);
                return string.IsNullOrEmpty(guid) ? throw new IOException($"the folder {path} could not be made") : path;
            }

            // A stage: its record opened, its body's waits passed on, an error in it recorded as a failure, its record closed.
            // The run goes on to the next stage after a failure; a Cancel (or Stop) ends the run after the stage.
            IEnumerable<Func<bool>> Stage(string model, string name, Func<SmokeStage, IEnumerator<Func<bool>>> body)
            {
                var s = new SmokeStage { model = model, stage = name };
                lock (logLock) report.stages.Add(s);
                int overBudgetSeen = UiJob.OverBudget.Count;
                doing = $"{name} of {Path.GetFileName(model)}";
                var from = clock.Elapsed.TotalSeconds;
                stage = s;
                IEnumerator<Func<bool>> inner = null;
                try { inner = body(s); }
                catch (Exception error) { Failed(s, error); }
                while (inner != null)
                {
                    bool more;
                    try { more = inner.MoveNext(); }
                    catch (Exception error)
                    {
                        Failed(s, error);
                        more = false;
                    }
                    if (!more) break;
                    yield return inner.Current;
                }
                inner?.Dispose();
                var budget = UiJob.OverBudget;
                for (int i = overBudgetSeen; i < budget.Count; i++) s.Hold("job step over budget: " + budget[i].Key, budget[i].Value);
                lock (logLock) stage = null;
                s.seconds = clock.Elapsed.TotalSeconds - from;
                if (s.status == SmokeStatus.Cancelled) Stop($"Cancel was pressed during {name} of {Path.GetFileName(model)}");
                UvtLog.Info($"{Tag} {Path.GetFileName(model)} · {name}: {s.Final}, {s.seconds:F1} s{(s.note.Length > 0 ? " — " + s.note : "")}");
            }

            static void Failed(SmokeStage s, Exception error)
            {
                s.status = error is OperationCanceledException ? SmokeStatus.Cancelled : SmokeStatus.Failed;
                s.note = (s.note.Length > 0 ? s.note + "; " : "") + error.GetBaseException().Message;
                UvtLog.Error($"{Tag} {Path.GetFileName(s.model)} · {s.stage} failed: {error}");
            }

            static Func<bool> Idle => () => UiJob.BusyReason == null;

            // Runs a tool's job as its button would, waits for its end; a Cancel or an error in it is the stage's.
            static IEnumerable<Func<bool>> RunJob(UiJob job, SmokeStage s)
            {
                yield return Idle;
                bool over = false;
                var outcome = UiJobOutcome.Done;
                Exception failed = null;
                job.Then((how, error) =>
                {
                    over = true;
                    outcome = how;
                    failed = error;
                });
                if (!job.Start())
                {
                    s.status = SmokeStatus.Failed;
                    s.note = "the job did not start: " + (UiJob.BusyReason ?? "it has nothing to do");
                    yield break;
                }
                yield return () => over;
                if (outcome == UiJobOutcome.Cancelled) s.status = SmokeStatus.Cancelled;
                else if (outcome == UiJobOutcome.Failed)
                {
                    s.status = SmokeStatus.Failed;
                    s.note = failed?.Message ?? "the job failed";
                }
            }

            // The model and its sidecar copied into its own folder; the sidecar first, so the copy's import finds it.
            IEnumerator<Func<bool>> Copy(string model, string folder, SmokeStage s, Action<string> copied)
            {
                string sidecar = Uv2DataAsset.GetSidecarPath(model);
                if (File.Exists(sidecar))
                {
                    doing = "copying the sidecar (an import)";
                    if (!AssetDatabase.CopyAsset(sidecar, folder + "/" + Path.GetFileName(sidecar)))
                        UvtLog.Warn($"{Tag} the sidecar {sidecar} was not copied: the copy runs without its UV2 data");
                    yield return null;
                }
                doing = "copying the model (an import, which Unity does not split)";
                string copy = folder + "/" + Path.GetFileName(model);
                if (!AssetDatabase.CopyAsset(model, copy))
                {
                    s.status = SmokeStatus.Failed;
                    s.note = $"{model} could not be copied";
                    yield break;
                }
                s.note = $"{new FileInfo(model).Length / 1024} KB{(File.Exists(sidecar) ? ", with its sidecar" : "")}";
                copied(copy);
            }

            // The copy through the chain of the recipe that matches it, as Prepare ▸ Apply runs it.
            IEnumerator<Func<bool>> Prepare(string copy, SmokeStage s)
            {
                doing = "choosing the recipe";
                var target = PrepareTarget.ForAsset(copy);
                if (target == null)
                {
                    s.status = SmokeStatus.Skipped;
                    s.note = "not a model the Prepare chain takes";
                    yield break;
                }
                var chain = PrepareRecipes.Chain(target, MeshLabProjectSettings.Instance.recipes);
                if (chain.Recipe == null)
                {
                    s.status = SmokeStatus.Skipped;
                    s.note = "no recipe matches the model (a recipe's folder pattern may name the original's folder)";
                    yield break;
                }
                PrepareResult result = null;
                var job = PrepareJob.Make("Smoke run: Prepare " + Path.GetFileName(copy), new[] { (target, chain) }, true,
                    (outcome, results) => result = results.FirstOrDefault());
                foreach (var wait in RunJob(job, s)) yield return wait;
                if (s.status != SmokeStatus.Ok) yield break;
                if (result == null)
                {
                    s.status = SmokeStatus.Failed;
                    s.note = "the chain gave no result (see the messages)";
                    yield break;
                }
                var applied = result.Steps.Where(step => step.Skipped == null).Select(step => step.Step.Name).ToList();
                s.note = $"recipe {result.Recipe}; steps {string.Join(", ", applied)}; {(result.Changes ? "changed the model" : "no change")}";
                if (result.Refused != null)
                {
                    s.status = SmokeStatus.Failed;
                    s.note += "; refused: " + result.Refused;
                }
                else if (result.BlocksApply) s.status = SmokeStatus.Failed;
            }

            // The UV2 Transfer Full Pipeline over an instance of the copy, as its button runs it; the result measured.
            IEnumerator<Func<bool>> Uv2(string copy, Bench bench, SmokeStage s)
            {
                doing = "opening an instance of the model";
                string refusal = bench.Open(copy);
                if (refusal != null)
                {
                    s.status = SmokeStatus.Failed;
                    s.note = refusal;
                    yield break;
                }
                doing = "starting the UV2 pipeline";
                var run = bench.workflow.RunFullPipelineUnshown();
                yield return () => run.IsCompleted;
                // A Cancel of a job the pipeline waits on (the UV input's import) ends the task as cancelled.
                if (run.IsCanceled)
                {
                    s.status = SmokeStatus.Cancelled;
                    yield break;
                }
                if (run.IsFaulted) throw run.Exception.GetBaseException();
                var (completed, cancelled) = run.Result;
                if (cancelled)
                {
                    s.status = SmokeStatus.Cancelled;
                    yield break;
                }
                if (!completed)
                {
                    s.status = SmokeStatus.Failed;
                    s.note = "the pipeline did not complete (see the messages)";
                    yield break;
                }
                bench.uvDone = true;

                // The meshes read here (Unity's arrays), measured on a worker.
                doing = "reading the UV2 result's meshes";
                var meshes = new List<(Vector3[] positions, int[] triangles, Vector2[] uv, Matrix4x4 toWorld)>();
                var quality = new SmokeUvQuality();
                foreach (var entry in bench.ctx.MeshEntries.Where(e => e.include))
                {
                    var mesh = entry.repackedMesh ? entry.repackedMesh : entry.transferredMesh;
                    var result = entry.shellTransferResult;
                    if (result != null)
                    {
                        quality.vertices += result.verticesTotal;
                        quality.transferred += result.verticesTransferred;
                        quality.shellsRejected += result.shellsRejected + result.shellsCollapsedToPoint;
                    }
                    if (!mesh) continue;
                    var uv = new List<Vector2>();
                    mesh.GetUVs(1, uv);
                    meshes.Add((mesh.vertices, mesh.triangles, uv.ToArray(), entry.renderer ? entry.renderer.transform.localToWorldMatrix : Matrix4x4.identity));
                    yield return null;
                }
                doing = "measuring the UV2 result";
                var measured = Task.Run(() =>
                {
                    foreach (var (positions, triangles, uv, toWorld) in meshes)
                    {
                        var q = TransferUvQuality.Measure(positions, triangles, uv, Vector2.one, toWorld);
                        quality.meshes++;
                        quality.faces += q.faces;
                        quality.degenerate += q.degenerateFaces;
                        quality.invalid += q.invalidFaces;
                        quality.stretched += q.stretchedFaces;
                        quality.overlapPairs += q.overlapPairs;
                        quality.outOfBoundsVertices += q.outOfBoundsVertices;
                        quality.worstAnisotropy = Math.Max(quality.worstAnisotropy, q.worstAnisotropy);
                    }
                });
                yield return () => measured.IsCompleted;
                if (measured.IsFaulted) throw measured.Exception.GetBaseException();
                s.uv = quality;
                s.note = quality.meshes == 0 ? "the pipeline made no UV2 mesh" : $"{quality.meshes} meshes, faults {quality.FaultShare:P1}";
                if (quality.meshes == 0) s.status = SmokeStatus.Failed;
            }

            // Two levels after the model's last, as LOD Gen's Generate makes them: each a third of the one before.
            IEnumerator<Func<bool>> Lods(Bench bench, SmokeStage s)
            {
                if (bench.ctx == null)
                {
                    s.status = SmokeStatus.Skipped;
                    s.note = "no instance of the model (see UV2)";
                    yield break;
                }
                doing = "planning the levels";
                var ctx = bench.ctx;
                long sourceTris = Triangles(ctx.ForLod(ctx.SourceLodIndex));
                int last = ctx.SourceLodIndex;
                long lastTris = sourceTris;
                for (int li = ctx.SourceLodIndex + 1; li < ctx.LodCount; li++)
                {
                    long tris = Triangles(ctx.ForLod(li));
                    if (tris == 0) continue;
                    last = li;
                    lastTris = tris;
                }
                int start = last + 1, count = Math.Min(2, 8 - start);
                if (count <= 0 || sourceTris == 0)
                {
                    s.status = SmokeStatus.Skipped;
                    s.note = sourceTris == 0 ? "no source mesh" : "the model has eight levels already";
                    yield break;
                }
                float lastRatio = Mathf.Clamp((float)lastTris / sourceTris, .01f, 1f);
                var options = new LodPipelineOps.Options
                {
                    count = count, ratios = new[] { lastRatio / 3, lastRatio / 9 }, firstGeneratedLod = start,
                    core = LodPipelineOps.CoreOptions.Default, sourceRatio = 1,
                };
                LodPipelineOps.Result result = null;
                var job = LodPipelineOps.Job(ctx, start, options, true, (outcome, made, error) => result = made, out string refused);
                if (job == null)
                {
                    s.status = SmokeStatus.Failed;
                    s.note = refused;
                    yield break;
                }
                foreach (var wait in RunJob(job, s)) yield return wait;
                if (s.status != SmokeStatus.Ok) yield break;
                if (result == null || !result.ok)
                {
                    s.status = SmokeStatus.Failed;
                    s.note = result?.error ?? "no result";
                    yield break;
                }
                bench.lodsDone = true;
                s.note = string.Join("; ", result.perLod.GroupBy(l => l.lodLevel).OrderBy(g => g.Key).Select(g =>
                    $"LOD{g.Key} {g.Sum(l => l.simplifiedTris)} tris{(g.Any(l => l.targetNotReached) ? " (target not reached)" : "")}"));
                if (result.perLod.Any(l => l.targetNotReached)) s.status = SmokeStatus.Warning;
            }

            // The mesh a level shows: the UV2 result, else the working mesh, else the import.
            static Mesh Counted(MeshEntry entry)
            {
                if (entry.repackedMesh) return entry.repackedMesh;
                return entry.originalMesh ? entry.originalMesh : entry.fbxMesh;
            }

            static long Triangles(IEnumerable<MeshEntry> entries)
            {
                long tris = 0;
                foreach (var entry in entries)
                {
                    var mesh = Counted(entry);
                    if (!mesh) continue;
                    for (int sub = 0; sub < mesh.subMeshCount; sub++) tris += mesh.GetIndexCount(sub) / 3;
                }
                return tris;
            }

            // The hub's Overwrite FBX of everything the instance holds (UV2 and the new levels), as its button saves.
            IEnumerator<Func<bool>> Save(string copy, Bench bench, SmokeStage s)
            {
                if (bench.ctx == null || !bench.uvDone && !bench.lodsDone)
                {
                    s.status = SmokeStatus.Skipped;
                    s.note = "nothing to save: neither UV2 nor LOD made a result";
                    yield break;
                }
                yield return Idle;
                var before = File.GetLastWriteTimeUtc(copy);
                doing = "starting the save";
                bench.ctx.Assets.ExportFbxPublic(true, FbxExportIntent.All);
                // The save is one job or two (the check of what to save, then the save itself, started a frame later):
                // each is heard as it comes, so a Cancel in either is the stage's, and the run's.
                var heard = new HashSet<UiJob>();
                bool cancelled = false;
                var assets = bench.ctx.Assets;
                yield return () =>
                {
                    var job = UiJob.Current;
                    if (job != null && heard.Add(job))
                        job.Then((outcome, error) => cancelled |= outcome == UiJobOutcome.Cancelled);
                    return !assets.Saving && UiJob.Current == null;
                };
                bool written = File.GetLastWriteTimeUtc(copy) != before;
                s.note = written ? $"written, {new FileInfo(copy).Length / 1024} KB" : "the FBX was not written (see the messages)";
                if (cancelled) s.status = SmokeStatus.Cancelled;
                else if (!written) s.status = SmokeStatus.Failed;
                else
                {
                    // What the read-back must find: the levels the instance held when it was saved, UV2 where the pipeline ran.
                    bench.savedLevels = bench.lodsDone && bench.ctx.LodGroup ? bench.ctx.LodGroup.lodCount : 0;
                    bench.savedUv2 = bench.uvDone;
                }
            }

            // The Collision tab's making of the copy, by the plan saved with it or as a Static Prop, written into its FBX.
            IEnumerator<Func<bool>> Collision(string copy, Bench bench, SmokeStage s)
            {
                var make = ModelCollision.Make;
                if (make == null)
                {
                    s.status = SmokeStatus.Skipped;
                    s.note = "the Collision tab's making is not loaded";
                    yield break;
                }
                doing = "choosing the collision plan";
                bool had = ModelCollision.Has(copy, out string node);
                var plan = CollisionPresets.PlanFor(SidecarStore.CollisionPlanOf(copy), CollisionStep.DefaultKind, out bool fromSaved);
                ModelCollision made = null;
                var job = new UiJob("Smoke run: Collision " + Path.GetFileName(copy))
                    .InSlices("Making the collision", () => make(copy, plan, true, result => made = result));
                foreach (var wait in RunJob(job, s)) yield return wait;
                if (s.status != SmokeStatus.Ok) yield break;
                string by = fromSaved ? "by the plan saved with the model" : "as " + CollisionStep.DefaultKind;
                string before = had ? $"; it had collision ('{node}')" : "";
                if (made == null)
                {
                    s.status = SmokeStatus.Failed;
                    s.note = "the making gave no result" + before;
                    yield break;
                }
                if (!made.written)
                {
                    s.status = SmokeStatus.Warning;
                    s.note = $"nothing written {by}: {made.refusal}{before}";
                    yield break;
                }
                bench.writtenColliders = made.colliders;
                int failedParts = made.parts.Count(CollisionReport.Failed);
                s.note = $"{made.colliders} collider meshes, {made.triangles} tris, {by}{before}" +
                    (failedParts > 0 ? $"; {failedParts} parts not built" : "") + (made.budget != null && made.budget.Over ? "; over the triangle limit" : "");
                if (failedParts > 0) s.status = SmokeStatus.Warning;
            }

            // The copy read back as Unity imported it last: its meshes, levels and collision, held to what the stages
            // before wrote (the levels saved, a collider made, UV2 where the pipeline ran).
            IEnumerator<Func<bool>> Check(string copy, Bench bench, SmokeStage s)
            {
                doing = "reading the copy back";
                var asset = AssetDatabase.LoadAssetAtPath<GameObject>(copy);
                if (asset == null)
                {
                    s.status = SmokeStatus.Failed;
                    s.note = "the copy does not import as a model any more";
                    yield break;
                }
                var filters = asset.GetComponentsInChildren<MeshFilter>(true).Where(f => f.sharedMesh).ToList();
                var rendered = filters.Where(f => !MeshNaming.IsCollision(f.name)).ToList();
                int collision = filters.Count - rendered.Count;
                int levels = asset.GetComponentsInChildren<LODGroup>(true).Select(g => g.lodCount).DefaultIfEmpty(0).Max();
                bool uv2 = rendered.Count > 0 && rendered.All(f => f.sharedMesh.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.TexCoord1));
                s.note = $"{rendered.Count} meshes, {levels} LOD levels, {collision} collision meshes, UV2 {(uv2 ? "on every mesh" : "missing on some")}, " +
                    $"{new FileInfo(copy).Length / 1024} KB";
                var lost = new List<string>();
                if (rendered.Count == 0) lost.Add("no mesh to draw");
                if (levels < bench.savedLevels) lost.Add($"{bench.savedLevels} LOD levels were saved, {levels} came back");
                if (bench.writtenColliders > 0 && collision == 0) lost.Add($"{bench.writtenColliders} collider meshes were written, none came back");
                if (bench.savedUv2 && !uv2) lost.Add("UV2 was saved, a mesh came back without it");
                if (lost.Count > 0)
                {
                    s.status = SmokeStatus.Failed;
                    s.note += "; lost: " + string.Join("; ", lost);
                }
                else if (!uv2) s.status = SmokeStatus.Warning;
            }

            void Finish()
            {
                Unlisten(this);
                Application.logMessageReceivedThreaded -= Logged;
                UiHoldMeter.Reported -= Held;
                FbxOverwritePrompt.Answer = answerBefore;
                EditorApplication.UnlockReloadAssemblies();
                Ended();
                report.seconds = clock.Elapsed.TotalSeconds;
                if (stopAsked && !report.stopped)
                {
                    report.stopped = true;
                    report.stoppedWhy = stopWhy;
                }
                bool written = true;
                try
                {
                    Directory.CreateDirectory(output);
                    WholeFile.WriteAllText(Path.Combine(output, "report.md"), report.Markdown());
                    WholeFile.WriteAllText(Path.Combine(output, "report.csv"), report.Csv());
                    lock (logLock) WholeFile.WriteAllText(Path.Combine(output, "log.txt"), log.ToString());
                    string words = $"{Tag} over in {report.seconds:F0} s: {report.Models.Count()} models, " +
                        $"{report.stages.Count(x => x.Final == SmokeStatus.Failed)} stages failed, {report.stages.Sum(x => x.holds.Count)} holds. " +
                        $"Report: {Path.GetFullPath(Path.Combine(output, "report.md"))}";
                    if (report.Failed) UvtLog.Warn(words);
                    else UvtLog.Info(words);
                }
                catch (Exception error)
                {
                    UvtLog.Error($"{Tag} the report could not be written to {output}: {error.Message}");
                    written = false;
                }
                if (batch) Exit(report.Failed || !written ? 1 : 0);
            }
        }

        // An instance of a copy in a preview scene of its own, a context over its LOD group and a UV2 workflow no
        // window shows: what UV2, LOD and Save work on. No scene of the user's is touched.
        sealed class Bench
        {
            internal UvToolContext ctx;
            internal UvTransferWorkflow workflow;
            internal bool uvDone, lodsDone;
            // What the read-back must find (Check): kept after Close.
            internal int savedLevels, writtenColliders;
            internal bool savedUv2;
            UvCanvasView canvas;
            UnityEngine.SceneManagement.Scene scene;

            // Null when open, else why not.
            internal string Open(string copy)
            {
                var asset = AssetDatabase.LoadAssetAtPath<GameObject>(copy);
                if (asset == null) return "the copy does not import as a model";
                scene = EditorSceneManager.NewPreviewScene();
                var root = (GameObject)PrefabUtility.InstantiatePrefab(asset, scene);
                var groups = root.GetComponentsInChildren<LODGroup>(true);
                if (groups.Length > 1) return $"the model has {groups.Length} LOD groups; the run takes a model with one or none";
                var group = groups.Length == 1 ? groups[0] : LodHierarchy.CreateByName(root, false, out _, out _, out _);
                if (group == null) return "the model has no mesh";
                ctx = new UvToolContext();
                ctx.Refresh(group);
                canvas = new UvCanvasView();
                canvas.Init();
                workflow = new UvTransferWorkflow();
                workflow.OnActivate(ctx, canvas);
                return null;
            }

            internal void Close()
            {
                try
                {
                    if (workflow != null)
                    {
                        workflow.OnDeactivate();
                        ((ISweepHost)workflow).ResetWorkingCopies();
                    }
                    if (ctx != null)
                        foreach (var mesh in ctx.GeneratedLodMeshes.Values.Where(m => m && !AssetDatabase.Contains(m)))
                            UnityEngine.Object.DestroyImmediate(mesh);
                }
                catch (Exception error) { UvtLog.Warn($"{Tag} closing the instance: {error.Message}"); }
                finally
                {
                    canvas?.Cleanup();
                    if (scene.IsValid()) EditorSceneManager.ClosePreviewScene(scene);
                    workflow = null;
                    ctx = null;
                    canvas = null;
                }
            }
        }
    }
}
