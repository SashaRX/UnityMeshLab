using NUnit.Framework;

namespace SashaRX.MeshLab.Tests
{
    // The Light Probes tab's "Next:" line: the order of the work, from what the tab holds.
    public class LightProbesNextTests
    {
        static LightProbesNext.Kind Of(LightProbesNext.Facts facts) => LightProbesNext.Of(facts);

        [Test]
        public void WithNothingMadeTheNextThingIsToCalculateAndWhileARunGoesThereIsNone()
        {
            Assert.AreEqual(LightProbesNext.Kind.Calculate, Of(new LightProbesNext.Facts()));
            Assert.AreEqual(LightProbesNext.Kind.None, Of(new LightProbesNext.Facts { running = true }));
            Assert.That(LightProbesNext.Words(LightProbesNext.Kind.Calculate, new LightProbesNext.Facts()), Does.Contain("optional"));
        }

        // Calculate does not start with a Volume area that has no bounds: the line sends to the area, not to the button.
        [Test]
        public void AVolumeWithoutBoundsComesBeforeTheCalculationOnly()
        {
            Assert.AreEqual(LightProbesNext.Kind.Areas, Of(new LightProbesNext.Facts { areasLost = true, volumeEmpty = true }), "areas the project lost come before all");
            var facts = new LightProbesNext.Facts { volumeEmpty = true };
            Assert.AreEqual(LightProbesNext.Kind.Volume, Of(facts));
            Assert.That(LightProbesNext.Words(LightProbesNext.Kind.Volume, facts), Does.Contain("Add Box").And.Contain("step 1"));
            facts.hasResult = facts.stale = true;
            Assert.AreEqual(LightProbesNext.Kind.Volume, Of(facts), "to calculate again it has to be right too");
            facts.stale = false;
            facts.canTake = true;
            Assert.AreEqual(LightProbesNext.Kind.Take, Of(facts), "the result there is can be taken all the same");
        }

        [Test]
        public void AResultNotYetTakenComesBeforeEverythingElse()
        {
            var facts = new LightProbesNext.Facts { hasResult = true, canTake = true, draftProbes = 40, unwritten = true, baked = 40 };
            Assert.AreEqual(LightProbesNext.Kind.Take, Of(facts));
            facts.taken = true;
            Assert.AreEqual(LightProbesNext.Kind.Write, Of(facts));
        }

        [Test]
        public void AResultOfASceneThatChangedIsCalculatedAgainWhileTheDraftIsEmpty()
        {
            var facts = new LightProbesNext.Facts { hasResult = true, stale = true };
            Assert.AreEqual(LightProbesNext.Kind.Calculate, Of(facts));
            Assert.That(LightProbesNext.Words(LightProbesNext.Kind.Calculate, facts), Does.Contain("again"));
            facts.stale = false;
            Assert.AreEqual(LightProbesNext.Kind.None, Of(facts), "a result that gave nothing to take: nothing to tell");
        }

        [Test]
        public void AfterTheWriteComesTheBakeThenItsCheckThenTheRefinement()
        {
            var facts = new LightProbesNext.Facts { hasResult = true, taken = true, draftProbes = 40 };
            Assert.AreEqual(LightProbesNext.Kind.Bake, Of(facts), "nothing baked");
            facts.probeVolumes = true;
            Assert.AreEqual(LightProbesNext.Kind.None, Of(facts), "with Adaptive Probe Volumes no bake lights the group");
            facts.probeVolumes = false;
            facts.baked = 40;
            facts.writtenAfterBake = true;
            Assert.AreEqual(LightProbesNext.Kind.Bake, Of(facts), "the bake is older than the group");
            facts.writtenAfterBake = false;
            Assert.AreEqual(LightProbesNext.Kind.Check, Of(facts));
            Assert.That(LightProbesNext.Words(LightProbesNext.Kind.Check, facts), Does.Contain("Find Dark Probes").And.Contain("Find Missing and Unneeded Probes"));
            facts.darkLooked = true;
            Assert.AreEqual(LightProbesNext.Kind.Check, Of(facts), "no dark probe found says nothing of the missing and the unneeded ones");
            Assert.That(LightProbesNext.Words(LightProbesNext.Kind.Check, facts), Does.Contain("Find Missing and Unneeded Probes").And.Not.Contain("Find Dark Probes"));
            facts.interpolationMeasured = true;
            Assert.AreEqual(LightProbesNext.Kind.None, Of(facts), "checked and nothing found");
            facts.findings = 3;
            Assert.AreEqual(LightProbesNext.Kind.Refine, Of(facts));
            facts.unwritten = true;
            Assert.AreEqual(LightProbesNext.Kind.Write, Of(facts), "the refined draft is written before the next bake");
        }

        [Test]
        public void EveryKindButNoneHasWords()
        {
            foreach (LightProbesNext.Kind kind in System.Enum.GetValues(typeof(LightProbesNext.Kind)))
                Assert.AreEqual(kind == LightProbesNext.Kind.None, LightProbesNext.Words(kind, new LightProbesNext.Facts()) == null);
        }
    }
}
