using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace SashaRX.MeshLab.Tests
{
    // The test adapter presses the real Calculate action and advances its actual UiJob and ProbeRun. It never supplies
    // a scope, a room list or a calculation result. Only inputs (test geometry, preferences and project rules) are arranged.
    internal sealed class ProbeStructureIntegrationFixture : IDisposable
    {
        const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        const double TimeoutSeconds = 180;
        readonly string folder;
        readonly string preferencesKey = MeshLabWindowPreferences.Key("LightProbes");
        readonly string preferences;
        readonly Scene previousScene;
        readonly ProbeSceneRules previousRules;
        readonly Func<ProbeSceneRules> previousProjectSource;
        readonly List<(Scene scene, bool dirty)> originalScenes = new List<(Scene, bool)>();
        readonly List<Scene> scenes = new List<Scene>();
        readonly List<string> paths = new List<string>();
        readonly Material material;

        internal LightProbesTool Tool { get; private set; }
        internal Scene Scene => SceneManager.GetActiveScene();
        internal ProbeSceneRules Rules { get; }
        internal ProbeRun Running => Get<ProbeRun>(Tool, "run");
        internal ProbeRunResult Result => Get<ProbeRunResult>(Tool, "result");
        internal ProbeAreaScope Scope => Get<ProbeAreaScope>(Tool, "areaScope");
        internal List<string> Selected => State<List<string>>("zones");
        internal List<string> Seen => State<List<string>>("seenZones");
        internal List<string> UserTicks => State<List<string>>("userZones");

        internal ProbeStructureIntegrationFixture()
        {
            Assert.IsNull(UiJob.Current, "The integration fixture needs an idle editor job scheduler.");
            Assert.IsNull(ProbeRun.Blocked(), "Calculate must be available in EditMode.");
            // The runs are advanced in a loop here, with no editor frame between the steps for Unity to end a build of its own in.
            ProbeRun.NavMeshInSteps = false;
            previousScene = SceneManager.GetActiveScene();
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                originalScenes.Add((scene, scene.isDirty));
            }
            preferences = EditorPrefs.HasKey(preferencesKey) ? EditorPrefs.GetString(preferencesKey) : null;
            previousRules = MeshLabProjectSettings.Instance.probeScene;
            previousProjectSource = ProbeSceneRules.ProjectSource;
            Rules = new ProbeSceneRules { architectureContainers = new List<string> { "ShellByRule" }, playerLayer = 0 };
            string name = "MeshLabStructureIntegration_" + Guid.NewGuid().ToString("N");
            folder = "Assets/" + name;
            try
            {
                MeshLabProjectSettings.Instance.probeScene = Rules;
                ProbeSceneRules.ProjectSource = () => Rules;
                AssetDatabase.CreateFolder("Assets", name);
                material = new Material(Shader.Find("Hidden/Internal-Colored")) { name = "M_StructureFixture", renderQueue = 2000 };
                // Only generated assets are opened: the test runner may already hold an unsaved Untitled scene.
                CreateScene("First");
                EditorPrefs.SetString(preferencesKey, "{}");
                OpenTool();
                SetState("roomsFromGeometry", false);
                SetState("cellSize", .15f);
                SetState("margin", .4f);
                SetState("proxyMaxSize", 0f);
                SetState("bakeryLights", false);
                SetState("outdoorMaxRounds", 1);
                SetState("outdoorSunGapPasses", 0);
                SetState("outdoorPrune", false);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        void OpenTool()
        {
            Tool = new LightProbesTool();
            Tool.OnActivate(null, null);
        }

        internal void ReopenTool()
        {
            Assert.IsNull(Running);
            Assert.IsNull(UiJob.Current);
            Tool.OnDeactivate();
            Tool.OnWindowClosing();
            OpenTool();
        }

        internal Scene CreateScene(string name)
        {
            string path = folder + "/" + name + ".unity";
            paths.Add(path);
            // Same target-version helper used by VisibilityNavMeshTests. NewScene(Additive) can replace the user's
            // Untitled scene; SaveScene(preview) is unsupported. The generated asset is the only file this helper creates.
            var create = typeof(EditorSceneManager).GetMethod("CreateSceneAsset", BindingFlags.Static | BindingFlags.NonPublic,
                null, new[] { typeof(string), typeof(bool) }, null);
            Assert.IsNotNull(create, "The fixture requires Unity 6000.2.6f2's CreateSceneAsset(string, bool).");
            Assert.IsTrue((bool)create.Invoke(null, new object[] { path, false }));
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            var scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);
            scenes.Add(scene);
            Assert.IsTrue(scene.IsValid() && scene.isLoaded);
            Assert.AreEqual(0, scene.rootCount);
            ActivateScene(scene);
            return scene;
        }

        internal void ActivateScene(Scene scene)
        {
            if (SceneManager.GetActiveScene() != scene)
                Assert.IsTrue(SceneManager.SetActiveScene(scene));
            Assert.AreEqual(scene, SceneManager.GetActiveScene());
            if (Tool != null)
            {
                // These are the same active-scene synchronization calls made by the tab when it draws after a switch.
                Tool.ReplaceDraft(scene);
                Tool.Areas();
            }
        }

        // drawnFloor false: the floor is a collider with nothing drawn.
        internal GameObject CreateRoom(string name, Vector3 at, string shellName = "StaticModules", bool drawnFloor = true)
        {
            var room = new GameObject(name);
            SceneManager.MoveGameObjectToScene(room, Scene);
            room.transform.position = at;
            var shell = new GameObject(shellName);
            shell.transform.SetParent(room.transform, false);
            var floorPiece = Piece(shell.transform, "Floor", new Vector3(0f, -.15f, 0f), new Vector3(4.4f, .3f, 4.4f));
            if (!drawnFloor)
            {
                UnityEngine.Object.DestroyImmediate(floorPiece.GetComponent<MeshRenderer>());
                UnityEngine.Object.DestroyImmediate(floorPiece.GetComponent<MeshFilter>());
            }
            Piece(shell.transform, "Roof", new Vector3(0f, 3.15f, 0f), new Vector3(4.4f, .3f, 4.4f));
            Piece(shell.transform, "NorthWall", new Vector3(0f, 1.5f, 2.15f), new Vector3(4.4f, 3f, .3f));
            Piece(shell.transform, "SouthWall", new Vector3(0f, 1.5f, -2.15f), new Vector3(4.4f, 3f, .3f));
            Piece(shell.transform, "EastWall", new Vector3(2.15f, 1.5f, 0f), new Vector3(.3f, 3f, 4.4f));
            Piece(shell.transform, "WestWall", new Vector3(-2.15f, 1.5f, 0f), new Vector3(.3f, 3f, 4.4f));
            Physics.SyncTransforms();
            return room;
        }

        GameObject Piece(Transform parent, string name, Vector3 at, Vector3 size)
        {
            var piece = GameObject.CreatePrimitive(PrimitiveType.Cube);
            piece.name = name;
            piece.transform.SetParent(parent, false);
            piece.transform.localPosition = at;
            piece.transform.localScale = size;
            piece.GetComponent<MeshRenderer>().sharedMaterial = material;
            GameObjectUtility.SetStaticEditorFlags(piece, StaticEditorFlags.ContributeGI);
            return piece;
        }

        internal UiJob StartRead()
        {
            Assert.IsNull(Running, "A previous calculation must have ended before Calculate is pressed again.");
            Assert.IsNull(UiJob.Current, "A previous area read must have ended before Calculate is pressed again.");
            Invoke(Tool, "StartCalculation");
            var job = UiJob.Current;
            Assert.IsNotNull(job, "The actual Calculate action starts its area/room read.");
            return job;
        }

        internal static void CompleteRead(UiJob job)
        {
            Assert.IsNotNull(job);
            var clock = Stopwatch.StartNew();
            while (job.IsRunning && clock.Elapsed.TotalSeconds < TimeoutSeconds)
            {
                job.Advance();
                if (job.IsRunning) Thread.Sleep(1);
            }
            Assert.IsFalse(job.IsRunning, "The actual area read exceeded its timeout.");
            Assert.AreNotSame(job, UiJob.Current, "The finished read must release the global scheduler.");
        }

        internal void StepRun() => Invoke(Tool, "Tick");

        internal ProbeRunResult FinishRun(bool requireResult = true)
        {
            Assert.IsNotNull(Running, "A real ProbeRun was created by Calculate after the area read.");
            var clock = Stopwatch.StartNew();
            while (Running != null && clock.Elapsed.TotalSeconds < TimeoutSeconds)
            {
                StepRun();
                if (Running != null) Thread.Sleep(1);
            }
            Assert.IsNull(Running, "The calculation exceeded its timeout.");
            if (requireResult)
            {
                Assert.IsFalse(Get<bool>(Tool, "statusIsError"), Get<string>(Tool, "status"));
                Assert.IsNotNull(Result, Get<string>(Tool, "status"));
                Assert.IsFalse(Result.Interrupted, "The integration test needs the completed calculation, not a partial result.");
                Assert.AreEqual(Scene.path, Result.ScenePath);
            }
            return Result;
        }

        internal ProbeRunResult StartAndFinish()
        {
            CompleteRead(StartRead());
            return FinishRun();
        }

        internal void SetState(string name, object value)
        {
            var state = Get<object>(Tool, "state");
            var field = state.GetType().GetField(name, BindingFlags.Instance | BindingFlags.Public);
            Assert.IsNotNull(field, "State input changed: " + name);
            field.SetValue(state, value);
        }

        T State<T>(string name)
        {
            var state = Get<object>(Tool, "state");
            return (T)state.GetType().GetField(name, BindingFlags.Instance | BindingFlags.Public).GetValue(state);
        }

        internal static T Get<T>(object target, string name)
        {
            var field = target.GetType().GetField(name, Private);
            Assert.IsNotNull(field, "Integration adapter field changed: " + name);
            return (T)field.GetValue(target);
        }

        internal static void Invoke(object target, string name)
        {
            var method = target.GetType().GetMethod(name, Private, null, Type.EmptyTypes, null);
            Assert.IsNotNull(method, "Integration adapter action changed: " + name);
            method.Invoke(target, null);
        }

        internal static void AssertCalculated(ProbeRunResult result, params string[] keys)
        {
            Assert.IsNotNull(result);
            var rooms = result.RoomsHalf ?? result;
            CollectionAssert.AreEquivalent(keys, rooms.Zones, "The room phase must calculate exactly the intended room identities.");
            foreach (string key in keys)
            {
                Assert.IsTrue(rooms.Accepted.Any(candidate => candidate.zone == key), key + ": no accepted interior probe from the real calculation.");
                Assert.IsTrue(rooms.Layout.Points.Any(point => point.zone == key), key + ": no measured player place from the real calculation.");
                if (rooms.Rooms != null)
                    Assert.IsTrue(rooms.Rooms.Any(room => room.Zone == key && room.Error == null && room.Final != null), key + ": room pass failed.");
            }
        }

        public void Dispose()
        {
            ProbeRun.NavMeshInSteps = true;
            try
            {
                if (Tool != null)
                {
                    try
                    {
                        // The shipped default also owns the deferred room-finder job, not just an area read.
                        var read = Tool.Busy ? UiJob.Current : Get<UiJob>(Tool, "areaScopeJob");
                        if (read != null && read.IsRunning)
                        {
                            read.Cancel();
                            CompleteRead(read);
                        }
                        if (Running != null)
                        {
                            Running.Cancel();
                            FinishRun(requireResult: false);
                        }
                    }
                    finally
                    {
                        try { Tool.OnDeactivate(); }
                        finally
                        {
                            try { Tool.OnWindowClosing(); }
                            finally
                            {
                                // A prepass timeout may leave Later(FindRooms(spaceRead, ...)) queued. Removing its input
                                // makes that real callback a no-op after teardown; it cannot start work over closed scenes.
                                Invoke(Tool, "ForgetSpaceRead");
                            }
                        }
                    }
                }
            }
            finally
            {
                try
                {
                    if (previousScene.IsValid() && previousScene.isLoaded) SceneManager.SetActiveScene(previousScene);
                    foreach (var scene in scenes)
                        if (scene.IsValid() && scene.isLoaded) EditorSceneManager.CloseScene(scene, true);
                    Assert.IsTrue(System.Threading.Tasks.Task.WaitAll(ProbeDraft.ReadsAheadRunning(), TimeSpan.FromSeconds(10)), "A draft read-ahead did not stop.");
                    foreach (string path in paths)
                    {
                        foreach (string cache in new[] { ProbeDraft.PathFor(ProbeAreaSet.Folder, path), ProbeDraft.PathFor(ProbeDraft.Folder, path) })
                            if (File.Exists(cache)) File.Delete(cache);
                        ProbeAreasLostTests.DeleteLocalFiles(path);
                    }
                    AssetDatabase.DeleteAsset(folder);
                }
                finally
                {
                    MeshLabProjectSettings.Instance.probeScene = previousRules;
                    ProbeSceneRules.ProjectSource = previousProjectSource;
                    if (preferences == null) EditorPrefs.DeleteKey(preferencesKey);
                    else EditorPrefs.SetString(preferencesKey, preferences);
                    if (material != null) Object.DestroyImmediate(material);
                    Physics.SyncTransforms();
                }
            }
            foreach (var original in originalScenes)
            {
                Assert.IsTrue(original.scene.IsValid() && original.scene.isLoaded, "A pre-existing scene must remain open.");
                Assert.AreEqual(original.dirty, original.scene.isDirty, "The fixture must not dirty a pre-existing scene.");
            }
        }
    }
}
