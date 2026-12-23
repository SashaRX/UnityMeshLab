// GuidePointer.cs — what a lesson draws over the tab it is about: a frame round the control
// the step is about, a few words beside it, and for a moment a shade over the rest of the
// window, so the eye finds the place.
//
// It takes no input: the control under the frame is pressed as always, and the words go
// away while the pointer is over them.
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static class GuidePointer
    {
        // The shade when the lesson points at a new place: full at once, gone after this long.
        internal const double ShadeSeconds = 1.6;
        const float Gap = 8f, Padding = 6f;

        /// <summary>How strong the shade is <paramref name="seconds"/> after the lesson pointed at a place.</summary>
        internal static float Shade(double seconds)
        {
            if (seconds < 0d || seconds >= ShadeSeconds) return 0f;
            float left = 1f - (float)(seconds / ShadeSeconds);
            return Mathf.Min(1f, left * 2f);
        }

        /// <summary>
        /// Where a box of this size stands beside a target: at its right, else its left, else under it, else over it,
        /// always inside <paramref name="bounds"/> and never over the target where any side has the room.
        /// </summary>
        internal static Rect Beside(Rect target, Vector2 size, Rect bounds)
        {
            float middle = Mathf.Clamp(target.center.y - size.y * .5f, bounds.yMin, Mathf.Max(bounds.yMin, bounds.yMax - size.y));
            if (target.xMax + Gap + size.x <= bounds.xMax) return new Rect(target.xMax + Gap, middle, size.x, size.y);
            if (target.xMin - Gap - size.x >= bounds.xMin) return new Rect(target.xMin - Gap - size.x, middle, size.x, size.y);
            float left = Mathf.Clamp(target.center.x - size.x * .5f, bounds.xMin, Mathf.Max(bounds.xMin, bounds.xMax - size.x));
            bool under = target.yMax + Gap + size.y <= bounds.yMax;
            return new Rect(left, under ? target.yMax + Gap : Mathf.Max(bounds.yMin, target.yMin - Gap - size.y), size.x, size.y);
        }

        /// <summary>The four parts of <paramref name="bounds"/> round a hole.</summary>
        internal static Rect[] Around(Rect hole, Rect bounds)
        {
            float top = Mathf.Clamp(hole.yMin, bounds.yMin, bounds.yMax), bottom = Mathf.Clamp(hole.yMax, bounds.yMin, bounds.yMax);
            float left = Mathf.Clamp(hole.xMin, bounds.xMin, bounds.xMax), right = Mathf.Clamp(hole.xMax, bounds.xMin, bounds.xMax);
            return new[]
            {
                Rect.MinMaxRect(bounds.xMin, bounds.yMin, bounds.xMax, top),
                Rect.MinMaxRect(bounds.xMin, bottom, bounds.xMax, bounds.yMax),
                Rect.MinMaxRect(bounds.xMin, top, left, bottom),
                Rect.MinMaxRect(right, top, bounds.xMax, bottom),
            };
        }

        /// <summary>
        /// Draws all of it over what the window drew, on repaint. <paramref name="since"/> is how long the lesson has
        /// pointed here.
        /// </summary>
        internal static void Draw(Rect target, string title, string words, Rect bounds, Vector2 pointer, double since)
        {
            if (Event.current.type != EventType.Repaint) return;
            const float room = UiTheme.GuideFrame + 1f;
            var frame = new Rect(target.x - room, target.y - room, target.width + 2f * room, target.height + 2f * room);
            float shade = Shade(since);
            if (shade > 0f)
                foreach (Rect part in Around(frame, bounds)) EditorGUI.DrawRect(part, UiTheme.GuideShade(shade));
            Color colour = UiTheme.GuidePoint(HubTabBar.Pulse(EditorApplication.timeSinceStartup));
            var inner = new Rect(frame.x + UiTheme.GuideFrame, frame.y + UiTheme.GuideFrame,
                frame.width - 2f * UiTheme.GuideFrame, frame.height - 2f * UiTheme.GuideFrame);
            foreach (Rect side in Around(inner, frame)) EditorGUI.DrawRect(side, colour);

            var text = new GUIContent("<b>" + title + "</b>\n" + words);
            float wide = UiTheme.GuideCalloutWidth - 2f * Padding;
            float tall = GuidePageView.Body.CalcHeight(text, wide);
            Rect box = Beside(frame, new Vector2(UiTheme.GuideCalloutWidth, tall + 2f * Padding), bounds);
            // What it stands over is the user's to use: it gives way to the pointer.
            if (box.Contains(pointer)) return;
            EditorGUI.DrawRect(box, UiTheme.GuideCallout);
            EditorGUI.DrawRect(new Rect(box.x, box.y, UiTheme.SettingBarWidth, box.height), colour);
            GUI.Label(new Rect(box.x + Padding, box.y + Padding, wide, tall), text, GuidePageView.Body);
        }
    }
}
