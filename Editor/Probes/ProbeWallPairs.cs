using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    // A probe by a wall with the player's air behind that wall, and no probe on the other side: its tetrahedra reach through
    // the wall to whatever probe stands furthest in there, and a place by the wall on the far side takes the near side's
    // light. Doors and windows get their pair where they are found; a blank wall had none, and the leak was mended after
    // the measure, a place at a time. Here every probe by a wall is looked at once: straight through the wall from it, at
    // the same distance past the far face, a probe must stand, or one is put there. Only where the player is on the far
    // side (a place of the measure within sight of the spot), and only through walls: a floor between two storeys has the
    // low probes of the storey above all over it, and is left to the measure. Pure data, safe on a worker.
    internal static class ProbeWallPairs
    {
        internal const string Prefix = "Pair through a wall: ";

        // A probe this near a wall is by it.
        public const float Reach = .6f;
        // The thickest wall a pair is looked for through, face to face.
        public const float MaxWall = .5f;
        // A probe on the far side this near the mirrored spot, with no wall between, is the pair.
        public const float PairNear = .75f;
        // The player is on the far side: a place of the measure this near the spot, with no wall between.
        public const float PlayerNear = 1.5f;
        // The line through the wall is level within this (the sine of its slope): a wall, not a floor or a ceiling.
        public const float Level = .3f;
        // The spot stands at least this far past the far face, whatever the probe's own distance.
        public const float LeastOffset = .15f;
        private const float Step = .04f;

        // The probes to add to `probes`, in an order that does not depend on theirs. `excluded`: where no probe is put
        // for a place of that zone (the open ground's keep to the calculation's volume, a room's go where its room is).
        public static List<ProbeCandidate> Find(IReadOnlyList<Vector3> probes, IReadOnlyList<ProbeReceiver> receivers, ProbeGeometryIndex geometry,
            ProbeSourceFilter barrier, System.Func<Vector3, string, bool> excluded = null, CancellationToken cancel = default)
        {
            var added = new List<ProbeCandidate>();
            if (probes == null || receivers == null || geometry == null)
                return added;
            var stand = new ProbeAssembly.SpatialHash(PairNear);
            var order = probes.Distinct().OrderBy(probe => probe.x).ThenBy(probe => probe.y).ThenBy(probe => probe.z).ToList();
            for (int i = 0; i < order.Count; i++)
                stand.Add(order[i], i);
            var players = new ProbeAssembly.SpatialHash(PlayerNear);
            var places = receivers.Where(receiver => !receiver.IsObject).ToList();
            for (int i = 0; i < places.Count; i++)
                players.Add(places[i].position, i);
            var all = new List<Vector3>(order);

            for (int i = 0; i < order.Count; i++)
            {
                if ((i & 0xFF) == 0)
                    cancel.ThrowIfCancellationRequested();
                var probe = order[i];
                if (!Across(probe, geometry, barrier, out var spot, out float wall))
                    continue;
                if (stand.Near(spot, PairNear).Any(other => Open(spot, all[other], geometry, barrier)))
                    continue;
                if (!players.Near(spot, PlayerNear).Any(place => excluded?.Invoke(spot, places[place].zone) != true && Open(spot, places[place].position, geometry, barrier)))
                    continue;
                stand.Add(spot, all.Count);
                all.Add(spot);
                added.Add(new ProbeCandidate
                {
                    position = spot, found = spot, status = ProbeCandidateStatus.Accepted, purpose = ProbeCandidatePurpose.Isolation,
                    reason = Prefix + "the probe on the other side had none here",
                    check = $"Wall {wall:0.##} m thick, the player within {PlayerNear:0.#} m of the spot",
                });
            }
            return added;
        }

        // The pairs as the run's notes say them: those put, and those that stand after the colliders' clearing and the measure.
        public static string Note(IReadOnlyCollection<ProbeCandidate> pairs)
        {
            int kept = pairs.Count(candidate => candidate.status == ProbeCandidateStatus.Accepted);
            return $"Pairs through the walls: {pairs.Count} probe(s) tried behind a wall a probe stood by alone, where the player is on the far side; "
                + $"{kept} stand, the rest lit a place through a wall or changed no place's light.";
        }

        // The spot straight through the wall the probe stands by: as far past its far face as the probe stands before the near
        // one, in free air, with the wall between the two. `wall`: its thickness as stepped.
        internal static bool Across(Vector3 probe, ProbeGeometryIndex geometry, ProbeSourceFilter barrier, out Vector3 spot, out float wall)
        {
            spot = default;
            wall = 0f;
            if (!geometry.Nearest(probe, Reach, out var hit, barrier) || hit.distance < 1e-3f)
                return false;
            var through = (hit.point - probe) / hit.distance;
            if (Mathf.Abs(through.y) > Level)
                return false;
            float offset = Mathf.Max(hit.distance, LeastOffset);
            for (float thick = Step; thick <= MaxWall + 1e-4f; thick += Step)
            {
                var at = hit.point + through * (thick + offset);
                if (!geometry.IsFree(at, offset * .9f))
                    continue;
                // The far face is the nearest surface to the spot and looks at it: the spot is past this wall, not in a
                // room beyond a second one.
                if (!geometry.Nearest(at, offset * 1.5f, out var back, barrier) || Vector3.Dot(back.point - at, through) > -offset * .5f)
                    return false;
                if (Open(probe, at, geometry, barrier))
                    return false;
                spot = at;
                wall = thick;
                return true;
            }
            return false;
        }

        // Nothing that separates light between the two points.
        private static bool Open(Vector3 a, Vector3 b, ProbeGeometryIndex geometry, ProbeSourceFilter barrier)
        {
            var line = b - a;
            float length = line.magnitude;
            return length < 1e-3f || !geometry.Ray(a, line / length, length - .002f, out _, barrier);
        }
    }
}
