using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace SashaRX.UnityMeshLab
{
    /// <summary>
    /// A source mesh read once for the LOD generator, on the main thread: every channel a level
    /// copies from its source vertices, and from them the arrays the generator works on
    /// (<see cref="Surface"/>). <see cref="Build"/> makes a level's <see cref="Mesh"/>; the caller
    /// owns it and destroys it when it is not kept.
    /// </summary>
    internal sealed class LodMeshSource
    {
        const int UvChannels = 8;
        readonly bool draft;
        readonly Vector3[] positions, normals;
        readonly Vector4[] tangents;
        readonly Color[] colors;
        readonly bool bytesColor;
        readonly List<Vector4>[] uvs = new List<Vector4>[UvChannels];
        readonly int[] uvDimensions = new int[UvChannels];

        readonly System.Lazy<LodSurface> surface;

        /// <summary>
        /// Any thread: the arrays the generator works on, made of what was read by the first who asks (the worker that
        /// reduces it), so that the read holds the editor only for what must be asked of the mesh itself.
        /// </summary>
        internal LodSurface Surface => surface.Value;
        internal int VertexCount => positions.Length;

        /// <summary>
        /// Reads <paramref name="mesh"/>, through a readable copy when its Read/Write is off (the
        /// copy is destroyed before this returns); the mesh itself is not kept.
        /// <paramref name="materialOf"/> is <see cref="MaterialOf"/>; null takes every submesh for a material of its own.
        /// </summary>
        internal LodMeshSource(Mesh mesh, int[] materialOf = null)
        {
            draft = MeshUvState.IsDraft(mesh);
            var readable = MeshAccess.Readable(mesh, out bool isCopy);
            try
            {
                positions = readable.vertices;
                int count = positions.Length;
                normals = Channel(readable.normals, count);
                tangents = Channel(readable.tangents, count);
                colors = Channel(readable.colors, count);
                bytesColor = colors != null && mesh.GetVertexAttributeFormat(VertexAttribute.Color) == VertexAttributeFormat.UNorm8;
                for (int channel = 0; channel < UvChannels; channel++)
                {
                    var attribute = VertexAttribute.TexCoord0 + channel;
                    if (!readable.HasVertexAttribute(attribute)) continue;
                    uvDimensions[channel] = readable.GetVertexAttributeDimension(attribute);
                    uvs[channel] = new List<Vector4>(count);
                    readable.GetUVs(channel, uvs[channel]);
                    if (uvs[channel].Count != count) { uvs[channel] = null; uvDimensions[channel] = 0; }
                }
                var submeshes = new int[readable.subMeshCount][];
                var quads = new bool[submeshes.Length];
                for (int s = 0; s < submeshes.Length; s++)
                {
                    submeshes[s] = LodMeshData.Triangles(readable, s);
                    quads[s] = readable.GetTopology(s) == MeshTopology.Quads;
                }
                surface = new System.Lazy<LodSurface>(() =>
                    new LodSurface(positions, submeshes, normals, Uv(0), Uv(1), colors, Extra(count), materialOf, quads));
            }
            finally { if (isCopy && readable != null) Object.DestroyImmediate(readable); }
        }

        /// <summary>
        /// Per submesh, the first one of its material, as a renderer of <paramref name="materials"/> shows the mesh:
        /// the quads and the triangles of one material are two submeshes of a Keep Quads import
        /// (<see cref="SubmeshTopology.MaterialParts"/>). Null where each submesh is a material of its own.
        /// </summary>
        internal static int[] MaterialOf(Mesh mesh, IReadOnlyList<Material> materials)
        {
            if (mesh == null || materials == null) return null;
            var parts = SubmeshTopology.MaterialParts(mesh, materials);
            if (parts.Count == mesh.subMeshCount) return null;
            var first = new int[mesh.subMeshCount];
            foreach (var part in parts)
                foreach (int submesh in part) first[submesh] = part[0];
            return first;
        }

        /// <summary>
        /// A key per vertex of what a level copies and the generator does not compare: UV0's z and
        /// w, the UV channels past the lightmap's and the tangent's handedness. Null when there is none.
        /// </summary>
        long[] Extra(int count)
        {
            bool any = uvDimensions[0] > 2 || tangents != null;
            for (int channel = 2; channel < UvChannels; channel++) any |= uvs[channel] != null;
            if (!any) return null;
            var keys = new long[count];
            for (int v = 0; v < count; v++)
            {
                ulong hash = 14695981039346656037UL;
                if (uvs[0] != null) { Mix(uvs[0][v].z); Mix(uvs[0][v].w); }
                // A mirrored normal map's seam: the tangent's handedness flips where nothing else need differ.
                if (tangents != null) Mix(tangents[v].w < 0 ? -1 : 1);
                for (int channel = 2; channel < UvChannels; channel++)
                    if (uvs[channel] != null) { var uv = uvs[channel][v]; Mix(uv.x); Mix(uv.y); Mix(uv.z); Mix(uv.w); }
                keys[v] = (long)hash;

                void Mix(float value)
                {
                    hash ^= (uint)System.BitConverter.SingleToInt32Bits(value + 0f);
                    hash *= 1099511628211UL;
                }
            }
            return keys;
        }

        static T[] Channel<T>(T[] values, int count) => values != null && values.Length == count ? values : null;

        Vector2[] Uv(int channel)
        {
            if (uvs[channel] == null) return null;
            var values = new Vector2[uvs[channel].Count];
            for (int i = 0; i < values.Length; i++) values[i] = uvs[channel][i];
            return values;
        }

        /// <summary>A level as a mesh: each of its vertices a copy of its source vertex, with the level's normal.</summary>
        internal Mesh Build(LodMesh level, string name)
        {
            var source = level.vertexSource;
            int count = source.Length;
            var result = new Mesh
            {
                name = name,
                indexFormat = count > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16
            };
            result.SetVertices(level.positions != null ? level.positions : Pick(positions, source));
            if (level.normals != null) result.SetNormals(level.normals);
            else if (normals != null) result.SetNormals(Pick(normals, source));
            if (tangents != null)
            {
                // The level's normals are averaged where wedges merged, and moved where the reduction
                // updated them: each tangent is turned back square to its vertex's normal.
                var picked = Pick(tangents, source);
                if (level.normals != null)
                    for (int i = 0; i < count; i++) picked[i] = LodMesh.Orthogonal(picked[i], level.normals[i]);
                result.SetTangents(picked);
            }
            if (colors != null)
            {
                var picked = Pick(colors, source);
                if (bytesColor)
                {
                    var bytes = new Color32[count];
                    for (int i = 0; i < count; i++) bytes[i] = picked[i];
                    result.SetColors(bytes);
                }
                else result.SetColors(picked);
            }
            for (int channel = 0; channel < UvChannels; channel++) SetUv(result, channel, source);
            result.subMeshCount = level.submeshes.Length;
            for (int s = 0; s < level.submeshes.Length; s++) result.SetTriangles(level.submeshes[s], s, false);
            MeshGeometry.EnsureMeshChannels(result);
            if (draft) MeshUvState.SetDraft(result, true);
            result.RecalculateBounds();
            return result;
        }

        void SetUv(Mesh result, int channel, int[] source)
        {
            var values = uvs[channel];
            if (values == null) return;
            switch (uvDimensions[channel])
            {
                case 2:
                {
                    var picked = new Vector2[source.Length];
                    for (int i = 0; i < picked.Length; i++) picked[i] = values[source[i]];
                    result.SetUVs(channel, picked);
                    break;
                }
                case 3:
                {
                    var picked = new Vector3[source.Length];
                    for (int i = 0; i < picked.Length; i++) picked[i] = values[source[i]];
                    result.SetUVs(channel, picked);
                    break;
                }
                default:
                {
                    var picked = new Vector4[source.Length];
                    for (int i = 0; i < picked.Length; i++) picked[i] = values[source[i]];
                    result.SetUVs(channel, picked);
                    break;
                }
            }
        }

        static T[] Pick<T>(T[] values, int[] source)
        {
            var picked = new T[source.Length];
            for (int i = 0; i < picked.Length; i++) picked[i] = values[source[i]];
            return picked;
        }
    }
}
