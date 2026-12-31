using System;
using System.Collections.Generic;
using System.Threading;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;

namespace SashaRX.MeshLab
{
    /// <summary>
    /// A mesh's vertices written into another mesh by a list of source vertices, one of them as often as the list names it:
    /// for the tools that split a vertex and keep all it carries. The indices, the submeshes and the bounds are the
    /// caller's. Main thread.
    /// </summary>
    internal static class MeshVertexCopy
    {
        /// <summary>
        /// Gives <paramref name="target"/> (a new mesh) the vertices <paramref name="vertices"/> of the readable
        /// <paramref name="source"/>: every raw stream, so each attribute keeps its dimension and its storage format, the
        /// bind poses, the skin weights (any number a vertex) and the blend shapes.
        /// </summary>
        internal static void Copy(Mesh source, Mesh target, IReadOnlyList<int> vertices, CancellationToken token = default)
        {
            CopyStreams(source, target, vertices, token);
            target.bindposes = source.bindposes;
            CopySkinWeights(source, target, vertices);
            CopyBlendShapes(source, target, vertices, token);
        }

        static void CopyStreams(Mesh source, Mesh target, IReadOnlyList<int> vertices, CancellationToken token)
        {
            target.SetVertexBufferParams(vertices.Count, source.GetVertexAttributes());
            using var data = Mesh.AcquireReadOnlyMeshData(source);
            for (int stream = 0; stream < source.vertexBufferCount; stream++)
            {
                int stride = source.GetVertexBufferStride(stream);
                var from = data[0].GetVertexData<byte>(stream).ToArray();
                var bytes = new byte[checked(vertices.Count * stride)];
                for (int i = 0; i < vertices.Count; i++)
                {
                    if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
                    Buffer.BlockCopy(from, vertices[i] * stride, bytes, i * stride, stride);
                }
                target.SetVertexBufferData(bytes, 0, 0, bytes.Length, stream, MeshUpdateFlags.DontRecalculateBounds);
            }
        }

        static void CopySkinWeights(Mesh source, Mesh target, IReadOnlyList<int> vertices)
        {
            using var counts = source.GetBonesPerVertex();
            using var weights = source.GetAllBoneWeights();
            if (counts.Length == 0 || weights.Length == 0) return;
            var offsets = new int[counts.Length];
            for (int i = 1; i < offsets.Length; i++) offsets[i] = offsets[i - 1] + counts[i - 1];
            var copiedCounts = new byte[vertices.Count];
            var copiedWeights = new List<BoneWeight1>(vertices.Count);
            for (int i = 0; i < copiedCounts.Length; i++)
            {
                int vertex = vertices[i];
                copiedCounts[i] = counts[vertex];
                for (int bone = 0; bone < counts[vertex]; bone++) copiedWeights.Add(weights[offsets[vertex] + bone]);
            }
            using var newCounts = new NativeArray<byte>(copiedCounts, Allocator.Temp);
            using var newWeights = new NativeArray<BoneWeight1>(copiedWeights.ToArray(), Allocator.Temp);
            target.SetBoneWeights(newCounts, newWeights);
        }

        static void CopyBlendShapes(Mesh source, Mesh target, IReadOnlyList<int> vertices, CancellationToken token)
        {
            if (source.blendShapeCount == 0) return;
            // Unity copies what it is given: the arrays serve every frame.
            Vector3[] positions = new Vector3[source.vertexCount], normals = new Vector3[source.vertexCount], tangents = new Vector3[source.vertexCount];
            Vector3[] newPositions = new Vector3[vertices.Count], newNormals = new Vector3[vertices.Count], newTangents = new Vector3[vertices.Count];
            for (int shape = 0; shape < source.blendShapeCount; shape++)
                for (int frame = 0; frame < source.GetBlendShapeFrameCount(shape); frame++)
                {
                    token.ThrowIfCancellationRequested();
                    source.GetBlendShapeFrameVertices(shape, frame, positions, normals, tangents);
                    for (int i = 0; i < newPositions.Length; i++)
                    {
                        newPositions[i] = positions[vertices[i]];
                        newNormals[i] = normals[vertices[i]];
                        newTangents[i] = tangents[vertices[i]];
                    }
                    target.AddBlendShapeFrame(source.GetBlendShapeName(shape), source.GetBlendShapeFrameWeight(shape, frame), newPositions, newNormals, newTangents);
                }
        }
    }
}
