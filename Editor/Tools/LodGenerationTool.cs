// LodGenerationTool.cs — the LOD Gen tab: levels made by the LOD core (Editor/Lod), every
// level from the source, its error from the screen, its triangle ratio a ceiling.
//
// Workflow: UV2 Transfer (Analyze → Weld → Repack → Transfer) → LOD Gen → shared Overwrite FBX
//
// Generate is a UiJob (LodPipelineOps.Job): the sources are read a mesh a step, the levels
// made on a worker (Cancel in the strip stops them), the objects and the LODGroup written in
// one Undo step at the end. Nothing is made before that step, so a cancelled run leaves the
// group as it was. What the tab shows of the group (its levels, the selection's LOD objects)
// is read on an event, never on a repaint.

using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEditor;

namespace SashaRX.UnityMeshLab
{
    [MeshLabTool("lod_generation", MeshLabLibraries.Simplification, MeshLabLibraries.Hierarchy, MeshLabLibraries.Assets)]
    internal sealed partial class LodGenerationTool : MeshLabTab, IUvToolWindowPreferences, IUvToolPreviewLod
    {
        public override string ToolName  => "LOD Gen";
        public override string ToolId    => "lod_generation";
        public override int    ToolOrder => 30;

        // ── Settings ──
        int generateLodCount = 2;
        LodPipelineOps.CoreOptions core = LodPipelineOps.CoreOptions.Default;
        float[] generateLodRatios = { 1f/3, 1f/9, 1f/27, 1f/81 };
        /// <summary>Each level's error in pixels at the height it starts to show.</summary>
        float[] generateLodPixelErrors = { 1, 1, 1, 1 };
        float generateReductionStep = 3;
        /// <summary>The source level is reduced too: its renderers take the reduced mesh, the levels are still made from the full one.</summary>
        bool reduceSource;
        float sourceRatio = DefaultSourceRatio;
        /// <summary>The reduced source level's error in pixels, with the object filling the screen's height.</summary>
        float sourcePixelError = DefaultSourcePixelError;
        const float DefaultSourceRatio = .75f, DefaultSourcePixelError = .5f, MinSourceRatio = .05f;

        // ── Result ──
        string lastGenerationError;
        UiState lastGenerationState;
        readonly List<GeneratedLodInfo> lastResults = new List<GeneratedLodInfo>();
        List<GameObject> generatedObjects => Context.GeneratedLodObjects;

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

        // ── What the tab shows of the group and the selection, read on an event ──
        struct LevelRow { public int lod, triangles, vertices; public bool source; }
        readonly List<LevelRow> levelRows = new List<LevelRow>();
        int baselineSourceTris, baselineStartLod;
        float baselineLastRatio = 1;
        bool groupStale = true;

        enum Found { Nothing, Siblings, Chains, Renderers }
        Found found;
        GameObject foundFor;
        List<(GameObject go, int lodIndex)> foundSiblings;
        readonly List<string> foundLines = new List<string>();
        bool selectionStale = true;

        // ── Lifecycle ──

        protected override void OnActivated()
        {
            groupStale = selectionStale = true;
            SelectionChanges(MarkSelectionStale, true);
            EditorApplication.hierarchyChanged += MarkAllStale;
        }

        // Leaving the tab stores the settings; a generation in flight goes on behind the next tab.
        protected override void OnDeactivating()
        {
            SelectionChanges(MarkSelectionStale, false);
            EditorApplication.hierarchyChanged -= MarkAllStale;
            SaveWindowPreferences();
            // The preview is only for showing the tab: it goes with it, and comes back when the tab shows again.
            StopPreview();
            previewStale = true;
        }

        protected override void OnClosing()
        {
            SelectionChanges(MarkSelectionStale, false);
            EditorApplication.hierarchyChanged -= MarkAllStale;
            StopPreview();
        }

        // Selection.selectionChanged is a static delegate field, not an event: set from a static method.
        static void SelectionChanges(System.Action handler, bool on)
        {
            Selection.selectionChanged -= handler;
            if (on) Selection.selectionChanged += handler;
        }

        // Another model: a generation for the old one stops, its report goes.
        public override void OnRefresh()
        {
            CancelJob();
            StopPreview();
            PreviewGroupChanged();
            lastGenerationError = null;
            lastResults.Clear();
            ValidateGeneratedObjects();
            groupStale = selectionStale = true;
        }

        void MarkSelectionStale()
        {
            selectionStale = true;
            Repaint();
        }

        void MarkAllStale()
        {
            groupStale = selectionStale = true;
            Repaint();
        }

        void ValidateGeneratedObjects()
        {
            if (Context == null) return;
            generatedObjects.RemoveAll(go => go == null);
            if (generatedObjects.Count == 0) lastResults.Clear();
        }

        // ── Preferences ──
        protected override string PreferencesSection => "LodGeneration";
        bool preferencesRestored;

        /// <summary>The tab's settings as kept between sessions, per project. <see cref="saved"/> tells a stored set from an empty one.</summary>
        [Serializable]
        sealed class SavedSettings
        {
            public bool saved;
            public float[] generateLodRatios;
            /// <summary>Each level's pixel error; an older store has none and takes its core pixel error for every level.</summary>
            public float[] generateLodPixelErrors;
            /// <summary>Live preview was turned off: an older store has the field false, so it stores the switch inverted.</summary>
            public bool previewOff;
            /// <summary>The source level's reduction; an older store has a ratio of zero and takes the defaults.</summary>
            public bool reduceSource;
            public float sourceRatio, sourcePixelError;
            public int generateLodCount;
            public float generateReductionStep;
            /// <summary>The core's settings were stored: an older store has none and takes the defaults.</summary>
            public bool coreSaved;
            public float coreShapeAngle, corePixelError, coreAllowance;
            public int coreScreenHeight, coreFreeShapeEdgesFrom;
            public bool coreReachRatio;
            public LodUv2Seams coreUv2Seams;
            /// <summary>The defaults the core's settings were stored under: 2 frees shape edges from LOD1 (before: LOD2).</summary>
            public int coreVersion;
        }

        const int CoreSettingsVersion = 3;

        /// <summary>
        /// Takes the settings kept from the last session, once, when the tab is first drawn. A
        /// tool driven without the window (a test) keeps its defaults and stores nothing.
        /// </summary>
        void RestorePreferences()
        {
            if (preferencesRestored) return;
            preferencesRestored = true;
            var saved = LoadPreferences<SavedSettings>();
            if (!saved.saved) return;
            if (ValidRatios(saved.generateLodRatios, generateLodRatios.Length)) generateLodRatios = saved.generateLodRatios;
            generateLodCount = Mathf.Clamp(saved.generateLodCount, 1, 4);
            generateReductionStep = MeshLabWindowPreferences.Clamp(saved.generateReductionStep, 2, 8, generateReductionStep);
            if (saved.coreSaved) core = RestoredCore(saved);
            generateLodPixelErrors = RestoredPixelErrors(saved.generateLodPixelErrors, core.pixelError, generateLodPixelErrors.Length);
            livePreview = !saved.previewOff;
            reduceSource = saved.reduceSource;
            if (saved.sourceRatio > 0)
            {
                sourceRatio = MeshLabWindowPreferences.Clamp(saved.sourceRatio, MinSourceRatio, 1, DefaultSourceRatio);
                sourcePixelError = MeshLabWindowPreferences.Clamp(saved.sourcePixelError, MinPixelError, MaxPixelError, DefaultSourcePixelError);
            }
        }

        /// <summary>The levels' pixel errors as stored, each kept in the slider's range; missing ones take <paramref name="fallback"/>.</summary>
        internal static float[] RestoredPixelErrors(float[] saved, float fallback, int count)
        {
            var errors = new float[count];
            for (int i = 0; i < count; i++)
                errors[i] = MeshLabWindowPreferences.Clamp(saved != null && i < saved.Length ? saved[i] : fallback, MinPixelError, MaxPixelError, 1);
            return errors;
        }

        const float MinPixelError = .25f, MaxPixelError = 8;

        static LodPipelineOps.CoreOptions RestoredCore(SavedSettings saved)
        {
            var defaults = LodPipelineOps.CoreOptions.Default;
            var restored = defaults;
            restored.shapeAngle = MeshLabWindowPreferences.Clamp(saved.coreShapeAngle, 5, 90, defaults.shapeAngle);
            restored.pixelError = MeshLabWindowPreferences.Clamp(saved.corePixelError, .25f, 8, defaults.pixelError);
            restored.allowance = MeshLabWindowPreferences.Clamp(saved.coreAllowance, 1, 4, defaults.allowance);
            restored.screenHeight = Mathf.Clamp(saved.coreScreenHeight, 240, 4320);
            // Stored under the older default (LOD2), the setting takes the new one; a later store keeps the user's.
            restored.freeShapeEdgesFrom = saved.coreVersion >= 2
                ? Mathf.Clamp(saved.coreFreeShapeEdgesFrom, 0, 8) : defaults.freeShapeEdgesFrom;
            // Stored before the setting existed, it takes its default (on).
            restored.reachRatio = saved.coreVersion >= 3 ? saved.coreReachRatio : defaults.reachRatio;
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
            SavePreferences(new SavedSettings {
                saved = true,
                generateLodRatios = generateLodRatios,
                generateLodCount = generateLodCount,
                generateReductionStep = generateReductionStep,
                generateLodPixelErrors = generateLodPixelErrors,
                previewOff = !livePreview,
                reduceSource = reduceSource, sourceRatio = sourceRatio, sourcePixelError = sourcePixelError,
                coreSaved = true,
                coreShapeAngle = core.shapeAngle, corePixelError = core.pixelError, coreAllowance = core.allowance,
                coreScreenHeight = core.screenHeight, coreFreeShapeEdgesFrom = core.freeShapeEdgesFrom,
                coreUv2Seams = core.uv2Seams, coreReachRatio = core.reachRatio, coreVersion = CoreSettingsVersion,
            });
        }

        // ── Drawing ──

        public override void OnDrawSidebar()
        {
            RestorePreferences();
            var ctx = Context;
            if (ctx == null || ctx.LodGroup == null)
            {
                DrawNoGroup();
                return;
            }
            if (groupStale) ReadGroup();

            UiSection.Gap();
            DrawLevels();
            UiSection.Gap();
            EditorGUI.BeginChangeCheck();
            DrawRatios();
            UiSection.Gap();
            DrawCoreSettings();
            if (EditorGUI.EndChangeCheck()) MarkPreviewStale();
            PreviewWhenStale();
            UiSection.Gap();
            int startLod = baselineStartLod;
            string blocked = JobBlockedBy ?? (baselineSourceTris == 0 ? "The source LOD has no mesh to reduce" : null);
            if (UiActions.Primary($"Generate LOD{startLod}–LOD{startLod + generateLodCount - 1}",
                    "Write the levels into the LODGroup: the ones the live preview made for these settings, else made now in the " +
                    "background (Cancel in the strip below). The levels this tab made before are replaced; Undo takes the run back.", blocked))
                Later(StartGenerate);
            UiStatus.Message(lastGenerationState, lastGenerationError);
            if (lastResults.Count > 0 || generatedObjects.Count > 0)
            {
                UiSection.Gap();
                DrawResult();
            }
        }

        public override IEnumerable<UvCanvasView.FillModeEntry> GetFillModes()
        {
            yield return new UvCanvasView.FillModeEntry { name = "Shells" };
        }

        // ── No LODGroup: what the selection offers ──

        void DrawNoGroup()
        {
            if (selectionStale) ReadSelection();
            switch (found)
            {
                case Found.Siblings:
                    if (UiEmptyState.Draw("LOD objects found",
                            $"'{foundFor.name}' has LOD siblings named _LOD{{N}}. Create a LODGroup over them to generate more levels.",
                            "Create LODGroup", "Make a LODGroup on the objects' parent with each object at its LOD, with Undo."))
                        Later(CreateFromSiblings);
                    foreach (string line in foundLines) UiStatus.Note(line);
                    break;
                case Found.Chains:
                    if (UiEmptyState.Draw("Several LOD chains",
                            "Select a mesh of one chain to make its LODGroup, or gather every chain into one LODGroup by the _LOD{N} names.",
                            "Add LOD Group", AddByNameTooltip))
                        Later(CreateByName);
                    AddLodGroupOptions.DrawCheck();
                    break;
                case Found.Renderers:
                    if (UiEmptyState.Draw("No LODGroup",
                            "The selection has renderers but no LOD siblings. Add LOD Group gathers them into one LODGroup.",
                            "Add LOD Group", AddByNameTooltip))
                        Later(CreateByName);
                    AddLodGroupOptions.DrawCheck();
                    break;
                default:
                    UiEmptyState.Draw("No model selected",
                        "Select a LODGroup in the UV2 Transfer tab, or an object named with a LOD suffix (MyObject_LOD0) to find its LOD siblings.");
                    break;
            }
        }

        const string AddByNameTooltip = "Names ending _LOD{N} go to LOD N, the rest of a chain to LOD0; a mesh with fewer LODs than the group " +
            "(none, or a chain that ends early) stays out of it or fills the levels it misses (the switch); LODGroups below are replaced, their levels kept. With Undo.";

        // Read once after the selection or the hierarchy changed, never on a repaint.
        void ReadSelection()
        {
            selectionStale = false;
            foundFor = Selection.activeGameObject;
            foundSiblings = null;
            foundLines.Clear();
            found = Found.Nothing;
            if (foundFor == null) return;
            var siblings = LodGroupUtility.FindLodSiblings(foundFor);
            if (siblings != null && siblings.Count > 0)
            {
                found = Found.Siblings;
                foundSiblings = siblings;
                foreach (var (go, lodIndex) in siblings)
                {
                    var renderers = go.GetComponentsInChildren<Renderer>();
                    int tris = 0;
                    foreach (var r in renderers)
                    {
                        var mf = r.GetComponent<MeshFilter>();
                        tris += GetTriangleCount(mf != null ? mf.sharedMesh : null);
                    }
                    foundLines.Add($"LOD{lodIndex}: {go.name} ({renderers.Length} renderer{(renderers.Length != 1 ? "s" : "")}, {tris:N0} tris)");
                }
            }
            else if (LodGroupUtility.HasAmbiguousLodChains(foundFor)) found = Found.Chains;
            else if (foundFor.GetComponentInChildren<Renderer>() != null) found = Found.Renderers;
        }

        void CreateFromSiblings()
        {
            if (foundSiblings == null || foundSiblings.Count == 0) return;
            var lodGroup = CreateLodGroupStatic(foundSiblings);
            if (lodGroup == null) return;
            Context.Refresh(lodGroup);
            UvtLog.Info($"[LOD Gen] Created LODGroup on '{lodGroup.gameObject.name}' with {foundSiblings.Count} LODs.");
            MarkAllStale();
        }

        void CreateByName()
        {
            var selected = foundFor;
            if (selected == null) return;
            bool everyLevel = AddLodGroupOptions.NoLodsInEveryLevel;
            var lodGroup = LodHierarchy.CreateByName(selected, everyLevel, out int levels, out int removed, out int withoutLods,
                out int shortChains, out int chainsLeftOut, out int turnedOff);
            if (lodGroup == null) return;
            Context.Refresh(lodGroup);
            UvtLog.Info($"[LOD Gen] Created LODGroup on '{selected.name}': {levels} LOD level(s) by name" +
                (removed > 0 ? $", {removed} LODGroup(s) below replaced" : "") +
                AddLodGroupOptions.Words(withoutLods, shortChains, chainsLeftOut, turnedOff, everyLevel) + ".");
            MarkAllStale();
        }

        // ── The group's levels ──

        /// <summary>
        /// The group's levels as the tab shows them, and where Generate starts: after the last level
        /// with a mesh that this tab did not make (the levels it made are replaced by the next run, so
        /// they neither move the start nor clamp the ratio sliders). Read on an event, not a repaint.
        /// </summary>
        internal void ReadGroup()
        {
            groupStale = false;
            PreviewGroupChanged();
            levelRows.Clear();
            GetGenerationBaseline(out baselineSourceTris, out baselineStartLod, out baselineLastRatio);
            var ctx = Context;
            for (int li = 0; li < ctx.LodCount; li++)
            {
                var entries = ctx.ForLod(li);
                if (entries.Count == 0) continue;
                var row = new LevelRow { lod = li, source = li == ctx.SourceLodIndex };
                foreach (var e in entries)
                {
                    Mesh m = e.repackedMesh ?? e.originalMesh ?? e.fbxMesh;
                    if (m == null) continue;
                    row.triangles += GetTriangleCount(m);
                    row.vertices += m.vertexCount;
                }
                levelRows.Add(row);
            }
        }

        // Generate replaces the objects owned by this context. They must not
        // change the next run's level numbers or clamp its ratio sliders.
        internal void GetGenerationBaseline(out int sourceTris, out int startLod, out float lastRatio)
        {
            var ctx = Context;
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
                    // A source level reduced before: the ratios are shares of the full mesh behind it, as the run reads them.
                    if (li == ctx.SourceLodIndex && e.repackedMesh == null) m = LodSourceReductions.FullOf(e.originalMesh) ?? m;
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

        void DrawLevels() => UiSection.Draw("Levels", () =>
        {
            int sourceTris = 0;
            foreach (var row in levelRows) if (row.source) sourceTris = row.triangles;
            foreach (var row in levelRows)
            {
                float share = sourceTris > 0 ? (float)row.triangles / sourceTris : 1f;
                string text = $"LOD{row.lod}: {row.triangles:N0} tris, {row.vertices:N0} verts" + (row.source ? " (source)" : $" ({share:P0})");
                UiStatus.Line(row.source ? UiState.Ok : UiState.NotRun, text,
                    row.source ? "The levels are reduced from this one." : "A level of the group, as it is now.");
            }
        }, "The LODGroup's levels now, triangles and vertices of each.");

        // ── Ratios ──

        void DrawRatios()
        {
            NormalizeRatios();
            UiSection.Draw($"Generate LOD{baselineStartLod}+", DrawRatioFields,
                "How many levels, and for each the most triangles it may keep and the error it may make.");
        }

        /// <summary>
        /// Each ratio below the last kept level's and below the one before it. Run whether or not
        /// the box is open: a folded box must not leave the ratios of another group's baseline.
        /// </summary>
        void NormalizeRatios()
        {
            float lastRatio = baselineLastRatio;
            if (lastRatio < 1f)
                for (int i = 0; i < generateLodCount && i < generateLodRatios.Length; i++)
                    if (generateLodRatios[i] >= lastRatio && lastRatio > 0.01f)
                        generateLodRatios[i] = lastRatio / Mathf.Pow(generateReductionStep, i + 1);
            for (int i = 0; i < generateLodCount && i < generateLodRatios.Length; i++)
            {
                float maxRatio = MaxRatio(i, lastRatio);
                if (generateLodRatios[i] > maxRatio) generateLodRatios[i] = maxRatio / generateReductionStep;
            }
        }

        float MaxRatio(int i, float lastRatio)
        {
            float maxRatio = i == 0 ? lastRatio * 0.99f : generateLodRatios[i - 1] * 0.99f;
            return maxRatio < 0.001f ? 0.001f : maxRatio;
        }

        void DrawRatioFields()
        {
            float lastRatio = baselineLastRatio;
            generateLodCount = UiFields.IntSlider("Count", "How many levels to make after the last one kept.", generateLodCount, 1, 4);
            DrawPreviewChoice(generateLodCount);
            DrawSourceReduction();
            generateReductionStep = UiFields.Slider("Reduction per LOD", "How many times fewer triangles each level may keep than the one before.",
                generateReductionStep, 2, 8, "Set", $"Set every ratio to {generateReductionStep:F1}× fewer triangles than the level before.", out bool setRatios);
            if (setRatios) generateLodRatios = SteppedRatios(lastRatio, generateReductionStep, 4);
            NormalizeRatios();

            for (int i = 0; i < generateLodCount && i < generateLodRatios.Length; i++)
            {
                float maxRatio = MaxRatio(i, lastRatio);
                if (generateLodRatios[i] > maxRatio) generateLodRatios[i] = maxRatio / generateReductionStep;
                generateLodRatios[i] = UiFields.Slider($"LOD{baselineStartLod + i} ratio",
                    "The most triangles the level keeps, as a share of the source's: a ceiling. The level stops earlier where its pixel error allows no more.",
                    generateLodRatios[i], 0.001f, maxRatio);
                UiStatus.Note($"at most {Mathf.RoundToInt(baselineSourceTris * generateLodRatios[i]):N0} tris ({generateLodRatios[i]:P1} of the source)");
                generateLodPixelErrors[i] = UiFields.Slider($"LOD{baselineStartLod + i} pixel error",
                    "How far the level may move the surface, in pixels of the screen below, at the height it starts to show. " +
                    "One pixel is not seen; more makes the level lighter. A level never takes less than the one before.",
                    generateLodPixelErrors[i], MinPixelError, MaxPixelError);
                DrawPreviewLine(i);
            }
        }

        /// <summary>The source level's own reduction: off by default, the source stays as it is.</summary>
        void DrawSourceReduction()
        {
            int sourceLod = Context != null ? Context.SourceLodIndex : 0;
            if (baselineStartLod != sourceLod + 1)
            {
                UiStatus.Line(UiState.NotRun, $"LOD{sourceLod} is not reduced: kept levels stand between it and the generated ones",
                    $"Reduce LOD{sourceLod} works when the generated levels follow it directly.");
                return;
            }
            reduceSource = UiFields.Check($"Reduce LOD{sourceLod}", $"Make LOD{sourceLod} lighter too: its renderers take the reduced mesh " +
                "(saved into the FBX like any edit), and the other levels are still made from the full mesh. Off, a reduction made before is undone.",
                reduceSource);
            if (!reduceSource) return;
            sourceRatio = UiFields.Slider($"LOD{sourceLod} ratio", $"The most triangles LOD{sourceLod} keeps, as a share of the full mesh's: a ceiling. " +
                "It stops earlier where its pixel error allows no more.", sourceRatio, MinSourceRatio, 1);
            UiStatus.Note($"at most {Mathf.RoundToInt(baselineSourceTris * sourceRatio):N0} tris ({sourceRatio:P1} of the full mesh)");
            sourcePixelError = UiFields.Slider($"LOD{sourceLod} pixel error", $"How far LOD{sourceLod} may move the surface, in pixels of the screen below, " +
                "with the object filling the screen's height: the closest it is ever seen. Below one pixel it is not seen.",
                sourcePixelError, MinPixelError, MaxPixelError);
            DrawPreviewLine(-1);
        }

        /// <summary>The core's settings: the error in pixels, what counts as a shape edge, lightmap seams; the rest under Fine-tuning.</summary>
        void DrawCoreSettings()
        {
            UiSection.Draw("Reduction", () =>
            {
                core.shapeAngle = UiFields.Slider("Shape angle", "Faces meeting at more than this angle (degrees) make a shape edge, " +
                    "which levels keep while it is larger than the error.", core.shapeAngle, 5, 90);
                core.uv2Seams = UiFields.Choice("UV2 seams", "Keep: lightmap seams hold like texture seams, the level's UV2 stays the source's. " +
                    "Free: levels go lighter across them; run UV2 Transfer for each level before baking.", core.uv2Seams);
                core.reachRatio = UiFields.Check("Reach ratio", "A level more than 1.5× its ratio lets go what holds it, one thing at a time " +
                    "and only within its allowance: small parts, vertex colour seams, UV2 seams, texture seams, then shape edges. " +
                    "The result says what each level let go. Off: every seam stays and the level says what holds it.", core.reachRatio);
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
            }, "How the levels are reduced: every level from the source, its error from the screen, its ratio a ceiling. Each level's pixel error is set above.");
        }

        // ── Result ──

        void DrawResult() => UiSection.Draw("Result", () =>
        {
            foreach (var r in lastResults) DrawCoreResult(r);
            // One label: with a report shown this read "Clear Results" and still deleted the levels.
            if (generatedObjects.Count > 0 &&
                UiActions.Button("Delete Generated LODs", "Removes the levels this tab generated from the LODGroup and destroys their objects " +
                    "and meshes (Undo brings them back). The report goes with them.", UiRole.Danger, JobBlockedBy))
                Later(ClearGeneratedLods);
            UiStatus.Note("Save into the FBX with the footer below: Overwrite FBX or Export New FBX.");
        });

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
            if (Context == null) return;
            LodGroupUtility.ClearGeneratedLods(Context);
            lastResults.Clear();
            lastGenerationError = null;
            MarkAllStale();
            SceneView.RepaintAll();
        }

        // ── Generate ──

        void StartGenerate()
        {
            if (Context?.LodGroup == null) return;
            lastGenerationError = null;
            var job = JobFromPreview() ?? GenerateJob(baselineStartLod);
            if (job != null) Run(job);
            Repaint();
        }

        /// <summary>
        /// The generation as a job, or null (the reason in the tab's message) when there is nothing
        /// to generate. A level the tab made before is replaced, so the run starts where those
        /// levels began.
        /// </summary>
        internal UiJob GenerateJob(int startLod)
        {
            var ctx = Context;
            if (ctx?.LodGroup == null) return null;
            lastGenerationError = null;
            if (generatedObjects.Count > 0) GetGenerationBaseline(out _, out startLod, out _);
            var job = LodPipelineOps.Job(ctx, startLod, BuildGenerationOptions(startLod), replaceGenerated: true, Finish, out string error);
            if (job == null) Report(UiState.Error, error);
            return job;
        }

        void Finish(UiJobOutcome outcome, LodPipelineOps.Result result, Exception failed)
        {
            groupStale = true;
            MarkPreviewStale();
            if (outcome == UiJobOutcome.Done && result != null && result.ok)
            {
                lastResults.Clear();
                foreach (var info in result.perLod)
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
            else if (outcome == UiJobOutcome.Cancelled || result != null && result.cancelled)
                Report(UiState.Warning, "Generation cancelled: the LODGroup is as it was.");
            else
                Report(UiState.Error, failed?.Message ?? result?.error ?? "Generation failed.");
            SceneView.RepaintAll();
            Repaint();
        }

        void Report(UiState state, string error)
        {
            lastGenerationState = state;
            lastGenerationError = error;
            if (string.IsNullOrEmpty(error)) return;
            if (state == UiState.Error) UvtLog.Error($"[GenerateLOD] {error}");
            else UvtLog.Warn($"[GenerateLOD] {error}");
        }

        LodPipelineOps.Options BuildGenerationOptions(int startLod) => new LodPipelineOps.Options
        {
            count = generateLodCount, ratios = generateLodRatios, firstGeneratedLod = startLod, core = core,
            pixelErrors = generateLodPixelErrors,
            reduceSource = reduceSource && Context != null && startLod == Context.SourceLodIndex + 1, sourceRatio = sourceRatio, sourcePixelError = sourcePixelError
        };

        internal static float[] SteppedRatios(float sourceRatio,float reduction,int count)
        {
            var ratios = new float[count];
            for (int i = 0; i < count; i++) ratios[i] = sourceRatio/Mathf.Pow(reduction,i+1);
            return ratios;
        }

        // ── LOD siblings ──

        /// <summary>
        /// Given a GameObject whose name ends with a LOD suffix (e.g. Gazebo_LOD0), the sibling
        /// GameObjects that share its base name with other LOD indices; null when the name has no
        /// LOD suffix. A LODGroup holds at most eight levels: indices outside that are left out.
        /// </summary>
        internal static List<(GameObject go, int lodIndex)> FindLodSiblings(GameObject go) => LodGroupUtility.FindLodSiblings(go);
        internal static LODGroup CreateLodGroupStatic(List<(GameObject go, int lodIndex)> siblings) => LodGroupUtility.CreateLodGroupStatic(siblings);
        internal static void NormalizeSingleLodTransitionForGeneration(List<LOD> lods, int startLod) => LodGroupUtility.NormalizeSingleLodTransitionForGeneration(lods, startLod);
        internal static LODGroup CreateLodGroupFromRenderers(GameObject root) => LodGroupUtility.CreateLodGroupFromRenderers(root);

        static int GetTriangleCount(Mesh mesh)
        {
            if (mesh == null) return 0;
            return LodMeshData.TriangleCount(mesh);
        }
    }
}
