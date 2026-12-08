// VisibilityTurnedOff.cs — the Visibility tab's record of what it turned off (VisibilityHiddenRecord), as a second view of
// its result pane: the objects whose renderers the tab turned off in the open scenes, kept per scene under Library/ so they
// can be turned back on after a restart or a reload of the scene, long after Undo forgot them. A row turns its object back
// on or frames it; Turn All Back On turns every recorded one on; Forget drops the rows that are on again or gone.

using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.UnityMeshLab
{
    internal sealed partial class VisibilityTool
    {
        const string TurnedOffObjectTitle = "Object", TurnedOffSceneTitle = "Scene", TurnedOffStateTitle = "Found", TurnedOffWhenTitle = "Turned off";
        const float TurnedOffStatusColumn = 72f, TurnedOffSceneColumn = 96f, TurnedOffWhenColumn = 92f;

        static readonly GUIContent[] PaneLabels =
        {
            new GUIContent("Result", "The objects the last calculation judged."),
            new GUIContent("Turned off", "The objects the tab turned off in the open scenes, kept per scene: turn them back on, even after a restart."),
        };

        enum TurnedOffStatus { Off, OnAgain, Gone }

        sealed class TurnedOffRow
        {
            public VisibilityHiddenRecord record;
            public VisibilityHiddenRecord.Entry entry;
            public GameObject gameObject;
            // The renderers the tab turned off, resolved in the open scene; null for one that is gone.
            public Renderer[] renderers;
            public string sceneName;
            public DateTime when;

            public TurnedOffStatus Status
            {
                get
                {
                    // Off while any renderer of it is still off, so On stays offered and Forget leaves it; On again
                    // once every one left is on.
                    bool any = false;
                    foreach (var r in renderers)
                    {
                        if (r == null) continue;
                        if (!r.enabled) return TurnedOffStatus.Off;
                        any = true;
                    }
                    return any ? TurnedOffStatus.OnAgain : TurnedOffStatus.Gone;
                }
            }
        }

        // The records of the open scenes by scene path, and their rows; read again when a scene opens or closes, after an
        // Undo, and after the tab turns objects on or off.
        readonly Dictionary<string, VisibilityHiddenRecord> turnedOffRecords = new Dictionary<string, VisibilityHiddenRecord>();
        readonly List<TurnedOffRow> turnedOffRows = new List<TurnedOffRow>();
        Vector2 turnedOffScroll;
        float turnedOffViewHeight = 300f;
        bool turnedOffQueued;

        void TurnedOffEvents(bool on)
        {
            EditorSceneManager.sceneOpened -= OnSceneOpened;
            EditorSceneManager.sceneClosed -= OnSceneClosed;
            EditorSceneManager.sceneSaved -= OnSceneSaved;
            Undo.undoRedoPerformed -= QueueTurnedOff;
            if (!on) return;
            EditorSceneManager.sceneOpened += OnSceneOpened;
            EditorSceneManager.sceneClosed += OnSceneClosed;
            EditorSceneManager.sceneSaved += OnSceneSaved;
            Undo.undoRedoPerformed += QueueTurnedOff;
        }

        void OnSceneOpened(Scene scene, OpenSceneMode mode) => QueueTurnedOff();
        void OnSceneClosed(Scene scene) => QueueTurnedOff();
        // Saved under a new path (Save As): its record is another file.
        void OnSceneSaved(Scene scene) => QueueTurnedOff();

        // Read on the next editor update, never while the pane draws.
        void QueueTurnedOff()
        {
            if (turnedOffQueued) return;
            turnedOffQueued = true;
            Later(() =>
            {
                turnedOffQueued = false;
                RefreshTurnedOff();
            });
        }

        // The open scenes' records read again, their objects found by id: one batch for every scene.
        void RefreshTurnedOff()
        {
            turnedOffRecords.Clear();
            turnedOffRows.Clear();
            var ids = new List<string>();
            var rows = new List<TurnedOffRow>();
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                if (!scene.isLoaded || string.IsNullOrEmpty(scene.path) || turnedOffRecords.ContainsKey(scene.path)) continue;
                var record = VisibilityHiddenRecord.Load(VisibilityHiddenRecord.Folder, scene.path);
                turnedOffRecords[scene.path] = record;
                foreach (var entry in record.entries)
                {
                    DateTime.TryParse(entry.when, null, System.Globalization.DateTimeStyles.RoundtripKind, out var when);
                    rows.Add(new TurnedOffRow { record = record, entry = entry, sceneName = scene.name, when = when, renderers = new Renderer[entry.renderers.Count] });
                    ids.Add(entry.id);
                    ids.AddRange(entry.renderers);
                }
            }
            if (ids.Count > 0)
            {
                var objects = VisibilityHiddenRecord.Resolve(ids);
                int at = 0;
                foreach (var row in rows)
                {
                    row.gameObject = objects[at++] as GameObject;
                    for (int r = 0; r < row.renderers.Length; r++) row.renderers[r] = objects[at++] as Renderer;
                }
            }
            turnedOffRows.AddRange(rows);
            SortTurnedOff();
            Repaint();
        }

        void SortTurnedOff()
        {
            var sort = state.turnedOffSort;
            turnedOffRows.Sort((a, b) =>
            {
                int c = sort.Active ? sort.Order(ByTurnedOffColumn(a, b, sort.by)) : 0;
                // The list's own order: by scene, then by Hierarchy path.
                if (c == 0) c = string.Compare(a.sceneName, b.sceneName, StringComparison.OrdinalIgnoreCase);
                return c != 0 ? c : string.Compare(a.entry.path, b.entry.path, StringComparison.OrdinalIgnoreCase);
            });
        }

        static int ByTurnedOffColumn(TurnedOffRow a, TurnedOffRow b, string column)
        {
            switch (column)
            {
                case TurnedOffObjectTitle: return string.Compare(a.entry.name, b.entry.name, StringComparison.OrdinalIgnoreCase);
                case TurnedOffSceneTitle: return string.Compare(a.sceneName, b.sceneName, StringComparison.OrdinalIgnoreCase);
                case TurnedOffStateTitle: return string.Compare(a.entry.state, b.entry.state, StringComparison.OrdinalIgnoreCase);
                case TurnedOffWhenTitle: return a.when.CompareTo(b.when);
                default: return 0;
            }
        }

        VisibilityHiddenRecord RecordOf(string scenePath)
        {
            if (!turnedOffRecords.TryGetValue(scenePath, out var record))
                turnedOffRecords[scenePath] = record = VisibilityHiddenRecord.Load(VisibilityHiddenRecord.Folder, scenePath);
            return record;
        }

        // SetRenderers' renderers by object, kept in the record of the object's scene: added when turned off, dropped when
        // turned on. An object of a scene never saved has no lasting id and is not kept.
        void RecordToggle(List<(VisibilityResult result, List<Renderer> renderers)> changed, bool on)
        {
            var touched = new HashSet<VisibilityHiddenRecord>();
            int unsaved = 0;
            foreach (var (result, renderers) in changed)
            {
                var go = result.target.gameObject;
                if (go == null) continue;
                string scenePath = go.scene.path;
                if (string.IsNullOrEmpty(scenePath)) { if (!on && renderers.Count > 0) unsaved++; continue; }
                var record = RecordOf(scenePath);
                if (on)
                {
                    // Every renderer of this result is on now: only theirs leave the entry, another result of the same
                    // object (a LODGroup and a root renderer outside its LODs) keeps its own.
                    string id = VisibilityHiddenRecord.IdOf(go);
                    if (id == null) continue;
                    var ids = new List<string>();
                    foreach (var r in result.target.renderers)
                    {
                        string rid = VisibilityHiddenRecord.IdOf(r);
                        if (rid != null) ids.Add(rid);
                    }
                    if (record.RemoveRenderers(id, ids)) touched.Add(record);
                    continue;
                }
                if (renderers.Count == 0) continue;
                var entry = VisibilityHiddenRecord.EntryFor(go, renderers, result.target.path, StateWords(result));
                if (entry == null) { unsaved++; continue; }
                record.Add(entry);
                touched.Add(record);
            }
            SaveRecords(touched);
            if (unsaved > 0)
                SetStatus($"{unsaved} object(s) turned off are in a scene that was never saved: save the scene to keep a record of them.", false);
            RefreshTurnedOff();
        }

        void SaveRecords(IEnumerable<VisibilityHiddenRecord> records)
        {
            foreach (var record in records)
            {
                try { record.Save(VisibilityHiddenRecord.Folder); }
                catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
                {
                    UvtLog.Warn($"[Visibility] Could not save the record of turned off objects of {record.scenePath}: {error.Message}");
                    SetStatus("The record of turned off objects could not be saved: see the Console.", true);
                }
            }
        }

        // The pane's choice between the result and the turned off, while there is anything turned off or it is chosen;
        // true when the turned off were drawn in place of the result.
        bool DrawPaneChoice()
        {
            if (turnedOffRows.Count == 0 && !state.showTurnedOff) return false;
            var labels = new[]
            {
                PaneLabels[0],
                new GUIContent($"{PaneLabels[1].text} ({turnedOffRows.Count})", PaneLabels[1].tooltip),
            };
            int chosen = UiActions.Segments(state.showTurnedOff ? 1 : 0, labels);
            if (chosen != (state.showTurnedOff ? 1 : 0))
            {
                state.showTurnedOff = chosen == 1;
                SaveWindowPreferences();
            }
            if (!state.showTurnedOff) return false;
            DrawTurnedOff();
            return true;
        }

        void DrawTurnedOff()
        {
            int off = 0, done = 0;
            foreach (var row in turnedOffRows)
                if (row.Status == TurnedOffStatus.Off) off++;
                else done++;
            using (new EditorGUILayout.HorizontalScope())
            {
                if (UiActions.Button($"Turn All Back On ({off})", "Turns every recorded object's renderers back on, with Undo, and drops them from the record.",
                        UiRole.Apply, off == 0 ? "Nothing recorded is off." : null, GUILayout.ExpandWidth(false)))
                    Later(() => TurnBackOn(new List<TurnedOffRow>(turnedOffRows)));
                if (UiActions.Button($"Forget On or Gone ({done})", "Drops the rows whose renderers are on again (an Undo, by hand) or that are gone " +
                        "from the scene. The scene does not change.", UiRole.Neutral, done == 0 ? "Every recorded object is still off." : null,
                        GUILayout.ExpandWidth(false)))
                    Later(ForgetDone);
            }
            if (turnedOffRows.Count == 0)
            {
                UiEmptyState.Draw("Nothing turned off", "Objects the tab turns off in a saved scene are kept here, per scene, so they can be " +
                    "turned back on later. The record of a scene shows while it is open.");
                return;
            }
            if (UiList.Header(ref state.turnedOffSort, (null, TurnedOffStatusColumn, false), (TurnedOffObjectTitle, 0f, true),
                    (TurnedOffSceneTitle, TurnedOffSceneColumn, true), (TurnedOffStateTitle, StateColumn, true), (TurnedOffWhenTitle, TurnedOffWhenColumn, true),
                    (null, RowActionsColumn, false)))
            {
                SortTurnedOff();
                SaveWindowPreferences();
                Repaint();
            }
            UiList.Rows(ref turnedOffScroll, ref turnedOffViewHeight, turnedOffRows, DrawTurnedOffRow);
        }

        void DrawTurnedOffRow(TurnedOffRow row)
        {
            using (UiList.Row())
            {
                var status = row.Status;
                switch (status)
                {
                    case TurnedOffStatus.Off: UiStatus.Text(UiState.Ok, "Off", TurnedOffStatusColumn, "Its renderers the tab turned off are off, all or some."); break;
                    case TurnedOffStatus.OnAgain: UiStatus.Text(UiState.Warning, "On again", TurnedOffStatusColumn, "Every renderer of it is on again (an Undo, by hand)."); break;
                    default: UiStatus.Text(UiState.NotRun, "Gone", TurnedOffStatusColumn, "Its renderers are no longer in the scene."); break;
                }
                var go = row.gameObject;
                var content = new GUIContent(row.entry.name ?? "(unnamed)", row.entry.path);
                if (GUILayout.Button(content, EditorStyles.label, GUILayout.MinWidth(UiTheme.NumberWidth), GUILayout.ExpandWidth(true)) && go != null)
                {
                    Selection.activeGameObject = go;
                    EditorGUIUtility.PingObject(go);
                }
                GUILayout.Label(row.sceneName, GUILayout.Width(TurnedOffSceneColumn));
                GUILayout.Label(row.entry.state ?? "", GUILayout.Width(StateColumn));
                GUILayout.Label(row.when == default ? "" : row.when.ToLocalTime().ToString("dd.MM HH:mm"), GUILayout.Width(TurnedOffWhenColumn));
                string gone = go == null ? "The object is no longer in the scene." : null;
                if (UiActions.Row("Frame", "Selects the object and frames it in the Scene view.", UiTheme.RowButtonWidth, UiRole.Neutral, gone))
                    FrameTurnedOff(row);
                if (status == TurnedOffStatus.Off)
                {
                    if (UiActions.Row("On", "Turns the object's renderers back on, with Undo, and drops it from the record.", UiTheme.RowButtonWidth))
                        Later(() => TurnBackOn(new[] { row }));
                }
                else if (UiActions.Row("Forget", "Drops the row. The scene does not change.", UiTheme.RowButtonWidth))
                    Later(() => Forget(new[] { row }));
            }
        }

        static void FrameTurnedOff(TurnedOffRow row)
        {
            Selection.activeGameObject = row.gameObject;
            var view = SceneView.lastActiveSceneView;
            if (view == null) return;
            Bounds bounds = default;
            bool any = false;
            foreach (var r in row.renderers)
            {
                if (r == null) continue;
                if (any) bounds.Encapsulate(r.bounds);
                else { bounds = r.bounds; any = true; }
            }
            if (!any) bounds = new Bounds(row.gameObject.transform.position, Vector3.one);
            view.Frame(bounds, false);
        }

        // The rows' renderers turned back on in one Undo step, and the rows dropped from their records.
        void TurnBackOn(IReadOnlyList<TurnedOffRow> rows)
        {
            var renderers = new List<Renderer>();
            var taken = new HashSet<Renderer>();
            foreach (var row in rows)
                foreach (var r in row.renderers)
                    if (r != null && !r.enabled && taken.Add(r)) renderers.Add(r);
            if (renderers.Count > 0)
            {
                Undo.IncrementCurrentGroup();
                int group = Undo.GetCurrentGroup();
                Undo.RecordObjects(renderers.ToArray(), "Turn renderers back on");
                foreach (var r in renderers)
                {
                    ownToggles[r.GetInstanceID()] = VisibilityScene.ViewSignature(r);
                    r.enabled = true;
                    if (PrefabUtility.IsPartOfPrefabInstance(r))
                        PrefabUtility.RecordPrefabInstancePropertyModifications(r);
                }
                Undo.CollapseUndoOperations(group);
                UvtLog.Info($"[Visibility] Turned {renderers.Count} renderer(s) back on from the record.");
                SceneView.RepaintAll();
            }
            Forget(rows);
        }

        void ForgetDone()
        {
            var done = turnedOffRows.FindAll(row => row.Status != TurnedOffStatus.Off);
            Forget(done);
        }

        void Forget(IReadOnlyList<TurnedOffRow> rows)
        {
            var touched = new HashSet<VisibilityHiddenRecord>();
            // A copy: the rows may be the list being read again.
            foreach (var row in new List<TurnedOffRow>(rows))
                if (row.record.Remove(row.entry.id)) touched.Add(row.record);
            SaveRecords(touched);
            RefreshTurnedOff();
        }
    }
}
