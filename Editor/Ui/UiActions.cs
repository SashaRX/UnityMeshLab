// UiActions.cs — the buttons of Mesh Lab's tabs: three heights, coloured by role.
//
//   Primary  30 px, bold, one per screen: the action the tab exists for.
//   Button   24 px: a section's action.
//   Row      18 px mini: a button in a list or table row.
//   Chip     18 px mini toggle: what a list shows; Segments: one of several.
//
// Every one of them is a place the guide can point at (UiLandmarks), by its words.
//
// A button that cannot be pressed says why: pass the reason instead of a bare
// `enabled` and it becomes the tooltip (and, under the primary action, a line of text).
using System;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static class UiActions
    {
        static GUIStyle primaryStyle;

        static GUIStyle PrimaryStyle
        {
            get
            {
                if (primaryStyle == null)
                    primaryStyle = new GUIStyle(GUI.skin.button)
                    {
                        fontSize = UiTheme.PrimaryFontSize,
                        fontStyle = FontStyle.Bold,
                        fixedHeight = UiTheme.PrimaryHeight,
                    };
                return primaryStyle;
            }
        }

        /// <summary>
        /// The tab's main action. <paramref name="blockedBy"/> is what the user has to do
        /// first ("Select a LODGroup"): the button is off and the text stands under it.
        /// <paramref name="role"/>: <see cref="UiRole.Overwrite"/> for a main action that replaces the user's files.
        /// <paramref name="landmark"/>: the name the guide knows the button by where the words on it change with the
        /// settings ("Generate" of "Generate LOD1–LOD3"); the words themselves when it is not given.
        /// </summary>
        internal static bool Primary(string label, string tooltip, string blockedBy = null, UiRole role = UiRole.Primary, string landmark = null)
        {
            bool blocked = !string.IsNullOrEmpty(blockedBy);
            bool pressed;
            using (new EditorGUI.DisabledScope(blocked))
            using (new TintScope(role))
            {
                pressed = GUILayout.Button(Content(label, tooltip, blockedBy), PrimaryStyle);
                // Inside the scope: the mark says whether the button is on.
                UiLandmarks.MarkLast(landmark ?? label, tooltip, drawn: label);
            }
            if (blocked) GUILayout.Label(blockedBy, EditorStyles.wordWrappedMiniLabel);
            return Pressed(pressed && !blocked, label, landmark);
        }

        /// <summary>A section's action.</summary>
        internal static bool Button(string label, string tooltip, UiRole role = UiRole.Neutral, string blockedBy = null,
            params GUILayoutOption[] options)
        {
            using (new EditorGUI.DisabledScope(!string.IsNullOrEmpty(blockedBy)))
            using (new TintScope(role))
                return Pressed(Marked(GUILayout.Button(Content(label, tooltip, blockedBy), WithHeight(options, UiTheme.ActionHeight)), label, tooltip), label);
        }

        /// <summary>A button in a list or table row, <paramref name="width"/> wide or as wide as its words need.</summary>
        internal static bool Row(string label, string tooltip, float width, UiRole role = UiRole.Neutral, string blockedBy = null)
        {
            // Measured before the button takes its content: both use the one shared instance.
            width = RowWidth(label, width);
            using (new EditorGUI.DisabledScope(!string.IsNullOrEmpty(blockedBy)))
            using (new TintScope(role))
                return Pressed(Marked(GUILayout.Button(Content(label, tooltip, blockedBy), EditorStyles.miniButton,
                    GUILayout.Width(width), GUILayout.Height(UiTheme.RowButtonHeight)), label, tooltip), label);
        }

        /// <summary>How wide <see cref="Row"/> stands with these words: never so narrow that they are cut.</summary>
        internal static float RowWidth(string label, float width) =>
            Mathf.Max(width, EditorStyles.miniButton.CalcSize(UiContent.Temp(label, null)).x);

        // A press told to the hold meter (a hold that follows is named after the button) and to the guide.
        static bool Pressed(bool pressed, string label, string landmark = null)
        {
            if (!pressed) return false;
            UiHoldMeter.Pressed(label);
            UiLandmarks.Pressed(landmark ?? label);
            return true;
        }

        // The button just drawn as a place the guide can point at; its press handed on.
        static bool Marked(bool pressed, string label, string tooltip)
        {
            UiLandmarks.MarkLast(label, tooltip);
            return pressed;
        }

        /// <summary>
        /// A small toggle in the row over a list: a state the list shows, a layer of the
        /// Scene view. With a <paramref name="state"/> its text is in that state's colour, as
        /// the rows it lets through. As wide as its words, or <paramref name="width"/> where chips
        /// fill a row of a panel between them. True when it was switched.
        /// </summary>
        internal static bool Chip(ref bool on, string label, string tooltip, UiState? state = null, float width = 0f)
        {
            var previous = GUI.contentColor;
            if (state.HasValue) GUI.contentColor = on ? UiTheme.StateColorOnPicked(state.Value) : UiTheme.StateColor(state.Value);
            bool now = GUILayout.Toggle(on, UiContent.Temp(label, tooltip), EditorStyles.miniButton,
                GUILayout.Height(UiTheme.RowButtonHeight), width > 0f ? GUILayout.Width(width) : GUILayout.ExpandWidth(false));
            GUI.contentColor = previous;
            UiLandmarks.MarkLast(label, tooltip);
            if (now == on) return false;
            on = now;
            UiLandmarks.Pressed(label);
            return true;
        }

        static GUIStyle pickStyle;
        static GUIStyle PickStyle => pickStyle ??= new GUIStyle(EditorStyles.miniButton)
        {
            alignment = TextAnchor.MiddleLeft,
            clipping = TextClipping.Clip,
        };

        /// <summary>
        /// A row of a list that is picked by a click (pressed while picked), filling the width it is given and
        /// clipping its words rather than pushing the row wider. True when it was clicked.
        /// </summary>
        internal static bool Pick(bool on, string label, string tooltip)
        {
            bool now = GUILayout.Toggle(on, UiContent.Temp(label, tooltip), PickStyle,
                GUILayout.Height(UiTheme.RowButtonHeight), GUILayout.MinWidth(UiTheme.SwatchSize), GUILayout.ExpandWidth(true));
            return now != on;
        }

        /// <summary>
        /// One of several, as a row of joined small buttons with the chosen one pressed.
        /// Returns the chosen index: only a button just pressed changes it.
        /// </summary>
        internal static int Segments(int current, GUIContent[] options)
        {
            int pressed = SegmentPressed(current, options);
            return pressed < 0 ? current : pressed;
        }

        /// <summary>
        /// <see cref="Segments"/> for a choice the tab makes itself until the user makes it: returns
        /// the option clicked, the chosen one too (a click on it confirms it), or -1 for no click.
        /// <paramref name="blockedBy"/> holds, per option, why it cannot be chosen now (null: it can).
        /// </summary>
        internal static int SegmentPressed(int current, GUIContent[] options, string[] blockedBy = null)
        {
            int pressed = -1;
            for (int i = 0; i < options.Length; i++)
            {
                string blocked = blockedBy != null && i < blockedBy.Length ? blockedBy[i] : null;
                bool on = current == i;
                using (new EditorGUI.DisabledScope(!string.IsNullOrEmpty(blocked)))
                {
                    if (GUILayout.Toggle(on, Content(options[i].text, options[i].tooltip, blocked), SegmentStyle(i, options.Length),
                            GUILayout.Height(UiTheme.RowButtonHeight), GUILayout.ExpandWidth(false)) != on)
                        pressed = i;
                    UiLandmarks.MarkLast(options[i].text, options[i].tooltip);
                }
                if (pressed == i) UiLandmarks.Pressed(options[i].text);
            }
            return pressed;
        }

        static GUIStyle SegmentStyle(int index, int count)
        {
            if (count == 1) return EditorStyles.miniButton;
            if (index == 0) return EditorStyles.miniButtonLeft;
            return index == count - 1 ? EditorStyles.miniButtonRight : EditorStyles.miniButtonMid;
        }

        /// <summary>
        /// The tooltip of a button: what it does, and while it is off, why, first. Both stand there: a user who meets the
        /// button for the first time while it is off still wants to know what it is for.
        /// </summary>
        internal static string Tooltip(string tooltip, string blockedBy)
        {
            if (string.IsNullOrEmpty(blockedBy)) return tooltip;
            return string.IsNullOrEmpty(tooltip) || tooltip == blockedBy ? blockedBy : blockedBy + "\n\n" + tooltip;
        }

        static GUIContent Content(string label, string tooltip, string blockedBy) => UiContent.Temp(label, Tooltip(tooltip, blockedBy));

        static GUILayoutOption[] WithHeight(GUILayoutOption[] options, float height)
        {
            int count = options == null ? 0 : options.Length;
            var all = new GUILayoutOption[count + 1];
            if (count > 0) Array.Copy(options, all, count);
            all[count] = GUILayout.Height(height);
            return all;
        }

        /// <summary>
        /// Tints what is drawn inside by a role and puts the colour back after. For a
        /// control the helpers above do not cover (a toggle styled as a button).
        /// </summary>
        internal readonly struct TintScope : IDisposable
        {
            readonly Color previous;

            internal TintScope(UiRole role)
            {
                previous = GUI.backgroundColor;
                Color? tint = UiTheme.Tint(role);
                if (tint.HasValue) GUI.backgroundColor = tint.Value;
            }

            public void Dispose() => GUI.backgroundColor = previous;
        }
    }
}
