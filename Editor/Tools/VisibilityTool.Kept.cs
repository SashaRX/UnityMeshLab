// VisibilityTool.Kept.cs — the Visibility tab's last result over a reload of the scripts, Play Mode, a closed window and a
// restart: kept for the open scenes after every run (VisibilityKeptResult) and shown again when the tab opens over them with
// nothing to show. A result taken back is marked with its time, and as out of date unless the scenes were watched all along
// and nothing that matters changed. Writing and reading go a few ms a step from the editor's update, the file on a worker.

using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal sealed partial class VisibilityTool
    {
        // The writing or reading in flight, a step at a time; a step below 0 waits for its worker until the next update.
        IEnumerator<float> keeping;
        const float NextUpdate = -1f;
        const double KeepSliceSeconds = .004;
        // The open scenes the result shown was calculated in (VisibilityKeptResult.OpenScenes; null: one was never saved),
        // when, and whether it was taken back from disk.
        string resultScenes;
        DateTime resultTime;
        bool resultKept;
        // Play Mode is on and a result of these scenes waits on disk: its objects are found again once Play Mode is over.
        bool keptForLater;

        /// <summary>Keeps the result shown for the scenes open now; one of a scene never saved, or of Play Mode, cannot be.</summary>
        void Keep(DateTime when)
        {
            resultTime = when;
            resultKept = false;
            resultScenes = EditorApplication.isPlaying ? null : VisibilityKeptResult.OpenScenes();
            if (resultScenes == null) return;
            var kept = new VisibilityKeptResult.Kept
            {
                when = when.ToUniversalTime().ToString("o"), scenes = resultScenes, places = resultScene.ground.Length, settings = resultSettings,
            };
            if (runDetails != null) kept.notes.Add(runDetails);
            kept.notes.AddRange(resultScene.notes);
            kept.warnings.AddRange(resultScene.warnings);
            VisibilityKeptResult.Fresh(kept);
            if (stale) VisibilityKeptResult.Changed(staleWhy);
            InSteps(Keeping(kept, results));
        }

        static IEnumerator<float> Keeping(VisibilityKeptResult.Kept kept, List<VisibilityResult> all)
        {
            var gather = VisibilityKeptResult.Gather(all, kept);
            while (gather.MoveNext()) yield return gather.Current;
            string folder = VisibilityKeptResult.Folder;
            using (var write = UiJob.Wait("Keeping the Visibility result", _ => { VisibilityKeptResult.Write(folder, kept); return true; }, _ => { }, NextUpdate))
                while (write.MoveNext()) yield return write.Current;
        }

        // The scenes open now are other ones than before, or there again after Play Mode or a reload: a result whose objects
        // are gone goes, and the one kept for these scenes comes back.
        void ScenesChanged()
        {
            keptForLater = false;
            if (Running) return;
            string scenes = VisibilityKeptResult.OpenScenes();
            if (results != null)
            {
                if (!Gone())
                {
                    if (scenes != resultScenes && resultScenes != null) MarkStale("other scenes are open");
                    return;
                }
                Drop();
            }
            if (scenes == null || !VisibilityKeptResult.Exists(VisibilityKeptResult.Folder, scenes)) return;
            keptForLater = EditorApplication.isPlayingOrWillChangePlaymode;
            if (!keptForLater) InSteps(TakingBack(scenes));
        }

        void OnPlayMode(PlayModeStateChange change)
        {
            if (change == PlayModeStateChange.EnteredEditMode || change == PlayModeStateChange.EnteredPlayMode) Later(ScenesChanged);
        }

        // Whether every object of the result is gone: its scene was closed, or Play Mode loaded it anew.
        bool Gone() => !results.Exists(r => r.target.gameObject != null);

        void Drop()
        {
            Take(null, null, null);
            runDetails = null;
            status = "";
            statusIsError = false;
        }

        IEnumerator<float> TakingBack(string scenes)
        {
            VisibilityKeptResult.Kept kept = null;
            string folder = VisibilityKeptResult.Folder;
            using (var read = UiJob.Wait("Reading the kept Visibility result", _ => VisibilityKeptResult.Read(folder, scenes), found => kept = found, NextUpdate))
                while (read.MoveNext()) yield return read.Current;
            // A run, a result of one or other scenes meanwhile: those stand.
            if (kept == null || results != null || Running || VisibilityKeptResult.OpenScenes() != scenes) yield break;
            string change = VisibilityKeptResult.ChangeSince(kept);
            var all = VisibilityKeptResult.Results(kept);
            if (all.Count == 0) yield break;
            var scene = new VisibilityScene { readRenderers = null, readMaterials = null };
            scene.notes.AddRange(kept.notes);
            scene.warnings.AddRange(kept.warnings);
            runDetails = null;
            Take(all, scene, kept.settings);
            resultScenes = scenes;
            resultTime = kept.Time;
            resultKept = true;
            if (change != null) MarkStale(change);
            SetStatus(ResultWords(), false);
        }

        // One at a time: a new result replaces one still being written, whose file it would overwrite.
        void InSteps(IEnumerator<float> steps)
        {
            StopKeeping();
            keeping = steps;
            Updates(KeepStep, true);
        }

        void StopKeeping()
        {
            Updates(KeepStep, false);
            keeping?.Dispose();
            keeping = null;
        }

        void KeepStep()
        {
            double until = EditorApplication.timeSinceStartup + KeepSliceSeconds;
            try
            {
                do
                {
                    if (keeping == null || !keeping.MoveNext())
                    {
                        StopKeeping();
                        return;
                    }
                }
                while (keeping.Current >= 0f && EditorApplication.timeSinceStartup < until);
            }
            catch (Exception error)
            {
                StopKeeping();
                UvtLog.Warn("[Visibility] The result could not be kept or read back: " + error.Message);
            }
        }

        // How long the list is there, when it matters: a result of a scene never saved goes with the next script compile.
        string KeptWords()
        {
            if (resultKept) return $"Calculated {When(resultTime)}, kept on this computer.";
            return resultScenes != null ? null
                : EditorApplication.isPlaying ? "This list is of Play Mode and goes when it is over."
                : "This list goes when scripts compile, Play Mode starts or the window closes: save the scene and it is kept, or press Export.";
        }

        static string When(DateTime time) => time.Date == DateTime.Today ? $"today at {time:HH:mm}" : $"on {time:d MMM yyyy} at {time:HH:mm}";
    }
}
