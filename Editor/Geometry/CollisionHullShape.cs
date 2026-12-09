using System.Collections.Generic;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>
    /// What collider a collision hull's points make: whether they enclose a volume (a
    /// convex collider cannot be cooked from points on one plane), whether they are
    /// the eight corners of a box along the axes of the space they are given in (a
    /// BoxCollider says the same with a centre and a size), and whether the hull is a mesh
    /// around a sphere or around a capsule along one of those axes (a SphereCollider and a
    /// CapsuleCollider say the same with a radius, as <see cref="CollisionConvex"/> gives them).
    /// </summary>
    internal static class CollisionHullShape
    {
        /// <summary>How far a point may lie from where it is expected, as a share of the points' diagonal.</summary>
        const float RelativeTolerance = 1e-4f;

        /// <summary>The shortest side a box may have, in tolerances: its opposite corners must stay apart.</summary>
        const float ThinnestSide = 4f;

        /// <summary>
        /// A round shape's mesh: how near its corners' distance from the middle its faces must come.
        /// A ring of twelve sides stands at .93, an icosahedron at .79, a cube at .58.
        /// </summary>
        const float RoundShare = .9f;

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

        /// <summary>
        /// The sphere the hull stands around: every point at one distance from a middle, and
        /// the faces between them near that distance too (corners few and far apart are a
        /// box's or a crystal's, not a ball's). The radius is the nearest face's: the sphere
        /// inside the mesh, which is the shape the mesh was made for.
        /// </summary>
        internal static bool TrySphere(IReadOnlyList<Vector3> points, IReadOnlyList<int> triangles, out Vector3 center, out float radius)
        {
            center = Vector3.zero;
            radius = 0;
            if (points == null || triangles == null || points.Count < 4) return false;
            float tolerance = Tolerance(points);
            var ball = CollisionConvex.Enclosing(points);
            var middle = new Vector3((float)ball.x, (float)ball.y, (float)ball.z);
            float outer = (float)System.Math.Sqrt(ball.r2);
            if (!(outer > tolerance * ThinnestSide)) return false;
            for (int i = 0; i < points.Count; i++)
                if (Mathf.Abs((points[i] - middle).magnitude - outer) > tolerance) return false;
            if (!TryInner(points, triangles, middle, middle, out float inner) || inner < outer * RoundShare) return false;
            center = middle;
            radius = inner;
            return true;
        }

        /// <summary>
        /// The capsule the hull stands around, along one of the axes (0 x, 1 y, 2 z, as a
        /// CapsuleCollider's direction): the longest side of the bounds is its length, the two
        /// others are equal and its width, every point at half the width from the line between
        /// its ends' middles, and the faces near that distance too. A capsule turned against the
        /// axes is none, nor is a cylinder with flat ends. The height is from tip to tip of the
        /// capsule inside the mesh.
        /// </summary>
        internal static bool TryAxisCapsule(IReadOnlyList<Vector3> points, IReadOnlyList<int> triangles,
            out Vector3 center, out float radius, out float height, out int direction)
        {
            center = Vector3.zero;
            radius = height = 0;
            direction = 0;
            if (points == null || triangles == null || points.Count < 4 || !TryBounds(points, out var min, out var max)) return false;
            float tolerance = Tolerance(points);
            var extent = max - min;
            int axis = extent.x >= extent.y && extent.x >= extent.z ? 0 : extent.y >= extent.z ? 1 : 2;
            int first = (axis + 1) % 3, second = (axis + 2) % 3;
            if (Mathf.Abs(extent[first] - extent[second]) > tolerance * 2) return false;
            float outer = (extent[first] + extent[second]) * .25f;
            // From the middle to the middle of an end.
            float half = extent[axis] * .5f - outer;
            if (outer <= tolerance * ThinnestSide || half <= tolerance) return false;
            var middle = (min + max) * .5f;
            var along = Vector3.zero;
            along[axis] = 1;
            for (int i = 0; i < points.Count; i++)
            {
                var offset = points[i] - middle;
                float at = Mathf.Clamp(Vector3.Dot(offset, along), -half, half);
                if (Mathf.Abs((offset - along * at).magnitude - outer) > tolerance) return false;
            }
            if (!TryInner(points, triangles, middle - along * half, middle + along * half, out float inner) || inner < outer * RoundShare) return false;
            center = middle;
            radius = inner;
            height = (half + inner) * 2;
            direction = axis;
            return true;
        }

        // How near the faces come to the line from one point to the other (one point: a sphere's middle): the
        // radius of the round shape inside the mesh. None where a face cuts the line or no face has area.
        static bool TryInner(IReadOnlyList<Vector3> points, IReadOnlyList<int> triangles, Vector3 from, Vector3 to, out float inner)
        {
            inner = float.MaxValue;
            for (int i = 0; i + 2 < triangles.Count; i += 3)
            {
                int ia = triangles[i], ib = triangles[i + 1], ic = triangles[i + 2];
                if (ia < 0 || ib < 0 || ic < 0 || ia >= points.Count || ib >= points.Count || ic >= points.Count) return false;
                Vector3 a = points[ia];
                var normal = Vector3.Cross(points[ib] - a, points[ic] - a);
                float length = normal.magnitude;
                if (!(length > 0)) continue;
                float one = Vector3.Dot(a - from, normal) / length, other = Vector3.Dot(a - to, normal) / length;
                // Both ends on one side of the face, whichever way it is wound.
                if (!(one * other > 0)) return false;
                inner = Mathf.Min(inner, Mathf.Min(Mathf.Abs(one), Mathf.Abs(other)));
            }
            return inner < float.MaxValue;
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
