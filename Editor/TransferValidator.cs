// TransferValidator.cs — Post-transfer quality validation
// Checks: inverted triangles, stretch outliers, zero-area, OOB vertices
// Called after GroupedShellTransfer.Transfer(), before Apply.

using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace SashaRX.MeshLab
{
    public static class TransferValidator
    {
        // ─── Per-triangle issue flags ───
        [System.Flags]
        public enum TriIssue
        {
            None          = 0,
            Inverted      = 1 << 0,   // UV2 winding flipped vs UV0
            Stretched     = 1 << 1,   // area ratio outlier vs shell median
            ZeroArea      = 1 << 2,   // degenerate UV2 triangle
            OutOfBounds   = 1 << 3,   // any vertex outside 0-1
            Overlap       = 1 << 4,   // UV2 shell overlap with another shell
            TexelDensity  = 1 << 5,   // areaWorld/areaUV2 ratio outlier (suspicious texel density)
        }

        public class ValidationReport
        {
            public int totalTriangles;
            public int invertedCount;
            public int stretchedCount;
            public int zeroAreaCount;
            public int oobCount;
            public int cleanCount;

            // UV2 shell overlap (diff-source only — these are real problems)
            public int overlapShellPairs;       // number of diff-src shell pairs with actual tri overlap
            public int overlapTriangleCount;    // triangles involved in diff-src overlaps

            // Same-source overlap (expected for tiling/symmetric geometry — informational only)
            public int overlapSameSrcPairs;
            public int overlapSameSrcTriCount;

            // So many faces lie on one another that not every pair was looked at: the four counts
            // above are the least there is, and no overlap found is no proof that there is none.
            public bool overlapScanUnfinished;

            // Texel density (areaWorld/areaUV2)
            public int texelDensityBadCount;    // triangles with suspicious world/UV2 ratio
            public float texelDensityMedian;    // median areaWorld/areaUV2 across all triangles

            // Per-triangle data for visualization
            public TriIssue[] perTriangle;

            // Per-triangle stretch ratio (areaUV2/areaUV0), NaN if UV0 degenerate
            public float[] stretchRatios;

            // Per-triangle texel density ratio (areaWorld/areaUV2), NaN if UV2 degenerate
            public float[] texelDensityRatios;

            // Shell-level stats
            [System.Obsolete("Nothing in Mesh Lab uses it; it goes in a later version.")]
            public float[] shellMedianStretch;   // indexed by target shell
            [System.Obsolete("Nothing in Mesh Lab uses it; it goes in a later version.")]
            public int[] shellInvertedCount;

            [System.Obsolete("Nothing in Mesh Lab uses it; it goes in a later version.")]
            public bool HasIssues => invertedCount > 0 || stretchedCount > 0
                                  || zeroAreaCount > 0 || oobCount > 0
                                  || overlapShellPairs > 0;  // diff-src only

            [System.Obsolete("Nothing in Mesh Lab uses it; it goes in a later version.")]
            public string Summary =>
                $"Tri:{totalTriangles} Clean:{cleanCount} " +
                $"Inv:{invertedCount} Stretch:{stretchedCount} " +
                $"Zero:{zeroAreaCount} OOB:{oobCount}" +
                (texelDensityBadCount > 0 ? $" TxlBad:{texelDensityBadCount}" : "") +
                (overlapShellPairs > 0 ? $" Ovlp:{overlapShellPairs}pairs/{overlapTriangleCount}tri" : "") +
                (overlapSameSrcPairs > 0 ? $" SameSrcOvlp:{overlapSameSrcPairs}pairs(ok)" : "");
        }

        /// <summary>
        /// Validate transfer result. Compares UV0 and UV2 per-triangle.
        /// stretchThreshold: ratio deviation from shell median to flag (e.g. 3.0 = 3x median)
        /// </summary>
        public static ValidationReport Validate(
            Mesh targetMesh,
            Vector2[] uv2,
            GroupedShellTransfer.TransferResult transferResult = null,
            float stretchThreshold = 3.0f,
            float texelDensityThreshold = 200.0f)
        {
            var uv0 = new List<Vector2>();
            targetMesh.GetUVs(0, uv0);
            return Validate(targetMesh.triangles, targetMesh.vertices, uv0.ToArray(), uv2, transferResult, stretchThreshold, texelDensityThreshold);
        }

        /// <summary>The same over the mesh's arrays: it touches no Unity object, so it may run on a worker.</summary>
        internal static ValidationReport Validate(
            int[] tris, Vector3[] verts, Vector2[] uv0,
            Vector2[] uv2,
            GroupedShellTransfer.TransferResult transferResult = null,
            float stretchThreshold = 3.0f,
            float texelDensityThreshold = 200.0f)
        {
            int faceCount = tris.Length / 3;

            var report = new ValidationReport
            {
                totalTriangles = faceCount,
                perTriangle = new TriIssue[faceCount],
                stretchRatios = new float[faceCount],
                texelDensityRatios = new float[faceCount],
            };

            // ── Phase 1: Per-triangle metrics ──
            var areaUv0 = new float[faceCount];
            var areaUv2 = new float[faceCount];
            var areaWorld = new float[faceCount];
            var windingUv0 = new float[faceCount]; // signed area
            var windingUv2 = new float[faceCount];

            for (int f = 0; f < faceCount; f++)
            {
                int i0 = tris[f * 3], i1 = tris[f * 3 + 1], i2 = tris[f * 3 + 2];

                if (i0 < uv0.Length && i1 < uv0.Length && i2 < uv0.Length)
                {
                    windingUv0[f] = SignedArea2D(uv0[i0], uv0[i1], uv0[i2]);
                    areaUv0[f] = Mathf.Abs(windingUv0[f]);
                }

                if (i0 < uv2.Length && i1 < uv2.Length && i2 < uv2.Length)
                {
                    windingUv2[f] = SignedArea2D(uv2[i0], uv2[i1], uv2[i2]);
                    areaUv2[f] = Mathf.Abs(windingUv2[f]);
                }

                // World-space triangle area
                if (i0 < verts.Length && i1 < verts.Length && i2 < verts.Length)
                {
                    Vector3 cross = Vector3.Cross(verts[i1] - verts[i0], verts[i2] - verts[i0]);
                    areaWorld[f] = cross.magnitude * 0.5f;
                }

                // Stretch ratio (UV2 vs UV0)
                if (areaUv0[f] > 1e-10f)
                    report.stretchRatios[f] = areaUv2[f] / areaUv0[f];
                else
                    report.stretchRatios[f] = float.NaN;

                // Texel density ratio (world area / UV2 area)
                if (areaUv2[f] > 1e-10f)
                    report.texelDensityRatios[f] = areaWorld[f] / areaUv2[f];
                else
                    report.texelDensityRatios[f] = float.NaN;
            }

            // ── Phase 2: Compute per-shell median stretch ──
            // Use target shell info from transferResult if available
            int[] vertShell = transferResult?.vertexToSourceShell;
            int[] triShell = null; // target shell per triangle

            if (vertShell != null)
            {
                // Determine triangle shell by majority vote over all 3 vertices.
                // If no majority exists, fallback to the first valid vertex shell, else -1.
                triShell = new int[faceCount];
                var shellStretchLists = new Dictionary<int, List<float>>();

                for (int f = 0; f < faceCount; f++)
                {
                    int i0 = tris[f * 3];
                    int i1 = tris[f * 3 + 1];
                    int i2 = tris[f * 3 + 2];

                    int sh0 = (i0 < vertShell.Length) ? vertShell[i0] : -1;
                    int sh1 = (i1 < vertShell.Length) ? vertShell[i1] : -1;
                    int sh2 = (i2 < vertShell.Length) ? vertShell[i2] : -1;

                    int sh;
                    if (sh0 >= 0 && (sh0 == sh1 || sh0 == sh2))
                    {
                        sh = sh0;
                    }
                    else if (sh1 >= 0 && sh1 == sh2)
                    {
                        sh = sh1;
                    }
                    else if (sh0 >= 0)
                    {
                        sh = sh0;
                    }
                    else if (sh1 >= 0)
                    {
                        sh = sh1;
                    }
                    else if (sh2 >= 0)
                    {
                        sh = sh2;
                    }
                    else
                    {
                        sh = -1;
                    }

                    triShell[f] = sh;

                    float sr = report.stretchRatios[f];
                    if (!float.IsNaN(sr) && sh >= 0)
                    {
                        if (!shellStretchLists.TryGetValue(sh, out var list))
                        {
                            list = new List<float>();
                            shellStretchLists[sh] = list;
                        }
                        list.Add(sr);
                    }
                }

                // Compute medians
                var shellMedians = new Dictionary<int, float>();
                foreach (var kv in shellStretchLists)
                {
                    kv.Value.Sort();
                    shellMedians[kv.Key] = kv.Value[kv.Value.Count / 2];
                }

                // Flag stretch outliers
                for (int f = 0; f < faceCount; f++)
                {
                    float sr = report.stretchRatios[f];
                    if (float.IsNaN(sr)) continue;
                    int sh = triShell[f];
                    if (sh >= 0 && shellMedians.TryGetValue(sh, out float median) && median > 1e-10f)
                    {
                        float ratio = sr / median;
                        if (ratio > stretchThreshold || ratio < 1f / stretchThreshold)
                            report.perTriangle[f] |= TriIssue.Stretched;
                    }
                }
            }

            // ── Phase 3: Flag issues ──
            for (int f = 0; f < faceCount; f++)
            {
                int i0 = tris[f * 3], i1 = tris[f * 3 + 1], i2 = tris[f * 3 + 2];

                // Inverted: UV2 has negative winding (bad for lightmaps).
                // Note: UV0 may intentionally have negative winding (mirrored shells
                // for texture tiling), so we check UV2 sign alone, not vs UV0.
                if (Mathf.Abs(windingUv2[f]) > 1e-10f && windingUv2[f] < 0f)
                    report.perTriangle[f] |= TriIssue.Inverted;

                // Zero area UV2
                if (areaUv2[f] < 1e-10f && areaUv0[f] > 1e-10f)
                    report.perTriangle[f] |= TriIssue.ZeroArea;

                // Out of bounds
                for (int j = 0; j < 3; j++)
                {
                    int vi = tris[f * 3 + j];
                    if (vi < uv2.Length)
                    {
                        var uv = uv2[vi];
                        if (uv.x < -0.01f || uv.x > 1.01f || uv.y < -0.01f || uv.y > 1.01f)
                        {
                            report.perTriangle[f] |= TriIssue.OutOfBounds;
                            break;
                        }
                    }
                }
            }

            // ── Phase 4: Texel density outliers ──
            {
                // Compute global median texel density
                var validDensities = new List<float>();
                for (int f = 0; f < faceCount; f++)
                {
                    if (!float.IsNaN(report.texelDensityRatios[f]))
                        validDensities.Add(report.texelDensityRatios[f]);
                }
                if (validDensities.Count > 0)
                {
                    validDensities.Sort();
                    report.texelDensityMedian = validDensities[validDensities.Count / 2];

                    // Flag outliers: ratio > texelDensityThreshold × median
                    float median = report.texelDensityMedian;
                    if (median > 1e-10f)
                    {
                        for (int f = 0; f < faceCount; f++)
                        {
                            float td = report.texelDensityRatios[f];
                            if (float.IsNaN(td)) continue;
                            float ratio = td / median;
                            if (ratio > texelDensityThreshold || ratio < 1f / texelDensityThreshold)
                                report.perTriangle[f] |= TriIssue.TexelDensity;
                        }
                    }
                }
            }

            // ── Count ──
            for (int f = 0; f < faceCount; f++)
            {
                var fl = report.perTriangle[f];
                if (fl == TriIssue.None) report.cleanCount++;
                if ((fl & TriIssue.Inverted) != 0) report.invertedCount++;
                if ((fl & TriIssue.Stretched) != 0) report.stretchedCount++;
                if ((fl & TriIssue.ZeroArea) != 0) report.zeroAreaCount++;
                if ((fl & TriIssue.OutOfBounds) != 0) report.oobCount++;
                if ((fl & TriIssue.TexelDensity) != 0) report.texelDensityBadCount++;
            }

            return report;
        }

        // ═══════════════════════════════════════════════════════════
        //  UV2 Shell Overlap Detection
        //  Extracts UV2 shells and takes the faces of different shells
        //  that share area from the atlas scan, UvAtlasDiagnostics.
        // ═══════════════════════════════════════════════════════════

        static readonly string[] kMethodNames = { "interp", "xform", "merged", "?" };

        public static void DetectUv2Overlaps(Mesh targetMesh, Vector2[] uv2,
            ValidationReport report,
            GroupedShellTransfer.TransferResult transferResult = null,
            bool log = true)
        {
            if (uv2 == null || uv2.Length == 0) return;
            DetectUv2Overlaps(targetMesh.triangles, uv2, report, transferResult, log, CancellationToken.None);
        }

        /// <summary>The same over the mesh's triangles: it touches no Unity object, so it may run on a worker.</summary>
        internal static void DetectUv2Overlaps(int[] tris, Vector2[] uv2,
            ValidationReport report,
            GroupedShellTransfer.TransferResult transferResult,
            bool log,
            CancellationToken token)
        {
            if (uv2 == null || uv2.Length == 0) return;

            // Extract UV2 shells
            var shells = UvShellExtractor.Extract(uv2, tris);
            if (shells.Count < 2) return;
            token.ThrowIfCancellationRequested();

            // ── Pre-build: UV2 shell → dominant target shell + source shell + method ──
            int[] uv2ShellToTargetShell = null;
            int[] uv2ShellToSourceShell = null;
            int[] uv2ShellMethod = null;

            if (transferResult?.faceToTargetShell != null &&
                transferResult?.targetShellToSourceShell != null &&
                transferResult?.targetShellMethod != null)
            {
                uv2ShellToTargetShell = new int[shells.Count];
                uv2ShellToSourceShell = new int[shells.Count];
                uv2ShellMethod = new int[shells.Count];

                for (int si = 0; si < shells.Count; si++)
                {
                    // Find dominant target shell for this UV2 shell
                    var tgtShellCounts = new Dictionary<int, int>();
                    foreach (int f in shells[si].faceIndices)
                    {
                        if (f < transferResult.faceToTargetShell.Length)
                        {
                            int ts = transferResult.faceToTargetShell[f];
                            if (ts >= 0)
                            {
                                tgtShellCounts.TryGetValue(ts, out int cnt);
                                tgtShellCounts[ts] = cnt + 1;
                            }
                        }
                    }

                    int bestTs = -1, bestCnt = 0;
                    foreach (var kv in tgtShellCounts)
                        if (kv.Value > bestCnt) { bestTs = kv.Key; bestCnt = kv.Value; }

                    uv2ShellToTargetShell[si] = bestTs;
                    uv2ShellToSourceShell[si] = (bestTs >= 0 && bestTs < transferResult.targetShellToSourceShell.Length)
                        ? transferResult.targetShellToSourceShell[bestTs] : -1;
                    uv2ShellMethod[si] = (bestTs >= 0 && bestTs < transferResult.targetShellMethod.Length)
                        ? transferResult.targetShellMethod[bestTs] : 3;
                }
            }

            var shellOf = new int[uv2.Length];
            for (int si = 0; si < shells.Count; si++)
                foreach (int v in shells[si].vertexIndices) shellOf[v] = si;

            // Shells that only touch share no area: a chart cut by a hard edge, whose vertices are
            // doubled there, is two of them with one edge in the same place.
            var scan = UvAtlasDiagnostics.Measure(new RemeshNative.Geometry { uv = uv2, indices = tris, charts = shellOf }, token,
                comparisonBudget: GroupedShellTransfer.OverlapScanBudget(tris.Length / 3), collectConflicts: true,
                crossChartOnly: true, chargeSameChart: false);
            report.overlapScanUnfinished = !scan.complete;

            int overlapPairsDiffSrc = 0;
            int overlapPairsSameSrc = 0;
            var overlapTrisDiffSrc = new HashSet<int>();
            var overlapTrisSameSrc = new HashSet<int>();

            // Diagnostic accumulators
            int ovlpInterp = 0, ovlpXform = 0, ovlpMerged = 0;
            var overlapDetails = new List<string>();

            // How many pairs of faces each pair of shells overlaps by, a pair as (lower, higher) packed.
            var facePairs = new Dictionary<long, int>(PackedKeyComparer.Instance);
            foreach (var (a, b) in scan.conflicts)
            {
                int shellA = shellOf[tris[a * 3]], shellB = shellOf[tris[b * 3]];
                var overlapping = SameSource(shellA, shellB) ? overlapTrisSameSrc : overlapTrisDiffSrc;
                overlapping.Add(a);
                overlapping.Add(b);
                long pair = (long)Mathf.Min(shellA, shellB) << 32 | (uint)Mathf.Max(shellA, shellB);
                facePairs.TryGetValue(pair, out int count);
                facePairs[pair] = count + 1;
            }

            var shellPairs = new List<long>(facePairs.Keys);
            shellPairs.Sort();
            foreach (long pair in shellPairs)
            {
                int i = (int)(pair >> 32), j = (int)(pair & 0xffffffff);
                bool sameSrc = SameSource(i, j);
                if (sameSrc) overlapPairsSameSrc++;
                else         overlapPairsDiffSrc++;

                // ── Diagnostic: classify this overlap pair ──
                if (uv2ShellMethod == null) continue;
                int mI = uv2ShellMethod[i], mJ = uv2ShellMethod[j];

                // Count method involvement (diff-src only)
                if (!sameSrc)
                {
                    if (mI == 1 || mJ == 1) ovlpXform++;
                    else if (mI == 2 || mJ == 2) ovlpMerged++;
                    else ovlpInterp++;
                }

                // Log first 10 pairs in detail
                if (overlapDetails.Count < 10)
                {
                    overlapDetails.Add($"  {Described(i)} vs {Described(j)}: {facePairs[pair]} tri-pairs, " +
                        (sameSrc ? "SAME-SRC(ok)" : "diff-src"));
                }
            }

            report.overlapShellPairs = overlapPairsDiffSrc;
            report.overlapTriangleCount = overlapTrisDiffSrc.Count;
            report.overlapSameSrcPairs = overlapPairsSameSrc;
            report.overlapSameSrcTriCount = overlapTrisSameSrc.Count;

            // Mark only diff-src overlapping triangles in perTriangle flags
            if (report.perTriangle != null)
            {
                foreach (int f in overlapTrisDiffSrc)
                    if (f < report.perTriangle.Length)
                    {
                        // A triangle Validate counted clean is not clean once it overlaps.
                        if (report.perTriangle[f] == TriIssue.None && report.cleanCount > 0) report.cleanCount--;
                        report.perTriangle[f] |= TriIssue.Overlap;
                    }
            }

            if (!log) return;

            if (report.overlapScanUnfinished)
            {
                UvtLog.Warn("[Validator] UV2 overlap: so many faces lie on one another that not every pair was looked at; " +
                    "what follows is the least there is.");
            }

            if (overlapPairsDiffSrc > 0)
            {
                UvtLog.Warn($"[Validator] UV2 overlap (diff-src): {overlapPairsDiffSrc} shell pairs, " +
                    $"{overlapTrisDiffSrc.Count} triangles affected");
            }

            if (overlapPairsSameSrc > 0)
            {
                UvtLog.Info($"[Validator] UV2 overlap (same-src, expected): {overlapPairsSameSrc} shell pairs, " +
                    $"{overlapTrisSameSrc.Count} triangles — tiling/symmetric geometry");
            }

            if ((overlapPairsDiffSrc > 0 || overlapPairsSameSrc > 0) && uv2ShellMethod != null)
            {
                int totalPairs = overlapPairsDiffSrc + overlapPairsSameSrc;
                if (overlapPairsDiffSrc > 0)
                {
                    UvtLog.Warn($"[Validator] Diff-src breakdown: " +
                        $"interp-only:{ovlpInterp} xform-involved:{ovlpXform} " +
                        $"merged-involved:{ovlpMerged}");
                }
                foreach (var detail in overlapDetails)
                {
                    bool isSameSrc = detail.Contains("SAME-SRC");
                    if (isSameSrc)
                        UvtLog.Verbose($"[Validator]{detail}");
                    else
                        UvtLog.Warn($"[Validator]{detail}");
                }
                if (totalPairs > overlapDetails.Count)
                {
                    // Beside diff-src warnings the count left out stays in sight; beside same-src lines alone it is as quiet as they are.
                    string more = $"[Validator]  ... and {totalPairs - overlapDetails.Count} more pairs";
                    if (overlapPairsDiffSrc > 0) UvtLog.Info(more); else UvtLog.Verbose(more);
                }
            }

            bool SameSource(int i, int j) => uv2ShellToSourceShell != null
                && uv2ShellToSourceShell[i] >= 0 && uv2ShellToSourceShell[i] == uv2ShellToSourceShell[j];

            string Described(int si) => $"uv2sh[{si}]({kMethodNames[Mathf.Clamp(uv2ShellMethod[si], 0, 3)]}," +
                $"src{uv2ShellToSourceShell[si]},tgt{uv2ShellToTargetShell[si]},{shells[si].faceIndices.Count}f)";
        }

        static float SignedArea2D(Vector2 a, Vector2 b, Vector2 c)
        {
            return 0.5f * ((b.x - a.x) * (c.y - a.y) - (c.x - a.x) * (b.y - a.y));
        }
    }
}
