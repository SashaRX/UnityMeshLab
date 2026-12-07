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
            // How the texture is addressed past [0, 1] along each axis: Repeat, Clamp, Mirror or MirrorOnce.
            public int wrapU, wrapV;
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
            int x = Index(u, mask.width, mask.wrapU);
            int y = Index(v, mask.height, mask.wrapV);
            return mask.start + y * mask.width + x;
        }

        internal const int Repeat = 0, Clamp = 1, Mirror = 2, MirrorOnce = 3;

        /// <summary>The wrap of a texture axis as a mask keeps it.</summary>
        internal static int Wrap(TextureWrapMode mode)
        {
            switch (mode)
            {
                case TextureWrapMode.Clamp: return Clamp;
                case TextureWrapMode.Mirror: return Mirror;
                case TextureWrapMode.MirrorOnce: return MirrorOnce;
                default: return Repeat;
            }
        }

        // A coordinate addressed as the GPU addresses it: Repeat keeps the fraction, Clamp holds [0, 1], Mirror folds every
        // other tile back, MirrorOnce folds [-1, 0] onto [0, 1] and clamps past it.
        static double Address(double coordinate, int wrap)
        {
            if (wrap == Clamp) return Math.Min(Math.Max(coordinate, 0.0), 1.0);
            if (wrap == MirrorOnce) return Math.Min(Math.Abs(coordinate), 1.0);
            if (wrap != Mirror) return coordinate - Math.Floor(coordinate);
            double t = coordinate - 2.0 * Math.Floor(coordinate * 0.5);
            return t > 1.0 ? 2.0 - t : t;
        }

        static int Index(double coordinate, int size, int wrap)
        {
            double at = Address(coordinate, wrap);
            int i = (int)(at * size);
            if (i >= size) i = size - 1;
            if (i < 0) i = 0;
            return i;
        }
    }
}
