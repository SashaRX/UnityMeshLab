// LodPipelineOps.cs — LOD generation shared by LOD Gen, LOD Setup (one level made
// again) and Prepare's LOD step: every level from the LOD core (LodChain), the
// LODGroup rebuilt, scaleInLightmap passed on and the MeshEntry registered.

using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEditor;

namespace SashaRX.UnityMeshLab
{
    internal static class LodPipelineOps
    {
        const string CancellationMessage = "LOD generation cancelled.";

        internal struct Options
        {
            public int count;
            /// <summary>Each level's triangle count as a share of the source's: a ceiling, the core stops earlier when its error allows no more.</summary>
            public float[] ratios;
            public CoreOptions core;
            /// <summary>Each level's error in pixels in place of the core's; null, or a value of zero or less, takes the core's.</summary>
            public float[] pixelErrors;
            /// <summary>
            /// The source level is reduced too, as the first level of the chain: its renderers take the reduced
            /// mesh as a scene edit (the FBX save writes its faces), and the levels are still made from the full mesh.
            /// Off, a source level a run reduced before gets its full mesh back.
            /// </summary>
            public bool reduceSource;
            /// <summary>The reduced source level's ceiling as a share of the full mesh's triangles.</summary>
            public float sourceRatio;
            /// <summary>The reduced source level's error in pixels, at the object filling the screen's height; zero or less takes the core's.</summary>
            public float sourcePixelError;
        }

        /// <summary>
        /// The LOD core's settings: shape edges kept by angle, the error a level may make in
        /// pixels at the height it starts to show, its triangle count a ceiling.
        /// </summary>
        internal struct CoreOptions
        {
            /// <summary>Faces meeting at more than this angle (degrees) make a shape edge.</summary>
            public float shapeAngle;
            /// <summary>The error a level may make, in pixels of a screen <see cref="screenHeight"/> pixels high.</summary>
            public float pixelError;
            public int screenHeight;
            /// <summary>When above zero, the error as a share of the mesh's diagonal instead of pixels.</summary>
            public float diagonalError;
            /// <summary>How far past its error a level may go to reach its ceiling (2: twice).</summary>
            public float allowance;
            public LodUv2Seams uv2Seams;
            /// <summary>The first LOD whose shape edges may go when they alone hold it above its ceiling (0: never).</summary>
            public int freeShapeEdgesFrom;
            /// <summary>A level far above its ratio lets go what holds it, one thing at a time, and says what (<see cref="LodChainSettings.reachRatio"/>).</summary>
            public bool reachRatio;

            internal static CoreOptions Default => new CoreOptions
            {
                shapeAngle = LodFeatures.Settings.Default.shapeAngle,
                pixelError = 1, screenHeight = 1080, allowance = 2, uv2Seams = LodUv2Seams.Keep,
                freeShapeEdgesFrom = 1, reachRatio = true
            };

            internal bool IsValid => shapeAngle > 0 && shapeAngle < 180 && allowance >= 1 && freeShapeEdgesFrom >= 0 &&
                (diagonalError > 0 || (pixelError > 0 && screenHeight > 0));

            internal LodChainSettings Chain(float[] ratios, float[] entryHeights, int firstLod, float objectSize, float[] pixelErrors = null)
            {
                var settings = LodChainSettings.Default(ratios.Length, firstLod);
                settings.ratios = ratios;
                settings.entryHeights = entryHeights;
                settings.objectSize = objectSize;
                settings.pixelError = pixelError;
                settings.pixelErrors = pixelErrors;
                settings.screenHeight = screenHeight;
                settings.diagonalError = diagonalError;
                settings.allowance = allowance;
                settings.features.shapeAngle = shapeAngle;
                settings.features.uv2Seams = uv2Seams;
                settings.freeShapeEdgesFrom = freeShapeEdgesFrom;
                settings.reachRatio = reachRatio;
                return settings;
            }
        }

        internal struct LodInfo
        {
            public string meshName;
            public int simplifiedTris;
            public int lodLevel;
            public float targetRatio;
            public float actualRatio;
            public int targetTris;
            public bool targetNotReached;
            public string reductionNote;
            /// <summary>The LOD core's account of the level.</summary>
            public LodLevel core;
        }

        internal class Result
        {
            public bool ok;
            public bool cancelled;
            public string error;
            public List<LodInfo> perLod = new List<LodInfo>();
            public List<GameObject> generatedObjects = new List<GameObject>();
            /// <summary>The source objects that took the suffix _LOD0 (<see cref="SourceTakesLod0Suffix"/>), by the name they had and have.</summary>
            public List<(string from, string to)> renamed = new List<(string from, string to)>();
        }

        /// <summary>
        /// Generates in one call, holding the editor: a test, or a caller that runs no job. A tab
        /// runs the same <see cref="Run"/> as a <see cref="UiJob"/> (<see cref="Job"/>).
        /// </summary>
        internal static Result Generate(UvToolContext ctx, int startLod, Options opts, System.Func<bool> cancelled = null, bool replaceGenerated = false)
        {
            var run = Run.Plan(ctx, startLod, opts, replaceGenerated, out string error);
            if (run == null) return new Result { error = error };
            UvProgress.Begin($"Generate LODs ({opts.count} levels)", cancelable: true);
            try
            {
                using (var read = run.Read())
                    while (read.MoveNext()) CheckGenerationCancellation(cancelled);
                ReduceWaiting(run, cancelled);
            }
            catch (System.OperationCanceledException)
            {
                UvProgress.Cancel();
                return new Result { error = CancellationMessage, cancelled = true };
            }
            catch (System.Exception failed)
            {
                UvProgress.Fail(failed.Message);
                return new Result { error = failed.Message };
            }
            return run.Commit(cancelled, ownProgress: true);
        }

        /// <summary>
        /// Generation as a job: the sources read a mesh a step, the levels made on a worker (Cancel
        /// stops them at the next run), the objects and the LODGroup written in one Undo step at
        /// the end. Null with <paramref name="error"/> when there is nothing to generate.
        /// <paramref name="done"/> gets the result, or null when the job was cancelled or failed
        /// before it.
        /// </summary>
        internal static UiJob Job(UvToolContext ctx, int startLod, Options opts, bool replaceGenerated,
            System.Action<UiJobOutcome, Result, System.Exception> done, out string error)
        {
            var run = Run.Plan(ctx, startLod, opts, replaceGenerated, out error);
            if (run == null) return null;
            return Writing(new UiJob($"Generate LODs ({opts.count} levels)")
                .InSlices("Reading meshes", run.Read)
                .OnWorker("Reducing", worker => run.Reduce(worker.Token, (fraction, words) => worker.Report(fraction, words)),
                    // Reports once per source, around a LodChain.Run that only reads the token: a large mesh can take
                    // longer than the stall limit with no sign of life. No limit until the chain gives signs of life.
                    stallSeconds: 0), run, done);
        }

        /// <summary>
        /// The writing of a run whose levels are made already (a live preview's, for the settings it was
        /// made with) as a job: only <see cref="Run.Commit"/>. Null with <paramref name="error"/> when the run
        /// has no levels yet.
        /// </summary>
        internal static UiJob JobFromRun(Run run, System.Action<UiJobOutcome, Result, System.Exception> done, out string error)
        {
            if (run == null) { error = "No run"; return null; }
            if (!run.Reduced) { error = "The levels are not made yet"; return null; }
            error = null;
            run.Quiet = false;
            return Writing(new UiJob($"Generate LODs ({run.Count} levels)"), run, done);
        }

        // The last stage of a generation: the run's objects and LODGroup written in one Undo step.
        static UiJob Writing(UiJob job, Run run, System.Action<UiJobOutcome, Result, System.Exception> done)
        {
            Result result = null;
            return job
                // The meshes built a mesh a step: the one-call write below only makes objects and the LODGroup.
                .InSlices("Building meshes", run.Build)
                .AtOnce("Writing levels", () =>
                {
                    result = run.Commit(null, ownProgress: false);
                    if (!result.ok && !result.cancelled) throw new System.InvalidOperationException(result.error);
                })
                .Then((outcome, failed) =>
                {
                    // Built meshes the write did not take (stopped before it, or refused in it) go.
                    run.DropBuilt();
                    done?.Invoke(outcome, result, failed);
                });
        }

        /// <summary>
        /// One level made again in place, as a job: each renderer of <paramref name="lodIndex"/>
        /// takes a new mesh from the source mesh of the same name key in LOD0, made by the LOD core
        /// with <paramref name="ratio"/> as its ceiling and its error set at the height the level
        /// starts to show. The objects stay; only their meshes change, in one Undo step at the end.
        /// A mesh replaced that a run or a remake made here goes with it; <paramref name="owner"/> is the context that
        /// lists the generated levels, and learns of the new meshes (null: none is listed).
        /// Null with <paramref name="error"/> when nothing matches.
        /// </summary>
        internal static UiJob RegenerateLevelJob(LODGroup group, int lodIndex, float ratio, CoreOptions core,
            System.Action<UiJobOutcome, int, System.Exception> done, out string error, UvToolContext owner = null)
        {
            error = null;
            if (group == null) { error = "No LODGroup"; return null; }
            var lods = group.GetLODs();
            if (lodIndex <= 0 || lodIndex >= lods.Length) { error = $"LOD{lodIndex} cannot be made again: LOD0 is the source."; return null; }
            if (!core.IsValid) { error = "Invalid LOD core settings"; return null; }
            if (!LodReducer.NativeReady(out string nativeReason)) { error = nativeReason; return null; }
            // The model's own meshes: a preview's copy of LOD0 would give the level its colours, and their borders to keep.
            PreviewSafetyGuard.RestoreAll();
            var sourceByKey = new Dictionary<string, (Mesh mesh, Renderer renderer)>();
            foreach (var r in lods[0].renderers ?? System.Array.Empty<Renderer>())
            {
                var mf = r != null ? r.GetComponent<MeshFilter>() : null;
                if (mf == null || mf.sharedMesh == null) continue;
                string key = MeshNaming.GroupKey(r.name);
                if (!string.IsNullOrEmpty(key)) sourceByKey[key] = (mf.sharedMesh, r);
            }
            var targets = new List<(MeshFilter filter, CoreChain chain)>();
            var shownIn = new Dictionary<MeshFilter, Renderer>();
            var chains = new List<CoreChain>();
            foreach (var r in lods[lodIndex].renderers ?? System.Array.Empty<Renderer>())
            {
                var mf = r != null ? r.GetComponent<MeshFilter>() : null;
                string key = r != null ? MeshNaming.GroupKey(r.name) : null;
                if (mf == null || string.IsNullOrEmpty(key) || !sourceByKey.TryGetValue(key, out var source)) continue;
                float size = CoreObjectSize(group, r);
                var materialOf = CoreChain.MaterialOf(source.mesh, source.renderer);
                var chain = chains.Find(c => c.Is(source.mesh, size, materialOf));
                if (chain == null)
                {
                    chain = new CoreChain { mesh = source.mesh, size = size, materialOf = materialOf };
                    chains.Add(chain);
                }
                targets.Add((mf, chain));
                shownIn[mf] = source.renderer;
            }
            if (targets.Count == 0) { error = $"LOD{lodIndex}: no renderer shares a name with a LOD0 mesh (Wall_LOD2 takes Wall_LOD0's)."; return null; }
            float entryHeight = lods[lodIndex - 1].screenRelativeTransitionHeight;
            int replaced = 0;
            // Built a mesh a step before the write; what the write does not take is destroyed when the job ends.
            var meshes = new Dictionary<MeshFilter, Mesh>();
            IEnumerator<float> Build()
            {
                for (int i = 0; i < targets.Count; i++)
                {
                    var (filter, chain) = targets[i];
                    if (filter != null && chain.mesh != null && !meshes.ContainsKey(filter))
                        meshes[filter] = chain.source.Build(chain.levels[0].mesh, MeshNaming.StripPipelineSuffixes(chain.mesh.name) + "_LOD" + lodIndex);
                    yield return (i + 1f) / targets.Count;
                }
            }
            return new UiJob($"Remake LOD{lodIndex}")
                .InSlices("Reading meshes", () => ReadChains(chains))
                .OnWorker("Reducing", worker => ReduceEach(chains, worker.Token, (fraction, words) => worker.Report(fraction, words), chain =>
                {
                    var settings = core.Chain(new[] { ratio }, new[] { entryHeight }, lodIndex, chain.size);
                    chain.levels = LodChain.Run(chain.source.Surface, settings, worker.Token);
                }), stallSeconds: 0) // one report per chain around LodChain.Run, as Reducing above: no limit yet
                .InSlices("Building meshes", Build)
                .AtOnce("Writing meshes", () =>
                {
                    // One turned on meanwhile too: taken off later, it would put the mesh from before back.
                    PreviewSafetyGuard.RestoreAll();
                    // The level may have changed while it was made (a renderer moved to another level,
                    // levels removed): its meshes are written only where the job found them.
                    RefuseChangedLevel(group, lodIndex, entryHeight, targets);
                    Undo.IncrementCurrentGroup();
                    int undoGroup = Undo.GetCurrentGroup();
                    Undo.SetCurrentGroupName($"Remake LOD{lodIndex}");
                    var displaced = new HashSet<Mesh>();
                    var written = new List<(GameObject go, Mesh mesh)>();
                    try
                    {
                        foreach (var (filter, chain) in targets)
                        {
                            if (filter == null || chain.mesh == null || !meshes.TryGetValue(filter, out var mesh) || !mesh) continue;
                            meshes.Remove(filter);
                            if (MadeHere(filter.sharedMesh, filter.gameObject, owner)) displaced.Add(filter.sharedMesh);
                            // Undo owns the mesh before the filter shows it: undone, it goes with the change.
                            Undo.RegisterCreatedObjectUndo(mesh, "Remake LOD Mesh");
                            Undo.RecordObject(filter, "Remake LOD");
                            filter.sharedMesh = mesh;
                            LodHierarchy.RecordInstanceOverride(filter);
                            TakeSourceMaterials(filter.GetComponent<Renderer>(), shownIn[filter], mesh);
                            written.Add((filter.gameObject, mesh));
                            UvtLog.Info($"[LOD] {mesh.name}: {UiNumber.Count(chain.levels[0].sourceTriangles)} → {UiNumber.Count(chain.levels[0].triangles)} tris. {LodReport.Note(chain.levels[0])}");
                            replaced++;
                        }
                        if (group != null)
                        {
                            // The bounds go back with the meshes on Undo.
                            Undo.RecordObject(group, "Remake LOD");
                            group.RecalculateBounds();
                            LodHierarchy.RecordInstanceOverride(group);
                        }
                        LodGroupUtility.DestroyUnshown(displaced);
                        Undo.CollapseUndoOperations(undoGroup);
                    }
                    catch
                    {
                        // Half a level is no level: the meshes made so far go with the undone step.
                        Undo.RevertAllDownToGroup(undoGroup);
                        replaced = 0;
                        throw;
                    }
                    foreach (var (go, mesh) in written)
                    {
                        remadeMeshes.Add(mesh.GetInstanceID());
                        if (owner != null && owner.GeneratedLodMeshes.ContainsKey(go)) owner.GeneratedLodMeshes[go] = mesh;
                    }
                })
                .Then((outcome, failed) =>
                {
                    foreach (var left in meshes.Values)
                        if (left) Object.DestroyImmediate(left);
                    meshes.Clear();
                    done?.Invoke(outcome, replaced, failed);
                });
        }

        // The meshes Remake made since scripts were compiled, by instance ID.
        static readonly HashSet<int> remadeMeshes = new HashSet<int>();

        // Whether a run or a remake here made the mesh an object shows: in no file, it is nobody's once another takes its
        // place. A mesh of the user's or another tab's working copy is not one.
        static bool MadeHere(Mesh mesh, GameObject go, UvToolContext owner) =>
            mesh != null && !EditorUtility.IsPersistent(mesh) &&
            (remadeMeshes.Contains(mesh.GetInstanceID()) || owner != null && LodGroupUtility.GeneratedMesh(owner, go) == mesh);

        // The new mesh has the source's submeshes; the level's own may stand in another order or number (saved with Keep
        // Quads, the quads and the triangles of a material are two). Its renderer then takes the source's slots; one
        // whose slots still fit keeps materials of its own.
        static void TakeSourceMaterials(Renderer level, Renderer source, Mesh mesh)
        {
            if (level == null || source == null) return;
            var own = PreviewMaterials.Original(level);
            var wanted = PreviewMaterials.Original(source);
            if (own.SequenceEqual(wanted) || own.Length == mesh.subMeshCount && !new HashSet<Material>(own).SetEquals(wanted)) return;
            Undo.RecordObject(level, "Remake LOD");
            level.sharedMaterials = wanted;
            LodHierarchy.RecordInstanceOverride(level);
        }

        static void RefuseChangedLevel(LODGroup group, int lodIndex, float entryHeight, List<(MeshFilter filter, CoreChain chain)> targets)
        {
            const string changed = "The LODGroup changed while the level was made: regenerate again.";
            if (group == null) throw new System.InvalidOperationException(changed);
            var lods = group.GetLODs();
            if (lodIndex >= lods.Length || !Mathf.Approximately(lods[lodIndex - 1].screenRelativeTransitionHeight, entryHeight))
                throw new System.InvalidOperationException(changed);
            var level = lods[lodIndex].renderers ?? System.Array.Empty<Renderer>();
            foreach (var (filter, _) in targets)
            {
                if (filter == null) continue;
                var renderer = filter.GetComponent<Renderer>();
                if (renderer == null || System.Array.IndexOf(level, renderer) < 0) throw new System.InvalidOperationException(changed);
            }
        }

        static IEnumerator<float> ReadChains(List<CoreChain> chains)
        {
            for (int i = 0; i < chains.Count; i++)
            {
                if (chains[i].mesh == null) throw new System.InvalidOperationException("A source mesh was destroyed before it was read.");
                chains[i].source = new LodMeshSource(chains[i].mesh, chains[i].materialOf);
                yield return (i + 1f) / chains.Count;
            }
        }

        // The worker part of a one-call generation: the main thread waits, reporting and turning a
        // cancel request into the run's token, so Cancel stops it at its next run.
        static void ReduceWaiting(Run run, System.Func<bool> cancelled)
        {
            using (var cancel = new System.Threading.CancellationTokenSource())
            {
                float fraction = -1;
                string words = null;
                var work = System.Threading.Tasks.Task.Run(() => run.Reduce(cancel.Token, (f, w) => { fraction = f; words = w; }));
                try
                {
                    while (!work.Wait(50))
                    {
                        UvProgress.Report(fraction, words);
                        if (UvProgress.CancelRequested || cancelled?.Invoke() == true) cancel.Cancel();
                    }
                }
                catch (System.AggregateException failed)
                {
                    // Waited for to the end: the worker is over before the token is disposed.
                    if (failed.InnerException is System.OperationCanceledException) CheckGenerationCancellation(() => true);
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failed.InnerException ?? failed).Throw();
                }
            }
        }

        /// <summary>
        /// Any thread: <paramref name="reduce"/> for every source read, side by side and the heaviest first, so that the
        /// longest does not start last. A source's levels follow from it and the settings alone: the same as one source
        /// after another. <paramref name="report"/> gets the share of the sources that are done.
        /// </summary>
        static void ReduceEach(List<CoreChain> chains, System.Threading.CancellationToken token, System.Action<float, string> report, System.Action<CoreChain> reduce)
        {
            foreach (var chain in chains)
                if (chain.source == null) throw new System.InvalidOperationException("Reduce before Read.");
            var heaviestFirst = Enumerable.Range(0, chains.Count).OrderByDescending(i => chains[i].source.VertexCount).ToArray();
            string Words(int finished) => chains.Count == 1
                ? $"LOD core: {UiNumber.Count(chains[0].source.Surface.TriangleCount)} tris"
                : $"LOD core: {finished} of {chains.Count} sources done";
            var gate = new object();
            int done = 0;
            report?.Invoke(0, Words(0));
            LodChain.SideBySide(heaviestFirst, chains.Count, token, i =>
            {
                reduce(chains[i]);
                // Counted and told together: the share never goes back.
                lock (gate) { done++; report?.Invoke((float)done / chains.Count, Words(done)); }
            });
        }

        /// <summary>One source's levels from the LOD core, with the source read once to build them.</summary>
        internal sealed class CoreChain
        {
            public Mesh mesh;
            /// <summary>The mesh's instance id, read on the main thread: a worker keys the source cache by it.</summary>
            public int meshId;
            public float size;
            /// <summary>Which submeshes are of one material (<see cref="LodMeshSource.MaterialOf"/>): two renderers may show one mesh in different ones.</summary>
            public int[] materialOf;

            internal static int[] MaterialOf(Mesh mesh, Renderer renderer) =>
                renderer != null ? LodMeshSource.MaterialOf(mesh, PreviewMaterials.Original(renderer)) : null;

            internal bool Is(Mesh other, float otherSize, int[] otherMaterialOf) => mesh == other && Mathf.Approximately(size, otherSize)
                && (materialOf == null ? otherMaterialOf == null : otherMaterialOf != null && materialOf.SequenceEqual(otherMaterialOf));
            public LodMeshSource source;
            public LodLevel[] levels;
            /// <summary>The source level reduced (<see cref="Options.reduceSource"/>); null when it stays as it is.</summary>
            public LodLevel sourceLevel;
            /// <summary>How long the levels took, beside those of the other sources.</summary>
            public long milliseconds;
        }

        /// <summary>
        /// One generation in three stages. <see cref="Plan"/> (main thread) checks the settings and
        /// works out, from the LODGroup as it is and the objects a previous run made, the heights
        /// the group will end with; it changes nothing. <see cref="Read"/> (main thread, a mesh a
        /// step) reads each source once. <see cref="Reduce"/> (any thread, no Unity object) makes
        /// the levels. <see cref="Commit"/> (main thread, one call) makes the meshes and objects
        /// and rebuilds the LODGroup in one Undo step, and refuses a group that changed meanwhile.
        /// Nothing is made before Commit, so a run stopped earlier leaves nothing behind.
        /// </summary>
        internal sealed class Run
        {
            readonly UvToolContext ctx;
            readonly int startLod;
            readonly Options opts;
            readonly bool replaceGenerated;
            readonly List<(MeshEntry entry, Mesh mesh)> sourceMeshes;
            readonly float[] plannedHeights;
            readonly CoreChain[] chains;
            readonly List<CoreChain> unique = new List<CoreChain>();

            Run(UvToolContext ctx, int startLod, Options opts, bool replaceGenerated,
                List<(MeshEntry entry, Mesh mesh)> sourceMeshes, float[] plannedHeights)
            {
                this.ctx = ctx;
                this.startLod = startLod;
                this.opts = opts;
                this.replaceGenerated = replaceGenerated;
                this.sourceMeshes = sourceMeshes;
                this.plannedHeights = plannedHeights;
                chains = new CoreChain[sourceMeshes.Count];
                for (int i = 0; i < sourceMeshes.Count; i++)
                {
                    var (entry, mesh) = sourceMeshes[i];
                    float size = CoreObjectSize(ctx.LodGroup, entry.renderer);
                    var materialOf = CoreChain.MaterialOf(mesh, entry.renderer);
                    var chain = unique.Find(c => c.Is(mesh, size, materialOf));
                    if (chain == null)
                    {
                        chain = new CoreChain { mesh = mesh, meshId = mesh.GetInstanceID(), size = size, materialOf = materialOf };
                        unique.Add(chain);
                    }
                    chains[i] = chain;
                }
            }

            /// <summary>
            /// Sources, features and measures kept between runs (a live preview runs again on each change):
            /// set before <see cref="Read"/>; null reads and builds them for this run alone.
            /// </summary>
            internal LodSourceCache Cache { get; set; }

            /// <summary>A run made again on each change (a preview): no progress report and no log line per source.</summary>
            internal bool Quiet { get; set; }

            /// <summary>The first level the run makes.</summary>
            internal int StartLod => startLod;
            /// <summary>How many levels each source gets.</summary>
            internal int Count => opts.count;
            /// <summary>The LOD0 renderers the levels are made from.</summary>
            internal int SourceCount => sourceMeshes.Count;
            internal MeshEntry SourceEntry(int index) => sourceMeshes[index].entry;
            /// <summary>The levels of a source, with the source read; null levels before <see cref="Reduce"/>.</summary>
            internal CoreChain ChainOf(int index) => chains[index];
            /// <summary>The run reduces the source level too (<see cref="Options.reduceSource"/>).</summary>
            internal bool ReducesSource => opts.reduceSource;
            /// <summary>A source's level <paramref name="level"/>; -1 is the reduced source level, null when the run keeps it.</summary>
            internal LodLevel LevelOf(int source, int level) => level < 0 ? chains[source].sourceLevel : chains[source].levels?[level];
            /// <summary>Every source's levels are made: <see cref="Commit"/> writes them without making them again.</summary>
            internal bool Reduced
            {
                get
                {
                    foreach (var chain in unique) if (chain.levels == null) return false;
                    return true;
                }
            }

            internal static Run Plan(UvToolContext ctx, int startLod, Options opts, bool replaceGenerated, out string error)
            {
                error = null;
                if (ctx?.LodGroup == null) { error = "No LODGroup"; return null; }
                if (opts.ratios == null || opts.count <= 0) { error = "No ratios"; return null; }
                if (opts.count > opts.ratios.Length) { error = "Missing LOD ratios"; return null; }
                if (!opts.core.IsValid) { error = "Invalid LOD core settings"; return null; }
                if (!LodReducer.NativeReady(out string nativeReason)) { error = nativeReason; return null; }
                // The run keeps its own ratios: the tab's array can change while the job runs,
                // and the levels it writes are worded by the ratios they were made with.
                opts.ratios = (float[])opts.ratios.Clone();
                if (opts.pixelErrors != null) opts.pixelErrors = (float[])opts.pixelErrors.Clone();
                if (opts.reduceSource && !(opts.sourceRatio > 0 && opts.sourceRatio <= 1)) { error = "The source level's ratio must be above 0 and at most 1"; return null; }
                // The reduced source leads the chain as the level before the generated ones: with levels kept between
                // them, its error would be set at another level's height and its edges treated as that level's.
                if (opts.reduceSource && startLod != ctx.SourceLodIndex + 1)
                {
                    error = $"LOD{ctx.SourceLodIndex} can be reduced only when the generated levels follow it (LOD{ctx.SourceLodIndex + 1} on), not after kept levels";
                    return null;
                }
                var sources = new List<(MeshEntry entry, Mesh mesh)>();
                foreach (var e in ctx.MeshEntries)
                {
                    if (!e.include || e.lodIndex != ctx.SourceLodIndex) continue;
                    Mesh src = SourceMesh(e);
                    if (src == null) continue;
                    if (opts.reduceSource && e.repackedMesh != null)
                    {
                        error = $"'{src.name}' holds UV work not saved yet: save or reset it before its level is reduced";
                        return null;
                    }
                    // A source with no faces has no levels to make: refused, not written as empty levels.
                    if (LodMeshData.TriangleCount(src) == 0) { error = $"Source mesh '{src.name}' has no faces"; return null; }
                    sources.Add((e, src));
                }
                if (sources.Count == 0) { error = "No source meshes found"; return null; }
                var slots = ctx.LodGroup.GetLODs();
                var remade = MadeAgain(slots, replaceGenerated ? ctx.GeneratedLodObjects : null, startLod);
                var lods = LodsBeforeGeneration(slots, remade, out float cull);
                LodGroupUtility.NormalizeSingleLodTransitionForGeneration(lods, startLod);
                try { RefuseUnsafeReplacement(ctx.LodGroup, lods, startLod, opts.count, remade); }
                catch (System.InvalidOperationException refused) { error = refused.Message; return null; }
                return new Run(ctx, startLod, opts, replaceGenerated, sources, PlannedTransitions(lods, cull, startLod, opts.count));
            }

            /// <summary>
            /// The mesh the levels of a source are made from: the working one, else its own, or the full mesh behind it when
            /// a run reduced the source level before.
            /// </summary>
            internal static Mesh SourceMesh(MeshEntry entry) =>
                entry.repackedMesh ?? LodSourceReductions.FullOf(entry.originalMesh) ?? entry.originalMesh;

            /// <summary>Main thread: each source read once, a mesh a step; yields the share read.</summary>
            internal IEnumerator<float> Read()
            {
                for (int i = 0; i < unique.Count; i++)
                {
                    var chain = unique[i];
                    if (chain.mesh == null) throw new System.InvalidOperationException("A source mesh was destroyed before it was read.");
                    if (!Quiet) UvProgress.Report((float)i / unique.Count, $"Reading {chain.mesh.name}");
                    chain.source = Cache != null ? Cache.Source(chain.mesh, chain.materialOf) : new LodMeshSource(chain.mesh, chain.materialOf);
                    yield return (i + 1f) / unique.Count;
                }
            }

            // Meshes built before Commit, by source and level; Commit takes them, DropBuilt destroys what is left.
            readonly Dictionary<(int source, int level), Mesh> built = new Dictionary<(int source, int level), Mesh>();

            string MeshName(int sourceIdx, int lodIdx)
            {
                var (entry, srcMesh) = sourceMeshes[sourceIdx];
                return MeshNaming.StripPipelineSuffixes(entry.fbxMesh != null ? entry.fbxMesh.name : srcMesh.name) + "_LOD" + (startLod + lodIdx);
            }

            /// <summary>
            /// Main thread, after <see cref="Reduce"/>: each level's mesh built, a mesh a step, so <see cref="Commit"/> holds
            /// the editor only for the objects and the LODGroup. Optional: Commit builds what was not built.
            /// </summary>
            internal IEnumerator<float> Build()
            {
                int total = sourceMeshes.Count * opts.count, done = 0;
                for (int lodIdx = 0; lodIdx < opts.count; lodIdx++)
                    for (int sourceIdx = 0; sourceIdx < sourceMeshes.Count; sourceIdx++)
                    {
                        var chain = chains[sourceIdx];
                        if (chain.levels == null) throw new System.InvalidOperationException("The levels were not made.");
                        string name = MeshName(sourceIdx, lodIdx);
                        UvProgress.Report((float)done / System.Math.Max(1, total), $"Building {name}");
                        built[(sourceIdx, lodIdx)] = chain.source.Build(chain.levels[lodIdx].mesh, name);
                        yield return ++done / (float)System.Math.Max(1, total);
                    }
            }

            /// <summary>A source renderer's mesh changed by <see cref="Commit"/>: reduced, or its full mesh put back.</summary>
            struct SourceSwap
            {
                public MeshEntry entry;
                public Mesh shown;
                public Mesh full;
                public bool reduced;
            }

            /// <summary>
            /// In Commit's Undo step: each source renderer takes its reduced level (one mesh per source mesh,
            /// owned through <paramref name="pending"/> until the run commits), or, with the reduction off,
            /// the full mesh back in place of a reduction an earlier run made. The context learns of it in
            /// <see cref="FinishSourceSwaps"/>, once the run has committed.
            /// </summary>
            List<SourceSwap> SwapSourceMeshes(List<Mesh> pending, Result result)
            {
                const string undoName = "Reduce Source Level";
                var swaps = new List<SourceSwap>();
                var reducedByChain = new Dictionary<CoreChain, Mesh>();
                var displaced = new HashSet<Mesh>();
                for (int sourceIdx = 0; sourceIdx < sourceMeshes.Count; sourceIdx++)
                {
                    var (entry, full) = sourceMeshes[sourceIdx];
                    var filter = entry.meshFilter;
                    if (filter == null) continue;
                    Mesh shown;
                    if (opts.reduceSource)
                    {
                        var chain = chains[sourceIdx];
                        var level = chain.sourceLevel ?? throw new System.InvalidOperationException("The source level was not reduced.");
                        if (!reducedByChain.TryGetValue(chain, out shown))
                        {
                            // The FBX mesh's name: the save finds the faces to write by it.
                            shown = chain.source.Build(level.mesh, entry.fbxMesh != null ? entry.fbxMesh.name : full.name);
                            pending.Add(shown);
                            Undo.RegisterCreatedObjectUndo(shown, undoName);
                            reducedByChain[chain] = shown;
                        }
                        result.perLod.Add(SourceInfo(entry, full, level));
                    }
                    else
                    {
                        // A run that starts later keeps the levels before it, the reduced source level among them.
                        if (startLod != ctx.SourceLodIndex + 1) break;
                        if (entry.repackedMesh != null) continue;
                        shown = LodSourceReductions.FullOf(filter.sharedMesh);
                        if (shown == null) continue;
                    }
                    // A reduction an earlier run made, now replaced: released below once no renderer shows it.
                    var before = filter.sharedMesh;
                    if (before != null && before != shown && LodSourceReductions.FullOf(before) != null && !AssetDatabase.Contains(before))
                        displaced.Add(before);
                    Undo.RecordObject(filter, undoName);
                    filter.sharedMesh = shown;
                    LodHierarchy.RecordInstanceOverride(filter);
                    swaps.Add(new SourceSwap { entry = entry, shown = shown, full = full, reduced = opts.reduceSource });
                }
                LodGroupUtility.DestroyUnshown(displaced);
                return swaps;
            }

            LodInfo SourceInfo(MeshEntry entry, Mesh full, LodLevel level)
            {
                int sourceTris = level.sourceTriangles;
                int target = Mathf.Max(1, Mathf.CeilToInt(sourceTris * opts.sourceRatio));
                return new LodInfo
                {
                    meshName = entry.fbxMesh != null ? entry.fbxMesh.name : full.name,
                    simplifiedTris = level.triangles,
                    lodLevel = startLod - 1,
                    targetRatio = opts.sourceRatio,
                    actualRatio = sourceTris > 0 ? (float)level.triangles / sourceTris : 1f,
                    targetTris = target,
                    targetNotReached = level.triangles > target,
                    reductionNote = LodReport.Note(level),
                    core = level
                };
            }

            /// <summary>
            /// After the commit: the entries show the swapped meshes. A reduced level is a scene edit of the
            /// FBX mesh (the save writes its faces) and remembers the full mesh the next run makes its levels from.
            /// </summary>
            static void FinishSourceSwaps(List<SourceSwap> swaps)
            {
                if (swaps == null) return;
                foreach (var swap in swaps)
                {
                    var entry = swap.entry;
                    entry.originalMesh = swap.shown;
                    if (swap.reduced)
                    {
                        entry.sceneEditMesh = swap.shown;
                        SceneEditRegistry.Register(entry.meshFilter, entry.fbxMesh != null ? entry.fbxMesh : swap.full, swap.shown);
                        LodSourceReductions.Remember(swap.shown, swap.full);
                        // A reduced merge (Merge Same-Material, unsaved) is still that merge: the save drops the merged-away nodes.
                        MeshMergeRecords.Carry(swap.full, swap.shown);
                    }
                    else entry.sceneEditMesh = swap.shown == entry.fbxMesh ? null : swap.shown;
                }
            }

            /// <summary>Destroys the built meshes Commit did not take.</summary>
            internal void DropBuilt()
            {
                foreach (var mesh in built.Values)
                    if (mesh) Object.DestroyImmediate(mesh);
                built.Clear();
            }

            /// <summary>Any thread: the levels of every source read. Throws when <paramref name="token"/> is cancelled.</summary>
            internal void Reduce(System.Threading.CancellationToken token, System.Action<float, string> report)
            {
                // The reduced source level, when there is one, leads the chain: its error stands below the levels'
                // and each level stays lighter than it.
                int lead = opts.reduceSource ? 1 : 0;
                var ratios = new float[opts.count + lead];
                var heights = new float[opts.count + lead];
                float[] pixelErrors = opts.pixelErrors;
                if (lead > 0)
                {
                    ratios[0] = opts.sourceRatio;
                    heights[0] = EntryHeight(plannedHeights, startLod - 1);
                    pixelErrors = new float[opts.count + 1];
                    pixelErrors[0] = opts.sourcePixelError;
                    for (int i = 0; opts.pixelErrors != null && i < opts.count && i < opts.pixelErrors.Length; i++)
                        pixelErrors[i + 1] = opts.pixelErrors[i];
                }
                for (int i = 0; i < opts.count; i++)
                {
                    ratios[i + lead] = opts.ratios[i];
                    heights[i + lead] = EntryHeight(plannedHeights, startLod + i);
                }
                ReduceEach(unique, token, report, chain =>
                {
                    var settings = opts.core.Chain(ratios, heights, startLod - lead, chain.size, pixelErrors);
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    var made = Cache != null
                        ? LodChain.Run(Cache.Features(chain.meshId, chain.source.Surface, settings.features, token),
                            Cache.Distance(chain.meshId, chain.source.Surface), settings, token)
                        : LodChain.Run(chain.source.Surface, settings, token);
                    chain.sourceLevel = lead > 0 ? made[0] : null;
                    chain.levels = lead > 0 ? made.Skip(1).ToArray() : made;
                    chain.milliseconds = clock.ElapsedMilliseconds;
                });
                if (!Quiet) LogReduced();
                report?.Invoke(1, null);
            }

            void LogReduced()
            {
                for (int i = 0; i < unique.Count; i++)
                {
                    var chain = unique[i];
                    var made = chain.sourceLevel != null ? chain.levels.Prepend(chain.sourceLevel) : chain.levels;
                    UvtLog.Info($"[LodPipelineOps] LOD core: source {i + 1} ({UiNumber.Count(chain.source.Surface.TriangleCount)} tris) → " +
                        string.Join(" / ", made.Select(level => UiNumber.Count(level.triangles))) + $" in {chain.milliseconds} ms");
                }
            }

            /// <summary>
            /// Main thread, one call: the levels' meshes and objects, the LODGroup rebuilt, in one
            /// Undo step. Anything that fails or is cancelled on the way is undone and every mesh it
            /// made destroyed. With <paramref name="ownProgress"/> the run ends the progress it began.
            /// </summary>
            internal Result Commit(System.Func<bool> cancelled, bool ownProgress)
            {
            var result = new Result();
            foreach (var chain in unique)
                if (chain.levels == null) { result.error = "The levels were not made."; return result; }
            foreach (var (_, mesh) in sourceMeshes)
                if (mesh == null)
                { result.error = "A source mesh was destroyed while its levels were made: generate again."; return result; }
            if (ctx.LodGroup == null) { result.error = "The LODGroup was removed while its levels were made."; return result; }
            var lgGo = ctx.LodGroup.gameObject;
            var previousObjects = new List<GameObject>(ctx.GeneratedLodObjects);
            var previousOwnership = new Dictionary<GameObject,Mesh>(ctx.GeneratedLodMeshes);
            var previousEntries = new List<MeshEntry>(ctx.MeshEntries);
            Undo.IncrementCurrentGroup();
            int generationUndoGroup = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("Generate LODs");
            bool committed = false;
            var pendingMeshes = new List<Mesh>();
            List<SourceSwap> sourceSwaps = null;
            int[] slotNow = null;
            try
            {
                CheckGenerationCancellation(cancelled);
                // The levels the run keeps, each in its own slot: a slot emptied before one of them is filled again by
                // its number, never by the level after it moving up. The cull height goes to the last appended level.
                var slots = ctx.LodGroup.GetLODs();
                var remade = MadeAgain(slots, replaceGenerated ? ctx.GeneratedLodObjects : null, startLod);
                var newLods = LodsBeforeGeneration(slots, remade, out float cullHeight);
                int existingLods = newLods.Count;
                RefuseUnsafeReplacement(ctx.LodGroup, newLods, startLod, opts.count, remade);
                if (remade.Count > 0) LodGroupUtility.TakeOutGenerated(ctx, remade, newLods.ToArray());
                LodGroupUtility.NormalizeSingleLodTransitionForGeneration(newLods, startLod);
                var staying = RenderersOutside(newLods, startLod, opts.count);
                // The heights the levels' errors were worked out with (Plan): the group must still end with them,
                // or a level would show at another size than its error was set for.
                var heightsNow = PlannedTransitions(newLods, cullHeight, startLod, opts.count);
                if (!SameHeights(heightsNow, plannedHeights))
                    throw new System.InvalidOperationException("The LODGroup changed while its levels were made: generate again.");
                // The source level: reduced, its renderers show the reduced mesh; kept, a reduction made before goes.
                sourceSwaps = SwapSourceMeshes(pendingMeshes, result);
                for (int lodIdx = 0; lodIdx < opts.count; lodIdx++)
                {
                    CheckGenerationCancellation(cancelled);
                    float ratio = opts.ratios[lodIdx];
                    UvProgress.Report((float)lodIdx / opts.count, $"LOD{startLod + lodIdx} (ratio {UiNumber.Of(ratio * 100, "0.#")} %)");

                    var lodRenderers = new List<Renderer>();
                    int lodLevel = startLod + lodIdx;
                    var parentToContainer = new Dictionary<Transform, Transform>();

                    for (int sourceIdx = 0; sourceIdx < sourceMeshes.Count; sourceIdx++)
                    {
                        var (entry, srcMesh) = sourceMeshes[sourceIdx];
                        CheckGenerationCancellation(cancelled);
                        var chain = chains[sourceIdx];
                        var coreLevel = chain.levels[lodIdx];
                        string meshName = MeshName(sourceIdx, lodIdx);
                        // Owned from here: destroyed in the finally unless the run commits. Built before (Build), or now.
                        if (built.TryGetValue((sourceIdx, lodIdx), out var mesh)) built.Remove((sourceIdx, lodIdx));
                        else mesh = chain.source.Build(coreLevel.mesh, meshName);
                        pendingMeshes.Add(mesh);
                        string reductionNote = LodReport.Note(coreLevel);
                        // Lightmap seams were let go: the kept vertices carry their own source UV2, right
                        // within a chart and not across a collapsed seam, until Transfer rebuilds it.
                        if (opts.core.uv2Seams == LodUv2Seams.Free && chain.source.Surface.uv2 != null)
                            reductionNote += " Lightmap seams were not kept: run UV2 Transfer for this level before baking.";

                        int sourceTriCount = coreLevel.sourceTriangles;
                        float actualRatio = sourceTriCount > 0 ? (float)coreLevel.triangles / sourceTriCount : 1f;
                        int targetTris = Mathf.Max(1, Mathf.CeilToInt(sourceTriCount * ratio));
                        bool targetNotReached = coreLevel.triangles > targetTris;
                        if (targetNotReached || coreLevel.overTolerance)
                            UvtLog.Warn($"[LodPipelineOps] LOD{lodLevel} of {srcMesh.name}: {reductionNote}");
                        UvtLog.Info($"[LodPipelineOps] {meshName}: {sourceTriCount} → {coreLevel.triangles} tris ({UiNumber.Of(actualRatio * 100, "0.#")} %)");

                        result.perLod.Add(new LodInfo
                        {
                            meshName = meshName,
                            simplifiedTris = coreLevel.triangles,
                            lodLevel = lodLevel,
                            targetRatio = ratio,
                            actualRatio = actualRatio,
                            targetTris = targetTris,
                            targetNotReached = targetNotReached,
                            reductionNote = reductionNote,
                            core = coreLevel
                        });

                        if (entry.renderer != null)
                        {
                            var go = new GameObject(LevelObjectName(entry.renderer.gameObject, ctx.LodGroup.gameObject, meshName, lodLevel));
                            Undo.RegisterCreatedObjectUndo(go, "Generate LOD");

                            Transform srcParent = entry.renderer.transform.parent;
                            Transform lodGroupTransform = ctx.LodGroup.transform;
                            Transform lodParent = srcParent != null && srcParent != lodGroupTransform
                                && parentToContainer.TryGetValue(srcParent, out var container) ? container : lodGroupTransform;
                            PlaceLikeSource(go.transform, entry.renderer.transform, lodParent);
                            parentToContainer[entry.renderer.transform] = go.transform;
                            Undo.RegisterCreatedObjectUndo(mesh, "Generate LOD Mesh");
                            ctx.GeneratedLodMeshes[go] = mesh;
                            var mf = go.AddComponent<MeshFilter>();
                            mf.sharedMesh = mesh;
                            var mr = go.AddComponent<MeshRenderer>();
                            RendererSettings.Copy(entry.renderer, mr);

                            GameObjectUtility.SetStaticEditorFlags(go,
                                GameObjectUtility.GetStaticEditorFlags(entry.renderer.gameObject));
                            // A level renders, collides and is found by tag like its source.
                            go.layer = entry.renderer.gameObject.layer;
                            go.tag = entry.renderer.gameObject.tag;
                            result.generatedObjects.Add(go);
                            lodRenderers.Add(mr);
                        }
                    }

                    CheckGenerationCancellation(cancelled);
                    if (lodRenderers.Count > 0)
                    {
                        if (lodLevel < newLods.Count)
                        {
                            var oldRenderers = newLods[lodLevel].renderers;
                            if (oldRenderers != null)
                                foreach (var oldR in oldRenderers)
                                    // A part shown at a level that stays too (a trunk in LOD0 and LOD1) only leaves this one.
                                    if (oldR != null && oldR.gameObject != null && !staying.Contains(oldR))
                                        LodGroupUtility.RemoveLevelObject(oldR.gameObject);
                            newLods[lodLevel] = new LOD(newLods[lodLevel].screenRelativeTransitionHeight, lodRenderers.ToArray())
                                { fadeTransitionWidth = newLods[lodLevel].fadeTransitionWidth };
                        }
                        else
                        {
                            float baseHeight = newLods.Count > 0 ? newLods[newLods.Count - 1].screenRelativeTransitionHeight : 0.5f;
                            newLods.Add(new LOD(baseHeight * 0.5f, lodRenderers.ToArray()));
                        }
                    }
                }

                CheckGenerationCancellation(cancelled);
                int appendedLods = newLods.Count - existingLods;
                if (appendedLods > 0)
                {
                    var existingHeights = new float[existingLods];
                    for (int i = 0; i < existingLods; i++) existingHeights[i] = newLods[i].screenRelativeTransitionHeight;
                    var heights = LodGroupUtility.AppendedTransitions(existingHeights, cullHeight, appendedLods);
                    // Levels before the one that was last keep their heights: only its and the appended ones change.
                    for (int i = Mathf.Max(0, existingLods - 1); i < newLods.Count; i++)
                        newLods[i] = new LOD(heights[i], newLods[i].renderers) { fadeTransitionWidth = newLods[i].fadeTransitionWidth };
                }
                newLods = WithoutEmptyLevels(newLods, slots.Length, out slotNow);
                ctx.LodGroup = LodGroupUtility.Rebuild(ctx.LodGroup.gameObject, newLods.ToArray());
                committed = true;
            }
            catch (System.OperationCanceledException)
            {
                result.error = CancellationMessage;
                result.cancelled = true;
                return result;
            }
            catch (System.Exception ex)
            {
                result.error = ex.Message;
                return result;
            }
            finally
            {
                if (!committed)
                {
                    Undo.RevertAllDownToGroup(generationUndoGroup);
                    ctx.GeneratedLodMeshes.Clear();
                    foreach (var pair in previousOwnership) ctx.GeneratedLodMeshes.Add(pair.Key,pair.Value);
                    ctx.GeneratedLodObjects.Clear(); ctx.GeneratedLodObjects.AddRange(previousObjects);
                    ctx.MeshEntries.Clear(); ctx.MeshEntries.AddRange(previousEntries);
                    foreach (var mesh in pendingMeshes)
                        if (mesh) Object.DestroyImmediate(mesh);
                    result.generatedObjects.Clear(); result.perLod.Clear();
                    ctx.LodGroup = lgGo.GetComponent<LODGroup>();
                    ctx.ClearAllCaches();
                }
                if (ownProgress)
                {
                    if (UvProgress.CancelRequested) UvProgress.Cancel();
                    else if (!committed) UvProgress.Fail(result.error);
                    else UvProgress.End();
                }
            }

            foreach (var (entry, srcMesh) in sourceMeshes)
            {
                if (entry.renderer == null) continue;
                if (!SourceTakesLod0Suffix(entry.renderer.gameObject, ctx.LodGroup.gameObject))
                {
                    if (!MeshNaming.HasLodSuffix(entry.renderer.name))
                        UvtLog.Info($"[LodPipelineOps] '{entry.renderer.name}' holds the LODGroup and keeps its name; its levels are named after it.");
                    continue;
                }
                if (!MeshNaming.HasLodSuffix(entry.renderer.name))
                {
                    Undo.RecordObject(entry.renderer.gameObject, "Rename LOD0");
                    string newName = entry.renderer.gameObject.name + "_LOD0";
                    UvtLog.Info($"[LodPipelineOps] Renamed source: {entry.renderer.gameObject.name} → {newName}");
                    result.renamed.Add((entry.renderer.gameObject.name, newName));
                    entry.renderer.gameObject.name = newName;
                    LodHierarchy.RecordInstanceOverride(entry.renderer.gameObject);
                }
            }

            FinishSourceSwaps(sourceSwaps);
            MoveEntries(ctx, slotNow, startLod, opts.count);
            RegisterNewLodEntries(ctx);
            ctx.GeneratedLodObjects.RemoveAll(go => go == null);
            ctx.GeneratedLodObjects.AddRange(result.generatedObjects);
            ctx.ClearAllCaches();
            // The entries already list the new levels. Told so, the hub does not find the
            // LODGroup changed behind it and refresh the context, which would rebuild every
            // entry, destroy the source levels' repacked and transferred meshes and make the
            // tab drop the report of this run.
            ctx.NotifyMeshEntriesChanged();
            Undo.CollapseUndoOperations(generationUndoGroup);
            result.ok = true;
            return result;
            }

            static bool SameHeights(float[] a, float[] b)
            {
                if (a.Length != b.Length) return false;
                for (int i = 0; i < a.Length; i++)
                    if (!Mathf.Approximately(a[i], b[i])) return false;
                return true;
            }

            /// <summary>
            /// A slot a run writes to is emptied first: its objects are destroyed. The context lists
            /// only renderers with a MeshFilter, so a level made of skinned meshes or billboards looks
            /// free to the tab; destroying it would lose what the tab cannot generate again. The same for an object
            /// with something else on it or below it in the Hierarchy: the LODGroup itself, a part of a level that stays,
            /// a collider, a light. <paramref name="remade"/>: the generated objects of an earlier run that go too.
            /// </summary>
            static void RefuseUnsafeReplacement(LODGroup group, List<LOD> lods, int startLod, int count, IReadOnlyCollection<GameObject> remade)
            {
                var staying = RenderersOutside(lods, startLod, count);
                var going = new HashSet<Renderer>();
                for (int level = System.Math.Max(0, startLod); level < startLod + count && level < lods.Count; level++)
                    if (lods[level].renderers != null) going.UnionWith(lods[level].renderers);
                going.ExceptWith(staying);
                foreach (var go in remade)
                    if (go.TryGetComponent<Renderer>(out var made)) going.Add(made);
                for (int level = System.Math.Max(0, startLod); level < startLod + count && level < lods.Count; level++)
                {
                    if (lods[level].renderers == null) continue;
                    foreach (var renderer in lods[level].renderers)
                        if (renderer != null && renderer.GetComponent<MeshFilter>() == null)
                            throw new System.InvalidOperationException($"LOD{level} holds '{renderer.name}' ({renderer.GetType().Name}), which has no MeshFilter: " +
                                "this tab generates static meshes only and would destroy it. Remove that level from the LODGroup or generate fewer levels.");
                    foreach (var renderer in lods[level].renderers)
                    {
                        if (renderer == null || !going.Contains(renderer)) continue;
                        string held = WouldGoWith(group, renderer, going);
                        if (held != null) throw new System.InvalidOperationException($"LOD{level}'s object '{renderer.name}' cannot be replaced: {held}");
                    }
                }
                foreach (var go in remade)
                {
                    string held = go.TryGetComponent<Renderer>(out var made) ? WouldGoWith(group, made, going) : null;
                    if (held != null) throw new System.InvalidOperationException($"'{go.name}', made here before, cannot be replaced: {held}");
                }
            }

            // What goes with a level's object when a run replaces it, in the words of the refusal; null when nothing does.
            static string WouldGoWith(LODGroup group, Renderer renderer, HashSet<Renderer> going)
            {
                const string Below = " stands on it or below it in the Hierarchy and would go with it. Move it out first, or start at a later level.";
                if (group.transform.IsChildOf(renderer.transform)) return "the LODGroup" + Below;
                foreach (var other in renderer.GetComponentsInChildren<Renderer>(true))
                    if (!going.Contains(other)) return $"'{other.name}'" + Below;
                // An object of a prefab is only switched off in its instance, with all it holds: the save switches it on again.
                if (LodGroupUtility.OwnedByPrefab(renderer.gameObject)) return null;
                foreach (var component in renderer.GetComponents<Component>())
                    if (!(component is Transform || component is MeshFilter || component is MeshRenderer))
                        return $"its {(component == null ? "missing script" : component.GetType().Name)} would go with it. Remove it first, or start at a later level.";
                foreach (var below in renderer.GetComponentsInChildren<Transform>(true))
                {
                    // The object of another replaced renderer is looked at in its own turn, a node that only holds such objects is nothing itself.
                    if (below == renderer.transform || below.TryGetComponent<Renderer>(out _)) continue;
                    if (below.childCount == 0 || below.GetComponents<Component>().Length > 1) return $"'{below.name}'" + Below;
                }
                return null;
            }

            // The renderers shown at a level the run does not write.
            static HashSet<Renderer> RenderersOutside(List<LOD> lods, int startLod, int count)
            {
                var renderers = new HashSet<Renderer>();
                for (int level = 0; level < lods.Count; level++)
                    if ((level < startLod || level >= startLod + count) && lods[level].renderers != null) renderers.UnionWith(lods[level].renderers);
                return renderers;
            }

            /// <summary>
            /// After a run the context's entries follow their levels to the slots they stand in now (<paramref name="slotNow"/>,
            /// by the slot before). Those of a level made again go: they stand for objects no longer in the group, and with
            /// them in the list the new level's would not be added.
            /// </summary>
            static void MoveEntries(UvToolContext ctx, int[] slotNow, int startLod, int count)
            {
                int Now(int slot) => slot < 0 || slot >= slotNow.Length ? slot : slotNow[slot];
                var lods = ctx.LodGroup.GetLODs();
                bool Shown(Renderer renderer, int slot) =>
                    slot >= 0 && slot < lods.Length && lods[slot].renderers != null && System.Array.IndexOf(lods[slot].renderers, renderer) >= 0;
                ctx.MeshEntries.RemoveAll(entry => entry.renderer == null || Now(entry.lodIndex) < 0 ||
                    entry.lodIndex >= startLod && entry.lodIndex < startLod + count && !Shown(entry.renderer, Now(entry.lodIndex)));
                foreach (var entry in ctx.MeshEntries) entry.lodIndex = Now(entry.lodIndex);
                ctx.SourceLodIndex = System.Math.Max(0, Now(ctx.SourceLodIndex));
            }
        }

        /// <summary>
        /// The generated objects a run from <paramref name="startLod"/> makes again: those shown at that level or a
        /// later one, and those no level shows. One shown before the start stays, as every level before it does.
        /// </summary>
        internal static HashSet<GameObject> MadeAgain(LOD[] lods, IEnumerable<GameObject> generated, int startLod)
        {
            var again = new HashSet<GameObject>();
            if (generated == null) return again;
            foreach (var go in generated)
                if (go != null) again.Add(go);
            for (int i = 0; i < lods.Length && i < startLod; i++)
                if (lods[i].renderers != null)
                    foreach (var renderer in lods[i].renderers)
                        if (renderer != null) again.Remove(renderer.gameObject);
            return again;
        }

        /// <summary>
        /// The levels a run keeps, without touching the group: <paramref name="lods"/> with the renderers of
        /// <paramref name="generated"/> (null: none) taken out. Each level stays in its own slot: one left empty before a
        /// kept level is an empty slot here, which the run fills by its number, and only what follows the last kept
        /// level is dropped. <paramref name="cull"/>: the last height left, where the model is culled; with generated
        /// levels gone from the end, the last kept one takes theirs.
        /// </summary>
        internal static List<LOD> LodsBeforeGeneration(LOD[] lods, IEnumerable<GameObject> generated, out float cull)
        {
            var generatedSet = new HashSet<GameObject>();
            if (generated != null)
                foreach (var go in generated)
                    if (go != null) generatedSet.Add(go);
            var result = new List<LOD>();
            int kept = 0;
            for (int i = 0; i < lods.Length; i++)
            {
                var remaining = new List<Renderer>();
                if (lods[i].renderers != null)
                    foreach (var renderer in lods[i].renderers)
                        if (renderer != null && !generatedSet.Contains(renderer.gameObject)) remaining.Add(renderer);
                result.Add(WithHeight(lods[i], lods[i].screenRelativeTransitionHeight, remaining.ToArray()));
                if (remaining.Count > 0) kept = i + 1;
            }
            result.RemoveRange(kept, result.Count - kept);
            // Taking levels out changes the heights only when there was something to take out.
            if (generatedSet.Count > 0 && kept > 0 && kept < lods.Length)
            {
                var last = result[kept - 1];
                result[kept - 1] = WithHeight(last, Mathf.Min(last.screenRelativeTransitionHeight, lods[lods.Length - 1].screenRelativeTransitionHeight), last.renderers);
            }
            cull = kept > 0 ? result[kept - 1].screenRelativeTransitionHeight : 0;
            return result;
        }

        static LOD WithHeight(LOD lod, float height, Renderer[] renderers)
            => new LOD(height, renderers) { fadeTransitionWidth = lod.fadeTransitionWidth };

        /// <summary>
        /// <paramref name="lods"/> without the slots that show nothing: the model would vanish at their sizes. The level
        /// before such a slot shows on to its height, so the one after it still takes over where it did.
        /// <paramref name="slotNow"/>: where each of the group's first <paramref name="slots"/> slots went, -1 for one dropped.
        /// </summary>
        internal static List<LOD> WithoutEmptyLevels(List<LOD> lods, int slots, out int[] slotNow)
        {
            var filled = new List<LOD>();
            slotNow = new int[slots];
            for (int i = 0; i < slots; i++) slotNow[i] = -1;
            for (int i = 0; i < lods.Count; i++)
            {
                if (lods[i].renderers == null || lods[i].renderers.Length == 0)
                {
                    int before = filled.Count - 1;
                    if (before >= 0) filled[before] = WithHeight(filled[before], lods[i].screenRelativeTransitionHeight, filled[before].renderers);
                    continue;
                }
                if (i < slots) slotNow[i] = filled.Count;
                filled.Add(lods[i]);
            }
            return filled;
        }

        /// <summary>
        /// Whether a LOD0 source object is renamed <c>{name}_LOD0</c> after a run. The object that holds
        /// the LODGroup is not: it is the model (often an FBX's only node, imported as the root and named
        /// after the file, or a prefab's root), and a level's suffix on it would name the whole group as
        /// one of its levels. Its levels take its name instead (<see cref="LevelObjectName"/>).
        /// </summary>
        internal static bool SourceTakesLod0Suffix(GameObject source, GameObject groupObject)
            => source != null && source != groupObject;

        /// <summary>
        /// The name of a generated level's object. Normally the level's mesh name
        /// (<paramref name="meshName"/>, the mesh's base + <c>_LOD{N}</c>), which an FBX save writes as the
        /// level's node and the adoption after it finds the imported renderer by. A level of the object that
        /// holds the LODGroup takes that object's name key instead: the object keeps its name, which may
        /// differ from its mesh's (an FBX's only node takes the file's name), and its levels must share its
        /// key to be one group (UV2 Transfer pairs levels by it, Regenerate finds LOD0 by it).
        /// </summary>
        internal static string LevelObjectName(GameObject source, GameObject groupObject, string meshName, int lodLevel)
        {
            if (SourceTakesLod0Suffix(source, groupObject)) return meshName;
            string key = MeshNaming.GroupKey(source.name);
            return string.IsNullOrEmpty(key) ? meshName : key + "_LOD" + lodLevel;
        }

        /// <summary>
        /// The LODGroup's size in the units of a renderer's mesh: the height on screen a level's
        /// error is set against. Zero when unknown (the core then takes the mesh's own size).
        /// </summary>
        internal static float CoreObjectSize(LODGroup group, Renderer renderer)
        {
            if (group == null || group.size <= 0) return 0;
            float groupScale = LargestAxis(group.transform.lossyScale);
            float rendererScale = renderer != null ? LargestAxis(renderer.transform.lossyScale) : groupScale;
            return rendererScale > 0 ? group.size * groupScale / rendererScale : 0;

            static float LargestAxis(Vector3 scale) => Mathf.Max(Mathf.Abs(scale.x), Mathf.Max(Mathf.Abs(scale.y), Mathf.Abs(scale.z)));
        }

        /// <summary>
        /// The transition heights a run ends with, from the levels it keeps: see
        /// <see cref="LodGroupUtility.AppendedTransitions"/>. Levels the run replaces in place keep theirs.
        /// </summary>
        internal static float[] PlannedTransitions(List<LOD> existing, float cull, int startLod, int count)
        {
            var heights = new float[existing.Count];
            for (int i = 0; i < heights.Length; i++) heights[i] = existing[i].screenRelativeTransitionHeight;
            return LodGroupUtility.AppendedTransitions(heights, cull, Mathf.Max(0, startLod + count - heights.Length));
        }

        /// <summary>
        /// The share of the screen's height at which a level starts to show: the transition
        /// height of the level before it, 1 for the first. A level's error in pixels is set there.
        /// </summary>
        internal static float EntryHeight(float[] plannedHeights, int lodLevel)
            => lodLevel > 0 && lodLevel - 1 < plannedHeights.Length ? plannedHeights[lodLevel - 1] : 1;

        /// <summary>
        /// Puts a generated object under <paramref name="parent"/> where its source stands.
        /// The source's local position, rotation and scale are relative to its own parent, so
        /// they are taken there first and the object is then moved keeping its place: copied
        /// straight under the LODGroup's object they applied that object's transform twice
        /// when the source is the LODGroup's own object, and lost a container's transform
        /// when the source sits under one.
        /// </summary>
        internal static void PlaceLikeSource(Transform generated, Transform source, Transform parent)
        {
            generated.SetParent(source.parent, false);
            generated.localPosition = source.localPosition;
            generated.localRotation = source.localRotation;
            generated.localScale = source.localScale;
            if (generated.parent != parent) generated.SetParent(parent, true);
        }

        static void CheckGenerationCancellation(System.Func<bool> cancelled)
        {
            if (!UvProgress.CancelRequested && cancelled?.Invoke() != true) return;
            UvProgress.RequestCancel();
            throw new System.OperationCanceledException(CancellationMessage);
        }

        static void RegisterNewLodEntries(UvToolContext ctx)
        {
            var currentLods = ctx.LodGroup.GetLODs();
            for (int li = 0; li < currentLods.Length; li++)
            {
                bool alreadyRegistered = false;
                foreach (var e in ctx.MeshEntries)
                    if (e.lodIndex == li) { alreadyRegistered = true; break; }
                if (alreadyRegistered) continue;

                if (currentLods[li].renderers == null) continue;
                foreach (var r in currentLods[li].renderers)
                {
                    if (r == null) continue;
                    var mf = r.GetComponent<MeshFilter>();
                    if (mf == null || mf.sharedMesh == null) continue;
                    var fbm = mf.sharedMesh;
                    var uv2Check = new List<Vector2>();
                    fbm.GetUVs(1, uv2Check);
                    ctx.MeshEntries.Add(new MeshEntry
                    {
                        lodIndex = li,
                        renderer = r,
                        meshFilter = mf,
                        originalMesh = fbm,
                        fbxMesh = fbm,
                        hasExistingUv2 = uv2Check.Count > 0,
                        meshGroupKey = UvToolContext.ExtractGroupKey(r.name)
                    });
                }
            }
        }
    }
}
