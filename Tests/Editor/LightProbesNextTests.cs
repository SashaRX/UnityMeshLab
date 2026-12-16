using NUnit.Framework;

namespace SashaRX.UnityMeshLab.Tests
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
            Assert.That(LightProbesNext.Words(LightProbesNext.Kind.Calculate, false), Does.Contain("optional"));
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
            Assert.That(LightProbesNext.Words(LightProbesNext.Kind.Calculate, true), Does.Contain("again"));
            facts.stale = false;
            Assert.AreEqual(LightProbesNext.Kind.None, Of(facts), "a result that gave nothing to take: nothing to tell");
        }

        [Test]
        public void AfterTheWriteComesTheBakeThenItsCheckThenTheRefinement()
        {
            var facts = new LightProbesNext.Facts { hasResult = true, taken = true, draftProbes = 40 };
            Assert.AreEqual(LightProbesNext.Kind.Bake, Of(facts), "nothing baked");
            facts.baked = 40;
            facts.writtenAfterBake = true;
            Assert.AreEqual(LightProbesNext.Kind.Bake, Of(facts), "the bake is older than the group");
            facts.writtenAfterBake = false;
            Assert.AreEqual(LightProbesNext.Kind.Check, Of(facts));
            facts.checkedBake = true;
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
                Assert.AreEqual(kind == LightProbesNext.Kind.None, LightProbesNext.Words(kind, false) == null);
        }
    }
}
