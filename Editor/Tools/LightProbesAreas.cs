// LightProbesAreas.cs — the Light Probes tab's steps, its areas and its panel in the Scene view. An area is a part of the
// open scene picked by hand: a street the open space is calculated over, a group of rooms, or what is left out (ProbeAreaSet,
// kept per scene under Library/). The steps put the tab's work in order: areas, calculation, draft, after a bake.

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.IMGUI.Controls;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.UnityMeshLab
{
    public sealed partial class LightProbesTool
    {
        enum Step { Areas, Calculate, Draft, Bake, Groups }

        static readonly string[] KindNames = { "Street", "Rooms", "Exclude" };
        static readonly string[] KindHelp =
        {
            "Open ground: Open Space takes its colliders, and a zone under it is no room",
            "Rooms: an object holding zones names them as one group; an object holding none is a room itself",
            "Left out: its objects are not read, and the open space puts no probe in its boxes",
        };
        static readonly Color[] KindColors = { new Color(.95f, .85f, .25f), new Color(.35f, .75f, 1f), new Color(1f, .35f, .35f) };

        ProbeAreaSet areas;
        // The scene the areas belong to: an untitled scene keeps its areas when it is first saved under a path.
        Scene areasScene;
        // A box moved or sized by its handles since the mouse went down: written when the drag ends.
        bool boxDragged;
        ProbeAreaScope areaScope;
        int areaScopeVersion = -1;
        // The box being edited in the Scene view: its area and its index there, -1 for none.
        int editArea = -1, editBox = -1;
        readonly HashSet<int> unfoldedAreas = new HashSet<int>();
        readonly BoxBoundsHandle boxHandle = new BoxBoundsHandle();
        // The overlay's walk through the problem places, across the rooms.
        int problemCursor;

        // The open scene's areas, loaded when the scene changes.
        internal ProbeAreaSet Areas()
        {
            var scene = SceneManager.GetActiveScene();
            if (areas != null && areas.scenePath != scene.path && scene == areasScene)
            {
                // The same scene under a new path (saved for the first time, or saved as): its areas go with it.
                areas.scenePath = scene.path;
                areas.Save();
            }
            // Another scene, even one with the same (empty) path as the last: its own areas.
            else if (areas == null || scene != areasScene || areas.scenePath != scene.path)
            {
                areasScene = scene;
                areas = ProbeAreaSet.Load(scene.path);
                areaScope = null;
                editArea = editBox = -1;
            }
            return areas;
        }

        ProbeAreaScope AreaScope()
        {
            var set = Areas();
            double now = EditorApplication.timeSinceStartup;
            // Rules by name, tag or layer may pick other objects after hierarchy changes: read again like the room list, at most once
            // per ZonesRereadSeconds while drawn; a run reads it again before it starts (RefreshBeforeRun).
            if (areaScope == null || areaScopeVersion != set.version || ZonesNeedReading(true, areaScopeStale, now, areaScopeReadAt))
            {
                areaScope = set.Resolve(SceneManager.GetActiveScene());
                areaScopeVersion = set.version;
                areaScopeStale = false;
                areaScopeReadAt = now;
            }
            return areaScope;
        }

        // The areas with only one street among them: the other streets are left for their own run.
        ProbeAreaScope AreaScopeFor(int street)
        {
            var set = Areas();
            var only = new ProbeAreaSet { scenePath = set.scenePath, areas = set.areas.Where((area, i) => area.kind != ProbeAreaKind.Street || i == street).ToList() };
            return only.Resolve(SceneManager.GetActiveScene());
        }

        void AreasChanged()
        {
            areas.Save();
            ForgetZones();
            SceneView.RepaintAll();
        }

        // ── Steps ──

        void DrawSteps()
        {
            int areaCount = Areas().areas.Count(area => area.enabled);
            int draftCount = draft != null ? draft.probes.Count : 0;
            var labels = new[]
            {
                new GUIContent(areaCount > 0 ? $"1 Areas ({areaCount})" : "1 Areas", "What of the scene is a street, a group of rooms, or left out"),
                new GUIContent(result != null ? $"2 Calculate ({result.Accepted.Count()})" : "2 Calculate", "Rooms, Open Space, the result and its problems, settings"),
                new GUIContent(draftCount > 0 ? $"3 Draft ({draftCount})" : "3 Draft", "Edit the probes in the Scene view and write them to a LightProbeGroup"),
                new GUIContent(dark != null ? $"4 After a Bake ({dark.Count})" : "4 After a Bake", "Find the probes that came out black after a bake"),
                new GUIContent(groupInfos != null && groupsScene == SceneManager.GetActiveScene() ? $"Groups ({groupInfos.Count})" : "Groups",
                    "Every LightProbeGroup of the scene: see them all, find two sets in one place, open one in the draft to edit it"),
            };
            int step = GUILayout.Toolbar(state.step, labels);
            if (step != state.step)
            {
                state.step = step;
                editArea = editBox = -1;
                SceneView.RepaintAll();
            }
        }

        // ── Areas ──

        void DrawAreas(bool running)
        {
            var set = Areas();
            EditorGUILayout.LabelField("An area is a part of this scene picked by hand: objects from the Hierarchy, a rule by name, tag or layer, and boxes drawn "
                + "in the Scene view. A Street is open ground for Open Space (it may lie anywhere, not only under one object); Rooms names rooms, or makes an "
                + "object a room; Exclude leaves things out. Kept for this scene under Library/; the scene is not changed.", EditorStyles.wordWrappedMiniLabel);
            if (string.IsNullOrEmpty(set.scenePath))
                EditorGUILayout.HelpBox("The scene is not saved: its areas are kept only until it is closed.", MessageType.Info);

            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label("New from the selection:", GUILayout.ExpandWidth(false));
                for (int kind = 0; kind < KindNames.Length; kind++)
                {
                    if (GUILayout.Button(new GUIContent(KindNames[kind], KindHelp[kind] + ". Takes the objects selected in the Hierarchy; none selected: an empty area"),
                            kind == 0 ? EditorStyles.miniButtonLeft : kind == KindNames.Length - 1 ? EditorStyles.miniButtonRight : EditorStyles.miniButtonMid))
                        AddArea((ProbeAreaKind)kind);
                }
                GUILayout.FlexibleSpace();
                bool show = GUILayout.Toggle(state.showAreas, new GUIContent("Show", "Draw the areas' boxes and objects in the Scene view"), EditorStyles.miniButton,
                    GUILayout.Width(50));
                if (show != state.showAreas)
                {
                    state.showAreas = show;
                    SceneView.RepaintAll();
                }
            }

            var scope = AreaScope();
            if (scope.Missing.Count > 0)
                EditorGUILayout.HelpBox("Objects an area names that the scene no longer has (deleted or renamed and moved): "
                    + string.Join(", ", scope.Missing.Take(6)) + (scope.Missing.Count > 6 ? $" and {scope.Missing.Count - 6} more" : ""), MessageType.Warning);
            if (set.areas.Count == 0)
            {
                EditorGUILayout.HelpBox("No areas: Open Space takes every collider outside the rooms, and the rooms are the objects named by the zone prefix. "
                    + "Add a Street for open ground filed elsewhere, or several streets to calculate one at a time.", MessageType.None);
                return;
            }
            for (int i = 0; i < set.areas.Count; i++)
            {
                if (DrawArea(set, i, running))
                    break;
            }
        }

        void AddArea(ProbeAreaKind kind)
        {
            var scene = SceneManager.GetActiveScene();
            var picked = Selection.transforms.Where(transform => transform.gameObject.scene == scene).ToList();
            var set = Areas();
            var area = new ProbeArea
            {
                kind = kind,
                name = picked.Count == 1 ? picked[0].name : $"{KindNames[(int)kind]} {set.areas.Count(other => other.kind == kind) + 1}",
                objects = picked.Select(ProbeAreaSet.Reference).ToList(),
            };
            set.areas.Add(area);
            unfoldedAreas.Add(set.areas.Count - 1);
            AreasChanged();
        }

        // One area: its line and, unfolded, its objects, rule and boxes. True when the list changed under the loop.
        bool DrawArea(ProbeAreaSet set, int index, bool running)
        {
            var area = set.areas[index];
            bool changed = false;
            using (new EditorGUILayout.HorizontalScope())
            {
                bool unfolded = unfoldedAreas.Contains(index);
                bool fold = EditorGUILayout.Foldout(unfolded, GUIContent.none, true);
                if (fold != unfolded)
                {
                    if (fold) unfoldedAreas.Add(index); else unfoldedAreas.Remove(index);
                }
                var rect = GUILayoutUtility.GetRect(10f, 10f, GUILayout.Width(10f), GUILayout.Height(EditorGUIUtility.singleLineHeight));
                EditorGUI.DrawRect(new Rect(rect.x, rect.y + 4f, 10f, 10f), KindColors[(int)area.kind]);
                EditorGUI.BeginChangeCheck();
                area.enabled = EditorGUILayout.Toggle(area.enabled, GUILayout.Width(16f));
                area.name = EditorGUILayout.TextField(area.name);
                area.kind = (ProbeAreaKind)EditorGUILayout.Popup((int)area.kind, KindNames, GUILayout.Width(70f));
                changed |= EditorGUI.EndChangeCheck();
                if (area.kind == ProbeAreaKind.Street)
                {
                    using (new EditorGUI.DisabledScope(running || !area.enabled))
                    {
                        if (GUILayout.Button(new GUIContent("Open Space", "Calculate the open space of this street alone"), EditorStyles.miniButtonLeft, GUILayout.Width(80f)))
                            Later(() => StartOutdoorRun(index));
                    }
                }
                if (GUILayout.Button(new GUIContent("Select", "Select the area's objects in the Hierarchy and frame them with its boxes"),
                        area.kind == ProbeAreaKind.Street ? EditorStyles.miniButtonMid : EditorStyles.miniButtonLeft, GUILayout.Width(50f)))
                    SelectArea(area);
                if (GUILayout.Button(new GUIContent("×", "Delete the area"), EditorStyles.miniButtonRight, GUILayout.Width(22f)))
                {
                    set.areas.RemoveAt(index);
                    unfoldedAreas.Clear();
                    editArea = editBox = -1;
                    AreasChanged();
                    return true;
                }
            }
            if (unfoldedAreas.Contains(index))
            {
                EditorGUI.indentLevel += 2;
                changed |= DrawAreaObjects(area, Rules);
                changed |= DrawAreaRule(area);
                changed |= DrawAreaBoxes(area, index);
                EditorGUI.indentLevel -= 2;
            }
            if (changed)
                AreasChanged();
            return false;
        }

        static bool DrawAreaObjects(ProbeArea area, ProbeSceneRules rules)
        {
            var scene = SceneManager.GetActiveScene();
            bool changed = false;
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.LabelField($"Objects: {area.objects.Count}", EditorStyles.miniBoldLabel);
                if (GUILayout.Button(new GUIContent("Add Selected", "Add the objects selected in the Hierarchy; what lies under them comes with them"), EditorStyles.miniButton,
                        GUILayout.Width(90f)))
                {
                    foreach (var transform in Selection.transforms.Where(transform => transform.gameObject.scene == scene))
                    {
                        var reference = ProbeAreaSet.Reference(transform);
                        if (area.objects.All(item => item.id != reference.id))
                        {
                            area.objects.Add(reference);
                            changed = true;
                        }
                    }
                }
            }
            for (int i = 0; i < area.objects.Count; i++)
            {
                var item = area.objects[i];
                var picked = ProbeAreaSet.Find(scene, item);
                bool found = picked != null;
                using (new EditorGUILayout.HorizontalScope())
                {
                    EditorGUILayout.LabelField(new GUIContent((found ? "" : "missing: ") + item.path, item.path), found ? EditorStyles.miniLabel : EditorStyles.boldLabel);
                    if (GUILayout.Button("−", EditorStyles.miniButton, GUILayout.Width(22f)))
                    {
                        area.objects.RemoveAt(i);
                        return true;
                    }
                }
                // A street is the ground outside: an object filed under a room is most likely picked by mistake.
                // The rules the calculation uses: a Rooms area makes rooms the zone prefix does not name.
                var room = found && area.kind == ProbeAreaKind.Street ? rules.ZoneRootOf(picked) : null;
                if (room != null)
                    EditorGUILayout.HelpBox($"It lies in the room {room.name}: a street is the ground outside (roads, yards, terrain, roofs one walks on). "
                        + "Its room's box still keeps the open space's probes out.", MessageType.Warning);
                // Exclude wins over Street: a street object an Exclude area also takes gives the open space no ground.
                if (found && area.kind == ProbeAreaKind.Street && rules.Areas != null && rules.Areas.IsExcluded(picked))
                    EditorGUILayout.HelpBox("An Exclude area also takes this object (or what holds it), and Exclude wins: Open Space reads none of its colliders. "
                        + "Take it out of the Exclude area.", MessageType.Error);
            }
            return changed;
        }

        static bool DrawAreaRule(ProbeArea area)
        {
            EditorGUI.BeginChangeCheck();
            EditorGUILayout.LabelField(new GUIContent("Rule: objects that match every field set", "The highest match is taken, with what lies under it"), EditorStyles.miniBoldLabel);
            area.namePrefix = EditorGUILayout.TextField(new GUIContent("Name starts with", "Empty: any name"), area.namePrefix);
            using (new EditorGUILayout.HorizontalScope())
            {
                bool tagged = EditorGUILayout.Toggle(new GUIContent("Tag", "Objects with this tag"), !string.IsNullOrEmpty(area.tag));
                if (!tagged)
                    area.tag = "";
                else
                    area.tag = EditorGUILayout.TagField(string.IsNullOrEmpty(area.tag) ? "Untagged" : area.tag);
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                bool layered = EditorGUILayout.Toggle(new GUIContent("Layer", "Objects on this layer"), area.layer >= 0);
                if (!layered)
                    area.layer = -1;
                else
                    area.layer = EditorGUILayout.LayerField(Mathf.Max(0, area.layer));
            }
            return EditorGUI.EndChangeCheck();
        }

        bool DrawAreaBoxes(ProbeArea area, int index)
        {
            bool changed = false;
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.LabelField($"Boxes: {area.boxes.Count}", EditorStyles.miniBoldLabel);
                if (GUILayout.Button(new GUIContent("Add Box", "A 10 × 6 × 10 m box where the Scene view looks, to size with its handles"), EditorStyles.miniButton, GUILayout.Width(90f)))
                {
                    var view = SceneView.lastActiveSceneView;
                    area.boxes.Add(new ProbeAreaBox { center = view != null ? view.pivot : Vector3.zero });
                    editArea = index;
                    editBox = area.boxes.Count - 1;
                    state.showAreas = true;
                    changed = true;
                }
            }
            for (int i = 0; i < area.boxes.Count; i++)
            {
                var box = area.boxes[i];
                using (new EditorGUILayout.HorizontalScope())
                {
                    EditorGUILayout.LabelField($"{box.center:F1}, size {box.size:F1}", EditorStyles.miniLabel);
                    bool editing = editArea == index && editBox == i;
                    bool edit = GUILayout.Toggle(editing, new GUIContent("Edit", "Move and size the box with handles in the Scene view"), EditorStyles.miniButtonLeft,
                        GUILayout.Width(40f));
                    if (edit != editing)
                    {
                        editArea = edit ? index : -1;
                        editBox = edit ? i : -1;
                        state.showAreas = true;
                        if (edit)
                            Frame(box.center);
                        SceneView.RepaintAll();
                    }
                    if (GUILayout.Button("−", EditorStyles.miniButtonRight, GUILayout.Width(22f)))
                    {
                        area.boxes.RemoveAt(i);
                        editArea = editBox = -1;
                        return true;
                    }
                }
            }
            return changed;
        }

        static void SelectArea(ProbeArea area)
        {
            var scene = SceneManager.GetActiveScene();
            var objects = area.objects.Select(item => ProbeAreaSet.Find(scene, item)).Where(found => found != null).Select(found => (UnityEngine.Object)found.gameObject).ToArray();
            Selection.objects = objects;
            var points = objects.Select(item => ((GameObject)item).transform.position).Concat(area.boxes.Select(box => box.center)).ToList();
            if (points.Count > 0)
                FrameAll(points);
        }

        // The areas' boxes, and the one being edited with handles; while the Areas step is shown.
        void DrawAreasScene()
        {
            if (!state.showAreas || (Step)state.step != Step.Areas || areas == null)
                return;
            for (int a = 0; a < areas.areas.Count; a++)
            {
                var area = areas.areas[a];
                var color = KindColors[(int)area.kind];
                for (int b = 0; b < area.boxes.Count; b++)
                {
                    var box = area.boxes[b];
                    if (a == editArea && b == editBox)
                    {
                        boxHandle.center = box.center;
                        boxHandle.size = box.size;
                        boxHandle.handleColor = color;
                        boxHandle.wireframeColor = color;
                        // The handles use the mouse up, so its type is read before them.
                        var eventType = Event.current.type;
                        EditorGUI.BeginChangeCheck();
                        boxHandle.DrawHandle();
                        var moved = Handles.PositionHandle(boxHandle.center, Quaternion.identity);
                        if (EditorGUI.EndChangeCheck())
                        {
                            box.center = moved != box.center ? moved : boxHandle.center;
                            box.size = boxHandle.size;
                            boxDragged = true;
                            RequestRepaint?.Invoke();
                        }
                        // Written when the drag ends, not on every frame of it.
                        if (boxDragged && (eventType == EventType.MouseUp || Event.current.type == EventType.MouseUp))
                        {
                            boxDragged = false;
                            AreasChanged();
                        }
                        continue;
                    }
                    if (Event.current.type != EventType.Repaint)
                        continue;
                    Handles.color = new Color(color.r, color.g, color.b, area.enabled ? .9f : .3f);
                    Handles.DrawWireCube(box.center, box.size);
                    Handles.Label(box.center + Vector3.up * box.size.y * .5f, area.name, EditorStyles.miniLabel);
                }
            }
        }

        // ── The Scene view's panel ──

        // The legend, what is drawn and a walk through the problem places, in the Scene view's corner.
        void DrawOverlay(SceneView sv)
        {
            if (!state.showOverlay)
                return;
            Handles.BeginGUI();
            float width = 236f;
            var area = new Rect(8f, sv.position.height - 204f, width, 172f);
            GUILayout.BeginArea(area, EditorStyles.helpBox);
            GUILayout.Label(ShowsDraft ? $"Light Probes: the draft, {draft.probes.Count}" : result != null ? $"Light Probes: the result, {result.Accepted.Count()}" : "Light Probes",
                EditorStyles.miniBoldLabel);
            for (int role = 0; role < RoleColors.Length; role += 2)
            {
                using (new GUILayout.HorizontalScope())
                {
                    for (int r = role; r < Math.Min(role + 2, RoleColors.Length); r++)
                    {
                        var rect = GUILayoutUtility.GetRect(10f, 10f, GUILayout.Width(10f), GUILayout.Height(14f));
                        EditorGUI.DrawRect(new Rect(rect.x, rect.y + 3f, 9f, 9f), RoleColors[r]);
                        GUILayout.Label(RoleShort[r], EditorStyles.miniLabel, GUILayout.Width(width * .5f - 22f));
                    }
                }
            }
            EditorGUI.BeginChangeCheck();
            using (new GUILayout.HorizontalScope())
            {
                state.showLinks = GUILayout.Toggle(state.showLinks, new GUIContent("Links", "The lines Unity blends light along"), EditorStyles.miniButtonLeft);
                state.showProblemPoints = GUILayout.Toggle(state.showProblemPoints, new GUIContent("Problems", "Orange: outside the probes; red: light from behind a wall"),
                    EditorStyles.miniButtonMid);
                state.showDark = GUILayout.Toggle(state.showDark, new GUIContent("Dark", "The dark probes found after a bake"), EditorStyles.miniButtonRight);
            }
            if (EditorGUI.EndChangeCheck())
                SceneView.RepaintAll();
            var places = ProblemPlaces();
            using (new EditorGUI.DisabledScope(places.Count == 0))
            {
                if (GUILayout.Button(new GUIContent(places.Count == 0 ? "No problem places" : $"Next problem › ({problemCursor % Math.Max(1, places.Count) + 1} of {places.Count})",
                        "Frame the next place the player can be at that is outside the probes or gets light from behind a wall"), EditorStyles.miniButton))
                {
                    state.showProblemPoints = true;
                    Frame(places[problemCursor % places.Count]);
                    problemCursor++;
                }
            }
            DrawInspectToggle();
            GUILayout.EndArea();
            Handles.EndGUI();
        }

        // The problem places of what is shown: the draft's measured coverage, else the result's, worst room first.
        List<Vector3> ProblemPlaces()
        {
            var rooms = ShowsDraft ? draftProblems : problems;
            return rooms == null ? new List<Vector3>() : rooms.SelectMany(room => room.Places).ToList();
        }
    }
}
