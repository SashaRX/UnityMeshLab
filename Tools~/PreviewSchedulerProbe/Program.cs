// Executes the copied production C# with only Unity API boundaries replaced.
// The managed metrics are .NET host measurements, never Unity renderer or frame measurements.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using SashaRX.UnityMeshLab;
using UnityEditor;

internal static class Program
{
#if CANDIDATE
    const string Variant = "candidate";
#else
    const string Variant = "baseline";
#endif
    const int SnapshotBytes = 4096;
    const int ExpectedCap = 4;
    static readonly List<object> checks = new List<object>();

    static int Main(string[] args)
    {
        string output = Argument(args, "--out");
        string scenario = Argument(args, "--case");
        // A fixed four host workers prevents the baseline's 20k gated tasks from
        // creating thousands of blocked OS threads. Snapshot capture is on the main thread.
        Require(ThreadPool.SetMinThreads(4, 4), "SetMinThreads failed.");
        ThreadPool.GetMaxThreads(out _, out int ioMaximum);
        Require(ThreadPool.SetMaxThreads(4, ioMaximum), "SetMaxThreads failed.");
        object result = null;
        string error = null;
        try
        {
            if (scenario == "scale") result = Scale(int.Parse(Argument(args, "--count")));
            else if (scenario == "lifecycle") result = Lifecycle();
            else throw new ArgumentException("Unknown case " + scenario);
        }
        catch (Exception exception) { error = exception.ToString(); }
        var report = new
        {
            schemaVersion = 1,
            variant = Variant,
            scenario,
            capturedUtc = DateTime.UtcNow.ToString("O"),
            runtime = RuntimeInformation.FrameworkDescription,
            os = RuntimeInformation.OSDescription,
            architecture = RuntimeInformation.ProcessArchitecture.ToString(),
            assemblySha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Assembly.GetExecutingAssembly().Location))).ToLowerInvariant(),
            scope = new
            {
                productionSchedulerAndWorkerSources = true,
                unityBoundaryShims = true,
                unityRuntime = false,
                renderersCreated = 0,
                unityManagedOrNativeMemoryMeasured = false,
                unityFramesMeasured = false,
                desktopSashaExecution = false,
                hostThreadPoolWorkers = 4,
                schedulerClockTests = "Injected logical clock, not measured editor frame time",
                forcedHostCollections = "GetTotalMemory(true) is used for retained-byte samples; GC counts include these forced collections"
            },
            status = error == null ? "completed" : "failed",
            result,
            checks,
            error
        };
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output)));
        File.WriteAllText(output, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine(Variant + " " + scenario + ": " + report.status + " -> " + output);
        if (error != null) Console.Error.WriteLine(error);
        return error == null ? 0 : 1;
    }

    static string Argument(string[] args, string key)
    {
        int index = Array.IndexOf(args, key);
        if (index < 0 || index + 1 == args.Length) throw new ArgumentException("Missing " + key);
        return args[index + 1];
    }

    static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    static Task<T> Active<T>(PreviewWork<T> work) => (Task<T>)typeof(PreviewWork<T>)
        .GetField("active", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(work);

    static void DirectTick<T>(PreviewWork<T> work)
    {
#if CANDIDATE
        ((PreviewWorkTicks.ITick)work).Tick(long.MaxValue);
#else
        ((PreviewWorkTicks.ITick)work).Tick();
#endif
    }

    static int? Slots()
    {
#if CANDIDATE
        return PreviewWorkTicks.ActiveWorkers;
#else
        return null;
#endif
    }

    static void PumpUntil(Func<bool> done, string message, int milliseconds = 10000)
    {
        var watch = Stopwatch.StartNew();
        while (!done() && watch.ElapsedMilliseconds < milliseconds)
        {
            EditorApplication.PumpUpdate();
            Thread.Sleep(1);
        }
        Require(done(), message);
    }

    static void Drain()
    {
        PumpUntil(() => PreviewWorkTicks.Count == 0 && (Slots() ?? 0) == 0, "Preview work did not drain.");
        UiDestroyLater.DestroyAll();
        for (int i = 0; i < 3; ++i) EditorApplication.PumpUpdate();
        Require(EditorApplication.CallbackCount == 0, "Idle preview hook remained subscribed.");
    }

    static object Scale(int count)
    {
        Require(count == 8000 || count == 12000 || count == 20000, "Use the declared request-count matrix.");
        int snapshots = 0, startedWorkers = 0, exitedWorkers = 0, publications = 0;
        using var gate = new ManualResetEventSlim();
        long retainedBefore = GC.GetTotalMemory(true);
        var collectionsBefore = Enumerable.Range(0, 3).Select(GC.CollectionCount).ToArray();
        long allocatedBefore = GC.GetTotalAllocatedBytes(true);
        var works = new PreviewWork<byte[]>[count];
        for (int i = 0; i < works.Length; ++i)
        {
            works[i] = new PreviewWork<byte[]>("gated host preview");
            works[i].Enqueue(() =>
            {
                var snapshot = new byte[SnapshotBytes];
                snapshot[0] = 17;
                ++snapshots;
                return token =>
                {
                    Interlocked.Increment(ref startedWorkers);
                    try { gate.Wait(token); token.ThrowIfCancellationRequested(); return snapshot; }
                    finally { Interlocked.Increment(ref exitedWorkers); }
                };
            }, result => ++publications);
        }
        try
        {
            int queueHighWater = PreviewWorkTicks.Count;
            int peakSlots = Slots() ?? 0;
            int pumpUpdates = 0;
            double maxHostCallbackMilliseconds = 0;
            var watch = Stopwatch.StartNew();
            while (watch.ElapsedMilliseconds < 10000)
            {
                long before = Stopwatch.GetTimestamp();
                EditorApplication.PumpUpdate();
                double elapsed = Stopwatch.GetElapsedTime(before).TotalMilliseconds;
                maxHostCallbackMilliseconds = Math.Max(maxHostCallbackMilliseconds, elapsed);
                ++pumpUpdates;
                queueHighWater = Math.Max(queueHighWater, PreviewWorkTicks.Count);
                peakSlots = Math.Max(peakSlots, Slots() ?? 0);
    #if CANDIDATE
                if (snapshots == ExpectedCap && watch.ElapsedMilliseconds >= 200) break;
    #else
                if (snapshots == count) break;
    #endif
                Thread.Sleep(1);
            }
            double sampleElapsedMilliseconds = watch.Elapsed.TotalMilliseconds;
            long allocatedAfter = GC.GetTotalAllocatedBytes(true);
            long retainedAfter = GC.GetTotalMemory(true);
            var collectionsAfter = Enumerable.Range(0, 3).Select(GC.CollectionCount).ToArray();
            int activeTaskCount = 0, completedTaskCount = 0;
            var activeTasks = new List<Task>();
            foreach (var work in works)
            {
                var task = Active(work);
                if (task == null) continue;
                ++activeTaskCount;
                if (task.IsCompleted) ++completedTaskCount;
                activeTasks.Add(task);
            }
            bool capPassed = snapshots <= ExpectedCap;
    #if CANDIDATE
            Require(snapshots == ExpectedCap, "Candidate failed to prepare exactly the available slots.");
            Require(capPassed && peakSlots <= ExpectedCap, "Candidate exceeded the prepared-result cap.");
    #else
            Require(snapshots == count, "Baseline did not visit all requested snapshots.");
            Require(!capPassed, "Expected negative control did not reproduce unbounded snapshots.");
    #endif
            Require(publications == 0, "A gated worker published before cancellation.");
            int hooksWhileGated = EditorApplication.CallbackCount;
            foreach (var work in works) work.Dispose();
            // Do not release the gate normally: cancellation must stop every started worker.
            PumpUntil(() => activeTasks.All(task => task.IsCompleted) && Volatile.Read(ref startedWorkers) == Volatile.Read(ref exitedWorkers),
                "Cancellation failed to stop gated workers.");
            Drain();
            Require(publications == 0, "A cancelled worker published a stale result.");
            int finalQueue = PreviewWorkTicks.Count;
            int? finalSlots = Slots();
            return new
            {
                requestedWorkItems = count,
                snapshotBytesEach = SnapshotBytes,
                snapshotsPrepared = snapshots,
                snapshotPayloadBytes = (long)snapshots * SnapshotBytes,
                activeTaskCountAtSample = activeTaskCount,
                completedUnpublishedTasksAtSample = completedTaskCount,
                peakCandidateSlots = Variant == "candidate" ? (int?)peakSlots : null,
                capAssertionPassed = capPassed,
                expectedNegativeControlDetected = Variant == "baseline" && !capPassed,
                managedAllocatedBytesDuringEnqueueAndPump = allocatedAfter - allocatedBefore,
                managedRetainedBytesBefore = retainedBefore,
                managedRetainedBytesAtGatedSample = retainedAfter,
                managedRetainedDeltaBytes = retainedAfter - retainedBefore,
                hostCollectionCountDeltas = collectionsAfter.Zip(collectionsBefore, (after, before) => after - before).ToArray(),
                queueHighWater,
                hooksWhileGated,
                pumpUpdates,
                sampleHostElapsedMilliseconds = sampleElapsedMilliseconds,
                maxHostCallbackMilliseconds,
                startedWorkers = Volatile.Read(ref startedWorkers),
                exitedWorkers = Volatile.Read(ref exitedWorkers),
                publications,
                finalQueue,
                finalSlots,
                finalHookCount = EditorApplication.CallbackCount
            };
        }
        finally
        {
            // A failed assertion must also release gated background tasks before exit.
            foreach (var work in works) work.Dispose();
            gate.Set();
        }
    }

    static object Lifecycle()
    {
        Check("completed_results_hold_cross_generic_slots", CompletedResults);
        Check("superseded_requests_publish_only_latest", Supersede);
        Check("failed_prepare_releases_slot_and_reuses_work", FailedPrepare);
        Check("dispose_retains_slot_until_worker_stops_and_allows_reuse", DisposeWhileStopping);
        Check("dispose_inside_prepare_cannot_start_stale_worker", DisposeInsidePrepare);
        Check("reentrant_apply_can_enqueue_next_request", ReentrantApply);
#if CANDIDATE
        Check("cancel_inside_prepare_releases_slot", CancelInsidePrepare);
        Check("cancel_then_reuse_publishes_only_new_request", CancelAndReuse);
        Check("shared_eight_ms_budget_and_fairness", SharedBudget);
        Check("indivisible_overrun_and_cleanup_next_turn", Overrun);
        Check("waiting_client_polled_once_per_update", WaitOnce);
        Check("old_completion_cannot_drop_reentrant_generation", Generations);
#endif
        Drain();
        return new { checks = checks.Count, finalQueue = PreviewWorkTicks.Count, finalSlots = Slots(), finalHookCount = EditorApplication.CallbackCount };
    }

    static void Check(string name, Func<object> action)
    {
        Drain();
        object observations = action();
        Drain();
        bool negative = Variant == "baseline" && (name == "completed_results_hold_cross_generic_slots" || name == "dispose_inside_prepare_cannot_start_stale_worker");
        checks.Add(new { name, status = negative ? "expected_failure_reproduced" : "passed", observations });
    }

    static object CompletedResults()
    {
        var works = new List<PreviewWork<byte[]>>();
        using var overflow = new PreviewWork<int>("cross generic overflow");
        bool extraSnapshot = false;
        try
        {
            for (int i = 0; i < ExpectedCap; ++i)
            {
                var work = new PreviewWork<byte[]>("completed host result"); works.Add(work);
                work.Enqueue(() => { var snapshot = new byte[SnapshotBytes]; return token => snapshot; }, result => { });
                DirectTick(work);
            }
            Require(SpinWait.SpinUntil(() => works.All(work => Active(work)?.IsCompleted == true), 3000), "Results did not complete.");
            overflow.Enqueue(() => { extraSnapshot = true; return token => 1; }, result => { });
            DirectTick(overflow);
            int? slotsAtCap = Slots();
#if CANDIDATE
            Require(!extraSnapshot && slotsAtCap == ExpectedCap, "Completed results freed capacity before publication.");
#else
            Require(extraSnapshot, "Baseline negative control did not exceed cross-generic completed-result capacity.");
#endif
            bool overflowPreparedBeforeRelease = extraSnapshot;
            works[0].Dispose();
            DirectTick(overflow);
            Require(extraSnapshot, "Releasing a completed result did not permit the next snapshot.");
            return new { completedUnpublishedResults = ExpectedCap, overflowPreparedBeforeRelease, slotsAtCap,
                expectedNegativeControlDetected = Variant == "baseline" && overflowPreparedBeforeRelease };
        }
        finally { foreach (var work in works) work.Dispose(); }
    }

    static object Supersede()
    {
        using var started = new ManualResetEventSlim();
        using var gate = new ManualResetEventSlim();
        using var work = new PreviewWork<int>("supersede host");
        var published = new List<int>(); bool secondPrepared = false;
        work.Enqueue(() => token => { started.Set(); gate.Wait(token); return 1; }, published.Add);
        PumpUntil(() => started.IsSet, "First worker did not start.");
        work.Enqueue(() => { secondPrepared = true; return token => 2; }, published.Add);
        work.Enqueue(() => token => 3, published.Add);
        gate.Set();
        PumpUntil(() => !work.IsPending, "Superseded work did not finish.");
        Require(!secondPrepared && published.SequenceEqual(new[] { 3 }), "Superseded request published or prepared.");
        return new { secondPrepared, published };
    }

    static object FailedPrepare()
    {
        using var work = new PreviewWork<int>("expected host prepare failure");
        var published = new List<int>(); int errorsBefore = UvtLog.Errors.Count;
        work.Enqueue(() => throw new InvalidOperationException("intentional prepare failure"), published.Add);
        PumpUntil(() => !work.IsPending, "Failed prepare stayed pending.");
        Require((Slots() ?? 0) == 0 && published.Count == 0, "Failed prepare retained a slot or published.");
        Require(UvtLog.Errors.Count == errorsBefore + 1, "Failed prepare was not reported once.");
        work.Enqueue(() => token => 42, published.Add);
        PumpUntil(() => !work.IsPending, "Work was not reusable after prepare failure.");
        Require(published.SequenceEqual(new[] { 42 }), "Recovered work published the wrong result.");
        return new { reportedErrors = UvtLog.Errors.Count - errorsBefore, published, finalSlots = Slots() };
    }

    static object DisposeWhileStopping()
    {
        using var started = new ManualResetEventSlim();
        using var gate = new ManualResetEventSlim();
        using var stopped = new ManualResetEventSlim();
        using var work = new PreviewWork<int>("dispose ignored cancellation");
        var published = new List<int>();
        try
        {
            work.Enqueue(() => token => { started.Set(); try { gate.Wait(); return 1; } finally { stopped.Set(); } }, published.Add);
            PumpUntil(() => started.IsSet, "Ignoring-cancellation worker did not start.");
            work.Dispose();
            int? slotsWhileStopping = Slots();
#if CANDIDATE
            Require(slotsWhileStopping == 1, "A disposed but still-running worker lost its slot.");
#endif
            work.Enqueue(() => token => 2, published.Add);
            PumpUntil(() => !work.IsPending, "Same work instance could not be reused after Dispose.");
            Require(published.SequenceEqual(new[] { 2 }), "Disposed generation published a stale result.");
            gate.Set();
            PumpUntil(() => stopped.IsSet && (Slots() ?? 0) == 0, "Disposed worker did not release capacity on exit.");
            return new { slotsWhileStopping, published, finalSlots = Slots() };
        }
        finally { gate.Set(); }
    }

    static object DisposeInsidePrepare()
    {
        using var work = new PreviewWork<int>("dispose during snapshot");
        int ran = 0, published = 0;
        work.Enqueue(() => { work.Dispose(); return token => { Interlocked.Increment(ref ran); return 1; }; }, value => ++published);
        DirectTick(work);
        var task = Active(work);
        if (task != null) Require(SpinWait.SpinUntil(() => task.IsCompleted, 3000), "Stale baseline worker did not finish.");
#if CANDIDATE
        Require(task == null && ran == 0 && !work.IsPending && Slots() == 0, "Disposed snapshot started a stale worker.");
#else
        Require(task != null && ran == 1, "Baseline negative control did not reproduce a worker started after Dispose.");
#endif
        Require(published == 0, "Stale worker published during direct tick.");
        return new { workerStartedAfterDispose = ran != 0, pendingAfterDisposeInsidePrepare = work.IsPending,
            expectedNegativeControlDetected = Variant == "baseline" && ran != 0 };
    }

    static object ReentrantApply()
    {
        using var work = new PreviewWork<int>("reentrant apply");
        var published = new List<int>();
        work.Enqueue(() => token => 1, value => { published.Add(value); work.Enqueue(() => token => 2, published.Add); });
        PumpUntil(() => !work.IsPending, "Reentrant apply request was lost.");
        Require(published.SequenceEqual(new[] { 1, 2 }), "Reentrant apply published the wrong generations.");
        return new { published, finalSlots = Slots() };
    }

#if CANDIDATE
    static object CancelInsidePrepare()
    {
        using var work = new PreviewWork<int>("cancel during snapshot");
        int ran = 0;
        work.Enqueue(() => { work.Cancel(); return token => ++ran; }, value => throw new InvalidOperationException("Stale apply"));
        DirectTick(work);
        Require(ran == 0 && !work.IsPending && Slots() == 0, "Cancel during snapshot leaked work or a slot.");
        return new { ran, pending = work.IsPending, slots = Slots() };
    }

    static object CancelAndReuse()
    {
        using var started = new ManualResetEventSlim();
        using var gate = new ManualResetEventSlim();
        using var work = new PreviewWork<int>("cancel and reuse");
        var published = new List<int>();
        work.Enqueue(() => token => { started.Set(); gate.Wait(token); return 1; }, published.Add);
        PumpUntil(() => started.IsSet, "Cancelled worker did not start.");
        work.Cancel(); work.Enqueue(() => token => 2, published.Add);
        PumpUntil(() => !work.IsPending, "Cancel/reuse did not complete.");
        Require(published.SequenceEqual(new[] { 2 }), "Cancel/reuse published stale output.");
        return new { published, slots = Slots() };
    }

    static object SharedBudget()
    {
        long now = 0; int built = 0, retired = 0;
        var pump = new UiPreviewScheduler.Pump(() => now, 1000);
        var build = new UiPreviewScheduler.Work(pump, until => { ++built; ++now; return UiPreviewScheduler.Result.Continue; });
        var destroy = new UiPreviewScheduler.Work(pump, until => { ++retired; ++now; return UiPreviewScheduler.Result.Continue; });
        build.Schedule(); destroy.Schedule(); pump.Tick();
        Require(built == 4 && retired == 4 && pump.LastMilliseconds == 8 && pump.LastOvershoot == 0, "Shared budget or fairness failed.");
        var observation = new { virtualBuildSteps = built, virtualRetireSteps = retired, virtualElapsedMs = pump.LastMilliseconds, virtualOverrunMs = pump.LastOvershoot };
        build.Cancel(); destroy.Cancel(); pump.Tick(); Require(pump.Pending == 0, "Cancelled clients remained queued.");
        return observation;
    }

    static object Overrun()
    {
        long now = 0; int retired = 0;
        var pump = new UiPreviewScheduler.Pump(() => now, 1000);
        var slow = new UiPreviewScheduler.Work(pump, until => { now += 11; return UiPreviewScheduler.Result.Continue; });
        var destroy = new UiPreviewScheduler.Work(pump, until => { ++now; ++retired; return UiPreviewScheduler.Result.Done; });
        slow.Schedule(); destroy.Schedule(); pump.Tick();
        Require(pump.LastMilliseconds == 11 && pump.LastOvershoot == 3 && retired == 0, "Indivisible overrun was hidden or budget restarted.");
        pump.Tick(); Require(retired == 1, "Slow producer starved cleanup on the next turn.");
        slow.Cancel(); pump.Tick();
        return new { virtualFirstTickMs = 11, virtualFirstOverrunMs = 3, cleanupProgressNextTick = retired };
    }

    static object WaitOnce()
    {
        long now = 0; int calls = 0;
        var hooks = new List<bool>();
        var pump = new UiPreviewScheduler.Pump(() => now, 1000, hooks.Add);
        var work = new UiPreviewScheduler.Work(pump, until => { ++calls; ++now; return UiPreviewScheduler.Result.Wait; });
        work.Schedule(); work.Schedule(); pump.Tick(); Require(calls == 1, "Waiting client spun within one update.");
        pump.Tick(); Require(calls == 2, "Waiting client was lost.");
        work.Cancel(); pump.Tick();
        Require(pump.Pending == 0 && hooks.SequenceEqual(new[] { true, false }), "Hook was duplicated or retained after cancellation.");
        return new { callsInTwoTicks = calls, hooks };
    }

    static object Generations()
    {
        long now = 0; int calls = 0;
        var pump = new UiPreviewScheduler.Pump(() => now, 1000);
        UiPreviewScheduler.Work work = null;
        work = new UiPreviewScheduler.Work(pump, until =>
        {
            ++calls; ++now;
            if (calls == 1) { work.Cancel(); work.Schedule(); }
            return UiPreviewScheduler.Result.Done;
        });
        work.Schedule(); pump.Tick(); Require(work.IsScheduled && calls == 1, "Old completion erased replacement generation.");
        pump.Tick(); Require(!work.IsScheduled && calls == 2 && pump.Pending == 0, "Replacement generation did not complete.");
        return new { calls, finalPending = pump.Pending };
    }
#endif
}
