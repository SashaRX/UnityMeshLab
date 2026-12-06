using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.UnityMeshLab.Tests
{
    // Both the list action and a row's Off button end at SetRenderers. Exercise that
    // mutation boundary without a modal dialog or any authored scene/prefab assets.
    [NonParallelizable]
    public sealed class VisibilityTurnOffTests
    {
        const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        Scene previous, temporary;
        VisibilityTool tool;
        VisibilityResult result;
        GameObject root;
        Renderer[] renderers;
        BoxCollider collider;

        [SetUp]
        public void CreateTemporaryObjects()
        {
            previous = SceneManager.GetActiveScene();
            temporary = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
            SceneManager.SetActiveScene(temporary);
            root = new GameObject("Visibility turn-off fixture");
            collider = root.AddComponent<BoxCollider>();
            renderers = new Renderer[2];
            for (int i = 0; i < renderers.Length; i++)
            {
                var child = new GameObject("Fixture_LOD" + i);
                child.transform.SetParent(root.transform, false);
                renderers[i] = child.AddComponent<MeshRenderer>();
            }
            result = new VisibilityResult
            {
                target = new VisibilityTarget { gameObject = root, renderers = renderers },
                state = VisibilityState.Hidden, samples = 32,
            };
            tool = new VisibilityTool();
        }

        [TearDown]
        public void CloseTemporaryScene()
        {
            // Clear only this fixture's undo records, not the user's editor history.
            if (renderers != null)
                foreach (var renderer in renderers)
                    if (renderer != null) Undo.ClearUndo(renderer);
            if (root != null) Object.DestroyImmediate(root);
            if (previous.IsValid() && previous.isLoaded) SceneManager.SetActiveScene(previous);
            if (temporary.IsValid() && temporary.isLoaded) EditorSceneManager.CloseScene(temporary, true);
        }

        void Set(string name, object value) => typeof(VisibilityTool).GetField(name, Private).SetValue(tool, value);

        void Toggle(bool on) => typeof(VisibilityTool).GetMethod("SetRenderers", Private).Invoke(tool,
            new object[] { new[] { result }, on, "Visibility test toggle" });

        void AssertEnabled(bool enabled)
        {
            foreach (var renderer in renderers) Assert.AreEqual(enabled, renderer.enabled);
            Assert.IsTrue(root.activeSelf, "Visibility must leave the GameObject active.");
            Assert.IsTrue(collider.enabled, "Visibility must leave the collider enabled.");
        }

        [TestCase(true, false)]
        [TestCase(false, true)]
        public void StaleOrUnfinishedCalculationCannotTurnRenderersOff(bool stale, bool unfinished)
        {
            Set("stale", stale);
            if (unfinished) Set("task", new TaskCompletionSource<List<VisibilityResult>>().Task);
            int group = Undo.GetCurrentGroup();

            Toggle(false);

            AssertEnabled(true);
            Assert.AreEqual(group, Undo.GetCurrentGroup(), "Rejected toggles must not create an undo group.");
        }

        [Test]
        public void CompletedWorkerMustBePublishedBeforeTurningRenderersOff()
        {
            // Poll has not accepted this calculation or its stale flag yet.
            Set("task", Task.FromResult(new List<VisibilityResult> { result }));

            Toggle(false);

            AssertEnabled(true);
        }

        [Test]
        public void TurningBackOnRemainsAllowedForStaleAndUnfinishedResults()
        {
            foreach (var renderer in renderers) renderer.enabled = false;
            Set("stale", true);
            Set("task", new TaskCompletionSource<List<VisibilityResult>>().Task);

            Toggle(true);

            AssertEnabled(true);
        }

        [Test]
        public void CurrentResultTurnsOffAllRenderersWithOneUndoAndKeepsCollider()
        {
            Toggle(false);
            Undo.FlushUndoRecordObjects();
            AssertEnabled(false);

            Undo.PerformUndo();
            AssertEnabled(true);

            Undo.PerformRedo();
            AssertEnabled(false);
        }
    }
}
