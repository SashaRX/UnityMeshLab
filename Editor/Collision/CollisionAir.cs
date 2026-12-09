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
            for (int i = 0; i + 2 < triangles.Count; i += 3)
            {
                Vector3 a = vertices[triangles[i]], b = vertices[triangles[i + 1]], c = vertices[triangles[i + 2]];
                var normal = Vector3.Cross(b - a, c - a);
                float length = normal.magnitude;
                if (!(length > 0)) continue;
                normal /= length;
                float longest = Mathf.Max((b - a).magnitude, Mathf.Max((c - b).magnitude, (a - c).magnitude));
                int k = Mathf.Clamp(Mathf.CeilToInt(longest / step), 1, 48);
                float inv = 1f / k;
                for (int u = 0; u < k; u++)
                    for (int v = 0; u + v < k; v++)
                    {
                        worst = Mathf.Max(worst, At(a + (b - a) * ((u + 1f / 3) * inv) + (c - a) * ((v + 1f / 3) * inv), normal, limit, whole));
                        if (u + v < k - 1)
                            worst = Mathf.Max(worst, At(a + (b - a) * ((u + 2f / 3) * inv) + (c - a) * ((v + 2f / 3) * inv), normal, limit, whole));
                        if (worst > limit && !whole) return worst;
                    }
            }
            return worst;
        }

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
                float longest = Mathf.Max((b - a).magnitude, Mathf.Max((c - b).magnitude, (a - c).magnitude));
                int k = Mathf.Clamp(Mathf.CeilToInt(longest / step), 1, 48);
                float inv = 1f / k;
                double face = 0;
                int points = 0;
                for (int u = 0; u < k; u++)
                    for (int v = 0; u + v < k; v++)
                    {
                        face += At(a + (b - a) * ((u + 1f / 3) * inv) + (c - a) * ((v + 1f / 3) * inv), normal, reach, true);
                        points++;
                        if (u + v >= k - 1) continue;
                        face += At(a + (b - a) * ((u + 2f / 3) * inv) + (c - a) * ((v + 2f / 3) * inv), normal, reach, true);
                        points++;
                    }
                sum += face / points * (length * .5);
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
