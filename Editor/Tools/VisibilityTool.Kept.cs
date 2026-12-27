// VisibilityTool.Kept.cs — the Visibility tab's last result over a reload of the scripts, Play Mode, a closed window and a
// restart: kept for the open scenes after every run (VisibilityKeptResult) and shown again when the tab opens over them with
// nothing to show. A result taken back is marked with its time, and as out of date unless the scenes were watched all along
// and nothing that matters changed. Writing and reading go a few ms a step from the editor's update, the file on a worker;
// the scripts reload only once a result is written: a run of minutes ends more often than not with a reload waiting for it.

using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace SashaRX.MeshLab
{
    internal sealed partial class VisibilityTool
    {
        // The writing or reading in flight, a step at a time; a step below 0 waits for its worker until the next update.
        IEnumerator<float> keeping;
        const float NextUpdate = -1f;
        const double KeepSliceSeconds = .004;
        // What is in flight writes: the scripts' reload waits for it (reloadHeld), up to this long, and what is left of it is
        // then written before the reload, up to that long.
        bool keepingWrites, reloadHeld;
        double reloadHeldUntil;
        const double HoldReloadSeconds = 60.0, FinishSeconds = 1.0;
        // The open scenes the result shown is kept for (VisibilityKeptResult.OpenScenes; null: it is not, one was never saved),
        // when it was calculated, and whether it was taken back from disk.
        string resultScenes;
        DateTime resultTime;
        bool resultKept;
        // The loaded scenes the result shown was calculated in, and those of the run in flight (VisibilityKeptResult.Loaded).
        string resultLoaded, runLoaded;
        // Scenes were opened or closed during a run or a job of the tab: looked at once it is over.
        bool scenesWaiting;
        const string OtherScenes = "other scenes are open", OtherScenesWere = "other scenes were open for a while";
        // The loaded scenes the user was last told of as other ones than the result's.
        string toldLoaded;
        // Scenes open beside the result's own are all that puts it out of date: with them closed again it is what it was.
        bool othersOnly;
        // Play Mode is on and a result of these scenes waits on disk: its objects are found again once Play Mode is over.
        bool keptForLater;

        /// <summary>Keeps the result shown for the scenes open now; one of a scene never saved, or of Play Mode, cannot be.</summary>
        void Keep(DateTime when)
        {
            resultTime = when;
            resultScenes = EditorApplication.isPlaying ? null : VisibilityKeptResult.OpenScenes();
            if (resultScenes == null) return;
            var kept = new VisibilityKeptResult.Kept
            {
                when = Stamp(when), scenes = resultScenes, places = resultScene.ground.Length, settings = resultSettings,
            };
            if (runDetails != null) kept.notes.Add(runDetails);
            kept.notes.AddRange(resultScene.notes);
            kept.warnings.AddRange(resultScene.warnings);
            // One taken back whose age is not known does not become a result of now by being saved again.
            VisibilityKeptResult.Fresh(kept, stale ? staleWhy ?? "" : null);
            InSteps(Keeping(kept, results), writes: true);
        }

        static string Stamp(DateTime when) => when.ToUniversalTime().ToString("o");

        static IEnumerator<float> Keeping(VisibilityKeptResult.Kept kept, List<VisibilityResult> all)
        {
            string loaded = VisibilityKeptResult.Loaded();
            var gather = VisibilityKeptResult.Gather(all, kept);
            while (gather.MoveNext()) yield return gather.Current;
            // A scene closed meanwhile took objects of the result with it: what is left is no result of these scenes, and must
            // not take the place of the one kept for them.
            if (!VisibilityKeptResult.StillLoaded(loaded) || kept.rows.Count == 0 && all.Count > 0)
            {
                UvtLog.Info("[Visibility] The result was not kept: its scenes were closed before it was written.");
                yield break;
            }
            string folder = VisibilityKeptResult.Folder;
            using (var write = UiJob.Wait("Keeping the Visibility result", _ => { VisibilityKeptResult.Write(folder, kept); return true; }, _ => { }, NextUpdate))
                while (write.MoveNext()) yield return write.Current;
        }

        // The scenes open now are other ones than before, or there again after Play Mode or a reload: a result whose objects
        // are gone goes, and the one kept for these scenes comes back.
        void ScenesChanged()
        {
            keptForLater = false;
            // Asked for before the window closed.
            if (!watching) return;
            if (Running)
            {
                // The run goes on with the scenes it read. It gives a result of those, whatever is open when it ends.
                if (Calculating && VisibilityKeptResult.Loaded() != runLoaded) runStaleWhy ??= OtherScenes;
                if (scenesWaiting) return;
                scenesWaiting = true;
                WhenIdle(ScenesSettled);
                return;
            }
            string scenes = VisibilityKeptResult.OpenScenes();
            if (results != null)
            {
                if (!Gone())
                {
                    MarkOtherScenes();
                    return;
                }
                Drop();
            }
            if (scenes == null || !VisibilityKeptResult.Exists(VisibilityKeptResult.Folder, scenes)) return;
            keptForLater = EditorApplication.isPlayingOrWillChangePlaymode;
            if (!keptForLater) InSteps(TakingBack(scenes), writes: false);
        }

        // Said once for each set of scenes: a result the user took all the same is not asked about again for the same ones each
        // time the tab is shown.
        void MarkOtherScenes()
        {
            string loaded = VisibilityKeptResult.Loaded();
            if (loaded == resultLoaded)
            {
                OthersClosed();
                return;
            }
            if (loaded == toldLoaded) return;
            bool only = (!stale || othersOnly) && VisibilityKeptResult.StillLoaded(resultLoaded);
            MarkStale(OtherScenes);
            othersOnly = only;
            if (staleWhy == OtherScenes) toldLoaded = loaded;
        }

        // The scenes the result was calculated in are open alone again. It holds as before when nothing else changed: they were
        // watched all along (OnSceneChanged), so the kept one is known to be current too.
        void OthersClosed()
        {
            if (staleWhy != OtherScenes) return;
            Repaint();
            if (!othersOnly)
            {
                staleWhy = OtherScenesWere;
                return;
            }
            stale = useStale = othersOnly = false;
            staleWhy = toldLoaded = null;
            if (resultScenes != null) VisibilityKeptResult.Fresh(new VisibilityKeptResult.Kept { when = Stamp(resultTime), scenes = resultScenes });
        }

        // A run or a job of the tab is over: the scenes opened or closed meanwhile are looked at now.
        void ScenesSettled()
        {
            if (!scenesWaiting || Running) return;
            scenesWaiting = false;
            Later(ScenesChanged);
        }

        void OnPlayMode(PlayModeStateChange change)
        {
            // With domain reload disabled the window can stay open across the transition.
            if (change == PlayModeStateChange.EnteredEditMode || change == PlayModeStateChange.EnteredPlayMode)
            {
                Later(ScenesChanged);
                return;
            }
            if (!Calculating || runSettings?.render != true) return;
            if (task == null) CancelJob();
            else CancelOwnWork();
            DropRender();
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
            VisibilitySceneChanges.ForgetMade();
            Take(all, scene, kept.settings);
            resultLoaded = VisibilityKeptResult.Loaded();
            resultScenes = scenes;
            resultTime = kept.Time;
            resultKept = true;
            if (change != null) MarkStale(change);
            SetStatus(ResultWords(), false);
        }

        // One at a time: a new result replaces one still being written, whose file it would overwrite.
        void InSteps(IEnumerator<float> steps, bool writes)
        {
            StopKeeping();
            keeping = steps;
            keepingWrites = writes;
            if (writes)
            {
                EditorApplication.LockReloadAssemblies();
                reloadHeld = true;
                reloadHeldUntil = EditorApplication.timeSinceStartup + HoldReloadSeconds;
                FinishBeforeTheEnd(true);
            }
            Updates(KeepStep, true);
        }

        // Whatever is in flight ends here, written, given up or failed, and the reload it held goes with it.
        void StopKeeping()
        {
            Updates(KeepStep, false);
            FinishBeforeTheEnd(false);
            var steps = keeping;
            keeping = null;
            keepingWrites = false;
            try { steps?.Dispose(); }
            finally { LetReload(); }
        }

        void LetReload()
        {
            if (!reloadHeld) return;
            reloadHeld = false;
            EditorApplication.UnlockReloadAssemblies();
        }

        // What ends the tab with a result half written: a reload that did not wait (Play Mode, or a write that took longer
        // than the reload is held for) and the editor closing.
        void FinishBeforeTheEnd(bool on)
        {
            AssemblyReloadEvents.beforeAssemblyReload -= FinishKeeping;
            EditorApplication.quitting -= FinishKeeping;
            if (!on) return;
            AssemblyReloadEvents.beforeAssemblyReload += FinishKeeping;
            EditorApplication.quitting += FinishKeeping;
        }

        // The rest of the writing now, as far as it gets in the time: the tab does not come back to it.
        void FinishKeeping()
        {
            double until = EditorApplication.timeSinceStartup + FinishSeconds;
            while (keeping != null && EditorApplication.timeSinceStartup < until) KeepStep();
            StopKeeping();
        }

        void KeepStep()
        {
            double until = EditorApplication.timeSinceStartup + KeepSliceSeconds;
            if (reloadHeld && until > reloadHeldUntil) LetReload();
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
