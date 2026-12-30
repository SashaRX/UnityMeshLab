using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.MeshLab.Tests
{
    /// <summary>The paths of a whole hierarchy read in one walk are the ones each node is given by itself.</summary>
    public class HierarchyPathsTests
    {
        GameObject root;

        [SetUp]
        public void SetUp() => root = new GameObject("Kit");

        [TearDown]
        public void TearDown() => Object.DestroyImmediate(root);

        static Transform Under(Transform parent, string name)
        {
            var node = new GameObject(name).transform;
            node.SetParent(parent, false);
            return node;
        }

        // Same-named siblings apart from each other, names the path escapes, and one that reads as another's path.
        List<Transform> Nodes()
        {
            var nodes = new List<Transform> { root.transform };
            foreach (string name in new[] { "Wall", "Door", "Wall", "Wall[0]", "Door/Wall", "Стена №1", "Wall", "wall", "Wall " })
                nodes.Add(Under(root.transform, name));
            foreach (int parent in new[] { 1, 3 })
                foreach (string name in new[] { "Wall", "Bolt", "Bolt" })
                    nodes.Add(Under(nodes[parent], name));
            return nodes;
        }

        [Test]
        public void OneWalkGivesEachNodeItsPath_AndFindsItAgain()
        {
            var nodes = Nodes();
            var paths = new CollisionHierarchyAnalyzer.Paths();
            foreach (var node in nodes)
            {
                string path = CollisionHierarchyAnalyzer.RelativePath(root.transform, node);
                Assert.That(paths.Of(root.transform, node), Is.EqualTo(path));
                Assert.AreSame(node, paths.At(root.transform, path), path);
                Assert.AreSame(node, CollisionHierarchyAnalyzer.Find(root.transform, path), path);
            }
            Assert.That(paths.Of(root.transform, nodes[7]), Is.EqualTo("Wall[2]"), "the third of its name");
            // Below a node of its own, not the model's.
            Assert.That(paths.Of(nodes[3], nodes[15]), Is.EqualTo(CollisionHierarchyAnalyzer.RelativePath(nodes[3], nodes[15])));
        }

        [TestCase("Wall[3]")]
        [TestCase("Wall")]
        [TestCase("Wall[00]")]
        [TestCase("Wall[0]/Window[0]")]
        [TestCase("Window[0]")]
        [TestCase("")]
        public void APathOfNoNode_FindsNone(string path)
        {
            Nodes();
            Assert.IsNull(new CollisionHierarchyAnalyzer.Paths().At(root.transform, path));
            Assert.IsNull(CollisionHierarchyAnalyzer.Find(root.transform, path));
        }

        [Test]
        public void ANodeOutsideTheHierarchyHasNoPath()
        {
            var nodes = Nodes();
            var paths = new CollisionHierarchyAnalyzer.Paths();
            Assert.IsNull(paths.Of(nodes[1], nodes[3]));
            Assert.IsNull(paths.Of(root.transform, null));
            Assert.IsNull(paths.Of(null, nodes[1]));
        }
    }
}
