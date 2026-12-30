using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.MeshLab.Tests
{
    // A texture bake of a model with several meshes projects one source onto each: the source's trees are built for the
    // first of them, and every mesh gets what a bake of it alone gives.
    public sealed class RemeshSourceTreesTests
    {
        // Two walls facing each other: seen from outside both are wound inside out, and the probe turns their normals.
        static RemeshSource Walls()
        {
            var positions = new[]
            {
                new Vector3(0f, 0f, 0f), new Vector3(1f, 0f, 0f), new Vector3(1f, 1f, 0f), new Vector3(0f, 1f, 0f),
                new Vector3(0f, 0f, .4f), new Vector3(1f, 0f, .4f), new Vector3(1f, 1f, .4f), new Vector3(0f, 1f, .4f)
            };
            var normals = new Vector3[8];
            for (int i = 0; i < 8; i++) normals[i] = i < 4 ? Vector3.forward : Vector3.back;
            return new RemeshSource
            {
                positions = positions, normals = normals, uv = new Vector2[8], tangents = Tangents(8),
                indices = new[] { 0, 1, 2, 0, 2, 3, 4, 6, 5, 4, 7, 6 }, faceMaterials = new int[4],
                materials = new[]
                {
                    new RemeshSource.Surface
                    {
                        color = new RemeshSource.Map(), normal = new RemeshSource.Map(), metal = new RemeshSource.Map(), ao = new RemeshSource.Map(),
                        emission = new RemeshSource.Map(), tint = new Color(.25f, .5f, .75f), aoStrength = 1f, normalScale = 1f
                    }
                },
                diagonal = Mathf.Sqrt(2.16f)
            };
        }

        static Vector4[] Tangents(int count)
        {
            var tangents = new Vector4[count];
            for (int i = 0; i < count; i++) tangents[i] = new Vector4(1f, 0f, 0f, 1f);
            return tangents;
        }

        static RemeshNative.Geometry Wall(float z, Vector3 normal, int[] indices) => new RemeshNative.Geometry
        {
            positions = new[] { new Vector3(0f, 0f, z), new Vector3(1f, 0f, z), new Vector3(1f, 1f, z), new Vector3(0f, 1f, z) },
            normals = new[] { normal, normal, normal, normal }, tangents = Tangents(4), indices = indices,
            uv = new[] { new Vector2(.1f, .1f), new Vector2(.9f, .1f), new Vector2(.9f, .9f), new Vector2(.1f, .9f) }
        };

        [Test]
        public void TheTreesAreBuiltForTheFirstMeshAndGiveEveryMeshItsOwnAnswer()
        {
            var source = Walls();
            var near = Wall(0f, Vector3.forward, new[] { 0, 1, 2, 0, 2, 3 });
            var far = Wall(.4f, Vector3.back, new[] { 0, 2, 1, 0, 3, 2 });
            var settings = new RemeshSettings { textureResolution = 64, padding = 1, dilationRadius = 0, bakeSamples = 1, bakeSourceAO = true, gpuProjection = false };
            settings.sourceAO.samples = 32;
            var nearAlone = RemeshBaker.Bake(source, near, near.tangents, settings, CancellationToken.None);
            var farAlone = RemeshBaker.Bake(source, far, far.tangents, settings, CancellationToken.None);

            using var trees = new RemeshSourceTrees(source, settings);
            var nearMaps = RemeshBaker.BakeOver(trees, near, near.tangents, settings, CancellationToken.None);
            var bvh = trees.Bvh;
            var normals = trees.FaceNormals;
            Assert.IsNotNull(bvh);
            Assert.AreEqual(-1f, normals[0].z, 1e-5f, "Turned to look outward");
            var turned = (Vector3[])normals.Clone();
            var farMaps = RemeshBaker.BakeOver(trees, far, far.tangents, settings, CancellationToken.None);

            Assert.AreSame(bvh, trees.Bvh, "The second mesh takes the tree the first one made");
            Assert.AreSame(normals, trees.FaceNormals);
            CollectionAssert.AreEqual(turned, normals, "The normals are turned outward once, not again for the next mesh");
            Assert.Greater(nearMaps.covered, 0);
            CollectionAssert.AreEqual(nearAlone.ao, nearMaps.ao);
            CollectionAssert.AreEqual(nearAlone.color, nearMaps.color);
            CollectionAssert.AreEqual(farAlone.ao, farMaps.ao);
            CollectionAssert.AreEqual(farAlone.normal, farMaps.normal);
            Assert.AreEqual(farAlone.facingFilter, farMaps.facingFilter);
        }

        [Test]
        public void TheGpuTreeIsAskedForOnce()
        {
            using var trees = new RemeshSourceTrees(Walls(), new RemeshSettings());
            int asked = 0;
            GpuBvh None() { asked++; return null; }
            Assert.IsNull(trees.Gpu(None));
            Assert.IsNull(trees.Gpu(None));
            Assert.AreEqual(1, asked, "A GPU that cannot hold it is not tried again for every mesh");
        }
    }
}
