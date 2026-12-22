// UiSetting.cs — a setting that explains itself: its field, a line under it that says what more or less of it does, and a
// band that lights up while the pointer is on it or its knob in the picture beside it is held (UiDiagram). The key names
// the setting to the picture; a setting with no picture has none. The tooltip keeps the detail the line has no room for.
using System;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>The bounds of a number and the step a slider or a knob moves it by.</summary>
    internal readonly struct UiRange
    {
        internal readonly float Min, Max, Step;

        internal UiRange(float min, float max, float step)
        {
            Min = min;
            Max = max;
            Step = step;
        }

        /// <summary>A value as a drag leaves it: on a step, inside the bounds.</summary>
        internal float Snap(float value) => Mathf.Clamp((float)Math.Round(Mathf.Round(value / Step) * (double)Step, 4), Min, Max);
    }

    internal static class UiSetting
    {
        /// <summary>A number on a slider, moved by the range's step; one the user has not touched stays as it was kept.</summary>
        internal static float Slider(string key, string label, string help, string tooltip, float value, UiRange range)
        {
            Row(key, help, () =>
            {
                float now = UiFields.Slider(label, tooltip ?? help, value, range.Min, range.Max);
                if (!Mathf.Approximately(now, value)) value = range.Snap(now);
            });
            return value;
        }

        internal static bool Check(string key, string label, string help, string tooltip, bool value)
        {
            Row(key, help, () => value = UiFields.Check(label, tooltip ?? help, value));
            return value;
        }

        internal static float Float(string label, string help, float value)
        {
            Row(null, help, () => value = UiFields.Float(label, help, value));
            return value;
        }

        internal static int Int(string label, string help, int value)
        {
            Row(null, help, () => value = UiFields.Int(label, help, value));
            return value;
        }

        /// <summary>One of several ways, as joined buttons after the label.</summary>
        internal static int Segments(string key, string label, string help, int value, GUIContent[] options)
        {
            Row(key, help, () =>
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    UiFields.Label(label, help);
                    value = UiActions.Segments(value, options);
                    GUILayout.FlexibleSpace();
                }
            });
            return value;
        }

        static void Row(string key, string help, Action field)
        {
            Rect row = EditorGUILayout.BeginVertical();
            if (key != null)
            {
                UiDiagram.Point(key, row);
                if (Event.current.type == EventType.Repaint && UiDiagram.IsHot(key))
                {
                    EditorGUI.DrawRect(row, UiTheme.TreeHover);
                    EditorGUI.DrawRect(new Rect(row.x, row.y, UiTheme.SettingBarWidth, row.height), UiTheme.DiagramMeasure);
                }
            }
            field();
            UiStatus.Note(help);
            EditorGUILayout.EndVertical();
            GUILayout.Space(UiTheme.RowGap);
        }
    }
}
