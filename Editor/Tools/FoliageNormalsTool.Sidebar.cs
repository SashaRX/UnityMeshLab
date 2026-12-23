// FoliageNormalsTool.Sidebar.cs — the column of the Foliage Normals tab, in the order of the
// work: the plant and which of its materials are leaves, the one button that does it all, the
// normals before and after, where to keep them, and under that the stages the button runs,
// each closed until someone opens it to tune it.
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Stage = SashaRX.UnityMeshLab.FoliageNormalsPipeline.Stage;
using Words = SashaRX.UnityMeshLab.FoliageNormalsWords;

namespace SashaRX.UnityMeshLab
{
    internal sealed partial class FoliageNormalsTool
    {
        const string PlantBox = "Plant";

        // Each in the order of its enum.
        static readonly string[] SelectionNames = { "The Whole Model", "These Materials", "These Submeshes" };
        static readonly string[] SourceNames = { "Around the Leaves", "Sphere", "Hemisphere" };
        static readonly string[] FitNames = { "The Leaves", "The Whole Object" };

        bool VoxelSource => settings.normalSource == FoliageNormalSource.VoxelEnvelope;

        public override void OnDrawSidebar()
        {
            if (!root)
            {
                DrawNoPlant();
                return;
            }
            // A material deleted in the project is gone before the project's change is told.
            if (Event.current.type == EventType.Layout && availableMaterials.Any(material => !material)) RefreshFilters();
            string busy = pipeline.IsRunning ? RunningBlock : null;
            DrawSettings(DrawPlant);
            DrawMake(busy);
            DrawResult(busy);
            DrawKeep(busy);
            DrawSettings(() => DrawStages(busy));
            DrawView();
            DrawNumbers();
        }

        // What changes the result: off while a run reads it, and a change of it marks the result.
        void DrawSettings(Action body)
        {
            using (new EditorGUI.DisabledScope(pipeline.IsRunning))
            {
                EditorGUI.BeginChangeCheck();
                body();
                if (EditorGUI.EndChangeCheck()) SettingsChanged();
            }
        }

        // ── The plant ──

        void DrawNoPlant()
        {
            UiSection.Draw(PlantBox, DrawRoot, foldKey: Fold + PlantBox);
            UiEmptyState.Draw("No plant selected", followSelection
                ? "Select a tree, a bush or a clump of grass in the Hierarchy: any object with meshes, but no skinned ones."
                : "Follow selection is off. Turn it on and select a tree, a bush or a clump of grass in the Hierarchy, or put it into the field above.");
        }

        void DrawRoot()
        {
            bool follow = UiFields.Check("Follow selection",
                "Work on the plant selected in the Hierarchy. A plant whose new normals are not saved stays until they are saved or dropped.", followSelection);
            if (follow != followSelection)
            {
                followSelection = follow;
                lastSelection = null;
                if (follow) FollowSelection();
            }
            var picked = UiFields.Object("Object", "The plant: the root of its LODGroup, or any object with meshes. Another one here drops a result that is not saved.", root);
            if (picked != root) SetRoot(picked);
        }

        void DrawPlant()
        {
            UiSection.Draw(PlantBox, () =>
            {
                DrawRoot();
                UiStatus.Note("A simple shape is built around the leaves, and each leaf takes its direction from it. The shape is not saved.");
                DrawLeaves();
                DrawShapeChoice();
                if (saveProblem != null) UiStatus.Message(UiState.Warning, saveProblem + (plantInPrefab ? "" : " Apply to Scene works without it."));
            }, foldKey: Fold + PlantBox);
        }

        void DrawLeaves()
        {
            int picked = UiFields.Popup(Words.LeavesAre,
                "Which parts are leaves. They get the new normals and the shape is built around them; the other parts keep their normals. " +
                "A new plant starts with the materials that look like leaves, by their names and cut-out cards, or whole where none stands out; " +
                "These Submeshes stays chosen.",
                (int)settings.selection, SelectionNames);
            if (picked != (int)settings.selection) PickSelection((FoliageFaceSelection)picked);
            if (settings.selection == FoliageFaceSelection.SelectedSubmeshIndices) DrawSubmeshes();
            else if (settings.selection == FoliageFaceSelection.SelectedMaterials || availableMaterials.Length > 1) DrawMaterials();
            else UiStatus.Note("The model has one material: all of it is taken as leaves.");
            DrawLeafKey();
            if (!string.IsNullOrEmpty(sourcePreview.Error)) UiStatus.Message(UiState.Warning, Words.Failure(sourcePreview.Error));
        }

        void PickSelection(FoliageFaceSelection picked)
        {
            settings.selection = picked;
            if (picked == FoliageFaceSelection.SelectedMaterials && settings.materials.Length == 0) settings.materials = (Material[])likelyLeaves.Clone();
        }

        // The whole model shows its materials too, all ticked: taking the trunk along is to be seen, and is one click to undo.
        void DrawMaterials()
        {
            var ticked = new List<Material>(settings.selection == FoliageFaceSelection.AllTriangleSubmeshes ? availableMaterials : settings.materials);
            bool changed = false;
            foreach (var material in availableMaterials)
                changed |= Tick(ticked, material, material.name, "Ticked: the parts with this material are leaves.");
            if (changed) TakeMaterials(ticked.ToArray());
            var leaves = availableMaterials.Where(ticked.Contains).ToArray();
            if (leaves.Length == 0) UiStatus.Line(UiState.Warning, NoMaterial);
            else if (leaves.Length < availableMaterials.Length)
                UiStatus.Line(UiState.Ok, $"Leaves: {Listed(Names(leaves))}. The other materials keep their normals.");
            else if (availableMaterials.Length > 1)
                UiStatus.Line(UiState.Warning, $"All {availableMaterials.Length} materials are taken as leaves. Untick the trunk and the branches: they would be lit like leaves.");
            DrawLikelyLeaves(leaves);
        }

        // Offered whatever is ticked, so a wrong tick can be taken back to the guess; not while the ticks are the guess.
        void DrawLikelyLeaves(IReadOnlyList<Material> ticked)
        {
            if (!OffersLikelyLeaves(availableMaterials, likelyLeaves, ticked)) return;
            if (UiActions.Row("Likely Leaves Only", $"Tick only {Listed(Names(likelyLeaves))}: by the names, and by the cut-out cards leaves are drawn on.",
                    UiTheme.RowWideButtonWidth)) TakeMaterials((Material[])likelyLeaves.Clone());
        }

        /// <summary>Whether a guess can be offered: some of the materials look like leaves and some do not, and not just those are ticked.</summary>
        internal static bool OffersLikelyLeaves(IReadOnlyCollection<Material> all, IReadOnlyCollection<Material> likely, IReadOnlyList<Material> ticked) =>
            likely.Count > 0 && likely.Count < all.Count && !new HashSet<Material>(likely).SetEquals(ticked);

        static string[] Names(Material[] materials) => Array.ConvertAll(materials, material => material.name);

        void TakeMaterials(Material[] leaves)
        {
            settings.selection = FoliageFaceSelection.SelectedMaterials;
            settings.materials = leaves;
            GUI.changed = true;
        }

        void DrawSubmeshes()
        {
            var ticked = new List<int>(settings.submeshes);
            for (int i = 0; i < submeshNames.Length; i++)
                Tick(ticked, i, submeshNames[i], "Ticked: this part of the mesh is leaves. In the other LODs the parts with the same material are taken, so leaves and wood need materials of their own.");
            settings.submeshes = ticked.ToArray();
            if (!SubmeshTicked) UiStatus.Line(UiState.Warning, NoSubmesh);
        }

        bool SubmeshTicked => settings.submeshes.Any(i => i < submeshNames.Length);

        static bool Tick<T>(List<T> list, T value, string label, string tooltip)
        {
            bool had = list.Contains(value), use = EditorGUILayout.ToggleLeft(UiContent.Temp(label, tooltip), had);
            if (use == had) return false;
            if (use) list.Add(value);
            else list.Remove(value);
            return true;
        }

        // What the colours of the 3D view say while it paints the leaves; else the way back to them.
        void DrawLeafKey()
        {
            if (preview != Preview.SelectionMask)
            {
                if (!UiActions.Row("Show Leaves", "Paint the parts taken as leaves in the 3D view.", UiTheme.RowWideButtonWidth)) return;
                preview = Preview.SelectionMask;
                Repaint();
                return;
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                UiStatus.Swatch(FoliageNormalsPreview.ProxySourceColor, "Leaves", "They get the new normals, and the shape is built around them.");
                if (settings.lod0Only && sourcePreview.Levels.Length > 1)
                    UiStatus.Swatch(FoliageNormalsPreview.TransferOnlyColor, "In other LODs", "Leaves of the other LODs: they get the new normals too; the shape is built from LOD0.");
                UiStatus.Swatch(FoliageNormalsPreview.ExcludedColor, "Not leaves", "They keep the normals they have.");
                GUILayout.FlexibleSpace();
            }
        }

        void DrawShapeChoice()
        {
            settings.normalSource = (FoliageNormalSource)UiFields.Popup(Words.CrownShape,
                "What the leaves take their direction from. Around the Leaves: a closed surface that follows the crown. " +
                "Sphere, Hemisphere: one round shape stretched to the size of the crown, made at once; good for a bush or a clump of grass.",
                (int)settings.normalSource, SourceNames);
            if (!VoxelSource) return;
            settings.voxelResolution = UiFields.IntSlider(Words.Detail,
                "How closely the shape follows the crown, in cells along its longest side. Few: one soft lump. Many: each branch is a lump of its own, and the run takes longer.",
                settings.voxelResolution, 4, 256);
            settings.smoothingIterations = UiFields.IntSlider(Words.Softness,
                "How far the shape is smoothed, in passes. More: the light turns more gently over the crown. 0: the shape stays rough.",
                settings.smoothingIterations, 0, 100);
        }

        // ── The run and its result ──

        const string NoMaterial = "Tick at least one leaf material.";
        const string NoSubmesh = "Tick at least one leaf submesh.";
        const string NoObject = "Tick at least one object under " + Words.ReadStage + ".";

        /// <summary>Why there are no leaves to work on; null when there are.</summary>
        internal string NothingTicked
        {
            get
            {
                if (settings.selection == FoliageFaceSelection.SelectedMaterials && settings.materials.Length == 0) return NoMaterial;
                if (settings.selection == FoliageFaceSelection.SelectedSubmeshIndices && !SubmeshTicked) return NoSubmesh;
                return settings.filterRenderers && settings.renderers.Length == 0 ? NoObject : null;
            }
        }

        void DrawMake(string busy)
        {
            UiSection.Gap();
            string nothing = NothingTicked;
            if (UiActions.Primary(Words.MakeNormals,
                    "Build the shape and give the leaves of every LOD its direction. Runs the stages below whose settings changed. The scene and the files stay as they are.",
                    busy ?? nothing))
                _ = Run(Stage.Transfer);
            if (nothing == NoObject) UiStatus.Line(UiState.Warning, NoObject);
        }

        static readonly GUIContent[] Comparison =
        {
            new GUIContent("Before", "The normals the model has."),
            new GUIContent("After", "The new normals."),
            new GUIContent("Side by Side", "Before on the left, after on the right."),
        };

        void DrawResult(string busy)
        {
            DrawNormalComparison();
            if (busy != null) return;
            if (pipeline.EnvelopeBudgetExceeded != null) DrawTriangleLimit(pipeline.EnvelopeBudgetExceeded);
            else if (pipeline.Failure != null) UiStatus.Message(UiState.Error, Words.Failure(pipeline.Failure));
            else if (pipeline.WasCancelled) UiStatus.Line(UiState.Skipped, "Cancelled. The stages that were done are kept: the next run goes on from them.");
            var result = pipeline.TransferDiagnostics;
            if (result == null) return;
            if (StaleStage != null)
                UiStatus.Line(UiState.Stale, $"Settings changed since these normals were made: press {Words.MakeNormals} again.");
            else if (result.misses > 0)
                UiStatus.Line(UiState.Warning, $"{UiNumber.Count(result.transferred)} leaf vertices in {ResultLevels}. {UiNumber.Count(result.misses)} more are too far from the shape and keep their normals: raise {Words.FarthestDistance} under {Words.NormalsStage}.");
            else UiStatus.Line(UiState.Ok, $"{UiNumber.Count(result.transferred)} leaf vertices in {ResultLevels}");
        }

        void DrawNormalComparison()
        {
            bool inPlace = preview == Preview.TransferredNormals || preview == Preview.ProxyAndMesh, after = afterNormals && pipeline.Has(Stage.Transfer);
            int current = preview == Preview.BeforeAfter ? 2 : !inPlace ? -1 : after ? 1 : 0;
            string noResult = pipeline.Has(Stage.Transfer) ? null : $"Press {Words.MakeNormals} first.";
            int pressed;
            using (new EditorGUILayout.HorizontalScope())
            {
                pressed = UiActions.SegmentPressed(current, Comparison, new[] { null, noResult, noResult });
                GUILayout.FlexibleSpace();
            }
            if (pressed == 0 || pressed == 1) SetNormalComparison(pressed == 1);
            else if (pressed == 2) preview = Preview.BeforeAfter;
        }

        internal void SetNormalComparison(bool after)
        {
            afterNormals = after;
            if (preview != Preview.ProxyAndMesh) preview = Preview.TransferredNormals;
            Repaint();
        }

        // The one failure with a way out of its own: the shape is known to fit under a higher limit.
        void DrawTriangleLimit(FoliageProxyBudgetException failure)
        {
            if (failure.TriangleCount > FoliageNormalsSettings.HardProxyTriangleCap)
            {
                UiStatus.Message(UiState.Error, $"The shape needs {UiNumber.Count(failure.TriangleCount)} triangles, over the most there can be ({UiNumber.Count(FoliageNormalsSettings.HardProxyTriangleCap)}). Lower {Words.Detail}.");
                return;
            }
            UiStatus.Message(UiState.Error, $"The shape needs {UiNumber.Count(failure.TriangleCount)} triangles, over the limit of {UiNumber.Count(failure.Limit)}. Raise the limit, or lower {Words.Detail}.");
            if (UiActions.Button("Raise the Limit and Go On", $"Set {Words.TriangleLimit} to {UiNumber.Count(failure.TriangleCount)} and make the leaf normals.") &&
                pipeline.IncreaseEnvelopeBudget(settings, root))
            {
                SettingsChanged();
                _ = Run(Stage.Transfer);
            }
        }

        // ── Keeping it ──

        void DrawKeep(string busy)
        {
            if (!string.IsNullOrEmpty(outcome)) UiStatus.Message(outcomeState, outcome);
            if (!pipeline.Has(Stage.Transfer)) return;
            UiSection.Draw("Keep the Result", () =>
            {
                if (saveProblem == null) UiStatus.Note("For every scene: Overwrite FBX at the bottom. Into a new file: Export New FBX.");
                if (Applied) UiStatus.Line(UiState.Ok, "On this scene object only. The FBX is not changed yet.");
                else if (!plantInPrefab) UiStatus.Note("Only on this object in this scene, to try it: Apply to Scene.");
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (UiActions.Button("Apply to Scene", "Put the new normals on this object in the open scene, as one Undo step. Other scenes, the prefab and the FBX do not change. Saving into the FBX does not need it.",
                            UiRole.Apply, busy ?? ApplyBlockedBy)) ApplyToScene();
                    if (UiActions.Button("Drop Result", "Forget the new normals and the shape. What was applied or saved stays.", UiRole.Danger, busy)) DropResult();
                }
            }, foldKey: Fold + "Keep");
        }

        string ApplyBlockedBy
        {
            get
            {
                if (StaleStage != null) return SettingsMoved;
                if (!CanApplyPreview) return PressAgain;
                if (pipeline.InPrefabMode) return "Apply to Scene does not work in Prefab Mode: open the object in a scene, or save into the FBX.";
                return Applied ? "The new normals are on this object already." : null;
            }
        }

        // ── The stages ──

        static string StageTitle(Stage stage) => stage switch
        {
            Stage.Capture => Words.ReadStage,
            Stage.Scatter => Words.SpheresStage,
            Stage.Envelope => Words.ShapeStage,
            Stage.Smooth => Words.SmoothStage,
            Stage.Remesh => Words.EvenOutStage,
            _ => Words.NormalsStage,
        };

        /// <summary>The stages this shape runs: a sphere or a hemisphere needs no spheres, smoothing or evening out.</summary>
        internal IEnumerable<Stage> Stages()
        {
            yield return Stage.Capture;
            if (VoxelSource) yield return Stage.Scatter;
            yield return Stage.Envelope;
            if (VoxelSource)
            {
                yield return Stage.Smooth;
                yield return Stage.Remesh;
            }
            yield return Stage.Transfer;
        }

        /// <summary>A stage as its row shows it: its number among this shape's stages, its state and what it holds.</summary>
        internal UiStage StageRow(Stage stage, string tooltip)
        {
            int number = Stages().TakeWhile(s => s != stage).Count() + 1;
            var row = new UiStage { Number = number, Title = StageTitle(stage), Tooltip = tooltip };
            if (pipeline.RunningStage == stage)
            {
                row.State = UiState.Running;
                row.Progress = -1f;
                return row;
            }
            if (stage == Stage.Envelope && pipeline.EnvelopeBudgetExceeded != null)
            {
                row.State = UiState.Error;
                row.Summary = $"{UiNumber.Count(pipeline.EnvelopeBudgetExceeded.TriangleCount)} triangles, over the limit";
                return row;
            }
            if (!pipeline.Has(stage))
            {
                row.State = pipeline.FailedStage == stage ? UiState.Error : UiState.NotRun;
                return row;
            }
            row.State = UiState.Ok;
            Describe(ref row, stage);
            if (StaleStage is Stage stale && stage >= stale) row.State = UiState.Stale;
            return row;
        }

        void Describe(ref UiStage row, Stage stage)
        {
            switch (stage)
            {
                case Stage.Capture:
                    row.Summary = pipeline.Targets.Count == 1 ? "1 mesh" : $"{UiNumber.Count(pipeline.Targets.Count)} meshes, the shape from {UiNumber.Count(pipeline.CaptureSourceCount)}";
                    break;
                case Stage.Scatter when pipeline.Samples != null:
                    var spheres = pipeline.Samples;
                    bool all = spheres.coveredIslands >= spheres.islands;
                    row.Summary = $"{UiNumber.Count(spheres.samples.Length)} spheres" + (all ? "" : $", on {UiNumber.Count(spheres.coveredIslands)} of {UiNumber.Count(spheres.islands)} pieces");
                    if (!all) row.State = UiState.Warning;
                    break;
                case Stage.Envelope when pipeline.Envelope != null:
                    row.Summary = $"{UiNumber.Count(pipeline.Envelope.TriangleCount)} triangles" + (pipeline.ProxyComponents > 1 ? $", {UiNumber.Count(pipeline.ProxyComponents)} pieces" : "");
                    break;
                case Stage.Smooth when pipeline.SmoothDiagnostics != null:
                    row.Summary = $"volume changed by {UiNumber.Of(pipeline.SmoothDiagnostics.VolumeChange, "0.0%")}";
                    break;
                // Turned off, the stage hands the smoothed shape on and holds nothing of its own.
                case Stage.Remesh when pipeline.RemeshDiagnostics != null:
                    row.Summary = $"{UiNumber.Count(pipeline.Remeshed.TriangleCount)} triangles";
                    break;
                case Stage.Remesh when pipeline.RemeshRefused != null:
                    row.Summary = "left as smoothed";
                    row.State = UiState.Warning;
                    break;
                case Stage.Transfer when pipeline.TransferDiagnostics != null:
                    var normals = pipeline.TransferDiagnostics;
                    row.Summary = $"{UiNumber.Count(normals.transferred)} vertices" + (normals.misses > 0 ? $", {UiNumber.Count(normals.misses)} too far" : "");
                    if (normals.misses > 0) row.State = UiState.Warning;
                    break;
            }
        }

        void DrawStages(string busy)
        {
            UiSection.Draw("Stages", () =>
            {
                UiStatus.Note($"{Words.MakeNormals} runs them all. Open one to tune it.");
                DrawRead(busy);
                if (VoxelSource)
                {
                    DrawSpheres(busy);
                    DrawWrappedShape(busy);
                    DrawSmooth(busy);
                    DrawEvenOut(busy);
                }
                else DrawRoundShape(busy);
                DrawNormals(busy);
                if (!StagesAreDefault && UiActions.Row("Defaults", "Every setting of the stages back to its default. The plant, its leaves and the shape's Detail and Softness stay.",
                        UiTheme.RowButtonWidth, UiRole.Neutral, busy)) ResetStages();
            }, foldKey: Fold + "Stages");
        }

        // The stages' defaults with the choices of the Plant box, and a limit that fits itself, as they are.
        FoliageNormalsSettings StageDefaults()
        {
            var defaults = Defaults();
            defaults.selection = settings.selection;
            defaults.materials = settings.materials;
            defaults.submeshes = settings.submeshes;
            defaults.renderers = settings.renderers;
            defaults.filterRenderers = settings.filterRenderers;
            defaults.normalSource = settings.normalSource;
            defaults.voxelResolution = settings.voxelResolution;
            defaults.smoothingIterations = settings.smoothingIterations;
            if (settings.automaticProxyTriangleBudget) defaults.maximumProxyTriangles = settings.maximumProxyTriangles;
            return defaults;
        }

        internal bool StagesAreDefault => defaultStages ??= JsonUtility.ToJson(settings) == JsonUtility.ToJson(StageDefaults());

        internal void ResetStages()
        {
            settings = StageDefaults();
            GUI.changed = true;
        }

        void DrawRead(string busy)
        {
            var stage = StageRow(Stage.Capture, "Reads the leaves of every LOD. The scene does not change.");
            if (!UiStageRow.Header(Fold + "Capture", stage, false)) return;
            settings.lod0Only = UiFields.Check("Shape from LOD0 only",
                "On: the shape is built from the most detailed level of each part of the plant. Off: from the leaves of every level together. All levels get the new normals either way.", settings.lod0Only);
            DrawObjects();
            if (UiStageRow.Action("Read Leaves", "Read the leaves again. Drops what every later stage made.", stage, busy ?? NothingTicked)) RunFrom(Stage.Capture);
        }

        void DrawObjects()
        {
            bool choose = UiFields.Check(Words.ChooseObjects, "Work only on the objects ticked below. Off: on all of them.", settings.filterRenderers);
            if (choose && !settings.filterRenderers) settings.renderers = (MeshRenderer[])availableRenderers.Clone();
            settings.filterRenderers = choose;
            if (!choose)
            {
                settings.renderers = Array.Empty<MeshRenderer>();
                return;
            }
            var ticked = new List<MeshRenderer>(settings.renderers);
            foreach (var renderer in availableRenderers)
                if (renderer) Tick(ticked, renderer, renderer.name, "Ticked: this object is worked on, with its other LODs.");
            settings.renderers = ticked.ToArray();
        }

        void DrawSpheres(string busy)
        {
            var stage = StageRow(Stage.Scatter, "Puts small spheres on the leaves: the shape is wrapped around them.");
            if (!UiStageRow.Header(Fold + "Scatter", stage, false)) return;
            settings.sampleByCount = UiFields.Check(Words.SetByCount, "On: so many spheres, spread evenly over the leaves. Off: one sphere every so far.", settings.sampleByCount);
            settings.maximumPrimitiveCount = Mathf.Clamp(UiFields.DelayedInt(settings.sampleByCount ? Words.SphereCount : Words.MostSpheres,
                settings.sampleByCount
                    ? $"How many spheres. More follow thin leaves better and need more memory; fewer are larger. 1 to {UiNumber.Count(FoliageNormalsSettings.HardPrimitiveCap)}."
                    : $"The run stops at more spheres than this. 1 to {UiNumber.Count(FoliageNormalsSettings.HardPrimitiveCap)}.", settings.maximumPrimitiveCount),
                1, FoliageNormalsSettings.HardPrimitiveCap);
            if (!settings.sampleByCount) DrawSpacing();
            settings.radiusMultiplier = UiFields.Slider(Words.SphereSize, "A sphere's radius, in distances between spheres. Larger: they melt together into one volume. Smaller: gaps between the leaves stay open.", settings.radiusMultiplier, .1f, 10);
            settings.sampleRadiusVariation = UiFields.Slider(Words.SizeVariation, "How much the spheres differ in size. 0: all are the same.", settings.sampleRadiusVariation, 0, .95f);
            settings.deterministicSeed = UiFields.Int("Seed", "Another number places the spheres differently. The same number gives the same spheres.", settings.deterministicSeed);
            if (UiStageRow.Action("Make Spheres", "Place the spheres and show them. Drops what the later stages made.", stage, busy ?? NothingTicked)) RunFrom(Stage.Scatter);
        }

        void DrawSpacing()
        {
            settings.relativeSpacing = UiFields.Check("Spacing by size", "On: the spacing is a share of the plant's diagonal. Off: a distance in the plant's units.", settings.relativeSpacing);
            settings.sampleSpacing = UiFields.Float(Words.Spacing, settings.relativeSpacing ? "The distance between spheres, as a share of the plant's diagonal: 0.05 is a twentieth." : "The distance between spheres, in the plant's units.", settings.sampleSpacing);
            settings.minimumSamplesPerIsland = UiFields.IntSlider("Least per piece", "Every separate piece of the leaves gets at least so many spheres.", settings.minimumSamplesPerIsland, 1, 100);
            settings.includeSourceVertices = UiFields.Check(Words.OnVertices, "A sphere on every vertex of the leaves too.", settings.includeSourceVertices);
            settings.includeTriangleCentroids = UiFields.Check(Words.InTriangleCentres, "A sphere in the middle of every triangle too.", settings.includeTriangleCentroids);
            settings.dedupSpacingFraction = UiFields.Slider(Words.MergeCloser, "Spheres closer together than this share of the spacing become one.", settings.dedupSpacingFraction, .001f, 1);
        }

        void DrawWrappedShape(string busy)
        {
            var stage = StageRow(Stage.Envelope, $"Wraps the spheres in one closed surface. How closely is {Words.Detail} in the Plant box.");
            if (!UiStageRow.Header(Fold + "Envelope", stage, false)) return;
            settings.primitiveSubdivision = UiFields.IntSlider(Words.SphereRoundness, "How round each sphere is while the shape is built. 0 needs a quarter of the memory.", settings.primitiveSubdivision, 0, 1);
            settings.automaticProxyTriangleBudget = UiFields.Check("Automatic limit",
                $"On: the shape may have as many triangles as it needs, up to {UiNumber.Count(FoliageNormalsSettings.HardProxyTriangleCap)}. Off: the run stops at the limit below.", settings.automaticProxyTriangleBudget);
            if (!settings.automaticProxyTriangleBudget)
                settings.maximumProxyTriangles = Mathf.Clamp(UiFields.DelayedInt(Words.TriangleLimit, "The most triangles the shape may have. The model gets none of them.", settings.maximumProxyTriangles),
                    4, FoliageNormalsSettings.HardProxyTriangleCap);
            if (UiStageRow.Action("Make Shape", "Build the shape and show it. Drops what the later stages made.", stage, busy ?? NothingTicked)) RunFrom(Stage.Envelope);
        }

        void DrawSmooth(string busy)
        {
            var stage = StageRow(Stage.Smooth, $"Smooths the shape, so that the light turns gently over it. How far is {Words.Softness} in the Plant box.");
            if (!UiStageRow.Header(Fold + "Smooth", stage, false)) return;
            settings.smoothingStrength = UiFields.Slider(Words.Strength, $"How much each pass of {Words.Softness} smooths. 0: nothing.", settings.smoothingStrength, 0, 1);
            var defaults = Defaults();
            if (UiSection.Tuning(Fold + "Taubin", Mathf.Approximately(settings.lambda, defaults.lambda) && Mathf.Approximately(settings.mu, defaults.mu), () =>
                {
                    settings.lambda = defaults.lambda;
                    settings.mu = defaults.mu;
                    GUI.changed = true;
                }))
            {
                settings.lambda = UiFields.Float(Words.ShrinkStep, "The first half of a pass smooths and shrinks the shape by this (Taubin's lambda). 0.001 to 0.6.", settings.lambda);
                settings.mu = UiFields.Float(Words.GrowStep, "The second half grows it back by this, so that it keeps its volume (Taubin's mu). Negative, -0.65 to -0.001, and at least as large as the shrink step.", settings.mu);
            }
            if (UiStageRow.Action("Smooth Shape", "Smooth the shape and show it. Drops what the later stages made.", stage, busy ?? NothingTicked)) RunFrom(Stage.Smooth);
        }

        void DrawEvenOut(string busy)
        {
            var stage = StageRow(Stage.Remesh, "Makes the triangles of the shape alike in size, so that no leaf takes its direction from a sliver. The leaves read this last shape.");
            if (!settings.remeshProxy) stage.State = UiState.Skipped;
            if (!UiStageRow.Header(Fold + "Remesh", stage, ref settings.remeshProxy, false)) return;
            settings.remeshEdgeLength = UiFields.Float(Words.TriangleSize, "The length of an edge, in the plant's units. 0: as long as the shape's edges are on average.", settings.remeshEdgeLength);
            settings.remeshIterations = UiFields.IntSlider("Passes", "How many times the triangles are evened out.", settings.remeshIterations, 1, 20);
            settings.remeshRelaxation = UiFields.Slider(Words.Slide, "How far vertices slide along the surface in a pass to even the triangles out.", settings.remeshRelaxation, 0, 1);
            if (stage.State == UiState.Warning) UiStatus.Message(UiState.Warning, Words.NotEvened(pipeline.RemeshRefused));
            if (UiStageRow.Action("Even Out Shape", "Even out the shape and show it. Drops the new normals.", stage, busy ?? NothingTicked)) RunFrom(Stage.Remesh);
        }

        void DrawRoundShape(string busy)
        {
            var stage = StageRow(Stage.Envelope, "Places the round shape around the plant.");
            if (!UiStageRow.Header(Fold + "Shape", stage, false)) return;
            settings.autoFitProxy = UiFields.Check("Fit to the plant", "On: the size and the place come from the plant. Off: from the fields below.", settings.autoFitProxy);
            if (settings.autoFitProxy)
                settings.proxyFit = (FoliageProxyFit)UiFields.Popup("Fit around",
                    "The Leaves: only what is ticked as leaves. The Whole Object: the trunk too, for the objects the shape is built from.", (int)settings.proxyFit, FitNames);
            settings.proxyCenter = UiFields.Vector(Words.Centre, settings.autoFitProxy ? "Moves the shape from the middle it was fitted to, in the plant's units." : "Where the middle of the shape is, in the plant's units.", settings.proxyCenter);
            if (settings.autoFitProxy)
                settings.proxyRadiusScale = UiFields.Slider(Words.Size, "The fitted size times this.", settings.proxyRadiusScale, .01f, 4);
            else
                settings.proxyRadius = UiFields.Float(Words.Radius, "In the plant's units.", settings.proxyRadius);
            if (settings.normalSource == FoliageNormalSource.Hemisphere)
                settings.proxyRotation = UiFields.Vector("Rotation", "Turns the hemisphere, in degrees. At 0 it stands on its flat side, the dome up along the plant's Y.", settings.proxyRotation);
            settings.proxySegments = (UiFields.IntSlider("Roundness", "How many sides the shape has around it.", settings.proxySegments, 16, 128) + 2) / 4 * 4;
            if (UiStageRow.Action("Make Shape", "Place the shape and show it. Drops the new normals.", stage, busy ?? NothingTicked)) RunFrom(Stage.Envelope);
        }

        void DrawNormals(string busy)
        {
            var stage = StageRow(Stage.Transfer, "Gives every vertex of the leaves the direction of the shape at its nearest point, in every LOD.");
            if (!UiStageRow.Header(Fold + "Transfer", stage, false)) return;
            settings.transferBlend = UiFields.Slider(Words.Blend, "1: the direction of the shape. 0: the normals the leaves have. Between: a mix.", settings.transferBlend, 0, 1);
            settings.maxTransferDistance = UiFields.Float(Words.FarthestDistance, "Leaves farther from the shape than this keep their normals, in the plant's units. 0: far enough for all of them.", settings.maxTransferDistance);
            settings.alignToOriginalHemisphere = UiFields.Check("Keep leaf side", "A new normal that points behind its leaf is turned to the side the leaf faces.", settings.alignToOriginalHemisphere);
            settings.recalculateTangents = UiFields.Check(Words.RecalculateTangents, "New tangents for the new normals: a normal map on the leaves needs them.", settings.recalculateTangents);
            settings.relaxTransferredNormals = UiFields.Check("Soften further",
                "Mix each new normal with its neighbours on the leaves, in every LOD. The mesh does not change.", settings.relaxTransferredNormals);
            if (settings.relaxTransferredNormals)
            {
                settings.normalRelaxIterations = UiFields.IntSlider("Soften passes", "How many times the normals are mixed.", settings.normalRelaxIterations, 0, 100);
                settings.normalRelaxStrength = UiFields.Slider(Words.SoftenStrength, "How far a pass turns a normal toward its neighbours.", settings.normalRelaxStrength, 0, 1);
            }
            settings.gpuProjection = UiFields.Check("Use the GPU", "Find the nearest points on the graphics card, which is faster. The normals are the same.", settings.gpuProjection);
            if (UiStageRow.Action("Make Normals", "Make the new normals again from the shape as it is.", stage, busy ?? NothingTicked)) RunFrom(Stage.Transfer);
        }

        void RunFrom(Stage stage)
        {
            pipeline.ClearFrom(stage);
            _ = Run(stage);
        }

        // ── What the 3D view shows ──

        // What stands in the 3D view, each with the views that are it: the model has its three (before, after, side by side)
        // over the result.
        static readonly (string name, Preview shown)[] Shown =
        {
            ("The Model", Preview.TransferredNormals), ("Leaves", Preview.SelectionMask), ("Spheres", Preview.PrimitiveSamples),
            ("Shape", Preview.SourceProxy), ("Smoothed Shape", Preview.SmoothedProxy), ("Final Shape", Preview.TransferProxy),
            ("Model with the Shape", Preview.ProxyAndMesh),
        };
        static readonly string[] ShownNames = Array.ConvertAll(Shown, view => view.name);
        int ShownIndex => Math.Max(0, Array.FindIndex(Shown, view => view.shown == preview));

        void DrawView()
        {
            if (!UiSection.Fold(Fold + "Preview", "3D View", false, ShownNames[ShownIndex])) return;
            EditorGUI.BeginChangeCheck();
            int current = ShownIndex, picked = UiFields.Popup("Show stage",
                "What the 3D view shows: the model, its leaves painted, or what a stage made. Model with the Shape draws the last shape over the model.", current, ShownNames);
            if (picked != current) preview = Shown[picked].shown;
            if (picked > 1 && !PreviewProxy()) UiStatus.Note("This stage has made nothing yet.");
            DrawLodPreview();
            showNormalDirections = UiFields.Check("Normal directions", "A line along each of some normals: the old ones in cyan, the new ones in yellow.", showNormalDirections);
            if (showNormalDirections) normalLength = UiFields.Slider("Line length", "As a share of the plant's diagonal.", normalLength, .001f, .1f);
            using (new EditorGUI.DisabledScope(pipeline.Samples == null))
                showSamplePoints = UiFields.Check("Sphere centres", "The middle of each sphere, in green.", showSamplePoints);
            if (UsesScatterPreview) showSphereEdges = UiFields.Check("Sphere edges", "The edges of the spheres' triangles.", showSphereEdges);
            else showProxyEdges = UiFields.Check("Shape edges", "The edges of the shape's triangles.", showProxyEdges);
            if (CombinedPreview)
            {
                showProxySurface = UiFields.Check("See-through surface", "The spheres or the shape drawn see-through over the model.", showProxySurface);
                using (new EditorGUI.DisabledScope(!showProxySurface))
                    proxyOpacity = UiFields.Slider("Opacity", "How solid that surface is.", proxyOpacity, 0, 1);
            }
            if (EditorGUI.EndChangeCheck()) Repaint();
        }

        // The hub's LOD row picks the level shown, as the tab's LOD field does, where the tab has that level.
        public void OnPreviewLodPicked(int lod)
        {
            if (Array.IndexOf(PreviewLevels, lod) < 0 || previewLod == lod) return;
            previewLod = lod;
            Repaint();
        }

        int[] PreviewLevels => sourcePreview.Levels.Length > 0 ? sourcePreview.Levels : pipeline.LodLevels;

        void DrawLodPreview()
        {
            var levels = PreviewLevels;
            if (levels.Length == 0) return;
            int index = Math.Max(0, Array.IndexOf(levels, previewLod));
            previewLod = levels[UiFields.Popup("LOD", "The level the 3D view shows. The new normals go to every level.",
                index, Array.ConvertAll(levels, level => "LOD" + level))];
        }

        // ── Numbers ──

        void DrawNumbers()
        {
            if (!pipeline.Has(Stage.Capture) || !UiSection.Fold(Fold + "Numbers", "Numbers", false)) return;
            foreach (string line in Numbers()) UiStatus.Note(line);
        }

        internal IEnumerable<string> Numbers()
        {
            var spheres = pipeline.Samples;
            if (spheres != null)
            {
                yield return $"Leaves: {UiNumber.Count(spheres.faces)} triangles in {UiNumber.Count(spheres.islands)} pieces, area {UiNumber.Of(spheres.area, "G5")}" +
                    (spheres.skippedDegenerate > 0 ? $", {UiNumber.Count(spheres.skippedDegenerate)} triangles without area left out" : "");
                // The radius is worked out from the setting, so it is said only of spheres made with it.
                bool otherSpheres = StaleStage is Stage stale && stale <= Stage.Scatter;
                yield return $"Spheres: {UiNumber.Count(spheres.samples.Length)} of {UiNumber.Count(spheres.generated)} places, {UiNumber.Of(spheres.minNeighbour, "G4")} to {UiNumber.Of(spheres.maxNeighbour, "G4")} apart ({UiNumber.Of(spheres.meanNeighbour, "G4")} on average)" +
                    (otherSpheres ? "" : $", radius about {UiNumber.Of(spheres.spacing * settings.radiusMultiplier, "G4")}");
                if (pipeline.ScatterPreviewCount < spheres.samples.Length) yield return $"The 3D view draws {UiNumber.Count(pipeline.ScatterPreviewCount)} of the spheres.";
            }
            if (pipeline.Envelope != null)
                yield return $"Shape: {UiNumber.Count(pipeline.Envelope.TriangleCount)} triangles in {UiNumber.Count(pipeline.ProxyComponents)} " + (pipeline.ProxyComponents == 1 ? "piece" : "pieces");
            var round = pipeline.ShapeProxy;
            if (round != null) yield return $"Centre {round.center}, radii {round.radii}";
            if (pipeline.SmoothDiagnostics != null) yield return $"Smoothing changed the volume by {UiNumber.Of(pipeline.SmoothDiagnostics.VolumeChange, "0.0%")}";
            var even = pipeline.RemeshDiagnostics;
            if (even != null)
                yield return $"Evened out: {UiNumber.Count(even.before.triangles)} to {UiNumber.Count(even.after.triangles)} triangles, edges {UiNumber.Of(even.before.edgeVariation, "0%")} to {UiNumber.Of(even.after.edgeVariation, "0%")} uneven, " +
                    $"moved up to {UiNumber.Of(even.maxSurfaceDistance, "G4")}, volume changed by {UiNumber.Of(even.volumeChange, "0.0%")}";
            var normals = pipeline.TransferDiagnostics;
            if (normals != null)
                yield return $"Normals: {UiNumber.Count(normals.transferred)} of {UiNumber.Count(normals.selected)} leaf vertices on the {(normals.gpu ? "GPU" : "CPU")}, {UiNumber.Of(normals.MeanDistance, "G4")} from the shape on average, {UiNumber.Of(normals.maxDistance, "G4")} at most" +
                    (normals.hemisphereFlips > 0 ? $", {UiNumber.Count(normals.hemisphereFlips)} turned to the leaf's side" : "") +
                    (normals.duplicated > 0 ? $", {UiNumber.Count(normals.duplicated)} vertices added where leaves and other parts meet" : "");
        }
    }
}
