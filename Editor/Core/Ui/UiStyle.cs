// UiStyle.cs — a text style of the interface kept between events. It is a copy of one of the editor's own, whose colours are
// those of the editor's theme: Unity goes over to the other theme and repaints without a script reload, and a copy kept in a
// plain static went on with light text on the light theme, and with dark text on the dark one.
//
//   static readonly UiStyle titleStyle = new UiStyle(() => new GUIStyle(EditorStyles.boldLabel) { fontSize = 14 });
//   static GUIStyle TitleStyle => titleStyle.Value;
using System;
using UnityEditor;
using UnityEngine;

namespace SashaRX.MeshLab
{
    internal sealed class UiStyle
    {
        readonly Func<GUIStyle> make;
        GUIStyle style;
        bool madeForPro;

        /// <summary><paramref name="make"/> runs when the style is first asked for in a theme, within an event.</summary>
        internal UiStyle(Func<GUIStyle> make) { this.make = make; }

        /// <summary>The style for the theme the editor has now.</summary>
        internal GUIStyle Value => For(EditorGUIUtility.isProSkin);

        /// <summary>The style kept, made anew when the last one was made for the other theme.</summary>
        internal GUIStyle For(bool proSkin)
        {
            if (style != null && madeForPro == proSkin) return style;
            madeForPro = proSkin;
            return style = make();
        }
    }
}
