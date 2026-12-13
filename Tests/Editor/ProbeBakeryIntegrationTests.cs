using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.UnityMeshLab.Tests
{
    // These tests load the vendor's global component types, never the serialized contract doubles.
    // They are optional in an ordinary package run; run-probe-bakery-tests.ps1 requires every case to pass.
    public sealed class ProbeBakeryIntegrationTests
    {
        private readonly Dictionary<string, Type> types = new Dictionary<string, Type>();
        private readonly HashSet<string> reported = new HashSet<string>();
        private Scene previousScene;
        private Scene scene;

        private static Bounds Region => new Bounds(Vector3.zero, Vector3.one * 100f);

        [OneTimeSetUp]
        public void RequireActualBakery()
        {
            foreach (string name in new[] { "BakeryPointLight", "BakeryLightMesh", "BakeryDirectLight", "BakerySkyLight" })
            {
                var matches = TypeCache.GetTypesDerivedFrom<MonoBehaviour>()
                    .Where(type => type.FullName == name && type.Assembly != typeof(ProbeBakeryIntegrationTests).Assembly
                        && type.Assembly != typeof(BakeryPointLight).Assembly).ToArray();
                if (matches.Length == 0)
                    Assert.Ignore("Actual Bakery component " + name + " is not installed. The strict Bakery runner rejects this skip.");
                Assert.AreEqual(1, matches.Length, "Multiple actual Bakery component definitions: " + name);
                types.Add(name, matches[0]);
            }
            TestContext.WriteLine("BAKERY_UNITY_VERSION|" + Application.unityVersion);
        }

        [SetUp]
        public void SetUp()
        {
            previousScene = SceneManager.GetActiveScene();
            scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
            Assert.IsTrue(SceneManager.SetActiveScene(scene));
        }

        [TearDown]
        public void TearDown()
        {
            // All objects belong to this unsaved scene; no user scene is closed, saved or edited.
            if (previousScene.IsValid() && previousScene.isLoaded)
                SceneManager.SetActiveScene(previousScene);
            if (scene.IsValid() && scene.isLoaded)
                EditorSceneManager.CloseScene(scene, true);
        }

        [Test]
        public void ActualSerializedContractReadsConeMirroredMeshAndSun()
        {
            var pointObject = Child("Actual point");
            UnityLamp(pointObject);
            var point = Bakery(pointObject, "BakeryPointLight");
            SetFloat(point, "cutoff", 17f);
            SetEnum(point, "projMode", "Cone");
            pointObject.transform.rotation = Quaternion.LookRotation(Vector3.right);

            var panel = Primitive("Actual panel", PrimitiveType.Quad);
            panel.transform.position = new Vector3(3f, 4f, 5f);
            panel.transform.rotation = Quaternion.Euler(25f, 65f, 0f);
            panel.transform.localScale = new Vector3(-4f, 2f, 1f);
            var mesh = Bakery(panel, "BakeryLightMesh");
            SetFloat(mesh, "cutoff", 23f);
            var sun = Bakery(Child("Actual sun"), "BakeryDirectLight");
            sun.transform.rotation = Quaternion.Euler(45f, 35f, 0f);
            SetFloat(sun, "shadowSpread", .2f);
            Bakery(Child("Actual sky"), "BakerySkyLight");

            var lamps = ProbeSceneCapture.Lamps(scene, Region, new ProbeSceneRules(), unity: true, bakery: true);
            Assert.AreEqual(2, lamps.Count, "A directional source and sky are not local emitters; the point's Unity companion is deduplicated.");
            var cone = lamps.Single(lamp => lamp.Name == "Bakery: " + ProbeSceneCapture.PathOf(pointObject.transform));
            Assert.AreEqual(17f, cone.Range);
            Assert.Less(Vector3.Angle(Vector3.right, cone.Axis), .01f);
            var area = lamps.Single(lamp => lamp.Name == "Bakery: " + ProbeSceneCapture.PathOf(panel.transform));
            Assert.AreEqual(23f, area.Range);
            Assert.Less(Vector3.Distance(panel.transform.position, area.Position), .001f);
            var geometry = panel.GetComponent<MeshFilter>().sharedMesh;
            var vertices = geometry.vertices;
            var indices = geometry.triangles;
            var normal = Vector3.Cross(vertices[indices[1]] - vertices[indices[0]], vertices[indices[2]] - vertices[indices[0]]);
            Assert.Less(Vector3.Angle(panel.transform.TransformDirection(normal), area.Axis), .01f);
            CollectionAssert.AreEquivalent(new[] { panel.GetComponent<MeshRenderer>().GetInstanceID() }, area.FixtureRendererIds);

            var settings = new ProbeOutdoorSettings { BakeryLightSources = true };
            StringAssert.Contains(sun.name, ProbeRun.Sun(scene, settings, new ProbeSceneRules()));
            Assert.Less(Vector3.Angle(-sun.transform.forward, settings.SunDirection), .01f);
            Assert.AreEqual(2f * Mathf.Atan(.2f) * Mathf.Rad2Deg, settings.SunAngle, .001f);
        }

        [TestCase(false, false, 0)]
        [TestCase(true, false, 3)]
        [TestCase(false, true, 2)]
        [TestCase(true, true, 3)]
        public void SwitchesDeduplicateOnlyTheSameTransform(bool unity, bool bakery, int expected)
        {
            var parent = Child("Parent emitter");
            UnityLamp(parent);
            SetFloat(Bakery(parent, "BakeryPointLight"), "cutoff", 17f);
            var nested = Child("Nested emitter", Child("Socket", parent.transform).transform);
            UnityLamp(nested);
            SetFloat(Bakery(nested, "BakeryPointLight"), "cutoff", 19f);
            var unityOnly = Child("Unity only");
            UnityLamp(unityOnly);

            var lamps = ProbeSceneCapture.Lamps(scene, Region, new ProbeSceneRules(), unity, bakery);
            Assert.AreEqual(expected, lamps.Count);
            if (unity || bakery)
            {
                string prefix = bakery ? "Bakery: " : "";
                Assert.AreEqual(bakery ? 17f : 5f, lamps.Single(lamp => lamp.Name == prefix + ProbeSceneCapture.PathOf(parent.transform)).Range);
                Assert.AreEqual(bakery ? 19f : 5f, lamps.Single(lamp => lamp.Name == prefix + ProbeSceneCapture.PathOf(nested.transform)).Range,
                    "An ancestor Bakery source must not deduplicate a different nested owner.");
            }
            Assert.AreEqual(unity ? 1 : 0, lamps.Count(lamp => lamp.Name == ProbeSceneCapture.PathOf(unityOnly.transform)));
        }

        [TestCase("disabled")]
        [TestCase("zero-intensity")]
        [TestCase("zero-cutoff")]
        [TestCase("no-mesh")]
        public void IneligibleBakeryDoesNotSuppressAValidUnityCompanion(string reason)
        {
            var holder = Child("Companion fallback");
            UnityLamp(holder);
            var component = Bakery(holder, reason == "no-mesh" ? "BakeryLightMesh" : "BakeryPointLight");
            if (reason == "disabled")
                component.enabled = false;
            else if (reason == "zero-intensity")
                SetFloat(component, "intensity", 0f);
            else if (reason == "zero-cutoff")
                SetFloat(component, "cutoff", 0f);

            Assert.IsEmpty(ProbeSceneCapture.Lamps(scene, Region, new ProbeSceneRules(), unity: false, bakery: true));
            var lamps = ProbeSceneCapture.Lamps(scene, Region, new ProbeSceneRules(), unity: true, bakery: true);
            Assert.AreEqual(1, lamps.Count);
            Assert.AreEqual(ProbeSceneCapture.PathOf(holder.transform), lamps[0].Name);
            Assert.AreEqual(5f, lamps[0].Range);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void NestedRenderedBulbKeepsItsShadeAndRespectsObjectBoundaries(bool filedObject)
        {
            var room = Child("Area_BakeryFixture");
            var props = Child("StaticProps", room.transform);
            var fixture = Child("Fixture", filedObject ? props.transform : room.transform);
            if (!filedObject)
                fixture.AddComponent<LODGroup>();
            var shade = Primitive("Shade", PrimitiveType.Cube, fixture.transform);
            var bulb = Primitive("Bulb", PrimitiveType.Cube, Child("Socket", Child("Helper", fixture.transform).transform).transform);
            Bakery(bulb, "BakeryPointLight");
            UnityLamp(bulb);
            Primitive("Neighbour object", PrimitiveType.Cube, props.transform);
            Primitive("Architecture", PrimitiveType.Cube, Child("StaticModules", fixture.transform).transform);
            var excludedParent = Child("Excluded branch", fixture.transform);
            Primitive("Excluded shade", PrimitiveType.Cube, excludedParent.transform);
            var disabled = Primitive("Disabled shade", PrimitiveType.Cube, fixture.transform);
            disabled.GetComponent<MeshRenderer>().enabled = false;
            Primitive("Inactive shade", PrimitiveType.Cube, fixture.transform).SetActive(false);
            var scope = new ProbeAreaScope();
            scope.Excluded.Add(excludedParent.transform);
            var rules = new ProbeSceneRules().WithAreas(scope);

            var lamps = ProbeSceneCapture.Lamps(scene, Region, rules, unity: true, bakery: true);
            Assert.AreEqual(1, lamps.Count);
            CollectionAssert.AreEquivalent(new[] { shade.GetComponent<MeshRenderer>().GetInstanceID(), bulb.GetComponent<MeshRenderer>().GetInstanceID() },
                lamps[0].FixtureRendererIds, "Only the explicit fixture's active, enabled, allowed renderers may be passed by the lamp ray.");
            CollectionAssert.AllItemsAreUnique(lamps[0].FixtureRendererIds);
        }

        [TestCase("self")]
        [TestCase("ancestor")]
        [TestCase("reference")]
        [TestCase("box")]
        [TestCase("volume")]
        [TestCase("inactive")]
        [TestCase("region")]
        public void ActualSourcesRespectExclusionsBeforeDeduplication(string exclusion)
        {
            var kept = Child("Kept emitter");
            UnityLamp(kept);
            Bakery(kept, "BakeryPointLight");
            var branch = Child("Excluded parent");
            branch.transform.position = Vector3.right * 20f;
            var omitted = Child("Omitted emitter", Child("Nested helper", branch.transform).transform);
            UnityLamp(omitted);
            Bakery(omitted, "BakeryPointLight");
            var rules = new ProbeSceneRules();
            var scope = new ProbeAreaScope();
            var region = Region;
            switch (exclusion)
            {
                case "self": scope.Excluded.Add(omitted.transform); break;
                case "ancestor": scope.Excluded.Add(branch.transform); break;
                case "reference": rules.referenceRoot = branch.name; break;
                case "box": scope.ExcludedBoxes.Add(new Bounds(omitted.transform.position, Vector3.one)); break;
                case "volume": scope.VolumeBoxes.Add(new Bounds(Vector3.zero, Vector3.one * 10f)); break;
                case "inactive": branch.SetActive(false); break;
                case "region": region = new Bounds(Vector3.zero, Vector3.one * 10f); break;
            }
            rules = rules.WithAreas(scope);
            foreach (var enabled in new[] { (unity: true, bakery: false), (unity: false, bakery: true), (unity: true, bakery: true) })
            {
                var lamps = ProbeSceneCapture.Lamps(scene, region, rules, enabled.unity, enabled.bakery);
                Assert.AreEqual(1, lamps.Count, exclusion + ": source filters must precede deduplication.");
                Assert.AreEqual((enabled.bakery ? "Bakery: " : "") + ProbeSceneCapture.PathOf(kept.transform), lamps[0].Name);
            }
        }

        [Test]
        public void ActualSunSkipsReferenceAndExcludedAncestorsOutsideLocalVolume()
        {
            var valid = Bakery(Child("Allowed sun"), "BakeryDirectLight");
            valid.transform.position = Vector3.one * 1000f;
            valid.transform.rotation = Quaternion.Euler(30f, 50f, 0f);
            var reference = Child("Reference sun root");
            SetFloat(Bakery(Child("Reference sun", reference.transform), "BakeryDirectLight"), "intensity", 100f);
            var excluded = Child("Excluded sun root");
            SetFloat(Bakery(Child("Excluded sun", excluded.transform), "BakeryDirectLight"), "intensity", 50f);
            var scope = new ProbeAreaScope();
            scope.Excluded.Add(excluded.transform);
            scope.VolumeBoxes.Add(new Bounds(Vector3.zero, Vector3.one * 10f));
            var rules = new ProbeSceneRules { referenceRoot = reference.name }.WithAreas(scope);
            var settings = new ProbeOutdoorSettings { BakeryLightSources = true };

            StringAssert.Contains(valid.name, ProbeRun.Sun(scene, settings, rules));
            Assert.Less(Vector3.Angle(-valid.transform.forward, settings.SunDirection), .01f);
        }

        private GameObject Child(string name, Transform parent = null)
        {
            var holder = new GameObject(name);
            SceneManager.MoveGameObjectToScene(holder, scene);
            holder.transform.SetParent(parent, false);
            return holder;
        }

        private GameObject Primitive(string name, PrimitiveType kind, Transform parent = null)
        {
            var holder = GameObject.CreatePrimitive(kind);
            holder.name = name;
            SceneManager.MoveGameObjectToScene(holder, scene);
            holder.transform.SetParent(parent, false);
            return holder;
        }

        private static void UnityLamp(GameObject holder)
        {
            var light = holder.AddComponent<Light>();
            light.type = LightType.Point;
            light.lightmapBakeType = LightmapBakeType.Baked;
            light.intensity = 1f;
            light.range = 5f;
        }

        private MonoBehaviour Bakery(GameObject holder, string name)
        {
            var component = (MonoBehaviour)holder.AddComponent(types[name]);
            SetFloat(component, "intensity", 1f);
            if (name == "BakeryPointLight" || name == "BakeryLightMesh")
                SetFloat(component, "cutoff", 10f);
            if (reported.Add(name))
            {
                var script = MonoScript.FromMonoBehaviour(component);
                Assert.IsNotNull(script, "Actual Bakery's MonoScript must be identifiable.");
                string scriptPath = AssetDatabase.GetAssetPath(script);
                string diskPath = Path.GetFullPath(Path.Combine(Application.dataPath, "..", scriptPath));
                Assert.IsTrue(File.Exists(diskPath), "Actual Bakery source/DLL must be available for the test evidence: " + scriptPath);
                using var hash = SHA256.Create();
                using var input = File.OpenRead(diskPath);
                string digest = BitConverter.ToString(hash.ComputeHash(input)).Replace("-", "").ToLowerInvariant();
                TestContext.WriteLine("BAKERY_COMPONENT|name=" + name + "|assembly=" + component.GetType().Assembly.FullName
                    + "|script=" + scriptPath + "|sha256=" + digest);
            }
            return component;
        }

        private static SerializedProperty Field(SerializedObject data, string name, SerializedPropertyType kind)
        {
            var field = data.FindProperty(name);
            Assert.IsNotNull(field, data.targetObject.GetType().FullName + " no longer exposes serialized field " + name);
            Assert.AreEqual(kind, field.propertyType, "Actual Bakery contract changed: " + name);
            return field;
        }

        private static void SetFloat(Component component, string name, float value)
        {
            using var data = new SerializedObject(component);
            data.Update();
            Field(data, name, SerializedPropertyType.Float).floatValue = value;
            data.ApplyModifiedPropertiesWithoutUndo();
        }

        private static void SetEnum(Component component, string name, string value)
        {
            using var data = new SerializedObject(component);
            data.Update();
            var field = Field(data, name, SerializedPropertyType.Enum);
            int index = Array.IndexOf(field.enumNames, value);
            Assert.GreaterOrEqual(index, 0, "Actual Bakery enum " + name + " no longer contains " + value);
            field.enumValueIndex = index;
            data.ApplyModifiedPropertiesWithoutUndo();
        }
    }
}
