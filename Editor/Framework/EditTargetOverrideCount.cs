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
        static EditTargetLink counting;
        static IEnumerator<int> parts;
        static int sum;
        static Action counted;

        /// <summary>The link whose overrides are being counted now; null when none.</summary>
        internal static EditTargetLink Counting => counting;

        /// <summary>
        /// Counts <paramref name="link"/>'s overrides in the ticks after this one, then sets them on it and calls
        /// <paramref name="done"/>. A count already running is dropped: one link is counted at a time.
        /// </summary>
        internal static void Start(EditTargetLink link, Action done)
        {
            Stop();
            if (link == null || link.Overrides != EditTargetLink.NotCounted || link.Root == null) return;
            counting = link;
            parts = EditTargetChain.OverrideCounts(link.Root).GetEnumerator();
            sum = 0;
            counted = done;
            Ticks(true);
        }

        /// <summary>The count in flight is dropped: its chain was forgotten.</summary>
        internal static void Stop()
        {
            Ticks(false);
            parts?.Dispose();
            parts = null;
            counting = null;
            counted = null;
        }

        /// <summary>Tests: every part counted now, as the ticks would.</summary>
        internal static void RunToEnd()
        {
            while (counting != null) Step();
        }

        static void Ticks(bool on)
        {
            EditorApplication.update -= Step;
            if (on) EditorApplication.update += Step;
        }

        static void Step()
        {
            var link = counting;
            if (link == null || link.Root == null) { Stop(); return; }
            bool more;
            try { more = parts.MoveNext(); }
            catch (Exception ex)
            {
                UvtLog.Warn("[Mesh Lab] The overrides of '" + link.Name + "' could not be counted: " + ex.Message);
                Stop();
                return;
            }
            if (more) { sum += parts.Current; return; }
            link.Overrides = sum;
            var done = counted;
            Stop();
            done?.Invoke();
        }
    }
}
