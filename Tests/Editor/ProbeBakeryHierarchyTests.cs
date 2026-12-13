using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.UnityMeshLab.Tests
{
    public sealed class ProbeBakeryHierarchyTests
    {
        private Scene _scene, _previousScene;
        private static Bounds Region => new Bounds(Vector3.zero, Vector3.one * 100f);

        [SetUp]
        public void SetUp()
        {
            _previousScene = SceneManager.GetActiveScene();
            _scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
            Assert.IsTrue(SceneManager.SetActiveScene(_scene));
        }

        [TearDown]
        public void TearDown()
        {
            if (_previousScene.IsValid() && _previousScene.isLoaded)
                SceneManager.SetActiveScene(_previousScene);
            if (_scene.IsValid() && _scene.isLoaded)
                EditorSceneManager.CloseScene(_scene, true);
        }

        [TestCase("filed", false)]
        [TestCase("filed", true)]
        [TestCase("lod", false)]
        [TestCase("lod", true)]
        [TestCase("mesh", false)]
        [TestCase("mesh", true)]
        public void NestedBakeryAndUnityLampsOwnTheirNearestFixtureIncludingTheSiblingShade(string boundary, bool renderedBulb)
        {
            var room = Child(null, "Area_Test");
            var props = Child(room.transform, "StaticProps");
            var fixture = Child(boundary == "filed" ? props.transform : room.transform, "Fixture");
            var expected = new List<int>();
            if (boundary == "lod")
                fixture.AddComponent<LODGroup>();
            if (boundary == "mesh")
                expected.Add(fixture.AddComponent<MeshRenderer>().GetInstanceID());
            expected.Add(Renderer(fixture.transform, "Shade").GetInstanceID());
            var socket = Child(Child(fixture.transform, "Socket").transform, "Helper");
            var bulb = Pair(socket.transform, "Bulb");
            if (renderedBulb)
                expected.Add(bulb.AddComponent<MeshRenderer>().GetInstanceID());
            Renderer(Child(props.transform, "Other fixture").transform, "Other shade");

            var unity = Capture(unity: true, bakery: false).Single();
            var bakery = Capture(unity: false, bakery: true).Single();
            CollectionAssert.AreEquivalent(expected, unity.FixtureRendererIds);
            CollectionAssert.AreEquivalent(expected, bakery.FixtureRendererIds,
                "Bakery must use the same explicit ownership and ancestor walk as the corrected Unity path.");
            CollectionAssert.AreEquivalent(expected, Capture(unity: true, bakery: true).Single().FixtureRendererIds);
        }

        [TestCase("Area_Test")]
        [TestCase("StaticProps")]
        [TestCase("DynamicProps")]
        [TestCase("StaticModules")]
        [TestCase("OutdoorArea")]
        public void ASharedContainerStopsTheFixtureWalkEvenWhenItHasAModelComponent(string boundaryName)
        {
            var outerModel = Child(null, "Outer model", typeof(LODGroup));
            var boundary = Child(outerModel.transform, boundaryName, typeof(LODGroup));
            Renderer(boundary.transform, "Unrelated mesh");
            Pair(boundary.transform, "Bare lamp");

            var lamp = Capture(unity: true, bakery: true).Single();
            Assert.IsEmpty(lamp.FixtureRendererIds, "A room or shared folder is not one lamp fixture.");

            // A source directly on the shared folder must not take its whole subtree either.
            boundary.AddComponent<BakeryPointLight>();
            Assert.IsTrue(Capture(unity: false, bakery: true).All(candidate => candidate.FixtureRendererIds.Length == 0));
        }

        [Test]
        public void FixtureRendererFilteringKeepsOnlyActiveVisibleOwnedNonArchitectureMeshes()
        {
            var fixture = Child(null, "Fixture", typeof(LODGroup));
            var shade = Renderer(fixture.transform, "Shade");
            Pair(Child(fixture.transform, "Socket").transform, "Bulb");
            Renderer(fixture.transform, "Disabled").enabled = false;
            Renderer(fixture.transform, "Inactive").gameObject.SetActive(false);
            var excluded = Child(fixture.transform, "Excluded branch");
            Renderer(Child(excluded.transform, "Helper").transform, "Excluded mesh");
            Renderer(Child(fixture.transform, "StaticModules").transform, "Wall");
            var shell = Child(fixture.transform, "Layer");
            Renderer(shell.transform, "Inferred wall");
            var sameNamedProp = Renderer(Child(fixture.transform, "Layer").transform, "Prop shade");
            var scope = new ProbeAreaScope();
            scope.Excluded.Add(excluded.transform);
            scope.ShellObjects.Add(shell.transform);
            var rules = new ProbeSceneRules().WithAreas(scope);
            var expected = new[] { shade.GetInstanceID(), sameNamedProp.GetInstanceID() };

            CollectionAssert.AreEquivalent(expected, Capture(true, false, rules).Single().FixtureRendererIds);
            CollectionAssert.AreEquivalent(expected, Capture(false, true, rules).Single().FixtureRendererIds,
                "Shell identity must not exclude another layer merely because its name matches.");
        }

        [TestCase("excluded")]
        [TestCase("reference")]
        [TestCase("inactive")]
        [TestCase("box")]
        [TestCase("volume")]
        public void SourceExclusionsReachNestedLampsForBothBakers(string exclusion)
        {
            var rejectedRoot = Child(null, "Rejected root");
            Pair(Child(Child(rejectedRoot.transform, "Socket").transform, "Helper").transform, "Rejected bulb");
            var control = Pair(null, "Control");
            control.transform.position = Vector3.right * 10f;
            var scope = new ProbeAreaScope();
            var rules = new ProbeSceneRules();
            switch (exclusion)
            {
                case "excluded": scope.Excluded.Add(rejectedRoot.transform); break;
                case "reference": rules.referenceRoot = rejectedRoot.name; break;
                case "inactive": rejectedRoot.SetActive(false); break;
                case "box": scope.ExcludedBoxes.Add(new Bounds(Vector3.zero, Vector3.one * 2f)); break;
                case "volume": scope.VolumeBoxes.Add(new Bounds(control.transform.position, Vector3.one * 2f)); break;
            }
            rules = rules.WithAreas(scope);

            Assert.IsEmpty(Capture(false, false, rules));
            foreach (var switches in new[] { (true, false), (false, true), (true, true) })
            {
                var lamps = Capture(switches.Item1, switches.Item2, rules);
                Assert.AreEqual(1, lamps.Count, exclusion);
                Assert.AreEqual(control.transform.position, lamps[0].Position, exclusion);
            }
        }

        [TestCase(false, false, new float[0])]
        [TestCase(true, false, new[] { 5f, 5f, 5f })]
        [TestCase(false, true, new[] { 11f, 13f, 17f })]
        [TestCase(true, true, new[] { 5f, 11f, 13f, 17f })]
        public void FourSwitchCombinationsDeduplicateOnlyTheSameOwnerNotNestedOrCoincidentEmitters(bool unity, bool bakery, float[] ranges)
        {
            var fixture = Child(null, "Fixture", typeof(LODGroup));
            var first = Pair(fixture.transform, "Emitter");
            first.GetComponent<BakeryPointLight>().cutoff = 11f;
            var second = Pair(fixture.transform, "Emitter");
            second.GetComponent<BakeryPointLight>().cutoff = 13f;
            UnityLamp(Child(first.transform, "Nested Unity"));
            Child(first.transform, "Nested Bakery").AddComponent<BakeryPointLight>().cutoff = 17f;

            var lamps = Capture(unity, bakery);
            CollectionAssert.AreEquivalent(ranges, lamps.Select(lamp => lamp.Range));
            Assert.AreEqual(bakery ? 3 : 0, lamps.Count(lamp => lamp.Name.StartsWith("Bakery: ")));
            Assert.AreEqual(first.transform.position, second.transform.position,
                "The two owners deliberately share their name, fixture and position; neither may be merged by proximity or path.");
        }

        [TestCase("disabled")]
        [TestCase("dark")]
        [TestCase("nan intensity")]
        [TestCase("infinite intensity")]
        [TestCase("zero cutoff")]
        [TestCase("nan cutoff")]
        [TestCase("infinite cutoff")]
        [TestCase("missing mesh")]
        public void ARejectedBakeryComponentDoesNotSuppressItsValidUnityCompanion(string invalid)
        {
            var holder = Child(null, "Fallback");
            UnityLamp(holder);
            if (invalid == "missing mesh")
                holder.AddComponent<BakeryLightMesh>();
            else
            {
                var component = holder.AddComponent<BakeryPointLight>();
                switch (invalid)
                {
                    case "disabled": component.enabled = false; break;
                    case "dark": component.intensity = 0f; break;
                    case "nan intensity": component.intensity = float.NaN; break;
                    case "infinite intensity": component.intensity = float.PositiveInfinity; break;
                    case "zero cutoff": component.cutoff = 0f; break;
                    case "nan cutoff": component.cutoff = float.NaN; break;
                    case "infinite cutoff": component.cutoff = float.PositiveInfinity; break;
                }
            }

            Assert.IsEmpty(Capture(false, true), invalid);
            var lamp = Capture(true, true).Single();
            Assert.AreEqual(ProbeSceneCapture.PathOf(holder.transform), lamp.Name, invalid);
            Assert.AreEqual(5f, lamp.Range, invalid);
            Assert.AreEqual(1, Capture(true, false).Count, invalid);
            Assert.IsEmpty(Capture(false, false), invalid);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void CapturedNestedBakeryPassesItsShadeButAForeignObjectStillStopsTheCandidateRay(bool foreignBlocker)
        {
            var props = Child(Child(null, "Area_A").transform, "StaticProps");
            var fixture = Child(props.transform, "Fixture");
            var shade = Renderer(fixture.transform, "Shade");
            var bulb = Pair(Child(Child(fixture.transform, "Socket").transform, "Helper").transform, "Bulb");
            bulb.transform.position = new Vector3(4f, 2.7f, 4f);
            var bulbRenderer = bulb.AddComponent<MeshRenderer>();
            var other = Renderer(Child(props.transform, "Other object").transform, "Obstacle");
            var lamps = Capture(true, true);
            Assert.AreEqual(1, lamps.Count);

            var geometry = Hall();
            AddBox(geometry, shade, new Vector3(3.9f, 2.6f, 3.9f), new Vector3(4.1f, 2.8f, 4.1f));
            AddBox(geometry, bulbRenderer, new Vector3(3.98f, 2.68f, 3.98f), new Vector3(4.02f, 2.72f, 4.02f));
            if (foreignBlocker)
                AddBox(geometry, other, new Vector3(3.9f, 2.4f, 3.9f), new Vector3(4.1f, 2.5f, 4.1f));
            var space = ProbeSpaceAnalysis.Run(geometry.Triangles, geometry.Sources, geometry.Triangles, new[] { "Area_A" },
                geometry.WorldBounds(.3f), ProbeSpaceSettings.Prone(), CancellationToken.None);
            var candidates = ProbeCandidateGenerator.Run(space, geometry.Triangles, geometry.Sources, new ProbeCandidateSettings(),
                CancellationToken.None, out _, lamps);
            var lamp = candidates.Single(candidate => candidate.purpose == ProbeCandidatePurpose.Lamp);

            Assert.AreEqual(foreignBlocker ? ProbeCandidateStatus.Rejected : ProbeCandidateStatus.Accepted, lamp.status, lamp.check);
            if (foreignBlocker)
            {
                StringAssert.StartsWith($"The lamp is {.20f:0.00} m from what it lights", lamp.check);
                Assert.Greater(lamp.position.y, 2.5f, "A rejected pool must remain in front of the foreign surface.");
            }
            else
                Assert.Less(Vector3.Distance(new Vector3(4f, 1.2f, 4f), lamp.position), .05f, lamp.check);
        }

        private List<ProbeLamp> Capture(bool unity, bool bakery, ProbeSceneRules rules = null) =>
            ProbeSceneCapture.Lamps(_scene, Region, rules ?? new ProbeSceneRules(), unity, bakery);

        private static GameObject Child(Transform parent, string name, params System.Type[] components)
        {
            var child = new GameObject(name, components);
            if (parent != null)
                child.transform.SetParent(parent, false);
            return child;
        }

        private static GameObject Pair(Transform parent, string name)
        {
            var holder = Child(parent, name, typeof(BakeryPointLight));
            UnityLamp(holder);
            return holder;
        }

        private static void UnityLamp(GameObject holder)
        {
            var light = holder.AddComponent<Light>();
            light.type = LightType.Point;
            light.lightmapBakeType = LightmapBakeType.Baked;
            light.range = 5f;
        }

        private static MeshRenderer Renderer(Transform parent, string name) => Child(parent, name, typeof(MeshRenderer)).GetComponent<MeshRenderer>();

        private static void AddBox(ProbeTestGeometry geometry, MeshRenderer renderer, Vector3 min, Vector3 max)
        {
            int source = geometry.Source("Area_A", false, renderer.name, .2f, .2f);
            geometry.Sources[source].rendererId = renderer.GetInstanceID();
            geometry.Box(min, max, source);
        }

        private static ProbeTestGeometry Hall()
        {
            var geometry = new ProbeTestGeometry(Matrix4x4.identity);
            int shell = geometry.Source("Area_A", true, "Shell", 8.4f, 3.4f);
            geometry.Box(new Vector3(-.2f, -.2f, -.2f), new Vector3(8.2f, 0f, 8.2f), shell);
            geometry.Box(new Vector3(-.2f, 3f, -.2f), new Vector3(8.2f, 3.2f, 8.2f), shell);
            geometry.Box(new Vector3(-.2f, 0f, -.2f), new Vector3(0f, 3f, 8.2f), shell);
            geometry.Box(new Vector3(8f, 0f, -.2f), new Vector3(8.2f, 3f, 8.2f), shell);
            geometry.Box(new Vector3(0f, 0f, -.2f), new Vector3(8f, 3f, 0f), shell);
            geometry.Box(new Vector3(0f, 0f, 8f), new Vector3(8f, 3f, 8.2f), shell);
            return geometry;
        }
    }
}
