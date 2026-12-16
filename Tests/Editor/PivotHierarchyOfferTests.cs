// PivotHierarchyOfferTests.cs — the hierarchy write goes on past what it settles itself: the scenes that refused it
// are saved and the write run again, but only for the model and the steps it was refused for, including the gap
// between the refusal and its delayed save.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.UnityMeshLab.Tests
{
    public class PivotHierarchyOfferTests
    {
        const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        const string ModelA = "Assets/__PivotOffer_A.fbx", ModelB = "Assets/__PivotOffer_B.fbx";
        const string Removal = "remove 'Holder[0]'";
        readonly List<Scene> scenes = new List<Scene>();
        string folder, backupRoot;

        [TearDown]
        public void Cleanup()
        {
            foreach (var scene in scenes)
                if (scene.IsValid() && scene.isLoaded) EditorSceneManager.CloseScene(scene, true);
            scenes.Clear();
            if (folder != null) AssetDatabase.DeleteAsset(folder);
            folder = null;
            if (backupRoot != null && Directory.Exists(backupRoot)) Directory.Delete(backupRoot, true);
            backupRoot = null;
        }

        static T Get<T>(PivotTool tool, string field)
            => (T)typeof(PivotTool).GetField(field, Private).GetValue(tool);

        static void Set(PivotTool tool, string field, object value)
            => typeof(PivotTool).GetField(field, Private).SetValue(tool, value);

        static object Call(PivotTool tool, string method, params object[] arguments)
            => typeof(PivotTool).GetMethods(Private).Single(m => m.Name == method && m.GetParameters().Length == arguments.Length)
                .Invoke(tool, arguments);

        static PivotTarget Target(string path)
        {
            var target = new PivotTarget { fbxPath = path };
            target.nodes.Add(new PivotNode { name = "Root", parent = -1 });
            target.nodes.Add(new PivotNode { name = "Holder", parent = 0 });
            target.nodes.Add(new PivotNode { name = "Pin", parent = 1, hasMesh = true });
            target.nodes.Add(new PivotNode { name = "Box", parent = 0, hasMesh = true });
            return target;
        }

        static PivotHierarchyDraft RemoveHolder(PivotTool tool)
        {
            Call(tool, "ReadDraft");
            var draft = Get<PivotHierarchyDraft>(tool, "draft");
            Assert.IsNull(draft.Delete(1, false));
            Assert.AreEqual(Removal, string.Join("\n", draft.Steps(out _).Select(s => s.ToString())));
            return draft;
        }

        static PivotTool Drafted()
        {
            var tool = new PivotTool();
            Set(tool, "target", Target(ModelA));
            RemoveHolder(tool);
            return tool;
        }

#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
        [TestCase("model")]
        [TestCase("steps")]
        [TestCase("draft")]
        public void AStaleSaveLeavesTheSceneAndItsUnsavedChangesAlone(string change)
        {
            var tool = Drafted();
            var (scene, path, before) = DirtySavedScene();
            using var backup = BackedUpScene(path);
            try
            {
                if (change == "model") { Set(tool, "target", Target(ModelB)); RemoveHolder(tool); }
                else if (change == "steps") Assert.IsNull(Get<PivotHierarchyDraft>(tool, "draft").Rename(3, "Other"));
                else Set(tool, "draft", null);

                Assert.IsTrue(Directory.Exists(backup.Folder), "The worker's scene copy exists before its continuation.");
                var saved = (bool)Call(tool, "SaveScenesAndWriteAgain", new List<string> { path }, Removal, ModelA, backup);
                Assert.IsFalse(saved);
                CollectionAssert.AreEqual(before, File.ReadAllBytes(path), "the delayed save must not save the scene for other steps");
                Assert.IsTrue(scene.isDirty, "the user's unsaved changes are still unsaved");
                Assert.AreEqual("Unsaved", scene.GetRootGameObjects().Single().name);
                Assert.IsFalse(Directory.Exists(backup.Folder), "A stale continuation discards only its unused backup.");
            }
            finally { tool.OnWindowClosing(); }
        }

        [Test]
        public void TheSceneThatRefusedTheWriteIsSaved()
        {
            var tool = Drafted();
            var (scene, path, before) = DirtySavedScene();
            using var backup = BackedUpScene(path);
            try
            {
                // The initial stale read blocks the following FBX write; this test isolates the scene save.
                Call(tool, "SaveScenesAndWriteAgain", new List<string> { path }, Removal, ModelA, backup);
                Assert.IsFalse(scene.isDirty);
                Assert.IsFalse(before.SequenceEqual(File.ReadAllBytes(path)));
                CollectionAssert.AreEqual(before, File.ReadAllBytes(Path.Combine(backup.Folder, "files", path)),
                    "The scene's copy before the automatic save survives the blocked FBX write.");
                Assert.IsTrue(EditorSceneManager.CloseScene(scene, true));
                var reopened = EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);
                scenes.Add(reopened);
                Assert.AreEqual("Unsaved", reopened.GetRootGameObjects().Single().name);
            }
            finally { tool.OnWindowClosing(); }
        }

        FileBackup BackedUpScene(string path)
        {
            // Mirror this test's scene and .meta in a private project root. FileBackup's retention then cannot prune
            // the user's real Library/MeshLab/Backups; the live scene is still saved through EditorSceneManager.
            backupRoot = Path.Combine(Path.GetTempPath(), "MeshLabOfferBackup_" + Guid.NewGuid().ToString("N"));
            string mirrored = Path.Combine(backupRoot, path);
            Directory.CreateDirectory(Path.GetDirectoryName(mirrored));
            File.Copy(path, mirrored);
            File.Copy(path + ".meta", mirrored + ".meta");
            var backup = FileBackup.Detached("scene-save regression", ModelA, backupRoot);
            backup.Add(path); // The worker has already copied the scene before it queues SaveScenesAndWriteAgain.
            return backup;
        }
#endif

        (Scene scene, string path, byte[] before) DirtySavedScene()
        {
            if (folder == null)
            {
                folder = "Assets/MeshLabOffer_" + Guid.NewGuid().ToString("N");
                AssetDatabase.CreateFolder("Assets", folder.Substring("Assets/".Length));
            }
            var previous = SceneManager.GetActiveScene();
            // The runner's own scene is untitled and changed, and the editor refuses a second untitled scene beside it:
            // the scene starts as an empty file and opens additively.
            string path = folder + "/Saved.unity";
            File.WriteAllText(path, "%YAML 1.1\n%TAG !u! tag:unity3d.com,2011:\n");
            AssetDatabase.ImportAsset(path);
            var scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);
            scenes.Add(scene);
            try
            {
                Assert.IsTrue(SceneManager.SetActiveScene(scene));
                var root = new GameObject("Saved");
                Assert.IsTrue(EditorSceneManager.SaveScene(scene, path));
                byte[] before = File.ReadAllBytes(path);
                root.name = "Unsaved";
                EditorSceneManager.MarkSceneDirty(scene);
                return (scene, path, before);
            }
            finally
            {
                if (previous.IsValid() && previous.isLoaded) SceneManager.SetActiveScene(previous);
            }
        }

#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
        [Test]
        public void ClosingTheWindowRevokesItsAlreadyQueuedAutomaticSceneSave()
        {
            var tool = Drafted();
            var submitted = Get<PivotHierarchyDraft>(tool, "draft");
            var target = Get<PivotTarget>(tool, "target");
            var (scene, path, before) = DirtySavedScene();
            var outcome = new FbxNodeRename.Outcome { refusal = "the scene has unsaved changes" };
            outcome.unsavedScenes.Add(path);
            var previous = EditorApplication.delayCall?.GetInvocationList() ?? Array.Empty<Delegate>();
            var queued = Array.Empty<EditorApplication.CallbackFunction>();
            try
            {
                // Take the actual callback registered by TookHierarchy/Later, without invoking other tools' callbacks.
                Call(tool, "TookHierarchy", outcome, null, false, Removal, ModelA, submitted);
                queued = (EditorApplication.delayCall?.GetInvocationList() ?? Array.Empty<Delegate>())
                    .Except(previous).Cast<EditorApplication.CallbackFunction>().ToArray();
                Assert.AreEqual(1, queued.Length, "The refusal must really queue the automatic continuation.");
                CollectionAssert.AreEqual(before, File.ReadAllBytes(path), "The queued save has not run yet.");

                tool.OnWindowClosing();
                Assert.AreSame(target, Get<PivotTarget>(tool, "target"));
                Assert.AreSame(submitted, Get<PivotHierarchyDraft>(tool, "draft"),
                    "The model and draft still match: closing the window must revoke the callback on its own.");
                foreach (var callback in queued)
                {
                    EditorApplication.delayCall -= callback;
                    callback(); // A callback already queued before the close can still be delivered afterwards.
                }

                CollectionAssert.AreEqual(before, File.ReadAllBytes(path), "A closed window must not save the scene.");
                Assert.IsTrue(scene.isDirty, "The user's changes must remain unsaved.");
                Assert.AreEqual("Unsaved", scene.GetRootGameObjects().Single().name);
                Assert.IsFalse(tool.Busy, "A closed window must not start another hierarchy write.");
            }
            finally
            {
                foreach (var callback in queued) EditorApplication.delayCall -= callback;
                tool.OnWindowClosing();
            }
        }

        [Test]
        public void ARefusalIsSaidWithoutAnOfferToGoOn()
        {
            var tool = Drafted();
            var submitted = Get<PivotHierarchyDraft>(tool, "draft");
            var outcome = new FbxNodeRename.Outcome { refusal = "test refusal" };
            Call(tool, "TookHierarchy", outcome, null, true, Removal, ModelA, submitted);
            Assert.AreEqual("Nothing written: test refusal", Get<string>(tool, "resultLine"));
            Assert.AreSame(submitted, Get<PivotHierarchyDraft>(tool, "draft"), "a refused write keeps the draft for another try");
        }

        [Test]
        public void CompletingAWrittenModelDoesNotDiscardAnotherModelsDraft()
        {
            var tool = Drafted();
            var submitted = Get<PivotHierarchyDraft>(tool, "draft");
            Set(tool, "target", Target(ModelB));
            var current = RemoveHolder(tool);
            Call(tool, "TookHierarchy", new FbxNodeRename.Outcome { renamed = 1 }, null, false, Removal, ModelA, submitted);
            Assert.AreSame(current, Get<PivotHierarchyDraft>(tool, "draft"));
            Assert.IsTrue(current.Changed);
        }

        [Test]
        public void CompletingTheSubmittedDraftClearsItButCancellationKeepsIt()
        {
            var tool = Drafted();
            var submitted = Get<PivotHierarchyDraft>(tool, "draft");
            Call(tool, "TookHierarchy", null, new OperationCanceledException(), false, Removal, ModelA, submitted);
            Assert.AreSame(submitted, Get<PivotHierarchyDraft>(tool, "draft"));
            Call(tool, "TookHierarchy", new FbxNodeRename.Outcome { renamed = 1 }, null, false, Removal, ModelA, submitted);
            Assert.IsNull(Get<PivotHierarchyDraft>(tool, "draft"));
        }
#endif
    }
}
