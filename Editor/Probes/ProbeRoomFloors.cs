using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    // Which floors of a room's surface (ProbeOutdoorSurface.FromSpace) the player walks on, and which are the tops of things: a
    // room's place starts at the foot of the air the player's body reaches, over a table, a counter or a heap of rubble as
    // well as over the floor. Read as floors, a thing's top by a wall was a flight between two storeys and got the probes
    // of its foot and its head. Decided by the player's own walk (ReachableStanding), place by place and thing by thing, and
    // kept as how far a place's foot stands over the floor he walks beside it (ProbeOutdoorSpan.raised). On a worker.
    internal static class ProbeRoomFloors
    {
        // A foot this near a floor beside it is that floor: a step, or the reach rounded up off it by a wall.
        public const float Step = ProbeRoomStructure.RiseStep;
        // A thing is no higher than this over the floor beside it: higher, a floor of its own the walk did not enter.
        public const float Highest = 2.1f;

        // `raised` of the surface's places. walked: per place, whether the player stands at its foot.
        public static void Mark(ProbeSpaceAnalysis space, ProbeOutdoorSurface surface, IReadOnlyList<bool> walked, CancellationToken cancel) =>
            Mark(surface.Spans, Links(space, surface, cancel), walked, cancel);

        // links: per place, the places beside it with open air between the two.
        internal static void Mark(ProbeOutdoorSpan[] spans, List<int>[] links, IReadOnlyList<bool> walked, CancellationToken cancel = default)
        {
            // The floor the player walks at each place; NaN: not known yet.
            var floor = new float[spans.Length];
            for (int i = 0; i < spans.Length; i++)
                floor[i] = walked[i] ? spans[i].floor : float.NaN;

            // By a wall the body does not stand, and its reach is rounded up: the place is on the floor walked next to it. By
            // the floors as they were, so that no order counts.
            var beside = (float[])floor.Clone();
            for (int i = 0; i < spans.Length; i++)
            {
                float nearest = Step + .01f;
                foreach (int next in walked[i] ? None : links[i])
                {
                    float off = Mathf.Abs(spans[next].floor - spans[i].floor);
                    if (!walked[next] || off > nearest || off == nearest && spans[next].floor >= beside[i])
                        continue;
                    nearest = off;
                    beside[i] = spans[next].floor;
                }
            }
            floor = beside;

            // The places left join into things, each by feet a step apart at most. A thing's neighbours all stand lower, more
            // than a step; one that leads down to a floor by steps is a flight the walk did not enter, and keeps its floors.
            var things = new DisjointSet(spans.Length);
            for (int i = 0; i < spans.Length; i++)
                foreach (int next in float.IsNaN(floor[i]) ? links[i] : None)
                    if (float.IsNaN(floor[next]) && Mathf.Abs(spans[next].floor - spans[i].floor) <= Step)
                        things.Union(i, next);
            var members = new SortedDictionary<int, List<int>>();
            for (int i = 0; i < spans.Length; i++)
            {
                if (!float.IsNaN(floor[i]))
                    continue;
                int thing = things.Find(i);
                if (!members.TryGetValue(thing, out var list))
                    members[thing] = list = new List<int>();
                list.Add(i);
            }
            // A thing among things (a vase on a table, a box behind a counter) takes its floor from them, a round later.
            for (int found = 1; found > 0;)
            {
                cancel.ThrowIfCancellationRequested();
                found = 0;
                var now = (float[])floor.Clone();
                foreach (var thing in members.Values)
                {
                    if (!float.IsNaN(now[thing[0]]))
                        continue;
                    float under = Under(spans, links, now, thing);
                    if (float.IsNaN(under))
                        continue;
                    foreach (int place in thing)
                        floor[place] = under;
                    found++;
                }
            }
            for (int i = 0; i < spans.Length; i++)
                if (!float.IsNaN(floor[i]))
                    spans[i].raised = Mathf.Max(0f, spans[i].floor - floor[i]);
        }

        private static readonly List<int> None = new List<int>(0);

        // The floor a thing stands on: the highest walked floor beside it. NaN: it stands on none, or is no thing.
        private static float Under(ProbeOutdoorSpan[] spans, List<int>[] links, float[] floor, List<int> thing)
        {
            float under = float.NaN;
            foreach (int place in thing)
            {
                foreach (int next in links[place])
                {
                    if (float.IsNaN(floor[next]))
                        continue;
                    float off = spans[place].floor - floor[next];
                    // By the feet, not the floors: a tread taken for the reach rounded up still leads to the next one.
                    if (Mathf.Abs(spans[place].floor - spans[next].floor) <= Step || off <= Step || off > Highest)
                        return float.NaN;
                    if (float.IsNaN(under) || floor[next] > under)
                        under = floor[next];
                }
            }
            return under;
        }

        // The places next to each place along the columns' two axes with open air between the two.
        private static List<int>[] Links(ProbeSpaceAnalysis space, ProbeOutdoorSurface surface, CancellationToken cancel)
        {
            var links = new List<int>[surface.Spans.Length];
            for (int i = 0; i < links.Length; i++)
                links[i] = new List<int>(4);
            for (int column = 0; column < surface.ColumnCount; column++)
            {
                if (column % surface.SizeX == 0)
                    cancel.ThrowIfCancellationRequested();
                if (column % surface.SizeX + 1 < surface.SizeX)
                    Join(column, column + 1);
                if (column + surface.SizeX < surface.ColumnCount)
                    Join(column, column + surface.SizeX);
            }
            return links;

            void Join(int from, int to)
            {
                for (int a = surface.Start[from]; a < surface.Start[from + 1]; a++)
                {
                    for (int b = surface.Start[to]; b < surface.Start[to + 1]; b++)
                    {
                        if (!Open(space, surface.ColumnCenter(from), surface.ColumnCenter(to), surface.Spans[a], surface.Spans[b]))
                            continue;
                        links[a].Add(b);
                        links[b].Add(a);
                    }
                }
            }
        }

        // Whether a level line in the air of both places runs from one column to the other with nothing in its way.
        private static bool Open(ProbeSpaceAnalysis space, Vector3 from, Vector3 to, ProbeOutdoorSpan a, ProbeOutdoorSpan b)
        {
            var grid = space.Grid;
            float cell = grid.CellSize;
            int steps = Mathf.CeilToInt((to - from).magnitude / cell);
            float top = Mathf.Min(a.ceiling, b.ceiling);
            for (float y = Mathf.Max(a.floor, b.floor) + cell * .5f; y < top; y += cell)
            {
                bool open = true;
                for (int k = 0; k <= steps && open; k++)
                {
                    var at = Vector3.Lerp(from, to, (float)k / steps);
                    at.y = y;
                    open = grid.TryCell(grid.Aligned ? at : grid.Rotation * at, out int index) && !space.Blocked(index);
                }
                if (open)
                    return true;
            }
            return false;
        }
    }
}
