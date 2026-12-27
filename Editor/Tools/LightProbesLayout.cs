// LightProbesLayout.cs — the Light Probes tab's frame: the steps in a list on the left, each with its state and the action
// that belongs to it, and the chosen step beside it (UiSteps); the Calculate step (the rooms, then the open space around them)
// as a column of settings (a few plain ones, the action, the rest under Fine-tuning) and the pane of what it works on and
// gives (UiColumns).

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.MeshLab
{
    internal sealed partial class LightProbesTool
    {
        // The steps in the order the work goes (the enum's values are saved: Open Space, now part of Calculate, is shown as it).
        static readonly Step[] StepOrder = { Step.Areas, Step.Calculate, Step.Draft, Step.Bake, Step.Groups };

        // What the widths the user gave the list of steps and a step's settings column are kept under.
        const string StepsKey = "LightProbes.Steps", ColumnsKey = "LightProbes.Columns";
        // The result of a calculation of rooms stands over the rooms, a divider between: its height, kept the same way.
        const string ResultKey = "LightProbes.Result";
        const float ResultHeight = 170f;
        const string RunningReason = "A calculation is running: Cancel stops it.";
        const string SceneNotChanged = "The scene is not changed.";

        internal enum OutdoorScope { Streets, OutsideRooms, Selection }

        // The open space's density, from fewer probes to sharper small shadows, in the order of ProbeDensity.Presets.
        static readonly GUIContent[] DensityLabels =
        {
            new GUIContent("Sparse", "Fewer probes: small shadows (a car, a skip) blur on whoever walks by."),
            new GUIContent("Balanced", "Between Sparse and Dense."),
            new GUIContent("Dense", "More probes, sharper small shadows."),
            new GUIContent("Maximum", "The most probes: the sharpest small shadows."),
        };
        // The pane beside a step's settings scrolls by itself.
        Vector2 resultScroll;

        // ── The frame ──

        void DrawStepFrame(bool running)
        {
            if ((Step)state.step == Step.OpenSpace)
                state.step = (int)Step.Calculate;
            var steps = new UiStep[StepOrder.Length];
            for (int i = 0; i < steps.Length; i++)
                steps[i] = StepInList(StepOrder[i], running);
            UiSteps.Draw(StepsKey, steps, Array.IndexOf(StepOrder, (Step)state.step), index => SelectStep(StepOrder[index]),
                index => RunStep(StepOrder[index]), width => DrawStepContent(running, width));
        }

        void DrawStepContent(bool running, float width)
        {
            var step = (Step)state.step;
            if (step == Step.Calculate)
            {
                UiColumns.Draw(ColumnsKey, ref scroll, () => DrawCalculateSettings(running), () => DrawCalculatePane(running), width);
                return;
            }
            if (step == Step.Bake)
            {
                UiColumns.Draw(ColumnsKey, ref scroll, DrawBakedSettings, DrawBakedPane, width);
                return;
            }
            if (step == Step.Groups)
            {
                DrawGroupsPane(running, width);
                return;
            }
            if (step == Step.Draft)
            {
                UiColumns.Draw(ColumnsKey, ref scroll, () => DrawDraftSettings(running), DrawDraftPane, width);
                return;
            }
            UiColumns.Draw(ColumnsKey, ref scroll, DrawAreasSettings, () => DrawAreaPane(running), width);
        }

        void SelectStep(Step step)
        {
            if ((Step)state.step == step)
                return;
            state.step = (int)step;
            editArea = editBox = -1;
            SceneView.RepaintAll();
        }

        // What a step shows in the list under its name.
        internal string StepState(Step step)
        {
            switch (step)
            {
                case Step.Areas:
                    return lostAreas != null ? MeshValidation.Plural(lostAreas.Count, "area", "areas") + " to restore" : AreasSummary(Areas().areas);
                case Step.Calculate:
                    int ticked = TickedRooms();
                    string asked = ticked > 0 ? $"{MeshValidation.Plural(ticked, "room", "rooms")} + open ground"
                        : HierarchyRoomsPending || state.roomsFromGeometry ? "rooms found + open ground" : "open ground";
                    return result != null ? $"{asked}, result {result.Accepted.Count()}" : asked;
                case Step.Draft:
                    return draft != null && draft.probes.Count > 0 ? MeshValidation.Plural(draft.probes.Count, "probe", "probes") : "empty";
                case Step.Bake:
                    return BakeSummary();
                default:
                    return groupInfos != null && groupsScene == SceneManager.GetActiveScene() ? MeshValidation.Plural(groupInfos.Count, "group", "groups") : "the scene's groups";
            }
        }

        // The areas a calculation reads: "3 areas", "3 of 4 areas" when some are off.
        internal static string AreasSummary(List<ProbeArea> areas)
        {
            int on = areas.Count(area => area.enabled);
            if (on == 0)
                return areas.Count > 0 ? $"none of {areas.Count} on: the whole scene" : "none: the whole scene";
            return on == areas.Count ? MeshValidation.Plural(on, "area", "areas") : $"{on} of {areas.Count} areas";
        }

        static string StepTitle(Step step)
        {
            switch (step)
            {
                case Step.Areas: return "1  Areas";
                case Step.Calculate: return "2  Calculate";
                case Step.Draft: return "3  Draft";
                case Step.Bake: return "4  After a Bake";
                default: return "Groups";
            }
        }

        static string StepHelp(Step step)
        {
            switch (step)
            {
                case Step.Areas: return "Optional: what of the scene is a street, a group of rooms, or left out";
                case Step.Calculate: return "Probes in the rooms, then on the open ground outside them";
                case Step.Draft: return "Take a result, edit it in the Scene view, write it to a Light Probe Group";
                case Step.Bake: return "After a bake: which probes came out dark, which are not needed, where one is missing";
                default: return "Every Light Probe Group of the scene";
            }
        }

        // A step as the list shows it: its state, what it holds now, and under the two calculations their action.
        UiStep StepInList(Step step, bool running)
        {
            var entry = new UiStep
            {
                Title = StepTitle(step), Summary = StepState(step), Tooltip = StepHelp(step), State = StateOf(step, running), Apart = step == Step.Groups,
                Progress = StepProgress(step),
            };
            if (step == Step.Calculate)
            {
                entry.Action = "Calculate";
                entry.ActionTooltip = CalculateTooltip();
                entry.ActionBlockedBy = running ? RunningReason : null;
            }
            return entry;
        }

        // The work in flight of a step, on its button: the calculation on the step it was started from, a check of the
        // baked probes (the tab's job) on After a Bake.
        float? StepProgress(Step step)
        {
            if (step == Step.Calculate)
                return run?.Progress;
            return step == Step.Bake && Busy ? UvProgress.Current.fraction : (float?)null;
        }

        // The icon before a step's name. The Groups step is a view of the scene, no stage of the work: it has none.
        internal UiState? StateOf(Step step, bool running)
        {
            switch (step)
            {
                case Step.Areas:
                    // The areas are optional: without them the whole scene is taken.
                    if (volumeProblem != null || lostAreas != null)
                        return UiState.Warning;
                    return Areas().areas.Any(area => area.enabled) ? UiState.Ok : UiState.Skipped;
                case Step.Calculate:
                    return RunState(running);
                case Step.Draft:
                    return draft != null && draft.probes.Count > 0 ? UiState.Ok : UiState.NotRun;
                case Step.Bake:
                    return BakeState();
                default:
                    return null;
            }
        }

        // The calculation: going on, not made, made before the scene changed, made with places to look at, or fine.
        UiState RunState(bool running)
        {
            if (running)
                return UiState.Running;
            if (result == null)
                return UiState.NotRun;
            if (sceneChanged)
                return UiState.Stale;
            return problems != null && problems.Count > 0 ? UiState.Warning : UiState.Ok;
        }

        // After a Bake: nothing checked, or what the two checks found.
        UiState BakeState()
        {
            if (dark == null && gaps == null)
                return UiState.NotRun;
            return (dark != null && dark.Count > 0) || (gaps != null && gaps.Count > 0) ? UiState.Warning : UiState.Ok;
        }

        string BakeSummary()
        {
            if (dark == null && gaps == null)
                return "check a bake";
            var parts = new List<string>();
            if (dark != null)
                parts.Add($"{dark.Count} dark");
            if (gaps != null)
                parts.Add($"{gaps.Count} missing");
            return string.Join(", ", parts);
        }

        // The action under a step in the list: the step is shown and its calculation starts.
        void RunStep(Step step)
        {
            SelectStep(step);
            if (step == Step.Calculate)
                Later(StartCalculation);
        }

        int TickedRooms() => zones != null && zonesScene == SceneManager.GetActiveScene() ? state.zones.Count(zones.ContainsKey) : state.zones.Count;

        // What Calculate does now, in words: the rooms it takes, then the open ground.
        string CalculateTooltip() => CalculateWords(TickedRooms(), HierarchyRoomsPending, state.roomsFromGeometry, ScopeName(EffectiveScope()));

        // The rooms the hierarchy shows are not in the list yet, or not ticked in it: the next calculation takes them in.
        bool HierarchyRoomsPending
        {
            get
            {
                var set = Areas();
                return set.StructureByDefaultPending || set.structureTickPending && StructureRoomsTaken(set);
            }
        }

        internal static string CalculateWords(int ticked, bool fromHierarchy, bool fromGeometry, string ground)
        {
            bool finds = fromHierarchy || fromGeometry;
            string by = fromHierarchy && fromGeometry ? "the hierarchy and the geometry" : fromHierarchy ? "the hierarchy" : "the geometry";
            string tickedWords = MeshValidation.Plural(ticked, "ticked room", "ticked rooms");
            string words = finds ? $"Finds the rooms from {by} first. " : "";
            if (ticked > 0)
                words += $"Calculates the {tickedWords}{(finds ? " and the rooms found that the list does not have" : "")}, then the open ground: {ground}.";
            else
                words += finds ? $"Calculates the rooms found, then the open ground: {ground}. For the open ground alone turn off "
                    + (fromHierarchy && fromGeometry ? "both switches under Rooms." : fromHierarchy ? "Rooms from the hierarchy." : "Rooms from the geometry.")
                    : $"No room is ticked: calculates the open ground alone: {ground}.";
            return words + " One result; Take Result brings all of it into the draft. " + SceneNotChanged;
        }

        // The button's words at first, and the name the guide knows it by whatever its words are: its row on the tab's page.
        internal const string CalculateFound = "Calculate Rooms Found + Open Ground";

        // The words on the button: a calculation that finds rooms by itself is never named by the open ground alone.
        internal static string CalculateLabel(int ticked, bool finds)
        {
            if (ticked > 0)
                return $"Calculate {MeshValidation.Plural(ticked, "Room", "Rooms")} + Open Ground";
            return finds ? CalculateFound : "Calculate Open Ground";
        }

        // ── Calculate ──

        void DrawCalculateSettings(bool running)
        {
            UiStatus.Note("Finds where the player can be, places probes in rooms and on the open ground, and checks them. Takes minutes on a level; you can "
                + "go on working, but do not edit the scene. Nothing in the scene changes.");
            UiStatus.Note("Where the player can stand is read from colliders: a floor without one gets no probes. Unity Terrain is not read yet.");
            UiSection.Draw("Player", DrawPlayerSettings, "Who the probes are for: where the player can get and stand, and what stops the light");
            UiSection.Draw("Rooms", DrawRoomSources, "Which rooms Calculate takes, and what finds them");
            // Where: an explicit choice, so a forgotten selection does not narrow the run.
            UiSection.Draw("Open ground", DrawGround, "The open ground calculated after the rooms");
            // How many: a preset over the settings that decide the number of probes.
            UiSection.Draw("Open ground density", DrawDensity, "How far apart the probes of the open ground stand. Dense: sharper small shadows, more probes.");
            UiSection.Gap();
            UiStatus.Message(UiState.Warning, TerrainWords(Terrains()));
            UiStatus.Message(UiState.Warning, volumeProblem);
            DrawLostAreas();
            int fromGroup = DraftFromGroup();
            if (fromGroup > 0)
                UiStatus.Line(UiState.Warning, $"The draft holds {MeshValidation.Plural(fromGroup, Probe, Probes)} opened from a group.",
                    "Take Result replaces them where the calculation works: in the rooms it calculates and on the open ground outside every room. "
                    + "Those in the rooms left unticked stay, and so does a pinned probe.");
            int ticked = TickedRooms();
            if (UiActions.Primary(CalculateLabel(ticked, HierarchyRoomsPending || state.roomsFromGeometry), CalculateTooltip(), running ? RunningReason : null,
                    landmark: CalculateFound))
                Later(StartCalculation);
            UiSection.Gap();
            DrawTuning();
        }

        // The draft's probes opened from a group and not pinned, counted once a change of the draft.
        int draftFromGroup, draftFromGroupVersion = -1;
        ProbeDraft draftFromGroupOf;

        int DraftFromGroup()
        {
            if (draft == null)
                return 0;
            if (!ReferenceEquals(draftFromGroupOf, draft) || draftFromGroupVersion != draft.version)
            {
                draftFromGroupOf = draft;
                draftFromGroupVersion = draft.version;
                draftFromGroup = draft.probes.Count(probe => probe.origin == ProbeDraftOrigin.Imported && !probe.pinned);
            }
            return draftFromGroup;
        }

        bool resultAlone;

        // What the step works on and gives: the result of the last calculation over the rooms themselves, when there are any.
        void DrawCalculatePane(bool running)
        {
            if (result == null || running)
            {
                DrawZones();
                return;
            }
            // No room is listed and none has to be: the result takes the pane, with no words about names under it. Settled as
            // the tab is laid out: a switch pressed or a list read since then changes the pane at the next layout.
            if (Event.current.type == EventType.Layout)
                resultAlone = NoRoomNeeded;
            if (resultAlone)
            {
                if (UiColumns.ResultStacked)
                    DrawResultPanel();
                else
                    DrawResultScrolled();
                return;
            }
            // Under the settings in a narrow window the pane has no height to share: one after the other.
            if (UiColumns.ResultStacked)
            {
                DrawResultPanel();
                UiSection.Gap();
                DrawZones();
                return;
            }
            UiSplit.Stack(ResultKey, ResultHeight, DrawResultScrolled, DrawZones);
        }

        // Up and down only: the result's lines are made to fit the pane's width.
        void DrawResultScrolled()
        {
            resultScroll = EditorGUILayout.BeginScrollView(resultScroll, false, false, GUIStyle.none, GUI.skin.verticalScrollbar, GUIStyle.none);
            DrawResultPanel();
            EditorGUILayout.EndScrollView();
        }

        void DrawPlayerSettings()
        {
            state.pose = UiFields.Popup("Lowest player pose", "How low the player can get. The lower, the more places count as ones the player can be at", state.pose,
                PoseNames);
            UiStatus.Note("Choose the lowest pose your game has. Lower: probes also under tables and in narrow gaps.");
            if ((Pose)state.pose == Pose.Custom)
            {
                state.radius = Mathf.Clamp(UiFields.Float("Radius, m", "The player's radius", state.radius), .1f, .6f);
                float least = state.radius * 2f;
                state.height = Mathf.Clamp(UiFields.Float("Height, m", "The player's height", Mathf.Max(state.height, least)), least, 2.2f);
            }
            state.glassIsolates = UiFields.Check("Glass blocks light",
                "On: glass is a wall for light (tinted, frosted glass); a glazed window gets no probes on its outer face. Off: clear glass, the light on "
                + "both sides is one (a reception window, a glazed partition).", state.glassIsolates);
        }

        const string RoomsFromHierarchyHelp = "On: an object of the Hierarchy that holds walls and a floor of its own is a room too, without the room name prefix; "
            + "the ones the player can stand in are ticked in the list by the first calculation. Off: such rooms are left to the geometry or to the open ground.";
        const string RoomsFromGeometryHelp = "On: Calculate first reads where the player can be over the whole scene and calculates every room found there that the "
            + "list does not have (a garage, a stall, a container). Off: only the ticked rooms, and everything else is open ground.";

        // The rooms Calculate takes, in one place: the ticked ones, and the two readings that find the others. Looking at what
        // either finds before a calculation is in step 1; nothing has to be found by hand.
        void DrawRoomSources()
        {
            int named = zones != null && zonesScene == SceneManager.GetActiveScene() ? zones.Count : 0;
            UiStatus.Note(named > 0 ? $"In the room list: {TickedRooms()} of {named} ticked. The ticked ones are calculated." : "In the room list: none yet, no room is named.");
            bool hierarchy = RoomsFromHierarchy;
            if (UiFields.Check("Rooms from the hierarchy", RoomsFromHierarchyHelp, hierarchy) != hierarchy)
                Later(() => TakeRoomsFromHierarchy(!hierarchy));
            state.roomsFromGeometry = UiFields.Check("Rooms from the geometry", RoomsFromGeometryHelp, state.roomsFromGeometry);
            UiStatus.Note(RoomSourcesWords(hierarchy, state.roomsFromGeometry));
        }

        // The switch Rooms from the hierarchy as it stands: on also before the first calculation, which puts its area in.
        bool RoomsFromHierarchy
        {
            get
            {
                var set = Areas();
                return StructureRoomsTaken(set) || set.StructureByDefaultPending;
            }
        }

        internal static string RoomSourcesWords(bool hierarchy, bool geometry)
        {
            if (!hierarchy && !geometry)
                return "Only the ticked rooms are calculated as rooms: everything else is open ground.";
            string found = hierarchy && geometry ? "by both, the hierarchy first" : hierarchy ? "by the hierarchy" : "by the geometry";
            return $"Calculate finds the rooms by itself, {found}: nothing has to be looked for beforehand.";
        }

        // Both engines' detail settings under one fold: the rooms' sections, then the open ground's.
        void DrawTuning()
        {
            if (!UiSection.Tuning(ref state.showRoomTuning, state.TuningIsDefault(), state.ResetTuning))
                return;
            DrawRoomTuning();
            DrawOutdoorTuning();
        }

        void DrawRoomTuning()
        {
            UiStatus.Note("Point at a setting: the picture shows its measure. Drag a blue handle in a picture to change it.");
            DrawProbeKey();
            UiSection.Draw("Rooms: 1 Read the room", () => UiDiagram.Group("LightProbes.Read",
                "First the air the player can reach is found, and the walls around it.", ReadPicture, () =>
                {
                    state.cellSize = UiSetting.Slider(CellKey, "Cell size, m", "Smaller: finds narrow gaps, but half the size is about eight times slower.",
                        "The air of a room is read in cells of this size: the player is not found in a gap about as narrow as one. Half the size is about eight times slower.", state.cellSize, CellRange);
                    state.margin = UiSetting.Slider(MarginKey, "Look around rooms, m", "How far past the walls to read, so light leaking through them is noticed.",
                        "How much of the neighbouring rooms is taken in, to check that light does not leak through walls", state.margin, MarginRange);
                    state.proxyMaxSize = UiSetting.Slider(ProxyKey, "Small objects as boxes, m", "Objects up to this size count as a solid box. 0: every object by its real shape.",
                        "Objects no larger than this on every axis count as solid boxes. 0: off", state.proxyMaxSize, ProxyRange);
                }), "How the rooms' free space is found", "LightProbes.Tuning.Read");
            UiSection.Draw("Rooms: 2 Place the probes", () => UiDiagram.Group("LightProbes.Place",
                "Corners, doors, windows and large furniture get probes by themselves. You set the rest.", PlacePicture, () =>
                {
                    state.fillSpacing = UiSetting.Slider(FillKey, "Fill every, m", "The largest empty gap in the middle of a room. Smaller: more probes. 0: none.",
                        "The open middle of a room gets a probe wherever a place is further than this from every other probe of the room. "
                        + "A room under about 1.4 of it across gets none. 0: off", state.fillSpacing, FillRange);
                    state.lightSources = UiSetting.Check(LampsKey, "Unity lamps", "A probe in the pool of light of every baked lamp.",
                        "A probe in the pool of light of every baked point, spot and area light of the rooms: on the lamp's axis, between it and what it "
                        + "lights. Realtime lights and the sun get none.", state.lightSources);
                    state.bakeryLights = UiSetting.Check(BakeryKey, "Bakery lights", "The same for Bakery's lamps, and the sun taken from Bakery.",
                        "Where the scene has Bakery's components: a probe at each active Bakery Point and Light Mesh as at a Unity lamp (by its cutoff "
                        + "and emitting axis, even with Unity lamps off), and Bakery's strongest directional light as the open ground's sun (else "
                        + "the Unity sun). A scene without them is not changed by it. No Bakery installation required.",
                        state.bakeryLights);
                    if (PlacementShown(state.roomStructure))
                        state.roomStructure = UiSetting.Segments(RoomWayKey, "Placement", "Where the probes come from. The old way is kept to compare with.",
                            state.roomStructure ? 0 : 1, RoomWays) == 0;
                }), "Where the rooms' probes stand", "LightProbes.Tuning.Place");
            UiSection.Draw("Rooms: 3 Take out the extra", () => UiDiagram.Group("LightProbes.Thin", "Fewer probes with the same light.", ThinPicture, () =>
                {
                    state.minSpacing = UiSetting.Slider(SpacingKey, "Min probe distance, m", "Two probes closer than this and in sight of each other: one goes.",
                        "Of two probes of one room in line of sight and closer than this one is unneeded", state.minSpacing, SpacingRange);
                    state.redundancyError = UiSetting.Slider(ToleranceKey, "Openness off by less", "A probe goes when the others tell how open its place is to within this. Higher: more go. 0: none does.",
                        "A probe is unneeded when the others tell how open its place is to within this, no place of the player gets outside the probes without it and none "
                        + "gets more light from behind a wall. 0: none goes",
                        state.redundancyError, ToleranceRange);
                }), "Which probes are unneeded and taken out", "LightProbes.Tuning.Thin");
        }

        // The old ways of placing the probes are the author's, to compare with (Show Debug UI). A setting saved with one of them on
        // keeps its switch on screen, so it can be turned off.
        static bool PlacementShown(bool byStructure) => PlacementShown(byStructure, DebugUi.Enabled);

        internal static bool PlacementShown(bool byStructure, bool debug) => debug || !byStructure;

        // ── The open ground ──

        OutdoorScope EffectiveScope() => EffectiveScope(SelectedInScene());

        OutdoorScope EffectiveScope(int selected) => EffectiveScope(state.outdoorScope, AreaScope().HasStreets, selected);

        // The ground a calculation takes for the one chosen (-1: none yet): a choice with nothing to take falls back.
        internal static OutdoorScope EffectiveScope(int chosen, bool streets, int selected)
        {
            var scope = (OutdoorScope)Mathf.Clamp(chosen, -1, 2);
            if (chosen < 0 || scope == OutdoorScope.Selection && selected == 0)
                return streets ? OutdoorScope.Streets : OutdoorScope.OutsideRooms;
            return scope == OutdoorScope.Streets && !streets ? OutdoorScope.OutsideRooms : scope;
        }

        // What a calculation takes instead of the ground chosen, where the choice has nothing to take; null: what is chosen.
        internal static string GroundFallback(int chosen, bool streets, int selected)
        {
            if (chosen == (int)OutdoorScope.Selection && selected == 0)
                return "Selection is chosen, but nothing is selected in the Hierarchy: "
                    + (streets ? "the Street areas of step 1 are" : "the whole open ground outside the rooms is") + " calculated until you select something.";
            return EffectiveScope(chosen, streets, selected) == OutdoorScope.OutsideRooms && !streets
                ? "No Street area in step 1: the whole open ground outside the rooms is calculated." : null;
        }

        // Read on Layout: a click on another ground must not change what is drawn between two events of a frame.
        string groundFallback;
        bool groundChosenIsEmpty;

        static int SelectedInScene()
        {
            var scene = SceneManager.GetActiveScene();
            return Selection.transforms.Count(transform => transform.gameObject.scene == scene);
        }

        string ScopeName(OutdoorScope scope)
        {
            switch (scope)
            {
                case OutdoorScope.Streets:
                    int streets = Areas().areas.Count(area => area.enabled && area.kind == ProbeAreaKind.Street);
                    return $"streets ({MeshValidation.Plural(streets, "area", "areas")})";
                case OutdoorScope.Selection:
                    return $"selected objects ({SelectedInScene()})";
                default:
                    return "everything outside the rooms";
            }
        }

        void DrawGround()
        {
            bool hasStreets = AreaScope().HasStreets;
            int streets = Areas().areas.Count(area => area.enabled && area.kind == ProbeAreaKind.Street);
            int selectedCount = SelectedInScene();
            if (Event.current.type == EventType.Layout)
            {
                groundFallback = GroundFallback(state.outdoorScope, hasStreets, selectedCount);
                groundChosenIsEmpty = state.outdoorScope == (int)OutdoorScope.Selection && selectedCount == 0;
            }
            var options = new[]
            {
                new GUIContent($"Streets ({streets})", "The Street areas of step 1"),
                new GUIContent("Outside rooms", "Every place the player can stand at outside the rooms"),
                new GUIContent($"Selection ({selectedCount})", "Only the objects selected in the Hierarchy and the ground under them"),
            };
            var blockedBy = new[]
            {
                hasStreets ? null : "No Street area in step 1.",
                null,
                selectedCount > 0 ? null : "Select objects in the Hierarchy first.",
            };
            int pressed;
            using (new EditorGUILayout.HorizontalScope())
            {
                // Any click keeps the choice, the one shown by default too: adding a street later does not change it.
                pressed = UiActions.SegmentPressed((int)EffectiveScope(), options, blockedBy);
                GUILayout.FlexibleSpace();
            }
            if (pressed >= 0)
                state.outdoorScope = pressed;
            if (groundChosenIsEmpty)
                UiStatus.Line(UiState.Warning, groundFallback);
            else
                UiStatus.Note(groundFallback);
        }

        void DrawDensity()
        {
            int density = DensityIndex();
            int picked;
            using (new EditorGUILayout.HorizontalScope())
            {
                picked = UiActions.Segments(density, DensityLabels);
                GUILayout.FlexibleSpace();
            }
            if (picked != density && picked >= 0)
                PickDensity(picked);
            UiStatus.Note(DensityNote(picked));
        }

        // The preset chosen. By structure, numbers set by hand for the old way mean Balanced (ProbeDensity.Of); by rounds they are custom, -1.
        int DensityIndex()
        {
            int index = ProbeDensity.IndexOf(state.outdoorTarget, state.outdoorRoundSpacing, state.outdoorSunGapSpacing);
            return index < 0 && state.outdoorStructure ? ProbeDensity.Balanced : index;
        }

        void PickDensity(int index)
        {
            var preset = ProbeDensity.Presets[index];
            (state.outdoorTarget, state.outdoorRoundSpacing, state.outdoorSunGapSpacing) = (preset.Target, preset.Rounds, preset.Crossings);
        }

        string DensityNote(int density)
        {
            if (!state.outdoorStructure)
                return density < 0 ? "Custom (see Fine-tuning)" : FormattableString.Invariant($"Up to {state.outdoorTarget:0.#} % of the player's places may get the light wrong.");
            var spaced = new ProbeStructurePlacementSettings().Spaced(ProbeDensity.Presets[density].Scale);
            return FormattableString.Invariant($"Open ground: no place further than {spaced.FillSpacing:0.#} m from a probe. Along edges: {spaced.EdgeSpacing:0.##} m apart.");
        }

        void DrawOutdoorTuning()
        {
            void Way() => state.outdoorStructure = UiSetting.Segments(GroundWayKey, "Placement",
                "By rounds: the older way. Its settings appear only when it is chosen, because By structure does not use them.",
                state.outdoorStructure ? 0 : 1, GroundWays) == 0;
            if (state.outdoorStructure)
            {
                UiSection.Draw("Open ground", () => UiDiagram.Group("LightProbes.Ground",
                    "Probes go to the corners of buildings, to both sides of a shadow's edge, under canopies, and sparsely between. "
                    + "Density above, or the handle in the picture, sets how far apart.", GroundPicture, () =>
                    {
                        if (PlacementShown(state.outdoorStructure))
                            Way();
                    }),
                    "Where the open ground's probes come from", "LightProbes.Tuning.Ground");
                return;
            }
            UiSection.Draw("Open ground", Way, "Where the open ground's probes come from", "LightProbes.Tuning.Ground");
            UiSection.Draw("Open ground: 1 Start", () =>
            {
                state.outdoorSpacing = Tune("Grid step, m", "No two probes of the open ground further apart than this", state.outdoorSpacing, 4f, 32f);
                state.outdoorRefine = UiSetting.Check(null, "Extra where light changes",
                    "Probes about 6 m apart on both sides of the edge of what is overhead (a canopy, an arcade, a bridge) and by the ways into rooms", null, state.outdoorRefine);
            }, "The sparse start: probes where the light changes and over the rest of the ground", "LightProbes.Tuning.Start");
            UiSection.Draw("Open ground: 2 Goal", () =>
            {
                state.outdoorTarget = Tune("Allowed wrong places, %", "The rounds stop when no more than this share of the player's places gets the light wrong",
                    state.outdoorTarget, 1f, 40f);
                state.outdoorBudget = Tune("Probe limit (0: none)", "No round adds past this; the passes across the sun's shadow are off with a limit",
                    state.outdoorBudget, 0, 100000);
            }, "When the rounds stop", "LightProbes.Tuning.Goal");
            UiSection.Draw("Open ground: 3 Wrong place", () =>
            {
                state.outdoorSunTolerance = Tune("Sun tolerance", "How far the probes' blend of the sun may be off (0 shade, 1 full sun), over a body's width",
                    state.outdoorSunTolerance, .05f, .6f);
                state.outdoorSkyTolerance = Tune("Sky tolerance", "The same for the share of the sky seen (under a canopy, between buildings)",
                    state.outdoorSkyTolerance, .05f, .5f);
            }, "When the light at a player's place counts as wrong", "LightProbes.Tuning.Wrong");
            UiSection.Draw("Open ground: 4 Rounds", () =>
            {
                state.outdoorMaxRounds = Tune("Max rounds", "The rounds stop earlier at the goal", state.outdoorMaxRounds, 1, 60);
                state.outdoorRoundSpacing = Tune("New pairs at least, m",
                    "A pair of a round stands at least this far from the pairs of the rounds before, so a small shadow gets no pile of pairs, "
                    + "and a support against light through a wall this far from the supports along that wall, unless the place takes most of its light through it. 0: no limit",
                    state.outdoorRoundSpacing, 0f, 4f);
                state.outdoorRepairFrom = Tune("Pairs from, × tolerance",
                    "A wrong place gets a pair only when it is off by this many times the tolerance: probes stand at corners, the shadow's outline and "
                    + "what is overhead, and a place a little off between them is left to their blend. 1: every wrong place gets a pair",
                    state.outdoorRepairFrom, 1f, 5f);
            }, "Each round puts a pair of probes at the worst wrong places", "LightProbes.Tuning.Rounds");
            UiSection.Draw("Open ground: 5 Shadow edges", () =>
            {
                state.outdoorShadowEdge = Tune("Along the edge, m",
                    "Before the rounds, probes on both sides of the shadow's edge, low and over the player's head, each at the edge as it stands at that height: "
                    + "this far apart on a straight run, closer at the corners of the shadow. 0: none", state.outdoorShadowEdge, 0f, 12f);
                state.outdoorCoverEdge = Tune("Under a cover's edge, m",
                    "Before the rounds, probes under a canopy, a gazebo or an arcade along its edge, low and under the cover, this far apart. 0: none",
                    state.outdoorCoverEdge, 0f, 12f);
                state.outdoorSunGapPasses = Tune("Passes", "0: none", state.outdoorSunGapPasses, 0, 6);
                state.outdoorSunGapSpacing = Tune("Crossings at least, m", "A crossing this close to one that got a pair gets none. 0: no limit",
                    state.outdoorSunGapSpacing, 0f, 3f);
            }, "Probes along the shadow's edge, then passes put a pair where an edge between two probes crosses the sun's shadow", "LightProbes.Tuning.Edges");
            UiSection.Draw("Open ground: 6 Clean-up", () =>
            {
                state.outdoorPrune = UiSetting.Check(null, "Remove unneeded", "Off: every probe the rounds added stays", null, state.outdoorPrune);
                using (new EditorGUI.DisabledScope(!state.outdoorPrune))
                    state.outdoorPruneWorsen = Tune("Removal tolerance", "A probe goes when no place gets wrong and no wrong place worse by more than this",
                        state.outdoorPruneWorsen, 0f, .5f);
            }, "Probes no place needs are taken out", "LightProbes.Tuning.Clean");
            UiSection.Draw("Open ground: 7 Merge", () =>
                state.outdoorMerge = Tune("Merge closer than, m", "Two probes (or pairs) closer than this across become one at their middle when no "
                    + "place gets wrong and no wrong place worse by more than the removal tolerance. 0: off", state.outdoorMerge, 0f, 2f),
                "Probes put for different places that ended up close become one between them, when no place gets wrong for it", "LightProbes.Tuning.Merge");
        }

        // ── Fine-tuning ──

        // A number of the old way's settings, kept inside its bounds, its explanation under it.
        static float Tune(string label, string help, float value, float min, float max) => Mathf.Clamp(UiSetting.Float(label, help, value), min, max);

        static int Tune(string label, string help, int value, int min, int max) => Mathf.Clamp(UiSetting.Int(label, help, value), min, max);
    }
}
