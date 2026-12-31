// BenchmarkSweep.cs — Post-sweep aggregator for the UV2 transfer pipeline.
// Given a list of per-cell CSVs (produced by BenchmarkRecorder during a
// SweepRunner run) and the matching CellConfig snapshots,
// reads each CSV, scores the cell, and writes a summary.csv + winner.json
// into a sweep_<timestamp>/ subdirectory of BenchmarkReports/.
// See Documentation~/Dev/Transfer/BENCHMARK.md for the metric definitions.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading.Tasks;
using UnityEngine;
using UnityEditor;
// Disambiguate types both namespaces expose so the file compiles cleanly:
//   UnityEditor.PackageInfo (legacy Asset Store metadata) vs UnityEditor.PackageManager.PackageInfo (UPM)
//   UnityEngine.CompressionLevel (texture compression) vs System.IO.Compression.CompressionLevel (zip)
using PackageInfo = UnityEditor.PackageManager.PackageInfo;
using PackageSource = UnityEditor.PackageManager.PackageSource;
using CompressionLevel = System.IO.Compression.CompressionLevel;

namespace SashaRX.MeshLab
{
    /// <summary>
    /// Post-run aggregator: consumes per-cell CSVs written by
    /// <see cref="BenchmarkRecorder"/> during a sweep, picks a winner by a
    /// weighted score, and writes summary.csv + winner.json into a dedicated
    /// sweep_<timestamp>/ subdirectory.
    /// </summary>
    internal static class BenchmarkSweep
    {
        // Score weights — see Score() for the formula and rationale.
        const float kWeightUtilization = 100f;
        const float kPenaltySliver     = -50f;
        const float kPenaltyOverlap    = -10f;
        const float kPenaltyMs         = -0.001f;
        const float kPenaltyResolution = -10f;
        // Visual-defect weights. duplicate UV2 pairs are the silent killer —
        // two distinct instances baking onto the same atlas region. Weighted
        // as heavy as a sliver because the user-visible effect is comparable.
        // force3D overlaps are explicit bleeding (already warned via
        // shellsOverlapFixed). composite-broken and severe-mismatch are
        // matching-quality signals — lighter penalty.
        const float kPenaltyDupUv2     = -50f;
        const float kPenaltyForce3DOL  = -30f;
        const float kPenaltyCompBroken = -10f;
        const float kPenaltySevere     = -20f;

        /// <summary>
        /// Snapshot of the ctx fields that distinguish one sweep cell from
        /// another. Passed alongside each per-cell CSV into the aggregator so
        /// the summary rows can carry the full configuration (the CSV itself
        /// doesn't track every field in a stable column).
        /// </summary>
        internal struct CellConfig
        {
            public int   atlasRes;
            public int   shellPad;
            public int   borderPad;
            // Stretched-shell ARAP: enabled flag + iteration count + Sander L²
            // gate threshold. Replaces the old per-shell-aspect axis, which
            // applied a flawed affine transform that couldn't fix bad
            // parameterization (only redistributing vertices via ARAP can).
            public bool  arapEnabled;
            public int   arapIterations;
            public float stretchThreshold;
            // xatlas internal-oversample. internalRes = resolution × oversample.
            // 1 = native resolution, 4 = current default. See EXPERIMENTS.md
            // a218a2b — affects Stage B density amplification.
            public int   internalOversample;
            // SymSplit threshold mode (LegacyFixed vs Adaptive). Serialised
            // separately from arapEnabled because it gates a different
            // pre-pack stage.
            public SymmetrySplitShells.ThresholdMode symSplitMode;
        }

        internal struct RunSummary
        {
            public CellConfig config;
            public string csvPath;
            public string jsonPath;
            public int    totalSlivers;      // sum(inverted+stretched+zeroArea+oob) across target LODs
            public int    overlapShellPairs; // sum across target LODs
            public float  meanAtlasUtilization;
            public long   totalMs;            // sum(pipeline+repack+transfer+validate)
            public float  score;
            public bool   hadFailure;
            // Visual-defect counters, summed across target LODs.
            public int    uv2DuplicatePairs;
            public int    force3DOverlapCount;   // sum of shellsOverlapFixed
            public int    compositeBrokenCount;
            public int    severeMismatchCount;
        }

        /// <summary>
        /// Aggregate a list of per-cell CSVs (with their matching CellConfig
        /// snapshots) into a sweep_&lt;timestamp&gt;/summary.csv + winner.json under
        /// BenchmarkReports/. <paramref name="csvPaths"/> and
        /// <paramref name="configs"/> must be the same length and aligned by
        /// index. Entries with a null/missing CSV are recorded as failed cells.
        /// Accepts a pre-created
        /// <paramref name="sweepDir"/> so a long sweep can keep rewriting the
        /// same summary.csv / winner.json / index.html after every successful
        /// cell. When <paramref name="sweepDir"/> is null or empty, a new
        /// sweep_&lt;timestamp&gt;/ folder is created under BenchmarkReports/
        /// (legacy behavior). The minimum-2-cells gate is bypassed when an
        /// explicit sweepDir is provided so incremental writes work from the
        /// very first completed cell. <paramref name="read"/>, kept by the caller
        /// from one call to the next, holds the CSVs read so far: a finished cell's
        /// file does not change, so only the new one is read.
        /// </summary>
        internal static void WriteAggregateReport(List<string> csvPaths, List<CellConfig> configs, string sweepDir,
            Dictionary<string, RunSummary> read = null)
        {
            if (csvPaths == null || configs == null) return;
            int n = Math.Min(csvPaths.Count, configs.Count);
            bool explicitDir = !string.IsNullOrEmpty(sweepDir);
            if (n < 2 && !explicitDir)
            {
                UvtLog.Info(UvtLog.Category.Benchmark,
                    "[Sweep] Skipping aggregate report — fewer than 2 cells completed.");
                return;
            }
            if (n < 1) return;

            if (!explicitDir)
            {
                string sweepStamp = DateTime.UtcNow.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
                sweepDir = Path.Combine(SweepRunner.ReportsRoot(), $"sweep_{sweepStamp}");
            }
            Directory.CreateDirectory(sweepDir);
            // PNG thumbnails live in the short shared uv2_png/ directory
            // under sweepDir. This avoids long Windows paths, but matching
            // renderer/LOD names are replaced by later cells; until snapshots
            // are isolated per cell, the gallery must not be treated as
            // historical visual evidence for every CSV row.
            string reportsDir = sweepDir;

            var summaries = new List<RunSummary>(n);
            for (int i = 0; i < n; i++)
            {
                string csvPath = csvPaths[i];
                var summary = new RunSummary { config = configs[i] };

                if (string.IsNullOrEmpty(csvPath) || !File.Exists(csvPath))
                {
                    summary.hadFailure = true;
                }
                else if (read != null && read.TryGetValue(csvPath, out var known))
                {
                    summary = known;
                }
                else
                {
                    summary.csvPath  = csvPath;
                    summary.jsonPath = Path.ChangeExtension(csvPath, ".json");
                    try
                    {
                        summary = AggregateRun(csvPath, configs[i]);
                        if (read != null) read[csvPath] = summary;
                    }
                    catch (Exception ex)
                    {
                        UvtLog.Error(UvtLog.Category.Benchmark,
                            $"[Sweep] Failed to aggregate '{csvPath}': {ex.Message}");
                        summary.hadFailure = true;
                    }
                }

                summary.score = Score(summary);
                summaries.Add(summary);
            }

            // Pick the winner by score (failed runs land at -∞ and never win).
            // If every cell failed, there is no valid winner — `bestIdx` would
            // otherwise just default to the first failed run and produce a
            // misleading winner.json. Detect that case and emit summary.csv
            // only, with no winner artefact.
            int bestIdx = 0;
            for (int i = 1; i < summaries.Count; i++)
                if (summaries[i].score > summaries[bestIdx].score) bestIdx = i;
            bool anyValid = summaries.Count > 0
                         && !float.IsNegativeInfinity(summaries[bestIdx].score);

            try
            {
                WriteSummaryCsv(Path.Combine(sweepDir, "summary.csv"), summaries, sweepDir);
                if (anyValid)
                {
                    WriteWinnerJson(Path.Combine(sweepDir, "winner.json"), summaries, bestIdx);
                    WriteGalleryHtml(Path.Combine(sweepDir, "index.html"), summaries, bestIdx,
                        BuildRecommendation(summaries, bestIdx), reportsDir);
                }
                else
                {
                    // Best-effort: delete stale winner/index from earlier
                    // partial runs into the same sweepDir so downstream
                    // tooling doesn't pick them up.
                    try
                    {
                        string winnerPath = Path.Combine(sweepDir, "winner.json");
                        if (File.Exists(winnerPath)) File.Delete(winnerPath);
                        string idxPath = Path.Combine(sweepDir, "index.html");
                        if (File.Exists(idxPath)) File.Delete(idxPath);
                    }
                    catch { /* non-fatal */ }
                }
            }
            catch (Exception ex)
            {
                UvtLog.Error(UvtLog.Category.Benchmark, $"[Sweep] Failed to write summary: {ex.Message}");
                return;
            }

            if (!anyValid)
            {
                UvtLog.Warn(UvtLog.Category.Benchmark,
                    $"[Sweep] All {summaries.Count} cell(s) failed — no winner selected. " +
                    $"See {Path.Combine(sweepDir, "summary.csv")} for per-cell details.");
                return;
            }

            var w = summaries[bestIdx];
            UvtLog.Info(UvtLog.Category.Benchmark,
                $"[Sweep] Winner: res={w.config.atlasRes}, pad={w.config.shellPad}, bdr={w.config.borderPad}, " +
                $"arap={(w.config.arapEnabled ? w.config.arapIterations : 0)}, " +
                $"stretchThr={w.config.stretchThreshold:F2}, os={w.config.internalOversample}, " +
                $"sym={w.config.symSplitMode} (score={w.score:F2})");
        }

        /// <summary>
        /// Weighted score: higher is better.
        /// <code>
        ///   score =   100 * atlasUtilization (mean across LODs)
        ///           - 50  * totalSlivers
        ///           - 10  * overlapShellPairs
        ///           - 50  * uv2DuplicatePairs       (silent symmetric-copy bleeding)
        ///           - 30  * force3DOverlapCount     (explicit bleeding warned by Transfer)
        ///           - 10  * compositeBrokenCount    (matching-quality signal)
        ///           - 20  * severeMismatchCount     (Phase 2 picked wrong source)
        ///           - 0.001 * totalMs               (per-millisecond penalty)
        ///           - 10  * log2(atlasRes / 256)    (prefer lower resolution if quality equal)
        /// </code>
        /// Failed runs (hadFailure=true) get -∞ so they never win the sweep.
        /// </summary>
        internal static float Score(RunSummary r)
        {
            if (r.hadFailure) return float.NegativeInfinity;
            float resPenalty = 0f;
            if (r.config.atlasRes > 0)
                resPenalty = kPenaltyResolution * Mathf.Log(Mathf.Max(1f, r.config.atlasRes / 256f), 2f);
            return kWeightUtilization * r.meanAtlasUtilization
                 + kPenaltySliver     * r.totalSlivers
                 + kPenaltyOverlap    * r.overlapShellPairs
                 + kPenaltyDupUv2     * r.uv2DuplicatePairs
                 + kPenaltyForce3DOL  * r.force3DOverlapCount
                 + kPenaltyCompBroken * r.compositeBrokenCount
                 + kPenaltySevere     * r.severeMismatchCount
                 + kPenaltyMs         * r.totalMs
                 + resPenalty;
        }

        /// <summary>
        /// Parse a per-run CSV emitted by <see cref="BenchmarkRecorder"/> and
        /// aggregate target-LOD metrics into a <see cref="RunSummary"/>. Column
        /// lookup is header-driven so the parser stays robust against future
        /// column reordering or insertion. Throws on I/O errors; returns a
        /// summary with <c>hadFailure=true</c> when the CSV has no data rows.
        /// </summary>
        internal static RunSummary AggregateRun(string csvPath, CellConfig cfg)
        {
            var summary = new RunSummary
            {
                config   = cfg,
                csvPath  = csvPath,
                jsonPath = Path.ChangeExtension(csvPath, ".json"),
            };

            var lines = File.ReadAllLines(csvPath);
            if (lines.Length < 2)
            {
                summary.hadFailure = true;
                return summary;
            }
            var header = ParseCsvRow(lines[0]);
            int idx(string col)
            {
                for (int i = 0; i < header.Count; i++)
                    if (string.Equals(header[i], col, StringComparison.Ordinal))
                        return i;
                return -1;
            }
            int iIsSource    = idx("isSourceLod");
            int iInverted    = idx("invertedCount");
            int iStretched   = idx("stretchedCount");
            int iZero        = idx("zeroAreaCount");
            int iOob         = idx("oobCount");
            int iOverlap     = idx("overlapShellPairs");
            int iAtlasUtil   = idx("atlasUtilization");
            int iPipeline    = idx("pipelineMs");
            int iRepack      = idx("repackMs");
            int iTransfer    = idx("transferMs");
            int iValidate    = idx("validateMs");
            int iShellsMatch = idx("shellsMatched");
            int iVertsXfer   = idx("verticesTransferred");
            int iDupUv2      = idx("uv2DuplicatePairs");
            int iForce3DOL   = idx("shellsOverlapFixed");
            int iCompBroken  = idx("compositeBrokenCount");
            int iSevere      = idx("severeMismatchCount");

            int slivers = 0, overlap = 0;
            int dupUv2 = 0, force3DOL = 0, compBroken = 0, severe = 0;
            int utilCount = 0;
            float utilSum = 0f;
            long totalMs = 0;
            bool stageRead = false;
            bool hadFailure = false;
            int targetRowCount = 0;

            var inv = CultureInfo.InvariantCulture;
            for (int li = 1; li < lines.Length; li++)
            {
                var line = lines[li];
                if (string.IsNullOrWhiteSpace(line)) continue;
                var c = ParseCsvRow(line);
                if (c.Count < header.Count) continue;

                bool isSource = iIsSource >= 0 && c[iIsSource] == "1";
                // Only target-LOD rows carry meaningful validation. The
                // source LOD's validation report is the post-repack
                // self-check and would double-count slivers in the
                // score otherwise.
                if (!isSource)
                {
                    targetRowCount++;
                    slivers += SafeInt(c, iInverted)  + SafeInt(c, iStretched)
                             + SafeInt(c, iZero)     + SafeInt(c, iOob);
                    overlap += SafeInt(c, iOverlap);
                    dupUv2     += SafeInt(c, iDupUv2);
                    force3DOL  += SafeInt(c, iForce3DOL);
                    compBroken += SafeInt(c, iCompBroken);
                    severe     += SafeInt(c, iSevere);

                    // A target-LOD row with zero shells matched AND zero
                    // vertices transferred means the transfer never ran (or
                    // ran but produced nothing). Without this guard the run
                    // looks "clean" (0 slivers, 0 overlaps) and can win the
                    // sweep despite a broken transfer.
                    if (iShellsMatch >= 0 && iVertsXfer >= 0
                        && SafeInt(c, iShellsMatch) == 0
                        && SafeInt(c, iVertsXfer) == 0)
                    {
                        hadFailure = true;
                    }
                }

                // atlasUtilization: count every successfully parsed numeric
                // value, including 0. Dropping zeros (e.g. degenerate or
                // failed target outputs) used to inflate the mean by
                // omitting bad rows while keeping good ones — that promoted
                // partially-broken cells to winner. Skip only missing or
                // unparseable values.
                if (iAtlasUtil >= 0 && iAtlasUtil < c.Count
                    && float.TryParse(c[iAtlasUtil],
                        NumberStyles.Float, inv, out float util))
                {
                    utilSum += util;
                    utilCount++;
                }

                // Stage timings are session-level and repeat on every row;
                // read them once from the first non-empty record. pipelineMs
                // is the outermost wall-clock around ExecFullPipeline and
                // already contains repackMs + transferMs + validateMs, so
                // summing all four would triple-count inner work and
                // penalise sweep cells against the time-weighted score. For
                // standalone Repack/Transfer rows (no pipeline wrapper)
                // pipelineMs is 0, so fall back to the sum of inner stages.
                if (!stageRead)
                {
                    long pipe = SafeLong(c, iPipeline);
                    long inner = SafeLong(c, iRepack)
                               + SafeLong(c, iTransfer)
                               + SafeLong(c, iValidate);
                    totalMs = pipe > 0 ? pipe : inner;
                    stageRead = true;
                }
            }

            summary.totalSlivers         = slivers;
            summary.overlapShellPairs    = overlap;
            summary.uv2DuplicatePairs    = dupUv2;
            summary.force3DOverlapCount  = force3DOL;
            summary.compositeBrokenCount = compBroken;
            summary.severeMismatchCount  = severe;
            summary.meanAtlasUtilization = utilCount > 0 ? utilSum / utilCount : 0f;
            summary.totalMs              = totalMs;
            // No target-LOD rows means transfer never produced anything —
            // either the model is single-LOD or all target rows were
            // dropped. Either way the failure check inside the !isSource
            // branch never fires, so the run would otherwise pass scoring
            // with zeros across the board. Mark it failed explicitly.
            if (targetRowCount == 0) hadFailure = true;
            summary.hadFailure           = hadFailure;
            return summary;
        }

        /// <summary>
        /// Minimal CSV row parser that respects double-quoted fields (with
        /// <c>""</c> as an escaped quote inside a quoted field). Required
        /// because <see cref="BenchmarkRecorder"/> wraps values containing
        /// commas in quotes — a naive <c>line.Split(',')</c> would shift
        /// columns whenever a renderer name contains a comma, silently
        /// corrupting the winner picked by the aggregator.
        /// </summary>
        static List<string> ParseCsvRow(string line)
        {
            var cells = new List<string>();
            if (line == null) { cells.Add(""); return cells; }
            var sb = new StringBuilder();
            bool inQuotes = false;
            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                if (inQuotes)
                {
                    if (c == '"')
                    {
                        if (i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; }
                        else inQuotes = false;
                    }
                    else sb.Append(c);
                }
                else
                {
                    if (c == ',') { cells.Add(sb.ToString()); sb.Clear(); }
                    else if (c == '"' && sb.Length == 0) inQuotes = true;
                    else sb.Append(c);
                }
            }
            cells.Add(sb.ToString());
            return cells;
        }

        static int  SafeInt (List<string> c, int i)
            => (i >= 0 && i < c.Count && int.TryParse(c[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out var v)) ? v : 0;
        static long SafeLong(List<string> c, int i)
            => (i >= 0 && i < c.Count && long.TryParse(c[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out var v)) ? v : 0;

        internal static void WriteSummaryCsv(string path, List<RunSummary> runs, string sweepDir)
        {
            var inv = CultureInfo.InvariantCulture;
            var sb = new StringBuilder();
            sb.AppendLine("atlasRes,shellPad,borderPad,arapEnabled,arapIterations,stretchThreshold," +
                          "internalOversample,symSplitMode," +
                          "totalSlivers,overlapShellPairs," +
                          "uv2DuplicatePairs,force3DOverlapCount,compositeBrokenCount,severeMismatchCount," +
                          "meanAtlasUtilization,totalMs,score,csvPath");
            foreach (var r in runs)
            {
                // Make csvPath relative to BenchmarkReports/ when possible —
                // keeps the summary readable when the project is moved.
                string rel = r.csvPath ?? "";
                if (!string.IsNullOrEmpty(rel) && !string.IsNullOrEmpty(sweepDir))
                {
                    string parent = Directory.GetParent(sweepDir)?.FullName;
                    if (!string.IsNullOrEmpty(parent) && rel.StartsWith(parent, StringComparison.Ordinal))
                        rel = rel.Substring(parent.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                }

                sb.Append(r.config.atlasRes.ToString(inv)).Append(',');
                sb.Append(r.config.shellPad.ToString(inv)).Append(',');
                sb.Append(r.config.borderPad.ToString(inv)).Append(',');
                sb.Append(r.config.arapEnabled ? '1' : '0').Append(',');
                sb.Append(r.config.arapIterations.ToString(inv)).Append(',');
                sb.Append(r.config.stretchThreshold.ToString("R", inv)).Append(',');
                sb.Append(r.config.internalOversample.ToString(inv)).Append(',');
                sb.Append(r.config.symSplitMode.ToString()).Append(',');
                sb.Append(r.totalSlivers.ToString(inv)).Append(',');
                sb.Append(r.overlapShellPairs.ToString(inv)).Append(',');
                sb.Append(r.uv2DuplicatePairs.ToString(inv)).Append(',');
                sb.Append(r.force3DOverlapCount.ToString(inv)).Append(',');
                sb.Append(r.compositeBrokenCount.ToString(inv)).Append(',');
                sb.Append(r.severeMismatchCount.ToString(inv)).Append(',');
                sb.Append(r.meanAtlasUtilization.ToString("R", inv)).Append(',');
                sb.Append(r.totalMs.ToString(inv)).Append(',');
                sb.Append(r.score.ToString("R", inv)).Append(',');
                sb.Append(Csv(rel));
                sb.AppendLine();
            }
            File.WriteAllText(path, sb.ToString(), Encoding.UTF8);
            UvtLog.Info(UvtLog.Category.Benchmark, $"[Sweep] summary → {path}");
        }

        internal static void WriteWinnerJson(string path, List<RunSummary> runs, int bestIdx)
        {
            var inv = CultureInfo.InvariantCulture;
            var w = runs[bestIdx];

            var sb = new StringBuilder();
            sb.Append("{\n");
            sb.Append("  \"winner\": {\n");
            sb.Append("    \"atlasRes\": ").Append(w.config.atlasRes.ToString(inv)).Append(",\n");
            sb.Append("    \"shellPad\": ").Append(w.config.shellPad.ToString(inv)).Append(",\n");
            sb.Append("    \"borderPad\": ").Append(w.config.borderPad.ToString(inv)).Append(",\n");
            sb.Append("    \"arapEnabled\": ").Append(w.config.arapEnabled ? "true" : "false").Append(",\n");
            sb.Append("    \"arapIterations\": ").Append(w.config.arapIterations.ToString(inv)).Append(",\n");
            sb.Append("    \"stretchThreshold\": ").Append(w.config.stretchThreshold.ToString("R", inv)).Append(",\n");
            sb.Append("    \"internalOversample\": ").Append(w.config.internalOversample.ToString(inv)).Append(",\n");
            sb.Append("    \"symSplitMode\": ").Append(ReportJson.Quote(w.config.symSplitMode.ToString())).Append(",\n");
            sb.Append("    \"score\": ").Append(JsonFloat(w.score, inv)).Append(",\n");
            sb.Append("    \"totalSlivers\": ").Append(w.totalSlivers.ToString(inv)).Append(",\n");
            sb.Append("    \"overlapShellPairs\": ").Append(w.overlapShellPairs.ToString(inv)).Append(",\n");
            sb.Append("    \"uv2DuplicatePairs\": ").Append(w.uv2DuplicatePairs.ToString(inv)).Append(",\n");
            sb.Append("    \"force3DOverlapCount\": ").Append(w.force3DOverlapCount.ToString(inv)).Append(",\n");
            sb.Append("    \"compositeBrokenCount\": ").Append(w.compositeBrokenCount.ToString(inv)).Append(",\n");
            sb.Append("    \"severeMismatchCount\": ").Append(w.severeMismatchCount.ToString(inv)).Append(",\n");
            sb.Append("    \"meanAtlasUtilization\": ").Append(JsonFloat(w.meanAtlasUtilization, inv)).Append(",\n");
            sb.Append("    \"totalMs\": ").Append(w.totalMs.ToString(inv)).Append(",\n");
            sb.Append("    \"csvPath\": ").Append(ReportJson.Quote(w.csvPath ?? "")).Append("\n");
            sb.Append("  },\n");

            sb.Append("  \"recommendation\": ").Append(ReportJson.Quote(BuildRecommendation(runs, bestIdx))).Append(",\n");

            sb.Append("  \"scoring\": {\n");
            sb.Append("    \"atlasUtilizationWeight\": ").Append(kWeightUtilization.ToString("R", inv)).Append(",\n");
            sb.Append("    \"sliverPenalty\": ").Append(kPenaltySliver.ToString("R", inv)).Append(",\n");
            sb.Append("    \"overlapPenalty\": ").Append(kPenaltyOverlap.ToString("R", inv)).Append(",\n");
            sb.Append("    \"dupUv2Penalty\": ").Append(kPenaltyDupUv2.ToString("R", inv)).Append(",\n");
            sb.Append("    \"force3DOverlapPenalty\": ").Append(kPenaltyForce3DOL.ToString("R", inv)).Append(",\n");
            sb.Append("    \"compositeBrokenPenalty\": ").Append(kPenaltyCompBroken.ToString("R", inv)).Append(",\n");
            sb.Append("    \"severeMismatchPenalty\": ").Append(kPenaltySevere.ToString("R", inv)).Append(",\n");
            sb.Append("    \"msPenalty\": ").Append(kPenaltyMs.ToString("R", inv)).Append(",\n");
            sb.Append("    \"resolutionPenalty\": ").Append(kPenaltyResolution.ToString("R", inv)).Append("\n");
            sb.Append("  },\n");

            sb.Append("  \"runs\": [\n");
            for (int i = 0; i < runs.Count; i++)
            {
                var r = runs[i];
                sb.Append("    {");
                sb.Append("\"atlasRes\": ").Append(r.config.atlasRes.ToString(inv)).Append(", ");
                sb.Append("\"shellPad\": ").Append(r.config.shellPad.ToString(inv)).Append(", ");
                sb.Append("\"borderPad\": ").Append(r.config.borderPad.ToString(inv)).Append(", ");
                sb.Append("\"arapEnabled\": ").Append(r.config.arapEnabled ? "true" : "false").Append(", ");
                sb.Append("\"arapIterations\": ").Append(r.config.arapIterations.ToString(inv)).Append(", ");
                sb.Append("\"stretchThreshold\": ").Append(r.config.stretchThreshold.ToString("R", inv)).Append(", ");
                sb.Append("\"internalOversample\": ").Append(r.config.internalOversample.ToString(inv)).Append(", ");
                sb.Append("\"symSplitMode\": ").Append(ReportJson.Quote(r.config.symSplitMode.ToString())).Append(", ");
                sb.Append("\"totalSlivers\": ").Append(r.totalSlivers.ToString(inv)).Append(", ");
                sb.Append("\"overlapShellPairs\": ").Append(r.overlapShellPairs.ToString(inv)).Append(", ");
                sb.Append("\"uv2DuplicatePairs\": ").Append(r.uv2DuplicatePairs.ToString(inv)).Append(", ");
                sb.Append("\"force3DOverlapCount\": ").Append(r.force3DOverlapCount.ToString(inv)).Append(", ");
                sb.Append("\"compositeBrokenCount\": ").Append(r.compositeBrokenCount.ToString(inv)).Append(", ");
                sb.Append("\"severeMismatchCount\": ").Append(r.severeMismatchCount.ToString(inv)).Append(", ");
                sb.Append("\"meanAtlasUtilization\": ").Append(JsonFloat(r.meanAtlasUtilization, inv)).Append(", ");
                sb.Append("\"totalMs\": ").Append(r.totalMs.ToString(inv)).Append(", ");
                sb.Append("\"score\": ").Append(JsonFloat(r.score, inv)).Append(", ");
                sb.Append("\"hadFailure\": ").Append(r.hadFailure ? "true" : "false").Append(", ");
                sb.Append("\"csvPath\": ").Append(ReportJson.Quote(r.csvPath ?? ""));
                sb.Append("}");
                if (i < runs.Count - 1) sb.Append(',');
                sb.Append('\n');
            }
            sb.Append("  ]\n");
            sb.Append("}\n");

            File.WriteAllText(path, sb.ToString(), Encoding.UTF8);
            UvtLog.Info(UvtLog.Category.Benchmark, $"[Sweep] winner → {path}");
        }

        /// <summary>
        /// Emit a self-contained <c>index.html</c> gallery into the sweep
        /// directory. One sortable row per run with per-LOD UV2 thumbnails
        /// linking back into the run's <c>uv2_png/</c> directory. The
        /// winner row is highlighted via a <c>winner</c> CSS class. The file
        /// is UTF-8 (no BOM) and uses no external dependencies.
        /// </summary>
        internal static void WriteGalleryHtml(string path, List<RunSummary> runs, int bestIdx,
            string recommendation, string benchmarkReportsRoot)
        {
            var inv = CultureInfo.InvariantCulture;
            string sweepName = Path.GetFileName(Path.GetDirectoryName(path) ?? "");
            string isoStamp  = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", inv);

            string winnerLabel = "—";
            string winnerScore = "—";
            if (bestIdx >= 0 && bestIdx < runs.Count)
            {
                var w = runs[bestIdx];
                winnerLabel = $"res={w.config.atlasRes}, pad={w.config.shellPad}, bdr={w.config.borderPad}, " +
                              $"arap={(w.config.arapEnabled ? w.config.arapIterations : 0)}, " +
                              $"stretchThr={w.config.stretchThreshold.ToString("F2", inv)}, " +
                              $"os={w.config.internalOversample}, sym={w.config.symSplitMode}";
                winnerScore = w.score.ToString("F2", inv);
            }

            var sb = new StringBuilder();
            sb.Append("<!DOCTYPE html>\n");
            sb.Append("<html>\n<head>\n");
            sb.Append("  <meta charset=\"utf-8\">\n");
            sb.Append("  <title>Sweep: ").Append(WebUtility.HtmlEncode(sweepName))
              .Append(" (").Append(runs.Count.ToString(inv)).Append(" cells)</title>\n");
            sb.Append("  <style>\n");
            sb.Append("    body { font-family: sans-serif; margin: 16px; background: #1e1e1e; color: #ddd; }\n");
            sb.Append("    h1 { color: #fff; }\n");
            sb.Append("    .winner { background: #2a4a2a; }\n");
            sb.Append("    table { border-collapse: collapse; margin: 16px 0; }\n");
            sb.Append("    th, td { border: 1px solid #444; padding: 6px 10px; text-align: right; }\n");
            sb.Append("    th { background: #333; cursor: pointer; user-select: none; }\n");
            sb.Append("    th:hover { background: #444; }\n");
            sb.Append("    td.label { text-align: left; font-family: monospace; }\n");
            sb.Append("    .thumbs { display: flex; gap: 4px; flex-wrap: wrap; }\n");
            sb.Append("    .thumb { display: block; }\n");
            sb.Append("    .thumb img { width: 96px; height: 96px; object-fit: contain; background: #000; border: 1px solid #333; }\n");
            sb.Append("    .thumb-label { font-size: 10px; text-align: center; color: #888; }\n");
            sb.Append("  </style>\n");
            sb.Append("</head>\n<body>\n");
            sb.Append("  <h1>Sweep: ").Append(WebUtility.HtmlEncode(sweepName)).Append("</h1>\n");
            sb.Append("  <p>Generated: ").Append(WebUtility.HtmlEncode(isoStamp))
              .Append(". Runs: ").Append(runs.Count.ToString(inv))
              .Append(". Best: ").Append(WebUtility.HtmlEncode(winnerLabel))
              .Append(" (score ").Append(WebUtility.HtmlEncode(winnerScore)).Append(").</p>\n");

            sb.Append("  <h2>Recommendation</h2>\n");
            sb.Append("  <p>").Append(WebUtility.HtmlEncode(recommendation ?? "")).Append("</p>\n");

            sb.Append("  <h2>Per-run metrics</h2>\n");
            sb.Append("  <table id=\"runs\">\n");
            sb.Append("    <thead>\n");
            sb.Append("      <tr>\n");
            sb.Append("        <th onclick=\"sortBy(0)\">#</th>\n");
            sb.Append("        <th onclick=\"sortBy(1)\">atlasRes</th>\n");
            sb.Append("        <th onclick=\"sortBy(2)\">shellPad</th>\n");
            sb.Append("        <th onclick=\"sortBy(3)\">borderPad</th>\n");
            sb.Append("        <th onclick=\"sortBy(4)\">arapEnabled</th>\n");
            sb.Append("        <th onclick=\"sortBy(5)\">arapIters</th>\n");
            sb.Append("        <th onclick=\"sortBy(6)\">stretchThr</th>\n");
            sb.Append("        <th onclick=\"sortBy(7)\" title=\"xatlas internal-oversample (1/2/4)\">os</th>\n");
            sb.Append("        <th onclick=\"sortBy(8)\" title=\"SymSplit threshold mode (LegacyFixed/Adaptive)\">symMode</th>\n");
            sb.Append("        <th onclick=\"sortBy(9)\">slivers</th>\n");
            sb.Append("        <th onclick=\"sortBy(10)\">overlap</th>\n");
            sb.Append("        <th onclick=\"sortBy(11)\" title=\"target shells with identical UV2 fingerprint\">dupUV2</th>\n");
            sb.Append("        <th onclick=\"sortBy(12)\" title=\"force3D shells overlapping non-fallback (bleeding)\">f3DOL</th>\n");
            sb.Append("        <th onclick=\"sortBy(13)\" title=\"composite spatially broken targets (Phase 3 fallback)\">compBr</th>\n");
            sb.Append("        <th onclick=\"sortBy(14)\" title=\"target shells with matchDist > 10% mesh diagonal\">severe</th>\n");
            sb.Append("        <th onclick=\"sortBy(15)\">atlas%</th>\n");
            sb.Append("        <th onclick=\"sortBy(16)\">ms</th>\n");
            sb.Append("        <th onclick=\"sortBy(17)\">score</th>\n");
            sb.Append("        <th>UV2 thumbs</th>\n");
            sb.Append("      </tr>\n");
            sb.Append("    </thead>\n");
            sb.Append("    <tbody>\n");

            // The cells of a sweep share one folder of pictures.
            var thumbs = new Dictionary<string, string>(StringComparer.Ordinal);
            for (int i = 0; i < runs.Count; i++)
            {
                var r = runs[i];
                string cls = (i == bestIdx) ? " class=\"winner\"" : "";
                sb.Append("      <tr").Append(cls).Append(">\n");
                sb.Append("        <td>").Append((i + 1).ToString(inv)).Append("</td>\n");
                sb.Append("        <td>").Append(r.config.atlasRes.ToString(inv)).Append("</td>\n");
                sb.Append("        <td>").Append(r.config.shellPad.ToString(inv)).Append("</td>\n");
                sb.Append("        <td>").Append(r.config.borderPad.ToString(inv)).Append("</td>\n");
                sb.Append("        <td>").Append(r.config.arapEnabled    ? "1" : "0").Append("</td>\n");
                sb.Append("        <td>").Append(r.config.arapIterations.ToString(inv)).Append("</td>\n");
                sb.Append("        <td>").Append(r.config.stretchThreshold.ToString("F2", inv)).Append("</td>\n");
                sb.Append("        <td>").Append(r.config.internalOversample.ToString(inv)).Append("</td>\n");
                sb.Append("        <td>").Append(WebUtility.HtmlEncode(r.config.symSplitMode.ToString())).Append("</td>\n");
                sb.Append("        <td>").Append(r.totalSlivers.ToString(inv)).Append("</td>\n");
                sb.Append("        <td>").Append(r.overlapShellPairs.ToString(inv)).Append("</td>\n");
                sb.Append("        <td>").Append(r.uv2DuplicatePairs.ToString(inv)).Append("</td>\n");
                sb.Append("        <td>").Append(r.force3DOverlapCount.ToString(inv)).Append("</td>\n");
                sb.Append("        <td>").Append(r.compositeBrokenCount.ToString(inv)).Append("</td>\n");
                sb.Append("        <td>").Append(r.severeMismatchCount.ToString(inv)).Append("</td>\n");
                sb.Append("        <td>").Append((r.meanAtlasUtilization * 100f).ToString("F2", inv)).Append("</td>\n");
                sb.Append("        <td>").Append(r.totalMs.ToString(inv)).Append("</td>\n");
                sb.Append("        <td>").Append(r.score.ToString("F2", inv)).Append("</td>\n");
                // PNG sibling-of-CSV; link path is relative to index.html.
                string indexDir = Path.GetDirectoryName(path) ?? benchmarkReportsRoot;
                sb.Append("        <td class=\"label\">").Append(BuildThumbsCell(r.csvPath, indexDir, thumbs)).Append("</td>\n");
                sb.Append("      </tr>\n");
            }

            sb.Append("    </tbody>\n");
            sb.Append("  </table>\n");

            sb.Append("  <script>\n");
            sb.Append("    function sortBy(col) {\n");
            sb.Append("      const tbl = document.getElementById('runs');\n");
            sb.Append("      const rows = Array.from(tbl.tBodies[0].rows);\n");
            sb.Append("      const asc = tbl._sortCol !== col || tbl._sortAsc === false;\n");
            sb.Append("      rows.sort((a, b) => {\n");
            sb.Append("        let av = a.cells[col].textContent;\n");
            sb.Append("        let bv = b.cells[col].textContent;\n");
            sb.Append("        const af = parseFloat(av), bf = parseFloat(bv);\n");
            sb.Append("        if (!isNaN(af) && !isNaN(bf)) return asc ? af - bf : bf - af;\n");
            sb.Append("        return asc ? av.localeCompare(bv) : bv.localeCompare(av);\n");
            sb.Append("      });\n");
            sb.Append("      tbl._sortCol = col; tbl._sortAsc = asc;\n");
            sb.Append("      const tb = tbl.tBodies[0];\n");
            sb.Append("      rows.forEach(r => tb.appendChild(r));\n");
            sb.Append("    }\n");
            sb.Append("  </script>\n");
            sb.Append("</body>\n</html>\n");

            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
            UvtLog.Info(UvtLog.Category.Benchmark, $"[Sweep] gallery → {path}");
        }

        /// <summary>
        /// Resolve the run's <c>uv2_png/</c> directory for a
        /// run's CSV and emit the inner HTML for the "UV2 thumbs" cell —
        /// one anchored thumbnail per PNG, sorted by file name so LOD0 lands
        /// before LOD1, LOD2, … Returns <c>&lt;em&gt;(no PNG)&lt;/em&gt;</c>
        /// when the directory is missing or empty.
        /// The link is computed relative to <paramref name="indexDir"/> so the
        /// gallery works both during a forward sweep (index.html lives next
        /// to PNG dirs) and during rebuild (index.html lives in a separate
        /// sweep_recovered_* folder, PNGs stay beside the original CSVs).
        /// <paramref name="made"/> holds the cells of this one page by picture
        /// folder; a later page looks again, since later cells replace pictures.
        /// </summary>
        static string BuildThumbsCell(string csvPath, string indexDir, Dictionary<string, string> made)
        {
            if (string.IsNullOrEmpty(csvPath)) return "<em>(no PNG)</em>";
            string csvBase = Path.GetFileNameWithoutExtension(csvPath);
            string csvDir  = Path.GetDirectoryName(csvPath);
            if (string.IsNullOrEmpty(csvBase) || string.IsNullOrEmpty(csvDir)
                || string.IsNullOrEmpty(indexDir))
                return "<em>(no PNG)</em>";

            // New layout (post path-length fix): PNG sibling of CSV in a
            // short fixed subfolder "uv2_png". Legacy layout used
            // "{csvBase}_png" — keep that as a fallback so already-
            // recorded sweeps still surface their thumbnails.
            string pngDirAbs = Path.Combine(csvDir, "uv2_png");
            if (!Directory.Exists(pngDirAbs))
            {
                pngDirAbs = Path.Combine(csvDir, csvBase + "_png");
                if (!Directory.Exists(pngDirAbs)) return "<em>(no PNG)</em>";
            }

            if (!made.TryGetValue(pngDirAbs, out string cell))
                made[pngDirAbs] = cell = ThumbsOf(pngDirAbs, indexDir);
            return cell;
        }

        static string ThumbsOf(string pngDirAbs, string indexDir)
        {
            string[] pngs;
            try { pngs = Directory.GetFiles(pngDirAbs, "*.png"); }
            catch { return "<em>(no PNG)</em>"; }
            if (pngs == null || pngs.Length == 0) return "<em>(no PNG)</em>";

            Array.Sort(pngs, StringComparer.Ordinal);

            var sb = new StringBuilder();
            sb.Append("<div class=\"thumbs\">");
            foreach (string pngAbs in pngs)
            {
                string fileName = Path.GetFileName(pngAbs);
                string rel = MakeRelativePath(indexDir, pngAbs);
                string label = ExtractLodLabel(fileName);
                sb.Append("<div class=\"thumb\">");
                sb.Append("<a href=\"").Append(WebUtility.HtmlEncode(rel)).Append("\" target=\"_blank\">");
                sb.Append("<img src=\"").Append(WebUtility.HtmlEncode(rel)).Append("\" alt=\"")
                  .Append(WebUtility.HtmlEncode(fileName)).Append("\">");
                sb.Append("</a>");
                sb.Append("<div class=\"thumb-label\">").Append(WebUtility.HtmlEncode(label)).Append("</div>");
                sb.Append("</div>");
            }
            sb.Append("</div>");
            return sb.ToString();
        }

        /// <summary>POSIX-style relative path from <paramref name="fromDir"/>
        /// to <paramref name="toPath"/>. Works for any layout (nested,
        /// sibling, ancestor) without depending on .NET 5+'s
        /// Path.GetRelativePath. Used so the gallery HTML's thumbnail
        /// links resolve no matter how the index file is positioned
        /// relative to the PNG dirs (forward sweep: side-by-side; rebuild:
        /// recovered dir + original sweep dir).</summary>
        static string MakeRelativePath(string fromDir, string toPath)
        {
            try
            {
                string fromFull = Path.GetFullPath(fromDir);
                if (!fromFull.EndsWith(Path.DirectorySeparatorChar.ToString(),
                        StringComparison.Ordinal))
                    fromFull += Path.DirectorySeparatorChar;
                var fromUri = new Uri(fromFull);
                var toUri   = new Uri(Path.GetFullPath(toPath));
                string rel = Uri.UnescapeDataString(
                    fromUri.MakeRelativeUri(toUri).ToString());
                return rel.Replace('\\', '/');
            }
            catch
            {
                // Fall back to absolute path; not great but the gallery
                // won't open on a different machine — acceptable degrade.
                return toPath.Replace('\\', '/');
            }
        }

        /// <summary>
        /// Pull the "LOD&lt;N&gt;" token out of a PNG file name like
        /// <c>Wooden_Box_Long_LOD0_uv2.png</c>. Falls back to the whole base
        /// name when the convention doesn't match.
        /// </summary>
        static string ExtractLodLabel(string fileName)
        {
            string baseName = Path.GetFileNameWithoutExtension(fileName);
            if (string.IsNullOrEmpty(baseName)) return fileName;
            int lodIdx = baseName.IndexOf("LOD", StringComparison.Ordinal);
            if (lodIdx < 0) return baseName;
            int end = lodIdx + 3;
            while (end < baseName.Length && char.IsDigit(baseName[end])) end++;
            if (end == lodIdx + 3) return baseName;
            return baseName.Substring(lodIdx, end - lodIdx);
        }

        /// <summary>
        /// Build a short English summary contrasting the winner against the
        /// alternatives along each grid axis. Reads as: "use this resolution,
        /// stretched-shell ARAP helped/didn't at this threshold".
        /// </summary>
        static string BuildRecommendation(List<RunSummary> runs, int bestIdx)
        {
            var w = runs[bestIdx];
            var sb = new StringBuilder();
            sb.Append("Use ").Append(w.config.atlasRes).Append(" resolution");
            sb.Append(", shellPad=").Append(w.config.shellPad);
            sb.Append(", borderPad=").Append(w.config.borderPad);
            sb.Append(" with stretched-shell ARAP ");
            sb.Append(w.config.arapEnabled
                ? $"ON ({w.config.arapIterations} iters, L²>{w.config.stretchThreshold.ToString("F2", CultureInfo.InvariantCulture)})"
                : "OFF");
            sb.Append('.');

            // Compare against the same config with ARAP toggled.
            bool? arapHelped = ComparePair(runs, w);
            if (arapHelped.HasValue)
                sb.Append(" Stretched-shell ARAP ")
                  .Append(arapHelped.Value ? "improved" : "did not improve")
                  .Append(" results on this asset.");
            return sb.ToString();
        }

        /// <summary>
        /// Looks up the run that shares the winner's resolution/padding and
        /// stretch threshold but has ARAP toggled the other way, then reports
        /// whether the winner's enabled flag out-scored its disabled counterpart.
        /// Returns null if the pair is not in the grid.
        /// </summary>
        static bool? ComparePair(List<RunSummary> runs, RunSummary w)
        {
            foreach (var r in runs)
            {
                if (r.config.atlasRes  != w.config.atlasRes)  continue;
                if (r.config.shellPad  != w.config.shellPad)  continue;
                if (r.config.borderPad != w.config.borderPad) continue;
                // All non-ARAP axes must match exactly so the score delta
                // isolates the ARAP toggle. Without this guard the "ARAP
                // improved / did not improve" sentence in winner.json can be
                // computed against a run that also differs in oversample or
                // symSplit mode — a confounded comparison.
                if (r.config.internalOversample != w.config.internalOversample) continue;
                if (r.config.symSplitMode       != w.config.symSplitMode)       continue;
                // Stretch threshold is irrelevant when ARAP is off — match the
                // winner's threshold on the ON side and ignore it on the OFF
                // side. Either way, the pair is "this config with ARAP toggled".
                if (w.config.arapEnabled && r.config.arapEnabled &&
                    !Mathf.Approximately(r.config.stretchThreshold, w.config.stretchThreshold))
                    continue;
                if (r.config.arapEnabled == w.config.arapEnabled) continue;

                bool winnerOn = w.config.arapEnabled;
                bool winnerBetter = w.score > r.score;
                return winnerOn ? winnerBetter : !winnerBetter;
            }
            return null;
        }

        /// <summary>
        /// Recovery utility: reconstructs a sweep_recovered_&lt;timestamp&gt;/
        /// report from the per-cell CSVs already present in a
        /// <c>BenchmarkReports/</c> directory after a mid-sweep Unity crash
        /// destroyed the in-memory aligned lists. The method:
        /// <list type="number">
        /// <item>looks for <c>*.csv</c> files in the folder and everything below it,</item>
        /// <item>parses <c>res{R}_pad{S}_bdr{B}_psa{P}_arap{A}</c> tokens from
        ///   each filename and skips any CSV that doesn't match (so existing
        ///   sweep_*/summary.csv files are ignored),</item>
        /// <item>takes the CSVs of each folder on their own, since a benchmark
        ///   writes every model into a folder of its own, and clusters them by
        ///   file mtime — each cluster has gaps no larger than
        ///   <c>kRecoveryGapSeconds</c> between adjacent files when sorted by time,</item>
        /// <item>picks the largest cluster as the crashed sweep, the newest of
        ///   equal ones,</item>
        /// <item>writes summary.csv / winner.json / index.html into a new
        ///   <c>sweep_recovered_&lt;UTCstamp&gt;/</c> sibling folder.</item>
        /// </list>
        /// Returns the absolute path of the created sweep folder, or null on
        /// failure (no matching CSVs, I/O error, etc.); <paramref name="from"/> says
        /// which folder the runs are from and how many others hold runs too.
        /// </summary>
        internal static string RebuildFromExistingCsvs(string benchmarkReportsRoot, out string from)
        {
            from = null;
            if (string.IsNullOrEmpty(benchmarkReportsRoot) || !Directory.Exists(benchmarkReportsRoot))
            {
                UvtLog.Warn(UvtLog.Category.Benchmark,
                    $"[Sweep] Recovery: directory not found: {benchmarkReportsRoot}");
                return null;
            }

            // Per-cell CSVs used to live at BenchmarkReports/ top level,
            // but after the OutputDirectoryOverride redirect they're
            // emitted inside sweep_<stamp>/ (or bench_<stamp>/<case>/legacy/
            // for the unified benchmark). Walk recursively so recovery
            // works whether the operator points at the top-level reports
            // root, a specific sweep run, or a unified bench case.
            string[] csvFiles;
            try { csvFiles = Directory.GetFiles(benchmarkReportsRoot, "*.csv", SearchOption.AllDirectories); }
            catch (Exception ex)
            {
                UvtLog.Error(UvtLog.Category.Benchmark,
                    $"[Sweep] Recovery: failed to enumerate CSVs: {ex.Message}");
                return null;
            }
            if (csvFiles == null || csvFiles.Length == 0)
            {
                UvtLog.Warn(UvtLog.Category.Benchmark,
                    $"[Sweep] Recovery: no CSVs found in {benchmarkReportsRoot}");
                return null;
            }

            // The stretch threshold is encoded as "<int>p<2-digit>" in the
            // label (e.g. 1.50 → "1p50") because Sanitize() collapses '.' to
            // '_'. We split it back into a float here. The optional
            // `(?:_asp[01])?` tail keeps old per-cell CSVs from the era of the
            // removed global-aspect normalize pass parseable. The optional
            // `_os(\d+)_sym(legacy|adaptive)` tail is the new axis pair added
            // alongside arapIterations / stretchThreshold; pre-existing CSVs
            // without these tokens default to oversample=4 (current default)
            // and symMode=LegacyFixed (current default).
            var rx = new System.Text.RegularExpressions.Regex(
                @"_sweep_res(\d+)_pad(\d+)_bdr(\d+)_arap(\d+)_stretch(\d+)p(\d+)" +
                @"(?:_asp[01])?(?:_os(\d+))?(?:_sym(legacy|adaptive))?_",
                System.Text.RegularExpressions.RegexOptions.Compiled);

            var matched = new List<(string path, CellConfig cfg, DateTime mtime)>();
            foreach (string csv in csvFiles)
            {
                string name = Path.GetFileName(csv);
                var m = rx.Match(name);
                if (!m.Success) continue;
                if (!int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int res)) continue;
                if (!int.TryParse(m.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int pad)) continue;
                if (!int.TryParse(m.Groups[3].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int bdr)) continue;
                if (!int.TryParse(m.Groups[4].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int arapIters)) continue;
                // Reassemble float "<int>p<frac>" → <int>.<frac>
                string stretchStr = m.Groups[5].Value + "." + m.Groups[6].Value;
                if (!float.TryParse(stretchStr, NumberStyles.Float, CultureInfo.InvariantCulture, out float stretchThr))
                    stretchThr = 1.5f;
                int oversample = 4;
                if (m.Groups[7].Success
                    && int.TryParse(m.Groups[7].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedOs)
                    && parsedOs > 0)
                {
                    oversample = parsedOs;
                }
                var symMode = SymmetrySplitShells.ThresholdMode.LegacyFixed;
                if (m.Groups[8].Success && m.Groups[8].Value == "adaptive")
                    symMode = SymmetrySplitShells.ThresholdMode.Adaptive;

                DateTime mtime;
                try { mtime = File.GetLastWriteTimeUtc(csv); }
                catch { mtime = DateTime.UtcNow; }

                matched.Add((csv, new CellConfig
                {
                    atlasRes           = res,
                    shellPad           = pad,
                    borderPad          = bdr,
                    arapEnabled        = arapIters > 0,
                    arapIterations     = arapIters,
                    stretchThreshold   = stretchThr,
                    internalOversample = oversample,
                    symSplitMode       = symMode,
                }, mtime));
            }

            if (matched.Count == 0)
            {
                UvtLog.Warn(UvtLog.Category.Benchmark,
                    $"[Sweep] Recovery: no CSV matched the sweep_resR_padS_bdrB_arapA_stretchT pattern in {benchmarkReportsRoot}");
                return null;
            }

            var chosen = LargestRun(matched, out int folders);
            string folder = Path.GetDirectoryName(chosen[0].path);
            from = Path.GetFileName(folder) == "legacy" ? Path.Combine(Path.GetFileName(Path.GetDirectoryName(folder)), "legacy") : Path.GetFileName(folder);
            if (folders > 1)
                from += folders == 2 ? "; one more folder there has runs, choose it for its own report" : $"; {folders - 1} more folders there have runs, choose one for its own report";

            var csvPaths = new List<string>(chosen.Count);
            var configs  = new List<CellConfig>(chosen.Count);
            foreach (var t in chosen) { csvPaths.Add(t.path); configs.Add(t.cfg); }

            string recoveryStamp = DateTime.UtcNow.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
            string sweepDir = Path.Combine(benchmarkReportsRoot, $"sweep_recovered_{recoveryStamp}");
            try { Directory.CreateDirectory(sweepDir); }
            catch (Exception ex)
            {
                UvtLog.Error(UvtLog.Category.Benchmark,
                    $"[Sweep] Recovery: failed to create {sweepDir}: {ex.Message}");
                return null;
            }

            UvtLog.Info(UvtLog.Category.Benchmark,
                $"[Sweep] Recovery: rebuilding {chosen.Count} cells of {from} into {sweepDir}");

            try
            {
                WriteAggregateReport(csvPaths, configs, sweepDir);
            }
            catch (Exception ex)
            {
                UvtLog.Error(UvtLog.Category.Benchmark,
                    $"[Sweep] Recovery: aggregate write failed: {ex.Message}");
                return null;
            }
            return sweepDir;
        }

        // The runs of one folder written one after another: the most, the newest of as many.
        static List<(string path, CellConfig cfg, DateTime mtime)> LargestRun(List<(string path, CellConfig cfg, DateTime mtime)> runs, out int folders)
        {
            var byFolder = runs.GroupBy(r => Path.GetDirectoryName(r.path), StringComparer.Ordinal).ToList();
            folders = byFolder.Count;
            List<(string path, CellConfig cfg, DateTime mtime)> largest = null;
            void Take(List<(string path, CellConfig cfg, DateTime mtime)> cluster)
            {
                if (largest == null || cluster.Count > largest.Count
                    || cluster.Count == largest.Count && cluster[cluster.Count - 1].mtime > largest[largest.Count - 1].mtime) largest = cluster;
            }
            foreach (var folder in byFolder)
            {
                var current = new List<(string path, CellConfig cfg, DateTime mtime)>();
                foreach (var run in folder.OrderBy(r => r.mtime))
                {
                    if (current.Count > 0 && (run.mtime - current[current.Count - 1].mtime).TotalSeconds > kRecoveryGapSeconds)
                    {
                        Take(current);
                        current = new List<(string path, CellConfig cfg, DateTime mtime)>();
                    }
                    current.Add(run);
                }
                Take(current);
            }
            return largest;
        }

        // Files belonging to a single sweep are written back-to-back by the
        // pipeline. 5 minutes is generous: even a slow cell finishes well under
        // that, but it's large enough to absorb GC pauses, AssetDatabase
        // refreshes, or progress-bar idle gaps between cells.
        const double kRecoveryGapSeconds = 300.0;

        // ── Helpers ──
        // Recovered, user-controlled filenames land in these cells, so escaping
        // covers both RFC 4180 quoting and spreadsheet formula neutralisation.
        static string Csv(string s) => CsvUtil.Escape(s);

        /// <summary>
        /// Format a float for JSON output. <c>NaN</c> / <c>±Infinity</c> are
        /// not valid JSON numbers, so emit <c>"null"</c> for those cases —
        /// failed sweep runs land on <c>float.NegativeInfinity</c> via
        /// <see cref="Score"/>, and a downstream parser would otherwise fail.
        /// </summary>
        static string JsonFloat(float v, CultureInfo inv)
            => (float.IsNaN(v) || float.IsInfinity(v)) ? "null" : v.ToString("R", inv);

        // ─────────────────────────────────────────────────────────────
        //  Provenance manifest + ZIP archive
        // ─────────────────────────────────────────────────────────────

        /// <summary>
        /// Identifying metadata recorded alongside a sweep so a CSV looked at
        /// six months from now is still traceable: which package version, which
        /// commit, which Unity, which host, which matrix produced it.
        /// </summary>
        internal struct SweepManifest
        {
            public string sweepStamp;        // 20260514_113158_083 — matches dir name
            public Provenance package;
            public string unityVersion;
            public string platform;
            public string hostUser;
            public string hostMachine;
            public string hostOs;
            public string processor;
            public int    cellCount;
            public int    caseCount;
            public string sweepLabel;        // the LODGroup's name
            public TestSuiteAsset.SweepMatrix matrix;
        }

        /// <summary>
        /// Write <c>manifest.json</c> into the sweep directory with package /
        /// Unity / host metadata so old sweep archives can be diff'd against
        /// new ones without ambiguity about what produced them.
        /// </summary>
        internal static void WriteManifest(string sweepDir, SweepManifest m)
        {
            if (string.IsNullOrEmpty(sweepDir) || !Directory.Exists(sweepDir)) return;
            var inv = CultureInfo.InvariantCulture;
            var sb = new StringBuilder();
            sb.Append("{\n");
            sb.Append("  \"sweepStamp\": ").Append(ReportJson.Quote(m.sweepStamp ?? "")).Append(",\n");
            sb.Append("  \"sweepLabel\": ").Append(ReportJson.Quote(m.sweepLabel ?? "")).Append(",\n");
            sb.Append("  \"createdUtc\": ").Append(ReportJson.Quote(DateTime.UtcNow.ToString("o", inv))).Append(",\n");

            sb.Append("  \"package\": {\n");
            sb.Append("    \"name\": ").Append(ReportJson.Quote(m.package.pkgName ?? "")).Append(",\n");
            sb.Append("    \"version\": ").Append(ReportJson.Quote(m.package.pkgVersion ?? "")).Append(",\n");
            sb.Append("    \"gitSha\": ").Append(ReportJson.Quote(m.package.gitSha ?? "")).Append(",\n");
            sb.Append("    \"gitBranch\": ").Append(ReportJson.Quote(m.package.gitBranch ?? "")).Append(",\n");
            sb.Append("    \"gitDirty\": ").Append(m.package.gitDirty ? "true" : "false").Append("\n");
            sb.Append("  },\n");

            sb.Append("  \"unity\": {\n");
            sb.Append("    \"version\": ").Append(ReportJson.Quote(m.unityVersion ?? "")).Append(",\n");
            sb.Append("    \"platform\": ").Append(ReportJson.Quote(m.platform ?? "")).Append("\n");
            sb.Append("  },\n");

            sb.Append("  \"host\": {\n");
            sb.Append("    \"user\": ").Append(ReportJson.Quote(m.hostUser ?? "")).Append(",\n");
            sb.Append("    \"machine\": ").Append(ReportJson.Quote(m.hostMachine ?? "")).Append(",\n");
            sb.Append("    \"os\": ").Append(ReportJson.Quote(m.hostOs ?? "")).Append(",\n");
            sb.Append("    \"processor\": ").Append(ReportJson.Quote(m.processor ?? "")).Append("\n");
            sb.Append("  },\n");

            sb.Append("  \"sweep\": {\n");
            sb.Append("    \"cellCount\": ").Append(m.cellCount.ToString(inv)).Append(",\n");
            sb.Append("    \"caseCount\": ").Append(m.caseCount.ToString(inv));
            if (m.matrix != null)
            {
                sb.Append(",\n    \"matrix\": {\n");
                AppendIntArray(sb, "      ", "atlasResolutions",          m.matrix.atlasResolutions);          sb.Append(",\n");
                AppendIntArray(sb, "      ", "shellPaddingPxVariants",    m.matrix.shellPaddingPxVariants);    sb.Append(",\n");
                AppendIntArray(sb, "      ", "borderPaddingPxVariants",   m.matrix.borderPaddingPxVariants);   sb.Append(",\n");
                AppendIntArray(sb, "      ", "arapIterationsVariants",    m.matrix.arapIterationsVariants);    sb.Append(",\n");
                AppendFloatArray(sb, "      ", "stretchThresholdVariants",m.matrix.stretchThresholdVariants);  sb.Append(",\n");
                AppendIntArray(sb, "      ", "internalOversampleVariants",m.matrix.internalOversampleVariants);sb.Append(",\n");
                sb.Append("      \"symSplitThresholdModeVariants\": [");
                if (m.matrix.symSplitThresholdModeVariants != null)
                {
                    for (int i = 0; i < m.matrix.symSplitThresholdModeVariants.Length; i++)
                    {
                        if (i > 0) sb.Append(", ");
                        sb.Append(ReportJson.Quote(m.matrix.symSplitThresholdModeVariants[i].ToString()));
                    }
                }
                sb.Append("]\n    }");
            }
            sb.Append(",\n    \"scoringWeights\": {\n");
            sb.Append("      \"atlasUtilization\": ").Append(kWeightUtilization.ToString("R", inv)).Append(",\n");
            sb.Append("      \"sliver\": ").Append(kPenaltySliver.ToString("R", inv)).Append(",\n");
            sb.Append("      \"overlap\": ").Append(kPenaltyOverlap.ToString("R", inv)).Append(",\n");
            sb.Append("      \"dupUv2\": ").Append(kPenaltyDupUv2.ToString("R", inv)).Append(",\n");
            sb.Append("      \"force3DOverlap\": ").Append(kPenaltyForce3DOL.ToString("R", inv)).Append(",\n");
            sb.Append("      \"compositeBroken\": ").Append(kPenaltyCompBroken.ToString("R", inv)).Append(",\n");
            sb.Append("      \"severeMismatch\": ").Append(kPenaltySevere.ToString("R", inv)).Append(",\n");
            sb.Append("      \"ms\": ").Append(kPenaltyMs.ToString("R", inv)).Append(",\n");
            sb.Append("      \"resolution\": ").Append(kPenaltyResolution.ToString("R", inv)).Append("\n");
            sb.Append("    }\n");
            sb.Append("  }\n");
            sb.Append("}\n");

            string path = Path.Combine(sweepDir, "manifest.json");
            try
            {
                File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
                UvtLog.Info(UvtLog.Category.Benchmark, $"[Sweep] manifest → {path}");
            }
            catch (Exception ex)
            {
                UvtLog.Warn(UvtLog.Category.Benchmark, $"[Sweep] manifest write failed: {ex.Message}");
            }
        }

        static void AppendIntArray(StringBuilder sb, string indent, string key, int[] arr)
        {
            sb.Append(indent).Append('"').Append(key).Append("\": [");
            if (arr != null)
            {
                var inv = CultureInfo.InvariantCulture;
                for (int i = 0; i < arr.Length; i++)
                {
                    if (i > 0) sb.Append(", ");
                    sb.Append(arr[i].ToString(inv));
                }
            }
            sb.Append("]");
        }
        static void AppendFloatArray(StringBuilder sb, string indent, string key, float[] arr)
        {
            sb.Append(indent).Append('"').Append(key).Append("\": [");
            if (arr != null)
            {
                var inv = CultureInfo.InvariantCulture;
                for (int i = 0; i < arr.Length; i++)
                {
                    if (i > 0) sb.Append(", ");
                    sb.Append(arr[i].ToString("R", inv));
                }
            }
            sb.Append("]");
        }

        /// <summary>Which package made a report, and which commit it was; a field that could not be found is empty.</summary>
        internal readonly struct Provenance
        {
            public readonly string pkgName, pkgVersion, gitSha, gitBranch;
            public readonly bool gitDirty;

            internal Provenance(in InstalledPackage package, string gitSha, string gitBranch, bool gitDirty)
            {
                pkgName = package.name ?? ""; pkgVersion = package.version ?? "";
                this.gitSha = gitSha ?? ""; this.gitBranch = gitBranch ?? ""; this.gitDirty = gitDirty;
            }
        }

        /// <summary>What Unity knows of the package as it is installed: read on the main thread, plain data from there on.</summary>
        internal struct InstalledPackage
        {
            public string name, version, folder;
            public PackageSource source;
            /// <summary>The commit and the branch or tag Unity took a git URL install from.</summary>
            public string commit, revision;
        }

        /// <summary>Main thread. The package this code was compiled from; code that lies under Assets has no package, only the project's folder.</summary>
        internal static InstalledPackage ReadPackage()
        {
            var package = new InstalledPackage
            {
                source = PackageSource.Unknown,
                folder = Directory.GetParent(Application.dataPath)?.FullName ?? Application.dataPath,
            };
            try
            {
                var info = PackageInfo.FindForAssembly(typeof(BenchmarkSweep).Assembly);
                if (info == null) return package;
                package.name = info.name; package.version = info.version; package.source = info.source;
                if (!string.IsNullOrEmpty(info.resolvedPath)) package.folder = info.resolvedPath;
                package.commit = info.git?.hash; package.revision = info.git?.revision;
            }
            catch (Exception ex)
            {
                UvtLog.Verbose(UvtLog.Category.Benchmark, $"[Sweep] PackageInfo failed: {ex.Message}");
            }
            return package;
        }

        /// <summary>
        /// Main thread. The package read now, its commit asked of git on a worker: git may take seconds on a large
        /// repository. The task never fails.
        /// </summary>
        internal static Task<Provenance> ProvenanceAsync()
        {
            var package = ReadPackage();
            return Task.Run(() => ResolveProvenance(package));
        }

        /// <summary>
        /// The commit <paramref name="package"/> stands at. Waits for git, so on a worker. Best-effort: without git, or
        /// where the commit cannot be known, the fields stay empty and the report is written all the same.
        /// </summary>
        internal static Provenance ResolveProvenance(in InstalledPackage package)
        {
            switch (package.source)
            {
                case PackageSource.Git:
                    // Unity names the commit it took. git asked in Library/PackageCache would answer for the project around it.
                    return new Provenance(package, package.commit, package.revision, false);
                case PackageSource.Embedded:
                case PackageSource.Local:
                    // A repository around a package it does not track has a commit of its own, not the package's.
                    if (RunGit(package.folder, GitProbe.Tracked).Length == 0) return new Provenance(package, "", "", false);
                    break;
                case PackageSource.Unknown:
                    break;
                default:
                    return new Provenance(package, "", "", false);
            }
            return new Provenance(package, RunGit(package.folder, GitProbe.Head), RunGit(package.folder, GitProbe.Branch),
                RunGit(package.folder, GitProbe.Status).Length > 0);
        }

        enum GitProbe { Tracked, Head, Branch, Status }

        static string RunGit(string workDir, GitProbe probe)
        {
            try
            {
                var process = new System.Diagnostics.Process
                {
                    StartInfo = new System.Diagnostics.ProcessStartInfo("git")
                    {
                        WorkingDirectory  = workDir,
                        UseShellExecute   = false,
                        RedirectStandardOutput = true,
                        RedirectStandardError  = true,
                        CreateNoWindow    = true,
                    }
                };
                // Fixed literal tokens per probe — no caller-supplied string
                // ever reaches the git command line, so there is nothing to
                // inject.
                switch (probe)
                {
                    case GitProbe.Tracked:
                        process.StartInfo.ArgumentList.Add("ls-files");
                        process.StartInfo.ArgumentList.Add("package.json");
                        break;
                    case GitProbe.Head:
                        process.StartInfo.ArgumentList.Add("rev-parse");
                        process.StartInfo.ArgumentList.Add("HEAD");
                        break;
                    case GitProbe.Branch:
                        process.StartInfo.ArgumentList.Add("rev-parse");
                        process.StartInfo.ArgumentList.Add("--abbrev-ref");
                        process.StartInfo.ArgumentList.Add("HEAD");
                        break;
                    default:
                        process.StartInfo.ArgumentList.Add("status");
                        process.StartInfo.ArgumentList.Add("--porcelain");
                        break;
                }
                using var p = process;
                process.Start();
                // Drain stdout/stderr asynchronously into builders BEFORE
                // WaitForExit — synchronous ReadToEnd() blocks until the
                // pipe is closed, so a stalled git would deadlock the
                // 2-second timeout we install below. With BeginOutputReadLine
                // the timeout actually protects this path: if the process
                // doesn't exit in 2s we kill it and return whatever we got.
                var stdout = new StringBuilder();
                var stderr = new StringBuilder();
                p.OutputDataReceived += (_, e) => { if (e.Data != null) stdout.AppendLine(e.Data); };
                p.ErrorDataReceived  += (_, e) => { if (e.Data != null) stderr.AppendLine(e.Data); };
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                if (!p.WaitForExit(2000))
                {
                    try { p.Kill(); } catch { /* best-effort */ }
                    return "";
                }
                // The timed wait only says git exited; the async line callbacks may still
                // be queued. The parameterless wait drains them before the builder is read.
                p.WaitForExit();
                return stdout.ToString().Trim();
            }
            catch
            {
                return "";
            }
        }

        /// <summary>
        /// Snapshot the just-written sweep directory into a single .zip under
        /// <c>BenchmarkReports/Archive/&lt;sweepDirName&gt;.zip</c> so old runs
        /// stay organised even after dozens of new sweeps accumulate. The zip
        /// is non-destructive — the source directory is left in place so the
        /// operator can keep iterating; an external sync target (Drive, Dropbox)
        /// can mirror the Archive/ folder. Returns the zip path or null on
        /// failure. Failures only warn, never throw — losing the archive is
        /// strictly worse than losing the manifest only.
        /// </summary>
        internal static string ArchiveSweep(string sweepDir)
        {
            if (string.IsNullOrEmpty(sweepDir) || !Directory.Exists(sweepDir)) return null;
            try
            {
                string benchRoot = Directory.GetParent(sweepDir)?.FullName;
                if (string.IsNullOrEmpty(benchRoot)) return null;
                string archiveDir = Path.Combine(benchRoot, "Archive");
                Directory.CreateDirectory(archiveDir);
                string zipName = Path.GetFileName(sweepDir) + ".zip";
                string zipPath = Path.Combine(archiveDir, zipName);
                // Overwrite any prior zip for this stamp (sweep dir may have
                // been re-aggregated incrementally during a long run).
                if (File.Exists(zipPath)) File.Delete(zipPath);
                ZipFile.CreateFromDirectory(sweepDir, zipPath, CompressionLevel.Optimal,
                    includeBaseDirectory: true);
                UvtLog.Info(UvtLog.Category.Benchmark, $"[Sweep] archived → {zipPath}");
                return zipPath;
            }
            catch (Exception ex)
            {
                UvtLog.Warn(UvtLog.Category.Benchmark, $"[Sweep] archive failed: {ex.Message}");
                return null;
            }
        }
    }
}
