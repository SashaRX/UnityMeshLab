// SubmeshTopology.cs — writes an edit of a mesh's triangulated indices back into its
// submeshes at each submesh's own topology.

using System;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>
    /// The submeshes of a mesh as weld and symmetry-split passes edit them:
    /// <see cref="Triangles"/> is every submesh's <see cref="Mesh.GetTriangles(int)"/>
    /// concatenated, so a Quads submesh contributes six indices per quad.
    /// <see cref="Apply"/> writes an edited copy of that array back per submesh:
    /// a Quads submesh keeps its quads while both triangles of every quad still
    /// share the quad's corners, and becomes triangles only when an edit separated
    /// them. Slicing the triangulated array by the native index count (four per
    /// quad) instead shifts every later face onto its neighbours' corners.
    /// </summary>
    internal sealed class SubmeshTopology
    {
        readonly MeshTopology[] topologies;
        readonly int[][] native, split;

        /// <summary>Every submesh's triangles, concatenated in submesh order.</summary>
        internal readonly int[] Triangles;

        SubmeshTopology(MeshTopology[] topologies, int[][] native, int[][] split)
        {
            this.topologies = topologies; this.native = native; this.split = split;
            int length = 0;
            foreach (var triangles in split) length += triangles.Length;
            Triangles = new int[length];
            for (int s = 0, offset = 0; s < split.Length; offset += split[s].Length, ++s)
                Array.Copy(split[s], 0, Triangles, offset, split[s].Length);
        }

        /// <summary>
        /// Whether every submesh is triangles or quads. Lines and points have no triangles to
        /// edit, and their indices would not survive a vertex remap.
        /// </summary>
        internal static bool OnlyFaces(Mesh mesh)
        {
            for (int s = 0; s < mesh.subMeshCount; ++s)
                if (!IsFaces(mesh.GetTopology(s))) return false;
            return true;
        }

        /// <summary>Triangles or quads: what a UV layout has faces of.</summary>
        internal static bool IsFaces(MeshTopology topology) => topology == MeshTopology.Triangles || topology == MeshTopology.Quads;

        /// <summary>Whether any submesh has a face at all: a mesh of lines or points alone has no charts to pack.</summary>
        internal static bool HasFaces(Mesh mesh)
        {
            for (int s = 0; s < mesh.subMeshCount; ++s)
                if (IsFaces(mesh.GetTopology(s)) && mesh.GetIndexCount(s) > 0) return true;
            return false;
        }

        /// <summary>Null when a submesh is neither triangles nor quads (<see cref="OnlyFaces"/>).</summary>
        internal static SubmeshTopology Capture(Mesh mesh)
        {
            int count = mesh.subMeshCount;
            var topologies = new MeshTopology[count];
            var native = new int[count][]; var split = new int[count][];
            for (int s = 0; s < count; ++s)
            {
                topologies[s] = mesh.GetTopology(s);
                if (!IsFaces(topologies[s])) return null;
                native[s] = mesh.GetIndices(s);
                split[s] = mesh.GetTriangles(s);
            }
            return new SubmeshTopology(topologies, native, split);
        }

        /// <summary>
        /// Per triangle of <see cref="Triangles"/>, whether it is the first half of a quad and the next
        /// one the second: the edge the two share is the quad's diagonal, no edge of the model.
        /// </summary>
        internal bool[] FirstHalves()
        {
            var halves = new bool[Triangles.Length / 3];
            for (int s = 0, face = 0; s < split.Length; face += split[s].Length / 3, ++s)
                if (topologies[s] == MeshTopology.Quads)
                    for (int f = 0; f + 1 < split[s].Length / 3; f += 2) halves[face + f] = true;
            return halves;
        }

        /// <summary>
        /// Sets <paramref name="target"/>'s submeshes from <paramref name="edited"/>, an
        /// edit of <see cref="Triangles"/> with the same layout (vertex indices may change).
        /// </summary>
        internal void Apply(Mesh target, int[] edited)
        {
            if (edited.Length != Triangles.Length)
                throw new ArgumentException($"Edited triangles have {edited.Length} indices; the captured submeshes have {Triangles.Length}.");
            target.subMeshCount = topologies.Length;
            for (int s = 0, offset = 0; s < topologies.Length; offset += split[s].Length, ++s)
            {
                var triangles = new int[split[s].Length];
                Array.Copy(edited, offset, triangles, 0, triangles.Length);
                var quads = topologies[s] == MeshTopology.Quads ? Quads(s, triangles) : null;
                if (quads != null) target.SetIndices(quads, MeshTopology.Quads, s);
                else target.SetTriangles(triangles, s);
            }
        }

        /// <summary>The edited quads, or null when an edit gave the two triangles of a quad different corners.</summary>
        int[] Quads(int s, int[] edited)
        {
            var quads = native[s]; var triangles = split[s];
            if (quads.Length % 4 != 0 || triangles.Length != quads.Length / 4 * 6) return null;
            var result = new int[quads.Length];
            for (int q = 0; q < quads.Length / 4; ++q)
            {
                int start = 4 * q;
                for (int j = 0; j < 4; ++j) result[start + j] = -1;
                for (int c = 0; c < 6; ++c)
                {
                    int j = Array.IndexOf(quads, triangles[6 * q + c], start, 4) - start;
                    if (j < 0) return null;
                    int value = edited[6 * q + c];
                    if (result[start + j] < 0) result[start + j] = value;
                    else if (result[start + j] != value) return null;
                }
                // A corner repeating another corner's vertex takes that corner's edit.
                for (int j = 0; j < 4; ++j)
                    if (result[start + j] < 0)
                    {
                        int k = Array.IndexOf(quads, quads[start + j], start, 4) - start;
                        if (k == j || result[start + k] < 0) return null;
                        result[start + j] = result[start + k];
                    }
            }
            return result;
        }
    }
}
