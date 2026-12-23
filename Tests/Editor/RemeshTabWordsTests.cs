using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests.Editor
{
    /// <summary>What Remesh &amp; Bake says of a run: the meshes and holes it left out, and the part of the texture it missed.</summary>
    public sealed class RemeshTabWordsTests
    {
        [Test]
        public void MeshesLeftOutAreNamedWithTheirReasonsAndCountedAmongAll()
        {
            var made = new List<GameObject>();
            RemeshSource.LeftOutMesh Mesh(string name, string reason)
            {
                var go = new GameObject(name); made.Add(go);
                return new RemeshSource.LeftOutMesh(go.AddComponent<MeshRenderer>(), reason);
            }
            try {
                var out3 = new List<RemeshSource.LeftOutMesh> {
                    Mesh("Roof", RemeshSource.NoUvReason), Mesh("Door", RemeshSource.NoMaterialReason), Mesh("Sign", RemeshSource.TextureLimitReason) };
                Assert.AreEqual("3 of 14 meshes were left out: Roof (no UV0), Door (empty material slot), Sign (over 512 MiB of textures).",
                    RemeshSource.LeftOutWords(out3, 14));
                Assert.AreEqual("1 of 1 mesh was left out: Roof (no UV0).", RemeshSource.LeftOutWords(out3.GetRange(0, 1), 1));
                for (int i = 0; i < 4; ++i) out3.Add(Mesh("Bolt" + i, RemeshSource.NoUvReason));
                StringAssert.EndsWith("Bolt1 (no UV0) and 2 more.", RemeshSource.LeftOutWords(out3, 14));
                Assert.IsNull(RemeshSource.LeftOutWords(new List<RemeshSource.LeftOutMesh>(), 14), "nothing is said when every mesh was taken");
            }
            finally { foreach (var go in made) Object.DestroyImmediate(go); }
        }

        [Test]
        public void HolesNobodyLookedForAreNotCalledClosed()
        {
            Assert.AreEqual("Holes were not checked.", RemeshPipeline.HoleWords(false, 0, 0));
            Assert.AreEqual("No holes.", RemeshPipeline.HoleWords(true, 0, 0));
            Assert.AreEqual("5 holes: all closed.", RemeshPipeline.HoleWords(true, 5, 5));
            Assert.AreEqual("5 holes: 4 closed, 1 still open (see the Holes view).", RemeshPipeline.HoleWords(true, 5, 4));
        }

        [Test]
        public void ACountIsWrittenOneWayWhateverTheSystemsLanguage()
        {
            var system = System.Threading.Thread.CurrentThread.CurrentCulture;
            try {
                System.Threading.Thread.CurrentThread.CurrentCulture = new System.Globalization.CultureInfo("ru-RU");
                Assert.AreEqual("2,480 meshes", RemeshPipeline.Count(2480, "mesh", "meshes"));
                Assert.AreEqual("3,000 holes: 1,000 closed, 2,000 still open (see the Holes view).", RemeshPipeline.HoleWords(true, 3000, 1000));
                Assert.AreEqual("stops at 12,500 triangles", RemeshBakeTool.SettingsWords(RemeshPipeline.Stage.Simplify, new RemeshSettings { targetTriangles = 12500 }));
            }
            finally { System.Threading.Thread.CurrentThread.CurrentCulture = system; }
        }

        [Test]
        public void WhatStoppedInTheLibrarySendsToTheFieldsOnTheScreen()
        {
            string voxels = RemeshPipeline.ResolutionField(new RemeshSettings { sourceShape = RemeshShape.LOD0 });
            string hull = RemeshPipeline.ResolutionField(new RemeshSettings { sourceShape = RemeshShape.Hull });
            Assert.AreEqual("The new surface needs more than five million triangles. Lower 'Voxel resolution'.", RemeshNative.VoxelError(2, voxels));
            Assert.AreEqual("The new surface came out empty. Raise 'Hull resolution'.", RemeshNative.VoxelError(3, hull));
            StringAssert.EndsWith("Lower 'Space between islands' in Normals & UV, or take a larger 'Texture size'.", RemeshNative.UnwrapError(5));
            StringAssert.EndsWith("Lower 'Maximum error' in Simplify.", RemeshNative.UnwrapError(3));
        }

        [Test]
        public void ARenderPipelineTheResultCannotBeSavedForIsNamedBeforeARun()
        {
            Assert.IsNull(RemeshExporter.RenderPipelineProblem("UniversalRenderPipelineAsset"));
            StringAssert.EndsWith("This project uses HDRP, so a result could not be saved.", RemeshExporter.RenderPipelineProblem("HDRenderPipelineAsset"));
            StringAssert.Contains("uses OurOwnPipelineAsset,", RemeshExporter.RenderPipelineProblem("OurOwnPipelineAsset"));
        }

        [Test]
        public void ALibraryThatIsNotThereIsSaidToAUserAndNotToADeveloper()
        {
            StringAssert.EndsWith("Update the Mesh Lab package, then restart Unity.", NativeLibraryWords.Missing);
            StringAssert.StartsWith(NativeLibraryWords.Missing, NativeLibraryWords.OtherVersion("remesh", 3, 4));
            StringAssert.Contains("version 3 is loaded, 4 is needed", NativeLibraryWords.OtherVersion("remesh", 3, 4));
        }

        [TestCase(.004, "0.4%")] [TestCase(.00001, "under 0.1%")] [TestCase(.25, "25%")] [TestCase(0, "0%")]
        public void AShareThatIsThereIsNeverSaidAsNothing(double share, string words) =>
            Assert.AreEqual(words, RemeshPipeline.Percent(share));
    }
}
