using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEngine;

namespace SashaRX.MeshLab
{
    internal enum ProbeCandidatePurpose
    {
        CornerLow,
        CornerHigh,
        Corner,
        PortalLow,
        PortalHigh,
        ProtrusionLow,
        ProtrusionHigh,
        FurnitureTop,
        FurnitureLow,
        // Middle of a long top edge: not a support of its own, merged and thinned like the probes added by the checks.
        FurnitureEdge,
        Coverage,
        Isolation,
        // Room side of an opening to the outside (a window without glass, a balcony door): by the jambs, at the sill or the floor
        // and at the lintel (spec §6, "Window").
        WindowLow,
        WindowHigh,
        // Put by hand in the draft (ProbeDraft).
        Manual,
        // A place of an open space (ProbeOutdoorPlacement): low over the ground and above it.
        OutdoorLow,
        OutdoorHigh,
        // The outer face of a window or an opening to the outside: the light the room gets through it, which is not the
        // room's. Pairs with the room's jamb probe; in free air, not where the player is.
        WindowOutsideLow,
        WindowOutsideHigh,
        // The centre of a moving object (ProbeMovingCentres): a network door, a breakable pane. Inside the object on purpose,
        // never moved or removed.
        MovingCentre,
        // The open middle of a large room (ProbeCandidateSettings.FillSpacing): further than the spacing from every other probe
        // of the room, at the height things are lit at. Never thinned: the spacing sets how many there are.
        Fill,
        // The pool of light of a baked lamp (ProbeLamp): on its axis, between it and what it lights.
        Lamp,
        // A vertex of a room's light where it changes (ProbeRoomStructure): the edge of the sun's pool from a window, the side
        // under the ceiling of a door to the outside; low and high.
        LightEdgeLow,
        LightEdgeHigh,
    }

    internal enum ProbeCandidateStatus
    {
        Accepted,
        Ambiguous,
        Rejected,
        // Valid probe of a neighbouring, unselected zone: stands in for that zone's own probes in the tetrahedra checks (§9),
        // not part of the result.
        Context,
    }

    [Serializable]
    internal sealed class ProbeCandidate
    {
        public Vector3 position;
        public Vector3 found;
        public string zone;
        // The opening's room for an outer-face probe. Its spatial zone stays empty.
        public string sourceRoom;
        public Vector3 sourceRoomPoint; // The paired jamb inside the room, even for a deep reveal.
        public ProbeCandidatePurpose purpose;
        public ProbeCandidateStatus status;
        public float clearance = -1;
        public string reason;
        public string check;
        public int portal = -1;
        public int pair = -1;
        // The object a repair was put for (ProbeReceiver.name and key; none: a player's place), known within a run only.
        [NonSerialized] public string objectName, objectKey;
    }

    // A baked point, spot or area light as the candidates see it: where it is, where it shines and how far. Read on the main
    // thread (ProbeSceneCapture.Lamps); pure data from there on.
    internal readonly struct ProbeLamp
    {
        public readonly string Name;
        public readonly Vector3 Position;
        // Where it shines: straight down for a point light, the light's forward for the rest.
        public readonly Vector3 Axis;
        public readonly float Range;
        public readonly int[] FixtureRendererIds;

        public ProbeLamp(string name, Vector3 position, Vector3 axis, float range, int[] fixtureRendererIds = null)
        {
            Name = name;
            Position = position;
            Axis = axis.sqrMagnitude > 1e-8f ? axis.normalized : Vector3.down;
            Range = range;
            FixtureRendererIds = fixtureRendererIds;
        }
    }

    // Stage 3 parameters (spec §10). Angles separate surfaces meeting at a corner from the stair-stepping of a voxelized wall.
    internal sealed class ProbeCandidateSettings
    {
        public float Offset = .15f;
        public float MinClearance = .05f;
        public float ClearanceTolerance = .02f;
        public float MaxCorrection = .3f;
        public float ClusterAngle = 35f;
        public float FeatureAngle = 60f;
        public float DuplicateDistance = .01f;
        public float PortalSearch = .8f;
        public float PortalLift = .3f;
        // Where the side wall runs on past the opening (two corridor modules joined, a door frame's trim) the jamb line is against
        // it: the probe moves into the opening by up to this, never past its middle.
        public float PortalInset = .4f;
        // An opening at most this wide gets its probes on one line in its middle, not on both jambs.
        public float PortalOneLine = 1.5f;
        // An opening to the outside whose low and high probes would stand closer than this gets one height, in its middle.
        public float OpeningOneHeight = .5f;
        // As ProbeLayoutSettings.GlassIsolates: a glazed window's outer face gets probes only when the glass lets the light
        // through; behind an isolating pane they would be light from behind a wall.
        public bool GlassIsolates = true;
        // Compatible candidates (same zone, seeing each other) closer than this are redundant (spec §10, local radius).
        public float MinSpacing = .35f;
        // Corner probes of one room and one end this close in plan and in height are one corner (JoinCorners).
        public float CornerJoin = .6f;
        public float CornerJoinHeight = .5f;
        // Stage 4. Furniture smaller than this gets no probes of its own (it is still an obstacle); long top edges get a middle probe.
        public float FurnitureMinSize = .4f;
        public float FurnitureMinThickness = .05f;
        public float FurnitureEdgeLength = 1.2f;
        // A corner of one piece within this much (beyond the offset) of another large solid piece, and not above it, is where the two
        // meet (a bench at the foot of a bed), not an outer corner: the pair gets the corners of its joint outline.
        public float FurnitureJoinGap = .1f;
        // A top corner meets a neighbour that is at least as high, within this: a bench as high as the bed at its foot.
        public float FurnitureJoinHeight = .05f;
        // Only large furniture gets probes of its own: by the volume of its body, not its box (a sofa, a bed, a dresser, a closed
        // wardrobe; not a chair, a stool, a TV or a table on legs, whose box is mostly air). The rest is only an obstacle.
        public float LargeFurnitureVolume = .3f;
        // And a body that fills its box, so its box stands for it: a dresser, a sofa or a bed ~0.6–1; a chair or a frame armchair
        // ~0.35–0.5. A tall object (an open rack) shades the room whatever its fill.
        public float LargeFurnitureFill = .55f;
        public float TallFurnitureHeight = 1.5f;
        public float TallFurnitureLength = .6f;
        public float FurnitureVolumeCell = .05f;
        // An armchair on a frame (the user's decision: armchairs get probes, chairs do not): at least this deep on its long side and
        // this wide on the short one, a seat across most of its plan, armchair height and a body of an armchair, not of a brick pile.
        public float ArmchairDepth = .8f;
        public float ArmchairWidth = .6f;
        public float ArmchairSeatCover = .5f;
        public float ArmchairMinHeight = .75f;
        public float ArmchairMaxHeight = 1.3f;
        public float ArmchairMinBody = .15f;
        public float ArmchairMaxBody = 1f;
        public float SeatBandLow = .25f;
        public float SeatBandHigh = .55f;
        // Silhouettes need no fine cells: a large object gets a coarser grid (speed; the threshold is far from the cell size).
        public int FurnitureVolumeMaxCells = 250_000;
        // Lower than this (a rug, a cable on the floor) covers a surface rather than stands in the room.
        public float FurnitureMinHeight = .15f;
        // Furniture whose top is this close to the local ceiling and whose bottom is this high above the floor hangs there.
        public float CeilingFixtureGap = .15f;
        public float CeilingFixtureHeight = 1.5f;
        // Convex corners: share of wall in a disk around a boundary cell of a horizontal slice; ~0.5 on a straight wall,
        // ~0.25 at a 90° convex corner, ~0.75 at an inner corner. The disk averages out the voxel stair-steps of rotated walls.
        public float ProtrusionRadius = .35f;
        // A low (high) inner corner is a room corner within the offset plus this of the local floor (ceiling) of the shell.
        public float CornerShellTolerance = .2f;
        // A floor corner with furniture this close overhead is the gap under a sofa or a sideboard, not a corner of the room
        // (its legs and base pass for walls). A table top 0.75 m up leaves the room corner under it.
        public float UnderFurnitureCover = .5f;
        public float ConvexShare = .36f;
        public float SliceHeight = 1.2f;
        // Volume fill: the open middle of a room gets a probe wherever a place is further than this from every other probe of the
        // room (metres; 0: no fill). Off here, on in ProbeRunSettings: the stages before it are tested without it.
        public float FillSpacing;
        // Immutable by convention during a run: null is unrestricted, an empty array allows no positions.
        public ProbeTurnedBox[] VolumeBoxes;
        public bool InVolume(Vector3 point) => VolumeBoxes == null || Array.Exists(VolumeBoxes, box => box.Contains(point));
        // The places tried are a plan lattice of this step at SliceHeight over the local floor (and every FillSpacing above it
        // in a tall space), at least FillClearance from every surface.
        public float FillStep = .25f;
        public float FillClearance = .5f;
        // Per room: a hall of any size is not filled with more than this many.
        public int FillLimit = 64;
        // Light sources. Only the fixture's own mesh around the bulb is passed within this distance; unrelated geometry stops the ray.
        public float LampFixture = .4f;
        // A lamp this low over what it lights (a table lamp, a floor light) has no pool a probe could stand in.
        public float LampMinHeight = .6f;
        // A lamp with no range (an area light) is taken to light this far.
        public float LampReach = 10f;
        // Two lamps whose pools are this close and see each other share one probe (a row of spots over a counter).
        public float LampSpacing = 1.5f;
    }

    // Stage 3: candidates at the inner corners of the eroded reachable volume (§5.1) and paired probes at portals (§6.1),
    // each checked against the real triangles (§7). Pure data in and out; runs on a worker.
    internal static class ProbeCandidateGenerator
    {
        public static List<ProbeCandidate> Run(ProbeSpaceAnalysis space, ProbeTriangle[] triangles, IReadOnlyList<ProbeGeometrySource> sources, ProbeCandidateSettings settings,
            CancellationToken cancel) => Run(space, triangles, sources, settings, cancel, out _);

        // geometry: the triangle index the candidates were checked against, for later stages that check added probes the same way.
        // lamps: the baked lamps over the region (null: none), each gets a probe in its pool of light.
        public static List<ProbeCandidate> Run(ProbeSpaceAnalysis space, ProbeTriangle[] triangles, IReadOnlyList<ProbeGeometrySource> sources, ProbeCandidateSettings settings,
            CancellationToken cancel, out ProbeGeometryIndex geometry, IReadOnlyList<ProbeLamp> lamps = null)
        {
            var grid = space.Grid;
            var nearest = new int[grid.Count];
            var distance = space.Distance(space.Blocked, true, cancel, nearest);
            float offsetCells = settings.Offset / grid.CellSize;
            // Cell centres sit half a cell further from the surface than the distance between centres suggests.
            float threshold = (offsetCells + .5f) * (offsetCells + .5f);

            geometry = new ProbeGeometryIndex(triangles, cancel);
            var candidates = new List<ProbeCandidate>();
            // The leaves that close an opening: a door, no piece of furniture to stand probes round (Level_Plan: 48 such probes).
            // By name and place: instances of one model share a name, and only the one in the opening closes it.
            var leaves = new HashSet<(string group, Vector3 center)>();
            var spans = new ProbeGroupSpans(triangles, sources);
            AddPortalPairs(space, geometry, sources, settings, candidates, leaves, spans, cancel);
            AddOutsideOpenings(space, geometry, sources, settings, candidates, spans);
            // Before the corners: a corner of the floor at a large piece of furniture is a support, at a chair it is not.
            MeasureFurniture(triangles, sources, settings, cancel);
            AddCorners(space, geometry, sources, distance, nearest, threshold, settings, candidates, cancel);
            AddProtrusions(space, settings, candidates, cancel);
            AddFurniture(space, sources, settings, candidates, leaves, geometry);
            LeaveWindowsToTheirOwnProbes(space, geometry, settings, candidates);
            // After the supports of the geometry: a corner or a jamb by a lamp's pool stays, the lamp's probe goes.
            AddLamps(geometry, sources, lamps, settings, candidates);

            foreach (var candidate in candidates)
            {
                cancel.ThrowIfCancellationRequested();
                Check(space, geometry, candidate, settings);
            }
            MarkDuplicates(candidates, settings);
            // Seen through the shell and large furniture only: a door frame's post, a rail or a trim between two probes of a
            // corner does not make them two places, and neither does glass or what opens or moves, which light passes or which
            // is not baked (Level_Plan's Lobby: a reception's glass kept two ceiling corners 0.27 m apart).
            var spacingWalls = SpacingWallFilter(sources, settings);
            JoinCorners(geometry, candidates, settings, spacingWalls);
            ApplySpacing(geometry, candidates, settings, spacingWalls);
            // Last: the fill is what the probes found so far leave empty.
            AddFill(space, geometry, distance, settings, candidates, cancel);
            return candidates;
        }

        // One probe per baked lamp, in its pool of light: on the lamp's axis, SliceHeight off the first surface it lights (the
        // floor under a ceiling lamp, the wall a spot is aimed at), or half way to it when the lamp hangs lower. There the light
        // is at its strongest and falls off towards the corners' probes; by the lamp itself a probe would light everything
        // around as if it hung at the bulb.
        // The openings' probes alone, as Run puts them first: a pair across each opening between rooms and the window pairs on
        // both faces of an opening to the outside, for a placement that reads the rest from the air (ProbeRoomStructure).
        internal static void AddOpenings(ProbeSpaceAnalysis space, ProbeTriangle[] triangles, ProbeGeometryIndex geometry, IReadOnlyList<ProbeGeometrySource> sources,
            ProbeCandidateSettings settings, List<ProbeCandidate> candidates, CancellationToken cancel)
        {
            var leaves = new HashSet<(string group, Vector3 center)>();
            var spans = new ProbeGroupSpans(triangles, sources);
            AddPortalPairs(space, geometry, sources, settings, candidates, leaves, spans, cancel);
            AddOutsideOpenings(space, geometry, sources, settings, candidates, spans);
        }

        internal static void AddLamps(ProbeGeometryIndex geometry, IReadOnlyList<ProbeGeometrySource> sources, IReadOnlyList<ProbeLamp> lamps, ProbeCandidateSettings settings, List<ProbeCandidate> candidates)
        {
            if (lamps == null)
                return;
            foreach (var lamp in lamps)
            {
                float reach = lamp.Range > 0f ? lamp.Range : settings.LampReach;
                string name = string.IsNullOrEmpty(lamp.Name) ? "a light" : lamp.Name;
                if (!LitSurface(geometry, sources, lamp, reach, settings, out var lit, out float distance))
                {
                    var unlit = Make(lamp.Position, ProbeCandidatePurpose.Lamp, $"Light source: {name}");
                    Reject(unlit, $"Nothing within its reach ({reach:0.0} m) along its axis: no pool of light to stand in");
                    candidates.Add(unlit);
                    continue;
                }
                float lift = Mathf.Min(settings.SliceHeight, distance * .5f);
                var candidate = Make(lit - lamp.Axis * lift, ProbeCandidatePurpose.Lamp,
                    $"Light source: in the pool of {name}, {lift:0.00} m off what it lights {distance:0.00} m away");
                if (distance < settings.LampMinHeight)
                    Reject(candidate, $"The lamp is {distance:0.00} m from what it lights, less than {settings.LampMinHeight:0.00} m: no pool of light to stand in");
                candidates.Add(candidate);
            }
        }

        // The first surface along the lamp's axis that is not its own fixture (nearer than LampFixture), within its reach.
        private static bool LitSurface(ProbeGeometryIndex geometry, IReadOnlyList<ProbeGeometrySource> sources, ProbeLamp lamp, float reach, ProbeCandidateSettings settings, out Vector3 point, out float distance)
        {
            point = lamp.Position;
            distance = 0f;
            const float step = .01f;
            // A fixture is a few shells at most: its glass, its shade, its base.
            for (int pass = 0; pass < 8 && distance < reach; pass++)
            {
                if (!geometry.Ray(lamp.Position + lamp.Axis * distance, lamp.Axis, reach - distance, out var hit))
                    return false;
                distance += hit.distance;
                if (distance >= settings.LampFixture || !IsFixture(sources, hit.source, lamp))
                {
                    point = lamp.Position + lamp.Axis * distance;
                    return true;
                }
                distance += step;
            }
            return false;
        }

        private static bool IsFixture(IReadOnlyList<ProbeGeometrySource> sources, int source, ProbeLamp lamp)
        {
            if (lamp.FixtureRendererIds == null || sources == null || source < 0 || source >= sources.Count)
                return false;
            var geometry = sources[source];
            return !geometry.architecture && geometry.rendererId != 0 && Array.IndexOf(lamp.FixtureRendererIds, geometry.rendererId) >= 0;
        }

        // Volume fill: the corners, openings and furniture put probes along the walls and around objects, and the middle of a
        // large room is left to tetrahedra stretched from wall to wall. Each selected zone gets probes in its open middle,
        // farthest place first, while a place is left further than FillSpacing from every accepted probe of the zone. A room
        // under about 1.4 spacings across gets none: its corners are near enough.
        private static void AddFill(ProbeSpaceAnalysis space, ProbeGeometryIndex geometry, float[] distance, ProbeCandidateSettings settings, List<ProbeCandidate> candidates,
            CancellationToken cancel)
        {
            if (settings.FillSpacing <= 0f)
                return;
            var grid = space.Grid;
            int step = Mathf.Max(1, Mathf.RoundToInt(settings.FillStep / grid.CellSize));
            // Cells over the local floor to the first level (a cell's centre is half a cell over its bottom) and between levels.
            int firstLevel = Mathf.Max(1, Mathf.RoundToInt(settings.SliceHeight / grid.CellSize + .5f));
            int levelStep = Mathf.Max(1, Mathf.RoundToInt(settings.FillSpacing / grid.CellSize));
            float clearanceCells = settings.FillClearance / grid.CellSize + .5f;
            float clearance = clearanceCells * clearanceCells;
            float spacing = settings.FillSpacing * settings.FillSpacing;

            // The lattice counts from the rooms' corner (the grid's anchor), not from the region's, as the use points do.
            var anchor = grid.AnchorCell;
            int firstX = ((anchor.x % step) + step) % step, firstZ = ((anchor.z % step) + step) % step;
            var places = new List<int>[space.Zones.Count];
            for (int z = firstZ; z < grid.SizeZ; z += step)
            {
                cancel.ThrowIfCancellationRequested();
                for (int x = firstX; x < grid.SizeX; x += step)
                {
                    int floor = -1;
                    for (int y = 0; y < grid.SizeY; y++)
                    {
                        int index = grid.Index(x, y, z);
                        if ((grid.Solid[index] & (byte)ProbeGeometryClass.Architecture) != 0)
                        {
                            floor = y;
                            continue;
                        }
                        int level = y - floor - firstLevel;
                        if (floor < 0 || level < 0 || level % levelStep != 0 || distance[index] < clearance || !settings.InVolume(grid.Center(index)))
                            continue;
                        if (!space.Has(index, ProbeCellStates.Reachable) || space.Has(index, ProbeCellStates.Leak))
                            continue;
                        int zone = space.ReachZone[index];
                        if (zone >= 0 && space.Zones[zone].selected)
                            (places[zone] ??= new List<int>()).Add(index);
                    }
                }
            }

            for (int zone = 0; zone < places.Length; zone++)
            {
                if (places[zone] == null)
                    continue;
                string name = space.Zones[zone].name;
                var points = places[zone].Select(index => grid.Center(index)).ToArray();
                var gap = new float[points.Length];
                Array.Fill(gap, float.PositiveInfinity);
                foreach (var probe in candidates.Where(candidate => candidate.status == ProbeCandidateStatus.Accepted && candidate.zone == name))
                    Narrow(points, gap, probe.position);

                // Each try looks over every place: a room whose places keep being refused is given up, not tried to the end.
                int filled = 0;
                for (int tries = 0; filled < settings.FillLimit && tries < settings.FillLimit * 4; tries++)
                {
                    cancel.ThrowIfCancellationRequested();
                    int best = -1;
                    for (int i = 0; i < gap.Length; i++)
                    {
                        if (gap[i] >= spacing && (best < 0 || gap[i] > gap[best]))
                            best = i;
                    }
                    if (best < 0)
                        break;
                    string free = float.IsPositiveInfinity(gap[best]) ? "no other probe in the room" : $"{Mathf.Sqrt(gap[best]):0.00} m from the nearest probe of the room";
                    var candidate = Make(points[best], ProbeCandidatePurpose.Fill, $"Volume fill: the open middle of {name}, {free} (spacing {settings.FillSpacing:0.0} m)");
                    Check(space, geometry, candidate, settings);
                    // A place that does not take a probe is passed over; the next farthest is tried.
                    gap[best] = -1f;
                    if (candidate.status != ProbeCandidateStatus.Accepted || candidate.zone != name)
                        continue;
                    candidates.Add(candidate);
                    Narrow(points, gap, candidate.position);
                    filled++;
                }
            }

            static void Narrow(Vector3[] points, float[] gap, Vector3 probe)
            {
                for (int i = 0; i < points.Length; i++)
                {
                    float squared = (points[i] - probe).sqrMagnitude;
                    if (squared < gap[i])
                        gap[i] = squared;
                }
            }
        }

        private static bool Eroded(ProbeSpaceAnalysis space, float[] distance, float threshold, int index) =>
            space.Has(index, ProbeCellStates.Reachable) && distance[index] >= threshold;

        // Cells of the eroded volume that border space excluded because it is too close to geometry; each looks at the surfaces
        // nearest to its 3×3×3 neighbourhood. Three or more clearly different directions mean an inner corner.
        private static void AddCorners(ProbeSpaceAnalysis space, ProbeGeometryIndex geometry, IReadOnlyList<ProbeGeometrySource> sources, float[] distance, int[] nearest, float threshold,
            ProbeCandidateSettings settings, List<ProbeCandidate> candidates, CancellationToken cancel)
        {
            var grid = space.Grid;
            // One filter for the pass: its table over the sources is built once, not per corner.
            var walls = ShellWallFilter(sources, settings);
            var directions = new Dictionary<int, Vector3>();
            for (int index = 0; index < grid.Count; index++)
            {
                if (!Eroded(space, distance, threshold, index) || nearest[index] < 0)
                    continue;
                grid.Coordinates(index, out int x, out int y, out int z);
                if (!Bordered(x + 1, y, z) && !Bordered(x - 1, y, z) && !Bordered(x, y + 1, z) && !Bordered(x, y - 1, z) && !Bordered(x, y, z + 1) && !Bordered(x, y, z - 1))
                    continue;
                grid.Coordinates(nearest[index], out int sx, out int sy, out int sz);
                directions[index] = grid.ToWorldDirection(new Vector3(x - sx, y - sy, z - sz)).normalized;

                bool Bordered(int nx, int ny, int nz)
                {
                    if (nx < 0 || ny < 0 || nz < 0 || nx >= grid.SizeX || ny >= grid.SizeY || nz >= grid.SizeZ)
                        return false;
                    int next = grid.Index(nx, ny, nz);
                    return !Eroded(space, distance, threshold, next) && (space.Blocked(next) || distance[next] < threshold);
                }
            }
            cancel.ThrowIfCancellationRequested();

            var corners = new Dictionary<int, List<Vector3>>();
            foreach (var pair in directions)
            {
                grid.Coordinates(pair.Key, out int x, out int y, out int z);
                var clusters = new List<Vector3>();
                for (int dz = -1; dz <= 1; dz++)
                    for (int dy = -1; dy <= 1; dy++)
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int nx = x + dx, ny = y + dy, nz = z + dz;
                            if (nx < 0 || ny < 0 || nz < 0 || nx >= grid.SizeX || ny >= grid.SizeY || nz >= grid.SizeZ)
                                continue;
                            if (directions.TryGetValue(grid.Index(nx, ny, nz), out var direction) && clusters.All(cluster => Vector3.Angle(cluster, direction) >= settings.ClusterAngle))
                                clusters.Add(direction);
                        }
                var distinct = Spread(clusters, settings.FeatureAngle);
                if (distinct.Count >= 3)
                    corners[pair.Key] = distinct;
            }
            cancel.ThrowIfCancellationRequested();

            var visited = new HashSet<int>();
            var queue = new Queue<int>();
            var otherEnds = new List<ProbeCandidate>();
            foreach (int start in corners.Keys.OrderBy(index => index))
            {
                if (!visited.Add(start))
                    continue;
                var members = new List<int>();
                queue.Enqueue(start);
                while (queue.Count > 0)
                {
                    int index = queue.Dequeue();
                    members.Add(index);
                    grid.Coordinates(index, out int x, out int y, out int z);
                    for (int dz = -1; dz <= 1; dz++)
                        for (int dy = -1; dy <= 1; dy++)
                            for (int dx = -1; dx <= 1; dx++)
                            {
                                int nx = x + dx, ny = y + dy, nz = z + dz;
                                if (nx < 0 || ny < 0 || nz < 0 || nx >= grid.SizeX || ny >= grid.SizeY || nz >= grid.SizeZ)
                                    continue;
                                int next = grid.Index(nx, ny, nz);
                                if (corners.ContainsKey(next) && visited.Add(next))
                                    queue.Enqueue(next);
                            }
                }

                // spec §6: an inner corner has a low and a high support. A cluster that runs the whole vertical edge gives both
                // (its cells by the floor and by the ceiling); one without floor or ceiling (mid-height) gives none.
                var low = members.Where(index => corners[index].Any(direction => direction.y > .7f)).ToList();
                var high = members.Where(index => corners[index].Any(direction => direction.y < -.7f)).ToList();
                if (low.Count > 0)
                    Emit(low.Except(high).Any() ? low.Except(high).ToList() : low, ProbeCandidatePurpose.CornerLow);
                if (high.Count > 0)
                    Emit(high.Except(low).Any() ? high.Except(low).ToList() : high, ProbeCandidatePurpose.CornerHigh);

                // A corner of the room: by the local floor (or ceiling) of the shell, within the offset and a tolerance for skirting
                // and cornices. A corner on furniture (a shelf top by the wall) is the furniture rule's; it still gives the ceiling
                // end of its vertical edge.
                void Emit(List<int> part, ProbeCandidatePurpose purpose)
                {
                    var centroid = part.Aggregate(Vector3.zero, (sum, index) => sum + grid.Center(index)) / part.Count;
                    int representative = part.OrderBy(index => (grid.Center(index) - centroid).sqrMagnitude).ThenBy(index => index).First();
                    var surfaces = part.SelectMany(index => corners[index]).ToList();
                    var found = grid.Center(representative);
                    var end = OtherEnd(space, geometry, sources, walls, found, purpose, surfaces, settings);
                    if (end != null)
                        otherEnds.Add(end);
                    bool known = LocalFloorAndCeiling(space, found, out float floor, out float ceiling);
                    float fromShell = purpose == ProbeCandidatePurpose.CornerLow ? found.y - floor : ceiling - found.y;
                    if (!known || fromShell > settings.Offset + settings.CornerShellTolerance)
                        return;
                    // And two walls around it within the offset and the tolerance, of the shell or of large furniture (the floor by
                    // a bed or a dresser): a skirting board in front of a wall does not hide it, the legs and seat of a chair are no walls.
                    var shellWalls = ShellWalls(geometry, walls, grid.Rotation, found, settings.Offset + settings.CornerShellTolerance + grid.CellSize, settings,
                        purpose == ProbeCandidatePurpose.CornerLow ? 1f : 0f);
                    var corner = new ProbeCandidate
                    {
                        position = PinToSurfaces(space, geometry, found, surfaces, settings),
                        found = found,
                        zone = ZoneName(space, representative),
                        purpose = purpose,
                        reason = $"Inner corner: {DescribeSurfaces(surfaces)}, {part.Count} cells",
                    };
                    if (shellWalls.Count < 2)
                        Reject(corner, $"Not a corner: walls of the shell or of large furniture nearby {shellWalls.Count} ({string.Join(", ", shellWalls.Select(wall => wall.ToString("F2")))})");
                    else if (OpenSides(geometry, grid.Rotation, found, purpose == ProbeCandidatePurpose.CornerLow ? 1f : 0f) is int open && open >= OutsideSides)
                        Reject(corner, $"Outside the room: {open} of {SidesAsked} level directions meet nothing (a ledge, a cornice or a pilaster of the facade's outer face), not a corner of the room");
                    else if (purpose == ProbeCandidatePurpose.CornerLow && UnderFurniture(geometry, sources, found, settings) is string cover)
                        Reject(corner, $"A gap under the object {cover}, not a corner of the room");
                    candidates.Add(corner);
                }
            }
            // After all voxel corners: where both ends were found, the voxel one wins at the minimum distance.
            candidates.AddRange(otherEnds);
        }

        // Distinct walls around a point within the reach, by horizontal rays, as their normals towards the point: the shell
        // (architecture, glass) and large furniture. Small furniture is looked through: a skirting board in front of a wall
        // does not hide it, chair legs are not walls. Voxel directions cannot tell this: by a skirting board the nearest surface
        // is its top edge, slanted. From a low corner (`up` = 1) also 0.3 and 0.6 m higher: a modular wall mesh often starts
        // above the skirting. Never down from a high corner: furniture below the ceiling would pass for a wall.
        private static List<Vector3> ShellWalls(ProbeGeometryIndex geometry, ProbeSourceFilter walls, Quaternion axes, Vector3 point, float reach, ProbeCandidateSettings settings,
            float up = 0f)
        {
            var normals = new List<Vector3>();
            for (int i = 0; i < (up > 0f ? 48 : 16); i++)
            {
                var origin = point + Vector3.up * (up * (i / 16) * .3f);
                // Half a step off the axes: no ray runs along a wall or a furniture face, grazing its edge by float noise.
                float angle = (i % 16 + .5f) * Mathf.PI / 8f;
                // In the grid's axes (the walls'), so a turned room is probed the same way.
                var direction = axes * new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle));
                if (!geometry.Ray(origin, direction, reach, out var hit, walls))
                    continue;
                var normal = new Vector3(hit.normal.x, 0f, hit.normal.z);
                if (normal.sqrMagnitude < .25f)
                    continue;
                normal = (Vector3.Dot(normal, direction) > 0f ? -normal : normal).normalized;
                if (normals.All(known => Vector3.Angle(known, normal) >= settings.ClusterAngle))
                    normals.Add(normal);
            }
            return Spread(normals, settings.FeatureAngle);
        }

        // A corner of a room has the room round it: its two walls close three quarters of the level directions at once, and
        // the rest run into the room, to its far walls. On the outer face of a facade (under a cornice, by a pilaster, on a
        // window's pediment: Level_Plan, 2026-12-17) the voxels find the same three surfaces, and most directions meet nothing
        // at all, since a room's geometry ends a margin past its walls. Of SidesAsked level directions, half a step off the
        // axes, a true corner of two walls leaves a quarter open at most, and those reach the room's far side.
        internal const int SidesAsked = 16;
        internal const int OutsideSides = 5;
        private const float SideReach = 120f;

        // How many of the level directions from a point meet no geometry within SideReach. From a low corner (`up` = 1) a
        // direction is open only when it is open 0.3 and 0.6 m higher too, as ShellWalls reads it: a modular wall mesh
        // often starts above the skirting, and a ray under it is no way out of the room.
        internal static int OpenSides(ProbeGeometryIndex geometry, Quaternion axes, Vector3 point, float up = 0f)
        {
            int open = 0;
            for (int i = 0; i < SidesAsked; i++)
            {
                float angle = (i + .5f) * 2f * Mathf.PI / SidesAsked;
                var direction = axes * new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle));
                bool met = false;
                for (int level = 0; level < (up > 0f ? 3 : 1) && !met; level++)
                    met = geometry.Ray(point + Vector3.up * (up * level * .3f), direction, SideReach, out _);
                if (!met)
                    open++;
            }
            return open;
        }

        // The sources ShellWalls stops at: the shell and large furniture. Built once for a pass (needs MeasureFurniture first).
        private static ProbeSourceFilter ShellWallFilter(IReadOnlyList<ProbeGeometrySource> sources, ProbeCandidateSettings settings) =>
            new ProbeSourceFilter(source => sources[source].kind != ProbeGeometryClass.Furniture || IsLarge(sources[source], settings));

        // The walls that make two probes two places: the shell, large furniture and, while it isolates (GlassIsolates, as for
        // ProbeLayout.Separates), glass; never what opens or moves (it is not baked). The shell never moves, baked or not: its
        // unbaked pieces stay walls, as for ProbeLayout.Separates.
        internal static ProbeSourceFilter SpacingWallFilter(IReadOnlyList<ProbeGeometrySource> sources, ProbeCandidateSettings settings) =>
            new ProbeSourceFilter(source => (sources[source].kind == ProbeGeometryClass.Architecture
                    || sources[source].kind == ProbeGeometryClass.Glass && settings.GlassIsolates
                    || sources[source].kind == ProbeGeometryClass.Furniture && IsLarge(sources[source], settings))
                && !sources[source].opens && (!sources[source].moves || sources[source].architecture));

        // The furniture group right above a floor point, within `UnderFurnitureCover`; null when nothing covers it.
        private static string UnderFurniture(ProbeGeometryIndex geometry, IReadOnlyList<ProbeGeometrySource> sources, Vector3 point, ProbeCandidateSettings settings) =>
            geometry.Ray(point, Vector3.up, settings.UnderFurnitureCover, out var hit, source => sources[source].kind == ProbeGeometryClass.Furniture)
                ? sources[hit.source].group
                : null;

        // spec §6: an inner corner has a low and a high support. When only one end shows up in the voxels (the ceiling corner
        // over a sideboard is a corner of air, the floor one hides under it), the other is put at the local ceiling or floor
        // in the same plan position, if at least two walls of the shell are still there (rays within a few offsets).
        private static ProbeCandidate OtherEnd(ProbeSpaceAnalysis space, ProbeGeometryIndex geometry, IReadOnlyList<ProbeGeometrySource> sources, ProbeSourceFilter shellWalls, Vector3 found, ProbeCandidatePurpose purpose, List<Vector3> surfaces,
            ProbeCandidateSettings settings)
        {
            if (purpose != ProbeCandidatePurpose.CornerLow && purpose != ProbeCandidatePurpose.CornerHigh)
                return null;
            var walls = Spread(surfaces.Where(direction => Mathf.Abs(direction.y) < .3f).ToList(), settings.FeatureAngle);
            if (walls.Count < 2 || !LocalFloorAndCeiling(space, found, out float floor, out float ceiling))
                return null;
            bool up = purpose == ProbeCandidatePurpose.CornerLow;
            var start = new Vector3(found.x, up ? ceiling - settings.Offset : floor + settings.Offset, found.z);
            if (!up && UnderFurniture(geometry, sources, start, settings) != null)
                return null;
            // Walls of the shell, not furniture: under a chair seat the legs would pass for walls.
            var standing = ShellWalls(geometry, shellWalls, space.Grid.Rotation, start, settings.Offset * 3f, settings, up ? 0f : 1f);
            if (standing.Count < 2 || OpenSides(geometry, space.Grid.Rotation, start, up ? 0f : 1f) >= OutsideSides)
                return null;
            var bounds = standing.Append(new Vector3(0f, up ? -1f : 1f, 0f)).ToList();
            return new ProbeCandidate
            {
                position = PinToSurfaces(space, geometry, start, bounds, settings),
                found = start,
                purpose = up ? ProbeCandidatePurpose.CornerHigh : ProbeCandidatePurpose.CornerLow,
                reason = $"Inner corner: the {(up ? "top" : "bottom")} of the same vertical corner ({DescribeSurfaces(surfaces)} found {(up ? "below" : "above")})",
            };
        }

        // The voxel corner is only approximate. Against each bounding surface of the corner (found by a ray along the voxel direction,
        // measured with the exact triangle normal) the point is set to the offset; a few rounds settle all surfaces at once.
        // If the result leaves the zone or crosses geometry, the voxel position stays.
        private static Vector3 PinToSurfaces(ProbeSpaceAnalysis space, ProbeGeometryIndex geometry, Vector3 start, List<Vector3> surfaces, ProbeCandidateSettings settings)
        {
            var distinct = Spread(surfaces, settings.FeatureAngle);
            var point = start;
            for (int round = 0; round < 3; round++)
            {
                foreach (var direction in distinct)
                {
                    if (!geometry.Ray(point, -direction, settings.Offset * 4f, out var hit))
                        continue;
                    var normal = Vector3.Dot(hit.normal, direction) < 0f ? -hit.normal : hit.normal;
                    float perpendicular = Vector3.Dot(point - hit.point, normal);
                    point += normal * (settings.Offset - perpendicular);
                }
            }

            bool sameZone = space.Grid.TryCell(start, out int from) && space.Grid.TryCell(point, out int to)
                && space.Has(to, ProbeCellStates.Reachable) && space.ReachZone[to] == space.ReachZone[from];
            return sameZone && (point - start).magnitude <= settings.MaxCorrection && geometry.Visible(start, point) ? point : start;
        }

        // Convex corners of the walls (pillars, protrusions, wall ends) on a horizontal slice of the space enclosed by the architecture,
        // one slice per selected zone; each gets a low and a high probe at the local floor and ceiling.
        private static void AddProtrusions(ProbeSpaceAnalysis space, ProbeCandidateSettings settings, List<ProbeCandidate> candidates, CancellationToken cancel)
        {
            var grid = space.Grid;
            int radius = Mathf.Max(1, Mathf.RoundToInt(settings.ProtrusionRadius / grid.CellSize));
            for (int zone = 0; zone < space.Zones.Count; zone++)
            {
                if (!space.Zones[zone].selected)
                    continue;
                cancel.ThrowIfCancellationRequested();
                int layer = Mathf.Clamp(Mathf.RoundToInt((space.Zones[zone].bounds.min.y + settings.SliceHeight - grid.Origin.y) / grid.CellSize), 0, grid.SizeY - 1);
                int offset = layer * grid.LayerStride;
                bool Open(int x, int z) => x >= 0 && z >= 0 && x < grid.SizeX && z < grid.SizeZ && space.Shell[offset + grid.Index(x, 0, z)];

                var convex = new Dictionary<int, (float share, Vector2 away)>();
                for (int z = 0; z < grid.SizeZ; z++)
                    for (int x = 0; x < grid.SizeX; x++)
                    {
                        int index = offset + grid.Index(x, 0, z);
                        if (!Open(x, z) || space.ZoneBelow[index] != zone || (Open(x + 1, z) && Open(x - 1, z) && Open(x, z + 1) && Open(x, z - 1)))
                            continue;
                        int solid = 0, total = 0;
                        var solidSum = Vector2.zero;
                        for (int dz = -radius; dz <= radius; dz++)
                            for (int dx = -radius; dx <= radius; dx++)
                            {
                                if (dx * dx + dz * dz > radius * radius)
                                    continue;
                                total++;
                                if (!Open(x + dx, z + dz))
                                {
                                    solid++;
                                    solidSum += new Vector2(dx, dz);
                                }
                            }
                        float share = (float)solid / total;
                        if (solid > 0 && share <= settings.ConvexShare)
                            convex[x + grid.SizeX * z] = (share, (-solidSum / solid).normalized);
                    }

                var visited = new HashSet<int>();
                var queue = new Queue<int>();
                foreach (int start in convex.Keys.OrderBy(key => key))
                {
                    if (!visited.Add(start))
                        continue;
                    // The cluster wraps the corner symmetrically, so its centre lies on the bisector even where the voxel
                    // stair-steps of a rotated wall shift the single lowest-share cell along the wall.
                    var members = new List<int>();
                    queue.Enqueue(start);
                    while (queue.Count > 0)
                    {
                        int key = queue.Dequeue();
                        members.Add(key);
                        int kx = key % grid.SizeX, kz = key / grid.SizeX;
                        for (int dz = -1; dz <= 1; dz++)
                            for (int dx = -1; dx <= 1; dx++)
                            {
                                int nx = kx + dx, nz = kz + dz;
                                if (nx < 0 || nx >= grid.SizeX || nz < 0 || nz >= grid.SizeZ)
                                    continue;
                                int next = nx + grid.SizeX * nz;
                                if (convex.ContainsKey(next) && visited.Add(next))
                                    queue.Enqueue(next);
                            }
                    }

                    var centre = members.Aggregate(Vector3.zero, (sum, key) => sum + grid.Center(key % grid.SizeX, layer, key / grid.SizeX)) / members.Count;
                    var away = members.Aggregate(Vector2.zero, (sum, key) => sum + convex[key].away).normalized;
                    float share = members.Min(key => convex[key].share);
                    var tip = centre + grid.ToWorldDirection(new Vector3(away.x, 0f, away.y)) * settings.Offset;
                    if (!LocalFloorAndCeiling(space, tip, out float floor, out float ceiling))
                        continue;
                    string reason = $"Convex wall corner: wall share {share:0.00} in a circle of {settings.ProtrusionRadius:0.00} m, {members.Count} cells";
                    candidates.Add(Make(new Vector3(tip.x, floor + settings.Offset, tip.z), ProbeCandidatePurpose.ProtrusionLow, reason + ", bottom"));
                    candidates.Add(Make(new Vector3(tip.x, ceiling - settings.Offset, tip.z), ProbeCandidatePurpose.ProtrusionHigh, reason + ", top"));
                }
            }
        }

        // Outer corners of each piece of furniture from its oriented box: above the top corners, at the floor (or under a raised object)
        // by the outer corners, and the middle of long top edges. A cheap source of candidates; spec §7 checks each against the real
        // triangles and drops those outside the reachable volume (e.g. behind a wardrobe against a wall). A top point pushed into a
        // wall the object stands against comes back over the object, at the offset inside its outline: the back of a sofa.
        private static void AddFurniture(ProbeSpaceAnalysis space, IReadOnlyList<ProbeGeometrySource> sources, ProbeCandidateSettings settings, List<ProbeCandidate> candidates,
            ICollection<(string group, Vector3 center)> leaves = null, ProbeGeometryIndex geometry = null)
        {
            var tops = new List<ProbeCandidate>();
            var lows = new List<ProbeCandidate>();
            float o = settings.Offset;
            // Flat things (a rug, a poster) cover a surface rather than stand in the room. A thing not baked into the lighting (a door
            // that opens, a prop that moves) shapes no baked light: it gets no probes of its own.
            // A leaf that closes an opening is part of the wall it closes.
            var pieces = sources.Where(source => source.kind == ProbeGeometryClass.Furniture && !source.moves && (leaves == null || !leaves.Contains((source.group, source.groupCenter)))
                    && !(geometry != null && IsDoorPanel(source) && InWall(source, geometry, sources))
                    && source.groupSize >= settings.FurnitureMinSize
                    && source.groupThickness >= settings.FurnitureMinThickness && IsLarge(source, settings))
                .GroupBy(source => (source.group, source.groupCenter)).Select(group => group.First()).ToList();
            // A corner meets only a body that fills its box: beside a door frame or an open rack (tall, mostly air) light still goes round.
            var solid = pieces.Where(piece => piece.groupVolume >= settings.LargeFurnitureFill * 8f * piece.groupExtents.x * piece.groupExtents.y * piece.groupExtents.z).ToList();
            foreach (var source in pieces)
            {
                int topsFrom = tops.Count, lowsFrom = lows.Count;
                var e = source.groupExtents;
                var center = source.groupCenter;
                var rotation = source.groupRotation;
                float bottom = center.y - e.y;
                bool known = LocalFloorAndCeiling(space, new Vector3(center.x, bottom + space.Grid.CellSize * 2f, center.z), out float floor, out float roof);
                bool standsOnFloor = known && bottom - floor < .3f;
                // A fixture hanging at the ceiling (a lamp box) is part of it for the probes: the ceiling corners serve it.
                if (known && roof - (center.y + e.y) < settings.CeilingFixtureGap && bottom - floor > settings.CeilingFixtureHeight)
                    continue;
                float lowY = standsOnFloor ? floor + o : bottom - o;
                string name = source.group;

                float topY = center.y + e.y + o;
                for (int sx = -1; sx <= 1; sx += 2)
                    for (int sz = -1; sz <= 1; sz += 2)
                    {
                        var corner = rotation * new Vector3(sx * (e.x + o), 0f, sz * (e.z + o));
                        tops.Add(Make(Top(sx, sz), ProbeCandidatePurpose.FurnitureTop, $"Over a corner of the object {name}"));
                        lows.Add(Make(new Vector3(center.x + corner.x, lowY, center.z + corner.z), ProbeCandidatePurpose.FurnitureLow,
                            standsOnFloor ? $"At the floor by an outer corner of the object {name}" : $"Under a corner of the raised object {name}"));
                    }
                for (int side = -1; side <= 1; side += 2)
                {
                    if (2f * e.x > settings.FurnitureEdgeLength)
                        tops.Add(Make(Top(0, side), ProbeCandidatePurpose.FurnitureEdge, $"Over the middle of a long edge of {name}"));
                    if (2f * e.z > settings.FurnitureEdgeLength)
                        tops.Add(Make(Top(side, 0), ProbeCandidatePurpose.FurnitureEdge, $"Over the middle of a long edge of {name}"));
                }
                foreach (var candidate in tops.Skip(topsFrom).Concat(lows.Skip(lowsFrom)))
                {
                    if (candidate.status == ProbeCandidateStatus.Rejected || candidate.purpose == ProbeCandidatePurpose.FurnitureLow && !standsOnFloor)
                        continue;
                    // A top probe is judged at the top it stands over: the offset above it would clear any neighbour of equal height.
                    bool top = candidate.purpose != ProbeCandidatePurpose.FurnitureLow;
                    var at = top ? candidate.position - Vector3.up * o : candidate.position;
                    var other = solid.FirstOrDefault(piece => piece != source && AtJoint(piece, at, o + settings.FurnitureJoinGap, top ? settings.FurnitureJoinHeight : 0f));
                    if (other == null)
                        continue;
                    candidate.status = ProbeCandidateStatus.Rejected;
                    candidate.check = $"Joint with {other.group}: the corner meets a large object next to it, it is not an outer corner";
                }

                // Outside the outline on each axis with a sign, or inside it where outside is not reachable (a wall behind).
                Vector3 Top(int sx, int sz)
                {
                    Vector3 At(float ox, float oz)
                    {
                        var local = rotation * new Vector3(sx * (e.x + ox), 0f, sz * (e.z + oz));
                        return new Vector3(center.x + local.x, topY, center.z + local.z);
                    }
                    foreach (var (ox, oz) in new[] { (o, o), (-o, o), (o, -o), (-o, -o) })
                    {
                        var point = At(ox, oz);
                        if (space.Grid.TryCell(point, out int cell) && space.Has(cell, ProbeCellStates.Reachable))
                            return point;
                    }
                    return At(o, o);
                }
            }
            candidates.AddRange(tops);
            candidates.AddRange(lows);
        }

        // Inside the piece's oriented box widened by `gap` on each side, from its bottom up to its top (plus `above`): against its
        // side, not above it.
        private static bool AtJoint(ProbeGeometrySource piece, Vector3 point, float gap, float above)
        {
            var e = piece.groupExtents;
            var local = Quaternion.Inverse(piece.groupRotation) * (point - piece.groupCenter);
            return Mathf.Abs(local.x) <= e.x + gap && Mathf.Abs(local.z) <= e.z + gap && local.y >= -e.y - gap && local.y <= e.y + above;
        }

        internal static bool IsLarge(ProbeGeometrySource source, ProbeCandidateSettings settings, bool armchairs = true)
        {
            if (source.groupVolume < 0f)
                throw new InvalidOperationException($"Volume of {source.group} is not measured: call MeasureFurniture first.");
            var e = source.groupExtents;
            float box = 8f * e.x * e.y * e.z;
            bool tall = e.y * 2f >= settings.TallFurnitureHeight && 2f * Mathf.Max(e.x, e.z) >= settings.TallFurnitureLength;
            return e.y * 2f >= settings.FurnitureMinHeight
                && (tall || armchairs && IsArmchair(source, settings) || source.groupVolume >= settings.LargeFurnitureVolume && source.groupVolume >= settings.LargeFurnitureFill * box);
        }

        internal static bool IsArmchair(ProbeGeometrySource source, ProbeCandidateSettings settings)
        {
            var e = source.groupExtents;
            return 2f * Mathf.Max(e.x, e.z) >= settings.ArmchairDepth && 2f * Mathf.Min(e.x, e.z) >= settings.ArmchairWidth
                && 2f * e.y >= settings.ArmchairMinHeight && 2f * e.y <= settings.ArmchairMaxHeight
                && source.groupVolume >= settings.ArmchairMinBody && source.groupVolume <= settings.ArmchairMaxBody
                && source.groupSeatCover >= settings.ArmchairSeatCover;
        }

        // Volume of each furniture object's body, from its silhouettes in its own axes: (front area × side area) / height, exact
        // for a solid box. A chair or a table on legs leaves most of its box empty in at least one view; a sofa, a dresser, a bed
        // or a closed wardrobe does not. Projections do not care whether the mesh is closed (game meshes often have no bottom).
        internal static void MeasureFurniture(ProbeTriangle[] triangles, IReadOnlyList<ProbeGeometrySource> sources, ProbeCandidateSettings settings, CancellationToken cancel)
        {
            var groups = new Dictionary<(string, Vector3), List<int>>();
            for (int s = 0; s < sources.Count; s++)
            {
                if (sources[s].kind != ProbeGeometryClass.Furniture)
                    continue;
                var key = (sources[s].group, sources[s].groupCenter);
                if (!groups.TryGetValue(key, out var members))
                    groups[key] = members = new List<int>();
                members.Add(s);
            }
            var bySource = triangles.ToLookup(triangle => triangle.source);
            foreach (var members in groups.Values)
            {
                cancel.ThrowIfCancellationRequested();
                var first = sources[members[0]];
                float seat = 0f;
                // One too low to be large whatever its body (IsLarge) is not measured: a ground plane, a decal.
                var own = first.groupExtents.y * 2f < settings.FurnitureMinHeight ? Array.Empty<ProbeTriangle>() : members.SelectMany(s => bySource[s]).ToArray();
                float volume = own.Length == 0 ? 0f : BodyVolume(own, first.groupCenter, first.groupRotation, first.groupExtents, settings, cancel, out seat);
                foreach (int s in members)
                {
                    sources[s].groupVolume = volume;
                    sources[s].groupSeatCover = seat;
                }
            }
        }

        // The cell a body of this size is measured in: coarser where the fine one makes more than about FurnitureVolumeMaxCells.
        // A side thinner than a cell still takes one: a long fence is not a body of no volume.
        internal static float BodyCell(Vector3 size, ProbeCandidateSettings settings)
        {
            float fine = settings.FurnitureVolumeCell;
            float volume = Mathf.Max(size.x, fine) * Mathf.Max(size.y, fine) * Mathf.Max(size.z, fine);
            return Mathf.Max(fine, Mathf.Pow(volume / settings.FurnitureVolumeMaxCells, 1f / 3f));
        }

        private static float BodyVolume(ProbeTriangle[] triangles, Vector3 center, Quaternion rotation, Vector3 extents, ProbeCandidateSettings settings, CancellationToken cancel,
            out float seatCover)
        {
            var inverse = Quaternion.Inverse(rotation);
            Vector3 Local(Vector3 point) => inverse * (point - center);
            var local = triangles.Select(triangle => new ProbeTriangle(Local(triangle.a), Local(triangle.b), Local(triangle.c), inverse * triangle.normal,
                triangle.source, triangle.architecture)).ToArray();
            var size = extents * 2f;
            float cell = BodyCell(size, settings);
            var grid = new ProbeVoxelGrid(new Bounds(Vector3.zero, size + Vector3.one * cell), cell, long.MaxValue);
            var mask = new byte[grid.Count];
            ProbeVoxelizer.RasterizeMask(grid, local, mask, cancel);

            var front = new bool[grid.SizeX * grid.SizeY];
            var side = new bool[grid.SizeZ * grid.SizeY];
            var seat = new bool[grid.SizeX * grid.SizeZ];
            for (int index = 0; index < grid.Count; index++)
            {
                if (mask[index] == 0)
                    continue;
                grid.Coordinates(index, out int x, out int y, out int z);
                front[x + y * grid.SizeX] = true;
                side[z + y * grid.SizeZ] = true;
                float above = grid.Origin.y + (y + .5f) * cell + extents.y;
                if (above >= settings.SeatBandLow && above <= settings.SeatBandHigh)
                    seat[x + z * grid.SizeX] = true;
            }
            int plan = 0, covered = 0;
            for (int z = 0; z < grid.SizeZ; z++)
                for (int x = 0; x < grid.SizeX; x++)
                {
                    if (Mathf.Abs(grid.Origin.x + (x + .5f) * cell) > extents.x || Mathf.Abs(grid.Origin.z + (z + .5f) * cell) > extents.z)
                        continue;
                    plan++;
                    if (seat[x + z * grid.SizeX])
                        covered++;
                }
            seatCover = plan > 0 ? (float)covered / plan : 0f;
            float frontArea = front.Count(filled => filled) * cell * cell;
            float sideArea = side.Count(filled => filled) * cell * cell;
            return frontArea * sideArea / (grid.SizeY * cell);
        }

        private static ProbeCandidate Make(Vector3 position, ProbeCandidatePurpose purpose, string reason) =>
            new ProbeCandidate { position = position, found = position, purpose = purpose, reason = reason };

        // Top of the nearest Architecture below the point and bottom of the nearest above it, by the column of the grid.
        internal static bool LocalFloorAndCeiling(ProbeSpaceAnalysis space, Vector3 point, out float floor, out float ceiling)
        {
            var grid = space.Grid;
            floor = ceiling = float.NaN;
            if (!grid.TryCell(point, out int start) || (grid.Solid[start] & (byte)ProbeGeometryClass.Architecture) != 0)
                return false;
            int stride = grid.LayerStride;
            for (int index = start; index >= 0; index -= stride)
            {
                if ((grid.Solid[index] & (byte)ProbeGeometryClass.Architecture) != 0)
                {
                    floor = grid.Center(index).y + grid.CellSize * .5f;
                    break;
                }
            }
            for (int index = start; index < grid.Count; index += stride)
            {
                if ((grid.Solid[index] & (byte)ProbeGeometryClass.Architecture) != 0)
                {
                    ceiling = grid.Center(index).y - grid.CellSize * .5f;
                    break;
                }
            }
            return !float.IsNaN(floor) && !float.IsNaN(ceiling);
        }

        // Largest subset of directions that differ pairwise by at least the angle. A greedy pass depends on the visiting order:
        // the diagonal towards an edge can hide both faces of that edge. Few directions, so subsets are enumerated;
        // among equally large subsets the widest spread wins (the faces rather than the diagonals between them).
        private static List<Vector3> Spread(List<Vector3> directions, float angle)
        {
            var unique = new List<Vector3>();
            foreach (var direction in directions)
            {
                if (unique.All(other => Vector3.Angle(other, direction) >= 1f))
                    unique.Add(direction);
            }
            if (unique.Count > 12)
                unique = unique.Take(12).ToList();

            List<Vector3> best = new List<Vector3>();
            float bestSpread = -1f;
            for (int mask = 1; mask < 1 << unique.Count; mask++)
            {
                var subset = new List<Vector3>();
                for (int i = 0; i < unique.Count; i++)
                {
                    if ((mask & (1 << i)) != 0)
                        subset.Add(unique[i]);
                }
                bool separated = true;
                float spread = 0f;
                for (int i = 0; i < subset.Count && separated; i++)
                    for (int j = i + 1; j < subset.Count && separated; j++)
                    {
                        float between = Vector3.Angle(subset[i], subset[j]);
                        separated = between >= angle;
                        spread += between;
                    }
                if (!separated)
                    continue;
                if (subset.Count > best.Count || (subset.Count == best.Count && spread > bestSpread))
                {
                    best = subset;
                    bestSpread = spread;
                }
            }
            return best;
        }

        private static string DescribeSurfaces(List<Vector3> directions)
        {
            int walls = 0;
            var horizontal = new List<Vector3>();
            foreach (var direction in directions.Where(direction => Mathf.Abs(direction.y) <= .7f))
            {
                var flat = new Vector3(direction.x, 0f, direction.z).normalized;
                if (horizontal.All(other => Vector3.Angle(other, flat) >= 60f))
                {
                    horizontal.Add(flat);
                    walls++;
                }
            }
            var parts = new List<string>();
            if (directions.Any(direction => direction.y > .7f)) parts.Add("floor");
            if (directions.Any(direction => direction.y < -.7f)) parts.Add("ceiling");
            parts.Add($"walls {walls}");
            return string.Join(" + ", parts);
        }

        // For each portal: its plane from the portal cells, then on each jamb line a probe on either side, low and high,
        // each in the reachable volume of its own zone and at the offset from geometry.
        private static void AddPortalPairs(ProbeSpaceAnalysis space, ProbeGeometryIndex geometry, IReadOnlyList<ProbeGeometrySource> sources, ProbeCandidateSettings settings,
            List<ProbeCandidate> candidates, HashSet<(string group, Vector3 center)> leaves, ProbeGroupSpans spans, CancellationToken cancel)
        {
            var grid = space.Grid;
            // Walkable portals, then openings in the walls closed for the player by a collider only (spec §6.1): seen open, light
            // goes through. Any of them filled by a leaf that never opens (a door that is no moving object of the rules, baked
            // or not, with a collider or not: Level_Plan's Door_08_Static leaves have none, so their doorways were walkable and
            // got 8 probes each) is a wall for the light and gets no pairs (the user's decisions, the last 2026-12-14); a leaf
            // that opens in play (ProbeGeometrySource.opens) leaves the opening open.
            // Last, the exits into floor of no zone: the room's side only, nothing behind them is calculated.
            var openings = space.Portals.Select(portal => (portal, closed: false))
                .Concat(space.ShellPortals.Where(shell => !space.Portals.Any(portal => portal.MatchesOpening(shell, space.Grid.CellSize)))
                    .Select(portal => (portal, closed: true)))
                .Concat(space.Exits.Select(portal => (portal, closed: true)))
                .ToList();
            // The leaves that close the opening Leaf looks at, each object once.
            var closing = new List<ProbeGeometrySource>();
            for (int portalIndex = 0; portalIndex < openings.Count; portalIndex++)
            {
                cancel.ThrowIfCancellationRequested();
                var (portal, closed) = openings[portalIndex];
                bool exit = portal.zoneB < 0;
                string names = $"{space.Zones[portal.zoneA].name} ↔ {(exit ? "floor of no room" : space.Zones[portal.zoneB].name)}";
                var zoneOf = closed ? space.ZoneBelow : space.ReachZone;
                var cells = PortalCells(space, portal, closed);
                if (cells.Count == 0)
                    continue;

                var points = cells.Select(grid.Center).ToList();
                var center = points.Aggregate(Vector3.zero, (sum, point) => sum + point) / points.Count;
                var width = PrincipalHorizontalAxis(points, center);
                var normal = Vector3.Cross(width, Vector3.up);
                float wMin = points.Min(point => Vector3.Dot(point - center, width));
                float wMax = points.Max(point => Vector3.Dot(point - center, width));
                float yMin = points.Min(point => point.y), yMax = points.Max(point => point.y);
                closing.Clear();
                if (Leaf(center, normal, width, wMin, wMax, yMin, yMax, closed) is ProbeGeometrySource leafSource)
                {
                    string leaf = leafSource.group;
                    // Every leaf that takes part (the two wings of a double door), none of them furniture to light.
                    foreach (var part in closing)
                        leaves.Add((part.group, part.groupCenter));
                    candidates.Add(new ProbeCandidate
                    {
                        position = center, found = center, purpose = ProbeCandidatePurpose.PortalLow, status = ProbeCandidateStatus.Rejected, portal = portalIndex,
                        reason = $"Opening {names} closed by the leaf {leaf}",
                        check = "What closes it never opens (a static door, a panel, a wall piece): for light it is a wall, no paired probes are needed",
                    });
                    continue;
                }
                if (ZoneAt(space, zoneOf, center + normal * settings.PortalSearch * .5f) == portal.zoneA)
                    normal = -normal;

                // On the jamb lines themselves: the probe stands in the room in front of the wall, at the offset from the wall face,
                // where the opening edge is (not inside the reveal).
                // A narrow opening (a door) gets one line, in its middle: two jamb lines a door's width apart were 8 probes in
                // every doorway, and the layout adds what a place behind a jamb still needs. A wide one gets both jambs.
                float half = grid.CellSize * .5f;
                var jambs = wMax - wMin + grid.CellSize <= settings.PortalOneLine
                    ? new[] { ((wMin + wMax) * .5f, Vector3.zero) }
                    : new[] { (wMin - half, width), (wMax + half, -width) };
                var heights = new[] { (ProbeCandidatePurpose.PortalLow, yMin + settings.Offset), (ProbeCandidatePurpose.PortalHigh, yMax - settings.Offset) };
                float inset = Mathf.Min(settings.PortalInset, (wMax - wMin) * .5f);
                foreach (var (jamb, inward) in jambs)
                {
                    foreach (var (purpose, height) in heights)
                    {
                        var basePoint = center + width * jamb;
                        basePoint.y = height;
                        var sideA = PlaceOnSide(space, geometry, settings, basePoint, -normal, portal.zoneA, purpose, inward, inset);
                        var sideB = exit ? null : PlaceOnSide(space, geometry, settings, basePoint, normal, portal.zoneB, purpose, inward, inset);
                        foreach (var candidate in new[] { sideA, sideB }.Where(candidate => candidate != null))
                        {
                            candidate.portal = portalIndex;
                            candidate.reason = $"Opening {names}{(exit ? " (into a part of the scene filed under no room: give it a zone to calculate it)" : closed ? " (closed to the player: a leaf or a collider)" : "")}: {(jambs.Length == 1 ? "middle" : "jamb")}, {(purpose == ProbeCandidatePurpose.PortalLow ? "bottom" : "top")}" +
                                (candidate.status == ProbeCandidateStatus.Rejected ? "" : $", the side of {candidate.zone}");
                        }
                        if (sideB != null)
                        {
                            sideA.pair = candidates.Count + 1;
                            sideB.pair = candidates.Count;
                        }
                        candidates.Add(sideA);
                        if (sideB != null)
                            candidates.Add(sideB);
                    }
                }
            }

            // A door in the opening: anything but glass that never opens across the whole opening (a door's model is filed as
            // furniture in one room and as architecture in another, Level_Plan's Door_09_Static), hit at two of three heights on each of
            // three lines across its width (a post in the middle of a wide opening crosses one line, not the width). In an opening
            // closed to the player also an object whose box takes in the opening's middle (the frame and leaf of a static door, as
            // in the layout's barrier): something there stops the player. A walkable opening is open by the player's own test, so
            // there only a leaf across it closes it, never a box alone: an empty frame round a doorway holds its middle too.
            ProbeGeometrySource Leaf(Vector3 center, Vector3 normal, Vector3 across, float wMin, float wMax, float bottom, float top, bool closedToPlayer)
            {
                var middle = new Vector3(center.x, (bottom + top) * .5f, center.z);
                // A panel in the opening's plane, measured on its own triangles along the opening's normal (a box in the
                // world's axes is no measure of a leaf turned with the building).
                bool Panel(ProbeGeometrySource part) => spans.Thin(part, normal) && spans.InPlane(part, center, normal);
                var framed = closedToPlayer ? sources.FirstOrDefault(source => source.kind == ProbeGeometryClass.Furniture && !source.opens && source.groupBounds.Contains(middle)
                    && LeafFits(source.groupBounds, wMax - wMin + grid.CellSize, top - bottom)) : null;
                if (framed != null)
                {
                    // Every leaf across the opening closes it, a double door's two wings alike, not the first one listed: a panel in
                    // the opening's plane, never a wardrobe beside it whose box only reaches into it.
                    var opening = new Bounds(new Vector3(center.x, middle.y, center.z), Vector3.zero);
                    opening.Encapsulate(center + across * wMin + Vector3.up * (bottom - center.y) - normal * grid.CellSize);
                    opening.Encapsulate(center + across * wMax + Vector3.up * (top - center.y) + normal * grid.CellSize);
                    foreach (var leaf in sources)
                    {
                        if (leaf.kind == ProbeGeometryClass.Furniture && !leaf.opens && leaf.groupBounds.Intersects(opening)
                            && ClosesOpening(leaf.groupBounds, wMax - wMin + grid.CellSize, top - bottom) && Panel(leaf)
                            && !closing.Any(other => other.group == leaf.group && other.groupCenter == leaf.groupCenter))
                            closing.Add(leaf);
                    }
                    // The framed object itself loses its furniture probes only as a panel in the opening's plane: a cabinet
                    // standing in the doorway, or a thin object beside it whose box takes in the middle, keeps its own probes.
                    if (!closing.Contains(framed) && Panel(framed))
                        closing.Add(framed);
                    return framed;
                }
                // What the rays meet first; the first panel among it. A walkable opening is closed only by a panel across it: a
                // wardrobe or a sofa in front of a doorway the player walks through leaves the opening its probes.
                ProbeGeometrySource found = null, panel = null;
                foreach (float u in new[] { .2f, .5f, .8f })
                {
                    int hits = 0;
                    foreach (float t in new[] { .25f, .5f, .75f })
                    {
                        var from = center + across * Mathf.Lerp(wMin, wMax, u) - normal * settings.PortalSearch * .5f;
                        from.y = Mathf.Lerp(bottom, top, t);
                        if (!geometry.Ray(from, normal, settings.PortalSearch, out var hit, source => sources[source].kind != ProbeGeometryClass.Glass && !sources[source].opens))
                            continue;
                        hits++;
                        found ??= sources[hit.source];
                        // A part of what closes it: a leaf's size, no wider than the opening and over half its height (each leaf of
                        // a double door). A sofa or a chair in front of the doorway is hit too, but stays furniture with its probes.
                        var part = sources[hit.source];
                        if (!ClosesOpening(part.groupBounds, wMax - wMin + grid.CellSize, top - bottom) || !Panel(part))
                            continue;
                        panel ??= part;
                        if (!closing.Any(other => other.group == part.group && other.groupCenter == part.groupCenter))
                            closing.Add(part);
                    }
                    if (hits < 2)
                        return null;
                }
                return closedToPlayer ? panel ?? found : panel;
            }
        }

        // Openings to the outside (ProbeSpaceLeak.opening) and glazed windows: on each jamb line, low (sill or floor) and high
        // (lintel), in the room in front of the wall at the offset, like the room side of a portal pair; and the same on the
        // outer face, through the wall, so the room's probes blend with the light outside the window and not with whatever
        // probe stands far off in the street.
        private static void AddOutsideOpenings(ProbeSpaceAnalysis space, ProbeGeometryIndex geometry, IReadOnlyList<ProbeGeometrySource> sources, ProbeCandidateSettings settings,
            List<ProbeCandidate> candidates, ProbeGroupSpans spans)
        {
            var open = new List<ProbeSpaceLeak>();
            foreach (var leak in space.Leaks.Where(leak => leak.opening).Concat(space.Glazed))
            {
                // Glass that never opens or breaks is a wall, as a door's leaf that never opens: no probes at it.
                if (leak.glazed && !PaneOpens(leak, geometry, sources))
                    continue;
                // So is an opening to the outside that a leaf which never opens fills (a static door in an outer wall: Level_Plan's
                // Door_08_Static entrances got 4 to 8 probes each, on both faces), as a portal between rooms is.
                if (!leak.glazed && LeafCloses(leak, geometry, sources, spans))
                    continue;
                open.Add(leak);
            }
            foreach (var leak in WholeOpenings(open))
                AddOpeningProbes(space, geometry, sources, settings, candidates, leak);
        }

        // One opening's probes, on the room's side and, where light passes it, on its outer face. As a doorway: a narrow
        // opening one line in its middle, a wide one both jambs. A low one, whose two heights would stand a step apart, one
        // height in its middle: the light hardly changes between them.
        private static void AddOpeningProbes(ProbeSpaceAnalysis space, ProbeGeometryIndex geometry, IReadOnlyList<ProbeGeometrySource> sources, ProbeCandidateSettings settings,
            List<ProbeCandidate> candidates, ProbeSpaceLeak leak)
        {
            bool oneLine = leak.width <= settings.PortalOneLine;
            string what = $"{OpeningKind(leak)} ({space.Zones[leak.roomZone].name}), {leak.width:0.00}×{leak.top - leak.bottom:0.00} m: ";
            foreach (float jamb in oneLine ? new[] { 0f } : new[] { -leak.width * .5f, leak.width * .5f })
                foreach (var (purpose, height, level) in OpeningHeights(leak, settings))
                {
                    var (room, outside) = OpeningPair(space, geometry, sources, settings, leak, jamb, height, purpose);
                    var middle = room;
                    // A bar or a mullion stands in the middle of a window of two sashes and hides the outer face from the
                    // line there: the line of one sash then, the first with its outer face in sight.
                    if (oneLine && outside == null)
                        (room, outside) = SashPair(space, geometry, sources, settings, leak, height, purpose, room);
                    string line = oneLine ? "middle" : "jamb";
                    if (room != middle)
                        line = "middle of a sash";
                    room.reason = $"{what}{line}, {level}";
                    candidates.Add(room);
                    if (outside == null)
                        continue;
                    outside.sourceRoom = room.zone;
                    outside.sourceRoomPoint = room.position;
                    outside.reason = room.reason + ", the outer face";
                    outside.pair = candidates.Count - 1;
                    room.pair = candidates.Count;
                    candidates.Add(outside);
                }
        }

        private static string OpeningKind(ProbeSpaceLeak leak)
        {
            if (leak.glazed)
                return leak.window ? "Glazed window" : "Glazed door";
            return (leak.window ? "Window" : "Opening") + " to the outside or into a part of the scene that is switched off";
        }

        private static (ProbeCandidatePurpose purpose, float height, string level)[] OpeningHeights(ProbeSpaceLeak leak, ProbeCandidateSettings settings)
        {
            if (leak.top - leak.bottom - 2f * settings.Offset < settings.OpeningOneHeight)
                return new[] { (ProbeCandidatePurpose.WindowLow, (leak.bottom + leak.top) * .5f, "middle") };
            return new[]
            {
                (ProbeCandidatePurpose.WindowLow, leak.bottom + settings.Offset, leak.window ? "sill" : "bottom"),
                (ProbeCandidatePurpose.WindowHigh, leak.top - settings.Offset, "lintel"),
            };
        }

        // The line of one sash, for an opening whose middle line has no outer face: the first of the two with one, else the
        // middle's own room side, or a sash's where the middle was refused.
        private static (ProbeCandidate room, ProbeCandidate outside) SashPair(ProbeSpaceAnalysis space, ProbeGeometryIndex geometry,
            IReadOnlyList<ProbeGeometrySource> sources, ProbeCandidateSettings settings, ProbeSpaceLeak leak, float height, ProbeCandidatePurpose purpose, ProbeCandidate room)
        {
            foreach (float side in new[] { -.25f, .25f })
            {
                var (beside, face) = OpeningPair(space, geometry, sources, settings, leak, side * leak.width, height, purpose);
                if (face != null)
                    return (beside, face);
                if (room.status == ProbeCandidateStatus.Rejected)
                    room = beside;
            }
            return (room, null);
        }

        // The probe on the room's side of an opening at a line across it, and the one on its outer face (null: none, the place
        // on the room's side was refused, the glass isolates or the face is out of sight).
        private static (ProbeCandidate room, ProbeCandidate outside) OpeningPair(ProbeSpaceAnalysis space, ProbeGeometryIndex geometry,
            IReadOnlyList<ProbeGeometrySource> sources, ProbeCandidateSettings settings, ProbeSpaceLeak leak, float line, float height, ProbeCandidatePurpose purpose)
        {
            var start = leak.center + leak.along * line;
            start.y = height;
            bool onJamb = Mathf.Abs(line) > leak.width * .45f;
            // Between the jambs no wall is near to keep the probe out of the reveal: it stands as deep in the room as the one
            // on a jamb would, in front of the wall's face.
            float depth = onJamb ? 0f : JambDepth(space, geometry, settings, leak, height, purpose);
            var room = PlaceOnSide(space, geometry, settings, start + leak.inward * depth, leak.inward, leak.roomZone, purpose);
            if (room.status == ProbeCandidateStatus.Rejected || leak.glazed && settings.GlassIsolates)
                return (room, null);
            // On a jamb the outer face's line stands off it by the offset, so the line from the room's probe passes the jamb
            // and does not graze it.
            var outer = onJamb ? start - leak.along * (Mathf.Sign(line) * Mathf.Min(settings.Offset, leak.width * .25f)) : start;
            return (room, PlaceOutside(space, geometry, sources, settings, room.position, outer, -leak.inward,
                purpose == ProbeCandidatePurpose.WindowLow ? ProbeCandidatePurpose.WindowOutsideLow : ProbeCandidatePurpose.WindowOutsideHigh));
        }

        // How much deeper than the offset the places at an opening's jambs stand in the room, off its plane: the wall's face
        // there. The shallower of the two, as a wardrobe by one jamb pushes that one further in.
        private static float JambDepth(ProbeSpaceAnalysis space, ProbeGeometryIndex geometry, ProbeCandidateSettings settings, ProbeSpaceLeak leak, float height,
            ProbeCandidatePurpose purpose)
        {
            float depth = float.MaxValue;
            foreach (float jamb in new[] { -leak.width * .5f, leak.width * .5f })
            {
                var start = leak.center + leak.along * jamb;
                start.y = height;
                var place = PlaceOnSide(space, geometry, settings, start, leak.inward, leak.roomZone, purpose);
                if (place.status != ProbeCandidateStatus.Rejected)
                    depth = Mathf.Min(depth, Vector3.Dot(place.position - leak.center, leak.inward) - settings.Offset);
            }
            return depth < float.MaxValue ? Mathf.Max(0f, depth) : 0f;
        }

        // A window's bar, between two of its lights: how far apart two lights of one window stand.
        internal const float WindowBar = .25f;
        // How far the edges of two lights of one window may be out of line: under a cell of the grid they are read on. The
        // sashes of a window share their sill and lintel; windows in a row, each its own height, do not.
        internal const float InLine = .04f;

        // The openings as the light passes them: the lights of one window (its sashes beside a mullion, the transom light over
        // them, the frame read once more as a whole) are one opening over them all, with one set of jamb probes, not a set per
        // light (a real level's two-sash window with a transom light held 16 probes in a box 0.7 × 1.3 × 1.4 m). Two lights
        // are of one window when they are in one room's wall, in one plane, both with glass or both without, and together
        // make a rectangle: side by side across a bar with their sills and lintels in line, one over the other across a bar
        // with their jambs in line, or one within the other. What they make is a light in its turn, so two sashes and then
        // the transom over both join; windows of different heights in a row, a pier's width apart, stay each its own opening
        // (joined by nearness alone, a real level's row of four basement windows became one opening 5.4 m wide with probes at
        // one end only; with lintels 0.08 m out of line allowed, three of them still one of 4.1 m). The joined opening is a window only when every light is.
        internal static List<ProbeSpaceLeak> WholeOpenings(IReadOnlyList<ProbeSpaceLeak> openings)
        {
            var whole = openings.Select(opening => (box: opening, parts: new List<ProbeSpaceLeak> { opening })).ToList();
            for (bool joined = true; joined;)
            {
                joined = false;
                for (int a = 0; a < whole.Count && !joined; a++)
                    for (int b = a + 1; b < whole.Count && !joined; b++)
                    {
                        // Every light of the one in the plane of every light of the other, by either's own depth: steps of
                        // a bar from light to light do not add up to another plane, whichever light is met first.
                        var others = whole[b].parts;
                        if (!OneWindow(whole[a].box, whole[b].box)
                            || whole[a].parts.Any(part => others.Any(other => Mathf.Abs(Vector3.Dot(other.center - part.center, part.inward)) > WindowBar
                                || Mathf.Abs(Vector3.Dot(other.center - part.center, other.inward)) > WindowBar)))
                            continue;
                        var parts = whole[a].parts;
                        parts.AddRange(whole[b].parts);
                        whole[a] = (Over(parts), parts);
                        whole.RemoveAt(b);
                        joined = true;
                    }
            }
            return whole.Select(opening => opening.box).ToList();
        }

        // The opening over the lights of one window, in the frame of the largest of them: the others lie in its plane.
        private static ProbeSpaceLeak Over(List<ProbeSpaceLeak> parts)
        {
            var main = parts[0];
            foreach (var part in parts)
                if (part.width * (part.top - part.bottom) > main.width * (main.top - main.bottom))
                    main = part;
            float from = float.MaxValue, to = float.MinValue;
            var bounds = main.bounds;
            foreach (var part in parts)
            {
                float at = Vector3.Dot(part.center - main.center, main.along);
                from = Mathf.Min(from, at - part.width * .5f);
                to = Mathf.Max(to, at + part.width * .5f);
                bounds.Encapsulate(part.bounds);
            }
            float bottom = parts.Min(part => part.bottom), top = parts.Max(part => part.top);
            var center = main.center + main.along * ((from + to) * .5f);
            center.y = (bottom + top) * .5f;
            return new ProbeSpaceLeak
            {
                bounds = bounds, cells = parts.Sum(part => part.cells), zone = main.zone, opening = main.opening,
                window = parts.All(part => part.window), glazed = main.glazed,
                inward = main.inward, roomZone = main.roomZone, floor = main.floor, center = center, along = main.along,
                width = to - from, bottom = bottom, top = top,
            };
        }

        // The same for both orders of the two: each is measured in the other's frame as well as its own.
        internal static bool OneWindow(ProbeSpaceLeak a, ProbeSpaceLeak b)
        {
            // A light with glass and one without are not joined: the light passes them differently, and the outer face's probe
            // of the open one must not be looked for through the other's pane.
            if (a.roomZone != b.roomZone || a.glazed != b.glazed || Vector3.Dot(a.inward, b.inward) < .95f)
                return false;
            return Rectangle(a, b) && Rectangle(b, a);
        }

        // In the frame of `one`: `other` beside it, over or under it, or one within the other, their edges in line by a bar.
        private static bool Rectangle(ProbeSpaceLeak one, ProbeSpaceLeak other)
        {
            var between = other.center - one.center;
            if (Mathf.Abs(Vector3.Dot(between, one.inward)) > WindowBar)
                return false;
            float at = Vector3.Dot(between, one.along);
            float left = at - other.width * .5f + one.width * .5f, right = at + other.width * .5f - one.width * .5f;
            float under = other.bottom - one.bottom, above = other.top - one.top;
            bool jambs = Mathf.Abs(left) <= InLine && Mathf.Abs(right) <= InLine;
            bool heights = Mathf.Abs(under) <= InLine && Mathf.Abs(above) <= InLine;
            float apart = Mathf.Abs(at) - (one.width + other.width) * .5f;
            float over = Mathf.Max(one.bottom, other.bottom) - Mathf.Min(one.top, other.top);
            if (heights && apart <= WindowBar || jambs && over <= WindowBar)
                return true;
            // One within the other: the frame read as a whole round its lights.
            bool within = left >= -WindowBar && right <= WindowBar && under >= -WindowBar && above <= WindowBar;
            bool round = left <= WindowBar && right >= -WindowBar && under <= WindowBar && above >= -WindowBar;
            return within || round;
        }

        // A window is no corner of the room and no piece of furniture: the corners of its reveal (the sill and the lintel between
        // the jambs), the edges of its jambs and its frame and trim get no probes of their own. The light through it is
        // what its jamb probes are for, and a window whose glass never opens is a wall. A door or an opening down to the floor
        // keeps them: its jambs are corners of the room's floor.
        internal const string InWindow = "In the reveal or on the frame of a window: no corner of the room, no furniture";
        // Out of the opening's plane to the outside; and the thickest wall whose room side is looked for.
        private const float RevealDepth = .5f;
        private const float ThickestWall = .6f;
        // How far under a window's sill and over its top a jamb's probes of the same storey stand: to the floor and
        // the ceiling of its room, never to the storey under or over it.
        private const float UnderSill = 1.2f;
        private const float OverLintel = .8f;

        internal static void LeaveWindowsToTheirOwnProbes(ProbeSpaceAnalysis space, ProbeGeometryIndex geometry, ProbeCandidateSettings settings, List<ProbeCandidate> candidates)
        {
            // Round the opening: a frame and its trim on the wall, a probe an offset over the frame's top or under its sill.
            float margin = settings.Offset * 2f + space.Grid.CellSize * 3f;
            // Each with how far its wall's room side stands from its plane: to there and a frame's probe further the window runs.
            var windows = space.Leaks.Where(leak => leak.opening).Concat(space.Glazed).Where(leak => leak.window)
                .Select(window => (window, inner: RoomSide(window, geometry, space.Grid.CellSize) + margin)).ToList();
            if (windows.Count == 0)
                return;
            foreach (var candidate in candidates.Where(candidate => candidate.status != ProbeCandidateStatus.Rejected && OfTheGeometry(candidate.purpose)))
            {
                // A jamb's edge is found as a convex corner of the wall and its probes stand at the floor and the ceiling.
                bool anyHeight = candidate.purpose == ProbeCandidatePurpose.ProtrusionLow || candidate.purpose == ProbeCandidatePurpose.ProtrusionHigh;
                if (windows.Any(entry => InReveal(entry.window, candidate.found, margin, entry.inner, anyHeight)
                    || InReveal(entry.window, candidate.position, margin, entry.inner, anyHeight)))
                    Reject(candidate, InWindow);
            }
        }

        // How far towards the room the wall's room side stands from the opening's plane, read beside a jamb at the opening's
        // middle height: through the wall from outside, then back from ThickestWall further in. 0 with no wall met.
        private static float RoomSide(ProbeSpaceLeak window, ProbeGeometryIndex geometry, float cell)
        {
            if (geometry == null)
                return 0f;
            float best = 0f;
            foreach (float side in new[] { -1f, 1f })
            {
                var beside = window.center + window.along * (side * (window.width * .5f + cell * 2f));
                beside.y = (window.bottom + window.top) * .5f;
                if (!geometry.Ray(beside - window.inward * RevealDepth, window.inward, RevealDepth + ThickestWall, out var outer))
                    continue;
                float near = outer.distance - RevealDepth;
                float far = near + ThickestWall;
                float inner = geometry.Ray(beside + window.inward * far, -window.inward, ThickestWall, out var back) ? far - back.distance : near;
                best = Mathf.Max(best, inner);
            }
            return best;
        }

        private static bool OfTheGeometry(ProbeCandidatePurpose purpose) =>
            purpose == ProbeCandidatePurpose.CornerLow || purpose == ProbeCandidatePurpose.CornerHigh
            || purpose == ProbeCandidatePurpose.ProtrusionLow || purpose == ProbeCandidatePurpose.ProtrusionHigh
            || purpose == ProbeCandidatePurpose.FurnitureTop || purpose == ProbeCandidatePurpose.FurnitureLow || purpose == ProbeCandidatePurpose.FurnitureEdge;

        // Within the window's rectangle in its wall plane and the margin round it, from RevealDepth outside the plane to
        // `inner` on the room's side; `anyHeight`: under and over it too, as far as its own storey goes.
        private static bool InReveal(ProbeSpaceLeak window, Vector3 point, float margin, float inner, bool anyHeight)
        {
            var off = point - window.center;
            float depth = Vector3.Dot(off, window.inward);
            float under = anyHeight ? Mathf.Max(margin, UnderSill) : margin;
            float over = anyHeight ? Mathf.Max(margin, OverLintel) : margin;
            return point.y > window.bottom - under && point.y < window.top + over
                && Mathf.Abs(Vector3.Dot(off, window.along)) < window.width * .5f + margin
                && depth > -RevealDepth && depth < inner;
        }

        // Whether a glazed opening's pane opens in play (ProbeGeometrySource.opens: a breakable pane, a window on its network):
        // lines across the opening at its middle and its quarters, the glass they meet. With no glass met the opening is taken
        // to open, so a pane the lines miss keeps its probes.
        private static readonly float[] PaneSamples = { 0f, -.2f, .2f, -.4f, .4f };

        // A leaf that never opens across an opening to the outside: on each of three lines across its width, two of three rays
        // through its plane meet a piece of a leaf's size that is no glass, does not open and stands over half the opening's height.
        // A sofa or a wardrobe in front of the doorway or a wall past it is no leaf: too large, too low, too deep, off the
        // opening's plane, or not met on every line.
        internal static bool LeafCloses(ProbeSpaceLeak leak, ProbeGeometryIndex geometry, IReadOnlyList<ProbeGeometrySource> sources, ProbeGroupSpans spans)
        {
            float height = leak.top - leak.bottom;
            if (leak.width <= 0f || height <= 0f)
                return false;
            float reach = LeafDepth + .3f;
            foreach (float u in new[] { -.3f, 0f, .3f })
            {
                int hits = 0;
                foreach (float t in new[] { .25f, .5f, .75f })
                {
                    var from = leak.center + leak.along * (u * leak.width) + leak.inward * reach;
                    from.y = Mathf.Lerp(leak.bottom, leak.top, t);
                    if (geometry.Ray(from, -leak.inward, reach * 2f, out var hit, source => sources[source].kind != ProbeGeometryClass.Glass && !sources[source].opens)
                        && ClosesOpening(sources[hit.source].groupBounds, leak.width + .1f, height)
                        // A panel in the opening's plane, as between two rooms: a wardrobe standing just inside the opening is none.
                        && spans.Thin(sources[hit.source], leak.inward) && spans.InPlane(sources[hit.source], leak.center, leak.inward))
                        hits++;
                }
                if (hits < 2)
                    return false;
            }
            return true;
        }

        // A door's leaf standing as furniture in a wall (a static door, a panel of one): thin across, as tall as a door, no
        // wider than a double door. Standing in a wall (InWall) it is part of that wall and gets no probes of its own round its corners
        // (Level_Plan: 105 probes over the corners of door models, 90 over their tops).
        internal static bool IsDoorPanel(ProbeGeometrySource source)
        {
            var e = source.groupExtents;
            return 2f * Mathf.Min(e.x, e.z) <= LeafDepth && 2f * e.y >= DoorPanelMinHeight && 2f * Mathf.Max(e.x, e.z) <= DoorPanelMaxWidth;
        }

        internal const float DoorPanelMinHeight = 1.7f, DoorPanelMaxWidth = 3f;

        // How far past a panel's end its wall's jamb may stand.
        internal const float DoorPanelJambReach = .4f;

        // The panel stands in a wall: along its width the shell is met past both of its ends, at a third and two thirds of its
        // height (the jambs of its opening). A shallow bookcase in the room's middle, or against one wall, has none on a side.
        internal static bool InWall(ProbeGeometrySource source, ProbeGeometryIndex geometry, IReadOnlyList<ProbeGeometrySource> sources)
        {
            var e = source.groupExtents;
            bool alongX = e.x >= e.z;
            var along = source.groupRotation * (alongX ? Vector3.right : Vector3.forward);
            float reach = (alongX ? e.x : e.z) + DoorPanelJambReach;
            foreach (float sign in new[] { -1f, 1f })
            {
                bool met = false;
                foreach (float t in new[] { -1f / 3f, 1f / 3f })
                    met |= geometry.Ray(source.groupCenter + Vector3.up * (t * e.y), along * sign, reach, out _, index => sources[index].kind == ProbeGeometryClass.Architecture);
                if (!met)
                    return false;
            }
            return true;
        }

        internal static bool PaneOpens(ProbeSpaceLeak leak, ProbeGeometryIndex geometry, IReadOnlyList<ProbeGeometrySource> sources)
        {
            const float reach = .6f;
            bool met = false;
            float middle = (leak.bottom + leak.top) * .5f;
            // Five lines each way: a sash a fifth of the opening wide is met by one of them.
            foreach (float along in PaneSamples)
            {
                foreach (float up in PaneSamples)
                {
                    var from = leak.center + leak.along * (along * leak.width) + leak.inward * reach;
                    from.y = middle + up * (leak.top - leak.bottom);
                    if (!geometry.Ray(from, -leak.inward, reach * 2f, out var hit, source => sources[source].kind == ProbeGeometryClass.Glass))
                        continue;
                    if (sources[hit.source].opens)
                        return true;
                    met = true;
                }
            }
            return !met;
        }

        // The outer face of an opening: from its plane outwards (through a reveal as deep as OutsideReach) to the first point
        // past the room's enclosed space that is free of geometry by the offset and seen from the room's probe through the
        // opening. Null when there is none: the outside is a wall of the next building, a balcony's rail.
        private static ProbeCandidate PlaceOutside(ProbeSpaceAnalysis space, ProbeGeometryIndex geometry, IReadOnlyList<ProbeGeometrySource> sources, ProbeCandidateSettings settings,
            Vector3 room, Vector3 start, Vector3 outward, ProbeCandidatePurpose purpose)
        {
            var grid = space.Grid;
            float clearance = settings.Offset - settings.ClearanceTolerance;
            for (float along = settings.Offset; along <= OutsideReach + 1e-4f; along += grid.CellSize)
            {
                var point = start + outward * along;
                if (!grid.TryCell(point, out int cell))
                    return null;
                // The room's own enclosed air, or something solid: not yet out.
                if (space.Blocked(cell) || space.Has(cell, ProbeCellStates.Free) && !space.Has(cell, ProbeCellStates.Leak))
                    continue;
                // Seen through the pane of a glazed window; a pane that separates light hides it.
                var towards = point - room;
                if (geometry.Nearest(point, clearance, out _)
                    || geometry.Ray(room, towards.normalized, towards.magnitude - .002f, out _, source => sources[source].kind != ProbeGeometryClass.Glass || settings.GlassIsolates))
                    continue;
                return new ProbeCandidate { position = point, found = point, purpose = purpose };
            }
            return null;
        }

        // How deep a wall an opening's outer face is looked for through: a thick masonry wall with its reveal and sill.
        private const float OutsideReach = 1.2f;

        internal static bool IsOutside(ProbeCandidatePurpose purpose) =>
            purpose == ProbeCandidatePurpose.WindowOutsideLow || purpose == ProbeCandidatePurpose.WindowOutsideHigh;

        // Walks away from the portal plane, and up by at most the lift for a raised floor, to a point of the zone's reachable volume
        // at the offset from the real triangles; then the same a little further into the opening (along `inward`, at most `inset`)
        // where the jamb line is against a wall. Of all such points the one nearest to the ideal (on the jamb line, the offset in
        // front of the wall) wins; moving into the opening or off the floor counts double moving off the wall. Clearance by the
        // triangles, not the voxel distance: a turned grid moves the voxels' edge by a cell, and the choice must not jump with it.
        private static ProbeCandidate PlaceOnSide(ProbeSpaceAnalysis space, ProbeGeometryIndex geometry, ProbeCandidateSettings settings,
            Vector3 start, Vector3 direction, int zone, ProbeCandidatePurpose purpose, Vector3 inward = default, float inset = 0f)
        {
            var grid = space.Grid;
            float step = grid.CellSize;
            bool low = purpose == ProbeCandidatePurpose.PortalLow || purpose == ProbeCandidatePurpose.WindowLow;
            var tries = new List<(float cost, Vector3 point)>();
            for (float shift = 0f; shift <= inset + 1e-4f; shift += step)
                for (float lift = 0f; lift <= settings.PortalLift + 1e-4f; lift += step)
                    for (float along = settings.Offset; along <= settings.PortalSearch + 1e-4f; along += step)
                    {
                        var point = start + inward * shift + direction * along + Vector3.up * (low ? lift : -lift);
                        tries.Add(((along - settings.Offset) * (along - settings.Offset) + 2f * (shift * shift + lift * lift), point));
                    }
            // Rigid rotations round an exact 0.13 m boundary to 0.12999983 m in the DoorTrim fixture.
            // Ten micrometres absorb float arithmetic noise; Check still enforces MinClearance afterwards.
            const float clearanceRoundoff = .00001f;
            float clearance = settings.Offset - settings.ClearanceTolerance - clearanceRoundoff;
            foreach (var (_, point) in tries.OrderBy(entry => entry.cost))
            {
                if (!ReachableNear(space, geometry, point, out int index) || space.ReachZone[index] != zone || geometry.Nearest(point, clearance, out _))
                    continue;
                return new ProbeCandidate { position = point, found = point, zone = space.Zones[zone].name, purpose = purpose };
            }
            return new ProbeCandidate
            {
                position = start + direction * settings.Offset,
                found = start + direction * settings.Offset,
                zone = space.Zones[zone].name,
                purpose = purpose,
                status = ProbeCandidateStatus.Rejected,
                check = $"No place on this side of the opening at {settings.Offset:0.00} m from the surfaces within {settings.PortalSearch:0.00} m",
            };
        }

        // A walkable portal is its Portal cells; a closed one is the architecture-enclosed space of its two zones inside its bounds.
        internal static List<int> PortalCells(ProbeSpaceAnalysis space, ProbeSpacePortal portal, bool closed)
        {
            var grid = space.Grid;
            var bounds = portal.localBounds;
            bounds.Expand(grid.CellSize * 2f);
            // Only the cells round the box, in the order of the grid's index.
            var min = (bounds.min - grid.Origin) / grid.CellSize;
            var max = (bounds.max - grid.Origin) / grid.CellSize;
            int fromX = Mathf.Max(0, Mathf.FloorToInt(min.x) - 1), toX = Mathf.Min(grid.SizeX - 1, Mathf.FloorToInt(max.x) + 1);
            int fromY = Mathf.Max(0, Mathf.FloorToInt(min.y) - 1), toY = Mathf.Min(grid.SizeY - 1, Mathf.FloorToInt(max.y) + 1);
            int fromZ = Mathf.Max(0, Mathf.FloorToInt(min.z) - 1), toZ = Mathf.Min(grid.SizeZ - 1, Mathf.FloorToInt(max.z) + 1);
            var cells = new List<int>();
            for (int y = fromY; y <= toY; y++)
                for (int z = fromZ; z <= toZ; z++)
                    for (int x = fromX; x <= toX; x++)
                    {
                        int index = grid.Index(x, y, z);
                        if (closed ? !space.Shell[index] : !space.Has(index, ProbeCellStates.Portal))
                            continue;
                        if (!bounds.Contains(grid.ToLocal(grid.Center(index))))
                            continue;
                        int zone = closed ? space.ZoneBelow[index] : space.ReachZone[index];
                        if (zone == portal.zoneA || zone == portal.zoneB)
                            cells.Add(index);
                    }
            return cells;
        }

        // Largest-variance direction of the points in plan (2×2 covariance, closed form).
        private static Vector3 PrincipalHorizontalAxis(List<Vector3> points, Vector3 center)
        {
            float xx = 0f, xz = 0f, zz = 0f;
            foreach (var point in points)
            {
                float dx = point.x - center.x, dz = point.z - center.z;
                xx += dx * dx; xz += dx * dz; zz += dz * dz;
            }
            float angle = .5f * Mathf.Atan2(2f * xz, xx - zz);
            return new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle));
        }

        private static int ZoneAt(ProbeSpaceAnalysis space, short[] zoneOf, Vector3 point) =>
            space.Grid.TryCell(point, out int index) ? zoneOf[index] : ProbeSpaceAnalysis.NoFloor;

        private static string ZoneName(ProbeSpaceAnalysis space, int index)
        {
            int zone = space.ReachZone[index];
            return zone >= 0 ? space.Zones[zone].name : null;
        }

        // spec §7 against the real triangles: in the reachable volume, outside solids, with clearance. A small correction away from the
        // nearest surface is allowed if the segment does not cross geometry and stays in the same zone.
        internal static void Check(ProbeSpaceAnalysis space, ProbeGeometryIndex geometry, ProbeCandidate candidate, ProbeCandidateSettings settings)
        {
            if (candidate.status != ProbeCandidateStatus.Rejected && !settings.InVolume(candidate.position))
            {
                Reject(candidate, "Outside the calculation's volume");
                return;
            }
            Place(space, geometry, candidate, settings);
            if (candidate.status == ProbeCandidateStatus.Accepted)
            {
                candidate.position += Jitter(space.Grid, candidate.position);
                if (!settings.InVolume(candidate.position))
                    Reject(candidate, "Outside the calculation's volume");
                else if (InCollider(space, candidate.position))
                    Reject(candidate, "In a collider the player collides with (a door leaf, a collider wider than its model)");
            }
        }

        // A door's object (its leaf and frame) is about as large as its opening: an object whose box holds an opening's middle
        // and is no more than this much wider or higher than it. A holder of a whole floor's props holds every doorway's
        // middle and is no door.
        internal const float LeafMargin = 1f;

        internal static bool LeafFits(Bounds group, float width, float height) =>
            Mathf.Max(group.size.x, group.size.z) <= width + LeafMargin && group.size.y <= height + LeafMargin;

        // How deep a door leaf is at most across its opening (a leaf with its frame and handles): a cabinet is deeper.
        internal const float LeafDepth = .3f;

        // A panel whose extent along an opening's normal runs from min to max: no deeper than a leaf.
        internal static bool Thin(float min, float max) => max - min <= LeafDepth;

        // A panel of that extent standing in the opening's plane (at plane along the normal): the plane crosses it, so it is
        // in the doorway, not a shallow cabinet in front of it. A leaf hung on one face of a thick wall stands off the
        // opening's middle plane by up to half a leaf's depth.
        internal static bool InPlane(float min, float max, float plane) =>
            plane >= min - .5f * LeafDepth && plane <= max + .5f * LeafDepth;

        // A leaf of a door across an opening width × height: it fits the opening and stands over half its height.
        internal static bool ClosesOpening(Bounds group, float width, float height) =>
            LeafFits(group, width, height) && group.size.y >= height * .5f;

        // Where a probe may not stand, as the open space's ProbeRun.ColliderTest has it: touching a collider. Here by the cells
        // the colliders the player collides with touch (ProbeSpaceAnalysis.Collision, a cell ~ the test's 5 cm), so a room's
        // probes are held to it on the worker, every stage's alike (Check is the one way a room's probe is accepted).
        internal static bool InCollider(ProbeSpaceAnalysis space, Vector3 point) =>
            space.Grid.TryCell(point, out int cell) && space.Collision[cell] != 0;

        // The probes of a rectangular room lie on one sphere (its corners), where the Delaunay tetrahedralization is not unique and
        // Unity picks a split that depends on the orientation in the world. A smooth shift under a millimetre in the grid's axes
        // (the walls') makes the split unique and the same for the room turned in the world. It is part of the probe position,
        // so the baked set is tetrahedralized the way it was checked.
        private static Vector3 Jitter(ProbeVoxelGrid grid, Vector3 position)
        {
            var l = grid.ToLocal(position);
            var shift = new Vector3(Mathf.Sin(1.31f * l.x + 2.17f * l.z + .71f * l.y), Mathf.Sin(1.73f * l.y + .91f * l.x + 2.93f * l.z),
                Mathf.Sin(2.37f * l.z + 1.13f * l.y + 1.97f * l.x));
            return grid.ToWorldDirection(shift * .0005f);
        }

        // In the reachable volume: the point's cell, or a face neighbour seen from the point without crossing a triangle (not the
        // other side of a zero-thickness partition). The volume's edge is a voxel edge; one cell of slack keeps a point on it from
        // being in or out depending on how the grid is turned. `cell` is the reachable one.
        internal static bool ReachableNear(ProbeSpaceAnalysis space, ProbeGeometryIndex geometry, Vector3 point, out int cell)
        {
            var grid = space.Grid;
            if (!grid.TryCell(point, out cell))
                return false;
            if (space.Has(cell, ProbeCellStates.Reachable))
                return true;
            grid.Coordinates(cell, out int x, out int y, out int z);
            foreach (var (dx, dy, dz) in new[] { (1, 0, 0), (-1, 0, 0), (0, 1, 0), (0, -1, 0), (0, 0, 1), (0, 0, -1) })
            {
                int nx = x + dx, ny = y + dy, nz = z + dz;
                if (nx < 0 || ny < 0 || nz < 0 || nx >= grid.SizeX || ny >= grid.SizeY || nz >= grid.SizeZ)
                    continue;
                int next = grid.Index(nx, ny, nz);
                if (space.Has(next, ProbeCellStates.Reachable) && geometry.Visible(point, grid.Center(next)))
                {
                    cell = next;
                    return true;
                }
            }
            return false;
        }

        private static void Place(ProbeSpaceAnalysis space, ProbeGeometryIndex geometry, ProbeCandidate candidate, ProbeCandidateSettings settings)
        {
            if (candidate.status == ProbeCandidateStatus.Rejected)
                return;
            var grid = space.Grid;
            if (IsOutside(candidate.purpose))
            {
                PlaceInAir(geometry, candidate, settings, grid.Rotation);
                return;
            }
            if (!ReachableNear(space, geometry, candidate.position, out int cell))
            {
                Reject(candidate, "Outside the reachable volume");
                return;
            }
            int zone = space.ReachZone[cell];
            candidate.zone ??= zone >= 0 ? space.Zones[zone].name : null;
            if (OutsideRoomBox(space, candidate, settings) is string box)
            {
                Reject(candidate, $"Outside the box of its room {candidate.zone} ({box}): the space above a stairwell or past an opening is another room's");
                return;
            }
            if (InsideSolid(geometry, candidate.position, grid.Rotation))
            {
                Reject(candidate, "Inside a closed body: most rays from the point end on the back of surfaces");
                return;
            }

            if (!geometry.Nearest(candidate.position, 2f, out var hit))
            {
                candidate.status = ProbeCandidateStatus.Accepted;
                candidate.check = "No surface within 2 m";
                return;
            }
            candidate.clearance = hit.distance;
            if (Vector3.Dot(candidate.position - hit.point, hit.normal) < -.001f)
            {
                candidate.status = ProbeCandidateStatus.Ambiguous;
                candidate.check = "The nearest surface faces away: possibly inside an object";
                return;
            }
            if (hit.distance >= settings.Offset - settings.ClearanceTolerance)
            {
                candidate.status = ProbeCandidateStatus.Accepted;
                candidate.check = $"Clearance {hit.distance:0.000} m";
                return;
            }

            var away = (candidate.position - hit.point).normalized;
            float shift = Mathf.Min(settings.MaxCorrection, settings.Offset - hit.distance);
            var moved = candidate.position + away * shift;
            bool movable = shift > 0f && geometry.Visible(candidate.position, moved)
                && grid.TryCell(moved, out int movedCell) && space.Has(movedCell, ProbeCellStates.Reachable) && space.ReachZone[movedCell] == zone
                && geometry.Nearest(moved, 2f, out var movedHit) && movedHit.distance > hit.distance;
            if (movable)
            {
                geometry.Nearest(moved, 2f, out var after);
                candidate.position = moved;
                candidate.clearance = after.distance;
                candidate.status = after.distance >= settings.MinClearance ? ProbeCandidateStatus.Accepted : ProbeCandidateStatus.Rejected;
                candidate.check = $"Moved {shift:0.000} m off the surface, clearance {after.distance:0.000} m";
                return;
            }
            if (hit.distance >= settings.MinClearance)
            {
                candidate.status = ProbeCandidateStatus.Accepted;
                candidate.check = $"Clearance {hit.distance:0.000} m is less than wanted, cannot be moved";
                return;
            }
            Reject(candidate, $"Clearance {hit.distance:0.000} m is less than {settings.MinClearance:0.00} m, cannot be moved");
        }

        // A probe in free air outside the rooms (the outer face of a window): out of every body and off the surfaces by the
        // minimum clearance; it is not moved, PlaceOutside chose the place.
        private static void PlaceInAir(ProbeGeometryIndex geometry, ProbeCandidate candidate, ProbeCandidateSettings settings, Quaternion axes)
        {
            if (InsideSolid(geometry, candidate.position, axes))
            {
                Reject(candidate, "Inside a closed body: most rays from the point end on the back of surfaces");
                return;
            }
            bool near = geometry.Nearest(candidate.position, 2f, out var hit);
            candidate.clearance = near ? hit.distance : -1f;
            if (near && hit.distance < settings.MinClearance)
            {
                Reject(candidate, $"Clearance {hit.distance:0.000} m is less than {settings.MinClearance:0.00} m");
                return;
            }
            candidate.status = ProbeCandidateStatus.Accepted;
            candidate.check = near ? $"In the air outside, clearance {hit.distance:0.000} m" : "In the air outside, no surface within 2 m";
        }

        // A probe belongs inside the box of its room's walls (by a cell and the offset): the reachable volume of a stairwell
        // runs on up under the next flight, and a corner's other end found there is the room above's. Null when inside.
        internal static string OutsideRoomBox(ProbeSpaceAnalysis space, ProbeCandidate candidate, ProbeCandidateSettings settings)
        {
            var room = space.Zones.Find(zone => zone.name == candidate.zone);
            if (room == null || room.bounds.size == Vector3.zero)
                return null;
            var box = room.bounds;
            box.Expand(2f * (settings.Offset + space.Grid.CellSize));
            return box.Contains(candidate.position) ? null : $"{room.bounds.min:F2} – {room.bounds.max:F2}";
        }

        private static readonly Vector3[] InsideRays = Enumerable.Range(0, 14).Select(i => i < 6
            ? new[] { Vector3.right, Vector3.left, Vector3.up, Vector3.down, Vector3.forward, Vector3.back }[i]
            : new Vector3((i & 1) == 0 ? 1f : -1f, (i & 2) == 0 ? 1f : -1f, (i & 4) == 0 ? 1f : -1f).normalized).ToArray();

        // Inside a closed body most rays first meet a surface from behind (meshes are one-sided, normals outward). One nearest
        // surface is not enough: inside a column standing on the floor the floor can be the nearest one.
        internal static bool InsideSolid(ProbeGeometryIndex geometry, Vector3 point, Quaternion axes)
        {
            int hits = 0, back = 0;
            foreach (var axial in InsideRays)
            {
                var direction = axes * axial;
                if (!geometry.Ray(point, direction, 100f, out var hit))
                    continue;
                hits++;
                if (Vector3.Dot(direction, hit.normal) > 0f)
                    back++;
            }
            return back * 2 > hits;
        }

        internal static void Reject(ProbeCandidate candidate, string why)
        {
            candidate.status = ProbeCandidateStatus.Rejected;
            candidate.check = why;
        }

        // Minimum distance between compatible candidates: same zone and in sight of each other (no geometry between), which includes
        // probes along one axis, e.g. a corner and a jamb probe on the same wall line. Earlier candidates win, so portal pairs
        // outrank corners; a pair is removed only together with its partner. A pair of lamps uses the larger of the two thresholds.
        // Both limits are applied while the accepted set is built, so a rejected lamp can never suppress a later candidate.
        internal static void ApplySpacing(ProbeGeometryIndex geometry, List<ProbeCandidate> candidates, ProbeCandidateSettings settings, ProbeSourceFilter walls = null)
        {
            bool Visible(Vector3 a, Vector3 b) => walls == null ? geometry.Visible(a, b) : !geometry.Ray(a, (b - a).normalized, (b - a).magnitude - .002f, out _, walls);
            for (int j = 0; j < candidates.Count; j++)
            {
                if (candidates[j].status != ProbeCandidateStatus.Accepted)
                    continue;
                for (int i = 0; i < j; i++)
                {
                    var kept = candidates[i];
                    if (kept.status != ProbeCandidateStatus.Accepted || kept.zone != candidates[j].zone)
                        continue;
                    bool lamps = kept.purpose == ProbeCandidatePurpose.Lamp && candidates[j].purpose == ProbeCandidatePurpose.Lamp;
                    float spacing = lamps ? Mathf.Max(settings.MinSpacing, settings.LampSpacing) : settings.MinSpacing;
                    float squared = (kept.position - candidates[j].position).sqrMagnitude;
                    if (squared >= spacing * spacing || !Visible(kept.position, candidates[j].position))
                        continue;
                    string why = lamps && settings.LampSpacing >= settings.MinSpacing
                        ? $"The same pool of light as #{i} ({Mathf.Sqrt(squared):0.00} m away, closer than {spacing:0.00} m)"
                        : $"Closer than {spacing:0.00} m to #{i} ({Mathf.Sqrt(squared):0.00} m), in line of sight";
                    Reject(candidates[j], why);
                    int partner = candidates[j].pair;
                    if (partner >= 0 && candidates[partner].status != ProbeCandidateStatus.Rejected)
                        Reject(candidates[partner], $"Its pair #{j} was removed by the minimum distance");
                    break;
                }
            }
        }

        // One corner of a room is one vertical of probes, low and high. The voxels find a physical corner as several clusters
        // where trims, a threshold, a post or a skirting step it, and OtherEnd adds the far end of a corner whose end the voxels
        // found too: on the real scene 50 pairs of one room's corner probes stood 0.37-0.6 m apart, past the minimum spacing.
        // Corner probes of one room and one end (low or high) closer than CornerJoin in plan and CornerJoinHeight in height, in
        // sight of each other through the shell and large furniture, are one corner: the one found first stays (the voxels'
        // corners come before the other ends), the one with more cells first among those. A jamb's probe of the room counts
        // as the corner where they meet: the opening's pair is placed for it.
        internal static void JoinCorners(ProbeGeometryIndex geometry, List<ProbeCandidate> candidates, ProbeCandidateSettings settings, ProbeSourceFilter walls)
        {
            bool Low(ProbeCandidate candidate) => candidate.purpose == ProbeCandidatePurpose.CornerLow || candidate.purpose == ProbeCandidatePurpose.PortalLow;
            bool Corner(ProbeCandidate candidate) => candidate.purpose == ProbeCandidatePurpose.CornerLow || candidate.purpose == ProbeCandidatePurpose.CornerHigh;
            bool Jamb(ProbeCandidate candidate) => candidate.purpose == ProbeCandidatePurpose.PortalLow || candidate.purpose == ProbeCandidatePurpose.PortalHigh;
            var kept = new List<int>();
            for (int j = 0; j < candidates.Count; j++)
            {
                var candidate = candidates[j];
                if (candidate.status != ProbeCandidateStatus.Accepted || !Corner(candidate) && !Jamb(candidate))
                    continue;
                if (Corner(candidate))
                {
                    foreach (int i in kept)
                    {
                        var other = candidates[i];
                        if (other.status != ProbeCandidateStatus.Accepted || other.zone != candidate.zone || Low(other) != Low(candidate))
                            continue;
                        var offset = candidate.position - other.position;
                        if (new Vector2(offset.x, offset.z).magnitude >= settings.CornerJoin || Mathf.Abs(offset.y) >= settings.CornerJoinHeight
                            || geometry.Ray(other.position, offset.normalized, offset.magnitude - .002f, out _, walls))
                            continue;
                        Reject(candidate, Jamb(other)
                            ? $"The corner of the opening by #{i}: its jamb's probe stands for it ({offset.magnitude:0.00} m)"
                            : $"The same corner as #{i} ({offset.magnitude:0.00} m): one corner, one vertical of probes");
                        break;
                    }
                }
                if (candidate.status == ProbeCandidateStatus.Accepted)
                    kept.Add(j);
            }
        }

        // Earlier candidates win: portal pairs are generated first.
        internal static void MarkDuplicates(List<ProbeCandidate> candidates, ProbeCandidateSettings settings)
        {
            float limit = settings.DuplicateDistance * settings.DuplicateDistance;
            for (int i = 0; i < candidates.Count; i++)
            {
                if (candidates[i].status != ProbeCandidateStatus.Accepted)
                    continue;
                for (int j = i + 1; j < candidates.Count; j++)
                {
                    if (candidates[j].status == ProbeCandidateStatus.Accepted && (candidates[i].position - candidates[j].position).sqrMagnitude <= limit)
                        Reject(candidates[j], $"A duplicate of candidate {i}");
                }
            }
        }
    }
    // The vertices of the objects that can be a door leaf, by object (group and its centre), read once for a calculation: an object's extent along
    // a direction measured on its own geometry, as a door leaf turned with its building is thin along its opening's normal
    // while its box in the world's axes is not.
    internal sealed class ProbeGroupSpans
    {
        // The largest object measured, by its box's diagonal: a double door's model with its frame.
        private const float MaxObject = 5f;

        private readonly Dictionary<(string group, Vector3 center), List<Vector3>> points = new Dictionary<(string, Vector3), List<Vector3>>();

        public ProbeGroupSpans(ProbeTriangle[] triangles, IReadOnlyList<ProbeGeometrySource> sources)
        {
            foreach (var triangle in triangles)
            {
                if (triangle.source < 0 || triangle.source >= sources.Count)
                    continue;
                var source = sources[triangle.source];
                // Only what can be a leaf: no glass, and no piece of the shell larger than a door's model.
                if (source.kind == ProbeGeometryClass.Glass || source.groupBounds.size.magnitude > MaxObject)
                    continue;
                if (!points.TryGetValue((source.group, source.groupCenter), out var list))
                    points[(source.group, source.groupCenter)] = list = new List<Vector3>();
                list.Add(triangle.a);
                list.Add(triangle.b);
                list.Add(triangle.c);
            }
        }

        // The object's extent along the direction, from its lowest to its highest vertex; its box's when no triangle is read.
        public (float min, float max) Span(ProbeGeometrySource source, Vector3 direction)
        {
            if (!points.TryGetValue((source.group, source.groupCenter), out var list) || list.Count == 0)
            {
                float half = .5f * (Mathf.Abs(source.groupBounds.size.x * direction.x) + Mathf.Abs(source.groupBounds.size.y * direction.y)
                    + Mathf.Abs(source.groupBounds.size.z * direction.z));
                float middle = Vector3.Dot(source.groupBounds.center, direction);
                return (middle - half, middle + half);
            }
            float min = float.MaxValue, max = float.MinValue;
            foreach (var point in list)
            {
                float along = Vector3.Dot(point, direction);
                min = Mathf.Min(min, along);
                max = Mathf.Max(max, along);
            }
            return (min, max);
        }

        public bool Thin(ProbeGeometrySource source, Vector3 normal)
        {
            var (min, max) = Span(source, normal);
            return ProbeCandidateGenerator.Thin(min, max);
        }

        public bool InPlane(ProbeGeometrySource source, Vector3 point, Vector3 normal)
        {
            var (min, max) = Span(source, normal);
            return ProbeCandidateGenerator.InPlane(min, max, Vector3.Dot(point, normal));
        }
    }
}
