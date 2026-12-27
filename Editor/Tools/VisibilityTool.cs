// VisibilityTool.cs — the Visibility tab: which objects of the open scenes the player never sees from anywhere they can
// stand. The places come from the baked NavMesh, the eyes over them; each object (a LODGroup, a part of one whose first LOD
// holds meshes of several names, or a renderer) is judged as a whole by points on its surface and straight lines to the eyes (VisibilityAnalysis), on a worker so the editor stays
// usable. The list, filtered by state, name, seen share, triangles, size and distance, selects and frames the objects; the
// Scene view paints them in their state's colour and boxes them. What is done with those never seen is in
// VisibilityTool.Actions.cs, what keeps a result over a reload of the scripts in VisibilityTool.Kept.cs, the record of what
// was turned off in VisibilityTurnedOff.cs. Nothing in the scene changes until a button there is pressed.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;

namespace SashaRX.MeshLab
{
    [MeshLabTool("visibility", MeshLabLibraries.Geometry)]
    internal sealed partial class VisibilityTool : MeshLabTab, IUvToolFullWindow, IUvToolWindowPreferences
    {
        // The section the tab's state was kept under before the tab moved to MeshLabTab.
        const string Section = "Visibility";
        const int SceneBoxLimit = 4000;
        // The list's columns: the state in words, the share seen, the triangles, the row's two buttons.
        // Narrow enough for a row to fit the pane beside the settings in an 800 px window.
        const float StateColumn = 104f, ShareColumn = 48f, CountColumn = 52f, RowActionsColumn = 2f * UiTheme.RowButtonWidth + 8f;
        // The list's columns by their titles: what the list is ordered by is kept under them.
        const string StateTitle = "State", ObjectTitle = "Object", SeenTitle = "Seen", TrisTitle = "Tris";

        [Serializable]
        sealed class State
        {
            public VisibilitySettings settings = new VisibilitySettings();
            // The project's player as the settings last knew it: while they are of it, they follow Project Settings.
            public VisibilityPlayer followed = new VisibilityPlayer();
            public bool showHidden = true, showMostly = true, showVisible, showTooFar = true;
            // The settings' folds: what blocks the view (where the box starts for who had it open), Fine-tuning.
            public bool showBlockers, showTuning;
            // The objects turned off go on casting their shadows.
            public bool keepShadows;
            public bool showInScene = true, showEyes;
            // The places that saw the selected object, marked in the Scene view.
            public bool showSeenFrom = true;
            public string filter = "";
            // The column the list is ordered by; none: the hidden first, then by the share seen.
            public UiSort sort;
            // How the listed objects are painted in the Scene view: off, their own colour over their meshes, or through walls
            // (the default: a never-seen object is behind a wall or under a floor, so a fill that walls hide shows nothing).
            public PaintMode paint = PaintMode.XRay;
            // The list's filter beyond states and name: seen share, triangles, size (largest side), nearest eye that saw it,
            // under the ground only. A 0 upper bound is no limit.
            public bool showFilter;
            public float minSeen, maxSeen = 100f;
            public int minTriangles;
            public float minSize, maxSize, maxNearest;
            public bool underGroundOnly;
            // The pane shows what the tab turned off (VisibilityTurnedOff.cs) in place of the result, and its list's order.
            public bool showTurnedOff;
            public UiSort turnedOffSort;
        }

        // Stored as its number in the preferences: keep the order.
        enum PaintMode { Off, Solid, XRay }
        static readonly GUIContent SceneViewLabel = new GUIContent("Scene view", "How the listed objects show in the Scene view.");
        static readonly GUIContent[] PaintLabels =
        {
            new GUIContent("No fill", "The listed objects' meshes are not painted."),
            new GUIContent("Fill", "The listed objects' meshes painted in their state's colour where the camera sees them. A never-seen " +
                "object is usually behind a wall or under a floor, so this often shows it only once the camera is near it (one in the " +
                "open but past the view distance from every place shows from anywhere)."),
            new GUIContent("X-ray", "Fill through walls: the listed objects' meshes painted in their state's colour over everything, walls " +
                "and floors included, so hidden objects show from anywhere. A renderer turned off is not painted."),
        };
        static readonly GUIContent BoxesLabel = new GUIContent("Boxes", "A wire box in the state's colour around each listed object, drawn through walls.");
        // One switch, in the settings and over the result: one name and one explanation.
        static readonly GUIContent PlacesLabel = new GUIContent("Show places", "Draws in the Scene view where the player is tried: a line from each place on " +
            "the floor up to eye height, for the settings as they are. Yellow: at walls, corners, doorways and ledges, where places stand closer. Blue: in the open.");
        static readonly GUIContent SeenFromLabel = new GUIContent("Who sees it", "Select a listed object (in the list or the Hierarchy): " +
            "the places that saw it are marked in the Scene view, with lines to it. These are the places found, not every one: the search " +
            "for a part of an object stops at the first place that sees it.");
        const int SeenFromLimit = 2000;
        const int PaintLimit = 6000;
        // Released with the posed meshes when the tab goes away or scripts reload (HideAndDontSave is never unloaded).
        Material paintMaterial;
        // A skinned renderer's posed mesh for the paint, baked once as the analysis did (its sharedMesh is the bind pose).
        readonly Dictionary<SkinnedMeshRenderer, Mesh> paintPosed = new Dictionary<SkinnedMeshRenderer, Mesh>();

        readonly State state = MeshLabWindowPreferences.Load<State>(Section);

        // The places a run would take for the settings as they are, drawn while Places is on and no run is in flight.
        readonly VisibilityPlacePreview preview = new VisibilityPlacePreview();
        // The preview's lines as drawn (places at the edges, in the open) and what they were made from.
        VisibilityPlaces.Layout drawnLayout;
        float drawnEye = -1f;
        Vector3[] edgeLines, openLines;

        // The run in flight.
        Task<List<VisibilityResult>> task;
        CancellationTokenSource cancel;
        VisibilityProgress progress;
        VisibilityScene running;
        VisibilitySettings runSettings;
        readonly Stopwatch clock = new Stopwatch();
        bool reloadLocked;
        // The worker's wait for the rendered views (VisibilityAnalysis.Run's render), answered from Poll on the main thread.
        readonly object renderLock = new object();
        TaskCompletionSource<VisibilitySeen> renderReply;
        Vector3[] renderEyes;
        VisibilityPieces renderPieces;
        VisibilityRaster raster;
        // When the last slice of rendering ended, in the run's clock (below 0: none yet): the next one takes a part of the
        // time the editor spent on its own frame since.
        double renderedAt = -1;
        // The result no longer describes the scene (a change since its capture): it lists, but turns nothing off, unless the
        // user took it as good enough (useStale). staleWhy: what changed, in the words after "since this result".
        bool stale, useStale;
        string staleWhy;
        // Renderers the tab turned on or off, with what else of theirs bears on the view (materials, shadow mode) as it was:
        // a change of theirs that leaves that alone is the tab's own toggle or its Undo and does not make the result stale.
        readonly Dictionary<int, string> ownToggles = new Dictionary<int, string>();
        double lastRepaint;

        // The last result.
        List<VisibilityResult> results;
        VisibilityScene resultScene;
        VisibilitySettings resultSettings;
        Vector3[] eyeLines;
        // Every result by its object, to find the selection's; built when first asked for after a run. A LODGroup and a
        // renderer on its root that is in no LOD are two results of one object, and a LODGroup's parts are each its root's as
        // well as their own mesh's: the first listed counts, and the row clicked (picked) wins while it is listed.
        // listedSet: the listed ones, rebuilt with the list.
        Dictionary<GameObject, List<VisibilityResult>> byObject;
        readonly HashSet<VisibilityResult> listedSet = new HashSet<VisibilityResult>();
        VisibilityResult picked;
        // What DrawSeenFrom draws for seenFor, built once per selection or result: the places' lines up to the eyes, the lines
        // to the object, the eyes, and how many places.
        VisibilityResult seenFor;
        Vector3[] seenUp, seenTo, seenEyes;
        int seenPlaces;
        readonly List<VisibilityResult> listed = new List<VisibilityResult>();
        bool listDirty = true;
        int hiddenCount, mostlyCount, visibleCount, tooFarCount, underCount;
        // Something the run judged is marked static: an object that is not may move, and its row says so.
        bool anyStatic;
        // The run in numbers (places, time, rays), for the fold of what it took into account.
        string runDetails;
        string status = "";
        bool statusIsError;
        Vector2 scroll;
        float listViewHeight = 300f;

        public override string ToolName => "Visibility";
        public override string ToolId => "visibility";
        public override int ToolOrder => 65;
        protected override string PreferencesSection => Section;

        protected override void OnActivated()
        {
            SceneChanges(OnSceneChanged, true);
            Imports(OnGeometryImported, true);
            watching = true;
            VisibilityKeptResult.WatchedByTab(results != null);
            SelectionChanges(OnSelectionChanged, true);
            // The tab's own renderer switches are no change to the scenes the kept places were read from.
            VisibilityWalkingCache.OwnToggles = ownToggles;
            AssemblyReloadEvents.beforeAssemblyReload -= DropPaint;
            AssemblyReloadEvents.beforeAssemblyReload += DropPaint;
            Updates(PreviewStep, true);
            TurnedOffEvents(this, true);
            RefreshTurnedOff();
            // After a reload of the scripts, Play Mode or a restart: the last result of the open scenes.
            ScenesChanged();
            SceneView.RepaintAll();
        }

        // A run goes on behind the next tab, and the scene stays watched while the tab is away: a run that ends then gives a
        // result as good as one seen through, and a result kept is stale only when the scene did change. What goes is what
        // showing the tab needs: the selection's watch, the place preview, the paint in the Scene view.
        protected override void OnDeactivating()
        {
            SelectionChanges(OnSelectionChanged, false);
            Updates(PreviewStep, false);
            // The walking stays: the scenes are still watched while the tab is away (a change marks it out of date), and
            // what was read is kept (VisibilityWalkingCache), so coming back reads nothing again.
            AssemblyReloadEvents.beforeAssemblyReload -= DropPaint;
            DropPaint();
            SaveWindowPreferences();
            SceneView.RepaintAll();
        }

        // The window closes: the run stops with it. Cancel only asks; Poll ends the run (and lets reloads go) once the worker
        // has actually stopped. The rendering goes at once: Play Mode reloads the scripts without waiting for the run, no
        // Poll comes after that, and nothing else would free the level's meshes.
        protected override void OnClosing()
        {
            if (Running) Cancel();
            DropRender();
            // The places' read is a job of its own, not the tab's: it would go on with no strip to cancel it from.
            preview.Stop();
            SceneChanges(OnSceneChanged, false);
            // What a cancelled run read by now may go out of date before the run is over, with nobody to tell it.
            walkingTouched = true;
            Imports(OnGeometryImported, false);
            watching = scenesWaiting = false;
            VisibilityKeptResult.WatchedByTab(false);
            TurnedOffEvents(this, false);
            // A result being written is written to its end, and lets the reload go there (StopKeeping).
            if (!keepingWrites) StopKeeping();
        }

        // Between the first showing of the tab and the window's closing: the scenes are watched, shown or not.
        bool watching;

        // The calculation is the tab's own work (the read before it is its job): both show on the tab while another is shown.
        protected override bool OwnWork => task != null;
        protected override float OwnWorkProgress => progress != null ? progress.Fraction : -1f;
        protected override string OwnWorkWords => task != null ? RunWords : null;
        protected override bool OwnWorkCancelling => task != null && cancel != null && cancel.IsCancellationRequested;

        // The run alone: a list may be being written meanwhile, the tab's job (StartAside), with a Cancel of its own.
        protected override void CancelOwnWork()
        {
            cancel?.Cancel();
            SetStatus("Cancelling…", false);
        }

        public void SaveWindowPreferences() => SavePreferences(state);

        // ── Run ──

        // A run in flight: the open scenes being read (the tab's job) or the calculation over them (task).
        bool Calculating => task != null || Busy && aside == null;

        // A run, or another job of the tab (StartAside).
        bool Running => task != null || Busy;

        // The open scenes are read as a job, the objects a few a frame, so the editor stays live; the calculation starts
        // when the read is over (Calculate).
        void Start()
        {
            if (!IsActive || Running) return;
            runSettings = state.settings.Clone();
            // The editor is live while the scenes are read: a change from here on makes the run's result stale.
            runStaleWhy = null;
            runLoaded = VisibilityKeptResult.Loaded();
            VisibilitySceneChanges.ForgetMade();
            needsRules = false;
            ownToggles.Clear();
            // Places read under player rules since changed in Project Settings are read again.
            if (VisibilityWalkingCache.RulesChanged(now: true)) preview.Refresh();
            string walkKey = VisibilityWalking.Key(runSettings);
            var walking = preview.Current(runSettings) ?? VisibilityWalkingCache.Find(walkKey);
            var reading = new VisibilityScene.Reading(runSettings, walking);
            int generation = VisibilityWalkingCache.Generation;
            walkingTouched = false;
            // Adaptive: in a heavy level the editor's own frames are long, and the steps take a larger part of each.
            var read = new UiJob(ToolName).InSlices("Reading the open scenes", reading.Objects, UiJob.SliceSeconds, null, adaptive: true);
            if (walking == null)
            {
                // Its file is read while the objects are.
                var kept = VisibilityWalkingCache.Load(walkKey);
                if (kept != null) read.InSlices("Looking for the places kept", () => reading.Kept(kept, generation));
                // In short main-thread steps, its plain-data work on a worker and a NavMesh built by Unity's asynchronous build.
                read.InSlices("Reading where the player walks", reading.WalkingSteps, VisibilityScene.WalkingRead.SliceSeconds,
                    () => reading.WalkingDoing, adaptive: true);
            }
            // The layout reads its token but gives no sign of life yet: no stall limit until it does.
            read.OnWorker("Laying out the places", worker => reading.Places(worker.Token), stallSeconds: 0)
                .Then((outcome, error) =>
                {
                    KeepWalking(reading.WalkingMade, generation);
                    Calculate(reading, outcome, error);
                });
            if (Run(read)) SetStatus("Reading the open scenes…", false);
            else
            {
                SetStatus(JobBlockedBy ?? "The read could not start.", true);
                OwnWorkCutShort();
            }
        }

        // Where the player walks was changed since the run in flight began to read it.
        bool walkingTouched;

        // Where the player walks, as the run read it, is kept for the next one, whatever came of this one. Not when the scenes
        // changed there meanwhile: the cache counts a change (Generation) only while it holds something the change can touch.
        void KeepWalking(VisibilityWalking read, int generation)
        {
            if (read == null || walkingTouched) return;
            if (VisibilityWalkingCache.RulesChanged(now: true)) preview.Refresh();
            if (generation == VisibilityWalkingCache.Generation) VisibilityWalkingCache.Put(read);
        }

        // The read is over, one way or another: the calculation starts over the scene it gave.
        void Calculate(VisibilityScene.Reading reading, UiJobOutcome outcome, Exception error)
        {
            if (outcome == UiJobOutcome.Cancelled)
            {
                SetStatus("Cancelled.", false);
                return;
            }
            // A stage that threw is in the log already (UiJob).
            var scene = outcome == UiJobOutcome.Done ? reading.Scene : null;
            if (scene == null)
            {
                SetStatus(outcome == UiJobOutcome.Failed ? error.Message : reading.Error, true);
                // The rules are no help while the module that reads the walking is off: the message says what to turn on.
                needsRules = reading.NoWalking && ProbeNavMeshCapture.Available;
                OwnWorkCutShort();
                return;
            }

            if (reading.WalkingMade == null)
                scene.notes.Add("Where the player walks was read before this run and kept: no change of the scenes since bears on it. Read Again, under Places, reads it anew.");
            running = scene;
            progress = new VisibilityProgress();
            cancel = new CancellationTokenSource();
            var token = cancel.Token;
            var settings = runSettings;
            var progressNow = progress;
            Func<Vector3[], CancellationToken, VisibilitySeen> render = null;
            if (settings.render)
            {
                // Asked here, before the worker splits the level's triangles for views that cannot be rendered.
                string why = VisibilityRaster.BlockedBy(scene);
                if (why == null) render = (eyes, stop) => RenderOnMainThread(scene, settings, eyes, stop);
                else NotRendered(scene, why);
            }
            EditorApplication.LockReloadAssemblies();
            reloadLocked = true;
            clock.Restart();
            task = Task.Run(() => VisibilityAnalysis.Run(scene, settings, progressNow, token, render), token);
            Updates(Poll, true);
            SetStatus($"Judging {UiNumber.Count(scene.targets.Count)} objects from {UiNumber.Count(scene.ground.Length)} places.", false);
        }

        // On the worker: splits the blocking triangles into the pieces the views are drawn in, hands them and the eyes to Poll
        // and waits for the views, or for the run to be cancelled. Null: rays for everything.
        VisibilitySeen RenderOnMainThread(VisibilityScene scene, VisibilitySettings settings, Vector3[] eyes, CancellationToken token)
        {
            VisibilityPieces pieces;
            try { pieces = VisibilityPieces.Of(scene, settings.maxDistance, token); }
            catch (Exception ex) when (!(ex is OperationCanceledException))
            {
                RenderFailed(scene, ex);
                return null;
            }
            var reply = new TaskCompletionSource<VisibilitySeen>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (renderLock) { renderEyes = eyes; renderPieces = pieces; renderReply = reply; }
            using (token.Register(() => reply.TrySetCanceled(token)))
                return reply.Task.GetAwaiter().GetResult();
        }

        static void NotRendered(VisibilityScene scene, string why) =>
            scene.warnings.Add($"The views could not be rendered on the GPU ({why}): the run was slower, its result is as good.");

        static void RenderFailed(VisibilityScene scene, Exception error)
        {
            UvtLog.Warn("[Visibility] Rendering the views failed, casting rays instead: " + error.Message);
            scene.warnings.Add("Rendering the views on the GPU failed (" + error.Message + "): the run was slower, its result is as good.");
        }

        // On the main thread: advances the rendering the worker waits for by one slice; a GPU that cannot do it answers null,
        // and the worker casts rays for everything.
        void StepRender()
        {
            TaskCompletionSource<VisibilitySeen> reply;
            Vector3[] eyes;
            VisibilityPieces pieces;
            lock (renderLock) { reply = renderReply; eyes = renderEyes; pieces = renderPieces; }
            if (reply == null) return;
            if (reply.Task.IsCompleted) { DropRender(); return; }
            try
            {
                using var held = UiHoldMeter.Measure("Visibility: rendering the views");
                if (raster == null)
                {
                    // In batch mode nothing draws the frames the answers would come with.
                    raster = VisibilityRaster.TryCreate(running, eyes, runSettings, progress, pieces, !Application.isBatchMode, out string why);
                    if (raster == null)
                    {
                        NotRendered(running, why);
                        reply.TrySetResult(null);
                        DropRender();
                        return;
                    }
                }
                double since = renderedAt < 0 ? -1 : clock.Elapsed.TotalSeconds - renderedAt;
                bool over = raster.Step(UiJob.AdaptiveSlice(UiJob.SliceSeconds, since));
                renderedAt = clock.Elapsed.TotalSeconds;
                if (!over) return;
                reply.TrySetResult(raster.Result());
                DropRender();
            }
            catch (Exception ex)
            {
                RenderFailed(running, ex);
                reply.TrySetResult(null);
                DropRender();
            }
        }

        void DropRender()
        {
            raster?.Dispose();
            raster = null;
            renderedAt = -1;
            lock (renderLock)
            {
                renderReply?.TrySetCanceled(CancellationToken.None);
                renderReply = null;
                renderEyes = null;
                renderPieces = null;
            }
        }

        void Cancel()
        {
            CancelJob();
            CancelOwnWork();
        }

        // What changed during the run: the result it gives is out of date from the start. Null: nothing that matters.
        string runStaleWhy;
        // The run found no place the player walks: the scene rules say who the player is, and the error offers them.
        bool needsRules;

        void OnSceneChanged(ref ObjectChangeEventStream stream)
        {
            // A result out of date is watched on while the user takes it as it is, and while only other scenes or a file, which
            // the level may not use, put it out of date: what changes next was not part of that.
            bool result = Running || results != null && (!stale || useStale || othersOnly || VisibilitySceneChanges.IsOfAFile(staleWhy));
            bool watched = result || (preview.Walking != null && !preview.Outdated) || preview.Failed || preview.Reading;
            if (!watched) return;
            if (Calculating && !walkingTouched) walkingTouched = VisibilityWalkingChanges.Touch(ref stream, ownToggles, null);
            // The places shown stand while the change does not touch where the player walks (a working mesh swapped in, a
            // light); a read under way has no region yet to tell by, and a failed one is tried again.
            if (preview.Reading || preview.Failed || preview.Walking == null
                || VisibilityWalkingChanges.Touch(ref stream, ownToggles, new[] { preview.Walking }))
            {
                preview.SceneChanged();
                Repaint();
            }
            string what = result ? VisibilitySceneChanges.First(ref stream, ReadOf()) : null;
            if (what != null) OutOfDate(what);
        }

        // A model or a prefab imported again gives the scenes other walls, and Unity tells of it as of no change in them.
        void OnGeometryImported(string what) => OutOfDate(what);

        // The result shown goes out of date; a run in flight gives one that is, too.
        void OutOfDate(string what)
        {
            if (results != null) MarkStale(what);
            if (Calculating && (runStaleWhy == null || VisibilitySceneChanges.Outranks(what, runStaleWhy))) runStaleWhy = what;
            Repaint();
        }

        // What the run in flight read, or else the one whose result is shown. While the scenes are still being read it is not known.
        VisibilitySceneChanges.Read ReadOf()
        {
            bool run = Calculating;
            var scene = run ? running : resultScene;
            return new VisibilitySceneChanges.Read
            {
                renderers = scene?.readRenderers, materials = scene?.readMaterials, objects = scene?.readObjects,
                settings = run ? runSettings : resultSettings, toggled = ownToggles, changedSince = !run && stale,
            };
        }

        // The first change is the one named: the result was good until it. One the user took all the same (useStale) was taken
        // as it was then: the next change is named, and asked about again. So is one made beside other scenes (othersOnly), and
        // one of the scene after a file's, which may be of no matter to it.
        void MarkStale(string what)
        {
            bool afterFile = what != OtherScenes && VisibilitySceneChanges.Outranks(what, staleWhy);
            if (stale && !useStale && !othersOnly && !afterFile) return;
            stale = true;
            useStale = othersOnly = false;
            staleWhy = what;
            if (!EditorApplication.isPlaying) VisibilityKeptResult.Changed(what);
        }

        static void SceneChanges(ObjectChangeEvents.ObjectChangeEventsHandler handler, bool on)
        {
            ObjectChangeEvents.changesPublished -= handler;
            if (on) ObjectChangeEvents.changesPublished += handler;
        }

        static void Imports(Action<string> handler, bool on)
        {
            VisibilityKeptResult.GeometryImported -= handler;
            if (on) VisibilityKeptResult.GeometryImported += handler;
        }

        // Selection.selectionChanged is a static delegate field, not an event: set from a static method.
        static void SelectionChanges(Action handler, bool on)
        {
            Selection.selectionChanged -= handler;
            if (on) Selection.selectionChanged += handler;
        }

        void Poll()
        {
            if (task == null) { Updates(Poll, false); return; }
            StepRender();
            if (!task.IsCompleted)
            {
                double now = EditorApplication.timeSinceStartup;
                if (now - lastRepaint > .2) { lastRepaint = now; Repaint(); }
                return;
            }
            // The run held the scripts' reload off; it is not let go before the result is being kept (Keep holds it from then).
            EditorApplication.LockReloadAssemblies();
            try { Finish(); }
            finally { EditorApplication.UnlockReloadAssemblies(); }
        }

        // The calculation is over: its result is shown and kept.
        void Finish()
        {
            var finished = task;
            var scene = running;
            long rays = progress.rays;
            int byRender = progress.byRender, trustedHidden = progress.trustedHidden;
            string timing = Timing(progress);
            EndRun();
            if (finished.IsCanceled || finished.IsFaulted) OwnWorkCutShort();
            if (finished.IsCanceled) { SetStatus("Cancelled.", false); return; }
            if (finished.IsFaulted)
            {
                var ex = finished.Exception?.GetBaseException();
                if (ex is OperationCanceledException) { SetStatus("Cancelled.", false); return; }
                UvtLog.Error("[Visibility] " + ex);
                SetStatus("The calculation failed: " + ex?.Message, true);
                return;
            }
            scene.ReleaseGeometry();
            Take(finished.Result, scene, runSettings);
            resultLoaded = runLoaded;
            resultTime = DateTime.Now;
            if (Gone())
            {
                Drop();
                OwnWorkCutShort();
                SetStatus("The scenes this was calculated in were closed before it was over: no result. Press Calculate for those open now.", true);
                // The result kept for the scenes open now, when there is one.
                Later(ScenesChanged);
                return;
            }
            if (runStaleWhy != null) MarkStale(runStaleWhy);
            MarkOtherScenes();
            int verified = byRender - trustedHidden;
            string rendered = (verified > 0 ? $", {UiNumber.Count(verified)} shown in no rendered view, verified from all eyes in reach" : "")
                + (trustedHidden > 0 ? $", {UiNumber.Count(trustedHidden)} shown in no rendered view, taken as hidden from their nearest eyes" : "");
            runDetails = $"{UiNumber.Count(results.Count)} objects judged from {UiNumber.Count(scene.ground.Length)} places in {UiNumber.Of(clock.Elapsed.TotalSeconds, "0.0")} s.";
            string message = ResultWords();
            UvtLog.Info($"[Visibility] {message} {runDetails} {UiNumber.Count(rays)} rays{rendered}. {timing}");
            SetStatus(message, false);
            // Kept for the scenes open now, which are to be the ones it is of: their own kept result stands.
            if (VisibilityKeptResult.Loaded() == resultLoaded) Keep(resultTime);
        }

        // A result to show, from a run or as kept on disk.
        void Take(List<VisibilityResult> found, VisibilityScene scene, VisibilitySettings settings)
        {
            DropPosed();
            results = found;
            resultScene = scene;
            resultSettings = settings;
            stale = useStale = othersOnly = false;
            staleWhy = null;
            resultScenes = resultLoaded = toldLoaded = null;
            resultKept = false;
            // With none to watch for here, the one kept on disk is watched without the tab (VisibilityKeptResult).
            VisibilityKeptResult.WatchedByTab(watching && found != null);
            // What the player partly sees is asked for anew with each result.
            alsoMostly = false;
            eyeLines = null;
            byObject = null;
            listedSet.Clear();
            picked = null;
            seenFor = null;
            listDirty = true;
            Count();
            SceneView.RepaintAll();
        }

        // What the run found, for the line under Calculate: the user waited for this.
        string ResultWords()
        {
            string words = $"{UiNumber.Count(hiddenCount)} never seen";
            if (underCount > 0) words += $" ({UiNumber.Count(underCount)} of them under the ground)";
            words += $", {UiNumber.Count(mostlyCount)} mostly hidden, {UiNumber.Count(visibleCount)} visible";
            return words + (tooFarCount > 0 ? $", {UiNumber.Count(tooFarCount)} too far to tell." : ".");
        }

        // Where a run's time went, for the log: rendering, rays, the rays that proved objects hidden, the recent blockers' share.
        static string Timing(VisibilityProgress p) =>
            $"Rendering {UiNumber.Of(p.renderSeconds, "0.0")} s, rays {UiNumber.Of(p.castSeconds, "0.0")} s {RaysRanIn(p)}; {UiNumber.Of(Percent(p.hiddenRays, p.rays), "0")}% of the rays " +
            $"proved objects never seen, {UiNumber.Of(Percent(p.blockerHits, p.rays), "0")}% were answered by a recent blocker.";

        static string RaysRanIn(VisibilityProgress p)
        {
            if (p.rays == 0) return "(no rays)";
            if (p.nativeOn) return "in the fast library";
            if (!p.burstOn) return "in C# (no Burst)";
            if (p.burstObjects == 0) return "in Burst's managed copy (not compiled)";
            return p.burstManaged == 0 ? "in Burst" : $"in Burst ({p.burstManaged} objects in its managed copy)";
        }

        static double Percent(long part, long whole) => whole > 0 ? 100.0 * part / whole : 0.0;

        void EndRun()
        {
            Updates(Poll, false);
            DropRender();
            if (reloadLocked) { EditorApplication.UnlockReloadAssemblies(); reloadLocked = false; }
            cancel?.Dispose();
            cancel = null;
            task = null;
            running = null;
            clock.Stop();
            ScenesSettled();
            Repaint();
        }

        // The place preview, from the editor update while the tab is shown: it follows the settings while Places is on and no
        // run is in flight.
        void PreviewStep()
        {
            if (!IsActive || !state.showEyes || Running) return;
            if (!preview.Step(state.settings)) return;
            Repaint();
            SceneView.RepaintAll();
        }

        // The editor's update and delayed calls are static: the tab joins and leaves them here, never twice.
        static void Updates(EditorApplication.CallbackFunction step, bool on)
        {
            EditorApplication.update -= step;
            if (on) EditorApplication.update += step;
        }

        void SetStatus(string text, bool error)
        {
            status = text ?? "";
            statusIsError = error;
            Repaint();
        }

        void Count()
        {
            hiddenCount = mostlyCount = visibleCount = tooFarCount = underCount = 0;
            anyStatic = false;
            if (results == null) return;
            foreach (var r in results)
            {
                anyStatic |= r.target.isStatic;
                if (r.NeverSeen) { hiddenCount++; if (r.underGround) underCount++; }
                else if (r.state == VisibilityState.Hidden) tooFarCount++;
                else if (r.state == VisibilityState.MostlyHidden) mostlyCount++;
                else visibleCount++;
            }
        }

        // ── Window ──

        // ── Layout: the settings in a column on the left, the result on the right; a narrow window stacks them (UiColumns). ──

        const string CalculateTooltip = "Reads the open scenes and tries every object from every place the player can stand. It can take minutes on a " +
            "large level: the editor stays usable, but moving, adding or changing objects meanwhile puts the result out of date. Nothing in the scene changes.";
        static readonly GUIContent AboutLabel = new GUIContent("Finds the objects a walking player never sees from eye height. Cameras elsewhere " +
            "(third person, top down, cutscenes, vehicles) are not tried.",
            "Open every scene that stands in the level together in the game first. An object is seen when a straight line from its surface " +
            "reaches the player's eye over a place the player can stand on. Glass and open doors do not block the view, and foliage and fences let it " +
            "through their holes, so a mistake leans to \"visible\".");
        Vector2 settingsScroll;

        public void OnDrawWindowContent() => UiColumns.Draw("Visibility.Columns", ref settingsScroll, DrawSettingsColumn, DrawResultPane);

        // Top to bottom: what the tab does, the settings, Calculate, the run's state and notes.
        void DrawSettingsColumn()
        {
            GUILayout.Label(AboutLabel, EditorStyles.wordWrappedMiniLabel);
            var s = state.settings;
            if (Event.current.type == EventType.Layout && !Running) state.followed = VisibilityPlayer.Follow(s, state.followed);
            using (new EditorGUI.DisabledScope(Running))
            {
                Box("Visibility.Player", "Player", VisibilitySettings.Part.Player, () => VisibilityPlayerFields.Summary(s), () =>
                {
                    VisibilityPlayerFields.Draw(s);
                    DrawProjectPlayer(s);
                });
                Box("Visibility.Places", "Places", VisibilitySettings.Part.Places, () => PlacesSummary(s), () => DrawPlaces(s));
                Box("Visibility.Objects", "Objects", VisibilitySettings.Part.Objects, () => ObjectsSummary(s), () => DrawObjects(s));
                Box("Visibility.Blockers", "What blocks the view", VisibilitySettings.Part.Blockers, () => BlockersSummary(s), () => DrawBlockers(s), state.showBlockers);
                DrawTuning(s);
            }
            UiSection.Gap();
            DrawRun();
        }

        void Box(string key, string title, VisibilitySettings.Part part, Func<string> summary, Action body, bool open = true) =>
            UiSection.FoldBox(key, title, summary, body, state.settings.IsDefault(part), () => state.settings.Reset(part), open);

        void DrawResultPane()
        {
            if (DrawPaneChoice()) return;
            if (results != null)
            {
                DrawResults();
                return;
            }
            if (Calculating)
            {
                UiEmptyState.Draw("Calculating…", "The list appears here when the run is over. The editor stays usable, but moving, adding or changing " +
                    "objects meanwhile puts the result out of date.");
                return;
            }
            if (keptForLater)
            {
                UiEmptyState.Draw("Play Mode is on", "The last result of these scenes is back here when it is over.");
                return;
            }
            UiEmptyState.Draw("No result yet", "Open every scene of the level that stands together in the game, set the Player in the settings, then press Calculate." +
                (state.showEyes ? " The lines in the Scene view are the places it tries." : " Show places, under Places, draws the places it tries."));
        }

        // Whose numbers these are: the project's, or a try on this computer that one press makes the project's.
        static void DrawProjectPlayer(VisibilitySettings s)
        {
            bool own = !s.IsDefault(VisibilitySettings.Part.Player);
            UiStatus.Note(own ? "Other numbers than the project's player has: on this computer only. Defaults puts the project's back." :
                "The project's player, the same for the whole team.");
            if (UiActions.Row("Set for the Project", "Makes these numbers the project's player, in Project Settings > Mesh Lab > Player. Commit ProjectSettings/MeshLabSettings.asset, " +
                    "and whoever has typed no numbers of their own works with them too.", UiTheme.RowWideButtonWidth, blockedBy: own ? null : "These are the project's numbers already."))
            {
                MeshLabProjectSettings.Instance.visibilityPlayer = VisibilityPlayer.Of(s);
                MeshLabProjectSettings.SaveAndTell();
            }
        }

        // Where the player stands: the places, shown live in the Scene view.
        void DrawPlaces(VisibilitySettings s)
        {
            s.denserAtEdges = UiFields.Check("Denser at edges",
                "What the player sees changes fastest by walls, corners, doorways and ledges, and barely in the open. On: places stand closer " +
                "there and further apart in the open, so a run finds the same with fewer of them. Off: the same spacing everywhere, slower.", s.denserAtEdges);
            if (s.denserAtEdges)
                UiFields.NumberRow("Spacing, m", "How far apart the places stand. Edges: at walls, corners, doorways and ledges. Open: the most, away from " +
                    "them. Smaller finds small gaps to look through and takes longer; larger is faster and can call an object never seen that shows through one.", () =>
                {
                    s.edgeSpacing = Mathf.Max(.25f, UiFields.Number("Edges", s.edgeSpacing));
                    s.viewpointSpacing = Mathf.Max(.25f, UiFields.Number("Open", s.viewpointSpacing));
                    s.edgeSpacing = Mathf.Min(s.edgeSpacing, s.viewpointSpacing);
                });
            else
                s.viewpointSpacing = Mathf.Max(.25f, UiFields.Float("Spacing, m",
                    "How far apart the places stand. Smaller finds small gaps to look through and takes longer; larger is faster and can call an object never seen that shows through one.", s.viewpointSpacing));
            s.walkIntoRooms = UiFields.Check("Walk into rooms",
                "The level's NavMesh often stops at a building's door. On: the rooms behind it are walked too, found from the level's colliders with the " +
                "doors open, where they join what the player walks. Off: only the level's own NavMesh, and what stands in a room it leaves out can be " +
                "called never seen.", s.walkIntoRooms);
            bool show = UiFields.Check(PlacesLabel.text, PlacesLabel.tooltip, state.showEyes);
            if (show != state.showEyes) { state.showEyes = show; SceneView.RepaintAll(); }
            DrawPlaceCount(s);
        }

        // How many places these settings give, or why there are none, and the button that reads them anew.
        void DrawPlaceCount(VisibilitySettings s)
        {
            if (!state.showEyes) { DrawWalkingKept(s); return; }
            bool old = preview.Outdated;
            string text = PlaceCount(s);
            using (new EditorGUILayout.HorizontalScope())
            {
                if (preview.Error != null) UiStatus.Line(UiState.Error, text);
                else if (old) UiStatus.Line(UiState.Stale, "The scene changed: " + text);
                else UiStatus.Note(text);
                if ((old || preview.Failed || (preview.Walking != null && !preview.Busy)) && UiActions.Row("Read Again",
                        "Reads from the open scenes again where the player walks. Needed only when a change there does not show in the lines.",
                        UiTheme.RowWideButtonWidth))
                {
                    if (old || preview.Failed) preview.Refresh();
                    else preview.ReadAgain(s);
                    Updates(PreviewStep, true);
                }
            }
            if (preview.Failed && preview.Error != null && ProbeNavMeshCapture.Available) DrawSceneRules();
        }

        // Read on the layout pass: the event after it lays out the same.
        bool walkingKept;

        // With the places not shown: that a run takes where the player walks as read before, and the button against it.
        void DrawWalkingKept(VisibilitySettings s)
        {
            if (Event.current.type == EventType.Layout) walkingKept = VisibilityWalkingCache.Holds(VisibilityWalking.Key(s));
            if (!walkingKept) return;
            using (new EditorGUILayout.HorizontalScope())
            {
                UiStatus.Note("Where the player walks is kept from an earlier read.");
                if (UiActions.Row("Read Again", "The next Calculate reads from the open scenes again where the player walks. Needed only when a change there does not show in the result.",
                        UiTheme.RowWideButtonWidth))
                    preview.ReadAgain(s);
            }
        }

        string PlaceCount(VisibilitySettings s)
        {
            if (preview.Error != null) return preview.Error;
            var layout = preview.Layout;
            if (layout == null) return "Reading where the player walks…";
            bool current = preview.Shows(s) && !preview.Busy;
            string text = $"{(current ? "" : "≈ ")}{UiNumber.Count(layout.places.Length)} places, {VisibilityScene.PlaceSpacing(layout)}";
            return layout.widened ? text + "; further apart than set, to fit the Place limit" : text;
        }

        // Glass, doors and the player's layer are the project's, one set of rules for this tab and Light Probes.
        void DrawSceneRules()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.FlexibleSpace();
                if (UiActions.Row("Scene Rules…", "Opens Scene Rules in Project Settings > Mesh Lab, where the project says what is glass, which components make a door and on " +
                        "which layer the player stands. Shared with the Light Probes tab.", UiTheme.LabelWidth))
                    Later(() => MeshLabProjectSettingsPage.Open(MeshLabProjectSettingsPage.SceneRules));
            }
        }

        static void DrawObjects(VisibilitySettings s)
        {
            s.layers = UiFields.Layers("Layers", "Objects on these layers are judged and block the view. Objects on other layers are left out as if they were not there.", s.layers);
            s.staticOnly = UiFields.Check("Static only", "On: only objects marked static are judged, those that never move; the others still block the view. Off: " +
                "things that move (lifts, vehicles, characters) are judged where they stand now, and one that waits out of sight counts as never seen: its row says (moves?).", s.staticOnly);
            s.lodParts = UiFields.Check("Parts of a LOD Group", "A LOD Group whose first LOD holds meshes of several names (Fence_LOD0, " +
                "Fence_Front_LOD0, Fence_Back_LOD0) is judged a part per name: a back panel nobody sees gets its own row, with its meshes " +
                "of the same name in the later LODs. Off: a LOD Group is one object, seen when any of its meshes is.", s.lodParts);
            s.mostlyHiddenShare = UiFields.Slider("Mostly hidden under, %",
                "An object the player sees less of its surface than this is listed as mostly hidden. A wall seen from one side is at about 50%.", s.mostlyHiddenShare * 100f, 0f, 100f) / 100f;
        }

        // The folds' headers while closed: what is set inside, so a fold can stay shut.
        string PlacesSummary(VisibilitySettings s)
        {
            var on = new List<string>
            {
                s.denserAtEdges ? $"{UiNumber.Of(s.edgeSpacing, "0.##")}–{UiNumber.Of(s.viewpointSpacing, "0.##")} m" : $"grid {UiNumber.Of(s.viewpointSpacing, "0.##")} m"
            };
            if (s.walkIntoRooms) on.Add("rooms");
            var layout = preview.Layout;
            if (state.showEyes && layout != null && preview.Error == null)
                on.Add($"{(preview.Shows(s) && !preview.Busy ? "" : "≈ ")}{UiNumber.Count(layout.places.Length)} places");
            else if (state.showEyes && preview.Busy) on.Add("reading…");
            return string.Join(", ", on);
        }

        static string ObjectsSummary(VisibilitySettings s)
        {
            string text = $"{LayerNames(s.layers)}; mostly hidden under {UiNumber.Of(s.mostlyHiddenShare * 100f, "0.#")}%";
            if (s.staticOnly) text += "; static only";
            return s.lodParts ? text : text + "; LOD Groups whole";
        }

        static string LayerNames(int mask)
        {
            if (mask == 0) return "no layers";
            if (mask == ~0) return "every layer";
            var names = new List<string>();
            for (int i = 0; i < 32; i++)
                if ((mask & (1 << i)) != 0)
                    names.Add(string.IsNullOrEmpty(LayerMask.LayerToName(i)) ? i.ToString() : LayerMask.LayerToName(i));
            return string.Join(", ", names);
        }

        // The blockers' fold header: what is on, so the fold can stay shut.
        internal static string BlockersSummary(VisibilitySettings s)
        {
            var not = new List<string> { s.glassClear ? "glass" : "transparent materials" };
            if (s.doorsOpen) not.Add("doors");
            if (!s.cutoutOccludes) not.Add("foliage and fences");
            if (!s.terrainOccludes) not.Add("terrain");
            return "all but " + string.Join(", ", not);
        }

        void DrawBlockers(VisibilitySettings s)
        {
            s.cutoutOccludes = UiFields.Check("Cutout blocks the view",
                "On: materials with holes cut by their texture's alpha (foliage, fences, grates) block the view but through the holes. Off: they never " +
                "block it, and more objects count as visible. A material is taken as cutout when its alpha clipping is on.", s.cutoutOccludes);
            s.terrainOccludes = UiFields.Check("Terrain blocks the view", "On: what stands behind a hill is hidden by it. Off: the player sees through the terrain.", s.terrainOccludes);
            s.glassClear = UiFields.Check("Glass does not block",
                "On: the player sees through windows: materials the scene rules name as glass (Scene Rules… below) and materials set up as " +
                "transparent. Off: only transparent materials let the view through.", s.glassClear);
            s.doorsOpen = UiFields.Check("Doors are open",
                "On: a door blocks neither the view nor the way: an object whose name, or a parent's, has a word starting with a door word below, " +
                "or one with a door component of the scene rules (Scene Rules… below). The door itself is still judged. Off: doors are walls.", s.doorsOpen);
            if (s.doorsOpen)
                s.doorWords = UiFields.Words("Door words", "What a door's name starts a word with. Comma separated, case ignored: \"door\" takes Door_01, Doors, DoorLeft, not Indoor.", s.doorWords);
            DrawSceneRules();
        }

        // Fine-tuning: what rarely changes, folded, with Defaults when anything differs.
        void DrawTuning(VisibilitySettings s)
        {
            var d = new VisibilitySettings();
            bool isDefault = s.maxViewpoints == d.maxViewpoints && s.samplesPerObject == d.samplesPerObject && s.backFaces == d.backFaces
                && s.render == d.render && s.renderSize == d.renderSize && s.trustViews == d.trustViews;
            void Reset()
            {
                s.maxViewpoints = d.maxViewpoints;
                s.samplesPerObject = d.samplesPerObject;
                s.backFaces = d.backFaces;
                s.render = d.render;
                s.renderSize = d.renderSize;
                s.trustViews = d.trustViews;
            }
            if (!UiSection.Tuning(ref state.showTuning, isDefault, Reset)) return;
            UiSection.Draw(null, () =>
            {
                s.maxViewpoints = Mathf.Max(100, UiFields.Int("Place limit", "The most places a run tries. A level that gives more gets them further apart until they fit, and the result says so.", s.maxViewpoints));
                s.samplesPerObject = Mathf.Clamp(UiFields.Int("Points per object",
                    "How many spots of each object's surface are looked at. More catches a small visible corner of a large object, slower.", s.samplesPerObject), 1, 512);
                s.backFaces = UiFields.Check("Every object from both sides", "An object whose material is set to show both faces counts as seen from behind without this. " +
                    "Turn on when the level uses shaders that always show both (cloth, leaves, paper): otherwise one the player sees only from behind is listed as never seen. " +
                    "On: more objects count as visible.", s.backFaces);
                s.render = UiFields.Check("Render on the GPU",
                    "On: each place's view is first drawn on the graphics card, which shows at once most of what the player sees; what it does not show is then " +
                    "checked closely from every place in reach. Faster on a large level, the same result. Off: only the close check.", s.render);
                if (s.render)
                    s.renderSize = Mathf.Clamp(UiFields.Int("View size, px",
                        "How large each drawn view is. Larger shows smaller objects and takes longer; what is too small for it is checked closely anyway.", s.renderSize), 32, 1024);
                if (s.render)
                    s.trustViews = UiFields.Check("Trust the views",
                        "On: an object no drawn view shows is checked only from the 256 nearest places before it is called never seen. Far faster on a large level, but " +
                        "an object that shows only from far away through a small gap can be missed. Off: it is checked from every place in reach.", s.trustViews);
            });
        }

        const string ProgressBelow = ": the progress and Cancel are in the strip at the bottom of the window.";

        void DrawRun()
        {
            if (!Running)
            {
                if (UiActions.Primary("Calculate", CalculateTooltip, JobBlockedBy)) Later(Start);
            }
            if (aside != null) UiStatus.Line(UiState.Running, aside + ProgressBelow);
            if (Calculating)
            {
                UiStatus.Line(UiState.Running, "Calculating" + ProgressBelow);
                if (runStaleWhy != null)
                    UiStatus.Line(UiState.Stale, $"The scene changed during the run: {runStaleWhy}. The result will be out of date.");
            }
            UiStatus.Message(statusIsError ? UiState.Error : UiState.Ok, status);
            if (Running) return;
            if (needsRules) DrawSceneRules();
            if (resultScene == null) return;
            foreach (var warning in resultScene.warnings) UiStatus.Message(UiState.Warning, warning);
            DrawRunNotes();
        }

        // What the run read and took as open: nothing to act on, so in a closed fold, never in warning boxes.
        void DrawRunNotes()
        {
            int count = resultScene.notes.Count + (runDetails == null ? 0 : 1);
            if (count == 0) return;
            UiSection.FoldBox("Visibility.RunNotes", $"What the run took into account ({count})", null, () =>
            {
                UiStatus.Note(runDetails);
                foreach (var note in resultScene.notes) UiStatus.Note(note);
            }, openByDefault: false);
        }

        // The run's bar: the read's phase from the job's progress, then the calculation's own counts.
        string RunWords => task != null
            ? $"{progress.stage}  {UiNumber.Count(progress.done)}/{UiNumber.Count(progress.total)}"
            : UvProgress.Current.phase;

        // Top to bottom: whether the result still holds, which states and names are listed, the filter, what the Scene view
        // shows, what to do with the never seen, the list, whom the selected object was seen by. Every row fits the pane
        // beside the settings in the narrowest window.
        void DrawResults()
        {
            DrawAge();
            bool changed = false;
            void States()
            {
                changed |= UiActions.Chip(ref state.showHidden, $"Never seen ({hiddenCount})",
                    "Lists the objects the player saw no part of from any place that was tried.", VisibilityPalette.Ui(VisibilityState.Hidden));
                changed |= UiActions.Chip(ref state.showMostly, $"Mostly hidden ({mostlyCount})",
                    "Lists the objects the player sees only a small part of: less than Mostly hidden under, in Objects.", VisibilityPalette.Ui(VisibilityState.MostlyHidden));
                if (tooFarCount > 0)
                    changed |= UiActions.Chip(ref state.showTooFar, $"Too far ({tooFarCount})",
                        "Lists the objects further than Max view distance from every place: whether the player sees them was not tried. They may stand in full view.", UiState.NotRun);
                changed |= UiActions.Chip(ref state.showVisible, $"Visible ({visibleCount})",
                    "Lists the objects the player sees.", VisibilityPalette.Ui(VisibilityState.Visible));
            }
            void Search()
            {
                string filter = UiFields.Search(state.filter, "Shows only the objects whose name, or a parent's, holds this text. Empty: all of them.");
                if (filter != state.filter) { state.filter = filter; changed = true; }
            }
            UiFlow.Toolbars(UiColumns.ResultWidth, States, Search, tooFarCount > 0 ? UiTheme.ToolbarJoinWidth : UiTheme.ResultMinWidth);
            changed |= DrawFilter();
            if (changed) { listDirty = true; SceneView.RepaintAll(); }
            if (listDirty) RebuildList();

            UiFlow.Toolbars(UiColumns.ResultWidth, DrawSceneLayers, DrawListActions);
            DrawNeverSeen();
            DrawNothingListed();
            DrawList();
            if (state.showSeenFrom) DrawSeenFromLine();
        }

        // What the Scene view shows of the result: the fill of the listed objects, their boxes, the places, who sees the selection.
        void DrawSceneLayers()
        {
            GUILayout.Label(SceneViewLabel, GUILayout.ExpandWidth(false));
            var paint = (PaintMode)UiActions.Segments((int)state.paint, PaintLabels);
            bool changed = paint != state.paint;
            state.paint = paint;
            GUILayout.Space(UiTheme.SectionGap);
            changed |= UiActions.Chip(ref state.showInScene, BoxesLabel.text, BoxesLabel.tooltip);
            changed |= UiActions.Chip(ref state.showEyes, PlacesLabel.text, PlacesLabel.tooltip);
            changed |= UiActions.Chip(ref state.showSeenFrom, SeenFromLabel.text, SeenFromLabel.tooltip);
            if (changed) SceneView.RepaintAll();
        }

        // What is done with the list as it stands: every object in it, whatever its state.
        void DrawListActions()
        {
            string none = listed.Count == 0 ? "Nothing is listed." : null;
            if (UiActions.Button($"Select Listed ({listed.Count})", "Selects the listed objects in the Hierarchy.", UiRole.Neutral, none,
                    GUILayout.ExpandWidth(false)))
                SelectListed();
            if (UiActions.Button($"Export ({listed.Count})…", "Writes the listed objects to a file, as listed (states, name, filter, order): " +
                    "CSV for a spreadsheet or JSON for a script. To look at or pass on: Mesh Lab does not read it back.", UiRole.Neutral, none ?? JobBlockedBy, GUILayout.ExpandWidth(false)))
                ExportMenu(false);
        }

        // The list's filter beyond states and name, under a fold whose header says what is set; true when a field changed.
        bool DrawFilter()
        {
            string set = FilterSummary();
            if (!UiSection.Fold(ref state.showFilter, "Filter", set ?? "off")) return false;
            EditorGUI.BeginChangeCheck();
            UiSection.Draw(null, () => DrawFilterFields(set));
            return EditorGUI.EndChangeCheck();
        }

        void DrawFilterFields(string set)
        {
            // In as many columns as the pane holds, Clear the last of them: the box is as wide as the pane, with none of
            // it left empty.
            bool clear = false;
            UiFlow.Fields(UiColumns.ResultWidth - UiTheme.SettingsChrome,
                () => UiFields.Range("Seen, %", "How much of the object's surface the player sees: from, to.", ref state.minSeen, ref state.maxSeen, 0f, 100f),
                () => state.minTriangles = Mathf.Max(0, UiFields.Int("Triangles at least", "0: any.", state.minTriangles)),
                () => UiFields.NumberRow("Size, m", "The largest side of the object's bounds: from, to (0: no limit).", () =>
                {
                    state.minSize = Mathf.Max(0f, UiFields.Number("From", state.minSize));
                    state.maxSize = Mathf.Max(0f, UiFields.Number("To", state.maxSize));
                }),
                () => state.maxNearest = Mathf.Max(0f, UiFields.Float("Seen from within, m",
                    "Only objects the player sees from at most this far. 0: any. Never seen objects stay listed.", state.maxNearest)),
                () => state.underGroundOnly = UiFields.Check("Under the ground only",
                    "Only never seen objects sunk under the ground: the player walks over them and there is no lower storey they could stand in.", state.underGroundOnly),
                () => clear = UiActions.Row("Clear", "Every object of the listed states passes again.", UiTheme.DefaultsWidth, UiRole.Neutral,
                    set == null ? "No filter is set." : null));
            if (clear) ClearFilter();
        }

        void ClearFilter()
        {
            state.minSeen = 0f;
            state.maxSeen = 100f;
            state.minSize = 0f;
            state.maxSize = 0f;
            state.maxNearest = 0f;
            state.minTriangles = 0;
            state.underGroundOnly = false;
            GUI.changed = true;
        }

        // What the filter holds back, for its fold's header; null while it lets every object through.
        string FilterSummary()
        {
            var parts = new List<string>();
            if (state.minSeen > 0f || state.maxSeen < 100f) parts.Add($"seen {UiNumber.Of(state.minSeen, "0")}–{UiNumber.Of(state.maxSeen, "0")}%");
            if (state.minTriangles > 0) parts.Add($"from {UiNumber.Count(state.minTriangles)} triangles");
            if (state.maxSize > 0f) parts.Add($"size {UiNumber.Of(state.minSize, "0.##")}–{UiNumber.Of(state.maxSize, "0.##")} m");
            else if (state.minSize > 0f) parts.Add($"size from {UiNumber.Of(state.minSize, "0.##")} m");
            if (state.maxNearest > 0f) parts.Add($"seen from within {UiNumber.Of(state.maxNearest, "0.##")} m");
            if (state.underGroundOnly) parts.Add("under the ground only");
            return parts.Count == 0 ? null : string.Join(", ", parts);
        }

        // Read on the layout pass: the event after it lays out the same.
        bool nothingListed;

        // An empty list with a search or a filter set looks like a result without such objects.
        void DrawNothingListed()
        {
            if (Event.current.type == EventType.Layout)
                nothingListed = listed.Count == 0 && (!string.IsNullOrWhiteSpace(state.filter) || FilterSummary() != null);
            if (!nothingListed) return;
            using (new EditorGUILayout.HorizontalScope())
            {
                UiStatus.Line(UiState.NotRun, "No object of the chosen states passes the search and the filter.");
                if (!UiActions.Row("Clear Both", "Empties the search and the filter: every object of the chosen states is listed again.", UiTheme.RowWideButtonWidth)) return;
                state.filter = "";
                ClearFilter();
                listDirty = true;
                Repaint();
            }
        }

        bool Passes(VisibilityResult r)
        {
            float seen = r.Share * 100f;
            if (seen < state.minSeen - .01f || seen > state.maxSeen + .01f) return false;
            if (r.target.triangleCount < state.minTriangles) return false;
            var size = r.target.bounds.size;
            float side = Mathf.Max(size.x, Mathf.Max(size.y, size.z));
            if (side < state.minSize || state.maxSize > 0f && side > state.maxSize) return false;
            if (state.maxNearest > 0f && r.nearestSeen > state.maxNearest) return false;
            return !state.underGroundOnly || r.NeverSeen && r.underGround;
        }

        void RebuildList()
        {
            listDirty = false;
            boxLines = null;
            painted.Clear();
            listed.Clear();
            listedSet.Clear();
            turnableDirty = true;
            if (results == null) return;
            string filter = state.filter?.Trim() ?? "";
            foreach (var r in results)
            {
                if (r.target.gameObject == null) continue;
                if (!Shown(r) || !Passes(r)) continue;
                if (filter.Length > 0 && r.target.path.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0) continue;
                listed.Add(r);
            }
            UiSort sort = state.sort;
            listed.Sort((a, b) => Compare(a, b, sort));
            listedSet.UnionWith(listed);
        }

        // Never seen, mostly hidden, too far to tell, visible.
        static int StateRank(VisibilityResult r)
        {
            if (r.NeverSeen) return 0;
            if (r.state == VisibilityState.MostlyHidden) return 1;
            return r.state == VisibilityState.Hidden ? 2 : 3;
        }

        // The list's own order: the never seen first, then by the share seen, the largest objects first within.
        static int OwnOrder(VisibilityResult a, VisibilityResult b)
        {
            int c = StateRank(a).CompareTo(StateRank(b));
            if (c != 0) return c;
            c = a.Share.CompareTo(b.Share);
            return c != 0 ? c : b.target.triangleCount.CompareTo(a.target.triangleCount);
        }

        static int ByColumn(VisibilityResult a, VisibilityResult b, string column)
        {
            switch (column)
            {
                case StateTitle: return StateRank(a).CompareTo(StateRank(b));
                case ObjectTitle: return string.Compare(a.target.name, b.target.name, StringComparison.OrdinalIgnoreCase);
                case SeenTitle: return a.Share.CompareTo(b.Share);
                case TrisTitle: return a.target.triangleCount.CompareTo(b.target.triangleCount);
                default: return 0;
            }
        }

        /// <summary>Two rows of the list by the column the user ordered it by; rows equal in it, and a list not ordered, by the list's own order.</summary>
        internal static int Compare(VisibilityResult a, VisibilityResult b, UiSort sort)
        {
            int c = sort.Active ? sort.Order(ByColumn(a, b, sort.by)) : 0;
            return c != 0 ? c : OwnOrder(a, b);
        }

        bool Shown(VisibilityResult r)
        {
            switch (StateRank(r))
            {
                case 0: return state.showHidden;
                case 1: return state.showMostly;
                case 2: return state.showTooFar;
                default: return state.showVisible;
            }
        }

        // Only the rows in view are drawn: a level lists thousands.
        void DrawList()
        {
            if (UiList.Header(ref state.sort,
                    (StateTitle, StateColumn, true, "What the run found: never seen, under the ground, mostly hidden, too far to tell or visible."),
                    (ObjectTitle, 0f, true, "The object: one with a LOD Group is one row, or a row for each differently named mesh of it. A click selects it. " +
                        "(off): it is turned off. (moves?): it is not marked static, so it may come into view, or go, in the game."),
                    (SeenTitle, ShareColumn, true, "How much of the object's surface the player sees from anywhere. A wall seen from one side is at about 50%. Not how often it is seen."),
                    (TrisTitle, CountColumn, true, "The object's triangles, of its first LOD."), (null, RowActionsColumn, false, null)))
            {
                listDirty = true;
                SaveWindowPreferences();
                Repaint();
            }
            // A list ordered anew this event is rebuilt at the next draw: no band until then.
            rowPicked = listDirty ? null : SelectedResult();
            rowFocused = EditorWindow.focusedWindow is UvToolHub;
            UiList.Rows(ref scroll, ref listViewHeight, listed, DrawRow);
            ListKeys();
        }

        const string ListKeysName = "Visibility.Result";
        // The row on the selection's band in this draw: the selected object's.
        VisibilityResult rowPicked;
        bool rowFocused;

        // Up / Down pick the object above or below (selecting it, as a click on its name does), F frames the picked one.
        void ListKeys()
        {
            var key = UiList.Keys(ListKeysName, ref scroll, listViewHeight, listed.Count, () => rowPicked != null ? listed.IndexOf(rowPicked) : -1, out int at);
            if (key == UiKey.Frame && at >= 0)
            {
                var framed = listed[at];
                if (framed.target.gameObject == null) return;
                UiKeys.Use(ListKeysName);
                Later(() => Frame(framed));
                return;
            }
            if (!UiKeys.Moves(key) || at < 0) return;
            var r = listed[at];
            picked = r;
            if (r.target.gameObject != null) Selection.activeGameObject = r.target.gameObject;
            Repaint();
        }

        void DrawRow(VisibilityResult r)
        {
            var go = r.target.gameObject;
            using (UiList.Row(r == rowPicked, rowFocused))
            {
                UiStatus.Text(VisibilityPalette.Ui(r), StateWords(r), StateColumn, r.state == VisibilityState.Hidden && r.tooFar
                    ? "Further than Max view distance from every place: whether the player sees it was not tried." : null, r == rowPicked);
                bool off = !AnyRendererOn(r.target);
                bool moves = MayMove(r);
                string name = go == null ? "(deleted)" : (off ? "(off) " : "") + r.target.name + (moves ? " (moves?)" : "");
                var content = new GUIContent(name, moves ? r.target.path + "\n\nNot marked static: it may come into view, or go, in the game." : r.target.path);
                if (GUILayout.Button(content, EditorStyles.label, GUILayout.MinWidth(UiTheme.NumberWidth), GUILayout.ExpandWidth(true)) && go != null)
                {
                    UiKeys.Claim(ListKeysName);
                    picked = r;
                    Selection.activeGameObject = go;
                    EditorGUIUtility.PingObject(go);
                }
                GUILayout.Label(SeenWords(r), GUILayout.Width(ShareColumn));
                GUILayout.Label(UiNumber.Count(r.target.triangleCount), GUILayout.Width(CountColumn));
                string gone = go == null ? "The object was deleted." : null;
                if (UiActions.Row("Frame", "Selects the object and frames it in the Scene view.", UiTheme.RowButtonWidth, UiRole.Neutral, gone))
                {
                    picked = r;
                    Frame(r);
                }
                // Turning back on is always allowed; turning off only by a result that still describes the scene.
                string tooltip = off ? "Turns the object's meshes back on." : "Turns the object's meshes off in this scene, whatever its state. Its colliders stay. " + ShadowWords +
                    (r.NeverSeen ? "" : " " + SeenMeans);
                if (UiActions.Row(off ? "On" : "Off", tooltip, UiTheme.RowButtonWidth, UiRole.Neutral, gone ?? (off ? null : TurnOffBlockedBy())))
                    SetRenderers(new[] { r }, off, off ? "Turn objects on" : "Turn hidden objects off");
            }
        }

        // An object not marked static, in a level where that says something: one with nothing static marks nothing.
        bool MayMove(VisibilityResult r) => anyStatic && !r.target.isStatic;

        /// <summary>The Seen column: whole percents, and never 0 for an object that is seen.</summary>
        internal static string SeenWords(VisibilityResult r)
        {
            if (r.state == VisibilityState.Hidden) return r.tooFar ? "?" : "0%";
            float percent = r.Share * 100f;
            return percent < 1f ? "<1%" : $"{UiNumber.Of(percent, "0")}%";
        }

        internal static string StateWords(VisibilityResult r)
        {
            if (r.state != VisibilityState.Hidden) return r.state == VisibilityState.MostlyHidden ? "Mostly hidden" : "Visible";
            if (r.tooFar) return "Too far";
            return r.underGround ? "Under the ground" : "Never seen";
        }

        static bool AnyRendererOn(VisibilityTarget target)
        {
            foreach (var r in target.renderers)
                if (VisibilityRendererSwitch.Shows(r)) return true;
            return false;
        }

        static void Frame(VisibilityResult r)
        {
            Selection.activeGameObject = r.target.gameObject;
            var view = SceneView.lastActiveSceneView;
            if (view != null) view.Frame(r.target.bounds, false);
        }

        void SelectListed()
        {
            var objects = new List<UnityEngine.Object>();
            foreach (var r in listed)
                if (r.target.gameObject != null) objects.Add(r.target.gameObject);
            Selection.objects = objects.ToArray();
        }

        void OnSelectionChanged() => Repaint();

        // The result of the selected object, or of the nearest parent that is one and holds a renderer at or under the
        // selection (a LOD of a LODGroup, a later LOD's mesh of a part), while it is listed; null otherwise. A parent's result does not stand for a child
        // the list leaves out, nor for one the run did not judge.
        VisibilityResult SelectedResult()
        {
            if (results == null) return null;
            var go = Selection.activeGameObject;
            if (go == null) return null;
            if (listDirty) RebuildList();
            if (byObject == null) byObject = ByObject(results);
            var held = HeldAt(byObject, go.transform);
            return held == null ? null : ListedOf(held);
        }

        /// <summary>
        /// The results of the object selected, or of the nearest parent whose results hold a renderer at or under the
        /// selection; null when none does. A parent that is an object but holds nothing there is passed: a later LOD's mesh
        /// that sits under another part's object still finds its own part at the LODGroup's root.
        /// </summary>
        internal static List<VisibilityResult> HeldAt(Dictionary<GameObject, List<VisibilityResult>> byObject, Transform selected)
        {
            for (var t = selected; t != null; t = t.parent)
            {
                if (!byObject.TryGetValue(t.gameObject, out var own)) continue;
                var held = t == selected ? own : Holding(own, selected);
                if (held.Count > 0) return held;
            }
            return null;
        }

        // The results that turn off a renderer at or under the object (a LODGroup's for its LOD, not a renderer's on its root).
        static List<VisibilityResult> Holding(List<VisibilityResult> own, Transform under)
        {
            var holding = new List<VisibilityResult>(own.Count);
            foreach (var r in own)
                if (Array.Exists(r.target.renderers, renderer => renderer != null && renderer.transform.IsChildOf(under)))
                    holding.Add(r);
            return holding;
        }

        internal static Dictionary<GameObject, List<VisibilityResult>> ByObject(List<VisibilityResult> all)
        {
            var map = new Dictionary<GameObject, List<VisibilityResult>>();
            foreach (var r in all)
            {
                var go = r.target.gameObject;
                if (go == null) continue;
                Add(go, r);
                // A part of a LODGroup is its root's result too: the root selected, or a later LOD's mesh under it, finds it.
                if (r.target.group != null && r.target.group != go) Add(r.target.group, r);
            }
            return map;

            void Add(GameObject go, VisibilityResult r)
            {
                if (!map.TryGetValue(go, out var list))
                {
                    list = new List<VisibilityResult>(1);
                    map.Add(go, list);
                }
                list.Add(r);
            }
        }

        // Of one object's results, the row clicked if it is listed, else the first listed in the run's order; null when none is.
        VisibilityResult ListedOf(List<VisibilityResult> own)
        {
            if (picked != null && own.Contains(picked) && listedSet.Contains(picked)) return picked;
            foreach (var r in own)
                if (listedSet.Contains(r)) return r;
            return null;
        }

        // Builds what DrawSeenFrom draws for the result, unless it is built for it already.
        void SeenFromLines(VisibilityResult r)
        {
            if (seenFor == r) return;
            seenFor = r;
            var eyes = resultScene.eyes;
            var ground = resultScene.ground;
            int perPlace = PerPlace();
            int count = Math.Min(r.seenFrom.Length, SeenFromLimit);
            var up = new List<Vector3>(count * 2);
            var to = new List<Vector3>(count * 2);
            var dots = new List<Vector3>(count);
            var places = new HashSet<int>();
            var centre = r.target.bounds.center;
            for (int i = 0; i < r.seenFrom.Length; i++)
            {
                int e = r.seenFrom[i];
                int place = e / perPlace;
                if (e < 0 || e >= eyes.Length || place >= ground.Length) continue;
                places.Add(place);
                if (dots.Count >= count) continue;
                up.Add(ground[place]);
                up.Add(eyes[e]);
                to.Add(eyes[e]);
                to.Add(centre);
                dots.Add(eyes[e]);
            }
            seenUp = up.ToArray();
            seenTo = to.ToArray();
            seenEyes = dots.ToArray();
            seenPlaces = places.Count;
        }

        // The eyes over each place (the eyes run place by place, a height each).
        int PerPlace() => resultScene == null || resultScene.ground.Length == 0 ? 1 : Math.Max(1, resultScene.eyes.Length / resultScene.ground.Length);

        // Under the list: whom the selected object was seen by.
        void DrawSeenFromLine()
        {
            var r = SelectedResult();
            if (r == null) return;
            string text;
            if (r.state == VisibilityState.Hidden)
                text = r.tooFar && resultSettings != null
                    ? $"{r.target.name}: further than {UiNumber.Of(resultSettings.maxDistance, "0.##")} m from every place, so nobody looked."
                    : $"{r.target.name}: the player saw no part of it.";
            else if (r.seenFrom.Length == 0)
                text = resultKept ? $"{r.target.name}: seen. The places that saw it are not kept with an earlier result: press Calculate to mark them."
                    : $"{r.target.name}: seen, but no place that saw it was noted.";
            else
            {
                SeenFromLines(r);
                text = $"{r.target.name}: seen from {seenPlaces} place(s), marked yellow in the Scene view.";
            }
            GUILayout.Label(text, EditorStyles.wordWrappedMiniLabel);
        }

        // ── Scene view ──

        public override void OnSceneGUI(SceneView sv)
        {
            if (Event.current.type != EventType.Repaint) return;
            // The places of the settings as they are (a run's own, until its settings change); the run's while there is none.
            bool previewPlaces = state.showEyes && !Running && preview.Layout != null;
            if (previewPlaces) DrawPreviewPlaces();
            if (results == null) return;
            if (listDirty) RebuildList();
            if (state.paint != PaintMode.Off) Paint(sv);
            var oldZ = Handles.zTest;
            Handles.zTest = UnityEngine.Rendering.CompareFunction.Always;
            if (state.showInScene) DrawBoxes();
            if (state.showSeenFrom) DrawSeenFrom();
            if (state.showEyes && resultScene != null && !previewPlaces)
            {
                if (eyeLines == null)
                {
                    float h = resultSettings != null ? resultSettings.eyeHeight : 1.7f;
                    eyeLines = new Vector3[resultScene.ground.Length * 2];
                    for (int i = 0; i < resultScene.ground.Length; i++)
                    {
                        eyeLines[i * 2] = resultScene.ground[i];
                        eyeLines[i * 2 + 1] = resultScene.ground[i] + Vector3.up * h;
                    }
                }
                Handles.color = VisibilityPalette.OpenPlace;
                Handles.DrawLines(eyeLines);
            }
            Handles.zTest = oldZ;
        }


        // The listed objects' boxes by the state they take their colour from, made once per list and drawn a colour a call: a
        // box a call is thousands of them on every repaint. goneThen: which of the objects were gone, as a deletion and its
        // Undo leave the list as it is.
        Dictionary<UiState, Vector3[]> boxLines;
        int goneThen;

        void DrawBoxes()
        {
            int gone = 0;
            for (int i = 0; i < listed.Count && i < SceneBoxLimit; i++)
                if (listed[i].target.gameObject == null) gone = gone * 31 + i + 1;
            if (boxLines == null || gone != goneThen) boxLines = BoxLines(listed, SceneBoxLimit);
            goneThen = gone;
            foreach (var which in PaintOrder)
            {
                if (!boxLines.TryGetValue(which, out var lines)) continue;
                Handles.color = UiTheme.StateColor(which);
                Handles.DrawLines(lines);
            }
        }

        /// <summary>The edges of the boxes around the first most of the results whose object is there, as pairs of points, by the state each is shown in.</summary>
        internal static Dictionary<UiState, Vector3[]> BoxLines(IReadOnlyList<VisibilityResult> results, int most)
        {
            var lines = new Dictionary<UiState, List<Vector3>>();
            for (int i = 0; i < results.Count && i < most; i++)
            {
                var target = results[i].target;
                if (target.gameObject == null) continue;
                var which = VisibilityPalette.Ui(results[i]);
                if (!lines.TryGetValue(which, out var own)) lines[which] = own = new List<Vector3>();
                own.AddRange(PivotMove.BoxEdges(PivotMove.AlongAxes(target.bounds)));
            }
            var made = new Dictionary<UiState, Vector3[]>();
            foreach (var pair in lines) made[pair.Key] = pair.Value.ToArray();
            return made;
        }

        // The preview's places: a line from each up to the standing eye, the denser ones at the edges in their own colour.
        void DrawPreviewPlaces()
        {
            var layout = preview.Layout;
            float eye = state.settings.eyeHeight;
            if (layout != drawnLayout || !Mathf.Approximately(eye, drawnEye))
            {
                drawnLayout = layout;
                drawnEye = eye;
                var edge = new List<Vector3>();
                var open = new List<Vector3>();
                float dense = layout.edgeSpacing + (layout.spacing - layout.edgeSpacing) * .5f;
                for (int i = 0; i < layout.places.Length; i++)
                {
                    var lines = layout.edgeSpacing < layout.spacing - 1e-4f && layout.gaps[i] < dense ? edge : open;
                    lines.Add(layout.places[i]);
                    lines.Add(layout.places[i] + Vector3.up * eye);
                }
                edgeLines = edge.ToArray();
                openLines = open.ToArray();
            }
            var oldZ = Handles.zTest;
            Handles.zTest = UnityEngine.Rendering.CompareFunction.Always;
            Handles.color = VisibilityPalette.EdgePlace;
            if (edgeLines.Length > 0) Handles.DrawLines(edgeLines);
            Handles.color = VisibilityPalette.OpenPlace;
            if (openLines.Length > 0) Handles.DrawLines(openLines);
            Handles.zTest = oldZ;
        }

        // The selected object's places that saw it: each eye's line up from its place, a dot at the eye, a faint line to the
        // object. Drawn through walls, as the boxes.
        void DrawSeenFrom()
        {
            var r = SelectedResult();
            if (r == null || resultScene == null || r.seenFrom.Length == 0) return;
            SeenFromLines(r);
            Handles.color = VisibilityPalette.SeenFrom;
            foreach (var eye in seenEyes)
                Handles.DotHandleCap(0, eye, Quaternion.identity, HandleUtility.GetHandleSize(eye) * .04f, EventType.Repaint);
            Handles.DrawLines(seenUp);
            Handles.color = VisibilityPalette.SeenFromLine;
            Handles.DrawLines(seenTo);
        }

        // Visible, too far, mostly hidden, never seen (VisibilityPalette.Ui): the last painted lies over the others.
        static readonly UiState[] PaintOrder = { UiState.Ok, UiState.NotRun, UiState.Warning, UiState.Error };

        // A renderer the paint draws; its mesh, place and switch are read as they are at each repaint (another tab swaps a
        // working mesh in, an object moves).
        readonly struct PaintedMesh
        {
            internal PaintedMesh(Renderer renderer)
            {
                Renderer = renderer;
                Skinned = renderer as SkinnedMeshRenderer;
                Filter = Skinned == null && renderer.TryGetComponent<MeshFilter>(out var filter) ? filter : null;
            }

            internal Renderer Renderer { get; }
            internal SkinnedMeshRenderer Skinned { get; }
            internal MeshFilter Filter { get; }
        }

        // The listed objects' renderers by state, up to PaintLimit objects each: found once per list, at its first repaint.
        // Empty: to be found.
        readonly Dictionary<UiState, List<PaintedMesh>> painted = new Dictionary<UiState, List<PaintedMesh>>();
        readonly Plane[] paintPlanes = new Plane[6];

        void FindPainted()
        {
            var objects = new Dictionary<UiState, int>();
            foreach (var which in PaintOrder)
            {
                painted[which] = new List<PaintedMesh>();
                objects[which] = 0;
            }
            foreach (var r in listed)
            {
                var which = VisibilityPalette.Ui(r);
                if (r.target.gameObject == null || objects[which] >= PaintLimit) continue;
                objects[which]++;
                foreach (var renderer in r.target.judged ?? r.target.renderers)
                    if (renderer != null) painted[which].Add(new PaintedMesh(renderer));
            }
        }

        /// <summary>
        /// A mesh's bounds, placed by the matrix, reach into what the planes hold (a camera's frustum, their normals inwards).
        /// One that only passes by a corner of it can count as reaching in.
        /// </summary>
        internal static bool InSight(Plane[] planes, Bounds bounds, Matrix4x4 matrix)
        {
            Vector3 centre = matrix.MultiplyPoint3x4(bounds.center), extents = bounds.extents;
            Vector3 x = matrix.GetColumn(0) * extents.x, y = matrix.GetColumn(1) * extents.y, z = matrix.GetColumn(2) * extents.z;
            foreach (var plane in planes)
            {
                float reach = Mathf.Abs(Vector3.Dot(plane.normal, x)) + Mathf.Abs(Vector3.Dot(plane.normal, y)) + Mathf.Abs(Vector3.Dot(plane.normal, z));
                if (plane.GetDistanceToPoint(centre) < -reach) return false;
            }
            return true;
        }

        // The listed objects' judged meshes (a LODGroup's first LOD the analysis took) drawn in their state's colour, a pass
        // per state, those the view's camera sees.
        void Paint(SceneView view)
        {
            if (paintMaterial == null)
            {
                // One colour, the mesh's vertex colours ignored (Internal-Colored multiplies by them).
                var shader = Shader.Find("Hidden/MeshLab/VisibilityPaint");
                if (shader == null) return;
                paintMaterial = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            }
            bool xray = state.paint == PaintMode.XRay;
            paintMaterial.SetFloat("_ZTest", (int)(xray ? UnityEngine.Rendering.CompareFunction.Always : UnityEngine.Rendering.CompareFunction.LessEqual));
            if (painted.Count == 0) FindPainted();
            GeometryUtility.CalculateFrustumPlanes(view.camera, paintPlanes);
            foreach (var which in PaintOrder)
            {
                paintMaterial.SetColor("_Color", VisibilityPalette.Fill(which, xray));
                paintMaterial.SetPass(0);
                foreach (var entry in painted[which]) PaintMesh(entry);
            }
        }

        void PaintMesh(PaintedMesh entry)
        {
            if (!VisibilityRendererSwitch.Shows(entry.Renderer)) return;
            var mesh = entry.Skinned != null ? Posed(entry.Skinned) : entry.Filter != null ? entry.Filter.sharedMesh : null;
            if (mesh == null) return;
            var matrix = entry.Renderer.transform.localToWorldMatrix;
            // A posed mesh is drawn wherever it is: its bounds are not worked out.
            if (entry.Skinned == null && !InSight(paintPlanes, mesh.bounds, matrix)) return;
            for (int sub = 0; sub < mesh.subMeshCount; sub++)
                Graphics.DrawMeshNow(mesh, matrix, sub);
        }

        // Baked as the analysis did (SkinnedMeshPose.Bake: the bones' current pose; with scale, in the renderer's local space), so
        // localToWorld places it as for a MeshRenderer.
        Mesh Posed(SkinnedMeshRenderer skinned)
        {
            if (skinned.sharedMesh == null) return null;
            if (paintPosed.TryGetValue(skinned, out var mesh) && mesh != null) return mesh;
            mesh = new Mesh { hideFlags = HideFlags.HideAndDontSave };
            SkinnedMeshPose.Bake(skinned, mesh);
            paintPosed[skinned] = mesh;
            return mesh;
        }

        void DropPaint()
        {
            DropPosed();
            if (paintMaterial != null) UnityEngine.Object.DestroyImmediate(paintMaterial);
            paintMaterial = null;
        }

        void DropPosed()
        {
            foreach (var mesh in paintPosed.Values)
                if (mesh != null) UnityEngine.Object.DestroyImmediate(mesh);
            paintPosed.Clear();
        }
    }
}
