// CleanupTool.Lists.cs — The long lists of the tab: a level's root has thousands of meshes, and the window draws again
// with every move of the mouse. A list of one line per mesh scrolls in itself and draws only the lines in view, its words
// made once when the meshes are read; a list with ticks, whose lines are of different heights, shows its first lines and
// the rest when asked for.

using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    public partial class CleanupTool
    {
        // ── A line per mesh ──

        sealed class MeshLinesList
        {
            // So many lines are seen at once; more scroll.
            const int LinesInView = 10;

            readonly List<(GUIContent name, GUIContent words)> lines = new List<(GUIContent, GUIContent)>();
            Vector2 scroll;

            internal void Clear() => lines.Clear();

            /// <summary>A line of one column, or with <paramref name="words"/> the mesh's name, whole in its tooltip, and what is said of it.</summary>
            internal void Add(string name, string words = null)
                => lines.Add(words == null ? (new GUIContent(name), null) : (new GUIContent(name, name), new GUIContent(words)));

            internal void Draw()
            {
                if (lines.Count == 0) return;
                float height = Mathf.Min(lines.Count, LinesInView) * UiTheme.RowHeight + UiTheme.RowGap * 2f;
                scroll = EditorGUILayout.BeginScrollView(scroll, false, false, GUIStyle.none, GUI.skin.verticalScrollbar, GUI.skin.scrollView, GUILayout.Height(height));
                UiList.InView(scroll.y, height, lines.Count, out int first, out int last);
                GUILayout.Space(first * UiTheme.RowHeight);
                for (int i = first; i < last; i++)
                    using (UiList.Row())
                    {
                        if (lines[i].words == null) EditorGUILayout.LabelField(lines[i].name, EditorStyles.miniLabel);
                        else EditorGUILayout.LabelField(lines[i].name, lines[i].words, EditorStyles.miniLabel);
                    }
                GUILayout.Space((lines.Count - last) * UiTheme.RowHeight);
                EditorGUILayout.EndScrollView();
            }
        }

        // The channels of each mesh, and what Apply would change in it; in all, each channel with the number of its meshes,
        // null for none. The changes are worked out again when the meshes were read or a chip was pressed.
        readonly MeshLinesList channelLines = new MeshLinesList(), changeLines = new MeshLinesList();
        string allAdds, allRemoves;
        bool changesStale;

        void ListChannels()
        {
            channelLines.Clear();
            foreach (var attr in meshReport.attributes) channelLines.Add(attr.meshName, Channels(attr));
            changesStale = true;
        }

        void ListAttributeChanges()
        {
            changesStale = false;
            changeLines.Clear();
            var added = new List<string>();
            var removed = new List<string>();
            var wanted = Wanted();
            foreach (var attr in meshReport.attributes)
            {
                var (adds, removes) = AttributeChanges(attr, wanted);
                added.AddRange(adds);
                removed.AddRange(removes);
                if (adds.Count == 0 && removes.Count == 0) continue;
                var parts = new List<string>();
                if (adds.Count > 0) parts.Add("+" + string.Join(" +", adds));
                if (removes.Count > 0) parts.Add("-" + string.Join(" -", removes));
                changeLines.Add(attr.meshName, string.Join("  ", parts));
            }
            allAdds = InMeshes(added, "to");
            allRemoves = InMeshes(removed, "from");
        }

        // ── Lists with ticks ──

        // So many lines of a list with ticks stand before the rest is asked for: more than one model's list has as a rule, so that
        // a line that Fix takes is hidden only where nobody reads them all.
        const int FewLines = 20;

        // The lists with ticks shown whole, by the name of their keys.
        readonly HashSet<string> wholeLists = new HashSet<string>();

        int LinesShown(string list, int count) => wholeLists.Contains(list) ? count : Mathf.Min(count, FewLines);

        void DrawMoreLines(string list, int count)
        {
            if (count <= FewLines) return;
            bool all = wholeLists.Contains(list);
            if (!MoreChip(ref all, $"Show All {count} Lines", "List every line, or only the first ones. A line that is not listed keeps its tick.")) return;
            if (all) wholeLists.Add(list);
            else wholeLists.Remove(list);
        }

        static bool MoreChip(ref bool all, string showAll, string tooltip) => UiActions.Chip(ref all, all ? "Show Fewer" : showAll, tooltip);

        // Up / Down move the focused line of a list with ticks; true for Space, which ticks it. The list opens for a line that is
        // not listed yet.
        bool TickKey(string list, int count, ref int focus)
        {
            var key = UiList.TickKeys(list, count, ref focus);
            if (UiKeys.Moves(key) && focus >= FewLines) wholeLists.Add(list);
            return key == UiKey.Toggle;
        }

        // ── What Split and Merge say of a line ──

        // Beside splitCandidates and mergeCandidates, line by line: made with them, a level's have thousands of names.
        readonly List<(string title, string note)> splitWords = new List<(string, string)>(), mergeWords = new List<(string, string)>();

        void ListSplitMergeWords()
        {
            splitWords.Clear();
            foreach (var candidate in splitCandidates) splitWords.Add(SplitWords(candidate));
            mergeWords.Clear();
            foreach (var group in mergeCandidates) mergeWords.Add(MergeWords(group));
        }

        static (string title, string note) SplitWords(MeshSplitMerge.SplitCandidate candidate)
        {
            var entry = candidate.entry;
            return ($"LOD{entry.lodIndex} {entry.renderer.name}: {candidate.parts.Count} materials",
                $"Removes {entry.renderer.name}; creates {string.Join(", ", candidate.parts)}.");
        }

        (string title, string note) MergeWords(MeshSplitMerge.MergeGroup group)
        {
            int totalVerts = 0;
            var removed = new List<string>();
            foreach (var e in group.entries)
            {
                var mesh = e.originalMesh ?? e.fbxMesh;
                int verts = mesh != null ? mesh.vertexCount : 0;
                totalVerts += verts;
                removed.Add($"{e.renderer.name} ({UiNumber.Count(verts)} v)");
            }
            return ($"LOD{group.lodIndex} \"{group.material.name}\": {group.entries.Count} objects",
                $"Removes {string.Join(", ", removed)}; creates {MeshSplitMerge.MergedNames(ctx, group).objectName} ({UiNumber.Count(totalVerts)} v).");
        }
    }
}
