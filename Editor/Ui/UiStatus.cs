// UiStatus.cs — a state shown the same way in every tab: an icon in the state's
// colour (✓ ! ✗ · ↻ … ⏭), a line of text after it, or a message that asks for action.
// Work in flight stands in the strip at the bottom of the window (UvToolHub), never in a tab.
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static class UiStatus
    {
        static GUIStyle iconStyle, lineStyle, iconLineStyle;

        static GUIStyle IconStyle
        {
            get
            {
                if (iconStyle == null)
                    iconStyle = new GUIStyle(EditorStyles.boldLabel) { alignment = TextAnchor.MiddleCenter };
                return iconStyle;
            }
        }

        static GUIStyle LineStyle
        {
            get
            {
                if (lineStyle == null)
                    lineStyle = new GUIStyle(EditorStyles.miniLabel) { wordWrap = true };
                return lineStyle;
            }
        }

        // Small text after an icon: lowered to the middle of the icon's cell, which is as tall as a row's button, so the
        // words stand on one line with the icon before them and with a switch beside them.
        static GUIStyle IconLineStyle
        {
            get
            {
                if (iconLineStyle == null)
                {
                    RectOffset padding = LineStyle.padding;
                    iconLineStyle = new GUIStyle(LineStyle)
                    {
                        padding = new RectOffset(padding.left, padding.right, padding.top + UiTheme.SmallTextDrop, padding.bottom),
                    };
                }
                return iconLineStyle;
            }
        }

        /// <summary>The state's icon in a fixed-width cell, so rows of a list line up.</summary>
        internal static void Icon(UiState state, string tooltip = null)
        {
            var previous = GUI.contentColor;
            GUI.contentColor = UiTheme.StateColor(state);
            GUILayout.Label(UiContent.Temp(UiTheme.Glyph(state), tooltip), IconStyle, GUILayout.Width(UiTheme.StateIconWidth));
            GUI.contentColor = previous;
        }

        /// <summary>The state's icon at a place of the caller's (over a row it draws itself). Call on repaint.</summary>
        internal static void Icon(Rect cell, UiState state)
        {
            var previous = GUI.contentColor;
            GUI.contentColor = UiTheme.StateColor(state);
            GUI.Label(cell, UiTheme.Glyph(state), IconStyle);
            GUI.contentColor = previous;
        }

        /// <summary>Small text in the state's colour at a place of the caller's: a row's numbers in a list it draws itself.</summary>
        internal static void Badge(Rect cell, UiState state, string text, string tooltip = null)
        {
            var previous = GUI.contentColor;
            GUI.contentColor = UiTheme.StateColor(state);
            GUI.Label(cell, UiContent.Temp(text, tooltip), EditorStyles.miniLabel);
            GUI.contentColor = previous;
        }

        /// <summary>
        /// A few words of small text that say what a pane or a group is for, or what a choice
        /// comes to: no state, nothing to act on.
        /// </summary>
        internal static void Note(string text, string tooltip = null)
        {
            if (string.IsNullOrEmpty(text)) return;
            GUILayout.Label(UiContent.Temp(text, tooltip), LineStyle);
            UiLandmarks.TextLast(text, LineStyle);
        }

        /// <summary>
        /// A square of a colour and what it stands for: the key to what a Scene view draws in
        /// a palette's colour (a probe's role, a kind of place). Never a state: that is an icon.
        /// <paramref name="small"/>: in small text, for the key in a Scene view's panel.
        /// </summary>
        internal static void Swatch(Color colour, string text, string tooltip = null, bool small = false)
        {
            float side = UiTheme.SwatchSize;
            // Not at the pane's very edge, where the first of a row would touch it.
            GUILayout.Space(UiTheme.RowGap);
            Rect cell = GUILayoutUtility.GetRect(side, EditorGUIUtility.singleLineHeight, GUILayout.Width(side));
            if (Event.current.type == EventType.Repaint)
                EditorGUI.DrawRect(new Rect(cell.x, cell.y + (cell.height - side) * .5f, side, side), colour);
            GUILayout.Label(UiContent.Temp(text, tooltip), small ? EditorStyles.miniLabel : EditorStyles.label, GUILayout.ExpandWidth(false));
            UiLandmarks.MarkLast(text, tooltip);
        }

        /// <summary>How tall <see cref="Line"/> stands in this width, for a bar that takes its height from its words.</summary>
        internal static float LineHeight(string text, float width) =>
            IconLineStyle.CalcHeight(new GUIContent(text), Mathf.Max(1f, width - UiTheme.StateIconWidth - IconStyle.margin.horizontal));

        /// <summary>An icon and a line of small text: what a step or a check found.</summary>
        internal static void Line(UiState state, string text, string tooltip = null)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                Icon(state, tooltip);
                GUILayout.Label(UiContent.Temp(text, tooltip), IconLineStyle);
                UiLandmarks.TextLast(text, IconLineStyle);
            }
        }

        /// <summary>
        /// A row's state in words, in the state's colour: the State column of a list. Of the <paramref name="picked"/> row it
        /// stands on the selection band, in a lighter colour.
        /// </summary>
        internal static void Text(UiState state, string text, float width, string tooltip = null, bool picked = false)
        {
            var previous = GUI.contentColor;
            GUI.contentColor = picked ? UiTheme.StateColorOnPicked(state) : UiTheme.StateColor(state);
            GUILayout.Label(UiContent.Temp(text, tooltip), GUILayout.Width(width));
            GUI.contentColor = previous;
        }

        // Unity's icon at the head of a message box.
        const float MessageIcon = 32f;

        /// <summary>
        /// A message box, for what the user has to act on. An explanation of a field is
        /// its tooltip, never a box. Nothing is drawn for an empty text.
        /// </summary>
        internal static void Message(UiState state, string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            EditorGUILayout.HelpBox(text, Box(state));
            UiLandmarks.TextLast(text, EditorStyles.helpBox, MessageIcon);
        }

        internal static MessageType Box(UiState state) => state switch
        {
            UiState.Error => MessageType.Error,
            UiState.Warning => MessageType.Warning,
            UiState.Stale => MessageType.Warning,
            _ => MessageType.Info,
        };

        /// <summary>The worst of two states, for a header that sums up its rows.</summary>
        internal static UiState Worst(UiState a, UiState b) => Rank(a) >= Rank(b) ? a : b;

        /// <summary>How much a state asks for a look: what a list ordered by its State column goes by.</summary>
        internal static int Rank(UiState state) => state switch
        {
            UiState.Error => 5,
            UiState.Warning => 4,
            UiState.Stale => 3,
            UiState.Running => 2,
            UiState.Ok => 1,
            _ => 0,
        };
    }
}
