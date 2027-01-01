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

namespace SashaRX.MeshLab.Tests
{
    // Native NavMesh builds and actual additive scenes: none of these tests substitutes a walkability predicate.
    public sealed class VisibilityNavMeshTests
    {
        const int FixtureLayer = 31;
        static readonly Vector3 Origin = new Vector3(1200f, 100f, 1600f);
        readonly List<Scene> scenes = new List<Scene>();
        readonly List<Object> owned = new List<Object>();
        readonly List<NavMeshDataInstance> instances = new List<NavMeshDataInstance>();
        Scene originalActive;
        ProbeSceneRules originalRules;
        bool originalLayerIgnore;
        string folder;

        [SetUp]
        public void SetUp()
        {
            originalActive = SceneManager.GetActiveScene();
            originalRules = MeshLabProjectSettings.Instance.probeScene;
            MeshLabProjectSettings.Instance.probeScene = Rules();
            originalLayerIgnore = Physics.GetIgnoreLayerCollision(FixtureLayer, FixtureLayer);
            Physics.IgnoreLayerCollision(FixtureLayer, FixtureLayer, false);
            string name = "__MeshLabVisibilityNavMesh_" + Guid.NewGuid().ToString("N");
            folder = "Assets/" + name;
            AssetDatabase.CreateFolder("Assets", name);
            Assert.Greater(NavMesh.GetSettingsCount(), 0, "The isolated test project needs a NavMesh agent setting.");
        }

        [TearDown]
        public void TearDown()
        {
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

        static ProbeSceneRules Rules() => new ProbeSceneRules { playerLayer = FixtureLayer, referenceRoot = "" };

        static ProbeNavMeshCapture.Agent Agent(float height = 1f) =>
            ProbeNavMeshCapture.AgentFor(new ProbeOutdoorSettings { PoseHeight = height });

        static VisibilitySettings Settings(float distance = 20f) => new VisibilitySettings
        {
            viewpointSpacing = 1f, maxViewpoints = 40000, maxDistance = distance,
            eyeHeight = 1.7f, crouchEyeHeight = 1f, jumpHeight = 0f,
            samplesPerObject = 16, backFaces = true, layers = 1 << FixtureLayer,
            // These fixtures test the walking and the rooms; parkour onto their boxes and roofs is VisibilityParkourTests'.
            parkour = false,
            // Their passages are sized for the thin walking agent they were written for.
            playerRadius = .2f,
        };

        Scene AddScene(string name)
        {
            // Unity 6000.2.6f2's scene-asset creator writes an empty scene without saving/replacing the user's Untitled scene.
            // Saving a preview scene is unsupported. Reflection is test-only; absence of the expected API fails the fixture.
            string path = folder + "/" + name + ".unity";
            var create = typeof(EditorSceneManager).GetMethod("CreateSceneAsset", BindingFlags.Static | BindingFlags.NonPublic,
                null, new[] { typeof(string), typeof(bool) }, null);
            Assert.IsNotNull(create, "The scene fixture requires Unity 6000.2.6f2's CreateSceneAsset(string, bool) API.");
            Assert.IsTrue((bool)create.Invoke(null, new object[] { path, false }), "Creating an empty fixture scene must succeed.");
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            var scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);
            scenes.Add(scene);
            Assert.IsTrue(scene.IsValid() && scene.isLoaded);
            Assert.AreEqual(0, scene.rootCount, "The temporary scene must contain no default objects.");
            return scene;
        }

        static GameObject InScene(Scene scene, string name, Vector3 position)
        {
            // Allocate in a fixture scene, so the user's active scene never gets a transient object or a dirty flag.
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

        BoxCollider Floor(Scene scene, Vector3 centre, float side = 12f)
        {
            var go = InScene(scene, "Collider-only floor", centre - Vector3.up * .25f);
            var collider = go.AddComponent<BoxCollider>();
            collider.size = new Vector3(side, .5f, side);
            return collider;
        }

        GameObject Quad(Scene scene, string name, Vector3 centre, float half, bool horizontal = false)
        {
            var go = InScene(scene, name, centre);
            var mesh = new Mesh { name = name + " mesh" };
            owned.Add(mesh);
            mesh.vertices = horizontal
                ? new[] { new Vector3(-half, 0, -half), new Vector3(-half, 0, half), new Vector3(half, 0, half), new Vector3(half, 0, -half) }
                : new[] { new Vector3(-half, -half, 0), new Vector3(-half, half, 0), new Vector3(half, half, 0), new Vector3(half, -half, 0) };
            mesh.triangles = new[] { 0, 1, 2, 0, 2, 3 };
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            go.AddComponent<MeshRenderer>().sharedMaterials = Array.Empty<Material>();
            return go;
        }

        NavMeshData BuildData(Vector3 floorCentre, float side, Bounds region)
        {
            var agent = Agent();
            var settings = NavMesh.GetSettingsByIndex(0);
            settings.agentRadius = agent.Radius;
            settings.agentHeight = agent.Height;
            settings.agentClimb = agent.Climb;
            settings.agentSlope = agent.Slope;
            var source = new NavMeshBuildSource
            {
                shape = NavMeshBuildSourceShape.Box, size = new Vector3(side, .5f, side),
                transform = Matrix4x4.TRS(floorCentre - Vector3.up * .25f, Quaternion.identity, Vector3.one), area = 0,
            };
            var data = NavMeshBuilder.BuildNavMeshData(settings, new List<NavMeshBuildSource> { source }, region, Vector3.zero, Quaternion.identity);
            Assert.IsNotNull(data, "The fixture's plain floor must produce native NavMeshData.");
            owned.Add(data);
            return data;
        }

        NavMeshDataInstance Bake(Vector3 floorCentre, float side = 12f, GameObject owner = null, Bounds? region = null)
        {
            var data = BuildData(floorCentre, side, region ?? new Bounds(floorCentre, new Vector3(side + 4f, 20f, side + 4f)));
            var instance = NavMesh.AddNavMeshData(data);
            instances.Add(instance);
            Assert.IsTrue(instance.valid);
            if (owner != null) instance.owner = owner;
            Assert.IsTrue(ProbeNavMeshCapture.Capture(new Bounds(floorCentre, Vector3.one * 2f)).Count > 0);
            return instance;
        }

        static VisibilityScene Capture(VisibilitySettings settings)
        {
            Physics.SyncTransforms();
            var result = VisibilityScene.Capture(settings, out string error);
            Assert.IsNotNull(result, error);
            Assert.IsNotEmpty(result.ground);
            return result;
        }

        static VisibilityResult Result(VisibilityScene scene, VisibilitySettings settings, GameObject target) =>
            VisibilityAnalysis.Run(scene, settings, new VisibilityProgress(), CancellationToken.None).Single(r => r.target.gameObject == target);

        static bool NearFloor(Vector3 point, Vector3 centre, float half = 4f) =>
            Mathf.Abs(point.x - centre.x) < half && Mathf.Abs(point.z - centre.z) < half && Mathf.Abs(point.y - centre.y) < .4f;

        static Vector3[] BakedPlaces(VisibilitySettings settings)
        {
            var triangulation = NavMesh.CalculateTriangulation();
            var places = VisibilityScene.GridOnTriangles(triangulation.vertices, triangulation.indices, settings.viewpointSpacing, settings.maxViewpoints);
            Assert.IsNotNull(places, "The isolated fixture should stay within the viewpoint budget.");
            return places;
        }

        static int[] DataIds() => Resources.FindObjectsOfTypeAll<NavMeshData>().Select(data => data.SessionId()).OrderBy(id => id).ToArray();

        static (Vector3, Vector3, Vector3, int) TriangleKey(Vector3 a, Vector3 b, Vector3 c, int area)
        {
            var points = new[] { a, b, c }.OrderBy(p => p.x).ThenBy(p => p.y).ThenBy(p => p.z).ToArray();
            return (points[0], points[1], points[2], area);
        }

        static List<(Vector3, Vector3, Vector3, int)> Triangles(NavMeshTriangulation mesh)
        {
            var result = new List<(Vector3, Vector3, Vector3, int)>();
            for (int i = 0; i + 2 < mesh.indices.Length; i += 3)
                result.Add(TriangleKey(mesh.vertices[mesh.indices[i]], mesh.vertices[mesh.indices[i + 1]], mesh.vertices[mesh.indices[i + 2]], mesh.areas[i / 3]));
            return result;
        }

        static void AssertUnchanged(List<(Vector3, Vector3, Vector3, int)> before, int[] ids, NavMeshDataInstance baked)
        {
            Assert.IsTrue(baked.valid, "The user's registered NavMesh must remain registered.");
            CollectionAssert.AreEquivalent(before, Triangles(NavMesh.CalculateTriangulation()), "World-space triangles and areas must be unchanged.");
            CollectionAssert.AreEqual(ids, DataIds(), "Every temporary NavMeshData must have been destroyed.");
        }

        [Test]
        public void BakedNavMeshDoesNotHideColliderOnlyAdditiveScene()
        {
            var a = AddScene("BakedOnly");
            var b = AddScene("CollidersOnly");
            var other = Origin + Vector3.right * 120f;
            var targetA = Quad(a, "Target on baked-only walking", Origin + Vector3.up * 1.4f, .4f);
            Bake(Origin, owner: targetA); // Deliberately no colliders in A: its baked places must not be lost.
            Floor(b, other);
            // Raised eight metres, so a target-only build region misses the physical floor (#527's earlier bounds fix).
            var targetB = Quad(b, "Raised target above collider walking", other + Vector3.up * 8f, .4f);
            var settings = Settings();
            var bakedOnly = BakedPlaces(settings);
            Assert.IsFalse(bakedOnly.Any(p => NearFloor(p, other)), "The repro needs no pre-existing NavMesh in B.");
            Assert.IsEmpty(ProbeNavMeshCapture.CaptureLevel(b, out _), "CaptureLevel must not mistake A's global NavMesh for B's own.");

            var captured = Capture(settings);
            Assert.IsTrue(captured.ground.Any(p => NearFloor(p, Origin)), "Baked-only A must retain its places.");
            Assert.IsTrue(captured.ground.Any(p => NearFloor(p, other)), "B's collider fallback must run despite A's baked NavMesh.");
            Assert.AreEqual(VisibilityState.Visible, Result(captured, settings, targetA).state);
            Assert.AreEqual(VisibilityState.Visible, Result(captured, settings, targetB).state);

            captured.ground = bakedOnly;
            var oldResult = Result(captured, settings, targetB);
            Assert.AreEqual(VisibilityState.Hidden, oldResult.state, "Negative control: the old global early return really produces Never seen.");
            Assert.AreEqual(0, oldResult.seen);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void MixedUnityAstarAndColliderScenesDoNotProduceFalseNeverSeen(bool withUnity)
        {
            var a = AddScene("Unity");
            var b = AddScene("Astar");
            var c = AddScene("Colliders");
            var graphCentre = Origin + Vector3.right * 120f;
            var colliderCentre = Origin + Vector3.right * 240f;
            var targetA = withUnity ? Quad(a, "Unity target", Origin + Vector3.up * 1.4f, .4f) : null;
            var targetB = Quad(b, "Astar target", graphCentre + Vector3.up * 1.4f, .4f);
            var targetC = Quad(c, "Collider target", colliderCentre + Vector3.up * 1.4f, .4f);
            if (withUnity) Bake(Origin, owner: targetA);
            else Assert.IsEmpty(NavMesh.CalculateTriangulation().indices, "Run the no-Unity case in the isolated test project, with no unrelated baked NavMesh loaded.");
            InScene(b, "Scene-local Astar fixture", graphCentre).AddComponent<VisibilityAstarFixture>().SetFloor(graphCentre, 6f);
            Floor(c, colliderCentre);
            var settings = Settings();
            var captured = Capture(settings);
            captured.notes.Clear();

            // Use the real reflection reader with an explicit fixture type, without globally impersonating AstarPath.
            List<ProbeTriangle> ReadGraph(Scene each, out string source) => ProbeAstarCapture.Capture(each, typeof(VisibilityAstarFixture), out source);
            var graph = ReadGraph(b, out _);
            Assert.AreEqual(2, graph.Count);
            var graphVertices = graph.SelectMany(t => new[] { t.a, t.b, t.c }).ToArray();
            var oldGround = withUnity ? BakedPlaces(settings) : VisibilityScene.GridOnTriangles(
                graphVertices, Enumerable.Range(0, graphVertices.Length).ToArray(), settings.viewpointSpacing, settings.maxViewpoints);
            Assert.IsTrue(VisibilityScene.ReadNavMesh(captured, settings, out var vertices, out var indices, out string error, ReadGraph), error);
            captured.ground = VisibilityScene.GridOnTriangles(vertices, indices, settings.viewpointSpacing, settings.maxViewpoints);
            Assert.IsNotNull(captured.ground);
            captured.spacingUsed = settings.viewpointSpacing;
            if (withUnity) Assert.IsTrue(captured.ground.Any(p => NearFloor(p, Origin)));
            Assert.IsTrue(captured.ground.Any(p => NearFloor(p, graphCentre)));
            Assert.IsTrue(captured.ground.Any(p => NearFloor(p, colliderCentre)));
            foreach (var target in new[] { targetA, targetB, targetC }.Where(t => t != null))
                Assert.AreEqual(VisibilityState.Visible, Result(captured, settings, target).state, target.name);
            Assert.IsTrue(captured.notes.Any(note => note.Contains("A*")), "Mixed-source diagnostics must include A*.");
            Assert.IsTrue(captured.notes.Any(note => note.Contains("colliders")), "Mixed-source diagnostics must include the built fallback.");

            captured.ground = oldGround;
            Assert.AreEqual(withUnity ? VisibilityState.Hidden : VisibilityState.Visible, Result(captured, settings, targetB).state);
            Assert.AreEqual(VisibilityState.Hidden, Result(captured, settings, targetC).state);
        }

        [Test]
        public void CrouchPassageUsesTheLowestEnabledPose()
        {
            var a = AddScene("DistantBaked");
            var b = AddScene("LowPassage");
            var other = Origin + Vector3.right * 120f;
            var distant = Quad(a, "Distant target", Origin + Vector3.up, .4f);
            Bake(Origin, owner: distant);
            Floor(b, other, 24f);
            // A 1.4 m clear passage: native voxelisation has a generous margin for the 1 m body, but cannot fit 1.7 m.
            var ceiling = Quad(b, "Passage ceiling", other + Vector3.up * 1.4f, 5f, true);
            var ceilingCollider = ceiling.AddComponent<BoxCollider>();
            ceilingCollider.center = Vector3.up * .25f;
            ceilingCollider.size = new Vector3(10f, .5f, 10f);
            var target = Quad(b, "Only visible from inside the passage", other + Vector3.up * .7f, .2f);
            var crouched = Settings(2.5f);
            var standing = crouched.Clone();
            standing.crouchEyeHeight = 0f;

            var crouchScene = Capture(crouched);
            var standScene = Capture(standing);
            Assert.IsTrue(crouchScene.ground.Any(p => NearFloor(p, other, 2f)), "Crouched navigation must include the low passage.");
            Assert.IsFalse(standScene.ground.Any(p => NearFloor(p, other, 2f)), "The negative control must exclude the standing body.");
            Assert.AreEqual(VisibilityState.Visible, Result(crouchScene, crouched, target).state);
            Assert.AreEqual(VisibilityState.Hidden, Result(standScene, standing, target).state);
        }

        [Test]
        public void BuildDoesNotReturnForeignNavMeshTriangles()
        {
            var scene = AddScene("SmallLocalFloor");
            Floor(scene, Origin, 8f);
            var region = new Bounds(Origin + Vector3.up * 3f, new Vector3(90f, 24f, 90f));
            var baked = Bake(Origin + Vector3.up * 6f, 80f, region: region);
            var before = Triangles(NavMesh.CalculateTriangulation());
            var ids = DataIds();
            Physics.SyncTransforms();

            var built = ProbeNavMeshCapture.Build(scene, region, Rules().ForScene(scene), Agent());

            Assert.IsNotEmpty(built);
            Assert.IsTrue(built.All(t => Mathf.Abs(t.Center.y - Origin.y) < .4f), "A nearby foreign baked surface must not enter the local build.");
            var kept = ProbeNavMeshCapture.KeepGround(built, .1f, out _, 6f);
            Assert.IsNotEmpty(kept, "A foreign 80 m floor must not suppress the local 8 m ground by GroundShare.");
            Assert.IsTrue(kept.Any(t => NearFloor(t.Center, Origin)));
            AssertUnchanged(before, ids, baked);
        }

        [Test]
        public void CoincidentBuiltAndBakedTrianglesAreKeptOnce()
        {
            var scene = AddScene("CoincidentFloor");
            Floor(scene, Origin);
            var region = new Bounds(Origin, new Vector3(16f, 20f, 16f));
            var baked = Bake(Origin, region: region);
            var before = Triangles(NavMesh.CalculateTriangulation());
            var ids = DataIds();
            var expected = ProbeNavMeshCapture.Capture(region).Select(t => TriangleKey(t.a, t.b, t.c, t.source)).ToArray();
            Physics.SyncTransforms();

            var built = ProbeNavMeshCapture.Build(scene, region, Rules().ForScene(scene), Agent());

            Assert.IsNotEmpty(built, "Set subtraction would incorrectly erase coincident temporary triangles.");
            CollectionAssert.AreEquivalent(expected, built.Select(t => TriangleKey(t.a, t.b, t.c, t.source)).ToArray());
            AssertUnchanged(before, ids, baked);
        }

        [Test]
        public void RepeatedCaptureReleasesTemporaryDataAndPreservesBakedNavMesh()
        {
            var a = AddScene("PersistentBaked");
            var b = AddScene("RepeatedFallback");
            var other = Origin + Vector3.right * 120f;
            var target = Quad(a, "Baked target", Origin + Vector3.up, .4f);
            var baked = Bake(Origin, owner: target);
            Floor(b, other);
            Quad(b, "Fallback target", other + Vector3.up, .4f);
            var before = Triangles(NavMesh.CalculateTriangulation());
            var ids = DataIds();
            Vector3[] first = null;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                var captured = Capture(Settings());
                Assert.IsTrue(captured.ground.Any(p => NearFloor(p, other)));
                if (first == null) first = captured.ground;
                else CollectionAssert.AreEquivalent(first, captured.ground, "Repeated capture must give the same viewpoints.");
                AssertUnchanged(before, ids, baked);
            }
        }

        [TestCase(1)]
        [TestCase(2)]
        public void CaptureFailureReleasesTemporaryData(int failAtCapture)
        {
            var scene = AddScene("FailureOwner");
            var target = Quad(scene, "Existing owner", Origin + Vector3.up, .4f);
            var baked = Bake(Origin, owner: target);
            var region = new Bounds(Origin + Vector3.right * 120f, Vector3.one * 20f);
            Floor(scene, region.center);
            Physics.SyncTransforms();
            // What the tests before this one left kept is no data of this build's.
            ProbeNavMeshBuild.ForgetKept();
            var before = Triangles(NavMesh.CalculateTriangulation());
            var ids = DataIds();
            int calls = 0;
            var injected = new InvalidOperationException("Injected triangulation failure");

            using (var build = new ProbeNavMeshBuild(scene, region, Rules().ForScene(scene), Agent(), null, null, inSteps: false))
            {
                build.Triangulate = () =>
                {
                    if (++calls == failAtCapture)
                    {
                        if (calls == 2)
                            Assert.IsNotEmpty(ProbeNavMeshCapture.Capture(region), "The temporary data must really be registered before the injected failure.");
                        throw injected;
                    }
                    return ProbeNavMeshCapture.Triangulate();
                };
                Assert.AreSame(injected, Assert.Throws<InvalidOperationException>(() => ProbeHierarchyWalk.Drain(build.Run(null))));
                Assert.IsFalse(build.Built);
            }

            Assert.AreEqual(failAtCapture, calls);
            Assert.AreEqual(0, ProbeNavMeshBuild.Alive, "Ownership includes destruction if the read fails before or after registration.");
            Assert.AreEqual(0, ProbeNavMeshBuild.Kept, "The data of a build that failed is not kept for the next one.");
            AssertUnchanged(before, ids, baked);
        }

        [Test]
        public void DisposedBuildCannotBeStartedOrResumedAfterGathering()
        {
            ProbeNavMeshBuild.ForgetKept();
            var scene = AddScene("DisposedBuild");
            Floor(scene, Origin);
            Physics.SyncTransforms();
            var region = new Bounds(Origin, new Vector3(16f, 20f, 16f));
            var before = DataIds();
            using (var build = new ProbeNavMeshBuild(scene, region, Rules().ForScene(scene), Agent(), null, null, inSteps: false))
            using (var steps = build.Run(() => true))
            {
                Assert.IsTrue(steps.MoveNext(), "pause while gathering sources");
                build.Dispose();
                Assert.IsFalse(steps.MoveNext(), "a disposed build must not allocate or register new data");
                Assert.IsFalse(build.Built);
                using (var again = build.Run(null))
                    Assert.Throws<InvalidOperationException>(() => again.MoveNext());
            }
            Assert.AreEqual(0, ProbeNavMeshBuild.Alive);
            Assert.AreEqual(0, ProbeNavMeshBuild.Kept);
            CollectionAssert.AreEquivalent(before, DataIds());
        }

        [Test]
        public void DisposingOnlyTheBuildIteratorReleasesDataOnReadFailure()
        {
            ProbeNavMeshBuild.ForgetKept();
            var scene = AddScene("IteratorFailure");
            Floor(scene, Origin);
            Physics.SyncTransforms();
            var region = new Bounds(Origin, new Vector3(16f, 20f, 16f));
            var before = DataIds();
            using (var build = new ProbeNavMeshBuild(scene, region, Rules().ForScene(scene), Agent(), null, null, inSteps: false))
            {
                build.Triangulate = () => throw new InvalidOperationException("read before registration");
                using (var steps = build.Run(null))
                    Assert.Throws<InvalidOperationException>(() => steps.MoveNext());
                // Assert before disposing the owner: the iterator must have already released its data.
                Assert.AreEqual(0, ProbeNavMeshBuild.Alive);
                Assert.AreEqual(0, ProbeNavMeshBuild.Kept);
                CollectionAssert.AreEquivalent(before, DataIds());
            }
        }

        [UnityEngine.TestTools.UnityTest]
        public System.Collections.IEnumerator CancellingAnAsyncBuildKeepsNoData()
        {
            ProbeNavMeshBuild.ForgetKept();
            var scene = AddScene("AsyncCancel");
            Floor(scene, Origin);
            Physics.SyncTransforms();
            var before = DataIds();
            var region = new Bounds(Origin, new Vector3(16f, 20f, 16f));
            using (var build = new ProbeNavMeshBuild(scene, region, Rules().ForScene(scene), Agent(), null, null, inSteps: true))
            using (var steps = build.Run(null))
            {
                Assert.IsTrue(steps.MoveNext(), "pause during the native build or before its registration");
                build.Dispose();
                Assert.IsFalse(steps.MoveNext());
                Assert.IsFalse(build.Built);
            }
            yield return null;
            Assert.AreEqual(0, ProbeNavMeshBuild.Alive);
            Assert.AreEqual(0, ProbeNavMeshBuild.Kept);
            CollectionAssert.AreEquivalent(before, DataIds());
        }

        [Test]
        public void TheKeptDataGoesWithAnySceneThatIsInItAndWithNoOther()
        {
            ProbeNavMeshBuild.ForgetKept();
            var scene = AddScene("KeptMain");
            var added = AddScene("KeptAdded");
            var other = AddScene("KeptOther");
            Floor(scene, Origin);
            Physics.SyncTransforms();
            var region = new Bounds(Origin, new Vector3(16f, 20f, 16f));
            using (var build = new ProbeNavMeshBuild(scene, region, Rules().ForScene(scene), Agent(), null, new[] { added }, inSteps: false))
            using (var steps = build.Run(null))
                while (steps.MoveNext())
                {
                    // Built in one call.
                }
            Assert.AreEqual(1, ProbeNavMeshBuild.Kept);

            UnityEditor.SceneManagement.EditorSceneManager.CloseScene(other, true);
            Assert.AreEqual(1, ProbeNavMeshBuild.Kept, "The scene closed is not in it.");
            UnityEditor.SceneManagement.EditorSceneManager.CloseScene(added, true);
            Assert.AreEqual(0, ProbeNavMeshBuild.Kept, "The colliders of the scene closed are in it.");
        }

        [Test]
        public void ASecondBuildOfTheSameSceneTakesTheKeptDataAndGivesTheSameFloor()
        {
            ProbeNavMeshBuild.ForgetKept();
            var scene = AddScene("KeptFloor");
            Floor(scene, Origin);
            var region = new Bounds(Origin, new Vector3(16f, 20f, 16f));
            Physics.SyncTransforms();

            var first = ProbeNavMeshCapture.Build(scene, region, Rules().ForScene(scene), Agent());
            Assert.AreEqual(1, ProbeNavMeshBuild.Kept, "A build that ended well keeps its data.");
            var second = ProbeNavMeshCapture.Build(scene, region, Rules().ForScene(scene), Agent());

            Assert.IsNotEmpty(first);
            CollectionAssert.AreEquivalent(first.Select(t => TriangleKey(t.a, t.b, t.c, t.source)).ToArray(),
                second.Select(t => TriangleKey(t.a, t.b, t.c, t.source)).ToArray());
            Assert.AreEqual(1, ProbeNavMeshBuild.Kept, "The kept data is taken and kept again, not added to.");
            Assert.AreEqual(0, ProbeNavMeshBuild.Alive);
            ProbeNavMeshBuild.ForgetKept();
        }

        [Test]
        public void AnUpdateOfTheKeptDataAfterAChangeGivesWhatAFreshBuildGives()
        {
            ProbeNavMeshBuild.ForgetKept();
            var scene = AddScene("KeptFloorChanged");
            Floor(scene, Origin);
            var region = new Bounds(Origin, new Vector3(16f, 20f, 16f));
            Physics.SyncTransforms();
            ProbeNavMeshCapture.Build(scene, region, Rules().ForScene(scene), Agent());

            // A block set down on the floor: its tiles change, the rest stay.
            var block = InScene(scene, "Block", Origin + new Vector3(2f, 1f, 2f));
            block.AddComponent<BoxCollider>().size = new Vector3(2f, 2f, 2f);
            Physics.SyncTransforms();
            var updated = ProbeNavMeshCapture.Build(scene, region, Rules().ForScene(scene), Agent());
            ProbeNavMeshBuild.ForgetKept();
            var fresh = ProbeNavMeshCapture.Build(scene, region, Rules().ForScene(scene), Agent());

            Assert.IsFalse(updated.Any(t => NearFloor(t.Center, Origin + new Vector3(2f, 0f, 2f), .5f)), "The floor under the block is gone.");
            Assert.AreEqual(Area(fresh), Area(updated), .01f, "The kept data updated walks where a fresh build does.");
            ProbeNavMeshBuild.ForgetKept();
        }

        static float Area(List<ProbeTriangle> triangles) => triangles.Sum(t => t.Area);
    }
}
#endif
