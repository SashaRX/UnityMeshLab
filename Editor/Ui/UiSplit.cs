// UiSplit.cs — a divider between two panes that the user drags, and the sizes it
// leaves behind.
//
//   UiSplit.Vertical    between a pane on the left and one on the right
//   UiSplit.Horizontal  between a pane above and one below
//
// The divider is a thin line in a strip UiTheme.SplitWidth wide: the pointer turns
// into the resize arrows over it, a drag changes the size of the pane before it, a
// double click gives the pane its default size back. The caller clamps the size it is
// handed and keeps it: UiSizes holds a pane's size per project, like UiFolds a fold.
// UiColumns draws the divider of a full-window tab; a tab calls UiSplit itself only
// for panes of its own.
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static class UiSplit
    {
        static readonly int VerticalHash = "MeshLab.UiSplit.Vertical".GetHashCode();
        static readonly int HorizontalHash = "MeshLab.UiSplit.Horizontal".GetHashCode();

        // The drag in flight: where the pointer and the pane's size were when it began.
        static float startPointer, startSize;

        /// <summary>
        /// A divider in a horizontal layout; <paramref name="size"/> is the width of the pane on
        /// its left. True when the user changed it (a drag, or a double click back to
        /// <paramref name="reset"/>); <paramref name="released"/> when the change is over
        /// and the size is worth keeping.
        /// </summary>
        internal static bool Vertical(ref float size, float reset, out bool released) => Divider(true, ref size, reset, out released);

        /// <summary>As <see cref="Vertical"/>, in a vertical layout: the height of the pane above.</summary>
        internal static bool Horizontal(ref float size, float reset, out bool released) => Divider(false, ref size, reset, out released);

        static bool Divider(bool vertical, ref float size, float reset, out bool released)
        {
            released = false;
            Rect strip = vertical
                ? GUILayoutUtility.GetRect(UiTheme.SplitWidth, 0f, GUILayout.Width(UiTheme.SplitWidth), GUILayout.ExpandHeight(true))
                : GUILayoutUtility.GetRect(0f, UiTheme.SplitWidth, GUILayout.Height(UiTheme.SplitWidth), GUILayout.ExpandWidth(true));
            int id = GUIUtility.GetControlID(vertical ? VerticalHash : HorizontalHash, FocusType.Passive, strip);
            EditorGUIUtility.AddCursorRect(strip, vertical ? MouseCursor.ResizeHorizontal : MouseCursor.ResizeVertical);

            var e = Event.current;
            bool dragged = GUIUtility.hotControl == id;
            float pointer = vertical ? e.mousePosition.x : e.mousePosition.y;
            switch (e.GetTypeForControl(id))
            {
                case EventType.Repaint:
                    EditorGUI.DrawRect(Line(strip, vertical), dragged ? UiTheme.SplitDragged : UiTheme.Separator);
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

        // The line drawn in the middle of the strip, one pixel thick.
        static Rect Line(Rect strip, bool vertical) => vertical
            ? new Rect(Mathf.Floor(strip.center.x), strip.y, 1f, strip.height)
            : new Rect(strip.x, Mathf.Floor(strip.center.y), strip.width, 1f);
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
