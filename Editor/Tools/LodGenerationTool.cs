// LodGenerationTool.cs — LOD generation by the LOD core (Editor/Lod): every level from
// the source, its error from the screen, its triangle ratio a ceiling.
//
// Workflow: UV2 Transfer (Analyze → Weld → Repack → Transfer) → LOD Gen → shared Overwrite FBX

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEditor;

namespace SashaRX.UnityMeshLab
{
    [MeshLabTool("lod_generation", MeshLabLibraries.Simplification, MeshLabLibraries.Hierarchy, MeshLabLibraries.Assets)]
    public class LodGenerationTool : IUvTool, IUvToolWindowPreferences
    {
        UvToolContext ctx;
        UvCanvasView canvas;
        Action requestRepaint;

        public string ToolName  => "LOD Gen";
        public string ToolId    => "lod_generation";
        public int    ToolOrder => 30;

        public Action RequestRepaint { set => requestRepaint = value; }

        int generateLodCount = 2;
        // The LOD core (Editor/Lod) reduces by default; the older reducer stays behind a switch until it goes.
        LodPipelineOps.CoreOptions core = LodPipelineOps.CoreOptions.Default;
        float[] generateLodRatios = { 1f/3, 1f/9, 1f/27, 1f/81 };
        float generateReductionStep = 3;
        string lastGenerationError;
        List<GeneratedLodInfo> lastResults = new List<GeneratedLodInfo>();
        List<GameObject> generatedObjects => ctx.GeneratedLodObjects;
        int cachedLodSelectionId = -1;
        int cachedRendererSelectionId = -1;
        List<(GameObject go, int lodIndex, int rendererCount, int triangleCount)> cachedDetectedLods =
            new List<(GameObject, int, int, int)>();
        bool cachedSelectionHasRenderers;


        struct GeneratedLodInfo
        {
            public string meshName;
            public int simplifiedTris;
            public int lodLevel;
            public float targetRatio;
            public float actualRatio;
            public int targetTris;
            public bool targetNotReached;
            public string reductionNote;
            /// <summary>The core's account of the level.</summary>
            public LodLevel core;
        }

        public void OnActivate(UvToolContext ctx, UvCanvasView canvas)
        {
            this.ctx = ctx;
            this.canvas = canvas;
        }

        public void OnDeactivate() { SaveWindowPreferences(); SceneView.RepaintAll(); }

        // ── Preferences ──
        const string PreferencesSection = "LodGeneration";
        bool preferencesRestored;

        /// <summary>The tab's settings as kept between sessions, per project. <see cref="saved"/> tells a stored set from an empty one.</summary>
        [Serializable]
        sealed class SavedSettings
        {
            public bool saved;
            public float[] generateLodRatios;
            public int generateLodCount;
            public float generateReductionStep;
            /// <summary>The core's settings were stored: an older store has none and takes the defaults.</summary>
            public bool coreSaved;
            public float coreShapeAngle, corePixelError, coreAllowance;
            public int coreScreenHeight, coreFreeShapeEdgesFrom;
            public LodUv2Seams coreUv2Seams;
        }

        /// <summary>
        /// Takes the settings kept from the last session, once, when the tab is first drawn. A
        /// tool driven without the window (a test, another tab embedding its panels) keeps its
        /// defaults and stores nothing.
        /// </summary>
        void RestorePreferences()
        {
            if (preferencesRestored) return;
            preferencesRestored = true;
            var saved = MeshLabWindowPreferences.Load<SavedSettings>(PreferencesSection);
            if (!saved.saved) return;
            if (ValidRatios(saved.generateLodRatios, generateLodRatios.Length)) generateLodRatios = saved.generateLodRatios;
            generateLodCount = Mathf.Clamp(saved.generateLodCount, 1, 4);
            generateReductionStep = MeshLabWindowPreferences.Clamp(saved.generateReductionStep, 2, 8, generateReductionStep);
            if (saved.coreSaved) core = RestoredCore(saved);
        }

        static LodPipelineOps.CoreOptions RestoredCore(SavedSettings saved)
        {
            var defaults = LodPipelineOps.CoreOptions.Default;
            var restored = defaults;
            restored.shapeAngle = MeshLabWindowPreferences.Clamp(saved.coreShapeAngle, 5, 90, defaults.shapeAngle);
            restored.pixelError = MeshLabWindowPreferences.Clamp(saved.corePixelError, .25f, 8, defaults.pixelError);
            restored.allowance = MeshLabWindowPreferences.Clamp(saved.coreAllowance, 1, 4, defaults.allowance);
            restored.screenHeight = Mathf.Clamp(saved.coreScreenHeight, 240, 4320);
            restored.freeShapeEdgesFrom = Mathf.Clamp(saved.coreFreeShapeEdgesFrom, 0, 8);
            restored.uv2Seams = MeshLabWindowPreferences.ValidEnum(saved.coreUv2Seams, defaults.uv2Seams);
            return restored;
        }

        /// <summary>Ratios as the sliders can leave them: the count the tab uses, each in (0, 1].</summary>
        internal static bool ValidRatios(float[] ratios, int count)
        {
            if (ratios == null || ratios.Length != count) return false;
            foreach (float ratio in ratios)
                if (float.IsNaN(ratio) || ratio <= 0 || ratio > 1) return false;
            return true;
        }

        public void SaveWindowPreferences()
        {
            if (!preferencesRestored) return;
            MeshLabWindowPreferences.Save(PreferencesSection, new SavedSettings {
                saved = true,
                generateLodRatios = generateLodRatios,
                generateLodCount = generateLodCount,
                generateReductionStep = generateReductionStep,
                coreSaved = true,
                coreShapeAngle = core.shapeAngle, corePixelError = core.pixelError, coreAllowance = core.allowance,
                coreScreenHeight = core.screenHeight, coreFreeShapeEdgesFrom = core.freeShapeEdgesFrom,
                coreUv2Seams = core.uv2Seams,
            });
        }

        void ValidateGeneratedObjects()
        {
            for (int i = generatedObjects.Count - 1; i >= 0; i--)
                if (generatedObjects[i] == null)
                    generatedObjects.RemoveAt(i);
            if (generatedObjects.Count == 0)
                lastResults.Clear();
        }

        public void OnRefresh()
        {
            lastGenerationError = null;
            ValidateGeneratedObjects();
            lastResults.Clear();
            cachedLodSelectionId = -1;
            cachedRendererSelectionId = -1;
            cachedDetectedLods.Clear();
            cachedSelectionHasRenderers = false;
        }

        public void OnDrawSidebar()
        {
            RestorePreferences();
            ValidateGeneratedObjects();
            EditorGUILayout.Space(8);
            EditorGUILayout.LabelField("LOD Generation", EditorStyles.boldLabel);
            EditorGUILayout.Space(4);

            DrawDetectAndCreate(ctx);
            if (ctx.LodGroup == null) return;

            DrawWorkflowHint();
            DrawExistingLodTable();
            DrawSettingsPanel(ctx);
            DrawResultsAndClear();
        }

        // ── Detect / create LODGroup section ──
        // Used by both the standalone LOD Gen tab AND Prefab Builder's right
        // panel (when no LODGroup is selected, both surfaces should show the
        // "Create LODGroup" affordance instead of an empty Settings panel).
        internal void DrawDetectAndCreate(UvToolContext sharedCtx)
        {
            if (sharedCtx == null) return;
            ctx = sharedCtx;
            if (sharedCtx.LodGroup != null) return;

            var selected = Selection.activeGameObject;
            var siblings = FindLodSiblings(selected);
            if (siblings != null && siblings.Count > 0)
            {
                RefreshDetectedLodCache(selected, siblings);
                EditorGUILayout.HelpBox("LOD objects detected — create a LODGroup to continue.", MessageType.Info);
                EditorGUILayout.Space(4);
                EditorGUILayout.LabelField("Detected LODs", EditorStyles.boldLabel);
                foreach (var (go, lodIndex, rendererCount, triangleCount) in cachedDetectedLods)
                {
                    EditorGUILayout.LabelField(
                        $"  LOD{lodIndex}: {go.name}  ({rendererCount} renderer{(rendererCount != 1 ? "s" : "")}, {triangleCount:N0} tris)",
                        EditorStyles.miniLabel);
                }
                EditorGUILayout.Space(6);
                var bgc = GUI.backgroundColor;
                GUI.backgroundColor = new Color(.4f, .8f, .4f);
                if (GUILayout.Button("Create LODGroup", GUILayout.Height(28)))
                    CreateLodGroup(siblings);
                GUI.backgroundColor = bgc;
            }
            else if (LodGroupUtility.HasAmbiguousLodChains(selected))
            {
                EditorGUILayout.HelpBox("Multiple LOD chains detected. Select a mesh from the chain to create its LODGroup, " +
                    "or gather every chain into one LODGroup here by the _LOD{N} names.", MessageType.Info);
                EditorGUILayout.Space(6);
                DrawAddLodGroupByNameButton(selected);
            }
            else if (selected != null && SelectionHasRenderers(selected))
            {
                EditorGUILayout.HelpBox(
                    "No LOD siblings detected, but child renderers found.\n" +
                    "Add LOD Group gathers them into one LODGroup: names ending _LOD{N} go to LOD N, the rest to LOD0; " +
                    "LODGroups below are replaced.",
                    MessageType.Info);
                EditorGUILayout.Space(6);
                DrawAddLodGroupByNameButton(selected);
            }
            else
            {
                EditorGUILayout.HelpBox(
                    "Assign a LODGroup in the UV2 Transfer tab first.\n" +
                    "Or select a GameObject with a LOD suffix (e.g. MyObject_LOD0) to auto-detect LOD siblings.",
                    MessageType.Info);
            }
        }

        void DrawAddLodGroupByNameButton(GameObject selected)
        {
            var bgc = GUI.backgroundColor;
            GUI.backgroundColor = new Color(.4f, .8f, .4f);
            if (GUILayout.Button("Add LOD Group", GUILayout.Height(28)))
            {
                var lodGroup = LodHierarchy.CreateByName(selected, out int levels, out int removed);
                if (lodGroup != null)
                {
                    ctx.Refresh(lodGroup);
                    requestRepaint?.Invoke();
                    UvtLog.Info($"[LOD Gen] Created LODGroup on '{selected.name}': {levels} LOD level(s) by name" +
                        (removed > 0 ? $", {removed} LODGroup(s) below replaced." : "."));
                }
            }
            GUI.backgroundColor = bgc;
        }

        void DrawWorkflowHint()
        {
            bool hasRepack = ctx.MeshEntries.Any(e => e.repackedMesh != null);
            if (!hasRepack)
            {
                EditorGUILayout.HelpBox(
                    "LODs can be generated at any point. For levels that share the source's lightmap UVs:\n" +
                    "1. UV2 Transfer: Analyze → Weld → Repack → Transfer\n" +
                    "2. LOD Gen: Generate new LODs\n" +
                    "3. Overwrite FBX below (saves everything)",
                    MessageType.Info);
            }
        }

        void DrawExistingLodTable()
        {
            int sourceTris = 0;
            EditorGUILayout.LabelField("Existing LODs", EditorStyles.boldLabel);
            for (int li = 0; li < ctx.LodCount; li++)
            {
                var ee = ctx.ForLod(li);
                if (ee.Count == 0) continue;
                int lodTris = 0, lodVerts = 0;
                foreach (var e in ee)
                {
                    Mesh m = e.repackedMesh ?? e.originalMesh ?? e.fbxMesh;
                    if (m == null) continue;
                    lodTris += GetTriangleCount(m);
                    lodVerts += m.vertexCount;
                }
                if (li == ctx.SourceLodIndex) sourceTris = lodTris;
                bool isSrc = li == ctx.SourceLodIndex;
                string prefix = isSrc ? "► " : "  ";
                float pct = sourceTris > 0 ? (float)lodTris / sourceTris * 100f : 100f;
                EditorGUILayout.LabelField(
                    $"{prefix}LOD{li}: {lodTris:N0} tris  {lodVerts:N0} verts  ({pct:F0}%)",
                    isSrc ? EditorStyles.boldLabel : EditorStyles.miniLabel);
            }
        }

        // ── Settings panel ──
        // Renders the LOD-count slider, per-target ratio sliders, simplifier
        // weights, and the Generate button. Designed for embedding into the
        // standalone LOD Gen tab AND Prefab Builder's right column.
        // The caller passes the active context so the tool's own ctx
        // reference is retargeted before the Generate action fires.
        internal void DrawSettingsPanel(UvToolContext sharedCtx)
        {
            if (sharedCtx == null) return;
            ctx = sharedCtx;
            if (ctx.LodGroup == null)
            {
                DrawDetectAndCreate(ctx);
                return;
            }
            GetGenerationBaseline(out int sourceTris, out int startLod, out float lastRatio);
            DrawSettingsPanel(sourceTris, startLod, lastRatio);
        }

        // Generate replaces the objects owned by this context. They must not
        // change the next run's level numbers or clamp its ratio sliders.
        internal void GetGenerationBaseline(out int sourceTris, out int startLod, out float lastRatio)
        {
            sourceTris = 0;
            int lastExistingLod = -1, lastLodTris = 0;
            var generated = new HashSet<GameObject>(generatedObjects);
            for (int li = 0; li < ctx.LodCount; li++)
            {
                int tris = 0;
                bool hasExistingMesh = false;
                foreach (var e in ctx.ForLod(li))
                {
                    if (e.renderer != null && generated.Contains(e.renderer.gameObject)) continue;
                    Mesh m = e.repackedMesh ?? e.originalMesh ?? e.fbxMesh;
                    if (m == null) continue;
                    hasExistingMesh = true;
                    tris += GetTriangleCount(m);
                }
                if (!hasExistingMesh) continue;
                lastExistingLod = li;
                lastLodTris = tris;
                if (li == ctx.SourceLodIndex) sourceTris = tris;
            }
            startLod = lastExistingLod + 1;
            lastRatio = sourceTris > 0 && lastExistingLod > ctx.SourceLodIndex
                ? (float)lastLodTris / sourceTris : 1f;
        }

        void DrawSettingsPanel(int sourceTris, int startLod, float lastRatio)
        {
            EditorGUILayout.Space(8);
            EditorGUILayout.LabelField($"Generate LOD{startLod}+", EditorStyles.boldLabel);

            generateLodCount = EditorGUILayout.IntSlider("Count", generateLodCount, 1, 4);
            generateReductionStep = EditorGUILayout.Slider("Reduction per LOD",generateReductionStep,2,8);
            if (GUILayout.Button($"Set {generateReductionStep:F1}× reduction each level"))
                generateLodRatios = SteppedRatios(lastRatio,generateReductionStep,4);

            if (lastRatio < 1f)
            {
                for (int i = 0; i < generateLodCount && i < generateLodRatios.Length; i++)
                {
                    if (generateLodRatios[i] >= lastRatio && lastRatio > 0.01f)
                        generateLodRatios[i] = lastRatio / Mathf.Pow(generateReductionStep, i + 1);
                }
            }

            for (int i = 0; i < generateLodCount && i < generateLodRatios.Length; i++)
            {
                float maxRatio = i == 0 ? lastRatio * 0.99f : generateLodRatios[i - 1] * 0.99f;
                if (maxRatio < 0.001f) maxRatio = 0.001f;
                if (generateLodRatios[i] > maxRatio) generateLodRatios[i] = maxRatio / generateReductionStep;

                int targetLod = startLod + i;
                generateLodRatios[i] = EditorGUILayout.Slider(
                    $"  LOD{targetLod}", generateLodRatios[i], 0.001f, maxRatio);
                int estTris = Mathf.RoundToInt(sourceTris * generateLodRatios[i]);
                EditorGUILayout.LabelField($"      target ≈ {estTris:N0} tris ({generateLodRatios[i] * 100f:F0}% of source)", EditorStyles.miniLabel);
                EditorGUILayout.LabelField("      a ceiling: the level stops earlier where its pixel error allows no more", EditorStyles.miniLabel);
            }

            DrawCoreSettings();
            DrawGenerateButton(startLod);
        }

        void DrawGenerateButton(int startLod)
        {
            EditorGUILayout.Space(6);
            var bg = GUI.backgroundColor;
            GUI.backgroundColor = new Color(.7f, .4f, .95f);
            // One operation at a time: a run in another tab holds the working meshes Generate reads.
            using (new EditorGUI.DisabledScope(UvProgress.IsActive))
                if (GUILayout.Button($"Generate LOD{startLod}–LOD{startLod + generateLodCount - 1}", GUILayout.Height(30)) && ConfirmPrefabUnpack())
                    ExecGenerateLods(startLod);
            GUI.backgroundColor = bg;
        }

        /// <summary>The core's settings: the error in pixels, what counts as a shape edge, lightmap seams; the rest under Fine-tuning.</summary>
        void DrawCoreSettings()
        {
            UiSection.Draw("Reduction", () =>
            {
                core.pixelError = UiFields.Slider("Pixel error", "How far a level may move the surface, in pixels of the screen below, " +
                    "at the height the level starts to show. One pixel is not seen; more makes far levels lighter.", core.pixelError, .25f, 8);
                core.shapeAngle = UiFields.Slider("Shape angle", "Faces meeting at more than this angle (degrees) make a shape edge, " +
                    "which levels keep while it is larger than the error.", core.shapeAngle, 5, 90);
                core.uv2Seams = UiFields.Choice("UV2 seams", "Keep: lightmap seams hold like texture seams, the level's UV2 stays the source's. " +
                    "Free: levels go lighter across them; run UV2 Transfer for each level before baking.", core.uv2Seams);
                var defaults = LodPipelineOps.CoreOptions.Default;
                bool isDefault = core.screenHeight == defaults.screenHeight && Mathf.Approximately(core.allowance, defaults.allowance) &&
                    core.freeShapeEdgesFrom == defaults.freeShapeEdgesFrom;
                if (UiSection.Tuning("LodGen.CoreTuning", isDefault, () =>
                    {
                        core.screenHeight = defaults.screenHeight; core.allowance = defaults.allowance;
                        core.freeShapeEdgesFrom = defaults.freeShapeEdgesFrom;
                    }))
                {
                    core.screenHeight = UiFields.Int("Screen height", "The screen the pixel error is counted on, in pixels.", core.screenHeight);
                    core.screenHeight = Mathf.Clamp(core.screenHeight, 240, 4320);
                    core.allowance = UiFields.Slider("Allowance", "How far past its error a level may go to reach its triangle ratio " +
                        "(2: twice). A level that needs more stops at its error and says what holds it.", core.allowance, 1, 4);
                    core.freeShapeEdgesFrom = UiFields.IntSlider("Free shape edges from", "From this LOD on, shape edges go where they alone " +
                        "hold a level above its ratio; its error still bounds the shape. 0: never.", core.freeShapeEdgesFrom, 0, 8);
                }
            }, "How the levels are reduced: every level from the source, its error from the screen, its ratio a ceiling.");
        }

        /// <summary>
        /// Generate adds objects under the LODGroup, which a prefab instance does not take, so it
        /// unpacks the outermost instance completely. That loses the link of the whole instance
        /// (a level or a set the model is nested in), so the user is asked first.
        /// </summary>
        bool ConfirmPrefabUnpack()
        {
            var root = ctx.LodGroup ? ctx.LodGroup.gameObject : null;
            if (root == null || !PrefabUtility.IsPartOfPrefabInstance(root)) return true;
            var outer = PrefabUtility.GetOutermostPrefabInstanceRoot(root);
            if (outer == null) return true;
            return EditorUtility.DisplayDialog("Unpack the prefab instance?",
                $"'{root.name}' is part of the prefab instance '{outer.name}'. Generated LODs are new objects under it, which a prefab instance does not take: " +
                $"'{outer.name}' is unpacked completely first and loses its link to the prefab, with everything nested in it.\n\n" +
                "Undo restores the instance together with the generation.", "Unpack and generate", "Cancel");
        }

        void DrawResultsAndClear()
        {
            if (!string.IsNullOrEmpty(lastGenerationError)) EditorGUILayout.HelpBox(lastGenerationError, MessageType.Warning);
            if (lastResults.Count == 0 && generatedObjects.Count == 0) return;

            if (lastResults.Count > 0)
            {
                EditorGUILayout.Space(6);
                EditorGUILayout.LabelField("Generated", EditorStyles.boldLabel);
                foreach (var r in lastResults) DrawCoreResult(r);
            }

            EditorGUILayout.Space(4);
            var bgClear = GUI.backgroundColor;
            GUI.backgroundColor = new Color(.9f, .3f, .3f);
            // One label: with a report shown this read "Clear Results" and still deleted the levels.
            if (GUILayout.Button(new GUIContent("Delete Generated LODs", "Removes the levels this tab generated from the LODGroup and destroys their objects and meshes (Undo brings them back). The report goes with them."), GUILayout.Height(20)))
                ClearGeneratedLods();
            GUI.backgroundColor = bgClear;
        }


        /// <summary>
        /// A core level's account: its state, triangles against its ceiling, and the note that
        /// says what held it where it stopped above its ceiling.
        /// </summary>
        static void DrawCoreResult(GeneratedLodInfo r)
        {
            var level = r.core;
            UiStatus.Line(CoreState(level), $"LOD{r.lodLevel}: {r.meshName}: {level.triangles:N0} tris ({r.actualRatio:P0} of the source)",
                $"Ceiling {level.ceiling:N0} tris; {level.runs} runs, {level.milliseconds:0} ms.");
            if (!string.IsNullOrEmpty(r.reductionNote)) UiStatus.Note(r.reductionNote);
        }

        /// <summary>
        /// A core level's state: Error when it is the source's surface, Warning when it stopped
        /// above its ceiling, went past its error or is no lighter than the level before.
        /// </summary>
        internal static UiState CoreState(LodLevel level)
        {
            if (level.unreduced) return UiState.Error;
            if (level.triangles > level.ceiling || level.noLighter || level.overTolerance) return UiState.Warning;
            return UiState.Ok;
        }

        /// <summary>
        /// A level asked to be well below its source that kept nearly all of it: the reducer
        /// returned the source, or was held to it. A target of 90% or more is not such a level.
        /// </summary>
        internal static bool NearlyUnreduced(float actualRatio, float targetRatio) => actualRatio >= .95f && targetRatio < .9f;

        internal void ClearGeneratedLods()
        {
            LodGroupUtility.ClearGeneratedLods(ctx);
            lastResults.Clear();
            requestRepaint?.Invoke();
        }

        void ExecGenerateLods(int startLod)
        {
            if (ctx.LodGroup == null) return;
            lastGenerationError = null;
            if (generatedObjects.Count > 0)
            {
                GetGenerationBaseline(out _, out startLod, out _);
            }
            lastResults.Clear();

            var opts = BuildGenerationOptions(startLod);

            var result = LodPipelineOps.Generate(ctx, startLod, opts, replaceGenerated: true);
            if (!result.ok)
            {
                lastGenerationError = result.error;
                if (result.cancelled) UvtLog.Warn($"[GenerateLOD] {result.error}");
                else UvtLog.Error($"[GenerateLOD] {result.error}");
                requestRepaint?.Invoke();
                return;
            }

            foreach (var info in result.perLod)
            {
                lastResults.Add(new GeneratedLodInfo
                {
                    meshName = info.meshName,
                    simplifiedTris = info.simplifiedTris,
                    lodLevel = info.lodLevel,
                    targetRatio = info.targetRatio,
                    actualRatio = info.actualRatio,
                    targetTris = info.targetTris,
                    targetNotReached = info.targetNotReached,
                    reductionNote = info.reductionNote,
                    core = info.core
                });
            }
            requestRepaint?.Invoke();
        }

        LodPipelineOps.Options BuildGenerationOptions(int startLod) => new LodPipelineOps.Options
        {
            count = generateLodCount, ratios = generateLodRatios, firstGeneratedLod = startLod, core = core
        };

        internal static float[] SteppedRatios(float sourceRatio,float reduction,int count)
        {
            var ratios = new float[count];
            for (int i = 0; i < count; i++) ratios[i] = sourceRatio/Mathf.Pow(reduction,i+1);
            return ratios;
        }

        public void OnDrawToolbarExtra() { }

        public void OnDrawStatusBar() { }
        public void OnDrawCanvasOverlay(UvCanvasView canvas, float cx, float cy, float sz) { }

        public IEnumerable<UvCanvasView.FillModeEntry> GetFillModes()
        {
            yield return new UvCanvasView.FillModeEntry { name = "Shells" };
        }

        public void OnSceneGUI(SceneView sv) { }

        // ── Auto-detect LOD siblings ──

        // LODGroup supports at most eight levels; reject name-derived indices outside that range.
        /// <summary>
        /// Given a GameObject whose name ends with a LOD suffix (e.g. Gazebo_LOD0),
        /// find all sibling GameObjects under the same parent that share the same
        /// base name but with different LOD indices. Returns null if the name doesn't
        /// match the LOD pattern.
        /// </summary>
        internal static List<(GameObject go, int lodIndex)> FindLodSiblings(GameObject go) => LodGroupUtility.FindLodSiblings(go);
        internal static LODGroup CreateLodGroupStatic(List<(GameObject go, int lodIndex)> siblings) => LodGroupUtility.CreateLodGroupStatic(siblings);
        internal static void NormalizeSingleLodTransitionForGeneration(List<LOD> lods, int startLod) => LodGroupUtility.NormalizeSingleLodTransitionForGeneration(lods, startLod);
        internal static LODGroup CreateLodGroupFromRenderers(GameObject root) => LodGroupUtility.CreateLodGroupFromRenderers(root);

        void CreateLodGroup(List<(GameObject go, int lodIndex)> siblings)
        {
            var lodGroup = CreateLodGroupStatic(siblings);
            ctx.Refresh(lodGroup);
            requestRepaint?.Invoke();

            UvtLog.Info($"[LOD Gen] Created LODGroup on '{lodGroup.gameObject.name}' with {siblings.Count} LODs.");
        }

        void RefreshDetectedLodCache(GameObject selected, List<(GameObject go, int lodIndex)> siblings)
        {
            int selectionId = selected != null ? selected.GetInstanceID() : -1;
            if (selectionId == cachedLodSelectionId && cachedDetectedLods.Count == siblings.Count)
                return;

            cachedLodSelectionId = selectionId;
            cachedDetectedLods.Clear();
            foreach (var (go, lodIndex) in siblings)
            {
                var renderers = go.GetComponentsInChildren<Renderer>();
                int tris = 0;
                foreach (var r in renderers)
                {
                    var mf = r.GetComponent<MeshFilter>();
                    tris += GetTriangleCount(mf != null ? mf.sharedMesh : null);
                }
                cachedDetectedLods.Add((go, lodIndex, renderers.Length, tris));
            }
        }

        bool SelectionHasRenderers(GameObject selected)
        {
            int selectionId = selected != null ? selected.GetInstanceID() : -1;
            if (selectionId != cachedRendererSelectionId)
            {
                cachedRendererSelectionId = selectionId;
                cachedSelectionHasRenderers = selected != null && selected.GetComponentInChildren<Renderer>() != null;
            }
            return cachedSelectionHasRenderers;
        }

        static int GetTriangleCount(Mesh mesh)
        {
            if (mesh == null) return 0;
            return LodMeshData.TriangleCount(mesh);
        }
    }
}
