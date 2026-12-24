// ProbeStructurePlacement.LeakGroups.cs — the referee's last word: many places each lit a little through a wall by one and
// the same probe. None of them is heavy alone, so each was left as it was, and a room of twenty stayed lit from the street
// (Market on Level_Plan, 2026-12-23: 21 places by one probe outside, the worst .25). Together they are worth one probe on
// their own side of the wall: at the place among them that sees the most of that light near it. Pure data: runs on a worker.
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static partial class ProbeStructurePlacement
    {
        internal const string GroupWords = "a group of places took light from behind a wall";

        // The player places of the measure read through a wall by each probe, the probe with the most light there first. While
        // the places still uncovered within the referee's spacing of one of them, in its sight, take GroupLeak or more from
        // the probe together, that place gets a probe; one covered by a group's probe is in no other group. `quality`: the set
        // measured with the referee's probes standing, so what is still lit they do not help, however near they stand (one of
        // them is as often as not the probe that lights the group). `candidates`: the probes put before, none doubled. The
        // probes added.
        public static int LeakGroups(ProbeQualityReport quality, ProbeAirField air, ProbeGeometryIndex geometry, ProbeOutdoorSettings settings,
            ProbeStructurePlacementSettings structure, List<ProbeCandidate> candidates, string zone, CancellationToken cancel = default)
        {
            structure = structure ?? new ProbeStructurePlacementSettings();
            if (quality == null || !(structure.GroupLeak > 0f))
                return 0;
            var put = new Dictionary<Vector2Int, List<Vector3>>(GridKeyComparer.Cell2);
            int before = candidates.Count;
            foreach (var places in LitByProbe(quality).Select(entry => (at: entry.Key, places: entry.Value, light: entry.Value.Sum(place => place.weight)))
                .Where(entry => entry.light >= structure.GroupLeak)
                .OrderByDescending(entry => entry.light).ThenBy(entry => entry.at.x).ThenBy(entry => entry.at.y).ThenBy(entry => entry.at.z)
                .Select(entry => entry.places))
            {
                cancel.ThrowIfCancellationRequested();
                places.RemoveAll(place => Covered(put, structure.RefereeSpacing, settings.LevelGap, place.problem.receiver.position, geometry));
                // Where no probe can stand the place is no middle, but its light still counts for the group.
                var closed = new HashSet<Vector3>(ExactVector3Comparer.Instance);
                while (closed.Count < places.Count)
                {
                    cancel.ThrowIfCancellationRequested();
                    var (middle, light) = Middle(places, closed, geometry, settings, structure);
                    if (light < structure.GroupLeak)
                        break;
                    var problem = places[middle].problem;
                    if (!RefereeProbe(problem, air, geometry, settings, candidates, (problem.receiver.position.y, ProbeCandidatePurpose.OutdoorLow), problem.receiver.zone != zone))
                    {
                        closed.Add(problem.receiver.position);
                        continue;
                    }
                    var added = candidates[candidates.Count - 1];
                    added.reason = RefereePrefix + GroupWords;
                    added.check = $"Light from behind a wall: {light:0.##} of a place's light together, all from one probe";
                    File(put, structure.RefereeSpacing, problem.receiver.position);
                    places.RemoveAll(place => Covered(put, structure.RefereeSpacing, settings.LevelGap, place.problem.receiver.position, geometry));
                    closed.RemoveWhere(place => !places.Exists(other => ExactVector3Comparer.Instance.Equals(other.problem.receiver.position, place)));
                }
            }
            return candidates.Count - before;
        }

        // The measure's player places lit through a wall, by each probe that lights them, with its weight there.
        private static Dictionary<Vector3, List<((ProbeReceiver receiver, bool inside, float leak, int wall) problem, float weight)>> LitByProbe(ProbeQualityReport quality)
        {
            var lit = new Dictionary<Vector3, List<((ProbeReceiver receiver, bool inside, float leak, int wall) problem, float weight)>>(ExactVector3Comparer.Instance);
            foreach (var problem in quality.Problems.Where(problem => !problem.receiver.IsObject && problem.receiver.zone != null && problem.inside))
            {
                if (!quality.Behind.TryGetValue(problem.receiver, out var behind))
                    continue;
                foreach (var (probe, weight) in behind)
                {
                    if (!lit.TryGetValue(probe, out var places))
                    {
                        places = new List<((ProbeReceiver receiver, bool inside, float leak, int wall) problem, float weight)>();
                        lit.Add(probe, places);
                    }
                    places.Add((problem, weight));
                }
            }
            return lit;
        }

        // The place with the most of the group's light within the spacing and in its sight, and that light; the first of equals, none of `closed`.
        private static (int index, float light) Middle(List<((ProbeReceiver receiver, bool inside, float leak, int wall) problem, float weight)> places,
            HashSet<Vector3> closed, ProbeGeometryIndex geometry, ProbeOutdoorSettings settings, ProbeStructurePlacementSettings structure)
        {
            (int index, float light) best = (0, -1f);
            float reach = structure.RefereeSpacing * structure.RefereeSpacing;
            for (int i = 0; i < places.Count; i++)
            {
                var at = places[i].problem.receiver.position;
                if (closed.Contains(at))
                    continue;
                float light = 0f;
                foreach (var (problem, weight) in places)
                {
                    var way = problem.receiver.position - at;
                    if (Mathf.Abs(way.y) <= settings.LevelGap && way.x * way.x + way.z * way.z <= reach && Sees(geometry, at, problem.receiver.position))
                        light += weight;
                }
                if (light > best.light)
                    best = (i, light);
            }
            return best;
        }
    }
}
