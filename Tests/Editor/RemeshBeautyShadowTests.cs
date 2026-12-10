using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    // The scene's shadow casters of a beauty bake: a light's culling mask passes through the casters on the layers it
    // leaves out, on the plugin's tree and on the managed one alike.
    public class RemeshBeautyShadowTests
    {
        bool wasNative;

        [SetUp] public void Remember() => wasNative = TriangleRays.UseNative;
        [TearDown] public void Restore() => TriangleRays.UseNative = wasNative;

        // Two walls across +Z: at z = 1 on layer 3 (renderer 0), at z = 2 on layer 5 (renderer 1).
        static RemeshSource TwoWalls(bool layered = true)
        {
            var positions = new Vector3[8];
            for (int w = 0; w < 2; w++)
            {
                float z = w + 1;
                positions[w * 4] = new Vector3(-1, -1, z); positions[w * 4 + 1] = new Vector3(1, -1, z);
                positions[w * 4 + 2] = new Vector3(1, 1, z); positions[w * 4 + 3] = new Vector3(-1, 1, z);
            }
            var source = new RemeshSource
            {
                positions = positions,
                indices = new[] { 0, 1, 2, 0, 2, 3, 4, 5, 6, 4, 6, 7 },
            };
            if (layered)
            {
                source.vertexRenderer = new[] { 0, 0, 0, 0, 1, 1, 1, 1 };
                source.rendererLayer = new[] { 3, 5 };
            }
            return source;
        }

        [TestCase(true)] [TestCase(false)]
        public void ALightsMaskPassesThroughTheCastersItLeavesOut(bool native)
        {
            TriangleRays.UseNative = native;
            var shadows = new RemeshBeauty.SceneShadows(TwoWalls());
            Vector3 origin = Vector3.zero, forward = Vector3.forward;
            Assert.IsTrue(shadows.Occluded(origin, forward, 3f, ~0), "every layer: the first wall");
            Assert.IsTrue(shadows.Occluded(origin, forward, 3f, 1 << 3), "layer 3: the first wall");
            Assert.IsTrue(shadows.Occluded(origin, forward, 3f, 1 << 5), "layer 5: through the first wall onto the second");
            Assert.IsFalse(shadows.Occluded(origin, forward, 1.5f, 1 << 5), "layer 5: the segment ends before the second wall");
            Assert.IsFalse(shadows.Occluded(origin, forward, 3f, 1 << 7), "a layer no caster is on");
            Assert.IsFalse(shadows.Occluded(origin, -forward, 3f, ~0), "away from both walls");
            Assert.IsTrue(shadows.Occluded(origin, forward, float.MaxValue, 1 << 5), "a directional light's endless segment");
        }

        [TestCase(true)] [TestCase(false)]
        public void CastersWithNoLayersAreOnLayerZero(bool native)
        {
            TriangleRays.UseNative = native;
            var shadows = new RemeshBeauty.SceneShadows(TwoWalls(layered: false));
            Assert.IsTrue(shadows.Occluded(Vector3.zero, Vector3.forward, 3f, 1 << 0), "a mask with layer 0");
            Assert.IsFalse(shadows.Occluded(Vector3.zero, Vector3.forward, 3f, 1 << 7), "a mask without layer 0");
            Assert.IsFalse(shadows.Occluded(Vector3.zero, Vector3.forward, .5f, ~0), "the segment ends before the first wall");
        }
    }
}
