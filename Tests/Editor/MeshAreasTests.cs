// MeshAreasTests.cs — a mesh's surface is measured once, whatever set of meshes it is asked for in, and again when the
// mesh changed.
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SashaRX.UnityMeshLab.Tests
{
    public class MeshAreasTests
    {
        readonly List<Mesh> owned = new List<Mesh>();

        [TearDown]
        public void Release()
        {
            foreach (var mesh in owned) if (mesh) Object.DestroyImmediate(mesh);
            owned.Clear();
        }

        Mesh Triangle(float side)
        {
            var mesh = new Mesh { vertices = new[] { Vector3.zero, Vector3.right * side, Vector3.up * side }, triangles = new[] { 0, 1, 2 } };
            owned.Add(mesh);
            return mesh;
        }

        [Test]
        public void AMeshIsMeasuredOnceInWhateverSetItIsAskedFor()
        {
            int measured = 0;
            var areas = new MeshAreas(mesh => { measured++; return MeshAreaHelper.Compute3DAreaMeters(mesh); });
            Mesh first = Triangle(1), second = Triangle(2);

            Assert.AreEqual(2.5, areas.Total(new[] { first, null, second }), 1e-9);
            Assert.AreEqual(2, measured);
            Assert.AreEqual(.5, areas.Total(new[] { first }), 1e-9, "a mesh unticked leaves the sum, not the kept areas");
            Assert.AreEqual(2.5, areas.Total(new[] { second, first }), 1e-9);
            Assert.AreEqual(2, measured, "no mesh is read twice");

            var third = Triangle(4);
            Assert.AreEqual(10.5, areas.Total(new[] { first, second, third }), 1e-9);
            Assert.AreEqual(3, measured, "a new mesh is the only one read");
        }

        [Test]
        public void AChangedMeshIsMeasuredAgain()
        {
            var areas = new MeshAreas();
            var mesh = Triangle(1);
            Assert.AreEqual(.5, areas.Total(new[] { mesh }), 1e-9);

            mesh.vertices = new[] { Vector3.zero, Vector3.right, Vector3.up, Vector3.one };
            mesh.triangles = new[] { 0, 1, 2, 0, 1, 2 };
            Assert.AreEqual(1, areas.Total(new[] { mesh }), 1e-9, "other counts are another mesh");

            mesh.vertices = new[] { Vector3.zero, Vector3.right * 2, Vector3.up * 2, Vector3.one };
            areas.Drop(mesh);
            Assert.AreEqual(4, areas.Total(new[] { mesh }), 1e-9, "points moved in place are read again once the change is told");
        }
    }
}
