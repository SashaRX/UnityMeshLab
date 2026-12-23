using NUnit.Framework;
using Unity.Collections;
using UnityEditor;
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

        // An Undo of the write that made the group deletes it: the walls stand as they did.
        [Test]
        public void TheDeletedGroupADraftWasWrittenToDoesNot()
        {
            var written = Child("Written probes", typeof(LightProbeGroup));
            var other = Child("Other probes", typeof(LightProbeGroup));
            ProbeSceneChanges.Remember(written.GetComponent<LightProbeGroup>());
            Assert.IsFalse(DeletionCounts(written));
            Assert.IsTrue(DeletionCounts(other), "What another deleted object was is not known");
            Assert.IsFalse(DeletionCounts(written), "A Redo gives it back, and it can be deleted again");
        }

        [Test]
        public void ADeletedGroupThatHeldAWallMatters()
        {
            var room = Child("Room", typeof(LightProbeGroup), typeof(BoxCollider));
            ProbeSceneChanges.Remember(room.GetComponent<LightProbeGroup>());
            Assert.IsTrue(DeletionCounts(room), "It held a wall when it was written");

            var group = Child("Probes", typeof(LightProbeGroup));
            ProbeSceneChanges.Remember(group.GetComponent<LightProbeGroup>());
            new GameObject("Wall", typeof(BoxCollider)).transform.SetParent(group.transform);
            ProbeSceneChanges.ForgetGroupsWithGeometry();
            Assert.IsTrue(DeletionCounts(group), "A wall was put under it since");
        }

        // The Undo of a write may tell of the group taken off its object too: both are gone when the batch is read.
        [Test]
        public void AWrittenGroupGoneAgainDoesNotInAnyChangeOfTheBatch()
        {
            var written = Child("Written probes", typeof(LightProbeGroup));
            var other = Child("Other probes", typeof(LightProbeGroup));
            ProbeSceneChanges.Remember(written.GetComponent<LightProbeGroup>());
            var scene = written.scene;
            int[] gone = { written.GetInstanceID(), written.GetComponent<LightProbeGroup>().GetInstanceID() };
            int unknown = other.GetInstanceID();
            Object.DestroyImmediate(written);
            Object.DestroyImmediate(other);
            foreach (int id in gone)
                Assert.IsFalse(PropertiesCount(id, scene));
            Assert.IsTrue(PropertiesCount(unknown, scene), "What another object that is gone was is not known");
        }

        static bool PropertiesCount(int id, UnityEngine.SceneManagement.Scene scene)
        {
            var builder = new ObjectChangeEventStream.Builder(Allocator.Temp);
            try
            {
                var args = new ChangeGameObjectOrComponentPropertiesEventArgs(id, scene);
                builder.PushChangeGameObjectOrComponentPropertiesEvent(ref args);
                var stream = builder.ToStream(Allocator.Temp);
                try { return ProbeSceneChanges.Affects(ref stream, scene); }
                finally { stream.Dispose(); }
            }
            finally { builder.Dispose(); }
        }

        // Whether the deletion of the object, as the editor tells of it, makes a result out of date.
        static bool DeletionCounts(GameObject deleted)
        {
            var builder = new ObjectChangeEventStream.Builder(Allocator.Temp);
            try
            {
                var args = new DestroyGameObjectHierarchyEventArgs(deleted.GetInstanceID(), deleted.scene);
                builder.PushDestroyGameObjectHierarchyEvent(ref args);
                var stream = builder.ToStream(Allocator.Temp);
                try { return ProbeSceneChanges.Affects(ref stream, deleted.scene); }
                finally { stream.Dispose(); }
            }
            finally { builder.Dispose(); }
        }

        [Test]
        public void AnObjectThatIsGoneMatters()
        {
            Assert.IsTrue(ProbeSceneChanges.Matters(null));
        }
    }
}
