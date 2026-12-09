using System.Collections.Generic;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    // Cutout materials: the view passes through their holes on the rays (TriangleAlphaClip through TriangleBvh) and in the
    // rendered views, and a material is read as cutout by its queue, its clip switch or keyword, or its tag.
    public sealed class VisibilityCutoutTests
    {
        // A wall across z = at, x and y within ±half, UV (0,0) at (-half, -half) and (1,1) at (half, half).
        internal static (Vector3[] vertices, Vector2[] uvs, int[] triangles) Wall(float at, float half, float y = 0f)
        {
            var vertices = new[]
            {
                new Vector3(-half, y - half, at), new Vector3(half, y - half, at), new Vector3(half, y + half, at), new Vector3(-half, y + half, at),
            };
            var uvs = new[] { new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(1f, 1f), new Vector2(0f, 1f) };
            return (vertices, uvs, new[] { 0, 2, 1, 0, 3, 2 });
        }

        // A clip giving every triangle the one mask of texels (width × height, rows from the bottom).
        internal static TriangleAlphaClip Clip(int triangles, Vector2[] uvs, byte[] texels, int width, int height, float cutoff = .5f)
        {
            var maskOf = new int[triangles];
            return new TriangleAlphaClip
            {
                maskOf = maskOf, uvs = uvs, texels = texels,
                masks = new[]
                {
                    new TriangleAlphaClip.Mask
                    {
                        width = width, height = height, threshold = TriangleAlphaClip.Threshold(cutoff), scaleOffset = new Vector4(1f, 1f, 0f, 0f),
                    },
                },
            };
        }

        [Test]
        public void ThresholdHolesExactlyTheTexelsUnderTheCutoff()
        {
            Assert.AreEqual(128, TriangleAlphaClip.Threshold(.5f), "127/255 is under .5, 128/255 is not");
            Assert.AreEqual(255, TriangleAlphaClip.Threshold(1f), "only 255 stays at cutoff 1");
            Assert.AreEqual(0, TriangleAlphaClip.Threshold(0f));
            Assert.AreEqual(0, TriangleAlphaClip.Threshold(-1f));
            Assert.AreEqual(256, TriangleAlphaClip.Threshold(1.5f));
            Assert.AreEqual(26, TriangleAlphaClip.Threshold(.1f), "25/255 < .1 ≤ 26/255");
        }

        [Test]
        public void TexelWrapsARepeatingMaskAndClampsAClampedOne()
        {
            var mask = new TriangleAlphaClip.Mask { start = 10, width = 4, height = 2, scaleOffset = new Vector4(1f, 1f, 0f, 0f) };
            var at = new Vector2(1.3f, -.25f);
            var bary = new Vector3(1f, 0f, 0f);
            // u 1.3 → .3 → column 1; v -.25 → .75 → row 1.
            Assert.AreEqual(10 + 1 * 4 + 1, TriangleAlphaClip.Texel(in mask, at, at, at, bary));
            mask.wrapU = mask.wrapV = TriangleAlphaClip.Clamp;
            Assert.AreEqual(10 + 0 * 4 + 3, TriangleAlphaClip.Texel(in mask, at, at, at, bary));
            // Mirror: u 1.3 → .7 → column 2; v -.25 → .25 → row 0. MirrorOnce: u 1.3 → 1 → column 3; v → .25.
            mask.wrapU = mask.wrapV = TriangleAlphaClip.Mirror;
            Assert.AreEqual(10 + 0 * 4 + 2, TriangleAlphaClip.Texel(in mask, at, at, at, bary));
            mask.wrapU = mask.wrapV = TriangleAlphaClip.MirrorOnce;
            Assert.AreEqual(10 + 0 * 4 + 3, TriangleAlphaClip.Texel(in mask, at, at, at, bary));
            // Tiling 2 and an offset of .5: u .3 → 1.1 → .1.
            mask.wrapU = mask.wrapV = TriangleAlphaClip.Repeat;
            mask.scaleOffset = new Vector4(2f, 1f, .5f, 0f);
            var inside = new Vector2(.3f, .1f);
            Assert.AreEqual(10 + 0, TriangleAlphaClip.Texel(in mask, inside, inside, inside, bary));
        }

        [Test]
        public void ALineCrossesAHoleAndStopsOnTheRest()
        {
            var (vertices, uvs, triangles) = Wall(1f, 1f);
            // The left half open, the right half solid.
            var clip = Clip(2, uvs, new byte[] { 0, 255 }, 2, 1);
            var bvh = new TriangleBvh(vertices, triangles) { Clip = clip };
            Assert.IsFalse(bvh.Occluded(new Vector3(-.5f, 0f, 0f), Vector3.forward, 5f), "through the hole");
            Assert.IsTrue(bvh.Occluded(new Vector3(.5f, 0f, 0f), Vector3.forward, 5f), "on the solid half");

            // The same with the recent blockers tried first: a blocker's hole is no hit either.
            var recent = new[] { 0, 1, -1, -1 };
            long hits = 0;
            Assert.IsFalse(bvh.Occluded(new Vector3(-.5f, .1f, 0f), Vector3.forward, 5f, recent, ref hits));
            Assert.AreEqual(0, hits);
            Assert.IsTrue(bvh.Occluded(new Vector3(.5f, .1f, 0f), Vector3.forward, 5f, recent, ref hits));

            bvh.Clip = null;
            Assert.IsTrue(bvh.Occluded(new Vector3(-.5f, 0f, 0f), Vector3.forward, 5f), "without the clip the wall is solid");
        }

        [Test]
        public void ATriangleWithoutAMaskStaysSolid()
        {
            var (vertices, uvs, triangles) = Wall(1f, 1f);
            var clip = Clip(2, uvs, new byte[] { 0 }, 1, 1);
            clip.maskOf[0] = clip.maskOf[1] = -1;
            var bvh = new TriangleBvh(vertices, triangles) { Clip = clip };
            Assert.IsTrue(bvh.Occluded(new Vector3(-.5f, 0f, 0f), Vector3.forward, 5f));
        }

        // A wall between the eye and a panel: the panel is seen through a hole in the middle of the wall's mask, not
        // through a solid mask.
        internal static VisibilityScene WallWithHole(bool hole)
        {
            var (wall, wallUvs, wallTriangles) = Wall(10f, 20f, 1.7f);
            var vertices = new List<Vector3>(wall);
            var uvs = new List<Vector2>(wallUvs);
            var occluders = new List<int>(wallTriangles);
            var panel = new[] { new Vector3(-.5f, 1.2f, 15f), new Vector3(.5f, 1.2f, 15f), new Vector3(.5f, 2.2f, 15f), new Vector3(-.5f, 2.2f, 15f) };
            int first = vertices.Count;
            vertices.AddRange(panel);
            uvs.AddRange(new Vector2[4]);
            // Wound to face the eye (its normal along -z).
            var panelTriangles = new[] { first, first + 2, first + 1, first, first + 3, first + 2 };
            occluders.AddRange(panelTriangles);
            var texels = new byte[9];
            for (int i = 0; i < 9; i++) texels[i] = 255;
            if (hole) texels[4] = 0;
            var clip = Clip(4, uvs.ToArray(), texels, 3, 3);
            clip.maskOf[2] = clip.maskOf[3] = -1;
            var scene = new VisibilityScene
            {
                vertices = vertices.ToArray(), occluders = occluders.ToArray(), clip = clip,
                ground = new[] { Vector3.zero }, spacingUsed = 3f,
            };
            scene.targets.Add(new VisibilityTarget
            {
                name = "panel", path = "panel", triangles = panelTriangles, triangleCount = 2,
                bounds = new Bounds(new Vector3(0f, 1.7f, 15f), new Vector3(1f, 1f, .01f)), renderers = new Renderer[0],
                vertexStart = first, vertexEnd = first + 4,
            });
            return scene;
        }

        static VisibilitySettings NoJump() => new VisibilitySettings { crouchEyeHeight = 0f, jumpHeight = 0f, render = false };

        [Test]
        public void APanelBehindACutoutWallIsSeenThroughItsHoleOnly()
        {
            // On Embree where the meshlab-rays plugin loads, and on the managed tree: both open the hole alike.
            bool native = TriangleRays.UseNative;
            try
            {
                foreach (bool useNative in new[] { true, false })
                {
                    TriangleRays.UseNative = useNative;
                    var through = VisibilityAnalysis.Run(WallWithHole(true), NoJump(), new VisibilityProgress(), CancellationToken.None)[0];
                    Assert.AreEqual(VisibilityState.Visible, through.state, "native " + useNative);
                    var solid = VisibilityAnalysis.Run(WallWithHole(false), NoJump(), new VisibilityProgress(), CancellationToken.None)[0];
                    Assert.AreEqual(VisibilityState.Hidden, solid.state, "native " + useNative);
                }
            }
            finally { TriangleRays.UseNative = native; }
        }

        [Test]
        public void EmbreeOpensTheHolesAsTheManagedTreeDoes()
        {
            if (!TriangleRays.NativeAvailable) Assert.Ignore("The meshlab-rays plugin is not in this package.");
            var (vertices, uvs, triangles) = Wall(1f, 1f);
            // A 4 × 4 mask with scattered holes, tiled twice and offset, Mirror on one axis: every part of Texel is used.
            var texels = new byte[16];
            for (int i = 0; i < texels.Length; i++) texels[i] = (byte)(i % 3 == 0 ? 10 : 240);
            var clip = Clip(2, uvs, texels, 4, 4);
            clip.masks[0].scaleOffset = new Vector4(2f, 1.5f, .25f, -.1f);
            clip.masks[0].wrapV = TriangleAlphaClip.Mirror;
            var managed = new TriangleBvh(vertices, triangles) { Clip = clip };
            using var rays = TriangleRays.Build(vertices, triangles, clip);
            Assert.IsTrue(rays.Native);
            var rnd = new System.Random(17);
            int open = 0;
            for (int i = 0; i < 4000; i++)
            {
                var from = new Vector3((float)rnd.NextDouble() * 2.2f - 1.1f, (float)rnd.NextDouble() * 2.2f - 1.1f, -1f);
                bool m = managed.Occluded(from, Vector3.forward, 5f);
                if (!m) open++;
                Assert.AreEqual(m, rays.Occluded(from, Vector3.forward, 5f), $"line from {from}");
            }
            Assert.Greater(open, 400, "the holes let lines through");
        }

        [Test]
        public void WithoutAClipKeywordTheAlphaTestQueueOrTheCutoutTagMakeAMaterialCutout()
        {
            var shader = Shader.Find("Hidden/MeshLab/VisibilityId");
            Assert.IsNotNull(shader);
            var materials = new List<Material>();
            try
            {
                Material Make()
                {
                    var m = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
                    materials.Add(m);
                    return m;
                }
                var opaque = Make();
                Assert.IsFalse(VisibilityCutout.IsCutout(opaque), "an opaque material");
                var queued = Make();
                queued.renderQueue = 2450;
                Assert.IsTrue(VisibilityCutout.IsCutout(queued), "the alpha-test queue");
                var tagged = Make();
                tagged.SetOverrideTag("RenderType", "TransparentCutout");
                Assert.IsTrue(VisibilityCutout.IsCutout(tagged), "the TransparentCutout tag");
                var transparent = Make();
                transparent.renderQueue = 3000;
                Assert.IsFalse(VisibilityCutout.IsCutout(transparent), "a transparent material");
            }
            finally
            {
                foreach (var m in materials) Object.DestroyImmediate(m);
            }
        }

        // A shader that declares the clip keyword (as the built-in Standard, URP Lit or a custom shader with an inspector that
        // sets it) clips with the keyword on, whatever its queue.
        [Test]
        public void TheClipKeywordMakesAMaterialCutoutInTheOpaqueQueue()
        {
            var shader = Shader.Find("Standard");
            if (shader == null) Assert.Ignore("The built-in Standard shader is not in this editor.");
            var material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            try
            {
                Assert.IsFalse(VisibilityCutout.IsCutout(material), "opaque");
                material.EnableKeyword("_ALPHATEST_ON");
                Assert.IsTrue(VisibilityCutout.IsCutout(material), "the keyword in the opaque queue");
            }
            finally { Object.DestroyImmediate(material); }
        }

        static Material Master()
        {
            var shader = Shader.Find("Hidden/MeshLab/Tests/VisibilityCutoutMaster");
            Assert.IsNotNull(shader, "the test shader laid out as Environment Master");
            return new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
        }

        // Environment Master clips by its keyword in the opaque queue; its _AlphaClip switch left at 1 clips nothing.
        [Test]
        public void AMasterMaterialIsCutoutByItsKeywordNotItsSwitch()
        {
            var material = Master();
            try
            {
                material.SetFloat("_AlphaClip", 1f);
                Assert.IsFalse(VisibilityCutout.IsCutout(material), "the switch without the keyword");
                material.EnableKeyword("_ALPHATEST_ON");
                Assert.IsTrue(VisibilityCutout.IsCutout(material), "the keyword");
                material.SetFloat("_AlphaClipThreshold", .7f);
                Assert.AreEqual(.7f, VisibilityCutout.Cutoff(material), 1e-6f);
            }
            finally { Object.DestroyImmediate(material); }
        }

        // uv0 × (global.xy × base.xy) + (base.zw + global.zw), as Environment Master samples _MainTex; its stale _MainTex_ST
        // is not read.
        [Test]
        public void AMasterMaterialsTilingComesFromItsTwoVectors()
        {
            var material = Master();
            try
            {
                material.SetVector("_GlobalUVTilingOffset", new Vector4(2f, 3f, .1f, .2f));
                material.SetVector("_BaseLayerUVTilingOffset", new Vector4(4f, .5f, .3f, .4f));
                material.SetTextureScale("_MainTex", new Vector2(9f, 9f));
                var tiling = VisibilityCutout.Tiling(material, "_MainTex");
                Assert.AreEqual(8f, tiling.x, 1e-6f);
                Assert.AreEqual(1.5f, tiling.y, 1e-6f);
                Assert.AreEqual(.4f, tiling.z, 1e-6f);
                Assert.AreEqual(.6f, tiling.w, 1e-6f);
            }
            finally { Object.DestroyImmediate(material); }
        }

        // The albedo map off leaves the tint's alpha; the alpha used as AO clips nothing.
        [Test]
        public void AMasterMaterialsSwitchesChooseWhereItsAlphaComesFrom()
        {
            var material = Master();
            var texture = new Texture2D(2, 1, TextureFormat.RGBA32, false, true) { hideFlags = HideFlags.HideAndDontSave };
            try
            {
                texture.SetPixels32(new[] { new Color32(0, 0, 0, 0), new Color32(0, 0, 0, 255) });
                texture.Apply();
                material.EnableKeyword("_ALPHATEST_ON");
                material.SetTexture("_MainTex", texture);
                Assert.AreEqual(0, new VisibilityCutout().Mask(material), "the texture's mask");

                material.SetFloat("_UseAlbedoAlphaAsAOMobileOnly", 1f);
                Assert.AreEqual(VisibilityCutout.Solid, new VisibilityCutout().Mask(material), "the alpha is the AO");
                material.SetFloat("_UseAlbedoAlphaAsAOMobileOnly", 0f);

                material.SetFloat("_UseBaseLayerAlbedoMap", 0f);
                Assert.AreEqual(VisibilityCutout.Solid, new VisibilityCutout().Mask(material), "no map, the tint's alpha 1");
                material.SetColor("_BaseLayerTint", new Color(1f, 1f, 1f, .5f));
                Assert.AreEqual(VisibilityCutout.Solid, new VisibilityCutout().Mask(material), "no map, the tint's alpha at the cutoff stays");
                material.SetColor("_BaseLayerTint", new Color(1f, 1f, 1f, .2f));
                Assert.AreEqual(VisibilityCutout.Clear, new VisibilityCutout().Mask(material), "no map, the tint's alpha .2");
            }
            finally
            {
                Object.DestroyImmediate(material);
                Object.DestroyImmediate(texture);
            }
        }

        [Test]
        public void ACutoutMaterialsMaskIsItsTexturesAlphaAndCutoff()
        {
            var shader = Shader.Find("Unlit/Transparent Cutout");
            if (shader == null) Assert.Ignore("The built-in Unlit/Transparent Cutout shader is not in this editor.");
            var texture = new Texture2D(4, 1, TextureFormat.RGBA32, false, true) { filterMode = FilterMode.Point, hideFlags = HideFlags.HideAndDontSave };
            texture.SetPixels32(new[] { new Color32(255, 255, 255, 0), new Color32(255, 255, 255, 60), new Color32(255, 255, 255, 200), new Color32(255, 255, 255, 255) });
            texture.Apply();
            var material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            try
            {
                material.mainTexture = texture;
                material.SetFloat("_Cutoff", .3f);
                material.mainTextureScale = new Vector2(2f, 1f);
                Assert.IsTrue(VisibilityCutout.IsCutout(material));
                var cutout = new VisibilityCutout();
                int mask = cutout.Mask(material);
                Assert.AreEqual(0, mask);
                Assert.AreEqual(mask, cutout.Mask(material), "read once");
                var clip = cutout.Clip(new[] { mask }, new Vector2[3]);
                var read = clip.masks[mask];
                Assert.AreEqual(4, read.width);
                Assert.AreEqual(1, read.height);
                Assert.AreEqual(TriangleAlphaClip.Threshold(.3f), read.threshold);
                Assert.AreEqual(new Vector4(2f, 1f, 0f, 0f), read.scaleOffset);
                CollectionAssert.AreEqual(new byte[] { 0, 60, 200, 255 }, clip.texels);
            }
            finally
            {
                Object.DestroyImmediate(material);
                Object.DestroyImmediate(texture);
            }
        }

        [Test]
        public void ACutoutMaterialWithoutATextureIsClearUnderItsCutoffAndSolidAbove()
        {
            var shader = Shader.Find("Unlit/Transparent Cutout");
            if (shader == null) Assert.Ignore("The built-in Unlit/Transparent Cutout shader is not in this editor.");
            var material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            try
            {
                material.mainTexture = null;
                material.SetFloat("_Cutoff", .5f);
                Assert.AreEqual(VisibilityCutout.Solid, new VisibilityCutout().Mask(material), "no texture, alpha 1");
                material.SetFloat("_Cutoff", 1.5f);
                Assert.AreEqual(VisibilityCutout.Clear, new VisibilityCutout().Mask(material), "nothing reaches the cutoff");
            }
            finally { Object.DestroyImmediate(material); }
        }
    }

    // The rendered views draw a cutout wall with its holes.
    public sealed class VisibilityCutoutRasterTests
    {
        [SetUp]
        public void RequireGraphicsDevice()
        {
            if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null)
                Assert.Ignore("Requires a graphics device; run without -nographics.");
        }

        static int[] Shown(VisibilityScene scene)
        {
            var settings = new VisibilitySettings { renderSize = 128 };
            var eyes = new[] { new Vector3(0f, 1.7f, 0f) };
            using (var raster = VisibilityRaster.TryCreate(scene, eyes, settings, new VisibilityProgress(), out string why))
            {
                Assert.IsNotNull(raster, why);
                while (!raster.Step(.05)) { }
                return raster.Result().eyes[0];
            }
        }

        [Test]
        public void TheViewsShowAPanelThroughTheWallsHoleOnly()
        {
            var through = VisibilityCutoutTests.WallWithHole(true);
            var solid = VisibilityCutoutTests.WallWithHole(false);
            Assert.IsNotNull(Shown(through), "the hole shows the panel");
            Assert.IsNull(Shown(solid), "the solid mask hides it");
        }
    }
}
