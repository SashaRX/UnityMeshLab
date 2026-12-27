// VisibilityPlacePreview.cs — the places a run would take for the Visibility tab's settings, kept up to date while the
// settings change, so the tab shows them in the Scene view before a run. Where the player walks is read on the main thread
// (it may build a NavMesh from the colliders) once a setting it depends on has stopped changing; the places are laid out
// on a worker (VisibilityPlaces) each time a place setting changes. A change in the scenes marks the walking out of date
// and the tab offers to read it again: a NavMesh build is too slow to follow every edit. The read is a job (UiJob), so it
// stands in the window's strip and its Cancel works like any other; it runs in short main-thread steps
// (VisibilityScene.WalkingRead), its plain-data work on a worker. A walking read is kept (VisibilityWalkingCache) and taken
// again instead of a read while the scenes it was read from stand as they were.

using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;

namespace SashaRX.MeshLab
{
    internal sealed class VisibilityPlacePreview
    {
        // Seconds a walking setting stays unchanged before the walking is read for it (typing a door word, a height).
        const double Settle = .5;
        // Seconds a place setting stays unchanged before the places are laid out again; a layout under way for older
        // settings is cancelled.
        const double LayoutSettle = .2;

        // The walking read last, and its places for the place settings of LayoutKey.
        public VisibilityWalking Walking { get; private set; }
        public VisibilityPlaces.Layout Layout { get; private set; }
        // Why there is no walking or no layout (null: none of that).
        public string Error { get; private set; }
        // The scenes changed since the walking was read: it is still shown, and read again on Refresh.
        // Also when what is kept was dropped since the walking was taken (an asset its colliders are made of imported, a
        // scene opened or closed): VisibilityWalkingCache.Generation moved on.
        public bool Outdated
        {
            get => outdated || (Walking != null && walkGeneration != VisibilityWalkingCache.Generation);
            private set => outdated = value;
        }
        bool outdated;
        // VisibilityWalkingCache.Generation the walking shown was read or taken under.
        int walkGeneration;
        // The last read found no walking: a change in the scenes may give one.
        public bool Failed => Walking == null && failedWalkKey != null;
        // A layout is being made for settings other than the shown one's, or the walking is being read.
        public bool Busy => placing != null || reading != null;

        int walkStamp;
        string layoutKey, failedWalkKey, pendingWalkKey, pendingLayoutKey;
        double settleAt, layoutAt;
        Task<VisibilityPlaces.Layout> placing;
        string placingKey;
        CancellationTokenSource placingCancel;
        // The job reading the walking, and its answer once it has ended (taken by the next step).
        UiJob reading;
        int readStamp;
        bool readEnded;

        /// <summary>
        /// Advances the preview for the settings, from the editor update; true when the layout or the error changed.
        /// </summary>
        public bool Step(VisibilitySettings settings)
        {
            // Project Settings changed what stops the player: what was read under the old rules is read again.
            if (VisibilityWalkingCache.RulesChanged() && (Walking != null || reading != null || loading != null)) Refresh();
            bool collected = Collect();
            bool taken = TakeRead();
            bool changed = collected || taken;
            if (reading != null) return changed;
            string walkKey = VisibilityWalking.Key(settings);
            if (!Outdated && (Walking == null || Walking.key != walkKey) && failedWalkKey != walkKey)
            {
                double now = EditorApplication.timeSinceStartup;
                if (pendingWalkKey != walkKey)
                {
                    pendingWalkKey = walkKey;
                    // The first read (the tab opened, places turned on) does not wait.
                    settleAt = Walking == null && Error == null ? now : now + Settle;
                }
                if (now < settleAt) return changed;
                // Kept from an earlier read (this session, or on disk for the scenes as they stand): taken, not read again.
                if (TakeKept(walkKey, out bool waiting)) return true;
                if (waiting) return changed;
                // Read on the next step, with the strip taken by another job; its answer comes with a later one.
                bool started = Read(settings, walkKey);
                return started || changed;
            }
            if (Walking != null) Relay(settings);
            return changed;
        }

        // Lays the places out again once the place settings have settled, cancelling a layout made for older ones.
        void Relay(VisibilitySettings settings)
        {
            string key = LayoutKey(settings);
            if (key == layoutKey || (placing != null && key == placingKey)) return;
            double now = EditorApplication.timeSinceStartup;
            if (key != pendingLayoutKey)
            {
                pendingLayoutKey = key;
                layoutAt = now + LayoutSettle;
                return;
            }
            if (now < layoutAt) return;
            if (placing != null)
            {
                placingCancel?.Cancel();
                return;
            }
            Lay(settings, key);
        }

        /// <summary>The walking a run with these settings can take instead of reading it again (null: read it).</summary>
        public VisibilityWalking Current(VisibilitySettings settings) =>
            Walking != null && !Outdated && Walking.key == VisibilityWalking.Key(settings) ? Walking : null;

        /// <summary>The layout shown is the one of these settings.</summary>
        public bool Shows(VisibilitySettings settings) => Layout != null && Current(settings) != null && layoutKey == LayoutKey(settings);

        // A read is under way (its job holds the strip): the scenes it reads can change between its steps.
        public bool Reading => reading != null;

        public void SceneChanged()
        {
            if (Walking != null) Outdated = true;
            failedWalkKey = null;
            // A read under way may have taken what changed already: its answer is dropped and the walking read again.
            if (reading != null)
            {
                readStamp++;
                reading.Cancel();
            }
        }

        /// <summary>Reads the walking again on the next step.</summary>
        public void Refresh()
        {
            // A read under way was for the scene as it was: its answer is dropped.
            readStamp++;
            reading?.Cancel();
            Outdated = false;
            Walking = null;
            Error = null;
            failedWalkKey = pendingWalkKey = pendingLayoutKey = null;
            layoutKey = null;
            loading = null;
            loadingKey = loadedKey = null;
        }

        /// <summary>
        /// Ends what is under way (the window closes): nobody takes its answer, and nobody watches the scenes a read goes
        /// through, so what it gives is not kept.
        /// </summary>
        public void Stop()
        {
            readStamp++;
            reading?.Cancel();
            placingCancel?.Cancel();
            loading = null;
        }

        // A load of a kept walking from disk under way, for this key.
        Task<VisibilityWalking> loading;
        string loadingKey, loadedKey;
        // VisibilityWalkingCache.Generation when the load started: a change since gives the scenes as they were.
        int loadingGeneration;

        // Takes the walking kept for the key: true when it is shown now; waiting while it is being read from disk.
        bool TakeKept(string walkKey, out bool waiting)
        {
            waiting = false;
            var kept = VisibilityWalkingCache.Find(walkKey);
            if (kept == null && loading != null && loadingKey == walkKey)
            {
                if (!loading.IsCompleted) { waiting = true; return false; }
                kept = loading.Status == TaskStatus.RanToCompletion ? loading.Result : null;
                loading = null;
                loadedKey = walkKey;
                // Kept for the scenes as they were before a change since the load began: read from the scenes instead.
                if (!VisibilityWalkingCache.Adopt(kept, loadingGeneration)) kept = null;
            }
            else if (kept == null && loadedKey != walkKey)
            {
                // Looked for on disk once per key: what is not there is read from the scenes.
                loadingGeneration = VisibilityWalkingCache.Generation;
                loading = VisibilityWalkingCache.Load(walkKey);
                loadingKey = walkKey;
                if (loading != null) { waiting = true; return false; }
                loadedKey = walkKey;
            }
            if (kept == null) return false;
            Walking = kept;
            walkGeneration = VisibilityWalkingCache.Generation;
            Error = null;
            failedWalkKey = pendingWalkKey = null;
            walkStamp++;
            layoutKey = null;
            return true;
        }

        /// <summary>Reads the walking again from the scenes, past what is kept for these settings.</summary>
        public void ReadAgain(VisibilitySettings settings)
        {
            VisibilityWalkingCache.Forget(VisibilityWalking.Key(settings));
            Refresh();
        }

        // Starts the job that reads the walking (the strip shows it a frame before the editor waits for the call); false
        // while another job holds the strip: the read waits for it.
        bool Read(VisibilitySettings settings, string walkKey)
        {
            if (UiJob.BusyReason != null) return false;
            var copy = settings.Clone();
            int stamp = ++readStamp;
            int generation = VisibilityWalkingCache.Generation;
            VisibilityWalking walking = null;
            string error = null;
            var read = new VisibilityScene.WalkingRead(copy, inSteps: true);
            var job = new UiJob("Visibility places").InSlices("Reading where the player walks", read.Run,
                VisibilityScene.WalkingRead.SliceSeconds, () => read.Doing);
            job.Then((outcome, failure) =>
            {
                if (ReferenceEquals(reading, job)) reading = null;
                // A read given up, or one for the scenes as they were (Refresh, a scene change), gives nothing.
                if (stamp != readStamp) return;
                pendingWalkKey = null;
                walking = outcome == UiJobOutcome.Done ? read.Walking : null;
                error = read.Error;
                if (outcome == UiJobOutcome.Cancelled)
                {
                    walking = null;
                    error = "Cancelled: change a setting or press Read Again to read the places again.";
                }
                else if (outcome == UiJobOutcome.Failed)
                {
                    walking = null;
                    error = failure?.Message ?? "Reading the places failed.";
                }
                // A scene opened or closed during the read: read again for the scenes as they are, with no Refresh.
                if (read.ScenesChanged)
                {
                    walking = null;
                    Walking = null;
                    Layout = null;
                    Error = error;
                    failedWalkKey = null;
                    readEnded = true;
                    return;
                }
                Walking = walking;
                // Read under the generation it started in: a drop since (an asset imported) shows it as out of date.
                walkGeneration = generation;
                Error = error;
                failedWalkKey = walking == null ? walkKey : null;
                // Kept only when nothing was dropped while it was read.
                if (generation == VisibilityWalkingCache.Generation) VisibilityWalkingCache.Put(walking);
                walkStamp++;
                layoutKey = null;
                if (walking == null) Layout = null;
                readEnded = true;
            });
            reading = job;
            if (job.Start()) return true;
            reading = null;
            return false;
        }

        // A read's answer arrived since the last step: true once, so the tab shows it.
        bool TakeRead()
        {
            if (!readEnded) return false;
            readEnded = false;
            return true;
        }

        void Lay(VisibilitySettings settings, string key)
        {
            var walking = Walking;
            var copy = settings.Clone();
            placingKey = key;
            placingCancel = new CancellationTokenSource();
            var token = placingCancel.Token;
            placing = Task.Run(() => VisibilityPlaces.Place(walking.vertices, walking.indices, copy, token), token);
        }

        // Takes a finished layout; true when the shown one changed.
        bool Collect()
        {
            if (placing == null || !placing.IsCompleted) return false;
            var done = placing;
            placing = null;
            placingCancel?.Dispose();
            placingCancel = null;
            if (done.IsCanceled) return false;
            layoutKey = placingKey;
            if (done.IsFaulted)
            {
                Layout = null;
                Error = done.Exception?.GetBaseException().Message;
                return true;
            }
            Layout = done.Result;
            Error = Layout == null ? VisibilityPlaces.TooManyWords : null;
            return true;
        }

        string LayoutKey(VisibilitySettings s) => string.Join("|", walkStamp.ToString(CultureInfo.InvariantCulture),
            s.viewpointSpacing.ToString("R", CultureInfo.InvariantCulture), s.denserAtEdges,
            s.edgeSpacing.ToString("R", CultureInfo.InvariantCulture), s.maxViewpoints.ToString(CultureInfo.InvariantCulture));
    }
}
