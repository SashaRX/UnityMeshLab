// UiTree.cs — a tree of objects drawn as Unity's Hierarchy draws it: the scene-visibility eye in the
// left gutter (seen while the row is under the cursor or the object is hidden), the indent, the
// foldout arrow, the object's icon and its name; the picked row on the selection band (blue while
// the window has the focus, grey without it), the row under the cursor lit.
//
//   var parts = UiTree.Layout(row, depth);
//   UiTree.Band(parts, picked, hovered, focused);
//   if (UiTree.Eye(parts.eye, UiTree.EyeOf(go), hovered)) UiTree.ToggleHidden(go, Event.current.alt);
//   open = UiTree.Foldout(parts.fold, open);
//   UiTree.Label(parts, UiTree.Icon("GameObject Icon"), content, note, picked, focused, bold);
//
// The eye is Unity's own scene visibility (SceneVisibilityManager): what it hides is hidden in the
// Scene view and the Hierarchy shows the same eye. A click hides or shows the object with all below
// it, Alt + click the object alone, as in the Hierarchy.
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace SashaRX.MeshLab
{
    internal static class UiTree
    {
        /// <summary>An object's scene visibility as its eye shows it: Mixed when what is below it is not all alike.</summary>
        internal enum Visibility { None, Visible, VisibleMixed, Hidden, HiddenMixed }

        /// <summary>The places of one row: the eye's gutter, the foldout arrow, the icon, the name, the band behind them.</summary>
        internal struct Parts
        {
            public Rect row, band, eye, fold, icon, label;
        }

        static readonly Dictionary<(string name, bool proSkin), Texture> icons = new Dictionary<(string, bool), Texture>();
        static readonly UiStyle name = new UiStyle(() => new GUIStyle(EditorStyles.label) { padding = new RectOffset(0, 0, 0, 0) });
        static readonly UiStyle nameBold = new UiStyle(() => new GUIStyle(name.Value) { fontStyle = FontStyle.Bold });
        static readonly UiStyle picked = new UiStyle(() => NameIn(UiTheme.TreePickedText));
        static readonly UiStyle pickedBold = new UiStyle(() => new GUIStyle(picked.Value) { fontStyle = FontStyle.Bold });
        static readonly UiStyle note = new UiStyle(() => NameIn(UiTheme.TreeNote));

        static GUIStyle NameIn(Color text)
        {
            var style = new GUIStyle(name.Value);
            style.normal.textColor = style.hover.textColor = text;
            return style;
        }

        /// <summary>The row cut into its places: the eye's gutter first, then the indent of its depth.</summary>
        internal static Parts Layout(Rect row, int depth)
        {
            var eye = new Rect(row.x, row.y, UiTheme.CheckWidth, row.height);
            float x = eye.xMax + depth * UiTheme.TreeIndent;
            var fold = new Rect(x, row.y, UiTheme.CheckWidth, row.height);
            float side = Mathf.Min(UiTheme.TreeIconSize, row.height);
            var icon = new Rect(fold.xMax, row.y + (row.height - side) * .5f, side, side);
            float left = icon.xMax + UiTheme.RowGap;
            return new Parts
            {
                row = row,
                band = new Rect(eye.xMax, row.y, Mathf.Max(0f, row.xMax - eye.xMax), row.height),
                eye = eye,
                fold = fold,
                icon = icon,
                label = new Rect(left, row.y, Mathf.Max(0f, row.xMax - left), row.height),
            };
        }

        /// <summary>The band behind the row: the selection's colour on the picked row, a light wash on the row under the cursor.</summary>
        internal static void Band(Parts parts, bool isPicked, bool hovered, bool focused)
        {
            if (Event.current.type != EventType.Repaint) return;
            if (isPicked) EditorGUI.DrawRect(parts.band, UiTheme.TreePicked(focused));
            else if (hovered) EditorGUI.DrawRect(parts.band, UiTheme.TreeHover);
        }

        /// <summary>The foldout arrow of a row that holds rows; answers whether it is open now.</summary>
        internal static bool Foldout(Rect rect, bool open) => EditorGUI.Foldout(rect, open, GUIContent.none, false);

        /// <summary>The icon and the name, the note after the name quieter; the name white on the focused selection, as in the Hierarchy.</summary>
        internal static void Label(Parts parts, Texture icon, GUIContent content, string noteText, bool isPicked, bool focused, bool bold)
        {
            if (icon != null && Event.current.type == EventType.Repaint) GUI.DrawTexture(parts.icon, icon, ScaleMode.ScaleToFit);
            var style = (isPicked && focused ? bold ? pickedBold : picked : bold ? nameBold : name).Value;
            var rect = parts.label;
            if (string.IsNullOrEmpty(noteText))
            {
                GUI.Label(rect, content, style);
                return;
            }
            float width = Mathf.Min(style.CalcSize(content).x, rect.width);
            GUI.Label(new Rect(rect.x, rect.y, width, rect.height), content, style);
            var rest = new Rect(rect.x + width, rect.y, Mathf.Max(0f, rect.width - width), rect.height);
            GUI.Label(rest, new GUIContent(noteText, content.tooltip), (isPicked && focused ? picked : note).Value);
        }

        /// <summary>
        /// The eye in the gutter: drawn while the object is hidden (or holds hidden objects) or the row is under the cursor;
        /// answers a click. Visibility.None draws nothing and takes no click.
        /// </summary>
        const string EyeTooltipEnd = " in the Scene view, with everything below it (Alt + click: the object alone)";
        const string ShowTooltip = "Show" + EyeTooltipEnd, HideTooltip = "Hide" + EyeTooltipEnd;

        internal static bool Eye(Rect rect, Visibility state, bool hovered)
        {
            if (state == Visibility.None) return false;
            bool overEye = rect.Contains(Event.current.mousePosition);
            bool shown = hovered || state != Visibility.Visible;
            Texture image = null;
            if (shown)
            {
                string icon = state switch
                {
                    Visibility.Hidden => "scenevis_hidden",
                    Visibility.HiddenMixed => "scenevis_hidden-mixed",
                    Visibility.VisibleMixed => "scenevis_visible-mixed",
                    _ => "scenevis_visible",
                };
                image = Icon(overEye ? icon + "_hover" : icon);
            }
            bool hidden = state == Visibility.Hidden || state == Visibility.HiddenMixed;
            return GUI.Button(rect, UiContent.Temp(image, hidden ? ShowTooltip : HideTooltip), GUIStyle.none);
        }

        /// <summary>An object's scene visibility, Mixed when the objects below it are not all as it is.</summary>
        internal static Visibility VisibilityOf(GameObject go)
        {
            if (go == null) return Visibility.None;
            var scene = SceneVisibilityManager.instance;
            bool hidden = scene.IsHidden(go);
            bool alike = go.transform.childCount == 0 || (hidden ? scene.AreAllDescendantsHidden(go) : scene.AreAllDescendantsVisible(go));
            return hidden ? alike ? Visibility.Hidden : Visibility.HiddenMixed
                : alike ? Visibility.Visible : Visibility.VisibleMixed;
        }

        /// <summary>Hides a shown object or shows a hidden one, with everything below it unless alone.</summary>
        internal static void ToggleHidden(GameObject go, bool alone)
        {
            if (go == null) return;
            var scene = SceneVisibilityManager.instance;
            if (scene.IsHidden(go)) scene.Show(go, !alone);
            else scene.Hide(go, !alone);
        }

        /// <summary>A built-in editor icon by name (one the editor has: the Hierarchy's own), read once for each theme.</summary>
        internal static Texture Icon(string iconName)
        {
            var key = (iconName, EditorGUIUtility.isProSkin);
            if (icons.TryGetValue(key, out var found)) return found;
            // IconContent picks the skin's and the screen's version itself (d_, @2x).
            var texture = EditorGUIUtility.IconContent(iconName).image;
            icons[key] = texture;
            return texture;
        }
    }
}
