using System.Collections.Generic;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>
    /// What collider a collision hull's points make: whether they enclose a volume (a
    /// convex collider cannot be cooked from points on one plane), and whether they are
    /// the eight corners of a box along the axes of the space they are given in (a
    /// BoxCollider says the same with a centre and a size).
    /// </summary>
    internal static class CollisionHullShape
    {
        /// <summary>How far a point may lie from where it is expected, as a share of the points' diagonal.</summary>
        const float RelativeTolerance = 1e-4f;

        /// <summary>The shortest side a box may have, in tolerances: its opposite corners must stay apart.</summary>
        const float ThinnestSide = 4f;

        /// <summary>The distance below which two of <paramref name="points"/> count as one.</summary>
        internal static float Tolerance(IReadOnlyList<Vector3> points)
        {
            if (!TryBounds(points, out var min, out var max)) return 0;
            return Mathf.Max((max - min).magnitude * RelativeTolerance, 1e-7f);
        }

        /// <summary>
        /// Whether the points span a volume: four of them lie off one plane by more than
        /// the tolerance. A sheet, a line or a single point does not.
        /// </summary>
        internal static bool HasVolume(IReadOnlyList<Vector3> points)
        {
            if (points == null || points.Count < 4) return false;
            float tolerance = Tolerance(points);
            var origin = points[0];
            var along = Farthest(points, p => (p - origin).sqrMagnitude, out float length);
            if (Mathf.Sqrt(length) <= tolerance) return false;
            var axis = (along - origin).normalized;
            var aside = Farthest(points, p => Vector3.Cross(p - origin, axis).sqrMagnitude, out float width);
            if (Mathf.Sqrt(width) <= tolerance) return false;
            var normal = Vector3.Cross(axis, aside - origin).normalized;
            Farthest(points, p => Mathf.Abs(Vector3.Dot(p - origin, normal)), out float height);
            return height > tolerance;
        }

        /// <summary>
        /// The box the points are the corners of: every point at a corner of their bounds,
        /// every corner taken, no side thinner than the points can tell apart. A box turned
        /// against the axes is none: its points lie off the corners of its bounds.
        /// </summary>
        internal static bool TryAxisBox(IReadOnlyList<Vector3> points, out Vector3 center, out Vector3 size)
        {
            center = Vector3.zero;
            size = Vector3.zero;
            if (points == null || points.Count < 8 || !TryBounds(points, out var min, out var max)) return false;
            float tolerance = Tolerance(points);
            var extent = max - min;
            if (Mathf.Min(extent.x, Mathf.Min(extent.y, extent.z)) <= tolerance * ThinnestSide) return false;
            var middle = (min + max) * .5f;
            int taken = 0;
            for (int i = 0; i < points.Count; i++)
            {
                int corner = CornerAt(points[i], min, max, tolerance);
                if (corner < 0) return false;
                taken |= 1 << corner;
            }
            if (taken != 0xFF) return false;
            center = middle;
            size = extent;
            return true;
        }

        // Which of the bounds' eight corners the point lies at (bit 0 for x, 1 for y, 2 for z), or -1 for none.
        static int CornerAt(Vector3 point, Vector3 min, Vector3 max, float tolerance)
        {
            int corner = 0;
            for (int axis = 0; axis < 3; axis++)
            {
                bool high = point[axis] > (min[axis] + max[axis]) * .5f;
                if (Mathf.Abs(point[axis] - (high ? max[axis] : min[axis])) > tolerance) return -1;
                if (high) corner |= 1 << axis;
            }
            return corner;
        }

        static bool TryBounds(IReadOnlyList<Vector3> points, out Vector3 min, out Vector3 max)
        {
            min = Vector3.zero;
            max = Vector3.zero;
            if (points == null || points.Count == 0) return false;
            min = points[0];
            max = points[0];
            for (int i = 1; i < points.Count; i++)
            {
                min = Vector3.Min(min, points[i]);
                max = Vector3.Max(max, points[i]);
            }
            return true;
        }

        static Vector3 Farthest(IReadOnlyList<Vector3> points, System.Func<Vector3, float> measure, out float best)
        {
            best = -1;
            var found = points[0];
            for (int i = 0; i < points.Count; i++)
            {
                float value = measure(points[i]);
                if (value <= best) continue;
                best = value;
                found = points[i];
            }
            return found;
        }
    }
}
