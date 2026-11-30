using NUnit.Framework;

namespace SashaRX.UnityMeshLab.Tests
{
    public sealed class LightProbesZoneListTests
    {
        [Test]
        public void AShortListTakesOnlyItsOwnHeight()
        {
            Assert.AreEqual(86f, LightProbesTool.ZoneListShownHeight(400f, 86f));
        }

        [Test]
        public void ALongListTakesTheHeightTheSplitterWasLeftAt()
        {
            Assert.AreEqual(400f, LightProbesTool.ZoneListShownHeight(400f, 2000f));
        }

        [Test]
        public void TheSplitterStaysBetweenItsLimits()
        {
            Assert.AreEqual(LightProbesTool.ZoneListMinHeight, LightProbesTool.ClampZoneListHeight(-50f));
            Assert.AreEqual(LightProbesTool.ZoneListMaxHeight, LightProbesTool.ClampZoneListHeight(1e6f));
            Assert.AreEqual(LightProbesTool.ZoneListMinHeight, LightProbesTool.ZoneListShownHeight(0f, 2000f));
        }
    }
}
