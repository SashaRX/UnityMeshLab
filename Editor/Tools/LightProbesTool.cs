// LightProbesTool.cs — the Light Probes tab: light probe placement for the interiors of the open scene. The rooms (zones
// by the project's scene rules) are ticked in a list, Calculate starts a ProbeRun and the tab advances it from the editor's
// update, so the editor stays usable and Cancel works. The result is shown in the Scene view: the probes coloured by what
// they are for, the links light is blended along, the hand-placed probes for comparison and the places that need a look,
// each with a button that frames it. The calculation changes nothing in the scene; the draft half (below the result's)
// takes the result, lets it be edited and writes it to a LightProbeGroup.

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.UnityMeshLab
{
    [MeshLabTool("light_probes", MeshLabLibraries.Geometry)]
    public sealed partial class LightProbesTool : IUvTool, IUvToolFullWindow, IUvToolWindowPreferences
    {
        // The noun every count of probes in the tab is written with.
        const string Probe = "probe", Probes = "probes";

        enum Pose { Prone, Crouch, Stand, Custom }

        static readonly GUIContent[] PoseNames =
        {
            new GUIContent("Prone (r 0.2, h 0.5)"), new GUIContent("Crouch (r 0.45, h 1.36)"), new GUIContent("Stand (r 0.45, h 1.7)"), new GUIContent("Custom"),
        };

        static readonly string[] RoleNames =
        {
            "At openings (both sides of a door)", "Wall corners and protrusions", "Over and by furniture", "Added by the checks (coverage, isolation)", "Placed by hand",
            "Open space (where the light changes, the rim, sparse between)", "At the centres of moving objects (network doors, breakable panes)",
        };
        static readonly string[] RoleShort = { "openings", "corners", "furniture", "added", "by hand", "open space", "moving" };
        static readonly Color[] RoleColors = { new Color(.25f, .9f, .35f), new Color(1f, .6f, .1f), new Color(.35f, .75f, 1f), Color.white, new Color(1f, .35f, 1f), new Color(.95f, .9f, .3f), new Color(.2f, .95f, .95f) };

        const string PreferencesSection = "LightProbes";
        const float RowHeight = 20f;
        // The room list's height, dragged by the splitter under it and kept between sessions.
        const string ZoneListHeightPref = "SashaRX.UnityMeshLab.LightProbes.ZoneListHeight";
        internal const float ZoneListDefaultHeight = 220f, ZoneListMinHeight = 60f, ZoneListMaxHeight = 1600f, ZoneSplitterHeight = 6f;

        // What the tab remembers between sessions, per project.
        [Serializable]
        sealed class State
        {
            public List<string> zones = new List<string>();
            // Rooms whose probes the Scene view leaves out, and the room list's filters (Groups step aside).
            public List<string> hiddenZones = new List<string>();
            public bool filterEmpty, filterProblems, filterNotCalculated;
            // A click on a room's name: false ticks it for the calculation (as the tick does), true selects its probes.
            public bool clickSelectsProbes;
            public int pose;
            public float radius = .25f, height = .5f;
            public float cellSize = .05f, margin = 1.5f, proxyMaxSize = .5f;
            public float minSpacing = new ProbeCandidateSettings().MinSpacing;
            public float redundancyError = new ProbeLayoutSettings().RedundancyError;
            public bool glassIsolates = new ProbeLayoutSettings().GlassIsolates;
            public bool showInScene = true, showLinks = true, compareReference;
            public bool onlyReferenceZones, showSettings, showDraft;
            public string zoneFilter = "";
            // Groups of the room list folded by hand, by their path in the Hierarchy.
            public List<string> foldedZoneGroups = new List<string>();
            // Open space: the most metres between two probes of the open ground. A new name: the lattice step it replaces
            // meant another thing, and its saved value is not taken over.
            public float outdoorSpacing = new ProbeOutdoorSettings().MaxSpacing;
            // Open space: the share of the player's places allowed to fail, and the most probes (0: no budget).
            public float outdoorTarget = new ProbeOutdoorSettings().TargetBadShare * 100f;
            public int outdoorBudget;
            // Open space: probes at the edge of what is overhead and by the ways into rooms.
            public bool outdoorRefine = true;
            // Open space, the choice by the error the player would see (ProbeOutdoorOptimizer): what fails a place, how close
            // the rounds' pairs stand, the passes across the sun's shadow, the probes no place needs taken out.
            public float outdoorSunTolerance = new ProbeOutdoorSettings().SunTolerance;
            public float outdoorSkyTolerance = new ProbeOutdoorSettings().SkyTolerance;
            public float outdoorRoundSpacing = new ProbeOutdoorSettings().RoundSpacing;
            public int outdoorMaxRounds = new ProbeOutdoorSettings().MaxRounds;
            public int outdoorSunGapRounds = new ProbeOutdoorSettings().SunGapRounds;
            public float outdoorSunGapSpacing = new ProbeOutdoorSettings().SunGapSpacing;
            public bool outdoorPrune = new ProbeOutdoorSettings().Prune;
            public float outdoorPruneWorsen = new ProbeOutdoorSettings().PruneWorsen;
            // After a bake: a probe this many times darker than its neighbours is dark; the dark ones are marked in the Scene view.
            public float darkTimes = 1f / BakedProbeCheck.DarkRatio;
            public bool showDark = true;
            // After a bake: the prediction error over which the light changes faster than the probes follow, and under which a
            // probe is redundant; the probes and gaps marked in the Scene view.
            public float predictUndersampled = ProbeBakedPrediction.UndersampledError, predictRedundant = ProbeBakedPrediction.RedundantError;
            public float predictGapLength = ProbeBakedPrediction.GapLength;
            public bool showPrediction = true;
            // The step the tab shows: areas, calculation, draft, after a bake.
            public int step = (int)Step.Calculate;
            // The Scene view's panel: the legend, what is drawn, the next problem place.
            public bool showOverlay = true, showProblemPoints = true, showAreas = true;

            public bool IsDefault()
            {
                var fresh = new State();
                return pose == fresh.pose && Mathf.Approximately(cellSize, fresh.cellSize) && Mathf.Approximately(margin, fresh.margin)
                    && Mathf.Approximately(proxyMaxSize, fresh.proxyMaxSize) && Mathf.Approximately(minSpacing, fresh.minSpacing)
                    && Mathf.Approximately(redundancyError, fresh.redundancyError) && Mathf.Approximately(outdoorSpacing, fresh.outdoorSpacing)
                    && Mathf.Approximately(outdoorTarget, fresh.outdoorTarget) && outdoorBudget == fresh.outdoorBudget
                    && outdoorRefine == fresh.outdoorRefine && glassIsolates == fresh.glassIsolates && OutdoorIsDefault();
            }

            public bool OutdoorIsDefault()
            {
                var fresh = new State();
                return Mathf.Approximately(outdoorSunTolerance, fresh.outdoorSunTolerance) && Mathf.Approximately(outdoorSkyTolerance, fresh.outdoorSkyTolerance)
                    && Mathf.Approximately(outdoorRoundSpacing, fresh.outdoorRoundSpacing) && outdoorMaxRounds == fresh.outdoorMaxRounds
                    && outdoorSunGapRounds == fresh.outdoorSunGapRounds && Mathf.Approximately(outdoorSunGapSpacing, fresh.outdoorSunGapSpacing)
                    && outdoorPrune == fresh.outdoorPrune
                    && Mathf.Approximately(outdoorPruneWorsen, fresh.outdoorPruneWorsen);
            }

            // The open space's settings the tab sets, over the calculation's own for the rest.
            public ProbeOutdoorSettings OutdoorSettings() => new ProbeOutdoorSettings
            {
                MaxSpacing = Mathf.Max(2f, outdoorSpacing),
                TargetBadShare = Mathf.Clamp(outdoorTarget, 0f, 100f) / 100f,
                MaxProbes = Mathf.Max(0, outdoorBudget),
                GlassIsolates = glassIsolates,
                EdgeSpacing = outdoorRefine ? new ProbeOutdoorSettings().EdgeSpacing : 0f,
                SunTolerance = Mathf.Max(.01f, outdoorSunTolerance),
                SkyTolerance = Mathf.Max(.01f, outdoorSkyTolerance),
                RoundSpacing = Mathf.Max(0f, outdoorRoundSpacing),
                MaxRounds = Mathf.Max(1, outdoorMaxRounds),
                SunGapRounds = Mathf.Max(0, outdoorSunGapRounds),
                SunGapSpacing = Mathf.Max(0f, outdoorSunGapSpacing),
                Prune = outdoorPrune,
                PruneWorsen = Mathf.Max(0f, outdoorPruneWorsen),
            };

            public void ResetSettings()
            {
                var fresh = new State();
                pose = fresh.pose;
                radius = fresh.radius;
                height = fresh.height;
                cellSize = fresh.cellSize;
                margin = fresh.margin;
                proxyMaxSize = fresh.proxyMaxSize;
                minSpacing = fresh.minSpacing;
                redundancyError = fresh.redundancyError;
                glassIsolates = fresh.glassIsolates;
                outdoorSpacing = fresh.outdoorSpacing;
                outdoorTarget = fresh.outdoorTarget;
                outdoorBudget = fresh.outdoorBudget;
                outdoorRefine = fresh.outdoorRefine;
                outdoorSunTolerance = fresh.outdoorSunTolerance;
                outdoorSkyTolerance = fresh.outdoorSkyTolerance;
                outdoorRoundSpacing = fresh.outdoorRoundSpacing;
                outdoorMaxRounds = fresh.outdoorMaxRounds;
                outdoorSunGapRounds = fresh.outdoorSunGapRounds;
                outdoorSunGapSpacing = fresh.outdoorSunGapSpacing;
                outdoorPrune = fresh.outdoorPrune;
                outdoorPruneWorsen = fresh.outdoorPruneWorsen;
            }

            public ProbeRunSettings RunSettings()
            {
                ProbeSpaceSettings space;
                switch ((Pose)pose)
                {
                    case Pose.Crouch: space = ProbeSpaceSettings.Crouch(); break;
                    case Pose.Stand: space = ProbeSpaceSettings.Stand(); break;
                    case Pose.Custom: space = new ProbeSpaceSettings { PoseRadius = radius, PoseHeight = Mathf.Max(height, radius * 2f) }; break;
                    default: space = ProbeSpaceSettings.Prone(); break;
                }
                space.CellSize = cellSize;
                return new ProbeRunSettings { Space = space, Margin = margin, ProxyMaxSize = proxyMaxSize, MinSpacing = minSpacing, RedundancyError = redundancyError,
                    GlassIsolates = glassIsolates };
            }
        }

        readonly State state = MeshLabWindowPreferences.Load<State>(PreferencesSection);
        readonly Dictionary<string, int> cursor = new Dictionary<string, int>(StringComparer.Ordinal);
        Dictionary<string, Bounds> zones;
        Dictionary<string, int> zoneReference;
        List<ProbeZoneNode> zoneTree;
        Scene zonesScene;
        ProbeRun run;
        ProbeRunResult result;
        // The scene the run was started in: a result is shown only there (two unsaved scenes share an empty path).
        Scene runScene;
        // What the run was asked for: a result does not carry its settings, the report names them.
        ProbeRunSettings runSettings;
        // The run's scene was changed since the run read it: the result is of the geometry as it was.
        bool sceneChanged;
        bool active;
        List<ProbeRoomProblems> problems;
        List<(string room, string note)> roomNotes;
        int[] roleCounts;
        string status = "";
        bool statusIsError, showProblems, showNotes;
        int selected = -1;
        double lastRepaint;
        Vector2 scroll, zoneScroll, settingsScroll;

        // Calculate in two columns from this width of the tab on: the rooms and the result, the settings beside them.
        const float SplitWidth = 1100f;
        float zoneListHeight = -1f, zoneDragStartY, zoneDragStartHeight;

        public string ToolName => "Light Probes";
        public string ToolId => "light_probes";
        public int ToolOrder => 60;
        public Action RequestRepaint { get; set; }

        public void OnActivate(UvToolContext ctx, UvCanvasView canvas)
        {
            active = true;
            EditorApplication.hierarchyChanged += OnHierarchyChanged;
            MeshLabProjectSettings.Changed += ForgetZones;
            SceneChanges(OnSceneChanged, true);
            ForgetZones();
            ActivateDraft();
        }

        // A run does not outlive the tab: it holds script reloads off and nothing would show its progress.
        public void OnDeactivate()
        {
            active = false;
            EditorApplication.hierarchyChanged -= OnHierarchyChanged;
            MeshLabProjectSettings.Changed -= ForgetZones;
            if (run != null)
            {
                run.Cancel();
                EndRun();
            }
            DeactivateDraft();
            ReleaseDebug();
            // The dark probes found are not kept over the tab's absence: a bake meanwhile would go unnoticed.
            Bakes(OnBaked, false);
            dark = null;
            measured = null;
            // A result outlives the tab's absence, and so does the watch over its scene.
            if (result == null || sceneChanged)
                SceneChanges(OnSceneChanged, false);
            SaveWindowPreferences();
            SceneView.RepaintAll();
        }

        public void SaveWindowPreferences() => MeshLabWindowPreferences.Save(PreferencesSection, state);

        public void OnRefresh() { /* The tab works on the open scene, not on the LODGroup context. */ }
        public void OnDrawSidebar() { /* Controls occupy the full window body. */ }
        public void OnDrawToolbarExtra() { /* No mesh canvas toolbar. */ }
        public void OnDrawStatusBar() { /* The status line is part of the tab. */ }
        public void OnDrawCanvasOverlay(UvCanvasView canvas, float cx, float cy, float sz) { /* No mesh canvas. */ }
        public IEnumerable<UvCanvasView.FillModeEntry> GetFillModes() => Array.Empty<UvCanvasView.FillModeEntry>();

        void ForgetZones()
        {
            areaScope = null;
            areaScopeStale = false;
            zones = null;
            zoneReference = null;
            zoneTree = null;
            groupInfos = null;
            zonesStale = false;
            RequestRepaint?.Invoke();
        }

        // A level fires hierarchy changes in bursts (and some scenes all the time, from scripts that run in the editor): reading
        // the rooms and the areas again takes a pass over every object, so the list is only marked stale and read again at most
        // once per ZonesRereadSeconds while the tab is drawn.
        internal void OnHierarchyChanged()
        {
            zonesStale = true;
            areaScopeStale = true;
            groupsStale = true;
            RequestRepaint?.Invoke();
        }

        const double ZonesRereadSeconds = 1.5;
        bool zonesStale, areaScopeStale;
        double zonesReadAt, areaScopeReadAt;

        // A calculation is read from the scene as it is when it starts: whatever changed since the last read, throttled or not.
        void RefreshBeforeRun()
        {
            if (zonesStale || areaScopeStale)
                ForgetZones();
        }

        internal static bool ZonesNeedReading(bool cached, bool stale, double now, double readAt) =>
            !cached || stale && now - readAt >= ZonesRereadSeconds;

        static ProbeSceneRules ProjectRules => MeshLabProjectSettings.Instance.probeScene ?? new ProbeSceneRules();

        // The project's rules with the open scene's areas over them.
        ProbeSceneRules Rules => ProjectRules.WithAreas(AreaScope());

        // The editor's update and delayed calls are static: the tab joins and leaves them here.
        static void Updates(EditorApplication.CallbackFunction step, bool on)
        {
            // Never twice: joining again while already in is one subscription.
            EditorApplication.update -= step;
            if (on) EditorApplication.update += step;
        }

        static void SceneChanges(ObjectChangeEvents.ObjectChangeEventsHandler handler, bool on)
        {
            ObjectChangeEvents.changesPublished -= handler;
            if (on) ObjectChangeEvents.changesPublished += handler;
        }

        // A change to the run's scene while it is calculated or after: the result no longer describes the scene.
        void OnSceneChanged(ref ObjectChangeEventStream stream)
        {
            if ((run == null && result == null) || sceneChanged)
            {
                if (!active)
                    SceneChanges(OnSceneChanged, false);
                return;
            }
            if (!ProbeSceneChanges.Affects(ref stream, runScene))
                return;
            sceneChanged = true;
            if (!active)
                SceneChanges(OnSceneChanged, false);
            RequestRepaint?.Invoke();
        }

        // A run starts after the GUI event that asked for it, outside its layout.
        static void Later(EditorApplication.CallbackFunction action) => EditorApplication.delayCall += action;

        // ── The run ──

        void StartRun() => StartRun(state.zones);

        // The rooms named, those of them in the open scene; the right click of a room calculates it alone.
        void StartRun(IEnumerable<string> asked)
        {
            // Asked for a moment ago: the tab may have been left since, or a run started.
            if (!active || run != null)
                return;
            string blocked = ProbeRun.Blocked();
            if (blocked != null)
            {
                SetStatus(blocked, true);
                return;
            }
            RefreshBeforeRun();
            var scene = SceneManager.GetActiveScene();
            var names = asked.Where(Zones().ContainsKey).Distinct().OrderBy(name => name, StringComparer.Ordinal).ToList();
            if (names.Count == 0)
            {
                SetStatus("None of the ticked rooms is in the open scene.", true);
                return;
            }
            SetResult(null);
            SetStatus("", false);
            runScene = scene;
            sceneChanged = false;
            runSettings = state.RunSettings();
            var boxes = Zones();
            runRoomBoxes = names.Select(name => (name, boxes[name])).ToList();
            run = new ProbeRun(scene, Rules, runSettings, names, Lightmapping.Tetrahedralize);
            Updates(Tick, true);
        }

        // The open space of the scene: the selected objects' colliders make the region, or every collider outside the rooms.
        void StartOutdoorRun() => StartOutdoorRun(-1);

        // What the toolbar's Open Space takes its ground from right now: a selection wins over the street areas, and nothing
        // selected and no street means the whole scene outside the rooms.
        string OpenSpaceLabel()
        {
            var scene = SceneManager.GetActiveScene();
            int inSelection = Selection.transforms.Count(transform => transform.gameObject.scene == scene);
            if (inSelection > 0)
                return $"Open Space: selection ({inSelection})";
            var scope = AreaScope();
            return scope.HasStreets ? "Open Space: streets" : "Open Space: outside rooms";
        }

        // street: the index of the one street area to calculate, -1 for every street (or the selection).
        void StartOutdoorRun(int street)
        {
            if (!active || run != null)
                return;
            string blocked = ProbeRun.Blocked();
            if (blocked != null)
            {
                SetStatus(blocked, true);
                return;
            }
            RefreshBeforeRun();
            var scene = SceneManager.GetActiveScene();
            SetResult(null);
            SetStatus("", false);
            runScene = scene;
            sceneChanged = false;
            // The interiors' settings do not apply: the report names the open space's own.
            runSettings = null;
            var outdoor = state.OutdoorSettings();
            runRoomBoxes = null;
            var streetScope = street < 0 ? null : AreaScopeFor(street);
            if (streetScope != null && !streetScope.HasStreets)
            {
                SetStatus($"The street area \"{Areas().areas[street].name}\" picks no object and has no box: nothing to calculate.", true);
                return;
            }
            var rules = street < 0 ? Rules : ProjectRules.WithAreas(streetScope);
            var within = street < 0 ? Selection.transforms.Where(transform => transform.gameObject.scene == scene) : Enumerable.Empty<Transform>();
            // The rooms' probes of the draft join the open space's in the check, as Unity will join them.
            var rooms = draft != null ? draft.probes.Where(probe => !ProbeDraft.OfOpenSpace(probe.purpose, probe.zone)).Select(probe => probe.position) : null;
            var openings = draft != null ? draft.probes.Where(probe => ProbeRun.OpeningPurpose(probe.purpose)).Select(probe => probe.position) : null;
            run = ProbeRun.Outdoor(scene, rules, outdoor, within, Lightmapping.Tetrahedralize, rooms, street >= 0, openings);
            Updates(Tick, true);
        }

        // One step of the run per editor update; the window is repainted a few times a second for the stage and the clock.
        void Tick()
        {
            if (run == null)
            {
                Updates(Tick, false);
                return;
            }
            if (run.Advance())
            {
                if (EditorApplication.timeSinceStartup - lastRepaint > .25)
                {
                    lastRepaint = EditorApplication.timeSinceStartup;
                    RequestRepaint?.Invoke();
                }
                return;
            }
            EndRun();
        }

        // What the run left: a result, a result cut short (room by room), a cancellation or an error.
        void EndRun()
        {
            Updates(Tick, false);
            var ended = run;
            run = null;
            ended.Dispose();
            SetRunOutcome(runScene, ended.Result, ended.Seconds, ended.Cancelled, ended.Error);
        }

        // The rooms and boxes the rooms run now going read, handed to its result when it ends.
        List<(string room, Bounds box)> runRoomBoxes;

        internal void SetRunOutcome(Scene scene, ProbeRunResult value, double seconds, bool cancelled, string error)
        {
            runScene = scene;
            if (value != null && value.Outdoor == null && value.RoomBoxes == null && runRoomBoxes != null)
                value.RoomBoxes = runRoomBoxes;
            runRoomBoxes = null;
            SetResult(value);
            if (error != null)
                SetStatus("Error: " + error, true);
            else if (result == null)
                SetStatus(cancelled ? "Cancelled." : "The run gave no result.", false);
            else
            {
                string cut = result.Interrupted ? (cancelled ? " Cancelled part-way." : " Stopped part-way.") : "";
                SetStatus($"{MeshValidation.Plural(roleCounts.Sum(), Probe, Probes)} in {seconds:0.0} s.{cut}", false);
                // The result is read where it is drawn: a draft left on screen from before would hide it, and the rooms it lacks
                // would look ignored by the calculation.
                state.step = (int)Step.Calculate;
                state.showDraft = false;
                editDraft = false;
            }
            RequestRepaint?.Invoke();
            SceneView.RepaintAll();
        }

        void SetStatus(string text, bool error)
        {
            status = text;
            statusIsError = error;
        }

        void SetResult(ProbeRunResult value)
        {
            result = value;
            markedRooms.Clear();
            selected = -1;
            cursor.Clear();
            problems = value != null ? ProbeResultSummary.Problems(value.Layout.Points, new ProbeLayoutSettings().LeakThreshold) : null;
            roomNotes = value != null ? ProbeResultSummary.RoomNotes(value) : null;
            roleCounts = value != null ? ProbeResultSummary.CountByRole(value.Candidates) : null;
            // The draft's checks go by the run's space and geometry.
            issuesVersion = -1;
            draftReport = null;
            sliceDirty = true;
            sliceLayer = value?.Analysis != null ? ProbeDebugView.DefaultLayer(value.Analysis) : 0;
            // The lines are a run's: they do not hold a replaced run's space and geometry.
            debugStats = null;
            debugStatsOf = null;
        }

        Dictionary<string, Bounds> Zones()
        {
            var scene = SceneManager.GetActiveScene();
            // The list belongs to the scene it was read from, like a result.
            double now = EditorApplication.timeSinceStartup;
            if (!ZonesNeedReading(zones != null && zonesScene == scene, zonesStale, now, zonesReadAt))
                return zones;
            // A rebuilt room list must see the latest area rules even if their own timer has not elapsed.
            if (areaScopeStale)
                areaScope = null;
            zonesStale = false;
            zonesReadAt = now;
            // Another scene's list is not kept when this one's cannot be read.
            zones = null;
            var rules = Rules;
            var boxes = ProbeSceneCapture.ZoneBoxes(scene, rules);
            // Each room by its key: two buildings may each hold a room of one name.
            var keyed = rules.ForScene(scene);
            var keys = boxes.Select(box => keyed.KeyOf(box.zone)).ToList();
            var found = new Dictionary<string, Bounds>();
            for (int i = 0; i < boxes.Count; i++)
                found[keys[i]] = boxes[i].bounds;
            var reference = ProbeSceneCapture.ReferencePoints(scene, rules);
            zoneReference = found.ToDictionary(pair => pair.Key, pair => reference.Count(pair.Value.Contains));
            var chains = Chains(boxes.Select(box => box.zone));
            zoneTree = ProbeZoneTree.Build(chains, keys);
            zonesScene = scene;
            zones = found;
            roomKeys = keyed.ZoneKeys;
            resolveRoom = (stored, point) => keyed.ZoneKeys.Resolve(stored, point, found);
            ReadRooms(boxes, chains, keys);
            roomKeys.RebindTicks(state.zones);
            return zones;
        }

        // ── The tab ──

        public void OnDrawWindowContent()
        {
            // Synchronize the result and draft before drawing either of them.
            if (active)
            {
                ReplaceDraft(SceneManager.GetActiveScene());
                RebindDraftRooms();
            }
            bool running = run != null;
            DrawToolbar(running);
            DrawStatus(running);
            DrawSteps();
            if ((Step)state.step == Step.Calculate && EditorGUIUtility.currentViewWidth >= SplitWidth)
            {
                DrawCalculateColumns(running);
                return;
            }
            scroll = EditorGUILayout.BeginScrollView(scroll);
            switch ((Step)state.step)
            {
                case Step.Areas:
                    DrawAreas(running);
                    break;
                case Step.Draft:
                    DrawDraftPanel(running);
                    break;
                case Step.Bake:
                    DrawBakedPanel();
                    DrawPredictionPanel();
                    break;
                case Step.Groups:
                    DrawGroupsPanel(running);
                    break;
                default:
                    DrawCalculateIntro();
                    DrawZones();
                    if (result != null && !running)
                        DrawResultPanel();
                    DrawSettings(EditorGUIUtility.currentViewWidth, false);
                    break;
            }
            EditorGUILayout.EndScrollView();
        }

        static void DrawCalculateIntro() =>
            EditorGUILayout.LabelField("Tick the rooms and press Calculate. Rooms too large for one grid are calculated one at a time and put together. "
                + "Open Space calculates the ground outside the rooms instead. Write updates probe positions. The switch in Groups changes group activity.",
                EditorStyles.wordWrappedMiniLabel);

        // A wide tab: the rooms and the result on the left, the settings on the right, each scrolled on its own.
        void DrawCalculateColumns(bool running)
        {
            float total = EditorGUIUtility.currentViewWidth;
            float right = Mathf.Clamp(total * .4f, 460f, 760f);
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUILayout.VerticalScope(GUILayout.Width(total - right - 14f)))
                {
                    scroll = EditorGUILayout.BeginScrollView(scroll);
                    DrawCalculateIntro();
                    DrawZones();
                    if (result != null && !running)
                        DrawResultPanel();
                    EditorGUILayout.EndScrollView();
                }
                GUILayout.Space(4f);
                using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox, GUILayout.Width(right)))
                {
                    settingsScroll = EditorGUILayout.BeginScrollView(settingsScroll);
                    DrawSettings(right, true);
                    EditorGUILayout.EndScrollView();
                }
            }
        }

        void DrawToolbar(bool running)
        {
            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                GUILayout.FlexibleSpace();
                EditorGUI.BeginChangeCheck();
                state.showInScene = GUILayout.Toggle(state.showInScene, new GUIContent("Show in Scene", "Draw the result or the draft in the Scene view. Click a probe there to see why it is where it is."),
                    EditorStyles.toolbarButton);
                if (EditorGUI.EndChangeCheck())
                    SceneView.RepaintAll();
                if (GUILayout.Button(new GUIContent("Scene Rules", "How this project's scenes are laid out: zone prefix, containers, glass, hand-placed probes, player layer."),
                        EditorStyles.toolbarButton))
                    SettingsService.OpenProjectSettings("Project/Mesh Lab");
            }
            DrawActions(running);
        }

        static GUIStyle bigButton;
        static GUIStyle BigButton => bigButton ??= new GUIStyle(GUI.skin.button) { fontSize = 13, fontStyle = FontStyle.Bold, fixedHeight = 30f };
        static readonly Color CalculateColor = new Color(.35f, .75f, 1f);

        // The two calculations as large buttons; while one runs, its progress bar and Cancel in their place.
        void DrawActions(bool running)
        {
            if (running)
            {
                var bar = GUILayoutUtility.GetRect(0f, 30f, GUILayout.ExpandWidth(true));
                float cancel = 80f;
                var barRect = new Rect(bar.x + 4f, bar.y + 2f, bar.width - cancel - 12f, bar.height - 4f);
                EditorGUI.ProgressBar(barRect, run.Progress, RunLine());
                if (GUI.Button(new Rect(barRect.xMax + 4f, barRect.y, cancel, barRect.height), new GUIContent("Cancel", "Stop the calculation")))
                    run.Cancel();
                return;
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                var background = GUI.backgroundColor;
                int ticked = zones != null && zonesScene == SceneManager.GetActiveScene() ? state.zones.Count(zones.ContainsKey) : state.zones.Count;
                using (new EditorGUI.DisabledScope(ticked == 0))
                {
                    GUI.backgroundColor = CalculateColor;
                    string rooms = ticked == 0 ? "tick rooms below" : MeshValidation.Plural(ticked, "room", "rooms");
                    if (GUILayout.Button(new GUIContent($"Calculate ({rooms})", "Calculate the probes of the ticked rooms. The scene is not changed."), BigButton))
                        Later(StartRun);
                    GUI.backgroundColor = background;
                }
                if (GUILayout.Button(new GUIContent(OpenSpaceLabel(), "Calculate the probes of the open space: a lattice over the ground the player can stand on, outside the "
                    + "rooms. Its ground is taken from, in this order: the objects selected in the Hierarchy; else the Street areas (step 1); else every collider "
                    + "outside the rooms. The button says which. The scene is not changed."), BigButton, GUILayout.MaxWidth(260f)))
                    Later(StartOutdoorRun);
            }
        }

        // What the bar of a running calculation says: short, so a narrow tab does not cut it; the stage is on its own line below.
        string RunLine()
        {
            string where = string.IsNullOrEmpty(run.Room) ? "Calculating" : char.ToUpperInvariant(run.Room[0]) + run.Room.Substring(1);
            int name = where.IndexOf(" (", StringComparison.Ordinal);
            if (name > 0)
                where = where.Substring(0, name);
            return $"{where}: {run.Progress * 100f:0}% of the whole run ({run.Seconds:0} s)";
        }

        // The last result or error; while a run goes on, the room and the stage it is at (the bar above counts).
        // Availability can change after Calculate (Take Result, Undo, scene or draft replacement).
        // The hint also for an empty draft (the warning in the draft panel is for one holding older probes).
        internal string StatusText
        {
            get
            {
                if (statusIsError)
                    return status;
                if (result != null && sceneChanged)
                    return status + " The scene changed. Calculate again before taking the result into the draft.";
                return CanTakeResult && draft.takenResultId != result.Id
                    ? status + " Take Result applies this calculation to the draft."
                    : status;
            }
        }

        void DrawStatus(bool running)
        {
            if (running)
            {
                string room = string.IsNullOrEmpty(run.Room) ? "" : run.Room + ": ";
                string stage = string.IsNullOrEmpty(run.Stage) ? "preparing" : run.Stage;
                EditorGUILayout.LabelField($"{room}{stage}. The editor is not blocked; Cancel stops it.", EditorStyles.wordWrappedMiniLabel);
            }
            else if (!string.IsNullOrEmpty(status))
                EditorGUILayout.HelpBox(StatusText, statusIsError ? MessageType.Error : MessageType.None);
        }

        void DrawZones()
        {
            var all = Zones();
            var rules = Rules;
            EditorGUILayout.LabelField($"Rooms (objects named {rules.zonePrefix}*): {state.zones.Count(all.ContainsKey)} ticked", EditorStyles.boldLabel);
            if (all.Count == 0)
            {
                EditorGUILayout.HelpBox($"The open scene has no object named {rules.zonePrefix}* with renderers. The zone prefix and the rest of the scene layout are set in Scene Rules.",
                    MessageType.Info);
                return;
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                state.zoneFilter = EditorGUILayout.TextField(new GUIContent("Search", "Part of a room's name"), state.zoneFilter);
                if (GUILayout.Button(new GUIContent("All shown", "Tick every room in the list below"), EditorStyles.miniButtonLeft, GUILayout.Width(74)))
                    foreach (string zone in Shown(all).Where(zone => !state.zones.Contains(zone)))
                        state.zones.Add(zone);
                if (GUILayout.Button(new GUIContent("None", "Untick every room"), EditorStyles.miniButtonRight, GUILayout.Width(50)))
                    state.zones.Clear();
            }
            state.onlyReferenceZones = EditorGUILayout.ToggleLeft(new GUIContent($"Only rooms with hand-placed probes (under {rules.referenceRoot})",
                "Rooms where probes were placed by hand: there the result can be compared with them"), state.onlyReferenceZones);
            DrawRoomFilters();

            // Like the Hierarchy: each room under the objects that hold it; a search unfolds everything it keeps.
            bool filtered = !string.IsNullOrEmpty(state.zoneFilter) || state.onlyReferenceZones || AnyRoomFilter;
            var tree = filtered ? ProbeZoneTree.Filter(zoneTree, ShownZone) : zoneTree;
            var rows = ProbeZoneTree.Rows(tree, node => !filtered && state.foldedZoneGroups.Contains(node.path));
            if (rows.Count == 0)
            {
                EditorGUILayout.HelpBox("No room matches the search.", MessageType.None);
                return;
            }
            float content = RowHeight * rows.Count + 4f;
            float height = ZoneListShownHeight(ZoneListHeight, content);
            zoneScroll = EditorGUILayout.BeginScrollView(zoneScroll, GUIStyle.none, GUI.skin.verticalScrollbar, GUILayout.Height(height));
            foreach (var (node, depth) in rows)
                DrawZoneRow(node, depth, filtered);
            EditorGUILayout.EndScrollView();
            DrawZoneSplitter(height, content);
        }

        // The objects from the scene root down to each zone, each with its name and identity: its GlobalObjectId, which stays
        // with the object when siblings are reordered and over a restart, read for all of them in one call. An object of a
        // scene never saved has none yet; its place among its siblings stands in until the scene is saved.
        static List<IReadOnlyList<(string name, string identity)>> Chains(IEnumerable<Transform> zones)
        {
            var chains = zones.Select(zone =>
            {
                var chain = new List<Transform>();
                for (var current = zone; current != null; current = current.parent)
                    chain.Add(current);
                chain.Reverse();
                return chain;
            }).ToList();
            var objects = chains.SelectMany(chain => chain).Distinct().ToArray();
            var ids = new GlobalObjectId[objects.Length];
            GlobalObjectId.GetGlobalObjectIdsSlow(objects.Select(transform => (UnityEngine.Object)transform.gameObject).ToArray(), ids);
            var identity = new Dictionary<Transform, string>();
            for (int i = 0; i < objects.Length; i++)
                identity[objects[i]] = ids[i].identifierType != 0 && ids[i].targetObjectId != 0
                    ? ids[i].ToString() : "#" + objects[i].GetSiblingIndex();
            return chains.Select(chain => (IReadOnlyList<(string name, string identity)>)chain
                .Select(transform => (transform.name, identity[transform])).ToList()).ToList();
        }

        bool ShownZone(string name) =>
            (string.IsNullOrEmpty(state.zoneFilter) || name.IndexOf(state.zoneFilter, StringComparison.OrdinalIgnoreCase) >= 0)
            && (!state.onlyReferenceZones || zoneReference[name] > 0)
            && PassesRoomFilters(name);

        // One row: the fold arrow of a group, then a tick for the room, or for every room under a group.
        void DrawZoneRow(ProbeZoneNode node, int depth, bool filtered)
        {
            var row = GUILayoutUtility.GetRect(0f, RowHeight, GUILayout.ExpandWidth(true));
            float indent = 4f + depth * 14f;
            if (node.children.Count > 0)
            {
                bool folded = !filtered && state.foldedZoneGroups.Contains(node.path);
                using (new EditorGUI.DisabledScope(filtered))
                {
                    bool open = EditorGUI.Foldout(new Rect(row.x + indent, row.y, 14f, row.height), !folded, GUIContent.none, true);
                    if (open == folded)
                    {
                        if (open) state.foldedZoneGroups.Remove(node.path);
                        else state.foldedZoneGroups.Add(node.path);
                    }
                }
            }
            var tick = new Rect(row.x + indent + 14f, row.y, Mathf.Max(0f, row.width - indent - 14f), row.height);
            if (node.zone != null && node.children.Count == 0)
            {
                DrawRoomRow(new Rect(row.x + indent, row.y, Mathf.Max(0f, row.width - indent), row.height), node, null);
                return;
            }
            // A room that also holds rooms: the room's own controls, with the tick of the group.
            if (node.zone != null)
            {
                DrawRoomRow(tick, node, box => DrawGroupTick(box, node, false));
                return;
            }
            DrawGroupTick(tick, node, true);
        }

        // A group: ticked when all its rooms are, mixed when some are. Ticking it ticks the rooms the search shows.
        void DrawGroupTick(Rect tick, ProbeZoneNode node, bool withName)
        {
            var under = ProbeZoneTree.ZonesUnder(node);
            int tickedCount = under.Count(state.zones.Contains);
            bool all = tickedCount == under.Count;
            string text = node.zone != null ? $"{node.name} (room, {tickedCount}/{under.Count})" : $"{node.name} ({tickedCount}/{under.Count})";
            EditorGUI.showMixedValue = tickedCount > 0 && !all;
            bool now = withName
                ? EditorGUI.ToggleLeft(tick, new GUIContent(text, node.label), all, EditorStyles.boldLabel)
                : EditorGUI.Toggle(tick, new GUIContent("", $"{tickedCount} of {under.Count} rooms ticked"), all);
            EditorGUI.showMixedValue = false;
            if (now == all)
                return;
            foreach (string zone in under)
            {
                if (!now) state.zones.Remove(zone);
                else if (!state.zones.Contains(zone)) state.zones.Add(zone);
            }
        }

        float ZoneListHeight
        {
            get
            {
                if (zoneListHeight < 0f)
                    zoneListHeight = ClampZoneListHeight(EditorPrefs.GetFloat(ZoneListHeightPref, ZoneListDefaultHeight));
                return zoneListHeight;
            }
        }

        internal static float ClampZoneListHeight(float requested) => Mathf.Clamp(requested, ZoneListMinHeight, ZoneListMaxHeight);

        // A short list takes only its own height; a longer one the height the splitter was left at.
        internal static float ZoneListShownHeight(float chosen, float content) => Mathf.Min(content, ClampZoneListHeight(chosen));

        // The line under the room list: dragged up or down, it sets the list's height.
        void DrawZoneSplitter(float shown, float content)
        {
            var rect = GUILayoutUtility.GetRect(0f, ZoneSplitterHeight, GUILayout.ExpandWidth(true));
            int id = GUIUtility.GetControlID(FocusType.Passive);
            var e = Event.current;
            bool dragging = GUIUtility.hotControl == id;
            if (e.type == EventType.Repaint)
            {
                var line = new Rect(rect.x, rect.y + rect.height * .5f - 1f, rect.width, 2f);
                EditorGUI.DrawRect(line, dragging ? new Color(.35f, .55f, .9f) : new Color(0f, 0f, 0f, .35f));
            }
            EditorGUIUtility.AddCursorRect(rect, MouseCursor.ResizeVertical);
            switch (e.GetTypeForControl(id))
            {
                case EventType.MouseDown when e.button == 0 && rect.Contains(e.mousePosition):
                    GUIUtility.hotControl = id;
                    zoneDragStartY = e.mousePosition.y;
                    zoneDragStartHeight = shown;
                    e.Use();
                    break;
                case EventType.MouseDrag when dragging:
                    // Not past the end of the list: the splitter stays under the mouse.
                    zoneListHeight = ClampZoneListHeight(Mathf.Min(zoneDragStartHeight + e.mousePosition.y - zoneDragStartY, Mathf.Max(content, ZoneListMinHeight)));
                    e.Use();
                    RequestRepaint?.Invoke();
                    break;
                case EventType.MouseUp when dragging:
                    GUIUtility.hotControl = 0;
                    EditorPrefs.SetFloat(ZoneListHeightPref, ZoneListHeight);
                    e.Use();
                    break;
            }
        }

        List<string> Shown(Dictionary<string, Bounds> all) => all.Keys
            .Where(ShownZone)
            .OrderBy(name => name, StringComparer.Ordinal).ToList();

        // The calculation's settings as the algorithm runs them: who the player is, the rooms, then the open space step by
        // step. Each part says what it does under its name and has its own Defaults; a tooltip holds the detail of a field.
        // width: the space the settings have; column: beside the rooms, always open (no fold).
        void DrawSettings(float width, bool column)
        {
            EditorGUILayout.Space(column ? 2f : 6f);
            string title = state.IsDefault() ? "Calculation settings: defaults" : "Calculation settings: CHANGED";
            if (column)
                EditorGUILayout.LabelField(title, EditorStyles.largeLabel);
            else
            {
                state.showSettings = EditorGUILayout.Foldout(state.showSettings, title, true);
                if (!state.showSettings)
                    return;
            }
            float labelWidth = EditorGUIUtility.labelWidth;
            EditorGUIUtility.labelWidth = Mathf.Clamp(width * .45f, 150f, 260f);
            var fresh = new State();

            SettingsPart("The player and the scene",
                "Where the player can get decides where probes are needed; glass decides whether light passes between two sides.",
                state.pose == fresh.pose && Mathf.Approximately(state.radius, fresh.radius) && Mathf.Approximately(state.height, fresh.height)
                    && state.glassIsolates == fresh.glassIsolates,
                () => { state.pose = fresh.pose; state.radius = fresh.radius; state.height = fresh.height; state.glassIsolates = fresh.glassIsolates; },
                () =>
                {
                    state.pose = EditorGUILayout.Popup(new GUIContent("Player pose", "Decides where the player can get and stand: prone gets into the most places"), state.pose, PoseNames);
                    if ((Pose)state.pose == Pose.Custom)
                    {
                        EditorGUI.indentLevel++;
                        state.radius = EditorGUILayout.Slider("Radius, m", state.radius, .1f, .6f);
                        state.height = EditorGUILayout.Slider("Height, m", Mathf.Max(state.height, state.radius * 2f), state.radius * 2f, 2.2f);
                        EditorGUI.indentLevel--;
                    }
                    state.glassIsolates = EditorGUILayout.Toggle(new GUIContent("Glass separates light",
                        "On: glass is a wall for light (tinted, frosted glass): the layout keeps the two sides apart, and a glazed window gets no probes on its "
                        + "outer face. Off: the glass is clear, the light on both sides is one (a reception window, a glazed partition), and a glazed window "
                        + "gets probes on its outer face like an open one."), state.glassIsolates);
                });

            SettingsPart("Rooms (Calculate)",
                "Each room's free space as voxels; probes at its openings, corners and furniture, then the ones the others predict taken out.",
                Mathf.Approximately(state.cellSize, fresh.cellSize) && Mathf.Approximately(state.margin, fresh.margin)
                    && Mathf.Approximately(state.proxyMaxSize, fresh.proxyMaxSize) && Mathf.Approximately(state.minSpacing, fresh.minSpacing)
                    && Mathf.Approximately(state.redundancyError, fresh.redundancyError),
                () =>
                {
                    state.cellSize = fresh.cellSize; state.margin = fresh.margin; state.proxyMaxSize = fresh.proxyMaxSize;
                    state.minSpacing = fresh.minSpacing; state.redundancyError = fresh.redundancyError;
                },
                () =>
                {
                    state.cellSize = EditorGUILayout.Slider(new GUIContent("Voxel size, m", "Precision of the space calculation. Half the size is about eight times slower."),
                        state.cellSize, .025f, .2f);
                    state.margin = EditorGUILayout.Slider(new GUIContent("Margin around rooms, m",
                        "How much of the neighbouring rooms is taken in: their probes are needed to check that light does not leak through walls"), state.margin, 0f, 4f);
                    state.proxyMaxSize = EditorGUILayout.Slider(new GUIContent("Small objects as boxes, up to m",
                        "Furniture no larger than this on every axis counts as a solid box. 0 turns it off."), state.proxyMaxSize, 0f, 1.5f);
                    state.minSpacing = EditorGUILayout.Slider(new GUIContent("Min probe distance, m", "Probes of one room in line of sight closer than this are redundant"),
                        state.minSpacing, .1f, 1.5f);
                    state.redundancyError = EditorGUILayout.Slider(new GUIContent("Redundancy threshold",
                        "A probe is removed when the others predict its openness with this RMS error and neither coverage nor isolation gets worse. 0 removes none."),
                        state.redundancyError, 0f, .5f);
                });

            SettingsPart("Open space (Open Space)",
                "Five steps in order: a sparse start, the goal, a check of the light at the player's places, rounds of pairs (low over the ground "
                + "and over the head) where it is worst, and the probes no place needs taken out.",
                Mathf.Approximately(state.outdoorSpacing, fresh.outdoorSpacing) && Mathf.Approximately(state.outdoorTarget, fresh.outdoorTarget)
                    && state.outdoorBudget == fresh.outdoorBudget && state.outdoorRefine == fresh.outdoorRefine && state.OutdoorIsDefault(),
                () =>
                {
                    state.outdoorSpacing = fresh.outdoorSpacing; state.outdoorTarget = fresh.outdoorTarget; state.outdoorBudget = fresh.outdoorBudget;
                    state.outdoorRefine = fresh.outdoorRefine; state.outdoorSunTolerance = fresh.outdoorSunTolerance;
                    state.outdoorSkyTolerance = fresh.outdoorSkyTolerance; state.outdoorRoundSpacing = fresh.outdoorRoundSpacing;
                    state.outdoorMaxRounds = fresh.outdoorMaxRounds; state.outdoorSunGapRounds = fresh.outdoorSunGapRounds;
                    state.outdoorSunGapSpacing = fresh.outdoorSunGapSpacing;
                    state.outdoorPrune = fresh.outdoorPrune; state.outdoorPruneWorsen = fresh.outdoorPruneWorsen;
                },
                DrawOutdoorSettings);

            EditorGUIUtility.labelWidth = labelWidth;
            using (new EditorGUI.DisabledScope(state.IsDefault()))
            {
                if (GUILayout.Button("All Defaults", EditorStyles.miniButton, GUILayout.Width(100)))
                    state.ResetSettings();
            }
        }

        // A part of the settings: its name, (changed) and its own Defaults when it differs, what it does, its fields.
        static void SettingsPart(string title, string summary, bool isDefault, Action reset, Action fields)
        {
            EditorGUILayout.Space(4f);
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label(isDefault ? title : title + "  (changed)", EditorStyles.boldLabel);
                GUILayout.FlexibleSpace();
                using (new EditorGUI.DisabledScope(isDefault))
                    if (GUILayout.Button("Defaults", EditorStyles.miniButton, GUILayout.Width(70)))
                        reset();
            }
            EditorGUILayout.LabelField(summary, EditorStyles.wordWrappedMiniLabel);
            EditorGUI.indentLevel++;
            fields();
            EditorGUI.indentLevel--;
        }

        // One step of the open space: its name and what it does, then its fields.
        static void OutdoorStep(string title, string summary)
        {
            EditorGUILayout.Space(2f);
            EditorGUILayout.LabelField(title, EditorStyles.miniBoldLabel);
            EditorGUILayout.LabelField(summary, EditorStyles.wordWrappedMiniLabel);
        }

        void DrawOutdoorSettings()
        {
            OutdoorStep("1. Start", "Probes where the light changes (the edge of what is overhead, the ways into rooms) and over the rest of "
                + "the ground no further apart than the largest gap.");
            state.outdoorSpacing = EditorGUILayout.Slider(new GUIContent("Largest gap, m",
                "The open ground between the places where the light changes, and the rim of the ground, get a probe at most this far from the next"),
                state.outdoorSpacing, 4f, 32f);
            state.outdoorRefine = EditorGUILayout.Toggle(new GUIContent("Where light changes",
                "Probes about 6 m apart on both sides of the edge of what is overhead (a canopy, an arcade, a bridge, a crown) and by the ways into rooms"), state.outdoorRefine);

            OutdoorStep("2. Goal", "The rounds stop when this share of the player's places fails, at the budget, or when a round fixes too few "
                + "places for its probes.");
            state.outdoorTarget = EditorGUILayout.Slider(new GUIContent("Places allowed to fail, %",
                "The share of the player's places whose light may stay off when the rounds stop"), state.outdoorTarget, 1f, 40f);
            state.outdoorBudget = EditorGUILayout.IntField(new GUIContent("Most probes (0: no limit)",
                "The probe budget of the open space: no round adds past it, and the passes across the sun's shadow are off with one"), state.outdoorBudget);

            OutdoorStep("3. When a place fails", "At each player's place the probes' blend is compared with the light found by rays. Higher "
                + "values: fewer probes by small shadows (a car, a skip), softer shadows on the player.");
            state.outdoorSunTolerance = EditorGUILayout.Slider(new GUIContent("Sun error allowed",
                "The blend of the sun may be off by this much (0: shade, 1: full sun), over a body's width: a body astride a shadow's edge takes "
                + "any blend between its sides"), state.outdoorSunTolerance, .05f, .6f);
            state.outdoorSkyTolerance = EditorGUILayout.Slider(new GUIContent("Sky error allowed",
                "The same for the share of the sky seen (under a canopy, between buildings)"), state.outdoorSkyTolerance, .05f, .5f);

            OutdoorStep("4. Rounds", "Each round puts pairs at the worst failing places; then passes over the tetrahedra put pairs across the "
                + "sun's shadow where an edge between two probes crosses it.");
            state.outdoorMaxRounds = EditorGUILayout.IntSlider(new GUIContent("Most rounds", "Rounds stop earlier at the goal"),
                state.outdoorMaxRounds, 1, 60);
            state.outdoorRoundSpacing = EditorGUILayout.Slider(new GUIContent("Pairs of later rounds apart, m",
                "A pair a round adds stands at least this far across from the pairs of the rounds before (on its level): a place a pair beside it "
                + "did not fix gets no pile of pairs half a metre apart. 0: no limit"), state.outdoorRoundSpacing, 0f, 4f);
            state.outdoorSunGapRounds = EditorGUILayout.IntSlider(new GUIContent("Passes across the sun's shadow",
                "An edge of the tetrahedra at least 3 m long over the player's ground, its ends set apart by the sun's shadow, gets a pair on "
                + "each side of where the shadow crosses it. 0: none"), state.outdoorSunGapRounds, 0, 6);
            using (new EditorGUI.DisabledScope(state.outdoorSunGapRounds == 0))
                state.outdoorSunGapSpacing = EditorGUILayout.Slider(new GUIContent("Crossings of the shadow apart, m",
                    "A crossing of the sun's shadow this close (across, on its level) to one that got a pair gets none: neighbouring edges by a "
                    + "car's or a skip's shadow do not pile pairs there. Lower: more probes, sharper small shadows. 0: no limit"),
                    state.outdoorSunGapSpacing, 0f, 3f);

            OutdoorStep("5. Clean-up", "Probes whose removal fails no place are taken out, a few far apart at a time, and checked again.");
            state.outdoorPrune = EditorGUILayout.Toggle(new GUIContent("Take out probes no place needs",
                "Off: every probe the rounds added stays"), state.outdoorPrune);
            using (new EditorGUI.DisabledScope(!state.outdoorPrune))
                state.outdoorPruneWorsen = EditorGUILayout.Slider(new GUIContent("Worse a failing place may get",
                    "A probe goes when taking it out makes no place fail and no failing place worse by more than this. Higher: more probes taken out"),
                    state.outdoorPruneWorsen, 0f, .5f);
        }

        // ── The result ──

        void DrawResultPanel()
        {
            EditorGUILayout.Space(6f);
            if (sceneChanged)
                EditorGUILayout.HelpBox("The scene was changed during or after this calculation: the result and the checks of the draft go by the geometry "
                    + "as it was. Calculate again before taking the result into the draft.", MessageType.Warning);
            // Count and colours in one line; a role's full name is its tooltip.
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label($"Result: {MeshValidation.Plural(roleCounts.Sum(), Probe, Probes)}", EditorStyles.boldLabel, GUILayout.ExpandWidth(false));
                GUILayout.Space(8f);
                for (int role = 0; role < roleCounts.Length; role++)
                {
                    // A role no calculation of rooms gives is named only when the result has it.
                    if (role >= (int)ProbeRole.Manual && roleCounts[role] == 0)
                        continue;
                    var rect = GUILayoutUtility.GetRect(12f, 12f, GUILayout.Width(12f), GUILayout.Height(EditorGUIUtility.singleLineHeight));
                    EditorGUI.DrawRect(new Rect(rect.x, rect.y + 3f, 12f, 12f), RoleColors[role]);
                    GUILayout.Label(new GUIContent($"{RoleShort[role]} {roleCounts[role]}", RoleNames[role]), GUILayout.ExpandWidth(false));
                    GUILayout.Space(6f);
                }
                GUILayout.FlexibleSpace();
            }
            EditorGUI.BeginChangeCheck();
            using (new EditorGUILayout.HorizontalScope())
            {
                state.showLinks = GUILayout.Toggle(state.showLinks, new GUIContent("Links", "Yellow lines: the probes Unity blends light between, as a LightProbeGroup shows them"),
                    EditorStyles.miniButtonLeft);
                var reference = result.Reference;
                using (new EditorGUI.DisabledScope(reference.InScope == 0))
                    state.compareReference = GUILayout.Toggle(state.compareReference, new GUIContent(
                        reference.InScope == 0 ? "Hand-placed: none" : $"Hand-placed: {reference.WithinFar} of {reference.InScope} matched",
                        $"Compare with the probes placed by hand: circles are theirs, a cross is one with no probe of the result within {ProbeReferenceMatch.Far} m"),
                        EditorStyles.miniButtonRight);
            }
            if (EditorGUI.EndChangeCheck())
                SceneView.RepaintAll();
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(!CanTakeResult))
                {
                    if (GUILayout.Button(new GUIContent("Take Result into the Draft ›", "The calculated probes go into the draft, where they are edited and written to a "
                        + "LightProbeGroup. Your edits in the draft are kept."), EditorStyles.miniButton, GUILayout.ExpandWidth(false)))
                        TakeResultIntoDraft();
                }
                GUILayout.FlexibleSpace();
                if (GUILayout.Button(new GUIContent("Save Report", "Write the calculation as a text file under Library/: what was asked for, the numbers, "
                    + "the places a room is not enclosed with the objects next to them, the openings the player cannot pass, every probe with its reason"),
                    EditorStyles.miniButton, GUILayout.ExpandWidth(false)))
                    SaveReport();
            }

            DrawProblems();
            DrawNotes();
            if (DebugUi.Enabled)
                DrawDebugPanel();
            if (selected >= 0 && selected < result.Candidates.Count)
            {
                var probe = result.Candidates[selected];
                EditorGUILayout.HelpBox($"Selected probe: {RoleNames[(int)ProbeResultSummary.RoleOf(probe.purpose)].ToLowerInvariant()}.\n{probe.reason}\nCheck: {probe.check}",
                    MessageType.None);
            }
        }

        // The result as a text file, shown in the file browser: what one sends along with a question about a room.
        void SaveReport()
        {
            try
            {
                string path = ProbeRunReport.Write(result, ProbeRunReport.Lines(result, runSettings, runScene, sceneChanged));
                SetStatus($"Report saved: {path}", false);
                EditorUtility.RevealInFinder(path);
            }
            catch (Exception e) when (e is System.IO.IOException || e is UnauthorizedAccessException)
            {
                UvtLog.Error($"Light Probes: the report was not written. {e.Message}");
                SetStatus($"The report was not written: {e.Message}", true);
            }
        }

        // Problem places by room, folded by default: a line per room and one button that walks the camera through its places.
        void DrawProblems()
        {
            // What the check leaves out is said first; the places it measured follow, the open space's too.
            string notChecked = ProbeResultSummary.Unchecked(result);
            if (notChecked != null)
                EditorGUILayout.LabelField(notChecked, EditorStyles.wordWrappedMiniLabel);
            if (result.Outdoor != null && result.Layout.Points.Count == 0)
                return;
            if (problems.Count == 0 && roomNotes.Count == 0)
            {
                EditorGUILayout.LabelField("No problems: every place the player can be at is inside the probes and no light from behind a wall is mixed in.",
                    EditorStyles.wordWrappedMiniLabel);
                return;
            }
            int places = problems.Sum(room => room.Places.Count);
            string title = places > 0 ? $"Places to look at: {places} in {MeshValidation.Plural(problems.Count, "room", "rooms")}" : "No places to look at";
            if (roomNotes.Count > 0)
                title += $"; remarks on {MeshValidation.Plural(roomNotes.Count, "room", "rooms")}";
            showProblems = EditorGUILayout.Foldout(showProblems, new GUIContent(title,
                "Orange dots in the scene are outside the probes (an object there is lit worse), red ones have light from behind a wall mixed in."), true);
            if (!showProblems)
                return;
            EditorGUI.indentLevel++;
            foreach (var (room, note) in roomNotes)
                EditorGUILayout.LabelField(new GUIContent($"{room}: {note}", note), EditorStyles.miniLabel);
            foreach (var room in problems)
            {
                var parts = new List<string>();
                if (room.Outside > 0)
                    parts.Add($"outside the probes {room.Outside}");
                if (room.Leaking > 0)
                    parts.Add($"light from behind a wall {room.Leaking} (up to {room.MaxLeak:0.00})");
                StepRow("problem/" + room.Room, $"{room.Room}: {string.Join(", ", parts)}", room.Places);
            }
            EditorGUI.indentLevel--;
        }

        // What the layout says about the run in words (the lines come from the calculation).
        void DrawNotes()
        {
            var notes = result.Layout.Notes;
            if (notes == null || notes.Count == 0)
                return;
            showNotes = EditorGUILayout.Foldout(showNotes, $"Notes of the calculation: {notes.Count}", true);
            if (!showNotes)
                return;
            EditorGUI.indentLevel++;
            foreach (string note in notes)
                EditorGUILayout.LabelField(note, EditorStyles.wordWrappedMiniLabel);
            EditorGUI.indentLevel--;
        }

        // One line and one button that walks through the places: each press shows the next one.
        void StepRow(string key, string text, IReadOnlyList<Vector3> places, Action<int> shown = null)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.LabelField(new GUIContent(text, text), EditorStyles.miniLabel);
                cursor.TryGetValue(key, out int at);
                if (GUILayout.Button(new GUIContent("Show ›", places.Count > 1 ? $"Next place: {at % places.Count + 1} of {places.Count}" : "Frame it in the Scene view"),
                        EditorStyles.miniButton, GUILayout.Width(64)))
                {
                    shown?.Invoke(at % places.Count);
                    Frame(places[at % places.Count]);
                    cursor[key] = at + 1;
                }
            }
        }

        static void Frame(Vector3 point)
        {
            if (SceneView.lastActiveSceneView != null)
                SceneView.lastActiveSceneView.Frame(new Bounds(point, Vector3.one * 3.5f), false);
            SceneView.RepaintAll();
        }

        // ── Scene view ──

        public void OnSceneGUI(SceneView sv)
        {
            // The Scene view's own Gizmos switch hides it too, like any gizmo.
            if (run != null || !state.showInScene || !sv.drawGizmos)
                return;
            DrawOverlay(sv);
            DrawAreasScene();
            InspectScene(sv);
            // The Groups step shows the scene's groups only: dark probes, the draft or a result on top would hide which set a probe is of.
            if ((Step)state.step == Step.Groups)
            {
                DrawGroupsScene();
                return;
            }
            DrawBakedScene(sv);
            DrawPredictionScene();
            if (ShowsDraft)
            {
                DrawDraftScene(sv);
                return;
            }
            if (result == null)
                return;
            if (DebugInScene)
            {
                DrawDebugScene(sv);
                return;
            }
            bool repaint = Event.current.type == EventType.Repaint;
            if (state.showLinks && repaint)
            {
                Handles.color = new Color(1f, .92f, .4f, .35f);
                foreach (var (a, b) in result.Edges)
                    Handles.DrawLine(a, b);
            }
            var candidates = result.Candidates;
            for (int i = 0; i < candidates.Count; i++)
            {
                var candidate = candidates[i];
                if (candidate.status != ProbeCandidateStatus.Accepted || ProbeHidden(candidate.zone, candidate.position))
                    continue;
                Handles.color = RoleColors[(int)ProbeResultSummary.RoleOf(candidate.purpose)];
                float size = HandleUtility.GetHandleSize(candidate.position) * .12f;
                if (repaint && ProbeMarked(candidate.zone, candidate.position))
                {
                    var color = Handles.color;
                    Handles.color = Color.white;
                    Handles.DrawWireDisc(candidate.position, SceneView.currentDrawingSceneView != null
                        ? SceneView.currentDrawingSceneView.camera.transform.forward : Vector3.up, size * 1.5f, 2f);
                    Handles.color = color;
                }
                if (Handles.Button(candidate.position, Quaternion.identity, size, size, Handles.SphereHandleCap))
                {
                    selected = i;
                    RequestRepaint?.Invoke();
                }
            }
            if (!repaint)
                return;
            if (state.compareReference)
                DrawReference();
            if (state.showProblemPoints)
                DrawProblemPoints(result.Layout);
            if (selected >= 0 && selected < candidates.Count)
            {
                var probe = candidates[selected];
                Handles.color = Color.white;
                Handles.DrawWireDisc(probe.position, Vector3.up, .15f, 2f);
                Handles.Label(probe.position + Vector3.up * .2f, $"{RoleNames[(int)ProbeResultSummary.RoleOf(probe.purpose)]}\n{probe.reason}", EditorStyles.helpBox);
            }
        }

        // Only the problem points: outside the probes (orange) and above the behind-the-wall threshold (red).
        static void DrawProblemPoints(ProbeLayoutReport layout)
        {
            float threshold = new ProbeLayoutSettings().LeakThreshold;
            foreach (var point in layout.Points)
            {
                if (!ProbeResultSummary.IsProblem(point, threshold))
                    continue;
                Handles.color = point.inside ? Color.red : new Color(1f, .5f, 0f);
                Handles.DotHandleCap(0, point.position, Quaternion.identity, HandleUtility.GetHandleSize(point.position) * .05f, EventType.Repaint);
            }
        }

        void DrawReference()
        {
            Handles.color = new Color(1f, 1f, 1f, .8f);
            foreach (var point in result.ReferencePoints)
                Handles.DrawWireDisc(point, Vector3.up, .08f);
            Handles.color = Color.white;
            foreach (var point in result.Reference.Unmatched)
            {
                Handles.DrawLine(point + new Vector3(-.1f, 0f, -.1f), point + new Vector3(.1f, 0f, .1f), 2f);
                Handles.DrawLine(point + new Vector3(-.1f, 0f, .1f), point + new Vector3(.1f, 0f, -.1f), 2f);
            }
        }

        // ── Debug (Show Debug UI): the run as its author looks at it. A layer of the voxel grid, the openings, every candidate with
        // the rejected ones, and the run's numbers. Drawn instead of the result; nothing here changes anything. ──

        bool showDebug, debugScene, sliceOnTop, debugRejected = true, debugCandidates = true, debugUsePoints;
        ProbeSliceLayers sliceShow = ProbeSliceLayers.All;
        int sliceLayer;
        bool sliceDirty = true;
        Texture2D slice;
        Material sliceMaterial;
        List<string> debugStats;
        ProbeRunResult debugStatsOf;

        // Rooms calculated one at a time leave only the last room's space: there is no one grid to show.
        bool DebugHasSpace => result != null && result.Rooms == null && result.Analysis != null;

        bool DebugInScene => DebugUi.Enabled && debugScene && DebugHasSpace;

        void DrawDebugPanel()
        {
            showDebug = EditorGUILayout.Foldout(showDebug, "Debug: the voxel grid, every candidate, the run's numbers", true);
            if (!showDebug)
                return;
            EditorGUI.indentLevel++;
            if (!DebugHasSpace)
            {
                EditorGUILayout.LabelField(result.Outdoor != null ? "An open space is not voxelised: there is no grid to show. The numbers below are of the run."
                    : "The rooms were calculated one at a time: there is no one voxel grid to show. The numbers below are of the whole run.",
                    EditorStyles.wordWrappedMiniLabel);
            }
            else
            {
                var grid = result.Analysis.Grid;
                EditorGUI.BeginChangeCheck();
                debugScene = EditorGUILayout.ToggleLeft(new GUIContent("Show in the Scene view instead of the result",
                    "A horizontal layer of the voxel grid, the openings between rooms, the places not enclosed and every candidate."), debugScene);
                using (new EditorGUI.DisabledScope(!debugScene))
                {
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        sliceLayer = EditorGUILayout.IntSlider(new GUIContent("Layer", "The height of the slice, in cells from the bottom of the grid"), sliceLayer, 0, grid.SizeY - 1);
                        GUILayout.Label($"y {ProbeDebugView.LayerHeight(grid, sliceLayer):0.00} m", EditorStyles.miniLabel, GUILayout.Width(64));
                    }
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        GUILayout.Space(EditorGUI.indentLevel * 15f);
                        SliceToggle(ProbeSliceLayers.Geometry, "Geometry", EditorStyles.miniButtonLeft);
                        SliceToggle(ProbeSliceLayers.Free, "Free", EditorStyles.miniButtonMid);
                        SliceToggle(ProbeSliceLayers.Reachable, "Player", EditorStyles.miniButtonMid);
                        SliceToggle(ProbeSliceLayers.Leaks, "Not enclosed", EditorStyles.miniButtonMid);
                        SliceToggle(ProbeSliceLayers.Portals, "Openings", EditorStyles.miniButtonRight);
                    }
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        GUILayout.Space(EditorGUI.indentLevel * 15f);
                        debugCandidates = GUILayout.Toggle(debugCandidates, "Candidates", EditorStyles.miniButtonLeft);
                        debugRejected = GUILayout.Toggle(debugRejected, new GUIContent("Rejected", "Small red spheres: candidates a check turned down; click one to read why"),
                            EditorStyles.miniButtonMid);
                        debugUsePoints = GUILayout.Toggle(debugUsePoints, new GUIContent("Problem places", "Outside the probes (orange) and with light from behind a wall (red)"),
                            EditorStyles.miniButtonMid);
                        sliceOnTop = GUILayout.Toggle(sliceOnTop, new GUIContent("On top", "Draw the slice over the scene's geometry"), EditorStyles.miniButtonRight);
                    }
                }
                if (EditorGUI.EndChangeCheck())
                {
                    // The Scene view shows the draft or the debug view; an empty draft is shown while it is edited.
                    if (debugScene)
                    {
                        state.showDraft = false;
                        editDraft = false;
                    }
                    sliceDirty = true;
                    SceneView.RepaintAll();
                }
                if (debugScene)
                    DrawSliceLegend();
            }

            if (debugStats == null || debugStatsOf != result)
            {
                debugStats = ProbeDebugView.Stats(result);
                debugStatsOf = result;
            }
            foreach (string line in debugStats)
                EditorGUILayout.LabelField(line, EditorStyles.wordWrappedMiniLabel);
            if (DebugHasSpace)
            {
                foreach (var leak in result.Analysis.Leaks.Take(12))
                    StepRow("debug/leak/" + leak.bounds.center, $"Not enclosed, {leak.zone}: {leak.cells:N0} cells, "
                        + $"{leak.bounds.size.x:0.00}×{leak.bounds.size.y:0.00}×{leak.bounds.size.z:0.00} m", new[] { leak.bounds.center });
            }
            if (selected >= 0 && selected < result.Candidates.Count)
                EditorGUILayout.HelpBox(ProbeDebugView.Describe(result.Candidates[selected], selected), MessageType.None);
            EditorGUI.indentLevel--;
        }

        void SliceToggle(ProbeSliceLayers layer, string label, GUIStyle style)
        {
            bool on = GUILayout.Toggle((sliceShow & layer) != 0, label, style);
            sliceShow = on ? sliceShow | layer : sliceShow & ~layer;
        }

        static void DrawSliceLegend()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Space(EditorGUI.indentLevel * 15f);
                foreach (var (name, color) in ProbeDebugView.Legend)
                {
                    var rect = GUILayoutUtility.GetRect(10f, 10f, GUILayout.Width(10f), GUILayout.Height(EditorGUIUtility.singleLineHeight));
                    EditorGUI.DrawRect(new Rect(rect.x, rect.y + 4f, 10f, 10f), new Color32(color.r, color.g, color.b, 255));
                    GUILayout.Label(name, EditorStyles.miniLabel, GUILayout.ExpandWidth(false));
                }
                GUILayout.FlexibleSpace();
            }
        }

        void ReleaseDebug()
        {
            if (slice != null)
                UnityEngine.Object.DestroyImmediate(slice);
            if (sliceMaterial != null)
                UnityEngine.Object.DestroyImmediate(sliceMaterial);
            slice = null;
            sliceMaterial = null;
            sliceDirty = true;
        }

        void DrawDebugScene(SceneView sv)
        {
            var space = result.Analysis;
            var grid = space.Grid;
            if (Event.current.type == EventType.Repaint)
            {
                DrawSlice(space);
                Handles.color = new Color(1f, 1f, 1f, .5f);
                var size = new Vector3(grid.SizeX, grid.SizeY, grid.SizeZ) * grid.CellSize;
                using (new Handles.DrawingScope(Matrix4x4.Rotate(grid.Rotation)))
                    Handles.DrawWireCube(grid.Origin + size * .5f, size);
                if ((sliceShow & ProbeSliceLayers.Leaks) != 0)
                {
                    Handles.color = Color.red;
                    foreach (var leak in space.Leaks)
                        Handles.DrawWireCube(leak.bounds.center, leak.bounds.size + Vector3.one * grid.CellSize);
                }
                if ((sliceShow & ProbeSliceLayers.Portals) != 0)
                {
                    Handles.color = Color.yellow;
                    foreach (var portal in space.Portals)
                    {
                        using (new Handles.DrawingScope(Matrix4x4.Rotate(grid.Rotation)))
                            Handles.DrawWireCube(portal.localBounds.center, portal.localBounds.size);
                        Handles.Label(portal.bounds.center, $"{space.Zones[portal.zoneA].name}\n↔ {space.Zones[portal.zoneB].name}", EditorStyles.helpBox);
                    }
                }
                if (state.compareReference)
                    DrawReference();
                if (debugUsePoints)
                    DrawProblemPoints(result.Layout);
            }
            if (debugCandidates)
                DrawDebugCandidates(sv);
        }

        // The layer as a textured quad in the grid's own axes, turned into the world.
        void DrawSlice(ProbeSpaceAnalysis space)
        {
            var grid = space.Grid;
            if (slice == null || slice.width != grid.SizeX || slice.height != grid.SizeZ)
            {
                if (slice != null)
                    UnityEngine.Object.DestroyImmediate(slice);
                slice = new Texture2D(grid.SizeX, grid.SizeZ, TextureFormat.RGBA32, false)
                    { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave };
                sliceDirty = true;
            }
            if (sliceDirty)
            {
                slice.SetPixels32(ProbeDebugView.Slice(space, sliceLayer, sliceShow));
                slice.Apply(false);
                sliceDirty = false;
            }
            if (sliceMaterial == null)
            {
                var shader = Shader.Find("UI/Default");
                if (shader == null)
                    return;
                sliceMaterial = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            }
            sliceMaterial.mainTexture = slice;
            sliceMaterial.SetInt("unity_GUIZTestMode", (int)(sliceOnTop ? UnityEngine.Rendering.CompareFunction.Always : UnityEngine.Rendering.CompareFunction.LessEqual));
            sliceMaterial.SetPass(0);
            float y = ProbeDebugView.LayerHeight(grid, sliceLayer);
            float x0 = grid.Origin.x, z0 = grid.Origin.z, x1 = x0 + grid.SizeX * grid.CellSize, z1 = z0 + grid.SizeZ * grid.CellSize;
            GL.PushMatrix();
            GL.Begin(GL.QUADS);
            GL.Color(Color.white);
            GL.TexCoord2(0f, 0f); GL.Vertex(grid.Rotation * new Vector3(x0, y, z0));
            GL.TexCoord2(1f, 0f); GL.Vertex(grid.Rotation * new Vector3(x1, y, z0));
            GL.TexCoord2(1f, 1f); GL.Vertex(grid.Rotation * new Vector3(x1, y, z1));
            GL.TexCoord2(0f, 1f); GL.Vertex(grid.Rotation * new Vector3(x0, y, z1));
            GL.End();
            GL.PopMatrix();
        }

        // Every candidate: accepted by what it is for, the neighbours' context ones grey, rejected ones small and red; a line to
        // where a moved one was found and a dotted one between the two of a pair.
        void DrawDebugCandidates(SceneView sv)
        {
            var candidates = result.Candidates;
            bool repaint = Event.current.type == EventType.Repaint;
            for (int i = 0; i < candidates.Count; i++)
            {
                var candidate = candidates[i];
                bool rejected = candidate.status == ProbeCandidateStatus.Rejected;
                if (rejected && !debugRejected)
                    continue;
                float size = HandleUtility.GetHandleSize(candidate.position) * (candidate.status == ProbeCandidateStatus.Accepted ? .12f : .07f);
                Handles.color = rejected ? new Color(1f, .2f, .2f, .7f)
                    : candidate.status == ProbeCandidateStatus.Context ? new Color(.6f, .6f, .6f, .8f)
                    : ProbeDebugView.PurposeColor(candidate.purpose);
                if (Handles.Button(candidate.position, Quaternion.identity, size, size, Handles.SphereHandleCap))
                {
                    selected = i;
                    RequestRepaint?.Invoke();
                }
                if (!repaint)
                    continue;
                if (candidate.status == ProbeCandidateStatus.Ambiguous)
                {
                    Handles.color = Color.magenta;
                    Handles.DrawWireDisc(candidate.position, sv.camera.transform.forward, size * 1.3f, 2f);
                }
                if (candidate.pair > i && candidate.pair < candidates.Count && !rejected && candidates[candidate.pair].status != ProbeCandidateStatus.Rejected)
                {
                    Handles.color = new Color(.3f, 1f, .3f, .6f);
                    Handles.DrawDottedLine(candidate.position, candidates[candidate.pair].position, 3f);
                }
                if ((candidate.position - candidate.found).sqrMagnitude > 1e-6f)
                {
                    Handles.color = new Color(1f, 1f, 1f, .5f);
                    Handles.DrawLine(candidate.found, candidate.position);
                }
            }
            if (!repaint || selected < 0 || selected >= candidates.Count)
                return;
            var chosen = candidates[selected];
            Handles.color = Color.white;
            Handles.DrawWireDisc(chosen.position, Vector3.up, .15f, 2f);
            Handles.Label(chosen.position + Vector3.up * .2f, $"#{selected} {chosen.purpose}\n{chosen.check}", EditorStyles.helpBox);
        }

        // ── The draft: the probes of a result taken into a ProbeDraft, edited in the Scene view and written to a LightProbeGroup.
        // The draft is the scene's own, saved under Library/ after every change. ──

        static readonly string[] OriginNames = { "from the calculation", "added by hand", "from the calculation, moved", "from a group" };

        const double SaveRetrySeconds = 2.0;
        const double OverlapSeconds = 1.0;

        ProbeDraft draft;
        // The scene the draft was loaded for: two unsaved scenes, one after the other, share an empty path.
        Scene draftScene;
        readonly List<int> draftSelection = new List<int>();
        // Probes with a remark (a duplicate), by index; worked out again when the draft changes.
        Dictionary<int, ProbeDraftIssue> draftIssues = new Dictionary<int, ProbeDraftIssue>();
        // The coverage of the draft as it was at the press of the button; gone with the next change to the draft.
        ProbeLayoutReport draftReport;
        List<ProbeRoomProblems> draftProblems;
        bool showDraftProblems;
        int issuesVersion = -1;
        string newGroupName = "";
        List<LightProbeGroup> overlapping;
        int overlapVersion = -1;
        LightProbeGroup overlapTarget;
        string draftMessage = "";
        bool draftMessageIsError, editDraft, saveScheduled;
        double overlapAt;

        // The saved path and retry belong to the editor session. Only visible tabs are held by the event handlers.
        static readonly HashSet<LightProbesTool> activeDraftTabs = new HashSet<LightProbesTool>();
        // Drafts whose file could not be written, the current one or one of a scene already left: kept until a retry writes them.
        static readonly List<ProbeDraft> unsaved = new List<ProbeDraft>();
        static double retryAt;
        // Keep the last path until sceneClosed. Saved, inactive drafts can still be released to disk.
        static readonly Dictionary<Scene, string> scenePaths = new Dictionary<Scene, string>();
        // The first write at a new scene path must never replace a draft another writer already owns.
        static readonly HashSet<ProbeDraft> firstWrites = new HashSet<ProbeDraft>();
        static readonly Dictionary<Scene, ProbeDraft> untitledDrafts = new Dictionary<Scene, ProbeDraft>();

        // Undo's callback is a static delegate: the tab joins and leaves it here.
        static void UndoRedo(Undo.UndoRedoCallback callback, bool on)
        {
            if (on) Undo.undoRedoPerformed += callback;
            else Undo.undoRedoPerformed -= callback;
        }

        void ActivateDraft()
        {
            activeDraftTabs.Add(this);
            UndoRedo(OnUndoRedo, true);
            ReplaceDraft(SceneManager.GetActiveScene());
        }

        void DeactivateDraft()
        {
            activeDraftTabs.Remove(this);
            UndoRedo(OnUndoRedo, false);
            editDraft = false;
            var held = draft;
            draft = null;
            saveScheduled = false;
            SaveAndReleaseIfHidden(held); // A pathless draft stays in untitledDrafts until its scene is saved or closed.
        }

        // A draft the tab no longer shows: written and destroyed, or, when its file cannot be written now, kept for the retry.
        static void SaveAndReleaseIfHidden(ProbeDraft old)
        {
            if (SaveDraft(old) && old != null && !activeDraftTabs.Any(tab => tab.draft == old))
                UnityEngine.Object.DestroyImmediate(old);
        }

        static ProbeDraft WaitingAt(string path) => unsaved.Find(waiting => waiting != null && waiting.scenePath == path);

        static IEnumerable<LightProbesTool> Viewing(Scene scene) =>
            activeDraftTabs.Where(tab => tab.draft != null && tab.draftScene == scene);

        static void SetViewedDraft(IEnumerable<LightProbesTool> tabs, ProbeDraft replacement)
        {
            foreach (var tab in tabs)
            {
                tab.draft = replacement;
                tab.saveScheduled = false;
            }
        }

        // A draft waiting for its file or already on disk at this scene path.
        static bool HasDraftAt(string path) =>
            WaitingAt(path) != null || System.IO.File.Exists(ProbeDraft.PathFor(ProbeDraft.Folder, path));

        // The draft that goes to a scene's new path: its own copy of one still waiting for the old path's file,
        // the one held, or the old path's file.
        static ProbeDraft DraftFollowing(ProbeDraft held, ProbeDraft pending, string previous)
        {
            if (pending == null)
                return held != null ? held : ProbeDraft.Load(previous);
            // A and B must retry independent snapshots, including edits made to B after this save.
            return Snapshot(pending);
        }

        static ProbeDraft Snapshot(ProbeDraft source)
        {
            var copy = UnityEngine.Object.Instantiate(source);
            copy.hideFlags = HideFlags.DontSave;
            return copy;
        }

        // Writes the edits still waiting for their delayed write to the old path before the draft follows the new one.
        // A first write that finds another draft at the old path puts the edits aside there and destroys the source:
        // the new path still takes them, from a snapshot made before the write.
        static ProbeDraft FlushBeforeMove(ProbeDraft source)
        {
            var snapshot = Snapshot(source);
            SaveDraft(source);
            if (source == null)
                return snapshot;
            UnityEngine.Object.DestroyImmediate(snapshot);
            return source;
        }

        static void OnSceneSaved(Scene scene)
        {
            string path = scene.path;
            if (string.IsNullOrEmpty(path) || !scenePaths.TryGetValue(scene, out var previous) || path == previous)
                return;

            scenePaths[scene] = path;
            untitledDrafts.Remove(scene, out var source);
            var views = Viewing(scene).ToArray();
            if (views.Length > 0)
            {
                source = views[0].draft;
                // Flush the source before following the new path if a UI edit hasn't reached its delayed write yet.
                if (!string.IsNullOrEmpty(previous) && views.Any(tab => tab.saveScheduled))
                    source = FlushBeforeMove(source);
            }
            var pendingSource = WaitingAt(previous);
            if (!string.IsNullOrEmpty(previous) && HasDraftAt(path))
            {
                // B already has a draft. Leave both files in place and select B on the next draw.
                SetViewedDraft(views, null);
                if (source != null && source != pendingSource)
                    UnityEngine.Object.DestroyImmediate(source);
                return;
            }

            source = DraftFollowing(source, pendingSource, previous);
            source.scenePath = path;
            firstWrites.Add(source);
            SetViewedDraft(views, source);
            SaveAndReleaseIfHidden(source);
        }

        static void OnSceneClosed(Scene scene)
        {
            if (!scenePaths.Remove(scene))
                return;
            if (scenePaths.Count == 0)
            {
                EditorSceneManager.sceneSaved -= OnSceneSaved;
                EditorSceneManager.sceneClosed -= OnSceneClosed;
            }
            untitledDrafts.Remove(scene, out var untitled);
            var views = Viewing(scene).ToArray();
            var closing = views.FirstOrDefault()?.draft;
            SetViewedDraft(views, null);
            if (untitled != null)
                UnityEngine.Object.DestroyImmediate(untitled);
            else
                SaveAndReleaseIfHidden(closing);
        }

        static ProbeDraft GetSceneDraft(Scene scene)
        {
            string path = scene.path;
            if (!scenePaths.ContainsKey(scene))
            {
                if (scenePaths.Count == 0)
                {
                    EditorSceneManager.sceneSaved += OnSceneSaved;
                    EditorSceneManager.sceneClosed += OnSceneClosed;
                }
                scenePaths.Add(scene, path);
            }
            if (!string.IsNullOrEmpty(path))
                return Viewing(scene).FirstOrDefault()?.draft ?? WaitingAt(path) ?? ProbeDraft.Load(path);
            if (!untitledDrafts.TryGetValue(scene, out var held))
            {
                held = ProbeDraft.Create(path);
                untitledDrafts.Add(scene, held);
            }
            return held;
        }

        internal ProbeDraft ReplaceDraft(Scene scene)
        {
            if (result != null && runScene != scene)
            {
                SetResult(null);
                SetStatus("The scene changed: the result was dropped.", false);
            }
            OnSceneSaved(scene); // A draw can also observe a changed path before the save callback.
            if (draft != null && draftScene == scene && draft.scenePath == scene.path)
                return draft;
            var old = draft;
            draft = null;
            draftScene = scene;
            SetDraftMessage("", false);
            SaveAndReleaseIfHidden(old);
            saveScheduled = false;
            draft = GetSceneDraft(scene);
            draftSelection.Clear();
            draftIssues.Clear();
            issuesVersion = -1;
            draftReport = null;
            overlapVersion = -1;
            // The findings are of the scene that was open.
            dark = null;
            measured = null;
            return draft;
        }

        void OnUndoRedo()
        {
            if (draft == null)
                return;
            OnHierarchyChanged();
            SetDraftMessage("", false);
            draft.version++;
            if (!draftMessageIsError)
                SetDraftMessage("", false);
            DraftChanged();
        }

        internal void DraftChanged()
        {
            draftSelection.RemoveAll(index => index < 0 || index >= draft.probes.Count);
            // One write per editor tick, not one per drag frame.
            if (!saveScheduled)
            {
                saveScheduled = true;
                // The draft that changed, not whatever the field holds by then (another scene's after a switch).
                var changed = draft;
                Later(() =>
                {
                    // Switching drafts already parked the edit, wrote it, or handed it to RetrySave.
                    if (!saveScheduled || changed == null || changed != draft)
                        return;
                    saveScheduled = false;
                    SaveDraft(changed);
                });
            }
            RequestRepaint?.Invoke();
            SceneView.RepaintAll();
        }

        // A file held by another program (an antivirus, a sync client) must not lose the edit or throw out of the editor
        // loop: the draft stays in memory, the tab says so, and the write is tried again every few seconds.
        // A pathless draft stays with its scene; a failed file write stays on the retry list.
        static bool SaveDraft(ProbeDraft changed)
        {
            if (changed == null)
                return true;
            if (string.IsNullOrEmpty(changed.scenePath))
                return false;
            bool saved = false;
            try
            {
                bool adopted = WriteDraftFile(changed);
                saved = true;
                bool retried = unsaved.Remove(changed);
                if (!adopted)
                {
                    SetViewedDraft(activeDraftTabs.Where(tab => tab.draft == changed), null);
                    UnityEngine.Object.DestroyImmediate(changed);
                }
                if (retried && unsaved.Count == 0)
                    foreach (var tab in activeDraftTabs)
                        tab.SetDraftMessage("Draft saved.", false);
            }
            catch (Exception error) when (error is System.IO.IOException || error is UnauthorizedAccessException)
            {
                if (unsaved.Count == 0)
                    UvtLog.Warn($"Light probes: the draft was not saved to {changed.FilePath}: {error.Message}. Trying again every {SaveRetrySeconds:0} s.");
                foreach (var tab in activeDraftTabs)
                    tab.SetDraftMessage($"Draft not saved: {changed.FilePath} is in use ({error.Message}). The edits are in memory; the write is tried again every {SaveRetrySeconds:0} s.", true);
                if (!unsaved.Contains(changed))
                    unsaved.Add(changed);
                retryAt = EditorApplication.timeSinceStartup + SaveRetrySeconds;
                Updates(RetrySave, true);
            }
            foreach (var tab in activeDraftTabs)
                tab.RequestRepaint?.Invoke();
            return saved;
        }

        // False means the destination already has its own draft and the incoming edit has been put aside.
        static bool WriteDraftFile(ProbeDraft changed)
        {
            if (!firstWrites.Contains(changed))
            {
                changed.Save();
                return true;
            }
            var owner = WaitingAt(changed.scenePath);
            bool adopted = (owner == null || owner == changed) && changed.TrySaveNew();
            if (!adopted)
                changed.SaveIncoming();
            firstWrites.Remove(changed);
            return adopted;
        }

        static void RetrySave()
        {
            if (EditorApplication.timeSinceStartup < retryAt)
                return;
            Updates(RetrySave, false);
            foreach (var waiting in unsaved.ToArray())
                SaveAndReleaseIfHidden(waiting);
            unsaved.RemoveAll(waiting => waiting == null);
        }

        // The draft's own check compares scene paths; the scene itself is compared here, since a prefab's stage and an unsaved
        // scene both have an empty path.
        string TargetError(LightProbeGroup target) =>
            target != null && target.gameObject.scene != draftScene ? "The group and the draft belong to different scenes." : draft.WriteTargetError(target);

        void SetDraftMessage(string text, bool error)
        {
            draftMessage = text;
            draftMessageIsError = error;
        }

        // The draft is drawn in the Scene view instead of the result.
        // An emptied draft still being edited stays in the Scene view: the next Ctrl+click puts its first probe.
        bool ShowsDraft => draft != null && (draft.probes.Count > 0 ? state.showDraft || result == null : editDraft);

        // A calculation came out after the draft last took one: what the draft shows is not what was just calculated.
        internal bool ResultNotTaken => CanTakeResult && draft.probes.Count > 0 && draft.takenResultId != result.Id;

        bool CanTakeResult => !sceneChanged && run == null && result != null && draft != null && runScene == SceneManager.GetActiveScene()
            // An open space that came out empty is taken too: it clears the lattice of a calculation before it.
            && draftScene == runScene && draft.scenePath == runScene.path && (result.Outdoor != null || roleCounts.Any(count => count > 0));

        // The rooms a calculation took, in the boxes it read them in: a run finds a room by name, the first of that name (as
        // ProbeSceneCapture.Zones does), so another room of the name elsewhere keeps its probes.
        // Null when the result does not say its rooms: then, as before, every room's generated probes are replaced.
        List<(string room, Bounds box)> CalculatedRooms(ProbeRunResult calculated)
        {
            var requested = calculated.RoomBoxes;
            if (requested == null && calculated.Zones != null)
            {
                var boxes = Zones();
                requested = calculated.Zones.Where(boxes.ContainsKey).Select(name => (name, boxes[name])).ToList();
            }
            return calculated.CompletedRoomBoxes(requested);
        }

        internal void TakeResultIntoDraft()
        {
            if (!CanTakeResult)
                return;
            Undo.RecordObject(draft, "Take the result into the draft");
            if (result.Outdoor == null)
                Zones();
            int taken = draft.TakeResult(result.Accepted, result.Outdoor != null, result.Id, result.Outdoor == null ? CalculatedRooms(result) : null, resolveRoom);
            draftSelection.Clear();
            state.showDraft = true;
            SetDraftMessage($"{MeshValidation.Plural(taken, Probe, Probes)} taken from the calculation; your edits are kept.", false);
            state.step = (int)Step.Draft;
            DraftChanged();
        }

        // ── The draft in the tab ──

        void DrawDraftPanel(bool running)
        {
            if (draft == null)
                return;
            EditorGUILayout.Space(6f);
            EditorGUILayout.LabelField("Draft", EditorStyles.boldLabel);
            if (draft.probes.Count == 0)
                EditorGUILayout.LabelField("The draft is empty. Take Result brings the calculated probes here; Load brings the probes of the LightProbeGroup selected in the "
                    + "Hierarchy, to edit them here and write them back.", EditorStyles.wordWrappedMiniLabel);
            else
                EditorGUILayout.LabelField($"{MeshValidation.Plural(draft.probes.Count, Probe, Probes)}: from the calculation {draft.Count(ProbeDraftOrigin.Generated)}, "
                    + $"moved {draft.Count(ProbeDraftOrigin.Moved)}, added {draft.Count(ProbeDraftOrigin.Added)}, from a group {draft.Count(ProbeDraftOrigin.Imported)}; "
                    + $"pinned {draft.probes.Count(probe => probe.pinned)}; places kept empty {draft.deleted.Count}. "
                    + (string.IsNullOrEmpty(draft.scenePath) ? "The scene is not saved yet: the draft is in memory only, save the scene to keep it."
                        : "Kept in Library/, it survives a restart."),
                    EditorStyles.wordWrappedMiniLabel);

            if (ResultNotTaken)
                EditorGUILayout.HelpBox("The draft does not include the latest calculation. Take Result applies it "
                    + "(probes you added, moved or pinned stay).", MessageType.Warning);
            DrawDraftSources(running);
            if (draft.probes.Count > 0 || editDraft)
                DrawDraftEditing();
            if (draft.probes.Count > 0)
            {
                DrawDraftIssues();
                DrawWrite(running);
            }
            if (!string.IsNullOrEmpty(draftMessage))
                EditorGUILayout.HelpBox(draftMessage, draftMessageIsError ? MessageType.Error : MessageType.Info);
        }

        // Where the draft's probes come from, and Clear.
        void DrawDraftSources(bool running)
        {
            var selectedGroup = Selection.activeGameObject != null ? Selection.activeGameObject.GetComponent<LightProbeGroup>() : null;
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(running || !CanTakeResult))
                {
                    if (GUILayout.Button(new GUIContent("Take Result", "The calculated probes go into the draft. Probes you added, moved or pinned stay, and a place you deleted "
                            + "a probe from stays empty.")))
                        TakeResultIntoDraft();
                }
                using (new EditorGUI.DisabledScope(selectedGroup == null || TargetError(selectedGroup) != null))
                {
                    if (GUILayout.Button(new GUIContent(selectedGroup != null ? $"Load {selectedGroup.name}" : "Load Group",
                            "Replace the draft with the probes of the LightProbeGroup selected in the Hierarchy, to edit them here and write them back to it.")))
                        LoadGroup(selectedGroup);
                }
                using (new EditorGUI.DisabledScope(draft.probes.Count == 0 && draft.deleted.Count == 0))
                {
                    if (GUILayout.Button(new GUIContent("Clear", "Remove every probe and every place kept empty from the draft (Undo brings them back)."), GUILayout.Width(60)))
                    {
                        Undo.RecordObject(draft, "Clear the probe draft");
                        draft.Clear();
                        draftSelection.Clear();
                        DraftChanged();
                    }
                }
            }
        }

        void DrawDraftEditing()
        {
            EditorGUI.BeginChangeCheck();
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(result == null))
                    state.showDraft = GUILayout.Toggle(state.showDraft || result == null, new GUIContent("Draft in Scene", "The Scene view shows the draft instead of the result."),
                        EditorStyles.miniButtonLeft);
                editDraft = GUILayout.Toggle(editDraft, new GUIContent(editDraft ? "Editing in Scene" : "Edit in Scene",
                    "The draft's probes are picked, moved, added and deleted in the Scene view."), EditorStyles.miniButtonRight);
            }
            if (EditorGUI.EndChangeCheck())
            {
                if (editDraft)
                    state.showDraft = true;
                SceneView.RepaintAll();
            }
            if (editDraft)
                EditorGUILayout.LabelField("In the Scene view: click a probe to select it, Shift+click adds to the selection; drag the arrows to move; Ctrl+click on a surface "
                    + "puts a new probe 15 cm off it; Delete removes; P pins (a pinned probe survives a recalculation); Esc clears the selection. Undo works.",
                    EditorStyles.wordWrappedMiniLabel);
            if (draftSelection.Count == 0)
                return;
            if (draftSelection.Count == 1)
            {
                int index = draftSelection[0];
                var probe = draft.probes[index];
                EditorGUILayout.HelpBox($"Selected probe: {OriginNames[(int)probe.origin]}{(probe.pinned ? ", pinned" : "")}.\n{probe.reason}"
                    + (draftIssues.TryGetValue(index, out var issue) ? "\nRemark: " + issue.text : ""), MessageType.None);
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.LabelField($"Selected: {draftSelection.Count}", GUILayout.Width(90));
                if (GUILayout.Button("Delete", EditorStyles.miniButtonLeft))
                    DeleteSelection();
                if (GUILayout.Button("Pin / Unpin", EditorStyles.miniButtonMid))
                    PinSelection();
                if (GUILayout.Button("Show", EditorStyles.miniButtonMid))
                    FrameAll(draftSelection.Select(index => draft.probes[index].position));
                if (GUILayout.Button("Deselect", EditorStyles.miniButtonRight))
                {
                    draftSelection.Clear();
                    SceneView.RepaintAll();
                }
            }
        }

        // The run whose space and geometry the draft's probes are checked against: this scene's, calculated in one piece.
        // Rooms calculated one at a time leave only the last room's space.
        bool ChecksHaveRun => result != null && result.Rooms == null && result.Analysis != null && result.Geometry != null && runScene == draftScene;

        void DrawDraftIssues()
        {
            UpdateIssues();
            if (!ChecksHaveRun)
                EditorGUILayout.LabelField(result != null && result.Rooms != null && runScene == draftScene
                        ? "The rooms were calculated one at a time: only duplicates are looked for in the draft. The other checks need the zones calculated together."
                        : "Only duplicates are looked for now. After Calculate for these zones the draft is also checked for probes inside a model, too close to a "
                          + "surface and where the player cannot be, and its coverage can be measured.", EditorStyles.wordWrappedMiniLabel);
            if (draftIssues.Count == 0)
                EditorGUILayout.LabelField("The draft's probes: no problems found.", EditorStyles.miniLabel);
            foreach (var kind in draftIssues.GroupBy(pair => pair.Value.kind).OrderBy(group => group.Key))
            {
                var indices = kind.Select(pair => pair.Key).OrderBy(index => index).ToList();
                StepRow("draft/" + kind.Key, $"{indices.Count} {ProbeDraftChecks.KindNames[(int)kind.Key]} (a red ring in the Scene view). {ProbeDraftChecks.KindAdvice[(int)kind.Key]}",
                    indices.Select(index => draft.probes[index].position).ToList(), at =>
                    {
                        draftSelection.Clear();
                        draftSelection.Add(indices[at]);
                        state.showDraft = true;
                    });
            }
            if (!ChecksHaveRun)
                return;
            if (GUILayout.Button(new GUIContent("Measure the Draft's Coverage", "As in the calculation: is every place the player can be at inside the probes, and is light "
                    + "from behind a wall mixed in. Measured against the geometry of the last Calculate; nothing is added or removed.")))
                MeasureDraft();
            if (draftReport == null)
                return;
            if (draftProblems.Count == 0)
            {
                EditorGUILayout.LabelField($"Coverage: all {draftReport.Points.Count} places the player can be at are inside the probes, no light from behind a wall.",
                    EditorStyles.wordWrappedMiniLabel);
                return;
            }
            showDraftProblems = EditorGUILayout.Foldout(showDraftProblems, new GUIContent(
                $"Coverage: outside the probes {draftReport.Outside}, light from behind a wall {draftReport.Leaking}, of {draftReport.Points.Count} places",
                "Orange dots in the scene are outside the probes (an object there is lit worse), red ones have light from behind a wall mixed in."), true);
            if (!showDraftProblems)
                return;
            EditorGUI.indentLevel++;
            foreach (var room in draftProblems)
            {
                var parts = new List<string>();
                if (room.Outside > 0)
                    parts.Add($"outside the probes {room.Outside}");
                if (room.Leaking > 0)
                    parts.Add($"light from behind a wall {room.Leaking} (up to {room.MaxLeak:0.00})");
                StepRow("draft/problem/" + room.Room, $"{room.Room}: {string.Join(", ", parts)}", room.Places, _ => state.showDraft = true);
            }
            EditorGUI.indentLevel--;
        }

        void MeasureDraft()
        {
            draftReport = ProbeLayout.Measure(result.Analysis, result.Geometry, result.Sources, ProbeDraftChecks.AsCandidates(draft.probes, result.Candidates),
                new ProbeLayoutSettings { GlassIsolates = result.GlassIsolates }, Lightmapping.Tetrahedralize);
            draftProblems = ProbeResultSummary.Problems(draftReport.Points, new ProbeLayoutSettings().LeakThreshold);
            showDraftProblems = true;
            state.showDraft = true;
            SceneView.RepaintAll();
        }

        void UpdateIssues()
        {
            if (issuesVersion == draft.version)
                return;
            issuesVersion = draft.version;
            // Measured for the probes as they were.
            draftReport = null;
            draftProblems = null;
            var positions = draft.probes.Select(probe => probe.position).ToList();
            draftIssues = ChecksHaveRun ? ProbeDraftChecks.Issues(positions, result.Analysis, result.Geometry, draft.probes.Select(probe => probe.purpose).ToList())
                : ProbeDraftChecks.Issues(positions, null, null);
        }

        void DrawWrite(bool running)
        {
            EditorGUILayout.Space(4f);
            var writeTarget = (LightProbeGroup)EditorGUILayout.ObjectField(new GUIContent("Write to", "The LightProbeGroup whose probes the draft replaces (one Undo step). "
                + "Empty: a new group at the root of the scene."), draft.writeTarget, typeof(LightProbeGroup), true);
            if (writeTarget != draft.writeTarget)
            {
                Undo.RecordObject(draft, "Choose a probe group to write to");
                draft.writeTarget = writeTarget;
                DraftChanged();
            }
            if (writeTarget == null)
            {
                if (string.IsNullOrEmpty(newGroupName))
                {
                    if (state.zones.Count == 1)
                        Zones();
                    string roomName = state.zones.Count == 1 ? roomKeys.NameOf(state.zones[0]) : null;
                    newGroupName = "LightProbes_" + (roomName ?? "Interior");
                }
                newGroupName = EditorGUILayout.TextField("New group's name", newGroupName);
            }

            string targetError = TargetError(writeTarget);
            if (targetError != null)
                EditorGUILayout.HelpBox(targetError, MessageType.Error);
            // Another group may be moved or switched on meanwhile: looked for again every second, not only when the draft changes.
            bool stale = Event.current.type == EventType.Layout && EditorApplication.timeSinceStartup > overlapAt + OverlapSeconds;
            if (overlapping == null || overlapVersion != draft.version || overlapTarget != writeTarget || stale)
            {
                overlapAt = EditorApplication.timeSinceStartup;
                overlapping = ProbeDraft.Overlapping(SceneManager.GetActiveScene(), draft.Area(), writeTarget);
                overlapVersion = draft.version;
                overlapTarget = writeTarget;
            }
            DrawOverlapping();

            using (new EditorGUI.DisabledScope(running || targetError != null))
            {
                if (GUILayout.Button(new GUIContent(writeTarget != null ? $"Write to {writeTarget.name}" : "Create a LightProbeGroup and Write",
                        "The draft's coordinates become the group's probes; what was written is read back and compared. Saving the scene is yours."), GUILayout.Height(24f)))
                    WriteDraft();
            }
        }

        // Other groups in the same place are named and left alone.
        void DrawOverlapping()
        {
            var others = overlapping.Where(group => group != null).ToList();
            if (others.Count == 0)
                return;
            EditorGUILayout.HelpBox($"There {(others.Count == 1 ? "is another probe group" : $"are {others.Count} other probe groups")} here. They stay and are blended with "
                + "the new one: switch them off or delete them yourself when they are not needed. The tab does not touch them.", MessageType.Warning);
            foreach (var group in others.Take(6))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    EditorGUILayout.LabelField($"{group.name}: {MeshValidation.Plural(group.probePositions.Length, Probe, Probes)}", EditorStyles.miniLabel);
                    if (GUILayout.Button("Select", EditorStyles.miniButton, GUILayout.Width(64)))
                        Selection.activeGameObject = group.gameObject;
                }
            }
        }

        void WriteDraft()
        {
            try
            {
                SetDraftMessage(draft.Write(newGroupName, out var written), false);
                DraftChanged();
                overlapVersion = -1;
                // The group is not the one that was baked any more: its dark probes cannot be told from their neighbours.
                measured?.RemoveAll(finding => finding.group == written);
                dark?.RemoveAll(finding => finding.group == written);
                // A bake under way started from the probes as they were: it does not answer for this write.
                WrittenSinceBake[written.gameObject.scene.path] = Lightmapping.isRunning;
                Bakes(ForgetWrites, true);
                Bakes(OnBaked, true);
                EditorGUIUtility.PingObject(written);
            }
            catch (InvalidOperationException error)
            {
                SetDraftMessage("Not written: " + error.Message, true);
                UvtLog.Error("Light probes: " + error.Message);
            }
        }

        // ── After a bake: probes that came out black or far darker than the ones Unity blends them with. Such a probe usually
        // sits inside a model, under the floor or behind a wall and darkens characters near it. Read-only; a finding's group is
        // taken into the draft to move or delete the probe. ──

        const int DarkShown = 15;

        List<BakedProbeCheck.Finding> dark;
        // Every baked probe as measured by the last Find Dark Probes, to judge again at another threshold.
        List<BakedProbeCheck.Finding> measured;
        float darkJudgedAt;
        // A null selection shows all findings, including the outside bucket.
        BakedProbeCheck.Room? darkRoom;
        // The kind the list and the marks are narrowed to: null every kind.
        BakedProbeCheck.Darkness? darkKind;
        // The scenes a group was written in from this tab with nothing baked since: their baked probes are not the groups' any
        // more. By scene path; the value is whether a bake was under way at the write. The editor's, not a window's: no
        // tab is held by watching the bakes for it.
        static readonly Dictionary<string, bool> WrittenSinceBake = new Dictionary<string, bool>(StringComparer.Ordinal);

        static bool IsOpen(string scenePath)
        {
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                if (scene.isLoaded && scene.path == scenePath)
                    return true;
            }
            return false;
        }

        static void Bakes(Action handler, bool on)
        {
            Lightmapping.bakeCompleted -= handler;
            if (on) Lightmapping.bakeCompleted += handler;
        }

        // A bake is of the open scenes; a write made while it ran waits for the next one.
        static void ForgetWrites()
        {
            foreach (string path in WrittenSinceBake.Keys.Where(IsOpen).ToList())
            {
                if (WrittenSinceBake[path]) WrittenSinceBake[path] = false;
                else WrittenSinceBake.Remove(path);
            }
            if (WrittenSinceBake.Count == 0)
                Bakes(ForgetWrites, false);
        }

        void OnBaked()
        {
            Bakes(OnBaked, false);
            // The findings were of the bake before this one.
            dark = null;
            measured = null;
            prediction = null;
            gaps = null;
            RequestRepaint?.Invoke();
            SceneView.RepaintAll();
        }

        void DrawBakedPanel()
        {
            EditorGUILayout.Space(6f);
            EditorGUILayout.LabelField("After a Bake", EditorStyles.boldLabel);
            var probes = LightmapSettings.lightProbes;
            bool baked = probes != null && probes.count > 0;
            if (baked && WrittenSinceBake.Keys.Any(IsOpen))
                EditorGUILayout.HelpBox("Probes were written to a group after the last bake: the baked probes are the ones from before. A dark probe found now "
                    + "may have been moved or deleted since; bake again to check the probes as they are.", MessageType.Warning);
            using (new EditorGUI.DisabledScope(!baked))
            {
                if (GUILayout.Button(new GUIContent(baked ? $"Find Dark Probes among {probes.count} baked" : "Find Dark Probes (the open scenes have no baked probes)",
                        "A probe that is black (no light from any side) or many times darker than every probe Unity blends it with usually sits inside a model, "
                        + "under the floor or behind a wall, and darkens characters near it. Reads the baked data; the scene is not changed.")))
                {
                    measured = BakedProbeCheck.Measure(probes.positions, probes.bakedProbes, Lightmapping.Tetrahedralize);
                    BakedProbeCheck.MapToGroups(measured);
                    BakedProbeCheck.MapToZones(measured, DarkZoneBoxes());
                    dark = null;
                    darkRoom = null;
                    darkKind = null;
                    state.showDark = true;
                    // The findings are this bake's: the next one drops them.
                    Bakes(OnBaked, true);
                }
            }
            if (measured == null)
                return;

            using (new EditorGUILayout.HorizontalScope())
            {
                state.darkTimes = EditorGUILayout.Slider(new GUIContent("Darker than neighbours, times",
                    "A probe this many times darker than the median of the probes Unity blends it with is dark. A black probe (no light from any side) is dark whatever this is."),
                    state.darkTimes, 2f, 50f);
                if (GUILayout.Button(new GUIContent("Clear", "Forget the dark probes found and take their marks off the Scene view"), EditorStyles.miniButton, GUILayout.Width(50)))
                {
                    measured = null;
                    dark = null;
                    SceneView.RepaintAll();
                    return;
                }
            }
            if (dark == null || !Mathf.Approximately(darkJudgedAt, state.darkTimes))
            {
                dark = BakedProbeCheck.Judge(measured, 1f / Mathf.Max(state.darkTimes, 1.01f));
                darkJudgedAt = state.darkTimes;
                SceneView.RepaintAll();
            }
            if (dark.Count == 0)
            {
                EditorGUILayout.HelpBox($"No dark probes among {measured.Count}: none is 0 0 0 or black, none is more than {state.darkTimes:0.#} times darker than its neighbours.", MessageType.Info);
                return;
            }

            var rooms = BakedProbeCheck.ByZone(dark);
            int picked = rooms.FindIndex(row => row.room.id == darkRoom?.id) + 1;
            if (picked == 0)
                darkRoom = null;
            var labels = new[] { $"Every room ({dark.Count})" }.Concat(rooms.Select(row => $"{row.room.label} ({row.count})")).ToArray();
            using (new EditorGUILayout.HorizontalScope())
            {
                int chosen = EditorGUILayout.Popup(new GUIContent("Room", "Narrow the list and the Scene view's marks to the dark probes in one room's box"), picked, labels);
                if (chosen != picked)
                {
                    darkRoom = chosen == 0 ? null : rooms[chosen - 1].room;
                    SceneView.RepaintAll();
                }
                bool show = GUILayout.Toggle(state.showDark, new GUIContent("Mark", "Mark the dark probes in the Scene view"), EditorStyles.miniButton, GUILayout.Width(50));
                if (show != state.showDark)
                {
                    state.showDark = show;
                    SceneView.RepaintAll();
                }
            }
            DrawDarkKind();
            var shown = ShownDark().ToList();
            EditorGUILayout.HelpBox($"{MeshValidation.Plural(shown.Count, "dark probe", "dark probes")}{(darkRoom != null ? " in " + darkRoom.Value.label : "")} of {measured.Count} baked"
                + (state.showDark ? " (black spheres in the Scene view: a magenta ring is exactly 0 0 0, red black, orange darker than its neighbours). " : ". ") + "After moving or deleting one, bake the probes again.", MessageType.Warning);
            foreach (var finding in shown.Take(DarkShown).ToList())
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    string owner = finding.group == null ? "no group of the scene has this probe (removed after the bake?)"
                        : $"{finding.group.name} #{finding.groupIndex}" + (finding.shift > .001f ? $", moved {finding.shift * 1000f:0} mm since the bake" : "");
                    string room = darkRoom == null ? finding.room.label + ", " : "";
                    EditorGUILayout.LabelField(new GUIContent($"{room}{finding.reason}: {owner}", $"Luminance {finding.luminance:0.0000}, median of the neighbours {finding.neighbours:0.0000}"),
                        EditorStyles.miniLabel);
                    if (GUILayout.Button("Show", EditorStyles.miniButton, GUILayout.Width(50)))
                        Frame(finding.position);
                    using (new EditorGUI.DisabledScope(!CanTakeFinding(finding)))
                    {
                        if (GUILayout.Button(new GUIContent("To Draft", "Replace the draft with this probe's group and select the probe, to move or delete it and write the group back."),
                                EditorStyles.miniButton, GUILayout.Width(64)))
                            TakeFinding(finding);
                    }
                }
            }
            if (shown.Count > DarkShown)
                EditorGUILayout.LabelField($"and {shown.Count - DarkShown} more{(state.showDark ? ", all marked in the Scene view" : "")}", EditorStyles.miniLabel);
        }

        IEnumerable<BakedProbeCheck.Finding> ShownDark() => BakedProbeCheck.ShownDark(dark, darkRoom?.id, darkKind);

        bool CanTakeFinding(BakedProbeCheck.Finding finding) => draft != null && finding.group != null && TargetError(finding.group) == null
            && CurrentIndex(finding) >= 0;

        // The finding's probe in its group as the group is now: a Write since the check may have shifted the indices or removed
        // the probe.
        static int CurrentIndex(BakedProbeCheck.Finding finding)
        {
            var local = finding.group.probePositions;
            var transform = finding.group.transform;
            float Distance(int index) => (transform.TransformPoint(local[index]) - finding.position).magnitude;
            // The nearest one, as the check itself matched it; the old index says nothing once the group was written.
            int found = -1;
            float best = BakedProbeCheck.MatchDistance;
            for (int i = 0; i < local.Length; i++)
            {
                float distance = Distance(i);
                if (distance > best)
                    continue;
                best = distance;
                found = i;
            }
            return found;
        }

        internal void TakeFinding(BakedProbeCheck.Finding finding)
        {
            int index = CurrentIndex(finding);
            if (index < 0)
                return;
            LoadGroup(finding.group, index);
            Frame(finding.position);
        }

        internal void LoadGroup(LightProbeGroup group, int findingIndex = -1)
        {
            Undo.RecordObject(draft, "Load a probe group into the draft");
            draft.Import(group);
            draftSelection.Clear();
            state.showDraft = true;
            if (findingIndex >= 0)
            {
                draftSelection.Add(findingIndex);
                editDraft = true;
                state.step = (int)Step.Draft;
            }
            string selection = findingIndex >= 0 ? ", the dark one selected" : "";
            SetDraftMessage($"{MeshValidation.Plural(draft.probes.Count, Probe, Probes)} loaded from {group.name}{selection}; Write puts them back into it.", false);
            DraftChanged();
        }

        void DrawBakedScene(SceneView sv)
        {
            if (dark == null || !state.showDark || Event.current.type != EventType.Repaint)
                return;
            var forward = sv.camera.transform.forward;
            foreach (var finding in ShownDark())
            {
                float size = HandleUtility.GetHandleSize(finding.position) * .14f;
                Handles.color = Color.black;
                Handles.SphereHandleCap(0, finding.position, Quaternion.identity, size, EventType.Repaint);
                Handles.color = DarkRing(finding.kind);
                Handles.DrawWireDisc(finding.position, forward, size * .9f, 3f);
            }
        }

        void DrawDarkKind()
        {
            int zero = dark.Count(finding => finding.kind == BakedProbeCheck.Darkness.Zero), black = dark.Count(finding => finding.kind == BakedProbeCheck.Darkness.Black);
            var kinds = new BakedProbeCheck.Darkness?[] { null, BakedProbeCheck.Darkness.Zero, BakedProbeCheck.Darkness.Black, BakedProbeCheck.Darkness.Darker };
            var kindLabels = new[] { "Every kind", $"Exactly 0 0 0 ({zero}, magenta ring)", $"Black ({black}, red ring)", $"Darker than neighbours ({dark.Count - zero - black}, orange ring)" };
            int kindPicked = Array.IndexOf(kinds, darkKind);
            int kindChosen = EditorGUILayout.Popup(new GUIContent("Kind", "Exactly 0 0 0: every coefficient is zero, nothing reached the probe or it was never baked. "
                + "Black: almost no light. Darker: lit, but many times darker than the probes around it."), kindPicked, kindLabels);
            if (kindChosen == kindPicked)
                return;
            darkKind = kinds[kindChosen];
            SceneView.RepaintAll();
        }

        static Color DarkRing(BakedProbeCheck.Darkness kind)
        {
            switch (kind)
            {
                case BakedProbeCheck.Darkness.Zero: return Color.magenta;
                case BakedProbeCheck.Darkness.Black: return Color.red;
                default: return new Color(1f, .55f, 0f);
            }
        }

        // The baked probe positions cover every loaded scene.
        List<(BakedProbeCheck.Room room, Bounds bounds)> DarkZoneBoxes()
        {
            var boxes = new List<(Transform zone, Bounds bounds)>();
            var activeScene = SceneManager.GetActiveScene();
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                if (!scene.isLoaded)
                    continue;
                // Each scene by its own areas.
                var rules = scene == activeScene ? Rules : ProjectRules.WithAreas(ProbeAreaSet.Load(scene.path).Resolve(scene));
                boxes.AddRange(ProbeSceneCapture.ZoneBoxes(scene, rules));
            }
            return BakedProbeCheck.IdentifyRooms(boxes);
        }

        void DeleteSelection()
        {
            if (draftSelection.Count == 0)
                return;
            Undo.RecordObject(draft, "Delete probes");
            draft.Delete(draftSelection);
            draftSelection.Clear();
            DraftChanged();
        }

        void PinSelection()
        {
            if (draftSelection.Count == 0)
                return;
            Undo.RecordObject(draft, "Pin probes");
            draft.TogglePin(draftSelection);
            DraftChanged();
        }

        static void FrameAll(IEnumerable<Vector3> points)
        {
            var list = points.ToList();
            if (list.Count == 0 || SceneView.lastActiveSceneView == null)
                return;
            var bounds = new Bounds(list[0], Vector3.one);
            foreach (var point in list)
                bounds.Encapsulate(point);
            bounds.Expand(1.5f);
            SceneView.lastActiveSceneView.Frame(bounds, false);
        }

        // ── The draft in the Scene view ──

        // The draft's probes, and while editing: picking, moving, adding and deleting them.
        void DrawDraftScene(SceneView sv)
        {
            var e = Event.current;
            // While editing, a click on empty space must not select the scene object under it.
            if (editDraft && e.type == EventType.Layout)
                HandleUtility.AddDefaultControl(GUIUtility.GetControlID(FocusType.Passive));
            UpdateIssues();

            if (draftReport != null && e.type == EventType.Repaint)
            {
                if (state.showLinks)
                {
                    Handles.color = new Color(1f, .92f, .4f, .35f);
                    foreach (var (a, b) in draftReport.Edges)
                        Handles.DrawLine(a, b);
                }
                if (state.showProblemPoints)
                    DrawProblemPoints(draftReport);
            }

            var forward = sv.camera.transform.forward;
            for (int i = 0; i < draft.probes.Count; i++)
            {
                var probe = draft.probes[i];
                if (ProbeHidden(probe.zone, probe.position))
                    continue;
                float size = HandleUtility.GetHandleSize(probe.position) * .12f;
                Handles.color = RoleColors[(int)ProbeResultSummary.RoleOf(probe.purpose)];
                bool shift = e.shift;
                if (Handles.Button(probe.position, Quaternion.identity, size, size, Handles.SphereHandleCap))
                {
                    if (!shift)
                        draftSelection.Clear();
                    if (!draftSelection.Remove(i))
                        draftSelection.Add(i);
                    RequestRepaint?.Invoke();
                }
                if (e.type != EventType.Repaint)
                    continue;
                if (probe.pinned)
                {
                    Handles.color = Color.white;
                    Handles.DrawWireCube(probe.position, Vector3.one * size * 1.3f);
                }
                if (draftIssues.ContainsKey(i))
                {
                    Handles.color = Color.red;
                    Handles.DrawWireDisc(probe.position, forward, size * 1.2f, 3f);
                }
                if (draftSelection.Contains(i))
                {
                    Handles.color = Color.white;
                    Handles.DrawWireDisc(probe.position, forward, size * 1.5f, 2f);
                }
            }

            if (!editDraft)
                return;
            HandleDraftInput(e);
            if (draftSelection.Count == 0)
                return;
            var center = draftSelection.Aggregate(Vector3.zero, (sum, index) => sum + draft.probes[index].position) / draftSelection.Count;
            // Local pivot: along the walls, the way the calculation's grid was turned.
            var axes = Tools.pivotRotation == PivotRotation.Local && result?.Analysis != null ? result.Analysis.Grid.Rotation : Quaternion.identity;
            EditorGUI.BeginChangeCheck();
            var moved = Handles.PositionHandle(center, axes);
            if (EditorGUI.EndChangeCheck())
            {
                Undo.RecordObject(draft, "Move probes");
                draft.Move(draftSelection, moved - center);
                DraftChanged();
            }
        }

        void HandleDraftInput(Event e)
        {
            if (e.type == EventType.MouseDown && e.button == 0 && (e.control || e.command) && !e.alt)
            {
                if (!TryHitSurface(HandleUtility.GUIPointToWorldRay(e.mousePosition), out var point, out var normal))
                    return;
                Undo.RecordObject(draft, "Add a probe");
                var at = point + normal * new ProbeCandidateSettings().Offset;
                int index = draft.Add(at, ZoneAt(at));
                draftSelection.Clear();
                draftSelection.Add(index);
                DraftChanged();
                e.Use();
            }
            else if (e.type == EventType.KeyDown && draftSelection.Count > 0)
            {
                if (e.keyCode == KeyCode.Delete || e.keyCode == KeyCode.Backspace)
                    DeleteSelection();
                else if (e.keyCode == KeyCode.P)
                    PinSelection();
                else if (e.keyCode == KeyCode.Escape)
                {
                    draftSelection.Clear();
                    RequestRepaint?.Invoke();
                }
                else
                    return;
                e.Use();
            }
            // Delete in the Scene view arrives as a command; left alone it would delete the selected GameObjects instead.
            else if ((e.type == EventType.ValidateCommand || e.type == EventType.ExecuteCommand) && draftSelection.Count > 0
                     && (e.commandName == "SoftDelete" || e.commandName == "Delete"))
            {
                if (e.type == EventType.ExecuteCommand)
                    DeleteSelection();
                e.Use();
            }
        }

        // The surface under the mouse: the calculation's triangles when there are some, else Unity's own scene pick.
        bool TryHitSurface(Ray ray, out Vector3 point, out Vector3 normal)
        {
            if (result?.Geometry != null && result.Rooms == null && result.Geometry.Ray(ray.origin, ray.direction, 1000f, out var hit))
            {
                point = hit.point;
                normal = Vector3.Dot(hit.normal, ray.direction) > 0f ? -hit.normal : hit.normal;
                return true;
            }
            if (HandleUtility.RaySnap(ray) is RaycastHit sceneHit)
            {
                point = sceneHit.point;
                normal = Vector3.Dot(sceneHit.normal, ray.direction) > 0f ? -sceneHit.normal : sceneHit.normal;
                return true;
            }
            point = normal = default;
            return false;
        }

        // The room of the calculation a point is in, when it has one.
        string ZoneAt(Vector3 position)
        {
            var analysis = result?.Analysis;
            // Rooms calculated one at a time leave only the last room's space.
            if (analysis == null || result.Rooms != null || !analysis.Grid.TryCell(position, out int cell))
                return null;
            int zone = analysis.ReachZone[cell];
            return zone >= 0 ? analysis.Zones[zone].name : null;
        }
    }
}
