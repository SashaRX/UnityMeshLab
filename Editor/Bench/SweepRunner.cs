// SweepRunner.cs — the parameter sweep as a library: the matrix resolved against the
// context's current values, validated and counted, enumerated into labelled cells,
// and run cell by cell through whatever pipeline the host provides, with the
// context snapshotted and restored, per-cell artefacts routed into one sweep
// directory, an incremental aggregate after every cell, and the provenance
// manifest and archive at the end. The transfer tab used to carry all of this;
// any tool with an end-to-end pipeline can host a sweep now.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;

namespace SashaRX.MeshLab
{
    /// <summary>
    /// What a sweep needs from the tool that hosts it: the context whose settings the
    /// cells vary, the symmetry-split mode the tool keeps outside the context, a way to
    /// put the working meshes back between cells, and the pipeline itself. The host is
    /// also what <see cref="BenchmarkRunner"/> drives per case.
    /// </summary>
    internal interface ISweepHost
    {
        UvToolContext Context { get; }
        SymmetrySplitShells.ThresholdMode SymmetrySplitMode { get; set; }
        /// <summary>Restores the FBX meshes on every renderer and drops the working copies.</summary>
        void ResetWorkingCopies();
        /// <summary>
        /// Starts the whole pipeline once, recording under <paramref name="runLabel"/>; the task ends with whether it
        /// completed. Its heavy parts run on workers and its continuations between the editor's frames.
        /// </summary>
        Task<bool> RunPipelineAsync(string runLabel);
    }

    internal static class SweepRunner
    {
        internal const int MaxValuesPerDimension = 16;
        internal const int MaxCells = 256;

        /// <summary>One cell of the matrix: the settings one pipeline run gets.</summary>
        internal readonly struct Cell
        {
            public readonly int atlasRes, shellPad, borderPad, arapIterations, oversample;
            public readonly float stretchThreshold;
            public readonly SymmetrySplitShells.ThresholdMode symMode;

            public Cell(int atlasRes, int shellPad, int borderPad, int arapIterations, float stretchThreshold, int oversample, SymmetrySplitShells.ThresholdMode symMode)
            {
                this.atlasRes = atlasRes; this.shellPad = shellPad; this.borderPad = borderPad;
                this.arapIterations = arapIterations; this.stretchThreshold = stretchThreshold;
                // A suite entry of 0 or less cannot run; the clamped value is what executes
                // and what the label and the config record, so they never disagree.
                this.oversample = oversample > 0 ? oversample : 1;
                this.symMode = symMode;
            }

            /// <summary>
            /// `sweep_res{R}_pad{S}_bdr{B}_arap{N}_stretch{T}_os{O}_sym{M}` — the stretch is
            /// written `1p50` (a '.' would be sanitized to '_' and break the recovery regex).
            /// </summary>
            public string Label
            {
                get
                {
                    int hundredths = Mathf.RoundToInt(stretchThreshold * 100f);
                    string stretchTag = $"{hundredths / 100}p{(hundredths % 100):D2}";
                    string symTag = symMode == SymmetrySplitShells.ThresholdMode.LegacyFixed ? "legacy" : "adaptive";
                    return $"sweep_res{atlasRes}_pad{shellPad}_bdr{borderPad}_arap{arapIterations}_stretch{stretchTag}_os{oversample}_sym{symTag}";
                }
            }

            public BenchmarkSweep.CellConfig Config => new BenchmarkSweep.CellConfig
            {
                atlasRes = atlasRes, shellPad = shellPad, borderPad = borderPad,
                arapEnabled = arapIterations > 0, arapIterations = arapIterations,
                stretchThreshold = stretchThreshold, internalOversample = oversample, symSplitMode = symMode,
            };

            public override string ToString()
                => $"res={atlasRes}, shellPad={shellPad}, borderPad={borderPad}, arap={arapIterations}, stretch={stretchThreshold:F2}, oversample={oversample}, symMode={symMode}";
        }

        /// <summary>The matrix's axes with the context's current value standing in for every axis the matrix leaves empty.</summary>
        internal sealed class Axes
        {
            public int[] resolutions, shellPaddings, borderPaddings, arapIterations, oversamples;
            public float[] stretchThresholds;
            public SymmetrySplitShells.ThresholdMode[] symModes;

            public long Count => (long)resolutions.Length * shellPaddings.Length * borderPaddings.Length
                               * arapIterations.Length * stretchThresholds.Length * oversamples.Length * symModes.Length;

            /// <summary>Every cell, resolution outermost, symmetry mode innermost.</summary>
            public IEnumerable<Cell> Cells()
            {
                foreach (int r in resolutions)
                    foreach (int s in shellPaddings)
                        foreach (int b in borderPaddings)
                            foreach (int a in arapIterations)
                                foreach (float t in stretchThresholds)
                                    foreach (int o in oversamples)
                                        foreach (var m in symModes)
                                            yield return new Cell(r, s, b, a, t, o, m);
            }
        }

        internal static Axes Resolve(TestSuiteAsset.SweepMatrix sm, UvToolContext ctx, SymmetrySplitShells.ThresholdMode currentSymMode)
        {
            return new Axes
            {
                resolutions = sm.atlasResolutions?.Length > 0 ? sm.atlasResolutions : new[] { ctx.AtlasResolution },
                shellPaddings = sm.shellPaddingPxVariants?.Length > 0 ? sm.shellPaddingPxVariants : new[] { ctx.ShellPaddingPx },
                borderPaddings = sm.borderPaddingPxVariants?.Length > 0 ? sm.borderPaddingPxVariants : new[] { ctx.BorderPaddingPx },
                arapIterations = sm.arapIterationsVariants?.Length > 0 ? sm.arapIterationsVariants : new[] { ctx.ReparameterizeStretchedShells ? ctx.ArapIterations : 0 },
                stretchThresholds = sm.stretchThresholdVariants?.Length > 0 ? sm.stretchThresholdVariants : new[] { ctx.StretchThreshold },
                oversamples = sm.internalOversampleVariants?.Length > 0 ? sm.internalOversampleVariants : new[] { ctx.InternalOversample },
                symModes = sm.symSplitThresholdModeVariants?.Length > 0 ? sm.symSplitThresholdModeVariants : new[] { currentSymMode },
            };
        }

        /// <summary>
        /// Checks every axis against its allowed range and size and the whole matrix
        /// against <see cref="MaxCells"/>; <paramref name="cellCount"/> is what "Run Sweep (N)" shows.
        /// </summary>
        internal static bool TryValidate(TestSuiteAsset.SweepMatrix sm, UvToolContext ctx, SymmetrySplitShells.ThresholdMode currentSymMode, out int cellCount, out string error)
        {
            cellCount = 0;
            error = null;
            if (sm == null || ctx == null) { error = "Sweep configuration is missing."; return false; }
            var axes = Resolve(sm, ctx, currentSymMode);
            if (!ValidateDimension(axes.resolutions, 64, 4096, "atlas resolution", out error) ||
                !ValidateDimension(axes.shellPaddings, 0, 64, "shell padding", out error) ||
                !ValidateDimension(axes.borderPaddings, 0, 64, "border padding", out error) ||
                !ValidateDimension(axes.arapIterations, 0, 200, "ARAP iterations", out error) ||
                !ValidateDimension(axes.stretchThresholds, 1f, 3f, "stretch threshold", out error) ||
                !ValidateDimension(axes.oversamples, 1, 16, "internal oversample", out error))
                return false;
            if (axes.symModes.Length > MaxValuesPerDimension)
            {
                error = $"symmetry-split threshold mode has {axes.symModes.Length} values; the maximum is {MaxValuesPerDimension}.";
                return false;
            }
            long total = axes.Count;
            if (total > MaxCells) { error = $"Sweep has {total} cells; the maximum is {MaxCells}."; return false; }
            cellCount = (int)total;
            return true;
        }

        static bool ValidateDimension(int[] values, int min, int max, string label, out string error)
        {
            error = null;
            if (values.Length > MaxValuesPerDimension) { error = $"{label} has {values.Length} values; the maximum is {MaxValuesPerDimension}."; return false; }
            foreach (int v in values)
                if (v < min || v > max) { error = $"Invalid {label} {v}; allowed range is {min}..{max}."; return false; }
            return true;
        }

        static bool ValidateDimension(float[] values, float min, float max, string label, out string error)
        {
            error = null;
            if (values.Length > MaxValuesPerDimension) { error = $"{label} has {values.Length} values; the maximum is {MaxValuesPerDimension}."; return false; }
            foreach (float v in values)
                if (float.IsNaN(v) || float.IsInfinity(v) || v < min || v > max) { error = $"Invalid {label} {v}; allowed range is {min}..{max}."; return false; }
            return true;
        }

        // ── directories ──

        /// <summary>`<project>/BenchmarkReports`.</summary>
        internal static string ReportsRoot()
        {
            string projectRoot = Directory.GetParent(Application.dataPath)?.FullName ?? Application.dataPath;
            return Path.Combine(projectRoot, "BenchmarkReports");
        }

        /// <summary>A UTC stamp with milliseconds, so two runs started in the same second get distinct directories.</summary>
        internal static string Stamp() => DateTime.UtcNow.ToString("yyyy-MM-dd_HH-mm-ss-fff", CultureInfo.InvariantCulture);

        /// <summary>Letters, digits, '-' and '_' kept, everything else '_'; <paramref name="empty"/> for an empty name.</summary>
        internal static string SanitizeForPath(string s, string empty = "case")
        {
            if (string.IsNullOrEmpty(s)) return empty;
            var sb = new System.Text.StringBuilder(s.Length);
            foreach (char c in s) sb.Append(char.IsLetterOrDigit(c) || c == '-' || c == '_' ? c : '_');
            return sb.ToString();
        }

        // ── the run ──

        /// <summary>
        /// The pipeline run a sweep is waiting for, so that what holds the cell (a benchmark's spawn) goes only after it;
        /// and which package runs them, asked once for all the sweeps of a benchmark.
        /// </summary>
        internal sealed class InFlight
        {
            public Task run;
            Task<BenchmarkSweep.Provenance> provenance;
            public bool Running => run != null && !run.IsCompleted;
            /// <summary>Main thread.</summary>
            public Task<BenchmarkSweep.Provenance> Provenance => provenance ??= BenchmarkSweep.ProvenanceAsync();
        }

        /// <summary>
        /// The sweep of <paramref name="sm"/> on <paramref name="host"/> as a job, not started (<see cref="Cells"/>): the
        /// editor draws between the pipeline's steps and Cancel stops it once the cell in flight has. Null when the
        /// matrix is invalid (said in a dialog) or another job runs. It writes into <paramref name="folder"/>
        /// (<see cref="NewFolder"/>; null: one of its own) and hands <paramref name="over"/> the cells that gave a result.
        /// </summary>
        internal static UiJob Job(ISweepHost host, TestSuiteAsset.SweepMatrix sm, string folder = null, Action<int> over = null)
        {
            var ctx = host?.Context;
            if (ctx == null || ctx.LodGroup == null || sm == null) return null;
            if (!TryValidate(sm, ctx, host.SymmetrySplitMode, out int total, out string validationError))
            {
                UvtLog.Error(UvtLog.Category.Benchmark, $"[Sweep] {validationError}");
                UiDialogs.Ask("Invalid sweep", validationError, "OK");
                return null;
            }
            string busy = UiJob.BusyReason;
            if (busy != null)
            {
                UvtLog.Warn(UvtLog.Category.Benchmark, $"[Sweep] Not started: {busy}");
                return null;
            }
            return new UiJob($"Pipeline Sweep ({total} cells)")
                .InSlices("Running the cells", () => Cells(host, sm, folder, new InFlight(), over));
        }

        /// <summary>The folder of a sweep started now, not made yet: `BenchmarkReports/sweep_&lt;stamp&gt;`.</summary>
        internal static string NewFolder() => Path.Combine(ReportsRoot(), $"sweep_{Stamp()}");

        /// <summary>
        /// The sweep as the steps of a job's sliced stage: the pipeline once per cell of <paramref name="sm"/> on
        /// <paramref name="host"/>, each run awaited a frame at a time. Each cell writes its own CSV/JSON under the
        /// sweep directory (<paramref name="sweepDirOverride"/>, else a new `BenchmarkReports/sweep_&lt;stamp&gt;/`);
        /// the aggregate (summary.csv, winner.json, index.html) is rewritten after every cell so a crash leaves usable
        /// reports, and the manifest and archive are written at the end on a worker, waited for unless the sweep was
        /// stopped. The context's settings and the host's symmetry mode are restored whatever happens; stopped while a pipeline runs, it is asked to stop and the
        /// restore waits for it (<paramref name="inFlight"/> holds the run). <paramref name="over"/> gets the cells that gave a result.
        /// </summary>
        internal static IEnumerator<float> Cells(ISweepHost host, TestSuiteAsset.SweepMatrix sm, string sweepDirOverride,
            InFlight inFlight, Action<int> over)
        {
            var ctx = host?.Context;
            if (ctx == null || ctx.LodGroup == null || sm == null) yield break;
            if (!TryValidate(sm, ctx, host.SymmetrySplitMode, out int total, out string validationError))
            {
                UvtLog.Error(UvtLog.Category.Benchmark, $"[Sweep] {validationError}");
                yield break;
            }
            var axes = Resolve(sm, ctx, host.SymmetrySplitMode);

            // Every setting of the pipeline as it stands: the same in each cell but for the matrix's axes, and put back
            // unconditionally below.
            var settings = UvTransferPipelineSettings.Of(ctx);
            var origSymMode = host.SymmetrySplitMode;
            bool shareLod0 = ctx.LodsShareLod0Lightmap;
            int sourceLod = ctx.SourceLodIndex;
            void PutSettings()
            {
                settings.ApplyTo(ctx);
                ctx.LodsShareLod0Lightmap = shareLod0;
                ctx.SourceLodIndex = sourceLod;
            }
            void Hold(in Cell cell)
            {
                PutSettings();
                Apply(ctx, host, cell);
                // The sweep iterates explicit resolutions; AutoFromTexelDensity would overwrite
                // ctx.AtlasResolution every cell and collapse that axis.
                ctx.RepackResolutionMode = ResolutionMode.Manual;
            }
            // A capture asked for the user's next run is not taken by the sweep's.
            bool captureNext = ctx.CaptureNextTransfer;
            ctx.CaptureNextTransfer = false;
            // Lent already in a benchmark, whose cases follow one another on the same settings.
            bool lent = ctx.SettingsLent;
            ctx.SettingsLent = true;

            var writtenCsvPaths = new List<string>(total);
            var cellConfigs = new List<BenchmarkSweep.CellConfig>(total);
            var read = new Dictionary<string, BenchmarkSweep.RunSummary>(total);

            string sweepDir = !string.IsNullOrEmpty(sweepDirOverride) ? sweepDirOverride : NewFolder();
            try { Directory.CreateDirectory(sweepDir); }
            catch (Exception ex)
            {
                UvtLog.Warn(UvtLog.Category.Benchmark, $"[Sweep] Could not pre-create sweep dir '{sweepDir}': {ex.Message}");
                sweepDir = null;
            }

            // Every per-cell recorder session writes into the sweep directory, next to
            // the aggregate; restored in the same finally as everything else.
            string prevRecorderOverride = BenchmarkRecorder.OutputDirectoryOverride;
            if (!string.IsNullOrEmpty(sweepDir)) BenchmarkRecorder.OutputDirectoryOverride = sweepDir;

            var provenance = inFlight.Provenance;
            Task archive = null;
            int done = 0;
            bool cancelled = false, finished = false;
            try
            {
                foreach (var cell in axes.Cells())
                {
                    if (UvProgress.CancelRequested) { cancelled = true; break; }
                    UvtLog.Verbose(UvtLog.Category.Benchmark, $"[Sweep] cell {done + 1}/{total} {cell}: GC heap {GC.GetTotalMemory(false) / (1024 * 1024)} MB");

                    Hold(cell);
                    if (sm.resetBetweenRuns) host.ResetWorkingCopies();

                    string csvBefore = BenchmarkRecorder.LastWrittenCsvPath;
                    Task<bool> run = null;
                    try { run = host.RunPipelineAsync(cell.Label); }
                    catch (Exception ex) { UvtLog.Error(UvtLog.Category.Benchmark, $"[Sweep] Cell {done + 1}/{total} threw: {ex.Message}"); }
                    inFlight.run = run;
                    float share = (float)done / Mathf.Max(1, total);
                    // The job stays until the pipeline is over (its reload lock, its busy state): a Cancel meanwhile is
                    // passed on to the pipeline, which stops at its next look, and takes the job once it has.
                    using (UiJob.HoldCancel())
                    {
                        while (run != null && !run.IsCompleted)
                        {
                            UiJob.PassCancelOn();
                            // The pipeline's continuations run between the editor's frames: this frame's slice ends here.
                            UiJob.RestOfFrame();
                            // The sweep goes on behind other tabs, which share the context, and the pipeline reads the
                            // settings stage by stage.
                            Hold(cell);
                            yield return share;
                        }
                    }
                    inFlight.run = null;
                    if (run != null && run.IsFaulted)
                        UvtLog.Error(UvtLog.Category.Benchmark, $"[Sweep] Cell {done + 1}/{total} threw: {run.Exception.GetBaseException().Message}");
                    // The CSV the recorder just wrote; null when the pipeline aborted first.
                    string csvAfter = BenchmarkRecorder.LastWrittenCsvPath;
                    writtenCsvPaths.Add(csvAfter != null && csvAfter != csvBefore ? csvAfter : null);
                    cellConfigs.Add(cell.Config);
                    done++;

                    if (!string.IsNullOrEmpty(sweepDir))
                    {
                        try { BenchmarkSweep.WriteAggregateReport(writtenCsvPaths, cellConfigs, sweepDir, read); }
                        catch (Exception ex) { UvtLog.Warn(UvtLog.Category.Benchmark, $"[Sweep] Incremental aggregate failed: {ex.Message}"); }
                    }

                    // Release the pipeline's temporary meshes so the native atlas allocator
                    // and the managed heap do not balloon across dozens of cells.
                    try { GC.Collect(); Resources.UnloadUnusedAssets(); }
                    catch (Exception ex) { UvtLog.Verbose(UvtLog.Category.Benchmark, $"[Sweep] Between-cell cleanup hiccup: {ex.Message}"); }
                    yield return (float)done / Mathf.Max(1, total);
                }
                finished = true;
            }
            finally
            {
                void Restore()
                {
                    BenchmarkRecorder.OutputDirectoryOverride = prevRecorderOverride;
                    PutSettings();
                    ctx.CaptureNextTransfer = captureNext;
                    ctx.SettingsLent = lent;
                    host.SymmetrySplitMode = origSymMode;
                    SymmetrySplitShells.CurrentThresholdMode = origSymMode;
                    bool stopped = cancelled || !finished;
                    UvtLog.Info(UvtLog.Category.Benchmark, $"Sweep complete: {done}/{total} cells{(stopped ? " (cancelled)" : "")}");

                    if (writtenCsvPaths.Count >= 1)
                    {
                        try { BenchmarkSweep.WriteAggregateReport(writtenCsvPaths, cellConfigs, sweepDir, read); }
                        catch (Exception ex) { UvtLog.Error(UvtLog.Category.Benchmark, $"[Sweep] Aggregate report failed: {ex.Message}"); }
                    }
                    if (!string.IsNullOrEmpty(sweepDir) && Directory.Exists(sweepDir))
                        archive = WriteManifestAndArchive(sweepDir, sm, provenance, ctx.LodGroup != null ? ctx.LodGroup.name : "standalone", writtenCsvPaths.Count);
                    over?.Invoke(writtenCsvPaths.Count(path => path != null));
                }
                if (inFlight.Running)
                {
                    // Stopped while a cell's pipeline runs (a failure: a Cancel waits for the pipeline): it is asked to
                    // stop, and the settings come back once it has.
                    UvProgress.RequestCancel();
                    inFlight.run.ContinueWith(_ => Restore(), TaskScheduler.FromCurrentSynchronizationContext());
                }
                else Restore();
            }
            // Reached by a sweep that came to its end; one that was stopped leaves its archive to end on its own.
            while (archive != null && !archive.IsCompleted)
            {
                UiJob.RestOfFrame();
                yield return 1f;
            }
        }

        static void Apply(UvToolContext ctx, ISweepHost host, in Cell cell)
        {
            ctx.AtlasResolution = cell.atlasRes;
            ctx.ShellPaddingPx = cell.shellPad;
            ctx.BorderPaddingPx = cell.borderPad;
            ctx.ReparameterizeStretchedShells = cell.arapIterations > 0;
            if (cell.arapIterations > 0) ctx.ArapIterations = cell.arapIterations;
            ctx.StretchThreshold = cell.stretchThreshold;
            ctx.InternalOversample = cell.oversample;
            host.SymmetrySplitMode = cell.symMode;
            SymmetrySplitShells.CurrentThresholdMode = cell.symMode;
        }

        // Provenance manifest + archive on a worker, scripts reloading only once they are written; losing either is
        // logged, never thrown.
        static Task WriteManifestAndArchive(string sweepDir, TestSuiteAsset.SweepMatrix sm, Task<BenchmarkSweep.Provenance> provenance, string label, int cellCount)
        {
            string stamp = Path.GetFileName(sweepDir);
            if (stamp != null && stamp.StartsWith("sweep_", StringComparison.Ordinal)) stamp = stamp.Substring("sweep_".Length);
            var manifest = new BenchmarkSweep.SweepManifest
            {
                sweepStamp = stamp ?? "", sweepLabel = label,
                unityVersion = Application.unityVersion, platform = Application.platform.ToString(),
                hostUser = Environment.UserName, hostMachine = Environment.MachineName, hostOs = Environment.OSVersion.VersionString,
                processor = SystemInfo.processorType,
                cellCount = cellCount, caseCount = 1, matrix = sm,
            };
            EditorApplication.LockReloadAssemblies();
            var work = Task.Run(() => WriteManifestAndArchive(sweepDir, manifest, provenance));
            _ = UnlockReloadsAfter(work);
            return work;
        }

        static async Task WriteManifestAndArchive(string sweepDir, BenchmarkSweep.SweepManifest manifest, Task<BenchmarkSweep.Provenance> provenance)
        {
            try
            {
                manifest.package = await provenance.ConfigureAwait(false);
                BenchmarkSweep.WriteManifest(sweepDir, manifest);
                BenchmarkSweep.ArchiveSweep(sweepDir);
            }
            catch (Exception ex)
            {
                UvtLog.Warn(UvtLog.Category.Benchmark, $"[Sweep] manifest/archive step failed: {ex.Message}");
            }
        }

        // Comes back to the main thread once the archive is written.
        static async Task UnlockReloadsAfter(Task archive)
        {
            await archive;
            EditorApplication.UnlockReloadAssemblies();
        }
    }
}
