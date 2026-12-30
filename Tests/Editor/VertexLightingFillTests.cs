// VertexLightingFillTests.cs — the Lighting fill of the vertex colour stack: the model's IVertexLighting read
// for the layer's parts, times its exposure, alpha 1; black where no lighting was captured. Pure data.

using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.MeshLab.Tests
{
    public class VertexLightingFillTests
    {
        const float Eps = 1e-4f;

        sealed class FakeLighting : IVertexLighting
        {
            public VertexLightParts asked;
            public Color[] Light(VertexPaintMesh mesh, VertexLightParts parts)
            {
                asked = parts;
                var result = new Color[mesh.VertexCount];
                for (int i = 0; i < result.Length; i++) result[i] = new Color(0.25f * (i + 1), 0.5f, 2f, 0.3f);
                return result;
            }
        }

        static VertexPaintMesh Triangle()
            => new VertexPaintMesh
            {
                positions = new[] { Vector3.zero, Vector3.right, Vector3.up },
                normals = new[] { Vector3.back, Vector3.back, Vector3.back },
                submeshTriangles = new[] { new[] { 0, 2, 1 } },
            };

        static VertexColorStack LightingStack(VertexLightParts parts, float exposure)
            => new VertexColorStack
            {
                baseColor = Color.black, matchLods = false,
                layers = new List<VertexColorLayer>
                {
                    new VertexColorLayer { source = VertexColorSourceKind.Lighting, lightParts = parts, lightExposure = exposure },
                },
            };

        [Test]
        public void TheFillIsTheModelsLightTimesTheExposureWithAlphaOne()
        {
            var fake = new FakeLighting();
            var model = new VertexPaintModel(new[] { Triangle() }) { lighting = fake };
            var colors = VertexColorStackEval.Evaluate(LightingStack(VertexLightParts.Direct | VertexLightParts.Lightmap, 2f), model)[0];
            Assert.AreEqual(VertexLightParts.Direct | VertexLightParts.Lightmap, fake.asked);
            Assert.AreEqual(0.5f, colors[0].r, Eps);
            Assert.AreEqual(1f, colors[0].g, Eps);
            Assert.AreEqual(1f, colors[0].b, Eps, "Normal blend clamps to 1 (the light itself may pass it).");
            Assert.AreEqual(1f, colors[2].a, Eps);
            Assert.AreEqual(1.5f > 1f ? 1f : 1.5f, colors[2].r, Eps);
        }

        [Test]
        public void WithoutCapturedLightingTheFillIsBlack()
        {
            var colors = VertexColorStackEval.Evaluate(LightingStack(VertexLightParts.Direct, 1f), new VertexPaintModel(new[] { Triangle() }))[0];
            foreach (var c in colors)
            {
                Assert.AreEqual(0f, c.r, Eps);
                Assert.AreEqual(1f, c.a, Eps);
            }
        }

        [Test]
        public void NeedsLightingOnlyForAnEnabledLightingLayer()
        {
            var stack = LightingStack(VertexLightParts.Ambient, 1f);
            Assert.IsTrue(stack.NeedsLighting);
            stack.layers[0].enabled = false;
            Assert.IsFalse(stack.NeedsLighting);
            Assert.IsFalse(VertexColorStack.Solid(Color.red).NeedsLighting);
        }

        // What the scene is read for: the lightmaps are not read back for a stack that adds none up.
        [Test]
        public void TheLightPartsAreThoseOfTheEnabledLightingLayers()
        {
            var stack = LightingStack(VertexLightParts.Direct, 1f);
            stack.layers.Add(new VertexColorLayer { source = VertexColorSourceKind.Lighting, lightParts = VertexLightParts.Ambient });
            stack.layers.Add(new VertexColorLayer { source = VertexColorSourceKind.Solid, lightParts = VertexLightParts.Probes });
            stack.layers.Add(new VertexColorLayer { source = VertexColorSourceKind.Lighting, lightParts = VertexLightParts.Lightmap, enabled = false });
            Assert.AreEqual(VertexLightParts.Direct | VertexLightParts.Ambient, stack.LightParts);
            stack.layers[3].enabled = true;
            Assert.AreEqual(VertexLightParts.Direct | VertexLightParts.Ambient | VertexLightParts.Lightmap, stack.LightParts);
            Assert.AreEqual(VertexLightParts.None, VertexColorStack.Solid(Color.red).LightParts);
        }

        // The first variant that needs the light reads it for the whole batch.
        [Test]
        public void ABatchOfVariantsReadsThePartsOfAllOfThem()
        {
            var batch = new VariantExportPipeline.BatchLighting(new[]
            {
                new VariantExportPipeline.Variant { suffix = "_A", stack = LightingStack(VertexLightParts.Direct, 1f) },
                new VariantExportPipeline.Variant { suffix = "_B", color = Color.red },
                new VariantExportPipeline.Variant { suffix = "_C", stack = LightingStack(VertexLightParts.Lightmap, 1f) },
            });
            Assert.AreEqual(VertexLightParts.Direct | VertexLightParts.Lightmap, batch.parts);
        }
    }
}
