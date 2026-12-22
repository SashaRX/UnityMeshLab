using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    // A place the geometry reads as inside a room (ProbePlaceKind.Room: a ceiling over it, walls on most sides, little sky):
    // its column on the open space's grid and its floor and ceiling.
    internal struct ProbeRoomCell
    {
        // The sides a wall thinner than a column closes towards the next column (ProbeOutdoorSurface.MarkRoomWalls).
        public const byte WallPlusX = 1, WallMinusX = 2, WallPlusZ = 4, WallMinusZ = 8;

        public int x, z;
        public float floor, ceiling;
        public byte walled;
        // How much the floor rises over one column towards +x and +z (a ramp's slope; 0 on a flat floor): a step to the next
        // column is measured from the floor's own slope, as ProbeOutdoorSurface measures it.
        public float riseX, riseZ;

        // The sides (the Wall bits) where the player steps out to a place that is no room's: the street, a covered street
        // (ProbeOutdoorSurface.MarkRoomWalls). A room is closed on most of its edge; what stands open along it is none.
        public byte open;
        // The object the place is under when that object is no wider than a vehicle and no part of the shell (a bus, a
        // trailer, a container: ProbeOutdoorSurface.Classify), as a number of its own; -1: none.
        public int cover;

        public ProbeRoomCell(int x, int z, float floor, float ceiling, byte walled = 0, float riseX = 0f, float riseZ = 0f, byte open = 0, int cover = -1)
        {
            this.x = x;
            this.z = z;
            this.floor = floor;
            this.ceiling = ceiling;
            this.walled = walled;
            this.riseX = riseX;
            this.riseZ = riseZ;
            this.open = open;
            this.cover = cover;
        }
    }

    // A room found from the geometry alone: its places, its shape as boxes over them (an L, U or T shaped room in several, a
    // room at a slant to the world's axes in boxes turned along its walls, none reaching over a neighbour's places), and the
    // world box around them all, up to its ceiling.
    internal sealed class ProbeFoundRoom
    {
        public List<int> Cells = new List<int>();
        public List<ProbeTurnedBox> Boxes = new List<ProbeTurnedBox>();
        // The edges of the room's places where no place of the room is next, at their floor, in pairs (a line from each even
        // point to the next): its footprint as the Scene view draws it. Not at the ceiling: under a sloped or broken roof (a
        // tent, a ruin) those lines float in the air in pieces and read as something else.
        public Vector3[] Outline = Array.Empty<Vector3>();
        public Bounds Box;
        public float Area;

        // Whether a point is in the room's shape (in one of its boxes), not merely in the box around it.
        public bool Contains(Vector3 point)
        {
            foreach (var box in Boxes)
                if (box.Contains(point))
                    return true;
            return false;
        }
    }

    // The scene's own room (zone) a found room lies in: its key, the share of the room's places in it, and how many zones hold
    // any of them (more than one: the room reaches over a zone's edge, or the zones split what the geometry reads as one room).
    internal struct ProbeRoomZoneMatch
    {
        public string zone;
        public float share;
        public int zones;
        // Every zone that holds any of the room's places, by key in ordinal order (zone among them): a zone a room reaches
        // into holds a room found, even where another zone holds more of it.
        public string[] keys;
    }

    // How rooms are told apart.
    internal sealed class ProbeRoomFinderSettings
    {
        // A passage no wider than this is a doorway between two rooms; a wider one joins them.
        public float DoorWidth = 1.8f;
        // A floor one column further up or down than this is another storey's (or a step too high to walk).
        public float StepHeight = .4f;
        // Rooms smaller than this, in square metres, are left to the open space (a niche, a shaft, a cupboard).
        public float MinArea = 2f;
        // The box reaches this far past the outermost places: the walls stand beyond them.
        public float WallMargin = .3f;
        // The box's top over the highest floor when a ceiling is not found under this (an atrium's sky light).
        public float MaxHeight = 8f;
        // A room is closed along its edge: with more than this share of its edge open to places of no room (the strip under
        // a facade's balconies, the shade of a bush, the ground beside a truck) it is none and stays the open space's.
        public float MaxOpenEdge = .3f;
        // With this share of its places under one object no wider than a vehicle (ProbeRoomCell.cover: a bus, a trailer, a
        // container) it is the inside of that object, not a room: the open space's.
        public float OneObjectShare = .9f;
    }

    // Rooms from the places the geometry reads as inside one, with no names, prefixes or areas: the places are joined where a
    // player steps from one to the next column (the four sides; a thin wall between closes a side), then split at doorways.
    // A doorway is a passage no wider than DoorWidth: a place whose clearance (the distance from its centre or the middle of
    // a side it is joined across to the nearest edge of the room places: a side with no place next to it, a step, or a thin
    // wall) is over half of DoorWidth is in a room's core (a doorway has none, a doorway in a thin wall included), each core is
    // a room, and every other place goes to the core it reaches first walking over the places. Places no core reaches (a corridor narrower than a doorway, a small room)
    // are a room of their own. On the grid a passage is measured to a column: one a column narrower than DoorWidth may keep
    // two rooms joined. Pure data: safe on a worker.
    internal static class ProbeRoomFinder
    {
        static readonly int[] Dx = { 1, -1, 0, 0 };
        static readonly int[] Dz = { 0, 0, 1, -1 };
        static readonly byte[] Side = { ProbeRoomCell.WallPlusX, ProbeRoomCell.WallMinusX, ProbeRoomCell.WallPlusZ, ProbeRoomCell.WallMinusZ };
        static readonly byte[] Opposite = { ProbeRoomCell.WallMinusX, ProbeRoomCell.WallPlusX, ProbeRoomCell.WallMinusZ, ProbeRoomCell.WallPlusZ };

        // origin: the centre of the column (0, 0); a cell's column is (x, z) columnSize apart from it.
        public static List<ProbeFoundRoom> Find(IReadOnlyList<ProbeRoomCell> cells, float columnSize, Vector3 origin, ProbeRoomFinderSettings settings,
            CancellationToken cancel = default)
        {
            var rooms = new List<ProbeFoundRoom>();
            int count = cells.Count;
            if (count == 0 || columnSize <= 0f)
                return rooms;
            var sides = Neighbours(cells, settings.StepHeight);
            var neighbours = new List<int>[count];
            for (int i = 0; i < count; i++)
            {
                neighbours[i] = new List<int>(4);
                foreach (int j in sides[i])
                    if (j >= 0) neighbours[i].Add(j);
            }
            cancel.ThrowIfCancellationRequested();

            // The cores: the places through which a passage wider than a doorway runs. A place's clearance is how far its centre,
            // or the middle of a side it is joined on, stands from the nearest edge of the room places (a wall, thin or not, a
            // place of no room), the edges looked for among the places a few steps away; the middle of a side catches a passage
            // of an even number of columns, whose middle lies between two. Twice the clearance is the passage's width.
            var core = new bool[count];
            var wide = new byte[count]; // the sides (Side bits) a passage wider than a doorway crosses
            float half = settings.DoorWidth * .5f / columnSize;
            int reach = Mathf.CeilToInt(half) + 1;
            var near = new Dictionary<int, int>();
            var queue = new Queue<int>();
            var faces = new List<Vector4>();
            for (int i = 0; i < count; i++)
            {
                if ((i & 0x3FF) == 0)
                    cancel.ThrowIfCancellationRequested();
                near.Clear();
                faces.Clear();
                near[i] = 0;
                queue.Enqueue(i);
                while (queue.Count > 0)
                {
                    int a = queue.Dequeue();
                    AddFaces(cells[a], sides[a], faces);
                    if (near[a] >= reach) continue;
                    foreach (int b in neighbours[a])
                        if (!near.ContainsKey(b))
                        {
                            near[b] = near[a] + 1;
                            queue.Enqueue(b);
                        }
                }
                var cell = cells[i];
                float clearance = Clearance(cell.x, cell.z, faces);
                for (int d = 0; d < 4; d++)
                {
                    if (sides[i][d] < 0) continue;
                    float sx = cell.x + Dx[d] * .5f, sz = cell.z + Dz[d] * .5f;
                    float across = Clearance(sx, sz, faces);
                    clearance = Mathf.Max(clearance, across);
                    // Along the side, up to its ends: the middle of an opening of an even number of columns is at a side's end.
                    across = Mathf.Max(across, Mathf.Max(Clearance(sx - Dz[d] * .5f, sz - Dx[d] * .5f, faces), Clearance(sx + Dz[d] * .5f, sz + Dx[d] * .5f, faces)));
                    if (across > half + 1e-4f)
                        wide[i] |= Side[d];
                }
                core[i] = clearance > half + 1e-4f;
            }

            var label = new int[count];
            for (int i = 0; i < count; i++) label[i] = -1;
            int labels = 0;
            for (int i = 0; i < count; i++)
            {
                if (label[i] >= 0 || !core[i]) continue;
                label[i] = labels;
                queue.Enqueue(i);
                while (queue.Count > 0)
                {
                    int a = queue.Dequeue();
                    for (int d = 0; d < 4; d++)
                    {
                        // Two cores are one only where the side between them is wide enough: two places either side of a
                        // doorway may each be deep enough in, the doorway between them still narrower than DoorWidth.
                        int b = sides[a][d];
                        if (b >= 0 && label[b] < 0 && core[b] && ((wide[a] & Side[d]) != 0 || (wide[b] & Opposite[d]) != 0))
                        {
                            label[b] = labels;
                            queue.Enqueue(b);
                        }
                    }
                }
                labels++;
            }

            // Every other place to the core it reaches first, all cores growing together; a doorway's places are split between
            // its two rooms at its middle.
            for (int i = 0; i < count; i++)
                if (label[i] >= 0) queue.Enqueue(i);
            while (queue.Count > 0)
            {
                int a = queue.Dequeue();
                foreach (int b in neighbours[a])
                    if (label[b] < 0)
                    {
                        label[b] = label[a];
                        queue.Enqueue(b);
                    }
            }
            labels = FlightsInOneRoom(cells, neighbours, core, label, labels, settings.StepHeight * .25f);
            FlightsToTheirFoot(cells, neighbours, core, label, labels, settings.StepHeight * .25f, queue);
            // Places no core reached: joined as they touch, each piece a room.
            for (int i = 0; i < count; i++)
            {
                if (label[i] >= 0) continue;
                label[i] = labels;
                queue.Enqueue(i);
                while (queue.Count > 0)
                {
                    int a = queue.Dequeue();
                    foreach (int b in neighbours[a])
                        if (label[b] < 0)
                        {
                            label[b] = labels;
                            queue.Enqueue(b);
                        }
                }
                labels++;
            }
            cancel.ThrowIfCancellationRequested();

            var found = new ProbeFoundRoom[labels];
            for (int i = 0; i < count; i++)
                (found[label[i]] ??= new ProbeFoundRoom()).Cells.Add(i);
            float cellArea = columnSize * columnSize;
            for (int r = 0; r < found.Length; r++)
                if (!IsRoom(found[r].Cells, cells, sides, settings))
                    found[r].Cells.Clear();
            // The rooms' places by column: a room's box never takes a column where another room's place stands at a height
            // the box reaches (from the lowest floor to the highest ceiling of the room's places it stands over); a room on the
            // storey over or under it does not keep its boxes apart, nor does it keep the box over the room's flight of stairs
            // (which reaches to the storey's height) from the box over the rest of the room below the storey. Places too few to be a room (MinArea: a table's or a counter's top, a step)
            // are none: no box is made for them, and a room's box goes over them as over its own floor.
            var byColumn = new Dictionary<(int x, int z), List<int>>();
            for (int i = 0; i < count; i++)
            {
                if (found[label[i]].Cells.Count == 0 || found[label[i]].Cells.Count * cellArea < settings.MinArea)
                    continue;
                var key = (cells[i].x, cells[i].z);
                if (!byColumn.TryGetValue(key, out var here))
                {
                    here = new List<int>(1);
                    byColumn.Add(key, here);
                }
                here.Add(i);
            }
            for (int r = 0; r < found.Length; r++)
            {
                var room = found[r];
                room.Area = room.Cells.Count * cellArea;
                if (room.Cells.Count == 0 || room.Area < settings.MinArea) continue;
                int self = r;
                room.Boxes = ShapeOf(room.Cells, cells, columnSize, origin, settings, new ProbeForeignColumns(
                    (x, z, low, high) => byColumn.TryGetValue((x, z), out var here)
                        && here.Any(i => label[i] != self && cells[i].floor < high && Top(cells[i], settings) > low), cells, settings));
                room.Outline = OutlineOf(room.Cells, cells, columnSize, origin, settings);
                room.Box = room.Boxes[0].Bounds;
                foreach (var box in room.Boxes)
                    room.Box.Encapsulate(box.Bounds);
                rooms.Add(room);
            }
            return rooms;
        }

        // Whether a place stands on a flight of stairs or a steep ramp: a place it is joined to lies lower than it by more than
        // `rise`, and another higher. The first and the last tread have a neighbour on one side only, and so has the edge of
        // a podium a step high.
        static bool OnSteps(int place, IReadOnlyList<ProbeRoomCell> cells, List<int>[] neighbours, float rise)
        {
            bool lower = false, higher = false;
            float floor = cells[place].floor;
            foreach (int other in neighbours[place])
            {
                lower |= cells[other].floor < floor - rise;
                higher |= cells[other].floor > floor + rise;
            }
            return lower && higher;
        }

        // A flight wider than a doorway in places (at its foot, at a turn) has a core in each, with a narrower run of treads
        // between them: two rooms of nothing but steps, the flight cut between them. A room whose whole core stands on steps
        // is no room of its own beside a room it touches from above: it joins that room, the lowest of them, the highest such
        // room first, so the pieces of one flight end as one room. A room with any level floor in its core is left alone, and
        // so is a flight with no room under it. Returns the number of rooms left, numbered 0 on.
        static int FlightsInOneRoom(IReadOnlyList<ProbeRoomCell> cells, List<int>[] neighbours, bool[] core, int[] label, int labels, float rise)
        {
            var steps = new bool[labels];
            var floorOf = new float[labels];
            if (!ReadCores(cells, neighbours, core, label, rise, steps, floorOf))
                return labels;
            var into = new int[labels];
            for (int r = 0; r < labels; r++) into[r] = r;
            foreach (int r in Enumerable.Range(0, labels).Where(room => steps[room]).OrderByDescending(room => floorOf[room]).ThenBy(room => room))
            {
                int best = RoomUnder(r, neighbours, label, into, floorOf);
                if (best >= 0)
                    into[r] = best;
            }
            var number = new int[labels];
            int left = 0;
            for (int r = 0; r < labels; r++)
                number[r] = into[r] == r ? left++ : -1;
            if (left == labels)
                return labels;
            for (int i = 0; i < label.Length; i++)
                if (label[i] >= 0)
                    label[i] = number[Root(into, label[i])];
            return left;
        }

        // Each core room's lowest core floor, and whether its whole core stands on steps; false: no room's does.
        static bool ReadCores(IReadOnlyList<ProbeRoomCell> cells, List<int>[] neighbours, bool[] core, int[] label, float rise, bool[] steps, float[] floorOf)
        {
            for (int r = 0; r < steps.Length; r++)
            {
                steps[r] = true;
                floorOf[r] = float.PositiveInfinity;
            }
            for (int i = 0; i < cells.Count; i++)
            {
                if (!core[i] || label[i] < 0) continue;
                int r = label[i];
                floorOf[r] = Mathf.Min(floorOf[r], cells[i].floor);
                steps[r] = steps[r] && OnSteps(i, cells, neighbours, rise);
            }
            return steps.Any(flight => flight);
        }

        // The room a room joined into another stands for.
        static int Root(int[] into, int room)
        {
            while (into[room] != room) room = into[room];
            return room;
        }

        // The room a room touches whose core lies lower than its own, the lowest of them (of two as low, the first); -1: none.
        static int RoomUnder(int room, List<int>[] neighbours, int[] label, int[] into, float[] floorOf)
        {
            int best = -1;
            for (int i = 0; i < label.Length; i++)
            {
                if (label[i] < 0 || Root(into, label[i]) != room) continue;
                foreach (int other in neighbours[i].Where(place => label[place] >= 0).Select(place => Root(into, label[place])))
                    if (other != room && floorOf[other] < floorOf[room] && (best < 0 || (floorOf[other], other).CompareTo((floorOf[best], best)) < 0))
                        best = other;
            }
            return best;
        }

        // A flight of stairs between two storeys has no core of its own (it is narrower than a doorway, or its places are OnSteps) and the growth from
        // the rooms at its foot and at its head met halfway up it: the room upstairs took the upper half. A flight is part
        // of the room it rises from (its box holds the whole flight, as the room's walls do): a place lower than the floor
        // of its room's core (by more than `below`) is given instead to a room not above it that reaches it over such places,
        // the room at the flight's foot. A place no such room reaches (steps down from a room to nowhere) keeps its room.
        // Cores never move, so storeys stay separate rooms. labels: the cores' rooms, 0 to labels - 1.
        static void FlightsToTheirFoot(IReadOnlyList<ProbeRoomCell> cells, List<int>[] neighbours, bool[] core, int[] label, int labels, float below,
            Queue<int> queue)
        {
            int count = cells.Count;
            var floorOf = new float[labels];
            for (int r = 0; r < labels; r++) floorOf[r] = float.PositiveInfinity;
            for (int i = 0; i < count; i++)
                if (core[i] && label[i] >= 0)
                    floorOf[label[i]] = Mathf.Min(floorOf[label[i]], cells[i].floor);
            var was = new int[count];
            bool any = false;
            for (int i = 0; i < count; i++)
            {
                was[i] = label[i];
                if (!core[i] && label[i] >= 0 && cells[i].floor < floorOf[label[i]] - below)
                {
                    label[i] = -1;
                    any = true;
                }
            }
            if (!any)
                return;
            queue.Clear();
            for (int i = 0; i < count; i++)
                if (label[i] >= 0) queue.Enqueue(i);
            while (queue.Count > 0)
            {
                int a = queue.Dequeue();
                foreach (int b in neighbours[a])
                    if (label[b] < 0 && floorOf[label[a]] <= cells[b].floor + below)
                    {
                        label[b] = label[a];
                        queue.Enqueue(b);
                    }
            }
            for (int i = 0; i < count; i++)
                if (label[i] < 0) label[i] = was[i];
        }

        // Whether the places joined as one are a room: closed along most of their edge (MaxOpenEdge) and not the inside of one
        // object no wider than a vehicle (OneObjectShare). An edge is a side with no place of a room next to it.
        internal static bool IsRoom(List<int> room, IReadOnlyList<ProbeRoomCell> cells, int[][] sides, ProbeRoomFinderSettings settings)
        {
            int edge = 0, open = 0;
            var covers = new Dictionary<int, int>();
            foreach (int i in room)
            {
                CountEdge(cells[i], sides[i], ref edge, ref open);
                int cover = cells[i].cover;
                if (cover < 0) continue;
                covers.TryGetValue(cover, out int n);
                covers[cover] = n + 1;
            }
            if (edge > 0 && open > settings.MaxOpenEdge * edge)
                return false;
            return covers.Count == 0 || covers.Values.Max() < settings.OneObjectShare * room.Count;
        }

        // A place's sides with no place of a room next to them, and those of them open to the street.
        static void CountEdge(ProbeRoomCell cell, int[] sides, ref int edge, ref int open)
        {
            for (int s = 0; s < 4; s++)
            {
                if (sides[s] >= 0) continue;
                edge++;
                if ((cell.open & Side[s]) != 0) open++;
            }
        }

        // A place's neighbours by side (+x, -x, +z, -z; -1: none): the place of the column beside it whose floor is nearest its
        // own within a step, with no wall between (on either side).
        static int[][] Neighbours(IReadOnlyList<ProbeRoomCell> cells, float step)
        {
            var byColumn = new Dictionary<(int, int), List<int>>();
            for (int i = 0; i < cells.Count; i++)
            {
                var key = (cells[i].x, cells[i].z);
                if (!byColumn.TryGetValue(key, out var list)) byColumn[key] = list = new List<int>(1);
                list.Add(i);
            }
            var result = new int[cells.Count][];
            for (int i = 0; i < cells.Count; i++)
            {
                var cell = cells[i];
                var sides = new[] { -1, -1, -1, -1 };
                for (int d = 0; d < 4; d++)
                {
                    if ((cell.walled & Side[d]) != 0 || !byColumn.TryGetValue((cell.x + Dx[d], cell.z + Dz[d]), out var there)) continue;
                    float bestGap = float.MaxValue;
                    foreach (int j in there)
                    {
                        if ((cells[j].walled & Opposite[d]) != 0) continue;
                        float rise = cells[j].floor - cell.floor;
                        float bySlopeHere = cell.riseX * Dx[d] + cell.riseZ * Dz[d];
                        float bySlopeThere = cells[j].riseX * Dx[d] + cells[j].riseZ * Dz[d];
                        float gap = Mathf.Min(Mathf.Abs(rise - bySlopeHere), Mathf.Abs(rise - bySlopeThere));
                        if (gap <= step && gap < bestGap)
                        {
                            sides[d] = j;
                            bestGap = gap;
                        }
                    }
                }
                result[i] = sides;
            }
            return result;
        }

        // The edges of a place where it is joined to no place, as segments in columns (x0, z0, x1, z1).
        static void AddFaces(ProbeRoomCell cell, int[] sides, List<Vector4> faces)
        {
            float x = cell.x, z = cell.z;
            if (sides[0] < 0) faces.Add(new Vector4(x + .5f, z - .5f, x + .5f, z + .5f));
            if (sides[1] < 0) faces.Add(new Vector4(x - .5f, z - .5f, x - .5f, z + .5f));
            if (sides[2] < 0) faces.Add(new Vector4(x - .5f, z + .5f, x + .5f, z + .5f));
            if (sides[3] < 0) faces.Add(new Vector4(x - .5f, z - .5f, x + .5f, z - .5f));
        }

        // The distance in columns from a point to the nearest of the edges; none: no edge near.
        static float Clearance(float x, float z, List<Vector4> faces)
        {
            float best = float.MaxValue;
            foreach (var f in faces)
            {
                float dx = f.z - f.x, dz = f.w - f.y;
                float t = Mathf.Clamp01(((x - f.x) * dx + (z - f.y) * dz) / (dx * dx + dz * dz));
                float ex = x - f.x - t * dx, ez = z - f.y - t * dz;
                best = Mathf.Min(best, Mathf.Sqrt(ex * ex + ez * ez));
            }
            return best;
        }

        // A room's places as few boxes: runs of columns along x, a run joined with the runs of the same span in the rows after
        // it; then joined into few large boxes, the whole room one box where it fills it well (JoinPieces). Each box from the
        // lowest floor to the highest ceiling of its own places. A room at a slant to the world's axes (its walls a staircase of
        // columns) is laid out again on columns turned along its walls (TurnOf), and takes those boxes when they are fewer.
        // foreign: a column where another room's place stands at a height a box of this room reaches, which that box does not take (null: none).
        static List<ProbeTurnedBox> ShapeOf(List<int> members, IReadOnlyList<ProbeRoomCell> cells, float columnSize, Vector3 origin, ProbeRoomFinderSettings settings,
            ProbeForeignColumns foreign = null)
        {
            // Two places of a room over one column (one over the other) stand in the same box.
            var columns = new Dictionary<(int x, int z), List<int>>();
            foreach (int i in members)
            {
                var key = (cells[i].x, cells[i].z);
                if (!columns.TryGetValue(key, out var stack))
                    columns.Add(key, stack = new List<int>());
                stack.Add(i);
            }
            var straight = Pieces(columns, columnSize, foreign, settings.MinArea)
                .Select(piece => BoxOf(piece, 0f, Vector2.zero, cells, columnSize, origin, settings)).ToList();
            if (straight.Count == 1)
                return straight;
            float yaw = TurnOf(columns.Keys);
            if (Mathf.Abs(yaw) < ProbeTurnedBox.StraightYaw)
                return straight;
            var turned = TurnedShape(columns, yaw, PhaseOf(columns.Keys, yaw), cells, columnSize, origin, settings, foreign);
            return turned != null && turned.Count < straight.Count ? turned : straight;
        }

        // The room's places on columns turned by yaw about the grid's origin (null: a turned column of the room lies over a
        // column of another room alone, which no box may take): each turned column is the room's where the
        // middle of it stands in a column of the room (another room's where it stands in one of another's), so the turned
        // columns follow the walls the world's columns step along.
        static List<ProbeTurnedBox> TurnedShape(Dictionary<(int x, int z), List<int>> columns, float yaw, Vector2 phase, IReadOnlyList<ProbeRoomCell> cells,
            float columnSize, Vector3 origin, ProbeRoomFinderSettings settings, ProbeForeignColumns foreign)
        {
            int minI = int.MaxValue, minK = int.MaxValue, maxI = int.MinValue, maxK = int.MinValue;
            foreach (var (x, z) in columns.Keys)
            {
                var local = Turn(x, z, -yaw) - phase;
                minI = Math.Min(minI, Mathf.FloorToInt(local.x) - 1);
                maxI = Math.Max(maxI, Mathf.CeilToInt(local.x) + 1);
                minK = Math.Min(minK, Mathf.FloorToInt(local.y) - 1);
                maxK = Math.Max(maxK, Mathf.CeilToInt(local.y) + 1);
            }
            var turned = new Dictionary<(int x, int z), List<int>>();
            for (int k = minK; k <= maxK; k++)
                for (int i = minI; i <= maxI; i++)
                {
                    var world = Turn(i + phase.x, k + phase.y, yaw);
                    var column = (Mathf.RoundToInt(world.x), Mathf.RoundToInt(world.y));
                    if (columns.TryGetValue(column, out var stack))
                        turned.Add((i, k), new List<int>(stack));
                }
            // Every column of the room in the turned column its middle falls in: a column no turned middle stands in (the
            // turned columns are as many, not the same) still gives its places, their floors and ceilings, to a box.
            foreach (var pair in columns)
            {
                var local = Turn(pair.Key.x, pair.Key.z, -yaw) - phase;
                var cell = (Mathf.RoundToInt(local.x), Mathf.RoundToInt(local.y));
                if (!turned.TryGetValue(cell, out var stack))
                    turned.Add(cell, new List<int>(pair.Value));
                else
                    foreach (int place in pair.Value)
                        if (!stack.Contains(place))
                            stack.Add(place);
            }
            // A column of another room alone (no place of this room in it) inside the room (this room's columns on three of its
            // sides or four: a hole in it, not a neighbour past a slanted wall) whose middle a turned column of this room holds:
            // the turned columns would take it into a box as the world's never do. The room keeps its straight boxes.
            if (foreign != null)
                foreach (var pair in turned)
                {
                    var (i, k) = pair.Key;
                    var (low, high) = foreign.Span(pair.Value);
                    var middle = Turn(i + phase.x, k + phase.y, yaw);
                    for (int x = Mathf.FloorToInt(middle.x) - 1; x <= Mathf.CeilToInt(middle.x) + 1; x++)
                        for (int z = Mathf.FloorToInt(middle.y) - 1; z <= Mathf.CeilToInt(middle.y) + 1; z++)
                        {
                            if (columns.ContainsKey((x, z)) || !foreign.At(x, z, low, high) || OwnBeside(x, z) < 3)
                                continue;
                            // Its middle in the turned column: the column is in it, not beside it past a slanted wall.
                            var local = Turn(x, z, -yaw) - phase;
                            if (Mathf.Abs(local.x - i) < .5f && Mathf.Abs(local.y - k) < .5f)
                                return null;
                        }
                }
            int OwnBeside(int x, int z) => (columns.ContainsKey((x + 1, z)) ? 1 : 0) + (columns.ContainsKey((x - 1, z)) ? 1 : 0)
                + (columns.ContainsKey((x, z + 1)) ? 1 : 0) + (columns.ContainsKey((x, z - 1)) ? 1 : 0);
            // Another room's turned column, no join reaching over it: one of this room's where a column its places stand in is
            // another's too (a room over or under it); any other where the column its middle stands in is another's.
            ProbeForeignColumns turnedForeign = null;
            if (foreign != null)
            {
                var known = new Dictionary<(int x, int z, float low, float high), bool>();
                turnedForeign = foreign.With((i, k, low, high) =>
                {
                    if (known.TryGetValue((i, k, low, high), out bool was))
                        return was;
                    bool any = false;
                    if (turned.TryGetValue((i, k), out var own))
                        any = own.Any(place => foreign.At(cells[place].x, cells[place].z, low, high));
                    else
                    {
                        var world = Turn(i + phase.x, k + phase.y, yaw);
                        any = foreign.At(Mathf.RoundToInt(world.x), Mathf.RoundToInt(world.y), low, high);
                    }
                    known[(i, k, low, high)] = any;
                    return any;
                });
            }
            return Pieces(turned, columnSize, turnedForeign, settings.MinArea, true)
                .Select(piece => BoxOf(piece, yaw, phase, cells, columnSize, origin, settings)).ToList();
        }

        // A point of the grid (in columns, x and z) turned by yaw degrees about the grid's origin, as Quaternion.Euler(0, yaw, 0)
        // turns it (ProbeTurnedBox.World).
        static Vector2 Turn(float x, float z, float yaw)
        {
            float rad = yaw * Mathf.Deg2Rad, cos = Mathf.Cos(rad), sin = Mathf.Sin(rad);
            return new Vector2(x * cos + z * sin, z * cos - x * sin);
        }

        // How far a room's walls stand turned from the world's axes, in degrees (0: along them): the turn of the smallest
        // rectangle round its columns, searched a degree at a time and then a tenth, turns within StraightTurn of the axes taken
        // as none (a ragged room, or one a little off that its straight boxes hold well).
        const float StraightTurn = 3f;

        static float TurnOf(ICollection<(int x, int z)> columns)
        {
            // The corners of the columns along the room's edge are enough for the rectangle round them.
            var points = new List<Vector2>();
            foreach (var (x, z) in columns)
                if (!columns.Contains((x + 1, z)) || !columns.Contains((x - 1, z)) || !columns.Contains((x, z + 1)) || !columns.Contains((x, z - 1)))
                {
                    points.Add(new Vector2(x - .5f, z - .5f));
                    points.Add(new Vector2(x + .5f, z - .5f));
                    points.Add(new Vector2(x - .5f, z + .5f));
                    points.Add(new Vector2(x + .5f, z + .5f));
                }
            float best = 0f, least = AreaAt(0f);
            for (int degree = 1; degree < 90; degree++)
                Try(degree);
            float coarse = best;
            for (float tenth = -.9f; tenth <= .9f; tenth += .1f)
                Try(coarse + tenth);
            // Within StraightTurn of either axis: none.
            float off = Mathf.Repeat(best, 90f);
            if (off < StraightTurn || off > 90f - StraightTurn)
                return 0f;
            // The smaller turn of the two that give the same rectangle.
            return off > 45f ? off - 90f : off;

            void Try(float yaw)
            {
                float area = AreaAt(yaw);
                if (area < least - 1e-4f)
                    (least, best) = (area, yaw);
            }

            float AreaAt(float yaw)
            {
                float minX = float.MaxValue, minZ = float.MaxValue, maxX = float.MinValue, maxZ = float.MinValue;
                foreach (var point in points)
                {
                    var local = Turn(point.x, point.y, -yaw);
                    minX = Mathf.Min(minX, local.x);
                    maxX = Mathf.Max(maxX, local.x);
                    minZ = Mathf.Min(minZ, local.y);
                    maxZ = Mathf.Max(maxZ, local.y);
                }
                return (maxX - minX) * (maxZ - minZ);
            }
        }

        // Where the turned columns stand, as a fraction of a column along the turned axes: their middles in line with the
        // outermost columns' middles, so a turned row along a wall is a row of the room's own columns, not one its wall cuts.
        static Vector2 PhaseOf(ICollection<(int x, int z)> columns, float yaw)
        {
            float minX = float.MaxValue, minZ = float.MaxValue;
            foreach (var (x, z) in columns)
            {
                var local = Turn(x, z, -yaw);
                minX = Mathf.Min(minX, local.x);
                minZ = Mathf.Min(minZ, local.y);
            }
            return new Vector2(Mathf.Repeat(minX, 1f), Mathf.Repeat(minZ, 1f));
        }

        // A room's columns as rectangles of columns, joined into few large ones (JoinPieces).
        static List<ProbeShapePiece> Pieces(Dictionary<(int x, int z), List<int>> columns, float columnSize, ProbeForeignColumns foreign,
            float minArea, bool turned = false)
        {
            var used = new HashSet<(int x, int z)>();
            var pieces = new List<ProbeShapePiece>();
            foreach (var start in columns.Keys.OrderBy(key => key.z).ThenBy(key => key.x))
            {
                if (used.Contains(start))
                    continue;
                int x1 = start.x;
                while (columns.ContainsKey((x1 + 1, start.z)) && !used.Contains((x1 + 1, start.z)))
                    x1++;
                int z1 = start.z;
                while (RowFree(z1 + 1))
                    z1++;
                var piece = new ProbeShapePiece { x0 = start.x, z0 = start.z, x1 = x1, z1 = z1 };
                for (int z = start.z; z <= z1; z++)
                    for (int x = start.x; x <= x1; x++)
                    {
                        used.Add((x, z));
                        piece.members.AddRange(columns[(x, z)]);
                    }
                pieces.Add(piece);

                // The next row joins only with the same run: free over the span, and ending where it ends (a T's bar,
                // wider than its stem, is a box of its own, not the stem's box and two pieces beside it).
                bool RowFree(int z)
                {
                    for (int x = start.x; x <= x1; x++)
                        if (!columns.ContainsKey((x, z)) || used.Contains((x, z)))
                            return false;
                    return !Free(start.x - 1, z) && !Free(x1 + 1, z);
                }

                bool Free(int x, int z) => columns.ContainsKey((x, z)) && !used.Contains((x, z));
            }
            JoinPieces(pieces, columns, columnSize, foreign, minArea, turned);
            return pieces;
        }

        // The columns a box of a room may not take: another room's place stands in the column at a height the box reaches, from
        // the lowest floor to the highest ceiling of the room's places it stands over (BoxOf). At: whether a column is such for
        // a box from low to high.
        sealed class ProbeForeignColumns
        {
            readonly Func<int, int, float, float, bool> at;
            readonly IReadOnlyList<ProbeRoomCell> cells;
            readonly ProbeRoomFinderSettings settings;

            public ProbeForeignColumns(Func<int, int, float, float, bool> at, IReadOnlyList<ProbeRoomCell> cells, ProbeRoomFinderSettings settings)
            {
                this.at = at;
                this.cells = cells;
                this.settings = settings;
            }

            public bool At(int x, int z, float low, float high) => at(x, z, low, high);

            // The same places, asked through another test (columns turned along a room's walls).
            public ProbeForeignColumns With(Func<int, int, float, float, bool> other) => new ProbeForeignColumns(other, cells, settings);

            // Widens low and high to the floors and ceilings of the places.
            public void Reach(List<int> places, ref float low, ref float high)
            {
                foreach (int i in places)
                {
                    low = Mathf.Min(low, cells[i].floor);
                    high = Mathf.Max(high, Top(cells[i], settings));
                }
            }

            public (float low, float high) Span(List<int> places)
            {
                float low = float.MaxValue, high = float.MinValue;
                Reach(places, ref low, ref high);
                return (low, high);
            }
        }

        // A piece of a room's shape: a rectangle of columns and the places in it.
        sealed class ProbeShapePiece
        {
            public int x0, z0, x1, z1;
            public readonly List<int> members = new List<int>();
            public int Columns => (x1 - x0 + 1) * (z1 - z0 + 1);
        }

        // A room's shape as few large boxes, never a pile of small ones in one place. First each piece no larger than
        // SmallPiece square metres (the steps of a wall at a slant, a column left beside a T's bar), smallest first, joins the
        // neighbour it shares the longest side with; then any two neighbours, the longest shared side first; then a piece still
        // smaller than a room (MinArea) its neighbour over up to WholeEmptyShare of columns of none; at last the whole
        // room is one box when that box stands over no more than WholeEmptyShare of columns of none. Every join only where
        // the box round it takes no column of another room (on any floor) and stands over no more than EmptyShare of columns
        // of none (a wall's thickness at a ragged edge): never over a neighbour or out over the street.
        const float SmallPiece = 4f;
        const float EmptyShare = .15f;
        const float WholeEmptyShare = .25f;

        static void JoinPieces(List<ProbeShapePiece> pieces, Dictionary<(int x, int z), List<int>> columns, float columnSize,
            ProbeForeignColumns foreign, float minArea, bool turned)
        {
            float cellArea = columnSize * columnSize;
            // The small pieces, smallest first.
            JoinSmall(pieces, columns, foreign, piece => piece.Columns * cellArea <= SmallPiece, EmptyShare, turned);
            // Any two neighbours, the longest shared side first.
            while (pieces.Count > 1)
            {
                ProbeShapePiece first = null, second = null;
                int longest = 0;
                for (int i = 0; i < pieces.Count; i++)
                    for (int j = i + 1; j < pieces.Count; j++)
                    {
                        int side = SharedSide(pieces[i], pieces[j]);
                        if (side <= longest || !MayCover(Around(pieces[i], pieces[j]), columns, foreign, EmptyShare, turned))
                            continue;
                        (first, second, longest) = (pieces[i], pieces[j], side);
                    }
                if (first == null)
                    break;
                Join(first, second, pieces);
            }
            // What is left smaller than any room (a post of one column at a ragged edge) is no box of its own beside a large one.
            JoinSmall(pieces, columns, foreign, piece => piece.Columns * cellArea < minArea, WholeEmptyShare, turned);
            // The whole room in one box.
            if (pieces.Count > 1)
            {
                var whole = pieces.Aggregate(Around);
                if (MayCover(whole, columns, foreign, WholeEmptyShare, turned))
                {
                    var one = pieces[0];
                    foreach (var other in pieces.Skip(1).ToList())
                        Join(one, other, pieces);
                }
            }
        }

        // Each piece `small` says so of, the smallest first, into the neighbour it shares the longest side with, over no more than
        // `empty` of columns of none; until none joins.
        static void JoinSmall(List<ProbeShapePiece> pieces, Dictionary<(int x, int z), List<int>> columns, ProbeForeignColumns foreign,
            Func<ProbeShapePiece, bool> small, float empty, bool turned)
        {
            bool joined = true;
            while (joined && pieces.Count > 1)
            {
                joined = false;
                foreach (var piece in pieces.Where(small).OrderBy(piece => piece.Columns).ToList())
                {
                    var best = BestNeighbour(piece, pieces, columns, foreign, empty, turned);
                    if (best == null)
                        continue;
                    Join(best, piece, pieces);
                    joined = true;
                    break;
                }
            }
        }

        static ProbeShapePiece BestNeighbour(ProbeShapePiece piece, List<ProbeShapePiece> pieces, Dictionary<(int x, int z), List<int>> columns,
            ProbeForeignColumns foreign, float empty, bool turned)
        {
            ProbeShapePiece best = null;
            int bestSide = 0;
            foreach (var other in pieces)
            {
                if (other == piece)
                    continue;
                int side = SharedSide(piece, other);
                if (side <= bestSide || !MayCover(Around(piece, other), columns, foreign, empty, turned))
                    continue;
                best = other;
                bestSide = side;
            }
            return best;
        }

        static void Join(ProbeShapePiece into, ProbeShapePiece piece, List<ProbeShapePiece> pieces)
        {
            into.x0 = Math.Min(into.x0, piece.x0);
            into.z0 = Math.Min(into.z0, piece.z0);
            into.x1 = Math.Max(into.x1, piece.x1);
            into.z1 = Math.Max(into.z1, piece.z1);
            into.members.AddRange(piece.members);
            pieces.Remove(piece);
        }

        // The rectangle of columns round two pieces (its members none: only its extent is asked).
        static ProbeShapePiece Around(ProbeShapePiece a, ProbeShapePiece b) => new ProbeShapePiece
        {
            x0 = Math.Min(a.x0, b.x0), z0 = Math.Min(a.z0, b.z0), x1 = Math.Max(a.x1, b.x1), z1 = Math.Max(a.z1, b.z1),
        };

        // The columns two pieces touch along (0: they do not touch side to side). Two pieces whose rectangles overlap (a piece a
        // join grew over, the ragged row along a turned room's wall) share the longer side of their overlap and one more: they
        // join before two that only touch.
        static int SharedSide(ProbeShapePiece a, ProbeShapePiece b)
        {
            int overX = Math.Min(a.x1, b.x1) - Math.Max(a.x0, b.x0) + 1, overZ = Math.Min(a.z1, b.z1) - Math.Max(a.z0, b.z0) + 1;
            if (overX > 0 && overZ > 0)
                return Math.Max(overX, overZ) + 1;
            if (a.x1 + 1 == b.x0 || b.x1 + 1 == a.x0)
                return Math.Max(0, Math.Min(a.z1, b.z1) - Math.Max(a.z0, b.z0) + 1);
            if (a.z1 + 1 == b.z0 || b.z1 + 1 == a.z0)
                return Math.Max(0, Math.Min(a.x1, b.x1) - Math.Max(a.x0, b.x0) + 1);
            return 0;
        }

        // Whether a rectangle of columns takes no other room's column (also one this room shares with a room over or under
        // it, on any floor) and no more than `share` of its columns are of none.
        static bool MayCover(ProbeShapePiece rect, Dictionary<(int x, int z), List<int>> columns, ProbeForeignColumns foreign, float share,
            bool turned = false)
        {
            int allowed = Mathf.FloorToInt(rect.Columns * share), empty = 0;
            // The heights the box over the rectangle would reach: those of the room's places in its columns.
            float low = float.MaxValue, high = float.MinValue;
            if (foreign != null)
                for (int z = rect.z0; z <= rect.z1; z++)
                    for (int x = rect.x0; x <= rect.x1; x++)
                        if (columns.TryGetValue((x, z), out var own))
                            foreign.Reach(own, ref low, ref high);
            for (int z = rect.z0; z <= rect.z1; z++)
                for (int x = rect.x0; x <= rect.x1; x++)
                {
                    // Another room's places over or under this room's own (a room upstairs): the joined box would reach them.
                    if (foreign != null && foreign.At(x, z, low, high))
                    {
                        // On turned columns another room's beside this one's on the rectangle's outer row is the sliver its
                        // turned wall cuts off the world's columns (the box's own margin reaches as far): an empty column.
                        bool edge = x == rect.x0 || x == rect.x1 || z == rect.z0 || z == rect.z1;
                        if (!turned || !edge || columns.ContainsKey((x, z)))
                            return false;
                        if (++empty > allowed)
                            return false;
                        continue;
                    }
                    if (columns.ContainsKey((x, z)))
                        continue;
                    if (++empty > allowed)
                        return false;
                }
            return true;
        }


        // Which of the scene's own rooms (its zones, by key, with their boxes) each found room lies in: for each of the room's
        // places, at a body's height over its floor, the smallest zone box around it; the room's zone is the one holding most of
        // its places, with its share of them and how many zones hold any. A room in no zone box has none: a room the scene does
        // not name yet. A zone whose box holds the middles of two or more other zones (a whole level or block filed as one zone)
        // is a group, not a room: it names no room, and groups lists it. Pure data.
        public static ProbeRoomZoneMatch[] MatchZones(IReadOnlyList<ProbeFoundRoom> rooms, IReadOnlyList<ProbeRoomCell> cells, float columnSize,
            Vector3 origin, IReadOnlyDictionary<string, Bounds> zones, List<string> groups = null)
        {
            var matches = new ProbeRoomZoneMatch[rooms.Count];
            var all = zones.OrderBy(zone => zone.Key, StringComparer.Ordinal).ToList();
            var boxes = all.Where(zone => all.Count(other => other.Key != zone.Key && zone.Value.Contains(other.Value.center)) < 2).ToList();
            groups?.AddRange(all.Where(zone => !boxes.Contains(zone)).Select(zone => zone.Key));
            var counts = new Dictionary<string, int>();
            for (int r = 0; r < rooms.Count; r++)
            {
                counts.Clear();
                foreach (int i in rooms[r].Cells)
                {
                    var cell = cells[i];
                    string best = SmallestZoneAt(boxes, new Vector3(origin.x + cell.x * columnSize, cell.floor + 1f, origin.z + cell.z * columnSize));
                    if (best != null)
                        counts[best] = counts.TryGetValue(best, out int n) ? n + 1 : 1;
                }
                if (counts.Count == 0)
                    continue;
                var top = counts.OrderByDescending(pair => pair.Value).ThenBy(pair => pair.Key, StringComparer.Ordinal).First();
                matches[r] = new ProbeRoomZoneMatch
                {
                    zone = top.Key, share = top.Value / (float)Mathf.Max(1, rooms[r].Cells.Count), zones = counts.Count,
                    keys = counts.Keys.OrderBy(key => key, StringComparer.Ordinal).ToArray(),
                };
            }
            return matches;
        }

        // The rooms found that no room of the scene holds (MatchZones gave them no zone), in the calculation's volume (inVolume of
        // the box's middle; null: everywhere) and out of every box given (excluded boxes, and the zones' own: a group zone's
        // geometry is filed under it, so a room in its box has no architecture of its own): rooms the geometry has and no name gives, which a
        // calculation takes as rooms all the same, each by the boxes of its shape. Their indices, in the rooms' order. Pure data.
        public static List<int> Unnamed(IReadOnlyList<ProbeFoundRoom> rooms, IReadOnlyList<ProbeRoomZoneMatch> matches,
            IEnumerable<Bounds> excluded = null, Func<Vector3, bool> inVolume = null)
        {
            var left = excluded != null ? excluded.ToList() : new List<Bounds>();
            var unnamed = new List<int>();
            for (int i = 0; i < rooms.Count; i++)
            {
                if (i < matches.Count && matches[i].zone != null)
                    continue;
                // By the boxes of its shape, not the middle of its bounds (an L or U shaped room may have that in a neighbour's
                // box, a room across a box's edge only a part in it): taken while most of its volume stands in the volume and
                // out of every given box.
                var shape = rooms[i].Boxes.Count > 0 ? (IReadOnlyList<ProbeTurnedBox>)rooms[i].Boxes : new ProbeTurnedBox[] { rooms[i].Box };
                if (MostlyWhere(shape, middle => (inVolume == null || inVolume(middle)) && !left.Any(box => box.Contains(middle))))
                    unnamed.Add(i);
            }
            return unnamed;
        }

        // Whether most of a shape's volume, box by box at each box's middle, is where `takes` says: the one test of a found
        // room against a volume or boxes (Unnamed, and ProbeRun registering the rooms given by boxes), never its bounds' middle.
        public static bool MostlyWhere(IEnumerable<ProbeTurnedBox> shape, Func<Vector3, bool> takes)
        {
            float whole = 0f, taken = 0f;
            foreach (var part in shape)
            {
                float volume = part.Volume;
                whole += volume;
                if (takes(part.center))
                    taken += volume;
            }
            return taken > whole * .5f;
        }

        // Where a zone is asked whether it holds a box of a found room's shape: a metre over its floor, as MatchZones asks of each
        // column, never the box's middle (a tall room's middle may stand over a zone that holds its whole floor).
        public static Vector3 OwnerPoint(Bounds box, float wallMargin)
        {
            float floor = box.min.y + wallMargin;
            return new Vector3(box.center.x, Mathf.Min(floor + 1f, Mathf.Max(floor, box.max.y - wallMargin)), box.center.z);
        }

        // A box of a found room's shape that a zone holds: a zone around its floor (OwnerPoint), or zones over at least OwnedShare of
        // its volume (a room across a zone's edge, its middle outside). Such a box is the zone's whole: never kept beside it,
        // as a room's cells matched to a zone (MatchZones) never are.
        public const float OwnedShare = .25f;

        public static bool Owned(Bounds box, IReadOnlyList<Bounds> owners, float wallMargin)
        {
            var at = OwnerPoint(box, wallMargin);
            foreach (var owner in owners)
                if (owner.Contains(at))
                    return true;
            // Zones over one another (nested, overlapping) count each place once.
            return ProbeSceneStructure.ShareInAny(box, owners) >= OwnedShare;
        }

        // The boxes of a found room's shape that nothing holds yet (`held`: a zone, an excluded box): all of a room in no zone. Of a
        // room partly held, a box left with less floor than a room has (MinArea: the fringe of a zone's room past the zone's
        // box, a post one column wide) is no room either: the open space's.
        public static List<ProbeTurnedBox> Free(IReadOnlyList<ProbeTurnedBox> shape, Func<ProbeTurnedBox, bool> held, ProbeRoomFinderSettings settings)
        {
            var free = shape.Where(box => !held(box)).ToList();
            if (free.Count == shape.Count)
                return free;
            // The box's size less its walls' margin is not to the last digit the area of its columns.
            const float Rounding = 1e-3f;
            float walls = 2f * settings.WallMargin;
            free.RemoveAll(box => Mathf.Max(0f, box.size.x - walls) * Mathf.Max(0f, box.size.z - walls) < settings.MinArea - Rounding);
            return free;
        }

        // The same for a turned box: the zones measured against the turned shape itself, never its world box, whose empty corners
        // a zone may cover without touching the room. A straight box goes the exact way above; a turned one by OwnedSamples³
        // points spread through it.
        public static bool Owned(ProbeTurnedBox box, IReadOnlyList<Bounds> owners, float wallMargin)
        {
            if (!box.Turned)
                return Owned(new Bounds(box.center, box.size), owners, wallMargin);
            float bottom = box.center.y - box.size.y * .5f, top = box.center.y + box.size.y * .5f;
            float floor = bottom + wallMargin;
            var at = new Vector3(box.center.x, Mathf.Min(floor + 1f, Mathf.Max(floor, top - wallMargin)), box.center.z);
            foreach (var owner in owners)
                if (owner.Contains(at))
                    return true;
            var half = box.Extents;
            int inside = 0, all = OwnedSamples * OwnedSamples * OwnedSamples;
            for (int x = 0; x < OwnedSamples; x++)
                for (int y = 0; y < OwnedSamples; y++)
                    for (int z = 0; z < OwnedSamples; z++)
                    {
                        var local = new Vector3(((x + .5f) / OwnedSamples * 2f - 1f) * half.x, ((y + .5f) / OwnedSamples * 2f - 1f) * half.y,
                            ((z + .5f) / OwnedSamples * 2f - 1f) * half.z);
                        var point = box.World(local);
                        foreach (var owner in owners)
                        {
                            if (owner.Contains(point))
                            {
                                inside++;
                                break;
                            }
                        }
                    }
            return inside >= OwnedShare * all;
        }

        private const int OwnedSamples = 8;

        // The smallest zone box around a point, or null.
        static string SmallestZoneAt(List<KeyValuePair<string, Bounds>> boxes, Vector3 point)
        {
            string best = null;
            float volume = float.MaxValue;
            foreach (var zone in boxes)
            {
                if (!zone.Value.Contains(point))
                    continue;
                var size = zone.Value.size;
                if (size.x * size.y * size.z < volume)
                {
                    volume = size.x * size.y * size.z;
                    best = zone.Key;
                }
            }
            return best;
        }

        // How far over its floor a room's outline is drawn.
        internal const float OutlineLift = .05f;

        static Vector3[] OutlineOf(List<int> members, IReadOnlyList<ProbeRoomCell> cells, float columnSize, Vector3 origin, ProbeRoomFinderSettings settings)
        {
            var columns = new HashSet<(int x, int z)>();
            foreach (int i in members)
                columns.Add((cells[i].x, cells[i].z));
            var lines = new List<Vector3>();
            float half = columnSize * .5f;
            foreach (int i in members)
            {
                var cell = cells[i];
                float x = origin.x + cell.x * columnSize, z = origin.z + cell.z * columnSize;
                for (int d = 0; d < 4; d++)
                {
                    if (columns.Contains((cell.x + Dx[d], cell.z + Dz[d])))
                        continue;
                    // The side's two ends: along z for a side facing x, along x for one facing z; a little over the floor, so
                    // the floor's own surface does not hide it.
                    float cx = x + Dx[d] * half, cz = z + Dz[d] * half;
                    float ax = Dx[d] != 0 ? 0f : half, az = Dx[d] != 0 ? half : 0f;
                    float y = cell.floor + OutlineLift;
                    lines.Add(new Vector3(cx - ax, y, cz - az));
                    lines.Add(new Vector3(cx + ax, y, cz + az));
                }
            }
            return lines.ToArray();
        }

        // A piece's box: over its rectangle of columns (on columns turned by yaw about the grid's origin) and past it by the
        // wall margin, from the lowest floor to the highest ceiling of its places.
        // The top of the space over a place: its ceiling, at most MaxHeight over its floor (none: MaxHeight).
        static float Top(ProbeRoomCell cell, ProbeRoomFinderSettings settings) =>
            float.IsInfinity(cell.ceiling) || cell.ceiling - cell.floor > settings.MaxHeight ? cell.floor + settings.MaxHeight : cell.ceiling;

        static ProbeTurnedBox BoxOf(ProbeShapePiece piece, float yaw, Vector2 phase, IReadOnlyList<ProbeRoomCell> cells, float columnSize, Vector3 origin,
            ProbeRoomFinderSettings settings)
        {
            float floor = float.MaxValue, top = float.MinValue;
            foreach (int i in piece.members)
            {
                var cell = cells[i];
                floor = Mathf.Min(floor, cell.floor);
                top = Mathf.Max(top, Top(cell, settings));
            }
            float pad = .5f + settings.WallMargin / columnSize;
            float x0 = piece.x0 - pad, x1 = piece.x1 + pad, z0 = piece.z0 - pad, z1 = piece.z1 + pad;
            var middle = Turn((x0 + x1) * .5f + phase.x, (z0 + z1) * .5f + phase.y, yaw) * columnSize;
            float bottom = floor - settings.WallMargin, height = top + settings.WallMargin - bottom;
            return new ProbeTurnedBox(new Vector3(origin.x + middle.x, bottom + height * .5f, origin.z + middle.y),
                new Vector3((x1 - x0) * columnSize, height, (z1 - z0) * columnSize), yaw);
        }
    }
}
