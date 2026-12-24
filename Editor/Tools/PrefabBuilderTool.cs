// PrefabBuilderTool.cs — the LOD Setup tab: the levels of a model's LODGroup put in order by hand
// (their distances, which object stands in which level, the objects' names), its collider on the
// root, the checks before a save, and the model drawn in the Scene view with a channel, its edges
// or its mesh problems. The tab was Prefab Builder: its id, its keys and its classes keep the name.

using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEditor;
using UnityEditor.SceneManagement;
using Object = UnityEngine.Object;

namespace SashaRX.UnityMeshLab
{
    [MeshLabTool("prefab_builder", MeshLabLibraries.Simplification, MeshLabLibraries.Hierarchy, MeshLabLibraries.Assets, MeshLabLibraries.Collision)]
    public partial class PrefabBuilderTool : IUvTool, IUvTool3D, IUvToolFbxExport, IUvToolAssetLifecycle, IUvToolBusy, IUvToolSave, IUvToolPreviewLod, IUvToolOwnWork
    {
        UvToolContext ctx;
        System.Action requestRepaint;

        // ── Identity ──
        public string ToolName  => "LOD Setup";
        public string ToolId    => "prefab_builder";
        public int    ToolOrder => 44;
        public System.Action RequestRepaint { set => requestRepaint = value; }

        // ── Preview ──
        enum PreviewMode
        {
            None,
            VertexColors,
            Normals,
            Tangents,
            UV0, UV1, UV2, UV3,
            EdgeWireframe,
            ProblemAreas
        }

        PreviewMode previewMode = PreviewMode.None;
        // What Show on Model showed when it was taken off, until a mode is chosen again (Off too): a remake shows it again.
        PreviewMode takenOff = PreviewMode.None;
        PrefabBuilderPreview preview;

        // ── Hierarchy editing state ──
        // Names typed and not applied yet, by instance ID: kept while another object is looked at or another tab is open,
        // until Apply Names or Discard.
        readonly Dictionary<int, string> pendingNames = new Dictionary<int, string>();
        // Of those, how many stand in the hierarchy drawn now.
        int pendingShown;

        // ── Checks before a save, and the remake of a level ──
        float buildPixelError = LodPipelineOps.CoreOptions.Default.pixelError;
        // The level whose Remake settings are open; -1: none.
        int remakeLevel = -1;
        List<BuildValidator.Issue> buildIssues;
        // Whether buildIssues tells about the mesh faults too: a save checks without them.
        bool faultsChecked;

        // ── Lifecycle ──

        // The context's meshes as they were when the tab was left: the hub tells a tab behind another nothing of a change.
        int? leftAtVersion;

        public void OnActivate(UvToolContext ctx, UvCanvasView canvas)
        {
            // Checks that ran while another tab was shown are of the model still shown and stay.
            bool changed = leftAtVersion.HasValue && (this.ctx != ctx || leftAtVersion != ctx?.PreviewCacheVersion);
            leftAtVersion = null;
            this.ctx = ctx;
            if (preview == null) preview = new PrefabBuilderPreview { TakenOff = PreviewTakenOff, Analysed = PreviewAnalysed };
            if (changed) OnRefresh();
        }

        public void OnDeactivate()
        {
            preview?.Dispose();
            preview = null;
            previewMode = PreviewMode.None;
            leftAtVersion = ctx?.PreviewCacheVersion;
        }

        public void OnRefresh()
        {
            preview?.Restore();
            previewMode = PreviewMode.None;
            buildIssues = null;
            faultsChecked = false;
            remakeLevel = -1;
        }

        // ── UI: Sidebar ──

        public void OnDrawSidebar()
        {
            if (ctx == null || ctx.LodGroup == null)
            {
                DrawWithoutLodGroup();
                return;
            }

            DrawScenePreview();
            DrawLodManagementSection();
            DrawHierarchySection();
            DrawCollisionSection();
            DrawMeshInfo();
            DrawBuildPipelineSection();
        }

        // What the Scene view shows on the model, and under it what that preview found.
        void DrawScenePreview()
        {
            DrawPreviewModeToolbar();
            if (preview.Analysing) UiStatus.Line(UiState.Running, PreviewWorkWords + "…", "The model shows them when every mesh is done. Off, or Cancel at the bottom of the window, stops it.");
            if (preview.EdgeReports != null) DrawEdgeReportSection();
            if (preview.Problems != null) DrawProblemSummarySection();
            DrawEdgeLegend();
        }

        // ═══════════════════════════════════════════════════════════
        // Preview mode toolbar
        // ═══════════════════════════════════════════════════════════

        static readonly (string label, PreviewMode mode)[] PreviewModes =
        {
            ("Off", PreviewMode.None), ("Vertex Colors", PreviewMode.VertexColors), ("Normals", PreviewMode.Normals),
            ("Tangents", PreviewMode.Tangents), ("UV0", PreviewMode.UV0), ("UV1", PreviewMode.UV1), ("UV2", PreviewMode.UV2),
            ("UV3", PreviewMode.UV3), ("Edges", PreviewMode.EdgeWireframe), ("Problems", PreviewMode.ProblemAreas),
        };
        static readonly string[] PreviewLabels = System.Array.ConvertAll(PreviewModes, m => m.label);

        // One row: what the scene shows on the model's renderers.
        void DrawPreviewModeToolbar()
        {
            int current = System.Array.FindIndex(PreviewModes, m => m.mode == previewMode);
            int chosen = UiFields.Popup("Show on Model", "What the Scene view shows on the model: a channel of its meshes as colours, their edges or their problems. " +
                "The edges are those of the level chosen over the canvas (LOD0, LOD1). Off puts the materials back.",
                Mathf.Max(0, current), PreviewLabels);
            if (chosen != current && chosen >= 0) SetPreview(PreviewModes[chosen].mode);
        }

        void SetPreview(PreviewMode mode)
        {
            preview.Restore();
            previewMode = mode;
            takenOff = PreviewMode.None;
            if (mode != PreviewMode.None) ActivateCurrentPreview();
            SceneView.RepaintAll();
            requestRepaint?.Invoke();
        }

        // An Undo, a save or a preview of the canvas put the model's own meshes back: Show on Model says Off again.
        void PreviewTakenOff()
        {
            takenOff = previewMode;
            previewMode = PreviewMode.None;
            requestRepaint?.Invoke();
        }

        // More of the meshes are looked at, or all of them and the model shows what was found.
        void PreviewAnalysed()
        {
            SceneView.RepaintAll();
            requestRepaint?.Invoke();
        }

        // The search for edges or problems goes on behind the tab's other work: its row, with a Cancel, is in the strip at the
        // bottom of the window.
        string PreviewWorkWords => previewMode == PreviewMode.EdgeWireframe ? "Looking for edges" : "Looking for problems";
        bool IUvToolOwnWork.OwnWorkInFlight => preview != null && preview.Analysing;
        float IUvToolOwnWork.OwnWorkFraction => preview != null ? preview.AnalysisProgress : -1f;
        string IUvToolOwnWork.OwnWorkPhase => PreviewWorkWords;
        bool IUvToolOwnWork.OwnWorkStopping => false;
        void IUvToolOwnWork.StopOwnWork()
        {
            if (preview != null) SetPreview(PreviewMode.None);
        }

        // The model read again after the tab changed it. What Show on Model put on it comes off first, so that the meshes read
        // are the model's own and no coloured copies, and is put on what was read.
        void ReadAgain(System.Action read)
        {
            var shown = previewMode;
            if (shown != PreviewMode.None) SetPreview(PreviewMode.None);
            read();
            if (shown != PreviewMode.None) SetPreview(shown);
        }

        // A fold of the tab, kept per project; the summary shows on the closed header.
        static bool Section(string key, string title, bool openByDefault, string summary = null) =>
            UiSection.Fold("PrefabBuilder." + key, title, openByDefault, summary);

        void ActivateCurrentPreview()
        {
            switch (previewMode)
            {
                case PreviewMode.VertexColors:
                    preview.ActivateVertexColorPreview(ctx);
                    break;
                case PreviewMode.Normals:
                    preview.ActivateNormalsPreview(ctx);
                    break;
                case PreviewMode.Tangents:
                    preview.ActivateTangentsPreview(ctx);
                    break;
                case PreviewMode.UV0: case PreviewMode.UV1:
                case PreviewMode.UV2: case PreviewMode.UV3:
                    int channel = previewMode - PreviewMode.UV0;
                    preview.ActivateUvPreview(ctx, channel);
                    break;
                case PreviewMode.EdgeWireframe:
                    preview.StartEdges(ctx);
                    break;
                case PreviewMode.ProblemAreas:
                    preview.StartProblems(ctx, MaxFaceArea, MaxEdgeLength);
                    break;
            }
        }

        // ═══════════════════════════════════════════════════════════
        // Hierarchy section with inline name editing
        // ═══════════════════════════════════════════════════════════

        void DrawHierarchySection()
        {
            if (!Section("Hierarchy", "Hierarchy", true)) return;

            Transform root = ctx.LodGroup.transform;
            pendingShown = 0;

            var colSet = new HashSet<GameObject>(MeshHygieneUtility.FindCollisionObjects(root));

            // Root name (no indent)
            DrawEditableName(root.gameObject, "Root", 0);

            // Draw hierarchy respecting group containers
            var drawn = new HashSet<GameObject>();
            foreach (Transform child in root)
            {
                if (child == null) continue;
                if (colSet.Contains(child.gameObject)) continue;

                var childMf = child.GetComponent<MeshFilter>();
                bool isContainer = childMf == null && child.childCount > 0;

                if (isContainer)
                {
                    // Group container node
                    DrawEditableName(child.gameObject, "Group", 1);
                    drawn.Add(child.gameObject);

                    // Children inside container
                    foreach (Transform gc in child)
                    {
                        if (gc == null) continue;
                        var gcMf = gc.GetComponent<MeshFilter>();
                        Mesh gcMesh = gcMf != null ? gcMf.sharedMesh : null;
                        if (gcMesh == null) continue;

                        DrawEditableName(gc.gameObject, SizeWords(gc.name, gcMesh), 2);
                        drawn.Add(gc.gameObject);
                    }
                }
                else if (childMf != null && childMf.sharedMesh != null)
                {
                    // Direct mesh child (no container)
                    DrawEditableName(child.gameObject, SizeWords(child.name, childMf.sharedMesh), 1);
                    drawn.Add(child.gameObject);
                }
            }

            // Collision objects
            foreach (var colGo in colSet)
            {
                if (colGo == null) continue;
                var mf = colGo.GetComponent<MeshFilter>();
                Mesh mesh = mf != null ? mf.sharedMesh : null;
                DrawEditableName(colGo, mesh != null ? $"Collision, {UiNumber.Count(MeshHygieneUtility.GetTriangleCount(mesh))} tris" : "Collision", 1);
            }

            UiSection.Gap();
            var target = UiEditTarget.Operation(ctx.EditTarget, StructureOperation);
            string kept = ctx.ModelKeptBy;
            using (new EditorGUILayout.HorizontalScope())
            {
                if (UiActions.Button($"Apply Names ({pendingShown})", "Rename the objects whose names were typed above. " + UiEditTarget.UndoWords(target),
                        UiRole.Apply, pendingShown > 0 ? kept : "Type a name above first."))
                    ApplyPendingNames(root);
                if (UiActions.Button("Discard Names", "Put the names the objects have now back into the fields above. No object changes.", UiRole.Neutral,
                        pendingShown > 0 ? null : "No name was typed above."))
                    DiscardPendingNames(root);
            }
            if (pendingShown > 0)
                UiStatus.Line(UiState.Stale, $"{pendingShown} name{(pendingShown == 1 ? "" : "s")} typed, not applied yet.",
                    "The typed names stay here while you look at another object. Apply Names renames the objects.");

            // Apart from the names: it changes meshes and levels, and only on the object in the scene.
            UiSection.Gap();
            UiEditTarget.Operation(ctx.EditTarget, NormalizeOperation);
            if (UiActions.Button("Normalize", NormalizeTooltip, UiRole.Apply, NormalizeBlockedBy(root) ?? kept))
                NormalizeHierarchy();

            // Warnings
            if (MeshHygieneUtility.HasLodOrColSuffix(root.name))
                UiStatus.Line(UiState.Warning, "The root's name ends as a LOD or a collision object's does.", "The root names the whole model. Normalize takes the ending off.");

            var rootMf = root.GetComponent<MeshFilter>();
            if (rootMf != null && rootMf.sharedMesh != null)
                UiStatus.Line(UiState.Warning, "The root has a mesh of its own: it should be an empty object.", "Normalize moves the mesh to a child named _LOD0.");

            // Scale warnings
            if (root.localScale != Vector3.one)
                UiStatus.Line(UiState.Warning, $"The root's scale is {root.localScale}: it should be (1, 1, 1).", "Normalize puts it into the meshes.");
            foreach (Transform child in root)
            {
                if (child.localScale != Vector3.one)
                {
                    UiStatus.Line(UiState.Warning, $"{child.name}: its scale is {child.localScale}, not (1, 1, 1).", "Normalize puts it into the mesh.");
                    break; // show only first to avoid spam
                }
            }
        }

        // "LOD1, 1,234 tris": the level an object's name says, and its mesh's size.
        static string SizeWords(string name, Mesh mesh)
        {
            int level = MeshNaming.LodIndex(name);
            return (level >= 0 ? $"LOD{level}, " : "") + $"{UiNumber.Count(MeshHygieneUtility.GetTriangleCount(mesh))} tris";
        }

        // The name fields have no words of their own on screen: the guide knows them by these.
        const string NameLabel = "Name";
        const string NameTip = "The name of this object. Type a new one: Apply Names below renames the object. The ending _LOD and a number says which level a mesh is, _COL that it is for collision.";

        void DrawEditableName(GameObject go, string suffix, int indent)
        {
            if (go == null) return;
            int id = go.GetInstanceID();

            // Get current editing value or actual name
            if (!pendingNames.TryGetValue(id, out string editName))
                editName = go.name;
            else if (editName == go.name)
                pendingNames.Remove(id); // renamed to it meanwhile, by Apply Names or in the Hierarchy

            using (new EditorGUILayout.HorizontalScope())
            {
                // The level in the tree, as the Hierarchy indents it.
                if (indent > 0) GUILayout.Space(indent * UiTheme.TreeIndent);

                // Editable name field
                string newName = EditorGUILayout.TextField(editName, GUILayout.MinWidth(UiTheme.FieldMinWidth));
                UiLandmarks.MarkLast(NameLabel, NameTip);
                if (newName != editName)
                {
                    if (newName != go.name)
                        pendingNames[id] = newName;
                    else
                        pendingNames.Remove(id);
                }

                // What the node is: LOD level and size, COL, Group.
                EditorGUILayout.LabelField(UiContent.Temp(suffix, NameTip), EditorStyles.miniLabel, GUILayout.Width(UiTheme.LabelWidth));

                // A name edited and not applied yet.
                if (pendingNames.ContainsKey(id))
                {
                    pendingShown++;
                    UiStatus.Icon(UiState.Stale, "Typed here only: Apply Names renames the object.");
                }
            }
        }

        void ApplyPendingNames(Transform root)
        {
            var names = new List<KeyValuePair<GameObject, string>>();
            foreach (var kvp in pendingNames)
                if (EditorUtility.InstanceIDToObject(kvp.Key) is GameObject go && go.transform.IsChildOf(root) && go.name != kvp.Value)
                    names.Add(new KeyValuePair<GameObject, string>(go, kvp.Value));
            if (names.Count == 0) return;

            // A name that was not written (the prefab could not be saved, the object is not in it) stays in its field. One the
            // prefab has already asks for no save and leaves its field.
            var written = new List<GameObject>();
            bool toSave = true;
            bool saved = WriteStructure("LOD Setup: Rename", names.Select(n => (Object)n.Key), (_, map) => toSave = RenameMapped(names, map, written));
            if (toSave && !saved) return;
            foreach (var go in written) pendingNames.Remove(go.GetInstanceID());
        }

        // The typed names of this model, and of objects that are gone, dropped.
        void DiscardPendingNames(Transform root)
        {
            foreach (int id in pendingNames.Keys.ToList())
                if (!(EditorUtility.InstanceIDToObject(id) is GameObject go) || go.transform.IsChildOf(root))
                    pendingNames.Remove(id);
        }

        const string NormalizeTooltip = "With no _LOD ending on any mesh of the levels, names the children after the root, the one with the most triangles _LOD0, the next _LOD1. " +
            "Else only adds the ending to those without: their level in the LODGroup. A mesh in no level stays as it is, drawn at every distance. " +
            "Then puts their position, rotation and scale into the meshes and the mesh colliders, " +
            "puts the levels of one part under one object (not in an instance of a prefab or a model: Unity moves no object of it to another parent), " +
            "and fills the LODGroup by the names. The distances stay while the number of levels does, " +
            "else each is half of the one before, and the last level is hidden below 1 % of the screen. Changes the object in the scene only. One Undo step.";

        /// <summary>
        /// Why Normalize cannot put every placement under <paramref name="root"/> into the meshes, with the object named; null
        /// when it can. It bakes the meshes right under the root, with the mesh colliders on them, and sets their placement,
        /// and the root's scale, back to nothing: another collider, an object or a component that acts where it stands
        /// (<see cref="ActsWhereItStands"/>) on one of those would move or change its size.
        /// </summary>
        internal static string NormalizeBlockedBy(Transform root)
        {
            bool rootScaled = root.localScale != Vector3.one;
            if (rootScaled && KeepsPlacement(root.gameObject) is string atRoot) return atRoot;
            foreach (Transform child in root)
            {
                var mf = child.GetComponent<MeshFilter>();
                bool mesh = mf != null && mf.sharedMesh != null;
                if (mesh && (rootScaled || HasPlacement(child)))
                {
                    if (child.childCount > 0)
                        return $"'{child.GetChild(0).name}' stands under '{child.name}' and would move when that object's placement goes into its mesh. " +
                               "Put it directly under the root first.";
                    if (KeepsPlacement(child.gameObject) is string atChild) return atChild;
                    if (HasPlacement(child) && ActsWhereItStands(child) is string component)
                        return $"'{child.name}' has a {component}, which would move: a placement goes only into meshes. " +
                               "Put it on an empty object of its own under the root first.";
                }
                if (!mesh && rootScaled && (child.childCount > 0 || child.localPosition != Vector3.zero || child.GetComponent<Renderer>() != null
                    || child.GetComponent<Collider>() != null))
                    return $"The root's scale cannot go into '{child.name}': it is no mesh right under the root, and it would change its size or place. " +
                           "Set the root's scale to 1 first.";
            }
            return null;
        }

        // By name: the package needs none of the modules they come from.
        static readonly HashSet<string> PlacedComponents = new HashSet<string>
        {
            "Light", "ReflectionProbe", "LightProbeGroup", "AudioSource", "ParticleSystem", "NavMeshObstacle", "LODGroup",
        };

        // The first component on an object that acts at the object's place, by its name in the Inspector; null for none.
        static string ActsWhereItStands(Transform t)
        {
            foreach (var component in t.GetComponents<Component>())
                if (component != null && PlacedComponents.Contains(component.GetType().Name))
                    return ObjectNames.NicifyVariableName(component.GetType().Name);
            return null;
        }

        // Why an object's placement cannot go into its meshes; null when it can. A box, sphere or capsule is no mesh. And
        // a mesh change that waits for its FBX is no place for it: the save would put the placement into the file, whose
        // node has it already, and a scene saved before that keeps the file's mesh, without the placement, on the object.
        static string KeepsPlacement(GameObject go)
        {
            foreach (var collider in go.GetComponents<Collider>())
                if (!(collider is MeshCollider))
                    return $"'{go.name}' has a {ObjectNames.NicifyVariableName(collider.GetType().Name)}, which would move or change its size: " +
                           "a placement goes only into meshes. Take the collider off first, and add it again afterwards.";
            return WaitsForItsFbx(go)
                ? $"'{go.name}' has a mesh change that is not in the FBX yet, and its placement would be saved into the file with it. Press Overwrite FBX first."
                : null;
        }

        static bool WaitsForItsFbx(GameObject go) =>
            go.TryGetComponent(out MeshFilter filter) && filter.sharedMesh != null && !EditorUtility.IsPersistent(filter.sharedMesh)
                && SceneEditRegistry.TryGetImported(filter, filter.sharedMesh, out var imported) && SidecarStore.IsFbxPath(AssetDatabase.GetAssetPath(imported))
            || go.GetComponents<MeshCollider>().Any(FbxSceneSaveGuard.HoldsUnsavedEdit);

        static bool HasPlacement(Transform child) => child.localPosition != Vector3.zero
            || child.localRotation != Quaternion.identity || child.localScale != Vector3.one;

        // On the model's own meshes: a preview's coloured copy would take the placement in and go with the preview, and the
        // mesh put back then would stand without it.
        void NormalizeHierarchy() => ReadAgain(() =>
        {
            PreviewSafetyGuard.RestoreAll();
            NormalizeOwnMeshes();
        });

        void NormalizeOwnMeshes()
        {
            if (ctx.LodGroup == null) return;
            if (NormalizeBlockedBy(ctx.LodGroup.transform) is string blocked) { UvtLog.Warn("[LOD Setup] Normalize: " + blocked); return; }

            Undo.SetCurrentGroupName("LOD Setup: Normalize");
            int group = Undo.GetCurrentGroup();

            var root = ctx.LodGroup.transform;
            string baseName = UvToolContext.ExtractGroupKey(root.name);
            if (string.IsNullOrEmpty(baseName)) baseName = root.name;

            // Sanitize root name
            if (MeshHygieneUtility.HasInvalidChars(root.name))
            {
                string sanitized = MeshHygieneUtility.SanitizeNodeName(root.name);
                Undo.RecordObject(root.gameObject, "Sanitize Root");
                root.name = sanitized;
                LodHierarchy.RecordInstanceOverride(root.gameObject);
                baseName = UvToolContext.ExtractGroupKey(sanitized);
            }

            // Strip LOD/COL suffix from root
            if (MeshHygieneUtility.HasLodOrColSuffix(root.name))
            {
                Undo.RecordObject(root.gameObject, "Strip Root Suffix");
                root.name = baseName;
                LodHierarchy.RecordInstanceOverride(root.gameObject);
            }

            // Move root mesh to child if root has mesh
            var rootMf = root.GetComponent<MeshFilter>();
            if (rootMf != null && rootMf.sharedMesh != null)
            {
                var rootMr = root.GetComponent<MeshRenderer>();
                var lod0Child = new GameObject(baseName + "_LOD0");
                Undo.RegisterCreatedObjectUndo(lod0Child, "Move Root Mesh");
                lod0Child.transform.SetParent(root, false);
                lod0Child.layer = root.gameObject.layer;

                var newMf = lod0Child.AddComponent<MeshFilter>();
                newMf.sharedMesh = rootMf.sharedMesh;
                if (rootMr != null)
                {
                    var newMr = lod0Child.AddComponent<MeshRenderer>();
                    newMr.sharedMaterials = PreviewMaterials.Original(rootMr, forAssetWrite: true);
                    RendererSettings.Copy(rootMr, newMr, includeMaterials: false);
                    GameObjectUtility.SetStaticEditorFlags(lod0Child,
                        GameObjectUtility.GetStaticEditorFlags(root.gameObject));
                    LodHierarchy.Replace(ctx.LodGroup, rootMr, newMr, "Move Root Mesh");
                    Undo.DestroyObjectImmediate(rootMr);
                }
                Undo.DestroyObjectImmediate(rootMf);
            }

            // Normalize LOD child names.
            // Strategy: group by polycount to detect LOD tiers, then ensure each
            // child has a valid _LOD{N} suffix. Preserve existing descriptive names
            // (e.g. material names from split) — only fix the LOD suffix.
            var colSet = new HashSet<GameObject>(MeshHygieneUtility.FindCollisionObjects(root));
            var meshChildren = new List<(Transform t, int polyCount)>();
            foreach (Transform child in root)
            {
                if (colSet.Contains(child.gameObject)) continue;
                var mf = child.GetComponent<MeshFilter>();
                if (mf == null || mf.sharedMesh == null) continue;
                meshChildren.Add((child, MeshHygieneUtility.GetTriangleCount(mf.sharedMesh)));
            }

            if (meshChildren.Count > 0)
            {
                // Group into LOD tiers by polycount (descending).
                // Children with same or similar polycount are in the same LOD tier.
                meshChildren.Sort((a, b) => b.polyCount.CompareTo(a.polyCount));

                // If meshes already have valid _LOD{N} suffixes, here or on a level's mesh in a group container, just ensure suffix
                // is correct. One further down that is in no level says nothing about the levels here.
                var byName = LodHierarchy.LevelsByName(ctx.LodGroup, recursive: true);
                bool hasExistingLodNames = meshChildren.Any(m => MeshNaming.HasLodSuffix(m.t.name))
                    || byName.Values.Any(level => level.Exists(r => r.transform != root && MeshNaming.HasLodSuffix(r.name)));

                if (hasExistingLodNames)
                {
                    // Multi-mesh LODs: preserve names, only fix missing LOD suffix.
                    // Don't renumber — existing suffixes reflect the intended LOD level.
                    // Without a suffix: the level the LODGroup shows it at. One it shows at none is drawn at every distance and
                    // stays so, unless it is the LOD0 of a part with other LODs; an empty LODGroup takes them all as LOD0.
                    var parts = LodHierarchy.PartsShown(ctx.LodGroup);
                    bool empty = parts.Count == 0;
                    parts.UnionWith(meshChildren.Where(m => MeshNaming.HasLodSuffix(m.t.name)).Select(m => LodHierarchy.PartOf(m.t, root)));
                    foreach (var (t, _) in meshChildren)
                    {
                        if (MeshNaming.HasLodSuffix(t.name)) continue;
                        var shownAt = byName.Where(kv => kv.Value.Any(r => r.transform == t)).Select(kv => kv.Key).ToList();
                        if (shownAt.Count == 0 && !empty && !parts.Contains(LodHierarchy.PartOf(t, root))) continue;
                        int level = shownAt.DefaultIfEmpty(0).First();
                        Undo.RecordObject(t.gameObject, "Add LOD Suffix");
                        t.name = MeshNaming.LodName(t.name, level);
                        LodHierarchy.RecordInstanceOverride(t.gameObject);
                    }
                }
                else
                {
                    // Simple case: no existing LOD names. Single mesh per LOD tier.
                    // Rename sequentially: baseName_LOD0, baseName_LOD1, etc.
                    //
                    // Stop at the LODGroup ceiling: numbering past it produced
                    // _LOD8+ names that RebuildLodGroupFromNames then rejects,
                    // so the extra children were dropped from the LODGroup with
                    // no explanation. Leave their names alone and say so.
                    int namedLods = Mathf.Min(meshChildren.Count, MeshHygieneUtility.MaxLodLevels);
                    for (int i = 0; i < namedLods; i++)
                    {
                        string newName = baseName + "_LOD" + i;
                        if (meshChildren[i].t.name != newName)
                        {
                            Undo.RecordObject(meshChildren[i].t.gameObject, "Rename LOD");
                            meshChildren[i].t.name = newName;
                            LodHierarchy.RecordInstanceOverride(meshChildren[i].t.gameObject);
                        }
                    }
                    if (meshChildren.Count > namedLods)
                        UvtLog.Warn($"{meshChildren.Count} mesh children but a LODGroup holds at most " +
                                    $"{MeshHygieneUtility.MaxLodLevels} levels — only the {namedLods} " +
                                    "largest received _LOD suffixes; the rest kept their names.");
                }
            }

            // Sanitize child names
            foreach (Transform child in root)
            {
                if (MeshHygieneUtility.HasInvalidChars(child.name))
                {
                    string sanitized = MeshHygieneUtility.SanitizeNodeName(child.name);
                    Undo.RecordObject(child.gameObject, "Sanitize Name");
                    child.name = sanitized;
                    LodHierarchy.RecordInstanceOverride(child.gameObject);
                }
            }

            // Normalize scale: bake non-identity transforms into mesh vertices.
            // Common issue: FBX imported at scale 0.01 with 100x compensating
            // scale on nodes, or vice versa. Bake into verts → set scale to 1,1,1.
            try { NormalizeChildScales(root); }
            catch (System.Exception ex)
            {
                // Half the meshes baked would leave the model in pieces: everything done so far is taken back.
                Undo.RevertAllDownToGroup(group);
                ctx.Refresh(ctx.LodGroup);
                UvtLog.Error($"[LOD Setup] Normalize changed nothing: {ex.Message}");
                return;
            }

            // Group multi-mesh LODs into container nodes by mesh group key.
            // e.g. TubBig2_m_WoodenBoxes_LOD0 + _LOD1 → container "TubBig2_m_WoodenBoxes"
            GroupMeshChildrenByMaterial(root);

            // Rebuild LODGroup from hierarchy naming
            RebuildLodGroupFromNames();

            Undo.CollapseUndoOperations(group);
            // It renamed the objects: names typed before it are for the old ones.
            DiscardPendingNames(root);

            buildIssues = null;
            ctx.Refresh(ctx.LodGroup);
            requestRepaint?.Invoke();
            UvtLog.Info("Normalized hierarchy.");
        }

        /// <summary>
        /// Group direct mesh children into container nodes by mesh group key.
        /// When multiple meshes share the same base name (e.g. TubBig2_m_WoodenBoxes_LOD0,
        /// TubBig2_m_WoodenBoxes_LOD1), they are moved under a container node named
        /// with the group key (TubBig2_m_WoodenBoxes). Single-mesh groups stay flat, and so does a
        /// group with an object of a prefab instance: Unity gives that no other parent there.
        /// Children already inside containers are skipped.
        /// </summary>
        void GroupMeshChildrenByMaterial(Transform root)
        {
            var colSet = new HashSet<GameObject>(MeshHygieneUtility.FindCollisionObjects(root));

            // Collect direct mesh children (not collision, not containers)
            var directMeshChildren = new List<Transform>();
            foreach (Transform child in root)
            {
                if (colSet.Contains(child.gameObject)) continue;
                var mf = child.GetComponent<MeshFilter>();
                if (mf != null && mf.sharedMesh != null)
                    directMeshChildren.Add(child);
            }

            // Group by mesh group key (name without LOD suffix)
            var groups = new Dictionary<string, List<Transform>>();
            foreach (var child in directMeshChildren)
            {
                string groupKey = UvToolContext.ExtractGroupKey(child.name);
                if (string.IsNullOrEmpty(groupKey)) groupKey = child.name;
                if (!groups.ContainsKey(groupKey))
                    groups[groupKey] = new List<Transform>();
                groups[groupKey].Add(child);
            }

            // Only create containers for groups with multiple LOD variants
            // AND where the group key differs from the root base name
            // (if all children share root's base name, keep flat)
            string rootBase = UvToolContext.ExtractGroupKey(root.name);
            int containerCount = 0, keptFlat = 0;

            foreach (var kvp in groups)
            {
                if (kvp.Value.Count <= 1) continue;
                if (kvp.Key == rootBase && groups.Count == 1) continue; // single group = keep flat
                if (kvp.Value.Exists(child => LodGroupUtility.OwnedByPrefab(child.gameObject))) { keptFlat++; continue; }

                // Check if container already exists
                Transform existing = null;
                foreach (Transform child in root)
                {
                    if (child.name == kvp.Key && child.GetComponent<MeshFilter>() == null)
                    { existing = child; break; }
                }

                Transform container;
                if (existing != null)
                {
                    container = existing;
                }
                else
                {
                    var containerGo = new GameObject(kvp.Key);
                    Undo.RegisterCreatedObjectUndo(containerGo, "Group LODs");
                    containerGo.transform.SetParent(root, false);
                    container = containerGo.transform;
                    containerCount++;
                }

                // Move children into container
                foreach (var child in kvp.Value)
                {
                    if (child.parent == container) continue;
                    Undo.SetTransformParent(child, container, "Group LODs");
                    // Under an object that stands elsewhere it stays where it is; else it is put there exactly.
                    if (HasPlacement(container)) continue;
                    child.localPosition = Vector3.zero;
                    child.localRotation = Quaternion.identity;
                    child.localScale = Vector3.one;
                    LodHierarchy.RecordInstanceOverride(child);
                }
            }

            if (containerCount > 0)
                UvtLog.Info($"Created {containerCount} mesh group container(s).");
            if (keptFlat > 0)
                UvtLog.Info($"[LOD Setup] The levels of {keptFlat} part(s) stay side by side: they belong to an instance of a prefab or a model, " +
                            "and Unity gives its objects no other parent in the scene. The tab reStruct changes the hierarchy inside the FBX.");
        }

        /// <summary>
        /// Bake non-identity transforms into mesh vertices for root and all children.
        /// Handles the common case of FBX at scale 0.01 with 100x node compensation.
        /// After this, all transforms are identity and vertex positions are in world-correct space.
        /// </summary>
        void NormalizeChildScales(Transform root)
        {
            bool rootHasScale = root.localScale != Vector3.one;
            Matrix4x4 rootScaleMatrix = rootHasScale
                ? Matrix4x4.Scale(root.localScale)
                : Matrix4x4.identity;

            var baked = new BakedMeshes();
            // Process each direct child: bake rootScale * childLocal into mesh, reset to identity
            foreach (Transform child in root)
            {
                var mf = child.GetComponent<MeshFilter>();
                if (mf == null || mf.sharedMesh == null) continue;

                bool childHasTransform = HasPlacement(child);

                if (!rootHasScale && !childHasTransform)
                    continue;

                // Combined matrix: root scale * child local transform
                Matrix4x4 combined = rootHasScale
                    ? rootScaleMatrix * Matrix4x4.TRS(child.localPosition, child.localRotation, child.localScale)
                    : Matrix4x4.TRS(child.localPosition, child.localRotation, child.localScale);

                BakeMatrixIntoMesh(mf, combined, baked);
                BakeMatrixIntoColliders(child, combined, baked);

                if (childHasTransform)
                {
                    Undo.RecordObject(child, "Normalize Transform");
                    child.localPosition = Vector3.zero;
                    child.localRotation = Quaternion.identity;
                    child.localScale = Vector3.one;
                    LodHierarchy.RecordInstanceOverride(child);
                }

                UvtLog.Info($"Normalized transform on '{child.name}' → identity");
            }

            // If root had mesh (shouldn't happen after earlier normalization), bake it too
            if (rootHasScale)
            {
                var rootMf = root.GetComponent<MeshFilter>();
                if (rootMf != null && rootMf.sharedMesh != null)
                    BakeMatrixIntoMesh(rootMf, rootScaleMatrix, baked);
                BakeMatrixIntoColliders(root, rootScaleMatrix, baked);

                Undo.RecordObject(root, "Normalize Root Scale");
                root.localScale = Vector3.one;
                LodHierarchy.RecordInstanceOverride(root);
                UvtLog.Info($"Normalized root scale → (1,1,1)");
            }
        }

        /// <summary>
        /// The copies of meshes with a placement put in, one per mesh and placement: what shared a mesh goes on sharing it,
        /// a collision mesh with the root's collider too. Always a copy, of a mesh that is only in the scene as well: Undo
        /// takes a copy away with its assignment, and vertices changed in place it would not bring back.
        /// </summary>
        internal sealed class BakedMeshes
        {
            readonly Dictionary<(Mesh, Matrix4x4), Mesh> made = new Dictionary<(Mesh, Matrix4x4), Mesh>();

            internal Mesh Of(Mesh mesh, Matrix4x4 matrix)
            {
                if (made.TryGetValue((mesh, matrix), out var copy)) return copy;
                // Baked before Undo learns of it: a redo brings the copy back as it was registered. A mesh with
                // Read/Write off is copied from the graphics card.
                copy = mesh.isReadable ? Object.Instantiate(mesh) : MeshAccess.ReadableCopy(mesh);
                copy.name = mesh.name;
                MeshTransform.BakeMatrix(copy, matrix);
                Undo.RegisterCreatedObjectUndo(copy, "Bake Transform");
                made.Add((mesh, matrix), copy);
                return copy;
            }
        }

        internal static void BakeMatrixIntoMesh(MeshFilter mf, Matrix4x4 matrix, BakedMeshes baked)
        {
            var mesh = mf.sharedMesh;
            if (mesh == null) return;
            var copy = baked.Of(mesh, matrix);
            Undo.RecordObject(mf, "Bake Transform");
            mf.sharedMesh = copy;
            LodHierarchy.RecordInstanceOverride(mf);
            // A mesh change stands for its imported mesh, and so does its copy (one of an FBX waits for the save: KeepsPlacement).
            if (SceneEditRegistry.TryGetImported(mf, mesh, out var imported, out bool workingCopy, out var baseline))
                SceneEditRegistry.Register(mf, imported, copy, workingCopy, baseline);
        }

        // The mesh colliders of an object whose placement goes into its mesh take it in too, or its collision would stand elsewhere.
        internal static void BakeMatrixIntoColliders(Transform of, Matrix4x4 matrix, BakedMeshes baked)
        {
            foreach (var collider in of.GetComponents<MeshCollider>())
            {
                if (collider.sharedMesh == null) continue;
                var copy = baked.Of(collider.sharedMesh, matrix);
                Undo.RecordObject(collider, "Bake Transform");
                collider.sharedMesh = copy;
                LodHierarchy.RecordInstanceOverride(collider);
            }
        }

        // Every renderer below the root named _LOD{n} (meshes can sit inside group
        // containers): a compact slot list. The distances set by hand stay while the level count does;
        // another count gets new ones (LodHierarchy.Transition).
        void RebuildLodGroupFromNames()
            => LodHierarchy.RebuildFromNames(ctx.LodGroup, recursive: true, keepDistances: true);

        // ═══════════════════════════════════════════════════════════
        // Check before Saving: what the two save buttons under the tab check first.
        // ═══════════════════════════════════════════════════════════

        void DrawBuildPipelineSection()
        {
            if (!Section("Build", "Check before Saving", false, BuildSummary())) return;
            DrawBuildValidate();
        }

        string BuildSummary() => UiCheckRow.Summary(System.Array.ConvertAll(BuildChecks, BuildCheckRow));

        // The checks, a row each. A save runs those that take no time and leaves the mesh faults, which stop no save.
        static readonly (BuildValidator.IssueGroup group, string name, string tooltip)[] BuildChecks =
        {
            (BuildValidator.IssueGroup.NullRefs, "Meshes", "Objects of the LODGroup without a mesh, or whose mesh is gone."),
            (BuildValidator.IssueGroup.Materials, "Materials", "Empty material slots and materials without a shader."),
            (BuildValidator.IssueGroup.Uv2Readable, "Lightmap UVs", "Meshes without lightmap UVs: baked light needs them."),
            (BuildValidator.IssueGroup.Topology, "Mesh faults", "Degenerate tris, unused vertices and false seams, counted as Cleanup counts them."),
        };

        UiCheck BuildCheckRow((BuildValidator.IssueGroup group, string name, string tooltip) check)
        {
            var found = buildIssues?.Where(i => i.group == check.group).ToList();
            bool blocks = BuildValidator.IsBlocker(check.group);
            bool checkedNow = buildIssues != null && (faultsChecked || check.group != BuildValidator.IssueGroup.Topology);
            return new UiCheck
            {
                Name = check.name,
                Tooltip = check.tooltip + (blocks ? " A finding here stops the save." : " A finding here does not stop the save."),
                Run = checkedNow ? UiCheckRun.Checked : UiCheckRun.NotChecked,
                Found = found?.Count ?? 0,
                Level = blocks ? UiState.Error : UiState.Warning,
                Status = found != null && found.Count > 0 ? UiCheckRow.Counted(blocks ? found.Count : 0, blocks ? 0 : found.Count) : null,
                NoButton = true,
            };
        }

        void DrawBuildValidate()
        {
            if (UiActions.Button("Check All", "Run the four checks below: reads and changes nothing. Overwrite FBX and Export New FBX run the first two themselves.",
                    UiRole.Check, UiJob.BusyReason))
                AfterThisEvent(StartChecks);
            foreach (var check in BuildChecks)
            {
                UiCheckRow.Draw(BuildCheckRow(check));
                if (buildIssues == null) continue;
                var state = BuildValidator.IsBlocker(check.group) ? UiState.Error : UiState.Warning;
                bool any = false;
                foreach (var issue in buildIssues.Where(i => i.group == check.group))
                {
                    any = true;
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        UiStatus.Line(state, $"{issue.meshName}: {issue.detail}");
                        if (UiActions.Row("Ping", "Point at the object in the Hierarchy.", UiTheme.RowButtonWidth, UiRole.Neutral,
                                issue.target == null ? "The object is gone." : null))
                            EditorGUIUtility.PingObject(issue.target);
                    }
                }
                if (!any) continue;
                if (check.group == BuildValidator.IssueGroup.Topology) DrawOpenCleanup(RepairMeshes, "Mesh Data");
                else if (check.group == BuildValidator.IssueGroup.Materials)
                    DrawOpenCleanup("Pick the materials in the Inspector, or give a level LOD0's in Cleanup > Materials.", "Materials");
                else if (check.group == BuildValidator.IssueGroup.Uv2Readable)
                    DrawOpen("Only baked light needs them: make them in UV2 Transfer.", "UV2 Transfer",
                        "Open the tab UV2 Transfer with this model, to make its lightmap UVs.", "uv2_transfer");
            }
        }

        const string RepairMeshes = "Repair these in Cleanup > Mesh Data.";

        static void DrawOpenCleanup(string words, string fold) =>
            DrawOpen(words, "Open Cleanup", $"Open the tab Cleanup with this model. The repairs are in its fold {fold}.", "cleanup");

        // This tab finds a mesh's problems and repairs none: where the repair is, and the way there.
        static void DrawOpen(string words, string label, string tooltip, string tab)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                UiStatus.Note(words);
                if (UiActions.Row(label, tooltip, UiTheme.RowLabelWidth))
                    AfterThisEvent(() => UvToolHub.OpenWithTool(tab));
            }
        }

        public bool CanExportFbx => ctx != null && !UvProgress.IsActive && ctx.MeshEntries.Any(e => e != null && e.TakenBySave && e.originalMesh != null);
        public void BeforeAssetWrite()
        {
            if (previewMode != PreviewMode.None) SetPreview(PreviewMode.None);
        }
        public void AfterAssetWrite() => OnRefresh();
        public void ExportFbx(bool overwriteSource) => ExecBuildSave(overwriteSource);

        // Check All: a mesh a step, for the faults of each are counted over all its faces.
        void StartChecks()
        {
            if (ctx?.LodGroup == null) return;
            var group = ctx.LodGroup;
            var found = new List<BuildValidator.Issue>();
            RunJob(new UiJob("Check before Saving").InSlices("Reading meshes", () => BuildValidator.Steps(ctx, found)).Then((outcome, failed) =>
            {
                if (outcome == UiJobOutcome.Done && ctx != null && ctx.LodGroup == group)
                {
                    buildIssues = found;
                    faultsChecked = true;
                }
                else if (outcome == UiJobOutcome.Failed) UvtLog.Error($"[LOD Setup] Check before Saving: {failed?.Message}");
                requestRepaint?.Invoke();
            }), "Check before Saving");
        }

        void ExecBuildSave(bool overwriteSource)
        {
            // Without the mesh faults: they stop no save, and each mesh would be read whole for them. What Check All found of them stays.
            var faults = faultsChecked && buildIssues != null ? buildIssues.Where(i => i.group == BuildValidator.IssueGroup.Topology).ToList() : null;
            faultsChecked = faults != null;
            buildIssues = BuildValidator.Run(ctx);
            if (faults != null) buildIssues.AddRange(faults);
            var blockers = buildIssues.Where(i => BuildValidator.IsBlocker(i.group)).ToList();
            if (blockers.Count > 0)
            {
                string msg = "Nothing was saved. Repair these first:\n\n" +
                    string.Join("\n", blockers.Take(6).Select(b => $"• {b.meshName}: {b.detail}"));
                if (blockers.Count > 6) msg += $"\n… and {blockers.Count - 6} more";
                UiDialogs.Ask("The model cannot be saved yet", msg + "\n\nCheck before Saving lists them all.", "OK");
                return;
            }

            // Shared save persists the complete current context, including work from other tabs.
            ctx.Assets.ExportFbxPublic(overwriteSource);
            buildIssues = null;
        }

        // ═══════════════════════════════════════════════════════════
        // LOD management section
        // ═══════════════════════════════════════════════════════════

        void DrawLodManagementSection()
        {
            var lods = ctx.LodGroup.GetLODs();
            if (!Section("Lods", "LOD Levels", true, lods.Length == 1 ? "1 level" : lods.Length + " levels")) return;

            var target = UiEditTarget.Operation(ctx.EditTarget, StructureOperation);
            DrawPrefabMode();
            UiEditTarget.Operation(ctx.EditTarget, TransitionsOperation);

            bool changed = false;
            for (int li = 0; li < lods.Length; li++)
            {
                UiSection.Gap();
                // A level removed or an object moved: what the rest would draw is gone.
                if (DrawLevelHeader(lods, li, target)) return;
                changed |= DrawLevelDistance(lods, li);
                if (remakeLevel == li) DrawRemake(li);
                if (DrawLevelRenderers(lods, li, target)) return;
            }
            if (changed)
                LodGroupUtility.ApplyLods(ctx.LodGroup, lods);

            UiSection.Gap();
            if (UiActions.Button("+ Add LOD Level", "Add an empty level after the last one; move objects into it with the arrows. Until then the model is not drawn " +
                        "where that level is shown. The level before it may switch earlier to make room for it; the model is never hidden sooner than before. " +
                        "New lighter meshes are made in LOD Gen. " + UiEditTarget.UndoWords(target), UiRole.Neutral,
                    lods.Length >= MeshHygieneUtility.MaxLodLevels ? $"A LODGroup holds {MeshHygieneUtility.MaxLodLevels} levels at most." : ctx.ModelKeptBy))
                AddLodLevel();
        }

        // A level's name, what it holds, and its two buttons. True when the level was removed.
        bool DrawLevelHeader(LOD[] lods, int li, EditTargetLink target)
        {
            int meshes = 0, vertices = 0, triangles = 0;
            foreach (var renderer in lods[li].renderers ?? System.Array.Empty<Renderer>())
            {
                if (renderer == null) continue;
                var mf = renderer.GetComponent<MeshFilter>();
                if (mf == null || mf.sharedMesh == null) continue;
                meshes++;
                vertices += mf.sharedMesh.vertexCount;
                triangles += MeshHygieneUtility.GetTriangleCount(mf.sharedMesh);
            }

            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.LabelField($"LOD{li}", EditorStyles.boldLabel, GUILayout.Width(UiTheme.SmallLabelWidth));
                EditorGUILayout.LabelField(new GUIContent(meshes == 0 ? "empty" : $"{Meshes(meshes)}, {UiNumber.Count(triangles)} tris",
                        $"{Meshes(meshes)}, {UiNumber.Count(vertices)} vertices, {UiNumber.Count(triangles)} triangles in this level."),
                    EditorStyles.miniLabel, GUILayout.MinWidth(UiTheme.NumberWidth));

                // LOD0 is what the others are made from.
                if (li > 0 && UiActions.Row("Remake…", $"Make LOD{li}'s meshes again from LOD0, lighter. Opens the setting for it first; nothing changes yet.",
                        UiTheme.RowWideButtonWidth))
                    remakeLevel = remakeLevel == li ? -1 : li;

                if (lods.Length > 1 && UiActions.Row("Remove", RemoveTooltip(li, target), UiTheme.RowWideButtonWidth, UiRole.Danger, ctx.ModelKeptBy))
                {
                    RemoveLodLevel(li);
                    return true;
                }
            }
            return false;
        }

        static string RemoveTooltip(int level, EditTargetLink target) =>
            $"Remove this level. Its objects go to {(level > 0 ? "LOD" + (level - 1) : "the next level")} and are drawn together with that level's own: " +
            "delete them in the Hierarchy if you do not need them. The model is hidden at the same distance as before. " + UiEditTarget.UndoWords(target);

        // The ends of a level's slider, in percent of the screen height.
        const float LeastDistance = .1f, MostDistance = 100f;

        // The size on screen under which the next level is shown, in percent as Unity's LODGroup shows it.
        static bool DrawLevelDistance(LOD[] lods, int li)
        {
            bool last = li == lods.Length - 1;
            // Written on a drag or a typed number only: a distance past the slider's end is left as it is.
            EditorGUI.BeginChangeCheck();
            float percent = UiFields.Slider(last ? "Hidden below (%)" : "Switches below (%)", last
                ? "When the object is lower on the screen than this share of the screen's height, it is not drawn at all. Smaller: it stays visible from farther away."
                : $"When the object is lower on the screen than this share of the screen's height, LOD{li + 1} is shown. Larger: the lighter level comes sooner.",
                lods[li].screenRelativeTransitionHeight * 100f, LeastDistance, MostDistance);
            if (!EditorGUI.EndChangeCheck()) return false;
            lods[li].screenRelativeTransitionHeight = percent / 100f;
            return true;
        }

        // The setting of Remake and what it does, under the level it is for.
        void DrawRemake(int li)
        {
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                UiStatus.Note($"Replaces the meshes of LOD{li} with new ones made from LOD0, with at most {UiNumber.Of(RemakeShare(li) * 100, "0.#")} % of its triangles. " +
                              "The objects stay. A level made by hand is lost.");
                buildPixelError = UiFields.Slider("Pixel error", "How far the new meshes may move the surface, in pixels of a 1080-pixel screen, " +
                    "at the height the level starts to show. Larger: lighter meshes, more visible change.", buildPixelError, .25f, 8);
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (UiActions.Button("Remake This Level", $"Makes the meshes of LOD{li} again. Works in the background, then changes the object in the scene. " +
                                "One Undo step. Overwrite FBX writes the new meshes into the file.", UiRole.Apply, UiJob.BusyReason ?? ctx.ModelKeptBy))
                    {
                        remakeLevel = -1;
                        // After this GUI event: the job changes the meshes the rows show.
                        AfterThisEvent(() => RegenerateLod(li));
                    }
                    if (UiActions.Button("Cancel", "Close this without changing the level.")) remakeLevel = -1;
                }
            }
        }

        // The ceiling of a remade level: half the triangles for each level down.
        static float RemakeShare(int level) => Mathf.Clamp(Mathf.Pow(0.5f, level), 0.05f, 0.95f);

        // The objects of a level, each with the arrows that move it. True when one was moved.
        bool DrawLevelRenderers(LOD[] lods, int li, EditTargetLink target)
        {
            string kept = ctx.ModelKeptBy;
            foreach (var renderer in lods[li].renderers ?? System.Array.Empty<Renderer>())
            {
                if (renderer == null) continue;
                int to = -1;
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Space(UiTheme.SmallLabelWidth + UiTheme.RowGap);
                    EditorGUILayout.LabelField(renderer.name, EditorStyles.miniLabel, GUILayout.MinWidth(UiTheme.NumberWidth));
                    if (UiActions.Row("\u25B2", $"Move this object to LOD{li - 1}. " + UiEditTarget.UndoWords(target), UiTheme.RowIconButtonWidth, UiRole.Neutral,
                            li > 0 ? kept : "LOD0 is the first level."))
                        to = li - 1;
                    if (UiActions.Row("\u25BC", $"Move this object to LOD{li + 1}. " + UiEditTarget.UndoWords(target), UiTheme.RowIconButtonWidth, UiRole.Neutral,
                            li < lods.Length - 1 ? kept : "This is the last level. Add one below first."))
                        to = li + 1;
                }
                if (to < 0) continue;
                MoveRendererBetweenLods(renderer, to);
                return true;
            }
            return false;
        }

        static string Count(int n, string one, string many) => n == 1 ? "1 " + one : $"{UiNumber.Count(n)} {many}";
        static string Meshes(int n) => Count(n, "mesh", "meshes");

        // The prefab on its own: a change made there has Undo, unlike one saved into the prefab from the scene.
        void DrawPrefabMode()
        {
            var stage = PrefabStageUtility.GetCurrentPrefabStage();
            if (stage != null)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    UiStatus.Note($"{System.IO.Path.GetFileName(stage.assetPath)} is open in Prefab Mode: changes have Undo, Unity saves the prefab.");
                    if (UiActions.Row("Back to Scene", "Close Prefab Mode and go back to the scene. Unity asks to save the prefab if it has to.", UiTheme.RowLabelWidth))
                        AfterThisEvent(StageUtility.GoToMainStage);
                }
                return;
            }
            string path = EditTargetChoice.Target(StructureOperation, ctx.EditTarget)?.AssetPath ?? ctx.EditTarget.NearestPrefab?.AssetPath;
            if (string.IsNullOrEmpty(path) || !path.EndsWith(".prefab", System.StringComparison.OrdinalIgnoreCase)) return;
            using (new EditorGUILayout.HorizontalScope())
            {
                UiStatus.Note("To change the prefab with Undo, open it.");
                if (UiActions.Row("Open Prefab", $"Open {System.IO.Path.GetFileName(path)} in Prefab Mode with this tab on it: every change there has Undo.",
                        UiTheme.RowLabelWidth, UiRole.Neutral, ctx.ModelKeptBy))
                    AfterThisEvent(() => OpenPrefab(path));
            }
        }

        void OpenPrefab(string path)
        {
            var stage = PrefabStageUtility.OpenPrefab(path);
            if (stage == null) { UvtLog.Warn($"[LOD Setup] {path} could not be opened."); return; }
            var root = stage.prefabContentsRoot;
            var lodGroup = root != null ? root.GetComponentInChildren<LODGroup>() : null;
            if (lodGroup != null) ReadAgain(() => ctx.Refresh(lodGroup));
            requestRepaint?.Invoke();
        }

        void AddLodLevel()
        {
            var shown = ctx.LodGroup;
            if (shown == null) return;
            WriteStructure("Add LOD Level", new Object[] { shown }, (root, map) => AddLevel(MappedLodGroup(map, shown)));
        }

        void RemoveLodLevel(int lodIndex)
        {
            var shown = ctx.LodGroup;
            if (shown == null) return;
            int shownCount = shown.lodCount;
            WriteStructure("Remove LOD Level", new Object[] { shown }, (root, map) => RemoveLevel(MappedLodGroup(map, shown), lodIndex, shownCount));
        }

        // The job in flight, a remake or the checks: the hub keeps the context still while it runs, and when
        // the window closes it asks the job to stop and waits for it through WhenIdle.
        UiJob job;
        readonly List<System.Action> whenIdle = new List<System.Action>();

        bool Busy => job != null && job.IsRunning;
        bool IUvToolBusy.Busy => Busy;

        void IUvToolBusy.WhenIdle(System.Action action)
        {
            if (action == null) return;
            if (Busy) whenIdle.Add(action);
            else action();
        }

        // Starts a job as this tab's own, where none of it runs.
        void RunJob(UiJob next, string what)
        {
            if (Busy) return;
            next.Then((outcome, failed) => JobEnded(next));
            job = next;
            if (next.Start()) return;
            job = null;
            UvtLog.Warn($"[LOD Setup] {what}: {UiJob.BusyReason}");
        }

        void JobEnded(UiJob ended)
        {
            if (!ReferenceEquals(job, ended)) return;
            job = null;
            var waiting = whenIdle.ToArray();
            whenIdle.Clear();
            foreach (var action in waiting)
            {
                try { action(); }
                catch (System.Exception ex) { UvtLog.Warn("[LOD Setup] After the job: " + ex.Message); }
            }
        }

        static void AfterThisEvent(EditorApplication.CallbackFunction call) => UiLater.Run(call);

        // Make one level's meshes again from the LOD0 meshes of the same name key (LOD0 'Wall'
        // pairs with LODN 'Wall_LOD2'), by the LOD core, as a job: the renderer objects stay, so a
        // prefab instance keeps its structure; only their meshes change, in one Undo step.
        void RegenerateLod(int lodIndex)
        {
            if (ctx.LodGroup == null || Busy) return;
            float ratio = RemakeShare(lodIndex);
            var core = LodPipelineOps.CoreOptions.Default;
            core.pixelError = buildPixelError;
            var group = ctx.LodGroup;
            // The level is made from the model's own meshes and written over them: the job takes off what is shown on the model
            // when it starts and when it writes, and what was shown last is shown again afterwards.
            var worn = preview;
            takenOff = PreviewMode.None;
            void ShowAgain()
            {
                if (ctx == null || ctx.LodGroup != group) return;
                // Not after the tab was left: that turns the mode off.
                if (previewMode == PreviewMode.None && takenOff != PreviewMode.None && preview != null && ReferenceEquals(preview, worn))
                    SetPreview(takenOff);
                // The canvas's Checker or Shells 3D went too, unless a mode stands over it (Edges draws lines and swaps nothing).
                // The window puts it back when the context's version moves, which a remake that was cancelled or refused does not
                // move itself.
                else if (previewMode == PreviewMode.None || previewMode == PreviewMode.EdgeWireframe) ctx.ClearAllCaches();
            }
            var remake = LodPipelineOps.RegenerateLevelJob(group, lodIndex, ratio, core, (outcome, replaced, failed) =>
            {
                if (outcome == UiJobOutcome.Done && replaced > 0 && group != null)
                {
                    UvtLog.Info($"[LOD] Remade LOD{lodIndex}: {replaced} mesh(es), ceiling {UiNumber.Of(ratio * 100, "0.#")} %.");
                    // Only the group the tab still shows is refreshed: another one may be in the context now.
                    if (ctx != null && ctx.LodGroup == group) { buildIssues = null; ReadAgain(() => ctx.Refresh(group)); }
                }
                else if (outcome == UiJobOutcome.Done) UvtLog.Warn($"[LOD] Remake LOD{lodIndex} changed nothing: its objects or LOD0's mesh are not there any more.");
                else if (outcome == UiJobOutcome.Failed) UvtLog.Error($"[LOD] Remake LOD{lodIndex}: {failed?.Message}");
                ShowAgain();
                requestRepaint?.Invoke();
            }, out string error, ctx);
            if (remake == null) UvtLog.Warn($"[LOD] {error}");
            else RunJob(remake, $"Remake LOD{lodIndex}");
            if (!Busy) ShowAgain();
        }

        void MoveRendererBetweenLods(Renderer renderer, int toLod)
        {
            var shown = ctx.LodGroup;
            if (shown == null || renderer == null) return;
            WriteStructure("Move Renderer LOD", new Object[] { shown },
                (root, map) => MoveRenderer(MappedLodGroup(map, shown), MappedRenderer(map, renderer), toLod));
        }

        // ═══════════════════════════════════════════════════════════
        // Collision management section
        // ═══════════════════════════════════════════════════════════

        // The collision header line: how many collision nodes, the root's collider, and a nudge when one sits off the root.
        static string CollisionSummary(Transform root)
        {
            var nodes = MeshHygieneUtility.FindCollisionObjects(root);
            bool offRoot = nodes.Any(n => n.GetComponent<MeshFilter>() != null && LodHierarchy.OffsetFromRoot(root, n.transform) != null);
            string summary = nodes.Count == 0 ? "no collision meshes" : Count(nodes.Count, "collision mesh", "collision meshes");
            if (root.GetComponent<MeshCollider>() != null) summary += ", root collider";
            return offRoot ? summary + ", some off the root" : summary;
        }

        void DrawCollisionSection()
        {
            if (ctx.LodGroup == null) return;
            if (!Section("Collision", "Collision", false, CollisionSummary(ctx.LodGroup.transform))) return;

            var root = ctx.LodGroup.transform;
            var colObjects = MeshHygieneUtility.FindCollisionObjects(root);
            var rootCollider = root.GetComponent<MeshCollider>();

            // Current state
            if (rootCollider != null)
            {
                Mesh colMesh = rootCollider.sharedMesh;
                string meshInfo = colMesh != null
                    ? $"{colMesh.name} ({UiNumber.Count(colMesh.vertexCount)}v, {UiNumber.Count(MeshHygieneUtility.GetTriangleCount(colMesh))}t)"
                    : "(none)";
                UiStatus.Line(colMesh != null ? UiState.Ok : UiState.Warning, $"Root MeshCollider: {meshInfo}");

                bool convex = rootCollider.convex;
                bool newConvex = UiFields.Check("Convex", "The root's MeshCollider uses its mesh's hull, without its hollows: needed on what moves by physics. One Undo step.", convex);
                if (newConvex != convex)
                    SetConvex(rootCollider, newConvex);
            }
            else
            {
                UiStatus.Line(UiState.NotRun, "Root: no MeshCollider");
            }

            // Collision child objects
            if (colObjects.Count > 0)
            {
                UiSection.Gap();
                EditorGUILayout.LabelField("Collision Meshes", EditorStyles.boldLabel);
                for (int i = 0; i < colObjects.Count; i++)
                    if (colObjects[i] != null) DrawCollisionObjectRow(colObjects[i], rootCollider, i);
                CollisionObjectKeys(colObjects, rootCollider);
            }

            DrawCollisionOffsetBake(root, colObjects);
            DrawCollisionActions(colObjects, rootCollider);
        }

        internal static void SetConvex(MeshCollider collider, bool convex)
        {
            Undo.RecordObject(collider, "Toggle Convex");
            collider.convex = convex;
            LodHierarchy.RecordInstanceOverride(collider);
        }

        internal static void ShowRenderer(Renderer renderer, bool shown, string undoLabel)
        {
            Undo.RecordObject(renderer, undoLabel);
            renderer.enabled = shown;
            LodHierarchy.RecordInstanceOverride(renderer);
        }

        const string ToggleCollisionUndo = "Toggle COL Visibility";

        // A collision node: its size, whether its renderer shows, and Assign to put its mesh on the root's collider.
        const string CollisionKeys = "PrefabBuilder.Collision";
        // The collision node the keys focus; -1: none yet.
        int collisionFocus = -1;

        // Up / Down move the focused collision node, Space shows or hides its renderer, Enter puts its mesh on the root's collider.
        void CollisionObjectKeys(List<GameObject> colObjects, MeshCollider rootCollider)
        {
            var key = UiList.TickKeys(CollisionKeys, colObjects.Count, ref collisionFocus);
            if (key != UiKey.Toggle && key != UiKey.Enter) return;
            var colGo = colObjects[collisionFocus];
            if (colGo == null) return;
            if (key == UiKey.Toggle)
            {
                var mr = colGo.GetComponent<MeshRenderer>();
                if (mr == null) return;
                ShowRenderer(mr, !mr.enabled, ToggleCollisionUndo);
            }
            else
            {
                var mf = colGo.GetComponent<MeshFilter>();
                Mesh mesh = mf != null ? mf.sharedMesh : null;
                if (mesh == null || (rootCollider != null && rootCollider.sharedMesh == mesh)) return;
                // As the row's Assign button does, after the rows were drawn.
                AssignCollisionToRoot(mesh, colGo.transform);
            }
            UiKeys.Use(CollisionKeys);
            requestRepaint?.Invoke();
        }

        const string ShowCollisionTip = "Show the collision mesh in the scene. It is for physics only: normally off. One Undo step.";

        void DrawCollisionObjectRow(GameObject colGo, MeshCollider rootCollider, int index)
        {
            var mf = colGo.GetComponent<MeshFilter>();
            var mr = colGo.GetComponent<MeshRenderer>();
            Mesh mesh = mf != null ? mf.sharedMesh : null;

            using (var scope = new EditorGUILayout.HorizontalScope())
            {
                if (UiList.Pressed(CollisionKeys, scope.rect)) collisionFocus = index;
                if (index == collisionFocus) UiList.Focus(scope.rect, EditorWindow.focusedWindow is UvToolHub);
                EditorGUILayout.LabelField(colGo.name, EditorStyles.miniLabel, GUILayout.MinWidth(UiTheme.FieldMinWidth));

                if (mesh != null)
                    EditorGUILayout.LabelField($"{UiNumber.Count(mesh.vertexCount)}v", EditorStyles.miniLabel, GUILayout.Width(UiTheme.SmallLabelWidth));

                // Toggle renderer visibility
                if (mr != null)
                {
                    bool vis = mr.enabled;
                    bool newVis = GUILayout.Toggle(vis, UiContent.Temp("", ShowCollisionTip), GUILayout.Width(UiTheme.CheckWidth));
                    // The box has no words of its own on screen: the guide knows it by these.
                    UiLandmarks.MarkLast("Show collision mesh", ShowCollisionTip);
                    if (newVis != vis) ShowRenderer(mr, newVis, ToggleCollisionUndo);
                }

                // Assign to root button
                if (mesh != null && (rootCollider == null || rootCollider.sharedMesh != mesh)
                    && UiActions.Row("Assign", "Put this mesh on the root's MeshCollider. One Undo step.", UiTheme.RowButtonWidth, UiRole.Apply))
                    AssignCollisionToRoot(mesh, colGo.transform);
            }
        }

        void DrawCollisionActions(List<GameObject> colObjects, MeshCollider rootCollider)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                // Add MeshCollider from first _COL child
                if (rootCollider == null && colObjects.Count > 0
                    && UiActions.Button("Add MeshCollider to Root", "Add a MeshCollider to the root with the first collision mesh of the list above. One Undo step.", UiRole.Apply))
                {
                    var firstCol = colObjects[0];
                    var colMf = firstCol.GetComponent<MeshFilter>();
                    if (colMf != null && colMf.sharedMesh != null)
                        AssignCollisionToRoot(colMf.sharedMesh, firstCol.transform);
                }

                // Use LOD0 mesh as collision (if no _COL exists)
                if (rootCollider == null && colObjects.Count == 0
                    && UiActions.Button("Use LOD0 as Collider", "Add a MeshCollider to the root with LOD0's mesh: the model has no collision mesh. A lighter one is made in the tab Collision. One Undo step.",
                        UiRole.Apply, Lod0AsColliderBlockedBy(ctx)))
                    UseLod0AsCollider();

                // Disable all COL renderers
                var shown = colObjects.Select(go => go != null ? go.GetComponent<MeshRenderer>() : null).Where(mr => mr != null && mr.enabled).ToList();
                if (shown.Count > 0
                    && UiActions.Button("Hide Collision Meshes", "Turn off the renderers of the collision meshes: they are for physics only. One Undo step.", UiRole.Apply))
                    foreach (var mr in shown) ShowRenderer(mr, false, "Hide COL");
            }
        }

        // Collision nodes off the root's placement: their collider cannot go on the root. When the
        // model is an FBX, they can be put at the root's placement: in sidecar mode through the
        // sidecar on every import (the file is left as it is), otherwise in the FBX itself.
        static void DrawCollisionOffsetBake(Transform root, List<GameObject> colObjects)
        {
            string fbxPath = ModelFbxPath(root);
            bool sidecar = PostprocessorDefineManager.IsEnabled();
            if (fbxPath != null) DrawSidecarCollisionPlacement(fbxPath);

            var offset = colObjects.Where(c => c != null && MeshNaming.IsCollision(c.name) && c.GetComponent<MeshFilter>() != null
                && LodHierarchy.OffsetFromRoot(root, c.transform) != null).ToList();
            if (offset.Count == 0) return;
            string way = sidecar ? "or move it to the model's origin with the button below (the FBX is left as it is)." : "or move it to the model's origin in the FBX with the button below.";
            UiStatus.Message(UiState.Warning, $"{string.Join(", ", offset.Select(c => c.name))} sit{(offset.Count == 1 ? "s" : "")} away from the model's origin: "
                + "on the root's MeshCollider such a mesh would land elsewhere. Give the collision node its own collider (Cleanup does), " + way);
            if (fbxPath != null) DrawCollisionPlacementButton(fbxPath, sidecar);
        }

        // The FBX the root is an instance of, or null.
        static string ModelFbxPath(Transform root)
        {
            var source = PrefabUtility.GetCorrespondingObjectFromOriginalSource(root.gameObject);
            string path = source != null ? AssetDatabase.GetAssetPath(source) : null;
            return !string.IsNullOrEmpty(path) && path.EndsWith(".fbx", System.StringComparison.OrdinalIgnoreCase) ? path : null;
        }

        // Sidecar mode puts the collision at the root on import; otherwise it is baked into the FBX. Both load the prefabs of
        // the model and write files: never inside the drawing of the tab, nor while a job writes the same model.
        static void DrawCollisionPlacementButton(string fbxPath, bool sidecar)
        {
            if (sidecar)
            {
                if (UiActions.Button("Move Collision to Model Origin on Import",
                        "Puts each such collision object at the model's origin on every import, its mesh where it lies. "
                        + "The FBX file is left as it is; the list is kept beside it.", UiRole.Apply, UiJob.BusyReason))
                    AfterThisEvent(() => CollisionRootPlacement.PlaceInSidecar(fbxPath));
                return;
            }
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            if (UiActions.Button("Move Collision to Model Origin in FBX",
                    "Puts each such collision object at the model's origin in the FBX itself, its mesh where it lies. Asks before it replaces the file, "
                    + "and checks the new one with a trial import first.", UiRole.Overwrite, UiJob.BusyReason))
                AfterThisEvent(() =>
                {
                    foreach (string path in FbxCollisionPlacement.Approved(new List<string> { fbxPath })) FbxCollisionPlacement.BakeOffsets(path);
                });
#endif
        }

        // The collision nodes the sidecar puts at the root's placement, with a way back.
        static void DrawSidecarCollisionPlacement(string fbxPath)
        {
            var placed = SidecarStore.CollisionAtRoot(fbxPath);
            if (placed.Count == 0) return;
            using (new EditorGUILayout.HorizontalScope())
            {
                UiStatus.Line(UiState.Ok, $"Moved to the model's origin on import: {string.Join(", ", placed.Select(CollisionHierarchyAnalyzer.NodeName))}");
                if (UiActions.Row("Put Back", "Takes them off the list and imports the model again: they are back where the FBX puts them.",
                        UiTheme.RowButtonWidth, UiRole.Danger, UiJob.BusyReason))
                    AfterThisEvent(() => CollisionRootPlacement.ClearSidecar(fbxPath));
            }
        }

        /// <summary>Why LOD0 cannot be the root's collider: one collider takes one mesh. Null when it can.</summary>
        internal static string Lod0AsColliderBlockedBy(UvToolContext ctx)
        {
            int meshes = ctx.MeshEntries.Count(e => e.lodIndex == 0);
            if (meshes == 0) return "LOD0 has no mesh.";
            return meshes == 1 ? null : $"LOD0 has {meshes} meshes and one collider takes one: make the collision in the tab Collision.";
        }

        // The mesh of the file or of the scene edit, never a tab's working copy: that one goes with the tab's result, and the
        // collider would be left without a mesh. A scene edit is named to the save, which puts the file's mesh back on it.
        void UseLod0AsCollider()
        {
            var lod0 = ctx.MeshEntries.Find(e => e.lodIndex == 0);
            if (lod0 == null) return;
            var collider = AssignCollisionToRoot(lod0.Baseline, lod0.renderer != null ? lod0.renderer.transform : null);
            if (collider != null && lod0.sceneEditMesh != null) FbxSceneSaveGuard.TrackCollider(collider, lod0.fbxMesh, lod0.sceneEditMesh);
        }

        // A mesh from a node off the root's placement is refused: on the root it would land elsewhere.
        MeshCollider AssignCollisionToRoot(Mesh mesh, Transform from)
        {
            if (ctx.LodGroup == null || mesh == null) return null;
            var collider = LodHierarchy.AssignCollider(ctx.LodGroup.gameObject, mesh, from);
            if (collider != null) UvtLog.Info($"Assigned collision mesh: {mesh.name}");
            requestRepaint?.Invoke();
            return collider;
        }

        // ═══════════════════════════════════════════════════════════
        // Mesh info section
        // ═══════════════════════════════════════════════════════════

        void DrawMeshInfo()
        {
            if (ctx.MeshEntries == null || ctx.MeshEntries.Count == 0) return;
            if (!Section("MeshInfo", "Mesh Sizes", false, Meshes(ctx.MeshEntries.Count))) return;

            int lodCount = ctx.LodCount;
            for (int li = 0; li < lodCount; li++)
            {
                var entries = ctx.ForLod(li);
                if (entries.Count == 0) continue;

                int totalVerts = 0, totalTris = 0;
                foreach (var e in entries)
                {
                    Mesh m = e.originalMesh ?? e.fbxMesh;
                    if (m == null) continue;
                    totalVerts += m.vertexCount;
                    totalTris += MeshHygieneUtility.GetTriangleCount(m);
                }

                UiStatus.Note($"LOD{li}: {Meshes(entries.Count)}, {UiNumber.Count(totalVerts)} vertices, {UiNumber.Count(totalTris)} triangles");
            }
        }

        // ═══════════════════════════════════════════════════════════
        // Edge report
        // ═══════════════════════════════════════════════════════════

        void DrawUnreadMeshes()
        {
            var unread = preview.UnreadMeshes;
            if (unread.Count == 0) return;
            UiStatus.Line(UiState.Warning, $"{Meshes(unread.Count)} not checked: {string.Join(", ", unread)}. " +
                "Turn on Read/Write in the FBX's import settings.", "Unity gave no access to the points and faces of these meshes.");
        }

        void DrawEdgeReportSection()
        {
            if (!Section("EdgeReport", "Edges Found", true, Meshes(preview.EdgeReports.Count))) return;

            foreach (var er in preview.EdgeReports)
            {
                var r = er.report;
                var parts = new List<string>();
                if (r.borderEdges > 0) parts.Add($"{UiNumber.Count(r.borderEdges)} open");
                if (r.uvSeamEdges > 0) parts.Add($"{UiNumber.Count(r.uvSeamEdges)} UV seam");
                if (r.hardEdges > 0) parts.Add($"{UiNumber.Count(r.hardEdges)} hard");
                if (r.nonManifoldEdges > 0) parts.Add($"{UiNumber.Count(r.nonManifoldEdges)} non-manifold");
                if (r.uvFoldoverEdges > 0) parts.Add($"{UiNumber.Count(r.uvFoldoverEdges)} UV foldover");

                var state = r.nonManifoldEdges > 0 || r.uvFoldoverEdges > 0 ? UiState.Warning : UiState.Ok;
                string info = parts.Count > 0 ? ": " + string.Join(", ", parts) : ", all inside the surface";
                UiStatus.Line(state, $"{er.meshName}: {UiNumber.Count(r.totalEdges)} edges{info}");
            }
            DrawUnreadMeshes();
        }

        // ═══════════════════════════════════════════════════════════
        // Problem summary
        // ═══════════════════════════════════════════════════════════

        // What a mesh holds, in Cleanup's words for the same problems.
        static string ProblemWords(PrefabBuilderPreview.ProblemSummary found)
        {
            var parts = new List<string>();
            if (found.DegenerateTris > 0) parts.Add(Count(found.DegenerateTris, "degenerate tri", "degenerate tris"));
            if (found.UnusedVerts > 0) parts.Add(Count(found.UnusedVerts, "unused vertex", "unused vertices"));
            if (found.FalseSeamVerts > 0) parts.Add(Count(found.FalseSeamVerts, "false seam", "false seams"));
            if (found.SmallFaces > 0) parts.Add(Count(found.SmallFaces, "tiny face", "tiny faces"));
            if (found.ShortEdges > 0) parts.Add(Count(found.ShortEdges, "short edge", "short edges"));
            return string.Join(", ", parts);
        }

        void DrawProblemSummarySection()
        {
            var problems = preview.Problems;
            bool allRead = preview.UnreadMeshes.Count == 0;
            if (!Section("Problems", "Problems Found", true, problems.Count == 0 && allRead ? "none" : Meshes(problems.Count))) return;

            DrawUnreadMeshes();
            if (problems.Count == 0)
            {
                if (allRead) UiStatus.Line(UiState.Ok, "No problems found.");
                return;
            }

            foreach (var ps in problems)
                UiStatus.Line(ps.DegenerateTris > 0 ? UiState.Error : UiState.Warning, $"{ps.MeshName}: {ProblemWords(ps)}");
            // Tiny faces and short edges are no fault a repair takes out: only the 3D program knows if they are meant.
            if (problems.Any(ps => ps.DegenerateTris > 0 || ps.UnusedVerts > 0 || ps.FalseSeamVerts > 0)) DrawOpenCleanup(RepairMeshes, "Mesh Data");
        }

        // ═══════════════════════════════════════════════════════════
        // Edge legend (shown when Edge mode is active)
        // ═══════════════════════════════════════════════════════════

        void DrawEdgeLegend()
        {
            if (previewMode != PreviewMode.EdgeWireframe && previewMode != PreviewMode.ProblemAreas)
                return;

            if (previewMode == PreviewMode.ProblemAreas) DrawProblemThresholds();
            if (!Section("Legend", "Colours", true)) return;

            if (previewMode == PreviewMode.EdgeWireframe)
            {
                DrawLegendItem(PrefabBuilderPalette.Border, "Open edge");
                DrawLegendItem(PrefabBuilderPalette.UvSeam, "UV seam");
                DrawLegendItem(PrefabBuilderPalette.HardEdge, "Hard edge");
                DrawLegendItem(PrefabBuilderPalette.NonManifold, "Non-manifold");
                DrawLegendItem(PrefabBuilderPalette.UvFoldover, "UV foldover");
                DrawLegendItem(PrefabBuilderPalette.Interior, "Inside the surface");
            }
            else
            {
                DrawLegendItem(PrefabBuilderPalette.Degenerate, "Degenerate tri");
                DrawLegendItem(PrefabBuilderPalette.SmallFace, $"Tiny face (≤ {UiNumber.Of(MaxFaceArea, "G3")} m²)");
                DrawLegendItem(PrefabBuilderPalette.ShortEdge, $"Short edge (≤ {UiNumber.Of(MaxEdgeLength, "G3")} m)");
                DrawLegendItem(PrefabBuilderPalette.Weld, "False seam");
                DrawLegendItem(PrefabBuilderPalette.UnusedVertex, "Unused vertex (dot)");
                DrawLegendItem(PrefabBuilderPalette.Healthy, "No problem");
            }
        }

        // The Problems preview's thresholds (the Zero Area Faces / Zero Length Edges of a DCC's
        // cleanup), remembered per user; a change re-runs the preview, once the number is typed.
        const string MaxFaceAreaPref = "MeshLab.PrefabBuilder.MaxFaceArea", MaxEdgeLengthPref = "MeshLab.PrefabBuilder.MaxEdgeLength";
        static float MaxFaceArea => EditorPrefs.GetFloat(MaxFaceAreaPref, ModelRequirements.Default.maxFaceArea);
        static float MaxEdgeLength => EditorPrefs.GetFloat(MaxEdgeLengthPref, ModelRequirements.Default.maxEdgeLength);

        void DrawProblemThresholds()
        {
            EditorGUI.BeginChangeCheck();
            float area = Mathf.Max(0f, UiFields.DelayedFloat("Tiny face ≤ (m²)", "A face with less area is tiny: the Problems preview marks it.", MaxFaceArea));
            float length = Mathf.Max(0f, UiFields.DelayedFloat("Short edge ≤ (m)", "An edge shorter than this is short: the Problems preview marks it.", MaxEdgeLength));
            if (!EditorGUI.EndChangeCheck()) return;
            EditorPrefs.SetFloat(MaxFaceAreaPref, area);
            EditorPrefs.SetFloat(MaxEdgeLengthPref, length);
            SetPreview(PreviewMode.ProblemAreas);
        }

        static void DrawLegendItem(Color color, string label)
        {
            using (new EditorGUILayout.HorizontalScope())
                UiStatus.Swatch(color, label, small: true);
        }

        // ═══════════════════════════════════════════════════════════
        // Scene integration
        // ═══════════════════════════════════════════════════════════

        public void OnSceneGUI(SceneView sv)
        {
            if (previewMode == PreviewMode.EdgeWireframe && preview != null && preview.HasEdgeOverlays)
            {
                preview.DrawEdgeWireframe(sv);
            }

            if (previewMode == PreviewMode.ProblemAreas && preview != null && preview.HasUnusedVertOverlays)
            {
                preview.DrawUnusedVertexDots();
            }
        }

        // ── Shared 3D canvas: the LOD meshes as the hub shows them, plus the edge and
        // problem overlays of the active scene preview mode. ──

        public bool Get3DContent(List<MeshViewport3D.Item> items) => false;

        public void OnDraw3D(MeshViewport3D view)
        {
            if (preview == null) return;
            if (previewMode == PreviewMode.EdgeWireframe && preview.HasEdgeOverlays) preview.DrawEdgeWireframe(view);
            if (previewMode == PreviewMode.ProblemAreas && preview.HasUnusedVertOverlays) preview.DrawUnusedVertexDots(view);
        }

        // The edges and the dots are the shown level's: another level over the canvas, and the Scene view draws them again.
        void IUvToolPreviewLod.OnPreviewLodPicked(int lod)
        {
            if (previewMode != PreviewMode.None) SceneView.RepaintAll();
        }

        // ── Unused interface methods ──

        public void OnDrawToolbarExtra() { }
        public void OnDrawStatusBar() { }
        public void OnDrawCanvasOverlay(UvCanvasView canvas, float cx, float cy, float sz) { }

        public IEnumerable<UvCanvasView.FillModeEntry> GetFillModes()
        {
            yield break;
        }
    }
}
