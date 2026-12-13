using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.UnityMeshLab.Tests
{
    public sealed class ProbeBakeryLightsTests
    {
        private Scene scene;
        private Scene previousScene;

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
            if (previousScene.IsValid() && previousScene.isLoaded)
                SceneManager.SetActiveScene(previousScene);
            if (scene.IsValid() && scene.isLoaded)
                EditorSceneManager.CloseScene(scene, true);
        }

        private static Bounds Region => new Bounds(Vector3.zero, Vector3.one * 100f);

        private static Light UnityLamp(GameObject holder)
        {
            var light = holder.AddComponent<Light>();
            light.type = LightType.Point;
            light.lightmapBakeType = LightmapBakeType.Baked;
            light.range = 5f;
            return light;
        }

        [Test]
        public void BothSourceSwitchesAreIndependentAndCompanionLightIsNotCountedTwice()
        {
            var unityOnly = new GameObject("Unity only");
            UnityLamp(unityOnly);
            var pair = new GameObject("Bakery with companion");
            UnityLamp(pair);
            var bakery = pair.AddComponent<BakeryPointLight>();
            bakery.cutoff = 17f;
            bakery.projMode = BakeryPointLight.Projection.Cone;
            pair.transform.rotation = Quaternion.LookRotation(Vector3.right);
            var omni = new GameObject("Bakery omni").AddComponent<BakeryPointLight>();
            omni.cutoff = 12f;
            var disabled = new GameObject("Disabled").AddComponent<BakeryPointLight>();
            disabled.enabled = false;
            var dark = new GameObject("Dark").AddComponent<BakeryPointLight>();
            dark.intensity = 0f;
            new GameObject("Sky").AddComponent<BakerySkyLight>();
            var rules = new ProbeSceneRules();

            Assert.AreEqual(2, ProbeSceneCapture.Lamps(scene, Region, rules).Count);
            Assert.AreEqual(0, ProbeSceneCapture.Lamps(scene, Region, rules, unity: false).Count);
            var bakeryOnly = ProbeSceneCapture.Lamps(scene, Region, rules, unity: false, bakery: true);
            Assert.AreEqual(2, bakeryOnly.Count);
            var cone = bakeryOnly.Single(lamp => lamp.Name.Contains(pair.name));
            Assert.AreEqual(17f, cone.Range);
            Assert.Less(Vector3.Angle(Vector3.right, cone.Axis), .01f);
            Assert.AreEqual(Vector3.down, bakeryOnly.Single(lamp => lamp.Name.Contains(omni.name)).Axis);
            var both = ProbeSceneCapture.Lamps(scene, Region, rules, unity: true, bakery: true);
            Assert.AreEqual(3, both.Count);
            Assert.AreEqual(1, both.Count(lamp => lamp.Name.Contains(pair.name)));

            var scope = new ProbeAreaScope();
            scope.Excluded.Add(pair.transform);
            Assert.AreEqual(1, ProbeSceneCapture.Lamps(scene, Region, rules.WithAreas(scope), unity: false, bakery: true).Count);
        }

        [TestCase(4f)]
        [TestCase(-4f)]
        public void MeshEmitterUsesItsActualWorldGeometryAndCutoff(float scaleX)
        {
            var mesh = GameObject.CreatePrimitive(PrimitiveType.Quad);
            mesh.name = "Emitting panel";
            mesh.transform.position = new Vector3(3f, 4f, 5f);
            mesh.transform.rotation = Quaternion.Euler(25f, 65f, 0f);
            mesh.transform.localScale = new Vector3(scaleX, 2f, 1f);
            var emitter = mesh.AddComponent<BakeryLightMesh>();
            emitter.cutoff = 23f;
            var geometry = mesh.GetComponent<MeshFilter>().sharedMesh;
            var vertices = geometry.vertices;
            var triangle = geometry.triangles;
            var a = vertices[triangle[0]];
            var b = vertices[triangle[1]];
            var c = vertices[triangle[2]];
            var normal = mesh.transform.TransformDirection(Vector3.Cross(b - a, c - a).normalized);
            var lamp = ProbeSceneCapture.Lamps(scene, Region, new ProbeSceneRules(), unity: false, bakery: true).Single();
            Assert.AreEqual(23f, lamp.Range);
            Assert.Less(Vector3.Distance(mesh.transform.position, lamp.Position), .001f);
            Assert.Less(Vector3.Angle(normal, lamp.Axis), .01f);
        }

        [Test]
        public void BakerySunIsOptInAndFallsBackToUnity()
        {
            var unitySun = UnityLamp(new GameObject("Unity sun"));
            unitySun.type = LightType.Directional;
            unitySun.shadows = LightShadows.Soft;
            unitySun.shadowAngle = 2f;
            RenderSettings.sun = unitySun;
            var direct = new GameObject("Bakery sun").AddComponent<BakeryDirectLight>();
            direct.transform.rotation = Quaternion.Euler(45f, 35f, 0f);
            direct.intensity = 5f;
            direct.shadowSpread = .2f;
            var weaker = new GameObject("Weaker").AddComponent<BakeryDirectLight>();
            weaker.intensity = 1f;
            var settings = new ProbeOutdoorSettings();
            StringAssert.Contains("Unity sun", ProbeRun.Sun(scene, settings));
            Assert.AreEqual(2f, settings.SunAngle);

            settings.BakeryLightSources = true;
            StringAssert.Contains("Bakery sun", ProbeRun.Sun(scene, settings));
            Assert.Less(Vector3.Angle(-direct.transform.forward, settings.SunDirection), .01f);
            Assert.AreEqual(2f * Mathf.Atan(.2f) * Mathf.Rad2Deg, settings.SunAngle, .001f);
            direct.enabled = false;
            weaker.enabled = false;
            StringAssert.Contains("Unity sun", ProbeRun.Sun(scene, settings));
            Assert.AreEqual(2f, settings.SunAngle);
            Assert.IsTrue(settings.Copy().BakeryLightSources);
        }

        [Test]
        public void SectionResetsKeepTheSharedBakerySettingUntilGlobalReset()
        {
            var stateType = typeof(LightProbesTool).GetNestedType("State", System.Reflection.BindingFlags.NonPublic);
            var state = System.Activator.CreateInstance(stateType, true);
            var bakery = stateType.GetField("bakeryLightSources");
            bakery.SetValue(state, true);
            stateType.GetField("fillSpacing").SetValue(state, 7f);
            stateType.GetField("outdoorSpacing").SetValue(state, 29f);
            stateType.GetMethod("ResetRoomTuning").Invoke(state, null);
            Assert.AreEqual(new ProbeRunSettings().FillSpacing, stateType.GetField("fillSpacing").GetValue(state));
            Assert.IsTrue((bool)bakery.GetValue(state));
            stateType.GetMethod("ResetOutdoorTuning").Invoke(state, null);
            Assert.AreEqual(new ProbeOutdoorSettings().MaxSpacing, stateType.GetField("outdoorSpacing").GetValue(state));
            Assert.IsTrue((bool)bakery.GetValue(state));
            Assert.IsTrue((bool)stateType.GetMethod("OutdoorIsDefault").Invoke(state, null));
            Assert.IsFalse((bool)stateType.GetMethod("IsDefault").Invoke(state, null));
            stateType.GetMethod("ResetSettings").Invoke(state, null);
            Assert.IsFalse((bool)bakery.GetValue(state));
        }

        [TestCase(false, false)]
        [TestCase(false, true)]
        [TestCase(true, false)]
        [TestCase(true, true)]
        public void SourceSwitchesSurviveSerializationAndReachBothSolvers(bool unity, bool bakery)
        {
            var stateType = typeof(LightProbesTool).GetNestedType("State", System.Reflection.BindingFlags.NonPublic);
            var saved = System.Activator.CreateInstance(stateType, true);
            stateType.GetField("lightSources").SetValue(saved, unity);
            stateType.GetField("bakeryLightSources").SetValue(saved, bakery);
            var restored = System.Activator.CreateInstance(stateType, true);
            JsonUtility.FromJsonOverwrite(JsonUtility.ToJson(saved), restored);

            var rooms = ((ProbeRunSettings)stateType.GetMethod("RunSettings").Invoke(restored, null)).Copy();
            var outdoor = ((ProbeOutdoorSettings)stateType.GetMethod("OutdoorSettings").Invoke(restored, null)).Copy();
            Assert.AreEqual(unity, rooms.LightSources);
            Assert.AreEqual(bakery, rooms.BakeryLightSources);
            Assert.AreEqual(bakery, outdoor.BakeryLightSources);

            stateType.GetMethod("ResetOutdoorTuning").Invoke(restored, null);
            Assert.AreEqual(unity, stateType.GetField("lightSources").GetValue(restored));
            Assert.AreEqual(bakery, stateType.GetField("bakeryLightSources").GetValue(restored));
        }

        [Test]
        public void SavedSettingsWithoutBakeryKeepItOptIn()
        {
            var stateType = typeof(LightProbesTool).GetNestedType("State", System.Reflection.BindingFlags.NonPublic);
            var state = System.Activator.CreateInstance(stateType, true);
            JsonUtility.FromJsonOverwrite("{\"lightSources\":false}", state);
            var rooms = (ProbeRunSettings)stateType.GetMethod("RunSettings").Invoke(state, null);
            var outdoor = (ProbeOutdoorSettings)stateType.GetMethod("OutdoorSettings").Invoke(state, null);
            Assert.IsFalse(rooms.LightSources);
            Assert.IsFalse(rooms.BakeryLightSources);
            Assert.IsFalse(outdoor.BakeryLightSources);
        }

        [Test]
        public void BakerySunIgnoresReferenceAndExcludedObjectsButNotTheirPosition()
        {
            var good = new GameObject("Valid sun").AddComponent<BakeryDirectLight>();
            good.transform.position = new Vector3(1000f, 0f, 0f);
            var hidden = new GameObject("Reference").AddComponent<BakeryDirectLight>();
            hidden.intensity = 100f;
            var excluded = new GameObject("Ignored").AddComponent<BakeryDirectLight>();
            excluded.intensity = 50f;
            var scope = new ProbeAreaScope();
            scope.Excluded.Add(excluded.transform);
            var rules = new ProbeSceneRules { referenceRoot = hidden.name }.WithAreas(scope);
            var settings = new ProbeOutdoorSettings { BakeryLightSources = true };
            StringAssert.Contains(good.name, ProbeRun.Sun(scene, settings, rules));
            Assert.Less(Vector3.Angle(-good.transform.forward, settings.SunDirection), .01f);
        }

        // An optional integration check runs the same adapter against the actual installed Bakery components,
        // without adding Bakery to our package dependencies or copying its implementation into this repository.
        [Test]
        public void ActualBakeryComponentsWhenInstalled()
        {
            var pointType = RealBakeryType("BakeryPointLight");
            var meshType = RealBakeryType("BakeryLightMesh");
            var directType = RealBakeryType("BakeryDirectLight");
            var skyType = RealBakeryType("BakerySkyLight");
            var pair = new GameObject("Actual Bakery point");
            UnityLamp(pair);
            var point = pair.AddComponent(pointType);
            pair.transform.rotation = Quaternion.LookRotation(Vector3.right);
            using (var data = new SerializedObject(point))
            {
                var mode = data.FindProperty("projMode");
                mode.enumValueIndex = System.Array.IndexOf(mode.enumNames, "Cone");
                data.FindProperty("cutoff").floatValue = 17f;
                data.ApplyModifiedPropertiesWithoutUndo();
            }
            var panel = GameObject.CreatePrimitive(PrimitiveType.Quad);
            panel.name = "Actual Bakery panel";
            panel.transform.position = new Vector3(3f, 4f, 5f);
            panel.transform.rotation = Quaternion.Euler(20f, 65f, 0f);
            panel.transform.localScale = new Vector3(-4f, 2f, 1f);
            var mesh = panel.AddComponent(meshType);
            using (var data = new SerializedObject(mesh))
            {
                data.FindProperty("cutoff").floatValue = 23f;
                data.ApplyModifiedPropertiesWithoutUndo();
            }
            var direct = new GameObject("Actual Bakery sun").AddComponent(directType);
            direct.transform.rotation = Quaternion.Euler(45f, 35f, 0f);
            new GameObject("Actual Bakery sky").AddComponent(skyType);
            var rules = new ProbeSceneRules();

            Assert.AreEqual(0, ProbeSceneCapture.Lamps(scene, Region, rules, unity: false).Count);
            Assert.AreEqual(1, ProbeSceneCapture.Lamps(scene, Region, rules).Count);
            var lamps = ProbeSceneCapture.Lamps(scene, Region, rules, unity: true, bakery: true);
            Assert.AreEqual(2, lamps.Count);
            var cone = lamps.Single(lamp => lamp.Name.Contains(pair.name));
            Assert.AreEqual(17f, cone.Range);
            Assert.Less(Vector3.Angle(Vector3.right, cone.Axis), .01f);
            var lightMesh = lamps.Single(lamp => lamp.Name.Contains(panel.name));
            Assert.AreEqual(23f, lightMesh.Range);
            Assert.Less(Vector3.Distance(panel.transform.position, lightMesh.Position), .001f);
            var geometry = panel.GetComponent<MeshFilter>().sharedMesh;
            var triangle = geometry.triangles;
            var vertices = geometry.vertices;
            var a = vertices[triangle[0]];
            var b = vertices[triangle[1]];
            var c = vertices[triangle[2]];
            Assert.Less(Vector3.Angle(panel.transform.TransformDirection(Vector3.Cross(b - a, c - a)), lightMesh.Axis), .01f);
            Assert.IsTrue(ProbeSceneChanges.Matters(point));
            Assert.IsTrue(ProbeSceneChanges.Matters(pair.transform));
            var settings = new ProbeOutdoorSettings { BakeryLightSources = true };
            StringAssert.Contains(direct.name, ProbeRun.Sun(scene, settings));
            Assert.Less(Vector3.Angle(-direct.transform.forward, settings.SunDirection), .01f);
        }

        private static System.Type RealBakeryType(string name)
        {
            var type = TypeCache.GetTypesDerivedFrom<MonoBehaviour>().FirstOrDefault(candidate => candidate.FullName == name);
            if (type == null)
                Assert.Ignore("Actual Bakery components are not installed in this test project.");
            return type;
        }

        [Test]
        public void BakeryChangesInvalidateTheResultAndTheOptionCopiesWithoutUnityLights()
        {
            var parent = new GameObject("Lamp root");
            var child = new GameObject("Lamp");
            child.transform.SetParent(parent.transform);
            var component = child.AddComponent<BakeryPointLight>();
            Assert.IsTrue(ProbeSceneChanges.Matters(component));
            Assert.IsTrue(ProbeSceneChanges.Matters(child.transform));
            Assert.IsTrue(ProbeSceneChanges.Matters(parent.transform));
            Assert.IsFalse(new ProbeRunSettings().BakeryLightSources);
            var settings = new ProbeRunSettings { LightSources = false, BakeryLightSources = true }.Copy();
            Assert.IsFalse(settings.LightSources);
            Assert.IsTrue(settings.BakeryLightSources);
        }
    }
}
