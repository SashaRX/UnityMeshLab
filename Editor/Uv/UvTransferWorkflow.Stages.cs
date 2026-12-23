// UvTransferWorkflow.Stages.cs — the pipeline's five stages and their settings, as the UV2 Transfer tab shows them:
// under Fine-tuning, closed until asked for, since the run needs none of them to be looked at. The stages are
// UiStageRow headers like Remesh & Bake's and Foliage Normals': number, state, title, what the stage holds,
// "(settings changed)" while its result is older than its settings, a switch for the run; a stage that failed or left
// meshes out says why under its row. What is experimental stands in a fold of its own after them.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    public partial class UvTransferWorkflow
    {
        const string RepackOnly = "Repack Only", TransferToLods = "Transfer to LODs";

        static readonly string[] StageTitles =
            { "", "Check Texture UVs (UV0)", "Join False Seams", "Separate Mirrored Halves", "Repack Islands", TransferToLods };

        static readonly string[] StageTooltips =
        {
            "",
            "Counts the islands of the texture UV and looks for false seams. Quick, and changes nothing.",
            "Joins vertices that were split though the texture UV runs on across them, so an island is not cut there. "
                + "Mirrored and repeated islands are never joined.",
            "Two halves of a mirrored texture lie on one place in the texture UV. Each gets a place of its own here, since the "
                + "light on it is its own.",
            "Packs the islands of the source LOD into a square without overlaps: the new lightmap UV.",
            "Lays the source LOD's lightmap UV on the other LODs, so the light sits on the same places on every LOD.",
        };

        // The stage a single-stage run (Repack Only, Transfer to LODs) works on; 0 while none runs.
        int soloStage;

        // What each stage's settings were when its result was made: a result older than its settings is out of date.
        readonly string[] stageSettingsAtRun = new string[kStageCount];

        // ──────────────── Fine-tuning ────────────────

        // Fine-tuning's settings against their defaults, read on the layout pass: the whole of them is one comparison.
        UvTransferPipelineSettings tuningNow, tuningDefaults;
        bool tuningIsDefault = true;

        void ReadTuning()
        {
            if (tuningNow != null && Event.current.type != EventType.Layout) return;
            tuningNow = CurrentSettings();
            tuningDefaults = UvTransferPipelineSettings.Defaults().WithShownFrom(tuningNow);
            tuningIsDefault = ctx.SourceLodIndex == 0 && tuningNow.Json() == tuningDefaults.Json();
        }

        void DrawFineTuning()
        {
            UiSection.Gap();
            ReadTuning();
            if (!UiSection.Tuning(Fold + "Tuning", tuningIsDefault, () =>
                {
                    UseSettings(tuningDefaults);
                    ctx.SourceLodIndex = 0;
                }, SettingsHeld ? "A run reads the settings as it goes: wait until it is over." : null)) return;

            if (ctx.LodGroup != null)
                // A run reads the source LOD target by target: it holds still while one is in flight.
                using (new EditorGUI.DisabledScope(SettingsHeld))
                    ctx.SourceLodIndex = UiFields.IntSlider("Source LOD",
                        "The LOD whose texture UV the new layout is made from; the other LODs take it. LOD0 is right unless its texture UV is worse than another LOD's.",
                        ctx.SourceLodIndex, 0, Mathf.Max(0, ctx.LodCount - 1));
            DrawLodTicks();
            DrawStages();
            UiStatus.Note(SettingsPlaceWords(settingsFromModel, SettingsFile));
        }

        string SettingsFile => string.IsNullOrEmpty(selectedSidecarPath)
            ? SavesToSidecar ? SavedFileName(true) : null : System.IO.Path.GetFileName(selectedSidecarPath);

        // The ticks of a model of one mesh, a LOD each: a model of several has them in its list at the right of the canvas,
        // and nowhere else.
        void DrawLodTicks()
        {
            var entries = ctx.MeshEntries.Where(e => e.renderer != null && e.originalMesh != null).ToList();
            if (entries.Count < 2 || MeshParts(entries).Count > 1) return;
            int included = entries.Count(e => e.include);
            if (!UiSection.Fold(Fold + "Lods", "LODs to work on", false,
                    included == entries.Count ? "all" : included + " of " + entries.Count)) return;
            using (new EditorGUI.DisabledScope(SettingsHeld))
                foreach (var e in entries) DrawTickRow(e, 0f);
        }

        // A mesh of one LOD: its tick, the LOD, what it holds and its size.
        void DrawTickRow(MeshEntry e, float indent)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                if (indent > 0f) GUILayout.Space(indent);
                bool include = e.include;
                if (UiFields.RowTick(ref include, "Work on this LOD", "Ticked: a run works on this LOD of the mesh. Not ticked: it keeps the UV2 it has."))
                    SetIncluded(new[] { e }, include);
                string tris = MeshHygieneUtility.GetTriangleCount(e.originalMesh).ToString("N0", CultureInfo.InvariantCulture) + " tris";
                string tooltip = e.renderer.name + ", " + tris + "\n" + HeldWords(e) + "\nTicked: a run works on it. Not ticked: it keeps the UV2 it has.";
                GUILayout.Label(UiContent.Temp("LOD" + e.lodIndex + (e.lodIndex == ctx.SourceLodIndex && !WithoutLodGroup ? " (source)" : ""), tooltip),
                    EditorStyles.miniLabel, GUILayout.MinWidth(UiTheme.SmallLabelWidth));
                GUILayout.FlexibleSpace();
                GUILayout.Label(UiContent.Temp(tris, tooltip), EditorStyles.miniLabel, GUILayout.ExpandWidth(false));
            }
        }

        static string HeldWords(MeshEntry entry)
        {
            if (entry.repackedMesh != null) return "A new UV2, not saved: packed.";
            if (entry.transferredMesh != null) return "A new UV2, not saved: from the source LOD.";
            return entry.hasExistingUv2 ? "Has a lightmap UV (UV2) of its own." : "Has no lightmap UV (UV2) yet.";
        }

        // The stages without folds: a stage switched on shows its settings at once (Sasha: folds only added clicks).
        void DrawStages()
        {
            StageSwitch(1, ref stageRunAnalyzeUv0);
            DrawStageProblem(1);

            if (StageSwitch(2, ref stageRunWeldUv0))
                using (new EditorGUI.DisabledScope(SettingsHeld))
                    stageWeldRunMeshopt = UiFields.Check("Sort triangles first",
                        "Orders the triangles for the graphics card before the join. Changes no shape and no UV.", stageWeldRunMeshopt);
            DrawStageProblem(2);

            bool runSym = !skipSymmetrySplitStep;
            if (StageSwitch(3, ref runSym)) DrawSymmetryStageSettings();
            skipSymmetrySplitStep = !runSym;
            DrawStageProblem(3);

            // Repack Only stays at hand with the stage switched off for the full run: the switch is not the action.
            if (StageSwitch(4, ref stageRunRepack))
                // Per-mesh repack reads these group by group: they hold still while a run is in flight.
                using (new EditorGUI.DisabledScope(SettingsHeld))
                    DrawRepackSettings();
            DrawRepackOnlyAction();
            DrawStageProblem(4);

            if (WithoutLodGroup)
            {
                // The step stays in the list, marked as not needed, so the order reads the same.
                UiStatus.Line(UiState.Skipped, "5  " + TransferToLods + ": no other LODs",
                    "A model without a LODGroup has only LOD0: its new UV2 is the result of Repack Islands.");
                return;
            }
            // Transfer alone too: a repacked layout goes to the LODs whether the run includes the stage or not.
            StageSwitch(5, ref stageRunTransfer);
            DrawTransferAction();
            DrawStageProblem(5);
        }

        // A run reads the switches stage by stage: they hold still with the settings.
        bool StageSwitch(int n, ref bool on)
        {
            using (new EditorGUI.DisabledScope(SettingsHeld)) return UiStageRow.Switch(Stage(n), ref on);
        }

        void DrawStageProblem(int n)
        {
            var state = Stage(n).State;
            if (state != UiState.Error && state != UiState.Warning) return;
            UiStatus.Line(state, StageProblem(n) ?? "It failed. The Console has the details.");
        }

        void DrawSymmetryStageSettings()
        {
            // A run in flight reads a stage's settings as it reaches the stage: they hold still until it is over.
            using var running = new EditorGUI.DisabledScope(SettingsHeld);
            int by = UiFields.Popup("Separate halves by",
                "How far apart two islands on one place of the texture UV must stand on the model to be two halves.\n"
                + "Best of three: the run tries three distances and keeps the one with the fewest faults.\n"
                + "Island size: the distance follows each island's own size.",
                (int)SymmetrySplitMode, new[] { "Best of three (default)", "Island size" });
            // The way in use is one for every workflow: a sweep's stays.
            if (!SettingsHeld) UseThreshold(by);
            // Advanced / debug-only toggle — hidden from production UI.
            if (DebugUi.Enabled)
                splitTargetsInSymmetryStep = UiFields.Check("Separate on every LOD",
                    "Debug. Off: only the source LOD's mirrored halves are separated; the other LODs take their UV2 from it. " +
                    "On: every ticked LOD's own mesh is separated too, each surface kept the same across the LODs.",
                    splitTargetsInSymmetryStep);
        }

        // ──────────────── Repack Islands: every setting, in one place ────────────────

        // Atlas per mesh stands over the meshes' list at the right of the canvas (UvTransferWorkflow.MeshParts.cs), the
        // density or the resolution itself at the top of the page.

        void DrawRepackSettings()
        {
            int fixedSize = ctx.RepackResolutionMode == ResolutionMode.Manual ? 1 : 0;
            fixedSize = UiFields.Popup("Layout size from",
                "Texels per meter: the layout is as large as the model's surface needs, a power of two from 64 to 4096 pixels.\n"
                + "A fixed resolution: the layout has the size you give, whatever the model's size.",
                fixedSize, new[] { "Texels per meter (default)", "A fixed resolution" });
            ctx.RepackResolutionMode = fixedSize == 1 ? ResolutionMode.Manual : ResolutionMode.AutoFromTexelDensity;

            ctx.ShellPaddingPx = UiFields.IntSlider("Island spacing (px)",
                "Empty pixels between two islands. More: no light bleeds from one to the next in a small lightmap. Less: a tighter layout.",
                ctx.ShellPaddingPx, 0, 16);
            ctx.BorderPaddingPx = UiFields.IntSlider("Border spacing (px)",
                "Empty pixels between the islands and the edge of the square. Unity leaves room around each object's own part of a lightmap, so 0 is enough there.",
                ctx.BorderPaddingPx, 0, 16);

            if (UiSection.Fold(Fold + "Repack.Quality", "Packing", false, PackingSummary())) DrawPackingControls();
            if (UiSection.Fold(Fold + "Repack.Islands", "Islands", false, IslandsChanged ? "changed" : null)) DrawIslandControls();
            if (UiSection.Fold(Fold + "Repack.Compression", "Filtering & compression", false, ctx.XatlasBlockAlign ? "aligned to 4×4 blocks" : null))
                DrawCompressionControls();
            if (DebugUi.Enabled && UiSection.Fold(Fold + "Repack.Advanced", "Advanced (debug)", false)) DrawRepackAdvancedControls();
        }

        void DrawRepackOnlyAction()
        {
            // Copies of one FBX mesh are packed once, as in the full pipeline.
            if (UiStageRow.Action(RepackOnly, "Pack the source LOD's islands again with the settings here, and do nothing else: no seams joined, "
                    + "no halves separated, and the other LODs keep the old layout until " + TransferToLods + ".",
                    Stage(4), RunBlockedBy ?? NoSourceTicked(null)))
                RunStage(4, ExecRepackOnlyAsync, RepackOnly);
        }

        // One action on both pages: the same words, the same reasons it is off.
        void DrawTransferAction()
        {
            // Why Transfer cannot run is the button's tooltip, never a line of its own: the column keeps its height
            // whatever is ticked (Sasha: a line that comes and goes makes the panel jump).
            if (UiStageRow.Action(TransferToLods, "Lay the source LOD's lightmap UV on the other ticked LODs again: the new layout, or without one the UV2 the source LOD already has.",
                    Stage(5), TransferBlocked))
                RunStage(5, ExecTransferAllAsync, TransferToLods);
        }

        string TransferBlocked
        {
            get
            {
                if (Busy != null) return Busy;
                if (!HasIncludedTransferTargets(ctx.MeshEntries, ctx.SourceLodIndex)) return "No other LOD is ticked: tick a mesh of another LOD.";
                return HasTransferSource() ? null : $"LOD{ctx.SourceLodIndex} has no lightmap UV yet: make it first.";
            }
        }

        string PackingSummary()
        {
            int precision = Mathf.Max(1, ctx.InternalOversample);
            return precision > 1 ? "precision " + precision + "×" : ctx.XatlasBruteForce ? "thorough" : "quick";
        }

        bool IslandsChanged => tuningNow.textureAspect != tuningDefaults.textureAspect || tuningNow.evenDensity != tuningDefaults.evenDensity
            || tuningNow.fixStretched != tuningDefaults.fixStretched || !Mathf.Approximately(tuningNow.stretchThreshold, tuningDefaults.stretchThreshold)
            || tuningNow.relaxIterations != tuningDefaults.relaxIterations || !Mathf.Approximately(tuningNow.coverage, tuningDefaults.coverage);

        void DrawPackingControls()
        {
            int[] osValues = { 1, 2, 4, 8, 16 };
            string[] osLabels = { "1×", "2×", "4× (default)", "8×", "16×" };
            int osIdx = Math.Max(0, Array.IndexOf(osValues, Mathf.Max(1, ctx.InternalOversample)));
            osIdx = UiFields.Popup("Packing precision",
                "The islands are packed on a grid this many times finer than the lightmap's pixels. Higher: small islands get as many pixels for "
                + "their size as large ones. Slower. Above 1× the thorough packing is off.",
                osIdx, osLabels);
            ctx.InternalOversample = osValues[Mathf.Clamp(osIdx, 0, osValues.Length - 1)];

            // Off it shows no tick: the layout is not packed that way, whatever is kept for 1×.
            bool thoroughRuns = IsBruteForcePackAvailable(ctx.InternalOversample);
            using (new EditorGUI.DisabledScope(!thoroughRuns))
            {
                bool thorough = UiFields.Check("Thorough packing",
                    "Tries every place for every island: a tighter layout, slower to make. Works at a packing precision of 1× only.",
                    thoroughRuns && ctx.XatlasBruteForce);
                if (thoroughRuns) ctx.XatlasBruteForce = thorough;
            }
            UiStatus.Note(thoroughRuns ? "Slower to make, and tighter." : "Needs a packing precision of 1×.");

            ctx.XatlasRotateCharts = UiFields.Check("Turn islands to fit", "Islands may be turned to pack tighter. Off: every island stands as in the texture UV.",
                ctx.XatlasRotateCharts);
            using (new EditorGUI.DisabledScope(!ctx.XatlasRotateCharts))
                ctx.XatlasRotateChartsToAxis = UiFields.Check("Straighten islands",
                    "A slanted island is turned upright before it is packed. Off: islands turn by quarter turns only.", ctx.XatlasRotateChartsToAxis);

            ctx.XatlasMaxChartSize = Mathf.Max(0, UiFields.Int("Largest island (px)",
                "An island longer than this is made smaller, so that one huge island does not make the layout larger than asked. 0: no limit.",
                ctx.XatlasMaxChartSize));
        }

        void DrawIslandControls()
        {
            ctx.CorrectSourceTextureAspect = UiFields.Check("Correct for texture shape",
                "Islands laid out for a texture that is not square are evened out for the square lightmap, by the material's texture size and tiling.",
                ctx.CorrectSourceTextureAspect);
            ctx.NormalizeTexelDensity = UiFields.Check("Even density",
                "Each island gets room by its size on the model, so the light is equally fine everywhere. Off: the islands keep the sizes they have in the texture UV.",
                ctx.NormalizeTexelDensity);
            using (new EditorGUI.DisabledScope(!ctx.NormalizeTexelDensity))
            {
                ctx.ReparameterizeStretchedShells = UiFields.Check("Fix stretched islands",
                    "A stretched island is flattened again (ARAP). The new shape is kept only where it is better, with no face collapsed or overlapping for it.",
                    ctx.ReparameterizeStretchedShells);
                using (new EditorGUI.DisabledScope(!ctx.ReparameterizeStretchedShells))
                {
                    ctx.StretchThreshold = UiFields.Slider("Fix from a stretch of",
                        "How stretched an island must be to be flattened again. 1: not stretched, 1.5: a usual unwrap (default), 2: visible, 3: strong. "
                        + "Lower: more islands are tried, slower.", ctx.StretchThreshold, 1.0f, 3.0f);
                    ctx.ArapIterations = UiFields.IntSlider("Flattening steps",
                        "More steps flatten a twisted strip better, and take longer. 50 does for most; 100 to 200 for strongly twisted ones.", ctx.ArapIterations, 10, 200);
                }
                ctx.TargetUvCoverage = UiFields.Slider("Filled share",
                    "How much of the square the islands are sized to fill. Higher: larger islands, and a risk that all are made smaller to fit. Lower: room to spare.",
                    ctx.TargetUvCoverage, 0.3f, 0.95f);
            }
        }

        void DrawCompressionControls()
        {
            ctx.XatlasBilinear = UiFields.Check("Extra pixel for filtering",
                "One more pixel around every island, for lightmaps shown with bilinear filtering, as Unity shows them. Off: tighter, and light may bleed in at the edges.",
                ctx.XatlasBilinear);
            ctx.XatlasBlockAlign = UiFields.Check("Align to 4×4 blocks",
                "Aligns the islands to 4×4 blocks (BC, ETC, DXT), so that a compressed lightmap mixes no colours of two islands in one block. "
                + "Costs 3 to 8 % of the room. ASTC block sizes are not supported yet.", ctx.XatlasBlockAlign);
        }

        void DrawRepackAdvancedControls()
        {
            ctx.PostPackDensityCorrection = UiFields.Check("Even density after packing",
                "After the pack, islands with more pixels than the rest are made smaller towards the middle of the layout's densities, each inside its own place. Only smaller; leaves gaps.",
                ctx.PostPackDensityCorrection);
            ctx.XatlasTexelsPerUnit = Mathf.Max(0f, UiFields.Float("Pixels per UV unit",
                "A fixed number of pixels for one unit of the islands' UV, for the same density across several lightmaps. 0: from the layout's resolution.",
                ctx.XatlasTexelsPerUnit));
        }

        // ──────────────── Experimental ────────────────

        void DrawExperimental()
        {
            UiSection.Gap();
            int on = tuningNow.Experimental;
            if (!UiSection.Fold(Fold + "Experimental", "Experimental", false, on > 0 ? on + " on" : null)) return;
            using (new EditorGUI.DisabledScope(SettingsHeld))
            {
                ctx.CutNarrowUvJunctions = UiFields.Check("Cut narrow junctions",
                    "An island in the shape of a T, H, E or a frame is cut at its narrow places, along edges of the mesh, so its parts pack tighter. "
                    + "Only where it saves room. The texture UV and the shape of the mesh stay.", ctx.CutNarrowUvJunctions);
                ctx.UnfoldMirroredUvShells = UiFields.Check("Unfold mirrored halves",
                    "Two mirrored halves that meet in one plane (a table top mirrored down its middle) are packed as one island, so the lightmap has no seam there. "
                    + "Not where the unfolded half would overlap. The texture UV stays.",
                    ctx.UnfoldMirroredUvShells);
                ctx.SewCutUvShells = UiFields.Check("Sew cut pieces",
                    "A flat surface cut into pieces to fit a texture is packed as one island, so the lightmap has no seam at the cuts. "
                    + "A piece at another scale is brought to its neighbour's, up to twice. Not where pieces would overlap. The texture UV stays.", ctx.SewCutUvShells);
            }
            if (WithoutLodGroup) return;
            if (UiSection.Fold(Fold + "ReverseUv", "Reverse UV: from the last LOD to LOD0", false, string.IsNullOrEmpty(reverseSummary) ? null : "done")) DrawReverseTransferActions();
        }

        void DrawReverseTransferActions()
        {
            UiStatus.Note("Makes the layout from the simplest LOD and matches the finer LODs' islands to it, up to LOD0.");
            // A run in flight reads these: they hold still until it is over.
            using (new EditorGUI.DisabledScope(SettingsHeld))
                DrawReverseTransferSettings();
            bool twoLods = ctx.LodGroup && ctx.MeshEntries.Where(e => e.include).Select(e => e.lodIndex).Distinct().Count() >= 2;
            if (UiActions.Button("Run Reverse UV", "Make new lightmap UVs for every ticked LOD the other way round, from the simplest LOD to LOD0, in place of the ones made above.",
                    UiRole.Neutral, Busy ?? (twoLods ? null : "Tick meshes of at least two LODs."))
                && ConfirmReverseReimport())
            {
                ForgetRunProblems();
                FireAndForget(() => RunReverseTransfer(true), "Reverse UV");
            }
            if (!string.IsNullOrEmpty(reverseSummary)) UiStatus.Line(UiState.Ok, reverseSummary);
        }

        const string PrepareWithTransfer = "Prepare with Transfer";

        void DrawReverseTransferSettings()
        {
            reversePrepareSeed = UiFields.Check(PrepareWithTransfer,
                "On: the islands are made first by the five stages of Fine-tuning, on copies. Off: the lightmap UVs made last are taken as they are and grouped anew.",
                reversePrepareSeed);
            reversePreserveOverlap = UiFields.Check("Details may overlap",
                "A detail may lie over the island under it and take its light, with no room of its own.", reversePreserveOverlap);
            reverseFillAtlas = UiFields.Check("Fill the square",
                "After the pack, larger islands with more space between them are tried, and kept when they fill the square better.", reverseFillAtlas);
            reverseReach = UiFields.Float("Search distance", "How far from a detail its surface on the finer LOD is looked for, in the model's units.", reverseReach);
        }

        // ──────────────── A stage's state ────────────────

        UiStage Stage(int n)
        {
            var row = new UiStage { Number = n, Title = StageTitles[n], Tooltip = StageTooltips[n], Summary = StageSummary(n) };
            var outcome = stageOutcome[n];
            if (outcome == StageStatus.Running || _pipelineInFlight && soloStage == n)
            {
                row.State = UiState.Running;
                row.Progress = UvProgress.IsActive ? UvProgress.Current.fraction : -1f;
                return row;
            }
            row.State = outcome switch
            {
                StageStatus.Success => UiState.Ok,
                StageStatus.Failed => UiState.Error,
                StageStatus.Skipped => UiState.Skipped,
                _ => StageHolds(n) ? UiState.Ok : UiState.NotRun,
            };
            if (row.State == UiState.Ok && stageSettingsAtRun[n] != null && stageSettingsAtRun[n] != StageSettings(n))
                row.State = UiState.Stale;
            // Transfer alone takes the atlas as it is: an out-of-date atlas leaves the Transfer made from it out of date.
            if (n == 5 && row.State == UiState.Ok && Stage(4).State == UiState.Stale)
                row.State = UiState.Stale;
            // A LOD left out is no failure of the others, and never passes as done.
            if (n == 5 && row.State == UiState.Ok && ctx.HasTransfer && TransferCounts().missing > 0) row.State = UiState.Warning;
            return row;
        }

        // A stage run on its own (Repack Only, Transfer to LODs, the debug Analyze / Weld) holds a result the
        // full run's outcome does not record.
        bool StageHolds(int n) => n switch
        {
            1 => uv0Analyzed,
            2 => uv0Welded,
            4 => HasModel && HasForwardSourceAtlas(),
            5 => ctx.HasTransfer,
            _ => false,
        };

        string StageSummary(int n)
        {
            switch (n)
            {
                case 1:
                    if (!uv0Analyzed) return null;
                    int islands = uv0Reports.Values.Sum(r => r.totalShells);
                    int seams = uv0Reports.Values.Sum(r => r.falseSeamPairs);
                    return islands + (islands == 1 ? " island" : " islands") + (seams > 0 ? ", " + seams + " false seams" : "");
                case 3:
                    return lastSymmetrySplitLods.Count > 0
                        ? "separated on LOD " + string.Join(", ", lastSymmetrySplitLods.OrderBy(l => l)) : null;
                case 4:
                    return ctx.RepackResolutionMode == ResolutionMode.Manual
                        ? Mathf.Max(1, ctx.AtlasResolution) + " px"
                        : ctx.LightmapDensity.ToString("0.#", CultureInfo.InvariantCulture) + " texels per meter";
                case 5:
                    var totals = GetTransferTotals(ctx.MeshEntries.Where(e => e.lodIndex != ctx.SourceLodIndex));
                    return totals.vertices > 0 ? UvTransferQuality.Share(totals.transferred, totals.vertices) + " placed" : null;
            }
            return null;
        }

        // A stage's settings as one string, compared with the string taken when its result was made. Transfer takes
        // Repack's atlas, so its result is out of date with Repack's settings too.
        string StageSettings(int n)
        {
            var c = CultureInfo.InvariantCulture;
            switch (n)
            {
                case 2: return stageWeldRunMeshopt.ToString();
                case 3: return SymmetrySplitMode + "|" + splitTargetsInSymmetryStep;
                case 4:
                    return string.Join("|", ctx.SourceLodIndex, SourceMeshesKey(), ctx.RepackResolutionMode, ctx.AtlasResolution, ctx.LightmapDensity.ToString(c),
                        ctx.ShellPaddingPx, ctx.BorderPaddingPx, ctx.RepackPerMesh, ctx.CutNarrowUvJunctions, ctx.UnfoldMirroredUvShells,
                        ctx.SewCutUvShells, ctx.CorrectSourceTextureAspect, ctx.NormalizeTexelDensity, ctx.ReparameterizeStretchedShells,
                        ctx.StretchThreshold.ToString(c), ctx.ArapIterations, ctx.TargetUvCoverage.ToString(c), ctx.XatlasBruteForce,
                        ctx.XatlasRotateCharts, ctx.XatlasRotateChartsToAxis, ctx.InternalOversample, ctx.XatlasMaxChartSize,
                        ctx.XatlasBilinear, ctx.XatlasBlockAlign, ctx.XatlasBlockSize, ctx.PostPackDensityCorrection,
                        ctx.XatlasTexelsPerUnit.ToString(c));
                case 5:
                    return string.Join("|", ctx.LodsShareLod0Lightmap, ctx.SourceLodIndex, TargetMeshesKey(),
                        TransferBoundaryToleranceTexels.ToString(c), StageSettings(4));
            }
            return null;
        }

        // The source LOD's meshes in the pack: a mesh included after the Repack has no atlas yet.
        string SourceMeshesKey() => IncludedMeshesKey(e => e.lodIndex == ctx.SourceLodIndex);

        // The target LODs' meshes: one included after the Transfer has no UV2 from it yet.
        string TargetMeshesKey() => IncludedMeshesKey(e => e.lodIndex != ctx.SourceLodIndex);

        // The meshes the user included, a copy of one FBX mesh that a full run sets aside counted as included.
        string IncludedMeshesKey(Func<MeshEntry, bool> where) => string.Join(",", ctx.MeshEntries
            .Where(e => (e.include || setAsideCopies != null && setAsideCopies.Contains(e)) && where(e))
            .Select(e => e.renderer ? e.renderer.GetInstanceID() : 0));

        HashSet<MeshEntry> setAsideCopies;

        void RunStage(int n, Func<System.Threading.Tasks.Task> run, string label)
        {
            if (_pipelineInFlight) return;
            ForgetRunProblems();
            soloStage = n;
            FireAndForget(() => RunStageRecorded(n, run), label);
            if (!_pipelineInFlight) soloStage = 0;
        }

        /// <summary>
        /// A stage run on its own records its outcome as the full run does: Running meanwhile,
        /// Failed on an error, OK only when it left a result, and only then are its settings the ones
        /// its result was made with. A cancel or a failure drops the earlier result, so it never stays OK.
        /// </summary>
        async System.Threading.Tasks.Task RunStageRecorded(int n, Func<System.Threading.Tasks.Task> run)
        {
            string settings = StageSettings(n);
            SetStageOutcome(n, StageStatus.Running);
            stageProblems[n] = null;
            try
            {
                await run();
            }
            catch (OperationCanceledException)
            {
                SetStageOutcome(n, StageStatus.Idle);
                throw;
            }
            catch (Exception error)
            {
                FailStage(n, error);
                throw;
            }
            finally
            {
                // A Repack, done or not, has dropped the atlas the earlier Transfer was made from.
                if (n == 4) ForgetTransferOutcome();
            }
            // No result, no error and no mesh with a reason is a cancel: the row says what is held now, nothing.
            bool holds = StageHolds(n);
            if (!holds && StageProblem(n) != null) SetStageOutcome(n, StageStatus.Failed);
            else SetStageOutcome(n, holds ? StageStatus.Success : StageStatus.Idle);
            if (holds) stageSettingsAtRun[n] = settings;
        }

        void SetStageOutcome(int n, StageStatus status) => stageOutcome[n] = status;

        /// <summary>The working copies are gone: no stage holds a result, whatever it did before.</summary>
        void ForgetStageOutcomes()
        {
            for (int i = 0; i < stageOutcome.Length; i++) stageOutcome[i] = StageStatus.Idle;
            Array.Clear(stageSettingsAtRun, 0, stageSettingsAtRun.Length);
            Array.Clear(stageProblems, 0, stageProblems.Length);
            meshProblems.Clear();
            // What the rows and the Reverse UV fold say of the result: it is gone with it.
            lastSymmetrySplitLods.Clear();
            ClearReverseSummary();
        }

        /// <summary>
        /// A new atlas leaves a Transfer made from the old one behind: held, it is out of date
        /// (a fingerprint no settings match), else not run.
        /// </summary>
        void ForgetTransferOutcome()
        {
            stageOutcome[5] = StageStatus.Idle;
            stageSettingsAtRun[5] = string.Empty;
        }
    }
}
