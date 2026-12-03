using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>
    /// Cuts a shell whose UV0 is collapsed (no UV area: its faces on one texel of a trim sheet)
    /// and whose faces do not face one way into pieces that each do, before the repack. The
    /// repack has no UV0 shape to start such a shell from: ARAP fails and the shell is projected
    /// onto one plane (<see cref="XatlasRepack.ProjectCollapsedShell"/>), where the faces across
    /// it (the walls of a hole: a tube) fall to lines. Each piece holds faces within
    /// <see cref="MaxAngle"/> of the normal of the face it grew from, so its projection keeps them.
    /// </summary>
    internal static class UvCollapsedShellCuts
    {
        /// <summary>The widest angle between a piece's faces and the normal of the face it grew from.</summary>
        internal const float MaxAngle = 45f;

        internal sealed class Plan
        {
            /// <summary>Per face: its piece; faces of the same shell and piece share an id.</summary>
            internal int[] regions;
            internal int cuts, shells;
        }

        /// <summary>The pieces of the mesh's collapsed shells that face more than one way; every other shell is one piece.</summary>
        internal static Plan Find(Vector2[] uv, int[] triangles, Vector3[] positions)
        {
            int faceCount = triangles.Length / 3;
            var plan = new Plan { regions = new int[faceCount] };
            var shells = UvShellExtractor.Extract(uv, triangles);
            var uvFlat = new float[uv.Length * 2];
            for (int v = 0; v < uv.Length; ++v) { uvFlat[v * 2] = uv[v].x; uvFlat[v * 2 + 1] = uv[v].y; }
            var normals = MeshGeometry.FaceNormals(positions, triangles);
            float cosMax = Mathf.Cos(MaxAngle * Mathf.Deg2Rad);
            int next = 0;
            foreach (var shell in shells)
            {
                int first = next;
                if (shell.faceIndices.Count > 1 && XatlasRepack.IsCollapsed(shell, triangles, positions, uvFlat))
                    next = Grow(shell, triangles, positions, normals, cosMax, plan.regions, next);
                else
                {
                    foreach (int f in shell.faceIndices) plan.regions[f] = next;
                    ++next;
                }
                if (next - first > 1) { plan.cuts += next - first - 1; ++plan.shells; }
            }
            return plan;
        }

        // Grows pieces across shared edges from the largest unassigned face, each keeping the
        // faces within the angle of that face's normal; returns the next free piece id.
        static int Grow(UvShell shell, int[] triangles, Vector3[] positions, Vector3[] normals, float cosMax, int[] regions, int next)
        {
            var byEdge = FacesByEdge(shell.faceIndices, triangles);
            var assigned = new HashSet<int>();
            foreach (int seed in shell.faceIndices.OrderByDescending(f => FaceArea(f, triangles, positions)).ThenBy(f => f))
            {
                if (!assigned.Add(seed)) continue;
                GrowPiece(seed, next++, triangles, normals, cosMax, byEdge, assigned, regions);
            }
            return next;
        }

        // The piece of one seed: every face reached across shared edges that faces within the angle of the seed.
        static void GrowPiece(int seed, int piece, int[] triangles, Vector3[] normals, float cosMax,
            Dictionary<(int, int), List<int>> byEdge, HashSet<int> assigned, int[] regions)
        {
            regions[seed] = piece;
            var seedNormal = normals[seed];
            var open = new Queue<int>();
            open.Enqueue(seed);
            while (open.Count > 0)
            {
                int f = open.Dequeue();
                for (int e = 0; e < 3; ++e)
                    foreach (int g in byEdge[EdgeKey(triangles, f, e)])
                        if (!assigned.Contains(g) && Faces(normals[g], seedNormal, cosMax))
                        {
                            assigned.Add(g);
                            regions[g] = piece;
                            open.Enqueue(g);
                        }
            }
        }

        // A face without a normal (no area) goes with its neighbour.
        static bool Faces(Vector3 normal, Vector3 seedNormal, float cosMax)
            => normal == Vector3.zero || seedNormal == Vector3.zero || Vector3.Dot(normal, seedNormal) >= cosMax;

        static Dictionary<(int, int), List<int>> FacesByEdge(List<int> faces, int[] triangles)
        {
            var byEdge = new Dictionary<(int, int), List<int>>();
            foreach (int f in faces)
                for (int e = 0; e < 3; ++e)
                {
                    var key = EdgeKey(triangles, f, e);
                    if (!byEdge.TryGetValue(key, out var list))
                    {
                        list = new List<int>(2);
                        byEdge.Add(key, list);
                    }
                    list.Add(f);
                }
            return byEdge;
        }

        static (int, int) EdgeKey(int[] triangles, int face, int edge)
        {
            int a = triangles[face * 3 + edge], b = triangles[face * 3 + (edge + 1) % 3];
            return a < b ? (a, b) : (b, a);
        }

        static double FaceArea(int face, int[] triangles, Vector3[] positions)
            => Vector3.Cross(positions[triangles[face * 3 + 1]] - positions[triangles[face * 3]],
                positions[triangles[face * 3 + 2]] - positions[triangles[face * 3]]).magnitude;

        /// <summary>
        /// A copy of <paramref name="source"/> with each cut piece on vertices of its own, for the
        /// repack (vertices split along the cuts, every channel kept); null when nothing is cut.
        /// </summary>
        internal static Mesh CopyForRepack(Mesh source)
        {
            var uv = source.uv;
            if (uv == null || uv.Length != source.vertexCount) return null;
            var triangles = source.triangles;
            var plan = Find(uv, triangles, source.vertices);
            if (plan.cuts == 0) return null;
            var tags = new Vector2[triangles.Length];
            for (int i = 0; i < tags.Length; ++i) tags[i] = new Vector2(plan.regions[i / 3], 0);
            var copy = ReverseUvMesh.Copy(source, triangles, tags);
            copy.name = source.name;
            UvtLog.Info(UvtLog.Category.Repack,
                $"[CollapsedCuts] '{source.name}': {plan.shells} collapsed shell(s) facing more than one way cut into {plan.shells + plan.cuts} piece(s), each within {MaxAngle:0}° of one normal.");
            return copy;
        }
    }
}
