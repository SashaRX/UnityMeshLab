// PrepareTargetTests.cs — what a prepare run takes as its target: the objects a selection stands for, and a
// scene object that goes while the run is on: one found again after its scene was opened anew is in
// PrepareLodTests, one deleted is not replaced by another object of its name.
using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SashaRX.MeshLab.Tests
{
    public class PrepareTargetTests
    {
        readonly List<Object> owned = new List<Object>();
        Object[] selected;

        [SetUp]
        public void SetUp() => selected = Selection.objects;

        [TearDown]
        public void Cleanup()
        {
            Selection.objects = selected;
            foreach (var o in owned) if (o) Object.DestroyImmediate(o);
            owned.Clear();
        }

        GameObject Node(string name, Transform parent = null)
        {
            var node = new GameObject(name);
            node.transform.SetParent(parent, false);
            owned.Add(node);
            return node;
        }

        [Test]
        public void ASelectedObjectUnderAnotherSelectedOne_HoweverDeep_IsPartOfIt()
        {
            var bench = Node("Bench");
            var seat = Node("Seat", bench.transform);
            var plank = Node("Plank", seat.transform);
            var table = Node("Table");
            var leg = Node("Leg", Node("Frame", table.transform).transform);
            Selection.objects = new Object[] { plank, leg, bench };

            var targets = PrepareTarget.FromSelection();

            CollectionAssert.AreEquivalent(new[] { bench, leg }, targets.Select(t => t.SceneObject), "the plank is the bench's, though the seat between them is not selected");
            Assert.IsTrue(PrepareTarget.AnySelected());

            Selection.objects = Array.Empty<Object>();
            CollectionAssert.IsEmpty(PrepareTarget.FromSelection());
            Assert.IsFalse(PrepareTarget.AnySelected());
        }

        [Test]
        public void ADeletedSceneObject_IsNotReplacedByASiblingOfItsNameThatTakesItsPlace()
        {
            string folder = "Assets/__MeshLabPrepareTarget_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", folder.Substring("Assets/".Length));
            try
            {
                var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                var room = new GameObject("Room");
                var chair = new GameObject("Chair");
                chair.transform.SetParent(room.transform);
                var beside = new GameObject("Chair");
                beside.transform.SetParent(room.transform);
                Assert.IsTrue(EditorSceneManager.SaveScene(scene, folder + "/Scene.unity"));
                var target = PrepareTarget.ForSceneObject(chair);
                var context = new PrepareContext(target, target.SceneObject, true);

                Object.DestroyImmediate(chair);

                Assert.AreEqual(0, beside.transform.GetSiblingIndex(), "it stands where the chair stood");
                Assert.IsTrue(target.SceneObject == null, "another chair was not selected, and is not prepared");
                Assert.IsTrue(context.Root == null);
            }
            finally
            {
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                AssetDatabase.DeleteAsset(folder);
            }
        }
    }
}
