using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace SashaRX.MeshLab
{
    [Flags]
    internal enum ProbeSliceLayers
    {
        None = 0,
        Geometry = 1,
        Free = 2,
        Reachable = 4,
        Leaks = 8,
        Portals = 16,
        All = Geometry | Free | Reachable | Leaks | Portals,
    }

    // A finished run as its author looks at it: one horizontal layer of the voxel grid as colours, a candidate's colour by what it
    // is for, and the run's numbers in lines. Pure data in and out; the tab draws what it gets.
    internal static class ProbeDebugView
    {
        public static readonly Color32 Empty = new Color32(0, 0, 0, 0);
        public static readonly Color32 LeakColor = new Color32(255, 40, 40, 200);
        public static readonly Color32 PortalColor = new Color32(255, 230, 40, 200);
        public static readonly Color32 ReachableColor = new Color32(60, 200, 90, 130);
        public static readonly Color32 FreeColor = new Color32(70, 130, 255, 90);
        public static readonly Color32 ArchitectureColor = new Color32(235, 235, 235, 220);
        public static readonly Color32 GlassColor = new Color32(120, 230, 255, 200);
        public static readonly Color32 FurnitureColor = new Color32(200, 140, 80, 220);
        // Seen but not stopping the player, and stopping the player but not seen.
        public static readonly Color32 VisualOnlyColor = new Color32(255, 120, 220, 200);
        public static readonly Color32 ColliderOnlyColor = new Color32(150, 90, 255, 200);

        public static readonly (string name, Color32 color)[] Legend =
        {
            ("walls, floors", ArchitectureColor), ("glass", GlassColor), ("furniture", FurnitureColor), ("seen, no collider", VisualOnlyColor),
            ("collider, not seen", ColliderOnlyColor), ("free", FreeColor), ("player can be here", ReachableColor), ("opening between rooms", PortalColor), ("not enclosed", LeakColor),
        };

        // Layer `layer` of the grid (0 at the bottom), SizeX by SizeZ, row by row along Z: the order Texture2D.SetPixels32 takes.
        public static Color32[] Slice(ProbeSpaceAnalysis space, int layer, ProbeSliceLayers show)
        {
            var grid = space.Grid;
            var pixels = new Color32[grid.LayerStride];
            int offset = Mathf.Clamp(layer, 0, grid.SizeY - 1) * grid.LayerStride;
            for (int i = 0; i < pixels.Length; i++)
                pixels[i] = CellColor(space, offset + i, show);
            return pixels;
        }

        public static Color32 CellColor(ProbeSpaceAnalysis space, int index, ProbeSliceLayers show)
        {
            if ((show & ProbeSliceLayers.Leaks) != 0 && space.Has(index, ProbeCellStates.Leak))
                return LeakColor;
            if ((show & ProbeSliceLayers.Portals) != 0 && space.Has(index, ProbeCellStates.Portal))
                return PortalColor;
            if ((show & ProbeSliceLayers.Reachable) != 0 && space.Has(index, ProbeCellStates.Reachable))
                return ReachableColor;
            if ((show & ProbeSliceLayers.Free) != 0 && space.Has(index, ProbeCellStates.Free))
                return FreeColor;
            if ((show & ProbeSliceLayers.Geometry) == 0)
                return Empty;
            byte solid = space.Grid.Solid[index];
            bool collider = space.Collision[index] != 0;
            if (solid == 0)
                return collider ? ColliderOnlyColor : Empty;
            if (!collider)
                return VisualOnlyColor;
            if ((solid & (byte)ProbeGeometryClass.Architecture) != 0)
                return ArchitectureColor;
            if ((solid & (byte)ProbeGeometryClass.Glass) != 0)
                return GlassColor;
            return (solid & (byte)ProbeGeometryClass.Furniture) != 0 ? FurnitureColor : Empty;
        }

        // The height of a layer's middle, in the grid's own axes.
        public static float LayerHeight(ProbeVoxelGrid grid, int layer) => grid.Origin.y + (layer + .5f) * grid.CellSize;

        // The layer a metre above the floor of the first selected zone: where a slice says most about a room.
        public static int DefaultLayer(ProbeSpaceAnalysis space)
        {
            var grid = space.Grid;
            var zone = space.Zones.FirstOrDefault(candidate => candidate.selected);
            float y = zone != null ? grid.ToLocal(zone.bounds.center).y - zone.bounds.extents.y + 1f : grid.Origin.y + grid.SizeY * grid.CellSize * .5f;
            return Mathf.Clamp(Mathf.RoundToInt((y - grid.Origin.y) / grid.CellSize), 0, grid.SizeY - 1);
        }

        public static Color PurposeColor(ProbeCandidatePurpose purpose)
        {
            switch (purpose)
            {
                case ProbeCandidatePurpose.CornerLow: return new Color(1f, .55f, .1f);
                case ProbeCandidatePurpose.CornerHigh: return new Color(1f, .85f, .2f);
                case ProbeCandidatePurpose.PortalLow: return new Color(.25f, .9f, .35f);
                case ProbeCandidatePurpose.PortalHigh: return new Color(.3f, .8f, 1f);
                case ProbeCandidatePurpose.ProtrusionLow: return new Color(.75f, .45f, 1f);
                case ProbeCandidatePurpose.ProtrusionHigh: return new Color(.9f, .7f, 1f);
                case ProbeCandidatePurpose.FurnitureTop: return new Color(.6f, .35f, .15f);
                case ProbeCandidatePurpose.FurnitureLow: return new Color(.85f, .6f, .35f);
                case ProbeCandidatePurpose.FurnitureEdge: return new Color(.7f, .5f, .3f);
                case ProbeCandidatePurpose.WindowLow: return new Color(.4f, 1f, .8f);
                case ProbeCandidatePurpose.WindowHigh: return new Color(.5f, .9f, 1f);
                case ProbeCandidatePurpose.WindowOutsideLow: return new Color(.3f, .8f, .6f);
                case ProbeCandidatePurpose.WindowOutsideHigh: return new Color(.4f, .7f, .9f);
                case ProbeCandidatePurpose.OutdoorLow: return new Color(.95f, .9f, .3f);
                case ProbeCandidatePurpose.OutdoorHigh: return new Color(1f, 1f, .65f);
                case ProbeCandidatePurpose.MovingCentre: return new Color(.2f, .95f, .95f);
                case ProbeCandidatePurpose.Coverage: return Color.white;
                case ProbeCandidatePurpose.Isolation: return new Color(1f, .3f, .6f);
                case ProbeCandidatePurpose.Fill: return new Color(.55f, .75f, 1f);
                case ProbeCandidatePurpose.Lamp: return new Color(1f, .95f, .45f);
                case ProbeCandidatePurpose.LightEdgeLow: return new Color(1f, .7f, .25f);
                case ProbeCandidatePurpose.LightEdgeHigh: return new Color(1f, .82f, .5f);
                default: return new Color(.8f, .8f, .8f);
            }
        }

        // An empty room's reason without the room's name in front, for its line in the list of rooms.
        private static string EmptyWords(ProbeRoomRun room)
        {
            int colon = room.Empty.IndexOf(": no ", StringComparison.Ordinal);
            return (colon >= 0 ? room.Empty.Substring(colon + 2) : room.Empty).TrimEnd('.');
        }

        // The run in numbers, a line each: the grid, the time of each stage, what is not enclosed, the rooms, the openings, the
        // candidates by status and what the layout did.
        public static List<string> Stats(ProbeRunResult result)
        {
            using (UiNumber.Invariant())
                return StatLines(result);
        }

        private static List<string> StatLines(ProbeRunResult result)
        {
            var lines = new List<string>();
            // Rooms calculated one at a time leave the last room's space behind: its grid is not the run's.
            var space = result.Rooms == null ? result.Analysis : null;
            if (result.Rooms != null)
            {
                lines.Add($"Rooms calculated one at a time: {result.Rooms.Count}");
                foreach (var room in result.Rooms)
                    lines.Add(room.Error != null ? $"  {room.Zone}: not calculated, {room.Error}"
                        : room.Empty != null ? $"  {room.Zone}: 0 probes of its own ({EmptyWords(room)})"
                        : $"  {room.Zone}: {(room.Result != null ? room.Result.Count(candidate => candidate.status == ProbeCandidateStatus.Accepted) : 0)} probes of its own");
            }
            if (space != null)
            {
                var grid = space.Grid;
                lines.Add($"Grid {grid.SizeX}×{grid.SizeY}×{grid.SizeZ} = {grid.Count:N0} cells of {grid.CellSize * 100f:0.#} cm");
                if (space.Timings.Count > 0)
                    lines.Add("Time: " + string.Join(", ", space.Timings.Select(pair => $"{pair.Key} {pair.Value:0.00} s")));
                lines.Add(space.LeakCells > 0
                    ? $"Not enclosed: {space.LeakCells:N0} cells of free space in {space.Leaks.Count} places (no floor, no cover above, or past the edge of the region)"
                    : "Enclosed: the free space of the calculated rooms has no way out");
                float cellVolume = grid.CellSize * grid.CellSize * grid.CellSize;
                foreach (var zone in space.Zones.Where(zone => zone.selected || zone.reachableCells > 0))
                {
                    string seeds = zone.selected && !(zone.hasFreeSeed && zone.hasReachSeed)
                        ? $"; no starting point ({string.Join(", ", new[] { zone.hasFreeSeed ? null : "free space", zone.hasReachSeed ? null : "standing" }.Where(part => part != null))})"
                        : "";
                    lines.Add($"{(zone.selected ? "●" : "○")} {zone.name}: free {zone.freeCells * cellVolume:0.0} m³, player {zone.reachableCells * cellVolume:0.0} m³, "
                        + $"standing cells {zone.standingCells:N0}, not enclosed {zone.leakCells:N0}{seeds}");
                }
                lines.Add($"Openings between rooms: {space.Portals.Count}");
                foreach (var portal in space.Portals)
                    lines.Add($"  {space.Zones[portal.zoneA].name} ↔ {space.Zones[portal.zoneB].name}: {portal.cells:N0} cells, "
                        + $"{portal.localBounds.size.x:0.00}×{portal.localBounds.size.y:0.00}×{portal.localBounds.size.z:0.00} m");
            }

            var outdoor = result.Outdoor;
            if (outdoor != null)
            {
                var surface = outdoor.Surface;
                var size = outdoor.Scope.Region.size;
                lines.Add($"Open space: region {size.x:0.#}×{size.y:0.#}×{size.z:0.#} m around {outdoor.Scope.From}; {outdoor.Scope.Colliders} colliders make it");
                lines.Add($"Columns {surface.SizeX}×{surface.SizeZ} of {surface.ColumnSize * 100f:0.#} cm; places with room to stand {surface.Spans.Length:N0}, "
                    + $"the player gets to {surface.ReachableCount:N0}; NavMesh triangles {outdoor.NavMeshTriangles:N0}{(surface.Seeded ? "" : " (none on the region: the ground is found by walking)")}");
                lines.Add($"Rooms left to the interior calculation: {outdoor.Scope.InteriorNames.Count}"
                    + (outdoor.Scope.InteriorNames.Count > 0 ? $" ({string.Join(", ", outdoor.Scope.InteriorNames.Take(12))}{(outdoor.Scope.InteriorNames.Count > 12 ? ", …" : "")})" : ""));
                var kinds = surface.Spans.Where(ProbeOutdoorSurface.Open).GroupBy(span => span.kind).OrderBy(group => group.Key)
                    .Select(group => $"{ProbeRun.KindName(group.Key)} {group.Count() * surface.ColumnSize * surface.ColumnSize:0} m²");
                lines.Add("Places by kind: " + string.Join(", ", kinds));
                lines.Add($"Probes {outdoor.Settings.LowHeight:0.##} m and {outdoor.Settings.HighHeight:0.##} m over the ground. "
                    + ProbeRun.PlacedNote(outdoor.Placed, outdoor.Settings));
            }

            var candidates = result.Candidates;
            lines.Add($"Candidates: {candidates.Count}; accepted {Count(candidates, ProbeCandidateStatus.Accepted)}, rejected {Count(candidates, ProbeCandidateStatus.Rejected)}, "
                + $"ambiguous {Count(candidates, ProbeCandidateStatus.Ambiguous)}, neighbours' context {Count(candidates, ProbeCandidateStatus.Context)}");
            var layout = result.Layout;
            if (layout != null && outdoor == null)
            {
                lines.Add($"Layout: merged {layout.Merged}, added for coverage {layout.AddedCoverage}, for isolation {layout.AddedIsolation} ({layout.Iterations} iterations), "
                    + $"unneeded removed {layout.Thinned}, from rows and clusters {layout.Optimized}");
                lines.Add($"Places the player can be at: {layout.Points.Count}; outside the probes {layout.Outside}; light from behind a wall {layout.Leaking} "
                    + $"(max {layout.MaxLeak:0.00}, mean {layout.MeanLeak:0.000})");
                lines.Add($"Tetrahedra {layout.Tetrahedra}, stretched {layout.Stretched}, edges through walls {layout.EdgesThroughWalls}");
            }
            return lines;
        }

        // One candidate, whatever its status: what the list of the result does not say about a rejected one.
        public static string Describe(ProbeCandidate candidate, int index) =>
            $"#{index} {candidate.purpose}, {candidate.status}, room {candidate.zone ?? ProbeResultSummary.NoZone}\n{candidate.reason}\nCheck: {candidate.check}\n"
            + $"Clearance {UiNumber.Of(candidate.clearance, "0.000")} m, moved {UiNumber.Of((candidate.position - candidate.found).magnitude, "0.000")} m from where it was found"
            + (candidate.pair >= 0 ? $"\nPair: #{candidate.pair}" : "");

        static int Count(List<ProbeCandidate> candidates, ProbeCandidateStatus status) => candidates.Count(candidate => candidate.status == status);
    }
}
