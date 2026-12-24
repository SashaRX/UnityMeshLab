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

        static string Instance(long car, string modifications = " []")
            => $"--- !u!1001 &{car}\nPrefabInstance:\n  m_Modification:\n    m_Modifications:{modifications}\n"
                + $"  m_SourcePrefab: {{fileID: 100100000, guid: {Model}, type: 3}}\n"
                + string.Concat(new[] { Lod0, Lod1, Lod2 }.Select(id => $"--- !u!23 &{At(car, id)} stripped\nMeshRenderer:\n"
                    + $"  m_CorrespondingSourceObject: {{fileID: {id}, guid: {Model}, type: 3}}\n  m_PrefabInstance: {{fileID: {car}}}\n"));

        static string Level(string height, params long[] renderers)
            => $"  - screenRelativeHeight: {height}\n    fadeTransitionWidth: 0\n    renderers:"
                + (renderers.Length == 0 ? " []\n" : "\n" + string.Concat(renderers.Select(id => $"    - renderer: {{fileID: {id}}}\n")));

        static string Group(params string[] levels)
            => "--- !u!205 &700\nLODGroup:\n  m_GameObject: {fileID: 701}\n  m_Size: 4\n  m_LODs:\n" + string.Concat(levels) + "  m_Enabled: 1\n";

        const string Head = "%YAML 1.1\n%TAG !u! tag:unity3d.com,2011:\n";

        static FileIdRebind.Removal Removed(params (long away, long by)[] lods)
            => new FileIdRebind.Removal(lods.Select(l => l.away), lods.Where(l => l.by != 0).ToDictionary(l => l.away, l => l.by));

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
            Assert.AreEqual(Group(levels), after.Substring(after.IndexOf("--- !u!205", System.StringComparison.Ordinal)));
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

        [Test]
        public void ASlotSetOverThePrefabTakesTheStandInToo()
        {
            string Slot(long id) => "\n    - target: {fileID: 77, guid: " + new string('b', 32) + ", type: 3}\n"
                + "      propertyPath: m_LODs.Array.data[1].renderers.Array.data[0].renderer\n      value: \n"
                + $"      objectReference: {{fileID: {id}}}";
            string after = Drop(Head + Instance(Car, Slot(At(Car, Lod1))), OnlyLod0Left, out var count);
            StringAssert.Contains(Slot(At(Car, Lod0)), after);
            Assert.AreEqual((1, 0), (count.stoodIn, count.cleared));
        }

        [Test]
        public void AFileBuiltOnThisOneTakesItsStandInsByItsOwnIds()
        {
            const long mask = 0x7FFFFFFFFFFFFFFF;
            FileIdRebind.Drop(Head + Instance(Car), Model, OnlyLod0Left, new FileIdRebind.Dropped(), null, out FileIdRebind.Removal inner);
            Assert.AreEqual((Car ^ Lod0) & mask, inner.standIns[(Car ^ Lod1) & mask]);
            CollectionAssert.Contains(inner.ids, (Car ^ Lod1) & mask);
            CollectionAssert.DoesNotContain(inner.ids, (Car ^ Lod0) & mask);
        }
    }
}
