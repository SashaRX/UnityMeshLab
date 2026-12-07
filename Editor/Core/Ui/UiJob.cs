// UiJob.cs — a tab's long operation that never holds the editor.
//
// A job is a list of stages, run in order, each in the one way that keeps the main
// thread free:
//
//   InSlices  on the main thread, a few steps per editor frame: an iterator that
//             reads Unity objects (meshes, the scene) or writes them back, yielding
//             its progress after each piece. Steps run until SliceSeconds of a frame
//             are spent: the budget is checked between steps, so a step must be
//             short (one mesh, one object), and a long one holds the frame for as
//             long as it takes.
//   OnWorker  on a worker thread: the calculation, over plain arrays. No Unity
//             objects there. It reports progress and watches the cancel token.
//   AtOnce    on the main thread in one call: what Unity does not let us split
//             (an asset import, an FBX write). Keep it for those.
//
// Progress, the phase and Cancel go through UvProgress: the strip at the bottom of
// the window and Unity's Background Tasks. One job runs at a time; a button that
// would start another takes UiJob.BusyReason as its `blockedBy`.
//
// Cancel stops any job. A sliced stage stops between two steps and an AtOnce call
// that has not begun does not run. A worker stops at its next look at the token; one
// still running CancelSeconds after the cancel is left behind: the job ends as
// Cancelled and frees the window, the stage runs to its end on its own, nothing of
// it is used and script reloads wait for it. Its thread is never killed: a thread
// stopped by force leaves locks taken and a file half written. What a job saves it
// saves in its last stages, on the main thread, whole or not at all (WholeFile), so
// a cancel before them leaves every file as it was.
//
//   new UiJob("Generate LODs")
//       .InSlices("Reading meshes", () => ReadMeshes(input))
//       .OnWorker("Simplifying", worker => Simplify(input, worker))
//       .InSlices("Writing meshes", () => WriteMeshes(input))
//       .Then((outcome, error) => ShowResult(outcome));
//
// The stages share their data through what the lambdas capture. A stage that throws
// ends the job as Failed; the stages after it do not run and Then is told.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;

namespace SashaRX.UnityMeshLab
{
    internal enum UiJobOutcome
    {
        /// <summary>Every stage ran.</summary>
        Done,
        /// <summary>The user cancelled; the stages after the cancel did not run.</summary>
        Cancelled,
        /// <summary>A stage threw; the stages after it did not run.</summary>
        Failed,
    }

    /// <summary>What a worker stage gets: the cancel token and where to report progress. Safe on any thread.</summary>
    internal sealed class UiJobWorker
    {
        readonly object gate = new object();
        float fraction = -1f;
        string detail;

        internal UiJobWorker(CancellationToken token) { Token = token; }

        internal CancellationToken Token { get; }
        internal bool Cancelled => Token.IsCancellationRequested;

        /// <summary>Ends the stage as cancelled when the user asked for it. Call between pieces of work.</summary>
        internal void ThrowIfCancelled() => Token.ThrowIfCancellationRequested();

        /// <summary>Progress 0..1 (below 0: unknown) and an optional line of detail; shown from the next editor frame.</summary>
        internal void Report(float fraction, string detail = null)
        {
            lock (gate)
            {
                this.fraction = fraction;
                this.detail = detail;
            }
        }

        internal void Read(out float fraction, out string detail)
        {
            lock (gate)
            {
                fraction = this.fraction;
                detail = this.detail;
            }
        }
    }

    internal sealed class UiJob
    {
        /// <summary>
        /// The time a sliced stage's steps may take of one editor frame before the rest wait for the next. Checked
        /// between steps: one step longer than this still runs whole.
        /// </summary>
        internal const double SliceSeconds = 0.016;

        /// <summary>
        /// How long a worker stage has to stop after Cancel. One still running then is left behind: the job ends as
        /// Cancelled without it (see <see cref="LeftBehind"/>).
        /// </summary>
        internal const double CancelSeconds = 5.0;

        sealed class Stage
        {
            internal string phase;
            internal Func<IEnumerator<float>> slices;
            internal Action<UiJobWorker> work;
            internal Action once;
        }

        // A worker stage its job ended without: still running, with its token cancelled.
        sealed class LateWorker
        {
            internal string title, phase;
            internal Task task;
            internal CancellationTokenSource cancellation;
        }

        static readonly List<LateWorker> late = new List<LateWorker>();

        readonly List<Stage> stages = new List<Stage>();
        readonly List<Action<UiJobOutcome, Exception>> finished = new List<Action<UiJobOutcome, Exception>>();

        int index = -1;
        IEnumerator<float> steps;
        Task task;
        UiJobWorker worker;
        CancellationTokenSource cancellation;
        bool cancelRequested, pumping;
        Stopwatch sinceCancel;

        internal UiJob(string title) { Title = title; }

        /// <summary>The job in flight, if any.</summary>
        internal static UiJob Current { get; private set; }

        internal string Title { get; }
        internal bool IsRunning => Current == this;

        /// <summary>
        /// This job's wait for a worker stage after Cancel, in seconds: <see cref="CancelSeconds"/> unless the
        /// job sets another before it starts.
        /// </summary>
        internal double CancelWait { get; set; } = CancelSeconds;

        /// <summary>
        /// The worker stages still running after their jobs were cancelled and ended without them. They block no
        /// new job; a script reload waits for them.
        /// </summary>
        internal static int LeftBehind => late.Count;

        /// <summary>
        /// Why no job can start now, as a button's <c>blockedBy</c>: another job or an
        /// older operation owns the progress strip. Null when one can.
        /// </summary>
        internal static string BusyReason
        {
            get
            {
                if (Current != null) return "Wait for \"" + Current.Title + "\" to finish, or cancel it.";
                if (UvProgress.IsActive) return "Wait for \"" + UvProgress.Current.title + "\" to finish.";
                return null;
            }
        }

        /// <summary>A main-thread stage run a few steps per frame; each step yields the stage's progress 0..1.</summary>
        internal UiJob InSlices(string phase, Func<IEnumerator<float>> slices)
        {
            stages.Add(new Stage { phase = phase, slices = slices });
            return this;
        }

        /// <summary>A stage on a worker thread. No Unity objects in it.</summary>
        internal UiJob OnWorker(string phase, Action<UiJobWorker> work)
        {
            stages.Add(new Stage { phase = phase, work = work });
            return this;
        }

        /// <summary>A main-thread stage in one call, for what cannot be split. The editor waits for it.</summary>
        internal UiJob AtOnce(string phase, Action once)
        {
            stages.Add(new Stage { phase = phase, once = once });
            return this;
        }

        /// <summary>Called on the main thread when the job is over, whichever way; the error only for Failed.</summary>
        internal UiJob Then(Action<UiJobOutcome, Exception> callback)
        {
            finished.Add(callback);
            return this;
        }

        /// <summary>
        /// Starts the job; false when it cannot start (see <see cref="BusyReason"/>), has no
        /// stage or was started before. With <paramref name="pump"/> off nothing advances it but the caller's
        /// own <see cref="Advance"/> calls (tests).
        /// </summary>
        internal bool Start(bool pump = true)
        {
            if (stages.Count == 0 || index >= 0 || BusyReason != null) return false;
            index = 0;
            cancellation = new CancellationTokenSource();
            Occupy(this);
            // A script reload in the middle would drop the worker and the stages left.
            EditorApplication.LockReloadAssemblies();
            UvProgress.Begin(Title, cancelable: true);
            pumping = pump;
            if (pump) Subscribe(Advance);
            try { Begin(stages[0]); }
            catch (Exception error) { Finish(UiJobOutcome.Failed, error); }
            return true;
        }

        /// <summary>Asks the job to stop. The stage in flight ends at its next safe point; Then gets Cancelled.</summary>
        internal void Cancel()
        {
            if (!IsRunning || cancelRequested) return;
            cancelRequested = true;
            sinceCancel = Stopwatch.StartNew();
            cancellation.Cancel();
            UvProgress.RequestCancel();
        }

        /// <summary>One editor frame's share of the job.</summary>
        internal void Advance()
        {
            if (!IsRunning) return;
            if (UvProgress.CancelRequested) Cancel();
            try
            {
                if (task != null) AdvanceWorker();
                else if (cancelRequested) Finish(UiJobOutcome.Cancelled, null);
                else if (steps != null) AdvanceSlices();
                else NextStage();
            }
            catch (OperationCanceledException)
            {
                Finish(UiJobOutcome.Cancelled, null);
            }
            catch (Exception error)
            {
                Finish(UiJobOutcome.Failed, error);
            }
        }

        void Begin(Stage stage)
        {
            if (stage.slices != null)
            {
                UvProgress.SetPhase(stage.phase, 0f);
                steps = stage.slices();
            }
            else if (stage.work != null)
            {
                UvProgress.SetPhase(stage.phase, -1f);
                worker = new UiJobWorker(cancellation.Token);
                var work = stage.work;
                var context = worker;
                task = Task.Run(() => work(context), cancellation.Token);
            }
            else
                UvProgress.SetPhase(stage.phase, -1f);
        }

        void AdvanceSlices()
        {
            var clock = Stopwatch.StartNew();
            bool more;
            do
            {
                more = steps.MoveNext();
            }
            while (more && !cancelRequested && clock.Elapsed.TotalSeconds < SliceSeconds);
            // A step may cancel its own job: nothing runs after it, also when it was the stage's last.
            if (cancelRequested) Finish(UiJobOutcome.Cancelled, null);
            else if (more) UvProgress.Report(steps.Current);
            else
            {
                var ended = steps;
                steps = null;
                ended.Dispose();
                NextStage();
            }
        }

        void AdvanceWorker()
        {
            if (!task.IsCompleted)
            {
                if (cancelRequested && sinceCancel.Elapsed.TotalSeconds >= CancelWait)
                {
                    LeaveBehind();
                    return;
                }
                worker.Read(out float fraction, out string detail);
                UvProgress.Report(fraction, detail);
                return;
            }
            var done = task;
            task = null;
            worker = null;
            if (done.IsFaulted) Finish(UiJobOutcome.Failed, Unwrap(done.Exception));
            else if (done.IsCanceled || cancelRequested) Finish(UiJobOutcome.Cancelled, null);
            else NextStage();
        }

        // The worker did not stop in time: the job ends without it. The thread is not killed, it runs to its end with
        // its token cancelled; the token's source lives as long as it does, and so does the lock on script reloads.
        void LeaveBehind()
        {
            var left = new LateWorker { title = Title, phase = stages[index].phase, task = task, cancellation = cancellation };
            task = null;
            worker = null;
            cancellation = null;
            UvtLog.Warn("[" + Title + "] \"" + left.phase + "\" did not stop within " + CancelWait.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)
                + " s of Cancel. The job is over; the stage ends on its own, nothing of it is used, and scripts reload once it has ended.");
            Keep(left);
            Finish(UiJobOutcome.Cancelled, null);
        }

        /// <summary>
        /// The worker of a run that is no job (a tab's own, advanced from the editor update) left as a job's worker
        /// is: the run is over without it, script reloads wait for it, and <paramref name="cancellation"/>, the
        /// source of the token it reads, is disposed once it has ended.
        /// </summary>
        internal static void LeaveBehind(string title, string phase, Task task, CancellationTokenSource cancellation)
        {
            UvtLog.Warn("[" + title + "] \"" + phase + "\" had not stopped when its run was ended. It ends on its own, nothing of it is used, "
                + "and scripts reload once it has ended.");
            Keep(new LateWorker { title = title, phase = phase, task = task, cancellation = cancellation });
        }

        static void Keep(LateWorker left)
        {
            EditorApplication.LockReloadAssemblies();
            if (late.Count == 0) Subscribe(WatchLeftBehind);
            late.Add(left);
        }

        /// <summary>One editor frame's look at the stages left behind: one that has ended gives script reloads back.</summary>
        internal static void WatchLeftBehind()
        {
            for (int i = late.Count - 1; i >= 0; i--)
            {
                var left = late[i];
                if (!left.task.IsCompleted) continue;
                late.RemoveAt(i);
                EditorApplication.UnlockReloadAssemblies();
                left.cancellation.Dispose();
                // Its error is read here, so it is not reported later as one nobody looked at.
                var error = left.task.IsFaulted ? Unwrap(left.task.Exception) : null;
                UvtLog.Info("[" + left.title + "] \"" + left.phase + "\" ended after its job was cancelled"
                    + (error == null || error is OperationCanceledException ? "." : ": " + error.Message));
            }
            if (late.Count == 0) Unsubscribe(WatchLeftBehind);
        }

        // The stage in flight is over: the next one begins, or the job ends. An AtOnce
        // stage has nothing to wait for, so it runs here, in the frame after its phase
        // was shown.
        void NextStage()
        {
            var current = stages[index];
            if (current.once != null) current.once();
            // The call may cancel its own job: the stages after it do not run, and the job does not end as Done.
            if (cancelRequested)
            {
                Finish(UiJobOutcome.Cancelled, null);
                return;
            }
            index++;
            if (index >= stages.Count) Finish(UiJobOutcome.Done, null);
            else Begin(stages[index]);
        }

        // The end, whichever way. What frees the editor comes first and cannot be skipped:
        // nothing a stage left behind (an iterator whose Dispose throws) may keep the
        // strip taken or script reloads locked.
        void Finish(UiJobOutcome outcome, Exception error)
        {
            var unfinished = steps;
            steps = null;
            if (pumping) Unsubscribe(Advance);
            pumping = false;
            Occupy(null);
            EditorApplication.UnlockReloadAssemblies();
            cancellation?.Dispose();
            try { unfinished?.Dispose(); }
            catch (Exception disposeError) { UvtLog.Error("[" + Title + "] Leaving a stage: " + disposeError); }
            if (outcome == UiJobOutcome.Done) UvProgress.End();
            else if (outcome == UiJobOutcome.Cancelled) UvProgress.Cancel();
            else
            {
                UvProgress.Fail(error.Message);
                UvtLog.Error("[" + Title + "] " + error);
            }
            foreach (var callback in finished.ToArray())
            {
                try { callback(outcome, error); }
                catch (Exception callbackError) { UvtLog.Error("[" + Title + "] After the job: " + callbackError); }
            }
        }

        static Exception Unwrap(AggregateException error)
        {
            var flat = error.Flatten();
            return flat.InnerExceptions.Count == 1 ? flat.InnerExceptions[0] : flat;
        }

        static void Occupy(UiJob job) => Current = job;
        static void Subscribe(EditorApplication.CallbackFunction callback) => EditorApplication.update += callback;
        static void Unsubscribe(EditorApplication.CallbackFunction callback) => EditorApplication.update -= callback;
    }
}
