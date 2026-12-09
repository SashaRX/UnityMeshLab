// UvTransferWorkflow.MeshParts.cs — a model of many meshes in UV2 Transfer: the meshes listed by name
// (a mesh with its LODs together) in a column at the right of the canvas (IUvToolMeshPanel), with
// Atlas per mesh over them, each ticked on or off for the pipeline, all of them at once, its atlas
// shown alone, and one mesh run through the whole pipeline again while the others keep their results.
//
// A run over one mesh is the full pipeline with every other mesh switched off for the run
// (MeshEntry.include, which every stage already honours) and pipelineScope set: the rewind to the
// imported meshes, the auto-tune's saved copies, its score and its chosen result then leave the other
// meshes alone. It needs Atlas per mesh: in one shared atlas a mesh packed alone would lie over the others.
// Run Full Pipeline with some meshes unticked is the same run over the ticked ones (Run Ticked Only): the
// unticked keep their UV2; without Atlas per mesh the ticked ones share an atlas of their own. The mesh picked
// in the list (its name clicked), else meshes selected in the Hierarchy, run alone the same way (Run Selected
// Only), whatever else is ticked.
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    public partial class UvTransferWorkflow : IUvToolMeshPanel
    {

        // The entries a run over one mesh may change; null: the run changes every entry.
        HashSet<MeshEntry> pipelineScope;
        Vector2 meshPartsScroll;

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

        /// <summary>Why the mesh <paramref name="key"/> cannot be run alone now, or null.</summary>
        string RegenerateBlockedBy(string key, List<MeshEntry> part)
        {
            if (PipelineBusy != null) return PipelineBusy;
            if (!ctx.RepackPerMesh)
                return "Atlas per mesh is off: every mesh shares one atlas, so one mesh cannot be packed again alone. "
                    + "Tick Atlas per mesh above the list, or Run Full Pipeline.";
            if (!part.Any(e => e.include)) return "The mesh is off. Tick it first.";
            if (!part.Any(e => e.include && e.lodIndex == ctx.SourceLodIndex))
                return "Its LOD" + ctx.SourceLodIndex + " mesh (the source) is off: there is nothing to pack.";
            return null;
        }

        const string AtlasPerMeshPanelTooltip =
            "On: each mesh (its LODs together) gets a UV2 atlas of its own over the whole [0,1] square, a lightmap per mesh; "
            + "a mesh can then be packed again alone (↻) and its atlas seen alone (click its name).\n"
            + "Off: every mesh shares one atlas, one lightmap for the model; Run Full Pipeline packs them together.";

        // The right column beside the canvas: the model's meshes, read once per layout event.
        List<(string key, List<MeshEntry> entries)> panelParts;

        bool IUvToolMeshPanel.HasMeshPanel
        {
            get
            {
                if (ctx == null || ctx.MeshEntries == null) return false;
                if (Event.current == null || Event.current.type == EventType.Layout || panelParts == null)
                {
                    panelParts = MeshParts(ctx.MeshEntries.Where(e => e != null && e.renderer != null && e.originalMesh != null));
                    ReadSelectedOnly();
                }
                return panelParts.Count > 1;
            }
        }

        void IUvToolMeshPanel.DrawMeshPanel(float width)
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
                    "The model's meshes, each with its LODs. Click a name to see that mesh alone; the tick puts it in the pipeline."),
                    EditorStyles.boldLabel);

                using (new EditorGUI.DisabledScope(_pipelineInFlight))
                {
                    bool perMesh = EditorGUILayout.ToggleLeft(new GUIContent("Atlas per mesh", AtlasPerMeshPanelTooltip), ctx.RepackPerMesh);
                    if (perMesh != ctx.RepackPerMesh)
                    {
                        ctx.RepackPerMesh = perMesh;
                        ctx.ClearAllCaches();
                        RequestRepaint?.Invoke();
                    }
                }

                using (new EditorGUILayout.HorizontalScope())
                {
                    if (UiActions.Button("All", "Tick every mesh, on every LOD.", blockedBy: PipelineBusy,
                            options: GUILayout.MinWidth(UiTheme.SmallLabelWidth)))
                        SetIncluded(ctx.MeshEntries, true);
                    if (UiActions.Button("None", "Untick every mesh: then tick only the ones to work on.", blockedBy: PipelineBusy,
                            options: GUILayout.MinWidth(UiTheme.SmallLabelWidth)))
                        SetIncluded(ctx.MeshEntries, false);
                }
                EditorGUILayout.Space(UiTheme.RowGap);

                bool windowFocused = EditorWindow.focusedWindow is UvToolHub;
                meshPartsScroll = EditorGUILayout.BeginScrollView(meshPartsScroll, GUILayout.ExpandWidth(true));
                using (var scope = new EditorGUILayout.HorizontalScope())
                {
                    if (UiList.Pressed(MeshPartKeys, scope.rect)) meshPartFocus = 0;
                    if (meshPartFocus == 0) UiList.Focus(scope.rect, windowFocused);
                    GUILayout.Space(UiTheme.CheckWidth + UiTheme.RowIconButtonWidth + 2f * UiTheme.RowGap);
                    if (UiActions.Pick(string.IsNullOrEmpty(ctx.IsolatedMeshGroupKey), "All meshes", "See every mesh together."))
                        ShowMeshAtlas(null);
                    RevealMeshPart(0);
                }
                for (int i = 0; i < parts.Count; i++) DrawMeshPartRow(parts[i].key, parts[i].entries, i + 1, windowFocused);
                EditorGUILayout.EndScrollView();
                MeshPartKeysRead(parts);
            }
        }

        const string MeshPartKeys = "UvTransfer.Meshes";
        // The row the keys focus: 0 is All meshes, 1.. the meshes in the list's order; -1: none yet. A row to scroll into view.
        int meshPartFocus = -1, meshPartReveal = -1;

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
                meshPartReveal = meshPartFocus;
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
            if (key != UiKey.Toggle || meshPartFocus == 0 || _pipelineInFlight) return;
            var focused = parts[meshPartFocus - 1].entries;
            bool on = focused.Any(e => e.include) && focused.All(e => e.include);
            SetIncluded(focused, !on);
            UiKeys.Use(MeshPartKeys);
        }

        // The row a key focused is scrolled into view on the next repaint. Call inside the row's scope, after its controls.
        void RevealMeshPart(int row)
        {
            if (row != meshPartReveal || Event.current.type != EventType.Repaint) return;
            GUI.ScrollTo(GUILayoutUtility.GetLastRect());
            meshPartReveal = -1;
            RequestRepaint?.Invoke();
        }

        void ShowMeshAtlas(string key)
        {
            ctx.IsolatedMeshGroupKey = key;
            ctx.IsolatedMeshGroup = key == null ? -1 : ctx.BuildGroupKeys(ctx.PreviewLod).IndexOf(key);
            ctx.ClearAllCaches();
            RequestRepaint?.Invoke();
        }

        // A row: the tick, ↻ (one mesh again), then the mesh's colour and name, which a click picks.
        // ↻ stands before the name so a narrow column clips the name, never the button.
        void DrawMeshPartRow(string key, List<MeshEntry> part, int row, bool windowFocused)
        {
            using (var scope = new EditorGUILayout.HorizontalScope())
            {
                if (UiList.Pressed(MeshPartKeys, scope.rect)) meshPartFocus = row;
                if (meshPartFocus == row) UiList.Focus(scope.rect, windowFocused);
                bool wasOn = part.Any(e => e.include);
                bool mixed = wasOn && part.Any(e => !e.include);
                // A run switches meshes off for its length (a run over one mesh): the switches wait for it.
                // Only a click changes the ticks: a box showing a mixed value returns false when merely drawn, and a
                // run in flight unticks copies of one FBX mesh for its length (mixed), which unticked the whole mesh
                // mid-run (the run then found no target and no source).
                bool nowOn = wasOn;
                using (new EditorGUI.DisabledScope(_pipelineInFlight))
                {
                    EditorGUI.BeginChangeCheck();
                    EditorGUI.showMixedValue = mixed;
                    bool clicked = EditorGUILayout.Toggle(wasOn && !mixed, GUILayout.Width(UiTheme.CheckWidth));
                    EditorGUI.showMixedValue = false;
                    if (EditorGUI.EndChangeCheck() && !_pipelineInFlight)
                    {
                        nowOn = mixed || clicked;
                        SetIncluded(part, nowOn);
                    }
                }

                string blockedBy = RegenerateBlockedBy(key, part);
                if (UiActions.Row("↻", "Pack '" + key + "' again alone: the whole pipeline (Analyze, Weld, Symmetry Split, Repack of its atlas, "
                        + "Transfer to its LODs) with the settings at the left. The other meshes keep their results.",
                        UiTheme.RowIconButtonWidth, UiRole.Primary, blockedBy))
                    FireAndForget(() => ExecRegenerateMeshPartAsync(key), "Regenerate '" + key + "'");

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
                RevealMeshPart(row);
            }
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
            if (!include && ctx.IsolatedMeshGroupKey != null && !ctx.MeshEntries.Any(e => e.include && PartKey(e) == ctx.IsolatedMeshGroupKey))
            {
                ctx.IsolatedMeshGroupKey = null;
                ctx.IsolatedMeshGroup = -1;
            }
            ctx.ClearAllCaches();
            RequestRepaint?.Invoke();
        }

        /// <summary>A LOD's row of All / None, under its fold in Setup.</summary>
        void DrawLodIncludeRow(int lod, List<MeshEntry> entries)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Space(UiTheme.CheckWidth);
                if (UiActions.Row("All", "Switch every mesh of LOD" + lod + " on.", UiTheme.RowButtonWidth, blockedBy: PipelineBusy))
                    SetIncluded(entries, true);
                if (UiActions.Row("None", "Switch every mesh of LOD" + lod + " off.", UiTheme.RowButtonWidth, blockedBy: PipelineBusy))
                    SetIncluded(entries, false);
                GUILayout.FlexibleSpace();
            }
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

        List<string> TickedOnly => ctx?.MeshEntries == null ? null
            : TickedOnlyKeys(ctx.MeshEntries.Where(e => e != null && e.renderer != null && e.originalMesh != null));

        /// <summary>
        /// Run Full Pipeline: every mesh, or with some meshes unticked in the list only the ticked ones, the
        /// others keeping the UV2 they have (a run never rewinds or clears a mesh it does not take).
        /// </summary>
        /// <summary>
        /// The meshes selected in the Hierarchy (a renderer of the model, any LOD) that are ticked: a run then takes
        /// them only, whatever else is ticked. Null when none is selected (the model's root selected, say), or the
        /// model is one mesh.
        /// </summary>
        internal static List<string> SelectedOnlyKeys(IEnumerable<MeshEntry> entries, System.Func<MeshEntry, bool> selected)
        {
            var parts = MeshParts(entries.Where(e => e != null));
            if (parts.Count <= 1) return null;
            var keys = parts.Where(p => p.entries.Any(e => e.include && selected(e))).Select(p => p.key).ToList();
            return keys.Count > 0 ? keys : null;
        }

        // The meshes a run takes alone, read with the list once per layout event: the row picked in the Meshes
        // list (its name clicked, shown alone), else the model's meshes selected in the Hierarchy.
        List<string> selectedOnly;

        void ReadSelectedOnly()
        {
            selectedOnly = null;
            if (ctx?.MeshEntries == null) return;
            var valid = ctx.MeshEntries.Where(e => e != null && e.renderer != null && e.originalMesh != null).ToList();
            string pickedKey = ctx.IsolatedMeshGroupKey;
            if (!string.IsNullOrEmpty(pickedKey))
                selectedOnly = SelectedOnlyKeys(valid, e => PartKey(e) == pickedKey);
            if (selectedOnly != null) return;
            var picked = new HashSet<GameObject>(Selection.gameObjects);
            if (picked.Count > 0) selectedOnly = SelectedOnlyKeys(valid, e => picked.Contains(e.renderer.gameObject));
        }

        // Why the last run over some meshes did not start, shown under the run button until the next run.
        string partialRunRefused;

        /// <summary>Run Full Pipeline: every mesh, or with some meshes unticked the ticked ones only.</summary>
        Task ExecRunPipelineAsync()
        {
            partialRunRefused = null;
            var keys = TickedOnly;
            if (keys == null) return ExecFullPipelineAsync();
            return ExecMeshPartsAsync(keys, keys.Count + " ticked meshes");
        }

        /// <summary>Run Selected Only: the mesh picked in the list (else those selected in the Hierarchy), isolated.</summary>
        Task ExecRunSelectedAsync()
        {
            partialRunRefused = null;
            ReadSelectedOnly();
            var keys = selectedOnly;
            if (keys == null || keys.Count == 0) return Task.CompletedTask;
            return ExecMeshPartsAsync(keys, keys.Count == 1 ? "'" + keys[0] + "' alone" : keys.Count + " selected meshes");
        }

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
                    partialRunRefused = "Not run: the model's import must be prepared first (mesh compression, optimisation and "
                        + "welding off). That reimports it and drops every mesh's UV2 result, the UV2 saved in its sidecar too. Run every mesh once "
                        + "(All meshes, every mesh ticked), then meshes alone.";
                    UvtLog.Warn($"[Pipeline] {what}: " + partialRunRefused);
                    RequestRepaint?.Invoke();
                    return;
                }
                await PrepareTransferInputsAsync();
            }
            var scope = MeshPartScope(ctx.MeshEntries, partKeys, MeshInstances.Copies(ctx.MeshEntries, ctx.SourceLodIndex));
            if (!scope.Any(e => e.include && e.lodIndex == ctx.SourceLodIndex))
            {
                UvtLog.Warn($"[Pipeline] {what}: no ticked mesh on the source LOD{ctx.SourceLodIndex}, nothing to pack.");
                return;
            }
            var included = ctx.MeshEntries.Where(e => e != null).ToDictionary(e => e, e => e.include);
            UvtLog.Info($"[Pipeline] {what}: {scope.Count} mesh{(scope.Count == 1 ? "" : "es")} run, the other meshes keep their results.");
            foreach (var e in included.Keys) e.include = e.include && scope.Contains(e);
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
                ctx.ClearAllCaches();
                RequestRepaint?.Invoke();
            }
            if (completed) UvtLog.Info($"[Pipeline] {what}: done.");
        }
    }
}
