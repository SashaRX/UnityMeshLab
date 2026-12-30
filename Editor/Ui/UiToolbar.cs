// UiToolbar.cs — the controls of a toolbar: small, joined, named in a word or a sign.
//
// A word that short explains nothing, so each takes a tooltip that says what it does, and
// each is a place the guide can point at (UiLandmarks) by its name. A control whose words
// say its value (a popup, a bar) is named apart from them.
//
// A toolbar of several parts goes on in a further row where one has no room for them
// (UiToolbarRows): a row cut at the window's edge hides its last controls.
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace SashaRX.MeshLab
{
    internal static class UiToolbar
    {
        /// <summary>
        /// A button; as wide as its words, or <paramref name="width"/>. <paramref name="name"/> is what the guide calls it
        /// where the words on it are a sign; <paramref name="blockedBy"/> is why it is off, and it is on without one.
        /// </summary>
        internal static bool Button(string label, string tooltip, float width = 0f, string name = null, string blockedBy = null)
        {
            using (new EditorGUI.DisabledScope(!string.IsNullOrEmpty(blockedBy)))
            {
                bool pressed = GUILayout.Button(UiContent.Temp(label, UiActions.Tooltip(tooltip, blockedBy)), EditorStyles.toolbarButton, Wide(width));
                return Marked(pressed, name ?? label, tooltip);
            }
        }

        /// <summary>A button of a row where one is chosen, pressed in while it is. True when it was pressed.</summary>
        internal static bool Pick(bool on, string label, string tooltip, float width = 0f)
        {
            bool pressed = GUILayout.Toggle(on, UiContent.Temp(label, tooltip), EditorStyles.toolbarButton, Wide(width)) != on;
            return Marked(pressed, label, tooltip);
        }

        /// <summary>
        /// Something shown or not. <paramref name="name"/> is what the guide calls it where the words on it are a sign.
        /// </summary>
        internal static bool Toggle(bool on, string label, string tooltip, float width = 0f, string name = null)
        {
            bool now = GUILayout.Toggle(on, UiContent.Temp(label, tooltip), EditorStyles.toolbarButton, Wide(width));
            Marked(now != on, name ?? label, tooltip);
            return now;
        }

        /// <summary>One of several: the words are the choice, <paramref name="name"/> is what is chosen.</summary>
        internal static int Popup(int current, string[] options, string name, string tooltip, float width)
        {
            int now = EditorGUILayout.Popup(current, options, EditorStyles.toolbarPopup, GUILayout.Width(width));
            Rect rect = GUILayoutUtility.GetLastRect();
            // A popup shows no tooltip of its own: an empty label over it does.
            GUI.Label(rect, UiContent.Temp("", tooltip));
            Named(name, tooltip, rect);
            if (now != current) UiLandmarks.Pressed(name);
            return now;
        }

        static readonly int BarHash = "MeshLab.UiToolbar.Bar".GetHashCode();
        static readonly UiStyle barStyle = new UiStyle(() => new GUIStyle(EditorStyles.miniLabel) { alignment = TextAnchor.MiddleCenter, normal = { textColor = Color.white } });

        /// <summary>
        /// A bar that is dragged for a value from <paramref name="low"/> to <paramref name="high"/>, its words on it.
        /// True while the user drags it.
        /// </summary>
        internal static bool Bar(ref float value, float low, float high, string label, string name, string tooltip, float width, Color fill)
        {
            Rect rect = GUILayoutUtility.GetRect(width, UiTheme.ToolbarBarHeight, GUILayout.Width(width));
            rect.y += 2f;
            rect.height = UiTheme.ToolbarBarHeight - 2f;
            int id = GUIUtility.GetControlID(BarHash, FocusType.Passive, rect);
            EditorGUI.DrawRect(rect, UiTheme.ToolbarBarTrack);
            EditorGUI.DrawRect(new Rect(rect.x, rect.y, rect.width * Mathf.InverseLerp(low, high, value), rect.height), fill);
            GUI.Label(rect, UiContent.Temp(label, tooltip), barStyle.Value);
            Named(name, tooltip, rect);
            var input = Event.current;
            switch (input.GetTypeForControl(id))
            {
                // A drag that began elsewhere (the view moved with the middle button) passes over the bar; one that began
                // on it stays the bar's wherever the pointer goes, so that both ends are reached.
                case EventType.MouseDown when input.button == 0 && GUIUtility.hotControl == 0 && rect.Contains(input.mousePosition):
                    GUIUtility.hotControl = id;
                    UiLandmarks.Pressed(name);
                    break;
                case EventType.MouseDrag when GUIUtility.hotControl == id:
                    break;
                case EventType.MouseUp when GUIUtility.hotControl == id:
                    GUIUtility.hotControl = 0;
                    input.Use();
                    return false;
                default:
                    return false;
            }
            value = Mathf.Lerp(low, high, Mathf.Clamp01((input.mousePosition.x - rect.x) / rect.width));
            input.Use();
            return true;
        }

        static GUILayoutOption Wide(float width) => width > 0f ? GUILayout.Width(width) : GUILayout.ExpandWidth(false);

        static bool Marked(bool pressed, string label, string tooltip)
        {
            UiLandmarks.MarkLast(label, tooltip);
            if (pressed) UiLandmarks.Pressed(label);
            return pressed;
        }

        static void Named(string name, string tooltip, Rect rect) => UiLandmarks.Mark(name, tooltip, rect);
    }

    /// <summary>
    /// A toolbar in parts, each kept whole: a part the row has no room for starts a further row. <see cref="Begin"/>, the
    /// first part's controls, <see cref="Next"/> before each further part, <see cref="End"/>. How wide a part is shows once
    /// it is drawn, so the rows are those of the last repaint, settled on the layout pass alone: the event after it draws
    /// the same controls.
    /// </summary>
    internal sealed class UiToolbarRows
    {
        readonly List<float> widths = new List<float>();
        readonly List<bool> starts = new List<bool>(), wanted = new List<bool>();
        float room, from, known;
        int part;
        // The toolbar being drawn, for the controls a tab adds to one of the window's.
        static UiToolbarRows drawn;

        /// <summary>Begins the toolbar in a place <paramref name="width"/> px wide; 0 keeps every part on one row.</summary>
        internal void Begin(float width)
        {
            room = RoomIn(width);
            if (Event.current.type == EventType.Layout) Settle(widths, room, starts);
            part = 0;
            known = 0f;
            NowDrawn(this);
            BeginRow();
        }

        static float RoomIn(float width) => width > 0f ? Mathf.Max(1f, width - EditorStyles.toolbar.padding.horizontal) : 0f;

        static void NowDrawn(UiToolbarRows rows) => drawn = rows;

        /// <summary>
        /// How many rows the toolbar takes in a place <paramref name="width"/> px wide: asked before <see cref="Begin"/> by
        /// one that stands in an area of its own, whose height is given before anything is drawn in it.
        /// </summary>
        internal int RowsIn(float width)
        {
            if (Event.current.type == EventType.Layout) Settle(widths, RoomIn(width), starts);
            int rows = 1;
            foreach (bool start in starts)
                if (start) rows++;
            return rows;
        }

        /// <summary><see cref="Next"/> of the toolbar being drawn, for what a tab adds to it; nothing outside of one.</summary>
        internal static void NextPart() => drawn?.Next();

        void BeginRow()
        {
            EditorGUILayout.BeginHorizontal(EditorStyles.toolbar);
            // A part that begins a further row is measured from the row's edge and a px more, so that it never reads narrower
            // there than behind the part before it: it would go up a row and down again at every repaint.
            from = part == 0 ? EditorStyles.toolbar.padding.left : -1f;
        }

        void EndRow()
        {
            // A part at the row's far end is held there by the space before it: another after it would bring it to the middle.
            if (known <= 0f) GUILayout.FlexibleSpace();
            EditorGUILayout.EndHorizontal();
        }

        /// <summary>
        /// The next part follows. <paramref name="width"/> is how wide it is where that cannot be read from what is drawn:
        /// for one that stands at the row's far end, a flexible space before it.
        /// </summary>
        internal void Next(float width = 0f)
        {
            Measure();
            part++;
            bool further = part < starts.Count && starts[part];
            if (further) EndRow();
            known = width;
            if (further) BeginRow();
        }

        /// <summary>Ends the toolbar. True when its parts take other rows by now: the caller draws the window again.</summary>
        internal bool End()
        {
            Measure();
            EndRow();
            NowDrawn(null);
            if (Event.current.type != EventType.Repaint) return false;
            if (widths.Count > part + 1) widths.RemoveRange(part + 1, widths.Count - part - 1);
            Settle(widths, room, wanted);
            return TakesOtherRows(wanted, starts);
        }

        /// <summary>
        /// Whether the parts begin rows elsewhere than they were drawn: a further row whose only part is gone counts too, its
        /// place is still held.
        /// </summary>
        internal static bool TakesOtherRows(IReadOnlyList<bool> wanted, IReadOnlyList<bool> shown)
        {
            for (int i = 0; i < Mathf.Max(wanted.Count, shown.Count); i++)
                if ((i < wanted.Count && wanted[i]) != (i < shown.Count && shown[i])) return true;
            return false;
        }

        // How far the part drawn last reaches from the one before it, on Repaint.
        void Measure()
        {
            float end = GUILayoutUtility.GetRect(0f, 1f, GUILayout.Width(0f)).xMax;
            if (Event.current.type != EventType.Repaint) return;
            while (widths.Count <= part) widths.Add(0f);
            widths[part] = known > 0f ? known : Mathf.Max(0f, end - from);
            from = end;
        }

        /// <summary>Which parts of these widths start a further row in a place <paramref name="room"/> px wide.</summary>
        internal static void Settle(IReadOnlyList<float> widths, float room, List<bool> starts)
        {
            starts.Clear();
            float taken = 0f;
            foreach (float width in widths)
            {
                bool start = room > 0f && taken > 0f && width > 0f && taken + width > room;
                starts.Add(start);
                taken = start ? width : taken + width;
            }
        }
    }
}
