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
            StringAssert.Contains("already on this model", UvToolHub.SaveNote(new PlainTool()), "Not what another tab still holds");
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
            string working = UvToolHub.SaveBlockedBy(new SavingTool { CanExportFbx = true }, true);
            StringAssert.Contains("in flight", working);
            StringAssert.Contains("cancel it at the bottom of the window", working);
            StringAssert.DoesNotContain("empty", working, "The strip keeps the last work's line after its end: it is not empty");
        }

        [Test]
        public void CancelSpeaksOfEscapeOnlyWhereItStopsWork()
        {
            StringAssert.Contains("hold Escape", UvToolHub.CancelTooltip(true));
            StringAssert.DoesNotContain("Escape", UvToolHub.CancelTooltip(false), "It is read from the keyboard on Windows only, and never for a tab's own run");
        }

        [TestCase("Assets/Models/Barrel.fbx", "Assets/Models/Barrel_main.fbx")]
        [TestCase("Assets\\Models\\Barrel.FBX", "Assets/Models/Barrel_main.FBX")]
        [TestCase("Assets/v1.2/Barrel", "Assets/v1.2/Barrel_main")]
        public void TheVersionFromMainStandsBesideTheFile(string file, string copy) => Assert.AreEqual(copy, UvToolHub.MainVersionPath(file));

        [Test]
        public void ClosingWithUnsavedWorkSaysWhatWouldBeLostAndWhereToSaveIt()
        {
            string message = UvToolHub.UnsavedMessage("the baked occlusion (Baking)", "Barrel");
            StringAssert.Contains("'Barrel'", message);
            StringAssert.Contains("the baked occlusion (Baking)", message);
            StringAssert.Contains("Save keeps the window open", message, "Unity's Save cannot write the file: it says what it does");
        }

        [Test]
        public void TheLightmapsChannelIsNamedAsOne()
        {
            Assert.AreEqual("UV0", UvToolHub.UvChannelLabel(0));
            Assert.AreEqual("UV1 (lightmap)", UvToolHub.UvChannelLabel(1));
            Assert.AreEqual("UV2", UvToolHub.UvChannelLabel(2));
        }

        sealed class TheirTool3D : PlainTool, IUvTool3D
        {
            public bool Get3DContent(System.Collections.Generic.List<MeshViewport3D.Item> items) => false;
            public void OnDraw3D(MeshViewport3D view) { }
        }

        [Test]
        public void ATabOpensInTheViewItDrawsIn()
        {
            Assert.IsFalse(UvToolHub.OpensIn3D(new PlainTool()), "A project's own tab that draws on the UV canvas only");
            Assert.IsTrue(UvToolHub.OpensIn3D(new TheirTool3D()));
        }

        [Test]
        public void AUvChannelSaysWhatItIsCalledElsewhere()
        {
            StringAssert.Contains("UV2", UvToolHub.UvChannelTooltip(1), "Unity's scripts and Inspector count from one");
            StringAssert.Contains("mesh.uv4", UvToolHub.UvChannelTooltip(3));
        }
    }
}
