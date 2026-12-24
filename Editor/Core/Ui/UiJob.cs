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
//             long as it takes. A step over StepBudgetSeconds is named in the log.
//   OnWorker  on a worker thread: the calculation, over plain arrays. No Unity
//             objects there. It reports progress and watches the cancel token.
//   AtOnce    on the main thread in one call: what Unity does not let us split
//             (an asset import, a Tetrahedralize). Each use is listed with its reason
//             in Tools~/main_thread_holds.txt; CI (Tools~/check_main_thread.py)
//             fails on a new one. Pure work never goes here: it is a worker stage.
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
//
// The watchdog stops what hangs and lets what is slow go on. It judges signs of life,
// never the time a stage takes:
//
//   A worker stage that gives no sign of life for its stall limit (StallSeconds, or the
//   one the stage sets) is stopped as if cancelled, and the job ends as Failed with a
//   UiJobStalledException naming the stage. A sign of life is any Report, Alive,
//   ThrowIfCancelled or look at Cancelled: a worker that is slow but reports runs as
//   long as it takes.
//   A step on the main thread cannot be stopped from outside: nothing runs on the main
//   thread while it does. A watch thread writes to the log which job and stage hold the
//   editor after HoldWarnSeconds, again later, so a frozen editor names its cause in
//   Editor.log. A long loop in a step calls UiJob.Checkpoint(progress): while the
//   progress moves it runs on; when it has stood still for MainStallSeconds the next
//   Checkpoint throws and the job ends as Failed. UiLoopGuard caps a loop's rounds and
//   is a checkpoint too.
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
        /// <summary>
        /// A stage threw, or the watchdog stopped one that gave no sign of life (a <see cref="UiJobStalledException"/>);
        /// the stages after it did not run.
        /// </summary>
        Failed,
    }

    /// <summary>
    /// What the watchdog ends a job with when a stage hung: no sign of life for its stall limit. The job ends as
    /// <see cref="UiJobOutcome.Failed"/> with this as its error, its message naming the job, the stage and the wait.
    /// </summary>
    internal sealed class UiJobStalledException : TimeoutException
    {
        internal UiJobStalledException(string job, string phase, string why)
            : base("\"" + phase + "\" " + why + ". The watchdog stopped it: a stage that reports progress is never stopped, so this one hung.")
        {
            Job = job;
            Phase = phase;
        }

        internal string Job { get; }
        internal string Phase { get; }
    }

    /// <summary>What a worker stage gets: the cancel token and where to report progress. Safe on any thread.</summary>
    internal sealed class UiJobWorker
    {
        readonly object gate = new object();
        float fraction = -1f;
        string detail;
        long beats;

        internal UiJobWorker(CancellationToken token) { Token = token; }

        internal CancellationToken Token { get; }

        /// <summary>Whether the stage is asked to stop. A look at it is a sign of life for the watchdog.</summary>
        internal bool Cancelled
        {
            get
            {
                Alive();
                return Token.IsCancellationRequested;
            }
        }

        /// <summary>Ends the stage as cancelled when the user asked for it. Call between pieces of work; a sign of life too.</summary>
        internal void ThrowIfCancelled()
        {
            Alive();
            Token.ThrowIfCancellationRequested();
        }

        /// <summary>
        /// A sign of life with no progress to tell: the stage is working, only slowly. A stage that calls nothing of this
        /// worker for its stall limit is stopped by the watchdog (see <see cref="UiJob.StallSeconds"/>).
        /// </summary>
        internal void Alive() => Interlocked.Increment(ref beats);

        /// <summary>How many signs of life the stage has given; read by the job each frame.</summary>
        internal long Beats => Interlocked.Read(ref beats);

        /// <summary>Progress 0..1 (below 0: unknown) and an optional line of detail; shown from the next editor frame. A sign of life.</summary>
        internal void Report(float fraction, string detail = null)
        {
            Alive();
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
        internal const double SliceSeconds = 0.008;

        /// <summary>
        /// The longest a single main-thread step (a sliced step or an AtOnce call) should hold the editor. A step over it is
        /// named in the log when its stage ends, with its longest time: that step is to be split or moved to a worker.
        /// </summary>
        internal const double StepBudgetSeconds = 0.05;

        /// <summary>
        /// A stage marked adaptive (<see cref="InSlices(string, Func{IEnumerator{float}}, double, Func{string}, bool)"/>)
        /// takes up to this share of the time the editor spent on its own frame since the stage's last steps, when that is
        /// more than its slice: in a heavy scene whose frames take 40 ms, a read that took 6 ms of each ran for minutes.
        /// </summary>
        internal const double AdaptiveShare = 0.5;

        /// <summary>The most an adaptive stage's steps take of one frame: far under <see cref="StepBudgetSeconds"/>.</summary>
        internal const double AdaptiveMaxSeconds = 0.02;

        /// <summary>
        /// An adaptive stage's slice of a frame: its own slice, or up to <see cref="AdaptiveShare"/> of the editor's own time
        /// since its last steps (<paramref name="editorSeconds"/>, negative: not known yet), at most <see cref="AdaptiveMaxSeconds"/>.
        /// </summary>
        internal static double AdaptiveSlice(double slice, double editorSeconds)
        {
            if (editorSeconds <= 0) return slice;
            return Math.Max(slice, Math.Min(AdaptiveMaxSeconds, editorSeconds * AdaptiveShare));
        }

        /// <summary>
        /// The stages whose main-thread steps went over <see cref="StepBudgetSeconds"/> since the editor started (or
        /// <see cref="ClearOverBudget"/>): "job / stage" and its longest step in seconds. For tests and Diagnostics.
        /// </summary>
        internal static IReadOnlyList<KeyValuePair<string, double>> OverBudget => overBudget;

        static readonly List<KeyValuePair<string, double>> overBudget = new List<KeyValuePair<string, double>>();

        /// <summary>
        /// The stages with a step over <see cref="StepBudgetSeconds"/> by a call of Unity's alone (<see cref="UnityCall"/>):
        /// "job / stage (the call)" and the longest such step's whole time in seconds, the call's and ours together.
        /// Nothing in them is ours to split.
        /// </summary>
        internal static IReadOnlyList<KeyValuePair<string, double>> CallsOverBudget => callsOverBudget;

        static readonly List<KeyValuePair<string, double>> callsOverBudget = new List<KeyValuePair<string, double>>();

        internal static void ClearOverBudget()
        {
            overBudget.Clear();
            callsOverBudget.Clear();
        }

        /// <summary>
        /// How long a worker stage has to stop after Cancel. One still running then is left behind: the job ends as
        /// Cancelled without it (see <see cref="LeftBehind"/>).
        /// </summary>
        internal const double CancelSeconds = 5.0;

        /// <summary>
        /// How long a worker stage may give no sign of life (<see cref="UiJobWorker.Report"/>, <see cref="UiJobWorker.Alive"/>,
        /// a look at its cancel) before the watchdog stops it, unless the stage sets its own limit. Not a limit on the
        /// stage's time: one that reports runs as long as it takes.
        /// </summary>
        internal const double StallSeconds = 300.0;

        /// <summary>
        /// How long a main-thread step's <see cref="Checkpoint"/> progress may stand still before the next Checkpoint
        /// stops the job. The editor is frozen meanwhile: nobody can press Cancel.
        /// </summary>
        internal const double MainStallSeconds = 60.0;

        /// <summary>After how long a step that holds the main thread is named in the log, by the watch thread.</summary>
        internal const double HoldWarnSeconds = 10.0;

        // Silence the editor did not see: frames that stopped coming for this long (the machine asleep, a modal
        // import) are not counted against a worker.
        const double UnseenSeconds = 30.0;

        sealed class Stage
        {
            internal string phase;
            internal Func<IEnumerator<float>> slices;
            internal Action<UiJobWorker> work;
            internal Action once;
            internal double stall;
            internal double slice = SliceSeconds;
            internal bool adaptive;
            internal Func<string> detail;
        }

        // When the current sliced stage's steps last gave the frame back (clock seconds; negative: not yet).
        double slicesEnded = -1;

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

        // The watchdog. A stall is the reason the job is being stopped; null while it is not.
        UiJobStalledException stall;
        readonly Stopwatch clock = new Stopwatch();
        long seenBeats;
        double quietSince, lastFrame;
        bool stallWarned;

        // The stage's main-thread steps over StepBudgetSeconds: how many, the longest, and what that one was doing (Doing).
        int stepsOver;
        double longestStep;
        string longestDoing;
        // The stage's steps over the budget by a call of Unity's alone (UnityCall): how many, the longest, which call.
        int callsOver;
        // The longest such step's whole time, its time in Unity's calls, and the longest of those calls.
        double longestCallStep, longestCallShare;
        string longestCall;

        // A step on the main thread in flight: since when (Stopwatch ticks, 0 when none), which stage, how often the
        // watch thread has named it. Read by the watch thread.
        long holdStarted;
        // The user's time in dialogs (UiHoldMeter.AnsweringNow) when the step began and when its progress last moved:
        // a dialog's wait is the user's, not a hold, and is taken out of both.
        long holdAnsweredFrom, holdQuietAnswered;
        volatile string holdPhase;
        int holdWarnings;
        int mainThread;
        // The step's Checkpoint progress, and since when it stands.
        float holdFraction;
        string holdDetail;
        long holdQuietFrom;
        // What the step says it is doing (Doing; null until it says) and since when, and the part of the step that took
        // the longest so far: a step that says several things is named by the one most of its time went into.
        // A part's time is counted as the step's is: without the user's in dialogs (holdDoingAnswered at its start).
        // What a step does before it says anything has no name: when that is its longest part, the step is named as
        // "before" the first thing it said (holdFirstDoing).
        string holdDoing, holdLongestDoing, holdFirstDoing;
        long holdDoingFrom, holdDoingAnswered, holdLongestDoingTicks;
        // The part said last is one call of Unity's (UnityCall); the step's time in such calls, and the longest of them.
        bool holdDoingIsCall;
        long holdCallTicks, holdLongestCallTicks;
        string holdLongestCall;

        static Timer watch;
        static UiJob watched;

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

        /// <summary>This job's <see cref="MainStallSeconds"/>, settable before it starts (tests).</summary>
        internal double MainStallLimit { get; set; } = MainStallSeconds;

        /// <summary>This job's <see cref="HoldWarnSeconds"/>, settable before it starts (tests).</summary>
        internal double HoldWarnAfter { get; set; } = HoldWarnSeconds;

        /// <summary>
        /// Set, before the start, on a job nobody sits before (a command an agent gave, Editor/Commands): a dialog that one
        /// of its main-thread steps would open is not shown but answered as its Cancel answers it (<see cref="UiDialogs"/>),
        /// and this hears what was asked. Null on a job a person started.
        /// </summary>
        internal Action<string> Unattended { get; set; }

        /// <summary>
        /// Who hears a question in the user's place now: the <see cref="Unattended"/> of the job whose main-thread step is
        /// running. Null where the user is asked, also for a button pressed while such a job is in flight.
        /// </summary>
        internal static Action<string> AskedInstead => At()?.Unattended;

        /// <summary>How many times the watch thread has named the main-thread step in flight in the log.</summary>
        internal int HoldWarnings => Volatile.Read(ref holdWarnings);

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

        /// <summary>
        /// As InSlices, its steps given <paramref name="sliceSeconds"/> of a frame (not <see cref="SliceSeconds"/>), and
        /// <paramref name="detail"/> (may be null) read after each frame's steps for the strip's line under the phase.
        /// </summary>
        internal UiJob InSlices(string phase, Func<IEnumerator<float>> slices, double sliceSeconds, Func<string> detail = null)
            => InSlices(phase, slices, sliceSeconds, detail, false);

        /// <summary>
        /// As InSlices with a slice of a frame; <paramref name="adaptive"/>: when the editor's own frames are long, the steps
        /// take a larger part of each (<see cref="AdaptiveSlice"/>), so that a read of many short steps does not crawl in a
        /// heavy scene. A step stays as short as its iterator makes it.
        /// </summary>
        internal UiJob InSlices(string phase, Func<IEnumerator<float>> slices, double sliceSeconds, Func<string> detail, bool adaptive)
        {
            stages.Add(new Stage
            {
                phase = phase, slices = slices, slice = sliceSeconds > 0 ? sliceSeconds : SliceSeconds, detail = detail, adaptive = adaptive,
            });
            return this;
        }

        /// <summary>
        /// Called by a sliced step that has nothing to do until a later frame (it waits for a worker or for a Unity
        /// asynchronous operation): the stage's other steps wait for the next frame instead of filling this one's slice.
        /// Nothing happens outside a job's sliced step.
        /// </summary>
        internal static void RestOfFrame()
        {
            var job = At();
            if (job != null) job.resting = true;
        }

        bool resting;

        /// <summary>
        /// For a sliced step whose piece of work is pure (no Unity object): runs <paramref name="work"/> on a worker and yields
        /// <paramref name="progress"/> each frame until it ends, the frame given back to the editor meanwhile; then hands its
        /// result to <paramref name="take"/> on the main thread. An error of the work is thrown here, on the main thread.
        /// When the job stops first (Cancel, a failure), the work's token is cancelled and a work still running is left
        /// behind as a cancelled worker stage is (<see cref="LeaveBehind(string, string, Task, CancellationTokenSource)"/>).
        /// <code>
        /// var wait = UiJob.Wait("Reading the FBX", token => ReadFile(input, token), r => read = r, 0.5f);
        /// while (wait.MoveNext()) yield return wait.Current;
        /// </code>
        /// <paramref name="abandon"/>, when given, gets a result that is never taken (the job stopped after the work ended, or a
        /// work left behind ended after all): what it holds (a loaded document, a scratch folder) is let go there. It runs on
        /// the main thread, or on the worker for a work left behind.
        /// </summary>
        internal static IEnumerator<float> Wait<T>(string phase, Func<CancellationToken, T> work, Action<T> take, float progress,
            Action<T> abandon = null)
        {
            string title = Current?.Title ?? "Mesh Lab";
            var cancellation = new CancellationTokenSource();
            var running = Task.Run(() => work(cancellation.Token), cancellation.Token);
            bool over = false;
            try
            {
                while (!running.IsCompleted)
                {
                    RestOfFrame();
                    yield return progress;
                }
                over = true;
                cancellation.Dispose();
                // Complete here: the result, or the work's own error, is read without a wait.
                take(running.GetAwaiter().GetResult());
            }
            finally
            {
                if (!over)
                {
                    cancellation.Cancel();
                    // The release of a result never taken is part of the work: a work left behind is watched (reloads locked)
                    // until its release is over too.
                    var watched = abandon == null ? running : running.ContinueWith(ended =>
                        {
                            if (ended.Status == TaskStatus.RanToCompletion) abandon(ended.Result);
                        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                    if (watched.IsCompleted) cancellation.Dispose();
                    else LeaveBehind(title, phase, watched, cancellation);
                }
            }
        }

        /// <summary>
        /// <see cref="Wait"/> for steps that run in a job (<paramref name="sliced"/>) or in one call, as in batch mode: there the
        /// work is done at once, on the thread that goes through the steps.
        /// </summary>
        internal static IEnumerator<float> WaitIf<T>(bool sliced, string phase, Func<CancellationToken, T> work, Action<T> take, float progress)
        {
            if (!sliced)
            {
                take(work(CancellationToken.None));
                yield break;
            }
            using var waiting = Wait(phase, work, take, progress);
            while (waiting.MoveNext()) yield return waiting.Current;
        }

        /// <summary><see cref="WaitIf{T}"/> of a work that hands nothing over: what it makes stands in what it was given.</summary>
        internal static IEnumerator<float> WaitIf(bool sliced, string phase, Action<CancellationToken> work, float progress)
            => WaitIf(sliced, phase, token => { work(token); return true; }, _ => { }, progress);

        /// <summary>
        /// The steps of a sliced stage run in this call, one after another, for a caller that waits for what they make (a
        /// test, batch mode, the synchronous form of an operation that a tab runs as a job). The progress they yield has no
        /// reader; the steps are disposed, also when one throws.
        /// </summary>
        internal static void RunToEnd<T>(IEnumerator<T> steps)
        {
            using (steps)
                while (steps.MoveNext()) { /* each step does its work */ }
        }

        /// <summary>
        /// How many frames' slices of sliced stages have run (counted at the start of each): steps that share a count ran in
        /// one stretch, the editor held all along.
        /// </summary>
        internal static long SliceFrames { get; private set; }

        /// <summary>
        /// A stage on a worker thread. No Unity objects in it. <paramref name="stallSeconds"/>: how long it may give no
        /// sign of life before the watchdog stops it (<see cref="StallSeconds"/> by default; 0 or below: never). A stage
        /// that sits in one native call with no callback for minutes sets a longer one, never none without a reason.
        /// </summary>
        internal UiJob OnWorker(string phase, Action<UiJobWorker> work, double stallSeconds = StallSeconds)
        {
            stages.Add(new Stage { phase = phase, work = work, stall = stallSeconds });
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
            mainThread = Thread.CurrentThread.ManagedThreadId;
            clock.Restart();
            Occupy(this);
            Watch(this);
            // A script reload in the middle would drop the worker and the stages left.
            EditorApplication.LockReloadAssemblies();
            UvProgress.Begin(Title, cancelable: true);
            pumping = pump;
            if (pump) Subscribe(Advance);
            try { Begin(stages[0]); }
            catch (Exception error) { Finish(UiJobOutcome.Failed, error); }
            return true;
        }

        // Holds of Cancel (HoldCancel) open now, and whether a Cancel waits for the last to end.
        int cancelHolds;
        bool cancelWaiting;

        /// <summary>
        /// From here until the returned scope is disposed, a Cancel of the current job waits: the job's steps go on, and
        /// the Cancel takes effect at the first step boundary after it. For work past its point of no return split into
        /// steps so the editor draws between them (a file written, then imported, then the scene relinked to it). Null
        /// with no job running.
        /// </summary>
        internal static IDisposable HoldCancel()
        {
            var job = Current;
            if (job == null) return null;
            job.cancelHolds++;
            return new CancelHold(job);
        }

        /// <summary>Whether a Cancel of this job waits for a HoldCancel scope to end: its steps past a point of no return go on.</summary>
        internal bool CancelHeld => IsRunning && cancelHolds > 0;

        /// <summary>
        /// Whether a Cancel of this job waits for a HoldCancel scope to end. A step holding it over work that stops on its
        /// own at <see cref="UvProgress.CancelRequested"/> (an awaited pipeline) passes the Cancel on with
        /// <see cref="PassCancelOn"/>, so that work ends and the hold with it.
        /// </summary>
        internal bool CancelWaiting => IsRunning && cancelWaiting;

        /// <summary>
        /// Called by a step that holds Cancel over work that watches <see cref="UvProgress.CancelRequested"/> and not the
        /// job: a Cancel the hold keeps waiting is asked of that work too. Nothing happens with no job or no Cancel waiting.
        /// </summary>
        internal static void PassCancelOn()
        {
            var job = Current;
            if (job != null && job.CancelWaiting && !UvProgress.CancelRequested) UvProgress.RequestCancel();
        }

        sealed class CancelHold : IDisposable
        {
            UiJob job;
            internal CancelHold(UiJob job) => this.job = job;

            public void Dispose()
            {
                var held = job;
                job = null;
                if (held == null || --held.cancelHolds > 0) return;
                if (held.cancelWaiting)
                {
                    held.cancelWaiting = false;
                    held.Cancel();
                }
            }
        }

        /// <summary>Asks the job to stop. The stage in flight ends at its next safe point; Then gets Cancelled.</summary>
        internal void Cancel()
        {
            if (!IsRunning || cancelRequested || stall != null) return;
            if (cancelHolds > 0)
            {
                cancelWaiting = true;
                return;
            }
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
            catch (OperationCanceledException) when (stall == null)
            {
                Finish(UiJobOutcome.Cancelled, null);
            }
            catch (Exception error)
            {
                // A step that turned the watchdog's stop into an error of its own was stopped all the same.
                Finish(UiJobOutcome.Failed, stall ?? error);
            }
        }

        void Begin(Stage stage)
        {
            if (stage.slices != null)
            {
                UvProgress.SetPhase(stage.phase, 0f);
                slicesEnded = -1;
                steps = stage.slices();
            }
            else if (stage.work != null)
            {
                UvProgress.SetPhase(stage.phase, -1f);
                worker = new UiJobWorker(cancellation.Token);
                seenBeats = 0;
                quietSince = lastFrame = clock.Elapsed.TotalSeconds;
                stallWarned = false;
                var work = stage.work;
                var context = worker;
                task = Task.Run(() => work(context), cancellation.Token);
            }
            else
                UvProgress.SetPhase(stage.phase, -1f);
        }

        void AdvanceSlices()
        {
            var frame = Stopwatch.StartNew();
            SliceFrames++;
            var stage = stages[index];
            double slice = stage.adaptive && clock.IsRunning
                ? AdaptiveSlice(stage.slice, slicesEnded < 0 ? -1 : clock.Elapsed.TotalSeconds - slicesEnded)
                : stage.slice;
            bool more;
            resting = false;
            do
            {
                Hold();
                try { more = steps.MoveNext(); }
                finally { Release(); }
            }
            while (more && !cancelRequested && stall == null && !resting && frame.Elapsed.TotalSeconds < slice);
            resting = false;
            if (clock.IsRunning) slicesEnded = clock.Elapsed.TotalSeconds;
            // A step may cancel its own job: nothing runs after it, also when it was the stage's last. A step that
            // caught the watchdog's stop and went on is stopped all the same.
            if (stall != null) Finish(UiJobOutcome.Failed, stall);
            else if (cancelRequested) Finish(UiJobOutcome.Cancelled, null);
            else if (more) UvProgress.Report(steps.Current, stage.detail?.Invoke());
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
                if ((cancelRequested || stall != null) && sinceCancel.Elapsed.TotalSeconds >= CancelWait)
                {
                    LeaveBehind();
                    return;
                }
                if (!cancelRequested && stall == null) WatchWorker();
                worker.Read(out float fraction, out string detail);
                UvProgress.Report(fraction, detail);
                return;
            }
            var done = task;
            task = null;
            worker = null;
            // Stopped by the watchdog: what the stage threw on the way out is the stop, not its own failure.
            if (stall != null) Finish(UiJobOutcome.Failed, stall);
            else if (done.IsFaulted) Finish(UiJobOutcome.Failed, Unwrap(done.Exception));
            else if (done.IsCanceled || cancelRequested) Finish(UiJobOutcome.Cancelled, null);
            else NextStage();
        }

        // One frame's look at the worker in flight: a sign of life since the last look restarts its quiet time; quiet
        // for half its limit is named in the log, for its limit it is stopped.
        void WatchWorker()
        {
            double now = clock.Elapsed.TotalSeconds;
            // Frames that stopped coming (the machine asleep, a modal import): that silence is not the worker's.
            if (now - lastFrame >= UnseenSeconds) quietSince += now - lastFrame;
            lastFrame = now;
            long beats = worker.Beats;
            if (beats != seenBeats)
            {
                seenBeats = beats;
                quietSince = now;
                stallWarned = false;
                return;
            }
            double limit = stages[index].stall;
            if (limit <= 0) return;
            double quiet = now - quietSince;
            if (quiet >= limit)
            {
                Stall("gave no sign of life for " + Seconds(quiet) + " s (its limit is " + Seconds(limit) + " s)");
                return;
            }
            if (!stallWarned && quiet >= limit / 2)
            {
                stallWarned = true;
                UvtLog.Warn("[" + Title + "] \"" + stages[index].phase + "\" has given no sign of life for " + Seconds(quiet)
                    + " s. It is stopped at " + Seconds(limit) + " s unless it reports progress before.");
            }
        }

        // The watchdog's stop of a worker stage: its token is cancelled as Cancel cancels it, and the job ends as Failed
        // with the reason once the stage has stopped, or after CancelWait without it.
        void Stall(string why)
        {
            stall = new UiJobStalledException(Title, stages[index].phase, why);
            sinceCancel = Stopwatch.StartNew();
            UvtLog.Warn("[" + Title + "] " + stall.Message);
            cancellation.Cancel();
        }

        /// <summary>
        /// Progress from a long loop in a main-thread step (a sliced step or an AtOnce call), and the one place such a
        /// step can be stopped: the editor is frozen while it runs, so nothing else can. Give the loop's progress (0..1)
        /// and an optional detail; while either moves the step runs on, however long. When neither has moved for
        /// <see cref="MainStallSeconds"/> (counted from the step's start) this throws a <see cref="UiJobStalledException"/>
        /// and the job ends as Failed; after the user's Cancel it throws an <see cref="OperationCanceledException"/>.
        /// Nothing happens outside a job's main-thread step, so code shared with workers and other callers may call it.
        /// </summary>
        internal static void Checkpoint(float progress, string detail = null) => At()?.CheckHold(true, progress, detail);

        /// <summary>
        /// A place where a main-thread step may be stopped, with no progress to tell (<see cref="UiLoopGuard"/> calls it):
        /// the step is stopped here when its progress has stood still for <see cref="MainStallSeconds"/>, or after Cancel.
        /// </summary>
        internal static void Checkpoint() => At()?.CheckHold(false, 0f, null);

        /// <summary>
        /// What the main-thread step in flight is doing, in a few words ("the player's space of a box"): a stage made of
        /// several kinds of steps says it at the start of each, and a step over <see cref="StepBudgetSeconds"/> is named
        /// in the log with it, so the part to split is known from the report alone. A step that says several things is
        /// named with the one that took the longest, or as "before" the first when most of its time went by before it said
        /// anything. Nothing happens outside a job's main-thread step.
        /// </summary>
        internal static void Doing(string what) => At()?.Say(what, false);

        /// <summary>
        /// As <see cref="Doing"/>, said right before one call of Unity's that takes long and can be neither split nor moved
        /// to a worker (Lightmapping.Tetrahedralize over thousands of probes), with a Doing or the step's end right after
        /// it. The call's time is not ours to cut: it is taken out of the step's before the step is held against
        /// <see cref="StepBudgetSeconds"/>, and a step over the budget by such a call alone is named in the log as that
        /// (<see cref="CallsOverBudget"/>, with the step's time and the calls' share of it), not as a stage to split. What the step does besides the call is held against
        /// the budget as ever.
        /// </summary>
        internal static void UnityCall(string what) => At()?.Say(what, true);

        void Say(string what, bool call)
        {
            EndDoing();
            if (holdDoing == null) holdFirstDoing = what;
            holdDoing = what;
            holdDoingIsCall = call;
        }

        // The part of the step said last is over (another begins, or the step ends): kept when it is the longest so far.
        void EndDoing()
        {
            long now = Stopwatch.GetTimestamp();
            long answered = UiHoldMeter.AnsweringNow();
            long took = now - holdDoingFrom - (answered - holdDoingAnswered);
            if (holdDoingIsCall)
            {
                // A call of Unity's: its time is summed apart, and it is no part of ours to be named as the longest.
                holdCallTicks += took;
                if (took > holdLongestCallTicks)
                {
                    holdLongestCallTicks = took;
                    holdLongestCall = holdDoing;
                }
            }
            else if (took > holdLongestDoingTicks)
            {
                holdLongestDoingTicks = took;
                holdLongestDoing = holdDoing;
            }
            holdDoingFrom = now;
            holdDoingAnswered = answered;
        }

        // The job whose main-thread step is running on this thread, if any.
        static UiJob At()
        {
            var job = Current;
            if (job == null || Interlocked.Read(ref job.holdStarted) == 0 || Thread.CurrentThread.ManagedThreadId != job.mainThread) return null;
            return job;
        }

        void CheckHold(bool told, float progress, string detail)
        {
            if (stall != null) throw stall;
            // Cancel asked while the step holds the editor (Escape, UiEscapeStop) is seen here: the strip cannot be pressed.
            if (cancelHolds == 0 && (cancelRequested || UvProgress.CancelRequested)) throw new OperationCanceledException();
            long now = Stopwatch.GetTimestamp();
            // The step's first progress told is a move: none was told before it (NaN).
            bool moved = float.IsNaN(holdFraction) || Math.Abs(progress - holdFraction) > 1e-6f || detail != holdDetail;
            if (told && moved)
            {
                holdFraction = progress;
                holdDetail = detail;
                holdQuietFrom = now;
                holdQuietAnswered = UiHoldMeter.AnsweringNow();
                return;
            }
            double quiet = Ticks(now - holdQuietFrom - (UiHoldMeter.AnsweringNow() - holdQuietAnswered));
            if (quiet < MainStallLimit) return;
            stall = new UiJobStalledException(Title, holdPhase,
                "held the editor with no progress for " + Seconds(quiet) + " s (its limit is " + Seconds(MainStallLimit) + " s)");
            UvtLog.Warn("[" + Title + "] " + stall.Message);
            throw stall;
        }

        // A main-thread step begins: the watch thread may name it, Checkpoint may judge it.
        void Hold()
        {
            holdPhase = stages[index].phase;
            holdFraction = float.NaN;
            holdDetail = null;
            holdDoing = holdLongestDoing = holdFirstDoing = holdLongestCall = null;
            holdLongestDoingTicks = holdCallTicks = holdLongestCallTicks = 0;
            holdDoingIsCall = false;
            Volatile.Write(ref holdWarnings, 0);
            long now = Stopwatch.GetTimestamp();
            holdDoingFrom = now;
            holdQuietFrom = now;
            holdQuietAnswered = holdAnsweredFrom = holdDoingAnswered = UiHoldMeter.AnsweringNow();
            Interlocked.Exchange(ref holdStarted, now);
        }

        // The seconds the step begun at started has held the editor: its time without the user's in dialogs (any thread).
        double Held(long started)
            => Ticks(Stopwatch.GetTimestamp() - started - (UiHoldMeter.AnsweringNow() - Interlocked.Read(ref holdAnsweredFrom)));

        // The step is over. One the watch thread named is named once more, with its whole time.
        void Release()
        {
            long started = Interlocked.Exchange(ref holdStarted, 0);
            if (started == 0) return;
            double held = Held(started);
            if (held > StepBudgetSeconds)
            {
                EndDoing();
                holdDoingIsCall = false;
                // Without Unity's own calls (UnityCall) the step is ours: over the budget it is a step to split, and under
                // it the step is over only by a call nobody can split.
                if (held - Ticks(holdCallTicks) > StepBudgetSeconds)
                {
                    stepsOver++;
                    if (held > longestStep)
                    {
                        longestStep = held;
                        longestDoing = holdLongestDoing ?? (holdFirstDoing != null ? "before " + holdFirstDoing : null);
                    }
                }
                else
                {
                    callsOver++;
                    if (held > longestCallStep)
                    {
                        longestCallStep = held;
                        longestCallShare = Ticks(holdCallTicks);
                        longestCall = holdLongestCall;
                    }
                }
            }
            if (Volatile.Read(ref holdWarnings) == 0) return;
            UvtLog.Info("[" + Title + "] The step of \"" + holdPhase + "\" that held the editor ended after "
                + Seconds(held) + " s.");
        }

        // The watch thread: four times a second it looks at the main-thread step in flight, and names one that has held the
        // editor past HoldWarnAfter, then again at three, six, twelve times that and every twelve after. It only writes
        // to the log (Debug.Log may be called from any thread): it cannot stop the main thread.
        static void Watch(UiJob job)
        {
            Volatile.Write(ref watched, job);
            if (job == null)
            {
                watch?.Dispose();
                watch = null;
                return;
            }
            if (watch == null) watch = new Timer(_ => Look(), null, 250, 250);
        }

        static void Look()
        {
            var job = Volatile.Read(ref watched);
            if (job == null) return;
            long started = Interlocked.Read(ref job.holdStarted);
            if (started == 0) return;
            int named = Volatile.Read(ref job.holdWarnings);
            double held = job.Held(started);
            if (held < job.HoldWarnAfter * NamedAgainAfter(named)) return;
            if (Interlocked.CompareExchange(ref job.holdWarnings, named + 1, named) != named) return;
            // The step may have ended between the two reads: then nothing holds the editor.
            if (Interlocked.Read(ref job.holdStarted) != started) return;
            try
            {
                UvtLog.Warn("[" + job.Title + "] \"" + job.holdPhase + "\" has held the editor for " + Seconds(held)
                    + " s in one step on the main thread. The editor answers when the step ends; this names what holds it.");
            }
            catch (Exception)
            {
                // The log is shut (a domain going away): there is nobody left to tell.
            }
        }

        // 1, 3, 6, 12, then every 12 more: 10 s, 30 s, 1 min, 2 min, 4 min… with the default.
        static double NamedAgainAfter(int named)
        {
            switch (named)
            {
                case 0: return 1;
                case 1: return 3;
                case 2: return 6;
                default: return 12 * (named - 2);
            }
        }

        static double Ticks(long ticks) => ticks / (double)Stopwatch.Frequency;

        static string Seconds(double seconds) => seconds.ToString(seconds < 10 ? "0.#" : "0", System.Globalization.CultureInfo.InvariantCulture);

        // The worker did not stop in time: the job ends without it. The thread is not killed, it runs to its end with
        // its token cancelled; the token's source lives as long as it does, and so does the lock on script reloads.
        void LeaveBehind()
        {
            var left = new LateWorker { title = Title, phase = stages[index].phase, task = task, cancellation = cancellation };
            task = null;
            worker = null;
            cancellation = null;
            UvtLog.Warn("[" + Title + "] \"" + left.phase + "\" did not stop within " + CancelWait.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)
                + " s of " + (stall != null ? "the watchdog's stop" : "Cancel")
                + ". The job is over; the stage ends on its own, nothing of it is used, and scripts reload once it has ended.");
            Keep(left);
            if (stall != null) Finish(UiJobOutcome.Failed, stall);
            else Finish(UiJobOutcome.Cancelled, null);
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

        // A stage is over: one whose main-thread steps went over the budget is named, so what holds the editor is found
        // and fixed before anybody feels it.
        void ReportOverBudget()
        {
            if (index < 0 || index >= stages.Count) return;
            string phase = stages[index].phase;
            if (callsOver > 0)
            {
                callsOverBudget.Add(new KeyValuePair<string, double>(Title + " / " + phase + " (" + longestCall + ")", longestCallStep));
                UvtLog.Info("[" + Title + "] \"" + phase + "\" held the editor " + Millis(longestCallStep) + " ms in one main-thread step, "
                    + Millis(longestCallShare) + " ms of it in Unity's own calls that cannot be split (" + longestCall + ")"
                    + (callsOver > 1 ? " (" + callsOver + " such steps)" : "") + ". The rest of the step is within the budget.");
                callsOver = 0;
                longestCallStep = longestCallShare = 0;
                longestCall = null;
            }
            if (stepsOver == 0) return;
            overBudget.Add(new KeyValuePair<string, double>(Title + " / " + phase, longestStep));
            UvtLog.Warn("[" + Title + "] \"" + phase + "\" held the editor " + Millis(longestStep) + " ms in one main-thread step"
                + (longestDoing != null ? " (" + longestDoing + ")" : "")
                + (stepsOver > 1 ? " (" + stepsOver + " steps over " + Millis(StepBudgetSeconds) + " ms)" : "")
                + ". A step must stay under " + Millis(StepBudgetSeconds) + " ms: this stage is to be split into slices or moved to a worker.");
            stepsOver = 0;
            longestStep = 0;
            longestDoing = null;
        }

        static string Millis(double seconds) => Math.Round(seconds * 1000).ToString(System.Globalization.CultureInfo.InvariantCulture);

        // The stage in flight is over: the next one begins, or the job ends. An AtOnce
        // stage has nothing to wait for, so it runs here, in the frame after its phase
        // was shown.
        void NextStage()
        {
            var current = stages[index];
            if (current.once != null)
            {
                Hold();
                try { current.once(); }
                finally { Release(); }
            }
            // The call may cancel its own job: the stages after it do not run, and the job does not end as Done. One
            // that caught the watchdog's stop and went on is stopped all the same.
            if (stall != null)
            {
                Finish(UiJobOutcome.Failed, stall);
                return;
            }
            if (cancelRequested)
            {
                Finish(UiJobOutcome.Cancelled, null);
                return;
            }
            ReportOverBudget();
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
            try { ReportOverBudget(); }
            catch (Exception) { /* the log is shut: nothing to tell it */ }
            if (pumping) Unsubscribe(Advance);
            pumping = false;
            Interlocked.Exchange(ref holdStarted, 0);
            Occupy(null);
            Watch(null);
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
