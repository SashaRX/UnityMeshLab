// GuidePointer.cs — what a lesson draws over the tab it is about: a frame round the control
// the step is about, a few words beside it, and for a moment a shade over the rest of the
// window, so the eye finds the place.
//
// The words keep off the other controls, which the step may name as well, and off the words
// it may ask to read: they stand in what is free of the window (the canvas beside a
// sidebar), else at the side of the control where they cover the fewest.
//
// It takes no input: the control under the frame is pressed as always, and the words go
// away while the pointer is over them.
using System;
using System.Collections.Generic;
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
        /// Where a box of this size stands beside a target, always inside <paramref name="bounds"/>: the first place that
        /// covers no other control of <paramref name="marks"/> and none of the <paramref name="texts"/>, else the one that
        /// covers the fewest. The <paramref name="rooms"/> free for it are tried first, then under the target, over it, at its
        /// right and at its left.
        /// </summary>
        /// <param name="self">The target's place in the marks.</param>
        internal static Rect Beside(Rect target, Vector2 size, Rect bounds, IReadOnlyList<Rect> rooms = null,
            IReadOnlyList<UiLandmark> marks = null, int self = -1, IReadOnlyList<UiTextPlace> texts = null)
        {
            var drawn = new Drawn(marks, self, texts);
            // With no place clear of the target at all: at the window's edge under it.
            Rect best = Inside(new Rect(target.xMin, target.yMax + Gap, size.x, size.y), bounds);
            int least = int.MaxValue;
            void Try(Rect box)
            {
                if (least == 0 || !Holds(bounds, box) || box.Overlaps(target)) return;
                int covered = drawn.Covered(box, out _, out _);
                if (covered >= least) return;
                least = covered;
                best = box;
            }
            float middle = target.center.y - size.y * .5f;
            foreach (Rect room in rooms ?? Array.Empty<Rect>())
            {
                var free = new Rect(room.x + Gap, room.y + Gap, room.width - 2f * Gap, room.height - 2f * Gap);
                if (free.width < size.x || free.height < size.y) continue;
                // As near the target as the room comes: at its height beside it, along its left edge under or over it.
                bool beside = target.center.x < room.xMin || target.center.x > room.xMax;
                Rect box = Inside(new Rect(target.xMin, beside ? middle : target.center.y < room.yMin ? free.yMin : free.yMax, size.x, size.y), free);
                Try(box);
                // Over what stands at the room's foot (the switch UV | 3D) or under what stands at its head (the box that says
                // there is no result yet), where that is all it would cover.
                drawn.Covered(box, out float top, out float foot);
                if (top - Gap - size.y >= free.yMin) Try(new Rect(box.x, top - Gap - size.y, size.x, size.y));
                if (foot + Gap + size.y <= free.yMax) Try(new Rect(box.x, foot + Gap, size.x, size.y));
            }
            float left = Mathf.Clamp(target.xMin, bounds.xMin, Mathf.Max(bounds.xMin, bounds.xMax - size.x));
            Try(new Rect(left, target.yMax + Gap, size.x, size.y));
            Try(new Rect(left, target.yMin - Gap - size.y, size.x, size.y));
            // At its middle, else level with its lower or its upper edge: the words are taller than a button, and reach into the
            // line under it or over it.
            var levels = new[] { middle, target.yMax - FrameRoom - size.y, target.yMin + FrameRoom };
            foreach (float x in new[] { target.xMax + Gap, target.xMin - Gap - size.x })
                foreach (float at in levels)
                    Try(new Rect(x, Mathf.Clamp(at, bounds.yMin, Mathf.Max(bounds.yMin, bounds.yMax - size.y)), size.x, size.y));
            return best;
        }

        // The frame stands this far out of the control.
        const float FrameRoom = UiTheme.GuideFrame + 1f;

        /// <summary>What stands in the window beside the target: the other controls and the words to read.</summary>
        readonly struct Drawn
        {
            // A neighbour in the target's own column is more likely to be named by the step than a control across the window;
            // so are the words there, two lines of which weigh more than one control.
            const int NeighbourWeighs = 3, NearTextWeighs = 2;

            readonly IReadOnlyList<UiLandmark> marks;
            readonly IReadOnlyList<UiTextPlace> texts;
            readonly int self;

            internal Drawn(IReadOnlyList<UiLandmark> marks, int self, IReadOnlyList<UiTextPlace> texts)
            {
                this.marks = marks ?? Array.Empty<UiLandmark>();
                this.self = self;
                this.texts = texts ?? Array.Empty<UiTextPlace>();
            }

            /// <summary>
            /// How much a box covers, 0 for nothing. <paramref name="top"/> and <paramref name="foot"/> are the edges of what
            /// it covers and of itself, the outermost.
            /// </summary>
            internal int Covered(Rect box, out float top, out float foot)
            {
                int covered = 0;
                top = box.yMin;
                foot = box.yMax;
                for (int i = 0; i < marks.Count; i++)
                    if (i != self && marks[i].OnScreen && marks[i].Rect.Overlaps(box))
                    {
                        covered += OwnColumn(marks[i].Column) ? NeighbourWeighs : 1;
                        top = Mathf.Min(top, marks[i].Rect.yMin);
                        foot = Mathf.Max(foot, marks[i].Rect.yMax);
                    }
                foreach (var text in texts)
                    if (text.Rect.Overlaps(box))
                    {
                        covered += OwnColumn(text.Column) ? NearTextWeighs : 1;
                        top = Mathf.Min(top, text.Rect.yMin);
                        foot = Mathf.Max(foot, text.Rect.yMax);
                    }
                return covered;
            }

            bool OwnColumn(Rect column) => self >= 0 && column == marks[self].Column;
        }

        // Half a pixel past the edge is the sum's rounding, not a box cut off.
        static bool Holds(Rect outer, Rect box) => box.xMin >= outer.xMin - .5f && box.yMin >= outer.yMin - .5f
            && box.xMax <= outer.xMax + .5f && box.yMax <= outer.yMax + .5f;

        static Rect Inside(Rect box, Rect outer) => new Rect(
            Mathf.Clamp(box.x, outer.xMin, Mathf.Max(outer.xMin, outer.xMax - box.width)),
            Mathf.Clamp(box.y, outer.yMin, Mathf.Max(outer.yMin, outer.yMax - box.height)), box.width, box.height);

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
        /// Draws all of it over what the window drew, on repaint, round the control at <paramref name="self"/> of
        /// <paramref name="marks"/>. The shade falls on <paramref name="shaded"/>; the words stay in
        /// <paramref name="bounds"/>, in one of the <paramref name="rooms"/> free for them where that is best
        /// (<see cref="Beside"/>). <paramref name="since"/> is how long the lesson has pointed here.
        /// </summary>
        internal static void Draw(IReadOnlyList<UiLandmark> marks, int self, string title, string words, IReadOnlyList<Rect> shaded,
            Rect bounds, IReadOnlyList<Rect> rooms, Vector2 pointer, double since)
        {
            if (Event.current.type != EventType.Repaint) return;
            Rect target = marks[self].Rect;
            var frame = new Rect(target.x - FrameRoom, target.y - FrameRoom, target.width + 2f * FrameRoom, target.height + 2f * FrameRoom);
            float shade = Shade(since);
            if (shade > 0f)
                foreach (Rect whole in shaded)
                    foreach (Rect part in Around(frame, whole)) EditorGUI.DrawRect(part, UiTheme.GuideShade(shade));
            Color colour = UiTheme.GuidePoint(HubTabBar.Pulse(EditorApplication.timeSinceStartup));
            var inner = new Rect(frame.x + UiTheme.GuideFrame, frame.y + UiTheme.GuideFrame,
                frame.width - 2f * UiTheme.GuideFrame, frame.height - 2f * UiTheme.GuideFrame);
            foreach (Rect side in Around(inner, frame)) EditorGUI.DrawRect(side, colour);

            var text = new GUIContent("<b>" + title + "</b>\n" + words);
            float wide = UiTheme.GuideCalloutWidth - 2f * Padding;
            float tall = GuidePageView.Body.CalcHeight(text, wide);
            Rect box = Beside(frame, new Vector2(UiTheme.GuideCalloutWidth, tall + 2f * Padding), bounds, rooms, marks, self, UiLandmarks.Texts);
            // What it stands over is the user's to use: it gives way to the pointer.
            if (box.Contains(pointer)) return;
            EditorGUI.DrawRect(box, UiTheme.GuideCallout);
            EditorGUI.DrawRect(new Rect(box.x, box.y, UiTheme.SettingBarWidth, box.height), colour);
            GUI.Label(new Rect(box.x + Padding, box.y + Padding, wide, tall), text, GuidePageView.Body);
        }
    }
}
