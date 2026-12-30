using System.Collections;
using System.IO;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.TestTools;

namespace SashaRX.MeshLab.Tests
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
            Assert.IsTrue(shadows.Blocks(origin, forward, 3f, ~0), "every layer: the first wall");
            Assert.IsTrue(shadows.Blocks(origin, forward, 3f, 1 << 3), "layer 3: the first wall");
            Assert.IsTrue(shadows.Blocks(origin, forward, 3f, 1 << 5), "layer 5: through the first wall onto the second");
            Assert.IsFalse(shadows.Blocks(origin, forward, 1.5f, 1 << 5), "layer 5: the segment ends before the second wall");
            Assert.IsFalse(shadows.Blocks(origin, forward, 3f, 1 << 7), "a layer no caster is on");
            Assert.IsFalse(shadows.Blocks(origin, -forward, 3f, ~0), "away from both walls");
            Assert.IsTrue(shadows.Blocks(origin, forward, float.MaxValue, 1 << 5), "a directional light's endless segment");
        }

        [TestCase(true)] [TestCase(false)]
        public void CastersWithNoLayersAreOnLayerZero(bool native)
        {
            TriangleRays.UseNative = native;
            var shadows = new RemeshBeauty.SceneShadows(TwoWalls(layered: false));
            Assert.IsTrue(shadows.Blocks(Vector3.zero, Vector3.forward, 3f, 1 << 0), "a mask with layer 0");
            Assert.IsFalse(shadows.Blocks(Vector3.zero, Vector3.forward, 3f, 1 << 7), "a mask without layer 0");
            Assert.IsFalse(shadows.Blocks(Vector3.zero, Vector3.forward, .5f, ~0), "the segment ends before the first wall");
        }

        [Test]
        public void AProbeCountsWhereItCanWeighSomethingOnTheModel()
        {
            var model = new Bounds(Vector3.zero, Vector3.one * 2);
            Assert.IsTrue(RemeshBeauty.Reaches(new Bounds(Vector3.zero, Vector3.one * 100), 0, model), "a probe around the model");
            Assert.IsTrue(RemeshBeauty.Reaches(new Bounds(Vector3.right * 2, Vector3.one), 0, model), "its box over the edge");
            Assert.IsFalse(RemeshBeauty.Reaches(new Bounds(Vector3.right * 50, Vector3.one * 10), 1, model), "a room down the street");
            Assert.IsTrue(RemeshBeauty.Reaches(new Bounds(Vector3.right * 50, Vector3.one * 10), 45, model), "its blend band reaches the model");
        }

        [Test]
        public void ASurfaceThatFacesUpIsLitByTheSkyAlone()
        {
            // The sky white in the row at the pole, the ground black in the row at the other, grey between them.
            const int width = 8, height = 4;
            var rows = new[] { 1f, .5f, .5f, 0f }; var pixels = new Color[width * height];
            for (int i = 0; i < pixels.Length; ++i) pixels[i] = new Color(rows[i / width], i % width == 0 ? 1 : 0, 0, 1);
            Assert.AreEqual(1f, RemeshBeauty.SampleEquirect(pixels, width, height, Vector3.up).r, 1e-5f);
            Assert.AreEqual(0f, RemeshBeauty.SampleEquirect(pixels, width, height, Vector3.down).r, 1e-5f);
            Assert.AreEqual(.5f, RemeshBeauty.SampleEquirect(pixels, width, height, Vector3.right).r, 1e-5f);
            // Around the horizon the first and the last column are neighbours: the seam at +X takes half of each.
            Assert.AreEqual(.5f, RemeshBeauty.SampleEquirect(pixels, width, height, Vector3.right).g, 1e-3f);
            Assert.AreEqual(0f, RemeshBeauty.SampleEquirect(pixels, width, height, Vector3.left).g, 1e-3f);
        }

        // Whether the project counts intensities in linear and light temperatures, whether the light has one: what tints it.
        [TestCase(true, true, true, true)] [TestCase(true, true, false, false)] [TestCase(true, false, true, false)]
        [TestCase(false, true, true, false)]
        public void ALightIsAsWarmAndAsBrightAsTheProjectShowsIt(bool linearIntensity, bool temperatures, bool lampHasOne, bool warm)
        {
            bool linear = GraphicsSettings.lightsUseLinearIntensity, temperature = GraphicsSettings.lightsUseColorTemperature;
            var lamp = new GameObject("lamp");
            try {
                var light = lamp.AddComponent<Light>(); light.color = new Color(.5f, .5f, .5f); light.intensity = 2;
                light.colorTemperature = 2700; light.useColorTemperature = lampHasOne;
                GraphicsSettings.lightsUseLinearIntensity = linearIntensity; GraphicsSettings.lightsUseColorTemperature = temperatures;
                // Without linear intensities the intensity scales the colour as it is picked: twice the half is white.
                var expected = linearIntensity ? light.color.linear * 2 : Color.white;
                if (warm) {
                    expected *= Mathf.CorrelatedColorTemperatureToRGB(2700);
                    Assert.Less(expected.b, expected.r * .6f, "a lamp of 2700 K is warm");
                }
                Vector4 difference = expected - RemeshBeauty.LightColor(light); difference.w = 0;
                Assert.Less(difference.magnitude, 1e-4f);
            }
            finally {
                Object.DestroyImmediate(lamp);
                GraphicsSettings.lightsUseLinearIntensity = linear; GraphicsSettings.lightsUseColorTemperature = temperature;
            }
        }

        [Test]
        public void ARoughSurfaceReflectsTheLevelTheGameTakes()
        {
            // Every level holds its own number.
            var probe = new RemeshBeauty.Probe { mips = new Color[RemeshBeauty.ProbeMips][], widths = new int[RemeshBeauty.ProbeMips],
                heights = new int[RemeshBeauty.ProbeMips], mipCount = RemeshBeauty.ProbeMips };
            for (int level = 0; level < probe.mipCount; ++level) {
                probe.widths[level] = 4; probe.heights[level] = 2; probe.mips[level] = new Color[8];
                System.Array.Fill(probe.mips[level], new Color(level, 0, 0));
            }
            // PerceptualRoughnessToMipmapLevel of the shader library: r (1.7 - 0.7 r) times 6.
            foreach (var (roughness, level) in new[] { (0f, 0f), (.5f, 4.05f), (1f, 6f) })
                Assert.AreEqual(level, RemeshBeauty.SampleProbe(probe, Vector3.forward, Vector3.zero, roughness).r, 1e-4f, "roughness " + roughness);
        }

        [Test]
        public void AProbeReflectsAtItsIntensity()
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null) Assert.Ignore("Requires a graphics-enabled Editor");
            var cube = new Cubemap(8, TextureFormat.RGBAFloat, false); var node = new GameObject("probe");
            try {
                var grey = new Color[64]; System.Array.Fill(grey, new Color(.5f, .25f, 2, 1));
                for (int face = 0; face < 6; ++face) cube.SetPixels(grey, (CubemapFace)face);
                cube.Apply();
                var probe = node.AddComponent<ReflectionProbe>(); probe.mode = ReflectionProbeMode.Custom; probe.customBakedTexture = cube;
                foreach (float intensity in new[] { 1f, .5f }) {
                    probe.intensity = intensity;
                    var read = RemeshBeauty.ReadEquirect(cube, probe.textureHDRDecodeValues, 0, 8, 4);
                    Assert.AreEqual(.5f * intensity, read[12].r, 1e-3f); Assert.AreEqual(2 * intensity, read[12].b, 1e-3f);
                }
            }
            finally { Object.DestroyImmediate(node); Object.DestroyImmediate(cube); }
        }

        [Test]
        public void ALightmapHoldsTheSameLightInEveryEncoding()
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null) Assert.Ignore("Requires a graphics-enabled Editor");
            string path = "Assets/MeshLabLightmap_" + System.Guid.NewGuid().ToString("N") + ".exr";
            var plain = new Texture2D(8, 8, TextureFormat.RGBA32, false, true);
            try {
                // The importer stores the light as the active target's Lightmap Encoding says; the bake gets the light back.
                var light = new Color(3, .5f, .125f, 1); var texels = new Color[64]; System.Array.Fill(texels, light);
                File.WriteAllBytes(path, TextureAssets.EncodeExr(texels, 8, 8));
                AssetDatabase.ImportAsset(path);
                var importer = (TextureImporter)AssetImporter.GetAtPath(path);
                importer.textureType = TextureImporterType.Lightmap; importer.textureCompression = TextureImporterCompression.Uncompressed;
                importer.SaveAndReimport();
                var st = new Vector4(1, 1, 0, 0);
                var read = RemeshBeauty.ReadLightmap(AssetDatabase.LoadAssetAtPath<Texture2D>(path), null, st).pixels[27];
                Assert.AreEqual(light.r, read.r, .3f); Assert.AreEqual(light.g, read.g, .06f); Assert.AreEqual(light.b, read.b, .03f);

                // A map that is no Lightmap texture is light as it stands, whatever its alpha.
                if (QualitySettings.activeColorSpace != ColorSpace.Linear) return;
                System.Array.Fill(texels, new Color(.8f, .4f, .2f, .5f)); plain.SetPixels(texels); plain.Apply();
                read = RemeshBeauty.ReadLightmap(plain, null, st).pixels[27];
                Assert.AreEqual(.8f, read.r, .01f); Assert.AreEqual(.2f, read.b, .01f);
            }
            finally { AssetDatabase.DeleteAsset(path); Object.DestroyImmediate(plain); }
        }

        [UnityTest]
        public IEnumerator TheLightReadOverFramesIsTheLightReadAtOnce()
        {
            var root = GameObject.CreatePrimitive(PrimitiveType.Cube);
            var roof = GameObject.CreatePrimitive(PrimitiveType.Cube);
            var sun = new GameObject("sun");
            // Around the scene nothing is reflected, and where there is a card a probe reflects red.
            var mode = RenderSettings.defaultReflectionMode; var custom = RenderSettings.customReflectionTexture;
            Cubemap red = null;
            try {
                RenderSettings.defaultReflectionMode = DefaultReflectionMode.Custom; RenderSettings.customReflectionTexture = null;
                bool card = SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null;
                if (card) {
                    red = new Cubemap(8, TextureFormat.RGBAFloat, false);
                    var texels = new Color[64]; System.Array.Fill(texels, Color.red);
                    for (int face = 0; face < 6; ++face) red.SetPixels(texels, (CubemapFace)face);
                    red.Apply();
                    var probe = sun.AddComponent<ReflectionProbe>(); probe.mode = ReflectionProbeMode.Custom; probe.customBakedTexture = red;
                }
                roof.transform.position = new Vector3(.25f, 2, 0); roof.transform.localScale = new Vector3(.5f, .1f, 2);
                sun.transform.rotation = Quaternion.LookRotation(Vector3.down, Vector3.forward);
                var light = sun.AddComponent<Light>(); light.type = LightType.Directional; light.shadows = LightShadows.Hard;
                var atOnce = new RemeshBeauty(root, 1);
                var read = RemeshBeauty.CaptureAsync(root, 1, default);
                while (!read.IsCompleted) yield return null;
                Assert.IsFalse(read.IsFaulted, read.Exception?.ToString());
                Assert.AreEqual(atOnce.occluderSummary, read.Result.occluderSummary);
                StringAssert.Contains("scene shadow caster(s)", read.Result.occluderSummary);
                foreach (float x in new[] { -.25f, .25f }) {
                    var p = new Vector3(x, .5f, 0);
                    Assert.AreEqual(atOnce.Direct(p, Vector3.up, 0), read.Result.Direct(p, Vector3.up, 0));
                    Assert.AreEqual(x > 0, read.Result.Direct(p, Vector3.up, 0).maxColorComponent < 1e-4f, "The roof shades one half.");
                    var metal = Color.white;
                    Assert.AreEqual(atOnce.Specular(p, Vector3.up, metal, 1, .5f), read.Result.Specular(p, Vector3.up, metal, 1, .5f));
                    Assert.AreEqual(card, read.Result.Specular(p, Vector3.up, metal, 1, .5f).r > .1f);
                }
            }
            finally {
                Object.DestroyImmediate(root); Object.DestroyImmediate(roof); Object.DestroyImmediate(sun);
                if (red) Object.DestroyImmediate(red);
                RenderSettings.defaultReflectionMode = mode; RenderSettings.customReflectionTexture = custom;
            }
        }
    }
}
