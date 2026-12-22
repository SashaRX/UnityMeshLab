using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;

namespace SashaRX.UnityMeshLab
{
    /// <summary>
    /// Work put off until the current event is over: it runs at the editor's next update, in the order asked, on the main thread.
    /// Use this and never EditorApplication.delayCall for work a user waits for: Unity keeps delayCall back while its window
    /// is not in focus (measured in 6000.2 on Windows: not one call in 56 s, update running all along), so an operation of
    /// several parts stopped between two of them until the user came back to the editor.
    /// </summary>
    internal static class UiLater
    {
        static readonly List<(long id, EditorApplication.CallbackFunction call)> queued = new List<(long, EditorApplication.CallbackFunction)>();
        static long lastId;

        /// <summary>What waits for the next update, in order. For tests.</summary>
        internal static IReadOnlyList<EditorApplication.CallbackFunction> Waiting() => queued.Select(entry => entry.call).ToList();

        /// <summary>Runs <paramref name="call"/> at the next editor update; asked from a call being run, at the one after.</summary>
        internal static void Run(EditorApplication.CallbackFunction call)
        {
            if (call == null) return;
            if (queued.Count == 0)
            {
                // Never twice: joining again while still in is one subscription.
                EditorApplication.update -= Tick;
                EditorApplication.update += Tick;
            }
            queued.Add((++lastId, call));
        }

        /// <summary>As <see cref="Run"/>, once however often it was asked: an earlier ask still waiting gives way to this one.</summary>
        internal static void RunOnce(EditorApplication.CallbackFunction call)
        {
            Cancel(call);
            Run(call);
        }

        /// <summary>Drops <paramref name="call"/> wherever it still waits, also in the update running now.</summary>
        internal static void Cancel(EditorApplication.CallbackFunction call) => queued.RemoveAll(entry => entry.call == call);

        // One editor update: what was asked before it. A call that throws is logged and the rest still run.
        internal static void Tick()
        {
            long last = lastId;
            while (queued.Count > 0 && queued[0].id <= last)
            {
                var call = queued[0].call;
                queued.RemoveAt(0);
                try { call(); }
                catch (Exception error) { UvtLog.Error("A delayed action failed: " + error); }
            }
            if (queued.Count == 0) EditorApplication.update -= Tick;
        }
    }
}
