// PivotToolTreeTests.cs — reStruct's tree as the tab edits it: several rows at once, an edit taken back, and the edits of a
// model kept while another is shown.
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public class PivotToolTreeTests
    {
        const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        const string ModelA = "Assets/__PivotTree_A.fbx", ModelB = "Assets/__PivotTree_B.fbx";

        [SetUp, TearDown]
        public void NothingKept()
        {
            PivotDraftStore.Forget(ModelA);
            PivotDraftStore.Forget(ModelB);
        }

        static T Get<T>(PivotTool tool, string field) => (T)typeof(PivotTool).GetField(field, Private).GetValue(tool);
        static void Set(PivotTool tool, string field, object value) => typeof(PivotTool).GetField(field, Private).SetValue(tool, value);

        static object Call(PivotTool tool, string method, params object[] arguments)
            => typeof(PivotTool).GetMethods(Private).Single(m => m.Name == method && m.GetParameters().Length == arguments.Length).Invoke(tool, arguments);

        static PivotHierarchyDraft Draft(PivotTool tool) => Get<PivotHierarchyDraft>(tool, "draft");

        // Root ─ Holder ─ Pin, Root ─ Box.
        static PivotTarget Model(string path, string last = "Box")
        {
            var target = new PivotTarget { fbxPath = path };
            target.nodes.Add(new PivotNode { name = "Root", parent = -1 });
            target.nodes.Add(new PivotNode { name = "Holder", parent = 0 });
            target.nodes.Add(new PivotNode { name = "Pin", parent = 1, hasMesh = true });
            target.nodes.Add(new PivotNode { name = last, parent = 0, hasMesh = true });
            return target;
        }

        static void Show(PivotTool tool, PivotTarget target)
        {
            Set(tool, "target", target);
            Call(tool, "ReadDraft");
        }

        static void Pick(PivotTool tool, params int[] rows)
        {
            var picked = Get<HashSet<int>>(tool, "picked");
            picked.Clear();
            picked.UnionWith(rows);
            Set(tool, "selectedItem", rows[rows.Length - 1]);
        }

        [Test]
        public void ADeletionTakesEveryPickedRowAndUndoEditBringsThemBack()
        {
            var tool = new PivotTool();
            Show(tool, Model(ModelA));
            Pick(tool, 1, 2, 3);
            CollectionAssert.AreEqual(new[] { 1, 3 }, (List<int>)Call(tool, "TopPicked"), "Pin goes with Holder, which stands over it");
            Call(tool, "DeletePicked", false);
            Assert.AreEqual(3, Draft(tool).DeletedCount);
            Assert.AreEqual(0, Get<int>(tool, "selectedItem"), "the row over the deleted ones is picked next");

            Call(tool, "UndoEdit");
            Assert.IsFalse(Draft(tool).Changed, "one edit, however many rows it took");
            Assert.IsEmpty(PivotDraftStore.Waiting(null).Where(k => k.path == ModelA), "nothing is left to write");
        }

        [Test]
        public void DeletingANewGroupWithANodeSaysOnlyWhatLeavesTheFile()
        {
            var tool = new PivotTool();
            Show(tool, Model(ModelA));
            int group = Draft(tool).AddEmpty(0, "Group");
            Assert.IsNull(Draft(tool).Move(2, group));
            Pick(tool, 3, group);
            Call(tool, "DeletePicked", false);

            Assert.AreEqual(1, Draft(tool).DeletedCount, "Box alone was in the file and leaves it");
            Assert.AreEqual(0, Draft(tool).Items[2].parent, "Pin went back up to where the group stood");
            string said = Get<string>(tool, "resultLine");
            StringAssert.Contains("'Box' leaves the FBX", said);
            StringAssert.Contains("The new empty node 'Group' is gone; the model's nodes in it went back up", said);
            StringAssert.DoesNotContain("below", said);
        }

        [Test]
        public void DeletingAParentSaysHowManyGoWithIt()
        {
            var tool = new PivotTool();
            Show(tool, Model(ModelA));
            Pick(tool, 1);
            Call(tool, "DeletePicked", false);
            StringAssert.Contains("'Holder' and 1 node below leave the FBX", Get<string>(tool, "resultLine"));
            Assert.AreEqual(UiState.NotRun, Get<UiState>(tool, "resultState"), "an edit done as asked is no warning");
        }

        [Test]
        public void AButtonThatPlacesThePivotWhereItStands_SaysSo()
        {
            var tool = new PivotTool();
            Show(tool, Model(ModelA));
            Call(tool, "PressPlace", Vector3.zero);
            Assert.AreEqual("The pivot stands there already.", Get<string>(tool, "resultLine"));
            Assert.AreEqual(UiState.NotRun, Get<UiState>(tool, "resultState"));
            Call(tool, "PressPlace", new Vector3(0, 2, 0));
            Assert.IsNull(Get<string>(tool, "resultLine"), "a pivot that moved needs no word: the mark shows it");

            Call(tool, "PressPlace", Vector3.zero);
            Call(tool, "UseBox");
            Assert.IsNull(Get<string>(tool, "resultLine"), "it was said of the box before");
            Call(tool, "PressPlace", Vector3.zero);
            Call(tool, "ShowPart", PivotTool.Part.Tree);
            Assert.IsNull(Get<string>(tool, "resultLine"), "it is not carried into another part");
        }

        [Test]
        public void ARenameOpensWhatHidesItsRow()
        {
            const string fold = "reStruct.Model";
            bool open = UiFolds.Get(fold, true);
            try
            {
                var tool = new PivotTool();
                Show(tool, Model(ModelA));
                UiFolds.Set(fold, false);
                Get<HashSet<int>>(tool, "folded").Add(1);

                Call(tool, "StartRenaming", 2);
                Assert.IsTrue(UiFolds.Get(fold, true), "the tree's box is open");
                Assert.IsEmpty(Get<HashSet<int>>(tool, "folded"), "Holder, over Pin, is unfolded");
                Assert.AreEqual(2, Get<int>(tool, "revealItem"), "the tree scrolls to the row");

                Set(tool, "renameText", "Bolt");
                Call(tool, "StartRenaming", 2);
                Assert.AreEqual("Bolt", Get<string>(tool, "renameText"), "a second Rename of the same node keeps what is typed");
            }
            finally { UiFolds.Set(fold, open); }
        }

        [Test]
        public void ANameBeingTypedIsAnEditAndARefusedOneIsRemembered()
        {
            const string fold = "reStruct.Model", nothing = "Edit the tree first";
            bool open = UiFolds.Get(fold, true);
            try
            {
                var tool = new PivotTool();
                Show(tool, Model(ModelA));
                Call(tool, "StartRenaming", 3);
                StringAssert.StartsWith(nothing, (string)Call(tool, "HierarchyBlockedBy"), "the name is as it was");
                Set(tool, "renameText", "Holder");
                StringAssert.DoesNotStartWith(nothing, (string)Call(tool, "HierarchyBlockedBy") ?? "");

                Call(tool, "EndRenaming", true);
                StringAssert.DoesNotStartWith(nothing, (string)Call(tool, "HierarchyBlockedBy") ?? "", "ended, and its edit is on the way");
                UiLater.Tick();
                Assert.AreEqual("Box", Draft(tool).Items[3].name, "the root has a Holder already");
                Assert.IsTrue(Get<bool>(tool, "nameRefused"), "Apply pressed by the same click must not write without the name");

                Call(tool, "StartRenaming", 3);
                Set(tool, "renameText", "Crate");
                Call(tool, "EndRenaming", true);
                UiLater.Tick();
                Assert.AreEqual("Crate", Draft(tool).Items[3].name);
                Assert.IsFalse(Get<bool>(tool, "nameRefused"));
            }
            finally { UiFolds.Set(fold, open); }
        }

        [Test]
        public void AClickThatEndsARenameReachesTheButtonItIsOn()
        {
            const string fold = "reStruct.Model";
            bool open = UiFolds.Get(fold, true);
            var window = ScriptableObject.CreateInstance<TexturePackingDropTestWindow>();
            try
            {
                var tool = new PivotTool();
                Show(tool, Model(ModelA));
                int pressed = 0;
                window.HandleEvent = () =>
                {
                    if (Get<int>(tool, "renaming") == 3) Call(tool, "DrawRenameField", new Rect(0, 0, 300, 20));
                    if (GUI.Button(new Rect(0, 60, 300, 200), "Revert")) pressed++;
                    EditorGUI.TextField(new Rect(0, 300, 300, 20), "another field of the tab");
                };
                window.wantsMouseMove = true;
                window.ShowUtility();

                // The field comes into a window that was drawn without it, as Rename and Create Empty open it.
                Send(window, EventType.MouseMove);
                Call(tool, "StartRenaming", 3);
                Set(tool, "renameText", "Crate");
                Send(window, EventType.MouseMove);
                Send(window, EventType.MouseDown);
                Assert.AreEqual(3, Get<int>(tool, "renaming"), "the field stands while the button is held: without it the controls after it are numbered anew");
                UiLater.Tick();
                Assert.AreEqual("Crate", Draft(tool).Items[3].name, "the name is taken before the button does its work");
                Send(window, EventType.MouseUp);
                Assert.AreEqual(1, pressed);
                Assert.AreEqual(-1, Get<int>(tool, "renaming"), "and goes once it is up");
            }
            finally
            {
                window.Close();
                UiFolds.Set(fold, open);
            }
        }

        static void Send(TexturePackingDropTestWindow window, EventType type)
        {
            window.SendEvent(new Event { type = type, mousePosition = new Vector2(100, 160), button = 0, clickCount = type == EventType.MouseMove ? 0 : 1 });
            Assert.IsNull(window.Failure);
        }

        [Test]
        public void ARenameScrolledOutOfViewWhileTheButtonIsHeldIsLetGo()
        {
            const string fold = "reStruct.Model";
            bool open = UiFolds.Get(fold, true), inView = true;
            var window = ScriptableObject.CreateInstance<TexturePackingDropTestWindow>();
            try
            {
                var tool = new PivotTool();
                Show(tool, Model(ModelA));
                window.HandleEvent = () =>
                {
                    Set(tool, "renameDrawn", false);
                    if (inView && Get<int>(tool, "renaming") == 3) Call(tool, "DrawRenameField", new Rect(0, 0, 300, 20));
                    Call(tool, "PressedAnywhere");
                };
                window.wantsMouseMove = true;
                window.ShowUtility();
                Call(tool, "StartRenaming", 3);
                Set(tool, "renameText", "Crate");
                Send(window, EventType.MouseMove);
                Send(window, EventType.MouseDown);
                Assert.AreEqual(3, Get<int>(tool, "renaming"));
                inView = false;
                Send(window, EventType.MouseUp);
                Assert.AreEqual(-1, Get<int>(tool, "renaming"), "the tree hears no key while a rename is open");
                UiLater.Tick();
                Assert.AreEqual("Crate", Draft(tool).Items[3].name);
            }
            finally
            {
                window.Close();
                UiFolds.Set(fold, open);
            }
        }

        [Test]
        public void ThePickedNodeIsFoundByItsObjectWhereverTheTreePutsIt()
        {
            var box = new GameObject("Box");
            var other = new GameObject("Group");
            try
            {
                var tool = new PivotTool();
                var target = Model(ModelA);
                // A group written before it: Box stands one place further on, under it.
                target.nodes.Insert(3, new PivotNode { name = "Group", path = "Group", parent = 0, shownAt = other.transform });
                target.nodes[4].parent = 3;
                target.nodes[4].path = "Group/Box";
                target.nodes[4].shownAt = box.transform;
                Set(tool, "target", target);

                int node = (int)Call(tool, "NodeOf", null, "Box", box.transform);
                Assert.AreEqual(4, node);
                Assert.IsTrue(PivotTool.IsStill(target, node, 3, box.transform), "the pivot placed on it stays");
                Assert.IsFalse(PivotTool.IsStill(target, 3, 3, box.transform), "its old place holds another node");
                Assert.IsTrue(PivotTool.IsStill(target, 1, 1, null), "a node the instance has no object of goes by its place");
            }
            finally
            {
                Object.DestroyImmediate(box);
                Object.DestroyImmediate(other);
            }
        }

        [Test]
        public void WithNothingSelectedThePickedNodeStaysAndThePivotPlacedOnIt()
        {
            var tool = new PivotTool();
            var target = Model(ModelA);
            target.nodes[3].name = target.nodes[2].name = "Pin";
            target.nodes[3].path = target.nodes[2].path = "Pin";
            Set(tool, "target", target);
            Set(tool, "edited", 3);
            Set(tool, "pivot", new Vector3(1, 2, 3));

            Call(tool, "PickSelected", new object[] { null });
            Assert.AreEqual(3, Get<int>(tool, "edited"), "its namesake is another node");
            Assert.AreEqual(new Vector3(1, 2, 3), Get<Vector3>(tool, "pivot"));
        }

        [Test]
        public void TheEditsOfAModelWaitWhileAnotherIsShown()
        {
            var tool = new PivotTool();
            Show(tool, Model(ModelA));
            Pick(tool, 3);
            Call(tool, "DeletePicked", false);

            Show(tool, Model(ModelB));
            Assert.IsFalse(Draft(tool).Changed, "the other model has no edits");
            var waiting = PivotDraftStore.Waiting(ModelB).Single(k => k.path == ModelA);
            Assert.AreEqual(1, waiting.changes);

            Show(tool, Model(ModelA));
            Assert.AreEqual(1, Draft(tool).DeletedCount, "back at the first model its edit is there again");
        }

        [Test]
        public void UndoEditGoesOnWhereItWasAfterAnotherModel()
        {
            var tool = new PivotTool();
            Show(tool, Model(ModelA));
            foreach (int id in new[] { 3, 2 })
            {
                Pick(tool, id);
                Call(tool, "DeletePicked", false);
            }
            Assert.AreEqual(2, Draft(tool).DeletedCount);

            Show(tool, Model(ModelB));
            Call(tool, "UndoEdit");
            Assert.IsFalse(Draft(tool).Changed, "the other model has no edit to take back");

            Show(tool, Model(ModelA));
            Call(tool, "UndoEdit");
            Assert.AreEqual(1, Draft(tool).DeletedCount, "the last edit alone is taken back");
            Assert.IsTrue(Draft(tool).Items[3].deleted);
            Call(tool, "UndoEdit");
            Assert.IsFalse(Draft(tool).Changed);
        }

        [Test]
        public void ARevertCanBeTakenBackAfterAnotherModel()
        {
            var tool = new PivotTool();
            Show(tool, Model(ModelA));
            Pick(tool, 3);
            Call(tool, "DeletePicked", false);
            Call(tool, "Revert");

            Show(tool, Model(ModelB));
            Assert.IsEmpty(PivotDraftStore.Waiting(ModelB).Where(k => k.path == ModelA), "a tree put back as it was has nothing to write");
            Show(tool, Model(ModelA));
            Assert.IsFalse(Draft(tool).Changed);
            Call(tool, "UndoEdit");
            Assert.AreEqual(1, Draft(tool).DeletedCount, "Undo Edit brings the edits back, as Revert says");
        }

        [Test]
        public void EditsOfATreeThatIsAnotherOneNowAreDroppedAndSaid()
        {
            var tool = new PivotTool();
            Show(tool, Model(ModelA));
            Pick(tool, 3);
            Call(tool, "DeletePicked", false);

            Show(tool, Model(ModelA, last: "Crate"));
            Assert.IsFalse(Draft(tool).Changed);
            StringAssert.Contains("no longer fit", Get<string>(tool, "resultLine"));
        }

        [Test]
        public void ALevelsPivotSaysThatItsOtherLevelsKeepTheirs()
        {
            var nodes = new List<PivotNode>
            {
                new PivotNode { name = "Root", parent = -1 },
                new PivotNode { name = "Door_LOD0", parent = 0 },
                new PivotNode { name = "Door_LOD1", parent = 0 },
                new PivotNode { name = "Door_LOD2", parent = 0 },
                new PivotNode { name = "Frame_LOD0", parent = 0 },
            };
            StringAssert.Contains("LOD1, LOD2 of 'Door'", PivotTool.OtherLevels(nodes, 1));
            Assert.IsNull(PivotTool.OtherLevels(nodes, 4), "the only level of its part");
            Assert.IsNull(PivotTool.OtherLevels(nodes, 0), "no level at all");
        }
    }
}
