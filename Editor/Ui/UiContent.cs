// UiContent.cs — the label of a control drawn now, without a GUIContent made for it on every event.
//
// Each layer helper (a button, a field's label, a status line) drew through a new GUIContent, made on every event
// of every frame for every control. A control takes its content's text and tooltip while it is called and keeps
// nothing, so one instance serves them all: the content of one call, never held past it and never two in one call.
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static class UiContent
    {
        static readonly GUIContent temp = new GUIContent();

        /// <summary>A label for the one control called with it now; the next call takes it back.</summary>
        internal static GUIContent Temp(string text, string tooltip = null)
        {
            temp.text = text;
            temp.tooltip = tooltip;
            temp.image = null;
            return temp;
        }

        /// <summary>An image with its tooltip for the one control called with it now.</summary>
        internal static GUIContent Temp(Texture image, string tooltip)
        {
            temp.text = null;
            temp.tooltip = tooltip;
            temp.image = image;
            return temp;
        }
    }
}
