// UiDiagram.cs — a picture beside the settings it explains, live: it is drawn from the settings' values, so it changes with
// them, and a setting's measure in it has a knob the user drags in place of the slider.
//
//   UiDiagram.Group   a line of words, the picture and its settings (UiSetting): side by side in a wide column, the
//                     picture above them in a narrow one
//   Box, Frame, Disc, Ring, Text, Measure   what a picture is made of
//   Knob, Switch      what the user drags or clicks in it
//
// A picture is drawn in its own units, UiTheme.DiagramWidth x DiagramHeight, whatever width it gets. The setting under
// the pointer, in its row or by its knob, is the hot one: its row lights up and so does its measure. All of it is drawn
// with GUI textures, never Handles, so a picture half scrolled out of a column is cut where the column ends.
using System;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal sealed class UiDiagram
    {
        static readonly int KnobHash = "MeshLab.UiDiagram.Knob".GetHashCode();
        static readonly UiDiagram Canvas = new UiDiagram();

        // The setting under the pointer or held, the group it stands in, and the one a move of the pointer has found.
        static string hot, hotGroup, found;
        static float startPointer, startValue;
        static GUIStyle textStyle;

        float scale = 1f;

        UiDiagram() { }

        internal static bool IsHot(string key) => key != null && hot == key;

        /// <summary>Whether a column this wide has the picture and its settings side by side.</summary>
        internal static bool Beside(float columnWidth) =>
            columnWidth >= UiTheme.DiagramWidth + UiTheme.DiagramGap + UiTheme.SettingsMinWidth + UiTheme.SettingsChrome;

        internal static void Group(string key, string words, Action<UiDiagram> picture, Action settings)
        {
            var type = Event.current.type;
            if (type == EventType.MouseMove) found = null;
            UiStatus.Note(words);
            float column = UiFields.ColumnWidth;
            if (Beside(column))
                using (new EditorGUILayout.HorizontalScope())
                {
                    Picture(UiTheme.DiagramWidth, picture);
                    GUILayout.Space(UiTheme.DiagramGap);
                    using (new EditorGUILayout.VerticalScope())
                        Settings(column - UiTheme.DiagramWidth - UiTheme.DiagramGap, settings);
                }
            else
            {
                Picture(Mathf.Min(UiTheme.DiagramWidth, column - UiTheme.SettingsChrome), picture);
                Settings(column, settings);
            }
            if (type == EventType.MouseMove) Heat(key, found);
            else if (type == EventType.MouseLeaveWindow) Heat(key, null);
        }

        static void Settings(float width, Action settings)
        {
            float outer = UiFields.BeginColumn(width);
            try { settings(); }
            finally { UiFields.EndColumn(outer); }
        }

        // The hot setting changes when the pointer finds one, or leaves the group that holds it; not while a knob is held.
        static void Heat(string group, string key)
        {
            if (GUIUtility.hotControl != 0 || key == null && hotGroup != group || key == hot) return;
            hot = key;
            hotGroup = key == null ? null : group;
            HandleUtility.Repaint();
        }

        /// <summary>A setting stands in this rect: a move of the pointer over it makes it the hot one.</summary>
        internal static void Point(string key, Rect rect)
        {
            if (Event.current.type == EventType.MouseMove && rect.Contains(Event.current.mousePosition)) found = key;
        }

        static void Picture(float width, Action<UiDiagram> picture)
        {
            float height = width * UiTheme.DiagramHeight / UiTheme.DiagramWidth;
            Rect rect = GUILayoutUtility.GetRect(width, height, GUILayout.Width(width), GUILayout.Height(height));
            if (Event.current.type == EventType.Layout) { picture(Canvas); return; }
            GUI.BeginClip(rect);
            try
            {
                Canvas.scale = width / UiTheme.DiagramWidth;
                Canvas.Box(new Rect(0f, 0f, UiTheme.DiagramWidth, UiTheme.DiagramHeight), UiTheme.DiagramBack);
                picture(Canvas);
            }
            finally
            {
                Canvas.scale = 1f;
                GUI.EndClip();
            }
        }

        static bool Painting => Event.current.type == EventType.Repaint;

        Rect Scaled(Rect rect) => new Rect(rect.x * scale, rect.y * scale, rect.width * scale, rect.height * scale);

        internal void Box(Rect rect, Color colour)
        {
            if (Painting) EditorGUI.DrawRect(Scaled(rect), colour);
        }

        internal void Frame(Rect rect, Color colour, float line = 1f)
        {
            if (Painting) Rounded(Scaled(rect), colour, line, 0f);
        }

        internal void Disc(Vector2 centre, float radius, Color colour)
        {
            if (Painting) Rounded(Around(centre, radius), colour, 0f, radius * scale);
        }

        internal void Ring(Vector2 centre, float radius, Color colour, float line = 1f)
        {
            if (Painting) Rounded(Around(centre, radius), colour, line, radius * scale);
        }

        Rect Around(Vector2 centre, float radius) => Scaled(new Rect(centre.x - radius, centre.y - radius, radius * 2f, radius * 2f));

        static void Rounded(Rect rect, Color colour, float line, float radius) =>
            GUI.DrawTexture(rect, Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0f, colour, line, radius);

        static GUIStyle TextStyle() => textStyle ??= new GUIStyle(EditorStyles.label)
            { fontSize = UiTheme.DiagramFontSize, padding = new RectOffset(), clipping = TextClipping.Overflow };

        /// <summary>Small words at a point: to its right, its left or around it, as the anchor says; on a plate where they stand over dots.</summary>
        internal void Text(Vector2 at, string words, TextAnchor anchor = TextAnchor.MiddleLeft, bool lit = false, bool plate = false)
        {
            if (!Painting) return;
            GUIStyle style = TextStyle();
            style.alignment = anchor;
            style.normal.textColor = lit ? UiTheme.DiagramMeasure : UiTheme.DiagramText;
            Vector2 size = style.CalcSize(UiContent.Temp(words));
            float x = at.x * scale;
            if (anchor == TextAnchor.MiddleCenter) x -= size.x * .5f;
            else if (anchor == TextAnchor.MiddleRight) x -= size.x;
            var place = new Rect(x, at.y * scale - size.y * .5f, size.x, size.y);
            if (plate) EditorGUI.DrawRect(new Rect(place.x - 2f, place.y, place.width + 4f, place.height), UiTheme.DiagramPlate);
            style.Draw(place, UiContent.Temp(words), false, false, false, false);
        }

        /// <summary>A setting's length between two points on one line across or down, thicker while the setting is hot.</summary>
        internal void Measure(string key, Vector2 from, Vector2 to)
        {
            float line = IsHot(key) ? 2f : 1f;
            bool down = Mathf.Approximately(from.x, to.x);
            Box(Rect.MinMaxRect(Mathf.Min(from.x, to.x), Mathf.Min(from.y, to.y), Mathf.Max(from.x, to.x) + (down ? line : 0f),
                Mathf.Max(from.y, to.y) + (down ? 0f : line)), UiTheme.DiagramMeasure);
        }

        // A knob is longer across its drag than along it: a handle, never taken for a dot.
        void Pill(Vector2 at, bool across, float half, Color colour)
        {
            float far = half + 3f;
            var size = across ? new Vector2(half, far) : new Vector2(far, half);
            Rounded(Scaled(new Rect(at - size, size * 2f)), colour, 0f, half * scale);
        }

        static void StartDrag(float pointer, float value)
        {
            startPointer = pointer;
            startValue = value;
        }

        /// <summary>
        /// The knob a setting's measure is dragged by, across or down; <paramref name="perUnit"/> is how far it stands for 1
        /// (negative: up or left is more). True while the drag changes the value.
        /// </summary>
        internal bool Knob(string key, Vector2 at, bool across, float perUnit, ref float value, UiRange range)
        {
            Rect grab = Around(at, UiTheme.DiagramKnob * 2f);
            int id = GUIUtility.GetControlID(KnobHash, FocusType.Passive, grab);
            EditorGUIUtility.AddCursorRect(grab, across ? MouseCursor.ResizeHorizontal : MouseCursor.ResizeVertical);
            Point(key, grab);
            var e = Event.current;
            float pointer = across ? e.mousePosition.x : e.mousePosition.y;
            switch (e.GetTypeForControl(id))
            {
                case EventType.Repaint:
                    bool lit = IsHot(key) || GUIUtility.hotControl == id;
                    float half = UiTheme.DiagramKnob + (lit ? 1f : 0f);
                    Pill(at, across, half + 1f, UiTheme.DiagramBack);
                    Pill(at, across, half, UiTheme.DiagramKnobRim);
                    Pill(at, across, half - 1.5f, UiTheme.DiagramMeasure);
                    return false;
                case EventType.MouseDown when e.button == 0 && grab.Contains(e.mousePosition):
                    GUIUtility.hotControl = id;
                    // A number being typed is taken before the knob changes it.
                    GUIUtility.keyboardControl = 0;
                    StartDrag(pointer, value);
                    e.Use();
                    return false;
                case EventType.MouseDrag when GUIUtility.hotControl == id:
                    float now = range.Snap(startValue + (pointer - startPointer) / (perUnit * scale));
                    bool changed = !Mathf.Approximately(now, value);
                    value = now;
                    GUI.changed |= changed;
                    e.Use();
                    HandleUtility.Repaint();
                    return changed;
                case EventType.MouseUp when GUIUtility.hotControl == id:
                    GUIUtility.hotControl = 0;
                    e.Use();
                    HandleUtility.Repaint();
                    return false;
                default:
                    return false;
            }
        }

        /// <summary>A thing in the picture that a click turns on and off with its setting.</summary>
        internal void Switch(string key, Rect rect, ref bool on)
        {
            Rect area = Scaled(rect);
            EditorGUIUtility.AddCursorRect(area, MouseCursor.Link);
            Point(key, area);
            if (IsHot(key)) Frame(rect, UiTheme.DiagramMeasure);
            if (GUI.Button(area, GUIContent.none, GUIStyle.none)) on = !on;
        }
    }
}
