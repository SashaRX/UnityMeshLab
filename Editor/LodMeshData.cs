using System;
using System.Collections.Generic;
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
            var result = new List<int>();
            for (int i = 0; i < indices.Length; i += 4)
                result.AddRange(new[] { indices[i], indices[i + 1], indices[i + 2], indices[i], indices[i + 2], indices[i + 3] });
            return result.ToArray();
        }

        internal static int TriangleCount(Mesh mesh)
        {
            int count = 0;
            for (int s = 0; s < mesh.subMeshCount; s++)
                count += (int)mesh.GetIndexCount(s) * (mesh.GetTopology(s) == MeshTopology.Quads ? 2 : 1) /
                    (mesh.GetTopology(s) == MeshTopology.Quads ? 4 : 3);
            return count;
        }
    }
}
