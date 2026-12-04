using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;

namespace SashaRX.UnityMeshLab
{
    // After a bake: how well each baked probe is told by the probes around it. A probe is taken out and the light at its place
    // interpolated the way Unity does it, over the tetrahedron of the others that holds the place; the difference against its own
    // baked light (over the whole sphere, relative to how bright the place is) and its own probe occlusion is its error. A small
    // error: the others already give that light, the probe is redundant. A large one: the light changes there faster than the probes
    // follow, and an edge from it to a neighbour whose light differs as much, not through a wall, is a gap where a probe is missing.
    // Reads the baked data only; pure data in and out.
    //
    // Taking a probe out of a Delaunay tetrahedralization leaves a hole filled by the Delaunay tetrahedralization of its neighbours,
    // so only the neighbours are tetrahedralized again for each probe, not the whole set.
    internal static class ProbeBakedPrediction
    {
        internal enum Verdict
        {
            // On the hull of the others: nothing predicts it, it is never redundant.
            Edge,
            // Black or far darker than its neighbours (BakedProbeCheck): a probe in the wrong place, not a light change.
            Dark,
            Redundant,
            Kept,
            // The light changes around it more than the probes follow.
            Undersampled,
        }

        internal sealed class Probe
        {
            public int index;
            public Vector3 position;
            // Luminance averaged over the sphere.
            public float light;
            // Root mean square over the sphere of the predicted luminance against its own, divided by `light` (at least Floor).
            // Infinity on the hull.
            public float error = float.PositiveInfinity;
            // The largest difference of a probe occlusion channel against the predicted one: 0 when the bake has no probe occlusion.
            public float occlusionError;
            // A probe that predicts it with a weight over a quarter is dark: its error says nothing of the light.
            public bool besideDark;
            public Verdict verdict;
            public BakedProbeCheck.Room room = BakedProbeCheck.Room.Outside;
        }

        // An edge of the tetrahedralization whose ends differ more than the probes follow: a probe is missing at `at`.
        internal sealed class Gap
        {
            public int from, to;
            public Vector3 at;
            public float length;
            public float difference;
            public BakedProbeCheck.Room room = BakedProbeCheck.Room.Outside;
        }

        internal sealed class Measurement
        {
            public readonly List<Probe> probes = new List<Probe>();
            public List<int>[] neighbours;
            // Each probe's luminance in Directions.
            public float[][] radiance;
            public Vector4[] occlusion;
            public bool hasOcclusion;
        }

        // Below this luminance a place is dark: its errors are taken against the floor, not against almost nothing.
        public const float Floor = .02f;
        public const int DirectionCount = 32;
        public const float RedundantError = .05f;
        public const float UndersampledError = .5f;
        // Probe occlusion is 0 (shadow) to 1 (sun): an error of a third is a shadow edge between the probes.
        public const float UndersampledOcclusion = .3f;
        public const float RedundantOcclusion = .05f;

        private static readonly Vector3[] Directions = MeshGeometry.SphereDirections(DirectionCount);

        // Every probe's light and prediction error, no verdict yet: measured once, judged again at other thresholds.
        // `occlusion` may be null (a bake without probe occlusion); `progress` is told every probe (index, count).
        public static Measurement Measure(Vector3[] positions, SphericalHarmonicsL2[] baked, Vector4[] occlusion, ISet<int> dark,
            ProbeLayout.Tetrahedralizer tetrahedralize, Action<int, int> progress = null)
        {
            var measurement = new Measurement
            {
                occlusion = occlusion,
                hasOcclusion = occlusion != null && occlusion.Length == positions.Length && occlusion.Any(value => value != occlusion[0]),
            };
            int count = positions.Length;
            measurement.radiance = new float[count][];
            var colors = new Color[DirectionCount];
            for (int i = 0; i < count; i++)
            {
                baked[i].Evaluate(Directions, colors);
                measurement.radiance[i] = colors.Select(Luminance).ToArray();
            }
            measurement.neighbours = BakedProbeCheck.Neighbours(positions, tetrahedralize);
            for (int i = 0; i < count; i++)
            {
                progress?.Invoke(i, count);
                var probe = new Probe { index = i, position = positions[i], light = Mean(measurement.radiance[i]) };
                measurement.probes.Add(probe);
                if (!Predict(positions, measurement.neighbours[i], positions[i], tetrahedralize, out var vertices, out var weights))
                    continue;
                float squares = 0f;
                for (int d = 0; d < DirectionCount; d++)
                {
                    float predicted = 0f;
                    for (int k = 0; k < 4; k++)
                        predicted += weights[k] * measurement.radiance[vertices[k]][d];
                    float difference = predicted - measurement.radiance[i][d];
                    squares += difference * difference;
                }
                probe.error = Mathf.Sqrt(squares / DirectionCount) / Mathf.Max(probe.light, Floor);
                if (measurement.hasOcclusion)
                {
                    var predicted = Vector4.zero;
                    for (int k = 0; k < 4; k++)
                        predicted += weights[k] * occlusion[vertices[k]];
                    var difference = predicted - occlusion[i];
                    probe.occlusionError = Mathf.Max(Mathf.Max(Mathf.Abs(difference.x), Mathf.Abs(difference.y)), Mathf.Max(Mathf.Abs(difference.z), Mathf.Abs(difference.w)));
                }
                for (int k = 0; k < 4; k++)
                    probe.besideDark |= weights[k] > .25f && dark != null && dark.Contains(vertices[k]);
            }
            return measurement;
        }

        // The verdict of every measured probe at these thresholds. `dark` are the probes BakedProbeCheck found.
        public static void Judge(Measurement measurement, ISet<int> dark, float redundant = RedundantError, float undersampled = UndersampledError,
            float redundantOcclusion = RedundantOcclusion, float undersampledOcclusion = UndersampledOcclusion)
        {
            foreach (var probe in measurement.probes)
            {
                if (dark != null && dark.Contains(probe.index))
                    probe.verdict = Verdict.Dark;
                else if (float.IsPositiveInfinity(probe.error))
                    probe.verdict = Verdict.Edge;
                else if (!probe.besideDark && (probe.error >= undersampled || probe.occlusionError >= undersampledOcclusion))
                    probe.verdict = Verdict.Undersampled;
                else if (probe.error <= redundant && probe.occlusionError <= redundantOcclusion)
                    probe.verdict = Verdict.Redundant;
                else
                    probe.verdict = Verdict.Kept;
            }
        }

        // The edges from an undersampled probe to a neighbour whose light differs by `undersampled` or more (or whose probe
        // occlusion by `undersampledOcclusion`), at least twice `minSpacing` long, that `blocked` does not stop (a wall between
        // them: a probe in the middle would not mend a leak). Each edge once, the largest difference first; `at` is its middle.
        public static List<Gap> Gaps(Measurement measurement, float minSpacing, Func<Vector3, Vector3, bool> blocked,
            float undersampled = UndersampledError, float undersampledOcclusion = UndersampledOcclusion)
        {
            var gaps = new List<Gap>();
            var seen = new HashSet<(int, int)>();
            foreach (var probe in measurement.probes.Where(probe => probe.verdict == Verdict.Undersampled))
            {
                foreach (int other in measurement.neighbours[probe.index])
                {
                    var neighbour = measurement.probes[other];
                    if (neighbour.verdict == Verdict.Dark || !seen.Add((Mathf.Min(probe.index, other), Mathf.Max(probe.index, other))))
                        continue;
                    float length = (neighbour.position - probe.position).magnitude;
                    if (length < 2f * minSpacing)
                        continue;
                    float difference = Difference(measurement, probe.index, other);
                    float occlusion = measurement.hasOcclusion ? (measurement.occlusion[probe.index] - measurement.occlusion[other]).Abs().MaxComponent() : 0f;
                    if (difference < undersampled && occlusion < undersampledOcclusion)
                        continue;
                    if (blocked != null && blocked(probe.position, neighbour.position))
                        continue;
                    gaps.Add(new Gap
                    {
                        from = probe.index, to = other, at = (probe.position + neighbour.position) * .5f, length = length,
                        difference = Mathf.Max(difference, occlusion / undersampledOcclusion * undersampled),
                    });
                }
            }
            return gaps.OrderByDescending(gap => gap.difference).ThenBy(gap => gap.from).ThenBy(gap => gap.to).ToList();
        }

        // How far apart two probes' light is: root mean square over the sphere, relative to the brighter (at least Floor).
        public static float Difference(Measurement measurement, int a, int b)
        {
            float squares = 0f;
            for (int d = 0; d < DirectionCount; d++)
            {
                float difference = measurement.radiance[a][d] - measurement.radiance[b][d];
                squares += difference * difference;
            }
            float light = Mathf.Max(measurement.probes[a].light, measurement.probes[b].light, Floor);
            return Mathf.Sqrt(squares / DirectionCount) / light;
        }

        // The error at which a share of the predicted probes is told: the percentiles a tab shows before thresholds are set.
        public static float Percentile(Measurement measurement, float share)
        {
            var errors = measurement.probes.Select(probe => probe.error).Where(error => !float.IsPositiveInfinity(error)).OrderBy(error => error).ToList();
            if (errors.Count == 0)
                return 0f;
            return errors[Mathf.Clamp(Mathf.FloorToInt(share * (errors.Count - 1)), 0, errors.Count - 1)];
        }

        // The tetrahedron of the neighbours that holds `point` and its barycentric weights, in indices of `positions`.
        internal static bool Predict(Vector3[] positions, List<int> neighbours, Vector3 point, ProbeLayout.Tetrahedralizer tetrahedralize,
            out int[] vertices, out Vector4 weights)
        {
            vertices = null;
            weights = default;
            if (neighbours.Count < 4)
                return false;
            var local = neighbours.Select(n => positions[n]).ToArray();
            tetrahedralize(local, out var indices, out var output);
            if (indices == null || output == null)
                return false;
            var byPosition = new Dictionary<Vector3, int>();
            for (int k = 0; k < local.Length; k++)
                byPosition.TryAdd(local[k], neighbours[k]);
            const float Tolerance = -1e-4f;
            for (int t = 0; t + 3 < indices.Length; t += 4)
            {
                Vector3 a = output[indices[t]], b = output[indices[t + 1]], c = output[indices[t + 2]], d = output[indices[t + 3]];
                if (!Barycentric(point, a, b, c, d, out var found) || found.x < Tolerance || found.y < Tolerance || found.z < Tolerance || found.w < Tolerance)
                    continue;
                if (!byPosition.TryGetValue(a, out int ia) || !byPosition.TryGetValue(b, out int ib) || !byPosition.TryGetValue(c, out int ic) || !byPosition.TryGetValue(d, out int id))
                    continue;
                vertices = new[] { ia, ib, ic, id };
                weights = found;
                return true;
            }
            return false;
        }

        private static bool Barycentric(Vector3 p, Vector3 a, Vector3 b, Vector3 c, Vector3 d, out Vector4 weights)
        {
            weights = default;
            Vector3 ab = b - a, ac = c - a, ad = d - a, ap = p - a;
            float volume = Vector3.Dot(ab, Vector3.Cross(ac, ad));
            if (Mathf.Abs(volume) < 1e-9f)
                return false;
            float wb = Vector3.Dot(ap, Vector3.Cross(ac, ad)) / volume;
            float wc = Vector3.Dot(ab, Vector3.Cross(ap, ad)) / volume;
            float wd = Vector3.Dot(ab, Vector3.Cross(ac, ap)) / volume;
            weights = new Vector4(1f - wb - wc - wd, wb, wc, wd);
            return true;
        }

        private static float Luminance(Color color) => .2126f * color.r + .7152f * color.g + .0722f * color.b;

        private static float Mean(float[] values) => Mathf.Max(values.Average(), 0f);

        private static Vector4 Abs(this Vector4 value) => new Vector4(Mathf.Abs(value.x), Mathf.Abs(value.y), Mathf.Abs(value.z), Mathf.Abs(value.w));

        private static float MaxComponent(this Vector4 value) => Mathf.Max(Mathf.Max(value.x, value.y), Mathf.Max(value.z, value.w));
    }
}
