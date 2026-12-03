// ProbeResultSummary.cs — a run's result as the Light Probes tab words it: what each probe is for (its role), the places
// that need a look grouped by room, and the rooms with a remark. Pure data in and out.

using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    // Why a probe of the result is where it is, as few groups as a person tells apart by colour.
    internal enum ProbeRole
    {
        Opening,
        Wall,
        Furniture,
        Added,
        Manual,
        Outdoor,
        Moving,
    }

    // One room's problem places: use points outside the probes, and those whose light mixes with light from behind a wall.
    internal sealed class ProbeRoomProblems
    {
        public string Room;
        public int Outside;
        public int Leaking;
        public float MaxLeak;
        // Outside first, then by leak, worst first.
        public List<Vector3> Places = new List<Vector3>();
    }

    internal static class ProbeResultSummary
    {
        public const string NoZone = "no zone";
        // A room with fewer probes has no tetrahedron of its own.
        public const int FewProbes = 4;

        public static readonly int RoleCount = System.Enum.GetValues(typeof(ProbeRole)).Length;

        public static ProbeRole RoleOf(ProbeCandidatePurpose purpose)
        {
            switch (purpose)
            {
                case ProbeCandidatePurpose.PortalLow:
                case ProbeCandidatePurpose.PortalHigh:
                case ProbeCandidatePurpose.WindowLow:
                case ProbeCandidatePurpose.WindowHigh:
                case ProbeCandidatePurpose.WindowOutsideLow:
                case ProbeCandidatePurpose.WindowOutsideHigh:
                    return ProbeRole.Opening;
                case ProbeCandidatePurpose.FurnitureTop:
                case ProbeCandidatePurpose.FurnitureLow:
                case ProbeCandidatePurpose.FurnitureEdge:
                    return ProbeRole.Furniture;
                case ProbeCandidatePurpose.Coverage:
                case ProbeCandidatePurpose.Isolation:
                    return ProbeRole.Added;
                case ProbeCandidatePurpose.Manual:
                    return ProbeRole.Manual;
                case ProbeCandidatePurpose.OutdoorLow:
                case ProbeCandidatePurpose.OutdoorHigh:
                    return ProbeRole.Outdoor;
                case ProbeCandidatePurpose.MovingCentre:
                    return ProbeRole.Moving;
                default:
                    return ProbeRole.Wall;
            }
        }

        // Accepted probes per role, indexed by the role.
        public static int[] CountByRole(IEnumerable<ProbeCandidate> candidates)
        {
            var counts = new int[RoleCount];
            foreach (var candidate in candidates.Where(candidate => candidate.status == ProbeCandidateStatus.Accepted))
                counts[(int)RoleOf(candidate.purpose)]++;
            return counts;
        }

        // What a result leaves unchecked, in a line, or null.
        public static string Unchecked(ProbeRunResult result) => result.Outdoor == null ? null
            : result.Layout.Points.Count == 0 ? "Open space: not checked, there was no place to measure (nothing seen in the region but colliders, or no ground)."
            : $"Open space: checked only at {result.Outdoor.Settings.MeasureHeight:0.#} m over the ground every {result.Outdoor.Settings.MeasureStep:0.#} m, with the draft's "
              + "probes of the rooms; probes of other groups in the scene are not taken in, and how bright the light is is not compared.";

        public static bool IsProblem(ProbeUsePoint point, float leakThreshold) => !point.inside || point.leak > leakThreshold;

        // The rooms with problem points, the one with most first.
        public static List<ProbeRoomProblems> Problems(IEnumerable<ProbeUsePoint> points, float leakThreshold)
        {
            var rooms = new List<ProbeRoomProblems>();
            foreach (var group in points.Where(point => IsProblem(point, leakThreshold)).GroupBy(point => string.IsNullOrEmpty(point.zone) ? NoZone : point.zone))
            {
                var ordered = group.OrderByDescending(point => point.inside ? point.leak : float.MaxValue).ToList();
                var inside = ordered.Where(point => point.inside).ToList();
                rooms.Add(new ProbeRoomProblems
                {
                    Room = group.Key,
                    Outside = ordered.Count - inside.Count,
                    Leaking = inside.Count,
                    MaxLeak = inside.Count > 0 ? inside.Max(point => point.leak) : 0f,
                    Places = ordered.Select(point => point.position).ToList(),
                });
            }
            return rooms.OrderByDescending(room => room.Places.Count).ThenBy(room => room.Room, System.StringComparer.Ordinal).ToList();
        }

        // Rooms with a remark and maybe no problem point: an opening into floor filed under no room; of a room-by-room run,
        // not calculated or nearly empty.
        public static List<(string room, string note)> RoomNotes(ProbeRunResult result)
        {
            var notes = new List<(string room, string note)>();
            var space = result.Analysis;
            if (space != null && result.Rooms == null)
            {
                foreach (var exit in space.Exits)
                    notes.Add((space.Zones[exit.zoneA].name, $"an opening at {exit.bounds.center:F1} into floor filed under no room: probes on this side only; "
                        + "give the part behind it a zone (or an area) to calculate it"));
                foreach (var zone in space.Zones.Where(zone => zone.selected))
                {
                    if (result.Accepted.Count(candidate => candidate.zone == zone.name) >= FewProbes)
                        continue;
                    string start = zone.hasFreeSeed && zone.hasReachSeed ? "" : " (no place to start from inside its box: no floor with room over it)";
                    notes.Add((zone.name, "fewer than four probes: the room cannot be entered or its probes fall outside its box" + start));
                }
            }
            if (result.Rooms == null)
                return notes;
            foreach (var room in result.Rooms)
            {
                if (room.Error != null)
                    notes.Add((room.Zone, "not calculated: " + room.Error));
                else if (result.Accepted.Count(candidate => candidate.zone == room.Zone) < FewProbes)
                    notes.Add((room.Zone, "fewer than four probes: the room cannot be entered or is switched off"));
            }
            return notes;
        }
    }
}
