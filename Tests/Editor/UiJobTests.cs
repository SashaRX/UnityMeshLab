using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using NUnit.Framework;
using UnityEditor;
using UnityEngine.TestTools;

namespace SashaRX.UnityMeshLab.Tests
{
    /// <summary>
    /// A tab's long operation as UiJob runs it: sliced on the main thread, on a worker,
    /// cancelled, failed. The tests advance the job themselves, a frame per call.
    /// </summary>
    public class UiJobTests
    {
        const int TimeoutMs = 10000;

        UiJob job;

        [SetUp]
        public void SetUp()
        {
            Assume.That(UiJob.BusyReason, Is.Null, "No other operation holds the progress strip");
            job = null;
            // Workers an earlier test left behind are counted until the editor's update looks at them again,
            // which no update does inside a run of tests: look now, so a count here is this test's own.
            DrainLeftBehind();
        }

        static void DrainLeftBehind() => Assert.IsTrue(SpinWait.SpinUntil(() =>
        {
            UiJob.WatchLeftBehind();
            return UiJob.LeftBehind == 0;
        }, TimeoutMs), $"{UiJob.LeftBehind} worker(s) left behind by an earlier test had not ended");

        [TearDown]
        public void TearDown()
        {
            LogAssert.ignoreFailingMessages = false;
            if (job != null && job.IsRunning)
            {
                job.Cancel();
                Pump(job);
            }
            DrainLeftBehind();
        }

        // Editor frames until the job is over; the number of frames it took.
        static int Pump(UiJob running)
        {
            var clock = Stopwatch.StartNew();
            int frames = 0;
            while (running.IsRunning && clock.ElapsedMilliseconds < TimeoutMs)
            {
                running.Advance();
                frames++;
                if (running.IsRunning) Thread.Sleep(1);
            }
            Assert.IsFalse(running.IsRunning, "The job ended");
            return frames;
        }

        static void PumpUntil(UiJob running, Func<bool> reached, string what)
        {
            var clock = Stopwatch.StartNew();
            while (!reached() && running.IsRunning && clock.ElapsedMilliseconds < TimeoutMs)
            {
                running.Advance();
                Thread.Sleep(1);
            }
            Assert.IsTrue(reached(), what);
        }

        // A step's cost: the main thread kept for that long, as a real step keeps it.
        static void Work(int milliseconds)
        {
            var clock = Stopwatch.StartNew();
            SpinWait.SpinUntil(() => clock.ElapsedMilliseconds >= milliseconds);
        }

        static IEnumerator<float> Steps(int count, Action<int> step)
        {
            for (int i = 0; i < count; i++)
            {
                step(i);
                yield return (i + 1f) / count;
            }
        }

        [Test]
        public void StagesRunInOrderEachOnItsThread()
        {
            int main = Thread.CurrentThread.ManagedThreadId;
            var order = new List<string>();
            int readThread = 0, workThread = 0, writeThread = 0, thenThread = 0;
            UiJobOutcome? outcome = null;
            Exception failure = null;

            job = new UiJob("Stages in order")
                .InSlices("Read", () => Steps(3, i => { order.Add("read" + i); readThread = Thread.CurrentThread.ManagedThreadId; }))
                .OnWorker("Work", worker => { lock (order) order.Add("work"); workThread = Thread.CurrentThread.ManagedThreadId; })
                .AtOnce("Write", () => { order.Add("write"); writeThread = Thread.CurrentThread.ManagedThreadId; })
                .Then((result, error) => { outcome = result; failure = error; thenThread = Thread.CurrentThread.ManagedThreadId; order.Add("then"); });

            Assert.IsTrue(job.Start(pump: false));
            Assert.IsTrue(job.IsRunning);
            Assert.AreSame(job, UiJob.Current);
            Assert.IsTrue(UvProgress.IsActive, "The strip shows the job");
            Assert.AreEqual("Stages in order", UvProgress.Current.title);
            Assert.IsTrue(UvProgress.Current.cancelable);
            CollectionAssert.IsEmpty(order, "Starting runs nothing: the first frame does");

            Pump(job);

            CollectionAssert.AreEqual(new[] { "read0", "read1", "read2", "work", "write", "then" }, order);
            Assert.AreEqual(main, readThread);
            Assert.AreNotEqual(main, workThread, "The calculation is off the main thread");
            Assert.AreEqual(main, writeThread);
            Assert.AreEqual(main, thenThread);
            Assert.AreEqual(UiJobOutcome.Done, outcome);
            Assert.IsNull(failure);
            Assert.IsNull(UiJob.Current);
            Assert.IsNull(UiJob.BusyReason);
            Assert.IsFalse(UvProgress.IsActive);
            Assert.AreEqual(Progress.Status.Succeeded, UvProgress.Last.status);
        }

        [Test]
        public void WorkThatEndsWithoutItsResultIsCounted()
        {
            int before = UvProgress.CutShort;
            UvProgress.Begin("Whole");
            UvProgress.Begin("A part of it");
            UvProgress.Cancel();
            UvProgress.End();
            Assert.AreEqual(before, UvProgress.CutShort, "Only the whole operation counts, and it has its result");

            UvProgress.Begin("Cancelled", cancelable: true);
            UvProgress.Cancel();
            Assert.AreEqual(before + 1, UvProgress.CutShort);
            UvProgress.Begin("Failed");
            UvProgress.Fail("no faces left");
            Assert.AreEqual(before + 2, UvProgress.CutShort);
        }

        [Test]
        public void ASlicedStageGivesTheFrameBack()
        {
            // 20 steps of 5 ms: 100 ms of main-thread work must not run in one frame. Counted in steps, not on a clock: a
            // step takes at least its 5 ms however busy the machine is, so a frame's slice never holds more than these.
            const int stepMs = 5;
            int stepsASliceHolds = (int)Math.Ceiling(UiJob.SliceSeconds * 1000 / stepMs);
            int done = 0;
            int mostInAFrame = 0;
            job = new UiJob("Slices").InSlices("Read", () => Steps(20, i => { Work(stepMs); done++; }));
            Assert.IsTrue(job.Start(pump: false));

            int frames = 0;
            var total = Stopwatch.StartNew();
            while (job.IsRunning && total.ElapsedMilliseconds < TimeoutMs)
            {
                int before = done;
                job.Advance();
                mostInAFrame = Math.Max(mostInAFrame, done - before);
                frames++;
                if (job.IsRunning)
                {
                    Assert.That(done, Is.GreaterThan(0), "Every frame makes progress");
                    Assert.That(UvProgress.Current.fraction, Is.EqualTo(done / 20f).Within(1e-4f), "The strip follows the steps");
                }
            }

            Assert.AreEqual(20, done);
            Assert.That(frames, Is.GreaterThanOrEqualTo(3), "The work was spread over frames");
            Assert.That(mostInAFrame, Is.LessThanOrEqualTo(stepsASliceHolds), "No frame ran more steps than its slice holds");
        }

        [Test]
        public void ManyCheapStepsShareOneFrame()
        {
            int done = 0;
            job = new UiJob("Cheap steps").InSlices("Read", () => Steps(200, i => done++));
            Assert.IsTrue(job.Start(pump: false));
            job.Advance();
            Assert.AreEqual(200, done, "Steps far shorter than a slice do not wait a frame each");
            Assert.IsFalse(job.IsRunning);
        }

        [Test]
        public void CancelStopsTheWorkerAndTheStagesAfterIt()
        {
            bool wrote = false, sawCancel = false;
            UiJobOutcome? outcome = null;
            using (var started = new ManualResetEventSlim())
            {
                job = new UiJob("Cancelled work")
                    .OnWorker("Work", worker =>
                    {
                        started.Set();
                        sawCancel = worker.Token.WaitHandle.WaitOne(TimeoutMs);
                        worker.ThrowIfCancelled();
                    })
                    .AtOnce("Write", () => wrote = true)
                    .Then((result, error) => outcome = result);
                Assert.IsTrue(job.Start(pump: false));
                Assert.IsTrue(started.Wait(TimeoutMs), "The worker started");

                job.Advance();
                Assert.IsTrue(job.IsRunning);
                job.Cancel();
                Assert.IsTrue(UvProgress.Current.cancelRequested, "The strip says the cancel was taken");
                Pump(job);
            }

            Assert.IsTrue(sawCancel, "The worker saw the cancel token");
            Assert.IsFalse(wrote, "Nothing is written after a cancel");
            Assert.AreEqual(UiJobOutcome.Cancelled, outcome);
            Assert.AreEqual(Progress.Status.Canceled, UvProgress.Last.status);
            Assert.IsNull(UiJob.BusyReason);
        }

        [Test]
        public void AWorkerOfATabsOwnRunIsLeftBehindAsAJobsIs()
        {
            using (var release = new ManualResetEventSlim())
            {
                var cancellation = new CancellationTokenSource();
                try
                {
                    var work = System.Threading.Tasks.Task.Run(() => release.Wait(TimeoutMs));
                    cancellation.Cancel();
                    UiJob.LeaveBehind("Own run", "Work", work, cancellation);

                    Assert.AreEqual(1, UiJob.LeftBehind, "The worker is left to end on its own");
                    Assert.IsNull(UiJob.BusyReason, "It blocks no job");
                    UiJob.WatchLeftBehind();
                    Assert.AreEqual(1, UiJob.LeftBehind, "It is kept while it runs");
                }
                finally
                {
                    release.Set();
                    SpinWait.SpinUntil(() =>
                    {
                        UiJob.WatchLeftBehind();
                        return UiJob.LeftBehind == 0;
                    }, TimeoutMs);
                }
                Assert.AreEqual(0, UiJob.LeftBehind, "Once it has ended nothing waits for it");
                Assert.Throws<ObjectDisposedException>(() => cancellation.Token.ToString(), "The source of its token is disposed with it");
            }
        }

        [Test]
        public void AWorkerThatDoesNotStopIsLeftBehindAfterTheWait()
        {
            bool wrote = false;
            int ended = 0;
            UiJobOutcome? outcome = null;
            using (var started = new ManualResetEventSlim())
            using (var release = new ManualResetEventSlim())
            {
                try
                {
                    job = new UiJob("Deaf work") { CancelWait = 0.05 }
                        // A stage that never looks at its token: a native call with no way to stop it.
                        .OnWorker("Work", worker =>
                        {
                            started.Set();
                            release.Wait(TimeoutMs);
                        })
                        .AtOnce("Write", () => wrote = true)
                        .Then((result, error) =>
                        {
                            outcome = result;
                            ended++;
                        });
                    Assert.IsTrue(job.Start(pump: false));
                    Assert.IsTrue(started.Wait(TimeoutMs), "The worker started");

                    job.Advance();
                    Assert.IsTrue(job.IsRunning, "A worker at work holds its job while nobody cancels");
                    job.Cancel();
                    Pump(job);

                    Assert.AreEqual(UiJobOutcome.Cancelled, outcome);
                    Assert.AreEqual(1, ended);
                    Assert.IsFalse(wrote, "Nothing is written after a cancel");
                    Assert.AreEqual(Progress.Status.Canceled, UvProgress.Last.status);
                    Assert.IsNull(UiJob.BusyReason, "The window is free for another job");
                    Assert.AreEqual(1, UiJob.LeftBehind, "The stage is left to end on its own");
                }
                finally
                {
                    release.Set();
                    SpinWait.SpinUntil(() =>
                    {
                        UiJob.WatchLeftBehind();
                        return UiJob.LeftBehind == 0;
                    }, TimeoutMs);
                }
            }

            Assert.AreEqual(0, UiJob.LeftBehind, "Once it has ended nothing waits for it");
            Assert.AreEqual(1, ended, "Its late end tells the job's callbacks nothing more");
            Assert.IsFalse(wrote);
        }

        [Test]
        public void AWorkerThatStopsWithinTheWaitIsWaitedFor()
        {
            UiJobOutcome? outcome = null;
            using (var started = new ManualResetEventSlim())
            using (var stopping = new ManualResetEventSlim())
            using (var finish = new ManualResetEventSlim())
            {
                job = new UiJob("Slow to stop") { CancelWait = TimeoutMs / 1000.0 }
                    .OnWorker("Work", worker =>
                    {
                        started.Set();
                        worker.Token.WaitHandle.WaitOne(TimeoutMs);
                        // Its clean-up after the cancel takes longer than a frame.
                        stopping.Set();
                        finish.Wait(TimeoutMs);
                        worker.ThrowIfCancelled();
                    })
                    .Then((result, error) => outcome = result);
                Assert.IsTrue(job.Start(pump: false));
                Assert.IsTrue(started.Wait(TimeoutMs), "The worker started");

                job.Cancel();
                Assert.IsTrue(stopping.Wait(TimeoutMs), "The worker saw the cancel");
                job.Advance();
                Assert.IsTrue(job.IsRunning, "The job waits for a worker that is stopping");
                finish.Set();
                Pump(job);
            }

            Assert.AreEqual(UiJobOutcome.Cancelled, outcome);
            Assert.AreEqual(0, UiJob.LeftBehind);
        }

        [Test]
        public void AStepThatCancelsItsJobEndsItAsCancelled()
        {
            int done = 0;
            bool next = false;
            UiJobOutcome? outcome = null;
            job = new UiJob("Cancelled by a step")
                .InSlices("Read", () => Steps(3, i => { done++; if (i == 1) job.Cancel(); }))
                .InSlices("Write", () => { next = true; return Steps(1, i => { }); })
                .Then((result, error) => outcome = result);
            Assert.IsTrue(job.Start(pump: false));
            Pump(job);

            Assert.AreEqual(2, done, "No step ran after the one that cancelled");
            Assert.IsFalse(next, "The next stage did not begin");
            Assert.AreEqual(UiJobOutcome.Cancelled, outcome);
        }

        // Past a point of no return (a file written), a Cancel waits until the hold ends, then stops the job.
        [Test]
        public void ACancelWaitsWhileItIsHeld()
        {
            var done = new List<int>();
            UiJobOutcome? outcome = null;
            IEnumerator<float> Held()
            {
                done.Add(0);
                using (UiJob.HoldCancel())
                {
                    job.Cancel();
                    yield return 0.3f;
                    done.Add(1);
                    yield return 0.6f;
                    done.Add(2);
                }
                yield return 0.9f;
                done.Add(3);
            }
            job = new UiJob("Cancel held")
                .InSlices("Write", Held)
                .Then((result, error) => outcome = result);
            Assert.IsTrue(job.Start(pump: false));
            Pump(job);

            CollectionAssert.AreEqual(new[] { 0, 1, 2 }, done, "The held steps ran; none after the hold ended");
            Assert.AreEqual(UiJobOutcome.Cancelled, outcome);
        }

        [Test]
        public void ACancelInTheLastStepOrCallIsNotDone()
        {
            UiJobOutcome? outcome = null;
            job = new UiJob("Cancelled in its last step")
                .InSlices("Read", () => Steps(2, i => { if (i == 1) job.Cancel(); }))
                .Then((result, error) => outcome = result);
            Assert.IsTrue(job.Start(pump: false));
            Pump(job);
            Assert.AreEqual(UiJobOutcome.Cancelled, outcome, "The last step of the last stage cancelled");

            bool wrote = false;
            outcome = null;
            job = new UiJob("Cancelled in a call")
                .AtOnce("Check", () => job.Cancel())
                .AtOnce("Write", () => wrote = true)
                .Then((result, error) => outcome = result);
            Assert.IsTrue(job.Start(pump: false));
            Pump(job);
            Assert.IsFalse(wrote, "Nothing is written after a call that cancelled");
            Assert.AreEqual(UiJobOutcome.Cancelled, outcome);

            outcome = null;
            job = new UiJob("Cancelled in its only call")
                .AtOnce("Check", () => job.Cancel())
                .Then((result, error) => outcome = result);
            Assert.IsTrue(job.Start(pump: false));
            Pump(job);
            Assert.AreEqual(UiJobOutcome.Cancelled, outcome);
            Assert.IsNull(UiJob.BusyReason);
        }

        [Test]
        public void CancelInTheStripReachesTheJob()
        {
            int done = 0;
            UiJobOutcome? outcome = null;
            job = new UiJob("Cancelled from the strip")
                .InSlices("Read", () => Steps(1000, i => { Work(2); done++; }))
                .Then((result, error) => outcome = result);
            Assert.IsTrue(job.Start(pump: false));
            job.Advance();
            int before = done;

            UvProgress.RequestCancel();
            Pump(job);

            Assert.AreEqual(UiJobOutcome.Cancelled, outcome);
            Assert.AreEqual(before, done, "No step ran after the cancel");
        }

        [Test]
        public void AWorkerThatThrowsFailsTheJob()
        {
            LogAssert.ignoreFailingMessages = true;
            bool wrote = false;
            UiJobOutcome? outcome = null;
            Exception failure = null;
            job = new UiJob("Failing work")
                .OnWorker("Work", worker => throw new InvalidOperationException("no faces left"))
                .AtOnce("Write", () => wrote = true)
                .Then((result, error) => { outcome = result; failure = error; });
            Assert.IsTrue(job.Start(pump: false));
            Pump(job);

            Assert.AreEqual(UiJobOutcome.Failed, outcome);
            Assert.IsInstanceOf<InvalidOperationException>(failure, "The worker's own exception, unwrapped");
            Assert.AreEqual("no faces left", failure.Message);
            Assert.IsFalse(wrote);
            Assert.AreEqual(Progress.Status.Failed, UvProgress.Last.status);
            Assert.IsNull(UiJob.BusyReason, "A failed job frees the strip");
        }

        [Test]
        public void AMainThreadStageThatThrowsFailsTheJob()
        {
            LogAssert.ignoreFailingMessages = true;
            var outcomes = new List<UiJobOutcome>();
            job = new UiJob("Failing read")
                .InSlices("Read", () => Steps(5, i => { if (i == 2) throw new InvalidOperationException("mesh is not readable"); }))
                .Then((result, error) => outcomes.Add(result));
            Assert.IsTrue(job.Start(pump: false));
            Pump(job);
            CollectionAssert.AreEqual(new[] { UiJobOutcome.Failed }, outcomes);

            // A stage that cannot even begin: Start reports the job as started and failed.
            job = new UiJob("Failing start")
                .InSlices("Read", () => throw new InvalidOperationException("nothing selected"))
                .Then((result, error) => outcomes.Add(result));
            Assert.IsTrue(job.Start(pump: false));
            Assert.IsFalse(job.IsRunning);
            CollectionAssert.AreEqual(new[] { UiJobOutcome.Failed, UiJobOutcome.Failed }, outcomes);
            Assert.IsNull(UiJob.BusyReason);

            job = new UiJob("Failing write")
                .AtOnce("Write", () => throw new InvalidOperationException("file is read-only"))
                .Then((result, error) => outcomes.Add(result));
            Assert.IsTrue(job.Start(pump: false));
            Pump(job);
            Assert.AreEqual(3, outcomes.Count);
            Assert.AreEqual(UiJobOutcome.Failed, outcomes[2]);
        }

        // An iterator a stage can hand over whose clean-up fails, as a `finally` in an iterator method can.
        sealed class BrokenSteps : IEnumerator<float>
        {
            readonly bool failInStep;
            int step;

            public BrokenSteps(bool failInStep) { this.failInStep = failInStep; }
            public float Current => 0.5f;
            object System.Collections.IEnumerator.Current => Current;

            public bool MoveNext()
            {
                if (failInStep) throw new InvalidOperationException("mesh is gone");
                step++;
                return step < 2;
            }

            public void Reset() => step = 0;
            public void Dispose() => throw new InvalidOperationException("clean-up failed");
        }

        [TestCase(true)]
        [TestCase(false)]
        public void AStageWhoseCleanUpThrowsStillFreesTheEditor(bool failInStep)
        {
            LogAssert.ignoreFailingMessages = true;
            UiJobOutcome? outcome = null;
            bool wrote = false;
            job = new UiJob("Broken clean-up")
                .InSlices("Read", () => new BrokenSteps(failInStep))
                .AtOnce("Write", () => wrote = true)
                .Then((result, error) => outcome = result);
            Assert.IsTrue(job.Start(pump: false));
            Pump(job);

            Assert.AreEqual(UiJobOutcome.Failed, outcome);
            Assert.IsFalse(wrote);
            Assert.IsNull(UiJob.Current);
            Assert.IsNull(UiJob.BusyReason, "The strip is free");
            Assert.IsFalse(UvProgress.IsActive);

            var next = new UiJob("After it").AtOnce("Write", () => wrote = true);
            Assert.IsTrue(next.Start(pump: false), "The next job can start");
            Pump(next);
            Assert.IsTrue(wrote);
        }

        [Test]
        public void OneJobAtATime()
        {
            using (var release = new ManualResetEventSlim())
            {
                job = new UiJob("First").OnWorker("Work", worker => release.Wait(worker.Token));
                var second = new UiJob("Second").AtOnce("Write", () => { });
                Assert.IsTrue(job.Start(pump: false));

                StringAssert.Contains("First", UiJob.BusyReason, "A blocked button names what it waits for");
                Assert.IsFalse(second.Start(pump: false));
                Assert.IsFalse(second.IsRunning);
                Assert.AreSame(job, UiJob.Current);

                release.Set();
                Pump(job);
                Assert.IsNull(UiJob.BusyReason);
                Assert.IsTrue(second.Start(pump: false));
                Pump(second);
            }
            Assert.IsFalse(job.Start(pump: false), "A job runs once");
            Assert.IsFalse(new UiJob("Empty").Start(pump: false), "A job without stages does not start");
        }

        [Test]
        public void AnOlderOperationOnTheStripBlocksAJob()
        {
            UvProgress.Begin("Older operation");
            try
            {
                StringAssert.Contains("Older operation", UiJob.BusyReason);
                job = new UiJob("Blocked").AtOnce("Write", () => { });
                Assert.IsFalse(job.Start(pump: false));
            }
            finally { UvProgress.End(); }
            Assert.IsNull(UiJob.BusyReason);
        }

        [Test]
        public void AWorkersProgressReachesTheStrip()
        {
            using (var reported = new ManualResetEventSlim())
            using (var release = new ManualResetEventSlim())
            {
                job = new UiJob("Reported work").OnWorker("Simplifying", worker =>
                {
                    worker.Report(0.5f, "LOD 2 of 4");
                    reported.Set();
                    release.Wait(worker.Token);
                });
                Assert.IsTrue(job.Start(pump: false));
                Assert.AreEqual("Simplifying", UvProgress.Current.phase);
                Assert.That(UvProgress.Current.fraction, Is.LessThan(0f), "Unknown until the worker reports");
                Assert.IsTrue(reported.Wait(TimeoutMs));

                PumpUntil(job, () => UvProgress.Current.fraction >= 0.5f, "The worker's progress is shown from the next frame");
                Assert.AreEqual("LOD 2 of 4", UvProgress.Current.detail);
                Assert.IsTrue(job.IsRunning);

                release.Set();
                Pump(job);
            }
        }

        [Test]
        public void AThenThatThrowsDoesNotStopTheOthers()
        {
            LogAssert.ignoreFailingMessages = true;
            bool second = false;
            job = new UiJob("Callbacks")
                .AtOnce("Write", () => { })
                .Then((result, error) => throw new InvalidOperationException("the window is closed"))
                .Then((result, error) => second = true);
            Assert.IsTrue(job.Start(pump: false));
            Pump(job);
            Assert.IsTrue(second);
            Assert.IsNull(UiJob.BusyReason);
        }

        [Test]
        public void AJobCanStartFromThen()
        {
            UiJob next = null;
            bool nextRan = false;
            job = new UiJob("First")
                .AtOnce("Write", () => { })
                .Then((result, error) =>
                {
                    next = new UiJob("Next").AtOnce("Write", () => nextRan = true);
                    Assert.IsTrue(next.Start(pump: false), "The strip is free by the time Then runs");
                });
            Assert.IsTrue(job.Start(pump: false));
            Pump(job);
            Assert.IsNotNull(next);
            Pump(next);
            Assert.IsTrue(nextRan);
        }

        [Test]
        public void AMainThreadStepOverTheBudgetIsNamedWhenItsStageEnds()
        {
            UiJob.ClearOverBudget();
            double held = UiJob.StepBudgetSeconds + 0.03;
            // In the order the stages end: Unity matches expected logs in the order they are registered.
            LogAssert.Expect(UnityEngine.LogType.Warning, new System.Text.RegularExpressions.Regex("\"Slow slice\" held the editor \\d+ ms in one main-thread step \\(2 steps over"));
            LogAssert.Expect(UnityEngine.LogType.Warning, new System.Text.RegularExpressions.Regex("\"Slow write\" held the editor \\d+ ms in one main-thread step"));

            job = new UiJob("Budget")
                .InSlices("Quick slice", () => Steps(3, _ => { }))
                .InSlices("Slow slice", () => Steps(2, _ => Busy(held)))
                .AtOnce("Slow write", () => Busy(held))
                .AtOnce("Quick write", () => { });
            Assert.IsTrue(job.Start(pump: false));
            Pump(job);

            var named = new List<string>();
            foreach (var pair in UiJob.OverBudget)
            {
                named.Add(pair.Key);
                Assert.GreaterOrEqual(pair.Value, UiJob.StepBudgetSeconds, pair.Key);
            }
            CollectionAssert.AreEqual(new[] { "Budget / Slow slice", "Budget / Slow write" }, named, "Only the stages that held the editor too long");
        }

        // A stage of several kinds of steps: the one over the budget is named with what it said it was doing, so the part to
        // split is known from the log alone; a step that said nothing is named as before.
        [Test]
        public void AStepOverTheBudgetIsNamedWithWhatItSaidItWasDoing()
        {
            UiJob.ClearOverBudget();
            double held = UiJob.StepBudgetSeconds + 0.03;
            LogAssert.Expect(UnityEngine.LogType.Warning, new System.Text.RegularExpressions.Regex(
                "\"Mixed\" held the editor \\d+ ms in one main-thread step \\(the slow part\\)\\. A step must stay"));
            LogAssert.Expect(UnityEngine.LogType.Warning, new System.Text.RegularExpressions.Regex(
                "\"Silent\" held the editor \\d+ ms in one main-thread step\\. A step must stay"));
            LogAssert.Expect(UnityEngine.LogType.Warning, new System.Text.RegularExpressions.Regex(
                "\"Late\" held the editor \\d+ ms in one main-thread step \\(before a quick end\\)\\. A step must stay"));
            IEnumerator<float> Mixed()
            {
                UiJob.Doing("a quick part");
                yield return 0f;
                // A step that says several things is named with the one most of its time went into.
                UiJob.Doing("a quick start");
                UiJob.Doing("the slow part");
                Busy(held);
                UiJob.Doing("a quick end");
                yield return .5f;
                // What a step said does not outlive it: this one says nothing and is quick.
                yield return 1f;
            }

            // Most of a step's time before it said anything: no part of it is named, the step is "before" the first.
            IEnumerator<float> Late()
            {
                Busy(held);
                UiJob.Doing("a quick end");
                UiJob.Doing("a quicker one");
                yield return 1f;
            }

            job = new UiJob("Parts")
                .InSlices("Mixed", Mixed)
                .InSlices("Silent", () => Steps(1, _ => Busy(held)))
                .InSlices("Late", Late);
            Assert.IsTrue(job.Start(pump: false));
            Pump(job);
            // Outside a job's main-thread step it says nothing to nobody.
            UiJob.Doing("nothing in flight");
            Assert.AreEqual(3, UiJob.OverBudget.Count);
        }

        [Test]
        public void AStepOverTheBudgetByACallOfUnitysAloneIsNoStageToSplit()
        {
            UiJob.ClearOverBudget();
            double held = UiJob.StepBudgetSeconds + 0.03;
            LogAssert.Expect(UnityEngine.LogType.Warning, new System.Text.RegularExpressions.Regex(
                "\"Ours too\" held the editor \\d+ ms in one main-thread step \\(our slow part\\)\\. A step must stay"));
            // The call alone is over the budget: the step is no step to split.
            IEnumerator<float> Call()
            {
                UiJob.Doing("a quick start");
                UiJob.UnityCall("Unity.TheCall");
                Busy(held);
                UiJob.Doing("a quick end");
                yield return 1f;
            }
            // What the step does besides the call is over the budget too: named as ever, by our part.
            IEnumerator<float> OursToo()
            {
                UiJob.UnityCall("Unity.TheCall");
                Busy(held + 0.03);
                UiJob.Doing("our slow part");
                Busy(held);
                yield return 1f;
            }

            job = new UiJob("Calls")
                .InSlices("Call", Call)
                .InSlices("Ours too", OursToo);
            Assert.IsTrue(job.Start(pump: false));
            Pump(job);
            // Outside a job's main-thread step it says nothing to nobody.
            UiJob.UnityCall("nothing in flight");

            Assert.AreEqual(1, UiJob.OverBudget.Count);
            StringAssert.StartsWith("Calls / Ours too", UiJob.OverBudget[0].Key);
            Assert.AreEqual(1, UiJob.CallsOverBudget.Count);
            Assert.AreEqual("Calls / Call (Unity.TheCall)", UiJob.CallsOverBudget[0].Key);
            Assert.Greater(UiJob.CallsOverBudget[0].Value, UiJob.StepBudgetSeconds);
        }

        // The main thread kept busy for the given time, as a slow step keeps it.
        static void Busy(double seconds)
        {
            var clock = Stopwatch.StartNew();
            while (clock.Elapsed.TotalSeconds < seconds) Thread.SpinWait(1000);
        }

        [Test]
        public void WaitRunsAPieceOfASlicedStageOnAWorkerAndTakesItsResultOnTheMainThread()
        {
            int main = Thread.CurrentThread.ManagedThreadId;
            int workThread = 0, takeThread = 0, result = 0;
            IEnumerator<float> Steps()
            {
                using (var wait = UiJob.Wait("Adding", token => { workThread = Thread.CurrentThread.ManagedThreadId; Busy(0.03); return 42; },
                    r => { result = r; takeThread = Thread.CurrentThread.ManagedThreadId; }, 0.5f))
                    while (wait.MoveNext()) yield return wait.Current;
                yield return 1f;
            }
            job = new UiJob("Wait").InSlices("Sliced", Steps);
            Assert.IsTrue(job.Start(pump: false));
            Pump(job);
            Assert.AreEqual(42, result);
            Assert.AreNotEqual(main, workThread, "The piece ran on a worker");
            Assert.AreEqual(main, takeThread, "Its result is taken on the main thread");
        }

        [Test]
        public void StepsRunToTheirEndInOneCallAreDisposedAlsoWhenOneThrows()
        {
            int steps = 0, ended = 0;
            IEnumerator<float> Run(bool throws)
            {
                try
                {
                    for (int i = 0; i < 3; i++)
                    {
                        steps++;
                        if (throws && i == 1) throw new InvalidOperationException("stopped");
                        yield return i / 3f;
                    }
                }
                finally { ended++; }
            }
            UiJob.RunToEnd(Run(false));
            Assert.AreEqual((3, 1), (steps, ended));
            Assert.Throws<InvalidOperationException>(() => UiJob.RunToEnd(Run(true)));
            Assert.AreEqual((5, 2), (steps, ended));
        }

        [Test]
        public void ACancelledWaitCancelsItsWorkersToken()
        {
            var started = new ManualResetEventSlim();
            bool sawCancel = false;
            IEnumerator<float> Steps()
            {
                // Forwarded inside a using: the job disposes its stage, the stage disposes the wait.
                using (var wait = UiJob.Wait("Waiting", token =>
                {
                    started.Set();
                    var clock = Stopwatch.StartNew();
                    while (!token.IsCancellationRequested && clock.ElapsedMilliseconds < TimeoutMs) Thread.SpinWait(1000);
                    sawCancel = token.IsCancellationRequested;
                    return 0;
                }, _ => { }, 0.5f))
                    while (wait.MoveNext()) yield return wait.Current;
            }
            job = new UiJob("Wait cancelled").InSlices("Sliced", Steps);
            Assert.IsTrue(job.Start(pump: false));
            PumpUntil(job, () => started.IsSet, "The worker started");
            job.Cancel();
            Pump(job);
            var clock2 = Stopwatch.StartNew();
            while (!sawCancel && clock2.ElapsedMilliseconds < TimeoutMs) Thread.SpinWait(1000);
            Assert.IsTrue(sawCancel, "The worker was told to stop");
        }

        [Test]
        public void AResultNeverTakenIsHandedToAbandon()
        {
            var release = new ManualResetEventSlim();
            var started = new ManualResetEventSlim();
            int abandoned = 0, taken = 0;
            IEnumerator<float> Steps()
            {
                using (var wait = UiJob.Wait("Waiting", token =>
                {
                    started.Set();
                    // Ends with a result whatever the cancel: like an edit that finished just after its last look.
                    release.Wait(TimeoutMs);
                    return 7;
                }, _ => taken++, 0.5f, abandon: result => Interlocked.Add(ref abandoned, result)))
                    while (wait.MoveNext()) yield return wait.Current;
            }
            job = new UiJob("Wait abandoned").InSlices("Sliced", Steps);
            Assert.IsTrue(job.Start(pump: false));
            // The worker running before the cancel: a task cancelled before it starts gives no result to abandon.
            PumpUntil(job, () => started.IsSet, "The worker started");
            job.Cancel();
            Pump(job);
            release.Set();
            var clock = Stopwatch.StartNew();
            while (Volatile.Read(ref abandoned) == 0 && clock.ElapsedMilliseconds < TimeoutMs) Thread.SpinWait(1000);
            Assert.AreEqual(7, Volatile.Read(ref abandoned), "The result went to abandon");
            Assert.AreEqual(0, taken, "Nothing was taken");
        }

        [Test]
        public void TheSliceBudgetLeavesTheEditorMostOfAFrame()
        {
            Assert.LessOrEqual(UiJob.SliceSeconds, 0.008, "A frame's slices hold the editor at most 8 ms");
            Assert.LessOrEqual(UiJob.StepBudgetSeconds, 0.05);
        }

        [Test]
        public void AnAdaptiveSliceGrowsWithTheEditorsFramesUpToItsLimit()
        {
            Assert.AreEqual(0.006, UiJob.AdaptiveSlice(0.006, -1), 1e-9, "no frame seen yet: its own slice");
            Assert.AreEqual(0.006, UiJob.AdaptiveSlice(0.006, 0.004), 1e-9, "a light editor: its own slice");
            Assert.AreEqual(0.02, UiJob.AdaptiveSlice(0.006, 0.04), 1e-9, "half of a 40 ms frame");
            Assert.AreEqual(UiJob.AdaptiveMaxSeconds, UiJob.AdaptiveSlice(0.006, 2.0), 1e-9, "never more than its limit");
            Assert.Less(UiJob.AdaptiveMaxSeconds, UiJob.StepBudgetSeconds);
        }
    }
}
