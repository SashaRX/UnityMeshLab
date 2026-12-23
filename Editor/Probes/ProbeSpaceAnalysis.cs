using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    [Flags]
    internal enum ProbeCellStates : byte
    {
        Free = 1,
        Leak = 2,
        Standing = 4,
        ReachableStanding = 8,
        Reachable = 16,
        Portal = 32,
        Covered = 64,
        Sealed = 128,
    }

    // Player pose for reachability (spec §4.2). Defaults are a first-person character: prone, crouching, standing.
    internal sealed class ProbeSpaceSettings
    {
        public float CellSize = .05f;
        public float PoseRadius = .2f;
        public float PoseHeight = .5f;
        public float StepHeight = .3f;
        public float SeedHeight = 1f;
        // Cracks in the architecture up to this width (e.g. under a threshold between two room modules) are sealed for leak
        // detection; wider openings stay leaks.
        public float SealGap = .3f;
        // Clusters of an opening's cells in one wall plane at most this far apart are one opening (JoinOpenings): a post in a
        // doorway, a lintel under a vent, shelves in a jamb.
        public float OpeningJoinGap = 1f;
        public long MaxCells = 40_000_000;
        public int LeakSamples = 64;

        public ProbeSpaceSettings WithCell(float cellSize)
        {
            var copy = (ProbeSpaceSettings)MemberwiseClone();
            copy.CellSize = cellSize;
            return copy;
        }

        public static ProbeSpaceSettings Prone() => new ProbeSpaceSettings { PoseRadius = .2f, PoseHeight = .5f };
        public static ProbeSpaceSettings Crouch() => new ProbeSpaceSettings { PoseRadius = .45f, PoseHeight = 1.36f };
        public static ProbeSpaceSettings Stand() => new ProbeSpaceSettings { PoseRadius = .45f, PoseHeight = 1.7f };
    }

    // Where the player gets to in the scene, as the read of the player's space found it (ProbeRun.PlayerSpace: the floors
    // reached from the NavMesh by walking, stepping and climbing): a point on each such floor, a column of that read apart.
    // A room's analysis starts its walk only where the player gets to: a locked stall beside an open one, a ledge of a facade
    // and a garage behind a shut door hold places to stand that nobody comes to.
    internal sealed class ProbeEnteredFloors
    {
        public Vector3[] Floors;
        // The side of a column of the read: the floor one point stands for is Spacing × Spacing.
        public float Spacing;
        // The pose the read walked with. A room analysed with a lower or a thinner pose (prone, under a pipe the read's pose
        // does not pass) holds places that read never reached: its walk then starts as without the read (Tells).
        public float PoseHeight, PoseRadius;
        // The rooms nobody named: read from the scene's structure alone (ProbeAreaScope.StructureRooms). One of them the
        // player gets nowhere in is not walked (a facade's ledge, a shut garage). A room the level names is a room by that
        // word: where the read reaches no part of it (a basement behind a door the read does not open), its walk starts as
        // without the read.
        public HashSet<string> Guessed = new HashSet<string>();

        // Whether the read says where a pose of this size gets to: it walked with one no taller and no wider.
        public bool Tells(ProbeSpaceSettings settings) => PoseHeight <= settings.PoseHeight + .001f && PoseRadius <= settings.PoseRadius + .001f;

        // None where the read had no floor to start from and took every floor as reached: it says nothing then.
        public static ProbeEnteredFloors Of(ProbeOutdoorSurface surface, ProbeOutdoorSettings settings)
        {
            if (surface == null || settings == null || !surface.Seeded || surface.Spans == null)
                return null;
            var floors = new List<Vector3>();
            for (int column = 0; column + 1 < surface.Start.Length; column++)
            {
                var foot = surface.ColumnCenter(column);
                for (int i = surface.Start[column]; i < surface.Start[column + 1]; i++)
                    if (surface.Spans[i].reachable)
                        floors.Add(new Vector3(foot.x, surface.Spans[i].floor, foot.z));
            }
            return new ProbeEnteredFloors { Floors = floors.ToArray(), Spacing = surface.ColumnSize, PoseHeight = settings.PoseHeight, PoseRadius = settings.AgentRadius };
        }
    }

    [Serializable]
    internal sealed class ProbeSpaceZone
    {
        public string name;
        public bool selected;
        public Bounds bounds;
        public bool hasFreeSeed;
        // The room stands on the ground: under its roof there is no floor of its own, and the air over what is there (the
        // street's asphalt, a slab filed with the props) is taken as its own (GroundUnderRoofs).
        public bool onGround;
        public bool hasReachSeed;
        public int freeCells;
        public int reachableCells;
        public int standingCells;
        public int leakCells;
        // The player stands nowhere in it (no collider to stand on, or no room for the pose: a stall, a locked garage) and its
        // enclosed air was taken as its volume instead (OpenClosedRooms); its floor found on furniture when no architecture holds it.
        public bool closedToPlayer;
        public bool floorOnFurniture;
    }

    // Connected unenclosed cells: one opening in the geometry (missing glass, hole in a ceiling, gap between modules).
    [Serializable]
    internal sealed class ProbeSpaceLeak
    {
        public Bounds bounds;
        public int cells;
        public string zone;
        // A flat vertical leak in a wall plane: an opening to the outside or to a part of the scene that is off (a window
        // without glass, a balcony door, a doorway to a disabled staircase), not a hole in a model.
        public bool opening;
        public bool window;
        // Found by its glass (ProbeSpaceAnalysis.Glazed), not by a leak: a window with glass stops the flood.
        public bool glazed;
        // Towards the room, the room's zone and its floor height in front of the opening; the opening in its wall plane.
        public Vector3 inward;
        public int roomZone = -1;
        public float floor;
        public Vector3 center;
        public Vector3 along;
        public float width;
        public float bottom;
        public float top;
    }

    [Serializable]
    internal sealed class ProbeSpacePortal
    {
        public int zoneA;
        public int zoneB;
        // In the grid's axes: a turned opening's world box also takes in cells beside it.
        public Bounds localBounds;
        public Bounds bounds;
        public int cells;

        // Portals between the same rooms can be different doors. Allow one grid cell of positional tolerance.
        public bool MatchesOpening(ProbeSpacePortal other, float cellSize)
        {
            if (!((zoneA == other.zoneA && zoneB == other.zoneB) || (zoneA == other.zoneB && zoneB == other.zoneA)))
                return false;
            var expanded = bounds;
            expanded.Expand(cellSize * 2f);
            return expanded.Intersects(other.bounds);
        }
    }

    // Stage 2: free space (§4.1), reachable volume and portals (§4.2) on a voxel grid built from a geometry snapshot.
    // Pure data in, pure data out: runs on a worker, never touches Unity objects.
    internal sealed class ProbeSpaceAnalysis
    {
        // Zone value of a cell: index into Zones, or one of these.
        public const short NoFloor = -2;
        public const short FloorWithoutZone = -1;

        private static readonly int[] HorizontalX = { 1, -1, 0, 0 };
        private static readonly int[] HorizontalZ = { 0, 0, 1, -1 };

        private ProbeSpaceAnalysis(ProbeVoxelGrid grid, List<ProbeSpaceZone> zones)
        {
            Grid = grid;
            Zones = zones;
            State = new byte[grid.Count];
            ZoneBelow = new short[grid.Count];
            ReachZone = new short[grid.Count];
            Collision = new byte[grid.Count];
            Array.Fill(ReachZone, NoFloor);
        }

        // The floors the player gets to, where the scene's player space was read before the rooms; null where it was not.
        private ProbeEnteredFloors _entered;

        public ProbeVoxelGrid Grid { get; }
        public List<ProbeSpaceZone> Zones { get; }
        public byte[] State { get; }
        // Zone of the nearest Architecture cell below (the local floor), NoFloor when there is none.
        public short[] ZoneBelow { get; }
        // Zone of the standing cell a reachable cell was reached from: where the player stands, not what lies under the cell.
        public short[] ReachZone { get; }
        // 1 where a collider the player collides with touches the cell. Standing and walking use this, not the visible geometry.
        public byte[] Collision { get; }
        public List<ProbeSpacePortal> Portals { get; } = new List<ProbeSpacePortal>();
        // Openings in the architecture between zones, regardless of door leaves, furniture and colliders. One without a matching
        // portal in Portals is an opening closed for the player (a door leaf or a collider).
        public List<ProbeSpacePortal> ShellPortals { get; } = new List<ProbeSpacePortal>();
        // Openings in the architecture from a selected zone into covered floor filed under no zone (a wing without rooms, a
        // stairwell left out): the light comes from there, but nothing there is calculated. zoneB is FloorWithoutZone. A strip
        // of such floor between two rooms (a threshold of its own) is not one: the space behind has to be MinUnzonedArea in plan.
        public List<ProbeSpacePortal> Exits { get; } = new List<ProbeSpacePortal>();
        public const float MinUnzonedArea = 2f;
        // Space enclosed by the architecture alone, flooded from the same seeds; it passes door leaves and furniture.
        public bool[] Shell { get; private set; }
        public List<Vector3> LeakSamples { get; } = new List<Vector3>();
        public List<ProbeSpaceLeak> Leaks { get; } = new List<ProbeSpaceLeak>();
        // Windows with glass in the walls of the analysed rooms (opening and glazed set).
        public List<ProbeSpaceLeak> Glazed { get; } = new List<ProbeSpaceLeak>();
        public int LeakCells { get; private set; }
        public int TruncatedCells { get; private set; }
        public Dictionary<string, double> Timings { get; } = new Dictionary<string, double>();

        public bool Has(int index, ProbeCellStates state) => (State[index] & (byte)state) != 0;

        // triangles/sources: visible geometry (free space, leaks, offsets); colliders: what stops the player (standing and walking).
        public static ProbeSpaceAnalysis Run(ProbeTriangle[] triangles, IReadOnlyList<ProbeGeometrySource> sources, ProbeTriangle[] colliders, ICollection<string> selectedZones,
            Bounds region, ProbeSpaceSettings settings, CancellationToken cancel, Action<string> progress = null, ProbeEnteredFloors entered = null)
        {
            var watch = Stopwatch.StartNew();
            var zoneNames = sources.Where(source => source.kind == ProbeGeometryClass.Architecture && source.area != null)
                .Select(source => source.area).Distinct().OrderBy(name => name, StringComparer.Ordinal).ToList();
            var zones = zoneNames.Select(name => new ProbeSpaceZone { name = name, selected = selectedZones.Contains(name) }).ToList();
            var missing = selectedZones.Where(name => !zoneNames.Contains(name)).ToList();
            if (missing.Count > 0)
                throw new InvalidOperationException("No architecture found for selected zones: " + string.Join(", ", missing)
                    + ". No piece under the room is in a shell container of the Scene Rules or at least "
                    + ProbeGeometrySnapshot.ShellMinSize.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)
                    + " m long and static, and the pieces round it do not make its box: give the room its walls in the Scene Rules or an area.");

            var zoneIndex = zoneNames.Select((name, i) => (name, i)).ToDictionary(pair => pair.name, pair => (short)pair.i);
            var sourceZones = sources.Select(source => source.area != null && zoneIndex.TryGetValue(source.area, out short zone) ? zone : ProbeVoxelGrid.NoArea).ToList();
            ComputeZoneBounds(triangles, sourceZones, zones);

            var analysis = new ProbeSpaceAnalysis(AlignedGrid(triangles, sourceZones, zones, region, settings), zones) { _progress = progress, _entered = entered };
            analysis.Lap("Grid", watch);
            ProbeVoxelizer.Rasterize(analysis.Grid, triangles, sources, sourceZones, cancel);
            ProbeVoxelizer.RasterizeMask(analysis.Grid, colliders, analysis.Collision, cancel);
            analysis.Lap("Rasterisation", watch);
            analysis.SealCracks(settings, cancel);
            analysis.Lap("Closing gaps", watch);
            analysis.AttributeColumns(cancel);
            analysis.CoverWallGaps(cancel);
            analysis.GroundUnderRoofs(cancel);
            analysis.Lap("Columns", watch);
            analysis.FloodFree(settings, cancel);
            analysis.ReclaimSealed(cancel);
            analysis.GroupLeaks(cancel);
            analysis.FindGlazedOpenings(cancel);
            analysis.Lap("Free space", watch);
            var distance = analysis.Distance(index => analysis.Collision[index] != 0, false, cancel);
            analysis.Lap("Distances", watch);
            analysis.MarkStanding(distance, settings, cancel);
            analysis.FloodReachable(settings, cancel);
            analysis.ReachAir(settings, cancel);
            analysis.OpenClosedRooms(cancel);
            analysis.FaceOpeningsToThePlayer(cancel);
            analysis.Lap("Reachable volume", watch);
            analysis.FindPortals(settings, cancel);
            analysis.CountZones();
            analysis.Lap("Portals", watch);
            return analysis;
        }

        // The walls' directions modulo 90° are filed in this many bins (a quarter of a degree each), and a room's main
        // direction gathers the walls within this many bins of it either way (5°).
        private const int WallBins = 360;
        private const int WallSpread = 20;

        // The main direction of the walls filed by direction (four times the angle, sums of area by sine and cosine): the
        // mean of the window of bins holding the most area, the first such window where two hold as much.
        private static double MainDirection(double[] sin, double[] cos, double[] area)
        {
            int bins = area.Length;
            double window = 0d;
            for (int i = -WallSpread; i <= WallSpread; i++)
                window += area[(i + bins) % bins];
            int best = 0;
            double most = window;
            for (int centre = 1; centre < bins; centre++)
            {
                window += area[(centre + WallSpread) % bins] - area[(centre - WallSpread - 1 + bins) % bins];
                // Over the rounding of the sums: an equal window further on does not take the place of the first.
                if (window > most * (1d + 1e-9) + 1e-9)
                {
                    most = window;
                    best = centre;
                }
            }
            double s = 0d, c = 0d;
            for (int i = -WallSpread; i <= WallSpread; i++)
            {
                int bin = (best + i + bins) % bins;
                s += sin[bin];
                c += cos[bin];
            }
            return Math.Atan2(s, c);
        }

        // The grid turned to the walls of the selected zones and its lattice anchored at their corner, so the same room turned
        // in the world gives the same cells relative to its walls (and the same probes up to the turn). The wall direction is
        // the room's main one, modulo 90°: the direction the most wall area stands within WallSpread of, and the area-weighted
        // mean of the horizontal normals of those faces. Walls at another angle (a flight of stairs across the room, a
        // partition aslant) do not pull the grid off the room's own walls to an angle between the two.
        private static ProbeVoxelGrid AlignedGrid(ProbeTriangle[] triangles, List<short> sourceZones, List<ProbeSpaceZone> zones, Bounds region, ProbeSpaceSettings settings)
        {
            var sin = new double[WallBins];
            var cos = new double[WallBins];
            var area = new double[WallBins];
            foreach (var triangle in triangles)
            {
                short zone = sourceZones[triangle.source];
                if (!triangle.architecture || zone < 0 || !zones[zone].selected || Mathf.Abs(triangle.normal.y) > .3f)
                    continue;
                double angle = 4d * Math.Atan2(triangle.normal.z, triangle.normal.x);
                // The direction modulo 90° as a bin of the full turn that four times the angle makes.
                double turns = (angle + Math.PI) / (2d * Math.PI);
                int bin = Math.Min(WallBins - 1, Math.Max(0, (int)Math.Floor((turns - Math.Floor(turns)) * WallBins)));
                sin[bin] += triangle.Area * Math.Sin(angle);
                cos[bin] += triangle.Area * Math.Cos(angle);
                area[bin] += triangle.Area;
            }
            float turn = (float)(MainDirection(sin, cos, area) / 4d * (180d / Math.PI));
            // Unity's yaw turns +x towards -z; the wall normal at `turn` degrees from +x towards +z is the grid's +x.
            // Under half a degree the walls are taken as axis-aligned: their mean angle is noisy by tenths of a degree.
            var rotation = Mathf.Abs(turn) < .5f ? Quaternion.identity : Quaternion.Euler(0f, -turn, 0f);
            var inverse = Quaternion.Inverse(rotation);

            var min = Vector3.positiveInfinity;
            var max = Vector3.negativeInfinity;
            for (int i = 0; i < 8; i++)
            {
                var corner = new Vector3((i & 1) == 0 ? region.min.x : region.max.x, (i & 2) == 0 ? region.min.y : region.max.y, (i & 4) == 0 ? region.min.z : region.max.z);
                var local = inverse * corner;
                min = Vector3.Min(min, local);
                max = Vector3.Max(max, local);
            }
            var anchor = Vector3.positiveInfinity;
            foreach (var triangle in triangles)
            {
                short zone = sourceZones[triangle.source];
                if (!triangle.architecture || zone < 0 || !zones[zone].selected)
                    continue;
                anchor = Vector3.Min(anchor, Vector3.Min(inverse * triangle.a, Vector3.Min(inverse * triangle.b, inverse * triangle.c)));
            }
            if (!float.IsPositiveInfinity(anchor.x))
            {
                float cell = settings.CellSize;
                for (int axis = 0; axis < 3; axis++)
                    min[axis] = anchor[axis] - Mathf.Ceil((anchor[axis] - min[axis]) / cell - 1e-4f) * cell;
            }
            var bounds = new Bounds();
            bounds.SetMinMax(min, max);
            return new ProbeVoxelGrid(bounds, rotation, settings.CellSize, settings.MaxCells, float.IsPositiveInfinity(anchor.x) ? null : anchor);
        }

        // Called on the worker after each stage (for the window's progress line).
        private Action<string> _progress;

        private void Lap(string name, Stopwatch watch)
        {
            _progress?.Invoke(name);
            Timings[name] = watch.Elapsed.TotalSeconds;
            watch.Restart();
        }

        private static void ComputeZoneBounds(ProbeTriangle[] triangles, List<short> sourceZones, List<ProbeSpaceZone> zones)
        {
            var started = new bool[zones.Count];
            foreach (var triangle in triangles)
            {
                short zone = sourceZones[triangle.source];
                if (zone < 0 || !triangle.architecture)
                    continue;
                var box = triangle.Bounds;
                if (!started[zone])
                {
                    zones[zone].bounds = new Bounds(box.Center, box.Size);
                    started[zone] = true;
                }
                else
                {
                    zones[zone].bounds.Encapsulate(new Bounds(box.Center, box.Size));
                }
            }
        }

        // Architecture or a sealed crack in it.
        private bool IsShell(int index) => (Grid.Solid[index] & (byte)ProbeGeometryClass.Architecture) != 0 || Has(index, ProbeCellStates.Sealed);

        // Solid geometry or a sealed crack that was not reclaimed as free space.
        public bool Blocked(int index) => Grid.Solid[index] != 0 || (Has(index, ProbeCellStates.Sealed) && !Has(index, ProbeCellStates.Free));

        // Morphological closing of the Architecture cells by half the seal gap: empty cells it fills are Sealed.
        // Furniture is not closed, so a narrow gap behind a wardrobe stays free space.
        private void SealCracks(ProbeSpaceSettings settings, CancellationToken cancel)
        {
            var grid = Grid;
            float radius = settings.SealGap * .5f / grid.CellSize;
            float radiusSquared = radius * radius;
            if (radius < 1f)
                return;
            var toArchitecture = Distance(index => (grid.Solid[index] & (byte)ProbeGeometryClass.Architecture) != 0, true, cancel);
            var toOutsideDilation = Distance(index => toArchitecture[index] > radiusSquared, true, cancel);
            for (int index = 0; index < grid.Count; index++)
            {
                if (grid.Solid[index] == 0 && toArchitecture[index] <= radiusSquared && toOutsideDilation[index] > radiusSquared)
                    State[index] |= (byte)ProbeCellStates.Sealed;
            }
        }

        // Closing also rounds the inner edges and corners of rooms. Sealed cells with a real zone floor below and cover above that touch
        // free space go back to free space; what stays sealed are the plugs in floor cracks (no floor under them) and ceiling cracks
        // (no cover over them).
        private void ReclaimSealed(CancellationToken cancel)
        {
            var grid = Grid;
            var queue = new Queue<int>();
            for (int index = 0; index < grid.Count; index++)
            {
                if (Has(index, ProbeCellStates.Free) && !Has(index, ProbeCellStates.Leak))
                    queue.Enqueue(index);
            }

            int processed = 0;
            while (queue.Count > 0)
            {
                if (++processed % 65536 == 0)
                    cancel.ThrowIfCancellationRequested();
                int index = queue.Dequeue();
                grid.Coordinates(index, out int x, out int y, out int z);
                Visit(x + 1, y, z); Visit(x - 1, y, z);
                Visit(x, y + 1, z); Visit(x, y - 1, z);
                Visit(x, y, z + 1); Visit(x, y, z - 1);
            }

            void Visit(int x, int y, int z)
            {
                if (x < 0 || y < 0 || z < 0 || x >= grid.SizeX || y >= grid.SizeY || z >= grid.SizeZ)
                    return;
                int index = grid.Index(x, y, z);
                if (!Has(index, ProbeCellStates.Sealed) || Has(index, ProbeCellStates.Free) || !Has(index, ProbeCellStates.Covered) || ZoneBelow[index] < 0)
                    return;
                State[index] |= (byte)ProbeCellStates.Free;
                queue.Enqueue(index);
            }
        }

        // Per column: Covered = some Architecture above; ZoneBelow = zone of the nearest Architecture below.
        private void AttributeColumns(CancellationToken cancel)
        {
            var grid = Grid;
            int stride = grid.LayerStride;
            Parallel.For(0, stride, new ParallelOptions { CancellationToken = cancel }, column =>
            {
                bool covered = false;
                for (int y = grid.SizeY - 1; y >= 0; y--)
                {
                    int index = column + y * stride;
                    if (covered && (grid.Solid[index] & (byte)ProbeGeometryClass.Architecture) == 0)
                        State[index] |= (byte)ProbeCellStates.Covered;
                    if (IsShell(index))
                        covered = true;
                }

                short below = NoFloor;
                for (int y = 0; y < grid.SizeY; y++)
                {
                    int index = column + y * stride;
                    // A sealed crack or zone-less architecture keeps the zone of the real floor under it, if any.
                    if (IsShell(index))
                        below = grid.Area[index] >= 0 ? grid.Area[index] : below >= 0 ? below : FloorWithoutZone;
                    ZoneBelow[index] = below;
                }
            });
        }

        // A doorway cut through a wall up to the ceiling has no lintel, and where each room's ceiling ends at its face of the wall
        // nothing covers the wall's thickness in the doorway: a strip of open sky a wall thick between two rooms. Each room's
        // flood stopped at it, so a door between two rooms was an opening to the outside for both and never a portal. A strip
        // of air with no cover, no wider than WallGap, with covered air of two rooms at its ends along an axis of the grid is
        // covered: the gap is the wall's, not the sky's. A window's reveal has the open air at one end and stays as it is, and
        // so does a doorway with one room on both sides (the door to a room's own gallery): portals stand between rooms, and
        // covered it would be neither a portal nor an opening.
        internal const float WallGap = .5f;

        private void CoverWallGaps(CancellationToken cancel)
        {
            var grid = Grid;
            int widest = Mathf.CeilToInt(WallGap / grid.CellSize - 1e-4f);
            var gaps = new System.Collections.Concurrent.ConcurrentBag<int>();
            Parallel.For(0, grid.SizeY, new ParallelOptions { CancellationToken = cancel }, y =>
            {
                for (int z = 0; z < grid.SizeZ; z++)
                    WallGapsOfLine(grid.Index(0, y, z), 1, grid.SizeX, widest, gaps);
                for (int x = 0; x < grid.SizeX; x++)
                    WallGapsOfLine(grid.Index(x, y, 0), grid.SizeX, grid.SizeZ, widest, gaps);
            });
            foreach (int index in gaps)
                State[index] |= (byte)ProbeCellStates.Covered;
        }

        // One line of cells: the runs of air with no cover, at most `widest` cells, between two cells of covered air.
        private void WallGapsOfLine(int first, int step, int length, int widest, System.Collections.Concurrent.ConcurrentBag<int> gaps)
        {
            int run = -1;
            for (int k = 0; k < length; k++)
            {
                int index = first + k * step;
                if (Has(index, ProbeCellStates.Covered))
                {
                    if (run > 0 && k > run && k - run <= widest && BetweenRooms(first + (run - 1) * step, index))
                        for (int gap = run; gap < k; gap++)
                            gaps.Add(first + gap * step);
                    run = k + 1;
                }
                else if (Grid.Solid[index] != 0 || Has(index, ProbeCellStates.Sealed))
                    run = -1;
            }
        }

        // The floors under two cells are of two different rooms.
        private bool BetweenRooms(int a, int b) => ZoneBelow[a] >= 0 && ZoneBelow[b] >= 0 && ZoneBelow[a] != ZoneBelow[b];

        // A room that stands on the ground: a tent on the street's asphalt, a canopy's walls round a pavement, a garage whose slab
        // is filed with its props. Under its roof there is no architecture, so its air had no floor (NoFloor) and was neither
        // its volume nor a place to start its walk from. Where a room's roof in its box stands over such ground many times
        // more than over a floor of its own (GroundOverFloor: by columns of the grid), the air between the ground and the roof
        // is the room's. A building keeps its floor: the ground under its eaves and balconies stays outside, however wide
        // they are beside a small house.
        internal const int GroundOverFloor = 4;

        private void GroundUnderRoofs(CancellationToken cancel)
        {
            var grid = Grid;
            int stride = grid.LayerStride;
            for (int zone = 0; zone < Zones.Count; zone++)
            {
                cancel.ThrowIfCancellationRequested();
                if (!Zones[zone].selected)
                    continue;
                var box = Zones[zone].bounds;
                box.Expand(grid.CellSize * 2f);
                var ground = new List<int>();
                int groundColumns = 0, floorColumns = 0;
                for (int column = 0; column < stride; column++)
                {
                    var foot = grid.Center(column);
                    if (foot.x < box.min.x || foot.x > box.max.x || foot.z < box.min.z || foot.z > box.max.z)
                        continue;
                    // From the top: the cells under the room's own roof. From the bottom: those over the ground and no floor.
                    int roof = -1;
                    for (int y = grid.SizeY - 1; y >= 0 && roof < 0; y--)
                    {
                        int index = column + y * stride;
                        if ((grid.Solid[index] & (byte)ProbeGeometryClass.Architecture) != 0 && grid.Area[index] == zone && box.Contains(grid.Center(index)))
                            roof = y;
                    }
                    if (roof < 0)
                        continue;
                    bool onGround = false, floor = false;
                    int first = ground.Count;
                    for (int y = 0; y < roof; y++)
                    {
                        int index = column + y * stride;
                        if ((grid.Solid[index] & (byte)ProbeGeometryClass.Furniture) != 0)
                            onGround = true;
                        if (grid.Solid[index] != 0 || Has(index, ProbeCellStates.Sealed) || !box.Contains(grid.Center(index)))
                            continue;
                        // Air over a floor of the room's own; a wall's column has none, so a wall is no floor.
                        if (ZoneBelow[index] == zone)
                            floor = true;
                        else if (ZoneBelow[index] == NoFloor && onGround)
                            ground.Add(index);
                    }
                    // Under a floor of the room's own (a stall raised over the street) the air over the ground is not the room's.
                    if (floor)
                    {
                        ground.RemoveRange(first, ground.Count - first);
                        floorColumns++;
                    }
                    else if (ground.Count > first)
                        groundColumns++;
                }
                if (groundColumns <= floorColumns * GroundOverFloor)
                    continue;
                foreach (int index in ground)
                    ZoneBelow[index] = (short)zone;
                Zones[zone].onGround = true;
            }
        }

        // Flood from a seed in each selected zone through empty cells. A leak is free space that is not enclosed:
        // no floor or no cover above, or the region boundary inside a selected zone. Boundary cells of other zones only truncate.
        private void FloodFree(ProbeSpaceSettings settings, CancellationToken cancel)
        {
            var grid = Grid;
            int seedLayer = Mathf.RoundToInt(settings.SeedHeight / grid.CellSize);
            var queue = new Queue<int>();
            for (int zone = 0; zone < Zones.Count; zone++)
            {
                if (!Zones[zone].selected)
                    continue;
                int floorOffset = (seedLayer + 1) * grid.LayerStride;
                // A room of several compartments behind one front (a row of stalls under one roof, each closed off from the
                // next) has its air in each of them: every group of seed cells at the height of the chosen one starts the flood.
                var seeds = FindSeeds(zone, Zones[zone].bounds.center, index => grid.Solid[index] == 0 && !Has(index, ProbeCellStates.Sealed) && Has(index, ProbeCellStates.Covered)
                    && index >= floorOffset && (grid.Solid[index - floorOffset] & (byte)ProbeGeometryClass.Architecture) != 0
                    && HeightAboveFloor(index) == seedLayer);
                // A room whose floor is a prop (a stall's boards, a garage's slab filed with its props) has no architecture under its
                // air: its floor is then any solid but glass, so the room is not left without a volume.
                if (seeds.Count == 0)
                {
                    seeds = FindSeeds(zone, Zones[zone].bounds.center, index => grid.Solid[index] == 0 && !Has(index, ProbeCellStates.Sealed) && Has(index, ProbeCellStates.Covered)
                        && index >= floorOffset && (grid.Solid[index - floorOffset] & (byte)ProbeGeometryClass.Furniture) != 0
                        && FreeDownTo(index, floorOffset));
                    Zones[zone].floorOnFurniture = seeds.Count > 0;
                }
                Zones[zone].hasFreeSeed = seeds.Count > 0;
                foreach (int seed in seeds)
                {
                    if (Has(seed, ProbeCellStates.Free))
                        continue;
                    State[seed] |= (byte)ProbeCellStates.Free;
                    queue.Enqueue(seed);
                }
            }

            int processed = 0;
            while (queue.Count > 0)
            {
                if (++processed % 65536 == 0)
                    cancel.ThrowIfCancellationRequested();
                int index = queue.Dequeue();
                grid.Coordinates(index, out int x, out int y, out int z);
                // The flood stops at the first unenclosed cell: a leak marks the opening instead of flooding everything outside it.
                if (!Enclosed(index, x, y, z, settings))
                    continue;
                Visit(x + 1, y, z); Visit(x - 1, y, z);
                Visit(x, y + 1, z); Visit(x, y - 1, z);
                Visit(x, y, z + 1); Visit(x, y, z - 1);
            }

            void Visit(int x, int y, int z)
            {
                if (x < 0 || y < 0 || z < 0 || x >= grid.SizeX || y >= grid.SizeY || z >= grid.SizeZ)
                    return;
                int index = grid.Index(x, y, z);
                if (grid.Solid[index] != 0 || Has(index, ProbeCellStates.Sealed) || Has(index, ProbeCellStates.Free))
                    return;
                State[index] |= (byte)ProbeCellStates.Free;
                queue.Enqueue(index);
            }
        }

        private void GroupLeaks(CancellationToken cancel)
        {
            var grid = Grid;
            var visited = new HashSet<int>();
            var queue = new Queue<int>();
            for (int start = 0; start < grid.Count; start++)
            {
                if (!Has(start, ProbeCellStates.Leak) || !visited.Add(start))
                    continue;
                cancel.ThrowIfCancellationRequested();
                var bounds = new Bounds(grid.Center(start), Vector3.one * grid.CellSize);
                var zones = new Dictionary<short, int>();
                var points = new List<Vector3>();
                int cells = 0;
                queue.Enqueue(start);
                while (queue.Count > 0)
                {
                    int index = queue.Dequeue();
                    cells++;
                    bounds.Encapsulate(grid.Center(index));
                    points.Add(grid.Center(index));
                    zones[ZoneBelow[index]] = zones.TryGetValue(ZoneBelow[index], out int count) ? count + 1 : 1;
                    grid.Coordinates(index, out int x, out int y, out int z);
                    for (int dz = -1; dz <= 1; dz++)
                        for (int dy = -1; dy <= 1; dy++)
                            for (int dx = -1; dx <= 1; dx++)
                            {
                                int nx = x + dx, ny = y + dy, nz = z + dz;
                                if (nx < 0 || ny < 0 || nz < 0 || nx >= grid.SizeX || ny >= grid.SizeY || nz >= grid.SizeZ)
                                    continue;
                                int next = grid.Index(nx, ny, nz);
                                if (Has(next, ProbeCellStates.Leak) && visited.Add(next))
                                    queue.Enqueue(next);
                            }
                }
                short zone = zones.OrderByDescending(item => item.Value).First().Key;
                var leak = new ProbeSpaceLeak { bounds = bounds, cells = cells, zone = zone >= 0 ? Zones[zone].name : zone == NoFloor ? "no floor" : "floor outside the rooms" };
                ClassifyOpening(leak, points);
                Leaks.Add(leak);
            }
            Leaks.Sort((a, b) => b.cells.CompareTo(a.cells));
        }

        // A flat vertical leak (a few cells thick across its principal plan axis, at least MinOpening wide and high) with enclosed
        // free space of a zone on one side. The plane comes from the cells, so a rotated wall works as well as an axis-aligned one.
        private void ClassifyOpening(ProbeSpaceLeak leak, List<Vector3> points, bool glazed = false)
        {
            var grid = Grid;
            var mean = points.Aggregate(Vector3.zero, (sum, point) => sum + point) / points.Count;
            float xx = 0f, xz = 0f, zz = 0f;
            foreach (var point in points)
            {
                float dx = point.x - mean.x, dz = point.z - mean.z;
                xx += dx * dx; xz += dx * dz; zz += dz * dz;
            }
            float angle = .5f * Mathf.Atan2(2f * xz, xx - zz);
            var along = new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle));
            var axis = Vector3.Cross(along, Vector3.up);
            float aMin = points.Min(point => Vector3.Dot(point - mean, along)), aMax = points.Max(point => Vector3.Dot(point - mean, along));
            float tMin = points.Min(point => Vector3.Dot(point - mean, axis)), tMax = points.Max(point => Vector3.Dot(point - mean, axis));
            float yMin = points.Min(point => point.y), yMax = points.Max(point => point.y);
            float width = aMax - aMin + grid.CellSize, height = yMax - yMin + grid.CellSize;
            // A voxelized slanted plane is up to about three cells thick.
            if (tMax - tMin > grid.CellSize * 4f || width < MinOpening || height < MinOpening)
                return;
            var center = mean + along * ((aMin + aMax) * .5f) + axis * ((tMin + tMax) * .5f);
            center.y = (yMin + yMax) * .5f;
            foreach (float sign in new[] { 1f, -1f })
            {
                for (int k = 2; k <= 12; k++)
                {
                    var point = center + axis * (sign * k * grid.CellSize);
                    if (!grid.TryCell(point, out int cell))
                        break;
                    if (!Has(cell, ProbeCellStates.Free) || Has(cell, ProbeCellStates.Leak) || ZoneBelow[cell] < 0)
                        continue;
                    // The room floor half a metre inside, past the reveal (whose "floor" is the sill).
                    if (!grid.TryCell(point + axis * (sign * .5f), out int inside))
                        break;
                    // Glass between two rooms is a partition, glass without the wall at its ends is furniture (a cabinet door).
                    if (glazed && (RoomAlong(center, -axis * sign) || !Framed(center, along, width)))
                        return;
                    leak.opening = true;
                    leak.glazed = glazed;
                    leak.inward = axis * sign;
                    leak.roomZone = ZoneBelow[cell];
                    leak.floor = FloorBelow(inside);
                    leak.center = center;
                    leak.along = along;
                    leak.width = width;
                    leak.bottom = yMin - grid.CellSize * .5f;
                    leak.top = yMax + grid.CellSize * .5f;
                    leak.window = leak.bottom - leak.floor > WindowSill;
                    return;
                }
            }
        }

        // An opening looks into the room from the side the player gets to. ClassifyOpening takes the first side with a zone's
        // enclosed air, before the player's reach is known; where both sides hold such air (the wall's far side stands over the
        // same zone's floor) that was the side the cells' principal axis happened to point to: of the lights of one window some
        // looked into the room and some out of it, their room probes outside and no outer ones. With the reach known, an
        // opening on whose side the player does not stand, while standing on the other, is turned round. Glass is left: a pane
        // with a room on both sides is no opening (ClassifyOpening).
        private void FaceOpeningsToThePlayer(CancellationToken cancel)
        {
            var decided = new List<ProbeSpaceLeak>();
            var open = new List<ProbeSpaceLeak>();
            foreach (var leak in Leaks)
            {
                cancel.ThrowIfCancellationRequested();
                if (!leak.opening)
                    continue;
                bool own = Reached(leak, leak.inward), other = Reached(leak, -leak.inward);
                if (own == other)
                {
                    // On both sides (a door to a gallery) the opening stays as it was read; on neither it is its window's to say.
                    if (!own)
                        open.Add(leak);
                    continue;
                }
                if (other)
                    Turn(leak);
                decided.Add(leak);
            }
            // A light before which the player stands on neither side (a table under it, a sash too narrow to stand before)
            // looks the way the light beside it in the same wall does: the lights of one window look one way.
            foreach (var leak in open)
            {
                var beside = decided.Where(other => Beside(leak, other)).OrderBy(other => (other.center - leak.center).sqrMagnitude)
                    .ThenBy(other => other.center.x).ThenBy(other => other.center.y).ThenBy(other => other.center.z).FirstOrDefault();
                // Its room and floor are that light's too: nothing was found before this one to read them from.
                if (beside != null && Vector3.Dot(beside.inward, leak.inward) < 0f)
                {
                    leak.inward = -leak.inward;
                    leak.roomZone = beside.roomZone;
                    leak.floor = beside.floor;
                    leak.window = leak.bottom - leak.floor > WindowSill;
                }
            }
        }

        // Two openings of one wall with no more than a bar of a frame between them: one plane (the walls' faces parallel, the
        // planes within WindowGap in depth), and within WindowGap of each other along the wall and in height.
        private const float WindowGap = .25f;

        private static bool Beside(ProbeSpaceLeak leak, ProbeSpaceLeak other)
        {
            if (Mathf.Abs(Vector3.Dot(leak.inward, other.inward)) < .95f)
                return false;
            var offset = other.center - leak.center;
            if (Mathf.Abs(Vector3.Dot(offset, leak.inward)) > WindowGap)
                return false;
            float along = Mathf.Abs(Vector3.Dot(offset, leak.along)) - (leak.width + other.width) * .5f;
            float over = Mathf.Max(leak.bottom, other.bottom) - Mathf.Min(leak.top, other.top);
            return along <= WindowGap && over <= WindowGap;
        }

        // The opening turned to its other side: the room, its floor and whether it is a window read there.
        private void Turn(ProbeSpaceLeak leak)
        {
            var grid = Grid;
            for (int k = 2; k <= 12; k++)
            {
                var point = leak.center - leak.inward * (k * grid.CellSize);
                if (!grid.TryCell(point, out int cell))
                    return;
                if (!Has(cell, ProbeCellStates.Free) || Has(cell, ProbeCellStates.Leak) || ZoneBelow[cell] < 0)
                    continue;
                if (!grid.TryCell(point - leak.inward * .5f, out int inside))
                    return;
                leak.inward = -leak.inward;
                leak.roomZone = ZoneBelow[cell];
                leak.floor = FloorBelow(inside);
                leak.window = leak.bottom - leak.floor > WindowSill;
                return;
            }
        }

        // Whether the player stands in front of the opening on that side: within StandReach of its plane, a
        // place the player gets to under the opening's middle, no lower than a tall sill under its bottom and with nothing
        // between. Not the air the player's reach is carried up through: over an open gallery that air stands in front of
        // every storey's windows up to the sky.
        private bool Reached(ProbeSpaceLeak leak, Vector3 side)
        {
            var grid = Grid;
            float depth = leak.center.y - leak.bottom + SillBelow;
            for (int k = 2; k * grid.CellSize <= StandReach; k++)
            {
                var point = leak.center + side * (k * grid.CellSize);
                // A wall across the way at the opening's own height ends the look: what stands past it is another room's.
                if (!grid.TryCell(point, out int level) || (grid.Solid[level] & (byte)ProbeGeometryClass.Architecture) != 0)
                    return false;
                for (float down = 0f; down <= depth; down += grid.CellSize)
                {
                    if (!grid.TryCell(point + Vector3.down * down, out int cell) || Blocked(cell))
                        break;
                    if (Has(cell, ProbeCellStates.ReachableStanding))
                        return true;
                }
            }
            return false;
        }

        // How far under an opening's bottom the floor the player stands on is looked for: a transom light over a window or
        // a door, under a storey's height (the floor in front of the storey below is not this opening's).
        private const float SillBelow = 2.5f;
        // How far from the opening's plane the player is looked for: the player's middle stands a pose's radius off the wall,
        // past the reveal and what is put under a window (on a real level 0.7 to 1 m from the plane, further by a safe).
        private const float StandReach = 1.6f;

        private bool RoomAlong(Vector3 center, Vector3 direction)
        {
            for (int k = 2; k <= 12; k++)
            {
                if (Grid.TryCell(center + direction * (k * Grid.CellSize), out int cell) && Has(cell, ProbeCellStates.Free) && !Has(cell, ProbeCellStates.Leak) && ZoneBelow[cell] >= 0)
                    return true;
            }
            return false;
        }

        // The shell (architecture or a sealed crack) a few cells past both ends of the opening.
        private bool Framed(Vector3 center, Vector3 along, float width)
        {
            foreach (float side in new[] { -1f, 1f })
            {
                bool wall = false;
                for (int k = 1; k <= 3 && !wall; k++)
                    wall = Grid.TryCell(center + along * (side * (width * .5f + k * Grid.CellSize)), out int cell) && IsShell(cell);
                if (!wall)
                    return false;
            }
            return true;
        }

        // Windows with glass: the glass stops the flood, so there is no leak to find them by. Glass cells touching the analysed
        // free space, grouped, and kept when they make a flat vertical opening with the room on one side only, in a wall.
        private void FindGlazedOpenings(CancellationToken cancel)
        {
            var grid = Grid;
            var visited = new bool[grid.Count];
            var queue = new Queue<int>();
            for (int start = 0; start < grid.Count; start++)
            {
                if (visited[start] || (grid.Solid[start] & (byte)ProbeGeometryClass.Glass) == 0 || !TouchesRoom(start))
                    continue;
                cancel.ThrowIfCancellationRequested();
                var points = new List<Vector3>();
                var bounds = new Bounds(grid.Center(start), Vector3.one * grid.CellSize);
                visited[start] = true;
                queue.Enqueue(start);
                while (queue.Count > 0)
                {
                    int index = queue.Dequeue();
                    points.Add(grid.Center(index));
                    bounds.Encapsulate(grid.Center(index));
                    grid.Coordinates(index, out int x, out int y, out int z);
                    for (int dz = -1; dz <= 1; dz++)
                        for (int dy = -1; dy <= 1; dy++)
                            for (int dx = -1; dx <= 1; dx++)
                            {
                                int nx = x + dx, ny = y + dy, nz = z + dz;
                                if (nx < 0 || ny < 0 || nz < 0 || nx >= grid.SizeX || ny >= grid.SizeY || nz >= grid.SizeZ)
                                    continue;
                                int next = grid.Index(nx, ny, nz);
                                if (visited[next] || (grid.Solid[next] & (byte)ProbeGeometryClass.Glass) == 0)
                                    continue;
                                visited[next] = true;
                                queue.Enqueue(next);
                            }
                }
                var window = new ProbeSpaceLeak { bounds = bounds, zone = "glass" };
                ClassifyOpening(window, points, glazed: true);
                if (window.opening)
                    Glazed.Add(window);
            }

            bool TouchesRoom(int index)
            {
                grid.Coordinates(index, out int x, out int y, out int z);
                return Room(x + 1, y, z) || Room(x - 1, y, z) || Room(x, y + 1, z) || Room(x, y - 1, z) || Room(x, y, z + 1) || Room(x, y, z - 1);
            }

            bool Room(int x, int y, int z) =>
                x >= 0 && y >= 0 && z >= 0 && x < grid.SizeX && y < grid.SizeY && z < grid.SizeZ
                && Has(grid.Index(x, y, z), ProbeCellStates.Free) && !Has(grid.Index(x, y, z), ProbeCellStates.Leak);
        }

        private const float MinOpening = .4f;
        private const float WindowSill = .3f;

        private float FloorBelow(int index)
        {
            for (; index >= 0; index -= Grid.LayerStride)
            {
                if ((Grid.Solid[index] & (byte)ProbeGeometryClass.Architecture) != 0)
                    return Grid.Center(index).y + Grid.CellSize * .5f;
            }
            return float.NegativeInfinity;
        }

        // False for a leak cell and for a truncated one: the region boundary, or space open to the outside, inside a zone that is
        // not selected (its openings are reported when it is analysed; here it is context cut by the region).
        private bool Enclosed(int index, int x, int y, int z, ProbeSpaceSettings settings)
        {
            short zone = ZoneBelow[index];
            bool open = zone == NoFloor || !Has(index, ProbeCellStates.Covered);
            bool boundary = Grid.OnBoundary(x, y, z);
            if ((boundary || open) && zone >= 0 && !Zones[zone].selected || boundary && !open && zone == FloorWithoutZone)
            {
                TruncatedCells++;
                return false;
            }
            if (!open && !boundary)
                return true;

            State[index] |= (byte)ProbeCellStates.Leak;
            LeakCells++;
            if (LeakSamples.Count < settings.LeakSamples)
                LeakSamples.Add(Grid.Center(x, y, z));
            return false;
        }

        // Exact squared Euclidean distance (in cells) to the nearest source cell; separable passes along x and z, and y when vertical.
        // Horizontal only (per layer) is what standing uses, like a navmesh: what is below step height is stepped over.
        // When nearest is given it receives the index of that source cell (-1 when there is none): the feature transform.
        public float[] Distance(Func<int, bool> isSource, bool vertical, CancellationToken cancel, int[] nearest = null)
        {
            var grid = Grid;
            var distance = new float[grid.Count];
            for (int i = 0; i < distance.Length; i++)
            {
                bool source = isSource(i);
                distance[i] = source ? 0f : float.PositiveInfinity;
                if (nearest != null)
                    nearest[i] = source ? i : -1;
            }

            Transform(grid.SizeX, 1, grid.SizeY * grid.SizeZ, line => line * grid.SizeX);
            Transform(grid.SizeZ, grid.SizeX, grid.SizeY * grid.SizeX, line => line / grid.SizeX * grid.LayerStride + line % grid.SizeX);
            if (vertical)
                Transform(grid.SizeY, grid.LayerStride, grid.LayerStride, line => line);
            return distance;

            void Transform(int length, int step, int lines, Func<int, int> start)
            {
                Parallel.For(0, lines, new ParallelOptions { CancellationToken = cancel }, () => new LineBuffers(length), (line, _, buffers) =>
                {
                    int first = start(line);
                    for (int i = 0; i < length; i++)
                    {
                        buffers.Input[i] = distance[first + i * step];
                        if (nearest != null)
                            buffers.Sources[i] = nearest[first + i * step];
                    }
                    DistanceLine(buffers, length);
                    for (int i = 0; i < length; i++)
                    {
                        distance[first + i * step] = buffers.Output[i];
                        if (nearest != null)
                            nearest[first + i * step] = buffers.Winner[i] >= 0 ? buffers.Sources[buffers.Winner[i]] : -1;
                    }
                    return buffers;
                }, _ => { });
            }
        }

        private sealed class LineBuffers
        {
            public LineBuffers(int length)
            {
                Input = new float[length];
                Output = new float[length];
                Parabolas = new int[length];
                Bounds = new float[length + 1];
                Sources = new int[length];
                Winner = new int[length];
            }

            public int[] Sources { get; }
            // Position along the line whose parabola wins at each point, -1 when none.
            public int[] Winner { get; }

            public float[] Input { get; }
            public float[] Output { get; }
            public int[] Parabolas { get; }
            public float[] Bounds { get; }
        }

        // Felzenszwalb & Huttenlocher lower envelope of parabolas; infinite inputs are skipped.
        private static void DistanceLine(LineBuffers buffers, int length)
        {
            var f = buffers.Input; var v = buffers.Parabolas; var z = buffers.Bounds;
            int k = -1;
            for (int q = 0; q < length; q++)
            {
                if (float.IsPositiveInfinity(f[q]))
                    continue;
                while (k >= 0)
                {
                    float s = ((f[q] + q * q) - (f[v[k]] + v[k] * v[k])) / (2f * q - 2f * v[k]);
                    if (s > z[k])
                    {
                        k++;
                        v[k] = q;
                        z[k] = s;
                        z[k + 1] = float.PositiveInfinity;
                        break;
                    }
                    k--;
                }
                if (k < 0)
                {
                    k = 0;
                    v[0] = q;
                    z[0] = float.NegativeInfinity;
                    z[1] = float.PositiveInfinity;
                }
            }

            if (k < 0)
            {
                for (int q = 0; q < length; q++)
                {
                    buffers.Output[q] = float.PositiveInfinity;
                    buffers.Winner[q] = -1;
                }
                return;
            }

            int j = 0;
            for (int q = 0; q < length; q++)
            {
                while (z[j + 1] < q)
                    j++;
                float d = q - v[j];
                buffers.Output[q] = d * d + f[v[j]];
                buffers.Winner[q] = v[j];
            }
        }

        // A standing cell is under a roof, right above a collider or a sealed threshold, where the pose fits between colliders:
        // the column has no collider up to the pose height, and above the step height every layer keeps the pose radius
        // from colliders horizontally (half a cell of tolerance). Below the step height the player steps over things.
        private void MarkStanding(float[] distance, ProbeSpaceSettings settings, CancellationToken cancel)
        {
            var grid = Grid;
            float required = Math.Max(0f, settings.PoseRadius / grid.CellSize - .5f);
            float requiredSquared = required * required;
            int height = Math.Max(1, Mathf.CeilToInt(settings.PoseHeight / grid.CellSize));
            int step = Math.Min(height - 1, Mathf.FloorToInt(settings.StepHeight / grid.CellSize));
            int stride = grid.LayerStride;

            Parallel.For(1, grid.SizeY - height + 1, new ParallelOptions { CancellationToken = cancel }, y =>
            {
                for (int column = 0; column < stride; column++)
                {
                    int index = column + y * stride;
                    int below = index - stride;
                    bool support = Collision[below] != 0 || (Has(below, ProbeCellStates.Sealed) && !Has(below, ProbeCellStates.Free));
                    if (Collision[index] != 0 || !Has(index, ProbeCellStates.Covered) || !support)
                        continue;
                    bool fits = true;
                    for (int k = 0; k < height && fits; k++)
                    {
                        int axis = index + k * stride;
                        fits = Collision[axis] == 0 && (k < step || distance[axis] >= requiredSquared);
                    }
                    if (fits)
                        State[index] |= (byte)ProbeCellStates.Standing;
                }
            });
        }

        // Walk between standing cells (4 horizontal neighbours, height change within the step), then raise columns up to the
        // colliders above and widen them back by the pose radius, never through a collider. Only cells that are also visibly
        // free become Reachable: probes go where the player can be and nothing is rendered.
        private void FloodReachable(ProbeSpaceSettings settings, CancellationToken cancel)
        {
            var grid = Grid;
            int step = Mathf.FloorToInt(settings.StepHeight / grid.CellSize);
            var queue = new Queue<int>();
            for (int zone = 0; zone < Zones.Count; zone++)
            {
                if (!Zones[zone].selected)
                    continue;
                // Where the scene's player space was read, the walk starts in every part of the room the player gets to: a row
                // of stalls is walked in the open ones. A room read from the structure alone that he gets nowhere in has no
                // start (a facade's ledge, a shut garage); a room the level names keeps the start it has without the read.
                var seeds = _entered != null && _entered.Tells(settings) ? EnteredSeeds(zone, step) : null;
                if (seeds != null && seeds.Count == 0 && !_entered.Guessed.Contains(Zones[zone].name))
                    seeds = null;
                if (seeds == null)
                {
                    seeds = new List<int>();
                    int seed = FindSeed(zone, Zones[zone].bounds.center, index => Has(index, ProbeCellStates.Standing));
                    // A roof over the room inside its box can hold more standing cells than the room's own floor, and a walk
                    // started on it never reaches the room; so does a walk started in the next compartment of a room that is
                    // several behind one front (a row of stalls, floors at one height, the room's air found in another of them):
                    // when the seed has no free air over it, a place to stand under the room's free air is taken instead,
                    // whatever its height.
                    if (seed >= 0 && !UnderFreeAir(seed))
                    {
                        int under = FindSeed(zone, Zones[zone].bounds.center, index => Has(index, ProbeCellStates.Standing) && UnderFreeAir(index));
                        if (under >= 0)
                            seed = under;
                    }
                    if (seed >= 0)
                        seeds.Add(seed);
                }
                Zones[zone].hasReachSeed = seeds.Count > 0;
                foreach (int seed in seeds)
                {
                    if (Has(seed, ProbeCellStates.ReachableStanding))
                        continue;
                    State[seed] |= (byte)ProbeCellStates.ReachableStanding;
                    ReachZone[seed] = (short)zone;
                    queue.Enqueue(seed);
                }
            }

            int processed = 0;
            var columns = new List<int>();
            while (queue.Count > 0)
            {
                if (++processed % 65536 == 0)
                    cancel.ThrowIfCancellationRequested();
                int index = queue.Dequeue();
                columns.Add(index);
                grid.Coordinates(index, out int x, out int y, out int z);
                for (int d = 0; d < 4; d++)
                {
                    int nx = x + HorizontalX[d], nz = z + HorizontalZ[d];
                    if (nx < 0 || nz < 0 || nx >= grid.SizeX || nz >= grid.SizeZ)
                        continue;
                    for (int dy = -step; dy <= step; dy++)
                    {
                        int ny = y + dy;
                        if (ny < 0 || ny >= grid.SizeY)
                            continue;
                        int next = grid.Index(nx, ny, nz);
                        if (!Has(next, ProbeCellStates.Standing) || Has(next, ProbeCellStates.ReachableStanding))
                            continue;
                        State[next] |= (byte)ProbeCellStates.ReachableStanding;
                        // Standing over a sealed threshold has no zone of its own: it belongs to the room the player came from.
                        ReachZone[next] = ZoneBelow[next] >= 0 ? ZoneBelow[next] : ReachZone[index];
                        queue.Enqueue(next);
                    }
                }
            }

            var visited = new bool[grid.Count];
            var frontier = new List<int>();
            foreach (int standing in columns)
            {
                short zone = ReachZone[standing];
                for (int index = standing; index < grid.Count && Collision[index] == 0 && !visited[index]; index += grid.LayerStride)
                {
                    visited[index] = true;
                    ReachZone[index] = zone;
                    if (Has(index, ProbeCellStates.Free))
                        State[index] |= (byte)ProbeCellStates.Reachable;
                    frontier.Add(index);
                }
            }

            int depth = Mathf.RoundToInt(settings.PoseRadius / grid.CellSize);
            for (int level = 0; level < depth && frontier.Count > 0; level++)
            {
                cancel.ThrowIfCancellationRequested();
                var next = new List<int>();
                foreach (int index in frontier)
                {
                    grid.Coordinates(index, out int x, out int y, out int z);
                    short zone = ReachZone[index];
                    Widen(x + 1, y, z, zone); Widen(x - 1, y, z, zone);
                    Widen(x, y, z + 1, zone); Widen(x, y, z - 1, zone);
                    Widen(x, y + 1, z, zone); Widen(x, y - 1, z, zone);
                }
                frontier = next;

                void Widen(int x, int y, int z, short zone)
                {
                    if (x < 0 || y < 0 || z < 0 || x >= grid.SizeX || y >= grid.SizeY || z >= grid.SizeZ)
                        return;
                    int index = grid.Index(x, y, z);
                    if (Collision[index] != 0 || visited[index])
                        return;
                    visited[index] = true;
                    ReachZone[index] = zone;
                    if (Has(index, ProbeCellStates.Free))
                        State[index] |= (byte)ProbeCellStates.Reachable;
                    next.Add(index);
                }
            }
        }

        // Open air the player gets to without standing in it: over a sofa or a sideboard up to the ceiling, where a body leans,
        // a jump goes and thrown loot lands. Visibly free, collider-free cells farther than the pose radius from anything,
        // connected to the reachable volume through such cells, widened back by the radius (a morphological opening). Gaps
        // narrower than the pose (behind a wardrobe, between its top and the ceiling) stay out. Zone: the local floor's.
        private void ReachAir(ProbeSpaceSettings settings, CancellationToken cancel)
        {
            var grid = Grid;
            float radius = settings.PoseRadius / grid.CellSize;
            float radiusSquared = radius * radius;
            bool Air(int index) => Has(index, ProbeCellStates.Free) && Collision[index] == 0;
            var clearance = Distance(index => !Air(index), true, cancel);

            var core = new bool[grid.Count];
            var queue = new Queue<int>();
            for (int index = 0; index < grid.Count; index++)
            {
                if (Has(index, ProbeCellStates.Reachable) && clearance[index] >= radiusSquared)
                {
                    core[index] = true;
                    queue.Enqueue(index);
                }
            }
            int processed = 0;
            while (queue.Count > 0)
            {
                if (++processed % 65536 == 0)
                    cancel.ThrowIfCancellationRequested();
                int index = queue.Dequeue();
                grid.Coordinates(index, out int x, out int y, out int z);
                Visit(x + 1, y, z); Visit(x - 1, y, z);
                Visit(x, y + 1, z); Visit(x, y - 1, z);
                Visit(x, y, z + 1); Visit(x, y, z - 1);

                void Visit(int nx, int ny, int nz)
                {
                    if (nx < 0 || ny < 0 || nz < 0 || nx >= grid.SizeX || ny >= grid.SizeY || nz >= grid.SizeZ)
                        return;
                    int next = grid.Index(nx, ny, nz);
                    if (core[next] || clearance[next] < radiusSquared)
                        return;
                    core[next] = true;
                    queue.Enqueue(next);
                }
            }

            var toCore = Distance(index => core[index], true, cancel);
            for (int index = 0; index < grid.Count; index++)
            {
                if (Has(index, ProbeCellStates.Reachable) || !Air(index) || toCore[index] > radiusSquared || ZoneBelow[index] < 0)
                    continue;
                State[index] |= (byte)ProbeCellStates.Reachable;
                ReachZone[index] = ZoneBelow[index];
            }
        }

        // Reachable cells next to reachable cells of another zone (by ReachZone); grouped into connected portals.
        private void FindPortals(ProbeSpaceSettings settings, CancellationToken cancel)
        {
            _openings = settings;
            foreach (int index in GroupPortals(index => Has(index, ProbeCellStates.Reachable), ReachZone, Portals, cancel))
                State[index] |= (byte)ProbeCellStates.Portal;
            FloodShell(cancel);
            GroupPortals(index => Shell[index], ZoneBelow, ShellPortals, cancel);
            FindExits(cancel);
        }

        // The settings the openings are joined and sized by (JoinOpenings); none: each cluster of cells is an opening.
        private ProbeSpaceSettings _openings;

        // An opening is one hole in a wall, whatever splits its cells: a post in a wide doorway, the lintel between a door
        // and the vent over it, shelves standing in a jamb that leave gaps between them. The clusters between the same two
        // rooms in one wall plane (the same thin axis of the grid, their planes at most two cells apart) and at most
        // OpeningJoinGap apart along the wall are one opening, its box round them all. A cluster narrower or lower than SealGap
        // (a crack between two shelves, the space under a door leaf) is no opening and joins nothing: the leak search seals
        // such cracks too. Each opening gets its probes once (ProbeCandidateGenerator.AddPortalPairs), so a split opening was a clump.
        internal static List<ProbeSpacePortal> JoinOpenings(List<ProbeSpacePortal> found, float cellSize, float joinGap, float minSize)
        {
            // Cracks first: gaps between shelves joined would make a hole the size of the shelving. The cells' centres span a
            // cell less than the hole; across its plane an opening is as thin as its cells, its two other sides are its width
            // and its height (or, in a floor, its two sides).
            var openings = found.Where(portal =>
                {
                    int thin = ThinAxis(portal.localBounds);
                    var size = portal.localBounds.size;
                    return Enumerable.Range(0, 3).Where(axis => axis != thin).All(axis => size[axis] + cellSize >= minSize);
                })
                .Select(portal => new ProbeSpacePortal
                {
                    zoneA = portal.zoneA, zoneB = portal.zoneB, bounds = portal.bounds, localBounds = portal.localBounds, cells = portal.cells,
                }).ToList();
            bool joined = true;
            while (joined)
            {
                joined = false;
                for (int i = 0; i < openings.Count && !joined; i++)
                    for (int j = i + 1; j < openings.Count && !joined; j++)
                    {
                        if (!OneOpening(openings[i], openings[j], cellSize, joinGap))
                            continue;
                        var a = openings[i];
                        var b = openings[j];
                        a.bounds.Encapsulate(b.bounds);
                        a.localBounds.Encapsulate(b.localBounds);
                        a.cells += b.cells;
                        openings.RemoveAt(j);
                        joined = true;
                    }
            }
            return openings;
        }

        private static bool OneOpening(ProbeSpacePortal a, ProbeSpacePortal b, float cellSize, float joinGap)
        {
            if (a.zoneA != b.zoneA || a.zoneB != b.zoneB)
                return false;
            int thin = ThinAxis(a.localBounds);
            if (thin != ThinAxis(b.localBounds) || Mathf.Abs(a.localBounds.center[thin] - b.localBounds.center[thin]) > 2f * cellSize + 1e-4f)
                return false;
            return Enumerable.Range(0, 3).Where(axis => axis != thin)
                .All(axis => Gap(a.localBounds.min[axis], a.localBounds.max[axis], b.localBounds.min[axis], b.localBounds.max[axis]) <= joinGap);
        }

        // The axis of the grid an opening's cells are thinnest across: its wall's (or its floor's) normal.
        private static int ThinAxis(Bounds local)
        {
            var size = local.size;
            int thin = 0;
            for (int axis = 1; axis < 3; axis++)
                if (size[axis] < size[thin])
                    thin = axis;
            return thin;
        }

        private static float Gap(float minA, float maxA, float minB, float maxB) => Mathf.Max(0f, Mathf.Max(minA, minB) - Mathf.Min(maxA, maxB));

        // Enclosed floor of no zone, in pieces; a piece of at least MinUnzonedArea in plan stands as one more zone (index
        // Zones.Count) for the portal search, and the openings between it and a selected zone are the exits.
        private void FindExits(CancellationToken cancel)
        {
            var grid = Grid;
            int unzoned = Zones.Count;
            var zoneOf = (short[])ZoneBelow.Clone();
            var visited = new bool[grid.Count];
            var queue = new Queue<int>();
            var piece = new List<int>();
            var columns = new HashSet<int>();
            for (int start = 0; start < grid.Count; start++)
            {
                if (visited[start] || !Shell[start] || ZoneBelow[start] != FloorWithoutZone)
                    continue;
                cancel.ThrowIfCancellationRequested();
                piece.Clear();
                columns.Clear();
                visited[start] = true;
                queue.Enqueue(start);
                while (queue.Count > 0)
                {
                    int index = queue.Dequeue();
                    piece.Add(index);
                    // The first row past the cover joins the piece but is not floor under a roof: not counted.
                    if (Has(index, ProbeCellStates.Covered))
                        columns.Add(index % grid.LayerStride);
                    grid.Coordinates(index, out int x, out int y, out int z);
                    Visit(x + 1, y, z); Visit(x - 1, y, z);
                    Visit(x, y + 1, z); Visit(x, y - 1, z);
                    Visit(x, y, z + 1); Visit(x, y, z - 1);
                }
                if (columns.Count * grid.CellSize * grid.CellSize < MinUnzonedArea)
                    continue;
                foreach (int index in piece)
                    zoneOf[index] = (short)unzoned;
            }

            var found = new List<ProbeSpacePortal>();
            GroupPortals(index => Shell[index], zoneOf, found, cancel);
            Exits.AddRange(found.Where(portal => portal.zoneB == unzoned && Zones[portal.zoneA].selected)
                .Select(portal => { portal.zoneB = FloorWithoutZone; return portal; }));

            void Visit(int x, int y, int z)
            {
                if (x < 0 || y < 0 || z < 0 || x >= grid.SizeX || y >= grid.SizeY || z >= grid.SizeZ)
                    return;
                int index = grid.Index(x, y, z);
                if (visited[index] || !Shell[index] || ZoneBelow[index] != FloorWithoutZone)
                    return;
                visited[index] = true;
                queue.Enqueue(index);
            }
        }

        // Like the free-space flood, but only Architecture and sealed plugs block, and it stops at unenclosed cells without
        // reporting them: it only has to find the openings in the walls between enclosed rooms.
        private void FloodShell(CancellationToken cancel)
        {
            var grid = Grid;
            Shell = new bool[grid.Count];
            var queue = new Queue<int>();
            for (int index = 0; index < grid.Count; index++)
            {
                if (Has(index, ProbeCellStates.Free) && !Has(index, ProbeCellStates.Leak))
                {
                    Shell[index] = true;
                    queue.Enqueue(index);
                }
            }

            int processed = 0;
            while (queue.Count > 0)
            {
                if (++processed % 65536 == 0)
                    cancel.ThrowIfCancellationRequested();
                int index = queue.Dequeue();
                grid.Coordinates(index, out int x, out int y, out int z);
                if (ZoneBelow[index] == NoFloor || !Has(index, ProbeCellStates.Covered) || grid.OnBoundary(x, y, z))
                    continue;
                Visit(x + 1, y, z); Visit(x - 1, y, z);
                Visit(x, y + 1, z); Visit(x, y - 1, z);
                Visit(x, y, z + 1); Visit(x, y, z - 1);
            }

            void Visit(int x, int y, int z)
            {
                if (x < 0 || y < 0 || z < 0 || x >= grid.SizeX || y >= grid.SizeY || z >= grid.SizeZ)
                    return;
                int index = grid.Index(x, y, z);
                if (Shell[index] || (grid.Solid[index] & (byte)ProbeGeometryClass.Architecture) != 0 || (Has(index, ProbeCellStates.Sealed) && !Has(index, ProbeCellStates.Free)))
                    return;
                Shell[index] = true;
                queue.Enqueue(index);
            }
        }

        // Member cells next to member cells of another zone, grouped into connected portals; returns the portal cells.
        private List<int> GroupPortals(Func<int, bool> member, short[] zoneOf, List<ProbeSpacePortal> output, CancellationToken cancel)
        {
            var grid = Grid;
            var portalCells = new List<int>();
            var portalSet = new HashSet<int>();
            for (int index = 0; index < grid.Count; index++)
            {
                if (!member(index) || zoneOf[index] < 0)
                    continue;
                grid.Coordinates(index, out int x, out int y, out int z);
                if (Differs(x + 1, y, z) || Differs(x - 1, y, z) || Differs(x, y, z + 1) || Differs(x, y, z - 1))
                {
                    portalCells.Add(index);
                    portalSet.Add(index);
                }

                bool Differs(int nx, int ny, int nz)
                {
                    if (nx < 0 || nz < 0 || nx >= grid.SizeX || nz >= grid.SizeZ)
                        return false;
                    int next = grid.Index(nx, ny, nz);
                    return member(next) && zoneOf[next] >= 0 && zoneOf[next] != zoneOf[index];
                }
            }

            var visited = new HashSet<int>();
            var queue = new Queue<int>();
            var clusters = new List<ProbeSpacePortal>();
            foreach (int start in portalCells)
            {
                cancel.ThrowIfCancellationRequested();
                if (!visited.Add(start))
                    continue;
                // One portal per cluster, between the two zones with the most cells in it. A portal for each touching pair
                // where three rooms meet was tried and dropped: on a real level it cost a room its probes in an opening over
                // a guard rail.
                var counts = new Dictionary<int, int>();
                var bounds = new Bounds(grid.Center(start), Vector3.one * grid.CellSize);
                var localBounds = new Bounds(grid.ToLocal(grid.Center(start)), Vector3.one * grid.CellSize);
                int cells = 0;
                queue.Enqueue(start);
                while (queue.Count > 0)
                {
                    int index = queue.Dequeue();
                    cells++;
                    counts[zoneOf[index]] = counts.TryGetValue(zoneOf[index], out int count) ? count + 1 : 1;
                    bounds.Encapsulate(grid.Center(index));
                    localBounds.Encapsulate(grid.ToLocal(grid.Center(index)));
                    grid.Coordinates(index, out int x, out int y, out int z);
                    Step(x + 1, y, z); Step(x - 1, y, z); Step(x, y + 1, z); Step(x, y - 1, z); Step(x, y, z + 1); Step(x, y, z - 1);
                }

                var pair = counts.OrderByDescending(item => item.Value).Select(item => item.Key).Take(2).ToList();
                if (pair.Count == 2)
                    clusters.Add(new ProbeSpacePortal { zoneA = Math.Min(pair[0], pair[1]), zoneB = Math.Max(pair[0], pair[1]), bounds = bounds, localBounds = localBounds, cells = cells });

                void Step(int x, int y, int z)
                {
                    if (x < 0 || y < 0 || z < 0 || x >= grid.SizeX || y >= grid.SizeY || z >= grid.SizeZ)
                        return;
                    int next = grid.Index(x, y, z);
                    if (portalSet.Contains(next) && visited.Add(next))
                        queue.Enqueue(next);
                }
            }
            output.AddRange(_openings != null ? JoinOpenings(clusters, grid.CellSize, _openings.OpeningJoinGap, _openings.SealGap) : clusters);
            return portalCells;
        }

        // The least enclosed air, m³, a room the player never stands in must hold to be taken by its air; and the most of its
        // shell, the surface of the box round that air, that may stand open to the outside: a window or a counter, not a
        // missing wall (a facade's gap is no room). The open cells are one layer where the air ends, so they are measured as
        // an area against the shell's, never as a count against the volume.
        internal const float ClosedRoomMinVolume = 1f, ClosedRoomMaxOpen = .1f;

        // A selected room where the player stands nowhere (Level_Plan's FairStall and the garage: no collider inside, or no room
        // for the pose among the props) still has its interior lit by the probes: the objects in it, what is seen through its
        // windows. Its enclosed free air with no collider is taken as its volume, so its corners, its furniture and its fill get
        // probes as a room the player walks in does. A room that opens to the outside, or holds too little air, is left as it is.
        private void OpenClosedRooms(CancellationToken cancel)
        {
            int count = Zones.Count;
            var reached = new bool[count];
            for (int index = 0; index < Grid.Count; index++)
            {
                short reach = ReachZone[index];
                if (reach >= 0 && Has(index, ProbeCellStates.Reachable))
                    reached[reach] = true;
            }
            var open = new List<int>();
            for (int zone = 0; zone < count; zone++)
                if (Zones[zone].selected && Zones[zone].hasFreeSeed && !reached[zone])
                    open.Add(zone);
            if (open.Count == 0)
                return;
            float cellVolume = Grid.CellSize * Grid.CellSize * Grid.CellSize;
            foreach (int zone in open)
            {
                var cells = new List<int>();
                int free = 0, openFaces = 0;
                // In the grid's own cells: the box stands with the room however it is turned in the world.
                Vector3Int min = new Vector3Int(int.MaxValue, int.MaxValue, int.MaxValue), max = new Vector3Int(int.MinValue, int.MinValue, int.MinValue);
                for (int index = 0; index < Grid.Count; index++)
                {
                    if ((index & 65535) == 0)
                        cancel.ThrowIfCancellationRequested();
                    if (!Has(index, ProbeCellStates.Free) || Has(index, ProbeCellStates.Leak) || !InRoom(index, zone))
                        continue;
                    free++;
                    Grid.Coordinates(index, out int x, out int y, out int z);
                    var cell = new Vector3Int(x, y, z);
                    min = Vector3Int.Min(min, cell);
                    max = Vector3Int.Max(max, cell);
                    openFaces += OpenFaces(index);
                    if (Collision[index] == 0)
                        cells.Add(index);
                }
                if (free * cellVolume < ClosedRoomMinVolume)
                    continue;
                var size = max - min + Vector3Int.one;
                int shellFaces = 2 * (size.x * size.y + size.y * size.z + size.z * size.x);
                // All of its air inside colliders: nothing to take, and the room is not said to be taken.
                if (openFaces > ClosedRoomMaxOpen * shellFaces || cells.Count == 0)
                    continue;
                cells = RoomsPieces(cells, cancel);
                if (cells.Count == 0)
                    continue;
                Zones[zone].closedToPlayer = true;
                foreach (int index in cells)
                {
                    State[index] |= (byte)ProbeCellStates.Reachable;
                    ReachZone[index] = (short)zone;
                }
            }

            // The colliders are rasterized as surfaces, so the inside of a closed one with no model (a blocker, a box collider)
            // is air with no collider in it too, cut off from the room's by the collider's own cells. The air is taken piece
            // by piece, joined face to face: a piece that touches what is rendered (a wall, the floor, a prop's model) is the
            // room's, however the colliders part it (shelves from wall to wall, a partition); one that touches nothing but
            // colliders is the inside of one and is left out.
            List<int> RoomsPieces(List<int> air, CancellationToken token)
            {
                var left = new HashSet<int>(air);
                var kept = new List<int>();
                var queue = new Queue<int>();
                foreach (int start in air)
                {
                    if (!left.Remove(start))
                        continue;
                    token.ThrowIfCancellationRequested();
                    var piece = new List<int> { start };
                    bool rendered = false;
                    queue.Enqueue(start);
                    int steps = 0;
                    while (queue.Count > 0)
                    {
                        // By the cells taken from the queue, one at a time: a look at the cancel every 65536 of them.
                        if ((++steps & 65535) == 0)
                            token.ThrowIfCancellationRequested();
                        int index = queue.Dequeue();
                        Grid.Coordinates(index, out int x, out int y, out int z);
                        Join(x + 1, y, z);
                        Join(x - 1, y, z);
                        Join(x, y + 1, z);
                        Join(x, y - 1, z);
                        Join(x, y, z + 1);
                        Join(x, y, z - 1);
                    }
                    if (rendered)
                        kept.AddRange(piece);

                    void Join(int x, int y, int z)
                    {
                        if (x < 0 || y < 0 || z < 0 || x >= Grid.SizeX || y >= Grid.SizeY || z >= Grid.SizeZ)
                            return;
                        int next = Grid.Index(x, y, z);
                        if (Grid.Solid[next] != 0)
                            rendered = true;
                        if (!left.Remove(next))
                            return;
                        piece.Add(next);
                        queue.Enqueue(next);
                    }
                }
                return kept;
            }

            // The faces of an enclosed cell that open to the outside: a neighbour the flood stopped at.
            int OpenFaces(int index)
            {
                Grid.Coordinates(index, out int x, out int y, out int z);
                return Open(x + 1, y, z) + Open(x - 1, y, z) + Open(x, y + 1, z) + Open(x, y - 1, z) + Open(x, y, z + 1) + Open(x, y, z - 1);
            }

            int Open(int x, int y, int z) =>
                x >= 0 && y >= 0 && z >= 0 && x < Grid.SizeX && y < Grid.SizeY && z < Grid.SizeZ && Has(Grid.Index(x, y, z), ProbeCellStates.Leak) ? 1 : 0;

            // The room's air: over its own floor, or, for a room whose floor is a prop, in its box over no other selected room's floor.
            bool InRoom(int index, int zone)
            {
                short below = ZoneBelow[index];
                if (below == zone)
                    return true;
                if (below >= 0 && below < count && Zones[below].selected)
                    return false;
                return Zones[zone].bounds.Contains(Grid.Center(index));
            }
        }

        private void CountZones()
        {
            for (int index = 0; index < Grid.Count; index++)
            {
                short below = ZoneBelow[index];
                if (below >= 0)
                {
                    if (Has(index, ProbeCellStates.Free)) Zones[below].freeCells++;
                    if (Has(index, ProbeCellStates.Leak)) Zones[below].leakCells++;
                }
                short reach = ReachZone[index];
                if (reach >= 0)
                {
                    if (Has(index, ProbeCellStates.Reachable)) Zones[reach].reachableCells++;
                    if (Has(index, ProbeCellStates.ReachableStanding)) Zones[reach].standingCells++;
                }
            }
        }

        // Nothing solid between the cell and the floor cell floorOffset below it: the cell stands the seed's height over that
        // floor, whatever the floor is (HeightAboveFloor reads architecture only).
        private bool FreeDownTo(int index, int floorOffset)
        {
            for (int below = index - Grid.LayerStride; below > index - floorOffset; below -= Grid.LayerStride)
            {
                if (Grid.Solid[below] != 0)
                    return false;
            }
            return true;
        }

        private int HeightAboveFloor(int index)
        {
            int stride = Grid.LayerStride;
            int height = 0;
            for (int below = index - stride; below >= 0; below -= stride, height++)
            {
                if ((Grid.Solid[below] & (byte)ProbeGeometryClass.Architecture) != 0)
                    return height;
            }
            return -1;
        }

        // A standing cell with free (inside) air at it or within a metre above it.
        private bool UnderFreeAir(int index)
        {
            var grid = Grid;
            int layers = Mathf.CeilToInt(1f / grid.CellSize);
            for (int k = 0; k <= layers; k++)
            {
                int above = index + k * grid.LayerStride;
                if (above >= grid.Count)
                    return false;
                if (Has(above, ProbeCellStates.Free))
                    return true;
            }
            return false;
        }

        // The candidate cell nearest to `near` in plan (ties broken by index, so the result is deterministic), within the lowest
        // connected group of the zone's candidate cells that is not much smaller than the largest. The inside of a closed solid
        // (a column, a closed wardrobe) is hollow on a surface-rasterized grid and passes the same cell tests, but it is far
        // smaller than the room around it. Only cells inside the room's box count: the air over the room's
        // own ceiling has that ceiling below it, and is often larger than the floor. Inside the box, a floor of the room comes
        // first, then a floor filed under no room (a landing whose slab is no room's), then any floor; a room whose box holds
        // none of those falls back to its floor anywhere, as before.
        // A group of seed cells smaller than the largest by more than this many times is a hollow (a column, a closed wardrobe).
        private const int SeedGroupShare = 8;

        private int FindSeed(int zone, Vector3 near, Func<int, bool> candidate)
        {
            var groups = SeedGroups(zone, near, candidate, null);
            int best = Best(groups);
            return best >= 0 ? groups[best].nearest : -1;
        }

        // The seed FindSeed takes first, then that of every other group of the zone's candidate cells that is no hollow and
        // lies at the same height: the compartments of one room side by side.
        private List<int> FindSeeds(int zone, Vector3 near, Func<int, bool> candidate)
        {
            var groups = SeedGroups(zone, near, candidate, null);
            var seeds = new List<int>();
            int best = Best(groups);
            if (best < 0)
                return seeds;
            seeds.Add(groups[best].nearest);
            int largest = groups.Max(group => group.size);
            for (int i = 0; i < groups.Count; i++)
                if (i != best && groups[i].lowest == groups[best].lowest && groups[i].size * SeedGroupShare >= largest)
                    seeds.Add(groups[i].nearest);
            return seeds;
        }

        // A part of a room is entered when the floors the player gets to cover at least this share of where the pose stands in
        // it. One reached place at a shut door's threshold is no way in.
        internal const float EnteredShare = .25f;

        // The room's places to stand, in connected groups, that the player gets to (_entered): the walk's starts. None: the
        // player gets nowhere in the room.
        private List<int> EnteredSeeds(int zone, int step)
        {
            var grid = Grid;
            var groupOf = new Dictionary<int, int>();
            var groups = SeedGroups(zone, Zones[zone].bounds.center, index => Has(index, ProbeCellStates.Standing), groupOf);
            var seeds = new List<int>();
            if (groups.Count == 0)
                return seeds;
            var reached = new int[groups.Count];
            var box = Zones[zone].bounds;
            box.Expand(grid.CellSize * 4f + _entered.Spacing);
            foreach (var floor in _entered.Floors)
            {
                if (!box.Contains(floor) || !grid.TryCell(floor + Vector3.up * (grid.CellSize * .5f), out int at))
                    continue;
                // The read's floor and the grid's differ by less than a step.
                for (int k = 0; k <= step + 1; k++)
                {
                    if (groupOf.TryGetValue(at + k * grid.LayerStride, out int above))
                    {
                        reached[above]++;
                        break;
                    }
                    if (k > 0 && groupOf.TryGetValue(at - k * grid.LayerStride, out int below))
                    {
                        reached[below]++;
                        break;
                    }
                }
            }
            float perFloor = _entered.Spacing * _entered.Spacing / (grid.CellSize * grid.CellSize);
            for (int i = 0; i < groups.Count; i++)
                if (reached[i] > 0 && reached[i] * perFloor >= EnteredShare * groups[i].size)
                    seeds.Add(groups[i].nearest);
            return seeds;
        }

        // The lowest group that is not a hollow: the air over the room's own ceiling slab (an attic, a roof inside the
        // room's box) can be larger than the floor, but it is above it. -1: no group.
        private static int Best(List<(int size, int nearest, float distance, int lowest)> groups)
        {
            if (groups.Count == 0)
                return -1;
            int largest = groups.Max(group => group.size);
            int best = -1, bestSize = 0, bestLowest = int.MaxValue;
            float bestDistance = float.PositiveInfinity;
            for (int i = 0; i < groups.Count; i++)
            {
                var group = groups[i];
                if (group.size * SeedGroupShare < largest)
                    continue;
                if (group.lowest < bestLowest || group.lowest == bestLowest
                    && (group.size > bestSize || group.size == bestSize && group.distance < bestDistance))
                {
                    best = i;
                    bestSize = group.size;
                    bestLowest = group.lowest;
                    bestDistance = group.distance;
                }
            }
            return best;
        }

        // The zone's candidate cells in connected groups: each its size, its cell nearest to `near` in plan, how far that is
        // and its lowest layer. groupOf, when given, takes each cell's group.
        private List<(int size, int nearest, float distance, int lowest)> SeedGroups(int zone, Vector3 near, Func<int, bool> candidate, Dictionary<int, int> groupOf)
        {
            var grid = Grid;
            var box = Zones[zone].bounds;
            box.Expand(grid.CellSize * 4f);
            var cells = new HashSet<int>();
            foreach (var pass in new Func<int, bool>[]
            {
                index => ZoneBelow[index] == zone && box.Contains(grid.Center(index)),
                index => ZoneBelow[index] == FloorWithoutZone && box.Contains(grid.Center(index)),
                index => ZoneBelow[index] >= 0 && box.Contains(grid.Center(index)),
                index => ZoneBelow[index] == zone,
            })
            {
                for (int index = 0; index < grid.Count; index++)
                {
                    if (pass(index) && candidate(index))
                        cells.Add(index);
                }
                if (cells.Count > 0)
                    break;
            }

            var groups = new List<(int size, int nearest, float distance, int lowest)>();
            var visited = new HashSet<int>();
            var queue = new Queue<int>();
            foreach (int start in cells.OrderBy(index => index))
            {
                if (!visited.Add(start))
                    continue;
                int size = 0, nearest = -1, lowest = int.MaxValue;
                float nearestDistance = float.PositiveInfinity;
                queue.Enqueue(start);
                while (queue.Count > 0)
                {
                    int index = queue.Dequeue();
                    size++;
                    if (groupOf != null)
                        groupOf[index] = groups.Count;
                    var center = grid.Center(index);
                    float distance = (center.x - near.x) * (center.x - near.x) + (center.z - near.z) * (center.z - near.z);
                    int order = distance.CompareTo(nearestDistance);
                    if (order < 0 || order == 0 && index < nearest)
                    {
                        nearest = index;
                        nearestDistance = distance;
                    }
                    grid.Coordinates(index, out int x, out int y, out int z);
                    lowest = Math.Min(lowest, y);
                    Visit(x + 1, y, z); Visit(x - 1, y, z);
                    Visit(x, y + 1, z); Visit(x, y - 1, z);
                    Visit(x, y, z + 1); Visit(x, y, z - 1);
                }
                groups.Add((size, nearest, nearestDistance, lowest));
            }
            return groups;

            void Visit(int x, int y, int z)
            {
                if (x < 0 || y < 0 || z < 0 || x >= grid.SizeX || y >= grid.SizeY || z >= grid.SizeZ)
                    return;
                int next = grid.Index(x, y, z);
                if (cells.Contains(next) && visited.Add(next))
                    queue.Enqueue(next);
            }
        }
    }
}
