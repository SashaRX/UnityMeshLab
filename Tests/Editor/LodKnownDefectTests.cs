using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace SashaRX.UnityMeshLab.Tests
{
    /// <summary>
    /// The generator as it stands before its rebuild, on the reference barrier: LOD1 with the
    /// LOD Gen tab's defaults (a third of the triangles, Target Error 0.2, UV2 Weight 20,
    /// Preserve Hard Edges) misses its budget, as ConcreteBarrier_02 did (1564 → 1492, 95%).
    /// Preserve Hard Edges freezes every face on a normal split and keeps the source when any
    /// of their edges moves. A known defect, pinned here so the rebuild shows the change: the
    /// new generator's tests take this one's place.
    /// </summary>
    public sealed class LodKnownDefectTests
    {
        readonly List<Mesh> owned = new List<Mesh>();

        [TearDown]
        public void Cleanup()
        {
            foreach (var mesh in owned) if (mesh) Object.DestroyImmediate(mesh);
            owned.Clear();
        }

        [Test]
        public void PreservedHardEdgesKeepLod1FarAboveItsBudget()
        {
            var source = ToMesh(LodTestShapes.Barrier());
            owned.Add(source);
            int triangles = LodMeshData.TriangleCount(source);
            var result = MeshSimplifier.Simplify(source, new MeshSimplifier.SimplifySettings
            {
                targetRatio = 1f / 3, targetError = .2f, uv2Weight = 20, normalWeight = 1, colorWeight = 1,
                lockBorder = false, preserveHardEdges = true, uvChannel = 1
            });
            if (result.simplifiedMesh) owned.Add(result.simplifiedMesh);
            Assert.That(result.ok, Is.True, result.error);
            Assert.That(result.simplifiedTriCount, Is.GreaterThan(Mathf.CeilToInt(triangles / 3f)),
                $"{triangles} → {result.simplifiedTriCount}: the frozen faces along every normal split hold LOD1 above a third");
        }

        /// <summary>A reference surface as a Unity mesh: positions, normals, UV0, UV2, one submesh per list.</summary>
        internal static Mesh ToMesh(LodSurface surface)
        {
            var mesh = new Mesh { indexFormat = surface.positions.Length > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16 };
            mesh.vertices = surface.positions;
            if (surface.normals != null) mesh.normals = surface.normals;
            if (surface.uv0 != null) mesh.uv = surface.uv0;
            if (surface.uv2 != null) mesh.uv2 = surface.uv2;
            if (surface.colors != null) mesh.colors = surface.colors;
            mesh.subMeshCount = surface.submeshes.Length;
            for (int s = 0; s < surface.submeshes.Length; s++) mesh.SetTriangles(surface.submeshes[s], s);
            mesh.RecalculateBounds();
            return mesh;
        }
    }
}
