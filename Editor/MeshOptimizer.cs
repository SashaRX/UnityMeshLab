// MeshOptimizer.cs — C# wrapper for meshoptimizer native bridge
// Optimizes Unity Mesh: vertex dedup + cache + overdraw + fetch
// Supports all vertex channels: position, normal, tangent, color, uv0–uv7 (Vector2/3/4)
// Place in Assets/Editor/

using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;

namespace SashaRX.MeshLab
{
    public static class MeshOptimizer
    {
        public struct OptimizeResult
        {
            public bool   ok;
            public string error;
            public int    originalVertexCount;
            public int    optimizedVertexCount;
            public int    submeshCount;
        }

        // Unity supports TexCoord0–TexCoord7, each can be 2/3/4 floats.
        // Some channels may store color data, bone weights, etc.
        const int MAX_UV_CHANNELS = 8;

        // Keep user-supplied meshes away from allocations large enough to stall the
        // editor, and from the unsafe/native packing path if their sizes are invalid.
        const int MAX_OPTIMIZE_VERTICES = 2_000_000;
        const int MAX_OPTIMIZE_INDICES = 10_000_000;
        const int MAX_PACKED_BYTES = 256 * 1024 * 1024;

        struct ChannelLayout
        {
            public bool hasNormal;
            public bool hasTangent;
            public bool hasColor;
            public int[] uvDim;    // per-channel dimension (0 = absent, 2/3/4 = present)
            public int[] uvOffset; // byte offset for each UV channel

            // Byte offsets (computed from present channels)
            public int normalOffset;
            public int tangentOffset;
            public int colorOffset;
            public int totalStride;
            public int dedupStride; // bytes to compare for dedup (pos + normal + uv0, or the whole vertex)
        }

        /// <summary>
        /// Run meshoptimizer full pipeline on a Unity Mesh (in-place).
        /// Each submesh is optimized independently. All vertex channels are preserved.
        /// A submesh of quads stays quads: its vertices are joined and its quads ordered
        /// as the optimizer joined and ordered their triangles.
        /// Supports up to 8 UV channels with dynamic dimensions (Vector2/3/4).
        /// A mesh with a skin or blend shapes, which the rewrite would lose, and one with lines or points are left as they
        /// are, and the result says why.
        /// Does NOT use meshopt simplify — LOD generation is handled elsewhere.
        /// </summary>
        /// <param name="mesh">Mesh to optimize in-place.</param>
        /// <param name="overdrawThreshold">Overdraw optimization threshold (1.05 typical).</param>
        public static OptimizeResult Optimize(Mesh mesh, float overdrawThreshold = DefaultOverdraw) => Optimize(mesh, overdrawThreshold, false);

        /// <summary>
        /// <see cref="Optimize(Mesh, float)"/> that joins two vertices only where every channel of both is the same, tangent,
        /// colour and UV1–7 too. The compare of the other one is position, normal and UV0: a lightmap seam, a mirrored
        /// tangent or a colour edge on one continuous UV0 loses one of its two values there.
        /// </summary>
        internal static OptimizeResult OptimizeKeepingSeams(Mesh mesh) => Optimize(mesh, DefaultOverdraw, true);

        const float DefaultOverdraw = 1.05f;

        static OptimizeResult Optimize(Mesh mesh, float overdrawThreshold, bool everyChannel)
        {
            var result = new OptimizeResult();

            if (mesh == null)
            {
                result.error = "Mesh is null";
                return result;
            }

            int vertCount = mesh.vertexCount;
            int subCount  = mesh.subMeshCount;
            if (vertCount == 0 || subCount == 0)
            {
                result.error = "Mesh has no vertices or submeshes";
                return result;
            }

            result.originalVertexCount = vertCount;
            result.submeshCount = subCount;

            result.error = RefusalReason(mesh);
            if (result.error != null) return result;

            // ── Detect channel layout ──
            if (!mesh.HasVertexAttribute(VertexAttribute.Position))
            {
                result.error = "Mesh has no position channel";
                return result;
            }

            var layout = BuildChannelLayout(mesh);
            if (everyChannel) layout.dedupStride = layout.totalStride;

            if (!TryGetPackedByteCount(vertCount, layout.totalStride, out _))
            {
                result.error = $"Mesh exceeds optimization budget ({vertCount} vertices, stride {layout.totalStride})";
                return result;
            }

            long totalIndexCount = 0;
            for (int s = 0; s < subCount; s++)
            {
                totalIndexCount += MeshFaces.TriangleCount(mesh, s) * 3;
                if (totalIndexCount > MAX_OPTIMIZE_INDICES)
                {
                    result.error = $"Mesh exceeds optimization budget ({totalIndexCount} indices)";
                    return result;
                }
            }

            // Build UV dim summary for log
            var uvDimStr = new System.Text.StringBuilder();
            for (int ch = 0; ch < MAX_UV_CHANNELS; ch++)
            {
                if (ch > 0) uvDimStr.Append(',');
                uvDimStr.Append(layout.uvDim[ch]);
            }

            UvtLog.Verbose($"[meshopt] Channel layout: stride={layout.totalStride}, dedupStride={layout.dedupStride}, " +
                      $"normal={layout.hasNormal}, tangent={layout.hasTangent}, color={layout.hasColor}, " +
                      $"uv dims=[{uvDimStr}]");

            // ── Read all channel data ──
            Vector3[] positions = mesh.vertices;
            Vector3[] normals   = layout.hasNormal  ? mesh.normals   : null;
            Vector4[] tangents  = layout.hasTangent ? mesh.tangents  : null;
            Color32[] colors    = layout.hasColor   ? mesh.colors32  : null;

            // Read UV channels as Vector4 (Unity fills extra components with 0)
            var uvData = new List<Vector4>[MAX_UV_CHANNELS];
            for (int ch = 0; ch < MAX_UV_CHANNELS; ch++)
            {
                if (layout.uvDim[ch] > 0)
                {
                    uvData[ch] = new List<Vector4>();
                    mesh.GetUVs(ch, uvData[ch]);
                }
            }

            // ── Process each submesh independently ──
            var allOutPositions = new List<Vector3>();
            var allOutNormals   = layout.hasNormal  ? new List<Vector3>() : null;
            var allOutTangents  = layout.hasTangent ? new List<Vector4>() : null;
            var allOutColors    = layout.hasColor   ? new List<Color32>() : null;
            var allOutUv        = new List<Vector4>[MAX_UV_CHANNELS];
            for (int ch = 0; ch < MAX_UV_CHANNELS; ch++)
            {
                if (layout.uvDim[ch] > 0)
                    allOutUv[ch] = new List<Vector4>();
            }

            var submeshFaces = new List<(int[] indices, MeshTopology topology)>();
            int totalOutVerts = 0;
            int totalLocalVerts = 0;

            for (int s = 0; s < subCount; s++)
            {
                int[] subTris = mesh.GetTriangles(s);
                if (subTris.Length == 0)
                {
                    submeshFaces.Add((new int[0], mesh.GetTopology(s)));
                    continue;
                }

                // Build global→local vertex mapping for this submesh
                var globalToLocal = new Dictionary<int, int>();
                for (int i = 0; i < subTris.Length; i++)
                {
                    int gi = subTris[i];
                    if (!globalToLocal.ContainsKey(gi))
                        globalToLocal[gi] = globalToLocal.Count;
                }

                int localVertCount = globalToLocal.Count;
                uint localIndexCount = (uint)subTris.Length;

                if (!TryGetPackedByteCount(localVertCount, layout.totalStride, out int packedByteCount) ||
                    totalLocalVerts > MAX_OPTIMIZE_VERTICES - localVertCount)
                {
                    result.error = $"Mesh exceeds optimization budget while processing submesh {s}";
                    return result;
                }
                totalLocalVerts += localVertCount;

                // Pack vertices into interleaved byte buffer
                byte[] vertexBytes = PackVertices(
                    globalToLocal, layout, packedByteCount,
                    positions, normals, tangents, colors, uvData);

                // Build local index buffer
                uint[] localIndices = new uint[subTris.Length];
                for (int i = 0; i < subTris.Length; i++)
                    localIndices[i] = (uint)globalToLocal[subTris[i]];

                // Allocate output buffers
                byte[] outVertexBytes = new byte[packedByteCount];
                uint[] outIndices = new uint[localIndexCount];
                uint   outVertCount;

                // Call native meshoptimizer pipeline
                int err = MeshoptNative.meshoptOptimize(
                    vertexBytes, (uint)localVertCount, (uint)layout.totalStride,
                    (uint)layout.dedupStride,
                    localIndices, localIndexCount,
                    overdrawThreshold,
                    outVertexBytes, outIndices, out outVertCount);

                if (err != 0)
                {
                    result.error = $"meshoptOptimize error {err} on submesh {s}";
                    return result;
                }

                if (outVertCount > (uint)localVertCount)
                {
                    result.error = $"meshoptOptimize returned an invalid vertex count on submesh {s}";
                    return result;
                }

                // Unpack output vertices and append to global lists
                UnpackVertices(
                    outVertexBytes, (int)outVertCount, layout,
                    allOutPositions, allOutNormals, allOutTangents, allOutColors, allOutUv);

                var topology = mesh.GetTopology(s);
                int[] faces = topology == MeshTopology.Quads
                    ? OptimizedQuads(System.Array.ConvertAll(mesh.GetIndices(s), v => globalToLocal[v]),
                        vertexBytes, outVertexBytes, (int)outVertCount, layout, outIndices)
                    : System.Array.ConvertAll(outIndices, v => (int)v);
                if (faces == null)
                {
                    result.error = $"meshoptOptimize returned vertices that are not the mesh's on submesh {s}";
                    return result;
                }

                // Remap output indices to global space (offset by totalOutVerts)
                for (int i = 0; i < faces.Length; i++) faces[i] += totalOutVerts;

                submeshFaces.Add((faces, topology));
                totalOutVerts += (int)outVertCount;

                UvtLog.Verbose($"[meshopt] Submesh {s}: {localVertCount} → {outVertCount} verts, " +
                          $"{localIndexCount} indices");
            }

            result.optimizedVertexCount = totalOutVerts;

            // ── Write back to mesh ──
            mesh.Clear();

            mesh.SetVertices(allOutPositions);
            // Submeshes that shared vertices have a copy each now: there can be more than 16-bit indices reach.
            if (totalOutVerts > 65535) mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
            if (allOutNormals  != null) mesh.SetNormals(allOutNormals);
            if (allOutTangents != null) mesh.SetTangents(allOutTangents);
            if (allOutColors   != null) mesh.SetColors(allOutColors);

            // Write UV channels back with original dimensions
            for (int ch = 0; ch < MAX_UV_CHANNELS; ch++)
            {
                if (allOutUv[ch] == null) continue;

                int dim = layout.uvDim[ch];
                switch (dim)
                {
                    case 1:   // no list of single floats goes into a mesh: the second component is the 0 it was read as
                    case 2:
                    {
                        var list2 = new List<Vector2>(allOutUv[ch].Count);
                        for (int i = 0; i < allOutUv[ch].Count; i++)
                        {
                            var v = allOutUv[ch][i];
                            list2.Add(new Vector2(v.x, v.y));
                        }
                        mesh.SetUVs(ch, list2);
                        break;
                    }
                    case 3:
                    {
                        var list3 = new List<Vector3>(allOutUv[ch].Count);
                        for (int i = 0; i < allOutUv[ch].Count; i++)
                        {
                            var v = allOutUv[ch][i];
                            list3.Add(new Vector3(v.x, v.y, v.z));
                        }
                        mesh.SetUVs(ch, list3);
                        break;
                    }
                    case 4:
                        mesh.SetUVs(ch, allOutUv[ch]);
                        break;
                }
            }

            mesh.subMeshCount = subCount;
            for (int s = 0; s < subCount; s++)
                mesh.SetIndices(submeshFaces[s].indices, submeshFaces[s].topology, s);

            mesh.RecalculateBounds();
            mesh.UploadMeshData(false);
            VertexChannels.RaiseChanged(mesh);

            result.ok = true;

            UvtLog.Info($"[meshopt] Done: {result.originalVertexCount} → {result.optimizedVertexCount} verts " +
                      $"({subCount} submeshes)");

            return result;
        }

        /// <summary>Why a mesh is no case for the rewrite, null for one that is.</summary>
        static string RefusalReason(Mesh mesh)
        {
            if (MeshAccess.IsDeformed(mesh)) return "Mesh has a skin or blend shapes, which would be lost";
            return SubmeshTopology.OnlyFaces(mesh) ? null : "Mesh has a submesh of lines or points";
        }

        // The quads of a submesh over the optimized vertices, in the order the optimizer gave their triangles.
        // It takes triangles alone, but only joins equal vertices, moves them and reorders whole triangles: a
        // corner is found again by the bytes the join compared, a quad's place by its first triangle's.
        // Null when a corner is not among the optimized vertices.
        static int[] OptimizedQuads(int[] quads, byte[] packed, byte[] optimized, int count, ChannelLayout layout, uint[] triangles)
        {
            var places = new Dictionary<int, int>(count, new VertexRows(packed, optimized, layout.totalStride, layout.dedupStride));
            for (int v = 0; v < count; v++) places[~v] = v;
            var corners = new int[quads.Length];
            for (int i = 0; i < quads.Length; i++)
                if (!places.TryGetValue(quads[i], out corners[i])) return null;

            var first = new Dictionary<(int, int, int), int>(triangles.Length / 3);
            for (int t = 0; t + 2 < triangles.Length; t += 3)
                first.TryAdd(Corners((int)triangles[t], (int)triangles[t + 1], (int)triangles[t + 2]), t);
            int At(int a, int b, int c) => first.TryGetValue(Corners(corners[a], corners[b], corners[c]), out int t) ? t : int.MaxValue;
            var order = new int[quads.Length / 4];
            var place = new long[order.Length];
            for (int q = 0; q < order.Length; q++)
            {
                order[q] = q;
                // The quad's own number after its place: quads of one place keep their order.
                place[q] = (long)System.Math.Min(At(4 * q, 4 * q + 1, 4 * q + 2), At(4 * q, 4 * q + 2, 4 * q + 3)) << 32 | (uint)q;
            }
            System.Array.Sort(place, order);
            var ordered = new int[quads.Length];
            for (int q = 0; q < order.Length; q++) System.Array.Copy(corners, 4 * order[q], ordered, 4 * q, 4);
            return ordered;
        }

        // A triangle by its corners, whichever it starts from.
        static (int, int, int) Corners(int a, int b, int c)
        {
            if (a <= b && a <= c) return (a, b, c);
            return b <= c ? (b, c, a) : (c, a, b);
        }

        // Vertices of two packed buffers compared by the bytes the join compares: v is a vertex of the first,
        // ~v one of the second.
        sealed class VertexRows : IEqualityComparer<int>
        {
            readonly byte[] first, second;
            readonly int stride, compared;

            internal VertexRows(byte[] first, byte[] second, int stride, int compared)
            {
                this.first = first; this.second = second; this.stride = stride; this.compared = compared;
            }

            System.ReadOnlySpan<byte> Row(int v) => v >= 0
                ? new System.ReadOnlySpan<byte>(first, v * stride, compared) : new System.ReadOnlySpan<byte>(second, ~v * stride, compared);

            public bool Equals(int a, int b) => System.MemoryExtensions.SequenceEqual(Row(a), Row(b));

            public int GetHashCode(int v)
            {
                uint hash = 2166136261;
                foreach (byte value in Row(v)) hash = unchecked((hash ^ value) * 16777619);
                return unchecked((int)hash);
            }
        }

        // ── Layout computation ──

        /// <summary>
        /// Cache/overdraw triangle ordering for UV preparation. Vertex identity,
        /// every vertex stream and point-contact chart seams remain unchanged.
        /// Decode the native fetch remap back to original vertex indices instead
        /// of accepting a geometry dedup that could join unrelated UV charts.
        /// </summary>
        internal static OptimizeResult OptimizeUvTriangleOrder(Mesh mesh)
        {
            var order = ReadUvTriangles(mesh);
            var result = OrderUvTriangles(order);
            if (result.ok) WriteUvTriangles(mesh, order);
            return result;
        }

        /// <summary>
        /// The triangles <see cref="OptimizeUvTriangleOrder"/> works on, apart from their mesh. That is read
        /// (<see cref="ReadUvTriangles"/>) and written (<see cref="WriteUvTriangles"/>) on the main thread; the ordering
        /// between the two (<see cref="OrderUvTriangles"/>) takes these arrays alone and may run on a worker.
        /// </summary>
        internal sealed class UvTriangleOrder
        {
            /// <summary>With an error when the mesh cannot be ordered; it is then left as it is.</summary>
            internal OptimizeResult result;
            internal Vector3[] positions;
            internal int[] baseVertices;
            /// <summary>By submesh: with the base vertex added as read, without it once ordered.</summary>
            internal readonly List<int[]> triangles = new List<int[]>();
        }

        /// <summary>Reads what the ordering takes of a mesh.</summary>
        internal static UvTriangleOrder ReadUvTriangles(Mesh mesh)
        {
            var order = new UvTriangleOrder { result = Orderable(mesh) };
            if (order.result.error != null) return order;
            order.positions = mesh.vertices;
            order.baseVertices = new int[mesh.subMeshCount];
            for (int submesh = 0; submesh < mesh.subMeshCount; ++submesh) {
                order.baseVertices[submesh] = (int)mesh.GetBaseVertex(submesh);
                order.triangles.Add(mesh.GetTriangles(submesh));
            }
            return order;
        }

        static OptimizeResult Orderable(Mesh mesh)
        {
            var result = new OptimizeResult();
            if (mesh == null || !mesh.isReadable || mesh.vertexCount == 0 || mesh.subMeshCount == 0) {
                result.error = "Mesh must be readable and have vertices/submeshes";
                return result;
            }
            const int stride = 16; // float3 position + original uint vertex identity
            if (!TryGetPackedByteCount(mesh.vertexCount, stride, out _)) {
                result.error = "Mesh exceeds UV pre-optimization vertex budget";
                return result;
            }
            result.originalVertexCount = result.optimizedVertexCount = mesh.vertexCount;
            result.submeshCount = mesh.subMeshCount;
            long totalIndices = 0;
            for (int s = 0; s < mesh.subMeshCount; ++s) {
                totalIndices += mesh.GetIndexCount(s);
                if (totalIndices > MAX_OPTIMIZE_INDICES || mesh.GetTopology(s) != MeshTopology.Triangles) {
                    result.error = "UV pre-optimization requires triangles within the index budget";
                    return result;
                }
            }
            return result;
        }

        /// <summary>Orders what was read, submesh by submesh, on any thread. Ok only when every submesh was.</summary>
        internal static OptimizeResult OrderUvTriangles(UvTriangleOrder order)
        {
            var result = order.result;
            if (result.error != null) return result;
            var positions = order.positions;
            for (int submesh = 0; submesh < order.triangles.Count; ++submesh) {
                var indices = order.triangles[submesh];
                var ordered = OptimizeUvSubmesh(indices, positions, submesh, ref result);
                if (ordered == null) return result;
                int baseVertex = order.baseVertices[submesh];
                for (int i = 0; i < ordered.Length; ++i) ordered[i] -= baseVertex;
                order.triangles[submesh] = ordered;
            }
            result.ok = true;
            return result;
        }

        /// <summary>
        /// Writes the ordered triangles into the mesh they were read from, on the main thread: only once every submesh was
        /// ordered. All vertex buffers, layouts, skinning data, blend shapes and submesh boundaries stay as they are.
        /// </summary>
        internal static void WriteUvTriangles(Mesh mesh, UvTriangleOrder order)
        {
            for (int s = 0; s < order.triangles.Count; ++s) mesh.SetTriangles(order.triangles[s], s, false, order.baseVertices[s]);
            VertexChannels.RaiseChanged(mesh);
        }

        static int[] OptimizeUvSubmesh(int[] indices, Vector3[] positions, int submesh, ref OptimizeResult result)
        {
            if (indices.Length == 0) return indices;
            const int stride = 16;
            var localVertices = new Dictionary<int, int>();
            foreach (int index in indices)
                if (!localVertices.ContainsKey(index)) localVertices.Add(index, localVertices.Count);
            if (!TryGetPackedByteCount(localVertices.Count, stride, out int byteCount)) {
                result.error = "Submesh exceeds UV pre-optimization vertex budget";
                return null;
            }
            var packed = new byte[byteCount];
            PackVertexIdentities(packed, positions, localVertices);
            var localIndices = new uint[indices.Length];
            for (int i = 0; i < indices.Length; ++i) localIndices[i] = (uint)localVertices[indices[i]];
            var output = new byte[byteCount]; var outputIndices = new uint[indices.Length];
            int error = MeshoptNative.meshoptOptimize(packed, (uint)localVertices.Count, stride, stride,
                localIndices, (uint)localIndices.Length, 1.05f, output, outputIndices, out uint count);
            if (error != 0 || count != (uint)localVertices.Count) {
                result.error = $"UV triangle ordering failed on submesh {submesh} (error {error}, vertices {count})";
                return null;
            }
            var originalIndices = DecodeOriginalIndices(output, count, stride, positions.Length, localVertices, ref result);
            return originalIndices == null ? null : DecodeOrderedTriangles(outputIndices, count, originalIndices, ref result);
        }

        static int[] DecodeOriginalIndices(byte[] output, uint count, int stride, int vertexCount,
            Dictionary<int, int> localVertices, ref OptimizeResult result)
        {
            var originalIndices = new int[count];
            for (int i = 0; i < originalIndices.Length; ++i) {
                uint original = System.BitConverter.ToUInt32(output, i * stride + 12);
                if (original >= vertexCount || !localVertices.ContainsKey((int)original)) {
                    result.error = "UV triangle ordering returned an invalid vertex identity";
                    return null;
                }
                originalIndices[i] = (int)original;
            }
            return originalIndices;
        }

        static int[] DecodeOrderedTriangles(uint[] outputIndices, uint count, int[] originalIndices, ref OptimizeResult result)
        {
            var ordered = new int[outputIndices.Length];
            for (int i = 0; i < ordered.Length; ++i) {
                if (outputIndices[i] >= count) {
                    result.error = "UV triangle ordering returned an invalid triangle index";
                    return null;
                }
                ordered[i] = originalIndices[outputIndices[i]];
            }
            return ordered;
        }

        static void PackVertexIdentities(byte[] packed, Vector3[] positions, Dictionary<int, int> localVertices)
        {
            var coordinates = new float[3];
            var identity = new uint[1];
            foreach (var vertex in localVertices) {
                var position = positions[vertex.Key];
                coordinates[0] = position.x;
                coordinates[1] = position.y;
                coordinates[2] = position.z;
                identity[0] = (uint)vertex.Key;
                int offset = vertex.Value * 16;
                System.Buffer.BlockCopy(coordinates, 0, packed, offset, 12);
                System.Buffer.BlockCopy(identity, 0, packed, offset + 12, 4);
            }
        }

        static ChannelLayout BuildChannelLayout(Mesh mesh)
        {
            var layout = new ChannelLayout();
            layout.uvDim = new int[MAX_UV_CHANNELS];
            layout.uvOffset = new int[MAX_UV_CHANNELS];

            layout.hasNormal  = mesh.HasVertexAttribute(VertexAttribute.Normal);
            layout.hasTangent = mesh.HasVertexAttribute(VertexAttribute.Tangent);
            layout.hasColor   = mesh.HasVertexAttribute(VertexAttribute.Color);

            // Detect UV channel dimensions (2, 3, or 4 floats)
            for (int ch = 0; ch < MAX_UV_CHANNELS; ch++)
            {
                var attr = (VertexAttribute)((int)VertexAttribute.TexCoord0 + ch);
                if (mesh.HasVertexAttribute(attr))
                    layout.uvDim[ch] = mesh.GetVertexAttributeDimension(attr);
            }

            // ── Dedup-relevant channels FIRST: pos + normal + uv0 ──
            // Position is always first: 12 bytes (float3)
            int offset = 12;

            // Normal: 12 bytes (float3)
            layout.normalOffset = offset;
            if (layout.hasNormal) offset += 12;

            // UV0: dim * 4 bytes (placed before tangent for dedup!)
            layout.uvOffset[0] = offset;
            if (layout.uvDim[0] > 0) offset += layout.uvDim[0] * 4;

            // ── dedupStride boundary ── everything above is compared for dedup
            layout.dedupStride = offset;

            // ── Non-dedup channels after ──
            // Tangent: 16 bytes (float4)
            layout.tangentOffset = offset;
            if (layout.hasTangent) offset += 16;

            // Color32: 4 bytes (RGBA)
            layout.colorOffset = offset;
            if (layout.hasColor) offset += 4;

            // UV channels 1–7: dim * 4 bytes each
            for (int ch = 1; ch < MAX_UV_CHANNELS; ch++)
            {
                layout.uvOffset[ch] = offset;
                if (layout.uvDim[ch] > 0)
                    offset += layout.uvDim[ch] * 4;
            }

            layout.totalStride = offset;
            return layout;
        }

        // ── Packing ──

        static bool TryGetPackedByteCount(int vertexCount, int stride, out int byteCount)
        {
            byteCount = 0;
            if (vertexCount < 0 || vertexCount > MAX_OPTIMIZE_VERTICES || stride < 12)
                return false;

            long requiredBytes = (long)vertexCount * stride;
            if (requiredBytes > MAX_PACKED_BYTES || requiredBytes > int.MaxValue)
                return false;

            byteCount = (int)requiredBytes;
            return true;
        }

        static unsafe byte[] PackVertices(
            Dictionary<int, int> globalToLocal,
            in ChannelLayout layout, int packedByteCount,
            Vector3[] positions, Vector3[] normals, Vector4[] tangents,
            Color32[] colors, List<Vector4>[] uvData)
        {
            byte[] bytes = new byte[packedByteCount];

            fixed (byte* pBytes = bytes)
            {
                foreach (var kv in globalToLocal)
                {
                    int gi = kv.Key;
                    int li = kv.Value;
                    byte* dst = pBytes + li * layout.totalStride;

                    // Position (always at offset 0, 12 bytes)
                    WriteFloat3(dst, 0, positions[gi]);

                    // Normal
                    if (normals != null)
                        WriteFloat3(dst, layout.normalOffset, normals[gi]);

                    // Tangent
                    if (tangents != null)
                        WriteFloat4(dst, layout.tangentOffset, tangents[gi]);

                    // Color32
                    if (colors != null)
                    {
                        var c = colors[gi];
                        dst[layout.colorOffset + 0] = c.r;
                        dst[layout.colorOffset + 1] = c.g;
                        dst[layout.colorOffset + 2] = c.b;
                        dst[layout.colorOffset + 3] = c.a;
                    }

                    // UV channels (0–7, dynamic dimension)
                    for (int ch = 0; ch < MAX_UV_CHANNELS; ch++)
                    {
                        int dim = layout.uvDim[ch];
                        if (dim <= 0 || uvData[ch] == null || gi >= uvData[ch].Count)
                            continue;

                        Vector4 uv = uvData[ch][gi];
                        float* fp = (float*)(dst + layout.uvOffset[ch]);
                        fp[0] = uv.x;
                        if (dim >= 2) fp[1] = uv.y;
                        if (dim >= 3) fp[2] = uv.z;
                        if (dim >= 4) fp[3] = uv.w;
                    }
                }
            }

            return bytes;
        }

        // ── Unpacking ──

        static unsafe void UnpackVertices(
            byte[] bytes, int vertCount,
            in ChannelLayout layout,
            List<Vector3> outPositions,
            List<Vector3> outNormals,
            List<Vector4> outTangents,
            List<Color32> outColors,
            List<Vector4>[] outUv)
        {
            fixed (byte* pBytes = bytes)
            {
                for (int i = 0; i < vertCount; i++)
                {
                    byte* src = pBytes + i * layout.totalStride;

                    // Position
                    outPositions.Add(ReadFloat3(src, 0));

                    // Normal
                    if (outNormals != null)
                        outNormals.Add(ReadFloat3(src, layout.normalOffset));

                    // Tangent
                    if (outTangents != null)
                        outTangents.Add(ReadFloat4(src, layout.tangentOffset));

                    // Color32
                    if (outColors != null)
                    {
                        outColors.Add(new Color32(
                            src[layout.colorOffset + 0],
                            src[layout.colorOffset + 1],
                            src[layout.colorOffset + 2],
                            src[layout.colorOffset + 3]));
                    }

                    // UV channels
                    for (int ch = 0; ch < MAX_UV_CHANNELS; ch++)
                    {
                        int dim = layout.uvDim[ch];
                        if (dim <= 0 || outUv[ch] == null) continue;

                        float* fp = (float*)(src + layout.uvOffset[ch]);
                        var uv = new Vector4(
                            fp[0],
                            dim >= 2 ? fp[1] : 0f,
                            dim >= 3 ? fp[2] : 0f,
                            dim >= 4 ? fp[3] : 0f);
                        outUv[ch].Add(uv);
                    }
                }
            }
        }

        // ── Unsafe helpers ──

        static unsafe void WriteFloat3(byte* dst, int offset, Vector3 v)
        {
            float* p = (float*)(dst + offset);
            p[0] = v.x; p[1] = v.y; p[2] = v.z;
        }

        static unsafe void WriteFloat4(byte* dst, int offset, Vector4 v)
        {
            float* p = (float*)(dst + offset);
            p[0] = v.x; p[1] = v.y; p[2] = v.z; p[3] = v.w;
        }

        static unsafe Vector3 ReadFloat3(byte* src, int offset)
        {
            float* p = (float*)(src + offset);
            return new Vector3(p[0], p[1], p[2]);
        }

        static unsafe Vector4 ReadFloat4(byte* src, int offset)
        {
            float* p = (float*)(src + offset);
            return new Vector4(p[0], p[1], p[2], p[3]);
        }
    }
}
