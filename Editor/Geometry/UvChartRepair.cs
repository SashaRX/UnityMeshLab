using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace SashaRX.MeshLab
{
    /// <summary>Cut conflicting UV faces into independent charts, preserving each
    /// triangle's authored UV shape and all source corners. Packing removes their
    /// former overlaps. No vertex is shared across the new chart boundaries.</summary>
    internal static class UvChartRepair
    {
        internal static RemeshNative.Geometry Apply(RemeshNative.Geometry geometry, RemeshSettings settings, CancellationToken token)
        {
            var report = UvAtlasDiagnostics.Measure(geometry, token, collectConflicts: true);
            if (!report.complete || report.invalidFaces > 0 || report.degenerateFaces > 0)
                throw new InvalidOperationException(FormattableString.Invariant(
                    $"UV atlas cannot be certified: complete={report.complete}, invalid={report.invalidFaces}, degenerate={report.degenerateFaces}, pairs={report.pairs}, comparisons={report.comparisons}."));
            if (report.pairs == 0) return geometry;
            var quality = UvChartQuality.Measure(geometry, token);
            var cuts = Cuts(report.conflicts, token);
            var repaired = CutOut(geometry, cuts, token);
            UvtLog.Info(UvtLog.Category.RemeshDiag,
                $"[UV] repair-cuts: baseline charts={geometry.chartCount}, overlapPairs={report.pairs}; cut charts={repaired.chartCount}. UV triangle shapes preserved.");
            if (!UvChartMerge.RepackForRepair(repaired, settings, token))
                throw new InvalidOperationException("UV overlap repair could not pack its seam cuts safely.");
            var check = UvAtlasDiagnostics.Measure(repaired, token);
            var post = UvChartQuality.Measure(repaired, token);
            UvAtlasDiagnostics.Log(repaired, "repair-after-pack (candidate)", token);
            if (!Accepts(check, post, quality)) {
                // Small chart bounds are ceil-rounded independently by xatlas.
                // Retry from pristine UV triangles, not the already stretched pack.
                // Keep the same stretch/overlap gates and user-facing padding.
                int limit = UvChartMerge.HighPrecisionLimit(repaired.chartCount, settings.textureResolution);
                int previous = 4;
                foreach (int requested in new[] { 8, 16, limit }) {
                    int precision = Math.Min(requested, limit);
                    if (precision <= previous) continue;
                    previous = precision;
                    token.ThrowIfCancellationRequested();
                    var precise = CutOut(geometry, cuts, token);
                    if (!UvChartMerge.RepackForRepair(precise, settings, token, precision)) continue;
                    repaired = precise;
                    check = UvAtlasDiagnostics.Measure(repaired, token);
                    post = UvChartQuality.Measure(repaired, token);
                    UvAtlasDiagnostics.Log(repaired, $"repair-high-precision {precision}x (candidate)", token);
                    if (Accepts(check, post, quality)) break;
                }
            }
            if (!Accepts(check, post, quality))
                throw new InvalidOperationException(FormattableString.Invariant(
                    $"UV overlap repair rejected: pairs={check.pairs}, complete={check.complete}, valid={post.valid}, mean={post.meanStretch:G6} (limit {Math.Max(1.15, quality.meanStretch * 1.1):G6}), worst={post.maxStretch:G6} (limit {Math.Max(4, quality.maxStretch * 1.1):G6})."));
            UvAtlasDiagnostics.Log(repaired, "repair-final", token);
            return repaired;
        }

        static bool Accepts(UvAtlasDiagnostics.Report report, UvChartQuality post, UvChartQuality original)
            => report.complete && report.pairs == 0 && post.valid &&
                post.meanStretch <= Math.Max(1.15, original.meanStretch * 1.1) &&
                post.maxStretch <= Math.Max(4, original.maxStretch * 1.1);

        /// <summary>Deterministic greedy vertex cover of the overlap graph. Each
        /// conflicting pair loses at least one face to a separate chart; clean chart
        /// interiors remain together. Input arrays are never modified.</summary>
        internal static RemeshNative.Geometry SplitConflicts(RemeshNative.Geometry g,
            List<(int a, int b)> conflicts, CancellationToken token) => CutOut(g, Cuts(conflicts, token), token);

        // The faces that get a chart of their own: the one with the most conflicts left first, of equals the lowest.
        static HashSet<int> Cuts(List<(int a, int b)> conflicts, CancellationToken token)
        {
            var neighbours = new Dictionary<int, List<int>>();
            void Link(int face, int other)
            {
                if (!neighbours.TryGetValue(face, out var list)) {
                    list = new List<int>();
                    neighbours.Add(face, list);
                }
                list.Add(other);
            }
            foreach (var (a, b) in conflicts) { Link(a, b); Link(b, a); }
            var degrees = new Dictionary<int, int>(neighbours.Count);
            var order = new SortedSet<(int negativeDegree, int face)>();
            foreach (var pair in neighbours) { degrees.Add(pair.Key, pair.Value.Count); order.Add((-pair.Value.Count, pair.Key)); }
            var cuts = new HashSet<int>();
            while (order.Count > 0)
            {
                token.ThrowIfCancellationRequested();
                var (negativeDegree, best) = order.Min;
                if (negativeDegree == 0) break;
                order.Remove((negativeDegree, best));
                cuts.Add(best);
                foreach (int other in neighbours[best]) {
                    if (cuts.Contains(other)) continue;
                    int degree = degrees[other];
                    order.Remove((-degree, other)); order.Add((1 - degree, other));
                    degrees[other] = degree - 1;
                }
            }
            return cuts;
        }

        // The geometry with each cut face in a chart of its own.
        static RemeshNative.Geometry CutOut(RemeshNative.Geometry g, HashSet<int> cuts, CancellationToken token)
        {
            var faceCharts = new int[g.indices.Length / 3];
            int chartCount = g.chartCount;
            for (int f = 0; f < faceCharts.Length; ++f)
                faceCharts[f] = cuts.Contains(f) ? chartCount++ : g.charts[g.indices[f * 3]];
            var remap = new Dictionary<(int vertex, int chart), int>();
            var positions = new List<Vector3>(); var uv = new List<Vector2>(); var charts = new List<int>();
            var normals = g.normals == null ? null : new List<Vector3>();
            var tangents = g.tangents == null ? null : new List<Vector4>();
            var indices = new int[g.indices.Length];
            for (int i = 0; i < indices.Length; ++i)
            {
                if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
                int v = g.indices[i], chart = faceCharts[i / 3];
                if (!remap.TryGetValue((v, chart), out int mapped)) {
                    mapped = positions.Count; remap.Add((v, chart), mapped);
                    positions.Add(g.positions[v]); uv.Add(g.uv[v]); charts.Add(chart);
                    normals?.Add(g.normals[v]); tangents?.Add(g.tangents[v]);
                }
                indices[i] = mapped;
            }
            // Removed charts can leave holes; compact in source-corner order.
            var ids = new Dictionary<int, int>();
            for (int v = 0; v < charts.Count; ++v) {
                if (!ids.TryGetValue(charts[v], out int compact)) {
                    compact = ids.Count;
                    ids.Add(charts[v], compact);
                }
                charts[v] = compact;
            }
            return new RemeshNative.Geometry {
                positions = positions.ToArray(), normals = normals?.ToArray(), tangents = tangents?.ToArray(),
                uv = uv.ToArray(), charts = charts.ToArray(), indices = indices, chartCount = ids.Count,
                originalChartCount = g.originalChartCount, originalSmallChartCount = g.originalSmallChartCount,
                draftUv = g.draftUv
            };
        }
    }
}
