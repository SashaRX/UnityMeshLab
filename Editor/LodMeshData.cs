using System;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    // The triangles of a submesh (quads split) and how many a mesh has, for the readers that take them.
    internal static class LodMeshData
    {
        internal static int[] Triangles(Mesh mesh, int submesh)
        {
            var topology = mesh.GetTopology(submesh);
            var indices = mesh.GetIndices(submesh);
            if (topology == MeshTopology.Triangles) return indices;
            if (topology != MeshTopology.Quads) throw new InvalidOperationException("LOD generation requires triangle or quad faces.");
            return MeshFaces.Triangles(indices, topology);
        }

        /// <summary>The faces a level is made from: triangles, a quad as two, lines and points as none; 0 for no mesh.</summary>
        internal static int TriangleCount(Mesh mesh) => MeshHygieneUtility.GetTriangleCount(mesh);
    }
}
