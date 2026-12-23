// XatlasRepack.cs — High-level xatlas repack with C#-side UV2 write-back
// Place in Assets/Editor/

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    public struct RepackOptions
    {
        public uint padding;        // inter-shell padding (pixels)
        public uint borderPadding;   // atlas edge padding (pixels), default 0
        public uint resolution;
        public float texelsPerUnit;
        /// <summary>Max chart dimension in pixels. 0 = no limit; xatlas may emit a
        /// chart larger than the atlas which then forces atlas growth. Set to a value
        /// ≤ resolution (e.g. resolution/2 or resolution) to keep individual charts
        /// inside the requested atlas size.</summary>
        public int maxChartSize;
        public bool bilinear;
        public bool blockAlign;
        /// <summary>
        /// Compression block size in texels for blockAlign. xatlas snaps charts
        /// to a hard-coded 4×4 grid (correct for BC1/BC3/BC5/BC7/ETC2/DXT*).
        /// For ASTC the block is variable (4, 5, 6, 8, 10, 12). The field is
        /// surfaced here and in the UI so projects can declare their target
        /// alignment; the actual post-pack snap to non-4 grids is not wired
        /// yet — at default 4 behaviour matches xatlas exactly, and for >4 a
        /// follow-up will add per-chart snapping after pack. Tracked as TODO.
        /// </summary>
        public int blockSize;
        public bool bruteForce;
        /// <summary>xatlas may rotate charts to fit better during packing (default true).</summary>
        public bool rotateCharts;
        /// <summary>Constrain chart rotation to axis-aligned 90° increments (default true).</summary>
        public bool rotateChartsToAxis;
        /// <summary>
        /// Per-group-member UV0 scale offset used to break xatlas's chart
        /// dedup on tile-instance shells (so each tile occupies a unique
        /// atlas slot — required for lightmap UV2 uniqueness).
        /// 0 = adaptive: derive from atlas resolution + padding.
        /// >0 = manual override, where N means each subsequent shell in an
        /// overlap-group is scaled around the rep's centroid by 1 + (i*N).
        /// Typical adaptive output: 0.01..0.03. Larger values handle more
        /// aggressive xatlas dedup at the cost of texel-density variance
        /// within the group.
        /// </summary>
        public float perturbStrength;

        /// <summary>
        /// Pre-pack pass that rescales each shell's UV0 so its UV-area is
        /// proportional to its 3D surface area (uniform texels-per-world-unit
        /// in the final lightmap). Without this, authored UV0 with mixed
        /// scales propagates straight to UV2 and the baked lightmap has
        /// detail varying by 10x+ across the model. Default ON for lightmap
        /// use. Disable only when preserving an existing baked-texture UV
        /// layout that already encodes desired non-uniform density.
        /// </summary>
        public bool normalizeTexelDensity;

        /// <summary>
        /// Reparameterize shells above the mean Sander L²
        /// <see cref="stretchThreshold"/> or local triangle anisotropy 1.25.
        /// Accept only detached ARAP candidates that improve the metric without
        /// introducing collapsed faces or contacts.
        /// Also separates genuine overlaps at point-connected chart branches,
        /// even when their triangle stretch is already low.
        /// </summary>
        public bool reparameterizeStretchedShells;

        /// <summary>
        /// Sander L² stretch above which a shell triggers ARAP re-parameterization.
        /// 1.0 = isometric; 1.5 = mild; 2.0 = noticeably stretched; 3.0+ = severe.
        /// Default 1.5.
        /// </summary>
        public float stretchThreshold;

        /// <summary>
        /// ARAP local-global iteration count for stretched-shell reparameterization.
        /// 50 is the default; raise to 100-200 for highly curved/twisted strips.
        /// </summary>
        public int arapIterations;

        /// <summary>
        /// Post-pack density correction (experimental). xatlas internally applies
        /// per-chart ceil(extents) stretch which breaks uniform density for thin
        /// shells. This pass measures per-shell au2/a3 after pack and SHRINKS
        /// over-dense shells around their UV2 centroid to match the median.
        /// Shrink-only (never expands) so neighbours can't collide. Default false.
        /// </summary>
        public bool postPackDensityCorrection;

        /// <summary>
        /// Internal xatlas atlas oversampling factor. xatlas applies an
        /// unconditional per-chart ceil(extents.x/y) stretch (xatlas.cpp:8345-
        /// 8362) that amplifies thin shells (extent &lt; 1 atlas-pixel) by up to
        /// 20×. Running the internal pack at a higher resolution makes every
        /// chart's pixel extents N× larger, so ceil() rounding becomes a
        /// fraction of a percent instead of multiples. Output UV2 is
        /// normalized to [0,1] regardless of internal atlas size so the user-
        /// facing resolution parameter still controls UV layout precision and
        /// the final lightmap baked by Unity is unaffected. Padding (both
        /// shell and border) is scaled by the same factor so the gap fraction
        /// in UV space stays constant. The pack budget may reduce this factor,
        /// retaining the requested resolution and proportional padding; it refuses
        /// the pack if even factor 1 exceeds the budget. Default 4 — at 256×256 user-facing
        /// resolution the internal pack runs at 1024×1024 which brings
        /// per-shell density spread from ~14× down to ~1.1×.
        /// </summary>
        public int internalOversample;

        /// <summary>
        /// Fraction of [0,1]² atlas that normalized UVs should sum to AFTER
        /// per-shell density equalisation. Bin-packing leaves slack, so
        /// total chart area below 1.0 keeps xatlas from overflowing the
        /// requested resolution and downscaling. Default 0.75 — 25% safety
        /// margin matching typical bruteForce packing efficiency on
        /// mixed-aspect chart sets. 0 disables the budget step (preserves
        /// original total UV area). Only used when normalizeTexelDensity
        /// is true.
        /// </summary>
        public float targetUvCoverage;

        /// <summary>
        /// The texel density to pack at when the charts and their padding overflow
        /// <see cref="resolution"/>: the side in pixels of an atlas the prepared charts fill to
        /// <see cref="targetUvCoverage"/> at that density (the resolution from texel density before
        /// its power-of-two rounding). Fitted to <see cref="resolution"/>, an overflowing pack has
        /// its whole layout scaled down, padding included; packed at this density instead, the
        /// padding stays <see cref="padding"/> pixels, the atlas grows to what the charts and their
        /// padding need, and <see cref="RepackResult.resolution"/> reports the power of two holding
        /// it. 0 keeps the scaled-down pack and logs it. Ignored when <see cref="texelsPerUnit"/> is set.
        /// </summary>
        public float densityResolution;

        public static RepackOptions Default => new RepackOptions
        {
            padding    = 4,
            borderPadding = 0,
            resolution = 0,
            texelsPerUnit = 0f,
            maxChartSize = 0,                 // 0 = unbounded
            bilinear   = true,
            // Snap charts to block boundaries (4×4 by default — DXT/BC
            // tile size). Stops a chart's right/bottom edge from
            // straddling a compression block edge, which otherwise eats
            // 1 texel of leak budget on every compressed lightmap.
            blockAlign = true,
            blockSize  = 4,                   // BC/ETC/DXT default; ASTC: 4/5/6/8/10/12
            bruteForce = true,
            rotateCharts = true,
            // PCA-align per chart rotates the bbox before extents are
            // measured. For repack of existing UVs (UvMesh input) it's
            // an extra mutation that shrinks pixel extents and worsens
            // Stage B ceil() amplification on thin shells. Keep off by
            // default; rotateCharts (90° placement rotation in the
            // packer) stays on for pack efficiency.
            rotateChartsToAxis = false,
            perturbStrength = 0f,             // adaptive
            normalizeTexelDensity = true,
            targetUvCoverage = 0.75f,
            reparameterizeStretchedShells = true,
            stretchThreshold = 1.5f,
            arapIterations = 50,
            postPackDensityCorrection = false,
            // Pack at 4× user-facing resolution internally. xatlas's
            // per-chart ceil(extents) Stage B amplifies sub-pixel
            // shells; running the pack at 4× resolution turns a shell
            // that was 0.25 px wide (4× amp) into 1.0 px wide (1×
            // amp). Output UVs are normalised to [0,1] via /atlasW so
            // the effective user atlas stays at opts.resolution.
            internalOversample = 4,
        };
    }

    public struct RepackResult
    {
        public bool ok;
        public uint atlasWidth;
        public uint atlasHeight;
        public uint chartCount;
        public int  shellCount;
        public int  overlapGroupCount;
        public int  conflictVertices;
        public int  orphanVertices;
        public int  orphanTriangles;
        public int  snappedVertices;
        public int  flippedShells;
        public string error;
        /// <summary>The pack stopped at a cancel request, not at a refusal or failure; <see cref="error"/> reads "cancelled".</summary>
        public bool cancelled;
        /// <summary>
        /// The atlas side in pixels the layout is laid out for: <see cref="RepackOptions.resolution"/>,
        /// or, packed at <see cref="RepackOptions.densityResolution"/>, the power of two its charts and padding need.
        /// </summary>
        public uint resolution;
    }

    public static class XatlasRepack
    {
        const string PackNotCompleted = "xatlas pack was refused or failed (see the [xatlas] log entry)";

        // The native bridge owns a single process-global atlas pointer. Keep
        // every managed xatlas session exclusive: async packing yields back
        // to the editor, so UI or API callers can otherwise destroy an atlas
        // while a background pack is still using it.
        static readonly System.Threading.SemaphoreSlim s_nativeSession = new System.Threading.SemaphoreSlim(1, 1);

        const string kSessionBusyError =
            "An xatlas repack operation is already in progress.";

        // Managed thread that last claimed the session (0 when free); only used
        // to refuse a wait that could never end because the waiter owns the lease.
        static int s_ownerThread;

        /// <summary>
        /// Claims the process-global atlas. Returns false when another repack
        /// already holds it — the public entry points report that through
        /// <see cref="RepackResult.error"/> rather than an exception, because
        /// every caller consumes the result-based contract.
        /// </summary>
        internal static bool TryAcquireNativeSession()
        {
            if (!s_nativeSession.Wait(0)) return false;
            System.Threading.Volatile.Write(ref s_ownerThread, System.Environment.CurrentManagedThreadId);
            return true;
        }

        /// <summary>Waits on a worker for mandatory repair. The editor must remain
        /// free to finish an interactive owner's asynchronous native pack.</summary>
        internal static void AcquireNativeSession(System.Threading.CancellationToken token)
        {
            s_nativeSession.Wait(token);
            System.Threading.Volatile.Write(ref s_ownerThread, System.Environment.CurrentManagedThreadId);
        }

        /// <summary>
        /// Claims the session for work that must neither fail nor silently degrade
        /// while another caller packs. A worker waits, cancellably, for the current
        /// owner. The editor thread cannot wait, because an interactive owner's
        /// asynchronous pack may need it to finish; and a thread cannot wait for a
        /// lease it acquired itself. Both report the busy session instead.
        /// </summary>
        /// <param name="purpose">Names the waiting operation in the log and in the busy error.</param>
        /// <param name="token">Cancels the wait.</param>
        /// <exception cref="System.InvalidOperationException">The session is busy and cannot be awaited on this thread.</exception>
        /// <exception cref="System.OperationCanceledException">The wait was cancelled.</exception>
        internal static void AcquireNativeSessionForRequiredWork(string purpose, System.Threading.CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (TryAcquireNativeSession()) return;
            if (UnityEditorInternal.InternalEditorUtility.CurrentThreadIsMainThread()
                || System.Threading.Volatile.Read(ref s_ownerThread) == System.Environment.CurrentManagedThreadId)
                throw new System.InvalidOperationException($"{kSessionBusyError} {purpose} cannot wait for it on this thread.");
            UvtLog.Info(UvtLog.Category.Repack, $"[Repack] {purpose} is waiting for the active xatlas session; cancellation remains available.");
            AcquireNativeSession(token);
            UvtLog.Info(UvtLog.Category.Repack, $"[Repack] {purpose} acquired the xatlas session.");
        }

        internal static void ReleaseNativeSession()
        {
            System.Threading.Volatile.Write(ref s_ownerThread, 0);
            s_nativeSession.Release();
        }

        const uint ORPHAN_CHART = uint.MaxValue;
        const long kBruteCostBudget = 500_000_000L;        // ~5-10s wall
        // Spends optional internal oversample (the highest factor under it) and bounds
        // brute-force-shaped native packs. It is not the heuristic packer's time limit.
        const long kHeuristicCostBudget = 20_000_000_000L;
        // The heuristic packer rasterises each chart once and tries a fixed number of random
        // placements per chart, so its work grows with shells × side plus the atlas pixels,
        // not shells × side² (brute force's scan). Measured on the Native~ xatlas with
        // irregular synthetic charts: 40–100 ns per unit; 3795 shells at 4096 in 1.8 s,
        // 10000 at 16384 in 19 s.
        const long kHeuristicPackBudget = 600_000_000L;    // ~30-60s wall

        /// <summary>
        /// Flip UV0 shells with negative signed area (mirrored) so all charts
        /// have positive winding before xatlas packing.
        /// Modifies uv0 array in-place. Returns number of shells flipped.
        /// </summary>
        public static int NormalizeShellWinding(Vector2[] uv0, int[] tris, List<UvShell> shells)
        {
            int flipped = 0;
            foreach (var shell in shells)
            {
                // Compute signed area
                double area = 0;
                foreach (int f in shell.faceIndices)
                {
                    int i0 = tris[f * 3], i1 = tris[f * 3 + 1], i2 = tris[f * 3 + 2];
                    if (i0 >= uv0.Length || i1 >= uv0.Length || i2 >= uv0.Length) continue;
                    area += (uv0[i1].x - uv0[i0].x) * (uv0[i2].y - uv0[i0].y)
                          - (uv0[i2].x - uv0[i0].x) * (uv0[i1].y - uv0[i0].y);
                }
                if (area >= 0) continue; // positive winding — ok

                // Shell is mirrored → flip U around AABB center
                float centerU = (shell.boundsMin.x + shell.boundsMax.x) * 0.5f;
                float twoCenter = centerU * 2f;
                foreach (int vi in shell.vertexIndices)
                {
                    if (vi >= uv0.Length) continue;
                    uv0[vi] = new Vector2(twoCenter - uv0[vi].x, uv0[vi].y);
                }
                // Update shell bounds after flip
                float oldMinX = shell.boundsMin.x, oldMaxX = shell.boundsMax.x;
                shell.boundsMin = new Vector2(twoCenter - oldMaxX, shell.boundsMin.y);
                shell.boundsMax = new Vector2(twoCenter - oldMinX, shell.boundsMax.y);
                flipped++;
            }
            return flipped;
        }

        /// <summary>
        /// Run HardEdgeShellAnalyzer and emit a one-line summary + up to 10
        /// per-shell rows for shells that would split into ≥2 sub-components
        /// with ≥2 faces each (user rule: don't cut if the outcome is just
        /// unstitching one face from the rest). Pure logging — the result is
        /// not yet applied to faceShellIds. Threshold 45° matches the
        /// classic "smoothing-group / hard-edge" cutoff used by DCC tools.
        /// </summary>
        static void LogHardEdgeAnalysis(List<UvShell> shells, int[] tris, Vector3[] positions, string meshLabel)
        {
            var r = HardEdgeShellAnalyzer.Analyze(shells, tris, positions, angleThresholdDeg: 45f, minSubshellFaces: 2);
            if (r.shellsSplittable == 0)
            {
                if (r.shellsWithHardEdges > 0)
                    UvtLog.Verbose(UvtLog.Category.Repack,
                        $"[HardEdgeAnalysis] '{meshLabel}': {r.shellsWithHardEdges}/{r.totalShellsAnalyzed} shells contain hard edges but none would split into ≥2 chunks — nothing to cut.");
                return;
            }
            UvtLog.Info(UvtLog.Category.Repack,
                $"[HardEdgeAnalysis] '{meshLabel}': {r.shellsSplittable}/{r.totalShellsAnalyzed} shell(s) would split into ≥2 sub-components on hard edges (45°). " +
                $"({r.shellsWithHardEdges} shells contain at least one hard edge.)");
            int n = Mathf.Min(r.splittable.Count, 10);
            for (int i = 0; i < n; i++)
            {
                var info = r.splittable[i];
                UvtLog.Verbose(UvtLog.Category.Repack,
                    $"[HardEdgeAnalysis]   shell #{info.shellId}: {info.eligibleComponents} eligible sub-components (raw {info.totalComponents}, {info.hardEdgeCount} hard edge pairs)");
            }
            if (r.splittable.Count > n)
                UvtLog.Verbose(UvtLog.Category.Repack,
                    $"[HardEdgeAnalysis]   …and {r.splittable.Count - n} more.");
        }

        /// <summary>
        /// Sum of signed UV2 triangle areas across the mesh. uv2 is in [0,1]
        /// so the result equals the atlas utilization fraction (1.0 == 100%
        /// of the atlas covered by charts; bin-packing typically lands at
        /// 0.55–0.85 depending on chart shape mix and packer mode).
        /// </summary>
        internal static double ComputeUv2CoverageFraction(Vector2[] uv2, int[] tris)
        {
            if (uv2 == null || tris == null) return 0.0;
            double sum = 0.0;
            int triCount = tris.Length / 3;
            int uvLen = uv2.Length;
            for (int f = 0; f < triCount; f++)
            {
                int t = f * 3;
                int i0 = tris[t], i1 = tris[t + 1], i2 = tris[t + 2];
                if ((uint)i0 >= (uint)uvLen || (uint)i1 >= (uint)uvLen || (uint)i2 >= (uint)uvLen) continue;
                Vector2 a = uv2[i0], b = uv2[i1], c = uv2[i2];
                sum += Math.Abs((double)(b.x - a.x) * (c.y - a.y) - (double)(c.x - a.x) * (b.y - a.y)) * 0.5;
            }
            return sum;
        }

        /// <summary>
        /// Logs the share of [0,1]² the UV2 triangles cover. Their summed area can pass the whole
        /// square only where triangles lie on one another, which a lightmap bakes as one texel.
        /// </summary>
        static void LogAtlasUtilization(string prefix, string meshLabel, double coverage, int shellCount)
        {
            string line = $"{prefix}: {coverage * 100.0:F1}% of [0,1]² covered ({shellCount} shells)";
            if (coverage > 1.001)
                UvtLog.Warn(UvtLog.Category.Repack, line + $" — over 100%, so {meshLabel} has UV2 triangles on one another and they share lightmap texels.");
            else
                UvtLog.Info(UvtLog.Category.Repack, line);
        }

        /// <summary>
        /// Per-shell post-xatlas UV2 density diagnostic. Groups output UV2 by
        /// original UV0 shell (via shells[].faceIndices) and logs au2/a3
        /// distribution. If TexelDensityNormalizer made input shell densities
        /// uniform but post-pack densities still vary, xatlas internally
        /// rescaled charts — which means the upstream density correction was
        /// thrown away by the pack step.
        /// </summary>
        static void LogPostPackDensity(
            Vector2[] uv2, int[] tris, Vector3[] positions,
            List<UvShell> shells, string meshLabel)
        {
            if (uv2 == null || tris == null || positions == null || shells == null) return;
            int uvLen = uv2.Length;
            int posLen = positions.Length;
            int n = shells.Count;
            if (n == 0) return;

            double dMin = double.MaxValue, dMax = 0.0, dSum = 0.0;
            int dCount = 0;
            double minRatio = double.MaxValue, maxRatio = 0.0;
            int shellIdMin = -1, shellIdMax = -1;
            for (int si = 0; si < n; si++)
            {
                var shell = shells[si];
                if (shell?.faceIndices == null) continue;
                double a3 = 0.0, au = 0.0;
                foreach (int f in shell.faceIndices)
                {
                    int t = f * 3;
                    if ((uint)(t + 2) >= (uint)tris.Length) continue;
                    int i0 = tris[t], i1 = tris[t + 1], i2 = tris[t + 2];
                    if ((uint)i0 >= (uint)posLen || (uint)i1 >= (uint)posLen || (uint)i2 >= (uint)posLen) continue;
                    if ((uint)i0 >= (uint)uvLen || (uint)i1 >= (uint)uvLen || (uint)i2 >= (uint)uvLen) continue;
                    Vector3 p0 = positions[i0], p1 = positions[i1], p2 = positions[i2];
                    a3 += Vector3.Cross(p1 - p0, p2 - p0).magnitude * 0.5;
                    Vector2 a = uv2[i0], b = uv2[i1], c = uv2[i2];
                    au += Math.Abs((double)(b.x - a.x) * (c.y - a.y) - (double)(c.x - a.x) * (b.y - a.y)) * 0.5;
                }
                if (a3 < 1e-12 || au < 1e-12) continue;
                double d = au / a3;
                if (d < dMin) { dMin = d; shellIdMin = si; }
                if (d > dMax) { dMax = d; shellIdMax = si; }
                dSum += d;
                dCount++;
            }

            if (dCount == 0) return;
            double dMean = dSum / dCount;
            double ratio = (dMin > 1e-30) ? dMax / dMin : 0.0;

            // Spread density across shells around the mean — a few outliers
            // can swamp maxRatio, so also report how the bulk behaves.
            int withinTenPct = 0;
            for (int si = 0; si < n; si++)
            {
                var shell = shells[si];
                if (shell?.faceIndices == null) continue;
                double a3 = 0.0, au = 0.0;
                foreach (int f in shell.faceIndices)
                {
                    int t = f * 3;
                    if ((uint)(t + 2) >= (uint)tris.Length) continue;
                    int i0 = tris[t], i1 = tris[t + 1], i2 = tris[t + 2];
                    if ((uint)i0 >= (uint)posLen || (uint)i1 >= (uint)posLen || (uint)i2 >= (uint)posLen) continue;
                    if ((uint)i0 >= (uint)uvLen || (uint)i1 >= (uint)uvLen || (uint)i2 >= (uint)uvLen) continue;
                    Vector3 p0 = positions[i0], p1 = positions[i1], p2 = positions[i2];
                    a3 += Vector3.Cross(p1 - p0, p2 - p0).magnitude * 0.5;
                    Vector2 a = uv2[i0], b = uv2[i1], c = uv2[i2];
                    au += Math.Abs((double)(b.x - a.x) * (c.y - a.y) - (double)(c.x - a.x) * (b.y - a.y)) * 0.5;
                }
                if (a3 < 1e-12 || au < 1e-12) continue;
                double d = au / a3;
                if (Math.Abs(d - dMean) <= 0.10 * dMean) withinTenPct++;
            }

            UvtLog.Info(UvtLog.Category.Repack,
                $"[Density:postUV2] '{meshLabel}' shells={dCount} | au2/a3: min={dMin:G3}(shell#{shellIdMin}) max={dMax:G3}(shell#{shellIdMax}) mean={dMean:G3} maxRatio={ratio:F2}x | within±10%: {withinTenPct}/{dCount}");
        }

        /// <summary>
        /// Shrink-only post-pack density correction. After xatlas packs charts
        /// into the atlas its internal ceil(extents) stretch (xatlas.cpp:8345-
        /// 8362) amplifies thin/anisotropic shells more than fat ones, breaking
        /// the uniform density we set up in TexelDensityNormalizer. This pass
        /// measures per-shell au2/a3 and shrinks shells whose density is above
        /// the median toward it. Each packed xatlas chart is shrunk around its
        /// own UV2 centroid. That keeps it inside its bounding box, but not
        /// inside its own footprint: a concave chart (a U-shaped frame face)
        /// pulls its inner edges into the hole xatlas filled with other charts.
        /// So a shrink is kept only where every moved triangle stays at least
        /// the pack padding (the margin given) from the charts around
        /// it, or no closer than it already was; otherwise a smaller shrink is
        /// tried, then none. The atlas ends up with some gaps where shrunk
        /// shells used to be; this trades coverage for density uniformity,
        /// which is the correct trade for lightmap bake quality.
        /// </summary>
        static int ApplyPostPackDensityCorrection(
            Vector2[] uv2, int[] tris, Vector3[] positions,
            List<UvShell> shells, uint[] vertexChartIds, string meshLabel)
            => ApplyPostPackDensityCorrectionToTarget(uv2, tris, positions, shells,
                vertexChartIds, meshLabel, 0d, 0f);

        /// <summary>The fewest lightmap pixels the density correction leaves a chart's side: a shrink stops
        /// there, so a small chart xatlas packed at a few pixels is not taken back to a speck no texel
        /// lands in (Hatchback: 442 sub-pixel shells after the correction). A chart with a side already at
        /// it or under it is left as packed, never grown.</summary>
        internal const float MinCorrectedChartPixels = 2f;

        /// <summary>A side of <see cref="MinCorrectedChartPixels"/> in UV of an atlas of the given pixels, as it
        /// stands before the border inset (<paramref name="borderPx"/>) scales the layout down.</summary>
        internal static Vector2 MinCorrectedChartUv(uint widthPx, uint heightPx, uint borderPx)
            => new Vector2(MinCorrectedSide(widthPx, borderPx), MinCorrectedSide(heightPx, borderPx));

        static float MinCorrectedSide(uint sidePx, uint borderPx)
        {
            if (sidePx == 0) return 0f;
            float inset = 1f - 2f * borderPx / sidePx; // as ApplyBorderInset scales the UV; none when it would not apply
            return MinCorrectedChartPixels / sidePx / (inset > 0f ? inset : 1f);
        }

        /// <summary>The pack padding as a UV distance: what a post-pack edit must leave between charts.
        /// The padding and the atlas are the internal (oversampled) ones xatlas packed with; the
        /// output UV is divided by the atlas width in x and its height in y, so a single margin
        /// is the padding over the shorter side.</summary>
        static float PackPaddingInUv(uint internalPad, uint atlasWidth, uint atlasHeight)
        {
            uint side = Math.Min(atlasWidth, atlasHeight);
            return side > 0 ? internalPad / (float)side : 0f;
        }

        static double[] MeasurePostPackDensities(Vector2[] uv2, int[] tris, Vector3[] positions,
            List<UvShell> shells, out double[] worldAreas)
        {
            var density = new double[shells.Count];
            worldAreas = new double[shells.Count];
            for (int si = 0; si < shells.Count; ++si)
            {
                if (shells[si]?.faceIndices == null) continue;
                double world = 0, area = 0;
                foreach (int f in shells[si].faceIndices)
                {
                    int t = f * 3;
                    if ((uint)(t + 2) >= (uint)tris.Length) continue;
                    int a = tris[t], b = tris[t + 1], c = tris[t + 2];
                    if ((uint)a >= (uint)positions.Length || (uint)b >= (uint)positions.Length || (uint)c >= (uint)positions.Length ||
                        (uint)a >= (uint)uv2.Length || (uint)b >= (uint)uv2.Length || (uint)c >= (uint)uv2.Length) continue;
                    world += Vector3.Cross(positions[b] - positions[a], positions[c] - positions[a]).magnitude * .5;
                    area += Math.Abs((double)(uv2[b].x - uv2[a].x) * (uv2[c].y - uv2[a].y) -
                        (double)(uv2[c].x - uv2[a].x) * (uv2[b].y - uv2[a].y)) * .5;
                }
                if (world >= 1e-12 && area >= 1e-12)
                {
                    density[si] = area / world;
                    worldAreas[si] = world;
                }
            }
            return density;
        }

        static int ApplyPostPackDensityCorrectionToTarget(Vector2[] uv2, int[] tris, Vector3[] positions,
            List<UvShell> shells, uint[] vertexChartIds, string meshLabel, double sharedDensity, float margin,
            UvChartClearance clearance = null, int clearanceLayer = 0, Vector2 minChartUv = default)
        {
            if (uv2 == null || tris == null || positions == null || shells == null ||
                vertexChartIds == null || vertexChartIds.Length < uv2.Length) return 0;
            if (shells.Count == 0) return 0;

            var densArr = MeasurePostPackDensities(uv2, tris, positions, shells, out _);
            var validShells = new List<int>(shells.Count);
            for (int si = 0; si < shells.Count; si++)
            {
                if (densArr[si] > 0 && IsFiniteD(densArr[si])) validShells.Add(si);
            }

            if (validShells.Count == 0) return 0;
            double targetDensity = PostPackTargetDensity(densArr, validShells, sharedDensity);
            if (targetDensity < 1e-12) return 0;

            int modified = 0, limited = 0, blocked = 0, floored = 0;
            double appliedScaleMin = 1.0, appliedScaleMax = 1.0;
            foreach (int si in validShells)
            {
                if (!TryPostPackShrinkScale(uv2.Length, shells[si], vertexChartIds, densArr[si], targetDensity,
                        out float scale, out var chartVertices)) continue;
                clearance ??= new UvChartClearance(uv2, tris);
                var applied = ShrinkPostPackCharts(uv2, chartVertices, scale, clearance, clearanceLayer, margin, minChartUv);
                floored += applied.floored;
                blocked += applied.blocked;
                limited += applied.limited;
                if (applied.minScale >= 1f) continue;
                appliedScaleMin = Math.Min(appliedScaleMin, applied.minScale);
                appliedScaleMax = modified == 0 ? applied.maxScale : Math.Max(appliedScaleMax, applied.maxScale);
                modified++;
            }

            UvtLog.Info(UvtLog.Category.Repack,
                $"[Density:correction] '{meshLabel}' shrunk {modified}/{validShells.Count} over-dense shells toward median={targetDensity:G3} | applied scale: min={appliedScaleMin:F3} max={appliedScaleMax:F3}" +
                $" | kept clear of neighbours: {limited} chart(s) shrunk less, {blocked} left as packed" +
                (floored > 0 ? $" | {floored} chart(s) shrunk less or not at all by the {MinCorrectedChartPixels:0} px floor" : ""));
            return modified;
        }

        // The shared target when there is one, else the median: robust to a handful of
        // extreme outliers (degenerate L²=1000 shells) that would skew the mean.
        static double PostPackTargetDensity(double[] densities, List<int> validShells, double sharedDensity)
        {
            if (sharedDensity > 0 && IsFiniteD(sharedDensity)) return sharedDensity;
            var sorted = new List<double>(validShells.Count);
            foreach (int si in validShells) sorted.Add(densities[si]);
            sorted.Sort();
            return sorted[sorted.Count / 2];
        }

        static bool TryPostPackShrinkScale(int uvLen, UvShell shell, uint[] vertexChartIds,
            double density, double targetDensity, out float scale, out Dictionary<uint, List<int>> chartVertices)
        {
            chartVertices = null;
            scale = 0;
            if (density <= targetDensity * 1.05) return false; // within 5% of target — leave alone

            // Bring density down to target. au2 scales with scale²;
            // density_new = (au2 * scale²) / a3 = density * scale² = target
            // → scale = sqrt(target / density). Shrink only.
            double scaleD = Math.Sqrt(targetDensity / density);
            if (!IsFiniteD(scaleD) || scaleD <= 0.0) return false;
            if (scaleD >= 0.999) return false; // basically no-op
            scale = (float)scaleD;
            if (shell.vertexIndices == null || shell.vertexIndices.Count == 0) return false;
            chartVertices = GroupPostPackCharts(shell, vertexChartIds, uvLen);
            return chartVertices != null;
        }

        static Dictionary<uint, List<int>> GroupPostPackCharts(UvShell shell, uint[] vertexChartIds, int uvLen)
        {
            // A shell may contain several separately packed xatlas charts.
            // Contract each chart independently; a shell-wide centroid
            // could translate separated charts through occupied space.
            var chartVertices = new Dictionary<uint, List<int>>();
            foreach (int v in shell.vertexIndices)
            {
                int idx = v;
                if ((uint)idx >= (uint)uvLen) continue;
                uint chartId = vertexChartIds[idx];
                if (chartId == ORPHAN_CHART) return null;
                if (!chartVertices.TryGetValue(chartId, out var vertices))
                {
                    vertices = new List<int>();
                    chartVertices.Add(chartId, vertices);
                }
                vertices.Add(idx);
            }
            // Without a chart ID there is no packed region whose bounds we
            // can preserve, so leave the complete shell unchanged.
            return chartVertices.Count == 0 ? null : chartVertices;
        }

        /// <summary>Shrinks each chart around its own centroid by <paramref name="scale"/>, or by
        /// a quarter or half as much where the full shrink would bring it closer to a neighbour
        /// than <paramref name="margin"/>; a chart no shrink keeps clear stays as packed. No side of a chart
        /// is taken under <paramref name="minChartUv"/> (zero: no floor); a chart with a side at it or under it stays as packed.</summary>
        static (float minScale, float maxScale, int limited, int blocked, int floored) ShrinkPostPackCharts(
            Vector2[] uv2, Dictionary<uint, List<int>> chartVertices, float scale,
            UvChartClearance clearance, int clearanceLayer, float margin, Vector2 minChartUv = default)
        {
            float minScale = 1f, maxScale = 0f;
            int limited = 0, blocked = 0, floored = 0;
            foreach (var pair in chartVertices)
            {
                var vertices = pair.Value;
                Vector2 c = Vector2.zero;
                foreach (int idx in vertices) c += uv2[idx];
                c /= vertices.Count;
                float chartScale = Math.Max(scale, ChartScaleFloor(uv2, vertices, minChartUv));
                if (chartScale > scale) ++floored;
                if (chartScale >= 0.999f) continue; // at the floor already: stays as packed
                float applied = ShrinkChartClear(uv2, vertices, c, chartScale, clearance, clearanceLayer, margin);
                if (applied >= 1f) { ++blocked; continue; }
                if (applied > chartScale) ++limited;
                minScale = Math.Min(minScale, applied);
                maxScale = Math.Max(maxScale, applied);
            }
            return (minScale, Math.Max(minScale, maxScale), limited, blocked, floored);
        }

        /// <summary>The smallest scale that keeps every side of a chart at <paramref name="minUv"/> or over:
        /// 1 when a side is at it or under it already (the chart stays as packed). 0 when there is no floor.</summary>
        internal static float ChartScaleFloor(Vector2[] uv2, List<int> vertices, Vector2 minUv)
        {
            if (minUv.x <= 0f && minUv.y <= 0f) return 0f;
            float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
            foreach (int idx in vertices)
            {
                var p = uv2[idx];
                if (p.x < minX) minX = p.x;
                if (p.x > maxX) maxX = p.x;
                if (p.y < minY) minY = p.y;
                if (p.y > maxY) maxY = p.y;
            }
            float floor = 0f, w = maxX - minX, h = maxY - minY;
            // A side at the floor or under it holds the chart as packed: a shrink would only take it further down.
            if (minUv.x > 0f) floor = Math.Max(floor, w > minUv.x ? minUv.x / w : 1f);
            if (minUv.y > 0f) floor = Math.Max(floor, h > minUv.y ? minUv.y / h : 1f);
            return floor;
        }

        // The full shrink, else half of it, else a quarter: the first that keeps the chart clear.
        // Answers the scale applied, 1 when none was.
        static float ShrinkChartClear(Vector2[] uv2, List<int> vertices, Vector2 centroid, float scale,
            UvChartClearance clearance, int clearanceLayer, float margin)
        {
            var proposed = new Vector2[vertices.Count];
            for (int attempt = 0; attempt < 3; ++attempt)
            {
                float trial = 1f - (1f - scale) / (1 << attempt);
                for (int i = 0; i < vertices.Count; ++i)
                    proposed[i] = centroid + (uv2[vertices[i]] - centroid) * trial;
                if (clearance.TryMove(clearanceLayer, vertices, proposed, margin)) return trial;
            }
            return 1f;
        }

        static bool IsFiniteD(double x) => !(double.IsNaN(x) || double.IsInfinity(x));

        /// <summary>
        /// Estimate per-shell density amplification that xatlas will apply
        /// in Stage B (xatlas.cpp:8345-8362), BEFORE handing UVs to xatlas.
        /// Stage B does <c>texcoord *= ceil(extent)/extent</c> per axis per
        /// chart, so a shell with sub-pixel extent gets a multiplicative
        /// boost = <c>ceil(ext_x)/ext_x × ceil(ext_y)/ext_y</c> on its UV
        /// area (and therefore on its lightmap density).
        ///
        /// For UvMesh input the per-chart scale collapses to <c>tpu</c>
        /// (since <c>surfaceArea == parametricArea</c>). xatlas estimates
        /// <c>tpu = sqrt(internalRes² / (meshArea/0.75))</c> when
        /// <c>texelsPerUnit == 0</c>. We compute the same estimate here so
        /// the prediction matches what xatlas will see internally.
        ///
        /// Logs the worst-offender shells (boost > 1.5×) at Info level so
        /// the user can see whether a problematic spread is coming from
        /// Stage B or from elsewhere in the pipeline.
        /// </summary>
        static void LogStageBRisk(
            float[] uvFlat, List<UvShell> shells, int[] tris,
            uint internalRes, float texelsPerUnit, string meshLabel, string stageLabel)
        {
            if (uvFlat == null || shells == null || tris == null) return;
            int vertCount = uvFlat.Length / 2;

            // Estimate tpu the way xatlas does (xatlas.cpp:8295-8306) when
            // texelsPerUnit == 0: from total parametric area and 0.75 target.
            float tpu = texelsPerUnit;
            if (!(tpu > 0f))
            {
                double sumUv = UvArea(uvFlat, tris);
                if (sumUv < 1e-12 || internalRes == 0) return;
                double texelCount = Math.Max(1.0, sumUv / 0.75);
                tpu = (float)Math.Sqrt((double)internalRes * internalRes / texelCount);
            }

            int n = shells.Count;
            int subPixelShells = 0;
            int badShells = 0;       // boostArea > 1.5
            int severeShells = 0;    // boostArea > 3.0
            double maxBoostArea = 1.0;
            int worstIdx = -1;
            float worstExtX = 0f, worstExtY = 0f, worstBoostX = 1f, worstBoostY = 1f;

            // Track top 5 worst for the log
            var top = new (int idx, double area, float ex, float ey, float bx, float by)[5];
            int topCount = 0;

            for (int si = 0; si < n; si++)
            {
                var shell = shells[si];
                if (shell?.vertexIndices == null || shell.vertexIndices.Count == 0) continue;
                float minX = float.PositiveInfinity, minY = float.PositiveInfinity;
                float maxX = float.NegativeInfinity, maxY = float.NegativeInfinity;
                foreach (int vi in shell.vertexIndices)
                {
                    if ((uint)vi >= (uint)vertCount) continue;
                    float u = uvFlat[vi * 2], v = uvFlat[vi * 2 + 1];
                    if (u < minX) minX = u; if (u > maxX) maxX = u;
                    if (v < minY) minY = v; if (v > maxY) maxY = v;
                }
                if (!(maxX > minX) || !(maxY > minY)) continue;
                float extX = (maxX - minX) * tpu;
                float extY = (maxY - minY) * tpu;
                if (extX <= 0f || extY <= 0f) continue;
                float boostX = Mathf.Ceil(extX) / extX;
                float boostY = Mathf.Ceil(extY) / extY;
                double boostArea = boostX * boostY;

                if (extX < 1f || extY < 1f) subPixelShells++;
                if (boostArea > 1.5) badShells++;
                if (boostArea > 3.0) severeShells++;
                if (boostArea > maxBoostArea)
                {
                    maxBoostArea = boostArea;
                    worstIdx = si;
                    worstExtX = extX; worstExtY = extY;
                    worstBoostX = boostX; worstBoostY = boostY;
                }

                // Insertion sort top-5
                if (topCount < 5 || boostArea > top[topCount - 1].area)
                {
                    int insertAt = topCount;
                    while (insertAt > 0 && top[insertAt - 1].area < boostArea) insertAt--;
                    if (topCount < 5) topCount++;
                    for (int j = topCount - 1; j > insertAt; j--) top[j] = top[j - 1];
                    if (insertAt < 5) top[insertAt] = (si, boostArea, extX, extY, boostX, boostY);
                }
            }

            UvtLog.Info(UvtLog.Category.Repack,
                $"[DensityRisk:{stageLabel}] '{meshLabel}' tpu≈{tpu:F1} | shells={n} subPixel={subPixelShells} boost>1.5×={badShells} boost>3×={severeShells} | worst: shell#{worstIdx} extent={worstExtX:F2}×{worstExtY:F2}px boost={worstBoostX:F2}×{worstBoostY:F2} areaBoost={maxBoostArea:F2}×");

            for (int i = 0; i < topCount && i < 5; i++)
            {
                if (top[i].area <= 1.5) break;
                UvtLog.Verbose(UvtLog.Category.Repack,
                    $"[DensityRisk:{stageLabel}]   #{top[i].idx} extent={top[i].ex:F2}×{top[i].ey:F2}px boost={top[i].bx:F2}×{top[i].by:F2} areaBoost={top[i].area:F2}×");
            }
        }

        /// <summary>The UV area of the triangles of a flattened UV array.</summary>
        static double UvArea(float[] uvFlat, int[] tris)
        {
            int vertCount = uvFlat.Length / 2;
            double sum = 0.0;
            for (int t = 0; t + 2 < tris.Length; t += 3)
            {
                int i0 = tris[t], i1 = tris[t + 1], i2 = tris[t + 2];
                if ((uint)i0 >= (uint)vertCount || (uint)i1 >= (uint)vertCount || (uint)i2 >= (uint)vertCount) continue;
                double ax = uvFlat[i0 * 2], ay = uvFlat[i0 * 2 + 1];
                double bx = uvFlat[i1 * 2], by = uvFlat[i1 * 2 + 1];
                double cx = uvFlat[i2 * 2], cy = uvFlat[i2 * 2 + 1];
                sum += Math.Abs((bx - ax) * (cy - ay) - (cx - ax) * (by - ay)) * 0.5;
            }
            return sum;
        }

        /// <summary>
        /// Packs the charts fitted to the internal resolution, at xatlas's 75% estimate. A pack whose
        /// charts and padding overflow the requested resolution has the whole layout scaled down,
        /// padding included, once its UVs are normalized by the packed atlas. With
        /// <see cref="RepackOptions.densityResolution"/> such a pack runs again at the requested
        /// texel density (the charts' pixel area is <c>targetUvCoverage × densityResolution²</c>,
        /// oversampled) and with no resolution: xatlas bounds its atlas only when given both, and
        /// then clamps charts and spills them into more atlases, so this atlas grows to what the
        /// charts and their padding need. The retry is never denser than the first pack, so its
        /// atlas stays within the one already allocated, and is skipped when that density needs
        /// more than the resolution limit or the pack is past the safety budget. Without the
        /// retry the overflow is logged. A pack that fits is left as it is. Returns whether the
        /// pack completed and the atlas side in pixels its padding holds at.
        /// </summary>
        static async Task<(bool packed, uint resolution)> PackFitted(PackFn packFn, string label, string name,
            RepackOptions opts, int shellCount, uint internalRes, int oversample, uint internalPad, double uvArea)
        {
            int bilinear = opts.bilinear ? 1 : 0, blockAlign = opts.blockAlign ? 1 : 0, bruteForce = opts.bruteForce ? 1 : 0;
            int rotate = opts.rotateCharts ? 1 : 0, toAxis = opts.rotateChartsToAxis ? 1 : 0;
            if (!await packFn(label, shellCount, internalRes, oversample, opts.maxChartSize, internalPad,
                    opts.texelsPerUnit, internalRes, bilinear, blockAlign, bruteForce, rotate, toAxis, true))
                return (false, 0u);
            oversample = Math.Max(1, oversample);
            double side = Math.Max(XatlasNative.xatlasGetAtlasWidth(), XatlasNative.xatlasGetAtlasHeight()) / (double)oversample;
            // A pack that fits ends within the requested side; well past it, padding is lost.
            if (opts.resolution == 0 || side <= opts.resolution * 1.01) return (true, opts.resolution);
            string overflow = $"[xatlas] '{name}': fitted to the {opts.resolution} px atlas, the charts with {opts.padding} px padding take {side:F0} px";
            string scaled = $"; the layout is scaled ×{opts.resolution / side:F2}, so its padding is {opts.padding * opts.resolution / side:F2} px.";
            if (!(opts.densityResolution > 0f) || opts.texelsPerUnit > 0f || !(uvArea > 0.0))
            {
                UvtLog.Warn(UvtLog.Category.Repack, overflow + scaled + " Raise the resolution, lower the padding or take the resolution from texel density.");
                return (true, opts.resolution);
            }
            // The density's own side is past the resolution only where the resolution stops at its limit.
            if (opts.densityResolution > opts.resolution)
            {
                UvtLog.Warn(UvtLog.Category.Repack, overflow + scaled + $" The requested texel density needs over {opts.resolution} px; lower it or the padding.");
                return (true, opts.resolution);
            }
            // Never denser than the pack just made, so the atlas the retry grows to stays within
            // the one already allocated, which budgets it.
            double coverage = opts.targetUvCoverage > 0f ? opts.targetUvCoverage : 1.0;
            double requested = opts.densityResolution * oversample * Math.Sqrt(coverage / uvArea);
            float texelsPerUnit = (float)Math.Min(requested, FittedTexelsPerUnit(internalRes, internalPad, uvArea));
            // The cap binds only with a coverage other than xatlas's 75% or density normalization off.
            string density = texelsPerUnit < requested * 0.999
                ? $"×{texelsPerUnit / requested:F2} of the requested texel density, the fitted pack's"
                : "the requested texel density";
            uint packedSide = (uint)Math.Min(uint.MaxValue, Math.Ceiling(side * oversample));
            if (PackOverBudget(shellCount, packedSide))
            {
                UvtLog.Warn(UvtLog.Category.Repack, overflow + scaled + $" Packing them again at {density} is past the safety budget ({shellCount} shells × {packedSide}² atlas); lower the density or the padding.");
                return (true, opts.resolution);
            }
            if (texelsPerUnit < requested * 0.999)
                UvtLog.Warn(UvtLog.Category.Repack, overflow + $"; packing them at {density} instead: no denser than the pack the budget was measured on.");
            else UvtLog.Info(UvtLog.Category.Repack, overflow + "; packing them at the requested texel density instead.");
            // The charts are packed again as they are: computing them again appends copies.
            if (!await packFn(label, shellCount, packedSide, oversample, opts.maxChartSize, internalPad,
                    texelsPerUnit, 0u, bilinear, blockAlign, bruteForce, rotate, toAxis, false))
                return (false, 0u);
            double width = XatlasNative.xatlasGetAtlasWidth() / (double)oversample, height = XatlasNative.xatlasGetAtlasHeight() / (double)oversample;
            side = Math.Max(width, height);
            uint resolution = MeshAreaHelper.PowerOfTwoResolution(side);
            UvtLog.Info(UvtLog.Category.Repack,
                $"[xatlas] '{name}': at {density} with {opts.padding} px padding the charts take {width:F0}×{height:F0} px; atlas {resolution} px.");
            if (side > resolution)
                UvtLog.Warn(UvtLog.Category.Repack,
                    $"[xatlas] '{name}': past the {resolution} px limit the layout is scaled ×{resolution / side:F2}, so its padding is {opts.padding * resolution / side:F2} px. Lower the texel density or the padding.");
            return (true, resolution);
        }

        /// <summary>
        /// A pack's precision work, shells × side² (saturating): brute force's scan, and the
        /// measure that spends internal oversample (<see cref="kHeuristicCostBudget"/>).
        /// </summary>
        static long ComputePackCost(int shellCount, uint internalRes)
        {
            long shells = Math.Max(0, shellCount);
            long res = internalRes;
            if (res != 0 && shells > long.MaxValue / res)
                return long.MaxValue;

            long shellPixels = shells * res;
            if (res != 0 && shellPixels > long.MaxValue / res)
                return long.MaxValue;

            return shellPixels * res;
        }

        /// <summary>The heuristic packer's work, shells × side + side² (saturating); see
        /// <see cref="kHeuristicPackBudget"/>.</summary>
        static long ComputeHeuristicPackCost(int shellCount, uint internalRes)
        {
            long res = internalRes;
            long units = Math.Max(0, shellCount) + res;
            if (res != 0 && units > long.MaxValue / res)
                return long.MaxValue;
            return units * res;
        }

        /// <summary>
        /// The texels per unit xatlas estimates for a pack fitted to <paramref name="internalRes"/>
        /// (xatlas.cpp:8250-8266): the side with padding over the root of the UV area at 75% fill,
        /// that texel count at least 1, so a UV area under 0.75 does not raise it.
        /// </summary>
        internal static double FittedTexelsPerUnit(uint internalRes, uint internalPad, double uvArea)
            => (internalRes + 2.0 * internalPad) / Math.Sqrt(Math.Max(1.0, uvArea / 0.75));

        /// <summary>Whether <see cref="RunPackCancelableAsync"/> refuses a pack: past the precision budget and its heuristic work past its own.</summary>
        static bool PackOverBudget(int shellCount, uint internalRes)
            => ComputePackCost(shellCount, internalRes) > kHeuristicCostBudget
                && ComputeHeuristicPackCost(shellCount, internalRes) > kHeuristicPackBudget;

        static bool TryResolveInternalPackDimensions(
            RepackOptions opts, out int oversample, out uint resolution, out uint padding)
        {
            oversample = opts.internalOversample > 0 ? opts.internalOversample : 1;
            ulong resolvedResolution = (ulong)opts.resolution * (uint)oversample;
            ulong resolvedPadding = (ulong)opts.padding * (uint)oversample;
            if (resolvedResolution > uint.MaxValue || resolvedPadding > uint.MaxValue)
            {
                resolution = 0;
                padding = 0;
                return false;
            }

            resolution = (uint)resolvedResolution;
            padding = (uint)resolvedPadding;
            return true;
        }

        static bool TryResolveBudgetedPackDimensions(RepackOptions opts, int shellCount,
            out int oversample, out uint resolution, out uint padding, out string error)
        {
            error = null;
            if (!TryResolveInternalPackDimensions(opts, out oversample, out resolution, out padding))
            {
                error = "atlas resolution or padding is too large for the internal oversample";
                return false;
            }
            int requestedOversample = oversample;
            // Keep the requested atlas resolution and proportional pixel gaps.
            // Only optional internal precision can shrink to fit the work budget.
            if (oversample > 1 && ComputePackCost(shellCount, resolution) > kHeuristicCostBudget)
            {
                int low = 1, high = oversample;
                while (low < high)
                {
                    int candidate = low + (high - low + 1) / 2;
                    if (ComputePackCost(shellCount, opts.resolution * (uint)candidate) <= kHeuristicCostBudget)
                        low = candidate;
                    else high = candidate - 1;
                }
                oversample = low;
                resolution = opts.resolution * (uint)oversample;
                padding = opts.padding * (uint)oversample;
            }
            // Past the precision budget even at factor 1, brute force is off, so the pack
            // is heuristic: refuse only when the heuristic packer's own work is too large.
            long cost = ComputeHeuristicPackCost(shellCount, resolution);
            if (ComputePackCost(shellCount, resolution) > kHeuristicCostBudget && cost > kHeuristicPackBudget)
            {
                error = $"heuristic pack cost {cost / 1_000_000L}M exceeds the {kHeuristicPackBudget / 1_000_000L}M safety budget even at internal oversample 1; lower atlas resolution (requested {opts.resolution}, {shellCount} shells)";
                return false;
            }
            if (oversample != requestedOversample)
                UvtLog.Warn(UvtLog.Category.Repack,
                    $"[xatlas] Internal oversample reduced {requestedOversample}→{oversample} to fit the safety budget; requested atlas resolution {opts.resolution} and proportional padding retained ({shellCount} shells, internal {resolution})");
            return true;
        }

        static int ResolvePackBruteForce(
            int bruteForce, int internalOversample, int shellCount, uint internalRes,
            out string disabledReason)
        {
            disabledReason = null;
            if (bruteForce == 0) return 0;

            int oversample = internalOversample > 0 ? internalOversample : 1;
            long packCost = ComputePackCost(shellCount, internalRes);

            if (oversample > 1)
            {
                disabledReason =
                    $"internal oversample {oversample}× uses heuristic pack — cost {packCost / 1_000_000L}M ops ({shellCount} shells × {internalRes}² atlas)";
                return 0;
            }

            if (packCost > kBruteCostBudget)
            {
                disabledReason =
                    $"cost {packCost / 1_000_000L}M ops ({shellCount} shells × {internalRes}² atlas) would exceed {kBruteCostBudget / 1_000_000L}M budget";
                return 0;
            }

            return bruteForce;
        }

        static bool RunPackCancelable(
            string label, int shellCount, uint internalRes, int internalOversample,
            int maxChartSize, uint padding, float texelsPerUnit, uint resolution,
            int bilinear, int blockAlign, int bruteForce,
            int rotateCharts, int rotateChartsToAxis, bool computeCharts = true)
        {
            // Synchronous wrapper used by headless callers (tests). The
            // interactive UI path uses RunPackCancelableAsync via
            // RepackMultiAsync so the editor main thread can repaint while
            // xatlas's native pack runs in the background.
            return RunPackCancelableAsync(
                label, shellCount, internalRes, internalOversample,
                maxChartSize, padding, texelsPerUnit, resolution,
                bilinear, blockAlign, bruteForce,
                rotateCharts, rotateChartsToAxis,
                computeCharts: computeCharts, pumpEditor: false).GetAwaiter().GetResult();
        }

        /// <summary>
        /// Async xatlas pack. The native compute+pack runs on a background
        /// thread (Task.Run); main-thread progress reporting + cancel polling
        /// is driven by EditorApplication.update so the editor keeps repainting
        /// — no more "Hold on" busy-wait dialog. Completion is signalled via a
        /// TaskCompletionSource so async callers can `await` without taking the
        /// SynchronizationContext deadlock risk that <c>await Task.Delay</c>
        /// has when a sync wrapper does <c>.GetAwaiter().GetResult()</c>.
        /// </summary>
        /// <param name="pumpEditor">When false (sync wrapper for tests), the
        /// caller is already on a thread that cannot be re-entered by
        /// EditorApplication.update, so we fall back to a tight Thread.Sleep
        /// poll. When true (interactive path) the update callback drives polling.</param>
        /// <param name="computeCharts">False packs the charts the session already computed again:
        /// computing them again for UV meshes appends a second copy of every chart.</param>
        static Task<bool> RunPackCancelableAsync(
            string label, int shellCount, uint internalRes, int internalOversample,
            int maxChartSize, uint padding, float texelsPerUnit, uint resolution,
            int bilinear, int blockAlign, int bruteForce,
            int rotateCharts, int rotateChartsToAxis,
            bool computeCharts = true, bool pumpEditor = true)
        {
            // Cost preflight — refuse impossibly large packs up front instead
            // of hanging for hours. Brute force is O(shells × W × H) and stays
            // on only within its budget; past the precision budget the pack is
            // heuristic and is refused only when its own work, shells × side +
            // side², is too large as well (see kHeuristicPackBudget).
            bruteForce = ResolvePackBruteForce(
                bruteForce, internalOversample, shellCount, internalRes,
                out string bruteDisabledReason);
            if (!string.IsNullOrEmpty(bruteDisabledReason))
            {
                UvtLog.Info(UvtLog.Category.Repack,
                    $"[xatlas] Brute force pack disabled — {bruteDisabledReason}");
            }
            long heuristicCost = ComputeHeuristicPackCost(shellCount, internalRes);
            if (PackOverBudget(shellCount, internalRes))
            {
                UvtLog.Warn(UvtLog.Category.Repack,
                    $"[xatlas] Heuristic pack cost {heuristicCost / 1_000_000L}M is past the {kHeuristicPackBudget / 1_000_000L}M safety budget — refusing to start pack. Lower internal oversample or atlas resolution.");
                return Task.FromResult(false);
            }

            return WaitNativePackAsync(
                shellCount, internalRes,
                () =>
                {
                    if (computeCharts) XatlasNative.xatlasComputeCharts();
                    XatlasNative.xatlasPackCharts(
                        maxChartSize, padding, texelsPerUnit, resolution,
                        bilinear, blockAlign, bruteForce,
                        rotateCharts, rotateChartsToAxis);
                },
                pumpEditor);
        }

        /// <summary>
        /// Runs a caller-owned native xatlas pack call with the shared progress,
        /// cancel and cost-budget machinery. The caller owns the xatlas session
        /// (Create/AddMesh already done) and passes its pack call — including
        /// <c>xatlasComputeCharts</c> — so all native work stays off the main
        /// thread. Returns false when the pack was refused by the cost budget,
        /// failed, or was cancelled; the caller must then skip reading outputs
        /// and destroy its session.
        /// </summary>
        internal static Task<bool> RunNativePackAsync(
            int shellCount, uint internalRes, Action nativePack, bool pumpEditor = true)
        {
            long packCost = ComputePackCost(shellCount, internalRes);
            if (packCost > kHeuristicCostBudget)
            {
                UvtLog.Warn(UvtLog.Category.Repack,
                    $"[xatlas] Pack cost {packCost / 1_000_000_000L}B ops is past the {kHeuristicCostBudget / 1_000_000_000L}B safety budget — refusing to start pack. Lower the atlas resolution.");
                return Task.FromResult(false);
            }
            return WaitNativePackAsync(shellCount, internalRes, nativePack, pumpEditor);
        }

        static Task<bool> WaitNativePackAsync(
            int shellCount, uint internalRes, Action nativePack, bool pumpEditor)
        {
            // A cancel that came before the pack starts no native work.
            if (UvProgress.CancelRequested) return Task.FromResult(false);
            var wait = new NativePackWait(Task.Run(nativePack), shellCount, internalRes);
            // Keep the phase string compact — the strip already shows the
            // outer operation title ("Repack Islands" / "Make Lightmap UVs"). Detail
            // carries the live metrics (shells, elapsed).
            UvProgress.SetPhase("xatlas pack", fraction: -1f);

            return pumpEditor ? PollNativePackInteractive(wait) : Task.FromResult(WaitNativePackSync(wait));
        }

        static bool WaitNativePackSync(NativePackWait wait)
        {
            // Headless / sync path — block on the calling thread. Used by
            // tests and by sweep loops where the caller is already a sync
            // method that cannot await without leaking async machinery.
            while (!wait.Tick()) System.Threading.Thread.Sleep(80);
            return wait.Finish();
        }

        static Task<bool> PollNativePackInteractive(NativePackWait wait)
        {
            // Interactive path — drive polling from EditorApplication.update so
            // the editor main thread is never blocked while xatlas's native
            // pack runs. The continuation that completes the TCS also runs on
            // the main thread (Unity invokes update callbacks there), so
            // awaiters resume on main thread without SyncContext hops.
            var tcs = new TaskCompletionSource<bool>();
            EditorApplication.CallbackFunction tick = null;
            tick = () =>
            {
                try
                {
                    if (!wait.Tick()) return;
                    EditorApplication.update -= tick;
                    tcs.TrySetResult(wait.Finish());
                }
                catch (Exception ex)
                {
                    EditorApplication.update -= tick;
                    tcs.TrySetException(ex);
                }
            };
            EditorApplication.update += tick;
            return tcs.Task;
        }

        // No pack the cost budgets let through takes this long: one that does is stuck, as one
        // with a chart far longer than its atlas once was, and is stopped like a cancelled one.
        internal static double PackTimeLimitSeconds { get; set; } = 180;
        // A stopped pack ends within one chart, row or face. One that has not ended this long
        // after the request (a library without the stop, or work the stop does not reach) is left
        // to finish on its own thread, so that Cancel frees the editor in any case.
        internal static double StopGraceSeconds { get; set; } = 5;

        // A native pack the editor stopped waiting for. It still uses the atlas: the session it
        // holds ends when it does (EndNativeSession), and script reloads wait until then.
        sealed class AbandonedPack
        {
            internal Task pack;
            internal volatile bool sessionEnded;
        }
        static AbandonedPack s_abandonedPack;

        /// <summary>
        /// Destroys the atlas and frees the session. After a pack the editor stopped waiting for,
        /// both wait, on that pack's thread, for it to end: the atlas is still in use there, and
        /// no other atlas may be created meanwhile.
        /// </summary>
        internal static void EndNativeSession()
        {
            var abandoned = System.Threading.Interlocked.Exchange(ref s_abandonedPack, null);
            if (abandoned != null && !abandoned.pack.IsCompleted)
            {
                abandoned.pack.ContinueWith(_ =>
                {
                    try { EndNativeSessionNow(); }
                    finally { abandoned.sessionEnded = true; }
                }, TaskScheduler.Default);
                return;
            }
            try { EndNativeSessionNow(); }
            finally { if (abandoned != null) abandoned.sessionEnded = true; }
        }

        static void EndNativeSessionNow()
        {
            try { XatlasNative.xatlasDestroy(); }
            finally { ReleaseNativeSession(); }
        }

        /// <summary>
        /// One native pack as the editor waits on it: progress, Cancel and the time limit turn
        /// into a stop request, and a pack that does not stop within the grace is abandoned.
        /// </summary>
        sealed class NativePackWait
        {
            readonly Task pack;
            readonly string detail;
            readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
            bool cancelled, timedOut, stopRequested, stopUnavailable;
            double stopRequestedAt;

            internal NativePackWait(Task pack, int shellCount, uint internalRes)
            {
                this.pack = pack;
                detail = $"{shellCount} shells @ {internalRes}²";
            }

            /// <summary>
            /// Leaves <paramref name="running"/> to finish on its own. Script reloads stay locked
            /// until its session has ended: a domain reload under the running native call would
            /// leave the atlas and the session to nobody. Called on the main thread.
            /// </summary>
            static void Abandon(Task running)
            {
                var abandoned = new AbandonedPack { pack = running };
                s_abandonedPack = abandoned;
                EditorApplication.LockReloadAssemblies();
                EditorApplication.CallbackFunction unlock = null;
                unlock = () =>
                {
                    if (!abandoned.sessionEnded) return;
                    EditorApplication.update -= unlock;
                    EditorApplication.UnlockReloadAssemblies();
                };
                EditorApplication.update += unlock;
            }

            /// <summary>Looks at the pack once; true when the wait is over, the pack ended or abandoned.</summary>
            internal bool Tick()
            {
                UvProgress.Report(-1f, detail);
                // Read before completion: a Cancel that came while the pack ended drops its result.
                cancelled |= UvProgress.CancelRequested;
                if (pack.IsCompleted) return true;
                double now = clock.Elapsed.TotalSeconds;
                timedOut |= !cancelled && now > PackTimeLimitSeconds;
                if (!cancelled && !timedOut) return false;
                if (!stopRequested)
                {
                    stopRequested = true;
                    stopRequestedAt = now;
                    stopUnavailable = !XatlasNative.xatlasRequestStop();
                }
                return now - stopRequestedAt > StopGraceSeconds;
            }

            /// <summary>Whether the pack completed with output; logs why not.</summary>
            internal bool Finish()
            {
                string reason = null;
                if (timedOut) reason = $"stopped after the {PackTimeLimitSeconds:F0} s limit";
                if (cancelled) reason = "cancelled by user";
                if (!pack.IsCompleted)
                {
                    Abandon(pack);
                    UvtLog.Warn(UvtLog.Category.Repack, $"[xatlas] Pack {reason}; it did not stop within {StopGraceSeconds:F0} s" +
                        (stopUnavailable ? " (the loaded native library cannot stop a pack: restart the editor after updating Mesh Lab)" : "") +
                        ", so it is left to finish on its own and its result discarded. Repacks wait for it until then.");
                    return false;
                }
                if (pack.IsFaulted)
                {
                    UvtLog.Error(UvtLog.Category.Repack, $"[xatlas] Pack task failed: {pack.Exception?.GetBaseException().Message}");
                    return false;
                }
                if (reason != null)
                {
                    UvtLog.Warn(UvtLog.Category.Repack, $"[xatlas] Pack {reason} after {clock.Elapsed.TotalSeconds:F1} s; result discarded.");
                    return false;
                }
                switch (XatlasNative.xatlasPackStatus())
                {
                    case XatlasNative.PackStatus.AtlasTooLarge:
                        UvtLog.Warn(UvtLog.Category.Repack, "[xatlas] Pack refused: its atlas grew past 4.3 billion pixels (a 65536 px square). " +
                            "A chart far longer than the atlas it was fitted to does this; lower the texel density or the atlas resolution, or split the model's long faces.");
                        return false;
                    case XatlasNative.PackStatus.Stopped:
                        UvtLog.Warn(UvtLog.Category.Repack, "[xatlas] Pack stopped; result discarded.");
                        return false;
                    default:
                        return true;
                }
            }
        }

        /// <summary>
        /// Raw xatlas output density diagnostic. Operates on the buffers returned
        /// by xatlasGetOutputVertexData/Indices (atlas-pixel space, grouped by
        /// xatlas chart ID, not by our original shell IDs).
        ///
        /// xatlas applies a single global texelsPerUnit scale to every chart
        /// (sqrt(surfaceArea/parametricArea) == 1 for UvMesh input), so per-chart
        /// UV-area ratios should match the *input* UV-area ratios exactly. If
        /// they don't, something inside xatlas's pack stage (maxChartSize clamp,
        /// per-chart rotation+fit, sub-atlas split) altered them.
        ///
        /// Note: this measures area per xatlas chart, NOT per original shell.
        /// A shell that xatlas split into N charts will appear as N rows here.
        /// </summary>
        static void LogRawXatlasDensity(
            float[] outUV, uint[] outChart, uint[] outIdx,
            int outVertCount, int outIndexCount,
            string meshLabel)
        {
            if (outUV == null || outChart == null || outIdx == null) return;
            int triCount = outIndexCount / 3;
            if (triCount == 0) return;

            // Build chart → list of triangle areas.
            var chartArea = new Dictionary<uint, double>();
            for (int t = 0; t < triCount; t++)
            {
                int ti = t * 3;
                uint i0 = outIdx[ti], i1 = outIdx[ti + 1], i2 = outIdx[ti + 2];
                if (i0 >= (uint)outVertCount || i1 >= (uint)outVertCount || i2 >= (uint)outVertCount) continue;
                // Chart ID — pick from one vertex; all three should match for an unsplit tri.
                uint cId = outChart[i0];
                int u0 = (int)i0 * 2, u1 = (int)i1 * 2, u2 = (int)i2 * 2;
                double ax = outUV[u0],     ay = outUV[u0 + 1];
                double bx = outUV[u1],     by = outUV[u1 + 1];
                double cx = outUV[u2],     cy = outUV[u2 + 1];
                double a = Math.Abs((bx - ax) * (cy - ay) - (cx - ax) * (by - ay)) * 0.5;
                if (chartArea.TryGetValue(cId, out double cur))
                    chartArea[cId] = cur + a;
                else
                    chartArea[cId] = a;
            }

            if (chartArea.Count == 0) return;
            double cMin = double.MaxValue, cMax = 0.0, cSum = 0.0;
            foreach (var kv in chartArea)
            {
                if (kv.Value <= 0.0) continue;
                if (kv.Value < cMin) cMin = kv.Value;
                if (kv.Value > cMax) cMax = kv.Value;
                cSum += kv.Value;
            }
            double cMean = cSum / chartArea.Count;
            double cRatio = (cMin > 1e-30) ? cMax / cMin : 0.0;

            UvtLog.Info(UvtLog.Category.Repack,
                $"[Density:xatlasRaw] '{meshLabel}' charts={chartArea.Count} | chart UV-area (atlas-px²): min={cMin:G3} max={cMax:G3} mean={cMean:G3} maxRatio={cRatio:F2}x");
        }


        /// <summary>
        /// Convenience wrapper: repack UV0 shells into UV2, return packed UV2 array.
        /// Does NOT modify the original mesh.
        /// </summary>
        public static Vector2[] RepackUv(Mesh mesh, Vector2[] uv0, uint[] faceShellIds,
            int resolution, int padding, bool rotate)
        {
            var opts = RepackOptions.Default;
            opts.resolution = (uint)resolution;
            opts.padding = (uint)padding;
            opts.rotateCharts = rotate;
            // Work on a temporary copy so original mesh is untouched. The copy is
            // destroyed in a finally: the early-out path handled a failed result,
            // but an exception escaping RepackSingle (native bridge, mesh access)
            // used to leak the mesh into the editor session.
            var tmp = UnityEngine.Object.Instantiate(mesh);
            try
            {
                tmp.name = mesh.name + "_repack_tmp";
                var result = RepackSingle(tmp, opts);
                if (!result.ok) return null;
                var uvOut = new List<Vector2>();
                tmp.GetUVs(1, uvOut);
                return uvOut.ToArray();
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(tmp);
            }
        }

        // Sync entry — blocks the calling thread for the native pack (tests,
        // sweeps). Interactive callers should use <see cref="RepackSingleAsync"/>
        // so the editor main thread keeps repainting during xatlas's pack.
        public static RepackResult RepackSingle(Mesh mesh, RepackOptions opts)
            => RepackSingleCore(mesh, opts, RunPackCancelableSync, onWorker: false).GetAwaiter().GetResult();

        /// <summary>Async variant: the main thread is free during xatlas's native pack and the passes before it
        /// (shells, ARAP, density), which run on a worker.</summary>
        public static Task<RepackResult> RepackSingleAsync(Mesh mesh, RepackOptions opts)
            => RepackSingleCore(mesh, opts, RunPackCancelableAsyncDelegate, onWorker: true);

        static async Task<RepackResult> RepackSingleCore(Mesh mesh, RepackOptions opts, PackFn packFn, bool onWorker)
        {
            var result = new RepackResult();

            // ── Read mesh data ──
            Vector2[] uv0 = mesh.uv;
            if (uv0 == null || uv0.Length == 0)
            {
                result.error = "Mesh has no UV0";
                return result;
            }

            int[] tris = mesh.triangles;
            int vertCount = mesh.vertexCount;
            int faceCount = tris.Length / 3;

            // 3D vertex positions — needed by tile-merge guard to compare
            // shell 3D AABB size (rejects same-UV0-region shells whose 3D
            // shapes differ, e.g. wood-plank vs box-lid sharing the same
            // wood-texture UV0 region).
            Vector3[] positions = mesh.vertices;
            string meshName = mesh.name;

            // Everything from here to the pack is pure (arrays in, arrays out): on a worker for an interactive pack.
            List<UvShell> shells = null;
            uint[] faceShellIds = null;
            float[] uvFlat = null;
            int oversample = 0;
            uint internalRes = 0, internalPad = 0;
            bool prepared = false;
            await OffMainThread(onWorker, () =>
            {
                // ── Extract shells + build per-face shell IDs ──
                List<List<int>> overlapGroups;
                faceShellIds = UvShellExtractor.BuildPerFaceShellIds(
                    uv0, tris, out shells, out overlapGroups);

                result.shellCount = shells.Count;
                result.overlapGroupCount = overlapGroups.Count;
                int overlapPairCount = UvShellExtractor.CountAabbOverlaps(shells);
                UvtLog.Verbose($"[xatlas] Pre-repack: {shells.Count} shells, " +
                    $"{overlapGroups.Count} overlap groups, {overlapPairCount} overlapping pairs");

                // Hard-edge shell-split analysis. Pure diagnostic for now — the
                // result is logged but the perFaceComponent map is not applied to
                // faceShellIds. A future opt-in will materialise the split.
                LogHardEdgeAnalysis(shells, tris, positions, meshLabel: meshName);

                // Repack is also exposed as a standalone operation, so it cannot
                // rely on the optional Weld stage having normalized UV0 first.
                // mesh.uv returns a copy; normalize that working copy so the
                // caller's UV0 channel remains unchanged.
                result.flippedShells = NormalizeShellWinding(uv0, tris, shells);

                // ── Flatten UV0 ──
                uvFlat = FlattenUvCoordinates(uv0, vertCount);

                // ── Pre-pack pipeline ──
                // Two stages:
                //   1. ARAP re-parameterization of stretched shells (Sander L²
                //      gate) — fixes per-shell distortion at the vertex level.
                //   2. Texel density correction (per-shell uniform scale) —
                //      equalises post-ARAP shell areas. Uniform scale doesn't
                //      distort the just-relaxed shapes.
                //
                // The earlier global-aspect bbox-to-1:1 pre-pass was removed:
                // xatlas does not require a 1:1 input UV0, and anisotropic global
                // scale only fought ARAP's per-shell output. Operates on the
                // local uvFlat copy; mesh.uv is untouched.

                if (opts.reparameterizeStretchedShells) ReparameterizeStretchedShells(opts, shells, tris, positions, uvFlat);

                if (opts.normalizeTexelDensity)
                {
                    // Normalize logs its own [Density] summary at Info level
                    // (pre/post au/a3 distribution + scale spread).
                    TexelDensityNormalizer.Normalize(
                        uvFlat, shells, tris, positions,
                        targetCoverage: opts.targetUvCoverage);
                }

                if (!TryResolveBudgetedPackDimensions(opts, shells.Count,
                        out oversample, out internalRes, out internalPad, out string packError))
                {
                    result.error = packError;
                    UvtLog.Warn(UvtLog.Category.Repack, $"[xatlas] {packError} — refusing to start pack.");
                    return;
                }

                // Diagnostic: predict xatlas Stage B per-chart amplification
                // (ceil(extent)/extent per axis) on the actual UVs we hand
                // xatlas. Reveals which shells are sub-pixel risks BEFORE the
                // pack — so we know whether the remaining density spread is
                // legitimate (real sub-pixel ribbons) or our own doing.
                LogStageBRisk(uvFlat, shells, tris, internalRes, opts.texelsPerUnit, meshName, "prePack");
                prepared = true;
            });
            if (!prepared) return result;

            // NOTE: a UV0 perturbation of overlap groups (removed) was a no-op for AddUvMesh paths
            // — xatlas does NOT dedup UvMesh charts by UV similarity. It
            // segments faces into charts by faceMaterial (= our shellID,
            // unique per shell) plus colocal-UV walk gated by
            // vertexToChartMap (xatlas.cpp:6261-6279), so distinct
            // shellIDs always land in distinct charts regardless of UV
            // overlap. The perturb was multiplying sumUV by ~100× on
            // models with large overlap groups, collapsing the auto-tpu
            // and pushing every shell back into the sub-pixel regime.
            // Removed; if a UV-dedup workaround is ever needed it should
            // be an area-preserving shear, not a cumulative scale.

            // ── Group-aware merge of overlapping shells ──
            // Tiled-UV0 models (Wooden_Box_Long etc.) carry N>>K shells where
            // K-many representative patches are duplicated N times by tile
            // instancing — all overlapping in UV0. xatlas would pack the N
            // independent charts and leave most of the atlas empty. Instead,
            // we pick one representative per overlap-group, feed xatlas ONLY
            // Flatten triangle indices into the uint32 buffer xatlas wants.
            // Every shell is fed to xatlas as its own chart — UV2 must be
            // unique per shell (lightmap channel); the previous "merge
            // overlapping tiles" mode that collapsed tile-instances into one
            // shared chart was removed because it produced incorrect baked
            // lighting for instanced parts.
            uint[] indices = NativeTriangleIndices(tris);
            uint[] xatlasFaceShellIds = faceShellIds;
            uint   xatlasFaceCount    = (uint)faceCount;

            // ── xatlas pipeline ──
            if (!TryAcquireNativeSession())
            {
                result.error = kSessionBusyError;
                return result;
            }
            try
            {
                XatlasNative.xatlasCreate();
                int addErr = XatlasNative.xatlasAddUvMesh(
                    uvFlat, (uint)vertCount,
                    indices, (uint)indices.Length,
                    xatlasFaceShellIds, xatlasFaceCount);

                if (addErr != 0)
                {
                    result.error = $"xatlasAddUvMesh error {addErr}";
                    return result;
                }

                // Oversample the internal xatlas atlas. xatlas's unconditional
                // per-chart ceil(extents) stretch (xatlas.cpp:8345-8362) breaks
                // uniform density when shells have sub-pixel extents in atlas
                // space. Running the pack at oversample× the user-facing
                // resolution makes every chart's extent oversample× larger, so
                // ceil rounding becomes fractional. Padding scales by the same
                // factor to keep the gap fraction in UV space constant.
                var pack = await PackFitted(packFn, mesh.name, mesh.name, opts, shells.Count,
                    internalRes, oversample, internalPad, UvArea(uvFlat, tris));
                bool packed = pack.packed;
                if (!packed)
                {
                    // The pack also returns false when it was refused or failed; both log why.
                    result.cancelled = UvProgress.CancelRequested;
                    result.error = result.cancelled ? "cancelled" : PackNotCompleted;
                    return result;
                }

                if (XatlasNative.xatlasGetMeshCount() == 0)
                {
                    result.error = "xatlas returned 0 meshes";
                    return result;
                }

                result.atlasWidth  = XatlasNative.xatlasGetAtlasWidth();
                result.atlasHeight = XatlasNative.xatlasGetAtlasHeight();
                result.chartCount  = XatlasNative.xatlasGetChartCount();

                UvtLog.Info(UvtLog.Category.Repack,
                    $"xatlas pack '{mesh.name}': req={opts.resolution}, actual={result.atlasWidth}x{result.atlasHeight}, charts={result.chartCount}");
                result.resolution = pack.resolution;

                ReadSingleRepackOutput(mesh, opts, ref result, tris, positions, shells, faceShellIds,
                    PackPaddingInUv(internalPad, result.atlasWidth, result.atlasHeight));
            }
            finally
            {
                EndNativeSession();
            }

            return result;
        }

        static float[] FlattenUvCoordinates(Vector2[] uv0, int vertCount)
        {
            var uvFlat = new float[vertCount * 2];
            for (int i = 0; i < vertCount; i++)
            {
                uvFlat[i * 2]     = uv0[i].x;
                uvFlat[i * 2 + 1] = uv0[i].y;
            }

            return uvFlat;
        }

        /// <summary>Copies Unity triangle indices into the unsigned buffer expected by the native packer.</summary>
        static uint[] NativeTriangleIndices(int[] tris)
        {
            uint[] indices = new uint[tris.Length];
            for (int i = 0; i < tris.Length; i++)
                indices[i] = (uint)tris[i];
            return indices;
        }

        /// <summary>Repairs unpacked charts through audited ARAP, bevel development and rigid point-branch separation.</summary>
        internal static void ReparameterizeStretchedShells(RepackOptions opts, List<UvShell> shells, int[] tris, Vector3[] positions, float[] uvFlat,
            System.Threading.CancellationToken token = default)
        {
            int stretchedFound = 0, converged = 0, skipped = 0;
            float[] candidate = null;
            for (int si = 0; si < shells.Count; si++)
            {
                token.ThrowIfCancellationRequested();
                var shell = shells[si];
                if (shell?.vertexIndices == null || shell.vertexIndices.Count < 3) continue;
                float l2 = ShellQuality.ComputeL2Stretch(shell, tris, positions, uvFlat);
                Dictionary<int, Vector2> Coordinates(float[] values) => shell.vertexIndices.ToDictionary(v => v,
                    v => new Vector2(values[v * 2], values[v * 2 + 1]));
                // The shell's coordinates as they stand: read by every check below and, after ARAP, as the
                // layout to beat (uvFlat itself changes only once a result is taken). Built once per shell.
                var current = Coordinates(uvFlat);
                var before = TransferCandidateQuality.Measure(shell, tris, positions, current, false);
                if ((float.IsNaN(l2) || l2 < opts.stretchThreshold) && !before.NeedsRecovery
                    && before.worstAnisotropy <= 1.25 && !IsCollapsed(shell, tris, positions, uvFlat)
                    && !FoldsOverItself(shell, tris, positions, current)) continue;
                stretchedFound++;
                var shellTriIndices = shell.faceIndices?.ToArray() ?? new int[0];
                if (shellTriIndices.Length == 0) { skipped++; continue; }
                if (candidate == null) candidate = (float[])uvFlat.Clone();
                foreach (int v in shell.vertexIndices)
                { candidate[v * 2] = uvFlat[v * 2]; candidate[v * 2 + 1] = uvFlat[v * 2 + 1]; }
                if (ArapParameterization.Reparameterize(
                        positions, tris, shellTriIndices, shell.vertexIndices,
                        candidate, opts.arapIterations, out _, token))
                {
                    before = TransferCandidateQuality.Measure(shell, tris, positions, current);
                    var after = TransferCandidateQuality.Measure(shell, tris, positions, Coordinates(candidate));
                    // These are unpacked chart coordinates. Bounds are chosen by
                    // the packer; only metric and local contacts constrain ARAP.
                    before.outOfBoundsVertices = after.outOfBoundsVertices = 0;
                    if (after.Improves(before) || Unfolds(before, after))
                    {
                        foreach (int v in shell.vertexIndices)
                        { uvFlat[v * 2] = candidate[v * 2]; uvFlat[v * 2 + 1] = candidate[v * 2 + 1]; }
                        converged++;
                        UvtLog.Verbose(UvtLog.Category.Repack,
                            $"[Repack] ARAP: shell {si} L²={l2:F2}, worst stretch {before.worstAnisotropy:G5} → {after.worstAnisotropy:G5}");
                    }
                    else if (RecoverWithoutArap(shell, tris, positions, uvFlat, token)) converged++;
                    else skipped++;
                }
                else if (RecoverWithoutArap(shell, tris, positions, uvFlat, token)) converged++;
                else
                    skipped++;
            }
            foreach (var shell in shells)
            {
                if (shell?.vertexIndices == null || shell.vertexIndices.Count < 3) continue;
                var original = shell.vertexIndices.ToDictionary(v => v, v => new Vector2(uvFlat[v * 2], uvFlat[v * 2 + 1]));
                var recovered = UvPointJunctionRecovery.TryRecover(shell, tris, positions, original, token);
                if (recovered == null) continue;
                token.ThrowIfCancellationRequested();
                foreach (var pair in recovered)
                { uvFlat[pair.Key * 2] = pair.Value.x; uvFlat[pair.Key * 2 + 1] = pair.Value.y; }
            }
            if (stretchedFound > 0)
                UvtLog.Info(UvtLog.Category.Repack,
                    $"[Repack] ARAP: reparameterized {converged}/{stretchedFound} stretched shells (L²>{opts.stretchThreshold:F2}, local metric failure or folded over itself, skipped {skipped})");
        }

        // A chart folded over itself (the two halves of a mirrored panel on one UV0 rectangle,
        // neither of them stretched) gives each texel to two places on the model.
        static bool FoldsOverItself(UvShell shell, int[] tris, Vector3[] positions, Dictionary<int, Vector2> uv)
            => TransferCandidateQuality.Measure(shell, tris, positions, uv).overlapPairs > 0;

        // An unfolded chart is taken over a folded one when no fold is left, it adds no
        // collapsed or invalid face and it stretches no face past the recovery limit (4),
        // even where the fold measured less stretch.
        static bool Unfolds(TransferCandidateQuality folded, TransferCandidateQuality unfolded)
            => folded.overlapPairs > 0 && unfolded.overlapScanComplete && unfolded.overlapPairs == 0
               && unfolded.invalidFaces <= folded.invalidFaces && unfolded.issues <= folded.issues
               && unfolded.worstAnisotropy <= System.Math.Max(folded.worstAnisotropy, 4.0);

        // When ARAP gives no better chart: the boundary bevel first, then, for a
        // shell whose UV0 is collapsed, the projection onto its principal plane.
        static bool RecoverWithoutArap(UvShell shell, int[] tris, Vector3[] positions, float[] uvFlat,
            System.Threading.CancellationToken token)
            => RecoverBoundaryBevel(shell, tris, positions, uvFlat, token)
               || ProjectCollapsedShell(shell, tris, positions, uvFlat)
               || ProjectFlatShell(shell, tris, positions, uvFlat);

        /// <summary>The stretch a projected face may take (a face 75° off the plane): the recovery limit.</summary>
        const double FlatProjectionStretch = 4;

        /// <summary>
        /// The part of a shell's 3D area under which a face is a sliver (three points almost on a
        /// line): its stretch is noise of the float positions, whatever the shell's UV.
        /// </summary>
        const double SliverArea = 1e-6;

        /// <summary>
        /// Gives a shell with faces collapsed in UV0 (to a line or a point) among faces that are not
        /// the projection of its vertices onto its principal plane, when ARAP and the bevel recovery
        /// could not unwrap it and too much of it has UV area for <see cref="ProjectCollapsedShell"/>.
        /// The density pass scales a shell as one, by the edges it has (<see cref="TexelDensityNormalizer"/>):
        /// the collapsed faces take no texel, and the healthy edges stop the shell's growth, so a
        /// wall half collapsed in UV0 stayed 200 times under the density (Univer_Interior_Core:
        /// collapsed pieces sewn into one shell; a strip 58 times longer in UV0 than wide).
        /// Taken only when the shell is flat enough that no face but a sliver stretches past the
        /// recovery limit and its faces overlap no more than before, for their share of the
        /// shell's UV area: the projection is in metres, UV0 a speck of the texture.
        /// </summary>
        internal static bool ProjectFlatShell(UvShell shell, int[] tris, Vector3[] positions, float[] uvFlat)
        {
            if (shell?.faceIndices == null || shell.vertexIndices == null || shell.vertexIndices.Count < 3) return false;
            var vertices = shell.vertexIndices.Where(v => (uint)v < (uint)positions.Length && (uint)(v * 2 + 1) < (uint)uvFlat.Length).ToList();
            if (vertices.Count != shell.vertexIndices.Count) return false;
            var original = vertices.ToDictionary(v => v, v => new Vector2(uvFlat[v * 2], uvFlat[v * 2 + 1]));
            var before = TransferCandidateQuality.Measure(shell, tris, positions, original);
            if (!(before.worstAnisotropy > BevelUvRecovery.CollapsedAnisotropy)) return false;
            PrincipalPlane(vertices, positions, out double[] centre, out Vector3 axisU, out Vector3 axisV);
            if (axisU == Vector3.zero || axisV == Vector3.zero) return false;
            var candidate = (float[])uvFlat.Clone();
            var projected = new Dictionary<int, Vector2>(vertices.Count);
            foreach (int v in vertices)
            {
                var p = positions[v];
                double dx = p.x - centre[0], dy = p.y - centre[1], dz = p.z - centre[2];
                var point = new Vector2((float)(dx * axisU.x + dy * axisU.y + dz * axisU.z), (float)(dx * axisV.x + dy * axisV.y + dz * axisV.z));
                projected[v] = point;
                candidate[v * 2] = point.x;
                candidate[v * 2 + 1] = point.y;
            }
            var after = TransferCandidateQuality.Measure(shell, tris, positions, projected);
            ShellAreas(shell, tris, positions, uvFlat, out double area3D, out double areaBefore);
            ShellAreas(shell, tris, positions, candidate, out _, out double areaAfter);
            if (!after.overlapScanComplete || after.invalidFaces > before.invalidFaces || after.overlapPairs > before.overlapPairs
                || !(areaAfter > 0) || !OverlapsNoMore(before, areaBefore, after, areaAfter)) return false;
            double worst = WorstStretchPastSlivers(shell, tris, positions, projected, area3D * SliverArea);
            if (!(worst <= FlatProjectionStretch)) return false;
            Array.Copy(candidate, uvFlat, uvFlat.Length);
            UvtLog.Verbose(UvtLog.Category.Repack,
                $"[Repack] Shell with collapsed faces ({shell.faceIndices.Count} faces) projected onto its plane: worst stretch {before.worstAnisotropy:G3} → {worst:G3}");
            return true;
        }

        // Overlap measured against the shell's own UV area, before and after a change of scale.
        static bool OverlapsNoMore(TransferCandidateQuality before, double areaBefore, TransferCandidateQuality after, double areaAfter)
        {
            if (!(after.overlapArea > 0)) return true;
            if (!(areaBefore > 0)) return false;
            return after.overlapArea / areaAfter <= before.overlapArea / areaBefore * 1.001;
        }

        // The largest stretch of the faces holding more than a sliver of 3D area.
        static double WorstStretchPastSlivers(UvShell shell, int[] tris, Vector3[] positions, Dictionary<int, Vector2> uv, double sliver)
        {
            double worst = 0;
            foreach (int f in shell.faceIndices)
            {
                int a = tris[f * 3], b = tris[f * 3 + 1], c = tris[f * 3 + 2];
                if (Vector3.Cross(positions[b] - positions[a], positions[c] - positions[a]).magnitude * .5 <= sliver) continue;
                double stretch = GroupedShellTransfer.TriangleStretch(positions[a], positions[b], positions[c], uv[a], uv[b], uv[c]);
                if (double.IsNaN(stretch)) return double.PositiveInfinity;
                worst = Math.Max(worst, stretch);
            }
            return worst;
        }

        /// <summary>
        /// Gives a shell whose UV0 is collapsed (to a point or a line: no UV area while its faces
        /// have 3D area) the projection of its vertices onto the plane of its two longest
        /// principal axes, when ARAP and the bevel recovery could not unwrap it (a closed shell
        /// has no boundary for ARAP's fallback). Folded faces overlap within the shell, which a
        /// lightmap survives; a shell at one point gets no texel at all, and the LODs that take
        /// their UV2 from it collapse with it.
        /// </summary>
        internal static bool ProjectCollapsedShell(UvShell shell, int[] tris, Vector3[] positions, float[] uvFlat)
        {
            if (!IsCollapsed(shell, tris, positions, uvFlat)) return false;
            var vertices = shell.vertexIndices.Where(v => (uint)v < (uint)positions.Length && (uint)(v * 2 + 1) < (uint)uvFlat.Length).ToList();
            if (vertices.Count < 3) return false;
            PrincipalPlane(vertices, positions, out double[] centre, out Vector3 axisU, out Vector3 axisV);
            if (axisU == Vector3.zero || axisV == Vector3.zero) return false;
            foreach (int v in vertices)
            {
                var p = positions[v];
                double dx = p.x - centre[0], dy = p.y - centre[1], dz = p.z - centre[2];
                uvFlat[v * 2] = (float)(dx * axisU.x + dy * axisU.y + dz * axisU.z);
                uvFlat[v * 2 + 1] = (float)(dx * axisV.x + dy * axisV.y + dz * axisV.z);
            }
            UvtLog.Verbose(UvtLog.Category.Repack,
                $"[Repack] Collapsed shell ({shell.faceIndices.Count} faces) projected onto its principal plane");
            return true;
        }

        /// <summary>
        /// Whether a shell's UV0 is collapsed to a point or a line while its faces have 3D area.
        /// Measured by shape, not size: its UV area against the square of its UV extent is under a
        /// millionth of the same ratio in 3D. A chart only scaled down (a trim-sheet texel) keeps
        /// its shape and is left to the density pass.
        /// </summary>
        internal static bool IsCollapsed(UvShell shell, int[] tris, Vector3[] positions, float[] uvFlat)
        {
            if (shell?.faceIndices == null || shell.vertexIndices == null || shell.vertexIndices.Count < 3) return false;
            ShellAreas(shell, tris, positions, uvFlat, out double area3D, out double areaUv);
            ShellExtents(shell, positions, uvFlat, out double extent3D, out double extentUv);
            // No 3D area for its size: nothing to project. Relative, so a tiny model's shell counts.
            if (!(extent3D > 0) || !(area3D > extent3D * extent3D * 1e-12)) return false;
            if (!(extentUv > 0)) return true;
            return areaUv / (extentUv * extentUv) <= area3D / (extent3D * extent3D) * 1e-6;
        }

        /// <summary>The diagonal of a shell's bounding box in 3D and in <paramref name="uvFlat"/>.</summary>
        static void ShellExtents(UvShell shell, Vector3[] positions, float[] uvFlat, out double extent3D, out double extentUv)
        {
            var min3 = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
            var max3 = -min3;
            double minU = double.MaxValue, minV = double.MaxValue, maxU = double.MinValue, maxV = double.MinValue;
            foreach (int v in shell.vertexIndices)
            {
                if ((uint)v >= (uint)positions.Length || (uint)(v * 2 + 1) >= (uint)uvFlat.Length) continue;
                min3 = Vector3.Min(min3, positions[v]);
                max3 = Vector3.Max(max3, positions[v]);
                minU = Math.Min(minU, uvFlat[v * 2]); maxU = Math.Max(maxU, uvFlat[v * 2]);
                minV = Math.Min(minV, uvFlat[v * 2 + 1]); maxV = Math.Max(maxV, uvFlat[v * 2 + 1]);
            }
            extent3D = maxU >= minU ? (max3 - min3).magnitude : 0;
            extentUv = maxU >= minU ? Math.Sqrt((maxU - minU) * (maxU - minU) + (maxV - minV) * (maxV - minV)) : 0;
        }

        /// <summary>A shell's 3D area and its area in <paramref name="uvFlat"/>.</summary>
        static void ShellAreas(UvShell shell, int[] tris, Vector3[] positions, float[] uvFlat, out double area3D, out double areaUv)
        {
            area3D = 0;
            areaUv = 0;
            foreach (int f in shell.faceIndices)
            {
                int t = f * 3;
                if ((uint)(t + 2) >= (uint)tris.Length) continue;
                int a = tris[t], b = tris[t + 1], c = tris[t + 2];
                if ((uint)a >= (uint)positions.Length || (uint)b >= (uint)positions.Length || (uint)c >= (uint)positions.Length ||
                    (uint)(a * 2 + 1) >= (uint)uvFlat.Length || (uint)(b * 2 + 1) >= (uint)uvFlat.Length ||
                    (uint)(c * 2 + 1) >= (uint)uvFlat.Length) continue;
                area3D += Vector3.Cross(positions[b] - positions[a], positions[c] - positions[a]).magnitude * .5;
                areaUv += Math.Abs(((double)uvFlat[b * 2] - uvFlat[a * 2]) * ((double)uvFlat[c * 2 + 1] - uvFlat[a * 2 + 1]) -
                    ((double)uvFlat[c * 2] - uvFlat[a * 2]) * ((double)uvFlat[b * 2 + 1] - uvFlat[a * 2 + 1])) * .5;
            }
        }

        /// <summary>The centroid of some vertices and the two longest axes of their spread (eigenvectors of the covariance).</summary>
        static void PrincipalPlane(List<int> vertices, Vector3[] positions, out double[] centre, out Vector3 axisU, out Vector3 axisV)
        {
            // A small shell far from the mesh origin can have its centroid between two floats.
            centre = new double[3];
            foreach (int v in vertices)
                for (int i = 0; i < 3; i++)
                    centre[i] += positions[v][i];
            for (int i = 0; i < 3; i++) centre[i] /= vertices.Count;

            var cov = new double[3, 3];
            foreach (int v in vertices)
            {
                var p = positions[v];
                for (int i = 0; i < 3; i++)
                    for (int j = i; j < 3; j++)
                        cov[i, j] += (p[i] - centre[i]) * (p[j] - centre[j]);
            }
            double trace = cov[0, 0] + cov[1, 1] + cov[2, 2];
            if (!(trace > 0))
            {
                axisU = axisV = Vector3.zero;
                return;
            }
            for (int i = 0; i < 3; i++)
                for (int j = i; j < 3; j++)
                {
                    cov[i, j] /= trace;
                    cov[j, i] = cov[i, j];
                }

            var axes = JacobiEigenvectors(cov, out double[] values);
            int[] order = { 0, 1, 2 };
            Array.Sort(order, (x, y) => values[y].CompareTo(values[x]));
            axisU = values[order[0]] > 0 ? axes[order[0]] : Vector3.zero;
            axisV = values[order[1]] > 0 ? axes[order[1]] : Vector3.zero;
        }

        /// <summary>
        /// Diagonalizes a symmetric, unit-trace covariance in place. Equal eigenvalues
        /// (a cube) admit any orthonormal pair of principal axes.
        /// </summary>
        static Vector3[] JacobiEigenvectors(double[,] a, out double[] values)
        {
            var v = new double[3, 3] { { 1, 0, 0 }, { 0, 1, 0 }, { 0, 0, 1 } };
            for (int sweep = 0; sweep < 32; sweep++)
            {
                double off = Math.Abs(a[0, 1]) + Math.Abs(a[0, 2]) + Math.Abs(a[1, 2]);
                if (off <= 1e-15) break;
                for (int p = 0; p < 2; p++)
                    for (int q = p + 1; q < 3; q++)
                        JacobiRotate(a, v, p, q);
            }
            values = new[] { a[0, 0], a[1, 1], a[2, 2] };
            var axes = new Vector3[3];
            for (int k = 0; k < 3; k++)
                axes[k] = new Vector3((float)v[0, k], (float)v[1, k], (float)v[2, k]);
            return axes;
        }

        /// <summary>One Jacobi rotation zeroing a[p,q], accumulated into the eigenvector columns of v.</summary>
        static void JacobiRotate(double[,] a, double[,] v, int p, int q)
        {
            if (a[p, q] == 0) return;
            double theta = (a[q, q] - a[p, p]) / (2 * a[p, q]);
            double t = Math.Sign(theta == 0 ? 1 : theta) / (Math.Abs(theta) + Math.Sqrt(theta * theta + 1));
            double c = 1 / Math.Sqrt(t * t + 1), sn = t * c;
            for (int k = 0; k < 3; k++)
            {
                double akp = a[k, p], akq = a[k, q];
                a[k, p] = c * akp - sn * akq;
                a[k, q] = sn * akp + c * akq;
            }
            for (int k = 0; k < 3; k++)
            {
                double apk = a[p, k], aqk = a[q, k];
                a[p, k] = c * apk - sn * aqk;
                a[q, k] = sn * apk + c * aqk;
            }
            for (int k = 0; k < 3; k++)
            {
                double vkp = v[k, p], vkq = v[k, q];
                v[k, p] = c * vkp - sn * vkq;
                v[k, q] = sn * vkp + c * vkq;
            }
        }

        /// <summary>Publishes a complete bevel candidate only after chart metric/contact checks and the final cancellation check.</summary>
        internal static bool RecoverBoundaryBevel(UvShell shell, int[] tris, Vector3[] positions,
            float[] uvFlat, System.Threading.CancellationToken token)
        {
            var original = shell.vertexIndices.ToDictionary(v => v, v => new Vector2(uvFlat[v * 2], uvFlat[v * 2 + 1]));
            var candidate = BevelUvRecovery.TryRecover(shell, tris, positions, original, token);
            if (candidate == null) return false;
            var before = TransferCandidateQuality.Measure(shell, tris, positions, original);
            var after = TransferCandidateQuality.Measure(shell, tris, positions, candidate);
            before.outOfBoundsVertices = after.outOfBoundsVertices = 0;
            if (!after.Improves(before) || after.worstAnisotropy > 10000) return false;
            token.ThrowIfCancellationRequested();
            foreach (var pair in candidate)
            { uvFlat[pair.Key * 2] = pair.Value.x; uvFlat[pair.Key * 2 + 1] = pair.Value.y; }
            return true;
        }

        /// <summary>Maps packed chart output back to mesh vertices, applies configured UV corrections and records the single-mesh result.</summary>
        static void ReadSingleRepackOutput(Mesh mesh, RepackOptions opts, ref RepackResult result,
            int[] tris, Vector3[] positions, List<UvShell> shells, uint[] faceShellIds, float packPadding)
        {
            // ── Get raw output data ──
            int vertCount = mesh.vertexCount;
            int faceCount = tris.Length / 3;
            int outVertCount  = XatlasNative.xatlasGetOutputVertexCount(0);
            int outIndexCount = XatlasNative.xatlasGetOutputIndexCount(0);

            if (outVertCount == 0 || outIndexCount == 0)
            {
                result.error = $"xatlas output empty: verts={outVertCount}, idx={outIndexCount}";
                return;
            }

            uint[]  outXref  = new uint[outVertCount];
            float[] outUV    = new float[outVertCount * 2];
            uint[]  outChart = new uint[outVertCount];
            uint[]  outIdx   = new uint[outIndexCount];

            XatlasNative.xatlasGetOutputVertexData(0, outXref, outUV, outChart, outVertCount);
            XatlasNative.xatlasGetOutputIndices(0, outIdx, outIndexCount);

            LogRawXatlasDensity(outUV, outChart, outIdx, outVertCount, outIndexCount, mesh.name);

            // ── C#-side UV2 assignment ──
            Vector2[] uv2;
            uint[] vertChartId;
            int conflicts;
            AssignUv2(vertCount, faceCount, tris,
                      outVertCount, outXref, outUV, outChart,
                      outIndexCount, outIdx,
                      out uv2, out vertChartId, out conflicts);

            result.conflictVertices = conflicts;

            LogPostPackDensity(uv2, tris, positions, shells, mesh.name + " [postAssign]");

            // ── Post-process: fix orphan vertices ──
            int orphanVerts, orphanTris, snapped;
            FixOrphanVertices(uv2, tris, vertChartId, out orphanVerts, out orphanTris, out snapped);
            result.orphanVertices = orphanVerts;
            result.orphanTriangles = orphanTris;
            result.snappedVertices = snapped;

            LogPostPackDensity(uv2, tris, positions, shells, mesh.name + " [postOrphan]");

            // ── Diagnostic: top longest UV2 edges (after fix) ──
            DiagnoseLongestEdges(uv2, tris, faceShellIds, vertChartId, 10);

            if (opts.postPackDensityCorrection)
            {
                ApplyPostPackDensityCorrectionToTarget(uv2, tris, positions, shells, vertChartId, mesh.name, 0d, packPadding,
                    minChartUv: MinCorrectedChartUv(result.resolution > 0 ? result.resolution : result.atlasWidth,
                        result.resolution > 0 ? result.resolution : result.atlasHeight,
                        result.atlasWidth > 0 ? opts.borderPadding : 0u));
                LogPostPackDensity(uv2, tris, positions, shells, mesh.name + " [postCorrection]");
            }

            // ── Border padding inset ──
            if (opts.borderPadding > 0 && result.atlasWidth > 0)
            {
                // Inset is computed against user-facing resolution, not the
                // oversampled internal atlas dims — otherwise border pixels
                // become sub-pixel in the final lightmap.
                uint refAtlasW = result.resolution > 0 ? result.resolution : result.atlasWidth;
                uint refAtlasH = result.resolution > 0 ? result.resolution : result.atlasHeight;
                ApplyBorderInset(uv2, opts.borderPadding, refAtlasW, refAtlasH);
                LogPostPackDensity(uv2, tris, positions, shells, mesh.name + " [postBorder]");
            }

            // ── Apply UV2 (channel 1 — Unity lightmap channel, mesh.uv2) ──
            // A lightmap UV outside [0,1] samples another chart: the result always stays inside.
            int clampedOutOfUnit = ClampUvsToUnit(uv2, out float overshoot);
            mesh.SetUVs(1, uv2);
            LogUnitClamp(UvtLog.Category.Repack, $"'{mesh.name}'", clampedOutOfUnit, overshoot,
                result.resolution > 0 ? result.resolution : result.atlasWidth);
            result.ok = true;

            LogAtlasUtilization("Atlas utilization", $"'{mesh.name}'", ComputeUv2CoverageFraction(uv2, tris), shells.Count);

            LogPostPackDensity(uv2, tris, positions, shells, mesh.name + " [final]");

            UvtLog.Verbose($"[xatlas] '{mesh.name}': atlas={result.atlasWidth}x{result.atlasHeight}, " +
                      $"charts={result.chartCount}, conflicts={conflicts}, orphans={orphanVerts}");
        }

        // Delegate signature for the pack step — lets RepackMultiCore share
        // its body between sync and async callers. Sync entry uses
        // <see cref="RunPackCancelableSync"/> which wraps the blocking call in
        // <c>Task.FromResult</c>; the async entry uses
        // <see cref="RunPackCancelableAsync"/> which yields to
        // EditorApplication.update so the editor keeps repainting.
        delegate Task<bool> PackFn(
            string label, int shellCount, uint internalRes, int internalOversample,
            int maxChartSize, uint padding, float texelsPerUnit, uint resolution,
            int bilinear, int blockAlign, int bruteForce,
            int rotateCharts, int rotateChartsToAxis, bool computeCharts);

        static Task<bool> RunPackCancelableSync(
            string label, int shellCount, uint internalRes, int internalOversample,
            int maxChartSize, uint padding, float texelsPerUnit, uint resolution,
            int bilinear, int blockAlign, int bruteForce,
            int rotateCharts, int rotateChartsToAxis, bool computeCharts)
            => Task.FromResult(RunPackCancelable(
                label, shellCount, internalRes, internalOversample,
                maxChartSize, padding, texelsPerUnit, resolution,
                bilinear, blockAlign, bruteForce,
                rotateCharts, rotateChartsToAxis, computeCharts));

        static Task<bool> RunPackCancelableAsyncDelegate(
            string label, int shellCount, uint internalRes, int internalOversample,
            int maxChartSize, uint padding, float texelsPerUnit, uint resolution,
            int bilinear, int blockAlign, int bruteForce,
            int rotateCharts, int rotateChartsToAxis, bool computeCharts)
            => RunPackCancelableAsync(
                label, shellCount, internalRes, internalOversample,
                maxChartSize, padding, texelsPerUnit, resolution,
                bilinear, blockAlign, bruteForce,
                rotateCharts, rotateChartsToAxis,
                computeCharts: computeCharts, pumpEditor: true);

        // ─────────────────────────────────────────────────────────────────
        // Repack multiple meshes into a single shared atlas.
        // All meshes are added to one xatlas session so their UV2 islands
        // are packed together without overlapping.
        // Sync entry — used by tests and any caller that cannot await.
        // Interactive callers should use <see cref="RepackMultiAsync"/> so the
        // editor main thread keeps repainting during xatlas's native pack.
        // ─────────────────────────────────────────────────────────────────
        public static RepackResult[] RepackMulti(Mesh[] meshes, RepackOptions opts)
            => RepackMultiCore(meshes, opts, RunPackCancelableSync, onWorker: false).GetAwaiter().GetResult();

        /// <summary>
        /// Async variant: the main thread is free during the whole pack, not only xatlas's native pack. The meshes
        /// are read on the main thread and their UV2 set there; the shells, ARAP, the density passes and reading the
        /// atlas back run on a worker, so Make Lightmap UVs holds the editor only for the reads.
        /// </summary>
        public static Task<RepackResult[]> RepackMultiAsync(Mesh[] meshes, RepackOptions opts)
            => RepackMultiCore(meshes, opts, RunPackCancelableAsyncDelegate, onWorker: true);

        // Pure work (arrays in, arrays out, no Unity object) on a worker for an interactive pack, in the call otherwise:
        // the sync wrapper (tests, batch) is already off the editor loop and must not wait on it.
        static Task OffMainThread(bool onWorker, Action work)
        {
            if (!onWorker) { work(); return Task.CompletedTask; }
            return Task.Run(work);
        }

        static async Task<RepackResult[]> RepackMultiCore(Mesh[] meshes, RepackOptions opts, PackFn packFn, bool onWorker)
        {
            int meshCount = meshes.Length;
            var results = new RepackResult[meshCount];
            // Unity objects are read here, on the main thread; the worker parts below use these.
            var names = new string[meshCount];
            for (int m = 0; m < meshCount; m++)
            {
                if (!meshes[m])
                {
                    results[m].error = "No mesh";
                    return results;
                }
                names[m] = meshes[m].name;
            }

            // ── Per-mesh pre-processing data ──
            var allUv0        = new Vector2[meshCount][];
            var allTris       = new int[meshCount][];
            var allPositions  = new Vector3[meshCount][];
            var allShells     = new List<UvShell>[meshCount];
            var allOverlap    = new List<List<int>>[meshCount];
            var allFaceShells = new uint[meshCount][];

            // Validate all meshes up-front (the reads on the main thread)
            for (int m = 0; m < meshCount; m++)
            {
                var mesh = meshes[m];
                allUv0[m] = mesh.uv;
                if (allUv0[m] == null || allUv0[m].Length == 0)
                {
                    results[m].error = "Mesh has no UV0";
                    return results;
                }
                allTris[m] = mesh.triangles;
                allPositions[m] = mesh.vertices;
            }

            await OffMainThread(onWorker, () =>
            {
                for (int m = 0; m < meshCount; m++)
                {
                    List<UvShell> shells;
                    List<List<int>> overlapGroups;
                    allFaceShells[m] = UvShellExtractor.BuildPerFaceShellIds(
                        allUv0[m], allTris[m], out shells, out overlapGroups);
                    allShells[m]  = shells;
                    allOverlap[m] = overlapGroups;

                    results[m].shellCount        = shells.Count;
                    results[m].overlapGroupCount  = overlapGroups.Count;
                    int overlapPairs = UvShellExtractor.CountAabbOverlaps(shells);
                    UvtLog.Verbose($"[xatlas] Pre-repack mesh {m}: {shells.Count} shells, " +
                        $"{overlapGroups.Count} overlap groups, {overlapPairs} overlapping pairs");

                    LogHardEdgeAnalysis(shells, allTris[m], allPositions[m], meshLabel: names[m]);
                }

                // RepackMulti can be invoked directly from the Repack tab (and
                // Weld is optional in the full pipeline), so normalize every
                // local UV0 copy at this API boundary instead of assuming a
                // previous stage ran.
                for (int m = 0; m < meshCount; m++)
                    results[m].flippedShells = NormalizeShellWinding(
                        allUv0[m], allTris[m], allShells[m]);
            });

            // Local UV0 copies (flattened) per mesh — fed to xatlas, mutated
            // by pre-pack passes (ARAP + density normalisation + perturbation);
            // mesh.uv is never touched.
            var allUvFlat = new float[meshCount][];

            // ── Single xatlas session for all meshes ──
            if (!TryAcquireNativeSession())
            {
                // Nothing was packed, so every mesh carries the same failure —
                // the per-mesh loop in the tool logs and skips each of them.
                for (int m = 0; m < meshCount; m++)
                    results[m].error = kSessionBusyError;
                return results;
            }
            try
            {
                int oversampleM = 0;
                uint internalResM = 0, internalPadM = 0;
                int totalShellsM = 0;
                bool prepared = false;
                await OffMainThread(onWorker, () =>
                {
                    XatlasNative.xatlasCreate();
                    // Add all meshes
                    for (int m = 0; m < meshCount; m++)
                    {
                        int vertCount = allPositions[m].Length;

                        float[] uvFlat = new float[vertCount * 2];
                        for (int i = 0; i < vertCount; i++)
                        {
                            uvFlat[i * 2]     = allUv0[m][i].x;
                            uvFlat[i * 2 + 1] = allUv0[m][i].y;
                        }
                        allUvFlat[m] = uvFlat;

                        // Pre-pack pipeline (same two stages as RepackSingle):
                        //   1. ARAP on stretched shells (Sander L²).
                        //   2. Texel density (per-shell uniform scale).
                        if (opts.reparameterizeStretchedShells)
                        {
                            ReparameterizeStretchedShells(opts, allShells[m], allTris[m], allPositions[m], uvFlat);
                        }

                    }

                    // The atlas has one coverage budget. Giving each mesh that full
                    // budget made tiny parts as large in UV as the main body, even
                    // though all of their charts were packed into the same atlas.
                    // Measure after every ARAP pass so a disabled coverage budget
                    // also preserves the batch's total prepared UV area.
                    if (opts.normalizeTexelDensity)
                        TexelDensityNormalizer.NormalizeBatch(allUvFlat, allShells, allTris,
                            allPositions, opts.targetUvCoverage);

                    foreach (var shells in allShells) if (shells != null) totalShellsM += shells.Count;
                    if (!TryResolveBudgetedPackDimensions(opts, totalShellsM,
                            out oversampleM, out internalResM, out internalPadM, out string packError))
                    {
                        for (int m = 0; m < meshCount; m++) results[m].error = packError;
                        UvtLog.Warn(UvtLog.Category.Repack, $"[xatlas] {packError} — refusing to start pack.");
                        return;
                    }

                    for (int m = 0; m < meshCount; m++)
                    {
                        int vertCount = allPositions[m].Length;
                        int faceCount = allTris[m].Length / 3;
                        var uvFlat = allUvFlat[m];

                        // Diagnostic: predict xatlas Stage B amplification on
                        // the actual UVs we hand xatlas. See RepackSingle for
                        // the rationale on removing the previous Perturb call.
                        LogStageBRisk(uvFlat, allShells[m], allTris[m], internalResM, opts.texelsPerUnit, names[m], "prePack");

                        // Every shell is fed to xatlas as its own chart (UV2 is
                        // a unique-per-shell channel; the deleted "merge overlap
                        // tiles" mode produced shared lightmap regions for tile
                        // instances which is incorrect bake output).
                        uint[] indices = new uint[allTris[m].Length];
                        for (int i = 0; i < allTris[m].Length; i++)
                            indices[i] = (uint)allTris[m][i];
                        uint[] xatlasFaceShellIds = allFaceShells[m];
                        uint   xatlasFaceCount    = (uint)faceCount;

                        int addErr = XatlasNative.xatlasAddUvMesh(
                            uvFlat, (uint)vertCount,
                            indices, (uint)indices.Length,
                            xatlasFaceShellIds, xatlasFaceCount);

                        if (addErr != 0)
                        {
                            results[m].error = $"xatlasAddUvMesh error {addErr}";
                            return;
                        }
                    }
                    prepared = true;
                });
                if (!prepared) return results;

                // Pack all charts together into one atlas
                // See RepackSingle for oversample rationale (ceil-stretch fix)
                // and RunPackCancelable for cost-budget + cancel handling.
                double uvAreaM = 0.0;
                for (int m = 0; m < meshCount; m++) uvAreaM += UvArea(allUvFlat[m], allTris[m]);
                var packM = await PackFitted(packFn, "MultiMesh", meshCount == 1 ? meshes[0].name : $"{meshes[0].name} +{meshCount - 1}",
                    opts, totalShellsM, internalResM, oversampleM, internalPadM, uvAreaM);
                bool packedM = packM.packed;
                if (!packedM)
                {
                    bool cancelledM = UvProgress.CancelRequested;
                    for (int m = 0; m < meshCount; m++)
                    {
                        results[m].error = cancelledM ? "cancelled" : PackNotCompleted;
                        results[m].cancelled = cancelledM;
                    }
                    return results;
                }

                int outMeshCount = XatlasNative.xatlasGetMeshCount();
                if (outMeshCount == 0)
                {
                    for (int m = 0; m < meshCount; m++)
                        results[m].error = "xatlas returned 0 meshes";
                    return results;
                }

                uint atlasW = XatlasNative.xatlasGetAtlasWidth();
                uint atlasH = XatlasNative.xatlasGetAtlasHeight();
                uint totalCharts = XatlasNative.xatlasGetChartCount();

                // xatlas packs at the internal oversample: its atlas is that many times the output pixels.
                int jointOversample = Math.Max(1, oversampleM);
                UvtLog.Info($"[xatlas] Joint atlas: {atlasW}x{atlasH}" +
                    (jointOversample > 1 ? $" at {jointOversample}× internal oversample ({(atlasW + jointOversample - 1) / jointOversample}x{(atlasH + jointOversample - 1) / jointOversample} output px before any scale to the {packM.resolution} px atlas)" : "") +
                    $", total_charts={totalCharts}, meshes={outMeshCount}");
                uint resolutionM = packM.resolution;

                // ── Per-mesh output extraction ──
                var allUv2 = new Vector2[meshCount][];
                var allChartIds = new uint[meshCount][];

                // Reading the atlas back and the density, border and clamp passes are pure: on a worker.
                await OffMainThread(onWorker, () =>
                {
                    for (int m = 0; m < meshCount; m++)
                    {
                        int vertCount = allPositions[m].Length;
                        int faceCount = allTris[m].Length / 3;

                        results[m].atlasWidth  = atlasW;
                        results[m].atlasHeight = atlasH;
                        results[m].resolution  = resolutionM;

                        int outVertCount  = XatlasNative.xatlasGetOutputVertexCount(m);
                        int outIndexCount = XatlasNative.xatlasGetOutputIndexCount(m);

                        if (outVertCount == 0 || outIndexCount == 0)
                        {
                            results[m].error = $"xatlas output empty for mesh {m}: verts={outVertCount}, idx={outIndexCount}";
                            continue;
                        }

                        uint[]  outXref  = new uint[outVertCount];
                        float[] outUV    = new float[outVertCount * 2];
                        uint[]  outChart = new uint[outVertCount];
                        uint[]  outIdx   = new uint[outIndexCount];

                        XatlasNative.xatlasGetOutputVertexData(m, outXref, outUV, outChart, outVertCount);
                        XatlasNative.xatlasGetOutputIndices(m, outIdx, outIndexCount);

                        LogRawXatlasDensity(outUV, outChart, outIdx, outVertCount, outIndexCount, names[m]);

                        results[m].chartCount = (uint)outVertCount; // per-mesh chart count approximation

                        // Assign UV2
                        Vector2[] uv2;
                        uint[] vertChartId;
                        int conflicts;
                        AssignUv2(vertCount, faceCount, allTris[m],
                                  outVertCount, outXref, outUV, outChart,
                                  outIndexCount, outIdx,
                                  out uv2, out vertChartId, out conflicts);
                        results[m].conflictVertices = conflicts;

                        LogPostPackDensity(uv2, allTris[m], allPositions[m], allShells[m], names[m] + " [postAssign]");

                        // Fix orphan vertices
                        int orphanVerts, orphanTris, snapped;
                        FixOrphanVertices(uv2, allTris[m], vertChartId, out orphanVerts, out orphanTris, out snapped);
                        results[m].orphanVertices  = orphanVerts;
                        results[m].orphanTriangles = orphanTris;
                        results[m].snappedVertices = snapped;

                        LogPostPackDensity(uv2, allTris[m], allPositions[m], allShells[m], names[m] + " [postOrphan]");

                        allUv2[m] = uv2;
                        allChartIds[m] = vertChartId;
                        results[m].ok = true;
                    }

                    double jointDensity = 0;
                    if (opts.postPackDensityCorrection && opts.normalizeTexelDensity)
                    {
                        // Tiny charts receive the largest ceil(extent) amplification.
                        // Weight the common median by surface area so a large count
                        // of screws/trim strips cannot set the density of the cabinet.
                        var densities = new List<(double density, double area)>();
                        double totalArea = 0;
                        for (int m = 0; m < meshCount; ++m)
                        {
                            if (allUv2[m] == null || !results[m].ok) continue;
                            var measured = MeasurePostPackDensities(allUv2[m], allTris[m], allPositions[m], allShells[m], out var areas);
                            for (int si = 0; si < measured.Length; ++si)
                            {
                                double density = measured[si];
                                if (!(density > 0 && IsFiniteD(density))) continue;
                                densities.Add((density, areas[si]));
                                totalArea += areas[si];
                            }
                        }
                        densities.Sort((a, b) => a.density.CompareTo(b.density));
                        double cumulativeArea = 0;
                        foreach (var sample in densities)
                        {
                            cumulativeArea += sample.area;
                            if (cumulativeArea < totalArea * .5) continue;
                            jointDensity = sample.density;
                            break;
                        }
                        UvtLog.Info(UvtLog.Category.Repack, $"[Density:batchCorrection] target={jointDensity:G6}, shells={densities.Count}");
                    }

                    // Every mesh's charts share the atlas, so a shrink keeps clear of all of
                    // them, and every mesh is corrected before any is inset or clamped.
                    if (opts.postPackDensityCorrection)
                    {
                        var clearanceUvs = new Vector2[meshCount][];
                        for (int m = 0; m < meshCount; m++)
                            if (results[m].ok) clearanceUvs[m] = allUv2[m];
                        var jointClearance = new UvChartClearance(clearanceUvs, allTris);
                        float jointMargin = PackPaddingInUv(internalPadM, atlasW, atlasH);
                        for (int m = 0; m < meshCount; m++)
                        {
                            if (allUv2[m] == null || !results[m].ok) continue;
                            ApplyPostPackDensityCorrectionToTarget(allUv2[m], allTris[m], allPositions[m], allShells[m],
                                allChartIds[m], names[m], jointDensity, jointMargin, jointClearance, m,
                                MinCorrectedChartUv(resolutionM > 0 ? resolutionM : atlasW, resolutionM > 0 ? resolutionM : atlasH,
                                    atlasW > 0 ? opts.borderPadding : 0u));
                            LogPostPackDensity(allUv2[m], allTris[m], allPositions[m], allShells[m], names[m] + " [postCorrection]");
                        }
                    }

                    // Apply UV2, border padding, and atlas-fill normalization
                    for (int m = 0; m < meshCount; m++)
                    {
                        if (allUv2[m] == null || !results[m].ok) continue;

                        if (opts.borderPadding > 0 && atlasW > 0)
                        {
                            // Inset against user-facing resolution, not oversampled atlas.
                            uint refAtlasW = resolutionM > 0 ? resolutionM : atlasW;
                            uint refAtlasH = resolutionM > 0 ? resolutionM : atlasH;
                            ApplyBorderInset(allUv2[m], opts.borderPadding, refAtlasW, refAtlasH);
                            LogPostPackDensity(allUv2[m], allTris[m], allPositions[m], allShells[m], names[m] + " [postBorder]");
                        }

                        int clampedM = ClampUvsToUnit(allUv2[m], out float overshootM);
                        LogUnitClamp(UvtLog.Category.Repack, $"'{names[m]}'", clampedM, overshootM,
                            resolutionM > 0 ? resolutionM : atlasW);

                        LogPostPackDensity(allUv2[m], allTris[m], allPositions[m], allShells[m], names[m] + " [final]");
                        LogAtlasUtilization($"Atlas utilization mesh {m}", $"'{names[m]}'",
                            ComputeUv2CoverageFraction(allUv2[m], allTris[m]), allShells[m].Count);
                    }
                });

                // The UV2 goes into the meshes back on the main thread.
                for (int m = 0; m < meshCount; m++)
                    if (allUv2[m] != null && results[m].ok) meshes[m].SetUVs(1, allUv2[m]);
            }
            finally
            {
                EndNativeSession();
            }

            return results;
        }

        // ─────────────────────────────────────────────────────────────────
        // Apply border inset: shrink all UV2 toward center to leave
        // borderPadding pixels of margin at atlas edges.
        // uv2 = uv2 * (1 - 2*inset) + inset
        // ─────────────────────────────────────────────────────────────────
        public static void ApplyBorderInset(Mesh mesh, int borderPaddingPx, uint atlasSize)
        {
            if (borderPaddingPx <= 0 || atlasSize == 0) return;

            var uv2List = new List<Vector2>();
            mesh.GetUVs(1, uv2List);
            if (uv2List.Count == 0) return;

            float inset = (float)borderPaddingPx / atlasSize;
            float scale = 1f - 2f * inset;

            if (scale <= 0f)
            {
                UvtLog.Warn($"[xatlas] Border padding {borderPaddingPx}px too large " +
                                 $"for atlas {atlasSize}px — skipping inset.");
                return;
            }

            var uv2 = uv2List.ToArray();
            for (int i = 0; i < uv2.Length; i++)
                uv2[i] = uv2[i] * scale + new Vector2(inset, inset);

            mesh.SetUVs(1, uv2);
        }

        public static Vector2[] ApplyBorderInset(Vector2[] uv2, int borderPaddingPx, uint atlasSize)
        {
            if (borderPaddingPx <= 0 || atlasSize == 0 || uv2 == null) return uv2;

            float inset = (float)borderPaddingPx / atlasSize;
            float scale = 1f - 2f * inset;
            if (scale <= 0f) return uv2;

            var result = new Vector2[uv2.Length];
            for (int i = 0; i < uv2.Length; i++)
                result[i] = uv2[i] * scale + new Vector2(inset, inset);
            return result;
        }

        // ─────────────────────────────────────────────────────────────────
        // Fix orphan vertices: xatlas gives chartIndex=0xFFFFFFFF and UV (0,0)
        // to the vertices of the faces it could not chart (faces without
        // area). Left there, every charted face that shares such a vertex
        // is drawn out into a spike across the atlas to its corner.
        //
        // An orphan takes its place from the placed vertices of its faces:
        // the mean of each face's placed corners, averaged over the faces.
        // A face with no placed corner says nothing. Orphans placed in one
        // pass place their neighbours in the next, until none is left that
        // touches a placed vertex. A group of orphans joined to no chart
        // stays at the corner: its faces have no area there either.
        // ─────────────────────────────────────────────────────────────────
        static void FixOrphanVertices(
            Vector2[] uv2, int[] tris, uint[] vertChartId,
            out int orphanVertCount, out int orphanTriCount, out int snappedCount)
        {
            var isOrphan = new bool[uv2.Length];
            orphanVertCount = 0;
            for (int v = 0; v < uv2.Length; v++)
            {
                if (vertChartId[v] != ORPHAN_CHART) continue;
                isOrphan[v] = true;
                orphanVertCount++;
            }
            orphanTriCount = 0;
            snappedCount = 0;
            if (orphanVertCount == 0)
                return;

            snappedCount = PlaceOrphans(uv2, tris, isOrphan, out orphanTriCount);
            UvtLog.Info(UvtLog.Category.Repack,
                $"[xatlas] {orphanVertCount} vertex(es) of {orphanTriCount} face(s) without area got no chart: "
                + $"{snappedCount} placed at their neighbours in a chart, {orphanVertCount - snappedCount} joined to no chart left at the atlas corner");
        }

        /// <summary>
        /// Moves each orphan vertex to the placed vertices of its faces, pass by pass outwards
        /// from the charts. Returns how many were placed; <paramref name="orphanFaceCount"/> is
        /// the number of faces with an orphan corner.
        /// </summary>
        internal static int PlaceOrphans(Vector2[] uv2, int[] tris, bool[] isOrphan, out int orphanFaceCount)
        {
            var open = new List<int>();
            for (int f = 0; f + 2 < tris.Length; f += 3)
                if (isOrphan[tris[f]] || isOrphan[tris[f + 1]] || isOrphan[tris[f + 2]])
                    open.Add(f);
            orphanFaceCount = open.Count;

            var placed = new bool[uv2.Length];
            for (int v = 0; v < uv2.Length; v++)
                placed[v] = !isOrphan[v];
            var sum = new Dictionary<int, Vector2>();
            var count = new Dictionary<int, int>();
            int total = 0;
            while (true)
            {
                sum.Clear();
                count.Clear();
                foreach (int f in open)
                {
                    int known = 0;
                    var mean = Vector2.zero;
                    for (int k = 0; k < 3; k++)
                    {
                        if (!placed[tris[f + k]]) continue;
                        mean += uv2[tris[f + k]];
                        known++;
                    }
                    if (known == 0 || known == 3) continue;
                    mean /= known;
                    for (int k = 0; k < 3; k++)
                    {
                        int v = tris[f + k];
                        if (placed[v]) continue;
                        sum[v] = sum.TryGetValue(v, out var was) ? was + mean : mean;
                        count[v] = count.TryGetValue(v, out int n) ? n + 1 : 1;
                    }
                }
                if (sum.Count == 0)
                    return total;
                foreach (var pair in sum)
                {
                    uv2[pair.Key] = pair.Value / count[pair.Key];
                    placed[pair.Key] = true;
                }
                total += sum.Count;
            }
        }

        // ─────────────────────────────────────────────────────────────────
        // Diagnostic: top longest UV2 edges
        // ─────────────────────────────────────────────────────────────────
        struct EdgeInfo
        {
            public int face;
            public int v0, v1;
            public uint shell;
            public uint chart0, chart1;
            public Vector2 uv2_0, uv2_1;
            public float length;
        }

        static void DiagnoseLongestEdges(Vector2[] uv2, int[] tris, uint[] faceShellIds,
                                          uint[] vertChartId, int topN)
        {
            int faceCount = tris.Length / 3;
            var longest = new List<EdgeInfo>(topN + 1);
            float minKeep = 0f;

            for (int f = 0; f < faceCount; f++)
            {
                int i0 = tris[f * 3], i1 = tris[f * 3 + 1], i2 = tris[f * 3 + 2];
                uint shell = faceShellIds[f];
                CheckEdge(longest, ref minKeep, topN, f, i0, i1, shell, uv2, vertChartId);
                CheckEdge(longest, ref minKeep, topN, f, i1, i2, shell, uv2, vertChartId);
                CheckEdge(longest, ref minKeep, topN, f, i2, i0, shell, uv2, vertChartId);
            }

            longest.Sort((a, b) => b.length.CompareTo(a.length));
        }

        static void CheckEdge(List<EdgeInfo> list, ref float minKeep, int topN,
                               int face, int v0, int v1, uint shell,
                               Vector2[] uv2, uint[] vertChartId)
        {
            float len = (uv2[v0] - uv2[v1]).magnitude;
            if (len <= minKeep && list.Count >= topN) return;

            list.Add(new EdgeInfo
            {
                face = face, v0 = v0, v1 = v1, shell = shell,
                chart0 = vertChartId != null && v0 < vertChartId.Length ? vertChartId[v0] : ORPHAN_CHART,
                chart1 = vertChartId != null && v1 < vertChartId.Length ? vertChartId[v1] : ORPHAN_CHART,
                uv2_0 = uv2[v0], uv2_1 = uv2[v1], length = len,
            });

            if (list.Count > topN)
            {
                list.Sort((a, b) => b.length.CompareTo(a.length));
                list.RemoveAt(list.Count - 1);
                minKeep = list[list.Count - 1].length;
            }
        }

        // ─────────────────────────────────────────────────────────────────
        // Border padding inset: shrink UV layout away from atlas edges
        // uv = uv * (1 - 2*inset) + inset  where inset = borderPx / atlasSize
        // ─────────────────────────────────────────────────────────────────
        /// <summary>
        /// Clamps every UV2 coord into [0,1] in place. Returns the number of
        /// vertices that had at least one axis outside the unit square (only
        /// counts vertices, not axes, so a vert with both axes out is still 1).
        /// </summary>
        internal static int ClampUvsToUnit(Vector2[] uv2) => ClampUvsToUnit(uv2, out _);

        /// <summary>
        /// <see cref="ClampUvsToUnit(Vector2[])"/>; <paramref name="overshoot"/> is the
        /// farthest any coordinate lay outside [0,1], in UV units.
        /// </summary>
        internal static int ClampUvsToUnit(Vector2[] uv2, out float overshoot)
        {
            overshoot = 0f;
            if (uv2 == null) return 0;
            int n = 0;
            for (int i = 0; i < uv2.Length; i++)
            {
                Vector2 v = uv2[i];
                float outside = UnitOvershoot(v);
                if (outside > 0f)
                {
                    uv2[i] = new Vector2(Mathf.Clamp01(v.x), Mathf.Clamp01(v.y));
                    overshoot = Mathf.Max(overshoot, outside);
                    n++;
                }
            }
            return n;
        }

        /// <summary>How far <paramref name="uv"/> lies outside [0,1] on its farther axis; 0 inside.</summary>
        internal static float UnitOvershoot(Vector2 uv)
            => Mathf.Max(Mathf.Max(-uv.x, uv.x - 1f), Mathf.Max(Mathf.Max(-uv.y, uv.y - 1f), 0f));

        /// <summary>
        /// A clamp past half a texel of <paramref name="atlasSide"/> moved geometry, not
        /// rounding: the faces on those vertices are squashed against the atlas edge.
        /// </summary>
        internal static bool ClampSquashes(float overshoot, uint atlasSide)
            => overshoot * Math.Max(1u, atlasSide) > 0.5f;

        internal static void LogUnitClamp(UvtLog.Category category, string label, int clamped, float overshoot, uint atlasSide)
        {
            if (clamped == 0) return;
            float texels = overshoot * Math.Max(1u, atlasSide);
            if (ClampSquashes(overshoot, atlasSide))
                UvtLog.Warn(category, $"{label}: {clamped} UV2 vert(s) lay outside [0,1], up to {texels:F1} px at {atlasSide} px; "
                    + "clamped onto the atlas edge, their faces are squashed there");
            else
                UvtLog.Verbose(category, $"{label}: clamped {clamped} UV2 vert(s) into [0,1] (up to {texels:F2} px)");
        }

        static void ApplyBorderInset(Vector2[] uv2, uint borderPx, uint atlasW, uint atlasH)
        {
            float insetX = (float)borderPx / atlasW;
            float insetY = (float)borderPx / atlasH;
            float scaleX = 1f - 2f * insetX;
            float scaleY = 1f - 2f * insetY;

            if (scaleX <= 0f || scaleY <= 0f)
            {
                UvtLog.Warn($"[xatlas] Border padding {borderPx}px too large for atlas {atlasW}x{atlasH}");
                return;
            }

            for (int i = 0; i < uv2.Length; i++)
            {
                uv2[i] = new Vector2(
                    uv2[i].x * scaleX + insetX,
                    uv2[i].y * scaleY + insetY);
            }
        }

        // ─────────────────────────────────────────────────────────────────
        // UV2 assignment: majority vote per original vertex
        // ─────────────────────────────────────────────────────────────────
        internal static void AssignUv2(
            int vertCount, int faceCount, int[] tris,
            int outVertCount, uint[] outXref, float[] outUV, uint[] outChart,
            int outIndexCount, uint[] outIdx,
            out Vector2[] uv2, out uint[] vertChartId, out int conflictCount)
        {
            uv2 = new Vector2[vertCount];
            vertChartId = new uint[vertCount];
            conflictCount = 0;

            for (int i = 0; i < vertCount; i++)
                vertChartId[i] = ORPHAN_CHART;

            var vertEntries = new List<ChartUv2Entry>[vertCount];

            for (int i = 0; i < outVertCount; i++)
            {
                uint orig = outXref[i];
                if (orig >= (uint)vertCount) continue;

                var entry = new ChartUv2Entry
                {
                    chartId = outChart[i],
                    uv = new Vector2(outUV[i * 2], outUV[i * 2 + 1]),
                    triCount = 0
                };

                if (vertEntries[orig] == null)
                    vertEntries[orig] = new List<ChartUv2Entry>(2);

                bool found = false;
                var list = vertEntries[orig];
                for (int j = 0; j < list.Count; j++)
                {
                    if (list[j].chartId == entry.chartId)
                    {
                        found = true;
                        break;
                    }
                }
                if (!found)
                    list.Add(entry);
            }

            int outFaceCount = outIndexCount / 3;
            for (int f = 0; f < outFaceCount; f++)
            {
                uint chart = outChart[outIdx[f * 3]];
                IncrementChartTriCount(vertEntries, outXref[outIdx[f * 3 + 0]], chart);
                IncrementChartTriCount(vertEntries, outXref[outIdx[f * 3 + 1]], chart);
                IncrementChartTriCount(vertEntries, outXref[outIdx[f * 3 + 2]], chart);
            }

            for (int v = 0; v < vertCount; v++)
            {
                var list = vertEntries[v];
                if (list == null || list.Count == 0) continue;

                if (list.Count == 1)
                {
                    uv2[v] = list[0].uv;
                    vertChartId[v] = list[0].chartId;
                    continue;
                }

                conflictCount++;
                // A chart wins over no chart whatever the face counts: the faces xatlas left
                // out have no area, and their (0,0) would draw the charted faces to the corner.
                int bestIdx = 0;
                for (int j = 1; j < list.Count; j++)
                {
                    bool chartedBest = list[bestIdx].chartId != ORPHAN_CHART;
                    bool charted = list[j].chartId != ORPHAN_CHART;
                    if (charted != chartedBest ? charted : list[j].triCount > list[bestIdx].triCount)
                        bestIdx = j;
                }
                uv2[v] = list[bestIdx].uv;
                vertChartId[v] = list[bestIdx].chartId;
            }
        }

        struct ChartUv2Entry
        {
            public uint chartId;
            public Vector2 uv;
            public int triCount;
        }

        static void IncrementChartTriCount(List<ChartUv2Entry>[] entries, uint origVert, uint chart)
        {
            if (origVert >= (uint)entries.Length) return;
            var list = entries[origVert];
            if (list == null) return;
            for (int j = 0; j < list.Count; j++)
            {
                if (list[j].chartId == chart)
                {
                    var e = list[j]; e.triCount++; list[j] = e;
                    return;
                }
            }
        }
    }
}
