using NUnit.Framework;

namespace SashaRX.UnityMeshLab.Tests
{
    public class StructureProxyMorphologyTests
    {
        [TestCase(0f, 1f, 0)]
        [TestCase(.1f, 1f, 0)]   // narrower than a cell: closing changes nothing
        [TestCase(1.9f, 1f, 0)]
        [TestCase(2f, 1f, 1)]    // a 3-cell square bridges gaps of 2 cells
        [TestCase(4.5f, 1f, 2)]
        public void ClosingNeverBridgesWiderThanRequested(float width, float step, int radius) =>
            Assert.AreEqual(radius, StructureProxyGridMesher.ClosingRadius(width, step));

        [TestCase(0f, 1f, 0)]
        [TestCase(.1f, 1f, 0)]
        [TestCase(2.9f, 1f, 0)]
        [TestCase(3f, 1f, 1)]    // a 3-cell square removes features of 2 cells, under 3
        [TestCase(5f, 1f, 2)]
        public void OpeningNeverRemovesWiderThanRequested(float width, float step, int radius) =>
            Assert.AreEqual(radius, StructureProxyGridMesher.OpeningRadius(width, step));
    }
}
