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
        static List<(string name, int parent, bool hasMesh)> CarNodes() => new List<(string, int, bool)>
        {
            ("Car", -1, false), ("Body", 0, true), ("Door", 1, true), ("Wheel", 0, true), ("Wheel", 0, true),
        };

        static PivotHierarchyDraft Car() => new PivotHierarchyDraft(CarNodes());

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
        public void AConflictingMoveTakesATemporaryNameBeforeTheFinalRenames()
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
            string temporary = steps[2].renames.Single().name;
            Assert.AreNotEqual("Wheel", temporary);
            Assert.IsNull(PivotHierarchyDraft.NameProblem(temporary));
            Assert.AreEqual(
                "add empty 'Wheels' under '.'; " +
                "move 'Wheel[0]' under 'Wheels[0]'; " +
                // The second wheel is the first of its name once the first has left.
                $"rename 'Wheel[0]' -> '{temporary}'; " +
                $"move '{temporary}[0]' under 'Wheels[0]'; " +
                $"rename 'Wheels[0]/Wheel[0]' -> 'Wheel_L', 'Wheels[0]/{temporary}[0]' -> 'Wheel_R'",
                Describe(steps));
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            var final = Replay(CarNodes(), steps);
            Assert.IsNotNull(final.Find("Wheels[0]/Wheel_L[0]"));
            Assert.IsNotNull(final.Find("Wheels[0]/Wheel_R[0]"));
            Assert.IsFalse(final.Entries.Any(e => e.node.name == temporary));
#endif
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
            string temporary = steps[0].name;
            Assert.AreNotEqual("Body", temporary);
            Assert.AreNotEqual("Hull", temporary);
            Assert.AreEqual($"add empty '{temporary}' under '.'; rename 'Body[0]' -> 'Hull', '{temporary}[0]' -> 'Body'", Describe(steps));
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            var final = Replay(CarNodes(), steps);
            Assert.IsNotNull(final.Find("Hull[0]/Door[0]"));
            Assert.IsNotNull(final.Find("Body[0]"));
            Assert.IsFalse(final.Entries.Any(e => e.node.name == temporary));
#endif
        }

        [Test]
        public void TemporaryNamesAvoidOriginalAndFinalNamesAndPlansRepeatExactly()
        {
            var original = new List<(string name, int parent, bool hasMesh)>
            {
                ("Root", -1, false), ("Body", 0, false), ("__MeshLabHierarchy_0", 0, false), ("Spare", 0, false)
            };
            var draft = new PivotHierarchyDraft(original);
            Assert.IsNull(draft.Rename(1, "Hull"));
            Assert.IsNull(draft.Rename(3, "__MeshLabHierarchy_1"));
            draft.AddEmpty(0, "Body");
            var steps = draft.Steps(out string refusal);
            Assert.IsNull(refusal);
            string temporary = steps[0].name;
            Assert.IsFalse(original.Any(n => n.name == temporary), "original names are reserved even if renamed later");
            Assert.IsFalse(draft.Walk().Any(n => n.item.name == temporary), "final names are reserved before any step");
            Assert.AreEqual(Describe(steps), Describe(draft.Steps(out refusal)), "preflight and commit must sign identical steps");
            Assert.IsNull(refusal);
            Assert.AreEqual("Body", draft.Items[draft.Items.Count - 1].name, "planning does not rename the draft");
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            var final = Replay(original, steps);
            Assert.IsNotNull(final.Find("__MeshLabHierarchy_0[0]"));
            Assert.IsNotNull(final.Find("__MeshLabHierarchy_1[0]"));
            Assert.IsNotNull(final.Find("Body[0]"));
            Assert.IsFalse(final.Entries.Any(e => e.node.name == temporary));
#endif
        }

        [Test]
        public void ANewEmptyTakesADeletedNodesNameOnlyAfterRemoval()
        {
            var draft = Car();
            Assert.IsNull(draft.Delete(1, false));
            draft.AddEmpty(0, "Body");
            var steps = draft.Steps(out string refusal);
            Assert.IsNull(refusal);
            string temporary = steps[0].name;
            Assert.AreNotEqual("Body", temporary);
            Assert.AreEqual($"add empty '{temporary}' under '.'; remove 'Body[0]'; rename '{temporary}[0]' -> 'Body'", Describe(steps));
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            var final = Replay(CarNodes(), steps);
            Assert.IsNotNull(final.Find("Body[0]"));
            Assert.IsNull(final.Find("Body[0]/Door[0]"));
            Assert.IsFalse(final.Entries.Any(e => e.node.name == temporary));
#endif
        }

        [Test]
        public void ATemporaryEmptyKeepsPathsForItsNewChildAndAMovedNode()
        {
            var draft = Car();
            Assert.IsNull(draft.Rename(1, "Hull"));
            int body = draft.AddEmpty(0, "Body");
            int pocket = draft.AddEmpty(body, "Pocket");
            Assert.IsNull(draft.Move(2, pocket));
            var steps = draft.Steps(out string refusal);
            Assert.IsNull(refusal);
            string temporary = steps[0].name;
            Assert.AreNotEqual("Body", temporary);
            Assert.AreEqual(temporary + "[0]", steps[1].parentPath);
            Assert.AreEqual(temporary + "[0]/Pocket[0]", steps[2].parentPath);
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            var final = Replay(CarNodes(), steps);
            Assert.IsNotNull(final.Find("Hull[0]"));
            Assert.IsNotNull(final.Find("Body[0]/Pocket[0]/Door[0]"));
            Assert.IsFalse(final.Entries.Any(e => e.node.name == temporary));
#endif
        }

        [Test]
        public void AMovedNodeGetsItsOriginalNameBackWhenDestinationRenameFreesIt()
        {
            var original = new List<(string name, int parent, bool hasMesh)>
            {
                ("Root", -1, false), ("Left", 0, false), ("Item", 1, false),
                ("Right", 0, false), ("Item", 3, false)
            };
            var draft = new PivotHierarchyDraft(original);
            Assert.IsNull(draft.Rename(4, "Other"));
            Assert.IsNull(draft.Move(2, 3));
            var steps = draft.Steps(out string refusal);
            Assert.IsNull(refusal);
            string temporary = steps[0].renames.Single().name;
            Assert.AreEqual("Left[0]/Item[0]", steps[0].renames.Single().path);
            Assert.AreEqual("Left[0]/" + temporary + "[0]", steps[1].path);
            CollectionAssert.Contains(steps[steps.Count - 1].renames, ("Right[0]/" + temporary + "[0]", "Item"));
            Assert.IsFalse(draft.IsRenamed(draft.Items[2]), "this moved node has its original final name");
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            var final = Replay(original, steps);
            Assert.IsNotNull(final.Find("Right[0]/Other[0]"));
            Assert.IsNotNull(final.Find("Right[0]/Item[0]"));
            Assert.IsNull(final.Find("Left[0]/Item[0]"));
            Assert.IsFalse(final.Entries.Any(e => e.node.name == temporary));
#endif
        }

        [Test]
        public void AConflictingEmptyAddedThenDeletedProducesNoTemporaryStep()
        {
            var draft = Car();
            Assert.IsNull(draft.Rename(1, "Hull"));
            int added = draft.AddEmpty(0, "Body");
            Assert.IsNull(draft.Delete(added, false));
            Assert.AreEqual("rename 'Body[0]' -> 'Hull'", Describe(draft.Steps(out string refusal)));
            Assert.IsNull(refusal);
            Assert.IsNull(draft.Rename(1, "Body"));
            Assert.IsEmpty(draft.Steps(out refusal), "the added node was never in the source file");
            Assert.IsNull(refusal);
        }

        [Test]
        public void AThreeEditDraftWithoutNameConflictsStillHasThreeSteps()
        {
            var draft = Car();
            int group = draft.AddEmpty(0, "Group");
            Assert.IsNull(draft.Move(1, group));
            Assert.IsNull(draft.Delete(3, false));
            var steps = draft.Steps(out string refusal);
            Assert.IsNull(refusal);
            Assert.AreEqual(3, steps.Count);
            Assert.AreEqual("add empty 'Group' under '.'; move 'Body[0]' under 'Group[0]'; remove 'Wheel[0]'", Describe(steps));
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            var final = Replay(CarNodes(), steps);
            Assert.IsNotNull(final.Find("Group[0]/Body[0]/Door[0]"));
            Assert.IsNotNull(final.Find("Wheel[0]"));
            Assert.IsNull(final.Find("Wheel[1]"));
#endif
        }

#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
        static FbxNodeRename.HierarchyPaths<FbxNodeRename.HierarchyNode> Replay(
            IReadOnlyList<(string name, int parent, bool hasMesh)> original, IEnumerable<PivotHierarchyDraft.Step> steps)
        {
            var nodes = original.Select(n => new FbxNodeRename.HierarchyNode { name = n.name }).ToArray();
            for (int i = 1; i < nodes.Length; i++)
            {
                nodes[i].parent = nodes[original[i].parent];
                nodes[i].parent.children.Add(nodes[i]);
            }
            var paths = FbxNodeRename.IndexHierarchy(nodes[0]);
            var removed = new HashSet<UnityEngine.Transform>();
            var placed = new HashSet<UnityEngine.Transform>();
            foreach (var step in steps)
            {
                Assert.IsNull(FbxNodeRename.SimulateHierarchyStep(paths, step, removed, placed), step.ToString());
                paths = FbxNodeRename.IndexHierarchy(paths.Root);
            }
            return paths;
        }
#endif

        [Test]
        public void ADeletedNodeLeavesWithItsChildrenInOneStep()
        {
            var draft = Car();
            Assert.IsNull(draft.Delete(1, false));
            Assert.AreEqual(2, draft.DeletedCount, "Body and Door");
            Assert.AreEqual("Car,Wheel,Wheel", string.Join(",", draft.Walk().Select(w => w.item.name)));
            Assert.AreEqual("remove 'Body[0]'", Describe(draft.Steps(out string refusal)));
            Assert.IsNull(refusal);
            StringAssert.Contains("root", draft.Delete(0, false));
        }

        [Test]
        public void ANodeDeletedKeepingItsChildrenHandsThemToItsParentFirst()
        {
            var draft = Car();
            Assert.IsNull(draft.Delete(1, true));
            Assert.AreEqual(0, draft.Items[2].parent, "Door goes up to the root");
            Assert.AreEqual(2, draft.Items[0].children[draft.Items[0].children.Count - 1],
                "after the root's own children, where the move puts it in the file");
            Assert.AreEqual(1, draft.DeletedCount);
            Assert.AreEqual("move 'Body[0]/Door[0]' under '.'; remove 'Body[0]'", Describe(draft.Steps(out _)));

            var clash = Car();
            Assert.IsNull(clash.Rename(2, "Wheel"));
            StringAssert.Contains("has a child named 'Wheel'", clash.Delete(1, true));
        }

        // Two children of one name, which the model may hold, cannot be handed to a parent together: the file would hold
        // two of that name under it, and Apply would refuse the whole draft. The delete says so before changing anything.
        [Test]
        public void ANodeWithTwoChildrenOfOneNameIsNotDeletedKeepingThem()
        {
            var draft = new PivotHierarchyDraft(new List<(string, int, bool)>
            {
                ("Car", -1, false), ("Axle", 0, false), ("Pin", 1, true), ("Pin", 1, true),
            });
            StringAssert.Contains("two children named 'Pin'", draft.Delete(1, true));
            Assert.IsFalse(draft.Changed, "nothing changed");
            Assert.IsNull(draft.Rename(3, "Pin_R"));
            Assert.IsNull(draft.Delete(1, true), "with distinct names the children go up");
            Assert.IsNotEmpty(draft.Steps(out string refusal));
            Assert.IsNull(refusal);
        }

        [Test]
        public void TheRenamesAfterARemovalNameTheNodesAsTheRemovalLeavesThem()
        {
            var draft = Car();
            Assert.IsNull(draft.Delete(3, false));
            Assert.IsNull(draft.Rename(4, "Wheel_R"));
            // The second wheel is the first of its name once the first has left the file.
            Assert.AreEqual("remove 'Wheel[0]'; rename 'Wheel[0]' -> 'Wheel_R'", Describe(draft.Steps(out _)));

            var empty = Car();
            int group = empty.AddEmpty(0, "Group");
            Assert.IsNull(empty.Move(2, group));
            Assert.IsNull(empty.Delete(group, false));
            Assert.AreEqual("move 'Body[0]/Door[0]' under '.'", Describe(empty.Steps(out _)),
                "a new empty deleted is never added, and the model's node put into it stays in the file");
        }

        [Test]
        public void ADeletedNodeComesBackWithWhatHungBelowIt()
        {
            var draft = Car();
            Assert.IsNull(draft.Rename(2, "Door_L"));
            Assert.IsNull(draft.Delete(1, false));
            var deleted = draft.Deleted();
            Assert.AreEqual(1, deleted.Count, "Body alone is listed: Door comes back with it");
            Assert.AreEqual("Body", deleted[0].item.name);
            Assert.AreEqual(2, deleted[0].count);
            StringAssert.Contains("restore that one", draft.Restore(2));
            Assert.IsNull(draft.Restore(1));
            Assert.AreEqual("Car,Body,Door_L,Wheel,Wheel", string.Join(",", draft.Walk().Select(w => w.item.name)), "where it stood, the new name kept");
            Assert.AreEqual(0, draft.DeletedCount);
            Assert.AreEqual("rename 'Body[0]/Door[0]' -> 'Door_L'", Describe(draft.Steps(out _)));
            StringAssert.Contains("no such deleted node", draft.Restore(1));
        }

        [Test]
        public void ANodeMovedOutBeforeTheDeleteStaysWhereItIsWhenTheParentComesBack()
        {
            var draft = Car();
            Assert.IsNull(draft.Move(2, 0));
            Assert.IsNull(draft.Delete(1, false));
            Assert.AreEqual(1, draft.Deleted()[0].count);
            Assert.IsNull(draft.Restore(1));
            Assert.AreEqual(0, draft.Items[2].parent);
            Assert.AreEqual("move 'Body[0]/Door[0]' under '.'", Describe(draft.Steps(out _)));
        }

        [Test]
        public void EachTopmostDeletedNodeIsListedWithAsManyAsItsRestoreBringsBack()
        {
            var random = new System.Random(7);
            for (int round = 0; round < 40; round++)
            {
                var nodes = new List<(string name, int parent, bool hasMesh)> { ("Root", -1, false) };
                for (int i = 1; i < 60; i++) nodes.Add(("Node" + i, random.Next(System.Math.Max(0, i - 8), i), true));
                var draft = new PivotHierarchyDraft(nodes);
                for (int edit = 0; edit < 12; edit++)
                {
                    int id = random.Next(1, nodes.Count);
                    if (edit % 3 == 0) draft.Move(id, random.Next(nodes.Count));
                    else draft.Delete(id, edit % 3 == 1);
                }
                var deleted = draft.Deleted();
                Assert.AreEqual(draft.DeletedCount, deleted.Sum(d => d.count), "each deleted node comes back with one of them");
                CollectionAssert.IsOrdered(deleted.Select(d => d.item.id).ToList());
                foreach (var (item, count) in deleted)
                {
                    int before = draft.DeletedCount;
                    Assert.IsNull(draft.Restore(item.id));
                    Assert.AreEqual(count, before - draft.DeletedCount, item.name);
                }
                Assert.AreEqual(0, draft.DeletedCount);
            }
        }

        [Test]
        public void ANameTakenMeanwhileStopsTheRestoreButTheModelsOwnTwinsDoNot()
        {
            var draft = Car();
            Assert.IsNull(draft.Delete(3, false));
            Assert.IsNull(draft.Restore(3), "the file holds two wheels of one name");
            Assert.IsFalse(draft.Changed);

            Assert.IsNull(draft.Delete(1, false));
            draft.AddEmpty(0, "Body");
            StringAssert.Contains("has a child named 'Body' already", draft.Restore(1));
            Assert.AreEqual(2, draft.DeletedCount, "nothing came back");
        }

        [Test]
        public void ASavedDraftIsTheSameDraftAgain()
        {
            var draft = Car();
            int group = draft.AddEmpty(0, "Wheels");
            draft.Remove(draft.AddEmpty(0));
            Assert.IsNull(draft.Rename(3, "Wheel_L"));
            Assert.IsNull(draft.Move(3, group));
            Assert.IsNull(draft.Delete(2, false));
            string json = UnityEngine.JsonUtility.ToJson(draft.Save());
            var again = PivotHierarchyDraft.Load(CarNodes(), UnityEngine.JsonUtility.FromJson<PivotHierarchyDraft.Saved>(json));
            Assert.IsNotNull(again);
            Assert.AreEqual(draft.ChangeCount, again.ChangeCount);
            Assert.AreEqual(Describe(draft.Steps(out _)), Describe(again.Steps(out _)));
            Assert.AreEqual(draft.Items.Count, again.Items.Count, "the ids stand");
            Assert.IsNull(again.Restore(2));
            Assert.IsNull(again.Remove(group));
        }

        [Test]
        public void ADraftOfAnotherTreeIsNotLoaded()
        {
            var draft = Car();
            Assert.IsNull(draft.Rename(1, "Hull"));
            var saved = draft.Save();
            Assert.IsNull(PivotHierarchyDraft.Load(CarNodes(), null));
            var larger = CarNodes();
            larger.Add(("Spare", 0, true));
            Assert.IsNull(PivotHierarchyDraft.Load(larger, saved));
            saved.order[1] = 0;
            Assert.IsNull(PivotHierarchyDraft.Load(CarNodes(), saved), "a node twice in the tree");
        }
    }
}
