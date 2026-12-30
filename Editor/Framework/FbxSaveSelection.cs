using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace SashaRX.MeshLab
{
    /// <summary>The FBX files of a group of models, each with a tick: which of them a save writes.</summary>
    internal static class FbxSaveSelection
    {
        internal static void Sync(IEnumerable<MeshEntry> entries, Dictionary<string, bool> selection)
        {
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in entries)
            {
                if (entry == null || !entry.include || entry.fbxMesh == null) continue;
                string path = AssetDatabase.GetAssetPath(entry.fbxMesh);
                if (!SidecarStore.IsFbxPath(path)) continue;
                paths.Add(path);
                if (!selection.ContainsKey(path)) selection[path] = true;
            }
            foreach (var path in selection.Keys.Where(p => !paths.Contains(p)).ToList()) selection.Remove(path);
        }

        /// <summary>
        /// The files under a fold kept under <paramref name="foldKey"/>, each with its tick; a click on a name shows the file
        /// in the Project window. No more than <paramref name="visibleRows"/> rows stand before the list scrolls.
        /// </summary>
        internal static void Draw(string foldKey, IEnumerable<MeshEntry> entries, Dictionary<string, bool> selection,
            ref Vector2 scroll, int visibleRows)
        {
            // The asset path of every mesh, thousands on a level: once a paint, and the save reads them for itself.
            if (Event.current.type == EventType.Layout) Sync(entries, selection);
            if (selection.Count == 0)
            {
                UiStatus.Note("None of the ticked meshes comes from an FBX file.");
                return;
            }
            int ticked = selection.Values.Count(use => use);
            if (!UiSection.Fold(foldKey, "FBX Files", true, $"{ticked} of {selection.Count} ticked")) return;
            float height = Mathf.Min(selection.Count, visibleRows) * UiTheme.RowHeight + UiTheme.RowGap * 2f;
            scroll = EditorGUILayout.BeginScrollView(scroll, false, false, GUIStyle.none, GUI.skin.verticalScrollbar,
                GUI.skin.scrollView, GUILayout.Height(height));
            foreach (var path in selection.Keys.OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList())
                using (UiList.Row())
                {
                    // A tick draws no tooltip of its own: an empty label over it carries it.
                    selection[path] = EditorGUILayout.Toggle(selection[path], GUILayout.Width(UiTheme.RowIconButtonWidth));
                    GUI.Label(GUILayoutUtility.GetLastRect(), new GUIContent("", "On: the save writes this file. Off: the file is left as it is."));
                    if (GUILayout.Button(new GUIContent(Path.GetFileName(path), path + "\nClick to show it in the Project window."), EditorStyles.label))
                    {
                        var asset = AssetDatabase.LoadMainAssetAtPath(path);
                        if (asset != null) EditorGUIUtility.PingObject(asset);
                    }
                }
            EditorGUILayout.EndScrollView();
        }
    }
}
