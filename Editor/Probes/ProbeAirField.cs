// ProbeAirField.cs — the level's free air in cells with the light each stands in, read in layers over the floors and joined
// into volumes of one light. What the placement's structure is read from (Documentation~/LIGHT_PROBES_PLACEMENT_AUDIT.md,
// 4.7): a layer is a slice of the air at one height over the ground, a volume is a body of air in the sun, in the sun's
// shadow, under cover or in a room, with a size and a box. Pure data: built on a worker from the open space's surface and
// the scene's geometry.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    // The light a cell of air stands in. The sun wins under a roof it reaches (the pool of light under an arch).
    internal enum ProbeAirLight : byte
    {
        Sun,
        Shadow,
        Covered,
        Room,
    }

    internal sealed class ProbeAirSettings
    {
        // Metres between two layers, and of the first over the floor.
        public float LayerStep = .5f;
        public float FirstLayer = .25f;
        // The air is read up to this far over a floor: where probes stand and a little over them.
        public float Height = 4f;
        // How far a ray looks for what hides the sky.
        public float SkyReach = 30f;
        // A volume under this many cubic metres is a speck: counted, never a volume of its own in the numbers.
        public float MinVolume = 2f;
    }

    internal struct ProbeAirCell
    {
        // The place of the open space's surface the cell stands over, and its layer over that floor.
        public int span;
        public byte layer;
        public ProbeAirLight light;
        // The share of the sky seen, 0..255.
        public byte sky;
        public int volume;
    }

    internal struct ProbeAirVolume
    {
        public ProbeAirLight light;
        public int cells;
        public Vector3 min, max;
    }

    internal sealed class ProbeAirField
    {
        public ProbeAirSettings Settings { get; private set; }
        public float ColumnSize { get; private set; }
        public ProbeAirCell[] Cells { get; private set; }
        public Vector3[] Centers { get; private set; }
        // The cells of a place: Cells[First[span] .. First[span + 1]), the lowest first.
        public int[] First { get; private set; }
        // The cells of a layer, for a slice.
        public List<int>[] Layers { get; private set; }
        public List<ProbeAirVolume> Volumes { get; } = new List<ProbeAirVolume>();
        public List<string> Notes { get; } = new List<string>();

        public float CellVolume => ColumnSize * ColumnSize * Settings.LayerStep;

        public float Cubic(ProbeAirVolume volume) => volume.cells * CellVolume;

        // The sky's directions looked at: straight up and four aslant.
        private static readonly Vector3[] Sky =
        {
            Vector3.up, new Vector3(1f, 1f, 0f).normalized, new Vector3(-1f, 1f, 0f).normalized, new Vector3(0f, 1f, 1f).normalized, new Vector3(0f, 1f, -1f).normalized,
        };

        // geometry: what the light is stopped by (null: the surface's own marks are taken); casts: what throws the sun's shadow.
        public static ProbeAirField Build(ProbeOutdoorSurface surface, ProbeGeometryIndex geometry, ProbeSourceFilter casts, ProbeOutdoorSettings settings,
            ProbeAirSettings air, CancellationToken cancel)
        {
            air = air ?? new ProbeAirSettings();
            var field = new ProbeAirField { Settings = air, ColumnSize = surface.ColumnSize };
            var columnOf = surface.ColumnOfSpans();
            var cells = new List<ProbeAirCell>();
            var centers = new List<Vector3>();
            var first = new int[surface.Spans.Length + 1];
            bool sunny = settings.SunDirection.sqrMagnitude >= 1e-6f;
            var reading = new Reading { geometry = geometry, casts = casts, settings = settings, air = air, sunny = sunny, toSun = sunny ? settings.SunDirection.normalized : Vector3.up };
            int layers = 0;
            for (int span = 0; span < surface.Spans.Length; span++)
            {
                if ((span & 0x3FF) == 0)
                    cancel.ThrowIfCancellationRequested();
                first[span] = cells.Count;
                var place = surface.Spans[span];
                if (!place.reachable)
                    continue;
                var at = surface.ColumnCenter(columnOf[span]);
                float top = Mathf.Min(place.ceiling - .1f, place.floor + air.Height);
                for (int layer = 0; layer < 255; layer++)
                {
                    at.y = place.floor + air.FirstLayer + layer * air.LayerStep;
                    if (at.y > top)
                        break;
                    // The air ends where something stands between this layer and the one under it.
                    if (layer > 0 && geometry != null && geometry.Ray(new Vector3(at.x, at.y - air.LayerStep, at.z), Vector3.up, air.LayerStep, out _))
                        break;
                    var cell = new ProbeAirCell { span = span, layer = (byte)layer, volume = -1 };
                    Light(ref cell, place, at, reading);
                    cells.Add(cell);
                    centers.Add(at);
                    layers = Mathf.Max(layers, layer + 1);
                }
            }
            first[surface.Spans.Length] = cells.Count;
            field.Cells = cells.ToArray();
            field.Centers = centers.ToArray();
            field.First = first;
            field.Layers = new List<int>[layers];
            for (int layer = 0; layer < layers; layer++)
                field.Layers[layer] = new List<int>();
            for (int i = 0; i < field.Cells.Length; i++)
                field.Layers[field.Cells[i].layer].Add(i);
            field.Join(surface, columnOf, geometry, settings, cancel);
            field.Note();
            return field;
        }

        // What a cell's light is read with.
        private sealed class Reading
        {
            public ProbeGeometryIndex geometry;
            public ProbeSourceFilter casts;
            public ProbeOutdoorSettings settings;
            public ProbeAirSettings air;
            public bool sunny;
            public Vector3 toSun;
        }

        private static void Light(ref ProbeAirCell cell, ProbeOutdoorSpan place, Vector3 at, Reading reading)
        {
            var geometry = reading.geometry;
            if (geometry == null)
            {
                cell.sky = (byte)(place.covered || place.interior ? 0 : 255);
                cell.light = Marked(place);
                return;
            }
            int open = 0;
            foreach (var direction in Sky)
                if (!geometry.Ray(at, direction, reading.air.SkyReach, out _))
                    open++;
            cell.sky = (byte)(open * 255 / Sky.Length);
            if (place.interior)
                cell.light = ProbeAirLight.Room;
            else if (reading.sunny && !geometry.Ray(at, reading.toSun, reading.settings.SunReach, out _, reading.casts))
                cell.light = ProbeAirLight.Sun;
            else if (geometry.Ray(at, Vector3.up, reading.settings.CoverHeight, out _))
                cell.light = ProbeAirLight.Covered;
            else
                cell.light = reading.sunny ? ProbeAirLight.Shadow : ProbeAirLight.Sun;
        }

        // With no geometry to ask: the light as the surface marked the place.
        private static ProbeAirLight Marked(ProbeOutdoorSpan place)
        {
            if (place.interior)
                return ProbeAirLight.Room;
            if (place.covered)
                return ProbeAirLight.Covered;
            return place.shaded ? ProbeAirLight.Shadow : ProbeAirLight.Sun;
        }

        // The cell of a place nearest a height, no further than half a layer; -1: none.
        public int CellAt(ProbeOutdoorSurface surface, int span, float height)
        {
            int count = First[span + 1] - First[span];
            if (count == 0)
                return -1;
            float from = surface.Spans[span].floor + Settings.FirstLayer;
            int layer = Mathf.RoundToInt((height - from) / Settings.LayerStep);
            if (layer < 0 || layer >= count || Mathf.Abs(from + layer * Settings.LayerStep - height) > Settings.LayerStep * .5f + 1e-3f)
                return -1;
            return First[span] + layer;
        }

        // Cells of one light join into a volume: over and under one another, and across to the next column where the same
        // light stands at that height with nothing between.
        private void Join(ProbeOutdoorSurface surface, int[] columnOf, ProbeGeometryIndex geometry, ProbeOutdoorSettings settings, CancellationToken cancel)
        {
            var sets = new DisjointSet(Cells.Length);
            for (int i = 0; i < Cells.Length; i++)
            {
                if ((i & 0xFFF) == 0)
                    cancel.ThrowIfCancellationRequested();
                int span = Cells[i].span;
                if (i + 1 < First[span + 1] && Cells[i + 1].light == Cells[i].light)
                    sets.Union(i, i + 1);
                int column = columnOf[span], x = column % surface.SizeX, z = column / surface.SizeX;
                if (x < surface.SizeX - 1)
                    Across(surface, geometry, settings, sets, i, column + 1);
                if (z < surface.SizeZ - 1)
                    Across(surface, geometry, settings, sets, i, column + surface.SizeX);
            }
            var index = new Dictionary<int, int>();
            for (int i = 0; i < Cells.Length; i++)
            {
                int root = sets.Find(i);
                if (!index.TryGetValue(root, out int volume))
                {
                    volume = Volumes.Count;
                    index.Add(root, volume);
                    Volumes.Add(new ProbeAirVolume { light = Cells[i].light, min = Centers[i], max = Centers[i] });
                }
                var body = Volumes[volume];
                body.cells++;
                body.min = Vector3.Min(body.min, Centers[i]);
                body.max = Vector3.Max(body.max, Centers[i]);
                Volumes[volume] = body;
                Cells[i].volume = volume;
            }
        }

        private void Across(ProbeOutdoorSurface surface, ProbeGeometryIndex geometry, ProbeOutdoorSettings settings, DisjointSet sets, int cell, int column)
        {
            var from = Centers[cell];
            for (int span = surface.Start[column]; span < surface.Start[column + 1]; span++)
            {
                if (Mathf.Abs(surface.Spans[span].floor - surface.Spans[Cells[cell].span].floor) > settings.LevelGap)
                    continue;
                int other = CellAt(surface, span, from.y);
                if (other < 0 || Cells[other].light != Cells[cell].light)
                    continue;
                var to = Centers[other] - from;
                float distance = to.magnitude;
                if (geometry == null || distance < 1e-4f || !geometry.Ray(from, to / distance, distance, out _))
                    sets.Union(cell, other);
            }
        }

        private void Note()
        {
            if (Cells.Length == 0)
            {
                Notes.Add("The air in layers: no place to read it over.");
                return;
            }
            Notes.Add($"The air in layers: {Cells.Length:N0} cells of {ColumnSize:0.##}×{Settings.LayerStep:0.##}×{ColumnSize:0.##} m in {Layers.Length} layers "
                + $"up to {Settings.Height:0.#} m over the floors, {Cells.Length * CellVolume:N0} m³.");
            foreach (ProbeAirLight light in Enum.GetValues(typeof(ProbeAirLight)))
            {
                var bodies = Volumes.Where(volume => volume.light == light).ToList();
                if (bodies.Count == 0)
                    continue;
                var large = bodies.Where(volume => Cubic(volume) >= Settings.MinVolume).ToList();
                float largest = bodies.Max(volume => Cubic(volume));
                Notes.Add($"  {Words(light)}: {bodies.Sum(volume => Cubic(volume)):N0} m³ in {large.Count} volumes (the largest {largest:N0} m³), "
                    + $"specks under {Settings.MinVolume:0.#} m³: {bodies.Count - large.Count}.");
            }
        }

        public static string Words(ProbeAirLight light)
        {
            switch (light)
            {
                case ProbeAirLight.Sun: return "In the sun";
                case ProbeAirLight.Shadow: return "In the sun's shadow";
                case ProbeAirLight.Covered: return "Under cover";
                default: return "In a room";
            }
        }
    }
}
