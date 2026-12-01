// LightProbesGroups.cs — the Groups step of the Light Probes tab: every LightProbeGroup of the open scene in one list, with its
// probes, the rooms they stand in and the probes it shares with another group; each is shown in the Scene view and opened in
// the draft to be edited and written back.

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.UnityMeshLab
{
    public sealed partial class LightProbesTool
    {
        List<ProbeGroupInfo> groupInfos;
        Scene groupsScene;
        bool groupsStale;
        double groupsReadAt;
        int groupsVersion = -1;
        string groupFilter = "";
        LightProbeGroup focusedGroup;
        // The group the draft was opened from, as the draft remembers it (ProbeDraft.importedFrom): Undo of an Edit or a Load brings
        // the draft's earlier probes back, and the group they are written to goes back with them.
        string writeTargetFrom = "";

        // Read again like the room list: after hierarchy changes or a new Undo step, at most once per ZonesRereadSeconds while the
        // step is drawn.
        List<ProbeGroupInfo> Groups()
        {
            var scene = SceneManager.GetActiveScene();
            double now = EditorApplication.timeSinceStartup;
            bool cached = groupInfos != null && groupsScene == scene;
            // A group's probes are edited with Undo (its own inspector, a Write): a new Undo step may have moved them.
            bool stale = groupsStale || groupsVersion != Undo.GetCurrentGroup();
            if (!ZonesNeedReading(cached, stale, now, groupsReadAt))
                return groupInfos;
            // The rooms the groups are filed under are read as they are now, not as the room list last saw them.
            if (zonesStale)
                zones = null;
            groupsStale = false;
            groupsReadAt = now;
            groupsVersion = Undo.GetCurrentGroup();
            groupsScene = scene;
            var rooms = Zones().Select(pair => (pair.Key, pair.Value)).ToList();
            groupInfos = ProbeGroupsOverview.Read(scene, rooms);
            SceneView.RepaintAll();
            return groupInfos;
        }

        static Color GroupColor(int index) => Color.HSVToRGB(index * .61803398875f % 1f, .65f, 1f);

        void DrawGroupsPanel(bool running)
        {
            var groups = Groups();
            EditorGUILayout.LabelField("Every LightProbeGroup of the open scene. Show frames it, Select picks it in the Hierarchy, Edit opens it in the draft: "
                + "edit it in the Scene view and Write puts the probes back into this group. While this step is shown the Scene view draws every active group "
                + "in its own colour.", EditorStyles.wordWrappedMiniLabel);
            DrawGroupsSummary(groups);
            using (new EditorGUILayout.HorizontalScope())
            {
                groupFilter = EditorGUILayout.TextField(groupFilter, EditorStyles.toolbarSearchField);
                if (GUILayout.Button(new GUIContent("Refresh", "Read the groups again"), EditorStyles.miniButton, GUILayout.Width(60f)))
                {
                    groupInfos = null;
                    SceneView.RepaintAll();
                }
            }
            if (groups.Count == 0)
            {
                EditorGUILayout.HelpBox("The scene has no LightProbeGroup. The draft's Write creates one.", MessageType.Info);
                return;
            }
            for (int i = 0; i < groups.Count; i++)
            {
                if (groups[i].group != null && GroupShown(groups[i]))
                    DrawGroupRow(groups[i], i, running);
            }
        }

        static void DrawGroupsSummary(List<ProbeGroupInfo> groups)
        {
            var on = groups.Where(info => info.active).ToList();
            int probes = on.Sum(info => info.Count);
            int shared = on.Sum(info => info.sharedWithOthers);
            string sharedText = shared > 0 ? $"; {shared} of them stand on top of another group's probe (closer than {ProbeGroupsOverview.DuplicateDistance:0.##} m)" : "";
            EditorGUILayout.LabelField($"{MeshValidation.Plural(groups.Count, "group", "groups")}, on {on.Count}: {MeshValidation.Plural(probes, Probe, Probes)}{sharedText}",
                EditorStyles.miniBoldLabel);
        }

        // The filter matches the group's path or a room it stands in.
        bool GroupShown(ProbeGroupInfo info) =>
            string.IsNullOrEmpty(groupFilter) || info.path.IndexOf(groupFilter, StringComparison.OrdinalIgnoreCase) >= 0
            || info.rooms.Any(room => room.room.IndexOf(groupFilter, StringComparison.OrdinalIgnoreCase) >= 0);

        void DrawGroupRow(ProbeGroupInfo info, int index, bool running)
        {
            bool focused = info.group == focusedGroup;
            using (new EditorGUILayout.VerticalScope(focused ? EditorStyles.helpBox : GUIStyle.none))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    var swatch = GUILayoutUtility.GetRect(12f, 16f, GUILayout.Width(12f));
                    EditorGUI.DrawRect(new Rect(swatch.x, swatch.y + 4f, 10f, 10f), info.active ? GroupColor(index) : Color.gray);
                    DrawGroupSwitch(info);
                    if (GUILayout.Button(new GUIContent($"{info.group.name}  ({info.Count})", info.path), focused ? EditorStyles.boldLabel : EditorStyles.label,
                            GUILayout.MinWidth(80f)))
                    {
                        focusedGroup = focused ? null : info.group;
                        SceneView.RepaintAll();
                    }
                    GUILayout.FlexibleSpace();
                    DrawGroupButtons(info, running);
                }
                DrawGroupNotes(info);
            }
        }

        // On is what a bake reads: the component and its GameObject. A parent that is off keeps the group off whatever the switch.
        void DrawGroupSwitch(ProbeGroupInfo info)
        {
            var group = info.group;
            var gameObject = group.gameObject;
            bool parentOff = gameObject.activeSelf && !gameObject.activeInHierarchy;
            using (new EditorGUI.DisabledScope(parentOff))
            {
                EditorGUI.BeginChangeCheck();
                bool on = EditorGUILayout.Toggle(new GUIContent("", parentOff ? "A parent of the group is off: switch it on in the Hierarchy" : "Baked with the scene"),
                    group.enabled && gameObject.activeSelf, GUILayout.Width(16f));
                if (!EditorGUI.EndChangeCheck())
                    return;
                Undo.RecordObjects(new UnityEngine.Object[] { group, gameObject }, on ? "Switch a probe group on" : "Switch a probe group off");
                group.enabled = on;
                if (on)
                    gameObject.SetActive(true);
                // A group inside a prefab instance keeps the switch as an override only when told so.
                if (PrefabUtility.IsPartOfPrefabInstance(group))
                {
                    PrefabUtility.RecordPrefabInstancePropertyModifications(group);
                    PrefabUtility.RecordPrefabInstancePropertyModifications(gameObject);
                }
                groupsStale = true;
                SceneView.RepaintAll();
            }
        }

        void DrawGroupButtons(ProbeGroupInfo info, bool running)
        {
            using (new EditorGUI.DisabledScope(info.Count == 0))
            {
                if (GUILayout.Button(new GUIContent("Show", "Frame the group's probes in the Scene view"), EditorStyles.miniButtonLeft, GUILayout.Width(44f)))
                {
                    focusedGroup = info.group;
                    FrameAll(info.positions);
                }
            }
            if (GUILayout.Button(new GUIContent("Select", "Select the group in the Hierarchy"), EditorStyles.miniButtonMid, GUILayout.Width(48f)))
            {
                Selection.activeGameObject = info.group.gameObject;
                EditorGUIUtility.PingObject(info.group.gameObject);
            }
            using (new EditorGUI.DisabledScope(running || draft == null || TargetError(info.group) != null))
            {
                if (GUILayout.Button(new GUIContent("Edit", "Open the group in the draft (it replaces the draft's probes) and edit it in the Scene view; "
                        + "Write puts the probes back into this group"), EditorStyles.miniButtonRight, GUILayout.Width(40f)))
                    EditGroup(info);
            }
        }

        static void DrawGroupNotes(ProbeGroupInfo info)
        {
            string rooms = info.rooms.Count == 0 ? "no room" : string.Join(", ", info.rooms.Take(4).Select(room => $"{room.room} {room.count}"));
            if (info.rooms.Count > 4)
                rooms += $", +{info.rooms.Count - 4} more";
            if (info.outsideRooms > 0 && info.rooms.Count > 0)
                rooms += $"; outside rooms {info.outsideRooms}";
            EditorGUILayout.LabelField(new GUIContent("Rooms: " + rooms, info.path), EditorStyles.miniLabel);
            if (!info.active)
                EditorGUILayout.LabelField("Off: not baked, not compared with the others.", EditorStyles.miniLabel);
            if (info.sharedWithOthers > 0)
                EditorGUILayout.HelpBox($"{info.sharedWithOthers} of its probes stand on top of probes of {string.Join(", ", info.overlapsWith)}: two sets in one place. "
                    + "Switch one group off or remove the copies.", MessageType.Warning);
            if (info.duplicatesInside > 0)
                EditorGUILayout.LabelField($"{info.duplicatesInside} of its probes have a twin of its own closer than {ProbeGroupsOverview.DuplicateDistance:0.##} m.",
                    EditorStyles.miniLabel);
        }

        void EditGroup(ProbeGroupInfo info)
        {
            if (draft.probes.Count > 0 && !EditorUtility.DisplayDialog("Open the group in the draft",
                    $"The draft's {MeshValidation.Plural(draft.probes.Count, Probe, Probes)} are replaced by the {info.Count} of {info.group.name}. Undo brings them back.",
                    "Open", "Cancel"))
                return;
            Undo.RecordObject(draft, "Open a probe group in the draft");
            draft.Import(info.group);
            WriteTo(info.group);
            draftSelection.Clear();
            state.showDraft = true;
            editDraft = true;
            focusedGroup = info.group;
            state.step = (int)Step.Draft;
            SetDraftMessage($"{MeshValidation.Plural(draft.probes.Count, Probe, Probes)} opened from {info.group.name}; Write puts them back into it.", false);
            DraftChanged();
            if (info.Count > 0)
                FrameAll(info.positions);
        }

        // The group the draft writes to after it took a group's probes, kept in step with the draft for Undo.
        void WriteTo(LightProbeGroup group)
        {
            writeTarget = group;
            writeTargetFrom = draft != null ? draft.importedFrom : "";
        }

        // After Undo or Redo: the draft may hold another group's probes now, or a calculation's; the write target follows it.
        void SyncWriteTarget()
        {
            if (draft == null || draft.importedFrom == writeTargetFrom)
                return;
            writeTargetFrom = draft.importedFrom;
            writeTarget = ProbeDraft.GroupOf(draft.importedFrom);
        }

        // Every active group's probes in its colour, the focused one larger with its box and name; while the Groups step is shown.
        void DrawGroupsScene()
        {
            if ((Step)state.step != Step.Groups || Event.current.type != EventType.Repaint || groupInfos == null)
                return;
            for (int i = 0; i < groupInfos.Count; i++)
            {
                var info = groupInfos[i];
                if (info.group != null && info.active)
                    DrawGroupMarks(info, GroupColor(i));
            }
        }

        void DrawGroupMarks(ProbeGroupInfo info, Color color)
        {
            bool focused = info.group == focusedGroup;
            Handles.color = focusedGroup == null || focused ? color : new Color(color.r, color.g, color.b, .25f);
            float scale = focused ? .1f : .06f;
            foreach (var position in info.positions)
                Handles.SphereHandleCap(0, position, Quaternion.identity, HandleUtility.GetHandleSize(position) * scale, EventType.Repaint);
            if (!focused || info.Count == 0)
                return;
            Handles.DrawWireCube(info.bounds.center, info.bounds.size);
            Handles.Label(info.bounds.center + Vector3.up * info.bounds.extents.y, $"{info.group.name} ({info.Count})", EditorStyles.boldLabel);
        }
    }
}
