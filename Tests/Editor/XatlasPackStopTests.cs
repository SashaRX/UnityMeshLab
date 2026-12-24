using System;
using System.Collections;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine.TestTools;

namespace SashaRX.UnityMeshLab.Tests
{
    /// <summary>
    /// Cancel and the time limit end a native xatlas pack the editor waits on: the library is asked
    /// to stop, and a pack that does not stop within the grace is left to finish on its own while
    /// the editor goes on. Its atlas is destroyed and the session freed only once it has ended.
    /// </summary>
    public sealed class XatlasPackStopTests
    {
        double timeLimit, grace;
        int created, createdAtDestroy, destroyed;

        [SetUp]
        public void SetUp()
        {
            timeLimit = XatlasRepack.PackTimeLimitSeconds;
            grace = XatlasRepack.StopGraceSeconds;
            created = createdAtDestroy = destroyed = 0;
        }

        [TearDown]
        public void TearDown()
        {
            XatlasRepack.PackTimeLimitSeconds = timeLimit;
            XatlasRepack.StopGraceSeconds = grace;
            while (UvProgress.IsActive) UvProgress.Cancel();
        }

        // A library whose pack runs until it is asked to stop, then reports it stopped.
        XatlasNative.Api Stoppable(ManualResetEventSlim stop) => new XatlasNative.Api
        {
            create = () => Interlocked.Increment(ref created),
            destroy = () => { createdAtDestroy = created; Interlocked.Increment(ref destroyed); },
            requestStop = stop.Set, packStatus = () => stop.IsSet ? 1 : 0,
        };

        static IEnumerator Until(Func<bool> done, double seconds)
        {
            var clock = Stopwatch.StartNew();
            while (!done() && clock.Elapsed.TotalSeconds < seconds) yield return null;
        }

        [UnityTest]
        public IEnumerator CancelStopsThePackAndEndsTheSession()
        {
            using var stop = new ManualResetEventSlim();
            using (XatlasNative.UseForTests(Stoppable(stop)))
            {
                UvProgress.Begin("Pack stop on cancel", cancelable: true);
                Assert.IsTrue(XatlasRepack.TryAcquireNativeSession());
                var pack = XatlasRepack.RunNativePackAsync(1, 64, () => stop.Wait(TimeSpan.FromSeconds(30)));
                yield return Until(() => pack.IsCompleted, 0.3);
                Assert.IsFalse(pack.IsCompleted, "the pack runs until it is stopped");

                var clock = Stopwatch.StartNew();
                UvProgress.RequestCancel();
                yield return Until(() => pack.IsCompleted, 10);
                Assert.IsTrue(pack.IsCompleted, "Cancel ends the wait");
                Assert.Less(clock.Elapsed.TotalSeconds, 2, "a pack that stops ends the wait at once, not after the grace");
                Assert.IsTrue(stop.IsSet, "Cancel asks the library to stop");
                Assert.IsFalse(pack.Result, "a stopped pack has no result");

                XatlasRepack.EndNativeSession();
                Assert.AreEqual(1, destroyed, "the atlas of a pack that ended is destroyed at once");
                Assert.AreEqual(1, createdAtDestroy, "a new atlas first: only it takes the stop request back, for the unwraps of Remesh & Bake");
                Assert.IsTrue(XatlasRepack.TryAcquireNativeSession(), "and the session is free");
                XatlasRepack.EndNativeSession();
                Assert.AreEqual(1, created, "a session no pack was stopped in is only destroyed");
            }
        }

        [UnityTest]
        public IEnumerator CancelWhileThePackEndsDropsItsResult()
        {
            using var stop = new ManualResetEventSlim();
            using var ended = new ManualResetEventSlim();
            using (XatlasNative.UseForTests(Stoppable(stop)))
            {
                UvProgress.Begin("Cancel while the pack ends", cancelable: true);
                var pack = XatlasRepack.RunNativePackAsync(1, 64, ended.Set);
                // The pack ends before the editor looks at it again, and Cancel comes in between.
                Assert.IsTrue(ended.Wait(TimeSpan.FromSeconds(10)));
                UvProgress.RequestCancel();
                yield return Until(() => pack.IsCompleted, 10);
                Assert.IsTrue(pack.IsCompleted);
                Assert.IsFalse(pack.Result, "a pack cancelled before its result was taken has none");
            }
        }

        [Test]
        public void CancelBeforeThePackStartsNoNativeWork()
        {
            using var stop = new ManualResetEventSlim();
            using (XatlasNative.UseForTests(Stoppable(stop)))
            {
                UvProgress.Begin("Pack cancelled before it starts", cancelable: true);
                UvProgress.RequestCancel();
                bool ran = false;
                var pack = XatlasRepack.RunNativePackAsync(1, 64, () => ran = true, pumpEditor: false);
                Assert.IsTrue(pack.IsCompleted);
                Assert.IsFalse(pack.Result);
                Assert.IsFalse(ran, "no native work starts after Cancel");
            }
        }

        [UnityTest]
        public IEnumerator ThePackTimeLimitStopsAStuckPack()
        {
            XatlasRepack.PackTimeLimitSeconds = 0.3;
            using var stop = new ManualResetEventSlim();
            using (XatlasNative.UseForTests(Stoppable(stop)))
            {
                UvProgress.Begin("Pack past its time limit", cancelable: true);
                Assert.IsTrue(XatlasRepack.TryAcquireNativeSession());
                var pack = XatlasRepack.RunNativePackAsync(1, 64, () => stop.Wait(TimeSpan.FromSeconds(30)));
                yield return Until(() => pack.IsCompleted, 10);
                Assert.IsTrue(pack.IsCompleted && stop.IsSet, "the limit asks the library to stop");
                Assert.IsFalse(pack.Result);
                Assert.IsFalse(UvProgress.CancelRequested, "without a cancel by the user");
                XatlasRepack.EndNativeSession();
                Assert.AreEqual(1, destroyed);
            }
        }

        [UnityTest]
        public IEnumerator APackThatDoesNotStopIsLeftToFinishAndHoldsTheSession()
        {
            XatlasRepack.StopGraceSeconds = 0.5;
            using var release = new ManualResetEventSlim();
            // A library built before the stop entry points: the request cannot reach the pack.
            var api = new XatlasNative.Api { create = () => { }, destroy = () => Interlocked.Increment(ref destroyed) };
            using (XatlasNative.UseForTests(api))
            {
                UvProgress.Begin("Pack that does not stop", cancelable: true);
                Assert.IsTrue(XatlasRepack.TryAcquireNativeSession());
                var pack = XatlasRepack.RunNativePackAsync(1, 64, () => release.Wait(TimeSpan.FromSeconds(30)));
                yield return null;
                UvProgress.RequestCancel();
                yield return Until(() => pack.IsCompleted, 10);
                Assert.IsTrue(pack.IsCompleted, "the editor stops waiting after the grace");
                Assert.IsFalse(pack.Result);

                XatlasRepack.EndNativeSession();
                Assert.AreEqual(0, destroyed, "the atlas stays while the pack still uses it");
                Assert.IsFalse(XatlasRepack.TryAcquireNativeSession(), "no other atlas starts meanwhile");

                release.Set();
                yield return Until(() => Volatile.Read(ref destroyed) == 1, 10);
                Assert.AreEqual(1, destroyed, "the atlas goes once the pack has ended");
                yield return null; // script reloads, locked while the pack ran, are unlocked on the next update
                yield return Until(() => XatlasRepack.TryAcquireNativeSession(), 5);
                // Until() acquired the session when it returned true.
                XatlasRepack.ReleaseNativeSession();
            }
        }

        [Test]
        public void AnAtlasPastTheLimitIsRefused()
        {
            var api = new XatlasNative.Api { create = () => { }, destroy = () => { }, packStatus = () => 2 };
            using (XatlasNative.UseForTests(api))
            {
                UvProgress.Begin("Pack past the atlas limit");
                var pack = XatlasRepack.RunNativePackAsync(1, 64, () => { }, pumpEditor: false);
                Assert.IsFalse(pack.Result, "a pack whose atlas grew past the limit has no result");
            }
        }
    }
}
