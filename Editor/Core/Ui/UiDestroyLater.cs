// UiDestroyLater.cs — objects of the editor's own (preview clones, cached display meshes) destroyed a few ms an
// editor tick instead of all at once: a level's thousands took 100–800 ms in one DestroyImmediate loop, a frame of
// the window or a step held for all of it. What is handed here is out of use already (no filter, renderer or cache
// holds it); before the scripts reload the rest goes at once, so nothing is left behind.

using System.Collections.Generic;
using System.Diagnostics;
using UnityEditor;
using Object = UnityEngine.Object;

namespace SashaRX.UnityMeshLab
{
    internal static class UiDestroyLater
    {
        /// <summary>The share of an editor tick the destroying takes.</summary>
        internal const double StepSeconds = 0.008;

        static readonly List<Object> pending = new List<Object>();

        /// <summary>Objects waiting to be destroyed.</summary>
        internal static int Pending => pending.Count;

        /// <summary><paramref name="obj"/> is destroyed in the ticks after this one; nothing happens for null.</summary>
        internal static void Destroy(Object obj)
        {
            if (obj == null) return;
            if (pending.Count == 0) Hooks(true);
            pending.Add(obj);
        }

        /// <summary>Everything waiting is destroyed now (before a reload, tests).</summary>
        internal static void DestroyAll() => Step(long.MaxValue);

        static void Tick() => Step(Stopwatch.GetTimestamp() + (long)(StepSeconds * Stopwatch.Frequency));

        static void Step(long until)
        {
            while (pending.Count > 0 && Stopwatch.GetTimestamp() < until)
            {
                int last = pending.Count - 1;
                var obj = pending[last];
                pending.RemoveAt(last);
                if (obj != null) Object.DestroyImmediate(obj);
            }
            if (pending.Count == 0) Hooks(false);
        }

        static void Hooks(bool on)
        {
            EditorApplication.update -= Tick;
            AssemblyReloadEvents.beforeAssemblyReload -= DestroyAll;
            EditorApplication.quitting -= DestroyAll;
            if (!on) return;
            EditorApplication.update += Tick;
            AssemblyReloadEvents.beforeAssemblyReload += DestroyAll;
            EditorApplication.quitting += DestroyAll;
        }
    }
}
