using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace SashaRX.UnityMeshLab.Tests
{
    public class PreviewSchedulingTests
    {
        [UnityTearDown]
        public IEnumerator DrainPreviewTasks()
        {
            double deadline = EditorApplication.timeSinceStartup + 10;
            while ((PreviewWorkTicks.Count != 0 || PreviewWorkTicks.ActiveWorkers != 0) && EditorApplication.timeSinceStartup < deadline)
                yield return null;
            Assert.AreEqual(0, PreviewWorkTicks.Count);
            Assert.AreEqual(0, PreviewWorkTicks.ActiveWorkers);
        }

        [Test]
        public void BuildAndRetirementShareEightMillisecondsAndBothMakeProgress()
        {
            long now = 0;
            int built = 0, retired = 0;
            var pump = new UiPreviewScheduler.Pump(() => now, 1000);
            var build = new UiPreviewScheduler.Work(pump, until => { ++built; ++now; return UiPreviewScheduler.Result.Continue; });
            var destroy = new UiPreviewScheduler.Work(pump, until => { ++retired; ++now; return UiPreviewScheduler.Result.Continue; });
            build.Schedule(); destroy.Schedule();
            pump.Tick();
            Assert.AreEqual(8, built + retired, "Two clients must not each receive an 8 ms budget.");
            Assert.AreEqual(4, built); Assert.AreEqual(4, retired);
            Assert.AreEqual(8, pump.LastMilliseconds);
            Assert.AreEqual(0, pump.LastOvershoot);
            build.Cancel(); destroy.Cancel(); pump.Tick();
            Assert.AreEqual(0, pump.Pending);
        }

        [Test]
        public void SingleIndivisibleOverrunIsMeasuredAndTheNextClientGetsTheNextTurn()
        {
            long now = 0;
            int retired = 0;
            var pump = new UiPreviewScheduler.Pump(() => now, 1000);
            var slow = new UiPreviewScheduler.Work(pump, until => { now += 11; return UiPreviewScheduler.Result.Continue; });
            var destroy = new UiPreviewScheduler.Work(pump, until => { ++now; ++retired; return UiPreviewScheduler.Result.Done; });
            slow.Schedule(); destroy.Schedule(); pump.Tick();
            Assert.AreEqual(11, pump.LastMilliseconds); Assert.AreEqual(3, pump.LastOvershoot);
            Assert.AreEqual(0, retired, "A second client must not start a new budget after an overrun.");
            pump.Tick();
            Assert.AreEqual(1, retired, "A slow continuous builder must not starve cleanup.");
            slow.Cancel(); pump.Tick();
        }

        [Test]
        public void WaitingWorkerIsPolledOncePerUpdateAndCancellationReleasesItsHook()
        {
            long now = 0; int polls = 0;
            var hooks = new List<bool>();
            var pump = new UiPreviewScheduler.Pump(() => now, 1000, hooks.Add);
            var work = new UiPreviewScheduler.Work(pump, until => { ++polls; ++now; return UiPreviewScheduler.Result.Wait; });
            work.Schedule(); work.Schedule(); pump.Tick();
            Assert.AreEqual(1, polls); Assert.AreEqual(1, pump.Pending);
            pump.Tick(); Assert.AreEqual(2, polls);
            work.Cancel(); pump.Tick();
            CollectionAssert.AreEqual(new[] { true, false }, hooks);
            Assert.AreEqual(0, pump.Pending);
        }

        [Test]
        public void OldCompletionCannotDropAReentrantReplacement()
        {
            long now = 0; int calls = 0;
            var pump = new UiPreviewScheduler.Pump(() => now, 1000);
            UiPreviewScheduler.Work work = null;
            work = new UiPreviewScheduler.Work(pump, until => {
                ++calls; ++now;
                if (calls == 1) { work.Cancel(); work.Schedule(); }
                return UiPreviewScheduler.Result.Done;
            });
            work.Schedule(); pump.Tick();
            Assert.IsTrue(work.IsScheduled); Assert.AreEqual(1, calls);
            pump.Tick();
            Assert.AreEqual(2, calls); Assert.IsFalse(work.IsScheduled); Assert.AreEqual(0, pump.Pending);
        }

        static Task<T> Active<T>(PreviewWork<T> work) => (Task<T>)typeof(PreviewWork<T>)
            .GetField("active", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(work);

        [Test]
        public void CompletedResultsStillOccupyGlobalSlotsBeforePublication()
        {
            int initial = PreviewWorkTicks.ActiveWorkers;
            Assert.AreEqual(0, initial, "Run with no other preview window open.");
            var works = new List<PreviewWork<byte[]>>();
            using (var overflow = new PreviewWork<int>("slot overflow"))
            try
            {
                for (int i = 0; i < PreviewWorkTicks.MaxWorkers; ++i)
                {
                    var work = new PreviewWork<byte[]>("completed slot"); works.Add(work);
                    work.Enqueue(() => token => new byte[1024], result => { });
                    ((PreviewWorkTicks.ITick)work).Tick(long.MaxValue);
                }
                foreach (var work in works) Assert.IsTrue(SpinWait.SpinUntil(() => Active(work).IsCompleted, 2000));
                bool snapshot = false;
                overflow.Enqueue(() => { snapshot = true; return token => 1; }, value => { });
                ((PreviewWorkTicks.ITick)overflow).Tick(long.MaxValue);
                Assert.IsFalse(snapshot, "Even a different T must wait before allocating its snapshot.");
                Assert.AreEqual(PreviewWorkTicks.MaxWorkers, PreviewWorkTicks.ActiveWorkers);
                works[0].Dispose();
                ((PreviewWorkTicks.ITick)overflow).Tick(long.MaxValue);
                Assert.IsTrue(snapshot, "Retiring a completed result makes its slot available.");
            }
            finally { foreach (var work in works) work.Dispose(); }
        }

        [Test]
        public void CancellationDuringSnapshotDoesNotStartAStaleWorkerOrLeakASlot()
        {
            int initial = PreviewWorkTicks.ActiveWorkers;
            using (var work = new PreviewWork<int>("cancel snapshot"))
            {
                bool ran = false;
                work.Enqueue(() => { work.Cancel(); return token => { ran = true; return 1; }; }, value => Assert.Fail());
                ((PreviewWorkTicks.ITick)work).Tick(long.MaxValue);
                Assert.IsFalse(ran); Assert.IsFalse(work.IsPending);
                Assert.AreEqual(initial, PreviewWorkTicks.ActiveWorkers);
                work.Enqueue(() => throw new OperationCanceledException(), value => Assert.Fail());
                ((PreviewWorkTicks.ITick)work).Tick(long.MaxValue);
                Assert.IsFalse(work.IsPending); Assert.AreEqual(initial, PreviewWorkTicks.ActiveWorkers);
            }
        }

        [UnityTest]
        public IEnumerator ClosingKeepsAnUnfinishedWorkersSlotUntilItActuallyStops()
        {
            int initial = PreviewWorkTicks.ActiveWorkers;
            using (var started = new ManualResetEventSlim())
            using (var release = new ManualResetEventSlim())
            using (var work = new PreviewWork<int>("close running preview"))
            {
                bool applied = false;
                work.Enqueue(() => token => { started.Set(); release.Wait(); return 1; }, value => applied = true);
                double deadline = EditorApplication.timeSinceStartup + 10;
                try
                {
                    while (!started.IsSet && EditorApplication.timeSinceStartup < deadline) yield return null;
                    Assert.IsTrue(started.IsSet);
                    work.Dispose();
                    Assert.AreEqual(initial + 1, PreviewWorkTicks.ActiveWorkers,
                        "A worker that has not observed cancellation still owns its input memory.");
                    release.Set();
                    while (PreviewWorkTicks.ActiveWorkers != initial && EditorApplication.timeSinceStartup < deadline) yield return null;
                    Assert.AreEqual(initial, PreviewWorkTicks.ActiveWorkers); Assert.IsFalse(applied);
                }
                finally { release.Set(); }
            }
        }

        [UnityTest]
        public IEnumerator CancelThenReusePublishesOnlyTheNewRequest()
        {
            using (var started = new ManualResetEventSlim())
            using (var work = new PreviewWork<int>("cancel and reuse"))
            {
                var published = new List<int>();
                work.Enqueue(() => token => { started.Set(); token.WaitHandle.WaitOne(); token.ThrowIfCancellationRequested(); return 1; }, published.Add);
                double deadline = EditorApplication.timeSinceStartup + 10;
                while (!started.IsSet && EditorApplication.timeSinceStartup < deadline) yield return null;
                Assert.IsTrue(started.IsSet);
                work.Cancel();
                work.Enqueue(() => token => 2, published.Add);
                while (work.IsPending && EditorApplication.timeSinceStartup < deadline) yield return null;
                Assert.IsFalse(work.IsPending);
                CollectionAssert.AreEqual(new[] { 2 }, published);
            }
        }

        [Test]
        public void ReloadFlushAlsoDestroysObjectsReleasedByLaterOnDisableCallbacks()
        {
            var unloading = typeof(UiDestroyLater).GetField("unloading", BindingFlags.NonPublic | BindingFlags.Static);
            var beforeReload = typeof(UiDestroyLater).GetMethod("Unloading", BindingFlags.NonPublic | BindingFlags.Static);
            var queued = new Mesh(); var late = new Mesh();
            try
            {
                UiDestroyLater.Destroy(queued);
                beforeReload.Invoke(null, null);
                Assert.IsFalse(queued); Assert.AreEqual(0, UiDestroyLater.Pending);
                UiDestroyLater.Destroy(late);
                Assert.IsFalse(late); Assert.AreEqual(0, UiDestroyLater.Pending);
            }
            finally
            {
                unloading.SetValue(null, false);
                UiDestroyLater.DestroyAll();
                if (queued) Object.DestroyImmediate(queued);
                if (late) Object.DestroyImmediate(late);
            }
        }
    }
}
