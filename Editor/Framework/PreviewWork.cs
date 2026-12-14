using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;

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

        public PreviewWork(string label) { this.label = label; }
        internal bool IsPending => pending != null || active != null;

        public void Enqueue(Func<Func<CancellationToken, T>> prepare, Action<T> apply)
        {
            pending = prepare; pendingApply = apply;
            activeApply = null;
            cancellation?.Cancel();
            if (subscribed) return;
            subscribed = true;
            Subscribe();
        }

        bool PreviewWorkTicks.ITick.Wanted => subscribed;
        /// <summary>Whether the shared hook's list holds this work (set by <see cref="PreviewWorkTicks"/> alone).</summary>
        public bool Listed { get; set; }
        void PreviewWorkTicks.ITick.Tick() => Tick();

        void Subscribe() => PreviewWorkTicks.Add(this);

        void Tick()
        {
            if (active != null) {
                if (!active.IsCompleted) return;
                var finished = active; var apply = activeApply;
                active = null; activeApply = null;
                cancellation.Dispose(); cancellation = null;
                try { var result = finished.GetAwaiter().GetResult(); apply?.Invoke(result); }
                catch (OperationCanceledException) { /* Superseded preview requests intentionally publish nothing. */ }
                catch (Exception exception) { if (apply != null) UvtLog.Error(label + ": " + exception.Message); }
            }
            if (pending == null) { Unsubscribe(); return; }
            var prepare = pending; var ready = pendingApply;
            pending = null; pendingApply = null;
            try {
                var build = prepare();
                cancellation = new CancellationTokenSource();
                var token = cancellation.Token;
                activeApply = ready;
                active = Task.Run(() => build(token), token);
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
        }

        void Unsubscribe()
        {
            // Left in the list until the pass over it ends: a removal is a flag, never a walk of the list.
            subscribed = false;
        }

        public void Dispose()
        {
            Unsubscribe();
            pending = null; pendingApply = activeApply = null;
            if (active != null) {
                var source = cancellation;
                source.Cancel();
                // Observe faults and release the token after the worker stops. No
                // Unity calls or references back to a closed window in this continuation.
                _ = active.ContinueWith(task => { _ = task.Exception; source.Dispose(); }, TaskScheduler.Default);
            }
            else cancellation?.Dispose();
            active = null; cancellation = null;
        }
    }

    /// <summary>The one editor update hook of every <see cref="PreviewWork{T}"/>: a level's thousands of previews
    /// each hooked into <c>EditorApplication.update</c> made every hook and unhook a copy of the whole list (seconds
    /// of frames and gigabytes of garbage for 18,493 meshes), and ran every snapshot and upload in one tick. They
    /// take turns here, a few ms a tick, each once per pass.</summary>
    internal static class PreviewWorkTicks
    {
        internal interface ITick
        {
            /// <summary>False once the work has nothing left to do: it leaves the list at the end of the pass.</summary>
            bool Wanted { get; }
            /// <summary>Whether the work stands in the list (kept by the list).</summary>
            bool Listed { get; set; }
            void Tick();
        }

        /// <summary>The share of an editor tick the previews take.</summary>
        internal const double StepSeconds = 0.008;

        static readonly List<ITick> works = new List<ITick>();
        static int cursor;
        static bool hooked;

        /// <summary>Works waiting for their turn.</summary>
        internal static int Count => works.Count;

        internal static void Add(ITick work)
        {
            if (work.Listed) return;
            work.Listed = true;
            works.Add(work);
            if (hooked) return;
            hooked = true;
            EditorApplication.update += Advance;
        }

        static void Advance()
        {
            long until = Stopwatch.GetTimestamp() + (long)(StepSeconds * Stopwatch.Frequency);
            // A work added during this tick waits for the next, as a hook added during an update would.
            int end = works.Count;
            while (cursor < end)
            {
                var work = works[cursor++];
                if (work.Wanted)
                {
                    try { work.Tick(); }
                    catch (Exception exception) { UvtLog.Error("Preview: " + exception.Message); }
                }
                if (Stopwatch.GetTimestamp() >= until) break;
            }
            if (cursor < end) return;
            cursor = 0;
            int kept = 0;
            for (int i = 0; i < works.Count; i++)
            {
                var work = works[i];
                if (work.Wanted) works[kept++] = work;
                else work.Listed = false;
            }
            works.RemoveRange(kept, works.Count - kept);
            if (works.Count > 0) return;
            hooked = false;
            EditorApplication.update -= Advance;
        }
    }
}
