// UvToolContext.cs — Shared state container accessible by all tools.
// Holds LODGroup, mesh entries, pipeline settings, and shared caches.

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEditor;

namespace SashaRX.UnityMeshLab
{
    /// <summary>
    /// Repack atlas resolution selection strategy.
    /// <see cref="Manual"/> uses <see cref="UvToolContext.AtlasResolution"/> directly;
    /// <see cref="AutoFromTexelDensity"/> derives the resolution from total 3D
    /// surface area and <see cref="UvToolContext.LightmapDensity"/>.
    /// </summary>
    public enum ResolutionMode
    {
        Manual,
        AutoFromTexelDensity,
    }

    /// <summary>
    /// Shared state container — one instance per <see cref="UvToolHub"/> window.
    /// Created in <c>OnEnable</c>, populated by <see cref="Refresh"/>.
    /// All tools receive a reference via <see cref="IUvTool.OnActivate"/>.
    /// </summary>
    public class UvToolContext
    {
        MeshAssetOperations assets;
        /// <summary>Saving/export belongs to this window's context, independently of any tab.</summary>
        public MeshAssetOperations Assets => assets ?? (assets = new MeshAssetOperations(this));
        readonly Dictionary<GameObject, List<GameObject>> generatedLods = new Dictionary<GameObject, List<GameObject>>();
        readonly List<GameObject> unboundGeneratedLods = new List<GameObject>();
        internal readonly Dictionary<GameObject, Mesh> GeneratedLodMeshes = new Dictionary<GameObject, Mesh>();
        internal List<GameObject> GeneratedLodObjects
        {
            get
            {
                if (!LodGroup) return unboundGeneratedLods;
                // Rebuilding the LODGroup component keeps the same root and ownership.
                var root = LodGroup.gameObject;
                if (!generatedLods.TryGetValue(root, out var objects))
                {
                    objects = new List<GameObject>();
                    generatedLods.Add(root, objects);
                }
                return objects;
            }
        }

        // ── Selection ──
        public LODGroup LodGroup;
        public int SourceLodIndex;
        public List<MeshEntry> MeshEntries = new List<MeshEntry>();

        /// <summary>Renderer placement in the isolated model, without the scene root's TRS.</summary>
        // A model without a LODGroup shows its meshes in its root's frame, placed as in the scene.
        internal Matrix4x4 PreviewMatrix(Transform source) => PreviewSpace.LocalToRoot(source, PreviewRoot);

        internal Transform PreviewRoot => LodGroup ? LodGroup.transform : StandaloneRoot ? StandaloneRoot.transform : null;

        /// <summary>
        /// Turns the window's canvas to the 3D view, for a tab whose next click is on the model while the UV layout shows.
        /// Set by the window; null where a context has none (batch, tests).
        /// </summary>
        internal Action ShowModelIn3D;

        /// <summary>
        /// Why the model cannot be read again now, in words for a button that is off: work on it is in flight, or a tab
        /// holds work that is in no file yet and would go with the meshes. Null while nothing stands in the way. A button
        /// that changes what the model is made of and then calls <see cref="Refresh"/> (Add LODGroup) takes it as its
        /// <c>blockedBy</c>.
        /// </summary>
        internal string ModelKeptBy => KeepsModel?.Invoke();

        /// <summary>Set by the window, which knows the tabs; null where a context has none (batch, tests).</summary>
        internal Func<string> KeepsModel;

        /// <summary>
        /// The Scene view is held on one level of the shown model, whatever the distance (<see cref="HoldSceneLod"/>).
        /// </summary>
        internal bool SceneLodHeld { get; private set; }

        /// <summary>Holds the Scene view on a level of the shown model; -1 lets it switch by distance again.</summary>
        internal void HoldSceneLod(int level)
        {
            SceneLodHeld = level >= 0 && LodGroup != null;
            if (LodGroup != null) LodGroup.ForceLOD(level);
        }

        /// <summary>
        /// What the tabs hold of the model that no file has yet, in words ("the new lightmap UVs (UV2 Transfer)"), for a
        /// question asked before <paramref name="next"/> takes the model's place: the work of a tab that goes on where the
        /// model goes is no part of it. Null when nothing would be lost.
        /// </summary>
        internal string UnsavedWork(GameObject next = null) => NamesUnsaved?.Invoke(next);

        /// <summary>
        /// The work no file has yet that may go when <paramref name="files"/>, FBX files of the model, are imported again: also
        /// a tab's on another object made of them. For a question on a click: it looks through that object's meshes.
        /// </summary>
        internal string UnsavedIn(IReadOnlyList<string> files) => NamesUnsavedIn?.Invoke(files);

        /// <summary>The user chose <paramref name="next"/> over the work <see cref="UnsavedWork"/> names: the tabs let go of it, and of nothing else.</summary>
        internal void DropUnsavedWork(GameObject next) => DropsUnsaved?.Invoke(next);

        /// <summary>The saved UV2 of FBX files went (<see cref="SavedUv2Removal"/>); true: the model shown is made of them, and was read again.</summary>
        internal Action<bool> SavedUv2Removed;

        // Set by the window, which knows the tabs; null where a context has none (batch, tests).
        internal Func<GameObject, string> NamesUnsaved;
        internal Func<IReadOnlyList<string>, string> NamesUnsavedIn;
        internal Action<GameObject> DropsUnsaved;

        // ── Settings (defaults from Project Settings > Mesh Lab) ──
        public UvTransferPipeline.PipelineSettings PipeSettings;
        public int AtlasResolution;
        public int ShellPaddingPx;
        public int BorderPaddingPx;
        public bool RepackPerMesh;

        /// <summary>
        /// xatlas maxChartSize in pixels. 0 = unbounded — a single huge chart
        /// can force the atlas to grow past the requested resolution and
        /// trigger downscale. Setting this to AtlasResolution (or smaller)
        /// keeps every chart inside the atlas budget.
        /// </summary>
        public int XatlasMaxChartSize = 0;

        /// <summary>
        /// xatlas bilinear — pads charts by 1 extra texel to keep bilinear
        /// sampling from leaking neighbor charts at runtime. Default ON for
        /// lightmap use (Unity samples lightmaps bilinearly).
        /// </summary>
        public bool XatlasBilinear = true;

        /// <summary>
        /// xatlas blockAlign — snap chart placement to 4×4 texel blocks.
        /// Required for compressed (BC1/DXT) lightmaps to avoid color bleed
        /// across block boundaries. Costs some packing efficiency (typically
        /// 3-8%). Default OFF since Unity progressive lightmaps usually run
        /// uncompressed; flip to ON when shipping BC-compressed lightmaps.
        /// </summary>
        public bool XatlasBlockAlign = false;

        /// <summary>
        /// Compression block size in texels. xatlas's blockAlign snaps to 4×4
        /// (BC1/BC3/BC5/BC7/ETC2/DXT*). Set to 5/6/8/10/12 for ASTC variants
        /// — surfaces the intent but the actual post-pack snap to non-4 grids
        /// is a follow-up; at 4 behaviour matches xatlas exactly.
        /// </summary>
        public int XatlasBlockSize = 4;

        /// <summary>
        /// xatlas texelsPerUnit override in texels/UV-unit. 0 = let xatlas
        /// auto-derive from atlas resolution. Manual values are useful when
        /// a project enforces a fixed real-world texel density across all
        /// lightmaps (e.g. 10 texels/m).
        /// </summary>
        public float XatlasTexelsPerUnit = 0f;
        /// <summary>
        /// xatlas brute-force packer — exhaustively searches placements for
        /// each chart instead of using the fast heuristic. Default ON because
        /// the heuristic leaves visible holes when chart sizes vary widely
        /// (which happens whenever NormalizeTexelDensity is on). Cost is
        /// ~1–3 seconds of extra wall-time per repack for typical models;
        /// disable only if iteration speed beats atlas quality on a given
        /// asset.
        /// </summary>
        public bool XatlasBruteForce = true;
        /// <summary>xatlas rotate charts during pack (rotateCharts native option). Default true.</summary>
        public bool XatlasRotateCharts = true;
        /// <summary>xatlas align rotation to axis (rotateChartsToAxis native option). Default true.</summary>
        public bool XatlasRotateChartsToAxis = true;

        /// <summary>
        /// Pre-pack rescale of each shell's UV0 so UV-area is proportional
        /// to 3D surface area. Produces uniform texels-per-world-unit in
        /// the baked lightmap. Default ON for lightmap use; disable only
        /// when preserving a baked-texture UV layout with intentional
        /// non-uniform density.
        /// </summary>
        public bool NormalizeTexelDensity = true;
        public bool CorrectSourceTextureAspect = true;
        public bool CutNarrowUvJunctions;
        /// <summary>Repack: the mirrored halves of a flat surface are unfolded into one island (<see cref="UvMirrorUnfold"/>).</summary>
        public bool UnfoldMirroredUvShells;
        /// <summary>Repack: the pieces a flat surface was cut into for a texture atlas are packed as one island (<see cref="UvMirrorUnfold.Joins.Cut"/>).</summary>
        public bool SewCutUvShells;

        internal bool CaptureNextTransfer;
        /// <summary>
        /// A sweep runs with settings of its own in this context: UV2 Transfer, opened meanwhile, neither loads nor
        /// keeps settings and takes no change of them until it is over.
        /// </summary>
        internal bool SettingsLent;
        internal TransferCaseCapture DiagnosticCapture;

        /// <summary>
        /// Reparameterize shells whose mean Sander L² exceeds
        /// <see cref="StretchThreshold"/>, or whose local triangle anisotropy
        /// exceeds 1.25. Enabled by default. The detached ARAP candidate must
        /// improve the metric without increasing collapsed faces or contacts.
        /// </summary>
        public bool ReparameterizeStretchedShells = true;  // DEFAULT ON

        /// <summary>
        /// Sander L² stretch above which a shell triggers ARAP re-parameterization.
        /// 1.0 = isometric (perfect); 1.5 = mild stretch (typical artist unwrap);
        /// 2.0 = noticeably stretched; 3.0+ = severely distorted. Default 1.5 fires
        /// ARAP only on shells with measurable distortion.
        /// </summary>
        public float StretchThreshold = 1.5f;

        /// <summary>
        /// ARAP iteration count for stretched-shell re-parameterization. Default 50,
        /// matching 3ds Max's Relax-by-polygon-angles convergence behaviour.
        /// </summary>
        public int ArapIterations = 50;

        /// <summary>
        /// The LODs read the LOD0 lightmap (one atlas and scale/offset for the whole
        /// LODGroup), so a face takes the light of the LOD0 surface its UV2 lies on.
        /// Transfer then gives each face of a target shell collapsed to a point or a
        /// line (a rejected shell stays at (0,0)) the UV2 of the LOD0 surface under it,
        /// overlapping other faces there by design. Off by default: a LOD baked into a
        /// lightmap of its own needs those faces apart. Saved in the sidecar.
        /// </summary>
        public bool LodsShareLod0Lightmap;

        /// <summary>
        /// Post-pack density correction. xatlas internally applies per-chart
        /// scaling (sub-pixel anisotropic ceil + per-chart normalization for
        /// extreme aspect ratios) that breaks uniform density. This pass
        /// measures per-shell au2/a3 after xatlas and shrinks over-dense
        /// shells uniformly around their UV2 centroid to match the median.
        /// Shrink-only (never expands) so neighbours can't collide. Brings
        /// density spread on the Carousel test from ~14× down to ~3×.
        /// Default ON — needed to compensate xatlas's per-chart bias.
        /// </summary>
        public bool PostPackDensityCorrection = true;

        /// <summary>
        /// Internal xatlas atlas oversampling factor (1, 2, 4, 8, 16). Default 4.
        /// xatlas's Stage B does ceil(extents)/extents per axis per chart;
        /// running the pack at N× the user resolution makes every shell
        /// N× larger in pixel space, so most non-degenerate shells move
        /// out of the sub-pixel regime where Stage B amplifies them.
        /// Output UVs are normalised to [0,1] via /atlasW, so the
        /// effective user atlas stays at <see cref="AtlasResolution"/>.
        /// Higher values reduce density spread further but raise the
        /// brute-force pack cost (O(N × W × H)). 4× is a good default;
        /// 8-16× for high-resolution lightmaps with many thin shells.
        /// </summary>
        public int InternalOversample = 4;

        /// <summary>
        /// Fraction of [0,1]² atlas the normalized UVs should sum to.
        /// Leaves slack for bin-packing inefficiency so the atlas doesn't
        /// grow past the requested resolution. Default 0.75 (= 25% safety
        /// margin). Lower → safer fit, smaller charts; higher → tighter
        /// pack but risk of atlas overflow + downscale.
        /// </summary>
        public float TargetUvCoverage = 0.75f;

        /// <summary>
        /// Strategy for choosing the repack atlas resolution. Manual uses the
        /// explicit <see cref="AtlasResolution"/> field; AutoFromTexelDensity
        /// derives it from total 3D surface area and <see cref="LightmapDensity"/>.
        /// Defaults to AutoFromTexelDensity — uniform real-world texel density
        /// is the desired outcome for lightmaps in practically every case, and
        /// the fixed-resolution default produces dramatically different texel
        /// density per asset depending on world size.
        /// </summary>
        public ResolutionMode RepackResolutionMode = ResolutionMode.AutoFromTexelDensity;

        /// <summary>
        /// Target lightmap density in texels per meter. Used only when
        /// <see cref="RepackResolutionMode"/> is <see cref="ResolutionMode.AutoFromTexelDensity"/>.
        /// Default 10 texels/m (Project Settings > Mesh Lab) matches a typical Unity progressive lightmap baseline.
        /// </summary>
        public float LightmapDensity = 10f;

        public int IsolatedMeshGroup = -1;

        public UvToolContext()
        {
            var ps = MeshLabProjectSettings.Instance;
            AtlasResolution = ps.atlasResolution;
            LightmapDensity = ps.StartDensity;
            ShellPaddingPx  = ps.shellPaddingPx;
            BorderPaddingPx = ps.borderPaddingPx;
            RepackPerMesh   = ps.repackPerMesh;
            PipeSettings    = new UvTransferPipeline.PipelineSettings
            {
                saveNewMeshAssets = true,
                savePath = ps.savePath
            };
        }
        public string IsolatedMeshGroupKey;

        // ── Canvas state ──
        public int PreviewUvChannel = 1;
        public int PreviewLod;

        // ── Caches (shared across tools) ──
        // All caches are keyed by mesh instance ID or composite key (ID + channel).
        // They become stale when mesh topology changes (weld, symmetry-split,
        // repack, transfer) or when the LODGroup selection changes.
        // ClearAllCaches() is the safe invalidation path after any mesh mutation;
        // Refresh() also clears all caches as part of full re-initialization.
        public readonly FaceToShellCache UvPreviewShellCache = new FaceToShellCache();
        [Obsolete("Nothing in Mesh Lab uses it; it goes in a later version.")]
        public readonly Dictionary<int, SourceMeshData> SrcCache = new Dictionary<int, SourceMeshData>();
        public readonly Dictionary<int, int[]> BoundaryEdgeCache = new Dictionary<int, int[]>();
        internal readonly Dictionary<int, TriangleBvh> PreviewBvhCache = new Dictionary<int, TriangleBvh>();
        internal readonly Dictionary<long, int[]> UvBoundaryEdgeCache = new Dictionary<long, int[]>();
        public readonly Dictionary<long, PreviewShellData> PreviewShellDataCache = new Dictionary<long, PreviewShellData>();
        public readonly Dictionary<long, HashSet<Vector2Int>> OccupiedTilesPerMesh = new Dictionary<long, HashSet<Vector2Int>>();
        public readonly Dictionary<long, int> ShellColorKeyCache = new Dictionary<long, int>();
        public readonly Dictionary<int, (int[] vertToShell, ShellDescriptor[] descs)> Uv0ShellMapCache
            = new Dictionary<int, (int[] vertToShell, ShellDescriptor[] descs)>();

        /// <summary>Lazy-invalidation flag for shell color fill mode. Set true on any cache clear; checked by the canvas fill renderer.</summary>
        internal int PreviewCacheVersion;
        public bool ShellColorKeyCacheDirty = true;
        public bool PostResetColoring;

        // ── Pipeline state ──
        /// <summary>True after successful UV2 repack of the source LOD. Lets Transfer to LODs run and affects <see cref="DMesh"/> selection. Reset on Refresh or ResetWorkingCopies.</summary>
        public bool HasRepack;
        /// <summary>True after successful UV2 transfer to target LODs. There is a new UV2 to save. Reset on Refresh or ResetWorkingCopies.</summary>
        public bool HasTransfer;

        /// <summary>
        /// Source FBX asset path resolved during Refresh. Persists across mesh modifications
        /// (merge, split, weld) so export can always find the target FBX file.
        /// </summary>
        public string SourceFbxPath;

        // ── Events ──
        internal event Action BeforeRefresh;
        public event Action OnMeshEntriesChanged;

        /// <summary>
        /// For an operation that changed the LODGroup and brought <see cref="MeshEntries"/> in
        /// line itself: listeners take the entries as they are, without a Refresh rebuilding them.
        /// </summary>
        internal void NotifyMeshEntriesChanged() => OnMeshEntriesChanged?.Invoke();

        EditTargetChain editTarget;
        GameObject editTargetRoot;

        /// <summary>
        /// The object whose levels <see cref="EditTarget"/> lists in place of the shown model, set by the window for a tab
        /// that chooses among an object's models (<see cref="IUvToolModelPick"/>); null for the shown model.
        /// </summary>
        internal GameObject EditTargetRoot
        {
            get => editTargetRoot;
            set
            {
                if (ReferenceEquals(editTargetRoot, value)) return;
                editTargetRoot = value;
                ForgetEditTarget();
            }
        }

        /// <summary>
        /// The levels of the shown model (its scene object, prefab variants, base prefab, model file):
        /// read once, again after <see cref="ForgetEditTarget"/>; empty while nothing is shown.
        /// The instance's overrides are counted after the frame that asked, an editor tick a kind
        /// (<see cref="EditTargetOverrideCount"/>); <see cref="OnEditTargetCounted"/> then tells the window.
        /// </summary>
        internal EditTargetChain EditTarget
        {
            get
            {
                if (editTarget != null) return editTarget;
                editTarget = EditTargetChain.Resolve(editTargetRoot != null ? editTargetRoot : ShownRoot, false);
                EditTargetOverrideCount.Start(editTarget.Instance, () => OnEditTargetCounted?.Invoke());
                return editTarget;
            }
        }

        /// <summary>
        /// The object the chain read now was read from (the nearest prefab instance root of the shown object, or the
        /// prefab's contents): changes under it may change the chain. Null while none is read, as nothing then is stale.
        /// </summary>
        internal GameObject EditTargetShown => editTarget?.Shown;

        /// <summary>The shown instance's overrides were counted: the Target fold has their number now.</summary>
        internal event Action OnEditTargetCounted;

        /// <summary>The chain is read again when next asked: the selection, its overrides or its prefabs changed.</summary>
        internal void ForgetEditTarget()
        {
            if (editTarget != null) EditTargetOverrideCount.Stop(editTarget.Instance);
            editTarget = null;
        }

        /// <summary>
        /// The shown instance's overrides are counted again, its levels kept: a property of the shown object changed.
        /// A count that failed is not tried again (it would only fail and warn once more), nor one of an instance too
        /// large to count without holding the editor.
        /// </summary>
        internal void RecountEditTargetOverrides()
        {
            var link = editTarget?.Instance;
            if (link == null || !link.PrefabInstance || link.Overrides == EditTargetLink.CountFailed || link.Overrides == EditTargetLink.TooLarge) return;
            EditTargetOverrideCount.Stop(link);
            link.Overrides = EditTargetLink.NotCounted;
            EditTargetOverrideCount.Start(link, () => OnEditTargetCounted?.Invoke());
        }

        /// <summary>The object the context shows: the LODGroup's, the standalone root, or the one standalone renderer's.</summary>
        internal GameObject ShownRoot
        {
            get
            {
                if (LodGroup != null) return LodGroup.gameObject;
                if (!StandaloneMesh) return null;
                if (StandaloneRoot) return StandaloneRoot;
                foreach (var entry in MeshEntries)
                    if (entry?.renderer) return entry.renderer.gameObject;
                return null;
            }
        }
        [Obsolete("Nothing in Mesh Lab uses it; it goes in a later version.")]
        public event Action OnSelectionChanged;

        // ── Helpers ──
        public List<MeshEntry> ForLod(int li) => MeshEntries.Where(e => e.lodIndex == li && e.include).ToList();

        /// <summary>The LOD Group's renderers the preview LOD does not show, as last read (GetLODs copies every level).</summary>
        sealed class PreviewLodOutsiders
        {
            internal readonly HashSet<Renderer> renderers = new HashSet<Renderer>();
            internal LODGroup group;
            internal int lod = -1, version = -1;
        }

        // A holder, not fields of the context: view state that no run reads, so no settings key takes it.
        readonly PreviewLodOutsiders outsidePreviewLod = new PreviewLodOutsiders();

        /// <summary>
        /// Whether the renderer belongs to a level of the LOD Group other than the preview LOD (and not to it): a tab
        /// showing a whole hierarchy in 3D leaves it out, so the LOD row switches its view as it does the Scene's.
        /// False without a LOD Group or for a renderer outside it.
        /// </summary>
        internal bool OutsidePreviewLod(Renderer renderer)
        {
            if (renderer == null || LodGroup == null) return false;
            var cache = outsidePreviewLod;
            if (cache.group != LodGroup || cache.lod != PreviewLod || cache.version != PreviewCacheVersion) {
                cache.group = LodGroup; cache.lod = PreviewLod; cache.version = PreviewCacheVersion;
                cache.renderers.Clear();
                var lods = LodGroup.GetLODs();
                for (int i = 0; i < lods.Length; i++) {
                    if (i == PreviewLod || lods[i].renderers == null) continue;
                    cache.renderers.UnionWith(lods[i].renderers.Where(r => r != null));
                }
                if (PreviewLod >= 0 && PreviewLod < lods.Length && lods[PreviewLod].renderers != null)
                    cache.renderers.ExceptWith(lods[PreviewLod].renderers.Where(r => r != null));
            }
            return cache.renderers.Contains(renderer);
        }
        public int LodCount => LodGroup != null ? LodGroup.GetLODs().Length : StandaloneMesh ? 1 : 0;

        /// <summary>
        /// True when displaying MeshRenderers without a LODGroup: one renderer, or every renderer
        /// under <see cref="StandaloneRoot"/>, all at LOD0.
        /// </summary>
        public bool StandaloneMesh;

        /// <summary>
        /// Strip trailing LOD/COL suffixes to get a stable group key.
        /// </summary>
        public static string ExtractGroupKey(string name) => MeshNaming.GroupKey(name);

        /// <summary>
        /// Cleans up LOD slots: always removes null renderers from within a slot.
        /// When <paramref name="removeEmptySlots"/> is true, also drops slots that
        /// end up with zero renderers. Defaults to false so user-added empty LOD
        /// slots (from "Add LOD Level") survive a context refresh.
        /// </summary>
        public static bool CompactLodArray(LODGroup lodGroup, bool removeEmptySlots = false)
            => LodHierarchy.Compact(lodGroup, removeEmptySlots);

        public void Refresh(LODGroup lodGroup)
        {
            ForgetEditTarget();
            BeforeRefresh?.Invoke();
            SceneEditRegistry.Collect(MeshEntries);
            MeshEntries.Clear();
            HasRepack = HasTransfer = false;
            BoundaryEdgeCache.Clear();
            ++PreviewCacheVersion;
            PreviewBvhCache.Clear();
            UvBoundaryEdgeCache.Clear();
            UvPreviewShellCache.Clear();
            PreviewShellDataCache.Clear();
            OccupiedTilesPerMesh.Clear();
            ShellColorKeyCache.Clear();
            Uv0ShellMapCache.Clear();
            ShellColorKeyCacheDirty = true;

            LodGroup = lodGroup;
            StandaloneMesh = false;
            StandaloneRoot = null;
            StandaloneTakesUv2 = false;
            // No path of the model shown before survives, even when nothing is shown now.
            SourceFbxPath = null;
            if (LodGroup == null) return;

            CompactLodArray(LodGroup);
            var lods = LodGroup.GetLODs();
            for (int li = 0; li < lods.Length; li++)
            {
                if (lods[li].renderers == null) continue;
                foreach (var r in lods[li].renderers)
                {
                    if (r == null) continue;
                    var mf = r.GetComponent<MeshFilter>();
                    if (mf == null || mf.sharedMesh == null) continue;
                    var fbm = mf.sharedMesh;
                    var uv2Check = new List<Vector2>();
                    fbm.GetUVs(1, uv2Check);
                    // A registered edit on the renderer keeps the imported mesh as the entry's file
                    // reference; a pipeline copy an Undo brought back is the working mesh, and the
                    // scene edit it was taken from, if any, stays the baseline.
                    bool known = SceneEditRegistry.TryGetImported(mf, fbm, out var imported, out bool workingCopy, out var baseline);
                    MeshEntries.Add(new MeshEntry
                    {
                        lodIndex = li,
                        renderer = r,
                        meshFilter = mf,
                        originalMesh = fbm,
                        fbxMesh = known ? imported : fbm,
                        sceneEditMesh = !known ? null : workingCopy ? baseline : fbm,
                        hasExistingUv2 = uv2Check.Count > 0,
                        meshGroupKey = ExtractGroupKey(r.name)
                    });
                }
            }

            // Resolve source FBX path for the CURRENT selection.
            // Do not keep a previously valid path here: otherwise standalone/LOD
            // workflows can keep exporting/backing up the last selected FBX.
            {
                SourceFbxPath = null;
                foreach (var e in MeshEntries)
                {
                    if (e.fbxMesh == null) continue;
                    string p = UnityEditor.AssetDatabase.GetAssetPath(e.fbxMesh);
                    if (!string.IsNullOrEmpty(p) && p.EndsWith(".fbx", System.StringComparison.OrdinalIgnoreCase))
                    { SourceFbxPath = p; break; }
                }
                // Fallback: prefab source
                if (string.IsNullOrEmpty(SourceFbxPath))
                {
                    foreach (var r in LodGroup.GetComponentsInChildren<Renderer>(true))
                    {
                        var src = UnityEditor.PrefabUtility.GetCorrespondingObjectFromSource(r);
                        if (src == null) continue;
                        string p = UnityEditor.AssetDatabase.GetAssetPath(src);
                        if (!string.IsNullOrEmpty(p) && p.EndsWith(".fbx", System.StringComparison.OrdinalIgnoreCase))
                        { SourceFbxPath = p; break; }
                    }
                }
            }

            RestoreReverseProvenance();
            OnMeshEntriesChanged?.Invoke();
        }

        /// <summary>
        /// The GameObject whose renderers a standalone context shows, as one model without a
        /// LODGroup (<see cref="RefreshStandaloneHierarchy"/>); null when it shows one renderer.
        /// </summary>
        public GameObject StandaloneRoot { get; private set; }

        /// <summary>
        /// True when the meshes shown without a LODGroup can take a new UV2: always for a root's
        /// renderers, and for a single renderer only under the rules of <see cref="StandaloneRenderers"/>.
        /// A collision mesh, a renderer turned off or one inside a LODGroup can still be looked at alone.
        /// </summary>
        public bool StandaloneTakesUv2 { get; private set; }

        /// <summary>Populate context from a single MeshRenderer without LODGroup.</summary>
        public void RefreshStandalone(MeshRenderer mr)
            => RefreshStandalone(null, mr != null ? new[] { mr } : Array.Empty<MeshRenderer>());

        /// <summary>
        /// Populate context from every renderer under <paramref name="root"/> that is not part of a
        /// LODGroup (<see cref="StandaloneRenderers"/>), all at LOD0: a model without LODs whose
        /// meshes take one new UV2 layout.
        /// </summary>
        public void RefreshStandaloneHierarchy(GameObject root) => RefreshStandalone(root, StandaloneRenderers(root));

        /// <summary>
        /// Rebuild a standalone context from what it shows (after an Undo or a write): the root's
        /// renderers, or its single renderer. False when there is nothing left to show.
        /// </summary>
        public bool RefreshStandalone()
        {
            if (StandaloneRoot) { RefreshStandaloneHierarchy(StandaloneRoot); return StandaloneMesh; }
            MeshRenderer renderer = null;
            foreach (var entry in MeshEntries)
                if (entry?.renderer is MeshRenderer shown && shown) { renderer = shown; break; }
            if (!renderer) return false;
            RefreshStandalone(renderer);
            return StandaloneMesh;
        }

        /// <summary>
        /// Read the shown model again after an edit of its objects: its LODGroup, or without one the
        /// meshes it shows (<see cref="RefreshStandalone()"/>); nothing shown when they are gone.
        /// </summary>
        public void RefreshShown()
        {
            if (LodGroup != null) Refresh(LodGroup);
            else if (StandaloneMesh && !RefreshStandalone()) Refresh(null);
        }

        /// <summary>
        /// Read a model without a LODGroup again when the meshes under its root are no longer the ones
        /// it holds (a mesh added, removed or turned off since it was read). True when it was read again;
        /// a single renderer is left as it is.
        /// </summary>
        public bool RefreshStandaloneIfChanged()
        {
            if (!StandaloneMesh || !StandaloneRoot) return false;
            var now = StandaloneRenderers(StandaloneRoot);
            if (now.Count == MeshEntries.Count && now.TrueForAll(r => MeshEntries.Exists(e => e != null && e.renderer == r)))
                return false;
            RefreshStandalone();
            return true;
        }

        /// <summary>True when this standalone context shows <paramref name="renderer"/>.</summary>
        public bool ShowsStandalone(Renderer renderer)
            => StandaloneMesh && renderer && MeshEntries.Exists(e => e != null && e.renderer == renderer);

        /// <summary>
        /// True when <paramref name="go"/> is the shown model without a LODGroup or anything under its
        /// root (a mesh, a group, a collision node), or the single renderer shown: selecting it keeps
        /// the model and its working meshes, as selecting a LOD keeps its LODGroup.
        /// </summary>
        public bool ShowsStandalone(GameObject go)
        {
            if (!StandaloneMesh || !go) return false;
            if (StandaloneRoot) return go == StandaloneRoot || go.transform.IsChildOf(StandaloneRoot.transform);
            return ShowsStandalone(go.GetComponent<MeshRenderer>());
        }

        /// <summary>
        /// The renderers under <paramref name="root"/> a model without a LODGroup takes a UV2 for:
        /// active, with a mesh, neither a collision object (by its name or a collision node above it) nor
        /// inside a LODGroup (that one's workflow owns it).
        /// </summary>
        internal static List<MeshRenderer> StandaloneRenderers(GameObject root)
        {
            var renderers = new List<MeshRenderer>();
            if (!root) return renderers;
            foreach (var r in root.GetComponentsInChildren<MeshRenderer>(false))
                if (TakesNewUv2(r, root.transform)) renderers.Add(r);
            return renderers;
        }

        // A renderer a model without a LODGroup takes; root bounds the collision nodes looked for above it.
        internal static bool TakesNewUv2(MeshRenderer r, Transform root)
            => r && r.enabled && r.gameObject.activeInHierarchy && IsStandaloneMesh(r, root);

        /// <summary>
        /// Whether a renderer, switched on or not, has a mesh and is neither a collision object nor inside a LODGroup;
        /// <paramref name="root"/> bounds the collision nodes looked for above it.
        /// </summary>
        internal static bool IsStandaloneMesh(MeshRenderer r, Transform root)
        {
            if (UnderCollisionNode(r.transform, root)) return false;
            if (r.GetComponentsInParent<LODGroup>(true).Length > 0) return false;
            var mf = r.GetComponent<MeshFilter>();
            return mf != null && mf.sharedMesh != null && mf.sharedMesh.vertexCount > 0;
        }

        // A collision object by its own name or by a collision node it hangs under ("Door_COL/Hull1").
        internal static bool UnderCollisionNode(Transform node, Transform root)
        {
            for (var t = node; t; t = t.parent)
            {
                if (MeshNaming.IsCollision(t.name)) return true;
                if (t == root) break;
            }
            return false;
        }

        void RefreshStandalone(GameObject root, IReadOnlyList<MeshRenderer> renderers)
        {
            ForgetEditTarget();
            BeforeRefresh?.Invoke();
            SceneEditRegistry.Collect(MeshEntries);
            MeshEntries.Clear();
            HasRepack = HasTransfer = false;
            BoundaryEdgeCache.Clear();
            ++PreviewCacheVersion;
            PreviewBvhCache.Clear();
            UvBoundaryEdgeCache.Clear();
            UvPreviewShellCache.Clear();
            PreviewShellDataCache.Clear();
            OccupiedTilesPerMesh.Clear();
            ShellColorKeyCache.Clear();
            Uv0ShellMapCache.Clear();
            ShellColorKeyCacheDirty = true;

            LodGroup = null;
            StandaloneMesh = false;
            StandaloneRoot = null;
            StandaloneTakesUv2 = false;
            // Do not reuse a previously valid FBX path from another selection, even when nothing is shown now.
            SourceFbxPath = null;

            var uv2Check = new List<Vector2>();
            foreach (var mr in renderers)
            {
                if (mr == null) continue;
                var mf = mr.GetComponent<MeshFilter>();
                if (mf == null || mf.sharedMesh == null) continue;

                var fbm = mf.sharedMesh;
                uv2Check.Clear();
                fbm.GetUVs(1, uv2Check);
                bool known = SceneEditRegistry.TryGetImported(mf, fbm, out var imported, out bool workingCopy, out var baseline);
                MeshEntries.Add(new MeshEntry
                {
                    lodIndex = 0,
                    renderer = mr,
                    meshFilter = mf,
                    originalMesh = fbm,
                    fbxMesh = known ? imported : fbm,
                    sceneEditMesh = !known ? null : workingCopy ? baseline : fbm,
                    hasExistingUv2 = uv2Check.Count > 0,
                    meshGroupKey = ExtractGroupKey(mr.name)
                });
            }
            if (MeshEntries.Count == 0) return;
            StandaloneMesh = true;
            StandaloneRoot = root;
            // A root's renderers are already the ones that take a UV2; a renderer selected alone may not be.
            StandaloneTakesUv2 = root || (renderers.Count == 1 && TakesNewUv2(renderers[0], null));
            PreviewLod = 0;
            SourceLodIndex = 0;

            // Resolve source FBX path for the CURRENT standalone renderers.
            foreach (var e in MeshEntries)
            {
                // The entry's file reference, not the shown mesh: after a scene edit the renderer shows an unsaved clone.
                string p = UnityEditor.AssetDatabase.GetAssetPath(e.fbxMesh);
                if (!string.IsNullOrEmpty(p) && p.EndsWith(".fbx", System.StringComparison.OrdinalIgnoreCase))
                { SourceFbxPath = p; break; }
            }
            // Parts of a split not saved yet: the FBX their node came from.
            for (int i = 0; SourceFbxPath == null && i < MeshEntries.Count; i++)
                SourceFbxPath = MeshSplitRecords.FileOf(MeshEntries[i].fbxMesh);

            RestoreReverseProvenance();
            OnMeshEntriesChanged?.Invoke();
        }

        void RestoreReverseProvenance()
        {
            foreach (var entry in MeshEntries) SidecarStore.RestoreReverseProvenance(entry);
        }

        public void ClearAllCaches()
        {
            BoundaryEdgeCache.Clear();
            ++PreviewCacheVersion;
            PreviewBvhCache.Clear();
            UvBoundaryEdgeCache.Clear();
            UvPreviewShellCache.Clear();
            PreviewShellDataCache.Clear();
            OccupiedTilesPerMesh.Clear();
            ShellColorKeyCache.Clear();
            Uv0ShellMapCache.Clear();
            ShellColorKeyCacheDirty = true;
        }

        /// <summary>Count unique mesh groups for a LOD level.</summary>
        public int MeshGroupCount(int lod)
        {
            var seen = new HashSet<string>();
            foreach (var e in MeshEntries)
                if (e.lodIndex == lod && e.include)
                    seen.Add(e.meshGroupKey ?? e.renderer.name);
            return seen.Count;
        }

        /// <summary>Build ordered list of unique mesh group keys for a LOD.</summary>
        public List<string> BuildGroupKeys(int lod)
        {
            // In the order first met; a set beside the list, since a LOD of hundreds of meshes made List.Contains quadratic
            // on every event the hub draws.
            var keys = new List<string>();
            var seen = new HashSet<string>(System.StringComparer.Ordinal);
            foreach (var e in MeshEntries)
            {
                if (e.lodIndex != lod || !e.include) continue;
                string key = e.meshGroupKey ?? e.renderer.name;
                if (seen.Add(key)) keys.Add(key);
            }
            return keys;
        }

        /// <summary>
        /// Returns the display mesh for a MeshEntry depending on pipeline state.
        /// Priority: repackedMesh for source LOD when viewing UV2, transferredMesh
        /// for target LODs when viewing UV2, otherwise originalMesh.
        /// </summary>
        public Mesh DMesh(MeshEntry e)
        {
            if (PreviewUvChannel == 1 && !string.IsNullOrEmpty(e.reverseTransferJson))
                return e.repackedMesh ?? e.transferredMesh ?? e.originalMesh;
            if (e.lodIndex == SourceLodIndex && e.repackedMesh != null && PreviewUvChannel == 1) return e.repackedMesh;
            if (e.lodIndex != SourceLodIndex && e.transferredMesh != null && PreviewUvChannel == 1) return e.transferredMesh;
            return e.originalMesh;
        }

        [Obsolete("Nothing in Mesh Lab uses it; it goes in a later version.")]
        public void FireSelectionChanged() => OnSelectionChanged?.Invoke();
    }
}
