using System;
using System.Threading;
using NUnit.Framework;
namespace SashaRX.UnityMeshLab.Tests
{
    public class StructureProxyPreviewWorkTests
    {
        [Test] public void NewWorkDoesNotStartAutomatically()
        { using (var work = new StructureProxyPreviewWork<int>()) Assert.That(work.IsRunning, Is.False); }
        [Test] public void CompletedWorkIsPublishedOnlyOnce()
        {
            using (var work = new StructureProxyPreviewWork<int>()) {
                Assert.That(work.Start(token => 42), Is.True);
                int result = 0; string error = null;
                Assert.That(SpinWait.SpinUntil(() => work.TryTake(out result, out error), 3000), Is.True);
                Assert.That(result, Is.EqualTo(42)); Assert.That(error, Is.Null);
                Assert.That(work.TryTake(out result, out error), Is.False);
            }
        }
        [Test] public void ConcurrentClickCannotStartAnotherWorker()
        {
            using (var gate = new ManualResetEventSlim()) using (var work = new StructureProxyPreviewWork<int>()) {
                Assert.That(work.Start(token => { gate.Wait(token); return 1; }), Is.True);
                Assert.That(work.Start(token => 2), Is.False); gate.Set();
                Assert.That(SpinWait.SpinUntil(() => work.TryTake(out _, out _), 3000), Is.True);
            }
        }
        [Test] public void CancelDiscardsEvenAnAlreadyCompletedStaleResult()
        {
            using (var finished = new ManualResetEventSlim()) using (var work = new StructureProxyPreviewWork<int>()) {
                work.Start(token => { finished.Set(); return 19; }); finished.Wait(3000); work.Cancel();
                int value = -1; string error = null;
                Assert.That(SpinWait.SpinUntil(() => work.TryTake(out value, out error), 3000), Is.True);
                Assert.That(value, Is.Zero); Assert.That(error, Does.Contain("Cancelled"));
            }
        }
        [Test] public void TimeoutIsCooperativeAndNeverPublishesPartialResult()
        {
            using (var work = new StructureProxyPreviewWork<int>()) {
                work.Start(token => { token.WaitHandle.WaitOne(); token.ThrowIfCancellationRequested(); return 99; }, 20);
                int value = -1; string error = null;
                Assert.That(SpinWait.SpinUntil(() => work.TryTake(out value, out error), 3000), Is.True);
                Assert.That(value, Is.Zero); Assert.That(error, Does.Contain("Cancelled"));
            }
        }
        [Test] public void ExceptionIsObservedAndNextRunSucceeds()
        {
            using (var work = new StructureProxyPreviewWork<int>()) {
                work.Start(token => throw new InvalidOperationException("input rejected")); string error = null;
                Assert.That(SpinWait.SpinUntil(() => work.TryTake(out _, out error), 3000), Is.True);
                Assert.That(error, Does.Contain("input rejected")); Assert.That(work.Start(token => 2), Is.True);
                int value = 0; Assert.That(SpinWait.SpinUntil(() => work.TryTake(out value, out error), 3000), Is.True);
                Assert.That(value, Is.EqualTo(2)); Assert.That(error, Is.Null);
            }
        }
        [Test] public void CloseCancelsAndNeverRunsACompletionCallback()
        {
            using (var entered = new ManualResetEventSlim()) using (var cancelled = new ManualResetEventSlim()) {
                var work = new StructureProxyPreviewWork<int>();
                work.Start(token => { entered.Set(); token.WaitHandle.WaitOne(); cancelled.Set(); token.ThrowIfCancellationRequested(); return 1; });
                Assert.That(entered.Wait(3000), Is.True); work.Dispose(); work.Dispose();
                Assert.That(cancelled.Wait(3000), Is.True); Assert.That(work.IsRunning, Is.False);
                Assert.That(work.TryTake(out _, out _), Is.False); Assert.That(work.Start(token => 3), Is.False);
            }
        }
    }
}
