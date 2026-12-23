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
    internal struct UiLandmark
    {
        /// <summary>The words on it, without what changes (<see cref="UiLandmarks.Key"/>), or the name the guide knows it by.</summary>
        internal string Key { get; private set; }
        /// <summary>The words as drawn.</summary>
        internal string Label { get; private set; }
        internal string Tooltip { get; private set; }
        /// <summary>Its place in the window: the part inside its column.</summary>
        internal Rect Rect { get; private set; }
        /// <summary>It is in view: not scrolled out of its column.</summary>
        internal bool OnScreen { get; private set; }
        /// <summary>The window drew it (the rows of tabs, the canvas's bars, the save buttons), not the tab.</summary>
        internal bool OfWindow { get; private set; }
        /// <summary>It answered the user when it was drawn; false for a control that is off.</summary>
        internal bool Enabled { get; private set; }
        /// <summary>The column of the window it stands in. The controls of one column are its neighbours.</summary>
        internal Rect Column { get; private set; }
        /// <summary>
        /// Of a title: the place in the list past the last control inside it, one past its own while it is closed. 0 while
        /// it is not known: what stands inside is then somewhere after it.
        /// </summary>
        internal int End { get; private set; }
        /// <summary>Of a title: what stands in it is not drawn until the user opens it.</summary>
        internal bool Closed { get; private set; }
        /// <summary>Of an open title: the end of what stands in it is out of view.</summary>
        internal bool CutOff { get; private set; }
        /// <summary>The layout placed it, so the layout also knows where what follows it ends.</summary>
        internal bool LaidOut { get; private set; }

        internal UiLandmark(string label, string tooltip, Rect rect, bool onScreen = true, bool ofWindow = false,
            bool enabled = true, Rect column = default, bool laidOut = false, string drawn = null) : this()
        {
            Key = UiLandmarks.Key(label);
            Label = drawn ?? label;
            Tooltip = tooltip;
            Rect = rect;
            OnScreen = onScreen;
            OfWindow = ofWindow;
            Enabled = enabled;
            Column = column;
            LaidOut = laidOut;
        }

        internal UiLandmark Ending(int end, bool closed = false, bool cutOff = false)
        {
            var title = this;
            title.End = end;
            title.Closed = closed;
            title.CutOff = cutOff;
            return title;
        }

        internal UiLandmark At(Rect rect, bool onScreen)
        {
            var moved = this;
            moved.Rect = rect;
            moved.OnScreen = onScreen;
            return moved;
        }
    }

    /// <summary>Where words to read stood at the last repaint: nothing to point at, only to be kept clear of.</summary>
    internal readonly struct UiTextPlace
    {
        /// <summary>Its place in the window: the part inside its column.</summary>
        internal Rect Rect { get; }
        /// <summary>The column of the window it stands in, as a control's (<see cref="UiLandmark.Column"/>).</summary>
        internal Rect Column { get; }

        internal UiTextPlace(Rect rect, Rect column)
        {
            Rect = rect;
            Column = column;
        }
    }

    internal static class UiLandmarks
    {
        // The marks of the repaint in progress and of the last one finished.
        static List<UiLandmark> drawing = new List<UiLandmark>();
        static List<UiLandmark> shown = new List<UiLandmark>();
        static List<UiTextPlace> drawingTexts = new List<UiTextPlace>();
        static List<UiTextPlace> shownTexts = new List<UiTextPlace>();
        static Vector2 origin;
        static Rect column;
        static bool ofWindow;
        // The control to scroll into view: its name, and how many of that name stand before it.
        static string reveal;
        static int revealAfter, revealSeen;
        // The title just scrolled in, until its box ends: its place in the list, and its rect in the group it stands in.
        static int revealing = -1;
        static Rect revealingAt;

        /// <summary>Marks are kept: the guide points at a control or tells about the one under the pointer.</summary>
        internal static bool Recording { get; private set; }

        /// <summary>The controls of the last repaint, in the order they were drawn.</summary>
        internal static IReadOnlyList<UiLandmark> Shown => shown;

        /// <summary>The words to read of the last repaint (<see cref="TextLast"/>).</summary>
        internal static IReadOnlyList<UiTextPlace> Texts => shownTexts;

        /// <summary>
        /// A button was pressed: its label's <see cref="Key"/> and where the pointer was, in the window; null for a press by
        /// the keyboard or a choice from a menu. Told while <see cref="Recording"/>.
        /// </summary>
        internal static event Action<string, Vector2?> PressedNow;

        /// <summary>
        /// Starts the window's pass: whether marks are kept in it. Called at the top of the window's OnGUI, outside
        /// every area, whose origin is then the window's. What is drawn first is the window's own (<see cref="DrawnByWindow"/>)
        /// and stands in <paramref name="first"/>, the rows of tabs.
        /// </summary>
        internal static void Begin(bool recording, Rect first)
        {
            Recording = recording;
            ofWindow = true;
            if (!recording)
            {
                if (shown.Count > 0) shown.Clear();
                shownTexts.Clear();
                drawing.Clear();
                drawingTexts.Clear();
                reveal = null;
                return;
            }
            origin = GUIUtility.GUIToScreenPoint(Vector2.zero);
            if (Event.current.type != EventType.Repaint) return;
            drawing.Clear();
            drawingTexts.Clear();
            revealSeen = 0;
            revealing = -1;
            column = first;
        }

        /// <summary>Whether what is drawn next is the window's own, or the tab's.</summary>
        internal static void DrawnByWindow(bool yes) => ofWindow = yes;

        /// <summary>The column drawn next, in the window: what is scrolled out of it is not on the screen.</summary>
        internal static void Column(Rect rect)
        {
            if (Recording) column = rect;
        }

        /// <summary>
        /// A column of the group being drawn, inside the one told before, until the scope ends: what a settings column
        /// scrolls stands over its foot, never under it.
        /// </summary>
        internal static ColumnScope ColumnOf(Rect rect)
        {
            if (!Recording || Event.current.type != EventType.Repaint) return default;
            var scope = new ColumnScope(column);
            column = Intersection(ToWindow(rect), column);
            return scope;
        }

        internal readonly struct ColumnScope : IDisposable
        {
            readonly Rect outer;
            readonly bool told;

            internal ColumnScope(Rect outer)
            {
                this.outer = outer;
                told = true;
            }

            public void Dispose()
            {
                if (told) Column(outer);
            }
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

        /// <summary>
        /// The window's pass is over: what was marked in it is what is shown. What is drawn outside a pass (another
        /// window, a panel in the Scene view) is never marked.
        /// </summary>
        internal static void End()
        {
            if (Recording && Event.current.type == EventType.Repaint)
            {
                (shown, drawing) = (drawing, shown);
                (shownTexts, drawingTexts) = (drawingTexts, shownTexts);
            }
            Recording = false;
        }

        /// <summary>
        /// What the layout placed last is words to read, <paramref name="words"/> in this style: a step may ask to read them,
        /// so what the guide draws over the tab keeps off them. <paramref name="before"/> px stand before the words, an icon.
        /// No control: never pointed at, never explained.
        /// </summary>
        internal static void TextLast(string words, GUIStyle style, float before = 0f)
        {
            if (!Recording || Event.current.type != EventType.Repaint || string.IsNullOrEmpty(words)) return;
            Rect rect = GUILayoutUtility.GetLastRect();
            // A label is as wide as its row: the empty rest of it is no words.
            rect.width = Mathf.Min(rect.width, before + style.CalcSize(UiContent.Temp(words, null)).x);
            Rect inside = InWindow(rect, out _);
            if (inside.width >= 1f && inside.height >= 1f) drawingTexts.Add(new UiTextPlace(inside, column));
        }

        /// <summary>
        /// Marks the control the layout placed last; <paramref name="more"/> px of what follows it are its own. Returns its
        /// place in the list, for <see cref="Ends"/>; -1 when nothing is marked. <paramref name="drawn"/>: the words on it
        /// where the guide knows it by another name.
        /// </summary>
        internal static int MarkLast(string label, string tooltip = null, float more = 0f, string drawn = null)
        {
            if (!Recording || Event.current.type != EventType.Repaint) return -1;
            Rect rect = GUILayoutUtility.GetLastRect();
            rect.width += more;
            return Mark(label, tooltip, rect, true, drawn);
        }

        /// <summary>
        /// Everything inside the title at <paramref name="mark"/> is drawn, or nothing is: it is <paramref name="closed"/>.
        /// Not said, it is told from the marks: a title with no control under it is closed, and so is one marked by hand (a
        /// group of tabs, a step of a list), which ends here only while another one is chosen.
        /// </summary>
        internal static void Ends(int mark, bool? closed = null)
        {
            if (mark < 0 || mark >= drawing.Count) return;
            bool shut = closed ?? (!drawing[mark].LaidOut || NothingUnder(drawing, mark)), cutOff = false;
            if (!shut && drawing[mark].LaidOut)
            {
                Rect end = LastLine();
                InWindow(end, out bool seen);
                cutOff = !seen;
                if (mark == revealing)
                {
                    // The end of the box first, then its title: a box taller than its column is read from its top.
                    GUI.ScrollTo(end);
                    GUI.ScrollTo(revealingAt);
                    revealing = -1;
                }
            }
            drawing[mark] = drawing[mark].Ending(drawing.Count, shut, cutOff);
        }

        /// <summary>No mark after a title stands under it: a button on the title's own row (Defaults) is there closed or open.</summary>
        internal static bool NothingUnder(IReadOnlyList<UiLandmark> marks, int title)
        {
            for (int i = title + 1; i < marks.Count; i++)
                if (marks[i].Rect.yMin >= marks[title].Rect.yMax - 1f) return false;
            return true;
        }

        // The lowest line of what the layout placed last: that may be a group taller than the column.
        static Rect LastLine()
        {
            Rect last = GUILayoutUtility.GetLastRect();
            float line = Mathf.Clamp(last.height, 1f, EditorGUIUtility.singleLineHeight);
            return new Rect(last.x, last.yMax - line, last.width, line);
        }

        /// <summary>
        /// Marks a control at <paramref name="rect"/> of the group being drawn; its place in the list, or -1. Marked where
        /// its button is off (inside its DisabledScope), it is known to be off.
        /// </summary>
        internal static int Mark(string label, string tooltip, Rect rect) => Mark(label, tooltip, rect, false);

        static int Mark(string label, string tooltip, Rect rect, bool laidOut, string drawn = null)
        {
            if (!Recording || Event.current.type != EventType.Repaint || string.IsNullOrEmpty(label)) return -1;
            Rect inside = InWindow(rect, out bool onScreen);
            var mark = new UiLandmark(label, tooltip, inside, onScreen, ofWindow, GUI.enabled, column, laidOut, drawn);
            if (mark.Key.Length == 0) return -1;
            if (reveal != null && reveal == mark.Key && revealSeen++ == revealAfter)
            {
                // The scroll view takes the new place on the window's next pass.
                GUI.ScrollTo(rect);
                reveal = null;
                revealing = drawing.Count;
                revealingAt = rect;
            }
            drawing.Add(mark);
            return drawing.Count - 1;
        }

        /// <summary>
        /// The row the layout placed last is the one of the name at <paramref name="mark"/>: all of it is its place, and
        /// what was marked since stands on it.
        /// </summary>
        internal static void EndsRow(int mark)
        {
            if (mark < 0 || mark >= drawing.Count) return;
            Rect row = InWindow(GUILayoutUtility.GetLastRect(), out bool onScreen);
            drawing[mark] = drawing[mark].At(row, onScreen).Ending(drawing.Count);
        }

        // A rect of the group being drawn as the part of it in its column, in the window.
        static Rect InWindow(Rect rect, out bool onScreen) => InColumn(ToWindow(rect), column, out onScreen);

        static Rect ToWindow(Rect rect) => new Rect(GUIUtility.GUIToScreenPoint(rect.position) - origin, rect.size);

        /// <summary>The part of a control in its column, and whether that is enough of it to be in view.</summary>
        internal static Rect InColumn(Rect rect, Rect column, out bool onScreen)
        {
            Rect inside = Intersection(rect, column);
            // Half of it hidden is not in view: a button cut by the column's edge is scrolled in.
            onScreen = inside.width >= rect.width * .5f && inside.height >= rect.height * .5f && inside.height >= 1f;
            return inside;
        }

        /// <summary>Tells that the control of this label was pressed.</summary>
        internal static void Pressed(string label)
        {
            if (!Recording || PressedNow == null) return;
            // The event is used by now and says no more what it was, only what it carried: a key, a menu's command, or
            // neither, which is the mouse.
            var e = Event.current;
            bool byMouse = e != null && e.keyCode == KeyCode.None && string.IsNullOrEmpty(e.commandName);
            PressedNow(Key(label), byMouse ? GUIUtility.GUIToScreenPoint(e.mousePosition) - origin : (Vector2?)null);
        }

        /// <summary>
        /// A press of <paramref name="key"/> at <paramref name="at"/> is one of the control a path leads to: a namesake
        /// elsewhere in the window is not. A press without a place is told by its name alone.
        /// </summary>
        internal static bool IsPressOf(IReadOnlyList<UiLandmark> marks, IReadOnlyList<string> path, string key, Vector2? at)
        {
            int found = Find(marks, path, out bool reached);
            return found >= 0 && reached && marks[found].Key == key && (at == null || marks[found].Rect.Contains(at.Value));
        }

        /// <summary>
        /// Scrolls the control at <paramref name="mark"/> of <see cref="Shown"/> into view when it is drawn next, a title
        /// with the box under it: the caller repaints the window.
        /// </summary>
        internal static void Reveal(int mark)
        {
            if (mark < 0 || mark >= shown.Count) return;
            reveal = shown[mark].Key;
            revealAfter = 0;
            for (int i = 0; i < mark; i++)
                if (shown[i].Key == reveal) revealAfter++;
        }

        /// <summary>
        /// The deepest control of a path that is drawn: "Fine-tuning > Max Triangles" is the field while its fold is open
        /// and the fold while it is closed. <paramref name="reached"/> says the last of the path was found.
        /// </summary>
        internal static bool Find(IReadOnlyList<UiLandmark> marks, IReadOnlyList<string> path, out UiLandmark found, out bool reached)
        {
            int at = Find(marks, path, out reached);
            found = at < 0 ? default : marks[at];
            return at >= 0;
        }

        /// <summary><see cref="Find(IReadOnlyList{UiLandmark}, IReadOnlyList{string}, out UiLandmark, out bool)"/> as a place in the list; -1 for none.</summary>
        internal static int Find(IReadOnlyList<UiLandmark> marks, IReadOnlyList<string> path, out bool reached)
        {
            reached = false;
            int count = path?.Count ?? 0;
            // Each title of the path narrows where the next is looked for: a namesake over it, or past its end, is another's.
            int title = -1, from = 0, to = marks.Count;
            for (int i = 0; i < count; i++)
            {
                int at = IndexOf(marks, Key(path[i]), from, to);
                if (at < 0) return title;
                title = at;
                from = at + 1;
                if (marks[at].End > 0) to = Math.Min(to, marks[at].End);
            }
            reached = title >= 0;
            return title;
        }

        static int IndexOf(IReadOnlyList<UiLandmark> marks, string key, int from, int to)
        {
            for (int i = from; i < to; i++)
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
        /// A label as it is compared: what stands before a colon, a bracket, a quoted name or a ▸, without rich text, digits that count
        /// something, an ellipsis or a star, in lower case. "Fix 3 meshes" and "Fix 12 meshes" are one control, and
        /// "Fix N meshes" names it on a page. A setting each LOD has ("LOD2 pixel error") is one control too, whichever
        /// LOD it stands for; a level's own button ("LOD2") is not.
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
                if (EndsName(c) || c == '\'' && (i == 0 || char.IsWhiteSpace(label[i - 1])))
                {
                    if (key.Length > 0) break;
                    continue;
                }
                if (IsNoise(label, i)) continue;
                if (char.IsWhiteSpace(c)) { space = key.Length > 0; continue; }
                if (space) { key.Append(' '); space = false; }
                key.Append(char.ToLowerInvariant(c));
            }
            return OfAnyLod(key.ToString());
        }

        // "lod2 pixel error" as "lod pixel error"; "lod2" alone, and "lod2–lod3", as they are.
        static string OfAnyLod(string key)
        {
            const string Lod = "lod";
            if (!key.StartsWith(Lod, StringComparison.Ordinal)) return key;
            int at = Lod.Length;
            while (at < key.Length && char.IsDigit(key[at])) at++;
            return at > Lod.Length && at < key.Length && key[at] == ' ' ? Lod + key.Substring(at) : key;
        }

        static bool StartsTag(string label, int at) =>
            label[at] == '<' && at + 1 < label.Length && (char.IsLetter(label[at + 1]) || label[at + 1] == '/');

        static bool EndsName(char c) => c == ':' || c == '(' || c == '\u25B8' || c == '\n';

        static bool IsNoise(string label, int at)
        {
            char c = label[at];
            if (c == '\u2026' || c == '*' || c == '.' && at == label.Length - 1) return true;
            if (c == 'N') return !LetterAt(label, at - 1) && !LetterAt(label, at + 1);
            return char.IsDigit(c) && !PartOfAWord(label, at);
        }

        static bool LetterAt(string label, int at) => at >= 0 && at < label.Length && char.IsLetterOrDigit(label[at]);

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
