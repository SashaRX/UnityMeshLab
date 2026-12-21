// ProbeStructurePlacement.ShadowVolume.cs — the sun's shadow as a volume (Sasha, 2026-12-18: "по объёму нужно и в местах
// контакта и начала тени, потом по пенумбре"). Cut along the sun, the shadow of a thing is a wedge: its tip where the shadow
// begins on the ground, its foot where it meets what throws it, its top at the edge of what throws it, and between tip and top
// the slanted side, its edge in the air, the penumbra widening along it away from the thing. The ground's outline gives the
// tips (a corner of a shadow's volume against the sun, its shadow side); from each a ray to the sun finds the top, a ray down
// beside the thing the foot, and the slanted side gets a pair every PenumbraSpacing, one past the penumbra on each side.
// Above ShadowHigh over the floor those pairs stand ShadowHighSpacing apart (Sasha, 2026-12-18: the probes in the shadow
// higher than 2-3 m over the navmesh are too frequent). The air's layers stop a few metres over the floors: what stands
// over them is read by rays. Pure data: runs on a worker.
using System.Collections.Generic;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static partial class ProbeStructurePlacement
    {
        // In a reason after the shadow's edge prefix: the probe stands at the shadow's volume, not at its outline on the ground.
        internal const string VolumeMark = ", the shadow's volume: ";
        internal const string TopWords = "at the top of what throws it";
        internal const string FootWords = "at the foot of what throws it";
        internal const string PenumbraWords = "along the penumbra";
        // The layers of the probes over the air's own: the slanted side's shadow side and its sun side.
        internal const int AloftShadow = 1000, AloftSun = 1001;

        // What the probes of one shadow's volume are read with.
        private sealed class Wedge
        {
            public ProbeAirField air;
            public ProbeGeometryIndex geometry;
            public ProbeOutdoorSettings settings;
            public Vector3 toSun, sky;
            public float spread;
            public Site tip;
            public List<Site> sites;
        }

        // The probes of the shadow's volume whose tip is a corner of its outline on the ground (the shadow side's site).
        private static void ShadowVolume(ProbeAirField air, ProbeGeometryIndex geometry, ProbeOutdoorSettings settings, ProbeStructurePlacementSettings structure,
            Slices slice, Site tip, List<Site> sites)
        {
            if (geometry == null || structure.PenumbraSpacing <= 0f || settings.SunDirection.sqrMagnitude < 1e-6f)
                return;
            var toSun = settings.SunDirection.normalized;
            // The slanted side's normal in the section along the sun, towards the sky: the sun's side of the edge.
            var sky = Vector3.up - toSun * toSun.y;
            var flat = new Vector3(toSun.x, 0f, toSun.z);
            if (sky.sqrMagnitude < 1e-4f || flat.sqrMagnitude < 1e-4f)
                return;
            // The site stands in the shadow: the ray to the sun meets what throws it.
            if (!geometry.Ray(tip.position, toSun, settings.SunReach, out var top, air.Casts))
                return;
            float floor = air.Surface.Spans[air.Cells[tip.cell].span].floor;
            // A low thing's shadow (a barricade's, a car's): the ground's two layers hold all of it.
            if (top.point.y - floor < settings.HighHeight + air.Settings.LayerStep)
                return;
            var wedge = new Wedge
            {
                air = air, geometry = geometry, settings = settings, toSun = toSun, sky = sky.normalized, tip = tip, sites = sites,
                spread = Mathf.Tan(Mathf.Max(0f, settings.SunAngle) * .5f * Mathf.Deg2Rad),
            };
            float inset = structure.Inset;
            // The two sides of a pair stand as far apart as the ground's (an inset each side of the edge), and never within
            // the merge distance: the selection takes no site that close to a chosen one, whatever its light (Codex P2).
            float apart = Mathf.Max(2f * inset, structure.MergeDistance * 1.05f);
            // The top: just under the edge of what throws the shadow, and over it in the sun.
            var edge = top.point - toSun * inset;
            Aloft(wedge, edge, false, ProbeRole.ShadowVertex, TopWords, tip.weight, false);
            Aloft(wedge, edge + wedge.sky * apart, true, ProbeRole.ShadowVertex, TopWords, tip.weight, false);
            // Along the slanted side over the high layer: a pair past the penumbra, as wide there as the sun's disc looks from
            // the edge of what throws the shadow. Above ShadowHigh over the floor the next pair waits ShadowHighSpacing:
            // the light there changes slowly, and the ground's two layers already hold the shadow up to the high probes.
            float over = settings.HighHeight + air.Settings.LayerStep;
            float weight = ProbeRoles.OutdoorPriority(ProbeRole.ShadowRun);
            float wide = structure.ShadowHighSpacing;
            float lastHigh = float.NegativeInfinity;
            for (float along = structure.PenumbraSpacing; along < top.distance - inset - structure.PenumbraSpacing * .5f; along += structure.PenumbraSpacing)
            {
                var point = tip.position + toSun * along;
                float rise = point.y - floor;
                if (rise < over)
                    continue;
                if (wide > structure.PenumbraSpacing && rise > structure.ShadowHigh && along - lastHigh < wide)
                    continue;
                float half = (top.distance - along) * wedge.spread;
                // The shadow's side stands lower than the point by the penumbra: over the high layer too, or no pair at this
                // station (the ground's two layers hold the edge there; a sun side alone would bracket nothing).
                var shade = point - wedge.sky * half;
                if (shade.y - floor < over)
                    continue;
                bool high = rise > structure.ShadowHigh;
                int before = wedge.sites.Count;
                Aloft(wedge, shade, false, ProbeRole.ShadowRun, PenumbraWords, weight, high);
                Aloft(wedge, point + wedge.sky * (apart + half), true, ProbeRole.ShadowRun, PenumbraWords, weight, high);
                // A station both of whose sides were refused (in a surface, excluded, in the wrong light) does not spend the
                // wide step: the next one along the slant may still stand.
                if (high && wedge.sites.Count > before)
                    lastHigh = along;
            }
            Foot(wedge, slice, top.point - flat.normalized * inset, top.point.y - floor);
        }

        // The foot: under the top, off what throws the shadow, on the floor the shadow lies on; the low probe in the
        // shadow's own volume, the high one over it.
        private static void Foot(Wedge wedge, Slices slice, Vector3 beside, float rise)
        {
            var air = wedge.air;
            var settings = wedge.settings;
            if (!wedge.geometry.Ray(beside, Vector3.down, rise + settings.LevelGap, out var ground))
                return;
            int low = NearestOn(air, settings, slice, air.GridPoint(ground.point) + new Vector2(.5f, .5f), ground.point.y);
            if (low < 0 || Mathf.Abs(air.Centers[low].y - settings.LowHeight - ground.point.y) > settings.LevelGap)
                return;
            int span = air.Cells[low].span;
            int high = Mathf.Min(air.First[span] + HighLayer(air, settings), air.First[span + 1] - 1);
            Footing(wedge, low, new Vector3(beside.x, air.Centers[low].y, beside.z), 0);
            if (high > low)
                Footing(wedge, high, new Vector3(beside.x, air.Centers[high].y, beside.z), HighLayer(air, settings));
        }

        private static void Footing(Wedge wedge, int cell, Vector3 at, int layer)
        {
            var light = wedge.air.Cells[cell].light;
            if (!wedge.geometry.IsFree(at, wedge.settings.MinClearance) || wedge.air.Surface.InExcluded(at))
                return;
            wedge.sites.Add(new Site
            {
                position = at, cell = cell, volume = wedge.air.Cells[cell].volume, layer = layer, role = ProbeRole.ShadowVertex, light = light,
                reason = Reason(ProbeRole.ShadowVertex, FootWords, light != ProbeAirLight.Sun), weight = wedge.tip.weight,
                floor = wedge.air.Surface.Spans[wedge.air.Cells[cell].span].floor,
            });
        }

        // A probe over the air's layers on one side of the slanted side: kept only where that side's light stands, off the surfaces.
        // high: the station stands above ShadowHigh over the floor, so the selection spaces this run by ShadowHighSpacing.
        private static void Aloft(Wedge wedge, Vector3 at, bool sunSide, ProbeRole role, string where, float weight, bool high)
        {
            var geometry = wedge.geometry;
            bool lit = !geometry.Ray(at, wedge.toSun, wedge.settings.SunReach, out _, wedge.air.Casts);
            if (lit != sunSide || !geometry.IsFree(at, wedge.settings.MinClearance) || wedge.air.Surface.InExcluded(at))
                return;
            wedge.sites.Add(new Site
            {
                position = at, cell = wedge.tip.cell, volume = wedge.tip.volume, layer = sunSide ? AloftSun : AloftShadow, role = role,
                light = sunSide ? ProbeAirLight.Sun : ProbeAirLight.Shadow, aloft = true, high = high,
                reason = Reason(role, where, !sunSide), weight = weight,
            });
        }

        // The words ProbeRoles.Outdoor reads the role back from: a corner of the shadow, or its edge.
        private static string Reason(ProbeRole role, string where, bool shadowSide) =>
            ProbeOutdoorPlacement.SunEdgePrefix + (role == ProbeRole.ShadowVertex ? ProbeShadowEdges.CornerMark : "") + VolumeMark + where
            + (shadowSide ? ", the side in the shadow" : ", the side in the sun");
    }
}
