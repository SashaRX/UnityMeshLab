// ReplayedMeshCheckTests.cs — the check after an import: which meshes it reads, and what it finds changed.
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public sealed class ReplayedMeshCheckTests
    {
        const string Path = "Assets/MeshLabReplayedMeshCheck/Crate.fbx";

        static MeshUv2Entry WithItsMesh() => new MeshUv2Entry
        {
            meshName = "Crate",
            optimizedVertexCount = 4,
            optimizedPositions = new[] { Vector3.zero, Vector3.right, Vector3.up, Vector3.forward },
            optimizedTriangles = new[] { 0, 1, 2, 0, 2, 3 },
        };

        [TearDown]
        public void ForgetTheModel() => ReplayedMeshCheck.AfterImport(Path, null);

        [Test]
        public void OnlyAnEntryThatKeepsItsVerticesHasAMeshToCompareWith()
        {
            Assert.IsTrue(Uv2AssetPostprocessor.HasGroundTruth(WithItsMesh()));
            Assert.IsFalse(Uv2AssetPostprocessor.HasGroundTruth(new MeshUv2Entry()));
            Assert.IsFalse(Uv2AssetPostprocessor.HasGroundTruth(new MeshUv2Entry { optimizedPositions = new Vector3[0] }),
                "as Unity reads back the array an entry of today leaves out");
            var cut = WithItsMesh();
            cut.optimizedVertexCount = 5;
            Assert.IsFalse(Uv2AssetPostprocessor.HasGroundTruth(cut));
        }

        [Test]
        public void AMeshAsStoredHasNoDifferenceAndAChangedOneIsNamedInNumbers()
        {
            var stored = WithItsMesh();
            var positions = (Vector3[])stored.optimizedPositions.Clone();
            var triangles = (int[])stored.optimizedTriangles.Clone();
            Assert.IsNull(ReplayedMeshCheck.Difference(positions, triangles, stored));

            positions[1] += Vector3.up * .5f;
            positions[3] += Vector3.up * 2f;
            StringAssert.Contains("posMismatch=2", ReplayedMeshCheck.Difference(positions, triangles, stored));
            StringAssert.Contains("@3)", ReplayedMeshCheck.Difference(positions, triangles, stored), "the vertex that went farthest");

            triangles[4] = 1;
            StringAssert.Contains("triMismatch=1", ReplayedMeshCheck.Difference(stored.optimizedPositions, triangles, stored));
            StringAssert.Contains("verts=3(exp=4), tris=3(exp=6)",
                ReplayedMeshCheck.Difference(new[] { Vector3.zero, Vector3.right, Vector3.up }, new[] { 0, 1, 2 }, stored));
        }

        [Test]
        public void AModelWithNoStoredMeshIsNotReadAndANewImportTakesTheOldOnesPlace()
        {
            ReplayedMeshCheck.AfterImport(Path, null);
            Assert.IsFalse(ReplayedMeshCheck.Waits(Path));
            ReplayedMeshCheck.AfterImport(Path, new Dictionary<string, MeshUv2Entry> { ["Crate"] = WithItsMesh() });
            Assert.IsTrue(ReplayedMeshCheck.Waits(Path));
            ReplayedMeshCheck.AfterImport(Path, new Dictionary<string, MeshUv2Entry>());
            Assert.IsFalse(ReplayedMeshCheck.Waits(Path), "the last import has nothing to compare with");
        }
    }
}
