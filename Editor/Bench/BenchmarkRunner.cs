// BenchmarkRunner.cs — the multi-model benchmark as a library: every case of a
// TestSuiteAsset spawned from its FBX, its LODGroup bound on the host, every enabled
// technique run into one per-case directory (legacy/ for the parameter sweep, hier/
// for the hierarchical probe, repack dry-run and Stage D sweep), the spawn destroyed
// and the operator's own LODGroup restored whatever happens.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;

namespace SashaRX.MeshLab
{
    /// <summary>A sweep host that can also be pointed at another LODGroup for the duration of a case.</summary>
    internal interface IBenchmarkHost : ISweepHost
    {
        /// <summary>Binds the host (context and tab) to <paramref name="lodGroup"/>; null unbinds.</summary>
        void Bind(LODGroup lodGroup);
    }

    internal static class BenchmarkRunner
    {
        /// <summary>
        /// Every case of <paramref name="suite"/> with every technique in `suite.techniques` as a job, not started
        /// (<see cref="Cases"/>). Artefacts land under
        /// `BenchmarkReports/bench_&lt;stamp&gt;/&lt;idx&gt;_&lt;label&gt;/{legacy,hier}/`. Null when there is nothing
        /// to run or another job runs. It writes into <paramref name="folder"/> (<see cref="NewFolder"/>; null: one of
        /// its own) and hands <paramref name="over"/> the cases that produced anything.
        /// </summary>
        internal static UiJob Job(IBenchmarkHost host, TestSuiteAsset suite, string folder = null, Action<int> over = null)
        {
            if (!Runnable(host, suite, out _)) return null;
            string busy = UiJob.BusyReason;
            if (busy != null)
            {
                UvtLog.Warn(UvtLog.Category.Benchmark, $"[Bench] Not started: {busy}");
                return null;
            }
            return new UiJob($"Benchmark ({suite.cases.Count} models)")
                .InSlices("Running the cases", () => Cases(host, suite, over, folder));
        }

        /// <summary>The folder of a benchmark started now, not made yet: `BenchmarkReports/bench_&lt;stamp&gt;`.</summary>
        internal static string NewFolder() => Path.Combine(SweepRunner.ReportsRoot(), $"bench_{SweepRunner.Stamp()}");

        static bool Runnable(IBenchmarkHost host, TestSuiteAsset suite, out TestSuiteAsset.BenchTechniques tech)
        {
            tech = null;
            if (host?.Context == null || suite == null || suite.sweep == null) return false;
            if (suite.cases == null || suite.cases.Count == 0)
            {
                UvtLog.Warn(UvtLog.Category.Benchmark, "[Bench] Suite has no cases — nothing to do.");
                return false;
            }
            tech = suite.techniques ?? new TestSuiteAsset.BenchTechniques();
            if (!tech.legacyXatlasSweep && !tech.hierarchicalProbe && !tech.hierarchicalRepack && !tech.stageDSweep)
            {
                UvtLog.Warn(UvtLog.Category.Benchmark, "[Bench] All techniques disabled in suite.techniques — nothing to do.");
                return false;
            }
            return true;
        }

        /// <summary>
        /// The benchmark as the steps of a job's sliced stage: a case a step for its spawn and each technique, a
        /// sweep's pipeline runs awaited a frame at a time. Stopped while a pipeline runs, the spawn goes and the
        /// operator's LODGroup comes back once that run has stopped. <paramref name="over"/> gets the cases that produced anything.
        /// </summary>
        internal static IEnumerator<float> Cases(IBenchmarkHost host, TestSuiteAsset suite, Action<int> over, string folder = null)
        {
            if (!Runnable(host, suite, out var tech)) yield break;
            var ctx = host.Context;

            // The operator's LODGroup comes back at the end. Working copies on it are put
            // back first (AGENTS.md LODGroup-lifecycle invariant): a Refresh with repacked
            // meshes still assigned would adopt them as the baseline.
            var origLodGroup = ctx.LodGroup;
            if (origLodGroup != null) host.ResetWorkingCopies();

            string benchRunDir = string.IsNullOrEmpty(folder) ? NewFolder() : folder;
            int caseCount = suite.cases.Count;
            int doneCases = 0;
            bool cancelled = false, finished = false;
            var inFlight = new SweepRunner.InFlight();
            try
            {
                Directory.CreateDirectory(benchRunDir);
                for (int ci = 0; ci < caseCount; ci++)
                {
                    if (UvProgress.CancelRequested) { cancelled = true; break; }
                    var tc = suite.cases[ci];
                    if (tc == null || tc.fbxAsset == null) { UvtLog.Warn(UvtLog.Category.Benchmark, $"[Bench] Case {ci}: null FBX, skipping."); continue; }
                    string fbxPath = AssetDatabase.GetAssetPath(tc.fbxAsset);
                    if (string.IsNullOrEmpty(fbxPath)) { UvtLog.Warn(UvtLog.Category.Benchmark, $"[Bench] Case {ci} '{tc.label}': asset has no project path, skipping."); continue; }
                    var prefabRoot = AssetDatabase.LoadAssetAtPath<GameObject>(fbxPath);
                    if (prefabRoot == null) { UvtLog.Warn(UvtLog.Category.Benchmark, $"[Bench] Case {ci} '{tc.label}': '{fbxPath}' is not a GameObject prefab, skipping."); continue; }

                    float share = (float)ci / caseCount;
                    UvtLog.Verbose(UvtLog.Category.Benchmark, $"[Bench] case {ci + 1}/{caseCount}: {tc.label} ({Path.GetFileName(fbxPath)})");
                    yield return share;

                    GameObject spawned = null;
                    try
                    {
                        IEnumerator<float> techniques = null;
                        LODGroup lg = null;
                        string caseDir = null;
                        try
                        {
                            spawned = (GameObject)PrefabUtility.InstantiatePrefab(prefabRoot);
                            if (spawned == null) { UvtLog.Error(UvtLog.Category.Benchmark, $"[Bench] Case {ci} '{tc.label}': InstantiatePrefab returned null, skipping."); continue; }
                            spawned.name = $"[Bench] {tc.label}";
                            // A transient spawn must not dirty the scene or survive a save.
                            spawned.hideFlags = HideFlags.DontSave;

                            lg = FindLodGroup(spawned, tc.lodGroupPath);
                            if (lg == null) { UvtLog.Warn(UvtLog.Category.Benchmark, $"[Bench] Case {ci} '{tc.label}': no LODGroup found under '{fbxPath}', skipping."); continue; }
                            host.Bind(lg);

                            // Case index prefix keeps two labels that sanitize alike apart.
                            string safeLabel = SweepRunner.SanitizeForPath(string.IsNullOrEmpty(tc.label) ? lg.name : tc.label);
                            caseDir = Path.Combine(benchRunDir, $"{ci:D2}_{safeLabel}");
                            Directory.CreateDirectory(caseDir);
                        }
                        catch (Exception ex)
                        {
                            UvtLog.Error(UvtLog.Category.Benchmark, $"[Bench] Case {ci} '{tc.label}' threw: {ex.Message}");
                            continue;
                        }
                        bool didAnything = false;
                        using (techniques = RunTechniques(host, lg, tech, suite.sweep, caseDir, ci, tc.label, inFlight, any => didAnything = any))
                        {
                            while (true)
                            {
                                bool more;
                                try { more = techniques.MoveNext(); }
                                catch (Exception ex)
                                {
                                    UvtLog.Error(UvtLog.Category.Benchmark, $"[Bench] Case {ci} '{tc.label}' threw: {ex.Message}");
                                    break;
                                }
                                if (!more) break;
                                yield return share + techniques.Current / caseCount;
                            }
                        }
                        if (didAnything) doneCases++;
                    }
                    finally
                    {
                        if (spawned != null)
                        {
                            var spawn = spawned;
                            void Release()
                            {
                                // Put the working copies back and unbind BEFORE the spawn goes, or
                                // the last cell's temporary meshes leak (they are clones, not
                                // children of the spawn). IsChildOf covers a LODGroup on a
                                // descendant and on the root itself.
                                if (ctx.LodGroup != null && spawn != null && ctx.LodGroup.transform.IsChildOf(spawn.transform))
                                {
                                    host.ResetWorkingCopies();
                                    host.Bind(null);
                                }
                                if (spawn != null) UnityEngine.Object.DestroyImmediate(spawn);
                            }
                            if (inFlight.Running) inFlight.run.ContinueWith(_ => Release(), TaskScheduler.FromCurrentSynchronizationContext());
                            else Release();
                        }
                    }
                    if (UvProgress.CancelRequested) { cancelled = true; break; }
                }
                finished = true;
            }
            finally
            {
                void Restore()
                {
                    host.Bind(origLodGroup);
                    string techList = string.Join("+", new[]
                    {
                        tech.legacyXatlasSweep ? "legacy" : null, tech.hierarchicalProbe ? "probe" : null,
                        tech.hierarchicalRepack ? "repack" : null, tech.stageDSweep ? "stageDsweep" : null,
                    }.Where(s => s != null));
                    UvtLog.Info(UvtLog.Category.Benchmark,
                        $"[Bench] complete: {doneCases}/{caseCount} cases [{techList}]" + (cancelled || !finished ? " (cancelled)" : "") +
                        $". Per-case dirs: {benchRunDir}/<idx>_<label>/{{hier,legacy}}/");
                    over?.Invoke(doneCases);
                }
                if (inFlight.Running) inFlight.run.ContinueWith(_ => Restore(), TaskScheduler.FromCurrentSynchronizationContext());
                else Restore();
            }
        }

        /// <summary>The LODGroup at <paramref name="path"/> under the spawn, else the first one found.</summary>
        internal static LODGroup FindLodGroup(GameObject spawned, string path)
        {
            LODGroup lg = null;
            if (!string.IsNullOrEmpty(path))
            {
                var t = spawned.transform.Find(path);
                if (t != null) lg = t.GetComponent<LODGroup>();
            }
            return lg ?? spawned.GetComponentInChildren<LODGroup>(true);
        }

        // One case, every enabled technique into its own subfolder, a step each (the sweep's cells awaited a frame at
        // a time); ran gets whether any ran.
        static IEnumerator<float> RunTechniques(IBenchmarkHost host, LODGroup lg, TestSuiteAsset.BenchTechniques tech, TestSuiteAsset.SweepMatrix sweep,
            string caseDir, int ci, string label, SweepRunner.InFlight inFlight, Action<bool> ran)
        {
            bool didAnything = false;
            string hierDir = Path.Combine(caseDir, "hier");
            string legacyDir = Path.Combine(caseDir, "legacy");

            if (tech.legacyXatlasSweep)
            {
                int gave = 0;
                Directory.CreateDirectory(legacyDir);
                string prevOverride = BenchmarkRecorder.OutputDirectoryOverride;
                BenchmarkRecorder.OutputDirectoryOverride = legacyDir;
                try
                {
                    using var cells = SweepRunner.Cells(host, sweep, legacyDir, inFlight, completed => gave = completed);
                    while (cells.MoveNext()) yield return cells.Current * .7f;
                }
                finally
                {
                    // The sweep puts its own override back once a run it was stopped in has ended: this one after it.
                    if (inFlight.Running) inFlight.run.ContinueWith(_ => BenchmarkRecorder.OutputDirectoryOverride = prevOverride,
                        TaskScheduler.FromCurrentSynchronizationContext());
                    else BenchmarkRecorder.OutputDirectoryOverride = prevOverride;
                }
                // Told now: a Cancel during the techniques after it keeps what the sweep gave.
                if (gave > 0)
                {
                    didAnything = true;
                    ran(true);
                }
            }
            if (tech.hierarchicalProbe)
            {
                yield return .7f;
                using var probe = HierarchicalDiag.Probing(lg, hierDir, _ => didAnything = true);
                while (true)
                {
                    bool more;
                    try { more = probe.MoveNext(); }
                    catch (Exception ex)
                    {
                        UvtLog.Error(UvtLog.Category.Benchmark, $"[Bench] Case {ci} '{label}' probe threw: {ex.Message}");
                        break;
                    }
                    if (!more) break;
                    yield return .7f + .1f * probe.Current;
                }
            }
            if (tech.hierarchicalRepack)
            {
                yield return .8f;
                Task<HierarchicalRepack.Result> build = null;
                try
                {
                    Directory.CreateDirectory(hierDir);
                    build = HierarchicalRepack.BuildAndWriteForCaseAsync(lg, HierarchicalRepack.Options.Default, hierDir);
                }
                catch (Exception ex) { UvtLog.Error(UvtLog.Category.Benchmark, $"[Bench] Case {ci} '{label}' repack threw: {ex.Message}"); }
                if (build != null)
                {
                    using (var wait = Awaiting(build, .8f, inFlight))
                        while (wait.MoveNext()) yield return wait.Current;
                    if (build.IsFaulted)
                        UvtLog.Error(UvtLog.Category.Benchmark, $"[Bench] Case {ci} '{label}' repack threw: {build.Exception.GetBaseException().Message}");
                    else if (!build.IsCanceled)
                    {
                        // Complete here: read without a wait.
                        var result = build.Result;
                        if (!string.IsNullOrEmpty(result.error)) UvtLog.Warn(UvtLog.Category.Benchmark, $"[Bench] Case {ci} '{label}' repack: {result.error}");
                        else didAnything = true;
                    }
                }
            }
            if (tech.stageDSweep && !UvProgress.CancelRequested)
            {
                yield return .9f;
                Task<HierarchicalRepack.Result> sweepD = null;
                try
                {
                    Directory.CreateDirectory(hierDir);
                    sweepD = HierarchicalRepack.BuildStageDSweepAsync(lg, HierarchicalRepack.Options.Default,
                        tech.cascadeMatchFracVariants, tech.cascadeMinHitsVariants, hierDir, tech.stageDSweepEmitPngs);
                }
                catch (Exception ex) { UvtLog.Error(UvtLog.Category.Benchmark, $"[Bench] Case {ci} '{label}' Stage D sweep threw: {ex.Message}"); }
                if (sweepD != null)
                {
                    using (var wait = Awaiting(sweepD, .9f, inFlight))
                        while (wait.MoveNext()) yield return wait.Current;
                    if (sweepD.IsFaulted)
                        UvtLog.Error(UvtLog.Category.Benchmark, $"[Bench] Case {ci} '{label}' Stage D sweep threw: {sweepD.Exception.GetBaseException().Message}");
                    else if (!sweepD.IsCanceled) didAnything = true;
                }
            }
            ran(didAnything);
        }

        // A hierarchical build awaited a frame at a time, the job kept until it is over: a Cancel meanwhile is passed on
        // to the build (it watches UvProgress.CancelRequested) and takes the job once the build has stopped.
        static IEnumerator<float> Awaiting(Task task, float progress, SweepRunner.InFlight inFlight)
        {
            inFlight.run = task;
            using (UiJob.HoldCancel())
            {
                while (!task.IsCompleted)
                {
                    UiJob.PassCancelOn();
                    // The build's continuations run between the editor's frames: this frame's slice ends here.
                    UiJob.RestOfFrame();
                    yield return progress;
                }
            }
            inFlight.run = null;
        }

        /// <summary>
        /// Rebuilds summary.csv / winner.json / index.html of <paramref name="reportsDir"/>
        /// from the per-cell CSVs still on disk (after a mid-sweep crash). Returns the
        /// output directory, null when no cell CSV was found; throws on a failed rebuild. The runs of one folder make
        /// one report: <paramref name="from"/> names it and says whether others hold runs too.
        /// </summary>
        internal static string RebuildReport(string reportsDir, out string from) => BenchmarkSweep.RebuildFromExistingCsvs(reportsDir, out from);
    }
}
