// VisibilityScene.Parkour.cs — the places the player gets to by parkour: the pieces of a NavMesh built from the colliders
// that no walk reaches (a box, a ledge, a roof, the next roof over a gap), climbed onto, jumped to or dropped onto from where
// the player already is, and again from each piece so reached. Pure data but for the wall test passed in.

using System;
using System.Collections.Generic;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal sealed partial class VisibilityScene
    {
        /// <summary>How far parkour takes the player from a floor it stands on, metres.</summary>
        internal struct Parkour
        {
            // Up onto a higher floor (a climb, a mantle), across between two floors' walkable edges (a jump; 0: none), down onto
            // a lower one; step: how far apart two floors' edges lie with no gap between them (a climb or a drop from one edge
            // onto the next floor), two agent radii.
            public float climb, gap, drop, step;

            /// <summary>
            /// The settings' reach between two NavMesh edges: a built NavMesh stops an agent's radius short of each edge, so a
            /// jump across a gap spans two radii more between them than between the walls.
            /// </summary>
            internal static Parkour For(VisibilitySettings settings, float agentRadius) => new Parkour
            {
                climb = Mathf.Max(0f, settings.climbHeight),
                gap = settings.jumpGap > 0f ? settings.jumpGap + 2f * Mathf.Max(0f, agentRadius) : 0f,
                drop = Mathf.Max(0f, settings.dropHeight),
                step = 2f * Mathf.Max(0f, agentRadius),
            };
        }

        // The most rounds of climbing from what the last round reached: a level's roofs are not a staircase of more.
        internal const int MaxParkourRounds = 16;

        // Metres between two points tested on a piece's floor: an edge point is at most a third of this from the nearest.
        const float ParkourStep = .5f;

        // How near the level's walking a point of a built piece lies when the piece is on the same floor, metres: less than
        // any climb (a box top a knee high by the floor is a separate floor), more than two NavMeshes of one floor differ by.
        internal const float SameFloor = .3f;

        // Points of a floor tried round a point of another when the nearest way between them is walled: directions around it,
        // a ring each ParkourStep out to the reach, and the most of them tested for walls per pair of points.
        const int DepartureDirections = 8, MaxDepartures = 8;

        // How high over the higher floor the way from one floor to the other is tested for a wall, metres.
        const float ParkourClearance = .5f;

        // The places a NavMesh built from the colliders walks (built) that parkour gets the player to from the walking (level):
        // a piece of built (its triangles joined at corners) is reached when a point of it lies within reach of a point of the
        // level or of a piece reached before (Parkour: up to climb above it, down to drop below, across up to gap apart) with no
        // wall between (blocked, from the floor the player leaves to the one reached; null: none). A piece the level's walking
        // already stands on (a point of it by the level's floor) is the level's own: Joined adds it, or Walk into rooms is off and it stays out. The level's unwalkable
        // part (an A* graph's nodes that are not Walkable) is never climbed onto: a built triangle near it is dropped first.
        internal static List<ProbeTriangle> Climbed(List<ProbeTriangle> built, List<ProbeTriangle> level, Parkour reach,
            Func<Vector3, Vector3, bool> blocked = null, List<ProbeTriangle> unwalkable = null, System.Threading.CancellationToken cancel = default,
            int workers = 1)
        {
            var result = new List<ProbeTriangle>();
            if (built == null || level == null || built.Count == 0 || level.Count == 0 || reach.climb <= 0f && reach.gap <= 0f && reach.drop <= 0f
                || reach.gap <= 0f && reach.step <= 0f)
                return result;
            if (unwalkable != null && unwalkable.Count > 0)
                built = OffUnwalkable(built, unwalkable, cancel);
            if (built.Count == 0) return result;

            var pieces = Pieces(built);
            var labels = pieces.Labels(out int count);
            var members = new List<int>[count];
            for (int i = 0; i < built.Count; i++)
                (members[labels[i]] ?? (members[labels[i]] = new List<int>())).Add(i);

            // A piece on the level's own floor (a point of it on or by the level's walking) is the level's, never climbed onto.
            var reached = new bool[count];
            var onLevel = new TriangleCells(level, SameFloor);
            for (int piece = 0; piece < count; piece++)
                foreach (int i in members[piece])
                {
                    cancel.ThrowIfCancellationRequested();
                    if (!Touches(built[i], onLevel)) continue;
                    reached[piece] = true;
                    break;
                }

            float across = Mathf.Max(reach.gap, reach.step);
            float far = Mathf.Sqrt(across * across + Mathf.Max(reach.climb, reach.drop) * Mathf.Max(reach.climb, reach.drop));
            far = Mathf.Max(far, .01f);
            // Whether the move from a point of one floor to a point of another is within reach, walls aside.
            bool Fits(Vector3 to, Vector3 from)
            {
                float rise = to.y - from.y;
                if (rise > reach.climb || -rise > reach.drop) return false;
                float dx = to.x - from.x, dz = to.z - from.z;
                if (dx * dx + dz * dz > across * across) return false;
                // With no jump, a move between floors of one height is none: only a climb or a drop takes the player over.
                return reach.gap > 0f || Mathf.Abs(rise) >= SameFloor;
            }
            bool Open(Vector3 from, Vector3 to) => blocked == null || !blocked(from, to);
            // Whether the player gets to p from the triangle: from its point nearest p, else, when that way is out of reach or
            // walled, from other points of it around p (a jump round the end of a low wall), a few of them tested for walls.
            bool Departs(Vector3 p, ProbeTriangle t, Vector3 nearest)
            {
                if (Fits(p, nearest) && Open(nearest, p)) return true;
                int tested = 0;
                for (float r = ParkourStep; r <= across + 1e-3f; r += ParkourStep)
                    for (int k = 0; k < DepartureDirections; k++)
                    {
                        float angle = k * (2f * Mathf.PI / DepartureDirections);
                        var around = p + new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * r;
                        var q = TriangleBvh.ClosestPointOnTriangle(around, t.a, t.b, t.c, out _);
                        if ((q - nearest).sqrMagnitude < 1e-4f || !Fits(p, q)) continue;
                        if (Open(q, p)) return true;
                        if (++tested >= MaxDepartures) return false;
                    }
                return false;
            }

            // Each round climbs from what the round before reached (the level first): a piece out of reach of the older floors
            // stays out of their reach.
            var from = level;
            for (int round = 0; round < MaxParkourRounds && from.Count > 0; round++)
            {
                var cells = new TriangleCells(from, far);
                var next = new List<ProbeTriangle>();
                // The pieces of a round are tested each on its own (workers at once, see Joined): a piece reached this round
                // is climbed from only the next round, so the round's answers do not hang on each other's.
                var now = new bool[count];
                ForEach(count, workers, cancel, piece =>
                    now[piece] = !reached[piece] && Reached(members[piece], built, cells, Departs));
                for (int piece = 0; piece < count; piece++)
                {
                    if (!now[piece]) continue;
                    reached[piece] = true;
                    foreach (int i in members[piece]) next.Add(built[i]);
                }
                result.AddRange(next);
                from = next;
            }
            return result;
        }

        // Whether a point of the triangle lies within the cells' reach of their triangles.
        static bool Touches(ProbeTriangle t, TriangleCells cells)
        {
            foreach (var p in Samples(t, ParkourStep))
                if (cells.Any(p, null)) return true;
            return false;
        }

        // Whether a point of the piece's triangles is reached from the cells' triangles as departs takes it (the point, a
        // triangle within reach of it, that triangle's point nearest it).
        static bool Reached(List<int> piece, List<ProbeTriangle> built, TriangleCells cells, Func<Vector3, ProbeTriangle, Vector3, bool> departs)
        {
            foreach (int i in piece)
                foreach (var p in Samples(built[i], ParkourStep))
                    if (cells.AnyTriangle(p, (t, q) => departs(p, t, q))) return true;
            return false;
        }

        // Whether a wall (a collider the blocks test keeps: an open door is none) stands in the way from one floor to another
        // over the higher of the two: up from the floor left, across over the top, down onto the floor reached. Every layer is
        // queried: a wall on Ignore Raycast still stops the player.
        static bool OverObstructed(Vector3 from, Vector3 to, Func<Collider, bool> blocks)
        {
            float top = Mathf.Max(from.y, to.y) + ParkourClearance;
            var start = from + Vector3.up * ParkourClearance;
            var overFrom = new Vector3(from.x, top, from.z);
            var overTo = new Vector3(to.x, top, to.z);
            var end = to + Vector3.up * ParkourClearance;
            return Segment(start, overFrom, blocks) || Segment(overFrom, overTo, blocks) || Segment(overTo, end, blocks);
        }

        static bool Segment(Vector3 a, Vector3 b, Func<Collider, bool> blocks)
        {
            var d = b - a;
            float length = d.magnitude;
            if (length < 1e-4f) return false;
            foreach (var hit in Physics.RaycastAll(a, d / length, length, Physics.AllLayers, QueryTriggerInteraction.Ignore))
                if (blocks(hit.collider)) return true;
            return false;
        }

        static float Area(List<ProbeTriangle> triangles)
        {
            float area = 0f;
            foreach (var t in triangles) area += t.Area;
            return area;
        }
    }
}
