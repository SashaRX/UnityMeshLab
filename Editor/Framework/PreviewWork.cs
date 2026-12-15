using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using Unity.Profiling;

namespace SashaRX.UnityMeshLab
{
    /// <summary>Coalesces preview requests. Unity snapshots and uploads run on editor
    /// update; the expensive array-only preparation runs on one worker at a time.</summary>
    internal sealed class PreviewWork<T> : IDisposable, PreviewWorkTicks.ITick
    {
        readonly string label;
        Func<Func<CancellationToken, T>> pending;
        Action<T> pendingApply, activeApply;
        Task<T> active;
        CancellationTokenSource cancellation;
        bool subscribed;
        long revision;

        public PreviewWork(string label) { this.label = label; }
        internal bool IsPending => pending != null || active != null;

        public void Enqueue(Func<Func<CancellationToken, T>> prepare, Action<T> apply)
        {
            ++revision;
            pending = prepare; pendingApply = apply;
            activeApply = null;
            cancellation?.Cancel();
            if (subscribed) return;
            subscribed = true;
            Subscribe();
        }

        bool PreviewWorkTicks.ITick.Wanted => subscribed;
        bool PreviewWorkTicks.ITick.Running => active != null;
        bool PreviewWorkTicks.ITick.Ready => active != null ? active.IsCompleted : pending != null && PreviewWorkTicks.ActiveWorkers < PreviewWorkTicks.MaxWorkers;
        /// <summary>Whether the shared hook's list holds this work (set by <see cref="PreviewWorkTicks"/> alone).</summary>
        public bool Listed { get; set; }
        void PreviewWorkTicks.ITick.Tick(long until) => Tick(until);

        void Subscribe() => PreviewWorkTicks.Add(this);

        void Tick(long until)
        {
            if (active != null) {
                if (!active.IsCompleted) return;
                var finished = active; var apply = activeApply;
                active = null; activeApply = null;
                var source = cancellation;
                cancellation = null;
                try
                {
                    source.Dispose();
                    using (PreviewWorkTicks.ApplyMarker.Auto())
                    {
                        var result = finished.GetAwaiter().GetResult();
                        apply?.Invoke(result);
                    }
                }
                catch (OperationCanceledException) { /* Superseded preview requests intentionally publish nothing. */ }
                catch (Exception exception) { if (apply != null) UvtLog.Error(label + ": " + exception.Message); }
                finally { PreviewWorkTicks.ReleaseWorker(); }
            }
            if (pending == null) { Unsubscribe(); return; }
            if (Stopwatch.GetTimestamp() >= until) return;
            // Reserve before taking a Unity snapshot. Finished-but-not-yet-published results
            // keep their slot too: otherwise a pass over 20k previews retains 20k arrays.
            if (!PreviewWorkTicks.TryReserveWorker()) return;
            var prepare = pending; var ready = pendingApply;
            pending = null; pendingApply = null;
            long requested = revision;
            bool started = false;
            try {
                Func<CancellationToken, T> build;
                using (PreviewWorkTicks.SnapshotMarker.Auto()) build = prepare();
                if (requested != revision) return;
                cancellation = new CancellationTokenSource();
                var token = cancellation.Token;
                activeApply = ready;
                active = Task.Run(() => {
                    using (PreviewWorkTicks.WorkerMarker.Auto()) return build(token);
                }, token);
                started = true;
            }
            catch (OperationCanceledException) {
                // The request's inputs are gone (a working mesh replaced since it was queued).
                cancellation?.Dispose(); cancellation = null;
                activeApply = null;
                if (pending == null) Unsubscribe();
            }
            catch (Exception exception) {
                cancellation?.Dispose(); cancellation = null;
                activeApply = null;
                UvtLog.Error(label + ": " + exception.Message);
                if (pending == null) Unsubscribe();
            }
            finally
            {
                if (!started) PreviewWorkTicks.ReleaseWorker();
                if (active == null && pending == null) Unsubscribe();
            }
        }

        void Unsubscribe()
        {
            // Retirement is a flag; the driver removes it in O(1) on its next turn.
            subscribed = false;
        }

        /// <summary>Drop a superseded request immediately. Keep a running worker tracked until
        /// it stops, without publishing its result or allowing another snapshot to overlap it.</summary>
        internal void Cancel()
        {
            ++revision;
            pending = null; pendingApply = activeApply = null;
            cancellation?.Cancel();
            if (active == null) Unsubscribe();
        }

        public void Dispose()
        {
            Cancel();
            Unsubscribe();
            if (active != null) {
                var source = cancellation;
                var task = active;
                active = null; cancellation = null;
                // Observe faults and release the token after the worker stops. No
                // Unity calls or references back to a closed window in this continuation.
                if (task.IsCompleted) Release(task, source);
                else _ = task.ContinueWith(finished => Release(finished, source), CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
            else cancellation?.Dispose();
            active = null; cancellation = null;
        }

        static void Release(Task<T> task, CancellationTokenSource source)
        {
            try { _ = task.Exception; source.Dispose(); }
            finally { PreviewWorkTicks.ReleaseWorker(); }
        }
    }

    /// <summary>The one editor update hook of every <see cref="PreviewWork{T}"/>: a level's thousands of previews
    /// each hooked into <c>EditorApplication.update</c> made every hook and unhook a copy of the whole list (seconds
    /// of frames and gigabytes of garbage for 18,493 meshes), and ran every snapshot and upload in one tick. They
    /// take turns under the shared budget, with a bounded set of snapshots/results in flight.</summary>
    internal static class PreviewWorkTicks
    {
        internal interface ITick : IDisposable
        {
            /// <summary>False once the work has nothing left to do: it leaves the queue on its next turn.</summary>
            bool Wanted { get; }
            /// <summary>Whether the work stands in the list (kept by the list).</summary>
            bool Listed { get; set; }
            bool Running { get; }
            bool Ready { get; }
            void Tick(long until);
        }

        internal const int MaxWorkers = 4;
        static int occupiedWorkers;
        static readonly Queue<ITick> works = new Queue<ITick>();
        static readonly List<ITick> running = new List<ITick>();
        static readonly UiPreviewScheduler.Work driver = new UiPreviewScheduler.Work(Advance);
        internal static readonly ProfilerMarker SnapshotMarker = new ProfilerMarker("MeshLab.Preview.Snapshot");
        internal static readonly ProfilerMarker WorkerMarker = new ProfilerMarker("MeshLab.Preview.Worker");
        internal static readonly ProfilerMarker ApplyMarker = new ProfilerMarker("MeshLab.Preview.Apply");

        /// <summary>Works waiting for their turn.</summary>
        internal static int Count => works.Count + running.Count;
        /// <summary>Snapshots, workers, and completed results awaiting publication, across all T.</summary>
        internal static int ActiveWorkers => Volatile.Read(ref occupiedWorkers);

        internal static bool TryReserveWorker()
        {
            int value;
            do
            {
                value = ActiveWorkers;
                if (value >= MaxWorkers) return false;
            } while (Interlocked.CompareExchange(ref occupiedWorkers, value + 1, value) != value);
            return true;
        }

        internal static void ReleaseWorker() => Interlocked.Decrement(ref occupiedWorkers);

        [InitializeOnLoadMethod]
        static void WatchUnload()
        {
            AssemblyReloadEvents.beforeAssemblyReload += StopAll;
            EditorApplication.quitting += StopAll;
        }

        static void StopAll()
        {
            while (works.Count > 0)
            {
                var work = works.Dequeue();
                work.Listed = false;
                work.Dispose();
            }
            foreach (var work in running) { work.Listed = false; work.Dispose(); }
            running.Clear();
            driver.Cancel();
        }

        internal static void Add(ITick work)
        {
            if (work.Listed) return;
            work.Listed = true;
            works.Enqueue(work);
            if (!driver.IsScheduled) driver.Schedule();
        }

        static UiPreviewScheduler.Result Advance(long until)
        {
            bool progressed = false;
            // Visit the few occupied slots first. A completed result must not sit behind
            // thousands of requests that cannot take a snapshot until that slot is released.
            for (int i = running.Count - 1; i >= 0 && Stopwatch.GetTimestamp() < until; --i)
            {
                var work = running[i];
                if (work.Wanted && work.Ready)
                {
                    try { work.Tick(until); }
                    catch (Exception exception) { UvtLog.Error("Preview: " + exception.Message); }
                    progressed = true;
                }
                if (work.Wanted && work.Running) continue;
                running.RemoveAt(i);
                if (work.Wanted) works.Enqueue(work); else work.Listed = false;
            }
            while (works.Count > 0 && Stopwatch.GetTimestamp() < until)
            {
                var work = works.Peek();
                if (work.Wanted && ActiveWorkers >= MaxWorkers) break;
                works.Dequeue();
                if (work.Wanted)
                {
                    try { work.Tick(until); }
                    catch (Exception exception) { UvtLog.Error("Preview: " + exception.Message); }
                }
                if (!work.Wanted) work.Listed = false;
                else if (work.Running) running.Add(work);
                else works.Enqueue(work);
                progressed = true;
            }
            if (Count == 0) return UiPreviewScheduler.Result.Done;
            return progressed ? UiPreviewScheduler.Result.Continue : UiPreviewScheduler.Result.Wait;
        }
    }
}
