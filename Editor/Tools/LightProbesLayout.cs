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

namespace SashaRX.UnityMeshLab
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

        enum OutdoorScope { Streets, OutsideRooms, Selection }

        // The open space's density, from fewer probes to sharper small shadows: the share of places allowed to fail and how close
        // new pairs may stand.
        static readonly GUIContent[] DensityLabels =
        {
            new GUIContent("Sparse", "Fewer probes: small shadows (a car, a skip) blur on whoever walks by."),
            new GUIContent("Balanced", "Between Sparse and Dense."),
            new GUIContent("Dense", "More probes, sharper small shadows."),
            new GUIContent("Maximum", "The most probes: the sharpest small shadows."),
        };
        static readonly (float target, float rounds, float crossings)[] Densities =
        {
            (15f, 2f, 1.5f),
            (8f, 1.5f, .75f),
            (4f, 1f, .5f),
            (2f, .75f, .5f),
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
        string StepState(Step step)
        {
            switch (step)
            {
                case Step.Areas:
                    return AreasSummary(Areas().areas);
                case Step.Calculate:
                    int ticked = TickedRooms();
                    string asked = ticked > 0 ? $"{ticked} rooms + open space" : "open space";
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
                case Step.Areas: return "What of the scene is a street, a group of rooms, or left out";
                case Step.Calculate: return "Probes inside the ticked rooms, then on the open ground outside them";
                case Step.Draft: return "Take a result, edit it in the Scene view, write it to a LightProbeGroup";
                case Step.Bake: return "After a bake: dark probes, how well the probes predict each other";
                default: return "Every LightProbeGroup of the scene";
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
        UiState? StateOf(Step step, bool running)
        {
            switch (step)
            {
                case Step.Areas:
                    // The areas are optional: without them the whole scene is taken.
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
                parts.Add(MeshValidation.Plural(gaps.Count, "gap", "gaps"));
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

        // What Calculate does now, in words: the ticked rooms, then the open ground.
        string CalculateTooltip()
        {
            int ticked = TickedRooms();
            string ground = ScopeName(EffectiveScope());
            return (ticked > 0 ? $"Calculate the probes of the {MeshValidation.Plural(ticked, "ticked room", "ticked rooms")}, then of the open space: {ground}."
                    : $"No room is ticked: calculate the probes of the open space: {ground}.")
                + " One result; Take Result into the Draft brings both in. " + SceneNotChanged;
        }

        // ── Calculate ──

        void DrawCalculateSettings(bool running)
        {
            UiStatus.Note("Probes inside the ticked rooms, then on the open ground outside them, in one calculation. In a room: its free space is "
                + "found, probes go to its openings, corners and furniture, and the ones the others predict are taken out; a room too large for "
                + "one grid is calculated at a coarser voxel. Outside: a sparse start, then pairs where the light the player would see is wrong.");
            UiSection.Draw("Player", DrawPlayerSettings, "Who the probes are for: where the player can get and stand, and what stops the light");
            // Where: an explicit choice, so a forgotten selection does not narrow the run.
            UiSection.Draw("Open ground", DrawGround, "The open ground calculated after the rooms");
            // How many: a preset over the settings that decide the number of probes.
            UiSection.Draw("Open ground density", DrawDensity, "Sparse: fewer probes, small shadows (a car, a skip) blur on whoever walks by. Dense: "
                + "more probes, sharper small shadows. Sets the places allowed to fail and how close new pairs may stand (Fine-tuning)");
            UiSection.Gap();
            int fromGroup = DraftFromGroup();
            if (fromGroup > 0)
                UiStatus.Line(UiState.Warning, $"The draft holds {MeshValidation.Plural(fromGroup, Probe, Probes)} opened from a group.",
                    "Take Result replaces them where the calculation works: in the rooms it calculates and on the open ground outside every room. "
                    + "Those in the rooms left unticked stay, and so does a pinned probe.");
            int ticked = TickedRooms();
            if (UiActions.Primary(ticked == 0 ? "Calculate Open Space" : $"Calculate {MeshValidation.Plural(ticked, "Room", "Rooms")} + Open Space",
                    CalculateTooltip(), running ? RunningReason : null))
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

        // What the step works on and gives: the result of the last calculation over the rooms themselves.
        void DrawCalculatePane(bool running)
        {
            if (result == null || running)
            {
                DrawZones();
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
            state.pose = UiFields.Popup("Pose", "Decides where the player can get and stand: prone gets into the most places", state.pose, PoseNames);
            if ((Pose)state.pose == Pose.Custom)
            {
                state.radius = Mathf.Clamp(UiFields.Float("Radius, m", "The player's radius", state.radius), .1f, .6f);
                float least = state.radius * 2f;
                state.height = Mathf.Clamp(UiFields.Float("Height, m", "The player's height", Mathf.Max(state.height, least)), least, 2.2f);
            }
            state.glassIsolates = UiFields.Check("Glass blocks light",
                "On: glass is a wall for light (tinted, frosted glass); a glazed window gets no probes on its outer face. Off: clear glass, the light on "
                + "both sides is one (a reception window, a glazed partition).", state.glassIsolates);
            state.roomsFromGeometry = UiFields.Check("Rooms from the geometry",
                "On: Calculate first reads where the player can be over the whole scene and calculates every room found there that no zone or "
                + "room area names as a room too (a garage, a stall, a container); the names only label rooms. Off: only the ticked rooms.",
                state.roomsFromGeometry);
        }

        // Both engines' detail settings under one fold: the rooms' sections, then the open ground's.
        void DrawTuning()
        {
            var fresh = new State();
            bool isDefault = Mathf.Approximately(state.cellSize, fresh.cellSize) && Mathf.Approximately(state.margin, fresh.margin)
                && Mathf.Approximately(state.proxyMaxSize, fresh.proxyMaxSize) && Mathf.Approximately(state.minSpacing, fresh.minSpacing)
                && Mathf.Approximately(state.redundancyError, fresh.redundancyError)
                && Mathf.Approximately(state.fillSpacing, fresh.fillSpacing) && state.lightSources == fresh.lightSources
                && state.roomStructure == fresh.roomStructure
                && Mathf.Approximately(state.outdoorSpacing, fresh.outdoorSpacing) && Mathf.Approximately(state.outdoorTarget, fresh.outdoorTarget)
                && state.outdoorBudget == fresh.outdoorBudget && state.outdoorRefine == fresh.outdoorRefine && state.OutdoorIsDefault();
            if (!UiSection.Tuning(ref state.showRoomTuning, isDefault, () =>
                {
                    state.ResetRoomTuning();
                    state.ResetOutdoorTuning();
                }))
                return;
            DrawRoomTuning();
            DrawOutdoorTuning();
        }

        void DrawRoomTuning()
        {
            UiSection.Draw("Rooms: placement", () =>
                state.roomStructure = UiFields.Check("From the air's structure",
                    "A room's probes at the vertices of its air's volumes of one light, as the open ground's: its corners, a door's jambs, what stands "
                    + "in the room, the edge of the sun's pool through a window, in a low and a high layer, a sparse fill of a large room, and a last "
                    + "pass that keeps each probe in its own light; the lamps' pools after them. Off: the corners, openings, furniture and fill of "
                    + "the candidate generator", state.roomStructure),
                "Where the rooms' probes come from");
            UiSection.Draw("Rooms: space", () =>
            {
                state.cellSize = Tune("Voxel size, m", "Precision of the space calculation. Half the size is about eight times slower.", state.cellSize, .025f, .2f);
                state.margin = Tune("Look around rooms, m", "How much of the neighbouring rooms is taken in, to check that light does not leak through walls",
                    state.margin, 0f, 4f);
            }, "How the rooms' free space is found");
            UiSection.Draw("Rooms: objects", () =>
                state.proxyMaxSize = Tune("As boxes up to, m", "Objects no larger than this on every axis count as solid boxes. 0: off", state.proxyMaxSize, 0f, 1.5f),
                "Furniture and props");
            UiSection.Draw("Rooms: volume and lamps", () =>
            {
                state.fillSpacing = Tune("Fill every, m",
                    "The open middle of a room gets a probe wherever a place is further than this from every other probe of the room. "
                    + "A room under about 1.4 of it across gets none. 0: off",
                    state.fillSpacing, 0f, 8f);
                state.lightSources = UiFields.Check("Unity lamps",
                    "A probe in the pool of light of every baked point, spot and area light of the rooms: on the lamp's axis, between it and what it "
                    + "lights. Realtime lights and the sun get none.", state.lightSources);
                state.bakeryLights = UiFields.Check("Bakery lights",
                    "Where the scene has Bakery's components: a probe at each active Bakery Point and Light Mesh as at a Unity lamp (by its cutoff "
                    + "and emitting axis, even with Unity lamps off), and Bakery's strongest directional light as the open ground's sun (else "
                    + "the Unity sun). A scene without them is not changed by it. Defaults leave it unchanged. No Bakery installation required.",
                    state.bakeryLights);
            }, "Probes where no wall, opening or object puts one");
            UiSection.Draw("Rooms: thinning", () =>
            {
                state.minSpacing = Tune("Min probe distance, m", "Probes of one room in line of sight closer than this are redundant", state.minSpacing, .1f, 1.5f);
                state.redundancyError = Tune("Redundancy tolerance",
                    "A probe goes when the others predict its openness this well and neither coverage nor isolation gets worse. 0: none goes",
                    state.redundancyError, 0f, .5f);
            }, "Which probes are taken out as redundant");
        }

        // ── The open ground ──

        OutdoorScope EffectiveScope()
        {
            var scope = (OutdoorScope)Mathf.Clamp(state.outdoorScope, -1, 2);
            bool streets = AreaScope().HasStreets;
            if (state.outdoorScope < 0)
                return streets ? OutdoorScope.Streets : OutdoorScope.OutsideRooms;
            if (scope == OutdoorScope.Streets && !streets)
                return OutdoorScope.OutsideRooms;
            if (scope == OutdoorScope.Selection && SelectedInScene() == 0)
                return streets ? OutdoorScope.Streets : OutdoorScope.OutsideRooms;
            return scope;
        }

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
            var options = new[]
            {
                new GUIContent($"Streets ({streets})", "The Street areas of step 1"),
                new GUIContent("Outside rooms", "Every collider the player stands on outside the rooms"),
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
            if (!hasStreets)
                UiStatus.Note("No Street area in step 1: the whole open ground outside the rooms is calculated.");
        }

        void DrawDensity()
        {
            int density = Array.FindIndex(Densities, d => Mathf.Approximately(d.target, state.outdoorTarget)
                && Mathf.Approximately(d.rounds, state.outdoorRoundSpacing) && Mathf.Approximately(d.crossings, state.outdoorSunGapSpacing));
            int picked;
            using (new EditorGUILayout.HorizontalScope())
            {
                picked = UiActions.Segments(density, DensityLabels);
                GUILayout.FlexibleSpace();
            }
            if (picked != density && picked >= 0)
                (state.outdoorTarget, state.outdoorRoundSpacing, state.outdoorSunGapSpacing) = Densities[picked];
            UiStatus.Note(density < 0 ? "Custom (see Fine-tuning)" : $"Up to {state.outdoorTarget:0.#} % of the player's places may get the light wrong.");
        }

        void DrawOutdoorTuning()
        {
            UiSection.Draw("Open ground: 0 Placement", () =>
            {
                state.outdoorStructure = UiFields.Check("From the air's structure",
                    "Probes at the vertices of the air's volumes of one light (the sun's shadow, what is overhead, the ways into rooms) and of its outline "
                    + "(walls, things standing in the air), chosen by weight, a sparse support in large volumes, and a last pass that keeps each probe in its own light. "
                    + "The settings 1 to 7 below are then not used. Off: the placement by the check's rounds", state.outdoorStructure);
            }, "Where the open ground's probes come from");
            UiSection.Draw("Open ground: 1 Start", () =>
            {
                state.outdoorSpacing = Tune("Grid step, m", "No two probes of the open ground further apart than this", state.outdoorSpacing, 4f, 32f);
                state.outdoorRefine = UiFields.Check("Extra where light changes",
                    "Probes about 6 m apart on both sides of the edge of what is overhead (a canopy, an arcade, a bridge) and by the ways into rooms", state.outdoorRefine);
            }, "The sparse start: probes where the light changes and over the rest of the ground");
            UiSection.Draw("Open ground: 2 Goal", () =>
            {
                state.outdoorTarget = Tune("Allowed wrong places, %", "The rounds stop when no more than this share of the player's places gets the light wrong",
                    state.outdoorTarget, 1f, 40f);
                state.outdoorBudget = Tune("Probe limit (0: none)", "No round adds past this; the passes across the sun's shadow are off with a limit",
                    state.outdoorBudget, 0, 100000);
            }, "When the rounds stop");
            UiSection.Draw("Open ground: 3 Wrong place", () =>
            {
                state.outdoorSunTolerance = Tune("Sun tolerance", "How far the probes' blend of the sun may be off (0 shade, 1 full sun), over a body's width",
                    state.outdoorSunTolerance, .05f, .6f);
                state.outdoorSkyTolerance = Tune("Sky tolerance", "The same for the share of the sky seen (under a canopy, between buildings)",
                    state.outdoorSkyTolerance, .05f, .5f);
            }, "When the light at a player's place counts as wrong");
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
            }, "Each round puts a pair of probes at the worst wrong places");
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
            }, "Probes along the shadow's edge, then passes put a pair where an edge between two probes crosses the sun's shadow");
            UiSection.Draw("Open ground: 6 Clean-up", () =>
            {
                state.outdoorPrune = UiFields.Check("Remove unneeded", "Off: every probe the rounds added stays", state.outdoorPrune);
                using (new EditorGUI.DisabledScope(!state.outdoorPrune))
                    state.outdoorPruneWorsen = Tune("Removal tolerance", "A probe goes when no place gets wrong and no wrong place worse by more than this",
                        state.outdoorPruneWorsen, 0f, .5f);
            }, "Probes no place needs are taken out");
            UiSection.Draw("Open ground: 7 Merge", () =>
                state.outdoorMerge = Tune("Merge closer than, m", "Two probes (or pairs) closer than this across become one at their middle when no "
                    + "place gets wrong and no wrong place worse by more than the removal tolerance. 0: off", state.outdoorMerge, 0f, 2f),
                "Probes put for different places that ended up close become one between them, when no place gets wrong for it");
        }

        // ── Fine-tuning ──

        // A number of the detail settings, kept inside its bounds.
        static float Tune(string label, string tooltip, float value, float min, float max) => Mathf.Clamp(UiFields.Float(label, tooltip, value), min, max);

        static int Tune(string label, string tooltip, int value, int min, int max) => Mathf.Clamp(UiFields.Int(label, tooltip, value), min, max);
    }
}
