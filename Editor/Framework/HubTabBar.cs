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

        /// <summary>The height of the bar a tab shows along its lower edge while its work is in flight.</summary>
        internal const float ProgressHeight = 3f;

        /// <summary>Where a tab's progress bar lies: along its lower edge, inside the button's sides.</summary>
        internal static Rect ProgressTrack(Rect tab) => new Rect(tab.x + 1f, tab.yMax - ProgressHeight, Mathf.Max(0f, tab.width - 2f), ProgressHeight);

        /// <summary>The part of the track that is filled at <paramref name="fraction"/>: all of it while the progress is not known (below 0).</summary>
        internal static Rect ProgressFill(Rect track, float fraction) =>
            fraction < 0f ? track : new Rect(track.x, track.y, track.width * Mathf.Clamp01(fraction), track.height);

        /// <summary>
        /// The part of a tab's button that is tinted as done, from its left side, like a taskbar button of a
        /// program at work: seen at a glance where the bar alone is thin. The whole button while the progress is not known.
        /// </summary>
        internal static Rect ProgressWash(Rect tab, float fraction)
        {
            var track = ProgressTrack(tab);
            var fill = ProgressFill(track, fraction);
            return new Rect(fill.x, tab.y, fill.width, Mathf.Max(0f, tab.height - ProgressHeight));
        }

        /// <summary>Seconds one pulse of a tab at work takes, from dim to bright and back.</summary>
        internal const double PulseSeconds = 1.6;

        /// <summary>Seconds the glint takes to run the length of a tab's bar.</summary>
        internal const double GlintSeconds = 1.6;

        /// <summary>The glint's length as a part of the bar's.</summary>
        internal const float GlintPart = .3f;

        /// <summary>
        /// Seconds between two repaints of the row while a tab is at work: often enough for the pulse to read as
        /// one, seldom enough to cost the work nothing. With no tab at work the row is not repainted for it.
        /// </summary>
        internal const double AnimationInterval = .1;

        /// <summary>
        /// How bright the tint of a tab at work is at <paramref name="time"/>, from 0 (dim) to 1 (bright) and
        /// back in <see cref="PulseSeconds"/>: the work is alive even while its percentage stands still.
        /// </summary>
        internal static float Pulse(double time)
        {
            double phase = time % PulseSeconds / PulseSeconds;
            if (phase < 0d) phase += 1d;
            return .5f - .5f * Mathf.Cos((float)phase * 2f * Mathf.PI);
        }

        /// <summary>
        /// The glint on a tab's bar at <paramref name="time"/>: a short piece that enters at the bar's left end,
        /// runs to its right end and starts again, never outside the bar.
        /// </summary>
        internal static Rect ProgressGlint(Rect track, double time)
        {
            double phase = time % GlintSeconds / GlintSeconds;
            if (phase < 0d) phase += 1d;
            float length = track.width * GlintPart;
            float start = track.x - length + (track.width + length) * (float)phase;
            float left = Mathf.Max(track.x, start), right = Mathf.Min(track.xMax, start + length);
            return new Rect(left, track.y, Mathf.Max(0f, right - left), track.height);
        }

        /// <summary>The row was last repainted for its tabs at work at <paramref name="last"/>: it is time for the next one.</summary>
        internal static bool AnimationDue(double now, double last) => now < last || now - last >= AnimationInterval;

        /// <summary>What a tab's tooltip says while its work is in flight.</summary>
        internal static string ProgressTooltip(string tab, float fraction) =>
            fraction < 0f ? tab + ": working. It goes on while another tab is shown."
                : tab + ": " + Mathf.RoundToInt(Mathf.Clamp01(fraction) * 100f) + " %. It goes on while another tab is shown.";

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
