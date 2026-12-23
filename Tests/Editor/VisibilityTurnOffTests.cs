using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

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
        VisibilityKeptWatch keptWatch;

        [SetUp]
        public void CreateTemporaryObjects()
        {
            keptWatch = new VisibilityKeptWatch();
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
            // The switch is the user's, kept in the preferences: each test says which it is about.
            KeepShadows(false);
        }

        [TearDown]
        public void DestroyTemporaryObjects()
        {
            keptWatch.Dispose();
            // Clear only this fixture's undo records, not the user's editor history.
            if (renderers != null)
                foreach (var renderer in renderers)
                    if (renderer != null) Undo.ClearUndo(renderer);
            if (root != null) Object.DestroyImmediate(root);
        }

        void Set(string name, object value) => typeof(VisibilityTool).GetField(name, Private).SetValue(tool, value);

        T Get<T>(string name) => (T)typeof(VisibilityTool).GetField(name, Private).GetValue(tool);

        void KeepShadows(bool keep)
        {
            object state = typeof(VisibilityTool).GetField("state", Private).GetValue(tool);
            state.GetType().GetField("keepShadows").SetValue(state, keep);
        }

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

        [Test]
        public void AResultOutOfDateIsUsedOnceTheUserTakesItAsItIs()
        {
            Set("stale", true);
            Toggle(false);
            AssertEnabled(true);

            Set("useStale", true);
            Toggle(false);
            AssertEnabled(false);
        }

        [Test]
        public void AChangeAfterTheUserTookAResultAsItIsAsksAgain()
        {
            void OutOfDate(string what) => typeof(VisibilityTool).GetMethod("OutOfDate", Private).Invoke(tool, new object[] { what });
            Set("results", new List<VisibilityResult> { result });
            OutOfDate("'Crate' moved");
            Assert.IsTrue(Get<bool>("stale"));
            Set("useStale", true);

            OutOfDate("'Wall' was turned off");

            Assert.IsFalse(Get<bool>("useStale"), "What was taken as it is was a moved crate.");
            Assert.AreEqual("'Wall' was turned off", Get<string>("staleWhy"));
            Toggle(false);
            AssertEnabled(true);

            OutOfDate("'Lamp' moved");
            Assert.AreEqual("'Wall' was turned off", Get<string>("staleWhy"), "Until it is taken as it is, the first change stays named.");
        }

        // An imported file may be none of the level's, and says so. A wall changed after it is another matter: named in its place,
        // or the user would take both as harmless.
        [Test]
        public void AChangeOfTheSceneIsNamedInPlaceOfAFileThatChangedBefore()
        {
            void OutOfDate(string what) => typeof(VisibilityTool).GetMethod("OutOfDate", Private).Invoke(tool, new object[] { what });
            string file = VisibilitySceneChanges.Imported(new[] { "Assets/Models/Crate.fbx" }, new string[0], path => null);
            root.name = "Wall";
            Set("results", new List<VisibilityResult> { result });
            OutOfDate(file);
            Assert.AreEqual(file, Get<string>("staleWhy"));

            SceneChanged(collider);
            StringAssert.Contains("'Wall'", Get<string>("staleWhy"));
            Assert.IsTrue(Get<bool>("stale"));

            OutOfDate(file);
            StringAssert.Contains("'Wall'", Get<string>("staleWhy"), "A file after it does not hide it.");
        }

        void LookAtTheScenes() => typeof(VisibilityTool).GetMethod("MarkOtherScenes", Private).Invoke(tool, null);

        // The result is of the scenes open now; another scene is opened beside them, looked at, and closed again. It is made
        // as an asset, as the other scene fixtures do: the editor opens no second untitled scene.
        void BesideAnotherScene(System.Action meanwhile)
        {
            Set("results", new List<VisibilityResult> { result });
            Set("resultLoaded", VisibilityKeptResult.Loaded());
            string folder = "Assets/__MeshLabVisibility_" + System.Guid.NewGuid().ToString("N"), path = folder + "/Beside.unity";
            var beside = default(Scene);
            try
            {
                AssetDatabase.CreateFolder("Assets", Path.GetFileName(folder));
                var create = typeof(EditorSceneManager).GetMethod("CreateSceneAsset", BindingFlags.Static | BindingFlags.NonPublic,
                    null, new[] { typeof(string), typeof(bool) }, null);
                Assert.IsNotNull(create, "The fixture requires Unity 6000.2.6f2's CreateSceneAsset(string, bool).");
                Assert.IsTrue((bool)create.Invoke(null, new object[] { path, false }));
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
                beside = EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);
                LookAtTheScenes();
                Assert.AreEqual("other scenes are open", Get<string>("staleWhy"));
                meanwhile();
                EditorSceneManager.CloseScene(beside, true);
                LookAtTheScenes();
            }
            finally
            {
                if (beside.IsValid() && beside.isLoaded) EditorSceneManager.CloseScene(beside, true);
                AssetDatabase.DeleteAsset(folder);
            }
        }

        // What Unity tells of a change of the component, through the tab's own watch.
        void SceneChanged(Component component)
        {
            var builder = new ObjectChangeEventStream.Builder(Unity.Collections.Allocator.Temp);
            try
            {
                var args = new ChangeGameObjectOrComponentPropertiesEventArgs(component.GetInstanceID(), component.gameObject.scene);
                builder.PushChangeGameObjectOrComponentPropertiesEvent(ref args);
                var stream = builder.ToStream(Unity.Collections.Allocator.Temp);
                try { typeof(VisibilityTool).GetMethod("OnSceneChanged", Private).Invoke(tool, new object[] { stream }); }
                finally { stream.Dispose(); }
            }
            finally { builder.Dispose(); }
        }

        [Test]
        public void OtherScenesClosedAgainLeaveTheResultAsItWas()
        {
            const string scenes = "Assets/__MeshLabNoSuchLevel.unity";
            var time = new System.DateTime(2026, 12, 8, 10, 0, 0, System.DateTimeKind.Utc).ToLocalTime();
            Set("resultScenes", scenes);
            Set("resultTime", time);

            BesideAnotherScene(() =>
            {
                Toggle(false);
                AssertEnabled(true);
            });

            Assert.IsFalse(Get<bool>("stale"));
            Assert.IsNull(Get<string>("staleWhy"));
            Assert.IsNull(VisibilityKeptResult.ChangeSince(new VisibilityKeptResult.Kept { scenes = scenes, when = time.ToUniversalTime().ToString("o") }),
                "The one kept on disk is known to be current, too.");
            Toggle(false);
            AssertEnabled(false);
        }

        [Test]
        public void AChangeMadeBesideOtherScenesStaysWhenTheyAreClosed()
        {
            root.name = "Wall";
            BesideAnotherScene(() =>
            {
                SceneChanged(collider);
                StringAssert.Contains("'Wall'", Get<string>("staleWhy"));
            });

            Assert.IsTrue(Get<bool>("stale"));
            StringAssert.Contains("'Wall'", Get<string>("staleWhy"));
        }

        [Test]
        public void OtherScenesOpenDuringTheRunAreNotSaidToBeOpenOnceTheyAreClosed()
        {
            Set("results", new List<VisibilityResult> { result });
            Set("resultLoaded", VisibilityKeptResult.Loaded());
            typeof(VisibilityTool).GetMethod("MarkStale", Private).Invoke(tool, new object[] { "other scenes are open" });

            LookAtTheScenes();
            Assert.IsTrue(Get<bool>("stale"), "What the run read of them is not known.");
            Assert.AreEqual("other scenes were open for a while", Get<string>("staleWhy"));
        }

        [Test]
        public void TurningOffAnObjectThePlayerSeesPutsTheResultOutOfDate()
        {
            Toggle(false);
            Assert.IsFalse(Get<bool>("stale"), "One nobody saw stood before nothing.");
            Toggle(true);

            result.state = VisibilityState.Visible;
            result.seen = 20;
            Toggle(false);
            AssertEnabled(false);
            Assert.IsTrue(Get<bool>("stale"), "What stood behind it can be in view now.");
            Toggle(true);
            Assert.IsTrue(Get<bool>("stale"));

            Set("useStale", true);
            Toggle(false);
            AssertEnabled(false);
            Assert.IsTrue(Get<bool>("useStale"), "Asked about once, not for every object.");
        }

        [Test]
        public void AResultWhoseObjectsAreGoneIsNotWrittenOverTheKeptOne()
        {
            const string scenes = "Assets/__MeshLabNoSuchLevel.unity";
            var kept = new VisibilityKeptResult.Kept { scenes = scenes, when = "2026-12-08T10:00:00.0000000Z", settings = new VisibilitySettings() };
            result.target.gameObject = null;

            var steps = (IEnumerator<float>)typeof(VisibilityTool).GetMethod("Keeping", BindingFlags.Static | BindingFlags.NonPublic)
                .Invoke(null, new object[] { kept, new List<VisibilityResult> { result } });
            // Its work on a worker, were there any, would yield a value below 0: this ends before it.
            using (steps)
                while (steps.MoveNext()) Assert.GreaterOrEqual(steps.Current, 0f, "Nothing is written.");

            Assert.IsFalse(VisibilityKeptResult.Exists(VisibilityKeptResult.Folder, scenes));
        }

        [Test]
        public void ShadowsKeptLeaveTheRenderersCastingAndGetTheirFormerModeBack()
        {
            KeepShadows(true);
            renderers[0].shadowCastingMode = ShadowCastingMode.TwoSided;
            renderers[1].shadowCastingMode = ShadowCastingMode.Off;

            Toggle(false);

            Assert.IsTrue(renderers[0].enabled);
            Assert.AreEqual(ShadowCastingMode.ShadowsOnly, renderers[0].shadowCastingMode);
            Assert.IsFalse(renderers[1].enabled, "One that casts no shadow has none to keep.");

            Toggle(true);

            AssertEnabled(true);
            Assert.AreEqual(ShadowCastingMode.TwoSided, renderers[0].shadowCastingMode);
            Assert.AreEqual(ShadowCastingMode.Off, renderers[1].shadowCastingMode);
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

        [Test]
        public void WhatIsTooFarToTellComesAfterWhatWasFoundOut()
        {
            var wall = Row("Wall", VisibilityState.Visible, 90, 500);
            var crate = Row("Crate", VisibilityState.Hidden, 0, 40);
            var pipe = Row("Pipe", VisibilityState.MostlyHidden, 5, 2000);
            var skyline = Row("Skyline", VisibilityState.Hidden, 0, 9000);
            skyline.tooFar = true;

            Assert.AreEqual("Crate Pipe Skyline Wall", Names(default, wall, skyline, pipe, crate));
        }

        [TestCase(nameof(VisibilityState.Hidden), 0, false, "0%", "Never seen")]
        [TestCase(nameof(VisibilityState.Hidden), 0, true, "?", "Too far")]
        [TestCase(nameof(VisibilityState.MostlyHidden), 0, false, "<1%", "Mostly hidden")]
        [TestCase(nameof(VisibilityState.MostlyHidden), 7, false, "7%", "Mostly hidden")]
        [TestCase(nameof(VisibilityState.Visible), 48, false, "48%", "Visible")]
        public void ARowSaysWhatWasSeenOfIt(string state, int seen, bool tooFar, string share, string words)
        {
            var row = Row("Row", (VisibilityState)System.Enum.Parse(typeof(VisibilityState), state), seen, 1);
            row.tooFar = tooFar;
            Assert.AreEqual(share, VisibilityTool.SeenWords(row));
            Assert.AreEqual(words, VisibilityTool.StateWords(row));
        }
    }
}
