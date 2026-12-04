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

        [Test]
        public void AMovedLightDoesNot()
        {
            var lamp = Child("Lamp", typeof(Light));
            Assert.IsFalse(ProbeSceneChanges.Matters(lamp.transform));
            Assert.IsFalse(ProbeSceneChanges.Matters(lamp.GetComponent<Light>()));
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

        [Test]
        public void PredictionAlsoReadsStandaloneProbeAnchorTransforms()
        {
            var anchor = Child("Probe anchor");
            Assert.IsFalse(ProbeSceneChanges.Matters(anchor.transform));
            Assert.IsTrue(ProbeSceneChanges.Matters(anchor.transform, probeUsers: true));
        }

        [Test]
        public void PredictionAlsoReadsCustomProxyVolumeChanges()
        {
            var volume = Child("Custom probe volume", typeof(LightProbeProxyVolume)).GetComponent<LightProbeProxyVolume>();
            Assert.IsFalse(ProbeSceneChanges.Matters(volume));
            Assert.IsTrue(ProbeSceneChanges.Matters(volume, probeUsers: true));
        }
    }
}
