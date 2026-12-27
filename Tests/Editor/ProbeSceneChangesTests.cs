using NUnit.Framework;
using Unity.Collections;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.MeshLab.Tests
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
            int[] gone = { written.SessionId(), written.GetComponent<LightProbeGroup>().SessionId() };
            int unknown = other.SessionId();
            Object.DestroyImmediate(written);
            Object.DestroyImmediate(other);
            foreach (int id in gone)
                Assert.IsFalse(PropertiesCount(id, scene));
            Assert.IsTrue(PropertiesCount(unknown, scene), "What another object that is gone was is not known");
        }

        // A write that marks its group with EditorUtility.SetDirty marks the group's whole scene too: the editor tells of the
        // mark beside the group's own change, and the result the group was written from still stands.
        [Test]
        public void ASceneMarkedByAWrittenGroupDoesNot()
        {
            var written = Child("Written probes", typeof(LightProbeGroup));
            ProbeSceneChanges.Remember(written.GetComponent<LightProbeGroup>());
            var wall = Child("Wall", typeof(BoxCollider));
            var scene = written.scene;
            int holder = written.SessionId(), group = written.GetComponent<LightProbeGroup>().SessionId();

            Assert.IsTrue(Counts(scene, (ref ObjectChangeEventStream.Builder batch) => Mark(ref batch, scene)), "Marked with nothing told of what changed");
            Assert.IsFalse(Counts(scene, (ref ObjectChangeEventStream.Builder batch) =>
            {
                Create(ref batch, holder, scene);
                Structure(ref batch, holder, scene);
                Mark(ref batch, scene);
                Properties(ref batch, group, scene);
            }), "A new group");
            Assert.IsFalse(Counts(scene, (ref ObjectChangeEventStream.Builder batch) =>
            {
                Mark(ref batch, scene);
                Properties(ref batch, group, scene);
            }), "A group written again");
            Assert.IsTrue(Counts(scene, (ref ObjectChangeEventStream.Builder batch) =>
            {
                Mark(ref batch, scene);
                Properties(ref batch, group, scene);
                Properties(ref batch, wall.transform.SessionId(), scene);
            }), "A wall moved in the same batch");
        }

        // A tool that builds a level with its probes marks the scene for the walls and tells of its group alone.
        [Test]
        public void ASceneMarkedBesideAGroupTheTabDidNotWriteMatters()
        {
            var other = Child("Other probes", typeof(LightProbeGroup));
            var scene = other.scene;
            int holder = other.SessionId(), group = other.GetComponent<LightProbeGroup>().SessionId();
            Assert.IsTrue(Counts(scene, (ref ObjectChangeEventStream.Builder batch) =>
            {
                Create(ref batch, holder, scene);
                Properties(ref batch, group, scene);
                Mark(ref batch, scene);
            }));
        }

        // A group beside a wall on one object: a write to it marks the scene as any other does, and the wall still counts.
        [Test]
        public void ASceneMarkedByAWriteToAGroupBesideAWallDoesNot()
        {
            var room = Child("Room", typeof(LightProbeGroup), typeof(BoxCollider));
            ProbeSceneChanges.Remember(room.GetComponent<LightProbeGroup>());
            var scene = room.scene;
            int group = room.GetComponent<LightProbeGroup>().SessionId(), wall = room.GetComponent<BoxCollider>().SessionId();
            Assert.IsFalse(Counts(scene, (ref ObjectChangeEventStream.Builder batch) =>
            {
                Mark(ref batch, scene);
                Properties(ref batch, group, scene);
            }));
            Assert.IsTrue(Counts(scene, (ref ObjectChangeEventStream.Builder batch) =>
            {
                Mark(ref batch, scene);
                Properties(ref batch, group, scene);
                Properties(ref batch, wall, scene);
            }));
        }

        // The Undo of such a write tells of a group that is gone.
        [Test]
        public void ASceneMarkedByTheDeletionOfAWrittenGroupDoesNot()
        {
            var written = Child("Written probes", typeof(LightProbeGroup));
            ProbeSceneChanges.Remember(written.GetComponent<LightProbeGroup>());
            var scene = written.scene;
            int holder = written.SessionId();
            Object.DestroyImmediate(written);
            Assert.IsFalse(Counts(scene, (ref ObjectChangeEventStream.Builder batch) =>
            {
                Mark(ref batch, scene);
                Destroy(ref batch, holder, scene);
            }));
        }

        static bool PropertiesCount(int id, Scene scene) =>
            Counts(scene, (ref ObjectChangeEventStream.Builder batch) => Properties(ref batch, id, scene));

        // Whether the deletion of the object, as the editor tells of it, makes a result out of date.
        static bool DeletionCounts(GameObject deleted) =>
            Counts(deleted.scene, (ref ObjectChangeEventStream.Builder batch) => Destroy(ref batch, deleted.SessionId(), deleted.scene));

        delegate void Fill(ref ObjectChangeEventStream.Builder batch);

        // Whether one batch of changes, as the editor publishes it, makes a result of the scene out of date.
        static bool Counts(Scene scene, Fill fill)
        {
            var builder = new ObjectChangeEventStream.Builder(Allocator.Temp);
            try
            {
                fill(ref builder);
                var stream = builder.ToStream(Allocator.Temp);
                try { return ProbeSceneChanges.Affects(ref stream, scene); }
                finally { stream.Dispose(); }
            }
            finally { builder.Dispose(); }
        }

        static void Mark(ref ObjectChangeEventStream.Builder batch, Scene scene)
        {
            var args = new ChangeSceneEventArgs(scene);
            batch.PushChangeSceneEvent(ref args);
        }

        static void Create(ref ObjectChangeEventStream.Builder batch, int id, Scene scene)
        {
            var args = new CreateGameObjectHierarchyEventArgs(SessionIds.UnityId(id), scene);
            batch.PushCreateGameObjectHierarchyEvent(ref args);
        }

        static void Structure(ref ObjectChangeEventStream.Builder batch, int id, Scene scene)
        {
            var args = new ChangeGameObjectStructureEventArgs(SessionIds.UnityId(id), scene);
            batch.PushChangeGameObjectStructureEvent(ref args);
        }

        static void Properties(ref ObjectChangeEventStream.Builder batch, int id, Scene scene)
        {
            var args = new ChangeGameObjectOrComponentPropertiesEventArgs(SessionIds.UnityId(id), scene);
            batch.PushChangeGameObjectOrComponentPropertiesEvent(ref args);
        }

        static void Destroy(ref ObjectChangeEventStream.Builder batch, int id, Scene scene)
        {
            var args = new DestroyGameObjectHierarchyEventArgs(SessionIds.UnityId(id), scene);
            batch.PushDestroyGameObjectHierarchyEvent(ref args);
        }

        [Test]
        public void AnObjectThatIsGoneMatters()
        {
            Assert.IsTrue(ProbeSceneChanges.Matters(null));
        }
    }
}
