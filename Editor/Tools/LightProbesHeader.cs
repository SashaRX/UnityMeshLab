// LightProbesHeader.cs — what stands over the Light Probes tab's steps: one line with the tab's state at the left (the room and
// the stage of a calculation going on, else the last result in a few words with its state as an icon) and what the Scene view
// shows at the right (Show in Scene, Scene Panel) with Scene Rules; under it the "Next:" line. An error is a message box under the
// line: it is what the user has to act on. A calculation's bar with Cancel is the window's, in the strip at its bottom.

using System;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal sealed partial class LightProbesTool
    {
        const string ShowInSceneHelp = "Draw the result or the draft in the Scene view. Click a probe there to see why it is where it is.";
        const string ScenePanelHelp = "The panel in the lower left corner of the Scene view: what each colour means, which probes are drawn and from how far, the next "
            + "problem place, Inspect a point. Off: the probes stay, the panel is gone. It is there only while Show in Scene is on.";
        const string SceneRulesHelp = "Optional, in Project Settings: how this project names its rooms and containers, what is glass, the player's layer.";

        // What the header shows, read once a frame on Layout: a run ends between two events of a frame, and what is drawn
        // must not change between them.
        string headerLine;
        UiState headerState;

        void DrawHeader()
        {
            if (Event.current.type == EventType.Layout)
            {
                ReadPipelineOnFocus();
                ReadHeader();
                ReadNext();
            }
            GUILayout.Space(UiTheme.RowGap);
            DrawPipelineWarning();
            bool error = headerState == UiState.Error;
            using (new EditorGUILayout.HorizontalScope())
            {
                if (!error && !string.IsNullOrEmpty(headerLine))
                    UiStatus.Line(headerState, headerLine);
                GUILayout.FlexibleSpace();
                DrawHeaderSwitches();
            }
            if (error)
                UiStatus.Message(UiState.Error, headerLine);
            GUILayout.Space(UiTheme.RowGap);
            DrawNext();
        }

        void ReadHeader()
        {
            if (run != null)
            {
                headerLine = RunStage();
                headerState = UiState.Running;
                return;
            }
            if (calculateWaits)
            {
                headerLine = WaitingLine() + ".";
                headerState = UiState.Running;
                return;
            }
            headerLine = string.IsNullOrEmpty(status) ? null : OnScreen(StatusText);
            headerState = StatusState;
        }

        void DrawHeaderSwitches()
        {
            bool switched = UiActions.Chip(ref state.showInScene, "Show in Scene", ShowInSceneHelp);
            switched |= UiActions.Chip(ref state.showOverlay, "Scene Panel", ScenePanelHelp);
            if (switched) SceneView.RepaintAll();
            if (UiActions.Row("Scene Rules", SceneRulesHelp, UiTheme.RowLabelWidth))
                OpenSceneRules();
        }

        static void OpenSceneRules() => MeshLabProjectSettingsPage.Open(MeshLabProjectSettingsPage.SceneRules);

        // What a running calculation's bar in the window's strip says: short, so a narrow window does not cut it; the stage is on
        // the tab's own line (RunStage).
        string RunLine()
        {
            string where;
            if (runIsSpace)
                where = "Finding rooms";
            else if (string.IsNullOrEmpty(run.Room))
                where = "Calculating";
            else
                where = char.ToUpperInvariant(run.Room[0]) + run.Room.Substring(1);
            int name = where.IndexOf(" (", StringComparison.Ordinal);
            if (name > 0)
                where = where.Substring(0, name);
            return $"{where}: {run.Progress * 100f:0}% of the whole run ({run.Seconds:0} s)";
        }

        // Between the two parts of a calculation (FindRoomsThenCalculate).
        static string WaitingLine() => JobBlockedBy != null ? "Finding rooms: waits for the other job to end" : "Finding rooms";

        // The room and the stage a run is at (its bar in the window's strip counts).
        string RunStage()
        {
            string room = string.IsNullOrEmpty(run.Room) ? "" : run.Room + ": ";
            string stage = string.IsNullOrEmpty(run.Stage) ? "preparing" : OnScreen(run.Stage);
            return $"{room}{stage}. The editor is not blocked; Cancel stops it.";
        }

        // The last result or error in words.
        // Availability can change after Calculate (Take Result, Undo, scene or draft replacement).
        // The hint also for an empty draft (the warning in the draft panel is for one holding older probes), but only after the
        // calculation's own line: after "Report saved" it would read as if the report were not kept.
        internal string StatusText
        {
            get
            {
                if (statusIsError)
                    return status;
                if (result != null && sceneChanged)
                    return status + " The scene changed. Calculate again before taking the result into the draft.";
                return statusIsOfResult && CanTakeResult && draft.takenResultId != result.Id
                    ? status + " Not kept yet: Take Result puts it into the draft."
                    : status;
            }
        }

        // The state the words above stand for, as the icon before them: an error; nothing calculated; a result of the scene
        // as it was; a result stopped part-way; a whole result.
        internal UiState StatusState
        {
            get
            {
                if (statusIsError) return UiState.Error;
                if (result == null) return UiState.NotRun;
                if (sceneChanged) return UiState.Stale;
                return result.Interrupted ? UiState.Warning : UiState.Ok;
            }
        }
    }
}
