// MeshVertexStreams.cs — The vertices of a mesh as its buffers hold them, for an edit that takes some away.

using System;
using System.Collections.Generic;
using System.Linq;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;

namespace SashaRX.UnityMeshLab
{
    /// <summary>
    /// A mesh's vertices read once as bytes, and written back for the ones that stay. Every attribute keeps its format,
    /// its size and its stream: read and set again through <see cref="Mesh.GetUVs(int, List{Vector4})"/> and
    /// <see cref="Mesh.colors"/>, a UV of two numbers comes back as four and a colour of four bytes as four floats.
    /// Bone weights and bind poses go with them; blend shapes do not.
    /// </summary>
    internal sealed class MeshVertexStreams
    {
        readonly VertexAttributeDescriptor[] layout;
        readonly int[] strides;
        readonly byte[][] streams;
        readonly byte[] bonesPerVertex;
        readonly BoneWeight1[] boneWeights;
        readonly Matrix4x4[] bindposes;

        /// <param name="mesh">A readable mesh.</param>
        internal MeshVertexStreams(Mesh mesh)
        {
            layout = mesh.GetVertexAttributes();
            strides = Enumerable.Range(0, mesh.vertexBufferCount).Select(mesh.GetVertexBufferStride).ToArray();
            using (var data = Mesh.AcquireReadOnlyMeshData(mesh))
                streams = strides.Select((_, stream) => data[0].GetVertexData<byte>(stream).ToArray()).ToArray();
            bonesPerVertex = mesh.GetBonesPerVertex().ToArray();
            boneWeights = mesh.GetAllBoneWeights().ToArray();
            bindposes = mesh.bindposes;
        }

        /// <summary>
        /// Empties <paramref name="mesh"/>, which may be the one that was read, and gives it these vertices, in this order.
        /// The caller sets the submeshes: the index format is one that holds them.
        /// </summary>
        internal void Write(Mesh mesh, IReadOnlyList<int> vertices)
        {
            mesh.Clear();
            mesh.indexFormat = vertices.Count > ushort.MaxValue ? IndexFormat.UInt32 : IndexFormat.UInt16;
            if (vertices.Count > 0)
            {
                mesh.SetVertexBufferParams(vertices.Count, layout);
                for (int stream = 0; stream < streams.Length; stream++)
                {
                    int stride = strides[stream];
                    var kept = new byte[checked(vertices.Count * stride)];
                    for (int i = 0; i < vertices.Count; i++)
                        Buffer.BlockCopy(streams[stream], vertices[i] * stride, kept, i * stride, stride);
                    mesh.SetVertexBufferData(kept, 0, 0, kept.Length, stream);
                }
                WriteBoneWeights(mesh, vertices);
            }
            if (bindposes.Length > 0) mesh.bindposes = bindposes;
        }

        void WriteBoneWeights(Mesh mesh, IReadOnlyList<int> vertices)
        {
            if (bonesPerVertex.Length == 0 || boneWeights.Length == 0) return;
            var first = new int[bonesPerVertex.Length];
            for (int v = 1; v < first.Length; v++) first[v] = first[v - 1] + bonesPerVertex[v - 1];
            using var counts = new NativeArray<byte>(vertices.Select(v => bonesPerVertex[v]).ToArray(), Allocator.Temp);
            using var weights = new NativeArray<BoneWeight1>(
                vertices.SelectMany(v => new ArraySegment<BoneWeight1>(boneWeights, first[v], bonesPerVertex[v])).ToArray(), Allocator.Temp);
            mesh.SetBoneWeights(counts, weights);
        }
    }
}
