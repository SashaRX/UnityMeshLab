using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

namespace SashaRX.MeshLab.Tests
{
    /// <summary>
    /// The Visibility tab's record of what it turned off: kept per scene under a folder, an entry per object, read back
    /// whole; nothing kept for a scene never saved.
    /// </summary>
    public sealed class VisibilityHiddenRecordTests
    {
        const string Scene = "Assets/Levels/Level_A.unity";
        string folder;

        [SetUp]
        public void SetUp() => folder = Path.Combine(Path.GetTempPath(), "MeshLabVisibilityHidden_" + System.Guid.NewGuid().ToString("N"));

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }

        static VisibilityHiddenRecord.Entry Entry(string id, params string[] renderers) =>
            new VisibilityHiddenRecord.Entry { id = id, name = id, path = "Root/" + id, state = "Never seen", when = "2026-12-08T10:00:00.0000000Z", renderers = renderers.ToList() };

        [Test]
        public void AnObjectTurnedOffAgainKeepsOneEntryWithEveryRendererTheTabTurnedOff()
        {
            var record = VisibilityHiddenRecord.Load(folder, Scene);
            record.Add(Entry("A", "r1"));
            var again = Entry("A", "r2");
            again.state = "Mostly hidden";
            record.Add(again);
            record.Add(Entry("B", "r3"));
            Assert.AreEqual(2, record.entries.Count);
            var a = record.entries.Single(e => e.id == "A");
            Assert.AreEqual("Mostly hidden", a.state);
            CollectionAssert.AreEquivalent(new[] { "r1", "r2" }, a.renderers);
        }

        [Test]
        public void RemoveDropsOnlyThatObject()
        {
            var record = VisibilityHiddenRecord.Load(folder, Scene);
            record.Add(Entry("A", "r1"));
            record.Add(Entry("B", "r2"));
            Assert.IsTrue(record.Remove("A"));
            Assert.IsFalse(record.Remove("A"));
            Assert.AreEqual("B", record.entries.Single().id);
        }

        [Test]
        public void RenderersTurnedOnLeaveTheEntryAndTheLastTakesItAlong()
        {
            var record = VisibilityHiddenRecord.Load(folder, Scene);
            record.Add(Entry("A", "lod0", "lod1"));
            record.Add(Entry("A", "root"));
            Assert.IsTrue(record.RemoveRenderers("A", new[] { "lod0", "lod1" }));
            CollectionAssert.AreEqual(new[] { "root" }, record.entries.Single().renderers, "The other result's renderer stays recorded.");
            Assert.IsFalse(record.RemoveRenderers("A", new[] { "lod0" }));
            Assert.IsTrue(record.RemoveRenderers("A", new[] { "root" }));
            Assert.AreEqual(0, record.entries.Count);
            Assert.IsFalse(record.RemoveRenderers("B", new[] { "x" }));
        }

        [Test]
        public void SaveAsCarriesTheEntriesOverToTheNewSceneGuid()
        {
            const string oldGuid = "0123456789abcdef0123456789abcdef", newGuid = "fedcba9876543210fedcba9876543210";
            var old = VisibilityHiddenRecord.Load(folder, Scene);
            old.Add(Entry($"GlobalObjectId_V1-2-{oldGuid}-111-0", $"GlobalObjectId_V1-2-{oldGuid}-222-0"));
            var copy = VisibilityHiddenRecord.Load(folder, "Assets/Levels/Level_A_Copy.unity");
            copy.TakeFrom(old, oldGuid, newGuid);
            var entry = copy.entries.Single();
            Assert.AreEqual($"GlobalObjectId_V1-2-{newGuid}-111-0", entry.id);
            CollectionAssert.AreEqual(new[] { $"GlobalObjectId_V1-2-{newGuid}-222-0" }, entry.renderers);
            Assert.AreEqual($"GlobalObjectId_V1-2-{oldGuid}-111-0", old.entries.Single().id, "The old scene keeps its own record.");
            Assert.AreEqual("plain", VisibilityHiddenRecord.Rebind("plain", oldGuid, newGuid));
        }

        [Test]
        public void ARecordIsReadBackAsSaved()
        {
            var record = VisibilityHiddenRecord.Load(folder, Scene);
            record.Add(Entry("A", "r1", "r2"));
            record.Add(Entry("B"));
            record.Save(folder);
            var loaded = VisibilityHiddenRecord.Load(folder, Scene);
            Assert.AreEqual(2, loaded.entries.Count);
            var a = loaded.entries.Single(e => e.id == "A");
            CollectionAssert.AreEqual(new[] { "r1", "r2" }, a.renderers);
            Assert.AreEqual("Root/A", a.path);
            Assert.AreEqual("Never seen", a.state);
            Assert.IsNotNull(loaded.entries.Single(e => e.id == "B").renderers);
            Assert.AreEqual(0, VisibilityHiddenRecord.Load(folder, "Assets/Levels/Level_B.unity").entries.Count, "Each scene has its own record.");
        }

        [Test]
        public void ARendererLeftOnForItsShadowIsRememberedWithTheModeItHad()
        {
            var entry = Entry("A", "r1", "r2");
            entry.shadows.Add(new VisibilityHiddenRecord.KeptShadow { renderer = "r1", former = (int)ShadowCastingMode.TwoSided });
            var record = VisibilityHiddenRecord.Load(folder, Scene);
            record.Add(entry);
            record.Add(Entry("A", "r3"));
            record.Save(folder);

            var loaded = VisibilityHiddenRecord.Load(folder, Scene);
            var a = loaded.entries.Single();
            Assert.AreEqual(ShadowCastingMode.TwoSided, a.Former("r1"));
            Assert.AreEqual(ShadowCastingMode.ShadowsOnly, a.Former("r2"), "Turned off whole: there is no former mode to give back.");
            loaded.RemoveRenderers("A", new[] { "r1" });
            Assert.AreEqual(0, a.shadows.Count);
        }

        [Test]
        public void ARecordOfBeforeShadowsWereKeptIsStillRead()
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(VisibilityHiddenRecord.PathFor(folder, Scene), "{\"entries\":[{\"id\":\"A\",\"renderers\":[\"r1\"],\"name\":\"A\",\"path\":\"A\",\"state\":\"Never seen\",\"when\":\"\"}]}");
            var a = VisibilityHiddenRecord.Load(folder, Scene).entries.Single();
            Assert.AreEqual(ShadowCastingMode.ShadowsOnly, a.Former("r1"));
        }

        [Test]
        public void AnEmptyRecordLeavesNoFile()
        {
            var record = VisibilityHiddenRecord.Load(folder, Scene);
            record.Add(Entry("A", "r1"));
            record.Save(folder);
            string path = VisibilityHiddenRecord.PathFor(folder, Scene);
            Assert.IsTrue(File.Exists(path));
            record.Remove("A");
            record.Save(folder);
            Assert.IsFalse(File.Exists(path));
        }

        [Test]
        public void AFileThatNamesAnObjectTwiceIsReadAsOneEntry()
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(VisibilityHiddenRecord.PathFor(folder, Scene), "{\"entries\":[{\"id\":\"A\",\"renderers\":[\"r1\"]},{\"id\":\"A\",\"renderers\":[\"r2\"]}]}");
            var record = VisibilityHiddenRecord.Load(folder, Scene);
            CollectionAssert.AreEquivalent(new[] { "r1", "r2" }, record.entries.Single().renderers);
            Assert.IsTrue(record.Remove("A"));
            Assert.IsEmpty(record.entries);
        }

        [Test]
        public void TheIdsOfManyObjectsAreAskedForAFewAStep()
        {
            var objects = new List<Object>();
            for (int i = 0; i < 2 * VisibilityHiddenRecord.IdsAtOnce + 1; i++) objects.Add(new GameObject("Asked " + i));
            var ids = new Dictionary<Object, string>();
            try
            {
                using (var steps = VisibilityHiddenRecord.Asking(objects, ids))
                {
                    Assert.IsTrue(steps.MoveNext());
                    Assert.AreEqual(VisibilityHiddenRecord.IdsAtOnce, ids.Count);
                    // Deleted by the user while the editor is live.
                    Object.DestroyImmediate(objects[objects.Count - 1]);
                    Assert.IsTrue(steps.MoveNext());
                    while (steps.MoveNext()) Assert.LessOrEqual(steps.Current, 1f);
                }
                Assert.AreEqual(2 * VisibilityHiddenRecord.IdsAtOnce, ids.Count, "Every one that is there.");
            }
            finally
            {
                foreach (var asked in objects)
                    if (asked != null) Object.DestroyImmediate(asked);
            }
        }

        [Test]
        public void ADamagedFileIsSetAsideAndReadAsEmpty()
        {
            Directory.CreateDirectory(folder);
            string path = VisibilityHiddenRecord.PathFor(folder, Scene);
            File.WriteAllText(path, "{\"entries\": 5}");
            var loaded = VisibilityHiddenRecord.Load(folder, Scene);
            Assert.AreEqual(0, loaded.entries.Count);
            Assert.IsFalse(File.Exists(path), "The damaged file is moved out of the way, not overwritten.");
            Assert.AreEqual(1, Directory.GetFiles(folder).Length, "The damaged file is kept beside.");
        }

        [Test]
        public void ASceneNeverSavedKeepsNothing()
        {
            var record = VisibilityHiddenRecord.Load(folder, "");
            record.Add(Entry("A", "r1"));
            record.Save(folder);
            Assert.IsFalse(Directory.Exists(folder) && Directory.GetFiles(folder).Length > 0);

            // A scene of its own, never saved (an additive one is refused while the runner's untitled scene is unsaved);
            // the scenes open before it come back after, where they were saved.
            var setup = EditorSceneManager.GetSceneManagerSetup();
            for (int i = 0; i < UnityEngine.SceneManagement.SceneManager.sceneCount; i++)
                Assume.That(UnityEngine.SceneManagement.SceneManager.GetSceneAt(i).isDirty, Is.False, "an open scene has unsaved changes a new scene would drop");
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var go = new GameObject("Unsaved");
            try
            {
                var renderer = go.AddComponent<MeshRenderer>();
                Assert.IsNull(VisibilityHiddenRecord.IdOf(go));
                var ids = new Dictionary<Object, string>();
                VisibilityHiddenRecord.Ask(new Object[] { go, renderer }, ids);
                Assert.IsNull(VisibilityHiddenRecord.EntryFor(go, new List<Renderer> { renderer }, "Unsaved", "Never seen", ids));
            }
            finally
            {
                Object.DestroyImmediate(go);
                // An untitled scene has no path to open again; every saved one comes back, one of them active.
                var saved = setup.Where(s => !string.IsNullOrEmpty(s.path) && File.Exists(s.path)).ToArray();
                if (saved.Length > 0)
                {
                    if (!saved.Any(s => s.isActive)) saved[0].isActive = true;
                    saved.First(s => s.isActive).isLoaded = true;
                    EditorSceneManager.RestoreSceneManagerSetup(saved);
                }
            }
        }
    }
}
