using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    /// <summary>UV2 Transfer's list of meshes and the entries a run over one mesh takes.</summary>
    public class UvTransferMeshPartsTests
    {
        readonly List<Mesh> meshes = new List<Mesh>();

        [TearDown]
        public void TearDown()
        {
            foreach (var mesh in meshes) Object.DestroyImmediate(mesh);
            meshes.Clear();
        }

        Mesh NewMesh(string name)
        {
            var mesh = new Mesh { name = name };
            meshes.Add(mesh);
            return mesh;
        }

        static MeshEntry Entry(string key, int lod, Mesh fbx = null, bool include = true) =>
            new MeshEntry { meshGroupKey = key, lodIndex = lod, fbxMesh = fbx, originalMesh = fbx, include = include };

        [Test]
        public void PartsGroupEveryLodOfAMeshInTheEntriesOrder()
        {
            MeshEntry door0 = Entry("Door", 0), wall0 = Entry("Wall", 0), door1 = Entry("Door", 1), wall1 = Entry("Wall", 1);
            var parts = UvTransferWorkflow.MeshParts(new[] { door0, wall0, door1, wall1 });
            CollectionAssert.AreEqual(new[] { "Door", "Wall" }, parts.Select(p => p.key));
            CollectionAssert.AreEqual(new[] { door0, door1 }, parts[0].entries);
            CollectionAssert.AreEqual(new[] { wall0, wall1 }, parts[1].entries);
        }

        [Test]
        public void ScopeTakesTheMeshOnEveryLodThatIsOn()
        {
            MeshEntry door0 = Entry("Door", 0), door1 = Entry("Door", 1), door2 = Entry("Door", 2, include: false), wall0 = Entry("Wall", 0);
            var scope = UvTransferWorkflow.MeshPartScope(new[] { door0, door1, door2, wall0 }, "Door");
            CollectionAssert.AreEquivalent(new[] { door0, door1 }, scope);
        }

        // A renderer showing a copy of one of the mesh's FBX meshes is processed with it.
        [Test]
        public void ScopeTakesCopiesOfItsFbxMeshes()
        {
            Mesh relief = NewMesh("Relief"), wall = NewMesh("Wall");
            MeshEntry a = Entry("ReliefA", 0, relief), b = Entry("ReliefB", 0, relief), w = Entry("Wall", 0, wall);
            var scope = UvTransferWorkflow.MeshPartScope(new[] { a, b, w }, "ReliefA");
            CollectionAssert.AreEquivalent(new[] { a, b }, scope);
        }
    }
}
