using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using NUnit.Framework;
using UnityEngine.TestTools;

namespace SashaRX.UnityMeshLab.Tests
{
    /// <summary>
    /// Escape held while the editor is held asks the cancelable operation in flight to stop, from the watch thread,
    /// and the loop that holds the editor sees it at its next look. The keyboard is replaced; the main thread's last
    /// frame is placed in the past by the time a look is given.
    /// </summary>
    public class UiEscapeStopTests
    {
        const int TimeoutMs = 10000;

        Func<bool> keyboard;
        bool escape;

        [SetUp]
        public void SetUp()
        {
            Assume.That(UvProgress.IsActive, Is.False, "No other operation holds the progress strip");
            UiEscapeStop.Paused = true;
            UiEscapeStop.ForgetLooks();
            keyboard = UiEscapeStop.EscapeDown;
            escape = false;
            UiEscapeStop.EscapeDown = () => escape;
        }

        [TearDown]
        public void TearDown()
        {
            UiEscapeStop.EscapeDown = keyboard;
            UiEscapeStop.Paused = false;
            LogAssert.ignoreFailingMessages = false;
            while (UvProgress.IsActive) UvProgress.Cancel();
        }

        // A time this long after the main thread's last frame: the editor held.
        static long Held(double seconds) => Stopwatch.GetTimestamp() + (long)(seconds * Stopwatch.Frequency);

        static bool LookTwice(long now)
        {
            UiEscapeStop.Look(now);
            return UiEscapeStop.Look(now);
        }

        [Test]
        public void EscapeHeldWhileTheEditorIsHeldAsksTheOperationToStop()
        {
            // A stopped job writes its reason to the log as an error: that is the behaviour under test. Set in the test,
            // not in SetUp: Unity's log check for the test does not keep a flag set there.
            LogAssert.ignoreFailingMessages = true;
            UvProgress.Begin("Held work", cancelable: true);
            escape = true;
            Assert.IsTrue(LookTwice(Held(UiEscapeStop.HeldSeconds * 3)));
            Assert.IsTrue(UvProgress.CancelRequested, "The loop's look at its cancel sees the stop");
            Assert.IsFalse(UiEscapeStop.Look(Held(UiEscapeStop.HeldSeconds * 3)), "A stop already asked is not asked again");
        }

        [Test]
        public void ATapIsNoStop()
        {
            // A stopped job writes its reason to the log as an error: that is the behaviour under test. Set in the test,
            // not in SetUp: Unity's log check for the test does not keep a flag set there.
            LogAssert.ignoreFailingMessages = true;
            UvProgress.Begin("Held work", cancelable: true);
            long now = Held(UiEscapeStop.HeldSeconds * 3);
            escape = true;
            Assert.IsFalse(UiEscapeStop.Look(now));
            escape = false;
            Assert.IsFalse(UiEscapeStop.Look(now));
            escape = true;
            Assert.IsFalse(UiEscapeStop.Look(now), "Escape must be seen down in looks in a row");
            Assert.IsFalse(UvProgress.CancelRequested);
        }

        [Test]
        public void EscapeWhileTheEditorDrawsIsNoStop()
        {
            // A stopped job writes its reason to the log as an error: that is the behaviour under test. Set in the test,
            // not in SetUp: Unity's log check for the test does not keep a flag set there.
            LogAssert.ignoreFailingMessages = true;
            UvProgress.Begin("Drawn work", cancelable: true);
            escape = true;
            // The main thread drew a frame just now: the strip's own Cancel can be pressed, Escape is the user's typing.
            Assert.IsFalse(LookTwice(Stopwatch.GetTimestamp() - Stopwatch.Frequency));
            Assert.IsFalse(UvProgress.CancelRequested);
        }

        [Test]
        public void AnOperationThatCannotBeCancelledIsNotAsked()
        {
            // A stopped job writes its reason to the log as an error: that is the behaviour under test. Set in the test,
            // not in SetUp: Unity's log check for the test does not keep a flag set there.
            LogAssert.ignoreFailingMessages = true;
            UvProgress.Begin("Uncancelable work", cancelable: false);
            escape = true;
            Assert.IsFalse(LookTwice(Held(UiEscapeStop.HeldSeconds * 3)));
            Assert.IsFalse(UvProgress.CancelRequested);
        }

        [Test]
        public void NothingInFlightIsNothingToStop()
        {
            // A stopped job writes its reason to the log as an error: that is the behaviour under test. Set in the test,
            // not in SetUp: Unity's log check for the test does not keep a flag set there.
            LogAssert.ignoreFailingMessages = true;
            escape = true;
            Assert.IsFalse(LookTwice(Held(UiEscapeStop.HeldSeconds * 3)));
            Assert.IsFalse(UvProgress.CancelRequested);
        }

        [Test]
        public void TheNextOperationStartsWithoutTheStop()
        {
            // A stopped job writes its reason to the log as an error: that is the behaviour under test. Set in the test,
            // not in SetUp: Unity's log check for the test does not keep a flag set there.
            LogAssert.ignoreFailingMessages = true;
            UvProgress.Begin("Held work", cancelable: true);
            Assert.IsTrue(UvProgress.RequestCancelFromAnyThread());
            UvProgress.Cancel();
            UvProgress.Begin("Next work", cancelable: true);
            Assert.IsFalse(UvProgress.CancelRequested);
            Assert.AreEqual("Next work", UvProgress.CancelableTitle);
        }

        [Test]
        public void AStopAskedFromAnotherThreadIsSeenByTheLoopThatHoldsTheEditor()
        {
            // A stopped job writes its reason to the log as an error: that is the behaviour under test. Set in the test,
            // not in SetUp: Unity's log check for the test does not keep a flag set there.
            LogAssert.ignoreFailingMessages = true;
            UvProgress.Begin("Held loop", cancelable: true);
            int rounds = 0;
            using (var started = new ManualResetEventSlim(false))
            {
                var asker = new Thread(() =>
                {
                    started.Wait(TimeoutMs);
                    UvProgress.RequestCancelFromAnyThread();
                });
                asker.Start();
                var clock = Stopwatch.StartNew();
                // A main-thread loop that polls its cancel, as the sync tools do: the strip's button cannot reach it.
                while (!UvProgress.CancelRequested && clock.ElapsedMilliseconds < TimeoutMs)
                {
                    if (++rounds == 1) started.Set();
                }
                asker.Join(TimeoutMs);
                Assert.That(clock.ElapsedMilliseconds, Is.LessThan(TimeoutMs / 2), "The loop stopped on the stop, not on the test's clock");
            }
            Assert.That(rounds, Is.GreaterThan(0));
        }

        [Test]
        public void AJobStepHeldInALoopStopsAtItsCheckpointAsCancelled()
        {
            // A stopped job writes its reason to the log as an error: that is the behaviour under test. Set in the test,
            // not in SetUp: Unity's log check for the test does not keep a flag set there.
            LogAssert.ignoreFailingMessages = true;
            Assume.That(UiJob.BusyReason, Is.Null, "No other job runs");
            Assume.That(UiJob.LeftBehind, Is.EqualTo(0), "No stage of an earlier test still runs");
            UiJobOutcome? outcome = null;
            bool next = false;
            var job = new UiJob("Held step")
                .InSlices("Spinning", () => OneStep(() =>
                {
                    var clock = Stopwatch.StartNew();
                    int round = 0;
                    while (clock.ElapsedMilliseconds < TimeoutMs)
                    {
                        // Progress that moves: no stall, only the user's Escape can stop it.
                        UiJob.Checkpoint((float)clock.ElapsedMilliseconds / TimeoutMs, "round " + round);
                        if (++round == 100) UvProgress.RequestCancelFromAnyThread();
                    }
                }))
                .InSlices("Next", () => OneStep(() => next = true))
                .Then((result, error) => outcome = result);
            Assert.IsTrue(job.Start(pump: false));
            var held = Stopwatch.StartNew();
            while (job.IsRunning && held.ElapsedMilliseconds < TimeoutMs) job.Advance();
            Assert.IsFalse(job.IsRunning, "The job ended");
            Assert.That(held.ElapsedMilliseconds, Is.LessThan(TimeoutMs / 2), "The step was stopped, not run to the test's clock");
            Assert.IsFalse(next, "The stages after it do not run");
            Assert.AreEqual(UiJobOutcome.Cancelled, outcome);
        }

        static IEnumerator<float> OneStep(Action step)
        {
            step();
            yield return 1f;
        }
    }
}
