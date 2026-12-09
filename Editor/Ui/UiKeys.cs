// UiKeys.cs — the keyboard of every list and tree in a tab, as Unity's Hierarchy and Project
// windows answer it: Up / Down move the pick a row, Page Up / Page Down a page, Home / End to the
// first and the last row; in a tree Left closes the picked row (or goes to its parent) and Right
// opens it (or goes to its first child), Alt with either the whole branch; Enter, F2, Delete,
// Space (tick the focused row of a list with ticks) and F (frame) are the tab's to answer.
//
//   var key = UiKeys.Read("Pivot.Tree");                  // after the rows were drawn
//   int next = UiKeys.Step(key, picked, rows.Count, UiKeys.Page(viewHeight));
//   if (next != picked) { Pick(next); UiKeys.Use("Pivot.Tree"); UiKeys.Reveal(ref scroll, viewHeight, next); }
//
// Which list hears the keys: the one last clicked (a row's click calls UiKeys.Claim; a press of the
// mouse anywhere else in the window lets go of it, as a click outside the Hierarchy does). While no
// list shown was clicked, the first list that reads a key hears the moves (Up, Down, a page, Home,
// End) and nothing else: F, Delete, F2, Enter and Left / Right stay with the canvas and the 3D view.
// A list calls Read on every event, the layout pass too: that is how it is seen drawn. A key is never read while a
// text field (a search, a rename, a number) has the keyboard, and the hub lets go of the list when
// the tab changes. Keys are read after the rows were drawn, as clicks are: what is on screen does
// not change in the middle of an event.
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>A key a list or a tree answers.</summary>
    internal enum UiKey
    {
        None,
        Up,
        Down,
        PageUp,
        PageDown,
        Home,
        End,
        /// <summary>Left arrow: in a tree, close the picked row or go to its parent.</summary>
        Left,
        /// <summary>Right arrow: in a tree, open the picked row or go to its first child.</summary>
        Right,
        /// <summary>Enter: the picked row's own action, where it has one.</summary>
        Enter,
        /// <summary>F2: rename the picked row, where it has a name to change.</summary>
        Rename,
        /// <summary>Delete (or Backspace): remove the picked rows, where the tab allows it.</summary>
        Delete,
        /// <summary>F: frame the picked row's object in the Scene view.</summary>
        Frame,
        /// <summary>Space: tick or untick the focused row, in a list whose rows carry ticks.</summary>
        Toggle,
    }

    /// <summary>One shown row of a tree, as the keys see it: its depth, whether it holds rows and whether those are shown.</summary>
    internal struct UiTreeRow
    {
        public int depth;
        public bool holds;
        public bool open;

        public UiTreeRow(int depth, bool holds, bool open)
        {
            this.depth = depth;
            this.holds = holds;
            this.open = open;
        }
    }

    /// <summary>What a key does to a tree: the row picked now and the row opened or closed (-1: none).</summary>
    internal struct UiTreeMove
    {
        public int pick;
        public int fold;
        public bool open;
    }

    internal static class UiKeys
    {
        // The list that was clicked last in the window; null while none was.
        static string owner;
        // The window's layout passes counted (BeginWindow), and the pass in which the owner was last drawn: a list the
        // window stopped drawing (another step, a fold closed) does not keep the keys from the lists still shown.
        static int pass, ownerPass;
        static bool viewUnderPointer;

        /// <summary>The list that hears the keys now, or null while none was clicked.</summary>
        internal static string Owner => owner;

        /// <summary>
        /// A click on a list's row: the list hears the keys from now on, and a text field that had the keyboard lets go of
        /// it, as a click in the Hierarchy does.
        /// </summary>
        internal static void Claim(string list)
        {
            owner = list;
            ownerPass = pass;
            if (GUIUtility.keyboardControl != 0) GUIUtility.keyboardControl = 0;
        }

        /// <summary>No list hears the keys until one is clicked or reads one (the hub calls it when the tab changes).</summary>
        internal static void Release() => owner = null;

        /// <summary>
        /// The window starts an event (the hub calls it first in OnGUI): a layout pass counts the lists drawn in it, and a
        /// press of the mouse lets go of the list clicked before (a click on a list's row claims it again while it is drawn).
        /// </summary>
        internal static void BeginWindow()
        {
            var e = Event.current;
            if (e == null) return;
            viewUnderPointer = false;
            if (e.type == EventType.Layout) pass++;
            else if (e.type == EventType.MouseDown) owner = null;
        }

        /// <summary>
        /// The pointer stands over the canvas or the 3D view in this event (the hub says so before it draws the columns):
        /// F frames there, not a list's row.
        /// </summary>
        internal static void ViewUnderPointer(bool over) => viewUnderPointer = over;

        /// <summary>Whether a key reaches the lists now: no text field has the keyboard.</summary>
        internal static bool Free => !EditorGUIUtility.editingTextField && GUIUtility.keyboardControl == 0;

        /// <summary>
        /// The key pressed for <paramref name="list"/> in this event: None unless a key went down, no text field has the
        /// keyboard and the list is the one clicked last (or none was). The caller that acts on it calls <see cref="Use"/>.
        /// </summary>
        internal static UiKey Read(string list)
        {
            var e = Event.current;
            if (e == null) return UiKey.None;
            if (list == owner && e.type == EventType.Layout)
            {
                ownerPass = pass;
                // The last press was on this list: a tick or a button of its row that took the keyboard gives it back, or
                // it would answer Space and the arrows itself before the list reads them.
                if (GUIUtility.keyboardControl != 0 && !EditorGUIUtility.editingTextField) GUIUtility.keyboardControl = 0;
            }
            if (e.type != EventType.KeyDown || EditorGUIUtility.editingTextField) return UiKey.None;
            var key = Of(e.keyCode, e.control || e.command, e.shift);
            if (key == UiKey.Frame && viewUnderPointer) return UiKey.None;
            if (owner == list) return key;
            if (GUIUtility.keyboardControl != 0) return UiKey.None;
            // A list that was not clicked hears only the moves, and only while no list shown was clicked: F, Delete, F2,
            // Enter and Left / Right stay with the canvas, the 3D view and the rest of the window.
            bool nobody = owner == null || ownerPass != pass;
            return nobody && Moves(key) ? key : UiKey.None;
        }

        /// <summary>The key a key code stands for (pure: the tests read it). Ctrl / Cmd with a key is a command of its own, never a list's.</summary>
        internal static UiKey Of(KeyCode code, bool actionKey, bool shift)
        {
            if (actionKey) return UiKey.None;
            switch (code)
            {
                case KeyCode.UpArrow: return UiKey.Up;
                case KeyCode.DownArrow: return UiKey.Down;
                case KeyCode.PageUp: return UiKey.PageUp;
                case KeyCode.PageDown: return UiKey.PageDown;
                case KeyCode.Home: return UiKey.Home;
                case KeyCode.End: return UiKey.End;
                case KeyCode.LeftArrow: return UiKey.Left;
                case KeyCode.RightArrow: return UiKey.Right;
                case KeyCode.Return:
                case KeyCode.KeypadEnter: return UiKey.Enter;
                case KeyCode.F2: return UiKey.Rename;
                case KeyCode.Delete:
                case KeyCode.Backspace: return UiKey.Delete;
                case KeyCode.F: return shift ? UiKey.None : UiKey.Frame;
                case KeyCode.Space: return UiKey.Toggle;
                default: return UiKey.None;
            }
        }

        /// <summary>The key was answered: the list hears the keys from now on, and nothing else in the window takes this one.</summary>
        internal static void Use(string list)
        {
            owner = list;
            ownerPass = pass;
            Event.current?.Use();
        }

        /// <summary>How many rows a page of a view this high holds (at least one).</summary>
        internal static int Page(float viewHeight) => Mathf.Max(1, Mathf.FloorToInt(viewHeight / UiTheme.RowHeight) - 1);

        /// <summary>
        /// The row picked after a key that moves the pick: a row up or down, a page, the first or the last; the same row for
        /// any other key. With no row picked (-1), Down and Home pick the first row, Up and End the last.
        /// </summary>
        internal static int Step(UiKey key, int picked, int count, int page)
        {
            if (count <= 0) return -1;
            page = Mathf.Max(1, page);
            bool none = picked < 0 || picked >= count;
            switch (key)
            {
                case UiKey.Up: return none ? count - 1 : Mathf.Max(0, picked - 1);
                case UiKey.Down: return none ? 0 : Mathf.Min(count - 1, picked + 1);
                case UiKey.PageUp: return none ? 0 : Mathf.Max(0, picked - page);
                case UiKey.PageDown: return none ? count - 1 : Mathf.Min(count - 1, picked + page);
                case UiKey.Home: return 0;
                case UiKey.End: return count - 1;
                default: return picked;
            }
        }

        /// <summary>Whether the key moves the pick through the rows (Up, Down, a page, Home, End).</summary>
        internal static bool Moves(UiKey key) => key >= UiKey.Up && key <= UiKey.End;

        /// <summary>
        /// What a key does to a tree of shown rows (each row's parent is the nearest row above it that stands less deep):
        /// the moves of a list, and Left / Right as in the Hierarchy. Left closes an open row, else picks its parent; Right
        /// opens a closed row that holds rows, else picks its first child.
        /// </summary>
        internal static UiTreeMove Tree(UiKey key, int picked, IReadOnlyList<UiTreeRow> rows, int page)
        {
            var move = new UiTreeMove { pick = picked, fold = -1 };
            int count = rows?.Count ?? 0;
            if (count == 0) { move.pick = -1; return move; }
            if (Moves(key)) { move.pick = Step(key, picked, count, page); return move; }
            if (picked < 0 || picked >= count || (key != UiKey.Left && key != UiKey.Right)) return move;
            var row = rows[picked];
            if (key == UiKey.Left)
            {
                if (row.holds && row.open) { move.fold = picked; move.open = false; return move; }
                for (int i = picked - 1; i >= 0; i--)
                    if (rows[i].depth < row.depth) { move.pick = i; break; }
                return move;
            }
            if (!row.holds) return move;
            if (!row.open) { move.fold = picked; move.open = true; return move; }
            if (picked + 1 < count && rows[picked + 1].depth > row.depth) move.pick = picked + 1;
            return move;
        }

        /// <summary>The scroll that shows row <paramref name="row"/> of a list of rows of one height, as little moved as it can be.</summary>
        internal static void Reveal(ref Vector2 scroll, float viewHeight, int row)
        {
            if (row < 0) return;
            float top = row * UiTheme.RowHeight, bottom = top + UiTheme.RowHeight;
            if (top < scroll.y) scroll.y = top;
            else if (viewHeight > UiTheme.RowHeight && bottom > scroll.y + viewHeight) scroll.y = bottom - viewHeight;
        }
    }
}
