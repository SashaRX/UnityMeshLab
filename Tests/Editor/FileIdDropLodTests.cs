// FileIdDropLodTests.cs — a LODGroup when renderers it shows leave the model (FileIdRebind.Lods.cs): a car's group, whose
// levels show a body from the model and a wheel of its own. The body's LOD left stands in at the levels that lose theirs.
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;

namespace SashaRX.UnityMeshLab.Tests
{
    public class FileIdDropLodTests
    {
        const string Model = "0123456789abcdef0123456789abcdef";
        const long Car = 5000, OtherCar = 6000, Wheel = 900;
        // The body's renderers in the model, a LOD each, and a mesh merged into the first.
        const long Lod0 = 10, Lod1 = 11, Lod2 = 12;

        // An instance's renderer as a scene names it: by an ID of its own.
        static long At(long car, long renderer) => car * 10 + renderer;

        static string Instance(long car, string modifications = " []", params long[] named)
            => $"--- !u!1001 &{car}\nPrefabInstance:\n  m_Modification:\n    m_Modifications:{modifications}\n"
                + $"  m_SourcePrefab: {{fileID: 100100000, guid: {Model}, type: 3}}\n"
                + string.Concat((named.Length > 0 ? named : new[] { Lod0, Lod1, Lod2 }).Select(id => $"--- !u!23 &{At(car, id)} stripped\nMeshRenderer:\n"
                    + $"  m_CorrespondingSourceObject: {{fileID: {id}, guid: {Model}, type: 3}}\n  m_PrefabInstance: {{fileID: {car}}}\n"));

        static string Level(string height, params long[] renderers)
            => $"  - screenRelativeHeight: {height}\n    fadeTransitionWidth: 0\n    renderers:"
                + (renderers.Length == 0 ? " []\n" : "\n" + string.Concat(renderers.Select(id => $"    - renderer: {{fileID: {id}}}\n")));

        static string Group(params string[] levels)
            => "--- !u!205 &700\nLODGroup:\n  m_GameObject: {fileID: 701}\n  m_Size: 4\n  m_LODs:\n" + string.Concat(levels) + "  m_Enabled: 1\n";

        const string Head = "%YAML 1.1\n%TAG !u! tag:unity3d.com,2011:\n";

        static FileIdRebind.Removal Removed(params (long away, long by)[] lods)
            => new FileIdRebind.Removal(lods.Select(l => l.away), lods.Where(l => l.by != 0).ToDictionary(l => l.away, l => new[] { l.by }));

        static readonly FileIdRebind.Removal OnlyLod0Left = Removed((Lod1, Lod0), (Lod2, Lod0));

        static string Drop(string text, FileIdRebind.Removal removal, out FileIdRebind.Dropped count)
        {
            count = new FileIdRebind.Dropped();
            return FileIdRebind.Drop(text, Model, removal, count, null, out HashSet<long> _);
        }

        // The LODGroup's levels after the drop, and that a second one finds nothing more to do.
        static void LevelsAre(string text, FileIdRebind.Removal removal, FileIdRebind.Dropped expected, params string[] levels)
        {
            string after = Drop(text, removal, out var count);
            Assert.AreEqual(Group(levels), after.Substring(after.LastIndexOf("--- !u!205", System.StringComparison.Ordinal)));
            Assert.AreEqual((expected.stoodIn, expected.cleared, expected.levels), (count.stoodIn, count.cleared, count.levels), count.Words());
            Assert.AreEqual(after, Drop(after, removal, out var again), "Dropped once, there is nothing more to drop.");
            Assert.IsFalse(again.Any, again.Words());
        }

        [Test]
        public void ThePartsLodLeftIsShownAtTheLevelsAnotherPartKeeps()
        {
            LevelsAre(Head + Instance(Car)
                    + Group(Level("0.5", At(Car, Lod0), Wheel), Level("0.25", At(Car, Lod1), Wheel + 1), Level("0.01", At(Car, Lod2), Wheel + 2)),
                OnlyLod0Left, new FileIdRebind.Dropped { stoodIn = 2 },
                Level("0.5", At(Car, Lod0), Wheel), Level("0.25", At(Car, Lod0), Wheel + 1), Level("0.01", At(Car, Lod0), Wheel + 2));
        }

        [Test]
        public void ALevelWithNothingOfItsOwnLeavesAndItsDistancePassesOn()
        {
            LevelsAre(Head + Instance(Car) + Group(Level("0.5", At(Car, Lod0)), Level("0.25", At(Car, Lod1)), Level("0.01", At(Car, Lod2))),
                OnlyLod0Left, new FileIdRebind.Dropped { levels = 2 }, Level("0.01", At(Car, Lod0)));
        }

        [Test]
        public void TheFirstLodRemovedLeavesItsLevelToTheNext()
        {
            LevelsAre(Head + Instance(Car) + Group(Level("0.5", At(Car, Lod0)), Level("0.25", At(Car, Lod1)), Level("0.01", At(Car, Lod2))),
                Removed((Lod0, Lod1)), new FileIdRebind.Dropped { stoodIn = 1, levels = 1 },
                Level("0.25", At(Car, Lod1)), Level("0.01", At(Car, Lod2)));
        }

        [Test]
        public void ARendererWithNothingInItsPlaceLeavesItsSlots()
        {
            LevelsAre(Head + Instance(Car) + Group(Level("0.5", At(Car, Lod0), Wheel), Level("0.25", At(Car, Lod1), Wheel + 1)),
                Removed((Lod0, 0), (Lod1, 0)), new FileIdRebind.Dropped { cleared = 2 }, Level("0.5", Wheel), Level("0.25", Wheel + 1));
        }

        [Test]
        public void AStandInTheLevelOrTheGroupDoesNotShowIsNotPutIn()
        {
            // Merged into the first, which the level shows already.
            LevelsAre(Head + Instance(Car) + Group(Level("0.5", At(Car, Lod0), At(Car, Lod1), Wheel)),
                Removed((Lod1, Lod0)), new FileIdRebind.Dropped { cleared = 1 }, Level("0.5", At(Car, Lod0), Wheel));
            // The group was set not to show it at all.
            LevelsAre(Head + Instance(Car) + Group(Level("0.5", Wheel), Level("0.25", At(Car, Lod1), Wheel + 1)),
                OnlyLod0Left, new FileIdRebind.Dropped { cleared = 1 }, Level("0.5", Wheel), Level("0.25", Wheel + 1));
        }

        [Test]
        public void AGroupThatLosesAllItShowedKeepsOneEmptyLevel()
        {
            LevelsAre(Head + Instance(Car) + Group(Level("0.5", At(Car, Lod0)), Level("0.01", At(Car, Lod1))),
                Removed((Lod0, 0), (Lod1, 0)), new FileIdRebind.Dropped { cleared = 1, levels = 1 }, Level("0.01"));
        }

        [Test]
        public void ALevelThatWasAsItIsStays()
        {
            // The same renderers at two levels, and an empty one: the user's, nothing of them left.
            LevelsAre(Head + Instance(Car) + Group(Level("0.5", Wheel), Level("0.3", Wheel), Level("0.2"), Level("0.1", At(Car, Lod1), Wheel + 1)),
                Removed((Lod1, 0)), new FileIdRebind.Dropped { cleared = 1 },
                Level("0.5", Wheel), Level("0.3", Wheel), Level("0.2"), Level("0.1", Wheel + 1));
        }

        [Test]
        public void EachInstanceTakesItsOwnStandIn()
        {
            LevelsAre(Head + Instance(Car) + Instance(OtherCar)
                    + Group(Level("0.5", At(Car, Lod0), At(OtherCar, Lod0), Wheel), Level("0.25", At(OtherCar, Lod1), At(Car, Lod1))),
                OnlyLod0Left, new FileIdRebind.Dropped { stoodIn = 2 },
                Level("0.5", At(Car, Lod0), At(OtherCar, Lod0), Wheel), Level("0.25", At(OtherCar, Lod0), At(Car, Lod0)));
        }

        [Test]
        public void WindowsLineEndsStay()
        {
            string text = Head + Instance(Car) + Group(Level("0.5", At(Car, Lod0)), Level("0.25", At(Car, Lod1)), Level("0.01", At(Car, Lod2), Wheel));
            Assert.AreEqual(Drop(text, OnlyLod0Left, out _).Replace("\n", "\r\n"), Drop(text.Replace("\n", "\r\n"), OnlyLod0Left, out _));
        }

        const string Prefab = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb", Outer = "cccccccccccccccccccccccccccccccc";

        static string Override(string property, string value = "", long objectReference = 0, long target = 77, string of = Prefab)
            => $"\n    - target: {{fileID: {target}, guid: {of}, type: 3}}\n      propertyPath: m_LODs.Array.{property}\n      value: {value}\n"
                + $"      objectReference: {{fileID: {objectReference}}}";

        static string Slot(long renderer) => Override("data[1].renderers.Array.data[0].renderer", "", renderer);

        [Test]
        public void ASlotSetOverThePrefabTakesTheStandInToo()
        {
            string after = Drop(Head + Instance(Car, Slot(At(Car, Lod1))), OnlyLod0Left, out var count);
            StringAssert.Contains(Slot(At(Car, Lod0)), after);
            Assert.AreEqual((1, 0), (count.stoodIn, count.cleared));
        }

        [Test]
        public void ASlotSetOverThePrefabTakesTheLodAnotherSlotIsSetTo()
        {
            // LOD0 is as near as LOD2 and comes first, named here for something else: no slot is set to it.
            var removal = new FileIdRebind.Removal(new[] { Lod1 }, new Dictionary<long, long[]> { [Lod1] = new[] { Lod0, Lod2 } });
            string next = Override("data[2].renderers.Array.data[0].renderer", "", At(Car, Lod2));
            string after = Drop(Head + Instance(Car, Slot(At(Car, Lod1)) + next), removal, out var count);
            StringAssert.Contains(Slot(At(Car, Lod2)) + next, after);
            Assert.AreEqual(1, count.stoodIn);
        }

        [Test]
        public void ASlotSetOverThePrefabWithNoStandInNamedHereShowsThePrefabsAgain()
        {
            // As an instance with one slot set names only the renderer in it; the slot's prefab is filled in its own file.
            string height = Override("data[1].screenRelativeHeight", "0.3");
            string after = Drop(Head + Instance(Car, Slot(At(Car, Lod1)) + height, Lod1), OnlyLod0Left, out var count);
            StringAssert.Contains($"m_Modifications:{height}\n", after);
            StringAssert.DoesNotContain("renderer\n", after);
            Assert.AreEqual((0, 0, 1), (count.stoodIn, count.cleared, count.overrides));
        }

        [Test]
        public void TheNearestLodTheGroupShowsStandsIn()
        {
            // LOD0 is as near as LOD2 and comes first, but the group does not show it.
            var removal = new FileIdRebind.Removal(new[] { Lod1 }, new Dictionary<long, long[]> { [Lod1] = new[] { Lod0, Lod2 } });
            LevelsAre(Head + Instance(Car) + Group(Level("0.5", At(Car, Lod1), Wheel), Level("0.01", At(Car, Lod2), Wheel + 1)),
                removal, new FileIdRebind.Dropped { stoodIn = 1 },
                Level("0.5", At(Car, Lod2), Wheel), Level("0.01", At(Car, Lod2), Wheel + 1));
        }

        [Test]
        public void LevelsAFileBuiltOnThisOneSetsByNumberKeepTheirPlaces()
        {
            string text = Head + Instance(Car) + Group(Level("0.5", At(Car, Lod0)), Level("0.25", At(Car, Lod1), At(Car, Lod0)), Level("0.01", At(Car, Lod2)));
            var count = new FileIdRebind.Dropped();
            string after = FileIdRebind.Drop(text, Model, OnlyLod0Left, count, null, out FileIdRebind.Removal _, id => id == 700);
            StringAssert.EndsWith(Group(Level("0.5", At(Car, Lod0)), Level("0.25", 0, At(Car, Lod0)), Level("0.01", At(Car, Lod0))), after);
            Assert.AreEqual((1, 1, 0), (count.stoodIn, count.cleared, count.levels));
        }

        [Test]
        public void AGroupSetByNumberIsFoundThroughThePrefabsAroundIt()
        {
            const long nested = 4000, group = 700;
            const long mask = 0x7FFFFFFFFFFFFFFF;
            string placed = Head + Instance(Car, Override("data[2].screenRelativeHeight", "0.02", 0, (nested ^ group) & mask, Outer) + Slot(0));
            // A line Unity wraps: the target's own line ends after the GUID.
            string wrapped = Head + Instance(Car, Override("size", "2", 0, 88).Replace(", type: 3}", ",\n        type: 3}"));
            string outer = Head + $"--- !u!1001 &{nested}\nPrefabInstance:\n  m_SourcePrefab: {{fileID: 100100000, guid: {Prefab}, type: 3}}\n";
            var set = new FileIdRebind.LevelsSetByNumber(() => new[] { placed, wrapped, Head + Group(Level("0.5", Wheel)) }, guid => guid == Outer ? outer : null);
            Assert.IsTrue(set.Contains(Outer, nested ^ group), "the group as the prefab placed has it");
            Assert.IsTrue(set.Contains(Prefab, group), "and in the prefab nested there");
            Assert.IsTrue(set.Contains(Prefab, 77) && set.Contains(Prefab, 88));
            Assert.IsFalse(set.Contains(Prefab, 701) || set.Contains(Outer, group));
        }

        [Test]
        public void ALodReplacedInTheSameWriteStaysInItsLevel()
        {
            // LOD1 deleted and a new one (13) named as it: its ID is the new one's after the import.
            const long next = 13;
            var removal = new FileIdRebind.Removal(new[] { Lod1 }, new Dictionary<long, long[]> { [Lod1] = new[] { Lod0 } },
                new Dictionary<long, long> { [Lod1] = next });
            string group = Group(Level("0.5", At(Car, Lod0)), Level("0.25", At(Car, Lod1)), Level("0.01", At(Car, Lod2)));
            string text = Head + Instance(Car) + group;
            Assert.AreEqual(text, Drop(text, removal, out var count));
            Assert.IsFalse(count.Any, count.Words());
            // Named by the file already: the slot takes that one, also where the group did not show it.
            removal = new FileIdRebind.Removal(new[] { Lod1 }, new Dictionary<long, long[]> { [Lod1] = new[] { next, Lod0 } }, new Dictionary<long, long> { [Lod1] = next });
            string all = Instance(Car, " []", Lod0, Lod1, Lod2, next);
            StringAssert.EndsWith(Group(Level("0.5", At(Car, Lod0)), Level("0.25", At(Car, next)), Level("0.01", At(Car, Lod2))), Drop(Head + all + group, removal, out _));
            string beside = Group(Level("0.5", At(Car, Lod0)), Level("0.25", At(Car, Lod1), At(Car, next)));
            StringAssert.EndsWith(Group(Level("0.5", At(Car, Lod0)), Level("0.25", At(Car, next))), Drop(Head + all + beside, removal, out _));
            // Shown by no group, what names it is left as for any removed object.
            string script = "--- !u!114 &800\nMonoBehaviour:\n  target: {fileID: " + At(Car, Lod1) + "}\n";
            StringAssert.Contains("  target: {fileID: 0}\n", Drop(Head + Instance(Car) + script, removal, out _));
        }

        [Test]
        public void TwoLodsReplacedByOneShowItAtBothLevels()
        {
            const long next = 13;
            var removal = new FileIdRebind.Removal(new[] { Lod1, Lod2 },
                new Dictionary<long, long[]> { [Lod1] = new[] { next, Lod0 }, [Lod2] = new[] { next, Lod0 } }, new Dictionary<long, long> { [Lod1] = next });
            // The document of the one that left is the new one's after the import.
            LevelsAre(Head + Instance(Car) + Group(Level("0.5", At(Car, Lod0), Wheel), Level("0.25", At(Car, Lod1), Wheel + 1), Level("0.01", At(Car, Lod2), Wheel + 2)),
                removal, new FileIdRebind.Dropped { stoodIn = 1 },
                Level("0.5", At(Car, Lod0), Wheel), Level("0.25", At(Car, Lod1), Wheel + 1), Level("0.01", At(Car, Lod1), Wheel + 2));
            LevelsAre(Head + Instance(Car) + Group(Level("0.5", At(Car, Lod0)), Level("0.25", At(Car, Lod1)), Level("0.01", At(Car, Lod2))),
                removal, new FileIdRebind.Dropped { levels = 1 }, Level("0.5", At(Car, Lod0)), Level("0.01", At(Car, Lod1)));
        }

        [Test]
        public void TheOneInItsPlaceIsNotTakenFromAnotherGroup()
        {
            // Three props, the first deleted and the others renumbered: each in a group of its own.
            const long next = 13;
            var removal = new FileIdRebind.Removal(new[] { Lod1 }, new Dictionary<long, long[]> { [Lod1] = new[] { next } }, new Dictionary<long, long> { [Lod1] = next });
            string own = Group(Level("0.5", At(Car, next))).Replace("&700", "&800");
            LevelsAre(Head + Instance(Car, " []", Lod1, next) + own + Group(Level("0.5", At(Car, Lod1))), removal, new FileIdRebind.Dropped { cleared = 1 }, Level("0.5"));
        }

        [Test]
        public void AReplacedLodStaysInASlotSetOverThePrefab()
        {
            var removal = new FileIdRebind.Removal(new[] { Lod1 }, new Dictionary<long, long[]> { [Lod1] = new[] { 13L, Lod0 } }, new Dictionary<long, long> { [Lod1] = 13 });
            foreach (var named in new[] { new[] { Lod1 }, new[] { Lod0, Lod1 } })
            {
                string text = Head + Instance(Car, Slot(At(Car, Lod1)), named);
                Assert.AreEqual(text, Drop(text, removal, out _));
            }
        }

        [Test]
        public void AFileBuiltOnOneThatKeepsAReplacedLodStillDropsWhatItSetOnTheOldOne()
        {
            const long mask = 0x7FFFFFFFFFFFFFFF;
            var removal = new FileIdRebind.Removal(new[] { Lod1 }, new Dictionary<long, long[]> { [Lod1] = new[] { 13L, Lod0 } }, new Dictionary<long, long> { [Lod1] = 13 });
            FileIdRebind.Drop(Head + Instance(Car) + Group(Level("0.5", At(Car, Lod0)), Level("0.01", At(Car, Lod1))), Model, removal, new FileIdRebind.Dropped(), null,
                out FileIdRebind.Removal inner);
            CollectionAssert.Contains(inner.ids, (Car ^ Lod1) & mask);
            Assert.AreEqual((Car ^ 13) & mask, inner.followedBy[(Car ^ Lod1) & mask]);
        }

        [Test]
        public void LinesWrappedByTheProjectsSettingAreRead()
        {
            string Wrapped(string text) => text.Replace(", type: 3}\n  m_PrefabInstance", ",\n    type: 3}\n  m_PrefabInstance");
            string text = Head + Instance(Car) + Group(Level("0.5", At(Car, Lod0), Wheel), Level("0.25", At(Car, Lod1), Wheel + 1));
            Assert.AreNotEqual(text, Wrapped(text));
            Assert.AreEqual(Wrapped(Drop(text, OnlyLod0Left, out _)), Drop(Wrapped(text), OnlyLod0Left, out var count));
            Assert.AreEqual(1, count.stoodIn);
            // Written again, the one that moved is named by its new ID here too.
            var moved = new Dictionary<long, long> { [Lod0] = 14 };
            Assert.AreEqual(Wrapped(FileIdRebind.Rewrite(text, Model, moved, out _)), FileIdRebind.Rewrite(Wrapped(text), Model, moved, out _));
            StringAssert.Contains("{fileID: 14, guid: " + Model + ",\n", FileIdRebind.Rewrite(Wrapped(text), Model, moved, out _));
        }

        [Test]
        public void AFileBuiltOnThisOneTakesItsStandInsByItsOwnIds()
        {
            const long mask = 0x7FFFFFFFFFFFFFFF;
            FileIdRebind.Drop(Head + Instance(Car), Model, OnlyLod0Left, new FileIdRebind.Dropped(), null, out FileIdRebind.Removal inner);
            CollectionAssert.AreEqual(new[] { (Car ^ Lod0) & mask }, inner.standIns[(Car ^ Lod1) & mask]);
            CollectionAssert.Contains(inner.ids, (Car ^ Lod1) & mask);
            CollectionAssert.DoesNotContain(inner.ids, (Car ^ Lod0) & mask);
        }
    }
}
