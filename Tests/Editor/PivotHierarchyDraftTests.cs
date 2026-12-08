// PivotHierarchyDraftTests.cs — the Pivot tab's hierarchy edits as a draft and the steps that write them:
// each step names its nodes by their paths in the file as the steps before it leave it.
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;

namespace SashaRX.UnityMeshLab.Tests
{
    public class PivotHierarchyDraftTests
    {
        // Root
        //   Body (mesh)
        //     Door (mesh)
        //   Wheel (mesh)
        //   Wheel (mesh)
        static PivotHierarchyDraft Car() => new PivotHierarchyDraft(new List<(string, int, bool)>
        {
            ("Car", -1, false), ("Body", 0, true), ("Door", 1, true), ("Wheel", 0, true), ("Wheel", 0, true),
        });

        static string Describe(List<PivotHierarchyDraft.Step> steps) => string.Join("; ", steps.Select(s => s.ToString()));

        [Test]
        public void AnUneditedDraftHasNoSteps()
        {
            var draft = Car();
            Assert.IsFalse(draft.Changed);
            Assert.IsEmpty(draft.Steps(out string refusal));
            Assert.IsNull(refusal);
        }

        [Test]
        public void EmptiesComeFirstThenMovesThenTheRenamesInOneStep()
        {
            var draft = Car();
            int wheels = draft.AddEmpty(0, "Wheels");
            StringAssert.Contains("has a child named 'Wheel'", draft.Move(3, wheels) ?? draft.Move(4, wheels),
                "two children of one name cannot end under one parent");
            Assert.IsNull(draft.Rename(3, "Wheel_L"));
            Assert.IsNull(draft.Rename(4, "Wheel_R"));
            Assert.IsNull(draft.Move(4, wheels));
            Assert.AreEqual(3, draft.ChangeCount, "the empty node and the two wheels, each moved and renamed, counted once");

            var steps = draft.Steps(out string refusal);
            Assert.IsNull(refusal);
            Assert.AreEqual(
                "add empty 'Wheels' under '.'; " +
                "move 'Wheel[0]' under 'Wheels[0]'; " +
                // The second wheel is the first of its name once the first has left.
                "move 'Wheel[0]' under 'Wheels[0]'; " +
                "rename 'Wheels[0]/Wheel[0]' -> 'Wheel_L', 'Wheels[0]/Wheel[1]' -> 'Wheel_R'",
                Describe(steps));
        }

        [Test]
        public void AParentMovedBelowItsOldChildMovesInTreeOrder()
        {
            var draft = Car();
            Assert.IsNull(draft.Move(2, 0), "Door to the top");
            Assert.IsNull(draft.Move(1, 2), "Body under Door");
            var steps = draft.Steps(out string refusal);
            Assert.IsNull(refusal);
            Assert.AreEqual("move 'Body[0]/Door[0]' under '.'; move 'Body[0]' under 'Door[0]'", Describe(steps));
        }

        [Test]
        public void AMoveUnderItsOwnChildAndAClashingNameAreRefused()
        {
            var draft = Car();
            StringAssert.Contains("which is below it", draft.Move(1, 2));
            StringAssert.Contains("has a child named 'Body'", draft.Rename(3, "Body"));
            StringAssert.Contains("root", draft.Rename(0, "Truck"));
            StringAssert.Contains("cannot be empty", draft.Rename(2, ""));
            StringAssert.Contains("'/'", draft.Rename(2, "a/b"));
            Assert.IsFalse(draft.Changed);
        }

        [Test]
        public void ARemovedEmptyGivesItsChildrenBack()
        {
            var draft = Car();
            int group = draft.AddEmpty(1);
            Assert.AreEqual("Empty", draft.Items[group].name);
            Assert.AreEqual("Empty 1", draft.Items[draft.AddEmpty(1)].name, "a second empty takes a free name");
            Assert.IsNull(draft.Move(2, group));
            Assert.IsNull(draft.Remove(group));
            Assert.AreEqual(1, draft.Items[2].parent);
            StringAssert.Contains("only a new empty node", draft.Remove(2));
            Assert.IsTrue(draft.Walk().All(w => w.item.id != group));

            var undone = Car();
            undone.Remove(undone.AddEmpty(0));
            Assert.IsFalse(undone.Changed, "an empty node taken back leaves the draft unedited");
            Assert.AreEqual(0, undone.ChangeCount);
        }

        [Test]
        public void AnEmptyTakingANameTheRenamesFreeComesLastUnderItsParent()
        {
            var draft = Car();
            Assert.IsNull(draft.Rename(1, "Hull"));
            int added = draft.AddEmpty(0, "Body");
            Assert.AreEqual("Body", draft.Items[added].name);
            var steps = draft.Steps(out string refusal);
            Assert.IsNull(refusal);
            // The new node is the second 'Body' in the file until the rename: the old one keeps ordinal 0.
            Assert.AreEqual("add empty 'Body' under '.'; rename 'Body[0]' -> 'Hull'", Describe(steps));
        }
    }
}
