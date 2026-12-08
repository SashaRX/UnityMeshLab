using System.Collections.Generic;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>
    /// The axes a collision shape of a part is built along: the axes of its node when its large
    /// flat faces lie along them (within <see cref="SnapDegrees"/>), else the normals of its
    /// largest flat faces made square. Never a statistic of the points (PCA): a part built along
    /// its axes with detail on one side has a principal frame turned towards the detail, and its
    /// box comes out skewed. A part without large flat faces (a ball, a rock) keeps the node's axes.
    /// Arrays in, arrays out: safe on a worker.
    /// </summary>
    internal static class CollisionFrame
    {
        /// <summary>Faces within this many degrees are one flat direction; a direction this close to a node axis is that axis.</summary>
        internal const float SnapDegrees = 1f;

        /// <summary>A flat direction counts once its faces hold this share of the part's area.</summary>
        internal const float MinShare = .02f;

        static readonly Vector3[] NodeAxes = { Vector3.right, Vector3.up, Vector3.forward };

        internal struct Direction
        {
            internal Vector3 normal;
            internal double area;
        }

        /// <summary>The three axes, right-handed, each the one nearest a node axis in its place.</summary>
        internal static Vector3[] Axes(Vector3[] positions, int[] indices)
        {
            var directions = Directions(positions, indices);
            if (directions.Count == 0) return (Vector3[])NodeAxes.Clone();
            float cosSnap = Mathf.Cos(SnapDegrees * Mathf.Deg2Rad);
            float sinSnap = Mathf.Sin(SnapDegrees * Mathf.Deg2Rad);
            var a = directions[0].normal;
            Vector3? b = null;
            for (int i = 1; i < directions.Count && b == null; i++)
                if (Mathf.Abs(Vector3.Dot(a, directions[i].normal)) <= sinSnap) b = directions[i].normal;
            // The node's own axes when the part's flat faces lie along them.
            if (NearNodeAxis(a, cosSnap) && (b == null || NearNodeAxis(b.Value, cosSnap))) return (Vector3[])NodeAxes.Clone();
            // Without a second flat direction, the node axis most across the first keeps the part upright.
            if (b == null)
            {
                var across = NodeAxes[0];
                foreach (var axis in NodeAxes)
                    if (Mathf.Abs(Vector3.Dot(axis, a)) < Mathf.Abs(Vector3.Dot(across, a))) across = axis;
                b = across;
            }
            var c = MeshGeometry.UnitDirection(Vector3.Cross(a, b.Value));
            var square = new[] { a, MeshGeometry.UnitDirection(Vector3.Cross(c, a)), c };
            return Ordered(square);
        }

        /// <summary>The points' box along the axes.</summary>
        internal static MeshGeometry.OrientedBounds Bounds(IReadOnlyList<Vector3> points, Vector3[] axes)
        {
            var min = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
            var max = -min;
            foreach (var p in points)
            {
                var local = new Vector3(Vector3.Dot(p, axes[0]), Vector3.Dot(p, axes[1]), Vector3.Dot(p, axes[2]));
                min = Vector3.Min(min, local);
                max = Vector3.Max(max, local);
            }
            if (points.Count == 0) min = max = Vector3.zero;
            return new MeshGeometry.OrientedBounds { origin = Vector3.zero, min = min, max = max, axes = axes };
        }

        /// <summary>The flat directions of the faces, largest area first; a face and its opposite are one direction.</summary>
        internal static List<Direction> Directions(Vector3[] positions, int[] indices)
        {
            var faces = new List<(Vector3 normal, double area)>(indices.Length / 3);
            double total = 0;
            for (int t = 0; t + 2 < indices.Length; t += 3)
            {
                var cross = Vector3.Cross(positions[indices[t + 1]] - positions[indices[t]], positions[indices[t + 2]] - positions[indices[t]]);
                double area = cross.magnitude * .5;
                if (!(area > 0)) continue;
                faces.Add((MeshGeometry.UnitDirection(cross), area));
                total += area;
            }
            faces.Sort((x, y) => y.area.CompareTo(x.area));
            float cosSnap = Mathf.Cos(SnapDegrees * Mathf.Deg2Rad);
            var sums = new List<(Vector3 sum, double area)>();
            foreach (var (normal, area) in faces)
            {
                int found = -1;
                Vector3 n = normal;
                for (int d = 0; d < sums.Count && found < 0; d++)
                {
                    var dir = MeshGeometry.UnitDirection(sums[d].sum);
                    float dot = Vector3.Dot(dir, n);
                    if (Mathf.Abs(dot) < cosSnap) continue;
                    if (dot < 0) n = -n;
                    found = d;
                }
                if (found < 0) sums.Add((n * (float)area, area));
                else sums[found] = (sums[found].sum + n * (float)area, sums[found].area + area);
            }
            var directions = new List<Direction>();
            foreach (var (sum, area) in sums)
                if (area >= total * MinShare) directions.Add(new Direction { normal = MeshGeometry.UnitDirection(sum), area = area });
            directions.Sort((x, y) => y.area.CompareTo(x.area));
            return directions;
        }

        /// <summary>True when the axes are the node's own.</summary>
        internal static bool IsNodeFrame(Vector3[] axes)
            => axes != null && axes.Length == 3 && axes[0] == NodeAxes[0] && axes[1] == NodeAxes[1] && axes[2] == NodeAxes[2];

        static bool NearNodeAxis(Vector3 direction, float cosSnap)
        {
            foreach (var axis in NodeAxes)
                if (Mathf.Abs(Vector3.Dot(direction, axis)) >= cosSnap) return true;
            return false;
        }

        // Each axis in the place of the node axis it is nearest, pointing its way, right-handed.
        static Vector3[] Ordered(Vector3[] square)
        {
            var result = new Vector3[3];
            var taken = new bool[3];
            for (int slot = 0; slot < 3; slot++)
            {
                int best = -1;
                float bestDot = -1;
                for (int i = 0; i < 3; i++)
                {
                    if (taken[i]) continue;
                    float dot = Mathf.Abs(Vector3.Dot(square[i], NodeAxes[slot]));
                    if (dot > bestDot) { bestDot = dot; best = i; }
                }
                taken[best] = true;
                var axis = square[best];
                result[slot] = Vector3.Dot(axis, NodeAxes[slot]) < 0 ? -axis : axis;
            }
            if (Vector3.Dot(Vector3.Cross(result[0], result[1]), result[2]) < 0) result[2] = -result[2];
            return result;
        }
    }
}
