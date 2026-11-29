// LightProbesTool.cs — the Light Probes tab: light probe placement for the interiors of the open scene. The rooms (zones
// by the project's scene rules) are ticked in a list, Calculate starts a ProbeRun and the tab advances it from the editor's
// update, so the editor stays usable and Cancel works. The result is shown in the Scene view: the probes coloured by what
// they are for, the links light is blended along, the hand-placed probes for comparison and the places that need a look,
// each with a button that frames it. The calculation changes nothing in the scene; the draft half (LightProbesTool.Draft.cs)
// takes the result, lets it be edited and writes it to a LightProbeGroup.

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.UnityMeshLab
{
    [MeshLabTool("light_probes", MeshLabLibraries.Geometry)]
    public sealed partial class LightProbesTool : IUvTool, IUvToolFullWindow, IUvToolWindowPreferences
    {
        enum Pose { Prone, Crouch, Stand, Custom }

        static readonly GUIContent[] PoseNames =
        {
            new GUIContent("Prone (r 0.2, h 0.5)"), new GUIContent("Crouch (r 0.45, h 1.36)"), new GUIContent("Stand (r 0.45, h 1.7)"), new GUIContent("Custom"),
        };

        static readonly string[] RoleNames =
        {
            "At openings (both sides of a door)", "Wall corners and protrusions", "Over and by furniture", "Added by the checks (coverage, isolation)", "Placed by hand",
        };
        static readonly string[] RoleShort = { "openings", "corners", "furniture", "added", "by hand" };
        static readonly Color[] RoleColors = { new Color(.25f, .9f, .35f), new Color(1f, .6f, .1f), new Color(.35f, .75f, 1f), Color.white, new Color(1f, .35f, 1f) };

        const string PreferencesSection = "LightProbes";
        const float RowHeight = 20f, ZoneListMaxHeight = 220f;

        // What the tab remembers between sessions, per project.
        [Serializable]
        sealed class State
        {
            public List<string> zones = new List<string>();
            public int pose;
            public float radius = .25f, height = .5f;
            public float cellSize = .05f, margin = 1.5f, proxyMaxSize = .5f;
            public float minSpacing = new ProbeCandidateSettings().MinSpacing;
            public float redundancyError = new ProbeLayoutSettings().RedundancyError;
            public bool showInScene = true, showLinks = true, compareReference;
            public bool onlyReferenceZones, showSettings, showDraft;
            public string zoneFilter = "";

            public bool IsDefault()
            {
                var fresh = new State();
                return pose == fresh.pose && Mathf.Approximately(cellSize, fresh.cellSize) && Mathf.Approximately(margin, fresh.margin)
                    && Mathf.Approximately(proxyMaxSize, fresh.proxyMaxSize) && Mathf.Approximately(minSpacing, fresh.minSpacing)
                    && Mathf.Approximately(redundancyError, fresh.redundancyError);
            }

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
                return new ProbeRunSettings { Space = space, Margin = margin, ProxyMaxSize = proxyMaxSize, MinSpacing = minSpacing, RedundancyError = redundancyError };
            }
        }

        readonly State state = MeshLabWindowPreferences.Load<State>(PreferencesSection);
        readonly Dictionary<string, int> cursor = new Dictionary<string, int>(StringComparer.Ordinal);
        Dictionary<string, Bounds> zones;
        Dictionary<string, int> zoneReference;
        Scene zonesScene;
        ProbeRun run;
        ProbeRunResult result;
        // The scene the run was started in: a result is shown only there (two unsaved scenes share an empty path).
        Scene runScene;
        bool active;
        List<ProbeRoomProblems> problems;
        List<(string room, string note)> roomNotes;
        int[] roleCounts;
        string status = "";
        bool statusIsError, showProblems, showNotes;
        int selected = -1;
        double lastRepaint;
        Vector2 scroll, zoneScroll;

        public string ToolName => "Light Probes";
        public string ToolId => "light_probes";
        public int ToolOrder => 60;
        public Action RequestRepaint { get; set; }

        public void OnActivate(UvToolContext ctx, UvCanvasView canvas)
        {
            active = true;
            EditorApplication.hierarchyChanged += ForgetZones;
            MeshLabProjectSettings.Changed += ForgetZones;
            ForgetZones();
            ActivateDraft();
        }

        // A run does not outlive the tab: it holds script reloads off and nothing would show its progress.
        public void OnDeactivate()
        {
            active = false;
            EditorApplication.hierarchyChanged -= ForgetZones;
            MeshLabProjectSettings.Changed -= ForgetZones;
            if (run != null)
            {
                run.Cancel();
                EndRun();
            }
            DeactivateDraft();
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
            zones = null;
            zoneReference = null;
            RequestRepaint?.Invoke();
        }

        static ProbeSceneRules Rules => MeshLabProjectSettings.Instance.probeScene ?? new ProbeSceneRules();

        // The editor's update and delayed calls are static: the tab joins and leaves them here.
        static void Updates(EditorApplication.CallbackFunction step, bool on)
        {
            if (on) EditorApplication.update += step;
            else EditorApplication.update -= step;
        }

        // A run starts after the GUI event that asked for it, outside its layout.
        static void Later(EditorApplication.CallbackFunction action) => EditorApplication.delayCall += action;

        // ── The run ──

        void StartRun()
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
            var scene = SceneManager.GetActiveScene();
            var names = state.zones.Where(Zones().ContainsKey).OrderBy(name => name, StringComparer.Ordinal).ToList();
            if (names.Count == 0)
            {
                SetStatus("None of the ticked rooms is in the open scene.", true);
                return;
            }
            SetResult(null);
            SetStatus("", false);
            runScene = scene;
            run = new ProbeRun(scene, Rules, state.RunSettings(), names, Lightmapping.Tetrahedralize);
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
            SetResult(ended.Result);
            if (ended.Error != null)
                SetStatus("Error: " + ended.Error, true);
            else if (result == null)
                SetStatus(ended.Cancelled ? "Cancelled." : "The run gave no result.", false);
            else
            {
                string cut = result.Interrupted ? (ended.Cancelled ? " Cancelled part-way: " : " Stopped part-way: ") + "what was put together so far is shown." : "";
                SetStatus($"{MeshValidation.Plural(result.Accepted.Count(), "probe", "probes")} in {ended.Seconds:0.0} s.{cut}", false);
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
            selected = -1;
            cursor.Clear();
            problems = value != null ? ProbeResultSummary.Problems(value.Layout.Points, new ProbeLayoutSettings().LeakThreshold) : null;
            roomNotes = value != null ? ProbeResultSummary.RoomNotes(value) : null;
            roleCounts = value != null ? ProbeResultSummary.CountByRole(value.Candidates) : null;
        }

        Dictionary<string, Bounds> Zones()
        {
            var scene = SceneManager.GetActiveScene();
            // The list belongs to the scene it was read from, like a result.
            if (zones != null && zonesScene == scene)
                return zones;
            // Another scene's list is not kept when this one's cannot be read.
            zones = null;
            var rules = Rules;
            var found = ProbeSceneCapture.Zones(scene, rules);
            var reference = ProbeSceneCapture.ReferencePoints(scene, rules);
            zoneReference = found.ToDictionary(pair => pair.Key, pair => reference.Count(pair.Value.Contains));
            zonesScene = scene;
            zones = found;
            return zones;
        }

        // ── The tab ──

        public void OnDrawWindowContent()
        {
            // A result belongs to the scene it was calculated in.
            if (result != null && runScene != SceneManager.GetActiveScene())
            {
                SetResult(null);
                SetStatus("The scene changed: the result was dropped.", false);
            }
            // So does the draft: the one of the scene that is open now.
            if (active)
                ReplaceDraft(SceneManager.GetActiveScene().path);
            bool running = run != null;
            DrawToolbar(running);
            DrawStatus(running);
            scroll = EditorGUILayout.BeginScrollView(scroll);
            EditorGUILayout.LabelField("Tick the rooms and press Calculate. Rooms too large for one grid are calculated one at a time and put together. The scene is changed only when the draft is written.",
                EditorStyles.wordWrappedMiniLabel);
            DrawZones();
            if (result != null && !running)
                DrawResultPanel();
            DrawDraftPanel(running);
            DrawSettings();
            EditorGUILayout.EndScrollView();
        }

        void DrawToolbar(bool running)
        {
            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                using (new EditorGUI.DisabledScope(running || state.zones.Count == 0))
                {
                    if (GUILayout.Button(new GUIContent("Calculate", "Calculate the ticked rooms. The scene is not changed."), EditorStyles.toolbarButton))
                        Later(StartRun);
                }
                using (new EditorGUI.DisabledScope(!running))
                {
                    if (GUILayout.Button(new GUIContent("Cancel", "Stop the calculation."), EditorStyles.toolbarButton))
                        run.Cancel();
                }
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
        }

        // One line: the run's progress, else the last result or error.
        void DrawStatus(bool running)
        {
            if (running)
            {
                string room = string.IsNullOrEmpty(run.Room) ? "" : " " + run.Room;
                string stage = string.IsNullOrEmpty(run.Stage) ? "preparing" : run.Stage;
                EditorGUILayout.HelpBox($"Calculating{room}: {stage}, {run.Seconds:0} s. The editor is not blocked; Cancel stops it.", MessageType.None);
            }
            else if (!string.IsNullOrEmpty(status))
                EditorGUILayout.HelpBox(status, statusIsError ? MessageType.Error : MessageType.None);
        }

        void DrawZones()
        {
            var all = Zones();
            var rules = Rules;
            EditorGUILayout.LabelField($"Rooms (objects named {rules.zonePrefix}*): {state.zones.Count} ticked", EditorStyles.boldLabel);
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

            // As many columns as the width takes, each as wide as the longest name, filled top to bottom: sorted names read down.
            var shown = Shown(all);
            var labels = shown.Select(zone => zoneReference[zone] > 0
                ? new GUIContent($"{zone} ({zoneReference[zone]})", $"{zone}: {zoneReference[zone]} hand-placed probes") : new GUIContent(zone, zone)).ToList();
            float longest = labels.Count == 0 ? 100f : labels.Max(label => EditorStyles.label.CalcSize(label).x) + 28f;
            float available = EditorGUIUtility.currentViewWidth - 26f;
            int columns = Mathf.Clamp(Mathf.FloorToInt(available / longest), 1, Mathf.Max(1, shown.Count));
            float columnWidth = available / columns;
            int rows = Mathf.Max(1, Mathf.CeilToInt(shown.Count / (float)columns));
            zoneScroll = EditorGUILayout.BeginScrollView(zoneScroll, GUILayout.Height(Mathf.Min(RowHeight * rows + 6f, ZoneListMaxHeight)));
            using (new EditorGUILayout.HorizontalScope())
            {
                for (int column = 0; column < columns; column++)
                {
                    using (new EditorGUILayout.VerticalScope(GUILayout.Width(columnWidth)))
                    {
                        for (int row = 0; row < rows && column * rows + row < shown.Count; row++)
                        {
                            int i = column * rows + row;
                            bool ticked = state.zones.Contains(shown[i]);
                            if (EditorGUILayout.ToggleLeft(labels[i], ticked, GUILayout.Width(columnWidth - 4f)) == ticked)
                                continue;
                            if (ticked) state.zones.Remove(shown[i]);
                            else state.zones.Add(shown[i]);
                        }
                    }
                }
            }
            EditorGUILayout.EndScrollView();
        }

        List<string> Shown(Dictionary<string, Bounds> all) => all.Keys
            .Where(name => string.IsNullOrEmpty(state.zoneFilter) || name.IndexOf(state.zoneFilter, StringComparison.OrdinalIgnoreCase) >= 0)
            .Where(name => !state.onlyReferenceZones || zoneReference[name] > 0)
            .OrderBy(name => name, StringComparer.Ordinal).ToList();

        void DrawSettings()
        {
            EditorGUILayout.Space(6f);
            state.showSettings = EditorGUILayout.Foldout(state.showSettings,
                state.IsDefault() ? "Calculation settings: defaults (rarely need a change)" : "Calculation settings: CHANGED (Defaults inside)", true);
            if (!state.showSettings)
                return;
            float labelWidth = EditorGUIUtility.labelWidth;
            EditorGUIUtility.labelWidth = Mathf.Clamp(EditorGUIUtility.currentViewWidth * .35f, 150f, 260f);
            EditorGUI.indentLevel++;
            state.pose = EditorGUILayout.Popup(new GUIContent("Player pose", "Decides where the player can get and stand: prone gets into the most places"), state.pose, PoseNames);
            if ((Pose)state.pose == Pose.Custom)
            {
                EditorGUI.indentLevel++;
                state.radius = EditorGUILayout.Slider("Radius, m", state.radius, .1f, .6f);
                state.height = EditorGUILayout.Slider("Height, m", Mathf.Max(state.height, state.radius * 2f), state.radius * 2f, 2.2f);
                EditorGUI.indentLevel--;
            }
            state.proxyMaxSize = EditorGUILayout.Slider(new GUIContent("Small objects as boxes, up to m",
                "Furniture no larger than this on every axis counts as a solid box. 0 turns it off."), state.proxyMaxSize, 0f, 1.5f);
            state.minSpacing = EditorGUILayout.Slider(new GUIContent("Min probe distance, m", "Probes of one room in line of sight closer than this are redundant"),
                state.minSpacing, .1f, 1.5f);
            state.redundancyError = EditorGUILayout.Slider(new GUIContent("Redundancy threshold",
                "A probe is removed when the others predict its openness with this RMS error and neither coverage nor isolation gets worse. 0 removes none."),
                state.redundancyError, 0f, .5f);
            state.cellSize = EditorGUILayout.Slider(new GUIContent("Voxel size, m", "Precision of the space calculation. Half the size is about eight times slower."),
                state.cellSize, .025f, .2f);
            state.margin = EditorGUILayout.Slider(new GUIContent("Margin around rooms, m",
                "How much of the neighbouring rooms is taken in: their probes are needed to check that light does not leak through walls"), state.margin, 0f, 4f);
            EditorGUI.indentLevel--;
            EditorGUIUtility.labelWidth = labelWidth;
            using (new EditorGUI.DisabledScope(state.IsDefault()))
            {
                if (GUILayout.Button("Defaults", EditorStyles.miniButton, GUILayout.Width(100)))
                    state.ResetSettings();
            }
        }

        // ── The result ──

        void DrawResultPanel()
        {
            EditorGUILayout.Space(6f);
            // Count and colours in one line; a role's full name is its tooltip.
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label($"Result: {MeshValidation.Plural(roleCounts.Sum(), "probe", "probes")}", EditorStyles.boldLabel, GUILayout.ExpandWidth(false));
                GUILayout.Space(8f);
                for (int role = 0; role < (int)ProbeRole.Manual; role++)
                {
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

            DrawProblems();
            DrawNotes();
            if (selected >= 0 && selected < result.Candidates.Count)
            {
                var probe = result.Candidates[selected];
                EditorGUILayout.HelpBox($"Selected probe: {RoleNames[(int)ProbeResultSummary.RoleOf(probe.purpose)].ToLowerInvariant()}.\n{probe.reason}\nCheck: {probe.check}",
                    MessageType.None);
            }
        }

        // Problem places by room, folded by default: a line per room and one button that walks the camera through its places.
        void DrawProblems()
        {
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
        void StepRow(string key, string text, IReadOnlyList<Vector3> places)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.LabelField(new GUIContent(text, text), EditorStyles.miniLabel);
                cursor.TryGetValue(key, out int at);
                if (GUILayout.Button(new GUIContent("Show ›", places.Count > 1 ? $"Next place: {at % places.Count + 1} of {places.Count}" : "Frame it in the Scene view"),
                        EditorStyles.miniButton, GUILayout.Width(64)))
                {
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
            if (ShowsDraft)
            {
                DrawDraftScene(sv);
                return;
            }
            if (result == null)
                return;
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
                if (candidate.status != ProbeCandidateStatus.Accepted)
                    continue;
                Handles.color = RoleColors[(int)ProbeResultSummary.RoleOf(candidate.purpose)];
                float size = HandleUtility.GetHandleSize(candidate.position) * .12f;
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
            DrawProblemPoints();
            if (selected >= 0 && selected < candidates.Count)
            {
                var probe = candidates[selected];
                Handles.color = Color.white;
                Handles.DrawWireDisc(probe.position, Vector3.up, .15f, 2f);
                Handles.Label(probe.position + Vector3.up * .2f, $"{RoleNames[(int)ProbeResultSummary.RoleOf(probe.purpose)]}\n{probe.reason}", EditorStyles.helpBox);
            }
        }

        // Only the problem points: outside the probes (orange) and above the behind-the-wall threshold (red).
        void DrawProblemPoints()
        {
            float threshold = new ProbeLayoutSettings().LeakThreshold;
            foreach (var point in result.Layout.Points)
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
    }
}
