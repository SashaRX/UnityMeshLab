using System;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    // What a probe is worth where it stands, and where the probe left of two merged ones stands. No merge is made without it.
    //   A probe's weight is what it was put for (a corner over a filler) times how closed its place is: the walls, floor and
    //   ceiling within Reach, read along Directions (Surroundings). A probe in a corner weighs more than one by a straight wall,
    //   and that more than one in the open. After a bake the weight grows with what the probe holds that its neighbours do not
    //   predict: light, and probe occlusion at the edge of a shadow (Baked).
    //   A place in the open can still stand where the light changes: at the edge of the sun's shadow. So a place is also read
    //   towards the sun, itself and a step to each side (ShadowStep): one that is lit while a point beside it is not, or the
    //   other way, is at a shadow's edge and weighs ShadowGain times more, and a lit place and a shaded one are never alike.
    //   Of two merged probes the heavier stays (Lighter is the one that goes). It stays where it is when it is the heavier by
    //   Dominates, or when the two places differ (Change over StraightChange: one by a corner, one not; one in a shadow's edge).
    //   Only two probes of a like weight on a straight run, places that see the same surfaces at the same distances, become one
    //   between them, nearer the heavier by the weights (Place). Never the middle taken blindly.
    // Pure data in and out; the rays are the caller's.
    internal static class ProbeWeights
    {
        /// <summary>A probe that is never the one to go or to move: at an opening, put by hand, a moving object's.</summary>
        public const float Fixed = float.PositiveInfinity;
        /// <summary>How far a place's surroundings are read, metres.</summary>
        public const float Reach = 1.5f;
        public const int DirectionCount = 26;
        /// <summary>A probe this many times the other's weight stays where it is.</summary>
        public const float Dominates = 1.25f;
        /// <summary>Two places whose surroundings differ by more than this (a share of Reach, on average) are no straight run.</summary>
        public const float StraightChange = .06f;
        /// <summary>The weight of a place in the open, where a fully closed one is 1 more.</summary>
        public const float OpenPlace = .1f;
        /// <summary>How far to each side of a place the sun is looked for, metres: the place is at a shadow's edge when the answers differ.</summary>
        public const float ShadowStep = .5f;
        /// <summary>How much more a place at the edge of the sun's shadow weighs before a bake, times.</summary>
        public const float ShadowGain = 2f;
        /// <summary>After Directions in a place's surroundings: whether the sun reaches it (1 or 0), whether it is at a shadow's edge.</summary>
        public const int Lit = DirectionCount, Edge = DirectionCount + 1;
        /// <summary>The most a bake adds to a probe's weight, times.</summary>
        public const float BakedGain = 3f;

        /// <summary>The axes, the diagonals of the faces and of the cube: the same on every run, alike in every turn of 90° about an axis.</summary>
        public static readonly Vector3[] Directions = MakeDirections();

        private static Vector3[] MakeDirections()
        {
            var directions = new Vector3[DirectionCount];
            int count = 0;
            for (int x = -1; x <= 1; x++)
                for (int y = -1; y <= 1; y++)
                    for (int z = -1; z <= 1; z++)
                        if (x != 0 || y != 0 || z != 0)
                            directions[count++] = new Vector3(x, y, z).normalized;
            return directions;
        }

        /// <summary>
        /// A place's surroundings: along each of Directions how far the nearest surface is, as a share of Reach (1: none within it).
        /// `ray`: the distance to the first surface from a point along a direction within a length, or a negative number.
        /// </summary>
        /// `sunward`: the direction to the sun and how far a shadow is cast from, or zero: no sun known, no place lit or at an edge.
        public static float[] Surroundings(Func<Vector3, Vector3, float, float> ray, Vector3 at, Vector3 sunward = default, float sunReach = 0f)
        {
            var open = new float[DirectionCount + 2];
            for (int i = 0; i < DirectionCount; i++)
            {
                float distance = ray(at, Directions[i], Reach);
                open[i] = distance < 0f ? 1f : Mathf.Clamp01(distance / Reach);
            }
            if (sunward.sqrMagnitude < 1e-6f || sunReach <= 0f)
                return open;
            sunward.Normalize();
            bool lit = ray(at, sunward, sunReach) < 0f;
            open[Lit] = lit ? 1f : 0f;
            // To each side across the sun's direction, and up and down it on the ground's plane: a shadow's edge runs any way.
            var across = Vector3.Cross(sunward, Vector3.up);
            across = across.sqrMagnitude < 1e-6f ? Vector3.right : across.normalized;
            var along = Vector3.Cross(Vector3.up, across).normalized;
            foreach (var step in new[] { across, -across, along, -along })
            {
                var beside = at + step * ShadowStep;
                // A point behind a wall beside the place is no point of its light.
                if (ray(at, step, ShadowStep) >= 0f || ray(beside, sunward, sunReach) < 0f == lit)
                    continue;
                open[Edge] = 1f;
                break;
            }
            return open;
        }

        /// <summary>
        /// How closed a place is: 0 in the open, towards 1 in a corner under a ceiling. A near surface counts by the square of how
        /// near it is, so a corner half a metre off stands out from the wall that runs on from it.
        /// </summary>
        public static float Closed(float[] surroundings)
        {
            if (surroundings == null || surroundings.Length < DirectionCount)
                return 0f;
            float sum = 0f;
            for (int i = 0; i < DirectionCount; i++)
                sum += (1f - surroundings[i]) * (1f - surroundings[i]);
            return sum / DirectionCount;
        }

        /// <summary>
        /// How much two places differ: the mean difference of their surroundings, 0 along a straight wall; 1 when the sun reaches
        /// one and not the other, or one is at a shadow's edge and the other is not.
        /// </summary>
        public static float Change(float[] one, float[] other)
        {
            if (one == null || other == null || one.Length != other.Length || one.Length < DirectionCount)
                return 0f;
            if (one.Length > Edge && (one[Lit] > 0f != other[Lit] > 0f || one[Edge] > 0f != other[Edge] > 0f))
                return 1f;
            float sum = 0f;
            for (int i = 0; i < DirectionCount; i++)
                sum += Mathf.Abs(one[i] - other[i]);
            return sum / DirectionCount;
        }

        /// <summary>Whether a place stands at the edge of the sun's shadow (Surroundings read with the sun).</summary>
        public static bool AtShadowEdge(float[] surroundings) => surroundings != null && surroundings.Length > Edge && surroundings[Edge] > 0f;

        /// <summary>What a probe was put for: a support of the room's shape over a prop's, that over one put to fill.</summary>
        public static float OfPurpose(ProbeCandidatePurpose purpose)
        {
            switch (purpose)
            {
                case ProbeCandidatePurpose.PortalLow:
                case ProbeCandidatePurpose.PortalHigh:
                case ProbeCandidatePurpose.WindowLow:
                case ProbeCandidatePurpose.WindowHigh:
                case ProbeCandidatePurpose.WindowOutsideLow:
                case ProbeCandidatePurpose.WindowOutsideHigh:
                case ProbeCandidatePurpose.Manual:
                case ProbeCandidatePurpose.MovingCentre:
                    return Fixed;
                case ProbeCandidatePurpose.CornerLow:
                case ProbeCandidatePurpose.CornerHigh:
                case ProbeCandidatePurpose.Corner:
                case ProbeCandidatePurpose.ProtrusionLow:
                case ProbeCandidatePurpose.ProtrusionHigh:
                    return 3f;
                case ProbeCandidatePurpose.FurnitureTop:
                case ProbeCandidatePurpose.FurnitureLow:
                    return 2f;
                case ProbeCandidatePurpose.FurnitureEdge:
                    return 1.5f;
                default:
                    return 1f;
            }
        }

        /// <summary>
        /// What a bake adds, 0 to 1: the probe's light the others do not predict against `lightLimit`, its probe occlusion against
        /// `occlusionLimit`, its light's colour against `colourLimit`, whichever is most (ProbeBakedPrediction's errors, its
        /// Undersampled thresholds and ColourLimit).
        /// </summary>
        public static float Baked(float lightError, float lightLimit, float occlusionError, float occlusionLimit, float colourError = 0f, float colourLimit = 0f)
        {
            float light = lightLimit > 0f && !float.IsInfinity(lightError) && !float.IsNaN(lightError) ? lightError / lightLimit : 0f;
            float shadow = occlusionLimit > 0f ? occlusionError / occlusionLimit : 0f;
            float colour = colourLimit > 0f ? colourError / colourLimit : 0f;
            return Mathf.Clamp01(Mathf.Max(light, Mathf.Max(shadow, colour)));
        }

        /// <summary>A probe's weight: its purpose, its place, and after a bake what it holds (Baked, 0 before one).</summary>
        public static float Weight(ProbeCandidatePurpose purpose, float[] surroundings, float baked = 0f) =>
            OfPurpose(purpose) * (OpenPlace + Closed(surroundings)) * (AtShadowEdge(surroundings) ? ShadowGain : 1f) * (1f + BakedGain * Mathf.Clamp01(baked));

        /// <summary>Of two probes merged, whether the first is the one that goes: the lighter; of two alike, the second.</summary>
        public static bool FirstGoes(float first, float second) => first < second;

        /// <summary>
        /// How far the probe that stays moves towards the one that goes, 0 to a half of the way: 0 when it is fixed, the heavier by
        /// Dominates, or the two places differ; else the lighter's share of the two weights.
        /// </summary>
        public static float Share(float stays, float goes, float change)
        {
            if (float.IsInfinity(stays) || float.IsNaN(stays) || float.IsNaN(goes) || stays <= 0f || goes <= 0f)
                return 0f;
            if (float.IsInfinity(goes))
                return 0f;
            if (stays >= goes * Dominates || change > StraightChange)
                return 0f;
            return Mathf.Clamp(goes / (stays + goes), 0f, .5f);
        }

        /// <summary>Where the probe that stays stands after the merge.</summary>
        public static Vector3 Place(Vector3 stays, float staysWeight, Vector3 goes, float goesWeight, float change) =>
            stays + (goes - stays) * Share(staysWeight, goesWeight, change);
    }
}
