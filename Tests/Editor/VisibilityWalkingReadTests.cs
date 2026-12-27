#if MESHLAB_AI_MODULE
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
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
    // The walking read in steps (VisibilityScene.WalkingRead, the Visibility tab's "Reading where the player walks"): the
    // same walking as the read in one call, short main-thread steps, Cancel and a scene opened mid-read leave nothing
    // behind and give no walking, a read after a cancelled one gives the walking again; a terrain read a few rows a step is
    // the one read whole. Native NavMesh builds in additive fixture scenes, as VisibilityNavMeshTests.
    public sealed class VisibilityWalkingReadTests
    {
        const int FixtureLayer = 31;
        static readonly Vector3 Origin = new Vector3(-1400f, 60f, 900f);
        readonly List<Scene> scenes = new List<Scene>();
        readonly List<Object> owned = new List<Object>();
        readonly List<NavMeshDataInstance> instances = new List<NavMeshDataInstance>();
        Scene originalActive;
        ProbeSceneRules originalRules;
        bool originalLayerIgnore;
        string folder;
        UiJob job;

        [SetUp]
        public void SetUp()
        {
            originalActive = SceneManager.GetActiveScene();
            originalRules = MeshLabProjectSettings.Instance.probeScene;
            MeshLabProjectSettings.Instance.probeScene = new ProbeSceneRules { playerLayer = FixtureLayer, referenceRoot = "" };
            originalLayerIgnore = Physics.GetIgnoreLayerCollision(FixtureLayer, FixtureLayer);
            Physics.IgnoreLayerCollision(FixtureLayer, FixtureLayer, false);
            string name = "__MeshLabVisibilityWalkingRead_" + Guid.NewGuid().ToString("N");
            folder = "Assets/" + name;
            AssetDatabase.CreateFolder("Assets", name);
            Assert.Greater(NavMesh.GetSettingsCount(), 0, "The isolated test project needs a NavMesh agent setting.");
            Assert.IsNull(UiJob.BusyReason, "No other job may hold the strip.");
        }

        [TearDown]
        public void TearDown()
        {
            if (job != null && job.IsRunning) job.Cancel();
            for (int i = 0; i < 200 && job != null && job.IsRunning; i++) job.Advance();
            job = null;
            foreach (var instance in instances)
                if (instance.valid) instance.Remove();
            instances.Clear();
            if (originalActive.IsValid() && originalActive.isLoaded)
                SceneManager.SetActiveScene(originalActive);
            foreach (var scene in scenes)
                if (scene.IsValid() && scene.isLoaded) EditorSceneManager.CloseScene(scene, true);
            scenes.Clear();
            foreach (var item in owned)
                if (item != null) Object.DestroyImmediate(item);
            owned.Clear();
            MeshLabProjectSettings.Instance.probeScene = originalRules;
            Physics.IgnoreLayerCollision(FixtureLayer, FixtureLayer, originalLayerIgnore);
            if (!string.IsNullOrEmpty(folder)) AssetDatabase.DeleteAsset(folder);
        }

        static VisibilitySettings Settings() => new VisibilitySettings
        {
            viewpointSpacing = 1f, maxViewpoints = 40000, maxDistance = 20f,
            eyeHeight = 1.7f, crouchEyeHeight = 1f, jumpHeight = 0f,
            samplesPerObject = 16, backFaces = true, layers = 1 << FixtureLayer,
            parkour = true, walkIntoRooms = true, playerRadius = .2f,
        };

        Scene AddScene(string name)
        {
            string path = folder + "/" + name + ".unity";
            var create = typeof(EditorSceneManager).GetMethod("CreateSceneAsset", BindingFlags.Static | BindingFlags.NonPublic,
                null, new[] { typeof(string), typeof(bool) }, null);
            Assert.IsNotNull(create, "The scene fixture requires Unity 6000.2.6f2's CreateSceneAsset(string, bool) API.");
            Assert.IsTrue((bool)create.Invoke(null, new object[] { path, false }));
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            var scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);
            scenes.Add(scene);
            return scene;
        }

        static GameObject InScene(Scene scene, string name, Vector3 position)
        {
            var previous = SceneManager.GetActiveScene();
            SceneManager.SetActiveScene(scene);
            try
            {
                var go = new GameObject(name) { layer = FixtureLayer };
                go.transform.position = position;
                return go;
            }
            finally { SceneManager.SetActiveScene(previous); }
        }

        static void Box(Scene scene, string name, Vector3 centre, Vector3 size) =>
            InScene(scene, name, centre).AddComponent<BoxCollider>().size = size;

        GameObject Quad(Scene scene, string name, Vector3 centre, float half)
        {
            var go = InScene(scene, name, centre);
            var mesh = new Mesh { name = name + " mesh" };
            owned.Add(mesh);
            mesh.vertices = new[] { new Vector3(-half, -half, 0), new Vector3(-half, half, 0), new Vector3(half, half, 0), new Vector3(half, -half, 0) };
            mesh.triangles = new[] { 0, 1, 2, 0, 2, 3 };
            mesh.RecalculateBounds();
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            go.AddComponent<MeshRenderer>().sharedMaterials = Array.Empty<Material>();
            return go;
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

        // A terrain of 256 cells a side, higher sample by sample along both, with a hole in its second band of rows.
        TerrainCollider Ground(Scene scene)
        {
            const int samples = 257;
            var data = new TerrainData { heightmapResolution = samples, size = new Vector3(64f, 10f, 64f) };
            owned.Add(data);
            var heights = new float[samples, samples];
            for (int z = 0; z < samples; z++)
                for (int x = 0; x < samples; x++) heights[z, x] = (z + 2 * x) / (3f * samples);
            data.SetHeights(0, 0, heights);
            data.SetHoles(10, 200, new bool[1, 1]);
            var ground = InScene(scene, "Ground", Origin);
            ground.AddComponent<Terrain>().terrainData = data;
            var collider = ground.AddComponent<TerrainCollider>();
            collider.terrainData = data;
            return collider;
        }

        // A level of two scenes: one with its own bake and colliders past its edge (a room behind a door, built and joined),
        // one with colliders only (built), with a box to climb (parkour).
        void Level()
        {
            var baked = AddScene("Baked");
            var built = AddScene("Built");
            Quad(baked, "Target on the bake", Origin + Vector3.up * 1.4f, .4f);
            Bake(Origin, 12f);
            Box(baked, "Bake floor", Origin - Vector3.up * .25f, new Vector3(12f, .5f, 12f));
            Box(baked, "Room past the edge", Origin + new Vector3(10f, -.25f, 0f), new Vector3(8f, .5f, 6f));
            var other = Origin + Vector3.right * 80f;
            Quad(built, "Target on the colliders", other + Vector3.up * 1.4f, .4f);
            Box(built, "Collider floor", other - Vector3.up * .25f, new Vector3(14f, .5f, 14f));
            Box(built, "Box to climb", other + new Vector3(3f, .6f, 3f), new Vector3(2f, 1.2f, 2f));
            Physics.SyncTransforms();
        }

        static List<(Vector3, Vector3, Vector3)> Triangles(Vector3[] vertices, int[] indices)
        {
            var result = new List<(Vector3, Vector3, Vector3)>();
            for (int i = 0; i + 2 < indices.Length; i += 3)
            {
                var corners = new[] { vertices[indices[i]], vertices[indices[i + 1]], vertices[indices[i + 2]] }
                    .OrderBy(p => p.x).ThenBy(p => p.y).ThenBy(p => p.z).ToArray();
                result.Add((corners[0], corners[1], corners[2]));
            }
            return result;
        }

        static int[] DataIds() => Resources.FindObjectsOfTypeAll<NavMeshData>().Select(data => data.GetInstanceID()).OrderBy(id => id).ToArray();

        static int NavMeshTriangles() => NavMesh.CalculateTriangulation().indices.Length / 3;

        // A read in steps as the tab runs it: a job advanced by the editor update.
        VisibilityScene.WalkingRead StartRead(VisibilitySettings settings)
        {
            var read = new VisibilityScene.WalkingRead(settings, inSteps: true);
            job = new UiJob("Walking read test").InSlices("Reading where the player walks", read.Run, VisibilityScene.WalkingRead.SliceSeconds, () => read.Doing);
            Assert.IsTrue(job.Start());
            return read;
        }

        IEnumerator UntilOver(int frames = 3000)
        {
            for (int i = 0; i < frames && job.IsRunning; i++) yield return null;
            Assert.IsFalse(job.IsRunning, "The read must end.");
        }

        [UnityTest]
        public IEnumerator TheReadInStepsGivesTheWalkingOfTheReadWhole()
        {
            Level();
            var settings = Settings();
            var whole = VisibilityScene.ReadWalking(settings, out string error);
            Assert.IsNotNull(whole, error);
            var ids = DataIds();
            int navMesh = NavMeshTriangles();

            var read = StartRead(settings);
            yield return UntilOver();
            Assert.IsNotNull(read.Walking, read.Error);
            CollectionAssert.AreEquivalent(Triangles(whole.vertices, whole.indices), Triangles(read.Walking.vertices, read.Walking.indices),
                "Unity's asynchronous build and the steps give the walking the one-call read gives.");
            CollectionAssert.AreEqual(whole.notes, read.Walking.notes);
            CollectionAssert.AreEqual(ids, DataIds(), "No NavMeshData is left behind.");
            Assert.AreEqual(navMesh, NavMeshTriangles(), "The NavMesh is as it was.");
            Assert.AreEqual(0, ProbeNavMeshBuild.Alive);
            Assert.Greater(read.Timings.Parts.Count, 5, "Each part of the read is timed.");
            Assert.Less(read.Timings.LongestRun, 250.0, "No stretch of steps holds the editor long: " + read.Timings.Report("read"));
        }

        [UnityTest]
        public IEnumerator CancelDuringTheBuildLeavesNoDataAndNoWalking()
        {
            Level();
            var ids = DataIds();
            int navMesh = NavMeshTriangles();
            var read = StartRead(Settings());
            for (int i = 0; i < 3000 && job.IsRunning && (read.Doing == null || !read.Doing.Contains("building")); i++) yield return null;
            Assert.IsTrue(job.IsRunning, "The read must still be building when it is cancelled.");
            var clock = System.Diagnostics.Stopwatch.StartNew();
            job.Cancel();
            yield return UntilOver(100);
            Assert.Less(clock.Elapsed.TotalSeconds, 2.0, "Cancel is answered within a few frames.");
            Assert.IsNull(read.Walking);
            CollectionAssert.AreEqual(ids, DataIds(), "The data being built is destroyed.");
            Assert.AreEqual(navMesh, NavMeshTriangles());
            Assert.AreEqual(0, ProbeNavMeshBuild.Alive);
        }

        [UnityTest]
        public IEnumerator AReadAfterACancelledOneGivesTheWalking()
        {
            Level();
            var settings = Settings();
            var whole = VisibilityScene.ReadWalking(settings, out string error);
            Assert.IsNotNull(whole, error);
            StartRead(settings);
            yield return null;
            yield return null;
            job.Cancel();
            yield return UntilOver(100);
            var again = StartRead(settings);
            yield return UntilOver();
            Assert.IsNotNull(again.Walking, again.Error);
            CollectionAssert.AreEquivalent(Triangles(whole.vertices, whole.indices), Triangles(again.Walking.vertices, again.Walking.indices));
        }

        [UnityTest]
        public IEnumerator ASceneOpenedDuringTheReadGivesNoWalking()
        {
            Level();
            var read = StartRead(Settings());
            yield return null;
            Assert.IsTrue(job.IsRunning);
            AddScene("Opened during the read");
            yield return UntilOver();
            Assert.IsNull(read.Walking, "The walking of the scenes as they were is not given.");
            StringAssert.Contains("opened or closed", read.Error);
            Assert.AreEqual(0, ProbeNavMeshBuild.Alive);
        }

        [Test]
        public void RoomsAndParkourFoundOnManyWorkersMatchOneWorker()
        {
            ProbeTriangle T(Vector3 a, Vector3 b, Vector3 c) => new ProbeTriangle(a, b, c, Vector3.up, 0, false);
            IEnumerable<ProbeTriangle> Quad(float x0, float z0, float x1, float z1, float y)
            {
                Vector3 a = new Vector3(x0, y, z0), b = new Vector3(x0, y, z1), c = new Vector3(x1, y, z1), d = new Vector3(x1, y, z0);
                yield return T(a, b, c);
                yield return T(a, c, d);
            }
            var street = new List<ProbeTriangle>(Quad(0, 0, 10, 10, 0f));
            var built = new List<ProbeTriangle>(Quad(0, 0, 10, 10, 0f));
            for (int k = 0; k < 12; k++)
            {
                built.AddRange(Quad(10.6f + k * 2.2f, 0, 12f + k * 2.2f, 10, .9f * (k % 3)));  // boxes and ledges in a row
                built.AddRange(Quad(0, 10.2f + k * 3f, 10, 12.8f + k * 3f, 0f));             // rooms past the street's edge
            }
            // A wall test that is pure (any thread may make it): a wall along x = 17.
            bool Blocked(Vector3 from, Vector3 to) => (from.x - 17f) * (to.x - 17f) < 0f;
            var reach = new VisibilityScene.Parkour { climb = 2f, gap = 2.4f, drop = 4f, step = .4f };

            var climbedOne = VisibilityScene.Climbed(built, street, reach, Blocked, null, default, 1);
            var climbedMany = VisibilityScene.Climbed(built, street, reach, Blocked, null, default, 4);
            CollectionAssert.AreEqual(climbedOne.Select(t => t.Center), climbedMany.Select(t => t.Center), "The same floors, in the same order.");
            Assert.IsNotEmpty(climbedOne);

            var joinedOne = VisibilityScene.Joined(built, street, VisibilityScene.RoomReach, Blocked, null, default, 1);
            var joinedMany = VisibilityScene.Joined(built, street, VisibilityScene.RoomReach, Blocked, null, default, 4);
            CollectionAssert.AreEqual(joinedOne.Select(t => t.Center), joinedMany.Select(t => t.Center), "The same rooms, in the same order.");
            Assert.IsNotEmpty(joinedOne);
        }

        [Test]
        public void AStepThatRestsEndsItsFrame()
        {
            int steps = 0;
            IEnumerator<float> Steps()
            {
                for (int i = 0; i < 5; i++)
                {
                    steps++;
                    UiJob.RestOfFrame();
                    yield return i / 5f;
                }
            }
            job = new UiJob("Rest test").InSlices("Resting", Steps, 10.0);
            Assert.IsTrue(job.Start(pump: false));
            job.Advance();
            Assert.AreEqual(1, steps, "A step that rests leaves the rest of its frame.");
            job.Advance();
            Assert.AreEqual(2, steps);
            for (int i = 0; i < 10 && job.IsRunning; i++) job.Advance();
            Assert.IsFalse(job.IsRunning);
        }

        [Test]
        public void ATerrainReadRowByRowIsTheWallItIsReadWhole()
        {
            var ground = Ground(AddScene("Terrain"));
            var whole = new VisibilityWalls.Capture(collider => collider == ground);
            whole.Add(ground);
            var stepped = new VisibilityWalls.Capture(collider => collider == ground);
            int steps = 0;
            using (var run = stepped.Run(() => true))
                while (run.MoveNext()) steps++;

            Assert.Greater(steps, 2 * 256, "A row a step.");
            Assert.AreEqual(1, whole.Colliders);
            Assert.AreEqual(1, stepped.Colliders);
            CollectionAssert.AreEqual(whole.meshes.Single().vertices, stepped.meshes.Single().vertices);
            CollectionAssert.AreEqual(whole.meshes.Single().indices, stepped.meshes.Single().indices);
            Assert.AreEqual(whole.meshes.Single().matrix, stepped.meshes.Single().matrix);
        }

        [Test]
        public void ATerrainGoneWhileItIsReadIsNoWall()
        {
            var ground = Ground(AddScene("Terrain"));
            var capture = new VisibilityWalls.Capture(collider => collider == ground);
            using (var run = capture.Run(() => true))
            {
                for (int i = 0; i < 10; i++) Assert.IsTrue(run.MoveNext());
                Object.DestroyImmediate(ground.terrainData);
                Assert.DoesNotThrow(() => { while (run.MoveNext()) { } });
            }
            Assert.AreEqual(0, capture.Colliders);
            Assert.IsEmpty(capture.meshes);
        }

        [Test]
        public void ATerrainReadInBandsBlocksTheViewAsItStands()
        {
            var scene = AddScene("Terrain");
            var data = Ground(scene).terrainData;
            Quad(scene, "Target", Origin + Vector3.up * 12f, .4f);
            var settings = Settings();
            var walking = new VisibilityWalking
            {
                vertices = new[] { Origin, Origin + Vector3.forward * 8f, Origin + new Vector3(8f, 0f, 8f) },
                indices = new[] { 0, 1, 2 },
                key = VisibilityWalking.Key(settings),
            };
            var reading = new VisibilityScene.Reading(settings, walking);
            int steps = 0;
            using (var objects = reading.Objects())
                while (objects.MoveNext())
                    if (objects.Current > 0f) steps++;
            reading.Walking();
            reading.Places();
            Assert.IsNull(reading.Error);

            Assert.AreEqual(1 + 3, steps, "The target, and the terrain in three bands.");
            const int samples = 257;
            var heights = data.GetHeights(0, 0, samples, samples);
            var read = reading.Scene.vertices.Skip(reading.Scene.vertices.Length - samples * samples).ToArray();
            for (int z = 1; z < samples - 1; z++)
                for (int x = 1; x < samples - 1; x++)
                    // A sample stands at the lowest of the nine around it.
                    Assert.AreEqual(Origin.y + heights[z - 1, x - 1] * 10f, read[z * samples + x].y, 1e-4f, $"Row {z}, sample {x}");
            int solid = data.GetHoles(0, 0, samples - 1, samples - 1).Cast<bool>().Count(cell => cell);
            Assert.AreEqual((2 + solid * 2) * 3, reading.Scene.occluders.Length, "The hole is open.");
        }

        [Test]
        public void TheReadWholeTimesItsParts()
        {
            Level();
            var read = new VisibilityScene.WalkingRead(Settings(), inSteps: false);
            read.Drain();
            Assert.IsNotNull(read.Walking, read.Error);
            var names = read.Timings.Parts.Select(part => part.name).ToList();
            Assert.IsTrue(names.Any(n => n.StartsWith("Objects")), string.Join(", ", names));
            Assert.IsTrue(names.Any(n => n.Contains("NavMesh from its colliders")), string.Join(", ", names));
            Assert.IsTrue(names.Any(n => n.StartsWith("Rooms behind doors")), string.Join(", ", names));
            Assert.IsTrue(names.Any(n => n.StartsWith("Parkour")), string.Join(", ", names));
            Assert.AreEqual(0, ProbeNavMeshBuild.Alive);
        }
    }
}
#endif
