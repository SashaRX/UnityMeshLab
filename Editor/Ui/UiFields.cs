// UiFields.cs — a tab's settings at fixed widths: a 150 px label, then a 64 px number
// or a 180 px slider, popup, text or object field, and free space after it. A field
// never stretches to the window, so a row reads the same at 800 and at 1900 px. A
// check box whose label is longer than the label column moves right of its words.
//
// Every field takes its tooltip: the explanation of a setting lives there, not in a
// box under it.
using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static class UiFields
    {
        // The settings column being drawn, as wide as the user dragged it or the window left it (UiColumns); 0 outside one.
        static float column;

        /// <summary>
        /// The width of a wide field (a slider, popup, text or object field) now: the theme's, and more in a settings
        /// column wider than the default, so a column the user widens gives its fields the room.
        /// </summary>
        internal static float FieldWidth => FieldWidthIn(column);

        /// <summary>
        /// A wide field's width in a settings column this wide (0: no column): the theme's in a full-window tab's
        /// column, more in one dragged wider up to its limit; in a column narrower than a label and a field with
        /// their surround (a sidebar), what the label leaves, down to <see cref="UiTheme.FieldMinWidth"/>. A label
        /// narrower than a setting's own leaves more.
        /// </summary>
        internal static float FieldWidthIn(float columnWidth, float labelWidth = UiTheme.LabelWidth)
        {
            if (columnWidth <= 0f) return UiTheme.FieldWidth;
            if (columnWidth < UiTheme.SettingsMinWidth)
                return Mathf.Clamp(columnWidth - labelWidth - UiTheme.SettingsChrome, UiTheme.FieldMinWidth, UiTheme.FieldWidth);
            return Mathf.Clamp(UiTheme.FieldWidth + columnWidth - UiTheme.SettingsWidth, UiTheme.FieldWidth, UiTheme.FieldMaxWidth);
        }

        /// <summary>The fields drawn from here on stand in a column this wide; returns what to hand to <see cref="EndColumn"/>.</summary>
        internal static float BeginColumn(float width)
        {
            float outer = column;
            column = width;
            return outer;
        }

        /// <summary>The width of the settings column being drawn; outside one, the default.</summary>
        internal static float ColumnWidth => column > 0f ? column : UiTheme.SettingsWidth;

        internal static void EndColumn(float outer) => column = outer;

        /// <param name="landmark">The name the guide knows the setting by where its label is put together from parts; null for the label.</param>
        internal static void Label(string label, string tooltip, float width = UiTheme.LabelWidth, string landmark = null)
        {
            GUILayout.Label(UiContent.Temp(label, tooltip), GUILayout.Width(width));
            // The guide points at the setting with its field, not at the words alone.
            UiLandmarks.MarkLast(landmark ?? label, tooltip, FieldWidthIn(column, width), label);
        }

        internal static float Float(string label, string tooltip, float value)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                Label(label, tooltip);
                value = EditorGUILayout.FloatField(value, GUILayout.Width(UiTheme.NumberWidth));
                GUILayout.FlexibleSpace();
            }
            return value;
        }

        internal static int Int(string label, string tooltip, int value)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                Label(label, tooltip);
                value = EditorGUILayout.IntField(value, GUILayout.Width(UiTheme.NumberWidth));
                GUILayout.FlexibleSpace();
            }
            return value;
        }

        /// <summary>A number applied on Enter or when the field loses focus, for one that starts work when it changes.</summary>
        internal static float DelayedFloat(string label, string tooltip, float value)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                Label(label, tooltip);
                value = EditorGUILayout.DelayedFloatField(value, GUILayout.Width(UiTheme.NumberWidth));
                GUILayout.FlexibleSpace();
            }
            return value;
        }

        /// <summary>A whole number applied on Enter or when the field loses focus, for a count that starts work when it changes.</summary>
        internal static int DelayedInt(string label, string tooltip, int value)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                Label(label, tooltip);
                value = EditorGUILayout.DelayedIntField(value, GUILayout.Width(UiTheme.NumberWidth));
                GUILayout.FlexibleSpace();
            }
            return value;
        }

        /// <summary>A point or a rotation: x, y and z in a wide field.</summary>
        internal static Vector3 Vector(string label, string tooltip, Vector3 value)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                Label(label, tooltip);
                value = EditorGUILayout.Vector3Field(GUIContent.none, value, GUILayout.Width(FieldWidth));
                GUILayout.FlexibleSpace();
            }
            return value;
        }

        internal static bool Check(string label, string tooltip, bool value)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                // A box's label longer than the label column takes its own width: the box follows it, never cuts
                // its words ("Meshes without LODs in e…"); a short one keeps the column, its box in line with the fields.
                // In a column too narrow for the words on one line they wrap, the box still inside the column.
                GUIContent content = UiContent.Temp(label, tooltip);
                float text = GUI.skin.label.CalcSize(content).x;
                float width = CheckLabelWidthIn(column, text);
                GUILayout.Label(content, width < text ? EditorStyles.wordWrappedLabel : GUI.skin.label, GUILayout.Width(width));
                UiLandmarks.MarkLast(label, tooltip, UiTheme.CheckWidth);
                // The words turn the box as the box itself does: a press on them is what a reader of "tick it" does first.
                // With the left button alone, as on the box: a button of Unity's answers any.
                bool words;
                using (new EditorGUI.DisabledScope(Event.current.button != 0))
                    words = GUI.Button(GUILayoutUtility.GetLastRect(), GUIContent.none, GUIStyle.none);
                bool now = Box(value);
                if (words) now = !value;
                GUILayout.FlexibleSpace();
                if (now != value) UiLandmarks.Pressed(label);
                return now;
            }
        }

        /// <summary>
        /// A box to tick with its name to the right of it, <paramref name="width"/> px in all: for a row that is something
        /// to leave in or out (a step of a run) with words of its own after the name, where <see cref="Check"/> is a setting.
        /// </summary>
        internal static bool Tick(string label, string tooltip, bool value, float width)
        {
            bool now = EditorGUILayout.ToggleLeft(UiContent.Temp(label, tooltip), value, GUILayout.Width(width));
            UiLandmarks.MarkLast(label, tooltip);
            if (now != value) UiLandmarks.Pressed(label);
            return now;
        }

        /// <summary>
        /// The box of a row of a list, which has no words of its own: <paramref name="name"/> is what the guide calls it.
        /// <paramref name="mixed"/>: some of what it stands for is in and some is not; a click then takes all of it in.
        /// True only when it was clicked: a box showing a mixed value reads as off when it is merely drawn.
        /// </summary>
        internal static bool RowTick(ref bool on, string name, string tooltip, bool mixed = false)
        {
            EditorGUI.BeginChangeCheck();
            EditorGUI.showMixedValue = mixed;
            bool now = Box(on && !mixed);
            EditorGUI.showMixedValue = false;
            bool clicked = EditorGUI.EndChangeCheck();
            // A box without words shows no tooltip of its own: an empty label over it does.
            GUI.Label(GUILayoutUtility.GetLastRect(), UiContent.Temp("", tooltip));
            UiLandmarks.MarkLast(name, tooltip);
            if (!clicked) return false;
            on = mixed || now;
            UiLandmarks.Pressed(name);
            return true;
        }

        /// <summary>
        /// The width of a check box's label of words this wide in a settings column this wide (0: no column): the label
        /// column, more for longer words, and never so much that the box after it leaves the column (the words then wrap).
        /// </summary>
        internal static float CheckLabelWidthIn(float columnWidth, float textWidth)
        {
            float width = Mathf.Max(UiTheme.LabelWidth, textWidth);
            if (columnWidth <= 0f) return width;
            float room = columnWidth - UiTheme.CheckWidth - UiTheme.SettingsChrome;
            return Mathf.Min(width, Mathf.Max(UiTheme.LabelWidth, room));
        }

        /// <summary>
        /// The box of a setting, drawn at no indent: a label-less toggle moves its box right by the
        /// indent inside its <see cref="UiTheme.CheckWidth"/>, so under an indented section (a stage's
        /// settings in UV2 Transfer) the box fell outside its own rect and could not be clicked.
        /// </summary>
        static bool Box(bool value)
        {
            int indent = EditorGUI.indentLevel;
            EditorGUI.indentLevel = 0;
            try { return EditorGUILayout.Toggle(value, GUILayout.Width(UiTheme.CheckWidth)); }
            finally { EditorGUI.indentLevel = indent; }
        }

        /// <summary>A colour, alpha shown (a vertex colour's A is data).</summary>
        internal static Color Colour(string label, string tooltip, Color value)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                Label(label, tooltip);
                value = EditorGUILayout.ColorField(GUIContent.none, value, true, true, false, GUILayout.Width(FieldWidth));
                GUILayout.FlexibleSpace();
            }
            return value;
        }

        /// <summary>A colour ramp.</summary>
        internal static Gradient Ramp(string label, string tooltip, Gradient value)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                Label(label, tooltip);
                value = EditorGUILayout.GradientField(GUIContent.none, value, false, GUILayout.Width(FieldWidth));
                GUILayout.FlexibleSpace();
            }
            return value;
        }

        internal static float Slider(string label, string tooltip, float value, float min, float max)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                Label(label, tooltip);
                value = EditorGUILayout.Slider(value, min, max, GUILayout.Width(FieldWidth));
                GUILayout.FlexibleSpace();
            }
            return value;
        }

        /// <summary>
        /// A slider with a row button at its end, the two in a field's width: the row is as wide as any other
        /// field's and never pushes past the column. <paramref name="pressed"/> says the button was clicked.
        /// </summary>
        internal static float Slider(string label, string tooltip, float value, float min, float max,
            string action, string actionTooltip, out bool pressed)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                Label(label, tooltip);
                float button = UiActions.RowWidth(action, UiTheme.RowButtonWidth);
                float left = Mathf.Max(UiTheme.NumberWidth, FieldWidth - button - EditorGUIUtility.standardVerticalSpacing);
                // Too narrow for a bar, a slider leaves its place empty and shows the number at the far end of it.
                if (SliderHasBar(left)) value = EditorGUILayout.Slider(value, min, max, GUILayout.Width(left));
                else
                {
                    float typed = EditorGUILayout.FloatField(value, GUILayout.Width(left));
                    if (!Mathf.Approximately(typed, value)) value = Mathf.Clamp(typed, min, max);
                }
                pressed = UiActions.Row(action, actionTooltip, button);
                GUILayout.FlexibleSpace();
            }
            return value;
        }

        // What Unity's slider keeps for its bar at least, and the gap before the number: less room, and it draws no bar.
        const float SliderBarWidth = 60f, SliderGap = 5f;

        /// <summary>A slider this wide draws its bar beside its number.</summary>
        internal static bool SliderHasBar(float width) => width >= SliderBarWidth + SliderGap + EditorGUIUtility.fieldWidth;

        internal static int IntSlider(string label, string tooltip, int value, int min, int max)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                Label(label, tooltip);
                value = EditorGUILayout.IntSlider(value, min, max, GUILayout.Width(FieldWidth));
                GUILayout.FlexibleSpace();
            }
            return value;
        }

        internal static T Choice<T>(string label, string tooltip, T value) where T : Enum
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                Label(label, tooltip);
                value = (T)EditorGUILayout.EnumPopup(value, GUILayout.Width(FieldWidth));
                GUILayout.FlexibleSpace();
            }
            return value;
        }

        /// <param name="landmark">As in <see cref="Label"/>.</param>
        /// <param name="labelWidth">Less than a setting's own where a narrow column holds no field beside that.</param>
        internal static int Popup(string label, string tooltip, int index, string[] options, string landmark = null, float labelWidth = UiTheme.LabelWidth)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                Label(label, tooltip, labelWidth, landmark);
                index = EditorGUILayout.Popup(index, options, GUILayout.Width(FieldWidthIn(column, labelWidth)));
                GUILayout.FlexibleSpace();
            }
            return index;
        }

        /// <summary>A text applied on Enter or when the field loses focus, so typing does not start work per key.</summary>
        /// <param name="labelWidth">As in <see cref="Popup"/>.</param>
        internal static string Text(string label, string tooltip, string value, float labelWidth = UiTheme.LabelWidth)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                Label(label, tooltip, labelWidth);
                value = EditorGUILayout.DelayedTextField(value ?? "", GUILayout.Width(FieldWidthIn(column, labelWidth)));
                GUILayout.FlexibleSpace();
            }
            return value;
        }

        internal static T Object<T>(string label, string tooltip, T value, bool allowSceneObjects = true) where T : UnityEngine.Object
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                Label(label, tooltip);
                value = (T)EditorGUILayout.ObjectField(value, typeof(T), allowSceneObjects, GUILayout.Width(FieldWidth));
                GUILayout.FlexibleSpace();
            }
            return value;
        }

        /// <summary>
        /// A from–to pair inside a bound, in whole numbers (a share in percent, a count):
        /// a slider with two handles and both numbers, together as wide as a field.
        /// </summary>
        internal static void Range(string label, string tooltip, ref float low, ref float high, float min, float max, bool whole = true)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                Label(label, tooltip);
                EditorGUILayout.MinMaxSlider(ref low, ref high, min, max, GUILayout.Width(UiTheme.RangeSliderWidth + FieldWidth - UiTheme.FieldWidth));
                low = EditorGUILayout.FloatField(low, GUILayout.Width(UiTheme.SmallNumberWidth));
                high = EditorGUILayout.FloatField(high, GUILayout.Width(UiTheme.SmallNumberWidth));
                GUILayout.FlexibleSpace();
            }
            OrderRange(ref low, ref high, min, max, whole);
        }

        /// <summary>The search box of a list: one width in every tab, narrower only where the row has no room.</summary>
        internal static string Search(string text, string tooltip = "Shows only the rows whose name holds these words. Empty: all of them.")
        {
            text = EditorGUILayout.TextField(text ?? "", EditorStyles.toolbarSearchField,
                GUILayout.MinWidth(UiTheme.SearchMinWidth), GUILayout.MaxWidth(UiTheme.SearchWidth));
            UiLandmarks.MarkLast("Search", tooltip);
            return text;
        }

        internal static int Layers(string label, string tooltip, int mask)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                Label(label, tooltip);
                mask = LayerMaskField(mask);
                GUILayout.FlexibleSpace();
            }
            return mask;
        }

        /// <summary>A tag that may be left unset: the box ticked gives the tag chosen beside it, unticked "" (any tag).</summary>
        internal static string OptionalTag(string label, string tooltip, string tag)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                Label(label, tooltip);
                bool set = Box(!string.IsNullOrEmpty(tag));
                tag = set ? EditorGUILayout.TagField(string.IsNullOrEmpty(tag) ? UntaggedTag : tag, GUILayout.Width(OptionalFieldWidth)) : "";
                GUILayout.FlexibleSpace();
            }
            return tag;
        }

        /// <summary>A layer that may be left unset: the box ticked gives the layer chosen beside it, unticked -1 (any layer).</summary>
        internal static int OptionalLayer(string label, string tooltip, int layer)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                Label(label, tooltip);
                bool set = Box(layer >= 0);
                layer = set ? EditorGUILayout.LayerField(Mathf.Max(0, layer), GUILayout.Width(OptionalFieldWidth)) : -1;
                GUILayout.FlexibleSpace();
            }
            return layer;
        }

        const string UntaggedTag = "Untagged";

        // The field beside the box of an optional setting: the two together take a field's width.
        static float OptionalFieldWidth => FieldWidth - UiTheme.CheckWidth - EditorGUIUtility.standardVerticalSpacing;

        /// <summary>A list of words typed with commas between them ("door, gate").</summary>
        internal static List<string> Words(string label, string tooltip, List<string> words)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                Label(label, tooltip);
                string joined = JoinWords(words);
                string edited = EditorGUILayout.DelayedTextField(joined, GUILayout.Width(FieldWidth));
                GUILayout.FlexibleSpace();
                if (edited != joined) return ParseWords(edited);
            }
            return words ?? new List<string>();
        }

        /// <summary>
        /// A row of several short numbers under one label (Stand / Crouch / Jump): the
        /// body draws each with <see cref="Number"/>.
        /// </summary>
        internal static void NumberRow(string label, string tooltip, Action body)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                Label(label, tooltip, UiTheme.RowLabelWidth);
                body();
                GUILayout.FlexibleSpace();
            }
        }

        /// <summary>A short number with a small label, inside a <see cref="NumberRow"/>.</summary>
        internal static float Number(string label, float value)
        {
            GUILayout.Label(label, EditorStyles.miniLabel, GUILayout.Width(UiTheme.SmallLabelWidth));
            return EditorGUILayout.FloatField(value, GUILayout.Width(UiTheme.SmallNumberWidth));
        }

        /// <summary>A from–to pair as <see cref="Range"/> leaves it: whole, inside the bound, from not over to.</summary>
        internal static void OrderRange(ref float low, ref float high, float min, float max, bool whole = true)
        {
            high = Mathf.Clamp(whole ? Mathf.Round(high) : high, min, max);
            low = Mathf.Clamp(whole ? Mathf.Round(low) : low, min, high);
        }

        internal static string JoinWords(List<string> words) => words == null ? "" : string.Join(", ", words);

        internal static List<string> ParseWords(string text)
        {
            var result = new List<string>();
            if (string.IsNullOrEmpty(text)) return result;
            foreach (var part in text.Split(','))
            {
                string word = part.Trim();
                if (word.Length > 0) result.Add(word);
            }
            return result;
        }

        /// <summary>
        /// A layer mask as the mask of a popup that lists only the named layers:
        /// bit i of the result is the layer <paramref name="layers"/>[i].
        /// </summary>
        internal static int CompactMask(int mask, int[] layers)
        {
            int compact = 0;
            for (int i = 0; i < layers.Length; i++)
                if ((mask & (1 << layers[i])) != 0) compact |= 1 << i;
            return compact;
        }

        /// <summary>The reverse of <see cref="CompactMask"/>; the popup's Everything (-1) is every layer, named or not.</summary>
        internal static int ExpandMask(int compact, int[] layers)
        {
            if (compact == -1) return ~0;
            int mask = 0;
            for (int i = 0; i < layers.Length; i++)
                if ((compact & (1 << i)) != 0) mask |= 1 << layers[i];
            return mask;
        }

        /// <summary>
        /// The layer mask after the popup answered <paramref name="compact"/>: the mask itself
        /// while the popup changed nothing, so drawing the field never rewrites a setting;
        /// after a change the layers without a name stay as they were, unless the answer is
        /// Nothing or Everything.
        /// </summary>
        internal static int EditedMask(int mask, int compact, int[] layers)
        {
            if (compact == CompactMask(mask, layers)) return mask;
            if (compact == 0 || compact == -1) return ExpandMask(compact, layers);
            int named = ExpandMask(CompactMask(~0, layers), layers);
            return (mask & ~named) | ExpandMask(compact, layers);
        }

        static int LayerMaskField(int mask)
        {
            var names = UnityEditorInternal.InternalEditorUtility.layers;
            var layers = new int[names.Length];
            for (int i = 0; i < names.Length; i++) layers[i] = LayerMask.NameToLayer(names[i]);
            int compact = EditorGUILayout.MaskField(CompactMask(mask, layers), names, GUILayout.Width(FieldWidth));
            return EditedMask(mask, compact, layers);
        }
    }
}
