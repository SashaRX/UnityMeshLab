using System;
using System.Collections.Generic;
using System.Diagnostics;
using UnityEditor;
using Unity.Profiling;

namespace SashaRX.UnityMeshLab
{
    /// <summary>One cooperative budget for preview reads, uploads and retired Unity objects.
    /// A Unity call cannot be interrupted; an overrun is measured, never hidden by starting
    /// another independent budget. Clients take short turns so disposal cannot starve builds.</summary>
    internal static class UiPreviewScheduler
    {
        internal const double StepSeconds = 0.008;
        internal const double SliceSeconds = 0.001;
        internal enum Result { Done, Continue, Wait }

        static readonly ProfilerMarker marker = new ProfilerMarker("MeshLab.Preview.Update");
        static readonly Pump shared = new Pump(Stopwatch.GetTimestamp, Stopwatch.Frequency, Hook);

        internal static int Clients => shared.Pending;
        internal static long LastTickId => shared.TickId;
        internal static double LastTickMilliseconds => shared.LastMilliseconds;
        internal static double LastOvershootMilliseconds => shared.LastOvershoot;
        internal static int LastTickSteps => shared.LastSteps;

        static void Hook(bool on)
        {
            EditorApplication.update -= Advance;
            if (on) EditorApplication.update += Advance;
        }

        static void Advance()
        {
            using (marker.Auto()) shared.Tick();
        }

        internal sealed class Work
        {
            readonly Pump pump;
            internal readonly Func<long, Result> step;
            internal bool active, queued;
            internal long version;

            internal Work(Func<long, Result> step) : this(shared, step) { }
            internal Work(Pump pump, Func<long, Result> step)
            {
                this.pump = pump;
                this.step = step;
            }

            internal bool IsScheduled => active;

            internal void Schedule()
            {
                ++version;
                active = true;
                if (queued) return;
                queued = true;
                pump.Add(this);
            }

            internal void Cancel()
            {
                ++version;
                active = false;
            }
        }

        // A separate clock makes budget/fairness tests deterministic without changing the
        // editor's clock or sleeping in timing-sensitive tests. Only shared owns an update hook.
        internal sealed class Pump
        {
            readonly Func<long> clock;
            readonly long frequency;
            readonly Action<bool> hook;
            readonly Queue<Work> ready = new Queue<Work>();
            readonly Queue<Work> waiting = new Queue<Work>();
            bool hooked;

            internal Pump(Func<long> clock, long frequency, Action<bool> hook = null)
            {
                this.clock = clock;
                this.frequency = frequency;
                this.hook = hook;
            }

            internal int Pending => ready.Count + waiting.Count;
            internal long TickId { get; private set; }
            internal double LastMilliseconds { get; private set; }
            internal double LastOvershoot { get; private set; }
            internal int LastSteps { get; private set; }

            internal void Add(Work work)
            {
                // New clients begin on the next update, including reentrant requests.
                waiting.Enqueue(work);
                if (hooked) return;
                hooked = true;
                hook?.Invoke(true);
            }

            internal void Tick()
            {
                ++TickId;
                LastSteps = 0;
                long started = clock();
                long until = started + (long)(StepSeconds * frequency);
                while (waiting.Count > 0) ready.Enqueue(waiting.Dequeue());
                while (ready.Count > 0 && clock() < until)
                {
                    var work = ready.Dequeue();
                    if (!work.active) { work.queued = false; continue; }
                    long version = work.version;
                    long slice = Math.Min(until, clock() + (long)(SliceSeconds * frequency));
                    Result result;
                    try { result = work.step(slice); }
                    catch (Exception exception)
                    {
                        UvtLog.Error("Preview: " + exception.Message);
                        result = Result.Done;
                    }
                    ++LastSteps;
                    // A repaint or source event can replace a build from inside its callback.
                    // Its old completion must not cancel the newly scheduled generation.
                    if (work.version != version) result = work.active ? Result.Wait : Result.Done;
                    if (!work.active || result == Result.Done)
                    {
                        work.active = false;
                        work.queued = false;
                    }
                    else if (result == Result.Continue) ready.Enqueue(work);
                    else waiting.Enqueue(work);
                }
                LastMilliseconds = (clock() - started) * 1000.0 / frequency;
                LastOvershoot = Math.Max(0, LastMilliseconds - StepSeconds * 1000);
                if (Pending != 0 || !hooked) return;
                hooked = false;
                hook?.Invoke(false);
            }
        }
    }
}
