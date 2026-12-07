// UiLoopGuard.cs — a cap on a loop's rounds, for a loop whose end is not plain to see.
//
// A `while (true)` that waits for a front to empty, a queue to drain or a search to
// settle ends on a condition of the data. When the data is not what the loop expects
// (a cycle in a mesh, a NaN in a position) it never ends: on the main thread that is a
// frozen editor, on a worker a stage that runs forever. The guard counts the rounds
// and stops the loop past a limit set well above any real run (a few times the work
// it can have: elements, edges, cells), with an error that names the loop.
//
//   var guard = new UiLoopGuard("Weld fan walk", 4L * edges.Length + 64);
//   while (front.Count > 0)
//   {
//       guard.Round();
//       ...
//   }
//
// Every so many rounds the guard is a UiJob.Checkpoint too: on a job's main-thread step
// that the watchdog judges hung, or the user cancelled, the loop stops there. A guard
// gives no sign of progress itself: a loop that goes on for long gives its own through
// UiJob.Checkpoint(progress) or UiJobWorker.Report.
using System;

namespace SashaRX.UnityMeshLab
{
    /// <summary>The error of a loop that went past its <see cref="UiLoopGuard"/>'s limit: a loop that does not end.</summary>
    internal sealed class UiLoopLimitException : InvalidOperationException
    {
        internal UiLoopLimitException(string loop, long limit)
            : base("\"" + loop + "\" went past " + limit + " rounds, more than its work can take: a loop that does not end. Stopped.")
        {
            Loop = loop;
            Limit = limit;
        }

        internal string Loop { get; }
        internal long Limit { get; }
    }

    /// <summary>Counts a loop's rounds and stops it past a limit. One guard per run of the loop; not shared between threads.</summary>
    internal sealed class UiLoopGuard
    {
        // How often a round is a UiJob.Checkpoint: rare enough to cost nothing, often enough to stop within a frame.
        const int CheckpointEvery = 1024;

        readonly string loop;
        readonly long limit;
        long rounds;

        /// <param name="loop">The loop's name in the error: what it walks.</param>
        /// <param name="limit">The most rounds a real run takes, with room to spare; at least 1.</param>
        internal UiLoopGuard(string loop, long limit)
        {
            this.loop = loop;
            this.limit = Math.Max(1, limit);
        }

        /// <summary>The rounds counted so far.</summary>
        internal long Rounds => rounds;

        /// <summary>One round of the loop. Throws <see cref="UiLoopLimitException"/> past the limit.</summary>
        internal void Round()
        {
            if (++rounds > limit) throw new UiLoopLimitException(loop, limit);
            if (rounds % CheckpointEvery == 0) UiJob.Checkpoint();
        }
    }
}
