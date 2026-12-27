#if MESHLAB_AI_MODULE
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace SashaRX.MeshLab.Tests
{
    // The Visibility walking cache (VisibilityWalkingCache, VisibilityWalkingChanges, VisibilityWalkingMemo) against the
    // editor itself: the changes come as Unity publishes them (ObjectChangeEvents on the editor update, Undo, Redo, scene
    // saves, a domain reload), the reads run as the tab runs them (VisibilityPlacePreview, a job advanced by the editor
    // update), and what a read after a change gives is compared with a read from nothing (memo, mesh reads and cache
    // emptied): the same walking, places, classes and rays. No synthetic walls, streams or direct calls of the handlers.
    // The fixture is a saved scene of its own under a temporary folder: no scene of the project is opened for writing.
    public sealed class VisibilityCacheIntegrationTests
    {
        const int FixtureLayer = 31;
        const string FolderKey = "MeshLab.VisibilityCacheIntegration.Folder";
        const string SetupKey = "MeshLab.VisibilityCacheIntegration.Setup";
        const string LayerIgnoreKey = "MeshLab.VisibilityCacheIntegration.LayerIgnore";
        static readonly Vector3 Origin = new Vector3(-1700f, 40f, 1300f);

        readonly List<Object> owned = new List<Object>();
        readonly List<NavMeshDataInstance> instances = new List<NavMeshDataInstance>();
        ProbeSceneRules originalRules;
        bool originalLayerIgnore;
        string folder;
        VisibilityPlacePreview preview;
        UvToolHub hub;

        [SetUp]
        public void SetUp()
        {
            originalRules = MeshLabProjectSettings.Instance.probeScene;
            MeshLabProjectSettings.Instance.probeScene = FixtureRules();
            originalLayerIgnore = Physics.GetIgnoreLayerCollision(FixtureLayer, FixtureLayer);
            // The physics setting outlives a domain reload, the field does not: the project's own value is kept in SessionState,
            // written once so a fixture made again after the reload never takes the test's own value for the project's.
            if (SessionState.GetInt(LayerIgnoreKey, -1) < 0) SessionState.SetInt(LayerIgnoreKey, originalLayerIgnore ? 1 : 0);
            else originalLayerIgnore = SessionState.GetInt(LayerIgnoreKey, 0) == 1;
            Physics.IgnoreLayerCollision(FixtureLayer, FixtureLayer, false);
            Assert.Greater(NavMesh.GetSettingsCount(), 0, "The isolated test project needs a NavMesh agent setting.");
            Assert.IsNull(UiJob.BusyReason, "No other job may hold the strip.");
            // The open scenes are given back as they were: unsaved changes cannot be, and the test does not run over them. A
            // clean untitled scene (an isolated runner project's) has nothing to lose and is given back as a new empty one.
            var setup = EditorSceneManager.GetSceneManagerSetup();
            if (Enumerable.Range(0, SceneManager.sceneCount).Any(i => SceneManager.GetSceneAt(i).isDirty))
                Assert.Ignore("Open scenes have unsaved changes: the cache integration tests open a fixture scene in their place.");
            SessionState.SetString(SetupKey, string.Join("\n", setup.Select(s => (s.isActive ? "*" : "") + (s.isLoaded ? "" : "~") + s.path)));
            string name = "__MeshLabVisibilityCache_" + Guid.NewGuid().ToString("N");
            folder = "Assets/" + name;
            AssetDatabase.CreateFolder("Assets", name);
            SessionState.SetString(FolderKey, folder);
            VisibilityWalkingMemo.Clear();
            VisibilityWalls.ForgetMeshes();
        }

        // The rules the walking is read under (and its file keyed by): set in memory only, so a domain reload gives the saved
        // ones back and the test sets these again.
        static ProbeSceneRules FixtureRules() => new ProbeSceneRules { playerLayer = FixtureLayer, referenceRoot = "" };

        [TearDown]
        public void TearDown()
        {
            preview?.Refresh();
            preview = null;
            if (hub != null) hub.Close();
            hub = null;
            UiJob.Current?.Cancel();
            for (int i = 0; i < 200 && UiJob.Current != null && UiJob.Current.IsRunning; i++) UiJob.Current.Advance();
            foreach (var instance in instances)
                if (instance.valid) instance.Remove();
            instances.Clear();
            foreach (var item in owned)
                if (item != null) Object.DestroyImmediate(item);
            owned.Clear();
            // After a domain reload the fields are gone: the folder and the scenes to give back are in SessionState.
            folder = folder ?? SessionState.GetString(FolderKey, null);
            RestoreScenes(SessionState.GetString(SetupKey, ""));
            if (originalRules != null) MeshLabProjectSettings.Instance.probeScene = originalRules;
            Physics.IgnoreLayerCollision(FixtureLayer, FixtureLayer, SessionState.GetInt(LayerIgnoreKey, originalLayerIgnore ? 1 : 0) == 1);
            SessionState.EraseInt(LayerIgnoreKey);
            if (!string.IsNullOrEmpty(folder)) AssetDatabase.DeleteAsset(folder);
            SessionState.EraseString(FolderKey);
            SessionState.EraseString(SetupKey);
            VisibilityWalkingMemo.Clear();
        }

        static void RestoreScenes(string saved)
        {
            var paths = saved.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
            var setup = paths.Select(p => new SceneSetup
            {
                isActive = p.StartsWith("*", StringComparison.Ordinal),
                isLoaded = !p.TrimStart('*').StartsWith("~", StringComparison.Ordinal),
                path = p.TrimStart('*', '~'),
            }).ToArray();
            if (setup.Length > 0 && setup.All(s => !string.IsNullOrEmpty(s.path) && System.IO.File.Exists(s.path))) EditorSceneManager.RestoreSceneManagerSetup(setup);
            else EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        }

        static VisibilitySettings Settings() => new VisibilitySettings
        {
            viewpointSpacing = 1f, maxViewpoints = 40000, maxDistance = 30f,
            eyeHeight = 1.7f, crouchEyeHeight = 1f, jumpHeight = 0f,
            samplesPerObject = 16, backFaces = true, layers = 1 << FixtureLayer,
            parkour = true, walkIntoRooms = true, playerRadius = .2f, render = false,
        };

        // ---- The fixture: a saved scene, a baked floor with a room past its edge behind a wall with a doorway, a box to
        // climb, a LODGroup to judge (the tabs make working meshes of a selected one).

        Scene scene;
        GameObject wall, room, climb, target;

        GameObject Add(string name, Vector3 position)
        {
            var go = new GameObject(name) { layer = FixtureLayer };
            go.transform.position = position;
            return go;
        }

        GameObject Box(string name, Vector3 centre, Vector3 size)
        {
            var go = Add(name, centre);
            go.AddComponent<BoxCollider>().size = size;
            return go;
        }

        Mesh Quad(string name, float half)
        {
            var mesh = new Mesh { name = name };
            mesh.vertices = new[] { new Vector3(-half, -half, 0), new Vector3(-half, half, 0), new Vector3(half, half, 0), new Vector3(half, -half, 0) };
            mesh.triangles = new[] { 0, 1, 2, 0, 2, 3 };
            mesh.RecalculateBounds();
            AssetDatabase.CreateAsset(mesh, folder + "/" + name + ".asset");
            return mesh;
        }

        void Bake(Vector3 centre, float side)
        {
            var agent = ProbeNavMeshCapture.AgentFor(new ProbeOutdoorSettings { PoseHeight = 1f });
            var settings = NavMesh.GetSettingsByIndex(0);
            settings.agentRadius = agent.Radius;
            settings.agentHeight = agent.Height;
            settings.agentClimb = agent.Climb;
            settings.agentSlope = agent.Slope;
            var source = new NavMeshBuildSource
            {
                shape = NavMeshBuildSourceShape.Box, size = new Vector3(side, .5f, side),
                transform = Matrix4x4.TRS(centre - Vector3.up * .25f, Quaternion.identity, Vector3.one), area = 0,
            };
            var data = NavMeshBuilder.BuildNavMeshData(settings, new List<NavMeshBuildSource> { source },
                new Bounds(centre, new Vector3(side + 4f, 20f, side + 4f)), Vector3.zero, Quaternion.identity);
            Assert.IsNotNull(data);
            owned.Add(data);
            instances.Add(NavMesh.AddNavMeshData(data));
        }

        void Level()
        {
            scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            Bake(Origin, 12f);
            Box("Bake floor", Origin - Vector3.up * .25f, new Vector3(12f, .5f, 12f));
            room = Box("Room past the edge", Origin + new Vector3(11f, -.25f, 0f), new Vector3(8f, .5f, 8f));
            // The wall between them, with a 2 m doorway at z = 0.
            wall = Box("Wall", Origin + new Vector3(6.5f, 1.5f, 2.5f), new Vector3(.3f, 3f, 3f));
            Box("Wall other side", Origin + new Vector3(6.5f, 1.5f, -2.5f), new Vector3(.3f, 3f, 3f));
            climb = Box("Box to climb", Origin + new Vector3(-3f, .6f, 3f), new Vector3(2f, 1.2f, 2f));
            target = Add("Target", Origin + new Vector3(0f, 1.4f, -3f));
            var lod0 = Add("Target_LOD0", target.transform.position);
            lod0.transform.SetParent(target.transform, true);
            lod0.AddComponent<MeshFilter>().sharedMesh = Quad("Target quad", .4f);
            lod0.AddComponent<MeshRenderer>().sharedMaterials = Array.Empty<Material>();
            var group = target.AddComponent<LODGroup>();
            group.SetLODs(new[] { new LOD(.01f, new Renderer[] { lod0.GetComponent<MeshRenderer>() }) });
            Physics.SyncTransforms();
            Assert.IsTrue(EditorSceneManager.SaveScene(scene, folder + "/Fixture.unity"), "The fixture scene is saved: the disk cache keeps saved scenes only.");
        }

        // ---- Reads as the tab makes them.

        static IEnumerator Frames(int count)
        {
            for (int i = 0; i < count; i++) yield return null;
        }

        // Editor updates in batch mode can take microseconds. Workers and file IO need elapsed time.
        static IEnumerator Until(Func<bool> ready, string operation)
        {
            double until = EditorApplication.timeSinceStartup + 30;
            while (!ready())
            {
                if (EditorApplication.timeSinceStartup >= until) Assert.Fail("Timed out waiting for " + operation);
                yield return null;
            }
        }

        // The preview advanced from the editor update until it shows a walking and its places for the settings.
        IEnumerator Show(VisibilityPlacePreview shown, VisibilitySettings settings, Action<bool> readFromScenes = null)
        {
            bool read = false;
            double until = EditorApplication.timeSinceStartup + 30;
            while (EditorApplication.timeSinceStartup < until)
            {
                shown.Step(settings);
                read |= shown.Reading;
                if (!shown.Busy && shown.Shows(settings)) break;
                yield return null;
            }
            Assert.IsTrue(!shown.Busy && shown.Shows(settings), "The places are shown: " + shown.Error);
            readFromScenes?.Invoke(read);
        }

        static string Key(VisibilitySettings settings) => VisibilityWalking.Key(settings);

        static List<(Vector3, Vector3, Vector3)> Triangles(VisibilityWalking walking)
        {
            var result = new List<(Vector3, Vector3, Vector3)>();
            for (int i = 0; i + 2 < walking.indices.Length; i += 3)
            {
                var corners = new[] { walking.vertices[walking.indices[i]], walking.vertices[walking.indices[i + 1]], walking.vertices[walking.indices[i + 2]] }
                    .OrderBy(p => p.x).ThenBy(p => p.y).ThenBy(p => p.z).ToArray();
                result.Add((corners[0], corners[1], corners[2]));
            }
            return result.OrderBy(t => t.Item1.x).ThenBy(t => t.Item1.y).ThenBy(t => t.Item1.z)
                .ThenBy(t => t.Item2.x).ThenBy(t => t.Item2.z).ThenBy(t => t.Item3.x).ThenBy(t => t.Item3.z).ToList();
        }

        static string Hash(VisibilityWalking walking) =>
            string.Join(";", Triangles(walking).Select(t => $"{t.Item1:F4}{t.Item2:F4}{t.Item3:F4}")).GetHashCode().ToString("X8");

        // A whole run over a walking as the tab's Calculate makes it (no GPU views): the classes, points seen and rays.
        static (string[] states, int[] seen, long rays) Judge(VisibilitySettings settings, VisibilityWalking walking)
        {
            var captured = VisibilityScene.Capture(settings, walking, out string error);
            Assert.IsNotNull(captured, error);
            var progress = new VisibilityProgress();
            var results = VisibilityAnalysis.Run(captured, settings, progress, CancellationToken.None);
            var order = results.OrderBy(r => r.target.path).ToList();
            return (order.Select(r => r.target.path + ":" + r.state).ToArray(), order.Select(r => r.seen).ToArray(), progress.rays);
        }

        // The incremental read after a change against a read from nothing: memo, collider mesh reads and kept walkings
        // emptied. Same walking, places, classes, points seen and rays; the times are logged.
        IEnumerator SameAsAFullRead(VisibilitySettings settings, string what)
        {
            long foundBefore = VisibilityWalkingMemo.Found, madeBefore = VisibilityWalkingMemo.Made;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var incremental = new VisibilityPlacePreview();
            bool read = false;
            yield return Show(incremental, settings, r => read = r);
            double incrementalSeconds = clock.Elapsed.TotalSeconds;
            Assert.IsTrue(read, what + ": the change makes the walking be read again.");
            long found = VisibilityWalkingMemo.Found - foundBefore, made = VisibilityWalkingMemo.Made - madeBefore;

            VisibilityWalkingMemo.Clear();
            VisibilityWalls.ForgetMeshes();
            VisibilityWalkingCache.Forget(Key(settings));
            clock.Restart();
            var full = new VisibilityPlacePreview();
            yield return Show(full, settings);
            double fullSeconds = clock.Elapsed.TotalSeconds;

            CollectionAssert.AreEqual(Triangles(full.Walking), Triangles(incremental.Walking), what + ": the same walking.");
            CollectionAssert.AreEqual(full.Layout.places, incremental.Layout.places, what + ": the same places.");
            var a = Judge(settings, full.Walking);
            var b = Judge(settings, incremental.Walking);
            CollectionAssert.AreEqual(a.states, b.states, what + ": the same classes.");
            CollectionAssert.AreEqual(a.seen, b.seen, what + ": the same points seen.");
            Assert.AreEqual(a.rays, b.rays, what + ": the same rays.");
            Debug.Log($"[MeshLab] Visibility cache integration, {what}: incremental read {incrementalSeconds * 1000:0} ms " +
                $"(memo: {found} answers taken, {made} made), full read {fullSeconds * 1000:0} ms; {a.rays} rays, " +
                $"{full.Layout.places.Length} places, {Triangles(full.Walking).Count} walking triangles.");
            incremental.Refresh();
            full.Refresh();
        }

        // ---- The tests.

        [UnityTest]
        public IEnumerator SwitchingTabsWithWorkingMeshesKeepsThePlaces()
        {
            Level();
            var settings = Settings();
            hub = UvToolHub.OpenWithTool("visibility");
            yield return Frames(5);
            var tools = (List<IUvTool>)typeof(UvToolHub).GetField("tools", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(hub);
            var tab = tools.OfType<VisibilityTool>().Single();
            var stateField = typeof(VisibilityTool).GetField("state", BindingFlags.Instance | BindingFlags.NonPublic);
            var state = stateField.GetValue(tab);
            var stateType = state.GetType();
            var savedSettings = stateType.GetField("settings").GetValue(state);
            var savedEyes = stateType.GetField("showEyes").GetValue(state);
            try
            {
                stateType.GetField("settings").SetValue(state, settings);
                stateType.GetField("showEyes").SetValue(state, true);
                var tabPreview = (VisibilityPlacePreview)typeof(VisibilityTool).GetField("preview", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(tab);
                yield return Until(() => tabPreview.Shows(settings) && !tabPreview.Busy, "the tab to show places");
                var walking = tabPreview.Walking;
                int drops = VisibilityWalkingCache.Drops;

                // The model selected: the other tabs make working meshes of it and give the originals back when left.
                Selection.activeGameObject = target;
                yield return Frames(5);
                foreach (var other in tools.Select(t => t.ToolId).Where(id => id != "visibility").ToList())
                {
                    UvToolHub.OpenWithTool(other);
                    yield return Frames(3);
                }
                UvToolHub.OpenWithTool("visibility");
                bool read = false;
                for (int i = 0; i < 60; i++)
                {
                    read |= tabPreview.Reading;
                    yield return null;
                }

                Assert.AreEqual(drops, VisibilityWalkingCache.Drops, "No tab's work dropped the walking.");
                Assert.IsFalse(read, "Back on the tab, the places are not searched for again.");
                Assert.AreSame(walking, tabPreview.Walking, "The tab shows the walking it read.");
                Assert.AreSame(walking, VisibilityWalkingCache.Find(Key(settings)), "The walking is kept.");
            }
            finally
            {
                Selection.activeGameObject = null;
                stateType.GetField("settings").SetValue(state, savedSettings);
                stateType.GetField("showEyes").SetValue(state, savedEyes);
            }
        }

        [UnityTest]
        public IEnumerator MovingAColliderDropsTheWalkingAndTheReadAfterIsAFullReadsOwn()
        {
            Level();
            var settings = Settings();
            preview = new VisibilityPlacePreview();
            yield return Show(preview, settings);
            int drops = VisibilityWalkingCache.Drops;

            Undo.RecordObject(climb.transform, "Move the box");
            climb.transform.position += new Vector3(-1f, 0f, -1.5f);
            Physics.SyncTransforms();
            yield return Frames(3);

            Assert.Greater(VisibilityWalkingCache.Drops, drops, "Unity's change of a collider drops the walking.");
            Assert.IsNull(VisibilityWalkingCache.Find(Key(settings)));
            Assert.IsTrue(preview.Outdated, "The places shown are out of date.");
            yield return SameAsAFullRead(settings, "a box moved");
        }

        [UnityTest]
        public IEnumerator DeletingAColliderUndoAndRedoEachGiveTheWalkingOfTheSceneAsItStands()
        {
            Level();
            var settings = Settings();
            preview = new VisibilityPlacePreview();
            yield return Show(preview, settings);
            string withRoom = Hash(preview.Walking);

            int drops = VisibilityWalkingCache.Drops;
            // A group of its own, so Undo takes back the delete alone; the user's undo history is never cleared.
            Undo.IncrementCurrentGroup();
            Undo.DestroyObjectImmediate(room);
            Undo.IncrementCurrentGroup();
            yield return Frames(3);
            Assert.Greater(VisibilityWalkingCache.Drops, drops, "Deleting a collider drops the walking.");
            var afterDelete = new VisibilityPlacePreview();
            yield return Show(afterDelete, settings);
            string withoutRoom = Hash(afterDelete.Walking);
            Assert.AreNotEqual(withRoom, withoutRoom, "The room is no longer walked.");
            afterDelete.Refresh();

            drops = VisibilityWalkingCache.Drops;
            Undo.PerformUndo();
            yield return Frames(3);
            Assert.Greater(VisibilityWalkingCache.Drops, drops, "Undo drops the walking.");
            var afterUndo = new VisibilityPlacePreview();
            yield return Show(afterUndo, settings);
            Assert.AreEqual(withRoom, Hash(afterUndo.Walking), "Undo gives the room back.");
            afterUndo.Refresh();

            drops = VisibilityWalkingCache.Drops;
            Undo.PerformRedo();
            yield return Frames(3);
            Assert.Greater(VisibilityWalkingCache.Drops, drops, "Redo drops the walking.");
            yield return SameAsAFullRead(settings, "a room deleted, undone, redone");
        }

        [UnityTest]
        public IEnumerator EditsThatDoNotTouchTheWalkingKeepItAndOnesThatDoDropIt()
        {
            Level();
            var settings = Settings();
            preview = new VisibilityPlacePreview();
            yield return Show(preview, settings);
            var kept = preview.Walking;
            int drops = VisibilityWalkingCache.Drops;
            var renderer = target.GetComponentInChildren<MeshFilter>();

            // A working mesh swapped in, as a tab does: same bounds, another mesh.
            var working = Object.Instantiate(renderer.sharedMesh);
            owned.Add(working);
            Undo.RecordObject(renderer, "Working mesh");
            renderer.sharedMesh = working;
            // A light added and renamed.
            var lamp = Add("Lamp", Origin + Vector3.up * 3f);
            Undo.RegisterCreatedObjectUndo(lamp, "Lamp");
            lamp.AddComponent<Light>();
            Undo.RecordObject(lamp, "Rename");
            lamp.name = "Lamp renamed";
            // The vertex colours of the working mesh changed in memory.
            Undo.RecordObject(working, "Colours");
            working.colors = new[] { Color.red, Color.red, Color.red, Color.red };
            EditorUtility.SetDirty(working);
            yield return Frames(3);
            Assert.AreEqual(drops, VisibilityWalkingCache.Drops, "None of these is part of the walking.");
            Assert.AreSame(kept, VisibilityWalkingCache.Find(Key(settings)));
            Assert.IsFalse(preview.Outdated);

            // The renderer moved past the region the NavMesh was built over: the build would reach farther.
            Undo.RecordObject(target.transform, "Move far");
            target.transform.position += new Vector3(0f, 0f, 60f);
            yield return Frames(3);
            Assert.Greater(VisibilityWalkingCache.Drops, drops, "A renderer past the build region drops the walking.");
            yield return SameAsAFullRead(settings, "a target moved past the region");

            // A collider's mesh edited in memory, its bounds moved.
            drops = VisibilityWalkingCache.Drops;
            var colliderMesh = Object.Instantiate(renderer.sharedMesh);
            owned.Add(colliderMesh);
            var meshCollider = Add("Mesh wall", Origin + new Vector3(-4f, 1f, -4f));
            meshCollider.AddComponent<MeshCollider>().sharedMesh = colliderMesh;
            yield return Frames(3);
            var again = new VisibilityPlacePreview();
            yield return Show(again, settings);
            again.Refresh();
            drops = VisibilityWalkingCache.Drops;
            Undo.RecordObject(colliderMesh, "Grow");
            colliderMesh.vertices = colliderMesh.vertices.Select(v => v * 3f).ToArray();
            colliderMesh.RecalculateBounds();
            EditorUtility.SetDirty(colliderMesh);
            yield return Frames(3);
            Assert.Greater(VisibilityWalkingCache.Drops, drops, "A collider mesh edited in memory drops the walking.");
            yield return SameAsAFullRead(settings, "a collider mesh edited");
        }

        [UnityTest]
        public IEnumerator SaveAsKeepsTheWalkingAndItsFileUnderTheNewPath()
        {
            Level();
            var settings = Settings();
            preview = new VisibilityPlacePreview();
            yield return Show(preview, settings);
            var kept = preview.Walking;
            string hash = Hash(kept);
            int drops = VisibilityWalkingCache.Drops;

            string newPath = folder + "/Fixture Saved As.unity";
            Assert.IsTrue(EditorSceneManager.SaveScene(scene, newPath, false));
            yield return Frames(3);
            Assert.AreEqual(drops, VisibilityWalkingCache.Drops, "A save changes no object: the walking stays.");
            Assert.AreSame(kept, VisibilityWalkingCache.Find(Key(settings)));
            Assert.IsTrue(kept.regions.All(r => r.scene == newPath), "The regions take the scene's new path: " +
                string.Join(", ", kept.regions.Select(r => r.scene)));

            string file = VisibilityWalkingCache.FileOf(VisibilityWalkingCache.ScenesStamp(), Key(settings));
            yield return Until(() => System.IO.File.Exists(file), "the walking file");
            Assert.IsTrue(System.IO.File.Exists(file), "The walking is written for the scene under its new path.");
            var load = VisibilityWalkingCache.Load(Key(settings));
            Assert.IsNotNull(load);
            yield return Until(() => load.IsCompleted, "the walking file to load");
            Assert.IsNotNull(load.Result, "Read back from its file.");
            Assert.IsTrue(load.Result.fromDisk);
            Assert.AreEqual(hash, Hash(load.Result), "The same walking from the file.");

            // An edit after the save drops the file too: after a reload it would give the scene as it was.
            Undo.RecordObject(wall.transform, "Move the wall");
            wall.transform.position += Vector3.forward;
            yield return Frames(3);
            yield return Until(() => !System.IO.File.Exists(file), "removal of the walking file");
            Assert.IsFalse(System.IO.File.Exists(file), "The file of the scene as saved goes with an unsaved change.");
        }

        [UnityTest]
        public IEnumerator TheWalkingOnDiskOutlivesADomainReload()
        {
            Level();
            var settings = Settings();
            preview = new VisibilityPlacePreview();
            yield return Show(preview, settings);
            string file = VisibilityWalkingCache.FileOf(VisibilityWalkingCache.ScenesStamp(), Key(settings));
            yield return Until(() => System.IO.File.Exists(file), "the walking file");
            Assert.IsTrue(System.IO.File.Exists(file), "Kept on disk for the saved scene.");
            SessionState.SetString("MeshLab.VisibilityCacheIntegration.Hash", Hash(preview.Walking));
            SessionState.SetString("MeshLab.VisibilityCacheIntegration.Wall", wall.name);
            preview = null;

            EditorUtility.RequestScriptReload();
            yield return new WaitForDomainReload();

            // Everything of this instance is gone but what SessionState kept. The project settings were loaded again from
            // their file: the original rules are those, and the fixture's are set again before the cache is looked in.
            originalRules = MeshLabProjectSettings.Instance.probeScene;
            MeshLabProjectSettings.Instance.probeScene = FixtureRules();
            var again = Settings();
            Assert.IsNull(VisibilityWalkingCache.Find(Key(again)), "Memory does not outlive the reload.");
            var shown = new VisibilityPlacePreview();
            bool read = false;
            yield return Show(shown, again, fromScene => read = fromScene);
            Assert.IsFalse(read, "Taken from its file, not read from the scene.");
            Assert.IsTrue(shown.Walking.fromDisk);
            Assert.AreEqual(SessionState.GetString("MeshLab.VisibilityCacheIntegration.Hash", ""), Hash(shown.Walking));

            // A walking from disk: which meshes it was built from is not known here, a collider change still drops it.
            int drops = VisibilityWalkingCache.Drops;
            var movedWall = GameObject.Find(SessionState.GetString("MeshLab.VisibilityCacheIntegration.Wall", "Wall"));
            Assert.IsNotNull(movedWall);
            Undo.RecordObject(movedWall.transform, "Move the wall");
            movedWall.transform.position += Vector3.forward;
            yield return Frames(3);
            Assert.Greater(VisibilityWalkingCache.Drops, drops, "A collider change drops the walking taken from disk.");
            shown.Refresh();
            SessionState.EraseString("MeshLab.VisibilityCacheIntegration.Hash");
            SessionState.EraseString("MeshLab.VisibilityCacheIntegration.Wall");
        }
    }
}
#endif
