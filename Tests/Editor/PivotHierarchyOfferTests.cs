// PivotHierarchyOfferTests.cs — a refusal's continuation belongs to the model and draft that
// produced it, including the gap between a button click and its delayed callback.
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
        string folder;

        [TearDown]
        public void Cleanup()
        {
            foreach (var scene in scenes)
                if (scene.IsValid() && scene.isLoaded) EditorSceneManager.CloseScene(scene, true);
            scenes.Clear();
            if (folder != null) AssetDatabase.DeleteAsset(folder);
            folder = null;
        }

        static T Get<T>(PivotTool tool, string field)
            => (T)typeof(PivotTool).GetField(field, Private).GetValue(tool);

        static void Set(PivotTool tool, string field, object value)
            => typeof(PivotTool).GetField(field, Private).SetValue(tool, value);

        static object Call(PivotTool tool, string method, params object[] arguments)
            => typeof(PivotTool).GetMethods(Private).Single(m => m.Name == method && m.GetParameters().Length == arguments.Length)
                .Invoke(tool, arguments);

        static bool Stands(PivotTool tool) => (bool)Call(tool, "OfferStands");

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

        static PivotTool Offered(bool save, bool drops = false)
        {
            var tool = new PivotTool();
            Set(tool, "target", Target(ModelA));
            RemoveHolder(tool);
            Set(tool, "offerModel", ModelA);
            Set(tool, "offerSteps", Removal);
            Set(tool, save ? "saveOffer" : "dropOffer", new List<string> { "Assets/OnlyA.unity" });
            Set(tool, "saveOfferDrops", drops);
            return tool;
        }

        static void NoOffer(PivotTool tool)
        {
            Assert.IsFalse(Stands(tool));
            Assert.IsNull(Get<List<string>>(tool, "dropOffer"));
            Assert.IsNull(Get<List<string>>(tool, "saveOffer"));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void AnotherFbxWithIdenticalStepsCannotUseTheOffer(bool save)
        {
            var tool = Offered(save);
            Assert.IsTrue(Stands(tool));
            Set(tool, "target", Target(ModelB));
            RemoveHolder(tool);
            NoOffer(tool);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ReadingTheSameModelAndDraftKeepsTheOffer(bool save)
        {
            var tool = Offered(save);
            var original = Get<PivotHierarchyDraft>(tool, "draft");
            Set(tool, "target", Target(ModelA));
            Call(tool, "ReadDraft");
            Assert.AreSame(original, Get<PivotHierarchyDraft>(tool, "draft"));
            Assert.IsTrue(Stands(tool));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void EditingTheStepsRevokesTheOfferWithoutChangingTheDraft(bool save)
        {
            var tool = Offered(save);
            var draft = Get<PivotHierarchyDraft>(tool, "draft");
            Assert.IsNull(draft.Rename(3, "Other"));
            NoOffer(tool);
            Assert.AreSame(draft, Get<PivotHierarchyDraft>(tool, "draft"));
            Assert.IsTrue(draft.Changed);
            Assert.IsNull(draft.Rename(3, "Box"));
            Assert.IsFalse(Stands(tool), "restoring the same steps cannot revive a revoked offer");
        }

        [TestCase(false)]
        [TestCase(true)]
        public void RevertingAndRecreatingIdenticalStepsNeedsANewOffer(bool save)
        {
            var tool = Offered(save);
            Set(tool, "draft", null); // The Revert button rebuilds the draft before the next repaint.
            RemoveHolder(tool);
            NoOffer(tool);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void AChangedSourceTreeRevokesEvenAnIdenticalRemoval(bool save)
        {
            var tool = Offered(save);
            var reread = Target(ModelA);
            reread.nodes.Add(new PivotNode { name = "AddedInSource", parent = 0 });
            Set(tool, "target", reread);
            RemoveHolder(tool);
            NoOffer(tool);
        }

        [Test]
        public void LosingTheTargetRevokesTheOfferBeforeAnotherRepaint()
        {
            var tool = Offered(false);
            Call(tool, "ReadTarget", null, null, null, null, "No model selected");
            Set(tool, "target", Target(ModelA));
            Call(tool, "ReadDraft");
            NoOffer(tool);
        }

        [Test]
        public void MissingDraftCannotLeaveARevocableOfferBehind()
        {
            var tool = Offered(false);
            var draft = Get<PivotHierarchyDraft>(tool, "draft");
            Set(tool, "draft", null);
            NoOffer(tool);
            Set(tool, "draft", draft);
            Assert.IsFalse(Stands(tool));
        }

        [Test]
        public void ClosingTheWindowRevokesDelayedContinuation()
        {
            var tool = Offered(false);
            var files = Get<List<string>>(tool, "dropOffer");
            tool.OnWindowClosing();
            Assert.DoesNotThrow(() => Call(tool, "DropUsesAndWrite", files));
            NoOffer(tool);
        }

        [Test]
        public void AQueuedDropCannotConsumeANewerOfferEvenWithTheSameFiles()
        {
            var tool = Offered(false);
            var old = Get<List<string>>(tool, "dropOffer");
            var current = new List<string>(old);
            Set(tool, "dropOffer", current);
            Set(tool, "stale", false);
            Assert.DoesNotThrow(() => Call(tool, "DropUsesAndWrite", old));
            Assert.IsFalse(tool.Busy);
            Assert.AreSame(current, Get<List<string>>(tool, "dropOffer"));
            Assert.IsTrue(Stands(tool), "the newer offer still needs its own click");
        }

        [TestCase("model", false)]
        [TestCase("model", true)]
        [TestCase("steps", false)]
        [TestCase("replaced offer", false)]
        [TestCase("drop permission", true)]
        public void AStaleSaveCallbackLeavesTheSavedSceneAndItsUnsavedChangesAlone(string change, bool drops)
        {
            var tool = Offered(true, drops);
            var (scene, path, before) = DirtySavedScene();
            var offered = new List<string> { path };
            Set(tool, "saveOffer", offered);
            Assert.IsTrue(Stands(tool));

            if (change == "model") Set(tool, "target", Target(ModelB));
            else if (change == "steps") Assert.IsNull(Get<PivotHierarchyDraft>(tool, "draft").Rename(3, "Other"));
            else if (change == "replaced offer") Set(tool, "saveOffer", new List<string> { path });
            else Set(tool, "saveOfferDrops", false);

            var currentOffer = Get<List<string>>(tool, "saveOffer");
            Call(tool, "SaveScenesAndWrite", offered, drops);
            CollectionAssert.AreEqual(before, File.ReadAllBytes(path), "the queued action must not save the old scene");
            Assert.IsTrue(scene.isDirty, "the user's unsaved changes are still unsaved");
            Assert.AreEqual("Unsaved", scene.GetRootGameObjects().Single().name);
            Assert.IsTrue(Get<PivotHierarchyDraft>(tool, "draft").Changed);
            if (change == "replaced offer") Assert.AreSame(currentOffer, Get<List<string>>(tool, "saveOffer"));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ACurrentSaveOfferStillSavesItsNamedScene(bool drops)
        {
            var tool = Offered(true, drops);
            var (scene, path, before) = DirtySavedScene();
            var offered = new List<string> { path };
            Set(tool, "saveOffer", offered);
            // The initial stale read blocks the following FBX write; this test isolates the scene-save action.
            Call(tool, "SaveScenesAndWrite", offered, drops);
            Assert.IsFalse(scene.isDirty);
            Assert.IsFalse(before.SequenceEqual(File.ReadAllBytes(path)));
            Assert.IsTrue(EditorSceneManager.CloseScene(scene, true));
            var reopened = EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);
            scenes.Add(reopened);
            Assert.AreEqual("Unsaved", reopened.GetRootGameObjects().Single().name);
            Assert.IsNull(Get<List<string>>(tool, "saveOffer"));
            // The blocked write is said, not left silent.
            StringAssert.StartsWith("Scenes saved, but the hierarchy was not written", Get<string>(tool, "resultLine"));
        }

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
        public void ADeferredDropRechecksTheModelBeforePlanning()
        {
            var tool = Offered(false);
            Set(tool, "target", Target(ModelB));
            Set(tool, "stale", false);
            // No model objects are needed: a revoked permission must stop before inspecting them or starting a job.
            Assert.DoesNotThrow(() => Call(tool, "StartHierarchyWrite", true));
            Assert.IsFalse(tool.Busy);
            NoOffer(tool);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ALateRefusalOffersContinuationOnlyForTheSubmittedDraft(bool save)
        {
            var tool = Offered(false);
            var submitted = Get<PivotHierarchyDraft>(tool, "draft");
            var outcome = new FbxNodeRename.Outcome { refusal = "test refusal" };
            (save ? outcome.unsavedScenes : outcome.droppable).Add("Assets/OnlyA.unity");
            Call(tool, "RefusedHierarchy", outcome, false, Removal, ModelA, submitted);
            Assert.IsTrue(Stands(tool));
            CollectionAssert.AreEqual(new[] { "Assets/OnlyA.unity" }, Get<List<string>>(tool, save ? "saveOffer" : "dropOffer"));

            Set(tool, "draft", null);
            RemoveHolder(tool); // Same model and steps, but the old draft was discarded.
            Call(tool, "RefusedHierarchy", outcome, false, Removal, ModelA, submitted);
            NoOffer(tool);
        }

        [Test]
        public void ALateRefusalForAnotherModelDoesNotInstallItsOffer()
        {
            var tool = Offered(false);
            var submitted = Get<PivotHierarchyDraft>(tool, "draft");
            Set(tool, "target", Target(ModelB));
            var current = RemoveHolder(tool);
            var outcome = new FbxNodeRename.Outcome { refusal = "A has overrides" };
            outcome.droppable.Add("Assets/OnlyA.prefab");
            Call(tool, "RefusedHierarchy", outcome, false, Removal, ModelA, submitted);
            NoOffer(tool);
            Assert.AreSame(current, Get<PivotHierarchyDraft>(tool, "draft"));
        }

        [Test]
        public void CompletingAWrittenModelDoesNotDiscardAnotherModelsDraft()
        {
            var tool = Offered(false);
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
            var tool = Offered(false);
            var submitted = Get<PivotHierarchyDraft>(tool, "draft");
            Call(tool, "TookHierarchy", null, new OperationCanceledException(), false, Removal, ModelA, submitted);
            Assert.AreSame(submitted, Get<PivotHierarchyDraft>(tool, "draft"));
            Call(tool, "TookHierarchy", new FbxNodeRename.Outcome { renamed = 1 }, null, false, Removal, ModelA, submitted);
            Assert.IsNull(Get<PivotHierarchyDraft>(tool, "draft"));
        }
#endif
    }
}
