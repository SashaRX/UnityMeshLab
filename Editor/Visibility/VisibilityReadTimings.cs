// VisibilityReadTimings.cs — where a read of the walking (VisibilityScene.WalkingRead) spent its time: each part of it by
// scene (the objects and colliders walked, Unity's NavMesh read, a NavMesh built from the colliders, the A* graph read,
// the filtering and joining of the pieces), its time on the main thread and on a worker, and the main thread's steps as the
// editor saw them: how long each frame's run of steps held it (the longest, the 95th percentile). Written to the log at the
// end of a read, and read by the walking benchmark.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace SashaRX.UnityMeshLab
{
    internal sealed class VisibilityReadTimings
    {
        internal sealed class Part
        {
            public string scene, name;
            // Wall time from its start to the next part's, main-thread time in its steps, its longest single step, worker
            // time, all in milliseconds; how many main-thread steps it took.
            public double wall, main, longest, worker;
            public int steps;
        }

        readonly List<Part> parts = new List<Part>();
        readonly List<double> runs = new List<double>();
        readonly Stopwatch clock = Stopwatch.StartNew();
        readonly object gate = new object();
        Part current;
        double partFrom;
        // The step in flight: when its time was last given to a part (clock ms; -1: no step).
        double mark = -1;
        double stepFrom = -1;
        // The run of steps in flight: when it began, when its last step ended, and the frame its steps ran in.
        double runFrom = -1, runTo = -1;
        long runFrame = -1;

        internal IReadOnlyList<Part> Parts => parts;

        /// <summary>Milliseconds since the read began.</summary>
        internal double Now => clock.Elapsed.TotalMilliseconds;

        /// <summary>The wall time of the whole read, ms (set by Finish).</summary>
        internal double Total { get; private set; }

        /// <summary>A new part begins (the one before ends); within a step, the step's time so far goes to the one before.</summary>
        internal Part Begin(string scene, string name)
        {
            lock (gate)
            {
                double now = Now;
                if (mark >= 0)
                {
                    Give(current, now - mark);
                    mark = now;
                }
                Close();
                current = new Part { scene = scene, name = name };
                partFrom = now;
                parts.Add(current);
                return current;
            }
        }

        void Close()
        {
            if (current != null) current.wall = Now - partFrom;
            current = null;
        }

        static void Give(Part part, double ms)
        {
            if (part == null) return;
            part.main += ms;
            if (ms > part.longest) part.longest = ms;
        }

        /// <summary>A main-thread step begins (clock ms).</summary>
        internal void StepFrom(double from)
        {
            lock (gate) mark = stepFrom = from;
        }

        /// <summary>
        /// The step ended (clock ms): its time to the part it ended in. frame: the frames counter it ran under
        /// (UiJob.SliceFrames); steps of one frame are one stretch the editor was held.
        /// </summary>
        internal void StepTo(double to, long frame)
        {
            double from;
            lock (gate)
            {
                // The hold runs from the step's start, not from the last part boundary within it.
                from = stepFrom;
                Give(current, to - mark);
                if (current != null) current.steps++;
                mark = -1;
            }
            if (runTo >= 0 && frame == runFrame) runTo = to;
            else
            {
                if (runTo >= 0) runs.Add(runTo - runFrom);
                runFrom = from;
                runTo = to;
                runFrame = frame;
            }
        }

        /// <summary>Worker time of a part, from the worker.</summary>
        internal void Worker(Part part, double ms)
        {
            if (part == null) return;
            lock (gate) part.worker += ms;
        }

        internal void Finish()
        {
            lock (gate) Close();
            if (runTo >= 0) runs.Add(runTo - runFrom);
            runFrom = runTo = -1;
            runFrame = -1;
            Total = Now;
        }

        /// <summary>Main-thread time over the whole read, ms.</summary>
        internal double MainTotal
        {
            get
            {
                double sum = 0;
                foreach (var r in runs)
                    sum += r;
                return sum;
            }
        }

        /// <summary>The runs of main-thread steps, each a stretch the editor was held, ms.</summary>
        internal IReadOnlyList<double> Runs => runs;

        internal double LongestRun => Percentile(runs, 1.0);
        internal double P95Run => Percentile(runs, .95);

        internal static double Percentile(IReadOnlyList<double> values, double q)
        {
            if (values.Count == 0) return 0;
            var sorted = new List<double>(values);
            sorted.Sort();
            int at = (int)Math.Ceiling(q * sorted.Count) - 1;
            return sorted[Math.Max(0, Math.Min(sorted.Count - 1, at))];
        }

        /// <summary>The timings as log lines: the whole, then each part.</summary>
        internal string Report(string title)
        {
            var c = CultureInfo.InvariantCulture;
            var text = new StringBuilder();
            text.Append(string.Format(c, "{0}: {1:0.00} s in all, {2:0.00} s of it on the main thread in {3} run(s) (p95 {4:0.0} ms, longest {5:0.0} ms).",
                title, Total / 1000, MainTotal / 1000, runs.Count, P95Run, LongestRun));
            foreach (var part in parts)
                text.Append(string.Format(c, "\n  {0} | {1}: {2:0} ms, main {3:0} ms in {4} step(s) (longest {5:0.0} ms), worker {6:0} ms",
                    string.IsNullOrEmpty(part.scene) ? "-" : part.scene, part.name, part.wall, part.main, part.steps, part.longest, part.worker));
            return text.ToString();
        }
    }
}
