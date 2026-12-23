// PivotDraftStoreTests.cs — reStruct's tree edits kept per FBX: another model shown between leaves them, a tree that
// changed meanwhile drops them and says how many.
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;

namespace SashaRX.UnityMeshLab.Tests
{
    public class PivotDraftStoreTests
    {
        const string Door = "Assets/__DraftStore_Door.fbx", Chair = "Assets/__DraftStore_Chair.fbx";

        static readonly List<(string name, int parent, bool hasMesh)> Nodes = new List<(string, int, bool)>
        {
            ("Door", -1, false), ("Frame", 0, true), ("Leaf", 0, true),
        };

        static string Tree(IEnumerable<(string name, int parent, bool hasMesh)> nodes) => PivotDraftStore.Signature(nodes.Select(n => (n.name, n.parent)));

        [SetUp]
        [TearDown]
        public void Clean()
        {
            PivotDraftStore.Forget(Door);
            PivotDraftStore.Forget(Chair);
        }

        static PivotHierarchyDraft Edited()
        {
            var draft = new PivotHierarchyDraft(Nodes);
            Assert.IsNull(draft.Rename(2, "Leaf_L"));
            return draft;
        }

        [Test]
        public void TheEditsOfAModelComeBackAfterAnotherModel()
        {
            PivotDraftStore.Keep(Door, Tree(Nodes), 7, Edited());
            Assert.IsNull(PivotDraftStore.Take(Chair, Tree(Nodes), Nodes, out int dropped), "another model has none");
            Assert.AreEqual(0, dropped);
            var waiting = PivotDraftStore.Waiting(Chair).Single(k => k.path == Door);
            Assert.AreEqual(1, waiting.changes);
            Assert.AreEqual(7, waiting.instance);
            Assert.IsFalse(PivotDraftStore.Waiting(Door).Any(k => k.path == Door), "the model shown does not wait");

            var again = PivotDraftStore.Take(Door, Tree(Nodes), Nodes, out dropped);
            Assert.AreEqual("Leaf_L", again.Items[2].name);
            Assert.AreEqual(0, dropped);
            Assert.IsNotNull(PivotDraftStore.Take(Door, Tree(Nodes), Nodes, out _), "they stay kept until written or reverted");
        }

        [Test]
        public void ATreeThatChangedDropsTheEditsAndSaysHowMany()
        {
            PivotDraftStore.Keep(Door, Tree(Nodes), 0, Edited());
            var now = new List<(string, int, bool)>(Nodes) { ("Handle", 2, true) };
            Assert.IsNull(PivotDraftStore.Take(Door, Tree(now), now, out int dropped));
            Assert.AreEqual(1, dropped);
            Assert.IsNull(PivotDraftStore.Take(Door, Tree(Nodes), Nodes, out dropped));
            Assert.AreEqual(0, dropped, "said once");
        }

        [Test]
        public void ADraftWithNothingEditedIsNotKept()
        {
            PivotDraftStore.Keep(Door, Tree(Nodes), 0, Edited());
            PivotDraftStore.Keep(Door, Tree(Nodes), 0, new PivotHierarchyDraft(Nodes));
            Assert.IsFalse(PivotDraftStore.Waiting(null).Any(k => k.path == Door));
        }
    }
}
