// LodPipelineOps.cs — Shared LOD generation used by LodGenerationTool and
// PrefabBuilderTool's Build Pipeline: every level from the LOD core (LodChain),
// prefab unpacking, LODGroup rebuild, scaleInLightmap propagation and MeshEntry
// registration, so both tools run identical logic.

using System.Collections.Generic;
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
            public bool progressiveScaleInLightmap;
            public int firstGeneratedLod;
            public CoreOptions core;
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

            internal static CoreOptions Default => new CoreOptions
            {
                shapeAngle = LodFeatures.Settings.Default.shapeAngle,
                pixelError = 1, screenHeight = 1080, allowance = 2, uv2Seams = LodUv2Seams.Keep,
                freeShapeEdgesFrom = 2
            };

            internal bool IsValid => shapeAngle > 0 && shapeAngle < 180 && allowance >= 1 && freeShapeEdgesFrom >= 0 &&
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
                settings.freeShapeEdgesFrom = freeShapeEdgesFrom;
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
        }

        internal static Result Generate(UvToolContext ctx, int startLod, Options opts, System.Func<bool> cancelled = null, bool replaceGenerated = false)
        {
            var result = new Result();
            if (ctx?.LodGroup == null) { result.error = "No LODGroup"; return result; }
            if (opts.ratios == null || opts.count <= 0) { result.error = "No ratios"; return result; }
            if (opts.count > opts.ratios.Length) { result.error = "Missing LOD ratios"; return result; }
            if (!opts.core.IsValid) { result.error = "Invalid LOD core settings"; return result; }
            if (!LodReducer.NativeReady(out string nativeReason)) { result.error = nativeReason; return result; }
            opts.firstGeneratedLod = startLod;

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
                var coreChains = CoreChains(ctx, sourceMeshes, opts, startLod, plannedHeights, cancelled);
                for (int lodIdx = 0; lodIdx < opts.count; lodIdx++)
                {
                    CheckGenerationCancellation(cancelled);
                    float ratio = opts.ratios[lodIdx];
                    UvProgress.Report((float)lodIdx / opts.count, $"LOD{startLod + lodIdx} (ratio {ratio:P0})");

                    var lodRenderers = new List<Renderer>();
                    int lodLevel = startLod + lodIdx;
                    var parentToContainer = new Dictionary<Transform, Transform>();

                    for (int sourceIdx = 0; sourceIdx < sourceMeshes.Count; sourceIdx++)
                    {
                        var (entry, srcMesh) = sourceMeshes[sourceIdx];
                        CheckGenerationCancellation(cancelled);
                        var chain = coreChains[sourceIdx];
                        var coreLevel = chain.levels[lodIdx];
                        string baseName = MeshNaming.StripPipelineSuffixes(entry.fbxMesh != null ? entry.fbxMesh.name : srcMesh.name);
                        string meshName = baseName + "_LOD" + lodLevel;
                        // Owned from here: destroyed in the finally unless the run commits.
                        var mesh = chain.source.Build(coreLevel.mesh, meshName);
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
                        UvtLog.Info($"[LodPipelineOps] {meshName}: {sourceTriCount} → {coreLevel.triangles} tris ({actualRatio:P0})");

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
                            var go = new GameObject(meshName);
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
