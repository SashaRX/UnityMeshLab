using NUnit.Framework;

namespace SashaRX.UnityMeshLab.Tests
{
    // What the window itself says for every tab: the words round the save buttons and a UV channel's name.
    public class HubWindowTests
    {
        class PlainTool : MeshLabTab
        {
            public override string ToolName => "Stub";
            public override string ToolId => "stub";
            public override int ToolOrder => 0;
        }

        sealed class SavingTool : PlainTool, IUvToolFbxExport, IUvToolSave
        {
            public bool CanExportFbx { get; set; }
            public void ExportFbx(bool overwriteSource) { }
            public string SaveNote { get; set; }
            public string SaveBlockedBy { get; set; }
        }

        [Test]
        public void ASaveSaysWhatItWrites()
        {
            StringAssert.Contains("every change", UvToolHub.SaveNote(new PlainTool()));
            StringAssert.Contains("Stub", UvToolHub.SaveNote(new SavingTool()));
            Assert.AreEqual("Writes the hulls.", UvToolHub.SaveNote(new SavingTool { SaveNote = "Writes the hulls." }));
        }

        [Test]
        public void ASaveThatIsOffSaysWhy()
        {
            Assert.IsNull(UvToolHub.SaveBlockedBy(new PlainTool(), false), "The hub saves what other tabs changed: never held by this one");
            Assert.IsNull(UvToolHub.SaveBlockedBy(new SavingTool { CanExportFbx = true, SaveBlockedBy = "Bake first." }, false));
            Assert.IsNotEmpty(UvToolHub.SaveBlockedBy(new SavingTool(), false));
            Assert.AreEqual("Bake first.", UvToolHub.SaveBlockedBy(new SavingTool { SaveBlockedBy = "Bake first." }, false));
            StringAssert.Contains("in flight", UvToolHub.SaveBlockedBy(new SavingTool { CanExportFbx = true }, true));
        }

        [Test]
        public void AUvChannelSaysWhatItIsCalledElsewhere()
        {
            StringAssert.Contains("UV2", UvToolHub.UvChannelTooltip(1), "Unity's scripts and Inspector count from one");
            StringAssert.Contains("mesh.uv4", UvToolHub.UvChannelTooltip(3));
        }
    }
}
