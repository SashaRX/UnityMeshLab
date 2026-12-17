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
        // What a reason starts with tells the probe's class (ProbeResultSummary.ClassOf): keep the starts when rewording.
        internal const string CoverEdgePrefix = "Edge of a cover";
        internal const string SunEdgePrefix = "Edge of the sun's shadow";
        private const string UnderCoverReason = CoverEdgePrefix + ", the side under it";
        private const string UnderSkyReason = CoverEdgePrefix + ", the side under the sky";
        internal const string EntranceReason = "By the way into a room";
        private const string RimReason = "Rim of the ground the player reaches";
        internal const string FillPrefix = "Open ground";
        private const string FillReason = FillPrefix + " between the places where the light changes";
        private const string SunReason = SunEdgePrefix + ", the side in the sun";
        internal const string RepairPrefix = "Added by the check: ";
        private const string OutsideReason = RepairPrefix + "the place was outside the probes";
        private const string LeakReason = RepairPrefix + "the place took light from behind a wall";
        private const string ShadowReason = SunEdgePrefix + ", the side in the shadow";

        // The kinds of places, in the order they are taken.
        internal enum Kind { Entrance, Corner, CoverEdge, SunEdge, Rim, Fill }

        // Probes placed, by kind.
        internal struct Counts
        {
            public int AtCorners, Entrances, CoverEdges, SunEdges, Rims, Fill;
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
        // walls: the sources a corner's faces may be (walls, not furniture or props); null: every triangle.
        public static List<ProbeCandidate> Place(ProbeOutdoorSurface surface, ProbeGeometryIndex geometry, ProbeOutdoorSettings settings,
            CancellationToken cancel, out Counts counts, Func<int, bool> walls = null, ProbeSourceFilter casts = null)
        {
            counts = default;
            var columnOf = surface.ColumnOfSpans();
            surface.CornerPoints.Clear();
            var order = Order(surface, columnOf, geometry, settings, cancel, walls);
            var sites = new Dictionary<Vector2Int, List<Site>>(GridKeyComparer.Cell2);
            // Places where a model took every spot: one rejected probe marks each, no nearer than its kind's spacing.
            var blocked = new Dictionary<Vector2Int, List<Site>>(GridKeyComparer.Cell2);
            float bucket = Mathf.Max(Mathf.Max(settings.MaxSpacing, settings.EdgeSpacing), settings.CoverEdgeSpacing, 1f);
            var candidates = new List<ProbeCandidate>();
            var placed = new List<ProbeCandidate>();
            counts.SunEdges += AlongShadows(surface, columnOf, geometry, settings, casts, cancel, candidates, sites, bucket);
            for (int n = 0; n < order.Count; n++)
            {
                if ((n & 0x3FF) == 0)
                    cancel.ThrowIfCancellationRequested();
                var (span, kind, why) = order[n];
                var at = Position(surface, columnOf, span);
                int side = ProbeOutdoorSurface.Side(surface.Spans[span]);
                if (Taken(sites, bucket, at, side, Spacing(kind, settings), settings.LevelGap))
                    continue;
                placed.Clear();
                PlacePair(surface, geometry, settings, columnOf, span, why ?? Reason(kind, side), placed);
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

        // The probes along the sun's shadow (ProbeShadowEdges), before every other kind: their places are taken for the kinds
        // after them. casts: what throws the baked sun's shadow (null: every triangle). The number accepted.
        private static int AlongShadows(ProbeOutdoorSurface surface, int[] columnOf, ProbeGeometryIndex geometry, ProbeOutdoorSettings settings,
            ProbeSourceFilter casts, CancellationToken cancel, List<ProbeCandidate> candidates, Dictionary<Vector2Int, List<Site>> sites, float bucket)
        {
            if (settings.ShadowEdgeSpacing <= 0f || settings.SunDirection.sqrMagnitude < 1e-6f)
                return 0;
            var sun = geometry == null ? null
                : new ProbeShadowEdges.Sun { geometry = geometry, casts = casts, towards = settings.SunDirection.normalized, reach = settings.SunReach,
                    disc = settings.ShadowPenumbraReach > 0f ? ProbeOutdoorSurface.SunRays(settings.SunDirection.normalized, settings.SunAngle) : null };
            var placed = new List<ProbeCandidate>();
            var low = new List<int>();
            foreach (var crossing in ProbeShadowEdges.Chosen(ProbeShadowEdges.Crossings(surface, columnOf, settings, cancel), settings))
            {
                cancel.ThrowIfCancellationRequested();
                ProbeShadowEdges.Place(surface, columnOf, settings, sun, crossing,
                    (point, purpose, reason) => Make(point, purpose, reason, geometry, settings, surface), placed, low);
            }
            foreach (int span in low)
                Take(sites, bucket, new Site { position = Position(surface, columnOf, span), side = ProbeOutdoorSurface.Side(surface.Spans[span]) });
            candidates.AddRange(placed);
            return placed.Count;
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
            var sites = new Dictionary<Vector2Int, List<Site>>(GridKeyComparer.Cell2);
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

        internal static float Spacing(Kind kind, ProbeOutdoorSettings settings)
        {
            switch (kind)
            {
                case Kind.Corner: return CornerSpacing;
                case Kind.Rim:
                case Kind.Fill: return settings.MaxSpacing;
                // With the light's other changes left to the check, a cover's edge keeps its own spacing.
                case Kind.CoverEdge: return settings.EdgeSpacing > 0f ? settings.EdgeSpacing : settings.CoverEdgeSpacing;
                default: return settings.EdgeSpacing;
            }
        }

        // The places of one corner stand apart by more than this; two corners' places nearer than it are one.
        private const float CornerSpacing = 1f;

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
                case Kind.Corner: counts.AtCorners += probes; break;
                case Kind.Entrance: counts.Entrances += probes; break;
                case Kind.CoverEdge: counts.CoverEdges += probes; break;
                case Kind.SunEdge: counts.SunEdges += probes; break;
                case Kind.Rim: counts.Rims += probes; break;
                default: counts.Fill += probes; break;
            }
        }

        // Every place probes can go (reachable, outside the rooms) with its kind, in the order they are taken: by kind, then
        // by a hash of where the place stands in the world. The corners' places come after the doorsteps', each with its own
        // reason; the points walked round the corners go to the surface (CornerPoints).
        private static List<(int span, Kind kind, string reason)> Order(ProbeOutdoorSurface surface, int[] columnOf, ProbeGeometryIndex geometry,
            ProbeOutdoorSettings settings, CancellationToken cancel, Func<int, bool> walls)
        {
            var order = new List<(int span, Kind kind, uint key, string reason)>();
            // The corners go into the sparse start of the choice by the error too (EdgeSpacing 0): the error is not measured
            // densely enough at a corner to find them.
            if (settings.Corners)
                foreach (var (span, reason) in Corners(surface, columnOf, geometry, settings, cancel, surface.CornerPoints, walls))
                    order.Add((span, Kind.Corner, Key(surface, columnOf, span), reason));
            // The corners of walls aslant to the axes, which the columns do not show; a place the columns' corners have is theirs.
            if (settings.Corners && settings.OutlineCorners)
            {
                var taken = new HashSet<int>(order.Select(place => place.span));
                foreach (var (span, reason) in ProbeWallCorners.Corners(surface, columnOf, geometry, settings,
                    walls == null ? null : new ProbeSourceFilter(walls), taken, cancel))
                    order.Add((span, Kind.Corner, Key(surface, columnOf, span), reason));
            }
            for (int span = 0; span < surface.Spans.Length; span++)
            {
                if ((span & 0xFFF) == 0)
                    cancel.ThrowIfCancellationRequested();
                if (ProbeOutdoorSurface.Open(surface.Spans[span]))
                    order.Add((span, Classify(surface, columnOf, span, settings), Key(surface, columnOf, span), null));
            }
            return order.OrderBy(entry => entry.kind).ThenBy(entry => entry.key).ThenBy(entry => entry.span)
                .Select(entry => (entry.span, entry.kind, entry.reason)).ToList();
        }

        internal const string OuterCornerPrefix = "Outer corner of a wall";
        internal const string InnerCornerPrefix = "Inner corner of walls";
        // Added to the reason of a pair the check put on a place's side of the wall it took light through (the support).
        internal const string SupportMark = ", the pair on the place's side of the wall";

        // A probe the budget does not take out unchecked: at a corner, by the way into a room, or a support of a repair.
        internal static bool Pinned(ProbeCandidate probe) => probe.reason != null
            && (probe.reason.StartsWith(OuterCornerPrefix, StringComparison.Ordinal) || probe.reason.StartsWith(InnerCornerPrefix, StringComparison.Ordinal)
                || probe.reason.StartsWith(EntranceReason, StringComparison.Ordinal) || probe.reason.Contains(SupportMark)
                || probe.reason.StartsWith(SunEdgePrefix + ProbeShadowEdges.CornerMark, StringComparison.Ordinal));

        // What an open-space probe was put for, as its priority: the factor of its weight in a merge (ProbeWeights), and what
        // the clean-up may take. A corner (of walls, of the sun's shadow), a way into a room and a support stand where the
        // shape of the light turns; a probe along the edge of a shadow or of a cover where the light changes; one the check
        // added, where a place of the player's failed; the open ground's fill, where nothing else stood.
        internal const float CornerPriority = 4f, EdgePriority = 2.5f, RepairPriority = 1.5f, FillPriority = 1f;

        internal static float Priority(ProbeCandidate probe)
        {
            if (probe.reason == null)
                return FillPriority;
            if (Pinned(probe))
                return CornerPriority;
            if (probe.reason.StartsWith(SunEdgePrefix, StringComparison.Ordinal) || probe.reason.StartsWith(CoverEdgePrefix, StringComparison.Ordinal))
                return EdgePriority;
            return probe.reason.StartsWith(FillPrefix, StringComparison.Ordinal) || probe.reason.StartsWith(RimReason, StringComparison.Ordinal)
                ? FillPriority : RepairPriority;
        }

        // Put for a change of the light, not for a place of the player's: the measure at the places does not see what such a
        // probe is for (the light between the places), so the clean-up by that measure leaves it.
        internal static bool ForTheLightsChange(ProbeCandidate probe) => Priority(probe) >= EdgePriority;

        // The corners of the walls round the reached ground, read from its columns: at an outer corner a column has open
        // columns of its level on two sides and none on the diagonal between them; at an inner corner it has none on two
        // sides that meet. Each face must run MinCornerFace from the corner with open ground two columns deep in front of it,
        // and a wall must stand at the face (geometry: a ray at the places' height meets it within two columns); a step down or
        // the edge of the region is no wall. The places: an outer corner's on its bisector and on each face CornerReach back,
        // an inner corner's on its bisector, each CornerOffset off the faces, at the corner's level. walk: the points a metre
        // off the faces every half metre, from CornerReach and a metre past it round the corner, at the places' height.
        // walkOff, walkHeight: the walk further off the faces or at another height (a walk no place of the check stands on);
        // walkHeight below 0 is the places' height.
        internal static List<(int span, string reason)> Corners(ProbeOutdoorSurface surface, int[] columnOf, ProbeGeometryIndex geometry,
            ProbeOutdoorSettings settings, CancellationToken cancel, List<(Vector3 point, int span)> walk = null, Func<int, bool> walls = null,
            float walkOff = 1f, float walkHeight = -1f)
        {
            float height = walkHeight < 0f ? settings.MeasureHeight : walkHeight;
            var wallFilter = walls == null ? null : new ProbeSourceFilter(walls);
            var places = new List<(int span, string reason)>();
            float size = surface.ColumnSize;
            int run = Mathf.Max(1, Mathf.CeilToInt(settings.MinCornerFace / size - 1e-3f));
            for (int span = 0; span < surface.Spans.Length; span++)
            {
                if ((span & 0xFFF) == 0)
                    cancel.ThrowIfCancellationRequested();
                if (!ProbeOutdoorSurface.Open(surface.Spans[span]))
                    continue;
                int column = columnOf[span], x = column % surface.SizeX, z = column / surface.SizeX;
                float floor = surface.Spans[span].floor;
                foreach (var (dx, dz) in Diagonals)
                {
                    // Where the faces meet: half a column off, or where the walls are met.
                    var vertex = surface.ColumnCenter(column) + new Vector3(dx, 0f, dz) * (size * .5f);
                    vertex.y = floor;
                    bool outer = Free(x + dx, z) && Free(x, z + dz) && Closed(x + dx, z + dz);
                    bool inner = !outer && Closed(x + dx, z) && Closed(x, z + dz);
                    if (outer)
                    {
                        bool faces = true;
                        for (int k = 0; k < run && faces; k++)
                            faces = Closed(x + dx, z + dz + k * dz) && Free(x, z + dz + k * dz) && Free(x - dx, z + dz + k * dz)
                                && Closed(x + dx + k * dx, z + dz) && Free(x + dx + k * dx, z) && Free(x + dx + k * dx, z - dz);
                        if (!faces || !Wall(x, z + dz, dx, 0, ref vertex.x) || !Wall(x + dx, z, 0, dz, ref vertex.z))
                            continue;
                        float o = settings.CornerOffset, reach = settings.CornerReach;
                        Add(vertex + new Vector3(-dx * o, 0f, -dz * o), OuterCornerPrefix + ", at the turn");
                        Add(vertex + new Vector3(-dx * o, 0f, dz * reach), OuterCornerPrefix + ", on one face before the turn");
                        Add(vertex + new Vector3(dx * reach, 0f, -dz * o), OuterCornerPrefix + ", on the other face before the turn");
                        // Along one face to the turn, round it and along the other.
                        for (float along = reach + 1f; along >= -1e-3f; along -= .5f)
                            Walk(vertex + new Vector3(-dx * walkOff, 0f, dz * along));
                        Walk(vertex + new Vector3(-dx, 0f, -dz) * (.7071f * walkOff));
                        for (float along = 0f; along <= reach + 1f + 1e-3f; along += .5f)
                            Walk(vertex + new Vector3(dx * along, 0f, -dz * walkOff));
                    }
                    else if (inner)
                    {
                        bool faces = true;
                        for (int k = 0; k < run && faces; k++)
                            faces = Closed(x + dx, z - k * dz) && Free(x, z - k * dz) && Free(x - dx, z - k * dz)
                                && Closed(x - k * dx, z + dz) && Free(x - k * dx, z) && Free(x - k * dx, z - dz);
                        if (!faces || !Wall(x, z, dx, 0, ref vertex.x) || !Wall(x, z, 0, dz, ref vertex.z))
                            continue;
                        float o = settings.CornerOffset;
                        Add(vertex + new Vector3(-dx * o, 0f, -dz * o), InnerCornerPrefix);
                        for (float along = settings.CornerReach + 1f; along >= 1f - 1e-3f; along -= .5f)
                            Walk(vertex + new Vector3(-dx * walkOff, 0f, -dz * along));
                        for (float along = 1.5f; along <= settings.CornerReach + 1f + 1e-3f; along += .5f)
                            Walk(vertex + new Vector3(-dx * along, 0f, -dz * walkOff));
                    }
                }

                bool Inside(int cx, int cz) => cx >= 0 && cz >= 0 && cx < surface.SizeX && cz < surface.SizeZ;
                bool Free(int cx, int cz) => Inside(cx, cz) && surface.OpenAtLevel(cz * surface.SizeX + cx, floor, settings.LevelGap) >= 0;
                // No open place of the level in a column of the region: something stands there (the wall is checked apart).
                bool Closed(int cx, int cz) => Inside(cx, cz) && surface.OpenAtLevel(cz * surface.SizeX + cx, floor, settings.LevelGap) < 0;
                // A wall in front of the open column (cx, cz) towards (dx, dz), within two columns (the face may pass through the
                // middle of the closed column), at the places' height; face: where it is met along the ray's axis.
                bool Wall(int cx, int cz, int dx, int dz, ref float face)
                {
                    if (geometry == null)
                        return true;
                    var from = surface.ColumnCenter(cz * surface.SizeX + cx) + Vector3.up * (floor + settings.MeasureHeight);
                    if (!geometry.Ray(from, new Vector3(dx, 0f, dz), size * 2f, out var hit, wallFilter))
                        return false;
                    face = dx != 0 ? hit.point.x : hit.point.z;
                    return true;
                }
                void Add(Vector3 at, string reason)
                {
                    int place = surface.ColumnAt(at);
                    int open = place < 0 ? -1 : surface.OpenAtLevel(place, floor, settings.LevelGap);
                    if (open >= 0)
                        places.Add((open, reason));
                }
                // A point of the walk where the ground of the corner's level is open under it, at the places' height over it.
                void Walk(Vector3 at)
                {
                    int place = walk == null ? -1 : surface.ColumnAt(at);
                    int open = place < 0 ? -1 : surface.OpenAtLevel(place, floor, settings.LevelGap);
                    if (open < 0)
                        return;
                    var spot = surface.Spans[open];
                    at.y = spot.floor + Mathf.Min(height, (spot.ceiling - spot.floor) * .5f);
                    walk.Add((at, open));
                }
            }
            return places;
        }

        private static readonly (int dx, int dz)[] Diagonals = { (-1, -1), (1, -1), (-1, 1), (1, 1) };

        // What a place is: a doorstep; by the edge of what is overhead (a neighbour of its level is on the other side); on the
        // rim (a neighbour has no open place of its level); or open ground. EdgeSpacing 0: the light's changes are not looked for,
        // but for the covered side of a cover's edge with CoverEdgeSpacing: the ring of probes under a canopy the error's
        // sparse start never gives it.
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
            if (edge && (lightChanges || (here.covered && settings.CoverEdgeSpacing > 0f)))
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
                    what + ", low over the ground", geometry, settings, surface);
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
                    what + (float.IsPositiveInfinity(place.ceiling) ? ", over the player's head" : ", under what is overhead"), geometry, settings, surface);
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

        private static ProbeCandidate Make(Vector3 position, ProbeCandidatePurpose purpose, string reason, ProbeGeometryIndex geometry, ProbeOutdoorSettings settings, ProbeOutdoorSurface surface)
        {
            var candidate = new ProbeCandidate { position = position, found = position, purpose = purpose, reason = reason, status = ProbeCandidateStatus.Accepted };
            if (surface.InExcluded(position))
            {
                ProbeCandidateGenerator.Reject(candidate, "Outside the calculation's volume or in an excluded box");
                return candidate;
            }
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
