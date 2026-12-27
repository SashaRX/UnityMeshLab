using System;
using System.IO;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace SashaRX.MeshLab.Tests
{
    // VisibilityWalkingCache: a walking kept by its settings' key, in memory and in a file for the scenes as they stood.
    public sealed class VisibilityWalkingCacheTests
    {
        internal static VisibilityWalking Walking(string key)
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
        public void TheWalkingLongestNotAskedForIsTheOneThatGoesOutOfMemory()
        {
            string Key(int i) => "cache-test-limit-" + i;
            const int kept = VisibilityWalkingCache.MaxFiles;
            int generation = VisibilityWalkingCache.Generation;
            try
            {
                for (int i = 0; i < kept; i++) VisibilityWalkingCache.Put(Walking(Key(i)));
                Assert.IsNotNull(VisibilityWalkingCache.Find(Key(0)), "As many as there are files stay.");

                VisibilityWalkingCache.Put(Walking(Key(kept)));

                Assert.IsFalse(VisibilityWalkingCache.Holds(Key(1)), "The first was asked for since.");
                for (int i = 0; i <= kept; i++)
                    if (i != 1) Assert.IsTrue(VisibilityWalkingCache.Holds(Key(i)), Key(i));
                Assert.AreEqual(generation, VisibilityWalkingCache.Generation, "What is shown is as good as it was.");
            }
            finally
            {
                for (int i = 0; i <= kept; i++) VisibilityWalkingCache.Forget(Key(i));
            }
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

    // The same cache over scenes of its own that are saved, changed and opened again: which file is whose.
    public sealed class VisibilityWalkingCacheSceneTests
    {
        const string Settings = "cache-scene-test";
        string folder;
        Scene level;

        [SetUp]
        public void OpenASavedLevel()
        {
            string name = "__MeshLabWalkingCache_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", name);
            folder = "Assets/" + name;
            level = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            Assert.IsTrue(EditorSceneManager.SaveScene(level, folder + "/Level.unity"));
        }

        [TearDown]
        public void CloseIt()
        {
            VisibilityWalkingCache.Forget(Settings);
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            AssetDatabase.DeleteAsset(folder);
        }

        // As the first look after a reload of the scripts: from the file, whatever is in memory.
        static bool OnDisk(string key = Settings) => VisibilityWalkingCache.Load(key)?.Result != null;

        static void Changed(Component component)
        {
            var builder = new ObjectChangeEventStream.Builder(Unity.Collections.Allocator.Temp);
            try
            {
                var args = new ChangeGameObjectOrComponentPropertiesEventArgs(SessionIds.UnityId(component.SessionId()), component.gameObject.scene);
                builder.PushChangeGameObjectOrComponentPropertiesEvent(ref args);
                var stream = builder.ToStream(Unity.Collections.Allocator.Temp);
                try
                {
                    typeof(VisibilityWalkingCache).GetMethod("Changed", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, new object[] { stream });
                }
                finally { stream.Dispose(); }
            }
            finally { builder.Dispose(); }
        }

        [Test]
        public void TheWalkingOfDiscardedChangesIsNotTakenForOtherChanges()
        {
            EditorSceneManager.MarkSceneDirty(level);
            VisibilityWalkingCache.Put(VisibilityWalkingCacheTests.Walking(Settings));
            Assert.IsTrue(OnDisk(), "The scene stands as it was read.");

            level = EditorSceneManager.OpenScene(level.path, OpenSceneMode.Single);
            EditorSceneManager.MarkSceneDirty(level);

            Assert.IsFalse(OnDisk(), "The same file with changes, but not with the same.");
        }

        [Test]
        public void AChangeMadeBesideAnotherSceneCountsWhenThatOneIsClosed()
        {
            var beside = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
            Assert.IsTrue(EditorSceneManager.SaveScene(beside, folder + "/Beside.unity"));
            EditorSceneManager.CloseScene(beside, true);
            SceneManager.SetActiveScene(level);
            var wall = new GameObject("Wall").AddComponent<BoxCollider>();
            EditorSceneManager.MarkSceneDirty(level);
            VisibilityWalkingCache.Put(VisibilityWalkingCacheTests.Walking(Settings));

            beside = EditorSceneManager.OpenScene(folder + "/Beside.unity", OpenSceneMode.Additive);
            Changed(wall);
            EditorSceneManager.CloseScene(beside, true);

            Assert.IsFalse(OnDisk(), "The wall stands elsewhere now.");
        }

        // The walkings here were built over no region: a renderer's change touches none in memory, and may touch one on disk.
        [Test]
        public void TheFileOfAWalkingOutOfMemoryGoesWithAChangeThatMayTouchIt()
        {
            const int kept = VisibilityWalkingCache.MaxFiles;
            string Key(int i) => i == 0 ? Settings : Settings + i;
            var prop = new GameObject("Prop").AddComponent<MeshRenderer>();
            try
            {
                for (int i = 0; i < kept; i++) VisibilityWalkingCache.Put(VisibilityWalkingCacheTests.Walking(Key(i)));
                Changed(prop);
                for (int i = 0; i < kept; i++) Assert.IsTrue(OnDisk(Key(i)), Key(i));
                // The first is the oldest file, which goes for the next one, and not the longest not asked for.
                File.SetLastWriteTimeUtc(VisibilityWalkingCache.FileOf(VisibilityWalkingCache.ScenesStamp(), Settings), DateTime.UtcNow.AddMinutes(-1));
                VisibilityWalkingCache.Find(Settings);
                VisibilityWalkingCache.Put(VisibilityWalkingCacheTests.Walking(Key(kept)));
                Assert.IsTrue(!VisibilityWalkingCache.Holds(Key(1)) && OnDisk(Key(1)), "Out of memory, its file still there.");

                Changed(prop);

                Assert.IsFalse(OnDisk(Key(1)), "Its region is not known any more.");
                Assert.IsTrue(VisibilityWalkingCache.Holds(Key(2)) && OnDisk(Key(2)), "What is in memory is known not to be touched.");
            }
            finally
            {
                for (int i = 1; i <= kept; i++) VisibilityWalkingCache.Forget(Key(i));
            }
        }

        [Test]
        public void TheColliderMeshesOfALevelGoWithIt()
        {
            // Opening a level unloads what nothing uses.
            var mesh = new Mesh { hideFlags = HideFlags.HideAndDontSave };
            try
            {
                mesh.vertices = new[] { Vector3.zero, Vector3.up, Vector3.right };
                mesh.triangles = new[] { 0, 1, 2 };
                var wall = new GameObject("Wall").AddComponent<MeshCollider>();
                wall.sharedMesh = mesh;
                new VisibilityWalls.Capture(_ => true).Add(wall);
                Assert.IsTrue(VisibilityWalls.ReadColliderMesh(mesh));

                var beside = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
                EditorSceneManager.CloseScene(beside, true);
                Assert.IsTrue(VisibilityWalls.ReadColliderMesh(mesh), "The level is still open.");

                level = EditorSceneManager.OpenScene(level.path, OpenSceneMode.Single);
                Assert.IsFalse(VisibilityWalls.ReadColliderMesh(mesh));
            }
            finally { Object.DestroyImmediate(mesh); }
        }
    }
}
