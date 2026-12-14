// Standalone diagnostic: copied by run-preview-memory-replay.ps1 into a disposable
// project's Assets/Editor. It is deliberately outside the shipping package.
// The same source runs against the fixed PR #897 baseline and PR #904. No scene is saved.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using SashaRX.UnityMeshLab;
using Unity.Profiling;
using Unity.Profiling.LowLevel.Unsafe;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Profiling;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;
using Stopwatch = System.Diagnostics.Stopwatch;

public sealed class PreviewMemoryReplay : EditorWindow
{
    [Serializable] public sealed class Configuration
    {
        public string output, variant, sourceSha, sourceFingerprint, expectedMachine;
        public int[] rendererCounts;
        public bool includeUnreadable = true;
        public string[] bigBuildingsAssets;
        public int gridSide = 8;
        public double postSeconds = 10, phaseTimeoutSeconds = 300;
    }

    [Serializable] public sealed class Result
    {
        public string status, error, machine, unityVersion, graphicsDevice, graphicsApi, operatingSystem;
        public string metricNotes = "Update gaps include editor, drawing, OS scheduling and engine waits; they are not GPU or presented-frame times. Update callback span is valid only when callbackOrderStable=1. GUI fields are main-thread elapsed submission times. ProfilerRecorder fields are the latest completed profiler frame, not necessarily one-to-one with editor updates; do not sum repeated observations. GC generations may alias on Mono; never add their counts. Memory totals and process private bytes overlap; their subtraction is not exact native memory. Resource scans and replay setup are labelled and excluded from timing summaries. No forced GC or UnloadUnusedAssets is used. Synthetic grids have readable and UploadMeshData(true) variants. BigBuildings uses one controlled static renderer per eligible imported LOD0/unmarked mesh subasset, preserving imported readability or using an owned unreadable copy. It does not replay a game scene, its placements, materials, skinning or scripts. BigBuildings cancellation and close act on genuinely queued work before the next scheduled update; the large synthetic cases act after two updates. Object totals include Unity caches; the ownership audit covers captured viewport resources and source-derived preview meshes. PreviewRenderUtility pooled targets and other engine-internal resources are observed through totals and memory counters, not the strict owned-object identity gate.";
        public Configuration configuration;
        public List<CaseResult> cases = new List<CaseResult>();
        public List<CounterInfo> counters = new List<CounterInfo>();
        public List<string> errors = new List<string>();
        public List<SourceMeshInfo> bigBuildingsSources = new List<SourceMeshInfo>();
        public int configuredWorkerLimit = -1;
    }

    [Serializable] public sealed class CaseResult
    {
        public string id, tool, geometry, csv, dataset, readability, lifecycleTiming;
        public int renderers, sourceMeshes, verticesPerMesh, trianglesPerMesh, samples;
        public int readableSourceMeshes, unreadableSourceMeshes;
        public long totalSourceVertices, totalSourceTriangleIndices;
        public double requestMs, toolReadyMs, cachesReadyMs, refreshRequestMs, rebuildReadyMs;
        public double startCancelRequestMs, startCloseRequestMs;
        public double preCloseResourceAuditMs;
        public double cancelCallMs, cancelDrainMs, closeCallMs, closeDrainMs;
        public double postBuildSeconds, postRebuildSeconds, postCancelSeconds, postCloseSeconds;
        public double postBuildMaxGapMs, postBuildP95GapMs, postRebuildMaxGapMs;
        public bool cancelWasPending, cancelPaintWorkerPending, closeWasPending, sourceReferencesUnchanged, sourceReadabilityUnchanged, queuesDrained, resourceAuditPassed;
        public int cancellationTasksObserved;
        public int remainingPreviewMeshes, remainingPreviewMaterials, remainingPreviewRenderTextures;
        public List<ResourceSnapshot> resources = new List<ResourceSnapshot>();
    }

    [Serializable] public sealed class SourceMeshInfo
    {
        public string assetPath, guid, name, exclusionReason;
        public long localFileId;
        public bool readable, positionAttribute, normalAttribute, included;
        public int vertices, submeshes;
        public long[] indexCounts;
        public string[] topologies;
    }

    [Serializable] public sealed class ResourceSnapshot
    {
        public string phase;
        public double elapsedSeconds, scanMs;
        public int allMeshCount, previewMeshCount, newOtherMeshCount, materialCount, renderTextureCount;
        public int previewMaterialCount, previewRenderTextureCount;
        public bool nativeMemoryAvailable;
        public long allMeshRuntimeBytes, previewMeshRuntimeBytes, managedUsed, managedReserved, unityAllocated, unityReserved;
        public List<string> previewNames = new List<string>();
    }

    [Serializable] public sealed class CounterInfo
    {
        public string requestedName, category, unit, status;
        public long samplesObserved, nonzeroObservations;
    }

    sealed class Counter : IDisposable
    {
        internal readonly CounterInfo info;
        ProfilerRecorder recorder;
        internal Counter(string name, string unit, List<ProfilerRecorderHandle> handles)
        {
            info = new CounterInfo { requestedName = name, unit = unit, status = "unavailable" };
            foreach (var handle in handles)
            {
                var description = ProfilerRecorderHandle.GetDescription(handle);
                if (description.Name != name || description.UnitType.ToString() != unit) continue;
                info.category = description.Category.Name;
                try
                {
                    recorder = new ProfilerRecorder(handle, 1,
                        ProfilerRecorderOptions.StartImmediately | ProfilerRecorderOptions.WrapAroundWhenCapacityReached |
                        ProfilerRecorderOptions.SumAllSamplesInFrame);
                    info.status = recorder.Valid ? "valid_no_samples_yet" : "unavailable";
                }
                catch (Exception exception) { info.status = "unavailable: " + exception.GetType().Name; }
                break;
            }
        }
        internal long Read()
        {
            if (!recorder.Valid || recorder.Count == 0) return -1;
            long value = recorder.LastValue;
            info.samplesObserved++;
            if (value != 0) info.nonzeroObservations++;
            info.status = "sampled";
            return value;
        }
        public void Dispose() { if (recorder.Valid) recorder.Dispose(); }
    }

    struct Sample
    {
        internal int phase, update, boundary, orderStable, gc0, gc1, gc2, items, pending, destroying, clients, activeWorkers;
        internal long gcBytes, gcTime, incrementalGcTime, mainThreadTime, graphicsUsed, monoUsed, monoReserved, allocated, reserved, privateBytes, schedulerTick;
        internal double time, gapMs, updateSpanMs, replayMs, layoutMs, repaintMs, schedulerMs, overshootMs;
    }

    enum Phase { Setup, Settle, Open, Build, PostBuild, SnapshotBuilt, Refresh, Rebuild, PostRebuild,
        SnapshotRebuilt, StartCancel, CancelBuild, CancelDrain, PostCancel, StartClose, CloseBuild, CloseDrain,
        PostClose, SnapshotClosed, Teardown, FinishCase }

    const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    const BindingFlags Static = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    const int MaxSamples = 131072;
    static PreviewMemoryReplay running;
    Configuration config;
    Result result;
    CaseResult current;
    Phase phase;
    Scene scene;
    GameObject root;
    Material material;
    readonly List<Mesh> inputs = new List<Mesh>();
    readonly HashSet<Mesh> ownedInputs = new HashSet<Mesh>();
    readonly List<Mesh> filterSources = new List<Mesh>();
    readonly Dictionary<Mesh, bool> inputReadability = new Dictionary<Mesh, bool>();
    readonly HashSet<string> inputMeshNames = new HashSet<string>(StringComparer.Ordinal);
    readonly List<Mesh> bigBuildingsMeshes = new List<Mesh>();
    readonly List<Mesh> importedMeshes = new List<Mesh>();
    readonly List<MeshFilter> filters = new List<MeshFilter>();
    readonly HashSet<int> initialMeshes = new HashSet<int>();
    readonly HashSet<int> ownedPreviewMeshes = new HashSet<int>();
    readonly HashSet<int> ownedPreviewMaterials = new HashSet<int>();
    readonly HashSet<int> ownedPreviewTextures = new HashSet<int>();
    readonly List<MeshViewport3D.Item> items = new List<MeshViewport3D.Item>();
    readonly List<Counter> counters = new List<Counter>();
    readonly List<Task> cancelledTasks = new List<Task>();
    readonly Sample[] samples = new Sample[MaxSamples];
    MeshViewport3D viewport;
    Adapter adapter;
    Func<int> pending, destroying, clients, activeWorkers, pendingEncodings;
    Func<double> schedulerMs, overshootMs;
    Func<long> schedulerTick;
    System.Diagnostics.Process process;
    Vector3[] gridVertices, gridNormals;
    Vector2[] gridUv;
    int[] gridTriangles;
    int caseIndex, sampleCount, created, update, stableReady, phaseUpdates, boundaryFrames;
    int previousGc0, previousGc1, previousGc2;
    long started, beforeUpdate, lastUpdate;
    double phaseStart, buildStarted, toolReady, actionStarted, layoutMs, repaintMs;
    bool drawing, finishing, orderStable, instrumenting, closeAuditBoundary;
    EditorApplication.CallbackFunction installedOrder;
    string foliagePreferences, remeshPreferences;
    float bigBuildingsSpacing = 1;
    MethodInfo readableMeshMethod;
    const string FoliagePrefs = "MeshLab.FoliageNormals.Settings", RemeshPrefs = "MeshLab.RemeshBake.Settings";
    int SyntheticCases => config.rendererCounts.Length * 4 * (config.includeUnreadable ? 2 : 1);
    int CaseCount => SyntheticCases + (config.bigBuildingsAssets != null && config.bigBuildingsAssets.Length > 0 ? 4 : 0);
    bool IsBigBuildings => current.dataset == "BigBuildings";

    public static void Run()
    {
        try
        {
            if (!Application.isBatchMode) throw new InvalidOperationException("Use the disposable batch-mode launcher.");
            string project = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            if (!File.Exists(Path.Combine(project, ".preview-replay-disposable")))
                throw new InvalidOperationException("The launcher-owned disposable-project marker is missing.");
            var args = Environment.GetCommandLineArgs();
            int index = Array.IndexOf(args, "-previewConfig");
            if (index < 0 || index + 1 >= args.Length) throw new ArgumentException("Missing -previewConfig.");
            var configuration = JsonUtility.FromJson<Configuration>(File.ReadAllText(args[index + 1]));
            if (Application.unityVersion != "6000.2.6f2") throw new InvalidOperationException("Expected Unity 6000.2.6f2, got " + Application.unityVersion);
            if (!string.Equals(Environment.MachineName, configuration.expectedMachine, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Wrong machine: " + Environment.MachineName);
            if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null)
                throw new InvalidOperationException("A graphics device is required; do not use -nographics.");
            if (configuration.postSeconds < 10 || configuration.rendererCounts == null || configuration.rendererCounts.Length == 0)
                throw new ArgumentException("At least ten seconds of post-build observation and renderer counts are required.");
            running = CreateInstance<PreviewMemoryReplay>();
            running.config = configuration;
            running.position = new Rect(40, 40, 1024, 768);
            running.titleContent = new GUIContent("Mesh Lab preview memory replay");
            running.Show();
            running.Initialize();
        }
        catch (Exception exception) { Debug.LogException(exception); EditorApplication.Exit(1); }
    }

    void Initialize()
    {
        Directory.CreateDirectory(config.output);
        result = new Result { status = "running", configuration = config, machine = Environment.MachineName,
            unityVersion = Application.unityVersion, graphicsDevice = SystemInfo.graphicsDeviceName,
            graphicsApi = SystemInfo.graphicsDeviceType.ToString(), operatingSystem = SystemInfo.operatingSystem };
        foliagePreferences = EditorPrefs.HasKey(FoliagePrefs) ? EditorPrefs.GetString(FoliagePrefs) : null;
        remeshPreferences = EditorPrefs.HasKey(RemeshPrefs) ? EditorPrefs.GetString(RemeshPrefs) : null;
        pending = IntGetter("PreviewWorkTicks", "Count");
        destroying = IntGetter("UiDestroyLater", "Pending");
        clients = IntGetter("UiPreviewScheduler", "Clients");
        activeWorkers = IntGetter("PreviewWorkTicks", "ActiveWorkers");
        var workerLimit = Find("PreviewWorkTicks")?.GetField("MaxWorkers", Static);
        if (workerLimit != null) result.configuredWorkerLimit = (int)workerLimit.GetValue(null);
        schedulerMs = DoubleGetter("UiPreviewScheduler", "LastTickMilliseconds");
        overshootMs = DoubleGetter("UiPreviewScheduler", "LastOvershootMilliseconds");
        var tickGetter = Find("UiPreviewScheduler")?.GetProperty("LastTickId", Static)?.GetGetMethod(true);
        schedulerTick = tickGetter == null ? () => -1 : (Func<long>)Delegate.CreateDelegate(typeof(Func<long>), tickGetter);
        var handles = new List<ProfilerRecorderHandle>();
        ProfilerRecorderHandle.GetAvailable(handles);
        AddCounter("GC Allocated In Frame", "Bytes", handles);
        AddCounter("GC.Collect", "TimeNanoseconds", handles);
        AddCounter("GarbageCollectIncremental", "TimeNanoseconds", handles);
        AddCounter("Main Thread", "TimeNanoseconds", handles);
        AddCounter("Gfx Used Memory", "Bytes", handles);
        process = System.Diagnostics.Process.GetCurrentProcess();
        started = Stopwatch.GetTimestamp();
        previousGc0 = GC.CollectionCount(0); previousGc1 = GC.CollectionCount(1); previousGc2 = GC.CollectionCount(2);
        Application.logMessageReceived += OnLog;
        BeginCase();
        InstallObservers();
    }

    void AddCounter(string name, string unit, List<ProfilerRecorderHandle> handles)
    {
        var counter = new Counter(name, unit, handles);
        counters.Add(counter); result.counters.Add(counter.info);
    }

    double Now => (Stopwatch.GetTimestamp() - started) / (double)Stopwatch.Frequency;
    static double Milliseconds(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;

    void InstallObservers()
    {
        // Only re-order after production code changed its callback list; never copy
        // the multicast list on every frame. A changed ordering invalidates the span.
        EditorApplication.update -= BeforeUpdate;
        EditorApplication.update -= Tick;
        EditorApplication.update = BeforeUpdate + EditorApplication.update;
        EditorApplication.update += Tick;
        installedOrder = EditorApplication.update;
    }

    void BeforeUpdate()
    {
        closeAuditBoundary = false;
        beforeUpdate = Stopwatch.GetTimestamp();
        orderStable = ReferenceEquals(installedOrder, EditorApplication.update);
        // A native-count asset stand may finish in a single scheduler tick. Observe
        // and cancel its actual queued work before the scheduler, without inflating
        // the fixture or making a false claim that a worker had already started.
        try
        {
            if (IsBigBuildings && adapter != null && adapter.IsPending)
            {
                if (phase == Phase.CancelBuild) CancelNow();
                else if (phase == Phase.CloseBuild) CloseNow();
            }
        }
        catch (Exception exception) { Fail(exception); }
    }

    void Tick()
    {
        if (finishing) return;
        long entered = Stopwatch.GetTimestamp();
        var capturedPhase = phase;
        int countBefore = sampleCount;
        try
        {
            if (sampleCount >= samples.Length) throw new InvalidOperationException("Sample buffer exhausted; results were not silently truncated.");
            int g0 = GC.CollectionCount(0), g1 = GC.CollectionCount(1), g2 = GC.CollectionCount(2);
            long privateBytes = -1;
            try { process.Refresh(); privateBytes = process.PrivateMemorySize64; }
            catch (Exception exception) when (exception is InvalidOperationException || exception is NotSupportedException) { }
            samples[sampleCount++] = new Sample {
                phase = (int)capturedPhase, update = update++, time = Now,
                gapMs = lastUpdate == 0 ? 0 : Milliseconds(beforeUpdate - lastUpdate),
                updateSpanMs = Milliseconds(entered - beforeUpdate),
                orderStable = orderStable && ReferenceEquals(installedOrder, EditorApplication.update) ? 1 : 0,
                boundary = instrumenting || boundaryFrames > 0 ? 1 : 0,
                layoutMs = layoutMs, repaintMs = repaintMs, gc0 = g0 - previousGc0, gc1 = g1 - previousGc1, gc2 = g2 - previousGc2,
                gcBytes = counters[0].Read(), gcTime = counters[1].Read(), incrementalGcTime = counters[2].Read(),
                mainThreadTime = counters[3].Read(), graphicsUsed = counters[4].Read(),
                monoUsed = Profiler.GetMonoUsedSizeLong(), monoReserved = Profiler.GetMonoHeapSizeLong(),
                allocated = Profiler.GetTotalAllocatedMemoryLong(), reserved = Profiler.GetTotalReservedMemoryLong(), privateBytes = privateBytes,
                items = items.Count, pending = pending(), destroying = destroying(), clients = clients(), activeWorkers = activeWorkers(),
                schedulerMs = schedulerMs(), overshootMs = overshootMs(), schedulerTick = schedulerTick()
            };
            previousGc0 = g0; previousGc1 = g1; previousGc2 = g2;
            lastUpdate = beforeUpdate; layoutMs = repaintMs = 0;
            if (boundaryFrames > 0) boundaryFrames--;
            phaseUpdates++;
            if (Now - phaseStart > config.phaseTimeoutSeconds) throw new TimeoutException(current.id + " / " + phase);
            Advance();
            if (!finishing) { Repaint(); EditorApplication.QueuePlayerLoopUpdate(); }
        }
        catch (Exception exception) { Fail(exception); }
        finally
        {
            if (sampleCount > countBefore)
            {
                samples[countBefore].replayMs = Milliseconds(Stopwatch.GetTimestamp() - entered);
                if (closeAuditBoundary) samples[countBefore].boundary = 1;
            }
            if (!finishing && !ReferenceEquals(installedOrder, EditorApplication.update)) InstallObservers();
        }
    }

    void BeginCase()
    {
        int originalCases = config.rendererCounts.Length * 4;
        bool imported = caseIndex >= SyntheticCases;
        if (imported && bigBuildingsMeshes.Count == 0) LoadBigBuildingsSources();
        int local = imported ? caseIndex - SyntheticCases : caseIndex % originalCases;
        int size = imported ? bigBuildingsMeshes.Count : config.rendererCounts[local / 4];
        bool foliage = local % 4 < 2, unique = imported || local % 2 != 0;
        bool unreadable = imported ? local % 2 != 0 : caseIndex >= originalCases;
        current = new CaseResult { tool = foliage ? "Foliage" : "Remesh", geometry = imported ? "imported" : unique ? "unique" : "shared",
            dataset = imported ? "BigBuildings" : "synthetic", readability = unreadable ? "unreadable" : imported ? "imported" : "readable",
            lifecycleTiming = imported ? "queued_before_next_scheduled_update" : "after_two_editor_updates",
            renderers = size, verticesPerMesh = imported ? -1 : (config.gridSide + 1) * (config.gridSide + 1),
            trianglesPerMesh = imported ? -1 : config.gridSide * config.gridSide * 2 };
        current.id = imported ? current.tool + "_BigBuildings_" + current.readability :
            current.tool + "_" + current.geometry + (unreadable ? "_unreadable" : "") + "_" + size;
        current.csv = current.id + ".csv";
        result.cases.Add(current);
        sampleCount = created = 0;
        inputs.Clear(); ownedInputs.Clear(); filters.Clear(); filterSources.Clear(); inputReadability.Clear(); inputMeshNames.Clear();
        items.Clear(); initialMeshes.Clear(); ownedPreviewMeshes.Clear(); ownedPreviewMaterials.Clear(); ownedPreviewTextures.Clear();
        filters.Capacity = Math.Max(filters.Capacity, size); items.Capacity = Math.Max(items.Capacity, size);
        scene = EditorSceneManager.NewPreviewScene();
        root = new GameObject("Preview replay source") { hideFlags = HideFlags.HideAndDontSave };
        SceneManager.MoveGameObjectToScene(root, scene);
        var shader = Shader.Find("Standard");
        if (!shader) throw new InvalidOperationException("Built-in Standard shader is unavailable.");
        material = new Material(shader) { name = "Preview replay source material", hideFlags = HideFlags.HideAndDontSave };
        if (!imported) MakeGridArrays();
        if (!unique) AddInput(MakeMesh(0));
        drawing = false;
        Change(Phase.Setup);
    }

    void Advance()
    {
        switch (phase)
        {
            case Phase.Setup:
                long stop = Stopwatch.GetTimestamp() + Stopwatch.Frequency / 250;
                while (created < current.renderers && Stopwatch.GetTimestamp() < stop)
                {
                    Mesh mesh;
                    if (IsBigBuildings) { mesh = BigBuildingsInput(created); AddInput(mesh); }
                    else if (current.geometry == "unique") { mesh = MakeMesh(created); AddInput(mesh); }
                    else mesh = inputs[0];
                    var child = new GameObject("Replay renderer " + created) { hideFlags = HideFlags.HideAndDontSave };
                    if (IsBigBuildings)
                    {
                        // Separate parents prevent equal LOD0 names in different FBX
                        // files becoming an artificial ambiguous foliage LOD family.
                        var placement = new GameObject("Replay source " + created) { hideFlags = HideFlags.HideAndDontSave };
                        placement.transform.SetParent(root.transform, false);
                        child.transform.SetParent(placement.transform, false);
                        placement.transform.localPosition = BigBuildingsPosition(created);
                        var slots = new Material[mesh.subMeshCount];
                        for (int slot = 0; slot < slots.Length; slot++) slots[slot] = material;
                        child.AddComponent<MeshRenderer>().sharedMaterials = slots;
                    }
                    else
                    {
                        child.transform.SetParent(root.transform, false);
                        child.transform.localPosition = new Vector3(created % 160, created / 160, (created % 7) * .01f);
                        child.AddComponent<MeshRenderer>().sharedMaterial = material;
                    }
                    var filter = child.AddComponent<MeshFilter>(); filter.sharedMesh = mesh; filters.Add(filter); filterSources.Add(mesh);
                    created++;
                }
                if (created == current.renderers) { current.sourceMeshes = inputs.Count; Change(Phase.Settle); }
                break;
            case Phase.Settle:
                if (Now - phaseStart < 3) break;
                foreach (var mesh in Resources.FindObjectsOfTypeAll<Mesh>()) initialMeshes.Add(mesh.GetInstanceID());
                Snapshot("before_open"); Change(Phase.Open); break;
            case Phase.Open:
                viewport = new MeshViewport3D { Wireframe = true, Mode = MeshViewport3D.Shading.Normals, RequestRepaint = Repaint };
                var encodingGetter = typeof(MeshViewport3D).GetProperty("PendingEncodings", Instance)?.GetGetMethod(true);
                pendingEncodings = encodingGetter == null ? () => -1 : (Func<int>)encodingGetter.CreateDelegate(typeof(Func<int>), viewport);
                adapter = new Adapter(current.tool, root, Repaint);
                drawing = true; buildStarted = Now;
                current.requestMs = Timed(adapter.Activate);
                toolReady = -1; stableReady = 0; Change(Phase.Build); break;
            case Phase.Build:
                if (!Ready()) break;
                current.toolReadyMs = toolReady;
                current.cachesReadyMs = (Now - buildStarted) * 1000;
                Change(Phase.PostBuild); break;
            case Phase.PostBuild:
                if (Now - phaseStart < config.postSeconds) break;
                current.postBuildSeconds = Now - phaseStart; Change(Phase.SnapshotBuilt); break;
            case Phase.SnapshotBuilt:
                Snapshot("after_build_and_post_frames"); Change(Phase.Refresh); break;
            case Phase.Refresh:
                buildStarted = Now; toolReady = -1; stableReady = 0;
                current.refreshRequestMs = Timed(() => { viewport.InvalidateCaches(); adapter.Refresh(); });
                Change(Phase.Rebuild); break;
            case Phase.Rebuild:
                if (!Ready()) break;
                current.rebuildReadyMs = (Now - buildStarted) * 1000;
                Change(Phase.PostRebuild); break;
            case Phase.PostRebuild:
                if (Now - phaseStart < config.postSeconds) break;
                current.postRebuildSeconds = Now - phaseStart; Change(Phase.SnapshotRebuilt); break;
            case Phase.SnapshotRebuilt:
                Snapshot("after_rebuild_and_post_frames"); Change(Phase.StartCancel); break;
            case Phase.StartCancel:
                current.startCancelRequestMs = Timed(() => { viewport.InvalidateCaches(); adapter.Refresh(); });
                Change(Phase.CancelBuild); break;
            case Phase.CancelBuild:
                // A short worker may complete between editor updates. Record whether
                // it was observed; never claim a worker cancellation if only the
                // renderer reader was in flight at this point.
                if (IsBigBuildings || phaseUpdates < 2) break;
                CancelNow(); break;
            case Phase.CancelDrain:
                if (!Quiet()) break;
                current.cancelDrainMs = (Now - actionStarted) * 1000;
                Change(Phase.PostCancel); break;
            case Phase.PostCancel:
                if (Now - phaseStart < config.postSeconds) break;
                current.postCancelSeconds = Now - phaseStart; Change(Phase.StartClose); break;
            case Phase.StartClose:
                drawing = true; current.startCloseRequestMs = Timed(adapter.Refresh); Change(Phase.CloseBuild); break;
            case Phase.CloseBuild:
                if (IsBigBuildings || phaseUpdates < 2) break;
                CloseNow(); break;
            case Phase.CloseDrain:
                if (!Quiet()) break;
                current.closeDrainMs = (Now - actionStarted) * 1000;
                Change(Phase.PostClose); break;
            case Phase.PostClose:
                if (Now - phaseStart < config.postSeconds) break;
                current.postCloseSeconds = Now - phaseStart; Change(Phase.SnapshotClosed); break;
            case Phase.SnapshotClosed:
                var final = Snapshot("after_close_and_post_frames");
                current.remainingPreviewMeshes = final.previewMeshCount;
                current.remainingPreviewMaterials = final.previewMaterialCount;
                current.remainingPreviewRenderTextures = final.previewRenderTextureCount;
                current.queuesDrained = Quiet();
                CheckSourceInvariants();
                current.resourceAuditPassed = current.remainingPreviewMeshes == 0 && current.remainingPreviewMaterials == 0 &&
                    current.remainingPreviewRenderTextures == 0;
                if (!current.sourceReferencesUnchanged || !current.sourceReadabilityUnchanged)
                    throw new InvalidOperationException("Preview changed a source reference, metadata or readability.");
                if (!current.resourceAuditPassed) throw new InvalidOperationException("Closing retained owned preview resources.");
                adapter = null; Change(Phase.Teardown); break;
            case Phase.Teardown:
                int remaining = 64;
                while (filters.Count > 0 && remaining-- > 0)
                {
                    int last = filters.Count - 1;
                    if (filters[last]) Object.DestroyImmediate(filters[last].gameObject);
                    filters.RemoveAt(last);
                }
                if (filters.Count > 0) break;
                remaining = 64;
                while (inputs.Count > 0 && remaining-- > 0)
                {
                    int last = inputs.Count - 1;
                    if (ownedInputs.Remove(inputs[last]) && inputs[last]) Object.DestroyImmediate(inputs[last]);
                    inputs.RemoveAt(last);
                }
                if (inputs.Count > 0) break;
                Object.DestroyImmediate(root); root = null; Object.DestroyImmediate(material); material = null;
                EditorSceneManager.ClosePreviewScene(scene); scene = default;
                Change(Phase.FinishCase); break;
            case Phase.FinishCase:
                SaveCase();
                if (++caseIndex == CaseCount) Finish();
                else BeginCase();
                break;
        }
    }

    bool Ready()
    {
        string error = adapter.Error;
        if (!string.IsNullOrEmpty(error)) throw new InvalidOperationException(error);
        if (adapter.IsPending || items.Count != current.renderers) { stableReady = 0; return false; }
        if (toolReady < 0) { toolReady = (Now - buildStarted) * 1000; viewport.FrameContent(); }
        // Encoded colours can schedule their next batch during Repaint, after update.
        bool encodePending = pendingEncodings() > 0 ||
            (bool)(typeof(MeshViewport3D).GetField("encodeDeferred", Instance)?.GetValue(viewport) ?? false);
        if (!Quiet() || encodePending) { stableReady = 0; return false; }
        return ++stableReady >= 3;
    }

    bool Quiet()
    {
        for (int i = cancelledTasks.Count - 1; i >= 0; i--)
            if (cancelledTasks[i].IsCompleted) cancelledTasks.RemoveAt(i);
        return cancelledTasks.Count == 0 && pending() == 0 && destroying() == 0 && activeWorkers() <= 0 && clients() <= 0 &&
            (pendingEncodings == null || pendingEncodings() <= 0) &&
            (adapter == null || !adapter.IsPending);
    }

    void CancelNow()
    {
        current.cancelWasPending = adapter.IsPending;
        current.cancelPaintWorkerPending = adapter.PaintWorkerPending;
        if (!current.cancelWasPending) throw new InvalidOperationException("Cancellation scenario missed the in-flight preview.");
        CaptureTasks();
        current.cancellationTasksObserved = cancelledTasks.Count;
        drawing = false; items.Clear(); actionStarted = Now;
        current.cancelCallMs = Timed(() => { adapter.CancelPreview(); viewport.InvalidateCaches(); });
        Change(Phase.CancelDrain);
    }

    void CloseNow()
    {
        current.closeWasPending = adapter.IsPending;
        if (!current.closeWasPending) throw new InvalidOperationException("Close scenario missed the in-flight preview.");
        // Refresh can create new layer materials after the last full snapshot.
        // Capture these few lifetime objects before disposal, outside the timed
        // action. Skip all large mesh/work dictionaries and label the boundary.
        closeAuditBoundary = true; boundaryFrames = Math.Max(boundaryFrames, 2);
        current.preCloseResourceAuditMs = Timed(() => CaptureViewportResourceIds(false));
        CaptureTasks();
        drawing = false; items.Clear(); actionStarted = Now;
        current.closeCallMs = Timed(() => {
            adapter.Close(); adapter = null;
            viewport.Dispose();
            if (pendingEncodings != null && pendingEncodings() > 0)
                throw new InvalidOperationException("Closing the viewport retained pending encodings.");
            // Keep only IDs for the resource audit, never references which would
            // keep a closed viewport/tool and its collection capacities alive.
            viewport = null; pendingEncodings = null;
        });
        Change(Phase.CloseDrain);
    }

    void CaptureTasks()
    {
        // Baseline Dispose removes a work from the tick list before its worker has
        // exited. Keep only active Tasks until completion, otherwise Count==0 could
        // be misreported as completed cancellation on that version.
        var type = Find("PreviewWorkTicks");
        CaptureTasksFrom(type?.GetField("works", Static)?.GetValue(null) as IEnumerable);
        CaptureTasksFrom(type?.GetField("running", Static)?.GetValue(null) as IEnumerable);
    }

    void CaptureTasksFrom(IEnumerable listed)
    {
        if (listed == null) return;
        foreach (var entry in listed)
        {
            if (entry == null) continue;
            var task = entry.GetType().GetField("active", Instance)?.GetValue(entry) as Task;
            if (task != null && !task.IsCompleted && !cancelledTasks.Contains(task)) cancelledTasks.Add(task);
        }
    }
    void Change(Phase next) { phase = next; phaseStart = Now; phaseUpdates = 0; }
    static double Timed(Action action) { long start = Stopwatch.GetTimestamp(); action(); return Milliseconds(Stopwatch.GetTimestamp() - start); }

    void OnGUI()
    {
        if (!drawing || adapter == null || viewport == null || finishing) return;
        var evt = Event.current.type;
        if (evt != EventType.Layout && evt != EventType.Repaint) return;
        long begin = Stopwatch.GetTimestamp();
        try
        {
            items.Clear(); adapter.GetContent(items);
            viewport.Draw(new Rect(0, 0, position.width, position.height), items, null);
        }
        catch (Exception exception) { Fail(exception); }
        finally
        {
            double duration = Milliseconds(Stopwatch.GetTimestamp() - begin);
            if (evt == EventType.Layout) layoutMs += duration; else repaintMs += duration;
        }
    }

    void MakeGridArrays()
    {
        int side = config.gridSide, count = (side + 1) * (side + 1);
        gridVertices = new Vector3[count]; gridNormals = new Vector3[count]; gridUv = new Vector2[count];
        gridTriangles = new int[side * side * 6];
        for (int y = 0; y <= side; y++)
            for (int x = 0; x <= side; x++)
            {
                int v = y * (side + 1) + x;
                gridUv[v] = new Vector2((float)x / side, (float)y / side);
                gridNormals[v] = Vector3.back;
            }
        for (int y = 0, t = 0; y < side; y++)
            for (int x = 0; x < side; x++)
            {
                int v = y * (side + 1) + x;
                gridTriangles[t++] = v; gridTriangles[t++] = v + side + 1; gridTriangles[t++] = v + 1;
                gridTriangles[t++] = v + 1; gridTriangles[t++] = v + side + 1; gridTriangles[t++] = v + side + 2;
            }
    }

    Mesh MakeMesh(int identity)
    {
        // Reuse staging arrays so fixture creation does not make a large managed
        // array per input. Unity copies the data into each genuinely distinct mesh.
        float stretch = 1 + identity * .000001f;
        for (int i = 0; i < gridVertices.Length; i++) gridVertices[i] = new Vector3(gridUv[i].x * .8f * stretch, gridUv[i].y * .8f, 0);
        var mesh = new Mesh { name = "Replay input " + identity, hideFlags = HideFlags.HideAndDontSave,
            vertices = gridVertices, normals = gridNormals, uv = gridUv, triangles = gridTriangles };
        ownedInputs.Add(mesh);
        if (current.readability == "unreadable")
        {
            mesh.UploadMeshData(true);
            if (mesh.isReadable) throw new InvalidOperationException("Unreadable fixture retained readable CPU mesh data.");
        }
        return mesh;
    }

    void AddInput(Mesh mesh)
    {
        inputs.Add(mesh); inputReadability.Add(mesh, mesh.isReadable); inputMeshNames.Add(mesh.name);
        if (mesh.isReadable) current.readableSourceMeshes++; else current.unreadableSourceMeshes++;
        current.totalSourceVertices += mesh.vertexCount;
        for (int sub = 0; sub < mesh.subMeshCount; sub++)
            if (mesh.GetTopology(sub) == MeshTopology.Triangles) current.totalSourceTriangleIndices += mesh.GetIndexCount(sub);
    }

    void LoadBigBuildingsSources()
    {
        if (config.bigBuildingsAssets == null || config.bigBuildingsAssets.Length == 0) return;
        var naming = Find("MeshNaming") ?? throw new MissingMemberException("MeshNaming");
        var isCollision = (Func<string, bool>)Delegate.CreateDelegate(typeof(Func<string, bool>), naming.GetMethod("IsCollision", Static));
        var lodIndex = (Func<string, int>)Delegate.CreateDelegate(typeof(Func<string, int>), naming.GetMethod("LodIndex", Static));
        readableMeshMethod = Find("MeshAccess")?.GetMethod("Readable", Static, null,
            new[] { typeof(Mesh), typeof(bool).MakeByRefType(), typeof(bool) }, null)
            ?? throw new MissingMemberException("MeshAccess.Readable");
        string project = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
        string fixture = Path.GetFullPath(Path.Combine(Application.dataPath, "BigBuildingsFixture")) + Path.DirectorySeparatorChar;
        var paths = (string[])config.bigBuildingsAssets.Clone();
        Array.Sort(paths, StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string path in paths)
        {
            if (string.IsNullOrEmpty(path) || !path.StartsWith("Assets/BigBuildingsFixture/", StringComparison.Ordinal) ||
                !Path.GetFullPath(Path.Combine(project, path)).StartsWith(fixture, StringComparison.OrdinalIgnoreCase) ||
                !(path.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".obj", StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException("BigBuildings input must be a copied FBX/OBJ under Assets/BigBuildingsFixture: " + path);
            if (!seen.Add(path)) throw new ArgumentException("Duplicate BigBuildings asset path: " + path);
            var records = new List<KeyValuePair<Mesh, SourceMeshInfo>>();
            foreach (var asset in AssetDatabase.LoadAllAssetsAtPath(path))
            {
                if (!(asset is Mesh mesh)) continue;
                if (!AssetDatabase.TryGetGUIDAndLocalFileIdentifier(mesh, out string guid, out long fileId))
                    throw new InvalidOperationException("Imported mesh has no GUID/FileID: " + path + " / " + mesh.name);
                var info = new SourceMeshInfo { assetPath = path, guid = guid, localFileId = fileId, name = mesh.name,
                    readable = mesh.isReadable, vertices = mesh.vertexCount, submeshes = mesh.subMeshCount,
                    positionAttribute = mesh.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.Position),
                    normalAttribute = mesh.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.Normal),
                    indexCounts = new long[mesh.subMeshCount], topologies = new string[mesh.subMeshCount] };
                bool triangles = false, otherTopology = false;
                for (int sub = 0; sub < mesh.subMeshCount; sub++)
                {
                    var topology = mesh.GetTopology(sub);
                    info.indexCounts[sub] = mesh.GetIndexCount(sub); info.topologies[sub] = topology.ToString();
                    if (info.indexCounts[sub] == 0) continue;
                    if (topology == MeshTopology.Triangles) triangles = true; else otherTopology = true;
                }
                if (mesh.vertexCount == 0 || !info.positionAttribute) info.exclusionReason = "empty_or_missing_position";
                else if (isCollision(mesh.name)) info.exclusionReason = "collision_mesh";
                else if (lodIndex(mesh.name) > 0) info.exclusionReason = "higher_lod";
                else if (!triangles || otherTopology) info.exclusionReason = "no_triangles_or_mixed_topology";
                else info.included = true;
                records.Add(new KeyValuePair<Mesh, SourceMeshInfo>(mesh, info));
            }
            records.Sort((a, b) => {
                int order = a.Value.localFileId.CompareTo(b.Value.localFileId);
                return order != 0 ? order : StringComparer.Ordinal.Compare(a.Value.name, b.Value.name);
            });
            if (records.Count == 0) throw new InvalidOperationException("No mesh subassets were imported from " + path);
            foreach (var pair in records)
            {
                importedMeshes.Add(pair.Key); result.bigBuildingsSources.Add(pair.Value);
                if (!pair.Value.included) continue;
                bigBuildingsMeshes.Add(pair.Key);
                var size = pair.Key.bounds.size;
                bigBuildingsSpacing = Mathf.Max(bigBuildingsSpacing, Mathf.Max(size.x, Mathf.Max(size.y, size.z)) * 1.2f);
            }
        }
        if (bigBuildingsMeshes.Count == 0) throw new InvalidOperationException("BigBuildings has no eligible LOD0/unmarked triangle meshes; see source inventory.");
    }

    Mesh BigBuildingsInput(int index)
    {
        var original = bigBuildingsMeshes[index];
        if (current.readability == "imported") return original;
        // Use the same MeshAccess implementation present in both revisions for
        // setup, outside measured phases, without changing a ModelImporter.
        var arguments = new object[] { original, false, true };
        var readable = (Mesh)readableMeshMethod.Invoke(null, arguments);
        var copy = (bool)arguments[1] ? readable : Object.Instantiate(readable);
        ownedInputs.Add(copy);
        copy.name = original.name; copy.hideFlags = HideFlags.HideAndDontSave;
        copy.UploadMeshData(true);
        if (copy.isReadable) throw new InvalidOperationException("BigBuildings unreadable copy is still readable: " + original.name);
        return copy;
    }

    Vector3 BigBuildingsPosition(int index)
    {
        int columns = Mathf.CeilToInt(Mathf.Sqrt(bigBuildingsMeshes.Count));
        return new Vector3(index % columns, index / columns, 0) * bigBuildingsSpacing;
    }

    void CheckSourceInvariants()
    {
        current.sourceReferencesUnchanged = filters.Count == filterSources.Count;
        for (int i = 0; i < filters.Count; i++)
            if (!filters[i] || i >= filterSources.Count || filters[i].sharedMesh != filterSources[i]) current.sourceReferencesUnchanged = false;
        current.sourceReadabilityUnchanged = true;
        foreach (var pair in inputReadability)
            if (!pair.Key || pair.Key.isReadable != pair.Value) current.sourceReadabilityUnchanged = false;
        for (int i = 0; i < importedMeshes.Count; i++)
        {
            var mesh = importedMeshes[i]; var info = result.bigBuildingsSources[i];
            if (!mesh) { current.sourceReferencesUnchanged = current.sourceReadabilityUnchanged = false; continue; }
            if (mesh.isReadable != info.readable) current.sourceReadabilityUnchanged = false;
            if (!AssetDatabase.TryGetGUIDAndLocalFileIdentifier(mesh, out string guid, out long fileId) ||
                guid != info.guid || fileId != info.localFileId || AssetDatabase.GetAssetPath(mesh) != info.assetPath ||
                mesh.name != info.name || mesh.vertexCount != info.vertices || mesh.subMeshCount != info.submeshes)
                current.sourceReferencesUnchanged = false;
            else
                for (int sub = 0; sub < mesh.subMeshCount; sub++)
                    if (mesh.GetIndexCount(sub) != info.indexCounts[sub] || mesh.GetTopology(sub).ToString() != info.topologies[sub])
                        current.sourceReferencesUnchanged = false;
        }
    }

    ResourceSnapshot Snapshot(string label)
    {
        instrumenting = true; boundaryFrames = 2;
        long begin = Stopwatch.GetTimestamp();
        var snapshot = new ResourceSnapshot { phase = label, elapsedSeconds = Now,
            managedUsed = Profiler.GetMonoUsedSizeLong(), managedReserved = Profiler.GetMonoHeapSizeLong(),
            unityAllocated = Profiler.GetTotalAllocatedMemoryLong(), unityReserved = Profiler.GetTotalReservedMemoryLong() };
        try
        {
            CaptureViewportResourceIds();
            var names = new Dictionary<string, int>();
            foreach (var mesh in Resources.FindObjectsOfTypeAll<Mesh>())
            {
                snapshot.allMeshCount++;
                long bytes = Profiler.GetRuntimeMemorySizeLong(mesh); snapshot.allMeshRuntimeBytes += bytes;
                if (initialMeshes.Contains(mesh.GetInstanceID())) continue;
                bool previewName = ownedPreviewMeshes.Contains(mesh.GetInstanceID()) || IsInputDerivedName(mesh.name) ||
                    mesh.name.StartsWith("Foliage selection mask", StringComparison.Ordinal) ||
                    mesh.name == "Preview line ribbons" || mesh.name == "MeshLab point sprites" ||
                    mesh.name == "Viewport geometry boundaries" || mesh.name == "Viewport vertices" ||
                    mesh.name == "Viewport polygon highlight";
                if (!previewName) { snapshot.newOtherMeshCount++; continue; }
                ownedPreviewMeshes.Add(mesh.GetInstanceID());
                snapshot.previewMeshCount++; snapshot.previewMeshRuntimeBytes += bytes;
                names.TryGetValue(mesh.name, out int count); names[mesh.name] = count + 1;
            }
            foreach (var value in Resources.FindObjectsOfTypeAll<Material>())
            {
                snapshot.materialCount++;
                if (ownedPreviewMaterials.Contains(value.GetInstanceID())) snapshot.previewMaterialCount++;
            }
            foreach (var value in Resources.FindObjectsOfTypeAll<RenderTexture>())
            {
                snapshot.renderTextureCount++;
                if (ownedPreviewTextures.Contains(value.GetInstanceID()) || value.name == "MeshViewport3D frame") snapshot.previewRenderTextureCount++;
            }
            foreach (var pair in names)
            {
                if (snapshot.previewNames.Count == 32) { snapshot.previewNames.Add("Additional names omitted; total counts remain complete."); break; }
                snapshot.previewNames.Add(pair.Key + ": " + pair.Value);
            }
            snapshot.nativeMemoryAvailable = Profiler.supported &&
                (snapshot.allMeshCount == 0 || snapshot.allMeshRuntimeBytes > 0);
            if (!snapshot.nativeMemoryAvailable)
                snapshot.allMeshRuntimeBytes = snapshot.previewMeshRuntimeBytes = -1;
            current.resources.Add(snapshot);
            return snapshot;
        }
        finally { snapshot.scanMs = Milliseconds(Stopwatch.GetTimestamp() - begin); instrumenting = false; }
    }

    bool IsInputDerivedName(string name)
    {
        if (inputMeshNames.Contains(name) || name.StartsWith("Replay input ", StringComparison.Ordinal)) return true;
        int suffix = name.LastIndexOf('_');
        return suffix > 0 && inputMeshNames.Contains(name.Substring(0, suffix));
    }

    void CaptureViewportResourceIds(bool includeMeshCaches = true)
    {
        if (viewport == null) return;
        // IDs preserve the ownership evidence without retaining closed objects.
        // Reflection runs only at explicitly labelled snapshot boundaries.
        foreach (var field in typeof(MeshViewport3D).GetFields(Instance))
        {
            if (!includeMeshCaches && field.FieldType != typeof(Material) && field.FieldType != typeof(RenderTexture) &&
                field.Name != "materialLayerMaterials") continue;
            var value = field.GetValue(viewport);
            CaptureOwnedObject(value);
            if (value is IDictionary dictionary)
                foreach (DictionaryEntry entry in dictionary)
                {
                    CaptureOwnedObject(entry.Value);
                    if (entry.Value == null || entry.Value is Object) continue;
                    // A WirePreview wraps its owned Mesh; do not recurse into
                    // worker state or into source assets and arbitrary tools.
                    var meshField = entry.Value.GetType().GetField("mesh", Instance);
                    if (meshField != null && meshField.FieldType == typeof(Mesh)) CaptureOwnedObject(meshField.GetValue(entry.Value));
                }
        }
    }

    void CaptureOwnedObject(object value)
    {
        if (!(value is Object asset) || !asset || AssetDatabase.Contains(asset)) return;
        if (asset is Mesh mesh && !initialMeshes.Contains(mesh.GetInstanceID())) ownedPreviewMeshes.Add(mesh.GetInstanceID());
        else if (asset is Material) ownedPreviewMaterials.Add(asset.GetInstanceID());
        else if (asset is RenderTexture) ownedPreviewTextures.Add(asset.GetInstanceID());
    }

    void SaveCase()
    {
        current.samples = sampleCount;
        var gaps = new List<double>();
        for (int i = 0; i < sampleCount; i++)
        {
            var sample = samples[i];
            if (sample.boundary != 0) continue;
            if (sample.phase == (int)Phase.PostBuild) gaps.Add(sample.gapMs);
            if (sample.phase == (int)Phase.PostRebuild) current.postRebuildMaxGapMs = Math.Max(current.postRebuildMaxGapMs, sample.gapMs);
        }
        gaps.Sort();
        if (gaps.Count > 0) { current.postBuildMaxGapMs = gaps[gaps.Count - 1]; current.postBuildP95GapMs = gaps[(int)((gaps.Count - 1) * .95)]; }
        using (var writer = new StreamWriter(Path.Combine(config.output, current.csv)))
        {
            writer.WriteLine("phase,update,seconds,observerBoundary,callbackOrderStable,editorUpdateGapMs,editorUpdateCallbackSpanMs,replayCallbackMs,layoutSubmissionMs,repaintSubmissionMs,gc0Delta,gc1Delta,gc2Delta,gcAllocatedLatestProfilerFrameBytes,gcCollectLatestProfilerFrameNs,incrementalGcLatestProfilerFrameNs,mainThreadLatestProfilerFrameNs,managedUsedBytes,managedReservedBytes,unityAllocatedBytes,unityReservedBytes,gfxUsedBytes,processPrivateBytes,drawItems,previewWorks,destroyQueue,schedulerClients,activeWorkers,schedulerLastTickId,schedulerLastTickMs,schedulerLastOvershootMs");
            for (int i = 0; i < sampleCount; i++)
            {
                var s = samples[i];
                writer.WriteLine(string.Join(",", ((Phase)s.phase).ToString(), s.update, N(s.time), s.boundary, s.orderStable,
                    N(s.gapMs), s.orderStable == 1 ? N(s.updateSpanMs) : "", N(s.replayMs), N(s.layoutMs), N(s.repaintMs),
                    s.gc0, s.gc1, s.gc2, CounterCell(0, s.gcBytes), CounterCell(1, s.gcTime), CounterCell(2, s.incrementalGcTime), CounterCell(3, s.mainThreadTime),
                    C(s.monoUsed), C(s.monoReserved), C(s.allocated), C(s.reserved), CounterCell(4, s.graphicsUsed), C(s.privateBytes),
                    s.items, C(s.pending), C(s.destroying), C(s.clients), C(s.activeWorkers), C(s.schedulerTick), N(s.schedulerMs), N(s.overshootMs)));
            }
        }
        WriteSummary();
    }

    static string C(long value) => value < 0 ? "" : value.ToString(CultureInfo.InvariantCulture);
    static string N(double value) => value < 0 ? "" : value.ToString("F6", CultureInfo.InvariantCulture);
    string CounterCell(int index, long value) => result.counters[index].nonzeroObservations == 0 ? "" : C(value);
    void WriteSummary()
    {
        foreach (var info in result.counters)
            if (info.samplesObserved > 0 && info.nonzeroObservations == 0) info.status = "zero_only_unverified_blank_in_csv";
        File.WriteAllText(Path.Combine(config.output, "summary.json"), JsonUtility.ToJson(result, true));
    }

    void Finish()
    {
        finishing = true; result.status = result.errors.Count == 0 ? "completed" : "failed";
        if (result.errors.Count > 0) result.error = "Unity logged errors; inspect errors and unity.log.";
        Cleanup(); WriteSummary();
        Debug.Log("Preview memory replay: " + result.status + " (" + result.cases.Count + " cases)");
        Close(); EditorApplication.Exit(result.status == "completed" ? 0 : 1);
    }

    void Fail(Exception exception)
    {
        if (finishing) return;
        finishing = true;
        if (result != null)
        {
            result.status = "failed"; result.error = exception.ToString();
            try { if (current != null && sampleCount > 0) SaveCase(); } catch (Exception saveError) { result.errors.Add(saveError.ToString()); }
        }
        Debug.LogException(exception);
        Cleanup(); if (result != null) WriteSummary();
        EditorApplication.Exit(1);
    }

    void OnLog(string message, string stack, LogType type)
    {
        if ((type == LogType.Error || type == LogType.Exception || type == LogType.Assert) && result.errors.Count < 20)
            result.errors.Add(message);
    }

    void Cleanup()
    {
        EditorApplication.update -= BeforeUpdate; EditorApplication.update -= Tick;
        Application.logMessageReceived -= OnLog;
        drawing = false;
        try { adapter?.Close(); } catch (Exception exception) { result?.errors.Add(exception.Message); }
        adapter = null; viewport?.Dispose(); viewport = null; pendingEncodings = null;
        foreach (var counter in counters) counter.Dispose(); counters.Clear();
        if (root) Object.DestroyImmediate(root); root = null;
        foreach (var mesh in ownedInputs) if (mesh) Object.DestroyImmediate(mesh);
        ownedInputs.Clear(); inputs.Clear(); filterSources.Clear(); inputReadability.Clear();
        if (material) Object.DestroyImmediate(material); material = null;
        if (scene.IsValid()) EditorSceneManager.ClosePreviewScene(scene); scene = default;
        RestorePreference(FoliagePrefs, foliagePreferences); RestorePreference(RemeshPrefs, remeshPreferences);
        process?.Dispose(); process = null;
        if (running == this) running = null;
    }

    void OnDisable() { if (config != null) Cleanup(); }
    static void RestorePreference(string key, string value) { if (value == null) EditorPrefs.DeleteKey(key); else EditorPrefs.SetString(key, value); }
    static Type Find(string name)
    {
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            var type = assembly.GetType("SashaRX.UnityMeshLab." + name, false);
            if (type != null) return type;
        }
        return null;
    }
    static Func<int> IntGetter(string typeName, string name)
    {
        var getter = Find(typeName)?.GetProperty(name, Static)?.GetGetMethod(true);
        return getter == null ? () => -1 : (Func<int>)Delegate.CreateDelegate(typeof(Func<int>), getter);
    }
    static Func<double> DoubleGetter(string typeName, string name)
    {
        var getter = Find(typeName)?.GetProperty(name, Static)?.GetGetMethod(true);
        return getter == null ? () => -1 : (Func<double>)Delegate.CreateDelegate(typeof(Func<double>), getter);
    }

    sealed class Adapter
    {
        readonly object tool, preview;
        readonly Type type;
        readonly GameObject root;
        readonly Action refresh, close, deactivate, cancel;
        readonly Action<UvToolContext, UvCanvasView> activate;
        readonly PropertyInfo pendingProperty, errorProperty, workPending;
        readonly FieldInfo queuedField, errorField;
        readonly object work;
        internal readonly Func<List<MeshViewport3D.Item>, bool> GetContent;
        bool closed;
        internal Adapter(string kind, GameObject source, Action repaint)
        {
            root = source;
            type = Find(kind == "Foliage" ? "FoliageNormalsTool" : "RemeshBakeTool") ?? throw new MissingMemberException(kind);
            tool = Activator.CreateInstance(type, true);
            // Override global user preferences with deterministic defaults in this process.
            var settingsType = Find(kind == "Foliage" ? "FoliageNormalsSettings" : "RemeshSettings");
            type.GetField("settings", Instance).SetValue(tool, Activator.CreateInstance(settingsType, true));
            type.GetProperty("RequestRepaint", Instance).SetValue(tool, repaint);
            activate = (Action<UvToolContext, UvCanvasView>)type.GetMethod("OnActivate", Instance).CreateDelegate(typeof(Action<UvToolContext, UvCanvasView>), tool);
            refresh = (Action)type.GetMethod("OnRefresh", Instance).CreateDelegate(typeof(Action), tool);
            deactivate = (Action)type.GetMethod("OnDeactivate", Instance).CreateDelegate(typeof(Action), tool);
            close = (Action)type.GetMethod("OnWindowClosing", Instance).CreateDelegate(typeof(Action), tool);
            GetContent = (Func<List<MeshViewport3D.Item>, bool>)type.GetMethod("Get3DContent", Instance).CreateDelegate(typeof(Func<List<MeshViewport3D.Item>, bool>), tool);
            if (kind == "Foliage")
            {
                preview = type.GetField("sourcePreview", Instance).GetValue(tool);
                pendingProperty = preview.GetType().GetProperty("IsPending", Instance);
                errorProperty = preview.GetType().GetProperty("Error", Instance);
                cancel = ((IDisposable)preview).Dispose;
                work = preview.GetType().GetField("work", Instance).GetValue(preview);
                workPending = work.GetType().GetProperty("IsPending", Instance);
            }
            else
            {
                queuedField = type.GetField("sourcePreviewQueued", Instance);
                errorField = type.GetField("sourcePreviewError", Instance);
                cancel = (Action)type.GetMethod("ClearSourcePreview", Instance).CreateDelegate(typeof(Action), tool);
            }
        }
        internal void Activate() { Selection.activeGameObject = root; activate(null, null); }
        internal bool IsPending => !closed && (pendingProperty != null ? (bool)pendingProperty.GetValue(preview) : (bool)queuedField.GetValue(tool));
        internal bool PaintWorkerPending => workPending != null && (bool)workPending.GetValue(work);
        internal string Error => errorProperty != null ? (string)errorProperty.GetValue(preview) : (string)errorField.GetValue(tool);
        internal void Refresh() { if (closed) throw new ObjectDisposedException(type.Name); refresh(); }
        internal void CancelPreview() => cancel();
        internal void Close()
        {
            if (closed) return;
            closed = true; deactivate(); close(); Selection.activeObject = null;
        }
    }
}
