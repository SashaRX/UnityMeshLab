using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    /// <summary>
    /// A mesh xatlas cannot take never reaches the library: read as a triangle per three vertices, one without
    /// triangles made it write past its own buffers, which ended Unity.
    /// </summary>
    public sealed class RepackInputTests
    {
        int nativeCalls;

        [SetUp]
        public void SetUp() => nativeCalls = 0;

        // A library that takes every mesh and packs nothing, counting what reaches it.
        XatlasNative.Api Counting() => new XatlasNative.Api
        {
            create = () => nativeCalls++,
            destroy = () => nativeCalls++,
            addUvMesh = (uv, vertices, indices, indexCount, materials, faces) => { nativeCalls++; return 0; },
        };

        static XatlasRepack.PackMesh Triangle(string name, bool withUv = true, bool withTriangles = true) => new XatlasRepack.PackMesh
        {
            name = name,
            positions = new[] { Vector3.zero, Vector3.right, Vector3.up },
            uv0 = withUv ? new[] { Vector2.zero, Vector2.right, Vector2.up } : new Vector2[0],
            tris = withTriangles ? new[] { 0, 1, 2 } : new int[0],
        };

        [TestCase(true, false, "has no triangles")]
        [TestCase(false, true, "has no UV0")]
        public void AnAtlasWithAMeshThatCannotBePackedIsRefusedForAllItsMeshes(bool withUv, bool withTriangles, string why)
        {
            using (XatlasNative.UseForTests(Counting()))
            {
                var results = XatlasRepack.PackMeshes(new[] { Triangle("Body"), Triangle("Empty", withUv, withTriangles) },
                    RepackOptions.Default, interactive: false, jointDensity: true).GetAwaiter().GetResult();
                Assert.AreEqual(0, nativeCalls, "the library is not called");
                Assert.AreEqual(2, results.Length);
                foreach (var result in results)
                {
                    Assert.IsFalse(result.ok);
                    StringAssert.Contains($"'Empty' {why}", result.error, "every mesh of the atlas says which one is at fault");
                }
                Assert.IsTrue(XatlasRepack.TryAcquireNativeSession(), "and no session is held");
                XatlasRepack.ReleaseNativeSession();
            }
        }

        [Test]
        public void AMeshWithoutTrianglesIsRefusedOnItsOwn()
        {
            var mesh = new Mesh { name = "Empty", vertices = new[] { Vector3.zero, Vector3.right, Vector3.up } };
            mesh.uv = new[] { Vector2.zero, Vector2.right, Vector2.up };
            try
            {
                using (XatlasNative.UseForTests(Counting()))
                {
                    var result = XatlasRepack.RepackSingle(mesh, RepackOptions.Default);
                    Assert.IsFalse(result.ok);
                    StringAssert.Contains("'Empty' has no triangles", result.error);
                    Assert.AreEqual(0, nativeCalls, "the library is not called");
                }
            }
            finally { Object.DestroyImmediate(mesh); }
        }

        [Test]
        public void AMissingMeshIsNamedByItsPlaceInTheAtlas()
        {
            foreach (var result in XatlasRepack.RepackMulti(new Mesh[] { null, null }, RepackOptions.Default))
                StringAssert.Contains("mesh 0 of the atlas is missing", result.error);
        }

        [Test]
        public void AnAtlasOfNoMeshesHasNoResults()
            => Assert.IsEmpty(XatlasRepack.RepackMulti(new Mesh[0], RepackOptions.Default));
    }
}
