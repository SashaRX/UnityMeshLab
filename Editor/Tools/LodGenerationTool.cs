// LodGenerationTool.cs — the LOD Gen tab: levels made by the LOD core (Editor/Lod), every
// level from the source, its error from the screen, its triangle ratio a ceiling.
//
// The user's order is the tab's: what the LODGroup holds (Levels), the new levels with a live preview
// (LodGenerationTool.Preview.cs), Generate, and what came of it (Result). Overwrite FBX and Export New
// FBX below save the levels; a level that belongs to the model already is made again by starting at it.
//
// Generate is a UiJob (LodPipelineOps.Job): the sources are read a mesh a step, the levels
// made on a worker (Cancel in the strip stops them), the objects and the LODGroup written in
// one Undo step at the end. Nothing is made before that step, so a cancelled run leaves the
// group as it was. What the tab shows of the group (its levels, the selection's LOD objects)
// is read on an event, never on a repaint.

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEditor;
using UnityEditor.SceneManagement;

namespace SashaRX.UnityMeshLab
{
    [MeshLabTool("lod_generation", MeshLabLibraries.Simplification, MeshLabLibraries.Hierarchy, MeshLabLibraries.Assets)]
    internal sealed partial class LodGenerationTool : MeshLabTab, IUvToolWindowPreferences, IUvToolPreviewLod, IUvToolSave
    {
        public override string ToolName  => "LOD Gen";
        public override string ToolId    => "lod_generation";
        public override int    ToolOrder => 30;

        // ── Settings ──
        int generateLodCount = 2;
        LodPipelineOps.CoreOptions core = LodPipelineOps.CoreOptions.Default;
        /// <summary>
        /// Each level's triangle limit as a share of the level the run starts after (<see cref="LimitsAfter"/>); of the
        /// source while the model holds no other level.
        /// </summary>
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
        /// <summary>The source objects the last run gave the suffix _LOD0, as the Result box says it; null for none.</summary>
        string lastRenamed;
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
        internal struct LevelRow { public int lod, triangles, vertices; public bool source, made; }
        readonly List<LevelRow> levelRows = new List<LevelRow>();
        /// <summary>The first level the run makes: <see cref="baselineFreeLod"/>, or an earlier one the user starts at.</summary>
        int baselineSourceTris, baselineStartLod;
        /// <summary>
        /// The furthest level the run can start at: the first after those the model holds, or where the last run started
        /// when a run before it made the levels between.
        /// </summary>
        int baselineFreeLod;
        float baselineLastRatio = 1;
        bool groupStale = true;
        /// <summary>
        /// Where the runs of a LODGroup start, by its object: what the user chose, or where the last run started. After a
        /// save the generated levels belong to the model, and the button still makes the same levels again.
        /// </summary>
        readonly Dictionary<int, KeptStart> startByGroup = new Dictionary<int, KeptStart>();
        /// <summary>A start, and the renderers that stood at other levels then: one of them at the start now, and the number means another level.</summary>
        sealed class KeptStart
        {
            internal int lod;
            internal HashSet<int> elsewhere;
        }
        /// <summary>The group's switching heights as they are, and as they are after the run (read on a layout event).</summary>
        float[] groupHeights, plannedHeights;
        /// <summary>The group holds levels this tab made; it stands in a prefab, whose save would lose their meshes; its source level is a reduced one.</summary>
        bool holdsGenerated, inPrefab, sourceReduced;
        /// <summary>One Generate: the settings its levels were made with (<see cref="AddSettings"/>).</summary>
        sealed class MadeRun { internal float[] settings; }
        /// <summary>
        /// The run that made each level in the scene, by the level's object: an Undo or another model shown in between
        /// neither loses nor mixes them.
        /// </summary>
        readonly Dictionary<int, MadeRun> runOf = new Dictionary<int, MadeRun>();
        /// <summary>The run in flight, and the last one whose levels the group holds (null: none).</summary>
        MadeRun running, lastRun;
        /// <summary>
        /// The last run's first level as it stands now, and the first level after what stands before it. They differ where
        /// a level in between was deleted: the next run fills that place, it does not leave it empty.
        /// </summary>
        int lastRunStart, lastRunAfter;
        /// <summary>What making the LODGroup left out, for the group it was made on.</summary>
        string createdWords;
        LODGroup createdGroup;

        enum Found { Nothing, Siblings, Chains, Renderers }
        Found found;
        GameObject foundFor;
        List<(GameObject go, int lodIndex)> foundSiblings;
        readonly List<string> foundLines = new List<string>();
        // LODGroups below the selection, which Create LODGroup replaces by one, and the meshes it takes.
        int groupsBelow, meshesFound;
        bool selectionStale = true;

        // ── Lifecycle ──

        protected override void OnActivated()
        {
            groupStale = selectionStale = true;
            ValidateGeneratedObjects();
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
            lastRenamed = null;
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
            TakeBackRestored();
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
            /// <summary>The limits are shares of the level a run starts after. An older store has them as the last start had lowered them.</summary>
            public bool limitsAfterStart;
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
            generateLodCount = Mathf.Clamp(saved.generateLodCount, 1, 4);
            generateReductionStep = MeshLabWindowPreferences.Clamp(saved.generateReductionStep, 2, 8, generateReductionStep);
            if (ValidRatios(saved.generateLodRatios, generateLodRatios.Length))
                generateLodRatios = saved.limitsAfterStart ? saved.generateLodRatios
                    : LimitsOfOlderStore(saved.generateLodRatios, generateReductionStep, generateLodCount);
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

        /// <summary>
        /// The limits of a store that kept them as the last start had lowered them: ones the step slider set, for a start
        /// after a light level, are its own again; others stay as they are.
        /// </summary>
        internal static float[] LimitsOfOlderStore(float[] saved, float step, int count)
            => count > 1 && saved[0] * step <= 1.01f && Evenly(saved, saved[0] * step, step, count) ? SteppedRatios(1, step, saved.Length) : saved;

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
                generateLodRatios = generateLodRatios, limitsAfterStart = true,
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
            if (plannedHeights == null || Event.current.type == EventType.Layout) ReadHeights();
            if (Event.current.type == EventType.Layout) ReadMadeWithOthers();

            UiSection.Gap();
            DrawLevels();
            UiSection.Gap();
            NormalizeRatios();
            EditorGUI.BeginChangeCheck();
            UiSection.Draw("New levels", DrawNewLevels,
                "How many levels to make, and for each the most triangles it may keep and the error it may make.");
            if (EditorGUI.EndChangeCheck()) MarkPreviewStale();
            PreviewWhenStale();
            UiSection.Gap();
            string blocked = JobBlockedBy ?? (baselineSourceTris == 0 ? $"LOD{ctx.SourceLodIndex} has no mesh to make levels from" : null);
            if (UiActions.Primary($"Generate {LevelRange(baselineStartLod, generateLodCount)}",
                    "Put the levels into the LODGroup, in the open scene: the previewed ones, else made now in the background (Cancel at the " +
                    "bottom of the window). Levels made here before are replaced, except those before Start at. An object whose name has no LOD in it gets the suffix _LOD0. " +
                    "Undo takes the run back.", blocked, landmark: "Generate"))
                Later(StartGenerate);
            UiStatus.Message(lastGenerationState, lastGenerationError);
            if (holdsGenerated)
            {
                UiSection.Gap();
                DrawResult();
            }
        }

        /// <summary>"LOD1–LOD3", or "LOD1" for one level.</summary>
        internal static string LevelRange(int first, int count) => count > 1 ? $"LOD{first}–LOD{first + count - 1}" : $"LOD{first}";

        /// <summary>A share in percent to a tenth: LOD3 starts at 12.5 % of the screen, and 12 % or 13 % would be another height.</summary>
        internal static string Percent(float share) => UiNumber.Of(share * 100, share < .01f ? "0.##" : "0.#") + " %";

        // ── What a save from this tab writes ──

        public string SaveNote
        {
            get
            {
                if (Context?.LodGroup == null) return null;
                string reduced = sourceReduced ? $" LOD{Context.SourceLodIndex}'s full mesh in the file is replaced by the reduced one." : "";
                string others = MadeWithOthers ? " The levels were made with other settings than the tab has now." : "";
                return holdsGenerated
                    ? "Saves the generated levels and what else is on this model's meshes into its FBX. " + HeldElsewhere + others + reduced
                    : "Saves what is on this model's meshes into its FBX. " + HeldElsewhere +
                      " The previewed levels are not among them until Generate puts them into the LODGroup." + reduced;
            }
        }

        const string HeldElsewhere = "A result another tab still holds is saved from that tab.";

        public string SaveBlockedBy => null;

        public override IEnumerable<UvCanvasView.FillModeEntry> GetFillModes()
        {
            yield return new UvCanvasView.FillModeEntry { name = "Islands" };
        }

        // ── No LODGroup: what the selection offers ──

        void DrawNoGroup()
        {
            if (selectionStale) ReadSelection();
            switch (found)
            {
                case Found.Siblings:
                    if (UiEmptyState.Draw("LODs without a LODGroup", LodsHint(foundFor.name, foundSiblings.Count), CreateLabel,
                            "Make a LODGroup on the objects' parent with each object at its LOD. " + AddLodGroupOptions.SwitchedOffTooltip +
                            "Undo takes it back.",
                            Context.ModelKeptBy))
                        Later(CreateFromSiblings);
                    foreach (string line in foundLines) UiStatus.Note(line);
                    break;
                case Found.Chains:
                    if (UiEmptyState.Draw("Several models with LODs",
                            $"Below '{foundFor.name}' stand the LODs of more than one model. Select an object of one of them to give it a LODGroup " +
                            "of its own, or create one LODGroup for all of them." + AddLodGroupOptions.ReplacedWords(groupsBelow),
                            CreateLabel, AddLodGroupOptions.CreateTooltip, Context.ModelKeptBy))
                        Later(CreateByName);
                    AddLodGroupOptions.DrawCheck();
                    break;
                case Found.Renderers:
                    if (UiEmptyState.Draw("No LODGroup", NoGroupHint(foundFor.name, meshesFound) + AddLodGroupOptions.ReplacedWords(groupsBelow),
                            CreateLabel, AddLodGroupOptions.CreateTooltip, Context.ModelKeptBy))
                        Later(CreateByName);
                    // Of one mesh no part can have fewer LODs than another: the switch would do nothing.
                    if (meshesFound > 1) AddLodGroupOptions.DrawCheck();
                    break;
                default:
                    UiEmptyState.Draw("No model selected",
                        "Select a model in the Hierarchy: an object with a LODGroup, or any object with meshes (Mesh Lab can add the LODGroup).");
                    break;
            }
        }

        const string CreateLabel = "Create LODGroup";

        /// <summary>
        /// What the tab says of the objects named _LOD{N} it found (<see cref="LodGroupUtility.FindLodSiblings"/>): the selected
        /// one and those of its name beside it, or those under a selected object that has no such name itself.
        /// </summary>
        internal static string LodsHint(string selected, int count)
        {
            bool itself = MeshNaming.HasLodSuffix(selected);
            if (count == 1)
                return (itself ? $"'{selected}' has no other LOD of its name beside it." : $"One object under '{selected}' is named _LOD{{N}}.") +
                    " Create a LODGroup with this one level.";
            return (itself ? $"'{selected}' and the objects of its name beside it are named _LOD{{N}}."
                    : $"{UiNumber.Count(count)} objects under '{selected}' are named _LOD{{N}}.") + " Create the LODGroup that switches between them.";
        }

        /// <summary>What the tab says of a selected object that has <paramref name="meshes"/> meshes, no LODGroup and no LODs by name.</summary>
        internal static string NoGroupHint(string selected, int meshes) => meshes == 1
            ? $"'{selected}' has one mesh and no LODGroup. Create one with this mesh as its first level."
            : $"'{selected}' has meshes and no LODGroup. Create one: its meshes named _LOD{{N}} go to LOD N; without such names all go to LOD0.";

        /// <summary>How many meshes <see cref="LodHierarchy.CreateByName(GameObject, bool, out int, out int, out int)"/> takes below <paramref name="root"/>: all but the collision ones.</summary>
        internal static int MeshesTaken(GameObject root)
        {
            var collision = new HashSet<GameObject>(MeshHygieneUtility.FindCollisionObjects(root.transform));
            return root.GetComponentsInChildren<Renderer>(true).Count(r => !collision.Contains(r.gameObject) && !MeshNaming.IsCollision(r.name));
        }

        // Read once after the selection or the hierarchy changed, never on a repaint.
        void ReadSelection()
        {
            selectionStale = false;
            foundFor = Selection.activeGameObject;
            foundSiblings = null;
            foundLines.Clear();
            groupsBelow = meshesFound = 0;
            found = Found.Nothing;
            if (foundFor == null) return;
            var siblings = LodGroupUtility.FindLodSiblings(foundFor);
            if (siblings != null && siblings.Count > 0)
            {
                found = Found.Siblings;
                foundSiblings = siblings;
                foreach (var (go, lodIndex) in siblings)
                {
                    var renderers = LodHierarchy.SiblingRenderers(go);
                    int tris = 0;
                    foreach (var r in renderers)
                    {
                        var mf = r.GetComponent<MeshFilter>();
                        tris += GetTriangleCount(mf != null ? mf.sharedMesh : null);
                    }
                    foundLines.Add($"LOD{lodIndex}: {go.name} ({renderers.Length} renderer{(renderers.Length != 1 ? "s" : "")}, {UiNumber.Count(tris)} tris)");
                }
            }
            else if (LodGroupUtility.HasAmbiguousLodChains(foundFor)) found = Found.Chains;
            else if (foundFor.GetComponentInChildren<Renderer>() != null) found = Found.Renderers;
            if (found != Found.Chains && found != Found.Renderers) return;
            groupsBelow = foundFor.GetComponentsInChildren<LODGroup>(true).Count(group => group.gameObject != foundFor);
            meshesFound = MeshesTaken(foundFor);
        }

        void CreateFromSiblings()
        {
            if (foundSiblings == null || foundSiblings.Count == 0) return;
            var lodGroup = CreateLodGroupStatic(foundSiblings);
            if (lodGroup == null) return;
            int levels = foundSiblings.Select(sibling => sibling.lodIndex).Distinct().Count();
            Context.Refresh(lodGroup);
            Created(lodGroup, levels, "");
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
            Created(lodGroup, levels, (removed > 0 ? $", {removed} LODGroup{(removed == 1 ? "" : "s")} below replaced" : "") +
                AddLodGroupOptions.Words(withoutLods, shortChains, chainsLeftOut, turnedOff, everyLevel));
        }

        // What the new group holds and leaves out, in the log and over the tab's levels until the next run.
        void Created(LODGroup lodGroup, int levels, string rest)
        {
            createdGroup = lodGroup;
            createdWords = $"LODGroup made: {levels} level{(levels == 1 ? "" : "s")}{rest}.";
            UvtLog.Info($"[LOD Gen] '{lodGroup.gameObject.name}': {createdWords}");
            MarkAllStale();
        }

        // ── The group's levels ──

        /// <summary>
        /// The group's levels as the tab shows them, and where Generate starts. Read on an event, not a repaint.
        /// </summary>
        internal void ReadGroup()
        {
            groupStale = false;
            PreviewGroupChanged();
            ReadStart();
            var ctx = Context;
            var generated = new HashSet<GameObject>(generatedObjects.Where(go => go != null));
            holdsGenerated = generated.Count > 0;
            inPrefab = InPrefab(ctx.LodGroup.gameObject);
            sourceReduced = false;
            levelRows.Clear();
            for (int li = 0; li < ctx.LodCount; li++)
            {
                var entries = LevelEntries(li);
                if (entries.Count == 0) continue;
                var row = new LevelRow { lod = li, source = li == ctx.SourceLodIndex };
                foreach (var e in entries)
                {
                    Mesh m = e.repackedMesh ?? e.originalMesh ?? e.fbxMesh;
                    if (m == null) continue;
                    row.made |= e.renderer != null && generated.Contains(e.renderer.gameObject);
                    row.triangles += GetTriangleCount(m);
                    row.vertices += m.vertexCount;
                    if (row.source && LodSourceReductions.FullOf(e.originalMesh) != null) sourceReduced = true;
                }
                levelRows.Add(row);
            }
        }

        // A prefab holds no mesh that is in no file: opened in Prefab Mode, or an instance whose changes can be applied to
        // it. An instance of the model file alone is neither: nothing can be applied to an FBX.
        static bool InPrefab(GameObject root)
        {
            if (PrefabStageUtility.GetPrefabStage(root) != null) return true;
            if (!PrefabUtility.IsPartOfPrefabInstance(root)) return false;
            var type = PrefabUtility.GetPrefabAssetType(root);
            return type == PrefabAssetType.Regular || type == PrefabAssetType.Variant;
        }

        /// <summary>
        /// Where the run starts and what it starts from: after the last level the model holds, or at the earlier
        /// level the user starts at (<see cref="startByGroup"/>), which the run then replaces.
        /// </summary>
        void ReadStart()
        {
            GetGenerationBaseline(out baselineSourceTris, out int free, out baselineLastRatio);
            baselineFreeLod = baselineStartLod = FurthestStart(free);
            int chosen = StartKept();
            if (chosen > Context.SourceLodIndex && chosen < baselineFreeLod) baselineStartLod = chosen;
            if (baselineStartLod != free) baselineLastRatio = LastRatioBefore(baselineStartLod);
            plannedHeights = null;
        }

        // Levels made one run after another: the last run starts again where it did, and what the runs before it made stays.
        int FurthestStart(int free)
        {
            ReadLastRun();
            return Mathf.Max(free, lastRunAfter);
        }

        internal void StartAt(int lod)
        {
            KeepStart(lod);
            ReadStart();
        }

        void KeepStart(int lod)
        {
            var here = new HashSet<int>();
            var elsewhere = new HashSet<int>();
            var lods = Context.LodGroup.GetLODs();
            for (int li = 0; li < lods.Length; li++)
                foreach (var renderer in lods[li].renderers ?? Array.Empty<Renderer>())
                    if (renderer) (li == lod ? here : elsewhere).Add(renderer.GetInstanceID());
            // A part can stand at two levels.
            elsewhere.ExceptWith(here);
            startByGroup[Context.LodGroup.gameObject.GetInstanceID()] = new KeptStart { lod = lod, elsewhere = elsewhere };
        }

        // The start kept for the group; -1 for none, or when an Undo, a deleted or a removed level put another level of the
        // model at that number.
        int StartKept()
        {
            if (!startByGroup.TryGetValue(Context.LodGroup.gameObject.GetInstanceID(), out var kept)) return -1;
            var lods = Context.LodGroup.GetLODs();
            if (kept.lod < lods.Length && lods[kept.lod].renderers != null)
                foreach (var renderer in lods[kept.lod].renderers)
                    if (renderer && kept.elsewhere.Contains(renderer.GetInstanceID())) return -1;
            return kept.lod;
        }

        internal int StartLod => baselineStartLod;

        // The heights are the LODGroup's own: changed in its Inspector they raise no event the tab hears, so a layout
        // event looks at the component again.
        void ReadHeights()
        {
            var lods = Context.LodGroup.GetLODs();
            groupHeights = Array.ConvertAll(lods, lod => lod.screenRelativeTransitionHeight);
            var remade = LodPipelineOps.MadeAgain(lods, generatedObjects, baselineStartLod);
            var kept = LodPipelineOps.LodsBeforeGeneration(lods, remade, out float cull);
            LodGroupUtility.NormalizeSingleLodTransitionForGeneration(kept, baselineStartLod);
            plannedHeights = LodPipelineOps.PlannedTransitions(kept, cull, baselineStartLod, generateLodCount);
        }

        // Generate replaces the objects owned by this context. They must not
        // change the next run's level numbers or its limits.
        internal void GetGenerationBaseline(out int sourceTris, out int startLod, out float lastRatio)
            => BaselineBefore(int.MaxValue, countMade: false, out sourceTris, out startLod, out lastRatio);

        // The share of the source the level before a chosen start keeps: a level made here stays when the run starts after it.
        float LastRatioBefore(int startLod)
        {
            BaselineBefore(startLod, countMade: true, out _, out _, out float lastRatio);
            return lastRatio;
        }

        // A level's meshes: the ticked ones, else all of them. A level left out of UV2 Transfer is there all the same; only
        // the source level is what is ticked of it, as the run reads it.
        List<MeshEntry> LevelEntries(int lod)
        {
            var ticked = Context.ForLod(lod);
            return ticked.Count > 0 || lod == Context.SourceLodIndex ? ticked : Context.MeshEntries.FindAll(e => e.lodIndex == lod);
        }

        // The baseline of a run whose first level is before the level `before`: the levels from there on do not count.
        void BaselineBefore(int before, bool countMade, out int sourceTris, out int startLod, out float lastRatio)
        {
            var ctx = Context;
            sourceTris = 0;
            int lastExistingLod = -1, lastLodTris = 0;
            var generated = new HashSet<GameObject>(generatedObjects);
            for (int li = 0; li < ctx.LodCount && li < before; li++)
            {
                int tris = 0;
                bool hasExistingMesh = false;
                foreach (var e in LevelEntries(li))
                {
                    if (!countMade && e.renderer != null && generated.Contains(e.renderer.gameObject)) continue;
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
            if (createdGroup != null && createdGroup == Context.LodGroup)
                UiStatus.Line(UiState.Ok, createdWords, "What became of the model's parts when Create LODGroup made this LODGroup.");
            int sourceTris = 0;
            foreach (var row in levelRows) if (row.source) sourceTris = row.triangles;
            foreach (var row in levelRows)
            {
                float share = sourceTris > 0 ? (float)row.triangles / sourceTris : 1f;
                string text = $"LOD{row.lod}: {UiNumber.Count(row.triangles)} tris" + (row.source ? "" : $" ({Percent(share)})") +
                    $", {UiNumber.Count(row.vertices)} verts, from {Percent(LodPipelineOps.EntryHeight(groupHeights, row.lod))} of the screen";
                string whose = row.source ? "The new levels are made from this one."
                    : !row.made ? "Belongs to the model."
                    : row.lod < baselineStartLod ? $"Made here. It stays: the next Generate starts at LOD{baselineStartLod}."
                    : "Made here: the next Generate replaces it.";
                UiStatus.Line(row.source ? UiState.Ok : UiState.NotRun, text,
                    whose + " It shows from this height of the model on the screen down; the heights are the LODGroup's (its Inspector, or LOD Setup > LOD Levels).");
            }
        }, "What the LODGroup holds now: each level's triangles and vertices, and how tall the model is on the screen when the level takes over.");

        // ── The new levels ──

        /// <summary>
        /// Each limit below the one before it. Run whether or not the box is open: a folded box must not leave limits
        /// out of order.
        /// </summary>
        void NormalizeRatios()
        {
            for (int i = 0; i < generateLodCount && i < generateLodRatios.Length; i++)
            {
                float maxRatio = i == 0 ? .99f : generateLodRatios[i - 1] * .99f;
                // A limit dragged to its slider's end is the most allowed, give or take the rounding of its percent.
                if (generateLodRatios[i] > maxRatio * 1.0001f) generateLodRatios[i] = maxRatio / generateReductionStep;
            }
        }

        const float MinLimit = .001f;

        /// <summary>
        /// The limits of a run as shares of the source: <paramref name="ratios"/> are shares of the level it starts
        /// after, which keeps <paramref name="lastRatio"/> of the source. So a start after a light level lowers them
        /// for that run only, and an earlier start has them back.
        /// </summary>
        internal static float[] LimitsAfter(float[] ratios, float lastRatio)
            => Array.ConvertAll(ratios, ratio => Mathf.Clamp(ratio * Share(lastRatio), MinLimit, 1));

        // A level heavier than the source sets no limit above it.
        static float Share(float lastRatio) => Mathf.Clamp(lastRatio, MinLimit, 1);

        void DrawNewLevels()
        {
            DrawStart();
            generateLodCount = UiFields.IntSlider("Count", "How many levels to make.", generateLodCount, 1, 4);
            DrawStep();
            for (int i = 0; i < generateLodCount && i < generateLodRatios.Length; i++) DrawLevelFields(i);
            DrawTooHeavy();
            DrawSourceReduction();
            DrawPreviewChoice(generateLodCount);
            DrawTuning();
        }

        /// <summary>Which level the run makes first, where the model holds levels that can be made again.</summary>
        void DrawStart()
        {
            int first = Context.SourceLodIndex + 1;
            if (baselineFreeLod <= first) return;
            var options = new string[baselineFreeLod - first + 1];
            for (int i = 0; i < options.Length; i++) options[i] = "LOD" + (first + i) + (first + i == baselineFreeLod ? " (new)" : "");
            int now = Mathf.Clamp(baselineStartLod - first, 0, options.Length - 1);
            int picked = UiFields.Popup("Start at", "The first level to make. A level the model already holds is made again and replaced; " +
                "the levels before it stay.", now, options);
            if (picked != now) StartAt(first + picked);
            var held = levelRows.Where(row => !row.made && row.lod >= first).Select(row => row.lod).ToList();
            string replaced = Replaced(held, baselineStartLod, generateLodCount);
            if (replaced != null) UiStatus.Line(UiState.Warning, replaced + " of the model will be replaced.",
                "Undo brings the levels back in the scene. The FBX keeps them until Overwrite FBX.");
            else UiStatus.Note(Staying(held));
        }

        /// <summary>The note on the model's own levels when a run touches none of them.</summary>
        internal static string Staying(IReadOnlyList<int> held) =>
            held.Count == 0 ? null
            : held.Count == 1 ? $"LOD{held[0]} belongs to the model and stays. To make it again, start at LOD{held[0]}."
            : $"{Replaced(held, held.Min(), int.MaxValue)} belong to the model and stay. To make them again, start at LOD{held.Min()}.";

        /// <summary>Which of the levels <paramref name="held"/> a run over <paramref name="start"/> and <paramref name="count"/> takes the place of, in words; null for none.</summary>
        internal static string Replaced(IEnumerable<int> held, int start, int count)
        {
            var levels = held.Where(lod => lod >= start && lod - start < count).OrderBy(lod => lod).ToList();
            if (levels.Count == 0) return null;
            return levels[levels.Count - 1] - levels[0] == levels.Count - 1
                ? LevelRange(levels[0], levels.Count)
                : string.Join(", ", levels.Select(lod => "LOD" + lod));
        }

        /// <summary>One slider that sets every level's limit at once; a limit moved by hand stays until it is moved again.</summary>
        void DrawStep()
        {
            float step = UiFields.Slider("Lighter per level", "How many times fewer triangles each level may keep than the one before. " +
                "Moving it sets the triangle limit of every level below.", generateReductionStep, 2, 8);
            if (!Mathf.Approximately(step, generateReductionStep))
            {
                generateReductionStep = step;
                generateLodRatios = SteppedRatios(1, step, 4);
            }
            if (!Evenly(generateLodRatios, 1, generateReductionStep, generateLodCount))
                UiStatus.Note("The limits below are set level by level. Moving this slider sets them all.");
        }

        /// <summary>Whether the first <paramref name="count"/> limits are the ones the step sets.</summary>
        internal static bool Evenly(float[] ratios, float lastRatio, float step, int count)
        {
            var even = SteppedRatios(lastRatio, step, count);
            for (int i = 0; i < count && i < ratios.Length; i++)
                if (Mathf.Abs(ratios[i] - even[i]) > .0005f + even[i] * .01f) return false;
            return true;
        }

        void DrawLevelFields(int i)
        {
            int lod = baselineStartLod + i;
            var limits = LimitsAfter(generateLodRatios, baselineLastRatio);
            bool changed = PercentSlider($"LOD{lod} triangle limit, %",
                $"The most triangles LOD{lod} may keep, in percent of LOD{Context.SourceLodIndex}'s. The level stops earlier where its pixel error allows no more.",
                ref limits[i], MinLimit, Mathf.Max(MinLimit, (i == 0 ? Share(baselineLastRatio) : limits[i - 1]) * .99f));
            if (changed)
            {
                generateLodRatios[i] = limits[i] / Share(baselineLastRatio);
                NormalizeRatios();
            }
            float pixels = UiFields.Slider($"LOD{lod} pixel error",
                $"How far LOD{lod} may stand off the surface, in pixels of a screen {core.screenHeight} pixels high (Fine-tuning > Screen height), at the size " +
                "the model has when the level takes over. One pixel is not seen; more makes the level lighter. A level never takes less than the one before.",
                generateLodPixelErrors[i], MinPixelError, MaxPixelError);
            changed |= !Mathf.Approximately(pixels, generateLodPixelErrors[i]);
            generateLodPixelErrors[i] = pixels;
            // What the user tunes is what the view shows.
            if (changed) previewShown = i;
            UiStatus.Note($"at most {UiNumber.Count(Mathf.RoundToInt(baselineSourceTris * limits[i]))} tris, from {Percent(LodPipelineOps.EntryHeight(plannedHeights ?? Array.Empty<float>(), lod))} of the screen");
            DrawPreviewLine(i);
        }

        // A share kept as 0..1 and shown in percent to one decimal: written back only when the slider was moved, so
        // showing it never rounds it.
        static bool PercentSlider(string label, string tooltip, ref float share, float min, float max)
        {
            float shown = Mathf.Round(share * 1000) / 10;
            float moved = UiFields.Slider(label, tooltip, shown, min * 100, max * 100);
            if (Mathf.Approximately(moved, shown)) return false;
            share = Mathf.Clamp(moved / 100, min, max);
            return true;
        }

        static readonly string[] TooHeavyOptions = { "Give Up Seams", "Keep All Seams" };

        /// <summary>What a level does that cannot come near its limit: the one choice that can cost texture and lightmap seams.</summary>
        void DrawTooHeavy()
        {
            int picked = UiFields.Popup("If still too heavy", "What a level does when it stays over 1.5 times its triangle limit. " +
                "Give Up Seams: it lets go one thing after another, as far as its error allows: small parts, vertex colour seams, lightmap seams, " +
                "texture seams, then hard edges. Keep All Seams: it stays as heavy as they make it and says what holds it.",
                core.reachRatio ? 0 : 1, TooHeavyOptions);
            core.reachRatio = picked == 0;
            UiStatus.Note(core.reachRatio
                ? "Lightmap or texture seams may go on such a level: the result says which, and a level that lost its lightmap seams needs UV2 Transfer before baking."
                : "Textures and lightmap UVs stay as they are; a level may end far over its limit.");
        }

        /// <summary>The source level's own reduction: off by default, the source stays as it is.</summary>
        void DrawSourceReduction()
        {
            int sourceLod = Context.SourceLodIndex;
            if (baselineStartLod != sourceLod + 1)
            {
                UiStatus.Line(UiState.NotRun, $"LOD{sourceLod} can be reduced only together with LOD{sourceLod + 1}: start at LOD{sourceLod + 1}",
                    $"Reduce LOD{sourceLod} makes the source level lighter in the same run. The level after it is then made again too.");
                return;
            }
            reduceSource = UiFields.Check($"Reduce LOD{sourceLod}", $"Make LOD{sourceLod} lighter too. The other levels are still made from its full mesh. " +
                "Off and Generate again: the full mesh comes back, until the FBX is overwritten or Unity restarts.",
                reduceSource);
            if (!reduceSource) return;
            UiStatus.Line(UiState.Warning, $"Overwrite FBX will replace LOD{sourceLod}'s full mesh in the file. To keep it, save with Export New FBX instead, or have the file in version control.",
                "Nothing in Unity keeps the full mesh after that.");
            bool changed = PercentSlider($"LOD{sourceLod} triangle limit, %", $"The most triangles LOD{sourceLod} may keep, in percent of its full mesh's. " +
                "It stops earlier where its pixel error allows no more.", ref sourceRatio, MinSourceRatio, 1);
            float pixels = UiFields.Slider($"LOD{sourceLod} pixel error", $"How far LOD{sourceLod} may stand off the surface, in pixels of a screen " +
                $"{core.screenHeight} pixels high, with the model filling its height: the closest it is ever seen. Below one pixel it is not seen.",
                sourcePixelError, MinPixelError, MaxPixelError);
            changed |= !Mathf.Approximately(pixels, sourcePixelError);
            sourcePixelError = pixels;
            if (changed) previewShown = -1;
            UiStatus.Note($"at most {UiNumber.Count(Mathf.RoundToInt(baselineSourceTris * sourceRatio))} tris");
            DrawPreviewLine(-1);
        }

        const int LastLodIndex = 7;

        /// <summary>What rarely changes: what counts as a hard edge, lightmap seams, the screen, how far a level may go.</summary>
        void DrawTuning()
        {
            var defaults = LodPipelineOps.CoreOptions.Default;
            bool isDefault = Mathf.Approximately(core.shapeAngle, defaults.shapeAngle) && core.uv2Seams == defaults.uv2Seams &&
                core.screenHeight == defaults.screenHeight && Mathf.Approximately(core.allowance, defaults.allowance) &&
                core.freeShapeEdgesFrom == defaults.freeShapeEdgesFrom;
            if (!UiSection.Tuning("LodGen.CoreTuning", isDefault, () =>
                {
                    core.shapeAngle = defaults.shapeAngle; core.uv2Seams = defaults.uv2Seams;
                    core.screenHeight = defaults.screenHeight; core.allowance = defaults.allowance;
                    core.freeShapeEdgesFrom = defaults.freeShapeEdgesFrom;
                })) return;
            core.shapeAngle = UiFields.Slider("Hard edge angle", "Faces that meet at more than this angle, in degrees, make a hard edge. " +
                "Levels keep hard edges while they are larger than the error.", core.shapeAngle, 5, 90);
            var from = new string[LastLodIndex + 1];
            from[0] = "Never";
            for (int lod = 1; lod <= LastLodIndex; lod++) from[lod] = "LOD" + lod;
            int shown = core.freeShapeEdgesFrom > LastLodIndex ? 0 : core.freeShapeEdgesFrom;
            int picked = UiFields.Popup("Hard edges may go", "From which LOD on hard edges are let go when they alone hold a level over its triangle limit. " +
                "The level's error still bounds its shape.", shown, from);
            if (picked != shown) core.freeShapeEdgesFrom = picked;
            core.uv2Seams = UiFields.Choice("Lightmap seams", "Keep: a level keeps the borders of its lightmap islands, unless If still too heavy is Give Up Seams and " +
                "they hold it far over its limit. Free: levels go lighter across them; run UV2 Transfer for each level before baking.", core.uv2Seams);
            core.screenHeight = Mathf.Clamp(UiFields.Int("Screen height, px", "The height of the screen the pixel errors are counted on, in pixels.", core.screenHeight), 240, 4320);
            core.allowance = UiFields.Slider("Extra error, times", "How many times its pixel error a level may make to reach its triangle limit (2: twice; 1: none extra). " +
                "A level that needs more stops there and says what holds it.", core.allowance, 1, 4);
        }

        // ── Result ──

        void DrawResult() => UiSection.Draw("Result", () =>
        {
            if (MadeWithOthers)
                UiStatus.Line(UiState.Warning, "Levels here were made with other settings. Press Generate to make them again.",
                    "The settings were changed after Generate. The scene holds, and a save writes, the levels made before."
                    + (livePreview && previewStoppedKey == null ? " The preview in the 3D view shows the new ones." : ""));
            foreach (var r in lastResults) DrawCoreResult(r);
            DrawHeavyLevels();
            if (lastRenamed != null)
                UiStatus.Line(UiState.NotRun, lastRenamed, "The levels of one model share a name and end in _LOD{N}. What looks the object up by its old name no longer finds it.");
            if (inPrefab)
                UiStatus.Line(UiState.Warning, "These levels are in no file yet. Press Overwrite FBX before you save or apply the prefab, or their meshes will be missing.",
                    "A prefab holds a reference to a mesh in a file, never a mesh of the open scene.");
            else UiStatus.Note("These levels are only in the open scene. Overwrite FBX or Export New FBX below writes them into a file.");
            if (UiActions.Button("Delete Generated LODs", "Take the levels made here out of the LODGroup and delete their objects and meshes. " +
                    "The levels that belong to the model stay. Undo brings the deleted ones back.", UiRole.Danger, JobBlockedBy))
                Later(ClearGeneratedLods);
        });

        // The levels made that save nothing over the level of the group before them, by the whole level: a mesh of it may be lighter.
        void DrawHeavyLevels()
        {
            int first = levelRows.FindIndex(row => row.made);
            if (first < 0) return;
            var before = LevelBefore(levelRows[first].lod);
            for (int i = first; i < levelRows.Count; i++)
            {
                string heavy = levelRows[i].made ? NotLighter(levelRows[i].triangles, before.lod, before.triangles) : null;
                if (heavy != null) UiStatus.Line(UiState.Warning, $"LOD{levelRows[i].lod} is {heavy}.");
            }
        }

        /// <summary>
        /// A core level's account: its state, its triangles, and the note that
        /// says what held it where it stopped above its limit.
        /// </summary>
        static void DrawCoreResult(GeneratedLodInfo r)
        {
            var level = r.core;
            UiStatus.Line(CoreState(level), $"LOD{r.lodLevel}: {r.meshName}: {UiNumber.Count(level.triangles)} tris ({Percent(r.actualRatio)} of the source)",
                $"Limit {UiNumber.Count(level.ceiling)} tris; {level.runs} runs, {UiNumber.Of(level.milliseconds, "0")} ms.");
            if (LodReport.LightmapSeamsLetGo(level))
                UiStatus.Line(UiState.Warning, $"Lightmap UVs changed: run UV2 Transfer for LOD{r.lodLevel} before baking.",
                    "The level gave up its lightmap seams to come near its triangle limit (If still too heavy: Give Up Seams).");
            if (!string.IsNullOrEmpty(r.reductionNote)) UiStatus.Note(r.reductionNote);
        }

        /// <summary>
        /// A core level's state: Error when it is the source's surface, Warning when it stopped
        /// above its limit, went past its error, is no lighter than the level before or lost its lightmap seams.
        /// </summary>
        internal static UiState CoreState(LodLevel level)
        {
            if (level.unreduced) return UiState.Error;
            if (level.triangles > level.ceiling || level.noLighter || level.overTolerance || LodReport.LightmapSeamsLetGo(level)) return UiState.Warning;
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
            lastRenamed = null;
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
            // Refused (the message says why): a lesson that waits for the levels does not go on without them.
            if (job == null || !Run(job)) OwnWorkCutShort();
            Repaint();
        }

        /// <summary>
        /// The generation as a job, or null (the reason in the tab's message) when there is nothing
        /// to generate. A level the tab made before is replaced, so the run starts where those
        /// levels began, or before them.
        /// </summary>
        internal UiJob GenerateJob(int startLod)
        {
            var ctx = Context;
            if (ctx?.LodGroup == null) return null;
            lastGenerationError = null;
            if (generatedObjects.Count > 0)
            {
                GetGenerationBaseline(out _, out int free, out _);
                startLod = Mathf.Min(startLod, FurthestStart(free));
            }
            var options = BuildGenerationOptions(startLod);
            NoteRunning(startLod);
            var job = LodPipelineOps.Job(ctx, startLod, options, replaceGenerated: true, Finish, out string error);
            if (job == null) Report(UiState.Error, error);
            return job;
        }

        // ── What the levels in the scene were made with ──

        /// <summary>
        /// The next Generate would make the last run's levels again with other settings: one was changed since. A run that
        /// starts elsewhere makes other levels, and nothing is said of these. Read on a layout event.
        /// </summary>
        internal bool MadeWithOthers { get; private set; }

        internal void ReadMadeWithOthers()
        {
            MadeWithOthers = holdsGenerated && lastRun != null && baselineStartLod >= lastRunAfter && baselineStartLod <= lastRunStart
                && !Same(SettingsNow(baselineStartLod), lastRun.settings);
        }

        // Read on every layout event: no enumerator, nothing allocated. By their bits: a setting is the one it was or it is not.
        static bool Same(List<float> now, float[] then)
        {
            if (now.Count != then.Length) return false;
            for (int i = 0; i < then.Length; i++)
                if (BitConverter.SingleToInt32Bits(now[i]) != BitConverter.SingleToInt32Bits(then[i])) return false;
            return true;
        }

        // The last run whose levels the group still holds, and where it stands now: a slot emptied before its levels, or a
        // level taken out, moves them up.
        void ReadLastRun()
        {
            lastRun = null;
            lastRunStart = lastRunAfter = 0;
            if (Context?.LodGroup == null || runOf.Count == 0) return;
            var made = new HashSet<GameObject>(generatedObjects);
            var lods = Context.LodGroup.GetLODs();
            for (int li = lods.Length - 1; li > Context.SourceLodIndex; li--)
            {
                MadeRun run = null;
                foreach (var renderer in lods[li].renderers ?? Array.Empty<Renderer>())
                    if (renderer && made.Contains(renderer.gameObject) && runOf.TryGetValue(renderer.gameObject.GetInstanceID(), out run)) break;
                if (run == null) continue;
                if (lastRun != null && run != lastRun) break;
                lastRun = run;
                lastRunStart = li;
            }
            if (lastRun != null) BaselineBefore(lastRunStart, countMade: true, out _, out lastRunAfter, out _);
        }

        // Levels an Undo put back into the group are made here again: in no file, and replaced by the next run.
        void TakeBackRestored()
        {
            if (Context?.LodGroup == null || runOf.Count == 0) return;
            var held = new HashSet<GameObject>(generatedObjects);
            foreach (var lod in Context.LodGroup.GetLODs())
                foreach (var renderer in lod.renderers ?? Array.Empty<Renderer>())
                {
                    if (!renderer || !runOf.ContainsKey(renderer.gameObject.GetInstanceID()) || !held.Add(renderer.gameObject)) continue;
                    var filter = renderer.GetComponent<MeshFilter>();
                    var mesh = filter ? filter.sharedMesh : null;
                    if (!mesh || EditorUtility.IsPersistent(mesh)) continue;
                    generatedObjects.Add(renderer.gameObject);
                    Context.GeneratedLodMeshes[renderer.gameObject] = mesh;
                }
        }

        // The run's settings as they are when it starts: they can be changed while it goes on.
        void NoteRunning(int startLod) => running = new MadeRun { settings = SettingsNow(startLod).ToArray() };

        void NoteMade(LodPipelineOps.Result result)
        {
            foreach (var go in result.generatedObjects)
                if (go) runOf[go.GetInstanceID()] = running;
        }

        // The settings of the levels a run from there makes, as the tab shows them: the limits as shares of the level the run
        // starts after, so an edit of the model's own meshes changes nothing here. One list, filled anew by each call.
        List<float> SettingsNow(int startLod)
        {
            settingsNow.Clear();
            AddSettings(settingsNow, RunOptions(startLod, generateLodRatios));
            return settingsNow;
        }
        readonly List<float> settingsNow = new List<float>();

        /// <summary>What a run's levels are made with, as numbers: two runs with equal ones make the same levels of the same source.</summary>
        static void AddSettings(List<float> to, LodPipelineOps.Options options)
        {
            to.Add(options.count);
            for (int i = 0; i < options.count && i < options.ratios.Length; i++)
            {
                to.Add(options.ratios[i]);
                to.Add(options.pixelErrors != null && i < options.pixelErrors.Length ? options.pixelErrors[i] : options.core.pixelError);
            }
            var c = options.core;
            to.Add(c.shapeAngle);
            to.Add(c.screenHeight);
            to.Add(c.diagonalError);
            to.Add(c.allowance);
            to.Add((int)c.uv2Seams);
            to.Add(c.freeShapeEdgesFrom);
            to.Add(c.reachRatio ? 1 : 0);
            to.Add(options.reduceSource ? 1 : 0);
            if (!options.reduceSource) return;
            to.Add(options.sourceRatio);
            to.Add(options.sourcePixelError);
        }

        void Finish(UiJobOutcome outcome, LodPipelineOps.Result result, Exception failed)
        {
            groupStale = true;
            MarkPreviewStale();
            if (outcome == UiJobOutcome.Done && result != null && result.ok)
            {
                NoteMade(result);
                // The levels before the start stayed, and so does what their own run said of them.
                int first = result.perLod.Min(info => info.lodLevel);
                lastResults.RemoveAll(r => r.lodLevel >= first || Context == null || first <= Context.SourceLodIndex + 1);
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
                lastRenamed = Renamed(result.renamed);
                createdGroup = null;
                // After a save the levels belong to the model: the next run still starts where these stand. Not where the run
                // was told to start: an empty level before them is closed up.
                ReadLastRun();
                if (lastRun != null && lastRun == running) KeepStart(lastRunStart);
            }
            else if (outcome == UiJobOutcome.Cancelled || result != null && result.cancelled)
                Report(UiState.Warning, "Cancelled: the LODGroup is as it was.");
            else
                Report(UiState.Error, failed?.Message ?? result?.error ?? "The levels could not be made. The Console says why.");
            SceneView.RepaintAll();
            Repaint();
        }

        /// <summary>The objects a run gave the suffix _LOD0: "Renamed: Crate → Crate_LOD0", the first three of many; null for none.</summary>
        internal static string Renamed(List<(string from, string to)> renamed)
        {
            if (renamed == null || renamed.Count == 0) return null;
            string words = "Renamed: " + string.Join(", ", renamed.Take(3).Select(r => $"{r.from} → {r.to}"));
            return renamed.Count > 3 ? words + $" and {renamed.Count - 3} more" : words;
        }

        void Report(UiState state, string error)
        {
            lastGenerationState = state;
            lastGenerationError = error;
            if (string.IsNullOrEmpty(error)) return;
            if (state == UiState.Error) UvtLog.Error($"[GenerateLOD] {error}");
            else UvtLog.Warn($"[GenerateLOD] {error}");
        }

        LodPipelineOps.Options BuildGenerationOptions(int startLod) =>
            RunOptions(startLod, LimitsAfter(generateLodRatios, Context != null ? LastRatioBefore(startLod) : 1));

        LodPipelineOps.Options RunOptions(int startLod, float[] ratios) => new LodPipelineOps.Options
        {
            count = generateLodCount, ratios = ratios, core = core,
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

        static int GetTriangleCount(Mesh mesh)
        {
            if (mesh == null) return 0;
            return LodMeshData.TriangleCount(mesh);
        }
    }
}
