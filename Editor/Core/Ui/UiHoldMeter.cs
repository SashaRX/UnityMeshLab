// UiHoldMeter.cs — what held the editor outside a job's steps, named in the log. A UiJob names its own
// steps that run over UiJob.StepBudgetSeconds; this meter covers the rest: a tab's drawing, its Scene view
// drawing and the actions its buttons start (Later), each measured as a span. A span over ReportSeconds
// is logged once with where it ran and the last button pressed before it, so a hold that a user meets is
// in Editor.log with its name, to be moved to a UiJob.

using System;
using System.Diagnostics;
using UnityEditor;

namespace SashaRX.UnityMeshLab
{
    internal static class UiHoldMeter
    {
        /// <summary>A span longer than this is logged: the editor stood still where the user could see it.</summary>
        internal const double ReportSeconds = 0.25;

        // A button counts as the cause of a span that starts within this of its press.
        const double PressReach = 2.0;

        static string lastPressed;
        static double pressedAt;
        static int depth;

        /// <summary>Tests: the last line a span logged.</summary>
        internal static string LastReport { get; private set; }

        /// <summary>A button of the interface was pressed (UiActions): a span that follows is told after it.</summary>
        internal static void Pressed(string label)
        {
            lastPressed = label;
            pressedAt = EditorApplication.timeSinceStartup;
        }

        /// <summary>
        /// Measures what runs until the span is disposed, as <paramref name="where"/>. Spans inside a span are not
        /// measured apart: the outer one names the hold. A job's own steps are measured by the job.
        /// </summary>
        internal static Span Measure(string where) => new Span(where, null, null);

        /// <summary><see cref="Measure(string)"/> named "<paramref name="where"/>, <paramref name="tab"/> (<paramref name="detail"/>)", put together only when it is logged.</summary>
        internal static Span Measure(string where, string tab, object detail) => new Span(where, tab ?? "no tab", detail);

        internal readonly struct Span : IDisposable
        {
            readonly string where, tab;
            readonly object detail;
            readonly long started;
            readonly bool outer;

            internal Span(string where, string tab, object detail)
            {
                this.where = where;
                this.tab = tab;
                this.detail = detail;
                outer = depth++ == 0;
                started = Stopwatch.GetTimestamp();
            }

            public void Dispose()
            {
                depth = Math.Max(0, depth - 1);
                if (!outer) return;
                double seconds = (Stopwatch.GetTimestamp() - started) / (double)Stopwatch.Frequency;
                if (seconds > ReportSeconds) Report(tab == null ? where : $"{where}, {tab} ({detail})", seconds);
            }
        }

        internal static void Report(string where, double seconds)
        {
            double now = EditorApplication.timeSinceStartup;
            string after = lastPressed != null && now - seconds - pressedAt <= PressReach ? $" after '{lastPressed}'" : "";
            LastReport = $"[Hold] {where}{after} held the editor {seconds * 1000:F0} ms in one call. Work over 100 ms belongs in a UiJob (a worker stage or slices).";
            UvtLog.Warn(LastReport);
        }
    }
}
