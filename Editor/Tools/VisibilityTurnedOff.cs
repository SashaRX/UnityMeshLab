// VisibilityTurnedOff.cs — the Visibility tab's record of what it turned off (VisibilityHiddenRecord), as a second view of
// its result pane: the objects whose renderers the tab turned off in the open scenes, kept per scene under Library/ so they
// can be turned back on after a restart or a reload of the scene, long after Undo forgot them. A row turns its object back
// on or frames it; Turn All Back On turns every recorded one on; Forget drops the rows that are on again or gone.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace SashaRX.MeshLab
{
    internal sealed partial class VisibilityTool
    {
        const string TurnedOffObjectTitle = "Object", TurnedOffSceneTitle = "Scene", TurnedOffStateTitle = "Found", TurnedOffWhenTitle = "Turned off";
        const float TurnedOffStatusColumn = 72f, TurnedOffSceneColumn = 96f, TurnedOffWhenColumn = 92f;

        static readonly GUIContent[] PaneLabels =
        {
            new GUIContent("Result", "The objects of the last Calculate."),
            new GUIContent("Turned off", "The objects this tab turned off in the open scenes, remembered on this computer: turn them back on here, even after a restart."),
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

            // The row is of this entry, its renderers to be found.
            public void Show(VisibilityHiddenRecord.Entry shown, string scene)
            {
                entry = shown;
                sceneName = scene;
                DateTime.TryParse(shown.when, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out when);
                renderers = new Renderer[shown.renderers.Count];
            }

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
                        if (!VisibilityRendererSwitch.Shows(r)) return TurnedOffStatus.Off;
                        any = true;
                    }
                    return any ? TurnedOffStatus.OnAgain : TurnedOffStatus.Gone;
                }
            }
        }

        // The records of the open scenes by scene path, and their rows; read again when a scene opens or closes. What the tab
        // turns off itself is added to both.
        readonly Dictionary<string, VisibilityHiddenRecord> turnedOffRecords = new Dictionary<string, VisibilityHiddenRecord>();
        readonly List<TurnedOffRow> turnedOffRows = new List<TurnedOffRow>();
        Vector2 turnedOffScroll;
        float turnedOffViewHeight = 300f;
        bool turnedOffQueued;
        // An Undo since the rows were read may have brought back objects they did not find.
        bool missingMayBeBack;
        // Each open scene's path as last read: a scene saved under another path (Save As) takes its old record along.
        readonly Dictionary<int, string> turnedOffScenePaths = new Dictionary<int, string>();

        static void TurnedOffEvents(VisibilityTool tab, bool on)
        {
            EditorSceneManager.sceneOpened -= tab.OnSceneOpened;
            EditorSceneManager.sceneClosed -= tab.OnSceneClosed;
            EditorSceneManager.newSceneCreated -= tab.OnSceneCreated;
            EditorSceneManager.sceneSaved -= tab.OnSceneSaved;
            Undo.undoRedoPerformed -= tab.OnUndo;
            EditorApplication.playModeStateChanged -= tab.OnPlayMode;
            if (!on) return;
            EditorSceneManager.sceneOpened += tab.OnSceneOpened;
            EditorSceneManager.sceneClosed += tab.OnSceneClosed;
            EditorSceneManager.newSceneCreated += tab.OnSceneCreated;
            EditorSceneManager.sceneSaved += tab.OnSceneSaved;
            Undo.undoRedoPerformed += tab.OnUndo;
            EditorApplication.playModeStateChanged += tab.OnPlayMode;
        }

        void OnSceneOpened(Scene scene, OpenSceneMode mode)
        {
            QueueTurnedOff();
            Later(ScenesChanged);
        }

        void OnSceneClosed(Scene scene)
        {
            QueueTurnedOff();
            Later(ScenesChanged);
        }

        void OnSceneCreated(Scene scene, NewSceneSetup setup, NewSceneMode mode)
        {
            QueueTurnedOff();
            Later(ScenesChanged);
        }

        // An Undo or a Redo of anything in the editor: the records are no part of it, and a row reads its renderers as they are.
        // Only an object that was gone when the rows were read can stand in the scene again unknown to its row, and it is
        // looked for when the rows are looked at: Unity goes through the whole scene for it.
        void OnUndo()
        {
            turnableDirty = missingMayBeBack = true;
            // An object that was gone when the paint looked for its meshes may be there again, too.
            painted.Clear();
            // Shown again, the tab reads the records anew (OnActivated).
            if (!IsActive) return;
            Repaint();
            if (state.showTurnedOff) Later(FindIfBack);
        }

        void FindIfBack()
        {
            if (!missingMayBeBack) return;
            FindMissing();
            Repaint();
        }

        // The rows with an object or a renderer that is not there look for theirs again, one batch for all of them.
        void FindMissing()
        {
            missingMayBeBack = false;
            var rows = turnedOffRows.FindAll(row => row.gameObject == null || Array.Exists(row.renderers, r => r == null));
            if (rows.Count > 0) FindObjects(rows);
        }

        // What is on in the scene as saved leaves its record (also under a new path, Save As: another file).
        void OnSceneSaved(Scene scene)
        {
            bool known = turnedOffScenePaths.TryGetValue(scene.SessionId(), out string was) && was == scene.path;
            if (!known && !string.IsNullOrEmpty(was)) CarryRecord(was, scene.path);
            // The rows are of the records as they are: read now when a scene opened, closed or moved since, else only what was
            // not there is looked for, so that nothing leaves the record as gone that is back.
            if (!known || turnedOffQueued || !turnedOffRecords.ContainsKey(scene.path)) RefreshTurnedOff();
            else FindMissing();
            PruneSaved(scene);
            // A scene saved for the first time, or under another path: the result can be kept for it now. Only while the scenes
            // loaded are those it was calculated in: with others opened or closed since, it would take the place of theirs.
            string scenes = VisibilityKeptResult.OpenScenes();
            if (results != null && !Running && scenes != null && scenes != resultScenes && VisibilityKeptResult.Loaded() == resultLoaded)
                Keep(resultTime);
        }

        // Save As: the scene under its new path holds the same objects as the old file (their ids differ only by the scene
        // asset's GUID), so the old record's entries are copied over, rebound to the new scene. The old file keeps its own.
        static void CarryRecord(string oldPath, string newPath)
        {
            var old = VisibilityHiddenRecord.Load(VisibilityHiddenRecord.Folder, oldPath);
            if (old.entries.Count == 0) return;
            string oldGuid = AssetDatabase.AssetPathToGUID(oldPath), newGuid = AssetDatabase.AssetPathToGUID(newPath);
            if (string.IsNullOrEmpty(oldGuid) || string.IsNullOrEmpty(newGuid)) return;
            var record = VisibilityHiddenRecord.Load(VisibilityHiddenRecord.Folder, newPath);
            record.TakeFrom(old, oldGuid, newGuid);
            try { record.Save(VisibilityHiddenRecord.Folder); }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                UvtLog.Warn($"[Visibility] Could not save the record of turned off objects of {newPath}: {error.Message}");
            }
        }

        // The scene was saved: the renderers its record holds that are on now, or gone, are on or gone in the file too and
        // leave the record; an entry with none left goes. Until then a restore (On, Turn All Back On, the result's On, an
        // Undo, by hand) leaves the record as it was, so a scene closed without saving still finds them.
        void PruneSaved(Scene scene)
        {
            if (string.IsNullOrEmpty(scene.path) || !turnedOffRecords.TryGetValue(scene.path, out var record)) return;
            var left = new HashSet<TurnedOffRow>();
            bool changed = false;
            foreach (var row in turnedOffRows)
            {
                if (row.record != record) continue;
                var off = new List<Renderer>();
                var done = new List<string>();
                for (int i = 0; i < row.renderers.Length; i++)
                {
                    var renderer = row.renderers[i];
                    // One moved to another scene has another id there.
                    if (renderer == null || renderer.gameObject.scene != scene || VisibilityRendererSwitch.Shows(renderer)) done.Add(row.entry.renderers[i]);
                    else off.Add(renderer);
                }
                if (done.Count == 0 || !record.RemoveRenderers(row.entry.id, done)) continue;
                changed = true;
                row.renderers = off.ToArray();
                if (off.Count == 0) left.Add(row);
            }
            if (!changed) return;
            turnedOffRows.RemoveAll(left.Contains);
            Repaint();
            try { record.Save(VisibilityHiddenRecord.Folder); }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                UvtLog.Warn($"[Visibility] Could not save the record of turned off objects of {record.scenePath}: {error.Message}");
            }
        }

        // Read on the next editor update, never while the pane draws.
        void QueueTurnedOff()
        {
            if (turnedOffQueued) return;
            turnedOffQueued = true;
            Later(() =>
            {
                if (turnedOffQueued) RefreshTurnedOff();
            });
        }

        // The open scenes' records read again, their objects found by id: one batch for every scene.
        void RefreshTurnedOff()
        {
            turnedOffQueued = missingMayBeBack = false;
            turnedOffRecords.Clear();
            turnedOffRows.Clear();
            turnedOffScenePaths.Clear();
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var open = SceneManager.GetSceneAt(i);
                turnedOffScenePaths[open.SessionId()] = open.path;
            }
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                if (!scene.isLoaded || string.IsNullOrEmpty(scene.path) || turnedOffRecords.ContainsKey(scene.path)) continue;
                var record = VisibilityHiddenRecord.Load(VisibilityHiddenRecord.Folder, scene.path);
                turnedOffRecords[scene.path] = record;
                foreach (var entry in record.entries)
                {
                    var row = new TurnedOffRow { record = record };
                    row.Show(entry, scene.name);
                    turnedOffRows.Add(row);
                }
            }
            if (turnedOffRows.Count > 0) FindObjects(turnedOffRows);
            turnableDirty = true;
            SortTurnedOff();
            Repaint();
        }

        // The rows' objects and renderers in the open scenes, by the ids their entries hold: one call of Unity's for all of them.
        static void FindObjects(List<TurnedOffRow> rows)
        {
            var ids = new List<string>();
            foreach (var row in rows)
            {
                ids.Add(row.entry.id);
                ids.AddRange(row.entry.renderers);
            }
            var objects = VisibilityHiddenRecord.Resolve(ids);
            int at = 0;
            foreach (var row in rows)
            {
                row.gameObject = objects[at++] as GameObject;
                for (int r = 0; r < row.renderers.Length; r++) row.renderers[r] = objects[at++] as Renderer;
            }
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

        // Objects of the last Turn Off that no record holds, of a scene never saved: only Undo, or a hand, turns them back on.
        int notRemembered;

        // The renderers just turned off, by object, into the record of the object's scene and the rows. ids: the lasting ids
        // known already (VisibilityHiddenRecord.Asking); the others are asked for here. One turned on again stays recorded
        // until the scene is saved so (PruneSaved): an Undo or a scene closed without saving brings its renderers back off.
        void RecordOff(List<(VisibilityResult result, List<Renderer> renderers)> changed, Dictionary<UnityEngine.Object, string> ids)
        {
            changed = changed.FindAll(c => c.renderers.Count > 0 && c.result.target.gameObject != null);
            var unknown = new List<UnityEngine.Object>();
            foreach (var (result, renderers) in changed)
            {
                if (!ids.ContainsKey(result.target.gameObject)) unknown.Add(result.target.gameObject);
                unknown.AddRange(renderers.FindAll(r => !ids.ContainsKey(r)));
            }
            if (unknown.Count > 0) VisibilityHiddenRecord.Ask(unknown, ids);

            var touched = new HashSet<VisibilityHiddenRecord>();
            var rows = new Dictionary<string, TurnedOffRow>();
            foreach (var row in turnedOffRows) rows[row.entry.id] = row;
            bool unread = false;
            notRemembered = 0;
            foreach (var (result, renderers) in changed)
            {
                var go = result.target.gameObject;
                var entry = VisibilityHiddenRecord.EntryFor(go, renderers, result.target.path, StateWords(result), ids, formerShadows);
                if (entry == null) { notRemembered++; continue; }
                unread |= !turnedOffRecords.ContainsKey(go.scene.path);
                var record = RecordOf(go.scene.path);
                record.Add(entry);
                touched.Add(record);
                if (!rows.TryGetValue(entry.id, out var row))
                {
                    rows[entry.id] = row = new TurnedOffRow { record = record, entry = entry, renderers = Array.Empty<Renderer>() };
                    turnedOffRows.Add(row);
                }
                row.gameObject = go;
                FillRow(row, entry, renderers, ids);
            }
            SaveRecords(touched);
            // A record that was not read with its rows yet may hold more than was added now.
            if (unread) RefreshTurnedOff();
            else SortTurnedOff();
            Repaint();
        }

        // The row takes the entry its record now holds for the object: the renderers just turned off, and those it held before,
        // which the row knows.
        static void FillRow(TurnedOffRow row, VisibilityHiddenRecord.Entry entry, List<Renderer> turnedOff, Dictionary<UnityEngine.Object, string> ids)
        {
            var known = new Dictionary<string, Renderer>();
            for (int i = 0; i < row.renderers.Length; i++) known[row.entry.renderers[i]] = row.renderers[i];
            foreach (var renderer in turnedOff)
                if (ids[renderer] != null) known[ids[renderer]] = renderer;
            row.Show(entry, row.gameObject.scene.name);
            for (int i = 0; i < row.renderers.Length; i++) known.TryGetValue(entry.renderers[i], out row.renderers[i]);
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
                if (state.showTurnedOff) Later(FindIfBack);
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
                if (UiActions.Button($"Turn All Back On ({off})", "Turns every object of this list back on, its shadow as it was, with Undo. They leave the list when the scene is saved so.",
                        UiRole.Apply, off == 0 ? "Nothing in this list is off." : null, GUILayout.ExpandWidth(false)))
                    Later(() => TurnBackOn(new List<TurnedOffRow>(turnedOffRows)));
                if (UiActions.Button($"Export ({turnedOffRows.Count})…", "Writes this list to a file: CSV for a spreadsheet or JSON for a script.",
                        UiRole.Neutral, turnedOffRows.Count == 0 ? "Nothing is in this list." : JobBlockedBy, GUILayout.ExpandWidth(false)))
                    ExportMenu(true);
                if (UiActions.Button($"Forget On or Gone ({done})", "Takes out of this list the objects that are on again (an Undo, by hand) or gone " +
                        "from the scene. The scene does not change.", UiRole.Neutral, done == 0 ? "Every object of this list is still off." : null,
                        GUILayout.ExpandWidth(false)))
                    Later(ForgetDone);
            }
            if (turnedOffRows.Count == 0)
            {
                UiEmptyState.Draw("Nothing turned off", "Objects this tab turns off are listed here while their scene is open, so they can be " +
                    "turned back on at any time. Only for scenes that were saved once.");
                return;
            }
            if (UiList.Header(ref state.turnedOffSort, (null, TurnedOffStatusColumn, false, null),
                    (TurnedOffObjectTitle, 0f, true, "The object this tab turned off. A click selects it."),
                    (TurnedOffSceneTitle, TurnedOffSceneColumn, true, "The scene the object is in."),
                    (TurnedOffStateTitle, StateColumn, true, "The state the object had in the result when it was turned off."),
                    (TurnedOffWhenTitle, TurnedOffWhenColumn, true, "When the object was turned off: day, month and time."),
                    (null, RowActionsColumn, false, null)))
            {
                SortTurnedOff();
                SaveWindowPreferences();
                Repaint();
            }
            turnedOffRowPicked = PickedTurnedOff();
            rowFocused = EditorWindow.focusedWindow is UvToolHub;
            UiList.Rows(ref turnedOffScroll, ref turnedOffViewHeight, turnedOffRows, DrawTurnedOffRow);
            TurnedOffKeys();
        }

        const string TurnedOffKeysName = "Visibility.TurnedOff";
        // The row the keys start from and the band stands on, by its entry: the rows are read again after every change.
        TurnedOffRow turnedOffRowPicked;
        string turnedOffPicked;
        // The selection the pick was made with: another one, made in the Hierarchy or the Scene view, picks its own row.
        GameObject turnedOffPickedWith;

        TurnedOffRow PickedTurnedOff()
        {
            var selected = Selection.activeGameObject;
            if (selected != turnedOffPickedWith)
            {
                turnedOffPickedWith = selected;
                turnedOffPicked = selected == null ? null : turnedOffRows.Find(row => row.gameObject == selected)?.entry.id;
            }
            return turnedOffPicked == null ? null : turnedOffRows.Find(row => row.entry.id == turnedOffPicked);
        }

        // An object gone from the scene is picked all the same, so the keys go on past its row.
        void PickTurnedOff(TurnedOffRow row)
        {
            if (row.gameObject != null) Selection.activeGameObject = row.gameObject;
            turnedOffPickedWith = Selection.activeGameObject;
            turnedOffPicked = row.entry.id;
        }

        // Up and Down (and a page, Home, End) move through the list, F frames the picked row's object, as in the result's list.
        void TurnedOffKeys()
        {
            var key = UiList.Keys(TurnedOffKeysName, ref turnedOffScroll, turnedOffViewHeight, turnedOffRows.Count,
                () => turnedOffRowPicked != null ? turnedOffRows.IndexOf(turnedOffRowPicked) : -1, out int at);
            if (key == UiKey.Frame && at >= 0)
            {
                var framed = turnedOffRows[at];
                if (framed.gameObject == null) return;
                UiKeys.Use(TurnedOffKeysName);
                Later(() => FrameTurnedOff(framed));
                return;
            }
            if (!UiKeys.Moves(key) || at < 0) return;
            PickTurnedOff(turnedOffRows[at]);
            Repaint();
        }

        void DrawTurnedOffRow(TurnedOffRow row)
        {
            bool onBand = row == turnedOffRowPicked;
            using (UiList.Row(onBand, rowFocused))
            {
                var status = row.Status;
                switch (status)
                {
                    case TurnedOffStatus.Off: UiStatus.Text(UiState.Ok, "Off", TurnedOffStatusColumn, "What this tab turned off of it is off, all or some.", onBand); break;
                    case TurnedOffStatus.OnAgain: UiStatus.Text(UiState.Warning, "On again", TurnedOffStatusColumn, "All of it is on again. It leaves this list when the scene is saved so; Forget takes it out now.", onBand); break;
                    default: UiStatus.Text(UiState.NotRun, "Gone", TurnedOffStatusColumn, "It is no longer in the scene.", onBand); break;
                }
                var go = row.gameObject;
                var content = new GUIContent(row.entry.name ?? "(unnamed)", row.entry.path);
                if (GUILayout.Button(content, EditorStyles.label, GUILayout.MinWidth(UiTheme.NumberWidth), GUILayout.ExpandWidth(true)) && go != null)
                {
                    UiKeys.Claim(TurnedOffKeysName);
                    PickTurnedOff(row);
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
                    if (UiActions.Row("On", "Turns the object back on, its shadow as it was, with Undo. It leaves this list when the scene is saved so.", UiTheme.RowButtonWidth))
                        Later(() => TurnBackOn(new[] { row }));
                }
                else if (UiActions.Row("Forget", "Takes the object out of this list. The scene does not change.", UiTheme.RowButtonWidth))
                    Later(() => Forget(new[] { row }));
            }
        }

        static void FrameTurnedOff(TurnedOffRow row)
        {
            // Put off from a key: the object may be gone by now.
            if (row.gameObject == null) return;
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

        // The rows' renderers turned back on in one Undo step. The rows stay, On again, until the scene is saved so (PruneSaved).
        void TurnBackOn(IReadOnlyList<TurnedOffRow> rows)
        {
            var renderers = new List<Renderer>();
            var former = new Dictionary<Renderer, ShadowCastingMode>();
            foreach (var row in rows)
                for (int i = 0; i < row.renderers.Length; i++)
                {
                    var r = row.renderers[i];
                    if (r == null || VisibilityRendererSwitch.Shows(r) || former.ContainsKey(r)) continue;
                    former[r] = row.entry.Former(row.entry.renderers[i]);
                    renderers.Add(r);
                }
            if (renderers.Count == 0) return;
            Switch(renderers, true, "Turn objects back on", r => former[r]);
            UvtLog.Info($"[Visibility] Turned {renderers.Count} renderer(s) back on from the record.");
            SceneView.RepaintAll();
            Repaint();
        }

        void ForgetDone()
        {
            var done = turnedOffRows.FindAll(row => row.Status != TurnedOffStatus.Off);
            Forget(done);
        }

        void Forget(IReadOnlyList<TurnedOffRow> rows)
        {
            // By their ids: the list may have been read anew since the button.
            var ids = new HashSet<string>();
            foreach (var row in rows) ids.Add(row.entry.id);
            var touched = new HashSet<VisibilityHiddenRecord>();
            foreach (var row in turnedOffRows)
                if (ids.Contains(row.entry.id) && row.record.Remove(row.entry.id)) touched.Add(row.record);
            turnedOffRows.RemoveAll(row => ids.Contains(row.entry.id));
            SaveRecords(touched);
            Repaint();
        }

        // ── Export ──

        // CSV or JSON, chosen from a menu under the button; written on the next editor update.
        void ExportMenu(bool turnedOff)
        {
            var menu = new GenericMenu();
            menu.AddItem(new GUIContent("CSV (spreadsheet)…"), false, () => Later(() => Export(turnedOff, false)));
            menu.AddItem(new GUIContent("JSON…"), false, () => Later(() => Export(turnedOff, true)));
            menu.ShowAsContext();
        }

        // The list as it stands now: the file's place is asked for first, then its rows are read a few a step (Unity is slow to
        // give the objects' lasting ids) and written on a worker.
        void Export(bool turnedOff, bool json)
        {
            string busy = JobBlockedBy;
            if (busy != null) { SetStatus(busy, true); return; }
            if (!turnedOff && listDirty) RebuildList();
            var off = new List<TurnedOffRow>(turnedOffRows);
            var shown = listed.FindAll(r => r.target.gameObject != null);
            if ((turnedOff ? off.Count : shown.Count) == 0) { SetStatus("Nothing to export.", false); return; }
            string scenes = OpenSceneNames();
            string list = turnedOff ? "Turned off" : "Visibility result";
            string name = $"Visibility_{(scenes.Length == 0 ? "Untitled" : scenes.Split(',')[0].Trim())}_{(turnedOff ? "TurnedOff" : "Result")}";
            string extension = json ? "json" : "csv";
            string folder = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            string path = UiDialogs.SaveFile($"Export {list}", folder, name, extension);
            if (string.IsNullOrEmpty(path)) return;
            var rows = new List<VisibilityExport.Row>();
            string problem = null;
            bool written = false;
            StartAside(new UiJob(ToolName)
                .InSlices("Reading the list", () => turnedOff ? TurnedOffExportRows(off, rows) : ListedExportRows(shown, rows))
                .OnWorker("Writing the file", worker =>
                {
                    string text = json ? VisibilityExport.Json(list, scenes, rows) : VisibilityExport.Csv(rows);
                    // A Cancel from here on comes too late: the file is written, and the end says so.
                    worker.ThrowIfCancelled();
                    try
                    {
                        WholeFile.WriteAllText(path, text);
                        written = true;
                    }
                    catch (Exception error) when (error is IOException || error is UnauthorizedAccessException) { problem = error.Message; }
                }), "Exporting the list", (outcome, error) => Exported(path, rows.Count, outcome == UiJobOutcome.Cancelled && !written, problem ?? error?.Message));
        }

        void Exported(string path, int count, bool cancelled, string problem)
        {
            if (cancelled) { SetStatus("Cancelled.", false); return; }
            if (problem != null)
            {
                UvtLog.Warn($"[Visibility] Could not write {path}: {problem}");
                SetStatus($"Could not write {Path.GetFileName(path)}: see the Console.", true);
                return;
            }
            UvtLog.Info($"[Visibility] Exported {count} object(s) to {path}");
            SetStatus($"Exported {count} object(s) to {Path.GetFileName(path)}.", false);
        }

        static string OpenSceneNames()
        {
            var names = new List<string>();
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                if (scene.isLoaded && !string.IsNullOrEmpty(scene.name)) names.Add(scene.name);
            }
            return string.Join(", ", names);
        }

        // The listed results as rows, as many a step as objects are asked for their lasting ids at once. One deleted meanwhile
        // is left out.
        static IEnumerator<float> ListedExportRows(List<VisibilityResult> shown, List<VisibilityExport.Row> rows)
        {
            var objects = new List<UnityEngine.Object>(VisibilityHiddenRecord.IdsAtOnce);
            for (int at = 0; at < shown.Count; at += VisibilityHiddenRecord.IdsAtOnce)
            {
                int first = rows.Count;
                objects.Clear();
                for (int i = at; i < shown.Count && i < at + VisibilityHiddenRecord.IdsAtOnce; i++)
                {
                    if (shown[i].target.gameObject == null) continue;
                    rows.Add(ListedExportRow(shown[i]));
                    objects.Add(shown[i].target.gameObject);
                }
                // An object of a scene never saved has none.
                var ids = VisibilityHiddenRecord.IdsOf(objects);
                for (int i = 0; i < ids.Length; i++) rows[first + i].id = ids[i] ?? "";
                yield return (float)at / shown.Count;
            }
        }

        static VisibilityExport.Row ListedExportRow(VisibilityResult r)
        {
            var go = r.target.gameObject;
            var size = r.target.bounds.size;
            return new VisibilityExport.Row
            {
                name = r.target.name ?? go.name, path = r.target.path ?? "", scene = go.scene.name, state = StateWords(r),
                seenPercent = r.Share * 100f, triangles = r.target.triangleCount, size = Mathf.Max(size.x, Mathf.Max(size.y, size.z)),
                centre = r.target.bounds.center, nearestSeen = r.nearestSeen, underGround = r.underGround,
                renderers = RendererWords(r.target.renderers),
            };
        }

        static IEnumerator<float> TurnedOffExportRows(List<TurnedOffRow> off, List<VisibilityExport.Row> rows)
        {
            foreach (var row in off)
            {
                rows.Add(TurnedOffExportRow(row));
                yield return (float)rows.Count / off.Count;
            }
        }

        static VisibilityExport.Row TurnedOffExportRow(TurnedOffRow t)
        {
            var row = new VisibilityExport.Row
            {
                name = t.entry.name ?? "", path = t.entry.path ?? "", scene = t.sceneName ?? "", state = t.entry.state ?? "",
                renderers = t.Status == TurnedOffStatus.Off ? RendererWords(t.renderers)
                    : t.Status == TurnedOffStatus.OnAgain ? "On again" : "Gone",
                turnedOff = t.entry.when ?? "", id = t.entry.id ?? "",
            };
            bool any = false;
            Bounds bounds = default;
            foreach (var r in t.renderers)
            {
                if (r == null) continue;
                if (any) bounds.Encapsulate(r.bounds);
                else { bounds = r.bounds; any = true; }
            }
            if (any)
            {
                row.centre = bounds.center;
                row.size = Mathf.Max(bounds.size.x, Mathf.Max(bounds.size.y, bounds.size.z));
            }
            return row;
        }

        // On, Off or Partly off, by the renderers that are still there.
        static string RendererWords(Renderer[] renderers)
        {
            int on = 0, off = 0;
            foreach (var r in renderers)
            {
                if (r == null) continue;
                if (VisibilityRendererSwitch.Shows(r)) on++;
                else off++;
            }
            if (on + off == 0) return "Gone";
            return off == 0 ? "On" : on == 0 ? "Off" : "Partly off";
        }
    }
}
