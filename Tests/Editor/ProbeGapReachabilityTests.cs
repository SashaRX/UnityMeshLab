using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
#if MESHLAB_AI_MODULE
using UnityEngine.AI;
#endif

namespace SashaRX.UnityMeshLab.Tests
{
    // The EditMode runner enters Play Mode to create a genuinely separate PhysX world. Everything in that world,
    // including navigation built by a test, is temporary; no scene asset or existing NavMesh is replaced.
    [NonParallelizable]
    public sealed class ProbeGapReachabilityTests
    {
        private static readonly Vector3 Origin = new Vector3(10000f, 0f, 10000f);
        private static readonly ProbeTriangle[] NoNavigation = new ProbeTriangle[0];
        private readonly List<GameObject> _objects = new List<GameObject>();
        private readonly List<Scene> _scenes = new List<Scene>();
        private readonly Dictionary<int, bool> _layerCollisions = new Dictionary<int, bool>();
        private Scene _scene;
        private Scene _originalScene;
        private ProbeSceneRules _rules;
#if MESHLAB_AI_MODULE
        private readonly List<NavMeshData> _navigation = new List<NavMeshData>();
        private readonly List<NavMeshDataInstance> _instances = new List<NavMeshDataInstance>();
#endif

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            yield return new EnterPlayMode();
            _originalScene = SceneManager.GetActiveScene();
            _scene = CreatePhysicsScene("Gap reachability");
            _rules = new ProbeSceneRules();
            PlayerIgnores(0, false);
            PlayerIgnores(2, false);
            Assert.AreNotEqual(Physics.defaultPhysicsScene, _scene.GetPhysicsScene());
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
#if MESHLAB_AI_MODULE
            foreach (var instance in _instances)
                instance.Remove();
            _instances.Clear();
            foreach (var data in _navigation.Where(data => data != null))
                Object.DestroyImmediate(data);
            _navigation.Clear();
#endif
            if (_rules != null)
                foreach (var pair in _layerCollisions)
                    Physics.IgnoreLayerCollision(_rules.playerLayer, pair.Key, pair.Value);
            _layerCollisions.Clear();
            foreach (var item in _objects.Where(item => item != null))
                Object.DestroyImmediate(item);
            _objects.Clear();
            if (_originalScene.IsValid() && _originalScene.isLoaded)
                SceneManager.SetActiveScene(_originalScene);
            foreach (var scene in _scenes)
                if (scene.IsValid() && scene.isLoaded)
                    yield return SceneManager.UnloadSceneAsync(scene);
            _scenes.Clear();
            if (Application.isPlaying)
                yield return new ExitPlayMode();
        }

        [TestCase(2.55f, true)]
        [TestCase(2.58f, true)]
        [TestCase(2.60f, true)]
        [TestCase(2.61f, false)]
        public void HeightLimitIsMeasuredFromTheMidpoint(float height, bool expected)
        {
            Ground();
            var at = Point(0f, height, 0f);
            var reach = Capture();

            Assert.AreEqual(expected, reach.Reached(at));
            if (height > 2.55f && height <= 2.6f)
                Assert.IsFalse(LegacyReached(at), "The old 2.6 m ray loses the 5 cm added above the midpoint.");
        }

        [Test]
        public void AHorizontalSurfaceAboveTheMidpointIsNotItsFloor()
        {
            Box("Thin surface above", Point(0f, .015f, 0f), new Vector3(20f, .01f, 20f));
            var at = Point(0f, 0f, 0f);
            var reach = Capture();

            Assert.IsTrue(LegacyReached(at), "The origin bias lets the old ray look down onto a surface above its midpoint.");
            Assert.IsFalse(reach.Reached(at));
        }

        [TestCase(.8f)]
        [TestCase(5f)]
        public void AnIsolatedTableOrRoofIsNotTheGroundWithoutNavigation(float surfaceHeight)
        {
            Ground();
            Box("Isolated top", Point(0f, surfaceHeight - .1f, 0f), new Vector3(2f, .2f, 2f));
            var at = Point(0f, surfaceHeight + 1f, 0f);
            var reach = Capture();

            Assert.IsTrue(LegacyReached(at));
            Assert.IsFalse(reach.Reached(at), "An upward normal does not connect the top to the ground.");
            Assert.IsTrue(reach.Reached(Point(4f, 1f, 0f)), "The no-NavMesh fallback must keep the surrounding ground.");
        }

        [TestCase(false)]
        [TestCase(true)]
        public void TriggerOnlyGroundIsRejectedRegardlessOfGlobalTriggerQueries(bool queriesHitTriggers)
        {
            Ground().isTrigger = true;
            bool before = Physics.queriesHitTriggers;
            try
            {
                Physics.queriesHitTriggers = queriesHitTriggers;
                Assert.IsFalse(Capture().Reached(Point(0f, 1f, 0f)));
            }
            finally
            {
                Physics.queriesHitTriggers = before;
            }
        }

        [Test]
        public void ATriggerAboveTheFloorDoesNotHideTheRealSupport()
        {
            Ground();
            Box("Trigger", Point(0f, .8f, 0f), new Vector3(4f, .2f, 4f)).isTrigger = true;

            Assert.IsTrue(Capture().Reached(Point(0f, 1.8f, 0f)));
        }

        [Test]
        public void IgnoreRaycastGroundStillCountsWhenItStopsThePlayer()
        {
            Ground().gameObject.layer = 2;
            var at = Point(0f, 1f, 0f);
            var reach = Capture();

            Assert.IsFalse(LegacyReached(at));
            Assert.IsTrue(reach.Reached(at), "The placement collision policy includes this solid player-blocking layer.");
        }

        [Test]
        public void GroundOnALayerThatDoesNotStopThePlayerIsRejected()
        {
            const int layer = 30;
            PlayerIgnores(layer, true);
            Ground().gameObject.layer = layer;
            var at = Point(0f, 1f, 0f);
            var reach = Capture();

            Assert.IsTrue(LegacyReached(at));
            Assert.IsFalse(reach.Reached(at));
        }

        [Test]
        public void ExcludedGroundDoesNotProvideSupport()
        {
            var floor = Ground();
            var areas = new ProbeAreaScope();
            areas.Excluded.Add(floor.transform);
            var at = Point(0f, 1f, 0f);
            var reach = Capture(_rules.WithAreas(areas));

            Assert.IsTrue(LegacyReached(at));
            Assert.IsFalse(reach.Reached(at));
        }

        [Test]
        public void AnExcludedColliderDoesNotHideTheAllowedFloorBelowIt()
        {
            Ground();
            var excluded = Box("Excluded table", Point(0f, .7f, 0f), new Vector3(2f, .2f, 2f));
            var areas = new ProbeAreaScope();
            areas.Excluded.Add(excluded.transform);

            Assert.IsTrue(Capture(_rules.WithAreas(areas)).Reached(Point(0f, 1.8f, 0f)));
        }

        [Test]
        public void AnExcludedBoxRejectsOnlyThePointsItContains()
        {
            Ground();
            var areas = new ProbeAreaScope();
            areas.ExcludedBoxes.Add(new Bounds(Point(0f, 1f, 0f), new Vector3(2f, 4f, 2f)));
            var reach = Capture(_rules.WithAreas(areas));

            Assert.IsFalse(reach.Reached(Point(0f, 1f, 0f)));
            Assert.IsTrue(reach.Reached(Point(3f, 1f, 0f)));
        }

        [Test]
        public void AMidpointInsideAWallIsRejectedEvenWhenTheDownwardRayFindsGround()
        {
            Ground();
            Box("Wall containing midpoint", Point(0f, 1.5f, 0f), new Vector3(1f, 3f, 1f));
            var at = Point(0f, 1f, 0f);
            var reach = Capture();

            Assert.IsTrue(LegacyReached(at), "PhysX rays do not detect a collider containing their origin.");
            Assert.IsFalse(reach.Reached(at));
        }

        [Test]
        public void ARoomKeepsTheProneClearanceUsedByInteriorPlacement()
        {
            Ground();
            Box("Low room ceiling", Point(0f, 1.1f, 0f), new Vector3(4f, .2f, 4f));
            var areas = new ProbeAreaScope();
            areas.RoomBoxes.Add(new Bounds(Point(0f, .5f, 0f), new Vector3(4f, 2f, 4f)));
            var at = Point(0f, .4f, 0f);

            Assert.IsFalse(Capture().Reached(at), "The standing outdoor pose does not fit under this ceiling.");
            Assert.IsTrue(Capture(_rules.WithAreas(areas)).Reached(at), "The interior prone pose does fit.");
        }

        [TestCase(30f, true)]
        [TestCase(60f, false)]
        public void ASlopedSupportUsesThePlacementSlopeLimitAwayFromColumnCentres(float angle, bool expected)
        {
            var ramp = Box("Ramp", Origin, new Vector3(20f, .2f, 20f));
            ramp.transform.rotation = Quaternion.Euler(0f, 0f, angle);
            var support = ramp.transform.TransformPoint(new Vector3(.2f, .1f, .1f));
            var at = support + Vector3.up;

            Assert.AreEqual(expected, Capture().Reached(at));
        }

        [Test]
        public void AColliderInAnotherPhysicsSceneCannotMakeAnEmptyColumnReachable()
        {
            Box("Own distant ground", Point(8f, -.1f, 0f), new Vector3(2f, .2f, 2f));
            var foreign = CreatePhysicsScene("Foreign gap ground");
            Box("Foreign ground", Point(0f, -.1f, 0f), new Vector3(4f, .2f, 4f), foreign);
            var at = Point(0f, 1f, 0f);
            var reach = Capture();

            Assert.IsTrue(foreign.GetPhysicsScene().Raycast(at, Vector3.down, out _, 2f, Physics.AllLayers, QueryTriggerInteraction.Ignore));
            Assert.IsFalse(_scene.GetPhysicsScene().Raycast(at, Vector3.down, out _, 2f, Physics.AllLayers, QueryTriggerInteraction.Ignore));
            Assert.IsFalse(reach.Reached(at));
        }

        [Test]
        public void AdditiveScenesSharingThePhysicsWorldStillUseTheirOwnColliders()
        {
            var target = SceneManager.CreateScene("Shared physics target " + System.Guid.NewGuid().ToString("N"));
            _scenes.Add(target);
            var foreign = SceneManager.CreateScene("Shared physics foreign " + System.Guid.NewGuid().ToString("N"));
            _scenes.Add(foreign);
            Box("Own distant ground", Point(8f, -.1f, 0f), new Vector3(2f, .2f, 2f), target);
            Box("Foreign ground", Point(0f, -.1f, 0f), new Vector3(4f, .2f, 4f), foreign);
            Physics.SyncTransforms();
            var reach = ProbeGapReachability.Capture(target, _rules, navMesh: NoNavigation);
            var at = Point(0f, 1f, 0f);

            Assert.AreEqual(target.GetPhysicsScene(), foreign.GetPhysicsScene());
            Assert.IsTrue(target.GetPhysicsScene().Raycast(at, Vector3.down, out _, 2f, Physics.AllLayers, QueryTriggerInteraction.Ignore));
            Assert.IsFalse(reach.Reached(at), "Even a hit in the same PhysicsScene must belong to the target scene.");
            Assert.IsTrue(reach.Reached(Point(8f, 1f, 0f)));
        }

        [Test]
        public void ForeignWallsAndCeilingsStillBlockAnOwnedFloorInSharedPhysics()
        {
            var target = SceneManager.CreateScene("Owned support " + System.Guid.NewGuid().ToString("N"));
            _scenes.Add(target);
            var foreign = SceneManager.CreateScene("Foreign obstacles " + System.Guid.NewGuid().ToString("N"));
            _scenes.Add(foreign);
            var floor = Box("Owned ground", Point(0f, -.1f, 0f), new Vector3(20f, .2f, 20f), target);
            Box("Foreign wall", Point(0f, 1.5f, 0f), new Vector3(1f, 3f, 1f), foreign);
            Box("Foreign low ceiling", Point(4f, 1.1f, 0f), new Vector3(3f, .2f, 3f), foreign);
            Physics.SyncTransforms();
            var reach = ProbeGapReachability.Capture(target, _rules, navMesh: NoNavigation);

            foreach (var at in new[] { Point(0f, 1f, 0f), Point(4f, .5f, 0f) })
            {
                Assert.IsTrue(target.GetPhysicsScene().Raycast(at + Vector3.up * .05f, Vector3.down, out var support,
                    2.65f, Physics.AllLayers, QueryTriggerInteraction.Ignore));
                Assert.AreSame(floor, support.collider, "The downward ray really does find the target scene's own floor.");
                Assert.IsFalse(reach.Reached(at), "An additive scene's obstacle blocks the player above that owned support.");
            }
            Assert.IsTrue(reach.Reached(Point(-4f, 1f, 0f)), "The unblocked part of the same owned floor remains usable.");
        }

        [Test]
        public void AProbeLitObjectOutsideNavigationKeepsOnlyItsAnchorNeighbourhood()
        {
            Ground();
            var user = User(Point(0f, 8f, 0f));
            user.transform.localScale = new Vector3(8f, 1f, 1f);
            var anchor = CreateObject("Probe anchor", _scene);
            anchor.transform.position = Point(1f, 8f, 0f);
            user.probeAnchor = anchor.transform;
            var reach = Capture();

            Assert.IsFalse(LegacyReached(anchor.transform.position));
            Assert.IsTrue(reach.Reached(anchor.transform.position));
            Assert.IsTrue(reach.Reached(anchor.transform.position + Vector3.right * .4f));
            Assert.IsFalse(reach.Reached(anchor.transform.position + Vector3.right * .6f));
            Assert.IsFalse(reach.Reached(Point(-3f, 8f, 0f)), "The renderer's large bounds do not authorize its whole roof or surrounding air.");
        }

        [TestCase(LightProbeUsage.Off)]
        [TestCase(LightProbeUsage.CustomProvided)]
        public void ARendererThatDoesNotUseSpatialProbesIsNotAnException(LightProbeUsage usage)
        {
            Ground();
            var at = Point(0f, 8f, 0f);
            User(at).lightProbeUsage = usage;

            Assert.IsFalse(Capture().Reached(at));
        }

        [Test]
        public void ADisabledRendererIsNotAnException()
        {
            Ground();
            var at = Point(0f, 8f, 0f);
            User(at).enabled = false;

            Assert.IsFalse(Capture().Reached(at));
        }

        [Test]
        public void ALightmappedRendererIsNotAnException()
        {
            Ground();
            var at = Point(0f, 8f, 0f);
            var user = User(at);
            user.receiveGI = ReceiveGI.Lightmaps;
            GameObjectUtility.SetStaticEditorFlags(user.gameObject, StaticEditorFlags.ContributeGI);

            Assert.IsTrue(ProbeRun.Baked(user));
            Assert.IsFalse(Capture().Reached(at));
        }

        [Test]
        public void AnExcludedChildRendererIsNotAnException()
        {
            Ground();
            var at = Point(0f, 8f, 0f);
            var parent = CreateObject("Moving parent", _scene);
            var user = User(at);
            user.transform.SetParent(parent.transform, true);
            var areas = new ProbeAreaScope();
            areas.Excluded.Add(user.transform);

            Assert.IsFalse(Capture(_rules.WithAreas(areas)).Reached(at));
        }

        [Test]
        public void AnExcludedBoxWinsOverAProbeUserAnchor()
        {
            Ground();
            var at = Point(0f, 8f, 0f);
            User(at);
            var areas = new ProbeAreaScope();
            areas.ExcludedBoxes.Add(new Bounds(at, Vector3.one * 2f));

            Assert.IsFalse(Capture(_rules.WithAreas(areas)).Reached(at));
        }

        [Test]
        public void GapsKeepsGroundAndObjectEdgesButDropsTheRoofEdgeWithRealPhysics()
        {
            Ground();
            Box("Roof", Point(5f, 3.9f, 0f), new Vector3(2f, .2f, 2f));
            var ground = Point(-5f, 1f, 0f);
            var roof = Point(5f, 5f, 0f);
            var user = Point(0f, 8f, 0f);
            User(user);
            var reach = Capture();
            var measurement = EdgesAt(ground, roof, user);

            var oldGaps = ProbeBakedPrediction.Gaps(measurement, 3f, Blocked, reached: LegacyReached);
            CollectionAssert.AreEquivalent(new[] { ground, roof }, oldGaps.Select(gap => gap.at));
            var gaps = ProbeBakedPrediction.Gaps(measurement, 3f, Blocked, reached: reach.Reached);
            CollectionAssert.AreEquivalent(new[] { ground, user }, gaps.Select(gap => gap.at));
        }

#if MESHLAB_AI_MODULE
        [Test]
        public void ProductionCaptureDropsALargeHighRoofAndRestoresNavigation()
        {
            Ground();
            Box("Large high roof", Point(0f, 7.9f, 0f), new Vector3(8f, .2f, 8f));
            Physics.SyncTransforms();
            var before = NavigationFaces();

            // No injected triangles: exercise the same temporary build and KeepGround policy as production placement.
            var reach = ProbeGapReachability.Capture(_scene, _rules);
            bool ground = reach.Reached(Point(6f, 1f, 0f));
            bool roof = reach.Reached(Point(0f, 9f, 0f));
            var after = NavigationFaces();

            CollectionAssert.AreEquivalent(before, after, "No temporary NavMesh triangles may remain after the diagnostic capture.");
            Assert.IsTrue(ground);
            Assert.IsFalse(roof, "The roof exceeds 10% of ground area, so the six-metre raised-floor limit must exclude it.");
        }

        [Test]
        public void GroundNavigationInANamedRoomDoesNotAuthorizeASizeableTabletop()
        {
            var room = CreateObject("Area_GapRoom", _scene);
            var ground = RoomBox("Room floor", Point(0f, -.1f, 0f), new Vector3(6f, .2f, 6f), room.transform);
            RoomBox("Table", Point(0f, .7f, 0f), new Vector3(3f, .2f, 3f), room.transform);
            RoomBox("Ceiling", Point(0f, 3.1f, 0f), new Vector3(6f, .2f, 6f), room.transform);
            var nav = BuildNavigation(ground);
            var at = Point(0f, 1.8f, 0f);
            var reach = Capture(navigation: nav);

            Assert.IsTrue(ProbeSceneCapture.ZoneBoxes(_scene, _rules).Any(zone => zone.bounds.Contains(at)));
            Assert.IsTrue(LegacyReached(at));
            Assert.IsFalse(reach.Reached(at), "The table is more than 10% of the room: dropping the room's NavMesh would accept that isolated island.");
            Assert.IsTrue(reach.Reached(Point(2.4f, 1f, 0f)), "The room's actual floor remains reachable.");
            Assert.IsTrue(reach.Reached(Point(0f, .3f, 0f)), "The prone pose still fits under the table.");
        }

        [Test]
        public void ARealGroundNavMeshDoesNotSeedTheTableAboveIt()
        {
            var ground = Ground();
            Box("Table", Point(0f, .7f, 0f), new Vector3(2f, .2f, 2f));
            var nav = BuildNavigation(ground);
            var at = Point(0f, 1.8f, 0f);
            var reach = Capture(navigation: nav);

            Assert.IsTrue(NavMesh.SamplePosition(Point(0f, 0f, 0f), out _, .15f, NavMesh.AllAreas), "Real builder output lies on the ground.");
            Assert.IsTrue(LegacyReached(at));
            Assert.IsFalse(reach.Reached(at), "A one-metre NavMesh matching tolerance would incorrectly seed the .8 m table.");
            Assert.IsTrue(reach.Reached(Point(4f, 1f, 0f)));
        }

        [Test]
        public void UpperStoreyNavigationDoesNotAuthorizeTheFloorThroughItsCeiling()
        {
            Ground();
            var upstairs = Box("Upper storey", Point(0f, 2.9f, 0f), new Vector3(4f, .2f, 4f));
            var nav = BuildNavigation(upstairs);
            var downstairs = Point(0f, 1.5f, 0f);
            var reach = Capture(navigation: nav);

            Assert.IsTrue(NavMesh.SamplePosition(downstairs, out var sampled, 2f, NavMesh.AllAreas));
            Assert.Greater(sampled.position.y, 2.8f, "SamplePosition ignores the ceiling between the query and the upper NavMesh.");
            Assert.IsTrue(LegacyReached(downstairs));
            Assert.IsFalse(reach.Reached(downstairs));
            Assert.IsTrue(reach.Reached(Point(0f, 4f, 0f)), "The authored upper surface remains usable.");
        }

        [Test]
        public void ReachableGroundContinuesBeyondTheBakedNavMeshEdge()
        {
            var left = Box("Baked half", Point(-5f, -.1f, 0f), new Vector3(10f, .2f, 20f));
            Box("Connected unbaked half", Point(5f, -.1f, 0f), new Vector3(10f, .2f, 20f));
            var nav = BuildNavigation(left);
            var at = Point(5f, 1f, 0f);
            var reach = Capture(navigation: nav);

            Assert.IsFalse(NavMesh.SamplePosition(Point(5f, 0f, 0f), out _, .3f, NavMesh.AllAreas));
            Assert.IsTrue(reach.Reached(at), "The existing placement flood reaches the continuous ground beyond the baked edge.");
        }

        [Test]
        public void AProbeUserOutsideARealGroundNavMeshStillMatters()
        {
            var ground = Ground();
            var at = Point(0f, 8f, 0f);
            User(at);
            var nav = BuildNavigation(ground);

            Assert.IsFalse(NavMesh.SamplePosition(at, out _, 2.6f, NavMesh.AllAreas));
            Assert.IsTrue(Capture(navigation: nav).Reached(at));
        }

        private List<ProbeTriangle> BuildNavigation(params BoxCollider[] colliders)
        {
            Physics.SyncTransforms();
            var settings = NavMesh.GetSettingsByIndex(0);
            settings.agentRadius = .2f;
            settings.agentHeight = 1.7f;
            settings.agentClimb = .4f;
            settings.agentSlope = 45f;
            settings.minRegionArea = 0f;
            settings.overrideVoxelSize = true;
            settings.voxelSize = .05f;
            var bounds = colliders[0].bounds;
            foreach (var collider in colliders)
                bounds.Encapsulate(collider.bounds);
            bounds.Expand(new Vector3(2f, 4f, 2f));
            var sources = colliders.Select(collider => new NavMeshBuildSource
            {
                shape = NavMeshBuildSourceShape.Box,
                size = collider.size,
                transform = collider.transform.localToWorldMatrix * Matrix4x4.Translate(collider.center),
                area = 0,
                component = collider,
            }).ToList();
            var data = NavMeshBuilder.BuildNavMeshData(settings, sources, bounds, Vector3.zero, Quaternion.identity);
            Assert.IsNotNull(data, "The navigation control must use a real successful Unity bake.");
            _navigation.Add(data);
            var instance = NavMesh.AddNavMeshData(data);
            _instances.Add(instance);
            Assert.IsTrue(instance.valid);
            var nav = ProbeNavMeshCapture.Capture(bounds);
            Assert.IsNotEmpty(nav);
            return nav;
        }

        private static List<(Vector3 a, Vector3 b, Vector3 c, int area)> NavigationFaces()
        {
            var mesh = NavMesh.CalculateTriangulation();
            var faces = new List<(Vector3, Vector3, Vector3, int)>();
            for (int i = 0; i + 2 < mesh.indices.Length; i += 3)
            {
                var corners = new[] { mesh.vertices[mesh.indices[i]], mesh.vertices[mesh.indices[i + 1]], mesh.vertices[mesh.indices[i + 2]] }
                    .OrderBy(point => point.x).ThenBy(point => point.y).ThenBy(point => point.z).ToArray();
                faces.Add((corners[0], corners[1], corners[2], mesh.areas[i / 3]));
            }
            return faces;
        }
#endif

        private ProbeGapReachability Capture(ProbeSceneRules rules = null, IReadOnlyList<ProbeTriangle> navigation = null)
        {
            Physics.SyncTransforms();
            return ProbeGapReachability.Capture(_scene, rules ?? _rules, navMesh: navigation ?? NoNavigation);
        }

        private bool LegacyReached(Vector3 at) => _scene.GetPhysicsScene().Raycast(at + Vector3.up * .05f, Vector3.down,
            out var hit, 2.6f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore) && hit.normal.y > .7f;

        private bool Blocked(Vector3 from, Vector3 to) => _scene.GetPhysicsScene().Raycast(from, (to - from).normalized,
            out _, (to - from).magnitude, Physics.AllLayers, QueryTriggerInteraction.Ignore);

        private static Vector3 Point(float x, float y, float z) => Origin + new Vector3(x, y, z);

        private BoxCollider Ground() => Box("Ground", Point(0f, -.1f, 0f), new Vector3(20f, .2f, 20f));

        private BoxCollider Box(string name, Vector3 center, Vector3 size, Scene? target = null)
        {
            var item = CreateObject(name, target ?? _scene);
            item.transform.position = center;
            var collider = item.AddComponent<BoxCollider>();
            collider.size = size;
            return collider;
        }

        private MeshRenderer User(Vector3 at)
        {
            var item = GameObject.CreatePrimitive(PrimitiveType.Cube);
            _objects.Add(item);
            SceneManager.MoveGameObjectToScene(item, _scene);
            item.name = "Probe-lit moving object";
            item.transform.position = at;
            Object.DestroyImmediate(item.GetComponent<Collider>());
            var renderer = item.GetComponent<MeshRenderer>();
            renderer.lightProbeUsage = LightProbeUsage.BlendProbes;
            renderer.receiveGI = ReceiveGI.LightProbes;
            return renderer;
        }

#if MESHLAB_AI_MODULE
        private BoxCollider RoomBox(string name, Vector3 center, Vector3 size, Transform parent)
        {
            var item = GameObject.CreatePrimitive(PrimitiveType.Cube);
            _objects.Add(item);
            SceneManager.MoveGameObjectToScene(item, _scene);
            item.name = name;
            item.transform.position = center;
            item.transform.localScale = size;
            item.transform.SetParent(parent, true);
            item.GetComponent<MeshRenderer>().lightProbeUsage = LightProbeUsage.Off;
            return item.GetComponent<BoxCollider>();
        }
#endif

        private GameObject CreateObject(string name, Scene scene)
        {
            var item = new GameObject(name);
            _objects.Add(item);
            SceneManager.MoveGameObjectToScene(item, scene);
            return item;
        }

        private Scene CreatePhysicsScene(string name)
        {
            var scene = SceneManager.CreateScene(name + " " + System.Guid.NewGuid().ToString("N"), new CreateSceneParameters(LocalPhysicsMode.Physics3D));
            _scenes.Add(scene);
            return scene;
        }

        private void PlayerIgnores(int layer, bool ignore)
        {
            if (!_layerCollisions.ContainsKey(layer))
                _layerCollisions.Add(layer, Physics.GetIgnoreLayerCollision(_rules.playerLayer, layer));
            Physics.IgnoreLayerCollision(_rules.playerLayer, layer, ignore);
        }

        private static ProbeBakedPrediction.Measurement EdgesAt(params Vector3[] midpoints)
        {
            var result = new ProbeBakedPrediction.Measurement
            {
                neighbours = new List<int>[midpoints.Length * 2],
                radiance = new float[midpoints.Length * 2][],
            };
            foreach (var midpoint in midpoints)
            {
                int first = result.probes.Count;
                for (int end = 0; end < 2; end++)
                {
                    int index = first + end;
                    float light = end == 0 ? .05f : 1f;
                    result.probes.Add(new ProbeBakedPrediction.Probe
                    {
                        index = index, position = midpoint + Vector3.right * (end == 0 ? -2f : 2f), light = light,
                        verdict = end == 0 ? ProbeBakedPrediction.Verdict.Undersampled : ProbeBakedPrediction.Verdict.Kept,
                    });
                    result.neighbours[index] = new List<int> { first + 1 - end };
                    result.radiance[index] = Enumerable.Repeat(light, ProbeBakedPrediction.DirectionCount).ToArray();
                }
            }
            return result;
        }
    }
}
