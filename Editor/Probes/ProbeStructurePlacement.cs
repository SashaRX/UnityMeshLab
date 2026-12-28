// ProbeStructurePlacement.cs — the open ground's probes read from the structure of its air (Documentation~/
// LIGHT_PROBES_PLACEMENT_AUDIT.md 4.7): the air in layers with its light (ProbeAirField), each volume of one light outlined in
// the low and the high layer (ProbeOutline), the outlines' vertices as sites weighed by their role and by how much the light
// changes across them, one selection by weight with a sparse fill of the large volumes, and a last pass that keeps each probe
// inside its own light, off the surfaces, and merges the close ones of one light by weight. Pure data: runs on a worker.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEngine;

namespace SashaRX.MeshLab
{
    internal sealed class ProbeStructurePlacementSettings
    {
        // The referee: a player's place of the open ground outside the probes, or taking more than HeavyLeak of its light
        // from behind a wall, gets a probe at its place, none closer than RefereeSpacing to another the referee put.
        public float RefereeSpacing = 4f;
        // Places none of which is heavy, all lit through a wall by one and the same probe: where within RefereeSpacing they
        // take this much of a place's light from it together, one probe is put among them (LeakGroups). 0: none.
        public float GroupLeak = 1f;
        // An object lit by the probes with more than HeavyLeak of its light from behind a wall gets a probe beside it, none
        // where another object's stands this near in its sight (ObjectProbes). 0: none.
        public float ObjectSpacing = 2f;
        // A probe by a wall with the player's air behind it gets its pair on the far side (ProbeWallPairs).
        public bool WallPairs = true;
        // How far the outline may stray from the cells it straightens, metres.
        public float OutlineTolerance = .75f;
        // A vertex turns by at least this many degrees, with faces at least MinFace long on both sides.
        public float MinTurn = 30f;
        public float MinFace = 1.5f;
        // A site stands this far into its own light from the vertex.
        public float Inset = .75f;
        // A corner's site stands this far from each wall found straight out of the corner's faces, whatever the cells'
        // outline makes of the walls (it runs up to a cell off them). 0: the site by the outline alone.
        public float WallOffset;
        // Along an edge of a floor that rises (a flight of stairs between its walls, a ramp), a site wherever the floor
        // stands this much higher or lower than at the last one: the probes follow the floor up, and a place on the
        // flight is held by probes of the flight, not by those of the floors it joins. The same under a cover whose ceiling
        // comes down along an edge (the underside of a flight): a site wherever it stands this much lower or higher. 0: none.
        public float RiseSpacing;
        // The highest step of a floor the player walks, as a loop's sides read it (a tread's rise and a cell of the grid): what
        // stands higher over the floor at both its ends is a thing on the floor, no rise of it (WalkedFloors).
        public float RiseStep;
        // Along an edge of a floor, a site where the ceiling over one ground comes down by this much or more under a slab (a
        // stair landing over the ground, a gallery): the air under the slab has probes at its mouth, by the walls that carry
        // it, and is not held by the probes on the walls' other side. 0: none.
        public float CoverStep;
        // No two probes of one light and layer closer than this for a turn of the light or the walls, an edge, the rim.
        public float TurnSpacing = 1.5f;
        public float EdgeSpacing = 2.5f;
        public float RimSpacing = 8f;
        // A large volume gets a probe wherever it stands further than this from every probe of its own: the blend's support.
        // 0: no support fill.
        public float FillSpacing = 12f;
        // The last pass: a probe looks this far for a place inside its own light, and merges with one of its light this close.
        public float RefineReach = 1.5f;
        public float MergeDistance = 1f;
        // A hole in the air smaller than this (m²) is a post, a trunk, a lamp: no corners of its own.
        public float MinHole = 1.5f;
        // The sun's shadow as a volume (ProbeStructurePlacement.ShadowVolume): from each corner of a shadow on the ground, its
        // top at the edge of what throws it, its foot where it meets that thing, and pairs along its slanted side past the
        // penumbra this far apart. 0: the shadow read on the ground's two layers only.
        public float PenumbraSpacing = 4f;
        // Pairs of that slanted side that stand higher than this over the floor (the navmesh) are further apart: the light
        // in the shadow changes slowly there. The ground's two layers, up to the high probes, keep their own spacing.
        public float ShadowHigh = 3f;
        // How far apart those high pairs stand, along the penumbra and between one shadow's corners. 0, or no more than
        // PenumbraSpacing: the penumbra's own spacing at every height.
        public float ShadowHighSpacing = 8f;

        // These settings with the probes `scale` times as far apart (the open ground's density): at a turn, along an edge and
        // the rim, in the support of the large volumes, along the shadow's slanted side. What reads the air (the outline, the
        // insets) and what keeps two probes from being one (MergeDistance) stay, so no density doubles a corner's probes.
        public ProbeStructurePlacementSettings Spaced(float scale)
        {
            var spaced = (ProbeStructurePlacementSettings)MemberwiseClone();
            spaced.TurnSpacing *= scale;
            spaced.EdgeSpacing *= scale;
            spaced.RimSpacing *= scale;
            spaced.FillSpacing *= scale;
            spaced.PenumbraSpacing *= scale;
            spaced.ShadowHighSpacing *= scale;
            return spaced;
        }
    }

    internal static partial class ProbeStructurePlacement
    {
        internal struct Site
        {
            public Vector3 position;
            public int cell, volume, layer;
            public ProbeRole role;
            public ProbeAirLight light;
            public float weight;
            public string reason;
            // Over the air's layers (the shadow's volume read by rays): no cell of its own to settle in.
            public bool aloft;
            // A penumbra pair above ShadowHigh over the floor: it stands ShadowHighSpacing from the other pairs of its run.
            public bool high;
            // A support at a ceiling drop represents the air under that cover. A nearby corner in the taller air is
            // not interchangeable with it even when the two low probes see each other through the mouth.
            public bool cover;
            public float ceiling;
            // The floor of the site's place (none over the air's layers).
            public float floor;
        }

        internal sealed class Outcome
        {
            public List<ProbeCandidate> Candidates = new List<ProbeCandidate>();
            public List<Site> Sites = new List<Site>();
            public int Fill, Moved, Merged, NoRoom, ShadowVolumes;
            public List<string> Notes = new List<string>();
        }

        // The light's level for the contrast across an edge: the sun, the shade, under cover, a room.
        private static float Level(ProbeAirLight light)
        {
            switch (light)
            {
                case ProbeAirLight.Sun: return 1f;
                case ProbeAirLight.Shadow: return .35f;
                case ProbeAirLight.Covered: return .2f;
                default: return .1f;
            }
        }

        public static Outcome Place(ProbeAirField air, ProbeGeometryIndex geometry, ProbeOutdoorSettings settings, ProbeStructurePlacementSettings structure,
            CancellationToken cancel)
        {
            structure = structure ?? new ProbeStructurePlacementSettings();
            var outcome = new Outcome();
            if (air.Layers.Length == 0)
            {
                outcome.Notes.Add("Structure placement: no air to read.");
                return outcome;
            }
            int high = HighLayer(air, settings);
            var layers = high > 0 ? new[] { 0, high } : new[] { 0 };
            foreach (int layer in layers)
                ReadSites(air, geometry, settings, structure, layer, outcome.Sites, cancel);
            var chosen = Select(structure, outcome.Sites, geometry, cancel);
            outcome.Fill = structure.FillSpacing > 0f ? Support(air, geometry, structure, layers, chosen, cancel) : 0;
            Refine(air, geometry, settings, structure, chosen, outcome, cancel);
            foreach (var site in chosen)
                outcome.Candidates.Add(Candidate(site, air, geometry));
            outcome.ShadowVolumes = chosen.Count(site => site.reason.Contains(VolumeMark));
            Note(outcome, structure);
            return outcome;
        }

        // The layer of the high probes.
        private static int HighLayer(ProbeAirField air, ProbeOutdoorSettings settings) =>
            Mathf.Clamp(Mathf.RoundToInt((settings.HighHeight - settings.LowHeight) / air.Settings.LayerStep), 0, air.Layers.Length - 1);

        // A slice of the air the probes stand in: the low layer as it is; the high one as each place's own top, its cell at
        // that layer or, under a cover lower than it, the highest cell the place has over the low one (the upper probe
        // stays under its own cover, as the lattice clamps it to the ceiling).
        private static IEnumerable<int> Slice(ProbeAirField air, int layer)
        {
            if (layer == 0)
            {
                foreach (int cell in air.Layers[0])
                    yield return cell;
                yield break;
            }
            foreach (int low in air.Layers[0])
            {
                int span = air.Cells[low].span;
                int top = Mathf.Min(air.First[span] + layer, air.First[span + 1] - 1);
                if (top > low)
                    yield return top;
            }
        }

        // The vertices of every volume's outline in a layer, each a site inside the volume by Inset.
        private static void ReadSites(ProbeAirField air, ProbeGeometryIndex geometry, ProbeOutdoorSettings settings, ProbeStructurePlacementSettings structure, int layer,
            List<Site> sites, CancellationToken cancel)
        {
            // Each volume outlined on its own, floor by floor: two floors over one column (a bridge over a road, a landing
            // over the ground under it) each have their outline; `all` holds every floor's cell of a column for what stands
            // beyond a vertex.
            var (all, byVolume) = Columns(air, layer);
            var floors = new Floors(air, settings.LevelGap, Slice(air, layer));
            float side = air.CellSize;
            float minHole = structure.MinHole / (side * side);
            foreach (var pair in byVolume.OrderBy(entry => entry.Key))
            {
                cancel.ThrowIfCancellationRequested();
                var volume = air.Volumes[pair.Key];
                if (volume.light == ProbeAirLight.Room || air.Cubic(volume) < air.Settings.MinVolume)
                    continue;
                foreach (var corner in CornersOf(floors, pair.Value, structure, side))
                {
                    if (corner.vertex.hole && corner.vertex.area < minHole)
                        continue;
                    // The cells by the vertex on its own floor: the site stands on that floor, not on one over or under it.
                    var slice = new Slices { own = floors.Nearby(corner.cells, SiteReach), all = all, volume = pair.Key, layer = layer };
                    ReadCorner(air, geometry, (settings, structure), slice, corner, sites);
                }
            }
        }

        // A vertex's site, a mouth's at the slab's edge beside it, and the shadow's volume from a corner of the sun's shadow.
        private static void ReadCorner(ProbeAirField air, ProbeGeometryIndex geometry, (ProbeOutdoorSettings light, ProbeStructurePlacementSettings structure) settings,
            Slices slice, Turning corner, List<Site> sites)
        {
            var (light, structure) = settings;
            if (!TrySite(air, geometry, light, structure, slice, corner, out var site))
                return;
            if (corner.cover && TryCoverSite(air, geometry, light, structure, corner, ref site, out var edge))
                sites.Add(edge);
            sites.Add(site);
            // A corner of the sun's shadow on the ground, its shadow side: the tip of the shadow's volume.
            if (slice.layer == 0 && site.role == ProbeRole.ShadowVertex && site.light == ProbeAirLight.Shadow)
                ShadowVolume(air, geometry, light, structure, slice, site, sites);
        }

        // How many cells round a vertex's own, over the floor's links, a site looks for its cell in.
        private const int SiteReach = 3;

        private static (Dictionary<Vector2Int, List<int>> all, Dictionary<int, List<int>> byVolume) Columns(ProbeAirField air, int layer)
        {
            var all = new Dictionary<Vector2Int, List<int>>(GridKeyComparer.Cell2);
            var byVolume = new Dictionary<int, List<int>>();
            foreach (int cell in Slice(air, layer))
            {
                var grid = air.GridOf(cell);
                if (!all.TryGetValue(grid, out var column))
                {
                    column = new List<int>();
                    all.Add(grid, column);
                }
                column.Add(cell);
                int volume = air.Cells[cell].volume;
                if (!byVolume.TryGetValue(volume, out var own))
                {
                    own = new List<int>();
                    byVolume.Add(volume, own);
                }
                own.Add(cell);
            }
            return (all, byVolume);
        }

        // The cells by a vertex on its own floor by column, and every floor's cells of the slice by column.
        private struct Slices
        {
            public Dictionary<Vector2Int, int> own;
            public Dictionary<Vector2Int, List<int>> all;
            public int volume, layer;
        }

        // A slice's cells as floors: a cell opens onto the next one of its volume where the two stand on one floor (each the
        // other's neighbour within the level gap, ProbeAirField.Neighbour) with nothing between them. Where it does not, the
        // floor ends: at the volume's edge, at a wall, and at a drop or a floor over another (a landing's open end, the
        // ground under it), which the cells' columns alone do not show.
        private sealed class Floors
        {
            // The sides of a cell, walked counter-clockwise round it with the cell on the left: the bottom (along +x), the
            // right (+z), the top (-x), the left (-z); each by the grid step out of the cell across it.
            public static readonly Vector2Int[] Out = { new Vector2Int(0, -1), new Vector2Int(1, 0), new Vector2Int(0, 1), new Vector2Int(-1, 0) };
            private static readonly Vector2Int[] Start = { new Vector2Int(0, 0), new Vector2Int(1, 0), new Vector2Int(1, 1), new Vector2Int(0, 1) };
            private const int Unread = -2;

            public readonly ProbeAirField Air;
            private readonly float _levelGap;
            // The slice's cell of a place; -1: none.
            private readonly int[] _cellOf;
            // Per cell and side: the cell it opens onto (-1: none), read once.
            private readonly int[] _links;

            public Floors(ProbeAirField air, float levelGap, IEnumerable<int> slice)
            {
                Air = air;
                _levelGap = levelGap;
                _cellOf = new int[air.Surface.Spans.Length];
                for (int i = 0; i < _cellOf.Length; i++)
                    _cellOf[i] = -1;
                foreach (int cell in slice)
                    _cellOf[air.Cells[cell].span] = cell;
                _links = new int[air.Cells.Length * 4];
                for (int i = 0; i < _links.Length; i++)
                    _links[i] = Unread;
            }

            // The slice's cell a cell opens onto across a side; -1: the floor ends there.
            public int Link(int cell, int side)
            {
                int key = cell * 4 + side;
                if (_links[key] == Unread)
                    _links[key] = Read(cell, Out[side]);
                return _links[key];
            }

            private int Read(int cell, Vector2Int step)
            {
                var air = Air;
                // One floor: the places' low cells are each other's neighbours, whatever layer the slice reads them at.
                int from = air.First[air.Cells[cell].span];
                int next = air.Neighbour(from, step.x, step.y, _levelGap);
                if (next < 0 || air.Neighbour(next, -step.x, -step.y, _levelGap) != from)
                    return -1;
                int other = _cellOf[air.Cells[next].span];
                if (other < 0 || air.Cells[other].volume != air.Cells[cell].volume || WallBetween(cell, other))
                    return -1;
                return other;
            }

            // Whether a wall stands between two places' cells of the slice, read at the lower cell's layer: under a low
            // ceiling the place's top cell has no cell across the wall at the other's height, and a wall is found between two
            // cells of one layer only (ProbeAirField.Walled).
            public bool WallBetween(int cell, int other)
            {
                var (a, b) = (Air.Cells[cell], Air.Cells[other]);
                int layer = Mathf.Min(a.layer, b.layer);
                return Air.Walled(Air.CellOf(a.span, layer), Air.CellOf(b.span, layer));
            }

            // The grid point a cell's side starts at.
            public Vector2Int StartOf(int cell, int side) => Air.GridOf(cell) + Start[side];

            // The side that goes on from the end of a cell's side along the floor's edge: round the end point from the
            // cell's own next side (a left turn) through the cells it opens onto (straight on, a right turn, back along a
            // wall's other face), the first side the floor ends at. (-1, 0): none, the floors do not close round the point.
            public (int cell, int side) Next(int cell, int side)
            {
                int at = cell;
                for (int turn = 1; turn >= -2; turn--)
                {
                    int next = (side + turn + 4) % 4;
                    int beyond = Link(at, next);
                    if (beyond < 0)
                        return (at, next);
                    at = beyond;
                }
                return (-1, 0);
            }

            // The cells within `reach` links of the given ones by column, the nearest first: a floor's own cells by a place.
            public Dictionary<Vector2Int, int> Nearby(IReadOnlyList<int> cells, int reach)
            {
                var found = new Dictionary<Vector2Int, int>(GridKeyComparer.Cell2);
                var seen = new HashSet<int>();
                var ring = new List<int>();
                foreach (int cell in cells)
                    if (seen.Add(cell))
                        ring.Add(cell);
                for (int step = 0; step <= reach && ring.Count > 0; step++)
                {
                    var next = new List<int>();
                    foreach (int cell in ring)
                    {
                        var grid = Air.GridOf(cell);
                        if (!found.ContainsKey(grid))
                            found.Add(grid, cell);
                        for (int side = 0; side < 4 && step < reach; side++)
                        {
                            int other = Link(cell, side);
                            if (other >= 0 && seen.Add(other))
                                next.Add(other);
                        }
                    }
                    ring = next;
                }
                return found;
            }
        }

        // A vertex of a floor's outline with the cells of the floor beside it, and what is known of what it stands against.
        private struct Turning
        {
            public ProbeOutline.Vertex vertex;
            // The cells of the outline's sides that meet at the vertex.
            public int[] cells;
            // A free end of a wall or of a drop (a full turn back along its other face); `wall`: a wall's.
            public bool end, wall;
            // No turn of the outline: a place along an edge where the floor has risen (RiseSpacing).
            public bool rise;
            // No turn either: a place along an edge where the floor goes in under a slab (CoverStep).
            public bool cover;
            // The sampled columns on either side of the ceiling drop, before the raster loop advances into the cover.
            public int covered, open;
        }

        // The loops round a volume's floors in a slice, each a list of grid points in order with the floor on the left (as
        // ProbeOutline.Loops gives them for cells in one plane) and the cell of the side that starts at each point.
        private static List<(List<Vector2Int> points, List<int> cells)> LoopsOf(Floors floors, List<int> cells)
        {
            var loops = new List<(List<Vector2Int> points, List<int> cells)>();
            var used = new HashSet<long>();
            foreach (int first in cells)
                for (int side = 0; side < 4; side++)
                {
                    if (floors.Link(first, side) >= 0 || used.Contains((long)first * 4 + side))
                        continue;
                    var points = new List<Vector2Int>();
                    var sides = new List<int>();
                    var at = (cell: first, side: side);
                    while (at.cell >= 0 && used.Add((long)at.cell * 4 + at.side))
                    {
                        points.Add(floors.StartOf(at.cell, at.side));
                        sides.Add(at.cell);
                        at = floors.Next(at.cell, at.side);
                    }
                    if (points.Count >= 4)
                        loops.Add((points, sides));
                }
            return loops;
        }

        // The vertices of a volume's outlines in a slice: the corners of each loop straightened, and the free ends of the
        // walls and drops it walks round.
        private static IEnumerable<Turning> CornersOf(Floors floors, List<int> cells, ProbeStructurePlacementSettings structure, float side)
        {
            float minFace = structure.MinFace / side;
            foreach (var (points, sides) in LoopsOf(floors, cells))
            {
                var ends = ProbeOutline.Tips(points, minFace);
                foreach (var (index, vertex) in ends)
                {
                    // The sides that meet at the end run along the two faces of what ends there.
                    int before = sides[(index + sides.Count - 1) % sides.Count], after = sides[index];
                    yield return new Turning { vertex = vertex, cells = new[] { before, after }, end = true, wall = floors.WallBetween(before, after) };
                }
                // The place in the loop of each point of the loop straightened: the loop passes a point twice where it
                // walks round a wall or along two floors, and a corner is on the floor of the pass it turns on.
                var places = new List<int>();
                var left = new List<int>();
                var polygon = ProbeOutline.Simplify(ProbeOutline.Destair(points, true, places), structure.OutlineTolerance / side, left);
                for (int i = 0; i < left.Count; i++)
                    left[i] = places[left[i]];
                // A loop with no area is walls and drops standing free in the floor: its ends are all it has.
                if (polygon.Count < 3 || Mathf.Abs(ProbeOutline.Area(polygon)) < 1e-3f)
                    continue;
                foreach (var vertex in ProbeOutline.Vertices(polygon, structure.MinTurn, minFace))
                {
                    // An end the loop keeps as a vertex of its own is the end above.
                    if (Mathf.Abs(vertex.turn) >= EndTurn && ends.Exists(tip => (tip.vertex.point - vertex.point).sqrMagnitude < 2.25f))
                        continue;
                    int at = left[vertex.index];
                    yield return new Turning { vertex = vertex, cells = new[] { sides[(at + sides.Count - 1) % sides.Count], sides[at] } };
                }
                if (structure.RiseSpacing > 0f)
                    foreach (var rise in Rises(floors.Air, (points, sides), (polygon, left), structure.RiseSpacing, structure.RiseStep))
                        yield return rise;
                if (structure.CoverStep > 0f)
                    foreach (var mouth in Mouths(floors.Air, (points, sides), (polygon, left), structure.CoverStep))
                        yield return mouth;
            }
        }

        // Along a loop, a point wherever the floor of the cells beside it stands `spacing` higher or lower than at the last
        // one, and where the floor leaves a level stretch or comes to one (a flight's foot and head: the places on the
        // landing before it are held between these and the landing's own corners). Each a straight stretch of the outline,
        // facing into the floor across the straightened edge it lies on.
        // loop: its points and the cell of the side that starts at each; straight: the loop straightened and the place in
        // the loop of each of its vertices.
        private static List<Turning> Rises(ProbeAirField air, (List<Vector2Int> points, List<int> sides) loop, (List<Vector2> polygon, List<int> places) straight,
            float spacing, float step)
        {
            var rises = new List<Turning>();
            var (points, sides) = loop;
            var (polygon, places) = straight;
            int count = points.Count;
            var raw = new float[count];
            for (int i = 0; i < count; i++)
                raw[i] = air.Surface.Spans[air.Cells[sides[i]].span].floor;
            var walked = WalkedFloors(raw, step, spacing);
            float Floor(int at) => walked[at];
            var level = Level(count, Floor);
            float last = Floor(places[0]);
            for (int i = 0; i < polygon.Count; i++)
            {
                int next = (i + 1) % polygon.Count;
                var along = polygon[next] - polygon[i];
                if (along.sqrMagnitude < 1e-6f)
                    continue;
                var inward = Vector2.Perpendicular(along.normalized);
                int length = ((places[next] - places[i]) % count + count) % count;
                for (int k = 0; k < length; k++)
                {
                    int at = (places[i] + k) % count, back = (at + count - 1) % count;
                    float floor = Floor(at);
                    // Where the floor leaves a level stretch or comes to one: a flight's foot and its head.
                    bool end = level[at] != level[back];
                    if (!end && Mathf.Abs(floor - last) < spacing)
                        continue;
                    last = end && !level[at] ? Floor(back) : floor;
                    rises.Add(new Turning
                    {
                        vertex = new ProbeOutline.Vertex { point = points[at], inward = inward, turn = 0f, hole = false, area = 0f },
                        cells = new[] { sides[at], sides[(at + count - 1) % count] }, rise = true,
                    });
                }
            }
            rises.AddRange(Slopes(air, loop, straight, spacing));
            return rises;
        }

        // The floor the player walks beside each side of a loop, from the floors of the sides' cells in the loop's order: what
        // stands on the floor by a wall is no rise of the floor. A room's air also stands over a table, a sofa and a counter
        // and in a window's reveal over its sill, and by a wall the foot of the air a standing player reaches is rounded up
        // off the floor; read as floors, each gave the sites of a flight's foot and head (the probes round every window and
        // piece of furniture on Level_Plan, 2026-12-22). Two things are taken back to the floor beside them:
        // a stretch raised by more than a step (`step`) over the sides at both its ends, which are floor (level, within
        // a step of a level stretch beside them, or the low place between two things) and stand within a step of each other, and no more than a step from flat:
        // the top of a thing. A flight is none: where a side takes two treads of a diagonal flight its head stands more
        // than a step over the treads at both its ends, but treads are no level floor;
        // what lies between two level stretches of one floor, over it by less than `spacing`: a low thing or a low
        // stage, which gives no site of a rise by its height and is no flight between two floors.
        internal static float[] WalkedFloors(IReadOnlyList<float> raw, float step, float spacing)
        {
            int count = raw.Count;
            var floors = new float[count];
            for (int i = 0; i < count; i++)
                floors[i] = raw[i];
            // A thing on a thing (a sofa's back over its seat) comes down a pass at a time.
            for (int pass = 0, changed = 1; pass < count && changed > 0; pass++)
            {
                changed = 0;
                // Every stretch of a pass is judged by the floors the pass began with, whatever order the loop gives them in.
                var now = (float[])floors.Clone();
                var ground = Level(count, at => now[at]);
                // Whether the side beside a raised stretch is floor: a level stretch, or within a step of one a few sides on
                // (the reach rounded up by a wall). A flight's treads are none: round a flight the loop goes up one wall,
                // over the head and down the other, and its head is no thing standing on its treads.
                bool Floor(int side, int direction)
                {
                    for (int j = 0; j < LevelRun; j++)
                    {
                        int at = ((side + direction * j) % count + count) % count;
                        if (Mathf.Abs(now[at] - now[side]) > step + Tolerance)
                            break;
                        if (ground[at])
                            return true;
                    }
                    // The floor between two things in a corner, shorter than a level stretch: lower by more than a step
                    // than what stands at both its ends. A tread has a lower one at one end.
                    int low = side, high = side;
                    float top = now[side];
                    for (int j = 1; j < count && Mathf.Abs(now[((low - 1) % count + count) % count] - now[(low % count + count) % count]) <= step + Tolerance; j++)
                        top = Mathf.Max(top, now[((--low) % count + count) % count]);
                    for (int j = 1; j < count && Mathf.Abs(now[(high + 1) % count] - now[high % count]) <= step + Tolerance; j++)
                        top = Mathf.Max(top, now[(++high) % count]);
                    return high - low + 1 < count && now[((low - 1) % count + count) % count] - top > step + Tolerance && now[(high + 1) % count] - top > step + Tolerance;
                }
                int first = -1;
                for (int i = 0; i < count && first < 0; i++)
                    if (Mathf.Abs(now[i] - now[(i + count - 1) % count]) > step + Tolerance)
                        first = i;
                if (first < 0)
                    break;
                for (int i = 0; i < count;)
                {
                    int from = (first + i) % count, length = 1;
                    float low = now[from], high = low;
                    while (i + length < count && Mathf.Abs(now[(first + i + length) % count] - now[(first + i + length - 1) % count]) <= step + Tolerance)
                    {
                        float floor = now[(first + i + length) % count];
                        low = Mathf.Min(low, floor);
                        high = Mathf.Max(high, floor);
                        length++;
                    }
                    float before = now[(from + count - 1) % count], after = now[(first + i + length) % count];
                    int end = (first + i + length) % count;
                    if (length < count && high - low <= step + Tolerance && low - before > step + Tolerance && low - after > step + Tolerance
                        && Mathf.Abs(before - after) <= step + Tolerance && Floor((from + count - 1) % count, -1) && Floor(end, 1))
                    {
                        for (int j = 0; j < length; j++)
                            floors[(from + j) % count] = before;
                        changed++;
                    }
                    i += length;
                }
            }

            // Each pass by the floors it began with, a side taken back by two floors to the lower: the same wherever the loop
            // starts. A stage with a thing on it comes down a pass at a time.
            for (int pass = 0, changed = 1; pass < count && changed > 0; pass++)
            {
                changed = 0;
                var now = (float[])floors.Clone();
                var level = Level(count, at => now[at]);
                for (int i = 0; i < count; i++)
                {
                    if (!level[i] || (level[(i + 1) % count] && Mathf.Abs(now[(i + 1) % count] - now[i]) < LevelStep))
                        continue;
                    // `i`: the last side of a level stretch. On to where the loop is back on that floor, if it left it by little.
                    int length = -1;
                    for (int j = 1; j < count; j++)
                    {
                        int at = (i + j) % count;
                        float off = now[at] - now[i];
                        if (level[at] && Mathf.Abs(off) < LevelStep)
                        {
                            length = j - 1;
                            break;
                        }
                        // Over this floor only: seen from a low thing's top the floor round it would be the thing.
                        if (off >= spacing || off <= -LevelStep)
                            break;
                    }
                    for (int j = 1; j <= length; j++)
                    {
                        int at = (i + j) % count;
                        if (now[i] < floors[at])
                        {
                            floors[at] = now[i];
                            changed++;
                        }
                    }
                }
            }
            return floors;
        }

        // Along a loop, under a cover lower than the air is read to (a flight's underside, a sloping roof), a place wherever
        // the ceiling over the cells beside it stands `spacing` lower or higher than at the last one: the air under a flight
        // has probes along its walls as the flight over it has, and is not held by those over the flight. Loop and straight
        // as Rises takes them.
        private static List<Turning> Slopes(ProbeAirField air, (List<Vector2Int> points, List<int> sides) loop, (List<Vector2> polygon, List<int> places) straight,
            float spacing)
        {
            var slopes = new List<Turning>();
            var (points, sides) = loop;
            int count = points.Count;
            // The ceiling at the last place, or at the cover's mouth; NaN: in the open (the mouth is Mouths').
            float last = float.NaN;
            for (int at = 0; at < count; at++)
            {
                var span = air.Surface.Spans[air.Cells[sides[at]].span];
                if (span.ceiling - span.floor >= air.Settings.Height)
                {
                    last = float.NaN;
                    continue;
                }
                if (float.IsNaN(last))
                {
                    last = span.ceiling;
                    continue;
                }
                if (Mathf.Abs(span.ceiling - last) < spacing)
                    continue;
                last = span.ceiling;
                var along = EdgeAt(straight, count, at);
                if (along.sqrMagnitude < 1e-6f)
                    continue;
                slopes.Add(new Turning
                {
                    vertex = new ProbeOutline.Vertex
                    {
                        point = (Vector2)(points[at] + points[(at + 1) % count]) * .5f, inward = Vector2.Perpendicular(along.normalized),
                        turn = 0f, hole = false, area = 0f,
                    },
                    cells = new[] { sides[at] }, rise = true,
                });
            }
            return slopes;
        }

        // Along a loop, a place under a slab wherever one ground goes in under it: the ceiling over the cell beside the loop
        // stands `step` or more under the one before or after it, within the height the air is read to, and the two floors
        // are level. The loop follows the walls that carry the slab, so each of them gets its place at the mouth of the air
        // under it: one side of the loop further in than the first under the slab, clear of the corner the wall's end has
        // outside, and facing as the wall there does. Loop and straight as Rises takes them.
        private static List<Turning> Mouths(ProbeAirField air, (List<Vector2Int> points, List<int> sides) loop, (List<Vector2> polygon, List<int> places) straight,
            float step)
        {
            var mouths = new List<Turning>();
            var (points, sides) = loop;
            int count = points.Count;
            ProbeOutdoorSpan Place(int at) => air.Surface.Spans[air.Cells[sides[at]].span];
            bool Level(ProbeOutdoorSpan a, ProbeOutdoorSpan b) => Mathf.Abs(a.floor - b.floor) < LevelStep;
            bool Under(ProbeOutdoorSpan slab, ProbeOutdoorSpan open) => Level(slab, open)
                && open.ceiling - slab.ceiling >= step && slab.ceiling - slab.floor < air.Settings.Height;
            for (int at = 0; at < count; at++)
                foreach (int inwards in new[] { 1, -1 })
                {
                    var open = Place((at - inwards + count) % count);
                    if (!Under(Place(at), open))
                        continue;
                    int place = (at + inwards + count) % count;
                    if (!Under(Place(place), open))
                        place = at;
                    var along = EdgeAt(straight, count, place);
                    if (along.sqrMagnitude < 1e-6f)
                        continue;
                    mouths.Add(new Turning
                    {
                        vertex = new ProbeOutline.Vertex
                        {
                            point = (Vector2)(points[place] + points[(place + 1) % count]) * .5f, inward = Vector2.Perpendicular(along.normalized),
                            turn = 0f, hole = false, area = 0f,
                        },
                        cells = new[] { sides[place] }, cover = true, covered = sides[at], open = sides[(at - inwards + count) % count],
                    });
                }
            return mouths;
        }

        // The edge of the straightened loop a side of the loop lies along: `at` its place in the loop, of `count`.
        private static Vector2 EdgeAt((List<Vector2> polygon, List<int> places) straight, int count, int at)
        {
            var (polygon, places) = straight;
            for (int i = 0; i < polygon.Count; i++)
            {
                int next = (i + 1) % polygon.Count;
                int length = ((places[next] - places[i]) % count + count) % count;
                if (((at - places[i]) % count + count) % count < length)
                    return polygon[next] - polygon[i];
            }
            return Vector2.zero;
        }

        // The sides of a loop that lie in a level stretch: LevelRun of them or more in a row on one floor. A side on a
        // flight is none (a cell at a step of the outline gives two or three sides on its one floor, no more).
        private static bool[] Level(int count, Func<int, float> floor)
        {
            var level = new bool[count];
            // From a side where the floor changes, so that no stretch is cut by the loop's start.
            int first = -1;
            for (int i = 0; i < count && first < 0; i++)
                if (Mathf.Abs(floor(i) - floor((i + count - 1) % count)) >= LevelStep)
                    first = i;
            if (first < 0)
            {
                for (int i = 0; i < count; i++)
                    level[i] = true;
                return level;
            }
            int run = 0;
            for (int i = 0; i <= count; i++)
            {
                int at = (first + i) % count;
                bool same = i > 0 && i < count && Mathf.Abs(floor(at) - floor((at + count - 1) % count)) < LevelStep;
                if (same)
                {
                    run++;
                    continue;
                }
                // The stretch that ended at the side before: `run` sides after its first.
                if (run + 1 >= LevelRun)
                    for (int j = 1; j <= run + 1; j++)
                        level[(first + i - j) % count] = true;
                run = 0;
            }
            return level;
        }

        // Floors this near are one level, metres; and how many sides of a loop in a row make a level stretch.
        private const float LevelStep = .05f;
        private const int LevelRun = 4;
        // Two heights of cells this near are one, metres: a step is compared with it to spare.
        private const float Tolerance = .01f;

        // A vertex that turns this far back is a wall's or a drop's end, degrees.
        private const float EndTurn = 150f;

        private static bool TrySite(ProbeAirField air, ProbeGeometryIndex geometry, ProbeOutdoorSettings settings, ProbeStructurePlacementSettings structure,
            Slices slice, Turning corner, out Site site)
        {
            site = default;
            var vertex = corner.vertex;
            int volume = slice.volume, layer = slice.layer;
            // Grid points are cell corners; a cell's centre is at +.5.
            var into = vertex.point + vertex.inward * (structure.Inset / air.CellSize);
            int cell = Nearest(slice.own, into);
            if (cell < 0)
                return false;
            var light = air.Cells[cell].light;
            // What stands outside the vertex: another light, or nothing (a wall, an object, the rim).
            var beyond = vertex.point - vertex.inward * .75f;
            var outside = Vector2Int.FloorToInt(beyond);
            ProbeAirLight? other = null;
            int there = Beside(air, settings, slice.all, outside, air.Centers[cell].y);
            if (there >= 0 && air.Cells[there].volume != volume)
                other = air.Cells[there].light;
            // A cell is read at its own column (its light, the wall between it and the next), so what the outline marks
            // stands midway between two cells' columns: half a cell off the cell's.
            var world = air.WorldOf(into);
            var position = new Vector3(world.x - air.CellSize * .5f, air.Centers[cell].y, world.y - air.CellSize * .5f);
            (ProbeRole role, string reason, float contrast) kind;
            if (other.HasValue && other.Value != light)
                kind = ByLight(light, other.Value);
            // A wall's free end is a corner of the wall by what the outline is, whatever a ray from beside it meets; a
            // drop's is the rim.
            else if (corner.end)
                kind = corner.wall ? ByWall(air, settings, vertex) : (ProbeRole.Rim, ProbeOutdoorPlacement.RimReason, 1f);
            // The outline runs up to a cell past a floor's edge, so a corner's site may stand at or past the end of the wall
            // beside it (a landing's open end between its cheeks); the walls are then read from its own cell as well.
            else if (Walled(air, geometry, position, vertex) || Walled(air, geometry, air.Centers[cell], vertex))
            {
                kind = corner.rise || corner.cover
                    ? (ProbeRole.Corner, ProbeOutdoorPlacement.InnerCornerPrefix + (corner.rise ? RiseWords : CoverWords), 1f) : ByWall(air, settings, vertex);
                position = ByWalls(air, geometry, (settings.MinClearance, structure.WallOffset, settings.LevelGap), position, air.Centers[cell], vertex,
                    air.Surface.Spans[air.Cells[cell].span].floor);
            }
            else
                kind = (ProbeRole.Rim, ProbeOutdoorPlacement.RimReason, 1f);
            var (role, reason, contrast) = kind;
            float sharp = .5f + Mathf.Min(180f, Mathf.Abs(vertex.turn)) / 180f;
            site = new Site
            {
                position = position, cell = cell, volume = volume, layer = layer, role = role, light = light, reason = reason,
                weight = ProbeRoles.OutdoorPriority(role) * contrast * sharp, cover = corner.cover,
                ceiling = air.Surface.Spans[air.Cells[cell].span].ceiling, floor = air.Surface.Spans[air.Cells[cell].span].floor,
            };
            return true;
        }

        // A mouth's site at the slab's own edge (ByCover), beside the one the cells' outline gives: that one holds the air
        // it stands in (under a flight that ends at the slab, the floor along the wall between them) and is an ordinary
        // corner then; the one at the edge is the mouth's, under its own cover. false: no edge read, the outline's site
        // stays the mouth's.
        private static bool TryCoverSite(ProbeAirField air, ProbeGeometryIndex geometry, ProbeOutdoorSettings settings, ProbeStructurePlacementSettings structure,
            Turning corner, ref Site site, out Site edge)
        {
            edge = site;
            var position = site.position;
            if (!ByCover(air, geometry, settings, structure, corner, site.layer, ref position, out float ceiling))
                return false;
            edge.position = position;
            edge.cell = corner.covered;
            edge.ceiling = ceiling;
            site.cover = false;
            return true;
        }

        // What follows a corner's words for a site along a wall where the floor rises (RiseSpacing).
        internal const string RiseWords = ", where the floor rises along the wall";
        // And for one where the floor goes in under a slab (CoverStep).
        internal const string CoverWords = ", where the floor goes in under a slab";

        // A vertex between two lights: the sun's shadow's, a cover's, a way into a room; with how much the light changes.
        private static (ProbeRole role, string reason, float contrast) ByLight(ProbeAirLight light, ProbeAirLight other)
        {
            float contrast = Mathf.Abs(Level(light) - Level(other)) / .65f;
            if (other == ProbeAirLight.Room || light == ProbeAirLight.Room)
                return (ProbeRole.Opening, ProbeOutdoorPlacement.EntranceReason, contrast);
            bool sunAndShadow = (light == ProbeAirLight.Sun && other == ProbeAirLight.Shadow) || (light == ProbeAirLight.Shadow && other == ProbeAirLight.Sun);
            if (sunAndShadow)
                return (ProbeRole.ShadowVertex, ProbeOutdoorPlacement.SunEdgePrefix + ProbeShadowEdges.CornerMark
                    + (light == ProbeAirLight.Sun ? ", the side in the sun" : ", the side in the shadow"), contrast);
            return (ProbeRole.CoverEdge, ProbeOutdoorPlacement.CoverEdgePrefix + (light == ProbeAirLight.Covered ? ", the side under it" : ", the side under the sky"), contrast);
        }

        // A vertex against a wall or a thing standing in the air: a thing up to ObjectMaxSide across is an object.
        private static (ProbeRole role, string reason, float contrast) ByWall(ProbeAirField air, ProbeOutdoorSettings settings, ProbeOutline.Vertex vertex)
        {
            bool small = vertex.hole && vertex.area * air.CellSize * air.CellSize <= settings.ObjectMaxSide * settings.ObjectMaxSide;
            if (small)
                return (ProbeRole.ObjectCorner, ProbeObjectCorners.Prefix + ": a thing standing in the air", 1f);
            return (ProbeRole.Corner, (vertex.turn > 0f ? ProbeOutdoorPlacement.InnerCornerPrefix : ProbeOutdoorPlacement.OuterCornerPrefix) + ", read from the air's outline", 1f);
        }

        // A cell of the volume nearest a grid point, within two cells; -1: none.
        private static int Nearest(Dictionary<Vector2Int, int> own, Vector2 point)
        {
            var at = Vector2Int.FloorToInt(point);
            int best = -1;
            float nearest = float.MaxValue;
            for (int dz = -2; dz <= 2; dz++)
                for (int dx = -2; dx <= 2; dx++)
                {
                    var grid = at + new Vector2Int(dx, dz);
                    if (!own.TryGetValue(grid, out int cell))
                        continue;
                    float distance = (grid + new Vector2(.5f, .5f) - point).sqrMagnitude;
                    if (distance < nearest)
                    {
                        nearest = distance;
                        best = cell;
                    }
                }
            return best;
        }

        // A cell of the slice's volume nearest a grid point, within two cells, on a floor within the level gap of `floor`
        // (two floors over one column are told apart by it); -1: none.
        private static int NearestOn(ProbeAirField air, ProbeOutdoorSettings settings, Slices slice, Vector2 point, float floor)
        {
            var at = Vector2Int.FloorToInt(point);
            int best = -1;
            float nearest = float.MaxValue;
            for (int dz = -2; dz <= 2; dz++)
                for (int dx = -2; dx <= 2; dx++)
                {
                    var grid = at + new Vector2Int(dx, dz);
                    if (!slice.all.TryGetValue(grid, out var column))
                        continue;
                    float distance = (grid + new Vector2(.5f, .5f) - point).sqrMagnitude;
                    if (distance >= nearest)
                        continue;
                    // Of two floors of the column within the gap, the one nearer the height.
                    int cell = -1;
                    float gap = settings.LevelGap;
                    foreach (int other in column)
                    {
                        float rise = Mathf.Abs(air.Centers[other].y - air.LayerHeight(air.Cells[other].layer) - floor);
                        if (air.Cells[other].volume != slice.volume || rise > gap)
                            continue;
                        gap = rise;
                        cell = other;
                    }
                    if (cell < 0)
                        continue;
                    nearest = distance;
                    best = cell;
                }
            return best;
        }

        // The cell of a column at the floor nearest a height, no further than a step between levels; -1: none.
        private static int Beside(ProbeAirField air, ProbeOutdoorSettings settings, Dictionary<Vector2Int, List<int>> all, Vector2Int grid, float height)
        {
            if (!all.TryGetValue(grid, out var column))
                return -1;
            int best = -1;
            float nearest = settings.LevelGap;
            foreach (int cell in column)
            {
                float gap = Mathf.Abs(air.Centers[cell].y - height);
                if (gap <= nearest)
                {
                    nearest = gap;
                    best = cell;
                }
            }
            return best;
        }

        // A wall or a thing stands outside the vertex: a ray along the outward bisector meets it within two cells and a
        // half, or a ray straight out of either face that meets at the vertex does within a cell and a half. The bisector
        // alone passes the end of a wall that stands along one face only (a landing's open end between its side walls).
        private static bool Walled(ProbeAirField air, ProbeGeometryIndex geometry, Vector3 position, ProbeOutline.Vertex vertex)
        {
            if (geometry == null)
                return true;
            var outward = new Vector3(-vertex.inward.x, 0f, -vertex.inward.y);
            if (geometry.Ray(position, outward, air.CellSize * 2.5f, out _))
                return true;
            var (first, second) = FacesOut(vertex);
            return geometry.Ray(position, first, air.CellSize * 1.5f, out _) || geometry.Ray(position, second, air.CellSize * 1.5f, out _);
        }

        // Straight out of the two faces that meet at a vertex: half the turn to either side of the outward bisector.
        private static (Vector3 first, Vector3 second) FacesOut(ProbeOutline.Vertex vertex)
        {
            var outward = new Vector3(-vertex.inward.x, 0f, -vertex.inward.y);
            float half = vertex.turn * .5f * Mathf.Deg2Rad;
            float cos = Mathf.Cos(half), sin = Mathf.Sin(half);
            return (new Vector3(outward.x * cos + outward.z * sin, 0f, outward.z * cos - outward.x * sin),
                new Vector3(outward.x * cos - outward.z * sin, 0f, outward.z * cos + outward.x * sin));
        }

        // A corner's site by the walls themselves: WallOffset from each wall a ray from the site's cell (free air) meets
        // straight out of the corner's faces. The cells' outline runs up to a cell off the walls, so a site by the outline
        // alone stands now in a wall, now deeper in the room than the player gets; the probes of a room's corners then do
        // not hold the places by its walls between them. Kept by the outline where no wall is met, where the place by the
        // walls is not free, and where it is over a cell away (a ray that met something else).
        // A face with no wall straight out of it may end at a drop instead (a landing's open end over the floor under it):
        // the site then stands the offset short of the drop's edge as of a wall's, read where the floor under the face
        // stops within the level gap (floor: the site's own; gap: 0 for no drops). The cells' outline runs up to a cell
        // past such an edge, so a corner by the outline alone stands over the drop or a cell short of it.
        // limits: the clearance a probe keeps, the offset from the walls (0: by the outline), and the level gap.
        private static Vector3 ByWalls(ProbeAirField air, ProbeGeometryIndex geometry, (float clearance, float offset, float gap) limits, Vector3 position, Vector3 centre,
            ProbeOutline.Vertex vertex, float floor)
        {
            if (geometry == null || limits.offset <= 0f)
                return position;
            var (first, second) = FacesOut(vertex);
            float reach = air.CellSize * 2.5f;
            var faces = (geometry, reach, floor, limits.gap);
            bool one = FaceEnd(faces, centre, first, out float toFirst, out bool dropFirst), two = FaceEnd(faces, centre, second, out float toSecond, out bool dropSecond);
            if (!one && !two)
                return position;
            // The site is moved along the faces' normals: by a along the first and b along the second, so that it ends
            // the offset short of each wall met.
            var from = position - centre;
            float wantFirst = toFirst - limits.offset - Vector3.Dot(from, first), wantSecond = toSecond - limits.offset - Vector3.Dot(from, second);
            float across = Vector3.Dot(first, second), spread = 1f - across * across;
            float a = 0f, b = 0f;
            if (one && two && spread > .1f)
            {
                a = (wantFirst - across * wantSecond) / spread;
                b = (wantSecond - across * wantFirst) / spread;
            }
            else if (one)
                a = wantFirst;
            else
                b = wantSecond;
            var moved = position + first * a + second * b;
            // A drop's edge is read from the floor itself, so a site a cell and a half past it or short of it still moves.
            float most = (one && dropFirst) || (two && dropSecond) ? air.CellSize * 1.5f : air.CellSize;
            bool near = (moved - position).sqrMagnitude <= most * most;
            return near && geometry.IsFree(moved, Mathf.Min(limits.clearance, limits.offset * .5f)) ? moved : position;
        }

        // How far straight out of a face from `centre` its place ends: the wall a ray meets within the reach, else the edge
        // of a drop (the first point along the way with no floor within the gap under the site's own; gap 0: no drops).
        private static bool FaceEnd((ProbeGeometryIndex geometry, float reach, float floor, float gap) faces, Vector3 centre, Vector3 way, out float distance,
            out bool drop)
        {
            var geometry = faces.geometry;
            drop = false;
            if (geometry.Ray(centre, way, faces.reach, out var hit))
            {
                distance = hit.distance;
                return true;
            }
            distance = 0f;
            if (faces.gap <= 0f)
                return false;
            float depth = centre.y - faces.floor + faces.gap;
            bool Floored(float along) => geometry.Ray(centre + way * along, Vector3.down, depth, out _);
            if (!Floored(0f))
                return false;
            for (int step = 1; step * EdgeStep <= faces.reach; step++)
            {
                if (!Floored(step * EdgeStep))
                {
                    distance = Bisect(Floored, (step - 1) * EdgeStep, step * EdgeStep);
                    drop = true;
                    return true;
                }
            }
            return false;
        }

        // The point between `inside` (floored) and `outside` (not) where the floor ends, to a few millimetres.
        private static float Bisect(Func<float, bool> floored, float inside, float outside)
        {
            for (int i = 0; i < 4; i++)
            {
                float middle = (inside + outside) * .5f;
                if (floored(middle))
                    inside = middle;
                else
                    outside = middle;
            }
            return (inside + outside) * .5f;
        }

        // How finely a drop's edge is looked for along a face, metres.
        private const float EdgeStep = .05f;

        private static float Spacing(ProbeRole role, ProbeStructurePlacementSettings structure)
        {
            if (ProbeRoles.Turn(role))
                return structure.TurnSpacing;
            return role == ProbeRole.Rim || role == ProbeRole.Fill ? structure.RimSpacing : structure.EdgeSpacing;
        }

        // One selection by weight: only a visible support can replace a site. This precedes Refine and sparse fill; a
        // corner behind a thin stair cheek must not discard the niche's mouth before either of those passes sees it.
        private static List<Site> Select(ProbeStructurePlacementSettings structure, List<Site> sites, ProbeGeometryIndex geometry, CancellationToken cancel)
        {
            var chosen = new List<Site>();
            var buckets = new Dictionary<Vector3Int, List<int>>(GridKeyComparer.Cell3);
            // The wide penumbra spacing is a radius Near looks up, so the buckets have to reach it. At the penumbra's own
            // spacing or under, the run keeps the ordinary radius and the buckets stay as they were.
            float wide = structure.ShadowHighSpacing > structure.PenumbraSpacing ? structure.ShadowHighSpacing : 0f;
            float bucket = Mathf.Max(structure.RimSpacing, Mathf.Max(structure.FillSpacing, wide));
            var order = sites.OrderByDescending(site => site.weight).ThenBy(site => site.position.x).ThenBy(site => site.position.z).ThenBy(site => site.position.y);
            foreach (var site in order)
            {
                cancel.ThrowIfCancellationRequested();
                float spacing = Spacing(site.role, structure);
                // A penumbra pair above ShadowHigh yields to another pair of that run within ShadowHighSpacing. Below the
                // threshold, and when that spacing is no wider than the penumbra's own, the ordinary radius stands. The top
                // is a corner and stays beside the nearest pair.
                bool highRun = site.high && site.role == ProbeRole.ShadowRun && structure.ShadowHighSpacing > structure.PenumbraSpacing;
                float reach = highRun ? Mathf.Max(spacing, structure.ShadowHighSpacing) : spacing;
                bool Replaces(Site other) => SameCover(site, other, structure) && OneFloor(site, other, structure)
                    && Sees(geometry, site.position, other.position);
                // A mouth's site and a turn of the outline hold different air (the mouth, the place the turn stands in):
                // only the merge distance puts one for the other, never the spacing of the turns.
                if (Near(chosen, buckets, bucket, site.position, structure.MergeDistance, Replaces)
                    || Near(chosen, buckets, bucket, site.position, reach,
                        other => other.volume == site.volume && other.layer == site.layer && other.cover == site.cover
                            && (!highRun || other.role == ProbeRole.ShadowRun) && Replaces(other)))
                    continue;
                Add(chosen, buckets, bucket, site);
            }
            return chosen;
        }

        // Two sites on floors a cover's step apart or more hold different floors, one over the slab the other has a mouth
        // under (a landing's corner by its open end and the high site of the floor under it, just outside the slab):
        // neither stands for the other however close they are. A site over the air's layers has no floor of its own.
        private static bool OneFloor(Site first, Site second, ProbeStructurePlacementSettings structure) =>
            structure.CoverStep <= 0f || first.aloft || second.aloft || Mathf.Abs(first.floor - second.floor) < structure.CoverStep;

        private static bool SameCover(Site first, Site second, ProbeStructurePlacementSettings structure) =>
            (!first.cover && !second.cover) || structure.CoverStep <= 0f || Mathf.Abs(first.ceiling - second.ceiling) < structure.CoverStep;

        private static Vector3Int Key(Vector3 position, float bucket) =>
            new Vector3Int(Mathf.FloorToInt(position.x / bucket), Mathf.FloorToInt(position.y / bucket), Mathf.FloorToInt(position.z / bucket));

        private static void Add(List<Site> chosen, Dictionary<Vector3Int, List<int>> buckets, float bucket, Site site)
        {
            var key = Key(site.position, bucket);
            if (!buckets.TryGetValue(key, out var list))
            {
                list = new List<int>();
                buckets.Add(key, list);
            }
            list.Add(chosen.Count);
            chosen.Add(site);
        }

        private static bool Near(List<Site> chosen, Dictionary<Vector3Int, List<int>> buckets, float bucket, Vector3 position, float reach, Func<Site, bool> counts)
        {
            var key = Key(position, bucket);
            for (int dy = -1; dy <= 1; dy++)
                for (int dz = -1; dz <= 1; dz++)
                    for (int dx = -1; dx <= 1; dx++)
                        if (buckets.TryGetValue(key + new Vector3Int(dx, dy, dz), out var list) && AnyNear(chosen, list, position, reach, counts))
                            return true;
            return false;
        }

        private static bool AnyNear(List<Site> chosen, List<int> list, Vector3 position, float reach, Func<Site, bool> counts) =>
            list.Exists(index => chosen[index].layer >= 0 && (chosen[index].position - position).sqrMagnitude < reach * reach && counts(chosen[index]));

        // The blend's support in the large volumes: in each layer of probes, a cell of a volume further than FillSpacing from
        // every probe of that volume gets one.
        private static int Support(ProbeAirField air, ProbeGeometryIndex geometry, ProbeStructurePlacementSettings structure, int[] layers, List<Site> chosen,
            CancellationToken cancel)
        {
            int added = 0;
            foreach (int layer in layers)
            {
                var byVolume = Slice(air, layer).GroupBy(cell => air.Cells[cell].volume).OrderBy(group => group.Key);
                foreach (var group in byVolume)
                {
                    cancel.ThrowIfCancellationRequested();
                    var volume = air.Volumes[group.Key];
                    if (volume.light == ProbeAirLight.Room || air.Cubic(volume) < air.Settings.MinVolume)
                        continue;
                    added += FillVolume(air, geometry, structure, (layer, group.Key), group.ToArray(), chosen, cancel);
                }
            }
            return added;
        }

        // A volume's support in a layer: every cell ends within FillSpacing of a probe of it that it sees.
        private static int FillVolume(ProbeAirField air, ProbeGeometryIndex geometry, ProbeStructurePlacementSettings structure, (int layer, int volume) part,
            int[] cells, List<Site> chosen, CancellationToken cancel)
        {
            // A cover of the volume in one pass: a cell with no probe of the volume in sight within FillSpacing gets one. The
            // probes are filed by squares of FillSpacing, so a cell asks the nine around it only; a large flat ground costs a
            // pass over its cells, not a pass per probe. A probe behind a slab or a wall is no support: the ground under a
            // landing, between the walls that carry it, has its own.
            int layer = part.layer, volume = part.volume;
            float spacing = structure.FillSpacing;
            var near = new Dictionary<Vector2Int, List<Vector3>>(GridKeyComparer.Cell2);
            foreach (var site in chosen.Where(other => other.volume == volume && other.layer == layer))
                File(near, spacing, site.position);
            int added = 0;
            for (int i = 0; i < cells.Length; i++)
            {
                if ((i & 0xFFF) == 0)
                    cancel.ThrowIfCancellationRequested();
                var at = air.Centers[cells[i]];
                if (Covered(near, spacing, air.Settings.Height, at, geometry))
                    continue;
                chosen.Add(new Site
                {
                    position = at, cell = cells[i], volume = volume, layer = layer, role = ProbeRole.Fill, light = air.Cells[cells[i]].light,
                    reason = ProbeOutdoorPlacement.FillPrefix + ": the support of a large volume of one light", weight = ProbeRoles.OutdoorPriority(ProbeRole.Fill),
                    ceiling = air.Surface.Spans[air.Cells[cells[i]].span].ceiling, floor = air.Surface.Spans[air.Cells[cells[i]].span].floor,
                });
                File(near, spacing, at);
                added++;
            }
            return added;
        }

        private static Vector2Int Square(float spacing, Vector3 at) => new Vector2Int(Mathf.FloorToInt(at.x / spacing), Mathf.FloorToInt(at.z / spacing));

        private static void File(Dictionary<Vector2Int, List<Vector3>> near, float spacing, Vector3 at)
        {
            var key = Square(spacing, at);
            if (!near.TryGetValue(key, out var list))
            {
                list = new List<Vector3>();
                near.Add(key, list);
            }
            list.Add(at);
        }

        // A probe filed in `near` stands within the spacing of a place, across the ground, and within `rise` of its height:
        // a bridge's floor and the road under it are covered apart (Codex P2 on PR 969). geometry: what may stand between
        // the place and the probe, which then does not count (null: nothing is looked for).
        private static bool Covered(Dictionary<Vector2Int, List<Vector3>> near, float spacing, float rise, Vector3 at, ProbeGeometryIndex geometry = null)
        {
            var key = Square(spacing, at);
            float reach = spacing * spacing;
            for (int dz = -1; dz <= 1; dz++)
                for (int dx = -1; dx <= 1; dx++)
                    if (near.TryGetValue(key + new Vector2Int(dx, dz), out var list)
                        && list.Exists(other => Mathf.Abs(other.y - at.y) <= rise
                            && (other.x - at.x) * (other.x - at.x) + (other.z - at.z) * (other.z - at.z) <= reach && Sees(geometry, at, other)))
                        return true;
            return false;
        }

        // Nothing stands between two points.
        private static bool Sees(ProbeGeometryIndex geometry, Vector3 from, Vector3 to)
        {
            if (geometry == null)
                return true;
            var way = to - from;
            float distance = way.magnitude;
            return distance < 1e-4f || !geometry.Ray(from, way / distance, distance, out _);
        }

        // The last pass. A probe whose cell has a neighbour of another light moves to the nearest cell of its own light with
        // no such neighbour, past the penumbra, within RefineReach. One in a surface moves to the nearest free cell of its
        // light. Then two of one light and layer closer than MergeDistance merge into the heavier.
        private static void Refine(ProbeAirField air, ProbeGeometryIndex geometry, ProbeOutdoorSettings settings, ProbeStructurePlacementSettings structure,
            List<Site> chosen, Outcome outcome, CancellationToken cancel)
        {
            int reach = Mathf.Max(1, Mathf.CeilToInt(structure.RefineReach / air.CellSize));
            for (int i = 0; i < chosen.Count; i++)
            {
                if ((i & 0xFF) == 0)
                    cancel.ThrowIfCancellationRequested();
                chosen[i] = Settle(air, geometry, settings, structure, chosen[i], (reach, structure.RefineReach), outcome);
            }
            var order = Enumerable.Range(0, chosen.Count).Where(i => chosen[i].layer >= 0).OrderByDescending(i => chosen[i].weight).ToList();
            var kept = new List<Site>();
            var buckets = new Dictionary<Vector3Int, List<int>>(GridKeyComparer.Cell3);
            foreach (int i in order)
            {
                var site = chosen[i];
                // Two with something between them are no pair to merge: a support put where no probe was in sight stays.
                if (Near(kept, buckets, structure.MergeDistance * 2f, site.position, structure.MergeDistance,
                        other => other.volume == site.volume && other.layer == site.layer && SameCover(site, other, structure)
                            && OneFloor(site, other, structure) && Sees(geometry, site.position, other.position)))
                {
                    outcome.Merged++;
                    continue;
                }
                Add(kept, buckets, structure.MergeDistance * 2f, site);
            }
            chosen.Clear();
            chosen.AddRange(kept);
        }

        // A probe past its light's edge and off the surfaces: where it stands if it is, else the nearest cell of its light
        // that is within reach; one left in a surface with no such cell is dropped (layer -1).
        // reach: the cells looked through each way, and how far the probe may move (m).
        private static Site Settle(ProbeAirField air, ProbeGeometryIndex geometry, ProbeOutdoorSettings settings,
            ProbeStructurePlacementSettings structure, Site site, (int cells, float metres) reach, Outcome outcome)
        {
            bool free = geometry == null || geometry.IsFree(site.position, settings.MinClearance);
            if (site.aloft && !free)
            {
                site.layer = -1;
                outcome.NoRoom++;
            }
            if (site.aloft || (free && Whole(air, settings, site.cell)))
                return site;
            int best = -1;
            // A cell further than the reach (a corner of the cells looked through) is no place to move to.
            float nearest = reach.metres * reach.metres;
            foreach (int cell in Around(air, settings, site.cell, reach.cells))
            {
                float distance = (air.Centers[cell] - site.position).sqrMagnitude;
                if (distance >= nearest || air.Cells[cell].volume != site.volume || !Whole(air, settings, cell)
                    || !SameCover(site, new Site { ceiling = air.Surface.Spans[air.Cells[cell].span].ceiling }, structure)
                    || (geometry != null && !geometry.IsFree(air.Centers[cell], settings.MinClearance)))
                    continue;
                nearest = distance;
                best = cell;
            }
            if (best >= 0)
            {
                site.cell = best;
                site.position = air.Centers[best];
                site.ceiling = air.Surface.Spans[air.Cells[best].span].ceiling;
                site.floor = air.Surface.Spans[air.Cells[best].span].floor;
                outcome.Moved++;
            }
            else if (!free)
            {
                site.layer = -1;
                outcome.NoRoom++;
            }
            return site;
        }

        // Every neighbour of the cell in its layer is of its own light: the cell stands past the light's edge.
        private static bool Whole(ProbeAirField air, ProbeOutdoorSettings settings, int cell)
        {
            int volume = air.Cells[cell].volume;
            for (int dz = -1; dz <= 1; dz++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    if (dx == 0 && dz == 0)
                        continue;
                    int other = air.Neighbour(cell, dx, dz, settings.LevelGap);
                    if (other >= 0 && air.Cells[other].volume != volume)
                        return false;
                }
            return true;
        }

        private static IEnumerable<int> Around(ProbeAirField air, ProbeOutdoorSettings settings, int cell, int reach)
        {
            for (int dz = -reach; dz <= reach; dz++)
                for (int dx = -reach; dx <= reach; dx++)
                {
                    int other = dx == 0 && dz == 0 ? cell : air.Neighbour(cell, dx, dz, settings.LevelGap);
                    if (other >= 0)
                        yield return other;
                }
        }

        private static ProbeCandidate Candidate(Site site, ProbeAirField air, ProbeGeometryIndex geometry)
        {
            var candidate = new ProbeCandidate
            {
                position = site.position, found = site.position, reason = site.reason, status = ProbeCandidateStatus.Accepted,
                purpose = site.layer == 0 ? ProbeCandidatePurpose.OutdoorLow : ProbeCandidatePurpose.OutdoorHigh,
                check = $"A vertex of the air's structure, {ProbeAirField.Words(site.light).ToLowerInvariant()}, weight {site.weight:0.##}",
            };
            if (air.Surface.InExcluded(site.position))
                ProbeCandidateGenerator.Reject(candidate, "Outside the calculation's volume or in an excluded box");
            else if (geometry != null && geometry.Nearest(site.position, 2f, out var nearest))
                candidate.clearance = nearest.distance;
            return candidate;
        }

        internal const string RefereePrefix = "Added by the referee: ";

        // The referee after the structure: the measure's problem places of the open ground that are heavy (outside the
        // probes, or more than HeavyLeak of the light from behind a wall), worst first, each a probe at the place's own cell
        // of air, no two places of one floor within RefereeSpacing and in sight of each other: an outside place the column's pair, low and high, a leaking one a probe
        // at the place itself. A room's player place is in the same measure, the rooms' probes and the open ground's together:
        // the rooms were placed before the open ground stood beside them, so a heavy leak there now is mostly the open ground's
        // probe seen through the room's wall (Market on Level_Plan, 2026-12-22: 37 places by the rooms' probes, 253 with the
        // street's). It gets a probe at the place too (never in an Exclude area), after the open ground's own; a room's place outside the probes stays the
        // room's. outsideOnly: a round over the measure with the probes of the one before (`candidates` holds them), for the
        // places a probe within the spacing did not bring inside: it closes in its own place, not the shore round the next
        // bend. The probes added.
        public static int Referee(ProbeQualityReport quality, ProbeAirField air, ProbeGeometryIndex geometry, ProbeOutdoorSettings settings,
            ProbeStructurePlacementSettings structure, List<ProbeCandidate> candidates, string zone, CancellationToken cancel = default, bool outsideOnly = false)
        {
            if (quality == null)
                return 0;
            structure = structure ?? new ProbeStructurePlacementSettings();
            var heavy = Heavy(quality, settings, zone);
            if (outsideOnly)
                heavy.RemoveAll(problem => problem.inside);
            var put = new Dictionary<Vector2Int, List<Vector3>>(GridKeyComparer.Cell2);
            int before = candidates.Count;
            float spacing = structure.RefereeSpacing;
            for (int i = 0; i < heavy.Count; i++)
            {
                if ((i & 0xFF) == 0)
                    cancel.ThrowIfCancellationRequested();
                var problem = heavy[i];
                var at = problem.receiver.position;
                // A place with a wall between it and the probe put for another is not covered by it: the probe stands in the
                // room next door (a flat's rooms 3 m across, each lit through the wall from the next one's referee probe).
                if (Covered(put, spacing, settings.LevelGap, at, geometry))
                    continue;
                if (RefereeProbes(problem, air, geometry, settings, candidates, problem.receiver.zone != zone))
                    File(put, spacing, at);
            }
            return candidates.Count - before;
        }

        // An outside place gets the column's pair, low and high over its floor, so the hull reaches over its own height; a
        // leaking place one probe at the place itself, its own height (Codex P2s on PR 969). Whether any was put.
        // room: the place is a room's, in no air of the open ground: the geometry and the Exclude areas judge the spot.
        private static bool RefereeProbes((ProbeReceiver receiver, bool inside, float leak, int wall) problem, ProbeAirField air, ProbeGeometryIndex geometry,
            ProbeOutdoorSettings settings, List<ProbeCandidate> candidates, bool room)
        {
            var at = problem.receiver.position;
            if (problem.inside)
                return RefereeProbe(problem, air, geometry, settings, candidates, (at.y, ProbeCandidatePurpose.OutdoorLow), room);
            float low = HeightFor(air, settings, at, settings.LowHeight);
            float high = HeightFor(air, settings, at, settings.HighHeight);
            bool placed = RefereeProbe(problem, air, geometry, settings, candidates, (low, ProbeCandidatePurpose.OutdoorLow));
            // Under a ceiling too low for two, the one probe stands for both.
            if (high - low > .3f)
                placed |= RefereeProbe(problem, air, geometry, settings, candidates, (high, ProbeCandidatePurpose.OutdoorHigh));
            return placed;
        }

        // The measure's heavy problem places of a zone's player: outside the probes first, then by the leak, worst first; then
        // a room's player places with a heavy leak, worst first.
        private static List<(ProbeReceiver receiver, bool inside, float leak, int wall)> Heavy(ProbeQualityReport quality, ProbeOutdoorSettings settings, string zone) =>
            quality.Problems.Where(problem => !problem.receiver.IsObject && (problem.receiver.zone == zone
                    ? !problem.inside || problem.leak > settings.HeavyLeak
                    : problem.receiver.zone != null && problem.inside && problem.leak > settings.HeavyLeak))
                .OrderBy(problem => problem.receiver.zone == zone ? 0 : 1).ThenBy(problem => problem.inside ? 1 : 0).ThenByDescending(problem => problem.leak)
                .ThenBy(problem => problem.receiver.position.x).ThenBy(problem => problem.receiver.position.z).ToList();

        // One referee's probe over the problem place at a height; false where the spot is excluded or in a surface.
        private static bool RefereeProbe((ProbeReceiver receiver, bool inside, float leak, int wall) problem, ProbeAirField air, ProbeGeometryIndex geometry,
            ProbeOutdoorSettings settings, List<ProbeCandidate> candidates, (float y, ProbeCandidatePurpose purpose) at, bool room = false)
        {
            var place = problem.receiver.position;
            var position = new Vector3(place.x, at.y, place.z);
            if (!FreeTowards(geometry, settings, ref position, place.y)
                || (room ? air.Surface.InExcludedArea(position) : air.Surface.InExcluded(position))
                || Taken(candidates, position) || Tried(candidates, problem.receiver, position))
                return false;
            candidates.Add(new ProbeCandidate
            {
                position = position, found = place, status = ProbeCandidateStatus.Accepted, purpose = at.purpose,
                reason = RefereePrefix + RefereeReason(problem.receiver.zone, problem.inside, room),
                check = problem.inside ? $"Light from behind a wall: {problem.leak:0.##} of the place's light" : "The place stood outside the probes",
            });
            return true;
        }

        // Two referee's probes closer than this are one: a later round finds the place its probe could not help.
        private const float RefereeSame = .1f;

        private const string TakenBackPrefix = "Taken back: ";

        // Whether the probe was tried and taken back (TakeBackHarm).
        internal static bool IsTakenBack(ProbeCandidate probe) => probe.status == ProbeCandidateStatus.Rejected && probe.check != null
            && probe.check.StartsWith(TakenBackPrefix, StringComparison.Ordinal);

        // Whether an accepted probe stands at the spot already.
        private static bool Taken(List<ProbeCandidate> candidates, Vector3 spot) =>
            candidates.Exists(other => other.status == ProbeCandidateStatus.Accepted && (other.position - spot).sqrMagnitude < RefereeSame * RefereeSame);

        // Whether a probe was put for this place or object within `reach` of the spot and taken back: a later round would only
        // put it and take it back again. A player's place has one spot, its own, however far off a collider its probe was
        // moved since (no reach); an object's probe may do further round it what it did not here. Two of them can share a point
        // (ProbeReceiver.SamePlace): what did not help one says nothing of the other.
        private static bool Tried(List<ProbeCandidate> candidates, ProbeReceiver place, Vector3 spot, float reach = float.PositiveInfinity) =>
            candidates.Exists(other => IsTakenBack(other) && other.objectName == place.name && other.objectKey == place.key
                && (other.found - place.position).sqrMagnitude < 1e-6f && (other.position - spot).sqrMagnitude < reach * reach);

        // The first free height from the spot's own towards the place's: a low probe under the water of a shore, whose surface
        // faces up, stands over it, still under the player's middle (refused, the place kept its high probe alone and stayed
        // outside: places along the shore of a real level, 2026-12-23).
        internal static bool FreeTowards(ProbeGeometryIndex geometry, ProbeOutdoorSettings settings, ref Vector3 position, float height)
        {
            if (geometry == null)
                return true;
            const float step = .05f;
            int steps = Mathf.CeilToInt(Mathf.Abs(height - position.y) / step - 1e-3f);
            float from = position.y;
            for (int i = 0; i <= steps; i++)
            {
                position.y = Mathf.MoveTowards(from, height, i * step);
                if (geometry.IsFree(position, settings.MinClearance))
                    return true;
            }
            return false;
        }

        private static string RefereeReason(string zone, bool inside, bool room)
        {
            if (room)
                return $"the place of {zone} took light from behind a wall";
            return inside ? "the place took light from behind a wall" : "the place was outside the probes";
        }

        // The height of a probe over a place: its cell of air at that height over the floor where the air holds one, else the
        // height over the place's own floor under its ceiling (a column the air was not read on); the place's own with no floor.
        // The place's floor is the span holding it, not the floor nearest its height: under a low platform that is the
        // platform's top (Codex P2 on PR 969).
        private static float HeightFor(ProbeAirField air, ProbeOutdoorSettings settings, Vector3 at, float height)
        {
            int span = air.Surface.SpanHolding(at);
            if (span < 0)
                span = air.Surface.SpanAt(at, settings.HighHeight + 1f);
            if (span < 0)
                return at.y;
            var floor = air.Surface.Spans[span];
            int cell = air.CellAt(span, floor.floor + height);
            if (cell >= 0)
                return air.Centers[cell].y;
            return Mathf.Max(floor.floor + .1f, Mathf.Min(floor.floor + height, floor.ceiling - .1f));
        }

        internal static string RefereeNote(ProbeQualityReport quality, int added, ProbeOutdoorSettings settings, int takenBack = 0)
        {
            if (quality == null)
                return "The referee: the set was not measured.";
            return $"The referee: the set as the structure placed it, {quality.PlayersOutside} player places outside the probes and {quality.PlayersLeaking} with light "
                + $"from behind a wall; heavy ones (outside, or over {settings.HeavyLeak:0.##} of the light through a wall, the rooms' places too) got {added} probes at their places"
                + (takenBack > 0 ? $", {takenBack} of them taken back for lighting other places through a wall." : ".");
        }

        // The referee's probes that do more harm than good to the places around them, by how much light each moves. A player
        // place whose light from behind a wall grew by more than the measure's threshold counts against each referee's probe
        // its blend reads through a wall (a vertex of its tetrahedron behind one, not a probe that only stands near: a new
        // probe also turns the tetrahedra around it), by the probe's weight there, at most the growth. A place that came
        // inside the probes, or whose light from behind a wall fell by more than the threshold, counts for each probe its
        // blend reads in the open the same way: by its weight, at most the gain. One the blend does not read did nothing for
        // the place, however near it stands: without it the place's tetrahedron is the same. A place's error is its share of
        // light from behind a wall squared (Moved), so what is moved weighs by how bad the place is: one at .7 of its light is
        // plain to see, ten at .15 hardly; a place brought from .2 to .45
        // outweighs three from .2 to .1. A probe with more against it than for it is rejected (a probe that keeps a
        // street's places from a room's light may light a place in that room: both count). A place missing from a measure
        // stood inside with no more than the threshold from behind a wall.
        // `mustHelp`: the probes among them put for no place of the measure (a pair through a wall, ProbeWallPairs) or for a group (LeakGroups), which
        // stay only where a place counts for them: one that changed no place's light is a probe nobody would see the
        // difference of. `reads`: the probes a place's blend takes in the set of `after`, with their weights
        // (ProbeQuality.Prepared.Reads). `objects`: the objects lit by the probes count as the player's places do. The count.
        internal static int TakeBackHarm(ProbeQualityReport before, ProbeQualityReport after, List<ProbeCandidate> added,
            Func<Vector3, List<(Vector3 probe, float weight)>> reads, ProbeGeometryIndex geometry, ProbeSourceFilter barrier, CancellationToken cancel = default, ICollection<ProbeCandidate> mustHelp = null,
            bool objects = false)
        {
            if (before == null || after == null || added.Count == 0)
                return 0;
            var at = new Dictionary<Vector3, ProbeCandidate>(ExactVector3Comparer.Instance);
            foreach (var probe in added.Where(probe => probe.status == ProbeCandidateStatus.Accepted))
                at[probe.position] = probe;
            var was = Leaks(before, objects);
            float threshold = new ProbeLayoutSettings().LeakThreshold;
            var score = new Dictionary<ProbeCandidate, Harm>();
            var now = new Dictionary<ProbeReceiver, (bool inside, float leak)>(ProbeReceiver.SamePlace.Instance);
            int i = 0;
            foreach (var (receiver, inside, leak, _) in after.Problems)
            {
                if ((i++ & 0xFF) == 0)
                    cancel.ThrowIfCancellationRequested();
                if (receiver.IsObject && !objects)
                    continue;
                now[receiver] = (inside, leak);
                float oldLeak = was.TryGetValue(receiver, out var old) ? (old.inside ? old.leak : 1f) : Slight(before, receiver);
                if (inside && leak > oldLeak + threshold && after.Behind.TryGetValue(receiver, out var behind))
                    Blame(receiver, behind, at, score, oldLeak, leak);
            }
            foreach (var (receiver, (inside, leak)) in was)
            {
                if ((i++ & 0xFF) == 0)
                    cancel.ThrowIfCancellationRequested();
                bool isThere = now.TryGetValue(receiver, out var current);
                float newLeak = isThere ? current.leak : Slight(after, receiver);
                if (!inside && (!isThere || current.inside))
                    Credit(receiver, reads(receiver.position), at, geometry, barrier, score, 1f, newLeak);
                else if (inside && (!isThere || current.leak < leak - threshold))
                    Credit(receiver, reads(receiver.position), at, geometry, barrier, score, leak, newLeak);
            }
            int count = 0;
            foreach (var entry in score.Where(entry => entry.Value.against > entry.Value.forIt))
            {
                var harm = entry.Value;
                ProbeCandidateGenerator.Reject(entry.Key, $"{TakenBackPrefix}it lit {harm.places} places through a wall (the worst at "
                    + $"{harm.worst.position:F2}, {harm.from:0.00} → {harm.to:0.00} of its light) and did more harm than good: {harm.against:0.000} against {harm.forIt:0.000}");
                count++;
            }
            if (mustHelp != null)
                foreach (var probe in mustHelp.Where(probe => probe.status == ProbeCandidateStatus.Accepted && (!score.TryGetValue(probe, out var harm) || !(harm.forIt > 0f))))
                {
                    ProbeCandidateGenerator.Reject(probe, TakenBackPrefix + "no place's light changed with it");
                    count++;
                }
            return count;
        }

        // What a probe of a weight in a place's blend did to the place's error (its share of light from behind a wall squared; a
        // place outside the probes is all wrong, 1) where the share went from one to the other: at most the whole change.
        private static float Moved(float weight, float from, float to) => Mathf.Min(weight, Mathf.Abs(to - from)) * (from + to);

        // What a referee's probe did to the places: the error it moved against them and for them.
        private struct Harm
        {
            public float against, forIt;
            public int places;
            public ProbeReceiver worst;
            public float from, to;
        }

        // A measure's player places that are problems, by position: inside the probes or not, the light from behind a wall.
        private static Dictionary<ProbeReceiver, (bool inside, float leak)> Leaks(ProbeQualityReport quality, bool objects)
        {
            var leaks = new Dictionary<ProbeReceiver, (bool inside, float leak)>(ProbeReceiver.SamePlace.Instance);
            foreach (var problem in quality.Problems.Where(problem => objects || !problem.receiver.IsObject))
                leaks[problem.receiver] = (problem.inside, problem.leak);
            return leaks;
        }

        // The light from behind a wall of a receiver that is no problem of a measure.
        private static float Slight(ProbeQualityReport quality, ProbeReceiver receiver) => quality.Slight.TryGetValue(receiver, out float leak) ? leak : 0f;

        // A place that got worse, against the referee's probes its blend reads through a wall, those put for another place:
        // each by its weight there, at most the growth.
        private static void Blame(ProbeReceiver receiver, List<(Vector3 probe, float weight)> behind, Dictionary<Vector3, ProbeCandidate> at,
            Dictionary<ProbeCandidate, Harm> score, float from, float to)
        {
            foreach (var (position, weight) in behind)
            {
                if (!at.TryGetValue(position, out var probe) || PutFor(probe, receiver))
                    continue;
                score.TryGetValue(probe, out var harm);
                harm.against += Moved(weight, from, to);
                harm.places++;
                if (harm.worst == null || to - from > harm.to - harm.from)
                    (harm.worst, harm.from, harm.to) = (receiver, from, to);
                score[probe] = harm;
            }
        }

        // Whether the probe was put for this player's place: at the place itself, so no wall is asked for between them. An
        // object's probe stands beside it, and two objects can share the point it was put for: those go by what they see.
        private static bool PutFor(ProbeCandidate probe, ProbeReceiver receiver) =>
            !receiver.IsObject && (probe.found - receiver.position).sqrMagnitude < 1e-6f;

        // A place that got better, for the referee's probes its blend reads and it sees in the open, or that were put for it:
        // each by its weight there, at most the gain.
        private static void Credit(ProbeReceiver receiver, List<(Vector3 probe, float weight)> read, Dictionary<Vector3, ProbeCandidate> at,
            ProbeGeometryIndex geometry, ProbeSourceFilter barrier, Dictionary<ProbeCandidate, Harm> score, float from, float to)
        {
            var place = receiver.position;
            foreach (var (position, weight) in read)
            {
                if (!at.TryGetValue(position, out var probe))
                    continue;
                if (!PutFor(probe, receiver) && geometry != null && ProbeQuality.Wall(geometry, barrier, place, position, receiver.own, out _))
                    continue;
                score.TryGetValue(probe, out var harm);
                harm.forIt += Moved(weight, from, to);
                score[probe] = harm;
            }
        }

        private static void Note(Outcome outcome, ProbeStructurePlacementSettings structure)
        {
            var accepted = outcome.Candidates.Where(candidate => candidate.status == ProbeCandidateStatus.Accepted).ToList();
            var byRole = accepted.GroupBy(candidate => ProbeRoles.Outdoor(candidate)).OrderBy(group => group.Key)
                .Select(group => $"{group.Key} {group.Count()}");
            string fill = structure.FillSpacing > 0f
                ? $"the large volumes' support (no probe further than {structure.FillSpacing:0.#} m within one light): {outcome.Fill}"
                : "the large volumes' support off";
            string volumes = "the shadows' volumes off";
            if (structure.PenumbraSpacing > 0f)
            {
                volumes = $"at the shadows' volumes (top, foot, along the penumbra every {structure.PenumbraSpacing:0.#} m";
                if (structure.ShadowHighSpacing > structure.PenumbraSpacing)
                    volumes += $", every {structure.ShadowHighSpacing:0.#} m above {structure.ShadowHigh:0.#} m over the floor";
                volumes += $"): {outcome.ShadowVolumes}";
            }
            outcome.Notes.Add($"Structure placement: {outcome.Sites.Count:N0} vertices of the air's outlines in the low and the high layer, "
                + $"{accepted.Count:N0} probes chosen by weight ({string.Join(", ", byRole)}); {fill}; {volumes}.");
            outcome.Notes.Add($"The last pass: {outcome.Moved} probes moved inside their own light past its edge or off a surface (within {structure.RefineReach:0.#} m), "
                + $"{outcome.Merged} merged into a heavier one of their light closer than {structure.MergeDistance:0.#} m, {outcome.NoRoom} with no free place left out.");
        }
    }
}
