// SymmetrySplitMesh.cs — a mesh as SymmetrySplitShells cuts it: read once, cut any number of
// times, written back once.

using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace SashaRX.MeshLab
{
    /// <summary>
    /// The arrays of a mesh whose shells are being cut apart. <see cref="Read"/> and
    /// <see cref="Write"/> are for the main thread; what is between them is arrays alone.
    /// A cut only appends copies of vertices and points faces at them: no vertex moves and every
    /// face keeps its place and its corners' values. So whatever is asked of a face's position or
    /// UV0 is answered from the arrays as they were read, however many cuts were made since, and
    /// only which faces share a vertex changes.
    /// </summary>
    internal sealed class SymmetrySplitMesh
    {
        readonly SubmeshTopology topology;
        // The triangles with the cuts made so far, and the vertex each appended one is a copy of,
        // in the order they were appended.
        readonly int[] corners;
        readonly List<int> copiesOf = new List<int>();

        internal readonly Vector3[] Vertices, Normals;
        internal readonly Vector2[] Uv0;
        /// <summary>The triangles as they were read: what the values of a face's corners are taken by.</summary>
        internal readonly int[] Triangles;
        /// <summary>Per face, the mean of its three corners.</summary>
        internal readonly Vector3[] FaceCentres;
        internal readonly Vector2[] FaceUvCentres;
        /// <summary>Per face the other half of its quad, -1 for a triangle; null for a mesh without quads.</summary>
        internal readonly int[] OtherHalves;
        /// <summary>The diagonal of the mesh's bounds.</summary>
        internal readonly float Diagonal;
        /// <summary>
        /// The distances its shells are judged by: the mode at the read. Every draw of a UV2 Transfer tab sets the shared one
        /// to its own, also while a worker cuts this mesh for another run.
        /// </summary>
        internal SymmetrySplitShells.ThresholdMode Mode = SymmetrySplitShells.CurrentThresholdMode;

        internal int VertexCount => Vertices.Length + copiesOf.Count;

        SymmetrySplitMesh(Mesh mesh, SubmeshTopology topology, Vector2[] uv0)
        {
            this.topology = topology;
            Triangles = topology.Triangles;
            corners = (int[])Triangles.Clone();
            Vertices = mesh.vertices;
            Normals = mesh.normals;
            Uv0 = uv0;
            OtherHalves = SubmeshTopology.OtherHalves(mesh);
            Diagonal = mesh.bounds.size.magnitude;
            int faceCount = Triangles.Length / 3;
            FaceCentres = new Vector3[faceCount];
            FaceUvCentres = new Vector2[faceCount];
            for (int f = 0; f < faceCount; f++)
            {
                int v0 = Triangles[f * 3], v1 = Triangles[f * 3 + 1], v2 = Triangles[f * 3 + 2];
                FaceUvCentres[f] = (uv0[v0] + uv0[v1] + uv0[v2]) / 3f;
                FaceCentres[f] = (Vertices[v0] + Vertices[v1] + Vertices[v2]) / 3f;
            }
        }

        /// <summary>
        /// Null for a mesh with nothing to cut: no UV0, no faces, or a submesh of lines or points,
        /// which cannot be edited through triangles.
        /// </summary>
        internal static SymmetrySplitMesh Read(Mesh mesh)
        {
            var uv0 = mesh.uv;
            if (uv0 == null || uv0.Length == 0) return null;
            var topology = SubmeshTopology.Capture(mesh);
            return topology == null || topology.Triangles.Length == 0 ? null : new SymmetrySplitMesh(mesh, topology, uv0);
        }

        /// <summary>The vertices <paramref name="faces"/> use now, the cuts made so far counted.</summary>
        internal HashSet<int> VerticesOf(List<int> faces)
        {
            var vertices = new HashSet<int>();
            foreach (int f in faces)
                for (int j = 0; j < 3; j++)
                    vertices.Add(corners[f * 3 + j]);
            return vertices;
        }

        /// <summary>Appends a copy of a vertex and returns its index. The order of these calls is the
        /// order of the new vertices in the mesh, which a saved UV2 is matched by.</summary>
        internal int AddCopy(int vertex)
        {
            copiesOf.Add(vertex < Vertices.Length ? vertex : copiesOf[vertex - Vertices.Length]);
            return VertexCount - 1;
        }

        /// <summary>Points the corners of <paramref name="faces"/> at the copies of their vertices.</summary>
        internal void UseCopies(List<int> faces, Dictionary<int, int> copies)
        {
            if (copies.Count == 0) return;
            foreach (int f in faces)
                for (int j = 0; j < 3; j++)
                    if (copies.TryGetValue(corners[f * 3 + j], out int copy))
                        corners[f * 3 + j] = copy;
        }

        /// <summary>Makes <paramref name="shell"/> the shell of <paramref name="faces"/>: its vertices and bounds from them.</summary>
        internal void SetFaces(UvShell shell, List<int> faces)
        {
            shell.faceIndices = faces;
            shell.vertexIndices.Clear();
            Vector2 min = new Vector2(float.MaxValue, float.MaxValue);
            Vector2 max = new Vector2(float.MinValue, float.MinValue);
            foreach (int f in faces)
                for (int j = 0; j < 3; j++)
                {
                    shell.vertexIndices.Add(corners[f * 3 + j]);
                    var uv = Uv0[Triangles[f * 3 + j]];
                    min = Vector2.Min(min, uv);
                    max = Vector2.Max(max, uv);
                }
            shell.boundsMin = min;
            shell.boundsMax = max;
            shell.bboxArea = Mathf.Max(0f, (max.x - min.x) * (max.y - min.y));
        }

        /// <summary>
        /// Writes the cuts into <paramref name="mesh"/>, the one that was read and not changed since:
        /// every stream it has, in the format it has, with the copies at its end, then the triangles of its
        /// submeshes. A mesh no cut was made in is not touched.
        /// </summary>
        internal void Write(Mesh mesh)
        {
            if (copiesOf.Count == 0) return;
            new MeshVertexStreams(mesh).Write(mesh, Enumerable.Range(0, Vertices.Length).Concat(copiesOf).ToList());
            topology.Apply(mesh, corners);
            mesh.RecalculateBounds();
        }
    }
}
