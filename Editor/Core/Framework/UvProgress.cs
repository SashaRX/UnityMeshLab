// UvProgress.cs — Lightweight, non-modal progress reporting.
//
// Replaces EditorUtility.DisplayProgressBar / DisplayCancelableProgressBar
// (which render a modal dialog that blocks input and forces full editor
// repaints on every Report call) with:
//
//   * UnityEditor.Progress — visible in the Background Tasks panel in the
//     bottom-right of the editor; non-modal; supports cancellation hooks.
//   * An in-memory Snapshot that UvToolHub reads each OnGUI to draw an
//     inline status strip directly in the tool window.
//
// Designed for main-thread callers. Reporting is cheap (no GUI redraw
// triggered per Report); the snapshot is throttled so tight loops do not
// flood the OnChanged listeners.

using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    public static class UvProgress
    {
        /// <summary>
        /// Read-only snapshot of the current top-level operation.
        /// The hub samples this every OnGUI; tools call Begin/Report/End
        /// to drive it.
        /// </summary>
        public struct Snapshot
        {
            public bool   active;
            public string title;
            public string phase;
            public string detail;
            public float  fraction;       // 0..1, or -1 for indeterminate.
            public double startTime;
            public bool   cancelable;
            public bool   cancelRequested;

            public double Elapsed => EditorApplication.timeSinceStartup - startTime;
        }

        // Stack so nested Begin/End scopes work; the bottom of the stack is the
        // top-level operation and drives the inline snapshot.
        internal static readonly Stack<int> _stack = new Stack<int>();
        static Snapshot _snapshot;
        static double _lastNotify;
        const double kNotifyIntervalSec = 1.0 / 30.0;

        /// <summary>Fires when the snapshot changes (throttled to ~30 Hz).</summary>
        public static event Action OnChanged;

        public static Snapshot Current => _snapshot;
        public static bool IsActive => _snapshot.active;

        /// <summary>
        /// Outcome of the most recently finished operation. Drawn in the
        /// inline strip while idle so the user has a passive record of what
        /// just happened ("✓ Run Full Pipeline · 12.3s" or "✘ Repack cancelled").
        /// Cleared on the next Begin.
        /// </summary>
        public struct LastResult
        {
            public bool   valid;
            public string title;
            public double duration;
            public Progress.Status status;
        }
        public static LastResult Last { get; private set; }

        /// <summary>
        /// How many pieces of work have ended without their result so far, cancelled or stopped by an error. A lesson of
        /// the guide reads it before and after a press: a step that waits for work is not done by work that came to
        /// nothing. Every top-level operation counts itself; a run that is no operation of the strip's is told by its
        /// tab (<see cref="NoteCutShort"/>). Main thread only.
        /// </summary>
        internal static int CutShort { get; private set; }

        /// <summary>A run that is no operation of the strip's ended without its result.</summary>
        internal static void NoteCutShort() => CutShort++;

        /// <summary>
        /// True if the user clicked Cancel in the Background Tasks panel or
        /// in the inline status strip. Long loops should poll this between
        /// safe abort points.
        ///
        /// Backed by a separate <see cref="System.Threading.Volatile"/>-read
        /// flag (not <c>_snapshot.cancelRequested</c> directly) because the
        /// snapshot is mutated from the main thread but read from
        /// <c>Task.Run</c> background threads inside
        /// <see cref="GroupedShellTransfer.TransferCore"/>. Without the
        /// barrier, the JIT can hoist the snapshot read out of the loop and
        /// background phases never observe a user-cancel.
        /// </summary>
        public static bool CancelRequested =>
            System.Threading.Volatile.Read(ref _cancelFlag) != 0;

        // 0 = no cancel, 1 = cancel requested. Mirror of
        // _snapshot.cancelRequested but written / read with explicit memory
        // barriers so cross-thread cancel polling is reliable.
        static int _cancelFlag;

        // The top-level operation as other threads may read it: whether it can be cancelled, and its title.
        static volatile bool _cancelableNow;
        static volatile string _cancelableTitle;
        // Held while the top-level operation begins or ends, and while another thread asks it to stop: a stop asked of
        // an operation that has ended can never land on the next one.
        static readonly object _crossGate = new object();

        /// <summary>Whether a cancelable operation is in flight. Safe to read from any thread.</summary>
        internal static bool CancelableNow => _cancelableNow;

        /// <summary>The title of the cancelable operation in flight, or null. Safe to read from any thread.</summary>
        internal static string CancelableTitle => _cancelableTitle;

        /// <summary>
        /// Asks the cancelable operation in flight to stop, from any thread (the main thread may be held by it). Sets
        /// the flag <see cref="CancelRequested"/> reads; the strip shows it at the main thread's next frame. Returns
        /// whether it asked: false when nothing cancelable is in flight or a cancel is already asked.
        /// </summary>
        internal static bool RequestCancelFromAnyThread()
        {
            lock (_crossGate)
            {
                if (!_cancelableNow) return false;
                return System.Threading.Interlocked.CompareExchange(ref _cancelFlag, 1, 0) == 0;
            }
        }

        /// <summary>
        /// Start a new operation. Returns a progress id (or -1 if the API is
        /// unavailable). Multiple Begin calls nest; only the outermost drives
        /// the inline snapshot.
        /// </summary>
        public static int Begin(string title, bool cancelable = false)
        {
            Sign();
            int parent = _stack.Count > 0 ? _stack.Peek() : -1;
            int id;
            try
            {
                id = Progress.Start(title, string.Empty, Progress.Options.None, parent);
                if (cancelable)
                {
                    int capturedId = id;
                    Progress.RegisterCancelCallback(capturedId, () =>
                    {
                        System.Threading.Volatile.Write(ref _cancelFlag, 1);
                        _snapshot.cancelRequested = true;
                        Notify(force: true);
                        return true;
                    });
                }
            }
            catch
            {
                id = -1;
            }

            _stack.Push(id);
            if (_stack.Count == 1)
            {
                // Clear the idle "last operation" line — a fresh run replaces
                // the previous outcome.
                Last = default;
                // Reset cross-thread cancel flag first so background phases
                // racing the strict-after-Begin path don't see a stale '1'.
                lock (_crossGate)
                {
                    System.Threading.Volatile.Write(ref _cancelFlag, 0);
                    _cancelableTitle = title;
                    _cancelableNow = cancelable;
                }
                // A new operation starts with its own watchdog: a stop asked of the last one is not its.
                _stopAsked = false;
                _quietNamed = false;
                _quiet = 0;
                _snapshot = new Snapshot
                {
                    active          = true,
                    title           = title,
                    phase           = null,
                    detail          = null,
                    fraction        = -1f,
                    startTime       = EditorApplication.timeSinceStartup,
                    cancelable      = cancelable,
                    cancelRequested = false,
                };
                Notify(force: true);
            }
            return id;
        }

        /// <summary>
        /// Update progress for the current (top-of-stack) operation. Pass
        /// fraction &lt; 0 to indicate indeterminate progress (spinner).
        /// </summary>
        public static void Report(float fraction, string detail = null)
        {
            Sign();
            int top = _stack.Count > 0 ? _stack.Peek() : -1;
            if (top >= 0)
            {
                try
                {
                    if (fraction < 0f) Progress.Report(top, 0f, detail ?? string.Empty);
                    else               Progress.Report(top, Mathf.Clamp01(fraction), detail ?? string.Empty);
                }
                catch { /* progress API may not be available in headless contexts */ }
            }
            // Only the outermost scope drives the inline snapshot — nested
            // sub-tasks update their own Progress entry but not the strip.
            if (_stack.Count <= 1)
            {
                _snapshot.fraction = fraction;
                if (detail != null) _snapshot.detail = detail;
            }
            Notify(force: false);
        }

        /// <summary>
        /// Switch to a new logical phase under the current operation.
        /// Resets the inline fraction to 0 and clears the detail line.
        /// </summary>
        public static void SetPhase(string phase, float fraction = 0f, string detail = null)
        {
            Sign();
            if (_stack.Count <= 1)
            {
                _snapshot.phase    = phase;
                _snapshot.detail   = detail;
                _snapshot.fraction = fraction;
            }
            int top = _stack.Count > 0 ? _stack.Peek() : -1;
            if (top >= 0)
            {
                try { Progress.SetDescription(top, phase ?? string.Empty); }
                catch { /* ignore */ }
                if (fraction >= 0f)
                {
                    try { Progress.Report(top, Mathf.Clamp01(fraction), detail ?? string.Empty); }
                    catch { /* ignore */ }
                }
            }
            Notify(force: true);
        }

        /// <summary>
        /// Mark the current operation as cancel-requested. Same effect as the
        /// user clicking the cancel button in the Background Tasks panel; long
        /// loops poll <see cref="CancelRequested"/> to abort cleanly.
        /// </summary>
        public static void RequestCancel()
        {
            if (!_snapshot.active) return;
            System.Threading.Volatile.Write(ref _cancelFlag, 1);
            _snapshot.cancelRequested = true;
            Notify(force: true);
        }

        /// <summary>End the current operation with success status.</summary>
        public static void End() => Finish(Progress.Status.Succeeded);

        /// <summary>End the current operation with failure status and a message.</summary>
        public static void Fail(string error)
        {
            if (_stack.Count > 0 && !string.IsNullOrEmpty(error))
                _snapshot.detail = error;
            Finish(Progress.Status.Failed);
        }

        /// <summary>End the current operation with cancelled status.</summary>
        public static void Cancel() => Finish(Progress.Status.Canceled);

        static void Finish(Progress.Status status)
        {
            if (_stack.Count == 0) return;
            int id = _stack.Pop();
            if (id >= 0)
            {
                try { Progress.Finish(id, status); }
                catch { /* ignore */ }
            }
            if (_stack.Count == 0)
            {
                // Record outcome for the idle-state "last operation" line in
                // the inline strip before clearing the active flag.
                Last = new LastResult
                {
                    valid    = true,
                    title    = _snapshot.title,
                    duration = _snapshot.Elapsed,
                    status   = status,
                };
                _snapshot.active = false;
                if (status != Progress.Status.Succeeded) NoteCutShort();
                lock (_crossGate)
                {
                    _cancelableNow = false;
                    _cancelableTitle = null;
                    System.Threading.Volatile.Write(ref _cancelFlag, 0);
                }
                Notify(force: true);
            }
        }

        static void Notify(bool force)
        {
            double now = EditorApplication.timeSinceStartup;
            if (!force && now - _lastNotify < kNotifyIntervalSec) return;
            _lastNotify = now;
            try { OnChanged?.Invoke(); }
            catch { /* listeners must not crash the pipeline */ }
        }

        /// <summary>
        /// Force a notify regardless of throttle. Useful between phases or
        /// before yielding to give the inline UI a chance to repaint.
        /// </summary>
        [Obsolete("Nothing in Mesh Lab uses it; it goes in a later version.")]
        public static void Flush() => Notify(force: true);

        // ────────────────────────────────────────────────────────────
        //  Background-thread progress drain
        // ────────────────────────────────────────────────────────────
        // Direct Report() calls from a non-main thread (e.g. inside
        // GroupedShellTransfer.TransferCore running under Task.Run) silently
        // no-op: Progress.Report and EditorWindow.Repaint both require the
        // main thread, so they get swallowed by the try/catch wrapper.
        //
        // The drain pattern: background threads write to a slot via
        // ReportFromBackground; a main-thread EditorApplication.update tick
        // reads the slot and replays it through the regular Report path so
        // the strip + Background Tasks panel both update correctly.
        //
        // Slot reads / writes are atomic-swapped through Interlocked.Exchange
        // so the snapshot+clear sequence in BgPump can't race a concurrent
        // writer and lose an update.
        //
        // The update hook is registered ONCE on assembly load from the main
        // thread (InitializeOnLoadMethod) — registering EditorApplication.update
        // from a background ReportFromBackground caller would touch a Unity
        // API from the wrong thread.
        static string _bgPhase;
        static string _bgDetail;

        [InitializeOnLoadMethod]
        static void HookBgPump()
        {
            EditorApplication.update -= BgPump;
            EditorApplication.update += BgPump;
        }

        /// <summary>
        /// Thread-safe version of Report for background callers. Stores the
        /// payload in a slot drained by the main-thread EditorApplication
        /// .update pump. Safe to call from Task.Run / ThreadPool.
        /// </summary>
        public static void ReportFromBackground(string phase, string detail = null)
        {
            Sign();
            // Interlocked.Exchange on object references is atomic — a
            // concurrent BgPump that interleaves with this writer either
            // sees the old value (and gets replayed next tick because we
            // re-stamp) or the new value (and clears it normally).
            System.Threading.Interlocked.Exchange(ref _bgPhase, phase);
            System.Threading.Interlocked.Exchange(ref _bgDetail, detail);
        }

        static void BgPump()
        {
            WatchStall(EditorApplication.timeSinceStartup);
            // A cancel asked from another thread (Escape while the editor was held) shows in the strip.
            if (_snapshot.active && !_snapshot.cancelRequested && CancelRequested)
            {
                _snapshot.cancelRequested = true;
                Notify(force: true);
            }
            // Atomic snapshot+clear so a writer racing the read-then-null
            // sequence can't have its update silently overwritten.
            string phase  = System.Threading.Interlocked.Exchange(ref _bgPhase, null);
            string detail = System.Threading.Interlocked.Exchange(ref _bgDetail, null);
            if (phase == null && detail == null) return;

            // Update the snapshot via the normal SetPhase / Report path so
            // both the inline strip and the Background Tasks panel reflect
            // the same state.
            if (phase != null) SetPhase(phase, fraction: -1f, detail: detail);
            else               Report(-1f, detail);
        }

        // ────────────────────────────────────────────────────────────
        //  Watchdog for operations that are no UiJob
        // ────────────────────────────────────────────────────────────
        // An operation driven by its own code (an async pipeline, a
        // poll from the editor update) that stops giving signs of life
        // while the editor runs is waiting on something that will not
        // come: an await whose task never completes, a silent worker. It
        // keeps the strip taken, and every button that waits for the
        // strip stays off. A sign of life is any Begin, Report, SetPhase
        // or ReportFromBackground. Quiet for half of StallSeconds is
        // named in the log; quiet for StallSeconds is asked to stop, as
        // the strip's Cancel asks. Only editor time seen running counts:
        // a main-thread loop that holds the editor has no frames, and the
        // machine asleep is no silence of the operation's. A UiJob is
        // judged by its own watchdog and skipped here.

        /// <summary>How long an operation that is no <see cref="UiJob"/> may give no sign of life before it is asked to stop.</summary>
        internal const double StallSeconds = 300.0;

        const double UnseenSeconds = 30.0;

        static long _signs, _seenSigns;
        static double _quiet, _lastWatch = -1;
        static bool _quietNamed, _stopAsked;

        /// <summary>This session's <see cref="StallSeconds"/> (tests set it lower).</summary>
        internal static double StallLimit { get; set; } = StallSeconds;

        /// <summary>Whether the watchdog has asked the operation in flight to stop.</summary>
        internal static bool StopAskedByWatchdog => _stopAsked;

        static void Sign() => System.Threading.Interlocked.Increment(ref _signs);

        /// <summary>One editor frame's look at the operation in flight, at editor time <paramref name="now"/>.</summary>
        internal static void WatchStall(double now)
        {
            double frame = _lastWatch < 0 ? 0 : now - _lastWatch;
            _lastWatch = now;
            long signs = System.Threading.Interlocked.Read(ref _signs);
            if (!_snapshot.active || UiJob.Current != null || signs != _seenSigns)
            {
                _seenSigns = signs;
                _quiet = 0;
                _quietNamed = false;
                if (!_snapshot.active) _stopAsked = false;
                return;
            }
            if (frame > 0 && frame < UnseenSeconds) _quiet += frame;
            if (_stopAsked) return;
            string seconds = _quiet.ToString("0", System.Globalization.CultureInfo.InvariantCulture);
            if (_quiet >= StallLimit)
            {
                _stopAsked = true;
                if (_snapshot.cancelable)
                {
                    UvtLog.Warn($"\"{_snapshot.title}\" ({_snapshot.phase}) has given no sign of life for {seconds} s while the editor ran: "
                        + "it waits on something that does not come. The watchdog asks it to stop, as Cancel does.");
                    RequestCancel();
                }
                else
                    UvtLog.Warn($"\"{_snapshot.title}\" ({_snapshot.phase}) has given no sign of life for {seconds} s while the editor ran, "
                        + "and it cannot be cancelled: it waits on something that does not come.");
                return;
            }
            if (!_quietNamed && _quiet >= StallLimit / 2)
            {
                _quietNamed = true;
                UvtLog.Warn($"\"{_snapshot.title}\" ({_snapshot.phase}) has given no sign of life for {seconds} s. "
                    + $"It is asked to stop at {StallLimit:0} s unless it reports progress before.");
            }
        }
    }
}
