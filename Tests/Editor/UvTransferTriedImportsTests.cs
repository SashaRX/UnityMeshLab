using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public sealed class UvTransferTriedImportsTests
    {
        const string Folder = "Assets/MeshLabTriedUv2Tests";
        readonly List<string> paths = new List<string>();

        [SetUp]
        public void MakeAssets()
        {
            AssetDatabase.CreateFolder("Assets", "MeshLabTriedUv2Tests");
            foreach (string name in new[] { "Tried", "Other" })
            {
                string path = Folder + "/" + name + ".asset";
                AssetDatabase.CreateAsset(new Mesh { name = name }, path);
                paths.Add(path);
            }
        }

        [TearDown]
        public void Cleanup()
        {
            UvTransferTriedImports.Forget(paths);
            paths.Clear();
            AssetDatabase.DeleteAsset(Folder);
        }

        // Try UV2 is a job: another file may be imported between two of its frames.
        [Test]
        public void AnImportOfAnotherModelDuringATryTakesTheUv2TriedOnItOff()
        {
            string tried = paths[0], other = paths[1];
            UvTransferTriedImports.Try(new[] { other }, () => { });
            using (UvTransferTriedImports.Begin(new[] { tried }))
            {
                UvTransferTriedImports.AfterImports(new[] { tried, other }, Array.Empty<string>());
                Assert.IsTrue(UvTransferTriedImports.Holds(tried), "its imports are the try's own");
                Assert.IsFalse(UvTransferTriedImports.Holds(other), "this one shows its file's UV2 again");
            }
            UvTransferTriedImports.AfterImports(new[] { tried }, Array.Empty<string>());
            Assert.IsFalse(UvTransferTriedImports.Holds(tried), "the try is over");
        }

        // A file of the same model is imported with the tried ones for a mesh edited in the scene: the job puts the UV2 of an
        // earlier try on it again, so its own imports do not end that one.
        [Test]
        public void AFileImportedAlongsideATryKeepsWhatAnEarlierOnePutOnIt()
        {
            string tried = paths[0], other = paths[1];
            var entries = new List<MeshUv2Entry> { new MeshUv2Entry { meshName = "Other", uv2 = new[] { new Vector2(.25f, .5f) } } };
            UvTransferTriedImports.Try(new[] { other }, () => UvTransferTriedImports.KeepEntries(other, entries));
            using (UvTransferTriedImports.Begin(new[] { tried }, paths))
            {
                UvTransferTriedImports.AfterImports(new[] { tried, other }, Array.Empty<string>());
                Assert.AreEqual("Other", UvTransferTriedImports.Entries(other).Single().meshName);
            }
            UvTransferTriedImports.AfterImports(new[] { other }, Array.Empty<string>());
            Assert.IsFalse(UvTransferTriedImports.Holds(other), "any other import takes it off");
        }

        [Test]
        public void AFileImportedAlongsideATryIsNoneOfIt()
        {
            UvTransferTriedImports.Begin(new[] { paths[0] }, paths).Dispose();
            Assert.IsTrue(UvTransferTriedImports.Holds(paths[0]));
            Assert.IsFalse(UvTransferTriedImports.Holds(paths[1]), "no UV2 was tried on it");
        }
    }
}
