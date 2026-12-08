using NUnit.Framework;

namespace SashaRX.UnityMeshLab.Tests
{
    // The list of meshes beside the canvas with Atlas per mesh on: it stays inside the canvas column
    // and never goes while the column has width, whatever the window and the width the user dragged.
    public class MeshGroupPanelTests
    {
        [TestCase(0f, 180f)]
        [TestCase(40f, 180f)]
        [TestCase(120f, 180f)]
        [TestCase(200f, 180f)]
        [TestCase(300f, 480f)]
        [TestCase(600f, 180f)]
        [TestCase(1400f, 20f)]
        [TestCase(1400f, 5000f)]
        public void TheListStaysInsideTheCanvasColumn(float column, float wanted)
        {
            float panel = UvToolHub.MeshGroupPanelWidth(column, wanted);
            float canvas = UvToolHub.MeshGroupCanvasWidth(column, panel);
            Assert.GreaterOrEqual(panel, 0f);
            Assert.GreaterOrEqual(canvas, 0f);
            Assert.LessOrEqual(panel + UiTheme.SplitWidth + canvas, System.Math.Max(column, UiTheme.SplitWidth) + .001f);
            Assert.LessOrEqual(panel, UvToolHub.MeshGroupPanelMax);
            if (column > UiTheme.SplitWidth) Assert.Greater(panel, 0f, "The list never goes while the column has width");
        }

        [Test]
        public void AWideColumnGivesTheListTheWidthAsked()
        {
            Assert.AreEqual(240f, UvToolHub.MeshGroupPanelWidth(900f, 240f), .001f);
            Assert.AreEqual(UvToolHub.MeshGroupPanelMin, UvToolHub.MeshGroupPanelWidth(900f, 10f), .001f);
        }

        [Test]
        public void ANarrowerWindowShrinksTheListOnlyAfterTheCanvasReachedItsLeast()
        {
            float column = UvToolHub.MeshGroupCanvasMin + UiTheme.SplitWidth + 200f;
            Assert.AreEqual(200f, UvToolHub.MeshGroupPanelWidth(column, 300f), .001f);
            Assert.AreEqual(UvToolHub.MeshGroupCanvasMin, UvToolHub.MeshGroupCanvasWidth(column, 200f), .001f);
            // Wider again: the width asked comes back.
            Assert.AreEqual(300f, UvToolHub.MeshGroupPanelWidth(column + 400f, 300f), .001f);
        }
    }
}
