// LodPipelineOps.cs — Shared LOD generation helper used by LodGenerationTool
// and PrefabBuilderTool's Build Pipeline. Encapsulates the meshoptimizer-driven
// simplification loop, prefab unpacking, LODGroup rebuild, scaleInLightmap
// propagation, and MeshEntry registration so both tools run identical logic.

using System.Collections.Generic;
using UnityEngine;
using UnityEditor;

namespace SashaRX.UnityMeshLab
{
    internal static class LodPipelineOps
    {
        const string CancellationMessage = "LOD generation cancelled.";
        const string SourcePreparationCancellationMessage = "Source topology extraction cancelled.";
        internal struct Options
        {
            public int count;
            public float[] ratios;
            public float targetError;
            public float uv2Weight;
            public float normalWeight;
            public float colorWeight;
            public LodReductionMode reductionMode;
            public float maxNormalAngle, maxColorError;
            public bool skipColorValidation;
            public int candidateCount;
            public bool lockBorder;
            public bool progressiveScaleInLightmap;
            public LevelQuality[] levelQuality;
            public LodSmallParts.Settings smallParts;
            public bool prioritizeTriangleBudget;
            public bool correctSurfaceAttributes;
            public bool preserveHardEdges;
            public bool coarsenHardEdgeChains;
            public bool nativeHardEdgeConstraints;
            public bool screenGuidedSelection;
            public bool farScreenBudget, screenBudget;
            public int firstGeneratedLod;
            public int screenObjectPixels;
            public int[] screenPixelsByLevel;
            public float featureChainError;
            internal System.Func<Vector2,Vector3,Vector4>[] bakedLightmapFields;
            /// <summary>When enabled, every level comes from the LOD core (<see cref="LodChain"/>) and the settings above are not read.</summary>
            public CoreOptions core;
        }

        /// <summary>
        /// The LOD core's settings: shape edges kept by angle, the error a level may make in
        /// pixels at the height it starts to show, its triangle count a ceiling.
        /// </summary>
        internal struct CoreOptions
        {
            public bool enabled;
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

            internal static CoreOptions Default => new CoreOptions
            {
                enabled = true, shapeAngle = LodFeatures.Settings.Default.shapeAngle,
                pixelError = 1, screenHeight = 1080, allowance = 2, uv2Seams = LodUv2Seams.Keep
            };

            internal bool IsValid => shapeAngle > 0 && shapeAngle < 180 && allowance >= 1 &&
                (diagonalError > 0 || (pixelError > 0 && screenHeight > 0));

            internal LodChainSettings Chain(float[] ratios, float[] entryHeights, int firstLod, float objectSize)
            {
                var settings = LodChainSettings.Default(ratios.Length, firstLod);
                settings.ratios = ratios;
                settings.entryHeights = entryHeights;
                settings.objectSize = objectSize;
                settings.pixelError = pixelError;
                settings.screenHeight = screenHeight;
                settings.diagonalError = diagonalError;
                settings.allowance = allowance;
                settings.features.shapeAngle = shapeAngle;
                settings.features.uv2Seams = uv2Seams;
                return settings;
            }
        }

        internal struct LevelQuality
        {
            public float targetError, normalWeight, colorWeight, maxNormalAngle, maxColorError;
            internal bool IsValid => Positive(targetError) && Nonnegative(normalWeight) && Nonnegative(colorWeight) &&
                Nonnegative(maxNormalAngle) && maxNormalAngle <= 180 && Nonnegative(maxColorError);
            static bool Nonnegative(float value) => !float.IsNaN(value) && !float.IsInfinity(value) && value >= 0;
            static bool Positive(float value) => Nonnegative(value) && value > 0;
        }

        internal static Options ForLevel(Options options,int index)
        {
            options.screenBudget = options.farScreenBudget && options.firstGeneratedLod+index >= 2 &&
                options.prioritizeTriangleBudget && options.reductionMode == LodReductionMode.Triangles;
            options.screenGuidedSelection |= options.screenBudget;
            if (options.screenPixelsByLevel != null) options.screenObjectPixels = options.screenPixelsByLevel[index];
            if (options.levelQuality == null) return options;
            var quality = options.levelQuality[index];
            options.targetError = quality.targetError; options.normalWeight = quality.normalWeight;
            options.colorWeight = quality.colorWeight; options.maxNormalAngle = quality.maxNormalAngle;
            options.maxColorError = quality.maxColorError;
            return options;
        }

        static int ForLevelScreenPixels(Options options,int index) => options.screenPixelsByLevel != null ? options.screenPixelsByLevel[index] : options.screenObjectPixels;

        // Absolute LOD numbers matter when appending to an existing group.
        internal static Options WithScreenFootprints(Options options,int startLod,int farPixels = 64)
        {
            options.firstGeneratedLod = startLod;
            options.screenPixelsByLevel = new int[options.count];
            for (int i = 0; i < options.count; i++)
                options.screenPixelsByLevel[i] = startLod+i >= 2 ? farPixels : 248;
            return options;
        }

        internal static Options RelaxFarLods(Options baseline,int startLod,int firstRelaxedLod,LevelQuality far)
        {
            baseline.levelQuality = new LevelQuality[baseline.count];
            int lastLod = startLod+baseline.count-1;
            for (int i = 0; i < baseline.count; i++)
            {
                float t = Mathf.Clamp01((float)(startLod+i-firstRelaxedLod+1)/Mathf.Max(1,lastLod-firstRelaxedLod+1));
                baseline.levelQuality[i] = new LevelQuality {
                    targetError = Mathf.Lerp(baseline.targetError,Mathf.Max(baseline.targetError,far.targetError),t),
                    normalWeight = Mathf.Lerp(baseline.normalWeight,Mathf.Min(baseline.normalWeight,far.normalWeight),t),
                    colorWeight = Mathf.Lerp(baseline.colorWeight,Mathf.Min(baseline.colorWeight,far.colorWeight),t),
                    maxNormalAngle = Mathf.Lerp(baseline.maxNormalAngle,Mathf.Max(baseline.maxNormalAngle,far.maxNormalAngle),t),
                    maxColorError = Mathf.Lerp(baseline.maxColorError,Mathf.Max(baseline.maxColorError,far.maxColorError),t)
                };
            }
            return baseline;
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
            public int removedLoops, blockedLoops, sourceQuads;
            public float sourceDistance, normalError, colorError;
            public Vector4 colorMax, colorRms;
            public int evaluatedCandidates, selectedCandidate;
            public string reductionNote;
            public float allowedColorError, allowedNormalAngle, targetError, normalWeight, colorWeight;
            public int removedParts, removedPartTris;
            public float removedPartAreaFraction, removedPartMaxPixels;
            public bool budgetPriority, qualityLimitsExceeded;
            public int nativeProbes;
            public float sourceDistanceRms, normalRms, uvRms, silhouetteMean, silhouetteMax, selectionScore;
            public List<LodBudgetTriangleSimplifier.CandidateReport> budgetCandidates;
            public LodAttributeCorrection.Report attributeCorrection;
            public LodHardEdges.Report hardEdges;
            public LodScreenValidation.Report screenQuality;
            /// <summary>The LOD core's account of the level (null when the core did not make it).</summary>
            public LodLevel core;
        }

        internal class Result
        {
            public bool ok;
            public bool cancelled;
            public string error;
            public List<LodInfo> perLod = new List<LodInfo>();
            public List<GameObject> generatedObjects = new List<GameObject>();
        }

        internal static bool TryPrepareSources(UvToolContext ctx, LodReductionMode mode,
            out Dictionary<Mesh, LodSourceTopology> sources, out string error)
        {
            sources = new Dictionary<Mesh, LodSourceTopology>();
            error = null;
            if (mode == LodReductionMode.Triangles) return true;
            var imports = new Dictionary<string, object>();
            bool succeeded = false;
            UvProgress.Begin("Read original LOD polygons", cancelable: true);
            try
            {
                foreach (var entry in ctx.MeshEntries)
                {
                    if (!entry.include || entry.lodIndex != ctx.SourceLodIndex) continue;
                    var mesh = entry.repackedMesh ?? entry.originalMesh;
                    if (mesh == null || sources.ContainsKey(mesh)) continue;
                    if (UvProgress.CancelRequested) { error = SourcePreparationCancellationMessage; return false; }
                    UvProgress.Report(0, mesh.name);
                    if (!LodSourceTopology.TryLoad(entry, mesh, imports, out var source, out var reason))
                    { error = $"{mesh.name}: {reason}"; return false; }
                    sources.Add(mesh, source);
                }
                if (UvProgress.CancelRequested) { error = SourcePreparationCancellationMessage; return false; }
                if (sources.Count == 0) { error = "No source meshes found."; return false; }
                succeeded = true;
                return true;
            }
            finally { FinishPreparation(succeeded,error); }
        }

        internal static bool TryPrepareParts(UvToolContext ctx,LodSmallParts.Settings settings,
            out Dictionary<Mesh,LodSmallParts.Analysis> analyses,out string error)
        {
            analyses = new Dictionary<Mesh,LodSmallParts.Analysis>(); error = null;
            if (!settings.enabled) return true;
            if (!settings.IsValid) { error = "Invalid small-part settings"; return false; }
            var imports = new Dictionary<string,object>();
            bool succeeded = false;
            UvProgress.Begin("Analyze small LOD parts",cancelable:true);
            try
            {
                foreach (var entry in ctx.MeshEntries)
                {
                    var mesh = entry.repackedMesh ?? entry.originalMesh;
                    if (!entry.include || entry.lodIndex != ctx.SourceLodIndex || !mesh || analyses.ContainsKey(mesh)) continue;
                    UvProgress.Report(0,mesh.name);
                    analyses.Add(mesh,LodSmallParts.Analyze(entry,mesh,imports,() => UvProgress.CancelRequested));
                }
                if (UvProgress.CancelRequested) { error = "Small-part analysis cancelled."; analyses.Clear(); return false; }
                succeeded = true;
                return true;
            }
            catch (System.Exception ex) { error = ex.Message; analyses.Clear(); return false; }
            finally { FinishPreparation(succeeded,error); }
        }

        static void FinishPreparation(bool succeeded,string error)
        {
            if (UvProgress.CancelRequested) UvProgress.Cancel();
            else if (succeeded) UvProgress.End();
            else UvProgress.Fail(error ?? "LOD preparation failed.");
        }

        internal static Result Generate(UvToolContext ctx, int startLod, Options opts, Dictionary<Mesh, LodSourceTopology> prepared = null,
            Dictionary<Mesh,LodSmallParts.Analysis> partAnalyses = null, System.Func<bool> cancelled = null, bool replaceGenerated = false)
        {
            var result = new Result();
            if (ctx?.LodGroup == null) { result.error = "No LODGroup"; return result; }
            if (opts.ratios == null || opts.count <= 0) { result.error = "No ratios"; return result; }
            if (opts.count > opts.ratios.Length) { result.error = "Missing LOD ratios"; return result; }
            opts.firstGeneratedLod = startLod;
            if (opts.core.enabled)
            {
                // The core reads the triangle surface alone: none of the legacy reduction's settings or preparation apply.
                if (!opts.core.IsValid) { result.error = "Invalid LOD core settings"; return result; }
                if (!LodReducer.NativeReady(out string nativeReason)) { result.error = nativeReason; return result; }
                prepared = prepared ?? new Dictionary<Mesh, LodSourceTopology>();
                partAnalyses = partAnalyses ?? new Dictionary<Mesh, LodSmallParts.Analysis>();
            }
            else
            {
                if (opts.screenGuidedSelection || opts.farScreenBudget)
                {
                    if (opts.screenPixelsByLevel == null && opts.screenObjectPixels == 0) opts = WithScreenFootprints(opts,startLod);
                    if (opts.screenPixelsByLevel != null && opts.screenPixelsByLevel.Length < opts.count)
                    { result.error = "Missing per-LOD screen footprints"; return result; }
                    for (int i = 0; i < opts.count; i++)
                    {
                        int pixels = ForLevelScreenPixels(opts,i);
                        if (pixels < 16 || pixels > 248) { result.error = "LOD screen footprint must be between 16 and 248 pixels"; return result; }
                    }
                }
                if (opts.smallParts.enabled && !opts.smallParts.IsValid) { result.error = "Invalid small-part settings"; return result; }
                if (opts.levelQuality != null)
                {
                    if (opts.levelQuality.Length < opts.count) { result.error = "Missing per-LOD quality settings"; return result; }
                    for (int i = 0; i < opts.count; i++)
                        if (!opts.levelQuality[i].IsValid) { result.error = $"Invalid quality settings for LOD{startLod+i}"; return result; }
                }
                if (prepared == null && !TryPrepareSources(ctx, opts.reductionMode, out prepared, out result.error)) return result;
                if (partAnalyses == null && !TryPrepareParts(ctx,opts.smallParts,out partAnalyses,out result.error)) return result;
                if (opts.smallParts.enabled)
                    foreach (var analysis in partAnalyses.Values)
                        if (!analysis.Matches(analysis.source.data.source)) { result.error = "Small-part source geometry changed after preflight"; return result; }
            }

            var lgGo = ctx.LodGroup.gameObject;
            var sourceMeshes = new List<(MeshEntry entry, Mesh mesh)>();
            foreach (var e in ctx.MeshEntries)
            {
                if (!e.include || e.lodIndex != ctx.SourceLodIndex) continue;
                Mesh src = e.repackedMesh ?? e.originalMesh;
                if (src != null) sourceMeshes.Add((e, src));
            }
            if (sourceMeshes.Count == 0) { result.error = "No source meshes found"; return result; }

            var previousObjects = new List<GameObject>(ctx.GeneratedLodObjects);
            var previousOwnership = new Dictionary<GameObject,Mesh>(ctx.GeneratedLodMeshes);
            var previousEntries = new List<MeshEntry>(ctx.MeshEntries);
            Undo.IncrementCurrentGroup();
            int generationUndoGroup = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("Generate LODs");
            bool committed = false;
            var pendingMeshes = new List<Mesh>();
            UvProgress.Begin($"Generate LODs ({opts.count} levels)", cancelable: true);
            var validatedTriangles = new Dictionary<Mesh,(Mesh mesh,Options options)>(); // Borrowed meshes; Generate owns them.
            try
            {
                CheckGenerationCancellation(cancelled);
                if (PrefabUtility.IsPartOfPrefabInstance(lgGo))
                {
                    var outer = PrefabUtility.GetOutermostPrefabInstanceRoot(lgGo);
                    if (outer != null)
                    {
                        UvtLog.Info($"[LodPipelineOps] Unpacking prefab instance '{outer.name}' before LOD regeneration.");
                        PrefabUtility.UnpackPrefabInstance(outer, PrefabUnpackMode.Completely, InteractionMode.UserAction);
                    }
                }
                if (replaceGenerated) LodGroupUtility.ClearGeneratedLods(ctx, refreshContext: false);
                UvToolContext.CompactLodArray(ctx.LodGroup, removeEmptySlots: true);
                var newLods = new List<LOD>(ctx.LodGroup.GetLODs());
                // Where the model is culled today: the last appended level takes it over.
                int existingLods = newLods.Count;
                float cullHeight = existingLods > 0 ? newLods[existingLods - 1].screenRelativeTransitionHeight : 0;
                LodGroupUtility.NormalizeSingleLodTransitionForGeneration(newLods, startLod);
                RefuseForeignRenderers(newLods, startLod, opts.count);
                // The heights the group ends with, known before any level is made: a level's
                // size on screen where it starts to show is the height of the level before it.
                var plannedHeights = PlannedTransitions(newLods, cullHeight, startLod, opts.count);
                var coreChains = opts.core.enabled ? CoreChains(ctx, sourceMeshes, opts, startLod, plannedHeights, cancelled) : null;
                for (int lodIdx = 0; lodIdx < opts.count; lodIdx++)
                {
                    CheckGenerationCancellation(cancelled);
                    float ratio = opts.ratios[lodIdx];
                    // The core reads none of the legacy per-level settings (their arrays may be stale).
                    var levelOptions = coreChains != null ? opts : ForLevel(opts,lodIdx);
                    var settings = new MeshSimplifier.SimplifySettings
                    {
                        targetRatio  = ratio,
                        targetError  = levelOptions.targetError,
                        uv2Weight    = opts.uv2Weight,
                        normalWeight = levelOptions.normalWeight,
                        colorWeight  = levelOptions.colorWeight,
                        lockBorder   = opts.lockBorder,
                        preserveHardEdges = opts.preserveHardEdges && !levelOptions.screenBudget,
                        nativeHardEdgeConstraints = opts.nativeHardEdgeConstraints && !levelOptions.screenBudget && opts.reductionMode == LodReductionMode.Triangles && opts.prioritizeTriangleBudget,
                        uvChannel    = 1
                    };

                    float progress = (float)lodIdx / opts.count;
                    UvProgress.Report(progress,
                        $"LOD{startLod + lodIdx} (ratio {ratio:P0})");

                    var lodRenderers = new List<Renderer>();
                    int lodLevel = startLod + lodIdx;

                    var parentToContainer = new Dictionary<Transform, Transform>();

                    for (int sourceIdx = 0; sourceIdx < sourceMeshes.Count; sourceIdx++)
                    {
                        var (entry, srcMesh) = sourceMeshes[sourceIdx];
                        CheckGenerationCancellation(cancelled);
                        var coreLevel = coreChains?[sourceIdx].levels[lodIdx];
                        validatedTriangles.TryGetValue(srcMesh,out var previous);
                        // A candidate accepted under weaker native constraints must
                        // not bypass a later, stricter profile via color-only reuse.
                        Mesh previousValidated = levelOptions.targetError >= previous.options.targetError &&
                            levelOptions.normalWeight <= previous.options.normalWeight && levelOptions.colorWeight <= previous.options.colorWeight
                            ? previous.mesh : null;
                        var partPlan = new LodSmallParts.Plan();
                        LodSourceTopology retained = null;
                        var reductionSources = prepared;
                        var reductionMesh = srcMesh;
                        var reductionSettings = settings;
                        LodSmallParts.Analysis analysis = null;
                        if (coreLevel == null && partAnalyses.TryGetValue(srcMesh,out analysis))
                        {
                            float entryHeight = EntryHeight(plannedHeights, lodLevel);
                            if (levelOptions.screenGuidedSelection)
                                entryHeight = Mathf.Min(entryHeight,(float)levelOptions.screenObjectPixels/opts.smallParts.screenHeight);
                            float worldSize = ctx.LodGroup.size;
                            partPlan = LodSmallParts.Select(analysis,opts.smallParts,lodLevel,entryHeight,
                                ctx.PreviewMatrix(entry.renderer ? entry.renderer.transform : null),worldSize);
                            if (partPlan.removed.Count > 0)
                            {
                                retained = LodSmallParts.Retain(analysis,partPlan);
                                if (levelOptions.screenGuidedSelection && worldSize > 0)
                                {
                                    bool accepted;
                                    try
                                    {
                                        accepted = LodSmallParts.ScreenSafe(srcMesh,retained.data.source,!levelOptions.skipColorValidation,
                                            ctx.PreviewMatrix(entry.renderer ? entry.renderer.transform : null),
                                            entryHeight*opts.smallParts.screenHeight/worldSize,
                                            () => UvProgress.CancelRequested || cancelled?.Invoke() == true);
                                    }
                                    // ScreenSafe runs before the reducer's owning
                                    // finally; release here if validation throws.
                                    catch { Object.DestroyImmediate(retained.data.source); throw; }
                                    if (!accepted)
                                    {
                                        Object.DestroyImmediate(retained.data.source); retained = null;
                                        partPlan = new LodSmallParts.Plan { note = "Screen guide retained the proposed disconnected parts: visible detail or RGBA boundary loss exceeds 25%." };
                                    }
                                }
                            }
                            if (retained != null)
                            {
                                reductionMesh = retained.data.source;
                                reductionSettings.targetRatio = Mathf.Min(1,ratio*analysis.triangles/LodMeshData.TriangleCount(reductionMesh));
                                reductionSources = new Dictionary<Mesh,LodSourceTopology>(prepared) { [reductionMesh] = retained };
                                // Reusing a candidate with a different retained surface can reintroduce deleted parts.
                                previousValidated = null;
                            }
                        }
                        MeshSimplifier.SimplifyResult r;
                        LodLoopSimplifier.Result loop;
                        string reductionNote;
                        try
                        {
                            if (coreLevel != null)
                            {
                                r = CoreResult(coreChains[sourceIdx].source, coreLevel, srcMesh.name);
                                loop = null;
                                reductionNote = CoreNote(coreLevel);
                                // Lightmap seams were let go: the kept vertices carry their own source UV2, right
                                // within a chart and not across a collapsed seam, until Transfer rebuilds it.
                                if (opts.core.uv2Seams == LodUv2Seams.Free && coreChains[sourceIdx].source.Surface.uv2 != null)
                                    reductionNote += " Lightmap seams were not kept: run UV2 Transfer for this level before baking.";
                            }
                            else
                            {
                            levelOptions.bakedLightmapFields = levelOptions.screenBudget && levelOptions.correctSurfaceAttributes &&
                                TriCount(reductionMesh)*reductionSettings.targetRatio <= 512
                                ? LodLightmapFields.TryCapture(entry.renderer)?.fields : null;
                            r = Reduce(reductionMesh, reductionSettings, levelOptions, reductionSources, out loop, out reductionNote,previousValidated);
                            if (opts.prioritizeTriangleBudget && opts.reductionMode == LodReductionMode.LoopsThenTriangles &&
                                (!r.ok || r.simplifiedTriCount > Mathf.CeilToInt(TriCount(reductionMesh)*reductionSettings.targetRatio)))
                            {
                                if (r.simplifiedMesh) Object.DestroyImmediate(r.simplifiedMesh);
                                r = LodBudgetTriangleSimplifier.Simplify(reductionMesh,reductionSettings,levelOptions,out loop,out reductionNote,() => UvProgress.CancelRequested);
                                reductionNote = "Full-loop result missed the budget; triangle fallback from source. "+reductionNote;
                            }
                            if (r.ok && opts.preserveHardEdges)
                            {
                                var protection = new LodHardEdges(reductionMesh);
                                bool sourceFallback = r.hardEdges?.sourceFallback ?? false;
                                bool beltFallback = r.hardEdges?.beltFallback ?? false;
                                bool coarsened = opts.coarsenHardEdgeChains && opts.prioritizeTriangleBudget && opts.reductionMode == LodReductionMode.Triangles && r.hardEdges?.coarsenedPoints > 0;
                                r.hardEdges = MeasureResultProtection(protection,r.simplifiedMesh,r.hardEdges,coarsened);
                                r.hardEdges.sourceFallback = sourceFallback;
                                r.hardEdges.beltFallback = beltFallback;
                                r.hardEdges.screenBudgetRelaxed = levelOptions.screenBudget;
                                if (!r.hardEdges.Valid && !levelOptions.screenBudget)
                                {
                                    LodSurfaceValidation.Metrics restoredMetrics;
                                    try { restoredMetrics = LodSurfaceValidation.MeasureMeshes(reductionMesh,reductionMesh,reductionSettings,() => UvProgress.CancelRequested,ignoreDegenerateFaces:true); }
                                    catch { Object.DestroyImmediate(r.simplifiedMesh); throw; }
                                    Object.DestroyImmediate(r.simplifiedMesh);
                                    r.simplifiedMesh = Object.Instantiate(reductionMesh);
                                    r.draftUv = MeshUvState.IsDraft(reductionMesh); MeshUvState.SetDraft(r.simplifiedMesh,r.draftUv);
                                    r.simplifiedTriCount = TriCount(reductionMesh); r.resultError = 0;
                                    r.hardEdges = protection.Measure(r.simplifiedMesh); r.hardEdges.sourceFallback = true;
                                    loop = new LodLoopSimplifier.Result { metrics = restoredMetrics };
                                    reductionNote = "Hard edge / protected face / patch-interface validation rejected reduction; kept source mesh. ";
                                }
                                reductionNote += " "+r.hardEdges.Note;
                            }
                            }
                        }
                        catch (System.OperationCanceledException) { r = new MeshSimplifier.SimplifyResult { error = CancellationMessage }; loop = null; reductionNote = null; }
                        finally { if (retained != null) Object.DestroyImmediate(retained.data.source); }
                        if (r.simplifiedMesh) pendingMeshes.Add(r.simplifiedMesh);
                        CheckGenerationCancellation(cancelled);
                        if (partPlan.removed.Count > 0)
                            reductionNote = $"Removed {partPlan.removed.Count} disconnected parts ({partPlan.triangles} source tris, " +
                                $"{partPlan.area/analysis.area:P2} area, estimated ≤{partPlan.maxPixels:F2} px). Surface errors use retained LOD0. "+reductionNote;
                        else if (partPlan.note != null) reductionNote = partPlan.note+" "+reductionNote;
                        if (!r.ok)
                            throw new System.InvalidOperationException($"Failed on {srcMesh.name}: {r.error}");
                        if (coreLevel == null && partPlan.removed.Count == 0 && opts.reductionMode == LodReductionMode.Triangles &&
                            ((opts.prioritizeTriangleBudget && opts.preserveHardEdges) ||
                             (!opts.prioritizeTriangleBudget && !opts.skipColorValidation && levelOptions.maxColorError > 0)))
                            validatedTriangles[srcMesh] = (r.simplifiedMesh,levelOptions);

                        int sourceTriCount = TriCount(srcMesh);
                        float actualRatio = sourceTriCount > 0
                            ? (float)r.simplifiedTriCount / sourceTriCount : 1f;
                        int targetTris = Mathf.Max(1, Mathf.CeilToInt(sourceTriCount * ratio));
                        bool targetNotReached = r.simplifiedTriCount > targetTris;
                        if (coreLevel != null)
                        {
                            if (targetNotReached || coreLevel.overTolerance)
                                UvtLog.Warn($"[LodPipelineOps] LOD{lodLevel} of {srcMesh.name}: {reductionNote}");
                        }
                        else if (targetNotReached)
                            UvtLog.Warn($"[LodPipelineOps] LOD{lodLevel}: target ≈ {targetTris:N0} tris ({ratio:P1}), got {r.simplifiedTriCount:N0} ({actualRatio:P1}). " +
                                $"Target Error={levelOptions.targetError:G3}, achieved error={r.resultError:G3}, UV2 Weight={opts.uv2Weight:G3}, " +
                                $"Normal Weight={levelOptions.normalWeight:G3}, Max Color Error={levelOptions.maxColorError:G3}, Lock Border={opts.lockBorder}, Preserve Hard Edges={opts.preserveHardEdges}. Error / attribute constraints or topology prevent further reduction.");

                        string baseName = entry.fbxMesh != null ? entry.fbxMesh.name : srcMesh.name;
                        baseName = MeshNaming.StripPipelineSuffixes(baseName);
                        string meshName = baseName + "_LOD" + lodLevel;
                        r.simplifiedMesh.name = meshName;

                        UvtLog.Info($"[LodPipelineOps] {meshName}: {r.originalTriCount} → {r.simplifiedTriCount} tris ({actualRatio:P0})");

                        result.perLod.Add(new LodInfo
                        {
                            meshName = meshName,
                            simplifiedTris = r.simplifiedTriCount,
                            lodLevel = lodLevel,
                            targetRatio = ratio,
                            actualRatio = actualRatio,
                            targetTris = targetTris,
                            targetNotReached = targetNotReached,
                            removedLoops = loop?.removedLoops ?? 0,
                            blockedLoops = loop?.blockedLoops ?? 0,
                            sourceQuads = loop?.sourceQuads ?? 0,
                            sourceDistance = loop?.maxDistance ?? 0,
                            normalError = loop?.maxNormalAngle ?? 0,
                            colorError = loop?.maxColorError ?? 0,
                            colorMax = loop?.metrics.colorMax ?? Vector4.zero,
                            colorRms = loop?.metrics.ColorRms ?? Vector4.zero,
                            evaluatedCandidates = loop?.evaluatedCandidates ?? 1,
                            selectedCandidate = loop?.selectedCandidate ?? 1,
                            nativeProbes = loop?.nativeProbes ?? 0,
                            sourceDistanceRms = loop?.metrics.DistanceRms ?? 0,normalRms = loop?.metrics.NormalRms ?? 0,uvRms = loop?.metrics.UvRms ?? 0,
                            silhouetteMean = loop?.silhouetteMean ?? 0,silhouetteMax = loop?.silhouetteMax ?? 0,selectionScore = loop?.selectionScore ?? 0,
                            budgetCandidates = loop?.budgetCandidates,
                            attributeCorrection = loop?.attributeCorrection,
                            hardEdges = r.hardEdges,
                            screenQuality = loop?.screenQuality,
                            core = coreLevel,
                            reductionNote = reductionNote,
                            allowedColorError = opts.skipColorValidation ? 0 : levelOptions.maxColorError,
                            allowedNormalAngle = levelOptions.maxNormalAngle, targetError = levelOptions.targetError,
                            normalWeight = levelOptions.normalWeight, colorWeight = levelOptions.colorWeight,
                            removedParts = partPlan.removed.Count, removedPartTris = partPlan.triangles,
                            removedPartAreaFraction = analysis != null && analysis.area > 0 ? (float)(partPlan.area/analysis.area) : 0,
                            removedPartMaxPixels = partPlan.maxPixels,
                            budgetPriority = opts.prioritizeTriangleBudget && opts.reductionMode != LodReductionMode.FullLoops,
                            qualityLimitsExceeded = loop != null && ((!opts.skipColorValidation && levelOptions.maxColorError > 0 && loop.maxColorError > levelOptions.maxColorError) ||
                                (levelOptions.maxNormalAngle > 0 && loop.maxNormalAngle > levelOptions.maxNormalAngle))
                        });

                        if (entry.renderer != null)
                        {
                            var go = new GameObject(meshName);
                            Undo.RegisterCreatedObjectUndo(go, "Generate LOD");

                            Transform srcParent = entry.renderer.transform.parent;
                            Transform lodGroupTransform = ctx.LodGroup.transform;
                            Transform lodParent = srcParent != null && srcParent != lodGroupTransform
                                && parentToContainer.TryGetValue(srcParent, out var container) ? container : lodGroupTransform;
                            PlaceLikeSource(go.transform, entry.renderer.transform, lodParent);
                            parentToContainer[entry.renderer.transform] = go.transform;
                            Undo.RegisterCreatedObjectUndo(r.simplifiedMesh, "Generate LOD Mesh");
                            ctx.GeneratedLodMeshes[go] = r.simplifiedMesh;
                            var mf = go.AddComponent<MeshFilter>();
                            mf.sharedMesh = r.simplifiedMesh;
                            var mr = go.AddComponent<MeshRenderer>();
                            RendererSettings.Copy(entry.renderer, mr);

                            if (opts.progressiveScaleInLightmap && lodLevel > 0)
                            {
                                Undo.RecordObject(mr, "Set scaleInLightmap");
                                mr.scaleInLightmap = Mathf.Pow(0.5f, lodLevel);
                            }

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
                                    if (oldR != null && oldR.gameObject != null)
                                        Undo.DestroyObjectImmediate(oldR.gameObject);
                            newLods[lodLevel] = new LOD(newLods[lodLevel].screenRelativeTransitionHeight, lodRenderers.ToArray());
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
                ctx.LodGroup = LodGroupUtility.Rebuild(ctx.LodGroup.gameObject, newLods.ToArray());
                AssetDatabase.SaveAssets();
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
                if (UvProgress.CancelRequested) UvProgress.Cancel();
                else if (!committed) UvProgress.Fail(result.error);
                else UvProgress.End();
            }

            foreach (var (entry, srcMesh) in sourceMeshes)
            {
                if (entry.renderer == null) continue;
                if (!MeshNaming.HasLodSuffix(entry.renderer.name))
                {
                    Undo.RecordObject(entry.renderer.gameObject, "Rename LOD0");
                    string newName = entry.renderer.gameObject.name + "_LOD0";
                    UvtLog.Info($"[LodPipelineOps] Renamed source: {entry.renderer.gameObject.name} → {newName}");
                    entry.renderer.gameObject.name = newName;
                }
            }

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

        /// <summary>One source's levels from the LOD core, with the source read once to build them.</summary>
        internal sealed class CoreChain
        {
            public LodMeshSource source;
            public LodLevel[] levels;
        }

        static CoreChain[] CoreChains(UvToolContext ctx, List<(MeshEntry entry, Mesh mesh)> sources, Options opts, int startLod,
            float[] plannedHeights, System.Func<bool> cancelled)
        {
            var ratios = new float[opts.count];
            var heights = new float[opts.count];
            for (int i = 0; i < opts.count; i++)
            {
                ratios[i] = opts.ratios[i];
                heights[i] = EntryHeight(plannedHeights, startLod + i);
            }
            var chains = new CoreChain[sources.Count];
            var byMesh = new Dictionary<(Mesh, float), CoreChain>();
            for (int i = 0; i < sources.Count; i++)
            {
                CheckGenerationCancellation(cancelled);
                var (entry, mesh) = sources[i];
                float size = CoreObjectSize(ctx.LodGroup, entry.renderer);
                if (byMesh.TryGetValue((mesh, size), out chains[i])) continue;
                UvProgress.Report(0, $"LOD core: {mesh.name}");
                var source = new LodMeshSource(mesh);
                var settings = opts.core.Chain(ratios, heights, startLod, size);
                var clock = System.Diagnostics.Stopwatch.StartNew();
                var levels = RunCancellable(source.Surface, settings, mesh.name, cancelled);
                UvtLog.Info($"[LodPipelineOps] LOD core: {mesh.name} ({source.Surface.TriangleCount:N0} tris) → " +
                    string.Join(" / ", System.Array.ConvertAll(levels, l => l.triangles.ToString("N0"))) + $" in {clock.ElapsedMilliseconds} ms");
                chains[i] = byMesh[(mesh, size)] = new CoreChain { source = source, levels = levels };
            }
            return chains;
        }

        /// <summary>
        /// A chain on a worker (it touches no Unity object), the main thread meanwhile reporting
        /// progress and turning a cancel request into the chain's token, so Cancel stops it at
        /// its next run instead of after every level.
        /// </summary>
        static LodLevel[] RunCancellable(LodSurface surface, LodChainSettings settings, string name, System.Func<bool> cancelled)
        {
            using (var cancel = new System.Threading.CancellationTokenSource())
            {
                var chain = System.Threading.Tasks.Task.Run(() => LodChain.Run(surface, settings, cancel.Token));
                try
                {
                    while (!chain.Wait(50))
                    {
                        UvProgress.Report(-1, $"LOD core: {name}");
                        if (UvProgress.CancelRequested || cancelled?.Invoke() == true) cancel.Cancel();
                    }
                }
                catch (System.AggregateException failed)
                {
                    // Waited for to the end: the worker is over before the token is disposed.
                    if (failed.InnerException is System.OperationCanceledException) CheckGenerationCancellation(() => true);
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failed.InnerException ?? failed).Throw();
                }
                return chain.Result;
            }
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

        static MeshSimplifier.SimplifyResult CoreResult(LodMeshSource source, LodLevel level, string name)
        {
            var mesh = source.Build(level.mesh, name);
            return new MeshSimplifier.SimplifyResult
            {
                ok = true, simplifiedMesh = mesh,
                originalTriCount = level.sourceTriangles, simplifiedTriCount = level.triangles,
                resultError = level.error, draftUv = MeshUvState.IsDraft(mesh)
            };
        }

        /// <summary>A level's account in words: what it reached, its error, and what held it where it did not reach its ceiling.</summary>
        internal static string CoreNote(LodLevel level)
        {
            string error = level.pixel > 0
                ? $"error {level.error * 1000:0.##} mm ({level.ErrorPixels:0.##} px, allowed {level.tolerance / level.pixel:0.##} px)"
                : $"error {level.error * 1000:0.##} mm (allowed {level.tolerance * 1000:0.##} mm)";
            string note = $"{level.triangles:N0} of {level.ceiling:N0} tris, {error}.";
            if (level.triangles > level.ceiling || level.noLighter) note += $" Held by {CoreLimitName(level.limit)}.";
            if (level.unreduced) note += " No reduction stayed within the error as measured: the level keeps the source's surface.";
            else if (level.overTolerance) note += " Went past its error to reach the ceiling.";
            if (level.noLighter) note += " No lighter than the level before: that one stands at the shape's minimum for this error.";
            if (level.shapeEdges > 0) note += $" Shape edges kept: {level.shapeEdgesKept}/{level.shapeEdges}.";
            return note;
        }

        internal static string CoreLimitName(LodLimit limit)
        {
            switch (limit)
            {
                case LodLimit.Ceiling: return "its triangle ceiling";
                case LodLimit.Tolerance: return "the surface: fewer triangles would move it past the error";
                case LodLimit.ShapeEdge: return "shape edges";
                case LodLimit.Uv0Seam: return "texture (UV0) seams";
                case LodLimit.Uv2Seam: return "lightmap (UV2) seams";
                case LodLimit.ColorSeam: return "vertex colour seams";
                case LodLimit.MaterialBorder: return "material borders";
                default: return limit.ToString();
            }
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
        /// height of the level before it, 1 for the first. Small-part removal sizes a part there.
        /// </summary>
        internal static float EntryHeight(float[] plannedHeights, int lodLevel)
            => lodLevel > 0 && lodLevel - 1 < plannedHeights.Length ? plannedHeights[lodLevel - 1] : 1;

        /// <summary>
        /// A slot a run writes to is emptied first: its objects are destroyed. The context lists
        /// only renderers with a MeshFilter, so a level made of skinned meshes or billboards looks
        /// free to the tab; destroying it would lose what the tab cannot generate again.
        /// </summary>
        static void RefuseForeignRenderers(List<LOD> lods, int startLod, int count)
        {
            for (int level = startLod; level < startLod + count && level < lods.Count; level++)
            {
                if (level < 0 || lods[level].renderers == null) continue;
                foreach (var renderer in lods[level].renderers)
                    if (renderer != null && renderer.GetComponent<MeshFilter>() == null)
                        throw new System.InvalidOperationException($"LOD{level} holds '{renderer.name}' ({renderer.GetType().Name}), which has no MeshFilter: " +
                            "this tab generates static meshes only and would destroy it. Remove that level from the LODGroup or generate fewer levels.");
            }
        }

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

        static MeshSimplifier.SimplifyResult Reduce(Mesh mesh, MeshSimplifier.SimplifySettings settings, Options options,
            Dictionary<Mesh, LodSourceTopology> sources, out LodLoopSimplifier.Result loop, out string note,Mesh previousValidated = null)
        {
            loop = null; note = null;
            if (options.reductionMode != LodReductionMode.LoopsThenTriangles)
            {
                try { return ReduceOne(mesh, settings, options, sources, 0, out loop, out note,previousValidated); }
                catch (System.OperationCanceledException) { return new MeshSimplifier.SimplifyResult { error = CancellationMessage }; }
            }
            var best = new MeshSimplifier.SimplifyResult();
            int target = Mathf.Max(1, Mathf.CeilToInt(LodMeshData.TriangleCount(mesh) * settings.targetRatio));
            int count = Mathf.Clamp(options.candidateCount, 1, 5);
            var single = options; single.candidateCount = 1;
            try
            {
                for (int variant = 0; variant < count; variant++)
                {
                    UvProgress.Report(UvProgress.Current.fraction, $"{mesh.name}: variant {variant + 1}/{count}");
                    if (UvProgress.CancelRequested) return new MeshSimplifier.SimplifyResult { error = CancellationMessage };
                    var candidate = ReduceOne(mesh, settings, single, sources, variant, out var candidateLoop, out var candidateNote);
                    if (!candidate.ok) return candidate;
                    // Compare complete hybrid results, not only the intermediate loop meshes.
                    try { candidateLoop.metrics = LodSurfaceValidation.MeasureMeshes(mesh, candidate.simplifiedMesh, settings, () => UvProgress.CancelRequested); }
                    catch { UnityEngine.Object.DestroyImmediate(candidate.simplifiedMesh); throw; }
                    if (!best.ok || LodLoopSimplifier.BetterResult(candidateLoop, loop, target))
                    {
                        if (best.simplifiedMesh != null) UnityEngine.Object.DestroyImmediate(best.simplifiedMesh);
                        best = candidate; loop = candidateLoop; note = candidateNote;
                    }
                    else UnityEngine.Object.DestroyImmediate(candidate.simplifiedMesh);
                }
                loop.evaluatedCandidates = count;
                var chosen = best;
                best.simplifiedMesh = null; // Transfer ownership to Generate.
                return chosen;
            }
            catch (System.OperationCanceledException) { return new MeshSimplifier.SimplifyResult { error = CancellationMessage }; }
            finally { if (best.simplifiedMesh != null) UnityEngine.Object.DestroyImmediate(best.simplifiedMesh); }
        }

        static MeshSimplifier.SimplifyResult ReduceOne(Mesh mesh, MeshSimplifier.SimplifySettings settings, Options options,
            Dictionary<Mesh, LodSourceTopology> sources, int strategy, out LodLoopSimplifier.Result loop, out string note,Mesh previousValidated = null)
        {
            loop = null; note = null;
            if (options.reductionMode == LodReductionMode.Triangles)
            {
                if (options.prioritizeTriangleBudget)
                    return LodBudgetTriangleSimplifier.Simplify(mesh,settings,options,out loop,out note,() => UvProgress.CancelRequested,previousValidated);
                return LodValidatedTriangleSimplifier.Simplify(mesh,settings,options,out loop,out note,() => UvProgress.CancelRequested,previousValidated);
            }
            loop = LodLoopSimplifier.Simplify(sources[mesh], new LodLoopSimplifier.Settings
            {
                simplify = settings, maxNormalAngle = options.maxNormalAngle, maxColorError = options.maxColorError,
                skipColorValidation = options.skipColorValidation, candidateCount = options.candidateCount, strategyOffset = strategy
            }, () => UvProgress.CancelRequested, (index, count) => UvProgress.Report(UvProgress.Current.fraction, $"{mesh.name}: loop variant {index}/{count}"));
            if (!loop.ok) return new MeshSimplifier.SimplifyResult { error = loop.error };
            int originalCount = LodMeshData.TriangleCount(mesh), loopCount = LodMeshData.TriangleCount(loop.mesh);
            var result = new MeshSimplifier.SimplifyResult
            {
                ok = true, simplifiedMesh = loop.mesh, originalTriCount = originalCount,
                simplifiedTriCount = loopCount, resultError = loop.maxDistance, draftUv = MeshUvState.IsDraft(loop.mesh)
            };
            if (options.reductionMode != LodReductionMode.LoopsThenTriangles || loopCount <= Mathf.CeilToInt(originalCount * settings.targetRatio)) return result;
            var triangleSettings = settings;
            triangleSettings.targetRatio = Mathf.Clamp01(originalCount * settings.targetRatio / loopCount);
            var reduced = MeshSimplifier.Simplify(loop.mesh, triangleSettings);
            if (!reduced.ok) { note = $"Triangle stage skipped: {reduced.error}"; return result; }
            try
            {
                var metrics = LodSurfaceValidation.MeasureMeshes(mesh, reduced.simplifiedMesh, settings, () => UvProgress.CancelRequested);
                if (metrics.weightedError > settings.targetError || metrics.normalAngle > options.maxNormalAngle ||
                    (!options.skipColorValidation && metrics.colorError > options.maxColorError))
                {
                    UnityEngine.Object.DestroyImmediate(reduced.simplifiedMesh);
                    note = "Triangle stage rejected by LOD0 shape / attribute validation; kept full-loop result.";
                    return result;
                }
                UnityEngine.Object.DestroyImmediate(loop.mesh);
                loop.mesh = reduced.simplifiedMesh;
                loop.maxDistance = metrics.distance; loop.maxNormalAngle = metrics.normalAngle; loop.maxColorError = metrics.colorError;
                loop.metrics = metrics;
                reduced.originalTriCount = originalCount;
                reduced.resultError = metrics.distance;
                note = "Triangle stage applied; complete-loop constraint relaxed.";
                return reduced;
            }
            catch
            {
                UnityEngine.Object.DestroyImmediate(reduced.simplifiedMesh);
                UnityEngine.Object.DestroyImmediate(loop.mesh);
                throw;
            }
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

        static int TriCount(Mesh mesh)
        {
            if (mesh == null) return 0;
            return LodMeshData.TriangleCount(mesh);
        }
        static LodHardEdges.Report MeasureResultProtection(LodHardEdges protection,Mesh mesh,LodHardEdges.Report previous,bool coarsened)
        {
            if (coarsened) return protection.MeasureCoarsened(mesh,previous);
            return previous?.nativeConstraints == true ? protection.MeasureNative(mesh,previous.lockedChainRetry) : protection.Measure(mesh);
        }
    }
}
