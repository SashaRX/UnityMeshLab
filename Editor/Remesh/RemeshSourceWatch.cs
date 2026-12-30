using System;
using System.Collections.Generic;
using System.Diagnostics;
using UnityEditor;
using UnityEngine;

namespace SashaRX.MeshLab
{
    /// <summary>
    /// Whether the model a result was made from is still as it was read, for a window that asks at every repaint: the
    /// model's state (<see cref="RemeshPipeline.SourceStateSteps"/>) is read a few renderers an editor tick, after a change
    /// that may touch it and every few seconds while it is asked for, since a script's change is told by nobody.
    /// Main thread.
    /// </summary>
    internal sealed class RemeshSourceWatch
    {
        const double LookEverySeconds = 2;

        readonly UiPreviewScheduler.Work ticks;
        readonly Action changed;
        GameObject root;
        bool lod0Only, lookAgain;
        string captured, state, reading;
        IEnumerator<bool> steps;
        double readAt;

        /// <param name="changed">Called when a reading found another state than the one before it.</param>
        internal RemeshSourceWatch(Action changed)
        {
            this.changed = changed;
            ticks = new UiPreviewScheduler.Work(ReadSome);
        }

        internal bool IsReading => lookAgain || steps != null;

        /// <summary>The state the model was last found in; null until it was read once since the capture. Cheap to call while drawing.</summary>
        /// <param name="capturedState">The state the result was made from; null without one, and then nothing is watched.</param>
        internal string StateOf(GameObject model, bool lod0, string capturedState)
        {
            if (!model || capturedState == null) { Clear(); return null; }
            if (model != root || lod0 != lod0Only || !ReferenceEquals(capturedState, captured))
            {
                Clear();
                root = model; lod0Only = lod0; captured = capturedState;
                LookAgain();
            }
            else if (!IsReading && EditorApplication.timeSinceStartup - readAt >= LookEverySeconds) LookAgain();
            return state;
        }

        /// <summary>Something in the scenes changed. The state last found stands until the model is read again.</summary>
        internal void LookAgain()
        {
            if (captured == null) return;
            lookAgain = true;
            ticks.Schedule();
        }

        internal void Clear()
        {
            ticks.Cancel();
            StopSteps();
            root = null; captured = state = null; lookAgain = false;
        }

        void StopSteps()
        {
            steps?.Dispose();
            steps = null;
            readAt = EditorApplication.timeSinceStartup;
        }

        UiPreviewScheduler.Result ReadSome(long until)
        {
            // An import under way has only a part of the meshes.
            if (EditorApplication.isCompiling || EditorApplication.isUpdating) return UiPreviewScheduler.Result.Wait;
            if (steps == null)
            {
                if (!lookAgain) return UiPreviewScheduler.Result.Done;
                lookAgain = false;
                steps = RemeshPipeline.SourceStateSteps(root, lod0Only, found => reading = found).GetEnumerator();
            }
            bool more = false, read = false;
            try
            {
                do more = steps.MoveNext(); while (more && Stopwatch.GetTimestamp() < until);
                read = true;
            }
            finally { if (!read) StopSteps(); }   // the scheduler names the error in the log; the next look tries again
            if (more) return UiPreviewScheduler.Result.Continue;
            StopSteps();
            if (state != reading)
            {
                state = reading;
                changed();
            }
            return lookAgain ? UiPreviewScheduler.Result.Continue : UiPreviewScheduler.Result.Done;
        }
    }
}
