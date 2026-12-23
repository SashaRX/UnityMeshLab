// FbxOverwritePrompt.cs — the one question before a save replaces source FBX files.
//
// A save that overwrites files asks once, with every file it would write in one list:
// Cancel writes none, Save All writes every one, and the boxes pick the files Save
// Selected writes (of one file alone there is nothing to pick). Each row says, in a few words, what the save changes in the file
// ("UV2, colours · LOD1–2 added", FbxSaveChanges), how many of its meshes, and how many
// objects in the open scenes show the model: a model placed several times changes
// everywhere it stands, and the row says so before the write.
//
// The answer is read before the save begins, so the save itself never waits on a dialog.
// In batch mode, where no window can be shown, every file is saved, as Unity's own
// dialogs answer there; a test sets Answer to decide instead.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>One file a save would overwrite, and whether it is picked.</summary>
    internal sealed class FbxOverwriteRow
    {
        internal string path;
        /// <summary>The meshes of the file the save changes; below 0 when the caller does not count them.</summary>
        internal int meshes;
        /// <summary>What the save changes in the file, in a few words; null when the caller does not say.</summary>
        internal string changes;
        /// <summary>The objects of the open scenes that show the model (its instances), as "Name (Scene)".</summary>
        internal List<string> instances = new List<string>();
        internal bool save = true;

        internal string FileName => Path.GetFileName(path);
        /// <summary>Placed more than once: the change reaches every one of them.</summary>
        internal bool SeveralInstances => instances.Count > 1;
    }

    /// <summary>The picks of the list, apart from the window that draws them.</summary>
    internal sealed class FbxOverwriteChoice
    {
        internal readonly List<FbxOverwriteRow> rows;
        /// <summary>The save can write some of the files: the ticks and Save Selected are offered. Off for a save that is written whole.</summary>
        internal bool Partial = true;
        /// <summary>Whether there is a pick to make: one file alone is saved or not, by the save's own button.</summary>
        internal bool Picks => Partial && rows.Count > 1;
        /// <summary>The save writes each file anew (a rebuild): its structure, names and placements may change, not only what is named.</summary>
        internal bool Rewrites;
        /// <summary>What of the files' content is gone after the save, in a sentence or two; null when nothing is.</summary>
        internal string Loses;

        internal FbxOverwriteChoice(IEnumerable<FbxOverwriteRow> rows)
            => this.rows = (rows ?? Enumerable.Empty<FbxOverwriteRow>()).Where(r => r != null && !string.IsNullOrEmpty(r.path))
                .GroupBy(r => r.path, StringComparer.OrdinalIgnoreCase).Select(Merge).ToList();

        // A file listed twice (two groups of one save) is one row: its meshes add up. Its placements are one list per
        // look at the scenes, so a list met twice counts once, while two objects of one name stay two.
        static FbxOverwriteRow Merge(IEnumerable<FbxOverwriteRow> same)
        {
            var list = same.ToList();
            var first = list[0];
            if (list.Count == 1) return first;
            return new FbxOverwriteRow
            {
                path = first.path,
                meshes = list.Any(r => r.meshes < 0) ? -1 : list.Sum(r => r.meshes),
                changes = FbxSaveChanges.Join(list.Select(r => r.changes).Distinct()),
                instances = list.Select(r => r.instances).Where(i => i != null).Distinct().SelectMany(i => i).ToList(),
                save = list.Any(r => r.save),
            };
        }

        internal int Picked => rows.Count(r => r.save);
        internal bool AllPicked => Picked == rows.Count;
        internal void PickAll(bool save) { foreach (var row in rows) row.save = save; }

        /// <summary>The files Save Selected writes.</summary>
        internal HashSet<string> Selected()
            => new HashSet<string>(rows.Where(r => r.save).Select(r => r.path), StringComparer.OrdinalIgnoreCase);

        /// <summary>Every file: Save All.</summary>
        internal HashSet<string> All()
            => new HashSet<string>(rows.Select(r => r.path), StringComparer.OrdinalIgnoreCase);

        /// <summary>Why Save Selected is off, or null.</summary>
        internal string SelectedBlockedBy => Picked == 0 ? "Tick the files to save first." : null;

        /// <summary>The line over the list: how many files, and those placed several times.</summary>
        internal string Summary
        {
            get
            {
                int several = rows.Count(r => r.SeveralInstances);
                // A colour variant may have only its prefab there.
                string kind = rows.All(r => SidecarStore.IsFbxPath(r.path)) ? " FBX file" : " file";
                string files = rows.Count + kind + (rows.Count == 1 ? "" : "s");
                string text = $"This save replaces {files} on disk.";
                if (several == 1) text += " One of them is placed several times in the open scenes: every placement changes.";
                else if (several > 1) text += $" {several} of them are placed several times in the open scenes: every placement changes.";
                return text;
            }
        }
    }

    internal static class FbxOverwritePrompt
    {
        /// <summary>Tests decide here: the files to save from the rows offered, null to cancel.</summary>
        internal static Func<FbxOverwriteChoice, HashSet<string>> Answer { get; set; }

        /// <summary>The window's title, the one every overwrite question carries.</summary>
        internal const string Title = "Overwrite FBX";

        /// <summary>
        /// Asks once which of <paramref name="files"/> (path, meshes the save changes) to overwrite, every row saying
        /// <paramref name="changes"/> of its file. The files picked, empty when the user cancelled.
        /// </summary>
        internal static HashSet<string> Ask(string title, string what, IEnumerable<(string path, int meshes)> files, bool partial = true,
            bool rewrites = false, string changes = null, string loses = null)
            => Ask(title, what, (files ?? Enumerable.Empty<(string, int)>()).Select(f => (f.path, f.meshes, changes)), partial, rewrites, loses);

        /// <summary>
        /// Asks once which of <paramref name="files"/> (path, meshes the save changes, what it changes there in a few words)
        /// to overwrite. The files picked, empty when the user cancelled. <paramref name="what"/> names what the save writes
        /// ("UV2 and vertex colours"), <paramref name="loses"/> what of the files is gone after it: a warning over the list.
        /// </summary>
        internal static HashSet<string> Ask(string title, string what, IEnumerable<(string path, int meshes, string changes)> files,
            bool partial = true, bool rewrites = false, string loses = null)
        {
            var listed = (files ?? Enumerable.Empty<(string, int, string)>()).Where(f => !string.IsNullOrEmpty(f.path)).ToList();
            var placed = InstancesInOpenScenes(listed.Select(f => f.path));
            var choice = new FbxOverwriteChoice(listed.Select(f => new FbxOverwriteRow
            {
                path = f.path,
                meshes = f.meshes,
                changes = f.changes,
                instances = placed.TryGetValue(f.path, out var names) ? names : new List<string>(),
            })) { Partial = partial, Rewrites = rewrites, Loses = loses };
            var empty = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (choice.rows.Count == 0) return empty;
            HashSet<string> answer;
            if (Answer != null) answer = Answer(choice);
            else if (Application.isBatchMode) answer = choice.All();
            else answer = FbxOverwriteWindow.Show(title, what, choice);
            if (answer == null) return empty;
            // A save written whole takes every file or none.
            if (!partial && !choice.rows.All(r => answer.Contains(r.path))) return empty;
            return answer;
        }

        /// <summary>
        /// The objects of the open scenes that are placements of each model (an instance root of the FBX, nested in a
        /// prefab instance or not, or an object outside an instance of the model whose MeshFilter shows one of its
        /// meshes), by the FBX's path. One walk over the scenes for every file of the save.
        /// </summary>
        internal static Dictionary<string, List<string>> InstancesInOpenScenes(IEnumerable<string> paths)
        {
            var found = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            var wanted = new HashSet<string>(paths.Where(p => !string.IsNullOrEmpty(p)), StringComparer.OrdinalIgnoreCase);
            if (wanted.Count == 0) return found;
            var meshFiles = new Dictionary<Mesh, string>();
            for (int s = 0; s < EditorSceneManager.sceneCount; s++)
            {
                var scene = EditorSceneManager.GetSceneAt(s);
                if (!scene.isLoaded) continue;
                foreach (var root in scene.GetRootGameObjects())
                {
                    foreach (var t in root.GetComponentsInChildren<Transform>(true))
                    {
                        Note(t.gameObject, scene.name, wanted, found);
                        NoteMeshUser(t.gameObject, scene.name, wanted, found, meshFiles);
                    }
                }
            }
            return found;
        }

        // One object of a scene: a placement of a wanted model is added under the model's path.
        static void Note(GameObject go, string scene, HashSet<string> wanted, Dictionary<string, List<string>> found)
        {
            if (!PrefabUtility.IsAnyPrefabInstanceRoot(go)) return;
            string path = PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(go);
            if (string.IsNullOrEmpty(path) || !wanted.Contains(path)) return;
            if (!found.TryGetValue(path, out var names)) found[path] = names = new List<string>();
            names.Add($"{go.name} ({scene})");
        }

        // An object that shows a mesh of a wanted model without being (inside) an instance of that model.
        static void NoteMeshUser(GameObject go, string scene, HashSet<string> wanted, Dictionary<string, List<string>> found,
            Dictionary<Mesh, string> meshFiles)
        {
            var mesh = go.TryGetComponent<MeshFilter>(out var filter) ? filter.sharedMesh : null;
            if (mesh == null) return;
            if (!meshFiles.TryGetValue(mesh, out string path)) meshFiles[mesh] = path = AssetDatabase.GetAssetPath(mesh);
            if (string.IsNullOrEmpty(path) || !wanted.Contains(path)) return;
            if (string.Equals(PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(go), path, StringComparison.OrdinalIgnoreCase)) return;
            if (!found.TryGetValue(path, out var names)) found[path] = names = new List<string>();
            names.Add($"{go.name} ({scene}, its mesh)");
        }
    }

    /// <summary>The list of files to overwrite, shown modal: nothing else of the editor moves while it waits.</summary>
    internal sealed class FbxOverwriteWindow : EditorWindow
    {
        const float CheckColumn = UiTheme.CheckWidth + UiTheme.RowGap * 2f;
        const float FileColumn = UiTheme.FieldWidth;
        const float MeshesColumn = UiTheme.NumberWidth;
        const float PlacedColumn = UiTheme.RowLabelWidth;
        const float PingColumn = UiTheme.RowButtonWidth;
        const float ButtonWidth = UiTheme.DefaultsWidth * 2f;

        FbxOverwriteChoice choice;
        string what;
        HashSet<string> result;
        Vector2 scroll;
        float viewHeight;

        internal static HashSet<string> Show(string title, string what, FbxOverwriteChoice choice)
        {
            var window = CreateInstance<FbxOverwriteWindow>();
            window.titleContent = new GUIContent(string.IsNullOrEmpty(title) ? FbxOverwritePrompt.Title : title);
            window.choice = choice;
            window.what = what;
            float listHeight = Mathf.Clamp(choice.rows.Count, 3, 12) * UiTheme.RowHeight;
            // A warning over the list takes about two lines of the window, not of the list.
            float warning = string.IsNullOrEmpty(choice.Loses) ? 0f : UiTheme.ActionHeight * 2f;
            window.minSize = new Vector2(UiTheme.ResultMinWidth + UiTheme.SettingsWidth, listHeight + warning + UiTheme.StackedListHeight * .5f);
            // The list hears the keys while the window is up (it takes every key: nothing else of the editor does meanwhile).
            UiKeys.Claim(ListKeys);
            try { UiDialogs.ShowModal(window); }
            finally { UiKeys.Release(); }
            return window.result;
        }

        const string ListKeys = "FbxOverwrite.Files";
        // The row the keys move: Space ticks it, Enter pings its file.
        int focus;

        void OnGUI()
        {
            if (choice == null) { Close(); return; }
            // The whole window is the arrow: a resize cursor of the window under it does not reach through.
            EditorGUIUtility.AddCursorRect(new Rect(0f, 0f, position.width, position.height), MouseCursor.Arrow);
            var e = Event.current;
            if (e.type == EventType.KeyDown && e.keyCode == KeyCode.Escape) { Finish(null); e.Use(); return; }

            EditorGUILayout.Space(UiTheme.SectionGap);
            UiStatus.Line(choice.rows.Any(r => r.SeveralInstances) ? UiState.Warning : UiState.NotRun, choice.Summary);
            if (!string.IsNullOrEmpty(what))
                UiStatus.Note("Written: " + what + (choice.Rewrites
                    ? ". Each file is written anew: its nodes, names and placements can change; a file is replaced whole or not at all."
                    : ". The rest of each file stays as it is; a file is replaced whole or not at all."));
            UiStatus.Message(UiState.Warning, choice.Loses);
            EditorGUILayout.Space(UiTheme.RowGap);

            if (choice.Picks) DrawPickAll();
            else if (choice.rows.Count > 1) UiStatus.Note("These files are saved together: all of them or none.");
            UiList.Header((null, CheckColumn), ("FBX", FileColumn), ("Changes", 0f), ("Meshes", MeshesColumn), ("In scenes", PlacedColumn), (null, PingColumn));
            UiList.Rows(ref scroll, ref viewHeight, choice.rows, DrawRow);
            RowKeys();

            EditorGUILayout.Space(UiTheme.SectionGap);
            using (new EditorGUILayout.HorizontalScope())
            {
                if (UiActions.Button("Cancel", "Save nothing. The files stay as they are, and what was not saved stays unsaved.", UiRole.Neutral, null, GUILayout.Width(ButtonWidth)))
                    Finish(null);
                GUILayout.FlexibleSpace();
                if (choice.Picks && UiActions.Button($"Save Selected ({choice.Picked})", "Overwrite only the ticked files. The others stay as they are, and what is not saved into them stays unsaved.",
                        UiRole.Overwrite, choice.SelectedBlockedBy, GUILayout.Width(ButtonWidth)))
                    Finish(choice.Selected());
                if (UiActions.Button($"Save All ({choice.rows.Count})", "Overwrite every file in the list.", UiRole.Overwrite, null,
                        GUILayout.Width(ButtonWidth)))
                    Finish(choice.All());
            }
            EditorGUILayout.Space(UiTheme.SectionGap);
        }

        void DrawPickAll()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                bool all = choice.AllPicked;
                if (UiActions.Chip(ref all, all ? "All ticked" : $"{choice.Picked} of {choice.rows.Count} ticked",
                        "Tick or clear every file at once."))
                    choice.PickAll(all);
                GUILayout.FlexibleSpace();
            }
        }

        static string Placements(int count)
        {
            if (count == 0) return "not placed";
            return count == 1 ? "1 placement" : count + " placements";
        }

        static string PlacementNames(List<string> names)
        {
            if (names.Count == 0) return "No object of the open scenes shows this model.";
            string text = "Every one of these changes with the file:\n" + string.Join("\n", names.Take(20));
            return names.Count > 20 ? text + $"\n… and {names.Count - 20} more" : text;
        }

        // Up / Down move the focused file, Space ticks it, Enter shows it in the Project window.
        void RowKeys()
        {
            var key = UiList.Keys(ListKeys, ref scroll, viewHeight, choice.rows.Count, () => focus, out int at);
            if (UiKeys.Moves(key)) { focus = at; Repaint(); return; }
            if (at < 0 || at >= choice.rows.Count) return;
            var row = choice.rows[at];
            if (key == UiKey.Toggle && choice.Picks) row.save = !row.save;
            else if (key == UiKey.Enter) Ping(row);
            else return;
            UiKeys.Use(ListKeys);
            Repaint();
        }

        static void Ping(FbxOverwriteRow row)
        {
            var asset = AssetDatabase.LoadMainAssetAtPath(row.path);
            if (asset != null) EditorGUIUtility.PingObject(asset);
        }

        void DrawRow(FbxOverwriteRow row)
        {
            int index = choice.rows.IndexOf(row);
            using (var scope = UiList.Row(index == focus, focusedWindow == this))
            {
                if (UiList.Pressed(ListKeys, scope.rect)) focus = index;
                if (choice.Picks) row.save = EditorGUILayout.Toggle(row.save, GUILayout.Width(CheckColumn));
                else GUILayout.Label(GUIContent.none, GUILayout.Width(CheckColumn));
                GUILayout.Label(new GUIContent(row.FileName, row.path), GUILayout.Width(FileColumn));
                // The words take what the row leaves them and are cut there; the tooltip holds them whole.
                var changes = GUILayoutUtility.GetRect(GUIContent.none, EditorStyles.label, GUILayout.ExpandWidth(true));
                GUI.Label(changes, new GUIContent(row.changes ?? "—", row.changes), EditorStyles.label);
                GUILayout.Label(row.meshes < 0 ? "—" : row.meshes.ToString(), GUILayout.Width(MeshesColumn));
                UiStatus.Text(row.SeveralInstances ? UiState.Warning : UiState.NotRun, Placements(row.instances.Count), PlacedColumn,
                    PlacementNames(row.instances));
                if (UiActions.Row("Ping", "Show the file in the Project window (Enter on the focused row).", PingColumn))
                    Ping(row);
            }
        }

        void Finish(HashSet<string> answer)
        {
            result = answer;
            Close();
        }
    }
}
