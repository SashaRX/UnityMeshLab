using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace SashaRX.MeshLab
{
    /// <summary>Split only UV2 conflicts; copy every original vertex stream byte.
    /// Triangle order, material submeshes and all non-UV2 corner attributes survive.</summary>
    internal static class ReverseUvMesh
    {
        /// <summary>
        /// A Quads submesh (a model imported with Keep Quads) keeps its quads where both triangles of
        /// every quad keep its corners, and becomes triangles where they do not (<see cref="SubmeshTopology"/>).
        /// </summary>
        /// <param name="triangles">Every submesh's <see cref="Mesh.GetTriangles(int)"/>, concatenated, with vertices remapped.</param>
        /// <param name="topology">The submeshes to write back to, of the mesh <paramref name="source"/> was split from,
        /// when a split already made triangles of its quads: joined corners give the quads back. Null: those of <paramref name="source"/>.</param>
        internal static Mesh Copy(Mesh source, int[] triangles, Vector2[] cornerUv, SubmeshTopology topology = null)
        {
            topology ??= SubmeshTopology.Capture(source)
                ?? throw new InvalidOperationException($"'{source.name}' has a submesh of lines or points, which has no faces to unwrap.");
            var remap = new Dictionary<(int, Vector2), int>();
            var vertices = new List<int>(); var uv = new List<Vector2>();
            var indices = new int[triangles.Length];
            for (int i = 0; i < indices.Length; ++i)
            {
                var key = (triangles[i], cornerUv[i]);
                if (!remap.TryGetValue(key, out int vertex))
                {
                    vertex = vertices.Count; remap.Add(key, vertex);
                    vertices.Add(triangles[i]); uv.Add(cornerUv[i]);
                }
                indices[i] = vertex;
            }
            var output = new Mesh { name = source.name + "_reverse", hideFlags = HideFlags.HideAndDontSave,
                indexFormat = vertices.Count > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16 };
            try
            {
                MeshVertexCopy.Copy(source, output, vertices);
                topology.Apply(output, indices);
                output.SetUVs(1, uv);
                output.bounds = source.bounds;
                MeshUvState.SetDraft(output, MeshUvState.IsDraft(source));
                return output;
            }
            catch { UnityEngine.Object.DestroyImmediate(output); throw; }
        }
    }
}
