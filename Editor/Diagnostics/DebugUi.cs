// DebugUi.cs — the one gate and the shared pieces of the package's diagnostic
// surfaces: Project Settings ▸ Mesh Lab ▸ Developer ▸ Show Debug UI decides whether a
// debug-only tab or section shows and whether a menu item of Diagnostics works (DiagnosticsMenu);
// the banner marks such a section; the log-filter block edits UvtLog's level and categories. Tabs opt in with
// IUvToolDebugOnly and the hub hides them while the setting is off.
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>Marker for a tool tab that exists for diagnostics; the hub shows it only with Show Debug UI on.</summary>
    internal interface IUvToolDebugOnly { }

    internal static class DebugUi
    {
        /// <summary>Project Settings ▸ Mesh Lab ▸ Developer ▸ Show Debug UI.</summary>
        internal static bool Enabled => MeshLabProjectSettings.Instance.showDebugUI;

        /// <summary>
        /// The log categories something writes to, each with what it holds; a line of the Console carries the name after
        /// [MeshLab]. The categories of <see cref="UvtLog.Category"/> left out have no messages: a switch for one would do nothing.
        /// </summary>
        internal static readonly (UvtLog.Category category, string holds)[] LogCategories =
        {
            (UvtLog.Category.General, "Every tab's messages that belong to no category below."),
            (UvtLog.Category.SymSplit, "UV2 Transfer: mirrored halves split into islands of their own."),
            (UvtLog.Category.Repack, "UV2 Transfer: the islands packed into the lightmap, with their density."),
            (UvtLog.Category.Match, "UV2 Transfer: which island of the source each island of an LOD takes its place from."),
            (UvtLog.Category.Topology, "UV2 Transfer: vertices put back where an island was torn."),
            (UvtLog.Category.Validation, "UV2 Transfer: the check of the transferred lightmap UVs."),
            (UvtLog.Category.Benchmark, "This tab and its menu: captures, replays, sweeps, benchmarks and reports."),
            (UvtLog.Category.TransferDiag, "UV2 Transfer: a mesh's transfer in detail."),
            (UvtLog.Category.RemeshDiag, "Remesh & Bake: the health of the mesh, its islands and its atlas."),
        };

        /// <summary>The orange DEBUG strip that tells a diagnostic block apart from the production UI around it.</summary>
        internal static void Banner(string text = "DEBUG  ·  hide via Project Settings ▸ Mesh Lab ▸ Show Debug UI")
        {
            var rect = GUILayoutUtility.GetRect(0, 20f, GUILayout.ExpandWidth(true));
            EditorGUI.DrawRect(rect, new Color(0.55f, 0.35f, 0.10f, 0.30f));
            var style = new GUIStyle(EditorStyles.miniBoldLabel)
            {
                alignment = TextAnchor.MiddleLeft,
                normal = { textColor = new Color(1f, 0.85f, 0.55f) },
            };
            GUI.Label(new Rect(rect.x + 6f, rect.y, rect.width - 12f, rect.height), text, style);
        }

        /// <summary>How much Mesh Lab writes to the Console, and of what.</summary>
        internal static void LogFilters()
        {
            UvtLog.Current = UiFields.Choice("Level", "How much Mesh Lab writes to the Console. The same setting as Log at the top right of the window.",
                UvtLog.Current);
            int hidden = 0;
            foreach (var (category, holds) in LogCategories)
            {
                bool on = UvtLog.IsCategoryEnabled(category);
                bool now = UiFields.Check(category.ToString(), holds + " Off hides its errors too.", on);
                if (now != on) UvtLog.SetCategoryEnabled(category, now);
                if (!now) hidden++;
            }
            if (hidden == 0) return;
            UiStatus.Line(UiState.Warning, (hidden == 1 ? "1 category is hidden" : hidden + " categories are hidden") + ", with the errors in it.");
            if (UiActions.Button("Show All Categories", "Turn every category on again.")) UvtLog.EnabledCategories = UvtLog.Category.All;
        }
    }
}
