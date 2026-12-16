// VisibilityTool.cs — the Visibility tab: which objects of the open scenes the player never sees from anywhere they can
// stand. The places come from the baked NavMesh, the eyes over them; each object (a LODGroup, a part of one whose first LOD
// holds meshes of several names, or a renderer) is judged as a whole by points on its surface and straight lines to the eyes (VisibilityAnalysis), on a worker so the editor stays
// usable. The list, filtered by state, name, seen share, triangles, size and distance, selects, frames and turns off the
// hidden ones (their renderers, with Undo; colliders stay); the Scene view paints them in their state's colour and boxes them. Nothing in the scene changes until a renderer is turned off by hand.
// Remove Never Seen takes the never seen meshes out for good: a Prefab Variant of each prefab without them, its LODGroups
// listing what is left, saved beside the prefab and given to the scene's instances (HiddenMeshVariants).

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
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
            public bool showHidden = true, showMostly = true, showVisible;
            // The settings' folds: what blocks the view, Fine-tuning.
            public bool showBlockers, showTuning;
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
        static readonly GUIContent PlacesLabel = new GUIContent("Places", "A line from each place on the NavMesh up to eye height: the places for the settings as they " +
            "are, yellow where they are denser (at walls, corners, doorways, ledges), blue in the open.");
        static readonly GUIContent SeenFromLabel = new GUIContent("Who sees it", "Select a listed object (in the list or the Hierarchy): " +
            "the places whose eyes saw it are marked in the Scene view, with lines to it. A point stops at the first eye that sees it, " +
            "so these are the places found, not every one; with Render on the GPU, also those whose views showed it.");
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
        VisibilityRaster raster;
        // The main thread's time per editor update spent rendering: the editor stays usable meanwhile.
        const double RenderSlice = .15;
        // The result no longer describes the scene (a change since its capture): it lists, but turns nothing off.
        bool stale;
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
        int hiddenCount, mostlyCount, visibleCount, underCount;
        // The listed objects no place saw, counted with the list: what Remove Never Seen takes.
        int listedHidden;
        // The tab's job is Remove Never Seen, not a read of the open scenes.
        bool removing;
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
            SelectionChanges(OnSelectionChanged, true);
            // The tab's own renderer switches are no change to the scenes the kept places were read from.
            VisibilityWalkingCache.OwnToggles = ownToggles;
            AssemblyReloadEvents.beforeAssemblyReload -= DropPaint;
            AssemblyReloadEvents.beforeAssemblyReload += DropPaint;
            Updates(PreviewStep, true);
            TurnedOffEvents(true);
            RefreshTurnedOff();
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
        // has actually stopped.
        protected override void OnClosing()
        {
            if (Running) Cancel();
            SceneChanges(OnSceneChanged, false);
            TurnedOffEvents(false);
        }

        // The calculation is the tab's own work (the read before it is its job): both show on the tab while another is shown.
        protected override bool OwnWork => task != null;
        protected override float OwnWorkProgress => progress != null ? progress.Fraction : -1f;
        protected override string OwnWorkWords => task != null ? RunWords : null;
        protected override bool OwnWorkCancelling => task != null && cancel != null && cancel.IsCancellationRequested;
        protected override void CancelOwnWork() => Cancel();

        public void SaveWindowPreferences() => SavePreferences(state);

        // ── Run ──

        // A run in flight: the open scenes being read (the tab's job) or the calculation over them (task).
        bool Running => task != null || Busy;

        // The open scenes are read as a job, the objects a few a frame, so the editor stays live; the calculation starts
        // when the read is over (Calculate).
        void Start()
        {
            if (!IsActive || Running) return;
            runSettings = state.settings.Clone();
            // The editor is live while the scenes are read: a change from here on makes the run's result stale.
            runStale = false;
            ownToggles.Clear();
            // Places read under player rules since changed in Project Settings are read again.
            if (VisibilityWalkingCache.RulesChanged(now: true)) preview.Refresh();
            var walking = preview.Current(runSettings) ?? VisibilityWalkingCache.Find(VisibilityWalking.Key(runSettings));
            var reading = new VisibilityScene.Reading(runSettings, walking);
            // Adaptive: in a heavy level the editor's own frames are long, and the steps take a larger part of each.
            var read = new UiJob(ToolName).InSlices("Reading the open scenes", reading.Objects, UiJob.SliceSeconds, null, adaptive: true);
            // In short main-thread steps, its plain-data work on a worker and a NavMesh built by Unity's asynchronous build.
            if (walking == null)
                read.InSlices("Reading where the player walks", reading.WalkingSteps, VisibilityScene.WalkingRead.SliceSeconds,
                    () => reading.WalkingDoing, adaptive: true);
            // The layout reads its token but gives no sign of life yet: no stall limit until it does.
            read.OnWorker("Laying out the places", worker => reading.Places(worker.Token), stallSeconds: 0)
                .Then((outcome, error) => Calculate(reading, outcome, error));
            if (Run(read)) SetStatus("Reading the open scenes…", false);
            else SetStatus(JobBlockedBy ?? "The read could not start.", true);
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
                return;
            }

            running = scene;
            progress = new VisibilityProgress();
            cancel = new CancellationTokenSource();
            var token = cancel.Token;
            var settings = runSettings;
            var progressNow = progress;
            EditorApplication.LockReloadAssemblies();
            reloadLocked = true;
            clock.Restart();
            Func<Vector3[], CancellationToken, VisibilitySeen> render = null;
            if (settings.render) render = RenderOnMainThread;
            task = Task.Run(() => VisibilityAnalysis.Run(scene, settings, progressNow, token, render), token);
            Updates(Poll, true);
            SetStatus($"{scene.targets.Count} objects, {scene.ground.Length} places on the NavMesh, {scene.occluders.Length / 3:N0} blocking triangles.", false);
        }

        // On the worker: hands the eyes to Poll and waits for the views, or for the run to be cancelled.
        VisibilitySeen RenderOnMainThread(Vector3[] eyes, CancellationToken token)
        {
            var reply = new TaskCompletionSource<VisibilitySeen>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (renderLock) { renderEyes = eyes; renderReply = reply; }
            using (token.Register(() => reply.TrySetCanceled(token)))
                return reply.Task.GetAwaiter().GetResult();
        }

        // On the main thread: advances the rendering the worker waits for by one slice; a GPU that cannot do it answers null,
        // and the worker casts rays for everything.
        void StepRender()
        {
            TaskCompletionSource<VisibilitySeen> reply;
            Vector3[] eyes;
            lock (renderLock) { reply = renderReply; eyes = renderEyes; }
            if (reply == null) return;
            if (reply.Task.IsCompleted) { DropRender(); return; }
            try
            {
                if (raster == null)
                {
                    raster = VisibilityRaster.TryCreate(running, eyes, runSettings, progress, out string why);
                    if (raster == null)
                    {
                        running.notes.Add($"The views could not be rendered on the GPU ({why}): every line of sight was cast as a ray, which is slower.");
                        reply.TrySetResult(null);
                        DropRender();
                        return;
                    }
                }
                if (raster.Step(RenderSlice))
                {
                    reply.TrySetResult(raster.Result());
                    DropRender();
                }
            }
            catch (Exception ex)
            {
                UvtLog.Warn("[Visibility] Rendering the views failed, casting rays instead: " + ex.Message);
                running?.notes.Add("Rendering the views on the GPU failed (" + ex.Message + "): every line of sight was cast as a ray.");
                reply.TrySetResult(null);
                DropRender();
            }
        }

        void DropRender()
        {
            raster?.Dispose();
            raster = null;
            lock (renderLock)
            {
                renderReply?.TrySetCanceled(CancellationToken.None);
                renderReply = null;
                renderEyes = null;
            }
        }

        void Cancel()
        {
            CancelJob();
            cancel?.Cancel();
            SetStatus("Cancelling…", false);
        }

        // A change during the run: the result it gives is stale from the start.
        bool runStale;

        void OnSceneChanged(ref ObjectChangeEventStream stream)
        {
            bool watched = Running || (results != null && !stale) || (preview.Walking != null && !preview.Outdated) || preview.Failed || preview.Reading;
            if (!watched || !VisibilityScene.Outdated(ref stream, ownToggles)) return;
            // The places shown stand while the change does not touch where the player walks (a working mesh swapped in, a
            // light); a read under way has no region yet to tell by, and a failed one is tried again.
            if (preview.Reading || preview.Failed || preview.Walking == null
                || VisibilityWalkingChanges.Touch(ref stream, ownToggles, new[] { preview.Walking }))
                preview.SceneChanged();
            if (!Running && (results == null || stale)) { Repaint(); return; }
            // The result shown goes stale either way; a run in flight gives a stale one too.
            if (results != null) stale = true;
            if (Running) runStale = true;
            Repaint();
        }

        static void SceneChanges(ObjectChangeEvents.ObjectChangeEventsHandler handler, bool on)
        {
            ObjectChangeEvents.changesPublished -= handler;
            if (on) ObjectChangeEvents.changesPublished += handler;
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
            var finished = task;
            var scene = running;
            long rays = progress.rays;
            int byRender = progress.byRender, trustedHidden = progress.trustedHidden;
            string timing = Timing(progress);
            EndRun();
            if (finished.IsCanceled) { SetStatus("Cancelled.", false); return; }
            if (finished.IsFaulted)
            {
                var ex = finished.Exception?.GetBaseException();
                if (ex is OperationCanceledException) { SetStatus("Cancelled.", false); return; }
                UvtLog.Error("[Visibility] " + ex);
                SetStatus("The calculation failed: " + ex?.Message, true);
                return;
            }
            results = finished.Result;
            scene.ReleaseGeometry();
            DropPosed();
            stale = runStale;
            resultScene = scene;
            resultSettings = runSettings;
            eyeLines = null;
            byObject = null;
            listedSet.Clear();
            picked = null;
            seenFor = null;
            listDirty = true;
            Count();
            int verified = byRender - trustedHidden;
            string rendered = (verified > 0 ? $", {verified} shown in no rendered view, verified from all eyes in reach" : "")
                + (trustedHidden > 0 ? $", {trustedHidden} shown in no rendered view, taken as hidden from their nearest eyes" : "");
            string message = $"{results.Count} objects from {scene.ground.Length} places in {clock.Elapsed.TotalSeconds:0.0} s ({rays:N0} rays{rendered}): " +
                $"{hiddenCount} never seen ({underCount} under the ground), {mostlyCount} mostly hidden.";
            UvtLog.Info("[Visibility] " + message + " " + timing);
            SetStatus(message, false);
            SceneView.RepaintAll();
        }

        // Where a run's time went, for the log: rendering, rays, the rays that proved objects hidden, the recent blockers' share.
        static string Timing(VisibilityProgress p) =>
            $"Rendering {p.renderSeconds:0.0} s, rays {p.castSeconds:0.0} s {RaysRanIn(p)}; {Percent(p.hiddenRays, p.rays):0}% of the rays " +
            $"proved objects never seen, {Percent(p.blockerHits, p.rays):0}% were answered by a recent blocker.";

        static string RaysRanIn(VisibilityProgress p)
        {
            if (p.rays == 0) return "(no rays)";
            if (p.embreeOn) return "in Embree";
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
            hiddenCount = mostlyCount = visibleCount = underCount = 0;
            if (results == null) return;
            foreach (var r in results)
            {
                if (r.state == VisibilityState.Hidden) { hiddenCount++; if (r.underGround) underCount++; }
                else if (r.state == VisibilityState.MostlyHidden) mostlyCount++;
                else visibleCount++;
            }
        }

        // ── Window ──

        // ── Layout: the settings in a column on the left, the result on the right; a narrow window stacks them (UiColumns). ──

        const string CalculateTooltip = "Reads the open scenes, then judges every object on a worker: the editor stays usable while it runs.";
        static readonly GUIContent AboutLabel = new GUIContent("Finds the objects the player never sees.  (?)",
            "Eyes stand over the places the player walks (the NavMesh), and each object (a LODGroup, a part of one, or a renderer) is seen when a straight " +
            "line from a point on its surface reaches an eye. Glass, transparent materials and open doors do not block the view, and cutout " +
            "ones (foliage, fences) let it through their holes, so a mistake leans to \"visible\". Nothing changes in the scene until you turn renderers off in the result (with Undo).");
        Vector2 settingsScroll;

        public void OnDrawWindowContent() => UiColumns.Draw("Visibility.Columns", ref settingsScroll, DrawSettingsColumn, DrawResultPane);

        // Top to bottom: what the tab does, the settings, Calculate, the run's state and notes.
        void DrawSettingsColumn()
        {
            GUILayout.Label(AboutLabel, EditorStyles.wordWrappedMiniLabel);
            var s = state.settings;
            using (new EditorGUI.DisabledScope(Running))
            {
                UiSection.FoldBox("Visibility.Player", "Player", () => PlayerSummary(s), () => DrawPlayer(s));
                UiSection.FoldBox("Visibility.Places", "Places", () => PlacesSummary(s), () => DrawPlaces(s));
                UiSection.FoldBox("Visibility.Objects", "Objects", () => ObjectsSummary(s), () => DrawObjects(s));
                if (UiSection.Fold(ref state.showBlockers, "What blocks the view", BlockersSummary(s)))
                    UiSection.Draw(null, () => DrawBlockers(s));
                DrawTuning(s);
            }
            UiSection.Gap();
            DrawRun();
        }

        void DrawResultPane()
        {
            if (DrawPaneChoice()) return;
            if (results != null)
            {
                DrawResults();
                return;
            }
            if (Running)
            {
                UiEmptyState.Draw("Calculating…", "The list appears when the run is over. The editor stays usable meanwhile.");
                return;
            }
            UiEmptyState.Draw("No result yet", state.showEyes
                ? "Press Calculate. The places drawn in the Scene view are the ones the run takes."
                : "Press Calculate. Show in Scene view, under Places, draws the places the run takes before it starts.");
        }

        static void DrawPlayer(VisibilitySettings s)
        {
            UiFields.NumberRow("Eye height, m", "Stand: the eye over the NavMesh, lowered under a ceiling. Crouch: another eye over each place, " +
                "0 when the player does not crouch. Jump: another eye, the standing one at the top of a jump, 0 when the player does not jump.", () =>
            {
                s.eyeHeight = Mathf.Max(.05f, UiFields.Number("Stand", s.eyeHeight));
                s.crouchEyeHeight = Mathf.Max(0f, UiFields.Number("Crouch", s.crouchEyeHeight));
                s.jumpHeight = Mathf.Max(0f, UiFields.Number("Jump", s.jumpHeight));
            });
            s.playerRadius = Mathf.Max(.05f, UiFields.Float("Player radius, m", "The player's capsule in a NavMesh built from the colliders " +
                "(rooms behind doors, parkour, a level without its own NavMesh): a passage narrower than twice it is not walked, a ledge or " +
                "a box top narrower is not stood on.", s.playerRadius));
            s.maxDistance = Mathf.Max(0f, UiFields.Float("Max view distance, m", "0: no limit.", s.maxDistance));
        }

        // Where the player stands: the places, shown live in the Scene view.
        void DrawPlaces(VisibilitySettings s)
        {
            s.denserAtEdges = UiFields.Check("Denser at edges",
                "What the player sees changes fastest by walls, corners, doorways and ledges, and barely in the open: places stand closer " +
                "there and further apart in the open, so a run takes fewer places for the same findings. Off: one grid.", s.denserAtEdges);
            if (s.denserAtEdges)
                UiFields.NumberRow("Spacing, m", "At edges: metres between places at an edge of the walking. In the open: the most, reached half a " +
                    "metre of gap per metre away from an edge. Smaller finds more, slower.", () =>
                {
                    s.edgeSpacing = Mathf.Max(.25f, UiFields.Number("Edges", s.edgeSpacing));
                    s.viewpointSpacing = Mathf.Max(.25f, UiFields.Number("Open", s.viewpointSpacing));
                    s.edgeSpacing = Mathf.Min(s.edgeSpacing, s.viewpointSpacing);
                });
            else
                s.viewpointSpacing = Mathf.Max(.25f, UiFields.Float("Spacing, m",
                    "Metres between two places the player stands on, one grid over the NavMesh. Smaller finds more, slower.", s.viewpointSpacing));
            s.walkIntoRooms = UiFields.Check("Walk into rooms",
                "The level's NavMesh (a bots' A* graph, a bake) often stops at a building's door. A NavMesh is also built from the " +
                "colliders, the doors open, and its pieces that join the level's walking add places: the rooms behind the doors. " +
                "A piece that never joins it (a roof) is left out, unless Parkour gets the player there. The level's unwalkable part " +
                "stays out but where an open door leads into it: a bots' graph scanned with the doors shut marks such rooms unwalkable.", s.walkIntoRooms);
            s.parkour = UiFields.Check("Parkour",
                "The player also climbs, jumps and drops onto what no walk reaches: a box, a ledge, a roof, the next roof over a gap. " +
                "The floors of a NavMesh built from the colliders within the reach below, with no wall in the way, add places; and " +
                "again from each floor so reached. The level's unwalkable part is walked, jumped and dropped onto by no one, but a floor of it more than a step " +
                "up is climbed onto (a container's floor a bots' graph marks unwalkable), and so are the rooms an open door leads into.", s.parkour);
            if (s.parkour)
                UiFields.NumberRow("Parkour reach, m", "Climb: the highest floor the player gets up onto from where it stands (a mantle, a " +
                    "climb). Jump: the widest gap between two floors' edges the player jumps across. Drop: the deepest the player drops down " +
                    "onto a floor. 0 turns that move off (with Jump 0, a climb or a drop still takes the player from one floor's edge onto the next).", () =>
                {
                    s.climbHeight = Mathf.Max(0f, UiFields.Number("Climb", s.climbHeight));
                    s.jumpGap = Mathf.Max(0f, UiFields.Number("Jump", s.jumpGap));
                    s.dropHeight = Mathf.Max(0f, UiFields.Number("Drop", s.dropHeight));
                });
            bool show = UiFields.Check("Show in Scene view",
                "The places a run takes for these settings, drawn as they change: a line from each place up to the standing eye, " +
                "yellow where the places are denser, blue in the open.", state.showEyes);
            if (show != state.showEyes) { state.showEyes = show; SceneView.RepaintAll(); }
            DrawPlaceCount(s);
        }

        // ≈ N places for these settings, or why there are none; Refresh after the scenes changed.
        void DrawPlaceCount(VisibilitySettings s)
        {
            if (!state.showEyes) return;
            var layout = preview.Layout;
            string text;
            if (preview.Error != null) text = preview.Error;
            else if (layout == null) text = "Reading where the player walks…";
            else
            {
                bool current = preview.Shows(s) && !preview.Busy;
                text = $"{(current ? "" : "≈ ")}{layout.places.Length:N0} places, {VisibilityScene.PlaceSpacing(layout)}";
                if (layout.floor.Length > layout.places.Length) text += $"; a {layout.edgeSpacing:0.##} m grid takes {layout.floor.Length:N0}";
                if (layout.widened) text += "; widened to fit the place limit";
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.LabelField(text, EditorStyles.wordWrappedMiniLabel);
                if ((preview.Outdated || preview.Failed) && UiActions.Row("Refresh",
                        preview.Failed ? "Read where the player walks again." : "The scene changed since the places were read: read them again.",
                        UiTheme.NumberWidth))
                {
                    preview.Refresh();
                    Updates(PreviewStep, true);
                }
                else if (!preview.Outdated && !preview.Failed && preview.Walking != null && !preview.Busy && UiActions.Row("Read again",
                        "The places are kept once read and taken again while the scenes stand as they were. Read them from the scenes anew.",
                        UiTheme.RowWideButtonWidth))
                {
                    preview.ReadAgain(s);
                    Updates(PreviewStep, true);
                }
            }
        }

        static void DrawObjects(VisibilitySettings s)
        {
            s.layers = UiFields.Layers("Layers", "Objects on these layers are judged and block the view.", s.layers);
            s.staticOnly = UiFields.Check("Static only", "Only objects with a static flag are judged; the others still block the view.", s.staticOnly);
            s.lodParts = UiFields.Check("Parts of a LOD Group", "A LOD Group whose first LOD holds meshes of several names (Fence_LOD0, " +
                "Fence_Front_LOD0, Fence_Back_LOD0) is judged a part per name: a back panel nobody sees gets its own row, with its meshes " +
                "of the same name in the later LODs. Off: a LOD Group is one object, seen when any of its meshes is.", s.lodParts);
            s.mostlyHiddenShare = UiFields.Slider("Mostly hidden under, %",
                "An object seen at fewer of its points than this is listed as mostly hidden.", s.mostlyHiddenShare * 100f, 0f, 100f) / 100f;
        }

        // The folds' headers while closed: what is set inside, so a fold can stay shut.
        static string PlayerSummary(VisibilitySettings s)
        {
            string eyes = $"eye {s.eyeHeight:0.##} m";
            if (s.crouchEyeHeight > 0f) eyes += $", crouch {s.crouchEyeHeight:0.##}";
            if (s.jumpHeight > 0f) eyes += $", jump {s.jumpHeight:0.##}";
            return $"{eyes}; radius {s.playerRadius:0.##} m; view {(s.maxDistance > 0f ? s.maxDistance.ToString("0.##") + " m" : "unlimited")}";
        }

        string PlacesSummary(VisibilitySettings s)
        {
            var on = new List<string>
            {
                s.denserAtEdges ? $"{s.edgeSpacing:0.##}–{s.viewpointSpacing:0.##} m" : $"grid {s.viewpointSpacing:0.##} m"
            };
            if (s.walkIntoRooms) on.Add("rooms");
            if (s.parkour) on.Add($"parkour {s.climbHeight:0.##}/{s.jumpGap:0.##}/{s.dropHeight:0.##} m");
            var layout = preview.Layout;
            if (state.showEyes && layout != null && preview.Error == null)
                on.Add($"{(preview.Shows(s) && !preview.Busy ? "" : "≈ ")}{layout.places.Length:N0} places");
            else if (state.showEyes && preview.Busy) on.Add("reading…");
            return string.Join(", ", on);
        }

        static string ObjectsSummary(VisibilitySettings s)
        {
            string text = $"{LayerNames(s.layers)}; mostly hidden under {s.mostlyHiddenShare * 100f:0.#}%";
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
        static string BlockersSummary(VisibilitySettings s)
        {
            var on = new List<string>();
            if (s.cutoutOccludes) on.Add("cutout blocks but its holes");
            if (s.terrainOccludes) on.Add("terrain blocks");
            if (s.glassClear) on.Add("glass clear");
            if (s.doorsOpen) on.Add("doors open");
            return on.Count == 0 ? "everything blocks" : string.Join(", ", on);
        }

        static void DrawBlockers(VisibilitySettings s)
        {
            s.cutoutOccludes = UiFields.Check("Cutout blocks the view",
                "Alpha-cutout materials (foliage, fences, grates) block lines of sight except through their holes: where the alpha of " +
                "their texture (the shader's main texture) times their colour's is under their cutoff, as the GPU clips them. A material " +
                "is cutout in the alpha-test queue, or with alpha clipping turned on (_AlphaClip, _ALPHATEST_ON, a TransparentCutout " +
                "tag) whatever its queue, so a custom shader is read too. Off: they never block. Transparent ones never do.", s.cutoutOccludes);
            s.terrainOccludes = UiFields.Check("Terrain blocks the view", "The terrains' heightmaps, at most 512 quads a side.", s.terrainOccludes);
            s.glassClear = UiFields.Check("Glass does not block",
                "Windows: a material that is glass by Project Settings ▸ Mesh Lab ▸ Light Probes: Scene (glass words, transparent queue), " +
                "or set up as transparent (URP / HDRP surface type, RenderType tag) whatever its queue, does not block the view.", s.glassClear);
            s.doorsOpen = UiFields.Check("Doors are open",
                "An object whose name or a parent's has a word starting with a door word below, or that carries a component of " +
                "Probe at Centre in Project Settings (a network door), blocks neither the view nor the walk of a NavMesh built " +
                "from the colliders. It is still judged itself.", s.doorsOpen);
            if (s.doorsOpen)
                s.doorWords = UiFields.Words("Door words", "Comma separated, case ignored: \"door\" takes Door_01, Doors, DoorLeft, not Indoor.", s.doorWords);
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
                s.maxViewpoints = Mathf.Max(100, UiFields.Int("Place limit", "More places than this and the spacing is widened until they fit.", s.maxViewpoints));
                s.samplesPerObject = Mathf.Clamp(UiFields.Int("Points per object",
                    "Points spread over each object's surface by area. More catches a small visible corner of a large object.", s.samplesPerObject), 1, 512);
                s.backFaces = UiFields.Check("Back faces count", "A face seen from behind counts as seen (double-sided materials, foliage cards).", s.backFaces);
                s.render = UiFields.Check("Render on the GPU",
                    "Renders the six views of every eye on the GPU first, as occlusion-culling bakers do: an object no view shows is checked " +
                    "from its 256 nearest eyes first; the others start with eyes that showed them. If no surface point is seen, all remaining " +
                    "eyes in reach are checked before Never seen. Off, or without compute shaders: rays alone.", s.render);
                if (s.render)
                    s.renderSize = Mathf.Clamp(UiFields.Int("View size, px",
                        "Pixels a side of each of the six views. An object narrower than 3 pixels from its nearest eye is checked by rays anyway.", s.renderSize), 32, 1024);
                if (s.render)
                    s.trustViews = UiFields.Check("Trust the views",
                        "An object no view shows is tried from its 256 nearest eyes only and called Never seen when none sees it, " +
                        "instead of from every eye in reach. Far faster on a large level, where that proof takes most of the time; " +
                        "a sliver seen only from far away through a gap no pixel caught is then missed. Narrow objects, glass and " +
                        "open doors are still checked from every eye.", s.trustViews);
            });
        }

        void DrawRun()
        {
            if (!Running)
            {
                if (UiActions.Primary("Calculate", CalculateTooltip, JobBlockedBy)) Later(Start);
            }
            else
                UiStatus.Line(UiState.Running, (removing ? "Saving prefab variants" : "Calculating") +
                    ": the progress and Cancel are in the strip at the bottom of the window.");
            UiStatus.Message(statusIsError ? UiState.Error : UiState.Ok, status);
            if (Running) return;
            if (resultScene != null)
                foreach (var note in resultScene.notes)
                    UiStatus.Message(UiState.Warning, note);
            if (results != null && stale)
                UiStatus.Message(UiState.Stale, "The scene changed since this result was calculated: it is listed as it was, and turning renderers off waits for Calculate.");
        }

        // The run's bar: the read's phase from the job's progress, then the calculation's own counts.
        string RunWords => task != null
            ? $"{progress.stage}  {progress.done}/{progress.total}  {progress.rays:N0} rays"
            : UvProgress.Current.phase;

        // Top to bottom: which states and names are listed, the filter, what the Scene view shows, what to do with the
        // listed objects, the list, whom the selected object was seen by. Every row fits the pane beside the settings
        // in the narrowest window.
        void DrawResults()
        {
            bool changed = false;
            using (new EditorGUILayout.HorizontalScope())
            {
                changed |= UiActions.Chip(ref state.showHidden, $"Never seen ({hiddenCount})",
                    "Lists the objects no place saw.", VisibilityPalette.Ui(VisibilityState.Hidden));
                changed |= UiActions.Chip(ref state.showMostly, $"Mostly hidden ({mostlyCount})",
                    "Lists the objects seen at fewer of their points than Mostly hidden under.", VisibilityPalette.Ui(VisibilityState.MostlyHidden));
                changed |= UiActions.Chip(ref state.showVisible, $"Visible ({visibleCount})",
                    "Lists the objects the player sees.", VisibilityPalette.Ui(VisibilityState.Visible));
                GUILayout.FlexibleSpace();
                string filter = UiFields.Search(state.filter);
                if (filter != state.filter) { state.filter = filter; changed = true; }
            }
            changed |= DrawFilter();
            if (changed) { listDirty = true; SceneView.RepaintAll(); }
            if (listDirty) RebuildList();

            UiFlow.Toolbars(UiColumns.ResultWidth, DrawSceneLayers, DrawListActions);
            DrawRemoveHidden();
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

        // What is done with the listed objects.
        void DrawListActions()
        {
            string none = listed.Count == 0 ? "Nothing is listed." : null;
            if (UiActions.Button($"Select Listed ({listed.Count})", "Selects the listed objects in the Hierarchy.", UiRole.Neutral, none,
                    GUILayout.ExpandWidth(false)))
                SelectListed();
            if (UiActions.Button($"Export ({listed.Count})…", "Writes the listed objects to a file, as listed (states, name, filter, order): " +
                    "CSV for a spreadsheet or JSON for a script.", UiRole.Neutral, none, GUILayout.ExpandWidth(false)))
                ExportMenu(false);
            if (UiActions.Button("Turn Off Listed Renderers…", "Turns off the renderers of the listed objects, after a question and with Undo. " +
                    "Their GameObjects and colliders stay on.", UiRole.Apply, none ?? TurnOffBlockedBy(), GUILayout.ExpandWidth(false)))
                TurnOffListed();
        }

        // Under the list's actions, at the right: the one that changes assets.
        void DrawRemoveHidden()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.FlexibleSpace();
                string blocked = listedHidden == 0 ? "No listed object is Never seen." : TurnOffBlockedBy() ?? JobBlockedBy;
                if (UiActions.Button($"Remove Never Seen ({listedHidden}), Save Prefab Variants…",
                        "Takes the meshes of the listed Never seen objects out of their prefabs' instances for good, after a question. " +
                        "For each prefab a Prefab Variant named <Prefab>" + HiddenMeshVariants.Suffix + " is saved beside it, without those meshes and " +
                        "with its LOD Groups listing what is left, and the scene's instances that hide the same meshes become instances of it " +
                        "(Undo swaps them back). The prefab itself does not change. Mostly hidden and Visible objects are left, and so are " +
                        "meshes that are in no prefab.", UiRole.Apply, blocked, GUILayout.ExpandWidth(false)))
                    Later(RemoveHidden);
            }
        }

        // The listed Never seen objects' meshes removed in Prefab Variants of their prefabs (HiddenMeshVariants), as the
        // tab's job: a variant a step, the editor live meanwhile.
        void RemoveHidden()
        {
            if (!IsActive || stale || Running) return;
            if (listDirty) RebuildList();
            var never = listed.FindAll(r => r.state == VisibilityState.Hidden);
            var hidden = new List<Renderer>();
            // What the parts of a LODGroup share goes only with every part of it, and a part turned off by hand is not one
            // nobody sees.
            foreach (var (_, own) in RenderersOf(never, false, renderer => true, offCounts: false)) hidden.AddRange(own);
            if (hidden.Count == 0) { SetStatus("No listed object is Never seen.", false); return; }
            if (!UiDialogs.Ask("Remove never seen meshes",
                    $"Remove {hidden.Count} mesh(es) of {never.Count} Never seen object(s)?\n\n" +
                    "Each prefab gets a Prefab Variant named <Prefab>" + HiddenMeshVariants.Suffix + " beside it, without these meshes and with its " +
                    "LOD Groups updated, and the scene's instances become instances of it. The prefabs themselves do not change; " +
                    "Undo swaps the instances back, and the saved variants stay in the project.\n\n" +
                    "Never seen means no surface sample was visible from any sampled eye.",
                    "Remove and Save", "Cancel"))
                return;
            var report = new HiddenMeshVariants.Report();
            var job = new UiJob(ToolName).InSlices("Saving prefab variants", () => HiddenMeshVariants.Run(hidden, report))
                .Then((outcome, error) => Removed(report, outcome, error));
            removing = true;
            if (Run(job)) SetStatus("Saving prefab variants…", false);
            else
            {
                removing = false;
                SetStatus(JobBlockedBy ?? "The removal could not start.", true);
            }
        }

        void Removed(HiddenMeshVariants.Report report, UiJobOutcome outcome, Exception error)
        {
            removing = false;
            // The instances swapped lost their hidden objects: the rows of those are gone with them.
            byObject = null;
            listDirty = true;
            string words = report.Words();
            if (outcome == UiJobOutcome.Cancelled) words = "Cancelled. " + words;
            else if (outcome == UiJobOutcome.Failed) words = (error?.Message ?? "The removal failed.") + " " + words;
            UvtLog.Info("[Visibility] " + words + (report.paths.Count > 0 ? " " + string.Join(", ", report.paths) : ""));
            SetStatus(words, outcome == UiJobOutcome.Failed || report.problems.Count > 0);
            SceneView.RepaintAll();
        }

        // Why renderers cannot be turned off now; null when they can. Turning back on is always allowed.
        string TurnOffBlockedBy()
        {
            if (Running) return "A calculation is running.";
            return stale ? "The scene changed since this result was calculated: press Calculate." : null;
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
                () => UiFields.Range("Seen, %", "The share of the object's points an eye saw: from, to.", ref state.minSeen, ref state.maxSeen, 0f, 100f),
                () => state.minTriangles = Mathf.Max(0, UiFields.Int("Triangles at least", "0: any.", state.minTriangles)),
                () => UiFields.NumberRow("Size, m", "The largest side of the object's bounds: from, to (0: no limit).", () =>
                {
                    state.minSize = Mathf.Max(0f, UiFields.Number("From", state.minSize));
                    state.maxSize = Mathf.Max(0f, UiFields.Number("To", state.maxSize));
                }),
                () => state.maxNearest = Mathf.Max(0f, UiFields.Float("Seen from within, m",
                    "Only objects an eye saw from at most this far (the nearest that saw them). 0: any; never seen objects pass.", state.maxNearest)),
                () => state.underGroundOnly = UiFields.Check("Under the ground only",
                    "Never seen objects with a place over them and no floor of a lower storey beneath (sunk under the ground).", state.underGroundOnly),
                () => clear = UiActions.Row("Clear", "Every object of the listed states passes again.", UiTheme.DefaultsWidth, UiRole.Neutral,
                    set == null ? "No filter is set." : null));
            if (!clear) return;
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
            if (state.minSeen > 0f || state.maxSeen < 100f) parts.Add($"seen {state.minSeen:0}–{state.maxSeen:0}%");
            if (state.minTriangles > 0) parts.Add($"from {state.minTriangles:N0} triangles");
            if (state.maxSize > 0f) parts.Add($"size {state.minSize:0.##}–{state.maxSize:0.##} m");
            else if (state.minSize > 0f) parts.Add($"size from {state.minSize:0.##} m");
            if (state.maxNearest > 0f) parts.Add($"seen from within {state.maxNearest:0.##} m");
            if (state.underGroundOnly) parts.Add("under the ground only");
            return parts.Count == 0 ? null : string.Join(", ", parts);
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
            return !state.underGroundOnly || r.state == VisibilityState.Hidden && r.underGround;
        }

        void RebuildList()
        {
            listDirty = false;
            listed.Clear();
            listedSet.Clear();
            listedHidden = 0;
            if (results == null) return;
            string filter = state.filter?.Trim() ?? "";
            foreach (var r in results)
            {
                if (r.target.gameObject == null) continue;
                if (!Shown(r.state) || !Passes(r)) continue;
                if (filter.Length > 0 && r.target.path.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0) continue;
                listed.Add(r);
                if (r.state == VisibilityState.Hidden) listedHidden++;
            }
            UiSort sort = state.sort;
            listed.Sort((a, b) => Compare(a, b, sort));
            listedSet.UnionWith(listed);
        }

        // The list's own order: the hidden first, then by the share seen, the largest objects first within.
        static int OwnOrder(VisibilityResult a, VisibilityResult b)
        {
            int c = a.state.CompareTo(b.state);
            if (c != 0) return c;
            c = a.Share.CompareTo(b.Share);
            return c != 0 ? c : b.target.triangleCount.CompareTo(a.target.triangleCount);
        }

        static int ByColumn(VisibilityResult a, VisibilityResult b, string column)
        {
            switch (column)
            {
                case StateTitle: return a.state.CompareTo(b.state);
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

        bool Shown(VisibilityState which)
        {
            switch (which)
            {
                case VisibilityState.Hidden: return state.showHidden;
                case VisibilityState.MostlyHidden: return state.showMostly;
                default: return state.showVisible;
            }
        }

        // Only the rows in view are drawn: a level lists thousands.
        void DrawList()
        {
            if (UiList.Header(ref state.sort, (StateTitle, StateColumn, true), (ObjectTitle, 0f, true), (SeenTitle, ShareColumn, true), (TrisTitle, CountColumn, true),
                    (null, RowActionsColumn, false)))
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
                UiStatus.Text(VisibilityPalette.Ui(r.state), StateWords(r), StateColumn);
                bool off = !AnyRendererOn(r.target);
                var content = new GUIContent(go == null ? "(destroyed)" : (off ? "(off) " : "") + r.target.name, r.target.path);
                if (GUILayout.Button(content, EditorStyles.label, GUILayout.MinWidth(UiTheme.NumberWidth), GUILayout.ExpandWidth(true)) && go != null)
                {
                    UiKeys.Claim(ListKeysName);
                    picked = r;
                    Selection.activeGameObject = go;
                    EditorGUIUtility.PingObject(go);
                }
                GUILayout.Label($"{r.Share * 100f:0}%", GUILayout.Width(ShareColumn));
                GUILayout.Label(r.target.triangleCount.ToString("N0"), GUILayout.Width(CountColumn));
                string gone = go == null ? "The object was destroyed." : null;
                if (UiActions.Row("Frame", "Selects the object and frames it in the Scene view.", UiTheme.RowButtonWidth, UiRole.Neutral, gone))
                {
                    picked = r;
                    Frame(r);
                }
                // Turning back on is always allowed; turning off only by a result that still describes the scene.
                string tooltip = off ? "Turns the object's renderers back on." : "Turns the object's renderers off, with Undo. Its colliders stay.";
                if (UiActions.Row(off ? "On" : "Off", tooltip, UiTheme.RowButtonWidth, UiRole.Neutral, gone ?? (off ? null : TurnOffBlockedBy())))
                    SetRenderers(new[] { r }, off, off ? "Turn renderers on" : "Turn hidden renderers off");
            }
        }

        static string StateWords(VisibilityResult r)
        {
            if (r.state == VisibilityState.Hidden) return r.underGround ? "Under the ground" : "Never seen";
            return r.state == VisibilityState.MostlyHidden ? "Mostly hidden" : "Visible";
        }

        static bool AnyRendererOn(VisibilityTarget target)
        {
            foreach (var r in target.renderers)
                if (r != null && r.enabled) return true;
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

        void TurnOffListed()
        {
            if (stale || Running) return;
            int renderers = 0, never = 0, mostly = 0, visible = 0;
            foreach (var r in listed)
            {
                if (r.state == VisibilityState.Hidden) never++;
                else if (r.state == VisibilityState.MostlyHidden) mostly++;
                else visible++;
            }
            foreach (var (_, own) in RenderersOf(listed, false, renderer => renderer.enabled)) renderers += own.Count;
            if (renderers == 0) { SetStatus("The listed objects' renderers are already off.", false); return; }
            if (!UiDialogs.Ask("Turn off renderers",
                    $"Turn off {renderers} renderer(s) of {listed.Count} listed object(s)?\n\n" +
                    $"{never} Never seen, {mostly} Mostly hidden, {visible} Visible. Never seen means no surface sample was visible from any sampled eye.\n\n" +
                    "Their GameObjects and colliders stay on; Undo turns them back on.",
                    "Turn Off", "Cancel"))
                return;
            SetRenderers(listed, false, "Turn hidden renderers off");
        }

        void SetRenderers(IReadOnlyList<VisibilityResult> which, bool on, string undoName)
        {
            // Check at the mutation boundary as well as in the UI: bulk and row actions must never consume a stale or
            // unfinished calculation. Hidden results have already exhausted their remaining eyes in VisibilityAnalysis.
            if (!on && (stale || Running)) return;
            var renderers = new List<Renderer>();
            // Each object's renderers this toggle changes: what the record of the turned off keeps.
            var changed = RenderersOf(which, on, renderer => renderer.enabled != on);
            foreach (var (_, own) in changed) renderers.AddRange(own);
            if (renderers.Count == 0) return;
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            Undo.RecordObjects(renderers.ToArray(), undoName);
            foreach (var renderer in renderers)
            {
                ownToggles[renderer.GetInstanceID()] = VisibilityScene.ViewSignature(renderer);
                renderer.enabled = on;
                if (PrefabUtility.IsPartOfPrefabInstance(renderer))
                    PrefabUtility.RecordPrefabInstancePropertyModifications(renderer);
            }
            Undo.CollapseUndoOperations(group);
            UvtLog.Info($"[Visibility] {(on ? "Turned on" : "Turned off")} {renderers.Count} renderer(s).");
            RecordToggle(changed, on);
            SceneView.RepaintAll();
            Repaint();
        }

        /// <summary>
        /// Each object's renderers that <paramref name="take"/> chooses, a renderer once. A LODGroup's parts share the later
        /// LODs' renderers that are no part's (VisibilityTarget.groupRest: a mesh merged from the parts): they go with the
        /// first of the LODGroup's parts in <paramref name="which"/>, and only once every part of the LODGroup goes (each is
        /// in <paramref name="which"/> or, when <paramref name="offCounts"/>, has its renderers off already); with
        /// <paramref name="anyPart"/>, with any part (turning back on: a part shown shows the merged mesh too).
        /// </summary>
        List<(VisibilityResult result, List<Renderer> renderers)> RenderersOf(IReadOnlyList<VisibilityResult> which, bool anyPart,
            Predicate<Renderer> take, bool offCounts = true)
        {
            var chosen = new List<(VisibilityResult result, List<Renderer> renderers)>(which.Count);
            var taken = new HashSet<Renderer>();
            HashSet<VisibilityTarget> going = null;
            foreach (var r in which)
            {
                var own = new List<Renderer>();
                TakeInto(own, r.target.renderers, take, taken);
                var rest = r.target.groupRest;
                if (rest != null && rest.Length > 0)
                {
                    if (!anyPart && going == null) going = TargetsOf(which);
                    if (anyPart || EveryPartGoes(r.target, going, offCounts)) TakeInto(own, rest, take, taken);
                }
                chosen.Add((r, own));
            }
            return chosen;
        }

        // The renderers take chooses that no object took before, added to own.
        static void TakeInto(List<Renderer> own, Renderer[] from, Predicate<Renderer> take, HashSet<Renderer> taken)
        {
            foreach (var renderer in from)
                if (renderer != null && take(renderer) && taken.Add(renderer)) own.Add(renderer);
        }

        static HashSet<VisibilityTarget> TargetsOf(IReadOnlyList<VisibilityResult> which)
        {
            var targets = new HashSet<VisibilityTarget>();
            foreach (var r in which) targets.Add(r.target);
            return targets;
        }

        // Whether every part of the part's LODGroup is among going or, when offCounts, has its renderers off already. A
        // LODGroup with a part the run did not judge (its mesh could not be read) keeps what its parts share.
        bool EveryPartGoes(VisibilityTarget part, HashSet<VisibilityTarget> going, bool offCounts)
        {
            if (results == null || part.group == null) return false;
            if (byObject == null) byObject = ByObject(results);
            if (!byObject.TryGetValue(part.group, out var parts)) return false;
            int judged = 0;
            foreach (var other in parts)
            {
                if (other.target.group != part.group) continue;
                judged++;
                if (!going.Contains(other.target) && !(offCounts && !AnyRendererOn(other.target))) return false;
            }
            return judged >= part.groupParts;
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
            if (r.state == VisibilityState.Hidden) text = $"{r.target.name}: no place saw it.";
            else if (r.seenFrom.Length == 0) text = $"{r.target.name}: seen, but no place that saw it was kept.";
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
            if (state.paint != PaintMode.Off) Paint();
            var oldZ = Handles.zTest;
            Handles.zTest = UnityEngine.Rendering.CompareFunction.Always;
            if (state.showInScene)
            {
                int drawn = 0;
                foreach (var r in listed)
                {
                    if (drawn++ >= SceneBoxLimit) break;
                    if (r.target.gameObject == null) continue;
                    Handles.color = VisibilityPalette.Of(r.state);
                    Handles.DrawWireCube(r.target.bounds.center, r.target.bounds.size);
                }
            }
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

        // The listed objects' judged meshes (a LODGroup's first LOD the analysis took) drawn in their state's colour, a pass per state.
        void Paint()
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
            foreach (VisibilityState which in new[] { VisibilityState.Visible, VisibilityState.MostlyHidden, VisibilityState.Hidden })
            {
                paintMaterial.SetColor("_Color", VisibilityPalette.Fill(which, xray));
                paintMaterial.SetPass(0);
                int drawn = 0;
                foreach (var r in listed)
                {
                    if (drawn >= PaintLimit) break;
                    if (r.state != which || r.target.gameObject == null) continue;
                    drawn++;
                    foreach (var renderer in r.target.judged ?? r.target.renderers)
                    {
                        if (renderer == null || !renderer.enabled) continue;
                        var mesh = renderer is SkinnedMeshRenderer skinned ? Posed(skinned)
                            : renderer.TryGetComponent<MeshFilter>(out var filter) ? filter.sharedMesh : null;
                        if (mesh == null) continue;
                        var matrix = renderer.transform.localToWorldMatrix;
                        for (int sub = 0; sub < mesh.subMeshCount; sub++)
                            Graphics.DrawMeshNow(mesh, matrix, sub);
                    }
                }
            }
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
