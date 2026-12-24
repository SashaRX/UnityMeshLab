// EdgeWeldData.cs — a mesh as Uv0Analyzer's edge weld works on it, apart from Unity's Mesh: what the weld reads of one, and
// what it made of it. The reading and the new mesh are the main thread's; the weld between them holds plain arrays alone
// and may run on a worker.

using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace SashaRX.UnityMeshLab
{
    /// <summary>
    /// The arrays of a mesh the edge weld reads, taken on the main thread. A channel the mesh does not have for every vertex
    /// is null.
    /// </summary>
    internal sealed class EdgeWeldSource
    {
        internal const int UvChannels = 8;

        /// <summary>The first UV channel the weld averages over the vertices it joins; the ones before keep one vertex's.</summary>
        internal const int FirstExtraUv = 2;

        internal readonly string name;
        internal readonly Vector3[] verts;
        internal readonly Vector3[] normals;
        internal readonly Vector4[] tangents;
        internal readonly Color[] colors;
        internal readonly BoneWeight[] boneWeights;
        internal readonly Matrix4x4[] bindposes;
        internal readonly Vector2[] uv0;
        internal readonly Vector2[] uv1;
        /// <summary>By UV channel, null below <see cref="FirstExtraUv"/>.</summary>
        internal readonly List<Vector4>[] extraUvs = new List<Vector4>[UvChannels];
        /// <summary>Null when a submesh is neither triangles nor quads.</summary>
        internal readonly SubmeshTopology topology;
        internal readonly IndexFormat indexFormat;

        internal EdgeWeldSource(Mesh mesh)
        {
            name = mesh.name;
            verts = mesh.vertices;
            normals = OfEveryVertex(mesh.normals);
            tangents = OfEveryVertex(mesh.tangents);
            colors = OfEveryVertex(mesh.colors);
            boneWeights = OfEveryVertex(mesh.boneWeights);
            bindposes = mesh.bindposes;
            uv0 = Uv(mesh, 0);
            uv1 = Uv(mesh, 1);
            for (int ch = FirstExtraUv; ch < UvChannels; ch++)
            {
                var values = new List<Vector4>();
                mesh.GetUVs(ch, values);
                if (values.Count == verts.Length) extraUvs[ch] = values;
            }
            topology = SubmeshTopology.Capture(mesh);
            indexFormat = mesh.indexFormat;
        }

        T[] OfEveryVertex<T>(T[] values) => values != null && values.Length == verts.Length ? values : null;

        Vector2[] Uv(Mesh mesh, int channel)
        {
            var values = new List<Vector2>();
            mesh.GetUVs(channel, values);
            return OfEveryVertex(values.ToArray());
        }
    }

    /// <summary>What the edge weld made of an <see cref="EdgeWeldSource"/>: the arrays of the mesh with its false seams joined.</summary>
    internal sealed class EdgeWelded
    {
        readonly EdgeWeldSource source;
        readonly Vector3[] verts;
        // The source's submeshes one after another, as SubmeshTopology.Triangles.
        readonly int[] triangles;

        internal Vector3[] normals;
        internal Vector4[] tangents;
        internal Color[] colors;
        internal BoneWeight[] boneWeights;
        internal Vector2[] uv0;
        internal Vector2[] uv1;
        internal List<Vector4>[] extraUvs;

        internal EdgeWelded(EdgeWeldSource source, Vector3[] verts, int[] triangles)
        {
            this.source = source;
            this.verts = verts;
            this.triangles = triangles;
        }

        /// <summary>The welded mesh, a new one, on the main thread. The mesh that was read stays as it is.</summary>
        internal Mesh ToMesh()
        {
            // A welded mesh keeps the source's 32-bit indices when it still needs them.
            var result = new Mesh { indexFormat = verts.Length > 65535 ? IndexFormat.UInt32 : source.indexFormat };
            result.name = source.name;
            result.vertices = verts;
            result.uv = uv0;
            if (normals != null) result.normals = normals;
            if (tangents != null) result.tangents = tangents;
            if (uv1 != null) result.SetUVs(1, uv1);
            if (colors != null) result.colors = colors;
            if (boneWeights != null) result.boneWeights = boneWeights;
            for (int ch = EdgeWeldSource.FirstExtraUv; ch < EdgeWeldSource.UvChannels; ch++)
                if (extraUvs[ch] != null) result.SetUVs(ch, extraUvs[ch]);

            source.topology.Apply(result, triangles);

            if (source.bindposes != null && source.bindposes.Length > 0) result.bindposes = source.bindposes;

            result.RecalculateBounds();
            return result;
        }
    }
}
