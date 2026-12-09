// VertexBlend.cs — the vertex paint library's mixing: a blend of two values, two masks joined,
// a layer of colours laid over others through a coverage per vertex and a component write mask.
// Pure arrays in and out, safe on a worker.

using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static class VertexBlend
    {
        /// <summary>The blend of <paramref name="b"/> (over) onto <paramref name="a"/> (under), unclamped.</summary>
        public static float Mix(VertexColorBlend blend, float a, float b)
        {
            switch (blend)
            {
                case VertexColorBlend.Multiply: return a * b;
                case VertexColorBlend.Add: return a + b;
                case VertexColorBlend.Subtract: return a - b;
                case VertexColorBlend.Screen: return 1f - (1f - a) * (1f - b);
                case VertexColorBlend.Overlay: return a < 0.5f ? 2f * a * b : 1f - 2f * (1f - a) * (1f - b);
                case VertexColorBlend.Min: return Mathf.Min(a, b);
                case VertexColorBlend.Max: return Mathf.Max(a, b);
                case VertexColorBlend.Difference: return Mathf.Abs(a - b);
                default: return b;
            }
        }

        /// <summary>Two mask values joined.</summary>
        public static float Combine(VertexColorMaskCombine combine, float a, float b)
        {
            switch (combine)
            {
                case VertexColorMaskCombine.Max: return Mathf.Max(a, b);
                case VertexColorMaskCombine.Min: return Mathf.Min(a, b);
                case VertexColorMaskCombine.Subtract: return Mathf.Max(0f, a - b);
                default: return a * b;
            }
        }

        /// <summary>Joins <paramref name="b"/> into <paramref name="a"/>, vertex by vertex.</summary>
        public static void Combine(VertexColorMaskCombine combine, float[] a, float[] b)
        {
            for (int i = 0; i < a.Length && i < b.Length; i++) a[i] = Combine(combine, a[i], b[i]);
        }

        /// <summary>
        /// Lays <paramref name="over"/> on <paramref name="under"/> in place: each written component moves from the
        /// colour under towards the blend, clamped to 0..1, by the vertex's coverage (opacity times mask; a null
        /// mask covers all). <paramref name="write"/> holds R, G, B, A; a component it leaves out keeps its value.
        /// </summary>
        public static void Composite(Color[] under, Color[] over, VertexColorBlend blend, float opacity, float[] mask, bool[] write)
        {
            opacity = Mathf.Clamp01(opacity);
            for (int i = 0; i < under.Length; i++)
            {
                float coverage = opacity * (mask != null ? Mathf.Clamp01(mask[i]) : 1f);
                if (coverage <= 0f) continue;
                var a = under[i];
                var b = over[i];
                for (int c = 0; c < 4; c++)
                {
                    if (write != null && !write[c]) continue;
                    float x = a[c];
                    a[c] = x + (Mathf.Clamp01(Mix(blend, x, b[c])) - x) * coverage;
                }
                under[i] = a;
            }
        }

        /// <summary>Whether a submesh bit mask (bit 31 standing for 31 and up; -1 for all) reaches a submesh.</summary>
        public static bool ReachesSubmesh(int bits, int submesh)
            => bits == -1 || (bits & (1 << Mathf.Clamp(submesh, 0, 31))) != 0;
    }
}
