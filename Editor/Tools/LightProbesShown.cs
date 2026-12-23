// LightProbesShown.cs — how many of the placed probes the Scene view shows, as one line under the result and under the draft
// while any are left out: a view that looks empty after a calculation reads as a calculation that placed nothing.
// LightProbesShown words the line from a few facts (pure, tested); the tab counts them and draws the line with Show All.

using System.Collections.Generic;
using System.Globalization;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    // What the Scene view leaves out of a set of probes, in words.
    internal static class LightProbesShown
    {
        internal struct Facts
        {
            public int probes;
            // Show in Scene is on.
            public bool drawn;
            // The most metres from the eye (0: any), and how many probes are farther.
            public float distance;
            public int farther;
            // Near enough, but of a kind or in a room switched off.
            public int switchedOff;
            public bool throughWalls;
        }

        // Null: every probe is shown, or there is none.
        internal static string Words(Facts facts)
        {
            if (facts.probes == 0)
                return null;
            if (!facts.drawn)
                return $"The Scene view shows none of the {Number(facts.probes)} probes: Show in Scene is off.";
            int shown = facts.probes - facts.farther - facts.switchedOff;
            var reasons = new List<string>();
            if (facts.farther > 0)
                reasons.Add($"farther than {facts.distance.ToString("0.#", CultureInfo.InvariantCulture)} m from the view");
            if (facts.switchedOff > 0)
                reasons.Add("of a kind or in a room switched off");
            if (reasons.Count == 0)
                return facts.throughWalls ? null : "The Scene view shows only the probes with no wall, floor or model in front of them.";
            string words = $"The Scene view shows {(facts.throughWalls ? "" : "at most ")}{Number(shown)} of {Number(facts.probes)} probes: the rest are {string.Join(" or ", reasons)}.";
            return facts.throughWalls ? words : words + " Those behind walls, floors and models are not shown either.";
        }

        static string Number(int count) => count.ToString("N0", CultureInfo.InvariantCulture);
    }

    internal sealed partial class LightProbesTool
    {
        // The line is worded again when what it counts changes, and by the eye at most this often.
        const double ShownSeconds = .5;

        string shownWords;
        // The set by its draft or by its result's id: the result itself is not held once it is dropped.
        (object set, int version, float distance, bool walls, bool drawn, int classes, int rooms) shownFor;
        Vector3 shownEye;
        double shownAt;

        static Vector3 SceneEye()
        {
            var view = SceneView.lastActiveSceneView;
            return view != null && view.camera != null ? view.camera.transform.position : Vector3.zero;
        }

        // How far the eye may move before the probes within the distance are counted again.
        bool EyeMoved(Vector3 eye) => state.probeDistance > 0f
            && (eye - shownEye).sqrMagnitude > LinkRegather * state.probeDistance * LinkRegather * state.probeDistance;

        // Read on Layout, as the header's line is: what is drawn does not change between the events of a frame.
        void ReadShown()
        {
            bool showsDraft = ShowsDraft;
            var set = showsDraft ? (object)draft : result?.Id;
            var key = (set, showsDraft ? draft.version : 0, state.probeDistance, state.probesThroughWalls, state.showInScene, state.hiddenClasses, state.hiddenZones.Count);
            double now = EditorApplication.timeSinceStartup;
            var eye = SceneEye();
            if (shownFor.Equals(key) && !(EyeMoved(eye) && now > shownAt + ShownSeconds))
                return;
            shownFor = key;
            shownEye = eye;
            shownAt = now;
            shownWords = set == null ? null : LightProbesShown.Words(ShownFacts(showsDraft, eye));
        }

        LightProbesShown.Facts ShownFacts(bool showsDraft, Vector3 eye)
        {
            var facts = new LightProbesShown.Facts { drawn = state.showInScene, distance = state.probeDistance, throughWalls = state.probesThroughWalls };
            if (showsDraft)
                foreach (var probe in draft.probes)
                    Count(probe.position, probe.zone, ProbeResultSummary.ClassOf(probe.purpose, probe.reason));
            else
                foreach (var candidate in result.Accepted)
                    Count(candidate.position, candidate.zone, ProbeResultSummary.ClassOf(candidate.purpose, candidate.reason));
            return facts;

            void Count(Vector3 position, string zone, ProbeClass probeClass)
            {
                facts.probes++;
                if (facts.distance > 0f && (position - eye).sqrMagnitude > facts.distance * facts.distance)
                    facts.farther++;
                else if (ClassHidden(probeClass) || ProbeHidden(zone, position))
                    facts.switchedOff++;
            }
        }

        // The Scene view was drawn from another place: the window counts again.
        void AskShownAgain()
        {
            if (Event.current.type == EventType.Repaint && shownWords != null && EyeMoved(SceneEye()) && EditorApplication.timeSinceStartup > shownAt + ShownSeconds)
                RequestRepaint?.Invoke();
        }

        void DrawShown()
        {
            if (Event.current.type == EventType.Layout)
                ReadShown();
            if (shownWords == null)
                return;
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUILayout.VerticalScope())
                    UiStatus.Line(UiState.Warning, shownWords, "Set by the switches in the Scene view's panel (Through walls, Within), the kinds beside the count "
                        + "and the eyes in the room list");
                if (UiActions.Row("Show All", "Show every probe in the Scene view: at any distance, through walls, of every kind and in every room",
                        UiTheme.RowWideButtonWidth))
                    ShowEveryProbe();
            }
        }

        void ShowEveryProbe()
        {
            state.probeDistance = 0f;
            state.probesThroughWalls = true;
            state.sightByHand = false;
            state.hiddenClasses = 0;
            state.hiddenZones.Clear();
            state.showInScene = true;
            SaveWindowPreferences();
            SceneView.RepaintAll();
        }

        // A new result is seen whole: the distance and the walls the user did not set by hand leave nothing of it out.
        void ShowNewResult()
        {
            if (state.sightByHand)
                return;
            state.probeDistance = 0f;
            state.probesThroughWalls = true;
        }
    }
}
