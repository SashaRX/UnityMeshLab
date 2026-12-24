using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using UnityEngine;
using UnityEngine.Rendering;

namespace SashaRX.UnityMeshLab
{
    /// <summary>Binary floats preserve the exact inputs used by the transfer worker.</summary>
    internal static class TransferMeshSnapshot
    {
        const int Magic = 0x554D4C54, Version = 1, MaxVertices = 5000000, MaxIndices = 15000000;
        internal const long MaxFileBytes = 512L * 1024 * 1024;

        internal static byte[] Capture(Mesh mesh)
        {
            if (!mesh || !mesh.isReadable) throw new InvalidOperationException("Capture requires a readable working mesh.");
            if (mesh.vertexCount > MaxVertices || mesh.subMeshCount > 65536)
                throw new InvalidOperationException("Transfer snapshot exceeds the reader's mesh limits.");
            ulong indexCount=0;
            for (int sub = 0; sub < mesh.subMeshCount; ++sub) {
                uint count=mesh.GetIndexCount(sub);
                if (count > MaxIndices)
                    throw new InvalidOperationException("Transfer snapshot exceeds the reader's index limit.");
                indexCount+=count;
            }
            int bytesPerVertex=0;
            foreach(var attribute in new[] {VertexAttribute.Position,VertexAttribute.Normal,VertexAttribute.Tangent,VertexAttribute.Color})
                if(mesh.HasVertexAttribute(attribute))
                    bytesPerVertex+=attribute==VertexAttribute.Position || attribute==VertexAttribute.Normal?12:16;
            for(int channel=0;channel<8;++channel)
                if(mesh.HasVertexAttribute((VertexAttribute)((int)VertexAttribute.TexCoord0+channel))) bytesPerVertex+=16;
            long size=ValidateCaptureByteCount(mesh.name,mesh.vertexCount,bytesPerVertex,mesh.subMeshCount,indexCount);
            // Allocate the bounded final payload once. Attribute arrays have not
            // been read yet; no growing stream or full-size ToArray copy exists.
            var data=new byte[(int)size];
            using var stream = new MemoryStream(data,true);
            using var writer = new BinaryWriter(stream);
            writer.Write(Magic); writer.Write(Version); writer.Write(mesh.name);
            Write(writer, mesh.vertices); Write(writer, mesh.normals);
            var tangents = mesh.tangents; writer.Write(tangents.Length);
            foreach (var value in tangents) Write(writer, value);
            var colors = mesh.colors; writer.Write(colors.Length);
            foreach (var value in colors) Write(writer, new Vector4(value.r, value.g, value.b, value.a));
            for (int channel = 0; channel < 8; ++channel) {
                var values = new List<Vector4>(); mesh.GetUVs(channel, values);
                writer.Write(values.Count == 0 ? 0 : mesh.GetVertexAttributeDimension((VertexAttribute)((int)VertexAttribute.TexCoord0 + channel)));
                writer.Write(values.Count);
                foreach (var value in values) Write(writer, value);
            }
            writer.Write(mesh.subMeshCount);
            for (int sub = 0; sub < mesh.subMeshCount; ++sub) {
                writer.Write((int)mesh.GetTopology(sub));
                var indices = mesh.GetIndices(sub); writer.Write(indices.Length);
                foreach (int index in indices) writer.Write(index);
            }
            writer.Flush();
            if (stream.Position != size) throw new InvalidOperationException("Transfer snapshot attribute sizes changed during capture.");
            return data;
        }

        internal static long ValidateCaptureByteCount(string name,int vertices,int bytesPerVertex,int submeshes,ulong indices)
        {
            int nameBytes=System.Text.Encoding.UTF8.GetByteCount(name);
            int prefixBytes=1;
            for(int remaining=nameBytes;remaining>=128;remaining>>=7) ++prefixBytes;
            // Magic/version, BinaryWriter string, four attribute lengths,
            // eight UV dimension/count pairs, submesh count and topology/counts.
            long size=checked(8L+prefixBytes+nameBytes+16+64+4+8L*submeshes
                +(long)vertices*bytesPerVertex+4L*(long)indices);
            if(size>MaxFileBytes) throw new InvalidOperationException("Transfer snapshot exceeds the size limit.");
            return size;
        }

        internal static Mesh Restore(byte[] data)
        {
            if (data.LongLength > MaxFileBytes) throw new InvalidDataException("Transfer snapshot exceeds the size limit.");
            using var stream = new MemoryStream(data, false);
            using var reader = new BinaryReader(stream);
            if (reader.ReadInt32() != Magic || reader.ReadInt32() != Version)
                throw new InvalidDataException("Unsupported transfer snapshot format.");
            var mesh = new Mesh { name = reader.ReadString(), hideFlags = HideFlags.HideAndDontSave, indexFormat = IndexFormat.UInt32 };
            try {
                mesh.vertices = ReadVectors(reader); mesh.normals = ReadVectors(reader);
                int count = Count(reader, MaxVertices);
                var tangents = new Vector4[count];
                for (int i = 0; i < count; ++i) tangents[i] = ReadVector4(reader);
                if (count > 0) mesh.tangents = tangents;
                count = Count(reader, MaxVertices);
                var colors = new Color[count];
                for (int i = 0; i < count; ++i) { var value = ReadVector4(reader); colors[i] = new Color(value.x, value.y, value.z, value.w); }
                if (count > 0) mesh.colors = colors;
                ReadUvChannels(reader, mesh);
                mesh.subMeshCount = Count(reader, 65536);
                ReadSubMeshes(reader, mesh);
                if (stream.Position != stream.Length) throw new InvalidDataException("Unexpected snapshot trailing data.");
                mesh.RecalculateBounds();
                return mesh;
            }
            catch { UnityEngine.Object.DestroyImmediate(mesh); throw; }
        }

        static void ReadUvChannels(BinaryReader reader, Mesh mesh)
        {
            var scalarChannels = new Dictionary<int, List<Vector4>>();
            for (int channel = 0; channel < 8; ++channel) {
                int dimension = Count(reader, 4), count = Count(reader, MaxVertices);
                if (count == 0 && dimension == 0) continue;
                if (count != mesh.vertexCount || dimension < 1) throw new InvalidDataException("Invalid UV channel size.");
                var values = new List<Vector4>(count);
                for (int i = 0; i < count; ++i) values.Add(ReadVector4(reader));
                if (dimension == 1) scalarChannels.Add(channel, values);
                else if (dimension == 2) mesh.SetUVs(channel, values.ConvertAll(value => new Vector2(value.x, value.y)));
                else if (dimension == 3) mesh.SetUVs(channel, values.ConvertAll(value => new Vector3(value.x, value.y, value.z)));
                else mesh.SetUVs(channel, values);
            }
            if (scalarChannels.Count > 0) RestoreScalarChannels(mesh, scalarChannels);
        }

        static void ReadSubMeshes(BinaryReader reader, Mesh mesh)
        {
            for (int sub = 0; sub < mesh.subMeshCount; ++sub) {
                var topology = (MeshTopology)reader.ReadInt32();
                if (!Enum.IsDefined(typeof(MeshTopology), topology)) throw new InvalidDataException("Invalid mesh topology.");
                int count = Count(reader, MaxIndices); var indices = new int[count];
                for (int i = 0; i < count; ++i) {
                    int index = reader.ReadInt32();
                    if (index < 0 || index >= mesh.vertexCount) throw new InvalidDataException("Mesh index is outside the vertex buffer.");
                    indices[i] = index;
                }
                mesh.SetIndices(indices, topology, sub);
            }
        }

        // Snapshot attributes are float vectors. A single interleaved float buffer
        // also represents scalar UV channels, which the SetUVs overloads cannot do.
        static void RestoreScalarChannels(Mesh mesh, Dictionary<int, List<Vector4>> scalarChannels)
        {
            var attributes = new List<VertexAttributeDescriptor>();
            var values = new List<Vector4[]>();
            var positions = mesh.vertices;
            attributes.Add(new VertexAttributeDescriptor(VertexAttribute.Position, VertexAttributeFormat.Float32, 3));
            values.Add(Array.ConvertAll(positions, value => new Vector4(value.x, value.y, value.z, 0)));
            var normals = mesh.normals;
            if (normals.Length > 0) {
                attributes.Add(new VertexAttributeDescriptor(VertexAttribute.Normal, VertexAttributeFormat.Float32, 3));
                values.Add(Array.ConvertAll(normals, value => new Vector4(value.x, value.y, value.z, 0)));
            }
            var tangents = mesh.tangents;
            if (tangents.Length > 0) {
                attributes.Add(new VertexAttributeDescriptor(VertexAttribute.Tangent, VertexAttributeFormat.Float32, 4));
                values.Add(tangents);
            }
            var colors = mesh.colors;
            if (colors.Length > 0) {
                attributes.Add(new VertexAttributeDescriptor(VertexAttribute.Color, VertexAttributeFormat.Float32, 4));
                values.Add(Array.ConvertAll(colors, value => new Vector4(value.r, value.g, value.b, value.a)));
            }
            for (int channel = 0; channel < 8; ++channel) {
                var attribute = (VertexAttribute)((int)VertexAttribute.TexCoord0 + channel);
                if (scalarChannels.TryGetValue(channel, out var scalars)) {
                    attributes.Add(new VertexAttributeDescriptor(attribute, VertexAttributeFormat.Float32, 1));
                    values.Add(scalars.ToArray());
                }
                else if (mesh.HasVertexAttribute(attribute)) {
                    attributes.Add(new VertexAttributeDescriptor(attribute, VertexAttributeFormat.Float32, mesh.GetVertexAttributeDimension(attribute)));
                    var uv = new List<Vector4>(); mesh.GetUVs(channel, uv); values.Add(uv.ToArray());
                }
            }
            int stride = 0;
            foreach (var attribute in attributes) stride += attribute.dimension;
            var buffer = new float[checked(positions.Length * stride)];
            int offset = 0;
            for (int vertex = 0; vertex < positions.Length; ++vertex)
                for (int attribute = 0; attribute < attributes.Count; ++attribute)
                    for (int component = 0; component < attributes[attribute].dimension; ++component)
                        buffer[offset++] = values[attribute][vertex][component];
            mesh.SetVertexBufferParams(positions.Length, attributes.ToArray());
            mesh.SetVertexBufferData(buffer, 0, 0, buffer.Length);
        }

        internal static string Hash(byte[] data)
        {
            using var sha = SHA256.Create();
            return BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "").ToLowerInvariant();
        }

        /// <summary>
        /// Streams mesh content into SHA-256 in fixed 64 KiB blocks: positions,
        /// normals, tangents, colours, all eight UV channels and every submesh's
        /// topology and indices. Unlike <see cref="Capture"/> it omits the name and
        /// has no snapshot size limit. Floats are hashed by their bit patterns.
        /// </summary>
        internal sealed class ContentHash : IDisposable
        {
            readonly SHA256 sha = SHA256.Create();
            readonly byte[] buffer = new byte[1 << 16];
            int count;

            /// <summary>
            /// <see cref="Add(Mesh)"/> in two halves: the mesh is read here, on the main thread, and the returned work
            /// hashes what was read. That work holds plain arrays alone and may run on a worker, after everything added
            /// before it.
            /// </summary>
            internal Action Adding(Mesh mesh)
            {
                var positions = mesh.vertices; var normals = mesh.normals;
                var tangents = mesh.tangents; var colors = mesh.colors;
                var uvs = new List<Vector4>[8]; var dimensions = new int[8];
                for (int channel = 0; channel < 8; ++channel)
                {
                    uvs[channel] = new List<Vector4>(); mesh.GetUVs(channel, uvs[channel]);
                    if (uvs[channel].Count > 0)
                        dimensions[channel] = mesh.GetVertexAttributeDimension((VertexAttribute)((int)VertexAttribute.TexCoord0 + channel));
                }
                var submeshes = new (int topology, int[] indices)[mesh.subMeshCount];
                for (int sub = 0; sub < submeshes.Length; ++sub) submeshes[sub] = ((int)mesh.GetTopology(sub), mesh.GetIndices(sub));
                return () =>
                {
                    Add(positions.Length);
                    foreach (var value in positions) { Add(value.x); Add(value.y); Add(value.z); }
                    Add(normals.Length);
                    foreach (var value in normals) { Add(value.x); Add(value.y); Add(value.z); }
                    Add(tangents.Length);
                    foreach (var value in tangents) { Add(value.x); Add(value.y); Add(value.z); Add(value.w); }
                    Add(colors.Length);
                    foreach (var value in colors) { Add(value.r); Add(value.g); Add(value.b); Add(value.a); }
                    for (int channel = 0; channel < 8; ++channel)
                    {
                        Add(dimensions[channel]);
                        Add(uvs[channel].Count);
                        foreach (var value in uvs[channel]) { Add(value.x); Add(value.y); Add(value.z); Add(value.w); }
                    }
                    Add(submeshes.Length);
                    foreach (var (topology, indices) in submeshes)
                    {
                        Add(topology); Add(indices.Length);
                        foreach (int index in indices) Add(index);
                    }
                };
            }

            internal void Add(Mesh mesh) => Adding(mesh)();

            internal void Add(float value) => Add(BitConverter.SingleToInt32Bits(value));

            internal void Add(int value)
            {
                if (count + 4 > buffer.Length) Flush();
                buffer[count++] = (byte)value; buffer[count++] = (byte)(value >> 8);
                buffer[count++] = (byte)(value >> 16); buffer[count++] = (byte)(value >> 24);
            }

            internal string Finish()
            {
                Flush();
                sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                return Convert.ToBase64String(sha.Hash);
            }

            void Flush()
            {
                if (count > 0) sha.TransformBlock(buffer, 0, count, null, 0);
                count = 0;
            }

            public void Dispose() => sha.Dispose();
        }

        internal static string UvHash(Vector2[] uv)
        {
            if (uv == null) return "";
            using var stream = new MemoryStream(); using var writer = new BinaryWriter(stream);
            foreach (var value in uv) { writer.Write(value.x); writer.Write(value.y); }
            writer.Flush(); return Hash(stream.ToArray());
        }

        static int Count(BinaryReader reader, int max)
        {
            int count = reader.ReadInt32();
            if (count < 0 || count > max || count > reader.BaseStream.Length - reader.BaseStream.Position)
                throw new InvalidDataException("Invalid snapshot element count.");
            return count;
        }
        static void Write(BinaryWriter writer, Vector3[] values)
        { writer.Write(values.Length); foreach (var value in values) { writer.Write(value.x); writer.Write(value.y); writer.Write(value.z); } }
        static void Write(BinaryWriter writer, Vector4 value)
        { writer.Write(value.x); writer.Write(value.y); writer.Write(value.z); writer.Write(value.w); }
        static Vector4 ReadVector4(BinaryReader reader) => new Vector4(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
        static Vector3[] ReadVectors(BinaryReader reader)
        {
            var values = new Vector3[Count(reader, MaxVertices)];
            for (int i = 0; i < values.Length; ++i) values[i] = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
            return values;
        }
    }
}
