using System;
using System.Collections.Generic;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>
    /// A collision mesh's faces without the ones that add nothing: a degenerate triangle (two
    /// corners at one welded position) and a repeat of an earlier triangle in the same winding,
    /// which an export or a merge of LOD pieces leaves behind. A triangle and its reverse both stay:
    /// together they are a two-sided wall. meshoptimizer's filterIndexBuffer does it in the native
    /// plugin; a plugin without that entry point gets the same answer here. Arrays in, arrays out.
    /// </summary>
    internal static class CollisionFaceFilter
    {
        /// <summary>The faces of <paramref name="faces"/> (indices into welded <paramref name="positions"/>) that stay.</summary>
        internal static int[] Filter(Vector3[] positions, int[] faces)
        {
            int length = faces.Length - faces.Length % 3;
            if (length == 0) return Array.Empty<int>();
            try { return Native(positions, faces, length); }
            catch (Exception e) when (e is DllNotFoundException || e is EntryPointNotFoundException || e is BadImageFormatException)
            {
                return Managed(faces, length);
            }
        }

        static int[] Native(Vector3[] positions, int[] faces, int length)
        {
            var flat = new float[positions.Length * 3];
            for (int v = 0; v < positions.Length; v++)
            {
                flat[v * 3] = positions[v].x;
                flat[v * 3 + 1] = positions[v].y;
                flat[v * 3 + 2] = positions[v].z;
            }
            var indices = new uint[length];
            for (int i = 0; i < length; i++) indices[i] = (uint)faces[i];
            var output = new uint[length];
            int kept = MeshoptNative.meshoptFilterFaces(flat, indices, output);
            if (kept < 0) return Managed(faces, length);
            var result = new int[kept];
            for (int i = 0; i < kept; i++) result[i] = (int)output[i];
            return result;
        }

        /// <summary>The same rule without the plugin: welded positions, so a position is its index.</summary>
        internal static int[] Managed(int[] faces, int length)
        {
            var seen = new HashSet<(int, int, int)>();
            var kept = new List<int>(length);
            for (int t = 0; t + 2 < length; t += 3)
            {
                int a = faces[t], b = faces[t + 1], c = faces[t + 2];
                if (a == b || b == c || a == c) continue;
                if (!seen.Add(Rotated(a, b, c))) continue;
                kept.Add(a);
                kept.Add(b);
                kept.Add(c);
            }
            return kept.ToArray();
        }

        // The triangle turned to start at its smallest corner: its winding kept, so the reverse differs.
        static (int, int, int) Rotated(int a, int b, int c)
        {
            if (a < b && a < c) return (a, b, c);
            return b < c ? (b, c, a) : (c, a, b);
        }
    }
}
