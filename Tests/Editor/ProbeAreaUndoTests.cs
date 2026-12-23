// ProbeAreaUndoTests.cs — an edit of a scene's areas as a step of Unity's Undo.

using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public sealed class ProbeAreaUndoTests
    {
        static ProbeAreaSet Set()
        {
            var set = new ProbeAreaSet();
            var street = new ProbeArea { kind = ProbeAreaKind.Street, name = "Street 1", namePrefix = "SM_Road" };
            street.boxes.Add(new ProbeAreaBox { center = new Vector3(1f, 2f, 3f), size = new Vector3(4f, 5f, 6f), yaw = 30f });
            set.areas.Add(street);
            set.areas.Add(new ProbeArea { kind = ProbeAreaKind.Exclude, name = "Far hills" });
            return set;
        }

        [Test]
        public void ADeletedAreaComesBackWholeAndGoesAgain()
        {
            var set = Set();
            var undo = ProbeAreaUndo.Of(set);
            try
            {
                Undo.IncrementCurrentGroup();
                set.areas.RemoveAt(0);
                undo.Record(set, "Delete an area");
                Assert.IsFalse(undo.Restore(set), "nothing undone yet");
                Undo.IncrementCurrentGroup();

                Undo.PerformUndo();
                Assert.IsTrue(undo.Restore(set));
                CollectionAssert.AreEqual(new[] { "Street 1", "Far hills" }, set.areas.Select(area => area.name));
                var box = set.areas[0].boxes.Single();
                Assert.AreEqual(new Vector3(4f, 5f, 6f), box.size);
                Assert.AreEqual(30f, box.yaw);
                Assert.AreEqual("SM_Road", set.areas[0].namePrefix);
                Assert.IsFalse(undo.Restore(set), "read back once a step");

                Undo.PerformRedo();
                Assert.IsTrue(undo.Restore(set));
                CollectionAssert.AreEqual(new[] { "Far hills" }, set.areas.Select(area => area.name));
            }
            finally
            {
                undo.Release();
            }
        }

        // The area that reads the rooms from the hierarchy is put in once. An Undo that takes it away takes back that it was:
        // left as put in, no calculation would add it again and its rooms would be missing from every one of them.
        [Test]
        public void UndoingTheHierarchysAreaLetsTheNextCalculationAddItAgain()
        {
            var set = Set();
            var undo = ProbeAreaUndo.Of(set);
            try
            {
                Undo.IncrementCurrentGroup();
                Assert.IsTrue(set.TakeStructureByDefault());
                undo.Record(set, "Add the area of the rooms read from the hierarchy");
                Undo.IncrementCurrentGroup();

                Undo.PerformUndo();
                Assert.IsTrue(undo.Restore(set));
                Assert.IsFalse(set.areas.Any(area => area.structure), "the area is gone");
                Assert.IsTrue(set.StructureByDefaultPending, "and the next calculation puts it in");

                Undo.PerformRedo();
                Assert.IsTrue(undo.Restore(set));
                Assert.AreEqual(1, set.areas.Count(area => area.structure));
                Assert.IsTrue(set.structureByDefault, "with the area back it is not put in twice");
                Assert.IsFalse(set.TakeStructureByDefault());
            }
            finally
            {
                undo.Release();
            }
        }

        // The user has an area of that kind already: the calculation only notes that it need not add one, which is nothing to undo.
        [Test]
        public void NotingThatTheHierarchysAreaIsThereIsNoStep()
        {
            var set = Set();
            set.areas.Add(new ProbeArea { kind = ProbeAreaKind.Rooms, name = "Stalls", structure = true });
            var undo = ProbeAreaUndo.Of(set);
            try
            {
                Undo.IncrementCurrentGroup();
                set.areas[1].name = "Hills";
                undo.Record(set, "Edit an area");
                Undo.IncrementCurrentGroup();
                Assert.IsTrue(set.TakeStructureByDefault());
                undo.Record(set, "Add the area of the rooms read from the hierarchy");
                Undo.IncrementCurrentGroup();

                Undo.PerformUndo();
                Assert.IsTrue(undo.Restore(set));
                Assert.AreEqual("Far hills", set.areas[1].name, "one Undo takes the edit back, not a step that shows nothing");
                Assert.AreEqual(3, set.areas.Count);
            }
            finally
            {
                undo.Release();
            }
        }

        // An edit that left the areas as they were (a field typed back) is no step to undo.
        [Test]
        public void AnEditThatChangesNothingIsNoStep()
        {
            var set = Set();
            var undo = ProbeAreaUndo.Of(set);
            try
            {
                Undo.IncrementCurrentGroup();
                set.areas[1].name = "Hills";
                undo.Record(set, "Edit an area");
                Undo.IncrementCurrentGroup();
                undo.Record(set, "Edit an area");
                Undo.IncrementCurrentGroup();

                Undo.PerformUndo();
                Assert.IsTrue(undo.Restore(set));
                Assert.AreEqual("Far hills", set.areas[1].name, "one Undo takes the one edit back");
            }
            finally
            {
                undo.Release();
            }
        }
    }
}
