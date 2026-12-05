// LightProbesLayout.cs — the Light Probes tab's frame: the steps in a column on the left, each with its state and the action
// that belongs to it, and the chosen step on the right; the Rooms and Open Space steps with a few plain settings and the rest
// under Fine-tuning.

using System;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.UnityMeshLab
{
    public sealed partial class LightProbesTool
    {
        // The steps in the order the work goes (the enum's values are saved: Open Space was added last).
        static readonly Step[] StepOrder = { Step.Areas, Step.Calculate, Step.OpenSpace, Step.Draft, Step.Bake, Step.Groups };

        // Below this width of the tab the steps go back to a row of tabs over the step.
        const float SidebarMinWidth = 760f;
        const float SidebarWidth = 230f;

        enum OutdoorScope { Streets, OutsideRooms, Selection }

        // The open space's density, from fewer probes to sharper small shadows: the share of places allowed to fail and how close
        // new pairs may stand.
        static readonly string[] DensityNames = { "Sparse", "Balanced", "Dense", "Maximum" };
        static readonly (float target, float rounds, float crossings)[] Densities =
        {
            (15f, 2f, 1.5f),
            (8f, 1.5f, .75f),
            (4f, 1f, .5f),
            (2f, .75f, .5f),
        };

        static GUIStyle stepStyle, stepSelectedStyle;
        static GUIStyle StepStyle => stepStyle ??= new GUIStyle(GUI.skin.button)
            { alignment = TextAnchor.MiddleLeft, richText = true, wordWrap = true, padding = new RectOffset(10, 6, 6, 6), fixedHeight = 0f };
        static GUIStyle StepSelectedStyle => stepSelectedStyle ??= new GUIStyle(StepStyle) { normal = { textColor = Color.white } };

        // ── The frame ──

        void DrawStepFrame(bool running)
        {
            if (EditorGUIUtility.currentViewWidth < SidebarMinWidth)
            {
                DrawSteps();
                scroll = EditorGUILayout.BeginScrollView(scroll);
                DrawStepContent(running);
                EditorGUILayout.EndScrollView();
                return;
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUILayout.VerticalScope(GUILayout.Width(SidebarWidth)))
                    DrawStepList(running);
                GUILayout.Space(6f);
                using (new EditorGUILayout.VerticalScope())
                {
                    scroll = EditorGUILayout.BeginScrollView(scroll);
                    DrawStepContent(running);
                    EditorGUILayout.EndScrollView();
                }
            }
        }

        void DrawStepContent(bool running)
        {
            switch ((Step)state.step)
            {
                case Step.Areas:
                    DrawAreas(running);
                    break;
                case Step.OpenSpace:
                    DrawOpenSpaceStep(running);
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
                    DrawRoomsStep(running);
                    break;
            }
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
                    int areaCount = Areas().areas.Count(area => area.enabled);
                    return areaCount > 0 ? MeshValidation.Plural(areaCount, "area", "areas") : "none: the whole scene";
                case Step.Calculate:
                    string rooms = $"{TickedRooms()} ticked";
                    return result != null && result.Outdoor == null ? $"{rooms}, result {result.Accepted.Count()}" : rooms;
                case Step.OpenSpace:
                    string scope = ScopeName(EffectiveScope());
                    return result != null && result.Outdoor != null ? $"{scope}, result {result.Accepted.Count()}" : scope;
                case Step.Draft:
                    return draft != null && draft.probes.Count > 0 ? MeshValidation.Plural(draft.probes.Count, "probe", "probes") : "empty";
                case Step.Bake:
                    return dark != null ? $"{dark.Count} dark" : "check a bake";
                default:
                    return groupInfos != null && groupsScene == SceneManager.GetActiveScene() ? MeshValidation.Plural(groupInfos.Count, "group", "groups") : "the scene's groups";
            }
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

        void DrawStepList(bool running)
        {
            var background = GUI.backgroundColor;
            foreach (var step in StepOrder)
            {
                bool isCurrent = (Step)state.step == step;
                if (step == Step.Groups)
                    GUILayout.Space(8f);
                GUI.backgroundColor = isCurrent ? CalculateColor : background;
                var content = new GUIContent($"<b>{StepTitle(step)}</b>\n<size=10>{StepState(step)}</size>", StepHelp(step));
                if (GUILayout.Button(content, isCurrent ? StepSelectedStyle : StepStyle, GUILayout.ExpandWidth(true)))
                    SelectStep(step);
                GUI.backgroundColor = background;
                // The step's action, right under it.
                if (step == Step.Calculate)
                    using (new EditorGUI.DisabledScope(running || TickedRooms() == 0))
                        if (GUILayout.Button(new GUIContent("Calculate Rooms", "Calculate the probes of the ticked rooms. The scene is not changed."), EditorStyles.miniButton))
                        {
                            SelectStep(Step.Calculate);
                            Later(StartRun);
                        }
                if (step == Step.OpenSpace)
                    using (new EditorGUI.DisabledScope(running))
                        if (GUILayout.Button(new GUIContent("Calculate Open Space", $"Calculate the probes of the open space: {ScopeName(EffectiveScope())}. The scene is not changed."),
                                EditorStyles.miniButton))
                        {
                            SelectStep(Step.OpenSpace);
                            Later(StartOutdoorRun);
                        }
                GUILayout.Space(2f);
            }
        }

        int TickedRooms() => zones != null && zonesScene == SceneManager.GetActiveScene() ? state.zones.Count(zones.ContainsKey) : state.zones.Count;

        // A step's name and what it does, over its content.
        static void StepHeader(string title, string summary)
        {
            EditorGUILayout.LabelField(title, EditorStyles.largeLabel);
            EditorGUILayout.LabelField(summary, EditorStyles.wordWrappedMiniLabel);
            EditorGUILayout.Space(4f);
        }

        static bool BigAction(string label, string tooltip, bool enabled)
        {
            var background = GUI.backgroundColor;
            using (new EditorGUI.DisabledScope(!enabled))
            {
                GUI.backgroundColor = CalculateColor;
                bool pressed = GUILayout.Button(new GUIContent(label, tooltip), BigButton);
                GUI.backgroundColor = background;
                return pressed;
            }
        }

        // ── Rooms ──

        void DrawRoomsStep(bool running)
        {
            StepHeader("Rooms", "Probes inside the buildings. Each ticked room's free space is found, probes go to its openings, corners and furniture, and "
                + "the ones the others predict are taken out. Rooms too large for one grid are calculated one at a time and put together.");
            int ticked = TickedRooms();
            if (BigAction(ticked == 0 ? "Calculate Rooms (tick rooms below)" : $"Calculate {MeshValidation.Plural(ticked, "Room", "Rooms")}",
                    "Calculate the probes of the ticked rooms. The scene is not changed.", !running && ticked > 0))
                Later(StartRun);
            if (result != null && result.Outdoor == null && !running)
                DrawResultPanel();

            EditorGUILayout.Space(6f);
            DrawPlayerSettings();
            DrawRoomTuning();
            EditorGUILayout.Space(6f);
            DrawZones();
        }

        void DrawPlayerSettings()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label(new GUIContent("Player", "Decides where the player can get and stand: prone gets into the most places"), GUILayout.Width(60f));
                state.pose = EditorGUILayout.Popup(state.pose, PoseNames, GUILayout.Width(200f));
                if ((Pose)state.pose == Pose.Custom)
                {
                    state.radius = TuneFloat("radius, m", "The player's radius", state.radius, .1f, .6f);
                    state.height = TuneFloat("height, m", "The player's height", Mathf.Max(state.height, state.radius * 2f), state.radius * 2f, 2.2f);
                }
                GUILayout.Space(16f);
                state.glassIsolates = GUILayout.Toggle(state.glassIsolates, new GUIContent(" Glass blocks light",
                    "On: glass is a wall for light (tinted, frosted glass); a glazed window gets no probes on its outer face. Off: clear glass, the light on "
                    + "both sides is one (a reception window, a glazed partition)."));
                GUILayout.FlexibleSpace();
            }
        }

        void DrawRoomTuning()
        {
            var fresh = new State();
            bool isDefault = Mathf.Approximately(state.cellSize, fresh.cellSize) && Mathf.Approximately(state.margin, fresh.margin)
                && Mathf.Approximately(state.proxyMaxSize, fresh.proxyMaxSize) && Mathf.Approximately(state.minSpacing, fresh.minSpacing)
                && Mathf.Approximately(state.redundancyError, fresh.redundancyError);
            if (!TuningFoldout(ref state.showRoomTuning, isDefault, () =>
                {
                    state.cellSize = fresh.cellSize; state.margin = fresh.margin; state.proxyMaxSize = fresh.proxyMaxSize;
                    state.minSpacing = fresh.minSpacing; state.redundancyError = fresh.redundancyError;
                }))
                return;
            TuneRow("Space", "How the rooms' free space is found", () =>
            {
                state.cellSize = TuneFloat("Voxel size, m", "Precision of the space calculation. Half the size is about eight times slower.", state.cellSize, .025f, .2f);
                state.margin = TuneFloat("Look around rooms, m", "How much of the neighbouring rooms is taken in, to check that light does not leak through walls",
                    state.margin, 0f, 4f);
            });
            TuneRow("Objects", "Furniture and props", () =>
                state.proxyMaxSize = TuneFloat("As boxes up to, m", "Objects no larger than this on every axis count as solid boxes. 0: off", state.proxyMaxSize, 0f, 1.5f));
            TuneRow("Thinning", "Which probes are taken out as redundant", () =>
            {
                state.minSpacing = TuneFloat("Min probe distance, m", "Probes of one room in line of sight closer than this are redundant", state.minSpacing, .1f, 1.5f);
                state.redundancyError = TuneFloat("Redundancy tolerance",
                    "A probe goes when the others predict its openness this well and neither coverage nor isolation gets worse. 0: none goes",
                    state.redundancyError, 0f, .5f);
            });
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

        void DrawOpenSpaceStep(bool running)
        {
            StepHeader("Open Space", "Probes on the open ground outside the rooms. A sparse start, then pairs (one low over the ground, one at head height) "
                + "where the light the player would see is wrong, then the probes no place needs are taken out.");

            // Where: an explicit choice, so a forgotten selection does not narrow the run.
            bool hasStreets = AreaScope().HasStreets;
            int selectedCount = SelectedInScene();
            var current = EffectiveScope();
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label("Ground", GUILayout.Width(60f));
                ScopeButton(OutdoorScope.Streets, $"Streets ({Areas().areas.Count(area => area.enabled && area.kind == ProbeAreaKind.Street)})",
                    "The Street areas of step 1", hasStreets, current, EditorStyles.miniButtonLeft);
                ScopeButton(OutdoorScope.OutsideRooms, "Everything outside rooms", "Every collider the player stands on outside the rooms", true, current,
                    EditorStyles.miniButtonMid);
                ScopeButton(OutdoorScope.Selection, $"Selected objects ({selectedCount})", "Only the objects selected in the Hierarchy and the ground under them",
                    selectedCount > 0, current, EditorStyles.miniButtonRight);
                GUILayout.FlexibleSpace();
            }
            if (!hasStreets)
                EditorGUILayout.LabelField("No Street area in step 1: the whole open ground outside the rooms is calculated.", EditorStyles.wordWrappedMiniLabel);

            // How many: a preset over the settings that decide the number of probes.
            int density = Array.FindIndex(Densities, d => Mathf.Approximately(d.target, state.outdoorTarget)
                && Mathf.Approximately(d.rounds, state.outdoorRoundSpacing) && Mathf.Approximately(d.crossings, state.outdoorSunGapSpacing));
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label(new GUIContent("Density", "Sparse: fewer probes, small shadows (a car, a skip) blur on whoever walks by. Dense: more probes, "
                    + "sharper small shadows. Sets the places allowed to fail and how close new pairs may stand (Fine-tuning)"), GUILayout.Width(60f));
                int picked = GUILayout.Toolbar(density, DensityNames, GUILayout.Width(360f));
                if (picked != density && picked >= 0)
                {
                    (state.outdoorTarget, state.outdoorRoundSpacing, state.outdoorSunGapSpacing) = Densities[picked];
                }
                GUILayout.Label(density < 0 ? "Custom (see Fine-tuning)" : $"up to {state.outdoorTarget:0.#} % of the player's places may get the light wrong",
                    EditorStyles.miniLabel);
                GUILayout.FlexibleSpace();
            }

            EditorGUILayout.Space(4f);
            if (BigAction($"Calculate Open Space: {ScopeName(current)}", "The scene is not changed. Take Result in Draft brings the probes into the draft.", !running))
                Later(StartOutdoorRun);
            if (result != null && result.Outdoor != null && !running)
                DrawResultPanel();
            EditorGUILayout.Space(6f);
            DrawOutdoorTuning();
        }

        void ScopeButton(OutdoorScope scope, string label, string tooltip, bool enabled, OutdoorScope current, GUIStyle style)
        {
            using (new EditorGUI.DisabledScope(!enabled))
            {
                // Any click keeps the choice, the one shown by default too: adding a street later does not change it.
                bool shown = current == scope;
                if (GUILayout.Toggle(shown, new GUIContent(label, tooltip), style, GUILayout.MinWidth(150f)) != shown)
                    state.outdoorScope = (int)scope;
            }
        }

        void DrawOutdoorTuning()
        {
            var fresh = new State();
            bool isDefault = Mathf.Approximately(state.outdoorSpacing, fresh.outdoorSpacing) && Mathf.Approximately(state.outdoorTarget, fresh.outdoorTarget)
                && state.outdoorBudget == fresh.outdoorBudget && state.outdoorRefine == fresh.outdoorRefine && state.OutdoorIsDefault();
            if (!TuningFoldout(ref state.showOutdoorTuning, isDefault, () =>
                {
                    state.outdoorSpacing = fresh.outdoorSpacing; state.outdoorTarget = fresh.outdoorTarget; state.outdoorBudget = fresh.outdoorBudget;
                    state.outdoorRefine = fresh.outdoorRefine; state.outdoorSunTolerance = fresh.outdoorSunTolerance;
                    state.outdoorSkyTolerance = fresh.outdoorSkyTolerance; state.outdoorRoundSpacing = fresh.outdoorRoundSpacing;
                    state.outdoorMaxRounds = fresh.outdoorMaxRounds; state.outdoorSunGapRounds = fresh.outdoorSunGapRounds;
                    state.outdoorSunGapSpacing = fresh.outdoorSunGapSpacing; state.outdoorPrune = fresh.outdoorPrune; state.outdoorPruneWorsen = fresh.outdoorPruneWorsen;
                    state.outdoorMerge = fresh.outdoorMerge;
                }))
                return;
            TuneRow("1 Start", "The sparse start: probes where the light changes and over the rest of the ground", () =>
            {
                state.outdoorSpacing = TuneFloat("Grid step, m", "No two probes of the open ground further apart than this", state.outdoorSpacing, 4f, 32f);
                state.outdoorRefine = TuneToggle("Extra where light changes",
                    "Probes about 6 m apart on both sides of the edge of what is overhead (a canopy, an arcade, a bridge) and by the ways into rooms", state.outdoorRefine);
            });
            TuneRow("2 Goal", "When the rounds stop", () =>
            {
                state.outdoorTarget = TuneFloat("Allowed wrong places, %", "The rounds stop when no more than this share of the player's places gets the light wrong",
                    state.outdoorTarget, 1f, 40f);
                state.outdoorBudget = TuneInt("Probe limit (0: none)", "No round adds past this; the passes across the sun's shadow are off with a limit",
                    state.outdoorBudget, 0, 100000);
            });
            TuneRow("3 Wrong place", "When the light at a player's place counts as wrong", () =>
            {
                state.outdoorSunTolerance = TuneFloat("Sun tolerance", "How far the probes' blend of the sun may be off (0 shade, 1 full sun), over a body's width",
                    state.outdoorSunTolerance, .05f, .6f);
                state.outdoorSkyTolerance = TuneFloat("Sky tolerance", "The same for the share of the sky seen (under a canopy, between buildings)",
                    state.outdoorSkyTolerance, .05f, .5f);
            });
            TuneRow("4 Rounds", "Each round puts a pair of probes at the worst wrong places", () =>
            {
                state.outdoorMaxRounds = TuneInt("Max rounds", "The rounds stop earlier at the goal", state.outdoorMaxRounds, 1, 60);
                state.outdoorRoundSpacing = TuneFloat("New pairs at least, m",
                    "A pair of a round stands at least this far from the pairs of the rounds before, so a small shadow gets no pile of pairs. 0: no limit",
                    state.outdoorRoundSpacing, 0f, 4f);
            });
            TuneRow("5 Shadow edges", "Passes put a pair where an edge between two probes crosses the sun's shadow", () =>
            {
                state.outdoorSunGapRounds = TuneInt("Passes", "0: none", state.outdoorSunGapRounds, 0, 6);
                state.outdoorSunGapSpacing = TuneFloat("Crossings at least, m", "A crossing this close to one that got a pair gets none. 0: no limit",
                    state.outdoorSunGapSpacing, 0f, 3f);
            });
            TuneRow("6 Clean-up", "Probes no place needs are taken out", () =>
            {
                state.outdoorPrune = TuneToggle("Remove unneeded", "Off: every probe the rounds added stays", state.outdoorPrune);
                using (new EditorGUI.DisabledScope(!state.outdoorPrune))
                    state.outdoorPruneWorsen = TuneFloat("Removal tolerance", "A probe goes when no place gets wrong and no wrong place worse by more than this",
                        state.outdoorPruneWorsen, 0f, .5f);
            });
            TuneRow("7 Merge", "Probes put for different places that ended up close become one between them, when no place gets wrong for it", () =>
                state.outdoorMerge = TuneFloat("Merge closer than, m", "Two probes (or pairs) closer than this across become one at their middle when no "
                    + "place gets wrong and no wrong place worse by more than the removal tolerance. 0: off", state.outdoorMerge, 0f, 2f));
        }

        // ── Fine-tuning ──

        // The fold over the detail settings, with Defaults when they differ. Whether it is open.
        static bool TuningFoldout(ref bool open, bool isDefault, Action reset)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                open = EditorGUILayout.Foldout(open, isDefault ? "Fine-tuning" : "Fine-tuning (changed)", true);
                GUILayout.FlexibleSpace();
                using (new EditorGUI.DisabledScope(isDefault))
                    if (GUILayout.Button("Defaults", EditorStyles.miniButton, GUILayout.Width(70f)))
                        reset();
            }
            return open;
        }

        static void TuneRow(string title, string tooltip, Action fields)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Space(16f);
                GUILayout.Label(new GUIContent(title, tooltip), EditorStyles.miniBoldLabel, GUILayout.Width(100f));
                fields();
                GUILayout.FlexibleSpace();
            }
        }

        static float TuneFloat(string label, string tooltip, float value, float min, float max)
        {
            GUILayout.Label(new GUIContent(label, tooltip), GUILayout.Width(150f));
            float changed = EditorGUILayout.FloatField(value, GUILayout.Width(56f));
            GUILayout.Space(14f);
            return Mathf.Clamp(changed, min, max);
        }

        static int TuneInt(string label, string tooltip, int value, int min, int max)
        {
            GUILayout.Label(new GUIContent(label, tooltip), GUILayout.Width(150f));
            int changed = EditorGUILayout.IntField(value, GUILayout.Width(56f));
            GUILayout.Space(14f);
            return Mathf.Clamp(changed, min, max);
        }

        static bool TuneToggle(string label, string tooltip, bool value)
        {
            GUILayout.Label(new GUIContent(label, tooltip), GUILayout.Width(150f));
            bool changed = EditorGUILayout.Toggle(value, GUILayout.Width(56f));
            GUILayout.Space(14f);
            return changed;
        }
    }
}
