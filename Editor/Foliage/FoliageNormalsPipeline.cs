using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace SashaRX.UnityMeshLab
{
    internal sealed class FoliageNormalsPipeline : IDisposable
    {
        internal enum Stage
        {
            Capture, Scatter, Envelope, Smooth, Remesh, Transfer
        }
        readonly List<FoliageTargetSnapshot> targets = new List<FoliageTargetSnapshot>();
        readonly List<FoliageLodSelection.Target> capturePlan = new List<FoliageLodSelection.Target>();
        readonly string[] keys = new string[6];
        CancellationTokenSource cancellation;
        int running;
        bool disposeRequested;
        string rejectedEnvelopeKey;
        internal FoliageProxyBudgetException EnvelopeBudgetExceeded { get; private set; }
        Vector3[] capturePositions;
        int[] captureIndices;
        Matrix4x4 rootToWorld;
        FoliageNormalsSettings captureSettings;
        Stopwatch runClock;
        double elapsedSeconds;
        internal IReadOnlyList<FoliageTargetSnapshot> Targets => targets;
        internal int CaptureSourceCount => capturePlan.Count(t => t.proxySource);
        internal int[] LodLevels { get; private set; } = Array.Empty<int>();
        internal FoliageSurfaceSampler.Result Samples
        {
            get; private set;
        }
        internal FoliagePrimitive[] Primitives
        {
            get; private set;
        }
        internal Mesh ScatterMesh { get; private set; }
        internal int ScatterPreviewCount => Math.Min(FoliagePrimitiveBuilder.MaximumPreviewPrimitives, Primitives?.Length ?? 0);
        internal FoliageShapeProxyBuilder.Result ShapeProxy
        {
            get; private set;
        }
        internal FoliageNormalSource NormalSource
        {
            get; private set;
        }
        internal string ProxyName => NormalSource == FoliageNormalSource.VoxelEnvelope ? "Voxel Envelope / Volume Proxy" : NormalSource + " Normal Proxy";
        internal RemeshNative.IndexedMesh Envelope
        {
            get; private set;
        }
        internal RemeshNative.IndexedMesh Smoothed
        {
            get; private set;
        }
        internal RemeshNative.IndexedMesh Remeshed
        {
            get; private set;
        }
        internal Mesh EnvelopeMesh
        {
            get; private set;
        }
        internal Mesh SmoothedMesh
        {
            get; private set;
        }
        internal Mesh RemeshedMesh
        {
            get; private set;
        }
        internal FoliageProxySmoother.Diagnostics SmoothDiagnostics
        {
            get; private set;
        }
        internal FoliageProxyRemesher.Diagnostics RemeshDiagnostics
        {
            get; private set;
        }
        /// <summary>Why the evened shape was not taken and the leaves read the smoothed one; null when it was, and while the stage is off.</summary>
        internal string RemeshRefused
        {
            get; private set;
        }
        internal FoliageNormalTransfer.Diagnostics TransferDiagnostics
        {
            get; private set;
        }
        internal Bounds CaptureBounds
        {
            get; private set;
        }
        internal GameObject CapturedRoot
        {
            get; private set;
        }
        internal bool IsRunning => Volatile.Read(ref running) != 0;
        internal Stage? RunningStage
        {
            get; private set;
        }
        /// <summary>The last run in the log's words; what the tab says is <see cref="FoliageNormalsWords"/>.</summary>
        internal string Status { get; private set; } = "Select a foliage root and capture its triangle submeshes.";
        /// <summary>Why the last run stopped, and at which stage (null before the first); null after a run that ended well or was cancelled.</summary>
        internal string Failure { get; private set; }
        internal Stage? FailedStage { get; private set; }
        /// <summary>The last run was cancelled.</summary>
        internal bool WasCancelled { get; private set; }
        internal double ElapsedSeconds => IsRunning && runClock != null ? runClock.Elapsed.TotalSeconds : elapsedSeconds;
        internal int ProxyComponents
        {
            get; private set;
        }
        internal Action Changed;
        readonly IFoliageProxyBuilder builder;
        readonly IFoliageProxyRemesher remesher;
        internal FoliageNormalsPipeline(IFoliageProxyBuilder builder = null, IFoliageProxyRemesher remesher = null)
        {
            this.builder = builder ?? new MeshoptVoxelProxyBuilder();
            this.remesher = remesher ?? new FoliageProxyRemesher();
        }

        internal bool Has(Stage stage) => keys[(int)stage] != null;
        internal bool CanApply => !IsRunning && Has(Stage.Transfer) && TransferDiagnostics?.transferred > 0 && CaptureCurrent();
        internal bool InPrefabMode => CapturedRoot && PrefabStageUtility.GetPrefabStage(CapturedRoot) != null;
        internal bool CanApplyToScene => CanApply && !InPrefabMode;
        // The result Apply put into the scene: a run after it makes another one.
        FoliageNormalTransfer.Diagnostics appliedDiagnostics;
        /// <summary>The scene shows this result on copies <see cref="Apply"/> put there: an Undo of it takes them away again.</summary>
        internal bool IsApplied => TransferDiagnostics != null && ReferenceEquals(appliedDiagnostics, TransferDiagnostics) &&
            targets.All(t => t.applied && t.filter && t.filter.sharedMesh == t.applied);
        internal bool CaptureCurrent()
        {
            if (!CapturedRoot || CapturedRoot.transform.localToWorldMatrix != rootToWorld)
            {
                return false;
            }

            if (targets.Any(t => !t.IsCurrent(CapturedRoot.transform.worldToLocalMatrix)))
            {
                return false;
            }

            List<FoliageLodSelection.Target> current;
            try
            {
                current = FoliageLodSelection.Resolve(CapturedRoot, captureSettings, CancellationToken.None);
            }
            catch (InvalidOperationException) { return false; }
            if (current.Count != targets.Count)
            {
                return false;
            }

            for (int i = 0; i < targets.Count; i++)
            {
                if (current[i].renderer != targets[i].renderer || current[i].proxySource != capturePlan[i].proxySource || current[i].lodLevel != capturePlan[i].lodLevel ||
                    !current[i].submeshes.SequenceEqual(targets[i].selectedSubmeshes))
                {
                    return false;
                }
            }

            return targets.Count > 0;
        }

        internal static string Key(Stage stage, FoliageNormalsSettings s, GameObject root)
        {
            switch (stage)
            {
                case Stage.Capture:
                    return $"{(root ? root.GetInstanceID() : 0)}|{s.lod0Only}|{s.selection}|{s.filterRenderers}|{Ids(s.renderers)}|{Ids(s.materials)}|{string.Join(",", s.submeshes)}";
                case Stage.Scatter:
                    return s.normalSource != FoliageNormalSource.VoxelEnvelope ? s.normalSource.ToString() : FormattableString.Invariant($"{s.normalSource}|{s.sampleByCount}|{s.sampleSpacing:R}|{s.relativeSpacing}|{s.radiusMultiplier:R}|{s.sampleRadiusVariation:R}|{s.dedupSpacingFraction:R}|{s.minimumSamplesPerIsland}|{s.deterministicSeed}|{s.maximumPrimitiveCount}|{s.includeSourceVertices}|{s.includeTriangleCentroids}");
                case Stage.Envelope:
                    return s.normalSource == FoliageNormalSource.VoxelEnvelope ? $"{s.normalSource}|{s.voxelResolution}|{s.primitiveSubdivision}|{s.automaticProxyTriangleBudget}|{s.ProxyTriangleLimit}" : FormattableString.Invariant($"{s.normalSource}|{s.autoFitProxy}|{s.proxyFit}|{s.proxyCenter.x:R}|{s.proxyCenter.y:R}|{s.proxyCenter.z:R}|{s.proxyRotation.x:R}|{s.proxyRotation.y:R}|{s.proxyRotation.z:R}|{s.proxyRadius:R}|{s.proxyRadiusScale:R}|{s.proxySegments}");
                case Stage.Smooth:
                    return s.normalSource != FoliageNormalSource.VoxelEnvelope ? s.normalSource.ToString() : FormattableString.Invariant($"{s.smoothingIterations}|{s.smoothingStrength:R}|{s.lambda:R}|{s.mu:R}");
                case Stage.Remesh:
                    return RemeshKey(s);
                default:
                    return FormattableString.Invariant($"{s.maxTransferDistance:R}|{s.transferBlend:R}|{s.alignToOriginalHemisphere}|{s.gpuProjection}|{s.recalculateTangents}|{s.relaxTransferredNormals}|{s.normalRelaxIterations}|{s.normalRelaxStrength:R}");
            }
        }

        static string Ids<T>(T[] objects) where T : Object => string.Join(",", Array.ConvertAll(objects, o => o ? o.GetInstanceID().ToString() : "0"));

        static string RemeshKey(FoliageNormalsSettings settings)
        {
            if (settings.normalSource != FoliageNormalSource.VoxelEnvelope)
            {
                return settings.normalSource.ToString();
            }

            return settings.remeshProxy ? FormattableString.Invariant($"{settings.remeshEdgeLength:R}|{settings.remeshIterations}|{settings.remeshRelaxation:R}|{settings.automaticProxyTriangleBudget}|{settings.ProxyTriangleLimit}") : "Disabled";
        }

        /// <summary>
        /// The first finished stage made with other settings than these: its result and those after it are out of date and
        /// stand until the stages run again. Null when every result is of these settings.
        /// </summary>
        internal Stage? StaleFrom(FoliageNormalsSettings settings, GameObject root)
        {
            for (var stage = Stage.Capture; stage <= Stage.Transfer; stage++)
                if (keys[(int)stage] != null && keys[(int)stage] != Key(stage, settings, root)) return stage;
            return null;
        }

        /// <summary>
        /// Drops every result when the object or its meshes are no longer what was read: it fits nothing any more. Why the
        /// last run stopped still stands: a change of the source is often the reason.
        /// </summary>
        internal void DropChangedSource(GameObject root)
        {
            if (IsRunning || !Has(Stage.Capture)) return;
            if (CapturedRoot == root && CaptureCurrent()) return;
            ClearFromCore(Stage.Capture);
            Changed?.Invoke();
        }

        /// <summary>A shape refused for its triangles is offered to be built again only for the settings it was refused with.</summary>
        internal void ForgetOtherBudgetFailure(FoliageNormalsSettings settings, GameObject root)
        {
            if (IsRunning || EnvelopeBudgetExceeded == null || rejectedEnvelopeKey == EnvelopeRecoveryKey(settings, root)) return;
            ClearEnvelopeBudgetFailure();
            ClearFailure();
        }

        /// <summary>
        /// Drops every result that is not of these settings and this source. For code that drives the pipeline and shows no
        /// result out of date; the tab keeps one, marked (<see cref="StaleFrom"/>).
        /// </summary>
        internal void InvalidateChanged(FoliageNormalsSettings settings, GameObject root)
        {
            if (IsRunning) return;
            ForgetOtherBudgetFailure(settings, root);
            DropChangedSource(root);
            if (StaleFrom(settings, root) is Stage stale) ClearFrom(stale);
        }

        void ClearFailure()
        {
            Failure = null;
            FailedStage = null;
            WasCancelled = false;
        }

        void Fail(string message, Stage? stage)
        {
            Failure = message;
            FailedStage = stage;
        }

        static string EnvelopeRecoveryKey(FoliageNormalsSettings settings, GameObject root) =>
            Key(Stage.Capture, settings, root) + "|" + Key(Stage.Scatter, settings, root) + "|" + Key(Stage.Envelope, settings, root);

        void ClearEnvelopeBudgetFailure()
        {
            EnvelopeBudgetExceeded = null;
            rejectedEnvelopeKey = null;
        }

        internal bool IncreaseEnvelopeBudget(FoliageNormalsSettings settings, GameObject root)
        {
            if (IsRunning || EnvelopeBudgetExceeded == null ||
                EnvelopeBudgetExceeded.TriangleCount > FoliageNormalsSettings.HardProxyTriangleCap ||
                rejectedEnvelopeKey != EnvelopeRecoveryKey(settings, root) || !CaptureCurrent()) return false;
            settings.maximumProxyTriangles = EnvelopeBudgetExceeded.TriangleCount;
            ClearEnvelopeBudgetFailure();
            return true;
        }

        internal void Cancel()
        {
            cancellation?.Cancel();
            Status = "Cancelling after current native/GPU batch…";
            Changed?.Invoke();
        }

        internal async Task<bool> Run(GameObject root, FoliageNormalsSettings live, Stage to, CancellationToken externalToken = default)
        {
            if (Interlocked.CompareExchange(ref running, 1, 0) != 0)
            {
                return false;
            }

            ClearEnvelopeBudgetFailure();
            ClearFailure();
            cancellation = CancellationTokenSource.CreateLinkedTokenSource(externalToken);
            var token = cancellation.Token;
            var clock = Stopwatch.StartNew();
            runClock = clock;
            bool locked = false;
            try
            {
                live.Validate();
                var options = live.Snapshot();
                NormalSource = options.normalSource;
                token.ThrowIfCancellationRequested();
                EditorApplication.LockReloadAssemblies();
                locked = true;
                for (var stage = Stage.Capture; stage <= to; stage++)
                {
                    token.ThrowIfCancellationRequested();
                    if (!StageChanged(stage, options, root))
                    {
                        continue;
                    }

                    ClearFromCore(stage);
                    RunningStage = stage;
                    Status = stage + "…";
                    Changed?.Invoke();
                    await Task.Yield();
                    token.ThrowIfCancellationRequested();
                    await RunStage(stage, root, options, token);
                    token.ThrowIfCancellationRequested();
                    FitProxyBudget(live, options, stage);
                    keys[(int)stage] = Key(stage, options, root);
                    elapsedSeconds = clock.Elapsed.TotalSeconds;
                    Changed?.Invoke();
                }
                Status = to == Stage.Transfer ? TransferDiagnostics.ToString() : $"{to} complete. {Primitives?.Length ?? 0:N0} primitives, {(Remeshed ?? Smoothed ?? Envelope)?.TriangleCount ?? 0:N0} proxy triangles.";
                UvtLog.Info("[Foliage] " + Status);
                return true;
            }
            catch (OperationCanceledException) { if (RunningStage.HasValue) { ClearFromCore(RunningStage.Value); } Status = "Cancelled."; WasCancelled = true; return false; }
            catch (FoliageProxyBudgetException e) when (RunningStage == Stage.Envelope)
            {
                ClearFromCore(Stage.Envelope);
                EnvelopeBudgetExceeded = e;
                rejectedEnvelopeKey = EnvelopeRecoveryKey(live, root);
                Status = e.Message + $" {FoliageNormalsWords.Detail} {live.voxelResolution} was kept.";
                Fail(e.Message, Stage.Envelope);
                UvtLog.Warn("[Foliage] " + Status);
                return false;
            }
            catch (Exception e)
            {
                if (RunningStage.HasValue) ClearFromCore(RunningStage.Value);
                Status = e.Message;
                Fail(e.Message, RunningStage);
                UvtLog.Error("[Foliage] " + e);
                return false;
            }
            finally
            {
                cancellation.Dispose();
                cancellation = null;
                if (disposeRequested)
                {
                    disposeRequested = false;
                    ClearFromCore(Stage.Capture);
                }
                if (locked)
                {
                    EditorApplication.UnlockReloadAssemblies();
                }

                RunningStage = null;
                elapsedSeconds = clock.Elapsed.TotalSeconds;
                runClock = null;
                Interlocked.Exchange(ref running, 0);
                Changed?.Invoke();
            }
        }

        bool StageChanged(Stage stage, FoliageNormalsSettings options, GameObject root)
        {
            return keys[(int)stage] == null || keys[(int)stage] != Key(stage, options, root) || stage == Stage.Capture && !CaptureCurrent();
        }

        async Task RunStage(Stage stage, GameObject root, FoliageNormalsSettings options, CancellationToken token)
        {
            switch (stage)
            {
                case Stage.Capture: await Capture(root, options, token); break;
                case Stage.Scatter: await Scatter(options, token); break;
                case Stage.Envelope: await BuildEnvelope(options, token); break;
                case Stage.Smooth: await SmoothProxy(options, token); break;
                case Stage.Remesh: await RemeshProxy(options, token); break;
                default: await Transfer(options, token); break;
            }
        }

        void FitProxyBudget(FoliageNormalsSettings live, FoliageNormalsSettings options, Stage stage)
        {
            if (options.normalSource != FoliageNormalSource.VoxelEnvelope || !options.automaticProxyTriangleBudget ||
                (stage != Stage.Envelope && stage != Stage.Remesh)) return;
            var proxy = stage == Stage.Envelope ? Envelope : Remeshed;
            if (proxy == null) return;
            options.FitProxyTriangleBudget(Math.Max(Envelope.TriangleCount, proxy.TriangleCount));
            if (live.automaticProxyTriangleBudget) live.maximumProxyTriangles = options.maximumProxyTriangles;
        }

        async Task Scatter(FoliageNormalsSettings options, CancellationToken token)
        {
            if (options.normalSource != FoliageNormalSource.VoxelEnvelope)
            {
                return;
            }

            Samples = await Task.Run(() => FoliageSurfaceSampler.Sample(capturePositions, captureIndices, options, token), token);
            Primitives = FoliagePrimitiveBuilder.FromSamples(Samples.samples, Samples.spacing * options.radiusMultiplier,
                options.sampleRadiusVariation, options.deterministicSeed, token);
            var spheres = Primitives;
            var previewGeometry = await Task.Run(() => FoliagePrimitiveBuilder.BuildPreview(spheres, token), token);
            token.ThrowIfCancellationRequested();
            ScatterMesh = PreviewMesh("Scatter spheres (preview)", previewGeometry);
        }

        async Task BuildEnvelope(FoliageNormalsSettings options, CancellationToken token)
        {
            if (options.normalSource != FoliageNormalSource.VoxelEnvelope)
            {
                ShapeProxy = await Task.Run(() => FoliageShapeProxyBuilder.Build(capturePositions, captureIndices, CaptureBounds, options, token), token);
                Envelope = ShapeProxy.mesh;
                ProxyComponents = 1;
                EnvelopeMesh = PreviewMesh(ProxyName, Envelope);
                return;
            }
            var spheres = Primitives;
            Envelope = await Task.Run(() => builder.Build(FoliagePrimitiveBuilder.Build(spheres, options.primitiveSubdivision, token), options.voxelResolution, token), token);
            FoliageProxyBuilder.CheckTriangleBudget(Envelope, options.ProxyTriangleLimit, token);
            ProxyComponents = await Task.Run(() => FoliageProxyBuilder.Validate(Envelope, token, false).euler.Count, token);
            EnvelopeMesh = PreviewMesh(ProxyName, Envelope);
        }

        async Task SmoothProxy(FoliageNormalsSettings options, CancellationToken token)
        {
            if (options.normalSource != FoliageNormalSource.VoxelEnvelope)
            {
                Smoothed = Envelope;
                SmoothedMesh = PreviewMesh(ProxyName, Smoothed);
                return;
            }
            FoliageProxySmoother.Diagnostics diagnostic = null;
            Smoothed = await Task.Run(() => FoliageProxySmoother.Smooth(Envelope, options, token, out diagnostic), token);
            SmoothDiagnostics = diagnostic;
            if (diagnostic.VolumeChange > .15)
            {
                UvtLog.Warn($"[Foliage] Smoothing volume changed {diagnostic.VolumeChange:P1}; reduce strength/iterations.");
            }

            SmoothedMesh = PreviewMesh("Smoothed Volume Proxy", Smoothed);
        }

        async Task RemeshProxy(FoliageNormalsSettings options, CancellationToken token)
        {
            bool voxels = options.normalSource == FoliageNormalSource.VoxelEnvelope;
            Remeshed = Smoothed;
            if (voxels && options.remeshProxy && await EvenOut(options, token) is FoliageProxyRemesher.Result evened)
            {
                Remeshed = evened.mesh;
                RemeshDiagnostics = evened.diagnostics;
                if (RemeshDiagnostics.volumeChange > .1)
                {
                    UvtLog.Warn($"[Foliage] Proxy remesh volume changed {RemeshDiagnostics.volumeChange:P1}; reduce target edge length.");
                }

                if (RemeshDiagnostics.after.edgeVariation > RemeshDiagnostics.before.edgeVariation + .01)
                {
                    UvtLog.Warn("[Foliage] Proxy edge variation increased; inspect the wire preview and adjust target edge length/iterations.");
                }

                UvtLog.Info("[Foliage] " + RemeshDiagnostics);
            }
            RemeshedMesh = PreviewMesh(voxels ? "Remeshed Volume Proxy" : ProxyName, Remeshed);
        }

        // Even triangles make the directions a little better; without them the leaves still have a shape to read. So one that
        // did not come out is said and left out, and the run goes on.
        async Task<FoliageProxyRemesher.Result> EvenOut(FoliageNormalsSettings options, CancellationToken token)
        {
            try { return await Task.Run(() => remesher.Remesh(Smoothed, options, token), token); }
            catch (FoliageRemeshRefusedException e)
            {
                RemeshRefused = e.Message;
                UvtLog.Warn($"[Foliage] The leaves read the smoothed shape. {e.Message} {e.InnerException?.Message}");
                return null;
            }
        }

        async Task Capture(GameObject root, FoliageNormalsSettings options, CancellationToken token)
        {
            if (!root || EditorUtility.IsPersistent(root))
            {
                throw new InvalidOperationException("Select a scene or Prefab Mode root.");
            }

            // Toolbar previews temporarily replace both the mesh channels and materials.
            // Capture the restored scene data, never a display-only mesh such as _LmPreview.
            PreviewSafetyGuard.RestoreAll();
            rootToWorld = root.transform.localToWorldMatrix;

            captureSettings = options.Snapshot();
            capturePlan.AddRange(FoliageLodSelection.Resolve(root, options, token));
            LodLevels = capturePlan.Select(t => t.lodLevel).Where(level => level >= 0).Distinct().OrderBy(level => level).ToArray();
            foreach (var target in capturePlan)
            {
                token.ThrowIfCancellationRequested();
                var snapshot = new FoliageTargetSnapshot(target.renderer, Matrix4x4.identity, target.settings, token, true, root.transform);
                targets.Add(snapshot);
                await Task.Run(() => snapshot.PrepareArrays(token), token);
            }
            var geometry = await Task.Run(() => CaptureGeometry(token), token);
            capturePositions = geometry.positions;
            captureIndices = geometry.indices;
            CaptureBounds = geometry.bounds;
            CapturedRoot = root;
            if (!CaptureCurrent())
            {
                throw new InvalidOperationException("Source changed during capture. Recapture.");
            }
        }

        (Vector3[] positions, int[] indices, Bounds bounds) CaptureGeometry(CancellationToken token)
        {
            var p = new List<Vector3>();
            var t = new List<int>();
            for (int i = 0; i < targets.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                if (!capturePlan[i].proxySource) continue;
                var snapshot = targets[i];
                int offset = p.Count;
                p.AddRange(snapshot.positions);
                foreach (int v in snapshot.selectedIndices)
                {
                    t.Add(v + offset);
                }
            }
            if (t.Count == 0)
            {
                throw new InvalidOperationException("No selected static foliage triangles. Check renderer/material/submesh filters.");
            }

            var points = new Vector3[t.Count];
            for (int i = 0; i < points.Length; i++)
            {
                points[i] = p[t[i]];
            }

            return (p.ToArray(), t.ToArray(), FoliageProxyBuilder.BoundsOf(points));
        }

        float TransferReach(FoliageNormalsSettings options)
        {
            if (options.maxTransferDistance > 0) return options.maxTransferDistance;
            var bounds = CaptureBounds;
            if (options.autoFitProxy && options.proxyFit == FoliageProxyFit.ObjectBoundingBox &&
                options.normalSource != FoliageNormalSource.VoxelEnvelope)
                bounds.Encapsulate(FoliageProxyBuilder.BoundsOf(Remeshed.positions));
            return bounds.size.magnitude * 2;
        }

        async Task Transfer(FoliageNormalsSettings options, CancellationToken token)
        {
            if (!CaptureCurrent())
            {
                throw new InvalidOperationException("Source mesh, materials or transforms changed. Recapture.");
            }

            var bvh = await Task.Run(() => new TriangleBvh(Remeshed.positions, Remeshed.indices), token);
            using (var gpu = options.gpuProjection && GpuBvh.Supported ? GpuBvh.TryCreate(bvh) : null)
            {
                if (options.gpuProjection && gpu == null)
                {
                    UvtLog.Warn("[Foliage] GPU projection unavailable; using CPU queries (reported in diagnostics).");
                }

                var outputs = new List<Mesh>();
                var diagnostics = new FoliageNormalTransfer.Diagnostics();
                try
                {
                    float reach = TransferReach(options);
                    foreach (var target in targets)
                    {
                        token.ThrowIfCancellationRequested();
                        var result = await FoliageNormalTransfer.Transfer(target, Remeshed, bvh, gpu, options, reach, token);
                        outputs.Add(target.BuildResult(result.normals, options.recalculateTangents, token, out int duplicated));
                        result.diagnostics.duplicated = duplicated;
                        diagnostics.Add(result.diagnostics);
                    }
                    token.ThrowIfCancellationRequested();
                    if (!CaptureCurrent())
                    {
                        throw new InvalidOperationException("Source changed during transfer. Recapture.");
                    }

                    if (diagnostics.transferred == 0)
                    {
                        throw new InvalidOperationException("No normals transferred. Increase maximum transfer distance.");
                    }

                    for (int i = 0; i < targets.Count; i++)
                    {
                        targets[i].working = outputs[i];
                    }

                    outputs.Clear();
                    TransferDiagnostics = diagnostics;
                }
                finally
                {
                    foreach (var mesh in outputs)
                    {
                        FoliageTargetSnapshot.Destroy(mesh);
                    }
                }
            }
        }

        internal static Mesh PreviewMesh(string name, RemeshNative.IndexedMesh geometry)
        {
            var mesh = new Mesh
            {
                name = name,
                hideFlags = HideFlags.HideAndDontSave,
                indexFormat = geometry.positions.Length > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16
            };
            try
            {
                mesh.vertices = geometry.positions;
                mesh.triangles = geometry.indices;
                mesh.normals = geometry.normals;
                mesh.RecalculateBounds();
                return mesh;
            }
            catch { Object.DestroyImmediate(mesh); throw; }
        }

        internal void Apply()
        {
            if (!CanApply)
            {
                throw new InvalidOperationException("Build and transfer a current result first.");
            }

            if (InPrefabMode)
            {
                throw new InvalidOperationException("Apply to Scene is unavailable in Prefab Mode. Open the object in a scene to apply the result.");
            }

            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("Apply Foliage Normals");
            try
            {
                foreach (var target in targets)
                {
                    // Scene/Undo owns this clone; clearing or rebuilding previews cannot destroy it.
                    var clone = Object.Instantiate(target.working);
                    clone.hideFlags = HideFlags.None;
                    clone.name = target.working.name;
                    Undo.RegisterCreatedObjectUndo(clone, "Foliage normal mesh");
                    Undo.RecordObject(target.renderer, "Foliage normals");
                    Undo.RecordObject(target.filter, "Foliage normals");
                    target.SetApplied(clone);
                    target.filter.sharedMesh = clone;
                    PrefabUtility.RecordPrefabInstancePropertyModifications(target.filter);
                }
                appliedDiagnostics = TransferDiagnostics;
            }
            catch { Undo.RevertAllDownToGroup(group); throw; }
            finally { Undo.CollapseUndoOperations(group); }
        }

        internal string[] OverwriteFbx(Func<IReadOnlyList<string>, bool> confirm, Action<string, ImportAssetOptions> importAsset = null)
        {
            if (!CanApply) throw new InvalidOperationException("Build and transfer a current result first.");
            bool sourceCommitted = false;
            var importer = importAsset ?? AssetDatabase.ImportAsset;
            try
            {
                return FoliageFbxExport.Overwrite(targets, confirm, (path, options) =>
                {
                    sourceCommitted = true; // The channel writer calls import only after committing the file.
                    importer(path, options);
                });
            }
            catch (InvalidOperationException e) when (sourceCommitted) { throw new InvalidOperationException(FoliageNormalsWords.ResultDropped(e.Message), e); }
            finally { if (sourceCommitted) ClearFrom(Stage.Capture); }
        }

        internal string[] SaveFbx(string folder)
        {
            if (!CanApply)
            {
                throw new InvalidOperationException("Build and transfer a current result first.");
            }

            return FoliageFbxExport.Save(targets, folder);
        }

        internal void ClearFrom(Stage stage)
        {
            if (IsRunning)
            {
                throw new InvalidOperationException("Cancel and await the run before clearing.");
            }

            ClearFromCore(stage);
            ClearFailure();
            Changed?.Invoke();
        }
        void ClearFromCore(Stage stage)
        {
            for (int i = (int)stage; i < keys.Length; i++)
            {
                keys[i] = null;
            }

            if (stage <= Stage.Transfer)
            {
                FoliageTargetSnapshot.Destroy(targets.Select(t => t.working));
                foreach (var t in targets)
                {
                    t.working = null;
                }
                TransferDiagnostics = null;
            }
            if (stage <= Stage.Remesh)
            {
                FoliageTargetSnapshot.Destroy(RemeshedMesh);
                RemeshedMesh = null;
                Remeshed = null;
                RemeshDiagnostics = null;
                RemeshRefused = null;
            }
            if (stage <= Stage.Smooth)
            {
                FoliageTargetSnapshot.Destroy(SmoothedMesh);
                SmoothedMesh = null;
                Smoothed = null;
                SmoothDiagnostics = null;
            }
            if (stage <= Stage.Envelope)
            {
                ClearEnvelopeBudgetFailure();
                FoliageTargetSnapshot.Destroy(EnvelopeMesh);
                EnvelopeMesh = null;
                Envelope = null;
                ShapeProxy = null;
                ProxyComponents = 0;
            }
            if (stage <= Stage.Scatter)
            {
                FoliageTargetSnapshot.Destroy(ScatterMesh);
                ScatterMesh = null;
                Samples = null;
                Primitives = null;
            }
            if (stage <= Stage.Capture)
            {
                FoliageTargetSnapshot.Destroy(targets.SelectMany(t => new[] { t.working, t.original }));
                foreach (var t in targets)
                {
                    t.working = null;
                }

                targets.Clear();
                capturePlan.Clear();
                LodLevels = Array.Empty<int>();
                capturePositions = null;
                captureIndices = null;
                CapturedRoot = null;
            }
        }
        public void Dispose()
        {
            if (IsRunning)
            {
                disposeRequested = true;
                Cancel();
            }
            else
            {
                ClearFromCore(Stage.Capture);
            }
        }
    }
}
