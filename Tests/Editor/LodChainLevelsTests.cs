// LodChainLevelsTests.cs — which levels of a new LODGroup chains of different lengths go into.
using System.Collections.Generic;
using NUnit.Framework;

namespace SashaRX.UnityMeshLab.Tests
{
    public class LodChainLevelsTests
    {
        static SortedDictionary<int, List<string>> Chain(params (int index, string item)[] levels)
        {
            var chain = new SortedDictionary<int, List<string>>();
            foreach (var (index, item) in levels)
            {
                if (!chain.TryGetValue(index, out var list)) chain[index] = list = new List<string>();
                list.Add(item);
            }
            return chain;
        }

        // Park_Bench_A: Frame of three levels, two slats of two, a bolt without LODs.
        static List<SortedDictionary<int, List<string>>> Bench() => new List<SortedDictionary<int, List<string>>>
        {
            Chain((0, "Frame0"), (1, "Frame1"), (2, "Frame2")),
            Chain((0, "SlatA0"), (0, "SlatB0"), (1, "SlatA1"), (1, "SlatB1")),
        };

        [Test]
        public void OnCarriesAShortChainsLastLevelIntoTheLevelsItMisses()
        {
            var plan = LodChainLevels.Fill(Bench(), new[] { "Bolt" }, true);
            CollectionAssert.AreEqual(new[] { 0, 1, 2 }, plan.levels.Keys);
            CollectionAssert.AreEquivalent(new[] { "Frame0", "SlatA0", "SlatB0", "Bolt" }, plan.levels[0]);
            CollectionAssert.AreEquivalent(new[] { "Frame1", "SlatA1", "SlatB1", "Bolt" }, plan.levels[1]);
            CollectionAssert.AreEquivalent(new[] { "Frame2", "SlatA1", "SlatB1", "Bolt" }, plan.levels[2]);
            Assert.AreEqual(2, plan.shortChains, "the slats and the bolt");
            Assert.AreEqual(1, plan.withoutLods);
            Assert.IsEmpty(plan.leftOut);
            Assert.IsEmpty(plan.turnedOff);
        }

        [Test]
        public void OffLeavesAShortChainOutItsFirstLevelDrawnTheRestTurnedOff()
        {
            var plan = LodChainLevels.Fill(Bench(), new[] { "Bolt" }, false);
            CollectionAssert.AreEqual(new[] { 0, 1, 2 }, plan.levels.Keys);
            CollectionAssert.AreEqual(new[] { "Frame0" }, plan.levels[0]);
            CollectionAssert.AreEqual(new[] { "Frame1" }, plan.levels[1]);
            CollectionAssert.AreEqual(new[] { "Frame2" }, plan.levels[2]);
            CollectionAssert.AreEquivalent(new[] { "SlatA0", "SlatB0" }, plan.leftOut, "the bolt stays as it stands");
            foreach (var level in plan.levels.Values) CollectionAssert.DoesNotContain(level, "Bolt");
            CollectionAssert.AreEquivalent(new[] { "SlatA1", "SlatB1" }, plan.turnedOff);
            Assert.AreEqual(2, plan.shortChains);
            Assert.AreEqual(1, plan.chainsLeftOut);
        }

        [Test]
        public void AGapInAChainIsShortAndFilledFromTheLevelAbove()
        {
            var chains = new List<SortedDictionary<int, List<string>>>
            {
                Chain((0, "Frame0"), (1, "Frame1"), (2, "Frame2")),
                Chain((0, "Lid0"), (2, "Lid2")),
            };
            var on = LodChainLevels.Fill(chains, new string[0], true);
            CollectionAssert.AreEquivalent(new[] { "Frame1", "Lid0" }, on.levels[1]);
            CollectionAssert.AreEquivalent(new[] { "Frame2", "Lid2" }, on.levels[2]);
            var off = LodChainLevels.Fill(chains, new string[0], false);
            CollectionAssert.AreEqual(new[] { "Lid0" }, off.leftOut);
            CollectionAssert.AreEqual(new[] { "Lid2" }, off.turnedOff);
        }

        [Test]
        public void AnItemInAShortChainsFirstLevelIsNeverTurnedOff()
        {
            var chains = new List<SortedDictionary<int, List<string>>>
            {
                Chain((0, "Frame0"), (1, "Frame1"), (2, "Frame2")),
                Chain((0, "Knob"), (1, "Knob")),
            };
            var plan = LodChainLevels.Fill(chains, new string[0], false);
            CollectionAssert.AreEqual(new[] { "Knob" }, plan.leftOut);
            Assert.IsEmpty(plan.turnedOff, "a renderer in its first and a later level stays drawn");
        }

        [Test]
        public void WholeChainsAndSharedGapsAreLeftAsNamed()
        {
            var chains = new List<SortedDictionary<int, List<string>>>
            {
                Chain((0, "Shade0"), (3, "Shade3")),
                Chain((0, "Post0"), (3, "Post3")),
            };
            var plan = LodChainLevels.Fill(chains, new string[0], false);
            CollectionAssert.AreEqual(new[] { 0, 3 }, plan.levels.Keys);
            Assert.AreEqual(0, plan.shortChains);
            Assert.IsEmpty(plan.leftOut);
        }

        [Test]
        public void NothingIsLeftOutWhenNoChainIsWhole()
        {
            var chains = new List<SortedDictionary<int, List<string>>>
            {
                Chain((0, "A0"), (1, "A1")),
                Chain((0, "B0"), (2, "B2")),
            };
            var plan = LodChainLevels.Fill(chains, new string[0], false);
            CollectionAssert.AreEqual(new[] { 0, 1, 2 }, plan.levels.Keys);
            CollectionAssert.AreEquivalent(new[] { "A0", "B0" }, plan.levels[0]);
            CollectionAssert.AreEqual(new[] { "A1" }, plan.levels[1]);
            CollectionAssert.AreEqual(new[] { "B2" }, plan.levels[2]);
            Assert.IsEmpty(plan.leftOut);
            Assert.IsEmpty(plan.turnedOff);
            Assert.AreEqual(2, plan.shortChains);
            Assert.AreEqual(0, plan.chainsLeftOut, "the log must not say they were left out");
        }

        [Test]
        public void OneLevelTakesTheMeshesWithoutLodsWhateverItsIndex()
        {
            var plan = LodChainLevels.Fill(new List<SortedDictionary<int, List<string>>> { Chain((2, "Body2")) },
                new[] { "Handle" }, false);
            CollectionAssert.AreEqual(new[] { 2 }, plan.levels.Keys);
            CollectionAssert.AreEquivalent(new[] { "Body2", "Handle" }, plan.levels[2]);
            Assert.AreEqual(0, plan.withoutLods);

            var none = LodChainLevels.Fill(new List<SortedDictionary<int, List<string>>>(), new[] { "Top", "Leg" }, false);
            CollectionAssert.AreEquivalent(new[] { "Top", "Leg" }, none.levels[0]);
        }
    }
}
