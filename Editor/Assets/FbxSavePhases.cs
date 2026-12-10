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
        bool written;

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

        void Add(string phase)
        {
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
            UvtLog.Info(Line(file, phases, total.Elapsed.TotalSeconds, written));
        }
    }
}
