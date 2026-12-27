// UvTransferWorkflow.MeshParts.cs — a model of many meshes in UV2 Transfer: the meshes listed by name
// (a mesh with its LODs together) in a column at the right of the canvas (IUvToolMeshPanel), with
// Atlas per mesh over them. The ticks here are the only ones: a mesh with all its LODs, one LOD of a
// mesh (the row opened), or a LOD of every mesh at once. A click on a name shows that mesh alone.
//
// Make Lightmap UVs follows the ticks: with some meshes unticked it is the full pipeline with those
// switched off for the run (MeshEntry.include, which every stage already honours) and pipelineScope set:
// the rewind to the imported meshes, the auto-tune's saved copies, its score and its chosen result then
// leave the other meshes alone. Without Atlas per mesh the ticked ones share an atlas of their own.
// ↻ redoes one mesh the same way. That needs Atlas per mesh: in one shared atlas a mesh packed alone would
// lie over the others, so there it asks whether to make the whole model again instead.
// Make Selected Only (UvTransferWorkflow.Panel.cs, under the main button) runs over the mesh picked in the list, or
// the ones selected in the Hierarchy, whatever else is ticked and with Atlas per mesh on or off: the user's choice,
// said beside it. ↻ is no replacement for it, and neither are the ticks: they have to be taken off and put back.
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;

namespace SashaRX.MeshLab
{
    public partial class UvTransferWorkflow : IUvToolMeshPanel
    {
        // The entries a run over one mesh may change; null: the run changes every entry.
        HashSet<MeshEntry> pipelineScope;
        Vector2 meshPartsScroll;
        // Measured when the list is drawn; until then a height that fills most windows.
        float meshPartsViewHeight = 300f;

        // The meshes the last run over a part of the model left alone although they are ticked (Make Selected Only, ↻); null
        // after a run over every ticked mesh. What the tab says of the result asks nothing of them: they were not to be made.
        // After the run only the meshes with nothing new on any LOD stay in it: one made in part misses the rest.
        HashSet<MeshEntry> leftAside;

        bool LeftWithoutUv2(MeshEntry e) => leftAside != null && leftAside.Contains(e) && !HasNewUv2(e);

        // After a run over scope, the ticks put back: what the meshes left alone hold is judged as before the run.
        // transferDated: the Transfer they hold was made with other settings of its own than the run began with.
        void JudgeLeftAside(HashSet<MeshEntry> scope, bool transferDated)
        {
            static string Key(MeshEntry e) => PartKey(e) ?? string.Empty;
            var made = new HashSet<string>(ctx.MeshEntries.Where(e => e != null && HasNewUv2(e)).Select(Key));
            leftAside?.RemoveWhere(e => made.Contains(Key(e)));

            if (stageOutcome[5] == StageStatus.Failed) return;
            // The run's meshes have no other LODs, so it skipped the Transfer the others still hold: that one is judged by its
            // own settings, not as skipped.
            if (stageOutcome[5] == StageStatus.Skipped && stageRunTransfer
                && ctx.MeshEntries.Any(e => e != null && e.include && !scope.Contains(e) && e.transferredMesh != null))
            {
                stageOutcome[5] = StageStatus.Idle;
                if (transferDated) ForgetTransferOutcome();
            }
            // A LOD left alone whose source lost the atlas it was made from to a later run (this one, or Repack Only): the run's
            // settings, taken for the whole model, would pass it as up to date. The ticked sources first, as Transfer takes them.
            var sources = ctx.MeshEntries.Where(e => e != null && e.lodIndex == ctx.SourceLodIndex).OrderByDescending(e => e.include).ToList();
            if (sources.Count > 0 && ctx.MeshEntries.Any(e => e != null && e.include && !scope.Contains(e)
                    && e.lodIndex != ctx.SourceLodIndex && HasNewUv2(e) && SourceFor(e, sources).uv2Run > e.uv2Run))
                ForgetTransferOutcome();
        }

        bool InPipelineScope(MeshEntry e) => pipelineScope == null || pipelineScope.Contains(e);

        static string PartKey(MeshEntry e) => e.meshGroupKey ?? (e.renderer ? e.renderer.name : null);

        /// <summary>The meshes by name, in the order of the entries, each with its entries on every LOD.</summary>
        internal static List<(string key, List<MeshEntry> entries)> MeshParts(IEnumerable<MeshEntry> entries)
        {
            var parts = new List<(string key, List<MeshEntry> entries)>();
            var index = new Dictionary<string, int>();
            foreach (var e in entries)
            {
                string key = e == null ? null : PartKey(e);
                if (key == null) continue;
                if (!index.TryGetValue(key, out int i))
                {
                    index[key] = i = parts.Count;
                    parts.Add((key, new List<MeshEntry>()));
                }
                parts[i].entries.Add(e);
            }
            return parts;
        }

        /// <summary>
        /// The entries a run over the mesh <paramref name="key"/> takes: its own on every LOD that are
        /// on; every entry showing a copy of one of them (<paramref name="copies"/>, as
        /// <see cref="MeshInstances.Copies(IEnumerable{MeshEntry}, int)"/> finds them: same asset, name
        /// and content), so all copies take one result; and every LOD of a mesh a copy brings in, so
        /// its other LODs follow the atlas it takes. Closed over both until nothing more joins.
        /// </summary>
        internal static HashSet<MeshEntry> MeshPartScope(IEnumerable<MeshEntry> entries, string key,
            IReadOnlyDictionary<MeshEntry, MeshEntry> copies) => MeshPartScope(entries, new[] { key }, copies);

        /// <summary>The entries a run over the meshes <paramref name="partKeys"/> takes, as for one mesh.</summary>
        internal static HashSet<MeshEntry> MeshPartScope(IEnumerable<MeshEntry> entries, IEnumerable<string> partKeys,
            IReadOnlyDictionary<MeshEntry, MeshEntry> copies)
        {
            var on = entries.Where(e => e != null && e.include).ToList();
            var keys = new HashSet<string>(partKeys);
            var scope = new HashSet<MeshEntry>();
            while (true)
            {
                int before = scope.Count;
                foreach (var e in on) if (keys.Contains(PartKey(e))) scope.Add(e);
                if (copies != null)
                {
                    // A copy and the entry it copies form a family: one member in scope takes the family.
                    var families = new HashSet<MeshEntry>(scope.Select(e => copies.TryGetValue(e, out var c) ? c : e));
                    foreach (var kv in copies)
                        if (families.Contains(kv.Value)) { scope.Add(kv.Key); scope.Add(kv.Value); }
                }
                foreach (var e in scope) keys.Add(PartKey(e));
                if (scope.Count == before) return scope;
            }
        }

        /// <summary>
        /// The rows the list draws, one under the other: All meshes (part -1), every mesh of <paramref name="parts"/> by its
        /// index, and under an open one its LODs, each with its entry.
        /// </summary>
        internal static List<(int part, MeshEntry lod)> MeshPartRows(List<(string key, List<MeshEntry> entries)> parts, HashSet<string> open)
        {
            var rows = new List<(int part, MeshEntry lod)>(parts.Count + 1) { (-1, null) };
            for (int i = 0; i < parts.Count; i++)
            {
                rows.Add((i, null));
                if (parts[i].entries.Count < 2 || !open.Contains(parts[i].key)) continue;
                foreach (var e in parts[i].entries.OrderBy(e => e.lodIndex)) rows.Add((i, e));
            }
            return rows;
        }

        /// <summary>
        /// Why a mesh, its entries in <paramref name="part"/>, cannot be redone now, or null. <paramref name="run"/> and
        /// <paramref name="nothing"/> are RunBlockedBy and NothingToMake, the same for every row: the second goes through the
        /// model's meshes, so the list reads both once.
        /// </summary>
        string RedoBlockedBy(List<MeshEntry> part, string run, string nothing)
        {
            if (run != null) return run;
            if (!part.Any(e => e.include)) return "The mesh is not ticked. Tick it first.";
            if (!part.Any(e => e.include && e.lodIndex == ctx.SourceLodIndex))
                return "Its LOD" + ctx.SourceLodIndex + " is not ticked, and the layout is made from it. Open the row and tick it.";
            return nothing;
        }

        const string AtlasPerMeshPanelTooltip =
            "On: each mesh with its LODs gets a layout of its own over the whole square, one lightmap for each mesh. A mesh can then be redone alone (↻).\n"
            + "Off: all meshes share one layout, one lightmap for the model. Right for a model that is one object.";

        const string ShowLodsTooltip = "Show its LODs, each with a tick of its own.";

        const string MeshTickTooltip = "Ticked: a run works on this mesh, with its LODs. Not ticked: it keeps the UV2 it has. "
            + "A dash: only some of its LODs are ticked, and a click ticks them all.";

        // The right column beside the canvas: the model's meshes and the rows of their list, read once per layout event.
        List<(string key, List<MeshEntry> entries)> panelParts;
        List<(int part, MeshEntry lod)> panelRows;

        bool IUvToolMeshPanel.HasMeshPanel
        {
            get
            {
                if (ctx == null || ctx.MeshEntries == null) return false;
                if (Event.current == null || Event.current.type == EventType.Layout || panelParts == null)
                {
                    panelParts = MeshParts(ctx.MeshEntries.Where(e => e != null && e.renderer != null && e.originalMesh != null));
                    panelRows = MeshPartRows(panelParts, openParts);
                }
                return panelParts.Count > 1;
            }
        }

        // Where the ticks stand: a model of several meshes has them in this list, one of a single mesh in Fine-tuning.
        bool TicksInMeshList => panelParts != null && panelParts.Count > 1;

        static string TicksPlace(bool meshList) => meshList ? "in the list at the right" : "in Fine-tuning ▸ LODs to work on";

        void IUvToolMeshPanel.DrawMeshPanel(float width) => WatchSettings(() => DrawMeshPanel(width));

        void DrawMeshPanel(float width)
        {
            var parts = panelParts;
            if (parts == null || parts.Count <= 1) return;
            // The picked mesh by name → its index in the previewed LOD (-1: all), as the canvas and 3D view read it.
            if (!string.IsNullOrEmpty(ctx.IsolatedMeshGroupKey))
                ctx.IsolatedMeshGroup = ctx.BuildGroupKeys(ctx.PreviewLod).IndexOf(ctx.IsolatedMeshGroupKey);

            // Every row fills the width the column has and clips its words: nothing in it is wider than the column.
            using (new EditorGUILayout.VerticalScope(GUILayout.Width(width), GUILayout.ExpandHeight(true)))
            {
                int on = parts.Count(p => p.entries.Any(e => e.include));
                GUILayout.Label(new GUIContent("Meshes  " + on + " / " + parts.Count,
                    "The model's meshes, each with its LODs. Ticked: Make Lightmap UVs works on it. Not ticked: it keeps the UV2 it has. Click a name to see that mesh alone."),
                    EditorStyles.boldLabel);

                using (new EditorGUI.DisabledScope(SettingsHeld))
                {
                    bool perMesh = UiFields.Tick("Atlas per mesh", AtlasPerMeshPanelTooltip, ctx.RepackPerMesh, width - 2f * UiTheme.RowGap);
                    if (perMesh != ctx.RepackPerMesh)
                    {
                        ctx.RepackPerMesh = perMesh;
                        ctx.ClearAllCaches();
                        RequestRepaint?.Invoke();
                    }
                }

                using (new EditorGUILayout.HorizontalScope())
                {
                    if (UiActions.Button("All", "Tick every mesh, on every LOD.", blockedBy: Busy,
                            options: GUILayout.MinWidth(UiTheme.SmallLabelWidth)))
                        SetIncluded(ctx.MeshEntries, true);
                    if (UiActions.Button("None", "Untick every mesh: then tick only the ones to work on.", blockedBy: Busy,
                            options: GUILayout.MinWidth(UiTheme.SmallLabelWidth)))
                        SetIncluded(ctx.MeshEntries, false);
                }
                DrawLodTickChips(parts);
                EditorGUILayout.Space(UiTheme.RowGap);

                bool windowFocused = EditorWindow.focusedWindow is UvToolHub;
                string run = RunBlockedBy, nothing = run == null ? NothingToMake(null) : null;
                // Only the rows in view are drawn: a building has hundreds of meshes.
                UiList.Rows(ref meshPartsScroll, ref meshPartsViewHeight, panelRows, row =>
                {
                    if (row.part < 0) DrawAllMeshesRow(windowFocused);
                    else if (row.lod == null)
                    {
                        var (key, entries) = parts[row.part];
                        DrawMeshPartRow(key, entries, row.part + 1, windowFocused, RedoBlockedBy(entries, run, nothing));
                    }
                    else
                        using (new EditorGUI.DisabledScope(SettingsHeld)) DrawTickRow(row.lod, UiTheme.CheckWidth + UiTheme.TreeIndent);
                });
                MeshPartKeysRead(parts);
            }
        }

        void DrawAllMeshesRow(bool windowFocused)
        {
            using var scope = UiList.Row();
            if (UiList.Pressed(MeshPartKeys, scope.rect)) meshPartFocus = 0;
            if (meshPartFocus == 0) UiList.Focus(scope.rect, windowFocused);
            GUILayout.Space(2f * UiTheme.CheckWidth + UiTheme.RowIconButtonWidth + 2f * UiTheme.RowGap);
            if (UiActions.Pick(string.IsNullOrEmpty(ctx.IsolatedMeshGroupKey), "All meshes", "See every mesh together."))
                ShowMeshAtlas(null);
        }

        // A LOD of every mesh ticked or unticked at once, as a row of chips; none for a model without LODs.
        void DrawLodTickChips(List<(string key, List<MeshEntry> entries)> parts)
        {
            if (WithoutLodGroup || ctx.LodCount < 2) return;
            using (new EditorGUI.DisabledScope(SettingsHeld))
            using (new EditorGUILayout.HorizontalScope())
            {
                for (int li = 0; li < ctx.LodCount; li++)
                {
                    int lod = li;
                    var entries = parts.SelectMany(p => p.entries).Where(e => e.lodIndex == lod).ToList();
                    if (entries.Count == 0) continue;
                    bool on = entries.All(e => e.include);
                    if (UiActions.Chip(ref on, "LOD" + li, "LOD" + li + " of every mesh: pressed while all are ticked. A click ticks or unticks them together."))
                        SetIncluded(entries, on);
                }
                GUILayout.FlexibleSpace();
            }
        }

        const string MeshPartKeys = "UvTransfer.Meshes";
        // The meshes whose rows are open, their LODs under them.
        readonly HashSet<string> openParts = new HashSet<string>();
        // The row the keys focus: 0 is All meshes, 1.. the meshes in the list's order; -1: none yet.
        int meshPartFocus = -1;

        // Up / Down move the focused row and show that mesh alone (All: every mesh), as a click on its name; Space ticks the mesh.
        void MeshPartKeysRead(List<(string key, List<MeshEntry> entries)> parts)
        {
            if (meshPartFocus < 0)
            {
                int picked = parts.FindIndex(p => p.key == ctx.IsolatedMeshGroupKey);
                meshPartFocus = picked + 1;
            }
            int before = meshPartFocus;
            var key = UiList.TickKeys(MeshPartKeys, parts.Count + 1, ref meshPartFocus);
            if (UiKeys.Moves(key))
            {
                if (meshPartFocus == before) return;
                UiKeys.Reveal(ref meshPartsScroll, meshPartsViewHeight, panelRows.IndexOf((meshPartFocus - 1, null)));
                if (meshPartFocus == 0) ShowMeshAtlas(null);
                else
                {
                    var part = parts[meshPartFocus - 1];
                    // An unticked mesh is not shown: it is focused (Space ticks it) but not seen alone.
                    if (part.entries.Any(e => e.include)) ShowMeshAtlas(part.key);
                }
                RequestRepaint?.Invoke();
                return;
            }
            if (key != UiKey.Toggle || meshPartFocus == 0 || SettingsHeld) return;
            var focused = parts[meshPartFocus - 1].entries;
            bool on = focused.Any(e => e.include) && focused.All(e => e.include);
            SetIncluded(focused, !on);
            UiKeys.Use(MeshPartKeys);
        }

        void ShowMeshAtlas(string key)
        {
            ctx.IsolatedMeshGroupKey = key;
            ctx.IsolatedMeshGroup = key == null ? -1 : ctx.BuildGroupKeys(ctx.PreviewLod).IndexOf(key);
            ctx.ClearAllCaches();
            RequestRepaint?.Invoke();
        }

        // A row: the arrow that opens its LODs, the tick, ↻ (one mesh again), then the mesh's colour and name, which a
        // click picks. ↻ stands before the name so a narrow column clips the name, never the button.
        void DrawMeshPartRow(string key, List<MeshEntry> part, int row, bool windowFocused, string redoBlockedBy)
        {
            using (var scope = UiList.Row())
            {
                if (UiList.Pressed(MeshPartKeys, scope.rect)) meshPartFocus = row;
                if (meshPartFocus == row) UiList.Focus(scope.rect, windowFocused);
                if (part.Count > 1)
                {
                    bool open = openParts.Contains(key);
                    bool now = GUILayout.Toggle(open, UiContent.Temp("", ShowLodsTooltip), EditorStyles.foldout,
                        GUILayout.Width(UiTheme.CheckWidth));
                    UiLandmarks.MarkLast("Show its LODs", ShowLodsTooltip);
                    if (now != open && !openParts.Remove(key)) openParts.Add(key);
                }
                else GUILayout.Space(UiTheme.CheckWidth + UiTheme.RowGap);
                bool wasOn = part.Any(e => e.include);
                bool mixed = wasOn && part.Any(e => !e.include);
                // A run switches meshes off for its length (a run over one mesh): the switches wait for it.
                // Only a click changes the ticks: a run in flight unticks copies of one FBX mesh for its length (mixed),
                // which unticked the whole mesh mid-run (the run then found no target and no source).
                bool nowOn = wasOn;
                using (new EditorGUI.DisabledScope(SettingsHeld))
                    if (UiFields.RowTick(ref nowOn, "Work on this mesh", MeshTickTooltip, mixed) && !SettingsHeld)
                        SetIncluded(part, nowOn);

                if (UiActions.Row("↻", ctx.RepackPerMesh
                            ? RedoWords(key) + ": make its lightmap UVs again, with its LODs and the settings at the left. The other meshes keep theirs."
                            : RedoWords(key) + ". It shares one layout with the other meshes, so it asks whether to make them all again.",
                        UiTheme.RowIconButtonWidth, UiRole.Neutral, redoBlockedBy))
                    RedoMesh(key);

                Rect swatch = GUILayoutUtility.GetRect(UiTheme.SwatchSize, UiTheme.RowButtonHeight, GUILayout.Width(UiTheme.SwatchSize));
                if (Event.current.type == EventType.Repaint)
                    EditorGUI.DrawRect(new Rect(swatch.x, swatch.y + (swatch.height - UiTheme.SwatchSize) * .5f,
                        UiTheme.SwatchSize, UiTheme.SwatchSize), MeshGroupColors.GetColor(key));

                // An unticked mesh is not shown, so it cannot be picked to be seen alone.
                bool picked = ctx.IsolatedMeshGroupKey == key;
                using (new EditorGUI.DisabledScope(!nowOn))
                    if (UiActions.Pick(picked, key, key + " (" + PartLods(part) + "): click to see it alone, again for all meshes. "
                            + "Up / Down: the mesh above or below; Space ticks it."))
                        ShowMeshAtlas(picked ? null : key);
            }
        }

        static string RedoWords(string key) => "Redo '" + key + "'";

        void RedoMesh(string key)
        {
            if (ctx.RepackPerMesh)
            {
                ForgetRunProblems();
                FireAndForget(() => ExecRegenerateMeshPartAsync(key), RedoWords(key));
                return;
            }
            bool all = TickedOnly == null;
            if (UiDialogs.Ask(RedoWords(key), "'" + key + "' shares one layout with the model's other meshes: packed again alone, it would lie over them.\n\n"
                    + "Make the lightmap UVs of " + (all ? "the whole model" : "every ticked mesh") + " again?\n\n"
                    + "To redo one mesh alone, turn on Atlas per mesh above the list and make the lightmap UVs once. "
                    + "To make it alone in the shared layout all the same, click its name and press " + MakeSelectedOnly + ".",
                    all ? "Redo the Whole Model" : "Redo the Ticked Meshes", CancelButton))
                FireAndForget(ExecRunPipelineAsync, "Make Lightmap UVs");
            GUIUtility.ExitGUI();
        }

        static string PartLods(List<MeshEntry> part)
        {
            var lods = part.Select(e => e.lodIndex).Distinct().OrderBy(l => l).ToList();
            if (lods.Count == 1) return "LOD" + lods[0];
            bool run = lods[lods.Count - 1] - lods[0] == lods.Count - 1;
            return run ? "LOD" + lods[0] + "–" + lods[lods.Count - 1] : "LOD " + string.Join(",", lods);
        }

        void SetIncluded(IEnumerable<MeshEntry> entries, bool include)
        {
            bool changed = false;
            foreach (var e in entries)
            {
                if (e == null || e.include == include) continue;
                e.include = include;
                changed = true;
            }
            if (!changed) return;
            importChangesRead = false;
            if (!include && ctx.IsolatedMeshGroupKey != null && !ctx.MeshEntries.Any(e => e.include && PartKey(e) == ctx.IsolatedMeshGroupKey))
            {
                ctx.IsolatedMeshGroupKey = null;
                ctx.IsolatedMeshGroup = -1;
            }
            ctx.ClearAllCaches();
            RequestRepaint?.Invoke();
        }

        /// <summary>
        /// The full pipeline over the mesh <paramref name="key"/> alone (its LODs together), the others
        /// switched off for the run and their results kept. Needs Atlas per mesh.
        /// </summary>
        Task ExecRegenerateMeshPartAsync(string key) =>
            ctx.RepackPerMesh ? ExecMeshPartsAsync(new[] { key }, "'" + key + "' alone") : Task.CompletedTask;

        /// <summary>
        /// The meshes ticked in the list when some are not: null when every mesh is ticked (a full run) or the
        /// model is one mesh; empty when none is. A part counts when any of its LODs is ticked.
        /// </summary>
        internal static List<string> TickedOnlyKeys(IEnumerable<MeshEntry> entries)
        {
            var valid = entries.Where(e => e != null).ToList();
            var parts = MeshParts(valid);
            if (parts.Count <= 1 || valid.All(e => e.include)) return null;
            return parts.Where(p => p.entries.Any(e => e.include)).Select(p => p.key).ToList();
        }

        /// <summary>
        /// The one mesh of a model whose LODs are not all ticked, when one left out holds a new UV2: a run over that mesh
        /// takes its ticked LODs only, and a full run would drop what the other one holds. Null otherwise.
        /// </summary>
        internal static List<string> OneMeshKeepingLods(IEnumerable<MeshEntry> entries)
        {
            var parts = MeshParts(entries);
            return parts.Count == 1 && parts[0].entries.Any(e => !e.include && e.HasNewUv2) ? new List<string> { parts[0].key } : null;
        }

        List<string> TickedOnly => ctx?.MeshEntries == null ? null : TickedOnlyKeys(ShownEntries);

        IEnumerable<MeshEntry> ShownEntries => ctx.MeshEntries.Where(e => e != null && e.renderer != null && e.originalMesh != null);

        internal const string MakeSelectedOnly = "Make Selected Only";

        /// <summary>
        /// The meshes Make Selected Only takes: those with an entry that <paramref name="selected"/> names, on any LOD. Of
        /// several, the ones without a tick stay out; with none ticked all are named, for the button to say what to tick.
        /// Empty when nothing is selected; null for a model of one mesh, which has no others to leave alone.
        /// </summary>
        internal static List<string> SelectedMeshKeys(IEnumerable<MeshEntry> entries, System.Func<MeshEntry, bool> selected)
        {
            var parts = MeshParts(entries);
            if (parts.Count <= 1) return null;
            var picked = parts.Where(p => p.entries.Any(selected)).ToList();
            var ticked = picked.Where(p => p.entries.Any(e => e.include)).ToList();
            return (ticked.Count > 0 ? ticked : picked).Select(p => p.key).ToList();
        }

        // The mesh picked in the Meshes list (its name clicked, shown alone), else the model's meshes selected in the Hierarchy.
        List<string> SelectedMeshes()
        {
            if (ctx?.MeshEntries == null) return null;
            string listed = ctx.IsolatedMeshGroupKey;
            var keys = string.IsNullOrEmpty(listed) ? null : SelectedMeshKeys(ShownEntries, e => PartKey(e) == listed);
            if (keys != null && keys.Count > 0) return keys;
            selectedObjects ??= new HashSet<GameObject>(Selection.gameObjects);
            return SelectedMeshKeys(ShownEntries, e => selectedObjects.Contains(e.renderer.gameObject));
        }

        // The objects selected in the Hierarchy, read once per selection, never per pass of the window; null until it is asked for.
        HashSet<GameObject> selectedObjects;

        void ForgetSelectedObjects() => selectedObjects = null;

        // Selection.selectionChanged is a static delegate field, not an event: set from a static method.
        static void SelectionChanges(System.Action handler, bool on)
        {
            Selection.selectionChanged -= handler;
            if (on) Selection.selectionChanged += handler;
        }

        /// <summary>Make Selected Only: the pipeline over the meshes <paramref name="keys"/>, the others keeping the UV2 they have.</summary>
        Task ExecRunSelectedAsync(List<string> keys)
        {
            ForgetRunProblems();
            return ExecMeshPartsAsync(keys, keys.Count == 1 ? "'" + keys[0] + "' alone" : keys.Count + " selected meshes");
        }

        // Why the last run over some meshes did not start, shown under the run button until the next run.
        string partialRunRefused;

        /// <summary>
        /// Make Lightmap UVs: every mesh, or with some meshes unticked in the list only the ticked ones, the
        /// others keeping the UV2 they have (a run never rewinds or clears a mesh it does not take). The LODs of a model
        /// of one mesh likewise.
        /// </summary>
        Task ExecRunPipelineAsync()
        {
            ForgetRunProblems();
            var keys = TickedOnly;
            if (keys != null) return ExecMeshPartsAsync(keys, keys.Count + " ticked meshes");
            keys = ctx?.MeshEntries == null ? null : OneMeshKeepingLods(ShownEntries);
            return keys == null ? ExecFullPipelineAsync() : ExecMeshPartsAsync(keys, "The ticked LODs");
        }

        /// <summary>
        /// Why a run over a part of the model did not start: the reimport it needs drops what the rest holds, the other
        /// meshes (<paramref name="meshList"/>: they have ticks in the list) or, on a model of one mesh, its LODs without a tick.
        /// </summary>
        internal static string ReimportRefusedWords(bool meshList) =>
            "Not run. The model must first be reimported with Mesh Compression, Optimize Mesh and Weld Vertices off, and that drops the UV2 of "
            + (meshList ? "the other meshes too. Tick every mesh with all its LODs " : "the LODs without a tick too. Tick every LOD ")
            + TicksPlace(meshList) + " and make the lightmap UVs once" + (meshList ? "; then redo single meshes." : ".");

        // The full pipeline over the meshes partKeys (their LODs, the copies of one FBX mesh among them),
        // the other meshes switched off for the run and left as they are.
        async Task ExecMeshPartsAsync(IReadOnlyCollection<string> partKeys, string what)
        {
            if (!HasModel || partKeys.Count == 0) return;
            TakeModelChanges();
            if (!HasModel) return;
            using var previewChange = PreservePreviewDuringMeshChange();
            partialRunRefused = null;
            // Preparing the import (compression, optimisation, welding off) reimports the model and drops every
            // mesh's result. With no result to lose (the model's first run) it is prepared and the run goes on over
            // these meshes; with other meshes' results it would drop them, so the run stops and says why.
            if (UvTransferInputPreparation.FindPaths(ctx.MeshEntries).Count > 0)
            {
                // Every entry the run will not take (another mesh, or an unticked LOD of a picked one) is checked.
                // A UV2 saved in the sidecar counts too: the reimport skips its replay, so the saved UV2 of every
                // mesh would leave the imported model.
                var runScope = MeshPartScope(ctx.MeshEntries, partKeys, MeshInstances.Copies(ctx.MeshEntries, ctx.SourceLodIndex));
                bool othersHaveResults = ctx.MeshEntries.Any(e => e != null && !(e.include && runScope.Contains(e))
                    && (e.repackedMesh != null || e.transferredMesh != null))
                    || SidecarStore.TryFindFirst(SidecarStore.FbxPaths(ctx.MeshEntries), out _, out _, withUv2: true);
                if (othersHaveResults)
                {
                    partialRunRefused = ReimportRefusedWords(TicksInMeshList);
                    UvtLog.Warn($"[Pipeline] {what}: " + partialRunRefused);
                    RequestRepaint?.Invoke();
                    return;
                }
                await PrepareTransferInputsAsync();
            }
            var scope = MeshPartScope(ctx.MeshEntries, partKeys, MeshInstances.Copies(ctx.MeshEntries, ctx.SourceLodIndex));
            if (!scope.Any(e => e.include && e.lodIndex == ctx.SourceLodIndex))
            {
                partialRunRefused = $"Not run: no ticked mesh has its LOD{ctx.SourceLodIndex} ticked, and the layout is made from it.";
                UvtLog.Warn($"[Pipeline] {what}: no ticked mesh on the source LOD{ctx.SourceLodIndex}, nothing to pack.");
                return;
            }
            var included = ctx.MeshEntries.Where(e => e != null).ToDictionary(e => e, e => e.include);
            UvtLog.Info($"[Pipeline] {what}: {scope.Count} mesh{(scope.Count == 1 ? "" : "es")} run, the other meshes keep their results.");
            leftAside = new HashSet<MeshEntry>(included.Keys.Where(e => e.include && !scope.Contains(e)));
            bool transferDated = stageSettingsAtRun[5] != null && !stageSettingsAtRun[5].StartsWith(TransferSettings(), System.StringComparison.Ordinal);
            foreach (var e in leftAside) e.include = false;
            pipelineScope = scope;
            bool completed = false;
            // The full pipeline's own path: an armed capture and the benchmark session record this run,
            // over the meshes it takes.
            try { completed = await ExecFullPipelineImpl("SomeMeshes", useAsync: true); }
            finally
            {
                pipelineScope = null;
                foreach (var kv in included) kv.Key.include = kv.Value;
                // The run's flags spoke of these meshes only.
                ctx.HasRepack = ctx.MeshEntries.Any(e => e.repackedMesh != null);
                ctx.HasTransfer = ctx.MeshEntries.Any(e => e.transferredMesh != null);
                JudgeLeftAside(scope, transferDated);
                ctx.ClearAllCaches();
                RequestRepaint?.Invoke();
            }
            if (completed) UvtLog.Info($"[Pipeline] {what}: done.");
        }
    }
}
