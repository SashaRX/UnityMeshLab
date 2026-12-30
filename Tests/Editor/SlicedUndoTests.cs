using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace SashaRX.MeshLab.Tests
{
    // The undo of an operation in steps: what one Ctrl+Z takes back after it, and that an edit made between two steps keeps its own.
    public sealed class SlicedUndoTests
    {
        const string Before = "Before";
        readonly List<GameObject> owned = new List<GameObject>();

        [TearDown]
        public void TearDown()
        {
            GUIUtility.hotControl = 0;
            foreach (var o in owned) if (o != null) Object.DestroyImmediate(o);
            owned.Clear();
        }

        GameObject Named()
        {
            var o = new GameObject(Before);
            owned.Add(o);
            return o;
        }

        static void Rename(GameObject o)
        {
            Undo.RecordObject(o, "Rename");
            o.name = "After";
        }

        static bool Renamed(GameObject o) => o.name != Before;

        [Test]
        public void JoinedStepsAreTakenBackByOneUndo()
        {
            var (first, second, later) = (Named(), Named(), Named());
            using (var undo = MeshHygieneUtility.BeginSlicedUndo("Steps", joined: true))
            {
                Rename(first);
                undo.Pause();
                undo.Resume();
                Rename(second);
            }
            Rename(later);
            Undo.PerformUndo();
            Assert.IsFalse(Renamed(later), "What follows the operation is no part of it");
            Assert.IsTrue(Renamed(first) && Renamed(second));
            Undo.PerformUndo();
            Assert.IsFalse(Renamed(first) || Renamed(second), "Both steps at once");
        }

        [Test]
        public void AnEditBetweenJoinedStepsKeepsItsOwnUndo()
        {
            var (first, second, edited) = (Named(), Named(), Named());
            using (var undo = MeshHygieneUtility.BeginSlicedUndo("Steps", joined: true))
            {
                Rename(first);
                undo.Pause();
                Undo.IncrementCurrentGroup(); // as the click does that makes the edit
                Rename(edited);
                undo.Resume();
                Rename(second);
            }
            Undo.PerformUndo();
            Assert.IsTrue(!Renamed(second) && Renamed(edited) && Renamed(first), "The last step alone");
            Undo.PerformUndo();
            Assert.IsTrue(!Renamed(edited) && Renamed(first), "The edit alone");
            Undo.PerformUndo();
            Assert.IsFalse(Renamed(first));
        }

        // A drag began before the step: Unity opens no new group for the rest of it.
        [Test]
        public void ADragUnderWayIsNotJoined()
        {
            var (first, dragged) = (Named(), Named());
            GUIUtility.hotControl = 1;
            Assert.AreEqual(1, GUIUtility.hotControl, "a drag is under way");
            using (var undo = MeshHygieneUtility.BeginSlicedUndo("Steps", joined: true))
            {
                Rename(first);
                undo.Pause();
                Rename(dragged);
            }
            // The button is let go before Ctrl+Z: Unity takes nothing back during a drag.
            GUIUtility.hotControl = 0;
            Undo.PerformUndo();
            Assert.IsFalse(Renamed(dragged));
            Assert.IsTrue(Renamed(first), "the step keeps an undo of its own");
        }
    }
}
