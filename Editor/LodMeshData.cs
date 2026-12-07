using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace SashaRX.UnityMeshLab
{
    // An immutable snapshot of a mesh's render vertices, and the triangles of a submesh
    // (quads split) for the readers that take them.
    internal sealed class LodMeshData
    {
        internal readonly Mesh source;
        internal readonly Vector3[] positions, normals;
        internal readonly Vector4[] tangents;
        internal readonly Color[] colors;
        internal readonly List<Vector4>[] uvs = new List<Vector4>[8];
        internal readonly int[] uvDimensions = new int[8];
        internal readonly float scale;

        internal LodMeshData(Mesh mesh)
        {
            source = mesh;
            positions = mesh.vertices;
            normals = mesh.normals;
            tangents = mesh.tangents;
            colors = mesh.colors;
            for (int ch = 0; ch < 8; ch++)
            {
                var attribute = (VertexAttribute)((int)VertexAttribute.TexCoord0 + ch);
                if (!mesh.HasVertexAttribute(attribute)) continue;
                uvDimensions[ch] = mesh.GetVertexAttributeDimension(attribute);
                uvs[ch] = new List<Vector4>();
                mesh.GetUVs(ch, uvs[ch]);
            }
            var bounds = new Bounds(positions[0], Vector3.zero);
            foreach (var p in positions) bounds.Encapsulate(p);
            scale = Mathf.Max(bounds.size.magnitude, 1e-8f);
        }

        internal bool SameAttributes(int a, int b) => SameAttributes(a, b, true);

        internal bool SameAttributes(int a, int b, bool includeColors)
        {
            if (normals.Length == positions.Length && !normals[a].Equals(normals[b])) return false;
            if (tangents.Length == positions.Length && !tangents[a].Equals(tangents[b])) return false;
            if (includeColors && colors.Length == positions.Length && !colors[a].Equals(colors[b])) return false;
            for (int ch = 0; ch < 8; ch++)
                if (uvs[ch] != null && !uvs[ch][a].Equals(uvs[ch][b])) return false;
            return true;
        }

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
