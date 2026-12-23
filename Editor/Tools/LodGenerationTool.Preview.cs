// LodGenerationTool.Preview.cs — the LOD Gen tab's live preview: each change of the levels'
// settings makes the levels again in the background (PreviewWork: a quarter second of quiet
// first, a run superseded by a newer change cancelled), the sources read once and their
// features and measures kept (LodSourceCache). The levels show in the tab's 3D view and as a
// line under each level's settings; Generate writes the levels already made when the settings
// are those they were made with, without making them again. Nothing touches the scene before that.

using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal sealed partial class LodGenerationTool : IUvTool3D
    {
        /// <summary>How long the settings stay unchanged before the levels are made again, in milliseconds.</summary>
        internal const int PreviewQuietMilliseconds = 250;

        bool livePreview = true;
        /// <summary>The quiet spell before a run, in milliseconds: a test sets none.</summary>
        internal int PreviewQuiet { get; set; } = PreviewQuietMilliseconds;
        readonly LodSourceCache previewCache = new LodSourceCache();
        PreviewWork<LodPipelineOps.Run> previewWork;
        LodPipelineOps.Run previewRun;
        string previewRunKey, previewRequestedKey, previewError;
        bool previewStale = true;
        /// <summary>The settings whose preview the user stopped: it is not made for them again until Make Again; null while none is.</summary>
        string previewStoppedKey;
        int groupVersion;
        /// <summary>The level the 3D view shows: -1 the source, else an index into the levels made.</summary>
        int previewShown = -1;
        readonly Dictionary<(int source, int level), Mesh> previewMeshes = new Dictionary<(int, int), Mesh>();

        /// <summary>The levels made for the settings as they are now: their run, else null.</summary>
        internal LodPipelineOps.Run CurrentPreview =>
            previewRun != null && previewRun.Reduced && previewRunKey != null && previewRunKey == CurrentPreviewKey() ? previewRun : null;

        /// <summary>A run for the settings is in flight.</summary>
        internal bool PreviewPending => previewWork != null && previewWork.IsPending;

        /// <summary>The cache the preview reads through: a test sees the sources read once.</summary>
        internal LodSourceCache PreviewCache => previewCache;

        protected override bool OwnWork => PreviewPending;
        protected override string OwnWorkWords => "Previewing levels";
        protected override void CancelOwnWork()
        {
            string key = previewRequestedKey;
            StopPreview();
            previewStoppedKey = key;
        }

        /// <summary>The settings changed, or the group: the levels are made again once the next event lets the tab ask.</summary>
        void MarkPreviewStale()
        {
            previewStale = true;
            Repaint();
        }

        /// <summary>The group or the model changed: the kept sources may be another mesh's, the heights others.</summary>
        void PreviewGroupChanged()
        {
            groupVersion++;
            previewCache.Clear();
            MarkPreviewStale();
        }

        /// <summary>Called from the sidebar on a layout event: asks for the levels when the settings changed since the last ask.</summary>
        void PreviewWhenStale()
        {
            if (Event.current == null || Event.current.type != EventType.Layout) return;
            // A change outside the tab's settings (the group's heights in the Inspector) shows as another key.
            if (!previewStale && livePreview && previewRequestedKey != null && previewRequestedKey != CurrentPreviewKey())
                previewStale = true;
            if (!previewStale) return;
            previewStale = false;
            Later(RequestPreview);
        }

        /// <summary>
        /// Plans a run for the settings as they are and queues it: the sources read on the editor's
        /// update (once, through the cache), the levels made on a worker after a quiet spell. A
        /// newer request cancels it; the finished run replaces what the 3D view shows.
        /// </summary>
        internal void RequestPreview()
        {
            if (!livePreview || Context?.LodGroup == null) return;
            string key = CurrentPreviewKey();
            if (key == previewRequestedKey || key == previewStoppedKey) return;
            previewRequestedKey = key;
            previewError = null;
            previewStoppedKey = null;
            var run = LodPipelineOps.Run.Plan(Context, baselineStartLod, BuildGenerationOptions(baselineStartLod), replaceGenerated: true, out string error);
            if (run == null)
            {
                previewError = error;
                DropPreview();
                Repaint();
                return;
            }
            run.Cache = previewCache;
            run.Quiet = true;
            int quiet = PreviewQuiet;
            previewWork = previewWork ?? new PreviewWork<LodPipelineOps.Run>("[LOD Gen] Preview");
            previewWork.Enqueue(() =>
            {
                // On the editor's update: the sources as read before, a mesh read only when it is new.
                using (var read = run.Read()) while (read.MoveNext()) _ = read.Current;
                return token =>
                {
                    // A quiet spell: a slider still moving cancels this run before it starts.
                    if (token.WaitHandle.WaitOne(quiet)) token.ThrowIfCancellationRequested();
                    run.Reduce(token, null);
                    return run;
                };
            }, done => ShowPreview(done, key));
            Repaint();
        }

        void ShowPreview(LodPipelineOps.Run run, string key)
        {
            DestroyPreviewMeshes();
            previewRun = run;
            previewRunKey = key;
            if (previewShown >= run.Count) previewShown = run.Count - 1;
            Repaint();
        }

        /// <summary>The strip's Cancel, the tab left, another model: the run in flight stops, what it showed goes.</summary>
        void StopPreview()
        {
            previewWork?.Dispose();
            previewWork = null;
            previewRequestedKey = null;
            DropPreview();
        }

        void DropPreview()
        {
            DestroyPreviewMeshes();
            previewRun = null;
            previewRunKey = null;
        }

        void DestroyPreviewMeshes()
        {
            foreach (var mesh in previewMeshes.Values) if (mesh) Object.DestroyImmediate(mesh);
            previewMeshes.Clear();
        }

        /// <summary>
        /// The settings a run is made with, as a key: two equal keys make the same levels. The group's
        /// state comes in through <see cref="groupVersion"/>, raised whenever the tab reads it again, and
        /// its transition heights and its sources' sizes, read each time.
        /// </summary>
        internal string CurrentPreviewKey()
        {
            var opts = BuildGenerationOptions(baselineStartLod);
            var key = new StringBuilder();
            key.Append(groupVersion).Append('|').Append(baselineStartLod).Append('|').Append(opts.count);
            for (int i = 0; i < opts.count && i < opts.ratios.Length; i++)
                key.Append('|').Append(opts.ratios[i].ToString("R", CultureInfo.InvariantCulture))
                   .Append('/').Append((opts.pixelErrors != null && i < opts.pixelErrors.Length ? opts.pixelErrors[i] : opts.core.pixelError).ToString("R", CultureInfo.InvariantCulture));
            var c = opts.core;
            key.Append('|').Append(c.shapeAngle.ToString("R", CultureInfo.InvariantCulture)).Append('|').Append(c.screenHeight)
               .Append('|').Append(c.diagonalError.ToString("R", CultureInfo.InvariantCulture)).Append('|')
               .Append(c.allowance.ToString("R", CultureInfo.InvariantCulture)).Append('|').Append(c.uv2Seams).Append('|').Append(c.freeShapeEdgesFrom).Append('|').Append(c.reachRatio);
            if (opts.reduceSource)
                key.Append("|source ").Append(opts.sourceRatio.ToString("R", CultureInfo.InvariantCulture))
                   .Append('/').Append(opts.sourcePixelError.ToString("R", CultureInfo.InvariantCulture));
            // The group's transition heights: a level's error is set at the height it starts to show, and Commit
            // refuses a run planned for other heights, so a height changed in the Inspector makes another run.
            var group = Context?.LodGroup;
            if (group != null)
            {
                foreach (var lod in group.GetLODs())
                    key.Append('|').Append(lod.screenRelativeTransitionHeight.ToString("R", CultureInfo.InvariantCulture));
                // Each source's size on screen terms (the group's size, its scale and the renderer's): a level's error
                // in the mesh's units follows it, so a scale or size changed in the Inspector makes another run too.
                int sourceLod = Context.SourceLodIndex;
                foreach (var entry in Context.MeshEntries.Where(e => e.include && e.lodIndex == sourceLod))
                    key.Append("|s").Append(LodPipelineOps.CoreObjectSize(group, entry.renderer).ToString("R", CultureInfo.InvariantCulture))
                       // The mesh's contents: an edit by another tool makes another run, read afresh.
                       .Append('#').Append(LodSourceCache.Stamp(entry.repackedMesh ?? entry.originalMesh));
            }
            return key.ToString();
        }

        // ── What the preview shows ──

        /// <summary>The line under a level's settings: what the preview made of it, or that it is being made.</summary>
        void DrawPreviewLine(int level)
        {
            if (!livePreview) return;
            var run = CurrentPreview;
            if (run == null || level >= run.Count || (level < 0 && !run.ReducesSource))
            {
                UiStatus.Line(UiState.NotRun, PreviewPending ? "making the level…" : previewStoppedKey != null ? "preview stopped" : "not made yet",
                    "The level is made in the background a moment after its settings change.");
                return;
            }
            int triangles = 0, sourceTriangles = 0;
            float worstPixels = 0;
            var state = UiState.Ok;
            LodLevel worst = null;
            for (int s = 0; s < run.SourceCount; s++)
            {
                // A source shared by several renderers is counted once a renderer: the level shows that many times.
                var made = run.LevelOf(s, level);
                triangles += made.triangles;
                sourceTriangles += run.ReducesSource ? run.LevelOf(s, -1).triangles : made.sourceTriangles;
                worstPixels = Mathf.Max(worstPixels, made.ErrorPixels);
                var madeState = CoreState(made);
                if (worst == null || UiStatus.Rank(madeState) > UiStatus.Rank(state)) worst = made;
                state = UiStatus.Worst(state, madeState);
            }
            string error = worstPixels > 0 ? $", error {UiNumber.Of(worstPixels, "0.##")} px" : "";
            UiStatus.Line(state, $"→ {UiNumber.Count(triangles)} tris{error}", worst != null ? LodReport.Note(worst) : null);
            // The reason of a warning where the slider is: a limit that looks ignored is held by something.
            if (worst != null && state != UiState.Ok) UiStatus.Note(LodReport.Short(worst));
            // The chain holds a level to the one it made before it: its first level is held to the one in the group here. The
            // source as the run leaves it: one reduced before is whole again after a run that does not reduce it.
            var before = LevelBefore(baselineStartLod);
            string heavy = level >= 0 ? NotLighter(triangles, before.lod, before.source ? sourceTriangles : before.triangles) : null;
            if (heavy != null) UiStatus.Note($"It is {heavy}: raise its pixel error, or leave this level out.");
        }

        // The level of the group before this one, the source or one of the model's; none where the group holds none.
        LevelRow LevelBefore(int lod) => LevelBefore(levelRows, lod);

        internal static LevelRow LevelBefore(List<LevelRow> rows, int lod)
        {
            int at = rows.FindLastIndex(row => row.lod < lod);
            return at >= 0 ? rows[at] : default;
        }

        /// <summary>
        /// A level that saves nothing over the one before it, in words; null for one that is lighter, and where there is none
        /// before it (no triangles).
        /// </summary>
        internal static string NotLighter(int triangles, int lodBefore, int trianglesBefore) =>
            trianglesBefore > 0 && triangles >= trianglesBefore ? $"not lighter than LOD{lodBefore} ({UiNumber.Count(trianglesBefore)} tris)" : null;

        /// <summary>Which level the tab's 3D view shows, and whether levels are made as the settings change.</summary>
        void DrawPreviewChoice(int count)
        {
            bool live = UiFields.Check("Live preview", "Make the levels in the background a moment after each change and show them " +
                "in the 3D view. Generate then only puts them into the LODGroup.", livePreview);
            if (live != livePreview)
            {
                livePreview = live;
                previewStoppedKey = null;
                if (!live) StopPreview();
                MarkPreviewStale();
            }
            if (!livePreview) return;
            int source = Context.SourceLodIndex;
            var options = new GUIContent[count + 1];
            options[0] = new GUIContent($"LOD{source}", $"Show LOD{source}, reduced when Reduce LOD{source} is on.");
            for (int i = 0; i < count; i++)
                options[i + 1] = new GUIContent($"LOD{baselineStartLod + i}", $"Show LOD{baselineStartLod + i} as the preview made it.");
            int shown;
            using (new UnityEditor.EditorGUILayout.HorizontalScope())
            {
                UiFields.Label("Show", "Which level the 3D view shows (3D under the canvas, beside UV). Moving a level's slider shows that level.");
                shown = UiActions.Segments(Mathf.Clamp(previewShown + 1, 0, count), options) - 1;
                GUILayout.FlexibleSpace();
            }
            if (shown != previewShown) { previewShown = shown; Repaint(); }
            UiStatus.Note("Shown in the 3D view, not in the scene. Moving a level's slider shows that level.");
            if (previewStoppedKey != null && !PreviewPending)
                using (new UnityEditor.EditorGUILayout.HorizontalScope())
                {
                    UiStatus.Line(UiState.NotRun, "Preview stopped", "Cancel at the bottom of the window stopped it.");
                    if (UiActions.Row("Make Again", "Make the previewed levels for the settings as they are.", UiTheme.RowWideButtonWidth))
                    {
                        previewStoppedKey = null;
                        MarkPreviewStale();
                    }
                }
            if (!string.IsNullOrEmpty(previewError)) UiStatus.Message(UiState.Warning, previewError);
        }

        // The hub's LOD row shows the model's level pressed instead of a generated level.
        public void OnPreviewLodPicked(int lod)
        {
            if (previewShown < 0) return;
            previewShown = -1;
            Repaint();
        }

        public bool Get3DContent(List<MeshViewport3D.Item> items)
        {
            if (!livePreview || Context == null) return false;
            var run = CurrentPreview;
            // The reduced source level, when the preview made one.
            int shownLod = Context.PreviewLod;
            if (previewShown < 0 && run != null && run.ReducesSource && shownLod == Context.SourceLodIndex) return AddPreviewLevel(items, run, -1);
            if (previewShown < 0)
            {
                // The model's own level the hub's LOD row shows (the source LOD by default): the row switches this
                // view as it does the Scene's.
                foreach (var entry in Context.MeshEntries.Where(e => e.include && e.lodIndex == shownLod && e.renderer != null))
                {
                    var mesh = entry.repackedMesh ?? entry.originalMesh ?? entry.fbxMesh;
                    if (mesh != null)
                        items.Add(new MeshViewport3D.Item(mesh, Context.PreviewMatrix(entry.renderer.transform), entry.renderer.sharedMaterials));
                }
                return items.Count > 0;
            }
            if (run == null || previewShown >= run.Count) return false;
            return AddPreviewLevel(items, run, previewShown);
        }

        // A level of every source, where its renderer stands; -1 the reduced source level.
        bool AddPreviewLevel(List<MeshViewport3D.Item> items, LodPipelineOps.Run run, int level)
        {
            for (int s = 0; s < run.SourceCount; s++)
            {
                var entry = run.SourceEntry(s);
                var mesh = PreviewMesh(run, s, level);
                if (mesh == null || entry.renderer == null) continue;
                items.Add(new MeshViewport3D.Item(mesh, Context.PreviewMatrix(entry.renderer.transform), entry.renderer.sharedMaterials));
            }
            return items.Count > 0;
        }

        public void OnDraw3D(MeshViewport3D view) { }

        // A level's mesh, built from the run the first time it is shown; the tab owns it and destroys it with the run.
        Mesh PreviewMesh(LodPipelineOps.Run run, int source, int level)
        {
            if (previewMeshes.TryGetValue((source, level), out var mesh) && mesh) return mesh;
            var chain = run.ChainOf(source);
            var made = chain.source != null ? run.LevelOf(source, level) : null;
            if (made == null) return null;
            mesh = chain.source.Build(made.mesh, $"{chain.mesh.name} LOD{run.StartLod + level} preview");
            mesh.hideFlags = HideFlags.HideAndDontSave;
            previewMeshes[(source, level)] = mesh;
            return mesh;
        }

        // ── Generate from the preview ──

        /// <summary>
        /// Generate with the levels the preview made for these very settings: only their writing, as a
        /// one-stage job. Null when the preview has nothing for them (Generate then makes the levels).
        /// </summary>
        internal UiJob JobFromPreview()
        {
            var run = CurrentPreview;
            if (run == null) return null;
            // The run is written once: a later preview plans a run of its own.
            previewRun = null;
            previewRunKey = null;
            previewRequestedKey = null;
            DestroyPreviewMeshes();
            return LodPipelineOps.JobFromRun(run, Finish, out _);
        }
    }
}
