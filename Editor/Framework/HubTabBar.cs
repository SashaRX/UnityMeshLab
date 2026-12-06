// HubTabBar.cs — the hub's row of tabs in a window too narrow for all of them.
//
// The row scrolls sideways. What keeps every tab in reach is here, as plain numbers
// the hub draws from: the scroll offset that shows the active tab, the offset after
// a turn of the mouse wheel, and whether the row overflows at all (then the hub adds
// a menu of every tab at the row's end).
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static class HubTabBar
    {
        /// <summary>The width of the menu button that lists every tab while the row overflows.</summary>
        internal const float MenuWidth = 22f;

        /// <summary>Points a notch of the mouse wheel moves the row.</summary>
        internal const float WheelStep = 40f;

        /// <summary>The tabs need more room than the row has.</summary>
        internal static bool Overflows(float contentWidth, float rowWidth) => contentWidth > rowWidth + .5f;

        /// <summary>A scroll offset the row can have: from its start to where its last tab ends at the row's end.</summary>
        internal static float Clamp(float scroll, float contentWidth, float viewWidth) =>
            Mathf.Clamp(scroll, 0f, Mathf.Max(0f, contentWidth - viewWidth));

        /// <summary>
        /// The offset that shows the tab from <paramref name="tabStart"/>, <paramref name="tabWidth"/> wide: as it is
        /// when the tab is in view, else moved the least that brings it in whole (its start, when it is wider than the view).
        /// </summary>
        internal static float Reveal(float scroll, float tabStart, float tabWidth, float contentWidth, float viewWidth)
        {
            float shown = scroll;
            if (tabStart + tabWidth > shown + viewWidth) shown = tabStart + tabWidth - viewWidth;
            if (tabStart < shown) shown = tabStart;
            return Clamp(shown, contentWidth, viewWidth);
        }

        /// <summary>The offset after the wheel turned by <paramref name="delta"/> (an event's delta: either axis moves the row).</summary>
        internal static float Wheel(float scroll, Vector2 delta, float contentWidth, float viewWidth)
        {
            float turn = Mathf.Abs(delta.x) > Mathf.Abs(delta.y) ? delta.x : delta.y;
            return Clamp(scroll + turn * WheelStep / 3f, contentWidth, viewWidth);
        }
    }
}
