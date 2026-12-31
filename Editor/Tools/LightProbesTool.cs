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

namespace SashaRX.MeshLab
{
    [MeshLabTool("light_probes", MeshLabLibraries.Geometry)]
    internal sealed partial class LightProbesTool : MeshLabTab, IUvToolFullWindow, IUvToolWindowPreferences, IUvToolUndo
    {
        // The noun every count of probes in the tab is written with.
        const string Probe = "probe", Probes = "probes";

        enum Pose { Prone, Crouch, Stand, Custom }

        static readonly string[] PoseNames = { "Lying (0.5 m high)", "Crouching (1.36 m)", "Standing (1.7 m)", "Custom" };

        // A probe's class as the tab names it, in the order of ProbeClass: the full name is a tooltip and the Scene view's
        // label, the short one stands by the colour in the key.
        static readonly string[] ClassNames =
        {
            "Corners: where walls turn, in a room and round buildings outside",
            "Round props: over furniture, low beside it and at its edges",
            "Fill: the space between the other probes, and what the checks add",
            "Light: where it changes (a door, a window, the edge of a cover or of the sun's shadow)",
            "Placed by hand",
            "At the centres of moving objects (network doors, breakable panes)",
        };
        static readonly string[] ClassShort = { "corners", "props", "fill", "light", "by hand", "moving" };

        // The section the tab's state was kept under before the tab moved to MeshLabTab.
        const string Section = "LightProbes";

        // What the tab remembers between sessions, per project.
        [Serializable]
        sealed class State
        {
            public List<string> zones = new List<string>();
            // Every room the list has shown in this project: a room not among them is new and comes ticked
            // (ProbeZoneKeys.TickNew), one among them and not in `zones` was unticked by the user, or is a room of the structure
            // the player cannot stand in. A new room of the structure joins them at the calculation that decides (TickStructureRooms).
            public List<string> seenZones = new List<string>();
            // The rooms the user ticked or unticked by hand (SetTick): a calculation never decides them for the user, also while
            // the structure's first decision is pending or running.
            public List<string> userZones = new List<string>();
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
            // Calculate reads where the player can be first and calculates every room found in it that no name holds as a
            // room too (ProbeRoomFinder.Unnamed): the names label rooms, the geometry decides where rooms are.
            public bool roomsFromGeometry = true;
            // The open middle of large rooms and the baked lamps' pools of light (ProbeRunSettings).
            public float fillSpacing = new ProbeRunSettings().FillSpacing;
            public bool lightSources = new ProbeRunSettings().LightSources;
            // The rooms' probes from the structure of their air (ProbeRoomStructure), as the open ground's; off: the candidate generator.
            public bool roomStructure = true;
            // Bakery's lights and sun, used where the scene has them (with none the switch changes nothing). A new name: the
            // switch it replaces was off by default, and its saved value is not taken over.
            public bool bakeryLights = true;
            public bool showInScene = true, showLinks = true, compareReference;
            // The classes of probes the Scene view leaves out (a bit per ProbeClass): the filter over the result's and the draft's key.
            public int hiddenClasses;
            // The column the Groups step's list is ordered by; none: as the scene has them.
            public UiSort groupSort;
            public bool onlyReferenceZones, showDraft;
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
            // A new name: the passes it replaces were two by default, and their saved value is not taken over.
            public int outdoorSunGapPasses = new ProbeOutdoorSettings().SunGapRounds;
            public float outdoorSunGapSpacing = new ProbeOutdoorSettings().SunGapSpacing;
            // Pairs along the edge of the sun's shadow before the rounds (ProbeShadowEdges): how far apart on a straight run. 0: none.
            public float outdoorShadowEdge = 6f;
            // Pairs under a cover (a canopy, a gazebo, an arcade) along its edge, before the rounds. 0: none.
            public float outdoorCoverEdge = 3f;
            // A round's pairs only for an error this many times the tolerance: probes stand at the light's structure, the rest is their blend.
            public float outdoorRepairFrom = 2f;
            // The open ground's probes from the structure of its air (ProbeStructurePlacement); off: by the check's rounds.
            public bool outdoorStructure = true;
            public bool outdoorPrune = new ProbeOutdoorSettings().Prune;
            public float outdoorPruneWorsen = new ProbeOutdoorSettings().PruneWorsen;
            public float outdoorMerge = new ProbeOutdoorSettings().MergeDistance;
            // Open space: the ground it takes (OutdoorScope; -1: the streets if there are any, else everything outside the rooms), and
            // the folds of the detail settings.
            public int outdoorScope = -1;
            public bool showRoomTuning;
            // After a bake: a probe this many times darker than its neighbours is dark; the dark ones are marked in the Scene view.
            public float darkTimes = 1f / BakedProbeCheck.DarkRatio;
            public bool showDark = true;
            // After a bake: the prediction error over which the light changes faster than the probes follow, and under which a
            // probe is redundant; the probes and gaps marked in the Scene view.
            public float predictUndersampled = ProbeBakedPrediction.UndersampledError, predictRedundant = ProbeBakedPrediction.RedundantError;
            public float predictGapLength = ProbeBakedPrediction.GapLength;
            public bool showPrediction = true;
            // The Scene view's marks by what each probe holds (its value) in place of the verdicts; the list's order.
            public bool showProbeValue, valueMostFirst;
            // The step the tab shows: areas, calculation, draft, after a bake.
            public int step = (int)Step.Calculate;
            // The Scene view's panel: the legend, what is drawn, the next problem place.
            public bool showOverlay = true, showProblemPoints = true, showAreas = true;
            // The Scene view's probes: only within this many metres of the eye (0: at any distance), and drawn through the
            // scene's surfaces or only where no surface stands in front of them (LightProbesSight). A new result is shown whole
            // unless the user set either of them by hand (ShowNewResult).
            public float probeDistance;
            public bool probesThroughWalls = true, sightByHand;

            // Whether everything the Fine-tuning fold of the Calculate step holds is at its default. The density stands above the
            // fold and is not asked; the older way's settings are in the fold only while it is chosen, a change by itself.
            public bool TuningIsDefault()
            {
                var fresh = new State();
                return Mathf.Approximately(cellSize, fresh.cellSize) && Mathf.Approximately(margin, fresh.margin)
                    && Mathf.Approximately(proxyMaxSize, fresh.proxyMaxSize) && Mathf.Approximately(minSpacing, fresh.minSpacing)
                    && Mathf.Approximately(redundancyError, fresh.redundancyError) && Mathf.Approximately(fillSpacing, fresh.fillSpacing)
                    && lightSources == fresh.lightSources && bakeryLights == fresh.bakeryLights && roomStructure == fresh.roomStructure
                    && outdoorStructure == fresh.outdoorStructure;
            }

            // The open space's settings the tab sets, over the calculation's own for the rest.
            public ProbeOutdoorSettings OutdoorSettings() => new ProbeOutdoorSettings
            {
                MaxSpacing = Mathf.Max(2f, outdoorSpacing),
                TargetBadShare = Mathf.Clamp(outdoorTarget, 0f, 100f) / 100f,
                MaxProbes = Mathf.Max(0, outdoorBudget),
                GlassIsolates = glassIsolates,
                BakeryLightSources = bakeryLights,
                EdgeSpacing = outdoorRefine ? new ProbeOutdoorSettings().EdgeSpacing : 0f,
                SunTolerance = Mathf.Max(.01f, outdoorSunTolerance),
                SkyTolerance = Mathf.Max(.01f, outdoorSkyTolerance),
                RoundSpacing = Mathf.Max(0f, outdoorRoundSpacing),
                // The same distance keeps the supports against light through a wall from standing in a row along it.
                SupportSpacing = Mathf.Max(0f, outdoorRoundSpacing),
                MaxRounds = Mathf.Max(1, outdoorMaxRounds),
                SunGapRounds = Mathf.Max(0, outdoorSunGapPasses),
                SunGapSpacing = Mathf.Max(0f, outdoorSunGapSpacing),
                ShadowEdgeSpacing = Mathf.Max(0f, outdoorShadowEdge),
                CoverEdgeSpacing = Mathf.Max(0f, outdoorCoverEdge),
                RepairFrom = Mathf.Max(1f, outdoorRepairFrom),
                OutlineCorners = true,
                ObjectCorners = true,
                AirLayers = DebugUi.Enabled,
                StructurePlacement = outdoorStructure,
                Structure = new ProbeStructurePlacementSettings().Spaced(ProbeDensity.Of(outdoorTarget, outdoorRoundSpacing, outdoorSunGapSpacing).Scale),
                Prune = outdoorPrune,
                PruneWorsen = Mathf.Max(0f, outdoorPruneWorsen),
                MergeDistance = Mathf.Max(0f, outdoorMerge),
            };

            public void ResetTuning()
            {
                ResetRoomTuning();
                ResetOutdoorTuning();
            }

            void ResetRoomTuning()
            {
                var fresh = new State();
                cellSize = fresh.cellSize;
                margin = fresh.margin;
                proxyMaxSize = fresh.proxyMaxSize;
                minSpacing = fresh.minSpacing;
                redundancyError = fresh.redundancyError;
                fillSpacing = fresh.fillSpacing;
                lightSources = fresh.lightSources;
                bakeryLights = fresh.bakeryLights;
                roomStructure = fresh.roomStructure;
            }

            void ResetOutdoorTuning()
            {
                var fresh = new State();
                // The density above the fold stays; numbers of its own, set by hand for the older way, are the fold's.
                if (ProbeDensity.IndexOf(outdoorTarget, outdoorRoundSpacing, outdoorSunGapSpacing) < 0)
                {
                    outdoorTarget = fresh.outdoorTarget;
                    outdoorRoundSpacing = fresh.outdoorRoundSpacing;
                    outdoorSunGapSpacing = fresh.outdoorSunGapSpacing;
                }
                outdoorSpacing = fresh.outdoorSpacing;
                outdoorBudget = fresh.outdoorBudget;
                outdoorRefine = fresh.outdoorRefine;
                outdoorSunTolerance = fresh.outdoorSunTolerance;
                outdoorSkyTolerance = fresh.outdoorSkyTolerance;
                outdoorMaxRounds = fresh.outdoorMaxRounds;
                outdoorSunGapPasses = fresh.outdoorSunGapPasses;
                outdoorShadowEdge = fresh.outdoorShadowEdge;
                outdoorCoverEdge = fresh.outdoorCoverEdge;
                outdoorRepairFrom = fresh.outdoorRepairFrom;
                outdoorStructure = fresh.outdoorStructure;
                outdoorPrune = fresh.outdoorPrune;
                outdoorPruneWorsen = fresh.outdoorPruneWorsen;
                outdoorMerge = fresh.outdoorMerge;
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
                space.CellSize = VoxelSize(cellSize);
                return new ProbeRunSettings { Space = space, Margin = margin, ProxyMaxSize = proxyMaxSize, MinSpacing = minSpacing, RedundancyError = redundancyError,
                    GlassIsolates = glassIsolates, FillSpacing = Mathf.Max(0f, fillSpacing), LightSources = lightSources, BakeryLightSources = bakeryLights,
                    StructurePlacement = roomStructure };
            }
        }

        readonly State state = MeshLabWindowPreferences.Load<State>(Section);
        readonly Dictionary<string, int> cursor = new Dictionary<string, int>(StringComparer.Ordinal);
        Dictionary<string, Bounds> zones;
        // The boxes of every room of the scene zones was read from, those outside the calculation's volume too.
        List<Bounds> zoneOwners;
        // The room of each of zoneOwners' boxes, in its order.
        List<Transform> zoneOwnerRooms;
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
        // The result on screen when the run in flight started: it stands again when the run is cancelled or fails (GiveBackResult).
        ResultBefore before;

        sealed class ResultBefore
        {
            public ProbeRunResult result;
            public ProbeRunSettings settings;
            public Scene scene;
            public bool sceneChanged;
            public string line;
        }
        List<ProbeRoomProblems> problems;
        List<(string room, string note, Vector3? at)> roomNotes;
        int[] classCounts;
        string status = "";
        bool statusIsError;
        int selected = -1;
        double lastRepaint;
        Vector2 scroll;

        public override string ToolName => "Light Probes";
        public override string ToolId => "light_probes";
        public override int ToolOrder => 60;
        protected override string PreferencesSection => Section;

        protected override void OnActivated()
        {
            closed = false;
            WatchRooms(true);
            SceneChanges(OnSceneChanged, true);
            ReadPipeline();
            // A calculation's own read of the areas goes on from before the tab was left: the rooms are listed from it.
            if (StartReads)
                RefinementInputsChanged();
            else
                ForgetZones();
            ActivateDraft();
        }

        // A calculation from the press of its button on, a run and a check of the baked probes go on behind the next tab: the
        // tab's button in the row shows them. What goes is what showing the tab needs: the read for the room list and its watch
        // over the hierarchy, the draft's editing, the debug view. The draft and the areas' Undo object stay while the window is
        // open: Unity's Undo steps are of those objects, and Ctrl+Z must bring back a cleared draft or a deleted area here or away.
        protected override void OnDeactivating()
        {
            DropGroupsRead();
            DropGroupsLook();
            // A read the user cancelled is asked for again on the return to the tab.
            groupsDeclined = false;
            if (!StartReads)
            {
                CancelAreaScopeRefresh();
                WatchRooms(false);
            }
            DeactivateDraft();
            ReleaseDebug();
            ForgetInspected();
            // A run in flight and a result outlive the tab's absence, and so does the watch over their scene. The watch over
            // bakes stays too (a check's start set it): what a check found is dropped by the next bake, here or away.
            if (!WatchesScene)
                SceneChanges(OnSceneChanged, false);
            SaveWindowPreferences();
            SceneView.RepaintAll();
        }

        // The window closes: the run and a check of the baked probes stop with it, and nothing is watched any more.
        protected override void OnClosing()
        {
            closed = true;
            calculateWaits = false;
            DropDeferredStarts();
            DropGroupsRead();
            CancelAreaScopeRefresh();
            WatchRooms(false);
            if (run != null)
            {
                run.Cancel();
                EndRun();
            }
            Bakes(OnBaked, false);
            StopBakeCheck();
            ReleaseDraft();
            ReleaseAreas();
            SceneChanges(OnSceneChanged, false);
        }

        // The window is gone: nothing put off, a calculation's next part among it, starts any more.
        bool closed;

        // A calculation or a look for rooms is going on: its run, or its wait for the strip between two parts (FindRoomsThenCalculate).
        bool Calculating => run != null || calculateWaits;

        // The run is the tab's own work (a check of the baked probes is its job): both show on the tab while another is shown.
        protected override bool OwnWork => Calculating;
        protected override float OwnWorkProgress => run != null ? run.Progress : -1f;
        protected override string OwnWorkWords => run != null ? RunLine() : calculateWaits ? WaitingLine() : null;
        protected override bool OwnWorkCancelling => run != null && run.SinceCancel > 0;

        protected override void CancelOwnWork()
        {
            if (run != null)
                run.Cancel();
            else if (calculateWaits)
            {
                calculateWaits = false;
                OwnWorkCutShort();
                SetStatus("Cancelled.", false);
                RequestRepaint?.Invoke();
            }
        }

        // What the room list is read from, watched while the tab is shown and while a calculation reads it behind another one.
        void WatchRooms(bool on)
        {
            // Never twice: joining again while already in is one subscription.
            EditorApplication.hierarchyChanged -= OnHierarchyChanged;
            MeshLabProjectSettings.Changed -= ForgetZones;
            if (!on)
                return;
            EditorApplication.hierarchyChanged += OnHierarchyChanged;
            MeshLabProjectSettings.Changed += ForgetZones;
        }

        public void SaveWindowPreferences() => SavePreferences(state);

        void ForgetZones()
        {
            RefinementInputsChanged();
            // A read in flight was asked for under what is forgotten now: the next frame asks for one again.
            CancelAreaScopeRefresh();
            DropGroupsRead();
            declinedVersion = -2;
            zoneRead = null;
            areaScope = null;
            areaScopeVersion = -1;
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
            hierarchyChanges++;
            zonesStale = true;
            areaScopeStale = true;
            groupsStale = true;
            sceneGroupsStale = true;
            RequestRepaint?.Invoke();
        }

        const double ZonesRereadSeconds = 1.5;
        bool zonesStale, areaScopeStale;
        double zonesReadAt, areaScopeReadAt;

        // A calculation is read from the scene as it is when it starts: whatever changed since the last read, throttled or not.
        // The areas are read as the tab's job (short steps, the structure's analysis on a worker); start runs once they are, on
        // the main thread, and more adds stages to the read (a street's own scope). With the strip held by another job, the
        // status says so and nothing starts.
        internal void RefreshBeforeRun(Action start, Func<UiJob, UiJob> more = null) => AfterAreaRead(() => ReadBeforeRun(start, more));

        void ReadBeforeRun(Action start, Func<UiJob, UiJob> more)
        {
            if (zonesStale || areaScopeStale)
                ForgetZones();
            CancelAreaScopeRefresh();
            // Watched for the read also behind another tab: the read's end lets go again (ReadAreaScopeInSteps).
            WatchRooms(true);
            // Nothing is drawn from a half-read scope meanwhile, and no view read is asked for beside this one.
            areaScopeQueued = true;
            if (ReadAreaScopeInSteps(start, more))
                return;
            areaScopeQueued = false;
            if (!IsActive)
                WatchRooms(false);
            SetStatus(JobBlockedBy ?? "The areas could not be read now.", true);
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

        // Whether a change of the scene still matters to something the tab holds: a run or a result not yet out of date, a
        // player space read in flight or kept.
        bool WatchesScene => ((run != null || result != null) && !sceneChanged) || (before != null && !before.sceneChanged) || (run != null && runIsSpace)
            || spaceRead != null;

        // A change to the run's scene while it is calculated or after: the result no longer describes the scene.
        void OnSceneChanged(ref ObjectChangeEventStream stream)
        {
            // A dark probe that had no safe destination may get one after a geometry edit, even if the Calculate result was
            // already stale. Listen to every relevant edit rather than using the sticky sceneChanged flag as a cache key.
            if (prediction != null && draft != null && ProbeSceneChanges.Affects(ref stream, draftScene))
            {
                RefinementInputsChanged();
                RequestRepaint?.Invoke();
            }
            // A player space read describes the geometry it was read from: a change of that scene during the read discards
            // it at its end (SpaceOutcome), after it drops it and the rooms found in it.
            if (run != null && runIsSpace && !spaceChangedInRead && ProbeSceneChanges.Affects(ref stream, spaceRunScene))
                spaceChangedInRead = true;
            if (spaceRead != null && ProbeSceneChanges.Affects(ref stream, spaceReadScene))
            {
                ForgetSpaceRead();
                // With a result on screen the header says that the scene changed and what to do (StatusText): one order, not two.
                if (result == null)
                    SetStatus("The scene changed: the rooms found in it before are dropped. Look for them again.", false);
                RequestRepaint?.Invoke();
                SceneView.RepaintAll();
            }
            if (((run != null && !runIsSpace) || result != null) && !sceneChanged && ProbeSceneChanges.Affects(ref stream, runScene))
            {
                sceneChanged = true;
                RequestRepaint?.Invoke();
            }
            if (before != null && !before.sceneChanged && ProbeSceneChanges.Affects(ref stream, before.scene))
                before.sceneChanged = true;
            if (!IsActive && !WatchesScene)
                SceneChanges(OnSceneChanged, false);
        }

        // A calculation starts: the result on screen is put aside, not thrown away, and the run's own takes its place.
        internal void PutResultAside(Scene scene, ProbeRunSettings settings)
        {
            if (result != null)
                before = new ResultBefore { result = result, settings = runSettings, scene = runScene, sceneChanged = sceneChanged, line = resultLine };
            SetResult(null);
            SetStatus("", false);
            runScene = scene;
            sceneChanged = false;
            runSettings = settings;
        }

        // The result from before a run that gave none of its own, in the scene it is of; false: there is none.
        bool GiveBackResult()
        {
            var kept = before;
            before = null;
            if (kept == null || kept.scene != SceneManager.GetActiveScene())
                return false;
            runScene = kept.scene;
            runSettings = kept.settings;
            sceneChanged = kept.sceneChanged;
            SetResult(kept.result);
            resultLine = kept.line;
            return true;
        }

        // ── The run ──

        // The Calculate step: the ticked rooms, then the open space outside them, as one run; with no room ticked, the open space.
        void StartCalculation()
        {
            // Asked for a moment ago: a run may have started since, or a bake.
            if (!MayStartNow())
                return;
            // The rooms the structure reads and no rule names are calculated as rooms from the first calculation on: put in, the
            // structure's area is read with the others, its rooms go into the first calculation that starts, and those the player
            // stands in by their own analyses are ticked when it ends (TickStructureRooms; a run cancelled or failed, a read dropped
            // or a start refused, leaves them to the next one).
            if (Areas().TakeStructureByDefault())
                AreasChanged("Add the area of the rooms read from the hierarchy");
            selectedAtStart = Selection.transforms.ToList();
            RefreshBeforeRun(StartCalculationNow);
        }

        // The rooms only the structure reads, by the keys the last read of the rooms gave them, with their boxes.
        List<(Transform room, string key, Bounds box)> StructureRooms()
        {
            var rooms = new List<(Transform room, string key, Bounds box)>();
            var listed = Zones();
            // Zones consumes zoneRead and publishes the exact transform-to-key index. Paths alone cannot distinguish
            // same-named siblings, and a bare-name fallback could tick a different room.
            if (areaScope == null || roomKeys == null || zonesScene != SceneManager.GetActiveScene())
                return rooms;
            foreach (var room in areaScope.StructureRooms)
                if (room != null && roomKeys.TryGetKey(room, out string key) && listed.TryGetValue(key, out var box))
                    rooms.Add((room, key, box));
            return rooms;
        }

        // Those of them not ticked or left yet: every unticked one while the area was just put in by default, else the ones the
        // list had not shown before (ReadZones leaves them out of its own ticks). The structure reads a room from its boxes and
        // names; whether it is one to calculate is known where the player can be.
        List<(Transform room, string key, Bounds box)> UndecidedStructureRooms()
        {
            bool every = Areas().structureTickPending;
            return StructureRooms().Where(room => !state.zones.Contains(room.key) && !state.userZones.Contains(room.key)
                && (every || !state.seenZones.Contains(room.key))).ToList();
        }

        // Ticks the rooms the run decided that the player stands in (ProbeRunResult.Standing); one with no such place is no room
        // and stays with the open space (LeftToOpenSpace). Once: the user's ticks after it stand. A room the run did not analyse
        // (its calculation failed) is not marked seen, so the next Calculate takes it in again; the flag is done all the same,
        // or every unticked room of the structure, the user's own among them, would be asked again.
        void TickStructureRooms(IReadOnlyCollection<string> undecided, Dictionary<string, bool> standing)
        {
            var ticked = new List<string>();
            var left = new List<string>();
            foreach (string key in undecided)
            {
                // Ticked or unticked by the user while the calculation ran: the user's tick stands.
                if (state.userZones.Contains(key))
                    continue;
                // Not analysed (its calculation failed): not seen, so the next Calculate takes it in again once the flag is down.
                if (!standing.TryGetValue(key, out bool stands))
                {
                    state.seenZones.Remove(key);
                    continue;
                }
                if (stands && !state.zones.Contains(key))
                    state.zones.Add(key);
                (stands ? ticked : left).Add(key);
                if (!state.seenZones.Contains(key))
                    state.seenZones.Add(key);
            }
            // The ticks are kept before the flag is cleared: a run that ends behind another tab is not saved with the tab.
            SaveWindowPreferences();
            // A failed write of the areas file is tried again later (StructureTickDone).
            StructureTickDone();
            hierarchyRooms = HierarchyRoomsWords(ticked.Count, StructureAreaNow());
            hierarchyRoomsLeft = left.Count == 0 ? null
                : $"Not ticked, the player has nowhere to stand in them: {string.Join(", ", left.OrderBy(key => key, StringComparer.Ordinal))}. "
                    + "They are left to the open ground; tick one in the room list to calculate it as a room.";
            if (hierarchyRooms != null)
                UvtLog.Info("Light probes: " + hierarchyRooms);
            if (hierarchyRoomsLeft != null)
                UvtLog.Info("Light probes: " + hierarchyRoomsLeft);
        }

        // What the calculation on screen did with the rooms it read from the hierarchy, said under its result: an area and ticks
        // the user did not make are not left for them to come across. Null: nothing of the kind.
        string hierarchyRooms, hierarchyRoomsLeft;

        string StructureAreaNow() =>
            Areas().areas.FirstOrDefault(area => area.enabled && area.kind == ProbeAreaKind.Rooms && area.structure)?.name ?? ProbeAreaSet.StructureAreaName;

        internal static string HierarchyRoomsWords(int ticked, string area) => ticked == 0 ? null
            : $"{MeshValidation.Plural(ticked, "room was", "rooms were")} read from the hierarchy and ticked (area \"{area}\" in step 1: switch it off to leave them to the "
                + "open ground).";

        // The scene's own flag (ProbeAreaSet.structureTickPending), so a start in another scene does not take it. Cleared in memory
        // at once: the rooms are decided whether or not the areas file can be written, and a failed write is tried again at the
        // next run's end (structureTickUnsaved) without asking the decided rooms, or the user's ticks since, again.
        void StructureTickDone()
        {
            var set = Areas();
            if (!set.structureTickPending && !set.structureTickUnsaved)
                return;
            set.structureTickPending = false;
            try
            {
                set.SaveFlags();
                set.structureTickUnsaved = false;
            }
            catch (Exception exception) when (exception is System.IO.IOException || exception is UnauthorizedAccessException)
            {
                set.structureTickUnsaved = true;
                UvtLog.Warn($"Light probes: the areas file could not be written ({exception.Message}); the next calculation tries again.");
            }
        }

        // The structure's rooms this calculation does not take (names: the rooms it takes) and that have no probe of their own
        // in the draft (kept: the rooms' probes it keeps): no other calculation's, so the open space's.
        IEnumerable<Transform> LeftToOpenSpace(ICollection<string> names, IReadOnlyCollection<ProbeDraftEntry> kept, Func<string, Vector3, string> resolve)
        {
            var holding = kept.Select(probe => resolve != null ? resolve(probe.zone, probe.position) : probe.zone).Where(room => room != null).ToHashSet();
            return StructureRooms().Where(room => !names.Contains(room.key) && !holding.Contains(room.key)).Select(room => room.room);
        }

        // A calculation starts, or goes on after a wait, only if nothing is in its way: another one, a bake or Play Mode
        // (ProbeRun.Blocked), the window gone. The tab left is not: the calculation goes on behind the next one.
        bool MayStartNow()
        {
            if (closed || Calculating)
                return false;
            string blocked = ProbeRun.Blocked();
            if (blocked == null)
                return true;
            SetStatus(blocked, true);
            return false;
        }

        // With the areas read: the run itself, or first the read of where the player can be when the rooms it holds are
        // calculated too (State.roomsFromGeometry): its rooms are found, then the run starts with them (CalculateWithFoundRooms).
        void StartCalculationNow()
        {
            if (!MayStartNow() || RefusesVolume(AreaScope()))
                return;
            if (UndecidedStructureRooms().Count == 0)
                StructureTickDone();
            if (state.roomsFromGeometry)
            {
                StartSpaceRunNow(true);
                return;
            }
            WithDraft(() => StartCalculationWith(null));
        }

        // Why nothing can be calculated in the scene's enabled Volume (ProbeAreaScope.VolumeProblem), as the last read of the areas
        // has it, for what the tab says of it. Read once a frame on Layout; null: nothing stands in the way. No button is off with
        // it: a start reads the areas itself, so a Volume put right in a way this read missed is never held against the user.
        string volumeProblem;
        // The read of the areas the words are of: put together once a read, not once a frame.
        ProbeAreaScope volumeProblemOf;
        // The words a start was refused with: once the Volume is right, the header says the line of the result on screen again.
        string volumeRefusal;

        internal void ReadVolumeProblem()
        {
            if (!Areas().areas.Any(area => area.enabled && area.kind == ProbeAreaKind.Volume))
                (volumeProblem, volumeProblemOf) = (null, null);
            else
            {
                var scope = AreaScope();
                // While a new read is under way the last answer stands: the words do not blink with each edit.
                if (AreaScopeReady && !ReferenceEquals(scope, volumeProblemOf))
                    (volumeProblem, volumeProblemOf) = (scope.VolumeProblem, scope);
            }
            if (volumeRefusal == null || volumeRefusal == volumeProblem)
                return;
            // Another status since: the refusal is not on screen any longer.
            if (!statusIsError || status != volumeRefusal)
                volumeRefusal = null;
            else if (volumeProblem != null)
            {
                volumeRefusal = volumeProblem;
                SetStatus(volumeRefusal, true);
            }
            else
            {
                volumeRefusal = null;
                SetStatus(resultLine, false);
            }
        }

        // A calculation in a Volume without bounds would end with nothing, minutes later: it does not start, and the header says
        // which area it is and what to do.
        bool RefusesVolume(ProbeAreaScope scope)
        {
            string problem = scope.VolumeProblem;
            if (problem == null)
                return false;
            volumeProblem = volumeRefusal = problem;
            SetStatus(problem, true);
            RequestRepaint?.Invoke();
            return true;
        }

        const string ChangedBeforeStart = "The scene changed before the calculation could start: Calculate again.";

        // The rooms of the player space read that no name holds, found: the calculation starts with them as rooms.
        void CalculateWithFoundRooms() => WithRoomsRead(spaceReadScene, () =>
        {
            // The scene edited meanwhile drops the read, and with it the rooms found in it: it is not calculated with none.
            if (spaceRead == null)
                SetStatus(ChangedBeforeStart, false);
            else
                StartCalculationWith(UnnamedFoundRooms());
        });

        // A calculation's last part, in the scene its first one was of. The areas and the rooms read for the first part may be
        // forgotten or out of date by now (the tab opened again, the hierarchy changed): they are read again in steps then, once
        // the strip is free, never here in one call. Read once: what changes during that read does not ask for another.
        void WithRoomsRead(Scene scene, Action start)
        {
            if (!MayStartNow())
                return;
            if (scene != SceneManager.GetActiveScene())
                SetStatus(ChangedBeforeStart, false);
            else if (RoomsRead)
                WithDraft(start);
            else if (JobBlockedBy == null)
                RefreshBeforeRun(() =>
                {
                    if (MayStartNow())
                        WithDraft(start);
                });
            else
            {
                calculateWaits = true;
                Later(() =>
                {
                    if (!calculateWaits)
                        return;
                    calculateWaits = false;
                    WithRoomsRead(scene, start);
                });
            }
        }

        // The found rooms' pieces no zone of the scene holds, each box of a room's shape under the room's found name: a box whose
        // floor stands in a zone's box (ProbeRoomFinder.OwnerPoint, a metre over it), or a quarter of which zones cover, is the zone's (a found room never doubles a room the scene has), the rest of the room is
        // kept, also of a room most of which a zone holds, but its scraps too small for a room (ProbeRoomFinder.Free). A zone that MatchZones takes as a group (its box holds other zones)
        // still owns the geometry in its box: the scene's rules file it under that zone. forCalculation: also out of the excluded
        // boxes and in the calculation's volume (Calculate); else (Calculate These Rooms, Save as Rooms Area) every piece out of
        // the zones. None: an empty list.
        List<(string room, ProbeTurnedBox box)> UnnamedFoundRooms(bool forCalculation = true)
        {
            var rooms = FoundRooms;
            var shapes = new List<(string room, ProbeTurnedBox box)>();
            if (rooms == null || foundRoomZones == null)
                return shapes;
            var scope = AreaScope();
            var sceneRooms = Zones();
            // A room's geometry is filed under it wherever its box's middle stands: a room outside the volume holds its own too.
            // Without every room's box of this scene no found room is known to be no room's: none is calculated.
            if (zoneOwners == null || zonesScene != SceneManager.GetActiveScene())
            {
                UvtLog.Warn("Light probes: the scene's rooms were not read yet; the found rooms are left out of this calculation.");
                return shapes;
            }
            // A zone owns a box by its floor (OwnerPoint); the excluded boxes take it by its middle, and the volume the room by its
            // shape's middles, as ProbeRun registers the rooms given by boxes (MostlyWhere): a room that passed here and failed
            // there would get no probes at all.
            var excluded = forCalculation ? scope.ExcludedBoxes.ToList() : new List<ProbeTurnedBox>();
            var finder = new ProbeRoomFinderSettings();
            for (int i = 0; i < rooms.Count; i++)
            {
                var shape = rooms[i].Boxes.Count > 0 ? (IReadOnlyList<ProbeTurnedBox>)rooms[i].Boxes : new ProbeTurnedBox[] { rooms[i].Box };
                var free = ProbeRoomFinder.Free(shape,
                    box => ProbeRoomFinder.Owned(box, zoneOwners, finder.WallMargin) || excluded.Any(cut => cut.Contains(box.center)), finder);
                // The volume takes a room whole or not at all, by the share of its shape in it (as ProbeRun takes rooms given by
                // boxes): a room mostly outside is not calculated from its few boxes inside.
                if (free.Count == 0 || forCalculation && !ProbeRoomFinder.MostlyWhere(free, scope.InVolume))
                    continue;
                string name = FoundRoomName(i, sceneRooms.Keys);
                shapes.AddRange(free.Select(box => (room: name, box)));
            }
            return shapes;
        }

        // The ticked rooms and the rooms found that no name holds (found: by the boxes of their shapes; null or none: the ticked
        // alone), then the open space outside them all.
        void StartCalculationWith(List<(string room, ProbeTurnedBox box)> found)
        {
            // Asked again: the areas may have been read anew since the calculation's first part.
            if (RefusesVolume(AreaScope()))
                return;
            var scene = SceneManager.GetActiveScene();
            var boxes = Zones();
            var names = state.zones.Where(boxes.ContainsKey).Distinct().OrderBy(name => name, StringComparer.Ordinal).ToList();
            // The structure's rooms not decided yet go in: the run tells which the player stands in (TickStructureRooms).
            runUndecided = UndecidedStructureRooms().Select(room => room.key).Where(key => boxes.ContainsKey(key) && !names.Contains(key)).ToList();
            names.AddRange(runUndecided);
            var (openSpaceRules, within) = OpenSpaceRun(scene);
            // The open space is checked with the room probes the draft will hold after Take Result: those of the rooms not
            // calculated now, the user's edits in those calculated, and the new ones the draft will take.
            var roomBoxes = names.Select(name => (room: name, box: (ProbeTurnedBox)boxes[name])).ToList();
            List<(string room, ProbeTurnedBox box)> boxRooms = null;
            foundCalculated = 0;
            if (found != null && found.Count > 0)
            {
                boxRooms = found;
                var foundNames = found.Select(shape => shape.room).Distinct().ToList();
                foundCalculated = foundNames.Count;
                names.AddRange(foundNames);
                roomBoxes.AddRange(found);
                // The open space keeps out of them as out of a room area's box: their places are the rooms'.
                var outside = openSpaceRules.Areas?.Copy() ?? new ProbeAreaScope();
                outside.RoomBoxes.AddRange(found.Select(shape => shape.box));
                openSpaceRules = openSpaceRules.WithAreas(outside);
            }
            Func<Vector3, bool> volume = null;
            if (Rules.Areas != null && Rules.Areas.HasVolume) volume = Rules.Areas.InVolume;
            var (kept, refused, replaced, neighbours) = draft != null ? draft.BesideRooms(roomBoxes, ResolveWithBoxRooms(roomBoxes), EveryRoomBox(roomBoxes), volume)
                : (new List<ProbeDraftEntry>(), new List<Vector3>(), new Dictionary<string, List<(Vector3 position, bool opening)>>(),
                    new Dictionary<string, List<Vector3>>());
            var left = LeftToOpenSpace(names, kept, ResolveWithBoxRooms(roomBoxes)).ToList();
            if (left.Count > 0)
            {
                var outside = openSpaceRules.Areas?.Copy() ?? new ProbeAreaScope();
                outside.OpenRooms.UnionWith(left);
                openSpaceRules = openSpaceRules.WithAreas(outside);
                // Their boxes are the open space's: a probe opened from a group in one gives way to its result (Take Result's
                // OpenSpaceScope), so the open space is not measured with it as a room's fixed probe.
                if (draft != null)
                    (kept, refused, replaced, neighbours) = draft.BesideRooms(roomBoxes, ResolveWithBoxRooms(roomBoxes), EveryRoomBox(roomBoxes, left.ToHashSet()), volume);
            }
            // An open space alone: the interiors' settings do not apply, the report names the open space's own.
            PutResultAside(scene, names.Count > 0 ? state.RunSettings() : null);
            runRoomBoxes = names.Count > 0 ? roomBoxes : null;
            // With the player space just read for this calculation, a room is walked only where the player gets to; one the
            // structure alone reads, entered nowhere, is not walked at all.
            var entered = found != null && spaceRead != null && spaceReadScene == scene ? ProbeEnteredFloors.Of(spaceRead.Outdoor?.Surface, spaceRead.Outdoor?.Settings) : null;
            if (entered != null)
                entered.Guessed.UnionWith(StructureRooms().Select(room => room.key));
            run = ProbeRun.Calculation(scene, Rules, state.RunSettings(), names, openSpaceRules, state.OutdoorSettings(), within, Lightmapping.Tetrahedralize,
                kept.Select(probe => probe.position), kept.Where(probe => ProbeRun.OpeningPurpose(probe.purpose)).Select(probe => probe.position),
                boxRooms: boxRooms, refused: refused, keptIfFailed: replaced, neighbours: neighbours, undecided: runUndecided,
                entered: entered);
            RunStarted();
        }

        // A run made: advanced from now on, and its scene watched while it runs, the tab left or not.
        void RunStarted()
        {
            SceneChanges(OnSceneChanged, true);
            Updates(Tick, true);
        }

        // Where the draft will take no new probe of these rooms, for a run of rooms alone (as Calculate hands its run).
        private List<Vector3> RefusedBeside(List<(string room, ProbeTurnedBox box)> roomBoxes)
        {
            Func<Vector3, bool> volume = null;
            if (Rules.Areas != null && Rules.Areas.HasVolume) volume = Rules.Areas.InVolume;
            return draft?.BesideRooms(roomBoxes, ResolveWithBoxRooms(roomBoxes), EveryRoomBox(roomBoxes), volume).refused;
        }

        // The open ground the Calculate step chose and the objects that make it (none: every collider outside the rooms): the
        // streets, everything outside the rooms (the streets still open ground), or the selection.
        (ProbeSceneRules rules, IEnumerable<Transform> within) OpenSpaceRun(Scene scene)
        {
            var picked = selectedAtStart.Where(transform => transform != null && transform.gameObject.scene == scene).ToList();
            selectedAtStart = new List<Transform>();
            var ground = EffectiveScope(picked.Count);
            var rules = ground == OutdoorScope.OutsideRooms && AreaScope().HasStreets ? ProjectRules.WithAreas(AreaScopeOutsideRooms()) : Rules;
            return (rules, ground == OutdoorScope.Selection ? picked : new List<Transform>());
        }

        // The objects selected as Calculate was pressed, the open ground's Selection: what is clicked while the rooms are looked
        // for, here or in another tab, does not change the ground asked for.
        List<Transform> selectedAtStart = new List<Transform>();

        void StartRun() => StartRun(state.zones);

        // The rooms named, those of them in the open scene; the right click of a room calculates it alone.
        void StartRun(IEnumerable<string> asked)
        {
            // Asked for a moment ago: a run may have started since, or a bake.
            if (!MayStartNow())
                return;
            RefreshBeforeRun(() => WithDraft(() => StartRunNow(asked)));
        }

        void StartRunNow(IEnumerable<string> asked)
        {
            if (!MayStartNow() || RefusesVolume(AreaScope()))
                return;
            var scene = SceneManager.GetActiveScene();
            var names = asked.Where(Zones().ContainsKey).Distinct().OrderBy(name => name, StringComparer.Ordinal).ToList();
            if (names.Count == 0)
            {
                SetStatus("None of the ticked rooms is in the open scene.", true);
                return;
            }
            PutResultAside(scene, state.RunSettings());
            var boxes = Zones();
            runRoomBoxes = names.Select(name => (room: name, box: (ProbeTurnedBox)boxes[name])).ToList();
            run = new ProbeRun(scene, Rules, runSettings, names, Lightmapping.Tetrahedralize).Refusing(RefusedBeside(runRoomBoxes));
            RunStarted();
        }

        // Rooms given by their boxes, not by the scene's objects (the rooms found in the geometry), all of them; a room of any
        // shape by several boxes of its name.
        // `boxes` is asked once the areas and the zones are read (RefreshBeforeRun); none: `none` is said and nothing starts.
        internal void StartBoxRoomsRun(Func<List<(string room, ProbeTurnedBox box)>> boxes, ProbeSceneRules rules, string none)
        {
            if (!MayStartNow())
                return;
            RefreshBeforeRun(() =>
            {
                // Asked before the boxes: in a Volume without bounds the list holds no room, and `none` would speak of its rooms.
                if (!MayStartNow() || RefusesVolume(AreaScope()))
                    return;
                var now = boxes();
                if (now.Count > 0)
                    WithDraft(() => StartBoxRoomsRunNow(now, rules));
                else
                    SetStatus(none, false);
            });
        }

        void StartBoxRoomsRunNow(List<(string room, ProbeTurnedBox box)> boxes, ProbeSceneRules rules)
        {
            if (!MayStartNow())
                return;
            var scene = SceneManager.GetActiveScene();
            var scope = AreaScope();
            if (RefusesVolume(scope))
                return;
            if (scope.HasVolume)
            {
                // The geometry-only mode removes named rooms, not the calculation's volume.
                if (rules != null)
                {
                    var volume = new ProbeAreaScope { VolumeEnabled = scope.VolumeEnabled };
                    volume.VolumeBoxes.AddRange(scope.VolumeBoxes);
                    rules = rules.WithAreas(volume);
                }
                // By the boxes of its shape, as the run takes it (ProbeRun.SceneZones): an L-shaped room's bounds may have
                // their middle in the volume while most of it lies outside.
                var included = boxes.GroupBy(shape => shape.room)
                    .Where(group => ProbeRoomFinder.MostlyWhere(group.Select(shape => shape.box).ToList(), scope.InVolume))
                    .Select(group => group.Key).ToHashSet();
                boxes = boxes.Where(shape => included.Contains(shape.room)).ToList();
            }
            var names = boxes.Select(shape => shape.room).Distinct().ToList();
            if (names.Count == 0)
            {
                SetStatus("None of the rooms lies mostly in the calculation's volume.", true);
                return;
            }
            PutResultAside(scene, state.RunSettings());
            // Each room in its shape: Take Result replaces the probes in it, not in the box around it.
            runRoomBoxes = boxes.ToList();
            run = new ProbeRun(scene, rules ?? Rules, runSettings, names, Lightmapping.Tetrahedralize, boxes).Refusing(RefusedBeside(runRoomBoxes));
            RunStarted();
        }

        // The open space of one street area alone (its row in the Areas step).
        void StartOutdoorRun(int street)
        {
            if (!MayStartNow())
                return;
            var areasNow = Areas().areas;
            if (street < 0 || street >= areasNow.Count)
                return;
            // The street as the row named it: the list may change while the job waits for a read in flight.
            var chosen = areasNow[street];
            // The street's own scope (the other streets left out) is read in the same job, after the areas.
            // Read when its stage starts (the job itself may wait for a read in flight): the areas and the scene as they are then.
            ProbeAreaScope streetScope = null;
            var streetScene = default(Scene);
            bool streetGone = false;
            RefreshBeforeRun(() => WithDraft(() => StartOutdoorRunNow(chosen, streetGone, streetScope, streetScene)),
                job => job.InSlices("Reading the street", () =>
                {
                    streetScene = SceneManager.GetActiveScene();
                    streetGone = !Areas().areas.Any(area => ReferenceEquals(area, chosen) && area.enabled);
                    return streetGone ? Enumerable.Empty<float>().GetEnumerator()
                        : StreetSet(chosen).Resolving(streetScene, true, true, read => streetScope = read);
                }));
        }

        void StartOutdoorRunNow(ProbeArea street, bool streetGone, ProbeAreaScope streetScope, Scene streetScene)
        {
            if (!MayStartNow())
                return;
            // Removed or switched off while the start waited for the areas' read.
            if (streetGone)
            {
                SetStatus($"The street area \"{street.name}\" was removed or switched off before it could start: nothing was started.", false);
                return;
            }
            if (streetScope == null)
                return;
            var scene = SceneManager.GetActiveScene();
            // The street was read from another scene than the one now active: not this scene's areas.
            if (streetScene != scene)
            {
                SetStatus("The scene changed while the street was read: nothing was started. Start it again.", false);
                return;
            }
            if (!streetScope.HasStreets)
            {
                SetStatus($"The street area \"{street.name}\" picks no object and has no box: nothing to calculate.", true);
                return;
            }
            if (RefusesVolume(streetScope))
                return;
            // The interiors' settings do not apply: the report names the open space's own.
            PutResultAside(scene, null);
            var outdoor = state.OutdoorSettings();
            runRoomBoxes = null;
            // The structure's rooms not ticked and with no probe of their own are the street's ground, as in Calculate.
            var left = LeftToOpenSpace(state.zones, draft?.probes ?? new List<ProbeDraftEntry>(), resolveRoom).ToHashSet();
            if (left.Count > 0)
            {
                streetScope = streetScope.Copy();
                streetScope.OpenRooms.UnionWith(left);
            }
            // The rooms' probes of the draft join the open space's in the check, as Unity will join them.
            // Not the ones opened from a group that Take Result replaces outside the rooms: the result is measured as the draft will stand.
            var rooms = draft?.BesideOpenSpace(EveryRoomBox(null, left));
            var openings = draft != null ? draft.probes.Where(probe => ProbeRun.OpeningPurpose(probe.purpose)).Select(probe => probe.position) : null;
            run = ProbeRun.Outdoor(scene, ProjectRules.WithAreas(streetScope), outdoor, Enumerable.Empty<Transform>(), Lightmapping.Tetrahedralize, rooms, true, openings,
                draft?.RefusedBesideOpenSpace(EveryRoomBox(null, left)));
            RunStarted();
        }

        // Where the player can be in the whole scene, read with no rooms named (ProbeSceneRules.WithoutRooms): no zone prefix, area, street or
        // selection limits it, so the rooms found in it are every room the geometry holds. No probe is placed: the result on
        // screen stays as it is (SpaceOutcome).
        void StartSpaceRun()
        {
            if (!MayStartNow())
                return;
            RefreshBeforeRun(() => StartSpaceRunNow(false));
        }

        // forCalculate: the read is Calculate's first part, its rooms calculated after it; set with each read that starts, so a
        // plain Find Rooms after a Calculate that never started reads the whole scene.
        void StartSpaceRunNow(bool forCalculate)
        {
            calculateAfterSpace = false;
            if (!MayStartNow())
                return;
            calculateAfterSpace = forCalculate;
            SetStatus("", false);
            spaceRunScene = SceneManager.GetActiveScene();
            spaceChangedInRead = false;
            // Read for Calculate, what the areas exclude stays out of it: an excluded object is not read by the calculation
            // either, so a room of its geometry would have no architecture there.
            var rules = ProjectRules.WithoutRooms();
            if (calculateAfterSpace)
            {
                rules = rules.WithAreas(ExclusionsAndVolume(AreaScope()));
                calculatedRooms = new Dictionary<string, Bounds>(Zones());
            }
            run = ProbeRun.PlayerSpace(spaceRunScene, rules, state.OutdoorSettings());
            runIsSpace = true;
            RunStarted();
        }

        // The areas' exclusions and the calculation's volume alone, objects and boxes: no street or room. The volume keeps the
        // read to the region calculated (a whole level may be over the open space's column limit).
        static ProbeAreaScope ExclusionsAndVolume(ProbeAreaScope scope)
        {
            var only = new ProbeAreaScope { VolumeEnabled = scope.VolumeEnabled };
            only.Excluded.UnionWith(scope.Excluded);
            only.ExcludedBoxes.AddRange(scope.ExcludedBoxes);
            only.Volumes.UnionWith(scope.Volumes);
            only.VolumeBoxes.AddRange(scope.VolumeBoxes);
            return only;
        }

        // The run in flight reads where the player can be (StartSpaceRun), of this scene: its end goes to SpaceOutcome.
        bool runIsSpace;
        // The read in flight is Calculate's first part: the rooms found in it are calculated after it (CalculateWithFoundRooms).
        bool calculateAfterSpace;
        // The calculation's rooms as they were read for it, the room areas' objects among them: a found room one of them holds is
        // calculated as it. Kept from the start of that read, since the list may be forgotten by its end (the tab opened again).
        Dictionary<string, Bounds> calculatedRooms;
        // That read is over and the rooms are looked for in it as soon as the strip is free (FindRoomsThenCalculate).
        bool calculateWaits;
        // How many rooms no name holds the run in flight or the last one calculated (StartCalculationWith).
        int foundCalculated;
        // The structure's rooms the run in hand decides (StartCalculationWith, TickStructureRooms).
        List<string> runUndecided = new List<string>();
        // The read's scene changed while it ran: its places are no longer the scene's.
        bool spaceChangedInRead;
        Scene spaceRunScene;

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
                // Cancel stops any process: a worker part that has not stopped by now is not waited for.
                if (run.Waiting && run.SinceCancel >= UiJob.CancelSeconds)
                {
                    EndRun();
                    return;
                }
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
            // Ended while its worker part is at work (a cancel it did not hear, the window closing): the run is over without it.
            if (ended.Waiting)
            {
                string stage = ended.Stage ?? "the calculation";
                if (ended.Leave(out var work, out var cancellation))
                    UiJob.LeaveBehind(ToolName, stage, work, cancellation);
            }
            ended.Dispose();
            bool failed = ended.Error != null || ended.Result == null;
            // A read of where the player can be that failed as Calculate's first part: the calculation goes on without it.
            if (runIsSpace) failed = spaceChangedInRead || (failed && !calculateAfterSpace);
            if (ended.Cancelled || failed) OwnWorkCutShort();
            if (runIsSpace)
            {
                runIsSpace = false;
                SpaceOutcome(spaceRunScene, ended.Result, ended.Seconds, ended.Cancelled, ended.Error);
                return;
            }
            SetRunOutcome(runScene, ended.Result, ended.Seconds, ended.Cancelled, ended.Error);
        }

        // The rooms and boxes the rooms run now going read, handed to its result when it ends.
        List<(string room, ProbeTurnedBox box)> runRoomBoxes;

        internal void SetRunOutcome(Scene scene, ProbeRunResult value, double seconds, bool cancelled, string error)
        {
            // A read of where the player can be holds no probe: it never stands as the result.
            if (value != null && value.SpaceOnly)
            {
                SpaceOutcome(scene, value, seconds, cancelled, error);
                return;
            }
            runScene = scene;
            // Said for this run only: a later run of another kind says nothing of them.
            int foundNow = foundCalculated;
            foundCalculated = 0;
            var undecided = runUndecided;
            runUndecided = new List<string>();
            hierarchyRooms = hierarchyRoomsLeft = null;
            // The structure's rooms are decided by a run that ends: one cancelled or failed, or one whose scene was edited meanwhile
            // (its result out of date), leaves them, and the flag, to the next.
            if (undecided.Count > 0 && value != null && error == null && !cancelled && !sceneChanged && scene == SceneManager.GetActiveScene())
                TickStructureRooms(undecided, value.Standing);
            else if (scene == SceneManager.GetActiveScene() && Areas().structureTickUnsaved)
                StructureTickDone();
            if (value != null && value.Outdoor == null && value.RoomBoxes == null && runRoomBoxes != null)
            {
                value.RoomBoxes = runRoomBoxes;
                if (value.RoomsHalf != null)
                    value.RoomsHalf.RoomBoxes = runRoomBoxes;
            }
            runRoomBoxes = null;
            // Cancel means as before: the result the run was started over stands again, also over the rooms done until then.
            // Without one those rooms are shown, as a part of a calculation.
            bool gaveBack = (value == null || cancelled) && GiveBackResult();
            before = null;
            if (!gaveBack)
                SetResult(value);
            if (error != null)
                SetStatus("Error: " + (gaveBack ? error.TrimEnd('.', ' ') + ". The result from before stands." : error), true);
            else if (gaveBack)
                SetStatus(cancelled ? "Cancelled: the result from before stands." : "The run gave no result: the one from before stands.", false);
            else if (result == null)
                SetStatus(cancelled ? "Cancelled." : "The run gave no result.", false);
            else
            {
                string cut = result.Interrupted ? (cancelled ? " Cancelled part-way." : " Stopped part-way.") : "";
                // A run cut short may not have reached them: said as taken in, not as calculated.
                string found = foundNow <= 0 ? ""
                    : result.Interrupted ? $" {MeshValidation.Plural(foundNow, "room", "rooms")} found from the geometry taken into the calculation."
                    : $" {MeshValidation.Plural(foundNow, "room", "rooms")} found from the geometry calculated too.";
                resultLine = $"{MeshValidation.Plural(classCounts.Sum(), Probe, Probes)} in {UiNumber.Of(seconds, "0.0")} s.{found}{cut}";
                SetStatus(resultLine, false);
                // The result is read where it is drawn: a draft left on screen from before would hide it, and the rooms it lacks
                // would look ignored by the calculation.
                state.step = (int)Step.Calculate;
                state.showDraft = false;
                editDraft = false;
                ShowNewResult();
            }
            RequestRepaint?.Invoke();
            SceneView.RepaintAll();
        }

        // The header's line of the result on screen, as its run said it (SetRunOutcome); empty with another result or none.
        string resultLine = "";

        internal void SetStatus(string text, bool error)
        {
            status = text;
            statusIsError = error;
        }

        void SetResult(ProbeRunResult value)
        {
            result = value;
            resultLine = "";
            markedRooms.Clear();
            selected = -1;
            cursor.Clear();
            problems = value != null ? ProbeResultSummary.Problems(value.Layout.Points, new ProbeLayoutSettings().LeakThreshold) : null;
            roomNotes = value != null ? ProbeResultSummary.RoomNotes(value) : null;
            classCounts = value != null ? ProbeResultSummary.CountByClass(value.Candidates) : null;
            // The draft's checks go by the run's space and geometry.
            issuesVersion = -1;
            draftReport = null;
            draftQuality = null;
            sliceDirty = true;
            sliceLayer = value?.Analysis != null ? ProbeDebugView.DefaultLayer(value.Analysis) : 0;
            // The lines and the air's layer are a run's: they do not hold a replaced run's space and geometry.
            debugStats = null;
            debugStatsOf = null;
            airOf = null;
            ForgetInspected();
            ForgetFoundRooms();
        }

        Dictionary<string, Bounds> Zones() => ReadZones(Event.current != null, Event.current == null || Event.current.type == EventType.Layout);

        internal Dictionary<string, Bounds> ReadZones(bool inGui, bool layout = true)
        {
            var scene = SceneManager.GetActiveScene();
            // The list belongs to the scene it was read from, like a result.
            double now = EditorApplication.timeSinceStartup;
            bool cached = zones != null && zonesScene == scene;
            // A list on screen is not replaced between the layout of the tab and its drawing: the next layout reads it again.
            if (cached && inGui && !layout)
                return zones;
            // Queue a current area snapshot before allowing a room read. A placeholder must not rebind ticks or draft probes.
            var scope = ReadAreaScope(force: areaScopeStale && ZonesNeedReading(cached, zonesStale, now, zonesReadAt), inGui: inGui);
            if (!AreaScopeReady)
                return cached ? zones : new Dictionary<string, Bounds>();
            // RefreshAreaScope may have cleared the previous room list.
            cached = zones != null && zonesScene == scene;
            // The user cancelled the read of a scope out of date: the list on screen stays as it is, not read again in this
            // event from the old scope, until the areas change or the tab is opened again.
            if (inGui && areaScopeStale && AreaScopeDeclined(Areas()))
                return cached ? zones : new Dictionary<string, Bounds>();
            if (!ZonesNeedReading(cached, zonesStale, now, zonesReadAt))
                return zones;
            var rules = ProjectRules.WithAreas(scope);
            zonesStale = false;
            zonesReadAt = now;
            // Another scene's list is not kept when this one's cannot be read.
            zones = null;
            // Read with the scope by its job when they are this scope's: no walk over the scene in a frame.
            var taken = zoneRead != null && ReferenceEquals(zoneRead.scope, scope) && zoneRead.scene == scene ? zoneRead : null;
            zoneRead = null;
            var every = taken?.boxes ?? ProbeSceneCapture.ZoneBoxes(scene, rules, withinVolume: false);
            // The list: the rooms whose box has its middle in the calculation's volume. Every room still owns the geometry the
            // scene's rules file under it, in the volume or not: a found room inside one is that room's (UnnamedFoundRooms).
            var boxes = every.Where(box => rules.Areas == null || rules.Areas.InVolume(box.bounds.center)).ToList();
            zoneOwners = every.Select(box => box.bounds).ToList();
            zoneOwnerRooms = every.Select(box => box.zone).ToList();
            // Each room by its key: two buildings may each hold a room of one name.
            var keyed = taken?.keyed ?? rules.ForScene(scene);
            var keys = boxes.Select(box => keyed.KeyOf(box.zone)).ToList();
            var found = new Dictionary<string, Bounds>();
            for (int i = 0; i < boxes.Count; i++)
                found[keys[i]] = boxes[i].bounds;
            // The hand-placed probes and the rooms' identities were read by the job too: no walk and no identity read in a frame.
            var reference = taken?.reference ?? ProbeSceneCapture.ReferencePoints(scene, rules);
            zoneReference = found.ToDictionary(pair => pair.Key, pair => reference.Count(pair.Value.Contains));
            var chains = Chains(boxes.Select(box => box.zone), taken?.identities);
            zoneTree = ProbeZoneTree.Build(chains, keys);
            zonesScene = scene;
            zones = found;
            roomKeys = keyed.ZoneKeys;
            resolveRoom = (stored, point) => keyed.ZoneKeys.Resolve(stored, point, found);
            ReadRooms(boxes, chains, keys);
            roomKeys.RebindTicks(state.zones);
            roomKeys.RebindTicks(state.seenZones);
            roomKeys.RebindTicks(state.userZones);
            // A room only the structure reads is not ticked by being new: the next calculation ticks it if the player can stand
            // in it (TickStructureRooms), and until then it is not one the list has shown.
            var undecided = scope.StructureRooms.Where(room => room != null).Select(room => roomKeys.TryGetKey(room, out string key) ? key : null)
                .Where(key => key != null && !state.seenZones.Contains(key)).ToHashSet();
            ProbeZoneKeys.TickNew(state.zones, state.seenZones, keys.Where(key => !undecided.Contains(key)));
            return zones;
        }

        // ── The tab ──

        public void OnDrawWindowContent()
        {
            // Synchronize the result and draft before drawing either of them. Each part is named in a hold's log line.
            if (IsActive)
            {
                using (UiHoldMeter.Part("Light Probes draft"))
                    ReplaceDraft(SceneManager.GetActiveScene());
                using (UiHoldMeter.Part("Light Probes draft rooms"))
                    RebindDraftRooms();
            }
            // The Calculate step counts the ticked rooms before it lists them: both go by one reading of the scene.
            if ((Step)state.step == Step.Calculate && Event.current.type == EventType.Layout)
                using (UiHoldMeter.Part("Light Probes room list"))
                    Zones();
            using (UiHoldMeter.Part("Light Probes header"))
                DrawHeader();
            using (UiHoldMeter.Part("Light Probes step"))
                DrawStepFrame(Calculating);
        }

        // The objects from the scene root down to each zone, each with its name and identity: its GlobalObjectId, which stays
        // with the object when siblings are reordered and over a restart (ChainIdentities). An object with no identity read (an
        // object of a scene never saved has none yet) stands by its place among its siblings until the scene is saved.
        static List<IReadOnlyList<(string name, string identity)>> Chains(IEnumerable<Transform> zones, Dictionary<Transform, string> identity = null)
        {
            var chains = zones.Select(ChainOf).ToList();
            identity ??= ChainIdentities(chains.SelectMany(chain => chain).Distinct().ToArray(), 0, int.MaxValue, null);
            return chains.Select(chain => (IReadOnlyList<(string name, string identity)>)chain
                .Select(transform => (transform.name, identity.TryGetValue(transform, out var id) ? id : "#" + transform.GetSiblingIndex())).ToList()).ToList();
        }

        // A zone and its parents up to the scene's root, root first.
        static List<Transform> ChainOf(Transform zone)
        {
            var chain = new List<Transform>();
            for (var current = zone; current != null; current = current.parent)
                chain.Add(current);
            chain.Reverse();
            return chain;
        }

        // The identities of count objects from first on, added to into (a new dictionary when null): read in one call per batch,
        // so a job reads a level's rooms a batch a step (GetGlobalObjectIdsSlow is slow on a level's hundreds of objects).
        static Dictionary<Transform, string> ChainIdentities(Transform[] objects, int first, int count, Dictionary<Transform, string> into)
        {
            into ??= new Dictionary<Transform, string>();
            int end = (int)Math.Min((long)first + count, objects.Length);
            if (end <= first)
                return into;
            var batch = new UnityEngine.Object[end - first];
            for (int i = first; i < end; i++)
                batch[i - first] = objects[i] != null ? objects[i].gameObject : null;
            var ids = new GlobalObjectId[batch.Length];
            GlobalObjectId.GetGlobalObjectIdsSlow(batch, ids);
            for (int i = 0; i < batch.Length; i++)
            {
                // Only a real identity is kept: a place among siblings is taken by Chains when the chains are put together, so a
                // reorder between two batches cannot give two rooms the same one.
                var transform = objects[first + i];
                if (transform != null && ids[i].identifierType != 0 && ids[i].targetObjectId != 0)
                    into[transform] = ids[i].ToString();
            }
            return into;
        }

        static void Frame(Vector3 point)
        {
            if (SceneView.lastActiveSceneView != null)
                SceneView.lastActiveSceneView.Frame(new Bounds(point, Vector3.one * 3.5f), false);
            SceneView.RepaintAll();
        }

        // ── Scene view ──

        public override void OnSceneGUI(SceneView sv)
        {
            // The Scene view's own Gizmos switch hides it too, like any gizmo.
            if (run != null || !state.showInScene || !sv.drawGizmos)
                return;
            DrawOverlay(sv);
            DrawAreasScene();
            DrawStructureScene();
            InspectScene(sv);
            // The Groups step shows the scene's groups only: dark probes, the draft or a result on top would hide which set a probe is of.
            if ((Step)state.step == Step.Groups)
            {
                DrawGroupsScene(sv);
                return;
            }
            DrawFoundRoomsScene();
            var zTest = BeginProbeDepth();
            try
            {
                DrawProbesScene(sv);
            }
            finally
            {
                Handles.zTest = zTest;
            }
        }

        // The probes and what is drawn over them, against the scene's depth unless Through Walls is on.
        void DrawProbesScene(SceneView sv)
        {
            DrawBakedScene(sv);
            DrawPredictionScene(sv);
            if (ShowsDraft)
            {
                DrawDraftScene(sv);
                return;
            }
            if (result == null)
                return;
            if (AirInScene && Event.current.type == EventType.Repaint)
                DrawAirLayer(sv);
            if (DebugInScene)
            {
                // The grid's slices and the candidates stand inside the geometry: the author's view sees through it.
                Handles.zTest = UnityEngine.Rendering.CompareFunction.Always;
                DrawDebugScene(sv);
                return;
            }
            DrawResultScene(sv);
        }

        // The links of a result or a draft as one batch of segments: a line drawn at a time set the line material up again
        // for each of the tens of thousands a level's tetrahedra give. The segments are kept while the list stays the same.
        List<(Vector3 a, Vector3 b)> linkSource;
        int linkCount;
        Vector3[] linkSegments;

        void DrawLinks(List<(Vector3 a, Vector3 b)> edges)
        {
            if (edges == null || edges.Count == 0)
                return;
            if (!ReferenceEquals(edges, linkSource) || edges.Count != linkCount || linkSegments == null)
            {
                linkSegments = new Vector3[edges.Count * 2];
                for (int i = 0; i < edges.Count; i++)
                {
                    linkSegments[2 * i] = edges[i].a;
                    linkSegments[2 * i + 1] = edges[i].b;
                }
                linkSource = edges;
                linkCount = edges.Count;
            }
            Handles.color = ProbePalette.Links;
            Handles.DrawLines(LinksInSight(linkSegments, SceneView.currentDrawingSceneView));
        }

        // A sphere to look at, not to click, of a share of the handles' size there: on a repaint, where the view holds it.
        static void DrawSphere(Vector3 position, float scale, InView view)
        {
            float size = HandleUtility.GetHandleSize(position) * scale;
            if (view.Holds(position, size * 1.5f))
                Handles.SphereHandleCap(0, position, Quaternion.identity, size, EventType.Repaint);
        }

        // The result of a calculation: the links between the probes, each accepted probe as a button in its role's colour, and on a
        // repaint what stands over them (the hand-placed probes, the problem places, the chosen probe's reason).
        void DrawResultScene(SceneView sv)
        {
            bool repaint = Event.current.type == EventType.Repaint;
            if (state.showLinks && repaint)
                DrawLinks(result.Edges);
            var candidates = result.Candidates;
            var view = InView.Of(sv);
            var sight = Sight.Of(this, sv);
            for (int i = 0; i < candidates.Count; i++)
                DrawResultProbe(candidates[i], i, repaint, view, sight);
            if (!repaint)
                return;
            if (state.compareReference)
                DrawReference();
            if (state.showProblemPoints)
                DrawProblemPoints(result.Layout, sight);
            if (selected >= 0 && selected < candidates.Count)
            {
                var probe = candidates[selected];
                var color = ProbePalette.Class(ProbeResultSummary.ClassOf(probe.purpose, probe.reason));
                DrawOverSurfaces(tint =>
                {
                    Handles.color = tint(color);
                    Handles.SphereHandleCap(0, probe.position, Quaternion.identity, HandleUtility.GetHandleSize(probe.position) * .12f, EventType.Repaint);
                    Handles.color = tint(ProbePalette.Marked);
                    Handles.DrawWireDisc(probe.position, Vector3.up, .15f, 2f);
                });
                Handles.color = ProbePalette.Marked;
                Handles.Label(probe.position + Vector3.up * .2f, $"{ClassNames[(int)ProbeResultSummary.ClassOf(probe.purpose, probe.reason)]}\n{probe.reason}", EditorStyles.helpBox);
            }
        }

        // One accepted probe of the result: a sphere to click, ringed when its room is the marked one.
        void DrawResultProbe(ProbeCandidate candidate, int index, bool repaint, InView view, Sight sight)
        {
            if (candidate.status != ProbeCandidateStatus.Accepted)
                return;
            // Far probes are left out before anything else is asked of them: on a level most of them are.
            if (index != selected && !sight.Near(candidate.position))
                return;
            float size = HandleUtility.GetHandleSize(candidate.position) * .12f;
            if (!view.Holds(candidate.position, size * 1.5f) || ProbeHidden(candidate.zone, candidate.position))
                return;
            var probeClass = ProbeResultSummary.ClassOf(candidate.purpose, candidate.reason);
            if (ClassHidden(probeClass) && index != selected)
                return;
            var color = ProbePalette.Class(probeClass);
            if (repaint && ProbeMarked(candidate.zone, candidate.position))
            {
                var drawing = SceneView.currentDrawingSceneView;
                Handles.color = ProbePalette.Marked;
                Handles.DrawWireDisc(candidate.position, drawing != null ? drawing.camera.transform.forward : Vector3.up, size * 1.5f, 2f);
            }
            Handles.color = color;
            if (ProbeButton(candidate.position, size, sight.Clickable(candidate.position, size, index == selected)))
            {
                selected = index;
                RequestRepaint?.Invoke();
            }
        }

        // Only the problem points, over the geometry: outside the probes (orange) and above the behind-the-wall threshold (red).
        static void DrawProblemPoints(ProbeLayoutReport layout, Sight sight) => DrawOverSurfaces(tint =>
        {
            float threshold = new ProbeLayoutSettings().LeakThreshold;
            foreach (var point in layout.Points)
            {
                if (!sight.Near(point.position) || !ProbeResultSummary.IsProblem(point, threshold))
                    continue;
                Handles.color = tint(point.inside ? ProbePalette.BehindWall : ProbePalette.Outside);
                Handles.DotHandleCap(0, point.position, Quaternion.identity, HandleUtility.GetHandleSize(point.position) * .05f, EventType.Repaint);
            }
        });

        void DrawReference()
        {
            Handles.color = ProbePalette.Reference;
            foreach (var point in result.ReferencePoints)
                Handles.DrawWireDisc(point, Vector3.up, .08f);
            Handles.color = ProbePalette.Marked;
            foreach (var point in result.Reference.Unmatched)
            {
                Handles.DrawLine(point + new Vector3(-.1f, 0f, -.1f), point + new Vector3(.1f, 0f, .1f), 2f);
                Handles.DrawLine(point + new Vector3(-.1f, 0f, .1f), point + new Vector3(.1f, 0f, -.1f), 2f);
            }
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
        // The draft by the common measure (ProbeQuality), as it was at the press of the button; gone with the next change too.
        ProbeQualityReport draftQuality;
        int issuesVersion = -1;
        string newGroupName = "";
        List<LightProbeGroup> overlapping = new List<LightProbeGroup>();
        int overlapVersion = -1;
        LightProbeGroup overlapTarget;
        string draftMessage = "";
        bool draftMessageIsError, editDraft, saveScheduled;
        double overlapAt;

        // The saved path and retry belong to the editor session. A tab holds its draft from its first show until its window
        // closes, also behind another tab: the event handlers find it here.
        static readonly HashSet<LightProbesTool> activeDraftTabs = new HashSet<LightProbesTool>();
        // Drafts whose file could not be written, the current one or one of a scene already left: kept until a retry writes them.
        static readonly List<ProbeDraft> unsaved = new List<ProbeDraft>();
        static double retryAt;
        // The writes of drafts under way on a worker (SaveInBackground), each with its draft.
        static readonly List<(ProbeDraft draft, ProbeDraftWrite write)> writes = new List<(ProbeDraft draft, ProbeDraftWrite write)>();
        // Keep the last path until sceneClosed. The draft of a scene no longer shown can still be released to disk.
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

        // The tab is left: the draft is written and no longer edited, but held. An Undo step of it made meanwhile is followed
        // by TakeUndo, which the window asks of every tab.
        void DeactivateDraft()
        {
            UndoRedo(OnUndoRedo, false);
            editDraft = false;
            saveScheduled = false;
            SaveInBackground(draft);
        }

        // The window closes, and the draft goes with it: its Undo steps are of this object.
        void ReleaseDraft()
        {
            activeDraftTabs.Remove(this);
            UndoRedo(OnUndoRedo, false);
            var held = draft;
            draft = null;
            saveScheduled = false;
            SaveAndReleaseIfHidden(held); // A pathless draft stays in untitledDrafts until its scene is saved or closed.
        }

        // A calculation starts with the draft's probes in mind, those it keeps and those it takes out. Behind another tab the
        // draft held may be of another scene than the one open now: that scene's is read for the start and let go again.
        void WithDraft(Action start)
        {
            var scene = SceneManager.GetActiveScene();
            if (IsActive || draft != null && draftScene == scene)
            {
                start();
                return;
            }
            var held = draft;
            draft = GetSceneDraft(scene);
            try
            {
                start();
            }
            finally
            {
                var read = draft;
                draft = held;
                SaveAndReleaseIfHidden(read);
            }
        }

        // A draft the tab no longer shows: written and destroyed, or, when its file cannot be written now, kept for the retry.
        static void SaveAndReleaseIfHidden(ProbeDraft old)
        {
            if (SaveDraft(old))
                ReleaseIfHidden(old);
        }

        static void ReleaseIfHidden(ProbeDraft written)
        {
            if (written == null || activeDraftTabs.Any(tab => tab.draft == written))
                return;
            string scenePath = written.scenePath;
            UnityEngine.Object.DestroyImmediate(written);
            // A return to the tab finds the file read already.
            ProbeDraft.ReadAheadOf(scenePath);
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

        // On load, not with the tab: a group made and its scene saved later with the window closed, or after a script reload that
        // came back on another tab, is named all the same.
        [InitializeOnLoadMethod]
        static void NameNewGroups() => EditorSceneManager.sceneSaved += NameNewGroup;

        // A group made since the last save of its scene has its ID from this one on, and the draft's file names it by that.
        static void NameNewGroup(Scene scene)
        {
            string path = scene.path;
            if (!ProbeDraft.FileNamesNewTarget(path))
                return;
            var held = Viewing(scene).FirstOrDefault()?.draft ?? WaitingAt(path);
            if (held != null)
            {
                // Taken now, also with a write under way: the scene may close before the next one.
                if (held.TakeTargetId())
                    SaveInBackground(held);
                return;
            }
            // Nothing holds this draft past here to take a write's end: written at once, within the scene's own save.
            var read = ProbeDraft.Load(path);
            if (read.TakeTargetId())
                SaveAndReleaseIfHidden(read);
            else
                UnityEngine.Object.DestroyImmediate(read); // The group is gone, or the file could not be read now: left as it is.
        }

        static void OnSceneSaved(Scene scene)
        {
            string path = scene.path;
            if (string.IsNullOrEmpty(path) || !scenePaths.TryGetValue(scene, out var previous) || path == previous)
                return;

            scenePaths[scene] = path;
            foreach (var tab in activeDraftTabs)
                tab.AreasFollowSave(scene);
            untitledDrafts.Remove(scene, out var source);
            var views = Viewing(scene).ToArray();
            if (views.Length > 0)
            {
                source = views[0].draft;
                // Flush the source before following the new path if a UI edit hasn't reached its delayed write yet, or the
                // file: what was edited since a write under way began is in no write.
                if (!string.IsNullOrEmpty(previous) && (views.Any(tab => tab.saveScheduled) || source.BeingWritten))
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
            UnwrittenFollows(scene, previous, path);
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
            if (before != null && before.scene != scene)
                before = null;
            if (result != null && runScene != scene)
            {
                SetResult(null);
                SetStatus("The scene changed: the result was dropped.", false);
            }
            // The rooms read for another scene go with the read.
            if (spaceRead != null && spaceReadScene != scene)
                ForgetSpaceRead();
            OnSceneSaved(scene); // A draw can also observe a changed path before the save callback.
            if (draft != null && draftScene == scene && draft.scenePath == scene.path)
                return draft;
            // What the checks of the baked probes found is of the scene that was open. The same scene again, as on a return
            // to the tab, keeps it: a check that ended behind another tab has its findings to show.
            if (draftScene != scene)
                ForgetBakedFindings();
            var old = draft;
            draft = null;
            draftScene = scene;
            SetDraftMessage("", false);
            SaveAndReleaseIfHidden(old);
            saveScheduled = false;
            draft = GetSceneDraft(scene);
            draftUndone = draftToFollow = false;
            draftSelection.Clear();
            draftIssues.Clear();
            issuesVersion = -1;
            draftReport = null;
            draftQuality = null;
            overlapVersion = -1;
            ForgetInspected();
            return draft;
        }

        /// <summary>
        /// A step of the draft, of the areas or of a probe group: nothing of the model the other tabs work on. What the step
        /// changes here is followed by the tab's own OnUndoRedo.
        /// </summary>
        public bool TakeUndo()
        {
            UndoAreas();
            bool ofAreas = areasUndone;
            areasUndone = false;
            // Asked whatever the areas took: the draft counts the step by it.
            SeeDraftUndo();
            bool ofDraft = draftUndone;
            draftUndone = false;
            // Behind another tab the tab's own OnUndoRedo is not called: the draft is written as the step left it.
            if (!IsActive)
                FollowUndo();
            return ofAreas || ofDraft;
        }

        // An Undo or a Redo of the draft, for the two that ask after one: the window (TakeUndo) and the tab, which follows it
        // (FollowUndo). Unity calls them in the order they joined, and the draft answers for a step only once.
        bool draftUndone, draftToFollow;

        void SeeDraftUndo()
        {
            if (draft == null || !draft.TookUndo())
                return;
            foreach (var tab in activeDraftTabs)
                if (tab.draft == draft)
                    tab.draftUndone = tab.draftToFollow = true;
        }

        // A step of the scene's probe groups, which the draft holds nothing of: it takes the step's number, for TakeUndo.
        void CountUndoStep(string name)
        {
            if (draft == null)
                return;
            Undo.RecordObject(draft, name);
            draft.Edited();
        }

        void OnUndoRedo()
        {
            UndoAreas();
            if (draft == null)
                return;
            OnHierarchyChanged();
            // The step may have been the group's own: whether it still holds the draft is asked again.
            DraftIsNotWritten();
            heldAskedFor = default;
            SeeDraftUndo();
            FollowUndo();
        }

        // Any other step of the editor leaves the draft as it was, with what was measured of it.
        void FollowUndo()
        {
            if (!draftToFollow)
                return;
            draftToFollow = false;
            SetDraftMessage("", false);
            draft.version++;
            FollowDraft();
        }

        internal void DraftChanged()
        {
            draft.Edited();
            FollowDraft();
        }

        void FollowDraft()
        {
            RefinementInputsChanged();
            draftSelection.RemoveAll(index => index < 0 || index >= draft.probes.Count);
            // A change of the draft is not in a group until Write (or Load Group, which calls this first) says so.
            DraftIsNotWritten();
            // What the inspector said was of the probes before this change.
            if (inspectedSet == ProbeSet.Draft)
                ForgetInspected();
            if (!saveScheduled)
            {
                saveScheduled = true;
                // The draft that changed, not whatever the field holds by then (another scene's after a switch).
                var changed = draft;
                Later(() => WriteOnceLetGo(changed));
            }
            RequestRepaint?.Invoke();
            SceneView.RepaintAll();
        }

        // One write per drag, not one per tick of it: a handle held in the Scene view changes the draft with every move of the
        // mouse, and each write copies every probe. What takes the draft away meanwhile writes it before it goes.
        void WriteOnceLetGo(ProbeDraft changed)
        {
            // Switching drafts already parked the edit, wrote it, or handed it to RetrySave.
            if (!saveScheduled || changed == null || changed != draft)
                return;
            if (GUIUtility.hotControl != 0)
            {
                Later(() => WriteOnceLetGo(changed));
                return;
            }
            saveScheduled = false;
            SaveInBackground(changed);
        }

        // The draft's file written on a worker: the draft stays, and the editor waits neither for the disk nor for a program
        // that holds the file. What takes the draft away (another scene, the window's end) writes it before it goes (SaveDraft).
        static void SaveInBackground(ProbeDraft changed)
        {
            // One write at a time: what is edited meanwhile is written after it (FollowWrites).
            if (changed != null && changed.BeingWritten)
            {
                changed.NameChosenTarget();
                return;
            }
            // A first write decides by what stands at the new path, with the draft in hand.
            var write = changed == null || firstWrites.Contains(changed) ? null : changed.BeginSave();
            if (write == null)
            {
                SaveAndReleaseIfHidden(changed);
                return;
            }
            writes.Add((changed, write));
            Updates(FollowWrites, true);
        }

        static void FollowWrites()
        {
            for (int i = writes.Count - 1; i >= 0; i--)
            {
                var (changed, write) = writes[i];
                if (!write.Ended)
                    continue;
                writes.RemoveAt(i);
                // Gone, or written since by SaveDraft, which said how that went.
                if (changed != null && changed.EndSave(write))
                    TakeWritten(changed, write.Error);
            }
            if (writes.Count == 0)
                Updates(FollowWrites, false);
        }

        static void TakeWritten(ProbeDraft changed, Exception error)
        {
            if (error is System.IO.IOException || error is UnauthorizedAccessException)
                DraftNotSaved(changed, error);
            else if (error != null)
                UvtLog.Error($"Light probes: the draft was not saved to {changed.FilePath}: {error}");
            else
            {
                DraftSaved(changed);
                // Edited while its file was written: once more, by the write already waiting for it if there is one. Else done
                // with, when no tab shows it.
                if (!activeDraftTabs.Any(tab => tab.draft == changed && tab.saveScheduled))
                    SaveInBackground(changed);
            }
            foreach (var tab in activeDraftTabs)
                tab.RequestRepaint?.Invoke();
        }

        static void DraftSaved(ProbeDraft saved)
        {
            if (!unsaved.Remove(saved) || unsaved.Count > 0)
                return;
            foreach (var tab in activeDraftTabs)
                tab.SetDraftMessage("Draft saved.", false);
        }

        static void DraftNotSaved(ProbeDraft changed, Exception error)
        {
            if (unsaved.Count == 0)
                UvtLog.Warn($"Light probes: the draft was not saved to {changed.FilePath}: {error.Message}. Trying again every {UiNumber.Of(SaveRetrySeconds, "0")} s.");
            foreach (var tab in activeDraftTabs)
                tab.SetDraftMessage($"Draft not saved: {changed.FilePath} is in use ({error.Message}). The edits are in memory; the write is tried again every {UiNumber.Of(SaveRetrySeconds, "0")} s.", true);
            if (!unsaved.Contains(changed))
                unsaved.Add(changed);
            retryAt = EditorApplication.timeSinceStartup + SaveRetrySeconds;
            Updates(RetrySave, true);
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
                if (!adopted)
                    SetViewedDraft(activeDraftTabs.Where(tab => tab.draft == changed), null);
                DraftSaved(changed);
                if (!adopted)
                    UnityEngine.Object.DestroyImmediate(changed);
            }
            catch (Exception error) when (error is System.IO.IOException || error is UnauthorizedAccessException)
            {
                DraftNotSaved(changed, error);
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
            unsaved.RemoveAll(waiting => waiting == null);
            foreach (var waiting in unsaved.ToArray())
                SaveInBackground(waiting);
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

        bool CanTakeResult => !sceneChanged && !Calculating && result != null && draft != null && runScene == SceneManager.GetActiveScene()
            // An open space that came out empty is taken too: it clears the lattice of a calculation before it.
            && draftScene == runScene && draft.scenePath == runScene.path && (result.Outdoor != null || result.OpenSpace != null || classCounts.Any(count => count > 0));

        // The rooms a calculation took, in the boxes it read them in: a run finds a room by name, the first of that name (as
        // ProbeSceneCapture.Zones does), so another room of the name elsewhere keeps its probes.
        // Null when the result does not say its rooms: then, as before, every room's generated probes are replaced.
        List<(string room, ProbeTurnedBox box)> CalculatedRooms(ProbeRunResult calculated)
        {
            var requested = calculated.RoomBoxes;
            if (requested == null && calculated.Zones != null)
            {
                var boxes = Zones();
                requested = calculated.Zones.Where(boxes.ContainsKey).Select(name => (room: name, box: (ProbeTurnedBox)boxes[name])).ToList();
            }
            return calculated.CompletedRoomBoxes(requested);
        }

        // The boxes of every room of the scene and of the rooms a calculation takes by a box (the found rooms): where a probe the
        // draft opened from a group stands in a room or in the open space (ProbeDraft.TakeResult). Null while the scene's rooms
        // are not read: such probes all stay then.
        // Where an open space's calculation worked: over its region, inside its volume and outside the excluded areas. A probe
        // opened from a group gives way to the result only there (ProbeDraft.TakeResult). Null: no open space in the result.
        static Func<Vector3, bool> OpenSpaceScope(ProbeRunResult openSpace)
        {
            var surface = openSpace?.Outdoor?.Surface;
            if (surface == null)
                return null;
            var region = surface.Region;
            // By cells: every probe the draft opened from a group is asked, over the boxes of every room of the level.
            var interiors = new ProbeBoxSet(openSpace.Outdoor.Scope?.Interiors?.Select(box => box.Grown(ProbeDraft.RoomBoxMargin)).ToList() ?? new List<ProbeTurnedBox>());
            return point => point.x >= region.min.x && point.x <= region.max.x && point.z >= region.min.z && point.z <= region.max.z && !surface.InExcluded(point)
                && !interiors.Any(point);
        }

        // Where the rooms were calculated: inside the calculation's volume (null: no volume, all of each room).
        static Func<Vector3, bool> InVolume(ProbeRunResult result)
        {
            var volume = result.VolumeBoxes;
            if (volume == null || volume.Length == 0)
                return null;
            return point => volume.Any(box => box.Contains(point));
        }

        // open: the structure's rooms left to the open space (LeftToOpenSpace): their boxes are the open space's, not a room's.
        List<ProbeTurnedBox> EveryRoomBox(IEnumerable<(string room, ProbeTurnedBox box)> calculated, ICollection<Transform> open = null)
        {
            Zones();
            if (zoneOwners == null || zonesScene != SceneManager.GetActiveScene())
                return null;
            var owners = open == null || open.Count == 0 ? zoneOwners
                : zoneOwners.Where((box, index) => !open.Contains(zoneOwnerRooms[index])).ToList();
            return owners.Select(box => (ProbeTurnedBox)box).Concat(calculated?.Select(room => room.box) ?? Enumerable.Empty<ProbeTurnedBox>()).ToList();
        }

        // The draft's room resolver with a result's rooms given by a box (the found rooms): the scene's keys do not know them, so
        // their names stand for themselves, and a recalculation replaces their probes like a scene room's.
        Func<string, Vector3, string> ResolveWithBoxRooms(ProbeRunResult calculated) => ResolveWithBoxRooms(calculated.RoomBoxes);

        // The same for the rooms a calculation is about to take (StartCalculationWith): the draft is split by the resolver
        // Take Result will use.
        Func<string, Vector3, string> ResolveWithBoxRooms(IEnumerable<(string room, ProbeTurnedBox box)> rooms)
        {
            // The scene's rooms read if they were not yet: a name of theirs is never taken for a found room.
            var known = zones ?? Zones();
            var shapes = rooms?.Where(room => !known.ContainsKey(room.room)).ToList();
            var boxRooms = shapes?.Select(room => room.room).ToHashSet();
            if (boxRooms == null || boxRooms.Count == 0 || resolveRoom == null)
                return resolveRoom;
            var scene = resolveRoom;
            // By cells: a draft's every probe asked of every box of every found room was seconds of the editor.
            var set = new ProbeBoxSet(shapes.Select(room => room.box).ToList());
            var holding = new List<int>();
            return (stored, point) =>
            {
                // A found room's probe goes with the room it stands in: the names follow the rooms' order by area, which a
                // change of the geometry may turn round.
                if (stored == null || boxRooms.Contains(stored) || IsFoundRoomName(stored))
                {
                    string at = BoxRoomAt(shapes, set, holding, stored, point);
                    if (at != null)
                        return at;
                }
                return stored != null && boxRooms.Contains(stored) ? stored : scene(stored, point);
            };
        }

        internal static bool IsFoundRoomName(string name) => name.StartsWith("Found room ", StringComparison.Ordinal);

        // The room given by boxes that holds the point: the stored one where it does, else the first that does; null: none.
        internal static string BoxRoomAt(IReadOnlyList<(string room, ProbeTurnedBox box)> rooms, string stored, Vector3 point)
        {
            if (stored != null && rooms.Any(room => room.room == stored && room.box.Contains(point)))
                return stored;
            foreach (var (room, box) in rooms)
                if (box.Contains(point))
                    return room;
            return null;
        }

        // BoxRoomAt over the rooms' boxes filed by cells (`set` over `rooms` in their order; `holding` is its scratch list).
        internal static string BoxRoomAt(IReadOnlyList<(string room, ProbeTurnedBox box)> rooms, ProbeBoxSet set, List<int> holding, string stored, Vector3 point)
        {
            holding.Clear();
            set.All(point, holding);
            int first = -1;
            foreach (int index in holding)
            {
                if (stored != null && rooms[index].room == stored)
                    return stored;
                if (first < 0 || index < first)
                    first = index;
            }
            return first < 0 ? null : rooms[first].room;
        }

        internal void TakeResultIntoDraft()
        {
            if (!CanTakeResult)
                return;
            Undo.RecordObject(draft, "Take Result");
            if (result.Outdoor == null)
                Zones();
            // Rooms and the open space after them: each half replaces its own probes, both halves' old ones gone before either's new ones come in.
            var calculated = result.Outdoor == null ? CalculatedRooms(result) : null;
            // The rooms as the calculation had them: the boxes it asked for, also of a room that failed.
            var every = EveryRoomBox(result.RoomBoxes ?? calculated);
            int fromGroup = draft.Count(ProbeDraftOrigin.Imported);
            int taken = result.OpenSpace != null
                ? draft.TakeResults(result.RoomsHalf.Accepted, calculated, result.OpenSpace.Accepted, result.Id, ResolveWithBoxRooms(result), every,
                    OpenSpaceScope(result.OpenSpace), InVolume(result))
                : draft.TakeResult(result.Accepted, result.Outdoor != null, result.Id, calculated, ResolveWithBoxRooms(result), every, OpenSpaceScope(result), InVolume(result));
            draftSelection.Clear();
            state.showDraft = true;
            int replaced = fromGroup - draft.Count(ProbeDraftOrigin.Imported);
            SetDraftMessage($"{MeshValidation.Plural(taken, Probe, Probes)} taken from the calculation; your edits are kept."
                + (replaced > 0 ? $" {MeshValidation.Plural(replaced, Probe, Probes)} opened from a group gave way to them where the calculation worked (pin a probe to keep it)." : ""), false);
            state.step = (int)Step.Draft;
            DraftChanged();
        }

        // ── The draft in the tab ──

        // The run whose space and geometry the draft's probes are checked against: this scene's, calculated in one piece.
        // Rooms calculated one at a time leave only the last room's space.
        bool ChecksHaveRun => result != null && result.Rooms == null && result.Analysis != null && result.Geometry != null && runScene == draftScene;

        // The run whose whole set was measured by the common measure (ProbeQuality), of this scene: the draft is measured against
        // the same places, objects and walls, also where the rooms went one at a time.
        bool QualityHasRun => result != null && result.QualityCheck != null && runScene == draftScene;

        // A job of the tab: Unity's tetrahedra and the colliders in steps on the main thread, the places, the walls and the
        // objects on a worker. By the rooms' own check where the last run has it, by the common measure (against what the
        // calculation's whole set was measured against) where it has that, or by both.
        void MeasureDraft()
        {
            state.showDraft = true;
            SceneView.RepaintAll();
            if (draft == null || !ChecksHaveRun && !QualityHasRun)
                return;
            var of = draft;
            int version = draft.version;
            var against = result;
            bool Current() => ReferenceEquals(of, draft) && draft != null && draft.version == version && ReferenceEquals(against, result);
            ProbeLayoutReport report = null;
            ProbeQualityReport quality = null;
            var job = new UiJob(ToolName);
            if (ChecksHaveRun)
                AddDraftCoveragePhases(job, of, against, made => report = made);
            if (QualityHasRun)
                AddDraftQualityPhases(job, "by the common measure", of, against.QualityCheck, draftScene, Current, made => quality = made);
            job.Then((outcome, error) =>
            {
                if (outcome == UiJobOutcome.Failed)
                    SetDraftMessage("The draft was not measured: " + error?.Message, true);
                // The draft edited, another one loaded or another result meanwhile: the measure is of what was there before.
                if (outcome != UiJobOutcome.Done || !Current())
                    return;
                if (report != null)
                {
                    draftReport = report;
                    draftProblems = ProbeResultSummary.Problems(report.Points, new ProbeLayoutSettings().LeakThreshold);
                    UiFolds.Set(DraftCoverageFold, true);
                }
                draftQuality = quality;
                SceneView.RepaintAll();
                Repaint();
            });
            if (!Run(job))
                SetDraftMessage(JobBlockedBy ?? "The draft could not be measured now.", true);
        }

        // The coverage and the light from behind walls at the rooms' places (ProbeLayout.Measure), over tetrahedra Unity made of
        // the same probes in the step before.
        static void AddDraftCoveragePhases(UiJob job, ProbeDraft of, ProbeRunResult against, Action<ProbeLayoutReport> take)
        {
            var set = ProbeDraftChecks.AsCandidates(of.probes, against.Candidates);
            int[] indices = null;
            Vector3[] output = null;
            job.InSlices("The draft's coverage: Unity joins the probes",
                    () => Tetrahedralize(set.Select(probe => probe.position).ToArray(), made => (indices, output) = made))
                .OnWorker("The draft's coverage: the places and the walls", worker => take(ProbeLayout.Measure(against.Analysis, against.Geometry, against.Sources, set,
                    new ProbeLayoutSettings { GlassIsolates = against.GlassIsolates }, BakedProbeCheck.Given(indices, output), against.VolumeBoxes)));
        }

        // The draft's probes at openings: a close pair of two of them is counted apart (ProbeQualityReport.OpeningPairs).
        static Vector3[] DraftOpenings(ProbeDraft draft) =>
            draft.probes.Where(probe => ProbeRun.OpeningPurpose(probe.purpose)).Select(probe => probe.position).ToArray();

        // The measure's main-thread half in a job's steps (ProbeQuality.Preparing): Unity's tetrahedra the one call they are,
        // the colliders a few hundred probes a step; the tetrahedra are mapped to the probes on the job's worker.
        static ProbeQuality.Preparing DraftQualityPreparing(Vector3[] probes, Vector3[] inside, Vector3[] openings, ProbeQualityCheck check, Scene scene) =>
            new ProbeQuality.Preparing(probes, check.Settings, Lightmapping.Tetrahedralize, () => ProbeRun.ColliderTest(scene), inside, openings);

        // The most probes of a selection checked again with every move of a held handle.
        const int CheckedWhileDragged = 8;
        // The draft's version and the number of its probes at the last look of UpdateIssues, while a drag puts the whole check off.
        int draggedVersion = -1, issuesCount;

        void UpdateIssues()
        {
            if (issuesVersion == draft.version)
                return;
            // Measured for the probes as they were.
            draftReport = null;
            draftProblems = null;
            draftQuality = null;
            // Fourteen rays a probe, for each move of the mouse: while a handle is held only the probes it moves are looked at,
            // and all of them once it is let go. A probe added or taken out turns the numbers round: that is checked at once.
            if (GUIUtility.hotControl != 0 && issuesVersion >= 0 && draft.probes.Count == issuesCount)
            {
                if (draggedVersion != draft.version)
                    CheckDragged();
                draggedVersion = draft.version;
                return;
            }
            bool letGo = draggedVersion >= 0;
            draggedVersion = -1;
            issuesVersion = draft.version;
            issuesCount = draft.probes.Count;
            var positions = draft.probes.Select(probe => probe.position).ToList();
            draftIssues = ChecksHaveRun ? ProbeDraftChecks.Issues(positions, result.Analysis, result.Geometry, draft.probes.Select(probe => probe.purpose).ToList())
                : ProbeDraftChecks.Issues(positions, null, null);
            // The Scene view and the pane both draw the issues, and only one of them drew this check.
            if (letGo)
            {
                RequestRepaint?.Invoke();
                SceneView.RepaintAll();
            }
        }

        // The moved probes against the model and the player's space, so that the red ring goes as a probe leaves a wall. Whether
        // one is a duplicate is asked of all the probes, with the whole check.
        void CheckDragged()
        {
            if (!ChecksHaveRun || draftSelection.Count > CheckedWhileDragged)
                return;
            foreach (int index in draftSelection)
            {
                if (draftIssues.TryGetValue(index, out var known) && known.kind == ProbeDraftIssueKind.Duplicate)
                    continue;
                draftIssues.Remove(index);
                var probe = draft.probes[index];
                if (ProbeDraftChecks.Issues(new[] { probe.position }, result.Analysis, result.Geometry, new[] { probe.purpose }).TryGetValue(0, out var issue))
                    draftIssues.Add(index, issue);
            }
        }

        void WriteDraft()
        {
            try
            {
                // The group holds these probes already: it is not touched, and its bake stays the bake of these probes.
                var target = draft.writeTarget;
                if (target != null && TargetError(target) == null && draft.IsHeldBy(target))
                {
                    SetDraftMessage($"{target.name} holds these {MeshValidation.Plural(draft.probes.Count, Probe, Probes)} already: nothing was written.", false);
                    DraftIsWritten();
                    return;
                }
                SetDraftMessage(draft.Write(newGroupName, out var written), false);
                ProbeSceneChanges.Remember(written);
                DraftChanged();
                DraftIsWritten();
                overlapVersion = -1;
                // The group holds the draft now: its loss is counted again.
                writeLossVersion = -1;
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

        internal void OnBaked()
        {
            Bakes(OnBaked, false);
            // The findings were of the bake before this one.
            ForgetBakedFindings();
            RequestRepaint?.Invoke();
            SceneView.RepaintAll();
        }

        IEnumerable<BakedProbeCheck.Finding> ShownDark() => BakedProbeCheck.ShownDark(dark, darkRoom?.id, darkKind);

        bool CanTakeFinding(BakedProbeCheck.Finding finding) => draft != null && finding.group != null && TargetError(finding.group) == null
            && CurrentIndex(finding) >= 0;

        // The finding's probe in its group as the group is now: a Write since the check may have shifted the indices or removed
        // the probe.
        static int CurrentIndex(BakedProbeCheck.Finding finding) =>
            NearestIndex(finding.group.probePositions.Select(finding.group.transform.TransformPoint).ToArray(), finding.position);

        // The nearest one, as the check itself matched it; the old index says nothing once the group was written. -1: none
        // within the match distance.
        static int NearestIndex(Vector3[] places, Vector3 position)
        {
            int found = -1;
            float best = BakedProbeCheck.MatchDistance;
            for (int i = 0; i < places.Length; i++)
            {
                float distance = (places[i] - position).magnitude;
                if (distance > best)
                    continue;
                best = distance;
                found = i;
            }
            return found;
        }

        // The dark probe in the draft, to move or delete it. A draft that holds the probe already (written to the group and
        // baked from it) keeps what it knows of every probe: the probe is selected in it. Another draft is replaced by the
        // probe's group, asked first when it holds probes: on Level_Plan a click here replaced a calculated draft by the written
        // group, its 7 542 probes then stood as placed by hand and the next calculation was laid over them.
        internal void TakeFinding(BakedProbeCheck.Finding finding, Func<string, string, string, string, bool> confirm = null)
        {
            int index = CurrentIndex(finding);
            if (index < 0)
                return;
            int own = DraftIndexAt(finding.position);
            if (own >= 0)
            {
                draftSelection.Clear();
                draftSelection.Add(own);
                state.showDraft = true;
                editDraft = true;
                state.step = (int)Step.Draft;
                SetDraftMessage("The dark probe is in the draft: selected.", false);
                Frame(finding.position);
                Repaint();
                return;
            }
            if (DraftHoldsWork && !(confirm ?? UiDialogs.Ask)("Open the group in the draft",
                    "The draft does not hold this probe. " + ReplacedByGroup(finding.group), "Open", "Cancel"))
                return;
            LoadGroup(finding.group, index);
            Frame(finding.position);
        }

        // The draft's probe at a point (within the dark check's own match distance), the nearest; -1: none.
        int DraftIndexAt(Vector3 point)
        {
            int found = -1;
            float best = BakedProbeCheck.MatchDistance * BakedProbeCheck.MatchDistance;
            for (int i = 0; i < draft.probes.Count; i++)
            {
                float distance = (draft.probes[i].position - point).sqrMagnitude;
                if (distance > best)
                    continue;
                best = distance;
                found = i;
            }
            return found;
        }

        // Load Group over a draft that holds probes: asked first, as opening a group from the Groups step is.
        // What a group loaded into the draft replaces: its probes, and the places the user deleted probes from (kept empty on
        // a recalculation; a load forgets them).
        bool DraftHoldsWork => draft.probes.Count > 0 || draft.deleted.Count > 0;

        string DraftHolds()
        {
            string deleted = MeshValidation.Plural(draft.deleted.Count, "deleted place", "deleted places");
            if (draft.probes.Count == 0)
                return deleted;
            string held = MeshValidation.Plural(draft.probes.Count, Probe, Probes);
            return draft.deleted.Count > 0 ? $"{held} and {deleted}" : held;
        }

        // What opening a group in the draft does to the draft now, and to the group's probes later: a probe from a group is no
        // probe placed by hand, a calculation taken after it replaces it.
        string ReplacedByGroup(LightProbeGroup group) =>
            ReplacedByGroupWords(DraftHolds(), group.probePositions.Length, group.name);

        internal static string ReplacedByGroupWords(string held, int probes, string group) =>
            $"The draft's {held} are replaced by the {MeshValidation.Plural(probes, Probe, Probes)} of {group}. A later Take Result replaces these too, except the ones "
            + "you pin (Pin All, or P in the Scene view). Undo brings the draft back.";

        internal void LoadGroupAsked(LightProbeGroup group, Func<string, string, string, string, bool> confirm)
        {
            if (group == null)
                return;
            if (DraftHoldsWork && !confirm("Load the group into the draft", ReplacedByGroup(group), "Load", "Cancel"))
                return;
            LoadGroup(group);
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
            SetDraftMessage($"{MeshValidation.Plural(draft.probes.Count, Probe, Probes)} loaded from {group.name}{selection}; Write puts them back into it. "
                + "A later Take Result replaces them, except the ones you pin.", false);
            DraftChanged();
            DraftIsWritten();
        }

        void DrawBakedScene(SceneView sv)
        {
            if (dark == null || !state.showDark || Event.current.type != EventType.Repaint)
                return;
            var forward = sv.camera.transform.forward;
            // Over the geometry: a dark probe is inside a model, under the floor or behind a wall more often than not.
            DrawOverSurfaces(tint =>
            {
                foreach (var finding in ShownDark())
                {
                    float size = HandleUtility.GetHandleSize(finding.position) * .14f;
                    Handles.color = tint(ProbePalette.DarkCore);
                    Handles.SphereHandleCap(0, finding.position, Quaternion.identity, size, EventType.Repaint);
                    Handles.color = tint(ProbePalette.Dark(finding.kind));
                    Handles.DrawWireDisc(finding.position, forward, size * .9f, 3f);
                }
            });
        }

        // The rooms' boxes of every loaded scene, which the baked probes cover, in the short steps of a check's job: a scene's
        // areas, then its rooms, each scene by its own areas. The open scene's areas are the tab's where they stand as read.
        IEnumerator<float> BakedRoomsSteps(Action<List<(BakedProbeCheck.Room room, Bounds bounds)>> take)
        {
            var boxes = new List<(Transform zone, Bounds bounds)>();
            var scenes = Enumerable.Range(0, SceneManager.sceneCount).Select(SceneManager.GetSceneAt).ToList();
            for (int i = 0; i < scenes.Count; i++)
            {
                var scene = scenes[i];
                // Unloaded since the first step.
                if (!scene.isLoaded)
                    continue;
                bool active = scene == SceneManager.GetActiveScene();
                ProbeAreaScope scope = null;
                if (active && AreaScopeReady && !areaScopeStale)
                    scope = areaScope;
                else
                    using (var steps = (active ? Areas() : KeptAreas(scene.path)).Resolving(scene, true, true, read => scope = read))
                        while (steps.MoveNext())
                            yield return (i + .5f * steps.Current) / scenes.Count;
                if (!scene.isLoaded)
                    continue;
                using (var steps = ProbeSceneCapture.ZoneBoxesSteps(scene, ProjectRules.WithAreas(scope), read => boxes.AddRange(read)))
                    while (steps.MoveNext())
                        yield return (i + .5f + .5f * steps.Current) / scenes.Count;
            }
            // A room destroyed while the next scene was read is no room.
            boxes.RemoveAll(box => box.zone == null);
            UiJob.Doing("the baked probes' rooms");
            take(BakedProbeCheck.IdentifyRooms(boxes));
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

        // Every probe of the draft kept over the next Take Result: a hand-made group opened here stays as it is.
        void PinAll()
        {
            var loose = Enumerable.Range(0, draft.probes.Count).Where(index => !draft.probes[index].pinned).ToList();
            if (loose.Count == 0)
                return;
            Undo.RecordObject(draft, "Pin every probe");
            draft.TogglePin(loose);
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
            var sight = Sight.Of(this, sv);

            if (draftReport != null && e.type == EventType.Repaint)
            {
                if (state.showLinks)
                    DrawLinks(draftReport.Edges);
                if (state.showProblemPoints)
                    DrawProblemPoints(draftReport, sight);
            }

            var forward = sv.camera.transform.forward;
            var view = InView.Of(sv);
            // A set for the look-up of each probe: a list's Contains made the whole selection a scan per probe.
            var picked = draftSelection.Count > 1 ? new HashSet<int>(draftSelection) : null;
            for (int i = 0; i < draft.probes.Count; i++)
            {
                var probe = draft.probes[i];
                // A selected probe stays in sight whatever the filter or the distance: it is being edited.
                bool isPicked = picked != null ? picked.Contains(i) : draftSelection.Contains(i);
                if (!isPicked && !sight.Near(probe.position))
                    continue;
                float size = HandleUtility.GetHandleSize(probe.position) * .12f;
                if (!view.Holds(probe.position, size * 1.5f) || ProbeHidden(probe.zone, probe.position))
                    continue;
                var probeClass = ProbeResultSummary.ClassOf(probe.purpose, probe.reason);
                if (ClassHidden(probeClass) && !isPicked)
                    continue;
                Handles.color = ProbePalette.Class(probeClass);
                bool shift = e.shift;
                if (ProbeButton(probe.position, size, sight.Clickable(probe.position, size, isPicked || draftIssues.ContainsKey(i))))
                {
                    if (!shift)
                        draftSelection.Clear();
                    if (!draftSelection.Remove(i))
                        draftSelection.Add(i);
                    RequestRepaint?.Invoke();
                }
                if (e.type == EventType.Repaint && probe.pinned)
                {
                    Handles.color = ProbePalette.Marked;
                    Handles.DrawWireCube(probe.position, Vector3.one * size * 1.3f);
                }
            }
            if (e.type == EventType.Repaint && (draftIssues.Count > 0 || draftSelection.Count > 0))
                DrawOverSurfaces(tint => DrawDraftMarks(tint, forward, view, sight));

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

        // The probes with a remark (a red ring) and the selected ones, each with its sphere: over the geometry, since a probe
        // reported inside a model is not seen otherwise.
        void DrawDraftMarks(Func<Color, Color> tint, Vector3 forward, InView view, Sight sight)
        {
            foreach (int index in draftIssues.Keys)
            {
                var probe = draft.probes[index];
                if (sight.Near(probe.position) && !ClassHidden(ProbeResultSummary.ClassOf(probe.purpose, probe.reason)) && !ProbeHidden(probe.zone, probe.position))
                    DrawDraftMark(probe, ProbePalette.Issue, 1.2f, 3f);
            }
            foreach (int index in draftSelection)
                if (!ProbeHidden(draft.probes[index].zone, draft.probes[index].position))
                    DrawDraftMark(draft.probes[index], ProbePalette.Marked, 1.5f, 2f);

            void DrawDraftMark(ProbeDraftEntry probe, Color ring, float radius, float thickness)
            {
                float size = HandleUtility.GetHandleSize(probe.position) * .12f;
                if (!view.Holds(probe.position, size * radius))
                    return;
                Handles.color = tint(ProbePalette.Class(ProbeResultSummary.ClassOf(probe.purpose, probe.reason)));
                Handles.SphereHandleCap(0, probe.position, Quaternion.identity, size, EventType.Repaint);
                Handles.color = tint(ring);
                Handles.DrawWireDisc(probe.position, forward, size * radius, thickness);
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
            if (result?.WholeGeometry != null && result.WholeGeometry.Ray(ray.origin, ray.direction, 1000f, out var hit))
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
