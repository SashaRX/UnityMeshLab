// EditTargetOverrideCount.cs — the overrides of the shown instance counted after the window's frame, one
// PrefabUtility call an editor tick (EditTargetChain.OverrideCounts): on a large instance each call takes up to
// ~100 ms, and the chain is read again after every change of the scene's objects, so counting them inside a
// frame held the window for 200 ms and more. The Target fold shows the instance without its number meanwhile.
// A single call cannot be split, and on an instance of a few thousand objects (a level) one call held the editor
// for seconds behind Unity's "Hold on" dialog, again after every edit and every import that read the chain again.
// Such an instance is not counted: one with more than ObjectLimit objects is never started, and one whose call
// took over StepLimitSeconds is stopped there and not counted again while the editor runs. The number is only
// words in the Target fold; nothing else reads it.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using UnityEditor;
using UnityEngine;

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

        /// <summary>Instances with more objects than this are not counted (tests set it lower).</summary>
        internal static int ObjectLimit { get; set; } = 1000;

        /// <summary>A PrefabUtility call longer than this leaves the instance uncounted from then on (tests set it lower).</summary>
        internal static double StepLimitSeconds { get; set; } = UiJob.StepBudgetSeconds;

        // The instance roots whose count held the editor over StepLimitSeconds: never counted again while the editor
        // runs, so the reads of the chain after each edit and import do not hold it once more.
        static readonly HashSet<int> tooSlow = new HashSet<int>();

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
            if (tooSlow.Contains(link.Root.GetInstanceID()) || MoreObjectsThan(link.Root.transform, ObjectLimit))
            {
                link.Overrides = EditTargetLink.TooLarge;
                return;
            }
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

        /// <summary>Tests: the instances found too slow to count are counted again.</summary>
        internal static void ForgetTooSlow() => tooSlow.Clear();

        /// <summary>Whether <paramref name="root"/> with everything under it is more than <paramref name="limit"/> objects; stops at the limit.</summary>
        internal static bool MoreObjectsThan(Transform root, int limit)
        {
            int seen = 0;
            var open = new Stack<Transform>();
            open.Push(root);
            while (open.Count > 0)
            {
                var transform = open.Pop();
                if (++seen > limit) return true;
                for (int i = 0; i < transform.childCount; i++) open.Push(transform.GetChild(i));
            }
            return false;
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
            var watch = Stopwatch.StartNew();
            try { more = count.parts.MoveNext(); }
            catch (Exception ex)
            {
                UvtLog.Warn("[Mesh Lab] The overrides of '" + link.Name + "' could not be counted: " + ex.Message);
                // Not counted again for this link: a later read of the chain would only fail and warn once more.
                link.Overrides = EditTargetLink.CountFailed;
                Stop(link);
                return;
            }
            if (watch.Elapsed.TotalSeconds > StepLimitSeconds)
            {
                UvtLog.Info($"[Mesh Lab] The overrides of '{link.Name}' are not counted: one count took {watch.Elapsed.TotalMilliseconds:0} ms, and it would hold the editor again after every edit.");
                tooSlow.Add(link.Root.GetInstanceID());
                link.Overrides = EditTargetLink.TooLarge;
                Stop(link);
                count.done?.Invoke();
                return;
            }
            if (more) { count.sum += count.parts.Current; return; }
            link.Overrides = count.sum;
            Stop(link);
            count.done?.Invoke();
        }
    }
}
