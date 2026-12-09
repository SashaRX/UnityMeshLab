using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public class VertexAOOccludersTests
    {
        [Test]
        public void AReachTakesWhatIsWithinItsRadiusOnly()
        {
            var reach = VertexAOOccluderReach.Around(new Bounds(Vector3.zero, Vector3.one * 2f), 3f);
            Assert.IsTrue(reach.Reaches(new Bounds(new Vector3(3.5f, 0, 0), Vector3.one), new Vector3(3.5f, 0, 0)));
            Assert.IsFalse(reach.Reaches(new Bounds(new Vector3(10f, 0, 0), Vector3.one), new Vector3(10f, 0, 0)));
            Assert.AreEqual(2f, reach.Distance(new Bounds(new Vector3(3.5f, 0, 0), Vector3.one)), 1e-4f);
        }

        [Test]
        public void SelfOnlyReachesAsFarAsTheRaysGo()
        {
            var settings = new VertexAOSettings { occluderMode = VertexAOOccluderMode.SelfOnly, maxRadius = 4f };
            Assert.AreEqual(4f * 1.01f + 0.01f, VertexAOOccluders.ReachOf(new Bounds(Vector3.zero, Vector3.one), settings), 1e-5f);
        }
    }
}
