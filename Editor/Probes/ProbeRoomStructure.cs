// ProbeRoomStructure.cs — a room's probes read from the structure of its air, as the open ground's are (ProbeStructurePlacement,
// Documentation~/Dev/Probes/PLACEMENT_AUDIT.md 4.7 and §5 step 5): the room's reachable air from its voxel grid as columns
// (ProbeOutdoorSurface.FromSpace), the air in layers with its light (ProbeAirField: under the ceiling, or in the sun that comes
// through a window), each volume of one light outlined in the low and the high layer, the outlines' vertices as sites (the
// room's corners, a door's jambs where the air goes on through it, a thing standing in the room, the edge of the sun's pool),
// one selection, a sparse fill of a large room, the last pass inside each probe's own light; then the baked lamps' pools. Each
// probe is checked against the room's grid as the generator's are, and filed under the room it stands in. Pure data: on a worker.
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEngine;

namespace SashaRX.MeshLab
{
    internal static class ProbeRoomStructure
    {
        // The room's air is read on columns this far apart, in cells of ProbeAirSettings.CellSize.
        public const float ColumnSize = .25f;

        // The light of a room's air as the open ground's settings carry it: the sun (its direction, as ProbeRun.Sun reads it), the
        // two heights of the probes and the room's scale, a room's corners being closer than a street's.
        // The low probes stand a little under the lowest height the room's check reads the light at (ProbeLayoutSettings.UseHeights,
        // half a metre): at that very height the places by the floor lie in the bottom face of the probes' hull, and the spread
        // of half a millimetre every probe is given (ProbeCandidateGenerator.Jitter) decides which of them are inside it.
        public static ProbeOutdoorSettings LightSettings() => new ProbeOutdoorSettings
        {
            StructurePlacement = true, LowHeight = .45f, HighHeight = 2.2f, LevelGap = 1.5f, ObjectMaxSide = 3f, MinClearance = .12f, CoverHeight = 6f,
            // What shades a window: the building across the street, not a hill a kilometre off; the run reads the scene this far
            // towards the sun for each room.
            SunReach = 40f, SunFetch = 40f,
        };

        public static ProbeAirSettings Air() => new ProbeAirSettings { CellSize = .5f, LayerStep = .25f, Height = 3f, MinVolume = .5f };

        // A room's corner probe stands this far from its walls: no further than the places the room's check reads the light
        // at (ProbeLayoutSettings.UseClearance), so the corners' probes hold those places between them, and off the wall by
        // more than the candidates' own offset (ProbeCandidateSettings.Offset).
        public const float WallOffset = .2f;
        // Along a flight of stairs or a ramp between walls, a probe by the wall at every this much of rise, and at its foot and head: half the step
        // between levels (LightSettings' LevelGap), so a place on the flight has the flight's own probes round it.
        public const float RiseSpacing = .75f;
        // A step of the floor as the room's outline reads it: the walk's step (ProbeSpaceSettings.StepHeight, .3) and a cell or two.
        public const float RiseStep = .45f;
        // A ceiling this much lower over the same ground is a slab with air of its own under it: probes by the walls at its mouth.
        public const float CoverStep = 1f;

        // fillSpacing: the room's Fill every (ProbeCandidateSettings.FillSpacing); 0: no fill, as the candidate generator's.
        public static ProbeStructurePlacementSettings Structure(float fillSpacing) => new ProbeStructurePlacementSettings
        {
            OutlineTolerance = .3f, MinTurn = 30f, MinFace = .6f, Inset = .35f, WallOffset = WallOffset, RiseSpacing = RiseSpacing, RiseStep = RiseStep, CoverStep = CoverStep, TurnSpacing = .8f, EdgeSpacing = 1.5f, RimSpacing = 4f,
            FillSpacing = Mathf.Max(0f, fillSpacing), RefineReach = .6f, MergeDistance = .5f, MinHole = .25f,
        };

        internal const string Prefix = "Room structure: ";
        // What the run's notes of the rooms' structure begin with.
        internal const string NotePrefix = "Rooms' air: ";
        // The run's one note of the rooms' sun (ProbeRun.Sun), for every room.
        internal const string SunNote = NotePrefix + "the sun. ";

        // sources: measured (ProbeCandidateGenerator.MeasureFurniture) before: the spacing's walls read a piece of furniture's size.
        // casts: what throws the sun's shadow, by the sources of lightTriangles when given.
        // light: the room's light settings with the sun filled in (LightSettings, ProbeRun.Sun); null: no sun. casts: what throws the
        // sun's shadow. lamps: the baked lamps over the rooms (null: none). Notes: what the reading found, for the run's report.
        public static List<ProbeCandidate> Place(ProbeSpaceAnalysis space, ProbeTriangle[] triangles, ProbeGeometryIndex geometry, IReadOnlyList<ProbeGeometrySource> sources,
            ProbeCandidateSettings settings, ProbeOutdoorSettings light, ProbeSourceFilter casts, IReadOnlyList<ProbeLamp> lamps, List<string> notes,
            CancellationToken cancel, ProbeTriangle[] lightTriangles = null)
        {
            light = light ?? LightSettings();
            // The air is read in the grid's frame, so a room turned to the world's axes has its walls along the columns and its
            // corners as the outline's vertices (on the world's columns its walls would be stairs straightened into a slope).
            // The geometry and the sun are turned into that frame with it, and the probes back.
            var grid = space.Grid;
            // lightTriangles: the geometry the light is read over (the room's with what stands towards the sun), its sources those
            // `casts` names; null: the room's own.
            var lit = lightTriangles ?? triangles;
            var local = geometry;
            if (!grid.Aligned)
                local = new ProbeGeometryIndex(ToFrame(lit, grid.Inverse), cancel);
            else if (lightTriangles != null)
                local = new ProbeGeometryIndex(lightTriangles, cancel);
            var localLight = light;
            if (!grid.Aligned)
            {
                localLight = light.Copy();
                localLight.SunDirection = grid.Inverse * light.SunDirection;
            }
            var surface = ProbeOutdoorSurface.FromSpace(space, ColumnSize, cancel);
            var air = ProbeAirField.Build(surface, local, casts, localLight, Air(), cancel);
            notes?.AddRange(air.Notes.Select(note => NotePrefix + note));
            var outcome = ProbeStructurePlacement.Place(air, local, localLight, Structure(settings.FillSpacing), cancel);
            if (!grid.Aligned)
                foreach (var probe in outcome.Candidates)
                {
                    probe.position = grid.Rotation * probe.position;
                    probe.found = grid.Rotation * probe.found;
                }
            notes?.AddRange(outcome.Notes.Select(note => NotePrefix + note));

            // The openings first, as the generator's: the pair across a door between rooms and a window's pair on both its faces
            // (the outer one stands outside the reachable air, where no site of it is); the air's probes after them give way to
            // them in the spacing below.
            var candidates = new List<ProbeCandidate>(outcome.Candidates.Count);
            ProbeCandidateGenerator.AddOpenings(space, triangles, geometry, sources, settings, candidates, cancel);
            foreach (var probe in outcome.Candidates)
            {
                cancel.ThrowIfCancellationRequested();
                candidates.Add(AsRoom(probe));
            }
            ProbeCandidateGenerator.AddLamps(geometry, sources, lamps, settings, candidates);
            var selected = new HashSet<string>(space.Zones.Where(zone => zone.selected).Select(zone => zone.name));
            foreach (var candidate in candidates)
            {
                cancel.ThrowIfCancellationRequested();
                ProbeCandidateGenerator.Check(space, geometry, candidate, settings);
                // A probe of the air past a door, in a room not calculated now: its neighbour's, standing in for that room's own
                // probes in the checks, as the generator's are.
                if (candidate.status == ProbeCandidateStatus.Accepted && candidate.zone != null && !selected.Contains(candidate.zone))
                    candidate.status = ProbeCandidateStatus.Context;
            }
            // A lamp's pool on a corner's probe: one of the two, and lamps sharing a pool (LampSpacing) one probe, as the generator
            // keeps them; the openings' and the structure's probes come first in the list, so a lamp gives way to them.
            ProbeCandidateGenerator.MarkDuplicates(candidates, settings);
            ProbeCandidateGenerator.ApplySpacing(geometry, candidates, settings, ProbeCandidateGenerator.SpacingWallFilter(sources, settings));
            return candidates;
        }

        // The triangles turned by `turn` (into a turned grid's frame).
        private static ProbeTriangle[] ToFrame(ProbeTriangle[] triangles, Quaternion turn)
        {
            var turned = new ProbeTriangle[triangles.Length];
            for (int i = 0; i < triangles.Length; i++)
            {
                var t = triangles[i];
                turned[i] = new ProbeTriangle(turn * t.a, turn * t.b, turn * t.c, turn * t.normal, t.source, t.architecture);
            }
            return turned;
        }

        // An open ground's probe of the structure as a room's: its purpose by what it stands for and its layer, its zone left to
        // the room's check (the room it stands in).
        internal static ProbeCandidate AsRoom(ProbeCandidate probe)
        {
            bool low = probe.purpose != ProbeCandidatePurpose.OutdoorHigh;
            var role = ProbeRoles.Outdoor(probe);
            probe.purpose = PurposeOf(role, low);
            probe.reason = Prefix + probe.reason;
            probe.zone = null;
            return probe;
        }

        internal static ProbeCandidatePurpose PurposeOf(ProbeRole role, bool low)
        {
            switch (role)
            {
                case ProbeRole.Corner:
                    return low ? ProbeCandidatePurpose.CornerLow : ProbeCandidatePurpose.CornerHigh;
                case ProbeRole.Opening:
                    return low ? ProbeCandidatePurpose.PortalLow : ProbeCandidatePurpose.PortalHigh;
                case ProbeRole.ObjectCorner:
                    return low ? ProbeCandidatePurpose.FurnitureLow : ProbeCandidatePurpose.FurnitureTop;
                case ProbeRole.ShadowVertex:
                case ProbeRole.ShadowRun:
                case ProbeRole.CoverEdge:
                    return low ? ProbeCandidatePurpose.LightEdgeLow : ProbeCandidatePurpose.LightEdgeHigh;
                default:
                    return ProbeCandidatePurpose.Fill;
            }
        }
    }
}
