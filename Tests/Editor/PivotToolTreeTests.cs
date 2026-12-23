// PivotToolTreeTests.cs — reStruct's tree as the tab edits it: several rows at once, an edit taken back, and the edits of a
// model kept while another is shown.
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;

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
