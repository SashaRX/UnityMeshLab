using NUnit.Framework;
using UnityEngine.TestTools;

namespace SashaRX.UnityMeshLab.Tests
{
    /// <summary>
    /// UvProgress's watchdog for operations that are no UiJob: one that gives no sign of life while the editor runs is
    /// asked to stop; one that reports, or a UiJob, is left alone. Driven with made-up editor times.
    /// </summary>
    public class UvProgressWatchdogTests
    {
        double now;

        [SetUp]
        public void SetUp()
        {
            Assume.That(UiJob.BusyReason, Is.Null, "No other operation holds the progress strip");
            UvProgress.StallLimit = 10;
            now = 1000;
            UvProgress.WatchStall(now);
        }

        [TearDown]
        public void TearDown()
        {
            UvProgress.StallLimit = UvProgress.StallSeconds;
            while (UvProgress.IsActive) UvProgress.Cancel();
            UvProgress.WatchStall(now + 1);
        }

        // Editor frames of the given length until the given time has passed.
        void Frames(double seconds, double frame = 0.5)
        {
            for (double t = 0; t < seconds; t += frame)
            {
                now += frame;
                UvProgress.WatchStall(now);
            }
        }

        [Test]
        public void ASilentOperationIsAskedToStop()
        {
            UvProgress.Begin("Waiting for ever", cancelable: true);
            Frames(9);
            Assert.IsFalse(UvProgress.CancelRequested, "Not before its limit");
            LogAssert.Expect(UnityEngine.LogType.Warning, new System.Text.RegularExpressions.Regex("asks it to stop"));
            Frames(2);
            Assert.IsTrue(UvProgress.CancelRequested, "Asked to stop, as Cancel asks");
            Assert.IsTrue(UvProgress.StopAskedByWatchdog);
        }

        [Test]
        public void TheNextOperationHasItsOwnWatchdog()
        {
            UvProgress.Begin("First", cancelable: true);
            LogAssert.Expect(UnityEngine.LogType.Warning, new System.Text.RegularExpressions.Regex("asks it to stop"));
            Frames(11);
            Assert.IsTrue(UvProgress.StopAskedByWatchdog);
            // It ends and the next begins within one editor tick: no idle frame between them.
            UvProgress.Cancel();
            UvProgress.Begin("Second", cancelable: true);
            Assert.IsFalse(UvProgress.StopAskedByWatchdog, "The stop was the first one's");
            LogAssert.Expect(UnityEngine.LogType.Warning, new System.Text.RegularExpressions.Regex("asks it to stop"));
            Frames(11);
            Assert.IsTrue(UvProgress.CancelRequested, "The second is judged too");
        }

        [Test]
        public void AnOperationThatReportsIsLeftAlone()
        {
            UvProgress.Begin("Slow work", cancelable: true);
            for (int i = 0; i < 60; i++)
            {
                Frames(1);
                UvProgress.Report(i / 60f, "step " + i);
            }
            Assert.IsFalse(UvProgress.CancelRequested, "60 s of work that reports is slow, not hung");
        }

        [Test]
        public void ReportsFromAWorkerAreSignsOfLife()
        {
            UvProgress.Begin("Background", cancelable: true);
            for (int i = 0; i < 60; i++)
            {
                Frames(1);
                UvProgress.ReportFromBackground(null, "piece " + i);
            }
            Assert.IsFalse(UvProgress.CancelRequested);
        }

        [Test]
        public void TimeTheEditorDidNotRunIsNotCounted()
        {
            UvProgress.Begin("Over a sleep", cancelable: true);
            Frames(5);
            // One frame after an hour: the machine slept, or a modal dialog held the editor.
            now += 3600;
            UvProgress.WatchStall(now);
            Frames(4);
            Assert.IsFalse(UvProgress.CancelRequested);
        }

        [Test]
        public void AUiJobIsLeftToItsOwnWatchdog()
        {
            using (var release = new System.Threading.ManualResetEventSlim())
            {
                var job = new UiJob("A job").OnWorker("Waiting", worker => release.Wait(5000));
                Assert.IsTrue(job.Start(pump: false));
                try
                {
                    // The job reports each frame it is advanced; here it is not, so only the skip keeps it.
                    Frames(30);
                    Assert.IsFalse(UvProgress.CancelRequested, "A UiJob is judged by UiJob's watchdog");
                }
                finally
                {
                    release.Set();
                    job.Cancel();
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    while (job.IsRunning && clock.ElapsedMilliseconds < 10000) job.Advance();
                }
            }
        }
    }
}
