// ModelReimport.cs — models reimported after their sidecar or import settings changed, as a job: one
// model's import a step, so the editor draws between two and Cancel stops before the next. Unity's import
// of one model cannot be split: that step holds the editor for as long as the import runs.

using System;
using System.Collections.Generic;
using UnityEditor;

namespace SashaRX.UnityMeshLab
{
    internal static class ModelReimport
    {
        /// <summary>
        /// Reimports <paramref name="paths"/> one a step, after <paramref name="before"/> (on the main thread, in the
        /// job's first step: the sidecars deleted, the importer set up). <paramref name="after"/> runs when the job is
        /// over, Cancelled or failed too (the models not reached keep their old import). False when another job holds
        /// the editor: nothing has run then, and the reason is logged. <paramref name="each"/>, when given, runs in each
        /// model's own step just before its import (its sidecar deleted): a Cancel then leaves every model not reached
        /// as it was, sidecar and import alike.
        /// </summary>
        internal static bool Start(string title, IReadOnlyList<string> paths, Action before, Action<UiJobOutcome> after,
            Action<string> each = null)
        {
            string busy = UiJob.BusyReason;
            if (busy != null)
            {
                UvtLog.Warn($"[{title}] not started: {busy}");
                return false;
            }
            IEnumerator<float> Steps()
            {
                before?.Invoke();
                yield return 0f;
                for (int i = 0; i < paths.Count; i++)
                {
                    UvProgress.SetPhase($"Reimporting {System.IO.Path.GetFileName(paths[i])} ({i + 1}/{paths.Count})", (float)i / paths.Count);
                    each?.Invoke(paths[i]);
                    AssetDatabase.ImportAsset(paths[i], ImportAssetOptions.ForceUpdate);
                    yield return (i + 1f) / paths.Count;
                }
            }
            var job = new UiJob(title).InSlices("Reimporting", Steps).Then((outcome, error) => after?.Invoke(outcome));
            if (job.Start()) return true;
            UvtLog.Warn($"[{title}] not started: {UiJob.BusyReason ?? "another operation holds the editor"}");
            return false;
        }
    }
}
