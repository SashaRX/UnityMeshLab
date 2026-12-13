using System;
using System.Collections.Generic;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    /// <summary>
    /// Known defects in a copy of the independent UV2 reference. These are detector controls,
    /// not transfer outputs; every untouched chart provides a simultaneous negative control.
    /// </summary>
    internal static class SyntheticLodReferenceControls
    {
        internal static IEnumerable<string> Names(SyntheticLodReference.Case target)
        {
            yield return "none";
            yield return "offset-0.125-texel";
            yield return "offset-0.25-texel";
            yield return "offset-0.5-texel";
            yield return "offset-1-texel";
            yield return "offset-2-texel";
            yield return "single-corner-2-texel";
            yield return "mirror-chart";
            yield return "collapse-chart";
            yield return "out-of-bounds";
            if (target.triangles.Length == 0) yield break;
            var charts = SyntheticLodReference.Charts(target.source.positions, target.source.uv2, target.sourceTriangles, out _);
            int first = charts[target.vertexSource[target.triangles[0]]];
            foreach (int v in target.triangles)
                if (charts[target.vertexSource[v]] != first) { yield return "chart-overlap"; yield break; }
        }

        internal static Vector2[] Inject(SyntheticLodReference.Case target, string injection, int atlasWidth, int atlasHeight)
        {
            if (atlasWidth <= 0 || atlasHeight <= 0) throw new ArgumentOutOfRangeException(nameof(atlasWidth), "An atlas needs positive dimensions.");
            var uv = (Vector2[])target.reference.Clone();
            if (injection == "none") return uv;
            int corner = target.triangles[0];
            if (injection == "single-corner-2-texel") {
                uv[corner] += new Vector2(2f / atlasWidth, 0); return uv;
            }
            var charts = SyntheticLodReference.Charts(target.source.positions, target.source.uv2, target.sourceTriangles, out _);
            int selected = charts[target.vertexSource[corner]];
            Bounds(target, charts, selected, out var low, out var high);
            Vector2 offset = Vector2.zero;
            switch (injection) {
                case "offset-0.125-texel": offset.x = .125f / atlasWidth; break;
                case "offset-0.25-texel": offset.x = .25f / atlasWidth; break;
                case "offset-0.5-texel": offset.x = .5f / atlasWidth; break;
                case "offset-1-texel": offset.x = 1f / atlasWidth; break;
                case "offset-2-texel": offset.x = 2f / atlasWidth; break;
                case "out-of-bounds": offset.x = 2; break;
                case "mirror-chart": case "collapse-chart": break;
                case "chart-overlap":
                    int other = -1;
                    foreach (int v in target.triangles)
                        if (charts[target.vertexSource[v]] != selected) { other = charts[target.vertexSource[v]]; break; }
                    if (other < 0) throw new ArgumentException("Overlap control needs two reference charts.", nameof(target));
                    Bounds(target, charts, other, out var otherLow, out var otherHigh);
                    offset = (otherLow + otherHigh - low - high) * .5f;
                    break;
                default: throw new ArgumentException("Unknown UV2 injection: " + injection, nameof(injection));
            }
            for (int v = 0; v < uv.Length; v++) {
                if (charts[target.vertexSource[v]] != selected) continue;
                if (injection == "mirror-chart") uv[v] = new Vector2(low.x + high.x - uv[v].x, uv[v].y);
                else if (injection == "collapse-chart") uv[v] = (low + high) * .5f;
                else uv[v] += offset;
            }
            return uv;
        }

        static void Bounds(SyntheticLodReference.Case target, int[] charts, int chart, out Vector2 low, out Vector2 high)
        {
            low = new Vector2(float.PositiveInfinity, float.PositiveInfinity);
            high = new Vector2(float.NegativeInfinity, float.NegativeInfinity);
            foreach (int v in target.triangles) {
                if (charts[target.vertexSource[v]] != chart) continue;
                low = Vector2.Min(low, target.reference[v]); high = Vector2.Max(high, target.reference[v]);
            }
        }
    }
}
