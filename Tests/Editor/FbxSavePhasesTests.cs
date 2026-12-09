using NUnit.Framework;

namespace SashaRX.UnityMeshLab.Tests
{
    // The log line of one FBX save: its phases, slowest first, the short ones left out.
    public class FbxSavePhasesTests
    {
        [Test]
        public void TheLineNamesThePhasesSlowestFirstWithoutTheShortOnes()
        {
            string line = FbxSavePhases.Line("Rock.fbx", new[] { ("load FBX", 0.4), ("import", 2.5), ("edit", 0.001), ("tagged copy import", 1.25) }, 4.2, written: true);
            Assert.AreEqual("[FBX Export] 'Rock.fbx' written 4.20 s: import 2.50 s, tagged copy import 1.25 s, load FBX 0.40 s.", line);
        }

        [Test]
        public void ASaveThatWroteNothingIsNotCalledWritten()
        {
            string line = FbxSavePhases.Line("Rock.fbx", new[] { ("load FBX", 0.4) }, 0.5, written: false);
            Assert.AreEqual("[FBX Export] 'Rock.fbx' not written, the attempt took 0.50 s: load FBX 0.40 s.", line);
        }

        [Test]
        public void ASaveInsideATimedSaveTimesNothingOfItsOwn()
        {
            using (var outer = FbxSavePhases.Begin("Assets/A.fbx"))
            {
                Assert.IsNotNull(outer);
                Assert.IsNull(FbxSavePhases.Begin("Assets/A.fbx"));
            }
            using (var again = FbxSavePhases.Begin("Assets/A.fbx")) Assert.IsNotNull(again, "the outer one ended: a new save is timed");
        }
    }
}
