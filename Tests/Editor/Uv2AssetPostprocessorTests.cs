// Uv2AssetPostprocessorTests.cs — what an import gives the meshes of a model from its sidecar's entries.
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace SashaRX.UnityMeshLab.Tests
{
    public sealed class Uv2AssetPostprocessorTests
    {
        readonly List<Object> owned = new List<Object>();

        [TearDown]
        public void DestroyOwned()
        {
            foreach (var item in owned) Object.DestroyImmediate(item);
            owned.Clear();
        }

        T Own<T>(T item) where T : Object
        {
            owned.Add(item);
            return item;
        }

        // Two quads whose shared edge has its corners twice (a false UV seam, which the weld joins), then a triangle.
        Mesh QuadsWithAFalseSeam()
        {
            var mesh = Own(new Mesh { name = "Bolt" });
            mesh.vertices = new[] { Vector3.zero, Vector3.right, new Vector3(1, 1, 0), Vector3.up,
                Vector3.right, new Vector3(2, 0, 0), new Vector3(2, 1, 0), new Vector3(1, 1, 0),
                new Vector3(5, 0, 0), new Vector3(6, 0, 0), new Vector3(5, 1, 0) };
            mesh.uv = mesh.vertices.Select(v => new Vector2(v.x, v.y)).ToArray();
            mesh.subMeshCount = 2;
            mesh.SetIndices(new[] { 0, 1, 2, 3, 4, 5, 6, 7 }, MeshTopology.Quads, 0);
            mesh.SetIndices(new[] { 8, 9, 10 }, MeshTopology.Triangles, 1);
            mesh.RecalculateNormals();
            return mesh;
        }

        static Vector2 LightmapUv(Vector3 position) => new Vector2(position.x, position.y) * .1f;

        // The entry an Apply saves for a mesh the edge weld changed.
        Uv2DataAsset SidecarOfTheWelded(Mesh mesh)
        {
            var welded = Uv0Analyzer.UvEdgeWeld(mesh);
            Assert.AreNotSame(mesh, welded, "The false seam must weld.");
            Own(welded);
            Assert.AreEqual(9, welded.vertexCount);
            var data = Own(ScriptableObject.CreateInstance<Uv2DataAsset>());
            data.entries.Add(new MeshUv2Entry
            {
                meshName = mesh.name,
                uv2 = welded.vertices.Select(LightmapUv).ToArray(),
                edgeWelded = true,
                stepEdgeWeld = true,
                vertPositions = welded.vertices,
                vertUv0 = welded.uv,
                schemaVersion = Uv2DataAsset.CurrentSchemaVersion,
                sourceFingerprint = MeshFingerprint.Compute(mesh),
                targetUvChannel = 1,
            });
            return data;
        }

        GameObject ModelOf(params Mesh[] meshes)
        {
            var root = Own(new GameObject("Model"));
            foreach (var mesh in meshes)
            {
                var node = new GameObject(mesh.name);
                node.transform.SetParent(root.transform);
                node.AddComponent<MeshFilter>().sharedMesh = mesh;
            }
            return root;
        }

        [Test]
        public void AMeshShownBySeveralNodesTakesItsEntryOnce()
        {
            var mesh = QuadsWithAFalseSeam();
            var data = SidecarOfTheWelded(mesh);
            var totals = Uv2AssetPostprocessor.ApplyEntries(ModelOf(mesh, mesh, mesh), data);
            Assert.AreEqual(1, totals.applied);
            Assert.AreEqual(0, totals.stale, "Its own weld is no change of the FBX");
            Assert.AreEqual(11, totals.fbxVerts);
            Assert.AreEqual(9, totals.finalVerts);
            Assert.IsNull(totals.storedMeshes, "An entry of today keeps no mesh to hold the imported one against");
            CollectionAssert.AreEqual(mesh.vertices.Select(LightmapUv).ToArray(), mesh.uv2);
        }

        [Test]
        public void AWeldedMeshKeepsItsQuadsAndTheWidthOfItsChannels()
        {
            var mesh = QuadsWithAFalseSeam();
            mesh.SetUVs(2, mesh.vertices.Select(v => new Vector2(v.y, 2f * v.x)).ToList());
            mesh.SetUVs(3, mesh.vertices.Select(v => new Vector4(v.x, v.y, 3f, 4f)).ToList());
            var data = SidecarOfTheWelded(mesh);
            Assert.AreEqual(1, Uv2AssetPostprocessor.ApplyEntries(ModelOf(mesh), data).applied);
            Assert.AreEqual(9, mesh.vertexCount);
            Assert.AreEqual(MeshTopology.Quads, mesh.GetTopology(0));
            Assert.AreEqual(8, mesh.GetIndexCount(0));
            Assert.AreEqual(MeshTopology.Triangles, mesh.GetTopology(1));
            CollectionAssert.AreEqual(mesh.vertices.Select(LightmapUv).ToArray(), mesh.uv2);
            Assert.AreEqual(2, mesh.GetVertexAttributeDimension(VertexAttribute.TexCoord2));
            var wide = new List<Vector4>();
            mesh.GetUVs(3, wide);
            CollectionAssert.AreEqual(mesh.vertices.Select(v => new Vector4(v.x, v.y, 3f, 4f)).ToArray(), wide);
        }

        static readonly Vector2 LeftUv0 = Vector2.zero, RightUv0 = Vector2.one;
        static readonly Vector2 LeftUv2 = new Vector2(.1f, .1f), RightUv2 = new Vector2(.9f, .9f), OtherUv2 = new Vector2(.5f, .5f);

        // A seam's two vertices at the origin, and a vertex of another chart a little beside them.
        static MeshUv2Entry SeamWithANeighbour(float distance) => new MeshUv2Entry
        {
            uv2 = new[] { LeftUv2, RightUv2, OtherUv2 },
            vertPositions = new[] { Vector3.zero, Vector3.zero, Vector3.right * distance },
            vertUv0 = new[] { LeftUv0, RightUv0, new Vector2(5f, 5f) },
        };

        static Uv2AssetPostprocessor.RemappedUv Remap(MeshUv2Entry entry, Vector3[] positions, params Vector2[] uv0) =>
            Uv2AssetPostprocessor.RemapByPosition(entry, entry.uv2, positions, uv0.ToList(), "Bolt", "channel 1");

        [Test]
        public void AVertexTheSidecarHasNotTakesTheUvOfItsOwnSideOfTheSeam()
        {
            var remap = Remap(SeamWithANeighbour(.005f), new[] { Vector3.zero, Vector3.zero, Vector3.zero, Vector3.zero },
                LeftUv0, RightUv0, RightUv0, LeftUv0);
            CollectionAssert.AreEqual(new[] { LeftUv2, RightUv2, RightUv2, LeftUv2 }, remap.uv);
            Assert.AreEqual(0, remap.nearestFallbackCount, "the free vertex 5 mm away is another vertex of the model");
            Assert.AreEqual(2, remap.nearestAnyReuseCount);
            Assert.AreEqual(0, remap.unmatchedCount);
        }

        [Test]
        public void AMovedVertexTakesTheUvOfItsSideAtTheNearestPlace()
        {
            var remap = Remap(SeamWithANeighbour(1f), new[] { Vector3.up * .002f, Vector3.up * .002f }, RightUv0, LeftUv0);
            CollectionAssert.AreEqual(new[] { RightUv2, LeftUv2 }, remap.uv);
        }

        [Test]
        public void AVertexRoundedToAnotherPlaceStillTakesTheFreeStoredOne()
        {
            var remap = Remap(SeamWithANeighbour(.0002f), new[] { Vector3.zero, Vector3.zero, Vector3.right * .0003f },
                LeftUv0, RightUv0, new Vector2(5f, 5f));
            CollectionAssert.AreEqual(new[] { LeftUv2, RightUv2, OtherUv2 }, remap.uv);
            Assert.AreEqual(1, remap.nearestFallbackCount);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void TheSidesOfASeamRoundedToAnotherPlaceKeepTheirUvs(bool rightFirst)
        {
            var sides = rightFirst ? new[] { RightUv0, LeftUv0 } : new[] { LeftUv0, RightUv0 };
            var remap = Remap(SeamWithANeighbour(1f), new[] { Vector3.up * .0002f, Vector3.up * .0002f }, sides);
            CollectionAssert.AreEqual(rightFirst ? new[] { RightUv2, LeftUv2 } : new[] { LeftUv2, RightUv2 }, remap.uv);
            Assert.AreEqual(2, remap.nearestFallbackCount);
        }

        // A part of a large mesh moved a little in its file after the UV2 was made: the vertices to look for are many, and
        // the comparisons an import may make are not.
        [Test]
        public void ManyVerticesMovedALittleKeepTheirUvs()
        {
            const int side = 100, moved = 1000;
            var stored = Enumerable.Range(0, side * side).Select(i => new Vector3(i % side, i / side, 0f) * .01f).ToArray();
            var entry = new MeshUv2Entry
            {
                uv2 = stored.Select(LightmapUv).ToArray(),
                vertPositions = stored,
                vertUv0 = stored.Select(v => new Vector2(v.x, v.y)).ToArray(),
            };
            var remap = Remap(entry, stored.Select((v, i) => i < moved ? v + Vector3.forward * .003f : v).ToArray(), entry.vertUv0);
            CollectionAssert.AreEqual(entry.uv2, remap.uv);
            Assert.AreEqual(moved, remap.nearestAnyReuseCount);
        }

        [Test]
        public void WithoutUv0AVertexTheSidecarHasNotTakesTheFirstOfItsPlace()
        {
            var entry = SeamWithANeighbour(.005f);
            entry.vertUv0 = null;
            CollectionAssert.AreEqual(new[] { LeftUv2, RightUv2, LeftUv2 }, Remap(entry, new Vector3[3]).uv);
        }

        [Test]
        public void AnOldEntryPutsItsStoredMeshBackAndIsNamedForTheCheckAfterTheImport()
        {
            var mesh = Own(new Mesh { name = "Old", vertices = new[] { Vector3.up, Vector3.zero, Vector3.right }, triangles = new[] { 1, 0, 2 } });
            var entry = new MeshUv2Entry
            {
                meshName = "Old",
                uv2 = new[] { Vector2.zero, Vector2.up, Vector2.right },
                vertexRemap = new[] { 1, 0, 2 },
                optimizedVertexCount = 3,
                optimizedTriangles = new[] { 0, 1, 2 },
                submeshTriangleCounts = new[] { 3 },
                optimizedPositions = new[] { Vector3.zero, Vector3.up, Vector3.right },
                sourceFingerprint = MeshFingerprint.Compute(mesh),
                targetUvChannel = 1,
            };
            var data = Own(ScriptableObject.CreateInstance<Uv2DataAsset>());
            data.entries.Add(entry);
            var totals = Uv2AssetPostprocessor.ApplyEntries(ModelOf(mesh), data);
            Assert.AreEqual(1, totals.replayed);
            Assert.AreSame(entry, totals.storedMeshes["Old"]);
            CollectionAssert.AreEqual(entry.uv2, mesh.uv2);
            Assert.IsNull(ReplayedMeshCheck.Difference(mesh.vertices, mesh.triangles, entry));
        }
    }
}
