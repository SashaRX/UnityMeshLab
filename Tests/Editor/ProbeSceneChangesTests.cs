using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public class ProbeSceneChangesTests
    {
        GameObject root;

        [SetUp]
        public void SetUp() => root = new GameObject("ProbeSceneChangesTests");

        [TearDown]
        public void TearDown() => Object.DestroyImmediate(root);

        GameObject Child(string name, params System.Type[] components)
        {
            var child = new GameObject(name, components);
            child.transform.SetParent(root.transform);
            return child;
        }

        [Test]
        public void AMovedWallMatters()
        {
            var wall = Child("Wall", typeof(MeshFilter), typeof(MeshRenderer));
            Assert.IsTrue(ProbeSceneChanges.Matters(wall.transform));
            Assert.IsTrue(ProbeSceneChanges.Matters(wall.GetComponent<MeshRenderer>()));
            Assert.IsTrue(ProbeSceneChanges.Matters(wall));
        }

        [Test]
        public void AMovedParentOfGeometryMatters()
        {
            Child("Wall", typeof(BoxCollider));
            Assert.IsTrue(ProbeSceneChanges.Matters(root.transform));
        }

        [TestCase(LightmapBakeType.Baked)]
        [TestCase(LightmapBakeType.Mixed)]
        [TestCase(LightmapBakeType.Realtime)]
        public void AChangedLightAndItsMovedParentMatter(LightmapBakeType bakeType)
        {
            var lamp = Child("Lamp", typeof(Light));
            lamp.GetComponent<Light>().lightmapBakeType = bakeType;
            Assert.IsTrue(ProbeSceneChanges.Matters(lamp.transform));
            Assert.IsTrue(ProbeSceneChanges.Matters(lamp.GetComponent<Light>()));
            Assert.IsTrue(ProbeSceneChanges.Matters(root.transform));
        }

        [Test]
        public void AMovedParentOfAnInactiveLightMatters()
        {
            var lamp = Child("Lamp", typeof(Light));
            lamp.SetActive(false);
            lamp.GetComponent<Light>().enabled = false;
            Assert.IsTrue(ProbeSceneChanges.Matters(root.transform), "A later edit may enable this light.");
            Assert.IsTrue(ProbeSceneChanges.Matters(lamp.GetComponent<Light>()));
        }

        [Test]
        public void AProbeGroupDoesNotHideALightUnderIt()
        {
            root.AddComponent<LightProbeGroup>();
            Child("Lamp", typeof(Light));
            Assert.IsTrue(ProbeSceneChanges.Matters(root));
            Assert.IsTrue(ProbeSceneChanges.Matters(root.transform));
            Assert.IsFalse(ProbeSceneChanges.Matters(root.GetComponent<LightProbeGroup>()), "Writing just the probe group is still harmless.");
        }

        [Test]
        public void ALightProbeGroupDoesNot()
        {
            var group = Child("Probes", typeof(LightProbeGroup));
            Assert.IsFalse(ProbeSceneChanges.Matters(group));
            Assert.IsFalse(ProbeSceneChanges.Matters(group.transform));
            Assert.IsFalse(ProbeSceneChanges.Matters(group.GetComponent<LightProbeGroup>()));
        }

        [Test]
        public void AProbeGroupOnGeometryDoesNotHideIt()
        {
            var group = Child("Room", typeof(LightProbeGroup));
            var wall = new GameObject("Wall", typeof(MeshFilter), typeof(MeshRenderer));
            wall.transform.SetParent(group.transform);
            Assert.IsTrue(ProbeSceneChanges.Matters(group.transform));
            Assert.IsTrue(ProbeSceneChanges.Matters(group));
            Assert.IsFalse(ProbeSceneChanges.Matters(group.GetComponent<LightProbeGroup>()));
        }

        [Test]
        public void AColliderOnAProbeGroupsObjectMatters()
        {
            var group = Child("Room", typeof(LightProbeGroup), typeof(BoxCollider));
            Assert.IsTrue(ProbeSceneChanges.Matters(group.GetComponent<BoxCollider>()));
            Assert.IsTrue(ProbeSceneChanges.Matters(group.transform));
            Assert.IsTrue(ProbeSceneChanges.Matters(group));
            Assert.IsFalse(ProbeSceneChanges.Matters(group.GetComponent<LightProbeGroup>()));
        }

        [Test]
        public void AnObjectThatIsGoneMatters()
        {
            Assert.IsTrue(ProbeSceneChanges.Matters(null));
        }
    }
}
