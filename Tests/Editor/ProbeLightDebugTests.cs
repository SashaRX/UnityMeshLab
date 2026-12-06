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

        private T Track<T>(T created) where T : Object
        {
            _created.Add(created);
            return created;
        }
    }
}
