using System.Collections;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace SashaRX.UnityMeshLab.Tests
{
    public sealed class ProbeDraftSceneTests
    {
        Scene a, b;
        string folder;
        LightProbesTool tool;
        bool active;

        string PathA => folder + "/A.unity";
        string PathB => folder + "/B.unity";
        string FirstPath => folder + "/First.unity";
        string JsonB => ProbeDraft.PathFor(ProbeDraft.Folder, PathB);

        [SetUp]
        public void SetUp()
        {
            string name = "MeshLabProbeScenes_" + System.Guid.NewGuid().ToString("N");
            folder = "Assets/" + name;
            AssetDatabase.CreateFolder("Assets", name);
            // The test runner's own scene is untitled, and the editor holds one untitled scene at a time:
            // A replaces it and is saved before B is added.
            a = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            Assert.IsTrue(EditorSceneManager.SaveScene(a, PathA));
            b = NewUntitled();
            Activate(b);
            tool = new LightProbesTool();
            tool.OnActivate(null, null);
            active = true;
        }

        [TearDown]
        public void TearDown()
        {
            if (active)
                tool.OnDeactivate();
            active = false;
            // Closes A and B, whichever are still open: the last open scene cannot be closed, only replaced.
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            string jsonA = ProbeDraft.PathFor(ProbeDraft.Folder, PathA);
            if (File.Exists(jsonA)) File.Delete(jsonA);
            if (File.Exists(JsonB)) File.Delete(JsonB);
            string firstJson = ProbeDraft.PathFor(ProbeDraft.Folder, FirstPath);
            if (File.Exists(firstJson)) File.Delete(firstJson);
            if (Directory.Exists(ProbeDraft.Folder))
                foreach (string json in new[] { JsonB, firstJson })
                    foreach (var recovery in Directory.GetFiles(ProbeDraft.Folder, Path.GetFileName(json) + ".*.incoming.json"))
                        File.Delete(recovery);
            AssetDatabase.DeleteAsset(folder);
        }

        static Scene NewUntitled() => EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);

        // SetActiveScene answers false for the scene that is active already, as a scene just added is.
        static void Activate(Scene scene)
        {
            if (SceneManager.GetActiveScene() != scene)
                Assert.IsTrue(SceneManager.SetActiveScene(scene));
            Assert.AreEqual(scene, SceneManager.GetActiveScene());
        }

        ProbeDraft Select(Scene scene)
        {
            Activate(scene);
            // The same synchronization the tab performs at the start of its window draw.
            return tool.ReplaceDraft(SceneManager.GetActiveScene());
        }

        void Edit(ProbeDraft draft)
        {
            draft.Add(Vector3.right, "Room");
            int second = draft.Add(Vector3.up, "Room");
            draft.TogglePin(new[] { second });
            int removed = draft.Add(Vector3.forward, "Room");
            draft.Delete(new[] { removed });
            tool.DraftChanged();
        }

        static void CheckEdits(ProbeDraft draft)
        {
            CollectionAssert.AreEqual(new[] { Vector3.right, Vector3.up }, draft.probes.Select(probe => probe.position));
            CollectionAssert.AreEqual(new[] { true, false }, draft.probes.Select(probe => probe.pinned));
            CollectionAssert.AreEqual(new[] { Vector3.forward }, draft.deleted);
        }

        void CheckFile() => CheckFile(PathB);

        static void CheckFile(string scenePath)
        {
            Assert.IsTrue(File.Exists(ProbeDraft.PathFor(ProbeDraft.Folder, scenePath)), scenePath);
            var loaded = ProbeDraft.Load(scenePath);
            try { CheckEdits(loaded); }
            finally { Object.DestroyImmediate(loaded); }
        }

        [Test]
        public void SwitchingBackRestoresTheSameDraftAndFirstSaveWritesItsEdits()
        {
            var held = Select(b);
            Edit(held);
            Assert.IsEmpty(Select(a).probes);
            Assert.AreSame(held, Select(b));
            CheckEdits(held);

            Assert.IsTrue(EditorSceneManager.SaveScene(b, PathB));
            Assert.AreSame(held, Select(b));
            CheckFile();
        }

        [TestCase(true, false)]
        [TestCase(true, true)]
        [TestCase(false, true)]
        public void SavingAndClosingWritesBeforeAnotherDraw(bool switchToA, bool leaveTab)
        {
            var held = Select(b);
            Edit(held);
            if (switchToA)
                Select(a);
            if (leaveTab)
            {
                tool.OnDeactivate();
                active = false;
            }
            Assert.IsTrue(EditorSceneManager.SaveScene(b, PathB));
            Assert.IsTrue(EditorSceneManager.CloseScene(b, true));
            CheckFile();
            Assert.IsTrue(held == null);
        }

        [Test]
        public void ClosingAnUntitledSceneReleasesItsDraftWhileTheTabIsInactive()
        {
            var discarded = Select(b);
            Edit(discarded);
            tool.OnDeactivate();
            active = false;
            Assert.IsTrue(EditorSceneManager.CloseScene(b, true));
            Assert.IsTrue(discarded == null);
            Assert.IsFalse(File.Exists(JsonB));

            b = NewUntitled();
            Activate(b);
            tool.OnActivate(null, null);
            active = true;
            var fresh = Select(b);
            Assert.IsEmpty(fresh.probes);
            Assert.IsEmpty(fresh.deleted);
        }

        [TestCase(false, false)]
        [TestCase(true, false)]
        [TestCase(false, true)]
        [TestCase(true, true)]
        public void RepeatedSaveAsWritesBeforeAnotherDraw(bool switchScene, bool leaveTab)
        {
            var edited = Select(b);
            Edit(edited);
            if (switchScene)
                Select(a);
            if (leaveTab)
            {
                tool.OnDeactivate();
                active = false;
            }

            Assert.IsTrue(EditorSceneManager.SaveScene(b, FirstPath));
            Assert.IsTrue(EditorSceneManager.SaveScene(b, PathB));
            CheckFile(FirstPath);
            CheckFile();
            if (!leaveTab && !switchScene)
            {
                Assert.AreSame(edited, Select(b));
                CheckEdits(edited);
            }
            Assert.IsTrue(EditorSceneManager.CloseScene(b, true));
            CheckFile();
        }

        [TestCase(false)]
        [TestCase(true)]
        public void LeavingTheSceneOrTabBetweenSavesStillWritesTheSecondPath(bool leaveTab)
        {
            Edit(Select(b));
            Assert.IsTrue(EditorSceneManager.SaveScene(b, FirstPath));
            if (leaveTab)
            {
                tool.OnDeactivate();
                active = false;
            }
            else
                Select(a);
            Assert.IsTrue(EditorSceneManager.SaveScene(b, PathB));
            Assert.IsTrue(EditorSceneManager.CloseScene(b, true));
            CheckFile(FirstPath);
            CheckFile();
        }

        [Test]
        public void AlreadyNamedSceneFollowsSaveAsWhileTheTabIsInactive()
        {
            Edit(Select(a));
            tool.OnDeactivate();
            active = false;
            Assert.IsTrue(EditorSceneManager.SaveScene(a, PathB));
            Assert.IsTrue(EditorSceneManager.CloseScene(a, true));
            CheckFile(PathA);
            CheckFile();
        }

        [Test]
        public void ReopenedToolUsesLatestEditsWhenTheSameSceneIsSavedAs()
        {
            Edit(Select(b));
            Assert.IsTrue(EditorSceneManager.SaveScene(b, FirstPath));
            tool.OnDeactivate();
            active = false;
            tool = new LightProbesTool();
            tool.OnActivate(null, null);
            active = true;
            var current = Select(b);
            current.Add(Vector3.forward, "After reopening");
            tool.DraftChanged();
            Assert.IsTrue(EditorSceneManager.SaveScene(b, PathB));
            Assert.IsTrue(EditorSceneManager.CloseScene(b, true));
            var saved = ProbeDraft.Load(PathB);
            try { Assert.AreEqual("After reopening", saved.probes.Last().zone); }
            finally { Object.DestroyImmediate(saved); }
        }

        // The editor holds one untitled scene at a time: the second is opened once the first has a path.
        [Test]
        public void UntitledScenesOpenedInTurnKeepIndependentDrafts()
        {
            var first = Select(b);
            Edit(first);
            Assert.IsTrue(EditorSceneManager.SaveScene(b, FirstPath));
            var another = NewUntitled();
            try
            {
                var second = Select(another);
                Assert.AreNotSame(first, second);
                CheckFile(FirstPath);
                Assert.IsEmpty(second.probes);
                Assert.IsEmpty(second.deleted);
                second.Add(Vector3.forward, "Other room");
                tool.DraftChanged();
                CheckEdits(Select(b));

                // Saved while the tab shows the other scene.
                Assert.IsTrue(EditorSceneManager.SaveScene(another, PathB));
                CheckEdits(Select(b));
                var restored = Select(another);
                CollectionAssert.AreEqual(new[] { Vector3.forward }, restored.probes.Select(probe => probe.position));
                Assert.IsEmpty(restored.deleted);
            }
            finally { EditorSceneManager.CloseScene(another, true); }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void SaveAsCopyKeepsTheOpenSceneAndItsDraft(bool existingDestination)
        {
            var source = Select(b);
            Edit(source);
            Assert.IsTrue(EditorSceneManager.SaveScene(b, FirstPath));
            string originalJson = File.ReadAllText(source.FilePath);
            string destination = existingDestination ? SeedDestination() : null;

            Assert.IsTrue(EditorSceneManager.SaveScene(b, PathB, true));
            Assert.IsTrue(File.Exists(PathB));
            Assert.AreEqual(FirstPath, b.path);
            Assert.AreSame(source, Select(b));
            CheckEdits(source);
            Assert.AreEqual(originalJson, File.ReadAllText(source.FilePath));
            if (existingDestination)
                Assert.AreEqual(destination, File.ReadAllText(JsonB));
            else
                Assert.IsFalse(File.Exists(JsonB));
        }

        string SeedDestination() => SeedDraft(PathB);

        static string SeedDraft(string scenePath)
        {
            var prior = ProbeDraft.Create(scenePath);
            try
            {
                prior.Add(Vector3.forward, "Destination");
                prior.Save();
                return File.ReadAllText(prior.FilePath);
            }
            finally { Object.DestroyImmediate(prior); }
        }

        [Test]
        public void SaveAsKeepsExistingDestinationAndFlushesPendingSourceEdits()
        {
            var source = Select(a);
            string destination = SeedDestination();
            Edit(source);
            Assert.IsTrue(EditorSceneManager.SaveScene(a, PathB));
            CheckFile(PathA);
            Assert.AreEqual(destination, File.ReadAllText(JsonB));
            var current = Select(a);
            CollectionAssert.AreEqual(new[] { Vector3.forward }, current.probes.Select(probe => probe.position));
            Assert.IsEmpty(current.deleted);
        }

        [Test]
        public void CopyOfAnUntitledSceneKeepsItsEditsInMemoryUntilFirstSave()
        {
            var source = Select(b);
            Edit(source);
            string destination = SeedDestination();
            Assert.IsTrue(EditorSceneManager.SaveScene(b, PathB, true));
            Assert.IsEmpty(b.path);
            Assert.AreSame(source, Select(b));
            CheckEdits(source);
            Assert.AreEqual(destination, File.ReadAllText(JsonB));
            Assert.IsTrue(EditorSceneManager.SaveScene(b, FirstPath));
            CheckFile(FirstPath);
        }

        void CheckIncoming()
        {
            string recovery = Directory.GetFiles(ProbeDraft.Folder, Path.GetFileName(JsonB) + ".*.incoming.json").Single();
            var incoming = ProbeDraft.Create(PathB);
            try
            {
                JsonUtility.FromJsonOverwrite(File.ReadAllText(recovery), incoming);
                CheckEdits(incoming);
            }
            finally { Object.DestroyImmediate(incoming); }
        }

        [Test]
        public void FirstSaveOverAnExistingDraftPreservesBothSetsOfEdits()
        {
            Edit(Select(b));
            string destination = SeedDestination();
            Assert.IsTrue(EditorSceneManager.SaveScene(b, PathB));
            Assert.AreEqual(destination, File.ReadAllText(JsonB));
            CheckIncoming();
            Assert.AreEqual("Destination", Select(b).probes.Single().zone);
        }

        [UnityTest]
        public IEnumerator DestinationCreatedWhileRetryIsPendingSurvives()
        {
            Edit(Select(b));
            Assert.IsTrue(EditorSceneManager.SaveScene(b, FirstPath));
            Directory.CreateDirectory(JsonB);
            try
            {
                Assert.IsTrue(EditorSceneManager.SaveScene(b, PathB));
                Assert.IsTrue(EditorSceneManager.CloseScene(b, true));
            }
            finally { Directory.Delete(JsonB); }
            string destination = SeedDestination();
            double deadline = EditorApplication.timeSinceStartup + 10;
            string pattern = Path.GetFileName(JsonB) + ".*.incoming.json";
            while (Directory.GetFiles(ProbeDraft.Folder, pattern).Length == 0 && EditorApplication.timeSinceStartup < deadline)
                yield return null;
            Assert.AreEqual(destination, File.ReadAllText(JsonB));
            CheckFile(FirstPath);
            CheckIncoming();
        }

        [UnityTest]
        public IEnumerator BlockedSecondSaveRetriesAfterImmediateClose()
        {
            var source = Select(b);
            Edit(source);
            Assert.IsTrue(EditorSceneManager.SaveScene(b, FirstPath));
            Directory.CreateDirectory(JsonB);
            try
            {
                Assert.IsTrue(EditorSceneManager.SaveScene(b, PathB));
                Assert.AreSame(source, Select(b));
                CheckEdits(source);
                Assert.IsTrue(EditorSceneManager.CloseScene(b, true));
                Assert.IsTrue(source != null);
                CheckFile(FirstPath);
            }
            finally { Directory.Delete(JsonB); }

            double deadline = EditorApplication.timeSinceStartup + 10;
            while (source != null && EditorApplication.timeSinceStartup < deadline)
                yield return null;
            Assert.IsTrue(source == null);
            CheckFile();
        }

        [UnityTest]
        public IEnumerator SaveAsDuringFailedFirstWriteRetriesBothPathsIndependently()
        {
            var source = Select(b);
            Edit(source);
            string firstJson = ProbeDraft.PathFor(ProbeDraft.Folder, FirstPath);
            Directory.CreateDirectory(firstJson);
            try
            {
                Assert.IsTrue(EditorSceneManager.SaveScene(b, FirstPath));
                Assert.IsTrue(EditorSceneManager.SaveScene(b, PathB));
                var second = Select(b);
                CheckEdits(second);
                second.Add(Vector3.forward, "B only");
                tool.DraftChanged();
                Assert.IsTrue(EditorSceneManager.CloseScene(b, true));
            }
            finally { Directory.Delete(firstJson); }

            double deadline = EditorApplication.timeSinceStartup + 10;
            while (!File.Exists(firstJson) && EditorApplication.timeSinceStartup < deadline)
                yield return null;
            CheckFile(FirstPath);
            var loaded = ProbeDraft.Load(PathB);
            try { Assert.AreEqual("B only", loaded.probes.Last().zone); }
            finally { Object.DestroyImmediate(loaded); }
        }

        // The first write at First failed and another draft took First's file before the retry: the edits made since
        // go to First's recovery file, and Save As takes them to B instead of First's other draft.
        [Test]
        public void SaveAsAfterAFailedFirstWriteKeepsTheEditsWhenAnotherDraftTookTheOldPath()
        {
            var source = Select(b);
            Edit(source);
            string firstJson = ProbeDraft.PathFor(ProbeDraft.Folder, FirstPath);
            Directory.CreateDirectory(firstJson);
            try { Assert.IsTrue(EditorSceneManager.SaveScene(b, FirstPath)); }
            finally { Directory.Delete(firstJson); }
            string other = SeedDraft(FirstPath);
            var current = Select(b);
            Assert.AreSame(source, current);
            current.Add(Vector3.left, "Current");
            tool.DraftChanged();

            Assert.IsTrue(EditorSceneManager.SaveScene(b, PathB));

            Assert.AreEqual(other, File.ReadAllText(firstJson));
            Assert.AreEqual(1, Directory.GetFiles(ProbeDraft.Folder, Path.GetFileName(firstJson) + ".*.incoming.json").Length);
            var shown = Select(b);
            Assert.AreEqual(PathB, shown.scenePath);
            Assert.AreEqual("Current", shown.probes.Last().zone);
            var loaded = ProbeDraft.Load(PathB);
            try
            {
                Assert.AreEqual(3, loaded.probes.Count);
                Assert.AreEqual("Current", loaded.probes.Last().zone);
                Assert.IsFalse(loaded.probes.Any(probe => probe.zone == "Destination"));
            }
            finally { Object.DestroyImmediate(loaded); }
        }

        [UnityTest]
        public IEnumerator ABlockedFirstSaveOfAnInactiveSceneRetriesWithTheSameEdits()
        {
            var held = Select(b);
            Edit(held);
            Select(a);
            // A directory at the JSON destination makes the atomic rename fail on every OS.
            Directory.CreateDirectory(JsonB);
            try
            {
                Assert.IsTrue(EditorSceneManager.SaveScene(b, PathB));
                Assert.AreSame(held, Select(b));
                CheckEdits(held);
                Select(a);
                Assert.IsTrue(EditorSceneManager.CloseScene(b, true));
                Assert.IsTrue(held != null, "The failed write must survive closing the saved scene.");
                Directory.Delete(JsonB);
                double deadline = EditorApplication.timeSinceStartup + 10;
                while (held != null && EditorApplication.timeSinceStartup < deadline)
                    yield return null;
                Assert.IsTrue(held == null, "The editor update should release the parked draft after the retry succeeds.");
                CheckFile();
            }
            finally
            {
                if (Directory.Exists(JsonB))
                    Directory.Delete(JsonB);
                // Drain a pending write even when an assertion failed before the normal retry.
                if (held != null && b.IsValid() && b.isLoaded && b.path == PathB)
                {
                    Select(b);
                    Select(a);
                }
            }
        }
    }
}
