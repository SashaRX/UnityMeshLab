using System.Threading;
using UnityEngine;
using UnityEngine.Rendering;

namespace SashaRX.MeshLab
{
    /// <summary>
    /// A stage's preview mesh as plain arrays. Its normals and temporary UVs are worked out on the worker that made the
    /// geometry (<see cref="Complete"/>); the main thread only hands the arrays to Unity (<see cref="ToMesh"/>).
    /// </summary>
    internal sealed class RemeshMeshData
    {
        internal readonly string name;
        internal readonly Vector3[] positions;
        internal readonly int[] indices;
        internal Vector3[] normals;
        internal Vector4[] tangents;
        internal Color[] colors;
        internal Vector2[] uv;
        internal bool draftUv;

        internal RemeshMeshData(string name, Vector3[] positions, int[] indices)
        {
            this.name = name; this.positions = positions; this.indices = indices;
        }

        internal static RemeshMeshData Of(string name, RemeshNative.IndexedMesh mesh, CancellationToken token) =>
            new RemeshMeshData(name, mesh.positions, mesh.indices) { normals = mesh.normals, uv = mesh.uv, draftUv = mesh.draftUv }.Complete(token);

        /// <summary>Fills in what the geometry has none of: averaged normals and planar UVs, marked as temporary.</summary>
        internal RemeshMeshData Complete(CancellationToken token)
        {
            normals = MeshGeometry.NormalsOrFallback(positions, indices, normals, token);
            if (uv == null || uv.Length != positions.Length) { uv = MeshGeometry.NormalizedXYUv(positions, token); draftUv = true; }
            return this;
        }

        internal Mesh ToMesh()
        {
            var mesh = new Mesh { name = name, indexFormat = IndexFormat.UInt32, hideFlags = HideFlags.HideAndDontSave };
            mesh.vertices = positions; mesh.triangles = indices; mesh.normals = normals;
            if (draftUv) MeshUvState.SetGeneratedUv(mesh, uv); else mesh.uv = uv;
            if (tangents != null) mesh.tangents = tangents;
            if (colors != null) mesh.colors = colors;
            mesh.RecalculateBounds();
            return mesh;
        }
    }
}
