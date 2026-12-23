// UiToolbar.cs — the controls of a toolbar: small, joined, named in a word or a sign.
//
// A word that short explains nothing, so each takes a tooltip that says what it does, and
// each is a place the guide can point at (UiLandmarks) by its name. A control whose words
// say its value (a popup, a bar) is named apart from them.
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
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

        static GUIStyle barStyle;

        /// <summary>
        /// A bar that is dragged for a value from <paramref name="low"/> to <paramref name="high"/>, its words on it.
        /// True while the user drags it.
        /// </summary>
        internal static bool Bar(ref float value, float low, float high, string label, string name, string tooltip, float width, Color fill)
        {
            Rect rect = GUILayoutUtility.GetRect(width, UiTheme.ToolbarBarHeight, GUILayout.Width(width));
            rect.y += 2f;
            rect.height = UiTheme.ToolbarBarHeight - 2f;
            EditorGUI.DrawRect(rect, UiTheme.ToolbarBarTrack);
            EditorGUI.DrawRect(new Rect(rect.x, rect.y, rect.width * Mathf.InverseLerp(low, high, value), rect.height), fill);
            barStyle ??= new GUIStyle(EditorStyles.miniLabel) { alignment = TextAnchor.MiddleCenter, normal = { textColor = Color.white } };
            GUI.Label(rect, UiContent.Temp(label, tooltip), barStyle);
            Named(name, tooltip, rect);
            var input = Event.current;
            if (input.type != EventType.MouseDown && input.type != EventType.MouseDrag || !rect.Contains(input.mousePosition)) return false;
            value = Mathf.Lerp(low, high, Mathf.Clamp01((input.mousePosition.x - rect.x) / rect.width));
            input.Use();
            UiLandmarks.Pressed(name);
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
}
