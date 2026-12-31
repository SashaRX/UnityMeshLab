// ProbeAirField.cs — the open ground's free air in cells, each with the light it stands in, read in layers over the floors and
// joined into volumes of one light: what the structure placement reads its sites from (ProbeStructurePlacement,
// Documentation~/Dev/Probes/PLACEMENT_AUDIT.md 4.7). A layer is a slice of the air at one height over the ground (the layers
// follow the floors), a volume a body of air in the sun, in the sun's shadow, under cover or in a room, with a size.
// The cells stand on every Stride-th column of the surface each way. Pure data: built on a worker.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace SashaRX.MeshLab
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
        // The cells' side, metres; rounded to a whole number of the surface's columns.
        public float CellSize = 1f;
        // Metres between two layers; the first stands at the low probes' height (ProbeOutdoorSettings.LowHeight).
        public float LayerStep = .5f;
        // The air is read up to this far over a floor.
        public float Height = 3f;
        // A volume under this many cubic metres is a speck: counted apart in the notes, no site of its own.
        public float MinVolume = 4f;
    }

    internal struct ProbeAirCell
    {
        // The place of the open space's surface the cell stands over, and its layer over that floor.
        public int span;
        public byte layer;
        public ProbeAirLight light;
        public int volume;
    }

    internal struct ProbeAirVolume
    {
        public ProbeAirLight light;
        public int cells;
    }

    internal sealed class ProbeAirField
    {
        public ProbeAirSettings Settings { get; private set; }
        public ProbeOutdoorSurface Surface { get; private set; }
        public int Stride { get; private set; }
        public float CellSize => Surface.ColumnSize * Stride;
        public float FirstLayer { get; private set; }
        public ProbeAirCell[] Cells { get; private set; }
        public Vector3[] Centers { get; private set; }
        // The cells of a place: Cells[First[span] .. First[span + 1]), the lowest first; none where the place is not read.
        public int[] First { get; private set; }
        // The cells of each layer.
        public List<int>[] Layers { get; private set; }
        public List<ProbeAirVolume> Volumes { get; } = new List<ProbeAirVolume>();
        public List<string> Notes { get; } = new List<string>();
        // What throws the sun's shadow (null: everything), as the cells' light was read with it.
        public ProbeSourceFilter Casts { get; private set; }
        // Columns of the surface the field's cells stand on, per column of the surface (-1: none).
        private int[] _columnOf;
        // Per cell: bit 0, the next cell along x of the same light stands behind something; bit 1, along z (Join's rays).
        private byte[] _walls;

        public float CellVolume => CellSize * CellSize * Settings.LayerStep;

        public float Cubic(ProbeAirVolume volume) => volume.cells * CellVolume;

        public float LayerHeight(int layer) => FirstLayer + layer * Settings.LayerStep;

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

        // geometry: what stops the light (null: the light as the surface marked each place); casts: what throws the sun's shadow.
        public static ProbeAirField Build(ProbeOutdoorSurface surface, ProbeGeometryIndex geometry, ProbeSourceFilter casts, ProbeOutdoorSettings settings,
            ProbeAirSettings air, CancellationToken cancel)
        {
            air = air ?? new ProbeAirSettings();
            int stride = Mathf.Max(1, Mathf.RoundToInt(air.CellSize / surface.ColumnSize));
            var field = new ProbeAirField { Settings = air, Surface = surface, Stride = stride, FirstLayer = settings.LowHeight, Casts = casts };
            var columnOf = surface.ColumnOfSpans();
            field._columnOf = columnOf;
            bool sunny = settings.SunDirection.sqrMagnitude >= 1e-6f;
            var reading = new Reading { geometry = geometry, casts = casts, settings = settings, air = air, sunny = sunny, toSun = sunny ? settings.SunDirection.normalized : Vector3.up };
            // The places read, in the surface's order.
            var places = new List<int>();
            // The air a cell of the grid holds already, floor to ceiling: its own column's first (spans go column by column,
            // the cell's own column first in its row), then a place whose air no place of the cell read before shares, so a
            // walkway narrower than a cell and the ground under a thin platform keep their air (Codex P2s on PR 969).
            var taken = new Dictionary<int, List<(float floor, float ceiling)>>();
            for (int span = 0; span < surface.Spans.Length; span++)
            {
                if ((span & 0x3FF) == 0)
                    cancel.ThrowIfCancellationRequested();
                var place = surface.Spans[span];
                // A place whose first layer does not fit under its ceiling holds no air: it takes no floor of its cell.
                if (place.reachable && place.floor + field.LayerHeight(0) <= place.ceiling - .1f
                    && Represents(surface, stride, columnOf[span], place, settings.LevelGap, taken))
                    places.Add(span);
            }
            int layers = field.ReadPlaces(places, reading, cancel);
            field.Layers = new List<int>[layers];
            for (int layer = 0; layer < layers; layer++)
                field.Layers[layer] = new List<int>();
            for (int i = 0; i < field.Cells.Length; i++)
                field.Layers[field.Cells[i].layer].Add(i);
            field.Join(geometry, settings, cancel);
            field.Note();
            return field;
        }

        // The cells over each of the places, read on every core (a place's light hangs on no other's) and joined in the places'
        // order; the number of layers of the tallest.
        private int ReadPlaces(List<int> places, Reading reading, CancellationToken cancel)
        {
            var read = new (List<ProbeAirCell> cells, List<Vector3> centers)[places.Count];
            reading.geometry?.Ready(reading.casts);
            Parallel.For(0, places.Count, new ParallelOptions { CancellationToken = cancel }, i =>
            {
                var column = (cells: new List<ProbeAirCell>(), centers: new List<Vector3>());
                ReadColumn(Surface.Spans[places[i]], Surface.ColumnCenter(_columnOf[places[i]]), places[i], reading, column.cells, column.centers);
                read[i] = column;
            });
            First = new int[Surface.Spans.Length + 1];
            int layers = 0;
            for (int i = 0; i < places.Count; i++)
            {
                First[places[i] + 1] = read[i].cells.Count;
                layers = Mathf.Max(layers, read[i].cells.Count);
            }
            for (int span = 0; span < Surface.Spans.Length; span++)
                First[span + 1] += First[span];
            Cells = read.SelectMany(column => column.cells).ToArray();
            Centers = read.SelectMany(column => column.centers).ToArray();
            return layers;
        }

        // A place's cells, layer over layer from its floor up to Height or under its ceiling, until something stands between
        // a layer and the one under it.
        private void ReadColumn(ProbeOutdoorSpan place, Vector3 at, int span, Reading reading, List<ProbeAirCell> cells, List<Vector3> centers)
        {
            var air = reading.air;
            float top = Mathf.Min(place.ceiling - .1f, place.floor + air.Height);
            for (int layer = 0; layer < 64; layer++)
            {
                at.y = place.floor + LayerHeight(layer);
                if (at.y > top)
                    break;
                if (layer > 0 && reading.geometry != null && reading.geometry.Ray(new Vector3(at.x, at.y - air.LayerStep, at.z), Vector3.up, air.LayerStep, out _))
                    break;
                cells.Add(new ProbeAirCell { span = span, layer = (byte)layer, light = LightAt(place, at, reading), volume = -1 });
                centers.Add(at);
            }
        }

        // Whether a place reads air for its cell of the grid: no place of the cell read yet shares its air, floor to ceiling,
        // from a floor within the level gap. Two floors with a slab between are two airs however close; a step from one
        // column to the next is one; a floor far over another under the open sky is its own.
        private static bool Represents(ProbeOutdoorSurface surface, int stride, int column, ProbeOutdoorSpan place, float levelGap,
            Dictionary<int, List<(float floor, float ceiling)>> taken)
        {
            int x = column % surface.SizeX / stride, z = column / surface.SizeX / stride;
            int key = x + z * (surface.SizeX / stride + 1);
            if (!taken.TryGetValue(key, out var airs))
            {
                airs = new List<(float floor, float ceiling)>();
                taken.Add(key, airs);
            }
            if (airs.Exists(other => other.floor < place.ceiling && place.floor < other.ceiling && Mathf.Abs(other.floor - place.floor) < levelGap))
                return false;
            airs.Add((place.floor, place.ceiling));
            return true;
        }

        private static ProbeAirLight LightAt(ProbeOutdoorSpan place, Vector3 at, Reading reading)
        {
            if (place.interior)
                return ProbeAirLight.Room;
            var geometry = reading.geometry;
            if (geometry == null && place.covered)
                return ProbeAirLight.Covered;
            if (geometry == null)
                return place.shaded ? ProbeAirLight.Shadow : ProbeAirLight.Sun;
            if (reading.sunny && !geometry.Ray(at, reading.toSun, reading.settings.SunReach, out _, reading.casts))
                return ProbeAirLight.Sun;
            if (geometry.Ray(at, Vector3.up, reading.settings.CoverHeight, out _))
                return ProbeAirLight.Covered;
            return reading.sunny ? ProbeAirLight.Shadow : ProbeAirLight.Sun;
        }

        // The cell of a place at a layer; -1: none.
        public int CellOf(int span, int layer)
        {
            if (span < 0 || layer < 0)
                return -1;
            int cell = First[span] + layer;
            return cell < First[span + 1] ? cell : -1;
        }

        // The cell of a place nearest a height, no further than half a layer; -1: none.
        public int CellAt(int span, float height)
        {
            if (span < 0 || First[span + 1] == First[span])
                return -1;
            float from = Surface.Spans[span].floor + FirstLayer;
            int layer = Mathf.RoundToInt((height - from) / Settings.LayerStep);
            if (Mathf.Abs(from + layer * Settings.LayerStep - height) > Settings.LayerStep * .5f + 1e-3f)
                return -1;
            return CellOf(span, layer);
        }

        // The cell next to a cell in its layer, the grid cell (dx, dz) away, on a floor within the level gap; -1: none. The
        // grid cell is read through every surface column it holds: its air may stand on any of them (Represents).
        public int Neighbour(int cell, int dx, int dz, float levelGap)
        {
            int span = Cells[cell].span;
            var grid = GridOf(cell) + new Vector2Int(dx, dz);
            int x0 = grid.x * Stride, z0 = grid.y * Stride;
            if (grid.x < 0 || grid.y < 0 || x0 >= Surface.SizeX || z0 >= Surface.SizeZ)
                return -1;
            float floor = Surface.Spans[span].floor;
            int best = -1;
            float nearest = levelGap;
            for (int z = z0; z < Mathf.Min(z0 + Stride, Surface.SizeZ); z++)
                for (int x = x0; x < Mathf.Min(x0 + Stride, Surface.SizeX); x++)
                {
                    int next = x + z * Surface.SizeX;
                    for (int other = Surface.Start[next]; other < Surface.Start[next + 1]; other++)
                    {
                        float rise = Mathf.Abs(Surface.Spans[other].floor - floor);
                        // Only a floor that has the cell's layer: a nearer one under a low ceiling does not hide it.
                        if (rise > nearest || CellOf(other, Cells[cell].layer) < 0)
                            continue;
                        nearest = rise;
                        best = other;
                    }
                }
            return best < 0 ? -1 : CellOf(best, Cells[cell].layer);
        }

        // The field's grid cell (x, z) of a cell: the surface's column over the stride.
        public Vector2Int GridOf(int cell)
        {
            int column = _columnOf[Cells[cell].span];
            return new Vector2Int(column % Surface.SizeX / Stride, column / Surface.SizeX / Stride);
        }

        // The world's x, z of a grid point (a corner between cells when given halves).
        public Vector2 WorldOf(Vector2 grid)
        {
            var origin = Surface.ColumnCenter(0);
            return new Vector2(origin.x + grid.x * CellSize, origin.z + grid.y * CellSize);
        }

        // The grid point (in cells, a cell's corners whole) a world position stands at: WorldOf turned back.
        public Vector2 GridPoint(Vector3 world)
        {
            var origin = Surface.ColumnCenter(0);
            return new Vector2((world.x - origin.x) / CellSize, (world.z - origin.z) / CellSize);
        }

        // Cells of one light join into a volume: over and under one another, and to the next cell of their layer where the
        // same light stands with nothing between.
        private void Join(ProbeGeometryIndex geometry, ProbeOutdoorSettings settings, CancellationToken cancel)
        {
            // The rays between the cells on every core, each cell writing its own; the cells are joined after them, one by one.
            var walls = new byte[Cells.Length];
            var next = new (int alongX, int alongZ)[Cells.Length];
            geometry?.Ready();
            Parallel.For(0, Cells.Length, new ParallelOptions { CancellationToken = cancel }, i =>
            {
                bool wallX = Across(geometry, i, Neighbour(i, 1, 0, settings.LevelGap), out int alongX);
                bool wallZ = Across(geometry, i, Neighbour(i, 0, 1, settings.LevelGap), out int alongZ);
                walls[i] = (byte)((wallX ? 1 : 0) | (wallZ ? 2 : 0));
                next[i] = (alongX, alongZ);
            });
            _walls = walls;
            var sets = new DisjointSet(Cells.Length);
            for (int i = 0; i < Cells.Length; i++)
            {
                if ((i & 0xFFF) == 0)
                    cancel.ThrowIfCancellationRequested();
                if (i + 1 < First[Cells[i].span + 1] && Cells[i + 1].light == Cells[i].light)
                    sets.Union(i, i + 1);
                if (next[i].alongX >= 0)
                    sets.Union(i, next[i].alongX);
                if (next[i].alongZ >= 0)
                    sets.Union(i, next[i].alongZ);
            }
            var index = new Dictionary<int, int>();
            for (int i = 0; i < Cells.Length; i++)
            {
                int root = sets.Find(i);
                if (!index.TryGetValue(root, out int volume))
                {
                    volume = Volumes.Count;
                    index.Add(root, volume);
                    Volumes.Add(new ProbeAirVolume { light = Cells[i].light });
                }
                var body = Volumes[volume];
                body.cells++;
                Volumes[volume] = body;
                Cells[i].volume = volume;
            }
        }

        // Whether two neighbouring cells see each other: nothing stands between their centres.
        public bool Open(ProbeGeometryIndex geometry, int cell, int other)
        {
            var from = Centers[cell];
            var to = Centers[other] - from;
            float distance = to.magnitude;
            return geometry == null || distance < 1e-4f || !geometry.Ray(from, to / distance, distance, out _);
        }

        // Whether the next cell (-1: none) is of this one's light and stands behind something; joined: that cell where nothing
        // stands between, else -1.
        private bool Across(ProbeGeometryIndex geometry, int cell, int other, out int joined)
        {
            joined = -1;
            if (other < 0 || Cells[other].light != Cells[cell].light)
                return false;
            if (!Open(geometry, cell, other))
                return true;
            joined = other;
            return false;
        }

        // Whether something stands between two cells next to one another in the grid, as Join found it (a wall between two
        // cells of one light that the volume joins round its end): the outline keeps the wall.
        public bool Walled(int cell, int other)
        {
            if (_walls == null || cell < 0 || other < 0)
                return false;
            var a = GridOf(cell);
            var b = GridOf(other);
            if (b == a + new Vector2Int(1, 0)) return (_walls[cell] & 1) != 0;
            if (b == a + new Vector2Int(0, 1)) return (_walls[cell] & 2) != 0;
            if (a == b + new Vector2Int(1, 0)) return (_walls[other] & 1) != 0;
            if (a == b + new Vector2Int(0, 1)) return (_walls[other] & 2) != 0;
            return false;
        }

        private void Note()
        {
            if (Cells.Length == 0)
            {
                Notes.Add("The air in layers: no place to read it over.");
                return;
            }
            Notes.Add($"The air in layers: {Cells.Length:N0} cells of {CellSize:0.##}×{Settings.LayerStep:0.##}×{CellSize:0.##} m in {Layers.Length} layers "
                + $"from {FirstLayer:0.##} m over the floors, {Cells.Length * CellVolume:N0} m³.");
            foreach (ProbeAirLight light in Enum.GetValues(typeof(ProbeAirLight)))
            {
                var bodies = Volumes.Where(volume => volume.light == light).ToList();
                if (bodies.Count == 0)
                    continue;
                int large = bodies.Count(volume => Cubic(volume) >= Settings.MinVolume);
                Notes.Add($"  {Words(light)}: {bodies.Sum(volume => Cubic(volume)):N0} m³ in {large} volumes (the largest {bodies.Max(volume => Cubic(volume)):N0} m³), "
                    + $"specks under {Settings.MinVolume:0.#} m³: {bodies.Count - large}.");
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
