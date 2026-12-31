using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;

namespace SashaRX.MeshLab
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
            // The largest difference of its light's colour (the share of red, green and blue in its mean light) against the
            // predicted one: 0 where either is darker than Floor, a dark place has no colour to tell.
            public float colourError;
            // What the probe holds that the others do not predict, 0 to 1 (ProbeWeights.Baked): light, probe occlusion, colour.
            // 0 on the hull, where nothing predicts it.
            public float Value => ProbeWeights.Baked(error, UndersampledError, occlusionError, UndersampledOcclusion, colourError, ColourLimit);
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
            // Relative light or probe occlusion (scaled to the light's threshold) between the ends, whichever is larger.
            public float difference;
            // A probe occlusion channel differs: Shadowmask may belong to a local Mixed light, not just the sun.
            public bool shadowmask;
            // The known sun channel itself differs. False when the bake does not identify that channel reliably.
            public bool sun;
            // How far the change is smeared for a moving object: the difference times the edge's length. The list's order.
            public float smear;
            public BakedProbeCheck.Room room = BakedProbeCheck.Room.Outside;

            public string Source => sun ? "sun's shadow" : shadowmask ? "Shadowmask" : "light";
            public string AdditionReason => $"Added at a gap after a bake: {Source} smeared over {UiNumber.Of(length, "0.0")} m";
        }

        internal sealed class Measurement
        {
            // Which measurement a draft was changed from (ProbeDraft.predictionId): a new one starts with nothing done.
            public readonly string id = Guid.NewGuid().ToString("N");
            public readonly List<Probe> probes = new List<Probe>();
            public List<int>[] neighbours;
            // Each probe's luminance in Directions.
            public float[][] radiance;
            // Each probe's light averaged over the sphere, as red, green and blue.
            public Vector3[] colour;
            public Vector4[] occlusion;
            public bool hasOcclusion;
            // Trusted source metadata only: -1 is unknown. All channels still contribute to the errors and gap scores.
            public int sunOcclusionChannel = -1;
        }

        // Below this luminance a place is dark: its errors are taken against the floor, not against almost nothing.
        public const float Floor = .02f;
        public const int DirectionCount = 32;
        // Measured on a baked level of 6800 probes: the error's median was 0.25 and its 90th percentile 0.8, so a probe the others
        // predict worse than 1 is in the worst tenth. Probe occlusion is 0 (shadow) to 1 (unoccluded): an error of a half is a shadow edge
        // between the probes. Across an edge shorter than GapLength a change is smeared over less than a step: nothing to add there.
        public const float RedundantError = .05f;
        public const float UndersampledError = 1f;
        public const float UndersampledOcclusion = .5f;
        public const float RedundantOcclusion = .05f;
        public const float GapLength = 3f;
        // A colour's shares sum to 1: white light against a warm lamp's (about .45 .35 .2) differs by .13. A probe whose colour the
        // others miss by RedundantColour is seen on a white wall; by ColourLimit it holds another light's colour whole.
        public const float RedundantColour = .03f;
        public const float ColourLimit = .15f;

        private static readonly Vector3[] Directions = MeshGeometry.SphereDirections(DirectionCount);

        // Every probe's light and prediction error, no verdict yet: measured once, judged again at other thresholds.
        // `occlusion` may be null (a bake without probe occlusion); `progress` is told every batch (index, count).
        // `sunOcclusionChannel` is supplied only for an unambiguously identified sun, or explicitly constructed sun samples.
        //
        // The probes are coloured so that no two of a colour are neighbours, and each colour is taken out at once: their holes
        // do not touch, so the tetrahedralization of the rest fills each the way it would be filled alone. One tetrahedralization
        // of the whole set per colour (a few dozen), never one per probe: Unity's tetrahedralization of a probe's handful of
        // neighbours can hang on points nearly on one sphere, the whole set's is the one it bakes with.
        public static Measurement Measure(Vector3[] positions, SphericalHarmonicsL2[] baked, Vector4[] occlusion, ISet<int> dark,
            ProbeLayout.Tetrahedralizer tetrahedralize, Action<int, int> progress = null, int sunOcclusionChannel = -1)
        {
            var measuring = new Measuring(positions, baked, occlusion, dark, tetrahedralize, sunOcclusionChannel);
            using (var steps = measuring.Steps(progress, onWorker: false))
                while (steps.MoveNext())
                {
                    // Every step at once: the caller waits for the whole measurement.
                }
            return measuring.Result;
        }

        // The same measurement in steps, for a caller that must not hold the editor (a tab's UiJob.InSlices): the probes' light
        // and who neighbours whom first, then a colour of probes taken out at a time: one tetrahedralization of the rest, an editor
        // call on the main thread, and the search of it on a worker. Result is there once the steps are over.
        internal sealed class Measuring
        {
            readonly Vector3[] positions;
            readonly SphericalHarmonicsL2[] baked;
            readonly Vector4[] occlusion;
            readonly ISet<int> dark;
            readonly ProbeLayout.Tetrahedralizer tetrahedralize;
            readonly int sunOcclusionChannel;
            List<int>[] neighbours;
            List<List<int>> batches;

            // How many probes' light is read in a step (SphericalHarmonicsL2.Evaluate is an editor call, 32 directions a probe).
            const int LitPerStep = 256;

            // neighbours: who neighbours whom where the caller knows it (BakedProbeCheck.Neighbours of the same positions, on a
            // worker); null: found in the steps, by a tetrahedralization of the whole set more.
            internal Measuring(Vector3[] positions, SphericalHarmonicsL2[] baked, Vector4[] occlusion, ISet<int> dark,
                ProbeLayout.Tetrahedralizer tetrahedralize, int sunOcclusionChannel = -1, List<int>[] neighbours = null)
            {
                this.neighbours = neighbours;
                batches = neighbours != null ? Colours(neighbours) : null;
                this.positions = positions;
                this.baked = baked;
                this.occlusion = occlusion;
                this.dark = dark;
                this.tetrahedralize = tetrahedralize;
                this.sunOcclusionChannel = sunOcclusionChannel;
            }

            internal Measurement Result { get; private set; }

            // Each step yields the share of the measurement done; `progress` is told every batch (index, count) before it.
            // onWorker: false for a caller that waits for the whole of it and gives no frame back between the steps.
            internal IEnumerator<float> Steps(Action<int, int> progress = null, bool onWorker = true)
            {
                var measurement = new Measurement
                {
                    occlusion = occlusion,
                    hasOcclusion = occlusion != null && occlusion.Length == positions.Length && occlusion.Any(value => value != occlusion[0]),
                    sunOcclusionChannel = sunOcclusionChannel >= 0 && sunOcclusionChannel < 4 ? sunOcclusionChannel : -1,
                };
                int count = positions.Length;
                measurement.radiance = new float[count][];
                measurement.colour = new Vector3[count];
                var colors = new Color[DirectionCount];
                for (int i = 0; i < count; i++)
                {
                    baked[i].Evaluate(Directions, colors);
                    measurement.radiance[i] = colors.Select(Luminance).ToArray();
                    measurement.colour[i] = MeanColour(colors);
                    measurement.probes.Add(new Probe { index = i, position = positions[i], light = Mean(measurement.radiance[i]) });
                    if (i % LitPerStep == LitPerStep - 1)
                        yield return 0f;
                }
                yield return 0f;
                neighbours ??= BakedProbeCheck.Neighbours(positions, Joined);
                batches ??= Colours(neighbours);
                measurement.neighbours = neighbours;
                yield return 0f;
                for (int b = 0; b < batches.Count; b++)
                {
                    progress?.Invoke(b, batches.Count);
                    var locating = Locating(positions, batches[b], neighbours, Joined);
                    if (onWorker)
                    {
                        using var wait = UiJob.Wait("Measuring the probes taken out", _ => Scored(measurement, locating), measured => measurement = measured, (float)b / batches.Count);
                        while (wait.MoveNext())
                            yield return wait.Current;
                    }
                    else
                        Scored(measurement, locating);
                    yield return (b + 1f) / batches.Count;
                }
                Result = measurement;
            }

            // Unity's own call over all the probes but a few: said to the job as what it is, nothing in it is ours to split.
            private void Joined(Vector3[] points, out int[] indices, out Vector3[] output)
            {
                UiJob.UnityCall("Lightmapping.Tetrahedralize");
                tetrahedralize(points, out indices, out output);
                UiJob.Doing("the tetrahedra taken");
            }

            // The errors of the probes of one colour, plain data: nothing else reads the measurement meanwhile.
            private Measurement Scored(Measurement measurement, Func<List<(int probe, int[] vertices, Vector4 weights)>> locating)
            {
                foreach (var (i, vertices, weights) in locating())
                    Score(measurement, measurement.probes[i], vertices, weights, dark);
                return measurement;
            }

            // Light averaged over the sphere, a negative lobe of the harmonics taken as none.
            private static Vector3 MeanColour(Color[] colors)
            {
                var sum = Vector3.zero;
                foreach (var color in colors)
                    sum += new Vector3(color.r, color.g, color.b);
                sum /= colors.Length;
                return new Vector3(Mathf.Max(sum.x, 0f), Mathf.Max(sum.y, 0f), Mathf.Max(sum.z, 0f));
            }
        }

        // A probe's error against the four probes and weights that predict it.
        private static void Score(Measurement measurement, Probe probe, int[] vertices, Vector4 weights, ISet<int> dark)
        {
            int i = probe.index;
            var occlusion = measurement.occlusion;
            {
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
                if (measurement.colour != null)
                    probe.colourError = ColourError(measurement, i, vertices, weights);
                for (int k = 0; k < 4; k++)
                    probe.besideDark |= weights[k] > .25f && dark != null && dark.Contains(vertices[k]);
            }
        }

        // Greedy colouring: each probe the smallest colour none of its neighbours has. The colours as lists of probes.
        internal static List<List<int>> Colours(List<int>[] neighbours)
        {
            var colour = new int[neighbours.Length];
            var batches = new List<List<int>>();
            var taken = new HashSet<int>();
            for (int i = 0; i < neighbours.Length; i++)
            {
                taken.Clear();
                foreach (int n in neighbours[i])
                    if (n < i)
                        taken.Add(colour[n]);
                int c = 0;
                while (taken.Contains(c))
                    c++;
                colour[i] = c;
                if (c == batches.Count)
                    batches.Add(new List<int>());
                batches[c].Add(i);
            }
            return batches;
        }

        // The probes of one colour taken out: the rest tetrahedralized once, and each taken probe's place found among the
        // tetrahedra on its neighbours (its hole is filled by them alone). A probe outside the rest's hull is not listed.
        internal static List<(int probe, int[] vertices, Vector4 weights)> Locate(Vector3[] positions, List<int> removed, List<int>[] neighbours,
            ProbeLayout.Tetrahedralizer tetrahedralize) => Locating(positions, removed, neighbours, tetrahedralize)();

        // Locate in its two halves: Unity's tetrahedralization here, on the main thread, in the one call it is; the answer looks the
        // probes' places up among the tetrahedra and is safe on a worker.
        private static Func<List<(int probe, int[] vertices, Vector4 weights)>> Locating(Vector3[] positions, List<int> removed, List<int>[] neighbours,
            ProbeLayout.Tetrahedralizer tetrahedralize)
        {
            var gone = new HashSet<int>(removed);
            var rest = Enumerable.Range(0, positions.Length).Where(i => !gone.Contains(i)).ToArray();
            int[] indices = null;
            Vector3[] output = null;
            if (rest.Length >= 4)
                tetrahedralize(rest.Select(i => positions[i]).ToArray(), out indices, out output);
            return () => indices != null && output != null ? Among(positions, removed, rest, neighbours, indices, output) : new List<(int, int[], Vector4)>();
        }

        private static List<(int probe, int[] vertices, Vector4 weights)> Among(Vector3[] positions, List<int> removed, int[] rest, List<int>[] neighbours, int[] indices, Vector3[] output)
        {
            var found = new List<(int, int[], Vector4)>();
            var byPosition = new Dictionary<Vector3, int>(ExactVector3Comparer.Instance);
            foreach (int i in rest)
                byPosition.TryAdd(positions[i], i);
            // The tetrahedra on each probe of the rest, in probe indices.
            var tetrahedra = new List<int[]>();
            var onProbe = new Dictionary<int, List<int>>();
            for (int t = 0; t + 3 < indices.Length; t += 4)
            {
                var corners = new int[4];
                bool known = true;
                for (int k = 0; k < 4; k++)
                    known &= byPosition.TryGetValue(output[indices[t + k]], out corners[k]);
                if (!known)
                    continue;
                int id = tetrahedra.Count;
                tetrahedra.Add(corners);
                foreach (int on in corners)
                {
                    if (!onProbe.TryGetValue(on, out var list))
                        onProbe[on] = list = new List<int>();
                    list.Add(id);
                }
            }
            var tried = new HashSet<int>();
            var corner = new Vector3[4];
            foreach (int probe in removed)
            {
                tried.Clear();
                foreach (int neighbour in neighbours[probe])
                {
                    if (!onProbe.TryGetValue(neighbour, out var list))
                        continue;
                    foreach (int id in list)
                    {
                        if (!tried.Add(id))
                            continue;
                        var vertices = tetrahedra[id];
                        for (int k = 0; k < 4; k++)
                            corner[k] = positions[vertices[k]];
                        if (!ProbeLayout.Barycentric(corner, positions[probe], out var weights))
                            continue;
                        found.Add((probe, vertices, weights));
                        goto next;
                    }
                }
                next:;
            }
            return found;
        }

        // The verdict of every measured probe at these thresholds. `dark` are the probes BakedProbeCheck found.
        public static void Judge(Measurement measurement, ISet<int> dark, float redundant = RedundantError, float undersampled = UndersampledError,
            float redundantOcclusion = RedundantOcclusion, float undersampledOcclusion = UndersampledOcclusion, float redundantColour = RedundantColour)
        {
            foreach (var probe in measurement.probes)
            {
                if (dark != null && dark.Contains(probe.index))
                    probe.verdict = Verdict.Dark;
                else if (float.IsPositiveInfinity(probe.error))
                    probe.verdict = Verdict.Edge;
                else if (!probe.besideDark && (probe.error >= undersampled || probe.occlusionError >= undersampledOcclusion))
                    probe.verdict = Verdict.Undersampled;
                else if (probe.error <= redundant && probe.occlusionError <= redundantOcclusion && probe.colourError <= redundantColour)
                    probe.verdict = Verdict.Redundant;
                else
                    probe.verdict = Verdict.Kept;
            }
        }

        // The edges from an undersampled probe to a neighbour whose light differs by `undersampled` or more (or whose probe
        // occlusion by `undersampledOcclusion`), at least `minLength` long, that `blocked` does not stop (a wall between them: a
        // probe in the middle would not mend a leak). Each edge once; `at` is its middle. The most smeared first, and a gap whose
        // middle is nearer than half `minLength` to one kept before it is the same place: left out. `reached`, when given, says
        // whether a moving object can be at a middle (over a floor, at a player's height): an edge between probes over the roofs
        // smears light nobody walks through.
        public static List<Gap> Gaps(Measurement measurement, float minLength, Func<Vector3, Vector3, bool> blocked,
            float undersampled = UndersampledError, float undersampledOcclusion = UndersampledOcclusion, Func<Vector3, bool> reached = null)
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
                    if (length < minLength)
                        continue;
                    float difference = Difference(measurement, probe.index, other);
                    float occlusion = measurement.hasOcclusion ? (measurement.occlusion[probe.index] - measurement.occlusion[other]).Abs().MaxComponent() : 0f;
                    if (difference < undersampled && occlusion < undersampledOcclusion)
                        continue;
                    float scaled = Mathf.Max(difference, occlusion / undersampledOcclusion * undersampled);
                    bool shadowmask = measurement.hasOcclusion && occlusion >= undersampledOcclusion;
                    int sunChannel = measurement.sunOcclusionChannel;
                    bool sun = shadowmask && sunChannel >= 0 && sunChannel < 4
                        && Mathf.Abs(measurement.occlusion[probe.index][sunChannel] - measurement.occlusion[other][sunChannel]) >= undersampledOcclusion;
                    gaps.Add(new Gap
                    {
                        from = probe.index, to = other, at = (probe.position + neighbour.position) * .5f, length = length,
                        difference = scaled, shadowmask = shadowmask, sun = sun, smear = scaled * length,
                    });
                }
            }
            var kept = new List<Gap>();
            float merge = minLength * .5f;
            var near = new ProbeOutdoorOptimizer.SpatialSet(Enumerable.Empty<Vector3>(), merge);
            foreach (var gap in gaps.OrderByDescending(gap => gap.smear).ThenBy(gap => gap.from).ThenBy(gap => gap.to))
            {
                // The rays last, and only of a gap that would be kept: a dragged threshold judges thousands of edges anew.
                if (merge > SamePlace && near.Near(gap.at)
                    || reached != null && !reached(gap.at)
                    || blocked != null && blocked(measurement.probes[gap.from].position, measurement.probes[gap.to].position))
                    continue;
                kept.Add(gap);
                near.Add(gap.at);
            }
            return kept;
        }

        // Gaps merged nearer than this are none: the finest cell their places are filed in.
        private const float SamePlace = 1e-3f;

        // The redundant probes that may go at once: no two of them share a tetrahedron, so each was measured with every probe around
        // it in place, and the others taken out with it leave its neighbours as they were. The one that holds the least first (Probe.Value: light, probe
        // occlusion and colour together), of two alike the least error. keep: a probe
        // that stays whatever its error (pinned by the user, not in the draft). takenOut: probes this measurement took out before
        // (another room's): they and their neighbours stay, so every probe taken out of it shares no tetrahedron with another.
        // The rest go after the next bake's measurement.
        public static List<int> TakeOut(Measurement measurement, Func<int, bool> keep = null, IEnumerable<int> takenOut = null)
        {
            var near = new HashSet<int>();
            foreach (int index in takenOut ?? Enumerable.Empty<int>())
            {
                near.Add(index);
                near.UnionWith(measurement.neighbours[index]);
            }
            var chosen = new List<int>();
            foreach (var probe in measurement.probes.Where(probe => probe.verdict == Verdict.Redundant).OrderBy(probe => probe.Value).ThenBy(probe => probe.error).ThenBy(probe => probe.index))
            {
                if (near.Contains(probe.index) || (keep != null && keep(probe.index)))
                    continue;
                chosen.Add(probe.index);
                near.Add(probe.index);
                near.UnionWith(measurement.neighbours[probe.index]);
            }
            return chosen;
        }

        // How far apart two probes' light is: root mean square over the sphere, relative to their mean (at least Floor): 0 to 2,
        // and 1 where one is about three times the other. Against the brighter alone it would never pass 1.
        public static float Difference(Measurement measurement, int a, int b)
        {
            float squares = 0f;
            for (int d = 0; d < DirectionCount; d++)
            {
                float difference = measurement.radiance[a][d] - measurement.radiance[b][d];
                squares += difference * difference;
            }
            float light = Mathf.Max((measurement.probes[a].light + measurement.probes[b].light) * .5f, Floor);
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

        // The probes a value is known of (predicted by the others: not on the hull, not dark) in the order of what they hold
        // (Probe.Value), the least first or the most; of two alike the lower index. `of`: only these (a room's).
        public static List<Probe> ByValue(Measurement measurement, bool mostFirst = false, Func<Probe, bool> of = null)
        {
            var valued = measurement.probes.Where(probe => HasValue(probe) && (of == null || of(probe)));
            return (mostFirst ? valued.OrderByDescending(probe => probe.Value) : valued.OrderBy(probe => probe.Value)).ThenBy(probe => probe.index).ToList();
        }

        /// <summary>Whether the others predict the probe, so that what it holds beyond them is known.</summary>
        public static bool HasValue(Probe probe) => !float.IsPositiveInfinity(probe.error) && probe.verdict != Verdict.Dark;

        // The value under which a share of the valued probes stands.
        public static float ValuePercentile(Measurement measurement, float share)
        {
            var values = measurement.probes.Where(HasValue).Select(probe => probe.Value).OrderBy(value => value).ToList();
            if (values.Count == 0)
                return 0f;
            return values[Mathf.Clamp(Mathf.FloorToInt(share * (values.Count - 1)), 0, values.Count - 1)];
        }

        // The tetrahedron of `neighbours` (any probes) that holds `point` and its barycentric weights, in indices of `positions`.
        // One tetrahedralization per call: for one point (a test's reference), never for every probe (see Measure).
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
            var byPosition = new Dictionary<Vector3, int>(ExactVector3Comparer.Instance);
            for (int k = 0; k < local.Length; k++)
                byPosition.TryAdd(local[k], neighbours[k]);
            var corner = new Vector3[4];
            for (int t = 0; t + 3 < indices.Length; t += 4)
            {
                for (int k = 0; k < 4; k++)
                    corner[k] = output[indices[t + k]];
                if (!ProbeLayout.Barycentric(corner, point, out var found))
                    continue;
                if (!byPosition.TryGetValue(corner[0], out int a) || !byPosition.TryGetValue(corner[1], out int b) || !byPosition.TryGetValue(corner[2], out int c)
                    || !byPosition.TryGetValue(corner[3], out int d))
                    continue;
                vertices = new[] { a, b, c, d };
                weights = found;
                return true;
            }
            return false;
        }

        private static float Luminance(Color color) => .2126f * color.r + .7152f * color.g + .0722f * color.b;

        // A probe's colour against the one its four predict.
        private static float ColourError(Measurement measurement, int index, int[] vertices, Vector4 weights)
        {
            var predicted = Vector3.zero;
            for (int k = 0; k < 4; k++)
                predicted += weights[k] * measurement.colour[vertices[k]];
            return ColourDifference(predicted, measurement.colour[index]);
        }

        // How unlike two lights' colours are, whatever their brightness: the largest difference of a share of red, green or blue.
        internal static float ColourDifference(Vector3 one, Vector3 other)
        {
            // Dark by its luminance, as everywhere Floor is used: a dim saturated light has a channel sum over it and tells nothing.
            if (Luminance(new Color(one.x, one.y, one.z)) < Floor || Luminance(new Color(other.x, other.y, other.z)) < Floor)
                return 0f;
            float first = one.x + one.y + one.z, second = other.x + other.y + other.z;
            var difference = one / first - other / second;
            return Mathf.Max(Mathf.Abs(difference.x), Mathf.Max(Mathf.Abs(difference.y), Mathf.Abs(difference.z)));
        }

        private static float Mean(float[] values) => Mathf.Max(values.Average(), 0f);

        private static Vector4 Abs(this Vector4 value) => new Vector4(Mathf.Abs(value.x), Mathf.Abs(value.y), Mathf.Abs(value.z), Mathf.Abs(value.w));

        private static float MaxComponent(this Vector4 value) => Mathf.Max(Mathf.Max(value.x, value.y), Mathf.Max(value.z, value.w));
    }
}
