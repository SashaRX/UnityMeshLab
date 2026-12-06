using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace SashaRX.UnityMeshLab.Tests
{
    // The light debug dump: a cubemap's faces are read back as their mean colours, and the export writes its files for
    // whatever scene is open without changing it.
    public sealed class ProbeLightDebugTests
    {
        private readonly List<Object> _created = new List<Object>();

        [TearDown]
        public void TearDown()
        {
            foreach (var created in _created.Where(created => created != null))
                Object.DestroyImmediate(created);
            _created.Clear();
        }

        [Test]
        public void ACubemapsFacesAreReadAsTheirMeanColours()
        {
            var cube = Track(new Cubemap(32, TextureFormat.RGBA32, false));
            var colours = new[] { Color.red, Color.green, Color.blue, Color.white, Color.black, new Color(.5f, .5f, .5f, 1f) };
            for (int face = 0; face < 6; face++)
                cube.SetPixels(Enumerable.Repeat(colours[face], 32 * 32).ToArray(), (CubemapFace)face);
            cube.Apply();

            var temporary = new List<Object>();
            var faces = ProbeLightDebug.CubemapFaces(cube, temporary);
            _created.AddRange(temporary);

            Assert.IsNotNull(faces);
            for (int face = 0; face < 6; face++)
            {
                Assert.AreEqual(colours[face].r, faces[face].r, .02f, $"face {face}");
                Assert.AreEqual(colours[face].g, faces[face].g, .02f, $"face {face}");
                Assert.AreEqual(colours[face].b, faces[face].b, .02f, $"face {face}");
            }
            Assert.IsNull(ProbeLightDebug.CubemapFaces(Track(new Texture2D(4, 4)), temporary));
        }

        [Test]
        public void TheGeometryIsReadOverEveryRayTheProbesSend()
        {
            var probes = new Bounds(new Vector3(10f, 5f, -20f), new Vector3(80f, 12f, 60f));
            var toSun = new Vector3(.6f, .3f, -.74f).normalized;
            var region = ProbeLightDebug.Reach(probes, toSun, ProbeLightDebug.RayLength, ProbeLightDebug.SunLength);
            var inflated = region;
            inflated.Expand(.01f);
            for (int i = 0; i < 8; i++)
            {
                var corner = probes.center + Vector3.Scale(probes.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
                Assert.IsTrue(inflated.Contains(corner + toSun * ProbeLightDebug.SunLength), $"sun ray from corner {i}");
                foreach (var direction in new[] { Vector3.up, Vector3.down, Vector3.left, Vector3.right, Vector3.forward, Vector3.back, new Vector3(1f, 1f, 1f).normalized })
                    Assert.IsTrue(inflated.Contains(corner + direction * ProbeLightDebug.RayLength), $"ray {direction} from corner {i}");
            }
        }

        [Test]
        public void AMaterialsAlbedoIsItsLinearColourTimesItsTexturesMeanColour()
        {
            var colour = new Color(.5f, .8f, .3f, 1f);
            var texel = new Color(1f, .5f, .25f, 1f);
            var material = Track(new Material(Shader.Find("Standard")));
            material.SetColor("_Color", colour);
            material.SetTexture("_MainTex", Flat(texel, texel));
            var temporary = new List<Object>();

            var read = ProbeLightDebug.ReadAlbedo(material, temporary);
            _created.AddRange(temporary);

            var linear = QualitySettings.activeColorSpace == ColorSpace.Linear ? colour.linear : colour;
            float expected = .2126f * linear.r * texel.r + .7152f * linear.g * texel.g + .0722f * linear.b * texel.b;
            Assert.AreEqual(linear.g, read.colour.g, .01f);
            Assert.AreEqual(texel.g, read.textureMean.g, .01f);
            Assert.AreEqual(expected, read.albedo, .01f);
        }

        [Test]
        public void AnAlphaClippedMaterialsHolesDoNotCountInItsAlbedo()
        {
            var material = Track(new Material(Shader.Find("Standard")));
            material.SetColor("_Color", Color.white);
            material.SetTexture("_MainTex", Flat(Color.white, new Color(0f, 0f, 0f, 0f)));
            var temporary = new List<Object>();

            float solid = ProbeLightDebug.ReadAlbedo(material, temporary).albedo;
            material.EnableKeyword("_ALPHATEST_ON");
            var clipped = ProbeLightDebug.ReadAlbedo(material, temporary);
            _created.AddRange(temporary);

            Assert.AreEqual(.5f, solid, .02f);
            Assert.IsTrue(clipped.alphaWeighted);
            Assert.AreEqual(1f, clipped.albedo, .02f);

            material.SetTexture("_MainTex", Flat(new Color(1f, 1f, 1f, 0f), new Color(0f, 0f, 0f, 0f)));
            var empty = ProbeLightDebug.ReadAlbedo(material, temporary);
            _created.AddRange(temporary);
            Assert.AreEqual(-1f, empty.albedo);
            Assert.IsFalse(empty.unreadable);
        }

        [Test]
        public void TheExportWritesItsFilesAndLeavesTheSceneAsItWas()
        {
            var scene = SceneManager.GetActiveScene();
            var holder = Track(new GameObject("ReflectionProbe_Test"));
            holder.transform.position = new Vector3(-7000f, 7000f, -7000f);
            var probe = holder.AddComponent<ReflectionProbe>();
            probe.mode = ReflectionProbeMode.Custom;
            probe.size = new Vector3(4f, 3f, 5f);
            bool dirty = scene.isDirty;
            string folder = Path.Combine(Path.GetTempPath(), "MeshLabLightDebugTest");
            if (Directory.Exists(folder))
                Directory.Delete(folder, true);
            try
            {
                string summary = ProbeLightDebug.Export(scene, folder);

                StringAssert.Contains("reflection probes on:", summary);
                foreach (string file in new[] { "summary.txt", "lights.tsv", "reflection_probes.tsv", "scene_probes.tsv", "moving.tsv" })
                    Assert.IsTrue(File.Exists(Path.Combine(folder, file)), file);
                var row = File.ReadAllLines(Path.Combine(folder, "reflection_probes.tsv")).Single(line => line.Contains("ReflectionProbe_Test"));
                StringAssert.Contains("\tCustom\t", row);
                StringAssert.Contains("\tnone\t", row);
                Assert.AreEqual(dirty, scene.isDirty);
            }
            finally
            {
                if (Directory.Exists(folder))
                    Directory.Delete(folder, true);
            }
        }

        // A 64 px linear texture, its left half one colour and its right half another.
        private Texture2D Flat(Color left, Color right)
        {
            var texture = Track(new Texture2D(64, 64, TextureFormat.RGBA32, false, true) { filterMode = FilterMode.Point });
            var pixels = new Color[64 * 64];
            for (int i = 0; i < pixels.Length; i++)
                pixels[i] = i % 64 < 32 ? left : right;
            texture.SetPixels(pixels);
            texture.Apply();
            return texture;
        }

        private T Track<T>(T created) where T : Object
        {
            _created.Add(created);
            return created;
        }
    }
}
