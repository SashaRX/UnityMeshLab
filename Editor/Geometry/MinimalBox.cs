using System;
using System.Collections.Generic;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>
    /// The box of least volume around a part's points, found along its faces: each flat direction of
    /// the faces (and each node axis) is tried as one side of the box, the points seen along it are
    /// wrapped in their 2D hull, and the hull's rectangle of least area (one of its edges lies on a
    /// side, rotating calipers) closes the box. A turned crate, a leaning plank or a part rotated in
    /// its node comes out square with its own faces. Arrays in, a value out: safe on a worker.
    /// </summary>
    internal static class MinimalBox
    {
        /// <summary>The most flat directions tried as a side, largest area first.</summary>
        internal const int MaxDirections = 24;

        /// <summary>Two boxes whose volumes differ by less than this share are equal: the one nearer the node's axes wins.</summary>
        const double Tie = 1e-4;

        static readonly Vector3[] NodeAxes = { Vector3.right, Vector3.up, Vector3.forward };

        /// <summary>
        /// The box of least volume around <paramref name="positions"/>, its axes in the places of the node
        /// axes they are nearest, right-handed. Its origin is zero: the box spans min..max along its axes.
        /// </summary>
        internal static MeshGeometry.OrientedBounds Of(Vector3[] positions, int[] indices)
        {
            var points = positions ?? Array.Empty<Vector3>();
            var nodeBox = CollisionFrame.Bounds(points, (Vector3[])NodeAxes.Clone());
            if (points.Length < 4) return nodeBox;
            var candidates = new List<Vector3>(NodeAxes);
            var directions = CollisionFrame.Directions(points, indices ?? Array.Empty<int>());
            for (int i = 0; i < directions.Count && i < MaxDirections; i++) candidates.Add(directions[i].normal);

            var best = nodeBox;
            double bestVolume = Volume(nodeBox);
            foreach (var up in candidates)
            {
                var box = AlongSide(points, up);
                if (box.axes == null) continue;
                double volume = Volume(box);
                if (volume < bestVolume * (1 - Tie))
                {
                    best = box;
                    bestVolume = volume;
                }
            }
            if (ReferenceEquals(best.axes, nodeBox.axes)) return nodeBox;
            return CollisionFrame.Bounds(points, CollisionFrame.Ordered(best.axes));
        }

        /// <summary>True when the box is turned against the node's axes by more than <paramref name="degrees"/>.</summary>
        internal static bool IsTurned(MeshGeometry.OrientedBounds box, float degrees = .01f)
        {
            float cos = Mathf.Cos(degrees * Mathf.Deg2Rad);
            for (int i = 0; i < 3; i++)
                if (Vector3.Dot(box.axes[i], NodeAxes[i]) < cos) return true;
            return false;
        }

        /// <summary>The turn that takes the node's axes onto the box's.</summary>
        internal static Quaternion Rotation(MeshGeometry.OrientedBounds box) => Quaternion.LookRotation(box.axes[2], box.axes[1]);

        static double Volume(MeshGeometry.OrientedBounds box)
        {
            var size = box.Size;
            return (double)Mathf.Max(size.x, 0) * Mathf.Max(size.y, 0) * Mathf.Max(size.z, 0);
        }

        // The least box with one side across up: the points' hull in the plane, its least rectangle.
        static MeshGeometry.OrientedBounds AlongSide(Vector3[] points, Vector3 up)
        {
            up = up.normalized;
            var u = Vector3.Cross(up, Mathf.Abs(up.y) < .9f ? Vector3.up : Vector3.right).normalized;
            var v = Vector3.Cross(up, u);
            var flat = new List<Vector2>(points.Length);
            foreach (var p in points) flat.Add(new Vector2(Vector3.Dot(p, u), Vector3.Dot(p, v)));
            var hull = Hull(flat);
            if (hull.Count < 3) return default;
            double bestArea = double.MaxValue;
            Vector2 bestEdge = Vector2.right;
            int n = hull.Count;
            for (int i = 0; i < n; i++)
            {
                var edge = hull[(i + 1) % n] - hull[i];
                float length = edge.magnitude;
                if (length < 1e-12f) continue;
                edge /= length;
                double area = RectangleArea(hull, edge);
                if (area < bestArea)
                {
                    bestArea = area;
                    bestEdge = edge;
                }
            }
            var x = (u * bestEdge.x + v * bestEdge.y).normalized;
            var z = Vector3.Cross(x, up).normalized;
            return CollisionFrame.Bounds(points, new[] { x, up, z });
        }

        // The area of the hull's bounding rectangle with one side along edge (a unit vector).
        static double RectangleArea(List<Vector2> hull, Vector2 edge)
        {
            var normal = Vector2.Perpendicular(edge);
            float minA = float.MaxValue, maxA = float.MinValue, minB = float.MaxValue, maxB = float.MinValue;
            foreach (var h in hull)
            {
                float a = Vector2.Dot(h, edge), b = Vector2.Dot(h, normal);
                minA = Mathf.Min(minA, a);
                maxA = Mathf.Max(maxA, a);
                minB = Mathf.Min(minB, b);
                maxB = Mathf.Max(maxB, b);
            }
            return (double)(maxA - minA) * (maxB - minB);
        }

        // Andrew's monotone chain: the convex hull, counter-clockwise, without collinear points.
        static List<Vector2> Hull(List<Vector2> points)
        {
            points.Sort((a, b) =>
            {
                int byX = a.x.CompareTo(b.x);
                return byX != 0 ? byX : a.y.CompareTo(b.y);
            });
            var hull = new List<Vector2>(points.Count + 1);
            foreach (var p in points)
            {
                while (hull.Count >= 2 && Cross(hull[hull.Count - 2], hull[hull.Count - 1], p) <= 0) hull.RemoveAt(hull.Count - 1);
                hull.Add(p);
            }
            int lower = hull.Count + 1;
            for (int i = points.Count - 2; i >= 0; i--)
            {
                var p = points[i];
                while (hull.Count >= lower && Cross(hull[hull.Count - 2], hull[hull.Count - 1], p) <= 0) hull.RemoveAt(hull.Count - 1);
                hull.Add(p);
            }
            if (hull.Count > 1) hull.RemoveAt(hull.Count - 1);
            return hull;
        }

        static float Cross(Vector2 o, Vector2 a, Vector2 b) => (a.x - o.x) * (b.y - o.y) - (a.y - o.y) * (b.x - o.x);
    }
}
