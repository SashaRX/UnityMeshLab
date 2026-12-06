// VisibilityTool.cs — the Visibility tab: which objects of the open scenes the player never sees from anywhere they can
// stand. The places come from the baked NavMesh, the eyes over them; each object (a LODGroup, or a renderer) is judged as a
// whole by points on its surface and straight lines to the eyes (VisibilityAnalysis), on a worker so the editor stays
// usable. The list, filtered by state, name, seen share, triangles, size and distance, selects, frames and turns off the
// hidden ones (their renderers, with Undo; colliders stay); the Scene view paints them in their state's colour and boxes them. Nothing in the scene changes until a renderer is turned off by hand.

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
    public sealed class VisibilityTool : IUvTool, IUvToolFullWindow, IUvToolWindowPreferences
    {
        const string PreferencesSection = "Visibility";
        const float RowHeight = 20f;
        const int SceneBoxLimit = 4000;

        static readonly Color HiddenColor = new Color(1f, .3f, .25f), MostlyColor = new Color(1f, .65f, .15f), VisibleColor = new Color(.4f, .85f, .45f);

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
            new GUIContent("Fill through walls", "The listed objects' meshes painted in their state's colour over everything, walls " +
                "and floors included, so hidden objects show from anywhere. A renderer turned off is not painted."),
        };
        static readonly GUIContent BoxesLabel = new GUIContent("Boxes", "A wire box in the state's colour around each listed object, drawn through walls.");
        static readonly GUIContent PlacesLabel = new GUIContent("Places", "A line from each place on the NavMesh up to eye height: the places for the settings as they " +
            "are, yellow where they are denser (at walls, corners, doorways, ledges), blue in the open.");
        static readonly GUIContent SeenFromLabel = new GUIContent("Who sees it", "Select a listed object (in the list or the Hierarchy): " +
            "the places whose eyes saw it are marked in the Scene view, with lines to it. A point stops at the first eye that sees it, " +
            "so these are the places found, not every one; with Render on the GPU, also those whose views showed it.");
        static readonly Color SeenFromColor = new Color(1f, .9f, .2f);
        const int SeenFromLimit = 2000;
        const int PaintLimit = 6000;
        // Released with the posed meshes when the tab goes away or scripts reload (HideAndDontSave is never unloaded).
        Material paintMaterial;
        // A skinned renderer's posed mesh for the paint, baked once as the analysis did (its sharedMesh is the bind pose).
        readonly Dictionary<SkinnedMeshRenderer, Mesh> paintPosed = new Dictionary<SkinnedMeshRenderer, Mesh>();

        readonly State state = MeshLabWindowPreferences.Load<State>(PreferencesSection);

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
        bool reloadLocked, active;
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
        // renderer on its root that is in no LOD are two results of one object: the first listed counts, and the row clicked
        // (picked) wins while it is listed. listedSet: the listed ones, rebuilt with the list.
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
        string status = "";
        bool statusIsError;
        Vector2 scroll;
        float listViewHeight = 300f;

        public string ToolName => "Visibility";
        public string ToolId => "visibility";
        public int ToolOrder => 65;
        public Action RequestRepaint { get; set; }

        public void OnActivate(UvToolContext ctx, UvCanvasView canvas)
        {
            active = true;
            SceneChanges(OnSceneChanged, true);
            SelectionChanges(OnSelectionChanged, true);
            AssemblyReloadEvents.beforeAssemblyReload -= DropPaint;
            AssemblyReloadEvents.beforeAssemblyReload += DropPaint;
            Updates(PreviewStep, true);
            SceneView.RepaintAll();
        }

        // A run does not outlive the tab: it holds script reloads off and nothing would show its progress. Cancel only asks;
        // Poll ends the run (and lets reloads go) once the worker has actually stopped.
        public void OnDeactivate()
        {
            active = false;
            if (task != null) Cancel();
            SceneChanges(OnSceneChanged, false);
            SelectionChanges(OnSelectionChanged, false);
            Updates(PreviewStep, false);
            // The walking may change while the tab is away; it is read again when it comes back.
            preview.Refresh();
            // Changes while the tab is away are not watched: a result kept over that is stale.
            if (results != null) stale = true;
            AssemblyReloadEvents.beforeAssemblyReload -= DropPaint;
            DropPaint();
            SaveWindowPreferences();
            SceneView.RepaintAll();
        }

        public void SaveWindowPreferences() => MeshLabWindowPreferences.Save(PreferencesSection, state);
        public void OnRefresh() { /* The tab works on the open scenes, not on the LODGroup context. */ }
        public void OnDrawSidebar() { /* Controls occupy the full window body. */ }
        public void OnDrawToolbarExtra() { /* No mesh canvas toolbar. */ }
        public void OnDrawStatusBar() { /* The status line is part of the tab. */ }
        public void OnDrawCanvasOverlay(UvCanvasView canvas, float cx, float cy, float sz) { /* No mesh canvas. */ }
        public IEnumerable<UvCanvasView.FillModeEntry> GetFillModes() => Array.Empty<UvCanvasView.FillModeEntry>();

        // ── Run ──

        void Start()
        {
            if (!active || task != null) return;
            runSettings = state.settings.Clone();
            VisibilityScene scene;
            string error;
            try
            {
                EditorUtility.DisplayProgressBar("Visibility", "Reading the open scenes", 0f);
                scene = VisibilityScene.Capture(runSettings, preview.Current(runSettings), out error);
            }
            catch (Exception ex)
            {
                scene = null;
                error = ex.Message;
                UvtLog.Error("[Visibility] " + ex);
            }
            finally { EditorUtility.ClearProgressBar(); }
            if (scene == null)
            {
                SetStatus(error, true);
                return;
            }

            running = scene;
            runStale = false;
            ownToggles.Clear();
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
            cancel?.Cancel();
            SetStatus("Cancelling…", false);
        }

        // A change during the run: the result it gives is stale from the start.
        bool runStale;

        void OnSceneChanged(ref ObjectChangeEventStream stream)
        {
            bool watched = task != null || (results != null && !stale) || (preview.Walking != null && !preview.Outdated) || preview.Failed;
            if (!watched || !VisibilityScene.Outdated(ref stream, ownToggles)) return;
            preview.SceneChanged();
            if (task == null && (results == null || stale)) { RequestRepaint?.Invoke(); return; }
            // The result shown goes stale either way; a run in flight gives a stale one too.
            if (results != null) stale = true;
            if (task != null) runStale = true;
            RequestRepaint?.Invoke();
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
                if (now - lastRepaint > .2) { lastRepaint = now; RequestRepaint?.Invoke(); }
                return;
            }
            var finished = task;
            var scene = running;
            long rays = progress.rays;
            int byRender = progress.byRender;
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
            stale = runStale || !active;
            resultScene = scene;
            resultSettings = runSettings;
            eyeLines = null;
            byObject = null;
            listedSet.Clear();
            picked = null;
            seenFor = null;
            listDirty = true;
            Count();
            string rendered = byRender > 0 ? $", {byRender} shown in no rendered view, verified from all eyes in reach" : "";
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
            RequestRepaint?.Invoke();
        }

        // The place preview, from the editor update while the tab is shown: it follows the settings while Places is on and no
        // run is in flight.
        void PreviewStep()
        {
            if (!active || !state.showEyes || task != null) return;
            if (!preview.Step(state.settings)) return;
            RequestRepaint?.Invoke();
            SceneView.RepaintAll();
        }

        // The editor's update and delayed calls are static: the tab joins and leaves them here, never twice.
        static void Updates(EditorApplication.CallbackFunction step, bool on)
        {
            EditorApplication.update -= step;
            if (on) EditorApplication.update += step;
        }

        static void Later(EditorApplication.CallbackFunction call) => EditorApplication.delayCall += call;

        void SetStatus(string text, bool error)
        {
            status = text ?? "";
            statusIsError = error;
            RequestRepaint?.Invoke();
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

        // ── Layout: the settings in a column on the left, the result on the right; a narrow window stacks them. ──

        const float SettingsWidth = 340f, StackBelowWidth = 760f, PaneGap = 6f;
        static readonly Color CalculateColor = new Color(.35f, .75f, 1f);
        const float CalculateHeight = 30f;
        static readonly GUIContent AboutLabel = new GUIContent("Finds the objects the player never sees.  (?)",
            "Eyes stand over the places the player walks (the NavMesh), and each object (a LODGroup or a renderer) is seen when a straight " +
            "line from a point on its surface reaches an eye. Glass, transparent and cutout materials and open doors do not block the view " +
            "by default, so a mistake leans to \"visible\". Nothing changes in the scene until you turn renderers off in the result (with Undo).");
        Vector2 settingsScroll;

        public void OnDrawWindowContent()
        {
            if (EditorGUIUtility.currentViewWidth < StackBelowWidth)
            {
                settingsScroll = EditorGUILayout.BeginScrollView(settingsScroll);
                DrawSettingsColumn();
                EditorGUILayout.Space(4);
                DrawResultPane();
                EditorGUILayout.EndScrollView();
                return;
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUILayout.VerticalScope(GUILayout.Width(SettingsWidth)))
                {
                    settingsScroll = EditorGUILayout.BeginScrollView(settingsScroll);
                    DrawSettingsColumn();
                    EditorGUILayout.EndScrollView();
                }
                GUILayout.Space(PaneGap);
                using (new EditorGUILayout.VerticalScope())
                    DrawResultPane();
            }
        }

        // Top to bottom: what the tab does, the settings, Calculate, the run's state and notes.
        void DrawSettingsColumn()
        {
            GUILayout.Label(AboutLabel, EditorStyles.wordWrappedMiniLabel);
            var s = state.settings;
            float labelWidth = EditorGUIUtility.labelWidth;
            EditorGUIUtility.labelWidth = UiFields.LabelWidth;
            try
            {
                using (new EditorGUI.DisabledScope(task != null))
                {
                    UiSection.Draw("Player", () => DrawPlayer(s));
                    UiSection.Draw("Places", () => DrawPlaces(s));
                    UiSection.Draw("Objects", () => DrawObjects(s));
                    if (UiSection.Fold(ref state.showBlockers, "What blocks the view", BlockersSummary(s)))
                        UiSection.Draw(null, () => DrawBlockers(s));
                    DrawTuning(s);
                }
            }
            finally { EditorGUIUtility.labelWidth = labelWidth; }
            EditorGUILayout.Space(4);
            DrawRun();
        }

        void DrawResultPane()
        {
            if (results != null)
            {
                DrawResults();
                return;
            }
            if (task != null) return;
            EditorGUILayout.HelpBox(state.showEyes
                ? "Press Calculate. The places drawn in the Scene view are the ones the run takes."
                : "Press Calculate. Show in Scene view, under Places, draws the places the run takes before it starts.", MessageType.None);
        }

        static void DrawPlayer(VisibilitySettings s)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                UiFields.Label("Eye height, m", "Stand: the eye over the NavMesh, lowered under a ceiling. Crouch: another eye over each place, " +
                    "0 when the player does not crouch. Jump: another eye, the standing one at the top of a jump, 0 when the player does not jump.", UiFields.RowLabelWidth);
                s.eyeHeight = Mathf.Max(.05f, UiFields.Number("Stand", s.eyeHeight));
                s.crouchEyeHeight = Mathf.Max(0f, UiFields.Number("Crouch", s.crouchEyeHeight));
                s.jumpHeight = Mathf.Max(0f, UiFields.Number("Jump", s.jumpHeight));
                GUILayout.FlexibleSpace();
            }
            s.maxDistance = Mathf.Max(0f, UiFields.Float("Max view distance, m", "0: no limit.", s.maxDistance));
        }

        // Where the player stands: the places, shown live in the Scene view.
        void DrawPlaces(VisibilitySettings s)
        {
            s.denserAtEdges = UiFields.Toggle("Denser at edges",
                "What the player sees changes fastest by walls, corners, doorways and ledges, and barely in the open: places stand closer " +
                "there and further apart in the open, so a run takes fewer places for the same findings. Off: one grid.", s.denserAtEdges);
            if (s.denserAtEdges)
                using (new EditorGUILayout.HorizontalScope())
                {
                    UiFields.Label("Spacing, m", "At edges: metres between places at an edge of the walking. In the open: the most, reached half a " +
                        "metre of gap per metre away from an edge. Smaller finds more, slower.", UiFields.RowLabelWidth);
                    s.edgeSpacing = Mathf.Max(.25f, UiFields.Number("Edges", s.edgeSpacing));
                    s.viewpointSpacing = Mathf.Max(.25f, UiFields.Number("Open", s.viewpointSpacing));
                    s.edgeSpacing = Mathf.Min(s.edgeSpacing, s.viewpointSpacing);
                    GUILayout.FlexibleSpace();
                }
            else
                s.viewpointSpacing = Mathf.Max(.25f, UiFields.Float("Spacing, m",
                    "Metres between two places the player stands on, one grid over the NavMesh. Smaller finds more, slower.", s.viewpointSpacing));
            s.walkIntoRooms = UiFields.Toggle("Walk into rooms",
                "The level's NavMesh (a bots' A* graph, a bake) often stops at a building's door. A NavMesh is also built from the " +
                "colliders, the doors open, and its pieces that join the level's walking add places: the rooms behind the doors. " +
                "A piece that never joins it (a roof) is left out.", s.walkIntoRooms);
            bool show = UiFields.Toggle("Show in Scene view",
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
                if (preview.Outdated && GUILayout.Button(new GUIContent("Refresh", "The scene changed since the places were read: read them again."),
                    EditorStyles.miniButton, GUILayout.Width(UiFields.NumberWidth)))
                {
                    preview.Refresh();
                    Updates(PreviewStep, true);
                }
            }
        }

        static void DrawObjects(VisibilitySettings s)
        {
            s.layers = UiFields.Layers("Layers", "Objects on these layers are judged and block the view.", s.layers);
            s.staticOnly = UiFields.Toggle("Static only", "Only objects with a static flag are judged; the others still block the view.", s.staticOnly);
            s.mostlyHiddenShare = UiFields.Slider("Mostly hidden under, %",
                "An object seen at fewer of its points than this is listed as mostly hidden.", s.mostlyHiddenShare * 100f, 0f, 100f) / 100f;
        }

        // The blockers' fold header: what is on, so the fold can stay shut.
        static string BlockersSummary(VisibilitySettings s)
        {
            var on = new List<string>();
            if (s.cutoutOccludes) on.Add("cutout blocks");
            if (s.terrainOccludes) on.Add("terrain blocks");
            if (s.glassClear) on.Add("glass clear");
            if (s.doorsOpen) on.Add("doors open");
            return on.Count == 0 ? "everything blocks" : string.Join(", ", on);
        }

        static void DrawBlockers(VisibilitySettings s)
        {
            s.cutoutOccludes = UiFields.Toggle("Cutout blocks the view",
                "Alpha-cutout materials (foliage, fences) block lines of sight. Transparent ones never do.", s.cutoutOccludes);
            s.terrainOccludes = UiFields.Toggle("Terrain blocks the view", "The terrains' heightmaps, at most 512 quads a side.", s.terrainOccludes);
            s.glassClear = UiFields.Toggle("Glass does not block",
                "Windows: a material that is glass by Project Settings ▸ Mesh Lab ▸ Light Probes: Scene (glass words, transparent queue), " +
                "or set up as transparent (URP / HDRP surface type, RenderType tag) whatever its queue, does not block the view.", s.glassClear);
            s.doorsOpen = UiFields.Toggle("Doors are open",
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
                && s.render == d.render && s.renderSize == d.renderSize;
            void Reset()
            {
                s.maxViewpoints = d.maxViewpoints;
                s.samplesPerObject = d.samplesPerObject;
                s.backFaces = d.backFaces;
                s.render = d.render;
                s.renderSize = d.renderSize;
            }
            if (!UiSection.Tuning(ref state.showTuning, isDefault, Reset)) return;
            UiSection.Draw(null, () =>
            {
                s.maxViewpoints = Mathf.Max(100, UiFields.Int("Place limit", "More places than this and the spacing is widened until they fit.", s.maxViewpoints));
                s.samplesPerObject = Mathf.Clamp(UiFields.Int("Points per object",
                    "Points spread over each object's surface by area. More catches a small visible corner of a large object.", s.samplesPerObject), 1, 512);
                s.backFaces = UiFields.Toggle("Back faces count", "A face seen from behind counts as seen (double-sided materials, foliage cards).", s.backFaces);
                s.render = UiFields.Toggle("Render on the GPU",
                    "Renders the six views of every eye on the GPU first, as occlusion-culling bakers do: an object no view shows is checked " +
                    "from its 256 nearest eyes first; the others start with eyes that showed them. If no surface point is seen, all remaining " +
                    "eyes in reach are checked before Never seen. Off, or without compute shaders: rays alone.", s.render);
                if (s.render)
                    s.renderSize = Mathf.Clamp(UiFields.Int("View size, px",
                        "Pixels a side of each of the six views. An object narrower than 3 pixels from its nearest eye is checked by rays anyway.", s.renderSize), 32, 1024);
            });
        }

        // The settings' fields at fixed widths (a label, a number, a slider, a popup), never stretched to the window.
        static class UiFields
        {
            // A label; a number; a slider or a popup after a label; a row of short numbers, its label and each one's.
            internal const float LabelWidth = 150f, NumberWidth = 64f, FieldWidth = 180f, RowLabelWidth = 92f, SmallLabelWidth = 38f,
                SmallNumberWidth = 34f, CheckWidth = 16f;

            internal static void Label(string label, string tooltip, float width = LabelWidth) =>
                GUILayout.Label(new GUIContent(label, tooltip), GUILayout.Width(width));

            // A short number with a small label in a row of several (Stand / Crouch / Jump).
            internal static float Number(string label, float value)
            {
                GUILayout.Label(label, EditorStyles.miniLabel, GUILayout.Width(SmallLabelWidth));
                return EditorGUILayout.FloatField(value, GUILayout.Width(SmallNumberWidth));
            }

            internal static float Float(string label, string tooltip, float value)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    Label(label, tooltip);
                    value = EditorGUILayout.FloatField(value, GUILayout.Width(NumberWidth));
                    GUILayout.FlexibleSpace();
                }
                return value;
            }

            internal static int Int(string label, string tooltip, int value)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    Label(label, tooltip);
                    value = EditorGUILayout.IntField(value, GUILayout.Width(NumberWidth));
                    GUILayout.FlexibleSpace();
                }
                return value;
            }

            internal static bool Toggle(string label, string tooltip, bool value)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    Label(label, tooltip);
                    value = EditorGUILayout.Toggle(value, GUILayout.Width(CheckWidth));
                    GUILayout.FlexibleSpace();
                }
                return value;
            }

            internal static float Slider(string label, string tooltip, float value, float min, float max)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    Label(label, tooltip);
                    value = EditorGUILayout.Slider(value, min, max, GUILayout.Width(FieldWidth));
                    GUILayout.FlexibleSpace();
                }
                return value;
            }

            internal static int Layers(string label, string tooltip, int mask)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    Label(label, tooltip);
                    mask = LayerMaskField(mask);
                    GUILayout.FlexibleSpace();
                }
                return mask;
            }

            internal static List<string> Words(string label, string tooltip, List<string> words)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    Label(label, tooltip);
                    words = WordList(words);
                    GUILayout.FlexibleSpace();
                }
                return words;
            }

            static List<string> WordList(List<string> words)
            {
                string joined = words == null ? "" : string.Join(", ", words);
                string edited = EditorGUILayout.DelayedTextField(joined, GUILayout.Width(FieldWidth));
                if (edited == joined) return words ?? new List<string>();
                var result = new List<string>();
                foreach (var part in edited.Split(','))
                    if (part.Trim().Length > 0) result.Add(part.Trim());
                return result;
            }

            static int LayerMaskField(int mask)
            {
                var names = UnityEditorInternal.InternalEditorUtility.layers;
                int compact = 0;
                for (int i = 0; i < names.Length; i++)
                    if ((mask & (1 << LayerMask.NameToLayer(names[i]))) != 0) compact |= 1 << i;
                compact = EditorGUILayout.MaskField(compact, names, GUILayout.Width(FieldWidth));
                if (compact == -1) return ~0;
                int result = 0;
                for (int i = 0; i < names.Length; i++)
                    if ((compact & (1 << i)) != 0) result |= 1 << LayerMask.NameToLayer(names[i]);
                return result;
            }
        }

        // A group of settings in a box with its title; a fold with a summary in its header; Fine-tuning with Defaults.
        static class UiSection
        {
            internal const float DefaultsWidth = 70f;

            internal static void Draw(string title, Action body)
            {
                using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                {
                    if (title != null) GUILayout.Label(title, EditorStyles.boldLabel);
                    body();
                }
            }

            internal static bool Fold(ref bool open, string title, string summary)
            {
                open = EditorGUILayout.Foldout(open, new GUIContent(open ? title : $"{title}: {summary}"), true, EditorStyles.foldoutHeader);
                return open;
            }

            internal static bool Tuning(ref bool open, bool isDefault, Action reset)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    open = EditorGUILayout.Foldout(open, isDefault ? "Fine-tuning" : "Fine-tuning (changed)", true, EditorStyles.foldoutHeader);
                    GUILayout.FlexibleSpace();
                    using (new EditorGUI.DisabledScope(isDefault))
                        if (GUILayout.Button("Defaults", EditorStyles.miniButton, GUILayout.Width(DefaultsWidth)))
                            reset();
                }
                return open;
            }
        }

        void DrawRun()
        {
            if (task == null)
            {
                var background = GUI.backgroundColor;
                GUI.backgroundColor = CalculateColor;
                if (GUILayout.Button("Calculate", GUILayout.Height(CalculateHeight)))
                    Later(Start);
                GUI.backgroundColor = background;
            }
            else
                using (new EditorGUILayout.HorizontalScope())
                {
                    var rect = GUILayoutUtility.GetRect(100f, CalculateHeight, GUILayout.ExpandWidth(true));
                    EditorGUI.ProgressBar(rect, progress.Fraction, $"{progress.stage}  {progress.done}/{progress.total}  {progress.rays:N0} rays");
                    if (GUILayout.Button("Cancel", GUILayout.Width(UiFields.NumberWidth), GUILayout.Height(CalculateHeight)))
                        Cancel();
                }
            if (!string.IsNullOrEmpty(status))
                EditorGUILayout.HelpBox(status, statusIsError ? MessageType.Error : MessageType.Info);
            if (task == null && resultScene != null)
                foreach (var note in resultScene.notes)
                    EditorGUILayout.HelpBox(note, MessageType.Warning);
            if (task == null && results != null && stale)
                EditorGUILayout.HelpBox("The scene changed since this result was calculated: it is listed as it was, and turning renderers off waits for Calculate.",
                    MessageType.Warning);
        }

        void DrawResults()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                bool changed = false;
                changed |= Toggle(ref state.showHidden, $"Never seen ({hiddenCount})", HiddenColor);
                changed |= Toggle(ref state.showMostly, $"Mostly hidden ({mostlyCount})", MostlyColor);
                changed |= Toggle(ref state.showVisible, $"Visible ({visibleCount})", VisibleColor);
                GUILayout.FlexibleSpace();
                string filter = EditorGUILayout.TextField(state.filter, EditorStyles.toolbarSearchField, GUILayout.Width(220));
                if (filter != state.filter) { state.filter = filter; changed = true; }
                if (changed) { listDirty = true; SceneView.RepaintAll(); }
            }
            if (DrawFilter()) { listDirty = true; SceneView.RepaintAll(); }
            if (listDirty) RebuildList();

            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label(SceneViewLabel, GUILayout.ExpandWidth(false));
                var paint = PaintButtons(state.paint);
                GUILayout.Space(8);
                bool scene = GUILayout.Toggle(state.showInScene, BoxesLabel, EditorStyles.miniButtonLeft, GUILayout.ExpandWidth(false));
                bool eyes = GUILayout.Toggle(state.showEyes, PlacesLabel, EditorStyles.miniButtonMid, GUILayout.ExpandWidth(false));
                bool seenFrom = GUILayout.Toggle(state.showSeenFrom, SeenFromLabel, EditorStyles.miniButtonRight, GUILayout.ExpandWidth(false));
                if (scene != state.showInScene || eyes != state.showEyes || seenFrom != state.showSeenFrom || paint != state.paint)
                {
                    state.showInScene = scene;
                    state.showEyes = eyes;
                    state.showSeenFrom = seenFrom;
                    state.paint = paint;
                    SceneView.RepaintAll();
                }
                GUILayout.FlexibleSpace();
                using (new EditorGUI.DisabledScope(listed.Count == 0))
                {
                    if (GUILayout.Button($"Select Listed ({listed.Count})", EditorStyles.miniButtonLeft))
                        SelectListed();
                    using (new EditorGUI.DisabledScope(stale || task != null))
                    {
                        if (GUILayout.Button("Turn Off Listed Renderers…", EditorStyles.miniButtonRight))
                            TurnOffListed();
                    }
                }
            }
            if (state.showSeenFrom) DrawSeenFromLine();

            DrawList();
        }

        static bool Toggle(ref bool value, string label, Color color)
        {
            var old = GUI.contentColor;
            GUI.contentColor = color;
            bool now = GUILayout.Toggle(value, label, EditorStyles.miniButton);
            GUI.contentColor = old;
            if (now == value) return false;
            value = now;
            return true;
        }

        // The filter's fields, under a foldout; true when one changed.
        bool DrawFilter()
        {
            bool any = state.minSeen > 0f || state.maxSeen < 100f || state.minTriangles > 0 || state.minSize > 0f || state.maxSize > 0f
                || state.maxNearest > 0f || state.underGroundOnly;
            state.showFilter = EditorGUILayout.Foldout(state.showFilter, any ? "Filter (on)" : "Filter", true);
            if (!state.showFilter) return false;
            EditorGUI.BeginChangeCheck();
            using (new EditorGUILayout.VerticalScope(GUILayout.MaxWidth(SettingsWidth * 1.4f)))
            using (new EditorGUI.IndentLevelScope())
            {
                float lo = state.minSeen, hi = state.maxSeen;
                using (new EditorGUILayout.HorizontalScope())
                {
                    EditorGUILayout.MinMaxSlider(new GUIContent("Seen, %", "The share of the object's points an eye saw."), ref lo, ref hi, 0f, 100f);
                    lo = Mathf.Clamp(EditorGUILayout.FloatField(Mathf.Round(lo), GUILayout.Width(40)), 0f, hi);
                    hi = Mathf.Clamp(EditorGUILayout.FloatField(Mathf.Round(hi), GUILayout.Width(40)), lo, 100f);
                }
                state.minSeen = lo;
                state.maxSeen = hi;
                state.minTriangles = Mathf.Max(0, EditorGUILayout.IntField(new GUIContent("Triangles at least", "0: any."), state.minTriangles));
                using (new EditorGUILayout.HorizontalScope())
                {
                    EditorGUILayout.PrefixLabel(new GUIContent("Size, m", "The largest side of the object's bounds: from, to (0: no limit)."));
                    int indent = EditorGUI.indentLevel;
                    EditorGUI.indentLevel = 0;
                    state.minSize = Mathf.Max(0f, EditorGUILayout.FloatField(state.minSize));
                    state.maxSize = Mathf.Max(0f, EditorGUILayout.FloatField(state.maxSize));
                    EditorGUI.indentLevel = indent;
                }
                state.maxNearest = Mathf.Max(0f, EditorGUILayout.FloatField(new GUIContent("Seen from within, m",
                    "Only objects an eye saw from at most this far (the nearest that saw them). 0: any; never seen objects pass."), state.maxNearest));
                state.underGroundOnly = EditorGUILayout.Toggle(new GUIContent("Under the ground only", "Never seen objects with a place over them and no floor of a lower storey beneath (sunk under the ground)."), state.underGroundOnly);
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.FlexibleSpace();
                    if (GUILayout.Button("Clear Filter", EditorStyles.miniButton))
                    {
                        state.minSeen = state.minSize = state.maxSize = state.maxNearest = 0f;
                        state.maxSeen = 100f;
                        state.minTriangles = 0;
                        state.underGroundOnly = false;
                        GUI.changed = true;
                    }
                }
            }
            return EditorGUI.EndChangeCheck();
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
            if (results == null) return;
            string filter = state.filter?.Trim() ?? "";
            foreach (var r in results)
            {
                if (r.target.gameObject == null) continue;
                if (!Shown(r.state) || !Passes(r)) continue;
                if (filter.Length > 0 && r.target.path.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0) continue;
                listed.Add(r);
            }
            // The hidden first, then by the share seen, the largest objects first within.
            listed.Sort((a, b) =>
            {
                int c = a.state.CompareTo(b.state);
                if (c != 0) return c;
                c = a.Share.CompareTo(b.Share);
                return c != 0 ? c : b.target.triangleCount.CompareTo(a.target.triangleCount);
            });
            listedSet.UnionWith(listed);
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

        void DrawList()
        {
            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                GUILayout.Label("State", EditorStyles.miniLabel, GUILayout.Width(110));
                GUILayout.Label("Object", EditorStyles.miniLabel, GUILayout.ExpandWidth(true));
                GUILayout.Label("Seen", EditorStyles.miniLabel, GUILayout.Width(50));
                GUILayout.Label("Tris", EditorStyles.miniLabel, GUILayout.Width(60));
                GUILayout.Space(110);
            }

            // Only the rows in view are drawn: a level lists thousands.
            scroll = EditorGUILayout.BeginScrollView(scroll, GUILayout.ExpandHeight(true));
            int first = Mathf.Max(0, Mathf.FloorToInt(scroll.y / RowHeight));
            int count = Mathf.CeilToInt(listViewHeight / RowHeight) + 2;
            int last = Mathf.Min(listed.Count, first + count);
            GUILayout.Space(first * RowHeight);
            for (int i = first; i < last; i++)
                DrawRow(listed[i]);
            GUILayout.Space(Mathf.Max(0, listed.Count - last) * RowHeight);
            EditorGUILayout.EndScrollView();
            if (Event.current.type == EventType.Repaint)
            {
                float height = GUILayoutUtility.GetLastRect().height;
                if (height > 1f) listViewHeight = height;
            }
        }

        void DrawRow(VisibilityResult r)
        {
            var go = r.target.gameObject;
            using (new EditorGUILayout.HorizontalScope(GUILayout.Height(RowHeight)))
            {
                var old = GUI.contentColor;
                GUI.contentColor = r.state == VisibilityState.Hidden ? HiddenColor : r.state == VisibilityState.MostlyHidden ? MostlyColor : VisibleColor;
                string label = r.state == VisibilityState.Hidden ? (r.underGround ? "Under the ground" : "Never seen")
                    : r.state == VisibilityState.MostlyHidden ? "Mostly hidden" : "Visible";
                GUILayout.Label(label, GUILayout.Width(110));
                GUI.contentColor = old;
                bool off = !AnyRendererOn(r.target);
                var content = new GUIContent(go == null ? "(destroyed)" : (off ? "(off) " : "") + r.target.name, r.target.path);
                if (GUILayout.Button(content, EditorStyles.label, GUILayout.ExpandWidth(true)) && go != null)
                {
                    picked = r;
                    Selection.activeGameObject = go;
                    EditorGUIUtility.PingObject(go);
                }
                GUILayout.Label($"{r.Share * 100f:0}%", GUILayout.Width(50));
                GUILayout.Label(r.target.triangleCount.ToString("N0"), GUILayout.Width(60));
                using (new EditorGUI.DisabledScope(go == null))
                {
                    if (GUILayout.Button("Frame", EditorStyles.miniButtonLeft, GUILayout.Width(50)))
                    {
                        picked = r;
                        Frame(r);
                    }
                }
                // Turning back on is always allowed; turning off only by a result that still describes the scene.
                using (new EditorGUI.DisabledScope(go == null || ((stale || task != null) && !off)))
                {
                    if (GUILayout.Button(off ? "On" : "Off", EditorStyles.miniButtonRight, GUILayout.Width(50)))
                        SetRenderers(new[] { r }, off, off ? "Turn renderers on" : "Turn hidden renderers off");
                }
            }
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
            if (stale || task != null) return;
            int renderers = 0, never = 0, mostly = 0, visible = 0;
            foreach (var r in listed)
            {
                if (r.state == VisibilityState.Hidden) never++;
                else if (r.state == VisibilityState.MostlyHidden) mostly++;
                else visible++;
                foreach (var renderer in r.target.renderers)
                    if (renderer != null && renderer.enabled) renderers++;
            }
            if (renderers == 0) { SetStatus("The listed objects' renderers are already off.", false); return; }
            if (!EditorUtility.DisplayDialog("Turn off renderers",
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
            if (!on && (stale || task != null)) return;
            var renderers = new List<Renderer>();
            foreach (var r in which)
                foreach (var renderer in r.target.renderers)
                    if (renderer != null && renderer.enabled != on) renderers.Add(renderer);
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
            SceneView.RepaintAll();
            RequestRepaint?.Invoke();
        }

        void OnSelectionChanged() => RequestRepaint?.Invoke();

        // The result of the selected object, or of the nearest parent that is one and holds a renderer at or under the
        // selection (a LOD of a LODGroup), while it is listed; null otherwise. A parent's result does not stand for a child
        // the list leaves out, nor for one the run did not judge.
        VisibilityResult SelectedResult()
        {
            if (results == null) return null;
            var go = Selection.activeGameObject;
            if (go == null) return null;
            if (listDirty) RebuildList();
            if (byObject == null) byObject = ByObject(results);
            for (var t = go.transform; t != null; t = t.parent)
            {
                if (!byObject.TryGetValue(t.gameObject, out var own)) continue;
                return ListedOf(t == go.transform ? own : Holding(own, go.transform));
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

        static Dictionary<GameObject, List<VisibilityResult>> ByObject(List<VisibilityResult> all)
        {
            var map = new Dictionary<GameObject, List<VisibilityResult>>();
            foreach (var r in all)
            {
                var go = r.target.gameObject;
                if (go == null) continue;
                if (!map.TryGetValue(go, out var list))
                {
                    list = new List<VisibilityResult>(1);
                    map.Add(go, list);
                }
                list.Add(r);
            }
            return map;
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
            EditorGUILayout.LabelField(text, EditorStyles.miniLabel);
        }

        // ── Scene view ──

        // The paint modes as one row of buttons, the chosen one pressed.
        static PaintMode PaintButtons(PaintMode current)
        {
            var chosen = current;
            for (int i = 0; i < PaintLabels.Length; i++)
            {
                GUIStyle style = EditorStyles.miniButtonMid;
                if (i == 0) style = EditorStyles.miniButtonLeft;
                else if (i == PaintLabels.Length - 1) style = EditorStyles.miniButtonRight;
                // Only a button just pressed changes it (the pressed one stays on until another is).
                bool on = current == (PaintMode)i;
                if (GUILayout.Toggle(on, PaintLabels[i], style, GUILayout.ExpandWidth(false)) && !on) chosen = (PaintMode)i;
            }
            return chosen;
        }

        public void OnSceneGUI(SceneView sv)
        {
            if (Event.current.type != EventType.Repaint) return;
            // The places of the settings as they are (a run's own, until its settings change); the run's while there is none.
            bool previewPlaces = state.showEyes && task == null && preview.Layout != null;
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
                    Handles.color = r.state == VisibilityState.Hidden ? HiddenColor : r.state == VisibilityState.MostlyHidden ? MostlyColor : VisibleColor;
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
                Handles.color = new Color(.3f, .8f, 1f, .8f);
                Handles.DrawLines(eyeLines);
            }
            Handles.zTest = oldZ;
        }

        static readonly Color EdgePlaceColor = new Color(1f, .85f, .3f, .9f), OpenPlaceColor = new Color(.3f, .8f, 1f, .8f);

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
            Handles.color = EdgePlaceColor;
            if (edgeLines.Length > 0) Handles.DrawLines(edgeLines);
            Handles.color = OpenPlaceColor;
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
            Handles.color = SeenFromColor;
            foreach (var eye in seenEyes)
                Handles.DotHandleCap(0, eye, Quaternion.identity, HandleUtility.GetHandleSize(eye) * .04f, EventType.Repaint);
            Handles.DrawLines(seenUp);
            Handles.color = new Color(SeenFromColor.r, SeenFromColor.g, SeenFromColor.b, .3f);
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
                var colour = which == VisibilityState.Hidden ? HiddenColor : which == VisibilityState.MostlyHidden ? MostlyColor : VisibleColor;
                colour.a = xray ? .45f : .7f;
                paintMaterial.SetColor("_Color", colour);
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

        // Baked as the analysis did (BakePosed: the bones' current pose; with scale, in the renderer's local space), so
        // localToWorld places it as for a MeshRenderer.
        Mesh Posed(SkinnedMeshRenderer skinned)
        {
            if (skinned.sharedMesh == null) return null;
            if (paintPosed.TryGetValue(skinned, out var mesh) && mesh != null) return mesh;
            mesh = new Mesh { hideFlags = HideFlags.HideAndDontSave };
            RemeshSource.BakePosed(skinned, mesh);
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
