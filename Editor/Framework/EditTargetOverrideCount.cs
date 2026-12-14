// EditTargetOverrideCount.cs — the overrides of the shown instance counted after the window's frame, one
// PrefabUtility call an editor tick (EditTargetChain.OverrideCounts): on a large instance each call takes up to
// ~100 ms, and the chain is read again after every change of the scene's objects, so counting them inside a
// frame held the window for 200 ms and more. The Target fold shows the instance without its number meanwhile.

using System;
using System.Collections.Generic;
using UnityEditor;

namespace SashaRX.UnityMeshLab
{
    internal static class EditTargetOverrideCount
    {
        sealed class Count
        {
            internal EditTargetLink link;
            internal IEnumerator<int> parts;
            internal int sum;
            internal Action done;
        }

        // One count per link asked for, the first advanced: a second window's instance waits its turn, never drops it.
        static readonly List<Count> queue = new List<Count>();

        /// <summary>The link whose overrides are being counted now; null when none.</summary>
        internal static EditTargetLink Counting => queue.Count > 0 ? queue[0].link : null;

        /// <summary>Whether <paramref name="link"/>'s overrides are counted now or wait their turn.</summary>
        internal static bool Holds(EditTargetLink link) => link != null && queue.Exists(count => count.link == link);

        /// <summary>
        /// Counts <paramref name="link"/>'s overrides in the ticks after this one, then sets them on it and calls
        /// <paramref name="done"/>. Links are counted one after another, in the order they were asked for.
        /// </summary>
        internal static void Start(EditTargetLink link, Action done)
        {
            if (link == null || link.Overrides != EditTargetLink.NotCounted || link.Root == null || Holds(link)) return;
            queue.Add(new Count { link = link, parts = EditTargetChain.OverrideCounts(link.Root).GetEnumerator(), done = done });
            Ticks(true);
        }

        /// <summary><paramref name="link"/>'s count is dropped: its chain was forgotten.</summary>
        internal static void Stop(EditTargetLink link)
        {
            int at = queue.FindIndex(count => count.link == link);
            if (at < 0) return;
            queue[at].parts?.Dispose();
            queue.RemoveAt(at);
            if (queue.Count == 0) Ticks(false);
        }

        /// <summary>Tests: every part counted now, as the ticks would.</summary>
        internal static void RunToEnd()
        {
            while (queue.Count > 0) Step();
        }

        static void Ticks(bool on)
        {
            EditorApplication.update -= Step;
            if (on) EditorApplication.update += Step;
        }

        static void Step()
        {
            if (queue.Count == 0) { Ticks(false); return; }
            var count = queue[0];
            var link = count.link;
            if (link.Root == null) { Stop(link); return; }
            bool more;
            try { more = count.parts.MoveNext(); }
            catch (Exception ex)
            {
                UvtLog.Warn("[Mesh Lab] The overrides of '" + link.Name + "' could not be counted: " + ex.Message);
                // Not counted again for this link: a later read of the chain would only fail and warn once more.
                link.Overrides = EditTargetLink.CountFailed;
                Stop(link);
                return;
            }
            if (more) { count.sum += count.parts.Current; return; }
            link.Overrides = count.sum;
            Stop(link);
            count.done?.Invoke();
        }
    }
}
