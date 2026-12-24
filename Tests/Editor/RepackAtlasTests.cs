using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace SashaRX.UnityMeshLab.Tests
{
    /// <summary>What a repack promises of its atlas, on arrays alone (<see cref="XatlasRepack.PackMeshes"/>).</summary>
    public sealed class RepackAtlasTests
    {
        static void RequireNative()
        {
            try { XatlasNative.xatlasCreate(); XatlasNative.xatlasDestroy(); }
            catch (DllNotFoundException) { Assert.Ignore("xatlas native plugin unavailable"); }
            catch (EntryPointNotFoundException) { Assert.Ignore("xatlas native entry point unavailable"); }
        }

        // Square islands apart from one another, each of its side in metres and in UV units.
        static XatlasRepack.PackMesh Squares(string name, params float[] sides)
        {
            var mesh = new XatlasRepack.PackMesh
                { name = name, positions = new Vector3[sides.Length * 4], uv0 = new Vector2[sides.Length * 4], tris = new int[sides.Length * 6] };
            float x = 0;
            for (int i = 0; i < sides.Length; i++)
            {
                var corners = new[] { new Vector2(x, 0), new Vector2(x + sides[i], 0), new Vector2(x + sides[i], sides[i]), new Vector2(x, sides[i]) };
                for (int c = 0; c < 4; c++)
                {
                    mesh.uv0[i * 4 + c] = corners[c];
                    mesh.positions[i * 4 + c] = corners[c];
                }
                new[] { 0, 1, 2, 0, 2, 3 }.Select(c => i * 4 + c).ToArray().CopyTo(mesh.tris, i * 6);
                x += sides[i] * 1.5f;
            }
            return mesh;
        }

        static RepackResult[] Pack(RepackOptions options, params XatlasRepack.PackMesh[] meshes)
            => XatlasRepack.PackMeshes(meshes, options, interactive: false, jointDensity: true).GetAwaiter().GetResult();

        [Test]
        public void EveryMeshOfAnAtlasCountsItsOwnCharts()
        {
            RequireNative();
            var options = RepackOptions.Default;
            options.resolution = 256;
            var results = Pack(options, Squares("Nine", Enumerable.Repeat(.1f, 9).ToArray()), Squares("Four", .2f, .2f, .3f, .1f));
            foreach (var result in results) Assert.IsTrue(result.ok, result.error);
            Assert.AreEqual(9, (int)results[0].chartCount);
            Assert.AreEqual(4, (int)results[1].chartCount);
        }

        // The longer side of an island in pixels of the lightmap, at the scale it was packed.
        static float SideInPixels(XatlasRepack.PackMesh mesh, RepackResult result, RepackOptions options, int island)
        {
            var corners = mesh.uv2.Skip(island * 4).Take(4)
                .Select(p => new Vector2(p.x * result.atlasWidth, p.y * result.atlasHeight) / options.internalOversample).ToArray();
            return Mathf.Max(corners.Max(p => p.x) - corners.Min(p => p.x), corners.Max(p => p.y) - corners.Min(p => p.y));
        }

        [TestCase(1)]
        [TestCase(4)]
        public void TheLargestIslandIsHeldInPixelsOfTheLightmap(int oversample)
        {
            RequireNative();
            var options = RepackOptions.Default;
            options.resolution = 256;
            options.internalOversample = oversample;
            var sides = Enumerable.Repeat(.05f, 30).Prepend(.8f).ToArray();
            var free = Squares("Wall", sides);
            var result = Pack(options, free)[0];
            Assert.IsTrue(result.ok, result.error);
            float whole = SideInPixels(free, result, options, 0);
            Assert.That(whole, Is.GreaterThan(140), "the wall is longer than the half that is asked of it below");

            // A limit the lightmap's side long has nothing to hold.
            options.maxChartSize = 256;
            var loose = Squares("Wall", sides);
            Assert.IsTrue(Pack(options, loose)[0].ok);
            CollectionAssert.AreEqual(free.uv2, loose.uv2);

            options.maxChartSize = 128;
            var held = Squares("Wall", sides);
            result = Pack(options, held)[0];
            Assert.IsTrue(result.ok, result.error);
            // xatlas keeps one of its own pixels of the limit for the texel the outline runs into.
            Assert.That(SideInPixels(held, result, options, 0), Is.EqualTo(128 - 1f / oversample).Within(.1f));
        }

        // The UV of the islands is packed as it is, so many pixels of the lightmap for one unit of it.
        static RepackOptions AtDensity(float pixelsPerUnit, int oversample)
        {
            var options = RepackOptions.Default;
            options.resolution = 256;
            options.internalOversample = oversample;
            options.texelsPerUnit = pixelsPerUnit;
            options.normalizeTexelDensity = false;
            options.reparameterizeStretchedShells = false;
            // It draws an island out to whole blocks.
            options.blockAlign = false;
            return options;
        }

        [TestCase(1)]
        [TestCase(4)]
        public void PixelsPerUvUnitArePixelsOfTheLightmap(int oversample)
        {
            RequireNative();
            var options = AtDensity(256, oversample);
            var sides = new[] { .3f, .2f, .1f };
            var mesh = Squares("Crate", sides);
            var result = Pack(options, mesh)[0];
            Assert.IsTrue(result.ok, result.error);
            Assert.AreEqual(256u, result.resolution, "a layout that fits stands in the lightmap that was asked for");
            Assert.AreEqual(256u * oversample, result.atlasWidth);
            Assert.AreEqual(256u * oversample, result.atlasHeight);
            // xatlas rounds a side up to a whole one of its own pixels.
            for (int i = 0; i < sides.Length; i++)
                Assert.That(SideInPixels(mesh, result, options, i), Is.InRange(sides[i] * 256 - .01f, sides[i] * 256 + 1f / oversample + .01f));
        }

        [TestCase(1)]
        [TestCase(4)]
        public void IslandsThatDoNotFitAtTheirDensityTakeALargerLightmapAndNeverLieOnOneAnother(int oversample)
        {
            RequireNative();
            var options = AtDensity(256, oversample);
            // Three quarters of the lightmap without their padding, more than it holds with it.
            float side = Mathf.Sqrt(.75f / 64);
            var meshes = new[] { Squares("Body", Enumerable.Repeat(side, 40).ToArray()), Squares("Lid", Enumerable.Repeat(side, 24).ToArray()) };
            var results = Pack(options, meshes);
            var islands = new List<Rect>();
            for (int m = 0; m < meshes.Length; m++)
            {
                Assert.IsTrue(results[m].ok, results[m].error);
                Assert.AreEqual(512u, results[m].resolution);
                for (int i = 0; i < meshes[m].uv2.Length / 4; i++)
                {
                    Assert.That(SideInPixels(meshes[m], results[m], options, i), Is.InRange(side * 256 - .01f, side * 256 + 1f / oversample + .01f));
                    var corners = meshes[m].uv2.Skip(i * 4).Take(4).ToArray();
                    islands.Add(Rect.MinMaxRect(corners.Min(p => p.x), corners.Min(p => p.y), corners.Max(p => p.x), corners.Max(p => p.y)));
                }
            }
            Assert.IsTrue(islands.All(r => r.xMin >= 0 && r.yMin >= 0 && r.xMax <= 1 && r.yMax <= 1), "every island is inside the lightmap");
            for (int a = 0; a < islands.Count; a++)
                for (int b = a + 1; b < islands.Count; b++)
                    Assert.IsFalse(islands[a].Overlaps(islands[b]), $"islands {a} and {b} lie on one another");
        }

        [Test]
        public void ADensityThatNeedsAnAtlasPastTheBudgetIsRefusedBeforeThePack()
        {
            int atlases = 0;
            using (XatlasNative.UseForTests(new XatlasNative.Api { create = () => atlases++, destroy = () => { } }))
            {
                var result = Pack(AtDensity(1e7f, 4), Squares("Crate", .3f, .2f))[0];
                Assert.IsFalse(result.ok);
                StringAssert.Contains("pixels per UV unit", result.error);
                Assert.AreEqual(0, atlases);
            }
        }

        // Strips bent in space, their UV0 bunched toward one end, folded over itself or drawn to a line by turns.
        static void BentStrips(int count, out Vector3[] positions, out Vector2[] uv, out int[] triangles)
        {
            const int quads = 6;
            positions = new Vector3[count * (quads + 1) * 2];
            uv = new Vector2[positions.Length];
            var corners = new List<int>();
            for (int s = 0; s < count; s++)
                for (int x = 0; x <= quads; x++)
                {
                    float t = x / (float)quads, along = s % 4 == 0 ? t : s % 4 == 1 ? t * t * t : s % 4 == 2 ? Mathf.Abs(t - .5f) : t * 1e-6f;
                    int at = s * (quads + 1) * 2 + x * 2;
                    for (int y = 0; y < 2; y++)
                    {
                        positions[at + y] = new Vector3(Mathf.Sin(t * (1 + s % 3)), y * .3f + s, Mathf.Cos(t * (1 + s % 3)));
                        uv[at + y] = new Vector2(along, s + y * .3f);
                    }
                    if (x < quads) corners.AddRange(new[] { at, at + 2, at + 3, at, at + 3, at + 1 });
                }
            triangles = corners.ToArray();
        }

        [Test]
        public void IslandsFlattenedTogetherComeOutAsOneAfterAnother()
        {
            BentStrips(60, out var positions, out var uv, out var triangles);
            var source = uv.SelectMany(p => new[] { p.x, p.y }).ToArray();
            var shells = UvShellExtractor.Extract(uv, triangles);
            Assert.AreEqual(60, shells.Count);

            var together = (float[])source.Clone();
            XatlasRepack.ReparameterizeStretchedShells(RepackOptions.Default, shells, triangles, positions, together);
            var alone = (float[])source.Clone();
            foreach (var shell in shells)
                XatlasRepack.ReparameterizeStretchedShells(RepackOptions.Default, new List<UvShell> { shell }, triangles, positions, alone);

            CollectionAssert.AreEqual(alone, together);
            CollectionAssert.AreNotEqual(source, together, "the bunched and folded strips are flattened");
        }

        // A Cancel while the islands are prepared, the longest part of a repack before the library's own, is not left
        // for the library to find: no atlas is made, and every mesh says it was cancelled, which is no failure.
        [UnityTest]
        public IEnumerator ACancelWhileTheIslandsArePreparedMakesNoAtlas([Values(false, true)] bool interactive)
        {
            int atlases = 0;
            var api = new XatlasNative.Api { create = () => atlases++, destroy = () => { } };
            using (XatlasNative.UseForTests(api))
            {
                UvProgress.Begin("Repack cancelled while it is prepared", cancelable: true);
                try
                {
                    UvProgress.RequestCancel();
                    var pack = XatlasRepack.PackMeshes(new[] { Squares("Body", .5f), Squares("Lid", .2f) }, RepackOptions.Default, interactive, jointDensity: true);
                    var clock = Stopwatch.StartNew();
                    while (!pack.IsCompleted && clock.Elapsed.TotalSeconds < 10) yield return null;
                    Assert.IsTrue(pack.IsCompleted, "the preparation ends at the cancel");
                    foreach (var result in pack.Result)
                    {
                        Assert.IsFalse(result.ok);
                        Assert.IsTrue(result.cancelled);
                        Assert.AreEqual("cancelled", result.error);
                    }
                    Assert.AreEqual(0, atlases);
                    Assert.IsTrue(XatlasRepack.TryAcquireNativeSession(), "the session is free again");
                    XatlasRepack.ReleaseNativeSession();
                }
                finally { while (UvProgress.IsActive) UvProgress.Cancel(); }
            }
        }
    }
}
