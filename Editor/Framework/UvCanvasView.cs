// UvCanvasView.cs — UV canvas component for Mesh Lab.
// Handles GL rendering, zoom/pan, shell picking, fill modes.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEditor;

namespace SashaRX.MeshLab
{
    public class UvCanvasView
    {
        public struct FillModeEntry
        {
            public string name;
            public Action<UvCanvasView, float, float, float, Mesh, MeshEntry> drawCallback;
            internal bool shellColors;
        }

        public enum PreviewMode { Off, Checker, Shells3D, Lightmap }

        public class ShellDebugHit
        {
            public MeshEntry entry;
            public Mesh mesh;
            public UvShell shell;
            public int shellId;
            public int uvChannel;
            public Vector2 hoverUv;
            public int tileU, tileV;
            public Vector2 localUv;
            public int drawIndex;
        }

        // Constants & Palette
        public const float UV_LO = -4f, UV_HI = 5f;
        [Obsolete("Nothing in Mesh Lab uses it; it goes in a later version.")]
        public const int BATCH = 4000;
        public const int MAX_TRI = 500000;

        public static readonly Color[] pal = {
            new Color(.20f,.60f,1f),  new Color(1f,.40f,.20f),
            new Color(.30f,.85f,.40f),new Color(.90f,.25f,.60f),
            new Color(.95f,.85f,.20f),new Color(.55f,.30f,.90f),
            new Color(0f,.80f,.80f),  new Color(.85f,.55f,.20f),
            new Color(.60f,.90f,.20f),new Color(.90f,.20f,.20f),
            new Color(.40f,.40f,.90f),new Color(.90f,.70f,.40f),
        };

        public static readonly Color cAccept = new Color(.2f,.85f,.3f,.5f);
        public static readonly Color cAmbig  = new Color(.95f,.85f,.2f,.5f);
        public static readonly Color cMis    = new Color(.9f,.15f,.15f,.5f);
        public static readonly Color cReject = new Color(.4f,.4f,.4f,.5f);
        public static readonly Color cNone   = new Color(.3f,.3f,.3f,.3f);

        public static readonly Color cValClean    = new Color(.2f, .85f, .3f, .4f);
        public static readonly Color cValInverted = new Color(.9f, .15f, .15f, .5f);
        public static readonly Color cValStretch  = new Color(.95f, .85f, .15f, .5f);
        public static readonly Color cValZero     = new Color(.7f, .2f, .9f, .5f);
        public static readonly Color cValOOB      = new Color(1f, .5f, .1f, .5f);
        public static readonly Color cValOverlap  = new Color(1f, .1f, .9f, .55f);
        public static readonly Color cValTexel    = new Color(.1f, .7f, .9f, .5f);

        // Callbacks
        public Action<ShellUvHit> OnDoubleClickShell;

        // Public state
        public float Zoom = 1f;
        public Vector2 Pan;
        public bool Panning;
        public Rect LastCanvasRect;
        public List<FillModeEntry> FillModes = new List<FillModeEntry>();

        /// <summary>
        /// When set, the canvas shows these entries instead of the context's preview-LOD
        /// meshes: a tool's own output (the Remesh &amp; Bake result) laid out with the
        /// same fill modes, wire, border, spot picking and backgrounds. The hub sets it
        /// each frame from <see cref="IUvToolUvContent"/>.
        /// </summary>
        public List<MeshEntry> EntriesOverride;
        // Rendering copies are kept separately so callbacks retain the canonical entry.
        internal readonly Dictionary<MeshEntry, Mesh> DisplayMeshes = new Dictionary<MeshEntry, Mesh>();
        internal readonly Dictionary<MeshEntry, Material[]> DisplayMaterials = new Dictionary<MeshEntry, Material[]>();
        internal Mesh DisplayMesh(UvToolContext ctx, MeshEntry entry)
        {
            if (entry == null) return null;
            return DisplayMeshes.TryGetValue(entry, out var mesh) ? mesh : ctx.DMesh(entry);
        }

        // The Lightmap preview draws an object's UV2 in the rectangle it has in its lightmap; false where the UVs are drawn as
        // they are.
        bool LightmapPlace(UvToolContext ctx, MeshEntry entry, out Vector4 place)
        {
            place = new Vector4(1, 1, 0, 0);
            if (CurrentPreviewMode != PreviewMode.Lightmap || ctx.PreviewUvChannel != 1 || entry?.renderer == null || entry.renderer.lightmapIndex < 0) return false;
            place = entry.renderer.lightmapScaleOffset;
            return true;
        }

        internal Vector2 DisplayUv(UvToolContext ctx, MeshEntry entry, Vector2 uv)
            => LightmapPlace(ctx, entry, out var so) ? new Vector2(uv.x * so.x + so.z, uv.y * so.y + so.w) : uv;

        /// <summary>
        /// What an empty canvas says, flat or 3D: no model is chosen, or the model has no mesh at the level chosen.
        /// </summary>
        internal static string EmptyWords(UvToolContext ctx) => NoModel(ctx)
            ? "No model is shown. Select one in the Hierarchy."
            : "No meshes for this LOD.";

        /// <summary>The window shows no model: none is selected, or the selected object has no mesh of its own.</summary>
        internal static bool NoModel(UvToolContext ctx) => ctx?.MeshEntries == null || ctx.MeshEntries.Count == 0;

        /// <summary>The entries the canvas currently shows.</summary>
        public List<MeshEntry> Entries(UvToolContext ctx) => EntriesOverride ?? ctx.ForLod(ctx.PreviewLod);
        internal bool HasPreviewChannel(UvToolContext ctx, int channel) =>
            channel >= 0 && channel < 8 && (PreviewChannels(ctx) & (1 << channel)) != 0;

        /// <summary>More entries than this keep their channels between frames.</summary>
        internal const int FewEntries = 64;
        int channelMask = -1, channelMaskCount, channelMaskVersion, channelMaskGeneration, channelMaskUv;
        List<MeshEntry> channelMaskEntries;

        /// <summary>The channels shown are asked again: the entries shown changed in a list the mask cannot tell apart
        /// (the hub's entries list is one list for every LOD of a model).</summary>
        internal void ForgetPreviewChannels() => channelMask = -1;

        /// <summary>The UV channels the shown meshes carry, a bit each, read in one pass over the entries. A long list
        /// keeps it while the list, the context's version, its preview channel and the frame caches stand (the hub forgets
        /// it when what it shows changes): a level root's 18,493 meshes asked channel by channel held every frame
        /// 30–60 ms.</summary>
        internal int PreviewChannels(UvToolContext ctx)
        {
            var entries = Entries(ctx);
            if (channelMask >= 0 && ReferenceEquals(channelMaskEntries, entries) && channelMaskCount == entries.Count
                && channelMaskVersion == ctx.PreviewCacheVersion && channelMaskGeneration == previewGeneration
                && channelMaskUv == ctx.PreviewUvChannel)
                return channelMask;
            int mask = 0;
            foreach (var entry in entries) {
                // The stream's presence, never its data: reading every mesh's UVs of a level root held a frame 124 ms.
                var mesh = DisplayMesh(ctx, entry);
                if (mesh == null || mesh.vertexCount == 0) continue;
                for (int channel = 0; channel < 8; ++channel)
                    if ((mask & (1 << channel)) == 0 && UvTopology.HasUv(mesh, channel)) mask |= 1 << channel;
                if (mask == 0xFF) break;
            }
            if (entries.Count > FewEntries) {
                channelMask = mask; channelMaskEntries = entries; channelMaskCount = entries.Count;
                channelMaskVersion = ctx.PreviewCacheVersion; channelMaskGeneration = previewGeneration; channelMaskUv = ctx.PreviewUvChannel;
            }
            else channelMask = -1;
            return mask;
        }

        internal bool EnsurePreviewChannel(UvToolContext ctx)
        {
            if (HasPreviewChannel(ctx, ctx.PreviewUvChannel)) return false;
            for (int channel = 0; channel < 8; ++channel)
                if (HasPreviewChannel(ctx, channel)) { ctx.PreviewUvChannel = channel; ClearHoverState(); return true; }
            return false;
        }
        public int ActiveFillModeIndex;
        public bool FillHidden;
        public bool ShowWireframe = true;
        public bool ShowBorder = true;
        public float FillAlpha = 0.25f;
        internal MeshViewport3D.Shading InspectionShading;
        bool AttributeFillVisible => !FillHidden && InspectionShading != MeshViewport3D.Shading.Shaded && !MeshViewport3D.IsMaterialMode(InspectionShading);
        Material channelPreview;
        readonly Dictionary<long, Color32[]> inspectionColors = new Dictionary<long, Color32[]>();

        /// <summary>
        /// When non-zero, validation fill/overlay draws only triangles whose TriIssue
        /// intersects this mask. When zero (default) every triangle is drawn.
        /// Set by UV2 Transfer's Quality box (Show only in the canvas).
        /// </summary>
        public TransferValidator.TriIssue ValidationFilterMask = TransferValidator.TriIssue.None;

        // Spot mode
        public bool SpotMode;
        public bool LockSelection;
        public bool HoverHitValid;
        /// <summary>The entry <see cref="UvSpot"/> was picked on, while <see cref="HoverHitValid"/>.</summary>
        internal MeshEntry HoverHitEntry;
        public int HoveredShellId = -1;
        public Vector2 UvSpot;
        [Obsolete("Nothing in Mesh Lab uses it; it goes in a later version.")]
        public Vector3 HoverWorldPos;
        public bool CanvasSpotValid;
        public Vector2 CanvasSpotUv;
        public ShellUvHit HoveredShell;
        public ShellUvHit SelectedShell;
        public bool HasHoveredShell;
        public bool HasSelectedShell;
        public ShellDebugHit HoveredShellDebug;
        public ShellDebugHit SelectedShellDebug;

        // Preview
        public PreviewMode CurrentPreviewMode;
        public bool CheckerEnabled;
        internal bool CheckerColorMode;
        internal bool CheckerShowR = true;
        internal bool CheckerShowG = true;
        public float LmExposure = 1f;

        // Materials
        public Material GlMat;
        public Material TexMat;
        [Obsolete("Nothing in Mesh Lab uses it and it is no longer made: always null. It goes in a later version.")]
        public Material SpotMat;
        [Obsolete("Nothing in Mesh Lab uses it and it is no longer made: always null. It goes in a later version.")]
        public Material ShellOverlayMat;
        RenderTexture canvasRT;
        readonly UvPreviewGeometry geometry = new UvPreviewGeometry();
        static readonly int OpacityId = Shader.PropertyToID("_Opacity");
        readonly ShellPreviewColors shellColors = new ShellPreviewColors();
        internal int ShellColorRevision(MeshEntry entry, int channel) => shellColors.Revision(entry, channel);
        internal Dictionary<int, int> ShellColorKeys(UvToolContext ctx, Mesh mesh, PreviewShellData data, MeshEntry entry, out bool ready)
            => shellColors.Get(ctx, mesh, data, entry, out ready);
        internal bool GeometryShellFill => InspectionShading == MeshViewport3D.Shading.Shaded && !CheckerEnabled && (CurrentPreviewMode == PreviewMode.Shells3D ||
            (CurrentPreviewMode == PreviewMode.Off && !FillHidden && ActiveFillModeIndex >= 0 && ActiveFillModeIndex < FillModes.Count && FillModes[ActiveFillModeIndex].shellColors));
        // Fill callbacks may provide their own immutable UV arrays. Completion is
        // independent of array identity so a 3D layer never caches a pending blank.
        internal int DrawBufferRevision => geometry.Generation + fillsArrived;
        int fillsArrived;
        /// <summary>What a fill paints came in from a worker: the 3D layers drawn without it are drawn again.</summary>
        internal void FillArrived() { fillsArrived++; RequestRepaint?.Invoke(); }
        internal static PreviewShellData PreparedShells(UvToolContext ctx, Mesh mesh, int channel)
        {
            ctx.PreviewShellDataCache.TryGetValue(((long)mesh.SessionId() << 8) ^ (uint)channel, out var data);
            return data;
        }
        readonly Dictionary<MeshEntry, (Vector2[] source, Vector4 transform, Vector2[] display)> displayUvs =
            new Dictionary<MeshEntry, (Vector2[], Vector4, Vector2[])>();

        internal Vector2[] DisplayUvs(UvToolContext ctx, MeshEntry entry, Vector2[] uv)
        {
            if (!LightmapPlace(ctx, entry, out var transform)) return uv;
            if (DisplayUvsStand(entry, uv, transform, out var cached)) return cached.display;
            var display = new Vector2[uv.Length];
            for (int i = 0; i < uv.Length; ++i) display[i] = new Vector2(uv[i].x * transform.x + transform.z, uv[i].y * transform.y + transform.w);
            // Replacing an array must also release the batches that held the old one.
            if (cached.display != null) geometry.InvalidateUv(cached.display);
            displayUvs[entry] = (uv, transform, display);
            return display;
        }

        bool DisplayUvsStand(MeshEntry entry, Vector2[] uv, Vector4 transform, out (Vector2[] source, Vector4 transform, Vector2[] display) kept)
            => displayUvs.TryGetValue(entry, out kept) && ReferenceEquals(kept.source, uv) && kept.transform.Equals(transform);

        void DrawGeometry(object uv, object source, string kind, object state, MeshTopology topology,
            float x, float y, float size, Action<UvPreviewGeometry.Builder> build, float opacity = 1f)
        {
            var batch = geometry.Get(uv, source, kind, state, topology, build, TurnOf(uv is Vector2[] data ? data.Length : 0));
            if (!batch) return;
            GlMat.SetFloat(OpacityId, opacity); GlMat.SetPass(0);
            try { Graphics.DrawMeshNow(batch, UvPreviewGeometry.Matrix(x, y, size)); }
            finally { GlMat.SetFloat(OpacityId, 1); GlMat.SetPass(0); }
        }

        // Request repaint
        public Action RequestRepaint;
        internal Action PreviewReady;

        // ── What one repaint may prepare ──
        // The meshes of a repaint are read and their layers built within it while its time lasts, so a model of a few meshes
        // is whole in its first picture. A level's root has thousands of them: the rest are read, and their layers built, in
        // the editor's updates that follow, and the canvas is drawn again as they come.
        long paintUntil;   // 0: nothing is painted, and what asks for a layer gets it at once
        readonly Queue<(UvToolContext ctx, Mesh mesh, MeshEntry entry)> unread = new Queue<(UvToolContext, Mesh, MeshEntry)>();
        readonly UiPreviewScheduler.Work reading;
        bool queuesUnread;

        public UvCanvasView() { reading = new UiPreviewScheduler.Work(ReadUnread); }

        internal void BeginPaint(double seconds)
        {
            paintUntil = Stopwatch.GetTimestamp() + (long)(seconds * Stopwatch.Frequency);
            // While the meshes an earlier repaint left are being read, this one adds none: the repaint after them does.
            queuesUnread = !reading.IsScheduled;
            if (queuesUnread) unread.Clear();
        }

        internal void EndPaint()
        {
            paintUntil = 0;
            if (queuesUnread && unread.Count > 0) reading.Schedule();
            queuesUnread = false;
        }

        bool PaintSpent => paintUntil != 0 && Stopwatch.GetTimestamp() >= paintUntil;

        UvPreviewGeometry.Turn TurnOf(int points) => points > UvPreviewGeometry.AtOncePoints ? UvPreviewGeometry.Turn.Worker
            : PaintSpent ? UvPreviewGeometry.Turn.Update : UvPreviewGeometry.Turn.Now;

        /// <summary>Whether a mesh's arrays are there to paint it with: read already, or read by the painting itself while this
        /// repaint has time left. A mesh that has to wait is put in the queue.</summary>
        internal bool ReadyToPaint(UvToolContext ctx, Mesh mesh, MeshEntry entry)
        {
            if (!PaintSpent || IsRead(ctx, mesh, entry)) return true;
            if (queuesUnread) unread.Enqueue((ctx, mesh, entry));
            return false;
        }

        bool IsRead(UvToolContext ctx, Mesh mesh, MeshEntry entry)
        {
            if (!cachedTriangles.ContainsKey(mesh.SessionId()) || !cachedUvs.TryGetValue(ChannelKey(mesh, ctx.PreviewUvChannel), out var uv)) return false;
            if (uv == null) return true;   // nothing is painted of a mesh without the channel
            if (MeshViewport3D.IsMaterialMode(InspectionShading) && !LayersSkipped ? !cachedUvs.ContainsKey(ChannelKey(mesh, 0))
                : AttributeFillVisible && !LayersSkipped && !inspectionColors.ContainsKey(InspectionKey(mesh))) return false;
            return !LightmapPlace(ctx, entry, out var place) || DisplayUvsStand(entry, uv, place, out _);
        }

        UiPreviewScheduler.Result ReadUnread(long until)
        {
            while (unread.Count > 0 && Stopwatch.GetTimestamp() < until) {
                var (ctx, mesh, entry) = unread.Dequeue();
                if (!mesh) continue;
                SyncSnapshotVersion(ctx);
                GetTrianglesCached(mesh);
                var uv = RdUvCached(mesh, ctx.PreviewUvChannel);
                if (uv == null) continue;
                DisplayUvs(ctx, entry, uv);
                if (LayersSkipped) continue;
                if (MeshViewport3D.IsMaterialMode(InspectionShading)) RdUvCached(mesh, 0);
                else if (AttributeFillVisible) AttributeColors(mesh);
            }
            repaintOwed = true;
            return unread.Count > 0 ? UiPreviewScheduler.Result.Continue : UiPreviewScheduler.Result.Done;
        }

        // ── What the preparation finished ──
        // Each picture draws every mesh again, so thousands of finished parts ask for a few pictures, not for one each: at
        // once when nothing more is coming, else a few times a second.
        internal const double AnnounceSeconds = .2;
        bool spotOwed, previewsOwed, repaintOwed;
        double announcedAt;

        bool Preparing => previewRequests.Count > 0 || previewTask != null || reading.IsScheduled || geometry.Building || PreviewWorkTicks.Count > 0;

        void AnnounceFinished()
        {
            if (!spotOwed && !previewsOwed && !repaintOwed) return;
            double now = EditorApplication.timeSinceStartup;
            if (Preparing && now - announcedAt < AnnounceSeconds) return;
            announcedAt = now;
            bool spot = spotOwed, previews = previewsOwed;
            spotOwed = previewsOwed = repaintOwed = false;
            if (spot) RefreshUvSpot();
            if (previews) PreviewReady?.Invoke();
            RequestRepaint?.Invoke();
        }

        // Mesh snapshots retained until explicit invalidation (never cleared by painting).
        readonly Dictionary<UvToolContext, int> snapshotVersions = new Dictionary<UvToolContext, int>();
        readonly HashSet<UvToolContext> previewContexts = new HashSet<UvToolContext>();
        internal void SyncSnapshotVersion(UvToolContext ctx)
        {
            previewContexts.Add(ctx);
            if (snapshotVersions.TryGetValue(ctx, out int version) && version == ctx.PreviewCacheVersion) return;
            snapshotVersions[ctx] = ctx.PreviewCacheVersion;
            cachedTriangles.Clear(); cachedUvs.Clear(); geometry.Dispose(); displayUvs.Clear();
        }
        readonly Dictionary<int, int[]> cachedTriangles = new Dictionary<int, int[]>();
        readonly Dictionary<long, Vector2[]> cachedUvs = new Dictionary<long, Vector2[]>();


        static void SetPreviewUpdates(EditorApplication.CallbackFunction callback, bool enabled)
        {
            EditorApplication.update -= callback;
            if (enabled) EditorApplication.update += callback;
        }

        public void Init()
        {
            disposed = false;
            geometry.Ready = () => repaintOwed = true;
            shellColors.Ready = () => previewsOwed = true;
            SetPreviewUpdates(PollPreviewJobs, true);
            VertexChannels.Changed += InvalidateInspection;
            VertexChannels.ManyChanged += InvalidateInspections;
            var sh = Shader.Find("Hidden/Internal-Colored");
            if (sh == null) return;
            GlMat = new Material(Shader.Find("Hidden/MeshLab/UvPreviewFill") ?? sh) { hideFlags = HideFlags.HideAndDontSave };
            GlMat.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
            GlMat.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
            GlMat.SetInt("_Cull", (int)CullMode.Off);
            GlMat.SetInt("_ZWrite", 0);

            var texShader = Shader.Find("Hidden/UnityMeshLab/TintedTexture");
            if (texShader == null) texShader = Shader.Find("Unlit/Transparent");
            if (texShader != null)
                TexMat = new Material(texShader) { hideFlags = HideFlags.HideAndDontSave };
        }

        public void Cleanup()
        {
            disposed = true;
            geometry.Ready = null;
            SetPreviewUpdates(PollPreviewJobs, false);
            ClearFrameCaches();
            ForgetUvSpotPointer(); PreviewReady = null; shellColors.Ready = null; shellColors.Dispose(); previewContexts.Clear();
            VertexChannels.Changed -= InvalidateInspection;
            VertexChannels.ManyChanged -= InvalidateInspections;
            inspectionColors.Clear();
            DisplayMeshes.Clear();
            DisplayMaterials.Clear();
            if (canvasRT) { canvasRT.Release(); UnityEngine.Object.DestroyImmediate(canvasRT); canvasRT = null; }
            if (GlMat) UnityEngine.Object.DestroyImmediate(GlMat);
            if (TexMat) UnityEngine.Object.DestroyImmediate(TexMat);
            if (channelPreview) UnityEngine.Object.DestroyImmediate(channelPreview);
            channelPreview = null;
            GlMat = TexMat = null;
        }

        public void SetFillModes(List<FillModeEntry> modes)
        {
            FillModes = modes ?? new List<FillModeEntry>();
            ActiveFillModeIndex = Mathf.Clamp(ActiveFillModeIndex, 0, Mathf.Max(0, FillModes.Count - 1));
        }

        public void ClearHoverState(bool repaint = true)
        {
            ForgetUvSpotPointer();
            HoverHitValid = false; HoverHitEntry = null;
            HoveredShellId = -1;
            UvSpot = Vector2.zero;
            CanvasSpotValid = false;
            HasHoveredShell = false;
            HasSelectedShell = false;
            HoveredShellDebug = null;
            SelectedShellDebug = null;
            if (repaint) RequestRepaint?.Invoke();
        }

        // ════════════════════════════════════════════════════════════
        //  Main Draw
        // ════════════════════════════════════════════════════════════

        static readonly Color CanvasGround = new Color(.08f, .08f, .08f);
        static readonly UiStyle skippedStyle = new UiStyle(() => new GUIStyle(EditorStyles.centeredGreyMiniLabel) { alignment = TextAnchor.MiddleLeft });
        static readonly UiStyle emptyStyle = new UiStyle(() => new GUIStyle(EditorStyles.centeredGreyMiniLabel) { alignment = TextAnchor.MiddleCenter, wordWrap = true });

        public void OnGUI(UvToolContext ctx, Action<UvCanvasView, float, float, float> toolOverlay)
        {
            SyncSnapshotVersion(ctx);
            // Reserve the viewport even when empty; a trailing FlexibleSpace would
            // override ExpandHeight and collapse a populated canvas to one row.
            var canvasRect = GUILayoutUtility.GetRect(GUIContent.none, GUIStyle.none,
                GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
            LastCanvasRect = canvasRect;

            var ee = Entries(ctx);
            if (ee.Count == 0)
            {
                // As the 3D view says it: on the canvas's own ground, not as a message.
                EditorGUI.DrawRect(canvasRect, CanvasGround);
                GUI.Label(canvasRect, EmptyWords(ctx), emptyStyle.Value);
                HoveredShellDebug = null;
                return;
            }

            List<string> canvasGroupKeys = null;
            if (EntriesOverride == null && ctx.IsolatedMeshGroup >= 0)
                canvasGroupKeys = ctx.BuildGroupKeys(ctx.PreviewLod);

            var draws = new List<ValueTuple<Mesh, MeshEntry, int>>();
            for (int i = 0; i < ee.Count; i++)
            {
                if (canvasGroupKeys != null && ctx.IsolatedMeshGroup >= 0 && ctx.IsolatedMeshGroup < canvasGroupKeys.Count)
                {
                    string eKey = ee[i].meshGroupKey ?? (ee[i].renderer != null ? ee[i].renderer.name : null);
                    if (eKey != canvasGroupKeys[ctx.IsolatedMeshGroup]) continue;
                }
                Mesh m = DisplayMesh(ctx, ee[i]);
                if (m != null) draws.Add(new ValueTuple<Mesh, MeshEntry, int>(m, ee[i], i));
            }
            if (draws.Count == 0) { HoveredShellDebug = null; return; }

            float baseSz = Mathf.Max(64, Mathf.Min(canvasRect.width, canvasRect.height));
            float sz = baseSz * Zoom;
            float cx = (canvasRect.width - sz) * 0.5f + Pan.x;
            float cy = (canvasRect.height - sz) * 0.5f + Pan.y;

            HandleCanvasInput(ctx, canvasRect, baseSz, sz, cx, cy);

            if (Event.current.type == EventType.Repaint && GlMat != null)
            {
                EditorGUI.DrawRect(canvasRect, CanvasGround);

                var pixels = TargetPixels(canvasRect, EditorGUIUtility.pixelsPerPoint);
                if (canvasRT == null || canvasRT.width != pixels.x || canvasRT.height != pixels.y)
                {
                    if (canvasRT) { canvasRT.Release(); UnityEngine.Object.DestroyImmediate(canvasRT); }
                    canvasRT = new RenderTexture(pixels.x, pixels.y, 0, RenderTextureFormat.ARGB32);
                    canvasRT.antiAliasing = 4;
                    canvasRT.antiAliasing = SystemInfo.GetRenderTextureSupportedMSAASampleCount(canvasRT.descriptor);
                    canvasRT.hideFlags = HideFlags.HideAndDontSave;
                }

                var prevRT = RenderTexture.active;
                RenderTexture.active = canvasRT;
                GL.Clear(true, true, new Color(.08f,.08f,.08f, 1f));

                bool push = false;
                try
                {
                    GlMat.SetPass(0);
                    GL.PushMatrix(); push = true;
                    // The drawing stays in the window's points, as the pointer and the tools' overlays are.
                    GL.LoadPixelMatrix(0, canvasRect.width, canvasRect.height, 0);

                    var occupiedTiles = (CurrentPreviewMode == PreviewMode.Lightmap)
                        ? new HashSet<Vector2Int> { new Vector2Int(0, 0) }
                        : GetOccupiedUdimTiles(ctx, draws, ctx.PreviewUvChannel);

                    GL.Begin(GL.QUADS);
                    GL.Color(new Color(.12f,.12f,.12f));
                    foreach (var tile in occupiedTiles)
                    {
                        float tx = cx + tile.x * sz, ty = cy - tile.y * sz;
                        GL.Vertex3(tx, ty, 0); GL.Vertex3(tx + sz, ty, 0);
                        GL.Vertex3(tx + sz, ty + sz, 0); GL.Vertex3(tx, ty + sz, 0);
                    }
                    GL.End();

                    Texture bgTex = ResolveUvPreviewBackgroundTexture(ctx, draws);
                    if (bgTex != null)
                    {
                        float bgAlpha = CheckerEnabled ? 0.33333f : (CurrentPreviewMode == PreviewMode.Lightmap ? 0.85f : 0.95f);
                        var bgTiles = (CurrentPreviewMode == PreviewMode.Lightmap)
                            ? new HashSet<Vector2Int> { new Vector2Int(0, 0) }
                            : occupiedTiles;
                        float bgExposure = CurrentPreviewMode == PreviewMode.Lightmap ? LmExposure : 1f;
                        GlTextureBg(cx, cy, sz, bgTex, Vector2.one, Vector2.zero, bgAlpha, bgTiles, bgExposure);
                        GlMat.SetPass(0);
                    }

                    if (CheckerEnabled && CheckerColorMode)
                        GlUvColorBg(cx, cy, sz, 0.33333f, occupiedTiles);
                    else if (bgTex == null && (CheckerEnabled || !FillHidden || ctx.PreviewUvChannel == 1))
                    {
                        float baseAlpha = ctx.PreviewUvChannel == 1 ? 0.24f : (CheckerEnabled ? 0.33333f : FillAlpha * 0.45f);
                        float checkerAlpha = Mathf.Clamp(baseAlpha, 0.06f, 0.33333f);
                        GlCheckerBg(cx, cy, sz, 8, checkerAlpha, ctx.PreviewUvChannel == 1, occupiedTiles);
                    }

                    GlGrid(cx, cy, sz, occupiedTiles);

                    PaintMeshes(ctx, draws, cx, cy, sz);

                    toolOverlay?.Invoke(this, cx, cy, sz);
                    if (SpotMode) DrawSpotOutlines(ctx, draws, cx, cy, sz);

                    if (SpotMode) GlDrawUvSpot(ctx, cx, cy, sz);
                }
                catch (Exception ex) { UvtLog.Warn("[UV] GL: " + ex.Message); }
                finally { if (push) GL.PopMatrix(); }

                RenderTexture.active = prevRT;
                GUI.DrawTexture(canvasRect, canvasRT, ScaleMode.StretchToFill, false);
            }

            if (SpotMode)
                DrawShellDebugOverlay(canvasRect);
            if (LayersSkipped)
                GUI.Label(new Rect(canvasRect.x + 6, canvasRect.yMax - EditorGUIUtility.singleLineHeight - 4, canvasRect.width - 12, EditorGUIUtility.singleLineHeight),
                    new GUIContent(SkippedWords, "On so many meshes they cannot be told apart, and drawing them would hold the window on every repaint. Select fewer meshes to see them."),
                    skippedStyle.Value);
        }

        /// <summary>The size of the canvas's target in the display's own pixels: a target of a pixel per point is stretched
        /// on a scaled display, and every line in it goes soft.</summary>
        internal static Vector2Int TargetPixels(Rect canvas, float pixelsPerPoint) => new Vector2Int(
            Mathf.Max(1, Mathf.CeilToInt(canvas.width * pixelsPerPoint)), Mathf.Max(1, Mathf.CeilToInt(canvas.height * pixelsPerPoint)));

        /// <summary>The most meshes the fill and the borders are drawn on: past it each repaint drew up to two more
        /// batches for every one of thousands of meshes, too small to be read.</summary>
        internal const int MaxLayeredMeshes = 500;

        internal static readonly string SkippedWords = $"Fill and borders: not drawn past {MaxLayeredMeshes} meshes";

        /// <summary>The last picture had more meshes than <see cref="MaxLayeredMeshes"/>: only their wire is drawn.</summary>
        internal bool LayersSkipped { get; private set; }

        bool FillVisible => MeshViewport3D.IsMaterialMode(InspectionShading) || AttributeFillVisible || CurrentPreviewMode == PreviewMode.Shells3D
            || !FillHidden && ActiveFillModeIndex >= 0 && ActiveFillModeIndex < FillModes.Count;

        /// <summary>Whether a picture of this many meshes leaves out a fill or borders that are switched on.</summary>
        internal bool SkipsLayers(int meshes) => meshes > MaxLayeredMeshes && (FillVisible || ShowBorder);

        internal void PaintMeshes(UvToolContext ctx, List<ValueTuple<Mesh, MeshEntry, int>> draws, float cx, float cy, float sz)
        {
            LayersSkipped = SkipsLayers(draws.Count);
            BeginPaint(UiPreviewScheduler.StepSeconds);
            try {
                foreach (var item in draws)
                    if (ReadyToPaint(ctx, item.Item1, item.Item2)) PaintMesh(ctx, item.Item1, item.Item2, cx, cy, sz);
            }
            finally { EndPaint(); }
        }

        void PaintMesh(UvToolContext ctx, Mesh mesh, MeshEntry entry, float cx, float cy, float sz)
        {
            var uvs = RdUvCached(mesh, ctx.PreviewUvChannel);
            var tri = GetTrianglesCached(mesh);
            if (uvs == null || tri == null) return;

            uvs = DisplayUvs(ctx, entry, uvs);

            int uN = uvs.Length, fN = tri.Length / 3;
            if (!LayersSkipped && FillVisible)
            {
                if (MeshViewport3D.IsMaterialMode(InspectionShading))
                    GlMaterialFill(cx, cy, sz, mesh, entry, uvs);
                else if (AttributeFillVisible)
                    GlAttributeFill(cx, cy, sz, mesh, uvs, tri);
                else if (CurrentPreviewMode == PreviewMode.Shells3D)
                    GlFillSh(ctx, cx, cy, sz, mesh, fN, uN, entry, -1, -1, uvs);
                else
                    FillModes[ActiveFillModeIndex].drawCallback?.Invoke(this, cx, cy, sz, mesh, entry);
            }

            if (ShowBorder && !LayersSkipped) GlUvBoundary(ctx, cx, cy, sz, mesh, uvs, tri, uN);
            if (ShowWireframe) GlWr(cx,cy,sz, uvs,tri,fN,uN);
        }

        // ════════════════════════════════════════════════════════════
        //  UV layer for the 3D canvas
        // ════════════════════════════════════════════════════════════

        /// <summary>
        /// Renders what this canvas would draw for ONE mesh — the preview background
        /// (checker, lightmap or main texture), the active fill mode, the border edges —
        /// into a square UV-space texture (tile 0 only, transparent elsewhere), with the
        /// same pixel matrix and helpers as the canvas, so the 3D canvas can lay the UV
        /// viewer over the model. Wire is left to the 3D view (true 3D lines). Returns
        /// the texture (reusing target when its size fits) or null when GL is unavailable.
        /// </summary>
        [Obsolete("Nothing in Mesh Lab uses it; it goes in a later version.")]
        public RenderTexture RenderUvLayer(UvToolContext ctx, Mesh mesh, MeshEntry entry, RenderTexture target, int size)
            => RenderUvLayer(ctx, mesh, entry, target, size, true);

        public RenderTexture RenderUvLayer(UvToolContext ctx, Mesh mesh, MeshEntry entry, RenderTexture target, int size, bool drawBorders)
            => RenderUvLayer(ctx, mesh, entry, target, size, drawBorders, null);

        internal RenderTexture RenderUvLayer(UvToolContext ctx, Mesh mesh, MeshEntry entry, RenderTexture target, int size, bool drawBorders, LightmapData[] lightmaps)
        {
            SyncSnapshotVersion(ctx);
            if (GlMat == null || mesh == null) return null;
            if (target == null || target.width != size || target.height != size)
            {
                if (target) { target.Release(); UnityEngine.Object.DestroyImmediate(target); }
                target = new RenderTexture(size, size, 0, RenderTextureFormat.ARGB32) { hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Bilinear };
                target.antiAliasing = 4;
                target.antiAliasing = SystemInfo.GetRenderTextureSupportedMSAASampleCount(target.descriptor);
            }
            var prevRT = RenderTexture.active;
            RenderTexture.active = target;
            GL.Clear(true, true, new Color(0f, 0f, 0f, 0f));
            bool push = false;
            try
            {
                GlMat.SetPass(0);
                GL.PushMatrix(); push = true;
                GL.LoadPixelMatrix(0, size, size, 0);
                DrawUvLayerBackground(ctx, mesh, entry, size, lightmaps);
                DrawUvLayerMesh(ctx, mesh, entry, size, drawBorders);
            }
            catch (Exception ex) { UvtLog.Warn("[UV] 3D layer GL: " + ex.Message); }
            finally { if (push) GL.PopMatrix(); }
            RenderTexture.active = prevRT;
            return target;
        }

        /// <summary>The texture <see cref="RenderUvLayer(UvToolContext, Mesh, MeshEntry, RenderTexture, int, bool)"/> lays under
        /// the fill of one mesh (the checker, its lightmap or its material's); null for none.</summary>
        internal Texture LayerBackground(UvToolContext ctx, Mesh mesh, MeshEntry entry, LightmapData[] lightmaps)
        {
            var draws = new List<ValueTuple<Mesh, MeshEntry, int>> { new ValueTuple<Mesh, MeshEntry, int>(mesh, entry, 0) };
            var texture = ResolveUvPreviewBackgroundTexture(ctx, draws, lightmaps);
            // A tool entry's preview texture is the surface the 3D view already shows;
            // laying it over the model again would only dim it.
            return entry != null && entry.renderer == null && texture == entry.previewTexture && !CheckerEnabled ? null : texture;
        }

        void DrawUvLayerBackground(UvToolContext ctx, Mesh mesh, MeshEntry entry, float sz, LightmapData[] lightmaps)
        {
            float cx = 0f, cy = 0f;
            var tile = new HashSet<Vector2Int> { new Vector2Int(0, 0) };
            Texture bgTex = LayerBackground(ctx, mesh, entry, lightmaps);
            if (bgTex != null)
            {
                float bgAlpha = CheckerEnabled ? 1f : 0.95f;
                float bgExposure = CurrentPreviewMode == PreviewMode.Lightmap ? LmExposure : 1f;
                GlTextureBg(cx, cy, sz, bgTex, Vector2.one, Vector2.zero, bgAlpha, tile, bgExposure);
                GlMat.SetPass(0);
            }
            else if (CheckerEnabled && CheckerColorMode)
                GlUvColorBg(cx, cy, sz, 1f, tile);
            else if (CheckerEnabled)
                GlCheckerBg(cx, cy, sz, 8, 1f, ctx.PreviewUvChannel == 1, tile);

        }

        void DrawUvLayerMesh(UvToolContext ctx, Mesh mesh, MeshEntry entry, float sz, bool drawBorders)
        {
            float cx = 0f, cy = 0f;
            var uvs = RdUvCached(mesh, ctx.PreviewUvChannel);
            var tri = GetTrianglesCached(mesh);
            if (uvs == null || tri == null) return;
            uvs = DisplayUvs(ctx, entry, uvs);
            int uN = uvs.Length, fN = tri.Length / 3;
            bool hasFill = !CheckerEnabled && !FillHidden && FillModes.Count > 0 && ActiveFillModeIndex >= 0 && ActiveFillModeIndex < FillModes.Count;
            if (MeshViewport3D.IsMaterialMode(InspectionShading)) GlMaterialFill(cx, cy, sz, mesh, entry, uvs);
            else if (!CheckerEnabled && AttributeFillVisible) GlAttributeFill(cx, cy, sz, mesh, uvs, tri);
            else if (CurrentPreviewMode == PreviewMode.Shells3D) GlFillSh(ctx, cx, cy, sz, mesh, fN, uN, entry, -1, -1, uvs);
            else if (hasFill) FillModes[ActiveFillModeIndex].drawCallback?.Invoke(this, cx, cy, sz, mesh, entry);
            if (ShowBorder && drawBorders) GlUvBoundary(ctx, cx, cy, sz, mesh, uvs, tri, uN);
        }

        /// <summary>The spot-mode info panel for a hit found in the 3D canvas.</summary>
        public ShellDebugHit MakeHit(UvToolContext ctx, MeshEntry entry, Mesh mesh, UvShell shell, Vector2 uvPoint)
            => BuildHit(ctx, entry, mesh, shell, uvPoint, 0);

        /// <summary>The hover/selection info panel in the canvas's top-right corner.</summary>
        public void DrawShellInfoPanel(Rect canvasRect) => DrawShellDebugOverlay(canvasRect);

        // ════════════════════════════════════════════════════════════
        //  Input Handling
        // ════════════════════════════════════════════════════════════

        internal static bool IsSpotInput(EventType type) => type == EventType.MouseMove || type == EventType.MouseDown || type == EventType.MouseDrag;

        internal void HandleCanvasInput(UvToolContext ctx, Rect canvasRect, float baseSz, float sz, float cx, float cy)
        {
            var e = Event.current;

            if (e.type == EventType.ScrollWheel && canvasRect.Contains(e.mousePosition))
            {
                float oldZoom = Zoom;
                float oldSz = baseSz * oldZoom;
                float factor = e.delta.y > 0 ? 0.9f : 1.1f;
                Zoom = Mathf.Clamp(Zoom * factor, 0.01f, 20f);
                float newSz = baseSz * Zoom;
                Vector2 local = e.mousePosition - canvasRect.position;
                float mx = local.x - cx, my = local.y - cy;
                Pan.x = local.x - mx * (newSz / oldSz) - (canvasRect.width - newSz) * 0.5f;
                Pan.y = local.y - my * (newSz / oldSz) - (canvasRect.height - newSz) * 0.5f;
                e.Use(); RequestRepaint?.Invoke();
            }

            // Before the pan, which uses every press of the middle button.
            if (e.type == EventType.MouseDown && e.button == 2 && e.clickCount == 2 && canvasRect.Contains(e.mousePosition))
            { FitToUvBounds(ctx); e.Use(); return; }

            bool startPan = canvasRect.Contains(e.mousePosition) &&
                ((e.type == EventType.MouseDown && e.button == 2) ||
                 (e.type == EventType.MouseDown && e.button == 0 && e.alt));
            if (startPan) { Panning = true; e.Use(); }
            if (e.type == EventType.MouseDrag && Panning) { Pan += e.delta; e.Use(); RequestRepaint?.Invoke(); }
            if (e.rawType == EventType.MouseUp && (e.button == 2 || e.button == 0)) Panning = false;

            if (e.type == EventType.KeyDown && e.keyCode == KeyCode.F && canvasRect.Contains(e.mousePosition))
            { FitToUvBounds(ctx); e.Use(); }

            if (!SpotMode || !IsSpotInput(e.type)) return;

            if (!canvasRect.Contains(e.mousePosition))
            {
                ForgetUvSpotPointer();
                if (!SpotSelectionLocked) ClearSpotHover();
                return;
            }

            Vector2 localPos = e.mousePosition - canvasRect.position;
            Vector2 uv = new Vector2((localPos.x - cx) / sz, 1f - ((localPos.y - cy) / sz));
            bool select = e.type == EventType.MouseDown && e.button == 0 && !e.alt;
            UpdateUvSpot(ctx, uv, select);
            RequestRepaint?.Invoke();
            SceneView.RepaintAll();

            if (select)
            {
                // Double-click → focus SceneView camera on shell
                if (e.clickCount == 2 && HasSelectedShell)
                {
                    try
                    {
                        OnDoubleClickShell?.Invoke(SelectedShell);
                    }
                    catch (Exception ex)
                    {
                        UvtLog.Error($"[UV Canvas] Double-click shell focus failed: {ex.Message}");
                    }
                }

                e.Use(); RequestRepaint?.Invoke(); SceneView.RepaintAll();
            }
        }

        internal bool SpotSelectionLocked => LockSelection && HasSelectedShell && SelectedShell.shellId >= 0;
        UvToolContext uvSpotContext;
        Vector2 uvSpotPointer;
        bool selectUvSpotWhenReady;

        internal void SetSelectionLock(bool locked)
        {
            LockSelection = locked;
            if (locked && !HasSelectedShell && HasHoveredShell) SelectSpotHover();
            if (SpotSelectionLocked) {
                HoveredShell = SelectedShell; HasHoveredShell = true;
                HoveredShellDebug = SelectedShellDebug != null ? CloneHit(SelectedShellDebug) : null;
                HoveredShellId = SelectedShell.shellId; UvSpot = SelectedShell.uvHit;
                CanvasSpotUv = SelectedShell.uvHit; CanvasSpotValid = true; HoverHitValid = false;
            }
        }

        internal void ClearSpotSelection()
        {
            HasSelectedShell = false; SelectedShellDebug = null;
        }

        internal void ClearSpotHover()
        {
            HasHoveredShell = false; HoveredShellDebug = null;
            HoverHitValid = false; HoverHitEntry = null; HoveredShellId = -1; CanvasSpotValid = false;
        }

        internal void ForgetUvSpotPointer()
        {
            uvSpotContext = null; selectUvSpotWhenReady = false;
        }

        internal void ApplySpotHit(bool found, ShellUvHit hit, ShellDebugHit debug, Vector3? world = null)
        {
            if (SpotSelectionLocked) return;
            if (!found || hit.meshEntry == null || hit.shellId < 0) { ClearSpotHover(); return; }
            HoveredShell = hit; HasHoveredShell = true; HoveredShellDebug = debug;
            HoveredShellId = hit.shellId; UvSpot = hit.uvHit;
            CanvasSpotUv = hit.uvHit; CanvasSpotValid = true;
            HoverHitValid = world.HasValue; HoverHitEntry = hit.meshEntry;
        }

        internal bool SelectSpotHover()
        {
            if (SpotSelectionLocked) return true;
            if (!HasHoveredShell || HoveredShell.shellId < 0) { ClearSpotSelection(); return false; }
            SelectedShell = HoveredShell; HasSelectedShell = true;
            SelectedShellDebug = HoveredShellDebug != null ? CloneHit(HoveredShellDebug) : null;
            return true;
        }

        internal void UpdateUvSpot(UvToolContext ctx, Vector2 uv, bool select = false)
        {
            if (SpotSelectionLocked) return;
            uvSpotContext = ctx; uvSpotPointer = uv; selectUvSpotWhenReady = select;
            RefreshUvSpot();
        }

        void RefreshUvSpot()
        {
            if (!SpotMode || SpotSelectionLocked || uvSpotContext == null) return;
            ShellUvHit hit = default;
            bool found = TryPickUvHit(uvSpotContext, uvSpotPointer, ref hit);
            ShellDebugHit debug = null;
            if (found) {
                var mesh = DisplayMesh(uvSpotContext, hit.meshEntry);
                var cache = GetPreviewShellCache(uvSpotContext, mesh, uvSpotContext.PreviewUvChannel);
                if (cache != null && cache.shellById.TryGetValue(hit.shellId, out var shell))
                    debug = MakeHit(uvSpotContext, hit.meshEntry, mesh, shell, hit.uvHit);
            }
            ApplySpotHit(found, hit, debug);
            // The UV pointer can still drive a scene projection while topology is pending.
            CanvasSpotUv = uvSpotPointer; CanvasSpotValid = true;
            if (selectUvSpotWhenReady && found) { SelectSpotHover(); selectUvSpotWhenReady = false; }
        }

        public void FitToUvBounds(UvToolContext ctx)
        {
            SyncSnapshotVersion(ctx);
            var ee = Entries(ctx);
            float minU=float.MaxValue, minV=float.MaxValue, maxU=float.MinValue, maxV=float.MinValue;
            bool any = false;
            foreach (var entry in ee)
            {
                Mesh m = DisplayMesh(ctx, entry);
                if (m == null) continue;
                // What the canvas draws: in the Lightmap preview an object's own rectangle of the lightmap.
                var uvs = RdUvCached(m, ctx.PreviewUvChannel);
                if (uvs == null) continue;
                uvs = DisplayUvs(ctx, entry, uvs);
                foreach (var u in uvs) { if (!UOk(u)) continue; minU=Mathf.Min(minU,u.x); maxU=Mathf.Max(maxU,u.x); minV=Mathf.Min(minV,u.y); maxV=Mathf.Max(maxV,u.y); any=true; }
            }
            if (!any) { Zoom=1f; Pan=Vector2.zero; RequestRepaint?.Invoke(); return; }
            FocusUvBounds(minU, minV, maxU, maxV);
        }

        public void FocusUvBounds(float minU, float minV, float maxU, float maxV)
        {
            float pad = 0.05f;
            minU -= pad; maxU += pad; minV -= pad; maxV += pad;
            float rangeU = Mathf.Max(maxU - minU, 0.1f);
            float rangeV = Mathf.Max(maxV - minV, 0.1f);
            float W = LastCanvasRect.width, H = LastCanvasRect.height;
            if (W < 64 || H < 64) { Zoom = 1f; Pan = Vector2.zero; RequestRepaint?.Invoke(); return; }
            float baseSz = Mathf.Max(64, Mathf.Min(W, H));
            float zoomU = W / (baseSz * rangeU);
            float zoomV = H / (baseSz * rangeV);
            Zoom = Mathf.Clamp(Mathf.Min(zoomU, zoomV) * 0.92f, 0.01f, 20f);
            float sz = baseSz * Zoom;
            float centerU = (minU + maxU) * 0.5f;
            float centerV = (minV + maxV) * 0.5f;
            Pan.x = sz * (0.5f - centerU);
            Pan.y = sz * (centerV - 0.5f);
            RequestRepaint?.Invoke();
        }

        // ════════════════════════════════════════════════════════════
        //  GL Helpers
        // ════════════════════════════════════════════════════════════

        public static bool UOk(Vector2 u) => u.x >= UV_LO && u.x <= UV_HI && u.y >= UV_LO && u.y <= UV_HI && !float.IsNaN(u.x) && !float.IsNaN(u.y) && !float.IsInfinity(u.x) && !float.IsInfinity(u.y);
        public static bool TOk(Vector2[] u, int n, int a, int b, int c) => a>=0&&a<n&&b>=0&&b<n&&c>=0&&c<n && UOk(u[a])&&UOk(u[b])&&UOk(u[c]);
        public static void Vx(float ox, float oy, float sz, Vector2 u) => GL.Vertex3(ox+u.x*sz, oy+(1f-u.y)*sz, 0);

        static long ChannelKey(Mesh mesh, int channel) => ((long)mesh.SessionId() << 8) ^ (uint)channel;

        public static Vector2[] RdUv(Mesh m, int ch) => UvTopology.ReadUv(m, ch);

        public Vector2[] RdUvCached(Mesh m, int ch)
        {
            long key = ChannelKey(m, ch);
            if (cachedUvs.TryGetValue(key, out var uv)) return uv;
            uv = RdUv(m, ch);
            cachedUvs[key] = uv;
            return uv;
        }

        public int[] GetTrianglesCached(Mesh m)
        {
            int id = m.SessionId();
            if (cachedTriangles.TryGetValue(id, out var tri)) return tri;
            tri = m.triangles;
            cachedTriangles[id] = tri;
            return tri;
        }

        public void ClearFrameCaches()
        {
            ++previewGeneration;
            cachedTriangles.Clear(); cachedUvs.Clear(); geometry.Dispose(); displayUvs.Clear();
            previewRequests.Clear(); queuedPreviews.Clear(); snapshotVersions.Clear();
            reading.Cancel(); unread.Clear();
            // A running job owns only arrays. Let it finish without waiting; its
            // generation check prevents it from publishing stale data.
        }

        public static Color SC(TriangleStatus s)
        {
            switch (s)
            {
                case TriangleStatus.Accepted: return cAccept;
                case TriangleStatus.Ambiguous: return cAmbig;
                case TriangleStatus.BorderRisk: return new Color(1f,.5f,.1f,.5f);
                case TriangleStatus.UnavoidableMismatch: return cMis;
                case TriangleStatus.Rejected: return cReject;
                default: return cNone;
            }
        }

        // ════════════════════════════════════════════════════════════
        //  GL Draw Methods
        // ════════════════════════════════════════════════════════════

        // ── The helpers that lived on this view before Editor/Uv/UvTopology.cs and
        //    Editor/Mesh/MeshAccess.cs: public forwarders so code compiled against them
        //    keeps building; new code calls the libraries. ──
        [Obsolete("Use UvTopology.VoteBestShell(vertToShell, i0, i1, i2); vertCount is the index bound it checked.")]
        public static int VoteBestShell(int[] vertToShell, int vertCount, int i0, int i1, int i2)
            => UvTopology.VoteBestShell(vertToShell, i0 < vertCount ? i0 : -1, i1 < vertCount ? i1 : -1, i2 < vertCount ? i2 : -1);

        [Obsolete("Use UvTopology.BoundaryEdgePairs(tri).")]
        public static int[] BuildBoundaryEdgePairs(int[] tri) => UvTopology.BoundaryEdgePairs(tri);

        [Obsolete("Use UvTopology.PointInTriangle(p, a, b, c).")]
        public static bool PointInTriangle(Vector2 p, Vector2 a, Vector2 b, Vector2 c) => UvTopology.PointInTriangle(p, a, b, c);

        [Obsolete("Use MeshAccess.ReadableCopy(src).")]
        public static Mesh MakeReadableCopy(Mesh src) => MeshAccess.ReadableCopy(src);

        public void GlGrid(float ox, float oy, float sz, HashSet<Vector2Int> occupiedTiles = null)
        {
            GL.Begin(GL.LINES);
            GL.Color(new Color(.25f,.25f,.25f));
            for (int g = 0; g <= 4; g++) { float p = g*.25f*sz; GL.Vertex3(ox+p,oy,0); GL.Vertex3(ox+p,oy+sz,0); GL.Vertex3(ox,oy+p,0); GL.Vertex3(ox+sz,oy+p,0); }
            GL.Color(new Color(.5f,.5f,.5f));
            GL.Vertex3(ox,oy,0); GL.Vertex3(ox+sz,oy,0);
            GL.Vertex3(ox+sz,oy,0); GL.Vertex3(ox+sz,oy+sz,0);
            GL.Vertex3(ox+sz,oy+sz,0); GL.Vertex3(ox,oy+sz,0);
            GL.Vertex3(ox,oy+sz,0); GL.Vertex3(ox,oy,0);
            GL.Color(new Color(.3f,.3f,.3f,.4f));
            if (occupiedTiles != null)
            {
                foreach (var tile in occupiedTiles)
                {
                    if (tile.x == 0 && tile.y == 0) continue;
                    float tx = ox + tile.x * sz, ty = oy - tile.y * sz;
                    GL.Vertex3(tx,ty,0); GL.Vertex3(tx+sz,ty,0);
                    GL.Vertex3(tx+sz,ty,0); GL.Vertex3(tx+sz,ty+sz,0);
                    GL.Vertex3(tx+sz,ty+sz,0); GL.Vertex3(tx,ty+sz,0);
                    GL.Vertex3(tx,ty+sz,0); GL.Vertex3(tx,ty,0);
                }
            }
            GL.End();
        }

        public void GlCheckerBg(float ox, float oy, float sz, int cells, float alpha, bool neutralGray = false, HashSet<Vector2Int> occupiedTiles = null)
        {
            if (cells <= 0 || alpha <= 0f) return;
            var batch = geometry.Get(this, this, "Checker", (cells, neutralGray), MeshTopology.Triangles,
                builder => BuildChecker(builder, cells, neutralGray));
            GlMat.SetFloat(OpacityId, alpha); GlMat.SetPass(0);
            try {
                if (occupiedTiles == null) DrawTile(Vector2Int.zero);
                else foreach (var tile in occupiedTiles) DrawTile(tile);
            }
            finally { GlMat.SetFloat(OpacityId, 1); GlMat.SetPass(0); }
            void DrawTile(Vector2Int tile) => Graphics.DrawMeshNow(batch, UvPreviewGeometry.Matrix(ox + tile.x * sz, oy - tile.y * sz, sz));
        }

        static void BuildChecker(UvPreviewGeometry.Builder builder, int cells, bool neutralGray)
        {
            Color darkColor = neutralGray ? new Color(.24f,.24f,.24f,1) : new Color(.20f,.20f,.20f,1);
            Color lightColor = neutralGray ? new Color(.32f,.32f,.32f,1) : new Color(.38f,.38f,.38f,1);
            for (int y = 0; y < cells; y++)
                for (int x = 0; x < cells; x++) {
                    builder.SetColor(((x + y) & 1) == 0 ? darkColor : lightColor);
                    float x0 = (float)x / cells, x1 = (float)(x + 1) / cells;
                    float y0 = 1f - (float)y / cells, y1 = 1f - (float)(y + 1) / cells;
                    builder.Vertex(new Vector2(x0, y0)); builder.Vertex(new Vector2(x1, y0)); builder.Vertex(new Vector2(x1, y1));
                    builder.Vertex(new Vector2(x0, y0)); builder.Vertex(new Vector2(x1, y1)); builder.Vertex(new Vector2(x0, y1));
                }
        }

        void GlUvColorBg(float ox, float oy, float sz, float alpha, HashSet<Vector2Int> tiles)
        {
            GL.Begin(GL.QUADS);
            foreach (var tile in tiles) {
                float x = ox + tile.x * sz, y = oy - tile.y * sz;
                ColorVertex(x, y, tile.x, tile.y + 1, alpha);
                ColorVertex(x + sz, y, tile.x + 1, tile.y + 1, alpha);
                ColorVertex(x + sz, y + sz, tile.x + 1, tile.y, alpha);
                ColorVertex(x, y + sz, tile.x, tile.y, alpha);
            }
            GL.End();
        }

        void ColorVertex(float x, float y, float u, float v, float alpha)
        {
            float channel = CheckerShowR ? u : v;
            var color = CheckerShowR && CheckerShowG ? new Color(u, v, 0, alpha)
                : new Color(channel, channel, channel, alpha);
            GL.Color(color); GL.Vertex3(x, y, 0);
        }

        public void GlTextureBg(float ox, float oy, float sz, Texture tex, Vector2 tiling, Vector2 offset, float alpha, HashSet<Vector2Int> occupiedTiles = null, float exposure = 1f)
        {
            if (tex == null || TexMat == null) return;
            float e = Mathf.Clamp(exposure, 0f, 10f);
            TexMat.mainTexture = tex;
            TexMat.SetColor("_Color", new Color(e, e, e, Mathf.Clamp01(alpha)));
            TexMat.SetPass(0);
            var tilesToDraw = occupiedTiles ?? new HashSet<Vector2Int> { new Vector2Int(0, 0) };
            GL.Begin(GL.QUADS);
            foreach (var tile in tilesToDraw)
            {
                float tx = ox + tile.x * sz, ty = oy - tile.y * sz;
                GL.TexCoord2(offset.x, offset.y + tiling.y);
                GL.Vertex3(tx, ty, 0);
                GL.TexCoord2(offset.x + tiling.x, offset.y + tiling.y);
                GL.Vertex3(tx + sz, ty, 0);
                GL.TexCoord2(offset.x + tiling.x, offset.y);
                GL.Vertex3(tx + sz, ty + sz, 0);
                GL.TexCoord2(offset.x, offset.y);
                GL.Vertex3(tx, ty + sz, 0);
            }
            GL.End();
        }

        /// <summary>Where on the canvas the spot's marker stands: a hit on a mesh where that mesh is drawn, which in the
        /// Lightmap preview is its rectangle of the lightmap, and else the pointer.</summary>
        internal bool SpotMarker(UvToolContext ctx, out Vector2 uv)
        {
            Vector2 Drawn(MeshEntry entry, Vector2 hit) => ctx == null ? hit : DisplayUv(ctx, entry, hit);
            if (HoverHitValid) uv = Drawn(HoverHitEntry, UvSpot);
            else if (HasHoveredShell) uv = Drawn(HoveredShell.meshEntry, HoveredShell.uvHit);
            else if (SpotSelectionLocked) uv = Drawn(SelectedShell.meshEntry, SelectedShell.uvHit);
            else { uv = CanvasSpotUv; return CanvasSpotValid; }
            return true;
        }

        [Obsolete("Nothing in Mesh Lab uses it; it goes in a later version.")]
        public void GlDrawUvSpot(float ox, float oy, float sz) => GlDrawUvSpot(null, ox, oy, sz);

        void GlDrawUvSpot(UvToolContext ctx, float ox, float oy, float sz)
        {
            if (!SpotMarker(ctx, out var drawUv)) return;

            float px = ox + drawUv.x * sz;
            float py = oy + (1f - drawUv.y) * sz;
            float crossR = Mathf.Max(0.012f * sz, 4f);
            float crossHalfW = Mathf.Max(1.5f, crossR * 0.12f);
            Color markerColor = new Color32(0xFF, 0xBC, 0x51, 0xFF);

            GL.Begin(GL.QUADS);
            GL.Color(markerColor);
            GL.Vertex3(px-crossR, py-crossHalfW, 0); GL.Vertex3(px+crossR, py-crossHalfW, 0);
            GL.Vertex3(px+crossR, py+crossHalfW, 0); GL.Vertex3(px-crossR, py+crossHalfW, 0);
            GL.Vertex3(px-crossHalfW, py-crossR, 0); GL.Vertex3(px+crossHalfW, py-crossR, 0);
            GL.Vertex3(px+crossHalfW, py+crossR, 0); GL.Vertex3(px-crossHalfW, py+crossR, 0);
            GL.End();
        }

        void InvalidateInspection(Mesh mesh)
        {
            if (mesh) {
                int id = mesh.SessionId();
                foreach (var ctx in previewContexts) {
                    ++ctx.PreviewCacheVersion;
                    ctx.PreviewBvhCache.Remove(id); ctx.UvPreviewShellCache.Clear();
                    for (int channel = 0; channel < 8; ++channel) {
                        long key = ((long)id << 8) ^ (uint)channel;
                        ctx.PreviewShellDataCache.Remove(key); ctx.UvBoundaryEdgeCache.Remove(key); ctx.OccupiedTilesPerMesh.Remove(key);
                    }
                }
            }
            ClearInspectionCache(); ClearFrameCaches(); shellColors.Dispose();
        }
        // Many meshes at once: the per-mesh caches of the previewed contexts are dropped whole, once.
        void InvalidateInspections(IReadOnlyCollection<Mesh> meshes)
        {
            if (meshes.Count == 0) return;
            foreach (var ctx in previewContexts) {
                ++ctx.PreviewCacheVersion;
                ctx.PreviewBvhCache.Clear(); ctx.UvPreviewShellCache.Clear();
                ctx.PreviewShellDataCache.Clear(); ctx.UvBoundaryEdgeCache.Clear(); ctx.OccupiedTilesPerMesh.Clear();
            }
            ClearInspectionCache(); ClearFrameCaches(); shellColors.Dispose();
        }
        internal void ClearInspectionCache() => inspectionColors.Clear();

        void GlMaterialFill(float ox, float oy, float sz, Mesh mesh, MeshEntry entry, Vector2[] layout)
        {
            if (!channelPreview) {
                var shader = Shader.Find("Hidden/MeshLab/MaterialChannelPreview");
                if (!shader) return;
                channelPreview = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
                channelPreview.SetFloat("_ZWrite", 0);
                channelPreview.SetFloat("_ZTest", (float)CompareFunction.Always);
            }
            Material[] materials = null;
            if (entry != null) DisplayMaterials.TryGetValue(entry, out materials);
            if (materials == null && entry?.renderer) materials = PreviewMaterials.Original(entry.renderer);
            var batch = geometry.GetMaterialFill(layout, mesh, RdUvCached(mesh, 0), TurnOf(layout.Length));
            if (!batch) return;
            var matrix = UvPreviewGeometry.Matrix(ox, oy, sz);
            int slots = MaterialChannelPreview.DrawSlotCount(mesh.subMeshCount, materials);
            for (int slot = 0; slot < slots; ++slot) {
                int sub = Mathf.Min(slot, mesh.subMeshCount - 1);
                var topology = mesh.GetTopology(sub);
                if (topology != MeshTopology.Triangles && topology != MeshTopology.Quads) continue;
                var source = materials != null && slot < materials.Length ? materials[slot] : null;
                var data = MaterialChannelPreview.Read(source, InspectionShading);
                if (!source && InspectionShading == MeshViewport3D.Shading.Albedo && entry?.previewTexture) {
                    data.texture = entry.previewTexture; data.tint = Color.white;
                }
                data.Apply(channelPreview);
                if (!channelPreview.SetPass(0)) continue;
                Graphics.DrawMeshNow(batch, matrix, sub);
            }
            GlMat.SetPass(0);
        }

        long InspectionKey(Mesh mesh) => ((long)mesh.SessionId() << 8) | (byte)InspectionShading;

        Color32[] AttributeColors(Mesh mesh)
        {
            long key = InspectionKey(mesh);
            if (!inspectionColors.TryGetValue(key, out var colors)) {
                colors = MeshViewport3D.EncodeColors(mesh, InspectionShading);
                inspectionColors[key] = colors;
            }
            return colors;
        }

        void GlAttributeFill(float ox, float oy, float sz, Mesh mesh, Vector2[] uv, int[] triangles)
        {
            var colors = AttributeColors(mesh);
            DrawGeometry(uv, mesh, "Attribute", (triangles, InspectionShading, colors), MeshTopology.Triangles, ox, oy, sz, batch =>
            {
                foreach (int vertex in triangles) {
                    if (vertex < 0 || vertex >= uv.Length) continue;
                    var color = colors != null ? (Color)colors[vertex] : new Color(.72f, .72f, .72f);
                    color.a = 1;
                    batch.SetColor(color); batch.Vertex(uv[vertex]);
                }
            });
        }

        /// <summary>The islands of a mesh, each in its colour, the selected one lit. <paramref name="hoverShellId"/> is not
        /// used: the island under the pointer is drawn over the fill, which is kept while the pointer moves.</summary>
        public void GlFillSh(UvToolContext ctx, float ox, float oy, float sz, Mesh mesh, int fN, int uN, MeshEntry entry, int hoverShellId, int selectedShellId, Vector2[] uvOverride = null)
        {
            var cache = GetPreviewShellCache(ctx, mesh, ctx.PreviewUvChannel);
            if (cache == null || cache.shells == null) return;
            var uv = uvOverride ?? cache.uvs;
            var t = cache.triangles;

            var keys = shellColors.Get(ctx, mesh, cache, entry, out _);
            bool solid = CurrentPreviewMode == PreviewMode.Shells3D;
            int tot = 0;
            DrawGeometry(uv, (object)entry ?? mesh, "Shell", (cache, keys, ctx.PreviewUvChannel, solid, selectedShellId, uN, fN), MeshTopology.Triangles, ox, oy, sz, batch =>
            {
                foreach (var s in cache.shells)
                {
                    if (tot>=MAX_TRI) break;
                    int colorKey = keys != null && keys.TryGetValue(s.shellId, out int mapped) ? mapped : s.shellId;
                    Color c = pal[UvHashUtil.NonNegativeColorKey(colorKey) % pal.Length];
                    if (s.shellId == selectedShellId)
                        c = Color.Lerp(c, Color.white, 0.45f);
                    c.a = !solid && s.shellId == selectedShellId ? 1.85f : 1f;
                    batch.SetColor(c);
                    foreach (int f in s.faceIndices)
                    {
                        if (tot>=MAX_TRI) break;
                        int a0=t[f*3],a1=t[f*3+1],a2=t[f*3+2];
                        if (!TOk(uv,uN,a0,a1,a2)) continue;
                        batch.Vertex(uv[a0]); batch.Vertex(uv[a1]); batch.Vertex(uv[a2]);
                        tot++;
                    }
                }
            }, solid ? 1f : FillAlpha);
        }

        void DrawSpotOutlines(UvToolContext ctx, List<ValueTuple<Mesh, MeshEntry, int>> draws, float x, float y, float size)
        {
            foreach (var item in draws) {
                int selected = HasSelectedShell && SelectedShell.meshEntry == item.Item2 ? SelectedShell.shellId : -1;
                int hovered = HasHoveredShell && HoveredShell.meshEntry == item.Item2 ? HoveredShell.shellId : -1;
                if (selected < 0 && hovered < 0) continue;
                var cache = GetPreviewShellCache(ctx, item.Item1, ctx.PreviewUvChannel);
                if (cache == null) continue;
                if (selected >= 0) GlOutlineShell(x, y, size, cache.uvs, cache.triangles, cache.uvs.Length, cache, selected, ViewportHighlight.Selected, ctx, item.Item2);
                if (hovered >= 0 && hovered != selected) GlOutlineShell(x, y, size, cache.uvs, cache.triangles, cache.uvs.Length, cache, hovered, ViewportHighlight.Hover, ctx, item.Item2);
            }
        }

        public void GlFillSt(float ox, float oy, float sz, Vector2[] uv, int[] t, int fN, int uN, TriangleStatus[] st)
        {
            int tot = 0;
            DrawGeometry(uv, t, "Status", (st, fN, uN), MeshTopology.Triangles, ox, oy, sz, batch =>
            {
                for (int f=0; f<fN&&tot<MAX_TRI; f++)
                {
                    int a0=t[f*3],a1=t[f*3+1],a2=t[f*3+2];
                    if (!TOk(uv,uN,a0,a1,a2)) continue;
                    batch.SetColor(f<st.Length ? SC(st[f]) : cAccept);
                    batch.Vertex(uv[a0]); batch.Vertex(uv[a1]); batch.Vertex(uv[a2]);
                    tot++;
                }
            });
        }

        [Obsolete("Nothing in Mesh Lab uses it; it goes in a later version.")]
        public void GlBdr(float ox, float oy, float sz, Vector2[] uv, int[] t, int fN, int uN, HashSet<int> bp)
        {
            Color c=new Color(1f,.3f,0f,.35f);
            DrawGeometry(uv, t, "Transfer border", (bp, bp.Count, fN, uN), MeshTopology.Triangles, ox, oy, sz, batch =>
            {
                batch.SetColor(c);
                foreach (int f in bp)
                {
                    if (f>=fN) continue;
                    int a0=t[f*3],a1=t[f*3+1],a2=t[f*3+2];
                    if (!TOk(uv,uN,a0,a1,a2)) continue;
                    batch.Vertex(uv[a0]); batch.Vertex(uv[a1]); batch.Vertex(uv[a2]);
                }
            });
        }

        public void GlWr(float ox, float oy, float sz, Vector2[] uv, int[] t, int fN, int uN)
        {
            int tot = 0; Color c=new Color(.3f,.8f,1f,.35f);
            DrawGeometry(uv, t, "Wire", (fN, uN), MeshTopology.Lines, ox, oy, sz, batch =>
            {
                batch.SetColor(c);
                for (int f=0; f<fN&&tot<MAX_TRI; f++)
                {
                    int a0=t[f*3],a1=t[f*3+1],a2=t[f*3+2];
                    if (!TOk(uv,uN,a0,a1,a2)) continue;
                    batch.Vertex(uv[a0]); batch.Vertex(uv[a1]);
                    batch.Vertex(uv[a1]); batch.Vertex(uv[a2]);
                    batch.Vertex(uv[a2]); batch.Vertex(uv[a0]);
                    tot++;
                }
            });
        }

        public void GlUvBoundary(UvToolContext ctx, float ox, float oy, float sz, Mesh mesh, Vector2[] uv, int[] tri, int uN)
        {
            if (mesh == null || uv == null || tri == null || tri.Length < 3) return;
            var pairs = GetPreviewBoundary(ctx, mesh, ctx.PreviewUvChannel);
            if (pairs == null || pairs.Length == 0) return;
            DrawGeometry(uv, tri, "Boundary", (pairs, uN), MeshTopology.Lines, ox, oy, sz, batch =>
            {
                batch.SetColor(ViewportHighlight.Border);
                for (int i = 0; i + 1 < pairs.Length; i += 2)
                {
                    int a = pairs[i], b = pairs[i + 1];
                    if (a < 0 || b < 0 || a >= uN || b >= uN) continue;
                    if (!UOk(uv[a]) || !UOk(uv[b])) continue;
                    batch.Vertex(uv[a]); batch.Vertex(uv[b]);
                }
            });
        }

        [Obsolete("Nothing in Mesh Lab uses it; it goes in a later version.")]
        public void GlOutlineShell(float ox, float oy, float sz, Vector2[] uv, int[] t, int uN, PreviewShellData cache, int shellId, Color color)
            => GlOutlineShell(ox, oy, sz, uv, t, uN, cache, shellId, color, null, null);

        void GlOutlineShell(float ox, float oy, float sz, Vector2[] uv, int[] t, int uN, PreviewShellData cache, int shellId, Color color,
            UvToolContext ctx, MeshEntry entry)
        {
            if (cache == null || cache.shellById == null) return;
            if (!cache.shellById.TryGetValue(shellId, out var shell)) return;
            var transform = new Vector4(1, 1, 0, 0);
            if (ctx != null) LightmapPlace(ctx, entry, out transform);
            DrawGeometry(uv, (object)entry ?? cache, "Outline " + color.ToString(), (cache, shellId, color, uN, transform), MeshTopology.Lines, ox, oy, sz, batch =>
            {
                batch.SetColor(color);
                foreach (int fi in shell.faceIndices)
                {
                    int a0=t[fi*3],a1=t[fi*3+1],a2=t[fi*3+2];
                    if (!TOk(uv,uN,a0,a1,a2)) continue;
                    Vector2 p0 = new Vector2(uv[a0].x * transform.x + transform.z, uv[a0].y * transform.y + transform.w);
                    Vector2 p1 = new Vector2(uv[a1].x * transform.x + transform.z, uv[a1].y * transform.y + transform.w);
                    Vector2 p2 = new Vector2(uv[a2].x * transform.x + transform.z, uv[a2].y * transform.y + transform.w);
                    batch.Vertex(p0); batch.Vertex(p1);
                    batch.Vertex(p1); batch.Vertex(p2);
                    batch.Vertex(p2); batch.Vertex(p0);
                }
            });
        }

        public void GlFillShellMatch(float ox, float oy, float sz, Vector2[] uv, int[] t, int fN, int uN, int[] vertShellMap)
        {
            if (vertShellMap == null) return;
            int tot = 0;
            DrawGeometry(uv, t, "Shell match", (vertShellMap, fN, uN), MeshTopology.Triangles, ox, oy, sz, batch =>
            {
                for (int f = 0; f < fN && tot < MAX_TRI; f++)
                {
                    int a0 = t[f*3], a1 = t[f*3+1], a2 = t[f*3+2];
                    if (!TOk(uv, uN, a0, a1, a2)) continue;
                    int sh = UvTopology.VoteBestShell(vertShellMap, a0, a1, a2);
                    Color nc = sh < 0
                        ? new Color(0.3f, 0.3f, 0.3f, 1)
                        : new Color(pal[sh % pal.Length].r, pal[sh % pal.Length].g, pal[sh % pal.Length].b, 1.5f);
                    batch.SetColor(nc);
                    batch.Vertex(uv[a0]); batch.Vertex(uv[a1]); batch.Vertex(uv[a2]);
                    tot++;
                }
            }, FillAlpha);
        }

        public void GlFillValidation(float ox, float oy, float sz, Vector2[] uv, int[] t, int fN, int uN, TransferValidator.TriIssue[] perTri)
        {
            if (perTri == null) return;
            var mask = ValidationFilterMask;
            int tot = 0;
            DrawGeometry(uv, t, "Validation", (perTri, mask, fN, uN), MeshTopology.Triangles, ox, oy, sz, batch =>
            {
                for (int f = 0; f < fN && tot < MAX_TRI; f++)
                {
                    int a0 = t[f*3], a1 = t[f*3+1], a2 = t[f*3+2];
                    if (!TOk(uv, uN, a0, a1, a2)) continue;
                    var fl = (f < perTri.Length) ? perTri[f] : TransferValidator.TriIssue.None;
                    if (mask != TransferValidator.TriIssue.None && (fl & mask) == 0) continue;
                    Color nc;
                    if      ((fl & TransferValidator.TriIssue.ZeroArea) != 0)    nc = cValZero;
                    else if ((fl & TransferValidator.TriIssue.Stretched) != 0)   nc = cValStretch;
                    else if ((fl & TransferValidator.TriIssue.Overlap) != 0)     nc = cValOverlap;
                    else if ((fl & TransferValidator.TriIssue.OutOfBounds) != 0) nc = cValOOB;
                    else if ((fl & TransferValidator.TriIssue.TexelDensity) != 0)nc = cValTexel;
                    else if ((fl & TransferValidator.TriIssue.Inverted) != 0)    nc = cValInverted;
                    else nc = cValClean;
                    batch.SetColor(nc);
                    batch.Vertex(uv[a0]); batch.Vertex(uv[a1]); batch.Vertex(uv[a2]);
                    tot++;
                }
            });
        }

        public void GlFillValidationOverlay(float ox, float oy, float sz, Vector2[] uv, int[] t, int fN, int uN, TransferValidator.TriIssue[] perTri)
        {
            if (perTri == null) return;
            var mask = ValidationFilterMask;
            int tot = 0;
            DrawGeometry(uv, t, "Validation overlay", (perTri, mask, fN, uN), MeshTopology.Triangles, ox, oy, sz, batch =>
            {
                for (int f = 0; f < fN && tot < MAX_TRI; f++)
                {
                    var fl = (f < perTri.Length) ? perTri[f] : TransferValidator.TriIssue.None;
                    if (fl == TransferValidator.TriIssue.None) continue;
                    if (mask != TransferValidator.TriIssue.None && (fl & mask) == 0) continue;
                    int a0 = t[f*3], a1 = t[f*3+1], a2 = t[f*3+2];
                    if (!TOk(uv, uN, a0, a1, a2)) continue;
                    Color nc = ValidationOverlayColor(fl, mask);
                    if (nc.a == 0) continue;
                    batch.SetColor(nc);
                    batch.Vertex(uv[a0]); batch.Vertex(uv[a1]); batch.Vertex(uv[a2]);
                    tot++;
                }
            });
        }

        internal static Color ValidationOverlayColor(TransferValidator.TriIssue flags, TransferValidator.TriIssue mask)
            => ValidationOverlayPalette[ValidationOverlayIndex(flags,mask)];

        internal static readonly Color[] ValidationOverlayPalette = { Color.clear, cValZero, cValStretch, cValOverlap, cValOOB, cValTexel, cValInverted };

        internal static int ValidationOverlayIndex(TransferValidator.TriIssue flags, TransferValidator.TriIssue mask)
        {
            if (mask != TransferValidator.TriIssue.None && (flags & mask) == 0) return 0;
            if ((flags & TransferValidator.TriIssue.ZeroArea) != 0) return 1;
            if ((flags & TransferValidator.TriIssue.Stretched) != 0) return 2;
            if ((flags & TransferValidator.TriIssue.Overlap) != 0) return 3;
            if ((flags & TransferValidator.TriIssue.OutOfBounds) != 0) return 4;
            if ((flags & TransferValidator.TriIssue.TexelDensity) != 0) return 5;
            // A mirrored face does no harm to the bake: it is painted only where the user ticked it.
            return (flags & mask & TransferValidator.TriIssue.Inverted) != 0 ? 6 : 0;
        }

        // ════════════════════════════════════════════════════════════
        //  Shell Cache & Color
        // ════════════════════════════════════════════════════════════

        // Cache misses queue work; no topology calculation or wait occurs in OnGUI.
        sealed class PreviewRequest
        {
            public UvToolContext context;
            public Mesh mesh;
            public long key;
            public int channel, generation, contextVersion;
        }

        sealed class PreviewResult
        {
            public PreviewShellData shells;
            public int[] boundaries;
            public HashSet<Vector2Int> tiles;
            public TriangleBvh bvh;
        }

        readonly Queue<PreviewRequest> previewRequests = new Queue<PreviewRequest>();
        readonly Dictionary<(UvToolContext, long), PreviewRequest> queuedPreviews = new Dictionary<(UvToolContext, long), PreviewRequest>();
        Task<PreviewResult> previewTask;
        PreviewRequest activePreview;
        int previewGeneration;
        bool disposed;

        void QueuePreview(UvToolContext ctx, Mesh mesh, int channel)
        {
            if (disposed || !mesh || channel < 0 || channel > 7) return;
            long key = ((long)mesh.SessionId() << 8) ^ (uint)channel;
            if (queuedPreviews.TryGetValue((ctx, key), out var queued) && PreviewRequestIsCurrent(queued.generation, queued.contextVersion, ctx)) return;
            var request = new PreviewRequest { context = ctx, mesh = mesh, key = key,
                channel = channel, generation = previewGeneration, contextVersion = ctx.PreviewCacheVersion };
            queuedPreviews[(ctx, key)] = request;
            previewRequests.Enqueue(request);
        }

        void RemoveQueuedPreview(PreviewRequest request)
        {
            var key = (request.context, request.key);
            if (queuedPreviews.TryGetValue(key, out var queued) && ReferenceEquals(queued, request)) queuedPreviews.Remove(key);
        }

        internal bool PreviewRequestIsCurrent(int generation, int contextVersion, UvToolContext ctx)
            => !disposed && generation == previewGeneration && contextVersion == ctx.PreviewCacheVersion;

        internal void PollPreviewJobs()
        {
            if (disposed) return;
            if (previewTask == null || previewTask.IsCompleted) { TakePreview(); StartPreview(); }
            AnnounceFinished();
        }

        void TakePreview()
        {
            if (previewTask != null) {
                var task = previewTask; var request = activePreview;
                previewTask = null; activePreview = null;
                RemoveQueuedPreview(request);
                if (task.IsFaulted) { UvtLog.Warn("[UV] Preview preparation: " + task.Exception.GetBaseException().Message); }
                else if (!task.IsCanceled && request.mesh && PreviewRequestIsCurrent(request.generation, request.contextVersion, request.context)) {
                    // Already completed: retrieving this result cannot wait for a worker.
                    var result = task.GetAwaiter().GetResult();
                    var ctx = request.context;
                    KeepPreview(ctx, request.mesh, request.key, result);
                    spotOwed = previewsOwed = true;
                }
            }
        }

        void StartPreview()
        {
            // Start at most one job per editor update and one worker per canvas.
            while (previewRequests.Count > 0) {
                var request = previewRequests.Dequeue();
                if (!request.mesh || !PreviewRequestIsCurrent(request.generation, request.contextVersion, request.context)) {
                    RemoveQueuedPreview(request); continue;
                }
                try {
                    // Unity Mesh access stays on the editor thread, outside OnGUI.
                    var mesh = request.mesh;
                    // The arrays a repaint has read already, and built the wire from, are the ones prepared.
                    SyncSnapshotVersion(request.context);
                    var uv = RdUvCached(mesh, request.channel);
                    var triangles = GetTrianglesCached(mesh);
                    var vertices = mesh.vertices;
                    activePreview = request;
                    previewTask = Task.Run(() => PreparePreview(vertices, uv, triangles));
                }
                catch (Exception ex) {
                    RemoveQueuedPreview(request);
                    UvtLog.Warn("[UV] Mesh snapshot: " + ex.Message);
                }
                return;
            }
        }

        static void KeepPreview(UvToolContext ctx, Mesh mesh, long key, PreviewResult result)
        {
            ctx.PreviewShellDataCache[key] = result.shells;
            ctx.UvBoundaryEdgeCache[key] = result.boundaries;
            ctx.OccupiedTilesPerMesh[key] = result.tiles;
            ctx.PreviewBvhCache[mesh.SessionId()] = result.bvh;
        }

        static PreviewResult PreparePreview(Vector3[] vertices, Vector2[] uv, int[] triangles)
        {
            var shells = UvTopology.BuildShellData(uv, triangles);
            var tiles = new HashSet<Vector2Int>();
            UvTopology.OccupiedTiles(uv, tiles, UOk);
            if (shells != null) {
                var colors = new Dictionary<int, int>();
                foreach (var shell in shells.shells) colors[shell.shellId] = shell.shellId;
                shells.colorKeys = colors; shells.positions = vertices;
            }
            return new PreviewResult { shells = shells, tiles = tiles,
                boundaries = UvTopology.UvBoundaryEdgePairs(vertices, uv, triangles),
                bvh = new TriangleBvh(vertices, triangles) };
        }

        public PreviewShellData GetPreviewShellCache(UvToolContext ctx, Mesh mesh, int channel)
        {
            previewContexts.Add(ctx);
            if (mesh == null) return null;
            long key = ((long)mesh.SessionId() << 8) ^ (uint)channel;
            if (ctx.PreviewShellDataCache.TryGetValue(key, out var cached)) return cached;
            QueuePreview(ctx, mesh, channel);
            return null;
        }

        internal TriangleBvh GetPreviewBvh(UvToolContext ctx, Mesh mesh, int channel)
        {
            if (ctx.PreviewBvhCache.TryGetValue(mesh.SessionId(), out var bvh)) return bvh;
            QueuePreview(ctx, mesh, channel);
            return null;
        }

        internal int[] GetPreviewBoundary(UvToolContext ctx, Mesh mesh, int channel)
        {
            long key = ((long)mesh.SessionId() << 8) ^ (uint)channel;
            if (ctx.UvBoundaryEdgeCache.TryGetValue(key, out var cached)) return cached;
            QueuePreview(ctx, mesh, channel);
            return null;
        }

        public HashSet<Vector2Int> GetOccupiedUdimTiles(UvToolContext ctx, List<ValueTuple<Mesh, MeshEntry, int>> draws, int channel)
        {
            var tiles = new HashSet<Vector2Int>();
            foreach (var item in draws) {
                long key = ((long)item.Item1.SessionId() << 8) ^ (uint)channel;
                if (ctx.OccupiedTilesPerMesh.TryGetValue(key, out var cached)) tiles.UnionWith(cached);
                else QueuePreview(ctx, item.Item1, channel);
            }
            return tiles;
        }

        [Obsolete("Nothing in Mesh Lab uses it; it goes in a later version.")]
        public int GetShellColorKey(UvToolContext ctx, UvShell shell, MeshEntry entry)
        {
            var mesh = entry != null ? DisplayMesh(ctx, entry) : null;
            var data = mesh ? GetPreviewShellCache(ctx, mesh, ctx.PreviewUvChannel) : null;
            var keys = data != null ? shellColors.Get(ctx, mesh, data, entry, out _) : null;
            return keys != null && keys.TryGetValue(shell.shellId, out int key) ? key : shell.shellId;
        }

        // The islands of a mesh and the palette keys they take from the source LOD; false while they are prepared, null and
        // true for a mesh with no islands in the channel. What is missing is done within the call as long as it takes no more
        // vertices than atOnce has left, else on workers, which PreviewReady tells of.
        bool TryShellColors(UvToolContext ctx, Mesh mesh, MeshEntry entry, ref int atOnce, out PreviewShellData data, out Dictionary<int, int> keys)
        {
            keys = null;
            long key = ChannelKey(mesh, ctx.PreviewUvChannel);
            if (!ctx.PreviewShellDataCache.TryGetValue(key, out data)) {
                SyncSnapshotVersion(ctx);
                if (!ShellPreviewColors.TakeAtOnce(mesh.vertexCount, ref atOnce)) { QueuePreview(ctx, mesh, ctx.PreviewUvChannel); return false; }
                var prepared = PreparePreview(mesh.vertices, RdUvCached(mesh, ctx.PreviewUvChannel), GetTrianglesCached(mesh));
                KeepPreview(ctx, mesh, key, prepared);
                data = prepared.shells;
            }
            if (data == null) return true;
            keys = shellColors.Get(ctx, mesh, data, entry, out bool ready, ref atOnce);
            return ready;
        }

        /// <summary>Whether <see cref="FaceColorKeys"/> has its answer. What it lacks is set going; <paramref name="atOnce"/>, in
        /// vertices, is what a pass over many meshes has left to do itself.</summary>
        internal bool ShellColorsReady(UvToolContext ctx, Mesh mesh, MeshEntry entry, ref int atOnce)
            => TryShellColors(ctx, mesh, entry, ref atOnce, out _, out _);

        /// <summary>The palette key of each face by its UV island, empty for a mesh with no islands in the channel, null while
        /// they are prepared.</summary>
        internal int[] FaceColorKeys(UvToolContext ctx, Mesh mesh, MeshEntry entry)
        {
            int atOnce = ShellPreviewColors.VerticesAtOnce;
            if (!TryShellColors(ctx, mesh, entry, ref atOnce, out var data, out var keys)) return null;
            if (data == null) return Array.Empty<int>();
            var result = new int[data.triangles.Length / 3];
            foreach (var shell in data.shells) {
                int colorKey = keys != null && keys.TryGetValue(shell.shellId, out int mapped) ? mapped : shell.shellId;
                foreach (int face in shell.faceIndices) result[face] = colorKey;
            }
            return result;
        }

        /// <summary>The UV0 island of each vertex and the islands' descriptors; (null, null) while they are prepared, and
        /// for a mesh with no UV0.</summary>
        [Obsolete("Nothing in Mesh Lab uses it; it goes in a later version.")]
        public (int[] vertToShell, ShellDescriptor[] descs) GetUv0ShellMap(UvToolContext ctx, Mesh mesh)
        {
            var data = GetPreviewShellCache(ctx, mesh, 0);
            if (data == null) return (null, null);
            var islands = new int[data.uvs.Length];
            Array.Fill(islands, -1);
            var descriptors = new ShellDescriptor[data.shells.Count];
            for (int i = 0; i < data.shells.Count; ++i) {
                descriptors[i] = data.shells[i].descriptor;
                foreach (int vertex in data.shells[i].vertexIndices) if (vertex >= 0 && vertex < islands.Length) islands[vertex] = i;
            }
            return (islands, descriptors);
        }

        // ════════════════════════════════════════════════════════════
        //  Shell Picking
        // ════════════════════════════════════════════════════════════

        public bool TryPickUvHit(UvToolContext ctx, Vector2 uv, ref ShellUvHit hit)
        {
            foreach (var entry in FilteredEntries(ctx)) {
                var mesh = DisplayMesh(ctx, entry);
                if (!mesh) continue;
                var data = GetPreviewShellCache(ctx, mesh, ctx.PreviewUvChannel);
                if (data == null) continue;
                if (data.uvBvh == null) { QueuePreview(ctx, mesh, ctx.PreviewUvChannel); continue; }
                var point = uv;
                if (LightmapPlace(ctx, entry, out var transform)) {
                    if (Mathf.Abs(transform.x) < 1e-8f || Mathf.Abs(transform.y) < 1e-8f) continue;
                    point = new Vector2((point.x - transform.z) / transform.x, (point.y - transform.w) / transform.y);
                }
                var nearest = data.uvBvh.FindNearest(point);
                if (nearest.faceIndex < 0 || nearest.distSq > 1e-10f || !data.faceToShell.TryGetValue(nearest.faceIndex, out int shell)) continue;
                hit = new ShellUvHit { meshEntry = entry, shellId = shell, faceIndex = nearest.faceIndex,
                    uvHit = point, barycentric = new Vector3(nearest.u, nearest.v, nearest.w) };
                return true;
            }
            return false;
        }

        /// <summary>Barycentrics of p in the UV triangle abc, true when p is inside (with a small tolerance).</summary>
        [Obsolete("Nothing in Mesh Lab uses it; it goes in a later version.")]
        public static bool TryBarycentric(Vector2 p, Vector2 a, Vector2 b, Vector2 c, out Vector3 bary)
        {
            if (!MeshGeometry.Barycentric(p, a, b, c, out bary)) { bary = default; return false; }
            const float eps = -1e-4f;
            return bary.x >= eps && bary.y >= eps && bary.z >= eps;
        }

        // The entries the canvas draws: those of the isolated mesh group when one is isolated.
        internal List<MeshEntry> FilteredEntries(UvToolContext ctx)
        {
            var ee = Entries(ctx);
            if (EntriesOverride != null || ctx.IsolatedMeshGroup < 0) return ee;
            var keys = ctx.BuildGroupKeys(ctx.PreviewLod);
            if (ctx.IsolatedMeshGroup >= keys.Count) return ee;
            string isoKey = keys[ctx.IsolatedMeshGroup];
            return ee.Where(e => (e.meshGroupKey ?? (e.renderer != null ? e.renderer.name : null)) == isoKey).ToList();
        }

        // ════════════════════════════════════════════════════════════
        //  Background Texture
        // ════════════════════════════════════════════════════════════

        Texture ResolveUvPreviewBackgroundTexture(UvToolContext ctx, List<ValueTuple<Mesh, MeshEntry, int>> draws, LightmapData[] lightmaps = null)
        {
            if (CheckerEnabled) return CheckerColorMode ? null : CheckerTexturePreview.GetCheckerTexture();
            if (CurrentPreviewMode == PreviewMode.Shells3D) return null;
            // Tool-made entries carry their own background (a baked base color).
            foreach (var item in draws)
                if (item.Item2.renderer == null && item.Item2.previewTexture != null) return item.Item2.previewTexture;
            if (CurrentPreviewMode == PreviewMode.Lightmap)
                return LightmapBackground(draws, lightmaps ?? LightmapSettings.lightmaps);
            if (ctx.PreviewUvChannel == 1) return null;
            return MaterialBackground(draws);
        }

        static Texture LightmapBackground(List<ValueTuple<Mesh, MeshEntry, int>> draws, LightmapData[] sceneLightmaps)
        {
            foreach (var item in draws)
            {
                var renderer = item.Item2.renderer;
                if (renderer == null) continue;
                int lmIdx = renderer.lightmapIndex;
                if (lmIdx >= 0 && lmIdx < sceneLightmaps.Length)
                {
                    var lm = sceneLightmaps[lmIdx];
                    if (lm?.lightmapColor != null) return lm.lightmapColor;
                }
            }
            return null;
        }

        static Texture MaterialBackground(List<ValueTuple<Mesh, MeshEntry, int>> draws)
        {
            foreach (var item in draws)
            {
                var renderer = item.Item2.renderer;
                if (renderer == null) continue;
                var mats = renderer.sharedMaterials;
                if (mats == null) continue;
                for (int i = 0; i < mats.Length; i++)
                {
                    var mat = mats[i];
                    if (mat == null || !mat.HasProperty("_MainTex")) continue;
                    var tex = mat.mainTexture;
                    if (tex != null) return tex;
                }
            }
            return null;
        }

        // ════════════════════════════════════════════════════════════
        //  Shell Debug
        // ════════════════════════════════════════════════════════════

        ShellDebugHit BuildHit(UvToolContext ctx, MeshEntry entry, Mesh mesh, UvShell shell, Vector2 uvPoint, int drawIndex)
        {
            int tu = Mathf.FloorToInt(uvPoint.x), tv = Mathf.FloorToInt(uvPoint.y);
            return new ShellDebugHit
            {
                entry = entry, mesh = mesh, shell = shell, shellId = shell.shellId,
                uvChannel = ctx.PreviewUvChannel, hoverUv = uvPoint,
                tileU = tu, tileV = tv, localUv = new Vector2(uvPoint.x - tu, uvPoint.y - tv),
                drawIndex = drawIndex
            };
        }

        public static ShellDebugHit CloneHit(ShellDebugHit src)
        {
            if (src == null) return null;
            return new ShellDebugHit
            {
                entry = src.entry, mesh = src.mesh, shell = src.shell, shellId = src.shellId,
                uvChannel = src.uvChannel, hoverUv = src.hoverUv, tileU = src.tileU, tileV = src.tileV,
                localUv = src.localUv, drawIndex = src.drawIndex
            };
        }

        void DrawShellDebugOverlay(Rect canvasRect)
        {
            var hit = SelectedShellDebug ?? HoveredShellDebug;
            if (hit == null) return;

            var lines = new List<string>();
            bool pinned = SelectedShellDebug != null;
            lines.Add(pinned ? "[Pinned]" : "[Hover]");
            lines.Add($"UV island {hit.shellId}, channel UV{hit.uvChannel}");
            lines.Add($"UV: ({UiNumber.Of(hit.hoverUv.x, "F4")}, {UiNumber.Of(hit.hoverUv.y, "F4")})");
            lines.Add($"Tile: ({hit.tileU}, {hit.tileV})");
            lines.Add($"Local: ({UiNumber.Of(hit.localUv.x, "F4")}, {UiNumber.Of(hit.localUv.y, "F4")})");
            if (hit.shell != null)
            {
                lines.Add("Triangles: " + UiNumber.Count(hit.shell.faceIndices.Count));
                lines.Add("Vertices: " + UiNumber.Count(hit.shell.vertexIndices.Count));
            }
            if (hit.mesh != null) lines.Add($"Mesh: {hit.mesh.name}");
            if (hit.entry?.renderer != null) lines.Add($"Object: {hit.entry.renderer.name}");

            float lineH = 14f, padX = 6f, padY = 4f;
            float maxW = 0f;
            var style = new GUIStyle(EditorStyles.miniLabel) { normal = { textColor = new Color(.85f,.85f,.85f) } };
            var pinnedStyle = new GUIStyle(style) { normal = { textColor = new Color(.4f,.85f,1f) } };
            foreach (var l in lines) { float w = style.CalcSize(new GUIContent(l)).x; if (w > maxW) maxW = w; }
            float panelW = maxW + padX * 2;
            float panelH = lines.Count * lineH + padY * 2;
            var panelRect = new Rect(canvasRect.xMax - panelW - 4, canvasRect.y + 4, panelW, panelH);
            EditorGUI.DrawRect(panelRect, new Color(0f, 0f, 0f, 0.75f));
            for (int i = 0; i < lines.Count; i++)
            {
                var lr = new Rect(panelRect.x + padX, panelRect.y + padY + i * lineH, panelW - padX * 2, lineH);
                GUI.Label(lr, lines[i], i == 0 && pinned ? pinnedStyle : style);
            }
        }
    }
}
