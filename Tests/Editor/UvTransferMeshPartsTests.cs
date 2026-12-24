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

        Mesh Quad(string name)
        {
            var mesh = new Mesh { name = name };
            mesh.vertices = new[] { Vector3.zero, Vector3.right, new Vector3(1, 1, 0), Vector3.up };
            mesh.triangles = new[] { 0, 2, 1, 0, 3, 2 };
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

        // The list draws only the rows in view, found by their place: the LODs of an open mesh push what is under them down.
        [Test]
        public void TheRowsOfTheListAreTheMeshesWithTheLodsOfTheOpenOnesUnderThem()
        {
            MeshEntry door1 = Entry("Door", 1), door0 = Entry("Door", 0), wall0 = Entry("Wall", 0), roof0 = Entry("Roof", 0), roof1 = Entry("Roof", 1);
            var parts = UvTransferWorkflow.MeshParts(new[] { door1, door0, wall0, roof0, roof1 });
            var none = new HashSet<string>();
            CollectionAssert.AreEqual(new[] { (-1, (MeshEntry)null), (0, null), (1, null), (2, null) }, UvTransferWorkflow.MeshPartRows(parts, none));

            // A mesh of one LOD has no arrow: open in name only, as a mesh is that lost its LODs.
            var open = new HashSet<string> { "Door", "Wall" };
            var rows = UvTransferWorkflow.MeshPartRows(parts, open);
            CollectionAssert.AreEqual(new[] { (-1, (MeshEntry)null), (0, null), (0, door0), (0, door1), (1, null), (2, null) }, rows);
            Assert.AreEqual(5, rows.IndexOf((2, null)), "the row the keys scroll to");
        }

        [Test]
        public void ScopeTakesTheMeshOnEveryLodThatIsOn()
        {
            MeshEntry door0 = Entry("Door", 0), door1 = Entry("Door", 1), door2 = Entry("Door", 2, include: false), wall0 = Entry("Wall", 0);
            var scope = UvTransferWorkflow.MeshPartScope(new[] { door0, door1, door2, wall0 }, "Door", null);
            CollectionAssert.AreEquivalent(new[] { door0, door1 }, scope);
        }

        // Unity imports an instanced FBX mesh once per node: copies are separate Mesh objects of one
        // asset, name and content, and a renderer showing one is processed with the mesh it copies.
        [Test]
        public void ScopeTakesCopiesOfItsFbxMeshes()
        {
            Mesh reliefA = Quad("Relief"), reliefB = Quad("Relief"), wall = Quad("Wall");
            MeshEntry a = Entry("ReliefA", 0, reliefA), b = Entry("ReliefB", 0, reliefB), w = Entry("Wall", 0, wall);
            var entries = new[] { a, b, w };
            var copies = MeshInstances.Copies(entries, 0, mesh => "Model.fbx");
            CollectionAssert.AreEquivalent(new[] { a, b }, UvTransferWorkflow.MeshPartScope(entries, "ReliefA", copies));
            CollectionAssert.AreEquivalent(new[] { a, b }, UvTransferWorkflow.MeshPartScope(entries, "ReliefB", copies));
            CollectionAssert.AreEquivalent(new[] { w }, UvTransferWorkflow.MeshPartScope(entries, "Wall", copies));
        }

        // Two meshes sharing one source FBX mesh with LODs of their own: the source takes one atlas,
        // so both meshes' LODs are run with it.
        [Test]
        public void ScopeTakesTheLodsOfAMeshACopyBringsIn()
        {
            Mesh reliefA = Quad("Relief"), reliefB = Quad("Relief");
            MeshEntry a0 = Entry("ReliefA", 0, reliefA), a1 = Entry("ReliefA", 1), b0 = Entry("ReliefB", 0, reliefB), b1 = Entry("ReliefB", 1);
            var entries = new[] { a0, a1, b0, b1 };
            var copies = MeshInstances.Copies(entries, 0, mesh => "Model.fbx");
            CollectionAssert.AreEquivalent(entries, UvTransferWorkflow.MeshPartScope(entries, "ReliefA", copies));
        }

        [Test]
        public void TickedOnlyIsNullWhenEveryMeshIsTicked()
        {
            Assert.IsNull(UvTransferWorkflow.TickedOnlyKeys(new[] { Entry("Door", 0), Entry("Wall", 0), Entry("Wall", 1) }));
        }

        [Test]
        public void TickedOnlyIsNullForAModelOfOneMesh()
        {
            Assert.IsNull(UvTransferWorkflow.TickedOnlyKeys(new[] { Entry("Door", 0), Entry("Door", 1, include: false) }));
        }

        [Test]
        public void ARunOverOneMeshLeavesOutALodThatHoldsANewUv2()
        {
            MeshEntry near = Entry("Door", 0), far = Entry("Door", 1, include: false);
            var door = new[] { near, far };
            Assert.IsNull(UvTransferWorkflow.OneMeshKeepingLods(door), "nothing to keep: the full run");
            far.transferredMesh = Quad("Transferred");
            CollectionAssert.AreEqual(new[] { "Door" }, UvTransferWorkflow.OneMeshKeepingLods(door));
            CollectionAssert.AreEquivalent(new[] { near }, UvTransferWorkflow.MeshPartScope(door, "Door", null));
            far.include = true;
            Assert.IsNull(UvTransferWorkflow.OneMeshKeepingLods(door), "ticked, it is made again");
            far.include = false;
            Assert.IsNull(UvTransferWorkflow.OneMeshKeepingLods(new[] { near, far, Entry("Wall", 0) }), "several meshes: their list decides");
        }

        [Test]
        public void TickedOnlyNamesTheMeshesWithATickedLod()
        {
            var keys = UvTransferWorkflow.TickedOnlyKeys(new[]
            {
                Entry("Door", 0, include: false), Entry("Wheel", 0), Entry("Wall", 0, include: false), Entry("Wall", 1),
            });
            CollectionAssert.AreEqual(new[] { "Wheel", "Wall" }, keys);
        }

        [Test]
        public void TickedOnlyIsEmptyWhenNothingIsTicked()
        {
            CollectionAssert.IsEmpty(UvTransferWorkflow.TickedOnlyKeys(new[] { Entry("Door", 0, include: false), Entry("Wall", 0, include: false) }));
        }

        [Test]
        public void ScopeOverSeveralMeshesTakesEach()
        {
            MeshEntry door0 = Entry("Door", 0), wall0 = Entry("Wall", 0), wheel0 = Entry("Wheel", 0), wheel1 = Entry("Wheel", 1);
            var scope = UvTransferWorkflow.MeshPartScope(new[] { door0, wall0, wheel0, wheel1 }, new[] { "Door", "Wheel" }, null);
            CollectionAssert.AreEquivalent(new[] { door0, wheel0, wheel1 }, scope);
        }
    }
}
