using System;
using System.Collections.Generic;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>
    /// How far a convex shape stands in the air around a model: over points spread on the shape's
    /// faces, the largest distance to the model's surface, a point inside the model's solid counted
    /// as none. A shape that follows the model answers about 0; one that bridges an opening or a gap
    /// between two parts answers half the opening's width at least. It is the one measure the
    /// collision shapes are split, joined and checked by. Plain data: safe on a worker.
    /// </summary>
    internal sealed class CollisionAir
    {
        readonly TriangleBvh surface;
        readonly Vector3[] normals;
        readonly bool[] solid;
        readonly float reach;

        /// <summary>Points on a shape at most, however large it is against the spacing asked for.</summary>
        internal const int MaxSamples = 800;
        /// <summary>Points for a first look (<c>quick</c>): a shape that passes it is measured in full before it is taken.</summary>
        internal const int QuickSamples = 120;

        /// <param name="solid">
        /// Per triangle: whether it is part of a closed surface. Only such a surface has an inside;
        /// a sheet or an open shell has two sides in the air. Null: every triangle is.
        /// </param>
        internal CollisionAir(Vector3[] positions, int[] indices, bool[] solid = null)
        {
            this.solid = solid;
            surface = new TriangleBvh(positions, indices);
            normals = new Vector3[indices.Length / 3];
            Vector3 min = positions.Length > 0 ? positions[0] : Vector3.zero, max = min;
            foreach (var p in positions) { min = Vector3.Min(min, p); max = Vector3.Max(max, p); }
            reach = (max - min).magnitude * 2 + 1e-6f;
            for (int t = 0; t < normals.Length; t++)
            {
                var a = positions[indices[t * 3]];
                normals[t] = Vector3.Cross(positions[indices[t * 3 + 1]] - a, positions[indices[t * 3 + 2]] - a);
            }
        }

        /// <summary>
        /// The air under the shape's faces (triangles facing outwards), sampled every
        /// <paramref name="spacing"/>. The walk stops at the first point over <paramref name="limit"/>
        /// and answers more than the limit: a shape over it is not measured to its end. With
        /// <paramref name="whole"/> every point is measured and the answer is the largest distance;
        /// <paramref name="quick"/> looks at a few points only.
        /// </summary>
        internal float Measure(IReadOnlyList<Vector3> vertices, IReadOnlyList<int> triangles, float spacing, float limit, bool whole = false, bool quick = false)
        {
            double area = 0;
            for (int i = 0; i + 2 < triangles.Count; i += 3)
                area += Vector3.Cross(vertices[triangles[i + 1]] - vertices[triangles[i]], vertices[triangles[i + 2]] - vertices[triangles[i]]).magnitude * .5;
            float step = Mathf.Max(spacing, (float)Math.Sqrt(area / (quick ? QuickSamples : MaxSamples)));
            if (!(step > 0)) return 0;
            float worst = 0;
            int hint = -1;
            for (int i = 0; i + 2 < triangles.Count; i += 3)
            {
                Vector3 a = vertices[triangles[i]], b = vertices[triangles[i + 1]], c = vertices[triangles[i + 2]];
                var normal = Vector3.Cross(b - a, c - a);
                float length = normal.magnitude;
                if (!(length > 0)) continue;
                normal /= length;
                Corner(ref a, ref b, ref c);
                int rows = Steps(b - a, step);
                float across = (c - a).magnitude;
                for (int u = 0; u < rows; u++)
                {
                    float s = (u + .5f) / rows;
                    int points = Steps((1 - s) * across, step);
                    for (int v = 0; v < points; v++)
                    {
                        float t = (1 - s) * (v + .5f) / points;
                        var point = a + (b - a) * s + (c - a) * t;
                        // A point with the surface nearer than the largest distance so far changes nothing: the tree
                        // answers that at the first such triangle, where the nearest one takes the whole search.
                        if (worst > 0 && surface.AnyWithin(point, worst * worst, ref hint)) continue;
                        worst = Mathf.Max(worst, At(point, normal, limit, whole));
                        if (worst > limit && !whole) return worst;
                    }
                }
            }
            return worst;
        }

        // The points on a face are laid in rows from the corner across its longest side: rows at the spacing along
        // the longer of the two sides from it (a to b), each row as many points at the spacing as its length holds,
        // at least one. A long thin face (the side of a hull over a whole fence) takes as many points as its area
        // holds, where one count along its longest side in both directions took that count squared; and no part of
        // it is left without a point: rows along the shorter side would leave a face whose third corner stands near
        // one end of its longest side with one row, over the half of it nearest that end. The order of the corners
        // says nothing here: the face's normal is taken before.
        static void Corner(ref Vector3 a, ref Vector3 b, ref Vector3 c)
        {
            float ab = (b - a).sqrMagnitude, bc = (c - b).sqrMagnitude, ca = (a - c).sqrMagnitude;
            if (ab >= bc && ab >= ca) (a, b, c) = (c, a, b);
            else if (ca >= ab && ca >= bc) (a, b, c) = (b, c, a);
            if ((b - a).sqrMagnitude < (c - a).sqrMagnitude) (b, c) = (c, b);
        }

        static int Steps(Vector3 side, float step) => Steps(side.magnitude, step);
        static int Steps(float length, float step) => Mathf.Clamp(Mathf.CeilToInt(length / (step * Dense)), 1, 64);
        // Rows and points along them a little closer than the spacing: as many points over a face as a grid of two to a cell gave.
        const float Dense = .7071f;

        /// <summary>
        /// The air under the shape's faces on average over their area, sampled every
        /// <paramref name="spacing"/>: what tells two shapes around the same model apart when the
        /// largest distance, at one corner of each, does not.
        /// </summary>
        internal float Mean(IReadOnlyList<Vector3> vertices, IReadOnlyList<int> triangles, float spacing)
        {
            double area = 0;
            for (int i = 0; i + 2 < triangles.Count; i += 3)
                area += Vector3.Cross(vertices[triangles[i + 1]] - vertices[triangles[i]], vertices[triangles[i + 2]] - vertices[triangles[i]]).magnitude * .5;
            float step = Mathf.Max(spacing, (float)Math.Sqrt(area / MaxSamples));
            if (!(step > 0) || !(area > 0)) return 0;
            double sum = 0;
            for (int i = 0; i + 2 < triangles.Count; i += 3)
            {
                Vector3 a = vertices[triangles[i]], b = vertices[triangles[i + 1]], c = vertices[triangles[i + 2]];
                var normal = Vector3.Cross(b - a, c - a);
                float length = normal.magnitude;
                if (!(length > 0)) continue;
                normal /= length;
                Corner(ref a, ref b, ref c);
                int rows = Steps(b - a, step);
                float across = (c - a).magnitude;
                // Each row stands for its strip of the face, whose share of the area falls towards b: a row's
                // average counts by that share, so a thin face with a point a row is still averaged over its area.
                double face = 0;
                for (int u = 0; u < rows; u++)
                {
                    float s = (u + .5f) / rows;
                    int count = Steps((1 - s) * across, step);
                    double row = 0;
                    for (int v = 0; v < count; v++)
                        row += At(a + (b - a) * s + (c - a) * ((1 - s) * (v + .5f) / count), normal, reach, true);
                    double near = 1 - (double)u / rows, far = 1 - (double)(u + 1) / rows;
                    face += row / count * (near * near - far * far);
                }
                sum += face * (length * .5);
            }
            return (float)(sum / area);
        }

        /// <summary>
        /// The air at one point of a face with this outward normal: its distance to the surface when
        /// within the limit, 0 inside the solid; beyond the limit the distance itself only when
        /// <paramref name="exact"/>, else just more than the limit.
        /// </summary>
        internal float At(Vector3 point, Vector3 outward, float limit, bool exact = false)
        {
            var near = surface.FindNearest(point, limit);
            if (near.triangleIndex >= 0) return Mathf.Sqrt(near.distSq);
            // Farther than the limit from any surface: inside the solid when the way in ends on the
            // back of a face.
            var hit = surface.Raycast(point, -outward, reach);
            if (hit.triangleIndex >= 0 && (solid == null || solid[hit.triangleIndex]) && Vector3.Dot(normals[hit.triangleIndex], outward) < 0) return 0;
            if (!exact) return float.MaxValue;
            near = surface.FindNearest(point);
            return near.triangleIndex >= 0 ? Mathf.Sqrt(near.distSq) : float.MaxValue;
        }
    }
}
