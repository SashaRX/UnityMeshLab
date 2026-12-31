// LightProbesOverlay.cs — the Light Probes tab's panel in the Scene view's corner: the key to the probes' colours, what is
// drawn, and a walk through the problem places. The tab's Scene Panel switch hides it.

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace SashaRX.MeshLab
{
    internal sealed partial class LightProbesTool
    {
        // The overlay's walk through the problem places, across the rooms.
        int problemCursor;

        // The overlay's box in the Scene view's lower left corner: its size, how far it stands from the view's edges, and
        // what is left inside its frame for a row, for one of the two columns of the key and for one of the three layer
        // switches that fill a row between them.
        const float OverlayWidth = 236f, OverlayHeight = 190f + UiTheme.RowHeight + UiTheme.RowGap, OverlayInset = 8f, OverlayFromBottom = 32f;
        const float OverlayRow = OverlayWidth - 2f * OverlayInset, OverlayKey = OverlayRow * .5f;
        const int KeyColumns = 2, LayerSwitches = 3;
        const float OverlayLayer = (OverlayRow - (LayerSwitches - 1) * UiTheme.RowGap) / LayerSwitches;
        // The distance's slider: what the row leaves beside the Through Walls switch and the slider's label.
        const float OverlayDistance = OverlayRow - OverlayLayer - UiTheme.SmallLabelWidth - 2f * UiTheme.RowGap;
        // The farthest distance the slider sets; 0 shows the probes at any distance.
        const float MaxProbeDistance = 200f;

        // The legend, what is drawn and a walk through the problem places, in the Scene view's corner.
        void DrawOverlay(SceneView sv)
        {
            AskShownAgain();
            if (!state.showOverlay)
                return;
            Handles.BeginGUI();
            GUILayout.BeginArea(new Rect(OverlayInset, sv.position.height - OverlayFromBottom - OverlayHeight, OverlayWidth, OverlayHeight), EditorStyles.helpBox);
            GUILayout.Label(OverlayTitle(), EditorStyles.miniBoldLabel);
            DrawOverlayKey();
            DrawOverlayLayers();
            DrawNextProblem();
            DrawInspectToggle();
            GUILayout.EndArea();
            Handles.EndGUI();
        }

        string OverlayTitle()
        {
            switch (ShownSet)
            {
                case ProbeSet.Draft: return $"Light Probes: {NameOf(ProbeSet.Draft)}, {draft.probes.Count}";
                case ProbeSet.Result: return $"Light Probes: {NameOf(ProbeSet.Result)}, {result.Accepted.Count()}";
                default: return "Light Probes";
            }
        }

        // A probe's colour by what it is for, two to a row.
        static void DrawOverlayKey()
        {
            for (int first = 0; first < ProbePalette.Classes.Length; first += KeyColumns)
                using (new GUILayout.HorizontalScope())
                    for (int probeClass = first; probeClass < Math.Min(first + KeyColumns, ProbePalette.Classes.Length); probeClass++)
                        using (new GUILayout.HorizontalScope(GUILayout.Width(OverlayKey)))
                        {
                            UiStatus.Swatch(ProbePalette.Classes[probeClass], ClassShort[probeClass], ClassNames[probeClass], small: true);
                            GUILayout.FlexibleSpace();
                        }
        }

        void DrawOverlayLayers()
        {
            using (new GUILayout.HorizontalScope())
            {
                bool changed = UiActions.Chip(ref state.showLinks, "Links", "The lines Unity blends light along", width: OverlayLayer);
                changed |= UiActions.Chip(ref state.showProblemPoints, "Problems", "Orange: outside the probes; red: light from behind a wall", width: OverlayLayer);
                changed |= UiActions.Chip(ref state.showDark, "Dark", "The dark probes found after a bake", width: OverlayLayer);
                if (changed)
                    SceneView.RepaintAll();
            }
            DrawOverlaySight();
        }

        // Which probes the view shows: through the scene's surfaces or only those in front of them, and how far from the eye.
        void DrawOverlaySight()
        {
            using (new GUILayout.HorizontalScope())
            {
                bool changed = UiActions.Chip(ref state.probesThroughWalls, "Through walls",
                    "On: every probe, also those behind walls and floors. Off: only the probes no surface stands in front of; a click goes only to them. "
                    + "Dark probes, problem places and the selected probe are drawn over the geometry either way",
                    width: OverlayLayer);
                const string distanceHelp = "Probes farther from the eye than this many metres are left out (a selected one stays). 0: at any distance";
                UiFields.Label(state.probeDistance > 0f ? "Within" : "Any", distanceHelp, UiTheme.SmallLabelWidth);
                EditorGUI.BeginChangeCheck();
                float distance = EditorGUILayout.Slider(state.probeDistance, 0f, MaxProbeDistance, GUILayout.Width(OverlayDistance));
                if (EditorGUI.EndChangeCheck())
                {
                    state.probeDistance = Mathf.Max(0f, distance);
                    changed = true;
                }
                if (changed)
                {
                    state.sightByHand = true;
                    SceneView.RepaintAll();
                    RequestRepaint?.Invoke();
                }
            }
        }

        void DrawNextProblem()
        {
            var places = ProblemPlaces();
            if (!UiActions.Row(NextProblemLabel(places.Count), "Frame the next place the player can be at that is outside the probes or gets light from behind a wall",
                    OverlayRow, UiRole.Neutral, NoProblemReason(places.Count)))
                return;
            state.showProblemPoints = true;
            Frame(places[problemCursor % places.Count]);
            problemCursor++;
        }

        // The problem places of what is shown: the draft's measured coverage, else the result's, worst room first.
        List<Vector3> ProblemPlaces()
        {
            var rooms = ShownProblems;
            return rooms == null ? new List<Vector3>() : rooms.SelectMany(room => room.Places).ToList();
        }

        // Null while what is shown has not been measured: no calculation yet, or a draft changed since its coverage was measured.
        List<ProbeRoomProblems> ShownProblems => ShowsDraft ? draftProblems : problems;

        string NextProblemLabel(int places)
        {
            if (places > 0)
                return $"Next problem › ({problemCursor % places + 1} of {places})";
            return ShownProblems == null ? "Problem places: not measured" : "No problem places";
        }

        // Why there is no place to walk to: nothing measured says nothing about the places, a measurement without one says they are all fine.
        string NoProblemReason(int places)
        {
            if (places > 0)
                return null;
            if (ShownProblems != null)
                return "Every place the player can be at is inside the probes, with no light from behind a wall.";
            return ShowsDraft ? "The draft as it is now has not been measured: Measure the Draft's Coverage in the Draft step."
                : "Nothing is calculated yet: Calculate in step 2.";
        }
    }
}
