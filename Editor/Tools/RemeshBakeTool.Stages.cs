// RemeshBakeTool.Stages.cs — the left column of Remesh & Bake: the model, the few settings most
// people need, the run, and under them the four stages, each closed with what it holds in its header.
using System;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;

namespace SashaRX.MeshLab
{
    internal sealed partial class RemeshBakeTool
    {
        static readonly string[] StageTitles = { "Remesh", "Simplify", "Normals & UV", "Bake" };
        static readonly string[] StageTooltips =
        {
            "Reads the original, closes its holes if asked, and builds one new surface around it (or boxes, or a rough hull).",
            "Takes away the triangles of the new surface that its shape does not need.",
            "Cuts the new mesh into UV islands, packs them into one texture, and sets which edges look hard.",
            "Paints the original's materials onto the new mesh's textures.",
        };
        static readonly string[] ShapeNames = { "Model surface", "Box per part", "Rough hull" };
        static readonly string[] BakeModeNames = { "Materials", "Lit look" };
        static readonly string[] TextureSizes = { "512", "1024", "2048", "4096" };
        static readonly int[] TextureSizeValues = { 512, 1024, 2048, 4096 };
        static readonly string[] SampleNames = { "1 (rough)", "4 (2×2)", "9 (3×3)", "16 (4×4)" };
        static readonly int[] SampleCounts = { 1, 4, 9, 16 };
        // The order of the list, the simplest lids first; the enum keeps the order it was saved with.
        static readonly string[] ClosureNames = { "Flat lids", "Curved lids", "Join two holes", "Automatic" };
        static readonly RemeshClosureMode[] ClosureModes =
            { RemeshClosureMode.Caps, RemeshClosureMode.SurfaceCaps, RemeshClosureMode.Bridge, RemeshClosureMode.Automatic };
        static readonly string[] BackfaceNames = { "As the materials show", "Always", "Never" };
        static readonly string[] RegularizeNames = { "Off", "Light", "Strong" };
        static readonly string[] HardEdgeNames = { "None (all smooth)", "By angle", "At UV islands", "At UV islands and by angle" };
        static readonly string[] WeightingNames = { "Larger faces count more", "Sharper corners count more", "Both" };
        static readonly string[] UnwrapperNames = { "Standard", "Dense" };
        static readonly string[] PackingNames = { "Automatic", "As cut", "Pack again" };

        const string Fold = "RemeshBake.Stage.";
        const string RunningBlock = "Remesh & Bake is running: wait, or press Cancel in the strip at the bottom.";
        const string OtherWorkBlock = "Another operation is running.";
        const string SelectFirst = "Select a model in the Hierarchy first.";

        static readonly RemeshSettings Default = new RemeshSettings();

        static float RunProgress => UvProgress.Current.active ? UvProgress.Current.fraction : -1f;

        // ── What the stages hold, and whether it is still of the settings and the model shown ──

        static readonly RemeshPipeline.Stage[] AllStages =
            { RemeshPipeline.Stage.Prepare, RemeshPipeline.Stage.Remesh, RemeshPipeline.Stage.Simplify, RemeshPipeline.Stage.Unwrap, RemeshPipeline.Stage.Bake };

        // Per stage, from Prepare: made with other settings or of another model. Read once a layout pass, which never walks
        // the original's renderers: the watch reads their state between repaints.
        readonly bool[] stale = new bool[5];
        // The left column read it in this pass: the right one, drawn after it, need not.
        bool staleIsRead;

        void ReadStale()
        {
            if (Event.current == null)
            {
                foreach (var stage in AllStages) stale[(int)stage + 1] = pipeline.IsStale(stage, settings, source);
                return;
            }
            // Another model is out of date whatever its state.
            string state = AnotherModel ? null : sourceWatch.StateOf(source ? source : pipeline.CapturedSource, settings.lod0Only, pipeline.PreparedState);
            foreach (var stage in AllStages) stale[(int)stage + 1] = pipeline.IsStaleBy(state, stage, settings, source);
        }

        bool OwnStale(RemeshPipeline.Stage stage) => stale[(int)stage + 1];

        // A stage is out of date with any stage before it.
        bool OutOfDate(RemeshPipeline.Stage stage)
        {
            for (int i = 0; i <= (int)stage + 1; ++i) if (stale[i]) return true;
            return false;
        }

        bool AnotherModel => source && pipeline.CapturedSource && source != pipeline.CapturedSource;

        /// <summary>A stage as its row shows it: running, stopped by an error, not run, out of date and why, or current.</summary>
        internal UiStage StageRow(RemeshPipeline.Stage stage)
        {
            if (Event.current == null) ReadStale();
            int i = (int)stage;
            bool first = stage == RemeshPipeline.Stage.Remesh;
            var row = new UiStage { Number = i + 1, Title = StageTitles[i], Tooltip = StageTooltips[i], Summary = pipeline.Summary(stage) };
            var running = pipeline.RunningStage; var failed = pipeline.FailedStage;
            if (pipeline.IsRunning && (running == stage || first && running == RemeshPipeline.Stage.Prepare))
            {
                row.State = UiState.Running;
                row.Progress = RunProgress;
            }
            else if (failed == stage || first && failed == RemeshPipeline.Stage.Prepare)
            {
                row.State = UiState.Error;
                row.Summary = "stopped by an error";
            }
            else if (!pipeline.Has(stage))
            {
                row.State = UiState.NotRun;
                row.Summary = first && pipeline.Has(RemeshPipeline.Stage.Prepare) ? "model read, no remesh yet" : SettingsWords(stage, settings);
            }
            else if (OutOfDate(stage))
            {
                row.State = UiState.Stale;
                row.StaleWords = AnotherModel ? "of another model" : OwnStale(stage) ? null :
                    first ? "the model changed" : "an earlier stage changed";
            }
            else if (first && pipeline.LeftOut.Count > 0 || stage == RemeshPipeline.Stage.Bake && pipeline.MissedShare > 0) row.State = UiState.Warning;
            else row.State = UiState.Ok;
            return row;
        }

        /// <summary>What a stage will do, in a few words: what its closed header says before it ran.</summary>
        internal static string SettingsWords(RemeshPipeline.Stage stage, RemeshSettings s)
        {
            switch (stage)
            {
                case RemeshPipeline.Stage.Remesh:
                    return s.sourceShape == RemeshShape.BoundingBox ? "a box per part" :
                        (s.sourceShape == RemeshShape.Hull ? $"a rough hull, {UiNumber.Count(s.hullTriangles)} triangles" : $"{UiNumber.Count(s.voxelResolution)} voxels") +
                        (ClosesHoles(s) ? ", closes holes" : "");
                case RemeshPipeline.Stage.Simplify:
                    return !s.simplify ? "off" : s.targetTriangles > 0 ? $"stops at {UiNumber.Count(s.targetTriangles)} triangles" : "as few triangles as the shape needs";
                case RemeshPipeline.Stage.Unwrap:
                    return $"{s.textureResolution} px, {s.padding} px between islands";
                default:
                    return (s.bakeMode == RemeshBakeMode.Beauty ? "lit look" : "materials") + (s.bakeSourceAO ? ", AO" : "");
            }
        }

        static bool ClosesHoles(RemeshSettings s) => s.planarCap && HolesApply(s);

        // Boxes have no holes to close, and a two-sided shell keeps open sheets open.
        static bool HolesApply(RemeshSettings s) => s.sourceShape == RemeshShape.Hull || s.sourceShape == RemeshShape.LOD0 && !s.shell;

        string StageBlockedBy(RemeshPipeline.Stage stage)
        {
            if (pipeline.IsRunning) return RunningBlock;
            if (UvProgress.IsActive) return UiJob.BusyReason ?? OtherWorkBlock;
            if (RemeshExporter.RenderPipelineProblem() is string problem) return problem;
            if (!source && (!pipeline.Has(RemeshPipeline.Stage.Prepare) || stage == RemeshPipeline.Stage.Prepare)) return SelectFirst;
            return null;
        }

        // A run of everything reads the model first.
        string RunAllBlockedBy() => StageBlockedBy(RemeshPipeline.Stage.Prepare);

        // ── The column ──

        public override void OnDrawSidebar()
        {
            if (Event.current.type == EventType.Layout) ReadForLayout();
            bool busy = pipeline.IsRunning;
            using (new EditorGUI.DisabledScope(busy))
            {
                DrawModel();
                UiSection.Draw("Main settings", DrawMainSettings,
                    "What most models need. The rest stands in the four stages below, and its defaults are good for a first run.");
            }
            UiSection.Gap();
            DrawRun(busy);
            if (pipeline.Has(RemeshPipeline.Stage.Bake)) DrawResult(busy);
            using (new EditorGUI.DisabledScope(busy))
            {
                DrawRemeshStage();
                DrawSimplifyStage();
                DrawUnwrapStage();
                DrawBakeStage();
            }
        }

        // Everything this column says is read here, once, before any of it is laid out. The window draws this column
        // first: what the canvas or the right column read later in the same pass (a source preview let go, a folder
        // found) would add or take a line of this one between its layout and its repaint, which IMGUI answers with an error.
        void ReadForLayout()
        {
            ReadStale();
            staleIsRead = true;
            settingsAreDefault = settings.IsDefault;
            SyncPreviewData();
            FindSaveFolder();
        }

        void DrawModel()
        {
            if (!source && pipeline.Nodes.Count == 0)
                UiEmptyState.Draw("No model selected", "Select a model's root object in the Hierarchy, or drag it into Source root. It has to stand in the open scene.");
            UiSection.Draw("Original model", () =>
            {
                SetSource(UiFields.Object("Source root",
                    "The original: the object the new mesh is made from, with everything under it. It follows the selection in the Hierarchy, except while a result is not saved. A model with LODs gives its LOD0.", source));
                if (source && previewSourceRoot == source && sourceEntries.Count > 0)
                    UiStatus.Note(RemeshPipeline.Count(sourceEntries.Count, "mesh", "meshes") + $", {UiNumber.Count(previewData.sourceTriangles)} triangles, " + Length(sourceLongestSide) + " across.");
                UiStatus.Note("Builds one light mesh with one material that looks like the original. The original is not changed.");
            }, "The model the new mesh is made from, and its size. Check here that the whole model is taken, not one part of it.");
        }

        const string ResetAll = "Reset All Settings";
        // No setting is changed, in the four stages either, as this column laid itself out. The settings are kept from one
        // model to the next, and a user who opens the tab anew sees by it that they are not the defaults.
        bool settingsAreDefault = true;

        void DrawMainSettings()
        {
            settings.sourceShape = (RemeshShape)UiFields.Popup("Shape",
                "What the new mesh is.\n\nModel surface: follows the original's own surface; the usual choice.\n\nBox per part: one box around each mesh, for buildings seen from far away.\n\n" +
                "Rough hull: a blocky outline of a few triangles that keeps the L or T of a house, its yard and its roof steps.", (int)settings.sourceShape, ShapeNames);
            if (settings.sourceShape == RemeshShape.LOD0)
            {
                settings.voxelResolution = UiFields.IntSlider("Voxel resolution",
                    "How fine the new surface is: small cubes along the model's longest side. Higher keeps smaller details and takes more memory and time. Lower is faster and rounder.",
                    settings.voxelResolution, 4, RemeshSettings.MaxVoxelResolution);
                if (VoxelSize > 0) UiStatus.Note("1 voxel = " + Length(VoxelSize) + ": smaller details and gaps are lost.");
            }
            else if (settings.sourceShape == RemeshShape.Hull)
            {
                settings.hullResolution = UiFields.IntSlider("Hull resolution",
                    "How fine the hull's blocks are: cubes along the model's longest side. Higher follows the outline closer; lower gives a simpler block.", settings.hullResolution, 8, 64);
                settings.hullTriangles = Mathf.Clamp(UiFields.Int("Hull triangles", "About how many triangles the hull gets. More keeps smaller steps of the outline.", settings.hullTriangles), 12, 100000);
            }
            else UiStatus.Note("Small parts and rods get no box: see 'Skip parts under' in Remesh.");
            using (new EditorGUI.DisabledScope(!settings.simplify))
                settings.targetTriangles = Mathf.Clamp(UiFields.Int("Stop at triangles",
                    "Simplify stops as soon as " + (settings.keepHierarchy ? "a part" : "the mesh") + " is down to this many triangles, or before that where Maximum error stops it: then more stay. " +
                    "A number here never gives fewer triangles than 0 does.\n\n0: it goes on until Maximum error (in Simplify) stops it. To get fewer triangles, raise Maximum error.",
                    settings.targetTriangles), 0, 5000000);
            UiStatus.Note(!settings.simplify ? "Off: Simplify is off, so the remesh keeps all its triangles." :
                settings.targetTriangles == 0 ? "0: as few as the shape needs." :
                settings.keepHierarchy ? "For each part: Keep hierarchy is on." : null);
            settings.textureResolution = SizeField("Texture size",
                "Width and height of the new textures. Larger keeps finer detail of the original's materials and takes more memory in the game.");
            settings.bakeMode = (RemeshBakeMode)UiFields.Popup("Bake mode",
                "What the new textures hold.\n\nMaterials: the original's colour, normals, metallic, occlusion and emission, to be lit by the game.\n\n" +
                "Lit look: the original as it looks in the scene now, with light, shadows and reflections in one texture; the material is unlit. For buildings far away that never change their light. " +
                "Shine is taken from where the Scene view's camera stands.", (int)settings.bakeMode, BakeModeNames);
            using (new EditorGUILayout.HorizontalScope())
            {
                UiStatus.Note(settingsAreDefault ? "The same settings serve every model." : "Changed from the defaults. The same settings serve every model.");
                // Not "Defaults", as the button of each Fine-tuning is called: that one puts back its own fold, and asks nothing.
                if (UiActions.Row(ResetAll, "Puts every setting of this tab back to its default, those of the four stages too. It asks first.", 2f * UiTheme.RowWideButtonWidth,
                        blockedBy: settingsAreDefault ? "Every setting is at its default." : null)
                    && UiDialogs.Ask(ResetAll, "Every setting of Remesh & Bake goes back to its default, in the four stages too.", "Reset All", "Cancel")) ResetSettings();
            }
        }

        int SizeField(string label, string tooltip)
        {
            int size = Math.Max(0, Array.IndexOf(TextureSizeValues, settings.textureResolution));
            return TextureSizeValues[UiFields.Popup(label, tooltip, size, TextureSizes)];
        }

        internal void ResetSettings()
        {
            JsonUtility.FromJsonOverwrite(JsonUtility.ToJson(new RemeshSettings()), settings);
            SaveSettings();
            Repaint();
        }

        // The run, and with a finished result that is not saved the save before it: one main button at a time.
        void DrawRun(bool busy)
        {
            const string run = "Run All Stages";
            const string tip = "Reads the model again and makes everything from it: the remesh, the simplified mesh, the UVs and the textures. It takes from seconds to minutes; you can work in other tabs meanwhile.";
            string blockedBy = RunAllBlockedBy();
            if (pipeline.Unsaved && !OutOfDate(RemeshPipeline.Stage.Bake))
            {
                DrawSavePrimary();
                if (UiActions.Button(run, tip, blockedBy: blockedBy)) Start(RemeshPipeline.Stage.Bake, true);
            }
            else if (UiActions.Primary(run, tip, blockedBy)) Start(RemeshPipeline.Stage.Bake, true);
            if (busy) return;
            if (pipeline.FailedStage is RemeshPipeline.Stage failed) UiStatus.Message(UiState.Error, $"Stopped in {FailedTitle(failed)}. " + pipeline.Failure);
            else UiStatus.Note(pipeline.Status);
        }

        static string FailedTitle(RemeshPipeline.Stage stage) => StageTitles[Math.Max(0, (int)stage)];

        // The error of the last run under the button of the stage it stopped in.
        void DrawFailure(RemeshPipeline.Stage stage)
        {
            if (!pipeline.IsRunning && pipeline.FailedStage is RemeshPipeline.Stage failed && Math.Max(0, (int)failed) == (int)stage)
                UiStatus.Message(UiState.Error, pipeline.Failure);
        }

        // ── Sizes: the settings that are a part of the model, said in metres ──

        // The size of this model's own, or 0: a source not read yet, or parts that each count by their own size.
        float Diagonal => settings.keepHierarchy || previewSourceRoot != source ? 0 : sourceDiagonal;
        float LongestSide => settings.keepHierarchy || previewSourceRoot != source ? 0 : sourceLongestSide;
        float VoxelSize => LongestSide / Mathf.Max(1, settings.sourceShape == RemeshShape.Hull ? settings.hullResolution : settings.voxelResolution);

        void SizeNote(float part, float whole, string of)
        {
            if (part <= 0) return;
            if (whole > 0) UiStatus.Note($"{UiNumber.Of(part, "0.####")} = {Length(part * whole)} on this model.");
            else if (settings.keepHierarchy) UiStatus.Note("A part of each mesh's own " + of + ": Keep hierarchy is on.");
        }

        /// <summary>A length in the scene in the unit it is read in: "1.25 m", "7.8 cm", "3 mm".</summary>
        internal static string Length(float metres)
        {
            var culture = System.Globalization.CultureInfo.InvariantCulture;
            return metres >= 10 ? metres.ToString("0.#", culture) + " m" : metres >= 1 ? metres.ToString("0.##", culture) + " m" :
                metres >= .01f ? (metres * 100).ToString("0.#", culture) + " cm" : (metres * 1000).ToString("0.##", culture) + " mm";
        }

        // ── 1 Remesh ──

        void DrawRemeshStage()
        {
            var stage = StageRow(RemeshPipeline.Stage.Remesh);
            if (!UiStageRow.Header(Fold + "Remesh", stage, openByDefault: false)) return;
            DrawLeftOut();
            settings.minPartSize = UiFields.Slider("Skip parts under",
                "Leaves out loose pieces smaller than this part of the model: bolts, handles, debris. Higher gives a simpler mesh and loses more detail, which 'Bake left-out parts' can still paint into the texture. 0 keeps everything.",
                settings.minPartSize, 0, 0.2f);
            SizeNote(settings.minPartSize, Diagonal, "size");
            settings.minRodVoxels = UiFields.Slider("Skip rods under (voxels)",
                "Leaves out pipes, cables and railings thinner than this many voxels: the remesh would break them into crumbs. Flat sheets stay however thin they are. Higher leaves out thicker rods; 0 keeps everything.",
                settings.minRodVoxels, 0, 4f);
            if (settings.minRodVoxels > 0 && VoxelSize > 0)
                UiStatus.Note($"Rods under {Length(settings.minRodVoxels * VoxelSize)} thick are left out (1 voxel = {Length(VoxelSize)}).");
            DrawLeftOutParts();
            settings.lod0Only = UiFields.Check("Ignore LOD1 and lower",
                "Leaves out meshes whose names end in _LOD1 and further. Turn it off only when such a name is no lower LOD in your model. A LOD Group always gives its LOD0 only.", settings.lod0Only);
            settings.keepHierarchy = UiFields.Check("Keep hierarchy",
                "Remeshes every mesh on its own and saves them as separate objects, each with its own material and textures. For models whose parts move or are switched on their own. Off: one mesh with one material, the cheapest to draw.",
                settings.keepHierarchy);
            DrawClosure();
            if (UiSection.Tuning(Fold + "Remesh.Tuning", RemeshTuningIsDefault(settings), ResetRemeshTuning)) DrawRemeshTuning();
            using (new EditorGUILayout.HorizontalScope())
            {
                if (UiStageRow.Action("Read Model", "Reads the meshes and textures, closes the holes, and stops: look at the holes and at what is left out before the remesh.",
                        stage, StageBlockedBy(RemeshPipeline.Stage.Prepare), UiRole.Check))
                    Start(RemeshPipeline.Stage.Prepare, false);
                if (UiStageRow.Action("Remesh", "Builds the new surface, after reading the model again where it changed.", stage, StageBlockedBy(RemeshPipeline.Stage.Remesh)))
                    Start(RemeshPipeline.Stage.Remesh, false);
            }
            DrawFailure(RemeshPipeline.Stage.Remesh);
        }

        // What the last read of the model did not take: the meshes it could not, and the parts under the two limits.
        void DrawLeftOut()
        {
            if (!pipeline.Has(RemeshPipeline.Stage.Prepare)) return;
            string meshes = RemeshSource.LeftOutWords(pipeline.LeftOut, pipeline.SourceMeshes);
            if (meshes != null)
            {
                UiStatus.Message(UiState.Warning, meshes);
                if (UiActions.Button("Show Left-Out Meshes", "Selects these meshes in the Hierarchy. Give them UVs or a material and run again, or leave them out."))
                {
                    var objects = new GameObject[pipeline.LeftOut.Count];
                    for (int i = 0; i < objects.Length; ++i) objects[i] = pipeline.LeftOut[i].renderer ? pipeline.LeftOut[i].renderer.gameObject : null;
                    SelectToLook(objects);
                }
            }
            if (pipeline.LimitsIgnored) UiStatus.Line(UiState.Warning, "Every part is under the two limits below, so nothing was left out.");
            if (pipeline.DroppedWords is string dropped)
                using (new EditorGUILayout.HorizontalScope())
                {
                    UiStatus.Line(UiState.NotRun, "Left out: " + dropped + ".");
                    if (UiActions.Row("Show Parts", "Paints them in the Scene view and in the canvas, as 'Show left-out parts' does.", UiTheme.RowWideButtonWidth)) ShowLeftOutParts(true);
                }
            UiStatus.Note(pipeline.ClosureSummary);
            UiStatus.Message(UiState.Warning, pipeline.ClosureSelectionWarning);
        }

        void DrawClosure()
        {
            if (settings.sourceShape == RemeshShape.BoundingBox) return;
            if (!HolesApply(settings))
            {
                UiStatus.Note("Close holes is off: Two-sided shell (in Fine-tuning) already handles open sheets.");
                return;
            }
            settings.planarCap = UiFields.Check("Close holes",
                "Puts lids on the open edges, so the model becomes solid. Use it when walls have no thickness or the bottom is open and the remesh comes out torn or hollow. " +
                "Every hole then has to be closed: one that cannot be stops the whole run. Before a long run press Read Model, which only reads the model and puts the lids on, and look at Holes on the right.\n\n" +
                "The lids take their colour from the original next to them. Where nothing of it is within the search distance they come out magenta.", settings.planarCap);
            if (!settings.planarCap) return;
            int method = Math.Max(0, Array.IndexOf(ClosureModes, settings.closureMode));
            settings.closureMode = ClosureModes[UiFields.Popup("Method",
                "Flat lids: a flat lid on each hole.\n\nCurved lids: a lid that bends with the edge of the hole, for round and saddle-shaped openings.\n\n" +
                "Join two holes: a tunnel between two holes, such as the two ends of a pipe's wall; needs exactly two hole numbers.\n\nAutomatic: chooses for each hole; try it first on a model with many.",
                method, ClosureNames)];
            bool allLoops = string.Equals(settings.planarCapLoops?.Trim(), "all", StringComparison.OrdinalIgnoreCase);
            bool chooseAll = UiFields.Check("All holes", "Closes every hole. Off: only the ones numbered below.", allLoops);
            if (chooseAll != allLoops) settings.planarCapLoops = chooseAll ? "all" : "0";
            if (chooseAll) return;
            settings.planarCapLoops = UiFields.Text("Hole numbers",
                "The holes to close, with commas between them: 0,1. The numbers stand in the list Hole on the right after Read Model; the first is 0.", settings.planarCapLoops);
            UiStatus.Note(pipeline.Has(RemeshPipeline.Stage.Prepare) && !string.IsNullOrEmpty(pipeline.ClosureLoopRanges)
                ? "Holes of the model: " + pipeline.ClosureLoopRanges : "Press Read Model to number the holes.");
        }

        internal static bool RemeshTuningIsDefault(RemeshSettings s) => s.solve == Default.solve && s.shell == Default.shell && s.trimToSource == Default.trimToSource &&
            s.sourceBackfaces == Default.sourceBackfaces && s.bridgeCapFallback == Default.bridgeCapFallback && s.planarCapLocalPlanes == Default.planarCapLocalPlanes &&
            Mathf.Approximately(s.capPlaneTolerance, Default.capPlaneTolerance);

        void ResetRemeshTuning()
        {
            settings.solve = Default.solve; settings.shell = Default.shell; settings.trimToSource = Default.trimToSource;
            settings.sourceBackfaces = Default.sourceBackfaces; settings.bridgeCapFallback = Default.bridgeCapFallback;
            settings.planarCapLocalPlanes = Default.planarCapLocalPlanes; settings.capPlaneTolerance = Default.capPlaneTolerance;
        }

        void DrawRemeshTuning()
        {
            if (settings.sourceShape == RemeshShape.LOD0)
            {
                settings.solve = UiFields.Check("Fit to original",
                    "Moves the new surface onto the original's. Off: it keeps the steps of the voxels, which is faster and seldom wanted.", settings.solve);
                settings.shell = UiFields.Check("Two-sided shell",
                    "Gives open sheets, such as cloth, a wall with no back or a roof plane, a thin body of their own instead of treating the model as solid. Use it when the original is mostly open sheets. Close holes is then not needed.", settings.shell);
                settings.trimToSource = UiFields.Check("Trim to original",
                    "Removes the back and the rim the remesh gives an open sheet, where the original has no surface. A solid model is left whole. Turn it off to keep the thin body, for example with Two-sided shell.", settings.trimToSource);
            }
            settings.sourceBackfaces = (RemeshBackfaces)UiFields.Popup("Back sides",
                "Whether the back of the original's faces is also a surface.\n\nAs the materials show: only where a material is set to draw both sides.\n\nAlways: everywhere; use it when a shader draws both sides without saying so.\n\n" +
                "Never: only the fronts.\n\nWhere backs count, the result's material draws both sides.", (int)settings.sourceBackfaces, BackfaceNames);
            if (!ClosesHoles(settings)) return;
            if (settings.closureMode == RemeshClosureMode.Bridge || settings.closureMode == RemeshClosureMode.Automatic)
                settings.bridgeCapFallback = UiFields.Check("Lids when joining fails",
                    "Where two holes cannot be joined, gives each a flat lid of its own. The parts can then be separate. Off: such holes stay open and are listed.", settings.bridgeCapFallback);
            settings.planarCapLocalPlanes = UiFields.Check("Lids over a corner",
                "Lets one lid bend along a line to close a hole that runs around a corner. Off: such holes stay open and are listed.", settings.planarCapLocalPlanes);
            settings.capPlaneTolerance = Mathf.Max(0, UiFields.Float("Flatness tolerance",
                "How far the edge of a hole may stand from flat and still get a flat lid, in the model's own units. Higher closes more uneven holes. The edge itself is never moved.", settings.capPlaneTolerance));
        }

        // ── 2 Simplify ──

        void DrawSimplifyStage()
        {
            var stage = StageRow(RemeshPipeline.Stage.Simplify);
            if (!settings.simplify && stage.State != UiState.Running)
            {
                stage.State = UiState.Skipped;
                stage.Summary = "off, all triangles stay";
            }
            bool simplify = settings.simplify;
            bool open = UiStageRow.Header(Fold + "Simplify", stage, ref simplify, openByDefault: false);
            settings.simplify = simplify;
            if (!open) return;
            settings.maximumError = UiFields.Slider("Maximum error",
                "How far the simpler surface may stand from the remesh. Higher gives fewer triangles and a coarser shape. Flat places lose their triangles first.", settings.maximumError, 0, 0.2f);
            SizeNote(settings.maximumError, LongestSide, "longest side");
            if (settings.targetTriangles > 0) UiStatus.Note($"It also stops at {UiNumber.Count(settings.targetTriangles)} triangles ('Stop at triangles' above).");
            if (UiSection.Tuning(Fold + "Simplify.Tuning", SimplifyTuningIsDefault(settings), ResetSimplifyTuning))
            {
                settings.regularize = (RemeshRegularize)UiFields.Popup("Even triangles",
                    "Keeps triangles alike in size. Off spends them where the shape needs them, which is best for most props; Light and Strong suit surfaces that bend or are painted per vertex.",
                    (int)settings.regularize, RegularizeNames);
                settings.preserveFolds = UiFields.Check("Keep folds",
                    "Keeps the line where a surface folds back on itself, as at the edge of a thin sheet. Off: such edges can melt together.", settings.preserveFolds);
                settings.pruneSmallParts = UiFields.Check("Remove small parts",
                    "Drops loose pieces that become smaller than the allowed error. Use it when crumbs float around the result.", settings.pruneSmallParts);
            }
            if (pipeline.Has(RemeshPipeline.Stage.Simplify) && pipeline.SimplifyError > 0)
                UiStatus.Note($"The surface moved by {UiNumber.Of(pipeline.SimplifyError, "0.####")} at most" + (LongestSide > 0 && !AnotherModel ? $" ({Length(pipeline.SimplifyError * LongestSide)})." : "."));
            if (UiStageRow.Action("Simplify", "Reduces the triangles, after bringing Remesh up to date.", stage, StageBlockedBy(RemeshPipeline.Stage.Simplify)))
                Start(RemeshPipeline.Stage.Simplify, false);
            DrawFailure(RemeshPipeline.Stage.Simplify);
        }

        internal static bool SimplifyTuningIsDefault(RemeshSettings s) =>
            s.regularize == Default.regularize && s.preserveFolds == Default.preserveFolds && s.pruneSmallParts == Default.pruneSmallParts;

        void ResetSimplifyTuning()
        {
            settings.regularize = Default.regularize; settings.preserveFolds = Default.preserveFolds; settings.pruneSmallParts = Default.pruneSmallParts;
        }

        // ── 3 Normals & UV ──

        void DrawUnwrapStage()
        {
            var stage = StageRow(RemeshPipeline.Stage.Unwrap);
            if (!UiStageRow.Header(Fold + "Unwrap", stage, openByDefault: false)) return;
            bool foil = settings.unwrapper == RemeshUnwrapper.Foil;
            settings.hardEdges = (RemeshHardEdges)UiFields.Popup("Hard edges",
                "Which edges look sharp in the light.\n\nAt UV islands: at the borders of the islands, smooth inside; best with a baked normal map.\n\nBy angle: where two faces meet sharply.\n\nNone: everything smooth.",
                (int)settings.hardEdges, HardEdgeNames);
            if (settings.hardEdges == RemeshHardEdges.Angle || settings.hardEdges == RemeshHardEdges.UvIslandsAndAngle)
                settings.normalCrease = UiFields.Slider("Hard over angle", "Faces that meet at more than this many degrees get a hard edge. Lower makes more edges hard.", settings.normalCrease, 0, 180);
            settings.padding = UiFields.IntSlider("Space between islands",
                "Pixels left free around each UV island, so that colours do not bleed over when the texture is seen from far. More is safer and leaves less room for detail.", settings.padding, 1, 32);
            settings.unwrapper = (RemeshUnwrapper)UiFields.Popup("Unwrap method",
                "Standard: careful islands, with the options in Fine-tuning (xatlas).\n\nDense: fills the texture better and is faster, with more stretch in the islands (foil). After Cancel it takes a few seconds to stop.",
                (int)settings.unwrapper, UnwrapperNames);
            if (foil)
            {
                settings.foilPacking = (RemeshFoilPacking)UiFields.Popup("Pack islands",
                    "Who places the islands in the texture.\n\nAutomatic: they stay as they were cut, and are packed again only where two stand too close.\n\n" +
                    "As cut: always as they were cut; some may stand closer than Space between islands.\n\nPack again: always packed again, with the packing options in Fine-tuning.",
                    (int)settings.foilPacking, PackingNames);
                UiStatus.Note(FoilPackingWords(settings));
                settings.foilStretchLimit = UiFields.Slider("Stretch limit",
                    "How much an island may stretch before it is cut again. Lower stretches less and makes more islands. 4.2 is the usual value.", settings.foilStretchLimit, 2.5f, 20f);
            }
            else
                settings.reduceUvFragmentation = UiFields.Check("Fewer islands",
                    "Tries two more ways to cut the mesh and keeps the one with fewer islands, if it does not stretch much more. Fewer islands mean fewer seams. It takes up to three times as long.", settings.reduceUvFragmentation);
            settings.mergeCharts = UiFields.Check("Merge islands",
                "Joins neighbouring islands where their edges fit together, for fewer seams. It adds one more packing.", settings.mergeCharts);
            if (UiSection.Tuning(Fold + "Unwrap.Tuning", UnwrapTuningIsDefault(settings), ResetUnwrapTuning)) DrawUnwrapTuning(foil);
            if (UiStageRow.Action("Unwrap", "Makes the UVs and normals, after bringing the earlier stages up to date.", stage, StageBlockedBy(RemeshPipeline.Stage.Unwrap)))
                Start(RemeshPipeline.Stage.Unwrap, false);
            DrawFailure(RemeshPipeline.Stage.Unwrap);
        }

        internal static bool UnwrapTuningIsDefault(RemeshSettings s) => s.normalWeighting == Default.normalWeighting && Mathf.Approximately(s.normalSmoothing, Default.normalSmoothing) &&
            (s.chartMaxCost, s.chartNormalDeviation, s.chartNormalSeam, s.chartStraightness, s.chartRoundness, s.maxChartArea, s.maxChartBoundary).Equals(
                (Default.chartMaxCost, Default.chartNormalDeviation, Default.chartNormalSeam, Default.chartStraightness, Default.chartRoundness, Default.maxChartArea, Default.maxChartBoundary)) &&
            s.chartIterations == Default.chartIterations &&
            s.packRotate == Default.packRotate && s.packBlockAlign == Default.packBlockAlign && s.packBruteForce == Default.packBruteForce;

        void ResetUnwrapTuning()
        {
            settings.normalWeighting = Default.normalWeighting; settings.normalSmoothing = Default.normalSmoothing;
            settings.ApplyDefaultXatlasSettings();
        }

        void DrawUnwrapTuning(bool foil)
        {
            settings.normalWeighting = (RemeshNormalWeighting)UiFields.Popup("Normal weighting",
                "Which faces decide the shading of a smooth corner. Larger faces count more: large flat faces stay flat in the light (as a weighted normals modifier does). Sharper corners count more: suits bevels.",
                (int)settings.normalWeighting, WeightingNames);
            settings.normalSmoothing = UiFields.Slider("Normal smoothing",
                "Evens out the shading along the surface, up to the hard edges. Higher hides small dents of the remesh and softens the shape. 0: off.", settings.normalSmoothing, 0, 10);
            if (!foil)
            {
                settings.chartMaxCost = UiFields.Slider("Island growth", "How far one island may grow before a new one starts. Higher: fewer, larger islands that stretch more.", settings.chartMaxCost, 0.1f, 10);
                settings.chartNormalDeviation = UiFields.Slider("Avoid bends", "How much an island avoids running over bent places. Higher: flatter islands with less stretch, and more of them.", settings.chartNormalDeviation, 0, 10);
                settings.chartNormalSeam = UiFields.Slider("Cut at hard edges", "How much the borders of islands prefer to lie on hard edges, where a seam does not show. At 1000 they always do.", settings.chartNormalSeam, 0, 1000);
                settings.chartStraightness = UiFields.Slider("Straight borders", "How much islands prefer straight borders, which pack closer.", settings.chartStraightness, 0, 20);
                settings.chartRoundness = UiFields.Slider("Compact islands", "How much islands prefer a compact shape to a long, thin one.", settings.chartRoundness, 0, 1);
                settings.chartIterations = UiFields.IntSlider("Passes", "How often the islands are improved. More takes longer; past a few it changes little.", settings.chartIterations, 1, 16);
            }
            if (!foil || settings.mergeCharts)
            {
                settings.maxChartArea = Mathf.Max(0, UiFields.Float("Largest island area", "No island gets larger than this area, in the model's own units squared. 0: no limit.", settings.maxChartArea));
                settings.maxChartBoundary = Mathf.Max(0, UiFields.Float("Longest island border", "No island's border gets longer than this, in the model's own units. 0: no limit.", settings.maxChartBoundary));
            }
            settings.packRotate = UiFields.Check("Rotate islands", "Lets the packing turn islands to fill the texture better. Turn it off when the direction of a pattern matters.", settings.packRotate);
            settings.packBlockAlign = UiFields.Check("Align to 4×4 blocks", "Starts islands on blocks of 4×4 pixels, so that compressed textures bleed less at the borders. It packs a little looser.", settings.packBlockAlign);
            settings.packBruteForce = UiFields.Check("Best packing (slow)", "Tries every place for every island: a fuller texture for a much longer wait. For the last run.", settings.packBruteForce);
            if (foil) UiStatus.Note("The three packing options work only when the islands are packed again.");
        }

        // One line under Pack islands: what the stage will do with these settings.
        static string FoilPackingWords(RemeshSettings settings)
        {
            switch (settings.foilPacking)
            {
                case RemeshFoilPacking.Foil:
                    return "Some islands may stand closer than Space between islands.";
                case RemeshFoilPacking.Xatlas:
                    return "The islands are packed again with the space set above.";
                default:
                    int limit = FoilUnwrap.MaxPadding(settings.textureResolution);
                    return settings.padding > limit
                        ? $"This method leaves {limit} px at most at this texture size, so the islands will be packed again."
                        : "Packed again only if two islands stand too close.";
            }
        }

        // ── 4 Bake ──

        void DrawBakeStage()
        {
            var stage = StageRow(RemeshPipeline.Stage.Bake);
            if (!UiStageRow.Header(Fold + "Bake", stage, openByDefault: false)) return;
            bool surface = settings.sourceShape == RemeshShape.LOD0;
            if (surface)
            {
                settings.projectionDistance = UiFields.Slider(SearchDistance,
                    "How far from the new surface the bake looks for the original, as a part of the model's size. Raise it when magenta spots stay in the texture; lower it when a wall takes colours from what stands behind it. 'Show search distance' on the right draws it.",
                    settings.projectionDistance, 0.001f, 0.2f);
                SizeNote(settings.projectionDistance, Diagonal, "size");
            }
            else
            {
                settings.proxyDepth = UiFields.Slider(SearchDepth,
                    "How deep behind a face of the box or hull the bake looks for the original, as a part of the model's size. Raise it when parts of the texture stay empty; lower it when a face shows what stands across a yard. Deeper takes longer.",
                    settings.proxyDepth, 0.01f, 1f);
                SizeNote(settings.proxyDepth, Diagonal, "size");
            }
            DrawMissed();
            settings.bakeFilteredParts = UiFields.Check("Bake left-out parts",
                "Paints the small parts and rods the remesh left out into the texture: bolts and railings stay visible as a picture. Only Bake has to run again.", settings.bakeFilteredParts);
            settings.transferVertexColor = UiFields.Check("Vertex colour", "Copies the original's vertex colours (RGB) onto the new mesh's vertices. For shaders that read them.", settings.transferVertexColor);
            settings.transferVertexAlpha = UiFields.Check("Vertex alpha", "Copies the original's vertex alpha onto the new mesh's vertices. For shaders that read it, for example as a mask.", settings.transferVertexAlpha);
            if (pipeline.Has(RemeshPipeline.Stage.Remesh) && !pipeline.SourceHasColors && (settings.transferVertexColor || settings.transferVertexAlpha))
                UiStatus.Note("The original has no vertex colours: the new mesh gets white.");
            settings.bakeSourceAO = UiFields.Check("Bake AO",
                "Calculates the soft shadows in the original's corners and gaps (ambient occlusion) for the occlusion texture. Off: only the original's own occlusion map is copied. It adds minutes on large models.", settings.bakeSourceAO);
            if (settings.bakeSourceAO)
            {
                settings.sourceAO ??= new SourceAoSettings();
                TextureAoBakePanel.DrawSourceSettings(settings.sourceAO);
                settings.multiplySourceAO = UiFields.Check("With the material's AO", "Multiplies the calculated AO by the original material's own occlusion map, to keep what is painted there.", settings.multiplySourceAO);
            }
            if (UiSection.Tuning(Fold + "Bake.Tuning", BakeTuningIsDefault(settings), ResetBakeTuning)) DrawBakeTuning(surface);
            if (UiStageRow.Action("Bake", "Makes the textures, after bringing the earlier stages up to date.", stage, StageBlockedBy(RemeshPipeline.Stage.Bake)))
                Start(RemeshPipeline.Stage.Bake, false);
            DrawFailure(RemeshPipeline.Stage.Bake);
        }

        const string SearchDistance = "Search distance", SearchDepth = "Search depth";

        // The part of the texture that found no original, with the one slider that helps: on the model's surface it is a
        // fault, painted magenta; a face of a box or a hull often has nothing behind it, and is filled.
        void DrawMissed()
        {
            if (pipeline.IsRunning || !pipeline.Has(RemeshPipeline.Stage.Bake)) return;
            UiStatus.Message(UiState.Warning, MissedWords(pipeline.MissedShare));
            UiStatus.Note(EmptyWords(pipeline.EmptyShare));
        }

        internal static string MissedWords(double share) => share <= 0 ? null :
            RemeshPipeline.Percent(share) + $" of the texture found no original (magenta). Raise '{SearchDistance}' in Bake and press Bake.";

        internal static string EmptyWords(double share) => share <= 0 ? null :
            RemeshPipeline.Percent(share) + $" of the texture has nothing of the original behind it and takes the colour beside it. That is usual for a box or a hull. If a side looks smeared, raise '{SearchDepth}' in Bake and press Bake.";

        internal static bool BakeTuningIsDefault(RemeshSettings s) => Mathf.Approximately(s.cageSmoothing, Default.cageSmoothing) && s.cageFit == Default.cageFit && s.bakeSamples == Default.bakeSamples &&
            s.dilationRadius == Default.dilationRadius && s.gpuProjection == Default.gpuProjection && s.vertexColorTint == Default.vertexColorTint;

        void ResetBakeTuning()
        {
            settings.cageSmoothing = Default.cageSmoothing; settings.cageFit = Default.cageFit; settings.bakeSamples = Default.bakeSamples;
            settings.dilationRadius = Default.dilationRadius; settings.gpuProjection = Default.gpuProjection; settings.vertexColorTint = Default.vertexColorTint;
        }

        void DrawBakeTuning(bool surface)
        {
            if (surface)
            {
                settings.cageFit = UiFields.Check("Adapt search distance",
                    "Measures how far the original really is at each place and looks that far, up to 8 times the distance above. Fewer magenta spots, and no far search where it is not needed.", settings.cageFit);
                settings.cageSmoothing = UiFields.Slider("Smooth directions",
                    "Evens out the directions the bake looks in. Raise it when straight lines come out wavy in the texture. 0: straight out from each face.", settings.cageSmoothing, 0f, 10f);
            }
            int samples = Math.Max(0, Array.IndexOf(SampleCounts, settings.bakeSamples));
            settings.bakeSamples = SampleCounts[UiFields.Popup("Samples per pixel",
                "How many looks at the original make one pixel of the texture. More gives smoother fine patterns and edges, and takes that much longer.", samples, SampleNames)];
            settings.dilationRadius = Mathf.Clamp(UiFields.Int("Extra bleed (px)",
                "How far each island's colour is spread past its border, beyond Space between islands. It hides seams when the texture is seen small. 0: only the space itself is filled.",
                settings.dilationRadius), 0, RemeshSettings.MaxDilationRadius);
            settings.vertexColorTint = UiFields.Check("Tint by vertex colour",
                "Multiplies the baked colour by the original's vertex colour, as shaders do that tint by it. Turn it off when the original's shader ignores vertex colour. No effect on models without it.", settings.vertexColorTint);
            using (new EditorGUI.DisabledScope(!GpuBvh.Supported))
                settings.gpuProjection = UiFields.Check("Use the GPU", "Bakes on the graphics card: the same result, several times faster on large textures. Turn it off if the driver gives trouble.", settings.gpuProjection);
            if (!GpuBvh.Supported) UiStatus.Note("Off: this computer's graphics card cannot do it, so the processor bakes.");
        }

        // ── The run ──

        // Runs the clicked stage, first bringing every earlier stage up to date (missing
        // output or changed settings). "Run All Stages" makes everything again. A result that
        // is not saved is asked about first: the run lets it go before it has a new one.
        void Start(RemeshPipeline.Stage target, bool all) => WhenResultMayGo(() => Begin(target, all));

        void Begin(RemeshPipeline.Stage target, bool all)
        {
            if (pipeline.IsRunning) return;
            // Preview caches key on mesh instances the run is about to destroy.
            previews.Invalidate();
            ForgetSave();
            _ = ShowWhenDone(all ? pipeline.Run(source, settings, RemeshPipeline.Stage.Prepare, target) : pipeline.RunUpTo(source, settings, target), target);
            // Run() has already changed the sidebar (cleared results); end this event before
            // IMGUI asks for controls the layout pass never registered. Kept synchronous:
            // ExitGUI must unwind this GUI event's stack.
            if (Event.current != null) GUIUtility.ExitGUI();
        }

        // The caller discards the task, so a failure past the pipeline's own catch would
        // otherwise vanish as an unobserved task exception; it is logged here instead,
        // as the former async void did through Unity's synchronization context.
        async Task ShowWhenDone(Task<bool> run, RemeshPipeline.Stage target)
        {
            bool ok;
            try { ok = await run; }
            catch (Exception e) { UvtLog.Error("[Remesh] Stage failed: " + e); OwnWorkCutShort(); Repaint(); return; }
            if (ok)
                previews.Show(target == RemeshPipeline.Stage.Prepare ? RemeshPreview.Stage.Closure : target == RemeshPipeline.Stage.Remesh ? RemeshPreview.Stage.Remesh :
                    target == RemeshPipeline.Stage.Simplify ? RemeshPreview.Stage.Simplified : RemeshPreview.Stage.Result);
            else
            {
                OwnWorkCutShort();
                // The stopped stage's meshes are gone, also those made during the run.
                previews.Invalidate();
                if (pipeline.Has(RemeshPipeline.Stage.Prepare) && !pipeline.Has(RemeshPipeline.Stage.Remesh))
                    previews.Show(RemeshPreview.Stage.Closure);
            }
            Repaint();
        }
    }
}
