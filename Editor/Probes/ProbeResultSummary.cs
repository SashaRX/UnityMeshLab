// ProbeResultSummary.cs — a run's result as the Light Probes tab words it: what each probe is for (its class), the places
// that need a look grouped by room, and the rooms with a remark. Pure data in and out.

using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    // What a probe of the result is there for, as few classes as a person tells apart by colour. A class is what the probe
    // does for the light, whichever calculation placed it: a room's and the open space's probes share the classes.
    internal enum ProbeClass
    {
        // Where walls turn: the corners of a room, a wall's protrusion, the outer and inner corners of buildings outside.
        Corner,
        // Round what stands in a room: over furniture, low beside it, at its edges.
        Props,
        // Where nothing else stands and a place would be left without light of its own: between the places where the light
        // changes, at the rim, round the level's volume, the open middle of a large room, and what the checks add.
        Fill,
        // Where the light changes: both sides of a door and a window, the edge of a cover and of the sun's shadow, the way
        // into a room, the pool of light of a baked lamp.
        Light,
        Manual,
        // The centres of moving objects.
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
        public const string NoZone = "no room";
        // A room with fewer probes has no tetrahedron of its own.
        public const int FewProbes = 4;

        public static readonly int ClassCount = System.Enum.GetValues(typeof(ProbeClass)).Length;

        // Whether the open space's calculation placed the probe (a moving object's centre is told apart by its room).
        public static bool IsOpenSpace(ProbeCandidatePurpose purpose) => purpose == ProbeCandidatePurpose.OutdoorLow || purpose == ProbeCandidatePurpose.OutdoorHigh;

        // reason: why the probe stands there, as the calculation wrote it. The open space gives every probe one of two
        // purposes (low and high), so what its probe is for is read from the reason; a room's probe is told by its purpose.
        public static ProbeClass ClassOf(ProbeCandidatePurpose purpose, string reason = null)
        {
            switch (purpose)
            {
                case ProbeCandidatePurpose.PortalLow:
                case ProbeCandidatePurpose.PortalHigh:
                case ProbeCandidatePurpose.WindowLow:
                case ProbeCandidatePurpose.WindowHigh:
                case ProbeCandidatePurpose.WindowOutsideLow:
                case ProbeCandidatePurpose.WindowOutsideHigh:
                case ProbeCandidatePurpose.Lamp:
                case ProbeCandidatePurpose.LightEdgeLow:
                case ProbeCandidatePurpose.LightEdgeHigh:
                    return ProbeClass.Light;
                case ProbeCandidatePurpose.FurnitureTop:
                case ProbeCandidatePurpose.FurnitureLow:
                case ProbeCandidatePurpose.FurnitureEdge:
                    return ProbeClass.Props;
                case ProbeCandidatePurpose.Coverage:
                case ProbeCandidatePurpose.Isolation:
                case ProbeCandidatePurpose.Fill:
                    return ProbeClass.Fill;
                case ProbeCandidatePurpose.Manual:
                    return ProbeClass.Manual;
                case ProbeCandidatePurpose.OutdoorLow:
                case ProbeCandidatePurpose.OutdoorHigh:
                    return OpenSpaceClass(reason);
                case ProbeCandidatePurpose.MovingCentre:
                    return ProbeClass.Moving;
                default:
                    return ProbeClass.Corner;
            }
        }

        // An open-space probe's class by the words its reason starts with. A reason nobody wrote, or one this does not know
        // (a later kind of place), is a fill: the class that claims nothing about the light.
        private static ProbeClass OpenSpaceClass(string reason)
        {
            if (string.IsNullOrEmpty(reason))
                return ProbeClass.Fill;
            if (Starts(reason, ProbeOutdoorPlacement.OuterCornerPrefix) || Starts(reason, ProbeOutdoorPlacement.InnerCornerPrefix))
                return ProbeClass.Corner;
            if (Starts(reason, ProbeOutdoorPlacement.CoverEdgePrefix) || Starts(reason, ProbeOutdoorPlacement.SunEdgePrefix)
                || Starts(reason, ProbeOutdoorPlacement.EntranceReason) || Starts(reason, ProbeOutdoorOptimizer.SunGapPrefix))
                return ProbeClass.Light;
            return ProbeClass.Fill;
        }

        private static bool Starts(string text, string prefix) => text.StartsWith(prefix, System.StringComparison.Ordinal);

        // Accepted probes per class, indexed by the class.
        public static int[] CountByClass(IEnumerable<ProbeCandidate> candidates)
        {
            var counts = new int[ClassCount];
            foreach (var candidate in candidates.Where(candidate => candidate.status == ProbeCandidateStatus.Accepted))
                counts[(int)ClassOf(candidate.purpose, candidate.reason)]++;
            return counts;
        }

        // What a result leaves unchecked, in a line, or null.
        public static string Unchecked(ProbeRunResult result) => result.Outdoor == null ? (result.OpenSpace != null ? Unchecked(result.OpenSpace) : null)
            : result.Layout.Points.Count == 0 ? "Open space: not checked, there was no place to measure (nothing seen in the region but colliders, or no ground)."
            : $"Open space: checked only at {UiNumber.Of(result.Outdoor.Settings.MeasureHeight, "0.#")} m over the ground every "
              + $"{UiNumber.Of(result.Outdoor.Settings.MeasureStep, "0.#")} m, with the rooms' "
              + "probes (those calculated with it, else the draft's); probes of other groups in the scene are not taken in, and the brightness of the light is not compared.";

        public static bool IsProblem(ProbeUsePoint point, float leakThreshold) => !point.inside || point.leak > leakThreshold;

        // A set by the common measure (ProbeQuality) in a line, for the tab and the notes. `subject`: whose set it is.
        public const string WholeSet = "The whole set as Unity will blend it";
        public const string DraftSet = "The draft as Unity will blend it";
        public const string CalculatedSet = "The calculation's own set, measured the same way";

        // Only what was found is said: a row of zeros hides the one number that is not. A set with nothing found says what it was
        // measured against, also where probes put so on purpose are named after it.
        public static string Quality(ProbeQualityReport quality, string subject = WholeSet)
        {
            string players = Counted(quality.Players, "place of the player", "places of the player");
            string objects = Counted(quality.Objects, "object lit by the probes", "objects lit by the probes");
            string moving = MovingObjects(quality), openings = OpeningPairs(quality);
            var found = new List<string>();
            if (quality.PlayersOutside > 0 || quality.PlayersLeaking > 0)
                found.Add($"of {players} {OutsideOrLeaking(quality.PlayersOutside, quality.PlayersLeaking)}");
            if (quality.ObjectsOutside > 0 || quality.ObjectsLeaking > 0)
                found.Add($"of {objects} {OutsideOrLeaking(quality.ObjectsOutside, quality.ObjectsLeaking)}");
            if (quality.ProbesInColliders > 0 || moving.Length > 0)
                found.Add($"{Counted(quality.ProbesInColliders, "probe", "probes")} in colliders{moving}");
            if (quality.ClosePairs > 0 || openings.Length > 0)
                found.Add($"{Counted(quality.ClosePairs, "pair", "pairs")} of probes closer than {UiNumber.Of(ProbeQualityReport.PairDistance, "0.#")} m{openings}");
            if (QualityClean(quality) && quality.ClosePairs == 0)
                found.Insert(0, $"nothing to mend at {players} and {objects}");
            return $"{subject}, {Counted(quality.Probes, "probe", "probes")}: {string.Join("; ", found)}.";
        }

        private static string OutsideOrLeaking(int outside, int leaking)
        {
            string leaks = $"{UiNumber.Count(leaking)} with light from behind a wall";
            if (outside == 0)
                return leaks;
            string beyond = $"{UiNumber.Count(outside)} outside the probes";
            return leaking == 0 ? beyond : beyond + " and " + leaks;
        }

        private static string Counted(int count, string one, string many) => $"{UiNumber.Count(count)} {(count == 1 ? one : many)}";

        // The close pairs at openings, said beside the pairs they are not counted with.
        internal static string OpeningPairs(ProbeQualityReport quality) => quality.OpeningPairs == 0 ? ""
            : $" ({quality.OpeningPairs} more on the two sides of one opening, put so on purpose)";

        // The probes at the centres of moving objects, said beside the probes in colliders they are not counted with.
        internal static string MovingObjects(ProbeQualityReport quality) => quality.ProbesInMovingObjects == 0 ? ""
            : $" ({quality.ProbesInMovingObjects} more at the centres of moving objects, inside their models on purpose)";

        // Two measures of one set by the common measure, before and after a change of it, in a line.
        public static string QualityChange(ProbeQualityReport before, ProbeQualityReport after) =>
            $"By the common measure, before and after: probes {before.Probes} and {after.Probes}; places of the player outside the probes "
            + $"{before.PlayersOutside} and {after.PlayersOutside}, with light from behind a wall {before.PlayersLeaking} and {after.PlayersLeaking}; objects outside the "
            + $"probes {before.ObjectsOutside} and {after.ObjectsOutside}, with light from behind a wall {before.ObjectsLeaking} and {after.ObjectsLeaking}; probes in "
            + $"colliders {before.ProbesInColliders} and {after.ProbesInColliders}; pairs closer than {UiNumber.Of(ProbeQualityReport.PairDistance, "0.#")} m {before.ClosePairs} and "
            + $"{after.ClosePairs}{OpeningPairsChange(before, after)}.";

        private static string OpeningPairsChange(ProbeQualityReport before, ProbeQualityReport after) => before.OpeningPairs == 0 && after.OpeningPairs == 0 ? ""
            : $" ({before.OpeningPairs} and {after.OpeningPairs} more on the two sides of one opening, put so on purpose)";

        // A change that made nothing worse by the common measure: no more receivers with a problem of any kind, no more probes
        // in colliders. Kind by kind: a place outside the probes fewer and a leak more is a new problem, not none.
        public static bool QualityNotWorse(ProbeQualityReport before, ProbeQualityReport after) =>
            after.PlayersOutside <= before.PlayersOutside && after.PlayersLeaking <= before.PlayersLeaking
            && after.ObjectsOutside <= before.ObjectsOutside && after.ObjectsLeaking <= before.ObjectsLeaking
            && after.ProbesInColliders <= before.ProbesInColliders;

        // Nothing in a measure for a person to look at: every receiver inside the probes with its own side's light, no probe
        // in a collider. Close pairs cost probes, not light: they do not make a set one to look at.
        public static bool QualityClean(ProbeQualityReport quality) => quality.Problematic == 0 && quality.ProbesInColliders == 0;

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

        // Why the calculation could not start in a room, and what to do: a floor that is not there is no floor without a collider.
        private static string NowhereToStart(ProbeSpaceZone zone) => zone.hasFreeSeed
            ? "no place for the player to stand was found in it. Fine for a closed-off space; if the player gets in there, its floor needs a collider."
            : "no drawn floor with a ceiling over it was found in it. One of the two may be switched off, or the floor counted to another room.";

        // Rooms with a remark and maybe no problem point: an opening into floor filed under no room; of a room-by-room run,
        // not calculated or nearly empty. `at`: the place the remark is about, null where the run keeps none.
        public static List<(string room, string note, Vector3? at)> RoomNotes(ProbeRunResult result)
        {
            var notes = new List<(string room, string note, Vector3? at)>();
            var space = result.Analysis;
            if (space != null && result.Rooms == null)
            {
                foreach (var exit in space.Exits)
                    notes.Add((space.Zones[exit.zoneA].name, $"an opening at {exit.bounds.center.ToString("F1", CultureInfo.InvariantCulture)} into floor filed under no room: probes on this side only; "
                        + "take the part behind it as a room (its name in Scene Rules, or a Rooms area) to calculate it", exit.bounds.center));
                foreach (var zone in space.Zones.Where(zone => zone.selected))
                {
                    int own = result.Accepted.Count(candidate => candidate.zone == zone.name);
                    if (own >= FewProbes)
                        continue;
                    notes.Add((zone.name, zone.hasFreeSeed && zone.hasReachSeed
                        ? "fewer than four probes: the room cannot be entered or its probes fall outside its box"
                        : (own == 0 ? "no probes" : own == 1 ? "1 probe" : own + " probes") + ": " + NowhereToStart(zone), zone.bounds.center));
                }
            }
            if (result.Rooms == null)
                return notes;
            foreach (var room in result.Rooms)
            {
                if (room.Error != null)
                    notes.Add((room.Zone, "not calculated: " + room.Error, null));
                else if (result.Accepted.Count(candidate => candidate.zone == room.Zone) < FewProbes)
                    notes.Add((room.Zone, "fewer than four probes: the room cannot be entered or is switched off", null));
            }
            return notes;
        }
    }
}
