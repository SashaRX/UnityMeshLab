using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace SashaRX.UnityMeshLab
{
    /// <summary>
    /// The Remesh &amp; Bake stage machine: capture → voxel remesh → simplify → normals &amp; UV
    /// → bake, each stage re-runnable on its own with everything after it cleared.
    /// The work unit is a <see cref="Node"/>; the weld is one node in root space,
    /// keep-hierarchy is one node per renderer in its own space, and every stage runs
    /// the same loop over the list. Owns every Unity object it creates (preview meshes,
    /// result meshes, the base color preview) and destroys them on clear.
    /// </summary>
    internal sealed class RemeshPipeline : IDisposable
    {
        const string LogPrefix = "[Remesh] ";

        // Existing numeric values remain stable for callers and window preferences.
        internal enum Stage { Prepare = -1, Remesh, Simplify, Unwrap, Bake }

        /// <summary>One captured piece of the source and its stage outputs.</summary>
        internal sealed class Node
        {
            public string name;
            // Placement relative to the source root; identity for the weld. The capture
            // space is root × TRS(these), so a sheared renderer matrix folds its residual
            // into the captured geometry instead of being dropped from the saved transform.
            public Vector3 localPosition = Vector3.zero;
            public Quaternion localRotation = Quaternion.identity;
            public Vector3 localScale = Vector3.one;
            internal Matrix4x4 LocalToRoot => Matrix4x4.TRS(localPosition, localRotation, localScale);
            public Matrix4x4 spaceToWorld = Matrix4x4.identity; // captured at remesh time
            public RemeshSource source;
            internal RemeshSource unfilteredSource;
            internal RemeshPlanarCap.Support support;
            internal int[] voxelSyntheticFaces;
            internal RemeshSyntheticFaces.Regions syntheticRegions;
            public RemeshNative.IndexedMesh voxel, simplified;
            internal RemeshNative.IndexedMesh completeSimplified;
            internal int[] completeSyntheticFaces;
            internal TriangleBvh syntheticPickBvh;
            internal int[] syntheticFaces;
            internal bool[] selectedSyntheticFaces;
            // Trim mask: the untrimmed remesh and the class of each of its faces
            // (RemeshTrim.Kept/Back/Rim), for the Remesh stage's preview; null without a trim.
            public RemeshNative.IndexedMesh voxelRaw;
            public byte[] trimClasses;
            // The capture has faces whose material renders both sides: the result
            // material does too.
            public bool twoSided;
            public float simplifyError;
            public RemeshNative.Geometry geometry;
            public Vector4[] tangents;
            // The stages' previews (HideAndDontSave), one per part, so that the 3D view shows them all.
            internal Mesh voxelMesh, simplifiedMesh;
            internal RemeshNative.IndexedMesh simplifiedMeshOf;   // what simplifiedMesh was built from
            public Mesh mesh;      // the unwrapped result (HideAndDontSave), also the Result preview
            public RemeshBaker.Maps maps;
        }

        readonly List<Node> nodes = new List<Node>();
        readonly string[] keys = new string[4];
        string preparationKey;
        CancellationTokenSource cancellation;
        int running;
        bool hierarchy;
        Node previewNode;
        RemeshSource unfilteredRoot;
        bool disposeRequested;   // Dispose() during a run: clear once the run has observed cancellation
        /// <summary>The root the remesh stage captured; the save resolves its output folder from this,
        /// not from whatever is selected at save time. Null until the stage ran.</summary>
        public GameObject CapturedSource { get; private set; }
        internal string CapturedFbxPath { get; private set; }

        /// <summary>The stage the last run stopped at with an error, and its words; null after a run that ended or was cancelled.</summary>
        internal Stage? FailedStage { get; private set; }
        internal string Failure { get; private set; }

        /// <summary>A bake is held that no save wrote: it is in memory only.</summary>
        internal bool Unsaved { get; private set; }
        internal void MarkSaved() { Unsaved = false; }

        // The meshes of the source the last capture could not take, and what its two size limits left out.
        readonly List<RemeshSource.LeftOutMesh> leftOut = new List<RemeshSource.LeftOutMesh>();
        internal IReadOnlyList<RemeshSource.LeftOutMesh> LeftOut => leftOut;
        internal int SourceMeshes { get; private set; }
        internal int DroppedSmall { get; private set; }
        internal int DroppedThin { get; private set; }
        internal int DroppedMeshes { get; private set; }
        /// <summary>Every part was under the size limits, so they were not applied.</summary>
        internal bool LimitsIgnored { get; private set; }
        int materialNotes;

        /// <summary>What the size limits left out: "12 small parts, 3 thin parts"; null when nothing.</summary>
        internal string DroppedWords
        {
            get {
                var words = new List<string>(3);
                if (DroppedSmall > 0) words.Add(Count(DroppedSmall, "small part"));
                if (DroppedThin > 0) words.Add(Count(DroppedThin, "thin part"));
                if (DroppedMeshes > 0) words.Add(Count(DroppedMeshes, "whole mesh", "whole meshes"));
                return words.Count == 0 ? null : string.Join(", ", words);
            }
        }

        internal static string Count(long count, string one, string many = null) => count == 1 ? "1 " + one : $"{UiNumber.Count(count)} {many ?? one + "s"}";

        // The previews of one part: the weld itself, or the part of a hierarchy that is looked at (the largest until
        // another is picked, ShowPart). The shapes of the other parts stand on their nodes.
        Mesh sourceMesh, closureMesh, closureRims, trimMaskMesh, syntheticMaskMesh;
        Matrix4x4 closureSpace = Matrix4x4.identity;
        Texture2D baseColorPreview;

        public IReadOnlyList<Node> Nodes => nodes;
        public bool IsHierarchy => hierarchy;
        public bool IsRunning => Volatile.Read(ref running) != 0;
        public Stage? RunningStage { get; private set; }
        public bool CanCancel => cancellation != null && !cancellation.IsCancellationRequested;
        /// <summary>What the last run made, or where the one at work is; empty before the first: what a run needs stands at its button.</summary>
        public string Status { get; private set; } = "";
        public string ResultName { get; private set; }
        /// <summary>The source root's world scale at capture time; the save carries it.</summary>
        public Vector3 RootScale { get; private set; } = Vector3.one;
        /// <summary>The source root's world rotation at capture time; the save carries it.</summary>
        public Quaternion RootRotation { get; private set; } = Quaternion.identity;
        // Captured child placements belong to the model; scene root TRS belongs
        // only to baking/export. A merged/root node displays with exact identity.
        internal Matrix4x4 PreviewSpaceToWorld => PlaceOf(Primary);
        /// <summary>Where a part stands in the model, for its preview.</summary>
        internal Matrix4x4 PlaceOf(Node node) => hierarchy && node != null
            ? Matrix4x4.TRS(node.localPosition, node.localRotation, node.localScale) : Matrix4x4.identity;
        /// <summary>The place of the closure preview: every part in one mesh, in the space of the part it was built around.</summary>
        internal Matrix4x4 ClosureSpaceToWorld => closureSpace;
        public Action Changed;

        public Node Primary
        {
            get {
                if (previewNode != null) return previewNode;
                Node best = null;
                foreach (var node in nodes)
                    if (best == null || (node.voxel != null && best.voxel != null && node.voxel.TriangleCount > best.voxel.TriangleCount)) best = node;
                return best;
            }
        }

        public Mesh SourceMesh => sourceMesh;
        internal Mesh ClosureMesh => closureMesh;
        internal Mesh ClosureRims => closureRims;
        internal int[] ClosurePatchFaces { get; private set; }
        internal string[] ClosureContourNames { get; private set; }
        internal Vector3[][] ClosureContourEdges { get; private set; }
        internal Color[] ClosureContourColors { get; private set; }
        internal string[] ClosureContourReasons { get; private set; }
        internal string ClosureSummary { get; private set; }
        internal string ClosureSelectionWarning { get; private set; }
        internal string ClosureLoopRanges { get; private set; }
        internal string[] ClosureContourInfo { get; private set; }
        public Mesh VoxelMesh => Primary?.voxelMesh;
        /// <summary>The untrimmed remesh of the primary node with one colour per trim
        /// class (green kept, red back of a sheet, orange rim); null when nothing was trimmed.</summary>
        public Mesh TrimMaskMesh => trimMaskMesh;
        internal Mesh SyntheticMaskMesh => syntheticMaskMesh;
        /// <summary>Any node's capture renders both sides (two-sided materials or the setting).</summary>
        public bool ResultTwoSided => nodes.Exists(n => n.twoSided);
        public Mesh SimplifiedMesh => Primary?.simplifiedMesh;
        public Mesh ResultMesh => Primary?.mesh;
        public RemeshNative.Geometry Geometry => Primary?.geometry;
        public RemeshBaker.Maps Maps => Primary?.maps;
        public Texture2D BaseColorPreview => baseColorPreview;
        public float SourceDiagonal => Primary?.source != null ? Primary.source.diagonal : 0f;
        public RemeshSource Source => Primary?.source;
        internal RemeshSource ProjectionSource(Node node, bool includeFiltered)
        {
            if (!includeFiltered) return node.source;
            if (node.unfilteredSource == null && unfilteredRoot != null) {
                var donor = unfilteredRoot.InSpace(node.LocalToRoot.inverse, node.source.diagonal);
                // Only the primary preview retains a rebased full-root snapshot.
                // Keeping one for every node would multiply memory by node count.
                if (node == Primary) node.unfilteredSource = donor;
                return donor;
            }
            return node.unfilteredSource ?? node.source;
        }
        public bool SourceHasColors => nodes.Exists(n => n.source != null && n.source.hasColors);

        // True only when EVERY node carries the stage's output: a keep-hierarchy run
        // fills the nodes one by one, and a repaint between two nodes must not read a
        // half-finished stage (Summary dereferences every node).
        public bool Has(Stage stage)
        {
            if (nodes.Count == 0) return false;
            foreach (var n in nodes) {
                bool done = stage == Stage.Prepare ? preparationKey != null
                    : stage == Stage.Remesh ? n.voxel != null
                    : stage == Stage.Simplify ? n.simplified != null
                    : stage == Stage.Unwrap ? n.geometry != null
                    : n.maps != null;
                if (!done) return false;
            }
            return true;
        }

        /// <summary>Short stage summary for the UI headers; null before the stage ran.</summary>
        public string Summary(Stage stage)
        {
            if (!Has(stage)) return null;
            long total = 0;
            switch (stage) {
                case Stage.Prepare: return ClosureSummary;
                case Stage.Remesh:
                    foreach (var n in nodes) { total += n.voxel.TriangleCount; }
                    return $"{UiNumber.Count(total)} tris";
                case Stage.Simplify:
                    foreach (var n in nodes) { total += n.simplified.TriangleCount; }
                    return $"{UiNumber.Count(total)} tris";
                case Stage.Unwrap:
                    foreach (var n in nodes) { total += n.geometry.chartCount; }
                    return $"{UiNumber.Count(total)} islands";
                default: return MissedShare > 0 ? Percent(MissedShare) + " of the texture missed" : "done";
            }
        }

        /// <summary>The part of the baked texture that found no original behind it, 0..1.</summary>
        internal double MissedShare => ShareOf(maps => maps.misses);

        /// <summary>The part of a box's or a hull's texture with nothing of the original behind it, filled from beside it, 0..1.</summary>
        internal double EmptyShare => ShareOf(maps => maps.empty);

        double ShareOf(Func<RemeshBaker.Maps, long> count)
        {
            long found = 0, covered = 0;
            foreach (var n in nodes) if (n.maps != null) { found += count(n.maps); covered += n.maps.covered; }
            return covered > 0 ? found / (double)covered : 0;
        }

        /// <summary>A small share in words: "0.4%", never "0%" for something that is there.</summary>
        internal static string Percent(double share) => share > 0 && share < .001 ? "under 0.1%" : (share * 100).ToString(share < .1 ? "0.#" : "0", System.Globalization.CultureInfo.InvariantCulture) + "%";

        /// <summary>The settings that feed each stage, so a change marks it stale.</summary>
        public static string Key(Stage stage, RemeshSettings s, GameObject source)
        {
            switch (stage) {
                case Stage.Prepare: return $"{(source ? source.GetInstanceID() : 0)}|{s.lod0Only}|{s.keepHierarchy}|{s.sourceShape}|{s.shell}|" +
                    $"{s.minPartSize:R}|{s.minRodVoxels:R}|{s.voxelResolution}|{s.hullResolution}|{s.sourceBackfaces}|" +
                    $"cap{RemeshPlanarCap.Revision}|{s.planarCap}|{s.planarCapLoops}|{s.planarCapLocalPlanes}|{s.closureMode}|{s.capPlaneTolerance:R}|{s.bridgeCapFallback}|{PreparationSourceKey(source, s.lod0Only)}";
                case Stage.Remesh: return $"voxel{RemeshNative.VoxelRevision}|{(source ? source.GetInstanceID() : 0)}|{s.voxelResolution}|{s.solve}|{s.shell}|{s.lod0Only}|{s.keepHierarchy}|" +
                    $"{s.sourceShape}|{s.hullResolution}|{s.hullTriangles}|{s.minPartSize:R}|{s.minRodVoxels:R}|{s.voxelResolution}|{s.trimToSource}|{s.sourceBackfaces}|" +
                    $"cap{RemeshPlanarCap.Revision}|{s.planarCap}|{s.planarCapLoops}|{s.planarCapLocalPlanes}|{s.closureMode}|{s.capPlaneTolerance:R}|{s.bridgeCapFallback}";
                case Stage.Simplify: return $"fit{RemeshSurfaceRefine.Revision}|{s.simplify}|{s.targetTriangles}|{s.maximumError}|{s.regularize}|{s.preserveFolds}|{s.pruneSmallParts}";
                case Stage.Unwrap: return $"merge{UvChartMerge.Revision}|{s.hardEdges}|{s.normalCrease}|{s.normalSmoothing}|{s.normalWeighting}|{s.textureResolution}|{s.padding}|{s.chartMaxCost}|" +
                    $"{s.chartNormalDeviation}|{s.chartNormalSeam}|{s.chartStraightness}|{s.chartRoundness}|{s.chartIterations}|" +
                    $"{s.maxChartArea}|{s.maxChartBoundary}|{s.packRotate}|{s.packBlockAlign}|{s.packBruteForce}|{s.reduceUvFragmentation}|{s.mergeCharts}|{s.unwrapper}" +
                    (s.unwrapper == RemeshUnwrapper.Foil ? $"|foil{FoilUnwrap.Revision}|{s.foilStretchLimit:R}|{s.foilPacking}" : "");
                default: return $"{s.bakeMode}|{s.bakeFilteredParts}|{s.projectionDistance}|{s.cageSmoothing:F3}|{s.cageFit}|{s.bakeSamples}|{s.transferVertexColor}|{s.transferVertexAlpha}|{s.vertexColorTint}|{s.proxyDepth:F4}|{s.sourceBackfaces}|{s.bakeSourceAO}|{s.multiplySourceAO}|{s.sourceAO?.Key}|{s.dilationRadius}";
            }
        }

        // The root reference alone cannot identify the snapshot: child placement,
        // mesh assignments and LOD membership can change while that reference stays
        // the same. Hash capture inputs without reading vertex buffers on every GUI
        // repaint; dirty mesh assets and their layout/bounds also invalidate capture.
        static string PreparationSourceKey(GameObject root, bool lod0Only)
        {
            var hash = new Hash128();
            if (!root) return hash.ToString();
            hash.Append(root.name);
            var rootPose = root.transform.localToWorldMatrix;
            hash.Append(ref rootPose);
            foreach (var renderer in RemeshSource.CollectRenderers(root, lod0Only)) {
                hash.Append(renderer.GetInstanceID());
                hash.Append(renderer.name);
                hash.Append(renderer.gameObject.layer);
                var parent = renderer.transform.parent;
                hash.Append(parent ? parent.GetInstanceID() : 0);
                var pose = renderer.localToWorldMatrix;
                hash.Append(ref pose);
                var skin = renderer as SkinnedMeshRenderer;
                var mesh = skin ? skin.sharedMesh : renderer.GetComponent<MeshFilter>().sharedMesh;
                AppendPreparationMesh(ref hash, mesh);
                if (skin) AppendPreparationPose(ref hash, skin);
                foreach (var material in renderer.sharedMaterials)
                    AppendPreparationAsset(ref hash, material);
            }
            return hash.ToString();
        }

        static void AppendPreparationAsset(ref Hash128 hash, Object asset)
        {
            hash.Append(asset ? asset.GetInstanceID() : 0);
            hash.Append(asset ? EditorUtility.GetDirtyCount(asset) : 0);
        }

        static void AppendPreparationMesh(ref Hash128 hash, Mesh mesh)
        {
            AppendPreparationAsset(ref hash, mesh);
            hash.Append(mesh.vertexCount);
            hash.Append(mesh.subMeshCount);
            var bounds = mesh.bounds;
            hash.Append(ref bounds);
            for (int sub = 0; sub < mesh.subMeshCount; ++sub) {
                var descriptor = mesh.GetSubMesh(sub);
                hash.Append(descriptor.indexStart);
                hash.Append(descriptor.indexCount);
                hash.Append(descriptor.baseVertex);
                hash.Append((int)descriptor.topology);
            }
        }

        static void AppendPreparationPose(ref Hash128 hash, SkinnedMeshRenderer skin)
        {
            foreach (var bone in skin.bones) {
                hash.Append(bone ? bone.GetInstanceID() : 0);
                if (!bone) continue;
                var pose = bone.localToWorldMatrix;
                hash.Append(ref pose);
            }
            for (int shape = 0; shape < skin.sharedMesh.blendShapeCount; ++shape)
                hash.Append(skin.GetBlendShapeWeight(shape));
        }

        public bool IsStale(Stage stage, RemeshSettings settings, GameObject source)
            => StageKey(stage) != null && StageKey(stage) != Key(stage, settings, source ? source : CapturedSource);

        string StageKey(Stage stage) => stage == Stage.Prepare ? preparationKey : keys[(int)stage];

        /// <summary>The first stage that must run so `target` is up to date: a missing
        /// output or changed settings. An emptied Source field does not invalidate a
        /// remesh already captured.</summary>
        public Stage FirstStale(Stage target, RemeshSettings settings, GameObject source)
        {
            for (var s = Stage.Prepare; s < target; ++s)
                if (StageKey(s) == null || StageKey(s) != Key(s, settings, source ? source : CapturedSource)) return s;
            return target;
        }

        public void Cancel()
        {
            cancellation?.Cancel();
            Status = "Cancelling after the current phase…";
        }

        /// <summary>Runs stages from..to on a copy of the settings. Returns false when a
        /// run is already in progress. Errors land in Status and the log.</summary>
        public async Task<bool> Run(GameObject source, RemeshSettings live, Stage from, Stage to)
        {
            if (Interlocked.CompareExchange(ref running, 1, 0) != 0) return false;
            cancellation = new CancellationTokenSource();
            var token = cancellation.Token;
            bool locked = false;
            FailedStage = null; Failure = null;
            try {
                live.Validate();
                if (to >= Stage.Remesh) RemeshNative.CheckAvailable();
                if (to >= Stage.Unwrap && live.unwrapper == RemeshUnwrapper.Foil) FoilNative.CheckAvailable();
                var options = JsonUtility.FromJson<RemeshSettings>(JsonUtility.ToJson(live));
                if (from == Stage.Remesh && (!Has(Stage.Prepare) || IsStale(Stage.Prepare, options, source))) from = Stage.Prepare;
                ClearFrom(from);
                EditorApplication.LockReloadAssemblies(); locked = true;
                for (var stage = from; stage <= to; ++stage) {
                    RunningStage = stage; Changed?.Invoke();
                    string key = Key(stage, options, source ? source : CapturedSource);
                    switch (stage) {
                        case Stage.Prepare: await RunPreparation(source, options, token); break;
                        case Stage.Remesh: await RunRemesh(options, token); break;
                        case Stage.Simplify: await RunSimplify(options, token); break;
                        case Stage.Unwrap: await RunUnwrap(options, token); break;
                        default: await RunBake(source, options, token); break;
                    }
                    if (stage == Stage.Prepare) preparationKey = key; else keys[(int)stage] = key;
                    if (stage == Stage.Bake) Unsaved = true;
                }
                return true;
            }
            catch (OperationCanceledException) { Status = "Cancelled. The original model is as it was."; return false; }
            catch (Exception e) {
                FailedStage = RunningStage ?? from; Failure = Status = e.Message;
                UvtLog.Error(LogPrefix + e); return false;
            }
            finally {
                cancellation.Dispose(); cancellation = null;
                if (locked) EditorApplication.UnlockReloadAssemblies();
                // A Dispose() that arrived mid-run waited for this point: the stage code
                // above never sees a cleared node list or a destroyed mesh.
                if (disposeRequested) { disposeRequested = false; ClearFrom(Stage.Prepare); }
                RunningStage = null;
                Interlocked.Exchange(ref running, 0); Changed?.Invoke();
            }
        }

        void Report(string message) { Status = message; Changed?.Invoke(); }

        // ── stages ──

        async Task RunPreparation(GameObject root, RemeshSettings options, CancellationToken token)
        {
            if (!root) throw new InvalidOperationException("Select a model in the Hierarchy first.");
            Report("Reading source geometry and textures…");
            await Task.Yield(); token.ThrowIfCancellationRequested();
            var renderers = RemeshSource.CollectRenderers(root, options.lod0Only);
            if (renderers.Count == 0) throw new InvalidOperationException("The model has no mesh to remesh: every one is switched off, a lower LOD or a collision mesh.");
            hierarchy = options.keepHierarchy;
            ResultName = root.name;
            RootScale = root.transform.lossyScale;
            RootRotation = root.transform.rotation;
            var rootToWorld = root.transform.localToWorldMatrix;
            var captures = new List<Node>(); var skipped = new List<RemeshSource.LeftOutMesh>();
            if (!hierarchy) {
                captures.Add(new Node { name = root.name, spaceToWorld = rootToWorld,
                    source = RemeshSource.Capture(Matrix4x4.identity, renderers, asyncTextures: true, captureRoot: root.transform,
                        leftOut: skipped) });
            }
            else {
                // One node per renderer, each in its own TRS space relative to the root;
                // children are their own nodes, so nothing is captured twice.
                for (int i = 0; i < renderers.Count; ++i) {
                    await Task.Yield();
                    var renderer = renderers[i];
                    token.ThrowIfCancellationRequested();
                    Report($"Reading {renderer.name} ({i + 1}/{renderers.Count})…");
                    // Build the authored relative placement directly. Cancelling
                    // world matrices leaks roundoff into an otherwise identity root.
                    var toRoot = PreviewSpace.LocalToRoot(renderer.transform, root.transform);
                    var node = new Node { name = renderer.name, localPosition = toRoot.GetColumn(3),
                        localRotation = toRoot.rotation, localScale = toRoot.lossyScale };
                    var nodeToRoot = node.LocalToRoot;
                    node.spaceToWorld = rootToWorld * nodeToRoot;
                    node.source = RemeshSource.Capture(nodeToRoot.inverse, new[] { renderer }, required: false, asyncTextures: true, captureRoot: root.transform,
                        leftOut: skipped);
                    if (node.source == null) {
                        if (skipped.Count == 0 || skipped[skipped.Count - 1].renderer != renderer) skipped.Add(new RemeshSource.LeftOutMesh(renderer, "no triangles"));
                        UvtLog.Warn(LogPrefix + renderer.name + ": left out: " + skipped[skipped.Count - 1].reason + ".");
                        continue;
                    }
                    captures.Add(node);
                }
                if (captures.Count == 0) throw new InvalidOperationException("Nothing to remesh. " + RemeshSource.LeftOutWords(skipped, renderers.Count));
            }
            int droppedSmall = 0, droppedThin = 0, droppedMeshes = 0; bool limitsIgnored = false;
            Report("Reading source textures…");
            // Drain submitted GPU reads before cancellation releases the capture.
            // The editor keeps ticking instead of blocking in Texture2D.ReadPixels.
            foreach (var node in captures) await node.source.TextureReadbacks;
            token.ThrowIfCancellationRequested();
            if (hierarchy) {
                // Retain fully removed renderers too, without reading textures twice.
                var parts = captures.ConvertAll(node => (node.source, node.LocalToRoot));
                unfilteredRoot = await Task.Run(() => RemeshSource.Combine(parts, Vector3.up), token);
                token.ThrowIfCancellationRequested();
            }
            var shape = options.sourceShape;
            // Part filter first, whatever the shape: small pieces and rods whose section
            // the voxel grid cannot carry (bolts, pipes, cables, railings) only add voxel
            // noise to a remesh and inflate a proxy's boxes or hull.
            for (int i = captures.Count - 1; i >= 0; --i) {
                var node = captures[i];
                if (!hierarchy) node.unfilteredSource = node.source;
                node.source = node.source.CopyForFiltering();
                int gridResolution = shape == RemeshShape.Hull ? options.hullResolution : options.voxelResolution;
                Report($"Filtering parts of {node.name}…");
                var filtered = await Task.Run(() => {
                    token.ThrowIfCancellationRequested();
                    bool keep = node.source.FilterSmallParts(options.minPartSize, options.minRodVoxels, gridResolution, out int small, out int thin);
                    token.ThrowIfCancellationRequested();
                    return (keep, small, thin);
                }, token);
                if (!filtered.keep) {
                    if (hierarchy) { UvtLog.Warn(LogPrefix + node.name + ": every part is below the size/thickness filter, skipped."); ++droppedMeshes; captures.RemoveAt(i); continue; }
                    limitsIgnored = true;
                    UvtLog.Warn("[Remesh] Every part is below the size/thickness filter; the filter was not applied.");
                }
                droppedSmall += filtered.small; droppedThin += filtered.thin;
            }
            if (captures.Count == 0) throw new InvalidOperationException("Every part is under the size limits, so nothing is left to remesh. Lower 'Skip parts under' and 'Skip rods under (voxels)' in Remesh.");
            // Build every selected closure before publishing this immutable working snapshot.
            // Remaining unselected boundaries are allowed here; solid Remesh checks them later.
            IProgress<string> progress = new Progress<string>(message => {
                if (RunningStage == Stage.Prepare && preparationKey == null && !token.IsCancellationRequested && !disposeRequested) Report(message);
            });
            for (int i = 0; i < captures.Count; ++i) {
                var node = captures[i]; var captured = node.source;
                foreach (var warning in captured.warnings) UvtLog.Warn(LogPrefix + warning);
                node.twoSided = captured.TwoSidedFaces(options.sourceBackfaces) != null;
                Report(options.planarCap ? $"Closing holes of {node.name} ({i + 1}/{captures.Count})…" : $"Preparing {node.name} ({i + 1}/{captures.Count})…");
                await Task.Run(() => {
                    if (options.planarCap && shape != RemeshShape.BoundingBox && (shape == RemeshShape.Hull || !options.shell)) {
                        var capOwners = captured.FaceOwners();
                        try {
                            node.support = RemeshPlanarCap.Prepare(captured.positions, captured.indices, options.planarCapLoops, token, options.planarCapLocalPlanes, options.closureMode, options.capPlaneTolerance, capOwners,
                                (loop, done, total) => progress.Report($"{node.name}: hole {loop} done ({done}/{total})"), continueOnRefusal: true, elementScopedContacts: true,
                                bridgeCapFallback: options.bridgeCapFallback);
                            string closureLabel = options.closureMode == RemeshClosureMode.SurfaceCaps ? "surface Cap " :
                                options.closureMode == RemeshClosureMode.Bridge ? "Bridge " :
                                options.closureMode == RemeshClosureMode.Automatic ? "automatic Cap/Bridge " : "planar Cap ";
                            UvtLog.Info(LogPrefix + node.name + ": " + closureLabel + node.support.Description);
                            if (node.support.selectionWarning != null)
                                UvtLog.Warn(LogPrefix + node.name + ": " + node.support.selectionWarning);
                            foreach (var failure in node.support.loopFailures)
                                UvtLog.Warn(LogPrefix + node.name + $": closure loop {failure.Key} left open: {failure.Value}");
                            foreach (var pair in node.support.bridgePartners)
                                if (pair.Key < pair.Value) UvtLog.Info(LogPrefix + node.name + $": Bridge loops {pair.Key},{pair.Value}: " + node.support.bridgeSearch[pair.Key]);
                            foreach (var fallback in node.support.bridgeCapFallbacks)
                                UvtLog.Info(LogPrefix + node.name + $": loop {fallback.Key}: planar Cap fallback " +
                                    (node.support.loopFailures.ContainsKey(fallback.Key) ? "refused" : "accepted") + "; " + fallback.Value);
                            var contacts = node.support.externalContacts;
                            if (contacts != null && contacts.count > 0)
                                UvtLog.Warn(LogPrefix + node.name + $": Cap/Bridge has {contacts.count} contacts with other source meshes " +
                                    $"(first added face {contacts.firstNewFace}, source face {contacts.firstSourceFace}). Prepared for inspection.");
                            RemeshGeometryDiagnostics.CaptureSupport(captured, node.support, options, node.name);

                        }
                        catch (InvalidOperationException failure) {
                            RemeshGeometryDiagnostics.CaptureFailure(captured.positions, captured.indices, null, null, options,
                                "Cap preparation", node.name, failure.Message, 0, 0, 0, node.support, capOwners);
                            throw;
                        }
                    }
                }, token);
            }
            token.ThrowIfCancellationRequested();
            nodes.AddRange(captures); CapturedSource = root;
            leftOut.AddRange(skipped); SourceMeshes = renderers.Count;
            DroppedSmall = droppedSmall; DroppedThin = droppedThin; DroppedMeshes = droppedMeshes; LimitsIgnored = limitsIgnored;
            // A weld's notes hold a line for each mesh left out; those are told apart, by name.
            materialNotes = hierarchy ? 0 : -skipped.Count;
            foreach (var node in nodes) materialNotes += node.source.warnings.Length;
            CapturedFbxPath = MeshAssetOperations.ResolveModelFbx(root);
            foreach (var node in nodes)
                if (previewNode == null || node.source.indices.Length > previewNode.source.indices.Length) previewNode = node;
            BuildSourcePreview(); BuildClosurePreview();
            ClosureSummary = Count(SourceMeshes - leftOut.Count, "mesh", "meshes") + " read" +
                (DroppedWords is string dropped ? "; " + dropped + " left out" : "") + ". " + HoleWords();
            Report(ClosureSummary);
        }

        async Task RunRemesh(RemeshSettings options, CancellationToken token)
        {
            if (nodes.Count == 0) throw new InvalidOperationException("Prepare the source first.");
            var captures = nodes;
            var shape = options.sourceShape;
            long sourceTriangles = 0, resultTriangles = 0, trimmedFaces = 0, flippedFaces = 0, twoSidedFaces = 0;
            for (int i = 0; i < captures.Count; ++i) {
                var node = captures[i];
                token.ThrowIfCancellationRequested();
                string verb = shape == RemeshShape.LOD0 ? "Remeshing" : shape == RemeshShape.BoundingBox ? "Making boxes of" : "Making a hull of";
                Report(hierarchy ? $"{verb} {node.name} ({i + 1}/{captures.Count})…" : $"{verb} {node.name}…");
                var captured = node.source;
                // The proxy shapes replace the voxelizer: one oriented box per renderer,
                // or a coarse voxel hull; materials and lighting still bake from the
                // captured geometry, projected onto the proxy downstream.
                var twoSidedMask = captured.TwoSidedFaces(options.sourceBackfaces);
                node.twoSided = twoSidedMask != null;
                if (twoSidedMask != null) foreach (bool two in twoSidedMask) if (two) ++twoSidedFaces;
                RemeshTrim.Result trim = null;
                node.voxel = await Task.Run(() => {
                    if (shape == RemeshShape.BoundingBox) return captured.OrientedBoxes();
                    if (node.support != null) {
                        try {
                            var closed = RemeshTopology.ClosedVolumeFaces(node.support.positions, node.support.indices, token);
                            foreach (bool face in closed) {
                                if (!face) {
                                    var remaining = RemeshTopology.Inspect(node.support.positions, node.support.indices, token);
                                    if (remaining.boundary.Count == 0)
                                        throw new InvalidOperationException($"{node.name} has no open hole, but one of its pieces is a flat sheet folded onto itself, with nothing inside. Delete the piece, or turn 'Close holes' off.");
                                    throw new InvalidOperationException($"{node.name} still has open holes: {remaining.boundary.Count} open edges, " +
                                        $"{node.support.closedLoops} of {node.support.loops} holes closed. With 'Close holes' on, every hole has to be closed. " +
                                        (node.support.selectionWarning != null ? "Correct 'Hole numbers': the Holes view lists them." :
                                        node.support.loopFailures.Count > 0 ? "The Holes view shows the ones not closed in red, with the reason; try another 'Method', or turn 'Close holes' off." :
                                            "Tick 'All holes', or turn 'Close holes' off."));
                                }
                            }
                        }
                        catch (InvalidOperationException failure) {
                            RemeshGeometryDiagnostics.CaptureFailure(captured.positions, captured.indices, null, null, options,
                                "Prepared solid input", node.name, failure.Message, 0, 0, 0, node.support, captured.FaceOwners());
                            throw;
                        }
                    }
                    var supportPositions = node.support?.positions ?? captured.positions;
                    var supportIndices = node.support?.indices ?? captured.indices;
                    if (shape == RemeshShape.Hull) return Hull(captured, node.support, options, token, node.name);
                    var voxel = RemeshNative.VoxelizeCaptured(supportPositions, supportIndices, options, token, node.name,
                        captured.positions, captured.indices, node.support, ResolutionField(options));
                    if (!options.trimToSource || voxel == null) {
                        if (voxel != null) RemeshGeometryDiagnostics.Capture(captured, voxel, voxel, options);
                        return voxel;
                    }
                    // The remesh surface sits within a cell of the source; two cells of reach
                    // keep a closed source whole and still find nothing behind an open sheet.
                    Vector3 mn = captured.positions[0], mx = captured.positions[0];
                    foreach (var p in captured.positions) { mn = Vector3.Min(mn, p); mx = Vector3.Max(mx, p); }
                    var extent = mx - mn;
                    float cell = Mathf.Max(extent.x, Mathf.Max(extent.y, extent.z)) / Mathf.Max(1, options.voxelResolution);
                    trim = RemeshTrim.Trim(voxel, supportPositions, supportIndices, cell * 2f, token);
                    node.voxelRaw = voxel; node.trimClasses = trim.classes;
                    RemeshGeometryDiagnostics.Capture(captured, voxel, trim.mesh, options);
                    return trim.mesh;
                }, token);
                if (node.voxel == null || node.voxel.TriangleCount == 0) throw new InvalidOperationException($"The remesh came out empty. Raise {ResolutionField(options)}, or lower the size limits in Remesh.");
                node.voxelSyntheticFaces = await Task.Run(() => RemeshSyntheticFaces.Classify(node.voxel.positions,node.voxel.indices,node.support,token),token);
                if (trim != null) {
                    if (trim.gaveUp) UvtLog.Warn(LogPrefix + (hierarchy ? node.name + ": " : "") + "Trim to original kept under a tenth of the remesh " +
                        "with the original's faces as they are and turned over, so nothing was trimmed. The original's faces point both ways, or the remesh stands " +
                        "more than two voxels from it (raise Voxel resolution).");
                    trimmedFaces += trim.removed; flippedFaces += trim.flipped;
                    if (UvtLog.IsCategoryEnabled(UvtLog.Category.RemeshDiag)) {
                        int back = 0, rim = 0;
                        foreach (byte c in trim.classes) { if (c == RemeshTrim.Back) ++back; else if (c == RemeshTrim.Rim) ++rim; }
                        UvtLog.Info(UvtLog.Category.RemeshDiag, "[" + node.name + "] trim: " + $"{trim.classes.Length:N0} remesh faces, kept {trim.classes.Length - trim.removed:N0}, " +
                            $"back of a sheet {back:N0}, rim/no source {rim:N0}, re-wound {trim.flipped:N0}{(trim.gaveUp ? ", GAVE UP (nothing trimmed)" : "")}; " +
                            $"two-sided source faces {(twoSidedMask == null ? 0 : CountTrue(twoSidedMask)):N0}");
                    }
                }
                sourceTriangles += captured.indices.Length / 3;
                resultTriangles += node.voxel.TriangleCount;
                node.voxelMesh = BuildMesh(node.name + "_Voxel", node.voxel.positions, node.voxel.indices, node.voxel.normals, uv: node.voxel.uv, draftUv: node.voxel.draftUv);
            }
            token.ThrowIfCancellationRequested();
            if (hierarchy) {
                var largestCapture = captures[0];
                foreach (var node in captures)
                    if (node.voxel.TriangleCount > largestCapture.voxel.TriangleCount) largestCapture = node;
                var toPreview = largestCapture.LocalToRoot.inverse;
                largestCapture.unfilteredSource = await Task.Run(() => unfilteredRoot.InSpace(toPreview, largestCapture.source.diagonal), token);
                token.ThrowIfCancellationRequested();
            }
            this.previewNode = null;
            this.previewNode = Primary;
            BuildSourcePreview(); BuildClosurePreview();
            BuildTrimPreview();
            Status = $"Remesh: {PartWords()}{UiNumber.Count(sourceTriangles)} → {UiNumber.Count(resultTriangles)} triangles" +
                (shape == RemeshShape.BoundingBox ? " (" + Count(resultTriangles / 12, "box", "boxes") + ")" : shape == RemeshShape.Hull ? " (rough hull)" : "") +
                (trimmedFaces > 0 ? $"; {UiNumber.Count(trimmedFaces)} with no original surface behind them removed" : "") +
                (flippedFaces > 0 ? $"; {UiNumber.Count(flippedFaces)} turned to face one way" : "") +
                (twoSidedFaces > 0 ? "; the original is two-sided, so the result shows both sides" : "") + "." + NoteWords();
            UvtLog.Info(LogPrefix + Status);
        }

        string PartWords() => hierarchy ? Count(nodes.Count, "part") + ", " : "";

        string NoteWords() => materialNotes > 0 ? " " + Count(materialNotes, "note") + " on meshes and materials: see the Console." : "";

        void BuildTrimPreview()
        {
            if (trimMaskMesh) Object.DestroyImmediate(trimMaskMesh);
            var primary = Primary;
            trimMaskMesh = primary?.trimClasses != null ? BuildTrimMask(ResultName + "_TrimMask", primary.voxelRaw, primary.trimClasses) : null;
        }

        /// <summary>
        /// Looks at another part of a hierarchy: its maps, its UVs, what trimming and closing holes did to it. The shapes
        /// of all the parts are shown whichever is picked.
        /// </summary>
        internal async Task ShowPart(Node node)
        {
            var previous = Primary;
            if (IsRunning || !hierarchy || node == null || node == previous || !nodes.Contains(node)) return;
            if (unfilteredRoot != null && node.unfilteredSource == null) {
                var whole = unfilteredRoot; var toNode = node.LocalToRoot.inverse; float size = node.source.diagonal;
                var donor = await Task.Run(() => whole.InSpace(toNode, size), CancellationToken.None);
                // A run started or the capture was dropped meanwhile: the part is no longer there to look at.
                if (IsRunning || !nodes.Contains(node)) return;
                node.unfilteredSource = donor;
            }
            // Only the part looked at keeps the whole source in its space: one for each would multiply it by the parts.
            if (previous != null) previous.unfilteredSource = null;
            previewNode = node;
            BuildSourcePreview(); BuildTrimPreview();
            if (baseColorPreview) Object.DestroyImmediate(baseColorPreview);
            baseColorPreview = BaseColorOf(node);
            RebuildSyntheticPreview();
        }

        static Texture2D BaseColorOf(Node node) =>
            node?.maps == null ? null : TextureAssets.FromPixels(node.maps.color, node.maps.size, node.maps.size, linear: false);

        void BuildSourcePreview()
        {
            if (sourceMesh) Object.DestroyImmediate(sourceMesh);
            var primary = Primary;
            sourceMesh = BuildMesh(ResultName + "_Source", primary.source.positions, primary.source.indices,
                primary.source.normals, primary.source.hasColors ? primary.source.colors : null, primary.source.uv);
            sourceMesh.tangents = primary.source.tangents;
        }

        // What became of the holes: "5 holes: 4 closed, 1 still open (see the Holes view)." Never a count of open edges
        // while nothing looked for them: it read as a closed model.
        string HoleWords()
        {
            int holes = 0, closed = 0; bool looked = false;
            foreach (var node in nodes) {
                if (node.support == null) continue;
                looked = true; holes += node.support.loops; closed += node.support.closedLoops;
            }
            return HoleWords(looked, holes, closed);
        }

        internal static string HoleWords(bool looked, int holes, int closed)
        {
            if (!looked) return "Holes were not checked.";
            if (holes == 0) return "No holes.";
            return Count(holes, "hole") + ": " + (closed == holes ? "all closed." : $"{UiNumber.Count(closed)} closed, {UiNumber.Count(holes - closed)} still open (see the Holes view).");
        }

        void BuildClosurePreview()
        {
            if (closureMesh) Object.DestroyImmediate(closureMesh);
            if (closureRims) Object.DestroyImmediate(closureRims);
            var positions = new List<Vector3>(); var colors = new List<Color>(); var indices = new List<int>();
            var patchFaces = new List<int>();
            var rims = new List<Vector3>(); var rimIndices = new List<int>();
            var rimColors = new List<Color>();
            var contourNames = new List<string> { "All holes" };
            var contourEdges = new List<Vector3[]>();
            var contourColors = new List<Color>(); var contourReasons = new List<string>();
            var contourInfo = new List<string>();
            var selectionWarnings = new List<string>(); var loopRanges = new List<string>();
            var toPrimary = Primary.LocalToRoot.inverse;
            closureSpace = PlaceOf(Primary);
            foreach (var node in nodes) {
                var support = node.support;
                if (support != null) {
                    loopRanges.Add(node.name + (support.loops == 0 ? ": no holes" : $": 0..{support.loops - 1}"));
                    if (support.selectionWarning != null) selectionWarnings.Add(node.name + ": " + support.selectionWarning);
                }
                var p = support?.positions ?? node.source.positions;
                var ix = support?.indices ?? node.source.indices;
                var matrix = toPrimary * node.LocalToRoot;
                for (int f = 0; f < ix.Length / 3; ++f) {
                    int patch = support?.facePatches == null ? 0 : support.facePatches[f];
                    if (patch != 0) patchFaces.Add(indices.Count / 3);
                    var color = patch == 0 ? new Color(.35f, .4f, .45f) :
                        patch % 2 == 1 ? ViewportHighlight.Cap : ViewportHighlight.Closure;
                    for (int k = 0; k < 3; ++k) {
                        indices.Add(positions.Count); positions.Add(matrix.MultiplyPoint3x4(p[ix[f * 3 + k]])); colors.Add(color);
                    }
                }
                if (support?.boundaryLoops == null) continue;
                for (int loopId = 0; loopId < support.boundaryLoops.Length; ++loopId) {
                    var loop = support.boundaryLoops[loopId]; var pairs = new Vector3[loop.Length * 2];
                    bool refused = support.loopFailures.TryGetValue(loopId, out string reason);
                    bool bridged = support.bridgePartners.TryGetValue(loopId,out int partner);
                    bool fallback = support.bridgeCapFallbacks.TryGetValue(loopId, out string bridgeFailure);
                    contourInfo.Add(bridged ? $"Holes {loopId} and {partner} joined: " + support.bridgeSearch[loopId] :
                        fallback ? "Given a lid of its own, since joining failed: " + bridgeFailure : null);
                    var rimColor = refused ? ViewportHighlight.Refused : ViewportHighlight.Hole;
                    for (int k = 0; k < loop.Length; ++k) {
                        pairs[k * 2] = matrix.MultiplyPoint3x4(p[loop[k]]);
                        pairs[k * 2 + 1] = matrix.MultiplyPoint3x4(p[loop[(k + 1) % loop.Length]]);
                        rimIndices.Add(rims.Count); rims.Add(pairs[k * 2]);
                        rimIndices.Add(rims.Count); rims.Add(pairs[k * 2 + 1]);
                        rimColors.Add(rimColor); rimColors.Add(rimColor);
                    }
                    string state = refused ? ", not closed" : bridged ? $", joined to hole {partner}" : fallback ? ", lid of its own" : "";
                    contourNames.Add($"{node.name} / hole {loopId} ({loop.Length} edges){state}"); contourEdges.Add(pairs);
                    contourColors.Add(rimColor); contourReasons.Add(reason);
                }
            }
            closureMesh = BuildMesh(ResultName + "_Closure", positions.ToArray(), indices.ToArray(), null, colors.ToArray());
            ClosurePatchFaces = patchFaces.ToArray();
            closureRims = new Mesh { name = ResultName + "_ClosureRims", hideFlags = HideFlags.HideAndDontSave,
                indexFormat = rims.Count > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16 };
            closureRims.SetVertices(rims); closureRims.SetIndices(rimIndices, MeshTopology.Lines, 0); closureRims.RecalculateBounds();
            closureRims.SetColors(rimColors);
            ClosureContourNames = contourNames.ToArray(); ClosureContourEdges = contourEdges.ToArray();
            ClosureContourColors = contourColors.ToArray(); ClosureContourReasons = contourReasons.ToArray();
            ClosureContourInfo = contourInfo.ToArray();
            ClosureSelectionWarning = selectionWarnings.Count == 0 ? null : string.Join("\n", selectionWarnings);
            ClosureLoopRanges = loopRanges.Count == 0 ? null : string.Join("; ", loopRanges);
        }

        static int CountTrue(bool[] mask)
        {
            int n = 0;
            foreach (bool b in mask) { if (b) ++n; }
            return n;
        }

        // The untrimmed remesh with one flat colour per face class, so the 3D view can
        // show what the trim removed and why before the simplifier touches it.
        static Mesh BuildTrimMask(string name, RemeshNative.IndexedMesh raw, byte[] classes)
        {
            int faces = classes.Length;
            var positions = new Vector3[faces * 3]; var colors = new Color[faces * 3]; var indices = new int[faces * 3];
            var kept = new Color(0.45f, 0.8f, 0.45f); var back = new Color(0.9f, 0.25f, 0.25f); var rim = new Color(1f, 0.6f, 0.15f);
            for (int f = 0; f < faces; ++f) {
                var color = classes[f] == RemeshTrim.Kept ? kept : classes[f] == RemeshTrim.Back ? back : rim;
                for (int k = 0; k < 3; ++k) {
                    positions[f * 3 + k] = raw.positions[raw.indices[f * 3 + k]];
                    colors[f * 3 + k] = color; indices[f * 3 + k] = f * 3 + k;
                }
            }
            return BuildMesh(name, positions, indices, null, colors);
        }

        // The Hull shape: a coarse voxelization without surface fitting (blocky by
        // design), then a strongly regularized simplification down to a small budget
        // with small-part pruning, so the result is a chunky silhouette that keeps L/T
        // footprints, courtyards and roof steps.
        static RemeshNative.IndexedMesh Hull(RemeshSource captured, RemeshPlanarCap.Support support, RemeshSettings options, CancellationToken token, string node)
        {
            var coarse = JsonUtility.FromJson<RemeshSettings>(JsonUtility.ToJson(options));
            coarse.voxelResolution = options.hullResolution; coarse.solve = false; coarse.shell = false;
            var voxel = RemeshNative.VoxelizeCaptured(support?.positions ?? captured.positions, support?.indices ?? captured.indices,
                coarse, token, node, captured.positions, captured.indices, support, ResolutionField(options));
            coarse.targetTriangles = options.hullTriangles; coarse.maximumError = 0.5f;
            coarse.regularize = RemeshRegularize.Strong; coarse.preserveFolds = false; coarse.pruneSmallParts = true;
            return RemeshNative.Simplify(voxel, coarse, token, out _);
        }

        // The field that sets how fine the new surface is, by its name on the screen.
        internal static string ResolutionField(RemeshSettings options) => options.sourceShape == RemeshShape.Hull ? "'Hull resolution'" : "'Voxel resolution'";

        async Task RunSimplify(RemeshSettings options, CancellationToken token)
        {
            if (!Has(Stage.Remesh)) throw new InvalidOperationException("Run the remesh stage first.");
            long before = 0, after = 0;
            for (int i = 0; i < nodes.Count; ++i) {
                var node = nodes[i];
                token.ThrowIfCancellationRequested();
                Report(hierarchy ? $"Simplifying {node.name} ({i + 1}/{nodes.Count})…" : "Simplifying…");
                if (options.simplify) {
                    float error = 0;
                    var input = node.voxel;
                    try {
                        node.simplified = await Task.Run(() => {
                            bool fit = options.solve && !options.shell && options.sourceShape == RemeshShape.LOD0;
                            return fit ? RemeshSurfaceRefine.Simplify(input, node.support?.positions ?? node.source.positions,
                                node.support?.indices ?? node.source.indices, options, token, out error)
                                : RemeshNative.Simplify(input, options, token, out error);
                        }, token);
                    }
                    catch (InvalidOperationException failure) {
                        uint flags = (options.solve ? 1u : 0u) | (options.shell ? 2u : 0u);
                        int resolution = options.sourceShape == RemeshShape.Hull ? options.hullResolution : options.voxelResolution;
                        RemeshGeometryDiagnostics.CaptureFailure(node.source.positions, node.source.indices,
                            node.voxelRaw, input, options, "Simplify", node.name, failure.Message, resolution, flags, flags, node.support);
                        throw;
                    }
                    node.simplifyError = error;
                    UvtLog.Info(UvtLog.Category.RemeshDiag, FormattableString.Invariant(
                        $"[{node.name}] Simplify: {input.TriangleCount} -> {node.simplified.TriangleCount} triangles; source={node.source.indices.Length / 3}; stopAt={options.targetTriangles}, maximumError={options.maximumError:G6}, achievedCollapseError={error:G6}."));
                }
                else { node.simplified = node.voxel; node.simplifyError = 0; }
                node.completeSimplified = node.simplified;
                node.syntheticFaces = await Task.Run(() => RemeshSyntheticFaces.Project(node.simplified.positions,
                    node.simplified.indices,node.voxel.positions,node.voxel.indices,node.voxelSyntheticFaces,token),token);
                node.selectedSyntheticFaces = node.syntheticFaces != null ? new bool[node.simplified.TriangleCount] : null;
                node.completeSyntheticFaces = node.syntheticFaces;
                node.syntheticRegions = node.syntheticFaces != null ? await Task.Run(() => RemeshSyntheticFaces.Group(node.simplified,node.syntheticFaces,node.spaceToWorld),token) : null;
                if (node.syntheticRegions != null) UvtLog.Info(UvtLog.Category.RemeshDiag,
                    $"[{node.name}] Closure mask projected from remesh: {node.syntheticRegions.faces.Count} connected regions; areas measured in square metres of the scene. Mixed regions require manual inspection.");
                node.syntheticPickBvh = node.syntheticFaces != null ? await Task.Run(() => new TriangleBvh(node.simplified.positions, node.simplified.indices), token) : null;
                before += node.voxel.TriangleCount; after += node.simplified.TriangleCount;
                BuildSimplifiedPreview(node);
            }
            token.ThrowIfCancellationRequested();
            RebuildSyntheticPreview();
            Status = $"Simplify: {PartWords()}{UiNumber.Count(before)} → {UiNumber.Count(after)} triangles.";
        }

        public float SimplifyError => Primary?.simplifyError ?? 0f;

        internal void RebuildSyntheticPreview()
        {
            if (syntheticMaskMesh) Object.DestroyImmediate(syntheticMaskMesh);
            syntheticMaskMesh = Primary?.syntheticFaces != null ? RemeshSyntheticFaces.Preview(ResultName + "_SyntheticFaces",
                Primary.simplified, Primary.syntheticFaces, Primary.selectedSyntheticFaces) : null;
            Changed?.Invoke();
        }

        internal void RemoveSelectedSyntheticFaces()
        {
            if (IsRunning || !Has(Stage.Simplify)) return;
            if (!nodes.Exists(node => node.selectedSyntheticFaces != null && Array.Exists(node.selectedSyntheticFaces, value => value))) return;
            // Validate every node before replacing any stage output.
            var replacements = new List<RemeshNative.IndexedMesh>();
            foreach (var node in nodes) {
                if (node.selectedSyntheticFaces != null) {
                    for (int f = 0; f < node.selectedSyntheticFaces.Length; ++f) {
                        if (node.selectedSyntheticFaces[f] && node.syntheticFaces[f] == 0)
                            throw new InvalidOperationException("Only lids can be removed here, not the model's own surface.");
                    }
                }
                replacements.Add(node.selectedSyntheticFaces != null && Array.Exists(node.selectedSyntheticFaces, value => value)
                    ? RemeshSyntheticFaces.Remove(node.simplified, node.selectedSyntheticFaces) : node.simplified);
            }
            ClearFrom(Stage.Unwrap);
            for (int i = 0; i < nodes.Count; ++i) {
                var node = nodes[i]; var previous = node.simplified;
                node.simplified = replacements[i];
                if (ReferenceEquals(previous, node.simplified)) continue;
                var kept = new List<int>();
                for (int f = 0; f < node.syntheticFaces.Length; ++f) if (!node.selectedSyntheticFaces[f]) kept.Add(node.syntheticFaces[f]);
                node.syntheticFaces = kept.ToArray(); node.selectedSyntheticFaces = new bool[kept.Count];
                node.syntheticPickBvh = null;
                node.syntheticRegions = RemeshSyntheticFaces.Group(node.simplified,node.syntheticFaces,node.spaceToWorld);
            }
            Status = "The picked lids are removed. Run Unwrap and Bake again. They can be put back until Simplify runs again.";
            RebuildSimplifiedPreview();
        }

        internal void RestoreSyntheticFaces()
        {
            if (IsRunning || !Has(Stage.Simplify)) return;
            ClearFrom(Stage.Unwrap);
            foreach (var node in nodes) {
                node.simplified = node.completeSimplified;
                node.syntheticFaces = node.completeSyntheticFaces;
                node.syntheticPickBvh = null;
                node.selectedSyntheticFaces = node.syntheticFaces != null ? new bool[node.syntheticFaces.Length] : null;
                node.syntheticRegions = node.syntheticFaces != null ? RemeshSyntheticFaces.Group(node.simplified,node.syntheticFaces,node.spaceToWorld) : null;
            }
            Status = "The lids are back. Run Unwrap and Bake again."; RebuildSimplifiedPreview();
        }

        void RebuildSimplifiedPreview()
        {
            foreach (var node in nodes) BuildSimplifiedPreview(node);
            RebuildSyntheticPreview();
        }

        static void BuildSimplifiedPreview(Node node)
        {
            if (node.simplifiedMesh && ReferenceEquals(node.simplifiedMeshOf, node.simplified)) return;
            if (node.simplifiedMesh) Object.DestroyImmediate(node.simplifiedMesh);
            node.simplifiedMesh = BuildMesh(node.name + "_Simplified", node.simplified.positions, node.simplified.indices,
                node.simplified.normals, uv: node.simplified.uv, draftUv: node.simplified.draftUv);
            node.simplifiedMeshOf = node.simplified;
        }

        async Task RunUnwrap(RemeshSettings options, CancellationToken token)
        {
            if (!Has(Stage.Simplify)) throw new InvalidOperationException("Run the simplify stage first.");
            long charts = 0, vertices = 0, originalCharts = 0, smallCharts = 0, originalSmallCharts = 0;
            for (int i = 0; i < nodes.Count; ++i) {
                var node = nodes[i];
                token.ThrowIfCancellationRequested();
                Report(hierarchy ? $"Unwrapping {node.name} ({i + 1}/{nodes.Count})…" : "Unwrapping…");
                var input = node.simplified;
                var work = Task.Run(() => RemeshNative.Unwrap(input, options, token), token);
                // foil has no cancel of its own: past UiJob.CancelSeconds after Cancel the run stops waiting for it.
                if (options.unwrapper == RemeshUnwrapper.Foil) {
                    string phase = hierarchy ? "Unwrap (foil) on " + node.name : "Unwrap (foil)";
                    node.geometry = await UntilCancelled(work, token, phase);
                } else {
                    node.geometry = await work;
                }
                if (node.mesh) Object.DestroyImmediate(node.mesh);
                node.mesh = BuildResultMesh(node.name + "_LOD0", node.geometry, out node.tangents);
                charts += node.geometry.chartCount; vertices += node.geometry.positions.Length;
                originalCharts += node.geometry.originalChartCount;
                smallCharts += node.geometry.smallChartCount; originalSmallCharts += node.geometry.originalSmallChartCount;
            }
            token.ThrowIfCancellationRequested();
            Status = "Unwrap: " + PartWords() +
                (charts < originalCharts ? $"{UiNumber.Count(originalCharts)} → {UiNumber.Count(charts)} UV islands" : $"{UiNumber.Count(charts)} UV islands") +
                (smallCharts < originalSmallCharts ? $", tiny ones (8 triangles or fewer) {UiNumber.Count(originalSmallCharts)} → {UiNumber.Count(smallCharts)}" : $", {UiNumber.Count(smallCharts)} of them tiny (8 triangles or fewer)") +
                $", {UiNumber.Count(vertices)} vertices.";
        }

        // The worker's result, or, once Cancel was pressed, OperationCanceledException: a worker that has not
        // ended within UiJob.CancelSeconds is left behind (it ends on its own, nothing of it is used, and scripts
        // reload once it has), and one that ends within them is not used either. Main thread (LeaveBehind is).
        static async Task<T> UntilCancelled<T>(Task<T> work, CancellationToken token, string phase)
        {
            var cancelled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using (token.Register(() => cancelled.TrySetResult(true))) {
                // A result that ends just as Cancel is pressed, before the callback above has run, is not used either.
                if (await Task.WhenAny(work, cancelled.Task) == work && !token.IsCancellationRequested) return await work;
            }
            if (await Task.WhenAny(work, Task.Delay(TimeSpan.FromSeconds(UiJob.CancelSeconds), CancellationToken.None)) != work) {
                UiJob.LeaveBehind("Remesh & Bake", phase, work, new CancellationTokenSource());
                throw new OperationCanceledException(token);
            }
            // Ended within the grace period, but after Cancel: its result is not used either (its fault observed).
            if (work.IsFaulted) _ = work.Exception;
            throw new OperationCanceledException(token);
        }

        async Task RunBake(GameObject root, RemeshSettings options, CancellationToken token)
        {
            if (!Has(Stage.Unwrap)) throw new InvalidOperationException("Run the UV stage first.");
            // The beauty environment reads scene state (lights, probes, view), so it is
            // captured once on the main thread before the workers start and re-based
            // into each node's capture space.
            RemeshBeauty beauty = null;
            if (options.bakeMode == RemeshBakeMode.Beauty) {
                Report("Capturing scene lighting…");
                if (!root) throw new InvalidOperationException("The original model is no longer in the scene, and a lit bake reads the light around it. Select it again and run all stages.");
                beauty = new RemeshBeauty(root, SourceDiagonal);
                if (!string.IsNullOrEmpty(beauty.occluderSummary)) UvtLog.Info("[Remesh] Beauty shadows also test " + beauty.occluderSummary + ".");
            }
            long sourceTriangles = 0, targetTriangles = 0, misses = 0, covered = 0, empty = 0, partialMisses = 0;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 0; i < nodes.Count; ++i) {
                var node = nodes[i];
                token.ThrowIfCancellationRequested();
                Report(hierarchy ? $"Baking {node.name} ({i + 1}/{nodes.Count})…"
                    : beauty != null ? "Baking the lit look of the original…" : "Baking the original's materials…");
                var nodeBeauty = beauty?.ForSpace(node.spaceToWorld, node.source.diagonal);
                var source = options.bakeFilteredParts
                    ? await Task.Run(() => ProjectionSource(node, true), token) : node.source;
                var target = node.geometry; var frame = node.tangents;
                // The lightmap regions this node's faces use are read now, on the main
                // thread, and dropped again after the bake — they are float readbacks
                // and only Beauty needs them.
                if (nodeBeauty != null) { Report($"Reading lightmaps for {node.name}…"); source.ReadLightmaps(); }
                try {
                    // GPU: the band loop is driven from here (main thread) so the compute
                    // dispatches are legal; CPU: the whole bake on a worker.
                    node.maps = options.gpuProjection && GpuBvh.Supported
                        ? await RemeshBaker.BakeAsync(source, target, frame, options, token, nodeBeauty, RemeshBaker.CreateGpu, support: node.support)
                        : await Task.Run(() => RemeshBaker.Bake(source, target, frame, options, token, nodeBeauty, node.support), token);
                }
                finally { source.ReleaseLightmaps(); }
                // A re-bake without the transfer must not keep the previous colors.
                VertexChannels.SetColors(node.mesh, node.maps.vertexColors);
                sourceTriangles += source.indices.Length / 3; targetTriangles += target.indices.Length / 3;
                misses += node.maps.misses; covered += node.maps.covered; empty += node.maps.empty;
                partialMisses += node.maps.partialMisses;
                LogDiagnostics(node, source, options.sourceShape);
                if (node.support?.addedFaces > 0) UvtLog.Info(LogPrefix + node.name + $": Cap-associated bake texels {node.maps.capCovered}, " +
                    $"missed {node.maps.capMisses}, partially projected {node.maps.capPartialMisses}. Original donors only; nearest-support face classification.");
            }
            token.ThrowIfCancellationRequested();
            baseColorPreview = BaseColorOf(Primary);
            Status = $"Bake: {PartWords()}{UiNumber.Count(sourceTriangles)} → {UiNumber.Count(targetTriangles)} triangles in {UiNumber.Of(clock.Elapsed.TotalSeconds, "0.0")} s. " +
                FoundWords(covered, misses, partialMisses, empty) + NoteWords();
            UvtLog.Info(LogPrefix + Status + (Primary.maps.gpu ? " Rays on the GPU." : " Rays on the CPU."));
        }

        /// <summary>How much of the texture found the original, in the words of the status line; what to change stands in the tab.</summary>
        internal static string FoundWords(long covered, long misses, long partialMisses, long empty)
        {
            string words = misses > 0 ? $"{Percent(misses / (double)Math.Max(1, covered))} of the texture found no original (magenta)." :
                empty > 0 ? $"{Percent(empty / (double)Math.Max(1, covered))} of the texture has nothing of the original behind it and takes the colour beside it." :
                "The whole texture found its original.";
            return partialMisses > 0 ? words + $" {UiNumber.Count(partialMisses)} pixels at edges found it in part." : words;
        }

        // Bake health (RemeshDiag log category): BakeHealth judges the counters the bake
        // collected and the source/target scale; the pipeline only hands it the node.
        static void LogDiagnostics(Node node, RemeshSource source, RemeshShape shape)
        {
            BakeHealth.Log(BakeHealth.Build(node.name, node.maps, source.diagonal, source.indices.Length / 3,
                node.geometry.positions, node.geometry.indices.Length / 3, shape));
        }

        // ── meshes ──

        // Builds the result Mesh from unwrapped geometry. The tangent frame comes from
        // meshoptimizer over the final UV layout (MikkT-compatible, the same basis the
        // bake encodes against); Unity's recalculation is only a fallback if the native
        // tangents are missing.
        internal static Mesh BuildResultMesh(string name, RemeshNative.Geometry unwrapped, out Vector4[] tangents)
        {
            var pipeline = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline;
            bool urp = pipeline && pipeline.GetType().Name.Contains("Universal");
            unwrapped.normalFrameMode = urp ? RemeshNormalFrame.Mode.Urp : RemeshNormalFrame.Mode.BuiltIn;
            var mesh = new Mesh { name = name, indexFormat = IndexFormat.UInt32, hideFlags = HideFlags.HideAndDontSave };
            bool missingUv = unwrapped.uv == null || unwrapped.uv.Length != unwrapped.positions.Length;
            mesh.vertices = unwrapped.positions; mesh.normals = unwrapped.normals;
            mesh.uv = unwrapped.uv; mesh.triangles = unwrapped.indices;
            MeshGeometry.EnsureMeshChannels(mesh);
            if (missingUv) { unwrapped.uv = mesh.uv; unwrapped.draftUv = true; }
            MeshUvState.SetDraft(mesh, unwrapped.draftUv);
            mesh.RecalculateBounds();
            bool anyTangent = false;
            if (unwrapped.tangents != null)
                for (int i = 0; i < unwrapped.tangents.Length && !anyTangent; ++i)
                    anyTangent = unwrapped.tangents[i].sqrMagnitude > 1e-12f;
            if (anyTangent) mesh.tangents = unwrapped.tangents;
            else {
                mesh.RecalculateTangents();
                UvtLog.Warn("[Remesh] Native tangents missing; fell back to Unity's recalculation. " + NativeLibraryWords.Update);
            }
            tangents = mesh.tangents;
            return mesh;
        }

        internal static Mesh BuildMesh(string name, Vector3[] positions, int[] indices, Vector3[] normals = null, Color[] colors = null, Vector2[] uv = null, bool draftUv = false)
        {
            var mesh = new Mesh { name = name, indexFormat = IndexFormat.UInt32, hideFlags = HideFlags.HideAndDontSave };
            mesh.vertices = positions; mesh.triangles = indices;
            mesh.normals = MeshGeometry.NormalsOrFallback(positions, indices, normals);
            if (uv == null || uv.Length != positions.Length) MeshUvState.SetGeneratedUv(mesh, MeshGeometry.NormalizedXYUv(positions));
            else if (draftUv) MeshUvState.SetGeneratedUv(mesh, uv);
            else mesh.uv = uv;
            if (colors != null) mesh.colors = colors;
            mesh.RecalculateBounds();
            return mesh;
        }

        /// <summary>Drops the output of `stage` and every stage after it.</summary>
        public void ClearFrom(Stage stage)
        {
            if (stage <= Stage.Bake) {
                Unsaved = false;
                if (baseColorPreview) Object.DestroyImmediate(baseColorPreview);
                baseColorPreview = null; keys[(int)Stage.Bake] = null;
                foreach (var node in nodes) {
                    node.maps = null;
                    if (node.mesh) VertexChannels.SetColors(node.mesh, null);
                }
            }
            if (stage <= Stage.Unwrap) {
                keys[(int)Stage.Unwrap] = null;
                foreach (var node in nodes) {
                    if (node.mesh) Object.DestroyImmediate(node.mesh);
                    node.mesh = null; node.geometry = null; node.tangents = null;
                }
            }
            if (stage <= Stage.Simplify) {
                if (syntheticMaskMesh) Object.DestroyImmediate(syntheticMaskMesh);
                syntheticMaskMesh = null;
                keys[(int)Stage.Simplify] = null;
                foreach (var node in nodes) {
                    if (node.simplifiedMesh) Object.DestroyImmediate(node.simplifiedMesh);
                    node.simplifiedMesh = null; node.simplifiedMeshOf = null;
                    node.simplified = node.completeSimplified = null; node.syntheticFaces = node.completeSyntheticFaces = null; node.syntheticPickBvh = null;
                    node.syntheticRegions = null;
                    node.selectedSyntheticFaces = null; node.simplifyError = 0;
                }
            }
            if (stage <= Stage.Remesh) {
                if (trimMaskMesh) Object.DestroyImmediate(trimMaskMesh);
                trimMaskMesh = null; keys[(int)Stage.Remesh] = null;
                foreach (var node in nodes) {
                    if (node.voxelMesh) Object.DestroyImmediate(node.voxelMesh);
                    node.voxelMesh = null;
                    node.voxel = node.voxelRaw = null; node.trimClasses = null; node.voxelSyntheticFaces = null;
                }
            }
            if (stage <= Stage.Prepare) {
                if (sourceMesh) Object.DestroyImmediate(sourceMesh);
                if (closureMesh) Object.DestroyImmediate(closureMesh);
                if (closureRims) Object.DestroyImmediate(closureRims);
                sourceMesh = closureMesh = closureRims = null; preparationKey = null; ClosureSummary = null;
                ClosureSelectionWarning = null; ClosureLoopRanges = null;
                ClosureContourInfo = null;
                ClosureContourNames = null; ClosureContourEdges = null;
                ClosureContourColors = null; ClosureContourReasons = null;
                leftOut.Clear(); SourceMeshes = DroppedSmall = DroppedThin = DroppedMeshes = materialNotes = 0; LimitsIgnored = false;
                closureSpace = Matrix4x4.identity;
                nodes.Clear(); previewNode = null; hierarchy = false; CapturedSource = null; CapturedFbxPath = null; unfilteredRoot = null;
            }
        }

        /// <summary>Cancels a running stage and drops every output. Cancellation is
        /// cooperative, so during a run the clear is deferred to the run's exit instead of
        /// racing the stage that is still executing.</summary>
        public void Dispose()
        {
            if (IsRunning) { disposeRequested = true; cancellation?.Cancel(); return; }
            ClearFrom(Stage.Prepare);
        }
    }
}
