using System;
using System.IO;
using System.Linq;
using NUnit.Framework;

namespace SashaRX.UnityMeshLab.Tests
{
    /// <summary>
    /// A write Undo cannot take back (reStruct's FBX, scene and prefab rewrites) keeps each file it changes as it was the
    /// moment before: once per file, the .meta with it, a README saying what and how to put it back, nothing for a write
    /// that wrote nothing.
    /// </summary>
    public sealed class FileBackupTests
    {
        string project;

        [SetUp]
        public void SetUp()
        {
            project = Path.Combine(Path.GetTempPath(), "MeshLabBackup_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(project, "Assets", "Models"));
        }

        [TearDown]
        public void TearDown()
        {
            Assert.IsNull(FileBackup.Current, "a backup left current after its write");
            if (Directory.Exists(project)) Directory.Delete(project, true);
        }

        string Write(string path, string text)
        {
            string full = Path.Combine(project, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full));
            File.WriteAllText(full, text);
            return full;
        }

        static string Copy(FileBackup backup, string path) => Path.Combine(backup.Folder, "files", path.Replace('/', Path.DirectorySeparatorChar));

        [Test]
        public void KeepsTheFileAsItWasBeforeItsFirstWrite_AndItsMeta()
        {
            Write("Assets/Models/Box.fbx", "before");
            Write("Assets/Models/Box.fbx.meta", "meta before");
            FileBackup backup;
            using (backup = FileBackup.Begin("test write", "Assets/Models/Box.fbx", project))
            {
                FileBackup.Keep("Assets/Models/Box.fbx");
                Write("Assets/Models/Box.fbx", "after");
                Write("Assets/Models/Box.fbx.meta", "meta after");
                // A second write of the same file keeps the first copy: the file before the whole write.
                FileBackup.Keep("Assets/Models/Box.fbx");
            }
            Assert.AreEqual("before", File.ReadAllText(Copy(backup, "Assets/Models/Box.fbx")));
            Assert.AreEqual("meta before", File.ReadAllText(Copy(backup, "Assets/Models/Box.fbx.meta")));
            CollectionAssert.AreEquivalent(new[] { "Assets/Models/Box.fbx", "Assets/Models/Box.fbx.meta" }, backup.KeptFiles());
            string readme = File.ReadAllText(Path.Combine(backup.Folder, "README.txt"));
            StringAssert.Contains("Assets/Models/Box.fbx", readme);
            StringAssert.Contains("To undo the write", readme);
            Assert.AreEqual(backup.Folder, FileBackup.Last);
        }

        [Test]
        public void KeepDoesNothingWithoutACurrentBackup()
        {
            Write("Assets/Level.unity", "scene");
            FileBackup.Keep("Assets/Level.unity");
            Assert.IsNull(FileBackup.Current);
            Assert.IsFalse(Directory.Exists(Path.Combine(project, FileBackup.FolderName)));
        }

        [Test]
        public void ABackupThatKeptNothingLeavesNoFolder()
        {
            FileBackup backup;
            using (backup = FileBackup.Begin("nothing", "Assets/Models/Box.fbx", project)) { }
            Assert.IsFalse(Directory.Exists(backup.Folder));
        }

        [Test]
        public void DiscardLeavesNoFolderAndNoCurrent()
        {
            Write("Assets/Models/Box.fbx", "before");
            var backup = FileBackup.Begin("refused", "Assets/Models/Box.fbx", project);
            backup.Add("Assets/Models/Box.fbx");
            Assert.IsTrue(Directory.Exists(backup.Folder));
            backup.Discard();
            backup.Dispose();
            Assert.IsFalse(Directory.Exists(backup.Folder));
            Assert.IsNull(FileBackup.Current);
        }

        [Test]
        public void NotesWhatTheWriteDidAndAFileThatWasNotThere()
        {
            Write("Assets/Prefabs/Box.prefab", "prefab before");
            FileBackup backup;
            using (backup = FileBackup.Begin("test write", "Assets/Models/Box.fbx", project))
            {
                FileBackup.Keep("Assets/Prefabs/Box.prefab");
                FileBackup.Keep("Assets/Models/Box_uv2data.asset");
                FileBackup.Note("'Assets/Prefabs/Box.prefab' lost what it set on the removed nodes: 1 override");
            }
            string readme = File.ReadAllText(Path.Combine(backup.Folder, "README.txt"));
            StringAssert.Contains("lost what it set on the removed nodes", readme);
            StringAssert.Contains("Assets/Models/Box_uv2data.asset  (did not exist before the write", readme);
            StringAssert.Contains("Assets/Models/Box_uv2data.asset.meta  (did not exist before the write", readme);
        }

        [Test]
        public void AWholeRunsBackupHoldsWhatEveryWriteInItKeeps()
        {
            Write("Assets/Models/Box.fbx", "before the run");
            Write("Assets/Level.unity", "scene before the run");
            var run = FileBackup.Detached("run", null, project, "Library/Run");
            run.Add("Assets/Models/Box.fbx");
            Assert.IsTrue(run.WriteReadme());
            string readme = Path.Combine(run.Folder, "README.txt");
            StringAssert.Contains("Assets/Models/Box.fbx", File.ReadAllText(readme), "written while the run goes on");
            Write("Assets/Models/Box.fbx", "changed by the run's first step");
            try
            {
                FileBackup.Collect(run);
                using (FileBackup.Begin("rename", "Assets/Models/Box.fbx", project))
                {
                    FileBackup.Keep("Assets/Models/Box.fbx");
                    FileBackup.Keep("Assets/Level.unity");
                    StringAssert.Contains("Assets/Level.unity", File.ReadAllText(readme), "told as soon as it is kept");
                    FileBackup.Note("Box took another name");
                }
                StringAssert.Contains("Box took another name", File.ReadAllText(readme));
                string backups = Path.Combine(project, FileBackup.FolderName);
                Assert.IsTrue(System.Threading.SpinWait.SpinUntil(() => !Directory.Exists(backups) || Directory.GetDirectories(backups).Length == 0, 5000),
                    "the run has all of it: no second copy pushes an older backup out");
            }
            finally { run.Dispose(); }
            Assert.AreEqual("before the run", File.ReadAllText(Copy(run, "Assets/Models/Box.fbx")), "the first copy stays");
            Assert.AreEqual("scene before the run", File.ReadAllText(Copy(run, "Assets/Level.unity")));

            Write("Assets/Later.unity", "x");
            using (FileBackup.Begin("later", "Assets/Models/Box.fbx", project)) FileBackup.Keep("Assets/Later.unity");
            Assert.IsFalse(File.Exists(Copy(run, "Assets/Later.unity")), "a closed one takes no more");
        }

        [Test]
        public void ASceneSavedByHandBetweenTwoWritesOfARunKeepsItsCopy()
        {
            Write("Assets/Models/Box.fbx", "before the run");
            Write("Assets/Level.unity", "scene before the run");
            string backups = Path.Combine(project, FileBackup.FolderName);
            var run = FileBackup.Detached("run", null, project, "Library/Run");
            run.Add("Assets/Models/Box.fbx");
            void Rename(string scene)
            {
                using (FileBackup.Begin("rename", "Assets/Models/Box.fbx", project))
                {
                    FileBackup.Keep("Assets/Models/Box.fbx");
                    FileBackup.Keep("Assets/Level.unity");
                    Write("Assets/Level.unity", scene);
                }
            }
            bool None() => System.Threading.SpinWait.SpinUntil(() => !Directory.Exists(backups) || Directory.GetDirectories(backups).Length == 0, 5000);
            try
            {
                FileBackup.Collect(run);
                Rename("after the first write");
                Write("Assets/Models/Box.fbx", "changed by a step that keeps no copy of its own");
                Rename("after the second");
                Assert.IsTrue(None(), "each write found the scene as the one before left it");

                Write("Assets/Level.unity", "saved by hand, with an hour's work");
                Rename("after the third write");
            }
            finally { run.Dispose(); }
            string kept = Directory.GetDirectories(backups).Single();
            Assert.AreEqual("saved by hand, with an hour's work", File.ReadAllText(Path.Combine(kept, "files", "Assets", "Level.unity")));
            StringAssert.Contains("'Assets/Level.unity' was saved by hand during the run", File.ReadAllText(Path.Combine(run.Folder, "README.txt")));
            Assert.AreEqual("scene before the run", File.ReadAllText(Copy(run, "Assets/Level.unity")));
        }

        [Test]
        public void ADetachedBackupIsFilledFromAWorkerAndIsNeverCurrent()
        {
            Write("Assets/Level.unity", "unsaved scene's file");
            var backup = FileBackup.Detached("scenes", "Assets/Models/Box.fbx", project);
            Assert.IsNull(FileBackup.Current);
            System.Threading.Tasks.Task.Run(() => backup.Add("Assets/Level.unity")).Wait();
            backup.Dispose();
            Assert.AreEqual("unsaved scene's file", File.ReadAllText(Copy(backup, "Assets/Level.unity")));
        }

        [Test]
        public void AWriteAfterSavedScenesGoesOnInTheirBackup_AndARefusalKeepsTheScenesCopies()
        {
            Write("Assets/Level.unity", "scene before its save");
            Write("Assets/Models/Box.fbx", "fbx before");
            var scenes = FileBackup.Detached("scenes saved", "Assets/Models/Box.fbx", project);
            scenes.Add("Assets/Level.unity");
            Write("Assets/Level.unity", "scene saved");
            FileBackup.Carry(scenes);

            var write = FileBackup.Begin("write", "Assets/Models/Box.fbx", project);
            Assert.AreSame(scenes, write, "the write goes on in the scenes' backup");
            FileBackup.Keep("Assets/Level.unity"); // the rebind rewrites the saved scene: the copy before the save stays
            write.Add("Assets/Models/Box.fbx");
            write.Discard(); // refused before the FBX was replaced: the scenes were saved all the same
            FileBackup.EndCarry(scenes);

            Assert.AreEqual("scene before its save", File.ReadAllText(Copy(write, "Assets/Level.unity")));
            Assert.IsTrue(File.Exists(Path.Combine(write.Folder, "README.txt")));
        }

        [Test]
        public void EndingTheHandOverLeavesABackupItsWriteHasTakenOpen()
        {
            Write("Assets/Level.unity", "scene");
            Write("Assets/Prefabs/Box.prefab", "prefab before");
            var scenes = FileBackup.Detached("scenes saved", "Assets/Models/Box.fbx", project);
            scenes.Add("Assets/Level.unity");
            FileBackup.Carry(scenes);
            using (var write = FileBackup.Begin("write", "Assets/Models/Box.fbx", project))
            {
                // The window closed while the write goes on.
                FileBackup.EndCarry(scenes);
                Assert.AreSame(write, FileBackup.Current);
                FileBackup.Keep("Assets/Prefabs/Box.prefab");
            }
            Assert.AreEqual("prefab before", File.ReadAllText(Copy(scenes, "Assets/Prefabs/Box.prefab")));
            StringAssert.Contains("Assets/Prefabs/Box.prefab", File.ReadAllText(Path.Combine(scenes.Folder, "README.txt")));
        }

        [Test]
        public void APrefabsBackupStandsApartFromThoseOfAModel()
        {
            Write("Assets/Crate.prefab", "before");
            FileBackup kept;
            using (kept = FileBackup.OfPrefab("Fix Scene", "Assets/Crate.prefab", project))
            {
                Assert.IsNull(FileBackup.Current, "another write's files do not go into it");
                Write("Assets/Crate.prefab", "after");
            }
            Assert.AreEqual("before", File.ReadAllText(Copy(kept, "Assets/Crate.prefab")));
            StringAssert.StartsWith(Path.GetFullPath(Path.Combine(project, FileBackup.PrefabFolderName)), Path.GetFullPath(kept.Folder));
            Assert.IsFalse(Directory.Exists(Path.Combine(project, FileBackup.FolderName)), "it takes the place of no FBX's backup");

            var refused = FileBackup.OfPrefab("Fix Scene", "Assets/Crate.prefab", project);
            refused.Discard();
            Assert.IsFalse(Directory.Exists(refused.Folder), "nothing was saved: nothing to put back");
        }

        [Test]
        public void ACopiedMetaIsNoCopyOfItsPrefab()
        {
            Write("Assets/Crate.prefab", "before");
            Write("Assets/Crate.prefab.meta", "guid");
            using (var copied = FileBackup.OfPrefab("Fix Scene", "Assets/Crate.prefab", project))
                Assert.IsTrue(copied.HasCopyOf("Assets/Crate.prefab"));
            using (File.Open(Path.Combine(project, "Assets/Crate.prefab"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                var held = FileBackup.OfPrefab("Fix Scene", "Assets/Crate.prefab", project);
                Assert.IsTrue(held.Any, "its .meta is kept");
                Assert.IsFalse(held.HasCopyOf("Assets/Crate.prefab"), "another program holds the prefab");
                held.Discard();
            }
        }

        [Test]
        public void ACarriedBackupIsNotTakenByAnotherModelsWrite()
        {
            Write("Assets/Level.unity", "scene");
            var scenes = FileBackup.Detached("scenes saved", "Assets/Models/Box.fbx", project);
            scenes.Add("Assets/Level.unity");
            FileBackup.Carry(scenes);
            FileBackup other;
            using (other = FileBackup.Begin("write", "Assets/Models/Other.fbx", project))
                Assert.AreNotSame(scenes, other);
            FileBackup.EndCarry(scenes);
            Assert.IsTrue(File.Exists(Path.Combine(scenes.Folder, "README.txt")), "the scenes' backup is closed, not lost");
        }

        [Test]
        public void TheNewestBackupsAreKept()
        {
            string root = Path.Combine(project, FileBackup.FolderName);
            for (int i = 0; i < 5; i++) Directory.CreateDirectory(Path.Combine(root, $"20261216-12000{i}-000-Box"));
            FileBackup.Prune(root, 3);
            CollectionAssert.AreEqual(new[] { "20261216-120002-000-Box", "20261216-120003-000-Box", "20261216-120004-000-Box" },
                Directory.GetDirectories(root).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToArray());
        }
    }
}
