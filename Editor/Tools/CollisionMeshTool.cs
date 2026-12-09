// CollisionMeshTool.cs — the Collision tab: collision meshes for the selected model.
// Three modes: Proxy (one mesh of the model's own parts, none of them cut: a box or a convex shape
// where one follows a part, the part's simplified surface where none does), Simplified (one non-convex
// MeshCollider that follows the whole surface) and Convex Decomposition (convex hulls by CoACD /
// V-HACD). Generation is a UiJob: the meshes are read in slices, the calculation runs on a worker,
// every mesh is made at the end, and the result replaces the last one only when the job is done.

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEditor;

namespace SashaRX.UnityMeshLab
{
    [MeshLabTool("collision_mesh", MeshLabLibraries.Collision, MeshLabLibraries.Assets)]
    internal sealed class CollisionMeshTool : MeshLabTab, IUvTool3D, IUvToolFbxExport
    {
        // Set when the tab is shown; tests set it directly.
        UvToolContext ctx;

        public override string ToolName => "Collision";
        public override string ToolId => "collision_mesh";
        public override int ToolOrder => 40;

        // ── Mode ──
        // The values of Simplified and ConvexDecomposition are the sidecar's (one mesh, hulls): never renumbered.
        // A proxy is kept as one mesh, one shape as a hull.
        enum CollisionMode { Simplified = 0, ConvexDecomposition = 1, Proxy = 2, Shape = 3 }
        CollisionMode mode = CollisionMode.Proxy;

        // The modes in the order shown.
        static readonly CollisionMode[] ModeOrder = { CollisionMode.Proxy, CollisionMode.Shape, CollisionMode.Simplified, CollisionMode.ConvexDecomposition };
        static readonly GUIContent[] ModeOptions =
        {
            new GUIContent("Proxy", "One collision mesh (_COL) of the model's own parts, none of them cut: a box or a convex shape where one follows a part, the part's simplified surface where none does, small and hidden parts left out. A non-convex MeshCollider, for an object that does not move: props, furniture, barriers, machines."),
            new GUIContent("One Shape", "One convex shape per source mesh (_COL_Hull0), nothing cut: its hull on a few corners, or a box, a capsule or a sphere around it. A convex collider, for an object that moves: a crate, a barrel, a chair, debris."),
            new GUIContent("Simplified", "One non-convex MeshCollider that follows the model's whole surface to a triangle budget: walls, floors, stairs, ground, a building's shell."),
            new GUIContent("Convex Decomp", "Convex hulls (_COL_Hull{N}) by CoACD or V-HACD, each a convex collider: for an object that moves and that one shape does not follow."),
        };

        // In the order of CollisionConvex.Want.
        static readonly string[] ShapeOptions = { "Hull", "Primitive (closest)", "Box", "Capsule", "Sphere" };

        static readonly GUIContent[] EngineOptions =
        {
            new GUIContent("CoACD", "Cuts the model by planes where it is concave: hulls follow the shape and keep its openings. A part still not closed after the open-mesh setting below (open edges, holes) is decomposed by V-HACD instead; the result says how many."),
            new GUIContent("V-HACD", "Voxelises the model and splits the voxels: takes any mesh, but small openings may be filled."),
        };

        static readonly GUIContent[] OpenMeshOptions =
        {
            new GUIContent("Close Holes", "A piece that is not closed (no underside, a hole) gets a flat cap on each hole first: the simplification works on a solid, CoACD takes it and the missing underside is not read as an opening. A sheet without thickness (a plane, a fence card) stays a sheet. A hole a flat cap cannot close leaves the piece open (V-HACD for hulls)."),
            new GUIContent("Remesh", "Close Holes, and a piece the caps cannot close is voxel-remeshed into a closed solid, on cells small enough to keep Keep Openings Wider Than open (hulls) and to stay within Max Error (simplified). Needing over 256 cells across, the piece stays open and the result says why. Slower."),
            new GUIContent("Leave Open", "A piece that is not closed is used as it is: simplified with its border kept, or given by CoACD to V-HACD."),
        };

        // ── Proxy settings: fractions of the model's bounds diagonal; Max Triangles 0 is no limit ──
        float proxyTolerance = CollisionProxy.Settings.Default.tolerance;
        float proxyMinDetail = CollisionProxy.Settings.Default.minDetail;
        int proxyMaxTriangles = CollisionProxy.Settings.Default.maxTriangles;
        int proxyMaxVertices = CollisionProxy.Settings.Default.maxVertices;

        // ── One shape settings: the shape asked for, the tolerance as a fraction of the mesh's bounds diagonal ──
        CollisionConvex.Want shapeWant = CollisionConvex.Settings.Default.want;
        float shapeTolerance = CollisionConvex.Settings.Default.tolerance;
        int shapeMaxVertices = CollisionConvex.Settings.Default.maxVertices;

        // ── Simplified settings ──
        // Fraction of the bounds diagonal, and the turn in degrees that makes a shape edge.
        int simplifyTriangles = CollisionSimplifier.DefaultTriangles;
        float simplifyMaxError = CollisionSimplifier.BudgetMaxError;
        readonly CollisionSimplifiedEstimate estimate = new CollisionSimplifiedEstimate();
        float simplifyFeatureAngle = CollisionSimplifier.DefaultFeatureAngle;

        // ── Convex decomposition settings: the Structural preset to start with ──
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
        readonly List<Vector3[]> previewVertices = new List<Vector3[]>();
        readonly List<int[]> previewEdges = new List<int[]>();
        bool previewSource;

        // The collision objects already under the model, read on an event, never while drawing.
        readonly List<(string name, string info)> existingObjects = new List<(string name, string info)>();
        bool existingStale = true;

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
        }

        // ── Lifecycle ──

        protected override void OnActivated()
        {
            ctx = Context;
            existingStale = true;
            EditorApplication.hierarchyChanged += MarkExistingStale;
            Updates(EstimateStep, true);
        }

        // The editor's update is static: the tab joins and leaves it here, never twice.
        static void Updates(EditorApplication.CallbackFunction step, bool on)
        {
            EditorApplication.update -= step;
            if (on) EditorApplication.update += step;
        }

        // Leaving the tab gives back the preview copies; the result stays for the FBX save, and a
        // generation in flight goes on.
        protected override void OnDeactivating()
        {
            EditorApplication.hierarchyChanged -= MarkExistingStale;
            Updates(EstimateStep, false);
            estimate.Stop();
            DestroyPreviewMeshes();
        }

        protected override void OnClosing()
        {
            EditorApplication.hierarchyChanged -= MarkExistingStale;
            Updates(EstimateStep, false);
            estimate.Stop();
            DestroyGeneratedMeshes();
        }

        // Another model: what was made for the old one goes, a generation for it too.
        public override void OnRefresh()
        {
            estimate.SetSources(null, Array.Empty<(Mesh, string)>());
            estimateSourceKey = null;
            refreshCount++;
            CancelJob();
            DestroyGeneratedMeshes();
            existingStale = true;
        }

        // The Simplified estimate follows the model and the settings while the tab shows Simplified and nothing runs.
        void EstimateStep()
        {
            if (!IsActive || mode != CollisionMode.Simplified || JobBlockedBy != null || ctx?.LodGroup == null) return;
            string key = EstimateSourceKey();
            if (key != estimateSourceKey)
            {
                estimateSourceKey = key;
                estimate.SetSources(key, SourceMeshes().ConvertAll(source => (source.mesh, source.meshName)));
            }
            if (estimate.Step(SimplifiedSettings())) Repaint();
        }

        string estimateSourceKey;

        // What the source meshes are: the model, its source LOD, and each entry's mesh and whether it is included,
        // so a refresh of the same model, an entry turned off in another tab or a mesh replaced reads them again.
        string EstimateSourceKey()
        {
            unchecked
            {
                int hash = ctx.LodGroup.GetInstanceID() * 31 + ctx.SourceLodIndex;
                if (ctx.MeshEntries != null)
                    foreach (var entry in ctx.MeshEntries)
                    {
                        var mesh = entry.originalMesh != null ? entry.originalMesh : entry.fbxMesh;
                        hash = hash * 31 + (mesh != null ? mesh.GetInstanceID() : 0);
                        hash = hash * 31 + (entry.include ? 1 : 0) + entry.lodIndex * 2;
                    }
                return hash.ToString(System.Globalization.CultureInfo.InvariantCulture) + "/" + refreshCount.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
        }

        // Each refresh (another model, an undo on this one) counts: the sources are read again.
        int refreshCount;

        void MarkExistingStale()
        {
            existingStale = true;
            Repaint();
        }

        void DestroyPreviewMeshes()
        {
            foreach (var m in previewMeshes)
                DestroyCachedMesh(m);
            previewMeshes.Clear();
            previewVertices.Clear();
            previewEdges.Clear();
        }

        void DestroyGeneratedMeshes()
        {
            DestroyPreviewMeshes();
            foreach (var m in generatedMeshes)
                DestroyCachedMesh(m);
            generatedMeshes.Clear();
            lastResults.Clear();
            lastReport.Clear();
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
            if (ctx == null || ctx.LodGroup == null)
            {
                UiEmptyState.Draw("No model selected",
                    "Select a LODGroup in the UV2 Transfer tab: the collision meshes are made for its source LOD.");
                return;
            }

            UiSection.Gap();
            DrawPresets();
            UiSection.Gap();
            mode = ModeOrder[UiActions.Segments(Array.IndexOf(ModeOrder, mode), ModeOptions)];
            UiSection.Gap();
            if (mode == CollisionMode.Proxy) DrawProxySettings();
            else if (mode == CollisionMode.Shape) DrawShapeSettings();
            else if (mode == CollisionMode.Simplified) DrawSimplifiedSettings();
            else DrawConvexSettings();

            UiSection.Gap();
            if (UiActions.Primary("Generate", GenerateTooltip, JobBlockedBy))
                Later(StartGenerate);

            if (lastReport.Count > 0)
            {
                UiSection.Gap();
                DrawResult();
            }

            UiSection.Gap();
            DrawExisting();

            if (mode == CollisionMode.ConvexDecomposition)
            {
                UiSection.Gap();
                DrawConvexTuning();
            }
        }

        static readonly GUIContent[] PresetOptions = Array.ConvertAll(CollisionPresets.All, p => new GUIContent(p.name, p.tooltip));

        void DrawPresets()
        {
            var method = mode == CollisionMode.Proxy ? CollisionPresets.Method.Proxy
                : mode == CollisionMode.Shape ? CollisionPresets.Method.Shape
                : mode == CollisionMode.Simplified ? CollisionPresets.Method.Simplified : CollisionPresets.Method.Convex;
            int current = CollisionPresets.Matching(method, ProxySettings(), SimplifiedSettings(), ShapeSettings());
            int pressed;
            using (new EditorGUILayout.HorizontalScope())
                pressed = UiActions.SegmentPressed(current, PresetOptions);
            if (pressed >= 0) ApplyPreset(CollisionPresets.All[pressed]);
        }

        void ApplyPreset(CollisionPresets.Preset preset)
        {
            if (preset.method == CollisionPresets.Method.Proxy)
            {
                mode = CollisionMode.Proxy;
                proxyTolerance = preset.proxy.tolerance;
                proxyMinDetail = preset.proxy.minDetail;
                proxyMaxTriangles = preset.proxy.maxTriangles;
                proxyMaxVertices = preset.proxy.maxVertices;
                return;
            }
            if (preset.method == CollisionPresets.Method.Shape)
            {
                mode = CollisionMode.Shape;
                shapeWant = preset.shape.want;
                shapeTolerance = preset.shape.tolerance;
                shapeMaxVertices = preset.shape.maxVertices;
                return;
            }
            mode = CollisionMode.Simplified;
            simplifyTriangles = preset.simplified.targetTriangles;
            simplifyMaxError = preset.simplified.maxError;
            simplifyFeatureAngle = preset.simplified.featureAngle;
        }

        CollisionProxy.Settings ProxySettings() =>
            new CollisionProxy.Settings { tolerance = proxyTolerance, maxTriangles = proxyMaxTriangles, minDetail = proxyMinDetail, maxVertices = proxyMaxVertices };

        CollisionConvex.Settings ShapeSettings() =>
            new CollisionConvex.Settings { want = shapeWant, tolerance = shapeTolerance, maxVertices = shapeMaxVertices };

        CollisionSimplifier.Settings SimplifiedSettings() =>
            new CollisionSimplifier.Settings { targetTriangles = simplifyTriangles, maxError = simplifyMaxError, featureAngle = simplifyFeatureAngle, openMeshes = openMeshes };

        string GenerateTooltip => mode == CollisionMode.Proxy
            ? "Make one collision mesh of its own parts per source mesh of the source LOD. Runs in the background; Cancel in the strip below."
            : mode == CollisionMode.Shape
            ? "Make one convex shape per source mesh of the source LOD. Runs in the background; Cancel in the strip below."
            : mode == CollisionMode.Simplified
            ? "Make one simplified collision mesh per source mesh of the source LOD. Runs in the background; Cancel in the strip below."
            : "Make convex hulls per source mesh of the source LOD. Each mesh is decomposed in turn; Cancel stops between two meshes.";

        bool ProxyTuningIsDefault =>
            proxyMaxTriangles == CollisionProxy.Settings.Default.maxTriangles && proxyMaxVertices == CollisionProxy.Settings.Default.maxVertices;

        void ResetProxyTuning()
        {
            proxyMaxTriangles = CollisionProxy.Settings.Default.maxTriangles;
            proxyMaxVertices = CollisionProxy.Settings.Default.maxVertices;
        }

        void DrawProxySettings() => UiSection.Draw("Proxy", () =>
        {
            proxyTolerance = UiFields.Slider("Tolerance (%)",
                "How far the collider may stand from the model, as a percentage of the model's size (its bounds diagonal: 2% is 4 cm on 2 m). It decides the triangles: smaller follows the model closer with more of them. A gap between parts narrower than twice the tolerance is closed, a wider one stays open.",
                proxyTolerance * 100f, .25f, 10f) / 100f;
            proxyMinDetail = UiFields.Slider("Ignore Parts Under (%)",
                "A separate part smaller than this percentage of the model's size is left out: a bolt, a handle, a wire. A larger part's shape may still cover it. 0 keeps every part.",
                proxyMinDetail * 100f, 0f, 25f) / 100f;
            if (UiSection.Tuning("Collision.ProxyTuning", ProxyTuningIsDefault, ResetProxyTuning))
            {
                proxyMaxTriangles = UiFields.IntSlider("Max Triangles",
                    "Most triangles per source mesh, 0 for no limit. Over it the tolerance is raised, up to 2.25×, and the result says how far; a model that still needs more keeps them, and the result says so.",
                    proxyMaxTriangles, 0, 4096);
                proxyMaxVertices = UiFields.IntSlider("Corners per Hull",
                    "Most corners of a part made a convex shape that is not a box. A round part gets more faces with more corners; a box always has 8.",
                    proxyMaxVertices, 6, 64);
            }
        }, "The model's own parts, none of them cut: boxes, convex shapes and simplified surfaces in one mesh.");

        bool ShapeTuningIsDefault => shapeMaxVertices == CollisionConvex.Settings.Default.maxVertices;

        void ResetShapeTuning() => shapeMaxVertices = CollisionConvex.Settings.Default.maxVertices;

        void DrawShapeSettings() => UiSection.Draw("One Shape", () =>
        {
            shapeWant = (CollisionConvex.Want)UiFields.Popup("Shape",
                "Hull: the mesh's convex hull on a few corners, a box where a box follows it. Primitive: the closest of a box, a capsule and a sphere (a box unless a round shape is clearly closer). Box, Capsule, Sphere: that one. Every shape holds the whole mesh; a box and a capsule lie along the mesh's own axes unless a turned one is far smaller.",
                (int)shapeWant, ShapeOptions);
            shapeTolerance = UiFields.Slider("Tolerance (%)",
                "As a percentage of the mesh's size (its bounds diagonal: 2% is 4 cm on 2 m). A hull keeps as few corners as leave the others within half of it, and becomes a box where a box stands no farther than it from the mesh.",
                shapeTolerance * 100f, .25f, 10f) / 100f;
            if (UiSection.Tuning("Collision.ShapeTuning", ShapeTuningIsDefault, ResetShapeTuning))
                shapeMaxVertices = UiFields.IntSlider("Corners per Hull",
                    "Most corners of a hull. Fewer: cheaper and rougher; the hull still holds the whole mesh.",
                    shapeMaxVertices, 6, 64);
        }, "One convex shape around each mesh, nothing cut: a hull, a box, a capsule or a sphere.");

        void DrawSimplifiedSettings() => UiSection.Draw("Simplified", () =>
        {
            simplifyTriangles = UiFields.IntSlider("Triangles per Mesh",
                "How many triangles each collision mesh should have. The simplification stops there, or earlier where it would stand farther from the model than Max Error (Fine-tuning): the line below says what the settings make, before Generate.",
                simplifyTriangles, 16, 4096);
            DrawEstimate();
            if (UiSection.Tuning("Collision.SimplifiedTuning", SimplifiedTuningIsDefault, ResetSimplifiedTuning))
            {
                simplifyMaxError = UiFields.Slider("Max Error (%)",
                    "The farthest the collider may stand from the model, as a percentage of its bounds diagonal (1% is 2 cm on a 2 m block). It stops the simplification before the triangle budget where the shape needs more triangles.",
                    simplifyMaxError * 100f, 0.05f, 5f) / 100f;
                simplifyFeatureAngle = UiFields.Slider("Shape Edge Angle",
                    "Degrees. Where neighbouring faces turn by more, the edge is a shape edge (outline, kink, cut-out contour) the simplification keeps; open edges always stay. Smaller: more edges kept, more triangles for the same error.",
                    simplifyFeatureAngle, 5f, 90f);
                openMeshes = (CollisionMeshBuilder.OpenMeshes)UiActions.Segments((int)openMeshes, OpenMeshOptions);
            }
        }, "One non-convex MeshCollider of about the triangles asked for, its shape edges kept.");

        bool SimplifiedTuningIsDefault =>
            Mathf.Approximately(simplifyMaxError, CollisionSimplifier.BudgetMaxError) &&
            Mathf.Approximately(simplifyFeatureAngle, CollisionSimplifier.DefaultFeatureAngle) &&
            openMeshes == CollisionMeshBuilder.OpenMeshes.CloseHoles;

        void ResetSimplifiedTuning()
        {
            simplifyMaxError = CollisionSimplifier.BudgetMaxError;
            simplifyFeatureAngle = CollisionSimplifier.DefaultFeatureAngle;
            openMeshes = CollisionMeshBuilder.OpenMeshes.CloseHoles;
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

        void DrawConvexSettings() => UiSection.Draw("Convex hulls", () =>
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                if (UiActions.Button("Detailed", "Whole-mesh decomposition with the original V-HACD settings: 16 hulls of up to 64 vertices."))
                    ApplyConvexPreset(CollisionMeshBuilder.ConvexDecompSettings.Default);
                if (UiActions.Button("Coarse Parts", "Group nearby similarly oriented pieces, close small gaps and keep independent structures apart: 8 hulls of up to 16 vertices."))
                    ApplyConvexPreset(CollisionMeshBuilder.ConvexDecompSettings.CoarseParts);
                if (UiActions.Button("Structural", "Coarse Parts that keeps a fitted box or an extruded profile as the final shape where it fits, and decomposes in 3D only the rest."))
                    ApplyConvexPreset(CollisionMeshBuilder.ConvexDecompSettings.Structural);
            }
            convexMaxHulls = UiFields.IntSlider("Max Hulls",
                "Most hulls per source mesh, shared between its part groups. Fewer hulls than groups: the nearest groups share a hull. More hulls keep more detail and cost more at run time.",
                convexMaxHulls, 1, 64);
            convexEngine = (CollisionMeshBuilder.ConvexEngine)UiActions.Segments((int)convexEngine, EngineOptions);
            openMeshes = (CollisionMeshBuilder.OpenMeshes)UiActions.Segments((int)openMeshes, OpenMeshOptions);
            convexMaxClosedGap = Mathf.Max(0, UiFields.Float("Keep Openings Wider Than",
                "Model units (metres for a model at scale). A doorway, a window or a cavity wider than this is not closed by a box, a profile, an element's replacement or a hull: hulls that bridge it are split further. With too few Max Hulls the result says which opening stays closed. 0 turns the limit off.",
                convexMaxClosedGap));
            convexSimpleShapes = UiFields.Check("Prefer Simple Shapes",
                "Fit a box or an extruded profile to a part group before decomposing it. Prepare's Colliders step makes a box along its node's axes a BoxCollider.",
                convexSimpleShapes);
            convexGroupParts = UiFields.Check("Group Nearby Parts",
                "Decompose groups of nearby, similarly oriented pieces on their own, sharing Max Hulls between them. Off: the whole mesh in one decomposition.",
                convexGroupParts);
            bool available = ElementPreparationAvailable();
            if (!available) convexPrepareElements = false;
            using (new EditorGUI.DisabledScope(!available))
                convexPrepareElements = UiFields.Check("Prepare Elements",
                    available
                        ? "Fit boxes to dense elements and remesh the others before decomposing. Open surfaces may be closed."
                        : "Turn on the Remesh and Simplification modules in Project Settings to prepare elements.",
                    convexPrepareElements);
        }, "Convex colliders, also for dynamic and kinematic objects.");

        void DrawConvexTuning()
        {
            if (!UiSection.Tuning("Collision.Tuning", TuningIsDefault, ResetTuning)) return;
            UiSection.Draw(null, () =>
            {
                if (convexSimpleShapes)
                {
                    convexShapeFit = UiFields.Slider("Shape Fit (%)", "How far a box or a profile may stand from its group, relative to the group's oriented bounds diagonal. Larger: more groups take a simple shape.", convexShapeFit * 100, .01f, 10) / 100;
                    convexProjectionThickness = UiFields.Slider("Profile Thickness (%)", "Thickest group, relative to its smaller extent in the plane, that is extruded as a profile.", convexProjectionThickness * 100, 1, 100) / 100;
                }
                if (convexGroupParts)
                {
                    convexPartGap = UiFields.Slider("Part Gap (%)", "Join disconnected pieces nearer than this percentage of the bounds diagonal. 0 keeps every piece apart.", convexPartGap * 100f, 0f, 10f) / 100f;
                    convexPartAngle = UiFields.Slider("Part Angle", "Largest angle between the principal planes of pieces that join. Larger: structures join across corners.", convexPartAngle, 0f, 90f);
                }
                if (convexPrepareElements)
                {
                    convexBoxFill = UiFields.Slider("Box Fill (%)", "Least share of its oriented box an element fills to be replaced by that box. Open or invalid volumes never take a box.", convexBoxFill * 100, 50, 100) / 100;
                    convexElementFit = UiFields.Slider("Element Fit (%)", "How far a prepared element may stand from the source, relative to its bounds diagonal.", convexElementFit * 100, .01f, 10) / 100;
                    convexElementResolution = UiFields.IntSlider("Element Voxels", "Voxels across an element when it is remeshed. More: finer, slower.", convexElementResolution, 16, 256);
                    convexElementTriangles = UiFields.IntSlider("Element Tris", "Triangles an element is decimated to before decomposition; not the hull's budget.", convexElementTriangles, 12, 4096);
                }
                if (convexEngine == CollisionMeshBuilder.ConvexEngine.CoACD)
                    convexConcavity = UiFields.Slider("Concavity", "CoACD: the deepest concavity a hull may still cover, relative to the part's size. Smaller: more hulls that follow the shape more closely. The V-HACD settings below take the parts that are not closed.", convexConcavity, CollisionCoacd.MinConcavity, .5f);
                convexVolumeError = UiFields.Slider("Volume Error (%)", "Allowed difference between a hull and the voxels it covers, relative to their volume. Larger: splitting stops earlier and more detail is closed.", convexVolumeError, .1f, 100f);
                convexResolution = Mathf.Clamp(UiFields.Int("Resolution", "Voxels of the whole decomposition (10,000-1,000,000). More: more precise, slower.", convexResolution), 10000, 1000000);
                convexMaxVertsPerHull = UiFields.IntSlider("Max Verts/Hull", "Unity allows a convex collider 255 triangles; 128 vertices keep a closed hull within it (2V - 4).", convexMaxVertsPerHull, 8, CollisionMeshBuilder.MaxConvexVertices);
                convexFillMode = UiFields.Popup("Fill Mode", "Inside and outside. Flood Fill: closed meshes. Surface Only: hollow, for thin shells. Raycast Fill: meshes with holes.", convexFillMode, FillModeNames);
                convexMaxRecursionDepth = UiFields.IntSlider("Max Recursion", "Depth of recursive splitting, at most 10 to bound memory and time. Deeper: finer, slower.", convexMaxRecursionDepth, 1, CollisionMeshBuilder.MaxConvexRecursionDepth);
                convexMinEdgeLength = UiFields.IntSlider("Min Edge Length", "Stop splitting a patch whose voxel edge is shorter. Smaller: more detail.", convexMinEdgeLength, 1, 8);
                convexShrinkWrap = UiFields.Check("Shrink Wrap", "Move the hulls' voxel corners back onto the model's surface for a tighter fit.", convexShrinkWrap);
                convexFindBestPlane = UiFields.Check("Find Best Plane", "Search for the best split plane instead of the axis-aligned ones. Slower, sometimes better.", convexFindBestPlane);
            });
        }

        static readonly string[] FillModeNames = { "Flood Fill", "Surface Only", "Raycast Fill" };

        static readonly CollisionMeshBuilder.ConvexDecompSettings TuningDefaults = CollisionMeshBuilder.ConvexDecompSettings.Structural;

        bool TuningIsDefault =>
            Same(convexShapeFit, TuningDefaults.shapeFitError) && Same(convexProjectionThickness, TuningDefaults.projectionThicknessRatio) &&
            Same(convexPartGap, TuningDefaults.partMergeDistance) && Same(convexPartAngle, TuningDefaults.partMergeAngle) &&
            Same(convexBoxFill, TuningDefaults.boxFillThreshold) && Same(convexElementFit, TuningDefaults.elementFitError) &&
            convexElementResolution == TuningDefaults.elementRemeshResolution && convexElementTriangles == TuningDefaults.elementTargetTriangles &&
            Same(convexConcavity, TuningDefaults.concavity) &&
            Same(convexVolumeError, TuningDefaults.minVolumePerHull) && convexResolution == TuningDefaults.resolution &&
            convexMaxVertsPerHull == TuningDefaults.maxVertsPerHull && convexFillMode == TuningDefaults.fillMode &&
            convexMaxRecursionDepth == TuningDefaults.maxRecursionDepth && convexMinEdgeLength == TuningDefaults.minEdgeLength &&
            convexShrinkWrap == TuningDefaults.shrinkWrap && convexFindBestPlane == TuningDefaults.findBestPlane;

        static bool Same(float a, float b) => Mathf.Approximately(a, b);

        void ResetTuning()
        {
            var d = TuningDefaults;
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

        void DrawResult() => UiSection.Draw("Result", () =>
        {
            foreach (var node in lastReport) DrawReportNode(node);
            if (lastResults.Any(r => r.elementReports != null && r.elementReports.Count > 0 || r.shapeReports != null)
                && UiSection.Fold("Collision.Details", "Shape analysis", false, "boxes, profiles, hulls per group"))
                DrawDetails();
            using (new EditorGUILayout.HorizontalScope())
            {
                if (UiActions.Button("Copy Report", "Copy the result of every source node as text."))
                    EditorGUIUtility.systemCopyBuffer = CollisionReport.Text(lastReport);
                if (UiActions.Button("Clear Result", "Drop the generated meshes. The scene and the FBX are not touched.", UiRole.Danger))
                {
                    DestroyGeneratedMeshes();
                    SceneView.RepaintAll();
                    Repaint();
                }
            }
            UiStatus.Note("Save into the FBX with the footer below: Overwrite FBX or Export New FBX.");
        });

        static UiState ReportState(CollisionReport.Node node)
        {
            if (CollisionReport.Failed(node)) return UiState.Error;
            return CollisionReport.HasWarning(node) ? UiState.Warning : UiState.Ok;
        }

        static void DrawReportNode(CollisionReport.Node node)
        {
            UiStatus.Line(ReportState(node), CollisionReport.Headline(node), node.mesh);
            foreach (var line in CollisionReport.Remarks(node)) UiStatus.Note(line);
        }

        void DrawDetails()
        {
            foreach (var r in lastResults)
            {
                GUILayout.Label(r.hierarchyPath ?? r.meshName, EditorStyles.miniBoldLabel);
                if (r.shapeReports != null)
                    foreach (var shape in r.shapeReports)
                    {
                        string fit = shape.sampledError >= 0 ? $"{shape.sampledError:P1}" : "n/a";
                        GUILayout.Label(new GUIContent($"  G{shape.groupIndex}: {shape.kind}, fit {fit}", shape.detail), EditorStyles.miniLabel);
                    }
                if (r.elementReports == null) continue;
                foreach (var element in r.elementReports)
                {
                    string fill = element.boxFill >= 0 ? $"{element.boxFill:P0}" : "open/invalid";
                    GUILayout.Label(new GUIContent(
                        $"  G{element.groupIndex} E{element.elementIndex}: fill {fill}, {element.preparation}, {element.sourceTriangles} -> {element.preparedTriangles} tris",
                        $"Principal size: {element.principalSize}. Sampled fit error: {element.sampledError:P2}. {element.detail}"), EditorStyles.miniLabel);
                }
            }
        }

        void DrawExisting()
        {
            if (existingStale) ReadExisting();
            if (existingObjects.Count == 0) return;
            if (UiSection.Fold("Collision.Existing", "In the scene", false, $"{existingObjects.Count} collision objects"))
                foreach (var (name, info) in existingObjects)
                    GUILayout.Label($"  {name} ({info})", EditorStyles.miniLabel);
            string blocked = EditorUtility.IsPersistent(ctx.LodGroup.gameObject) ? "The model is an asset, not a scene object" : null;
            if (UiActions.Button("Remove from Scene", "Delete the collision objects under the model, with Undo.", UiRole.Danger, blocked))
                Later(RemoveFromScene);
        }

        // Read once after the hierarchy changed (an event), not on every repaint.
        void ReadExisting()
        {
            existingStale = false;
            existingObjects.Clear();
            if (ctx?.LodGroup == null) return;
            foreach (var go in FindExistingCollisionObjects(ctx.LodGroup.transform))
            {
                existingObjects.Add((go.name, ExistingInfo(go)));
            }
        }

        static string ExistingInfo(GameObject go)
        {
            var mc = go.GetComponent<MeshCollider>();
            if (mc != null && mc.sharedMesh != null)
                return $"{TriangleCount(mc.sharedMesh)} tris, convex={mc.convex}";
            return go.GetComponent<BoxCollider>() != null ? "BoxCollider" : "container";
        }

        // Counted from the submesh index counts: no copy of the triangle array.
        static long TriangleCount(Mesh mesh)
        {
            long indices = 0;
            for (int s = 0; s < mesh.subMeshCount; s++) indices += mesh.GetIndexCount(s);
            return indices / 3;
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
            convexPrepareElements = settings.prepareElements && ElementPreparationAvailable();
            convexBoxFill = settings.boxFillThreshold;
            convexElementFit = settings.elementFitError;
            convexElementResolution = settings.elementRemeshResolution;
            convexElementTriangles = settings.elementTargetTriangles;
            convexSimpleShapes = settings.preferSimpleShapes;
            convexShapeFit = settings.shapeFitError;
            convexProjectionThickness = settings.projectionThicknessRatio;
        }

        /// <summary>A source mesh of the source LOD as the job reads it.</summary>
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
            internal CollisionProxy.Result proxy;
            internal CollisionConvex.Result shape;
            internal CollisionReport.Node node;
            // Convex and Proxy: the hulls as one mesh or the proxy, for the fit.
            internal Vector3[] madePositions;
            internal int[] madeIndices;
        }

        void StartGenerate()
        {
            var job = GenerateJob();
            if (job != null) Run(job);
        }

        /// <summary>
        /// The generation as a job over the source LOD's meshes, or null with nothing to generate.
        /// The meshes it makes become the result only when it is done; cancelled or failed, they
        /// are destroyed and the last result stays.
        /// </summary>
        internal UiJob GenerateJob()
        {
            if (ctx?.LodGroup == null) return null;
            var sources = SourceMeshes();
            if (sources.Count == 0)
            {
                UvtLog.Warn("No source meshes found for collision generation.");
                return null;
            }

            var made = new List<Mesh>();
            var infos = new List<GeneratedCollisionInfo>();
            var startedMode = mode;
            // The result is kept as one mesh per source or as hulls: a proxy is one mesh, one shape a hull.
            var keptAs = startedMode == CollisionMode.Proxy ? CollisionMode.Simplified
                : startedMode == CollisionMode.Shape ? CollisionMode.ConvexDecomposition : startedMode;
            var job = new UiJob("Generate collision");
            if (startedMode == CollisionMode.Proxy)
            {
                var settings = ProxySettings();
                job.InSlices("Reading meshes", () => ReadSources(sources))
                   // A mesh's joins and surfaces can take seconds with nothing to report between them: no stall limit.
                   .OnWorker("Building the proxy", worker => ProxyAll(sources, settings, worker), stallSeconds: 0)
                   .InSlices("Making meshes", () => MakeProxy(sources, settings, made, infos))
                   .OnWorker("Measuring the fit", worker => MeasureHulls(sources, CollisionMeshBuilder.OpenMeshes.CloseHoles, worker), stallSeconds: 0);
            }
            else if (startedMode == CollisionMode.Shape)
            {
                var settings = ShapeSettings();
                job.InSlices("Reading meshes", () => ReadSources(sources))
                   // A shape is fitted in one call with nothing to report within it: no stall limit.
                   .OnWorker("Fitting the shapes", worker => ShapeAll(sources, settings, worker), stallSeconds: 0)
                   .InSlices("Making meshes", () => MakeShapes(sources, made, infos));
            }
            else if (startedMode == CollisionMode.Simplified)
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
            job.Then((outcome, error) => Finish(outcome, error, keptAs, made, infos, sources));
            return job;
        }

        /// <summary>The source LOD's meshes, one source each, as Generate and the estimate take them.</summary>
        List<Source> SourceMeshes()
        {
            var sources = new List<Source>();
            if (ctx?.LodGroup == null) return sources;
            foreach (var source in CollisionHierarchyAnalyzer.Analyze(ctx.LodGroup.transform, ctx.MeshEntries, ctx.SourceLodIndex))
            {
                var mesh = source.entry.originalMesh ?? source.entry.fbxMesh;
                if (mesh == null) continue;
                // Working geometry may carry _wc; persistence keeps the imported source's name.
                string meshName = source.entry.fbxMesh != null ? source.entry.fbxMesh.name : mesh.name;
                sources.Add(new Source { entry = source.entry, mesh = mesh, path = source.path, meshName = meshName,
                    node = new CollisionReport.Node { path = source.path, mesh = meshName } });
            }
            return sources;
        }

        static IEnumerator<float> ReadSources(List<Source> sources)
        {
            for (int i = 0; i < sources.Count; i++)
            {
                var source = sources[i];
                Mesh readable = null;
                bool isCopy = false;
                try
                {
                    source.sourceName = source.mesh.name;
                    readable = MeshAccess.Readable(source.mesh, out isCopy);
                    if (!CollisionMeshBuilder.ValidateSource(readable, out source.error)) continue;
                    CollisionMeshBuilder.ExtractMeshData(readable, out source.positions, out source.indices);
                }
                finally { if (isCopy && readable != null) UnityEngine.Object.DestroyImmediate(readable); }
                yield return (i + 1f) / sources.Count;
            }
        }

        // Worker: plain arrays only. A source is one piece of work; cancel is looked at between them.
        static void SimplifyAll(List<Source> sources, CollisionSimplifier.Settings settings, UiJobWorker worker)
        {
            for (int i = 0; i < sources.Count; i++)
            {
                worker.ThrowIfCancelled();
                var source = sources[i];
                worker.Report((float)i / sources.Count, source.meshName);
                if (source.error != null || source.positions == null) continue;
                var result = CollisionSimplifier.Simplify(source.positions, source.indices, settings);
                source.simplified = result;
                source.node.requestedError = settings.maxError * CollisionSimplifier.Diagonal(source.positions);
                ReportRepair(source.node, result.repair);
                // Measured against what was simplified: a cap over a missing underside is surface, not error.
                if (result.ok)
                    source.node.fit = CollisionFit.Measure(result.repairedPositions, result.repairedIndices, result.positions, result.indices, worker.Token);
            }
            worker.Report(1f);
        }

        static IEnumerator<float> MakeSimplified(List<Source> sources, List<Mesh> made, List<GeneratedCollisionInfo> infos)
        {
            for (int i = 0; i < sources.Count; i++)
            {
                var source = sources[i];
                var result = source.simplified;
                string error = source.error ?? result.error;
                var node = source.node;
                node.sourceTriangles = result.sourceTriangles;
                if (error != null || !result.ok)
                {
                    node.built = CollisionReport.Built.Failed;
                    node.error = error ?? "No result";
                    UvtLog.Warn($"Simplified collision failed for {source.mesh.name}: {node.error}");
                }
                else
                {
                    node.built = CollisionReport.Built.Simplified;
                    node.resultTriangles = result.indices.Length / 3;
                    made.Add(CollisionMeshBuilder.CreateMesh(source.mesh.name + "_collision", result.positions, result.indices));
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

        // Worker: plain arrays only. A source is one piece of work; its build looks at the cancel between its steps.
        static void ProxyAll(List<Source> sources, CollisionProxy.Settings settings, UiJobWorker worker)
        {
            for (int i = 0; i < sources.Count; i++)
            {
                worker.ThrowIfCancelled();
                var source = sources[i];
                int index = i;
                worker.Report((float)i / sources.Count, source.meshName);
                if (source.error != null || source.positions == null) continue;
                source.proxy = CollisionProxy.Build(source.positions, source.indices, settings, worker.Token,
                    done => worker.Report((index + done) / sources.Count, source.meshName));
                if (!source.proxy.ok) continue;
                source.madePositions = source.proxy.positions;
                source.madeIndices = source.proxy.indices;
            }
            worker.Report(1f);
        }

        // Main thread: each source's proxy as one mesh, its lines in the log and the report.
        static IEnumerator<float> MakeProxy(List<Source> sources, CollisionProxy.Settings settings,
            List<Mesh> made, List<GeneratedCollisionInfo> infos)
        {
            for (int i = 0; i < sources.Count; i++)
            {
                var source = sources[i];
                var result = source.proxy;
                var node = source.node;
                node.sourceTriangles = source.indices != null ? source.indices.Length / 3 : 0;
                string error = source.error ?? (result == null ? "The proxy was not built" : result.error);
                if (error != null || !result.ok)
                {
                    node.built = CollisionReport.Built.Failed;
                    node.error = error ?? "No result";
                    UvtLog.Warn($"Collision proxy failed for {source.mesh.name}: {node.error}");
                }
                else
                {
                    node.built = CollisionReport.Built.Proxy;
                    node.boxes = result.boxes;
                    node.hulls = result.hulls;
                    node.surfaces = result.surfaces;
                    node.leftOutParts = result.leftOut;
                    node.hiddenParts = result.absorbed;
                    node.tolerance = result.tolerance;
                    node.raisedTo = result.raisedTo;
                    // The tolerance in model units is the setting times the model's size.
                    node.ignoredUnder = result.tolerance / settings.tolerance * settings.minDetail;
                    node.triangleLimit = settings.maxTriangles;
                    node.overLimit = result.overLimit;
                    node.resultTriangles = result.triangles;
                    made.Add(CollisionMeshBuilder.CreateMesh(source.mesh.name + "_collision", result.positions, result.indices));
                    UvtLog.Info($"Collision proxy for {source.path ?? source.mesh.name}: {result.boxes} boxes, {result.hulls} hulls, {result.surfaces} surfaces " +
                                $"from {result.elements} elements; {result.absorbed} inside another, {result.leftOut} small parts left out.");
                    infos.Add(new GeneratedCollisionInfo
                    {
                        meshName = source.meshName,
                        sourceTriCount = node.sourceTriangles,
                        resultTriCount = result.triangles,
                        hullCount = 1,
                        hierarchyPath = source.path,
                        sourceTransform = source.entry.renderer != null ? source.entry.renderer.transform : null
                    });
                }
                yield return (i + 1f) / sources.Count;
            }
        }

        // Worker: plain arrays only. A source is one piece of work; its build looks at the cancel between its steps.
        static void ShapeAll(List<Source> sources, CollisionConvex.Settings settings, UiJobWorker worker)
        {
            for (int i = 0; i < sources.Count; i++)
            {
                worker.ThrowIfCancelled();
                var source = sources[i];
                worker.Report((float)i / sources.Count, source.meshName);
                if (source.error != null || source.positions == null) continue;
                source.shape = CollisionConvex.Build(source.positions, source.indices, settings, worker.Token);
            }
            worker.Report(1f);
        }

        // Main thread: each source's shape as one hull mesh, its lines in the log and the report.
        static IEnumerator<float> MakeShapes(List<Source> sources, List<Mesh> made, List<GeneratedCollisionInfo> infos)
        {
            for (int i = 0; i < sources.Count; i++)
            {
                var source = sources[i];
                var result = source.shape;
                var node = source.node;
                node.sourceTriangles = source.indices != null ? source.indices.Length / 3 : 0;
                string error = source.error ?? (result == null ? "The shape was not fitted" : result.error);
                if (error != null || !result.ok)
                {
                    node.built = CollisionReport.Built.Failed;
                    node.error = error ?? "No result";
                    UvtLog.Warn($"Collision shape failed for {source.mesh.name}: {node.error}");
                }
                else
                {
                    node.built = CollisionReport.Built.Shape;
                    node.shape = result.kind.ToString().ToLowerInvariant();
                    node.corners = result.positions.Length;
                    node.air = result.air;
                    node.size = result.diagonal;
                    node.resultTriangles = result.triangles;
                    made.Add(CollisionMeshBuilder.CreateMesh(source.mesh.name + "_collision", result.positions, result.indices));
                    UvtLog.Info($"Collision shape for {source.path ?? source.mesh.name}: {CollisionReport.Shape(node)}, up to {result.air:0.####} units from the model.");
                    infos.Add(new GeneratedCollisionInfo
                    {
                        meshName = source.meshName,
                        sourceTriCount = node.sourceTriangles,
                        resultTriCount = result.triangles,
                        hullCount = 1,
                        hierarchyPath = source.path,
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

        // One source mesh a step on the main thread: the decomposition makes Unity meshes.
        // CoACD and V-HACD are not known to run twice at once: a decomposition left behind by a cancel holds this until it
        // ends, and the next job's waits for it on its worker.
        static readonly object DecomposeGate = new object();

        // Worker: plain arrays only. A source is one piece of work; cancel is looked at between them.
        static void DecomposeAll(List<Source> sources, CollisionMeshBuilder.ConvexDecompSettings settings, UiJobWorker worker)
        {
            for (int i = 0; i < sources.Count; i++)
            {
                worker.ThrowIfCancelled();
                var source = sources[i];
                worker.Report((float)i / sources.Count, source.meshName);
                if (source.error != null || source.positions == null) continue;
                bool taken = false;
                try
                {
                    // The wait for a run left behind stops at a cancel, and a run cancelled meanwhile does not start.
                    while (!(taken = System.Threading.Monitor.TryEnter(DecomposeGate, 100))) worker.ThrowIfCancelled();
                    worker.ThrowIfCancelled();
                    source.convex = CollisionMeshBuilder.Decompose(source.sourceName, source.positions, source.indices, settings);
                }
                finally { if (taken) System.Threading.Monitor.Exit(DecomposeGate); }
            }
            worker.Report(1f);
        }

        // Main thread: each source's hulls as meshes, its lines in the log and the report.
        static IEnumerator<float> MakeConvex(List<Source> sources, List<Mesh> made, List<GeneratedCollisionInfo> infos)
        {
            for (int i = 0; i < sources.Count; i++)
            {
                var source = sources[i];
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
                    UvtLog.Warn($"Convex decomposition failed for {source.mesh.name}: {result.error}");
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
            var positions = new List<Vector3>();
            var indices = new List<int>();
            foreach (var hull in result.hulls)
            {
                int offset = positions.Count;
                positions.AddRange(hull.vertices);
                foreach (int index in hull.triangles) indices.Add(index + offset);
            }
            node.resultTriangles = indices.Count / 3;
            source.madePositions = positions.ToArray();
            source.madeIndices = indices.ToArray();
        }

        // Worker: the hulls against the model they were made from.
        // Closed holes are surface, not error: the hulls are measured against the model with its flat holes
        // capped (a remeshed piece against the model itself, so the remesh's own error shows).
        static void MeasureHulls(List<Source> sources, CollisionMeshBuilder.OpenMeshes openMeshes, UiJobWorker worker)
        {
            for (int i = 0; i < sources.Count; i++)
            {
                worker.ThrowIfCancelled();
                var source = sources[i];
                worker.Report((float)i / sources.Count, source.meshName);
                if (source.madeIndices == null || source.positions == null) continue;
                Vector3[] model = source.positions;
                int[] faces = source.indices;
                if (openMeshes != CollisionMeshBuilder.OpenMeshes.Leave)
                {
                    var capped = CollisionOpenRepair.Repair(model, faces, CollisionMeshBuilder.OpenMeshes.CloseHoles, 0);
                    if (capped.pieces.capped > 0) { model = capped.positions; faces = capped.indices; }
                }
                source.node.fit = CollisionFit.Measure(model, faces, source.madePositions, source.madeIndices, worker.Token);
            }
            worker.Report(1f);
        }

        static void LogConvex(Source source, CollisionMeshBuilder.ConvexDecompResult result)
        {
            string name = source.path ?? source.mesh.name;
            if (result.elementReports != null && result.elementReports.Count > 0)
                UvtLog.Info($"Collision elements for {source.mesh.name}: {ElementSummary(result.elementReports)}");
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
            if (lastResults.Count > 0)
                UvtLog.Info($"Collision generation complete: {lastResults.Count} source mesh(es), {generatedMeshes.Count} collider mesh(es), {lastResults.Sum(r => r.resultTriCount):N0} triangles.");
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
            $"{reports.Count} elements: {reports.Count(e => e.preparation == CollisionMeshBuilder.ElementPreparation.Box)} box, " +
            $"{reports.Count(e => e.preparation == CollisionMeshBuilder.ElementPreparation.RemeshDecimate)} remesh, " +
            $"{reports.Count(e => e.preparation == CollisionMeshBuilder.ElementPreparation.Decimate)} decimate, " +
            $"{reports.Count(e => e.preparation == CollisionMeshBuilder.ElementPreparation.Source)} original; " +
            $"{reports.Sum(e => e.sourceTriangles):N0} -> {reports.Sum(e => e.preparedTriangles):N0} input tris";

        static string ShapeSummary(List<CollisionMeshBuilder.ShapeReport> reports) =>
            $"{reports.Count(s => s.kind == CollisionMeshBuilder.ShapeKind.Box)} boxes, " +
            $"{reports.Count(s => s.kind == CollisionMeshBuilder.ShapeKind.Projected)} projected profiles, " +
            $"{reports.Count(s => s.kind == CollisionMeshBuilder.ShapeKind.ConvexMesh)} 3D hulls";

        Matrix4x4 SourceMatrix(GeneratedCollisionInfo result) => result.sourceTransform != null
            ? result.sourceTransform.localToWorldMatrix : ctx.LodGroup.transform.localToWorldMatrix;

        Matrix4x4 PreviewMatrix(GeneratedCollisionInfo result) => ctx.PreviewMatrix(result.sourceTransform);

        // ── Sidecar persistence ──

        public bool CanExportFbx => ctx?.LodGroup != null && !Busy && !UvProgress.IsActive && generatedMeshes.Count > 0
            && lastResults.Count > 0 && generatedMeshes.All(mesh => mesh != null)
            && lastResults.Sum(result => result.hullCount) == generatedMeshes.Count;
        public void ExportFbx(bool overwriteSource)
        {
            if (!CanExportFbx) return;
            var staged = PrepareSidecars();
            if (staged == null) return;
            // The save takes the staged sidecars over: they are destroyed when its last file is written.
            ctx.Assets.SaveCollisionEntries(ctx.MeshEntries, staged, overwriteSource,
                () => { foreach (var data in staged.Values.Where(d => d != null)) UnityEngine.Object.DestroyImmediate(data); });
        }

        // Caller owns the staged assets; preparation never persists an unconfirmed result.
        internal Dictionary<string, Uv2DataAsset> PrepareSidecars()
        {
            if (!TryPrepareSidecars(out var prepared)) return null;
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

        bool TryPrepareSidecars(out List<PreparedCollisionSidecar> prepared)
        {
            prepared = new List<PreparedCollisionSidecar>();
            if (ctx.LodGroup == null || generatedMeshes.Count == 0) return false;
            if (!TryGroupCollisionSources(out var groups)) return false;
            foreach (var group in groups)
            {
                if (!TryPrepareSidecarFile(group.Key, group.Value.results, group.Value.meshes, out var sidecar)) return false;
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
                var entry = ctx.MeshEntries.FirstOrDefault(e => e.include && e.lodIndex == ctx.SourceLodIndex &&
                    (result.sourceTransform != null ? e.renderer?.transform == result.sourceTransform : e.fbxMesh?.name == result.meshName));
                string path = entry?.fbxMesh != null ? AssetDatabase.GetAssetPath(entry.fbxMesh) : null;
                if (!SidecarStore.IsFbxPath(path))
                {
                    UvtLog.Warn("[Collision] Cannot identify source FBX for " + result.meshName + "; sidecars were not changed.");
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

        sealed class PreparedCollisionSidecar
        {
            public string fbxPath;
            public GameObject model;
            public readonly List<CollisionMeshEntry> entries = new List<CollisionMeshEntry>();
        }

        bool TryPrepareSidecarFile(string fbxPath, List<GeneratedCollisionInfo> results, List<Mesh> meshes,
            out PreparedCollisionSidecar prepared)
        {
            prepared = new PreparedCollisionSidecar { fbxPath = fbxPath, model = AssetDatabase.LoadAssetAtPath<GameObject>(fbxPath) };
            if (!TryPrepareSourcePaths(prepared, results, out var paths)) return false;
            var documentPaths = new Dictionary<Transform, string>();
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            using var document = FbxSourceDocument.Load(fbxPath);
            if (!TryPrepareDocumentPaths(document, results, paths, documentPaths)) return false;
#endif
            int meshIndex = 0;
            foreach (var result in results)
            {
                string sourcePath = result.sourceTransform != null ? paths[result.sourceTransform] : null;
                string documentPath = result.sourceTransform != null && documentPaths.TryGetValue(result.sourceTransform, out var path) ? path : null;
                prepared.entries.Add(CreateCollisionEntry(result, meshes, ref meshIndex, sourcePath, documentPath));
            }
            return true;
        }

        bool TryPrepareSourcePaths(PreparedCollisionSidecar prepared, List<GeneratedCollisionInfo> results,
            out Dictionary<Transform, string> paths)
        {
            paths = new Dictionary<Transform, string>();
            foreach (var result in results)
            {
                if (!TryResolveSidecarPath(prepared.model, prepared.fbxPath, result.sourceTransform, result.meshName, out var path))
                {
                    UvtLog.Warn($"[Collision] Cannot identify source instance '{result.meshName}' in the imported FBX; sidecar was not changed.");
                    return false;
                }
                if (result.sourceTransform != null) paths[result.sourceTransform] = path;
            }
            return SourcePathsAreUnique(results, paths);
        }

        static bool SourcePathsAreUnique(List<GeneratedCollisionInfo> results, Dictionary<Transform, string> paths)
        {
            foreach (var result in results)
                if (result.sourceTransform != null && string.IsNullOrEmpty(paths[result.sourceTransform]) &&
                    results.Count(r => r.meshName == result.meshName) > 1)
                {
                    UvtLog.Warn($"[Collision] Multiple scene instances of '{result.meshName}' have no unique FBX hierarchy identity; sidecar was not changed.");
                    return false;
                }
            return true;
        }

#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
        static bool TryPrepareDocumentPaths(FbxSourceDocument document, List<GeneratedCollisionInfo> results,
            Dictionary<Transform, string> paths, Dictionary<Transform, string> documentPaths)
        {
            foreach (var source in results.Select(result => result.sourceTransform).Where(source => source != null))
            {
                try { documentPaths[source] = FbxStructureWrite.ImportedCollisionDocumentPath(document, paths[source]); }
                catch (FbxStructureRefusalException e)
                {
                    UvtLog.Warn($"[Collision] {e.Message}; sidecar was not changed.");
                    return false;
                }
            }
            return true;
        }
#endif

        CollisionMeshEntry CreateCollisionEntry(GeneratedCollisionInfo result, List<Mesh> meshes, ref int meshIndex,
            string sourcePath, string documentPath)
        {
            var srcEntry = ctx.MeshEntries.FirstOrDefault(e => e.lodIndex == ctx.SourceLodIndex && e.include &&
                (result.sourceTransform == null || e.renderer?.transform == result.sourceTransform) &&
                (e.fbxMesh != null ? e.fbxMesh.name : e.originalMesh?.name) == result.meshName);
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
                mode = (int)generatedMode,
                sourceFingerprint = srcEntry?.fbxMesh != null ? MeshFingerprint.Compute(srcEntry.fbxMesh) : null,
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
            foreach (var entry in prepared.entries) ReplaceCollisionEntry(data, entry, obsoleteKeys);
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

        bool TryResolveSidecarPath(GameObject model, string fbxPath, Transform source, string meshName, out string path)
        {
            path = null;
            if (model == null) return false;
            var original = source != null ? PrefabUtility.GetCorrespondingObjectFromOriginalSource(source) : null;
            if (original != null && AssetDatabase.GetAssetPath(original) == fbxPath)
                path = CollisionHierarchyAnalyzer.RelativePath(original.root, original);
            else if (source != null)
            {
                var candidate = CollisionHierarchyAnalyzer.RelativePath(ctx.LodGroup.transform, source);
                foreach (var renderer in model.GetComponentsInChildren<Renderer>(true))
                    if (SourceMeshName(renderer) == meshName && CollisionHierarchyAnalyzer.RelativePath(model.transform, renderer.transform) == candidate)
                    { path = candidate; break; }
            }
            if (!string.IsNullOrEmpty(path)) return true;
            // A manually assembled scene can use a unique mesh without sharing
            // the imported model's hierarchy. It retains legacy mesh-name lookup.
            int matches = 0;
            foreach (var renderer in model.GetComponentsInChildren<Renderer>(true))
                if (SourceMeshName(renderer) == meshName) matches++;
            return matches == 1;
        }

        string SourceMeshName(Renderer renderer)
        {
            var entry = ctx.MeshEntries.FirstOrDefault(e => e.renderer == renderer);
            if (entry?.fbxMesh != null) return entry.fbxMesh.name;
            var mesh = renderer is SkinnedMeshRenderer skinned ? skinned.sharedMesh : renderer.GetComponent<MeshFilter>()?.sharedMesh;
            return mesh != null ? mesh.name : null;
        }

        bool MatchesWholeModel(GameObject model)
        {
            if (model == null) return false;
            var sources = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var renderer in model.GetComponentsInChildren<Renderer>(true))
                if (!MeshNaming.IsCollision(renderer.name))
                    sources[CollisionHierarchyAnalyzer.RelativePath(model.transform, renderer.transform)] = SourceMeshName(renderer);
            int count = 0;
            foreach (var renderer in ctx.LodGroup.GetComponentsInChildren<Renderer>(true))
            {
                if (MeshNaming.IsCollision(renderer.name)) continue;
                string path = CollisionHierarchyAnalyzer.RelativePath(ctx.LodGroup.transform, renderer.transform);
                if (!sources.TryGetValue(path, out var name) || name != SourceMeshName(renderer)) return false;
                count++;
            }
            return count == sources.Count;
        }

        HashSet<string> PruneMissingCollisionSources(Uv2DataAsset data, GameObject model, string fbxPath)
        {
            var root = ctx.LodGroup.transform;
            var importedRoot = PrefabUtility.GetCorrespondingObjectFromOriginalSource(root);
            var obsolete = new HashSet<string>(StringComparer.Ordinal);
            bool knownRoot = importedRoot != null && AssetDatabase.GetAssetPath(importedRoot) == fbxPath;
            // A partial manual hierarchy cannot own all the asset's sidecar entries.
            if (!knownRoot && !MatchesWholeModel(model)) return obsolete;
            string scope = knownRoot ? CollisionHierarchyAnalyzer.RelativePath(importedRoot.root, importedRoot) : ".";
            var livePaths = new HashSet<string>(StringComparer.Ordinal);
            foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
            {
                if (MeshNaming.IsCollision(renderer.name)) continue;
                var node = renderer.transform;
                var original = PrefabUtility.GetCorrespondingObjectFromOriginalSource(node);
                string path = original != null ? CollisionHierarchyAnalyzer.RelativePath(original.root, original)
                    : CollisionHierarchyAnalyzer.RelativePath(root, node);
                if (!string.IsNullOrEmpty(path)) livePaths.Add(path);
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
            return obsolete;
        }

        static void CollectReplacedCollisionKeys(CollisionMeshEntry entry, HashSet<string> keys)
        {
            if (!string.IsNullOrEmpty(entry.meshGroupKey)) keys.Add(entry.meshGroupKey);
            if (entry.replacedMeshGroupKeys == null) return;
            foreach (string key in entry.replacedMeshGroupKeys)
                if (!string.IsNullOrEmpty(key)) keys.Add(key);
        }

        /// <summary>
        /// The saved collision meshes for FBX export, one list per entry (meshName,
        /// meshes, isConvex). Forwards to <see cref="SidecarStore.CollisionMeshes"/>; the
        /// caller owns and destroys the meshes.
        /// </summary>
        public static List<(string meshName, List<Mesh> meshes, bool isConvex)> GetCollisionMeshesFromSidecar(string fbxPath)
            => SidecarStore.CollisionMeshes(fbxPath);

        void RemoveFromScene()
        {
            if (ctx.LodGroup == null) return;
            if (EditorUtility.IsPersistent(ctx.LodGroup.gameObject)) return;

            var existing = FindExistingCollisionObjects(ctx.LodGroup.transform);
            if (existing.Count == 0)
            {
                UvtLog.Info("No collision objects found to remove.");
                return;
            }

            Undo.IncrementCurrentGroup();
            int undoGroup = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("Remove Collision Meshes");
            try
            {
                foreach (var go in existing)
                    Undo.DestroyObjectImmediate(go);
            }
            finally { Undo.CollapseUndoOperations(undoGroup); }

            existingStale = true;
            UvtLog.Info($"Removed {existing.Count} collision object(s).");
        }

        static List<GameObject> FindExistingCollisionObjects(Transform root)
        {
            var result = new List<GameObject>();
            var pending = new Stack<Transform>();
            pending.Push(root);
            while (pending.Count > 0)
            {
                var parent = pending.Pop();
                for (int i = 0; i < parent.childCount; i++)
                {
                    var child = parent.GetChild(i);
                    if (MeshNaming.IsCollision(child.name))
                        result.Add(child.gameObject);
                    else pending.Push(child);
                }
            }
            return result;
        }

        // ── Scene view: wireframe preview ──

        void EnsurePreviewMeshes()
        {
            if (previewMeshes.Count == generatedMeshes.Count) return;
            foreach (var mesh in generatedMeshes)
            {
                var copy = UnityEngine.Object.Instantiate(mesh);
                copy.hideFlags = HideFlags.HideAndDontSave;
                copy.RecalculateNormals();
                previewMeshes.Add(copy);
                previewVertices.Add(mesh.vertices);
                previewEdges.Add(MeshViewport3D.EdgeIndices(mesh).ToArray());
            }
        }

        public bool Get3DContent(List<MeshViewport3D.Item> items)
        {
            if (ctx?.LodGroup == null || generatedMeshes.Count == 0) return false;
            EnsurePreviewMeshes();
            if (previewSource)
            {
                foreach (var entry in ctx.MeshEntries)
                    if (entry.include && entry.lodIndex == ctx.SourceLodIndex)
                        items.Add(new MeshViewport3D.Item(entry.originalMesh ?? entry.fbxMesh,
                            ctx.PreviewMatrix(entry.renderer ? entry.renderer.transform : null),
                            entry.renderer != null ? entry.renderer.sharedMaterials : null));
            }
            else
            {
                int i = 0;
                foreach (var result in lastResults)
                    for (int h = 0; h < result.hullCount; ++h, ++i)
                        items.Add(new MeshViewport3D.Item(previewMeshes[i], PreviewMatrix(result)));
            }
            return true;
        }

        public void OnDraw3D(MeshViewport3D view)
        {
            if (ctx?.LodGroup == null) return;
            int i = 0;
            foreach (var result in lastResults)
                for (int h = 0; h < result.hullCount; ++h, ++i)
                    view.DrawWire(generatedMeshes[i], PreviewMatrix(result), UvCanvasView.pal[i % UvCanvasView.pal.Length]);
        }

        public override void OnSceneGUI(SceneView sv)
        {
            if (ctx?.LodGroup == null || generatedMeshes.Count == 0 || Event.current.type != EventType.Repaint) return;
            EnsurePreviewMeshes();
            int i = 0;
            foreach (var result in lastResults)
                for (int h = 0; h < result.hullCount; ++h, ++i)
                    using (new Handles.DrawingScope(UvCanvasView.pal[i % UvCanvasView.pal.Length], SourceMatrix(result)))
                        Handles.DrawLines(previewVertices[i], previewEdges[i]);
        }

        // ── Toolbar ──

        public override void OnDrawToolbarExtra()
        {
            previewSource = GUILayout.Toggle(previewSource, new GUIContent("Source + collision wire",
                "Show the source surface with collision edges, or the generated collision surface and edges."), EditorStyles.toolbarButton);
        }
    }
}
