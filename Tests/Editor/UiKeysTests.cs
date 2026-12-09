using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    /// <summary>The keys of the lists and trees (UiKeys): which key is which, and where each one moves the pick.</summary>
    public class UiKeysTests
    {
        [Test]
        public void KeysAreTheHierarchys()
        {
            Assert.AreEqual(UiKey.Up, UiKeys.Of(KeyCode.UpArrow, false, false));
            Assert.AreEqual(UiKey.Down, UiKeys.Of(KeyCode.DownArrow, false, false));
            Assert.AreEqual(UiKey.Left, UiKeys.Of(KeyCode.LeftArrow, false, false));
            Assert.AreEqual(UiKey.Right, UiKeys.Of(KeyCode.RightArrow, false, false));
            Assert.AreEqual(UiKey.Home, UiKeys.Of(KeyCode.Home, false, false));
            Assert.AreEqual(UiKey.End, UiKeys.Of(KeyCode.End, false, false));
            Assert.AreEqual(UiKey.PageUp, UiKeys.Of(KeyCode.PageUp, false, false));
            Assert.AreEqual(UiKey.PageDown, UiKeys.Of(KeyCode.PageDown, false, false));
            Assert.AreEqual(UiKey.Enter, UiKeys.Of(KeyCode.Return, false, false));
            Assert.AreEqual(UiKey.Enter, UiKeys.Of(KeyCode.KeypadEnter, false, false));
            Assert.AreEqual(UiKey.Rename, UiKeys.Of(KeyCode.F2, false, false));
            Assert.AreEqual(UiKey.Delete, UiKeys.Of(KeyCode.Delete, false, false));
            Assert.AreEqual(UiKey.Delete, UiKeys.Of(KeyCode.Backspace, false, false));
            Assert.AreEqual(UiKey.Frame, UiKeys.Of(KeyCode.F, false, false));
            Assert.AreEqual(UiKey.Toggle, UiKeys.Of(KeyCode.Space, false, false));
            Assert.AreEqual(UiKey.None, UiKeys.Of(KeyCode.F, false, true), "Shift+F is the Scene view's");
            Assert.AreEqual(UiKey.None, UiKeys.Of(KeyCode.DownArrow, true, false), "Ctrl / Cmd with a key is a command of its own");
            Assert.AreEqual(UiKey.None, UiKeys.Of(KeyCode.Tab, false, false), "Tab stays the canvas's");
        }

        [Test]
        public void MovesStopAtTheEnds()
        {
            Assert.AreEqual(1, UiKeys.Step(UiKey.Down, 0, 5, 3));
            Assert.AreEqual(4, UiKeys.Step(UiKey.Down, 4, 5, 3));
            Assert.AreEqual(0, UiKeys.Step(UiKey.Up, 0, 5, 3));
            Assert.AreEqual(2, UiKeys.Step(UiKey.Up, 3, 5, 3));
            Assert.AreEqual(4, UiKeys.Step(UiKey.PageDown, 2, 5, 3));
            Assert.AreEqual(0, UiKeys.Step(UiKey.PageUp, 2, 5, 3));
            Assert.AreEqual(0, UiKeys.Step(UiKey.Home, 3, 5, 3));
            Assert.AreEqual(4, UiKeys.Step(UiKey.End, 1, 5, 3));
            Assert.AreEqual(2, UiKeys.Step(UiKey.Frame, 2, 5, 3), "A key that does not move leaves the pick");
        }

        [Test]
        public void WithNothingPickedDownTakesTheFirstAndUpTheLast()
        {
            Assert.AreEqual(0, UiKeys.Step(UiKey.Down, -1, 5, 3));
            Assert.AreEqual(4, UiKeys.Step(UiKey.Up, -1, 5, 3));
            Assert.AreEqual(-1, UiKeys.Step(UiKey.Down, -1, 0, 3), "An empty list picks nothing");
        }

        // root (open) > a (open) > a1, a2;  root > b (closed, holds);  root > c (leaf)
        static List<UiTreeRow> Rows() => new List<UiTreeRow>
        {
            new UiTreeRow(0, true, true),   // 0 root
            new UiTreeRow(1, true, true),   // 1 a
            new UiTreeRow(2, false, false), // 2 a1
            new UiTreeRow(2, false, false), // 3 a2
            new UiTreeRow(1, true, false),  // 4 b
            new UiTreeRow(1, false, false), // 5 c
        };

        [Test]
        public void LeftClosesAnOpenRowThenGoesToItsParent()
        {
            var move = UiKeys.Tree(UiKey.Left, 1, Rows(), 3);
            Assert.AreEqual(1, move.fold);
            Assert.IsFalse(move.open);
            Assert.AreEqual(1, move.pick);

            move = UiKeys.Tree(UiKey.Left, 3, Rows(), 3);
            Assert.AreEqual(-1, move.fold);
            Assert.AreEqual(1, move.pick, "a2's parent is a");

            move = UiKeys.Tree(UiKey.Left, 4, Rows(), 3);
            Assert.AreEqual(0, move.pick, "A closed row goes to its parent");

            move = UiKeys.Tree(UiKey.Left, 5, Rows(), 3);
            Assert.AreEqual(0, move.pick);

            var closedRoot = Rows();
            closedRoot[0] = new UiTreeRow(0, true, false);
            move = UiKeys.Tree(UiKey.Left, 0, closedRoot, 3);
            Assert.AreEqual(0, move.pick, "The root has no parent: it stays");
            Assert.AreEqual(-1, move.fold);
        }

        [Test]
        public void RightOpensAClosedRowThenGoesToItsFirstChild()
        {
            var move = UiKeys.Tree(UiKey.Right, 4, Rows(), 3);
            Assert.AreEqual(4, move.fold);
            Assert.IsTrue(move.open);
            Assert.AreEqual(4, move.pick);

            move = UiKeys.Tree(UiKey.Right, 1, Rows(), 3);
            Assert.AreEqual(-1, move.fold);
            Assert.AreEqual(2, move.pick, "An open row goes to its first child");

            move = UiKeys.Tree(UiKey.Right, 5, Rows(), 3);
            Assert.AreEqual(-1, move.fold);
            Assert.AreEqual(5, move.pick, "A leaf stays");
        }

        [Test]
        public void ATreeMovesAsAList()
        {
            Assert.AreEqual(3, UiKeys.Tree(UiKey.Down, 2, Rows(), 3).pick);
            Assert.AreEqual(5, UiKeys.Tree(UiKey.End, 0, Rows(), 3).pick);
            Assert.AreEqual(-1, UiKeys.Tree(UiKey.Down, 0, new List<UiTreeRow>(), 3).pick);
        }

        [Test]
        public void RevealScrollsOnlyAsFarAsItMust()
        {
            float row = UiTheme.RowHeight, view = row * 4;
            var scroll = new Vector2(0f, row * 2);
            UiKeys.Reveal(ref scroll, view, 3);
            Assert.AreEqual(row * 2, scroll.y, "A row in view leaves the scroll");
            UiKeys.Reveal(ref scroll, view, 0);
            Assert.AreEqual(0f, scroll.y, "A row above the view scrolls up to it");
            UiKeys.Reveal(ref scroll, view, 9);
            Assert.AreEqual(row * 10 - view, scroll.y, 1e-4f, "A row below the view scrolls down to it");
        }
    }
}
