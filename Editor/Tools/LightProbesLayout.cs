// LightProbesLayout.cs — the Light Probes tab's frame: the steps in a list on the left, each with its state and the action
// that belongs to it, and the chosen step beside it (UiSteps); the Rooms and Open Space steps as a column of settings (a few
// plain ones, the action, the rest under Fine-tuning) and the pane of what they work on and give (UiColumns).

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
        // The steps in the order the work goes (the enum's values are saved: Open Space was added last).
        static readonly Step[] StepOrder = { Step.Areas, Step.Calculate, Step.OpenSpace, Step.Draft, Step.Bake, Step.Groups };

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
                UiColumns.Draw(ColumnsKey, ref scroll, () => DrawRoomsSettings(running), () => DrawRoomsPane(running), width);
                return;
            }
            if (step == Step.OpenSpace)
            {
                UiColumns.Draw(ColumnsKey, ref scroll, () => DrawOpenSpaceSettings(running), () => DrawOpenSpacePane(running), width);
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
                    string rooms = $"{TickedRooms()} ticked";
                    return result != null && result.Outdoor == null ? $"{rooms}, result {result.Accepted.Count()}" : rooms;
                case Step.OpenSpace:
                    string scope = ScopeName(EffectiveScope());
                    return result != null && result.Outdoor != null ? $"{scope}, result {result.Accepted.Count()}" : scope;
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
                case Step.Calculate: return "2  Rooms";
                case Step.OpenSpace: return "3  Open Space";
                case Step.Draft: return "4  Draft";
                case Step.Bake: return "5  After a Bake";
                default: return "Groups";
            }
        }

        static string StepHelp(Step step)
        {
            switch (step)
            {
                case Step.Areas: return "What of the scene is a street, a group of rooms, or left out";
                case Step.Calculate: return "Probes inside the buildings, room by room";
                case Step.OpenSpace: return "Probes on the open ground outside the rooms";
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
                entry.Action = "Calculate Rooms";
                entry.ActionTooltip = "Calculate the probes of the ticked rooms. " + SceneNotChanged;
                entry.ActionBlockedBy = RoomsBlockedBy(running, TickedRooms());
            }
            else if (step == Step.OpenSpace)
            {
                entry.Action = "Calculate Open Space";
                entry.ActionTooltip = $"Calculate the probes of the open space: {ScopeName(EffectiveScope())}. " + SceneNotChanged;
                entry.ActionBlockedBy = running ? RunningReason : null;
            }
            return entry;
        }

        // The work in flight of a step, on its button: the calculation on the step it was started from, a check of the
        // baked probes (the tab's job) on After a Bake.
        float? StepProgress(Step step)
        {
            if (run != null)
                return step == (runIsOutdoor ? Step.OpenSpace : Step.Calculate) ? run.Progress : (float?)null;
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
                    return RunState(false, running);
                case Step.OpenSpace:
                    return RunState(true, running);
                case Step.Draft:
                    return draft != null && draft.probes.Count > 0 ? UiState.Ok : UiState.NotRun;
                case Step.Bake:
                    return BakeState();
                default:
                    return null;
            }
        }

        // One of the two calculations: going on, not made, made before the scene changed, made with places to look at, or fine.
        UiState RunState(bool outdoor, bool running)
        {
            if (running)
                return runIsOutdoor == outdoor ? UiState.Running : UiState.NotRun;
            if (result == null || (result.Outdoor != null) != outdoor)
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
                Later(StartRun);
            else if (step == Step.OpenSpace)
                Later(StartOutdoorRun);
        }

        int TickedRooms() => zones != null && zonesScene == SceneManager.GetActiveScene() ? state.zones.Count(zones.ContainsKey) : state.zones.Count;

        // Why Calculate Rooms cannot be pressed now; null when it can.
        static string RoomsBlockedBy(bool running, int ticked)
        {
            if (running)
                return RunningReason;
            return ticked == 0 ? "Tick rooms in the list first." : null;
        }

        // ── Rooms ──

        void DrawRoomsSettings(bool running)
        {
            UiStatus.Note("Probes inside the buildings. Each ticked room's free space is found, probes go to its openings, corners and furniture, and "
                + "the ones the others predict are taken out. Rooms too large for one grid are calculated one at a time and put together.");
            UiSection.Draw("Player", DrawPlayerSettings, "Who the probes are for: where the player can get and stand, and what stops the light");
            UiSection.Gap();
            int ticked = TickedRooms();
            if (UiActions.Primary(ticked == 0 ? "Calculate Rooms" : $"Calculate {MeshValidation.Plural(ticked, "Room", "Rooms")}",
                    "Calculate the probes of the ticked rooms. " + SceneNotChanged, RoomsBlockedBy(running, ticked)))
                Later(StartRun);
            UiSection.Gap();
            DrawRoomTuning();
        }

        // What the step works on and gives: the result of the last calculation of rooms over the rooms themselves.
        void DrawRoomsPane(bool running)
        {
            if (result == null || result.Outdoor != null || running)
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
        }

        void DrawRoomTuning()
        {
            var fresh = new State();
            bool isDefault = Mathf.Approximately(state.cellSize, fresh.cellSize) && Mathf.Approximately(state.margin, fresh.margin)
                && Mathf.Approximately(state.proxyMaxSize, fresh.proxyMaxSize) && Mathf.Approximately(state.minSpacing, fresh.minSpacing)
                && Mathf.Approximately(state.redundancyError, fresh.redundancyError)
                && Mathf.Approximately(state.fillSpacing, fresh.fillSpacing) && state.lightSources == fresh.lightSources
                && state.bakeryLightSources == fresh.bakeryLightSources;
            if (!UiSection.Tuning(ref state.showRoomTuning, isDefault, () =>
                {
                    state.cellSize = fresh.cellSize; state.margin = fresh.margin; state.proxyMaxSize = fresh.proxyMaxSize;
                    state.minSpacing = fresh.minSpacing; state.redundancyError = fresh.redundancyError;
                    state.fillSpacing = fresh.fillSpacing; state.lightSources = fresh.lightSources; state.bakeryLightSources = fresh.bakeryLightSources;
                }))
                return;
            UiSection.Draw("Space", () =>
            {
                state.cellSize = Tune("Voxel size, m", "Precision of the space calculation. Half the size is about eight times slower.", state.cellSize, .025f, .2f);
                state.margin = Tune("Look around rooms, m", "How much of the neighbouring rooms is taken in, to check that light does not leak through walls",
                    state.margin, 0f, 4f);
            }, "How the rooms' free space is found");
            UiSection.Draw("Objects", () =>
                state.proxyMaxSize = Tune("As boxes up to, m", "Objects no larger than this on every axis count as solid boxes. 0: off", state.proxyMaxSize, 0f, 1.5f),
                "Furniture and props");
            UiSection.Draw("Volume and lamps", () =>
            {
                state.fillSpacing = Tune("Fill every, m",
                    "The open middle of a room gets a probe wherever a place is further than this from every other probe of the room. "
                    + "A room under about 1.4 of it across gets none. 0: off",
                    state.fillSpacing, 0f, 8f);
                state.lightSources = UiFields.Check("Unity lamps",
                    "A probe in the pool of light of every baked point, spot and area light of the rooms: on the lamp's axis, between it and what it "
                    + "lights. Realtime lights and the sun get none.", state.lightSources);
                state.bakeryLightSources = UiFields.Check("Bakery lights",
                    "Include active Bakery Point and Light Mesh components, even when Unity lamps are off. Uses their cutoff and emitting axis; "
                    + "the Bakery directional light can also drive Open Space's sun model. No Bakery installation required.", state.bakeryLightSources);
            }, "Probes where no wall, opening or object puts one");
            UiSection.Draw("Thinning", () =>
            {
                state.minSpacing = Tune("Min probe distance, m", "Probes of one room in line of sight closer than this are redundant", state.minSpacing, .1f, 1.5f);
                state.redundancyError = Tune("Redundancy tolerance",
                    "A probe goes when the others predict its openness this well and neither coverage nor isolation gets worse. 0: none goes",
                    state.redundancyError, 0f, .5f);
            }, "Which probes are taken out as redundant");
        }

        // ── Open Space ──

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

        void DrawOpenSpaceSettings(bool running)
        {
            UiStatus.Note("Probes on the open ground outside the rooms. A sparse start, then pairs (one low over the ground, one at head height) "
                + "where the light the player would see is wrong, then the probes no place needs are taken out.");
            // Where: an explicit choice, so a forgotten selection does not narrow the run.
            UiSection.Draw("Ground", DrawGround, "The open ground the calculation takes");
            // How many: a preset over the settings that decide the number of probes.
            UiSection.Draw("Density", DrawDensity, "Sparse: fewer probes, small shadows (a car, a skip) blur on whoever walks by. Dense: more probes, "
                + "sharper small shadows. Sets the places allowed to fail and how close new pairs may stand (Fine-tuning)");
            UiSection.Gap();
            if (UiActions.Primary("Calculate Open Space", $"Calculate the probes of the open space: {ScopeName(EffectiveScope())}. " + SceneNotChanged
                    + " Take Result in Draft brings the probes into the draft.", running ? RunningReason : null))
                Later(StartOutdoorRun);
            UiSection.Gap();
            DrawOutdoorTuning();
        }

        // The result of the last calculation of the open space, or what will fill the pane.
        void DrawOpenSpacePane(bool running)
        {
            if (result == null || result.Outdoor == null || running)
            {
                UiEmptyState.Draw(running ? "The calculation is running" : "No result yet",
                    "Calculate Open Space fills this pane: the probes by what they are for, the places to look at, and Take Result into the Draft.");
                return;
            }
            // Under the settings in a narrow window the two scroll as one: no scroll view of the result's own inside it.
            if (UiColumns.ResultStacked)
                DrawResultPanel();
            else
                DrawResultScrolled();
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
            var fresh = new State();
            bool isDefault = Mathf.Approximately(state.outdoorSpacing, fresh.outdoorSpacing) && Mathf.Approximately(state.outdoorTarget, fresh.outdoorTarget)
                && state.outdoorBudget == fresh.outdoorBudget && state.outdoorRefine == fresh.outdoorRefine && state.OutdoorIsDefault();
            if (!UiSection.Tuning(ref state.showOutdoorTuning, isDefault, () =>
                {
                    state.outdoorSpacing = fresh.outdoorSpacing; state.outdoorTarget = fresh.outdoorTarget; state.outdoorBudget = fresh.outdoorBudget;
                    state.outdoorRefine = fresh.outdoorRefine; state.outdoorSunTolerance = fresh.outdoorSunTolerance;
                    state.outdoorSkyTolerance = fresh.outdoorSkyTolerance; state.outdoorRoundSpacing = fresh.outdoorRoundSpacing;
                    state.outdoorMaxRounds = fresh.outdoorMaxRounds; state.outdoorSunGapRounds = fresh.outdoorSunGapRounds;
                    state.outdoorSunGapSpacing = fresh.outdoorSunGapSpacing; state.outdoorPrune = fresh.outdoorPrune; state.outdoorPruneWorsen = fresh.outdoorPruneWorsen;
                    state.outdoorMerge = fresh.outdoorMerge;
                    state.bakeryLightSources = fresh.bakeryLightSources;
                }))
                return;
            UiSection.Draw("1 Start", () =>
            {
                state.bakeryLightSources = UiFields.Check("Bakery lights",
                    "When available, use Bakery's strongest enabled directional light for the sun and its approximate shadow angle; "
                    + "otherwise keep the Unity sun. The same switch includes Bakery local lamps in Rooms.", state.bakeryLightSources);
                state.outdoorSpacing = Tune("Grid step, m", "No two probes of the open ground further apart than this", state.outdoorSpacing, 4f, 32f);
                state.outdoorRefine = UiFields.Check("Extra where light changes",
                    "Probes about 6 m apart on both sides of the edge of what is overhead (a canopy, an arcade, a bridge) and by the ways into rooms", state.outdoorRefine);
            }, "The sparse start: probes where the light changes and over the rest of the ground");
            UiSection.Draw("2 Goal", () =>
            {
                state.outdoorTarget = Tune("Allowed wrong places, %", "The rounds stop when no more than this share of the player's places gets the light wrong",
                    state.outdoorTarget, 1f, 40f);
                state.outdoorBudget = Tune("Probe limit (0: none)", "No round adds past this; the passes across the sun's shadow are off with a limit",
                    state.outdoorBudget, 0, 100000);
            }, "When the rounds stop");
            UiSection.Draw("3 Wrong place", () =>
            {
                state.outdoorSunTolerance = Tune("Sun tolerance", "How far the probes' blend of the sun may be off (0 shade, 1 full sun), over a body's width",
                    state.outdoorSunTolerance, .05f, .6f);
                state.outdoorSkyTolerance = Tune("Sky tolerance", "The same for the share of the sky seen (under a canopy, between buildings)",
                    state.outdoorSkyTolerance, .05f, .5f);
            }, "When the light at a player's place counts as wrong");
            UiSection.Draw("4 Rounds", () =>
            {
                state.outdoorMaxRounds = Tune("Max rounds", "The rounds stop earlier at the goal", state.outdoorMaxRounds, 1, 60);
                state.outdoorRoundSpacing = Tune("New pairs at least, m",
                    "A pair of a round stands at least this far from the pairs of the rounds before, so a small shadow gets no pile of pairs. 0: no limit",
                    state.outdoorRoundSpacing, 0f, 4f);
            }, "Each round puts a pair of probes at the worst wrong places");
            UiSection.Draw("5 Shadow edges", () =>
            {
                state.outdoorSunGapRounds = Tune("Passes", "0: none", state.outdoorSunGapRounds, 0, 6);
                state.outdoorSunGapSpacing = Tune("Crossings at least, m", "A crossing this close to one that got a pair gets none. 0: no limit",
                    state.outdoorSunGapSpacing, 0f, 3f);
            }, "Passes put a pair where an edge between two probes crosses the sun's shadow");
            UiSection.Draw("6 Clean-up", () =>
            {
                state.outdoorPrune = UiFields.Check("Remove unneeded", "Off: every probe the rounds added stays", state.outdoorPrune);
                using (new EditorGUI.DisabledScope(!state.outdoorPrune))
                    state.outdoorPruneWorsen = Tune("Removal tolerance", "A probe goes when no place gets wrong and no wrong place worse by more than this",
                        state.outdoorPruneWorsen, 0f, .5f);
            }, "Probes no place needs are taken out");
            UiSection.Draw("7 Merge", () =>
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
