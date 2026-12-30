// CollisionMeshTool.cs — the Collision tab: collision meshes for the selected model.
// Three ways to make them: Per Part (the model as a tree of its parts, a method per row: a proxy of the part's own
// pieces, a shell wrapped around it, one convex shape, a LOD, nothing; CollisionMeshTool.Parts.cs), One Surface
// (one mesh per source mesh that follows the whole surface) and Cut into Convex Pieces (convex hulls by CoACD /
// V-HACD). Generation is a UiJob: the meshes are read in slices, the calculation runs on a worker, every mesh is
// made at the end, and the result replaces the last one only when the job is done. What is kept of the user's
// choices and their Undo is in CollisionMeshTool.Settings.cs, the result and its save's words in
// CollisionMeshTool.Result.cs, the link to the scene and what the views draw in CollisionMeshTool.Scene.cs.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEngine;
using UnityEditor;

namespace SashaRX.MeshLab
{
    [MeshLabTool("collision_mesh", MeshLabLibraries.Collision, MeshLabLibraries.Assets)]
    internal sealed partial class CollisionMeshTool : MeshLabTab, IUvTool3D, IUvToolFbxExport, IUvToolPreviewLod
    {
        // Set when the tab is shown; tests set it directly.
        UvToolContext ctx;

        /// <summary>
        /// The model the tab works on: the LODGroup's object, or without one the object whose meshes the window shows
        /// together, all as one level; null for nothing, and for a mesh shown alone (which model it is a part of is not said).
        /// </summary>
        GameObject ModelObject => ctx == null ? null
            : ctx.LodGroup != null ? ctx.LodGroup.gameObject
            : ctx.StandaloneMesh && ctx.StandaloneRoot != null ? ctx.StandaloneRoot : null;

        public override string ToolName => "Collision";
        public override string ToolId => "collision_mesh";
        public override int ToolOrder => 40;

        // First in the menu its two rarer siblings stand in, a line apart from them: whoever looks for collision there
        // looks for this tab.
        [MenuItem("Tools/Mesh Lab/Collision/Open Collision Tab", false, 29)]
        static void OpenTab() => UvToolHub.OpenWithTool("collision_mesh");

        // ── Mode ──
        // The values of Simplified (shown as One Surface) and ConvexDecomposition (Convex Pieces) are the sidecar's
        // (one mesh, hulls): never renumbered.
        // A part of the plan is kept as one or the other by what it is (GeneratedCollisionInfo.kept).
        enum CollisionMode { Simplified = 0, ConvexDecomposition = 1, Parts = 2 }
        CollisionMode mode = CollisionMode.Parts;

        // The modes in the order shown.
        static readonly CollisionMode[] ModeOrder = { CollisionMode.Parts, CollisionMode.Simplified, CollisionMode.ConvexDecomposition };
        static readonly GUIContent[] ModeOptions =
        {
            new GUIContent("Per Part", "Every part of the model gets its own collision mesh, by its own method: a mesh of its pieces, one convex shape, a box, one of its LODs, nothing. Kinds of object above set the method for the whole model; the tree below changes it for single parts. The one to start with."),
            new GUIContent("One Surface", "Each mesh becomes one simplified surface with about as many triangles as you ask for: ground, a terrain piece, a building's shell. No settings per part. Only for what stands still."),
            new GUIContent("Cut into Convex Pieces", "Each mesh is cut into convex pieces (hulls), across its own pieces where it must. For an object that moves and is one connected, bent or hollow mesh. Slow, and where an object is made of separate pieces Dynamic Prop follows it better: it never cuts one."),
        };

        static readonly string[] EngineOptions = { "By Planes", "By Voxels" };
        static readonly string[] OpenMeshOptions = { "Close Holes", "Rebuild Solid", "Leave Open" };

        // ── Simplified settings ──
        // Fraction of the bounds diagonal, and the turn in degrees that makes a shape edge.
        int simplifyTriangles = CollisionSimplifier.DefaultTriangles;
        float simplifyMaxError = CollisionSimplifier.BudgetMaxError;
        readonly CollisionSimplifiedEstimate estimate = new CollisionSimplifiedEstimate();
        float simplifyFeatureAngle = CollisionSimplifier.DefaultFeatureAngle;
        CollisionMeshBuilder.OpenMeshes simplifyOpenMeshes = CollisionMeshBuilder.OpenMeshes.CloseHoles;

        // ── Convex pieces' settings: the Structural preset to start with ──
        // The preset last pressed, whose values "(changed)" and Defaults go by.
        int convexPreset = StructuralPreset;
        CollisionMeshBuilder.ConvexEngine convexEngine = CollisionMeshBuilder.ConvexEngine.CoACD;
        float convexConcavity       = CollisionCoacd.DefaultConcavity;
        CollisionMeshBuilder.OpenMeshes openMeshes = CollisionMeshBuilder.OpenMeshes.CloseHoles;
        int   convexMaxHulls        = 8;
        int   convexResolution      = 100000;
        int   convexMaxVertsPerHull = 16;
        int   convexMaxRecursionDepth = 10;
        bool  convexShrinkWrap      = true;
        int   convexFillMode        = 0; // 0=FloodFill, 1=SurfaceOnly, 2=RaycastFill
        int   convexMinEdgeLength   = 2;
        bool  convexFindBestPlane   = false;
        float convexVolumeError     = 85f;
        // Model units: an opening wider than this stays open, whatever the fit tolerances
        // and the volume error allow. Presets do not change it.
        float convexMaxClosedGap    = .2f;
        bool  convexGroupParts = true;
        float convexPartGap         = .02f;
        float convexPartAngle       = 50f;
        bool convexPrepareElements = true;
        float convexBoxFill = .9f;
        float convexElementFit = .02f;
        int convexElementResolution = 32;
        int convexElementTriangles = 64;
        bool convexSimpleShapes = true;
        float convexShapeFit = .075f, convexProjectionThickness = .25f;

        // ── Results ──
        // How the result is kept: one mesh per source (Simplified) or hulls (ConvexDecomposition), whatever mode made it.
        CollisionMode generatedMode;
        readonly List<GeneratedCollisionInfo> lastResults = new List<GeneratedCollisionInfo>();
        // A node a source mesh of the last generation, the ones not built too.
        readonly List<CollisionReport.Node> lastReport = new List<CollisionReport.Node>();
        readonly List<Mesh> generatedMeshes = new List<Mesh>(); // kept alive for the FBX save and preview
        readonly List<Mesh> previewMeshes = new List<Mesh>(); // normals for surface preview only
        // Each generated mesh's edges as pairs of points, for the Scene view: found by the job's worker, gone with the result.
        // None for a result of parts, whose pieces have their own (shownPieces).
        readonly List<Vector3[]> resultLines = new List<Vector3[]>();
        // The 3D view shows the model with its collision over it, or the collision alone. It starts on the model: a model
        // gone from the view once Generate is over reads as a model lost.
        bool previewSource = true;

        struct GeneratedCollisionInfo
        {
            public string meshName;
            public int sourceTriCount;
            public int resultTriCount;
            public int hullCount;
            public int partGroupCount;
            public int mergedPartGroups;
            public float closedOpening;
            public bool closedAtHullLimit;
            public List<CollisionMeshBuilder.ElementReport> elementReports;
            public List<CollisionMeshBuilder.ShapeReport> shapeReports;
            public string hierarchyPath;
            public float resultError;
            public Transform sourceTransform; // renderer transform for correct placement
            // A part of the plan: how this result is kept (one mesh or a hull); null: as generatedMode says.
            public CollisionMode? kept;
        }

        // ── Lifecycle ──

        protected override void OnActivated()
        {
            ctx = Context;
            ReadPreferences();
            WatchSettings();
            InvalidatePreview();
            existingStale = true;
            partRowsStale = true;
            previewHierarchy++;
            EditorApplication.hierarchyChanged += MarkExistingStale;
            EditorApplication.projectChanged += OnProjectChanged;
            ChangeWatch.Imported += OnImported;
            SelectionChanges(PickFromScene, true);
            Updates(EstimateStep, true);
            Updates(PreviewStep, true);
            Updates(ResultStep, true);
            // What was made is held against the model as it is now: another tab may have changed it.
            CheckModel();
        }

        // The editor's update is static: the tab joins and leaves it here, never twice.
        static void Updates(EditorApplication.CallbackFunction step, bool on)
        {
            EditorApplication.update -= step;
            if (on) EditorApplication.update += step;
        }

        // Selection.selectionChanged is a static delegate field, not an event: set from a static method.
        static void SelectionChanges(System.Action handler, bool on)
        {
            Selection.selectionChanged -= handler;
            if (on) Selection.selectionChanged += handler;
        }

        // Leaving the tab gives back the preview copies; the result stays for the FBX save, and a
        // generation in flight goes on.
        protected override void OnDeactivating()
        {
            StopWatching();
            KeepPlan();
            StopPreview();
            DropPreviewWires();
            DestroyPreviewMeshes();
        }

        void StopWatching()
        {
            EditorApplication.hierarchyChanged -= MarkExistingStale;
            EditorApplication.projectChanged -= OnProjectChanged;
            ChangeWatch.Imported -= OnImported;
            SelectionChanges(PickFromScene, false);
            Updates(EstimateStep, false);
            Updates(PreviewStep, false);
            Updates(ResultStep, false);
            estimate.Stop();
            meshesRead.Clear();
        }

        protected override void OnClosing()
        {
            StopWatching();
            KeepPlan();
            ForgetUndo();
            StopPreview();
            DropPreview();
            // The parts kept for the window's models go with it.
            ForgetBuiltParts();
            DestroyGeneratedMeshes();
        }

        // The window read its model again: another one, or this one after an Undo, an edit in another tab or a save.
        public override void OnRefresh()
        {
            OnProjectChanged();
            // Behind another tab the context may still be getting read.
            if (IsActive || resultOf == null) CheckModel();
            else Later(CheckModel);
        }

        // An asset import invalidates snapshots, but is not a completed refresh of the window's
        // model. In particular an unrelated asset must not discard the generated collision.
        void OnProjectChanged()
        {
            estimate.SetSources(null, Array.Empty<(Mesh, string, float)>());
            estimateSourceKey = null;
            // An edit in place may leave a mesh its stamp.
            InvalidatePreview();
            refreshCount++;
            existingStale = true;
            partRowsStale = true;
            previewHierarchy++;
            Repaint();
        }

        // A file imported again where it stands is no change of the project to Unity: its meshes, the same objects with new
        // contents, are told by the import itself.
        void OnImported(List<string> paths)
        {
            if (ctx == null) return;
            foreach (var entry in ctx.MeshEntries)
                if (paths.Contains(AssetDatabase.GetAssetPath(entry.originalMesh)) || paths.Contains(AssetDatabase.GetAssetPath(entry.fbxMesh)))
                {
                    OnProjectChanged();
                    return;
                }
        }

        // The estimate of One Surface follows the model and the settings while the tab shows it and nothing runs.
        void EstimateStep()
        {
            if (!IsActive || mode != CollisionMode.Simplified || JobBlockedBy != null || ModelObject == null) return;
            string key = EstimateSourceKey();
            if (key != estimateSourceKey)
            {
                estimateSourceKey = key;
                estimate.SetSources(key, SourceMeshes().ConvertAll(source => (source.mesh, source.meshName, source.node.metres)));
            }
            if (estimate.Step(SimplifiedSettings())) Repaint();
        }

        string estimateSourceKey;

        // What the source meshes are: the model, the level they are of, and each entry's mesh and whether it is
        // included, so an entry turned off in another tab or a mesh replaced reads them again; and each refresh counts,
        // for a mesh changed in place. The model's scale too: the estimate says how far off in metres of the scene.
        string EstimateSourceKey() => SourcesKey() + FormattableString.Invariant($"/{refreshCount}/{Metres(ModelObject.transform)}");

        string SourcesKey() => MeshesKey() + "/" + ctx.SourceLodIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);

        int refreshCount;

        void MarkExistingStale()
        {
            existingStale = true;
            partRowsStale = true;
            previewHierarchy++;
            Repaint();
        }

        void DestroyPreviewMeshes()
        {
            foreach (var m in previewMeshes)
                DestroyCachedMesh(m);
            previewMeshes.Clear();
        }

        void DestroyGeneratedMeshes()
        {
            DestroyPreviewMeshes();
            foreach (var m in generatedMeshes)
                DestroyCachedMesh(m);
            generatedMeshes.Clear();
            resultLines.Clear();
            lastResults.Clear();
            lastReport.Clear();
            resultVersion++;
            ForgetParts();
            ForgetResult();
        }

        static void DestroyCachedMesh(Mesh mesh)
        {
            if (!mesh) return;
            // Notify every live view while the instance ID is still accessible,
            // releasing encoded copies, wires, ribbons and pending uploads.
            VertexChannels.RaiseChanged(mesh);
            UnityEngine.Object.DestroyImmediate(mesh);
        }

        // ── Drawing ──

        public override void OnDrawSidebar()
        {
            if (ModelObject == null)
            {
                DrawNoModel();
                return;
            }
            // Read between two passes of drawing, never inside one. The line over Generate needs them in every mode.
            if (Event.current.type == EventType.Layout)
            {
                ReadRowsWhenStale();
                if (existingStale) ReadExisting();
            }

            UiSection.Gap();
            DrawKind();
            UiSection.Gap();
            DrawWay();
            UiSection.Gap();
            if (mode == CollisionMode.Parts) DrawParts();
            else if (mode == CollisionMode.Simplified) DrawSimplifiedSettings();
            else DrawConvexSettings();

            UiSection.Gap();
            DrawGenerate();

            if (lastReport.Count > 0)
            {
                UiSection.Gap();
                DrawResult();
            }
            else if (droppedWords != null)
            {
                UiSection.Gap();
                UiStatus.Message(UiState.Warning, droppedWords);
            }

            DrawExisting();
        }

        // Nothing selected, or an object the tab cannot take yet: which of the two, and the way on.
        void DrawNoModel()
        {
            // The object is looked at between two passes of drawing: the button must be there in both or in none.
            if (Event.current.type == EventType.Layout) ReadLoneObject();
            if (loneObject == null)
            {
                UiEmptyState.Draw("No model selected",
                    "Click a model in the Scene or the Hierarchy. It comes from an FBX file: the collision meshes are made of its meshes, or of one of its LODs, and written into that file.");
                return;
            }
            if (loneGroups > 0)
            {
                UiEmptyState.Draw($"'{loneObject.name}' is more than one model",
                    $"There {(loneGroups == 1 ? "is a model with a LODGroup" : $"are {loneGroups} models with LODGroups")} below it. Click one of them in the Hierarchy.");
                return;
            }
            if (!loneHasLods)
            {
                if (UiEmptyState.Draw($"'{loneObject.name}' has no LODGroup",
                        "It needs none here: collision is made of all its meshes together, as one level.",
                        $"Make Collision for '{loneObject.name}'",
                        "Shows every visible mesh under the object here as one model, collision meshes left out. Changes nothing in the scene.", ctx.ModelKeptBy))
                    Later(TakeWithoutLodGroup);
                return;
            }
            // All its levels taken as one would give a collider of LOD0, LOD1 and LOD2 at once.
            if (UiEmptyState.Draw($"'{loneObject.name}' has no LODGroup",
                    "Its meshes are named as LODs. With a LODGroup collision is made of one of them, not of all at once.",
                    $"Add LODGroup to '{loneObject.name}'",
                    "Adds a LODGroup to the object in the scene. Meshes named _LOD0, _LOD1 become its levels; with no such names everything is one level, drawn at every distance. Undo takes it off again.", ctx.ModelKeptBy))
                Later(AddLodGroup);
        }

        // The object the window shows, or that is selected, with no LODGroup on or above it; and how many are below it.
        GameObject loneObject;
        int loneGroups, loneSeen;
        // Its meshes are named as levels past the first: they are not one level.
        bool loneHasLods;

        void ReadLoneObject()
        {
            var selected = Selection.activeGameObject;
            if (selected == null || EditorUtility.IsPersistent(selected) || !selected.scene.IsValid()) selected = ctx?.ShownRoot;
            int seen = selected != null ? selected.SessionId() : 0;
            // A part clicked inside a model stands for the model: its collision is made and saved whole.
            if (seen != loneSeen && selected != null && PivotMove.InstanceOf(selected, out _, out _, out _) is Transform model
                && model.GetComponentInParent<LODGroup>() == null && model.GetComponentInChildren<LODGroup>(true) == null) selected = model.gameObject;
            if (seen == loneSeen && (loneObject == null || loneObject.GetComponentInParent<LODGroup>() == null)) return;
            loneSeen = seen;
            bool lone = selected != null && selected.GetComponentInParent<LODGroup>() == null && selected.GetComponentInChildren<MeshRenderer>(true) != null;
            loneObject = lone ? selected : null;
            loneGroups = lone ? selected.GetComponentsInChildren<LODGroup>(true).Length : 0;
            loneHasLods = lone && loneGroups == 0 && Array.Exists(selected.GetComponentsInChildren<MeshRenderer>(),
                renderer => MeshNaming.LodIndex(renderer.name) > 0 && !MeshNaming.IsCollision(renderer.name));
        }

        // The object's meshes as one model of one level, as Cleanup and UV2 Transfer take one without a LODGroup.
        void TakeWithoutLodGroup()
        {
            if (loneObject == null || loneObject.GetComponentInParent<LODGroup>() != null) return;
            ctx.RefreshStandaloneHierarchy(loneObject);
            if (ModelObject == null)
            {
                UvtLog.Warn($"[Collision] '{loneObject.name}' has no visible mesh to make collision of.");
                return;
            }
            UvtLog.Info($"[Collision] '{loneObject.name}' without a LODGroup: {CountOf(ctx.MeshEntries.Count, "mesh", "meshes")} as one level.");
            OnRefresh();
            Repaint();
        }

        void AddLodGroup()
        {
            if (loneObject == null || loneObject.GetComponentInParent<LODGroup>() != null) return;
            var made = LodHierarchy.CreateByName(loneObject, true, out int levels, out _, out _);
            loneSeen = 0;
            if (made == null)
            {
                UvtLog.Warn($"[Collision] '{loneObject.name}' has no mesh a LODGroup could show.");
                return;
            }
            UvtLog.Info($"[Collision] Added a LODGroup to '{loneObject.name}' with {CountOf(levels, "level", "levels")}.");
            ctx.Refresh(made);
            OnRefresh();
            Repaint();
        }

        // ── What is it? ──

        // The kinds of object in rows that fit the column: what stands still first, what moves last. The empty name is
        // Automatic, the plan that sets nothing.
        static readonly string[][] KindRows =
        {
            new[] { "", "Static Prop", "Architecture" }, new[] { "Rubble", "Surface" }, new[] { "Dynamic Prop", "Dynamic Simple" },
        };

        const string AutomaticName = "Automatic";
        const string AutomaticSays = "Each part by what it is: a small one gets no collider, a convex one a single shape, any other a mesh of its own pieces.";

        static readonly GUIContent[][] KindOptions = Array.ConvertAll(KindRows, row => Array.ConvertAll(row, KindOption));

        static GUIContent KindOption(string name)
        {
            if (name.Length == 0)
                return new GUIContent(AutomaticName, AutomaticSays + " A collision mesh the model already has is kept. What the tab starts with; press it to go back to it.");
            var preset = Array.Find(CollisionPresets.All, p => p.name == name);
            return new GUIContent(preset.Shown, preset.tooltip + " Replaces a collision mesh already in the model.");
        }

        void DrawKind() => UiSection.Draw("What Is It?", () =>
        {
            string current = CurrentKind();
            for (int r = 0; r < KindRows.Length; r++)
            {
                int pressed;
                using (new EditorGUILayout.HorizontalScope())
                    pressed = UiActions.SegmentPressed(Array.IndexOf(KindRows[r], current), KindOptions[r]);
                if (pressed < 0) continue;
                string name = KindRows[r][pressed];
                // After this pass of drawing: a kind changes the mode and the plan, and with them what is drawn below.
                Later(() => ApplyKind(name));
            }
            UiStatus.Note(KindWords(current));
            if (mode == CollisionMode.Parts) DrawTarget();
            DrawLevel();
            UiStatus.Note(KeptWhere, KeptHow);
        }, "Choose what the object is: that sets how its collision is made. Everything below can stay as it is.");

        // The kind the settings are, "" for Automatic, null for settings of the user's own.
        internal string CurrentKind()
        {
            if (mode == CollisionMode.ConvexDecomposition) return null;
            if (mode == CollisionMode.Parts && CollisionPlan.Resolve(plan, "").own == CollisionPlan.Sets.None) return "";
            int at = mode == CollisionMode.Parts ? CollisionPresets.Matching(plan) : CollisionPresets.Matching(SimplifiedSettings());
            return at >= 0 ? CollisionPresets.All[at].name : null;
        }

        string KindWords(string kind)
        {
            if (kind == null)
                return mode == CollisionMode.ConvexDecomposition ? "Cut into convex pieces, by the settings below. Press a kind of object to leave them."
                    : "Your own settings, from below. Press a kind of object to start from it again.";
            return kind.Length == 0 ? AutomaticSays : Array.Find(CollisionPresets.All, p => p.name == kind).says;
        }

        /// <summary>
        /// Where the choices of this tab are kept, so that nobody counts on the rest of the team having them; null while
        /// nothing is chosen for the model.
        /// </summary>
        internal string KeptWhere
        {
            get
            {
                // Cut into Convex Pieces is one of the settings, which are the project's: the next model opens in it, and has to say so.
                if (mode == CollisionMode.ConvexDecomposition)
                    return $"{ModeOptions[Array.IndexOf(ModeOrder, mode)].text} and its settings are kept for the whole project, on this computer, not with the model: " +
                        "every model you pick opens this way until you press another kind of object above.";
                if (!CollisionPlan.SetsAnything(plan)) return null;
                if (!PlanHasFile) return "What you choose for this model is gone when the window closes: it is in no FBX file.";
                return planHasSidecar || PostprocessorDefineManager.IsEnabled()
                    ? "What you choose for this model is written beside its FBX (_uv2data.asset) when you save its collision, for everyone in the project. Until then it is on this computer only."
                    : "What you choose for this model is remembered on this computer only.";
            }
        }

        // How to keep them for the whole team, where only this computer has them: in the line's tooltip, since nobody has to
        // decide that to make a collision.
        string KeptHow => mode != CollisionMode.ConvexDecomposition && PlanHasFile && !planHasSidecar && !PostprocessorDefineManager.IsEnabled()
            ? "To keep it beside the FBX for everyone in the project, turn on Sidecar UV2 Mode in Project Settings ▸ Mesh Lab."
            : null;

        // A kind of object sets the model's row (the rows below keep what they set); Surface is the One Surface mode, which
        // the plan holds too (EditSettings).
        internal void ApplyKind(string name)
        {
            // The plan of the model shown now: one picked while another mode was drawn has not been read yet.
            if (ModelObject != null) LoadPlan(SourceMeshes());
            var preset = name.Length > 0 ? Array.Find(CollisionPresets.All, p => p.name == name) : null;
            // The Edit menu shows the step's name, and a slash in a menu can open a submenu.
            string step = "Collision: " + (preset != null ? preset.Shown.Replace(" / ", " or ") : AutomaticName);
            if (preset != null && !preset.OfPlan)
            {
                EditSettings(step, () =>
                {
                    mode = CollisionMode.Simplified;
                    simplifyTriangles = preset.simplified.targetTriangles;
                    simplifyMaxError = preset.simplified.maxError;
                    simplifyFeatureAngle = preset.simplified.featureAngle;
                    simplifyOpenMeshes = preset.simplified.openMeshes;
                });
                return;
            }
            EditSettings(step, () => mode = CollisionMode.Parts);
            EditPlan(step, () =>
            {
                if (preset != null) CollisionPresets.Apply(preset, plan);
                else
                {
                    CollisionPlan.Reset(plan, "");
                    plan.target = CollisionPlan.Target.Static;
                }
            });
            Repaint();
        }

        // The level of the model the meshes are made of: the one level UV2 Transfer works from too.
        void DrawLevel()
        {
            var levels = LevelNames();
            if (levels.Length < 2) return;
            int now;
            string blocked = LevelBlockedBy;
            using (new EditorGUI.DisabledScope(blocked != null))
                now = UiFields.Popup("Made From", UiActions.Tooltip(
                    "The level of the model the collision is made of, with its triangles. LOD0 follows the model closest; a lighter level is quicker and often enough. " +
                    "It is the same choice as Source LOD in UV2 Transfer. Methods set on single parts belong to the level they were set on.", blocked),
                    Mathf.Clamp(ctx.SourceLodIndex, 0, levels.Length - 1), levels);
            if (blocked == null && now != ctx.SourceLodIndex && now < levels.Length) Later(() => MakeFrom(now));
        }

        // The level is the window's, not this tab's: a run of UV2 Transfer behind the tab reads it for every level it makes.
        string LevelBlockedBy => JobBlockedBy ?? (ctx?.Assets?.Saving == true ? "Wait for the save to finish." : null);

        internal void MakeFrom(int level)
        {
            // A run may have begun since the click.
            if (LevelBlockedBy != null) return;
            ctx.SourceLodIndex = level;
            ctx.PreviewLod = level;
            partRowsStale = true;
            LookAtResult();
            Repaint();
            SceneView.RepaintAll();
        }

        string[] levelNames = Array.Empty<string>();
        string levelsOf;

        // Counted once for the meshes that are shown, from their index counts.
        string[] LevelNames()
        {
            string key = MeshesKey();
            if (key == levelsOf) return levelNames;
            levelsOf = key;
            var triangles = new long[Mathf.Max(1, ctx.LodCount)];
            foreach (var entry in ctx.MeshEntries)
            {
                var mesh = entry.originalMesh != null ? entry.originalMesh : entry.fbxMesh;
                if (mesh != null && entry.include && entry.lodIndex >= 0 && entry.lodIndex < triangles.Length) triangles[entry.lodIndex] += MeshFaces.TriangleCount(mesh);
            }
            levelNames = new string[triangles.Length];
            for (int i = 0; i < levelNames.Length; i++) levelNames[i] = FormattableString.Invariant($"LOD{i}: {triangles[i]:N0} tris");
            return levelNames;
        }

        string LevelWords => "the level it is made from (LOD" + ctx.SourceLodIndex.ToString(System.Globalization.CultureInfo.InvariantCulture) + ")";

        // ── How to make it ──

        void DrawWay()
        {
            int current = Array.IndexOf(ModeOrder, mode);
            if (!UiSection.Fold("Collision.Way", "How to Make It", false, ModeOptions[current].text)) return;
            int pressed;
            using (new EditorGUILayout.HorizontalScope())
                pressed = UiActions.SegmentPressed(current, ModeOptions);
            if (pressed >= 0 && pressed != current) Later(() => EditSettings("Collision: " + ModeOptions[pressed].text, () => mode = ModeOrder[pressed]));
        }

        // The preview, what the save will replace, and the button.
        void DrawGenerate()
        {
            if (mode == CollisionMode.Parts) DrawPreviewLine();
            DrawReplaced();
            if (sourceWithNoFile != null)
                UiStatus.Line(UiState.Warning, $"'{sourceWithNoFile}' comes from no FBX file: its collision can be made and looked at here, but not saved.",
                    "Collision is saved into the model's own FBX. To keep it, put the mesh into an FBX file first and use the model from that file.");
            if (resultChanged != null) UiStatus.Line(UiState.Stale, "Changed since Generate. Press Generate to keep this version for the save.");
            if (UiActions.Primary("Generate", GenerateTooltip, JobBlockedBy)) Later(StartGenerate);
        }

        CollisionSimplifier.Settings SimplifiedSettings() =>
            new CollisionSimplifier.Settings { targetTriangles = simplifyTriangles, maxError = simplifyMaxError, featureAngle = simplifyFeatureAngle, openMeshes = simplifyOpenMeshes };

        string GenerateTooltip => mode == CollisionMode.Parts
            ? "Make the collision meshes as shown and keep them for the save. Quick after the preview: what it has built is not built again. Nothing is written until you save. Runs in the background; Cancel is at the bottom of the window."
            : mode == CollisionMode.Simplified
            ? $"Make one simplified collision mesh for each mesh of {LevelWords} and keep them for the save. Nothing is written until you save. Runs in the background; Cancel is at the bottom of the window."
            : $"Cut each mesh of {LevelWords} into convex pieces and keep them for the save. Nothing is written until you save. It can take minutes; Cancel, at the bottom of the window, stops it between two meshes.";

        // Settings drawn straight on their values: a change is one step of Undo, written down as it is made.
        void Settings(string step, Action draw)
        {
            EditorGUI.BeginChangeCheck();
            draw();
            if (EditorGUI.EndChangeCheck()) EditSettings(step);
        }

        static CollisionMeshBuilder.OpenMeshes DrawOpenMeshes(CollisionMeshBuilder.OpenMeshes openMeshes) => (CollisionMeshBuilder.OpenMeshes)UiFields.Popup("Open Meshes",
            "What to do with a piece that is not closed: a wall with no back, a crate with no underside, a hole. " +
            "Close Holes: each hole gets a flat cap, which is right for most props; a sheet without thickness (a fence card) stays a sheet. " +
            "Rebuild Solid: also a piece the caps cannot close is rebuilt as a closed solid; slower, and small detail is lost. " +
            "Leave Open: used as it is, for a mesh that is meant to be open.",
            (int)openMeshes, OpenMeshOptions);

        void DrawSimplifiedSettings() => UiSection.Draw("One Surface", () => Settings("One Surface Settings", () =>
        {
            simplifyTriangles = UiFields.IntSlider("Triangles per Mesh",
                "About how many triangles each collision mesh gets. Fewer is cheaper for physics, more follows the model closer. A mesh gets fewer where that is enough, and stops above it where it would stand too far from the model (Max Error). The line below says what comes out.",
                simplifyTriangles, 16, 4096);
            DrawEstimate();
            if (UiSection.Tuning("Collision.SimplifiedTuning", SimplifiedTuningIsDefault, ResetSimplifiedTuning))
            {
                simplifyMaxError = UiFields.Slider("Max Error (%)",
                    "The farthest the collision may stand from the model, in percent of its size (1% is 2 cm on 2 m). Smaller follows the model closer, with more triangles than asked for where the shape needs them.",
                    simplifyMaxError * 100f, 0.05f, 5f) / 100f;
                simplifyFeatureAngle = UiFields.Slider("Shape Edge Angle",
                    "Degrees. An edge where the surface turns by more than this is kept: a corner, a step, a cut-out. Smaller keeps softer bends too, with more triangles.",
                    simplifyFeatureAngle, 5f, 90f);
                simplifyOpenMeshes = DrawOpenMeshes(simplifyOpenMeshes);
            }
        }), "Each mesh as one simplified surface: ground, walls, floors, stairs, a building's shell. For a Mesh Collider that is not convex, so only for what stands still.");

        bool SimplifiedTuningIsDefault =>
            Mathf.Approximately(simplifyMaxError, CollisionSimplifier.BudgetMaxError) &&
            Mathf.Approximately(simplifyFeatureAngle, CollisionSimplifier.DefaultFeatureAngle) &&
            simplifyOpenMeshes == CollisionMeshBuilder.OpenMeshes.CloseHoles;

        void ResetSimplified()
        {
            simplifyTriangles = CollisionSimplifier.DefaultTriangles;
            ResetSimplifiedTuning();
        }

        void ResetSimplifiedTuning()
        {
            simplifyMaxError = CollisionSimplifier.BudgetMaxError;
            simplifyFeatureAngle = CollisionSimplifier.DefaultFeatureAngle;
            simplifyOpenMeshes = CollisionMeshBuilder.OpenMeshes.CloseHoles;
        }

        // What the settings make, from the estimate the editor update keeps (EstimateStep); drawing only draws.
        void DrawEstimate()
        {
            var lines = CollisionSimplifiedEstimate.Words(estimate.Lines, estimate.ShownSettings);
            if (estimate.Busy)
                UiStatus.Line(UiState.Running, lines.Count == 0 ? "Counting the triangles…" : "Counting the triangles for the new settings…");
            else if (lines.Count == 0)
                UiStatus.Line(UiState.NotRun, "The triangles are counted once the source meshes are read.");
            foreach (var (state, text) in lines)
                UiStatus.Line(estimate.Busy ? UiState.Stale : state, text);
        }

        // In the order drawn. The first two follow a shape by cutting it, the last keeps simple shapes where they fit.
        const int StructuralPreset = 2;
        static readonly Func<CollisionMeshBuilder.ConvexDecompSettings>[] ConvexPresets =
        {
            () => CollisionMeshBuilder.ConvexDecompSettings.Default, () => CollisionMeshBuilder.ConvexDecompSettings.CoarseParts,
            () => CollisionMeshBuilder.ConvexDecompSettings.Structural,
        };
        static readonly GUIContent[] ConvexPresetOptions =
        {
            new GUIContent("Detailed", "The whole mesh in one go, without grouping: up to 16 hulls of up to 64 corners. Follows the shape closest, and costs physics the most."),
            new GUIContent("Coarse Pieces", "Pieces near each other are taken together, small gaps closed, structures that stand apart kept apart: up to 8 hulls of up to 16 corners. For a bench, a rack, a cart."),
            new GUIContent("Structural", "As Coarse Pieces, but a group a box or an extruded outline follows is that simple shape, and only the rest is cut. The cheapest for physics; the one to start with."),
        };

        void DrawConvexSettings() => UiSection.Draw("Convex Pieces", () => Settings("Convex Pieces Settings", () =>
        {
            int pressed;
            using (new EditorGUILayout.HorizontalScope())
                pressed = UiActions.SegmentPressed(convexPreset, ConvexPresetOptions);
            if (pressed >= 0)
                Later(() => EditSettings("Convex Pieces: " + ConvexPresetOptions[pressed].text, () =>
                {
                    convexPreset = pressed;
                    ApplyConvexPreset(ConvexPresets[pressed]());
                }));
            convexMaxHulls = UiFields.IntSlider("Max Hulls",
                "The most convex pieces (hulls) for each mesh. More follow the shape closer and cost physics more; for a prop that moves 4 to 8 are usual. With fewer hulls than separate pieces the nearest pieces share one.",
                convexMaxHulls, 1, 64);
            convexEngine = (CollisionMeshBuilder.ConvexEngine)UiFields.Popup("Cutting Method",
                "By Planes: cuts the mesh where it bends inwards; keeps its openings and follows it closer (CoACD). A piece that is not closed is still cut by voxels, and the result says so. " +
                "By Voxels: fills the mesh with small cubes and splits those; takes any mesh, but may close small openings (V-HACD).",
                (int)convexEngine, EngineOptions);
            openMeshes = DrawOpenMeshes(openMeshes);
            convexMaxClosedGap = Mathf.Max(0, UiFields.Float("Keep Openings Wider Than",
                "Metres, for a model at scale. A doorway, a window or a gap wider than this stays open: a hull that would close it is cut further. With too few Max Hulls it may still be closed, and the result says so. 0: any opening may be closed.",
                convexMaxClosedGap));
            convexSimpleShapes = UiFields.Check("Prefer Simple Shapes",
                "Where a box or an extruded outline follows a group of pieces, take that instead of cutting the group. Cheaper, and a box can become a Box Collider.",
                convexSimpleShapes);
            convexGroupParts = UiFields.Check("Group Nearby Pieces",
                "Take pieces that lie near each other and point the same way together, each group cut on its own. Off: the whole mesh is cut in one go.",
                convexGroupParts);
            bool available = ElementPreparationAvailable();
            using (new EditorGUI.DisabledScope(!available))
            {
                bool prepare = UiFields.Check("Prepare Pieces",
                    available
                        ? "Simplify each piece before it is cut: a box in the place of a piece that is almost one, the others rebuilt with few triangles. Quicker and cleaner on dense meshes; an open surface may be closed."
                        : "Needs the Remesh and Simplification libraries, which are turned off in Project Settings ▸ Mesh Lab.",
                    available && convexPrepareElements);
                if (available) convexPrepareElements = prepare;
            }
            DrawConvexTuning();
        }), "Each mesh as a few convex shapes, cut where one is not enough. For an object with a Rigidbody, and for one that stands still.");

        void DrawConvexTuning()
        {
            if (!UiSection.Tuning("Collision.Tuning", TuningIsDefault, ResetTuning)) return;
            if (convexSimpleShapes)
            {
                TuningTitle("Simple shapes");
                convexShapeFit = UiFields.Slider("Shape Fit (%)", "How far a box or an outline may stand from its group, in percent of the group's size. Larger: more groups become a simple shape, and follow the model less.", convexShapeFit * 100, .01f, 10) / 100;
                convexProjectionThickness = UiFields.Slider("Outline Thickness (%)", "How thick a group may be, in percent of its shorter side, to be taken as an extruded outline (a board, a plate, a bracket).", convexProjectionThickness * 100, 1, 100) / 100;
            }
            if (convexGroupParts)
            {
                TuningTitle("Grouping");
                convexPartGap = UiFields.Slider("Group Gap (%)", "Pieces nearer to each other than this, in percent of the mesh's size, go into one group. 0 keeps every piece apart.", convexPartGap * 100f, 0f, 10f) / 100f;
                convexPartAngle = UiFields.Slider("Group Angle", "Degrees. How differently two pieces may lie and still go into one group. Larger: groups reach around corners.", convexPartAngle, 0f, 90f);
            }
            if (convexPrepareElements && ElementPreparationAvailable())
            {
                TuningTitle("Preparing pieces");
                convexBoxFill = UiFields.Slider("Box Fill (%)", "A piece that fills at least this much of its box is replaced by the box. Lower: more boxes, less exact. A piece that is not closed never is.", convexBoxFill * 100, 50, 100) / 100;
                convexElementFit = UiFields.Slider("Piece Fit (%)", "How far a prepared piece may stand from the model, in percent of its size. Larger: simpler pieces.", convexElementFit * 100, .01f, 10) / 100;
                convexElementResolution = UiFields.IntSlider("Piece Voxels", "The detail a piece is rebuilt with: small cubes across it. More: closer to the model, and slower.", convexElementResolution, 16, 256);
                convexElementTriangles = UiFields.IntSlider("Piece Triangles", "Triangles a piece is simplified to before it is cut. It is not the triangle count of the collider.", convexElementTriangles, 12, 4096);
            }
            TuningTitle("Cutting");
            if (convexEngine == CollisionMeshBuilder.ConvexEngine.CoACD)
                convexConcavity = UiFields.Slider("Concavity", "By Planes: how deep a hollow one hull may close, relative to the size. Smaller: more hulls that follow the shape closer.", convexConcavity, CollisionCoacd.MinConcavity, .5f);
            convexMaxVertsPerHull = UiFields.IntSlider("Corners per Hull", "The most corners of one hull. More follow round shapes closer and cost physics more. Unity takes a convex collider of up to 255 triangles, which 128 corners stay within.", convexMaxVertsPerHull, 8, CollisionMeshBuilder.MaxConvexVertices);
            TuningTitle(convexEngine == CollisionMeshBuilder.ConvexEngine.CoACD ? "By Voxels (for what is not closed)" : "By Voxels");
            convexVolumeError = UiFields.Slider("Volume Error (%)", "How much a hull's volume may differ from what it covers. Larger: cutting stops earlier, with fewer hulls and more detail closed.", convexVolumeError, .1f, 100f);
            convexResolution = Mathf.Clamp(UiFields.Int("Voxels", "Small cubes the whole mesh is filled with, 10,000 to 1,000,000. More: more exact, and slower.", convexResolution), 10000, 1000000);
            convexFillMode = UiFields.Popup("Inside Is", "How the inside of a mesh is told from the outside. Flood Fill: for closed meshes. Surface Only: the mesh is a hollow shell. Raycast Fill: for meshes with holes.", convexFillMode, FillModeNames);
            convexMaxRecursionDepth = UiFields.IntSlider("Cuts in a Row", "How many times a piece may be cut again. It starts at the most there is. Fewer: quicker, less memory, and coarser hulls.", convexMaxRecursionDepth, 1, CollisionMeshBuilder.MaxConvexRecursionDepth);
            convexMinEdgeLength = UiFields.IntSlider("Smallest Cut (voxels)", "A piece narrower than this many voxels is not cut again. Smaller: more detail.", convexMinEdgeLength, 1, 8);
            convexShrinkWrap = UiFields.Check("Shrink to the Surface", "Move the hulls' corners from the voxels back onto the model's surface. A closer fit; turn it off only if hulls come out spiky.", convexShrinkWrap);
            convexFindBestPlane = UiFields.Check("Search for the Best Cut", "Try more places for each cut than the middle. Slower, sometimes a better fit.", convexFindBestPlane);
        }

        static void TuningTitle(string title) => GUILayout.Label(title, EditorStyles.miniBoldLabel);

        static readonly string[] FillModeNames = { "Flood Fill", "Surface Only", "Raycast Fill" };

        bool TuningIsDefault => SameTuning(ConvexPresets[convexPreset]());

        bool SameTuning(CollisionMeshBuilder.ConvexDecompSettings d) =>
            Same(convexShapeFit, d.shapeFitError) && Same(convexProjectionThickness, d.projectionThicknessRatio) &&
            Same(convexPartGap, d.partMergeDistance) && Same(convexPartAngle, d.partMergeAngle) &&
            Same(convexBoxFill, d.boxFillThreshold) && Same(convexElementFit, d.elementFitError) &&
            convexElementResolution == d.elementRemeshResolution && convexElementTriangles == d.elementTargetTriangles &&
            Same(convexConcavity, d.concavity) &&
            Same(convexVolumeError, d.minVolumePerHull) && convexResolution == d.resolution &&
            convexMaxVertsPerHull == d.maxVertsPerHull && convexFillMode == d.fillMode &&
            convexMaxRecursionDepth == d.maxRecursionDepth && convexMinEdgeLength == d.minEdgeLength &&
            convexShrinkWrap == d.shrinkWrap && convexFindBestPlane == d.findBestPlane;

        static bool Same(float a, float b) => Mathf.Approximately(a, b);

        void ResetTuning()
        {
            var d = ConvexPresets[convexPreset]();
            convexShapeFit = d.shapeFitError; convexProjectionThickness = d.projectionThicknessRatio;
            convexPartGap = d.partMergeDistance; convexPartAngle = d.partMergeAngle;
            convexBoxFill = d.boxFillThreshold; convexElementFit = d.elementFitError;
            convexElementResolution = d.elementRemeshResolution; convexElementTriangles = d.elementTargetTriangles;
            convexConcavity = d.concavity;
            convexVolumeError = d.minVolumePerHull; convexResolution = d.resolution;
            convexMaxVertsPerHull = d.maxVertsPerHull; convexFillMode = d.fillMode;
            convexMaxRecursionDepth = d.maxRecursionDepth; convexMinEdgeLength = d.minEdgeLength;
            convexShrinkWrap = d.shrinkWrap; convexFindBestPlane = d.findBestPlane;
        }

        // ── Generate ──

        void ApplyConvexPreset(CollisionMeshBuilder.ConvexDecompSettings settings)
        {
            convexEngine = settings.engine;
            openMeshes = settings.openMeshes;
            convexConcavity = CollisionCoacd.Concavity(settings.concavity);
            convexMaxHulls = settings.maxHulls;
            convexResolution = settings.resolution;
            convexMaxVertsPerHull = settings.maxVertsPerHull;
            convexVolumeError = settings.minVolumePerHull;
            convexMaxRecursionDepth = settings.maxRecursionDepth;
            convexShrinkWrap = settings.shrinkWrap;
            convexFillMode = settings.fillMode;
            convexMinEdgeLength = settings.minEdgeLength;
            convexFindBestPlane = settings.findBestPlane;
            convexGroupParts = settings.groupNearbyParts;
            convexPartGap = settings.partMergeDistance;
            convexPartAngle = settings.partMergeAngle;
            convexPrepareElements = settings.prepareElements;
            convexBoxFill = settings.boxFillThreshold;
            convexElementFit = settings.elementFitError;
            convexElementResolution = settings.elementRemeshResolution;
            convexElementTriangles = settings.elementTargetTriangles;
            convexSimpleShapes = settings.preferSimpleShapes;
            convexShapeFit = settings.shapeFitError;
            convexProjectionThickness = settings.projectionThicknessRatio;
        }

        /// <summary>A mesh of the level collision is made from, as the job reads it.</summary>
        sealed class Source
        {
            internal MeshEntry entry;
            internal Mesh mesh;
            internal string path, meshName;
            // The mesh's own name, read on the main thread: hulls are named after it.
            internal string sourceName;
            internal Vector3[] positions;
            internal int[] indices;
            internal string error;
            internal CollisionSimplifier.Result simplified;
            internal CollisionMeshBuilder.ConvexDecompResult convex;
            // Of One Surface and Convex Pieces: the edges of each mesh made of it, in the meshes' order; null for one that failed.
            internal List<Vector3[]> lines;
            internal CollisionProxy.Result proxy;
            internal CollisionConvex.Result shape;
            internal CollisionWrap.Result wrap;
            internal CollisionCompound.Result compound;
            internal CollisionReport.Node node;
            // A part of the plan: the row it is made on and by, the meshes that go into it (in the frame of the
            // first one's node), what is known of it and what its method came to.
            internal string host;
            internal CollisionPlan.Resolved row;
            internal List<PartMember> members;
            internal CollisionPlan.Facts facts;
            internal CollisionPlan.Decision decision;
            // One element of a mesh made as a part of its own: the mesh it is of, on which its collider is kept.
            internal bool element;
            internal PartMember owner;
            // A part every element of which went its own way: nothing is made of it as one.
            internal bool apartWhole;
            // Convex and Proxy: the hulls as one mesh or the proxy, for the fit.
            internal Vector3[] madePositions;
            internal int[] madeIndices;
            // What the part was built of, as the key its result is kept by; null for a part that is not built.
            internal string key;
        }

        void StartGenerate()
        {
            var job = GenerateJob();
            // Nothing to make collision from: a lesson that waits for the meshes does not go on without them.
            if (job == null || !Run(job)) OwnWorkCutShort();
        }

        /// <summary>
        /// The generation as a job over the source LOD's meshes, or null with nothing to generate.
        /// The meshes it makes become the result only when it is done; cancelled or failed, they
        /// are destroyed and the last result stays.
        /// </summary>
        internal UiJob GenerateJob()
        {
            if (ModelObject == null) return null;
            var sources = SourceMeshes();
            if (sources.Count == 0)
            {
                UvtLog.Warn("No source meshes found for collision generation.");
                return null;
            }

            var made = new List<Mesh>();
            var infos = new List<GeneratedCollisionInfo>();
            var startedMode = mode;
            // A part of the plan says itself how it is kept; the other modes keep every result alike.
            var keptAs = startedMode == CollisionMode.Parts ? CollisionMode.Simplified : startedMode;
            // What the result will be of: the model, the settings and the level as they stand now.
            var madeFrom = Now();
            if (!Busy) jobMeshes = madeFrom.meshes;
            var job = new UiJob("Generate collision");
            if (startedMode == CollisionMode.Parts)
            {
                // A preview under way is given up: the build below takes its turn. What a preview built is not taken
                // on trust: the meshes are read again, and a part is found as built only by what is read now.
                InvalidatePreview();
                sources = PartSources(out float modelSize);
                var target = plan.target;
                string planned = JsonUtility.ToJson(plan);
                // What the result is made of, as the preview's key: a preview of anything else is shown in its place.
                string madeOf = PreviewKey();
                // The worker reads the plan for the elements it finds: a copy, so a change made meanwhile is not half of it.
                var plannedCopy = JsonUtility.FromJson<CollisionPlan.Model>(planned);
                bool wrap = WrapAvailable;
                CollisionBudget.Result budget = null;
                var shown = new List<Shown>();
                job.InSlices("Reading meshes", () => ReadParts(sources))
                   // A part's joins, surfaces or shell can take seconds with nothing to report between them: no stall limit.
                   .OnWorker("Building the parts", worker => budget = BuildParts(sources, plannedCopy, target, modelSize, wrap, worker), stallSeconds: 0)
                   .InSlices("Making meshes", () => MakeParts(sources, made, infos, shown))
                   .OnWorker("Measuring the fit", worker =>
                   {
                       FindEdges(shown, worker);
                       MeasureHulls(sources, CollisionMeshBuilder.OpenMeshes.CloseHoles, worker);
                   }, stallSeconds: 0);
                job.Then((outcome, error) =>
                {
                    Finish(outcome, error, keptAs, made, infos, sources);
                    if (outcome != UiJobOutcome.Done) return;
                    RememberParts(sources, planned, modelSize);
                    madeKey = madeOf;
                    // The result is of what stood when the job began; the next look corrects it if that changed meanwhile.
                    previewNow = madeOf;
                    modelBudget = budget;
                    shownPieces.AddRange(shown);
                    TakeResult(madeFrom);
                });
                return job;
            }
            string plannedWay = JsonUtility.ToJson(plan);
            // Every mesh is a part of its own here; one whose collision made by hand is to stay is left alone.
            MakeEachItsPart(sources);
            if (startedMode == CollisionMode.Simplified)
            {
                var settings = SimplifiedSettings();
                job.InSlices("Reading meshes", () => ReadSources(sources))
                   .OnWorker("Simplifying", worker => SimplifyAll(sources, settings, worker), stallSeconds: 0) // reports per source only: no limit yet
                   .InSlices("Making meshes", () => MakeSimplified(sources, made, infos));
            }
            else
            {
                var settings = ConvexSettings();
                job.InSlices("Reading meshes", () => ReadSources(sources))
                   // CoACD / V-HACD answer only when a part is done, with no sign of life between: no stall limit.
                   .OnWorker("Decomposing", worker => DecomposeAll(sources, settings, worker), stallSeconds: 0)
                   .InSlices("Making hulls", () => MakeConvex(sources, made, infos))
                   .OnWorker("Measuring the fit", worker => MeasureHulls(sources, settings.openMeshes, worker), stallSeconds: 0); // reports per source only
            }
            job.Then((outcome, error) =>
            {
                Finish(outcome, error, keptAs, made, infos, sources);
                if (outcome != UiJobOutcome.Done) return;
                foreach (var source in sources)
                    if (source.lines != null) resultLines.AddRange(source.lines);
                RememberHandMade(sources);
                RememberOtherLevels(sources);
                madeWay = plannedWay;
                TakeResult(madeFrom);
            });
            return job;
        }

        void TakeResult(MadeOf from)
        {
            resultOf = from;
            LookAtResult();
        }

        void MakeEachItsPart(List<Source> sources)
        {
            var root = ModelObject.transform;
            var paths = new CollisionHierarchyAnalyzer.Paths();
            var facts = KeepsExisting ? ReadFacts(root, sources, new PartLevels(ctx.MeshEntries), paths) : null;
            foreach (var source in sources)
            {
                string row = RowPath(root, source, paths);
                source.members = new List<PartMember> { MemberOf(root, source, row, NodeOf(root, source) ?? root) };
                if (facts != null && facts[row].handMade) source.node.built = CollisionReport.Built.Kept;
            }
        }

        static bool IsKept(Source source) => source.node.built == CollisionReport.Built.Kept;

        /// <summary>The meshes of the level collision is made from, one source each, as Generate and the estimate take them.</summary>
        List<Source> SourceMeshes()
        {
            var sources = new List<Source>();
            if (ModelObject == null) return sources;
            foreach (var source in CollisionHierarchyAnalyzer.Analyze(ModelObject.transform, ctx.MeshEntries, ctx.SourceLodIndex))
            {
                var mesh = source.entry.originalMesh ?? source.entry.fbxMesh;
                if (mesh == null) continue;
                // Working geometry may carry _wc; persistence keeps the imported source's name.
                string meshName = source.entry.fbxMesh != null ? source.entry.fbxMesh.name : mesh.name;
                sources.Add(new Source { entry = source.entry, mesh = mesh, path = source.path, meshName = meshName,
                    node = new CollisionReport.Node { path = source.path, mesh = meshName,
                        metres = Metres(source.entry.renderer != null ? source.entry.renderer.transform : ModelObject.transform) } });
            }
            return sources;
        }

        static IEnumerator<float> ReadSources(List<Source> sources)
        {
            for (int i = 0; i < sources.Count; i++)
            {
                var source = sources[i];
                if (IsKept(source)) continue;
                if (source.mesh != null) source.sourceName = source.mesh.name;
                source.error = CollisionMeshBuilder.ReadSource(source.mesh, out source.positions, out source.indices);
                yield return (i + 1f) / sources.Count;
            }
        }

        // Worker: whether there is a source to work on, its data looked at here rather than as it was read.
        static bool IsSound(Source source)
        {
            if (source.positions == null) return false;
            source.error ??= CollisionMeshBuilder.SourceError(source.positions, source.indices);
            return source.error == null;
        }

        // Worker: the sources beside each other on the cores, each writing only what is its own, so that one comes out as
        // it would alone; the progress is the sources done. inTurn: one after another.
        static void EachSource(List<Source> sources, UiJobWorker worker, Action<Source> work, bool inTurn = false)
        {
            int done = 0;
            CollisionShapes.EachLong(Enumerable.Range(0, sources.Count), worker.Token, i =>
            {
                worker.ThrowIfCancelled();
                worker.Report((float)Volatile.Read(ref done) / sources.Count, sources[i].meshName);
                work(sources[i]);
                Interlocked.Increment(ref done);
            }, inTurn);
            worker.Report(1f);
        }

        // Worker: plain arrays only. A source is one piece of work; cancel is looked at between them. A piece rebuilt as a
        // solid fills the native voxel grid, large and not known to be safe from two threads: those go in turn.
        static void SimplifyAll(List<Source> sources, CollisionSimplifier.Settings settings, UiJobWorker worker) => EachSource(sources, worker, source =>
        {
            if (!IsSound(source)) return;
            var result = CollisionSimplifier.Simplify(source.positions, source.indices, settings, worker.Token);
            source.simplified = result;
            source.node.requestedError = settings.maxError * CollisionSimplifier.Diagonal(source.positions);
            ReportRepair(source.node, result.repair);
            // Measured against what was simplified: a cap over a missing underside is surface, not error.
            if (!result.ok) return;
            source.node.fit = CollisionFit.Measure(result.repairedPositions, result.repairedIndices, result.positions, result.indices, worker.Token);
            source.lines = new List<Vector3[]> { EdgesOf(result.positions, result.indices, worker.Token) };
        }, inTurn: settings.openMeshes == CollisionMeshBuilder.OpenMeshes.Remesh);

        static IEnumerator<float> MakeSimplified(List<Source> sources, List<Mesh> made, List<GeneratedCollisionInfo> infos)
        {
            for (int i = 0; i < sources.Count; i++)
            {
                var source = sources[i];
                if (IsKept(source)) continue;
                var result = source.simplified;
                string error = source.error ?? result.error;
                var node = source.node;
                node.sourceTriangles = result.sourceTriangles;
                if (error != null || !result.ok)
                {
                    node.built = CollisionReport.Built.Failed;
                    node.error = error ?? "No result";
                    UvtLog.Warn($"Simplified collision failed for {source.meshName}: {node.error}");
                }
                else
                {
                    node.built = CollisionReport.Built.Simplified;
                    node.resultTriangles = result.indices.Length / 3;
                    made.Add(CollisionMeshBuilder.CreateMesh(source.sourceName + "_collision", result.positions, result.indices));
                    infos.Add(new GeneratedCollisionInfo
                    {
                        meshName = source.meshName,
                        sourceTriCount = result.sourceTriangles,
                        resultTriCount = result.indices.Length / 3,
                        hullCount = 1,
                        resultError = result.resultError,
                        sourceTransform = source.entry.renderer != null ? source.entry.renderer.transform : null
                    });
                }
                yield return (i + 1f) / sources.Count;
            }
        }

        CollisionMeshBuilder.ConvexDecompSettings ConvexSettings() => new CollisionMeshBuilder.ConvexDecompSettings
        {
            engine            = convexEngine,
            openMeshes        = openMeshes,
            concavity         = convexConcavity,
            maxHulls          = convexMaxHulls,
            resolution        = convexResolution,
            maxVertsPerHull   = convexMaxVertsPerHull,
            minVolumePerHull  = convexVolumeError,
            maxRecursionDepth = convexMaxRecursionDepth,
            shrinkWrap        = convexShrinkWrap,
            fillMode          = convexFillMode,
            minEdgeLength     = convexMinEdgeLength,
            findBestPlane     = convexFindBestPlane,
            groupNearbyParts  = convexGroupParts,
            partMergeDistance = convexPartGap,
            partMergeAngle    = convexPartAngle,
            prepareElements   = convexPrepareElements && ElementPreparationAvailable(),
            boxFillThreshold  = convexBoxFill,
            elementFitError   = convexElementFit,
            elementRemeshResolution = convexElementResolution,
            elementTargetTriangles = convexElementTriangles,
            preferSimpleShapes = convexSimpleShapes,
            shapeFitError = convexShapeFit,
            projectionThicknessRatio = convexProjectionThickness,
            maxClosedGap = convexMaxClosedGap
        };

        // CoACD and V-HACD are not known to run twice at once: a decomposition left behind by a cancel holds this until its
        // native call returns, and the next job's waits for it on its worker.
        static readonly object DecomposeGate = new object();

        // Worker: plain arrays only. A cancel is looked at between the sources and between the native runs of one.
        static void DecomposeAll(List<Source> sources, CollisionMeshBuilder.ConvexDecompSettings settings, UiJobWorker worker)
        {
            for (int i = 0; i < sources.Count; i++)
            {
                worker.ThrowIfCancelled();
                var source = sources[i];
                worker.Report((float)i / sources.Count, source.meshName);
                if (!IsSound(source)) continue;
                bool taken = false;
                try
                {
                    // The wait for a run left behind stops at a cancel, and a run cancelled meanwhile does not start.
                    while (!(taken = System.Threading.Monitor.TryEnter(DecomposeGate, 100))) worker.ThrowIfCancelled();
                    worker.ThrowIfCancelled();
                    source.convex = CollisionMeshBuilder.Decompose(source.sourceName, source.positions, source.indices, settings, worker.Token);
                }
                finally { if (taken) System.Threading.Monitor.Exit(DecomposeGate); }
                if (source.convex.ok) source.lines = source.convex.pieces.ConvertAll(piece => EdgesOf(piece.positions, piece.indices, worker.Token));
            }
            worker.Report(1f);
        }

        // Main thread: each source's hulls as meshes, its lines in the log and the report.
        static IEnumerator<float> MakeConvex(List<Source> sources, List<Mesh> made, List<GeneratedCollisionInfo> infos)
        {
            for (int i = 0; i < sources.Count; i++)
            {
                var source = sources[i];
                if (IsKept(source)) continue;
                var result = source.error == null
                    ? source.convex
                    : new CollisionMeshBuilder.ConvexDecompResult { error = source.error };
                if (source.error == null && result.pieces == null && result.hulls == null)
                    result.error ??= "The decomposition did not run";
                CollisionMeshBuilder.Materialize(ref result);
                if (!result.ok)
                {
                    source.node.built = CollisionReport.Built.Failed;
                    source.node.error = result.error;
                    UvtLog.Warn($"Convex decomposition failed for {source.meshName}: {result.error}");
                }
                else
                {
                    made.AddRange(result.hulls);
                    LogConvex(source, result);
                    ReportHulls(source, result);
                    infos.Add(new GeneratedCollisionInfo
                    {
                        meshName = source.meshName,
                        sourceTriCount = result.sourceTriCount,
                        resultTriCount = result.hulls.Sum(hull => hull.triangles.Length / 3),
                        hullCount = result.hulls.Count,
                        partGroupCount = result.partGroupCount,
                        mergedPartGroups = result.mergedPartGroups,
                        closedOpening = result.closedOpening,
                        closedAtHullLimit = result.closedAtHullLimit,
                        elementReports = result.elementReports,
                        shapeReports = result.shapeReports,
                        hierarchyPath = source.path,
                        sourceTransform = source.entry.renderer != null ? source.entry.renderer.transform : null
                    });
                }
                yield return (i + 1f) / sources.Count;
            }
        }

        static void ReportRepair(CollisionReport.Node node, CollisionOpenRepair.Counts repair)
        {
            node.cappedParts = repair.capped;
            node.remeshedParts = repair.remeshed;
            node.sheetParts = repair.sheets;
            node.openParts = repair.open;
            node.openReason = repair.openReason;
            node.remeshMoved = repair.moved;
        }

        static void ReportHulls(Source source, CollisionMeshBuilder.ConvexDecompResult result)
        {
            var node = source.node;
            node.built = CollisionReport.Built.Hulls;
            node.sourceTriangles = result.sourceTriCount;
            node.hulls = result.hulls.Count;
            node.partGroups = result.partGroupCount;
            node.mergedGroups = result.mergedPartGroups;
            node.closedOpening = result.closedOpening;
            node.coacdParts = result.coacdParts;
            node.vhacdParts = result.vhacdParts;
            node.notClosedParts = result.notClosedParts;
            node.overBudgetParts = result.overBudgetParts;
            node.cappedParts = result.cappedParts;
            node.remeshedParts = result.remeshedParts;
            node.sheetParts = result.sheetParts;
            node.openParts = result.openParts;
            node.openReason = result.openReason;
            node.coacdUnavailable = result.coacdUnavailable;
            node.closedAtHullLimit = result.closedAtHullLimit;
            if (result.shapeReports != null)
                foreach (var shape in result.shapeReports)
                {
                    if (shape.kind == CollisionMeshBuilder.ShapeKind.Box) node.boxes++;
                    else if (shape.kind == CollisionMeshBuilder.ShapeKind.Projected) node.profiles++;
                }
            Join(result.hulls.Select(hull => (hull.vertices, hull.triangles)), out source.madePositions, out source.madeIndices);
            node.resultTriangles = source.madeIndices.Length / 3;
        }

        // Worker: the hulls against the model they were made from.
        // Closed holes are surface, not error: the hulls are measured against the model with its flat holes
        // capped (a remeshed piece against the model itself, so the remesh's own error shows).
        static void MeasureHulls(List<Source> sources, CollisionMeshBuilder.OpenMeshes openMeshes, UiJobWorker worker) => EachSource(sources, worker, source =>
        {
            if (source.madeIndices == null || source.positions == null) return;
            Vector3[] model = source.positions;
            int[] faces = source.indices;
            if (openMeshes != CollisionMeshBuilder.OpenMeshes.Leave)
            {
                var capped = CollisionOpenRepair.Repair(model, faces, CollisionMeshBuilder.OpenMeshes.CloseHoles, 0, cancel: worker.Token);
                if (capped.pieces.capped > 0) { model = capped.positions; faces = capped.indices; }
            }
            source.node.fit = CollisionFit.Measure(model, faces, source.madePositions, source.madeIndices, worker.Token);
        });

        static void LogConvex(Source source, CollisionMeshBuilder.ConvexDecompResult result)
        {
            string name = source.path ?? source.meshName;
            if (result.elementReports != null && result.elementReports.Count > 0)
                UvtLog.Info($"Collision pieces for {source.meshName}: {ElementSummary(result.elementReports)}");
            if (result.closedOpening > 0)
                UvtLog.Warn($"Collision for {name}: a hull closes an opening of {result.closedOpening:0.###} model units, wider than the largest closed gap; {CollisionOpeningGuard.ClosedCause(result.closedAtHullLimit)}.");
            if (result.shapeReports != null) UvtLog.Info($"Collision shapes for {name}: {ShapeSummary(result.shapeReports)}");
        }

        // The job is over: done, its meshes replace the last result; else they go and the last result stays.
        void Finish(UiJobOutcome outcome, Exception error, CollisionMode keptAs, List<Mesh> made, List<GeneratedCollisionInfo> infos,
            List<Source> sources)
        {
            if (outcome != UiJobOutcome.Done)
            {
                foreach (var mesh in made) UnityEngine.Object.DestroyImmediate(mesh);
                made.Clear();
                if (outcome == UiJobOutcome.Failed) UvtLog.Error("Collision generation failed: " + error);
                else UvtLog.Info("Collision generation cancelled; the last result is kept.");
                Repaint();
                return;
            }
            DestroyGeneratedMeshes();
            generatedMode = keptAs;
            generatedMeshes.AddRange(made);
            lastResults.AddRange(infos);
            foreach (var source in sources) lastReport.Add(source.node);
            unsaved = generatedMeshes.Count > 0;
            if (lastResults.Count > 0)
                UvtLog.Info($"Collision generation complete: {lastResults.Count} source mesh(es), {generatedMeshes.Count} collision mesh(es), {lastResults.Sum(r => r.resultTriCount):N0} triangles.");
            Repaint();
            SceneView.RepaintAll();
        }

        static bool ElementPreparationAvailable()
        {
            // Preparation is an optional remesh capability; disabling it must not
            // remove the basic Collision tab or bypass the project's module choices.
            var disabled = MeshLabProjectSettings.Instance.disabledLibraryIds;
            return !disabled.Contains(MeshLabLibraries.Remesh) && !disabled.Contains(MeshLabLibraries.Simplification);
        }

        static string ElementSummary(List<CollisionMeshBuilder.ElementReport> reports) =>
            $"{reports.Count} pieces: {reports.Count(e => e.preparation == CollisionMeshBuilder.ElementPreparation.Box)} box, " +
            $"{reports.Count(e => e.preparation == CollisionMeshBuilder.ElementPreparation.RemeshDecimate)} remesh, " +
            $"{reports.Count(e => e.preparation == CollisionMeshBuilder.ElementPreparation.Decimate)} decimate, " +
            $"{reports.Count(e => e.preparation == CollisionMeshBuilder.ElementPreparation.Source)} original; " +
            $"{reports.Sum(e => e.sourceTriangles):N0} -> {reports.Sum(e => e.preparedTriangles):N0} input tris";

        static string ShapeSummary(List<CollisionMeshBuilder.ShapeReport> reports) =>
            $"{reports.Count(s => s.kind == CollisionMeshBuilder.ShapeKind.Box)} boxes, " +
            $"{reports.Count(s => s.kind == CollisionMeshBuilder.ShapeKind.Projected)} projected profiles, " +
            $"{reports.Count(s => s.kind == CollisionMeshBuilder.ShapeKind.ConvexMesh)} 3D hulls";

        Matrix4x4 SourceMatrix(GeneratedCollisionInfo result) => result.sourceTransform != null
            ? result.sourceTransform.localToWorldMatrix : ModelObject.transform.localToWorldMatrix;

        Matrix4x4 PreviewMatrix(GeneratedCollisionInfo result) => ctx.PreviewMatrix(result.sourceTransform);

        // ── Sidecar persistence ──

        // A generation that made no mesh is saved too where it leaves something to take away: every part None. One that
        // is no longer what the settings and the model make is not saved: what is on screen is something else.
        public bool CanExportFbx => ResultStands && NoFileWords == null;

        /// <summary>Whether there is a result to save as the settings and the model stand, whatever file its meshes are of.</summary>
        internal bool ResultStands => ModelObject != null && !Busy && !UvProgress.IsActive && resultChanged == null
            && (generatedMeshes.Count > 0 ? lastResults.Count > 0 : HasRemovals) && generatedMeshes.All(mesh => mesh != null)
            && lastResults.Sum(result => result.hullCount) == generatedMeshes.Count;

        public void ExportFbx(bool overwriteSource)
        {
            LookAtResult();
            if (!CanExportFbx) return;
            saving = true;
            jobMeshes = null;
            saveWords = null;
            if (!TryStartSidecars(out var prepared))
            {
                saving = false;
                return;
            }
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            // Where the save itself runs in the call (batch mode, a tool that chooses the paths and reads the result
            // right after, another job holding the editor), so does the read before it.
            if (ctx.Assets.SavesInline)
            {
                foreach (var sidecar in prepared) ReadDocumentPaths(sidecar);
                SaveStaged(prepared, overwriteSource);
                return;
            }
            // How each file itself names the source nodes is read from the FBX, a whole file through the FBX SDK:
            // on a worker, the editor free meanwhile. The save, a job of its own, starts once that is over.
            int version = resultVersion;
            var job = new UiJob("Save collision");
            // The FBX SDK answers only when a file is read, with no sign of life between: no stall limit.
            job.OnWorker("Reading the FBX", worker =>
            {
                for (int i = 0; i < prepared.Count; i++)
                {
                    worker.ThrowIfCancelled();
                    worker.Report((float)i / prepared.Count, System.IO.Path.GetFileName(prepared[i].fbxPath));
                    ReadDocumentPaths(prepared[i]);
                }
            }, stallSeconds: 0);
            job.Then((outcome, error) =>
            {
                if (outcome == UiJobOutcome.Failed) UvtLog.Error("[Collision] The FBX could not be read; nothing was saved: " + error);
                else if (outcome != UiJobOutcome.Done) UvtLog.Info("[Collision] Save cancelled while the FBX was read; nothing was saved.");
                if (outcome != UiJobOutcome.Done)
                {
                    saving = false;
                    saveState = outcome == UiJobOutcome.Failed ? UiState.Error : UiState.NotRun;
                    saveWords = outcome == UiJobOutcome.Failed ? "Not saved: the FBX could not be read. The Console says why" : CancelledWords;
                    Repaint();
                    return;
                }
                Later(() =>
                {
                    LookAtResult();
                    if (version == resultVersion && CanExportFbx) SaveStaged(prepared, overwriteSource);
                    else Refuse("the result changed while the FBX was read", "[Collision] The result changed while its FBX was read; nothing was saved.");
                });
            });
            if (!Run(job)) Refuse("another operation is running", "[Collision] Another operation is running; nothing was saved.");
#else
            SaveStaged(prepared, overwriteSource);
#endif
        }

        void SaveStaged(List<PreparedCollisionSidecar> prepared, bool overwriteSource)
        {
            var staged = Stage(prepared);
            if (staged == null)
            {
                saving = false;
                return;
            }
            int version = resultVersion;
            // The save takes the staged sidecars over: they are destroyed when its last file is written.
            ctx.Assets.SaveCollisionEntries(ctx.MeshEntries, staged, overwriteSource, () => DestroyAll(staged.Values), _ => SaveEnded(version, prepared.Count));
        }

        // Counts the results the tab has held: a save prepared for one is not made of another.
        int resultVersion;

        /// <summary>
        /// The sidecars of the result, staged, in one call: the FBX read where it is called. For a caller with no
        /// job to run it in (a test, a batch); the tab's own save reads the files on a worker (<see cref="ExportFbx"/>).
        /// Caller owns the staged assets; preparation never persists an unconfirmed result.
        /// </summary>
        internal Dictionary<string, Uv2DataAsset> PrepareSidecars()
        {
            if (!TryStartSidecars(out var prepared)) return null;
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            foreach (var sidecar in prepared) ReadDocumentPaths(sidecar);
#endif
            return Stage(prepared);
        }

        // Main thread, after the files were read: each file's entries, then the sidecars staged. Null when a file refuses.
        Dictionary<string, Uv2DataAsset> Stage(List<PreparedCollisionSidecar> prepared)
        {
            foreach (var sidecar in prepared)
                if (!FinishSidecarFile(sidecar)) return null;
            var staged = new Dictionary<string, Uv2DataAsset>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var sidecar in prepared)
                {
                    var existing = SidecarStore.Load(sidecar.fbxPath);
                    var data = existing != null ? UnityEngine.Object.Instantiate(existing) : ScriptableObject.CreateInstance<Uv2DataAsset>();
                    staged.Add(sidecar.fbxPath, data);
                    UpdateCollisionEntries(data, sidecar);
                }
                return staged;
            }
            catch
            {
                foreach (var data in staged.Values) UnityEngine.Object.DestroyImmediate(data);
                throw;
            }
        }

        // Main thread, before the files are read: the result by file, each source by its path below the imported root.
        bool TryStartSidecars(out List<PreparedCollisionSidecar> prepared)
        {
            prepared = new List<PreparedCollisionSidecar>();
            if (ModelObject == null || (generatedMeshes.Count == 0 && !HasRemovals)) return false;
            if (!TryGroupCollisionSources(out var groups)) return false;
            // A file the result only takes something out of is saved with no result of its own.
            foreach (string fbx in RemovalFiles())
                if (!groups.ContainsKey(fbx)) groups[fbx] = (new List<GeneratedCollisionInfo>(), new List<Mesh>());
            foreach (var group in groups)
            {
                var sidecar = new PreparedCollisionSidecar
                {
                    fbxPath = group.Key, model = AssetDatabase.LoadAssetAtPath<GameObject>(group.Key),
                    results = group.Value.results, meshes = group.Value.meshes,
                };
                if (!TryPrepareSourcePaths(sidecar, sidecar.results, out sidecar.paths)) return false;
                prepared.Add(sidecar);
            }
            return prepared.Count > 0;
        }

        bool TryGroupCollisionSources(out Dictionary<string, (List<GeneratedCollisionInfo> results, List<Mesh> meshes)> groups)
        {
            groups = new Dictionary<string, (List<GeneratedCollisionInfo> results, List<Mesh> meshes)>(StringComparer.OrdinalIgnoreCase);
            int offset = 0;
            foreach (var result in lastResults)
            {
                string path = FileOf(result);
                if (path == null)
                {
                    Refuse($"the mesh '{result.meshName}' comes from no FBX file", "[Collision] Cannot identify source FBX for " + result.meshName + "; sidecars were not changed.");
                    return false;
                }
                if (!groups.TryGetValue(path, out var group))
                    groups[path] = group = (new List<GeneratedCollisionInfo>(), new List<Mesh>());
                group.results.Add(result);
                group.meshes.AddRange(generatedMeshes.Skip(offset).Take(result.hullCount));
                offset += result.hullCount;
            }
            return true;
        }

        // The FBX the source mesh of a result is in, or null.
        string FileOf(GeneratedCollisionInfo result)
        {
            var entry = ctx.MeshEntries.FirstOrDefault(e => e.include && e.lodIndex == ctx.SourceLodIndex &&
                (result.sourceTransform != null ? e.renderer?.transform == result.sourceTransform : e.fbxMesh?.name == result.meshName));
            return FileOf(entry);
        }

        static string FileOf(MeshEntry entry)
        {
            string path = entry?.fbxMesh != null ? AssetDatabase.GetAssetPath(entry.fbxMesh) : null;
            return SidecarStore.IsFbxPath(path) ? path : null;
        }

        sealed class PreparedCollisionSidecar
        {
            public string fbxPath;
            public GameObject model;
            // Sources the plan gives no collider of their own (None, joined into another part): their saved ones go.
            public readonly List<(string path, string meshName)> cleared = new List<(string path, string meshName)>();
            // Collision nodes made by hand that the result was made in place of, by their path below the imported root.
            public readonly List<string> handMade = new List<string>();
            public readonly List<CollisionMeshEntry> entries = new List<CollisionMeshEntry>();
            // While it is prepared: the file's results with their meshes, each source's path below the imported
            // root, and those paths as the FBX itself has them (read on a worker), or why the file refuses them.
            public List<GeneratedCollisionInfo> results;
            public List<Mesh> meshes;
            public Dictionary<Transform, string> paths;
            public readonly Dictionary<string, string> documentPaths = new Dictionary<string, string>(StringComparer.Ordinal);
            public string refusal;
        }

#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
        // How the FBX itself names each source node of the file. Plain strings and the FBX SDK's document, no Unity
        // object: safe on a worker. A file with no source to match (a save that only removes) is not read.
        static void ReadDocumentPaths(PreparedCollisionSidecar prepared)
        {
            var imported = prepared.paths.Values.Where(path => !string.IsNullOrEmpty(path)).Distinct().ToList();
            if (imported.Count == 0) return;
            try
            {
                using var document = FbxSourceDocument.Load(prepared.fbxPath);
                foreach (string path in imported)
                    prepared.documentPaths[path] = FbxStructureWrite.ImportedCollisionDocumentPath(document, path);
            }
            catch (FbxStructureRefusalException e) { prepared.refusal = e.Message; }
        }
#endif

        bool FinishSidecarFile(PreparedCollisionSidecar prepared)
        {
            if (prepared.refusal != null)
            {
                Refuse($"{System.IO.Path.GetFileName(prepared.fbxPath)} refused it: {prepared.refusal}", $"[Collision] {prepared.refusal}; sidecar was not changed.");
                return false;
            }
            int meshIndex = 0;
            foreach (var result in prepared.results)
            {
                string sourcePath = result.sourceTransform != null ? prepared.paths[result.sourceTransform] : null;
                string documentPath = !string.IsNullOrEmpty(sourcePath) && prepared.documentPaths.TryGetValue(sourcePath, out var path) ? path : null;
                prepared.entries.Add(CreateCollisionEntry(result, prepared.meshes, ref meshIndex, sourcePath, documentPath));
            }
            CollectCleared(prepared);
            CollectReplacedHandMade(prepared);
            return true;
        }

        bool TryPrepareSourcePaths(PreparedCollisionSidecar prepared, List<GeneratedCollisionInfo> results,
            out Dictionary<Transform, string> paths)
        {
            paths = new Dictionary<Transform, string>();
            var model = new ImportedModel(prepared.model, ctx.MeshEntries, new CollisionHierarchyAnalyzer.Paths());
            foreach (var result in results)
            {
                if (!TryResolveSidecarPath(model, prepared.fbxPath, result.sourceTransform, result.meshName, out var path))
                {
                    Refuse($"the mesh '{result.meshName}' was not found at its place in {System.IO.Path.GetFileName(prepared.fbxPath)}. Was the object renamed or moved under another one?",
                        $"[Collision] Cannot identify source instance '{result.meshName}' in the imported FBX; sidecar was not changed.");
                    return false;
                }
                if (result.sourceTransform != null) paths[result.sourceTransform] = path;
            }
            return SourcePathsAreUnique(results, paths);
        }

        bool SourcePathsAreUnique(List<GeneratedCollisionInfo> results, Dictionary<Transform, string> paths)
        {
            foreach (var result in results)
                if (result.sourceTransform != null && string.IsNullOrEmpty(paths[result.sourceTransform]) &&
                    results.Count(r => r.meshName == result.meshName) > 1)
                {
                    Refuse($"the model has '{result.meshName}' more than once, and which of them is which in the FBX cannot be told",
                        $"[Collision] Multiple scene instances of '{result.meshName}' have no unique FBX hierarchy identity; sidecar was not changed.");
                    return false;
                }
            return true;
        }

        CollisionMeshEntry CreateCollisionEntry(GeneratedCollisionInfo result, List<Mesh> meshes, ref int meshIndex,
            string sourcePath, string documentPath)
        {
            var positions = new List<Vector3>();
            var positionOffsets = new List<int>();
            var triangles = new List<int>();
            var triangleOffsets = new List<int>();
            // Preserve source-local coordinates and rebase each hull's indices.
            for (int h = 0; h < result.hullCount && meshIndex < meshes.Count; h++, meshIndex++)
            {
                var mesh = meshes[meshIndex];
                int offset = positions.Count;
                positionOffsets.Add(offset);
                triangleOffsets.Add(triangles.Count);
                positions.AddRange(mesh.vertices);
                var local = mesh.triangles;
                for (int t = 0; t < local.Length; t++) local[t] += offset;
                triangles.AddRange(local);
            }
            return new CollisionMeshEntry
            {
                meshGroupKey = CollisionHierarchyAnalyzer.InstanceKey(result.meshName, sourcePath),
                mode = (int)(result.kept ?? generatedMode),
                allPositions = positions.ToArray(), positionOffsets = positionOffsets.ToArray(),
                allTriangles = triangles.ToArray(), triangleOffsets = triangleOffsets.ToArray(),
                targetRatio = 0, targetError = simplifyMaxError,
                maxHulls = convexMaxHulls, resolution = convexResolution, maxVertsPerHull = convexMaxVertsPerHull,
                shapes = result.shapeReports?.ToArray(), sourceHierarchyPath = sourcePath,
                sourceDocumentHierarchyPath = documentPath, sourceMeshName = result.meshName,
                preferSimpleShapes = convexSimpleShapes, shapeFitError = convexShapeFit,
                projectionThicknessRatio = convexProjectionThickness
            };
        }

        void UpdateCollisionEntries(Uv2DataAsset data, PreparedCollisionSidecar prepared)
        {
            var obsoleteKeys = PruneMissingCollisionSources(data, prepared.model, prepared.fbxPath);
            // With no sidecar beside the file an earlier save's nodes are known by their names alone.
            var inFile = prepared.model != null ? FindExistingCollisionObjects(prepared.model.transform) : new List<GameObject>();
            foreach (var (path, meshName) in prepared.cleared)
            {
                RemoveCollisionEntries(data, path, meshName, obsoleteKeys);
                string key = CollisionHierarchyAnalyzer.InstanceKey(meshName, path);
                if (!string.IsNullOrEmpty(path) && inFile.Exists(node => MeshNaming.IsCollisionOf(node.name, key))) obsoleteKeys.Add(key);
            }
            foreach (var entry in prepared.entries) ReplaceCollisionEntry(data, entry, obsoleteKeys);
            // The first entry written takes the keys whose nodes leave the file. With no entry to take them (a save
            // that only removes) they go with the save itself, as the meshes made by hand do.
            var removals = new CollisionRemovals();
            foreach (string key in obsoleteKeys)
                if (!data.collisionEntries.Exists(entry => entry != null && entry.meshGroupKey == key)) removals.keys.Add(key);
            removals.handMade.AddRange(prepared.handMade);
            data.collisionRemovals = removals.Any ? removals : null;
            // The plan that made the parts goes with them: the tab reads it back for this model.
            string made = madePlan ?? madeWay;
            if (made != null) data.collisionPlan = JsonUtility.FromJson<CollisionPlan.Model>(made);
        }

        // The saved collision of a source that gets none now; its keys go to the next entry written, so the file's old nodes go too.
        static void RemoveCollisionEntries(Uv2DataAsset data, string sourcePath, string meshName, HashSet<string> obsoleteKeys)
        {
            string key = CollisionHierarchyAnalyzer.InstanceKey(meshName, sourcePath);
            for (int i = data.collisionEntries.Count - 1; i >= 0; i--)
            {
                var old = data.collisionEntries[i];
                if (old == null) continue;
                bool same = old.meshGroupKey == key ||
                    (!string.IsNullOrEmpty(sourcePath) ? old.sourceHierarchyPath == sourcePath : old.sourceMeshName == meshName) ||
                    (string.IsNullOrEmpty(old.sourceHierarchyPath) && old.meshGroupKey == meshName);
                if (!same) continue;
                CollectReplacedCollisionKeys(old, obsoleteKeys);
                data.collisionEntries.RemoveAt(i);
            }
        }

        static void ReplaceCollisionEntry(Uv2DataAsset data, CollisionMeshEntry entry, HashSet<string> obsoleteKeys)
        {
            string sourcePath = entry.sourceHierarchyPath;
            var replaced = data.collisionEntries.Where(c => c != null && (c.meshGroupKey == entry.meshGroupKey ||
                (!string.IsNullOrEmpty(sourcePath) && c.sourceHierarchyPath == sourcePath) ||
                (string.IsNullOrEmpty(sourcePath) && c.sourceMeshName == entry.sourceMeshName) ||
                (string.IsNullOrEmpty(c.sourceHierarchyPath) && c.meshGroupKey == entry.sourceMeshName))).ToList();
            foreach (var old in replaced)
            {
                CollectReplacedCollisionKeys(old, obsoleteKeys);
                data.collisionEntries.Remove(old);
            }
            obsoleteKeys.Remove(entry.meshGroupKey);
            entry.replacedMeshGroupKeys = obsoleteKeys.ToArray();
            obsoleteKeys.Clear();
            data.collisionEntries.Add(entry);
        }

        /// <summary>
        /// An imported model's renderers by the mesh each draws, for one look at it: read in one walk, the first time a source
        /// has no link to it. Never kept past that look, since the meshes the window shows change with the model; the paths
        /// are the look's too, those below the import and those below the model shown.
        /// </summary>
        sealed class ImportedModel
        {
            readonly GameObject root;
            readonly List<MeshEntry> entries;
            internal readonly CollisionHierarchyAnalyzer.Paths paths;
            Dictionary<string, List<Transform>> drawing;

            internal ImportedModel(GameObject root, List<MeshEntry> entries, CollisionHierarchyAnalyzer.Paths paths)
            {
                this.root = root;
                this.entries = entries;
                this.paths = paths;
            }

            internal bool Exists => root != null;

            /// <summary>Whether a renderer at that path below the root draws the mesh.</summary>
            internal bool Draws(string meshName, string path)
            {
                var node = paths.At(root.transform, path);
                return node != null && Drawing(meshName).Contains(node);
            }

            /// <summary>The nodes whose renderer draws the mesh.</summary>
            internal List<Transform> Drawing(string meshName)
            {
                if (drawing == null)
                {
                    drawing = new Dictionary<string, List<Transform>>(StringComparer.Ordinal);
                    var known = EntriesByRenderer(entries);
                    foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
                    {
                        string name = SourceMeshName(renderer, known);
                        if (name == null) continue;
                        if (!drawing.TryGetValue(name, out var nodes)) drawing[name] = nodes = new List<Transform>();
                        nodes.Add(renderer.transform);
                    }
                }
                return drawing.TryGetValue(meshName, out var its) ? its : new List<Transform>();
            }
        }

        bool TryResolveSidecarPath(ImportedModel model, string fbxPath, Transform source, string meshName, out string path)
        {
            path = null;
            if (!model.Exists) return false;
            var original = source != null ? PrefabUtility.GetCorrespondingObjectFromOriginalSource(source) : null;
            if (original != null && AssetDatabase.GetAssetPath(original) == fbxPath)
                path = model.paths.Of(original.root, original);
            else if (source != null)
            {
                var candidate = model.paths.Of(ModelObject.transform, source);
                if (model.Draws(meshName, candidate)) path = candidate;
            }
            if (!string.IsNullOrEmpty(path)) return true;
            // A manually assembled scene can use a unique mesh without sharing
            // the imported model's hierarchy. It retains legacy mesh-name lookup.
            return model.Drawing(meshName).Count == 1;
        }

        // Each renderer's entry, its first where it stands on several levels.
        static Dictionary<Renderer, MeshEntry> EntriesByRenderer(List<MeshEntry> entries)
        {
            var byRenderer = new Dictionary<Renderer, MeshEntry>();
            foreach (var entry in entries)
                if (entry.renderer != null) byRenderer.TryAdd(entry.renderer, entry);
            return byRenderer;
        }

        static string SourceMeshName(Renderer renderer, Dictionary<Renderer, MeshEntry> entries)
        {
            if (entries.TryGetValue(renderer, out var entry) && entry.fbxMesh != null) return entry.fbxMesh.name;
            var mesh = renderer is SkinnedMeshRenderer skinned ? skinned.sharedMesh : renderer.GetComponent<MeshFilter>()?.sharedMesh;
            return mesh != null ? mesh.name : null;
        }

        bool MatchesWholeModel(GameObject model, Dictionary<Renderer, MeshEntry> entries, CollisionHierarchyAnalyzer.Paths paths)
        {
            if (model == null) return false;
            var sources = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var renderer in model.GetComponentsInChildren<Renderer>(true))
                if (!MeshNaming.IsCollision(renderer.name))
                    sources[paths.Of(model.transform, renderer.transform)] = SourceMeshName(renderer, entries);
            int count = 0;
            foreach (var renderer in ModelObject.GetComponentsInChildren<Renderer>(true))
            {
                if (MeshNaming.IsCollision(renderer.name)) continue;
                string path = paths.Of(ModelObject.transform, renderer.transform);
                if (!sources.TryGetValue(path, out var name) || name != SourceMeshName(renderer, entries)) return false;
                count++;
            }
            return count == sources.Count;
        }

        HashSet<string> PruneMissingCollisionSources(Uv2DataAsset data, GameObject model, string fbxPath)
        {
            var root = ModelObject.transform;
            var importedRoot = PrefabUtility.GetCorrespondingObjectFromOriginalSource(root);
            var obsolete = new HashSet<string>(StringComparer.Ordinal);
            bool knownRoot = importedRoot != null && AssetDatabase.GetAssetPath(importedRoot) == fbxPath;
            // A partial manual hierarchy cannot own all the asset's sidecar entries.
            var entries = EntriesByRenderer(ctx.MeshEntries);
            var paths = new CollisionHierarchyAnalyzer.Paths();
            if (!knownRoot && !MatchesWholeModel(model, entries, paths)) return obsolete;
            string scope = knownRoot ? paths.Of(importedRoot.root, importedRoot) : ".";
            var livePaths = new HashSet<string>(StringComparer.Ordinal);
            var liveKeys = new List<string>();
            foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
            {
                if (MeshNaming.IsCollision(renderer.name)) continue;
                var node = renderer.transform;
                var original = PrefabUtility.GetCorrespondingObjectFromOriginalSource(node);
                string path = original != null ? paths.Of(original.root, original) : paths.Of(root, node);
                if (string.IsNullOrEmpty(path)) continue;
                livePaths.Add(path);
                liveKeys.Add(CollisionHierarchyAnalyzer.InstanceKey(SourceMeshName(renderer, entries), path));
            }
            for (int i = data.collisionEntries.Count - 1; i >= 0; i--)
            {
                var entry = data.collisionEntries[i];
                if (entry == null || string.IsNullOrEmpty(entry.sourceMeshName) || string.IsNullOrEmpty(entry.sourceHierarchyPath)) continue;
                bool inScope = scope == "." || entry.sourceHierarchyPath == scope || entry.sourceHierarchyPath.StartsWith(scope + "/", StringComparison.Ordinal);
                if (!inScope || livePaths.Contains(entry.sourceHierarchyPath)) continue;
                CollectReplacedCollisionKeys(entry, obsolete);
                data.collisionEntries.RemoveAt(i);
            }
            // A node Mesh Lab saved for an object the model no longer has, by its name alone where no sidecar knows it.
            // Only where the whole file is looked at: part of it says nothing of the rest.
            if (scope != "." || model == null) return obsolete;
            foreach (var node in FindExistingCollisionObjects(model.transform))
                if (CollisionHierarchyAnalyzer.InstanceMesh(node.name) != null && !liveKeys.Exists(key => MeshNaming.IsCollisionOf(node.name, key)))
                {
                    string key = MeshNaming.StripCollision(node.name);
                    if (!data.collisionEntries.Exists(entry => entry != null && entry.meshGroupKey == key)) obsolete.Add(key);
                }
            return obsolete;
        }

        static void CollectReplacedCollisionKeys(CollisionMeshEntry entry, HashSet<string> keys)
        {
            if (!string.IsNullOrEmpty(entry.meshGroupKey)) keys.Add(entry.meshGroupKey);
            if (entry.replacedMeshGroupKeys == null) return;
            foreach (string key in entry.replacedMeshGroupKeys)
                if (!string.IsNullOrEmpty(key)) keys.Add(key);
        }
    }
}
