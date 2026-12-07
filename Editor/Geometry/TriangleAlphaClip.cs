// TriangleAlphaClip.cs — triangles with holes, as an alpha-tested (cutout) material draws them: a ray that crosses such a
// triangle where its mask is below the cutoff passes through. TriangleBvh's line-of-sight queries (Occluded) take it, and
// so does the Burst kernel of the Visibility tab, which calls Texel with the same numbers: both reach the same answer.

using System;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal sealed class TriangleAlphaClip
    {
        /// <summary>One mask: an alpha image, row by row from the bottom (Unity's texture order), and how a UV reads it.</summary>
        internal struct Mask
        {
            // The first texel in texels, the image's size.
            public int start, width, height;
            // A texel below this (0–255 scale, 256: every texel) is a hole: clip(alpha - cutoff) discards alpha < cutoff.
            public int threshold;
            // uv * (x, y) + (z, w): the material's tiling and offset.
            public Vector4 scaleOffset;
            // 1: the texture clamps along that axis, 0: it repeats.
            public int clampU, clampV;
        }

        /// <summary>Per triangle of the tree (its index in the tree's triangle list): its mask, -1 for a solid triangle.</summary>
        public int[] maskOf = Array.Empty<int>();
        /// <summary>Per vertex of the tree: the UV its mask is read at.</summary>
        public Vector2[] uvs = Array.Empty<Vector2>();
        public Mask[] masks = Array.Empty<Mask>();
        public byte[] texels = Array.Empty<byte>();

        /// <summary>Whether any triangle has holes.</summary>
        public bool Any
        {
            get
            {
                foreach (int m in maskOf) if (m >= 0) return true;
                return false;
            }
        }

        /// <summary>
        /// The threshold of a cutoff: texel / 255 &lt; cutoff exactly when texel &lt; threshold. Above 1 every texel is a hole,
        /// at or below 0 none.
        /// </summary>
        internal static int Threshold(float cutoff)
        {
            if (!(cutoff > 0f)) return 0;
            if (cutoff > 1f) return 256;
            return Mathf.Clamp((int)Math.Ceiling(cutoff * 255.0 - 1e-6), 0, 256);
        }

        /// <summary>Whether the triangle is open at the point with barycentric weights bary (of its corners a, b, c).</summary>
        public bool Hole(int triangle, int a, int b, int c, Vector3 bary)
        {
            int m = triangle < maskOf.Length ? maskOf[triangle] : -1;
            if (m < 0) return false;
            var mask = masks[m];
            return texels[Texel(in mask, uvs[a], uvs[b], uvs[c], bary)] < mask.threshold;
        }

        /// <summary>
        /// The index in texels of the texel a point of a triangle reads: its UV from the corners' by the weights, through the
        /// mask's tiling, wrapped or clamped, the nearest texel. In double and plain steps, so Mono and Burst agree.
        /// </summary>
        internal static int Texel(in Mask mask, Vector2 ua, Vector2 ub, Vector2 uc, Vector3 bary)
        {
            double u = (double)ua.x * bary.x + (double)ub.x * bary.y + (double)uc.x * bary.z;
            double v = (double)ua.y * bary.x + (double)ub.y * bary.y + (double)uc.y * bary.z;
            u = u * mask.scaleOffset.x + mask.scaleOffset.z;
            v = v * mask.scaleOffset.y + mask.scaleOffset.w;
            int x = Index(u, mask.width, mask.clampU != 0);
            int y = Index(v, mask.height, mask.clampV != 0);
            return mask.start + y * mask.width + x;
        }

        static int Index(double coordinate, int size, bool clamp)
        {
            double at = clamp ? Math.Min(Math.Max(coordinate, 0.0), 1.0) : coordinate - Math.Floor(coordinate);
            int i = (int)(at * size);
            if (i >= size) i = size - 1;
            if (i < 0) i = 0;
            return i;
        }
    }
}
