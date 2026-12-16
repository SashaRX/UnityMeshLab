// FbxSavePhases.cs — where the time of one FBX save goes, written to the log.
//
// A save of one file is a chain of Unity calls that cannot be split (an import of a
// copy of the file, the FBX SDK's parse and write, the file's own import). To make it
// smoother we have to know which of them costs what on real models: each save names its
// phases, and the log gets one line per file with the seconds of each, slowest first.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace SashaRX.UnityMeshLab
{
    internal sealed class FbxSavePhases : IDisposable
    {
        // Phases shorter than this are left out of the line.
        const double ShownSeconds = 0.005;

        static FbxSavePhases current;

        readonly string file;
        readonly Stopwatch total = Stopwatch.StartNew();
        readonly Stopwatch since = Stopwatch.StartNew();
        readonly List<(string phase, double seconds)> phases = new List<(string, double)>();
        // Every mark in order, and the main-thread steps of a job that went over its budget, with the marks made in them.
        readonly List<string> marks = new List<string>();
        readonly List<string> heldSteps = new List<string>();
        bool written;

        // The job step running now (StepStarts .. StepEnds): the save timed when it began and its marks then.
        static readonly Stopwatch stepClock = new Stopwatch();
        static long stepAnswered;
        static FbxSavePhases stepOwner;
        static int stepFrom;
        // A save that ended inside a step: its line waits for the step's end, which may have held the editor.
        static FbxSavePhases finished;
        string endedLine;

        FbxSavePhases(string file) => this.file = file;

        /// <summary>
        /// Starts timing a save of <paramref name="path"/>; disposing it writes the line. Inside a save already timed
        /// it times nothing (null): the inner save's marks go to the outer one.
        /// </summary>
        internal static FbxSavePhases Begin(string path)
        {
            if (current != null) return null;
            current = new FbxSavePhases(Path.GetFileName(path));
            return current;
        }

        /// <summary>
        /// The save timed now waits (a file of a batch waits for the batch's import while the other files are written):
        /// nothing is timed meanwhile, and the next save may time itself. <see cref="Unpark"/> takes it up again.
        /// </summary>
        internal static FbxSavePhases Park()
        {
            var parked = current;
            current = null;
            return parked;
        }

        /// <summary>
        /// The save <see cref="Park"/> set aside goes on: the time it waited belongs to <paramref name="phase"/>, in its
        /// own line also when another save is timed now (that one keeps the marks made meanwhile).
        /// </summary>
        internal static void Unpark(FbxSavePhases parked, string phase)
        {
            if (parked == null) return;
            parked.Add(phase);
            if (current == null) current = parked;
        }

        /// <summary>The time since the last mark (or the start) belongs to <paramref name="phase"/>.</summary>
        internal static void Mark(string phase) => current?.Add(phase);

        /// <summary>The file reached the disk: the line says "written". Without it the line says the save wrote nothing.</summary>
        internal static void Written() { if (current != null) current.written = true; }

        // The timed save is over: no more marks go to it. False when it was not the one timed.
        static bool End(FbxSavePhases phases)
        {
            if (current != phases) return false;
            current = null;
            return true;
        }

        /// <summary>A main-thread step of the save's job begins: <see cref="StepEnds"/> notes it in the line when it held the editor too long.</summary>
        internal static void StepStarts()
        {
            Flush();
            stepOwner = current;
            stepFrom = current?.marks.Count ?? 0;
            stepClock.Restart();
            stepAnswered = UiHoldMeter.AnsweringNow();
        }

        /// <summary>
        /// The step begun by <see cref="StepStarts"/> is over: one longer than <see cref="UiJob.StepBudgetSeconds"/> goes into
        /// the save's line with the phases marked in it, so the log says which phase holds the editor, not only the stage.
        /// </summary>
        internal static void StepEnds()
        {
            if (!stepClock.IsRunning) return;
            // A dialog's wait in the step (Rebuild FBX?) is the user's time, not a hold.
            double seconds = stepClock.Elapsed.TotalSeconds - (UiHoldMeter.AnsweringNow() - stepAnswered) / (double)Stopwatch.Frequency;
            stepClock.Reset();
            var phases = current ?? finished;
            if (phases != null && seconds > UiJob.StepBudgetSeconds)
            {
                int from = stepOwner == phases ? stepFrom : 0;
                phases.heldSteps.Add(FormattableString.Invariant($"{seconds:F2} s ({HeldIn(phases.marks, from)})"));
            }
            Flush();
        }

        // The line of a save that ended inside the step just over.
        static void Flush()
        {
            var ended = finished;
            finished = null;
            ended?.Log();
        }

        void Log()
        {
            string line = endedLine;
            if (heldSteps.Count > 0) line += $" Steps that held the editor: {string.Join("; ", heldSteps)}.";
            UvtLog.Info(line);
        }

        // The phases a step marked, or the one it ran inside when it marked none.
        static string HeldIn(List<string> marks, int from)
        {
            var inStep = marks.Skip(from).Distinct().ToList();
            if (inStep.Count > 0) return string.Join(", ", inStep);
            return marks.Count > 0 ? "after " + marks[marks.Count - 1] : "start";
        }

        void Add(string phase)
        {
            marks.Add(phase);
            double seconds = since.Elapsed.TotalSeconds;
            since.Restart();
            int at = phases.FindIndex(p => p.phase == phase);
            if (at < 0) phases.Add((phase, seconds));
            else phases[at] = (phase, phases[at].seconds + seconds);
        }

        /// <summary>The line the log gets: the phases, slowest first, and the whole.</summary>
        internal static string Line(string file, IEnumerable<(string phase, double seconds)> phases, double total, bool written)
        {
            var shown = phases.Where(p => p.seconds >= ShownSeconds).OrderByDescending(p => p.seconds)
                .Select(p => FormattableString.Invariant($"{p.phase} {p.seconds:F2} s"));
            string what = written ? "written" : "not written, the attempt took";
            // Seconds with a point whatever the editor's locale: one log line reads the same on every machine.
            return FormattableString.Invariant($"[FBX Export] '{file}' {what} {total:F2} s: {string.Join(", ", shown)}.");
        }

        public void Dispose()
        {
            if (!End(this)) return;
            Add("rest");
            endedLine = Line(file, phases, total.Elapsed.TotalSeconds, written);
            // Ended inside a job's step: the line waits for that step's end (StepEnds), so a step that held the editor is in it.
            if (stepClock.IsRunning)
            {
                Flush();
                finished = this;
            }
            else Log();
        }
    }
}
