using System;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>
    /// The faces of a mesh's submeshes: triangles, and the quads a model imported with Keep Quads has.
    /// Unity keeps such a model's quads and its triangles in submeshes of their own, a quad as four
    /// indices, so a submesh is a surface by <see cref="Is"/> and its triangles are counted and read
    /// here, never by a test for <see cref="MeshTopology.Triangles"/> or by the index count over three.
    /// </summary>
    internal static class MeshFaces
    {
        /// <summary>Triangles or quads: a surface. Lines and points have none.</summary>
        internal static bool Is(MeshTopology topology) => topology == MeshTopology.Triangles || topology == MeshTopology.Quads;

        /// <summary>
        /// A submesh's triangles, a quad a b c d as a b c and a c d, the split Unity draws it by; empty
        /// for lines and points.
        /// </summary>
        internal static int[] Triangles(Mesh mesh, int submesh)
            => Is(mesh.GetTopology(submesh)) ? mesh.GetTriangles(submesh) : Array.Empty<int>();

        /// <summary>The same from the native indices of a submesh, for a mesh whose triangles Unity does not hand out.</summary>
        internal static int[] Triangles(int[] indices, MeshTopology topology)
        {
            if (topology == MeshTopology.Triangles) return indices;
            if (topology != MeshTopology.Quads) return Array.Empty<int>();
            var triangles = new int[checked(indices.Length / 4 * 6)];
            for (int q = 0, t = 0; q + 3 < indices.Length; q += 4, t += 6)
            {
                triangles[t] = indices[q]; triangles[t + 1] = indices[q + 1]; triangles[t + 2] = indices[q + 2];
                triangles[t + 3] = indices[q]; triangles[t + 4] = indices[q + 2]; triangles[t + 5] = indices[q + 3];
            }
            return triangles;
        }

        /// <summary>A mesh's triangles, a quad as two, from the index counts alone: safe on a mesh that is not readable.</summary>
        internal static long TriangleCount(Mesh mesh)
        {
            long triangles = 0;
            for (int submesh = 0; submesh < mesh.subMeshCount; ++submesh) triangles += TriangleCount(mesh, submesh);
            return triangles;
        }

        /// <summary>A submesh's triangles, a quad as two; none for lines and points.</summary>
        internal static long TriangleCount(Mesh mesh, int submesh)
        {
            var topology = mesh.GetTopology(submesh);
            if (!Is(topology)) return 0;
            long indices = mesh.GetIndexCount(submesh);
            return topology == MeshTopology.Quads ? indices / 4 * 2 : indices / 3;
        }
    }
}
