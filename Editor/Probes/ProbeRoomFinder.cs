using System;
using System.Collections.Generic;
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

        public ProbeRoomCell(int x, int z, float floor, float ceiling, byte walled = 0, float riseX = 0f, float riseZ = 0f)
        {
            this.x = x;
            this.z = z;
            this.floor = floor;
            this.ceiling = ceiling;
            this.walled = walled;
            this.riseX = riseX;
            this.riseZ = riseZ;
        }
    }

    // A room found from the geometry alone: its places and the box around them, up to its ceiling.
    internal sealed class ProbeFoundRoom
    {
        public List<int> Cells = new List<int>();
        public Bounds Box;
        public float Area;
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
                }
                labels++;
            }
            cancel.ThrowIfCancellationRequested();

            var found = new ProbeFoundRoom[labels];
            for (int i = 0; i < count; i++)
                (found[label[i]] ??= new ProbeFoundRoom()).Cells.Add(i);
            float cellArea = columnSize * columnSize;
            foreach (var room in found)
            {
                room.Area = room.Cells.Count * cellArea;
                if (room.Area < settings.MinArea) continue;
                room.Box = BoxOf(room.Cells, cells, columnSize, origin, settings);
                rooms.Add(room);
            }
            return rooms;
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

        static Bounds BoxOf(List<int> members, IReadOnlyList<ProbeRoomCell> cells, float columnSize, Vector3 origin, ProbeRoomFinderSettings settings)
        {
            float minX = float.MaxValue, minZ = float.MaxValue, maxX = float.MinValue, maxZ = float.MinValue;
            float floor = float.MaxValue, top = float.MinValue;
            foreach (int i in members)
            {
                var cell = cells[i];
                float x = origin.x + cell.x * columnSize, z = origin.z + cell.z * columnSize;
                minX = Mathf.Min(minX, x);
                maxX = Mathf.Max(maxX, x);
                minZ = Mathf.Min(minZ, z);
                maxZ = Mathf.Max(maxZ, z);
                floor = Mathf.Min(floor, cell.floor);
                float ceiling = float.IsInfinity(cell.ceiling) || cell.ceiling - cell.floor > settings.MaxHeight ? cell.floor + settings.MaxHeight : cell.ceiling;
                top = Mathf.Max(top, ceiling);
            }
            float pad = columnSize * .5f + settings.WallMargin;
            var min = new Vector3(minX - pad, floor - settings.WallMargin, minZ - pad);
            var max = new Vector3(maxX + pad, top + settings.WallMargin, maxZ + pad);
            var box = new Bounds();
            box.SetMinMax(min, max);
            return box;
        }
    }
}
