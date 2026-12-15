using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    [Flags]
    internal enum ProbeComposeHarms { None = 0, Coverage = 1, Leak = 2, Sun = 4, Sky = 8 }

    // Keep each error, not only their maximum: a new leak must not hide behind an existing sky error.
    internal readonly struct ProbeComposeState
    {
        public readonly bool Inside, ChecksLight, Capsule;
        public readonly float Score, Leak, Sun, Sky;
        public readonly Vector3[] Corners;
        public readonly Vector4 Weights;
        public readonly Vector3 Hit;
        public readonly bool Slab;

        public ProbeComposeState(ProbeOutdoorOptimizer.Place place, bool corners = false)
        {
            Inside = place.inside;
            ChecksLight = place.user == null && !place.leakOnly;
            Capsule = place.leakOnly;
            Score = place.score;
            Leak = place.leak;
            Sun = place.sunError;
            Sky = place.skyError;
            Corners = corners && Inside ? (Vector3[])place.corners.Clone() : Array.Empty<Vector3>();
            Weights = default;
            if (Corners.Length == 4 && ProbeLayout.Barycentric(Corners, place.position, out var weights))
                Weights = weights;
            Hit = Inside ? place.leakHit : default;
            Slab = Inside && place.leakSlab;
        }
    }

    internal readonly struct ProbeComposeChange
    {
        public readonly ProbeOutdoorOptimizer.Place Place;
        public readonly ProbeComposeState Before, After;
        public readonly ProbeComposeHarms Harm;
        // Which measure Before is: "fresh" (just before this trial) or "round-start" (before the round's first trial).
        public readonly string Baseline;

        public ProbeComposeChange(ProbeOutdoorOptimizer.Place place, ProbeComposeState before, ProbeComposeState after, ProbeComposeHarms harm,
            string baseline = FreshBaseline)
        {
            Place = place;
            Before = before;
            After = after;
            Harm = harm;
            Baseline = baseline;
        }

        public const string FreshBaseline = "fresh", RoundStartBaseline = "round-start";

        public string Describe() => string.Format(CultureInfo.InvariantCulture,
            "{0} at ({1:0.###}, {2:0.###}, {3:0.###}){4}: inside {5}->{6}, leak {7:0.#####}->{8:0.#####}, sun {9:0.#####}->{10:0.#####}, sky {11:0.#####}->{12:0.#####}",
            Harm, Place.position.x, Place.position.y, Place.position.z, string.IsNullOrEmpty(Place.zone) ? "" : " in " + Place.zone,
            Before.Inside, After.Inside, Before.Leak, After.Leak, Before.Sun, After.Sun, Before.Sky, After.Sky);
    }

    internal static class ProbeComposeGuard
    {
        private const float Pass = 1f + 1e-3f;

        public static ProbeComposeHarms Harm(ProbeComposeState before, ProbeComposeState after, ProbeOutdoorSettings settings)
        {
            if (before.Inside && !after.Inside)
                return ProbeComposeHarms.Coverage;
            if (!before.Inside || !after.Inside)
                return ProbeComposeHarms.None;
            // Room reports count leak > LeakTolerance exactly. Keep normal lighting checks' existing float slack, while
            // a capsule that was reported clean must not become a reported leak within that slack band.
            float leakPass = before.Capsule && after.Capsule ? 1f : Pass;
            var harm = Worse(before.Leak, after.Leak, settings.LeakTolerance, settings.PruneWorsen, leakPass) ? ProbeComposeHarms.Leak : ProbeComposeHarms.None;
            if (before.ChecksLight && after.ChecksLight)
            {
                if (Worse(before.Sun, after.Sun, settings.SunTolerance, settings.PruneWorsen)) harm |= ProbeComposeHarms.Sun;
                if (Worse(before.Sky, after.Sky, settings.SkyTolerance, settings.PruneWorsen)) harm |= ProbeComposeHarms.Sky;
            }
            return harm;
        }

        private static bool Worse(float before, float after, float tolerance, float allowance, float pass = Pass)
        {
            if (float.IsNaN(after) || float.IsPositiveInfinity(after))
                return true;
            float was = before / tolerance, now = after / tolerance;
            return now > pass && (was <= pass || now > was + allowance);
        }

        public static List<ProbeComposeChange> Changes(Dictionary<ProbeOutdoorOptimizer.Place, ProbeComposeState> before,
            ProbeOutdoorSettings settings, bool corners, Dictionary<ProbeOutdoorOptimizer.Place, ProbeComposeState> roundBefore = null)
        {
            var changes = new List<ProbeComposeChange>();
            foreach (var pair in before)
            {
                var after = new ProbeComposeState(pair.Key, corners);
                var fresh = Harm(pair.Value, after, settings);
                // Isolated replay cannot rebuild a rejected batch by accumulating several individually small worsenings.
                // Keep the fresh baseline too: a point fixed by an earlier accepted support must not become bad again.
                var round = ProbeComposeHarms.None;
                ProbeComposeState original = default;
                if (roundBefore != null && roundBefore.TryGetValue(pair.Key, out original) && (fresh == ProbeComposeHarms.None || corners))
                    round = Harm(original, after, settings);
                if (fresh != ProbeComposeHarms.None)
                    changes.Add(new ProbeComposeChange(pair.Key, pair.Value, after, fresh));
                // A harm by either measure takes the trial back, as before; with the trace on (corners) both comparisons are
                // recorded, each with its own Before, not only the first that found one.
                if (round != ProbeComposeHarms.None)
                    changes.Add(new ProbeComposeChange(pair.Key, original, after, round, ProbeComposeChange.RoundStartBaseline));
            }
            return changes;
        }

        // Tetrahedralization can change a point without a surviving new corner in its tetrahedron. A failure with no
        // attributable support is still a failure: take the remaining trial back, never leave it accepted unchecked.
        public static HashSet<ProbeCandidate> TakeBack(IReadOnlyList<ProbeComposeChange> harmed, HashSet<ProbeCandidate> kept, bool whole)
        {
            if (harmed.Count == 0)
                return new HashSet<ProbeCandidate>();
            var corners = new HashSet<Vector3>(harmed.Where(change => change.Place.inside).SelectMany(change => change.Place.corners), ExactVector3Comparer.Instance);
            var back = whole ? new HashSet<ProbeCandidate>(kept)
                : new HashSet<ProbeCandidate>(kept.Where(support => corners.Contains(support.position)));
            return back.Count == 0 ? new HashSet<ProbeCandidate>(kept) : back;
        }
    }

    // Opt-in, one record per site/trial/round. A callback can stream these as JSONL without retaining a level's history.
    // Error values are round-trip strings so an outside point's Infinity is valid JSON, never a stale numeric measurement.
    [Serializable]
    internal sealed class ProbeComposeDiagnostic
    {
        public int round, pass, attempt, batchSize, badBefore, badAfter, regressionCount;
        public string mode, outcome, reason;
        public Vector3 source, support;
        public ProbeComposePointDiagnostic[] points = Array.Empty<ProbeComposePointDiagnostic>();
        public ProbeComposeZoneDiagnostic[] zones = Array.Empty<ProbeComposeZoneDiagnostic>();
    }

    [Serializable]
    internal sealed class ProbeComposeZoneDiagnostic
    {
        public string zone;
        public int samples, outsideBefore, outsideAfter, leakingBefore, leakingAfter;
        public Vector3[] leakingPointsBefore, leakingPointsAfter;

        public static ProbeComposeZoneDiagnostic[] Compare(IEnumerable<ProbeOutdoorOptimizer.Place> points,
            Dictionary<ProbeOutdoorOptimizer.Place, ProbeComposeState> before, float tolerance) => points
            .GroupBy(point => point.zone ?? "").OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group => new ProbeComposeZoneDiagnostic
            {
                zone = group.Key, samples = group.Count(),
                outsideBefore = group.Count(point => !before[point].Inside), outsideAfter = group.Count(point => !point.inside),
                leakingBefore = group.Count(point => before[point].Inside && before[point].Leak > tolerance),
                leakingAfter = group.Count(point => point.inside && point.leak > tolerance),
                leakingPointsBefore = group.Where(point => before[point].Inside && before[point].Leak > tolerance).Select(point => point.position).ToArray(),
                leakingPointsAfter = group.Where(point => point.inside && point.leak > tolerance).Select(point => point.position).ToArray(),
            }).ToArray();
    }

    [Serializable]
    internal sealed class ProbeComposePointDiagnostic
    {
        public Vector3 position;
        public string zone, kind, cause, baseline;
        public bool insideBefore, insideAfter;
        public string scoreBefore, scoreAfter, leakBefore, leakAfter, sunBefore, sunAfter, skyBefore, skyAfter;
        public Vector3[] cornersBefore, cornersAfter;
        public Vector4 weightsBefore, weightsAfter;
        public Vector3 hitBefore, hitAfter;
        public bool slabBefore, slabAfter;

        public static ProbeComposePointDiagnostic Of(ProbeComposeChange change) => new ProbeComposePointDiagnostic
        {
            position = change.Place.position, zone = change.Place.zone,
            kind = change.Place.leakOnly ? "room-capsule" : change.Place.user != null ? "receiver" : "lighting-check",
            cause = change.Harm.ToString(), baseline = change.Baseline, insideBefore = change.Before.Inside, insideAfter = change.After.Inside,
            scoreBefore = Number(change.Before.Score), scoreAfter = Number(change.After.Score),
            leakBefore = change.Before.Inside ? Number(change.Before.Leak) : null, leakAfter = change.After.Inside ? Number(change.After.Leak) : null,
            sunBefore = change.Before.Inside ? Number(change.Before.Sun) : null, sunAfter = change.After.Inside ? Number(change.After.Sun) : null,
            skyBefore = change.Before.Inside ? Number(change.Before.Sky) : null, skyAfter = change.After.Inside ? Number(change.After.Sky) : null,
            cornersBefore = change.Before.Corners, cornersAfter = change.After.Corners,
            weightsBefore = change.Before.Weights, weightsAfter = change.After.Weights,
            hitBefore = change.Before.Hit, hitAfter = change.After.Hit, slabBefore = change.Before.Slab, slabAfter = change.After.Slab,
        };

        private static string Number(float value) => value.ToString("R", CultureInfo.InvariantCulture);
    }
}
