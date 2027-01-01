// ProbeInfluence.cs — what lights one point of the player through the probes: the tetrahedron of Unity's tetrahedralization
// that holds it, its four probes with their barycentric weights, and for each probe whether the straight line from the point
// to it crosses a wall (the first wall it meets, where, and how much weight comes from behind it). The tetrahedron's six edges
// with their lengths and whether they cross geometry tell a long link over a roof or through the open from light carried
// through a building. Pure data in and out: the Scene view's inspector draws it, the route and the repairs count with it.

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace SashaRX.MeshLab
{
    internal sealed class ProbeInfluence
    {
        internal struct Corner
        {
            public Vector3 position;
            public float weight;
            // The line from the point to the probe meets a wall: where, and which source (-1: none).
            public bool blocked;
            public Vector3 hit;
            public int barrier;
        }

        internal struct Edge
        {
            public int from, to;
            public float length;
            // The edge between two probes of the tetrahedron crosses geometry (any wall, not only a barrier): where, and which.
            public bool crosses;
            public Vector3 hit;
            public int source;
        }

        public Vector3 Point;
        // Unity's tetrahedron holding the point; -1: the point is outside every tetrahedron (it takes the nearest face's light).
        public int Tetrahedron = -1;
        public readonly Corner[] Corners = new Corner[4];
        public readonly Edge[] Edges = new Edge[6];

        public bool Inside => Tetrahedron >= 0;
        // The weight of the probes the point cannot see past a wall: the light it takes from behind one.
        public float BlockedWeight => Inside ? Corners.Where(corner => corner.blocked).Sum(corner => corner.weight) : 0f;
        public float LongestEdge => Inside ? Edges.Max(edge => edge.length) : 0f;

        private static readonly (int, int)[] Pairs = { (0, 1), (0, 2), (0, 3), (1, 2), (1, 3), (2, 3) };

        // A segment from one point to another meets something: where, and which source.
        internal delegate bool Segment(Vector3 from, Vector3 to, out Vector3 hit, out int source);

        // barrier: the sources that stop light between the point and a probe (walls, floors; not furniture). null: every triangle.
        public static ProbeInfluence Of(Vector3 point, ProbeLayout.Hull hull, ProbeGeometryIndex geometry, Func<int, bool> barrier) =>
            Of(point, hull, geometry == null ? null : Through(geometry, barrier), geometry == null ? null : Through(geometry, null));

        // blocked: what stops light between the point and a probe; crosses: any geometry between two probes. Either may be null.
        public static ProbeInfluence Of(Vector3 point, ProbeLayout.Hull hull, Segment blocked, Segment crosses)
        {
            var influence = new ProbeInfluence { Point = point };
            int found = hull.Find(point, out var weights);
            if (found < 0)
                return influence;
            influence.Tetrahedron = found;
            var tetrahedron = hull.Tetrahedra[found];
            for (int k = 0; k < 4; k++)
            {
                var corner = new Corner { position = tetrahedron[k], weight = weights[k], barrier = -1 };
                if (blocked != null && (corner.position - point).sqrMagnitude > 1e-8f && blocked(point, corner.position, out var hit, out int source))
                {
                    corner.blocked = true;
                    corner.hit = hit;
                    corner.barrier = source;
                }
                influence.Corners[k] = corner;
            }
            for (int e = 0; e < Pairs.Length; e++)
            {
                var (a, b) = Pairs[e];
                var edge = new Edge { from = a, to = b, length = Vector3.Distance(tetrahedron[a], tetrahedron[b]), source = -1 };
                if (crosses != null && edge.length > 1e-4f && crosses(tetrahedron[a], tetrahedron[b], out var hit, out int source))
                {
                    edge.crosses = true;
                    edge.hit = hit;
                    edge.source = source;
                }
                influence.Edges[e] = edge;
            }
            return influence;
        }

        private static Segment Through(ProbeGeometryIndex geometry, Func<int, bool> filter) =>
            (Vector3 from, Vector3 to, out Vector3 at, out int source) =>
            {
                var direction = to - from;
                if (geometry.Ray(from, direction.normalized, direction.magnitude, out var hit, filter))
                {
                    at = hit.point;
                    source = hit.source;
                    return true;
                }
                at = default;
                source = -1;
                return false;
            };

        // What the inspector says of the point, one line per probe and per edge. name: a source's name (its path), or null.
        public List<string> Describe(Func<int, string> name)
        {
            var lines = new List<string>();
            if (!Inside)
            {
                lines.Add($"{Point:F2}: outside the probes, no four of them stand around it");
                return lines;
            }
            lines.Add($"{Point:F2}: between four probes; weight from behind a wall {UiNumber.Of(BlockedWeight, "0.000")}, the farthest two {UiNumber.Of(LongestEdge, "0.0")} m apart");
            for (int k = 0; k < 4; k++)
            {
                var corner = Corners[k];
                lines.Add($"probe {k + 1} at {corner.position:F2}, weight {UiNumber.Of(corner.weight, "0.000")}"
                    + (corner.blocked ? $", behind {name?.Invoke(corner.barrier) ?? "a wall"} (hit at {corner.hit:F2})" : ", seen"));
            }
            foreach (var edge in Edges)
                lines.Add($"between {edge.from + 1} and {edge.to + 1}: {UiNumber.Of(edge.length, "0.0")} m"
                    + (edge.crosses ? $", crosses {name?.Invoke(edge.source) ?? "geometry"} at {edge.hit:F2}" : ""));
            return lines;
        }
    }
}
