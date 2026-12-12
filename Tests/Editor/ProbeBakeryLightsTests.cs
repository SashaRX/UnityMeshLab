using System.Linq;
using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using BakeryFixtures = SashaRX.UnityMeshLab.Tests.BakeryFixtures;

namespace SashaRX.UnityMeshLab.Tests
{
    public sealed class ProbeBakeryLightsTests
    {
        private Scene scene;

        [SetUp]
        public void SetUp()
        {
            // Like the repository's scene tests, the EditMode runner may own an untitled scene.
            scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        }

        [TearDown]
        public void TearDown() => EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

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
            var bakery = pair.AddComponent<BakeryFixtures.BakeryPointLight>();
            bakery.cutoff = 17f;
            bakery.projMode = BakeryFixtures.BakeryPointLight.Projection.Cone;
            pair.transform.rotation = Quaternion.LookRotation(Vector3.right);
            var omni = new GameObject("Bakery omni").AddComponent<BakeryFixtures.BakeryPointLight>();
            omni.cutoff = 12f;
            var disabled = new GameObject("Disabled").AddComponent<BakeryFixtures.BakeryPointLight>();
            disabled.enabled = false;
            var dark = new GameObject("Dark").AddComponent<BakeryFixtures.BakeryPointLight>();
            dark.intensity = 0f;
            new GameObject("Sky").AddComponent<BakeryFixtures.BakerySkyLight>();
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

        [Test]
        public void MeshEmitterUsesItsActualWorldGeometryAndCutoff()
        {
            var mesh = GameObject.CreatePrimitive(PrimitiveType.Quad);
            mesh.name = "Emitting panel";
            mesh.transform.position = new Vector3(3f, 4f, 5f);
            mesh.transform.rotation = Quaternion.Euler(25f, 65f, 0f);
            mesh.transform.localScale = new Vector3(4f, 2f, 1f);
            var emitter = mesh.AddComponent<BakeryFixtures.BakeryLightMesh>();
            emitter.cutoff = 23f;
            var geometry = mesh.GetComponent<MeshFilter>().sharedMesh;
            var vertices = geometry.vertices;
            var triangle = geometry.triangles;
            var a = mesh.transform.TransformPoint(vertices[triangle[0]]);
            var b = mesh.transform.TransformPoint(vertices[triangle[1]]);
            var c = mesh.transform.TransformPoint(vertices[triangle[2]]);
            var normal = Vector3.Cross(b - a, c - a).normalized;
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
            var direct = new GameObject("Bakery sun").AddComponent<BakeryFixtures.BakeryDirectLight>();
            direct.transform.rotation = Quaternion.Euler(45f, 35f, 0f);
            direct.intensity = 5f;
            direct.shadowSpread = .2f;
            var weaker = new GameObject("Weaker").AddComponent<BakeryFixtures.BakeryDirectLight>();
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
        public void BakeryChangesInvalidateTheResultAndTheOptionCopiesWithoutUnityLights()
        {
            var parent = new GameObject("Lamp root");
            var child = new GameObject("Lamp");
            child.transform.SetParent(parent.transform);
            var component = child.AddComponent<BakeryFixtures.BakeryPointLight>();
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

// Small test doubles for the optional serialized component contract, distinct from any installed Bakery assembly.
namespace SashaRX.UnityMeshLab.Tests.BakeryFixtures
{
    public sealed class BakeryPointLight : MonoBehaviour
    {
        public enum Projection { Omni, Cookie, Cubemap, IES, Cone }
        public enum Direction { NegativeY, PositiveZ }
        public float intensity = 1f, cutoff = 10f;
        public Projection projMode;
        public Direction directionMode;
        public Texture2D cookie;
        public Object iesFile;
    }

    public sealed class BakeryLightMesh : MonoBehaviour
    {
        public float intensity = 1f, cutoff = 10f;
    }

    public sealed class BakeryDirectLight : MonoBehaviour
    {
        public float intensity = 1f, shadowSpread = .01f;
    }

    public sealed class BakerySkyLight : MonoBehaviour
    {
        public float intensity = 1f;
    }
}
