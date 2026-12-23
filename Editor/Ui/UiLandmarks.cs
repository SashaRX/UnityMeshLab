// UiLandmarks.cs — where the interface's controls stand in the window now, by the words
// on them, so that the guide can point at one ("press Check all") and tell what the one
// under the pointer does.
//
// The helpers of this layer mark each control they draw (UiActions, UiFields, UiSection,
// UiStageRow, UiCheckRow, UiSteps); a tab calls Mark itself only for a control it draws
// by hand. Nothing is kept while nobody asks (Recording off, the usual case): a mark is
// then one comparison.
//
// A control is found by its label, not by an id in code: the label is what a lesson says
// and what the user looks for, and Tools~/check_guide.py holds every lesson and page to
// the labels the tabs draw. The part of a label that changes (a count, what stands past a
// colon or in brackets) is left out of the comparison (Key).
using System;
using System.Collections.Generic;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>A control as it was drawn at the last repaint.</summary>
    internal readonly struct UiLandmark
    {
        /// <summary>The words on it, without what changes (<see cref="UiLandmarks.Key"/>).</summary>
        internal readonly string Key;
        /// <summary>The words as drawn.</summary>
        internal readonly string Label;
        internal readonly string Tooltip;
        /// <summary>Its place in the window: the part inside its column.</summary>
        internal readonly Rect Rect;
        /// <summary>It is in view: not scrolled out of its column.</summary>
        internal readonly bool OnScreen;

        internal UiLandmark(string label, string tooltip, Rect rect, bool onScreen = true)
        {
            Key = UiLandmarks.Key(label);
            Label = label;
            Tooltip = tooltip;
            Rect = rect;
            OnScreen = onScreen;
        }
    }

    internal static class UiLandmarks
    {
        // The marks of the repaint in progress and of the last one finished.
        static List<UiLandmark> drawing = new List<UiLandmark>();
        static List<UiLandmark> shown = new List<UiLandmark>();
        static Vector2 origin;
        static Rect column;
        static string reveal;

        /// <summary>Marks are kept: the guide points at a control or tells about the one under the pointer.</summary>
        internal static bool Recording { get; private set; }

        /// <summary>The controls of the last repaint, in the order they were drawn.</summary>
        internal static IReadOnlyList<UiLandmark> Shown => shown;

        /// <summary>A button was pressed: its label's <see cref="Key"/>. Told while <see cref="Recording"/>.</summary>
        internal static event Action<string> PressedNow;

        /// <summary>
        /// Starts the window's pass: whether marks are kept in it. Called at the top of the window's OnGUI, outside
        /// every area, whose origin is then the window's.
        /// </summary>
        internal static void Begin(bool recording, Rect window)
        {
            Recording = recording;
            if (!recording)
            {
                if (shown.Count > 0) shown.Clear();
                drawing.Clear();
                reveal = null;
                return;
            }
            if (Event.current.type != EventType.Repaint) return;
            drawing.Clear();
            origin = GUIUtility.GUIToScreenPoint(Vector2.zero);
            column = window;
        }

        /// <summary>The column drawn next, in the window: what is scrolled out of it is not on the screen.</summary>
        internal static void Column(Rect rect)
        {
            if (Recording) column = rect;
        }

        /// <summary>Nothing drawn inside is marked: the guide's own buttons are no part of the tab it explains.</summary>
        internal static OffScope Off() => new OffScope(Recording);

        internal readonly struct OffScope : IDisposable
        {
            readonly bool outer;

            internal OffScope(bool recording)
            {
                outer = recording;
                Recording = false;
            }

            public void Dispose() => Recording = outer;
        }

        /// <summary>The window's pass is over: what was marked in it is what is shown.</summary>
        internal static void End()
        {
            if (Recording && Event.current.type == EventType.Repaint) (shown, drawing) = (drawing, shown);
        }

        /// <summary>Marks the control the layout placed last; <paramref name="more"/> px of what follows it are its own.</summary>
        internal static void MarkLast(string label, string tooltip = null, float more = 0f)
        {
            if (!Recording || Event.current.type != EventType.Repaint) return;
            Rect rect = GUILayoutUtility.GetLastRect();
            rect.width += more;
            Mark(label, tooltip, rect);
        }

        /// <summary>Marks a control at <paramref name="rect"/> of the group being drawn.</summary>
        internal static void Mark(string label, string tooltip, Rect rect)
        {
            if (!Recording || Event.current.type != EventType.Repaint || string.IsNullOrEmpty(label)) return;
            Vector2 at = GUIUtility.GUIToScreenPoint(rect.position) - origin;
            Rect inside = Intersection(new Rect(at, rect.size), column);
            // Half of it hidden is not in view: a button cut by the column's edge is scrolled in.
            bool onScreen = inside.width >= rect.width * .5f && inside.height >= rect.height * .5f && inside.height >= 1f;
            var mark = new UiLandmark(label, tooltip, inside, onScreen);
            if (mark.Key.Length == 0) return;
            if (reveal != null && reveal == mark.Key)
            {
                // The scroll view takes the new place on the window's next pass.
                GUI.ScrollTo(rect);
                reveal = null;
            }
            drawing.Add(mark);
        }

        /// <summary>Tells that the control of this label was pressed.</summary>
        internal static void Pressed(string label)
        {
            if (Recording) PressedNow?.Invoke(Key(label));
        }

        /// <summary>Scrolls the control of this <see cref="Key"/> into view when it is drawn next: the caller repaints the window.</summary>
        internal static void Reveal(string key) => reveal = key;

        /// <summary>
        /// The deepest control of a path that is drawn: "Fine-tuning > Max Triangles" is the field while its fold is open
        /// and the fold while it is closed. <paramref name="reached"/> says the last of the path was found.
        /// </summary>
        internal static bool Find(IReadOnlyList<UiLandmark> marks, IReadOnlyList<string> path, out UiLandmark found, out bool reached)
        {
            found = default;
            reached = false;
            for (int i = (path?.Count ?? 0) - 1; i >= 0; i--)
            {
                // What stands before it in the path tells two controls of one name apart: the one drawn after it.
                int from = i > 0 ? IndexOf(marks, Key(path[i - 1]), 0) : -1;
                string key = Key(path[i]);
                int at = IndexOf(marks, key, from + 1);
                if (at < 0 && from >= 0) at = IndexOf(marks, key, 0);
                if (at < 0) continue;
                found = marks[at];
                reached = i == path.Count - 1;
                return true;
            }
            return false;
        }

        static int IndexOf(IReadOnlyList<UiLandmark> marks, string key, int from)
        {
            for (int i = from; i < marks.Count; i++)
                if (marks[i].Key == key) return i;
            return -1;
        }

        /// <summary>The smallest control in view under a point of the window: a button on a row is told before the row.</summary>
        internal static bool At(IReadOnlyList<UiLandmark> marks, Vector2 point, out UiLandmark found)
        {
            found = default;
            float least = float.MaxValue;
            for (int i = 0; i < marks.Count; i++)
            {
                Rect rect = marks[i].Rect;
                float area = rect.width * rect.height;
                if (!marks[i].OnScreen || area > least || !rect.Contains(point)) continue;
                least = area;
                found = marks[i];
            }
            return least < float.MaxValue;
        }

        /// <summary>
        /// A label as it is compared: what stands before a colon, a bracket or a ▸, without rich text, digits that count
        /// something, an ellipsis or a star, in lower case. "Fix 3 meshes" and "Fix 12 meshes" are one control.
        /// </summary>
        internal static string Key(string label)
        {
            if (string.IsNullOrEmpty(label)) return "";
            var key = new StringBuilder(label.Length);
            bool tag = false, space = false;
            for (int i = 0; i < label.Length; i++)
            {
                char c = label[i];
                if (tag) { tag = c != '>'; continue; }
                if (StartsTag(label, i)) { tag = true; continue; }
                if (EndsName(c))
                {
                    if (key.Length > 0) break;
                    continue;
                }
                if (IsNoise(label, i)) continue;
                if (char.IsWhiteSpace(c)) { space = key.Length > 0; continue; }
                if (space) { key.Append(' '); space = false; }
                key.Append(char.ToLowerInvariant(c));
            }
            return key.ToString();
        }

        static bool StartsTag(string label, int at) =>
            label[at] == '<' && at + 1 < label.Length && (char.IsLetter(label[at + 1]) || label[at + 1] == '/');

        static bool EndsName(char c) => c == ':' || c == '(' || c == '\u25B8' || c == '\n';

        static bool IsNoise(string label, int at)
        {
            char c = label[at];
            if (c == '\u2026' || c == '*' || c == '.' && at == label.Length - 1) return true;
            return char.IsDigit(c) && !PartOfAWord(label, at);
        }

        // "UV2", "LOD0", "3D": the digit is the name's. "12 meshes": a count.
        static bool PartOfAWord(string label, int at)
        {
            int from = at, to = at;
            while (from > 0 && char.IsDigit(label[from - 1])) from--;
            while (to < label.Length - 1 && char.IsDigit(label[to + 1])) to++;
            return from > 0 && char.IsLetter(label[from - 1]) || to < label.Length - 1 && char.IsLetter(label[to + 1]);
        }

        static Rect Intersection(Rect a, Rect b)
        {
            float x = Mathf.Max(a.xMin, b.xMin), y = Mathf.Max(a.yMin, b.yMin);
            return new Rect(x, y, Mathf.Max(0f, Mathf.Min(a.xMax, b.xMax) - x), Mathf.Max(0f, Mathf.Min(a.yMax, b.yMax) - y));
        }
    }
}
