// PrefabBuilderTool.cs — Prefab Builder tool (IUvTool tab).
// Provides 3D scene preview of mesh channels, edge topology, and problem areas.
// PR #1: preview modes only. PR #2: cleanup scan/fix migration. PR #3: LOD + collision management.

using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEditor;
using UnityEditor.SceneManagement;

namespace SashaRX.UnityMeshLab
{
    [MeshLabTool("prefab_builder", MeshLabLibraries.Simplification, MeshLabLibraries.Hierarchy, MeshLabLibraries.Assets, MeshLabLibraries.Collision)]
    public class PrefabBuilderTool : IUvTool, IUvTool3D, IUvToolFbxExport, IUvToolAssetLifecycle
    {
        UvToolContext ctx;
        UvCanvasView canvas;
        System.Action requestRepaint;

        // ── Identity ──
        public string ToolName  => "Prefab Builder";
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
            UV0, UV1, UV2, UV3, UV4, UV5, UV6, UV7,
            EdgeWireframe,
            ProblemAreas
        }

        PreviewMode previewMode = PreviewMode.None;
        PrefabBuilderPreview preview;

        // ── Hierarchy editing state ──
        Dictionary<int, string> pendingNames; // instanceID → edited name

        // ── Split/Merge state ──
        List<MeshSplitMerge.SplitCandidate> splitCandidates;
        List<MeshSplitMerge.MergeGroup> mergeCandidates;

        // ── Build pipeline state ──
        bool editInPrefabStage;
        int buildLodCount = 2;
        float[] buildLodRatios = { 0.5f, 0.25f, 0.125f, 0.0625f };
        float buildTargetError = 0.2f;
        float buildUv2Weight = 20f;
        float buildNormalWeight = 1f;
        bool buildLockBorder = false;
        List<BuildValidator.Issue> buildIssues;
        Dictionary<BuildValidator.IssueGroup, bool> buildIssueFoldouts =
            new Dictionary<BuildValidator.IssueGroup, bool>();

        // ── Edge report cache ──
        struct MeshEdgeReport
        {
            public string meshName;
            public EdgeAnalyzer.EdgeReport report;
        }
        List<MeshEdgeReport> edgeReports;

        // ── Problem scan cache ──
        struct ProblemSummary
        {
            public string meshName;
            public int degenerateTris;
            public int unusedVerts;
            public int falseSeamVerts;
            public int smallFaces;
            public int shortEdges;
        }
        List<ProblemSummary> problemSummaries;

        // ── Lifecycle ──

        public void OnActivate(UvToolContext ctx, UvCanvasView canvas)
        {
            this.ctx = ctx;
            this.canvas = canvas;
            if (preview == null) preview = new PrefabBuilderPreview();
            pendingNames = new Dictionary<int, string>();
        }

        public void OnDeactivate()
        {
            preview?.Dispose();
            preview = null;
            previewMode = PreviewMode.None;
        }

        public void OnRefresh()
        {
            preview?.Restore();
            previewMode = PreviewMode.None;
            edgeReports = null;
            problemSummaries = null;
            pendingNames?.Clear();
            splitCandidates = null;
            mergeCandidates = null;
            buildIssues = null;
        }

        // ── UI: Sidebar ──

        public void OnDrawSidebar()
        {
            EditorGUILayout.Space(4);

            if (ctx == null || (ctx.LodGroup == null && !ctx.StandaloneMesh))
            {
                EditorGUILayout.HelpBox(
                    "Select a GameObject with LODGroup or MeshRenderer.",
                    MessageType.Info);
                return;
            }

            DrawPreviewModeToolbar();
            DrawHierarchySection();
            DrawLodManagementSection();
            DrawBuildPipelineSection();
            DrawCollisionSection();
            DrawSplitMergeSection();
            DrawMeshInfo();

            if (edgeReports != null)
                DrawEdgeReportSection();

            if (problemSummaries != null)
                DrawProblemSummarySection();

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
            int chosen = EditorGUILayout.Popup("Scene Preview", Mathf.Max(0, current), PreviewLabels);
            if (chosen != current && chosen >= 0) SetPreview(PreviewModes[chosen].mode);
        }

        void SetPreview(PreviewMode mode)
        {
            preview.Restore();
            previewMode = mode;
            edgeReports = null;
            problemSummaries = null;
            if (mode != PreviewMode.None) ActivateCurrentPreview();
            SceneView.RepaintAll();
            requestRepaint?.Invoke();
        }

        // A section header whose open state is remembered per user; the summary shows on the header line.
        static bool Section(string key, string title, bool openByDefault, string summary = null)
        {
            string pref = "MeshLab.PrefabBuilder." + key;
            bool open = EditorPrefs.GetBool(pref, openByDefault);
            EditorGUILayout.Space(4);
            string label = string.IsNullOrEmpty(summary) ? title : $"{title}  —  {summary}";
            bool now = EditorGUILayout.Foldout(open, label, true, EditorStyles.foldoutHeader);
            if (now != open) EditorPrefs.SetBool(pref, now);
            return now;
        }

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
                case PreviewMode.UV4: case PreviewMode.UV5:
                case PreviewMode.UV6: case PreviewMode.UV7:
                    int channel = previewMode - PreviewMode.UV0;
                    preview.ActivateUvPreview(ctx, channel);
                    break;
                case PreviewMode.EdgeWireframe:
                    preview.BuildEdgeOverlays(ctx);
                    BuildEdgeReports();
                    break;
                case PreviewMode.ProblemAreas:
                    preview.ActivateProblemPreview(ctx, MaxFaceArea, MaxEdgeLength);
                    BuildProblemSummaries();
                    break;
            }
        }

        // ═══════════════════════════════════════════════════════════
        // Hierarchy section with inline name editing
        // ═══════════════════════════════════════════════════════════

        void DrawHierarchySection()
        {
            if (!Section("Hierarchy", "Hierarchy", true)) return;

            if (ctx.LodGroup == null && !ctx.StandaloneMesh) return;

            Transform root = ctx.LodGroup != null ? ctx.LodGroup.transform : null;
            if (root == null) return;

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

                        int lodIdx = GetLodIndexFromName(gc.name);
                        int verts = gcMesh.vertexCount;
                        int tris = MeshHygieneUtility.GetTriangleCount(gcMesh);
                        string suffix = lodIdx >= 0
                            ? $"LOD{lodIdx}  {verts:N0}v / {tris:N0}t"
                            : $"{verts:N0}v / {tris:N0}t";
                        DrawEditableName(gc.gameObject, suffix, 2);
                        drawn.Add(gc.gameObject);
                    }
                }
                else if (childMf != null && childMf.sharedMesh != null)
                {
                    // Direct mesh child (no container)
                    Mesh mesh = childMf.sharedMesh;
                    int lodIdx = GetLodIndexFromName(child.name);
                    int verts = mesh.vertexCount;
                    int tris = MeshHygieneUtility.GetTriangleCount(mesh);
                    string suffix = lodIdx >= 0
                        ? $"LOD{lodIdx}  {verts:N0}v / {tris:N0}t"
                        : $"{verts:N0}v / {tris:N0}t";
                    DrawEditableName(child.gameObject, suffix, 1);
                    drawn.Add(child.gameObject);
                }
            }

            // Collision objects
            foreach (var colGo in colSet)
            {
                if (colGo == null) continue;
                var mf = colGo.GetComponent<MeshFilter>();
                Mesh mesh = mf != null ? mf.sharedMesh : null;
                int cverts = mesh != null ? mesh.vertexCount : 0;
                string suffix = $"COL  {cverts:N0}v";
                DrawEditableName(colGo, suffix, 1);
            }

            // Apply / Normalize buttons
            EditorGUILayout.Space(4);
            EditorGUILayout.BeginHorizontal();

            bool hasPending = pendingNames != null && pendingNames.Count > 0;
            var bgc = GUI.backgroundColor;

            GUI.backgroundColor = new Color(0.4f, 0.8f, 0.4f);
            GUI.enabled = hasPending;
            if (GUILayout.Button($"Apply Names ({(hasPending ? pendingNames.Count : 0)})", GUILayout.Height(22)))
                ApplyPendingNames();
            GUI.enabled = true;

            GUI.backgroundColor = new Color(0.7f, 0.4f, 0.95f);
            if (GUILayout.Button("Normalize", GUILayout.Height(22)))
                NormalizeHierarchy();

            GUI.backgroundColor = bgc;
            EditorGUILayout.EndHorizontal();

            // Warnings
            if (MeshHygieneUtility.HasLodOrColSuffix(root.name))
                EditorGUILayout.HelpBox("Root name has LOD/COL suffix.", MessageType.Warning);

            var rootMf = root.GetComponent<MeshFilter>();
            if (rootMf != null && rootMf.sharedMesh != null)
                EditorGUILayout.HelpBox("Root has mesh — should be empty pivot.", MessageType.Warning);

            // Scale warnings
            if (root.localScale != Vector3.one)
                EditorGUILayout.HelpBox(
                    $"Root scale: {root.localScale} — should be (1,1,1). Click Normalize to fix.",
                    MessageType.Warning);
            foreach (Transform child in root)
            {
                if (child.localScale != Vector3.one)
                {
                    EditorGUILayout.HelpBox(
                        $"{child.name}: scale {child.localScale} — not normalized.",
                        MessageType.Warning);
                    break; // show only first to avoid spam
                }
            }
        }

        static int GetLodIndexFromName(string name) => MeshNaming.LodIndex(name);

        void DrawEditableName(GameObject go, string suffix, int indent)
        {
            if (go == null) return;
            int id = go.GetInstanceID();

            // Get current editing value or actual name
            if (!pendingNames.TryGetValue(id, out string editName))
                editName = go.name;

            EditorGUILayout.BeginHorizontal();

            // Tree indent with visual connector
            if (indent > 0)
            {
                GUILayout.Space(indent * 16);
                var lineRect = EditorGUILayout.GetControlRect(false, 18, GUILayout.Width(12));
                if (Event.current.type == EventType.Repaint)
                {
                    var c = new Color(0.5f, 0.5f, 0.5f, 0.5f);
                    // Vertical line
                    EditorGUI.DrawRect(new Rect(lineRect.x, lineRect.y, 1, lineRect.height), c);
                    // Horizontal connector
                    EditorGUI.DrawRect(new Rect(lineRect.x, lineRect.y + lineRect.height * 0.5f, 10, 1), c);
                }
            }

            // Editable name field
            string newName = EditorGUILayout.TextField(editName, GUILayout.MinWidth(80));
            if (newName != editName)
            {
                if (newName != go.name)
                    pendingNames[id] = newName;
                else
                    pendingNames.Remove(id);
            }

            // Suffix label (LOD0, COL, etc.)
            EditorGUILayout.LabelField(suffix, EditorStyles.miniLabel, GUILayout.Width(150));

            // Changed indicator
            if (pendingNames.ContainsKey(id))
            {
                var r = EditorGUILayout.GetControlRect(false, 14, GUILayout.Width(14));
                EditorGUI.DrawRect(new Rect(r.x + 2, r.y + 2, 10, 10), new Color(1f, 0.7f, 0.2f));
            }

            EditorGUILayout.EndHorizontal();
        }

        void ApplyPendingNames()
        {
            if (pendingNames == null || pendingNames.Count == 0) return;

            Undo.SetCurrentGroupName("Prefab Builder: Rename");
            int group = Undo.GetCurrentGroup();

            foreach (var kvp in pendingNames)
            {
                var go = EditorUtility.InstanceIDToObject(kvp.Key) as GameObject;
                if (go == null || go.name == kvp.Value) continue;

                Undo.RecordObject(go, "Rename");
                UvtLog.Info($"Renamed: {go.name} -> {kvp.Value}");
                go.name = kvp.Value;
            }

            Undo.CollapseUndoOperations(group);
            pendingNames.Clear();


            // Refresh context since names changed
            if (ctx.LodGroup != null) ctx.Refresh(ctx.LodGroup);
            requestRepaint?.Invoke();
        }

        void NormalizeHierarchy()
        {
            if (ctx.LodGroup == null) return;

            Undo.SetCurrentGroupName("Prefab Builder: Normalize");
            int group = Undo.GetCurrentGroup();

            var root = ctx.LodGroup.transform;
            string baseName = UvToolContext.ExtractGroupKey(root.name);
            if (string.IsNullOrEmpty(baseName)) baseName = root.name;

            // Sanitize root name
            if (MeshHygieneUtility.HasInvalidChars(root.name))
            {
                string sanitized = MeshHygieneUtility.SanitizeName(root.name);
                Undo.RecordObject(root.gameObject, "Sanitize Root");
                root.name = sanitized;
                baseName = UvToolContext.ExtractGroupKey(sanitized);
            }

            // Strip LOD/COL suffix from root
            if (MeshHygieneUtility.HasLodOrColSuffix(root.name))
            {
                Undo.RecordObject(root.gameObject, "Strip Root Suffix");
                root.name = baseName;
            }

            // Move root mesh to child if root has mesh
            var rootMf = root.GetComponent<MeshFilter>();
            if (rootMf != null && rootMf.sharedMesh != null)
            {
                var rootMr = root.GetComponent<MeshRenderer>();
                var lod0Child = new GameObject(baseName + "_LOD0");
                Undo.RegisterCreatedObjectUndo(lod0Child, "Move Root Mesh");
                lod0Child.transform.SetParent(root, false);

                var newMf = lod0Child.AddComponent<MeshFilter>();
                newMf.sharedMesh = rootMf.sharedMesh;
                if (rootMr != null)
                {
                    var newMr = lod0Child.AddComponent<MeshRenderer>();
                    newMr.sharedMaterials = UvToolHub.OriginalPreviewMaterials(rootMr, forAssetWrite: true);
                    newMr.shadowCastingMode = rootMr.shadowCastingMode;
                    newMr.receiveShadows = rootMr.receiveShadows;
                    GameObjectUtility.SetStaticEditorFlags(lod0Child,
                        GameObjectUtility.GetStaticEditorFlags(root.gameObject));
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

                // If children already have valid _LOD{N} suffixes, just ensure suffix is correct
                bool hasExistingLodNames = false;
                foreach (var (t, _) in meshChildren)
                {
                    if (System.Text.RegularExpressions.Regex.IsMatch(
                        t.name, @"_LOD\d+$",
                        System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                    {
                        hasExistingLodNames = true;
                        break;
                    }
                }

                if (hasExistingLodNames)
                {
                    // Multi-mesh LODs: preserve names, only fix missing LOD suffix.
                    // Don't renumber — existing suffixes reflect the intended LOD level.
                    foreach (var (t, _) in meshChildren)
                    {
                        if (!System.Text.RegularExpressions.Regex.IsMatch(
                            t.name, @"_LOD\d+$",
                            System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                        {
                            // No LOD suffix — add _LOD0 as default
                            Undo.RecordObject(t.gameObject, "Add LOD Suffix");
                            t.name = t.name + "_LOD0";
                        }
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
                    string sanitized = MeshHygieneUtility.SanitizeName(child.name);
                    Undo.RecordObject(child.gameObject, "Sanitize Name");
                    child.name = sanitized;
                }
            }

            // Normalize scale: bake non-identity transforms into mesh vertices.
            // Common issue: FBX imported at scale 0.01 with 100x compensating
            // scale on nodes, or vice versa. Bake into verts → set scale to 1,1,1.
            NormalizeChildScales(root);

            // Group multi-mesh LODs into container nodes by mesh group key.
            // e.g. TubBig2_m_WoodenBoxes_LOD0 + _LOD1 → container "TubBig2_m_WoodenBoxes"
            GroupMeshChildrenByMaterial(root);

            // Rebuild LODGroup from hierarchy naming
            RebuildLodGroupFromNames();

            Undo.CollapseUndoOperations(group);
            pendingNames?.Clear();

            ctx.Refresh(ctx.LodGroup);
            requestRepaint?.Invoke();
            UvtLog.Info("Normalized hierarchy.");
        }

        /// <summary>
        /// Group direct mesh children into container nodes by mesh group key.
        /// When multiple meshes share the same base name (e.g. TubBig2_m_WoodenBoxes_LOD0,
        /// TubBig2_m_WoodenBoxes_LOD1), they are moved under a container node named
        /// with the group key (TubBig2_m_WoodenBoxes). Single-mesh groups stay flat.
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
            int containerCount = 0;

            foreach (var kvp in groups)
            {
                if (kvp.Value.Count <= 1) continue;
                if (kvp.Key == rootBase && groups.Count == 1) continue; // single group = keep flat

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
                    child.localPosition = Vector3.zero;
                    child.localRotation = Quaternion.identity;
                    child.localScale = Vector3.one;
                }
            }

            if (containerCount > 0)
                UvtLog.Info($"Created {containerCount} mesh group container(s).");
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

            // Process each direct child: bake rootScale * childLocal into mesh, reset to identity
            foreach (Transform child in root)
            {
                var mf = child.GetComponent<MeshFilter>();
                if (mf == null || mf.sharedMesh == null) continue;

                bool childHasTransform = child.localPosition != Vector3.zero ||
                                         child.localRotation != Quaternion.identity ||
                                         child.localScale != Vector3.one;

                if (!rootHasScale && !childHasTransform)
                    continue;

                if (!mf.sharedMesh.isReadable)
                {
                    UvtLog.Warn($"Cannot normalize transform on '{child.name}' — mesh not readable.");
                    continue;
                }

                // Combined matrix: root scale * child local transform
                Matrix4x4 combined = rootHasScale
                    ? rootScaleMatrix * Matrix4x4.TRS(child.localPosition, child.localRotation, child.localScale)
                    : Matrix4x4.TRS(child.localPosition, child.localRotation, child.localScale);

                BakeMatrixIntoMesh(mf, combined);

                if (childHasTransform)
                {
                    Undo.RecordObject(child, "Normalize Transform");
                    child.localPosition = Vector3.zero;
                    child.localRotation = Quaternion.identity;
                    child.localScale = Vector3.one;
                }

                UvtLog.Info($"Normalized transform on '{child.name}' → identity");
            }

            // If root had mesh (shouldn't happen after earlier normalization), bake it too
            if (rootHasScale)
            {
                var rootMf = root.GetComponent<MeshFilter>();
                if (rootMf != null && rootMf.sharedMesh != null && rootMf.sharedMesh.isReadable)
                    BakeMatrixIntoMesh(rootMf, rootScaleMatrix);

                Undo.RecordObject(root, "Normalize Root Scale");
                root.localScale = Vector3.one;
                UvtLog.Info($"Normalized root scale → (1,1,1)");
            }
        }

        static void BakeMatrixIntoMesh(MeshFilter mf, Matrix4x4 matrix)
        {
            var mesh = mf.sharedMesh;
            if (mesh == null || !mesh.isReadable) return;

            // Clone if it's an asset-backed mesh, baked before Undo learns of it: a redo brings the
            // copy back as it was registered, so it must already hold the baked vertices.
            if (!string.IsNullOrEmpty(UnityEditor.AssetDatabase.GetAssetPath(mesh)))
            {
                mesh = Object.Instantiate(mesh);
                mesh.name = mf.sharedMesh.name;
                MeshTransform.BakeMatrix(mesh, matrix);
                // The copy exists only in the scene: Undo takes it away again with the assignment.
                Undo.RegisterCreatedObjectUndo(mesh, "Bake Transform");
                Undo.RecordObject(mf, "Bake Transform");
                mf.sharedMesh = mesh;
                return;
            }
            MeshTransform.BakeMatrix(mesh, matrix);
        }

        // Every renderer below the root named _LOD{n} (meshes can sit inside group
        // containers): a compact slot list, transitions 1.0 → 0.01.
        void RebuildLodGroupFromNames()
            => LodHierarchy.RebuildFromNames(ctx.LodGroup, recursive: true, keepEmptySlots: false, LodHierarchy.Transitions.Linear);

        // ═══════════════════════════════════════════════════════════
        // Build Pipeline section: Open Prefab → Generate LODs (with
        // progressive scaleInLightmap) → Validate → Save FBX.
        // ═══════════════════════════════════════════════════════════

        void DrawBuildPipelineSection()
        {
            if (!Section("Build", "Build Pipeline", false)) return;

            if (ctx.LodGroup == null)
            {
                EditorGUILayout.HelpBox("No LODGroup selected.", MessageType.Info);
                return;
            }

            DrawBuildOpenPrefab();
            EditorGUILayout.Space(6);
            DrawBuildGenerateLods();
            EditorGUILayout.Space(6);
            DrawBuildValidate();
            EditorGUILayout.Space(6);
            EditorGUILayout.LabelField("Save using the shared footer below.", EditorStyles.miniLabel);
        }

        void DrawBuildOpenPrefab()
        {
            EditorGUILayout.LabelField("Open Prefab", EditorStyles.miniBoldLabel);

            var stage = PrefabStageUtility.GetCurrentPrefabStage();
            bool inStage = stage != null;
            editInPrefabStage = inStage;

            bool desired = EditorGUILayout.Toggle("Edit in isolated Prefab Stage", editInPrefabStage);

            string prefabPath = ResolvePrefabPathForEdit();
            using (new EditorGUI.DisabledScope(string.IsNullOrEmpty(prefabPath) && !inStage))
            {
                string label = desired == inStage
                    ? (inStage ? "Reload Prefab Stage" : "Open / Focus Prefab")
                    : (desired ? "Open Prefab Stage" : "Return to Main Stage");
                if (GUILayout.Button(label, GUILayout.Height(22)))
                    ApplyPrefabStage(desired, prefabPath, inStage);
            }

            if (inStage)
                EditorGUILayout.LabelField($"Stage: {System.IO.Path.GetFileName(stage.assetPath)}", EditorStyles.miniLabel);
            else if (!string.IsNullOrEmpty(prefabPath))
                EditorGUILayout.LabelField($"Source: {System.IO.Path.GetFileName(prefabPath)}", EditorStyles.miniLabel);
        }

        string ResolvePrefabPathForEdit()
        {
            if (ctx.LodGroup == null) return null;
            var go = ctx.LodGroup.gameObject;
            if (PrefabUtility.IsPartOfPrefabInstance(go))
                return PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(go);
            if (PrefabUtility.IsPartOfPrefabAsset(go))
                return AssetDatabase.GetAssetPath(go);
            return null;
        }

        void ApplyPrefabStage(bool wantStage, string prefabPath, bool currentlyInStage)
        {
            if (!wantStage)
            {
                if (currentlyInStage) StageUtility.GoToMainStage();
                UvtLog.Info("[LightmapUV] Switched to main stage.");
                requestRepaint?.Invoke();
                return;
            }
            if (string.IsNullOrEmpty(prefabPath))
            {
                UvtLog.Warn("[LightmapUV] No prefab asset path resolved for current LODGroup.");
                return;
            }
            var stage = PrefabStageUtility.OpenPrefab(prefabPath);
            if (stage == null) { UvtLog.Warn($"[LightmapUV] Failed to open {prefabPath}"); return; }
            var root = stage.prefabContentsRoot;
            var lg = root != null ? root.GetComponentInChildren<LODGroup>() : null;
            if (lg != null) ctx.Refresh(lg);
            UvtLog.Info($"[LightmapUV] Opened prefab {prefabPath}");
            requestRepaint?.Invoke();
        }

        void DrawBuildGenerateLods()
        {
            EditorGUILayout.LabelField("Generate LODs", EditorStyles.miniBoldLabel);

            buildLodCount = EditorGUILayout.IntSlider("Count (new)", buildLodCount, 1, 4);
            for (int i = 0; i < buildLodCount && i < buildLodRatios.Length; i++)
            {
                float maxRatio = i == 0 ? 0.99f : buildLodRatios[i - 1] * 0.99f;
                if (maxRatio < 0.001f) maxRatio = 0.001f;
                if (buildLodRatios[i] > maxRatio) buildLodRatios[i] = maxRatio * 0.5f;
                buildLodRatios[i] = EditorGUILayout.Slider($"  LOD{i + 1} ratio", buildLodRatios[i], 0.001f, maxRatio);
            }

            buildTargetError  = EditorGUILayout.Slider("Target Error", buildTargetError, 0.001f, 0.5f);
            buildUv2Weight    = EditorGUILayout.Slider("UV2 Weight", buildUv2Weight, 0f, 500f);
            buildNormalWeight = EditorGUILayout.Slider("Normal Weight", buildNormalWeight, 0f, 10f);
            buildLockBorder   = EditorGUILayout.Toggle("Lock Border", buildLockBorder);

            var preview = new System.Text.StringBuilder("scaleInLightmap: LOD0=inherit");
            for (int i = 1; i <= buildLodCount; i++)
                preview.Append($", LOD{i}={Mathf.Pow(0.5f, i):F3}");
            EditorGUILayout.LabelField(preview.ToString(), EditorStyles.miniLabel);

            var bg = GUI.backgroundColor;
            GUI.backgroundColor = new Color(.7f, .4f, .95f);
            if (GUILayout.Button("Generate LODs", GUILayout.Height(26)))
                ExecBuildGenerateLods();
            GUI.backgroundColor = bg;
        }

        void ExecBuildGenerateLods()
        {
            int startLod = 1;
            var lods = ctx.LodGroup.GetLODs();
            for (int li = 0; li < lods.Length; li++)
                if (lods[li].renderers != null && lods[li].renderers.Length > 0)
                    startLod = li + 1;
            if (startLod == 0) startLod = 1;

            var opts = new LodPipelineOps.Options
            {
                count = buildLodCount,
                ratios = buildLodRatios,
                targetError = buildTargetError,
                uv2Weight = buildUv2Weight,
                normalWeight = buildNormalWeight,
                lockBorder = buildLockBorder,
                progressiveScaleInLightmap = true
            };
            var result = LodPipelineOps.Generate(ctx, startLod, opts);
            if (!result.ok)
            {
                UvtLog.Error($"[Build] Generate failed: {result.error}");
                return;
            }
            buildIssues = null;
            requestRepaint?.Invoke();
        }

        void DrawBuildValidate()
        {
            EditorGUILayout.LabelField("Validate", EditorStyles.miniBoldLabel);

            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("Validate", GUILayout.Height(22)))
                buildIssues = BuildValidator.Run(ctx);
            using (new EditorGUI.DisabledScope(buildIssues == null || buildIssues.Count == 0))
            {
                if (GUILayout.Button("Clear", GUILayout.Width(80), GUILayout.Height(22)))
                    buildIssues = null;
            }
            EditorGUILayout.EndHorizontal();

            if (buildIssues == null) return;
            if (buildIssues.Count == 0)
            {
                EditorGUILayout.HelpBox("No issues found.", MessageType.Info);
                return;
            }

            int blockers = buildIssues.Count(i => BuildValidator.IsBlocker(i.group));
            int warns = buildIssues.Count - blockers;
            EditorGUILayout.LabelField($"Total: {buildIssues.Count}  (blockers: {blockers}, warnings: {warns})",
                EditorStyles.miniLabel);

            foreach (BuildValidator.IssueGroup grp in System.Enum.GetValues(typeof(BuildValidator.IssueGroup)))
            {
                var inGroup = buildIssues.Where(i => i.group == grp).ToList();
                if (inGroup.Count == 0) continue;
                if (!buildIssueFoldouts.TryGetValue(grp, out var open)) open = true;
                string badge = BuildValidator.IsBlocker(grp) ? "✖" : "⚠";
                open = EditorGUILayout.Foldout(open, $"  {badge} {grp} ({inGroup.Count})", true);
                buildIssueFoldouts[grp] = open;
                if (!open) continue;
                foreach (var issue in inGroup)
                {
                    EditorGUILayout.BeginHorizontal();
                    EditorGUILayout.LabelField($"    {issue.meshName}: {issue.detail}", EditorStyles.miniLabel);
                    using (new EditorGUI.DisabledScope(issue.target == null))
                    {
                        if (GUILayout.Button("Ping", GUILayout.Width(40), GUILayout.Height(16)))
                            EditorGUIUtility.PingObject(issue.target);
                    }
                    EditorGUILayout.EndHorizontal();
                }
            }
        }

        public bool CanExportFbx => ctx != null && !UvProgress.IsActive && ctx.MeshEntries.Any(e => e.include && e.originalMesh != null);
        public void BeforeAssetWrite() => preview?.Restore();
        public void AfterAssetWrite() => OnRefresh();
        public void ExportFbx(bool overwriteSource) => ExecBuildSave(overwriteSource);

        void ExecBuildSave(bool overwriteSource)
        {
            buildIssues = BuildValidator.Run(ctx);
            var blockers = buildIssues.Where(i => BuildValidator.IsBlocker(i.group)).ToList();
            if (blockers.Count > 0)
            {
                string msg = "Fix blocking issues first:\n\n" +
                    string.Join("\n", blockers.Take(6).Select(b => $"• [{b.group}] {b.meshName}: {b.detail}"));
                if (blockers.Count > 6) msg += $"\n… +{blockers.Count - 6} more";
                EditorUtility.DisplayDialog("Build blocked", msg, "OK");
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
            if (!Section("Lods", "LOD Levels", true, ctx.LodGroup != null ? $"{ctx.LodCount} level(s)" : null)) return;

            if (ctx.LodGroup == null)
            {
                EditorGUILayout.HelpBox("No LODGroup selected.", MessageType.Info);
                return;
            }

            var lods = ctx.LodGroup.GetLODs();
            bool changed = false;

            for (int li = 0; li < lods.Length; li++)
            {
                var renderers = lods[li].renderers;
                int rendCount = 0;
                int totalVerts = 0;
                if (renderers != null)
                {
                    foreach (var r in renderers)
                    {
                        if (r == null) continue;
                        rendCount++;
                        var mf = r.GetComponent<MeshFilter>();
                        if (mf != null && mf.sharedMesh != null)
                            totalVerts += mf.sharedMesh.vertexCount;
                    }
                }

                EditorGUILayout.BeginHorizontal();

                // LOD label
                EditorGUILayout.LabelField($"LOD{li}", EditorStyles.boldLabel, GUILayout.Width(42));

                // Transition slider
                float oldTrans = lods[li].screenRelativeTransitionHeight;
                float newTrans = EditorGUILayout.Slider(oldTrans, 0.001f, 1f);
                if (Mathf.Abs(newTrans - oldTrans) > 0.0001f)
                {
                    lods[li].screenRelativeTransitionHeight = newTrans;
                    changed = true;
                }

                // Stats
                EditorGUILayout.LabelField($"{rendCount}r {totalVerts:N0}v",
                    EditorStyles.miniLabel, GUILayout.Width(80));

                // Per-row Regenerate button (LOD >= 1 only — LOD0 is the source).
                if (li > 0)
                {
                    GUI.backgroundColor = new Color(.6f, .75f, .9f);
                    if (GUILayout.Button(new GUIContent("\u21BB",
                            "Regenerate this LOD mesh from LOD0 via mesh simplifier."),
                            GUILayout.Width(22), GUILayout.Height(18)))
                    {
                        RegenerateLod(li);
                        return; // UI invalidated
                    }
                    GUI.backgroundColor = Color.white;
                }

                // Remove LOD button
                if (lods.Length > 1)
                {
                    GUI.backgroundColor = new Color(0.9f, 0.3f, 0.3f);
                    if (GUILayout.Button("X", GUILayout.Width(22), GUILayout.Height(18)))
                    {
                        RemoveLodLevel(li);
                        return; // UI is invalidated, exit early
                    }
                    GUI.backgroundColor = Color.white;
                }

                EditorGUILayout.EndHorizontal();

                // Per-renderer list with move buttons
                if (renderers != null)
                {
                    for (int ri = 0; ri < renderers.Length; ri++)
                    {
                        var r = renderers[ri];
                        if (r == null) continue;

                        EditorGUILayout.BeginHorizontal();
                        GUILayout.Space(48);

                        EditorGUILayout.LabelField(r.name, EditorStyles.miniLabel);

                        // Move up (to previous LOD)
                        GUI.enabled = li > 0;
                        if (GUILayout.Button("\u25B2", GUILayout.Width(22), GUILayout.Height(16)))
                        {
                            MoveRendererBetweenLods(r, li, li - 1);
                            return;
                        }
                        GUI.enabled = true;

                        // Move down (to next LOD)
                        GUI.enabled = li < lods.Length - 1;
                        if (GUILayout.Button("\u25BC", GUILayout.Width(22), GUILayout.Height(16)))
                        {
                            MoveRendererBetweenLods(r, li, li + 1);
                            return;
                        }
                        GUI.enabled = true;

                        EditorGUILayout.EndHorizontal();
                    }
                }
            }

            if (changed)
                LodGroupUtility.ApplyLods(ctx.LodGroup, lods);

            // Add LOD button
            EditorGUILayout.Space(4);
            var bgc = GUI.backgroundColor;
            GUI.backgroundColor = new Color(0.6f, 0.75f, 0.9f);
            if (GUILayout.Button("+ Add LOD Level", GUILayout.Height(22)))
                AddLodLevel();
            GUI.backgroundColor = bgc;
        }

        void AddLodLevel()
        {
            if (ctx.LodGroup == null) return;

            var lods = ctx.LodGroup.GetLODs();
            if (lods.Length >= MeshHygieneUtility.MaxLodLevels)
            {
                UvtLog.Warn($"LODGroup already has {lods.Length} levels — " +
                            $"a LODGroup holds at most {MeshHygieneUtility.MaxLodLevels}, " +
                            "and _LOD suffixes past that are not recognised.");
                return;
            }

            Undo.RecordObject(ctx.LodGroup, "Add LOD Level");
            var newLods = new LOD[lods.Length + 1];
            System.Array.Copy(lods, newLods, lods.Length);

            float lastTrans = lods.Length > 0 ? lods[lods.Length - 1].screenRelativeTransitionHeight : 0.5f;
            newLods[lods.Length] = new LOD(lastTrans * 0.5f, new Renderer[0]);

            LodGroupUtility.ApplyLods(ctx.LodGroup, newLods);
            ctx.Refresh(ctx.LodGroup);
            requestRepaint?.Invoke();
            UvtLog.Info($"Added LOD{lods.Length} (transition: {lastTrans * 0.5f:F3})");
        }

        void RemoveLodLevel(int lodIndex)
        {
            if (ctx.LodGroup == null) return;

            var lods = ctx.LodGroup.GetLODs();
            if (lodIndex < 0 || lodIndex >= lods.Length) return;

            var newLods = new LOD[lods.Length - 1];
            for (int i = 0, j = 0; i < lods.Length; i++)
            {
                if (i == lodIndex) continue;
                newLods[j++] = lods[i];
            }

            LodGroupUtility.ApplyLods(ctx.LodGroup, newLods);
            ctx.LodGroup.RecalculateBounds();
            ctx.Refresh(ctx.LodGroup);
            requestRepaint?.Invoke();
            UvtLog.Info($"Removed LOD{lodIndex}");
        }

        // Regenerate a single LOD's meshes from the matching LOD0 source via
        // mesh simplifier. Preserves existing LOD renderer GameObjects — we
        // just swap mf.sharedMesh — so prefab-instance structure stays
        // intact. Matches sources by stripped group key (UvToolContext.
        // ExtractGroupKey), so LOD0 'Wall' pairs with LODN 'Wall_LOD2', etc.
        void RegenerateLod(int lodIndex)
        {
            if (ctx.LodGroup == null) return;
            if (lodIndex <= 0)
            {
                UvtLog.Warn("[LOD] Can't regenerate LOD0 — it is the source.");
                return;
            }
            var lods = ctx.LodGroup.GetLODs();
            if (lodIndex >= lods.Length)
            {
                UvtLog.Warn($"[LOD] Invalid LOD index {lodIndex}.");
                return;
            }

            var lod0 = lods[0].renderers ?? new Renderer[0];
            var lodN = lods[lodIndex].renderers ?? new Renderer[0];
            if (lod0.Length == 0 || lodN.Length == 0)
            {
                UvtLog.Warn($"[LOD] Regenerate LOD{lodIndex}: empty source or target.");
                return;
            }

            // Index LOD0 source meshes by stripped base name.
            var sourceByKey = new System.Collections.Generic.Dictionary<string, Mesh>();
            foreach (var r in lod0)
            {
                if (r == null) continue;
                var mf = r.GetComponent<MeshFilter>();
                if (mf == null || mf.sharedMesh == null) continue;
                var key = UvToolContext.ExtractGroupKey(r.name);
                if (!string.IsNullOrEmpty(key))
                    sourceByKey[key] = mf.sharedMesh;
            }

            if (sourceByKey.Count == 0)
            {
                UvtLog.Warn($"[LOD] Regenerate LOD{lodIndex}: no LOD0 source meshes found.");
                return;
            }

            // Ratio: 0.5^lodIndex against LOD0. Reasonable default for most
            // pipelines; user can tweak via LodGen tab for finer control.
            float ratio = Mathf.Clamp(Mathf.Pow(0.5f, lodIndex), 0.05f, 0.95f);
            var settings = new MeshSimplifier.SimplifySettings
            {
                targetRatio  = ratio,
                targetError  = 0.1f,
                uv2Weight    = 0.5f,
                normalWeight = 0.5f,
                lockBorder   = true,
                uvChannel    = 1,
            };

            int regenerated = 0;
            try
            {
                foreach (var r in lodN)
                {
                    if (r == null) continue;
                    var mf = r.GetComponent<MeshFilter>();
                    if (mf == null) continue;
                    var key = UvToolContext.ExtractGroupKey(r.name);
                    if (string.IsNullOrEmpty(key)) continue;
                    if (!sourceByKey.TryGetValue(key, out var sourceMesh)) continue;

                    var res = MeshSimplifier.Simplify(sourceMesh, settings);
                    if (!res.ok)
                    {
                        UvtLog.Warn($"[LOD] Simplify failed for '{sourceMesh.name}': {res.error}");
                        continue;
                    }
                    res.simplifiedMesh.name = sourceMesh.name + "_LOD" + lodIndex;

                    Undo.RecordObject(mf, "Regenerate LOD");
                    mf.sharedMesh = res.simplifiedMesh;
                    regenerated++;
                }
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }

            if (regenerated > 0)
            {
                UvtLog.Info($"[LOD] Regenerated LOD{lodIndex}: {regenerated} mesh(es), ratio={ratio:P0}");
                ctx.LodGroup.RecalculateBounds();
                ctx.Refresh(ctx.LodGroup);
                requestRepaint?.Invoke();
            }
            else
            {
                UvtLog.Warn($"[LOD] Regenerate LOD{lodIndex}: nothing matched (check that LODN renderer names share a base with LOD0).");
            }
        }

        void MoveRendererBetweenLods(Renderer renderer, int fromLod, int toLod)
        {
            if (ctx.LodGroup == null) return;

            Undo.RecordObject(ctx.LodGroup, "Move Renderer LOD");
            var lods = ctx.LodGroup.GetLODs();
            if (fromLod < 0 || fromLod >= lods.Length || toLod < 0 || toLod >= lods.Length) return;

            // Remove from source LOD
            var srcList = new List<Renderer>(lods[fromLod].renderers ?? new Renderer[0]);
            srcList.Remove(renderer);
            lods[fromLod].renderers = srcList.ToArray();

            // Add to target LOD
            var dstList = new List<Renderer>(lods[toLod].renderers ?? new Renderer[0]);
            dstList.Add(renderer);
            lods[toLod].renderers = dstList.ToArray();

            ctx.LodGroup.SetLODs(lods);
            // Persist the LOD-array change on prefab instances; otherwise the
            // move survives only in the live scene and is lost on scene reload
            // or prefab reapply.
            if (PrefabUtility.IsPartOfPrefabInstance(ctx.LodGroup))
                PrefabUtility.RecordPrefabInstancePropertyModifications(ctx.LodGroup);
            ctx.Refresh(ctx.LodGroup);
            requestRepaint?.Invoke();
            UvtLog.Info($"Moved {renderer.name}: LOD{fromLod} -> LOD{toLod}");
        }

        // ═══════════════════════════════════════════════════════════
        // Collision management section
        // ═══════════════════════════════════════════════════════════

        // The collision header line: how many collision nodes, the root's collider, and a nudge when one sits off the root.
        static string CollisionSummary(Transform root)
        {
            var nodes = MeshHygieneUtility.FindCollisionObjects(root);
            bool offRoot = nodes.Any(n => n.GetComponent<MeshFilter>() != null && LodHierarchy.OffsetFromRoot(root, n.transform) != null);
            string summary = nodes.Count == 0 ? "no _COL" : $"{nodes.Count} _COL";
            if (root.GetComponent<MeshCollider>() != null) summary += ", root collider";
            return offRoot ? summary + ", off the root — open to fix" : summary;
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
                    ? $"{colMesh.name} ({colMesh.vertexCount:N0}v, {MeshHygieneUtility.GetTriangleCount(colMesh):N0}t)"
                    : "(none)";
                EditorGUILayout.LabelField($"Root MeshCollider: {meshInfo}", EditorStyles.miniLabel);

                EditorGUILayout.BeginHorizontal();
                bool convex = rootCollider.convex;
                bool newConvex = EditorGUILayout.Toggle("Convex", convex);
                if (newConvex != convex)
                {
                    Undo.RecordObject(rootCollider, "Toggle Convex");
                    rootCollider.convex = newConvex;
                }
                EditorGUILayout.EndHorizontal();
            }
            else
            {
                EditorGUILayout.LabelField("Root: no MeshCollider", EditorStyles.miniLabel);
            }

            // Collision child objects
            if (colObjects.Count > 0)
            {
                EditorGUILayout.Space(4);
                EditorGUILayout.LabelField("Collision Objects", EditorStyles.boldLabel);

                foreach (var colGo in colObjects)
                {
                    if (colGo == null) continue;
                    var mf = colGo.GetComponent<MeshFilter>();
                    var mr = colGo.GetComponent<MeshRenderer>();
                    Mesh mesh = mf != null ? mf.sharedMesh : null;

                    EditorGUILayout.BeginHorizontal();
                    EditorGUILayout.LabelField($"  {colGo.name}", EditorStyles.miniLabel, GUILayout.MinWidth(100));

                    if (mesh != null)
                        EditorGUILayout.LabelField($"{mesh.vertexCount:N0}v",
                            EditorStyles.miniLabel, GUILayout.Width(60));

                    // Toggle renderer visibility
                    if (mr != null)
                    {
                        bool vis = mr.enabled;
                        bool newVis = EditorGUILayout.Toggle(vis, GUILayout.Width(16));
                        if (newVis != vis)
                        {
                            Undo.RecordObject(mr, "Toggle COL Visibility");
                            mr.enabled = newVis;
                        }
                    }

                    // Assign to root button
                    if (mesh != null && (rootCollider == null || rootCollider.sharedMesh != mesh))
                    {
                        if (GUILayout.Button("Assign", GUILayout.Width(50), GUILayout.Height(16)))
                            AssignCollisionToRoot(mesh, colGo.transform);
                    }

                    EditorGUILayout.EndHorizontal();
                }
            }

            DrawCollisionOffsetBake(root, colObjects);

            // Action buttons
            EditorGUILayout.Space(4);
            var bgc = GUI.backgroundColor;
            EditorGUILayout.BeginHorizontal();

            // Add MeshCollider from first _COL child
            if (rootCollider == null && colObjects.Count > 0)
            {
                GUI.backgroundColor = new Color(0.4f, 0.8f, 0.4f);
                if (GUILayout.Button("Add MeshCollider to Root", GUILayout.Height(22)))
                {
                    var firstCol = colObjects[0];
                    var colMf = firstCol.GetComponent<MeshFilter>();
                    if (colMf != null && colMf.sharedMesh != null)
                        AssignCollisionToRoot(colMf.sharedMesh, firstCol.transform);
                }
            }

            // Use LOD0 mesh as collision (if no _COL exists)
            if (rootCollider == null && colObjects.Count == 0)
            {
                GUI.backgroundColor = new Color(0.6f, 0.75f, 0.9f);
                if (GUILayout.Button("Use LOD0 as Collider", GUILayout.Height(22)))
                {
                    var lod0Entries = ctx.ForLod(0);
                    if (lod0Entries.Count > 0)
                    {
                        Mesh lod0Mesh = lod0Entries[0].originalMesh ?? lod0Entries[0].fbxMesh;
                        if (lod0Mesh != null)
                            AssignCollisionToRoot(lod0Mesh, lod0Entries[0].renderer != null ? lod0Entries[0].renderer.transform : null);
                    }
                }
            }

            // Disable all COL renderers
            if (colObjects.Count > 0)
            {
                GUI.backgroundColor = new Color(0.7f, 0.4f, 0.95f);
                bool anyEnabled = false;
                foreach (var go in colObjects)
                {
                    var mr = go != null ? go.GetComponent<MeshRenderer>() : null;
                    if (mr != null && mr.enabled) { anyEnabled = true; break; }
                }
                if (anyEnabled)
                {
                    if (GUILayout.Button("Hide COL Renderers", GUILayout.Height(22)))
                    {
                        foreach (var go in colObjects)
                        {
                            var mr = go != null ? go.GetComponent<MeshRenderer>() : null;
                            if (mr != null && mr.enabled)
                            {
                                Undo.RecordObject(mr, "Hide COL");
                                mr.enabled = false;
                            }
                        }
                    }
                }
            }

            GUI.backgroundColor = bgc;
            EditorGUILayout.EndHorizontal();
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
            string way = sidecar ? "or place it at the root through the sidecar (the FBX is left as it is)." : "or bake the offset into the FBX.";
            EditorGUILayout.HelpBox($"{string.Join(", ", offset.Select(c => c.name))} sit{(offset.Count == 1 ? "s" : "")} off the root's placement: "
                + "its mesh on the root's MeshCollider would land elsewhere. Give the collision node its own collider (Cleanup does), " + way, MessageType.Info);
            if (fbxPath != null) DrawCollisionPlacementButton(fbxPath, sidecar);
        }

        // The FBX the root is an instance of, or null.
        static string ModelFbxPath(Transform root)
        {
            var source = PrefabUtility.GetCorrespondingObjectFromOriginalSource(root.gameObject);
            string path = source != null ? AssetDatabase.GetAssetPath(source) : null;
            return !string.IsNullOrEmpty(path) && path.EndsWith(".fbx", System.StringComparison.OrdinalIgnoreCase) ? path : null;
        }

        // Sidecar mode puts the collision at the root on import; otherwise it is baked into the FBX.
        static void DrawCollisionPlacementButton(string fbxPath, bool sidecar)
        {
            if (sidecar)
            {
                if (GUILayout.Button(new GUIContent("Place Collision at Root (Sidecar)",
                        "Lists each such collision node in the sidecar: every import puts it at the root's placement, its mesh where it lies. "
                        + "The FBX is left as it is.")))
                    CollisionRootPlacement.PlaceInSidecar(fbxPath);
                return;
            }
#if LIGHTMAP_UV_TOOL_FBX_EXPORTER
            if (GUILayout.Button(new GUIContent("Bake Collision Offsets into FBX",
                    "Writes each such collision node at the root's placement, its mesh where it lies, in the FBX itself (no mesh copies). "
                    + "The edited file is imported once and checked before it replaces the original.")))
                FbxCollisionPlacement.BakeOffsets(fbxPath);
#endif
        }

        // The collision nodes the sidecar puts at the root's placement, with a way back.
        static void DrawSidecarCollisionPlacement(string fbxPath)
        {
            var placed = SidecarStore.CollisionAtRoot(fbxPath);
            if (placed.Count == 0) return;
            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.LabelField($"At the root by the sidecar: {string.Join(", ", placed.Select(CollisionHierarchyAnalyzer.NodeName))}", EditorStyles.miniLabel);
            if (GUILayout.Button(new GUIContent("Clear", "Drops them from the sidecar and reimports the model: they are back where the FBX puts them."),
                    GUILayout.Width(50)))
                CollisionRootPlacement.ClearSidecar(fbxPath);
            EditorGUILayout.EndHorizontal();
        }

        // A mesh from a node off the root's placement is refused: on the root it would land elsewhere.
        void AssignCollisionToRoot(Mesh mesh, Transform from)
        {
            if (ctx.LodGroup == null || mesh == null) return;
            if (LodHierarchy.AssignCollider(ctx.LodGroup.gameObject, mesh, from) != null)
                UvtLog.Info($"Assigned collision mesh: {mesh.name}");
            requestRepaint?.Invoke();
        }

        // ═══════════════════════════════════════════════════════════
        // Split / Merge section
        // ═══════════════════════════════════════════════════════════

        void DrawSplitMergeSection()
        {
            if (!Section("SplitMerge", "Split / Merge", false)) return;

            var bgc = GUI.backgroundColor;
            GUI.backgroundColor = new Color(0.6f, 0.75f, 0.9f);
            if (GUILayout.Button("Scan Split/Merge", GUILayout.Height(22)))
                ScanSplitMerge();
            GUI.backgroundColor = bgc;

            // ── Split by Material ──
            if (splitCandidates != null)
            {
                EditorGUILayout.Space(4);
                EditorGUILayout.LabelField("Split Multi-Material", EditorStyles.boldLabel);

                if (splitCandidates.Count == 0)
                {
                    EditorGUILayout.LabelField("  No multi-material meshes.", EditorStyles.miniLabel);
                }
                else
                {
                    for (int i = 0; i < splitCandidates.Count; i++)
                    {
                        var sc = splitCandidates[i];
                        if (sc.entry.renderer == null) continue;
                        var mesh = sc.entry.originalMesh ?? sc.entry.fbxMesh;
                        if (mesh == null) continue;
                        var mats = sc.entry.renderer.sharedMaterials;

                        EditorGUILayout.BeginHorizontal();
                        sc.include = EditorGUILayout.Toggle(sc.include, GUILayout.Width(16));
                        splitCandidates[i] = sc;

                        string info = $"LOD{sc.entry.lodIndex} {sc.entry.renderer.name}: {mesh.subMeshCount} submeshes";
                        EditorGUILayout.LabelField(info, EditorStyles.miniLabel);
                        EditorGUILayout.EndHorizontal();

                        // Preview names
                        if (sc.include)
                        {
                            string srcName = sc.entry.renderer.name;
                            srcName = MeshNaming.SplitLodSuffix(srcName, out string lodSuffix);

                            EditorGUILayout.LabelField("      Create:", EditorStyles.miniLabel);
                            for (int s = 0; s < mesh.subMeshCount && s < mats.Length; s++)
                            {
                                string matName = mats[s] != null ? mats[s].name : $"mat{s}";
                                string newName = $"{srcName}_{matName}{lodSuffix}";
                                EditorGUILayout.LabelField($"        {newName}", EditorStyles.miniLabel);
                            }
                        }
                    }

                    // Split preview + apply buttons
                    EditorGUILayout.BeginHorizontal();
                    int splitSel = 0;
                    foreach (var s in splitCandidates) if (s.include) splitSel++;

                    GUI.backgroundColor = new Color(0.3f, 0.7f, 1f);
                    GUI.enabled = splitSel > 0;
                    if (GUILayout.Button("Preview Split", GUILayout.Height(24)))
                    {
                        preview.Restore();
                        previewMode = PreviewMode.None;
                        preview.ActivateSplitPreview(ctx, splitCandidates.FindAll(s => s.include)
                            .ConvertAll(s => (s.entry.renderer, s.entry.originalMesh ?? s.entry.fbxMesh)));
                    }

                    GUI.backgroundColor = new Color(0.7f, 0.4f, 0.95f);
                    if (GUILayout.Button($"Split ({splitSel})", GUILayout.Height(24)))
                        FixSplitByMaterial();
                    GUI.enabled = true;
                    GUI.backgroundColor = bgc;
                    EditorGUILayout.EndHorizontal();
                }
            }

            // ── Merge Same-Material ──
            if (mergeCandidates != null)
            {
                EditorGUILayout.Space(8);
                EditorGUILayout.LabelField("Merge Same-Material", EditorStyles.boldLabel);

                if (mergeCandidates.Count == 0)
                {
                    EditorGUILayout.LabelField("  No merge candidates.", EditorStyles.miniLabel);
                }
                else
                {
                    for (int i = 0; i < mergeCandidates.Count; i++)
                    {
                        var g = mergeCandidates[i];
                        EditorGUILayout.BeginHorizontal();
                        g.include = EditorGUILayout.Toggle(g.include, GUILayout.Width(16));
                        mergeCandidates[i] = g;

                        string info = $"LOD{g.lodIndex} \"{g.material.name}\": {g.entries.Count} objects";
                        EditorGUILayout.LabelField(info, EditorStyles.miniLabel);
                        EditorGUILayout.EndHorizontal();

                        if (g.include)
                        {
                            int totalVerts = 0;
                            foreach (var e in g.entries)
                            {
                                var mesh = e.originalMesh ?? e.fbxMesh;
                                int verts = mesh != null ? mesh.vertexCount : 0;
                                totalVerts += verts;
                                EditorGUILayout.LabelField(
                                    $"        {e.renderer.name} ({verts:N0} v)", EditorStyles.miniLabel);
                            }
                            EditorGUILayout.LabelField(
                                $"      -> merged ({totalVerts:N0} v)", EditorStyles.miniLabel);
                        }
                    }

                    int mergeSel = 0;
                    foreach (var g in mergeCandidates) if (g.include) mergeSel++;

                    GUI.backgroundColor = new Color(0.7f, 0.4f, 0.95f);
                    GUI.enabled = mergeSel > 0;
                    if (GUILayout.Button($"Merge ({mergeSel})", GUILayout.Height(24)))
                        FixMerge();
                    GUI.enabled = true;
                    GUI.backgroundColor = bgc;
                }
            }
        }

        void ScanSplitMerge()
        {
            var report = MeshSplitMerge.Scan(ctx);
            splitCandidates = report.split; mergeCandidates = report.merge;
        }

        void FixSplitByMaterial()
        {
            if (splitCandidates == null) return;
            // The split preview swaps materials: restore before the library reads them.
            preview?.Restore();
            previewMode = PreviewMode.None;
            int split = MeshSplitMerge.SplitByMaterial(ctx, splitCandidates, "Prefab Builder: Split by Material");
            if (split > 0 && ctx.LodGroup != null)
            {
                RebuildLodGroupFromNames();
                ctx.LodGroup.RecalculateBounds();
            }
            splitCandidates = null; mergeCandidates = null;
            requestRepaint?.Invoke();
        }

        void FixMerge()
        {
            if (mergeCandidates == null) return;
            preview?.Restore();
            previewMode = PreviewMode.None;
            MeshSplitMerge.MergeSameMaterial(ctx, mergeCandidates, "Prefab Builder: Merge");
            splitCandidates = null; mergeCandidates = null;
            requestRepaint?.Invoke();
        }

        // ═══════════════════════════════════════════════════════════
        // Mesh info section
        // ═══════════════════════════════════════════════════════════

        void DrawMeshInfo()
        {
            if (ctx.MeshEntries == null || ctx.MeshEntries.Count == 0) return;
            if (!Section("MeshInfo", "Mesh Entries", false, $"{ctx.MeshEntries.Count} mesh(es)")) return;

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

                EditorGUILayout.LabelField(
                    $"  LOD{li}: {entries.Count} mesh(es), {totalVerts:N0}v / {totalTris:N0}t",
                    EditorStyles.miniLabel);
            }
        }

        // ═══════════════════════════════════════════════════════════
        // Edge report
        // ═══════════════════════════════════════════════════════════

        void BuildEdgeReports()
        {
            edgeReports = new List<MeshEdgeReport>();
            if (ctx?.MeshEntries == null) return;

            foreach (var e in ctx.MeshEntries)
            {
                if (!e.include || e.renderer == null) continue;
                Mesh mesh = e.originalMesh ?? e.fbxMesh;
                if (mesh == null || !mesh.isReadable) continue;

                var report = EdgeAnalyzer.Analyze(mesh, out _);
                edgeReports.Add(new MeshEdgeReport
                {
                    meshName = mesh.name,
                    report = report
                });
            }
        }

        void DrawEdgeReportSection()
        {
            EditorGUILayout.Space(4);
            EditorGUILayout.LabelField("Edge Analysis", EditorStyles.boldLabel);

            foreach (var er in edgeReports)
            {
                string name = er.meshName;
                if (name.Length > 25) name = name.Substring(0, 22) + "...";

                var r = er.report;
                var parts = new List<string>();
                if (r.borderEdges > 0) parts.Add($"border:{r.borderEdges}");
                if (r.uvSeamEdges > 0) parts.Add($"seam:{r.uvSeamEdges}");
                if (r.hardEdges > 0) parts.Add($"hard:{r.hardEdges}");
                if (r.nonManifoldEdges > 0) parts.Add($"non-manifold:{r.nonManifoldEdges}");
                if (r.uvFoldoverEdges > 0) parts.Add($"foldover:{r.uvFoldoverEdges}");

                string info = parts.Count > 0 ? string.Join(", ", parts) : "clean";
                EditorGUILayout.LabelField($"  {name}", $"{r.totalEdges} edges: {info}",
                    EditorStyles.miniLabel);
            }
        }

        // ═══════════════════════════════════════════════════════════
        // Problem summary
        // ═══════════════════════════════════════════════════════════

        void BuildProblemSummaries()
        {
            problemSummaries = new List<ProblemSummary>();
            if (ctx?.MeshEntries == null) return;

            foreach (var e in ctx.MeshEntries)
            {
                if (!e.include || e.renderer == null) continue;
                Mesh mesh = e.originalMesh ?? e.fbxMesh;
                if (mesh == null || !mesh.isReadable) continue;

                int unusedCount = MeshHygieneUtility.CountUnusedVertices(mesh);
                var seamVerts = Uv0Analyzer.GetFalseSeamVertices(mesh);
                int seamCount = seamVerts?.Count ?? 0;
                // Degenerate and tiny faces as Validate Models counts them: a tiny face is one with area.
                var positions = mesh.vertices;
                var triangles = MeshValidation.Triangles(mesh);
                var degenerate = MeshValidation.DegenerateFaceMask(positions, triangles);
                var small = MeshValidation.SmallFaceMask(positions, triangles, MaxFaceArea);
                int degCount = degenerate.Count(d => d);
                int smallCount = small.Where((s, f) => s && !degenerate[f]).Count();
                int shortCount = MeshValidation.ShortEdges(positions, triangles, MaxEdgeLength).edges;

                if (degCount > 0 || unusedCount > 0 || seamCount > 0 || smallCount > 0 || shortCount > 0)
                {
                    problemSummaries.Add(new ProblemSummary
                    {
                        meshName = mesh.name,
                        degenerateTris = degCount,
                        unusedVerts = unusedCount,
                        falseSeamVerts = seamCount,
                        smallFaces = smallCount,
                        shortEdges = shortCount
                    });
                }
            }
        }

        void DrawProblemSummarySection()
        {
            EditorGUILayout.Space(4);
            EditorGUILayout.LabelField("Problem Areas", EditorStyles.boldLabel);

            if (problemSummaries.Count == 0)
            {
                EditorGUILayout.LabelField("  No problems detected.", EditorStyles.miniLabel);
                return;
            }

            foreach (var ps in problemSummaries)
            {
                string name = ps.meshName;
                if (name.Length > 25) name = name.Substring(0, 22) + "...";

                var parts = new List<string>();
                if (ps.degenerateTris > 0) parts.Add($"degen:{ps.degenerateTris}");
                if (ps.unusedVerts > 0) parts.Add($"unused:{ps.unusedVerts}");
                if (ps.falseSeamVerts > 0) parts.Add($"weld:{ps.falseSeamVerts}");
                if (ps.smallFaces > 0) parts.Add($"tiny:{ps.smallFaces}");
                if (ps.shortEdges > 0) parts.Add($"short:{ps.shortEdges}");

                EditorGUILayout.LabelField($"  {name}", string.Join(", ", parts),
                    EditorStyles.miniLabel);
            }
        }

        // ═══════════════════════════════════════════════════════════
        // Edge legend (shown when Edge mode is active)
        // ═══════════════════════════════════════════════════════════

        void DrawEdgeLegend()
        {
            if (previewMode != PreviewMode.EdgeWireframe && previewMode != PreviewMode.ProblemAreas)
                return;

            EditorGUILayout.Space(8);

            if (previewMode == PreviewMode.EdgeWireframe)
            {
                EditorGUILayout.LabelField("Legend", EditorStyles.boldLabel);
                DrawLegendItem(new Color(1f, 1f, 1f), "Border");
                DrawLegendItem(new Color(1f, 0.9f, 0.2f), "UV Seam");
                DrawLegendItem(new Color(0.3f, 0.5f, 1f), "Hard Edge");
                DrawLegendItem(new Color(1f, 0.2f, 0.2f), "Non-Manifold");
                DrawLegendItem(new Color(1f, 0.3f, 0.9f), "UV Foldover");
                DrawLegendItem(new Color(0.4f, 0.4f, 0.4f), "Interior");
            }
            else if (previewMode == PreviewMode.ProblemAreas)
            {
                DrawProblemThresholds();
                EditorGUILayout.LabelField("Legend", EditorStyles.boldLabel);
                DrawLegendItem(new Color(1f, 0.16f, 0.16f), "Degenerate Tri");
                DrawLegendItem(PrefabBuilderPreview.ColorSmallFace, $"Tiny Face (≤ {MaxFaceArea:G3} m²)");
                DrawLegendItem(PrefabBuilderPreview.ColorShortEdge, $"Short Edge (≤ {MaxEdgeLength:G3} m)");
                DrawLegendItem(new Color(0.16f, 0.86f, 0.86f), "Weld Candidate");
                DrawLegendItem(new Color(1f, 0.86f, 0.16f), "Unused Vertex (dot)");
                DrawLegendItem(new Color(0.24f, 0.71f, 0.31f), "Healthy");
            }
        }

        // The Problems preview's thresholds (the Zero Area Faces / Zero Length Edges of a DCC's
        // cleanup), remembered per user; a change re-runs the preview.
        const string MaxFaceAreaPref = "MeshLab.PrefabBuilder.MaxFaceArea", MaxEdgeLengthPref = "MeshLab.PrefabBuilder.MaxEdgeLength";
        static float MaxFaceArea => EditorPrefs.GetFloat(MaxFaceAreaPref, ModelRequirements.Default.maxFaceArea);
        static float MaxEdgeLength => EditorPrefs.GetFloat(MaxEdgeLengthPref, ModelRequirements.Default.maxEdgeLength);

        void DrawProblemThresholds()
        {
            EditorGUI.BeginChangeCheck();
            float area = Mathf.Max(0f, EditorGUILayout.FloatField("Tiny face ≤ (m²)", MaxFaceArea));
            float length = Mathf.Max(0f, EditorGUILayout.FloatField("Short edge ≤ (m)", MaxEdgeLength));
            if (!EditorGUI.EndChangeCheck()) return;
            EditorPrefs.SetFloat(MaxFaceAreaPref, area);
            EditorPrefs.SetFloat(MaxEdgeLengthPref, length);
            SetPreview(PreviewMode.ProblemAreas);
        }

        void DrawLegendItem(Color color, string label)
        {
            var rect = EditorGUILayout.GetControlRect(false, 16);
            rect.x += 8;
            var colorRect = new Rect(rect.x, rect.y + 3, 10, 10);
            EditorGUI.DrawRect(colorRect, color);
            var labelRect = new Rect(rect.x + 16, rect.y, rect.width - 24, rect.height);
            EditorGUI.LabelField(labelRect, label, EditorStyles.miniLabel);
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
