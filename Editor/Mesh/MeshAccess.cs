using System;
using System.Collections.Generic;
using Unity.Collections;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace SashaRX.MeshLab
{
    /// <summary>
    /// The one way this package reads a mesh it may not be allowed to read. Unity's
    /// classic vertex getters log "Not allowed to access" and return EMPTY arrays on a
    /// Read/Write-disabled import; the Editor's <see cref="MeshUtility.AcquireReadOnlyMeshData(Mesh)"/>
    /// can read imported buffers without enabling Read/Write. Only when the Editor
    /// snapshot is unavailable is the mesh refused, with the reason: nothing toggles
    /// Read/Write on an importer for its own reading, which would import the model
    /// twice in the caller's frame. Main thread.
    /// </summary>
    internal static class MeshAccess
    {
        /// <summary>
        /// The mesh itself when it is readable, else a readable copy (HideAndDontSave,
        /// every attribute); <paramref name="isCopy"/> tells the caller what to destroy.
        /// </summary>
        public static Mesh Readable(Mesh mesh, out bool isCopy, bool preserveVertexLayout = false)
        {
            isCopy = false;
            if (mesh == null || mesh.isReadable) return mesh;
            var copy = preserveVertexLayout ? RawReadableCopy(mesh) : ReadableCopy(mesh);
            copy.name = mesh.name;
            copy.hideFlags = HideFlags.HideAndDontSave;
            isCopy = true;
            return copy;
        }

        /// <summary>
        /// The mesh's positions alone. A mesh with Read/Write off is read from the editor's snapshot, never copied whole
        /// for them (<see cref="Readable"/> takes every attribute and index); refused as there when no snapshot is given.
        /// </summary>
        internal static Vector3[] Positions(Mesh mesh)
        {
            if (mesh == null || mesh.vertexCount == 0) return Array.Empty<Vector3>();
            if (mesh.isReadable) return mesh.vertices;
            try
            {
                using var snapshot = MeshUtility.AcquireReadOnlyMeshData(mesh);
                if (snapshot.Length != 1) throw new MeshDataUnavailableException("MeshData snapshot is incomplete.");
                ValidateMeshData(mesh, snapshot[0]);
                return ReadVertices(snapshot[0], mesh.vertexCount);
            }
            catch (Exception error) when (SnapshotUnavailable(error)) { throw Refused(mesh, error); }
        }

        /// <summary>A new readable mesh with every attribute of <paramref name="src"/> (the caller owns it).</summary>
        public static Mesh ReadableCopy(Mesh src)
        {
            var dst = new Mesh();
            try { return ReadableCopyCore(src, dst); }
            catch {
                UnityEngine.Object.DestroyImmediate(dst);
                throw;
            }
        }

        // Static-mesh capture that keeps storage formats, streams, index buffers and
        // submesh descriptors exactly, without toggling the source importer.
        internal static Mesh RawReadableCopy(Mesh src, Func<Mesh, Mesh, Mesh> readSnapshot = null)
        {
            var dst = new Mesh();
            try {
                try { return (readSnapshot ?? CopyRawMeshData)(src, dst); }
                catch (Exception error) when (!src.isReadable && SnapshotUnavailable(error)) {
                    throw Refused(src, error);
                }
            }
            catch { UnityEngine.Object.DestroyImmediate(dst); throw; }
        }

        static Mesh CopyRawMeshData(Mesh src, Mesh dst)
        {
            using var snapshot = MeshUtility.AcquireReadOnlyMeshData(src);
            if (snapshot.Length != 1) throw new MeshDataUnavailableException("MeshData snapshot is incomplete.");
            var data = snapshot[0];
            ValidateMeshData(src, data);
            dst.SetVertexBufferParams(data.vertexCount, src.GetVertexAttributes());
            for (int stream = 0; stream < data.vertexBufferCount; stream++) {
                var bytes = data.GetVertexData<byte>(stream);
                dst.SetVertexBufferData(bytes, 0, 0, bytes.Length, stream, MeshUpdateFlags.DontRecalculateBounds);
            }
            var indices = data.GetIndexData<byte>();
            dst.SetIndexBufferParams(indices.Length / (data.indexFormat == IndexFormat.UInt16 ? 2 : 4), data.indexFormat);
            dst.SetIndexBufferData(indices, 0, 0, indices.Length, MeshUpdateFlags.DontRecalculateBounds);
            dst.subMeshCount = data.subMeshCount;
            for (int sub = 0; sub < data.subMeshCount; sub++)
                dst.SetSubMesh(sub, data.GetSubMesh(sub), MeshUpdateFlags.DontRecalculateBounds);
            // Preserve exact descriptors unless internal Mesh LOD backing ranges
            // contain hidden indices. Then rebuild only the active submesh ranges.
            if (HasInactiveLodIndices(src, data)) {
                for (int sub = 0; sub < data.subMeshCount; sub++) {
                    var active = ReadIndices(src, data, sub);
                    int baseVertex = (int)src.GetBaseVertex(sub);
                    for (int i = 0; i < active.Length; ++i) active[i] -= baseVertex;
                    dst.SetIndices(active, src.GetTopology(sub), sub, calculateBounds: false, baseVertex: baseVertex);
                }
            }
            dst.bounds = src.bounds;
            MeshUvState.SetDraft(dst, MeshUvState.IsDraft(src));
            return dst;
        }

        static bool HasInactiveLodIndices(Mesh src, Mesh.MeshData data)
        {
            for (int sub = 0; sub < data.subMeshCount; ++sub)
                if (data.GetSubMesh(sub).indexCount != src.GetIndexCount(sub)) return true;
            return false;
        }

        static bool SnapshotUnavailable(Exception error)
            => error is MeshDataUnavailableException || error is NotSupportedException
                || (error.Message != null && error.Message.IndexOf("isReadable", StringComparison.OrdinalIgnoreCase) >= 0);

        // The editor's snapshot of a Read/Write-disabled mesh is not there: the mesh is not read. Turning Read/Write
        // on for a moment would import the user's model twice in the caller's frame, which holds the editor.
        static InvalidOperationException Refused(Mesh src, Exception cause)
            => new InvalidOperationException(src.name + " is Read/Write-disabled and the editor gives no copy of its data; "
                + "turn on Read/Write in its model's import settings to work on it.", cause);

        static Mesh ReadableCopyCore(Mesh src, Mesh dst)
        {
            if (src.vertexCount > 0 && !src.HasVertexAttribute(VertexAttribute.Position))
                throw new InvalidOperationException($"Mesh '{src.name}' has vertices but no Position vertex component.");
            dst.indexFormat = src.indexFormat;
            MeshUvState.SetDraft(dst, MeshUvState.IsDraft(src));
            if (src.vertexCount == 0) {
                var layout = src.GetVertexAttributes();
                if (layout.Length > 0) dst.SetVertexBufferParams(0, layout);
                dst.subMeshCount = src.subMeshCount;
                for (int sub = 0; sub < src.subMeshCount; ++sub) {
                    if (src.GetIndexCount(sub) != 0)
                        throw new InvalidOperationException($"Mesh '{src.name}' has indices but no vertices.");
                    dst.SetIndices(Array.Empty<int>(), src.GetTopology(sub), sub, calculateBounds: false);
                }
                dst.bounds = src.bounds;
                return dst;
            }
            if (!src.isReadable) {
                try {
                    return MakeReadableCopyFromMeshData(src, dst);
                }
                catch (Exception error) when (SnapshotUnavailable(error)) {
                    throw Refused(src, error);
                }
            }
            FillReadableCopy(src, dst);
            return dst;
        }

        // Vector getters/SetUVs change scalar channels and non-Float32 UV formats.
        // Copy raw buffers for these meshes to keep their original layout.
        static Mesh CopyRawUvMesh(Mesh src, Mesh dst)
        {
            using (var data = MeshUtility.AcquireReadOnlyMeshData(src)) {
                var meshData = data[0];
                ValidateMeshData(src, meshData);
                dst.SetVertexBufferParams(meshData.vertexCount, src.GetVertexAttributes());
                for (int stream = 0; stream < src.vertexBufferCount; ++stream) {
                    var bytes = meshData.GetVertexData<byte>(stream);
                    dst.SetVertexBufferData(bytes, 0, 0, bytes.Length, stream);
                }
                dst.subMeshCount = meshData.subMeshCount;
                for (int sub = 0; sub < meshData.subMeshCount; ++sub)
                    CopySubmeshIndices(dst, ReadIndices(src, meshData, sub), meshData.GetSubMesh(sub), sub);
            }
            if (src.isReadable) dst.bindposes = src.bindposes;
            else if (src.HasVertexAttribute(VertexAttribute.BlendWeight) || src.HasVertexAttribute(VertexAttribute.BlendIndices))
                UvtLog.Warn($"'{src.name}': copied skin vertex data without readable bindposes; enable Read/Write before using this copy for skinning.");
            dst.bounds = src.bounds;
            return dst;
        }

        static bool NeedsRawUvCopy(Mesh mesh)
        {
            for (int channel = 0; channel < 8; ++channel) {
                var attribute = (VertexAttribute)((int)VertexAttribute.TexCoord0 + channel);
                if (mesh.HasVertexAttribute(attribute) && (mesh.GetVertexAttributeDimension(attribute) == 1
                    || mesh.GetVertexAttributeFormat(attribute) != VertexAttributeFormat.Float32)) return true;
            }
            return false;
        }

        /// <summary>Exact channel bytes and layout, restored without discarding newly generated UV2.</summary>
        internal sealed class RawVertexAttribute
        {
            readonly VertexAttributeDescriptor descriptor;
            readonly VertexAttributeDescriptor[] originalLayout;
            readonly byte[] bytes;
            readonly int vertexCount;
            internal int Dimension => descriptor.dimension;

            RawVertexAttribute(Mesh mesh, VertexAttribute attribute)
            {
                originalLayout = mesh.GetVertexAttributes();
                descriptor = Array.Find(originalLayout, item => item.attribute == attribute);
                vertexCount = mesh.vertexCount;
                using (var data = MeshUtility.AcquireReadOnlyMeshData(mesh))
                    bytes = ReadAttribute(mesh, data[0], descriptor);
            }

            RawVertexAttribute(VertexAttributeDescriptor descriptor, VertexAttributeDescriptor[] originalLayout,
                byte[] bytes, int vertexCount)
            {
                this.descriptor = descriptor;
                this.originalLayout = originalLayout;
                this.bytes = bytes;
                this.vertexCount = vertexCount;
            }

            internal static RawVertexAttribute Capture(Mesh mesh, VertexAttribute attribute)
                => mesh.HasVertexAttribute(attribute) ? new RawVertexAttribute(mesh, attribute) : null;

            /// <summary>Whether the channel's layout is one SetUVs cannot write back (one component, or not Float32).</summary>
            internal static bool NeedsRaw(Mesh mesh, VertexAttribute attribute)
                => mesh.HasVertexAttribute(attribute) && (mesh.GetVertexAttributeDimension(attribute) == 1
                    || mesh.GetVertexAttributeFormat(attribute) != VertexAttributeFormat.Float32);

            /// <summary>The channel of the vertices a weld keeps: compactMap gives each old vertex its new index, or -1.</summary>
            internal RawVertexAttribute Compacted(int[] compactMap, int newCount)
            {
                int size = AttributeSize(descriptor);
                var kept = new byte[checked(newCount * size)];
                for (int i = 0; i < compactMap.Length && i < vertexCount; i++)
                    if (compactMap[i] >= 0) Buffer.BlockCopy(bytes, i * size, kept, compactMap[i] * size, size);
                return new RawVertexAttribute(descriptor, originalLayout, kept, newCount);
            }

            internal void Restore(Mesh mesh)
            {
                if (mesh.vertexCount != vertexCount)
                    throw new InvalidOperationException("Cannot restore a vertex channel after changing the vertex count.");
                var layout = mesh.GetVertexAttributes();
                var channels = new byte[layout.Length][];
                using (var data = MeshUtility.AcquireReadOnlyMeshData(mesh)) {
                    for (int i = 0; i < layout.Length; ++i) {
                        if (layout[i].attribute == descriptor.attribute) {
                            channels[i] = bytes;
                            layout[i] = descriptor;
                        } else {
                            channels[i] = ReadAttribute(mesh, data[0], layout[i]);
                            // SetUVs can rearrange streams. Keep the original stream for existing attributes.
                            var original = Array.Find(originalLayout, item => item.attribute == layout[i].attribute);
                            if (original.dimension > 0) layout[i].stream = original.stream;
                        }
                    }
                }
                var bounds = mesh.bounds;
                mesh.SetVertexBufferParams(vertexCount, layout);
                var streams = new byte[mesh.vertexBufferCount][];
                for (int stream = 0; stream < streams.Length; ++stream)
                    streams[stream] = new byte[checked(vertexCount * mesh.GetVertexBufferStride(stream))];
                for (int i = 0; i < layout.Length; ++i) {
                    var attribute = layout[i].attribute;
                    int stream = mesh.GetVertexAttributeStream(attribute), stride = mesh.GetVertexBufferStride(stream);
                    int offset = mesh.GetVertexAttributeOffset(attribute), size = AttributeSize(layout[i]);
                    for (int vertex = 0; vertex < vertexCount; ++vertex)
                        Buffer.BlockCopy(channels[i], vertex * size, streams[stream], vertex * stride + offset, size);
                }
                for (int stream = 0; stream < streams.Length; ++stream)
                    mesh.SetVertexBufferData(streams[stream], 0, 0, streams[stream].Length, stream);
                mesh.bounds = bounds;
            }

            static byte[] ReadAttribute(Mesh mesh, Mesh.MeshData data, VertexAttributeDescriptor attribute)
            {
                int size = AttributeSize(attribute), stride = mesh.GetVertexBufferStride(attribute.stream);
                int offset = mesh.GetVertexAttributeOffset(attribute.attribute);
                var stream = data.GetVertexData<byte>(attribute.stream);
                var channel = new byte[checked(data.vertexCount * size)];
                for (int vertex = 0; vertex < data.vertexCount; ++vertex)
                    NativeArray<byte>.Copy(stream, vertex * stride + offset, channel, vertex * size, size);
                return channel;
            }

            static int AttributeSize(VertexAttributeDescriptor attribute)
            {
                int size;
                switch (attribute.format) {
                    case VertexAttributeFormat.Float32:
                    case VertexAttributeFormat.UInt32:
                    case VertexAttributeFormat.SInt32: size = 4; break;
                    case VertexAttributeFormat.Float16:
                    case VertexAttributeFormat.UNorm16:
                    case VertexAttributeFormat.SNorm16:
                    case VertexAttributeFormat.UInt16:
                    case VertexAttributeFormat.SInt16: size = 2; break;
                    case VertexAttributeFormat.UNorm8:
                    case VertexAttributeFormat.SNorm8:
                    case VertexAttributeFormat.UInt8:
                    case VertexAttributeFormat.SInt8: size = 1; break;
                    default: throw new ArgumentOutOfRangeException(nameof(attribute));
                }
                return size * attribute.dimension;
            }
        }

        static void FillReadableCopy(Mesh src, Mesh dst)
        {
            if (NeedsRawUvCopy(src)) { CopyRawUvMesh(src, dst); return; }
            dst.SetVertices(new List<Vector3>(src.vertices));
            if (src.normals != null && src.normals.Length > 0) dst.SetNormals(new List<Vector3>(src.normals));
            if (src.tangents != null && src.tangents.Length > 0) dst.SetTangents(new List<Vector4>(src.tangents));
            if (src.colors != null && src.colors.Length > 0) dst.SetColors(new List<Color>(src.colors));
            if (src.boneWeights != null && src.boneWeights.Length > 0) dst.boneWeights = src.boneWeights;
            if (src.bindposes != null && src.bindposes.Length > 0) dst.bindposes = src.bindposes;
            for (int ch = 0; ch < 8; ch++)
            {
                var attr = (VertexAttribute)((int)VertexAttribute.TexCoord0 + ch);
                if (!src.HasVertexAttribute(attr)) continue;
                int dim = src.GetVertexAttributeDimension(attr);
                if (dim <= 2)
                {
                    var uv = new List<Vector2>(); src.GetUVs(ch, uv);
                    if (uv.Count > 0) dst.SetUVs(ch, uv);
                }
                else if (dim == 3)
                {
                    var uv = new List<Vector3>(); src.GetUVs(ch, uv);
                    if (uv.Count > 0) dst.SetUVs(ch, uv);
                }
                else
                {
                    var uv = new List<Vector4>(); src.GetUVs(ch, uv);
                    if (uv.Count > 0) dst.SetUVs(ch, uv);
                }
            }
            // Indices at their own topology: a quad or line submesh stays one.
            dst.subMeshCount = src.subMeshCount;
            for (int s = 0; s < src.subMeshCount; s++)
                dst.SetIndices(src.GetIndices(s, applyBaseVertex: false), src.GetTopology(s), s,
                    calculateBounds: false, baseVertex: checked((int)src.GetBaseVertex(s)));
            dst.bounds = src.bounds;
        }

        // The meshes whose skinless copy was already reported: a scan copies every mesh on
        // every run, and the same warning each time hid the lines that were new.
        static readonly HashSet<int> warnedUnskinnedCopies = new HashSet<int>();

        // The classic vertex getters log "Not allowed to access" and return EMPTY arrays
        // on a Read/Write-disabled import (the capture then finds no triangles at all);
        // MeshData is served by the engine regardless of the readable flag. Bone weights
        // and bind poses have no MeshData accessor, so a skinned Read/Write-disabled
        // mesh copies without its skinning — said once per mesh, since nothing here can
        // do better (skinned capture bakes through the renderer instead).
        static Mesh MakeReadableCopyFromMeshData(Mesh src, Mesh dst)
        {
            if (NeedsRawUvCopy(src)) return CopyRawUvMesh(src, dst);
            using (var dataArray = MeshUtility.AcquireReadOnlyMeshData(src))
            {
                var md = dataArray[0];
                ValidateMeshData(src, md);
                int count = md.vertexCount;
                if ((md.HasVertexAttribute(VertexAttribute.BlendWeight) || md.HasVertexAttribute(VertexAttribute.BlendIndices))
                    && warnedUnskinnedCopies.Add(src.SessionId()))
                    UvtLog.Warn($"[MeshAccess] '{src.name}' is skinned and Read/Write-disabled: the readable copy carries no bone weights or bind poses. Enable Read/Write on its importer if the copy must stay skinned.");
                dst.SetVertices(ReadVertices(md, count));
                if (md.HasVertexAttribute(VertexAttribute.Normal)) dst.SetNormals(ReadVectors3(md, count));
                if (md.HasVertexAttribute(VertexAttribute.Tangent)) dst.SetTangents(ReadVectors4(md, count));
                if (md.HasVertexAttribute(VertexAttribute.Color)) dst.SetColors(ReadColors(md, count));
                for (int ch = 0; ch < 8; ch++)
                {
                    var attr = (VertexAttribute)((int)VertexAttribute.TexCoord0 + ch);
                    if (!md.HasVertexAttribute(attr)) continue;
                    int dim = md.GetVertexAttributeDimension(attr);
                    if (dim <= 2)
                    {
                        var uv = ReadUV2(md, ch, count);
                        if (uv.Length > 0) dst.SetUVs(ch, new List<Vector2>(uv));
                    }
                    else if (dim == 3)
                    {
                        var uv = ReadUV3(md, ch, count);
                        if (uv.Length > 0) dst.SetUVs(ch, new List<Vector3>(uv));
                    }
                    else
                    {
                        var uv = ReadUV4(md, ch, count);
                        if (uv.Length > 0) dst.SetUVs(ch, new List<Vector4>(uv));
                    }
                }
                dst.subMeshCount = md.subMeshCount;
                for (int s = 0; s < md.subMeshCount; s++)
                    CopySubmeshIndices(dst, ReadIndices(src, md, s), md.GetSubMesh(s), s);
            }
            dst.bounds = src.bounds;
            return dst;
        }

        static void CopySubmeshIndices(Mesh destination, int[] indices, SubMeshDescriptor descriptor, int submesh)
        {
            for (int i = 0; i < indices.Length; ++i) indices[i] -= descriptor.baseVertex;
            destination.SetIndices(indices, descriptor.topology, submesh, calculateBounds: false, baseVertex: descriptor.baseVertex);
        }

        // MeshData's typed getters all take NativeArray buffers; each helper copies out
        // to a managed array and disposes the scratch. applyBaseVertex folds the
        // submesh's base vertex back into the indices, as the classic getters do.
        static Vector3[] ReadVertices(Mesh.MeshData md, int count)
        {
            // Empty meshes have no Position layout. GetVertices still requires
            // that attribute, even when the requested buffer has zero elements.
            if (count == 0) return Array.Empty<Vector3>();
            using (var buffer = new NativeArray<Vector3>(count, Allocator.Temp, NativeArrayOptions.UninitializedMemory))
            {
                md.GetVertices(buffer);
                return buffer.ToArray();
            }
        }

        sealed class MeshDataUnavailableException : InvalidOperationException
        {
            internal MeshDataUnavailableException(string message) : base(message) { }
        }

        internal static void ValidateMeshData(Mesh source, Mesh.MeshData data)
        {
            if (data.vertexCount != source.vertexCount || data.subMeshCount != source.subMeshCount
                || data.vertexBufferCount != source.vertexBufferCount
                || (source.vertexCount > 0 && !data.HasVertexAttribute(VertexAttribute.Position)))
                throw new MeshDataUnavailableException($"MeshData for '{source.name}' does not expose its source buffers (isReadable={source.isReadable}).");
            foreach (var attribute in source.GetVertexAttributes())
                if (!data.HasVertexAttribute(attribute.attribute)
                    || data.GetVertexAttributeFormat(attribute.attribute) != attribute.format
                    || data.GetVertexAttributeDimension(attribute.attribute) != attribute.dimension)
                    throw new MeshDataUnavailableException($"MeshData for '{source.name}' omits a vertex attribute (isReadable={source.isReadable}).");
        }

        static Vector3[] ReadVectors3(Mesh.MeshData md, int count)
        {
            using (var buffer = new NativeArray<Vector3>(count, Allocator.Temp, NativeArrayOptions.UninitializedMemory))
            {
                md.GetNormals(buffer);
                return buffer.ToArray();
            }
        }

        static Vector4[] ReadVectors4(Mesh.MeshData md, int count)
        {
            using (var buffer = new NativeArray<Vector4>(count, Allocator.Temp, NativeArrayOptions.UninitializedMemory))
            {
                md.GetTangents(buffer);
                return buffer.ToArray();
            }
        }

        // Float colours: a Color32 read would quantise a float or HDR colour stream.
        static Color[] ReadColors(Mesh.MeshData md, int count)
        {
            using (var buffer = new NativeArray<Color>(count, Allocator.Temp, NativeArrayOptions.UninitializedMemory))
            {
                md.GetColors(buffer);
                return buffer.ToArray();
            }
        }

        static Vector2[] ReadUV2(Mesh.MeshData md, int channel, int count)
        {
            using (var buffer = new NativeArray<Vector2>(count, Allocator.Temp, NativeArrayOptions.UninitializedMemory))
            {
                md.GetUVs(channel, buffer);
                return buffer.ToArray();
            }
        }

        static Vector3[] ReadUV3(Mesh.MeshData md, int channel, int count)
        {
            using (var buffer = new NativeArray<Vector3>(count, Allocator.Temp, NativeArrayOptions.UninitializedMemory))
            {
                md.GetUVs(channel, buffer);
                return buffer.ToArray();
            }
        }

        static Vector4[] ReadUV4(Mesh.MeshData md, int channel, int count)
        {
            using (var buffer = new NativeArray<Vector4>(count, Allocator.Temp, NativeArrayOptions.UninitializedMemory))
            {
                md.GetUVs(channel, buffer);
                return buffer.ToArray();
            }
        }

        static int[] ReadIndices(Mesh mesh, Mesh.MeshData md, int submesh)
        {
            // MeshData's descriptor includes backing ranges of every internal Mesh LOD
            // in Unity 6000.2. GetIndices fills only the active range reported by Mesh;
            // copying the descriptor-sized tail would emit uninitialized indices.
            int count = checked((int)mesh.GetIndexCount(submesh));
            using (var buffer = new NativeArray<int>(count, Allocator.Temp, NativeArrayOptions.UninitializedMemory))
            {
                md.GetIndices(buffer, submesh, true);
                return buffer.ToArray();
            }
        }

        /// <summary>
        /// The positions of a mesh and the corners of its triangles, a quad as two, one submesh after another, each read
        /// once: all a caller needs that looks at the surface alone. With Read/Write off they come from the editor's snapshot,
        /// with no copy of the mesh made for them (<see cref="Readable"/> takes every attribute); refused as there when
        /// it gives none. Main thread.
        /// </summary>
        internal static void Triangles(Mesh mesh, out Vector3[] positions, out int[] corners)
        {
            if (mesh.isReadable)
            {
                positions = mesh.vertices;
                corners = Joined(mesh.subMeshCount, submesh => MeshFaces.Triangles(mesh, submesh));
                return;
            }
            try
            {
                using var snapshot = MeshUtility.AcquireReadOnlyMeshData(mesh);
                if (snapshot.Length != 1) throw new MeshDataUnavailableException("MeshData snapshot is incomplete.");
                var data = snapshot[0];
                ValidateMeshData(mesh, data);
                positions = ReadVertices(data, mesh.vertexCount);
                corners = Joined(mesh.subMeshCount, submesh => MeshFaces.Triangles(ReadIndices(mesh, data, submesh), mesh.GetTopology(submesh)));
            }
            catch (Exception error) when (SnapshotUnavailable(error)) { throw Refused(mesh, error); }
        }

        static int[] Joined(int count, Func<int, int[]> submesh)
        {
            if (count == 1) return submesh(0);
            var each = new int[count][];
            int total = 0;
            for (int s = 0; s < count; s++)
            {
                each[s] = submesh(s);
                total += each[s].Length;
            }
            var joined = new int[total];
            int at = 0;
            foreach (var indices in each)
            {
                indices.CopyTo(joined, at);
                at += indices.Length;
            }
            return joined;
        }

        /// <summary>Whether the mesh is skinned or has blend shapes; Read/Write is not needed to tell.</summary>
        internal static bool IsDeformed(Mesh mesh) => mesh != null && (mesh.blendShapeCount > 0
            || mesh.HasVertexAttribute(VertexAttribute.BlendWeight) || mesh.HasVertexAttribute(VertexAttribute.BlendIndices));

        /// <summary>
        /// SHA-256 of what a mesh stores: vertex layout and raw vertex streams, every
        /// submesh's topology, base vertex and indices, bounds, and, when readable, bind
        /// poses and blend shapes. Read/Write is not needed for static meshes. Null when
        /// the editor does not expose the buffers, or when skinning or blend shapes
        /// cannot be read. Equal fingerprints mean equal content, not equal names. Main thread.
        /// </summary>
        internal static byte[] Fingerprint(Mesh mesh)
        {
            if (mesh == null) return null;
            bool deformed = IsDeformed(mesh);
            if (deformed && !mesh.isReadable) return null;
            using var hash = new FingerprintHash();
            using (var data = MeshUtility.AcquireReadOnlyMeshData(mesh))
            {
                var md = data[0];
                try { ValidateMeshData(mesh, md); }
                catch (MeshDataUnavailableException) { return null; }
                foreach (var attribute in mesh.GetVertexAttributes())
                {
                    hash.Add((int)attribute.attribute); hash.Add((int)attribute.format);
                    hash.Add(attribute.dimension); hash.Add(attribute.stream);
                }
                hash.Add(md.vertexCount);
                for (int stream = 0; stream < md.vertexBufferCount; ++stream) hash.Add(md.GetVertexData<byte>(stream));
                hash.Add(md.subMeshCount);
                for (int sub = 0; sub < md.subMeshCount; ++sub)
                {
                    hash.Add((int)mesh.GetTopology(sub)); hash.Add((int)mesh.GetBaseVertex(sub));
                    var indices = ReadIndices(mesh, md, sub); hash.Add(indices.Length);
                    foreach (int index in indices) hash.Add(index);
                }
            }
            var bounds = mesh.bounds;
            hash.Add(bounds.center); hash.Add(bounds.extents);
            // A static mesh hashes the same with or without Read/Write; a deformed one is readable here.
            if (!deformed) return hash.Finish();
            var bindposes = mesh.bindposes; hash.Add(bindposes.Length);
            foreach (var pose in bindposes) for (int i = 0; i < 16; ++i) hash.Add(pose[i]);
            hash.Add(mesh.blendShapeCount);
            var vertices = new Vector3[mesh.vertexCount]; var normals = new Vector3[mesh.vertexCount];
            var tangents = new Vector3[mesh.vertexCount];
            for (int shape = 0; shape < mesh.blendShapeCount; ++shape)
            {
                hash.Add(mesh.GetBlendShapeName(shape));
                int frames = mesh.GetBlendShapeFrameCount(shape); hash.Add(frames);
                for (int frame = 0; frame < frames; ++frame)
                {
                    hash.Add(mesh.GetBlendShapeFrameWeight(shape, frame));
                    mesh.GetBlendShapeFrameVertices(shape, frame, vertices, normals, tangents);
                    for (int v = 0; v < vertices.Length; ++v) { hash.Add(vertices[v]); hash.Add(normals[v]); hash.Add(tangents[v]); }
                }
            }
            return hash.Finish();
        }

        /// <summary>Feeds SHA-256 through one 64 KiB block; floats by bit pattern.</summary>
        sealed class FingerprintHash : IDisposable
        {
            readonly System.Security.Cryptography.SHA256 sha = System.Security.Cryptography.SHA256.Create();
            readonly byte[] buffer = new byte[1 << 16];
            int count;

            internal void Add(int value)
            {
                if (count + 4 > buffer.Length) Flush();
                buffer[count++] = (byte)value; buffer[count++] = (byte)(value >> 8);
                buffer[count++] = (byte)(value >> 16); buffer[count++] = (byte)(value >> 24);
            }

            internal void Add(float value) => Add(BitConverter.SingleToInt32Bits(value));
            internal void Add(Vector3 value) { Add(value.x); Add(value.y); Add(value.z); }

            internal void Add(string value)
            {
                Add(value.Length);
                foreach (char c in value) Add(c);
            }

            internal void Add(NativeArray<byte> bytes)
            {
                Add(bytes.Length);
                for (int offset = 0; offset < bytes.Length;)
                {
                    if (count == buffer.Length) Flush();
                    int length = Math.Min(buffer.Length - count, bytes.Length - offset);
                    NativeArray<byte>.Copy(bytes, offset, buffer, count, length);
                    count += length; offset += length;
                }
            }

            internal byte[] Finish()
            {
                Flush();
                sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                return sha.Hash;
            }

            void Flush()
            {
                if (count > 0) sha.TransformBlock(buffer, 0, count, null, 0);
                count = 0;
            }

            public void Dispose() => sha.Dispose();
        }
    }
}
