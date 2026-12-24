// SidecarStoreTests.cs — the sidecar's one reader and writer: what it gives back is what was stored, and it writes
// nothing it was not asked to.
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace SashaRX.UnityMeshLab.Tests
{
    public sealed class SidecarStoreTests
    {
        const string Folder = "Assets/MeshLabSidecarStoreTests";
        const string Crate = Folder + "/Crate.fbx", Door = Folder + "/Door.fbx";

        [SetUp]
        public void MakeFolder() => AssetDatabase.CreateFolder("Assets", "MeshLabSidecarStoreTests");

        [TearDown]
        public void DeleteFolder() => AssetDatabase.DeleteAsset(Folder);

        [Test]
        public void WritingOneSidecarLeavesOtherChangedAssetsUnsaved()
        {
            var other = SidecarStore.LoadOrCreate(Door);
            void Change() { EditorUtility.SetDirty(other); Assert.IsTrue(EditorUtility.IsDirty(other)); }

            Change();
            SidecarStore.SaveEntries(Crate, new[] { new MeshUv2Entry { meshName = "Crate" }, new MeshUv2Entry { meshName = "Lid" } });
            Assert.IsFalse(EditorUtility.IsDirty(SidecarStore.Load(Crate)), "the sidecar saved is on disk");
            Assert.IsTrue(EditorUtility.IsDirty(other), "what the user changed elsewhere is not written with it");

            Assert.AreEqual((1, 1), SidecarStore.UpdateEntries(Crate, new[] { "Lid", "Gone" }, new[] { new MeshUv2Entry { meshName = "Base" } }));
            CollectionAssert.AreEqual(new[] { "Crate", "Base" }, SidecarStore.Load(Crate).entries.Select(e => e.meshName).ToArray());
            Assert.IsFalse(EditorUtility.IsDirty(SidecarStore.Load(Crate)));
            Assert.IsTrue(EditorUtility.IsDirty(other));

            var data = SidecarStore.Load(Crate);
            data.collisionEntries.Add(new CollisionMeshEntry { meshGroupKey = "Crate" });
            Assert.AreEqual(1, SidecarStore.ClearUv2Entries(new[] { Crate }));
            Assert.IsFalse(EditorUtility.IsDirty(data), "the UV2 taken out is out of the file too");
            Assert.IsTrue(EditorUtility.IsDirty(other));
        }

        [Test]
        public void NothingToStoreMakesNoSidecar()
        {
            Assert.AreEqual(0, SidecarStore.SaveEntries(Crate, new MeshUv2Entry[] { null }));
            Assert.AreEqual((0, 0), SidecarStore.UpdateEntries(Crate, new[] { "Crate" }, System.Array.Empty<MeshUv2Entry>()));
            Assert.IsFalse(SidecarStore.Exists(Crate));
        }

        [Test]
        public void ALargeSavedColliderKeepsItsTriangles()
        {
            const int count = 70000;
            var entry = new CollisionMeshEntry
            {
                meshGroupKey = "Rock",
                allPositions = Enumerable.Range(0, count).Select(i => new Vector3(i % 100, i / 100, i % 7)).ToArray(),
                positionOffsets = new[] { 0 },
                allTriangles = new[] { 0, 1, 100, count - 1, count - 2, count - 101 },
                triangleOffsets = new[] { 0 },
            };
            var made = SidecarStore.CollisionMeshes(new[] { entry }).Single();
            try
            {
                var mesh = made.meshes.Single();
                Assert.AreEqual("Rock_COL", mesh.name);
                Assert.AreEqual(IndexFormat.UInt32, mesh.indexFormat, "16 bits do not reach its last vertices");
                CollectionAssert.AreEqual(entry.allTriangles, mesh.triangles);
                Assert.AreEqual(count, mesh.normals.Length);
            }
            finally { foreach (var mesh in made.meshes) Object.DestroyImmediate(mesh); }
        }
    }
}
