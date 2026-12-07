using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    // Both the list action and a row's Off button end at SetRenderers. Exercise that
    // mutation boundary without a modal dialog or any authored scene/prefab assets.
    public sealed class VisibilityTurnOffTests
    {
        const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        VisibilityTool tool;
        VisibilityResult result;
        GameObject root;
        Renderer[] renderers;
        BoxCollider collider;

        [SetUp]
        public void CreateTemporaryObjects()
        {
            // In the test runner's own (untitled) scene: the editor holds one untitled scene at a time, so an additive new
            // scene cannot be made beside it. The fixture's objects are destroyed after each test.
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
        public void DestroyTemporaryObjects()
        {
            // Clear only this fixture's undo records, not the user's editor history.
            if (renderers != null)
                foreach (var renderer in renderers)
                    if (renderer != null) Undo.ClearUndo(renderer);
            if (root != null) Object.DestroyImmediate(root);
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

    // The result list's order: its own (the hidden first), or by the column whose title was clicked.
    public sealed class VisibilityListOrderTests
    {
        static VisibilityResult Row(string name, VisibilityState state, int seen, int triangles) => new VisibilityResult
        {
            target = new VisibilityTarget { name = name, triangleCount = triangles },
            state = state,
            samples = 100,
            seen = seen,
        };

        static string Names(UiSort sort, params VisibilityResult[] rows)
        {
            var list = new List<VisibilityResult>(rows);
            list.Sort((a, b) => VisibilityTool.Compare(a, b, sort));
            return string.Join(" ", list.ConvertAll(row => row.target.name));
        }

        [Test]
        public void TheListIsOrderedByTheColumnClicked()
        {
            var wall = Row("Wall", VisibilityState.Visible, 90, 500);
            var crate = Row("crate", VisibilityState.Hidden, 0, 40);
            var pipe = Row("Pipe", VisibilityState.MostlyHidden, 5, 2000);
            var barrel = Row("Barrel", VisibilityState.Hidden, 0, 300);

            Assert.AreEqual("Barrel crate Pipe Wall", Names(default, wall, crate, pipe, barrel), "Its own order: the hidden first, the larger first among them");
            Assert.AreEqual("Barrel crate Pipe Wall", Names(new UiSort { by = "Object" }, wall, crate, pipe, barrel), "By name, the case ignored");
            Assert.AreEqual("Wall Pipe crate Barrel", Names(new UiSort { by = "Object", descending = true }, wall, crate, pipe, barrel));
            Assert.AreEqual("crate Barrel Wall Pipe", Names(new UiSort { by = "Tris" }, wall, crate, pipe, barrel));
            Assert.AreEqual("Pipe Wall Barrel crate", Names(new UiSort { by = "Tris", descending = true }, wall, crate, pipe, barrel));
            Assert.AreEqual("Wall Pipe Barrel crate", Names(new UiSort { by = "Seen", descending = true }, wall, crate, pipe, barrel),
                "Rows equal in the column keep the list's own order");
            Assert.AreEqual("Wall Pipe Barrel crate", Names(new UiSort { by = "State", descending = true }, wall, crate, pipe, barrel));
        }
    }
}
