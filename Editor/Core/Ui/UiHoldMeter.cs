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
        // The outer span open now, and whether it already named an import.
        static string outerWhere;
        static bool importNamed;
        // Stopwatch ticks spent while a dialog waited for the user (UiDialogs), left out of every span open meanwhile.
        static long answeringTicks;

        /// <summary>Hears every span logged (where, seconds): Diagnostics' smoke run counts them per stage.</summary>
        internal static event Action<string, double> Reported;

        /// <summary>Tests: the last line a span logged.</summary>
        internal static string LastReport { get; private set; }

        /// <summary>A button of the interface was pressed (UiActions): a span that follows is told after it.</summary>
        internal static void Pressed(string label)
        {
            lastPressed = label;
            pressedAt = EditorApplication.timeSinceStartup;
        }

        /// <summary>
        /// Runs <paramref name="ask"/>, a dialog or panel waiting for the user, and leaves the time it took out of
        /// every span open meanwhile: reading and answering is the user's time, not a hold. Through UiDialogs.
        /// </summary>
        internal static T WhileUserAnswers<T>(Func<T> ask)
        {
            long from = Stopwatch.GetTimestamp();
            try { return ask(); }
            finally { answeringTicks += Stopwatch.GetTimestamp() - from; }
        }

        static bool Enter() => depth++ == 0;

        static void Leave() => depth = Math.Max(0, depth - 1);

        static long Answering => answeringTicks;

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
            readonly long started, answeredBefore;
            readonly bool outer;

            internal Span(string where, string tab, object detail)
            {
                this.where = where;
                this.tab = tab;
                this.detail = detail;
                outer = Enter();
                if (outer)
                {
                    outerWhere = tab == null ? where : $"{where}, {tab} ({detail})";
                    importNamed = false;
                }
                answeredBefore = Answering;
                started = Stopwatch.GetTimestamp();
            }

            public void Dispose()
            {
                Leave();
                if (!outer) return;
                long held = Stopwatch.GetTimestamp() - started - (Answering - answeredBefore);
                double seconds = held / (double)Stopwatch.Frequency;
                if (seconds > ReportSeconds) Report(tab == null ? where : $"{where}, {tab} ({detail})", seconds);
            }
        }

        /// <summary>
        /// A model was imported (the model postprocessor tells each import): inside a span, a click or a drawing ran
        /// the import in its own call, holding the editor for all of it under Unity's modal "Importing" bar. Named in
        /// the log once a span, with the button pressed before it; a job's import step runs outside any span.
        /// </summary>
        internal static void Imported(string path)
        {
            if (depth == 0 || importNamed) return;
            importNamed = true;
            double now = EditorApplication.timeSinceStartup;
            string after = lastPressed != null && now - pressedAt <= PressReach ? $" after '{lastPressed}'" : "";
            LastReport = $"[Hold] '{path}' imported inside {outerWhere}{after}: the editor is held for the whole import. An import belongs in a job's step of its own (ModelReimport).";
            UvtLog.Warn(LastReport);
        }

        internal static void Report(string where, double seconds)
        {
            double now = EditorApplication.timeSinceStartup;
            string after = lastPressed != null && now - seconds - pressedAt <= PressReach ? $" after '{lastPressed}'" : "";
            LastReport = $"[Hold] {where}{after} held the editor {seconds * 1000:F0} ms in one call. Work over 100 ms belongs in a UiJob (a worker stage or slices).";
            UvtLog.Warn(LastReport);
            Reported?.Invoke(where + after, seconds);
        }
    }
}
