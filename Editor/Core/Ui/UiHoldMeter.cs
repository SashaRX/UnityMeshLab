// UiHoldMeter.cs — what held the editor outside a job's steps, named in the log. A UiJob names its own
// steps that run over UiJob.StepBudgetSeconds; this meter covers the rest: a tab's drawing, its Scene view
// drawing and the actions its buttons start (Later), each measured as a span. A span over ReportSeconds
// is logged once with where it ran and the last button pressed before it, so a hold that a user meets is
// in Editor.log with its name, to be moved to a UiJob.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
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
        // The named parts of the outer span open now (Part), the ticks each took: a report names the longest, so a
        // hold of a whole window's draw says which part of it held.
        static readonly Dictionary<string, long> partTicks = new Dictionary<string, long>();
        // A part shorter than this is not named in a report.
        const double PartReportSeconds = 0.01;
        const int PartsReported = 4;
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
            bool outerAsk = answeringSince == 0;
            if (outerAsk) System.Threading.Volatile.Write(ref answeringSince, from);
            try { return ask(); }
            finally
            {
                if (outerAsk)
                {
                    System.Threading.Volatile.Write(ref answeringSince, 0);
                    System.Threading.Interlocked.Add(ref answeringTicks, Stopwatch.GetTimestamp() - from);
                }
            }
        }

        // When the dialog open now began (Stopwatch ticks), 0 while none is open: a job's watch thread reads it.
        static long answeringSince;

        /// <summary>
        /// The Stopwatch ticks the user has spent answering dialogs so far, the one open now included (any thread): a
        /// job's step takes the difference over the step out of its hold, as a span does.
        /// </summary>
        internal static long AnsweringNow()
        {
            long since = System.Threading.Volatile.Read(ref answeringSince);
            long total = System.Threading.Interlocked.Read(ref answeringTicks);
            return since == 0 ? total : total + (Stopwatch.GetTimestamp() - since);
        }

        static bool Enter() => depth++ == 0;

        static void Leave() => depth = Math.Max(0, depth - 1);

        // What no span counts as its own: the user's time in dialogs and Unity's own calls (UnityCall).
        static long Answering => System.Threading.Interlocked.Read(ref answeringTicks) + unityTicks;

        // Stopwatch ticks spent in Unity's own calls (UnityCall), main thread only.
        static long unityTicks;

        /// <summary>
        /// Runs one call of Unity's that takes long and can be neither split nor moved to a worker (opening the Project
        /// Settings window), as <see cref="UiJob.UnityCall"/> is said in a job: its time is left out of every span open
        /// meanwhile, and over <see cref="ReportSeconds"/> it is logged as Unity's, with <paramref name="what"/>. What
        /// the span does besides the call is held against the limit as ever.
        /// </summary>
        internal static void UnityCall(string what, Action call)
        {
            long before = AnsweringNow() + unityTicks;
            long from = Stopwatch.GetTimestamp();
            try { call(); }
            finally
            {
                // Without a dialog, inside it or open around it, or another such call inside it: counted by itself already.
                long took = Math.Max(0, Stopwatch.GetTimestamp() - from - (AnsweringNow() + unityTicks - before));
                unityTicks += took;
                double seconds = took / (double)Stopwatch.Frequency;
                if (seconds > ReportSeconds)
                    UvtLog.Info($"Unity held the editor {seconds * 1000:F0} ms in a call of its own: {what}. It can be neither split nor moved off the main thread.");
            }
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
                    partTicks.Clear();
                    openParts.Clear();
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
                if (seconds > ReportSeconds) Report(tab == null ? where : $"{where}, {tab} ({detail})", seconds, PartsText());
                partTicks.Clear();
            }

            // "most of it in: canvas entries 230 ms, sidebar 20 ms", the longest parts first; null when none was long.
            static string PartsText()
            {
                long least = (long)(PartReportSeconds * Stopwatch.Frequency);
                var longest = partTicks.Where(p => p.Value >= least).OrderByDescending(p => p.Value).Take(PartsReported)
                    .Select(p => $"{p.Key} {p.Value * 1000.0 / Stopwatch.Frequency:F0} ms").ToArray();
                return longest.Length == 0 ? null : "most of it in: " + string.Join(", ", longest);
            }
        }

        /// <summary>
        /// Measures a named part of the span open now (a window's sidebar, its canvas entries, a mesh copy): a hold the
        /// span reports names its longest parts after it, so the log says where in a draw the time went. Parts may
        /// nest; each is counted under its own name, and one name used several times in a span adds up (a part inside a
        /// part of its own name is the outer one's time, not counted again). Outside a span a part measures nothing.
        /// </summary>
        internal static PartSpan Part(string name) => new PartSpan(depth > 0 && openParts.Add(name) ? name : null);

        // The parts open now, by name: a part inside one of its own name measures nothing.
        static readonly HashSet<string> openParts = new HashSet<string>();

        internal readonly struct PartSpan : IDisposable
        {
            readonly string name;
            readonly long started, answeredBefore;

            internal PartSpan(string name)
            {
                this.name = name;
                answeredBefore = Answering;
                started = name == null ? 0 : Stopwatch.GetTimestamp();
            }

            public void Dispose()
            {
                if (name == null) return;
                openParts.Remove(name);
                if (depth == 0) return;
                long held = Stopwatch.GetTimestamp() - started - (Answering - answeredBefore);
                partTicks.TryGetValue(name, out long before);
                partTicks[name] = before + held;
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

        internal static void Report(string where, double seconds, string parts = null)
        {
            double now = EditorApplication.timeSinceStartup;
            string after = lastPressed != null && now - seconds - pressedAt <= PressReach ? $" after '{lastPressed}'" : "";
            string within = parts == null ? "" : $" ({parts})";
            LastReport = $"[Hold] {where}{after} held the editor {seconds * 1000:F0} ms in one call{within}. Work over 100 ms belongs in a UiJob (a worker stage or slices).";
            UvtLog.Warn(LastReport);
            Reported?.Invoke(where + after, seconds);
        }
    }
}
