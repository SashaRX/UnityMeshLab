// ProbeRoute.cs — a walk along points in order (round a corner, through a door), measured against the probes: where the
// probes' sun changes over against where the true sun does, how wide the change is smeared, how much sun the probes bring
// into the true shade, and how much weight comes from behind walls. Walked both ways, the numbers are each walker's.

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal sealed class ProbeRoute
    {
        public int Points, Outside, Leaking;
        public float Length;
        // Along the walk (m): where the true sun and the probes' sun first pass half way between the walk's shade and its sun;
        // NaN: the true sun does not change on the walk (by less than MinChange), or the probes' sun never passes.
        public float TruthAt = float.NaN, BlendAt = float.NaN;
        // Over how many metres the change goes from a tenth to nine tenths (the last tenth before the first nine tenths).
        public float TruthSmear = float.NaN, BlendSmear = float.NaN;
        // The most of the change the probes bring where the true sun is still within a tenth of the shade, and the most they
        // take away where it is within a tenth of the sun: light through a wall, shade through a wall.
        public float ShadeLit, SunShaded;
        public float MaxLeak, LeakP95, MaxSunError, MaxSkyError;
        // The point of the most weight from behind a wall.
        public Vector3 WorstLeak;

        // The probes' change comes this much later than the truth's on the walk (negative: earlier).
        public float Offset => BlendAt - TruthAt;

        // A change of the true sun smaller than this over the walk is no change.
        public const float MinChange = .3f;

        public static ProbeRoute Of(IReadOnlyList<ProbeOutdoorOptimizer.Place> walk, float leakTolerance)
        {
            var route = new ProbeRoute { Points = walk.Count };
            var along = new float[walk.Count];
            for (int i = 1; i < walk.Count; i++)
                along[i] = along[i - 1] + Vector3.Distance(walk[i - 1].position, walk[i].position);
            route.Length = walk.Count > 0 ? along[walk.Count - 1] : 0f;
            foreach (var place in walk)
            {
                if (!place.inside)
                {
                    route.Outside++;
                    continue;
                }
                if (place.leak > leakTolerance * (1f + 1e-3f))
                    route.Leaking++;
                if (place.leak > route.MaxLeak)
                {
                    route.MaxLeak = place.leak;
                    route.WorstLeak = place.position;
                }
                route.MaxSunError = Mathf.Max(route.MaxSunError, place.sunError);
                route.MaxSkyError = Mathf.Max(route.MaxSkyError, place.skyError);
            }
            var leaks = walk.Where(place => place.inside).Select(place => place.leak).OrderBy(leak => leak).ToArray();
            if (leaks.Length > 0)
                route.LeakP95 = leaks[Mathf.Clamp(Mathf.CeilToInt(.95f * leaks.Length) - 1, 0, leaks.Length - 1)];
            if (walk.Count < 2)
                return route;
            // The walk's shade and sun: the ends of the true sun over it; the change goes from the start's side to the end's.
            float low = walk.Min(place => place.sun), high = walk.Max(place => place.sun);
            if (high - low < MinChange)
                return route;
            bool rising = walk[walk.Count - 1].sun >= walk[0].sun;
            float Share(float sun) => rising ? (sun - low) / (high - low) : (high - sun) / (high - low);
            var truth = walk.Select(place => Share(place.sun)).ToArray();
            var blend = walk.Select(place => place.inside ? Share(place.sunBlend) : float.NaN).ToArray();
            route.TruthAt = Crossing(truth, along, .5f);
            route.BlendAt = Crossing(blend, along, .5f);
            route.TruthSmear = Smear(truth, along);
            route.BlendSmear = Smear(blend, along);
            for (int i = 0; i < walk.Count; i++)
            {
                if (float.IsNaN(blend[i]))
                    continue;
                if (truth[i] <= .1f)
                    route.ShadeLit = Mathf.Max(route.ShadeLit, blend[i] - truth[i]);
                if (truth[i] >= .9f)
                    route.SunShaded = Mathf.Max(route.SunShaded, truth[i] - blend[i]);
            }
            return route;
        }

        // Where the values first rise past the level, between two points; NaN: never.
        private static float Crossing(float[] values, float[] along, float level)
        {
            for (int i = 1; i < values.Length; i++)
            {
                float a = values[i - 1], b = values[i];
                if (float.IsNaN(a) || float.IsNaN(b) || a >= level || b < level)
                    continue;
                return Mathf.Lerp(along[i - 1], along[i], (level - a) / (b - a));
            }
            return float.NaN;
        }

        // From the last point at a tenth or under before the first point at nine tenths or over, to that point.
        private static float Smear(float[] values, float[] along)
        {
            int top = Array.FindIndex(values, value => value >= .9f);
            if (top < 0)
                return float.NaN;
            for (int i = top - 1; i >= 0; i--)
                if (values[i] <= .1f)
                    return along[top] - along[i];
            return float.NaN;
        }

        public override string ToString() =>
            $"{Points} points over {Length:0.0} m, {Outside} outside; true change at {Number(TruthAt)} m over {Number(TruthSmear)} m, "
            + $"the probes' at {Number(BlendAt)} m over {Number(BlendSmear)} m (offset {Number(Offset)} m); sun in the shade {ShadeLit:0.00}, "
            + $"shade in the sun {SunShaded:0.00}; weight from behind a wall p95 {LeakP95:0.00}, up to {MaxLeak:0.00} at {WorstLeak:F2}, {Leaking} points over the "
            + $"tolerance; sun error up to {MaxSunError:0.00}, sky up to {MaxSkyError:0.00}";

        private static string Number(float value) => float.IsNaN(value) ? "—" : value.ToString("0.00");
    }
}
