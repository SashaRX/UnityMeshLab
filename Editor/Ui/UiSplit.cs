// UiSplit.cs — a divider between two panes that the user drags, and the sizes it
// leaves behind.
//
//   UiSplit.Vertical    between a pane on the left and one on the right
//   UiSplit.Horizontal  between a pane above and one below
//
// The divider is a bar UiTheme.SplitWidth wide, darker than the panes, with a grip of
// dots in its middle, so that it is seen before the pointer finds it: it lights up
// under the pointer (which turns into the resize arrows) and takes the primary colour
// while it is dragged, its tooltip says what it does. A drag changes the size of the
// pane before it, a double click gives the pane its default size back. The caller clamps the size it is
// handed and keeps it: UiSizes holds a pane's size per project, like UiFolds a fold.
// UiColumns draws the divider of a full-window tab; a tab calls UiSplit itself only
// for panes of its own.
using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static class UiSplit
    {
        static readonly int VerticalHash = "MeshLab.UiSplit.Vertical".GetHashCode();
        static readonly int HorizontalHash = "MeshLab.UiSplit.Horizontal".GetHashCode();

        static readonly GUIContent Tip = new GUIContent(string.Empty, "Drag to resize the panes. Double-click for the default size.");

        // The drag in flight: where the pointer and the pane's size were when it began.
        static float startPointer, startSize;
        // The divider under the pointer, so that a move over it or off it repaints once.
        static int hovered;
        // The height two stacked panes share, by key, as measured at the last repaint.
        static readonly Dictionary<string, float> Totals = new Dictionary<string, float>();

        /// <summary>
        /// A divider in a horizontal layout; <paramref name="size"/> is the width of the pane on
        /// its left. True when the user changed it (a drag, or a double click back to
        /// <paramref name="reset"/>); <paramref name="released"/> when the change is over
        /// and the size is worth keeping.
        /// </summary>
        internal static bool Vertical(ref float size, float reset, out bool released) => Divider(true, ref size, reset, out released);

        /// <summary>As <see cref="Vertical"/>, in a vertical layout: the height of the pane above.</summary>
        internal static bool Horizontal(ref float size, float reset, out bool released) => Divider(false, ref size, reset, out released);

        /// <summary>
        /// Two panes one above the other with the divider between them: <paramref name="above"/>
        /// keeps its height (per project, under <paramref name="key"/>; <paramref name="initial"/>
        /// until the user drags), <paramref name="below"/> takes the rest. Each scrolls by itself.
        /// </summary>
        internal static void Stack(string key, float initial, Action above, Action below)
        {
            Totals.TryGetValue(key, out float total);
            float height = AboveHeightFor(UiSizes.Get(key, initial), total);
            Rect both = EditorGUILayout.BeginVertical(GUILayout.ExpandHeight(true));
            using (new EditorGUILayout.VerticalScope(GUILayout.Height(height)))
                above();
            bool changed = Horizontal(ref height, initial, out bool released);
            if (changed || released) UiSizes.Set(key, AboveHeightFor(height, total), released);
            using (new EditorGUILayout.VerticalScope(GUILayout.ExpandHeight(true)))
                below();
            EditorGUILayout.EndVertical();
            // The height both share is known once they were laid out: the upper pane is limited by it from the next draw on.
            if (Event.current.type == EventType.Repaint && both.height > 1f) Totals[key] = both.height;
        }

        /// <summary>
        /// The upper pane's height where both panes share <paramref name="total"/> (0: not measured
        /// yet): what the user asked for, each pane keeping UiTheme.PaneMinHeight.
        /// </summary>
        internal static float AboveHeightFor(float wanted, float total)
        {
            if (total <= 0f) return Mathf.Max(wanted, UiTheme.PaneMinHeight);
            float most = Mathf.Max(UiTheme.PaneMinHeight, total - UiTheme.SplitWidth - UiTheme.PaneMinHeight);
            return Mathf.Clamp(wanted, UiTheme.PaneMinHeight, most);
        }

        static bool Divider(bool vertical, ref float size, float reset, out bool released)
        {
            Rect strip = vertical
                ? GUILayoutUtility.GetRect(UiTheme.SplitWidth, 0f, GUILayout.Width(UiTheme.SplitWidth), GUILayout.ExpandHeight(true))
                : GUILayoutUtility.GetRect(0f, UiTheme.SplitWidth, GUILayout.Height(UiTheme.SplitWidth), GUILayout.ExpandWidth(true));
            return Divider(strip, vertical, ref size, reset, out released);
        }

        /// <summary>
        /// As <see cref="Vertical"/>, at a place of the window's own: between two areas a layout does not hold together.
        /// </summary>
        internal static bool VerticalAt(Rect strip, ref float size, float reset, out bool released) =>
            Divider(strip, true, ref size, reset, out released);

        static bool Divider(Rect strip, bool vertical, ref float size, float reset, out bool released)
        {
            released = false;
            int id = GUIUtility.GetControlID(vertical ? VerticalHash : HorizontalHash, FocusType.Passive, strip);
            EditorGUIUtility.AddCursorRect(strip, vertical ? MouseCursor.ResizeHorizontal : MouseCursor.ResizeVertical);
            GUI.Label(strip, Tip, GUIStyle.none);

            var e = Event.current;
            bool dragged = GUIUtility.hotControl == id;
            float pointer = vertical ? e.mousePosition.x : e.mousePosition.y;
            switch (e.GetTypeForControl(id))
            {
                case EventType.Repaint:
                    Paint(strip, vertical, dragged, hovered == id);
                    return false;
                case EventType.MouseMove:
                case EventType.MouseLeaveWindow:
                    Hover(id, e.type == EventType.MouseMove && strip.Contains(e.mousePosition));
                    return false;
                case EventType.MouseDown when e.button == 0 && strip.Contains(e.mousePosition):
                    e.Use();
                    if (e.clickCount > 1)
                    {
                        size = reset;
                        released = true;
                        HandleUtility.Repaint();
                        return true;
                    }
                    GUIUtility.hotControl = id;
                    startPointer = pointer;
                    startSize = size;
                    return false;
                case EventType.MouseDrag when dragged:
                    size = startSize + pointer - startPointer;
                    e.Use();
                    HandleUtility.Repaint();
                    return true;
                case EventType.MouseUp when dragged:
                    GUIUtility.hotControl = 0;
                    released = true;
                    e.Use();
                    HandleUtility.Repaint();
                    return false;
                default:
                    return false;
            }
        }

        // The bar over the whole strip and the grip in its middle.
        static void Paint(Rect strip, bool vertical, bool dragged, bool over)
        {
            Color bar = UiTheme.SplitBar;
            if (dragged) bar = UiTheme.SplitDragged;
            else if (over) bar = UiTheme.SplitHover;
            EditorGUI.DrawRect(strip, bar);
            Color grip = dragged || over ? UiTheme.SplitBar : UiTheme.SplitGrip;
            for (int i = 0; i < UiTheme.SplitGripDots; i++)
                EditorGUI.DrawRect(GripDot(strip, vertical, i), grip);
        }

        // A move onto the divider or off it repaints the window once; the moves between do not.
        static void Hover(int id, bool over)
        {
            if (over == (hovered == id)) return;
            if (over) hovered = id;
            else hovered = 0;
            HandleUtility.Repaint();
        }

        /// <summary>
        /// A dot of the grip: UiTheme.SplitGripDots of them in a row along the divider,
        /// around the middle of the strip.
        /// </summary>
        internal static Rect GripDot(Rect strip, bool vertical, int index)
        {
            float dot = UiTheme.SplitGripDot;
            float along = (index - (UiTheme.SplitGripDots - 1) * .5f) * 2f * dot;
            Vector2 centre = strip.center + (vertical ? new Vector2(0f, along) : new Vector2(along, 0f));
            return new Rect(Mathf.Round(centre.x - dot * .5f), Mathf.Round(centre.y - dot * .5f), dot, dot);
        }
    }

    /// <summary>The size of a pane the user set with a divider, kept per project under a key ("Tab.Pane").</summary>
    internal static class UiSizes
    {
        static readonly Dictionary<string, float> Known = new Dictionary<string, float>();

        internal static float Get(string key, float fallback)
        {
            if (Known.TryGetValue(key, out float size)) return size;
            size = EditorPrefs.GetFloat(PrefsKey(key), fallback);
            if (float.IsNaN(size) || float.IsInfinity(size)) size = fallback;
            Known[key] = size;
            return size;
        }

        /// <summary>
        /// The pane's size from now on. <paramref name="keep"/>: also for the next session;
        /// a drag passes it only when it ends, so the preferences are written once.
        /// </summary>
        internal static void Set(string key, float size, bool keep)
        {
            Known[key] = size;
            if (keep) EditorPrefs.SetFloat(PrefsKey(key), size);
        }

        /// <summary>Forgets a key: the pane goes back to its default size. For tests and a tab's Reset.</summary>
        internal static void Forget(string key)
        {
            Known.Remove(key);
            EditorPrefs.DeleteKey(PrefsKey(key));
        }

        internal static string PrefsKey(string key) => MeshLabWindowPreferences.Key("Size." + key);
    }
}
