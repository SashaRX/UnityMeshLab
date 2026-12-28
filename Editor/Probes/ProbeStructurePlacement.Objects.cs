// ProbeStructurePlacement.Objects.cs — the referee for the objects lit by the probes: one that takes a heavy share of its light
// through a wall gets a probe beside it, on its own side of the wall. An object takes its light at one point, most often the
// middle of its model, where no probe can stand (a facade's columns lit from the rooms behind it, .92 of their light, on
// Level_Plan, 2026-12-23), so the probe goes to the nearest free air that point sees. Pure data: runs on a worker.
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEngine;

namespace SashaRX.MeshLab
{
    internal static partial class ProbeStructurePlacement
    {
        internal const string ObjectWords = "took light from behind a wall";
        // How far from the object's point the air is looked for, nearest first, along this many directions.
        private static readonly float[] ObjectReach = { .3f, .5f, .75f, 1f, 1.5f, 2f };
        private const int ObjectDirections = 16;
        // A second probe for an object stands at least this far from the one taken back: a step beside it does the same harm.
        private const float ObjectRetry = .5f;

        // The objects of the measure inside the probes with more than HeavyLeak of their light from behind a wall, worst first,
        // each a probe in the nearest air its point sees past its own surfaces; none where a probe put for another object
        // stands within ObjectSpacing in its sight. `quality`: the set measured with the referee's probes. The probes added.
        public static int ObjectProbes(ProbeQualityReport quality, ProbeAirField air, ProbeGeometryIndex geometry, ProbeSourceFilter barrier,
            ProbeOutdoorSettings settings, ProbeStructurePlacementSettings structure, List<ProbeCandidate> candidates, CancellationToken cancel = default)
        {
            structure = structure ?? new ProbeStructurePlacementSettings();
            if (quality == null || geometry == null || !(structure.ObjectSpacing > 0f))
                return 0;
            var put = new List<Vector3>();
            float near = structure.ObjectSpacing * structure.ObjectSpacing;
            foreach (var (receiver, _, leak, _) in quality.Problems.Where(problem => problem.receiver.IsObject && problem.inside && problem.leak > settings.HeavyLeak)
                .OrderByDescending(problem => problem.leak).ThenBy(problem => problem.receiver.position.x).ThenBy(problem => problem.receiver.position.y)
                .ThenBy(problem => problem.receiver.position.z))
            {
                cancel.ThrowIfCancellationRequested();
                if (put.Exists(probe => (probe - receiver.position).sqrMagnitude <= near && !ProbeQuality.Wall(geometry, barrier, receiver.position, probe, receiver.own, out _))
                    || !AirBeside(receiver, air, geometry, barrier, settings, candidates, out var spot))
                    continue;
                put.Add(spot);
                candidates.Add(new ProbeCandidate
                {
                    position = spot, found = receiver.position, status = ProbeCandidateStatus.Accepted, purpose = ProbeCandidatePurpose.OutdoorLow,
                    reason = $"{RefereePrefix}{receiver.name} {ObjectWords}", check = $"Light from behind a wall: {leak:0.##} of the object's light",
                    objectName = receiver.name, objectKey = receiver.key,
                });
            }
            return put.Count;
        }

        // The nearest free spot round an object's point, at its height, that the point sees past its own surfaces, none out of the
        // calculation's volume for an object in it and none where a probe stands (it did not help, the next free spot may); of those as far off the one furthest from any surface.
        private static bool AirBeside(ProbeReceiver receiver, ProbeAirField air, ProbeGeometryIndex geometry, ProbeSourceFilter barrier,
            ProbeOutdoorSettings settings, List<ProbeCandidate> candidates, out Vector3 spot)
        {
            spot = receiver.position;
            bool within = !air.Surface.InExcluded(receiver.position);
            foreach (float reach in ObjectReach)
            {
                float widest = -1f;
                for (int i = 0; i < ObjectDirections; i++)
                {
                    float angle = i * 2f * Mathf.PI / ObjectDirections;
                    var at = receiver.position + new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * reach;
                    if ((within ? air.Surface.InExcluded(at) : air.Surface.InExcludedArea(at)) || ProbeQuality.Wall(geometry, barrier, receiver.position, at, receiver.own, out _)
                        || !geometry.IsFree(at, settings.MinClearance) || Taken(candidates, at)
                        || Tried(candidates, receiver, at, ObjectRetry))
                        continue;
                    float clearance = geometry.Nearest(at, 2f, out var surface) ? surface.distance : 2f;
                    if (clearance > widest + 1e-4f)
                        (widest, spot) = (clearance, at);
                }
                if (widest >= 0f)
                    return true;
            }
            return false;
        }
    }
}
