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
                    // A pass through the managed tree where Embree was asked would pass this test twice on one path:
                    // the run says which path it took, and it is the one asked wherever the plugin ships.
                    bool embree = useNative && PluginShips;
                    var throughProgress = new VisibilityProgress();
                    var through = VisibilityAnalysis.Run(WallWithHole(true), NoJump(), throughProgress, CancellationToken.None)[0];
                    Assert.AreEqual(embree, throughProgress.embreeOn, "native " + useNative + ": the path the run took");
                    Assert.AreEqual(VisibilityState.Visible, through.state, "native " + useNative);
                    var solidProgress = new VisibilityProgress();
                    var solid = VisibilityAnalysis.Run(WallWithHole(false), NoJump(), solidProgress, CancellationToken.None)[0];
                    Assert.AreEqual(embree, solidProgress.embreeOn, "native " + useNative + ": the path the run took");
                    Assert.AreEqual(VisibilityState.Hidden, solid.state, "native " + useNative);
                }
            }
            finally { TriangleRays.UseNative = native; }
        }

        [Test]
        public void EmbreeOpensTheHolesAsTheManagedTreeDoes()
        {
            RequireEmbree();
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

        // The editors the meshlab-rays plugin ships for (Windows, Linux): there a missing plugin is a failure, not a pass
        // on the managed tree. Elsewhere (macOS) Embree is not expected.
        static bool PluginShips =>
            Application.platform == RuntimePlatform.WindowsEditor || Application.platform == RuntimePlatform.LinuxEditor;

        internal static void RequireEmbree()
        {
            if (!PluginShips) Assert.Ignore("meshlab-rays ships for Windows and Linux only; " + Application.platform + " runs the managed tree.");
            Assert.IsTrue(TriangleRays.NativeAvailable,
                "meshlab-rays does not load on " + Application.platform + " (missing, or another ABI): " +
                "every Embree answer would come from the managed tree.");
        }

        // A cutout wall with many holes over a row of panels: some seen through holes, some behind solid texels, some in part.
        internal static VisibilityScene ScreenOfHoles(int seed)
        {
            var (wall, wallUvs, wallTriangles) = Wall(10f, 20f, 1.7f);
            var vertices = new List<Vector3>(wall);
            var uvs = new List<Vector2>(wallUvs);
            var occluders = new List<int>(wallTriangles);
            var rnd = new System.Random(seed);
            const int side = 16;
            var texels = new byte[side * side];
            for (int i = 0; i < texels.Length; i++) texels[i] = (byte)(rnd.NextDouble() < .3 ? 0 : 255);
            var panels = new List<(int first, int[] triangles)>();
            for (int i = 0; i < 9; i++)
            {
                float x = -6f + 1.5f * i, y = .8f + .3f * (i % 4);
                int first = vertices.Count;
                vertices.AddRange(new[] { new Vector3(x - .4f, y, 14f), new Vector3(x + .4f, y, 14f), new Vector3(x + .4f, y + .8f, 14f), new Vector3(x - .4f, y + .8f, 14f) });
                uvs.AddRange(new Vector2[4]);
                var triangles = new[] { first, first + 2, first + 1, first, first + 3, first + 2 };
                occluders.AddRange(triangles);
                panels.Add((first, triangles));
            }
            var clip = Clip(occluders.Count / 3, uvs.ToArray(), texels, side, side);
            for (int t = 2; t < clip.maskOf.Length; t++) clip.maskOf[t] = -1;
            var scene = new VisibilityScene
            {
                vertices = vertices.ToArray(), occluders = occluders.ToArray(), clip = clip,
                ground = new[] { new Vector3(-1f, 0f, 0f), new Vector3(1f, 0f, 0f), new Vector3(0f, 0f, 2f) }, spacingUsed = 2f,
            };
            for (int i = 0; i < panels.Count; i++)
            {
                var (first, triangles) = panels[i];
                var centre = (vertices[first] + vertices[first + 2]) * .5f;
                scene.targets.Add(new VisibilityTarget
                {
                    name = "panel " + i, path = "panel " + i, triangles = triangles, triangleCount = 2,
                    bounds = new Bounds(centre, new Vector3(.8f, .8f, .01f)), renderers = new Renderer[0],
                    vertexStart = first, vertexEnd = first + 4,
                });
            }
            return scene;
        }

        static (List<VisibilityResult> results, VisibilityProgress progress) RunOn(VisibilityRayBench.RayPath path, VisibilityScene scene)
        {
            using (VisibilityRayBench.Use(path))
            {
                var progress = new VisibilityProgress();
                var results = VisibilityAnalysis.Run(scene, NoJump(), progress, CancellationToken.None);
                Assert.IsNull(VisibilityRayBench.Invalid(path, progress), path + " ran another path");
                return (results, progress);
            }
        }

        [Test]
        public void EmbreeAndBurstSeeThroughTheSameHoles()
        {
            RequireEmbree();
            using var compiler = VisibilityRayAcceleration.beginTestScope?.Invoke();
            VisibilityBurstRaysTests.RequireCompiledBurst();
            foreach (int seed in new[] { 3, 11, 29 })
            {
                var (embree, embreeProgress) = RunOn(VisibilityRayBench.RayPath.Embree, ScreenOfHoles(seed));
                var (burst, burstProgress) = RunOn(VisibilityRayBench.RayPath.Burst, ScreenOfHoles(seed));
                Assert.IsTrue(embreeProgress.embreeOn && !embreeProgress.burstOn, "Embree run in Embree");
                Assert.IsTrue(!burstProgress.embreeOn && burstProgress.burstOn && burstProgress.burstObjects > 0, "Burst run compiled");
                Assert.AreEqual(embree.Count, burst.Count);
                int seen = 0, hidden = 0;
                for (int i = 0; i < embree.Count; i++)
                {
                    // The two trees may part on a line through an edge or a texel border (ties): a sample or two, never
                    // a state of its own. Same samples, same state.
                    string what = $"seed {seed}, {embree[i].target.name}";
                    Assert.AreEqual(burst[i].samples, embree[i].samples, what);
                    Assert.LessOrEqual(Mathf.Abs(burst[i].seen - embree[i].seen), Mathf.Max(1, embree[i].samples / 50), what + ": points seen");
                    if (burst[i].seen == embree[i].seen) Assert.AreEqual(burst[i].state, embree[i].state, what);
                    Assert.AreEqual(burst[i].underGround, embree[i].underGround, what);
                    if (embree[i].state == VisibilityState.Hidden) hidden++;
                    else seen++;
                }
                Assert.Greater(seen + hidden, 0);
            }
        }

        [Test]
        public void TheEmbreeAndBurstPathsSeeTheCutoutWallsHoleAlike()
        {
            RequireEmbree();
            using var compiler = VisibilityRayAcceleration.beginTestScope?.Invoke();
            VisibilityBurstRaysTests.RequireCompiledBurst();
            foreach (var path in new[] { VisibilityRayBench.RayPath.Embree, VisibilityRayBench.RayPath.Burst, VisibilityRayBench.RayPath.Managed })
            {
                Assert.AreEqual(VisibilityState.Visible, RunOn(path, WallWithHole(true)).results[0].state, path + " through the hole");
                Assert.AreEqual(VisibilityState.Hidden, RunOn(path, WallWithHole(false)).results[0].state, path + " behind solid texels");
            }
        }

        [Test]
        public void TheBenchRejectsARunThroughAFallback()
        {
            var embree = new VisibilityProgress { embreeOn = true };
            var burst = new VisibilityProgress { burstOn = true, burstObjects = 3 };
            var burstHalfManaged = new VisibilityProgress { burstOn = true, burstObjects = 3, burstManaged = 1 };
            var managed = new VisibilityProgress();
            Assert.IsNull(VisibilityRayBench.Invalid(VisibilityRayBench.RayPath.Embree, embree));
            Assert.IsNotNull(VisibilityRayBench.Invalid(VisibilityRayBench.RayPath.Embree, managed), "Embree asked, the managed tree answered");
            Assert.IsNotNull(VisibilityRayBench.Invalid(VisibilityRayBench.RayPath.Embree, burst), "Embree asked, Burst answered");
            Assert.IsNull(VisibilityRayBench.Invalid(VisibilityRayBench.RayPath.Burst, burst));
            Assert.IsNotNull(VisibilityRayBench.Invalid(VisibilityRayBench.RayPath.Burst, embree), "Burst asked, Embree answered");
            Assert.IsNotNull(VisibilityRayBench.Invalid(VisibilityRayBench.RayPath.Burst, managed), "Burst asked, no kernel");
            Assert.IsNotNull(VisibilityRayBench.Invalid(VisibilityRayBench.RayPath.Burst, burstHalfManaged), "Burst asked, its managed copy ran");
            Assert.IsNull(VisibilityRayBench.Invalid(VisibilityRayBench.RayPath.Managed, managed));
            Assert.IsNotNull(VisibilityRayBench.Invalid(VisibilityRayBench.RayPath.Managed, embree));
            Assert.IsNotNull(VisibilityRayBench.Invalid(VisibilityRayBench.RayPath.Managed, burst));
            CollectionAssert.AreEqual(new[] { VisibilityRayBench.RayPath.Burst, VisibilityRayBench.RayPath.Embree },
                VisibilityRayBench.ParsePaths(" burst, EMBREE "));
            Assert.Throws<System.ArgumentException>(() => VisibilityRayBench.ParsePaths("embree,optix"));
        }

        [Test]
        public void TheBenchPathSwitchesComeBackAsTheyWere()
        {
            bool native = TriangleRays.UseNative, off = VisibilityRayAcceleration.off;
            using (VisibilityRayBench.Use(VisibilityRayBench.RayPath.Managed))
            {
                Assert.IsFalse(TriangleRays.UseNative);
                Assert.IsTrue(VisibilityRayAcceleration.off);
            }
            Assert.AreEqual(native, TriangleRays.UseNative);
            Assert.AreEqual(off, VisibilityRayAcceleration.off);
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
