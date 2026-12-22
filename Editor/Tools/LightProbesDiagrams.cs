// LightProbesDiagrams.cs — the pictures beside the Fine-tuning of the Light Probes tab: how a room is read, where its
// probes stand, which are taken out, and the open ground. Each is drawn from the settings' values by the calculation's own
// rule in small (ProbePicture), over one made-up room or street: a picture explains a setting, the scene's probes are
// Calculate's. A blue handle in a picture is its setting, dragged.
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using static System.FormattableString;

namespace SashaRX.UnityMeshLab
{
    // The rules the pictures are drawn by, as pure data.
    internal static class ProbePicture
    {
        // The support as ProbeStructurePlacement.FillVolume gives it: a cell with no probe within the spacing gets one, cells
        // in their order. Metres; `closed`: where no cell is.
        internal static List<Vector2> Fill(Vector2 size, float cell, float spacing, IEnumerable<Vector2> standing, params Rect[] closed)
        {
            var added = new List<Vector2>();
            if (spacing <= 0f)
                return added;
            var near = standing.ToList();
            for (float y = cell * .5f; y < size.y; y += cell)
                for (float x = cell * .5f; x < size.x; x += cell)
                {
                    var at = new Vector2(x, y);
                    if (closed.Any(rect => rect.Contains(at)) || near.Exists(probe => (probe - at).sqrMagnitude <= spacing * spacing))
                        continue;
                    near.Add(at);
                    added.Add(at);
                }
            return added;
        }

        // Pairs on both sides of a rectangle's edge, `offset` off it: its corners, then along each side no further apart than the spacing.
        internal static List<Vector2> Around(Rect rect, float offset, float spacing)
        {
            var points = new List<Vector2>();
            foreach (float off in new[] { -offset, offset })
            {
                var loop = Rect.MinMaxRect(rect.xMin - off, rect.yMin - off, rect.xMax + off, rect.yMax + off);
                var corners = new[] { loop.min, new Vector2(loop.xMax, loop.yMin), loop.max, new Vector2(loop.xMin, loop.yMax) };
                for (int side = 0; side < 4; side++)
                {
                    Vector2 from = corners[side], to = corners[(side + 1) % 4];
                    int parts = Mathf.Max(1, Mathf.FloorToInt(Vector2.Distance(from, to) / spacing));
                    for (int i = 0; i < parts; i++)
                        points.Add(Vector2.Lerp(from, to, i / (float)parts));
                }
            }
            return points;
        }
    }

    internal sealed partial class LightProbesTool
    {
        const string CellKey = "LightProbes.cell", MarginKey = "LightProbes.margin", ProxyKey = "LightProbes.proxy", FillKey = "LightProbes.fill",
            LampsKey = "LightProbes.lamps", BakeryKey = "LightProbes.bakery", RoomWayKey = "LightProbes.roomWay", SpacingKey = "LightProbes.spacing",
            ToleranceKey = "LightProbes.tolerance", DensityKey = "LightProbes.density", GroundWayKey = "LightProbes.groundWay";

        static readonly UiRange CellRange = new UiRange(.025f, .2f, .005f), MarginRange = new UiRange(0f, 4f, .1f), ProxyRange = new UiRange(0f, 1.5f, .05f),
            FillRange = new UiRange(0f, 8f, .1f), SpacingRange = new UiRange(.1f, 1.5f, .05f), ToleranceRange = new UiRange(0f, .5f, .01f),
            DensityRange = new UiRange(.5f, 1.5f, .01f);

        static readonly GUIContent[] RoomWays =
        {
            new GUIContent("By structure", "A room's probes at the vertices of its air's volumes of one light, as the open ground's: its corners, a door's jambs, "
                + "what stands in the room, the edge of the sun's pool through a window, in a low and a high layer, a sparse fill of a large room, and a last "
                + "pass that keeps each probe in its own light; the lamps' pools after them."),
            new GUIContent("By candidates (old)", "The corners, openings, furniture and fill of the candidate generator."),
        };
        static readonly GUIContent[] GroundWays =
        {
            new GUIContent("By structure", "Probes at the vertices of the air's volumes of one light (the sun's shadow, what is overhead, the ways into rooms) and "
                + "of its outline (walls, things standing in the air), chosen by weight, a sparse support in large volumes, and a last pass that keeps each probe in its own light."),
            new GUIContent("By rounds (old)", "A sparse start, then rounds that add a pair where the check finds the light wrong."),
        };

        static Color ProbeColour(ProbeClass kind) => ProbePalette.Class(kind);
        static Color SunColour => Dim(ProbePalette.Air(ProbeAirLight.Sun), .16f);

        static Color Dim(Color colour, float alpha)
        {
            colour.a = alpha;
            return colour;
        }

        const float Dot = 4f;

        static void DrawProbe(UiDiagram d, Vector2 at, ProbeClass kind, float radius = Dot)
        {
            d.Disc(at, radius + 1f, UiTheme.DiagramBack);
            d.Disc(at, radius, ProbeColour(kind));
        }

        // A probe a check takes out: faint, crossed.
        static void Removed(UiDiagram d, Vector2 at)
        {
            d.Disc(at, Dot, UiTheme.DiagramObject);
            d.Ring(at, Dot + 2f, UiTheme.StateColor(UiState.Error), 2f);
        }

        static void DrawProbeKey()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Space(UiTheme.RowGap);
                UiStatus.Swatch(ProbeColour(ProbeClass.Corner), "corners", small: true);
                UiStatus.Swatch(ProbeColour(ProbeClass.Props), "objects", small: true);
                UiStatus.Swatch(ProbeColour(ProbeClass.Light), "light changes", small: true);
                UiStatus.Swatch(ProbeColour(ProbeClass.Fill), "fill", small: true);
                GUILayout.FlexibleSpace();
            }
        }

        // ── 1 Read the room ──

        // A lamp in the next room, this far past the wall: read only when the margin reaches it.
        const float NextDoorLamp = 1.2f;
        // The gap between a wall and a post in the lens, metres.
        const float LensGap = .07f;
        static readonly float[] Objects = { .3f, .5f, .8f, 1.2f };

        void ReadPicture(UiDiagram d)
        {
            // The room from above, 14 to a metre, and what is read around it.
            const float metre = 14f;
            var room = new Rect(65f, 72f, 78f, 56f);
            float margin = state.margin * metre;
            var read = new Rect(room.x - margin, room.y - margin, room.width + 2f * margin, room.height + 2f * margin);
            d.Box(read, UiTheme.DiagramWash);
            d.Frame(read, UiTheme.DiagramMeasure, UiDiagram.IsHot(MarginKey) ? 2f : 1f);
            d.Box(room, UiTheme.DiagramFloor);
            d.Frame(room, UiTheme.DiagramWall, 3f);
            d.Text(room.center, "room", TextAnchor.MiddleCenter);
            bool seen = state.margin >= NextDoorLamp;
            var lamp = new Vector2(room.xMax + NextDoorLamp * metre, room.y + 12f);
            if (seen) d.Disc(lamp, 9f, SunColour);
            d.Disc(lamp, 3f, seen ? ProbePalette.Air(ProbeAirLight.Sun) : UiTheme.DiagramObject);
            float edge = room.center.y + 14f;
            d.Measure(MarginKey, new Vector2(room.xMax, edge), new Vector2(read.xMax, edge));
            d.Text(new Vector2(104f, 202f), Invariant($"{state.margin:0.##} m: the lamp next door is {(seen ? "seen" : "missed")}"), TextAnchor.MiddleCenter, UiDiagram.IsHot(MarginKey));
            d.Knob(MarginKey, new Vector2(read.xMax, edge), true, metre, ref state.margin, MarginRange);

            // A wall and a post close up, 200 to a metre, in the voxels asked for.
            const float close = 200f;
            var lens = new Rect(214f, 10f, 140f, 84f);
            float wall = lens.x + 30f;
            d.Box(lens, UiTheme.DiagramFloor);
            // A kept value may lie outside the slider's bounds, zero too: the voxels would never end.
            float size = VoxelSize(state.cellSize);
            DrawVoxels(d, new Rect(wall, lens.y, lens.xMax - wall, lens.height), size * close, new Vector2(wall + LensGap * close + 26f, lens.center.y), 26f);
            d.Box(new Rect(lens.x, lens.y, wall - lens.x, lens.height), UiTheme.DiagramWall);
            float cell = wall + size * close, under = lens.yMax + 8f;
            d.Measure(CellKey, new Vector2(wall, under), new Vector2(cell, under));
            d.Text(new Vector2(lens.x, under + 14f), Invariant($"{size:0.###} m: a {LensGap * 100f:0} cm gap is {(size <= LensGap ? "found" : "lost")}"),
                lit: UiDiagram.IsHot(CellKey));
            d.Knob(CellKey, new Vector2(cell, under), true, close, ref state.cellSize, CellRange);

            DrawObjects(d);
        }

        // The voxel a picture is drawn with: the kept size inside the slider's bounds.
        internal static float VoxelSize(float kept) => Mathf.Clamp(kept, CellRange.Min, CellRange.Max);

        // The voxels a post fills, whole: those it touches.
        static void DrawVoxels(UiDiagram d, Rect area, float cell, Vector2 post, float radius)
        {
            for (float y = area.y; y < area.yMax; y += cell)
                for (float x = area.x; x < area.xMax; x += cell)
                {
                    var voxel = Rect.MinMaxRect(x, y, Mathf.Min(x + cell, area.xMax), Mathf.Min(y + cell, area.yMax));
                    var nearest = new Vector2(Mathf.Clamp(post.x, voxel.xMin, voxel.xMax), Mathf.Clamp(post.y, voxel.yMin, voxel.yMax));
                    if ((nearest - post).sqrMagnitude < radius * radius)
                        d.Box(voxel, UiTheme.DiagramObject);
                    d.Frame(voxel, UiTheme.DiagramFaint);
                }
            d.Ring(post, radius, UiTheme.DiagramText);
        }

        // Chairs of four sizes, 36 to a metre: one no higher than the line is taken as its box.
        void DrawObjects(UiDiagram d)
        {
            const float metre = 36f, floor = 188f, right = 356f;
            float x = 214f;
            foreach (float size in Objects)
            {
                float side = size * metre;
                var box = new Rect(x, floor - side, side, side);
                if (size <= state.proxyMaxSize)
                    d.Box(box, ProbeColour(ProbeClass.Corner));
                else
                {
                    float leg = Mathf.Max(1.5f, side * .12f);
                    d.Box(new Rect(box.x, box.y, leg, side), UiTheme.DiagramWall);
                    d.Box(new Rect(box.x, box.center.y, side, leg), UiTheme.DiagramWall);
                    d.Box(new Rect(box.xMax - leg, box.center.y, leg, side * .5f), UiTheme.DiagramWall);
                }
                x += side + 10f;
            }
            d.Box(new Rect(210f, floor, right - 210f, 1f), UiTheme.DiagramObject);
            float line = floor - state.proxyMaxSize * metre;
            d.Measure(ProxyKey, new Vector2(210f, line), new Vector2(right, line));
            d.Text(new Vector2(210f, floor + 14f), Invariant($"{state.proxyMaxSize:0.##} m: {Objects.Count(size => size <= state.proxyMaxSize)} of {Objects.Length} taken as boxes"),
                lit: UiDiagram.IsHot(ProxyKey));
            d.Knob(ProxyKey, new Vector2(right, line), false, -metre, ref state.proxyMaxSize, ProxyRange);
        }

        // ── 2 Place the probes ──

        const float RoomMetre = 22f, RoomCell = .5f;
        static readonly Vector2 RoomAt = new Vector2(32f, 28f), RoomSize = new Vector2(14f, 7f);
        static readonly Rect Sofa = new Rect(.8f, 3f, 1.6f, 2.6f), SunPool = new Rect(3.6f, 0f, 2.4f, 2f);
        static readonly Vector2[] RoomCorners = { new Vector2(.35f, 6.65f), new Vector2(.35f, .35f), new Vector2(13.65f, .35f), new Vector2(13.65f, 6.65f) };
        static readonly Vector2[] SofaProbes = { new Vector2(2.7f, 2.7f), new Vector2(2.7f, 5.9f) };
        static readonly Vector2[] LightProbesOfRoom = { new Vector2(13.75f, 2.7f), new Vector2(13.75f, 4.3f), new Vector2(3.4f, 2.2f), new Vector2(6.2f, 2.2f) };
        static readonly Vector2 UnityLamp = new Vector2(10f, 1.8f), BakeryLamp = new Vector2(10f, 4.9f);

        // A fill probe this near a lamp's goes: the two say the same.
        const float LampClear = .5f;

        // The fill of the picture's room, made again when its spacing or a lamp changes.
        (float spacing, bool unity, bool bakery) roomFillOf = (-1f, false, false);
        List<Vector2> roomFill;

        static Vector2 InRoom(Vector2 metres) => RoomAt + metres * RoomMetre;
        static Rect InRoom(Rect metres) => new Rect(InRoom(metres.position), metres.size * RoomMetre);

        void PlacePicture(UiDiagram d)
        {
            var fillOf = (state.fillSpacing, state.lightSources, state.bakeryLights);
            if (roomFill == null || !roomFillOf.Equals(fillOf))
            {
                roomFillOf = fillOf;
                roomFill = ProbePicture.Fill(RoomSize, RoomCell, state.fillSpacing, RoomCorners.Concat(SofaProbes).Concat(LightProbesOfRoom), Sofa, SunPool);
                roomFill.RemoveAll(at => state.lightSources && Vector2.Distance(at, UnityLamp) < LampClear
                    || state.bakeryLights && Vector2.Distance(at, BakeryLamp) < LampClear);
            }
            var room = InRoom(new Rect(Vector2.zero, RoomSize));
            d.Box(room, UiTheme.DiagramFloor);
            d.Box(InRoom(SunPool), SunColour);
            d.Box(InRoom(Sofa), UiTheme.DiagramObject);
            d.Text(InRoom(Sofa.center), "sofa", TextAnchor.MiddleCenter);
            d.Frame(new Rect(room.x - 3f, room.y - 3f, room.width + 6f, room.height + 6f), UiTheme.DiagramWall, 3f);
            d.Box(new Rect(InRoom(SunPool).x, room.y - 3f, SunPool.width * RoomMetre, 3f), UiTheme.DiagramMeasure);
            d.Text(new Vector2(InRoom(SunPool).center.x, room.y - 13f), "window", TextAnchor.MiddleCenter);
            d.Box(new Rect(room.xMax, InRoom(LightProbesOfRoom[0]).y, 3f, 1.6f * RoomMetre), UiTheme.DiagramBack);
            DrawPool(d, UnityLamp, state.lightSources);
            DrawPool(d, BakeryLamp, state.bakeryLights);

            // A dense fill has small dots, so they stay apart.
            float dot = Mathf.Clamp(state.fillSpacing * RoomMetre * .3f, 1.5f, Dot);
            foreach (var at in roomFill) DrawProbe(d, InRoom(at), ProbeClass.Fill, dot);
            foreach (var at in RoomCorners) DrawProbe(d, InRoom(at), ProbeClass.Corner);
            foreach (var at in SofaProbes) DrawProbe(d, InRoom(at), ProbeClass.Props);
            foreach (var at in LightProbesOfRoom) DrawProbe(d, InRoom(at), ProbeClass.Light);

            // Over the fill: the words and the lamps' own probes.
            d.Text(new Vector2(room.xMax - 10f, room.center.y), "door", TextAnchor.MiddleRight, plate: true);
            DrawLamp(d, LampsKey, UnityLamp, "Unity", -1f, ref state.lightSources);
            DrawLamp(d, BakeryKey, BakeryLamp, "Bakery", 1f, ref state.bakeryLights);

            // Under the room, from the corner's probe as far as it holds the room's middle.
            Vector2 from = new Vector2(InRoom(RoomCorners[0]).x, room.yMax + 16f), to = from + new Vector2(state.fillSpacing * RoomMetre, 0f);
            d.Measure(FillKey, from, to);
            d.Text(new Vector2(room.xMax, room.yMax + 16f), state.fillSpacing > 0f ? Invariant($"{state.fillSpacing:0.##} m: {MeshValidation.Plural(roomFill.Count, "fill probe", "fill probes")}") : "0: no fill",
                TextAnchor.MiddleRight, UiDiagram.IsHot(FillKey));
            d.Knob(FillKey, to, true, RoomMetre, ref state.fillSpacing, FillRange);
        }

        const float LampPool = 20f;

        static void DrawPool(UiDiagram d, Vector2 at, bool on)
        {
            Vector2 centre = InRoom(at);
            if (on) d.Disc(centre, LampPool, SunColour);
            d.Ring(centre, LampPool, on ? ProbePalette.Air(ProbeAirLight.Sun) : UiTheme.DiagramObject);
        }

        // The name stands off the circle on the side the default fill leaves clear: 1 under it, -1 over it.
        static void DrawLamp(UiDiagram d, string key, Vector2 at, string name, float side, ref bool on)
        {
            Vector2 centre = InRoom(at);
            d.Text(centre + new Vector2(0f, side * (LampPool + 8f)), name, TextAnchor.MiddleCenter, plate: true);
            if (on) DrawProbe(d, centre, ProbeClass.Light);
            d.Switch(key, new Rect(centre.x - LampPool, centre.y - LampPool, LampPool * 2f, LampPool * 2f), ref on);
        }

        // ── 3 Take out the extra ──

        // Probes along a wall by their distance from the corner's, and probes by how far the others' light is from theirs.
        static readonly float[] Along = { .25f, .6f, 1f, 1.4f }, Errors = { .06f, -.14f, .27f, -.42f };

        void ThinPicture(UiDiagram d)
        {
            const float metre = 90f, unit = 130f, middle = 100f, handle = 334f;
            var corner = new Vector2(24f, middle);
            d.Text(new Vector2(93f, 16f), "Too close", TextAnchor.MiddleCenter);
            float reach = state.minSpacing * metre;
            d.Box(new Rect(corner.x, middle - 26f, reach, 52f), UiTheme.DiagramWash);
            foreach (float far in Along)
            {
                var at = corner + new Vector2(far * metre, 0f);
                if (far < state.minSpacing) Removed(d, at);
                else DrawProbe(d, at, ProbeClass.Props);
            }
            DrawProbe(d, corner, ProbeClass.Corner);
            float under = middle + 26f;
            d.Measure(SpacingKey, new Vector2(corner.x, under), new Vector2(corner.x + reach, under));
            d.Text(new Vector2(93f, 190f), Invariant($"{state.minSpacing:0.##} m: {Along.Count(far => far < state.minSpacing)} of {Along.Length} go"), TextAnchor.MiddleCenter, UiDiagram.IsHot(SpacingKey));
            d.Knob(SpacingKey, new Vector2(corner.x + reach, under), true, metre, ref state.minSpacing, SpacingRange);

            d.Box(new Rect(186f, 12f, 1f, 188f), UiTheme.DiagramFaint);

            d.Text(new Vector2(279f, 16f), "The others already tell it", TextAnchor.MiddleCenter);
            float band = state.redundancyError * unit;
            d.Box(new Rect(204f, middle - band, 150f, band * 2f), UiTheme.DiagramWash);
            d.Box(new Rect(204f, middle, 150f, 1f), ProbePalette.Links);
            for (int i = 0; i < Errors.Length; i++)
            {
                var at = new Vector2(229f + i * 28f, middle - Errors[i] * unit);
                d.Box(Rect.MinMaxRect(at.x, Mathf.Min(at.y, middle), at.x + 1f, Mathf.Max(at.y, middle)), UiTheme.DiagramFaint);
                if (Mathf.Abs(Errors[i]) <= state.redundancyError) Removed(d, at);
                else DrawProbe(d, at, ProbeClass.Fill);
            }
            DrawProbe(d, new Vector2(204f, middle), ProbeClass.Corner);
            DrawProbe(d, new Vector2(354f, middle), ProbeClass.Corner);
            d.Measure(ToleranceKey, new Vector2(204f, middle - band), new Vector2(handle, middle - band));
            d.Text(new Vector2(279f, 190f), Invariant($"{state.redundancyError:0.##}: {Errors.Count(error => Mathf.Abs(error) <= state.redundancyError)} of {Errors.Length} go"),
                TextAnchor.MiddleCenter, UiDiagram.IsHot(ToleranceKey));
            d.Knob(ToleranceKey, new Vector2(handle, middle - band), false, -unit, ref state.redundancyError, ToleranceRange);
        }

        // ── The open ground ──

        const float GroundMetre = 9f, GroundOffset = .75f;
        static readonly Vector2 GroundSize = new Vector2(41f, 21f);
        static readonly Rect House = new Rect(5f, 4f, 8f, 6f), Shadow = new Rect(13f, 4f, 7f, 6f), Canopy = new Rect(28f, 3f, 8f, 5f);
        static readonly Vector2[] GroundRim = { new Vector2(1f, 20f), new Vector2(1f, 1f), new Vector2(40f, 1f), new Vector2(40f, 20f) };
        static readonly Vector2[] HouseCorners = { new Vector2(4.2f, 3.2f), new Vector2(4.2f, 10.8f) };

        // The picture's probes at the density they were made for.
        int groundOf = -1;
        List<Vector2> groundEdges, groundFill;

        void MakeGround(int density)
        {
            groundOf = density;
            var spaced = new ProbeStructurePlacementSettings().Spaced(ProbeDensity.Presets[density].Scale);
            groundEdges = ProbePicture.Around(Shadow, GroundOffset, spaced.EdgeSpacing).Concat(ProbePicture.Around(Canopy, GroundOffset, spaced.EdgeSpacing))
                .Where(at => !House.Contains(at)).ToList();
            groundFill = ProbePicture.Fill(GroundSize, 1f, spaced.FillSpacing, GroundRim.Concat(HouseCorners).Concat(groundEdges), House);
        }

        void GroundPicture(UiDiagram d)
        {
            int density = DensityIndex();
            if (groundOf != density) MakeGround(density);
            Rect On(Rect metres) => new Rect(metres.position * GroundMetre, metres.size * GroundMetre);
            d.Box(new Rect(0f, 0f, UiTheme.DiagramWidth, UiTheme.DiagramHeight), SunColour);
            d.Box(On(Shadow), Dim(ProbePalette.Air(ProbeAirLight.Shadow), .3f));
            d.Box(On(Canopy), Dim(ProbePalette.Air(ProbeAirLight.Covered), .3f));
            d.Box(On(House), UiTheme.DiagramObject);
            d.Frame(On(House), UiTheme.DiagramWall, 2f);
            d.Text(House.center * GroundMetre, "house", TextAnchor.MiddleCenter);
            d.Text(Shadow.center * GroundMetre, "shade", TextAnchor.MiddleCenter);
            d.Text(Canopy.center * GroundMetre, "canopy", TextAnchor.MiddleCenter);
            foreach (var at in groundFill.Concat(GroundRim)) DrawProbe(d, at * GroundMetre, ProbeClass.Fill);
            foreach (var at in groundEdges) DrawProbe(d, at * GroundMetre, ProbeClass.Light, Dot - 1f);
            foreach (var at in HouseCorners) DrawProbe(d, at * GroundMetre, ProbeClass.Corner);

            float perScale = new ProbeStructurePlacementSettings().FillSpacing * GroundMetre, scale = ProbeDensity.Presets[density].Scale;
            // Under the ground, clear of its probes.
            Vector2 from = new Vector2(GroundRim[0].x * GroundMetre, GroundSize.y * GroundMetre + 11f), to = from + new Vector2(scale * perScale, 0f);
            d.Measure(DensityKey, from, to);
            d.Text(to + new Vector2(14f, 0f), Invariant($"{DensityLabels[density].text}: {perScale * scale / GroundMetre:0.#} m"), lit: UiDiagram.IsHot(DensityKey));
            if (!d.Knob(DensityKey, to, true, perScale, ref scale, DensityRange)) return;
            int picked = ProbeDensity.Nearest(scale);
            if (picked != density) PickDensity(picked);
        }
    }
}
