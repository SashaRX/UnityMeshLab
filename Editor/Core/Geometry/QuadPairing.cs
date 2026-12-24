// QuadPairing.cs — two triangles that meet in one flat face, put back into a quad.

using System;
using System.Collections.Generic;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>
    /// The quads in a list of triangles: pairs that share an edge by its vertices (so no UV, normal
    /// or colour seam runs along it), nearly in one plane, and make a convex quad with no corner close to
    /// straight or to nothing. The best-shaped pairs are taken first, and a triangle goes into one quad only.
    /// The triangles of a quad are those given: its corners start at the shared edge, which Unity's own split of
    /// a quad (0 1 2, 0 2 3) cuts along again. Pure data; the same input gives the same quads.
    /// </summary>
    internal static class QuadPairing
    {
        /// <summary>Degrees between the halves of a quad at most: past it the other diagonal would show another surface.</summary>
        internal const float DefaultAngle = 10f;
        // A corner of a quad: neither a needle nor nearly straight, which is a triangle with a point on its side.
        const float SmallestCorner = 20f, WidestCorner = 160f;

        /// <summary>
        /// <paramref name="triangles"/> as quads (four indices each) and the triangles left over, each in the order
        /// their first triangle had.
        /// </summary>
        internal static void Pair(Vector3[] positions, int[] triangles, out int[] quads, out int[] left, float angle = DefaultAngle)
        {
            int count = triangles.Length / 3;
            var normals = MeshGeometry.FaceNormals(positions, triangles);
            float cosine = Mathf.Cos(Mathf.Clamp(angle, 0, 180) * Mathf.Deg2Rad);
            var edges = new Dictionary<long, int>(triangles.Length, PackedKeyComparer.Instance);
            var pairs = new List<(float badness, int first, int second, int edge)>();
            for (int f = 0; f < count; f++)
                for (int k = 0; k < 3; k++)
                {
                    int a = triangles[f * 3 + k], b = triangles[f * 3 + (k + 1) % 3];
                    // The neighbour runs along the edge the other way; a third face on it finds no partner left.
                    if (edges.TryGetValue(Key(b, a), out int other) && other / 3 != f)
                    {
                        edges.Remove(Key(b, a));
                        int g = other / 3;
                        if (Vector3.Dot(normals[g], normals[f]) >= cosine && normals[f] != Vector3.zero
                            && Badness(positions, triangles, other, f * 3 + k, out float badness)) pairs.Add((badness, g, f, other % 3));
                    }
                    else edges[Key(a, b)] = f * 3 + k;
                }
            pairs.Sort((x, y) =>
            {
                int byBadness = x.badness.CompareTo(y.badness);
                if (byBadness != 0) return byBadness;
                return x.first != y.first ? x.first.CompareTo(y.first) : x.second.CompareTo(y.second);
            });
            var partner = new int[count];
            var edgeOf = new int[count];
            for (int f = 0; f < count; f++) partner[f] = -1;
            foreach (var (_, first, second, edge) in pairs)
            {
                if (partner[first] >= 0 || partner[second] >= 0) continue;
                partner[first] = second; partner[second] = first;
                edgeOf[first] = edge;
            }
            var paired = new List<int>();
            var alone = new List<int>();
            for (int f = 0; f < count; f++)
            {
                if (partner[f] < 0)
                {
                    for (int k = 0; k < 3; k++) alone.Add(triangles[f * 3 + k]);
                    continue;
                }
                int g = partner[f];
                if (g < f) continue;
                // f runs a → b along the shared edge, then to c; the corner of the other half lies across it.
                int a = triangles[f * 3 + edgeOf[f]], b = triangles[f * 3 + (edgeOf[f] + 1) % 3], c = triangles[f * 3 + (edgeOf[f] + 2) % 3];
                paired.Add(a); paired.Add(Across(triangles, g, a, b)); paired.Add(b); paired.Add(c);
            }
            quads = paired.ToArray();
            left = alone.ToArray();
        }

        static long Key(int from, int to) => ((long)from << 32) | (uint)to;

        static int Across(int[] triangles, int face, int a, int b)
        {
            for (int k = 0; k < 3; k++)
                if (triangles[face * 3 + k] != a && triangles[face * 3 + k] != b) return triangles[face * 3 + k];
            return a;
        }

        // How far the quad of two triangles is from a rectangle: its worst corner's distance from 90 degrees. False when
        // it is no quad to keep. The corners are the two triangles' at the edge that starts at each index.
        static bool Badness(Vector3[] positions, int[] triangles, int first, int second, out float badness)
        {
            badness = 0;
            int f = first / 3, i = first % 3, g = second / 3, j = second % 3;
            Vector3 a = positions[triangles[f * 3 + i]], b = positions[triangles[f * 3 + (i + 1) % 3]], c = positions[triangles[f * 3 + (i + 2) % 3]];
            Vector3 d = positions[triangles[g * 3 + (j + 2) % 3]];
            float atA = Vector3.Angle(c - a, b - a) + Vector3.Angle(b - a, d - a);
            float atB = Vector3.Angle(c - b, a - b) + Vector3.Angle(a - b, d - b);
            float atC = Vector3.Angle(a - c, b - c), atD = Vector3.Angle(a - d, b - d);
            foreach (float corner in new[] { atA, atB, atC, atD })
            {
                if (corner < SmallestCorner || corner > WidestCorner) return false;
                badness = Math.Max(badness, Math.Abs(corner - 90));
            }
            return true;
        }
    }
}
