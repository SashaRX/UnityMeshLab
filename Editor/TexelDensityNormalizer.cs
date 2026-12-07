// TexelDensityNormalizer.cs — pre-pack UV0 density correction.
//
// Single pass: per-shell uniform scale so each shell's UV-area is proportional
// to its 3D surface area, modulated by a global coverage budget that leaves
// slack for xatlas's bin-packing.
//
// Mutates the local uvFlat copy fed to xatlas. mesh.uv is never touched
// (project invariant).
//
// History: an earlier global non-uniform "unwrap aspect" pass scaled the
// overall UV0 bbox to 1:1 before this density pass. That pass was removed —
// xatlas does not require a 1:1 input UV0, and ARAP per-shell parameterization
// (when enabled) handles distortion at the correct level. Global anisotropic
// scale only ever fought ARAP's output. See repo history for the deletion
// rationale.

using System;
using System.Collections.Generic;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static class TexelDensityNormalizer
    {
        /// <summary>One coverage budget and density target for every mesh sharing an atlas.</summary>
        internal static int NormalizeBatch(float[][] uvFlat, List<UvShell>[] shells,
            int[][] tris, Vector3[][] positions, float targetCoverage = 0.75f)
        {
            double totalArea3D = 0, totalAreaUV = 0;
            for (int m = 0; m < uvFlat.Length; ++m)
            {
                MeasureAreas(uvFlat[m], shells[m], tris[m], positions[m],
                    out _, out _, out double area3D, out double areaUV);
                totalArea3D += area3D;
                totalAreaUV += areaUV;
            }
            if (totalArea3D < 1e-12 || !(totalAreaUV > 0)) return 0;
            double density = (targetCoverage > 0f && targetCoverage < 1f
                ? targetCoverage : totalAreaUV) / totalArea3D;
            int modified = 0;
            for (int m = 0; m < uvFlat.Length; ++m)
                modified += Normalize(uvFlat[m], shells[m], tris[m], positions[m],
                    targetCoverage: 0f, sharedDensity: density);
            UvtLog.Info(UvtLog.Category.Repack,
                $"[Density:batch] meshes={uvFlat.Length}, area3D={totalArea3D:G6}, target={density:G6}, coverageBudget={targetCoverage:G3}");
            return modified;
        }

        /// <summary>
        /// Per-shell uniform-scale density correction. Each shell is rescaled
        /// around its UV centroid so that UV-area / 3D-area is constant across
        /// shells, optionally clamped to a coverage budget.
        /// </summary>
        /// <param name="uvFlat">Flat UV0 array (vertexCount * 2 floats). Mutated in place.</param>
        /// <param name="shells">Per-mesh shells (read-only).</param>
        /// <param name="tris">Mesh triangle index buffer.</param>
        /// <param name="positions">Mesh vertex positions in mesh-local space.</param>
        /// <param name="scaleMin">Clamp on the per-shell scale for a shell with no edge to measure. Default 0.1.
        /// Other shells take their range from their edges (<see cref="ShellScaleRange"/>).</param>
        /// <param name="scaleMax">Clamp on the per-shell scale for a shell with no edge to measure. Default 10.</param>
        /// <param name="medianDensity">When true the density target is the median per-shell density (robust
        /// against outliers); when false it's the area-weighted average. Default false.</param>
        /// <param name="targetCoverage">After per-shell density normalisation, total UV area is rescaled
        /// to this fraction of [0,1]² so xatlas doesn't overflow the requested atlas resolution due to
        /// bin-packing slack. Default 0.75. ≤0 or ≥1 disables the budget step.</param>
        /// <param name="sharedDensity">Positive UV-area / 3D-area target supplied by a shared atlas.
        /// Overrides the per-mesh target and coverage budget. Zero keeps single-mesh behaviour.</param>
        /// <returns>Number of shells modified by the density pass.</returns>
        internal static int Normalize(
            float[] uvFlat,
            List<UvShell> shells,
            int[] tris,
            Vector3[] positions,
            float scaleMin = 0.1f,
            float scaleMax = 10f,
            bool medianDensity = false,
            float targetCoverage = 0.75f,
            double sharedDensity = 0d)
        {
            if (uvFlat == null || shells == null || shells.Count == 0) return 0;
            if (tris == null || positions == null) return 0;
            if (scaleMin <= 0f) scaleMin = 0.1f;
            if (scaleMax < scaleMin) scaleMax = scaleMin;

            int n = shells.Count;
            int uvLen = uvFlat.Length;
            int modifiedDensity = 0;

            // ── Density correction ──
            // Measure UV area + 3D area per shell, then apply per-shell uniform
            // scale so UV-area / 3D-area is constant across all shells,
            // modulated by the coverage budget.
            MeasureAreas(uvFlat, shells, tris, positions, out var area3DPerShell,
                out var areaUVPerShell, out double sumArea3D, out double sumAreaUV);

            // Any UV area is kept: a shell collapsed to a speck has a UV area far under 1e-12
            // and is the shell that needs the density most (ShellScaleRange).
            if (sumArea3D < 1e-12 || !(sumAreaUV > 0)) return 0;

            double densityTarget;
            bool hasSharedDensity = sharedDensity > 0d && !double.IsInfinity(sharedDensity);
            if (hasSharedDensity)
            {
                densityTarget = sharedDensity;
            }
            else if (medianDensity)
            {
                var densities = new List<double>(n);
                for (int si = 0; si < n; si++)
                {
                    double a3 = area3DPerShell[si];
                    double au = areaUVPerShell[si];
                    if (a3 > 1e-12 && au > 0)
                        densities.Add(au / a3);
                }
                if (densities.Count == 0) return 0;
                densities.Sort();
                densityTarget = densities[densities.Count / 2];
            }
            else
            {
                densityTarget = sumAreaUV / sumArea3D;
            }
            // Coverage budget: scale density target so total post-normalize UV
            // area equals targetCoverage fraction of [0,1]².
            if (!hasSharedDensity && targetCoverage > 0f && targetCoverage < 1f && sumArea3D > 1e-12)
                densityTarget = targetCoverage / sumArea3D;
            // Checked after the budget: a mesh whose every shell is collapsed has a tiny
            // density of its own, and the budget is what gives it its size.
            if (!(densityTarget > 0) || double.IsInfinity(densityTarget)) return 0;

            // ── Diagnostics: pre-normalize density distribution ──
            // Density (au/a3) ratio across shells before normalisation. A
            // wide spread means the artist UV0 had uneven density and the
            // density pass has meaningful work to do; a narrow spread means
            // the input was already near-uniform and the pass will look
            // visually like "only a global scale was applied".
            double preMin = double.MaxValue, preMax = 0.0, preSum = 0.0;
            int preCount = 0;
            for (int si = 0; si < n; si++)
            {
                double a3 = area3DPerShell[si];
                double au = areaUVPerShell[si];
                if (a3 < 1e-12 || !(au > 0)) continue;
                double d = au / a3;
                if (d < preMin) preMin = d;
                if (d > preMax) preMax = d;
                preSum += d;
                preCount++;
            }
            double preMean = preCount > 0 ? preSum / preCount : 0.0;
            double preRatio = (preMin > 1e-30 && preMax > 0.0) ? preMax / preMin : 0.0;

            // Scale-distribution + post-normalize density tracking. We log a
            // summary so the user can verify the pass actually did per-shell
            // work and didn't collapse into a single global scale.
            double scaleMinSeen = double.MaxValue;
            double scaleMaxSeen = 0.0;
            double postMin = double.MaxValue, postMax = 0.0, postSum = 0.0;
            int postCount = 0;

            for (int si = 0; si < n; si++)
            {
                double a3 = area3DPerShell[si];
                double au = areaUVPerShell[si];
                if (a3 < 1e-12 || !(au > 0)) continue;

                double desired = a3 * densityTarget;
                double scaleSq = desired / au;
                if (double.IsNaN(scaleSq) || double.IsInfinity(scaleSq) || scaleSq <= 0.0) continue;
                float scale = (float)Math.Sqrt(scaleSq);
                if (float.IsNaN(scale) || float.IsInfinity(scale)) continue;
                ShellScaleRange(shells[si], uvFlat, tris, positions, densityTarget, scaleMin, scaleMax,
                    out float lo, out float hi);
                scale = Mathf.Clamp(scale, lo, hi);

                // Track distribution before the early-skip (so a uniform-input
                // run reports scale≈1 spread, proving it was a no-op rather
                // than silently skipping with no signal).
                if (scale < scaleMinSeen) scaleMinSeen = scale;
                if (scale > scaleMaxSeen) scaleMaxSeen = scale;

                // Post-normalize density = (au * scale²) / a3 = desired / a3 = densityTarget.
                // We re-derive from scale to detect clamp distortion.
                double postDensity = (au * (double)scale * (double)scale) / a3;
                if (postDensity < postMin) postMin = postDensity;
                if (postDensity > postMax) postMax = postDensity;
                postSum += postDensity;
                postCount++;

                if (Mathf.Abs(scale - 1f) < 1e-4f) continue;

                var shell = shells[si];
                if (shell.vertexIndices == null || shell.vertexIndices.Count == 0) continue;

                // Uniform scale around the shell's UV centroid keeps the
                // centroid fixed (so the layout doesn't drift) and doesn't
                // distort the shape — ARAP's per-shell parameterization, if
                // it ran, is preserved.
                Vector2 c = Vector2.zero;
                int cn = 0;
                foreach (int v in shell.vertexIndices)
                {
                    int idx = v * 2;
                    if ((uint)(idx + 1) >= (uint)uvLen) continue;
                    c.x += uvFlat[idx];
                    c.y += uvFlat[idx + 1];
                    cn++;
                }
                if (cn == 0) continue;
                c.x /= cn;
                c.y /= cn;

                foreach (int v in shell.vertexIndices)
                {
                    int idx = v * 2;
                    if ((uint)(idx + 1) >= (uint)uvLen) continue;
                    uvFlat[idx]     = c.x + (uvFlat[idx]     - c.x) * scale;
                    uvFlat[idx + 1] = c.y + (uvFlat[idx + 1] - c.y) * scale;
                }
                modifiedDensity++;
            }

            double postMean = postCount > 0 ? postSum / postCount : 0.0;
            double postRatio = (postMin > 1e-30 && postMax > 0.0) ? postMax / postMin : 0.0;
            double scaleSpread = (scaleMinSeen < double.MaxValue && scaleMinSeen > 1e-30)
                ? scaleMaxSeen / scaleMinSeen : 1.0;

            UvtLog.Info(UvtLog.Category.Repack,
                $"[Density] {modifiedDensity}/{n} shells rescaled, target={densityTarget:G3} | " +
                $"pre au/a3: min={preMin:G3} max={preMax:G3} mean={preMean:G3} maxRatio={preRatio:F2}x | " +
                $"post au/a3: min={postMin:G3} max={postMax:G3} mean={postMean:G3} maxRatio={postRatio:F2}x | " +
                $"scale: min={scaleMinSeen:F3} max={scaleMaxSeen:F3} spread={scaleSpread:F2}x");

            return modifiedDensity;
        }

        /// <summary>
        /// The scale a shell may take, from its edges. Each triangle edge has a ratio of its 3D
        /// length to its UV length; times the square root of the density that ratio is the scale
        /// at which the edge is as long in UV as the density asks. No UV edge should end longer
        /// than twice that: the scale is at most twice the least of the edges' scales, so one
        /// stretched edge (a spike out of a round shell) is held too. An edge far shorter in 3D
        /// than the shell's others (under a thousandth of the median: a face collapsed to a
        /// point) is not measured, or a degenerate face would shrink its whole shell. An edge
        /// under a hundredth of the shell's longest may end as long as that hundredth, not only
        /// twice its own length: a 0.05 mm edge of a bevel 1.4 m long, drawn seven times too
        /// long in UV0, held the whole bevel at a 25th of its size, 600 times under the
        /// density, and the LOD faces on it had no lightmap area to take. There
        /// is no lower bound from the edges: the area already gives the density, and an edge
        /// bound above it would grow the shell past the coverage budget (a triangle with long
        /// edges and no width).
        /// A UV sliver (no width, a length) would otherwise grow until its area reaches the
        /// density and its length runs past the atlas (a strip three UV units long grown ×10 made
        /// a chart 30 atlas widths long); it now ends at most twice its 3D length. A shell with
        /// no 3D width shrinks with its area, as it covers none. A shell whose UV0 is uniformly too
        /// small or too large (UV0 collapsed onto one texel of a trim sheet) has all its edges
        /// alike and reaches the density, past any fixed clamp. The fixed clamp is kept only for
        /// a shell with no edge to measure.
        /// </summary>
        /// <summary>The part of a shell's longest edge under which an edge is too short to
        /// hold the shell's scale: it may end this long in UV whatever its own length.</summary>
        const double NegligibleEdge = 0.01;

        internal static void ShellScaleRange(UvShell shell, float[] uvFlat, int[] tris, Vector3[] positions,
            double densityTarget, float scaleMin, float scaleMax, out float lo, out float hi)
        {
            lo = scaleMin;
            hi = scaleMax;
            if (shell?.faceIndices == null || shell.faceIndices.Count == 0 || !(densityTarget > 0)) return;
            EdgeRatios(shell, uvFlat, tris, positions, out var lengths, out var ratios);
            if (ratios.Count == 0) return;
            var sorted = new List<double>(lengths);
            sorted.Sort();
            double shortest = sorted[sorted.Count / 2] * 1e-3;
            double negligible = sorted[sorted.Count - 1] * NegligibleEdge;
            double least = double.MaxValue;
            for (int i = 0; i < ratios.Count; i++)
            {
                if (lengths[i] < shortest) continue;
                // ratios[i] is length / UV length: the edge may end twice its own length, or
                // the negligible length when that is longer.
                double allowed = Math.Max(lengths[i] * 2.0, negligible) / lengths[i] * ratios[i];
                if (allowed < least) least = allowed;
            }
            double upper = least * Math.Sqrt(densityTarget);
            if (!(upper > 0) || double.IsInfinity(upper)) return;
            hi = (float)Math.Min(upper, float.MaxValue);
            lo = 1e-30f;
        }

        /// <summary>Each measurable edge of a shell: its 3D length and the ratio of that to its UV length.</summary>
        static void EdgeRatios(UvShell shell, float[] uvFlat, int[] tris, Vector3[] positions,
            out List<double> lengths, out List<double> ratios)
        {
            lengths = new List<double>(shell.faceIndices.Count * 3);
            ratios = new List<double>(shell.faceIndices.Count * 3);
            foreach (int f in shell.faceIndices)
            {
                int t = f * 3;
                if ((uint)(t + 2) >= (uint)tris.Length) continue;
                for (int e = 0; e < 3; e++)
                {
                    int a = tris[t + e], b = tris[t + (e + 1) % 3];
                    if ((uint)a >= (uint)positions.Length || (uint)b >= (uint)positions.Length ||
                        (uint)(a * 2 + 1) >= (uint)uvFlat.Length || (uint)(b * 2 + 1) >= (uint)uvFlat.Length) continue;
                    double length3D = (positions[a] - positions[b]).magnitude;
                    double du = (double)uvFlat[a * 2] - uvFlat[b * 2], dv = (double)uvFlat[a * 2 + 1] - uvFlat[b * 2 + 1];
                    double lengthUv = Math.Sqrt(du * du + dv * dv);
                    if (!(length3D > 1e-12) || !(lengthUv > 0)) continue;
                    double ratio = length3D / lengthUv;
                    if (double.IsInfinity(ratio)) continue;
                    lengths.Add(length3D);
                    ratios.Add(ratio);
                }
            }
        }

        static void MeasureAreas(float[] uvFlat, List<UvShell> shells, int[] tris, Vector3[] positions,
            out double[] area3D, out double[] areaUV, out double sum3D, out double sumUV)
        {
            area3D = new double[shells.Count];
            areaUV = new double[shells.Count];
            sum3D = 0;
            sumUV = 0;
            for (int si = 0; si < shells.Count; ++si)
            {
                var shell = shells[si];
                if (shell.faceIndices == null) continue;
                foreach (int f in shell.faceIndices)
                    MeasureFaceAreas(f, uvFlat, tris, positions, ref area3D[si], ref areaUV[si]);
                sum3D += area3D[si];
                sumUV += areaUV[si];
            }
        }

        static void MeasureFaceAreas(int f, float[] uvFlat, int[] tris, Vector3[] positions,
            ref double area3D, ref double areaUV)
        {
            int t = f * 3;
            if ((uint)(t + 2) >= (uint)tris.Length) return;
            int i0 = tris[t], i1 = tris[t + 1], i2 = tris[t + 2];
            if ((uint)i0 >= (uint)positions.Length || (uint)i1 >= (uint)positions.Length ||
                (uint)i2 >= (uint)positions.Length) return;
            area3D += Vector3.Cross(positions[i1] - positions[i0], positions[i2] - positions[i0]).magnitude * 0.5;
            int u0 = i0 * 2, u1 = i1 * 2, u2 = i2 * 2;
            if ((uint)(u0 + 1) >= (uint)uvFlat.Length || (uint)(u1 + 1) >= (uint)uvFlat.Length ||
                (uint)(u2 + 1) >= (uint)uvFlat.Length) return;
            double ax = uvFlat[u0], ay = uvFlat[u0 + 1];
            double bx = uvFlat[u1], by = uvFlat[u1 + 1];
            double cx = uvFlat[u2], cy = uvFlat[u2 + 1];
            areaUV += Math.Abs((bx - ax) * (cy - ay) - (cx - ax) * (by - ay)) * 0.5;
        }
    }
}
