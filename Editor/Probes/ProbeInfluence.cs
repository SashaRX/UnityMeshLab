// ProbeInfluence.cs — what lights one point of the player through the probes: the tetrahedron of Unity's tetrahedralization
// that holds it, its four probes with their barycentric weights, and for each probe whether the straight line from the point
// to it crosses a wall (the first wall it meets, where, and how much weight comes from behind it). The tetrahedron's six edges
// with their lengths and whether they cross geometry tell a long link over a roof or through the open from light carried
// through a building. Pure data in and out: the Scene view's inspector draws it, the route and the repairs count with it.

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace SashaRX.UnityMeshLab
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

        // barrier: the sources that stop light between the point and a probe (walls, floors; not furniture). null: every triangle.
        public static ProbeInfluence Of(Vector3 point, ProbeLayout.Hull hull, ProbeGeometryIndex geometry, Func<int, bool> barrier)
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
                var direction = corner.position - point;
                if (geometry != null && direction.sqrMagnitude > 1e-8f
                    && geometry.Ray(point, direction.normalized, direction.magnitude, out var hit, barrier))
                {
                    corner.blocked = true;
                    corner.hit = hit.point;
                    corner.barrier = hit.source;
                }
                influence.Corners[k] = corner;
            }
            for (int e = 0; e < Pairs.Length; e++)
            {
                var (a, b) = Pairs[e];
                var edge = new Edge { from = a, to = b, length = Vector3.Distance(tetrahedron[a], tetrahedron[b]), source = -1 };
                var direction = tetrahedron[b] - tetrahedron[a];
                if (geometry != null && direction.sqrMagnitude > 1e-8f
                    && geometry.Ray(tetrahedron[a], direction.normalized, direction.magnitude, out var hit))
                {
                    edge.crosses = true;
                    edge.hit = hit.point;
                    edge.source = hit.source;
                }
                influence.Edges[e] = edge;
            }
            return influence;
        }

        // What the inspector says of the point, one line per probe and per edge. name: a source's name (its path), or null.
        public List<string> Describe(Func<int, string> name)
        {
            var lines = new List<string>();
            if (!Inside)
            {
                lines.Add($"{Point:F2}: outside every tetrahedron of the probes");
                return lines;
            }
            lines.Add($"{Point:F2}: tetrahedron {Tetrahedron}, weight from behind a wall {BlockedWeight:0.000}, longest edge {LongestEdge:0.0} m");
            for (int k = 0; k < 4; k++)
            {
                var corner = Corners[k];
                lines.Add($"probe {k + 1} at {corner.position:F2}, weight {corner.weight:0.000}"
                    + (corner.blocked ? $", behind {name?.Invoke(corner.barrier) ?? "a wall"} (hit at {corner.hit:F2})" : ", seen"));
            }
            foreach (var edge in Edges)
                lines.Add($"edge {edge.from + 1}–{edge.to + 1}: {edge.length:0.0} m"
                    + (edge.crosses ? $", crosses {name?.Invoke(edge.source) ?? "geometry"} at {edge.hit:F2}" : ""));
            return lines;
        }
    }
}
