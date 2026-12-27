// ModelReimport.cs — models reimported after their sidecar or import settings changed, as a job: the models
// imported together, in one pass of the asset database (StartAssetEditing .. StopAssetEditing), which with
// Parallel Import on imports them side by side in Unity's import workers (one alone in the editor itself, see
// ModelImportPass). Unity's import cannot be split: that step holds the editor for as long as the pass runs, and a
// Cancel waits for its end.

using System;
using System.Collections.Generic;
using UnityEditor;

namespace SashaRX.MeshLab
{
    internal static class ModelReimport
    {
        /// <summary>
        /// Reimports <paramref name="paths"/> together in one step, after <paramref name="before"/> (on the main thread, in
        /// the job's first step: the sidecars deleted, the importer set up). <paramref name="after"/> runs when the job is
        /// over, Cancelled or failed too (a Cancel before the import leaves every model with its old import). False when
        /// another job holds the editor: nothing has run then, and the reason is logged. <paramref name="each"/>, when
        /// given, runs for every model in the import's own step, before the pass (its sidecar deleted): a Cancel before
        /// that step leaves every model as it was, sidecar and import alike.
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
                UvProgress.SetPhase(paths.Count == 1 ? $"Reimporting {System.IO.Path.GetFileName(paths[0])}" : $"Reimporting {paths.Count} models together", 0f);
                yield return 0f;
                // Each model's own work first, outside the pass: a sidecar deleted there is gone before any import reads it.
                // A model's work that fails stops the rest, and the models reached (that one too) are still imported: none
                // is left with its sidecar gone and its old import.
                var reached = new List<string>(paths.Count);
                Exception stepFailed = null;
                try
                {
                    foreach (string path in paths)
                    {
                        reached.Add(path);
                        each?.Invoke(path);
                    }
                }
                catch (Exception error) { stepFailed = error; }
                // The model's own failure is the job's error; an import failure after it is logged by the pass.
                try { ImportTogether(title, reached); }
                finally { if (stepFailed != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(stepFailed).Throw(); }
                yield return 1f;
            }
            var job = new UiJob(title).InSlices("Reimporting", Steps).Then((outcome, error) => after?.Invoke(outcome));
            if (job.Start()) return true;
            UvtLog.Warn($"[{title}] not started: {UiJob.BusyReason ?? "another operation holds the editor"}");
            return false;
        }

        // The models imported in one pass; one model's failed import is its own, the others are still imported, and the
        // first failure is thrown after the pass.
        internal static void ImportTogether(string title, List<string> paths)
        {
            Exception first = null;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            ModelImportPass.Run(paths.Count == 1 ? "Unity's import of the model" : $"Unity's import of {paths.Count} models", paths.Count, () =>
            {
                foreach (string path in paths)
                {
                    try { AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate); }
                    catch (Exception error)
                    {
                        UvtLog.Error($"[{title}] '{path}' failed to import: {error.Message}");
                        first ??= error;
                    }
                }
            });
            if (paths.Count > 1) UvtLog.Info(FormattableString.Invariant($"[{title}] {paths.Count} models imported together in {clock.Elapsed.TotalSeconds:F2} s."));
            if (first != null) throw new InvalidOperationException($"[{title}] a model failed to import: {first.Message}", first);
        }
    }
}
