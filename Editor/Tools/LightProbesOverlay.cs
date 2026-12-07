// LightProbesOverlay.cs — the Light Probes tab's panel in the Scene view's corner: the key to the probes' colours, what is
// drawn, and a walk through the problem places.

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal sealed partial class LightProbesTool
    {
        // The overlay's walk through the problem places, across the rooms.
        int problemCursor;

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
            for (int role = 0; role < ProbePalette.Roles.Length; role += 2)
            {
                using (new GUILayout.HorizontalScope())
                {
                    for (int r = role; r < Math.Min(role + 2, ProbePalette.Roles.Length); r++)
                    {
                        var rect = GUILayoutUtility.GetRect(10f, 10f, GUILayout.Width(10f), GUILayout.Height(14f));
                        EditorGUI.DrawRect(new Rect(rect.x, rect.y + 3f, 9f, 9f), ProbePalette.Roles[r]);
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
