#if MESHLAB_AI_MODULE
using System;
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
using Object = UnityEngine.Object;

namespace SashaRX.UnityMeshLab.Tests
{
    // These tests run the native builder, PhysX and the production Capture -> Analysis path.
    // The five pure Joined tests remain useful, but cannot exercise the connection raycast.
    // No [NonParallelizable]: Unity's test framework ships NUnit 3.5, which has no such attribute (the
    // assembly would not compile in the editor), and runs EditMode tests one after another anyway.
    public sealed partial class VisibilityRoomWalkPhysicsTests
    {
        const int FixtureLayer = 31, NonPlayerLayer = 30, IgnoreRaycastLayer = 2;
        static readonly Vector3 Origin = new Vector3(2000f, 100f, 2400f);
        readonly List<Scene> scenes = new List<Scene>();
        readonly List<Object> owned = new List<Object>();
        readonly List<(NavMeshDataInstance instance, Object owner)> bakes = new List<(NavMeshDataInstance, Object)>();
        readonly List<(Scene scene, bool dirty)> originalScenes = new List<(Scene, bool)>();
        readonly Dictionary<int, bool> originalCollisions = new Dictionary<int, bool>();
        Scene originalActive;
        ProbeSceneRules originalRules;
        string folder;

        [SetUp]
        public void SetUp()
        {
            originalActive = SceneManager.GetActiveScene();
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                originalScenes.Add((scene, scene.isDirty));
            }
            originalRules = MeshLabProjectSettings.Instance.probeScene;
            MeshLabProjectSettings.Instance.probeScene = new ProbeSceneRules { playerLayer = FixtureLayer, referenceRoot = "" };
            foreach (int layer in new[] { FixtureLayer, NonPlayerLayer, IgnoreRaycastLayer })
            {
                originalCollisions.Add(layer, Physics.GetIgnoreLayerCollision(FixtureLayer, layer));
                Physics.IgnoreLayerCollision(FixtureLayer, layer, false);
            }
            string name = "__MeshLabRoomWalk_" + Guid.NewGuid().ToString("N");
            folder = "Assets/" + name;
            AssetDatabase.CreateFolder("Assets", name);
            Assert.Greater(NavMesh.GetSettingsCount(), 0, "Run with an enabled NavMesh agent in the isolated test project.");
        }

        [TearDown]
        public void TearDown()
        {
            try
            {
                foreach (var bake in bakes)
                    if (bake.instance.valid) bake.instance.Remove();
                bakes.Clear();
                if (originalActive.IsValid() && originalActive.isLoaded) SceneManager.SetActiveScene(originalActive);
                foreach (var scene in scenes)
                    if (scene.IsValid() && scene.isLoaded) EditorSceneManager.CloseScene(scene, true);
                scenes.Clear();
                foreach (var item in owned)
                    if (item != null) Object.DestroyImmediate(item);
                owned.Clear();
                if (!string.IsNullOrEmpty(folder)) AssetDatabase.DeleteAsset(folder);
            }
            finally
            {
                MeshLabProjectSettings.Instance.probeScene = originalRules;
                foreach (var pair in originalCollisions) Physics.IgnoreLayerCollision(FixtureLayer, pair.Key, pair.Value);
                originalCollisions.Clear();
                Physics.SyncTransforms();
            }
            foreach (var saved in originalScenes)
            {
                Assert.IsTrue(saved.scene.IsValid() && saved.scene.isLoaded, "A pre-existing scene must stay open.");
                Assert.AreEqual(saved.dirty, saved.scene.isDirty, "Fixture creation must not dirty a pre-existing scene.");
            }
            originalScenes.Clear();
        }

        Scene AddScene(string name)
        {
            // NewScene can replace the user's unsaved Untitled scene. Create an empty temporary asset instead.
            string path = folder + "/" + name + ".unity";
            var create = typeof(EditorSceneManager).GetMethod("CreateSceneAsset", BindingFlags.Static | BindingFlags.NonPublic,
                null, new[] { typeof(string), typeof(bool) }, null);
            Assert.IsNotNull(create, "The fixture requires Unity 6000.2.6f2's CreateSceneAsset(string, bool).");
            Assert.IsTrue((bool)create.Invoke(null, new object[] { path, false }));
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            var scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);
            scenes.Add(scene);
            Assert.IsTrue(scene.IsValid() && scene.isLoaded);
            Assert.AreEqual(0, scene.rootCount);
            return scene;
        }

        static GameObject CreateInScene(Scene scene, string name, Vector3 localPosition, Func<GameObject> create)
        {
            var previous = SceneManager.GetActiveScene();
            SceneManager.SetActiveScene(scene);
            try
            {
                var go = create();
                go.name = name;
                go.layer = FixtureLayer;
                go.transform.position = Origin + localPosition;
                return go;
            }
            finally { SceneManager.SetActiveScene(previous); }
        }

        GameObject InScene(Scene scene, string name, Vector3 localPosition) =>
            CreateInScene(scene, name, localPosition, () => new GameObject());

        BoxCollider Box(Scene scene, string name, Vector3 localCentre, Vector3 size, int layer = FixtureLayer)
        {
            var go = CreateInScene(scene, name, localCentre, () => GameObject.CreatePrimitive(PrimitiveType.Cube));
            go.layer = layer;
            go.transform.localScale = size;
            return go.GetComponent<BoxCollider>();
        }

        GameObject Target(Scene scene, string name, Vector3 localCentre)
        {
            var go = InScene(scene, name, localCentre);
            var mesh = new Mesh { name = name + " fixture mesh" };
            owned.Add(mesh);
            mesh.vertices = new[] { new Vector3(-.25f, -.25f, 0), new Vector3(-.25f, .25f, 0), new Vector3(.25f, .25f, 0), new Vector3(.25f, -.25f, 0) };
            mesh.triangles = new[] { 0, 1, 2, 0, 2, 3 };
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            go.AddComponent<MeshRenderer>().sharedMaterials = Array.Empty<Material>();
            return go;
        }

        static VisibilitySettings Settings(float distance = 3.5f) => new VisibilitySettings
        {
            viewpointSpacing = 1f, maxViewpoints = 40000, maxDistance = distance,
            eyeHeight = 1.7f, crouchEyeHeight = 1f, jumpHeight = 0f,
            samplesPerObject = 16, backFaces = true, render = false,
            layers = (1 << FixtureLayer) | (1 << NonPlayerLayer) | (1 << IgnoreRaycastLayer),
            // These fixtures test the walking and the rooms; parkour onto their boxes and roofs is VisibilityParkourTests'.
            parkour = false,
            // Their passages are sized for the thin walking agent they were written for.
            playerRadius = .2f,
        };

        static ProbeNavMeshCapture.Agent Agent(float height = 1f) =>
            ProbeNavMeshCapture.AgentFor(new ProbeOutdoorSettings { PoseHeight = height });

        static int[] DataIds() => Resources.FindObjectsOfTypeAll<NavMeshData>().Select(d => d.GetInstanceID()).OrderBy(id => id).ToArray();

        static List<(Vector3, Vector3, Vector3, int)> WorldTriangles()
        {
            var mesh = NavMesh.CalculateTriangulation();
            var result = new List<(Vector3, Vector3, Vector3, int)>();
            for (int i = 0; i + 2 < mesh.indices.Length; i += 3)
            {
                var p = new[] { mesh.vertices[mesh.indices[i]], mesh.vertices[mesh.indices[i + 1]], mesh.vertices[mesh.indices[i + 2]] }
                    .OrderBy(v => v.x).ThenBy(v => v.y).ThenBy(v => v.z).ToArray();
                result.Add((p[0], p[1], p[2], mesh.areas[i / 3]));
            }
            return result;
        }

        void AssertNavigationUnchanged(int[] ids, List<(Vector3, Vector3, Vector3, int)> triangles)
        {
            CollectionAssert.AreEqual(ids, DataIds(), "Every temporary NavMeshData must be destroyed, including rejected room builds.");
            CollectionAssert.AreEquivalent(triangles, WorldTriangles(), "Registered world triangles and areas must remain unchanged.");
            foreach (var bake in bakes)
            {
                Assert.IsTrue(bake.instance.valid, "The authored bake must stay registered.");
                Assert.AreEqual(bake.owner, bake.instance.owner, "The authored bake's owner must remain unchanged.");
            }
        }

        List<ProbeTriangle> Build(Scene scene, Bounds worldRegion, float height = 1f, bool otherScenes = true)
        {
            Physics.SyncTransforms();
            var ids = DataIds();
            var triangles = WorldTriangles();
            var built = ProbeNavMeshCapture.Build(scene, worldRegion, MeshLabProjectSettings.Instance.probeScene.ForScene(scene),
                Agent(height), also: otherScenes ? scenes : null);
            AssertNavigationUnchanged(ids, triangles);
            Assert.IsNotEmpty(built, "The physical fixture must produce native walking, not an empty-build pass.");
            return built;
        }

        VisibilityScene Capture(VisibilitySettings settings, bool graph = false)
        {
            Physics.SyncTransforms();
            var ids = DataIds();
            var triangles = WorldTriangles();
            var captured = VisibilityScene.Capture(settings, out string error);
            Assert.IsNotNull(captured, error);
            if (graph)
            {
                // Exercise the real A* reflection reader without impersonating the project's AstarPath type globally.
                List<ProbeTriangle> ReadGraph(Scene each, out string source) =>
                    ProbeAstarCapture.Capture(each, typeof(VisibilityAstarFixture), out source);
                captured.notes.Clear();
                Assert.IsTrue(VisibilityScene.ReadNavMesh(captured, settings, out var vertices, out var indices, out error, ReadGraph), error);
                captured.ground = VisibilityScene.GridOnTriangles(vertices, indices, settings.viewpointSpacing, settings.maxViewpoints);
                captured.spacingUsed = settings.viewpointSpacing;
            }
            Assert.IsNotNull(captured.ground, "The fixture must fit the viewpoint budget.");
            Assert.IsNotEmpty(captured.ground);
            AssertNavigationUnchanged(ids, triangles);
            TestContext.WriteLine($"Capture: rooms={settings.walkIntoRooms}, doorsOpen={settings.doorsOpen}, crouch={settings.crouchEyeHeight}, " +
                $"viewpoints={captured.ground.Length}, registeredTriangles={triangles.Count}, liveNavMeshData={ids.Length} (unchanged).");
            return captured;
        }

        static Vector3[] Places(List<ProbeTriangle> triangles, VisibilitySettings settings)
        {
            var vertices = triangles.SelectMany(t => new[] { t.a, t.b, t.c }).ToArray();
            var result = VisibilityScene.GridOnTriangles(vertices, Enumerable.Range(0, vertices.Length).ToArray(),
                settings.viewpointSpacing, settings.maxViewpoints);
            Assert.IsNotNull(result, "The fixture must fit the viewpoint budget without silently widening it.");
            return result;
        }

        static bool NearFloor(Vector3 worldPoint, Vector3 localCentre, float half = 2f)
        {
            var d = worldPoint - Origin - localCentre;
            return Mathf.Abs(d.x) < half && Mathf.Abs(d.z) < half && Mathf.Abs(d.y) < .4f;
        }

        static bool InRoom(Vector3 point) => NearFloor(point, new Vector3(8, 0, 0));

        static void AssertState(VisibilityScene captured, VisibilitySettings settings, GameObject target, VisibilityState expected)
        {
            var result = VisibilityAnalysis.Run(captured, settings, new VisibilityProgress(), CancellationToken.None)
                .Single(r => r.target.gameObject == target);
            TestContext.WriteLine($"{target.name}: {result.state}, seen={result.seen}/{result.samples}, nearest={result.nearestSeen:0.###} m.");
            Assert.Greater(result.samples, 0, target.name + " must really be judged.");
            Assert.AreEqual(expected, result.state, target.name);
            if (expected == VisibilityState.Hidden)
            {
                Assert.AreEqual(0, result.seen, "Never seen must have no visible samples: " + target.name);
                Assert.IsFalse(result.underGround, "The fixture is inaccessible, not buried below a sampled floor.");
            }
            else Assert.Greater(result.seen, 0, "The room must have actual visible samples: " + target.name);
        }

        static VisibilityScene WithWalking(VisibilityScene captured, List<ProbeTriangle> walking, VisibilitySettings settings) => new VisibilityScene
        {
            vertices = captured.vertices, occluders = captured.occluders, targets = captured.targets,
            ground = Places(walking, settings), spacingUsed = settings.viewpointSpacing,
        };

        sealed class Room
        {
            public Scene groundScene, wallScene;
            public BoxCollider barrier;
            public GameObject target, streetTarget;
            public List<ProbeTriangle> level;
            public Bounds region;
        }

        Room MakeRoom(bool door, float thickness = .08f, int wallLayer = FixtureLayer, bool splitFloor = false)
        {
            var room = new Room { groundScene = AddScene("Ground"), wallScene = AddScene("Architecture") };
            if (splitFloor)
            {
                // A real small gap keeps two native components even when the intervening collider is ineligible.
                Box(room.groundScene, "Street floor", new Vector3(-4.05f, -.25f, 0), new Vector3(7.9f, .5f, 8));
                Box(room.groundScene, "Room floor", new Vector3(6.05f, -.25f, 0), new Vector3(11.9f, .5f, 8));
            }
            else Box(room.groundScene, "Continuous floor", new Vector3(2, -.25f, 0), new Vector3(20, .5f, 8));
            Box(room.wallScene, "Left side wall", new Vector3(6, 1.6f, -4), new Vector3(12 + thickness, 3.2f, .2f));
            Box(room.wallScene, "Right side wall", new Vector3(6, 1.6f, 4), new Vector3(12 + thickness, 3.2f, .2f));
            Box(room.wallScene, "Back wall", new Vector3(12, 1.6f, 0), new Vector3(.2f, 3.2f, 8.2f));
            Box(room.wallScene, "Roof", new Vector3(6, 3.3f, 0), new Vector3(12, .2f, 8.2f));
            if (door)
            {
                Box(room.wallScene, "Front left wall", new Vector3(0, 1.6f, -2.6f), new Vector3(thickness, 3.2f, 2.8f));
                Box(room.wallScene, "Front right wall", new Vector3(0, 1.6f, 2.6f), new Vector3(thickness, 3.2f, 2.8f));
                Box(room.wallScene, "Lintel", new Vector3(0, 2.8f, 0), new Vector3(thickness, .8f, 2.4f));
                var owner = InScene(room.wallScene, "Door_01", Vector3.zero);
                room.barrier = Box(room.wallScene, "Closed leaf", new Vector3(0, 1.2f, 0), new Vector3(thickness, 2.4f, 2.4f), wallLayer);
                room.barrier.transform.SetParent(owner.transform, true); // the real Reader must recognise the parent name
            }
            else room.barrier = Box(room.wallScene, "Sealed front wall", new Vector3(0, 1.6f, 0), new Vector3(thickness, 3.2f, 8.2f), wallLayer);
            room.target = Target(room.wallScene, "Deep room target", new Vector3(8, 1, 0));
            room.streetTarget = Target(room.groundScene, "Street target", new Vector3(-4, 1, 0));
            room.region = new Bounds(Origin + new Vector3(2, 2, 0), new Vector3(24, 12, 12));
            BakeStreet(room.groundScene, -thickness * .5f - .08f);
            room.level = ProbeNavMeshCapture.Capture(room.region);
            Assert.IsNotEmpty(room.level);
            Assert.IsFalse(Places(room.level, Settings()).Any(InRoom), "The authored bake must stop outside the room.");
            Assert.IsEmpty(ProbeNavMeshCapture.CaptureLevel(room.groundScene, out _), "In additive scenes the Unity bake is global, not scene-local.");
            Assert.IsEmpty(ProbeNavMeshCapture.CaptureLevel(room.wallScene, out _));
            Physics.SyncTransforms();
            return room;
        }

        void BakeStreet(Scene scene, float endX)
        {
            var agent = Agent();
            var settings = NavMesh.GetSettingsByIndex(0);
            settings.agentRadius = agent.Radius;
            settings.agentHeight = agent.Height;
            settings.agentClimb = agent.Climb;
            settings.agentSlope = agent.Slope;
            var source = new NavMeshBuildSource
            {
                shape = NavMeshBuildSourceShape.Box, size = new Vector3(endX + 8f, .5f, 8), area = 0,
                transform = Matrix4x4.TRS(Origin + new Vector3((endX - 8f) * .5f, -.25f, 0), Quaternion.identity, Vector3.one),
            };
            var data = NavMeshBuilder.BuildNavMeshData(settings, new List<NavMeshBuildSource> { source },
                new Bounds(Origin + new Vector3(-4, 1, 0), new Vector3(16, 8, 12)), Vector3.zero, Quaternion.identity);
            Assert.IsNotNull(data);
            owned.Add(data);
            var instance = NavMesh.AddNavMeshData(data);
            var owner = InScene(scene, "Authored bake owner", Vector3.zero);
            instance.owner = owner;
            bakes.Add((instance, owner));
            Assert.IsTrue(instance.valid);
        }

        static RaycastHit[] AcrossEntrance(int mask, QueryTriggerInteraction triggers = QueryTriggerInteraction.Ignore) =>
            Physics.RaycastAll(Origin + new Vector3(.7f, .5f, 0), Vector3.left, 1.4f, mask, triggers);

        [Test]
        public void OpenDoorInAdditiveSceneAddsViewsAndToggleRestoresAuthoredBake()
        {
            // The floor seam keeps native pieces separate even when the named door is ignored by the builder.
            // Joining them must therefore ignore the still-solid door in the production connection raycast too.
            var room = MakeRoom(door: true, splitFloor: true);
            var settings = Settings();
            Assert.IsTrue(AcrossEntrance(Physics.AllLayers).Any(h => h.collider == room.barrier), "The door's real solid collider blocks the connection ray.");
            var off = settings.Clone();
            off.walkIntoRooms = false;
            var original = Capture(off);
            CollectionAssert.AreEquivalent(Places(room.level, off), original.ground, "Disabling the extension must preserve exactly the authored viewpoints.");
            AssertState(original, off, room.target, VisibilityState.Hidden);
            AssertState(original, off, room.streetTarget, VisibilityState.Visible);

            var open = Capture(settings);
            Assert.IsTrue(open.ground.Any(InRoom));
            AssertState(open, settings, room.target, VisibilityState.Visible);
            Assert.IsTrue(open.notes.Any(n => n.Contains("rooms behind doors")), "The extension, not an unrelated collider fallback, must add the room.");
            var closedSettings = settings.Clone();
            closedSettings.doorsOpen = false;
            var closed = Capture(closedSettings);
            Assert.IsFalse(closed.ground.Any(InRoom));
            AssertState(closed, closedSettings, room.target, VisibilityState.Hidden);

            CollectionAssert.AreEquivalent(open.ground, Capture(settings).ground, "Reopening must be deterministic and release temporary data every time.");
            CollectionAssert.AreEquivalent(original.ground, Capture(off).ground);
            Assert.IsTrue(room.barrier.enabled && room.barrier.gameObject.activeInHierarchy && !room.barrier.isTrigger,
                "Doors open is an analysis setting; the fixture's physical door must not be mutated.");
        }

        [TestCase(FixtureLayer)]
        [TestCase(IgnoreRaycastLayer)]
        public void SealedRoomBehindThinWallUsesActualPhysicsRaycasts(int wallLayer)
        {
            var room = MakeRoom(door: false, wallLayer: wallLayer);
            var settings = Settings();
            var built = Build(room.groundScene, room.region);
            Assert.IsTrue(Places(built, settings).Any(InRoom), "The native builder must produce the sealed room floor before reachability rejects it.");
            var withoutObstruction = VisibilityScene.Joined(built, room.level, VisibilityScene.RoomReach);
            Assert.IsTrue(Places(withoutObstruction, settings).Any(InRoom), "The physical gap must be within RoomReach, or deleting the raycast would go undetected.");
            Assert.IsFalse(Places(VisibilityScene.Joined(built, room.level, VisibilityScene.RoomReach, (a, b) => true), settings).Any(InRoom),
                "The native room must be a separate component, not connected around the wall.");
            Assert.IsTrue(ProbeColliderCapture.StopsPlayer(room.barrier, null, FixtureLayer));
            Assert.IsTrue(AcrossEntrance(Physics.AllLayers).Any(h => h.collider == room.barrier));
            if (wallLayer == IgnoreRaycastLayer)
                Assert.IsFalse(AcrossEntrance(Physics.DefaultRaycastLayers).Any(h => h.collider == room.barrier), "The old default mask must really miss this wall.");

            var captured = Capture(settings);
            Assert.IsFalse(captured.ground.Any(InRoom), "Production ReadNavMesh must run its real all-layer Physics.RaycastAll obstruction check.");
            AssertState(captured, settings, room.target, VisibilityState.Hidden);
            AssertState(captured, settings, room.streetTarget, VisibilityState.Visible);
            AssertState(WithWalking(captured, room.level.Concat(withoutObstruction).ToList(), settings), settings, room.target, VisibilityState.Visible);
        }

        [Test]
        public void OtherAdditiveSceneWallsConstrainTheNativeRoomBuild()
        {
            var room = MakeRoom(door: false, thickness: 2.4f);
            var settings = Settings();
            var allScenes = Build(room.groundScene, room.region);
            var onlyGround = Build(room.groundScene, room.region, otherScenes: false);
            Assert.IsTrue(Places(allScenes, settings).Any(InRoom), "The sealed room still has a native floor.");
            Assert.IsFalse(Places(VisibilityScene.Joined(allScenes, room.level, VisibilityScene.RoomReach), settings).Any(InRoom),
                "A thick wall separates the native pieces beyond RoomReach, independently of ray obstruction.");
            var missingWalls = VisibilityScene.Joined(onlyGround, room.level, VisibilityScene.RoomReach);
            Assert.IsTrue(Places(missingWalls, settings).Any(InRoom), "Scene-local collection alone must reproduce the false walk through the foreign wall.");

            var captured = Capture(settings);
            Assert.IsFalse(captured.ground.Any(InRoom));
            AssertState(captured, settings, room.target, VisibilityState.Hidden);
            AssertState(WithWalking(captured, room.level.Concat(missingWalls).ToList(), settings), settings, room.target, VisibilityState.Visible);
        }

        [Test]
        public void CrouchOnlyPassageExtendsWalkingUsingTheLowestEnabledPose()
        {
            var room = MakeRoom(door: true);
            Object.DestroyImmediate(room.barrier.gameObject); // a genuinely empty aperture; this case tests body height
            Box(room.wallScene, "Low passage ceiling", new Vector3(2, 1.65f, 0), new Vector3(4.4f, .5f, 8.2f)); // 1.4 m clearance
            var crouched = Settings();
            var standing = crouched.Clone();
            standing.crouchEyeHeight = 0f;
            var crouchBuild = Build(room.groundScene, room.region, 1f);
            var standBuild = Build(room.groundScene, room.region, 1.7f);
            Assert.IsTrue(Places(crouchBuild, crouched).Any(p => NearFloor(p, new Vector3(2, 0, 0), 1f)));
            Assert.IsFalse(Places(standBuild, standing).Any(p => NearFloor(p, new Vector3(2, 0, 0), 1f)), "A standing body cannot fit the 1.4 m tunnel.");
            Assert.IsTrue(Places(standBuild, standing).Any(InRoom), "The room past the tunnel exists but is disconnected for a standing body.");

            var crouchScene = Capture(crouched);
            var standScene = Capture(standing);
            Assert.IsTrue(crouchScene.ground.Any(InRoom));
            Assert.IsFalse(standScene.ground.Any(InRoom));
            AssertState(crouchScene, crouched, room.target, VisibilityState.Visible);
            AssertState(standScene, standing, room.target, VisibilityState.Hidden);
        }

        [Test]
        public void BuiltRoofAndDisconnectedPlatformDoNotBecomeViewpoints()
        {
            var room = MakeRoom(door: true);
            // Keep the platform in the ground scene's region: a separate unbaked scene has its own collider fallback.
            Box(room.groundScene, "Detached platform", new Vector3(23, -.25f, 0), new Vector3(6, .5f, 6));
            var platformTarget = Target(room.groundScene, "Detached platform target", new Vector3(23, 1, 0));
            var roofTarget = Target(room.wallScene, "Roof target", new Vector3(6, 4.4f, 0));
            room.region.Encapsulate(new Bounds(Origin + new Vector3(23, 2, 0), new Vector3(8, 8, 8)));
            var settings = Settings();
            var built = Build(room.groundScene, room.region);
            var raw = Places(built, settings);
            Assert.IsTrue(raw.Any(p => NearFloor(p, new Vector3(6, 3.4f, 0))), "A roof omitted by the builder would make this test vacuous.");
            Assert.IsTrue(raw.Any(p => NearFloor(p, new Vector3(23, 0, 0))), "The disconnected platform must also really be built.");

            var captured = Capture(settings);
            Assert.IsTrue(captured.ground.Any(InRoom));
            Assert.IsFalse(captured.ground.Any(p => NearFloor(p, new Vector3(6, 3.4f, 0))));
            Assert.IsFalse(captured.ground.Any(p => NearFloor(p, new Vector3(23, 0, 0))));
            AssertState(captured, settings, room.target, VisibilityState.Visible);
            AssertState(captured, settings, roofTarget, VisibilityState.Hidden);
            AssertState(captured, settings, platformTarget, VisibilityState.Hidden);
            var noReachability = WithWalking(captured, built, settings);
            AssertState(noReachability, settings, roofTarget, VisibilityState.Visible);
            AssertState(noReachability, settings, platformTarget, VisibilityState.Visible);
        }

        [TestCase("trigger")]
        [TestCase("non-player layer")]
        [TestCase("scene reference root")]
        public void IneligibleColliderAcrossARealGapDoesNotBlockTheJoin(string kind)
        {
            var room = MakeRoom(door: false, splitFloor: true);
            if (kind == "trigger") room.barrier.isTrigger = true;
            else if (kind == "non-player layer")
            {
                room.barrier.gameObject.layer = NonPlayerLayer;
                Physics.IgnoreLayerCollision(FixtureLayer, NonPlayerLayer, true);
            }
            else
            {
                MeshLabProjectSettings.Instance.probeScene.referenceRoot = "FixtureReference";
                InScene(room.groundScene, "FixtureReference", Vector3.zero);
                var ownReference = InScene(room.wallScene, "FixtureReference", Vector3.zero);
                room.barrier.transform.SetParent(ownReference.transform, true);
            }
            Physics.SyncTransforms();
            Assert.IsTrue(AcrossEntrance(Physics.AllLayers, QueryTriggerInteraction.Collide).Any(h => h.collider == room.barrier),
                "The ineligible collider must actually lie across the joining ray.");
            var settings = Settings();
            var built = Build(room.groundScene, room.region);
            Assert.IsTrue(Places(VisibilityScene.Joined(built, room.level, VisibilityScene.RoomReach), settings).Any(InRoom));
            Assert.IsFalse(Places(VisibilityScene.Joined(built, room.level, VisibilityScene.RoomReach, (a, b) => true), settings).Any(InRoom),
                "The physical gap must keep the room separate: an overlapping component would bypass the collider eligibility check.");

            var captured = Capture(settings);
            Assert.IsTrue(captured.ground.Any(InRoom), "Only colliders eligible for the native build may obstruct a room connection: " + kind);
            AssertState(captured, settings, room.target, VisibilityState.Visible);
        }
    }
}
#endif
