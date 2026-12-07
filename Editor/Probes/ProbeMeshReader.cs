using System;
using System.Collections.Generic;
using Unity.Collections;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    // Vertices and triangles of a mesh for the snapshots. A mesh that is not readable gives empty arrays and an error in the
    // console, and a run on it would quietly miss walls; then the read-only mesh data is tried, and if that is empty too the
    // capture fails with the mesh named instead of computing on half a room.
    internal static class ProbeMeshReader
    {
        // Within a session (one room-by-room run) a mesh read once is not read again: the editor can drop a mesh's CPU copy in the
        // middle of a run (after a bake), and the later passes would then fail on a mesh the first one read fine.
        private static Dictionary<Mesh, (Vector3[] vertices, int[][] submeshes)> _session;
        private static int _depth;

        public static IDisposable Session()
        {
            if (_depth++ == 0)
                _session = new Dictionary<Mesh, (Vector3[] vertices, int[][] submeshes)>();
            return new SessionEnd();
        }

        private sealed class SessionEnd : IDisposable
        {
            private bool _done;

            public void Dispose()
            {
                if (_done)
                    return;
                _done = true;
                End();
            }

            private static void End()
            {
                if (--_depth == 0)
                    _session = null;
            }
        }

        public static (Vector3[] vertices, int[][] submeshes) Read(Mesh mesh)
        {
            if (_session != null && _session.TryGetValue(mesh, out var known))
                return known;
            var read = ReadNow(mesh);
            if (_session != null)
                _session[mesh] = read;
            return read;
        }

        private static (Vector3[] vertices, int[][] submeshes) ReadNow(Mesh mesh)
        {
            if (mesh.vertexCount == 0)
            {
                var none = new int[mesh.subMeshCount][];
                for (int submesh = 0; submesh < none.Length; submesh++)
                    none[submesh] = Array.Empty<int>();
                return (Array.Empty<Vector3>(), none);
            }
            var vertices = mesh.isReadable ? mesh.vertices : Array.Empty<Vector3>();
            if (vertices.Length == mesh.vertexCount)
                return (vertices, Triangles(mesh));
            if (TryReadOnly(mesh, out vertices, out var submeshes))
                return (vertices, submeshes);
            throw new InvalidOperationException($"The mesh \"{mesh.name}\" ({AssetDatabase.GetAssetPath(mesh)}) cannot be read: isReadable={mesh.isReadable}, " +
                $"{mesh.vertexCount} vertices, {vertices.Length} read. A calculation without it would miss a wall or an object.");
        }

        /// <summary>
        /// The mesh's first UV channel, one per vertex (a cutout material's mask is read at it); empty when the mesh has none or
        /// it cannot be read. Not kept in the session: a run reads it only for its cutout materials.
        /// </summary>
        public static Vector2[] ReadUv0(Mesh mesh)
        {
            if (mesh == null || mesh.vertexCount == 0 || !mesh.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.TexCoord0))
                return Array.Empty<Vector2>();
            if (mesh.isReadable)
            {
                var uv = mesh.uv;
                if (uv.Length == mesh.vertexCount) return uv;
            }
            try
            {
                using var array = MeshUtility.AcquireReadOnlyMeshData(mesh);
                var data = array[0];
                if (data.vertexCount != mesh.vertexCount) return Array.Empty<Vector2>();
                using var read = new NativeArray<Vector2>(data.vertexCount, Allocator.Temp);
                data.GetUVs(0, read);
                return read.ToArray();
            }
            catch (InvalidOperationException)
            {
                return Array.Empty<Vector2>();
            }
        }

        // All triangles of the mesh as one index list (colliders).
        public static (Vector3[] vertices, int[] indices) ReadFlat(Mesh mesh)
        {
            var (vertices, submeshes) = Read(mesh);
            int count = 0;
            foreach (var submesh in submeshes)
                count += submesh.Length;
            var indices = new int[count];
            int at = 0;
            foreach (var submesh in submeshes)
            {
                Array.Copy(submesh, 0, indices, at, submesh.Length);
                at += submesh.Length;
            }
            return (vertices, indices);
        }

        private static int[][] Triangles(Mesh mesh)
        {
            var submeshes = new int[mesh.subMeshCount][];
            for (int submesh = 0; submesh < submeshes.Length; submesh++)
                submeshes[submesh] = mesh.GetTopology(submesh) == MeshTopology.Triangles ? mesh.GetTriangles(submesh) : Array.Empty<int>();
            return submeshes;
        }

        private static bool TryReadOnly(Mesh mesh, out Vector3[] vertices, out int[][] submeshes)
        {
            vertices = Array.Empty<Vector3>();
            submeshes = null;
            Mesh.MeshDataArray array;
            try
            {
                // The editor's own call: Mesh.AcquireReadOnlyMeshData refuses a mesh that is not readable.
                array = MeshUtility.AcquireReadOnlyMeshData(mesh);
            }
            catch (InvalidOperationException)
            {
                // «Not allowed to access vertex data»: the caller names the mesh in its own error.
                return false;
            }
            using var owned = array;
            var data = array[0];
            if (data.vertexCount != mesh.vertexCount)
                return false;
            using (var read = new NativeArray<Vector3>(data.vertexCount, Allocator.Temp))
            {
                data.GetVertices(read);
                vertices = read.ToArray();
            }
            submeshes = new int[data.subMeshCount][];
            for (int submesh = 0; submesh < submeshes.Length; submesh++)
            {
                var descriptor = data.GetSubMesh(submesh);
                if (descriptor.topology != MeshTopology.Triangles)
                {
                    submeshes[submesh] = Array.Empty<int>();
                    continue;
                }
                using var indices = new NativeArray<int>(descriptor.indexCount, Allocator.Temp);
                data.GetIndices(indices, submesh);
                submeshes[submesh] = indices.ToArray();
            }
            return true;
        }
    }
}
