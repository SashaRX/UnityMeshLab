using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    // Probes along the sun's shadow. A shadow is a volume: its side is where the light changes, at every height. A crossing is
    // a place of the open ground where the shadow's edge runs; it gets a probe on each side of the edge, ShadowEdgeSide off it,
    // low over the ground and over the player's head, each of the two heights at the edge as it stands at that height (the
    // side of the volume leans towards the sun). The shadow's outline is read as a polygon: its crossings chained along the
    // edge and the chain straightened (Outline), and the polygon's vertices are the corners, taken first and standing closer
    // (ShadowCornerSpacing); along a straight run of the edge the light between two crossings is a line between them, and
    // they stand ShadowEdgeSpacing apart. Pure data, safe on a worker; the rays go through ProbeGeometryIndex.
    internal static class ProbeShadowEdges
    {
        // In a reason: the crossing stands at a corner of the shadow's outline.
        internal const string CornerMark = ", a corner of it";
        // How far the outline turns at a vertex before it is a corner, as a share of a half turn (35 degrees). The turn is
        // read from the outline as a polygon, never from the shadow round one crossing: by the share of shadow round it a
        // narrow shadow's whole length was corners (Level_Plan, 2026-12-17: 885 of 1019 probes at the shadow's edge), and by
        // the edge's direction a step either way every dent of a ragged edge was one (775 of 971).
        internal const float CornerTurn = 35f / 180f;
        // A closed outline shorter than this many crossings is walked as an open one.
        private const int LoopLength = 8;
        // A chain of fewer crossings is a leftover of the walk (a thick spot of the edge): it has no corners of its own.
        private const int ChainLength = 3;
        // The shadow round a crossing is read this far.
        private const float TurnReach = 2f;
        // The edge at a probe's height is looked for in steps of this along the crossing's normal.
        private const float EdgeStep = .25f;
        // The furthest the edge is looked for from the marked one (a sun 5° up moves it 11 m for a metre of height).
        private const float MaxLean = 12f;

        internal struct Crossing
        {
            // The place in the sun and its neighbour in the shadow.
            public int lit, shaded;
            // On the edge as the surface marks it (at SunHeight over the floor), and the direction into the shadow.
            public Vector3 edge, normal;
            public float turn;
            // The shadow of a low thing (a barricade, a car), marked at the low probes' height: at SunHeight there is none.
            public bool low;
            public bool Corner => turn >= CornerTurn;
        }

        // What a ray towards the sun is stopped by: null where there is no geometry or no sun to look at.
        internal sealed class Sun
        {
            public ProbeGeometryIndex geometry;
            public ProbeSourceFilter casts;
            public Vector3 towards;
            public float reach;
            // The rays over the sun's disc (ProbeOutdoorSurface.SunRays); null or one for a sun with no size: a hard edge.
            public Vector3[] disc;

            public bool Shaded(Vector3 point) => geometry.Ray(point, towards, reach, out _, casts);

            public bool Soft => disc != null && disc.Length > 1;

            // Whether a point is past the penumbra on a side: no ray over the disc stopped (in the sun), or every one.
            public bool Past(Vector3 point, bool shaded)
            {
                foreach (var ray in disc)
                    if (geometry.Ray(point, ray, reach, out _, casts) != shaded)
                        return false;
                return true;
            }
        }

        // Every crossing of the surface, the corners first (the sharpest of them first), then the rest in the world's order
        // (by z, then x: a run of the edge is walked from its end, so its crossings stand evenly).
        // The edge of the shadow as it stands at SunHeight, and of the low things' shadows (ProbeOutdoorSpan.shadedLow with no
        // shadow at that height towards the sun): the edge of a tall thing's shadow lower down is the same edge, found from its crossing by
        // the rays.
        public static List<Crossing> Crossings(ProbeOutdoorSurface surface, int[] columnOf, ProbeOutdoorSettings settings, CancellationToken cancel)
        {
            var found = new List<Crossing>();
            var next = new int[4];
            for (int span = 0; span < surface.Spans.Length; span++)
            {
                if ((span & 0xFFF) == 0)
                    cancel.ThrowIfCancellationRequested();
                if (!InTheOpen(surface.Spans[span]) || surface.Spans[span].shaded)
                    continue;
                surface.Neighbours(span, columnOf[span], settings.LevelGap, next);
                if (Crosses(surface, columnOf, settings, span, next, false, out var crossing)
                    || (!surface.Spans[span].shadedLow && Crosses(surface, columnOf, settings, span, next, true, out crossing)
                        && !TallShadowLowerDown(surface, columnOf, settings, crossing.shaded)))
                    found.Add(crossing);
            }
            Outline(surface, columnOf, settings, found, Mathf.Max(settings.ShadowOutlineTolerance, surface.ColumnSize * .75f), 0f);
            return found.OrderByDescending(crossing => crossing.Corner).ThenByDescending(crossing => crossing.Corner ? crossing.turn : 0f)
                .ThenBy(crossing => crossing.edge.z).ThenBy(crossing => crossing.edge.x).ThenBy(crossing => crossing.edge.y).ToList();
        }

        // The crossing at a place in the sun with a neighbour (`next`) in the shadow, the low one or the one at SunHeight.
        private static bool Crosses(ProbeOutdoorSurface surface, int[] columnOf, ProbeOutdoorSettings settings, int span, int[] next, bool low, out Crossing crossing)
        {
            crossing = default;
            int shaded = Array.FindIndex(next, other => other >= 0 && InTheOpen(surface.Spans[other]) && InShadow(surface.Spans[other], low));
            if (shaded < 0)
                return false;
            shaded = next[shaded];
            float floor = surface.Spans[span].floor;
            if (!Around(surface, columnOf[span], floor, settings, low, out var normal, out _)
                || !Around(surface, columnOf[shaded], floor, settings, low, out _, out _))
                return false;
            var at = surface.ColumnCenter(columnOf[span]);
            at.y = floor;
            crossing = new Crossing
            {
                lit = span, shaded = shaded, normal = normal, edge = at + normal * (surface.ColumnSize * .5f), low = low,
            };
            return true;
        }

        // The crossings' turns: the crossings chained along the edge (neighbours by their columns, on one level, of one kind of
        // shadow), each chain straightened to a polygon no further than ShadowOutlineTolerance from it, and a crossing at a
        // vertex of the polygon given how far the outline turns there as a share of a half turn; a whole one where the edge
        // ends (at a wall, under a cover, at the ground's end). Every other crossing stands on a straight run: no turn.
        // tolerance: how far the polygon may stand from the chain. together: two crossings are of one edge when their
        // normals' dot is over this. The polygons: each chain (crossings in the edge's order; a closed one ends with its
        // first again) with the places of it that are vertices. ProbeWallCorners reads the walls' outline the same way.
        internal static List<Polygon> Outline(ProbeOutdoorSurface surface, int[] columnOf, ProbeOutdoorSettings settings, List<Crossing> crossings,
            float tolerance, float together)
        {
            var polygons = new List<Polygon>();
            var at = new Dictionary<int, int>();
            for (int i = 0; i < crossings.Count; i++)
                at[crossings[i].lit] = i;
            var links = new List<int>[crossings.Count];
            for (int i = 0; i < crossings.Count; i++)
                links[i] = Linked(surface, columnOf, settings, crossings, at, i, together);
            var walked = new bool[crossings.Count];
            // From the ends of the edge first: a chain walked from its middle is walked both ways all the same.
            foreach (int start in Enumerable.Range(0, crossings.Count).OrderBy(i => links[i].Count == 1 ? 0 : 1))
            {
                if (walked[start])
                    continue;
                var chain = Walk(links, walked, start);
                if (chain.Count < ChainLength)
                    continue;
                bool closed = chain.Count >= LoopLength && links[chain[0]].Contains(chain[chain.Count - 1]);
                if (closed)
                    chain = FromItsFarEnd(crossings, chain);
                var vertices = Straightened(crossings, chain, tolerance);
                polygons.Add(new Polygon { chain = chain, vertices = vertices, closed = closed });
                for (int k = 0; k < vertices.Count; k++)
                {
                    var crossing = crossings[chain[vertices[k]]];
                    crossing.turn = TurnAt(crossings, chain, vertices, k, closed);
                    crossings[chain[vertices[k]]] = crossing;
                }
            }
            return polygons;
        }

        internal struct Polygon
        {
            public List<int> chain, vertices;
            public bool closed;
        }

        // The crossings beside one along the edge: those of the eight columns round its own, the four that share a side first,
        // that look into the shadow as it does (the normal is read from the shadow within TurnReach, so along one edge it
        // turns little from a column to the next, round a corner too).
        private static List<int> Linked(ProbeOutdoorSurface surface, int[] columnOf, ProbeOutdoorSettings settings, List<Crossing> crossings,
            Dictionary<int, int> at, int index, float together)
        {
            var linked = new List<int>();
            int column = columnOf[crossings[index].lit], x0 = column % surface.SizeX, z0 = column / surface.SizeX;
            float floor = surface.Spans[crossings[index].lit].floor;
            foreach (bool beside in new[] { true, false })
                for (int dz = -1; dz <= 1; dz++)
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int x = x0 + dx, z = z0 + dz;
                        if ((dx == 0 && dz == 0) || (dx == 0 || dz == 0) != beside || x < 0 || z < 0 || x >= surface.SizeX || z >= surface.SizeZ)
                            continue;
                        int span = surface.OpenAtLevel(z * surface.SizeX + x, floor, settings.LevelGap);
                        // Of one edge: both look into the shadow the same way. Across a strip of sun two columns wide the
                        // crossings of two shadows stand side by side, looking apart, and are no neighbours along either.
                        if (span >= 0 && at.TryGetValue(span, out int other) && crossings[other].low == crossings[index].low
                            && Vector3.Dot(crossings[other].normal, crossings[index].normal) > together)
                            linked.Add(other);
                    }
            return linked;
        }

        // A chain from a crossing: along the edge one way to its end, then the other way from the start.
        private static List<int> Walk(List<int>[] links, bool[] walked, int start)
        {
            var chain = new List<int> { start };
            walked[start] = true;
            for (int way = 0; way < 2; way++)
            {
                int from = start;
                while (true)
                {
                    int next = links[from].FindIndex(other => !walked[other]);
                    if (next < 0)
                        break;
                    from = links[from][next];
                    walked[from] = true;
                    chain.Add(from);
                }
                chain.Reverse();
            }
            return chain;
        }

        // A closed outline as a chain from one end of its longest reach: both ends of the reach are vertices of the polygon
        // (a chain cut at any place would have a corner where it was cut).
        private static List<int> FromItsFarEnd(List<Crossing> crossings, List<int> chain)
        {
            int far = Furthest(crossings, chain, 0);
            int start = Furthest(crossings, chain, far);
            var turned = new List<int>(chain.Count + 1);
            for (int i = 0; i <= chain.Count; i++)
                turned.Add(chain[(start + i) % chain.Count]);
            return turned;
        }

        private static int Furthest(List<Crossing> crossings, List<int> chain, int from)
        {
            int best = from;
            float reach = -1f;
            for (int i = 0; i < chain.Count; i++)
            {
                float distance = Flat(crossings[chain[i]].edge, crossings[chain[from]].edge);
                if (distance > reach)
                {
                    reach = distance;
                    best = i;
                }
            }
            return best;
        }

        // The places of a chain that stay when it is straightened: its two ends, and between two that stay the one furthest
        // from the line through them while it is further than the tolerance (Douglas-Peucker), in the chain's order.
        private static List<int> Straightened(List<Crossing> crossings, List<int> chain, float tolerance)
        {
            var stays = new bool[chain.Count];
            stays[0] = stays[chain.Count - 1] = true;
            var open = new Stack<(int from, int to)>();
            open.Push((0, chain.Count - 1));
            while (open.Count > 0)
            {
                var (from, to) = open.Pop();
                int furthest = -1;
                float off = tolerance;
                for (int i = from + 1; i < to; i++)
                {
                    float distance = OffTheLine(crossings[chain[i]].edge, crossings[chain[from]].edge, crossings[chain[to]].edge);
                    if (distance > off)
                    {
                        off = distance;
                        furthest = i;
                    }
                }
                if (furthest < 0)
                    continue;
                stays[furthest] = true;
                open.Push((from, furthest));
                open.Push((furthest, to));
            }
            return Enumerable.Range(0, chain.Count).Where(i => stays[i]).ToList();
        }

        // How far a point stands from the stretch between two others, over the ground.
        private static float OffTheLine(Vector3 point, Vector3 from, Vector3 to)
        {
            var line = new Vector2(to.x - from.x, to.z - from.z);
            var off = new Vector2(point.x - from.x, point.z - from.z);
            float length = line.sqrMagnitude;
            float along = length > 1e-8f ? Mathf.Clamp01(Vector2.Dot(off, line) / length) : 0f;
            return (off - line * along).magnitude;
        }

        // How far the outline turns at a vertex, as a share of a half turn; a whole one at the end of an open chain. A closed
        // chain's first and last place are one crossing: its neighbours there are the vertices next to each.
        private static float TurnAt(List<Crossing> crossings, List<int> chain, List<int> vertices, int vertex, bool closed)
        {
            bool end = vertex == 0 || vertex == vertices.Count - 1;
            if (end && (!closed || vertices.Count < 3))
                return 1f;
            int before = vertex == 0 ? vertices[vertices.Count - 2] : vertices[vertex - 1];
            int after = vertex == vertices.Count - 1 ? vertices[1] : vertices[vertex + 1];
            var here = crossings[chain[vertices[vertex]]].edge;
            var came = here - crossings[chain[before]].edge;
            var goes = crossings[chain[after]].edge - here;
            came.y = goes.y = 0f;
            return came.sqrMagnitude < 1e-8f || goes.sqrMagnitude < 1e-8f ? 0f : Vector3.Angle(came, goes) / 180f;
        }

        // Whether a place in the low shadow is a tall thing's shadow lower down: towards the sun, as far as the sun's rays run
        // between the two heights, stands a place in the shadow at SunHeight. That edge has its crossing there; a low thing's
        // shadow that runs out from a tall one's has none such and keeps its own.
        private static bool TallShadowLowerDown(ProbeOutdoorSurface surface, int[] columnOf, ProbeOutdoorSettings settings, int span)
        {
            var sun = settings.SunDirection.normalized;
            var flat = new Vector3(sun.x, 0f, sun.z);
            if (sun.y <= 1e-3f || flat.sqrMagnitude < 1e-6f)
                return sun.y <= 1e-3f;
            float reach = Mathf.Min(MaxLean, Mathf.Abs(settings.SunHeight - settings.LowHeight) * flat.magnitude / sun.y) + surface.ColumnSize;
            var from = surface.ColumnCenter(columnOf[span]);
            float floor = surface.Spans[span].floor;
            for (float off = surface.ColumnSize; off <= reach + 1e-3f; off += surface.ColumnSize)
            {
                int column = surface.ColumnAt(from + flat.normalized * off);
                int there = column < 0 ? -1 : surface.OpenAtLevel(column, floor, settings.LevelGap);
                if (there >= 0 && surface.Spans[there].shaded)
                    return true;
            }
            return false;
        }

        private static bool InTheOpen(ProbeOutdoorSpan span) => ProbeOutdoorSurface.Open(span) && !span.covered;

        private static bool InShadow(ProbeOutdoorSpan span, bool low) => low ? span.shadedLow : span.shaded;

        // The shadow (`low`: the low one) round a column at a level: the share of the open places within TurnReach that are in it, and the
        // direction to their middle. False with no shadow there.
        private static bool Around(ProbeOutdoorSurface surface, int column, float floor, ProbeOutdoorSettings settings, bool low, out Vector3 normal, out float share)
        {
            int open = 0, shaded = 0;
            var sum = Vector2.zero;
            foreach (var (other, dx, dz) in Disc(surface, column, Mathf.Max(1, Mathf.CeilToInt(TurnReach / surface.ColumnSize))))
            {
                int span = surface.OpenAtLevel(other, floor, settings.LevelGap);
                if (span < 0 || surface.Spans[span].covered)
                    continue;
                open++;
                if (!InShadow(surface.Spans[span], low))
                    continue;
                shaded++;
                sum += new Vector2(dx, dz);
            }
            share = open > 0 ? (float)shaded / open : 0f;
            normal = new Vector3(sum.x, 0f, sum.y).normalized;
            return shaded > 0 && sum.sqrMagnitude > 1e-6f;
        }

        // The columns within `reach` columns of one, with their steps from it.
        private static IEnumerable<(int column, int dx, int dz)> Disc(ProbeOutdoorSurface surface, int column, int reach)
        {
            int x0 = column % surface.SizeX, z0 = column / surface.SizeX;
            for (int z = Math.Max(0, z0 - reach); z <= Math.Min(surface.SizeZ - 1, z0 + reach); z++)
                for (int x = Math.Max(0, x0 - reach); x <= Math.Min(surface.SizeX - 1, x0 + reach); x++)
                    if ((x - x0) * (x - x0) + (z - z0) * (z - z0) <= reach * reach)
                        yield return (z * surface.SizeX + x, x - x0, z - z0);
        }

        // The crossings that get probes: none nearer than its kind's spacing to one taken before it, on its level.
        public static List<Crossing> Chosen(IEnumerable<Crossing> crossings, ProbeOutdoorSettings settings)
        {
            float bucket = Mathf.Max(settings.ShadowEdgeSpacing, settings.ShadowCornerSpacing, 1f);
            var taken = new Dictionary<Vector2Int, List<Vector3>>(GridKeyComparer.Cell2);
            var chosen = new List<Crossing>();
            foreach (var crossing in crossings)
            {
                float spacing = crossing.Corner ? Mathf.Min(settings.ShadowCornerSpacing, settings.ShadowEdgeSpacing) : settings.ShadowEdgeSpacing;
                var cell = new Vector2Int(Mathf.FloorToInt(crossing.edge.x / bucket), Mathf.FloorToInt(crossing.edge.z / bucket));
                if (Near(taken, cell, crossing.edge, spacing, settings.LevelGap))
                    continue;
                if (!taken.TryGetValue(cell, out var list))
                    taken[cell] = list = new List<Vector3>();
                list.Add(crossing.edge);
                chosen.Add(crossing);
            }
            return chosen;
        }

        private static bool Near(Dictionary<Vector2Int, List<Vector3>> taken, Vector2Int cell, Vector3 at, float spacing, float gap)
        {
            for (int x = -1; x <= 1; x++)
                for (int z = -1; z <= 1; z++)
                    if (taken.TryGetValue(cell + new Vector2Int(x, z), out var list)
                        && list.Exists(other => Mathf.Abs(other.y - at.y) <= gap && Flat(other, at) < spacing * spacing))
                        return true;
            return false;
        }

        private static float Flat(Vector3 a, Vector3 b) => (a.x - b.x) * (a.x - b.x) + (a.z - b.z) * (a.z - b.z);

        // A crossing's probes: on each side of the edge a low one and one over the player's head. `make`: a probe at a point
        // with its purpose and reason, rejected where no probe can stand. `low`: the places both layers went to, taken for the fill.
        public static void Place(ProbeOutdoorSurface surface, int[] columnOf, ProbeOutdoorSettings settings, Sun sun, Crossing crossing,
            Func<Vector3, ProbeCandidatePurpose, string, ProbeCandidate> make, List<ProbeCandidate> into, List<int> low)
        {
            bool tall = !crossing.low || sun == null || ReachesOverhead(surface, columnOf, settings, sun, crossing);
            foreach (bool shaded in new[] { false, true })
            {
                var place = surface.Spans[Beside(surface, settings, crossing, shaded, 0f)];
                float room = place.ceiling - place.floor - settings.MinClearance;
                float lowY = Mathf.Min(settings.LowHeight, room), highY = Mathf.Min(settings.HighHeight, room);
                string what = Reason(crossing, shaded);
                var at = At(surface, columnOf, settings, sun, crossing, shaded, place.floor, lowY, out int under);
                // Each height by itself: the edge runs elsewhere at each, and one may have a place where the other has none.
                bool stands = Stands(make, at, ProbeCandidatePurpose.OutdoorLow, what + ", low over the ground", into);
                bool oneLayer = highY - lowY < settings.MinLayerGap;
                // A low thing's shadow ends under the player's head: over it there is only sun, on both sides.
                bool above = false;
                if (!oneLayer && !(crossing.low && !shaded && !tall))
                {
                    at = At(surface, columnOf, settings, sun, crossing, shaded, place.floor, highY, out int over);
                    above = Stands(make, at, ProbeCandidatePurpose.OutdoorHigh, what + Overhead(surface.Spans[over]), into);
                }
                // The place is taken for the fill only where both layers stand: by a low probe alone the fill's pair still
                // comes, or the upper layer would have a hole over every low shadow.
                if (stands && (above || oneLayer))
                    low.Add(under);
            }
        }

        // Whether the shadow of a low crossing has a side at the high probes' height.
        private static bool ReachesOverhead(ProbeOutdoorSurface surface, int[] columnOf, ProbeOutdoorSettings settings, Sun sun, Crossing crossing)
        {
            var place = surface.Spans[Beside(surface, settings, crossing, true, 0f)];
            float highY = Mathf.Min(settings.HighHeight, place.ceiling - place.floor - settings.MinClearance);
            return At(surface, columnOf, settings, sun, crossing, true, place.floor, highY, out _).HasValue;
        }

        private static string Reason(Crossing crossing, bool shaded)
        {
            string edge = crossing.Corner ? ProbeOutdoorPlacement.SunEdgePrefix + CornerMark : ProbeOutdoorPlacement.SunEdgePrefix;
            return edge + (shaded ? ", the side in the shadow" : ", the side in the sun");
        }

        private static string Overhead(ProbeOutdoorSpan place) => float.IsPositiveInfinity(place.ceiling) ? ", over the player's head" : ", under what is overhead";

        // A probe at a place when one can stand there.
        private static bool Stands(Func<Vector3, ProbeCandidatePurpose, string, ProbeCandidate> make, Vector3? at, ProbeCandidatePurpose purpose, string reason,
            List<ProbeCandidate> into)
        {
            var probe = at.HasValue ? make(at.Value, purpose, reason) : null;
            if (probe == null || probe.status != ProbeCandidateStatus.Accepted)
                return false;
            into.Add(probe);
            return true;
        }

        // The open place ShadowEdgeSide off the edge (moved by `lean` along the normal) on one of its sides, nearer where
        // none of that side stands there; the crossing's own place of the side at the least.
        private static int Beside(ProbeOutdoorSurface surface, ProbeOutdoorSettings settings, Crossing crossing, bool shaded, float lean, float side = -1f)
        {
            float floor = surface.Spans[crossing.lit].floor;
            if (side < 0f)
                side = settings.ShadowEdgeSide;
            for (int step = 0; side - step * surface.ColumnSize > 0f; step++)
            {
                float off = side - step * surface.ColumnSize;
                int column = surface.ColumnAt(crossing.edge + crossing.normal * (lean + (shaded ? off : -off)));
                int span = column < 0 ? -1 : surface.OpenAtLevel(column, floor, settings.LevelGap);
                if (span >= 0 && !surface.Spans[span].covered && (InShadow(surface.Spans[span], crossing.low) == shaded || Mathf.Abs(lean) > 1e-4f))
                    return span;
            }
            return shaded ? crossing.shaded : crossing.lit;
        }

        // Where a side's probe stands at a height over the floor: ShadowEdgeSide off the edge as it runs at that height, over
        // an open place, and in the light of its side there. Null: the shadow has no such side at that height (over a low
        // wall's shadow there is only sun). With no rays: over the place beside the edge as the surface marks it.
        private static Vector3? At(ProbeOutdoorSurface surface, int[] columnOf, ProbeOutdoorSettings settings, Sun sun, Crossing crossing, bool shaded,
            float floor, float height, out int under)
        {
            // Over each place its own floor: on a slope the edge at a height over the ground is not the edge at one level.
            float lean = sun != null ? EdgeAt(sun, crossing, Lean(settings, sun, crossing, height), at => Over(surface, settings, at, floor, height)) : 0f;
            float side = sun != null && sun.Soft
                ? PastThePenumbra(sun, crossing, lean, shaded, settings, surface.ColumnSize, at => Over(surface, settings, at, floor, height)) : settings.ShadowEdgeSide;
            under = Beside(surface, settings, crossing, shaded, lean, side);
            var point = surface.ColumnCenter(columnOf[under]);
            point.y = surface.Spans[under].floor + height;
            return sun == null || sun.Shaded(point) == shaded ? point : (Vector3?)null;
        }

        // How far off the edge a side's probe stands under a sun with a size: where the penumbra ends on that side (in the
        // full sun, or with all of the sun's disc hidden), half a column further, and ShadowEdgeSide at the least. The
        // penumbra is as wide as the sun's disc looks from the edge of what throws the shadow: by a wall's foot it is nothing,
        // 30 m from a roof's edge 2 m with Bakery's shadow spread 0.035, and a probe ShadowEdgeSide off the edge there holds
        // half a shadow. Where the side has no end within ShadowPenumbraReach (another shadow begins there), ShadowEdgeSide.
        private static float PastThePenumbra(Sun sun, Crossing crossing, float lean, bool shaded, ProbeOutdoorSettings settings, float column,
            Func<Vector3, Vector3> over)
        {
            float way = shaded ? 1f : -1f;
            for (float off = 0f; off <= settings.ShadowPenumbraReach + 1e-3f; off += EdgeStep)
                if (sun.Past(over(crossing.edge + crossing.normal * (lean + way * off)), shaded))
                    return Mathf.Max(settings.ShadowEdgeSide, off + column * .5f);
            return settings.ShadowEdgeSide;
        }

        // A point at a height over the open place under it (over the crossing's floor where there is none).
        private static Vector3 Over(ProbeOutdoorSurface surface, ProbeOutdoorSettings settings, Vector3 at, float floor, float height)
        {
            int column = surface.ColumnAt(at);
            int span = column < 0 ? -1 : surface.OpenAtLevel(column, floor, settings.LevelGap);
            return new Vector3(at.x, (span >= 0 ? surface.Spans[span].floor : floor) + height, at.z);
        }

        // How far the edge can stand from the marked one at a probe's height: the shadow's side leans as the sun's rays do.
        // The marked edge is the one at SunHeight (a low shadow's at LowHeight): from there to the probe's height, along the sun's rays, and a metre more.
        private static float Lean(ProbeOutdoorSettings settings, Sun sun, Crossing crossing, float height)
        {
            float flat = new Vector2(sun.towards.x, sun.towards.z).magnitude;
            float rise = Mathf.Abs(height - (crossing.low ? settings.LowHeight : settings.SunHeight));
            return Mathf.Min(MaxLean, sun.towards.y > 1e-3f ? rise * flat / sun.towards.y + 1f : MaxLean);
        }

        // How far along the crossing's normal the sun gives way to the shadow at a height, the step nearest to the marked edge
        // (0: none within reach). over: a point of the ground at the probe's height over it.
        private static float EdgeAt(Sun sun, Crossing crossing, float reach, Func<Vector3, Vector3> over)
        {
            float lean = 0f;
            int steps = Mathf.CeilToInt(reach / EdgeStep);
            bool found = false;
            bool before = sun.Shaded(over(crossing.edge - crossing.normal * (steps * EdgeStep)));
            for (int i = -steps + 1; i <= steps; i++)
            {
                bool here = sun.Shaded(over(crossing.edge + crossing.normal * (i * EdgeStep)));
                float middle = (i - .5f) * EdgeStep;
                if (here && !before && (!found || Mathf.Abs(middle) < Mathf.Abs(lean)))
                {
                    lean = middle;
                    found = true;
                }
                before = here;
            }
            return lean;
        }
    }
}
