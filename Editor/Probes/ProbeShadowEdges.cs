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
    // side of the volume leans towards the sun). The corners of the shadow's outline are taken first and stand closer
    // (ShadowCornerSpacing); along a straight run of the edge the light between two crossings is a line between them, and
    // they stand ShadowEdgeSpacing apart. Pure data, safe on a worker; the rays go through ProbeGeometryIndex.
    internal static class ProbeShadowEdges
    {
        // In a reason: the crossing stands at a corner of the shadow's outline.
        internal const string CornerMark = ", a corner of it";
        // How far the edge turns round a crossing before it is a corner, as a share of a half turn (35 degrees). The turn is
        // read from the edge's own direction TurnStep either way along it, never from how much shadow lies round the crossing:
        // a narrow shadow (a fence's, a pole's row) has little shadow round every place of its straight edge, and by that
        // measure its whole length was corners (Level_Plan, 2026-12-17: 885 of 1019 probes at the shadow's edge).
        internal const float CornerTurn = 35f / 180f;
        // The edge's direction is read this far either way along it from a crossing.
        private const float TurnStep = 1.5f;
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

            public bool Shaded(Vector3 point) => geometry.Ray(point, towards, reach, out _, casts);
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
                lit = span, shaded = shaded, normal = normal, edge = at + normal * (surface.ColumnSize * .5f),
                turn = Turn(surface, settings, at, floor, normal, low), low = low,
            };
            return true;
        }

        // How far the shadow's edge turns round a place on it: the direction into the shadow TurnStep either way along the
        // edge against the place's own, the larger of the two as a share of a half turn; a whole one where the shadow ends
        // there (open ground with no shadow round it). A side with no open ground (a wall, the level's end) says nothing.
        private static float Turn(ProbeOutdoorSurface surface, ProbeOutdoorSettings settings, Vector3 at, float floor, Vector3 normal, bool low)
        {
            var along = Vector3.Cross(normal, Vector3.up);
            // A step that leaves the place's own column, whatever the columns' size.
            float step = Mathf.Max(TurnStep, surface.ColumnSize);
            float turn = 0f;
            for (int side = -1; side <= 1; side += 2)
            {
                int column = surface.ColumnAt(at + along * (side * step));
                int open = column < 0 ? -1 : surface.OpenAtLevel(column, floor, settings.LevelGap);
                // Under a cover the sun's shadow is not looked at: it says nothing of the edge either.
                if (open < 0 || surface.Spans[open].covered)
                    continue;
                turn = Mathf.Max(turn, Around(surface, column, floor, settings, low, out var there, out _) ? Vector3.Angle(normal, there) / 180f : 1f);
            }
            return turn;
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
        private static int Beside(ProbeOutdoorSurface surface, ProbeOutdoorSettings settings, Crossing crossing, bool shaded, float lean)
        {
            float floor = surface.Spans[crossing.lit].floor;
            for (int step = 0; settings.ShadowEdgeSide - step * surface.ColumnSize > 0f; step++)
            {
                float off = settings.ShadowEdgeSide - step * surface.ColumnSize;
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
            under = Beside(surface, settings, crossing, shaded, lean);
            var point = surface.ColumnCenter(columnOf[under]);
            point.y = surface.Spans[under].floor + height;
            return sun == null || sun.Shaded(point) == shaded ? point : (Vector3?)null;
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
