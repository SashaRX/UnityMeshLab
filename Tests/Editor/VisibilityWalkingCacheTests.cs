using System.IO;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    // VisibilityWalkingCache: a walking kept by its settings' key, in memory and in a file for the scenes as they stood.
    public sealed class VisibilityWalkingCacheTests
    {
        static VisibilityWalking Walking(string key)
        {
            var walking = new VisibilityWalking
            {
                key = key,
                vertices = new[] { new Vector3(0, 0, 0), new Vector3(1, 0, 0), new Vector3(0, 0, 1.5f), new Vector3(1, 2, 3) },
                indices = new[] { 0, 1, 2, 1, 3, 2 },
            };
            walking.notes.Add("Places read from Unity's baked NavMesh of the open scenes.");
            return walking;
        }

        static byte[] Bytes(string stamp, VisibilityWalking walking)
        {
            using (var stream = new MemoryStream())
            {
                using (var writer = new BinaryWriter(stream))
                    VisibilityWalkingCache.WriteTo(writer, stamp, walking);
                return stream.ToArray();
            }
        }

        static VisibilityWalking Read(byte[] bytes, string stamp, string key)
        {
            using (var reader = new BinaryReader(new MemoryStream(bytes)))
                return VisibilityWalkingCache.ReadFrom(reader, stamp, key);
        }

        [Test]
        public void AKeptWalkingReadsBackAsItWasWritten()
        {
            var walking = Walking("k1");
            var back = Read(Bytes("scenes-1", walking), "scenes-1", "k1");
            Assert.IsNotNull(back);
            Assert.AreEqual("k1", back.key);
            CollectionAssert.AreEqual(walking.vertices, back.vertices);
            CollectionAssert.AreEqual(walking.indices, back.indices);
            CollectionAssert.AreEqual(walking.notes, back.notes);
        }

        [Test]
        public void AFileOfOtherScenesOrOtherSettingsIsNotTaken()
        {
            var bytes = Bytes("scenes-1", Walking("k1"));
            Assert.IsNull(Read(bytes, "scenes-2", "k1"), "The scenes changed since it was kept.");
            Assert.IsNull(Read(bytes, "scenes-1", "k2"), "It was read for other settings.");
        }

        [Test]
        public void AWalkingPutIsFoundByItsKeyUntilForgotten()
        {
            var walking = Walking("cache-test-key");
            VisibilityWalkingCache.Put(walking);
            Assert.AreSame(walking, VisibilityWalkingCache.Find("cache-test-key"));
            Assert.IsNull(VisibilityWalkingCache.Find("cache-test-other"));
            VisibilityWalkingCache.Forget("cache-test-key");
            Assert.IsNull(VisibilityWalkingCache.Find("cache-test-key"));
        }

        [Test]
        public void AColliderAssetImportDropsWhatIsKeptButAnotherAssetDoesNot()
        {
            var walking = Walking("cache-test-assets");
            VisibilityWalkingCache.Put(walking);
            long before = VisibilityWalkingCache.AssetChanges;
            Assert.IsFalse(VisibilityWalkingCache.CountAssetChanges(new[] { "Assets/Textures/Wall.png", "Assets/Scripts/A.cs" }));
            Assert.AreSame(walking, VisibilityWalkingCache.Find("cache-test-assets"), "A texture or a script is no collider.");
            Assert.IsTrue(VisibilityWalkingCache.CountAssetChanges(new[] { "Assets/Models/House.fbx" }));
            Assert.AreEqual(before + 1, VisibilityWalkingCache.AssetChanges);
            Assert.IsNull(VisibilityWalkingCache.Find("cache-test-assets"), "A model a collider may be made of changed.");
        }

        [Test]
        public void OneFilePerSceneSetAndSettings()
        {
            string a = VisibilityWalkingCache.FileOf("scenes-1", "k1");
            Assert.AreEqual(a, VisibilityWalkingCache.FileOf("scenes-1", "k1"));
            Assert.AreNotEqual(a, VisibilityWalkingCache.FileOf("scenes-1", "k2"));
            Assert.AreNotEqual(a, VisibilityWalkingCache.FileOf("scenes-2", "k1"));
            StringAssert.StartsWith(Path.GetFileName(VisibilityWalkingCache.FileOf("scenes-1", "k2")).Substring(0, 17),
                Path.GetFileName(a), "A scene set's files share their first part, so they are found without the settings.");
        }
    }
}
