// UvTransferWorkflow.MeshParts.cs — a model of many meshes in UV2 Transfer: the meshes listed by name
// (a mesh with its LODs together) in a column at the right of the canvas (IUvToolMeshPanel), with
// Atlas per mesh over them, each ticked on or off for the pipeline, all of them at once, its atlas
// shown alone, and one mesh run through the whole pipeline again while the others keep their results.
//
// A run over one mesh is the full pipeline with every other mesh switched off for the run
// (MeshEntry.include, which every stage already honours) and pipelineScope set: the rewind to the
// imported meshes, the auto-tune's saved copies, its score and its chosen result then leave the other
// meshes alone. It needs Atlas per mesh: in one shared atlas a mesh packed alone would lie over the others.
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
            IReadOnlyDictionary<MeshEntry, MeshEntry> copies)
        {
            var on = entries.Where(e => e != null && e.include).ToList();
            var keys = new HashSet<string> { key };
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
                    panelParts = MeshParts(ctx.MeshEntries.Where(e => e != null && e.renderer != null && e.originalMesh != null));
                return panelParts.Count > 1;
            }
        }

        void IUvToolMeshPanel.DrawMeshPanel(float width)
        {
            var parts = panelParts;
            if (parts == null || parts.Count <= 1) return;
            // The shown mesh by name → its index in the previewed LOD (-1: all), as the canvas reads it.
            if (!string.IsNullOrEmpty(ctx.IsolatedMeshGroupKey))
                ctx.IsolatedMeshGroup = ctx.BuildGroupKeys(ctx.PreviewLod).IndexOf(ctx.IsolatedMeshGroupKey);

            using (new EditorGUILayout.VerticalScope(GUILayout.Width(width), GUILayout.ExpandHeight(true)))
            {
                int on = parts.Count(p => p.entries.Any(e => e.include));
                GUILayout.Label(new GUIContent("Meshes  " + on + " / " + parts.Count,
                    "The model's meshes, each with its LODs. Ticked meshes take part in the pipeline."), EditorStyles.boldLabel);

                using (new EditorGUI.DisabledScope(_pipelineInFlight))
                {
                    bool perMesh = EditorGUILayout.ToggleLeft(new GUIContent("Atlas per mesh", AtlasPerMeshPanelTooltip), ctx.RepackPerMesh);
                    if (perMesh != ctx.RepackPerMesh)
                    {
                        ctx.RepackPerMesh = perMesh;
                        if (!perMesh) { ctx.IsolatedMeshGroupKey = null; ctx.IsolatedMeshGroup = -1; }
                        ctx.ClearAllCaches();
                        RequestRepaint?.Invoke();
                    }
                }
                UiStatus.Note(ctx.RepackPerMesh
                    ? "↻ packs one mesh again; click a name to see its atlas."
                    : "One shared atlas. Atlas per mesh lets ↻ pack one mesh.");

                float half = Mathf.Max(0f, (width - UiTheme.RowGap) * .5f);
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (UiActions.Row("All", "Tick every mesh, on every LOD.", half, blockedBy: PipelineBusy))
                        SetIncluded(ctx.MeshEntries, true);
                    if (UiActions.Row("None", "Untick every mesh: then tick only the ones to work on.", half, blockedBy: PipelineBusy))
                        SetIncluded(ctx.MeshEntries, false);
                }
                if (ctx.RepackPerMesh)
                {
                    bool all = string.IsNullOrEmpty(ctx.IsolatedMeshGroupKey);
                    if (UiActions.Chip(ref all, "Show all atlases", "Every mesh's atlas together, on top of each other.", width: width) && all)
                        ShowMeshAtlas(null);
                }
                EditorGUILayout.Space(UiTheme.RowGap);

                float nameWidth = Mathf.Max(0f, width - UiTheme.CheckWidth - UiTheme.SwatchSize - UiTheme.RowIconButtonWidth
                    - 4f * UiTheme.RowGap - GUI.skin.verticalScrollbar.fixedWidth);
                meshPartsScroll = EditorGUILayout.BeginScrollView(meshPartsScroll);
                foreach (var part in parts) DrawMeshPartRow(part.key, part.entries, nameWidth);
                EditorGUILayout.EndScrollView();
            }
        }

        void ShowMeshAtlas(string key)
        {
            ctx.IsolatedMeshGroupKey = key;
            ctx.IsolatedMeshGroup = key == null ? -1 : ctx.BuildGroupKeys(ctx.PreviewLod).IndexOf(key);
            RequestRepaint?.Invoke();
        }

        void DrawMeshPartRow(string key, List<MeshEntry> part, float nameWidth)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                bool wasOn = part.Any(e => e.include);
                bool mixed = wasOn && part.Any(e => !e.include);
                // A run switches meshes off for its length (a run over one mesh): the switches wait for it.
                bool nowOn;
                using (new EditorGUI.DisabledScope(_pipelineInFlight))
                {
                    EditorGUI.showMixedValue = mixed;
                    nowOn = EditorGUILayout.Toggle(wasOn, GUILayout.Width(UiTheme.CheckWidth));
                    EditorGUI.showMixedValue = false;
                }
                if (nowOn != wasOn) SetIncluded(part, nowOn);

                Rect swatch = GUILayoutUtility.GetRect(UiTheme.SwatchSize, UiTheme.RowButtonHeight, GUILayout.Width(UiTheme.SwatchSize));
                if (Event.current.type == EventType.Repaint)
                    EditorGUI.DrawRect(new Rect(swatch.x, swatch.y + (swatch.height - UiTheme.SwatchSize) * .5f,
                        UiTheme.SwatchSize, UiTheme.SwatchSize), MeshGroupColors.GetColor(key));
                GUILayout.Space(UiTheme.RowGap);

                string tooltip = key + " (" + PartLods(part) + ")" + (ctx.RepackPerMesh ? ": click to see its atlas alone, again for all." : "");
                if (ctx.RepackPerMesh && nowOn)
                {
                    bool shown = ctx.IsolatedMeshGroupKey == key;
                    if (UiActions.Chip(ref shown, key, tooltip, width: nameWidth)) ShowMeshAtlas(shown ? key : null);
                }
                else GUILayout.Label(new GUIContent(key, tooltip), EditorStyles.miniLabel, GUILayout.Width(nameWidth));

                string blockedBy = RegenerateBlockedBy(key, part);
                if (UiActions.Row("↻", "Pack '" + key + "' again alone: the whole pipeline (Analyze, Weld, Symmetry Split, Repack of its atlas, "
                        + "Transfer to its LODs) with the settings at the left. The other meshes keep their results.",
                        UiTheme.RowIconButtonWidth, UiRole.Primary, blockedBy))
                    FireAndForget(() => ExecRegenerateMeshPartAsync(key), "Regenerate '" + key + "'");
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
        async Task ExecRegenerateMeshPartAsync(string key)
        {
            if (!HasModel || !ctx.RepackPerMesh) return;
            TakeModelChanges();
            if (!HasModel) return;
            using var previewChange = PreservePreviewDuringMeshChange();
            // A reimport drops every mesh's results (their inputs changed): then the whole model is
            // run, as Run Full Pipeline would, rather than one mesh with the others left empty.
            if (PrepareTransferInputs())
            {
                UvtLog.Warn($"[Pipeline] '{key}' alone: the model's meshes were reimported without lossy import settings, "
                    + "which drops every mesh's results; the full pipeline runs for all meshes instead.");
                await ExecFullPipelineCoreImpl(useAsync: true);
                return;
            }
            var scope = MeshPartScope(ctx.MeshEntries, key, MeshInstances.Copies(ctx.MeshEntries, ctx.SourceLodIndex));
            if (!scope.Any(e => e.lodIndex == ctx.SourceLodIndex)) return;
            var included = ctx.MeshEntries.Where(e => e != null).ToDictionary(e => e, e => e.include);
            UvtLog.Info($"[Pipeline] '{key}' alone: {scope.Count} mesh{(scope.Count == 1 ? "" : "es")} run again, the other meshes keep their results.");
            foreach (var e in included.Keys) e.include = e.include && scope.Contains(e);
            pipelineScope = scope;
            bool completed = false;
            try { completed = await ExecFullPipelineCoreImpl(useAsync: true); }
            finally
            {
                pipelineScope = null;
                foreach (var kv in included) kv.Key.include = kv.Value;
                // The run's flags spoke of this mesh only.
                ctx.HasRepack = ctx.MeshEntries.Any(e => e.repackedMesh != null);
                ctx.HasTransfer = ctx.MeshEntries.Any(e => e.transferredMesh != null);
                ctx.ClearAllCaches();
                RequestRepaint?.Invoke();
            }
            if (completed) UvtLog.Info($"[Pipeline] '{key}' done.");
        }
    }
}
