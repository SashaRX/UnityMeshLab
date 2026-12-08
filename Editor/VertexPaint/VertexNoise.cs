// VertexNoise.cs — the vertex paint library's 3D gradient noise, deterministic and thread-safe.
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>3D gradient noise (Perlin's improved noise) and its octaves, deterministic and thread-safe.</summary>
    internal static class VertexNoise
    {
        static readonly int[] perm = BuildPermutation();

        static int[] BuildPermutation()
        {
            var p = new int[256];
            for (int i = 0; i < 256; i++) p[i] = i;
            // A fixed shuffle: the same noise on every machine and every run.
            uint state = 0x2545F491u;
            for (int i = 255; i > 0; i--)
            {
                state ^= state << 13; state ^= state >> 17; state ^= state << 5;
                int j = (int)(state % (uint)(i + 1));
                (p[i], p[j]) = (p[j], p[i]);
            }
            var doubled = new int[512];
            for (int i = 0; i < 512; i++) doubled[i] = p[i & 255];
            return doubled;
        }

        /// <summary>Noise at p, about −1..1.</summary>
        public static float Noise(Vector3 p)
        {
            int xi = Mathf.FloorToInt(p.x), yi = Mathf.FloorToInt(p.y), zi = Mathf.FloorToInt(p.z);
            float x = p.x - xi, y = p.y - yi, z = p.z - zi;
            xi &= 255; yi &= 255; zi &= 255;
            float u = Fade(x), v = Fade(y), w = Fade(z);
            int a = perm[xi] + yi, aa = perm[a] + zi, ab = perm[a + 1] + zi;
            int b = perm[xi + 1] + yi, ba = perm[b] + zi, bb = perm[b + 1] + zi;
            return Lerp(w,
                Lerp(v, Lerp(u, Grad(perm[aa], x, y, z), Grad(perm[ba], x - 1, y, z)),
                        Lerp(u, Grad(perm[ab], x, y - 1, z), Grad(perm[bb], x - 1, y - 1, z))),
                Lerp(v, Lerp(u, Grad(perm[aa + 1], x, y, z - 1), Grad(perm[ba + 1], x - 1, y, z - 1)),
                        Lerp(u, Grad(perm[ab + 1], x, y - 1, z - 1), Grad(perm[bb + 1], x - 1, y - 1, z - 1))));
        }

        /// <summary>Octaves of noise, each twice the frequency and <paramref name="roughness"/> times the weight of the one before: 0..1.</summary>
        public static float Fbm(Vector3 p, int octaves, float roughness)
        {
            octaves = Mathf.Clamp(octaves, 1, 8);
            float sum = 0f, weight = 1f, total = 0f;
            for (int o = 0; o < octaves; o++)
            {
                sum += Noise(p) * weight;
                total += weight;
                weight *= Mathf.Clamp01(roughness);
                p *= 2f;
            }
            return Mathf.Clamp01(sum / Mathf.Max(total, 1e-6f) * 0.5f + 0.5f);
        }

        static float Fade(float t) => t * t * t * (t * (t * 6f - 15f) + 10f);
        static float Lerp(float t, float a, float b) => a + t * (b - a);

        static float Grad(int hash, float x, float y, float z)
        {
            int h = hash & 15;
            float u = h < 8 ? x : y;
            float v = h < 4 ? y : h == 12 || h == 14 ? x : z;
            return ((h & 1) == 0 ? u : -u) + ((h & 2) == 0 ? v : -v);
        }
    }
}
