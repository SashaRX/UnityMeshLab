#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using Node = SashaRX.UnityMeshLab.FbxNodeRename.HierarchyNode;
using Paths = SashaRX.UnityMeshLab.FbxNodeRename.HierarchyPaths<SashaRX.UnityMeshLab.FbxNodeRename.HierarchyNode>;

namespace SashaRX.UnityMeshLab.Tests
{
    // Pure draft/path tests: no imported asset, Unity object, or wall-clock threshold is required.
    public class FbxHierarchySimulationTests
    {
        static Node Child(Node parent, string name)
        {
            var node = new Node { name = name, parent = parent };
            parent.children.Add(node);
            return node;
        }

        static PivotHierarchyDraft.Step Add(string parent, string name)
            => new PivotHierarchyDraft.Step { kind = PivotHierarchyDraft.StepKind.AddEmpty, parentPath = parent, name = name };

        static PivotHierarchyDraft.Step Move(string path, string parent)
            => new PivotHierarchyDraft.Step { kind = PivotHierarchyDraft.StepKind.Move, path = path, parentPath = parent };

        static PivotHierarchyDraft.Step Remove(string path)
            => new PivotHierarchyDraft.Step { kind = PivotHierarchyDraft.StepKind.Remove, path = path };

        static PivotHierarchyDraft.Step Rename(params (string path, string name)[] changes)
        {
            var step = new PivotHierarchyDraft.Step { kind = PivotHierarchyDraft.StepKind.Rename };
            step.renames.AddRange(changes);
            return step;
        }

        static string Advance(ref Paths paths, PivotHierarchyDraft.Step step)
        {
            string refusal = FbxNodeRename.SimulateHierarchyStep(paths, step, new HashSet<Transform>(), new HashSet<Transform>());
            if (refusal == null) paths = FbxNodeRename.IndexHierarchy(paths.Root);
            return refusal;
        }

        [Test]
        public void PathsEscapeNamesAndKeepSameNamedSiblingOrdinalsInPreorder()
        {
            var root = new Node { name = "Root" };
            var first = Child(root, "Part");
            var escaped = Child(first, "A/B [0]%");
            var lower = Child(root, "part");
            var second = Child(root, "Part");
            var leaf = Child(second, "Part");
            var paths = FbxNodeRename.IndexHierarchy(root);
            CollectionAssert.AreEqual(new[] { ".", "Part[0]", "Part[0]/A%2FB%20%5B0%5D%25[0]", "part[0]", "Part[1]", "Part[1]/Part[0]" },
                paths.Entries.Select(e => e.path));
            CollectionAssert.AreEqual(new[] { root, first, escaped, lower, second, leaf }, paths.Entries.Select(e => e.node));
            Assert.AreSame(escaped, paths.Find("Part[0]/A%2FB%20%5B0%5D%25[0]"));
            Assert.AreSame(root, paths.Find("."));
            Assert.IsNull(paths.Find(null));
            Assert.IsNull(paths.Find(""));
            Assert.IsNull(paths.Find("Part[2]"));
        }

        [TestCase(1024)]
        [TestCase(8192)]
        public void WideDuplicateHierarchyIsIndexedOnceAndLookupsDoNotReadTheTree(int width)
        {
            var root = new Node { name = "Root" };
            var children = Enumerable.Range(0, width).Select(_ => Child(root, "Part")).ToArray();
            int namesRead = 0, childrenRead = 0;
            var paths = new Paths(root, n => { namesRead++; return n.name; }, n => { childrenRead++; return n.children; });
            Assert.AreEqual(width, namesRead, "One name read per non-root node, including duplicates");
            Assert.AreEqual(width + 1, childrenRead, "One children enumeration per node");
            Assert.AreEqual(width + 1, paths.Entries.Count);
            for (int repeat = 0; repeat < 3; repeat++)
                for (int i = width - 1; i >= 0; i--)
                    Assert.AreSame(children[i], paths.Find($"Part[{i}]"));
            Assert.IsNull(paths.Find($"Part[{width}]"));
            Assert.AreEqual(width, namesRead, "Repeated successful and failed lookups must not rebuild paths");
            Assert.AreEqual(width + 1, childrenRead, "Lookups must not traverse the tree");
        }

        [Test]
        public void WideHierarchyMovesPreserveIdentitiesAndRebuildOnlyBetweenSteps()
        {
            const int width = 4096, moves = 32;
            var root = new Node { name = "Root" };
            var nodes = Enumerable.Range(0, width).Select(i => Child(root, "Node" + i)).ToArray();
            var bucket = Child(root, "Bucket");
            int namesRead = 0, childrenRead = 0;
            Paths Index() => new Paths(root, n => { namesRead++; return n.name; }, n => { childrenRead++; return n.children; });
            var paths = Index();
            var original = paths;
            for (int i = 0; i < moves; i++)
            {
                int id = width - 1 - i;
                int beforeNames = namesRead, beforeChildren = childrenRead;
                Assert.IsNull(FbxNodeRename.SimulateHierarchyStep(paths, Move($"Node{id}[0]", "Bucket[0]"),
                    new HashSet<Transform>(), new HashSet<Transform>()));
                Assert.AreEqual(beforeNames, namesRead, "Step lookups use the current index");
                Assert.AreEqual(beforeChildren, childrenRead);
                paths = Index();
                Assert.AreSame(nodes[id], paths.Find($"Bucket[0]/Node{id}[0]"));
                Assert.AreSame(nodes[id], original.Find($"Node{id}[0]"), "Original identity/path snapshot stays intact");
                Assert.IsNull(paths.Find($"Node{id}[0]"));
            }
            Assert.AreEqual((width + 1) * (moves + 1), namesRead);
            Assert.AreEqual((width + 2) * (moves + 1), childrenRead);
            Assert.AreEqual(moves, bucket.children.Count);
            Assert.AreEqual(width - moves + 1, root.children.Count);
        }

        [Test]
        public void RemovingAndMovingDuplicatesRefreshesOrdinalsWithoutChangingOriginalIdentity()
        {
            var root = new Node { name = "Root" };
            var first = Child(root, "Part");
            var second = Child(root, "Part");
            var leaf = Child(second, "Leaf");
            var group = Child(root, "Group");
            var paths = FbxNodeRename.IndexHierarchy(root);
            var original = paths;
            Assert.IsNull(Advance(ref paths, Remove("Part[0]")));
            Assert.AreSame(second, paths.Find("Part[0]"));
            Assert.IsNull(paths.Find("Part[1]"));
            Assert.IsNull(Advance(ref paths, Move("Part[0]", "Group[0]")));
            Assert.IsNull(Advance(ref paths, Rename(("Group[0]", "A [0]%"), ("Group[0]/Part[0]/Leaf[0]", "Tip"))));
            Assert.AreSame(group, paths.Find("A%20%5B0%5D%25[0]"));
            Assert.AreSame(second, paths.Find("A%20%5B0%5D%25[0]/Part[0]"));
            Assert.AreSame(leaf, paths.Find("A%20%5B0%5D%25[0]/Part[0]/Tip[0]"));
            Assert.AreSame(first, original.Find("Part[0]"));
            Assert.AreSame(second, original.Find("Part[1]"));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void AddAndMoveRefuseAnExistingOrPreviouslyAddedSiblingWithoutMutating(bool move)
        {
            var root = new Node { name = "Root" };
            var source = Child(root, "Part");
            var group = Child(root, "Group");
            var paths = FbxNodeRename.IndexHierarchy(root);
            Assert.IsNull(Advance(ref paths, Add("Group[0]", "Part")));
            var before = paths.Entries.ToArray();
            var removed = new HashSet<Transform>();
            var placed = new HashSet<Transform>();
            string refusal = FbxNodeRename.SimulateHierarchyStep(paths,
                move ? Move("Part[0]", "Group[0]") : Add("Group[0]", "Part"), removed, placed);
            StringAssert.Contains("two children named 'Part'", refusal);
            CollectionAssert.AreEqual(before, FbxNodeRename.IndexHierarchy(root).Entries);
            Assert.AreSame(root, source.parent);
            Assert.AreEqual(1, group.children.Count);
            Assert.IsEmpty(removed);
            Assert.IsEmpty(placed);
        }

        [Test]
        public void RenameChecksTheFinalBatchBeforeChangingAnyNameAndAllowsASwap()
        {
            var root = new Node { name = "Root" };
            var a = Child(root, "A");
            var b = Child(root, "B");
            var paths = FbxNodeRename.IndexHierarchy(root);
            StringAssert.Contains("two children", Advance(ref paths, Rename(("A[0]", "Free"), ("B[0]", "Free"))));
            Assert.AreEqual("A", a.name, "Even the simulated tree is unchanged on refusal");
            Assert.AreEqual("B", b.name);
            Assert.IsNull(Advance(ref paths, Rename(("A[0]", "B"), ("B[0]", "A"))));
            Assert.AreSame(a, paths.Find("B[0]"));
            Assert.AreSame(b, paths.Find("A[0]"));
        }

        [Test]
        public void ExistingDuplicatesDoNotBlockUnrelatedEditsAndFreedNamesCanBeReused()
        {
            var root = new Node { name = "Root" };
            Child(root, "Part");
            var second = Child(root, "Part");
            var group = Child(root, "Group");
            var paths = FbxNodeRename.IndexHierarchy(root);
            Assert.IsNull(Advance(ref paths, Add("Group[0]", "Part")), "Same name under another parent is allowed");
            Assert.IsNull(Advance(ref paths, Add(".", "part")), "Sibling names are case-sensitive");
            Assert.IsNull(Advance(ref paths, Rename(("Part[1]", "Spare"))));
            Assert.AreSame(second, paths.Find("Spare[0]"));
            Assert.IsNull(Advance(ref paths, Remove("Part[0]")));
            Assert.IsNull(Advance(ref paths, Add(".", "Part")));
            Assert.AreEqual(1, group.children.Count);
            Assert.AreNotSame(second, paths.Find("Part[0]"));
        }

        [TestCase(".", "Group[0]")]
        [TestCase("Group[0]", "Group[0]")]
        [TestCase("Group[0]", "Group[0]/Child[0]")]
        [TestCase("Group[0]", ".")]
        [TestCase("Missing[0]", "Group[0]")]
        [TestCase("Group[0]", "Missing[0]")]
        public void InvalidMovesLeaveTheSimulatedTreeAlone(string path, string parent)
        {
            var root = new Node { name = "Root" };
            var group = Child(root, "Group");
            Child(group, "Child");
            var paths = FbxNodeRename.IndexHierarchy(root);
            var before = paths.Entries.ToArray();
            StringAssert.Contains("cannot move", Advance(ref paths, Move(path, parent)));
            CollectionAssert.AreEqual(before, FbxNodeRename.IndexHierarchy(root).Entries);
        }
    }
}
#endif
