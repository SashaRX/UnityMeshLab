using System;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>
    /// A mesh as the LOD generator reads it: render vertices (a position split where an
    /// attribute differs) and one triangle list per submesh. Plain arrays, no Unity object,
    /// so the generator runs on a worker. Channels the mesh does not have are null.
    /// </summary>
    internal sealed class LodSurface
    {
        internal readonly Vector3[] positions;
        internal readonly Vector3[] normals;
        internal readonly Vector2[] uv0;
        internal readonly Vector2[] uv2;
        internal readonly Color[] colors;
        /// <summary>
        /// Per vertex, a key of the data the generator does not read but a level copies (UV0's
        /// z and w, UV channels 3 to 8, the tangent's handedness): vertices at one point with different keys stay apart,
        /// like a texture seam. Null when the mesh has no such data.
        /// </summary>
        internal readonly long[] extra;
        internal readonly int[][] submeshes;
        /// <summary>
        /// Per submesh, the first submesh of the same material. A Keep Quads import stores the quads and the
        /// triangles of one material as two submeshes (<see cref="SubmeshTopology.MaterialParts"/>): their border is no
        /// border between materials, and a level has the faces of both in the first.
        /// </summary>
        internal readonly int[] materialOf;
        /// <summary>
        /// Per submesh, whether its triangles are quads, two and two: the edge the halves of one share is no
        /// edge of the model.
        /// </summary>
        internal readonly bool[] quads;

        internal LodSurface(Vector3[] positions, int[][] submeshes, Vector3[] normals = null,
            Vector2[] uv0 = null, Vector2[] uv2 = null, Color[] colors = null, long[] extra = null,
            int[] materialOf = null, bool[] quads = null)
        {
            this.positions = positions ?? throw new ArgumentNullException(nameof(positions));
            this.submeshes = submeshes ?? throw new ArgumentNullException(nameof(submeshes));
            this.normals = Channel(normals, positions.Length);
            this.uv0 = Channel(uv0, positions.Length);
            this.uv2 = Channel(uv2, positions.Length);
            this.colors = Channel(colors, positions.Length);
            this.extra = Channel(extra, positions.Length);
            this.materialOf = Channel(materialOf, submeshes.Length);
            if (this.materialOf == null)
            {
                this.materialOf = new int[submeshes.Length];
                for (int s = 0; s < submeshes.Length; s++) this.materialOf[s] = s;
            }
            this.quads = Channel(quads, submeshes.Length) ?? new bool[submeshes.Length];
            for (int s = 0; s < submeshes.Length; s++)
            {
                var triangles = submeshes[s];
                if (triangles == null || triangles.Length % 3 != 0)
                    throw new ArgumentException("Each submesh needs whole triangles.", nameof(submeshes));
                if (this.quads[s] && triangles.Length % 6 != 0)
                    throw new ArgumentException("A submesh of quads needs two triangles each.", nameof(submeshes));
                if (this.materialOf[s] < 0 || this.materialOf[s] > s || this.materialOf[this.materialOf[s]] != this.materialOf[s])
                    throw new ArgumentException("A submesh names the first submesh of its material.", nameof(materialOf));
                foreach (int index in triangles)
                    if ((uint)index >= (uint)positions.Length)
                        throw new ArgumentException("A triangle names a vertex the surface does not have.", nameof(submeshes));
            }
        }

        static T[] Channel<T>(T[] values, int count) => values != null && values.Length == count ? values : null;

        internal int TriangleCount
        {
            get
            {
                int count = 0;
                foreach (var triangles in submeshes) count += triangles.Length / 3;
                return count;
            }
        }

        /// <summary>The largest side of the box around the vertices that triangles use.</summary>
        internal float Size
        {
            get
            {
                var (min, max) = Extent();
                var size = max - min;
                return Mathf.Max(size.x, Mathf.Max(size.y, size.z));
            }
        }

        internal float Diagonal
        {
            get
            {
                var (min, max) = Extent();
                return (max - min).magnitude;
            }
        }

        (Vector3 min, Vector3 max) Extent()
        {
            var min = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
            var max = -min;
            bool any = false;
            foreach (var triangles in submeshes)
                foreach (int index in triangles)
                {
                    min = Vector3.Min(min, positions[index]);
                    max = Vector3.Max(max, positions[index]);
                    any = true;
                }
            return any ? (min, max) : (Vector3.zero, Vector3.zero);
        }

        /// <summary>Every submesh's triangles in one list, submesh after submesh.</summary>
        internal int[] AllTriangles()
        {
            var all = new int[TriangleCount * 3];
            int at = 0;
            foreach (var triangles in submeshes)
            {
                Array.Copy(triangles, 0, all, at, triangles.Length);
                at += triangles.Length;
            }
            return all;
        }
    }
}
