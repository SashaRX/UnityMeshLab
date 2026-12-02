using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    // The probes of an open space, with no lattice: they go where the light changes over the ground the player reaches (the
    // edge of what is overhead, the edge of the sun's shadow, the ways into the rooms), along the rim of that ground so the probes' tetrahedra hold all of
    // it, and sparsely over the open ground between. Every place is a probe low over the ground and one above it.
    //
    // The places are taken by kind, the light's changes first, each kind in an order fixed by where its places stand in the
    // world (the same scene gives the same probes); a place is left out when a probe of its level, on the same side of the
    // edge of what is overhead, stands nearer than its kind's spacing. So the probes are as dense as the light asks and no
    // denser, the open ground is never further than the largest spacing from a probe, and no rows form.
    internal static class ProbeOutdoorPlacement
    {
        private const string UnderCoverReason = "Edge of a cover, the side under it";
        private const string UnderSkyReason = "Edge of a cover, the side under the sky";
        private const string EntranceReason = "By the way into a room";
        private const string RimReason = "Rim of the ground the player reaches";
        internal const string FillPrefix = "Open ground";
        private const string FillReason = FillPrefix + " between the places where the light changes";
        private const string SunReason = "Edge of the sun's shadow, the side in the sun";
        internal const string RepairPrefix = "Added by the check: ";
        private const string OutsideReason = RepairPrefix + "the place was outside the probes";
        private const string LeakReason = RepairPrefix + "the place took light from behind a wall";
        private const string ShadowReason = "Edge of the sun's shadow, the side in the shadow";

        // The kinds of places, in the order they are taken.
        internal enum Kind { Entrance, CoverEdge, SunEdge, Rim, Fill }

        // Probes placed, by kind.
        internal struct Counts
        {
            public int Entrances, CoverEdges, SunEdges, Rims, Fill;
            // Added by the check, at points outside the probes or with light from behind a wall.
            public int Repaired;
        }

        private struct Site
        {
            public Vector3 position;
            // ProbeOutdoorSurface.Side: a probe stands for the light of its side alone.
            public int side;
        }

        // The surface must have its cover marked (MarkCover). geometry: what a probe must stay clear of (the scene's
        // triangles); null skips the check. A rejected candidate is kept where a place got the low probe of its pair only.
        public static List<ProbeCandidate> Place(ProbeOutdoorSurface surface, ProbeGeometryIndex geometry, ProbeOutdoorSettings settings,
            CancellationToken cancel, out Counts counts)
        {
            counts = default;
            var columnOf = surface.ColumnOfSpans();
            var order = Order(surface, columnOf, settings, cancel);
            var sites = new Dictionary<Vector2Int, List<Site>>();
            // Places where a model took every spot: one rejected probe marks each, no nearer than its kind's spacing.
            var blocked = new Dictionary<Vector2Int, List<Site>>();
            float bucket = Mathf.Max(settings.MaxSpacing, settings.EdgeSpacing, 1f);
            var candidates = new List<ProbeCandidate>();
            var placed = new List<ProbeCandidate>();
            for (int n = 0; n < order.Count; n++)
            {
                if ((n & 0x3FF) == 0)
                    cancel.ThrowIfCancellationRequested();
                var (span, kind) = order[n];
                var at = Position(surface, columnOf, span);
                int side = ProbeOutdoorSurface.Side(surface.Spans[span]);
                if (Taken(sites, bucket, at, side, Spacing(kind, settings), settings.LevelGap))
                    continue;
                placed.Clear();
                PlacePair(surface, geometry, settings, columnOf, span, Reason(kind, side), placed);
                int accepted = placed.Count(candidate => candidate.status == ProbeCandidateStatus.Accepted);
                if (accepted == 0)
                {
                    if (placed.Count > 0 && !Taken(blocked, bucket, at, side, Spacing(kind, settings), settings.LevelGap))
                    {
                        Take(blocked, bucket, new Site { position = at, side = side });
                        candidates.AddRange(placed);
                    }
                    continue;
                }
                Take(sites, bucket, new Site { position = at, side = side });
                candidates.AddRange(placed);
                Add(ref counts, kind, accepted);
            }
            return candidates;
        }

        // A pair of probes at each failed point of the check (ProbeOutdoorSurface.MeasurePoints), the worst first, none closer
        // than RepairSpacing to one added before in this call. points: the place each stands over, whether it was outside the
        // probes, and its weight of probes from behind a wall.
        // why: what failed at a place, by its span (null: outside the probes or light from behind a wall, by `outside`).
        // occupied: whether a probe stands at a point already; a pair goes to the nearest place of its side where none does,
        // and none at all holds no site.
        public static List<ProbeCandidate> Repair(ProbeOutdoorSurface surface, ProbeGeometryIndex geometry, ProbeOutdoorSettings settings,
            IEnumerable<(int span, bool outside, float leak)> points, CancellationToken cancel, Func<int, string> why = null,
            Func<Vector3, bool> occupied = null)
        {
            var columnOf = surface.ColumnOfSpans();
            var added = new List<ProbeCandidate>();
            var sites = new Dictionary<Vector2Int, List<Site>>();
            float bucket = Mathf.Max(settings.RepairSpacing, 1f);
            var placed = new List<ProbeCandidate>();
            foreach (var point in points.OrderByDescending(point => point.outside).ThenByDescending(point => point.leak).ThenBy(point => point.span))
            {
                cancel.ThrowIfCancellationRequested();
                var at = Position(surface, columnOf, point.span);
                int side = ProbeOutdoorSurface.Side(surface.Spans[point.span]);
                // Spaced on its own side only: a place by the edge of a shadow or a cover gets a pair on each side of it.
                if (Taken(sites, bucket, at, side, settings.RepairSpacing, settings.LevelGap))
                    continue;
                placed.Clear();
                string reason = why?.Invoke(point.span) ?? (point.outside ? OutsideReason : LeakReason);
                PlacePair(surface, geometry, settings, columnOf, point.span, reason, placed, occupied);
                var low = placed.FirstOrDefault(candidate => candidate.status == ProbeCandidateStatus.Accepted);
                if (low == null)
                    continue;
                // Where the pair went (a model on the place moves it up to PlaceReach): the next pairs keep their spacing from it.
                var went = new Vector3(low.position.x, at.y, low.position.z);
                if ((went - at).sqrMagnitude > 1e-4f && Taken(sites, bucket, went, side, settings.RepairSpacing, settings.LevelGap))
                    continue;
                Take(sites, bucket, new Site { position = went, side = side });
                added.AddRange(placed);
            }
            return added;
        }

        internal static float Spacing(Kind kind, ProbeOutdoorSettings settings) =>
            kind == Kind.Rim || kind == Kind.Fill ? settings.MaxSpacing : settings.EdgeSpacing;

        private static string Reason(Kind kind, int side)
        {
            switch (kind)
            {
                case Kind.Entrance: return EntranceReason;
                case Kind.CoverEdge: return side == 1 ? UnderCoverReason : UnderSkyReason;
                case Kind.SunEdge: return side == 2 ? ShadowReason : SunReason;
                case Kind.Rim: return RimReason;
                default: return FillReason;
            }
        }

        private static void Add(ref Counts counts, Kind kind, int probes)
        {
            switch (kind)
            {
                case Kind.Entrance: counts.Entrances += probes; break;
                case Kind.CoverEdge: counts.CoverEdges += probes; break;
                case Kind.SunEdge: counts.SunEdges += probes; break;
                case Kind.Rim: counts.Rims += probes; break;
                default: counts.Fill += probes; break;
            }
        }

        // Every place probes can go (reachable, outside the rooms) with its kind, in the order they are taken: by kind, then
        // by a hash of where the place stands in the world.
        private static List<(int span, Kind kind)> Order(ProbeOutdoorSurface surface, int[] columnOf, ProbeOutdoorSettings settings, CancellationToken cancel)
        {
            var order = new List<(int span, Kind kind, uint key)>();
            for (int span = 0; span < surface.Spans.Length; span++)
            {
                if ((span & 0xFFF) == 0)
                    cancel.ThrowIfCancellationRequested();
                if (ProbeOutdoorSurface.Open(surface.Spans[span]))
                    order.Add((span, Classify(surface, columnOf, span, settings), Key(surface, columnOf, span)));
            }
            return order.OrderBy(entry => entry.kind).ThenBy(entry => entry.key).ThenBy(entry => entry.span).Select(entry => (entry.span, entry.kind)).ToList();
        }

        // What a place is: a doorstep; by the edge of what is overhead (a neighbour of its level is on the other side); on the
        // rim (a neighbour has no open place of its level); or open ground. EdgeSpacing 0: the light's changes are not looked for.
        internal static Kind Classify(ProbeOutdoorSurface surface, int[] columnOf, int span, ProbeOutdoorSettings settings)
        {
            var here = surface.Spans[span];
            bool lightChanges = settings.EdgeSpacing > 0f;
            if (here.entrance && lightChanges)
                return Kind.Entrance;
            var next = new int[4];
            surface.Neighbours(span, columnOf[span], settings.LevelGap, next);
            bool rim = false, edge = false, sun = false;
            foreach (int other in next)
            {
                if (other < 0)
                    rim = true;
                else
                {
                    edge |= surface.Spans[other].covered != here.covered;
                    sun |= ProbeOutdoorSurface.Side(surface.Spans[other]) != ProbeOutdoorSurface.Side(here);
                }
            }
            if (edge && lightChanges)
                return Kind.CoverEdge;
            if (sun && lightChanges)
                return Kind.SunEdge;
            return rim ? Kind.Rim : Kind.Fill;
        }

        // A hash of the place's column in the world's multiples of the column size and of its height in metres: the order
        // looks random, has no rows and does not change with the region.
        private static uint Key(ProbeOutdoorSurface surface, int[] columnOf, int span)
        {
            var center = surface.ColumnCenter(columnOf[span]);
            unchecked
            {
                uint h = (uint)Mathf.RoundToInt(center.x / surface.ColumnSize) * 73856093u;
                h ^= (uint)Mathf.RoundToInt(center.z / surface.ColumnSize) * 19349663u;
                h ^= (uint)Mathf.RoundToInt(surface.Spans[span].floor) * 83492791u;
                h ^= h >> 16;
                h *= 0x7FEB352Du;
                h ^= h >> 15;
                h *= 0x846CA68Bu;
                return h ^ (h >> 16);
            }
        }

        private static Vector3 Position(ProbeOutdoorSurface surface, int[] columnOf, int span)
        {
            var at = surface.ColumnCenter(columnOf[span]);
            at.y = surface.Spans[span].floor;
            return at;
        }

        private static Vector2Int Bucket(Vector3 position, float size) =>
            new Vector2Int(Mathf.FloorToInt(position.x / size), Mathf.FloorToInt(position.z / size));

        private static void Take(Dictionary<Vector2Int, List<Site>> sites, float size, Site site)
        {
            var key = Bucket(site.position, size);
            if (!sites.TryGetValue(key, out var list))
                sites[key] = list = new List<Site>();
            list.Add(site);
        }

        // Whether a probe of the place's level and side (cover, the sun's shadow) stands within `spacing` of it.
        private static bool Taken(Dictionary<Vector2Int, List<Site>> sites, float size, Vector3 at, int side, float spacing, float gap)
        {
            var key = Bucket(at, size);
            float limit = spacing * spacing;
            for (int x = -1; x <= 1; x++)
                for (int z = -1; z <= 1; z++)
                {
                    if (sites.TryGetValue(key + new Vector2Int(x, z), out var list) && list.Any(site => Near(site, at, side, limit, gap)))
                        return true;
                }
            return false;
        }

        private static bool Near(Site site, Vector3 at, int side, float limit, float gap)
        {
            float dx = site.position.x - at.x, dz = site.position.z - at.z;
            return (side < 0 || site.side == side) && Mathf.Abs(site.position.y - at.y) <= gap && dx * dx + dz * dz < limit;
        }

        // The open places of the place's level and side within PlaceReach of it (measured, not a square), nearest first: where
        // its pair may go when a model stands on the place itself.
        private static List<int> Around(ProbeOutdoorSurface surface, int[] columnOf, int span, ProbeOutdoorSettings settings)
        {
            var here = surface.Spans[span];
            int column = columnOf[span], x0 = column % surface.SizeX, z0 = column / surface.SizeX;
            float cells = Mathf.Max(0f, settings.PlaceReach / surface.ColumnSize);
            int reach = Mathf.FloorToInt(cells);
            float limit = cells * cells + 1e-3f;
            var around = new List<(int span, int distance)>();
            for (int z = Mathf.Max(0, z0 - reach); z <= Mathf.Min(surface.SizeZ - 1, z0 + reach); z++)
                for (int x = Mathf.Max(0, x0 - reach); x <= Mathf.Min(surface.SizeX - 1, x0 + reach); x++)
                {
                    int distance = (x - x0) * (x - x0) + (z - z0) * (z - z0);
                    if (distance > limit)
                        continue;
                    int next = surface.OpenAtLevel(z * surface.SizeX + x, here.floor, settings.LevelGap);
                    if (next >= 0 && ProbeOutdoorSurface.Side(surface.Spans[next]) == ProbeOutdoorSurface.Side(here))
                        around.Add((next, distance));
                }
            return around.OrderBy(entry => entry.distance).ThenBy(entry => surface.Spans[entry.span].floor).Select(entry => entry.span).ToList();
        }

        // One place: the probes go over the free place nearest to it.
        private static void PlacePair(ProbeOutdoorSurface surface, ProbeGeometryIndex geometry, ProbeOutdoorSettings settings, int[] columnOf,
            int span, string what, List<ProbeCandidate> candidates, Func<Vector3, bool> occupied = null)
        {
            ProbeCandidate lowOnly = null, highBlocked = null, lowBlocked = null;
            foreach (int index in Around(surface, columnOf, span, settings))
            {
                var place = surface.Spans[index];
                var ground = Position(surface, columnOf, index);
                float room = place.ceiling - place.floor - settings.MinClearance;
                if (occupied != null && occupied(ground + Vector3.up * Mathf.Min(settings.LowHeight, room)))
                    continue;
                var low = Make(ground + Vector3.up * Mathf.Min(settings.LowHeight, room), ProbeCandidatePurpose.OutdoorLow,
                    what + ", low over the ground", geometry, settings);
                if (low.status == ProbeCandidateStatus.Rejected)
                {
                    lowBlocked = lowBlocked ?? low;
                    continue;
                }
                float highY = Mathf.Min(settings.HighHeight, room);
                if (highY - (low.position.y - place.floor) < settings.MinLayerGap)
                {
                    candidates.Add(low);
                    return;
                }
                var high = Make(ground + Vector3.up * highY, ProbeCandidatePurpose.OutdoorHigh,
                    what + (float.IsPositiveInfinity(place.ceiling) ? ", over the player's head" : ", under what is overhead"), geometry, settings);
                if (high.status != ProbeCandidateStatus.Rejected)
                {
                    candidates.Add(low);
                    candidates.Add(high);
                    return;
                }
                // A model hangs over this place: the pair goes to the next place free at both heights.
                if (lowOnly == null)
                {
                    lowOnly = low;
                    highBlocked = high;
                }
            }
            // No place free at both heights: the low probe alone where it stood free, the upper one kept as rejected so the
            // debug view and the report can say why this place has a probe less; no free place at all: the low one rejected.
            if (lowOnly != null)
            {
                candidates.Add(lowOnly);
                candidates.Add(highBlocked);
            }
            else if (lowBlocked != null)
                candidates.Add(lowBlocked);
        }

        private static ProbeCandidate Make(Vector3 position, ProbeCandidatePurpose purpose, string reason, ProbeGeometryIndex geometry, ProbeOutdoorSettings settings)
        {
            var candidate = new ProbeCandidate { position = position, found = position, purpose = purpose, reason = reason, status = ProbeCandidateStatus.Accepted };
            if (geometry == null)
                return candidate;
            if (geometry.Nearest(position, 2f, out var nearest))
                candidate.clearance = nearest.distance;
            if (!geometry.IsFree(position, settings.MinClearance))
                ProbeCandidateGenerator.Reject(candidate, "No free place over the ground here: inside a model or too close to a surface");
            else
                candidate.check = "Free place over ground the player can reach";
            return candidate;
        }
    }
}
