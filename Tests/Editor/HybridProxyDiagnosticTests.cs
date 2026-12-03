using NUnit.Framework;

namespace SashaRX.UnityMeshLab.Tests
{
    public sealed class HybridProxyDiagnosticTests
    {
        [Test]
        public void ExactFinitePlaneFixturesPass()
        {
            Assert.That(HybridFinitePlaneReducerFixtures.Run(), Is.GreaterThan(0));
        }

        [Test]
        public void MixedSourceAndFailureFixturesPass()
        {
            Assert.That(HybridProxyDiagnosticFixtures.Run(), Is.GreaterThan(0));
        }
    }
}
