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

        public ProbeRoomCell(int x, int z, float floor, float ceiling, byte walled = 0)
        {
            this.x = x;
            this.z = z;
            this.floor = floor;
            this.ceiling = ceiling;
            this.walled = walled;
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
    // A doorway is a passage no wider than DoorWidth: the places deep enough in from every edge of the room places for a
    // passage wider than it are the rooms' cores (a doorway has none), each core is a room, and every other place goes to the
    // core it reaches first walking over the places. Places no core reaches (a corridor narrower than a doorway, a small room)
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
            var neighbours = Neighbours(cells, settings.StepHeight);
            cancel.ThrowIfCancellationRequested();

            // Steps from the nearest place at the edge of the room places (one not joined on all four sides: a wall, a place of
            // no room).
            var depth = new int[count];
            var queue = new Queue<int>();
            for (int i = 0; i < count; i++)
            {
                depth[i] = int.MaxValue;
                if (neighbours[i].Count < 4)
                {
                    depth[i] = 0;
                    queue.Enqueue(i);
                }
            }
            while (queue.Count > 0)
            {
                int i = queue.Dequeue();
                foreach (int j in neighbours[i])
                    if (depth[j] == int.MaxValue)
                    {
                        depth[j] = depth[i] + 1;
                        queue.Enqueue(j);
                    }
            }
            cancel.ThrowIfCancellationRequested();

            // The cores. A passage of n columns has places n / 2 - 1/2 steps in (rounded down); one wider than a doorway has at
            // least floor(DoorWidth / column) + 1 columns, so its middle is at least half that, rounded down, steps in.
            int coreDepth = Mathf.Max(1, Mathf.FloorToInt(settings.DoorWidth / columnSize + 1e-4f) / 2);
            var label = new int[count];
            for (int i = 0; i < count; i++) label[i] = -1;
            int labels = 0;
            for (int i = 0; i < count; i++)
            {
                if (label[i] >= 0 || depth[i] < coreDepth) continue;
                label[i] = labels;
                queue.Enqueue(i);
                while (queue.Count > 0)
                {
                    int a = queue.Dequeue();
                    foreach (int b in neighbours[a])
                        if (label[b] < 0 && depth[b] >= coreDepth)
                        {
                            label[b] = labels;
                            queue.Enqueue(b);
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

        // A place's neighbours: the places of the four columns beside it whose floor is within a step of its own, with no wall
        // between (on either side).
        static List<int>[] Neighbours(IReadOnlyList<ProbeRoomCell> cells, float step)
        {
            var byColumn = new Dictionary<(int, int), List<int>>();
            for (int i = 0; i < cells.Count; i++)
            {
                var key = (cells[i].x, cells[i].z);
                if (!byColumn.TryGetValue(key, out var list)) byColumn[key] = list = new List<int>(1);
                list.Add(i);
            }
            var result = new List<int>[cells.Count];
            for (int i = 0; i < cells.Count; i++)
            {
                var cell = cells[i];
                var list = new List<int>(4);
                for (int d = 0; d < 4; d++)
                {
                    if ((cell.walled & Side[d]) != 0 || !byColumn.TryGetValue((cell.x + Dx[d], cell.z + Dz[d]), out var there)) continue;
                    // The nearest floor of that column within a step: one neighbour per direction.
                    int best = -1;
                    float bestGap = float.MaxValue;
                    foreach (int j in there)
                    {
                        if ((cells[j].walled & Opposite[d]) != 0) continue;
                        float gap = Mathf.Abs(cells[j].floor - cell.floor);
                        if (gap <= step && gap < bestGap)
                        {
                            best = j;
                            bestGap = gap;
                        }
                    }
                    if (best >= 0) list.Add(best);
                }
                result[i] = list;
            }
            return result;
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
