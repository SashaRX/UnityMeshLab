// PrepareMaking.cs — what the steps that make something of a model share (LOD, UV2, Collision: seconds a model): when
// the making is left to a job, and how its steps are gone through, the step told of a stop. What it says is each step's own.

using System;
using System.Collections.Generic;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static class PrepareMaking
    {
        /// <summary>
        /// Whether a step applied in one call makes nothing and only says where to run it: in the editor that call would hold
        /// it all the while. Nothing draws in batch mode, and a making given to the step (<paramref name="given"/>, a test's)
        /// is not that work.
        /// </summary>
        internal static bool NeedsAJob(Delegate given) => given == null && !Application.isBatchMode;

        /// <summary>
        /// The steps of <paramref name="making"/>, each a frame of the editor's when <paramref name="sliced"/>, else all in the
        /// call that asks for the first. <paramref name="stopped"/> is told when they do not come to their end: an error, of the
        /// call that starts them too, or the steps disposed on the way (Cancel).
        /// </summary>
        internal static IEnumerator<float> Steps(Func<IEnumerator<float>> making, bool sliced, Action stopped)
        {
            bool over = false;
            try
            {
                using (var steps = making())
                    while (steps.MoveNext())
                        if (sliced) yield return steps.Current;
                over = true;
            }
            finally
            {
                if (!over) stopped();
            }
        }
    }
}
