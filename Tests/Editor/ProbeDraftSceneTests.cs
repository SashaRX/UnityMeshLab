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
        Scene original, a, b;
        string folder;
        LightProbesTool tool;
        bool active;

        string PathA => folder + "/A.unity";
        string PathB => folder + "/B.unity";
        string JsonB => ProbeDraft.PathFor(ProbeDraft.Folder, PathB);

        [SetUp]
        public void SetUp()
        {
            original = SceneManager.GetActiveScene();
            string name = "MeshLabProbeScenes_" + System.Guid.NewGuid().ToString("N");
            folder = "Assets/" + name;
            AssetDatabase.CreateFolder("Assets", name);
            a = NewUntitled();
            Assert.IsTrue(EditorSceneManager.SaveScene(a, PathA));
            b = NewUntitled();
            Assert.IsTrue(SceneManager.SetActiveScene(b));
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
            if (original.IsValid() && original.isLoaded)
                SceneManager.SetActiveScene(original);
            if (b.IsValid() && b.isLoaded)
                EditorSceneManager.CloseScene(b, true);
            if (a.IsValid() && a.isLoaded)
                EditorSceneManager.CloseScene(a, true);
            string jsonA = ProbeDraft.PathFor(ProbeDraft.Folder, PathA);
            if (File.Exists(jsonA)) File.Delete(jsonA);
            if (File.Exists(JsonB)) File.Delete(JsonB);
            AssetDatabase.DeleteAsset(folder);
        }

        static Scene NewUntitled() => EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);

        ProbeDraft Select(Scene scene)
        {
            Assert.IsTrue(SceneManager.SetActiveScene(scene));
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

        void CheckFile()
        {
            Assert.IsTrue(File.Exists(JsonB), "First save must create B's draft JSON.");
            var loaded = ProbeDraft.Load(PathB);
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
            Assert.IsTrue(SceneManager.SetActiveScene(b));
            tool.OnActivate(null, null);
            active = true;
            var fresh = Select(b);
            Assert.IsEmpty(fresh.probes);
            Assert.IsEmpty(fresh.deleted);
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
