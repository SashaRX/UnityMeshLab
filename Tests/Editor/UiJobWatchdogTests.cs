using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace SashaRX.MeshLab.Tests
{
    /// <summary>
    /// UiJob's watchdog: a stage that hangs is stopped and named, one that is slow but gives signs of life runs on.
    /// The limits are set to fractions of a second; the tests advance the job themselves, a frame per call.
    /// </summary>
    public class UiJobWatchdogTests
    {
        const int TimeoutMs = 10000;

        UiJob job;

        [SetUp]
        public void SetUp()
        {
            Assume.That(UiJob.BusyReason, Is.Null, "No other operation holds the progress strip");
            Assume.That(UiJob.LeftBehind, Is.EqualTo(0), "No stage of an earlier test still runs");
            job = null;
        }

        [TearDown]
        public void TearDown()
        {
            LogAssert.ignoreFailingMessages = false;
            if (job == null || !job.IsRunning) return;
            job.Cancel();
            Pump(job);
        }

        static readonly ManualResetEventSlim Never = new ManualResetEventSlim(false);

        // Lets time pass on this thread: a wait on an event nobody sets.
        static void Pause(int milliseconds) => Never.Wait(milliseconds);

        static void Pump(UiJob running)
        {
            var clock = Stopwatch.StartNew();
            while (running.IsRunning && clock.ElapsedMilliseconds < TimeoutMs)
            {
                running.Advance();
                if (running.IsRunning) Pause(2);
            }
            Assert.IsFalse(running.IsRunning, "The job ended");
        }

        static IEnumerator<float> OneStep(Action step)
        {
            step();
            yield return 1f;
        }

        [Test]
        public void AWorkerWithNoSignOfLifeIsStoppedAndNamed()
        {
            // A stopped job writes its reason to the log as an error: that is the behaviour under test. Set in the test,
            // not in SetUp: Unity's log check for the test does not keep a flag set there.
            LogAssert.ignoreFailingMessages = true;
            UiJobOutcome? outcome = null;
            Exception failure = null;
            bool wrote = false, sawStop = false;
            job = new UiJob("Silent work")
                .OnWorker("Hanging", worker =>
                {
                    // Waits on the token without a sign of life: what a stuck search or a native call looks like.
                    sawStop = worker.Token.WaitHandle.WaitOne(TimeoutMs);
                    worker.Token.ThrowIfCancellationRequested();
                }, stallSeconds: 0.2)
                .AtOnce("Write", () => wrote = true)
                .Then((result, error) => { outcome = result; failure = error; });
            Assert.IsTrue(job.Start(pump: false));
            Pump(job);

            Assert.IsTrue(sawStop, "The watchdog cancelled the stage's token");
            Assert.IsFalse(wrote, "Nothing runs after a stopped stage");
            Assert.AreEqual(UiJobOutcome.Failed, outcome);
            Assert.IsInstanceOf<UiJobStalledException>(failure);
            var stalled = (UiJobStalledException)failure;
            Assert.AreEqual("Silent work", stalled.Job);
            Assert.AreEqual("Hanging", stalled.Phase);
            StringAssert.Contains("\"Hanging\"", failure.Message, "The message names the stage");
            Assert.IsNull(UiJob.BusyReason, "The window is free for the next job");
        }

        [Test]
        public void AWorkerThatReportsRunsPastTheLimit()
        {
            // A stopped job writes its reason to the log as an error: that is the behaviour under test. Set in the test,
            // not in SetUp: Unity's log check for the test does not keep a flag set there.
            LogAssert.ignoreFailingMessages = true;
            UiJobOutcome? outcome = null;
            job = new UiJob("Slow work")
                .OnWorker("Reporting", worker =>
                {
                    // 1.5 s of work past a limit of 1 s, with a report every 20 ms: a busy machine may hold the thread for tenths of a second.
                    var clock = Stopwatch.StartNew();
                    while (clock.ElapsedMilliseconds < 1500)
                    {
                        Pause(20);
                        worker.Report(clock.ElapsedMilliseconds / 1500f);
                    }
                }, stallSeconds: 1)
                .Then((result, error) => outcome = result);
            Assert.IsTrue(job.Start(pump: false));
            Pump(job);
            Assert.AreEqual(UiJobOutcome.Done, outcome, "Slow is not hung");
        }

        [Test]
        public void AliveAndLooksAtTheCancelAreSignsOfLife()
        {
            // A stopped job writes its reason to the log as an error: that is the behaviour under test. Set in the test,
            // not in SetUp: Unity's log check for the test does not keep a flag set there.
            LogAssert.ignoreFailingMessages = true;
            var outcomes = new List<UiJobOutcome>();
            foreach (var sign in new Action<UiJobWorker>[] { w => w.Alive(), w => w.ThrowIfCancelled(), w => _ = w.Cancelled })
            {
                job = new UiJob("Alive")
                    .OnWorker("Ticking", worker =>
                    {
                        var clock = Stopwatch.StartNew();
                        while (clock.ElapsedMilliseconds < 1500)
                        {
                            Pause(20);
                            sign(worker);
                        }
                    }, stallSeconds: 1)
                    .Then((result, error) => outcomes.Add(result));
                Assert.IsTrue(job.Start(pump: false));
                Pump(job);
            }
            CollectionAssert.AreEqual(new[] { UiJobOutcome.Done, UiJobOutcome.Done, UiJobOutcome.Done }, outcomes);
        }

        [Test]
        public void ALimitOfZeroIsNoLimit()
        {
            // A stopped job writes its reason to the log as an error: that is the behaviour under test. Set in the test,
            // not in SetUp: Unity's log check for the test does not keep a flag set there.
            LogAssert.ignoreFailingMessages = true;
            UiJobOutcome? outcome = null;
            job = new UiJob("Unlimited")
                .OnWorker("Silent", worker => Pause(500), stallSeconds: 0)
                .Then((result, error) => outcome = result);
            Assert.IsTrue(job.Start(pump: false));
            Pump(job);
            Assert.AreEqual(UiJobOutcome.Done, outcome);
        }

        [Test]
        public void AWorkerThatIgnoresTheStopIsLeftBehind()
        {
            // A stopped job writes its reason to the log as an error: that is the behaviour under test. Set in the test,
            // not in SetUp: Unity's log check for the test does not keep a flag set there.
            LogAssert.ignoreFailingMessages = true;
            using (var release = new ManualResetEventSlim())
            {
                UiJobOutcome? outcome = null;
                Exception failure = null;
                job = new UiJob("Deaf work")
                    .OnWorker("Deaf", worker => release.Wait(TimeoutMs), stallSeconds: 0.2)
                    .Then((result, error) => { outcome = result; failure = error; });
                job.CancelWait = 0.1;
                Assert.IsTrue(job.Start(pump: false));
                try
                {
                    Pump(job);
                    Assert.AreEqual(UiJobOutcome.Failed, outcome);
                    Assert.IsInstanceOf<UiJobStalledException>(failure);
                    Assert.AreEqual(1, UiJob.LeftBehind, "The stage is left to end on its own");
                    Assert.IsNull(UiJob.BusyReason, "It holds nothing back");
                }
                finally
                {
                    release.Set();
                    var clock = Stopwatch.StartNew();
                    while (UiJob.LeftBehind > 0 && clock.ElapsedMilliseconds < TimeoutMs)
                    {
                        UiJob.WatchLeftBehind();
                        Pause(2);
                    }
                }
                Assert.AreEqual(0, UiJob.LeftBehind);
            }
        }

        [Test]
        public void AMainThreadStepWhoseProgressStandsStillIsStoppedAtACheckpoint()
        {
            // A stopped job writes its reason to the log as an error: that is the behaviour under test. Set in the test,
            // not in SetUp: Unity's log check for the test does not keep a flag set there.
            LogAssert.ignoreFailingMessages = true;
            UiJobOutcome? outcome = null;
            Exception failure = null;
            int rounds = 0;
            bool next = false;
            job = new UiJob("Stuck step")
                .InSlices("Spinning", () => OneStep(() =>
                {
                    // A loop that never ends; the clock only keeps a broken watchdog from hanging the test run.
                    var clock = Stopwatch.StartNew();
                    while (clock.ElapsedMilliseconds < TimeoutMs)
                    {
                        rounds++;
                        UiJob.Checkpoint(0.5f, "the same place");
                    }
                }))
                .InSlices("Next", () => OneStep(() => next = true))
                .Then((result, error) => { outcome = result; failure = error; });
            job.MainStallLimit = 0.2;
            Assert.IsTrue(job.Start(pump: false));
            var held = Stopwatch.StartNew();
            Pump(job);

            Assert.That(held.ElapsedMilliseconds, Is.LessThan(TimeoutMs / 2), "The step was stopped, not run to the test's clock");
            Assert.That(rounds, Is.GreaterThan(1));
            Assert.IsFalse(next, "The stages after it do not run");
            Assert.AreEqual(UiJobOutcome.Failed, outcome);
            Assert.IsInstanceOf<UiJobStalledException>(failure);
            Assert.AreEqual("Spinning", ((UiJobStalledException)failure).Phase);
        }

        [Test]
        public void AMainThreadStepWhoseProgressMovesRunsOn()
        {
            // A stopped job writes its reason to the log as an error: that is the behaviour under test. Set in the test,
            // not in SetUp: Unity's log check for the test does not keep a flag set there.
            LogAssert.ignoreFailingMessages = true;
            UiJobOutcome? outcome = null;
            job = new UiJob("Long step")
                .AtOnce("Moving", () =>
                {
                    var clock = Stopwatch.StartNew();
                    for (int i = 0; clock.ElapsedMilliseconds < 600; i++)
                        UiJob.Checkpoint(Math.Min(1f, clock.ElapsedMilliseconds / 600f), "round " + i);
                })
                .Then((result, error) => outcome = result);
            job.MainStallLimit = 0.2;
            Assert.IsTrue(job.Start(pump: false));
            Pump(job);
            Assert.AreEqual(UiJobOutcome.Done, outcome, "A step that moves is slow, not hung");
        }

        [Test]
        public void AStepThatSwallowsTheStopIsStoppedAllTheSame()
        {
            // A stopped job writes its reason to the log as an error: that is the behaviour under test. Set in the test,
            // not in SetUp: Unity's log check for the test does not keep a flag set there.
            LogAssert.ignoreFailingMessages = true;
            UiJobOutcome? outcome = null;
            Exception failure = null;
            bool next = false;
            job = new UiJob("Swallowing")
                .AtOnce("Catching", () =>
                {
                    var clock = Stopwatch.StartNew();
                    while (clock.ElapsedMilliseconds < 400)
                    {
                        try { UiJob.Checkpoint(); }
                        catch (Exception) { /* a step's own catch-all */ }
                    }
                })
                .AtOnce("Next", () => next = true)
                .Then((result, error) => { outcome = result; failure = error; });
            job.MainStallLimit = 0.1;
            Assert.IsTrue(job.Start(pump: false));
            Pump(job);
            Assert.IsFalse(next);
            Assert.AreEqual(UiJobOutcome.Failed, outcome);
            Assert.IsInstanceOf<UiJobStalledException>(failure);
        }

        [Test]
        public void ACheckpointOutsideAMainThreadStepDoesNothing()
        {
            // A stopped job writes its reason to the log as an error: that is the behaviour under test. Set in the test,
            // not in SetUp: Unity's log check for the test does not keep a flag set there.
            LogAssert.ignoreFailingMessages = true;
            Assert.DoesNotThrow(() => UiJob.Checkpoint());
            Assert.DoesNotThrow(() => UiJob.Checkpoint(0.5f));

            Exception onWorker = null;
            UiJobOutcome? outcome = null;
            job = new UiJob("Worker checkpoints")
                .OnWorker("Work", worker =>
                {
                    try
                    {
                        for (int i = 0; i < 100; i++) UiJob.Checkpoint();
                    }
                    catch (Exception error) { onWorker = error; }
                })
                .Then((result, error) => outcome = result);
            job.MainStallLimit = 0;
            Assert.IsTrue(job.Start(pump: false));
            Pump(job);
            Assert.IsNull(onWorker, "A worker is judged by its signs of life, not by Checkpoint");
            Assert.AreEqual(UiJobOutcome.Done, outcome);
        }

        [Test]
        public void ALoopGuardStopsALoopPastItsLimitAndNamesIt()
        {
            // A stopped job writes its reason to the log as an error: that is the behaviour under test. Set in the test,
            // not in SetUp: Unity's log check for the test does not keep a flag set there.
            LogAssert.ignoreFailingMessages = true;
            var guard = new UiLoopGuard("Front walk", 1000);
            for (int i = 0; i < 1000; i++) guard.Round();
            Assert.AreEqual(1000, guard.Rounds);
            var error = Assert.Throws<UiLoopLimitException>(() => guard.Round());
            Assert.AreEqual("Front walk", error.Loop);
            StringAssert.Contains("\"Front walk\"", error.Message);
        }

        [Test]
        public void ALoopGuardInAJobEndsItAsFailed()
        {
            // A stopped job writes its reason to the log as an error: that is the behaviour under test. Set in the test,
            // not in SetUp: Unity's log check for the test does not keep a flag set there.
            LogAssert.ignoreFailingMessages = true;
            UiJobOutcome? outcome = null;
            Exception failure = null;
            job = new UiJob("Endless")
                .InSlices("Walking", () => OneStep(() =>
                {
                    var guard = new UiLoopGuard("Endless walk", 100000);
                    while (true) guard.Round();
                }))
                .Then((result, error) => { outcome = result; failure = error; });
            Assert.IsTrue(job.Start(pump: false));
            Pump(job);
            Assert.AreEqual(UiJobOutcome.Failed, outcome);
            Assert.IsInstanceOf<UiLoopLimitException>(failure);
        }

        [Test]
        public void ALoopGuardIsACheckpoint()
        {
            // A stopped job writes its reason to the log as an error: that is the behaviour under test. Set in the test,
            // not in SetUp: Unity's log check for the test does not keep a flag set there.
            LogAssert.ignoreFailingMessages = true;
            UiJobOutcome? outcome = null;
            Exception failure = null;
            job = new UiJob("Guarded")
                .AtOnce("Walking", () =>
                {
                    // A limit no run reaches: the watchdog stops the loop first.
                    var guard = new UiLoopGuard("Slow walk", long.MaxValue);
                    var clock = Stopwatch.StartNew();
                    while (clock.ElapsedMilliseconds < TimeoutMs) guard.Round();
                })
                .Then((result, error) => { outcome = result; failure = error; });
            job.MainStallLimit = 0.1;
            Assert.IsTrue(job.Start(pump: false));
            Pump(job);
            Assert.AreEqual(UiJobOutcome.Failed, outcome);
            Assert.IsInstanceOf<UiJobStalledException>(failure);
        }

        [Test]
        public void AStepThatHoldsTheEditorIsNamedWhileItHolds()
        {
            // A stopped job writes its reason to the log as an error: that is the behaviour under test. Set in the test,
            // not in SetUp: Unity's log check for the test does not keep a flag set there.
            LogAssert.ignoreFailingMessages = true;
            int namedDuring = 0;
            job = new UiJob("Holding")
                .AtOnce("Held", () =>
                {
                    // No checkpoint: a step the watchdog cannot stop, only name.
                    var clock = Stopwatch.StartNew();
                    while (clock.ElapsedMilliseconds < 1500 && job.HoldWarnings == 0) Pause(5);
                    namedDuring = job.HoldWarnings;
                });
            job.HoldWarnAfter = 0.1;
            Assert.IsTrue(job.Start(pump: false));
            Pump(job);
            Assert.That(namedDuring, Is.GreaterThanOrEqualTo(1), "The watch thread named the step while it held the main thread");
        }
    }
}
