using System;
using System.Collections;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace SashaRX.UnityMeshLab.Tests
{
    /// <summary>Who refers to objects about to leave a scene, read in steps: what is found, and what changes while it is read.</summary>
    public sealed class SceneReferrersTests
    {
        const int Objects = 40;
        GameObject root, part;

        [SetUp]
        public void MakeLevel()
        {
            root = new GameObject("Level");
            for (int i = 0; i < Objects; i++)
            {
                var child = new GameObject("Object" + i);
                child.transform.SetParent(root.transform);
                child.AddComponent<MeshFilter>();
                child.AddComponent<MeshRenderer>();
            }
            part = new GameObject("Part");
            part.transform.SetParent(root.transform);
            part.AddComponent<MeshRenderer>();
        }

        [TearDown]
        public void DestroyLevel() => Object.DestroyImmediate(root);

        MeshRenderer Renderer(int i) => root.transform.GetChild(i).GetComponent<MeshRenderer>();

        LODGroup Group(int i, Renderer shown) => Group(root.transform.GetChild(i).gameObject, shown);

        static LODGroup Group(GameObject of, Renderer shown)
        {
            var group = of.AddComponent<LODGroup>();
            group.SetLODs(new[] { new LOD(.5f, new[] { shown }) });
            return group;
        }

        Object[] ThePart() => part.GetComponents<Component>().Cast<Object>().Append(part).ToArray();

        // Read to the end, between called with the number of steps so far.
        SceneReferrers Read(out int steps, Action<int> between = null)
        {
            SceneReferrers result = null;
            steps = 0;
            using (var read = SceneReferrers.Read(ThePart(), found => result = found))
                while (read.MoveNext())
                {
                    steps++;
                    between?.Invoke(steps);
                }
            return result;
        }

        [Test]
        public void TheComponentsThatReferToThePartAreFoundAnObjectAStep()
        {
            var holds = Group(3, part.GetComponent<MeshRenderer>());
            Group(5, Renderer(7));
            var found = Read(out int steps);
            Assert.Greater(steps, Objects, "The editor may draw after every object.");
            CollectionAssert.AreEquivalent(new Component[] { holds }, found.Of(ThePart()));
        }

        [Test]
        public void ARendererAnchoredAtThePartIsFound()
        {
            Renderer(3).probeAnchor = part.transform;
            Renderer(5).probeAnchor = root.transform;
            CollectionAssert.AreEquivalent(new Component[] { Renderer(3) }, Read(out _).Of(ThePart()));
        }

        [Test]
        public void AReferenceGivenToAnObjectAlreadyAskedIsFoundAtTheEnd()
        {
            var found = Read(out _, step =>
            {
                // Every object is asked by then; the edit is recorded and nothing has told of it yet.
                if (step != Objects + 3) return;
                foreach (int i in new[] { 0, Objects - 1 })
                {
                    Undo.RecordObject(Renderer(i), "Anchor");
                    Renderer(i).probeAnchor = part.transform;
                }
            });
            CollectionAssert.AreEquivalent(new Component[] { Renderer(0), Renderer(Objects - 1) }, found.Of(ThePart()));
        }

        [UnityTest]
        public IEnumerator AnObjectMovedUnderOneAlreadyAskedIsAskedAllTheSame()
        {
            var nested = new GameObject("Nested");
            nested.transform.SetParent(root.transform.GetChild(0));
            var holds = Group(nested, part.GetComponent<MeshRenderer>());
            SceneReferrers found = null;
            using (var read = SceneReferrers.Read(ThePart(), answer => found = answer))
            {
                // The objects are asked from the last one on: the first and what stands under it still wait.
                for (int step = 0; step < Objects / 2; step++) Assert.IsTrue(read.MoveNext());
                Undo.SetTransformParent(nested.transform, root.transform.GetChild(Objects - 1), "Move");
                // Unity tells of it in a frame of its own.
                for (int frame = 0; frame < 3; frame++) yield return null;
                while (read.MoveNext()) { /* to the end */ }
            }
            CollectionAssert.AreEquivalent(new Component[] { holds }, found.Of(ThePart()));
        }

        [Test]
        public void TheAnswerIsNotForAnObjectThatWasNotAsked()
        {
            var found = Read(out _);
            Assert.IsNull(found.Of(ThePart().Append(root)), "Then every component is to be asked.");
            Assert.IsEmpty(found.Of(ThePart()));
        }

        [Test]
        public void NothingToAskForIsNothingToRead()
        {
            using var read = SceneReferrers.Read(Array.Empty<Object>(), _ => Assert.Fail("No answer."));
            Assert.IsFalse(read.MoveNext());
        }

        [Test]
        public void TheReadingEndsAlsoWhereAnObjectGoesMeanwhile()
        {
            var found = Read(out _, step => { if (step == 2) Object.DestroyImmediate(root.transform.GetChild(0).gameObject); });
            Assert.IsEmpty(found.Of(ThePart()));
        }
    }
}
