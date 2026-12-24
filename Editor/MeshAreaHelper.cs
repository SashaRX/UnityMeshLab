// MeshAreaHelper.cs — shared 3D surface-area math used by the Repack UI
// info labels and the Auto-from-texel-density resolution calculator.
//
// All inputs are assumed to be in mesh-local space and unit-meters (the
// Unity convention). Transform scale is intentionally not applied — that
// is an artist-side concern (the same FBX should bake the same lightmap
// regardless of where it is placed in the scene).

using System;
using System.Collections.Generic;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static class MeshAreaHelper
    {
        /// <summary>
        /// Sum of a mesh's triangle areas, in mesh-local units (assumed meters); 0 for a null mesh or one
        /// without vertices. Sub-mesh triangle topology is honoured. Copies the mesh's vertices and indices:
        /// what is asked for again goes through <see cref="MeshAreas"/>.
        /// </summary>
        internal static double Compute3DAreaMeters(Mesh m)
        {
            if (m == null) return 0.0;
            double total = 0.0;
            var verts = m.vertices;
            if (verts == null || verts.Length == 0) return 0.0;
            int subMeshCount = m.subMeshCount;
            for (int s = 0; s < subMeshCount; s++)
            {
                var tris = m.GetTriangles(s);
                if (tris == null) continue;
                for (int i = 0; i + 2 < tris.Length; i += 3)
                {
                    int i0 = tris[i];
                    int i1 = tris[i + 1];
                    int i2 = tris[i + 2];
                    if ((uint)i0 >= (uint)verts.Length ||
                        (uint)i1 >= (uint)verts.Length ||
                        (uint)i2 >= (uint)verts.Length) continue;
                    var p0 = verts[i0];
                    var p1 = verts[i1];
                    var p2 = verts[i2];
                    total += Vector3.Cross(p1 - p0, p2 - p0).magnitude * 0.5;
                }
            }
            return total;
        }

        /// <summary>
        /// Compute the smallest power-of-two atlas resolution (clamped to
        /// [64, 4096]) that satisfies the requested texel density given
        /// total 3D area and the active UV coverage budget.
        ///
        /// needed = sqrt(area * density² / coverage)
        ///        = sqrt(area / coverage) * density
        ///
        /// Returned value is suitable for direct assignment to
        /// <c>RepackOptions.resolution</c>.
        /// </summary>
        internal static uint ComputeAutoResolution(double total3DArea, float texelsPerMeter, float coverage)
            => PowerOfTwoResolution(DensityResolution(total3DArea, texelsPerMeter, coverage));

        /// <summary>
        /// The atlas side, before rounding, that the requested texel density fills to
        /// <paramref name="coverage"/>: <c>sqrt(area × density² / coverage)</c>; 0 without area.
        /// </summary>
        internal static double DensityResolution(double total3DArea, float texelsPerMeter, float coverage)
        {
            if (texelsPerMeter <= 0f) texelsPerMeter = 1f;
            if (coverage <= 0f) coverage = 1f;
            if (total3DArea <= 0.0) return 0.0;

            double density = texelsPerMeter;
            return Math.Sqrt(total3DArea * density * density / coverage);
        }

        /// <summary>The smallest power-of-two atlas side holding <paramref name="side"/> pixels, clamped to [64, 4096].</summary>
        internal static uint PowerOfTwoResolution(double side)
        {
            if (!(side > 0.0)) return 64u;
            if (side >= 4096.0) return 4096u;
            uint pow2 = NextPow2((uint)Mathf.Max(1, (int)Math.Ceiling(side)));
            return pow2 < 64u ? 64u : pow2;
        }

        /// <summary>Smallest power of two ≥ v (for v ≥ 1).</summary>
        internal static uint NextPow2(uint v)
        {
            if (v <= 1u) return 1u;
            v--;
            v |= v >> 1;
            v |= v >> 2;
            v |= v >> 4;
            v |= v >> 8;
            v |= v >> 16;
            return v + 1u;
        }
    }

    /// <summary>
    /// The 3D surface area of meshes, each measured once and kept while it stands as it was measured: a sum asked for
    /// again, by a draw of the tab or a stage of its run, reads no vertices. A mesh whose points moved in place with the
    /// same counts and no dirty mark is dropped by whoever hears of it (<see cref="Drop"/>, <see cref="Clear"/>).
    /// Main thread.
    /// </summary>
    internal sealed class MeshAreas
    {
        readonly struct Kept
        {
            internal readonly Mesh mesh;
            internal readonly (int dirty, int vertices, long indices) stamp;
            internal readonly double area;

            internal Kept(Mesh mesh, (int, int, long) stamp, double area) { this.mesh = mesh; this.stamp = stamp; this.area = area; }
        }

        readonly Dictionary<int, Kept> kept = new Dictionary<int, Kept>();
        readonly Func<Mesh, double> measure;

        /// <param name="measure">How a mesh is measured; the default is <see cref="MeshAreaHelper.Compute3DAreaMeters"/>.</param>
        internal MeshAreas(Func<Mesh, double> measure = null) { this.measure = measure ?? MeshAreaHelper.Compute3DAreaMeters; }

        /// <summary>The surface of all the meshes in meters; null meshes count nothing.</summary>
        internal double Total(IEnumerable<Mesh> meshes)
        {
            double total = 0.0;
            bool measured = false;
            foreach (var mesh in meshes)
            {
                if (mesh == null) continue;
                int id = mesh.GetInstanceID();
                var stamp = Stamp(mesh);
                if (!kept.TryGetValue(id, out var known) || !known.stamp.Equals(stamp))
                {
                    kept[id] = known = new Kept(mesh, stamp, measure(mesh));
                    measured = true;
                }
                total += known.area;
            }
            if (measured) DropDestroyed();
            return total;
        }

        internal void Drop(Mesh mesh)
        {
            if (mesh != null) kept.Remove(mesh.GetInstanceID());
        }

        internal void Clear() => kept.Clear();

        static (int, int, long) Stamp(Mesh mesh)
        {
            long indices = 0;
            for (int s = 0; s < mesh.subMeshCount; s++) indices += mesh.GetIndexCount(s);
            return (UnityEditor.EditorUtility.GetDirtyCount(mesh), mesh.vertexCount, indices);
        }

        // Every run makes working copies of its own and destroys them: their areas go with them.
        void DropDestroyed()
        {
            List<int> gone = null;
            foreach (var pair in kept)
                if (pair.Value.mesh == null) (gone ??= new List<int>()).Add(pair.Key);
            if (gone == null) return;
            foreach (int id in gone) kept.Remove(id);
        }
    }
}
