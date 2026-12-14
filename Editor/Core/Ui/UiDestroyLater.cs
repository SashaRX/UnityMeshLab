// UiDestroyLater.cs — objects of the editor's own (preview clones, cached display meshes) destroyed a few ms an
// editor tick instead of all at once: a level's thousands took 100–800 ms in one DestroyImmediate loop, a frame of
// the window or a step held for all of it. What is handed here is out of use already (no filter, renderer or cache
// holds it); before the scripts reload or the editor quits the rest goes at once, and so does anything handed
// here after that, so nothing is left behind.

using System.Collections.Generic;
using System.Diagnostics;
using UnityEditor;
using Unity.Profiling;
using Object = UnityEngine.Object;

namespace SashaRX.UnityMeshLab
{
    internal static class UiDestroyLater
    {
        // Kept for the existing incremental sidecar reader; destruction itself shares the scheduler.
        internal const double StepSeconds = UiPreviewScheduler.StepSeconds;
        static readonly Queue<Object> pending = new Queue<Object>();
        static readonly UiPreviewScheduler.Work work = new UiPreviewScheduler.Work(until => Step(until) ? UiPreviewScheduler.Result.Done : UiPreviewScheduler.Result.Continue);
        static readonly ProfilerMarker marker = new ProfilerMarker("MeshLab.Preview.Destroy");

        // The scripts reload or the editor quits: windows let go of their objects after that (OnDisable), when no tick
        // would come for them any more, so they go at once.
        static bool unloading;

        [InitializeOnLoadMethod]
        static void WatchUnload()
        {
            AssemblyReloadEvents.beforeAssemblyReload += Unloading;
            EditorApplication.quitting += Unloading;
        }

        static void Unloading()
        {
            unloading = true;
            DestroyAll();
        }

        /// <summary>Objects waiting to be destroyed.</summary>
        internal static int Pending => pending.Count;
        internal static int HighWaterMark { get; private set; }
        internal static long TotalQueued { get; private set; }
        internal static long TotalDestroyed { get; private set; }

        /// <summary><paramref name="obj"/> is destroyed in the ticks after this one; nothing happens for null.</summary>
        internal static void Destroy(Object obj)
        {
            if (obj == null) return;
            if (unloading) { Object.DestroyImmediate(obj); return; }
            if (!work.IsScheduled) work.Schedule();
            pending.Enqueue(obj);
            ++TotalQueued;
            if (pending.Count > HighWaterMark) HighWaterMark = pending.Count;
        }

        /// <summary>Everything waiting is destroyed now (before a reload, tests).</summary>
        internal static void DestroyAll()
        {
            Step(long.MaxValue);
            work.Cancel();
        }

        // Whether nothing is left to destroy.
        static bool Step(long until)
        {
            using (marker.Auto())
            {
                while (pending.Count > 0 && Stopwatch.GetTimestamp() < until)
                {
                    // Old generations leave first, even while another build retires objects.
                    var obj = pending.Dequeue();
                    if (obj == null) continue;
                    try { Object.DestroyImmediate(obj); ++TotalDestroyed; }
                    catch (System.Exception exception) { UvtLog.Error("Preview cleanup: " + exception.Message); }
                }
            }
            return pending.Count == 0;
        }
    }
}
